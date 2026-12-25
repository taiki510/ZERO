// 処方の訂正・取消の画面の通し試験（#1071。U-4。リスクA。REQ-405・REQ-323）。実装より先に qa が書いた（実装前の受入テスト。画面がまだないので落ちる）。
// 設計の正本は docs/specs/prescriptions-ui.md 14節（確かめの表は 14.17）。本物のブラウザと手元で起動したアプリで、次を確かめる。
//   PC-V4・HZ-136（受入条件9）：2つのタブで同じ読みの P1・P1' を開き、片方の訂正の確定・取消がもう片方の処方を変えない。患者を取り違えた取消はサーバーが断り、画面は「していない」と出す。
//   PC-V16 (1)・HZ-007：P1 の取消の前の処方の一覧が、P1' を開いた後に届いても窓も中身も出ない（(2)〜(4) は画面の試験）。
//   PC-V3c・HZ-158：「受付済み」に戻した受付で、診察を始めずに取消まで通る（「予診済み」と、訂正の下書きのある場合は画面の試験）。
//   PC-V14：キーボードだけで訂正の確定と取消が通り、Enter の連打で確定・取消にならない。
//   PC-V1・PC-V2：最も長い取消の窓・訂正の窓で、患者の識別と操作のボタンが、4つの時点で見え続ける。
//   PC-V8・HZ-141：前の日の受付に残った訂正の下書きを、行き先の列の一覧から開いて破棄する（確定の側・0件・失敗は画面の試験）。
// PC-V9 の列の右端と行の数は reception-first-view.e2e.ts・reception-frame.e2e.ts に置く。
// 準備（患者・受付・処方の確定・状態の戻し）は API で行う（同じ利用者・同じ Cookie）。架空の患者だけを使う（同じ読みのカナは毎回ちがう値）。
// 受付の状態「会計待ち」は、窓が開く前に読む受付1件の応答の状態だけを差し替えて作る（会計連携の送信を通し試験で流さないため）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-corrections
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(extra = ''): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}${extra}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json; text: string }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json, text }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path} ${r.text}`).toBeLessThan(400)
  return r.json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

type Visit = { number: string; patientId: string; encounterId: string }

/** 準備（API。医事職員で）：架空の患者と受付を作る。kana を渡すと同じ読みの患者を作る（生年月日で見分ける）。 */
async function prepareVisit(page: Page, kana: string, birthDate: string, name = '試験 太郎'): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const body = { name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  let created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (created.status === 409) {
    const candidatePatientIds = ((created.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status, created.text).toBeLessThan(400)
  const patientId = String(created.json.patientId)
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'first', identityLinkAcknowledged: false,
  })
  return { number: String(created.json.patientNumber).padStart(7, '0'), patientId, encounterId: String(encounter.encounterId) }
}

const own = (v: Visit) => ({ patientId: v.patientId, encounterId: v.encounterId })

type Drug = { name: string; code: string; releaseId: string }
type Masters = { drugs: Drug[]; usage: { code: string; releaseId: string } }

async function masters(page: Page): Promise<Masters> {
  const drugs = ((await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')).items as (Drug & { units: { code: string }[] })[]).filter((d) => d.units.some((u) => u.code === 'tablet'))
  const usage = ((await apiOk(page, 'GET', '/api/order-masters/usages')).items as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]).find((u) => u.durationKind === 'days' && u.timesPerDay === 3)
  if (drugs.length < 2 || usage === undefined) throw new Error('架空のマスタに、錠の薬が2つか、1日3回の用法がない')
  return { drugs, usage }
}

function rxLine(m: Masters, lineNo: number, drug: Drug, amount: string): Json {
  return {
    lineNo, drugReleaseId: drug.releaseId, drugCode: drug.code, dose: { mode: 'uniform', amount, unit: 'tablet', per: 'once', substance: 'product' },
    usageReleaseId: m.usage.releaseId, usageCode: m.usage.code, duration: { kind: 'days', value: '28' }, note: '',
  }
}

type Rx = { prescriptionId: string; versionId: string }

/** 準備（API。医師で）：診察を始め、院外の処方を1件確定する。 */
async function prescribe(page: Page, v: Visit, lines: Json[]): Promise<Rx> {
  await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
  const created = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const path = `/api/prescriptions/${String(created.prescriptionId)}`
  const numbers = { versionNumber: 1, attemptNumber: 1 }
  const saved = await numbered(page, 'PUT', `${path}/draft`, { ...own(v), expectedRevision: created.revision, dispensing: 'outside', lines }, numbers)
  const done = await numbered(page, 'POST', `${path}/finalize`, { ...own(v), requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledgedNoteLines: [] }, numbers)
  return { prescriptionId: String(created.prescriptionId), versionId: String(done.versionId) }
}

/** 準備（API。医師で）：訂正の下書きを作って保存する。 */
async function startCorrection(page: Page, v: Visit, rx: Rx, over: Json): Promise<void> {
  const started = await apiOk(page, 'POST', `/api/prescriptions/${rx.prescriptionId}/corrections`, { ...own(v), requestId: crypto.randomUUID(), baseVersionId: rx.versionId })
  const numbers = { versionNumber: Number(started.versionNumber), attemptNumber: Number(started.attemptNumber) }
  await numbered(page, 'PUT', `/api/prescriptions/${rx.prescriptionId}/draft`, { ...own(v), expectedRevision: started.revision, dispensing: 'outside', ...over }, numbers)
}

/**
 * 番号の照合（PR #1077 の E1）が入る前のサーバーは、版と試みの番号を「知らない項目」として 400 で断る。入った後は、必ず要る形にもできる。
 * ここは準備の口なので、番号を付けて送り、知らない項目と断られたときだけ番号なしで送り直す（番号の照合そのものは API の受入テストが確かめる）。
 */
async function numbered(page: Page, method: string, path: string, body: Json, numbers: Json): Promise<Json> {
  const first = await api(page, method, path, { ...body, ...numbers })
  const unknown = first.status === 400 && Object.hasOwn((first.json.errors ?? {}) as Json, 'versionNumber')
  if (unknown) return apiOk(page, method, path, body)
  expect(first.status, `${method} ${path} ${first.text}`).toBeLessThan(400)
  return first.json
}

/** 準備（API。医師で）：記録を確定して「診察終了」にする。 */
async function finishExamination(page: Page, v: Visit): Promise<void> {
  const detail = await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)
  const record = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(page, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '架空の計画' })
  await apiOk(page, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  expect(await statusOf(page, v)).toBe('examination_finished')
}

const statusOf = async (page: Page, v: Visit) => String((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)).status)

type ListView = {
  finalized: { prescriptionId: string; versionId: string; versionNumber: number; lines: { drugCode: string; dose: { amount: string | number } }[] }[]
  cancelled: { prescriptionId: string; cancellation: { cause: string; reason: string } }[]
  myDrafts: { prescriptionId: string }[]
}
async function listOf(page: Page, v: Visit): Promise<ListView> {
  return (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/prescriptions`)) as unknown as ListView
}
/** 処方が変わっていないかを照らす形（確定・取消・下書きの全体）。 */
const stateOf = async (page: Page, v: Visit) => {
  const l = await listOf(page, v)
  return JSON.stringify([l.finalized, l.cancelled, l.myDrafts])
}

