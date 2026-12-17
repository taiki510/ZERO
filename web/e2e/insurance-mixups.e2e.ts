// 保険の画面の取り違えの通し試験（#90。リスクA。docs/specs/insurance.md 13.6節の HZ-013）。本物のブラウザと手元で起動したアプリで、次の2つを確かめる。
//   13.6 の1：2つのタブで別の患者（P1・P2）を開き、P1 のタブから記録・資格確認・直す・取り消すを送ると、P1 にだけ書かれ、P2 の保険が1件も変わらない。
//            入力の段とダイアログの見出しに P1 の氏名と患者IDが出る（UI-3-7）。
//   13.6 の2：書き込みの本文の patientId を別の患者に書き換えて実際のサーバーに送ると、409 patient-mismatch の文が出て、入力が読むだけで残り、
//            どちらの患者にも何も書かれない（応答を差し替えるのでなく、要求の本文を書き換えて送る）。
// 書き込みの API の形は API の受入テスト（Issue90InsuranceTests）が受け持つ。ここでは「画面から出る要求」が守られることを見る。
// 架空の患者・番号だけを使う（番号は insurance.md 8.4節の作り方：都道府県に当たる桁を 00 にする）。画面の大きさは 1366×768。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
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

type Patient = { patientId: string; number: string; name: string }

/** 準備（流れの外。API）：架空の患者を1人登録し、主保険を1件記録する。 */
async function preparePatient(page: Page, name: string, insuredNumber: string): Promise<Patient> {
  const patient = await apiOk(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(),
    name,
    nameKana: uniqueKana(),
    birthDate: '1975-04-05',
    sex: 'female',
    postalCode: null,
    address: null,
    phone: null,
  })
  const patientId = String(patient.patientId)
  await apiOk(page, 'POST', `/api/patients/${patientId}/insurances`, {
    patientId,
    requestId: crypto.randomUUID(),
    kind: 'medical',
    insurerNumber: '06000003',
    insuredSymbol: 'カクウ１',
    insuredNumber,
    insuredBranch: '00',
    insuredRelationship: 'insured',
    payerNumber: null,
    recipientNumber: null,
    validFrom: '2026-04-01',
    validTo: null,
  })
  return { patientId, number: String(patient.patientNumber).padStart(7, '0'), name: String(patient.name ?? name) }
}

