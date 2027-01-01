// #539（次回の目安と次の予約。CASE-01 の場面6・11。REQ-512・REQ-513・REQ-605 の5）の画面の通し試験。設計は docs/specs/next-visit-guide.md 14節。
// 画面の試験（vitest。偽の API）では見つからない、画面とサーバーの組み合わせを、本物のブラウザとサーバーで確かめる：
//   - 医師が目安を保存 → 医事職員が受付一覧から、目安の日を入れ直さずに予約を取る（場面6・11、K-09 の手数）
//   - 予約を取り消した患者が「次回の目安・予約なし」の一覧に戻り、一覧から取り直すと消える（同じ読みの2人で、もう1人は残る。HZ-010・HZ-551・HZ-554）
//   - もとの受付の患者が違う予約は、サーバーが断り、何も作られない（HZ-550）
//   - 目安の面の保存までが、1366×660 で面の区画をスクロールせずに見える（14.9）。保存できなかった知らせも、次に押すボタンと一緒に見える（HZ-580）
//   - 次回の目安の行を足した記録の確定・訂正の確定の窓で、開いた直後から結果が分からないときまで、対象の患者と操作のボタンが見える（V-07）
// 予約はすべて先の日に置く（case01.e2e.ts は本日の予約が0件であることを前提にする）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e next-visit
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { snap } from './support/album.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { caseMeter, formatCounts } from './support/caseMeter.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { K_TARGETS } from './support/kTargets.ts'
import { resizeAndSettle } from './support/layout.ts'

test.use({ viewport: { width: 1366, height: 768 } })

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

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

/** 流している途中で日付をまたぐと、本日の受付一覧から受付が消える。日付の変わる前は、変わるまで待つ（caseClock.ts）。 */
async function startSameDay(page: Page, baseMs: number): Promise<void> {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(baseMs + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')
}

type Visit = { name: string; kana: string; number: string; patientId: string; encounterId: string }

/** 準備（API。医事職員で）：架空の患者と、本日の受付（糖尿病内科、担当 架空 医師）を作る。 */
async function prepareVisit(page: Page, name: string, birthDate: string, kana: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const body = { name, nameKana: kana, birthDate, sex: 'female', postalCode: null, address: null, phone: null }
  let created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (created.status === 409) {
    const candidatePatientIds = (created.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status).toBe(201)
  const patientId = String(created.json.patientId)
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId,
    departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return',
    identityLinkAcknowledged: false,
  })
  return { name, kana, number: String(created.json.patientNumber).padStart(7, '0'), patientId, encounterId: String(encounter.encounterId) }
}

/** 準備（API。医師で）：診察を始め、記録を確定して「診察終了」にする。 */
async function finishExamination(page: Page, v: Visit, started = false): Promise<void> {
  const own = { patientId: v.patientId, encounterId: v.encounterId }
  if (!started) await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
  const detail = await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)
  const record = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(page, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '架空の計画' })
  await apiOk(page, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
}

/** 準備（API。医師で）：目安を週で記録する。目安の日を返す。 */
async function recordGuide(page: Page, v: Visit, weeks: number): Promise<string> {
  const r = await apiOk(page, 'PUT', `/api/encounters/${v.encounterId}/next-visit-guide`, { requestId: crypto.randomUUID(), patientId: v.patientId, expectedVersionNumber: null, basis: 'weeks', intervalCount: weeks })
  return String((r.version as Json).targetDate)
}

