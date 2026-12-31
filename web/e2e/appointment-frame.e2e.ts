// #823（段2-5 予約を器に載せ替える。リスクA）の実装前の受入テスト（通し試験）。テスト担当が実装より先に書いた。
// 画面の試験（jsdom。src/appointments/appointmentFrame.acceptance.test.tsx）では測れない、配置・隠れ・本物のフォーカス・同じ座標の2度押しを、本物のブラウザで確かめる。
// 照らしたもの：#823 の受入条件と【画面の設計】の4・5・9節、experience-design.md 7節（V-01）、ui-guidelines.md（UI-3-10・5-6・7-2・7-6）。
// 予約の並び・状態・応答の遅れを決めて確かめるため、ブラウザの中で GET /api/appointments と予約の操作の POST の応答だけを差し替える
// （応答の形は appointments.md 7節の今の形。このチケットは API を変えない）。患者は架空の値で、サーバーには書かない。
// 本物のサーバーとの組（来院せず・取り消し・受け付け・絞り込み）は、今ある case01・case02・next-visit の通し試験が確かめる。
// 名前の頭の【回帰】は、載せ替えの前から通る試験。ほかは実装がないと落ちる。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 823（CI は ci.yml の e2e）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

type Json = Record<string, unknown>
type Box = { x: number; y: number; width: number; height: number }

const TODAY = '2026-12-15'
const YESTERDAY = '2026-12-14'
const doctor = { staffId: 'd-823', displayName: '試験 医師' }

/** 架空の予約の行。患者番号は 0082301〜（実在しない架空の値）。 */
function row(i: number, over: Json = {}): Json {
  const minutes = 9 * 60 + i * 15
  return {
    appointmentId: `a823-${i}`,
    patientId: `p823-${i}`,
    patientNumber: String(82300 + i),
    name: `試験　患者${i}`,
    nameKana: `シケン　カンジャ${'アイウエオカキクケコサシスセソタ'[i] ?? 'ン'}`,
    birthDate: `19${50 + i}-0${(i % 9) + 1}-1${i % 10}`,
    age: 76 - i,
    sex: i % 2 === 0 ? 'female' : 'male',
    hasSameKana: false,
    hasActiveIdentityLink: false,
    serviceDate: TODAY,
    startTime: `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`,
    durationMinutes: 15,
    department: { id: 'dep-1', code: '01', name: i % 3 === 0 ? '糖尿病内科' : '内科' },
    attendingPhysician: doctor,
    kind: 'consultation',
    status: 'booked',
    overdue: false,
    encounterId: null,
    cancelReasonKind: null,
    hasMemo: i % 4 === 0,
    lastSequence: 3,
    encounterMismatch: false,
    mismatchEncounterId: null,
    ...over,
  }
}

/** 氏名10字・カナ13字で、同じ読みの印のある患者（画面の設計9節の「確かめる状態」）。 */
const sameKana: Json = { name: '長谷川試　験久美子郎', nameKana: 'ハセガワシケン　クミコロウ', hasSameKana: true, birthDate: '1958-03-14', age: 68 }
/** 最も長い氏名（21字・カナ23字）。 */
const longest: Json = { name: '試験の長い名字　長い名前の患者その三十番目', nameKana: 'シケンノナガイミョウジ　ナガイナマエノカンジャ' }

/** ふつうの日：16件。5つの状態と「要確認：受付と食い違い」がある。2段の行は3割ほど。先頭（試験で選ぶ行。画面の側からは選ばない。#1409）は同じ読みの印のある予約済み。 */
function ordinaryDay(): Json[] {
  const rows = Array.from({ length: 16 }, (_, i) => row(i))
  Object.assign(rows[0] as Json, sameKana)
  Object.assign(rows[1] as Json, sameKana, { birthDate: '1961-09-02', age: 65, status: 'arrived', encounterId: 'e823-1' })
  Object.assign(rows[2] as Json, { status: 'fulfilled', encounterId: 'e823-2' })
  Object.assign(rows[3] as Json, { status: 'noshow' })
  Object.assign(rows[4] as Json, { status: 'cancelled', cancelReasonKind: 'patient_request' })
  Object.assign(rows[5] as Json, { status: 'arrived', encounterId: 'e823-5', encounterMismatch: true })
  Object.assign(rows[14] as Json, { status: 'booked' })
  Object.assign(rows[15] as Json, { status: 'arrived', encounterId: 'e823-15', encounterMismatch: true })
  return rows
}