async function openExam(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${v.number}`) })).toBeVisible()
}

const orderTabs = (page: Page) => page.getByRole('tablist', { name: '指示の面' })
/** 処方の面（記録の面と分ける）。 */
const rxPanel = (page: Page) => page.getByRole('tabpanel', { name: /^処方/ })

async function openRx(page: Page, v: Visit): Promise<Locator> {
  await openExam(page, v)
  const tab = orderTabs(page).getByRole('tab', { name: /^処方/ })
  await tab.click()
  await expect(tab).toHaveAttribute('aria-selected', 'true')
  return rxPanel(page)
}

/** 薬の名前を持つ処方のカードのボタン。ないときに、試験の持ち時間いっぱいまで待たせない。 */
async function cardButton(page: Page, drug: Drug, name: string): Promise<Locator> {
  const b = rxPanel(page).getByRole('article').filter({ hasText: drug.name }).getByRole('button', { name, exact: true })
  await expect(b, `処方のカードに［${name}］がない`).toBeVisible()
  return b
}

const cancelDialog = (page: Page) => page.getByRole('dialog', { name: '処方を取消にする' })
const confirmDialog = (page: Page) => page.getByRole('dialog', { name: '処方の訂正を確定する' })
const CANCEL_REASON = '架空の理由：同じ読みの別の患者に確定した'

async function openCancel(page: Page, drug: Drug): Promise<Locator> {
  await (await cardButton(page, drug, '取消にする')).click()
  const d = cancelDialog(page)
  await expect(d.getByRole('radio', { name: /^取り違え/ })).toBeVisible()
  return d
}

async function fillCancel(d: Locator, cause: RegExp, reason = CANCEL_REASON): Promise<void> {
  await d.getByRole('radio', { name: cause }).check()
  await d.getByLabel(/理由（1〜500文字/).fill(reason)
  for (const c of await d.getByRole('checkbox').all()) await c.check()
}

const isPost = (suffix: string) => (r: { method: () => string; url: () => string }) => r.method() === 'POST' && new URL(r.url()).pathname.startsWith('/api/prescriptions/') && new URL(r.url()).pathname.endsWith(suffix)

/** この後にこのページから出る、処方への書き込みの要求を覚える。 */
function recordPosts(page: Page, suffix: string): Json[] {
  const sent: Json[] = []
  page.on('request', (r) => {
    if (isPost(suffix)(r)) sent.push({ path: new URL(r.url()).pathname, ...(r.postDataJSON() as Json) })
  })
  return sent
}

const focusText = (page: Page) =>
  page.evaluate(() => {
    const a = document.activeElement
    return a === null || a === document.body ? '(body)' : (a.textContent ?? '')
  })

/** Tab を押して、target にフォーカスが来るまで進める。 */
async function tabUntil(page: Page, target: Locator, max = 40): Promise<void> {
  for (let i = 0; i < max; i++) {
    if (await target.evaluate((el) => el === document.activeElement)) return
    await page.keyboard.press('Tab')
  }
  await expect(target).toBeFocused()
}

/** 準備：同じ読みの P1・P1'（処方の薬は別々）。終わると医師でログインしている。 */
async function prepareTwo(page: Page, births: [string, string]): Promise<{ p1: Visit; p1dash: Visit; rx1: Rx; rx2: Rx; drug1: Drug; drug2: Drug }> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, births[0])
  const p1dash = await prepareVisit(page, kana, births[1])
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const m = await masters(page)
  const [drug1, drug2] = m.drugs as [Drug, Drug]
  return { p1, p1dash, drug1, drug2, rx1: await prescribe(page, p1, [rxLine(m, 1, drug1, '1')]), rx2: await prescribe(page, p1dash, [rxLine(m, 1, drug2, '1')]) }
}

test("PC-V4・HZ-136（受入条件9）：2つのタブで同じ読みの P1・P1' を開き、P1' のタブで訂正の確定と取消をしても P1 の処方は変わらず、P1 のタブの取消も P1' を変えない。患者を取り違えた取消はサーバーが断り、画面は「取消にしていません」と出す", async ({ page }) => {
  test.setTimeout(240000)
  const { p1, p1dash, rx1, rx2, drug1, drug2 } = await prepareTwo(page, ['1975-06-01', '1975-06-02'])
  await openRx(page, p1)
  const tab2 = await page.context().newPage()
  await tab2.setViewportSize({ width: 1366, height: 768 })
  await tab2.goto('/')
  await openRx(tab2, p1dash)
  const p1Before = await stateOf(page, p1)

  // ① P1' のタブで訂正を確定する。要求は P1' の患者・受付・処方の版。P1 は変わらない
  const starts = recordPosts(tab2, '/corrections')
  const finals = recordPosts(tab2, '/finalize')
  await (await cardButton(tab2, drug2, '訂正する')).click()
  await rxPanel(tab2).getByRole('textbox', { name: /訂正の理由/ }).fill('架空の理由：1回量の入力の誤り')
  await rxPanel(tab2).getByLabel('量', { exact: true }).fill('2')
  await rxPanel(tab2).getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()
  const confirm = confirmDialog(tab2)
  await expect(confirm).toContainText(p1dash.number)
  await expect(confirm).not.toContainText(p1.number)
  await expect(confirm).not.toContainText(drug1.name)
  await confirm.getByRole('button', { name: '訂正を確定する' }).click()
  await expect(rxPanel(tab2).getByText(/の訂正を確定しました/)).toBeVisible()
  expect(starts).toEqual([expect.objectContaining({ path: `/api/prescriptions/${rx2.prescriptionId}/corrections`, ...own(p1dash), baseVersionId: rx2.versionId })])
  expect(finals).toEqual([expect.objectContaining({ path: `/api/prescriptions/${rx2.prescriptionId}/finalize`, ...own(p1dash) })])
  const corrected = await listOf(page, p1dash)
  expect(corrected.finalized.map((f) => [f.prescriptionId, f.versionNumber, Number(f.lines[0].dose.amount)])).toEqual([[rx2.prescriptionId, 2, 2]])
  expect(await stateOf(page, p1)).toBe(p1Before)

  // ② 開いたままの P1 のタブで P1 の処方を取消す。P1' の処方は第2版のまま
  const p1dashBefore = await stateOf(page, p1dash)
  const cancels = recordPosts(page, '/cancel')
  // まず、要求が P1' の患者を名指ししてしまう場合（古い画面のまね）：サーバーが断り、どちらも変わらない
  await page.route('**/api/prescriptions/*/cancel', async (route) => {
    await route.continue({ postData: JSON.stringify({ ...(route.request().postDataJSON() as Json), patientId: p1dash.patientId }) })
  })
  let d = await openCancel(page, drug1)
  await expect(d).toContainText(p1.number)
  await expect(d).not.toContainText(p1dash.number)
  await fillCancel(d, /^その他/)
  await d.getByRole('button', { name: '取消にする' }).click()
  await expect(rxPanel(page).getByText(/取消にしていません/)).toBeVisible()
  await expect(cancelDialog(page)).toHaveCount(0)
  await page.unroute('**/api/prescriptions/*/cancel')
  expect(await stateOf(page, p1)).toBe(p1Before)
  expect(await stateOf(page, p1dash)).toBe(p1dashBefore)

  // 開き直して取消す
  await openRx(page, p1)
  d = await openCancel(page, drug1)
  await fillCancel(d, /^取り違え/)
  await d.getByRole('button', { name: '取消にする' }).click()
  await expect(rxPanel(page).getByText(/を取消にしました/)).toBeVisible()
  expect(cancels.at(-1)).toMatchObject({ path: `/api/prescriptions/${rx1.prescriptionId}/cancel`, ...own(p1), versionId: rx1.versionId, cause: 'mixup', reason: CANCEL_REASON })
  const after = await listOf(page, p1)
  expect(after.finalized).toHaveLength(0)
  expect(after.cancelled.map((c) => [c.prescriptionId, c.cancellation.cause])).toEqual([[rx1.prescriptionId, 'mixup']])
  expect(await stateOf(page, p1dash)).toBe(p1dashBefore)

  // ③ 逆：P1' のタブで P1' の処方（第2版）を取消す。P1 の側は②のまま
  const p1After = await stateOf(page, p1)
  d = await openCancel(tab2, drug2)
  await expect(d).toContainText(p1dash.number)
  await fillCancel(d, /^その他/)
  await d.getByRole('button', { name: '取消にする' }).click()
  await expect(rxPanel(tab2).getByText(/を取消にしました/)).toBeVisible()
  expect((await listOf(page, p1dash)).cancelled.map((c) => c.prescriptionId)).toEqual([rx2.prescriptionId])
  expect(await stateOf(page, p1)).toBe(p1After)
})

test("PC-V16 (1)（(2)〜(4) は画面の試験）・HZ-007：P1 の［取消にする］の後の処方の一覧が、P1' を開いた後に届いても、P1' の画面に取消の窓も P1 の薬の名前・患者ID も出ず、取消の要求も出ない", async ({ page }) => {
  test.setTimeout(240000)
  const { p1, p1dash, drug1, drug2 } = await prepareTwo(page, ['1975-06-03', '1975-06-04'])
  const before = [await stateOf(page, p1), await stateOf(page, p1dash)]
  const cancels = recordPosts(page, '/cancel')
  await openRx(page, p1)
  const button = await cardButton(page, drug1, '取消にする')

  const held: Route[] = []
  const hold = async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    held.push(route)
  }
  const url = `**/api/encounters/${p1.encounterId}/prescriptions*`
  await page.route(url, hold)
  await button.click()
  await expect.poll(() => held.length, { message: '取消の窓の前に、処方の一覧を読み直していない（PU-9）' }).toBeGreaterThanOrEqual(1)
  await openRx(page, p1dash)
  await cardButton(page, drug2, '取消にする')
  await page.unroute(url, hold)
  for (const r of held) {
    // 画面が要求を自分で取り消していたら（正しい作り方の1つ）送れないので、そのまま進む
    await r.continue().catch(() => undefined)
    await r.request().response().catch(() => null)
  }
  for (let i = 0; i < 6; i++) {
    await expect(page.getByRole('dialog')).toHaveCount(0, { timeout: 100 })
    await expect(page.getByRole('main').getByText(drug1.name)).toHaveCount(0, { timeout: 100 })
    await expect(rxPanel(page).getByText(p1.number)).toHaveCount(0, { timeout: 100 })
    await page.waitForTimeout(250)
  }
  expect(cancels).toHaveLength(0)
  expect([await stateOf(page, p1), await stateOf(page, p1dash)]).toEqual(before)
})

test('PC-V3c（「受付済み」・訂正の下書きなしだけ）・HZ-158：状態を戻した受付に残る処方を、診察を始めずに取消でき、受付の状態は「受付済み」のまま。［訂正する］は押せない', async ({ page }) => {
  test.setTimeout(180000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, uniqueKana(), '1975-06-05')
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const m = await masters(page)
  const drug = m.drugs[0] as Drug
  const rx = await prescribe(page, v, [rxLine(m, 1, drug, '1')])
  const seq = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)).statusSequence
  await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/status-reverts`, { requestId: crypto.randomUUID(), patientId: v.patientId, fromStatus: 'in_examination', toStatus: 'accepted', expectedSequence: seq, reason: '架空の理由：別の患者の受付で診察を始めた' })
  expect(await statusOf(page, v)).toBe('accepted')

  await openRx(page, v)
  await expect(await cardButton(page, drug, '訂正する')).toBeDisabled()
  await expect(rxPanel(page).getByText('訂正は、［診察を始める］を押してから書けます。')).toBeVisible()
  const d = await openCancel(page, drug)
  await expect(d).toContainText('この受付は「受付済み」です。出し直すときは、［診察を始める］を押してから、この受付で新しく処方を書きます。')
  await fillCancel(d, /^取り違え/)
  await d.getByRole('button', { name: '取消にする' }).click()
  await expect(rxPanel(page).getByText(/を取消にしました/)).toBeVisible()
  expect((await listOf(page, v)).cancelled.map((c) => c.prescriptionId)).toEqual([rx.prescriptionId])
  expect(await statusOf(page, v)).toBe('accepted')
})

