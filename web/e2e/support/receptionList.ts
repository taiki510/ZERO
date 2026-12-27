// 受付一覧（画面R1）の配置を本物のブラウザで測る通し試験の、共通の部品：架空の一覧の日と、区画・ます・覆いの測り方。
// reception-first-view.e2e.ts（#872・#965）にあったものを、中身を変えずに移した（#1310。reception-billing-column.e2e.ts と分け合い、測り方の写しを作らない）。
// 移したときに変えたのは identityColumns だけ（氏名とカナが1つの列でも2つの列でも、同じ中身を確かめる）。生年月日・年齢・性別は「生年月日・性別」の1つの列で測る（#1310 の画面の設計の D 案）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect } from './test.ts'
import { loginByScreen } from './devApp.ts'
import { layoutSettled } from './layout.ts'

export type Json = Record<string, unknown>

export const notSubmitted = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

/**
 * 架空の受付の行。番号は 0087201〜（実在しない架空の値）。受付の時刻は今から 2時間前〜20分前にする
 * （待ちの列の幅を、流す日によらず、ふだんの日と同じ「1時間52分」程度にする。日付を決めると、日がたつほど待ちの文字が長くなる）。
 */
export function row(i: number, over: Json = {}): Json {
  const at = new Date(Date.now() - (120 - i * 7) * 60_000)
  return {
    encounterId: `e872-${String(i).padStart(2, '0')}`,
    status: 'accepted',
    patientId: `p872-${String(i).padStart(2, '0')}`,
    patientNumber: String(87200 + i),
    name: `試験　患者${i}`,
    nameKana: `シケン　カンジャ${'アイウエオカキクケコサシスセソ'[i] ?? 'ン'}`,
    birthDate: `19${50 + i}-0${(i % 9) + 1}-1${i % 10}`,
    age: 76 - i,
    sex: i % 2 === 0 ? 'female' : 'male',
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: at.toISOString(),
    department: { id: 'dep-1', code: '01', name: i % 3 === 0 ? '糖尿病内科' : '内科' },
    attendingPhysician: { staffId: 'd-872', displayName: '試験 医師' },
    visitKind: i % 4 === 0 ? 'first' : 'return',
    billing: notSubmitted,
    recordsAllVoided: false,
    appointmentId: i % 2 === 0 ? `a872-${i}` : null,
    labDueCount: i % 3 === 0 ? 1 : 0,
    eligibility: (['verified', 'none', 'not_verified', 'incomplete'] as const)[i % 4],
    insuranceSelected: i % 5 !== 0,
    ...over,
  }
}

/**
 * 印の多い日（reception-frame.e2e.ts の busyDay と同じ混ざり方）に、同じ読みの2人（HZ-010、CASE-01 の P1・P1′ の形）と、
 * 印のいちばん多い行（要対応：記録はすべて取消・本日の検査あり・資格確認：確認できなかった・保険：未選択）と、取消の行と、長い会計連携の文の行を足した日。
 */
export function markedDay(): Json[] {
  const rows = Array.from({ length: 13 }, (_, i) => row(i + 1))
  Object.assign(rows[1] as Json, { name: '試験　太郎', nameKana: 'シケン　タロウ', hasSameKana: true })
  Object.assign(rows[2] as Json, { name: '試験　太朗', nameKana: 'シケン　タロウ', hasSameKana: true, birthDate: '1975-05-05' })
  Object.assign(rows[3] as Json, { hasActiveIdentityLink: true, status: 'examination_finished', recordsAllVoided: true, labDueCount: 2, eligibility: 'incomplete', insuranceSelected: false })
  Object.assign(rows[4] as Json, { status: 'settled', billing: { ...notSubmitted, status: 'accepted' } })
  Object.assign(rows[5] as Json, { status: 'awaiting_billing', billing: { ...notSubmitted, status: 'unknown', needsInquiry: true } })
  Object.assign(rows[6] as Json, { status: 'examination_finished' })
  Object.assign(rows[7] as Json, { status: 'cancelled' })
  Object.assign(rows[8] as Json, { status: 'examination_finished', recordsAllVoided: true, labDueCount: 1, eligibility: 'not_verified', insuranceSelected: false })
  return rows
}