/** 「予約日を過ぎて未処理」の一覧（12列。全行の状態が長い）。 */
const overdueList = (longName = false) => Array.from({ length: 14 }, (_, i) => row(i, { serviceDate: `2026-12-0${(i % 9) + 1}`, overdue: true, ...(i === 0 && longName ? { ...longest, hasSameKana: true } : i < 2 ? sameKana : {}) }))

function listBody(items: Json[], over: Json = {}): Json {
  return { serverToday: TODAY, serverNow: `${TODAY}T00:00:00Z`, date: TODAY, overdueCount: 14, mismatchCount: items.filter((x) => x.encounterMismatch === true).length, items, ...over }
}

type Answer = { status?: number; body?: Json; wait?: Promise<void> }

/** 予約の一覧（GET）の応答を差し替える。n は何回目の読み込みか（0 から）。 */
async function serveList(page: Page, answer: (url: URL, n: number) => Answer): Promise<void> {
  let n = 0
  await page.route(/\/api\/appointments(\?.*)?$/, async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const a = answer(new URL(route.request().url()), n++)
    await a.wait
    await route.fulfill({ status: a.status ?? 200, contentType: 'application/json', body: JSON.stringify(a.body ?? {}) })
  })
}

const serveDays = (page: Page, items: () => Json[] = ordinaryDay) =>
  serveList(page, (url) => ({ body: url.searchParams.get('view') === 'overdue' ? listBody(overdueList(items()[0]?.name === longest.name), { date: null }) : listBody(items(), { date: url.searchParams.get('date') ?? TODAY }) }))

const main = (page: Page) => page.getByRole('main')
const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const table = (page: Page) => page.getByRole('table', { name: /予約/ })
const bodyRows = (page: Page) => table(page).locator('tbody tr')
const button = (page: Page, name: string) => main(page).getByRole('button', { name, exact: true })
const loaded = (page: Page) => page.getByText(/^\d\d:\d\d 時点の内容$/)

async function openAppointments(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await nav(page).getByRole('button', { name: '予約一覧' }).click()
  await expect(loaded(page)).toBeVisible()
}

async function showOverdue(page: Page): Promise<void> {
  await button(page, '表示する').click()
  await expect(button(page, '日ごとの一覧に戻る')).toBeVisible()
  await expect(loaded(page)).toBeVisible()
  await expect(bodyRows(page).first()).toBeVisible()
}

async function boxOf(l: Locator): Promise<Box> {
  const b = await l.boundingBox()
  expect(b, '要素が画面にない').not.toBeNull()
  return b as Box
}

async function expectPageDoesNotScroll(page: Page): Promise<void> {
  const m = await page.evaluate(() => ({ h: document.documentElement.scrollHeight, w: document.documentElement.scrollWidth, innerH: window.innerHeight, innerW: window.innerWidth }))
  expect(m.h, 'ページ全体の高さが画面を超えている（一覧の区画だけがスクロールする器になっていない）').toBeLessThanOrEqual(m.innerH + 1)
  expect(m.w, 'ページ全体の幅が画面を超えている（横のはみ出しは一覧の区画の中だけにする）').toBeLessThanOrEqual(m.innerW + 1)
}

/** 一覧の区画（表のいちばん近い、スクロールする祖先）の見えている範囲。left を渡すと、その前に横の位置を決める。 */
async function listArea(page: Page, left?: 'start' | 'end'): Promise<{ left: number; right: number; top: number; bottom: number; overflow: number }> {
  return table(page).evaluate((t, to) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX + getComputedStyle(n).overflowY)) n = n.parentElement
    const el = n ?? document.documentElement
    if (to !== undefined) el.scrollLeft = to === 'end' ? el.scrollWidth : 0
    const r = el.getBoundingClientRect()
    return { left: r.left, right: r.left + el.clientWidth, top: Math.max(0, r.top), bottom: Math.min(window.innerHeight, r.top + el.clientHeight), overflow: el.scrollWidth - el.clientWidth }
  }, left)
}