test('PC-V14：「診察終了」の受付で、キーボードだけで訂正の確定と取消が通り、窓を開いた直後の Enter の連打・理由の欄の Enter では確定も取消もされず、Esc は［やめる］と同じ', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, uniqueKana(), '1975-06-06')
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const m = await masters(page)
  const drug = m.drugs[0] as Drug
  const rx = await prescribe(page, v, [rxLine(m, 1, drug, '1')])
  await finishExamination(page, v)
  await openRx(page, v)
  const finals = recordPosts(page, '/finalize')
  const cancels = recordPosts(page, '/cancel')
  const enterThrice = async () => {
    for (let i = 0; i < 3; i++) await page.keyboard.press('Enter')
    await page.waitForTimeout(300)
  }

  // 流れ1：［訂正する］→ 理由 → 量 → 確かめの窓 → 確定
  await (await cardButton(page, drug, '訂正する')).focus()
  await page.keyboard.press('Enter')
  const reason = rxPanel(page).getByRole('textbox', { name: /訂正の理由/ })
  await expect(reason).toBeFocused()
  await page.keyboard.type('架空の理由：1回量の入力の誤り')
  const amount = rxPanel(page).getByLabel('量', { exact: true })
  await tabUntil(page, amount)
  await page.keyboard.press('ControlOrMeta+a')
  await page.keyboard.type('2')
  const toConfirm = rxPanel(page).getByRole('button', { name: '内容を確かめて訂正を確定する' })
  await expect(toConfirm).toBeEnabled()
  await tabUntil(page, toConfirm)
  await page.keyboard.press('Enter')
  const confirm = confirmDialog(page)
  await expect(confirm.getByRole('heading', { name: '処方の訂正を確定する' })).toBeFocused()
  await enterThrice()
  await expect(confirm).toBeVisible()
  expect(finals).toHaveLength(0)
  await tabUntil(page, confirm.getByRole('button', { name: '訂正を確定する' }))
  await page.keyboard.press('Enter')
  await expect(confirm).toBeHidden()
  await expect.poll(() => focusText(page)).toContain('の訂正を確定しました')
  expect(finals).toHaveLength(1)
  expect((await listOf(page, v)).finalized.map((f) => [f.versionNumber, Number(f.lines[0].dose.amount)])).toEqual([[2, 2]])

  // 流れ2：［取消にする］→ 区分 → 理由 → チェック →［やめる］→［取消にする］
  const start = await cardButton(page, drug, '取消にする')
  await start.focus()
  await page.keyboard.press('Enter')
  const d = cancelDialog(page)
  await expect(d.getByRole('heading', { name: '処方を取消にする' })).toBeFocused()
  await enterThrice()
  await expect(d).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(d).toBeHidden()
  await expect(start).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(d.getByRole('heading', { name: '処方を取消にする' })).toBeFocused()
  const mixup = d.getByRole('radio', { name: /^取り違え/ })
  await tabUntil(page, mixup)
  await page.keyboard.press('Space')
  await expect(mixup).toBeChecked()
  const text = d.getByLabel(/理由（1〜500文字/)
  await tabUntil(page, text, 3)
  await page.keyboard.type(CANCEL_REASON)
  await page.keyboard.press('Enter') // 改行。送らない
  await page.keyboard.type('2行目')
  const check = d.getByRole('checkbox', { name: 'この受付では、このままでは処方を出し直せないことを確かめた' })
  await tabUntil(page, check, 3)
  await page.keyboard.press('Space')
  await expect(check).toBeChecked()
  await page.keyboard.press('Tab')
  await expect(d.getByRole('button', { name: 'やめる' })).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(d.getByRole('button', { name: '取消にする' })).toBeFocused()
  expect(cancels).toHaveLength(0)
  await page.keyboard.press('Enter')
  await expect(d).toBeHidden()
  await expect.poll(() => focusText(page)).toContain('を取消にしました')
  expect(cancels).toHaveLength(1)
  expect(cancels[0]).toMatchObject({ ...own(v), cause: 'mixup', reason: `${CANCEL_REASON}\n2行目` })
  expect((await listOf(page, v)).cancelled.map((c) => c.prescriptionId)).toEqual([rx.prescriptionId])
})

