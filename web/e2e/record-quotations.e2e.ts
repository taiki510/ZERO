// O欄に予診の値を引用する画面の通し試験（#535、M3-06、リスクA）。実装前の受入テスト（docs/specs/record-quotations.md 11.1 の QT-14 と 14節。実装より先に qa が書いた）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる。
//   K-04 の流れ（手の数え方は CASE-01 の通し試験が受け持つ。ここでは押せることと結果だけ）：血圧・脈拍・体重を引用して確定し、出所が残る。
//   14.4 の QS-1〜QS-5（HZ-006）：2つのタブの P1・P1' で候補が混ざらない。患者の違う応答は使わない。切り替えの後に届いた前の患者の候補は捨てる。
//     送れずに残った「保存していない引用」は、患者を切り替えた後に、切り替えた先の患者の記録へ送られない。
//   14.5：P1' の値の ID を名指しした保存（古い画面のまね）は断られ、4欄の入力は残り、どちらの記録にも引用が増えない。
//   14.6：確かめの窓を開いた後に予診が訂正されると確定が止まり、［今の値で引用し直す］の後で確定できる。
//   14.7：見出しの2つの札（出所が変わった・出所を確かめられない）の数え方と、今の値がないとき。
// ここで確かめないこと：検査結果の側の画面（開発用の起動で検査結果を届ける準備が要る。サーバーの約束は tests/Zero.Api.Tests/Records/Issue535* が受け持つ）、
//   引用の保存の応答が切り替えの後に届く場合、候補の上限の外の文言。画面の試験（vitest）か CASE-01 の場面5で確かめる（PR の本文）。
// 架空の患者だけを使う（同じ読みのカナを2人に付け、毎回ちがう値にする）。画面の大きさは 1366×768。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep QT-14（CI は ci.yml の e2e）。
//
// 設計メモが名前（role と accessible name）を決めていない所は、下の「画面の部品」の1か所にまとめた。実装の名前に合わせるのはここだけにする。
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'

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

// ---------- 準備（流れの外。API） ----------

type Visit = { number: string; patientId: string; encounterId: string }

/** 医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。 */
async function prepareVisit(page: Page, kana: string, birthDate: string, name: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const person = { name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...person })
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(), ...person, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates },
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
  return { number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

type Kind = 'systolic_bp' | 'diastolic_bp' | 'pulse_rate' | 'body_weight'
type Values = Partial<Record<Kind, string>>
type Pre = { preinterviewId: string; versionNumber: number; measuredAt: string }
type PreList = { preinterviews: { preinterviewId: string; measurements: { measurementId: string; standardKind: string | null }[] }[] }

async function preBody(nurse: Page, visit: Visit, measuredAt: string, values: Values): Promise<Json> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  return {
    requestId: crypto.randomUUID(),
    patientId: visit.patientId,
    measuredAt,
    measurements: Object.entries(values).map(([kind, value]) => {
      const item = items.find((i) => i.standardKind === kind)
      expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
      return { itemId: item!.itemId, unit: item!.unit, value: Number(value), confirmOutOfRange: false }
    }),
  }
}

/** 看護師として、その受付の予診を記録する。 */
async function recordPre(nurse: Page, visit: Visit, values: Values): Promise<Pre> {
  const measuredAt = new Date().toISOString()
  const saved = await apiOk(nurse, 'POST', `/api/encounters/${visit.encounterId}/preinterviews`, await preBody(nurse, visit, measuredAt, values))
  return { preinterviewId: String(saved.preinterviewId), versionNumber: 1, measuredAt }
}

/** 看護師として、予診を訂正する（次の版。渡さない項目は次の版にない）。 */
async function correctPre(nurse: Page, visit: Visit, pre: Pre, values: Values): Promise<void> {
  await apiOk(nurse, 'POST', `/api/preinterviews/${pre.preinterviewId}/corrections`, {
    ...(await preBody(nurse, visit, pre.measuredAt, values)),
    encounterId: visit.encounterId,
    expectedVersionNumber: pre.versionNumber,
    reason: '測り直した（試験の理由）',
  })
}