/** 画面の日付の形（2027/01/09（土））。 */
function jpDate(iso: string): string {
  return `${iso.replaceAll('-', '/')}（${'日月火水木金土'[new Date(`${iso}T00:00:00Z`).getUTCDay()]}）`
}
function daysLater(iso: string, days: number): string {
  const d = new Date(`${iso}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + days)
  return d.toISOString().slice(0, 10)
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const rowOf = (page: Page, v: Visit) => page.getByRole('row').filter({ hasText: v.number })
const guidePane = (page: Page) => page.getByRole('region', { name: /^次回の目安（本日 / })
const bookingPanel = (page: Page, v: Visit) => page.getByRole('region', { name: new RegExp(`^予約を作る\\s対象：患者ID ${v.number}`) })
type Appointment = { appointmentId: string; serviceDate: string; startTime: string; status: string; kind: string; department: { name: string }; attendingPhysician: { displayName: string } | null }
const appointmentsOf = async (page: Page, v: Visit) => (await apiOk(page, 'GET', `/api/patients/${v.patientId}/appointments`)).items as Appointment[]

async function openUnbooked(page: Page): Promise<void> {
  await nav(page).getByRole('button', { name: '次回の目安・予約なし' }).click()
  await expect(page.getByRole('heading', { name: '次回の目安があり、予約がない患者' })).toBeVisible()
  await expect(page.getByText(/時点の内容/)).toBeVisible()
}

test('CASE-01 の場面6・11・REQ-512・REQ-513・K-09：医師が目安を保存すると、医事職員が受付一覧から、目安の日・診療科・担当医を入れ直さずにその患者の予約を取れる。手数は目標（5 ／ 1）以内（欄を移る Tab は入力の側に数える）', async ({ page }) => {
  await startSameDay(page, 180_000)
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '架空 目安子', '1958-06-10', uniqueKana())
  await logout(page)

  // ---- 場面6：医師A。診察画面の指示の面で目安を保存する ----
  await loginByScreen(page, 'dev-doctor')
  const meter = caseMeter(page)
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, visit).click()
  await rowOf(page, visit).press('Enter')
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
  const foot = page.locator('footer').filter({ hasText: '下書きを保存する' })
  await expect(foot).toContainText('次回の目安：未記録')

  // 高さの低い画面（1366×660）で入れ始める
  await page.setViewportSize({ width: 1366, height: 660 })
  await meter.scene('6 次回の目安を指示する', '医師A')
  await meter.click(page.getByRole('tab', { name: '次回の目安（未記録）' }))
  const pane = guidePane(page)
  for (const r of await pane.getByRole('radio').all()) await expect(r, '決め方に既定が入っている').not.toBeChecked()
  await meter.click(pane.getByRole('radio', { name: '何週間後' }))
  await meter.click(pane.getByLabel('週の数*'))
  await meter.type(pane.getByLabel('週の数*'), '4')
  await meter.key('Tab')
  await meter.type(pane.getByLabel('メモ'), '架空のメモ：次回 HbA1c')
  await expect(foot).toContainText('次回の目安：入力中（保存していない）')

  // 14.9：1366×660 でも、決め方を選んだ後、決め方・数・メモ・保存が、面の区画を手で送らずに一緒に見える
  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    for (const [what, part] of [
      ['決め方', pane.getByRole('radio', { name: '何週間後' })],
      ['数', pane.getByLabel('週の数*')],
      ['メモ', pane.getByLabel('メモ')],
      ['保存', pane.getByRole('button', { name: '目安を保存する' })],
    ] as const) {
      await expect(part, `1366×${height} で、${what}が面の区画の中に全部見えない`).toBeInViewport({ ratio: 0.99 })
    }
  }

  await snap(page, 'guide-editing')
  await meter.click(pane.getByRole('button', { name: '目安を保存する' }))
  await meter.ready(pane.getByText(/次回の目安を保存しました（\d\d:\d\d）。/))
  const read = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/next-visit-guide?patientId=${visit.patientId}`)
  const target = daysLater(String(read.baseDate), 28)
  expect(read.guide).toMatchObject({ kind: 'set', basis: 'weeks', intervalCount: 4, targetDate: target, memo: '架空のメモ：次回 HbA1c' })
  await expect(pane.getByRole('row', { name: /^次回の目安/ })).toContainText(`4週後 → ${jpDate(target)}`)
  await expect(pane.getByRole('row', { name: /^次の予約/ })).toContainText('なし')
  await expect(foot).toContainText(`次回の目安：保存済み（4週後 ${target.replaceAll('-', '/')}）`)
  await snap(page, 'guide-saved')
  await finishExamination(page, visit, true)
  await logout(page)

  // ---- 場面11：医事職員A。受付一覧から次の予約を取る（K-09） ----
  await loginByScreen(page, 'dev-clerk')
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = rowOf(page, visit)
  const shortTarget = target.slice(5).replace('-', '/')
  await expect(row).toContainText(`次回の目安：${shortTarget}・予約なし`)
  await meter.scene('11 次の予約を取る', '医事職員A')
  await meter.click(row)
  await expect(band(page)).toContainText(`次回の目安：4週後 → ${jpDate(target)}`)
  await expect(band(page)).toContainText('次の予約：なし')
  await snap(page, 'reception-guide')
  await meter.click(band(page).getByRole('button', { name: '次の予約を取る' }))
  const panel = bookingPanel(page, visit)
  await meter.ready(panel.getByRole('button', { name: `${jpDate(target)}を入れる` }))
  const source = panel.getByRole('group', { name: '次回の目安から' })
  await expect(source).toContainText(`目安の患者：患者ID ${visit.number} ${visit.name}`)
  await expect(source).toContainText('架空のメモ：次回 HbA1c')
  // 目安の日・種類は初めから入れない。診療科・担当医は、もとの受付から入っている
  await expect(panel.getByLabel('予約の日*')).toHaveValue('')
  for (const k of ['診察', '検査のみ', '栄養指導']) await expect(panel.getByRole('radio', { name: k, exact: true })).not.toBeChecked()
  await expect(panel.getByRole('radio', { name: '糖尿病内科' })).toBeChecked()
  await expect(panel.getByLabel('担当医').locator('option:checked')).toHaveText('架空 医師')
  await snap(page, 'booking-from-guide')
  await meter.click(panel.getByRole('radio', { name: '診察', exact: true }))
  await meter.click(panel.getByRole('button', { name: `${jpDate(target)}を入れる` }))
  await meter.type(panel.getByLabel('開始*'), '10:00')
  await meter.key('Tab')
  await meter.type(panel.getByLabel(/^長さ/), '15')
  const posted = page.waitForRequest((r) => r.method() === 'POST' && new URL(r.url()).pathname === '/api/appointments')
  await meter.key('Enter')
  expect((await posted).postDataJSON()).toMatchObject({ patientId: visit.patientId, sourceEncounterId: visit.encounterId, serviceDate: target })
  const done = page.getByText(/^予約しました：/)
  await meter.ready(done)
  await expect(done).toContainText(jpDate(target))
  await expect(page.getByRole('row', { name: /^次回の目安（\d\d:\d\d 時点）/ })).toContainText(`4週後 → ${jpDate(target)}`)
  await expect(page.getByRole('row', { name: /^この予約/ })).toContainText(`${jpDate(target)}10:00`)
  await snap(page, 'booked')
  const scenes = await meter.finish()
  console.log(formatCounts('CASE-01（場面6・11）', scenes))

  const booked = await appointmentsOf(page, visit)
  expect(booked).toHaveLength(1)
  expect(booked[0]).toMatchObject({ serviceDate: target, startTime: '10:00', status: 'booked', kind: 'consultation', department: { name: '糖尿病内科' }, attendingPhysician: { displayName: '架空 医師' } })
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await expect(row).toContainText(`次回の目安：${shortTarget}・予約 ${shortTarget}`)

  const k09 = K_TARGETS.find((k) => k.id === 'K-09')!
  const booking = scenes.find((s) => s.id.startsWith('11 '))!
  expect(booking.operations - booking.entries - 1, 'K-09 の手数（入力と、開始から長さへ移る Tab を除く）').toBeLessThanOrEqual(k09.operations)
  expect(booking.screenChanges, 'K-09 の画面の移り変わり').toBeLessThanOrEqual(k09.screenChanges)
  expect(booking.duplicateInZero).toEqual([])
})

