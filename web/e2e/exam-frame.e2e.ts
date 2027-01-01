// #666（T6a 枠と診察画面の骨組みを器に載せ替える。#659 の段1。リスクA：患者と記録の同一性）の受入テスト。
// 【実装前の受入テスト】テスト担当が実装より先に、実装者とは独立に書いた（docs/process/workflow.md の「リスクAの実装前の確かめ」）。
// 実装がないので、今は失敗する。
//
// 根拠：docs/specs/experience-design.md の 3.1（枠の区画）・3.3（左の行き先の2組）・5.2（診察画面の器と「安全に関わる形」）・
//       7節（1366×660／768 でスクロールせずに見えるべきもの V-01〜V-04・V-07）・8節・9.2（段1の範囲）・13節の Q3、
//       docs/specs/ui-guidelines.md の UI-2-1・UI-3-6〜3-8、#666 の受入条件と申し送り（PR #670・#724・#732 のレビューの推奨）。
//
// 【推測した名前】#666 の画面の設計がまだないので、区画の名前は見本 design/mocks/exam.html の aria-label に合わせた。
//   参照の面：region「参照」、その中の tablist「参照の面」（タブ「本日と前回」「前回まで」「病名・既往歴」…）
//   記録の面：region「記録（SOAP）」
//   指示の面：region「今回の指示」、その中の tablist「指示の面」（タブ「処方…」「検査の指示…」「病名…」）
//   左の列の患者の組：navigation「業務の行き先」の中の見出し（「開いている患者」と氏名・患者ID（7桁）を含む）
//   画面の名前が設計で変わったときは、実装の PR で名前だけを合わせ込んでよい（確かめる中身は変えない）。
//
// 架空の患者だけを使う（氏名は「試験 …」、カナは毎回ちがう値）。乱数の順は種を固定する（design-and-verification.md 3.5）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { resizeAndSettle } from './support/layout.ts'

const sizes = {
  small: { width: 1366, height: 660 }, // P-13（ブラウザの枠を除いた 1366×768 の目安）
  standard: { width: 1366, height: 768 },
  wide: { width: 1920, height: 1080 },
} as const

const soapLabels = ['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）'] as const

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

/** 種を固定した乱数（mulberry32）。同じ種なら同じ順を作る。 */
function seeded(seed: number): () => number {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6d2b79f5) >>> 0
    let t = a
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

function shuffle<T>(items: readonly T[], random: () => number): T[] {
  const a = [...items]
  for (let i = a.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1))
    ;[a[i], a[j]] = [a[j]!, a[i]!]
  }
  return a
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json; text: string }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  let json: Json = {}
  try {
    json = (text === '' ? {} : JSON.parse(text)) as Json
  } catch {
    json = {}
  }
  return { status: response.status(), json, text }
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
const band1 = (page: Page) => page.getByRole('banner')
const band2 = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const refPane = (page: Page) => page.getByRole('region', { name: '参照' })
const recordPane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const ordersPane = (page: Page) => page.getByRole('region', { name: '今回の指示' })
const refTabs = (page: Page) => page.getByRole('tablist', { name: '参照の面' })
const orderTabs = (page: Page) => page.getByRole('tablist', { name: '指示の面' })
const examHeading = (page: Page, number: string) => page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${number}`) })

type Visit = { kana: string; name: string; number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API。医事職員で）：架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。 */
async function prepareVisit(page: Page, name: string, birthDate: string, kana = uniqueKana()): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'female', postalCode: null, address: null, phone: null })
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'female', postalCode: null, address: null, phone: null,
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
  return { kana, name, number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

/** 準備（API。医師で）：薬のアレルギー「あり」を1件入れる。cause は患者ごとに見分けられる文にする。 */
async function recordDrugAllergy(page: Page, patientId: string, cause: string): Promise<void> {
  await apiOk(page, 'POST', `/api/patients/${patientId}/allergies/entries`, { requestId: crypto.randomUUID(), patientId, category: 'drug', cause, symptom: '全身の発疹' })
}

/** 準備（API。医師で）：今日の受付に予診（聞き取りだけ）を記録する。 */
async function recordPreinterview(page: Page, visit: Visit, interview: string): Promise<void> {
  await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/preinterviews`, {
    requestId: crypto.randomUUID(), patientId: visit.patientId, measuredAt: new Date().toISOString(), interview, measurements: [],
  })
}

/** 受付一覧から、その患者の受付の診察画面を開く（行の上の Enter）。 */
async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(examHeading(page, visit.number)).toBeVisible()
}

/**
 * 受付一覧から、その患者の受付の診察画面を開くが、見出しの行は待たない。帯2にその患者の番号が出るまでだけ待つ。
 * 受付・記録などの読みを止めている間に開くときに使う（見出しが受付の読みから作られるなら、止めている間は出ないため。
 * #764 の臨床安全の推奨：実装の良し悪しにかかわらず落ちる形を避ける）。
 */
async function openExamWithoutHeading(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(band2(page).getByText(visit.number)).toBeVisible()
}

async function startExamination(page: Page): Promise<void> {
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

type RecordsView = { finalizedVersions: { subjective: string }[]; myDrafts: { recordId: string; subjective: string }[] }

async function recordsOf(page: Page, encounterId: string): Promise<RecordsView> {
  return (await apiOk(page, 'GET', `/api/encounters/${encounterId}/records`)) as unknown as RecordsView
}

/** 準備（API。医師で）：受付の診察を始め、S に患者ごとに見分けられる文を入れた記録の下書きを保存する（確定はしない）。 */
async function prepareSoapDraft(page: Page, visit: Visit, subjective: string, objective: string): Promise<void> {
  await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/start-examination`, { patientId: visit.patientId })
  const encounter = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: visit.patientId, recordType: 'physician_soap' })
  await apiOk(page, 'PUT', `/api/records/${String(created.recordId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: created.revision, clinicalAt: encounter.acceptedAt,
    subjective, objective, assessment: '', plan: '',
  })
}

/** 入力の欄（textarea・input）の値に、その文を含むものの数。下書きの文は欄の値に入り、getByText では見つからないため。 */
async function fieldsHolding(page: Page, text: string): Promise<number> {
  return page.evaluate((t) => [...document.querySelectorAll('textarea, input')].filter((el) => (el as HTMLInputElement | HTMLTextAreaElement).value.includes(t)).length, text)
}

/** 画面で S に書いて、下書きの保存を押す（自動の保存が先に済んでいれば押さない）。保存できたかは呼ぶ側が API で確かめる。 */
async function writeSubjectiveAndSave(page: Page, subjective: string): Promise<void> {
  await recordPane(page).getByLabel(soapLabels[0]).fill(subjective)
  const saveButton = page.getByRole('button', { name: '下書きを保存する' })
  await expect(async () => {
    if (await saveButton.isEnabled()) await saveButton.click({ timeout: 1000 })
    await expect(saveButton).toBeDisabled({ timeout: 2000 })
  }).toPass({ timeout: 30000 })
}

/** ページ（文書全体）がスクロールしていない・できない（3.1「ページ全体はスクロールさせない」）。 */
async function expectPageDoesNotScroll(page: Page): Promise<void> {
  const m = await page.evaluate(() => ({ y: window.scrollY, x: window.scrollX, h: document.documentElement.scrollHeight, inner: window.innerHeight }))
  expect(m.y, 'ページがスクロールしている').toBe(0)
  expect(m.x, 'ページが横にスクロールしている').toBe(0)
  expect(m.h, 'ページ全体の高さが画面を超えている（区画ごとにスクロールする器になっていない）').toBeLessThanOrEqual(m.inner + 1)
}

/**
 * 入力の欄の、今スクロールせずに見えている高さが、何行分か（行の高さで割る）。
 * 画面（ビューポート）の端だけでなく、スクロールする・はみ出しを切る祖先の区画（記録の面など。overflow が visible でないもの）の
 * 端でも切る。区画の下に押し出されて切れた欄は、欄の高さがあっても見えていない（#779 の動作確認の必須1：画面の端でしか切らず、
 * 記録の面の下で切れた A・P の欄を 3 行・4 行と数えて通していた）。
 */
async function visibleLines(field: Locator): Promise<number> {
  return field.evaluate((el) => {
    const s = getComputedStyle(el)
    const fontSize = parseFloat(s.fontSize)
    const lineHeight = s.lineHeight === 'normal' ? fontSize * 1.2 : parseFloat(s.lineHeight)
    const padding = parseFloat(s.paddingTop) + parseFloat(s.paddingBottom)
    const rect = el.getBoundingClientRect()
    let top = Math.max(rect.top, 0)
    let bottom = Math.min(rect.bottom, window.innerHeight)
    // 祖先の区画の切り取り（内側の枠＝パディングの箱で切る。横のスクロールの棒の分は clientHeight で除く）
    for (let p = el.parentElement; p !== null && p !== document.documentElement; p = p.parentElement) {
      const ps = getComputedStyle(p)
      if (ps.overflowY === 'visible' && ps.overflowX === 'visible') continue
      const pr = p.getBoundingClientRect()
      top = Math.max(top, pr.top + p.clientTop)
      bottom = Math.min(bottom, pr.top + p.clientTop + p.clientHeight)
    }
    const visible = Math.max(0, bottom - top)
    return Math.max(0, visible - padding) / lineHeight
  })
}

/** SOAP の4欄それぞれの見えている行数が、その大きさの画面の下限（1366×768 で4行、1366×660 で3行。V-02）以上であることを確かめる。 */
async function expectSoapFieldsVisible(page: Page, size: { height: number }, when: string): Promise<string> {
  const minLines = size.height >= 768 ? 4 : 3
  const measured: string[] = []
  let ok = true
  for (const label of soapLabels) {
    const field = recordPane(page).getByLabel(label)
    await expect(field, `${when}：${label} が見えない`).toBeInViewport()
    const lines = await visibleLines(field)
    measured.push(`${label}=${lines.toFixed(2)}`)
    if (lines < minLines - 0.05) ok = false
  }
  expect(ok, `${when}：SOAP の欄の見えている行数が ${minLines} 行に満たない（${measured.join('、')}）`).toBe(true)
  return measured.join('、')
}

/** 記録の確定の操作（X.確定の帯の［内容を確かめて確定する］）。指示の面の中の同じ名前のボタン（処方など）は除く。 */
async function recordFinalizeButtonInViewport(page: Page): Promise<boolean> {
  return page.evaluate(() => {
    const buttons = [...document.querySelectorAll('button')].filter(
      (b) => (b.textContent ?? '').trim() === '内容を確かめて確定する' && b.closest('[aria-label="今回の指示"]') === null,
    )
    return buttons.some((b) => {
      const r = b.getBoundingClientRect()
      return r.width > 0 && r.height > 0 && r.top >= 0 && r.left >= 0 && r.bottom <= window.innerHeight && r.right <= window.innerWidth
    })
  })
}

/** 帯2のアレルギーの文（「アレルギー：…」）。 */
async function bandAllergyText(page: Page): Promise<string> {
  const t = band2(page).getByText(/^アレルギー[：:]/)
  await expect(t).toHaveCount(1)
  return (await t.innerText()).trim()
}

/** 消えたままであることを、しばらく見張る（遅れて届いた応答で出てこない）。fieldTexts は、入力の欄の値に入っていてはいけない文。 */
async function staysAbsent(page: Page, locators: Locator[], fieldTexts: string[] = []): Promise<void> {
  for (let i = 0; i < 6; i++) {
    for (const l of locators) await expect(l).toHaveCount(0, { timeout: 100 })
    for (const t of fieldTexts) expect(await fieldsHolding(page, t), `前の患者の文が入力の欄に残っている：${t}`).toBe(0)
    await page.waitForTimeout(250)
  }
}

// ───────────────────────── 受入条件3・V-01・V-02：1366×660／768 で、スクロールせずに見えるべきもの ─────────────────────────

for (const size of [sizes.small, sizes.standard]) {
  test(`#666 受入条件3・V-01・V-02：${size.width}×${size.height} で診察を始めた直後、ページも区画もスクロールせずに、帯1・帯2・列の今の項目・見出しの行・SOAP の4欄・保存の状態・確定の帯が見える`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, '試験 春子', '1958-03-14')
    await logout(page)

    await loginByScreen(page, 'dev-doctor')
    // 予診と既往歴に記録があるほど SOAP が押し下げられていた（9.1）。予診を入れた状態で確かめる。
    await recordPreinterview(page, visit, '試験の聞き取り：低血糖の症状はなし。'.repeat(6))
    await openExam(page, visit)
    await startExamination(page)

    // 診察を始めた直後は、記録がまだない（ふつうの新しい受付は必ずこの状態を通る。#779 の動作確認の必須1）。この状態で数える
    const none = await recordsOf(page, visit.encounterId)
    expect(none.myDrafts.length + none.finalizedVersions.length, '診察を始めた直後なのに、記録がもうある（記録がまだない状態を確かめられない）').toBe(0)

    await expectPageDoesNotScroll(page)
    // V-01：帯1（利用者の氏名・職種、ロック）
    await expect(band1(page).getByText(/職種：医師/)).toBeInViewport()
    await expect(band1(page).getByRole('button', { name: 'ロック' })).toBeInViewport()
    // V-01：帯2（患者ID・氏名・生年月日・印の行）
    await expect(band2(page)).toBeInViewport()
    await expect(band2(page).getByText(visit.number)).toBeInViewport()
    // 氏名は完全一致で探す。開いた直後の帯2には、切り替えの知らせ「患者を切り替えました：氏名」（UI-3-6）も出るため
    await expect(band2(page).getByText(visit.name, { exact: true })).toBeInViewport()
    await expect(band2(page).getByText(/^アレルギー[：:]/)).toBeInViewport()
    // V-01：左の行き先の列の、今の項目（診察）
    await expect(nav(page).locator('[aria-current="page"]')).toBeInViewport()
    // V-02・UI-3-7：見出しの行（対象の患者ID・受付の状態）
    await expect(examHeading(page, visit.number)).toBeInViewport()
    await expect(page.getByText('診察中', { exact: true }).first()).toBeInViewport()
    // V-02：SOAP の4欄すべてと、入力の範囲（1366×768 で4行以上、1366×660 で3行以上）。記録の面の区画の切り取りも数える
    await expectSoapFieldsVisible(page, size, '診察を始めた直後（記録がまだない）')
    // V-02：記録の状態と保存の状態、確定の帯
    await expect(page.locator('[role="status"]').filter({ hasText: /保存|下書き|変更/ }).first()).toBeInViewport()
    expect(await recordFinalizeButtonInViewport(page), '確定の帯の［内容を確かめて確定する］がスクロールせずに見えない').toBe(true)
    await expect(page.getByRole('button', { name: '下書きを保存する' })).toBeInViewport()

    // S に書き始めてから、最初の保存（記録を作る・下書きを保存する）が済むまでの間も、4欄は同じだけ見える。
    // 保存の要求を止めて、その間を確かめる（#779 の動作確認の必須1：この間は A・P が 0〜1 行になっていた）
    const held: Route[] = []
    const holder = async (route: Route) => {
      const request = route.request()
      const path = new URL(request.url()).pathname
      const saving =
        (request.method() === 'POST' && path === `/api/encounters/${visit.encounterId}/records`) ||
        (request.method() === 'PUT' && /^\/api\/records\/[^/]+\/draft$/.test(path))
      if (saving) {
        held.push(route)
        return
      }
      return route.fallback()
    }
    await page.route('**/api/**', holder)
    const subjective = `試験の訴え：書き始めた直後 ${crypto.randomUUID().slice(0, 8)}`
    await recordPane(page).getByLabel(soapLabels[0]).fill(subjective)
    await expectPageDoesNotScroll(page)
    await expectSoapFieldsVisible(page, size, 'S に書いた直後（まだ保存していない）')
    // 自動の保存（最後の入力から3秒）が動き、保存の要求が止まっている間
    await page.waitForTimeout(3500)
    await expectPageDoesNotScroll(page)
    await expectSoapFieldsVisible(page, size, '最初の保存が済むまでの間')
    await page.unroute('**/api/**', holder)
    for (const route of held.splice(0)) await route.continue().catch(() => undefined)

    // 保存が済んで記録ができた後も、4欄は同じだけ見える
    await expect
      .poll(async () => (await recordsOf(page, visit.encounterId)).myDrafts.map((d) => d.subjective), { message: '書いた S が下書きに保存されない', timeout: 30000 })
      .toContain(subjective)
    await expect(page.getByRole('button', { name: '下書きを保存する' })).toBeDisabled({ timeout: 30000 })
    await expectPageDoesNotScroll(page)
    await expectSoapFieldsVisible(page, size, '最初の保存が済んだ後（記録がある）')
    expect(await recordFinalizeButtonInViewport(page), '保存の後、確定の帯の［内容を確かめて確定する］がスクロールせずに見えない').toBe(true)
  })
}

