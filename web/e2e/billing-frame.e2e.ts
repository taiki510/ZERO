// #822（段2-4 会計連携を器に載せ替える。リスクA）の実装前の受入テスト（通し試験）。テスト担当が実装より先に、実装者とは独立に書いた。
// 画面の試験（jsdom。src/billing/billingFrame.acceptance.test.tsx）では測れない、見える位置・送っても残るか・本物のフォーカスを、本物のブラウザで確かめる。
// 照らしたもの：#822 の受入条件と【画面の設計】の2・3・5・6・8節（「担当 qa」の行）、experience-design.md 7節（V-01・V-07）、ui-guidelines.md（UI-4-7・6-9・7-6）。
// 患者・受付・記録の確定・来院の送信（受理）は本物のサーバーに作る。帯2が最も高くなる患者（氏名15字・カナ25字・同じ読み・薬のアレルギー・同一人物の疑い3人）を使う。
// 中途データの下見の中身・会計の結果・送る前の状態・レセコンの受付の一覧は、長さと状態を決めて測るため、ブラウザの中で応答だけを差し替える
// （患者と受付の ID は本物のまま。応答の項目と符号は、サーバーが返す今の形）。書き込みの口は、すべてサーバーに届く前に止める。
// 節は番号でなく見出しの語で探す（#1309・#820 が先に入っても後に入っても壊れないようにするため）。架空のデータだけを使う。
// 名前の頭の【回帰】は、載せ替えの前から通る試験。ほかは実装がないと落ちる。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 822（CI は ci.yml の e2e）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { expectSeen, unseen } from './support/visible.ts'
import { hiddenBecause as hiddenInWindow } from './support/visibleInWindow.ts'

type Json = Record<string, unknown>

const small = { width: 1366, height: 660 }
const standard = { width: 1366, height: 768 }
// 「ナ」「ハ」は使わない：症例の固定の読み（カクウ ナツオ・カクウ ハルコ）に先頭一致すると、後で流れる CASE-01・02 が落ちる（#1567）
const letters = 'アイウエオカキクケコサシスセソタチツテトニヌネノヒフヘホマミムメモヤユヨラリルレロワ'
const uniqueKana = (tail = '') => `カクウ　${Array.from({ length: 5 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}${tail}`