/** 行ごとの、列（見出しの名前）の文字の左右の端。 */
async function textEdges(page: Page, headers: string[]): Promise<Record<string, { left: number; right: number }>[]> {
  return table(page).evaluate((t, names) => {
    const all = Array.from(t.querySelectorAll('thead th')).map((h) => h.textContent ?? '')
    return Array.from(t.querySelectorAll('tbody tr')).map((tr) =>
      Object.fromEntries(
        names.map((name) => {
          const range = document.createRange()
          range.selectNodeContents(tr.querySelectorAll('td')[all.indexOf(name)] as Element)
          const rects = Array.from(range.getClientRects()).filter((r) => r.width > 0)
          return [name, { left: Math.min(...rects.map((r) => r.left)), right: Math.max(...rects.map((r) => r.right)) }]
        }),
      ),
    )
  }, headers)
}

const onBody = (page: Page) => page.evaluate(() => document.activeElement === null || document.activeElement === document.body)

// ───────────────────────── 患者の識別と配置 ─────────────────────────

// #820（画面の設計9節・10節）：V-58 の 1920×1080 と、最も長い氏名（21字・カナ23字）が先頭の日を足した。
for (const size of [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
])
  for (const who of ['ふつうの日', '最も長い氏名の日'] as const) {
  const items = () => (who === 'ふつうの日' ? ordinaryDay() : [row(0, { ...longest, hasSameKana: true }), ...ordinaryDay().slice(1)])
  test(`#823・#820・V-01・V-58（日ごとの一覧を開いた直後）・画面の設計9節：${size.width}×${size.height}、${who}、医事職員が予約一覧を開いた直後に、帯1（職種・ロック）・帯2（空）・列の現在の項目・見出しの行・日付と絞り込みの行・列の見出し・帯の「予約を選んでいません」が、先頭の行を選んだ後には帯の患者の識別とボタンも、送らずに全部見える`, async ({ page }) => {
    await page.setViewportSize(size)
    await serveDays(page, items)
    await openAppointments(page)
    await expectPageDoesNotScroll(page)
    const banner = page.getByRole('banner')
    // 開いた直後は、どの行も選んでいない（#1409、HZ-015）。帯は文だけで、操作を出さない
    await expect(table(page).locator('tbody tr[aria-selected="true"]')).toHaveCount(0)
    expect(await hiddenBecause(band(page).getByText('予約を選んでいません。一覧の行を選んでください。', { exact: true })), '帯の文の全部が見えない').toBeNull()
    await expect(band(page).getByRole('button')).toHaveCount(0)
    await bodyRows(page).first().click()
    await expectSeen([
      ['帯1の職種', banner.getByText(/職種：/)],
      ['帯1の［ロック］', banner.getByRole('button', { name: 'ロック' })],
      ['帯2（患者を開いていない）', page.getByRole('region', { name: '開いている患者' }).getByText('患者を開いていません', { exact: true })],
      ['列の現在の項目', nav(page).locator('[aria-current="page"]')],
      ['見出し', main(page).getByRole('heading', { level: 1 })],
      ['件数', main(page).getByText(/^予約 16件（/)],
      ['時点', loaded(page)],
      ['［一覧を読み直す］', button(page, '一覧を読み直す')],
      ['要対応の件数', main(page).getByText('要対応：予約日を過ぎて未処理の予約 14件')],
      ['［表示する］', button(page, '表示する')],
      ['要確認の件数', main(page).getByText('要確認：受付と食い違いのある予約 2件')],
      ['［前の日］', button(page, '前の日')],
      ['予約の日の欄', main(page).getByLabel('予約の日')],
      ['［次の日］', button(page, '次の日')],
      ['［今日］', button(page, '今日')],
      ['担当医の欄', main(page).getByLabel('担当医')],
      ['列の見出し「患者ID」', table(page).getByRole('columnheader', { name: '患者ID' })],
      ['列の見出し「状態」', table(page).getByRole('columnheader', { name: '状態' })],
      ...['患者を開いて受け付ける', '患者を開く', '来院せずにする', '予約を取り消す'].map((name): [string, Locator] => [`帯の［${name}］`, band(page).getByRole('button', { name, exact: true })]),
    ])
    await expect(nav(page).locator('[aria-current="page"]')).toHaveText('予約一覧')
    // 選んだ行（先頭。準備した値）の識別の文が、全部見えている
    const sentence = band(page).getByText(/^選んだ行：患者ID 0082300/)
    const identity = who === 'ふつうの日' ? '長谷川試　験久美子郎（ハセガワシケン　クミコロウ）　1958/03/14（満68歳）' : `${longest.name as string}（${longest.nameKana as string}）　1950/01/10（満76歳）`
    await expect(sentence).toContainText(`選んだ行：患者ID 0082300　${identity}　女　本日 09:00〜09:15`)
    expect(await hiddenBecause(sentence), '帯の識別の文の全部が見えない').toBeNull()

    for (const f of await bodyRows(page).first().locator('td').evaluateAll((tds) => tds.map((td) => getComputedStyle(td).fontSize))) expect(f, '一覧の文字の大きさ（VD-3-2）').toBe('16px')

    // 行の数（8行・6行）は画面の設計で【推測】の数なので、期待値にせず測った数だけを残す（実装者が撮影で数えて PR に書く）
    const area = await listArea(page)
    const head = await boxOf(table(page).locator('thead tr'))
    const rows = await bodyRows(page).evaluateAll((trs) => trs.map((tr) => tr.getBoundingClientRect()).map((r) => ({ top: r.top, bottom: r.bottom })))
    const seen = rows.filter((r) => r.top >= head.y + head.height - 1 && r.bottom <= area.bottom + 1).length
    test.info().annotations.push({ type: '行の数', description: `${size.width}×${size.height} ${who}：全部見えている行 ${seen}行` })
    console.log(`計測 #823 ${size.width}×${size.height} ${who}：全部見えている行 ${seen}行`)
  })
}

