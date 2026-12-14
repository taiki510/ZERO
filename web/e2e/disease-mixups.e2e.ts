// 病名の画面の取り違えの通し試験（#544。リスクA。docs/specs/diseases-ui.md 3節の最後・13.1 の最後）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる（web/e2e/prescription-mixups.e2e.ts と同じ形）。
//   HZ-125・DU-1：2つのタブで同じ読みの別の患者 P1・P1' の診察画面を開き、P1' のタブで病名を付けて確定しても P1 に病名ができない。逆も同じ。
//     加えて、片方のタブの付ける要求がもう片方の患者を名指ししてしまう（古い画面のまね）と、サーバーが断り（409 disease-context-mismatch）、
//     画面は「合いません」と出して操作を止め、どちらにも病名ができない（DU-4）。
//   DU-3：同じタブで P1 の病名の面を開き、P1 の一覧の読みの応答を遅らせたまま P1' に切り替え、P1 の応答を届かせても P1' の面に P1 の病名が出ない。
// 病名の書き込みの API の形は API の試験（tests/Zero.Api.Tests/Orders/）が受け持つ。ここでは「画面から出る要求」と「画面に出るもの」を見る。
// 架空の患者だけを使う（同じ読みのカナを2人に付け、ほかの試験と重ならないよう毎回ちがう値にする）。画面の大きさは 1366×768。
// 開発用の架空の病名のマスタ（zero-fictional-disease-master-2026.12.1.json。出典 ZERO架空マスタ）の病名を、画面の検索で選ぶ。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Locator, Page } from '@playwright/test'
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
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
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
const panel = (page: Page) => page.getByRole('tabpanel')

type Visit = { kana: string; number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API）：医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。kana を渡すと同じ読みの患者を作る。 */
async function prepareVisit(page: Page, kana: string, birthDate: string, name: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null })
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null,
      duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates },
    })
  } else {
    expect(first.status).toBeLessThan(400)
  }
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
  return { kana, number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
}

async function startExamination(page: Page): Promise<void> {
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

async function openDiseaseTab(page: Page): Promise<Locator> {
  // #666：参照の面にも［病名・既往歴］のタブがあるので、指示の面（tablist「指示の面」）の［病名］を選ぶ（experience-design.md 5.2）
  const orderTabs = page.getByRole('tablist', { name: '指示の面' })
  await orderTabs.getByRole('tab', { name: /^病名/ }).click()
  await expect(orderTabs.getByRole('tab', { name: /^病名/ })).toHaveAttribute('aria-selected', 'true')
  return panel(page)
}

/** 病名の面で、マスタから病名を選んで確定の確かめまで進め、確定する。 */
async function addDisease(page: Page, visit: Visit, search: string, name: string): Promise<void> {
  const p = await openDiseaseTab(page)
  await p.getByRole('button', { name: '病名を付ける' }).click()
  await p.getByRole('combobox', { name: '病名' }).fill(search)
  await p.getByRole('option', { name: new RegExp(`^${name}`) }).click()
  await p.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '病名を付ける' })
  await expect(dialog).toContainText(`患者ID ${visit.number}`)
  await expect(dialog).toContainText(name)
  await dialog.getByRole('button', { name: '確定する' }).click()
}

async function diseasesOf(page: Page, encounterId: string): Promise<{ patientId: string; current: { displayName: string }[] }> {
  return (await apiOk(page, 'GET', `/api/encounters/${encounterId}/diseases`)) as unknown as { patientId: string; current: { displayName: string }[] }
}

