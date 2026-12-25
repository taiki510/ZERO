// 記録の取消と書き直しの通し試験（#422、リスクA。docs/specs/record-corrections.md 12.2・16節）。本物のブラウザと手元で起動したアプリで確かめる。
//   HZ-108・REQ-323：同じ読みの P1・P1' で、P1' の受付に誤って確定した記録を画面から取消し、同じ日の P1 の受付に書き直して確定する。
//   P1' の記録は取消の印つきで残り（4欄は既定で畳む。RC-5、HZ-121）、P1 の記録には写した元が残る。取消は書き直しではないと知らせる（HZ-118）。
// API の形は受入テスト（tests/Zero.Api.Tests/Records/Issue422*）が受け持つ。ここでは画面から出る要求と画面の見せ方を見る。
// 架空の患者だけを使う（カナは毎回ちがう値にする）。画面の大きさは 1366×768（診療所の標準の端末）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep HZ-108（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  return { status: response.status(), json: (await response.json()) as Json }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

type Visit = { number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API）：医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。 */
async function prepareVisit(page: Page, name: string, kana: string, birthDate: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null })
  const physician = options.physicians.find((p) => p.displayName === '架空 医師')
  expect(physician, '担当医 dev-doctor が受付の選択肢にない').toBeDefined()
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: physician!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  return { number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

/** 受付一覧から、その患者（患者番号で選ぶ。同じ読みの2人がいる）の受付の診察画面を開き、診察を始める。 */
async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
  const start = page.getByRole('button', { name: '診察を始める' })
  if (await start.isVisible()) await start.click()
}

async function finalizeByScreen(page: Page): Promise<void> {
  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await dialog.getByRole('button', { name: '確定する' }).click()
  await expect(page.getByText(/確定しました/)).toBeVisible()
}

