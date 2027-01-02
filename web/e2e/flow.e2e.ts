// 一本の流れの通し試験（#247。M2.5 の終了条件1、リスクB。docs/status/ROADMAP.md の「一本の流れ」）。
// 医事職員（dev-clerk）と医師（dev-doctor）が、画面の操作だけで
//   患者を探して選ぶ → 受付 → 診察を始める → SOAP の下書き → 確定 → 会計連携に送信 → 受理
// を通す。患者の登録だけは準備として API で行う（流れの最初は「探して選ぶ」）。それ以外はすべて画面から押す。
// 2本目は、模擬の相手が「届いたかどうか分からない」を返す場合（レセコンの患者番号 99007：送信も1回目の照会も不明、2回目の照会で見つかる）で、
// 照会 → 状態の更新 → 二重に登録しないこと（送信の記録が増えても、受理の後は送れず、送り直しの操作も出ないこと）まで確かめる。
// 模擬の相手に何件登録されたかはブラウザからは見えない。その1件だけの確認は API の受入テスト（B-05。Issue246BillingLinkAcceptanceTests）が受け持つ。
// 99007 は1つの医療機関で1人にしか付けられない（billing-link.md 10.2）。同じ手元のアプリ（DB）で2回流すと2本目は対応づけで断られるので、
// その場合は scripts/dev-app.sh destroy の後で up し直す（CI は毎回新しい環境）。
// 画面の大きさは 1366×768（診療所の標準の端末。受入条件3）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { snap } from './support/album.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Record<string, unknown> }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  return { status: response.status(), json: (await response.json()) as Record<string, unknown> }
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

/** 撮影集（#665）の場面を撮る。1本目の試験だけが撮る（2本目は同じ場面が続くため）。ふだんの通し試験では何もしない。 */
type Shoot = (name: string) => Promise<void>
const noShots: Shoot = async () => {}
const shotsOf = (page: Page): Shoot => (name) => snap(page, name)

/** 準備：架空の患者を1人登録する（流れの外。API）。患者IDを返す。 */
async function prepare(page: Page, kana: string): Promise<{ number: string; patientId: string }> {
  const r = await api(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(),
    name: '架空 通し',
    nameKana: kana,
    birthDate: '1975-04-05',
    sex: 'female',
    postalCode: null,
    address: null,
    phone: null,
  })
  expect(r.status).toBeLessThan(400)
  return { number: String(r.json.patientNumber).padStart(7, '0'), patientId: String(r.json.patientId) }
}