// ───────────────────────── #545 PR #924 の画面の確認の M3：見出しの行に［状態を戻す］が出て折れても V-02 ─────────────────────────

for (const size of [sizes.small, sizes.standard]) {
  test(`#545 PR #924 の画面の確認の M3・V-02：${size.width}×${size.height} で、氏名の長い患者の「診察中」の見出しの行に［状態を戻す］が出て行が折れても、SOAP の4欄が下限の行数だけ見える`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    // 見出しの行を最も押し出す形：長い氏名（見出しに出る）。画面の確認で折れた氏名と同じ長さ
    const visit = await prepareVisit(page, '試験 長谷川原 美智恵子', '1958-03-14')
    await logout(page)

    await loginByScreen(page, 'dev-doctor')
    await openExam(page, visit)
    await startExamination(page)
    // ［診察を始める］の直後に、1件の受付を読み直して［状態を戻す］が出る（PR #924 の M1）
    const head = page.locator('header').filter({ has: examHeading(page, visit.number) })
    await expect(head.getByRole('button', { name: '状態を戻す' })).toBeVisible()
    await expectPageDoesNotScroll(page)
    const headHeight = await head.evaluate((el) => el.getBoundingClientRect().height)
    await expectSoapFieldsVisible(page, size, `［診察を始める］の直後、見出しの行に［状態を戻す］がある（見出しの高さ ${headHeight.toFixed(0)}px）`)

    // 受付一覧から開き直したときも同じ（画面の確認で折れて SOAP が 3.70 行になった場面）
    await openExam(page, visit)
    await expect(head.getByRole('button', { name: '状態を戻す' })).toBeVisible()
    await expectPageDoesNotScroll(page)
    const reopenedHeight = await head.evaluate((el) => el.getBoundingClientRect().height)
    await expectSoapFieldsVisible(page, size, `開き直した「診察中」、見出しの行に［状態を戻す］がある（見出しの高さ ${reopenedHeight.toFixed(0)}px）`)
    expect(await recordFinalizeButtonInViewport(page), '確定の帯の［内容を確かめて確定する］がスクロールせずに見えない').toBe(true)
  })
}

// ───────────────────────── #535 PR #1016 の画面の確認の M2：O の欄の見出しに引用の状態の札が出ても V-02 ─────────────────────────

/** O の欄の枠（文と引用の並び）の、今見えている行数。引用があるときは、文の入力でなく枠の高さで数える（experience-design.md 7節の V-02）。 */
async function visibleObjectiveLines(page: Page): Promise<number> {
  return recordPane(page).getByLabel(soapLabels[1]).evaluate((text) => {
    const box = text.parentElement!
    const s = getComputedStyle(text)
    let top = Math.max(box.getBoundingClientRect().top + box.clientTop, 0)
    let bottom = Math.min(box.getBoundingClientRect().top + box.clientTop + box.clientHeight, window.innerHeight)
    for (let p = box.parentElement; p !== null && p !== document.documentElement; p = p.parentElement) {
      if (getComputedStyle(p).overflowY === 'visible') continue
      const inner = p.getBoundingClientRect().top + p.clientTop
      top = Math.max(top, inner)
      bottom = Math.min(bottom, inner + p.clientHeight)
    }
    return Math.max(0, bottom - top - parseFloat(s.paddingTop) - parseFloat(s.paddingBottom)) / parseFloat(s.lineHeight)
  })
}

for (const size of [sizes.small, sizes.standard]) {
  test(`#535 PR #1016 の画面の確認の M2・V-02（SOAP の4欄の行数だけ）：${size.width}×${size.height} で、O の欄の見出しに「出所が変わった」「出所を確かめられない」の札が1つでも2つでも、4欄が下限の行数だけ見える`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, '試験 冬子', '1958-03-14')
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    await prepareSoapDraft(page, visit, '試験の訴え', '試験の所見')

    // 配置だけを見るので、下書きの引用は応答を差し替えて置く（状態をサーバーが正しく決めることは QT-07・QT-08 が受け持つ）
    let states: string[] = []
    await page.route(`**/api/encounters/${visit.encounterId}/records`, async (route) => {
      if (route.request().method() !== 'GET') return route.fallback()
      const response = await route.fetch()
      const json = (await response.json()) as { myDrafts: Json[] }
      for (const draft of json.myDrafts) {
        draft.quotations = states.map((sourceState, i) => ({
          quotationId: crypto.randomUUID(), section: 'objective', position: i + 1, sourceKind: 'preinterview_measurement', sourceId: crypto.randomUUID(),
          itemName: ['体重', '脈拍', '体温'][i], value: ['64.2', '72', '36.5'][i], unit: ['kg', '/min', 'Cel'][i], standardKind: ['body_weight', 'pulse_rate', 'body_temperature'][i],
          measuredAt: new Date().toISOString(), collectedOn: null, recordedBy: { staffId: crypto.randomUUID(), displayName: '架空 看護' }, sourceName: null, reportId: null, linkNo: null,
          preinterviewId: crypto.randomUUID(), preinterviewVersionId: crypto.randomUUID(), preinterviewEncounterId: visit.encounterId, sameEncounter: true,
          quotedAt: new Date().toISOString(), sourceState, blockedCorrection: false, currentSourceId: null,
        }))
      }
      await route.fulfill({ response, json })
    })

    const minLines = size.height >= 768 ? 4 : 3
    const changed = recordPane(page).getByText(/^出所が変わった 1件$/)
    const unknown = recordPane(page).getByText(/^出所を確かめられない 1件$/)
    for (const next of [['current'], ['superseded', 'current'], ['superseded', 'unknown', 'current']]) {
      states = next
      await openExam(page, visit)
      await expect(recordPane(page).getByText(`引用 ${next.length}件`, { exact: true })).toBeInViewport()
      // 札は、枠をスクロールしても見える見出しの行に出る（14.7。もう1つは並びの小見出し）
      if (next.includes('superseded')) await expect(changed.first()).toBeInViewport({ ratio: 1 })
      if (next.includes('unknown')) await expect(unknown.first()).toBeInViewport({ ratio: 1 })
      await expectPageDoesNotScroll(page)
      const lines = [await visibleObjectiveLines(page)]
      for (const label of [soapLabels[0], soapLabels[2], soapLabels[3]]) lines.push(await visibleLines(recordPane(page).getByLabel(label)))
      const measured = `${next.join('・')}：O・S・A・P の順に ${lines.map((n) => n.toFixed(2)).join('、')} 行`
      expect(Math.min(...lines), measured).toBeGreaterThanOrEqual(minLines - 0.05)
      // 札の分は指示の面から取るので、指示の面のタブと先頭の文は見えたまま
      await expect(orderTabs(page).getByRole('tab').first()).toBeInViewport({ ratio: 1 })
      await expect(ordersPane(page).getByText(/^アレルギー[：:]/).first()).toBeInViewport({ ratio: 1 })
    }
  })
}

// ───────────────────────── 受入条件2・5.2：診察画面の4区画と、1920×1080 の3列 ─────────────────────────

test('#666 受入条件2・5.2：診察画面が 参照｜記録｜指示 の面と確定の帯に分かれ、今ある中身がそれぞれの区画にある。1920×1080 では3列が同時に見える', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.wide)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 夏子', '1960-07-07')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordPreinterview(page, visit, '試験の聞き取り：夏子の予診')
  await openExam(page, visit)
  await startExamination(page)
  await expectPageDoesNotScroll(page)

  // 参照の面：既定のタブ「本日と前回」に、今日の予診（読むだけ）が「本日」の組の下に出る
  await expect(refPane(page)).toBeInViewport()
  await expect(refTabs(page).getByRole('tab', { name: /^本日と前回/ })).toHaveAttribute('aria-selected', 'true')
  await expect(refPane(page).getByRole('heading', { name: /^本日/ }).first()).toBeVisible()
  await expect(refPane(page).getByText('試験の聞き取り：夏子の予診')).toBeVisible()
  // 参照の面は読むだけ：SOAP の欄は参照の面の中にない
  for (const label of soapLabels) await expect(refPane(page).getByLabel(label)).toHaveCount(0)
  // 病名・既往歴の読む部分は、参照の面のタブ
  await expect(refTabs(page).getByRole('tab', { name: /^病名・既往歴/ })).toBeVisible()

  // 記録の面：SOAP の4欄
  for (const label of soapLabels) await expect(recordPane(page).getByLabel(label)).toBeVisible()

  // 指示の面：処方・検査の指示・病名（書く部分）のタブ
  await expect(orderTabs(page).getByRole('tab', { name: /^処方/ })).toBeVisible()
  await expect(orderTabs(page).getByRole('tab', { name: /^検査(（|$)/ })).toBeVisible()
  await expect(orderTabs(page).getByRole('tab', { name: /^病名/ })).toBeVisible()
  // 「記録」のタブで SOAP を隠す形（今の縦積みのタブ）はもうない：処方のタブを選んでも SOAP の4欄は見えたまま（P-10）
  await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
  for (const label of soapLabels) await expect(page.getByLabel(label)).toBeInViewport()

  // 1920×1080：参照・記録・指示の3列が同時に見え、左から 参照 → 記録 → 指示 の順に並ぶ
  const r = (await refPane(page).boundingBox())!
  const s = (await recordPane(page).boundingBox())!
  const o = (await ordersPane(page).boundingBox())!
  await expect(refPane(page)).toBeInViewport()
  await expect(recordPane(page)).toBeInViewport()
  await expect(ordersPane(page)).toBeInViewport()
  expect(r.x + r.width).toBeLessThanOrEqual(s.x + 1)
  expect(s.x + s.width).toBeLessThanOrEqual(o.x + 1)
})

test('#666 受入条件2・5.2：1366×768 では、参照の面が左、記録と指示の面が右に並び、書く区画と読む区画が左右に分かれる', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 秋子', '1962-10-10')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await openExam(page, visit)
  await startExamination(page)
  const r = (await refPane(page).boundingBox())!
  const s = (await recordPane(page).boundingBox())!
  const o = (await ordersPane(page).boundingBox())!
  expect(r.x + r.width, '参照の面が記録の面の左にない').toBeLessThanOrEqual(s.x + 1)
  expect(r.x + r.width, '参照の面が指示の面の左にない').toBeLessThanOrEqual(o.x + 1)
})

// ───────────────────────── 受入条件4・UI-2-1・UI-3-7：帯2と見出しの行が上に留まる ─────────────────────────