for (const size of [
  { width: 1366, height: 768, mustPin: true },
  { width: 1366, height: 660, mustPin: true },
  { width: 1920, height: 1080, mustPin: true },
  { width: 1093, height: 614, mustPin: false }, // 1366×768 を 125% に拡大した幅
])
  for (const who of ['ふつうの日', '最も長い氏名の日'] as const) {
  const items = () => (who === 'ふつうの日' ? ordinaryDay() : [row(0, { ...longest, hasSameKana: true }), ...ordinaryDay().slice(1)])
  // 最も長い氏名では、1366 の幅で留められるかは氏名の幅しだい（画面の設計④の「覆わない指定」が決める）。どちらになっても全部読めることを確かめる。
  const mustPin = size.mustPin && who === 'ふつうの日'
  test(`#823・HZ-010・HZ-201：${size.width}×${size.height}、${who}（V-58 の状態の列。#820）で、日ごと・「予約日を過ぎて未処理」のどちらの一覧でも、状態の文字は、患者の列（患者ID〜性別）を覆わずに右の端で全部読めるか、「状態の列は右にあります」と出て右へ送ると患者ID・氏名・カナと一緒に全部読める`, async ({ page }) => {
    await page.setViewportSize({ width: size.width, height: size.height })
    await serveDays(page, items)
    await openAppointments(page)
    const patientColumns = ['患者ID', '氏名', 'カナ', '生年月日（年齢）', '性別']
    for (const which of ['日ごと', '予約日を過ぎて未処理'] as const) {
      if (which === '予約日を過ぎて未処理') await showOverdue(page)
      await expectPageDoesNotScroll(page)
      const notice = page.getByText('状態の列は右にあります（横に送ると見えます）')
      const start = await listArea(page, 'start')
      const pinned = (await table(page).getAttribute('data-sticky-end')) === 'pinned'
      test.info().annotations.push({ type: '状態の列', description: `${which} ${size.width}：${pinned ? '留めている' : '留めていない'}、横のはみ出し ${start.overflow}px` })
      console.log(`計測 #823 ${which} ${size.width}×${size.height}：状態の列を${pinned ? '留めている' : '留めていない'}、横のはみ出し ${start.overflow}px`)
      if (mustPin && which === '日ごと') expect(pinned, '1366 の幅の日ごとの一覧で、状態の列を右の端に留めていない').toBe(true)
      await expect(notice).toHaveCount(pinned ? 0 : 1)
      if (!pinned) expect(await hiddenBecause(notice)).toBeNull()

      const area = pinned ? start : await listArea(page, 'end')
      const compared = pinned ? patientColumns : ['患者ID', '氏名', 'カナ']
      const rows = await textEdges(page, [...compared, '状態'])
      expect(rows.length).toBeGreaterThanOrEqual(14)
      rows.forEach((r, i) => {
        const state = r['状態'] as { left: number; right: number }
        expect(state.right, `${which} 行 ${i + 1}：状態の文字が一覧の右の端で切れている`).toBeLessThanOrEqual(area.right + 1)
        for (const name of compared) {
          const c = r[name] as { left: number; right: number }
          expect(c.left, `${which} 行 ${i + 1}：「${name}」が一覧の左の端で切れている`).toBeGreaterThanOrEqual(area.left - 1)
          expect(c.right, `${which} 行 ${i + 1}：状態の列が「${name}」の文字に掛かっている`).toBeLessThanOrEqual(state.left + 1)
        }
      })
    }
  })
}

