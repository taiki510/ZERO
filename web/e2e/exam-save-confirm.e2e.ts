// #1138（リスクA）の受入テスト（実装前。テスト担当）の通し試験：診察の記録の確定へ進む保存を待つ間と、確定の後の読み直しを待つ間に打った文が、知らせなく消えない。
// 追記の側（#658）の web/e2e/addendum-save-confirm.e2e.ts と同じ形。画面の試験（web/src/records/examSaveConfirm.acceptance.test.tsx）では確かめられないこと、
// つまり、書けない欄に本物のキー入力が入らないこと、窓を閉じた後のブラウザのフォーカスの行き先、サーバーに残った版の中身を、本物のブラウザとサーバーで確かめる。
// 架空の患者だけを使う（カナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-save-confirm（CI は ci.yml の e2e）。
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

test('HZ-186（元の記録の確定。#1138）：確定へ進む保存を待つ間と、確定の後の読み直しを待つ間は、4欄（訂正は理由も）に打っても入らない。窓に出た文がそのまま確定され、窓を閉じるとフォーカスが戻って続きを書ける', async ({ page }) => {
  // 本日の受付一覧から開くので、日付の変わる前は、変わるまで待つ（caseClock.ts）
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(150_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')

  // 準備（API）：架空の患者と受付
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 確定', nameKana: uniqueKana(), birthDate: '1971-02-03', sex: 'female', postalCode: null, address: null, phone: null })
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const encounterId = String(encounter.encounterId)

  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: String(patient.patientNumber).padStart(7, '0') })
  await row.click()
  await row.press('Enter')
  await page.getByRole('button', { name: '診察を始める' }).click()

  const recordPane = page.getByRole('region', { name: '記録（SOAP）' })
  const box = (letter: 'S' | 'O' | 'A' | 'P') => recordPane.getByRole('textbox', { name: new RegExp(`^${letter}（`) })
  const four = [box('S'), box('O'), box('A'), box('P')]
  const objective = box('O')
  const reason = recordPane.getByLabel(/^訂正の理由/)
  const status = page.locator('footer').getByText('保存しています…')

  /** 次の要求を1つだけ止める。返した関数で放す。 */
  const hold = async (url: string, method: string) => {
    let release: () => void = () => undefined
    const held = new Promise<void>((resolve) => (release = resolve))
    let used = false
    await page.route(url, async (route) => {
      if (!used && route.request().method() === method) {
        used = true
        await held
      }
      await route.fallback()
    })
    return () => release()
  }
  const holdSave = () => hold('**/api/records/*/draft', 'PUT')
  /** 職員が欄をクリックして、文の終わりに打つ。 */
  const typeInto = async (target: typeof objective, text: string) => {
    await target.click()
    await page.keyboard.press('ControlOrMeta+End')
    await page.keyboard.type(text)
  }
  /** サーバーに残っている確定した版（版の番号、4欄）。 */
  const finalized = async () =>
    ((await apiOk(page, 'GET', `/api/encounters/${encounterId}/records`)).finalizedVersions as { versionNumber: number; subjective: string; objective: string; assessment: string; plan: string }[]).map((v) => [v.versionNumber, v.subjective, v.objective, v.assessment, v.plan])

  const toConfirm = page.getByRole('button', { name: '内容を確かめて確定する' })
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  const content = dialog.getByRole('region', { name: '確定する記録の内容' })

  await test.step('最初の保存で確定へ進む：待つ間に4欄へ打っても入らない。窓には保存した文だけが出る', async () => {
    await objective.fill('架空薬 14単位')
    const release = await holdSave()
    await toConfirm.click()
    await expect(status).toBeVisible()
    for (const target of four) await typeInto(target, '24')
    for (const [i, value] of ['', '架空薬 14単位', '', ''].entries()) await expect(four[i]!).toHaveValue(value)
    release()
    await expect(content).toContainText('架空薬 14単位')
    await expect(content).not.toContainText('24')
    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
  })

  await test.step('キーボードで確定へ進み、窓を Esc で閉じると、押したボタンにフォーカスが戻り、続きを書ける', async () => {
    await typeInto(objective, '。続き')
    await expect(objective).toHaveValue('架空薬 14単位。続き')
    const release = await holdSave()
    await toConfirm.press('Enter')
    await expect(status).toBeVisible()
    // 押せなくなったボタンからブラウザがフォーカスを外すのは、次に描いた後なので、描き直しを2回待ってから放す
    await page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
    release()
    await expect(content).toContainText('架空薬 14単位。続き')
    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
    await expect(toConfirm).toBeFocused()
    await typeInto(box('P'), '架空の計画')
    await expect(box('P')).toHaveValue('架空の計画')
  })

  await test.step('日本語入力の変換の途中で確定へ進む：変換中の文は、欄と窓で同じ。待つ間に変換を続けても入らない（#1201。ブラウザの機能で起こした変換で、OS の日本語入力ではない）', async () => {
    const cdp = await page.context().newCDPSession(page)
    const compose = (text: string) => cdp.send('Input.imeSetComposition', { text, selectionStart: text.length, selectionEnd: text.length })
    await box('A').click()
    await compose('へんかんちゅう')
    await expect(box('A')).toHaveValue('へんかんちゅう')
    const release = await holdSave()
    await toConfirm.click()
    await expect(status).toBeVisible()
    await compose('まつあいだ')
    await expect(box('A')).toHaveValue('へんかんちゅう')
    release()
    await expect(content).toContainText('へんかんちゅう')
    await expect(content).not.toContainText('まつあいだ')
    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
    await expect(box('A')).toHaveValue('へんかんちゅう')
    await box('A').fill('')
  })

  await test.step('確定する。読み直しの応答を待つ間に打っても入らない。残った版は窓に出た文と同じ', async () => {
    await toConfirm.click()
    await expect(content).toContainText('架空の計画')
    const release = await hold(`**/api/encounters/${encounterId}/records`, 'GET')
    await dialog.getByRole('button', { name: '確定する' }).click()
    await expect(page.getByText(/^(完了：)?確定しました（\d\d:\d\d）/)).toBeVisible()
    await expect(dialog).toHaveCount(0)
    // 欄を出したままなら書けない形、出さないなら欄がない、のどちらでもよい
    for (const target of four) {
      if (!(await target.isVisible())) continue
      const before = await target.inputValue()
      await typeInto(target, '確定の後の文')
      expect(await target.inputValue()).toBe(before)
    }
    release()
    await expect(recordPane.getByRole('heading', { name: /^記録1.*第1版/ })).toBeVisible()
    expect(await finalized()).toEqual([[1, '', '架空薬 14単位。続き', '', '架空の計画']])
  })

  await test.step('訂正の確定へ進む保存でも、待つ間に4欄と理由へ打っても入らない。窓に出た文が第2版になる', async () => {
    await recordPane.getByRole('button', { name: '訂正する' }).click()
    await objective.fill('架空薬 24単位')
    await reason.fill('架空の理由')
    const release = await holdSave()
    await page.getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()
    await expect(status).toBeVisible()
    for (const target of [...four, reason]) await typeInto(target, '99')
    for (const [i, value] of ['', '架空薬 24単位', '', '架空の計画'].entries()) await expect(four[i]!).toHaveValue(value)
    await expect(reason).toHaveValue('架空の理由')
    release()
    const correction = page.getByRole('dialog', { name: '訂正を確定する' })
    const shown = correction.getByRole('region', { name: '確定する記録の内容' })
    await expect(shown).toContainText('訂正の理由：架空の理由')
    await expect(shown).toContainText('架空薬 24単位')
    await expect(shown).not.toContainText('99')
    await correction.getByRole('button', { name: '訂正を確定する' }).click()
    await expect(recordPane.getByRole('heading', { name: /^記録1.*第2版/ })).toBeVisible()
    expect(await finalized()).toEqual([[2, '', '架空薬 24単位', '', '架空の計画']])
  })
})