test('14.9・HZ-553：見出しの行が折れ、前の目安（2行）もある 1366×660 の診察画面で、決め方を選ぶと、決め方・数・メモ・［目安を保存する］が、面の区画を手で送らずに一緒に見える。決め方を選ぶ前は、前の目安とその効き方の文が、保存した後は、知らせと目安・次の予約の2行が見える', async ({ page }) => {
  await startSameDay(page, 120_000)
  await page.setViewportSize({ width: 1366, height: 660 })
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '架空 前子', '1957-05-05', uniqueKana())
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/start-examination`, { patientId: visit.patientId })
  // 前の日の受付は API で作れないので、読みの応答の priorGuide だけを差し替える
  await page.route('**/next-visit-guide?*', async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as Json
    const baseDate = daysLater(String(body.baseDate), -28)
    const priorGuide = { kind: 'set', encounterId: crypto.randomUUID(), baseDate, acceptedAt: `${baseDate}T00:10:00Z`, departmentName: '糖尿病内科', recordedBy: { staffId: crypto.randomUUID(), displayName: '架空 医師B' }, basis: 'weeks', intervalCount: 5, targetDate: daysLater(baseDate, 35), hasMemo: false }
    await route.fulfill({ response, json: { ...body, priorGuide } })
  })
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, visit).click()
  await rowOf(page, visit).press('Enter')
  await page.getByRole('tab', { name: '次回の目安（未記録）' }).click()
  const pane = guidePane(page)
  await expect(pane.getByText(/^前の目安：前回（/)).toBeInViewport({ ratio: 0.99 })
  await expect(pane.getByText('この受付で保存しなければ、前の目安で予約の有無を見ます。')).toBeInViewport({ ratio: 0.99 })
  await pane.getByRole('radio', { name: '何週間後' }).click()
  await pane.getByLabel('週の数*').fill('4')
  for (const [what, part] of [
    ['決め方', pane.getByRole('radio', { name: '何週間後' })],
    ['数', pane.getByLabel('週の数*')],
    ['メモ', pane.getByLabel('メモ')],
    ['保存', pane.getByRole('button', { name: '目安を保存する' })],
  ] as const) {
    await expect(part, `${what}が面の区画の中に全部見えない`).toBeInViewport({ ratio: 0.99 })
  }
  // 保存した後は、知らせと、目安・次の予約の2行が一緒に見える（14.2。予約とのずれに気づけるように並べて見せる）
  await pane.getByRole('button', { name: '目安を保存する' }).click()
  for (const [what, part] of [
    ['保存の知らせ', pane.getByText(/次回の目安を保存しました（\d\d:\d\d）。/)],
    ['次回の目安の行', pane.getByRole('row', { name: /^次回の目安/ })],
    ['次の予約の行', pane.getByRole('row', { name: /^次の予約/ })],
  ] as const) {
    await expect(part, `保存の後、${what}が面の区画の中に全部見えない`).toBeInViewport({ ratio: 0.99 })
  }
})

/** 要素の全体が、見えている区画（面のスクロールの区画を含む）の中にあり、フォーカスが body に落ちていない。 */
async function expectSeen(page: Page, when: string, parts: readonly (readonly [string, Locator])[]): Promise<void> {
  for (const [what, part] of parts) await expect(part, `${when}、${what}が全部見えない`).toBeInViewport({ ratio: 0.99 })
  expect(await page.evaluate(() => document.activeElement === null || document.activeElement === document.body), `${when}、フォーカスが body に落ちている`).toBe(false)
}

for (const height of [768, 660]) {
  test(`UI-6-2・UI-7-6・HZ-580：1366×${height} で、目安の保存の結果が分からないとき・ほかの職員が先に変えていたとき・値が範囲の外のときに、知らせの全体と次に押すボタンが、面の区画を手で送らずに一緒に見え、フォーカスが失われない。取り除いた後は、効き方の文と［目安を記録する］が見える`, async ({ page }) => {
    await startSameDay(page, 150_000)
    await page.setViewportSize({ width: 1366, height })
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, '架空 失子', '1956-06-06', uniqueKana())
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/start-examination`, { patientId: visit.patientId })
    // 前の目安がある日（2行。前の日の受付は API で作れない）。先に変えた職員は、いちばん長くなる別の職員・メモありの形にする
    let other = true
    await page.route('**/next-visit-guide?*', async (route) => {
      const response = await route.fetch()
      const body = (await response.json()) as Json
      const baseDate = daysLater(String(body.baseDate), -28)
      const doctorB = { staffId: crypto.randomUUID(), displayName: '架空 医師B' }
      const priorGuide = { kind: 'set', encounterId: crypto.randomUUID(), baseDate, acceptedAt: `${baseDate}T00:10:00Z`, departmentName: '糖尿病内科', recordedBy: doctorB, basis: 'weeks', intervalCount: 5, targetDate: daysLater(baseDate, 35), hasMemo: false }
      const guide = body.guide as Json | null
      await route.fulfill({ response, json: { ...body, priorGuide, ...(guide !== null && other ? { guide: { ...guide, recordedBy: doctorB }, guideRecordedByMe: false } : {}) } })
    })
    await nav(page).getByRole('button', { name: '受付一覧' }).click()
    await rowOf(page, visit).click()
    await rowOf(page, visit).press('Enter')
    await page.getByRole('tab', { name: '次回の目安（未記録）' }).click()
    const pane = guidePane(page)
    const save = pane.getByRole('button', { name: '目安を保存する' })

    // 値が範囲の外：最初の誤りの欄に移り、誤りの文と保存のボタンが見える（UI-6-5）
    await pane.getByRole('radio', { name: '何週間後' }).click()
    await pane.getByLabel('週の数*').fill('105')
    await save.click()
    await expect(pane.getByLabel('週の数*')).toBeFocused()
    await expectSeen(page, '範囲の外の値で保存した後', [['誤りの文', pane.getByText('1〜104 の数字を入れてください')], ['数', pane.getByLabel('週の数*')], ['保存', save]])

    // 応答が届かない：保存できたかどうか分からない
    await pane.getByLabel('週の数*').fill('8')
    await page.route('**/next-visit-guide', (route) => route.abort())
    await save.click()
    const unknown = pane.getByRole('status').filter({ hasText: '保存できたかどうか確かめられませんでした。' })
    await expectSeen(page, '結果が分からないとき', [['知らせ', unknown], ['［保存されたか確かめる］', pane.getByRole('button', { name: '保存されたか確かめる' })]])
    await snap(page, `guide-unknown-${height}`)

    // 確かめ直す前に先に記録されていた：409
    await page.unroute('**/next-visit-guide')
    await apiOk(page, 'PUT', `/api/encounters/${visit.encounterId}/next-visit-guide`, { requestId: crypto.randomUUID(), patientId: visit.patientId, expectedVersionNumber: null, basis: 'weeks', intervalCount: 12, memo: '先のメモ' })
    await pane.getByRole('button', { name: '保存されたか確かめる' }).click()
    const changed = pane.getByRole('alert')
    await expect(changed).toContainText(/ほかの職員がこの目安を変えました。今の目安：12週後 → .*（\d\d:\d\d 架空 医師B、メモあり）。/)
    await expectSeen(page, '先に変わっていたとき', [['知らせ', changed], ['決め方', pane.getByRole('radio', { name: '何週間後' })], ['数', pane.getByLabel('週の数*')], ['保存', save]])
    await expect(pane.getByLabel('週の数*')).toHaveValue('8')
    await snap(page, `guide-changed-${height}`)

    // 同じ利用者が先に変えたとき（別のタブなど）は、本物のサーバーの答えのまま「あなた」と出す
    other = false
    await apiOk(page, 'PUT', `/api/encounters/${visit.encounterId}/next-visit-guide`, { requestId: crypto.randomUUID(), patientId: visit.patientId, expectedVersionNumber: 1, basis: 'weeks', intervalCount: 10 })
    await save.click()
    await expect(changed).toContainText(/この目安は、あなたが先に変えています（\d\d:\d\d）。今の目安：10週後/)
    await save.click()
    await expect(pane.getByText(/次回の目安を保存しました（\d\d:\d\d）。/)).toBeVisible()

    // 「出さない」にした後
    await pane.getByRole('button', { name: '目安を取り除く' }).click()
    const dialog = page.getByRole('dialog', { name: '次回の目安を取り除く' })
    await dialog.getByRole('radio', { name: 'この受診では次回の目安を出さない' }).check()
    await dialog.getByRole('button', { name: '次回の目安を出さない' }).click()
    await expectSeen(page, '「出さない」にした後', [['効き方の文', pane.getByText(/^この受診では次回の目安を出さないことにしました。/)], ['［目安を記録する］', pane.getByRole('button', { name: '目安を記録する' })]])
  })
}