test('#666 受入条件4・UI-2-1・UI-3-7：1366×768 で SOAP に長く書き、区画をスクロールしても、帯1・帯2・見出しの行・確定の帯は動かず、ページはスクロールしない', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 冬子', '1955-01-20')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordPreinterview(page, visit, Array.from({ length: 40 }, (_, i) => `試験の聞き取り ${i + 1} 行目`).join('\n'))
  await openExam(page, visit)
  await startExamination(page)
  // ［状態を戻す］は、始めた後の受付の読み直しが終わってから見出しの行に出て、行が少し高くなる（見出しが 2.5px 下がる）。
  // ここで見るのはスクロールで動かないことなので、行が出そろってから測り始める
  await expect(page.getByRole('button', { name: '状態を戻す' })).toBeVisible()

  const before = {
    band: (await band2(page).boundingBox())!,
    heading: (await examHeading(page, visit.number).boundingBox())!,
  }
  // S に 60 行を書き、P の欄まで Tab で移る（書いている間に見出しが画面の外に出ないこと。9.1 の差）
  await page.getByLabel(soapLabels[0]).fill(Array.from({ length: 60 }, (_, i) => `試験の訴え ${i + 1}`).join('\n'))
  await page.getByLabel(soapLabels[3]).focus()
  // 参照の面と記録の面の上で、それぞれホイールを回す
  for (const pane of [refPane(page), recordPane(page)]) {
    const box = (await pane.boundingBox())!
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
    await page.mouse.wheel(0, 3000)
  }
  await page.waitForTimeout(300)

  await expectPageDoesNotScroll(page)
  const after = {
    band: (await band2(page).boundingBox())!,
    heading: (await examHeading(page, visit.number).boundingBox())!,
  }
  expect(Math.abs(after.band.y - before.band.y), '帯2が動いた').toBeLessThanOrEqual(1)
  expect(Math.abs(after.heading.y - before.heading.y), '見出しの行が動いた').toBeLessThanOrEqual(1)
  await expect(band1(page).getByRole('button', { name: 'ロック' })).toBeInViewport()
  await expect(band2(page).getByText(visit.number)).toBeInViewport()
  await expect(examHeading(page, visit.number)).toBeInViewport()
  expect(await recordFinalizeButtonInViewport(page)).toBe(true)
  // 帯1と帯2を合わせた高さは 1366×768 で4分の1以下（UI-2-7）
  const h = (await band1(page).boundingBox())!
  expect(h.height).toBeLessThanOrEqual(768 / 4)
})

// ───────────────────────── 受入条件1・3.3：左の行き先の列の2組 ─────────────────────────

test('#666 受入条件1・3.3・UI-3-7：左の列は「業務」と「開いている患者」の2組で、患者の組の見出しに氏名と患者ID（7桁）が出る。患者を切り替えると組の見出しも変わり、前の患者は出ない', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  // 同じ読み・同じ氏名の P1・P1'（氏名だけでは見分けられない。3.3 の理由）
  const p1 = await prepareVisit(page, '試験 太郎', '1970-04-01', kana)
  const p1dash = await prepareVisit(page, '試験 太郎', '1970-04-02', kana)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  // 患者を開いていないときは「開いている患者」の組を出さない
  await expect(nav(page).getByRole('heading', { name: /業務/ })).toBeVisible()
  await expect(nav(page).getByRole('heading', { name: /開いている患者/ })).toHaveCount(0)

  await openExam(page, p1)
  const group = nav(page).getByRole('heading', { name: /開いている患者/ })
  await expect(group).toHaveCount(1)
  await expect(group).toContainText(p1.name)
  await expect(group).toContainText(p1.number)
  await expect(group).toBeInViewport()
  // 「過去の記録」は患者の組の中（組の見出しより後ろ）に移っている
  const historyAfterGroup = await page.evaluate(() => {
    const navEl = document.querySelector('nav[aria-label="業務の行き先"]')
    if (navEl === null) return false
    const heading = [...navEl.querySelectorAll('h1,h2,h3,h4,h5,h6,[role="heading"]')].find((h) => (h.textContent ?? '').includes('開いている患者'))
    const history = [...navEl.querySelectorAll('button,a')].find((b) => (b.textContent ?? '').includes('過去の記録'))
    if (heading === undefined || history === undefined) return false
    return (heading.compareDocumentPosition(history) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
  })
  expect(historyAfterGroup, '「過去の記録」が開いている患者の組の中にない').toBe(true)

  await openExam(page, p1dash)
  await expect(group).toContainText(p1dash.number)
  await expect(nav(page).getByText(p1.number)).toHaveCount(0)
})

// ───────────────────────── 受入条件1・3.3・HZ-101・HZ-113：左の列で、同じ患者の別の受付の画面へ「この受付」として移らない ─────────────────────────

/** 準備（API。医事職員で）：同じ患者に、別の診療科の受付をもう1つ作る（同じ日の再受付。別の診療科なら同じ日の受付の理由は要らない）。 */
async function prepareAnotherEncounter(page: Page, visit: Visit, departmentName: string): Promise<string> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const department = options.departments.find((d) => d.name === departmentName)
  expect(department, `診療科「${departmentName}」が受付の選択肢にない`).toBeDefined()
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: visit.patientId,
    departmentId: department!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return',
    identityLinkAcknowledged: false,
  })
  return String(encounter.encounterId)
}

/** 受付の時刻（日本時間の HH:MM。画面の「本日 09:55 受付」と同じ形）。 */
function tokyoHourMinute(iso: string): string {
  const parts = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hour12: false }).formatToParts(new Date(iso))
  const h = parts.find((p) => p.type === 'hour')?.value ?? '00'
  const m = parts.find((p) => p.type === 'minute')?.value ?? '00'
  return `${h.padStart(2, '0')}:${m.padStart(2, '0')}`
}

/** 受付一覧の、その患者のその診療科の行（同じ患者の行が2つあるので、診療科の欄で見分ける）。 */
function receptionRow(page: Page, visit: Visit, departmentName: string): Locator {
  return page
    .getByRole('row')
    .filter({ hasText: visit.number })
    .filter({ has: page.getByRole('cell', { name: departmentName, exact: true }) })
}

/**
 * 左の列の、その名前で始まる項目（ボタン・リンク）ごとに、項目の文と「どの見出しの下にあるか」（項目を含む祖先のうち、項目の外の文
 * または aria-label を持つ一番近いもの）を返す。受付ごとに見出しを分けたか、1つの見出しの下にまとめたかを、組み立て方によらず読む。
 */
async function navItemContexts(page: Page, prefix: string): Promise<{ own: string; label: string }[]> {
  return page.evaluate((pfx) => {
    const navEl = document.querySelector('nav[aria-label="業務の行き先"]')
    if (navEl === null) return []
    const squash = (s: string) => s.replace(/\s+/g, ' ').trim()
    return [...navEl.querySelectorAll('button, a')]
      .filter((b) => squash(b.textContent ?? '').startsWith(pfx))
      .map((b) => {
        const own = squash(`${b.textContent ?? ''} ${b.getAttribute('aria-label') ?? ''} ${b.getAttribute('title') ?? ''}`)
        for (let p = b.parentElement; p !== null && p !== navEl; p = p.parentElement) {
          const copy = p.cloneNode(true) as HTMLElement
          copy.querySelectorAll('button, a').forEach((x) => x.remove())
          const label = squash(`${p.getAttribute('aria-label') ?? ''} ${copy.textContent ?? ''}`)
          if (label !== '') return { own, label }
        }
        return { own, label: '' }
      })
  }, prefix)
}

test('#666 受入条件1・3.3・HZ-101・HZ-113：同じ患者に受付が2つあり、受付E1 の診察画面を開いた後に受付E2 の予診を開くと、左の列の［診察］は E2 の「この受付」の口にならない（出ない、または E1 と分かる見出しの下にある）', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  // E1：内科の受付
  const e1 = await prepareVisit(page, '試験 再子', '1964-11-11')
  const e1At = String((await apiOk(page, 'GET', `/api/encounters/${e1.encounterId}`)).acceptedAt)
  // E2 の受付の時刻（分）を E1 と違える。受付の見出しを時刻だけで書く形でも、試験の作りのせいで見分けられなくならないように
  const nextMinute = Math.floor(Date.parse(e1At) / 60000 + 1) * 60000 + 1500
  while (Date.now() < nextMinute) await page.waitForTimeout(Math.min(5000, nextMinute - Date.now()))
  // E2：同じ患者の、糖尿病内科の再受付（同じ日）
  const e2EncounterId = await prepareAnotherEncounter(page, e1, '糖尿病内科')
  const e2At = String((await apiOk(page, 'GET', `/api/encounters/${e2EncounterId}`)).acceptedAt)
  const e1Time = tokyoHourMinute(e1At)
  const e2Time = tokyoHourMinute(e2At)
  expect(e2Time, 'E1 と E2 の受付の時刻（分）が同じになった（試験の準備の誤り）').not.toBe(e1Time)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  // 1. 受付一覧から E1（内科）の診察画面を開く
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const e1Row = receptionRow(page, e1, '内科')
  await expect(e1Row).toHaveCount(1)
  await e1Row.click()
  await e1Row.press('Enter')
  await expect(examHeading(page, e1.number)).toBeVisible()
  await expect(page.getByRole('main').getByText(new RegExp(`${e1Time}\\s*受付\\s+内科\\s`)).first()).toBeVisible()

  // 2. 受付一覧から、同じ患者の E2（糖尿病内科）の予診を開く
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const e2Row = receptionRow(page, e1, '糖尿病内科')
  await expect(e2Row).toHaveCount(1)
  await e2Row.click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '予診を開く' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`予診\\s対象：患者ID ${e1.number}`) })).toBeVisible()

  // 3. 左の列：予診（E2）は出ている。［診察］は、出ないか、出るなら E1 と分かる見出しの下（E2 の予診と同じ見出しの下ではない）
  const preinterviews = await navItemContexts(page, '予診')
  expect(preinterviews, '左の列に、いま開いた E2 の［予診］がない').toHaveLength(1)
  const exams = await navItemContexts(page, '診察')
  const identifiesE1 = (s: string) => (s.includes(e1Time) && !s.includes(e2Time)) || (/(^|[^病])内科/.test(s) && !s.includes('糖尿病内科'))
  const identifiesE2 = (s: string) => s.includes(e2Time) || s.includes('糖尿病内科')
  for (const exam of exams) {
    const text = `${exam.own} ${exam.label}`
    expect(exam.label, `左の列の［診察］（E1）が、E2 の［予診］と同じ見出し「${exam.label}」の下にある（E2 の診察の口に読める）`).not.toBe(preinterviews[0]!.label)
    expect(identifiesE1(text), `左の列の［診察］（E1）の見出し「${text}」から、E1（${e1Time} 内科）の受付だと分からない`).toBe(true)
    expect(identifiesE2(text), `左の列の［診察］（E1）の見出し「${text}」が、E2（${e2Time} 糖尿病内科）の受付を指している`).toBe(false)
  }
  expect(exams.length, '左の列に［診察］が2つ以上ある').toBeLessThanOrEqual(1)

  // 4. ［診察］が出ているなら、押して開くのは E1 の受付の診察画面で、そのことが見出しの行で分かる（E2 の受付の画面にはならない）
  if (exams.length === 1) {
    await nav(page).getByRole('button', { name: /^診察/ }).click()
    await expect(examHeading(page, e1.number)).toBeVisible()
    await expect(page.getByRole('main').getByText(new RegExp(`${e1Time}\\s*受付\\s+内科\\s`)).first()).toBeVisible()
    await expect(page.getByRole('main').getByText(new RegExp(`${e2Time}\\s*受付`))).toHaveCount(0)
  }
})

// ───────────────────────── 受入条件4・UI-3-6：患者の切り替えが分かる ─────────────────────────

test('#666 受入条件4・UI-3-6・UI-3-7：診察画面から別の患者の診察画面に移ると、帯2に「患者を切り替えました」が出て、帯2・見出しの行・列の組がそろって新しい患者になる', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, '試験 花子', '1966-06-01', kana)
  const p1dash = await prepareVisit(page, '試験 花子', '1966-06-02', kana)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await openExam(page, p1)
  await openExam(page, p1dash)
  await expect(band2(page).getByRole('status')).toContainText(/患者を切り替えました/)
  await expect(band2(page).getByRole('status')).toBeInViewport()
  await expect(band2(page).getByText(p1dash.number)).toBeVisible()
  await expect(band2(page).getByText(p1.number)).toHaveCount(0)
  await expect(examHeading(page, p1dash.number)).toBeInViewport()
  await expect(examHeading(page, p1.number)).toHaveCount(0)
  await expect(nav(page).getByRole('heading', { name: /開いている患者/ })).toContainText(p1dash.number)
})

// ───────────────────────── 受入条件4・V-03・P-14・HZ-408：アレルギーの印を、処方と同じ画面で ─────────────────────────

test('#666 受入条件4・V-03・P-14・HZ-408：処方の面を開くと、帯2のアレルギーの印と同じ文が指示の面の先頭に出て、処方の一覧の見出しと SOAP の4欄の見出しと一緒にスクロールせずに見える', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.small)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 桜子', '1959-04-04')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, visit.patientId, '架空抗菌薬K（試験）')
  await openExam(page, visit)
  await startExamination(page)
  await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()

  await expect(band2(page).getByText(/アレルギー[：:]\s*あり/)).toBeVisible()
  const text = await bandAllergyText(page)
  // 指示の面の先頭に、帯2と同じ文（同じ読み）
  const line = ordersPane(page).getByText(text, { exact: true })
  await expect(line).toHaveCount(1)
  await expect(line).toBeInViewport()
  await expect(band2(page).getByText(text, { exact: true })).toBeInViewport()
  // 面の先頭：指示の面の中で、処方の一覧（新しい処方を書く・処方の行）より上
  const lineBox = (await line.boundingBox())!
  const firstAction = ordersPane(page).getByRole('button', { name: '新しい処方を書く' })
  await expect(firstAction).toBeInViewport()
  expect(lineBox.y).toBeLessThan((await firstAction.boundingBox())!.y)
  // SOAP の4欄の見出しも同じ画面に見える
  for (const label of soapLabels) await expect(page.getByText(label, { exact: true }).first()).toBeInViewport()
  await expectPageDoesNotScroll(page)
})