// ---------- 最も長い窓の見え方（PC-V1・PC-V2） ----------

const LONG_NAME = '試験 長名前太郎左衛門之助輔' // 14字（空白を含む）
const LONG_KANA = 'ナガイナマエノタロウスケ' // 「カクウ」・空白・6字に足して、カナ全体で22字

/** 準備：氏名・カナの長い、同じ読みの患者がいる患者と、8行の処方。終わると医師でログインしている。 */
async function prepareLong(page: Page, births: [string, string]): Promise<{ v: Visit; m: Masters; rx: Rx; lines: Json[] }> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana(LONG_KANA)
  const v = await prepareVisit(page, kana, births[0], LONG_NAME)
  await prepareVisit(page, kana, births[1], LONG_NAME)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const m = await masters(page)
  const lines = Array.from({ length: 8 }, (_, i) => rxLine(m, i + 1, m.drugs[i % (m.drugs.length - 1)] as Drug, '1'))
  return { v, m, lines, rx: await prescribe(page, v, lines) }
}

/** 項目ごとに、全体が画面の中（スクロールする区画の見えている所）にある。窓も画面からはみ出さず、ページはスクロールしない。 */
async function allSeen(page: Page, d: Locator, birth: string, number: string, buttons: string[], when: string): Promise<void> {
  const height = page.viewportSize()!.height
  const items: [string, Locator][] = [
    ['氏名', d.getByText(/試験\s長名前太郎左衛門之助輔/).first()],
    ['患者ID', d.getByText(number).first()],
    ['生年月日と年齢', d.getByText(new RegExp(`${birth}（満\\d+歳）`)).first()],
    ...buttons.map((b): [string, Locator] => [b, d.getByRole('button', { name: b, exact: true })]),
  ]
  for (const [label, l] of items) await expect(l, `1366×${height}・${when}：${label}が見えない`).toBeInViewport({ ratio: 1 })
  expect(await page.evaluate(() => window.scrollY), `1366×${height}・${when}：ページがスクロールした`).toBe(0)
  const box = await d.boundingBox()
  expect(box !== null && box.y >= 0 && box.y + box.height <= height + 0.5, `1366×${height}・${when}：窓が画面からはみ出た`).toBe(true)
}