/**
 * 確定の窓（V-07）を、確定の途中まで進めながら 768 と 660 の高さで見る：開いた直後 → 中身をキーボードで最後まで送った後 →「確定しています…」の間 → 結果が分からないとき。
 * 確定の要求はサーバーに届けずに止め、応答が届かない形にする。どの時点でも、対象の患者・渡した行・2つのボタンが全部見え、窓の全体はスクロールしない。
 */
async function checkFinalizeWindow(page: Page, dialog: Locator, v: Visit, birth: string, action: string, rows: readonly (readonly [string, Locator])[], shot: string): Promise<void> {
  let release: () => void = () => undefined
  const held = new Promise<void>((r) => (release = r))
  await page.route('**/api/records/*/finalize', async (route) => {
    await held
    await route.abort('connectionreset')
  })
  const content = dialog.getByRole('region', { name: '確定する記録の内容' })
  // 患者の枠（共通部品。#821）。氏名・患者ID・生年月日と年齢がそろっている枠だけを数える。氏名の空白は、サーバーが全角にそろえる
  const patient = dialog
    .locator('[data-part="dialog-patient"]')
    .filter({ hasText: new RegExp(v.name.replace(' ', '\\s')) })
    .filter({ hasText: new RegExp(`患者ID\\s*${v.number}`) })
    .filter({ hasText: new RegExp(`${birth}（満\\d+歳）`) })
  const pinned = async (when: string, button: string, more: readonly (readonly [string, Locator])[] = []) => {
    for (const height of [768, 660]) {
      await resizeAndSettle(page, { width: 1366, height })
      const size = await content.evaluate((d) => ({ inner: d.scrollHeight, seen: d.clientHeight }))
      const over = await dialog.evaluate((d) => d.scrollHeight - d.clientHeight)
      console.log(`計測 V-07 1366×${height} ${shot} ${when}：中身の区画の見える高さ ${size.seen}px（中身 ${size.inner}px）、窓のはみ出し ${over}px`)
      await expectSeen(page, `1366×${height}、${when}`, [
        ['対象の患者（患者ID・氏名・生年月日と年齢）', patient],
        ...rows,
        ...more,
        ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
        [`［${button}］`, dialog.getByRole('button', { name: button, exact: true })],
      ])
      expect(over, `1366×${height}、${when}、窓の全体がスクロールする`).toBeLessThanOrEqual(1)
      expect(size.inner, '中身の区画がスクロールしない').toBeGreaterThan(size.seen)
    }
  }
  await expect(dialog).toBeVisible()
  await pinned('開いた直後', action)
  await snap(page, shot)

  // UI-7-1：中身の区画には Tab で入れ、キーボードだけで最後まで読める。次の Tab で操作に進む
  await page.keyboard.press('Tab')
  await expect(content).toBeFocused()
  await page.keyboard.press('End')
  await expect.poll(() => content.evaluate((d) => d.scrollHeight - d.clientHeight - d.scrollTop), { message: '中身の最後までキーボードで送れない' }).toBeLessThanOrEqual(1)
  await pinned('中身を最後まで送った後', action)
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('button', { name: 'やめる' })).toBeFocused()

  await dialog.getByRole('button', { name: action, exact: true }).click()
  await expect(dialog.getByRole('button', { name: action, exact: true })).toBeDisabled()
  await pinned('「確定しています…」の間', action, [['「確定しています…」', dialog.getByText('確定しています…')]])
  release()
  const unknown = dialog.getByText(/確定できたかどうか確かめられませんでした。/)
  await expect(unknown).toBeVisible()
  await pinned('結果が分からないとき', '確定されたか確かめる', [['知らせ', unknown]])
  await snap(page, `${shot}-unknown`)
}