/** 医事職員：患者を探して選び、受付する。 */
async function searchAndAccept(page: Page, kana: string, number: string, shoot: Shoot = noShots): Promise<string> {
  await nav(page).getByRole('button', { name: '患者を探す（F2）' }).click()
  await page.getByLabel('カナ（先頭から）').fill(kana)
  await page.getByRole('button', { name: '探す', exact: true }).click()
  const found = page.getByRole('row', { name: new RegExp(`患者ID ${number}`) })
  await expect(found).toHaveCount(1)
  await shoot('patient-search')
  await found.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${number}`) }).first()).toBeVisible()
  // 開いている患者は帯に常に出る（#88）。
  await expect(page.getByRole('banner')).toContainText(number)

  await page.getByRole('button', { name: '受付する', exact: true }).click()
  const panel = page.getByRole('region', { name: /受付を作る/ })
  await panel.getByRole('radio', { name: '内科', exact: true }).check()
  await panel.getByLabel('担当医*').selectOption({ index: 1 })
  await panel.getByRole('radio', { name: '初診' }).check()
  // この患者の本日の予約と受付を読み終えるまで、段は Enter を受け付けない（#714。reception.e2e.ts と同じ）
  await expect(panel.getByRole('button', { name: '受付する', exact: true })).toBeEnabled()
  await shoot('reception-create')
  const created = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/encounters')
  await panel.getByRole('radio', { name: '初診' }).press('Enter')
  const encounterId = String(((await (await created).json()) as { encounterId: string }).encounterId)
  await expect(page.getByText(new RegExp(`受付しました：患者ID ${number}`))).toBeVisible()
  await shoot('reception-done')
  return encounterId
}

/** 医師：受付一覧から診察画面を開き、診察を始め、SOAP を書いて保存し、確かめて確定する。 */
async function examine(page: Page, kana: string, number: string, shoot: Shoot = noShots): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: kana })
  await expect(row).toContainText('受付済み')
  await shoot('reception-list')
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${number}`) })).toBeVisible()
  await page.getByRole('button', { name: '診察を始める' }).click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
  await shoot('exam-started')

  await page.getByLabel('S（患者の訴え）').fill('架空の訴え：数日前からのだるさ')
  await page.getByLabel('O（診察・検査で分かったこと）').fill('架空の所見：特記なし')
  await page.getByLabel('A（評価）').fill('架空の評価：経過をみる')
  await page.getByLabel('P（計画）').fill('架空の計画：1週間後に再診')
  // 欄を離れると自動でも保存される。保存の操作は、保存されていない変更があるときだけ押せる（自動の保存が先に済んでいれば押さない）。
  const saveButton = page.getByRole('button', { name: '下書きを保存する' })
  await expect(async () => {
    if (await saveButton.isEnabled()) await saveButton.click({ timeout: 1000 })
    await expect(page.locator('.save-state')).toContainText('保存しました', { timeout: 2000 })
  }).toPass({ timeout: 30000 })
  await expect(saveButton).toBeDisabled()
  await shoot('soap-draft-saved')

  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toContainText(`患者ID ${number}`)
  await expect(dialog).toContainText('架空の計画：1週間後に再診')
  await shoot('record-confirm-dialog')
  await dialog.getByRole('button', { name: '確定する' }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByText(/記録：確定（確定：/)).toBeVisible()
  await expect(page.getByText('診察終了', { exact: true }).first()).toBeVisible()
  // 確定した版は画面からも書き換えられない：入力欄は出ない。
  await expect(page.getByLabel('S（患者の訴え）')).toHaveCount(0)
  await shoot('record-confirmed')
}