test('#823・HZ-010・UI-2-6：1366×660 で、↓で一覧の下の端まで行を移っても（理由の文のない行・ある行・食い違いの行）、帯の上端とボタンの縦の位置・左端のボタン・［予約を取り消す］の位置が動かず、選んだ行は帯に隠れず、帯の患者は選んだ行の患者', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await serveDays(page)
  await openAppointments(page)
  const count = await bodyRows(page).count()
  await bodyRows(page).first().click()
  let reference: { top: number; y: number; left: number; cancel: number } | null = null
  for (let i = 0; i < count; i++) {
    if (i > 0) await page.keyboard.press('ArrowDown')
    const id = `00${82300 + i}`
    const selected = table(page).locator('tbody tr[aria-selected="true"]')
    await expect(selected).toHaveCount(1)
    await expect(selected).toContainText(id)
    await expect(band(page)).toContainText(`選んだ行：患者ID ${id}`)

    const bandBox = await boxOf(band(page))
    const boxes = await band(page).getByRole('button').evaluateAll((bs) => bs.map((b) => b.getBoundingClientRect()).map((r) => ({ x: r.x, y: r.y, height: r.height })))
    const middles = boxes.map((b) => b.y + b.height / 2)
    expect(Math.max(...middles) - Math.min(...middles), `行 ${i + 1}：帯のボタンが2段に折れている`).toBeLessThanOrEqual(4)
    const cancel = band(page).getByRole('button', { name: '予約を取り消す' })
    const now = { top: bandBox.y, y: (boxes[0] as Box).y, left: (boxes[0] as Box).x, cancel: (await cancel.count()) === 0 ? null : (await boxOf(cancel)).x }
    if (reference === null) reference = { ...now, cancel: now.cancel as number }
    expect(Math.abs(now.top - reference.top), `行 ${i + 1}：帯の上端が動いた`).toBeLessThanOrEqual(1)
    expect(Math.abs(now.y - reference.y), `行 ${i + 1}：帯のボタンの縦の位置が動いた`).toBeLessThanOrEqual(1)
    expect(Math.abs(now.left - reference.left), `行 ${i + 1}：左端のボタンの位置が動いた`).toBeLessThanOrEqual(1)
    if (now.cancel !== null) expect(Math.abs(now.cancel - reference.cancel), `行 ${i + 1}：［予約を取り消す］の位置が動いた`).toBeLessThanOrEqual(1)

    // 選んだ行の全体が、列の見出しより下・帯より上に見えている
    const area = await listArea(page)
    const head = await boxOf(table(page).locator('thead tr'))
    const r = await boxOf(selected)
    expect(r.y, `行 ${i + 1}：選んだ行が列の見出しに隠れている`).toBeGreaterThanOrEqual(head.y + head.height - 1)
    expect(r.y + r.height, `行 ${i + 1}：選んだ行が一覧の下の端・帯に隠れている`).toBeLessThanOrEqual(Math.min(area.bottom, bandBox.y) + 1)
  }
})

