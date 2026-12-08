// 処方の画面の取り違えの通し試験（#421。リスクA）。実装より先に qa が書いた（実装前の受入テスト。画面がまだないので落ちる）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる（web/e2e/record-mixups.e2e.ts と同じ形）。
//   H2・HZ-101・HZ-001：2つのタブで同じ読みの別の患者 P1・P1' の診察画面を開き、P1' のタブで処方を確定しても P1 に処方ができない。逆も同じ。
//     加えて、片方のタブの確定の要求がもう片方の患者・受付を名指ししてしまう（古い画面のまね）と、サーバーが断り、どちらにも処方ができない。
//   REQ-402 の8・HZ-401：処方の入力の場所に患者のアレルギーの状態が常に出て、記録のない患者は「未確認」で、「なし」に見えない。
// 処方の書き込みの API の形は API の受入テスト（tests/Zero.Api.Tests/Orders/）が受け持つ。ここでは「画面から出る要求」が守られることを見る。
// 架空の患者だけを使う（同じ読みのカナを2人に付け、ほかの試験と重ならないよう毎回ちがう値にする）。画面の大きさは 1366×768。
// 開発用の架空のマスタ（OrdersModule.SeedDevelopmentMastersAsync。出典 ZERO架空マスタ）の薬を、API（GET /api/order-masters/drugs）で1つ選んで使う。
//
// 画面の名前（ボタン・欄・見出しの文字）は、画面の設計（docs/specs/prescriptions.md 14節。ux-designer）がまだないので推測で置いた。
// 下の ui の中だけを、14節と実装に合わせて直す（確かめる中身は変えない）。推測：
//   U1 診察画面に「処方を追加する」ボタンがあり、押すと処方の入力の場所（role=region、名前「処方」）が出る。
//   U2 薬は「薬を探す」欄（combobox）に名前を入れて候補（role=option）から選ぶ。量は「1回量」、日数は「日数」の欄。用法は「用法」の選択（select）。
//   U3 確定は「処方を確かめて確定する」ボタン → 確認のダイアログ（名前「処方を確定する」）に患者IDと一覧が出て、「確定する」で確定する。
//   U4 照合の誤りのとき、記録と同じ文言「この画面は、開いている患者・受付と合いません」が出る。
//   U5 アレルギーの状態は、処方の入力の場所の中に「アレルギー：未確認」の形で出る。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const ui = {
  addPrescription: '処方を追加する',
  region: '処方',
  drugSearch: '薬を探す',
  onceAmount: '1回量',
  usage: '用法',
  days: '日数',
  finalizeButton: '処方を確かめて確定する',
  finalizeDialog: '処方を確定する',
  confirm: '確定する',
  mismatch: /この画面は、開いている患者・受付と合いません/,
  allergyUnconfirmed: /アレルギー[：:]\s*未確認/,
}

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

type Visit = { kana: string; number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API）：医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。kana を渡すと同じ読みの患者を作る（生年月日で見分ける）。 */
async function prepareVisit(page: Page, kana: string, birthDate: string, name: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null })
  let patient = first.json
  if (first.status === 409) {
    // 同じ読みの候補があると重複の確かめを求められる。別の人として登録する（HZ-003 の流れ。候補は架空の P1）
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

/** 受付一覧から、その患者の受付の診察画面を開く。同じ読みの2人がいるので、患者IDで行を選ぶ。 */
async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
}