test("HZ-125・DU-1・DU-4：2つのタブで同じ読みの P1・P1' の診察画面を開き、P1' のタブで付けた病名は P1 にできず、逆も同じ。名指しを取り違えた要求はどちらにも書かれない", async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-05-05', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-05-06', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await openExam(page, p1)
  await startExamination(page)
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openExam(tab2, p1dash)
  await startExamination(tab2)

  // ① P1' のタブで「本態性高血圧症」を付ける。P1 には病名ができない
  await addDisease(tab2, p1dash, '本態', '本態性高血圧症')
  await expect(panel(tab2).getByText(/確定しました/)).toBeVisible()
  expect((await diseasesOf(page, p1dash.encounterId)).current.map((d) => d.displayName)).toEqual(['本態性高血圧症'])
  expect((await diseasesOf(page, p1.encounterId)).current).toHaveLength(0)

  // ② 逆：開いたままの P1 のタブで「2型糖尿病」を付ける。P1' の病名は増えない
  await addDisease(page, p1, '2型', '2型糖尿病')
  await expect(panel(page).getByText(/確定しました/)).toBeVisible()
  expect((await diseasesOf(page, p1.encounterId)).current.map((d) => d.displayName)).toEqual(['2型糖尿病'])
  expect((await diseasesOf(page, p1dash.encounterId)).current.map((d) => d.displayName)).toEqual(['本態性高血圧症'])

  // ③ P1 のタブの付ける要求が P1' の患者を名指ししてしまう（古い画面のまね）：サーバーが断り、画面は操作を止める。どちらにも病名が増えない
  await page.route('**/api/encounters/*/diseases', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const body = route.request().postDataJSON() as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: p1dash.patientId }) })
  })
  await addDisease(page, p1, '脂質', '脂質異常症')
  await expect(panel(page).getByText(/この画面は、開いている患者・受付と合いません/)).toBeVisible()
  await expect(panel(page).getByRole('button', { name: '内容を確かめて確定する' })).toBeDisabled()
  await page.unroute('**/api/encounters/*/diseases')
  expect((await diseasesOf(page, p1.encounterId)).current).toHaveLength(1)
  expect((await diseasesOf(page, p1dash.encounterId)).current).toHaveLength(1)

  // ④ P1' のタブを読み直しても、P1 の病名は出ない
  await tab2.reload()
  await openExam(tab2, p1dash)
  const tab2Panel = await openDiseaseTab(tab2)
  await expect(tab2Panel.getByText('本態性高血圧症').first()).toBeVisible()
  await expect(tab2Panel.getByText('2型糖尿病')).toHaveCount(0)
})

test("DU-3：P1 の病名の一覧の読みの応答を遅らせたまま同じタブで P1' に切り替え、P1 の応答を届かせても P1' の面に P1 の病名が出ない", async ({ page }) => {
  test.setTimeout(180000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-05-07', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-05-08', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  // 準備（API）：P1 に病名を1つ付けておく
  const m = (await apiOk(page, 'GET', '/api/order-masters/diseases?q=%E8%84%82%E8%B3%AA&limit=5')) as { items: { releaseId: string; code: string }[] }
  await apiOk(page, 'POST', `/api/encounters/${p1.encounterId}/diseases`, {
    requestId: crypto.randomUUID(),
    patientId: p1.patientId,
    disease: { name: { coded: true, releaseId: m.items[0].releaseId, code: m.items[0].code }, modifiers: [], startedOn: '2026-01-01', suspected: false, primary: true, outcome: { kind: 'none' } },
  })

  // P1 の一覧の読みを止めておく
  let releaseP1: (() => void) | null = null
  const held = new Promise<void>((resolve) => {
    releaseP1 = resolve
  })
  await page.route(`**/api/encounters/${p1.encounterId}/diseases*`, async (route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    await held
    await route.fulfill({ response })
  })
  await openExam(page, p1)
  await openDiseaseTab(page)
  await expect(panel(page).getByText('病名を読み込んでいます…')).toBeVisible()

  // 同じタブで P1' を開き、病名の面に移る。その後に P1 の応答を届かせる
  await openExam(page, p1dash)
  const p = await openDiseaseTab(page)
  await expect(p.getByText(/病名はまだありません/)).toBeVisible()
  releaseP1!()
  await page.waitForTimeout(500)
  await expect(p.getByText('脂質異常症')).toHaveCount(0)
  await expect(p.getByText(new RegExp(`患者ID ${p1dash.number}`)).first()).toBeVisible()
  await page.unroute(`**/api/encounters/${p1.encounterId}/diseases*`)
})