/** 書き込みの応答を止め、放すと「届かなかった」にする（サーバーには送らない）。 */
async function holdThenLose(page: Page, url: string): Promise<() => Promise<void>> {
  let release: () => void = () => undefined
  const gate = new Promise<void>((r) => (release = r))
  await page.route(url, async (route) => {
    await gate
    await route.abort('connectionreset')
  })
  return async () => release()
}

for (const height of [660, 768]) {
  test(`PC-V1：1366×${height} で、処方8行・会計待ち・長い氏名の取消の窓の、氏名・患者ID・生年月日と年齢・［やめる］・実行のボタンが、開いた直後・最後までスクロールした後・送信中・結果が分からない間に見え続ける`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize({ width: 1366, height })
    const { v, m, rx } = await prepareLong(page, [`1975-06-${height === 660 ? '07' : '08'}`, '1975-06-09'])
    await openRx(page, v)
    // 窓の前に読む受付1件を「会計待ち」にする（ほかの値は本物の応答のまま）
    await page.route(`**/api/encounters/${v.encounterId}`, async (route) => {
      const response = await route.fetch()
      await route.fulfill({ response, json: { ...((await response.json()) as Json), status: 'awaiting_billing', revert: null } })
    })
    const d = await openCancel(page, m.drugs[0] as Drug)
    await expect(d).toContainText('この受付は「会計待ち」で、状態を戻せないため')
    await expect(d).toContainText('同じ読み')
    const birth = height === 660 ? '1975/06/07' : '1975/06/08'
    await allSeen(page, d, birth, v.number, ['やめる', '取消にする'], '開いた直後')
    // 患者・受付のほかに、「次の処方を…」の文も留める（14.6）
    await expect(d.getByText('次の処方を取消にします。取消にした処方は元に戻せません。')).toBeInViewport({ ratio: 1 })

    await fillCancel(d, /^取り違え/, '架空の理由：'.repeat(20))
    await d.getByRole('checkbox').last().scrollIntoViewIfNeeded()
    await expect(d.getByRole('checkbox').last()).toBeInViewport({ ratio: 1 })
    await allSeen(page, d, birth, v.number, ['やめる', '取消にする'], '最後までスクロールした後')
    // 8行目も、内容の区画のスクロールで読める
    await d.getByRole('row').last().scrollIntoViewIfNeeded()
    await expect(d.getByRole('row').last()).toBeInViewport({ ratio: 1 })

    const lose = await holdThenLose(page, '**/api/prescriptions/*/cancel')
    await d.getByRole('button', { name: '取消にする' }).click()
    await expect(d.getByText('取消にしています…')).toBeInViewport({ ratio: 1 })
    await allSeen(page, d, birth, v.number, ['やめる'], '送信中')
    await lose()
    await expect(d.getByText(/取消にできたかどうか確かめられませんでした/)).toBeInViewport({ ratio: 1 })
    await allSeen(page, d, birth, v.number, ['やめる', '取消にできたか確かめる'], '結果が分からない間')
    expect((await listOf(page, v)).finalized.map((f) => f.prescriptionId)).toEqual([rx.prescriptionId])
  })

  test(`PC-V2：1366×${height} で、8行のうち1行を変え・1行を足し・1行を消し、院外から院内に変え、理由500文字の訂正の窓の、氏名・患者ID・生年月日と年齢・ボタンが4つの時点で見え続け、スクロールすると理由・変更の表・第2版の全体が読める`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize({ width: 1366, height })
    const { v, m, rx, lines } = await prepareLong(page, [`1975-06-${height === 660 ? '10' : '11'}`, '1975-06-12'])
    const reason = '架空の理由を書く。'.repeat(56).slice(0, 499) + '終'
    expect(reason).toHaveLength(500)
    const added = m.drugs[m.drugs.length - 1] as Drug // 第1版にない薬
    const next = [{ ...lines[0], dose: { ...(lines[0].dose as Json), amount: '2' } }, ...lines.slice(1, 7), rxLine(m, 8, added, '1')]
    await startCorrection(page, v, rx, { dispensing: 'inside', lines: next, correctionReason: reason })
    await openRx(page, v)
    const open = rxPanel(page).getByRole('button', { name: '内容を確かめて訂正を確定する' })
    await expect(open).toBeVisible()
    await open.click()
    const d = confirmDialog(page)
    await expect(d).toContainText('第1版からの変更（院外・院内と、薬 3行）')
    const birth = height === 660 ? '1975/06/10' : '1975/06/11'
    await allSeen(page, d, birth, v.number, ['やめる', '訂正を確定する'], '開いた直後')

    // 内容の区画をスクロールすると、理由・変更の表・第2版の全体が読める
    await expect(d).toContainText(reason)
    const changes = d.getByRole('table').filter({ hasText: '第1版（元）' })
    const whole = d.getByRole('table').last()
    for (const [label, l, ratio] of [
      ['理由', d.getByText(reason).first(), 0.5], // 7行ほどになるので、低い画面の区画に全部は入らなくてよい
      ['変更の表の先頭（院外・院内）', changes.getByRole('row').filter({ hasText: '院外・院内' }), 0.9],
      ['変更の表の最後の行', changes.getByRole('row').last(), 0.9],
      ['第2版の全体の最初の行', whole.getByRole('row').nth(1), 0.9],
      ['第2版の全体の最後の行', whole.getByRole('row').last(), 0.9],
    ] as const) {
      await l.scrollIntoViewIfNeeded()
      await expect(l, `1366×${height}：${label}がスクロールしても見えない`).toBeInViewport({ ratio })
      await allSeen(page, d, birth, v.number, ['やめる', '訂正を確定する'], `${label}までスクロールした後`)
    }

    const lose = await holdThenLose(page, '**/api/prescriptions/*/finalize')
    await d.getByRole('button', { name: '訂正を確定する' }).click()
    await expect(d.getByRole('button', { name: 'やめる' })).toBeDisabled()
    await allSeen(page, d, birth, v.number, ['やめる'], '送信中')
    await lose()
    await expect(d.getByRole('button', { name: '確定されたか確かめる' })).toBeVisible()
    await allSeen(page, d, birth, v.number, ['確定されたか確かめる'], '結果が分からない間')
    expect((await listOf(page, v)).finalized.map((f) => f.versionNumber)).toEqual([1])
  })
}

