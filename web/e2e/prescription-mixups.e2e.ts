// 処方の画面の取り違えの通し試験（#421。リスクA）。実装より先に qa が書いた（実装前の受入テスト。画面がまだないので落ちる）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる（web/e2e/record-mixups.e2e.ts と同じ形）。
//   H2・HZ-101・HZ-001：2つのタブで同じ読みの別の患者 P1・P1' の診察画面を開き、P1' のタブで処方を確定しても P1 に処方ができない。逆も同じ。
//     加えて、片方のタブの確定の要求がもう片方の患者・受付を名指ししてしまう（古い画面のまね）と、サーバーが断り、どちらにも処方ができない。
//   REQ-404 の5（オーナー判断 #57）：確定の直前の確認（画面P3）に、薬・入れた量と単位と基準（1回量）・サーバーが出した1日量・用法・日数が出る。
//   REQ-402 の8・HZ-401：処方を入れている間、帯2のアレルギーの表示に患者の状態が「あり」「なし（確認済み）」「未確認」の3つで出て、
//     「未確認」が「なし」に見えない。確定の確かめ（画面P3）にも、その患者の状態が出る。2つのタブでは、それぞれのタブに自分の患者の状態が出る。
//   HZ-006・HZ-007・UI-3-7（PU-3・PU-7）：同じタブで P1 の処方の面から P1' に切り替えると、P1 の下書き・写す元の候補・アレルギーの状態が
//     P1' の画面に出ない。P1 の処方の一覧・写す元の候補・アレルギーの読みの応答を遅らせ、P1' を開いた後に届かせても、P1' の画面に当たらない。
//   #1475（実装前の受入テスト）：薬の欄を別の薬の名前に打ち替えただけで候補を選んでいない間は、確定へ進めない。選ぶと進め、欄・窓・確定された薬が同じ。
// 処方の書き込みの API の形は API の受入テスト（tests/Zero.Api.Tests/Orders/）が受け持つ。ここでは「画面から出る要求」と「画面に出るもの」を見る。
// 架空の患者だけを使う（同じ読みのカナを2人に付け、ほかの試験と重ならないよう毎回ちがう値にする）。画面の大きさは 1366×768。
// 開発用の架空のマスタ（OrdersModule.SeedDevelopmentMastersAsync。出典 ZERO架空マスタ）の薬・用法を、API（GET /api/order-masters/drugs・usages）で選んで使う。
//
// 画面の名前は docs/specs/prescriptions-ui.md（#442）に合わせた。設計メモが文字まで決めていない所は推測で置いた。
// 下の ui の中だけを、実装に合わせて直す（確かめる中身は変えない）。設計メモから取ったもの：
//   診察画面のタブ「記録」「処方」（2.1。タブの名前に件数が付くので「処方」で始まる名前で探す）、［新しい処方を書く］［前回の処方を写す］（4.1）、
//   ［内容を確かめて確定する］→ ダイアログ「処方を確定する」→［確定する］（5節）、確定の後の知らせ「処方を確定しました」（4.6）、
//   照合の誤りの文「この画面は、開いている患者・受付と合いません」（PU-5）、処方がないときの文（4.1・6節）、
//   写す元の候補の見出し「患者ID … さんの処方」とないときの文「… さんの確定した処方はありません」（PU-4・6節）、
//   アレルギーは帯2の文（patient-background.md 13.3。処方の面に別の表示を作らない。prescriptions-ui.md 9節）と、確定の確かめの行（5節）。
//   確定の確かめの量の表（5節の図）：列の見出しに「1回量」「1日量」「用法」「日数」があり、入れた基準の欄に「入れた量」と添える。
// 推測したもの：薬の欄の名前「薬」（combobox）、量の数値の欄の名前「量」、用法の欄の名前「用法」（select として選ぶ）、日数の欄の名前「日数」。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const ui = {
  prescriptionTab: /^処方/,
  recordTab: /^記録/,
  newPrescription: '新しい処方を書く',
  copyPrevious: '前回の処方を写す',
  drug: '薬',
  amount: '量',
  usage: '用法',
  days: '日数',
  finalizeButton: '内容を確かめて確定する',
  finalizeDialog: '処方を確定する',
  confirm: '確定する',
  finalizedNotice: /処方を確定しました/,
  mismatch: /この画面は、開いている患者・受付と合いません/,
  noPrescriptions: /この受付の処方はまだありません/,
  enteredMark: '入れた量',
  onceHeader: /1回量/,
  dailyHeader: /1日量/,
  usageHeader: /用法/,
  daysHeader: /日数/,
  allergyPresentDrug: /アレルギー[：:]\s*あり（薬）/,
  allergyNoneConfirmed: /アレルギー[：:]\s*なし（確認済み/,
  allergyUnconfirmed: /アレルギー[：:]\s*未確認/,
  allergyNoneAny: /アレルギー[：:]\s*なし/,
  allergyPresentAny: /アレルギー[：:]\s*あり/,
}

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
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
/** 帯1・帯2（header）。アレルギーの表示は帯2にある（patient-background.md 13.3）。 */
const band = (page: Page) => page.getByRole('banner')
/** 今見えている診察画面のタブの面（隠れた面は role の探索に入らない）。 */
const panel = (page: Page) => page.getByRole('tabpanel')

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