/**
 * 患者を見分ける列が最も押し出されやすい日（PR #872 の画面の確認の必須 M1・M2。experience-design.md 10節）：markedDay に、
 * 氏名が全角10字・カナが13字の同じ読みの2人（片方に同一人物の疑いの印。取り違えの印が氏名のますに2つ並ぶ）と、カナ12字の患者を足した日。
 * 氏名・カナの列が広がり、今の形の状態の列は 1366×768 の区画に患者を見分ける列と両方は入らない。表は状態の列を狭める形で留める。
 */
export function longNameDay(): Json[] {
  const rows = markedDay()
  Object.assign(rows[10] as Json, { name: '架空川原　美知恵莉子', nameKana: 'カクウガワ　ジュンイチロウ', hasSameKana: true, hasActiveIdentityLink: true })
  Object.assign(rows[11] as Json, { name: '架空河原　美知恵莉子', nameKana: 'カクウガワ　ジュンイチロウ', hasSameKana: true, birthDate: '1962-02-12' })
  Object.assign(rows[12] as Json, { name: '試験川　花子', nameKana: 'ハセガワ　ジュンイチロウ', eligibility: 'not_verified', recordsAllVoided: true, labDueCount: 1, insuranceSelected: false })
  return rows
}

/** カナ22字の患者もいる、患者を見分ける列が最も押し出されやすい日（#965）。 */
export function longKanaDay(): Json[] {
  const rows = longNameDay()
  Object.assign(rows[9] as Json, { name: '架空山　太郎', nameKana: 'カクウヤマ　タロウノスケカズヒコ' })
  Object.assign(rows[8] as Json, { name: '架空川原　美知恵莉子', nameKana: 'カクウガワ　ミチエリコノスケサブロウ', hasSameKana: true, hasActiveIdentityLink: true })
  return rows
}

export async function serveList(page: Page, items: Json[]): Promise<void> {
  await page.route('**/api/encounters', async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const now = new Date()
    const serviceDate = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(now)
    return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ serviceDate, serverNow: now.toISOString(), items }) })
  })
}

export const table = (page: Page) => page.getByRole('table', { name: /本日の受付/ })
export const bodyRows = (page: Page) => table(page).locator('tbody tr')

export async function openReception(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  if (!(await page.getByRole('heading', { name: '受付一覧', exact: true }).isVisible())) {
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  }
  await expect(page.getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
  await expect(bodyRows(page)).toHaveCount(markedDay().length)
}

/**
 * 縦と横のスクロールバーが幅と高さを取る場合に当てる（Windows の Chrome では約17px。ヘッドレスの Chromium はスクロールバーを描かない）。
 * 一覧の区画の右と下に 17px の枠を足して、見える幅と高さ（clientWidth・clientHeight）をスクロールバーの分だけ狭める。
 */
export const scrollbarPx = 17
export async function takeScrollbarSpace(page: Page): Promise<void> {
  const before = (await listArea(page)).clientWidth
  await table(page).evaluate((t, px) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
    if (n === null) return
    n.style.borderRight = `${px}px solid rgb(200 200 200)`
    n.style.borderBottom = `${px}px solid rgb(200 200 200)`
  }, scrollbarPx)
  await expect.poll(async () => (await listArea(page)).clientWidth, 'スクロールバーの分だけ区画の見える幅が狭まらない').toBe(before - scrollbarPx)
  // 表は大きさの変わった次の描画の前に留める形を決め直す（Table の useStickyEndPinned）。その描き直しが済むまで待つ
  await layoutSettled(page)
}