// ───────────────────────── 予約の窓 ─────────────────────────

test('#823・UI-5-1・HZ-201：1366×660 で、最も長い氏名の患者の本日の予約を取り消す窓は、開いた直後・送信中・結果が分からない間のどの時点でも、患者・予約・元に戻せないこと・ボタンが送らずに全部見える', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await serveDays(page, () => [row(0, longest), ...ordinaryDay().slice(1)])
  let release: () => void = () => undefined
  const hold = new Promise<void>((r) => (release = r))
  await page.route('**/api/appointments/*/cancel', async (route) => {
    await hold
    await route.fulfill({ status: 500, contentType: 'application/json', body: '{}' })
  })
  await openAppointments(page)
  await bodyRows(page).first().click()
  await band(page).getByRole('button', { name: '予約を取り消す' }).click()
  const dialog = page.getByRole('dialog', { name: '予約を取り消す' })
  const always = (): [string, Locator][] => [
    ['氏名', dialog.getByText(longest.name as string, { exact: true })],
    ['カナ', dialog.getByText(new RegExp(`^（?${(longest.nameKana as string).replace('　', '\\s')}）?$`))],
    ['患者ID', dialog.getByText(/^(患者ID\s*)?0082300$/)],
    ['生年月日と年齢', dialog.getByText(/1950\/01\/10（満76歳）/)],
    ['対象の予約と状態', dialog.getByText(/^予約：2026\/12\/15/)],
    ['元に戻せないこと', dialog.getByText(/^取り消した予約は元に戻せません。/)],
    ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
  ]
  await expect(dialog).toBeVisible()
  await expectSeen([...always(), ['押せない理由', dialog.getByText('理由の種類を選ぶと［取り消す］を押せます')], ['［取り消す］', dialog.getByRole('button', { name: '取り消す', exact: true })]])

  await dialog.getByLabel('登録の誤り').click()
  await dialog.getByRole('button', { name: '取り消す', exact: true }).click()
  await expect(dialog.getByRole('button', { name: '取り消しています…' })).toBeVisible()
  await expectSeen([...always(), ['［取り消しています…］', dialog.getByRole('button', { name: '取り消しています…' })]])

  release()
  await expect(dialog.getByRole('button', { name: '取り消したか確かめる' })).toBeVisible()
  await expectSeen([...always(), ['失敗の知らせ', dialog.getByText(/取り消せたかどうか確かめられませんでした/)], ['［取り消したか確かめる］', dialog.getByRole('button', { name: '取り消したか確かめる' })]])
})