/** 準備（流れの外。API。医師で）：薬の分類に「あり」の記録を1件入れる（patient-background.md 6節の口）。 */
async function recordDrugAllergy(page: Page, patientId: string): Promise<void> {
  await apiOk(page, 'POST', `/api/patients/${patientId}/allergies/entries`, {
    requestId: crypto.randomUUID(), patientId, category: 'drug', cause: '架空の薬剤（試験）', symptom: '全身の発疹',
  })
}

/** 準備（流れの外。API。医師で）：薬・食物・その他のすべての分類を「なし（確認済み）」にする。 */
async function confirmNoAllergy(page: Page, patientId: string): Promise<void> {
  for (const category of ['drug', 'food', 'other']) {
    await apiOk(page, 'POST', `/api/patients/${patientId}/allergies/categories/${category}/none-confirmations`, {
      patientId, expectedStateEventId: null, source: 'self_report',
    })
  }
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
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

/** 診察画面のタブ「処方」に移る。 */
async function openPrescriptionTab(page: Page): Promise<Locator> {
  await page.getByRole('tab', { name: ui.prescriptionTab }).click()
  await expect(page.getByRole('tab', { name: ui.prescriptionTab })).toHaveAttribute('aria-selected', 'true')
  return panel(page)
}

type Drug = { name: string; code: string; releaseId: string }
type Usage = { name: string; code: string; releaseId: string; timesPerDay: number }

/** 開発用の架空のマスタから、錠の単位を持つ薬を1つ選ぶ（名前は画面の検索に使う）。 */
async function pickDrug(page: Page, skip: string[] = []): Promise<Drug> {
  const drugs = (await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')) as unknown
  const list = (Array.isArray(drugs) ? drugs : ((drugs as Json).items as unknown[])) as { name: string; code: string; releaseId: string; units: { code: string }[] }[]
  const drug = list.find((d) => d.units.some((u) => u.code === 'tablet') && !skip.includes(d.code))
  expect(drug, '架空のマスタに錠の薬がない').toBeDefined()
  return { name: drug!.name, code: drug!.code, releaseId: drug!.releaseId }
}

/** 日数で出す、1日の回数が決まった用法を1つ選ぶ（1日3回を優先）。確認の1日量を「量×回数」で期待するため。 */
async function pickUsage(page: Page): Promise<Usage> {
  const usages = (await apiOk(page, 'GET', '/api/order-masters/usages')) as unknown
  const list = (Array.isArray(usages) ? usages : ((usages as Json).items as unknown[])) as { name: string; code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]
  const days = list.filter((u) => u.durationKind === 'days' && (u.timesPerDay ?? 0) > 1)
  const usage = days.find((u) => u.timesPerDay === 3) ?? days[0]
  expect(usage, '架空のマスタに1日複数回・日数の用法がない').toBeDefined()
  return { name: usage!.name, code: usage!.code, releaseId: usage!.releaseId, timesPerDay: usage!.timesPerDay! }
}

/** 準備（流れの外。API。医師で）：受付に処方を1件作り、1行を入れて確定する（写す元の候補にするため）。 */
async function finalizeViaApi(page: Page, visit: Visit, drug: Drug, usage: Usage, amount: string): Promise<void> {
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  const saved = await apiOk(page, 'PUT', `/api/prescriptions/${String(created.prescriptionId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: created.revision, dispensing: 'outside',
    lines: [{
      lineNo: 1, drugReleaseId: drug.releaseId, drugCode: drug.code,
      dose: { mode: 'uniform', amount, unit: 'tablet', per: 'once', substance: 'product' },
      usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
    }],
  })
  await apiOk(page, 'POST', `/api/prescriptions/${String(created.prescriptionId)}/finalize`, {
    requestId: crypto.randomUUID(), patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: saved.revision, acknowledgedNoteLines: [],
  })
}

/** 処方の面で、新しい処方を書き、1行（薬・1回量・用法・日数）を入れる。 */
async function enterLine(page: Page, drug: Drug, usage: Usage, amount: string): Promise<Locator> {
  const region = await openPrescriptionTab(page)
  await region.getByRole('button', { name: ui.newPrescription }).click()
  await region.getByRole('combobox', { name: ui.drug, exact: true }).fill(drug.name.slice(0, 3))
  await page.getByRole('option', { name: new RegExp(drug.name) }).first().click()
  await region.getByLabel(ui.amount, { exact: true }).fill(amount)
  await region.getByLabel(ui.usage, { exact: true }).selectOption({ label: usage.name })
  await region.getByLabel(ui.days, { exact: true }).fill('14')
  return region
}

/** 列の見出しの位置で、行の欄を取る（確定の確かめの量の表。5節の図）。 */
async function cellUnder(dialog: Locator, row: Locator, header: RegExp): Promise<Locator> {
  const headers = await dialog.getByRole('columnheader').allInnerTexts()
  const index = headers.findIndex((h) => header.test(h))
  expect(index, `確定の確かめの表に見出し ${header} がない`).toBeGreaterThanOrEqual(0)
  return row.locator(':scope > th, :scope > td').nth(index)
}

/**
 * 画面で処方を1行入れて、確かめて確定する。確認のダイアログ（画面P3）に、次が出ることを確かめてから確定する：
 *   対象の患者（患者ID）と、その患者のアレルギーの状態（allergy）
 *   薬の名前、1回量の欄に入れた量と単位（例「2錠」）と「製剤量」と「入れた量」の印、1日量の欄にサーバーが出した1日量（量×1日の回数）と「製剤量」、
 *   1日量の欄に「入れた量」の印が付かない（換算した値を入れた値と読み違えない）、用法の名前、日数（「14日分」）。
 * REQ-404 の5（オーナー判断 #57）。臨床安全のレビューの必須3。
 */
async function enterAndFinalize(page: Page, visit: Visit, drug: Drug, usage: Usage, amount: string, allergy: RegExp): Promise<void> {
  const region = await enterLine(page, drug, usage, amount)
  await region.getByRole('button', { name: ui.finalizeButton }).click()
  const dialog = page.getByRole('dialog', { name: ui.finalizeDialog })
  await expect(dialog).toContainText(`患者ID ${visit.number}`)
  await expect(dialog.getByText(allergy)).toBeVisible()
  const row = dialog.getByRole('row').filter({ hasText: drug.name })
  await expect(row).toHaveCount(1)
  const once = await cellUnder(dialog, row, ui.onceHeader)
  await expect(once).toContainText(new RegExp(`(^|[^0-9.])${amount}\\s*錠`))
  await expect(once).toContainText('製剤量')
  await expect(once).toContainText(ui.enteredMark)
  const daily = await cellUnder(dialog, row, ui.dailyHeader)
  await expect(daily).toContainText(new RegExp(`(^|[^0-9.])${Number(amount) * usage.timesPerDay}\\s*錠`))
  await expect(daily).toContainText('製剤量')
  await expect(daily).not.toContainText(ui.enteredMark)
  await expect(await cellUnder(dialog, row, ui.usageHeader)).toContainText(usage.name)
  await expect(await cellUnder(dialog, row, ui.daysHeader)).toContainText(/14\s*日分/)
  await dialog.getByRole('button', { name: ui.confirm }).click()
}

interface PrescriptionsView {
  encounterId: string
  patientId: string
  finalized: { prescriptionId: string; versionId: string; lines: { drugCode: string; dose?: { amount?: string | number } }[] }[]
  myDrafts: { prescriptionId: string }[]
}

async function prescriptionsOf(page: Page, encounterId: string): Promise<PrescriptionsView> {
  return (await apiOk(page, 'GET', `/api/encounters/${encounterId}/prescriptions`)) as unknown as PrescriptionsView
}

/**
 * 条件に合う GET の応答を、試験が放すまで止めておく（遅れて届いた応答のまね）。放すときは、止めた要求を送り、応答が届き終わるまで待つ。
 * 画面が止めた要求を自分で取り消していた（AbortController など。正しい作り方の1つ）ときは、送れない・応答がないので、そのまま進む。
 */
async function holdGets(page: Page, match: (path: string) => boolean): Promise<{ count: () => number; release: () => Promise<void> }> {
  const held: Route[] = []
  const handler = async (route: Route) => {
    const request = route.request()
    if (request.method() === 'GET' && match(new URL(request.url()).pathname)) {
      held.push(route)
      return
    }
    return route.fallback()
  }
  await page.route('**/api/**', handler)
  return {
    count: () => held.length,
    release: async () => {
      await page.unroute('**/api/**', handler)
      for (const r of held.splice(0)) {
        try {
          await r.continue()
        } catch {
          continue // 画面が取り消した要求
        }
        await r.request().response()
      }
    },
  }
}

/** 遅れた応答を放した後、しばらくの間（画面が応答を当て終わるまで）ずっと、locator が出ていないことを確かめる。 */
async function staysAbsent(page: Page, locators: Locator[]): Promise<void> {
  for (let i = 0; i < 6; i++) {
    for (const l of locators) await expect(l).toHaveCount(0, { timeout: 100 })
    await page.waitForTimeout(250)
  }
}

test("H2・HZ-101・REQ-404 の5・HZ-401：2つのタブで同じ読みの P1・P1' の診察画面を開き、P1' のタブで確定した処方は P1 にできず、逆も同じ。確定の確かめに量・基準・1日量・用法・日数と自分の患者のアレルギーが出る。名指しを取り違えた確定はどちらにも書かれない", async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-04-05', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-04-06', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, p1.patientId) // P1 は薬のアレルギー「あり」、P1' は記録なし（「未確認」）
  const drug = await pickDrug(page)
  const usage = await pickUsage(page)
  await openExam(page, p1)
  await startExamination(page)
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openExam(tab2, p1dash)
  await startExamination(tab2)

  // ① P1' のタブで処方を確定する。確定の確かめには P1' の「未確認」が出て、P1 の「あり」は出ない。P1 の受付には処方ができない
  await enterAndFinalize(tab2, p1dash, drug, usage, '2', ui.allergyUnconfirmed)
  await expect(tab2.getByText(ui.finalizedNotice)).toBeVisible()
  await expect(band(tab2).getByText(ui.allergyUnconfirmed)).toBeVisible()
  await expect(band(tab2).getByText(ui.allergyPresentAny)).toHaveCount(0)
  expect((await prescriptionsOf(page, p1dash.encounterId)).finalized).toHaveLength(1)
  expect((await prescriptionsOf(page, p1.encounterId)).finalized).toHaveLength(0)
  expect((await prescriptionsOf(page, p1.encounterId)).myDrafts).toHaveLength(0)

  // ② 逆：開いたままの P1 のタブで処方を確定する。確定の確かめには P1 の「あり（薬）」が出る。P1' の処方は増えない
  await expect(band(page).getByText(ui.allergyPresentDrug)).toBeVisible()
  await enterAndFinalize(page, p1, drug, usage, '1', ui.allergyPresentDrug)
  await expect(page.getByText(ui.finalizedNotice)).toBeVisible()
  expect((await prescriptionsOf(page, p1.encounterId)).finalized).toHaveLength(1)
  expect((await prescriptionsOf(page, p1dash.encounterId)).finalized).toHaveLength(1)

  // ③ P1 のタブの確定の要求が、P1' の患者・受付を名指ししてしまう（古い画面のまね）：サーバーが断り、どちらにも処方の版が増えない
  await page.route('**/api/prescriptions/*/finalize', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const body = route.request().postDataJSON() as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: p1dash.patientId, encounterId: p1dash.encounterId }) })
  })
  await enterAndFinalize(page, p1, drug, usage, '3', ui.allergyPresentDrug)
  await expect(page.getByText(ui.mismatch)).toBeVisible()
  await page.unroute('**/api/prescriptions/*/finalize')
  expect((await prescriptionsOf(page, p1.encounterId)).finalized).toHaveLength(1)
  expect((await prescriptionsOf(page, p1dash.encounterId)).finalized).toHaveLength(1)

  // ④ P1' のタブを読み直しても、P1 の処方（量 1・3）は出ない。受付の状態はどちらも「診察中」のまま（処方の確定は状態を変えない）
  await tab2.reload()
  await openExam(tab2, p1dash)
  const tab2Panel = await openPrescriptionTab(tab2)
  await expect(tab2Panel.getByText(drug.name).first()).toBeVisible()
  expect(Number((await prescriptionsOf(tab2, p1dash.encounterId)).finalized[0].lines[0].dose?.amount)).toBe(2)
  for (const visit of [p1, p1dash]) {
    expect(String((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)).status)).toBe('in_examination')
  }
})

test('REQ-402 の8・HZ-401：処方を入れている間、帯2のアレルギーの表示に「あり」「なし（確認済み）」「未確認」がその患者の状態どおりに出て、「未確認」が「なし」に見えない', async ({ page }) => {
  test.setTimeout(180000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const present = await prepareVisit(page, uniqueKana(), '1975-04-07', '試験 花子')
  const none = await prepareVisit(page, uniqueKana(), '1975-04-08', '試験 次郎')
  const unknown = await prepareVisit(page, uniqueKana(), '1975-04-09', '試験 三郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, present.patientId)
  await confirmNoAllergy(page, none.patientId)
  const drug = await pickDrug(page)
  const usage = await pickUsage(page)

  const cases: { visit: Visit; shows: RegExp; never: RegExp[] }[] = [
    { visit: present, shows: ui.allergyPresentDrug, never: [ui.allergyNoneAny, ui.allergyUnconfirmed] },
    { visit: none, shows: ui.allergyNoneConfirmed, never: [ui.allergyPresentAny, ui.allergyUnconfirmed] },
    { visit: unknown, shows: ui.allergyUnconfirmed, never: [ui.allergyNoneAny, ui.allergyPresentAny] },
  ]
  for (const c of cases) {
    await openExam(page, c.visit)
    await startExamination(page)
    // 処方の面で1行を入れている間（薬・量・用法・日数を入れた後）も、帯2にその患者の状態が見える位置で出ている
    await enterLine(page, drug, usage, '1')
    await expect(band(page).getByText(c.shows)).toBeInViewport()
    for (const n of c.never) await expect(band(page).getByText(n)).toHaveCount(0)
    // 確定の確かめにも、同じ患者の状態が出る（5節のアレルギーの行。開いたときに読み直す）
    await panel(page).getByRole('button', { name: ui.finalizeButton }).click()
    const dialog = page.getByRole('dialog', { name: ui.finalizeDialog })
    await expect(dialog).toContainText(`患者ID ${c.visit.number}`)
    await expect(dialog.getByText(c.shows)).toBeVisible()
    for (const n of c.never) await expect(dialog.getByText(n)).toHaveCount(0)
    await dialog.getByRole('button', { name: 'やめる' }).click()
  }
})

test("HZ-006・HZ-007・UI-3-7：同じタブで P1 の処方の面（下書き・写す元の候補・アレルギー「あり」）から P1' に切り替えると、P1' の画面に P1 の処方・候補・アレルギーが出ない", async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-04-10', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-04-11', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, p1.patientId)
  const drug = await pickDrug(page)
  const usage = await pickUsage(page)
  await finalizeViaApi(page, p1, drug, usage, '1') // P1 の確定した処方（写す元の候補になる）

  // P1 の処方の面：確定した処方があり、自分の下書きを入れかけ、写す元の候補を開いている
  await openExam(page, p1)
  await startExamination(page)
  const p1Panel = await enterLine(page, drug, usage, '2')
  await p1Panel.getByRole('button', { name: ui.copyPrevious }).click()
  await expect(p1Panel.getByText(new RegExp(`患者ID ${p1.number}.*さんの処方`))).toBeVisible()
  await expect(band(page).getByText(ui.allergyPresentDrug)).toBeVisible()

  // 同じタブで P1' を開く（受付一覧から）
  await openExam(page, p1dash)
  await expect(band(page).getByText(ui.allergyUnconfirmed)).toBeVisible()
  await expect(band(page).getByText(ui.allergyPresentAny)).toHaveCount(0)
  const p1dashPanel = await openPrescriptionTab(page)
  await expect(p1dashPanel.getByText(ui.noPrescriptions)).toBeVisible()
  await expect(p1dashPanel.getByText(drug.name)).toHaveCount(0) // P1 の確定した処方・下書きの薬が出ない
  await expect(p1dashPanel.getByText(new RegExp(`患者ID ${p1.number}`))).toHaveCount(0)
  await expect(page.getByRole('tab', { name: ui.prescriptionTab })).not.toContainText(/下書き\s*[1-9]|確定\s*[1-9]/) // タブの件数も P1 のものではない
  // P1' の写す元の候補は P1' のもの（確定した処方はない）で、P1 の処方は出ない
  await p1dashPanel.getByRole('button', { name: ui.copyPrevious }).click()
  await expect(p1dashPanel.getByText(new RegExp(`患者ID ${p1dash.number}.*さんの確定した処方はありません`))).toBeVisible()
  await expect(p1dashPanel.getByText(drug.name)).toHaveCount(0)
  // P1 の下書きは、P1 に残ったまま（P1' に移っていない）
  expect((await prescriptionsOf(page, p1.encounterId)).myDrafts.length).toBeGreaterThanOrEqual(1)
  expect((await prescriptionsOf(page, p1dash.encounterId)).myDrafts).toHaveLength(0)
})

test("HZ-007・PU-3：P1 の処方の一覧・写す元の候補・アレルギーの読みの応答を遅らせ、P1' を開いた後に届かせても、P1' の画面に P1 の内容が出ない", async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-04-12', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-04-13', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, p1.patientId)
  const drug = await pickDrug(page)
  const usage = await pickUsage(page)
  await finalizeViaApi(page, p1, drug, usage, '1')
  const p1Leaks = (p: Page) => [
    panel(p).getByText(drug.name),
    panel(p).getByText(new RegExp(`患者ID ${p1.number}`)),
    band(p).getByText(ui.allergyPresentAny),
  ]

  // ① 処方の一覧とアレルギーの読み：P1 の処方の一覧の応答を止めて P1 を開き（2つの面を同時に作るなら開いた時点、そうでなければタブを移った時点で読む）、
  //    帯2に P1 の「あり」が出た後、アレルギーの読みも止めて処方のタブに移る（タブを移ったときの読み直し R2。prescriptions-ui.md 2.1）。
  //    両方の応答を止めたまま P1' を開き、P1' の内容が出てから P1 の応答を届ける
  const slowList = await holdGets(page, (path) => path === `/api/encounters/${p1.encounterId}/prescriptions`)
  await openExam(page, p1)
  await expect(band(page).getByText(ui.allergyPresentDrug)).toBeVisible()
  const slowAllergy = await holdGets(page, (path) => path.startsWith(`/api/patients/${p1.patientId}/allergies`))
  // #666：指示の面は開いたときから［処方］のタブを選んでいる（experience-design.md 5.2 の見本）。タブを「移った」ときの読み直し（R2）を
  // 起こすため、いったん［検査］に移ってから［処方］に戻る
  await page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^検査(（|$)/ }).click()
  await page.getByRole('tab', { name: ui.prescriptionTab }).click()
  await expect.poll(slowList.count, { message: 'P1 の処方の一覧の読みが出ていない' }).toBeGreaterThanOrEqual(1)
  await expect.poll(slowAllergy.count, { message: '処方のタブに移ったときに P1 のアレルギーを読み直していない' }).toBeGreaterThanOrEqual(1)
  await openExam(page, p1dash)
  const p1dashPanel = await openPrescriptionTab(page)
  await expect(p1dashPanel.getByText(ui.noPrescriptions)).toBeVisible()
  await expect(band(page).getByText(ui.allergyUnconfirmed)).toBeVisible()
  await slowAllergy.release()
  await slowList.release()
  await staysAbsent(page, p1Leaks(page))
  await expect(p1dashPanel.getByText(ui.noPrescriptions)).toBeVisible()
  await expect(band(page).getByText(ui.allergyUnconfirmed)).toBeVisible()

  // ② 写す元の候補の読み：P1 の処方の面で［前回の処方を写す］を押し、その応答を止めたまま P1' を開いて候補を出し、P1 の応答を届ける
  await openExam(page, p1)
  const p1Panel = await openPrescriptionTab(page)
  await expect(p1Panel.getByText(drug.name).first()).toBeVisible()
  const slowSources = await holdGets(page, (path) => path === `/api/encounters/${p1.encounterId}/prescription-sources`)
  await p1Panel.getByRole('button', { name: ui.copyPrevious }).click()
  await expect.poll(slowSources.count, { message: 'P1 の写す元の候補の読みが出ていない' }).toBeGreaterThanOrEqual(1)
  await openExam(page, p1dash)
  const again = await openPrescriptionTab(page)
  await again.getByRole('button', { name: ui.copyPrevious }).click()
  await expect(again.getByText(new RegExp(`患者ID ${p1dash.number}.*さんの確定した処方はありません`))).toBeVisible()
  await slowSources.release()
  await staysAbsent(page, p1Leaks(page))
  await expect(again.getByText(new RegExp(`患者ID ${p1dash.number}.*さんの確定した処方はありません`))).toBeVisible()
  // 遅れた応答で P1 の処方が P1' に写されていない
  expect((await prescriptionsOf(page, p1dash.encounterId)).myDrafts).toHaveLength(0)
})

test('#1475：薬の欄に別の薬の名前を打って候補を選ばずに離れると、確定へ進めない。候補を選んで量を入れると進め、欄・確定の窓・確定された処方の薬が同じ', async ({ page }) => {
  test.setTimeout(180000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-14', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const before = await pickDrug(page)
  const after = await pickDrug(page, [before.code])
  const usage = await pickUsage(page)
  await openExam(page, visit)
  await startExamination(page)
  const region = await enterLine(page, before, usage, '1')
  await region.getByRole('button', { name: '下書きを保存する' }).click()
  const toConfirm = region.getByRole('button', { name: ui.finalizeButton })
  await expect(region.getByText(/^保存しました/)).toBeVisible()
  await expect(toConfirm).toBeEnabled() // 打ち替える前は確定へ進める

  // 別の薬の名前を最後まで打ち、候補が出ても選ばずに Tab で離れる
  const drug = region.getByRole('combobox', { name: ui.drug, exact: true })
  await drug.fill('')
  await drug.pressSequentially(after.name)
  const candidate = region.getByRole('option').filter({ hasText: after.code })
  await expect(candidate).toBeVisible()
  await drug.press('Tab')
  await expect(drug).not.toBeFocused()
  await expect(drug).toHaveValue(after.name)
  await expect(toConfirm).toBeDisabled()
  await expect(region.getByText(`候補から選んでいません。今の薬は「${before.name}」のままです。`)).toBeVisible()
  await expect(region.getByText('行1：薬を候補から選んでいません')).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  // 自動の保存（最後の入力から3秒）を過ぎても、サーバーの下書きは元の薬のまま、止まったまま
  await page.waitForTimeout(3500)
  await expect(drug).toHaveValue(after.name)
  await expect(toConfirm).toBeDisabled()
  const drafts = (await prescriptionsOf(page, visit.encounterId)).myDrafts as unknown as { lines: { drugCode: string }[] }[]
  expect(drafts.map((d) => d.lines.map((l) => l.drugCode))).toEqual([[before.code]])

  await candidate.click()
  await expect(region.getByText(/候補から選んでいません/)).toHaveCount(0)
  await expect(region.getByLabel(ui.amount, { exact: true })).toHaveValue('') // 元の薬の量を引き継がない
  await region.getByLabel(ui.amount, { exact: true }).fill('2')
  await toConfirm.click()
  const dialog = page.getByRole('dialog', { name: ui.finalizeDialog })
  await expect(dialog.getByRole('row').filter({ hasText: after.code })).toContainText(after.name)
  await expect(dialog.getByText(before.code)).toHaveCount(0)
  await expect(drug).toHaveValue(after.name)
  await dialog.getByRole('button', { name: ui.confirm }).click()
  await expect(page.getByText(ui.finalizedNotice)).toBeVisible()
  const { finalized } = await prescriptionsOf(page, visit.encounterId)
  expect(finalized.map((f) => f.lines.map((l) => [l.drugCode, Number(l.dose?.amount)]))).toEqual([[[after.code, 2]]])
})

// #1475 の実装者の試験（受入テストではない）。［元の薬に戻す］は押すと印ごと消え、同じ所に補足の欄や［行を消す］が詰まってくる（UI-7-6）。
test('#1475：［元の薬に戻す］を同じ所で続けて2回押しても（100〜200ミリ秒の間隔。左の端・中央・右の端、候補が出ているとき・ないとき）、行は消えず、薬は元のまま、フォーカスは薬の欄にある', async ({ page }) => {
  test.setTimeout(180000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-15', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const drugX = await pickDrug(page)
  const usage = await pickUsage(page)
  await openExam(page, visit)
  await startExamination(page)
  const region = await enterLine(page, drugX, usage, '1')
  const drug = region.getByRole('combobox', { name: ui.drug, exact: true })
  const restore = region.getByRole('button', { name: '元の薬に戻す' })
  for (const [text, list] of [[drugX.name.slice(0, 2), region.getByRole('listbox').getByRole('option').first()], ['打っただけの薬', region.getByText('該当する薬はありません')]] as const) {
    for (const [gap, place] of [[100, 'mid'], [200, 'left'], [150, 'right']] as const) {
      await drug.fill(text)
      await expect(list).toBeVisible()
      await restore.scrollIntoViewIfNeeded()
      const box = (await restore.boundingBox())!
      const x = { left: box.x + 3, mid: box.x + box.width / 2, right: box.x + box.width - 3 }[place]
      const y = box.y + box.height / 2
      await page.mouse.click(x, y)
      await page.waitForTimeout(gap)
      await page.mouse.click(x, y)
      await page.waitForTimeout(200) // 2回目が当たっていれば、その結果（行が消える・フォーカスが移る）が出ている
      const label = `「${text}」・${place}・${gap}ミリ秒`
      await expect(drug, label).toHaveCount(1)
      await expect(drug, label).toHaveValue(drugX.name)
      await expect(drug, label).toBeFocused()
      await expect(restore, label).toHaveCount(0)
      await expect(page.getByRole('dialog'), label).toHaveCount(0)
    }
  }
  // 守りが残って、次の操作を止めない（別の所はすぐに押せる）
  await region.getByRole('button', { name: ui.finalizeButton }).click()
  await expect(page.getByRole('dialog', { name: ui.finalizeDialog })).toBeVisible()
})