/** 4欄に長い文を入れる。 */
async function fillLongSoap(page: Page): Promise<void> {
  const long = Array.from({ length: 30 }, (_, i) => `試験の文 ${i + 1}`).join('\n')
  for (const label of ['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）']) await page.getByLabel(label).fill(long)
}

for (const state of ['未記録', '入力中', '保存済み'] as const) {
  test(`V-07・UI-7-1：4欄に長い下書きがあり、次回の目安が${state}の記録の確定の窓で、1366×768 でも 1366×660 でも、開いた直後・中身をキーボードで最後まで送った後・確定中・結果が分からないときに、対象の患者（患者ID・氏名・生年月日と年齢）・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見え、中身の区画だけがスクロールする`, async ({ page }) => {
    await startSameDay(page, 120_000)
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, '架空 長子', '1955-05-15', uniqueKana())
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/start-examination`, { patientId: visit.patientId })
    await nav(page).getByRole('button', { name: '受付一覧' }).click()
    await rowOf(page, visit).click()
    await rowOf(page, visit).press('Enter')
    await fillLongSoap(page)
    if (state !== '未記録') {
      await page.getByRole('tab', { name: '次回の目安（未記録）' }).click()
      const pane = guidePane(page)
      await pane.getByRole('radio', { name: '何週間後' }).click()
      await pane.getByLabel('週の数*').fill('4')
      if (state === '保存済み') {
        await pane.getByRole('button', { name: '目安を保存する' }).click()
        await expect(pane.getByText(/次回の目安を保存しました/)).toBeVisible()
      }
    }
    await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
    const dialog = page.getByRole('dialog', { name: '記録を確定する' })
    const guide = { 未記録: /^次回の目安：未記録/, 入力中: /次回の目安を入力していますが、保存していません。/, 保存済み: /^次回の目安：保存済み（4週後/ }[state]
    await checkFinalizeWindow(page, dialog, visit, '1955/05/15', '確定する', [['次回の目安の行', dialog.getByText(guide)]], { 未記録: 'finalize-none', 入力中: 'finalize-editing', 保存済み: 'finalize-saved' }[state])
  })
}

// 長い氏名・カナでは、窓の患者の行が2行に折れる（窓がさらに長くなる）
for (const [what, reason, name, kana] of [
  ['1行', '架空の理由：数値の誤記を直した', '架空 直子', ''],
  ['上限の500文字で、患者の行が2行に折れる長い氏名', '架空の理由。'.repeat(83) + '以上', '架空 アレクサンドラマリアイザベラフェルナンデス', 'アレクサンドラマリアイザベラフェルナンデス'],
] as const) {
  test(`V-07・UI-7-1：4欄に長い下書きがあり、訂正の理由が${what}で、次回の目安が入力中の訂正の確定の窓でも、1366×768 と 1366×660 で、同じ4つの時点に、対象の患者・次回の目安の行・［やめる］と実行のボタン（結果が分からないときは知らせと［確定されたか確かめる］）が見える。訂正の理由は中身の区画で全文を読める`, async ({ page }) => {
    await startSameDay(page, 120_000)
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, name, '1954-04-14', `${uniqueKana()}${kana}`)
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    await finishExamination(page, visit)
    await nav(page).getByRole('button', { name: '受付一覧' }).click()
    await rowOf(page, visit).click()
    await rowOf(page, visit).press('Enter')
    await page.getByRole('button', { name: '訂正する', exact: true }).click()
    await page.getByLabel(/^訂正の理由/).fill(reason)
    await fillLongSoap(page)
    await page.getByRole('tab', { name: '次回の目安（未記録）' }).click()
    const pane = guidePane(page)
    await pane.getByRole('radio', { name: '何週間後' }).click()
    await pane.getByLabel('週の数*').fill('4')
    await page.getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()
    const dialog = page.getByRole('dialog', { name: '訂正を確定する' })
    await expect(dialog.getByRole('region', { name: '確定する記録の内容' }).getByText(`訂正の理由：${reason}`)).toBeVisible()
    await checkFinalizeWindow(page, dialog, visit, '1954/04/14', '訂正を確定する', [['次回の目安の行', dialog.getByText(/次回の目安を入力していますが、保存していません。/)]], what === '1行' ? 'correction-short' : 'correction-long')
  })
}

test('REQ-605 の5・HZ-010・HZ-551・HZ-554：予約を取り消すと、その患者が「次回の目安・予約なし」の一覧に「予約を取り消した」で載り、一覧から取り直すと消える。同じ読みの別の患者は「予約を取らなかった」のまま残る', async ({ page }) => {
  await startSameDay(page, 240_000)
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const a = await prepareVisit(page, '架空 取子', '1961-03-03', kana)
  const b = await prepareVisit(page, '架空 鳥子', '1972-07-07', kana)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const target = await recordGuide(page, a, 4)
  await recordGuide(page, b, 5)
  for (const v of [a, b]) await finishExamination(page, v)
  await logout(page)

  // 準備：a だけ、目安の日に予約がある
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string }[] }
  await apiOk(page, 'POST', '/api/appointments', {
    requestId: crypto.randomUUID(), patientId: a.patientId, serviceDate: target, startTime: '10:30', durationMinutes: 15, departmentId: options.departments[0]!.id, attendingPhysician: null,
    kind: 'consultation', memo: null, sameDayAcknowledged: false, identityLinkAcknowledged: false, sourceEncounterId: a.encounterId,
  })
  await openUnbooked(page)
  await expect(rowOf(page, b)).toContainText('予約を取らなかった')
  await expect(rowOf(page, a)).toHaveCount(0)

  // 予約を取り消す（患者の画面の「予約」の節から）
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, a).click()
  await band(page).getByRole('button', { name: '患者を開く' }).click()
  await page.getByRole('row', { name: new RegExp(`^${jpDate(target)} 10:30`) }).click()
  await page.getByRole('group', { name: '選んだ予約の操作' }).getByRole('button', { name: '予約を取り消す' }).click()
  const cancel = page.getByRole('dialog', { name: '予約を取り消す' })
  await expect(cancel).toContainText(a.number)
  await cancel.getByRole('radio', { name: '患者の都合' }).check()
  await cancel.getByRole('button', { name: '取り消す', exact: true }).click()
  await expect(page.getByText(/予約を取り消しました（患者の都合）：/)).toBeVisible()

  // 一覧に、取り消した予約の日と理由の種類つきで載る。もう1人は区分が違うまま
  await openUnbooked(page)
  const row = rowOf(page, a)
  await expect(row).toContainText('予約を取り消した')
  await expect(row).toContainText(`予約 ${target.slice(5).replace('-', '/')}`)
  await expect(row).toContainText('患者の都合')
  await expect(rowOf(page, b)).toContainText('予約を取らなかった')
  await expect(rowOf(page, b)).not.toContainText('取消')
  await row.click()
  await expect(band(page)).toContainText(`${a.name}（${a.kana}）`)
  await expect(band(page)).toContainText('区分：予約を取り消した')
  await snap(page, 'unbooked-list')

  // 一覧から取り直す：開くのも送るのも、押した行の患者と受付
  await band(page).getByRole('button', { name: '次の予約を取る' }).click()
  const panel = bookingPanel(page, a)
  await panel.getByRole('button', { name: `${jpDate(target)}を入れる` }).click()
  await panel.getByLabel('開始*').fill('11:00')
  await panel.getByLabel(/^長さ/).fill('15')
  await panel.getByRole('radio', { name: '診察', exact: true }).check()
  // 同じ読みの患者がいるので、聞いた生年月日が合うまで送れない
  await expect(panel.getByRole('button', { name: '予約する', exact: true })).toBeDisabled()
  await panel.getByLabel('聞いた生年月日').fill('19610303')
  const posted = page.waitForRequest((r) => r.method() === 'POST' && new URL(r.url()).pathname === '/api/appointments')
  await panel.getByRole('button', { name: '予約する', exact: true }).click()
  expect((await posted).postDataJSON()).toMatchObject({ patientId: a.patientId, sourceEncounterId: a.encounterId, serviceDate: target })
  await expect(page.getByText(/^予約しました：/)).toBeVisible()
  expect((await appointmentsOf(page, a)).map((x) => x.status).sort()).toEqual(['booked', 'cancelled'])
  expect(await appointmentsOf(page, b)).toHaveLength(0)
  await openUnbooked(page)
  await expect(rowOf(page, b)).toContainText('予約を取らなかった')
  await expect(rowOf(page, a)).toHaveCount(0)
})

for (const { height, label, name } of [
  { height: 768, label: '短い氏名', name: '架空 留子' },
  { height: 660, label: '短い氏名', name: '架空 留子' },
  { height: 768, label: '22字の氏名', name: '架空長氏名予約確認用 花子花子花子花子花子花' },
  { height: 660, label: '22字の氏名', name: '架空長氏名予約確認用 花子花子花子花子花子花' },
]) {
  test(`#1600・K-09：1366×${height}・${label} で、受付一覧の［次の予約を取る］から開いた直後に、［予約する］と［やめる］が、面を送らずに全部見える（聞いた生年月日・同一人物の疑いの印・長いメモのある患者）。欄へ移った先と欄の下の文は、下に留めた操作の行に隠れない（生年月日が合わないとき、同じ日の予約の知らせが出ているときの Tab・Shift+Tab を含む）`, async ({ page }) => {
    await startSameDay(page, 180_000)
    await page.setViewportSize({ width: 1366, height })
    await loginByScreen(page, 'dev-clerk')
    // 同じ読みの2人に同一人物の疑いの印を付ける（段に足される欄と知らせが最も多くなる）
    const kana = uniqueKana()
    const a = await prepareVisit(page, name, '1951-01-11', kana)
    const b = await prepareVisit(page, '架空 留美', '1962-02-22', kana)
    await apiOk(page, 'POST', `/api/patients/${a.patientId}/identity-links`, { otherPatientId: b.patientId, reason: '架空の理由' })
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    const own = { patientId: a.patientId, encounterId: a.encounterId }
    await apiOk(page, 'POST', `/api/encounters/${a.encounterId}/start-examination`, { patientId: a.patientId })
    await apiOk(page, 'PUT', `/api/encounters/${own.encounterId}/next-visit-guide`, { requestId: crypto.randomUUID(), patientId: own.patientId, expectedVersionNumber: null, basis: 'weeks', intervalCount: 4, memo: '架空のメモ：次回の受診の前に採血と尿の検査を済ませてから診察。結果は当日に説明する。栄養指導も同じ日に。' })
    await finishExamination(page, a, true)
    await logout(page)

    // 同じ日の予約（［それでも予約する］の知らせを出すため）
    await loginByScreen(page, 'dev-clerk')
    const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string }[] }
    const booked = daysLater(new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tokyo' }).format(new Date()), 40)
    await apiOk(page, 'POST', '/api/appointments', {
      requestId: crypto.randomUUID(), patientId: a.patientId, serviceDate: booked, startTime: '10:30', durationMinutes: 15, departmentId: options.departments[0]!.id, attendingPhysician: null,
      kind: 'consultation', memo: null, sameDayAcknowledged: false, identityLinkAcknowledged: true,
    })
    await nav(page).getByRole('button', { name: '受付一覧' }).click()
    await rowOf(page, a).click()
    await band(page).getByRole('button', { name: '次の予約を取る' }).click()
    const panel = bookingPanel(page, a)
    // 目安の枠まで出そろった後の位置を測る
    await expect(panel.getByRole('button', { name: /を入れる$/ })).toBeVisible()
    await expect(panel.getByRole('group', { name: '次回の目安から' })).toContainText('次回の検査あり')
    await expect(panel.getByLabel('聞いた生年月日')).toBeFocused()
    const run = panel.getByRole('button', { name: '予約する', exact: true })
    // フォーカスのある欄とその下の文（誤り・補足）が、下に留めた操作の行の下に隠れていないか
    const covered = () =>
      page.evaluate(() => {
        const at = document.activeElement
        if (at === null || at === document.body || at.closest('[data-send-area]') !== null) return null
        const row = document.querySelector('[data-send-area]')
        if (row === null) return '操作の行がない'
        const top = row.getBoundingClientRect().top
        const texts = (at.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id))
        const low = [at, ...texts].find((e) => e !== null && e.getBoundingClientRect().bottom > top + 1)
        return low ? `${at.tagName} ${at.getAttribute('name') ?? ''}「${low.textContent}」 ${Math.round(low.getBoundingClientRect().bottom)} > ${Math.round(top)}` : null
      })
    await expect(run, '開いた直後に［予約する］が全部見えない').toBeInViewport({ ratio: 1 })
    await expect(panel.getByRole('button', { name: 'やめる' })).toBeInViewport({ ratio: 1 })
    // 開いた直後にフォーカスのある欄は、下に留めた行に隠れない
    await expect(panel.getByRole('group', { name: '次回の目安から' })).toContainText('の受付（')
    await expect.poll(covered, '開いた直後のフォーカスの欄が操作の行に隠れている').toBeNull()
    // 撮影集には短い氏名だけを撮る（撮ると画面の大きさを変えるので、開いた直後の確かめより後）
    if (label === '短い氏名') await snap(page, `booking-open-${height}`)

    // 合わない生年月日を打った直後（別の患者かもしれない、の文の全体が読める）
    const heard = panel.getByLabel('聞いた生年月日')
    await heard.fill('19620222')
    await expect(panel.getByText('別の患者かもしれません')).toBeVisible()
    await expect.poll(covered, '合わないときの注意の文が操作の行に隠れている').toBeNull()

    await heard.fill('19510111')
    const walk = async (when: string) => {
      for (const key of ['Tab', 'Shift+Tab']) {
        for (let i = 0; i < 10; i++) {
          await page.keyboard.press(key)
          expect(await covered(), `${when}：${key} の ${i + 1} 回目でフォーカスが操作の行に隠れた`).toBeNull()
        }
      }
    }
    await walk('知らせのないとき')

    // 同じ日の予約の知らせで行が伸びた状態
    await panel.getByLabel('予約の日*').fill(jpDate(booked).slice(0, 10))
    await panel.getByLabel('開始*').fill('11:00')
    await panel.getByLabel('長さ*（分）').fill('15')
    await panel.getByRole('radio', { name: '診察', exact: true }).check()
    await panel.getByRole('checkbox', { name: /で予約する$/ }).check()
    await run.click()
    await expect(panel.getByRole('button', { name: 'それでも予約する' })).toBeInViewport({ ratio: 1 })
    await expect(panel.getByText('すでに予約があります')).toBeInViewport({ ratio: 1 })
    // 知らせから Shift+Tab で戻る（最後の欄から順に）
    for (let i = 0; i < 12; i++) {
      await page.keyboard.press('Shift+Tab')
      expect(await covered(), `同じ日の予約の知らせ：Shift+Tab の ${i + 1} 回目でフォーカスが操作の行に隠れた`).toBeNull()
    }
    await walk('同じ日の予約の知らせ')
  })
}