for (const c of [
  { ap: 'AP4', opener: '来院せずにする', title: '来院せずにする', run: '来院せずにする', op: 'no-show', status: 'booked', type: 'appointment-changed', reason: /一覧を読んだ後に変更されています/ },
  { ap: 'AP5', opener: '予約を取り消す', title: '予約を取り消す', run: '取り消す', op: 'cancel', status: 'booked', type: 'appointment-changed', reason: /一覧を読んだ後に変更されています/ },
  { ap: 'AP5（来院済み）', opener: '予約を取り消す', title: '予約を取り消す', run: '取り消す', op: 'cancel', status: 'booked', type: 'appointment-arrived', reason: /来院済みのため取り消せません/ },
  { ap: 'AP6', opener: '来院せずを戻す', title: '来院せずを戻す', run: '来院せずを戻す', op: 'revert-no-show', status: 'noshow', type: 'appointment-changed', reason: /一覧を読んだ後に変更されています/ },
]) {
  test(`#823・${c.ap}・UI-5-6：実行を押した同じ座標を、409 の応答の前・150ms 後・一覧の読み直しの後にもう一度押しても、窓は閉じず、断られた理由と患者が読め、送信は1回だけで、実行のボタンがあった右の端にボタンを置かない`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 660 })
    let lists = 0
    await serveList(page, () => {
      lists++
      return { body: listBody([row(0, { ...sameKana, status: c.status }), ...ordinaryDay().slice(1)]) }
    })
    let release: () => void = () => undefined
    const hold = new Promise<void>((r) => (release = r))
    let sent = 0
    await page.route(`**/api/appointments/*/${c.op}`, async (route) => {
      sent++
      await hold
      await route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: `urn:zero:problem:${c.type}`, title: 'x', status: 409, appointmentStatus: 'arrived', encounterId: 'e823-9' }) })
    })
    await openAppointments(page)
    await bodyRows(page).first().click()
    await band(page).getByRole('button', { name: c.opener }).click()
    const dialog = page.getByRole('dialog', { name: c.title })
    if (c.op === 'cancel') await dialog.getByLabel('登録の誤り').click()
    const box = await boxOf(dialog.getByRole('button', { name: c.run, exact: true }))
    // ボタンの中央と左右の端の近く（窓が伸び縮みして位置がずれても、当たる所を見落とさない）
    const points = [0.5, 0.15, 0.85].map((f) => [box.x + box.width * f, box.y + box.height / 2] as const)
    const pressSamePlace = async () => {
      for (const [x, y] of points) await page.mouse.click(x, y)
    }
    const before = lists
    await page.mouse.click(points[0]?.[0] as number, points[0]?.[1] as number)
    await expect.poll(() => sent).toBe(1)
    await pressSamePlace() // 応答の前
    release()
    await expect(dialog.getByText(c.reason)).toBeVisible()
    await page.waitForTimeout(150)
    await pressSamePlace() // 応答の 150ms 後
    await expect.poll(() => lists, { message: '断られた後に後ろの一覧を読み直していない' }).toBeGreaterThan(before)
    await page.waitForTimeout(300)
    await pressSamePlace() // 読み直しの後
    await expect(dialog, '2度目の押しで窓が閉じた').toBeVisible()
    await expectSeen([['断られた理由', dialog.getByText(c.reason)], ['患者ID', dialog.getByText(/^(患者ID\s*)?0082300$/)], ['［閉じる］', dialog.getByRole('button', { name: '閉じる' })]])
    expect(sent, '送信が2回になった').toBe(1)
    // 窓が伸び縮みして同じ座標から外れただけで通ったことにしない：実行のボタンがあった横の範囲（右の端）に、押せるボタンを置いていない（UI-5-6）
    const names = c.type === 'appointment-arrived' ? ['閉じる', '受付一覧で見る'] : ['閉じる']
    for (const name of names) {
      const b = await boxOf(dialog.getByRole('button', { name, exact: true }))
      expect(b.x + b.width, `［${name}］が、直前に押した実行のボタンの場所（右の端）に出ている`).toBeLessThanOrEqual(box.x)
    }
  })
}

// ───────────────────────── フォーカスと Tab の順 ─────────────────────────