test('#666 HZ-408・P-14：アレルギーを読み直して帯2の文が変わると、指示の面の先頭の文も同時に同じ文に変わる（別に読まない。未確認を「なし」に見せない）', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 梅子', '1961-02-02')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await openExam(page, visit)
  await startExamination(page)
  await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
  await expect(band2(page).getByText(/アレルギー[：:]\s*未確認/)).toBeVisible()
  const before = await bandAllergyText(page)
  await expect(ordersPane(page).getByText(before, { exact: true })).toBeVisible()
  await expect(ordersPane(page).getByText(/アレルギー[：:]\s*なし/)).toHaveCount(0)

  // 別の経路で記録が増えた（API）。処方の面に移り直すと読み直す（prescriptions-ui.md 2.1 の R2）
  await recordDrugAllergy(page, visit.patientId, '架空降圧薬Z（試験）')
  await orderTabs(page).getByRole('tab', { name: /^検査(（|$)/ }).click()
  await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
  await expect(band2(page).getByText(/アレルギー[：:]\s*あり/)).toBeVisible()
  const after = await bandAllergyText(page)
  expect(after).not.toBe(before)
  await expect(ordersPane(page).getByText(after, { exact: true })).toBeVisible()
  await expect(ordersPane(page).getByText(before, { exact: true })).toHaveCount(0)
})

test('#666 HZ-408・UI-6-10：アレルギーを読めないとき、指示の面の先頭にも帯2と同じ「読み込めなかった（記録がないのではない）」の文が出て、「なし」に読める文を出さない', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 菊子', '1963-09-09')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await page.route('**/api/**', async (route: Route) => {
    const path = new URL(route.request().url()).pathname
    if (route.request().method() === 'GET' && path.startsWith(`/api/patients/${visit.patientId}/allergies`)) return route.fulfill({ status: 500, body: '' })
    return route.fallback()
  })
  await openExam(page, visit)
  await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
  await expect(band2(page).getByText(/読み込めなかった/)).toBeVisible()
  const text = await bandAllergyText(page)
  await expect(ordersPane(page).getByText(text, { exact: true })).toBeVisible()
  await expect(ordersPane(page).getByText(/アレルギー[：:]\s*(なし|あり)/)).toHaveCount(0)
})

// ───────────────────────── 5.2 の参照の面の決まりの5：既定のタブ（#732 の臨床安全の推奨4） ─────────────────────────

test('#666 5.2 の参照の面の決まりの5・V-04：参照の面は、開いたとき・別の患者を開いたとき・同じ患者を開き直したとき・再読み込みのとき、前に選んだタブを引き継がず「本日と前回」で始まり、「本日」の組の見出しと予診の値がスクロールせずに見える', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.small)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1 = await prepareVisit(page, '試験 一子', '1971-01-01')
  const p2 = await prepareVisit(page, '試験 二子', '1972-02-02')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordPreinterview(page, p1, '試験の聞き取り：一子の予診')
  await recordPreinterview(page, p2, '試験の聞き取り：二子の予診')
  const todayAndPrevious = () => refTabs(page).getByRole('tab', { name: /^本日と前回/ })
  const other = () => refTabs(page).getByRole('tab', { name: /^病名・既往歴/ })

  const expectDefault = async (visit: Visit, interview: string) => {
    await expect(todayAndPrevious()).toHaveAttribute('aria-selected', 'true')
    await expect(other()).toHaveAttribute('aria-selected', 'false')
    // V-04：タブの並び、「本日」の組の見出し、予診の値
    await expect(refTabs(page)).toBeInViewport()
    await expect(refPane(page).getByRole('heading', { name: /^本日/ }).first()).toBeInViewport()
    await expect(refPane(page).getByText(interview)).toBeInViewport()
    await expect(examHeading(page, visit.number)).toBeVisible()
  }

  await openExam(page, p1)
  await expectDefault(p1, '試験の聞き取り：一子の予診')
  await other().click()
  await expect(other()).toHaveAttribute('aria-selected', 'true')

  // 別の患者を開く
  await openExam(page, p2)
  await expectDefault(p2, '試験の聞き取り：二子の予診')
  await other().click()

  // 前の患者（P1）に戻る
  await openExam(page, p1)
  await expectDefault(p1, '試験の聞き取り：一子の予診')
  await other().click()

  // 同じ患者・同じ受付を、受付一覧から開き直す
  await openExam(page, p1)
  await expectDefault(p1, '試験の聞き取り：一子の予診')
  await other().click()

  // 再読み込み
  await page.reload()
  const reopened = await examHeading(page, p1.number).isVisible().catch(() => false)
  if (!reopened) await openExam(page, p1)
  await expectDefault(p1, '試験の聞き取り：一子の予診')
})

// ───────────────────────── HZ-007・13節の Q3：区画ごとの遅れて届いた応答（乱数の順。種を固定） ─────────────────────────

for (const seed of [6661, 6662, 6663]) {
  test(`#666 HZ-007・HZ-101・UI-6-1・Q3（種 ${seed}）：P1 の診察画面の区画ごとの読み（受付・記録の下書きを含む）を止めたまま P2 を開き、止めた応答を乱数の順で届けても、どの区画にも P1 の内容（記録の面の下書きを含む）が出ず、P2 で書いた記録は P2 の受付に入る`, async ({ page }) => {
    test.setTimeout(240000)
    await page.setViewportSize(sizes.wide)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    const kana = uniqueKana()
    const p1 = await prepareVisit(page, '試験 太郎', '1975-04-10', kana)
    const p2 = await prepareVisit(page, '試験 太郎', '1975-04-11', kana)
    await logout(page)

    await loginByScreen(page, 'dev-doctor')
    const p1Interview = `試験の聞き取り：P1 だけの予診 ${seed}`
    const p1Cause = `架空薬剤P1（試験 ${seed}）`
    const p1Subjective = `試験の訴え：P1 だけの下書き ${seed}`
    const p1Objective = `試験の所見：P1 だけの下書き ${seed}`
    const p2Subjective = `試験の訴え：P2 で書いた文 ${seed}`
    await recordPreinterview(page, p1, p1Interview)
    await recordDrugAllergy(page, p1.patientId, p1Cause)
    // P1 は診察中で、記録の下書きがある（記録の面が P1 の受付・下書きの遅れた応答に結び付くと、この文が出る。HZ-101）
    await prepareSoapDraft(page, p1, p1Subjective, p1Objective)
    await recordPreinterview(page, p2, '試験の聞き取り：P2 の予診')

    // P1 の患者・受付を名指す GET（受付・予診・記録・処方・病名・検査・既往歴・アレルギーなど。区画ごとの読み）をすべて止める。
    // 患者の基本情報（帯2の識別）は止めない（止めると P1 を開けず、区画の読みが出ない）。
    const held: Route[] = []
    const holder = async (route: Route) => {
      const request = route.request()
      const path = new URL(request.url()).pathname
      const p1Patient = path === `/api/patients/${p1.patientId}`
      if (request.method() === 'GET' && !p1Patient && (path.includes(p1.patientId) || path.includes(p1.encounterId))) {
        held.push(route)
        return
      }
      return route.fallback()
    }
    await page.route('**/api/**', holder)
    // 受付の読みも止めているので、P1 の見出しの行は待たない（帯2に P1 が出るまで）
    await openExamWithoutHeading(page, p1)
    // 区画ごとの読みが少なくとも2つ出ている（参照・記録・指示を別々に読む前提。13節の Q2）
    await expect.poll(() => held.length, { message: 'P1 の区画の読みが止まっていない' }).toBeGreaterThanOrEqual(2)
    await orderTabs(page).getByRole('tab', { name: /^処方/ }).click().catch(() => undefined)
    await refTabs(page).getByRole('tab', { name: /^病名・既往歴/ }).click().catch(() => undefined)
    await refTabs(page).getByRole('tab', { name: /^本日と前回/ }).click().catch(() => undefined)

    await openExam(page, p2)
    await expect(refPane(page).getByText('試験の聞き取り：P2 の予診')).toBeVisible()
    await page.unroute('**/api/**', holder)

    // 止めた応答を、種で決めた順に届ける
    for (const route of shuffle(held.splice(0), seeded(seed))) {
      try {
        await route.continue()
      } catch {
        continue // 画面が取り消した要求
      }
      await route.request().response().catch(() => null)
      await page.waitForTimeout(30)
    }

    const leaks = [
      page.getByText(p1Interview),
      page.getByText(p1Cause),
      page.getByText(p1Subjective),
      page.getByText(p1Objective),
      page.getByRole('main').getByText(new RegExp(`患者ID\\s*${p1.number}`)),
      band2(page).getByText(p1.number),
      band2(page).getByText(/アレルギー[：:]\s*あり/),
    ]
    const p1Fields = [p1Subjective, p1Objective]
    await staysAbsent(page, leaks, p1Fields)
    // 各区画は P2 のもの
    await expect(examHeading(page, p2.number)).toBeVisible()
    await expect(refPane(page).getByText('試験の聞き取り：P2 の予診')).toBeVisible()
    await expect(band2(page).getByText(p2.number)).toBeVisible()
    await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
    await expect(ordersPane(page).getByText(p1Cause)).toHaveCount(0)
    await expect(ordersPane(page).getByText(await bandAllergyText(page), { exact: true })).toBeVisible()

    // HZ-101：記録の面は P2 の受付を開いている。P2 で診察を始めて S に書いて保存すると、P2 の受付の記録に入り、P1 の受付の記録は変わらない
    await startExamination(page)
    await expect(recordPane(page).getByLabel(soapLabels[0])).not.toHaveValue(p1Subjective)
    await writeSubjectiveAndSave(page, p2Subjective)
    await expect
      .poll(async () => (await recordsOf(page, p2.encounterId)).myDrafts.map((d) => d.subjective), { message: 'P2 で書いた記録が P2 の受付の下書きに入っていない' })
      .toContain(p2Subjective)
    const p1Records = await recordsOf(page, p1.encounterId)
    expect(p1Records.finalizedVersions, 'P1 の受付に確定した記録ができた').toHaveLength(0)
    expect(p1Records.myDrafts.map((d) => d.subjective), 'P1 の受付の下書きが書き換わった、または増えた').toEqual([p1Subjective])
    expect(String((await apiOk(page, 'GET', `/api/encounters/${p1.encounterId}`)).status)).toBe('in_examination')
    await staysAbsent(page, leaks, p1Fields)
  })
}

// ───────────────────────── HZ-006・UI-3-7・UI-6-1：止めずに切り替えたとき・読み込み中に、前の患者の中身が残らない ─────────────────────────

test('#666 HZ-006・UI-3-7・UI-6-1：P1 の予診と記録の下書きを出した診察画面から P2 に切り替えると、止めずに切り替えたときも、P2 の区画の読みを止めている読み込み中も、参照の面・記録の面・指示の面に P1 の中身が残らない', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.wide)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  // 同じ読み・同じ氏名の P1・P2（氏名だけでは見分けられない）
  const p1 = await prepareVisit(page, '試験 次郎', '1976-05-10', kana)
  const p2 = await prepareVisit(page, '試験 次郎', '1976-05-11', kana)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const tag = crypto.randomUUID().slice(0, 8)
  const p1Interview = `試験の聞き取り：P1 だけの予診 ${tag}`
  const p1Cause = `架空薬剤P1（試験 ${tag}）`
  const p1Subjective = `試験の訴え：P1 だけの下書き ${tag}`
  const p1Objective = `試験の所見：P1 だけの下書き ${tag}`
  const p2Interview = `試験の聞き取り：P2 の予診 ${tag}`
  await recordPreinterview(page, p1, p1Interview)
  await recordDrugAllergy(page, p1.patientId, p1Cause)
  await prepareSoapDraft(page, p1, p1Subjective, p1Objective)
  await recordPreinterview(page, p2, p2Interview)

  /** P1 の診察画面を開き、P1 の予診（参照の面）と下書き（記録の面）が出ていることを確かめる。 */
  const openP1AndSeeItsContents = async () => {
    await openExam(page, p1)
    await expect(refPane(page).getByText(p1Interview)).toBeVisible()
    await expect(recordPane(page).getByLabel(soapLabels[0])).toHaveValue(p1Subjective)
    await expect(recordPane(page).getByLabel(soapLabels[1])).toHaveValue(p1Objective)
    await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
    await expect(ordersPane(page).getByText(/アレルギー[：:]\s*あり/)).toBeVisible()
  }
  const leaks = [
    page.getByText(p1Interview),
    page.getByText(p1Cause),
    page.getByText(p1Subjective),
    page.getByText(p1Objective),
    examHeading(page, p1.number),
    page.getByRole('main').getByText(new RegExp(`患者ID\\s*${p1.number}`)),
    band2(page).getByText(p1.number),
    band2(page).getByText(/アレルギー[：:]\s*あり/),
    ordersPane(page).getByText(/アレルギー[：:]\s*あり/),
  ]
  const p1Fields = [p1Subjective, p1Objective]

  // 1. 止めずに切り替える（UI-3-7・HZ-006）
  await openP1AndSeeItsContents()
  await openExam(page, p2)
  await expect(refPane(page).getByText(p2Interview)).toBeVisible()
  await staysAbsent(page, leaks, p1Fields)
  await expect(refPane(page).getByText(p1Interview)).toHaveCount(0)

  // 2. P2 の区画の読み（受付・予診・記録・アレルギーなど）を止めて切り替え、読み込み中の間を見る（UI-6-1）
  await openP1AndSeeItsContents()
  const held: Route[] = []
  const holder = async (route: Route) => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    const p2Patient = path === `/api/patients/${p2.patientId}`
    if (request.method() === 'GET' && !p2Patient && (path.includes(p2.patientId) || path.includes(p2.encounterId))) {
      held.push(route)
      return
    }
    return route.fallback()
  }
  await page.route('**/api/**', holder)
  await openExamWithoutHeading(page, p2)
  await expect.poll(() => held.length, { message: 'P2 の区画の読みが止まっていない' }).toBeGreaterThanOrEqual(2)
  // 読み込み中：帯2は P2。どの面にも P1 の予診・下書き・アレルギーの文、P1 の見出しが残っていない
  await staysAbsent(page, leaks, p1Fields)
  await expect(refPane(page).getByText(p2Interview)).toHaveCount(0)

  // 止めた応答を届けると、P2 の中身が出て、P1 の中身はやはり出ない
  await page.unroute('**/api/**', holder)
  for (const route of held.splice(0)) {
    try {
      await route.continue()
    } catch {
      continue // 画面が取り消した要求
    }
  }
  await expect(examHeading(page, p2.number)).toBeVisible()
  await expect(refPane(page).getByText(p2Interview)).toBeVisible()
  await staysAbsent(page, leaks, p1Fields)
})