/** 列の名前から、行のますの番号を引く（列の並びが変わっても、試験が別の列を見ないように）。 */
export async function columnIndex(page: Page, header: string): Promise<number> {
  const headers = await table(page).locator('thead th').allTextContents()
  const index = headers.indexOf(header)
  expect(index, `列「${header}」がない`).toBeGreaterThanOrEqual(0)
  return index
}

/** 患者を見分ける、左に留める列：患者ID・氏名・カナ（#1310 の D 案で2列のまま。1つの列「氏名・カナ」にまとめた版でも同じ中身を見る）。 */
export async function identityColumns(page: Page): Promise<[string, number][]> {
  const headers = await table(page).locator('thead th').allTextContents()
  const names = headers.includes('氏名・カナ') ? ['患者ID', '氏名・カナ'] : ['患者ID', '氏名', 'カナ']
  const columns: [string, number][] = []
  for (const name of names) columns.push([name, await columnIndex(page, name)])
  return columns
}

export type Area = { left: number; right: number; top: number; bottom: number; scrollLeft: number; scrollWidth: number; clientWidth: number }

/** 一覧の区画（横にスクロールする、表のいちばん近い祖先）の、見えている範囲（列の見出しの下から。スクロールバー・枠を除く）。 */
export async function listArea(page: Page): Promise<Area> {
  return table(page).evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
    const el = n ?? document.documentElement
    const r = el.getBoundingClientRect()
    const left = r.x + el.clientLeft
    // 上に留まるのは見出しのます（th）で、thead は一覧を縦に送ると上へ流れる。留まっているますの下の端から測る（#1310）
    const head = (t as HTMLTableElement).tHead?.rows[0]?.cells[0]?.getBoundingClientRect()
    return { left, right: left + el.clientWidth, top: head?.bottom ?? r.y, bottom: r.y + el.clientTop + el.clientHeight, scrollLeft: el.scrollLeft, scrollWidth: el.scrollWidth, clientWidth: el.clientWidth }
  })
}

/** 一覧の区画を、横の位置はそのままに、i 行目が列の見出しのすぐ下に来るまで縦に送る。 */
export async function scrollRowToTop(page: Page, i: number): Promise<void> {
  await bodyRows(page)
    .nth(i)
    .evaluate((tr) => {
      const t = tr.closest('table') as HTMLTableElement
      let n: HTMLElement | null = t.parentElement
      while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
      if (n === null) return
      const head = t.tHead?.getBoundingClientRect().height ?? 0
      n.scrollTop = Math.max(0, (tr as HTMLElement).offsetTop - head)
    })
}

export type Position = 'start' | 'birth' | 'status' | 'end'
export const positionNames: Record<Position, string> = {
  start: '横に送る前の位置',
  birth: '生年月日・性別の列が左に留めた列のすぐ右に来るまで送った位置',
  status: '状態の列の右の端が区画の右の端に来るまで送った位置',
  end: '右の端まで送った位置',
}

/**
 * 一覧の区画を横に送る。列の本来の位置は、見出しの行のますの幅を左から足して測る（留めた列は描く位置が動くため）。
 * birth：左に留めた列（患者ID・氏名・カナ）が左の端に留まり、生年月日・性別の列がそのすぐ右に来る位置（その列の本来の左の端 − 留めた列の幅の和）。
 * status：状態の列の本来の右の端が、区画の右の端に来る位置。
 */
export async function scrollAcross(page: Page, to: Position): Promise<void> {
  await table(page).evaluate((t, where) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
    if (n === null) return
    if (where === 'start') n.scrollLeft = 0
    else if (where === 'end') n.scrollLeft = n.scrollWidth
    else {
      let x = 0
      let stuck = 0
      let birthLeft = 0
      let statusRight = 0
      for (const th of Array.from((t as HTMLTableElement).tHead?.rows[0]?.cells ?? [])) {
        const w = th.getBoundingClientRect().width
        if (th.textContent === '生年月日・性別') birthLeft = x
        if (th.dataset.sticky !== undefined) stuck += w
        x += w
        if (th.textContent === '状態') statusRight = x
      }
      n.scrollLeft = Math.max(0, where === 'birth' ? birthLeft - stuck : statusRight - n.clientWidth)
    }
  }, to)
}