/** 医事職員：会計連携を開いて、レセコンの患者番号を対応づける。送信の確かめの画面を開く直前まで。 */
async function openBillingAndLink(page: Page, kana: string, number: string, external: string, shoot: Shoot = noShots): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: kana })
  await expect(row).toContainText('診察終了')
  await expect(row).toContainText('未送信')
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${number}`) })).toBeVisible()
  await page.getByRole('textbox', { name: 'レセコンの患者番号' }).fill(external)
  await page.getByRole('button', { name: '対応づける…' }).click()
  const linkDialog = page.getByRole('dialog', { name: 'レセコンの患者番号を対応づける' })
  await expect(linkDialog).toContainText(/ZERO の患者：.+/)
  await expect(linkDialog.locator('[data-part="dialog-patient"]')).toContainText(`患者ID ${number}`)
  await shoot('billing-link-dialog')
  await linkDialog.getByRole('button', { name: '対応づける', exact: true }).click()
  // 99007 のような故障の値は、1つの医療機関で1人にしか付けられない。同じ環境で2回流したときは、原因が分かるように止める。
  const alreadyUsed = page.getByText(/既に別の患者に対応づけられています/)
  const linked = page.getByText(/未確認：対応づけたときは、レセコンの患者と照らし終えていません/)
  await expect(alreadyUsed.or(linked)).toBeVisible()
  if (await alreadyUsed.isVisible()) {
    throw new Error(`レセコンの患者番号 ${external} は、この環境で既に使われています。scripts/dev-app.sh destroy の後で up し直してください`)
  }
  await expect(page.getByText(/未確認：対応づけたときは、レセコンの患者と照らし終えていません/)).toBeVisible()
}

async function send(page: Page, external: string, shoot: Shoot = noShots): Promise<void> {
  const state = page.getByRole('region', { name: /2\. 来院/ })
  await state.getByRole('button', { name: '送信の内容を確かめる…' }).click()
  const dialog = page.getByRole('dialog', { name: '会計連携に送信する' })
  await expect(dialog).toContainText(`送る内容：レセコンの患者番号 ${external}（未確認）`)
  await expect(dialog).toContainText('確定した記録：あり')
  await shoot('billing-send-dialog')
  await dialog.getByRole('button', { name: '送信する' }).click()
  await expect(dialog).toBeHidden()
}

test('M2.5 一本の流れ：患者を探して選び→受付→診察→SOAPの下書き→確定→送信→受理（医事職員と医師）', async ({ page }) => {
  test.setTimeout(240000)
  const shoot = shotsOf(page)
  await page.goto('/')
  await page.getByRole('form', { name: 'ログイン' }).waitFor()
  await shoot('login')
  await loginByScreen(page, 'dev-clerk')
  // 帯に、利用者の氏名・職種とロック・ログアウトが出る（#185）。
  await expect(page.getByRole('banner')).toContainText('事務')
  const kana = uniqueKana()
  const { number } = await prepare(page, kana)
  const encounterId = await searchAndAccept(page, kana, number, shoot)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await examine(page, kana, number, shoot)
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  const external = `ZQ${Date.now().toString(36).toUpperCase()}`
  await openBillingAndLink(page, kana, number, external, shoot)
  // 本文の患者が受付の患者と違う送信は断られ、何も送られない（HZ-106。#246 の申し送り1）。画面はこの状態のまま、正しい送信ができる。
  const other = await prepare(page, uniqueKana())
  const mismatched = await api(page, 'POST', `/api/encounters/${encounterId}/billing-submissions`, { idempotencyKey: crypto.randomUUID(), patientId: other.patientId })
  expect(mismatched.status).toBe(409)
  await send(page, external, shoot)
  const state = page.getByRole('region', { name: /2\. 来院/ })
  await expect(state).toContainText(/レセコンが受け付けました（レセコンの受付：.+）。/)
  const ledger = page.getByRole('table', { name: /送信と照会の記録/ }).getByRole('row')
  await expect(ledger).toHaveCount(2)
  await expect(ledger.nth(1)).toContainText('受理')
  await shoot('billing-accepted')

  await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  const row = page.getByRole('row').filter({ hasText: kana })
  await expect(row).toContainText('会計待ち')
  await expect(row).toContainText('受理')
  await shoot('reception-list-after-billing')
})

test('REQ-503：相手が「不明」を返す流れ：送信が不明→照会も不明→もう一度の照会で受理。二重に登録しない', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const { number, patientId } = await prepare(page, kana)
  const encounterId = await searchAndAccept(page, kana, number)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await examine(page, kana, number)
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  const external = '99007'
  await openBillingAndLink(page, kana, number, external)
  const state = page.getByRole('region', { name: /2\. 来院/ })
  const ledger = page.getByRole('table', { name: /送信と照会の記録/ }).getByRole('row')

  // 送信：届いたかどうか分からない。送り直しは出ず、照会だけが出る（二重登録の防止）。
  await send(page, external)
  await expect(state).toContainText(/届いたかどうか分かりません/)
  await expect(state.getByRole('button', { name: '照会する' })).toBeVisible()
  await expect(state.getByRole('button', { name: /送り直しの内容を確かめる/ })).toHaveCount(0)
  await expect(state.getByRole('button', { name: '送信の内容を確かめる…' })).toHaveCount(0)
  await expect(ledger).toHaveCount(2)
  await expect(ledger.nth(1)).toContainText('不明')

  // 1回目の照会も不明：状態の文が変わり、まだ送り直せない。
  await state.getByRole('button', { name: '照会する' }).click()
  await expect(state).toContainText(/照会でも分かりませんでした/)
  await expect(ledger).toHaveCount(3)
  await expect(state.getByRole('button', { name: /送り直しの内容を確かめる/ })).toHaveCount(0)

  // 2回目の照会で、相手に既にあると分かり、受理になる。
  await state.getByRole('button', { name: '照会する' }).click()
  await expect(state).toContainText(/レセコンが受け付けました/)
  await expect(ledger).toHaveCount(4)
  await expect(ledger.nth(3)).toContainText('見つかった')
  await expect(state.getByRole('button')).toHaveCount(0)

  // 受理の後は、送信も送り直しも画面にない。API でも二重の送信は断られる。
  const again = await api(page, 'POST', `/api/encounters/${encounterId}/billing-submissions`, { idempotencyKey: crypto.randomUUID(), patientId })
  expect(again.status).toBe(409)

  await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  const row = page.getByRole('row').filter({ hasText: kana })
  await expect(row).toContainText('会計待ち')
  await expect(row).toContainText('受理')
})