// ───────────────────────── #732 のセキュリティの推奨1：医事職員に過去の記録の中身が返らない ─────────────────────────

test('#666・#732 セキュリティの推奨1・REQ-701：医事職員は、束ねた読み出しを含め、過去の記録の中身を読めない（記録の履歴・受付の記録の一覧とも 403 で、本文に記録の文字が入らない）', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 記子', '1968-08-08')
  await logout(page)

  // 医師が記録を書いて確定する（画面で）
  await loginByScreen(page, 'dev-doctor')
  const secret = `試験の訴え：医事職員に見えてはいけない文 ${crypto.randomUUID().slice(0, 8)}`
  await openExam(page, visit)
  await startExamination(page)
  await page.getByLabel(soapLabels[0]).fill(secret)
  await page.getByLabel(soapLabels[1]).fill('試験の所見')
  await page.getByLabel(soapLabels[2]).fill('試験の評価')
  await page.getByLabel(soapLabels[3]).fill('試験の計画')
  const saveButton = page.getByRole('button', { name: '下書きを保存する' })
  await expect(async () => {
    if (await saveButton.isEnabled()) await saveButton.click({ timeout: 1000 })
    await expect(page.getByText(/保存しました/).first()).toBeVisible({ timeout: 2000 })
  }).toPass({ timeout: 30000 })
  await page.evaluate(() => {
    const b = [...document.querySelectorAll('button')].find((x) => (x.textContent ?? '').trim() === '内容を確かめて確定する' && x.closest('[aria-label="今回の指示"]') === null)
    ;(b as HTMLButtonElement | undefined)?.click()
  })
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toBeVisible()
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(dialog).toHaveCount(0)
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  for (const path of [`/api/record-history/${visit.patientId}`, `/api/encounters/${visit.encounterId}/records`]) {
    const r = await api(page, 'GET', path)
    expect(r.status, `${path} が医事職員に許されている`).toBe(403)
    expect(r.text).not.toContain(secret)
  }
})

// ───────────────────────── V-07・#724 の画面の推奨1：処方8行の確定の確かめ（1366×768） ─────────────────────────

type Drug = { name: string; code: string; releaseId: string }

test('#666 V-07・#724 画面の推奨1：1366×768 で処方8行の確定の確かめを開くと、対象の患者（氏名・患者ID）と［確定する］［やめる］がスクロールせずに見え、8行すべてが窓の中で読める', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 八子', '1957-08-18')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const drugsBody = (await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')) as unknown
  const drugList = (Array.isArray(drugsBody) ? drugsBody : ((drugsBody as Json).items as unknown[])) as (Drug & { units: { code: string }[] })[]
  // 開発の種の架空のマスタ（2026.12.2）で使える錠の薬は5つしかない。8行は錠の薬を繰り返して作り、各行は行の番号と薬で見分ける
  const tablets = drugList.filter((d) => d.units.some((u) => u.code === 'tablet'))
  expect(tablets.length, '架空のマスタに使える錠の薬がない').toBeGreaterThan(0)
  const drugs = Array.from({ length: 8 }, (_, i) => tablets[i % tablets.length]!)
  const usagesBody = (await apiOk(page, 'GET', '/api/order-masters/usages')) as unknown
  const usages = (Array.isArray(usagesBody) ? usagesBody : ((usagesBody as Json).items as unknown[])) as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]
  const usage = usages.find((u) => u.durationKind === 'days' && (u.timesPerDay ?? 0) >= 1)!
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  await apiOk(page, 'PUT', `/api/prescriptions/${String(created.prescriptionId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: created.revision, dispensing: 'outside',
    lines: drugs.map((d, i) => ({
      lineNo: i + 1, drugReleaseId: d.releaseId, drugCode: d.code,
      dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
      usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
    })),
  })

  await openExam(page, visit)
  await startExamination(page)
  await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
  await ordersPane(page).getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '処方を確定する' })
  await expect(dialog).toBeVisible()
  await expect(dialog.getByText(new RegExp(`患者ID\\s*${visit.number}`)).first()).toBeInViewport()
  await expect(dialog.getByText(visit.name).first()).toBeInViewport()
  await expect(dialog.getByRole('button', { name: '確定する', exact: true })).toBeInViewport()
  await expect(dialog.getByRole('button', { name: 'やめる' })).toBeInViewport()
  // 8行すべてが窓の中にあり、内容の区画をスクロールすれば読める（患者と操作は留まる）
  await expect(dialog.getByRole('row').filter({ hasText: /（ZX[0-9A-Z]+）/ })).toHaveCount(8)
  for (const [i, d] of drugs.entries()) {
    const row = dialog
      .getByRole('row')
      .filter({ has: page.getByRole('cell', { name: String(i + 1), exact: true }) })
      .filter({ hasText: `${d.name}（${d.code}）` })
    await expect(row).toHaveCount(1)
    await row.scrollIntoViewIfNeeded()
    await expect(row).toBeInViewport()
    await expect(dialog.getByRole('button', { name: '確定する', exact: true })).toBeInViewport()
    await expect(dialog.getByText(new RegExp(`患者ID\\s*${visit.number}`)).first()).toBeInViewport()
  }
  await expectPageDoesNotScroll(page)
})

// ───────────────────────── PR #779 の画面の確認の必須1〜3（実装の担当が足した試験） ─────────────────────────

/** 準備（API。医師で）：処方の下書き（錠の薬 lines 行）を1件作る。 */
async function prepareRxDraft(page: Page, visit: Visit, lines: number): Promise<void> {
  const drugsBody = (await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')) as unknown
  const drugList = (Array.isArray(drugsBody) ? drugsBody : ((drugsBody as Json).items as unknown[])) as (Drug & { units: { code: string }[] })[]
  const tablets = drugList.filter((d) => d.units.some((u) => u.code === 'tablet'))
  expect(tablets.length, '架空のマスタに使える錠の薬がない').toBeGreaterThan(0)
  const usagesBody = (await apiOk(page, 'GET', '/api/order-masters/usages')) as unknown
  const usages = (Array.isArray(usagesBody) ? usagesBody : ((usagesBody as Json).items as unknown[])) as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]
  const usage = usages.find((u) => u.durationKind === 'days' && (u.timesPerDay ?? 0) >= 1)!
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  await apiOk(page, 'PUT', `/api/prescriptions/${String(created.prescriptionId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: created.revision, dispensing: 'outside',
    lines: Array.from({ length: lines }, (_, i) => {
      const d = tablets[i % tablets.length]!
      return {
        lineNo: i + 1, drugReleaseId: d.releaseId, drugCode: d.code,
        dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
        usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
      }
    }),
  })
}

/**
 * 確定の帯の形（UI-2-6・VD-4-2・P-11）：記録の［内容を確かめて確定する］が帯の右端にあり、［下書きを保存する］と同じ段（帯が2段に折れていない）で、
 * 2つの間が 24px 以上空いている。帯の高さも返す（状態で変わらないことを呼ぶ側で比べる）。
 */
async function confirmBarShape(page: Page): Promise<{ ok: boolean; detail: string; barHeight: number }> {
  return page.evaluate(() => {
    const bar = [...document.querySelectorAll('footer')].find((f) => f.textContent?.includes('下書きを保存する'))
    if (bar === undefined) return { ok: false, detail: '確定の帯がない', barHeight: 0 }
    const buttons = [...bar.querySelectorAll('button')]
    const finalize = buttons.find((b) => (b.textContent ?? '').trim() === '内容を確かめて確定する')
    const save = buttons.find((b) => (b.textContent ?? '').trim() === '下書きを保存する')
    if (finalize === undefined || save === undefined) return { ok: false, detail: '確定・保存のボタンが帯にない', barHeight: 0 }
    const b = bar.getBoundingClientRect()
    const f = finalize.getBoundingClientRect()
    const s = save.getBoundingClientRect()
    const right = b.right - parseFloat(getComputedStyle(bar).paddingRight) - f.right
    const sameRow = Math.abs(f.top + f.height / 2 - (s.top + s.height / 2)) < 4
    const gap = f.left - s.right
    const ok = right <= 1 && sameRow && gap >= 24
    return { ok, detail: `確定の右の空き=${right.toFixed(1)}px、保存と同じ段=${sameRow}、保存と確定の間=${gap.toFixed(0)}px、帯の高さ=${b.height.toFixed(1)}px`, barHeight: b.height }
  })
}

for (const size of [sizes.small, sizes.standard]) {
  test(`#666 PR #779 画面の必須2・V-02・UI-2-6：${size.width}×${size.height} で処方の下書きがあるとき、確定の帯は2段に折れず、確定は右端に留まり、SOAP の4欄が下限の行数だけ見える`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, '試験 帯美', '1962-05-05')
    await logout(page)

    await loginByScreen(page, 'dev-doctor')
    await prepareRxDraft(page, visit, 1)
    await openExam(page, visit)
    await startExamination(page)
    // 確定できない理由の文が出ている（処方の下書きがある）状態で数える
    await expect(page.locator('footer').getByText('先に、処方 1 の下書きを確定か破棄してください', { exact: true })).toBeVisible()
    await expectPageDoesNotScroll(page)
    await expectSoapFieldsVisible(page, size, '処方の下書きがあり、診察を始めた直後')
    const atStart = await confirmBarShape(page)
    expect(atStart.ok, `診察を始めた直後：${atStart.detail}`).toBe(true)

    // S に書いて保存した後（［下書きを破棄する］も帯に並ぶ）
    // 処方の面にも同じ名前の［下書きを保存する］があるので、確定の帯の中のボタンを押す
    await recordPane(page).getByLabel(soapLabels[0]).fill(`試験の訴え：処方の下書きあり ${crypto.randomUUID().slice(0, 8)}`)
    const barSave = page.locator('footer').getByRole('button', { name: '下書きを保存する' })
    await expect(async () => {
      if (await barSave.isEnabled()) await barSave.click({ timeout: 1000 })
      await expect(barSave).toBeDisabled({ timeout: 2000 })
    }).toPass({ timeout: 30000 })
    await expect(page.locator('footer').getByRole('button', { name: '下書きを破棄する' })).toBeVisible()
    await expectPageDoesNotScroll(page)
    await expectSoapFieldsVisible(page, size, '処方の下書きがあり、S を保存した後')
    const afterSave = await confirmBarShape(page)
    expect(afterSave.ok, `S を保存した後：${afterSave.detail}`).toBe(true)

    // 処方の下書きを破棄して理由の文が消えても、帯の高さと確定の位置は変わらない（P-11）
    const rx = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/prescriptions`)
    for (const d of (rx.myDrafts ?? []) as { prescriptionId: string; revision: number }[]) {
      await apiOk(page, 'POST', `/api/prescriptions/${d.prescriptionId}/discard`, { patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: d.revision, versionNumber: 1, attemptNumber: 1 })
    }
    // 受付一覧から開き直す（処方の一覧を読み直す）
    await openExam(page, visit)
    await expect(page.locator('footer').getByRole('button', { name: '下書きを破棄する' })).toBeVisible()
    await expect(page.locator('footer').getByText(/処方の下書きが/)).toHaveCount(0)
    const noDraft = await confirmBarShape(page)
    expect(noDraft.ok, `処方の下書きがないとき：${noDraft.detail}`).toBe(true)
    expect(Math.abs(noDraft.barHeight - afterSave.barHeight), `理由の文の有無で帯の高さが変わる（${afterSave.barHeight} → ${noDraft.barHeight}）`).toBeLessThanOrEqual(1)
  })
}

/** 準備（流れの外。API。ログインしている医師で）：その受付に検査の指示の下書きを1件作る（架空の検査マスタの血液の検査を1つ）。 */
async function prepareLabDraft(page: Page, visit: Visit): Promise<void> {
  const items = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string; specimen: string }[]
  const t = items.find((x) => x.specimen === 'blood')
  expect(t, '架空の検査マスタに血液の検査がない').toBeDefined()
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  await apiOk(page, 'PUT', `/api/lab-orders/${String(created.labOrderId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: created.revision, timing: 'same_day', destination: 'inside',
    items: [{ itemNo: 1, testReleaseId: t!.releaseId, testCode: t!.code }],
  })
}

/**
 * 確定の帯の理由の文が2行（帯の最小の高さ）に収まり、理由の文を隠しても帯の高さが変わらないか（P-11）。
 * 理由の文の有無で比べるため、その場で理由の文を一時的に隠して測り、すぐ戻す。
 */
async function reasonFitsBar(page: Page): Promise<{ ok: boolean; detail: string }> {
  return page.evaluate(() => {
    const bar = [...document.querySelectorAll('footer')].find((f) => f.textContent?.includes('下書きを保存する'))
    if (bar === undefined) return { ok: false, detail: '確定の帯がない' }
    // 理由の文は、見た目のクラスでなく中身で探す（この試験の場面の理由は、いつも「…確定か破棄してください」。#821）
    const hints = [...bar.querySelectorAll<HTMLElement>('span')].filter((s) => s.childElementCount === 0 && /確定か破棄してください/.test(s.textContent))
    if (hints.length === 0) return { ok: false, detail: '確定の帯に理由の文がない' }
    const withReason = bar.getBoundingClientRect().height
    const lines = hints.map((h) => h.getBoundingClientRect().height / parseFloat(getComputedStyle(h).lineHeight))
    for (const h of hints) h.style.display = 'none'
    const withoutReason = bar.getBoundingClientRect().height
    for (const h of hints) h.style.display = ''
    const ok = hints.length === 1 && lines.every((l) => l <= 2.05) && Math.abs(withReason - withoutReason) <= 1
    return { ok, detail: `理由の文の数=${hints.length}、行数=${lines.map((l) => l.toFixed(2)).join('・')}、帯の高さ=${withReason.toFixed(1)}px（理由の文なし ${withoutReason.toFixed(1)}px）` }
  })
}