/**
 * 要素の文字の範囲が区画の中に横も縦も入り、その左の端・真ん中・右の端の点（縦は真ん中）を指したときに、その要素自身が当たる
 * （ほかの列のますや区画の外のもの（選んだ行の帯など）に覆われていない）。右の端だけが覆われた場合も落とす（PR #872 の S2 の直すこと3）。
 */
export async function seenInArea(l: Locator, area: Area): Promise<{ inside: boolean; onTop: boolean; x: number; right: number }> {
  return l.evaluate(
    (el, a) => {
      const range = document.createRange()
      range.selectNodeContents(el)
      const r = range.getBoundingClientRect()
      const inside = r.width > 0 && r.x >= a.left - 1 && r.right <= a.right + 1 && r.y >= a.top - 1 && r.bottom <= a.bottom + 1
      // 折り返して2行以上になった文字（カナ。#965）は、行ごとの矩形で点を指す
      const lines = Array.from(range.getClientRects()).filter((q) => q.width > 0 && q.height > 0)
      const onTop = (lines.length > 0 ? lines : [r]).every((q) =>
        [q.x + 1, q.x + q.width / 2, q.right - 1].every((x) => {
          const hit = document.elementFromPoint(x, q.y + q.height / 2)
          return hit !== null && el.contains(hit)
        }),
      )
      return { inside, onTop, x: Math.round(r.x - a.left), right: Math.round(r.right - a.left) }
    },
    area,
  )
}

/** 要素の下の端が区画の見える範囲に入るまで、一覧の区画を縦に送る（入っていれば送らない）。 */
async function scrollBottomIntoArea(l: Locator, area: Area): Promise<void> {
  await l.evaluate((el, bottom) => {
    let n: HTMLElement | null = (el.closest('table') as HTMLTableElement).parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    if (n !== null) n.scrollTop += Math.max(0, Math.ceil(el.getBoundingClientRect().bottom - bottom))
  }, area.bottom)
}

/** 要素の文字の1行目の、左の端・真ん中・右の端の点（縦は字の真ん中）が、列の見出しにもほかの列にも覆われていない。 */
async function firstLineOnTop(l: Locator): Promise<boolean> {
  return l.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const lines = Array.from(range.getClientRects()).filter((q) => q.width > 0 && q.height > 0)
    const top = Math.min(...lines.map((q) => q.y))
    const first = lines.filter((q) => q.y < top + 4)
    return (
      first.length > 0 &&
      first.every((q) =>
        [q.x + 1, q.x + q.width / 2, q.right - 1].every((x) => {
          const hit = document.elementFromPoint(x, q.y + q.height / 2)
          return hit !== null && el.contains(hit)
        }),
      )
    )
  })
}

/** 行の全部が一度に見えることを求める画面の幅（V-05 の行の数の対象。1366×768・1366×660・1920×1080）。これより狭い画面・拡大では、高い行を縦に送って読む。 */
const fullRowWidth = 1366

/**
 * すべての行について、患者を見分ける列（患者ID・氏名・カナ、birth のときは生年月日・性別も）のますの文字と取り違えの印が見え、
 * status のときは状態のラベルと状態の列のすべての印も見えることを確かめる。
 * 行を列の見出しのすぐ下に合わせて、一度に見る。ただし 1366 より狭い画面（125% の拡大の 1093×614 など）で、行が一覧の見える高さを超えるときは、
 * 状態のラベルと印を1つずつ、下の端が見えるまで縦に送って確かめ、その同じ位置で患者ID と氏名の1行目も見えていることを求める
 * （印を別の行の患者のものと読まないため。HZ-010。#1310 の画面の設計の相談への答え2の3節。同時に見えない高さになったら、緩めずに画面の設計へ戻す）。
 */
