// 追記の訂正の下書きの、保存を挟む操作の通し試験（#658、PR #1129 のレビューの必須。HZ-186、UI-5-1・UI-5-2・UI-4-7・UI-7-6）。
// 画面の試験（web/src/records/addendumOutcome.test.tsx）では確かめられないこと、つまり、書けない欄に本物のキー入力が入らないこと、
// 押せなくなったボタンからブラウザがフォーカスを外した後の行き先、知らせが見える位置と下のボタンの位置を、本物のブラウザとサーバーで確かめる。
// 架空の患者だけを使う（カナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e addendum-save-confirm（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 }, actionTimeout: 20_000 })

type Json = Record<string, unknown>

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return JSON.parse(await response.text()) as Json
}

function uniqueKana(): string {
  const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホ'
  return `カクウ ${Array.from({ length: 7 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`
}

const soap = (over: Json) => ({ subjective: '', objective: '', assessment: '', plan: '', ...over })

test('HZ-186：訂正の保存を待つ間は欄に打っても入らず、窓に出た文がそのまま確定される。保存を挟んでも、窓を閉じた後と［下書きを保存する］の後のフォーカスは body に落ちず、「保存しました」が見える', async ({ page }) => {
  // 本日の受付一覧から開くので、日付の変わる前は、変わるまで待つ（caseClock.ts）
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(150_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')

  // 準備（API）：受付、医師の記録（確定）、追記（確定）
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 保存', nameKana: uniqueKana(), birthDate: '1971-02-03', sex: 'female', postalCode: null, address: null, phone: null })
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const encounterId = String(encounter.encounterId)
  const context = { patientId: patient.patientId, encounterId }
  const finalize = async (recordId: unknown, revision: unknown, content: Json) => {
    const saved = await apiOk(page, 'PUT', `/api/records/${String(recordId)}/draft`, { ...context, versionNumber: 1, attemptNumber: 1, expectedRevision: revision, ...content })
    return apiOk(page, 'POST', `/api/records/${String(recordId)}/finalize`, { requestId: crypto.randomUUID(), ...context, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  }
  const record = await apiOk(page, 'POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId: patient.patientId, recordType: 'physician_soap' })
  const clinicalAt = (await apiOk(page, 'GET', `/api/encounters/${encounterId}`)).acceptedAt
  const original = await finalize(record.recordId, record.revision, { ...soap({ subjective: '架空の訴え' }), clinicalAt })
  const addendum = await apiOk(page, 'POST', `/api/records/${String(record.recordId)}/addenda`, { requestId: crypto.randomUUID(), ...context, baseVersionId: original.versionId })
  await finalize(addendum.recordId, addendum.revision, soap({ objective: '架空薬 10単位' }))
  const liveObjective = async () => ((await apiOk(page, 'GET', `/api/encounters/${encounterId}/records`)).finalizedVersions as { addenda: { objective: string; versionNumber: number }[] }[])[0]!.addenda.map((a) => [a.versionNumber, a.objective])

  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: String(patient.patientNumber).padStart(7, '0') })
  await row.click()
  await row.press('Enter')
  await page.locator('article.addendum').getByRole('button', { name: 'この追記を訂正する' }).click()
  const draft = page.locator('article.addendum-draft')
  const objective = draft.getByRole('textbox', { name: /^O（診察・検査で分かったこと）/ })
  const reason = draft.getByLabel(/^訂正の理由/)
  const toConfirm = draft.getByRole('button', { name: '内容を確かめて訂正を確定する' })
  const save = draft.getByRole('button', { name: '下書きを保存する' })
  const status = draft.getByRole('status')
  const dialog = page.getByRole('dialog', { name: '追記の訂正を確定する' })

  /** 次の下書きの保存の要求だけを止める。返した関数で放す。 */
  const holdSave = async () => {
    let release: () => void = () => undefined
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/api/records/*/draft', async (route) => {
      await held
      await route.continue()
    }, { times: 1 })
    return () => release()
  }

  await test.step('確定へ進む保存を待つ間に、欄と理由に打っても入らない。窓には保存した文が出る', async () => {
    await objective.fill('架空薬 14単位')
    await reason.fill('架空の理由')
    const release = await holdSave()
    await page.setViewportSize({ width: 1366, height: 660 }) // 低い画面で押しても「保存しています…」が見える
    await toConfirm.click()
    await expect(status).toHaveText('保存しています…')
    await expect(status).toBeInViewport({ ratio: 1 })
    for (const box of [objective, reason]) {
      await box.click()
      await page.keyboard.press('End')
      await page.keyboard.type('24')
    }
    await expect(objective).toHaveValue('架空薬 14単位')
    await expect(reason).toHaveValue('架空の理由')
    release()
    await expect(dialog.getByRole('region')).toContainText('架空薬 14単位')
    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
    await expect(reason, '窓を開く前に職員が移した欄に戻る').toBeFocused()
  })

  await test.step('直してから確定へ進み、Esc で閉じると、押したボタンにフォーカスが戻る', async () => {
    await objective.fill('架空薬 24単位')
    const release = await holdSave()
    await toConfirm.press('Enter')
    await expect.poll(() => page.evaluate(() => document.activeElement === document.body), { message: 'ブラウザが、押せなくなったボタンからフォーカスを外すのを待つ' }).toBe(true)
    release()
    await expect(dialog.getByRole('region')).toContainText('架空薬 24単位')
    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
    await expect(toConfirm).toBeFocused()
  })

  await test.step('［下書きを保存する］の後、「保存しました（時刻）」が見えてフォーカスが移り、保存の前後で下のボタンが動かない', async () => {
    await reason.fill('架空の理由：聞き取りの誤り')
    const top = async () => Math.round((await save.boundingBox())!.y)
    await save.scrollIntoViewIfNeeded()
    const before = await top()
    const release = await holdSave()
    await save.press('Enter')
    await expect(status).toHaveText('保存しています…')
    expect(await top()).toBe(before)
    await expect.poll(() => page.evaluate(() => document.activeElement === document.body)).toBe(true)
    release()
    await expect(status).toHaveText(/^保存しました（\d\d:\d\d）$/)
    await expect(status).toBeFocused()
    await expect(status).toBeInViewport({ ratio: 1 })
    expect(await top()).toBe(before)
    await page.keyboard.press('Tab')
    await expect(toConfirm).toBeFocused() // 続けてキーボードで進める
  })

  await test.step('窓に出た文が、そのまま第2版として確定される', async () => {
    await page.keyboard.press('Enter')
    await expect(dialog.getByRole('region')).toContainText('架空薬 24単位')
    await expect(dialog.getByRole('region')).toContainText('訂正の理由：架空の理由：聞き取りの誤り')
    await dialog.getByRole('button', { name: '訂正を確定する' }).click()
    await expect(page.getByText(/への追記を訂正しました（第2版）。/)).toBeInViewport({ ratio: 1 })
    expect(await liveObjective()).toEqual([[2, '架空薬 24単位']])
  })
})