for (const size of [sizes.small, sizes.standard]) {
  test(`#666 PR #779 画面の再確認の必須1・V-02・P-11：${size.width}×${size.height} で処方の下書きと検査の指示の下書き（他の医師の分を含む）が両方あっても、理由の文は1つで帯の高さが変わらず、SOAP の4欄が下限の行数だけ見える`, async ({ page }) => {
    test.setTimeout(240000)
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page, '試験 帯両', '1963-06-06')
    await logout(page)

    // 医師B（別の医師）の検査の指示の下書き
    await loginByScreen(page, 'dev-doctor-b', { exact: true })
    await prepareLabDraft(page, visit)
    await logout(page)

    // 医師A：処方の下書き1件と、自分の検査の指示の下書き1件
    await loginByScreen(page, 'dev-doctor')
    await prepareRxDraft(page, visit, 1)
    await prepareLabDraft(page, visit)
    await openExam(page, visit)
    await startExamination(page)
    const reason = page.locator('footer').getByText('先に、処方 1・検査 2 の下書きを確定か破棄してください', { exact: true })
    await expect(reason).toBeVisible()
    // 面を開くボタンは1つだけで、最初に下書きのある面（処方）を開く（lab-orders-and-nutrition-requests.md 14.6。#752）
    await expect(page.locator('footer').getByRole('button', { name: /の面を開く$/ })).toHaveText(['処方の面を開く'])
    await expectPageDoesNotScroll(page)
    const linesAtStart = await expectSoapFieldsVisible(page, size, '処方と検査の下書きがあり、診察を始めた直後')
    const atStart = await confirmBarShape(page)
    expect(atStart.ok, `診察を始めた直後：${atStart.detail}`).toBe(true)
    const fitsAtStart = await reasonFitsBar(page)
    expect(fitsAtStart.ok, `診察を始めた直後：${fitsAtStart.detail}`).toBe(true)
    // 計測の値を試験の結果に残す（PR の本文に書く値。画面の確認で測った値と比べられるように）
    test.info().annotations.push({ type: `計測 ${size.width}×${size.height} 診察を始めた直後`, description: `${linesAtStart}。${atStart.detail}。${fitsAtStart.detail}` })

    // S に書いて保存した後（［下書きを破棄する］・保存の状態の文も帯に並び、理由の文の幅が狭くなる）
    await recordPane(page).getByLabel(soapLabels[0]).fill(`試験の訴え：処方と検査の下書きあり ${crypto.randomUUID().slice(0, 8)}`)
    const barSave = page.locator('footer').getByRole('button', { name: '下書きを保存する' })
    await expect(async () => {
      if (await barSave.isEnabled()) await barSave.click({ timeout: 1000 })
      await expect(barSave).toBeDisabled({ timeout: 2000 })
    }).toPass({ timeout: 30000 })
    await expect(page.locator('footer').getByRole('button', { name: '下書きを破棄する' })).toBeVisible()
    await expect(reason).toBeVisible()
    await expectPageDoesNotScroll(page)
    const linesAfterSave = await expectSoapFieldsVisible(page, size, '処方と検査の下書きがあり、S を保存した後')
    const afterSave = await confirmBarShape(page)
    expect(afterSave.ok, `S を保存した後：${afterSave.detail}`).toBe(true)
    const fitsAfterSave = await reasonFitsBar(page)
    expect(fitsAfterSave.ok, `S を保存した後：${fitsAfterSave.detail}`).toBe(true)
    test.info().annotations.push({ type: `計測 ${size.width}×${size.height} S を保存した後`, description: `${linesAfterSave}。${afterSave.detail}。${fitsAfterSave.detail}` })

    // 処方の下書きを破棄し、検査の下書き（自分の・医師Bの）だけが残る状態でも同じ（［検査の面を開く］・［下書きを破棄する］が並ぶ）
    const rx = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/prescriptions`)
    for (const d of (rx.myDrafts ?? []) as { prescriptionId: string; revision: number }[]) {
      await apiOk(page, 'POST', `/api/prescriptions/${d.prescriptionId}/discard`, { patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: d.revision, versionNumber: 1, attemptNumber: 1 })
    }
    await openExam(page, visit)
    await expect(page.locator('footer').getByText('先に、検査 2 の下書きを確定か破棄してください', { exact: true })).toBeVisible()
    await expect(page.locator('footer').getByRole('button', { name: '下書きを破棄する' })).toBeVisible()
    await expectPageDoesNotScroll(page)
    const linesLabOnly = await expectSoapFieldsVisible(page, size, '検査の下書きだけがあり、S を保存した後')
    const labOnly = await confirmBarShape(page)
    expect(labOnly.ok, `検査の下書きだけのとき：${labOnly.detail}`).toBe(true)
    const fitsLabOnly = await reasonFitsBar(page)
    expect(fitsLabOnly.ok, `検査の下書きだけのとき：${fitsLabOnly.detail}`).toBe(true)
    expect(Math.abs(labOnly.barHeight - afterSave.barHeight), `理由の文で帯の高さが変わる（${afterSave.barHeight} → ${labOnly.barHeight}）`).toBeLessThanOrEqual(1)
    test.info().annotations.push({ type: `計測 ${size.width}×${size.height} 検査の下書きだけ`, description: `${linesLabOnly}。${labOnly.detail}。${fitsLabOnly.detail}` })
    console.log(test.info().annotations.map((a) => `${a.type}：${a.description ?? ''}`).join('\n'))
  })
}

/** 要素の印の形（枠の線の種類・太さ・色、文字の色・太さ、地の色）。 */
async function markShape(locator: Locator): Promise<string> {
  return locator.evaluate((el) => {
    const s = getComputedStyle(el)
    return [s.borderTopStyle, s.borderTopWidth, s.borderTopColor, s.color, s.fontWeight, s.backgroundColor].join(' / ')
  })
}

test('#666 PR #779 画面の必須1・HZ-408・HZ-401・VD-5-5：処方の面の先頭のアレルギーの文は、未確認・あり・なし（確認済み）・読み込めなかったのどれでも、帯2の印と同じ形で出て、状態ごとに形が違う', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 印子', '1964-06-06')
  const noneVisit = await prepareVisit(page, '試験 無子', '1965-07-07')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const shapes: Record<string, string> = {}
  const compare = async (state: string, pattern: RegExp) => {
    await orderTabs(page).getByRole('tab', { name: /^処方/ }).click()
    const bandText = band2(page).getByText(pattern)
    await expect(bandText).toBeVisible()
    const text = (await bandText.innerText()).trim()
    const paneLine = ordersPane(page).getByText(text, { exact: true })
    await expect(paneLine).toBeVisible()
    const band = await markShape(bandText)
    const pane = await markShape(paneLine)
    expect(pane, `${state}：処方の面の先頭の文の形が帯2と違う`).toBe(band)
    shapes[state] = band
  }

  // 未確認（新しい患者）
  await openExam(page, visit)
  await startExamination(page)
  await compare('未確認', /^アレルギー[：:]\s*未確認/)
  // あり（API で記録を足し、処方のタブに移り直して読み直す）
  await recordDrugAllergy(page, visit.patientId, '架空抗菌薬M（試験）')
  await orderTabs(page).getByRole('tab', { name: /^検査(（|$)/ }).click()
  await compare('あり', /^アレルギー[：:]\s*あり/)
  // なし（確認済み）
  for (const category of ['drug', 'food', 'other']) {
    await apiOk(page, 'POST', `/api/patients/${noneVisit.patientId}/allergies/categories/${category}/none-confirmations`, { patientId: noneVisit.patientId, expectedStateEventId: null, source: 'self_report' })
  }
  await openExam(page, noneVisit)
  await compare('なし', /^アレルギー[：:]\s*なし/)
  // 読み込めなかった
  await page.route('**/api/**', async (route: Route) => {
    const path = new URL(route.request().url()).pathname
    if (route.request().method() === 'GET' && path.startsWith(`/api/patients/${visit.patientId}/allergies`)) return route.fulfill({ status: 500, body: '' })
    return route.fallback()
  })
  await openExam(page, visit)
  await compare('読み込めなかった', /^アレルギー[：:]\s*読み込めなかった/)

  // 状態ごとに形が違う（毎回同じ赤い枠にしない。HZ-401）
  expect(new Set(Object.values(shapes)).size, `状態ごとの形が分かれていない：${JSON.stringify(shapes)}`).toBe(4)
})

test('#666 PR #779 画面の必須3・3.3・HZ-113：左の列の受付の見出しは「本日 HH:MM の受付」で、開いた受付の受付時刻が出る。基本情報の画面に移っても同じ見出しが残る', async ({ page }) => {
  test.setTimeout(180000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 時子', '1966-08-08')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const encounter = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)
  const time = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date(String(encounter.acceptedAt)))
  await openExam(page, visit)
  await expect(nav(page).getByText(`本日 ${time} の受付`, { exact: true })).toBeVisible()
  await expect(nav(page).getByText('この受付', { exact: true })).toHaveCount(0)
  await nav(page).getByRole('button', { name: '基本情報' }).click()
  await expect(nav(page).getByText(`本日 ${time} の受付`, { exact: true })).toBeVisible()
  await expect(nav(page).getByRole('button', { name: '診察' })).toBeVisible()
})

// ───────────────────────── #966：帯2が3段になる患者でも、帯が左の列と本体を覆わない（通し点検 #957 の A-2） ─────────────────────────
//
// #966（リスクA。患者を見分ける帯の置き方・高さの決め方を変える）の受入テスト。
// 【実装前の受入テスト】テスト担当が実装より先に、実装者とは独立に書いた（docs/process/workflow.md の「リスクAの実装前の確かめ」）。
// 根拠：#966 の受入条件と【画面の設計】のコメント（2.1・2.2・2.3・4節・6節の確かめの表）、docs/specs/experience-design.md 3.1・7節 V-01、
//       docs/specs/ui-guidelines.md の UI-2-1・UI-2-7・UI-3-1・UI-3-3・UI-3-6。
// 確かめる患者（6節の「確かめる状態」）：氏名 全角14字・カナ 全角22字（どちらも姓と名の間の空白を除いて数える）、性別 男、
//   同じ読みの患者あり、薬のアレルギーあり、同一人物の疑い 3人（帯2には2人と「ほか 1 人」）。値はすべて架空。
// 帯2の下端と比べる相手は、領域でなく項目ごとの boundingBox()（6節。toBeInViewport() で代えない。PR #779・#872 の教訓）：
//   左の列の「業務」の組の見出しと最初の項目、本体の見出しの行（X は診察の見出しの行、C は基本情報の見出し）、SOAP の最初の欄（S）。
//   重なりの向きによらず見つけるため、項目の上の端に実際に描かれているもの（document.elementFromPoint）がその項目か、も確かめる。
// 【まだ確かめていないこと】3段のときの読みやすさ（組の切れ目、氏名が目立つか）と、切り替えの直後に押す位置が動いて困らないかは、
//   画面の確認で見る（6節の最後の行。数で決められない）。窓を開いたときに窓が帯2の下に出ることは、この節では確かめない（4節。今の器のまま）。

/** 氏名 全角14字（空白を除く）。帯2の氏名は大きく太い字なので、1段目を最も押し出す。 */
const longPatientName = '試験　長谷川原太郎左衛門之助輔'
/** カナの後ろの14字。「カクウ」3字と毎回ちがう5字と合わせて、全角22字（空白を除く）。 */
const longKanaTail = 'ナガイナマエノタロウザエモン'

function longKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ　${given}${longKanaTail}`
}

/** 空白を除いた字の数。 */
function charsWithoutSpaces(text: string): number {
  return [...text.replace(/[\s　]/g, '')].length
}

type Registered = { patientId: string; number: string }
type LongVisit = Visit & { birthDate: string; linkedNumbers: string[] }

/** 準備（API。医事職員で）：架空の患者を登録する。同じ読みの候補が出たら、別人として登録する。 */
async function registerPatient(page: Page, name: string, kana: string, birthDate: string, sex: 'male' | 'female'): Promise<Registered> {
  const body = { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex, postalCode: null, address: null, phone: null }
  const first = await api(page, 'POST', '/api/patients', body)
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', { ...body, requestId: crypto.randomUUID(), duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates } })
  } else {
    expect(first.status, 'POST /api/patients').toBeLessThan(400)
  }
  return { patientId: String(patient.patientId), number: String(patient.patientNumber).padStart(7, '0') }
}

/**
 * 準備（API。医事職員で）：帯2が最も高くなる患者（6節の「確かめる状態」）と、担当医 dev-doctor の受付を作る。
 * 同じ読みの患者を1人、同一人物の疑いの相手を3人つくる（受付を作った後に印を付ける。印のある患者の受付は確かめの印が要るため）。
 * 薬のアレルギーは医師でないと入れられないので、呼ぶ側が医師で入れる（recordDrugAllergy）。
 */