/** その受付の予診の今の版の測定値の ID（標準の種類 → ID）。 */
async function measurementIds(page: Page, visit: Visit): Promise<Record<string, string>> {
  const list = (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/preinterviews`)) as unknown as PreList
  return Object.fromEntries(list.preinterviews.flatMap((p) => p.measurements.map((m) => [m.standardKind ?? m.measurementId, m.measurementId])))
}

type Quote = { sourceKind: string; sourceId: string; itemName: string; value: string; unit: string; sourceState: string; currentSourceId: string | null }
type RecordRow = { recordId: string; subjective: string; objective: string; assessment: string; plan: string; quotations: Quote[] }
type RecordList = { myDrafts: RecordRow[]; finalizedVersions: RecordRow[] }

async function recordsOf(page: Page, visit: Visit): Promise<RecordList> {
  return (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)) as unknown as RecordList
}

/** 下書きの今の引用の出所の ID（下書きが1件なこと・応答に引用の項目があることも確かめる）。 */
async function draftSources(page: Page, visit: Visit): Promise<string[]> {
  const drafts = (await recordsOf(page, visit)).myDrafts
  expect(drafts, '今の医師の下書きが1件でない').toHaveLength(1)
  expect(Array.isArray(drafts[0].quotations), '下書きの応答に quotations がない（7.3）').toBe(true)
  return drafts[0].quotations.map((q) => q.sourceId)
}

/** 別の利用者のブラウザ（別のセッション）。開ける先は、手元で起動したアプリだけに限る。 */
async function openAs(browser: Browser, user: 'dev-nurse'): Promise<Page> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, user)
  return page
}

// ---------- 画面の部品（設計メモ 14節の文言。名前の決まっていない所の合わせ込みはここだけ） ----------

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const refPanel = (page: Page) => page.getByRole('tabpanel', { name: /本日と前回/ })
const objective = (page: Page) => page.getByRole('textbox', { name: /^O（診察・検査で分かったこと）/ })

/** 参照の面の、値の行（項目の名前を含み、ボタンを含む、いちばん内側の要素）。 */
const refRow = (page: Page, item: string): Locator =>
  refPanel(page).locator('*').filter({ hasText: item }).filter({ has: page.getByRole('button', { name: /O欄に引用|引用しています|引用済み/ }) }).last()
const quoteButton = (page: Page, item: string): Locator => refRow(page, item).getByRole('button', { name: /O欄に引用/ })
const anyQuoteButton = (page: Page): Locator => page.getByRole('button', { name: /O欄に引用/ })

/** O の欄の枠（文の入力と「引用した値」の並びの両方を含む、いちばん内側の要素）。 */
const quotedBox = (page: Page): Locator => page.locator('*').filter({ has: objective(page) }).filter({ hasText: '引用した値' }).last()
/** O の欄の中の、引用の1行（値の文字と［外す］を含む、いちばん内側の要素）。 */
const quotedRow = (page: Page, text: string | RegExp): Locator =>
  quotedBox(page).locator('*').filter({ hasText: text }).filter({ has: page.getByRole('button', { name: /外す/ }) }).last()

async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
}

async function expectExamOf(page: Page, visit: Visit): Promise<void> {
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
}

async function openAndStart(page: Page, visit: Visit): Promise<void> {
  await openExam(page, visit)
  await expectExamOf(page, visit)
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

/** ［O欄に引用］を押し、「引用済み」に変わるまで待つ。 */
async function quote(page: Page, item: string): Promise<void> {
  await quoteButton(page, item).click()
  await expect(refRow(page, item).getByRole('button', { name: /引用済み/ })).toBeDisabled()
}

type Scene = { p1: Visit; p1dash: Visit; pre1: Pre; ids1: Record<string, string>; ids2: Record<string, string> }

/** P1・P1'（同じ読み・違う生年月日）の受付と予診を作り、医師でログインして終える。値は2人で重ならない。看護師のセッションが要る試験は後で openAs する。 */
async function prepareScene(page: Page, birthYear: number): Promise<Scene> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, `${birthYear}-04-05`, '試験 引用')
  const p1dash = await prepareVisit(page, kana, `${birthYear}-04-06`, '試験 引用')
  await logout(page)
  await loginByScreen(page, 'dev-nurse')
  const pre1 = await recordPre(page, p1, { systolic_bp: '138', diastolic_bp: '82', pulse_rate: '72', body_weight: '64.2' })
  await recordPre(page, p1dash, { systolic_bp: '117', diastolic_bp: '69', pulse_rate: '91', body_weight: '58.7' })
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  return { p1, p1dash, pre1, ids1: await measurementIds(page, p1), ids2: await measurementIds(page, p1dash) }
}

// ---------- 試験 ----------

test('#535 QT-14（K-04 の流れ。手の数は CASE-01 で数える）・REQ-303 の4：予診の血圧・脈拍・体重を引用して確定すると、出所のついた引用が確定した版に残り、O欄の文は変わらない', async ({ page }) => {
  test.setTimeout(240000)
  const { p1, ids1 } = await prepareScene(page, 1971)
  await openAndStart(page, p1)
  await objective(page).fill('架空の所見：下腿浮腫なし')

  await quote(page, '血圧')
  await expect(page.getByRole('status').filter({ hasText: 'O欄に引用しました：血圧 138/82 mmHg' })).toHaveCount(1)
  await quote(page, '脈拍')
  await quote(page, '体重')

  // 血圧の上と下は1つのボタン・1行（14.2）。出所の札が付き、単位は表示の名前で出る。
  await expect(quotedRow(page, /血圧\s*138\/82\s*mmHg/)).toContainText('この受付の予診')
  await expect(quotedRow(page, /脈拍\s*72\s*回\/分/)).toContainText('この受付の予診')
  await expect(quotedRow(page, /体重\s*64\.2\s*kg/)).toContainText('この受付の予診')
  await expect(objective(page)).toHaveValue('架空の所見：下腿浮腫なし') // 値は文に写さず、引用として持つ（3.1）
  expect(new Set(await draftSources(page, p1))).toEqual(new Set([ids1.systolic_bp, ids1.diastolic_bp, ids1.pulse_rate, ids1.body_weight]))

  // 確かめの窓に、確定される引用が全部出る（UI-5-1）
  await page.getByRole('button', { name: '内容を確かめて確定する' }).first().click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toContainText(p1.number)
  await expect(dialog).toContainText(/血圧\s*138\/82\s*mmHg/)
  await expect(dialog).toContainText(/脈拍\s*72\s*回\/分/)
  await expect(dialog).toContainText(/体重\s*64\.2\s*kg/)
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(page.getByText(/確定しました/).first()).toBeVisible()

  const finalized = (await recordsOf(page, p1)).finalizedVersions
  expect(finalized).toHaveLength(1)
  expect(finalized[0].objective).toBe('架空の所見：下腿浮腫なし')
  expect(finalized[0].quotations.map((q) => `${q.itemName} ${q.value} ${q.unit} ${q.sourceId}`).sort()).toEqual([
    `体重 64.2 kg ${ids1.body_weight}`,
    `脈拍 72 /min ${ids1.pulse_rate}`,
    `血圧（上） 138 mm[Hg] ${ids1.systolic_bp}`,
    `血圧（下） 82 mm[Hg] ${ids1.diastolic_bp}`,
  ].sort())
  // 確定した記録の札は、記録の受付の日を中に入れる（後日に「この受付」が別の受付を指さないように。14.2）
  const card = page.locator('article.finalized-record').filter({ hasText: '記録1' })
  await expect(card).toContainText(/体重\s*64\.2\s*kg/)
  await expect(card).toContainText(/この記録の受付の予診\s*\d{4}\/\d{2}\/\d{2}/)
})

test("#535 QT-14・QS-1・QS-3・HZ-006（予診の候補だけ。検査結果の候補は API の試験）：2つのタブで同じ読みの P1・P1' を開き、それぞれの引用は自分の患者の値だけになる。患者の違う候補の応答は使わない", async ({ page }) => {
  test.setTimeout(240000)
  const { p1, p1dash, ids1, ids2 } = await prepareScene(page, 1972)
  await openAndStart(page, p1)
  await expect(quoteButton(page, '体重')).toBeVisible()
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openAndStart(tab2, p1dash)

  await quote(tab2, '体重')
  expect(await draftSources(page, p1dash)).toEqual([ids2.body_weight])
  expect(await draftSources(page, p1)).toEqual([])
  await quote(page, '体重') // 先に開いたままの P1 のタブ
  await expect(quotedRow(page, /体重\s*64\.2\s*kg/)).toBeVisible()
  await expect(quotedBox(page)).not.toContainText('58.7')
  expect(await draftSources(page, p1)).toEqual([ids1.body_weight])
  expect(await draftSources(page, p1dash)).toEqual([ids2.body_weight])

  // 応答の patientId が、画面の開いている患者と違うとき：候補を使わず、読み直しを案内する（照らす相手は画面の患者。QS-1）
  await tab2.close()
  await page.route('**/api/records/*/quotation-candidates*', async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, json: { ...((await response.json()) as Json), patientId: p1dash.patientId } })
  })
  await openExam(page, p1)
  await expectExamOf(page, p1)
  await expect(page.getByText(/引用の候補を読み込めませんでした/).first()).toBeVisible()
  await expect(anyQuoteButton(page)).toHaveCount(0)
  await page.unroute('**/api/records/*/quotation-candidates*')
  await page.getByRole('button', { name: '候補を読み直す' }).click()
  await expect(quoteButton(page, '脈拍')).toBeVisible()
  await expect(page.getByText(/引用の候補を読み込めませんでした/)).toHaveCount(0)
})

test("#535 QT-14・QS-2・QS-5・HZ-006（候補の応答だけ。引用の保存の応答が遅れる場合は含まない）：患者を切り替えた後に届いた前の患者の候補は捨て、切り替えた先の患者の値だけを引用する", async ({ page }) => {
  test.setTimeout(240000)
  const { p1, p1dash, ids1, ids2 } = await prepareScene(page, 1973)

  let release = (): void => undefined
  const held = new Promise<void>((resolve) => { release = resolve })
  let late = (): void => undefined
  const lateArrived = new Promise<void>((resolve) => { late = resolve })
  let heldRequests = 0
  await page.route('**/api/records/*/quotation-candidates*', async (route) => {
    if (!route.request().url().includes(p1.patientId)) return route.fallback()
    heldRequests++
    const response = await route.fetch()
    await held
    await route.fulfill({ response }).catch(() => undefined) // 画面が要求を取りやめていたら、届けられない（それでもよい）
    late()
  })
  await openAndStart(page, p1)
  await expect.poll(() => heldRequests).toBeGreaterThan(0)
  await expect(anyQuoteButton(page)).toHaveCount(0) // 候補が届くまで引用できない

  await openAndStart(page, p1dash)
  await expect(quoteButton(page, '体重')).toBeVisible()
  const sent: string[] = []
  page.on('request', (r) => { if (r.method() === 'PUT' && /\/api\/records\/[^/]+\/draft$/.test(r.url())) sent.push(r.postData() ?? '') })
  release()
  await lateArrived
  await expect(quoteButton(page, '体重')).toBeVisible() // 前の患者の候補で描き直されると、照らす ID が合わずボタンが消える
  await expect(refPanel(page)).not.toContainText('64.2')
  await quote(page, '体重')
  await expect(quotedRow(page, /体重\s*58\.7\s*kg/)).toBeVisible()

  expect(sent.some((b) => b.includes(ids2.body_weight))).toBe(true)
  for (const body of sent) for (const id of [p1.patientId, ...Object.values(ids1)]) expect(body).not.toContain(id)
  expect(await draftSources(page, p1dash)).toEqual([ids2.body_weight])
  expect(await draftSources(page, p1)).toEqual([])
})

test("#535 QT-14・QU-3・HZ-006：P1' の値の ID を名指しした引用の保存（古い画面のまね）は断られて知らせが出る。4欄の入力は残って保存され、どちらの記録にも引用が増えない", async ({ page }) => {
  test.setTimeout(240000)
  const { p1, p1dash, ids1, ids2 } = await prepareScene(page, 1974)
  await openAndStart(page, p1)
  await quote(page, '脈拍') // 前からある正しい引用（残ること）

  await page.route('**/api/records/*/draft', async (route) => {
    if (route.request().method() !== 'PUT') return route.fallback()
    await route.continue({ postData: (route.request().postData() ?? '').replaceAll(ids1.body_weight, ids2.body_weight) })
  })
  const soap = { S: '架空の訴え', O: '架空の所見', A: '架空の評価', P: '架空の計画' }
  await page.getByRole('textbox', { name: /^S（患者の訴え）/ }).fill(soap.S)
  await objective(page).fill(soap.O)
  await page.getByRole('textbox', { name: /^A（評価）/ }).fill(soap.A)
  await page.getByRole('textbox', { name: /^P（計画）/ }).fill(soap.P)
  await quoteButton(page, '体重').click()

  await expect(page.getByText(/引用できませんでした：開いている患者の値ではありません/).first()).toBeVisible()
  await expect(page.getByRole('textbox', { name: /^S（患者の訴え）/ })).toHaveValue(soap.S)
  await expect(objective(page)).toHaveValue(soap.O)
  await expect(page.getByRole('textbox', { name: /^A（評価）/ })).toHaveValue(soap.A)
  await expect(page.getByRole('textbox', { name: /^P（計画）/ })).toHaveValue(soap.P)
  await expect(quotedBox(page)).not.toContainText(/体重|58\.7/)

  await expect.poll(async () => (await recordsOf(page, p1)).myDrafts[0]?.plan).toBe(soap.P) // 送り直しで4欄は保存される（14.5 の1・2）
  const draft = (await recordsOf(page, p1)).myDrafts[0]
  expect([draft.subjective, draft.objective, draft.assessment, draft.plan]).toEqual([soap.S, soap.O, soap.A, soap.P])
  expect(draft.quotations.map((q) => q.sourceId)).toEqual([ids1.pulse_rate])
  const other = await recordsOf(page, p1dash)
  expect(other.myDrafts.flatMap((d) => d.quotations)).toEqual([])
  expect(other.finalizedVersions).toEqual([])
})

test('#535 QT-14・QU-4（予診の訂正だけ。検査結果の側は API の試験）：確かめの窓を開いた後に予診が訂正されると確定が止まる。［今の値で引用し直す］の後は、新しい値で確定できる', async ({ page, browser }) => {
  test.setTimeout(300000)
  const { p1, pre1, ids1 } = await prepareScene(page, 1975)
  const nurse = await openAs(browser, 'dev-nurse')
  await openAndStart(page, p1)
  await objective(page).fill('架空の所見：前と同じ')
  await quote(page, '体重')
  await page.getByRole('button', { name: '内容を確かめて確定する' }).first().click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toContainText(/体重\s*64\.2\s*kg/)

  await correctPre(nurse, p1, pre1, { systolic_bp: '138', diastolic_bp: '82', pulse_rate: '72', body_weight: '63.8' })
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(dialog).toContainText(/確定できませんでした。引用した値のうち\s*1件の出所が、引用の後に変わりました/)
  await expect(dialog.getByRole('button', { name: '確定する', exact: true })).toBeDisabled()
  const stopped = await recordsOf(page, p1)
  expect(stopped.finalizedVersions).toEqual([])
  expect(stopped.myDrafts[0].quotations.map((q) => q.sourceId)).toEqual([ids1.body_weight]) // 引用は黙って差し替わらない

  await dialog.getByRole('button', { name: 'やめる' }).click()
  const row = quotedRow(page, /体重\s*64\.2\s*kg/)
  await expect(row).toContainText('引用の後に予診が訂正された')
  await expect(row).toContainText(/今の値：63\.8\s*kg/)
  await expect(page.getByText(/出所が変わった\s*1件/).first()).toBeVisible()
  await row.getByRole('button', { name: /今の値で引用し直す/ }).click()
  await expect(page.getByText(/引用し直しました/).first()).toBeVisible()
  await expect(quotedRow(page, /体重\s*63\.8\s*kg/)).toBeVisible()
  await expect(quotedBox(page)).not.toContainText('64.2')
  await expect(objective(page)).toHaveValue('架空の所見：前と同じ') // 入力は残る

  await page.getByRole('button', { name: '内容を確かめて確定する' }).first().click()
  await expect(dialog).toContainText(/体重\s*63\.8\s*kg/)
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(page.getByText(/確定しました/).first()).toBeVisible()
  const finalized = (await recordsOf(page, p1)).finalizedVersions
  expect(finalized).toHaveLength(1)
  expect(finalized[0].quotations.map((q) => [q.itemName, q.value, q.sourceId])).toEqual([['体重', '63.8', (await measurementIds(page, p1)).body_weight]])
  await nurse.context().close()
})

test("#535 QT-14・QS-5・HZ-006（通信の失敗だけ）：送れずに「保存していない引用」が残ったまま患者を切り替えても、その引用は切り替えた先の P1' の記録に送られない", async ({ page }) => {
  test.setTimeout(240000)
  const { p1, p1dash, ids1 } = await prepareScene(page, 1976)
  await openAndStart(page, p1)
  await expect(quoteButton(page, '体重')).toBeVisible()
  await page.route('**/api/records/*/draft', (route) => (route.request().method() === 'PUT' ? route.abort('connectionfailed') : route.fallback()))
  await quoteButton(page, '体重').click()
  await expect(page.getByText(/保存していない引用/).first()).toBeVisible()

  // 切り替えの確かめで、入力（引用）を捨てて移る
  await openExam(page, p1dash)
  await page.getByRole('button', { name: '入力を捨てて移る' }).click()
  await expectExamOf(page, p1dash)
  await page.unroute('**/api/records/*/draft')
  const sent: { url: string; body: string }[] = []
  page.on('request', (r) => { if (r.method() === 'PUT' && /\/api\/records\/[^/]+\/draft$/.test(r.url())) sent.push({ url: r.url(), body: r.postData() ?? '' }) })
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
  await expect(page.getByText(/保存していない引用/)).toHaveCount(0)
  await objective(page).fill('切り替えた後の架空の所見')
  await expect.poll(async () => (await recordsOf(page, p1dash)).myDrafts[0]?.objective, { timeout: 30000 }).toBe('切り替えた後の架空の所見')

  const target = (await recordsOf(page, p1dash)).myDrafts[0]
  expect(sent.length).toBeGreaterThan(0)
  for (const { url, body } of sent) {
    expect(url).toContain(target.recordId)
    for (const id of [p1.patientId, ...Object.values(ids1)]) expect(body).not.toContain(id)
  }
  expect(target.quotations).toEqual([])
  expect(await draftSources(page, p1)).toEqual([])
})

test('#535 QT-14・QU-5（下書きの O の欄と見出しだけ。版・過去の記録・時系列の印は含まない）：出所の状態を見出しの2つの札に分けて数え、今の値がない引用には引用し直しを出さない', async ({ page }) => {
  test.setTimeout(240000)
  const { p1 } = await prepareScene(page, 1977)
  await openAndStart(page, p1)
  await quote(page, '脈拍')
  await quote(page, '体重')

  // 応答の状態だけを差し替えて、同じ下書きを開き直す（サーバーが状態を正しく決めることは QT-07・QT-08 が受け持つ）
  let states: Record<string, string> = {}
  const pattern = `**/api/encounters/${p1.encounterId}/records`
  await page.route(pattern, async (route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    const json = (await response.json()) as RecordList
    for (const q of json.myDrafts.flatMap((d) => d.quotations)) {
      q.sourceState = states[q.itemName] ?? 'current'
      q.currentSourceId = null // 同じ項目が訂正で消えた場合（7.3）
    }
    await route.fulfill({ response, json })
  })
  const changed = page.getByText(/出所が変わった\s*\d+件/)
  const unknown = page.getByText(/出所を確かめられない\s*\d+件/)
  const reopen = async (next: Record<string, string>): Promise<void> => {
    states = next
    await openExam(page, p1)
    await expectExamOf(page, p1)
    await expect(quotedRow(page, /体重\s*64\.2\s*kg/)).toBeVisible()
  }

  await reopen({ 体重: 'unknown' })
  await expect(unknown.first()).toHaveText(/出所を確かめられない\s*1件/)
  await expect(changed).toHaveCount(0) // 分からないだけのものを「変わった」と言い切らない
  await expect(quotedRow(page, /体重\s*64\.2\s*kg/)).toContainText('出所の状態を確かめられませんでした')

  await reopen({ 脈拍: 'superseded', 体重: 'unknown' })
  await expect(changed.first()).toHaveText(/出所が変わった\s*1件/)
  await expect(unknown.first()).toHaveText(/出所を確かめられない\s*1件/)
  const superseded = quotedRow(page, /脈拍\s*72\s*回\/分/)
  await expect(superseded).toContainText('引用の後に予診が訂正された')
  await expect(superseded).toContainText('今の値はありません')
  await expect(superseded.getByRole('button', { name: /外す/ })).toBeVisible()
  await expect(superseded.getByRole('button', { name: /今の値で引用し直す/ })).toHaveCount(0)

  await reopen({ 体重: 'withdrawn' })
  await expect(changed.first()).toHaveText(/出所が変わった\s*1件/)
  await expect(unknown).toHaveCount(0)
  const withdrawn = quotedRow(page, /体重\s*64\.2\s*kg/)
  await expect(withdrawn).toContainText('引用の後に予診が取消された')
  await expect(withdrawn.getByRole('button', { name: /今の値で引用し直す/ })).toHaveCount(0)

  // current でない引用がある下書きは、確かめの窓で確定できない（14.6）
  await page.getByRole('button', { name: '内容を確かめて確定する' }).first().click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toContainText(/出所が変わった引用が\s*1件あります/)
  await expect(dialog.getByRole('button', { name: '確定する', exact: true })).toBeDisabled()
})