for (const name of ['一覧を読み直す', '前の日', '次の日', '今日', '表示する', '日ごとの一覧に戻る'] as const) {
  test(`#823・UI-7-6：本物のブラウザで［${name}］を押した後、読み込み中も、読んだ後（行がある・0件・失敗）も、フォーカスが body に落ちない`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 768 })
    let next: 'ふつう' | '行がある' | '0件' | '失敗' = 'ふつう'
    let release: () => void = () => undefined
    let hold: Promise<void> | undefined
    await serveList(page, (url) => {
      const overdue = url.searchParams.get('view') === 'overdue'
      const items = next === '0件' ? [] : overdue ? overdueList() : ordinaryDay()
      const body = listBody(items, { date: overdue ? null : (url.searchParams.get('date') ?? TODAY) })
      return next === 'ふつう' ? { body } : { status: next === '失敗' ? 500 : 200, body, wait: hold }
    })
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    for (const result of ['行がある', '0件', '失敗'] as const) {
      next = 'ふつう'
      await nav(page).getByRole('button', { name: '受付一覧' }).click()
      await nav(page).getByRole('button', { name: '予約一覧' }).click()
      await expect(loaded(page)).toBeVisible()
      if (name === '日ごとの一覧に戻る') await showOverdue(page)
      hold = new Promise<void>((r) => (release = r))
      next = result
      await button(page, name).click()
      await expect(page.getByText('読み込んでいます…', { exact: true })).toBeVisible()
      expect(await onBody(page), `${result}：読み込み中`).toBe(false)
      release()
      await expect(page.getByText(result === '失敗' ? /時点の内容（読み直しに失敗）$/ : /^\d\d:\d\d 時点の内容$/)).toBeVisible()
      await page.waitForTimeout(100)
      expect(await onBody(page), `${result}：読んだ後`).toBe(false)
    }
  })
}

test('#823・UI-7-2（画面の設計4節）：Tab は、一覧を読み直す → 表示する → 前の日 → 予約の日 → 次の日 → 今日 → 担当医 → 一覧の行（止まりは1つ）→ 帯のボタン の順に進む', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await serveDays(page)
  await openAppointments(page)
  // 担当医の欄は一覧とは別の読み出し（/api/reception/options）が届いてから出る。出る前に Tab を始めると止まりから抜ける（#1589）
  await expect(main(page).getByLabel('担当医')).toBeVisible()
  await button(page, '一覧を読み直す').focus()
  const stops: string[] = []
  for (let i = 0; i < 16; i++) {
    stops.push(
      await page.evaluate(() => {
        const el = document.activeElement
        if (el === null || el === document.body) return '（body）'
        if (el.tagName === 'TR') return '一覧の行'
        if (el instanceof HTMLInputElement || el instanceof HTMLSelectElement) return el.labels?.[0]?.textContent?.trim() ?? ''
        return el.tagName === 'BUTTON' ? (el.textContent ?? '') : `（${el.tagName}）`
      }),
    )
    if (stops.at(-1) === '予約を取り消す') break
    await page.keyboard.press('Tab')
  }
  // スクロールする区画そのものの止まり（ブラウザが足すことがある）は数えない
  expect(stops.filter((s) => !s.startsWith('（'))).toEqual(['一覧を読み直す', '表示する', '前の日', '予約の日', '次の日', '今日', '担当医', '一覧の行', '患者を開いて受け付ける', '患者を開く', '来院せずにする', '予約を取り消す'])
})

test('【回帰】#823・HZ-010：日付を変えて読み込む間に帯のボタンを押しても、前の日の患者を開かない。読んだ後は、前の日の患者も新しい日の患者も選ばれない（#1409）', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  let release: () => void = () => undefined
  const hold = new Promise<void>((r) => (release = r))
  await serveList(page, (url) => {
    const date = url.searchParams.get('date')
    return date === YESTERDAY ? { body: listBody([row(9, { serviceDate: YESTERDAY, status: 'noshow' })], { date }), wait: hold } : { body: listBody(ordinaryDay()) }
  })
  const opened: string[] = []
  page.on('request', (r) => {
    if (/\/api\/patients\/p823-/.test(r.url())) opened.push(r.url())
  })
  await openAppointments(page)
  await bodyRows(page).first().click()
  const open = await boxOf(band(page).getByRole('button', { name: '患者を開く', exact: true }))
  await button(page, '前の日').click()
  await expect(page.getByText('読み込んでいます…', { exact: true })).toBeVisible()
  await page.mouse.click(open.x + open.width / 2, open.y + open.height / 2)
  release()
  await expect(loaded(page)).toBeVisible()
  await expect(bodyRows(page)).toContainText(['0082309'])
  await expect(table(page).locator('tbody tr[aria-selected="true"]')).toHaveCount(0)
  await expect(band(page)).toContainText('予約を選んでいません。')
  await expect(band(page)).not.toContainText('00823')
  expect(opened).toEqual([])
})