/** その患者の保険（取り消した件・版の履歴・確かめの記録を含む）。準備と確かめのための読み（閲覧の記録が1件残る）。 */
async function insurancesOf(page: Page, patientId: string): Promise<Json[]> {
  const r = await apiOk(page, 'GET', `/api/patients/${patientId}/insurances?include=history`)
  return r.insurances as Json[]
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

async function openByNumber(page: Page, number: string): Promise<void> {
  await nav(page).getByRole('button', { name: '患者を探す（F2）' }).click()
  await page.getByLabel('患者ID', { exact: true }).fill(number)
  await page.keyboard.press('Enter')
  await page.getByRole('row', { name: new RegExp(`患者ID ${number}`) }).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${number}`) })).toBeVisible()
}

/** 画面Cの節I（見出し「保険・資格確認（HH:MM 時点）」の枠）。読み終えるまで待つ。 */
async function sectionI(page: Page) {
  const s = page.getByRole('region', { name: /^保険・資格確認/ })
  await expect(s.getByRole('heading', { name: /主保険（\d+件）/ })).toBeVisible()
  return s
}

test('HZ-013（13.6 の1）：2つのタブで古いタブから記録・資格確認・直す・取り消すを送ると表示中の患者にだけ入り別の患者の保険は変わらない', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1 = await preparePatient(page, '試験 春子', '1234')
  const p2 = await preparePatient(page, '試験 夏子', '0099')
  const p2Before = JSON.stringify(await insurancesOf(page, p2.patientId))

  // タブ1で P1、タブ2で P2 を開く（同じ利用者・同じ Cookie の2つのタブ）。
  await openByNumber(page, p1.number)
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openByNumber(tab2, p2.number)
  await sectionI(tab2)
  await page.bringToFront()
  const s1 = await sectionI(page)

  // 1. 記録（公費）：入力の段の見出しは P1。
  await s1.getByRole('button', { name: '公費を記録する' }).click()
  await expect(s1.getByRole('heading', { name: new RegExp(`公費を記録する：.*（患者ID ${p1.number}）`) })).toBeVisible()
  await s1.getByLabel(/^公費負担者番号/).fill('54000004')
  await s1.getByRole('button', { name: '記録する', exact: true }).click()
  await expect(s1.getByText(/記録しました（/)).toBeVisible()

  // 2. 資格確認（主保険の件）。
  await s1.getByRole('button', { name: '資格確認を記録する' }).first().click()
  await s1.getByLabel('方法').selectOption({ label: '電子資格確認' })
  await s1.getByRole('button', { name: '記録する', exact: true }).click()
  await expect(s1.getByText(/資格確認：\d{4}\/\d{2}\/\d{2} 電子資格確認/)).toBeVisible()

  // 3. 直す（主保険）：段とダイアログの見出しも P1。
  await s1.getByRole('button', { name: '直す', exact: true }).first().click()
  await expect(s1.getByRole('heading', { name: new RegExp(`主保険を直す：.*（患者ID ${p1.number}）`) })).toBeVisible()
  await s1.getByLabel(/^番号/).fill('1235')
  await s1.getByRole('button', { name: '訂正を確かめる' }).click()
  const correct = page.getByRole('dialog')
  await expect(correct).toContainText(p1.number)
  await expect(correct).not.toContainText(p2.number)
  await correct.getByRole('button', { name: '訂正する' }).click()
  await expect(s1.getByText('訂正あり（第2版）')).toBeVisible()

  // 4. 取り消す（公費）。
  await s1.getByRole('button', { name: '取り消す', exact: true }).last().click()
  const retract = page.getByRole('dialog')
  await expect(retract).toContainText(p1.number)
  await retract.getByLabel(/^理由/).fill('同じ保険を二重に記録した')
  await retract.getByRole('button', { name: '取り消す', exact: true }).click()
  await expect(s1.getByRole('heading', { name: /取り消した保険（レセコンとの確かめ待ち 1件）/ })).toBeVisible()

  // P1 にだけ書かれた：主保険は2版（訂正）と確かめの記録1件、公費は2版（取消）。
  const p1After = await insurancesOf(page, p1.patientId)
  const versions = (i: Json) => ((i.history as Json).versions as Json[]).length
  const medical = p1After.find((i) => i.kind === 'medical')!
  const publicExpense = p1After.find((i) => i.kind === 'public_expense')!
  expect(versions(medical)).toBe(2)
  expect(((medical.history as Json).verifications as Json[]).length).toBe(1)
  expect(versions(publicExpense)).toBe(2)
  expect((publicExpense.currentVersion as Json).status).toBe('retracted')
  // P2 の保険（件・版・確かめの行）は1件も変わらない。
  expect(JSON.stringify(await insurancesOf(page, p2.patientId))).toBe(p2Before)
  // タブ2は P2 のまま（P1 の番号を出さない）。
  await tab2.bringToFront()
  await expect(tab2.getByRole('heading', { name: new RegExp(`患者ID ${p2.number}`) })).toBeVisible()
  await expect(tab2.getByRole('region', { name: /^保険・資格確認/ })).not.toContainText('番号 1235')
  await tab2.close()
})

test('HZ-013（13.6 の2）：本文の患者をずらして実際のサーバーに送ると409の文が出て入力が読むだけで残りどちらの患者にも書かれない', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1 = await preparePatient(page, '試験 春子', '1234')
  const p2 = await preparePatient(page, '試験 夏子', '0099')
  const before = [JSON.stringify(await insurancesOf(page, p1.patientId)), JSON.stringify(await insurancesOf(page, p2.patientId))]

  await openByNumber(page, p1.number)
  const s = await sectionI(page)
  // 画面が送る記録の要求の本文の patientId を P2 に書き換えて、そのまま実際のサーバーに送る（パスは P1 のまま）。
  await page.route(`**/api/patients/${p1.patientId}/insurances`, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const body = JSON.parse(route.request().postData() ?? '{}') as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: p2.patientId }) })
  })
  await s.getByRole('button', { name: '主保険を記録する' }).click()
  await s.getByLabel(/^保険者番号/).fill('06000011')
  await s.getByLabel(/^番号/).fill('0042')
  await s.getByRole('radio', { name: '本人' }).check()
  await s.getByRole('button', { name: '記録する', exact: true }).click()

  await expect(page.getByText('この画面は、開いている患者と合いません。記録していません。患者を開き直してください。')).toBeVisible()
  // 入力は読むだけで残る（選んで写せる）。患者を推し量って送り直す操作は置かない。
  await expect(s.getByLabel(/^番号/)).toHaveValue('0042')
  await expect(s.getByLabel(/^番号/)).toHaveAttribute('readonly', '')
  await expect(s.getByRole('button', { name: /送り直す|記録されたか確かめる/ })).toHaveCount(0)
  await expect(s.getByRole('button', { name: '記録する', exact: true })).toHaveCount(0)
  await page.unroute(`**/api/patients/${p1.patientId}/insurances`)
  // どちらの患者にも何も書かれていない。
  expect(JSON.stringify(await insurancesOf(page, p1.patientId))).toBe(before[0])
  expect(JSON.stringify(await insurancesOf(page, p2.patientId))).toBe(before[1])
})