async function prepareLongVisit(page: Page): Promise<LongVisit> {
  const kana = longKana()
  const birthDate = '1958-03-14'
  expect(charsWithoutSpaces(longPatientName), '試験の氏名が14字でない').toBe(14)
  expect(charsWithoutSpaces(kana), '試験のカナが22字でない').toBe(22)
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await registerPatient(page, longPatientName, kana, birthDate, 'male')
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
  // 同じ読みの患者（生年月日だけ違う）
  await registerPatient(page, longPatientName, kana, '1958-03-15', 'male')
  // 同一人物の疑い 3人（帯2には2人と「ほか 1 人」）
  const linkedNumbers: string[] = []
  for (const [i, name] of ['試験　一郎', '試験　二郎', '試験　三郎'].entries()) {
    const other = await registerPatient(page, name, uniqueKana(), `1960-01-0${i + 1}`, 'male')
    await apiOk(page, 'POST', `/api/patients/${patient.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
    linkedNumbers.push(other.number)
  }
  return { kana, name: longPatientName, number: patient.number, patientId: patient.patientId, encounterId: String(encounter.encounterId), birthDate, linkedNumbers }
}

type Box = { x: number; y: number; width: number; height: number }

async function boxOf(locator: Locator, what: string): Promise<Box> {
  await expect(locator, `${what}が見えない`).toBeVisible()
  const box = await locator.boundingBox()
  expect(box, `${what}の位置が取れない`).not.toBeNull()
  return box!
}

/**
 * 要素の上の端の近く（上から2px）か中ほどに実際に描かれているものが、その要素の中のものか。違えば、何が上に描かれているかの文を返す。
 * 帯が本体の上に重なる（帯が上）ときも、本体が帯の上に重なる（帯の項目が隠れる）ときも見つける。
 */
async function drawnOnTop(locator: Locator, where: 'top' | 'center'): Promise<string | null> {
  return locator.evaluate((el, at) => {
    const r = el.getBoundingClientRect()
    const x = r.left + Math.min(r.width / 2, 40)
    const y = at === 'top' ? r.top + 2 : r.top + r.height / 2
    const hit = document.elementFromPoint(x, y)
    if (hit === null) return `(${x.toFixed(0)}, ${y.toFixed(0)}) に何も描かれていない（画面の外）`
    if (el === hit || el.contains(hit)) return null
    const owner = hit.closest('[aria-label], header, nav, main')
    const name = owner === null ? '' : `（${owner.getAttribute('aria-label') ?? owner.tagName.toLowerCase()} の中）`
    return `(${x.toFixed(0)}, ${y.toFixed(0)}) に ${hit.tagName.toLowerCase()}${name} が描かれている`
  }, where)
}

/**
 * 6節の1行目と UI-2-7：帯2の下端が、渡した項目（左の列・本体の項目）それぞれの上端より上にあり、項目の上の端に帯が描かれていない。
 * 帯1＋帯2の高さが画面の高さの4分の1以下。測った値を返す（PR本文と試験の記録に残す）。
 */
async function expectBandsClearOf(page: Page, when: string, targetsToMeasure: [string, Locator][] | Promise<[string, Locator][]>): Promise<{ band2Height: number; bandsHeight: number }> {
  const targets = await targetsToMeasure
  const viewport = page.viewportSize()!
  const banner = await boxOf(band1(page), `${when}：帯1・帯2（banner）`)
  const b2 = await boxOf(band2(page), `${when}：帯2`)
  const bottom = b2.y + b2.height
  for (const [what, locator] of targets) {
    const box = await boxOf(locator, `${when}：${what}`)
    expect(box.y, `${when}：帯2の下端（${bottom.toFixed(1)}px）が、${what}の上端（${box.y.toFixed(1)}px）より下にある（帯が覆う）`).toBeGreaterThanOrEqual(bottom - 0.5)
    expect(await drawnOnTop(locator, 'top'), `${when}：${what}の上の端に、別のものが描かれている`).toBeNull()
  }
  const bandsHeight = bottom - banner.y
  expect(bandsHeight, `${when}：帯1＋帯2の高さ ${bandsHeight.toFixed(1)}px が、画面の高さ ${viewport.height}px の4分の1を超える（UI-2-7）`).toBeLessThanOrEqual(viewport.height / 4)
  return { band2Height: b2.height, bandsHeight }
}

/**
 * 6節の2行目：帯2の識別の5項目（患者ID・カナ・氏名・生年月日と年齢の文・性別）と印の行が、すべて帯2の領域の中にあり、どれも省略・切り取りされない。
 * 項目名と値の組が別の段に分かれない（項目名の中ほどの高さが、値の上端と下端の間にある。2.2）。値は開いた患者の値で探す（氏名・カナは完全一致）。
 */
async function expectIdentityInsideBand2(page: Page, visit: LongVisit, when: string): Promise<void> {
  const b = band2(page)
  const b2 = await boxOf(b, `${when}：帯2`)
  const top = b2.y - 0.5
  const bottom = b2.y + b2.height + 0.5
  const width = page.viewportSize()!.width
  const inside = async (what: string, locator: Locator): Promise<Box> => {
    const box = await boxOf(locator, `${when}：帯2の${what}`)
    expect(
      box.y >= top && box.y + box.height <= bottom,
      `${when}：帯2の${what}（${box.y.toFixed(1)}〜${(box.y + box.height).toFixed(1)}px）が帯2の領域（${top.toFixed(1)}〜${bottom.toFixed(1)}px）の外にある`,
    ).toBe(true)
    expect(box.x + box.width, `${when}：帯2の${what}が画面の右の外にはみ出る`).toBeLessThanOrEqual(width + 0.5)
    expect(await drawnOnTop(locator, 'center'), `${when}：帯2の${what}の上に、別のものが描かれている`).toBeNull()
    return box
  }
  const pairs: [string, Locator, Locator][] = [
    ['患者ID', b.getByText('患者ID', { exact: true }), b.getByText(visit.number, { exact: true })],
    ['カナ', b.getByText('カナ', { exact: true }), b.getByText(visit.kana, { exact: true })],
    ['氏名', b.getByText('氏名', { exact: true }), b.getByText(visit.name, { exact: true })],
    ['生年月日', b.getByText('生年月日', { exact: true }), b.getByText(new RegExp(`^${visit.birthDate.replaceAll('-', '/')}（満\\d+歳）$`))],
    ['性別', b.getByText('性別', { exact: true }), b.getByText('男', { exact: true })],
  ]
  for (const [what, label, value] of pairs) {
    const l = await inside(`${what}の項目名`, label)
    const v = await inside(`${what}の値`, value)
    const middle = l.y + l.height / 2
    expect(
      middle >= v.y && middle <= v.y + v.height,
      `${when}：帯2の「${what}」の項目名と値が別の段に分かれている（項目名の中ほど ${middle.toFixed(1)}px、値 ${v.y.toFixed(1)}〜${(v.y + v.height).toFixed(1)}px）`,
    ).toBe(true)
    const cut = await value.evaluate((el) => {
      const s = getComputedStyle(el)
      if (s.textOverflow === 'ellipsis') return '省略記号の形（text-overflow: ellipsis）になっている'
      if (s.webkitLineClamp !== '' && s.webkitLineClamp !== 'none') return `行数で切り取る形（line-clamp: ${s.webkitLineClamp}）になっている`
      if (el.scrollWidth > el.clientWidth + 1) return `横が切れている（中身 ${el.scrollWidth}px、見える幅 ${el.clientWidth}px）`
      if (el.scrollHeight > el.clientHeight + 1) return `縦が切れている（中身 ${el.scrollHeight}px、見える高さ ${el.clientHeight}px）`
      return null
    })
    expect(cut, `${when}：帯2の「${what}」の値が省略・切り取りされている`).toBeNull()
  }
  // 印の行：同じ読み、アレルギー、同一人物の疑い 2人と「ほか 1 人」
  await expect(b.getByText(/^同一人物の疑い：/), `${when}：帯2の同一人物の疑いの印が2つでない`).toHaveCount(2)
  await inside('同じ読みの印', b.getByText('同じ読みの患者あり', { exact: true }))
  await inside('アレルギーの印', b.getByText(/^アレルギー[：:]/).first())
  await inside('同一人物の疑いの印（1人目）', b.getByText(/^同一人物の疑い：/).nth(0))
  await inside('同一人物の疑いの印（2人目）', b.getByText(/^同一人物の疑い：/).nth(1))
  await inside('「ほか 1 人」', b.getByRole('button', { name: 'ほか 1 人' }))
}

/** 診察画面の見出しの行（「診察 対象：患者ID …」の見出しを含む行）。 */
const examHeadRow = (page: Page, number: string) => page.locator('header').filter({ has: examHeading(page, number) })
/**
 * 左の列の項目（領域でなく項目ごと。6節）：列の箱と、列の2つの区画（「業務」と、患者を開いていれば「開いている患者」。experience-design.md 3.3.1、#1365）ごとに、区画の箱と、
 * 区画の中で一番上に見えている項目。区画が送られていなければ、最初の項目（患者の組は、その上の見出しも）。
 * 区画はそれぞれ自分の中でスクロールし、開いた画面の項目が見えるように送られる（shell/navScroll.ts）。区画の中のスクロールで隠れた項目を「帯が覆った」と
 * 読まないよう、2つの区画のスクロールが止まるのを待ってから比べる。列と区画の上端（箱の y）は、どちらでも比べる（項目は区画の箱の中で切り取られるので、
 * 箱が帯の下から始まれば、帯はどの項目も覆わない）。「業務」の見出しは読み上げにだけ残り、画面に描かれないので、比べない。
 */
async function navTargets(page: Page): Promise<[string, Locator][]> {
  const list = nav(page)
  const regions = list.getByRole('group')
  const tops = () => regions.evaluateAll((els) => els.map((el) => el.scrollTop))
  let last = ''
  await expect
    .poll(
      async () => {
        const now = (await tops()).join(',')
        const settled = now !== '' && now === last
        last = now
        return settled
      },
      { message: '左の列の区画のスクロールが止まらない', intervals: [300], timeout: 10000 },
    )
    .toBe(true)
  const targets: [string, Locator][] = [['左の列（行き先の列）の箱', list]]
  for (const [i, scrolled] of (await tops()).entries()) {
    const region = regions.nth(i)
    const name = i === 0 ? '「業務」の組' : '「開いている患者」の組'
    targets.push([`左の列の${name}の箱`, region])
    if (scrolled === 0) {
      if (i > 0) targets.push([`左の列の${name}の見出し`, region.getByRole('heading')])
      targets.push([`左の列の${name}の最初の項目`, region.getByRole('button').first()])
      continue
    }
    const index = await region.evaluate((el) => {
      const top = el.getBoundingClientRect().top
      return [...el.querySelectorAll('button')].findIndex((b) => b.getBoundingClientRect().top >= top - 0.5)
    })
    expect(index, `左の列の${name}に見えている項目がない`).toBeGreaterThanOrEqual(0)
    targets.push([`左の列の${name}の一番上に見えている項目（組は ${scrolled}px 送られている）`, region.getByRole('button').nth(index)])
  }
  return targets
}

async function examTargets(page: Page, number: string, withSoap = true): Promise<[string, Locator][]> {
  return [
    ...(await navTargets(page)),
    ['診察の見出しの行', examHeadRow(page, number)],
    ...(withSoap ? ([['SOAP の最初の欄（S）', recordPane(page).getByLabel(soapLabels[0])]] as [string, Locator][]) : []),
  ]
}

function note(text: string): void {
  test.info().annotations.push({ type: '#966 実測', description: text })
}

for (const size of [sizes.small, sizes.standard, sizes.wide]) {
  test(`#966 受入条件1・2・3・V-01（帯2が最も高くなる患者：氏名14字・カナ22字・男・同じ読み・アレルギー・同一人物の疑い3人）・UI-2-7：${size.width}×${size.height} の診察画面（［診察を始める］の後）と基本情報で、帯2の下端が左の列（列の箱と、2つの組それぞれの箱と一番上に見えている項目）・見出しの行・S の欄より上にあり、識別の5項目と印の行が帯2の中に組ごと省略されずに出て、区画をスクロールしても帯は動かずページはスクロールしない`, async ({ page }) => {
    test.setTimeout(240000)
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareLongVisit(page)
    await logout(page)

    await loginByScreen(page, 'dev-doctor')
    await recordDrugAllergy(page, visit.patientId, '架空薬Ｘ（帯2の試験）')
    // 参照の面をスクロールできるだけの予診を入れておく（6節の3行目「本体の区画を最後までスクロールした後」）
    await recordPreinterview(page, visit, Array.from({ length: 40 }, (_, i) => `試験の聞き取り ${i + 1} 行目`).join('\n'))
    await openExam(page, visit)
    await startExamination(page)
    // X：［診察を始める］の後
    await expectPageDoesNotScroll(page)
    const x = await expectBandsClearOf(page, 'X：診察を始めた直後', examTargets(page, visit.number))
    await expectIdentityInsideBand2(page, visit, 'X：診察を始めた直後')
    note(`${size.width}×${size.height} X：帯2 ${x.band2Height.toFixed(1)}px、帯1＋帯2 ${x.bandsHeight.toFixed(1)}px（上限 ${(size.height / 4).toFixed(1)}px）`)

    // 区画（参照の面・記録の面）を最後までスクロールしても、帯1・帯2は動かず、ページはスクロールしない（V-01・UI-2-1）
    const bandBefore = await boxOf(band2(page), '帯2')
    await recordPane(page).getByLabel(soapLabels[0]).fill(Array.from({ length: 60 }, (_, i) => `試験の訴え ${i + 1}`).join('\n'))
    for (const pane of [refPane(page), recordPane(page)]) {
      const box = await boxOf(pane, '区画')
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
      await page.mouse.wheel(0, 5000)
    }
    await page.waitForTimeout(300)
    await expectPageDoesNotScroll(page)
    const bandAfter = await boxOf(band2(page), '帯2')
    expect(Math.abs(bandAfter.y - bandBefore.y), '区画をスクロールすると帯2が動いた').toBeLessThanOrEqual(1)
    await expectBandsClearOf(page, 'X：区画を最後までスクロールした後', examTargets(page, visit.number, false))
    await expectIdentityInsideBand2(page, visit, 'X：区画を最後までスクロールした後')

    // C：同じ患者の基本情報
    await nav(page).getByRole('button', { name: '基本情報' }).click()
    const basicHeading = page.getByRole('heading', { level: 1, name: /^基本情報：/ })
    await expect(basicHeading).toContainText(visit.number)
    await expectPageDoesNotScroll(page)
    const c = await expectBandsClearOf(page, 'C：基本情報', [...(await navTargets(page)), ['基本情報の見出し', basicHeading]])
    await expectIdentityInsideBand2(page, visit, 'C：基本情報')
    note(`${size.width}×${size.height} C：帯2 ${c.band2Height.toFixed(1)}px、帯1＋帯2 ${c.bandsHeight.toFixed(1)}px`)
  })
}