async function startExamination(page: Page): Promise<void> {
  await page.getByRole('button', { name: '診察を始める' }).click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

/** 開発用の架空のマスタから、錠の単位を持つ薬を1つ選ぶ（名前は画面の検索に使う）。 */
async function pickDrug(page: Page): Promise<{ name: string; code: string }> {
  const drugs = (await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')) as unknown
  const list = (Array.isArray(drugs) ? drugs : ((drugs as Json).items as unknown[])) as { name: string; code: string; units: { code: string }[] }[]
  const drug = list.find((d) => d.units.some((u) => u.code === 'tablet'))
  expect(drug, '架空のマスタに錠の薬がない').toBeDefined()
  return { name: drug!.name, code: drug!.code }
}

/** 画面で処方を1行入れて、確かめて確定する。dialogShows は確認のダイアログに出るべき患者ID。 */
async function enterAndFinalize(page: Page, drugName: string, amount: string, dialogShows: string): Promise<void> {
  await page.getByRole('button', { name: ui.addPrescription }).click()
  const region = page.getByRole('region', { name: ui.region })
  await region.getByRole('combobox', { name: ui.drugSearch }).fill(drugName.slice(0, 3))
  await page.getByRole('option', { name: new RegExp(drugName) }).first().click()
  await region.getByLabel(ui.onceAmount).fill(amount)
  await region.getByLabel(ui.usage).selectOption({ index: 1 })
  await region.getByLabel(ui.days).fill('14')
  await region.getByRole('button', { name: ui.finalizeButton }).click()
  const dialog = page.getByRole('dialog', { name: ui.finalizeDialog })
  await expect(dialog).toContainText(`患者ID ${dialogShows}`)
  await expect(dialog).toContainText(drugName)
  await dialog.getByRole('button', { name: ui.confirm }).click()
}

interface PrescriptionsView {
  finalized: { prescriptionId: string; versionId: string; lines: { drugCode: string }[] }[]
  myDrafts: { prescriptionId: string }[]
}

async function prescriptionsOf(page: Page, encounterId: string): Promise<PrescriptionsView> {
  return (await apiOk(page, 'GET', `/api/encounters/${encounterId}/prescriptions`)) as unknown as PrescriptionsView
}

test("H2・HZ-101：2つのタブで同じ読みの P1・P1' の診察画面を開き、P1' のタブで確定した処方は P1 にできず、逆も同じ。名指しを取り違えた確定はどちらにも書かれない", async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-04-05', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-04-06', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const drug = await pickDrug(page)
  await openExam(page, p1)
  await startExamination(page)
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openExam(tab2, p1dash)
  await startExamination(tab2)

  // ① P1' のタブで処方を確定する。P1 の受付には処方ができない
  await enterAndFinalize(tab2, drug.name, '2', p1dash.number)
  await expect(tab2.getByText(/処方：確定/)).toBeVisible()
  expect((await prescriptionsOf(page, p1dash.encounterId)).finalized).toHaveLength(1)
  expect((await prescriptionsOf(page, p1.encounterId)).finalized).toHaveLength(0)
  expect((await prescriptionsOf(page, p1.encounterId)).myDrafts).toHaveLength(0)

  // ② 逆：開いたままの P1 のタブで処方を確定する。P1' の処方は増えない
  await enterAndFinalize(page, drug.name, '1', p1.number)
  await expect(page.getByText(/処方：確定/)).toBeVisible()
  expect((await prescriptionsOf(page, p1.encounterId)).finalized).toHaveLength(1)
  expect((await prescriptionsOf(page, p1dash.encounterId)).finalized).toHaveLength(1)

  // ③ P1 のタブの確定の要求が、P1' の患者・受付を名指ししてしまう（古い画面のまね）：サーバーが断り、どちらにも処方の版が増えない
  await page.route('**/api/prescriptions/*/finalize', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const body = route.request().postDataJSON() as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: p1dash.patientId, encounterId: p1dash.encounterId }) })
  })
  await enterAndFinalize(page, drug.name, '3', p1.number)
  await expect(page.getByText(ui.mismatch)).toBeVisible()
  await page.unroute('**/api/prescriptions/*/finalize')
  expect((await prescriptionsOf(page, p1.encounterId)).finalized).toHaveLength(1)
  expect((await prescriptionsOf(page, p1dash.encounterId)).finalized).toHaveLength(1)

  // ④ P1' のタブを読み直しても、P1 の処方（量 1・3）は出ない。受付の状態はどちらも「診察中」のまま（処方の確定は状態を変えない）
  await tab2.reload()
  await openExam(tab2, p1dash)
  for (const visit of [p1, p1dash]) {
    expect(String((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)).status)).toBe('in_examination')
  }
})

test('REQ-402 の8・HZ-401：処方の入力の場所に、アレルギーの記録のない患者の状態が「未確認」と出て、「なし」と出ない', async ({ page }) => {
  test.setTimeout(120000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-07', '試験 花子')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await openExam(page, visit)
  await startExamination(page)
  await page.getByRole('button', { name: ui.addPrescription }).click()
  const region = page.getByRole('region', { name: ui.region })
  await expect(region.getByText(ui.allergyUnconfirmed)).toBeVisible()
  await expect(region.getByText(/アレルギー[：:]\s*なし/)).toHaveCount(0)
  // 画面の下まで入力しても（スクロールしても）見える場所に残る：薬の欄に入れた後も出ている
  await region.getByRole('combobox', { name: ui.drugSearch }).fill('架空')
  await expect(region.getByText(ui.allergyUnconfirmed)).toBeInViewport()
})