export async function expectRowsSeen(page: Page, label: string, check: { birth: boolean; status: boolean }): Promise<void> {
  const status = await columnIndex(page, '状態')
  const identity = await identityColumns(page)
  if (check.birth) identity.push(['生年月日・性別', await columnIndex(page, '生年月日・性別')])
  const count = await bodyRows(page).count()
  for (let i = 0; i < count; i++) {
    await scrollRowToTop(page, i)
    const area = await listArea(page)
    const r = bodyRows(page).nth(i)
    const height = (await r.boundingBox())?.height ?? Number.NaN
    const tall = height > area.bottom - area.top + 1
    if (tall) expect(page.viewportSize()?.width ?? 0, `${label}：行 ${i + 1} の高さ ${Math.round(height)}px が、一覧の見える高さ ${Math.round(area.bottom - area.top)}px を超える`).toBeLessThan(fullRowWidth)
    /** 状態の列の中のもの（l）が見える。高い行では、縦に送って、患者ID・氏名と一緒に見る。 */
    const seenWithPatient = async (l: Locator, what: string) => {
      if (tall) {
        await scrollRowToTop(page, i)
        await scrollBottomIntoArea(l, area)
        for (const [name, c] of identity.filter(([name]) => name === '患者ID' || name.startsWith('氏名'))) {
          expect(await firstLineOnTop(r.locator('td').nth(c)), `${label}：行 ${i + 1} の${what}が見えるまで縦に送ると、「${name}」の1行目が見えない`).toBe(true)
        }
      }
      const seen = await seenInArea(l, area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の${what}が見えない（${seen.x}〜${seen.right}px。行の高さ ${height.toFixed(1)}px・一覧の見える高さ ${(area.bottom - area.top).toFixed(1)}px）`).toBe(true)
    }
    // 患者を見分ける列（取り違えの印を含む）を、状態の列も、ほかの列も覆っていない
    for (const [name, c] of identity) {
      const seen = await seenInArea(r.locator('td').nth(c), area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の「${name}」のますの文字が見えない、または覆われている（${seen.x}〜${seen.right}px）`).toBe(true)
    }
    for (const id of await r.locator('[data-mark="identity"]').all()) {
      const seen = await seenInArea(id, area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の取り違えの印が見えない（${seen.x}〜${seen.right}px）`).toBe(true)
    }
    if (!check.status) continue
    const cell = r.locator('td').nth(status)
    // 1段目：受付の状態のラベル（取消の行は「取消」。UI-4-3）
    const stateLabel = cell.locator('[data-state]')
    await expect(stateLabel, `${label}：行 ${i + 1} に状態のラベルがない`).toHaveCount(1)
    await seenWithPatient(stateLabel, `状態のラベル「${await stateLabel.textContent()}」`)
    // 2段目：注意の印（資格確認：確認できなかった・要対応：記録はすべて取消）・本日の検査あり・ほかの印のすべて
    const marks = cell.locator('[data-mark]')
    const n = await marks.count()
    for (let m = 0; m < n; m++) {
      const mark = marks.nth(m)
      await seenWithPatient(mark, `印「${await mark.textContent()}」`)
    }
  }
}

/**
 * すべての行について、会計連携の文字が区画の中に全部入り、状態の列に掛からず、何にも覆われていない。
 * acrossOnly：横の位置だけを見る（左に留めた列にも状態の列にも掛からない）。1093×614 では、いちばん長い文の行が区画の高さを超えるため。
 */
export async function expectBillingRead(page: Page, label: string, acrossOnly = false): Promise<void> {
  const billing = await columnIndex(page, '会計連携')
  const status = await columnIndex(page, '状態')
  const count = await bodyRows(page).count()
  for (let i = 0; i < count; i++) {
    await scrollRowToTop(page, i)
    const area = await listArea(page)
    const cells = bodyRows(page).nth(i).locator('td')
    const text = (await cells.nth(billing).textContent()) ?? ''
    expect(text, `${label}：行 ${i + 1} の会計連携が空`).not.toBe('')
    const seen = await seenInArea(cells.nth(billing), area)
    const statusBox = await cells.nth(status).boundingBox()
    expect(seen.right, `${label}：行 ${i + 1} の会計連携「${text}」の右の端が、状態の列に掛かっている`).toBeLessThanOrEqual(Math.round((statusBox?.x ?? 0) - area.left))
    if (acrossOnly) {
      const nameBox = await cells.nth((await identityColumns(page)).at(-1)?.[1] ?? 0).boundingBox()
      expect(seen.x, `${label}：行 ${i + 1} の会計連携「${text}」の左の端が、左に留めた列に掛かっている`).toBeGreaterThanOrEqual(Math.round((nameBox?.x ?? 0) + (nameBox?.width ?? 0) - area.left))
      continue
    }
    expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の会計連携「${text}」が全部は見えない（${seen.x}〜${seen.right}px）`).toBe(true)
  }
}

/**
 * すべての行について、会計連携の文字の左の端が、左に留めた列（患者ID・氏名・カナ）の下に px より多く隠れず、右の端が区画の中にあって状態の列にも掛からない。
 * 右の端まで送った位置で使う。最初の1字がまるごと隠れると「未送信」が「送信」と逆の意味に読めるため、上限は1字の半分（8px）にする
 * （HZ-107。#1310 の画面の設計の相談への答え2の2節）。横に送る前の位置では expectBillingRead が全部読めることを確かめる。
 */
export async function expectBillingHiddenAtMost(page: Page, label: string, px: number): Promise<number> {
  const billing = await columnIndex(page, '会計連携')
  const status = await columnIndex(page, '状態')
  const last = (await identityColumns(page)).at(-1)?.[1] ?? 0
  const count = await bodyRows(page).count()
  let most = 0
  for (let i = 0; i < count; i++) {
    await scrollRowToTop(page, i)
    const area = await listArea(page)
    const cells = bodyRows(page).nth(i).locator('td')
    const text = (await cells.nth(billing).textContent()) ?? ''
    const seen = await seenInArea(cells.nth(billing), area)
    const stuck = await cells.nth(last).boundingBox()
    const statusBox = await cells.nth(status).boundingBox()
    const hidden = Math.max(0, (stuck?.x ?? Number.NaN) + (stuck?.width ?? Number.NaN) - area.left - seen.x)
    expect(hidden, `${label}：行 ${i + 1} の会計連携「${text}」の左の端が、左に留めた列に隠れる幅`).toBeLessThanOrEqual(px)
    expect(seen.right, `${label}：行 ${i + 1} の会計連携「${text}」の右の端が、状態の列に掛かっている`).toBeLessThanOrEqual(Math.round((statusBox?.x ?? Number.NaN) - area.left))
    most = Math.max(most, hidden)
  }
  return most
}

/** 状態の列を右の端に留めているか（共通部品の表が、患者を見分ける列と両方入るかを測って決める）。 */
export async function statusPinned(page: Page): Promise<boolean> {
  return (await table(page).getAttribute('data-sticky-end')) === 'pinned'
}

/** 横に送る前の位置での、生年月日・性別の列の右の端と、状態の列の左の端の間（区画の左の端から測る）。 */
export async function birthToStatusGap(page: Page): Promise<{ birthRight: number; statusLeft: number }> {
  return table(page).evaluate((t) => {
    const cells = Array.from((t as HTMLTableElement).tHead?.rows[0]?.cells ?? [])
    const birth = cells.find((th) => th.textContent === '生年月日・性別')
    const status = cells.find((th) => th.textContent === '状態')
    return { birthRight: birth?.getBoundingClientRect().right ?? 0, statusLeft: status?.getBoundingClientRect().left ?? 0 }
  })
}

/** 状態の列の形（今の形 full か、狭める形 compact か。共通部品の表が、留めるために選んだ形）。 */
export async function statusFit(page: Page): Promise<string | null> {
  return table(page).getAttribute('data-sticky-end-fit')
}
