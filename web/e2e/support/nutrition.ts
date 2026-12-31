// 栄養指導の記録の画面（#1126。docs/specs/nutrition-records.md 15節）の通し試験の部品。
// nutrition-records.e2e.ts（業務の流れ）と nutrition-records-layout.e2e.ts（送らずに見えるもの。V-40〜V-45）が使う。架空の患者・架空の検査会社だけを使う。
// 画面の名前のうち設計メモと見本（design/mocks/ng-*.html）が決めていないものの推測は、web/src/nutritionRecords/testkit.test.tsx の G1〜G5 と同じ。
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './test.ts'
import { waitBeforeDayChange } from './caseClock.ts'
import { apiHeaders, appUrl, loginByScreen, restrictToApp, type DevUserId } from './devApp.ts'

export type Json = Record<string, unknown>

// ---- API と職員 ----

export async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
}
export async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}
const newId = () => crypto.randomUUID()
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')
// 「ナ」「ハ」は使わない：症例の固定の読み（カクウ ナツオ・カクウ ハルコ）に先頭一致すると、後で流れる CASE-01・02 が落ちる（#1567）
export const uniqueKana = (length = 6) => `カクウ ${pick('アイウエオカキクケコサシスセソタチツテトニヌネノヒフヘホマミムメモヤユヨラリルレロワ', length)}`
export const suffix = () => pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)

export type Staff = { page: Page; close: () => Promise<void> }
/** 職員ごとに別のブラウザの枠。clientNow を渡すと、端末の時計をその時刻から進める（サーバーの時計は変わらない）。 */
export async function staffPage(browser: Browser, userId: DevUserId, clientNow?: Date): Promise<Staff> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  context.setDefaultTimeout(20_000) // 画面にないボタンを、試験の持ち時間いっぱい待たない
  const page = await context.newPage()
  if (clientNow !== undefined) await page.clock.install({ time: clientNow })
  await page.goto('/')
  await loginByScreen(page, userId, { exact: true })
  // 途中の差し替えを残して閉じない（理由は support/test.ts の settledRoutes。#1567）
  return { page, close: () => page.unrouteAll({ behavior: 'ignoreErrors' }).then(() => context.close()) }
}
/**
 * 流している途中で日付をまたぐと、本日の受付が一覧から消える。日付の変わる前は、変わるまで待つ（caseClock.ts）。
 * どの職員のログインよりも前に呼ぶ。待ちは最長22分30秒で、無操作の期限（既定10分）より長く、ログインした後に待つと 401 になる（#714）。
 * page には、ログインしていないもの（試験の page）を渡す。
 */