test('#966 受入条件1・V-01（帯2が最も高くなる患者）：診察画面を開いた後に画面の大きさを 1920×1080 → 1366×660 → 1366×768 と変えても、そのたびに帯2の下端が左の列（列の箱と、2つの組それぞれの箱と一番上に見えている項目）・見出しの行・S の欄より上にあり、識別の5項目と印の行が帯2の中にある（撮影集 disease-cancel の 03 は開いた後に大きさを変えて撮った）', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.wide)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareLongVisit(page)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, visit.patientId, '架空薬Ｘ（帯2の試験）')
  await openExam(page, visit)
  await startExamination(page)
  for (const size of [sizes.wide, sizes.small, sizes.standard]) {
    await resizeAndSettle(page, size)
    const when = `開いた後に ${size.width}×${size.height} にした`
    await expectPageDoesNotScroll(page)
    const m = await expectBandsClearOf(page, when, examTargets(page, visit.number))
    await expectIdentityInsideBand2(page, visit, when)
    note(`${when}：帯2 ${m.band2Height.toFixed(1)}px、帯1＋帯2 ${m.bandsHeight.toFixed(1)}px`)
  }
})

test('#966 受入条件1・4・UI-3-3・UI-3-6（6節の5行目）：1366×768 で帯2が最も高くなる患者を開く・普通の患者と切り替えると、読み込み中・知らせが出ている間・知らせが消えた後のどれでも帯が左の列と見出しの行を覆わず、字の大きさは普通の患者と同じ。読み込み中の帯2は開いていないときと同じ高さで、普通の患者へ戻すと帯2は前に開いたときの高さに戻り、前の患者の値は帯2に残らない', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const plain = await prepareVisit(page, '試験 春子', '1966-06-01')
  const visit = await prepareLongVisit(page)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, visit.patientId, '架空薬Ｘ（帯2の試験）')
  const noticeLine = band2(page).getByRole('status')
  const fontSizes = async (name: string, kana: string) => ({
    name: await band2(page).getByText(name, { exact: true }).evaluate((el) => getComputedStyle(el).fontSize),
    kana: await band2(page).getByText(kana, { exact: true }).evaluate((el) => getComputedStyle(el).fontSize),
  })

  // 患者を開いていないときの帯2の高さを測っておく（読み込み中の高さの基準。UI-3-3）。
  // 普通の患者：知らせが消えた後の高さを測っておき、戻したときに同じ高さに戻るかの基準にする。
  // （4節は「開いていない・読み込み中・普通の患者は 72px（今のまま）」と書くが、今の main ではどれも 78px（1366×768、テスト担当が測った）。
  //   高さの数そのものは 6節で撮影の見比べと画面の確認に回されているので、ここでは数を決めず、変わらないこと・戻ることだけを確かめる）
  const emptyHeight = (await boxOf(band2(page), '開いていないときの帯2')).height

  // 1) 患者を開いていない状態から、帯2が最も高くなる患者を開く。患者の読みを止めている間（読み込み中）は、帯2は開いていないときと同じ高さで、
  //    列と本体を覆わない（途中で止まった場合。UI-3-3）。帯2の「読み込んでいます」は開いている患者がないときに出る（患者を開いた後の切り替えでは、
  //    読み終わるまで帯2は前の患者のまま。HZ-007 の試験の範囲）ので、開いていない状態から開く
  let release: () => void = () => undefined
  const held = new Promise<void>((r) => (release = r))
  const holdDetail = async (route: Route) => {
    await held
    await route.continue().catch(() => undefined)
  }
  const isDetail = (url: URL) => url.pathname === `/api/patients/${visit.patientId}`
  await page.route(isDetail, holdDetail)
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(band2(page).getByText('患者を読み込んでいます…')).toBeVisible()
  const loadingHeight = (await boxOf(band2(page), '読み込み中の帯2')).height
  expect(Math.abs(loadingHeight - emptyHeight), `読み込み中の帯2の高さ ${loadingHeight.toFixed(1)}px が、開いていないとき（${emptyHeight.toFixed(1)}px）と違う（UI-3-3・4節）`).toBeLessThanOrEqual(1)
  await expectBandsClearOf(page, '読み込み中', navTargets(page))
  release()
  await page.unroute(isDetail, holdDetail)

  await expect(examHeading(page, visit.number)).toBeVisible()
  await expect(noticeLine).toContainText(/患者を切り替えました/)
  await expectBandsClearOf(page, '開いた直後（知らせが出ている間）', examTargets(page, visit.number, false))
  await expectIdentityInsideBand2(page, visit, '開いた直後（知らせが出ている間）')
  await expect(noticeLine).toHaveText('', { timeout: 15000 })
  const settled = await expectBandsClearOf(page, '知らせが消えた後', examTargets(page, visit.number, false))
  await expectIdentityInsideBand2(page, visit, '知らせが消えた後')

  // 2) 普通の患者へ切り替える：長い患者の値は残らず、列と本体を覆わない。知らせが消えた後の高さを基準にとる
  await openExam(page, plain)
  await expect(band2(page).getByText(plain.number, { exact: true })).toBeVisible()
  await expect(band2(page).getByText(visit.name, { exact: true })).toHaveCount(0)
  await expect(band2(page).getByText(visit.kana, { exact: true })).toHaveCount(0)
  await expect(band2(page).getByText('ほか 1 人')).toHaveCount(0)
  await expectBandsClearOf(page, '普通の患者へ切り替えた直後', examTargets(page, plain.number, false))
  await expect(noticeLine).toHaveText('', { timeout: 15000 })
  const plainHeight = (await boxOf(band2(page), '普通の患者の帯2')).height
  await expectBandsClearOf(page, '普通の患者', examTargets(page, plain.number, false))
  const plainFonts = await fontSizes(plain.name, plain.kana)

  // 3) 普通の患者から帯2が最も高くなる患者へ切り替えた直後（知らせが出ている間。6節の5行目・UI-3-6）
  await openExam(page, visit)
  await expect(noticeLine).toContainText(/患者を切り替えました/)
  const during = await expectBandsClearOf(page, '切り替えの直後（知らせが出ている間）', examTargets(page, visit.number, false))
  await expectIdentityInsideBand2(page, visit, '切り替えの直後（知らせが出ている間）')
  await expect(noticeLine, '測っている間に知らせが消えた（知らせが出ている間を確かめられていない）').toContainText(/患者を切り替えました/)
  // 識別の手がかりを減らさない：氏名・カナの字を小さくしない（2.1。受入条件2）
  expect(await fontSizes(visit.name, visit.kana), '帯2が最も高くなる患者で、氏名・カナの字が普通の患者より小さい').toEqual(plainFonts)
  note(
    `1366×768 開いていない ${emptyHeight.toFixed(1)}px・読み込み中 ${loadingHeight.toFixed(1)}px・普通の患者 ${plainHeight.toFixed(1)}px・` +
      `長い患者（知らせあり）${during.band2Height.toFixed(1)}px・長い患者（知らせなし）${settled.band2Height.toFixed(1)}px（帯2の高さ）`,
  )

  // 4) 普通の患者へ戻す：帯2は前に開いたときの高さに戻り（伸びた高さが残らない）、列と本体を覆わない
  await openExam(page, plain)
  await expect(band2(page).getByText(visit.name, { exact: true })).toHaveCount(0)
  await expect(noticeLine).toHaveText('', { timeout: 15000 })
  const backHeight = (await boxOf(band2(page), '戻した普通の患者の帯2')).height
  expect(Math.abs(backHeight - plainHeight), `普通の患者へ戻した後の帯2の高さ ${backHeight.toFixed(1)}px が、前に開いたとき（${plainHeight.toFixed(1)}px）に戻らない（伸びた高さが残る）`).toBeLessThanOrEqual(1)
  await expectBandsClearOf(page, '普通の患者へ戻して知らせが消えた後', examTargets(page, plain.number, false))
})

// ───────────────────────── #966（実装者が足した）：識別の段が2段に折り返す患者で、項目名と値の組が分かれない ─────────────────────────
//
// 上の受入テストの患者（氏名14字・カナ22字）は、1366 の幅で識別の段（1段目）が1段に収まる（テスト担当が今の main で確かめた）。
// 点検が見た「性別の「男」だけが次の段へ折り返す」形（撮影集 disease-cancel の 03。DC-V1 の患者：氏名15字・カナ25字、半角の空白）は、
// 識別の段そのものが折り返すときにしか起きないので、2.2（折り返しは項目名と値の組の切れ目でだけ）を確かめる患者として足す。
// 加えて、臨床安全の実装前の確かめの推奨（1）：帯2の描き方（組ごとの箱）を変えたので、普通の患者 → 長い患者の向きの切り替えでも、
// 前の患者の値が帯2に残らないことを確かめる（受入テストの試験Cは、長い患者 → 普通の患者の向きを確かめる）。

/** DC-V1（disease-cancel.e2e.ts）と同じ形の氏名（空白を除いて15字）。 */
const wrappingPatientName = '試験 長い名前の太郎左衛門之助輔'
const wrappingKanaTail = 'ナガイナマエノタロウザエモンノスケ'

/** 準備（API。医事職員で）：識別の段が折り返す患者と受付。印（同じ読み・同一人物の疑い 3人）は prepareLongVisit と同じに付ける。 */
async function prepareWrappingVisit(page: Page): Promise<LongVisit> {
  const kana = `${uniqueKana()}${wrappingKanaTail}`
  const birthDate = '1975-05-12'
  expect(charsWithoutSpaces(wrappingPatientName), '試験の氏名が15字でない').toBe(15)
  expect(charsWithoutSpaces(kana), '試験のカナが25字でない').toBe(25)
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await registerPatient(page, wrappingPatientName, kana, birthDate, 'male')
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
  // 同じ読みの患者（生年月日だけ違う）
  await registerPatient(page, wrappingPatientName, kana, '1975-05-13', 'male')
  // 同一人物の疑い 3人（帯2には2人と「ほか 1 人」）
  const linkedNumbers: string[] = []
  for (const [i, name] of ['試験　四郎', '試験　五郎', '試験　六郎'].entries()) {
    const other = await registerPatient(page, name, uniqueKana(), `1961-01-0${i + 1}`, 'male')
    await apiOk(page, 'POST', `/api/patients/${patient.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
    linkedNumbers.push(other.number)
  }
  return { kana, name: wrappingPatientName, number: patient.number, patientId: patient.patientId, encounterId: String(encounter.encounterId), birthDate, linkedNumbers }
}

/**
 * 帯2の識別の段が何段に並んでいるか。項目名と値（dt・dd）を上から並べ、前の段の下端より下から始まるものを次の段に数える
 * （氏名の値は字が大きく、同じ段でも上端がずれるので、上端の種類では数えない。値だけが次の段へ折り返した形も段に数える）。
 */
async function identityRows(page: Page): Promise<number> {
  return band2(page)
    .locator('dl')
    .evaluate((dl) => {
      const boxes = [...dl.querySelectorAll('dt, dd')].map((el) => el.getBoundingClientRect()).sort((a, b) => a.top - b.top)
      let rows = 0
      let bottom = -Infinity
      for (const r of boxes) {
        if (r.top >= bottom - 1) {
          rows += 1
          bottom = r.bottom
        } else {
          bottom = Math.max(bottom, r.bottom)
        }
      }
      return rows
    })
}

test('#966 2.2・受入条件2・V-01（実装者が足した。識別の段が2段に折り返す患者：氏名15字・カナ25字・男・同じ読み・アレルギー・同一人物の疑い3人。撮影集 disease-cancel の 03 の形）：普通の患者から切り替えると、1366×768 で識別の段が2段になっても項目名と値の組が別の段に分かれず、5項目と印の行が帯2の中に省略されずに出て、帯2の下端が左の列（列の箱と、一番上に見えている項目）と見出しの行より上にある。診察を始めた後の 1366×660・1920×1080 でも S の欄まで同じ。切り替えの直後も後も、前の患者の値は帯2に残らない', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(sizes.standard)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const plain = await prepareVisit(page, '試験 夏子', '1970-07-07')
  const visit = await prepareWrappingVisit(page)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await recordDrugAllergy(page, visit.patientId, '架空薬Ｙ（帯2の折り返しの試験）')
  const noticeLine = band2(page).getByRole('status')
  await openExam(page, plain)
  await expect(noticeLine).toHaveText('', { timeout: 15000 })

  // 普通の患者 → 折り返す患者（臨床安全の推奨（1）の向き）
  await openExam(page, visit)
  const plainGone = async (when: string) => {
    for (const [what, value] of [['氏名', plain.name], ['カナ', plain.kana], ['患者ID', plain.number]] as const) {
      await expect(band2(page).getByText(value, { exact: true }), `${when}：帯2に前の患者の${what}が残っている`).toHaveCount(0)
    }
  }
  await expect(noticeLine).toContainText(/患者を切り替えました/)
  await plainGone('切り替えの直後（知らせが出ている間）')
  expect(await identityRows(page), '1366×768 で識別の段が折り返していない（2.2 を確かめる条件が作れていない）').toBeGreaterThanOrEqual(2)
  await expectBandsClearOf(page, '1366×768 切り替えの直後（知らせが出ている間）', examTargets(page, visit.number, false))
  await expectIdentityInsideBand2(page, visit, '1366×768 切り替えの直後（知らせが出ている間）')
  await expect(noticeLine).toHaveText('', { timeout: 15000 })
  await plainGone('知らせが消えた後')
  const standard = await expectBandsClearOf(page, '1366×768 知らせが消えた後', examTargets(page, visit.number, false))
  await expectIdentityInsideBand2(page, visit, '1366×768 知らせが消えた後')
  note(`1366×768 識別の段 ${await identityRows(page)}段：帯2 ${standard.band2Height.toFixed(1)}px、帯1＋帯2 ${standard.bandsHeight.toFixed(1)}px`)

  await startExamination(page)
  for (const size of [sizes.small, sizes.wide]) {
    await resizeAndSettle(page, size)
    const when = `${size.width}×${size.height}（診察を始めた後）`
    await expectPageDoesNotScroll(page)
    const m = await expectBandsClearOf(page, when, examTargets(page, visit.number))
    await expectIdentityInsideBand2(page, visit, when)
    note(`${when} 識別の段 ${await identityRows(page)}段：帯2 ${m.band2Height.toFixed(1)}px、帯1＋帯2 ${m.bandsHeight.toFixed(1)}px`)
  }
})