test('HZ-108・REQ-323 の1〜4：P1\' の受付に誤って確定した記録を画面から取消し、同じ日の P1 の受付に書き直す。P1\' の記録は取消の印つきで畳まれて残り、P1 の記録に写した元が残る', async ({ page }) => {
  test.setTimeout(240000)
  const kana = uniqueKana()
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1b = await prepareVisit(page, '試験 太朗', kana, '1980-04-03') // P1'（同じ読み・生年月日が違う）
  const p1 = await prepareVisit(page, '試験 太郎', kana, '1975-04-05')
  await logout(page)

  // ① 医師が P1 の診察を、誤って P1' の受付に書いて確定する。
  await loginByScreen(page, 'dev-doctor')
  await openExam(page, p1b)
  await page.getByLabel('S（患者の訴え）').fill('P1の診察：架空の訴え')
  await page.getByLabel('O（診察・検査で分かったこと）').fill('架空の所見')
  await finalizeByScreen(page)

  // ② 画面から取消す。取消は書き直しではないことを、理由の欄より前に読む。
  await page.getByRole('button', { name: '取消にする' }).click()
  const voidDialog = page.getByRole('dialog', { name: '記録を取消にする' })
  // 開いた直後に見出しと対象の患者が見え、［やめる］［取消にする］も見える（16.5、16.15.3 の2）。
  await expect(voidDialog.getByRole('heading', { name: '記録を取消にする' })).toBeFocused()
  await expect(voidDialog.getByRole('heading', { name: '記録を取消にする' })).toBeInViewport({ ratio: 1 })
  await expect(voidDialog.getByText(new RegExp(`患者ID ${p1b.number}`))).toBeInViewport({ ratio: 1 })
  await expect(voidDialog.getByRole('button', { name: 'やめる' })).toBeInViewport({ ratio: 1 })
  await expect(voidDialog.getByRole('button', { name: '取消にする' })).toBeInViewport({ ratio: 1 })
  await expect(voidDialog).toContainText('取消は、正しい患者への書き直しではありません。')
  await expect(voidDialog.getByRole('button', { name: '取消にする' })).toBeDisabled()
  await voidDialog.getByLabel(/取消の理由/).fill('架空の理由：P1 の診察を P1\' の受付に書いた')
  await voidDialog.getByRole('button', { name: '取消にする' }).click()
  await expect(page.getByText(/正しい患者への書き直しはまだです/)).toBeVisible()

  // P1' の受付の記録の一覧：取消した記録の4欄は既定で畳まれ、見出しに取消と理由が出る（RC-5）。
  const card = page.locator('article.finalized-record').filter({ hasText: '記録1' })
  await expect(card).toContainText('取消（取消：')
  await expect(card).toContainText('架空の理由：P1 の診察を P1\' の受付に書いた')
  await expect(card).not.toContainText('P1の診察：架空の訴え')
  await card.getByRole('button', { name: '取消した内容を開く' }).click()
  await expect(card).toContainText('取消した記録です。有効な記録ではありません')
  await expect(card).toContainText('P1の診察：架空の訴え')
  const wrong = (await apiOk(page, 'GET', `/api/encounters/${p1b.encounterId}/records`)) as { finalizedVersions: { recordId: string; voiding: Json | null }[] }
  expect(wrong.finalizedVersions).toHaveLength(1)
  expect(wrong.finalizedVersions[0]!.voiding).not.toBeNull()
  const wrongRecord = wrong.finalizedVersions[0]!.recordId

  // ③ 同じ日の P1 の受付を開き、取消した記録を写して書き直す（写す元の患者は段W1 の表の行に出る）。
  //   キーボードだけで通す（16.7・16.11）：入口は4欄の上で見え、開いた段は画面に入り、一覧の1行目にフォーカスが来る。
  await openExam(page, p1)
  // 候補は、同じ医師が同じ診療日に取消してまだ書き直していない記録の全部。通し試験は DB と利用者を分け合うので、
  // ほかの試験が取消したままの記録も並ぶ（#1180）。件数ではなく、この試験が取消した記録の有無で確かめる。
  const sourceIds = async () =>
    ((await apiOk(page, 'GET', `/api/records/rewrite-sources?encounterId=${p1.encounterId}`)).items as { recordId: string }[]).map((i) => i.recordId)
  expect(await sourceIds()).toContain(wrongRecord)
  const entry = page.getByRole('button', { name: '取消した記録を写して書き直す' })
  await expect(entry).toBeInViewport()
  await entry.focus()
  await page.keyboard.press('Enter')
  const panel = page.getByRole('region', { name: /取消した記録から書き直す/ })
  await expect(panel).toContainText(`書き直す先（この受付）：患者ID ${p1.number}`)
  await expect(panel.getByRole('row').filter({ hasText: p1b.number })).toHaveCount(1)
  await expect(panel.getByRole('radio').first()).toBeFocused()
  await expect(panel.getByRole('heading', { name: /取消した記録から書き直す/ })).toBeInViewport({ ratio: 1 })
  await page.keyboard.press('Tab')
  await expect(panel.getByRole('button', { name: 'この記録を写す' })).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(page.getByText(/取消した記録から写した文章です/)).toBeInViewport({ ratio: 1 })
  await expect(page.getByLabel('S（患者の訴え）')).toBeFocused()
  await expect(page.getByLabel('S（患者の訴え）')).toHaveValue('P1の診察：架空の訴え')
  await finalizeByScreen(page)

  // P1 の記録に写した元が残り、取消は候補から消える（1つの取消から生きている書き直しは1つ）。
  const right = (await apiOk(page, 'GET', `/api/encounters/${p1.encounterId}/records`)) as { finalizedVersions: { rewriteOf: { recordId: string } | null; subjective: string }[] }
  expect(right.finalizedVersions).toHaveLength(1)
  expect(right.finalizedVersions[0]!.rewriteOf?.recordId).toBe(wrongRecord)
  expect(right.finalizedVersions[0]!.subjective).toBe('P1の診察：架空の訴え')
  expect(await sourceIds()).not.toContain(wrongRecord)
  await expect(page.locator('article.finalized-record').filter({ hasText: '記録1' })).toContainText('書き直し（取消した記録から写した）')

  // P1' の過去の記録：取消は既定で出ず、「取消を表示」で印つきで出る（API で確かめる）。
  expect(((await apiOk(page, 'GET', `/api/record-history/${p1b.patientId}`)).records as unknown[]).length).toBe(0)
  const withVoided = (await apiOk(page, 'GET', `/api/record-history/${p1b.patientId}?includeVoided=true`)).records as { voiding: Json | null }[]
  expect(withVoided).toHaveLength(1)
  expect(withVoided[0]!.voiding).not.toBeNull()
  await logout(page)

  // ④ 医事職員の受付一覧：P1' の受付に「記録はすべて取消」の印が出て、会計連携は「送れない」と出し、画面の［受付を取り消す］で取り消せる（16.9）。
  await loginByScreen(page, 'dev-clerk')
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const wrongRow = page.getByRole('row').filter({ hasText: p1b.number })
  await expect(wrongRow).toContainText('要対応：記録はすべて取消')
  await expect(wrongRow).toContainText('送れない（確定した記録がない）')
  await expect(page.getByRole('row').filter({ hasText: p1.number })).not.toContainText('要対応：記録はすべて取消')
  await wrongRow.click()
  const band = page.getByRole('region', { name: '選んだ行の操作' })
  await expect(band).toContainText(`患者ID ${p1b.number}`)
  await expect(band).toContainText('この受付の医師の記録はすべて取消されています。')
  await band.getByRole('button', { name: '受付を取り消す' }).click()
  const cancelDialog = page.getByRole('dialog', { name: '受付を取り消す' })
  await expect(cancelDialog).toContainText(`患者ID ${p1b.number}`)
  await expect(cancelDialog).toContainText('この受付の医師の記録は、すべて取消されています')
  await cancelDialog.getByLabel(/取り消す理由/).fill('架空の理由：来院していない患者の受付')
  await cancelDialog.getByRole('button', { name: '取消にする' }).click()
  await expect(page.getByText(new RegExp(`受付を取り消しました：患者ID ${p1b.number}`))).toBeVisible()
  await expect(wrongRow).toContainText('取消')
  await expect(wrongRow).not.toContainText('要対応：記録はすべて取消')
})