// ---------------------------------------------------------------------------
// 準備（API）
// ---------------------------------------------------------------------------

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' || !text.startsWith('{') ? {} : JSON.parse(text)) as Json }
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

type Person = { patientId: string; number: string; raw: string; name: string; kana: string; birthDate: string }

async function register(page: Page, name: string, kana: string, birthDate: string): Promise<Person> {
  const body = { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  let r = await api(page, 'POST', '/api/patients', body)
  if (r.status === 409) {
    const candidatePatientIds = ((r.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    r = await api(page, 'POST', '/api/patients', { ...body, requestId: crypto.randomUUID(), duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(r.status, 'POST /api/patients').toBeLessThan(400)
  return { patientId: String(r.json.patientId), raw: String(r.json.patientNumber), number: String(r.json.patientNumber).padStart(7, '0'), name, kana, birthDate }
}

type Visit = Person & { encounterId: string; external: string }

/** 帯2が最も高くなる患者の、来院が受理された今日の受付。終わったときは医事職員でログインしている。 */
async function prepare(page: Page): Promise<Visit> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const p = await register(page, '試験　長い名前の太郎左衛門之助輔', uniqueKana('ナガイナマエノタロウザエモンノスケ'), '1958-03-14')
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: p.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((d) => d.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  await register(page, p.name, p.kana, '1958-03-15')
  for (const [i, name] of ['試験　一郎', '試験　二郎', '試験　三郎'].entries()) {
    const other = await register(page, name, uniqueKana(), `1960-01-0${i + 1}`)
    await apiOk(page, 'POST', `/api/patients/${p.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
  }
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await apiOk(page, 'POST', `/api/patients/${p.patientId}/allergies/entries`, { requestId: crypto.randomUUID(), patientId: p.patientId, category: 'drug', cause: '架空薬Ｘ（帯2の試験）', symptom: '全身の発疹' })
  await apiOk(page, 'POST', `/api/encounters/${encounterId}/start-examination`, { patientId: p.patientId })
  const detail = await apiOk(page, 'GET', `/api/encounters/${encounterId}`)
  const record = await apiOk(page, 'POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId: p.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(page, 'PUT', `/api/records/${String(record.recordId)}/draft`, {
    patientId: p.patientId,
    encounterId,
    versionNumber: 1,
    attemptNumber: 1,
    expectedRevision: record.revision,
    clinicalAt: detail.acceptedAt,
    subjective: '架空の訴え',
    objective: '架空の所見',
    assessment: '架空の評価',
    plan: '架空の計画',
  })
  await apiOk(page, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), patientId: p.patientId, encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  const external = `ZF${Date.now().toString(36).toUpperCase()}`
  await apiOk(page, 'POST', `/api/patients/${p.patientId}/receipt-system-link`, { externalPatientNumber: external, confirmedPatientNumber: p.raw })
  const submitted = await apiOk(page, 'POST', `/api/encounters/${encounterId}/billing-submissions`, { idempotencyKey: crypto.randomUUID(), patientId: p.patientId })
  // 手元で、DB を残したままアプリだけを起動し直すと、レセコンの模擬の受付の番号が重なって「不明」になる（scripts/dev-app.sh destroy の後に up すればよい）
  expect(submitted.status, '準備：来院の送信が受理されていない').toBe('accepted')
  await page.reload()
  return { ...p, encounterId, external }
}

// ---------------------------------------------------------------------------
// 応答の差し替え
// ---------------------------------------------------------------------------

/** GET の本物の応答に重ねる。書き込みはそのまま次の決まり（サーバーに届けない差し替え）に渡す。 */
async function overlay(page: Page, url: string, change: (body: Json) => Json): Promise<void> {
  await page.unroute(url)
  await page.route(url, async (route: Route) => {
    if (route.request().method() !== 'GET') return route.abort()
    const response = await route.fetch()
    await route.fulfill({ response, json: change((await response.json()) as Json) })
  })
}

const staff = { staffId: 'c-822', displayName: '架空 医事' }
/** 会計の結果：伝票 n 件（未収は「取得できなかった」）。 */
const invoices = (n: number) =>
  Array.from({ length: n }, (_, i) => ({ invoiceNumber: `00123${45 + i}`, groupInvoiceNumber: null, billed: { obtained: true, yen: 1250 + i }, paid: { obtained: true, yen: 300 + i }, unpaid: { obtained: false, yen: null } }))
const serveSettlement = (page: Page, v: Visit, n: number) =>
  overlay(page, `**/api/encounters/${v.encounterId}/settlement`, () => ({
    settlement: { state: 'found', inquiryId: '00000000-0000-4000-8000-000000000822', inquiredAt: new Date().toISOString(), inquiredBy: staff, cause: null, candidateCount: null, invoices: invoices(n), confirmation: null, allowedActions: ['inquire', 'confirm'] },
  }))

const drug = (i: number) => ({ versionId: `v-${i}`, lineNo: i + 1, drugName: `架空の長い名前の糖尿病薬${i + 1}錠500mg`, mode: 'uniform', amount: '2', unit: 'tablet', unitLabel: '錠', per: 'daily', timings: [], usageName: '1日2回 朝夕食後', timesPerDay: 2, durationKind: 'days', durationValue: 28, conversions: i === 0 ? ['daily_from_once'] : [] })
/** 送る内容を長くする（右の面が必ず送れる長さ）。 */
const serveLongPreview = (page: Page) =>
  overlay(page, '**/medical-data-preview*', (body) => ({
    ...body,
    drugs: Array.from({ length: 14 }, (_, i) => drug(i)),
    labs: Array.from({ length: 14 }, (_, i) => ({ versionId: 'lv-1', testName: `架空検査${i + 1}`, destination: i % 2 === 0 ? 'outside' : 'inside' })),
    labsNotSent: [{ labOrderId: 'lo-1', orderedOn: '2026-11-19', orderedByName: '架空 一郎', testNames: ['架空の前回の検査'] }],
  }))
/** 来院をまだ送っていない状態にする（送信の窓と、送信の失敗を確かめるため）。 */
async function serveVisitNotSent(page: Page, v: Visit): Promise<void> {
  await overlay(page, `**/api/encounters/${v.encounterId}`, (body) => ({ ...body, status: 'examination_finished' }))
  await overlay(page, `**/api/encounters/${v.encounterId}/billing-submissions`, (body) => ({
    ...body,
    state: { ...(body.state as Json), status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null, needsInquiry: false },
    attempts: [],
    visitLink: null,
  }))
}

// ---------------------------------------------------------------------------
// 画面の場所
// ---------------------------------------------------------------------------

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const band2 = (page: Page) => page.getByRole('region', { name: '開いている患者' })
/** 会計連携の見出しの行（画面の設計7節で残すと決めた名前）。 */
const head = (page: Page) => page.locator('.exam-header')
const part = (page: Page, name: RegExp) => page.getByRole('main').getByRole('region', { name })
const medical = (page: Page) => part(page, /中途データ/)
const link = (page: Page) => part(page, /レセコンの患者番号$/)
const visitPart = (page: Page) => part(page, /^\d\. 来院：/)
const settlement = (page: Page) => part(page, /会計の結果$/)
const records = (page: Page) => part(page, /来院の送信の記録$/)

async function openBilling(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${v.number}`) })).toBeVisible()
  await expect(medical(page).getByRole('table')).toBeVisible()
  await expect(settlement(page).getByRole('button').first()).toBeEnabled()
  await layoutSettled(page)
}

/** 帯1と、帯2の患者を見分ける項目（値は準備したもの）。 */
function bands(page: Page, v: Visit): [string, Locator][] {
  const b = band2(page)
  return [
    ['帯1のログアウト', page.getByRole('banner').getByRole('button', { name: 'ログアウト' })],
    ['帯2の患者ID', b.getByText(v.number, { exact: true })],
    ['帯2の氏名', b.getByText(v.name, { exact: true })],
    ['帯2のカナ', b.getByText(v.kana, { exact: true })],
    ['帯2の生年月日と年齢', b.getByText(new RegExp(`^${v.birthDate.replaceAll('-', '/')}（満\\d+歳）$`))],
    ['帯2の同じ読みの印', b.getByText('同じ読みの患者あり', { exact: true })],
    ['帯2の薬のアレルギー', b.getByText(/^アレルギー[：:]/).first()],
  ]
}
const navNow = (page: Page, name: string): [string, Locator] => ['列の現在の項目', nav(page).locator('[aria-current="page"]').filter({ hasText: name })]

/** この要素を含む、縦に送れる区画のいちばん近いものを、最後まで送る。送った量を返す（送れなければ 0）。 */
async function scrollToEnd(page: Page, inside: Locator): Promise<number> {
  const moved = await inside.evaluate((el) => {
    let n = el.parentElement
    while (n !== null && !(/(auto|scroll)/.test(getComputedStyle(n).overflowY) && n.scrollHeight > n.clientHeight + 1)) n = n.parentElement
    const pane = n ?? document.scrollingElement ?? document.documentElement
    pane.scrollTop = pane.scrollHeight
    return pane.scrollTop
  })
  await layoutSettled(page)
  return moved
}
async function expectPageDoesNotScroll(page: Page, when: string): Promise<void> {
  const m = await page.evaluate(() => ({ h: document.documentElement.scrollHeight, w: document.documentElement.scrollWidth, innerH: window.innerHeight, innerW: window.innerWidth }))
  expect.soft(m.h, `${when}：ページ全体が縦に送れる（中身だけを送る器になっていない）`).toBeLessThanOrEqual(m.innerH + 1)
  expect.soft(m.w, `${when}：ページ全体が横に送れる`).toBeLessThanOrEqual(m.innerW + 1)
}
const at = (when: string, items: [string, Locator][]): [string, Locator][] => items.map(([name, l]) => [`${when}：${name}`, l])
async function boxOf(l: Locator): Promise<{ x: number; y: number; width: number; height: number }> {
  const b = await l.boundingBox()
  expect(b, '要素が画面にない').not.toBeNull()
  return b!
}
/** 文の全部が見えている（要素の分け方によらない）。 */
async function expectText(root: Locator, texts: [string, string | RegExp][], when: string): Promise<void> {
  for (const [name, text] of texts) expect.soft(await unseen(root, text), `${when}：${name} の全部が見えない`).toBeNull()
}

// ---------------------------------------------------------------------------
// B：会計連携
// ---------------------------------------------------------------------------

test('#822 V-01（会計連携。帯2が最も高くなる患者）：1366×660 と 1366×768 で、帯1・帯2の患者・列の現在の項目・見出しの行（患者・受付・［受付一覧に戻る］）が見え、左右の面を最後まで送っても残る。右の面を送っても左の面は動かない。1366×768 では、レセコンの患者番号・来院の状態・会計の結果の伝票と操作が、送らずに全部見える', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(small)
  const v = await prepare(page)
  await serveLongPreview(page)
  await serveSettlement(page, v, 1)
  const always = (): [string, Locator][] => [
    ...bands(page, v),
    navNow(page, '会計連携'),
    ['見出し', head(page).getByRole('heading', { name: /^会計連携/ })],
    ['［受付一覧に戻る］', head(page).getByRole('button', { name: '受付一覧に戻る' })],
  ]
  const headTexts: [string, string | RegExp][] = [
    ['対象の患者', new RegExp(`患者ID${v.number}${v.name.replace(/\s/g, '')}`)],
    ['受付の日時', /\d{4}\/\d\d\/\d\d\d\d:\d\d受付（本日）/],
    ['受付の状態', '受付の状態：会計待ち'],
  ]
  for (const size of [small, standard]) {
    const when = `${size.width}×${size.height}`
    await page.setViewportSize(size)
    await openBilling(page, v)
    await expectSeen(at(when, always()))
    await expectText(head(page), headTexts, when)
    await expectPageDoesNotScroll(page, when)

    // 2つの面：左に来院と会計の結果、右に中途データ（面が横に並び、上の端がそろう）
    const left = await boxOf(settlement(page))
    const right = await boxOf(medical(page))
    expect.soft(left.x + left.width, `${when}：会計の結果が、中途データの左に並んでいない`).toBeLessThanOrEqual(right.x + 1)
    expect.soft(Math.abs((await boxOf(link(page))).y - right.y), `${when}：左右の面の上の端がそろっていない`).toBeLessThanOrEqual(40)

    if (size === standard) {
      await expectText(link(page), [['レセコンの患者番号', v.external]], when)
      await expectText(visitPart(page), [['来院の状態', /来院：受理/]], when)
      await expectText(
        settlement(page),
        [
          ['見出し', /会計の結果/],
          ['伝票番号', /伝票番号.*?0012345/],
          ['まとめ伝票番号', /まとめ伝票番号/],
          ['請求額', '請求額'],
          ['請求額の値', '1,250円'],
          ['入金額', '入金額'],
          ['入金額の値', '300円'],
          ['未収', '未収'],
          ['未収の値', '取得できなかった'],
        ],
        when,
      )
      await expectSeen(
        at(when, [
          ['［会計済みにする…］', settlement(page).getByRole('button', { name: '会計済みにする…' })],
          ['［会計の結果を照会する］', settlement(page).getByRole('button', { name: '会計の結果を照会する' })],
        ]),
      )
    }

    // 右の面を最後まで送る：帯・見出しの行・左の面は動かない
    const before = (await boxOf(link(page))).y
    expect(await scrollToEnd(page, medical(page).getByRole('table')), `${when}：右の面が送れない（試験の内容が短い）`).toBeGreaterThan(0)
    expect.soft(Math.abs((await boxOf(link(page))).y - before), `${when}：右の面を送ると左の面も動いた`).toBeLessThanOrEqual(1)
    await expectText(medical(page), [['内容の表の最後の行', '架空検査14']], `${when} 右の面を最後まで送った後`)
    await expectSeen(at(`${when} 右の面を最後まで送った後`, always()))
    await expectText(head(page), headTexts, `${when} 右の面を最後まで送った後`)

    // 左の面を最後まで送る：最後の節の表の最後の行まで読め、帯・見出しの行が残る
    await scrollToEnd(page, records(page).getByRole('table'))
    await expectText(records(page), [['来院の送信の記録', /来院の送信の記録/]], `${when} 左の面を最後まで送った後`)
    await expectSeen(at(`${when} 左の面を最後まで送った後`, [...always(), ['記録の最後の行の番号', records(page).getByRole('row').last().getByRole('cell').first()]]))
    await expectText(head(page), headTexts, `${when} 左の面を最後まで送った後`)
  }
})

type Phase = '開いた直後' | '送信中' | '結果が分からない間'

/** 窓の患者（氏名・患者ID・生年月日と年齢）と、操作の列の2つのボタンが、画面の中に全部見えている。 */
async function expectWindow(page: Page, v: Visit, title: string, phase: Phase, when: string): Promise<void> {
  const d = page.getByRole('dialog', { name: title })
  await layoutSettled(page)
  const label = `${title} ${when} ${phase}`
  const who = d.locator('[data-part="dialog-patient"]')
  await expect(who, `${label}：患者の部品がない`).toHaveCount(1)
  await expectText(
    who,
    [
      ['氏名', v.name],
      ['患者ID', v.number],
      ['生年月日と年齢', new RegExp(`${v.birthDate.replaceAll('-', '/')}（満\\d+歳）`)],
    ],
    label,
  )
  const buttons = d.getByRole('button')
  await expect(buttons, `${label}：操作の列のボタンの数`).toHaveCount(2)
  for (const i of [0, 1]) expect.soft(await hiddenInWindow(buttons.nth(i)), `${label}：操作の列の ${i + 1} つ目のボタンの全部が見えない`).toBeNull()
}
/** 書き込みの口を止め、放すまで返さない。サーバーには届けない。 */
async function holdWrite(page: Page, url: string, finish: (route: Route) => Promise<void>): Promise<() => void> {
  let release: () => void = () => undefined
  const wait = new Promise<void>((r) => (release = r))
  await page.route(url, async (route) => {
    if (route.request().method() === 'GET') return route.fallback()
    await wait
    await finish(route)
  })
  return release
}

for (const size of [small, standard]) {
  const when = `${size.width}×${size.height}`

  test(`#822 V-07(3)（確かめの窓3つ。最も長い氏名）：${when} で、「レセコンの患者番号を対応づける」（開いた直後・送信中）・「会計連携に送信する」と「受付を会計済みにする」（伝票3件）（開いた直後・送信中・結果が分からない間）の、患者の氏名・患者ID・生年月日と年齢と、操作の列が全部見える`, async ({ page }) => {
    test.setTimeout(240000)
    await page.setViewportSize(size)
    const v = await prepare(page)
    const submissions = `**/api/encounters/${v.encounterId}/billing-submissions`

    await test.step('受付を会計済みにする（伝票3件）', async () => {
      const title = '受付を会計済みにする'
      await serveSettlement(page, v, 3)
      const release = await holdWrite(page, `**/api/encounters/${v.encounterId}/settlement-confirmations`, (r) => r.abort('connectionreset'))
      await openBilling(page, v)
      await settlement(page).getByRole('button', { name: '会計済みにする…' }).click()
      const d = page.getByRole('dialog', { name: title })
      await expect(d).toContainText('0012347')
      await expectWindow(page, v, title, '開いた直後', when)
      await d.getByRole('button', { name: '会計済みにする' }).click()
      await expect(d.getByText('会計済みにしています…')).toBeVisible()
      await expectWindow(page, v, title, '送信中', when)
      release()
      await expect(d.getByRole('button', { name: '会計済みになったか確かめる' })).toBeVisible()
      await expectWindow(page, v, title, '結果が分からない間', when)
      await expectText(d, [['結果が分からない知らせ', /会計済みにできたかどうか確かめられませんでした。.*?二重にはなりません）。/]], `${title} ${when}`)
      await page.keyboard.press('Escape')
      await expect(d).toBeHidden()
    })

    await test.step('会計連携に送信する', async () => {
      const title = '会計連携に送信する'
      await serveVisitNotSent(page, v)
      const release = await holdWrite(page, submissions, (r) => r.abort('connectionreset'))
      await openBilling(page, v)
      await visitPart(page).getByRole('button', { name: '送信の内容を確かめる…' }).click()
      const d = page.getByRole('dialog', { name: title })
      await expectWindow(page, v, title, '開いた直後', when)
      await d.getByRole('button', { name: '送信する' }).click()
      await expect(d.getByText(/送信しています…/)).toBeVisible()
      await expectWindow(page, v, title, '送信中', when)
      release()
      await expect(d.getByRole('button', { name: '送信されたか確かめる' })).toBeVisible()
      await expectWindow(page, v, title, '結果が分からない間', when)
      await expectText(d, [['結果が分からない知らせ', /送信できたかどうか確かめられませんでした。.*?二重には送りません）。/]], `${title} ${when}`)
      await page.keyboard.press('Escape')
      await expect(d).toBeHidden()
    })

    await test.step('レセコンの患者番号を対応づける（結果が分からないときは窓が閉じる作りなので、時点は2つ）', async () => {
      const title = 'レセコンの患者番号を対応づける'
      const path = `**/api/patients/${v.patientId}/receipt-system-link`
      await page.route(path, (route) => route.fulfill({ status: 200, contentType: 'application/json', body: 'null' }))
      const release = await holdWrite(page, path, (r) => r.abort('connectionreset'))
      await openBilling(page, v)
      // 番号は20文字まで。最も長いもので測る
      await page.getByRole('textbox', { name: 'レセコンの患者番号' }).fill('ZF822ZF822ZF822ZF822')
      await page.getByRole('button', { name: '対応づける…' }).click()
      const d = page.getByRole('dialog', { name: title })
      await expect(d).toContainText('ZF822ZF822ZF822ZF822')
      await expectWindow(page, v, title, '開いた直後', when)
      await d.getByRole('button', { name: '対応づける', exact: true }).click()
      await expect(d.getByText('レセコンの患者と照らして、対応づけています…')).toBeVisible()
      await expectWindow(page, v, title, '送信中', when)
      release()
      await expect(d).toBeHidden()
    })
  })
}

/** フォーカスが body でなく、画面の中にある。 */
async function expectFocusInView(page: Page, when: string): Promise<void> {
  const why = await page.evaluate(() => {
    const el = document.activeElement
    if (el === null || el === document.body) return 'フォーカスが body に落ちている'
    if (el.matches(':disabled')) return 'フォーカスが押せないボタンにある'
    const r = el.getBoundingClientRect()
    return r.bottom <= 0 || r.top >= window.innerHeight ? `フォーカスのある要素が画面の外にある（上${Math.round(r.top)} 下${Math.round(r.bottom)}）` : null
  })
  expect.soft(why, when).toBeNull()
}

test('【回帰】#822 操作の後のフォーカスと知らせ（来院の送信の失敗・会計の結果の照会の失敗）：1366×660 で、左の面を最後まで送ってあっても、断られた理由が全部見え、フォーカスは body に落ちない', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(small)
  const v = await prepare(page)
  await serveLongPreview(page)
  await serveSettlement(page, v, 3)

  await test.step('会計の結果の照会の失敗（503）', async () => {
    await page.route(`**/api/encounters/${v.encounterId}/settlement-inquiries`, (route) =>
      route.fulfill({ status: 503, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:unavailable', title: 'x', status: 503 }) }),
    )
    await openBilling(page, v)
    await scrollToEnd(page, records(page).getByRole('table'))
    // 送った所で見えているなら、そのまま押す。見えていなければ、押すために見える所まで送られる
    await settlement(page).getByRole('button', { name: '会計の結果を照会する' }).click()
    await expect(settlement(page).getByText(/照会できませんでした。会計の結果を読み直しました。/)).toBeVisible()
    await expect(settlement(page).getByRole('button', { name: '会計の結果を照会する' })).toBeEnabled()
    await layoutSettled(page)
    await expectText(settlement(page), [['照会できなかった知らせ', /照会できませんでした。会計の結果を読み直しました。.*?押してください。/]], '照会の失敗')
    await expectFocusInView(page, '照会の失敗')
  })

  await test.step('来院の送信の失敗（409）', async () => {
    await serveVisitNotSent(page, v)
    // 送る操作は、担当医の対応づけがないと断られる（何も登録されていない）
    await page.route(`**/api/encounters/${v.encounterId}/billing-submissions`, (route) =>
      route.request().method() === 'GET'
        ? route.fallback()
        : route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:physician-link-missing', title: 'x', status: 409 }) }),
    )
    await openBilling(page, v)
    await visitPart(page).getByRole('button', { name: '送信の内容を確かめる…' }).click()
    const d = page.getByRole('dialog', { name: '会計連携に送信する' })
    await expect(d).toBeVisible()
    // 窓の後ろの左の面が、最後まで送られている状態にする
    await scrollToEnd(page, records(page).locator('p, table').last())
    await d.getByRole('button', { name: '送信する' }).click()
    await expect(d).toBeHidden()
    await expect(visitPart(page).getByText(/担当医にレセコンの医師コードが対応づけられていないため、送れません。/)).toBeVisible()
    await expect(visitPart(page).getByRole('button', { name: '送信の内容を確かめる…' })).toBeEnabled()
    await layoutSettled(page)
    await expectText(visitPart(page), [['送れなかった理由', /担当医にレセコンの医師コードが対応づけられていないため、送れません。管理者に医師の対応づけを頼んでください。/]], '送信の失敗')
    await expectFocusInView(page, '送信の失敗')
  })
})

// ---------------------------------------------------------------------------
// L1・L2・設定
// ---------------------------------------------------------------------------

const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())

/** レセコンの受付の行。先頭は準備した患者、ほかは架空の値（サーバーには書かない）。 */
function receiptRow(i: number, v: Visit): Json {
  const minutes = 9 * 60 + i * 5
  const first = i === 0
  const kana = first ? v.kana : `シケン　カンジャ${letters[i]}`
  const birthDate = first ? v.birthDate : `19${50 + i}-01-02`
  return {
    externalVisitRef: `ref-822-${i}`,
    externalPatientNumber: first ? v.external : `RS822${String(i).padStart(2, '0')}`,
    serviceDate: today(),
    receiptDepartmentCode: '01',
    receiptPhysicianCode: 'D0001',
    visitTime: `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`,
    receiptIdentity: { nameKana: kana, birthDate },
    receiptDepartment: { code: '01', departmentId: 'dep-822', name: '内科' },
    receiptPhysician: { code: 'D0001', staffId: 'd-822', displayName: '架空 医師' },
    zeroPatient: { patientId: first ? v.patientId : `p-822-${i}`, patientNumber: first ? v.raw : String(82200 + i), name: first ? v.name : `試験　患者${i}`, nameKana: kana, birthDate, hasSameKana: first, hasActiveIdentityLink: first },
    zeroEncounters: [],
    identityMatch: 'match',
    linkedEncounterId: null,
    linkedToOtherPatient: false,
  }
}

test('#822 V-01（レセコンの受付・照らし合わせる。照らし合わせるは帯2が最も高くなる患者）：1366×660 と 1366×768 で、帯・列の現在の項目・見出しの行が見え、中身を最後まで送っても残る。一覧では、選んだ行の患者と操作も残る', async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize(small)
  const v = await prepare(page)
  await page.route('**/api/billing/settings', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 }) }))
  await page.route('**/api/billing/receipt-visits?*', (route) =>
    route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ date: today(), items: Array.from({ length: 30 }, (_, i) => receiptRow(i, v)) }) }),
  )
  await page.reload()
  await nav(page).getByRole('button', { name: 'レセコンの受付' }).click()
  const main = page.getByRole('main')
  const table = main.getByRole('table')
  const row = page.getByRole('row').filter({ hasText: v.external })
  const band = page.getByRole('region', { name: '選んだ行の操作' })

  for (const size of [small, standard]) {
    const when = `L1 ${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    await expect(row).toBeVisible()
    await row.click()
    await layoutSettled(page)
    const always = (): [string, Locator][] => [
      ['帯1のログアウト', page.getByRole('banner').getByRole('button', { name: 'ログアウト' })],
      navNow(page, 'レセコンの受付'),
      ['見出し', main.getByRole('heading', { name: 'レセコンの受付', exact: true })],
      ['読んだ時刻', main.getByText(/時点の内容（レセコンから読んだ時刻）/)],
      ['［一覧を読み直す］', main.getByRole('button', { name: '一覧を読み直す' })],
      ['帯の操作', band.getByRole('button', { name: '照らし合わせる' })],
    ]
    const who: [string, string | RegExp][] = [
      ['選んだ行のレセコンの患者番号', v.external],
      ['選んだ行の患者ID', v.number],
      ['選んだ行の氏名', v.name],
    ]
    await expectSeen(at(when, always()))
    await expectText(band, who, when)
    await expectPageDoesNotScroll(page, when)
    expect(await scrollToEnd(page, table), `${when}：一覧が送れない（行が足りない）`).toBeGreaterThan(0)
    await expectSeen(at(`${when} 最後まで送った後`, [...always(), ['最後の行の患者番号', table.getByText('RS82229', { exact: true })]]))
    await expectText(band, who, `${when} 最後まで送った後`)
  }

  await band.getByRole('button', { name: '照らし合わせる' }).click()
  await expect(band2(page).getByText(v.number, { exact: true })).toBeVisible()
  const compare = page.getByRole('table', { name: /並べた表/ })
  for (const size of [small, standard]) {
    const when = `L2 ${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    await expect(compare).toBeVisible()
    const title = main.getByRole('heading', { name: 'レセコンの受付を照らし合わせる' })
    const always = (): [string, Locator][] => [...bands(page, v), navNow(page, 'レセコンの受付'), ['見出し', title], ['［レセコンの受付に戻る］', main.getByRole('button', { name: 'レセコンの受付に戻る' }).first()]]
    await expectSeen(at(when, always()))
    await expectPageDoesNotScroll(page, when)
    expect(await scrollToEnd(page, compare), `${when}：中身が送れない（見出しを留めて中身だけを送る形になっていない）`).toBeGreaterThan(0)
    await expectSeen(at(`${when} 最後まで送った後`, [...always(), ['［ZERO の受付を作る］', main.getByRole('button', { name: 'ZERO の受付を作る' })]]))
    // 受付の日時は、送った後も見出しの行にある（どの受付を照らし合わせているか）
    await expectText(main, [['受付の日時', new RegExp(`${today().replaceAll('-', '/')}.{0,12}?09:00`)]], `${when} 最後まで送った後`)
  }
})

test('#822 V-01（会計連携の設定。患者を開いていない）：1366×660 と 1366×768 で、帯1・列の現在の項目・見出しが見え、最後まで送っても残り、［設定を変える］と押せない理由が並んで見える', async ({ page }) => {
  test.setTimeout(120000)
  await page.setViewportSize(small)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  await nav(page).getByRole('button', { name: /^会計連携の設定/ }).click()
  const main = page.getByRole('main')
  for (const size of [small, standard]) {
    const when = `${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    const save = main.getByRole('button', { name: /^設定を変える/ })
    await expect(save).toBeVisible()
    const always = (): [string, Locator][] => [
      ['帯1のログアウト', page.getByRole('banner').getByRole('button', { name: 'ログアウト' })],
      navNow(page, '会計連携の設定'),
      ['見出し', main.getByRole('heading', { name: '会計連携の設定' })],
    ]
    await expectSeen(at(when, always()))
    await expectPageDoesNotScroll(page, when)
    await scrollToEnd(page, save)
    await expectSeen(at(`${when} 最後まで送った後`, [...always(), ['［設定を変える］', save]]))
    await expectText(main, [['押せない理由', '変える先を選び、理由を入れると押せます。']], `${when} 最後まで送った後`)
  }
})