export async function sameDay(page: Page, baseMs: number): Promise<void> {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(baseMs + wait)
  if (wait > 0) await page.waitForTimeout(wait)
}
const tokyo = (at: string | Date, options: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', ...options }).format(new Date(at))
/** 日本時間の「10:40」。 */
export const hhmm = (at: string | Date) => tokyo(at, { hour: '2-digit', minute: '2-digit', hour12: false })
/** 日本時間の「12/12」。 */
export const mmdd = (at: string | Date) => tokyo(at, { month: '2-digit', day: '2-digit' })
export const daysAgo = (days: number) => new Date(Date.now() - days * 24 * 3600_000)
const isoDay = (at: Date) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(at)

// ---- 患者・受付・依頼（API で準備する） ----

export type Visit = { name: string; kana: string; number: string; patientId: string; encounterId: string }
export async function addEncounter(clerk: Page, patientId: string, second = false): Promise<string> {
  const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const encounter = await apiOk(clerk, 'POST', '/api/encounters', {
    requestId: newId(),
    patientId,
    departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return',
    identityLinkAcknowledged: false,
    ...(second ? { sameDayReason: '架空の2回目の受付' } : {}),
  })
  return String(encounter.encounterId)
}
export async function prepareVisit(clerk: Page, name: string, birthDate: string, kana: string): Promise<Visit> {
  const body = { name, nameKana: kana, birthDate, sex: 'female', postalCode: null, address: null, phone: null }
  let created = await api(clerk, 'POST', '/api/patients', { requestId: newId(), ...body })
  if (created.status === 409) {
    const candidatePatientIds = (created.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    created = await api(clerk, 'POST', '/api/patients', { requestId: newId(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status, '架空の患者の登録').toBe(201)
  const patientId = String(created.json.patientId)
  return { name, kana, number: String(created.json.patientNumber).padStart(7, '0'), patientId, encounterId: await addEncounter(clerk, patientId) }
}
/** 長い患者（氏名が長く、カナ13字。「同じ読みの患者あり」が付く）。 */
export async function prepareLongPatient(clerk: Page): Promise<Visit> {
  const kana = uniqueKana(9)
  await prepareVisit(clerk, '架空 長名前花子左衛門尉子', '1957-02-03', kana)
  return prepareVisit(clerk, '架空 長名前春子左衛門尉子', '1958-03-14', kana)
}
export const own = (v: Visit) => ({ patientId: v.patientId, encounterId: v.encounterId })
export const startExamination = (doctor: Page, v: Visit) => apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
export const addAllergy = (doctor: Page, v: Visit) =>
  apiOk(doctor, 'POST', `/api/patients/${v.patientId}/allergies/entries`, { requestId: newId(), patientId: v.patientId, category: 'drug', cause: '架空の薬', symptom: '発疹' })

export type Texts = { purpose: string; requestedGuidance: string; cautions: string }
export type Request = { id: string; versionId: string }
export const short = (n: string): Texts => ({ purpose: `${n}の目的`, requestedGuidance: `${n}の指導`, cautions: `${n}の注意` })
export async function finalizeRequest(doctor: Page, v: Visit, texts: Texts): Promise<Request> {
  const created = await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/nutrition-requests`, { requestId: newId(), patientId: v.patientId })
  const id = String(created.nutritionRequestId)
  const saved = await apiOk(doctor, 'PUT', `/api/nutrition-requests/${id}/draft`, { ...own(v), expectedRevision: created.revision, ...texts })
  const r = await apiOk(doctor, 'POST', `/api/nutrition-requests/${id}/finalize`, { requestId: newId(), ...own(v), expectedRevision: saved.revision })
  return { id, versionId: String(r.versionId) }
}
export const acceptRequest = (dietitian: Page, v: Visit, r: Request) =>
  apiOk(dietitian, 'POST', `/api/nutrition-requests/${r.id}/accept`, { requestId: newId(), patientId: v.patientId, expectedVersionId: r.versionId })
/** 依頼を出し、引き受けたところまで。 */
export async function acceptedRequest(doctor: Page, dietitian: Page, v: Visit, texts: Texts): Promise<Request> {
  const r = await finalizeRequest(doctor, v, texts)
  await acceptRequest(dietitian, v, r)
  return r
}

// ---- 栄養指導の記録（API で準備する） ----

export type Soap = { subjective: string; objective: string; assessment: string; plan: string }
export const soap = (n: string): Soap => ({ subjective: `${n}の訴え`, objective: `${n}の所見`, assessment: `${n}の評価`, plan: `${n}の計画` })
export type Written = { recordId: string; versionId: string }
export type Draft = { recordId: string; versionNumber: number; attemptNumber: number; revision: number }
type DraftRow = Soap & { recordId: string; clinicalAt: string; guidanceMinutes: number | null; guidanceForm: string | null; versionNumber: number; attemptNumber: number; nutritionRequest: { nutritionRequestId: string } | null }
type RecordList = { encounterId: string; patientId: string; finalizedVersions: (DraftRow & { voided?: unknown })[]; myDrafts: DraftRow[] }

/** その受付の栄養指導の記録（管理栄養士で）。 */
export async function recordsOf(dietitian: Page, patientId: string, encounterId: string): Promise<RecordList> {
  const list = (await apiOk(dietitian, 'GET', `/api/encounters/${encounterId}/nutrition-records`)) as unknown as RecordList
  expect(list.patientId, '読んだ受付の患者').toBe(patientId)
  return list
}
/** 書き始めて、4欄・時間・形を保存したところまで。 */
export async function draftRecord(dietitian: Page, v: Visit, requestId: string | null, texts: Soap): Promise<Draft> {
  const made = await apiOk(dietitian, 'POST', `/api/encounters/${v.encounterId}/nutrition-records`, { requestId: newId(), patientId: v.patientId, nutritionRequestId: requestId })
  const recordId = String(made.recordId)
  return saveDraft(dietitian, v, recordId, Number(made.revision), texts, null)
}
async function saveDraft(dietitian: Page, v: Visit, recordId: string, revision: number, texts: Soap, correctionReason: string | null): Promise<Draft> {
  const now = (await recordsOf(dietitian, v.patientId, v.encounterId)).myDrafts.find((d) => d.recordId === recordId)
  expect(now, '準備した下書きが読めない').toBeDefined()
  const saved = await apiOk(dietitian, 'PUT', `/api/nutrition-records/${recordId}/draft`, {
    ...own(v), versionNumber: now!.versionNumber, attemptNumber: now!.attemptNumber, expectedRevision: revision, ...texts, clinicalAt: now!.clinicalAt, guidanceMinutes: 30, guidanceForm: 'individual', ...(correctionReason === null ? {} : { correctionReason }),
  })
  return { recordId, versionNumber: now!.versionNumber, attemptNumber: now!.attemptNumber, revision: Number(saved.revision) }
}
async function finalizeDraft(dietitian: Page, v: Visit, d: Draft): Promise<Written> {
  const done = await apiOk(dietitian, 'POST', `/api/nutrition-records/${d.recordId}/finalize`, { requestId: newId(), ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision })
  return { recordId: d.recordId, versionId: String(done.versionId) }
}
export const finalizedRecord = async (dietitian: Page, v: Visit, requestId: string | null, texts: Soap): Promise<Written> =>
  finalizeDraft(dietitian, v, await draftRecord(dietitian, v, requestId, texts))
/** 訂正の下書きを作り、文を入れて保存したところまで。 */
export async function correctionDraft(dietitian: Page, v: Visit, base: Written, texts: Soap, reason: string): Promise<Draft> {
  const made = await apiOk(dietitian, 'POST', `/api/nutrition-records/${base.recordId}/corrections`, { requestId: newId(), ...own(v), baseVersionId: base.versionId })
  return saveDraft(dietitian, v, base.recordId, Number(made.revision), texts, reason)
}
export const correctedRecord = async (dietitian: Page, v: Visit, base: Written, texts: Soap): Promise<Written> =>
  finalizeDraft(dietitian, v, await correctionDraft(dietitian, v, base, texts, '架空の書き誤り'))
export const voidRecord = (dietitian: Page, v: Visit, r: Written) =>
  apiOk(dietitian, 'POST', `/api/nutrition-records/${r.recordId}/void`, { requestId: newId(), ...own(v), versionId: r.versionId, reason: '架空の取消の理由' })
export const readRecord = (doctor: Page, v: Visit, r: Written) =>
  apiOk(doctor, 'POST', `/api/nutrition-records/${r.recordId}/reads`, { requestId: newId(), patientId: v.patientId, versionId: r.versionId })

// ---- 予診・検査・医師の記録・テンプレート（API で準備する） ----

export async function recordBody(nurse: Page, v: Visit, values: { body_height: string; body_weight: string }): Promise<void> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, {
    requestId: newId(),
    patientId: v.patientId,
    measuredAt: new Date().toISOString(),
    measurements: Object.entries(values).map(([kind, value]) => {
      const item = items.find((i) => i.standardKind === kind)
      expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
      return { itemId: item!.itemId, unit: item!.unit, value: Number(value), confirmOutOfRange: false }
    }),
  })
}
const labItems = [
  ['HBA1C', 'HbA1c', '7.40', '%', '4.6', '6.2', 'H'],
  ['FPG', '空腹時血糖', '131', 'mg/dL', '70', '109', 'H'],
  ['LDL', 'LDLコレステロール', '118', 'mg/dL', '65', '139', ''],
  ['TG', '中性脂肪', '148', 'mg/dL', '30', '149', ''],
  ['CRE', 'クレアチニン', '0.70', 'mg/dL', '0.46', '0.79', ''],
  ['AST', 'AST', '22', 'U/L', '13', '30', ''],
  ['ALT', 'ALT', '25', 'U/L', '10', '42', ''],
] as const
/** 架空の検査会社を登録し（管理者）、7項目の報告を1つ取り込んで患者に結び付ける（医事職員）。まだ確認していない報告になる。 */
export async function importLab(admin: Page, clerk: Page, v: Visit, birthDate: string, collected: Date): Promise<void> {
  const source = `N${suffix()}`
  const day = isoDay(collected)
  await apiOk(admin, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  const accession = `A${suffix()}`
  const file = [
    `H,ZLR,1,${source},B-${suffix()},${day}T09:00:00+09:00`,
    ...labItems.map(([code, name, value, unit, low, high, flag]) => ['R', accession, '', '', v.name, v.kana, birthDate, 'F', day, day, code, name, 'N', value, unit, low, high, '', flag].join(',')),
    `T,${labItems.length}`,
    '',
  ].join('\n')
  const imported = await clerk.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: await apiHeaders(clerk),
    multipart: { requestId: newId(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
  const reportId = ((await apiOk(clerk, 'GET', '/api/lab-reports/unmatched?limit=500')).items as { reportId: string; accessionNo: string }[]).find((x) => x.accessionNo === accession)?.reportId
  expect(reportId, '取り込んだ報告が結び付け待ちにない').toBeDefined()
  const versionId = ((await apiOk(clerk, 'GET', `/api/patients/${v.patientId}`)).demographicsVersion as Json).versionId
  const physicians = (await apiOk(clerk, 'GET', '/api/reception/options')).physicians as { staffId: string; displayName: string }[]
  await apiOk(clerk, 'POST', `/api/lab-reports/${reportId}/links`, {
    requestId: newId(), patientId: v.patientId, expectedDemographicsVersionId: versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: physicians.find((p) => p.displayName === '架空 医師')!.staffId, reason: null,
  })
}
export async function physicianDraft(doctor: Page, v: Visit, texts: Soap): Promise<Draft> {
  const detail = await apiOk(doctor, 'GET', `/api/encounters/${v.encounterId}`)
  const record = await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/records`, { requestId: newId(), patientId: v.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(doctor, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, ...texts })
  return { recordId: String(record.recordId), versionNumber: 1, attemptNumber: 1, revision: Number(saved.revision) }
}
export const physicianRecord = async (doctor: Page, v: Visit, texts: Soap): Promise<void> => {
  const d = await physicianDraft(doctor, v, texts)
  await apiOk(doctor, 'POST', `/api/records/${d.recordId}/finalize`, { requestId: newId(), ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: d.revision })
}
/** 記録を確定して「診察終了」になった受付を、「診察中」に戻す。 */
export async function finishAndRevert(doctor: Page, v: Visit): Promise<void> {
  await physicianRecord(doctor, v, soap('医師'))
  const finished = await apiOk(doctor, 'GET', `/api/encounters/${v.encounterId}`)
  await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/status-reverts`, {
    requestId: newId(), patientId: v.patientId, fromStatus: 'examination_finished', toStatus: 'in_examination', expectedSequence: finished.statusSequence, reason: '架空の理由',
  })
}
/** S と P に文を足す、管理栄養士のテンプレート。名前を返す。 */
export async function addTemplate(dietitian: Page): Promise<string> {
  const name = `間食の相談（架空${suffix()}）`
  await apiOk(dietitian, 'POST', '/api/record-templates', {
    requestId: newId(), target: 'nutrition_guidance', name, displayOrder: 1, active: true,
    items: [{ section: 'subjective', kind: 'text', body: '架空の型の訴え' }, { section: 'plan', kind: 'text', body: '架空の型の計画' }],
  })
  return name
}

// ---- 画面の操作 ----

export const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
export const main = (page: Page) => page.getByRole('main')
export const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
export const orders = (page: Page) => page.getByRole('region', { name: '今回の指示' })
export const rowOf = (page: Page, v: Visit) => main(page).getByRole('row').filter({ hasText: v.number })
export const nHeading = (page: Page, v: Visit) => page.getByRole('heading', { level: 1, name: new RegExp(`^栄養指導\\s*対象：患者ID\\s*${v.number}`) })
export const nvHeading = (page: Page, v: Visit) => page.getByRole('heading', { level: 1, name: new RegExp(`^栄養指導の記録\\s*対象：患者ID\\s*${v.number}`) })
export const requestHeading = (page: Page, v: Visit) => page.getByRole('heading', { level: 1, name: new RegExp(`^栄養指導の依頼\\s*対象：患者ID\\s*${v.number}`) })
export const button = (scope: Page | Locator, name: string | RegExp) => scope.getByRole('button', typeof name === 'string' ? { name, exact: true } : { name })
export const field = (page: Page, letter: 'S' | 'O' | 'A' | 'P') => main(page).getByRole('textbox', { name: new RegExp(`^${letter}（`) })
export const timeField = (page: Page) => main(page).getByLabel(/^指導を始めた時刻/)
export const minutesField = (page: Page) => main(page).getByLabel(/^時間/)
export const formRadio = (page: Page, name: '個別' | '集団') => main(page).getByRole('radio', { name })
/** 確定した記録の札（見本と同じ article「栄養指導の記録」）。text を含むもの。 */
export const card = (page: Page, text: string) => main(page).getByRole('article', { name: /^栄養指導の記録/ }).filter({ hasText: text })
/** 画面のどこかの文（要素の切れ目と空白によらない）。 */
export async function expectText(page: Page, ...parts: string[]): Promise<void> {
  for (const t of parts) {
    await expect.poll(async () => (await page.locator('body').innerText()).replace(/\s/g, '').includes(t.replace(/\s/g, '')), { message: `「${t}」が画面に出ない`, timeout: 10_000 }).toBe(true)
  }
}

/** F2（患者の検索）で患者を開く（職種によらない）。 */
export async function openPatient(page: Page, v: Visit): Promise<void> {
  await page.keyboard.press('F2')
  await page.getByLabel('患者ID', { exact: true }).fill(v.number)
  await button(page, '探す').click()
  await page.getByRole('row').filter({ hasText: v.number }).press('Enter')
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(v.number)
  // 同じ患者を開き直すときは、帯の患者番号が押す前から合っている。開き終わる前に次の行き先を押すと、後から基本情報の画面に戻されるので、画面が出るまで待つ
  await expect(page.getByRole('heading', { level: 1, name: /^基本情報：/ })).toBeVisible()
}
/** 管理栄養士：依頼の一覧から依頼の画面（NQ1）を開く。 */
export async function openRequest(dietitian: Page, v: Visit): Promise<void> {
  await button(nav(dietitian), /^栄養指導の一覧/).click()
  await expect(dietitian.getByRole('heading', { name: /^栄養指導の一覧/, level: 1 })).toBeVisible()
  await button(dietitian, '一覧を読み直す').click()
  await rowOf(dietitian, v).first().click()
  await expect(band(dietitian)).toContainText(v.number)
  await button(band(dietitian), '患者を開いて依頼を見る').click()
  await expect(requestHeading(dietitian, v)).toBeVisible()
}
/** 管理栄養士：依頼の画面から患者を開いた後、左の列の［栄養指導］で N を開く。 */
export async function openByNav(dietitian: Page, v: Visit): Promise<void> {
  await openRequest(dietitian, v)
  const place = button(nav(dietitian), '栄養指導')
  await expect(place, '左の列に［栄養指導］がない').toBeVisible()
  await place.click()
  await expect(nHeading(dietitian, v)).toBeVisible()
}
/** 医師：未読の一覧（NU1）を開く。 */
export async function openUnread(doctor: Page): Promise<void> {
  const place = button(nav(doctor), /^栄養指導の記録・未読/)
  await expect(place, '左の列に［栄養指導の記録・未読］がない').toBeVisible()
  await place.click()
  await expect(doctor.getByRole('heading', { level: 1, name: /^栄養指導の記録・未読/ })).toBeVisible()
}
/** 医師：未読の一覧の行から NV を開く。 */
export async function openFromUnread(doctor: Page, v: Visit): Promise<void> {
  await openUnread(doctor)
  await button(doctor, '一覧を読み直す').click()
  await rowOf(doctor, v).click()
  await button(doctor, '患者を開いて記録を読む').click()
  await expect(nvHeading(doctor, v)).toBeVisible()
}
/** 受付一覧から診察画面を開く。 */
export async function openExam(page: Page, v: Visit): Promise<void> {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await rowOf(page, v).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
}
/** 診察画面の指示の面の「依頼」のタブ。 */
export async function openRequestTab(page: Page): Promise<Locator> {
  await orders(page).getByRole('tab', { name: /^依頼（/ }).click()
  return orders(page).getByRole('tabpanel')
}
/** 診察画面の参照の面の「栄養指導」のタブ。 */
export const referenceTab = (page: Page) => main(page).getByRole('tab', { name: /^栄養指導/ })
export const referencePanel = (page: Page) => page.getByRole('region', { name: '参照', exact: true }).getByRole('tabpanel')
/** ［テンプレート］の窓で選び、すべての文を入れる。 */
export async function applyTemplate(page: Page, name: string): Promise<void> {
  await button(main(page), 'テンプレート').click()
  const dialog = page.getByRole('dialog', { name: 'テンプレートを記録に入れる' })
  const picker = dialog.getByRole('combobox', { name: 'テンプレートを選ぶ' })
  await picker.fill(name)
  await expect(dialog.getByRole('option', { name: new RegExp(name.replace(/[（）]/g, '.')) })).toBeVisible()
  await picker.press('Enter')
  // 中身の応答が届いて、addTemplate の2つの文（S・P）の欄が出るまで待つ。all() は待たないので、待たずに数えると0件のまま進み、何も選ばずに［記録に入れる］を待つ
  const lines = dialog.getByRole('checkbox', { name: 'この文を入れる' })
  await expect(lines, 'テンプレートの文の欄').toHaveCount(2)
  for (const c of await lines.all()) await c.check()
  await button(dialog, '記録に入れる').click()
  await expect(dialog).toHaveCount(0)
}

// ---- 送らずに見えるか ----

/** 要素の文字の全部の行（ボタン・入力の欄はその枠）が、画面と、はみ出しを切る区画の中にあり、上に何も重なっていないか。見えていれば null（missed-lab.e2e.ts と同じ判定。1px までのずれは許す）。 */
export async function hiddenBecause(target: Locator): Promise<string | null> {
  return target.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const control = el instanceof HTMLButtonElement || el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement
    const boxes = Array.from(range.getClientRects()).filter((r) => r.width > 0 && r.height > 0)
    if (boxes.length === 0 || control) boxes.push(el.getBoundingClientRect())
    const clip = { left: 0, top: 0, right: window.innerWidth, bottom: window.innerHeight }
    for (let n: Element | null = control ? el.parentElement : el; n !== null && n !== document.documentElement; n = n.parentElement) {
      const style = getComputedStyle(n)
      if (style.overflowX === 'visible' && style.overflowY === 'visible') continue
      const r = n.getBoundingClientRect()
      if (style.overflowX !== 'visible') {
        clip.left = Math.max(clip.left, r.left)
        clip.right = Math.min(clip.right, r.right)
      }
      if (style.overflowY !== 'visible') {
        clip.top = Math.max(clip.top, r.top)
        clip.bottom = Math.min(clip.bottom, r.bottom)
      }
    }
    for (const b of boxes) {
      if (b.left < clip.left - 1 || b.right > clip.right + 1 || b.top < clip.top - 1 || b.bottom > clip.bottom + 1) {
        return `はみ出している（上${Math.round(b.top)} 下${Math.round(b.bottom)}、見える範囲 上${Math.round(clip.top)} 下${Math.round(clip.bottom)}）`
      }
      const hit = document.elementFromPoint((b.left + b.right) / 2, (b.top + b.bottom) / 2)
      if (hit === null || (!el.contains(hit) && !hit.contains(el))) return `ほかの要素（${hit === null ? 'なし' : hit.tagName}）が重なっている`
    }
    return null
  })
}
/** 項目ごとに、全部が見えること。 */
export async function expectSeen(at: string, items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target.first(), `${at}${name} がない`).toBeVisible()
    expect.soft(await hiddenBecause(target.first()), `${at}${name} の全部が見えない`).toBeNull()
  }
}
/** root の中の文 words の、最初から最後まで（折り返した行も）が見えるか。見えれば true。send なら、先に面を送る（人が最後まで送って読む形）。 */
export async function wordsSeen(root: Locator, words: string, send = false): Promise<true | string> {
  return root.evaluate(
    (el, { words: target, send: scroll }) => {
      const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
      for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
        const from = (n.textContent ?? '').indexOf(target)
        if (from < 0) continue
        const range = document.createRange()
        range.setStart(n, from)
        range.setEnd(n, from + target.length)
        if (scroll) {
          for (let p = n.parentElement; p !== null; p = p.parentElement) {
            if (!/auto|scroll/.test(getComputedStyle(p).overflowY)) continue
            const box = p.getBoundingClientRect()
            p.scrollTop += range.getBoundingClientRect().top - box.top - box.height / 2
          }
        }
        const clear = [...range.getClientRects()].every((r) => {
          const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
          return r.top >= 0 && r.bottom <= window.innerHeight && hit !== null && n.parentElement!.contains(hit)
        })
        return clear ? (true as const) : '見えない（切れているか、覆われている）'
      }
      return 'その文がない'
    },
    { words, send },
  )
}
/** 入力の欄の、今見えている高さが何行分か（切り取る祖先の区画の端でも切る。exam-frame.e2e.ts と同じ数え方）。 */
export async function visibleLines(target: Locator): Promise<number> {
  return target.evaluate((el) => {
    const s = getComputedStyle(el)
    const line = s.lineHeight === 'normal' ? parseFloat(s.fontSize) * 1.2 : parseFloat(s.lineHeight)
    const rect = el.getBoundingClientRect()
    let top = Math.max(rect.top, 0)
    let bottom = Math.min(rect.bottom, window.innerHeight)
    for (let p = el.parentElement; p !== null && p !== document.documentElement; p = p.parentElement) {
      const ps = getComputedStyle(p)
      if (ps.overflowY === 'visible' && ps.overflowX === 'visible') continue
      const top0 = p.getBoundingClientRect().top + p.clientTop
      top = Math.max(top, top0)
      bottom = Math.min(bottom, top0 + p.clientHeight)
    }
    return Math.max(0, bottom - top - parseFloat(s.paddingTop) - parseFloat(s.paddingBottom)) / line
  })
}