test('PC-V8（前の日の1件を破棄する流れだけ）・HZ-141：ブラウザの時計を翌日にして、前の日の受付に残った訂正の下書きを行き先の列の一覧から開くと、その患者・受付のカードに着き、破棄すると一覧から消え、処方は第1版のまま', async ({ page }) => {
  test.setTimeout(240000)
  // 画面の「今日」をサーバーの今日の翌日にする（サーバーの今日の受付が、画面にとって前の日の受付になる）
  await page.clock.install({ time: new Date(Date.now() + 24 * 3600 * 1000) })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const v = await prepareVisit(page, kana, '1975-06-13')
  const other = await prepareVisit(page, kana, '1975-06-14')
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const m = await masters(page)
  const [drug, drug2] = m.drugs as [Drug, Drug]
  const rx = await prescribe(page, v, [rxLine(m, 1, drug, '1')])
  await startCorrection(page, v, rx, { lines: [rxLine(m, 1, drug, '2')], correctionReason: '架空の理由：書きかけ' })
  const rx2 = await prescribe(page, other, [rxLine(m, 1, drug2, '1')])
  await startCorrection(page, other, rx2, { lines: [rxLine(m, 1, drug2, '2')], correctionReason: '架空の理由：書きかけ' })
  const otherBefore = await stateOf(page, other)
  const date = String((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)).serviceDate).replaceAll('-', '/')

  const entry = nav(page).getByRole('button', { name: /処方の訂正の下書き/ })
  await expect(entry).toBeVisible()
  await entry.click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await expect(row).toHaveCount(1)
  await expect(row).toContainText(date)
  await expect(row).toContainText('1975/06/13')
  await row.click()
  await expect(page.getByText(/（本日ではありません）/)).toBeVisible()
  await page.getByRole('button', { name: '診察画面を開く' }).click()
  // サーバーが理由を求めたときだけ、今ある窓で理由を選ぶ（サーバーにとっては今日の受付なので、求めない作りも正しい）
  const heading = page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${v.number}`) })
  const why = page.getByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  await expect(heading.or(why).first()).toBeVisible()
  if (await why.isVisible()) {
    await why.getByRole('radio', { name: /結果の確認と連絡/ }).check()
    await why.getByRole('button', { name: '開く' }).click()
    await expect(heading).toBeVisible()
  }
  await expect(orderTabs(page).getByRole('tab', { name: /^処方/ })).toHaveAttribute('aria-selected', 'true')
  await expect(rxPanel(page)).toContainText('訂正の下書き（第2版')
  await expect(rxPanel(page)).not.toContainText(drug2.name)
  await expect.poll(() => focusText(page)).toContain('訂正の下書き（第2版')

  await rxPanel(page).getByRole('button', { name: '訂正の下書きを破棄する' }).click()
  const discard = page.getByRole('dialog', { name: '訂正の下書きを破棄する' })
  await expect(discard).toContainText('今の処方は第1版のままです。')
  await discard.getByRole('button', { name: '破棄する', exact: true }).click()
  await expect(rxPanel(page).getByText(/訂正の下書きを破棄しました/)).toBeVisible()
  const after = await listOf(page, v)
  expect(after.myDrafts).toHaveLength(0)
  expect(after.finalized.map((f) => [f.versionId, f.versionNumber])).toEqual([[rx.versionId, 1]])
  expect(await stateOf(page, other)).toBe(otherBefore)

  await entry.click()
  await expect(page.getByRole('row').filter({ hasText: other.number })).toHaveCount(1)
  await expect(page.getByRole('row').filter({ hasText: v.number })).toHaveCount(0)
})