test('HZ-550：目安の受付の患者と予約の患者が違うと、サーバーが断ってどちらの患者にも予約を作らず、画面は予約していないことを出して入力も送信も止める', async ({ page }) => {
  await startSameDay(page, 180_000)
  await loginByScreen(page, 'dev-clerk')
  const a = await prepareVisit(page, '架空 甲子', '1959-09-09', uniqueKana())
  const other = await prepareVisit(page, '架空 乙子', '1969-01-19', uniqueKana())
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const target = await recordGuide(page, a, 4)
  await recordGuide(page, other, 4)
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  // 画面が誤ってもう1人の受付を送った形を作る（要求の本文だけを、途中で書き換える）
  await page.route('**/api/appointments', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    return route.continue({ postData: JSON.stringify({ ...(route.request().postDataJSON() as Json), sourceEncounterId: other.encounterId }) })
  })
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, a).click()
  await band(page).getByRole('button', { name: '次の予約を取る' }).click()
  const panel = bookingPanel(page, a)
  await panel.getByRole('button', { name: `${jpDate(target)}を入れる` }).click()
  await panel.getByLabel('開始*').fill('09:00')
  await panel.getByLabel(/^長さ/).fill('15')
  await panel.getByRole('radio', { name: '診察', exact: true }).check()
  await panel.getByRole('button', { name: '予約する', exact: true }).click()
  await expect(panel.getByText(/予約していません。次回の目安の受付の患者と、予約の患者が違います。/)).toBeVisible()
  await expect(panel.getByRole('button', { name: '予約する', exact: true })).toBeDisabled()
  await expect(panel.getByLabel('予約の日*')).toBeDisabled()
  for (const v of [a, other]) expect(await appointmentsOf(page, v)).toHaveLength(0)
})
