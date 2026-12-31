// #1361（リスクA）の通し試験（開発担当。PR #1372 のレビュー M1・M2・P1）：診察の記録を保存できて、フォーカスのあった所が消えるとき、フォーカスが body に落ちない（UI-7-6・UI-7-9）。
// 受入テストの通し試験（exam-save-notice.e2e.ts）が見ていない操作：診療の日時の欄にいる間の自動の保存、保存の衝突の後の［この画面の入力で保存する］、［状態を戻す］の前の保存の失敗。
// 本物のブラウザは、消えた・押せなくなった要素からフォーカスを外すときに欄を離れた扱い（blur）をすることがあり、画面の試験だけでは確かめられない。
// 通信の失敗は、保存の要求をブラウザの側で切って起こす。架空の患者だけを使う（カナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-save-focus（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 }, actionTimeout: 20_000 })

type Json = Record<string, unknown>
type Draft = { recordId: string; versionNumber: number; attemptNumber: number; revision: number; clinicalAt: string; subjective: string; objective: string; assessment: string; plan: string }

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return JSON.parse(await response.text()) as Json
}

function uniqueKana(): string {
  const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホ'
  return `カクウ ${Array.from({ length: 7 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`
}

test('UI-7-6・UI-7-9（診察の記録の保存。#1361）：診療の日時の欄にいる間の自動の保存、保存の衝突の後の［この画面の入力で保存する］、［状態を戻す］の前の保存の失敗で、フォーカスは body に落ちず、帯に「保存しています…」が残らない', async ({ page }) => {
  // 本日の受付一覧から開くので、日付の変わる前は、変わるまで待つ（caseClock.ts）
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(150_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')

  // 準備（API）：架空の患者と受付
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 保存三', nameKana: uniqueKana(), birthDate: '1971-02-03', sex: 'female', postalCode: null, address: null, phone: null })
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await loginByScreen(page, 'dev-doctor', { exact: true })

  const recordPane = page.getByRole('region', { name: '記録（SOAP）' })
  const box = (letter: 'S' | 'O' | 'A' | 'P') => recordPane.getByRole('textbox', { name: new RegExp(`^${letter}（`) })
  const save = page.getByRole('button', { name: '下書きを保存する' })
  const state = page.locator('footer .save-state')
  const saved = /^保存しました（\d\d:\d\d）$/
  // 通信が切れたときは、サーバーで保存し終わっていることがあるので「できませんでした」と言い切らない（#1521）
  const failure = recordPane.getByRole('alert').filter({ hasText: '保存できたか確かめられませんでした' })
  const failedAnywhere = page.getByText(/保存できませんでした|保存できたか確かめられませんでした|保存できたか不明/)
  const draftUrl = '**/api/records/*/draft'
  /** 押せなくなった・消えた要素からブラウザがフォーカスを外すのは、次に描いた後なので、描き直しを2回待ってから見る。 */
  const frames = () => page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
  const draft = async () => ((await apiOk(page, 'GET', `/api/encounters/${encounterId}/records`)).myDrafts as Draft[])[0]

  const row = page.getByRole('row').filter({ hasText: String(patient.patientNumber).padStart(7, '0') })
  await row.click()
  await row.press('Enter')
  await page.getByRole('button', { name: '診察を始める' }).click()
  await expect(box('S')).toBeFocused()
  await box('S').fill('架空の訴え')
  await save.click()
  await expect(state).toHaveText(saved)

  const edit = recordPane.getByRole('button', { name: '直す', exact: true })
  const day = recordPane.getByLabel('診療の日', { exact: true })
  const clinical = recordPane.getByLabel('時刻', { exact: true })
  /** 診療の日時の欄を1分前に書き換え、欄にフォーカスを置いたままにする（決まった時刻を入れると、その時刻より前に流したとき「今より後」と断られる）。 */
  const minuteEarlier = async () => {
    const now = Date.parse(`${(await day.inputValue()).replaceAll('/', '-')}T${await clinical.inputValue()}Z`)
    const [date = '', time = ''] = new Date(now - 60_000).toISOString().slice(0, 16).split('T')
    await day.fill(date.replaceAll('-', '/'))
    await clinical.fill(time)
    await expect(clinical).toBeFocused()
  }

  await test.step('診療の日時の欄にいる間に、3秒の自動の保存ができた：欄は閉じ、フォーカスは同じ所の［直す］に移る', async () => {
    await edit.click()
    await minuteEarlier()
    await expect(edit).toBeVisible()
    await expect(state).toHaveText(saved)
    await frames()
    await expect(edit).toBeFocused()
  })

  await test.step('同じ欄で、1回目の自動の保存は通信が切れて失敗し、押し直さずに次の自動の保存ができた：同じく［直す］に移り、知らせは消える', async () => {
    await page.route(draftUrl, (route) => route.abort('connectionfailed'))
    await edit.click()
    await minuteEarlier()
    await expect(failure).toHaveCount(1)
    await expect(clinical).toBeFocused()
    await page.unroute(draftUrl)
    await minuteEarlier()
    await expect(edit).toBeVisible()
    await expect(failedAnywhere).toHaveCount(0)
    await frames()
    await expect(edit).toBeFocused()
  })

  await test.step('保存は届いたが応答だけ失われ、もう一度の保存が衝突した：［この画面の入力で保存する］の後、帯は「保存しました」になり、フォーカスは保存の状態の文に残る', async () => {
    let lose = true
    await page.route(draftUrl, async (route) => {
      if (!lose) return route.continue()
      lose = false
      await route.fetch()
      await route.abort('connectionfailed')
    })
    await box('O').fill('架空の所見')
    await expect(failure).toHaveCount(1)
    await save.focus() // 欄を離れたときの保存が、前の revision のまま送られて衝突する
    const mine = page.getByRole('button', { name: 'この画面の入力で保存する' })
    await expect(mine).toBeVisible()
    await expect(state).toHaveText('保存できませんでした（上の知らせを見てください）')
    await frames()
    // 前の保存の結果が分かっていないので、「別の画面で」とは言わない（#1521）
    await expect(page.locator(':focus')).toContainText('結果を確かめられなかった、この画面の保存かもしれません')
    await expect(failure).toHaveCount(0)
    await page.unroute(draftUrl)
    await mine.focus()
    await page.keyboard.press('Enter')
    await expect(state).toHaveText(saved)
    await expect(save).toBeDisabled()
    await frames()
    await expect(state).toBeFocused()
    expect((await draft()).objective).toBe('架空の所見')
  })

  await test.step('別の画面で違う内容が保存されていて衝突した：［この画面の入力で保存する］の後、自動の保存ができても、フォーカスは保存の状態の文に残る', async () => {
    const now = await draft()
    await apiOk(page, 'PUT', `/api/records/${now.recordId}/draft`, {
      patientId: patient.patientId, encounterId, versionNumber: now.versionNumber, attemptNumber: now.attemptNumber, expectedRevision: now.revision,
      clinicalAt: now.clinicalAt, subjective: now.subjective, objective: now.objective, assessment: '別の画面の評価', plan: now.plan,
    })
    await box('A').fill('この画面の評価')
    const mine = page.getByRole('button', { name: 'この画面の入力で保存する' })
    await expect(mine).toBeVisible()
    await expect(state).toHaveText('保存できませんでした（上の知らせを見てください）')
    await frames()
    await expect(page.locator(':focus')).toContainText('この画面の入力は、まだ保存されていません')
    await mine.click()
    await frames()
    await expect(state).toBeFocused()
    await expect(state).toHaveText(saved)
    await frames()
    await expect(state).toBeFocused()
    expect((await draft()).assessment).toBe('この画面の評価')
  })

  await test.step('通信が切れている間に［状態を戻す］を押した：窓は開かず、フォーカスは［状態を戻す］に戻る', async () => {
    await page.route(draftUrl, (route) => route.abort('connectionfailed'))
    await box('P').fill('架空の計画')
    const revert = page.getByRole('button', { name: '状態を戻す' })
    await revert.click()
    await expect(failure).toHaveCount(1)
    await expect(revert).toBeEnabled()
    await frames()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(revert).toBeFocused()
    await page.unroute(draftUrl)
    await save.click()
    await expect(state).toHaveText(saved)
    expect((await draft()).plan).toBe('架空の計画')
  })
})
