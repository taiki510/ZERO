// PR #872（#819。リスクA）の臨床安全のレビューの必須 S1・S2 の直しを、本物のブラウザで確かめる通し試験。
// 受付一覧は 1366 の幅で横にはみ出す（16px の12列。UW-6-6 で一覧の区画の中の横のスクロールを許す）。はみ出すのは右の列からなので、
// 状態の列（受付の状態のラベル、注意の印、本日の検査あり）が「横に送る前」の位置で区画の外に出ると、看護師・医事職員が見落とす
// （HZ-501：本日の検査に気づかずに診察が進む。HZ-146：資格確認：確認できなかった・要対応：記録はすべて取消を見ずに進める。UI-4-3：取消のラベル）。
// そこで状態の列を右の端に留め、2段目の印を印の単位で折り返した（S1）。
// ただし右の端に留めた列は、区画が狭くなると（狭い画面・ブラウザの拡大・縦のスクロールバー）、患者を見分ける列（患者ID・氏名と取り違えの印・
// カナ・生年月日（年齢））を覆い、同じ読みの2人を見分けられなくなる（HZ-010）。そこで、状態の列を留めるのは、患者を見分ける列と状態の列が
// 両方入る幅のときだけにした（S2。共通部品の表 Table の keepClear）。入らない幅では状態の列を留めず、横に送って見る。
// 氏名・カナの長い患者が1人いるだけで、1366×768 の 100% でも両方は入らなくなるので（画面の確認の必須 M1）、留めるのをやめる前に、
// 状態の列を狭める形（印の幅を15字分にし、資格確認と保険の印も印の単位で折り返す。Table の data-sticky-end-fit="compact"）で測り直す。
// この試験は、印の多い日（markedDay。氏名・カナが短い）と、患者を見分ける列が最も押し出されやすい日（longNameDay。氏名10字・カナ13字の
// 同じ読みの2人と同一人物の疑いの印、カナ12字の患者）の両方で、
//   - S1・M1：1366×768・1366×660・1920×1080（100%・スクロールバーなし）の横に送る前の位置で、すべての行の状態のラベルと印が区画の中に見え、
//     患者を見分ける列も覆われない。1366 の幅では、生年月日（年齢）の列と状態の列の間に、縦のスクロールバー（約17px）より大きい余りがある
//   - S2・M2：1366×768 で縦のスクロールバーが出たときも状態の列を留める（longNameDay では狭める形で）。1093×614 では留めない
//     （1280×720・1242×698 は、データによって留める・留めないが変わる。どちらでも患者を見分ける列は覆わない）
//   - S2：縦のスクロールバーが幅を取る場合（区画の右と下にスクロールバーと同じ幅の枠を足して、見える幅を狭める）と、
//     1366 の 110%・125% の拡大に当たる 1242×698・1093×614、1280×720 で、患者を見分ける列のますの文字が、左の端・真ん中・右の端の
//     どの点でも覆われていない。状態の列を留めているときはすべての印が見え、留めていないときは見出しの行の件数が見える
//   - 横に送る前の位置・生年月日（年齢）の列が左に留めた列のすぐ右に来るまで送った位置・（留めないとき）状態の列の右の端まで送った位置・
//     右の端まで送った位置で確かめる（右の端では、生年月日（年齢）の列は左に留めた列の下に入る。左に留めるのは患者ID・氏名・カナ。UW-6-6）
// ことを確かめる。会計連携の列は、1366 の幅では横に送る前の位置に入らない（見出しの行の「会計連携の要対応：N件」と絞り込みで補う）。
// 受付一覧の中身は、ブラウザの中で GET /api/encounters の応答だけを差し替える（reception-frame.e2e.ts と同じ形。応答は visit-flow.md 7.1節の今の形）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e reception-first-view
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

type Json = Record<string, unknown>

const notSubmitted = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

/**
 * 架空の受付の行。番号は 0087201〜（実在しない架空の値）。受付の時刻は今から 2時間前〜20分前にする
 * （待ちの列の幅を、流す日によらず、ふだんの日と同じ「1時間52分」程度にする。日付を決めると、日がたつほど待ちの文字が長くなる）。
 */
function row(i: number, over: Json = {}): Json {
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
function markedDay(): Json[] {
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
function longNameDay(): Json[] {
  const rows = markedDay()
  Object.assign(rows[10] as Json, { name: '架空川原　美知恵莉子', nameKana: 'カクウガワ　ジュンイチロウ', hasSameKana: true, hasActiveIdentityLink: true })
  Object.assign(rows[11] as Json, { name: '架空河原　美知恵莉子', nameKana: 'カクウガワ　ジュンイチロウ', hasSameKana: true, birthDate: '1962-02-12' })
  Object.assign(rows[12] as Json, { name: '試験川　花子', nameKana: 'ハセガワ　ジュンイチロウ', eligibility: 'not_verified', recordsAllVoided: true, labDueCount: 1, insuranceSelected: false })
  return rows
}

/**
 * 次回の目安の印（#539。next-visit-guide.md 14.4）のある日：longNameDay の診察の後の行すべてに、予約なし（注意の形）・予約あり・
 * 年の付くいちばん長い文・未記録・次回の検査ありを混ぜた日。
 */
function guideDay(): Json[] {
  const guide = (targetDate: string): Json => ({ guideId: 'g872', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate, hasMemo: true })
  const appointment = (serviceDate: string): Json => ({ appointmentId: 'a872', serviceDate, startTime: '10:00', kind: 'nutrition_guidance', status: 'booked' })
  const far = String(new Date().getUTCFullYear() + 2)
  const near = new Date(Date.now() + 28 * 86_400_000).toISOString().slice(0, 10)
  const kinds: Json[] = [
    { nextVisitGuide: guide(near), nextVisitLabCount: 1, nextAppointment: null },
    { nextVisitGuide: guide(near), nextVisitLabCount: 0, nextAppointment: appointment(near) },
    { nextVisitGuide: guide(`${far}-01-09`), nextVisitLabCount: 1, nextAppointment: appointment(`${far}-01-10`) },
    { nextVisitGuide: null, nextVisitLabCount: 0, nextAppointment: null },
  ]
  const rows = longNameDay()
  for (const i of [9, 10, 11, 12]) Object.assign(rows[i] as Json, { status: 'examination_finished' })
  rows.filter((r) => ['examination_finished', 'awaiting_billing', 'settled'].includes(String(r.status))).forEach((r, i) => Object.assign(r, kinds[i % kinds.length]))
  return rows
}

/**
 * 処方の訂正・取消の印（#1071 PC-V9。prescriptions-ui.md 14.11）のある日：患者を見分ける列が最も押し出されやすい日（longNameDay）の、
 * 氏名・カナの長い行と印のいちばん多い行に「処方の訂正中」を、氏名・カナの長いもう1行に「処方はすべて取消」を足した日。
 */
function correctionDay(): Json[] {
  const rows = longNameDay()
  for (const i of [3, 10, 12]) Object.assign(rows[i] as Json, { status: 'examination_finished', prescriptionCorrectionInProgress: true })
  Object.assign(rows[11] as Json, { status: 'examination_finished', prescriptionsAllCancelled: true })
  return rows
}

/** 試験に流す日。名前は試験の名前に入れ、どのデータで確かめたかを読めるようにする。 */
const days = [
  { name: '印の多い日（氏名・カナの短い患者だけ）', items: markedDay },
  { name: '氏名10字・カナ12〜13字の同じ読みの2人と同一人物の疑いの印のある日', items: longNameDay },
  { name: '診察の後の行に次回の目安の印があり、氏名・カナの長い患者もいる日（#539）', items: guideDay },
  { name: '氏名・カナの長い行と印のいちばん多い行に、処方の訂正中・処方はすべて取消の印がある日（#1071 PC-V9）', items: correctionDay },
] as const

async function serveList(page: Page, items: Json[]): Promise<void> {
  await page.route('**/api/encounters', async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const now = new Date()
    const serviceDate = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(now)
    return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ serviceDate, serverNow: now.toISOString(), items }) })
  })
}

const table = (page: Page) => page.getByRole('table', { name: /本日の受付/ })
const bodyRows = (page: Page) => table(page).locator('tbody tr')

async function openReception(page: Page): Promise<void> {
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
const scrollbarPx = 17
async function takeScrollbarSpace(page: Page): Promise<void> {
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
  await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(done, 100)))))
}

/** 列の名前から、行のますの番号を引く（列の並びが変わっても、試験が別の列を見ないように）。 */
async function columnIndex(page: Page, header: string): Promise<number> {
  const headers = await table(page).locator('thead th').allTextContents()
  const index = headers.indexOf(header)
  expect(index, `列「${header}」がない`).toBeGreaterThanOrEqual(0)
  return index
}

type Area = { left: number; right: number; top: number; bottom: number; scrollLeft: number; scrollWidth: number; clientWidth: number }

/** 一覧の区画（横にスクロールする、表のいちばん近い祖先）の、見えている範囲（列の見出しの下から。スクロールバー・枠を除く）。 */
async function listArea(page: Page): Promise<Area> {
  return table(page).evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
    const el = n ?? document.documentElement
    const r = el.getBoundingClientRect()
    const left = r.x + el.clientLeft
    const head = (t as HTMLTableElement).tHead?.getBoundingClientRect()
    return { left, right: left + el.clientWidth, top: head?.bottom ?? r.y, bottom: r.y + el.clientTop + el.clientHeight, scrollLeft: el.scrollLeft, scrollWidth: el.scrollWidth, clientWidth: el.clientWidth }
  })
}

/** 一覧の区画を、横の位置はそのままに、i 行目が列の見出しのすぐ下に来るまで縦に送る。 */
async function scrollRowToTop(page: Page, i: number): Promise<void> {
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

type Position = 'start' | 'birth' | 'status' | 'end'
const positionNames: Record<Position, string> = {
  start: '横に送る前の位置',
  birth: '生年月日（年齢）の列が左に留めた列のすぐ右に来るまで送った位置',
  status: '状態の列の右の端が区画の右の端に来るまで送った位置',
  end: '右の端まで送った位置',
}

/**
 * 一覧の区画を横に送る。列の本来の位置は、見出しの行のますの幅を左から足して測る（留めた列は描く位置が動くため）。
 * birth：左に留めた列（患者ID・氏名・カナ）が左の端に留まり、生年月日（年齢）の列がそのすぐ右に来る位置（その列の本来の左の端 − 留めた列の幅の和）。
 * status：状態の列の本来の右の端が、区画の右の端に来る位置。
 */
async function scrollAcross(page: Page, to: Position): Promise<void> {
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
        if (th.textContent === '生年月日（年齢）') birthLeft = x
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
async function seenInArea(l: Locator, area: Area): Promise<{ inside: boolean; onTop: boolean; x: number; right: number }> {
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

/**
 * すべての行について、患者を見分ける列（患者ID・氏名・カナ、birth のときは生年月日（年齢）も）のますの文字と取り違えの印が見え、
 * status のときは状態のラベルと状態の列のすべての印も見えることを確かめる。
 */
async function expectRowsSeen(page: Page, label: string, check: { birth: boolean; status: boolean }): Promise<void> {
  const status = await columnIndex(page, '状態')
  const identity: [string, number][] = [
    ['患者ID', await columnIndex(page, '患者ID')],
    ['氏名', await columnIndex(page, '氏名')],
    ['カナ', await columnIndex(page, 'カナ')],
  ]
  if (check.birth) identity.push(['生年月日（年齢）', await columnIndex(page, '生年月日（年齢）')])
  const count = await bodyRows(page).count()
  for (let i = 0; i < count; i++) {
    await scrollRowToTop(page, i)
    const area = await listArea(page)
    const r = bodyRows(page).nth(i)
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
    const s = await seenInArea(stateLabel, area)
    expect(s.inside && s.onTop, `${label}：行 ${i + 1} の状態のラベル「${await stateLabel.textContent()}」が見えない（${s.x}〜${s.right}px）`).toBe(true)
    // 2段目：注意の印（資格確認：確認できなかった・要対応：記録はすべて取消）・本日の検査あり・ほかの印のすべて
    const marks = cell.locator('[data-mark]')
    const n = await marks.count()
    for (let m = 0; m < n; m++) {
      const mark = marks.nth(m)
      const seen = await seenInArea(mark, area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の印「${await mark.textContent()}」が見えない（${seen.x}〜${seen.right}px）`).toBe(true)
    }
  }
}

/** 状態の列を右の端に留めているか（共通部品の表が、患者を見分ける列と両方入るかを測って決める）。 */
async function statusPinned(page: Page): Promise<boolean> {
  return (await table(page).getAttribute('data-sticky-end')) === 'pinned'
}

/** 横に送る前の位置での、生年月日（年齢）の列の右の端と、状態の列の左の端の間（区画の左の端から測る）。 */
async function birthToStatusGap(page: Page): Promise<{ birthRight: number; statusLeft: number }> {
  return table(page).evaluate((t) => {
    const cells = Array.from((t as HTMLTableElement).tHead?.rows[0]?.cells ?? [])
    const birth = cells.find((th) => th.textContent === '生年月日（年齢）')
    const status = cells.find((th) => th.textContent === '状態')
    return { birthRight: birth?.getBoundingClientRect().right ?? 0, statusLeft: status?.getBoundingClientRect().left ?? 0 }
  })
}

/** 状態の列の形（今の形 full か、狭める形 compact か。共通部品の表が、留めるために選んだ形）。 */
async function statusFit(page: Page): Promise<string | null> {
  return table(page).getAttribute('data-sticky-end-fit')
}

const s1Sizes = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
  { width: 1920, height: 1080 },
] as const
for (const [day, size] of days.flatMap((d) => s1Sizes.map((s) => [d, s] as const))) {
  test(`PR #872 S1・M1・HZ-146・HZ-501・UI-4-3：${day.name}に、${size.width}×${size.height}（100%・スクロールバーなし）の横に送る前の位置で、すべての行の状態のラベルと注意の印・本日の検査ありが一覧の区画の中に見え、患者を見分ける列も隠れない`, async ({ page }) => {
    await page.setViewportSize(size)
    await serveList(page, day.items())
    await openReception(page)
    if (day.items === correctionDay) {
      // 印が状態の列に出ていること（出ていない画面を測って通ったことにしない）。見え方は expectRowsSeen が印ごとに確かめる
      const marks = (text: string) => table(page).locator('tbody [data-mark]').filter({ hasText: text })
      await expect(marks('処方の訂正中')).toHaveCount(3)
      await expect(marks('処方はすべて取消')).toHaveCount(1)
    }

    const start = await listArea(page)
    expect(start.scrollLeft, '一覧の区画が、開いたときに横に送られている').toBe(0)
    expect(await statusPinned(page), `${size.width}×${size.height} で状態の列を右の端に留めていない`).toBe(true)
    await expectRowsSeen(page, `${size.width}×${size.height}`, { birth: true, status: true })

    // S2 の直すこと2：1366 の幅でも、生年月日（年齢）の列と状態の列の間に、縦のスクロールバー（約17px）より大きい余りがある
    // （氏名・カナの長い日は、状態の列を狭める形で留めたうえでの余り。M1）
    const gap = await birthToStatusGap(page)
    test.info().annotations.push({ type: '生年月日（年齢）と状態の列の間', description: `${size.width}×${size.height}：${Math.round(gap.statusLeft - gap.birthRight)}px（状態の列の形：${await statusFit(page)}）` })
    expect(gap.statusLeft - gap.birthRight, `${size.width}×${size.height}：生年月日（年齢）の列と状態の列の間が ${scrollbarPx}px 以下`).toBeGreaterThan(scrollbarPx)

    // 会計連携の列がどこまで入るか（1366 の幅では入らない。見出しの行の件数と絞り込みで補う）
    const billing = await columnIndex(page, '会計連携')
    await scrollRowToTop(page, 0)
    const area = await listArea(page)
    const b = await seenInArea(bodyRows(page).first().locator('td').nth(billing), area)
    test.info().annotations.push({ type: '横に送る前の位置', description: `${size.width}×${size.height}：一覧の区画の幅 ${start.clientWidth}px・表の幅 ${start.scrollWidth}px。会計連携の列は ${b.x}〜${b.right}px（${b.inside ? '区画の中' : '区画の外'}）` })
    if (size.width >= 1920) expect(b.inside && b.onTop, '1920×1080 で、会計連携の列が横に送る前の位置で見えない').toBe(true)
    // 1366 の幅で入らない会計連携の列の要対応は、見出しの行の件数で知らせる（区画の外でも件数が見える）
    await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()

    // 横に送っても、状態の列と患者を見分ける列は見えたまま（右の端では状態の列は本来の位置に戻り、会計連携の列も見える）
    if (start.scrollWidth > start.clientWidth) {
      await scrollAcross(page, 'birth')
      await expectRowsSeen(page, `${size.width}×${size.height}（${positionNames.birth}）`, { birth: true, status: true })
      await scrollAcross(page, 'end')
      await expectRowsSeen(page, `${size.width}×${size.height}（${positionNames.end}）`, { birth: false, status: true })
      await scrollRowToTop(page, 0)
      const end = await seenInArea(bodyRows(page).first().locator('td').nth(billing), await listArea(page))
      expect(end.inside && end.onTop, '右の端まで送っても会計連携の列が見えない').toBe(true)
    }
  })
}

// S2：区画が 1366×768 の 100% より狭いとき。pinned は、状態の列を留めることを求める大きさ（1366×768 で縦のスクロールバーが出たとき。S2 の直すこと2）と、
// 留めないことを求める大きさ（1093×614：患者を見分ける列と状態の列が入らない。部品の守りが働くこと）。null はどちらでもよく、どちらでも患者を見分ける列は覆わない。
// 氏名・カナの長い日（longNameDay）は、1366×768 でスクロールバーが出たとき（状態の列を狭める形で留めることを求める。M1・M2）と、
// 1280×720 でスクロールバーが出たとき（狭める形でも入らず、留めない幅）と、1093×614 で流す。
for (const c of [
  { width: 1366, height: 768, scrollbar: true, pinned: true, day: days[0], note: '1366×768 で行が多く縦のスクロールバーが出た' },
  { width: 1366, height: 768, scrollbar: true, pinned: true, day: days[1], note: '1366×768 で行が多く縦のスクロールバーが出た' },
  { width: 1280, height: 720, scrollbar: false, pinned: null, day: days[0], note: '1280×720 の画面' },
  { width: 1280, height: 720, scrollbar: true, pinned: null, day: days[0], note: '1280×720 の画面で縦のスクロールバーが出た' },
  { width: 1280, height: 720, scrollbar: true, pinned: null, day: days[1], note: '1280×720 の画面で縦のスクロールバーが出た' },
  { width: 1242, height: 698, scrollbar: true, pinned: null, day: days[0], note: '1366×768 を 110% に拡大し、縦のスクロールバーが出た' },
  { width: 1093, height: 614, scrollbar: false, pinned: false, day: days[0], note: '1366×768 を 125% に拡大した' },
  { width: 1093, height: 614, scrollbar: true, pinned: false, day: days[0], note: '1366×768 を 125% に拡大し、縦のスクロールバーが出た' },
  { width: 1093, height: 614, scrollbar: true, pinned: false, day: days[1], note: '1366×768 を 125% に拡大し、縦のスクロールバーが出た' },
] as const) {
  test(`PR #872 S2・M2・HZ-010・HZ-146・HZ-501：${c.day.name}に、${c.note}（${c.width}×${c.height}${c.scrollbar ? '、スクロールバー 17px' : ''}）とき、患者ID・氏名と取り違えの印・カナ・生年月日（年齢）のますの文字を状態の列が覆わない。${c.pinned === true ? '状態の列を右の端に留め、印がすべて見える' : c.pinned === false ? '状態の列は留めず、横に送って見え、見出しの行の件数が出る' : '状態の列は留めれば印がすべて見え、留めなければ横に送って見え、見出しの行の件数が出る'}`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    await serveList(page, c.day.items())
    await openReception(page)
    if (c.scrollbar) await takeScrollbarSpace(page)

    const start = await listArea(page)
    expect(start.scrollLeft, '一覧の区画が、開いたときに横に送られている').toBe(0)
    const pinned = await statusPinned(page)
    const gap = await birthToStatusGap(page)
    test.info().annotations.push({
      type: '状態の列',
      description: `${c.day.name}・${c.note}：区画の見える幅 ${start.clientWidth}px・表の幅 ${start.scrollWidth}px。状態の列を${pinned ? `右の端に留めた（形：${await statusFit(page)}）` : '留めない'}（生年月日（年齢）の右の端から状態の列の左の端まで ${Math.round(gap.statusLeft - gap.birthRight)}px）`,
    })
    if (c.pinned !== null) expect(pinned, `${c.note}：状態の列を${c.pinned ? '留めていない' : '留めている'}`).toBe(c.pinned)
    if (pinned) expect(gap.statusLeft - gap.birthRight, `${c.note}：状態の列を留めたのに、生年月日（年齢）の列に重なる`).toBeGreaterThanOrEqual(0)

    // 横に送る前の位置：患者を見分ける列（生年月日（年齢）を含む）が覆われない。状態の列を留めていればその印もすべて見える
    await expectRowsSeen(page, `${c.note}（${positionNames.start}）`, { birth: true, status: pinned })
    if (!pinned) {
      // 留めないときも、本日の検査あり・会計連携の要対応は見出しの行の件数で分かる（状態の列は横に送って見る）
      await expect(page.getByTestId('lab-due-total')).toHaveText(/本日の検査あり：\d+件/)
      await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()
    }
    // 生年月日（年齢）の列が左に留めた列のすぐ右に来る位置：生年月日（年齢）を含む患者を見分ける列のすべてが、覆われずに見える位置がある
    await scrollAcross(page, 'birth')
    await expectRowsSeen(page, `${c.note}（${positionNames.birth}）`, { birth: true, status: pinned })
    // 状態の列の右の端まで送った位置：左に留めた列（患者ID・氏名・カナ）は見えたまま、状態の列のすべての印が見える（留めない幅でも、送れば見える）
    await scrollAcross(page, 'status')
    await expectRowsSeen(page, `${c.note}（${positionNames.status}）`, { birth: false, status: true })
    // 右の端まで送った位置：左に留めた列（患者ID・氏名・カナ）は見えたまま（状態の列を留めていれば、その印もすべて見える）
    await scrollAcross(page, 'end')
    await expectRowsSeen(page, `${c.note}（${positionNames.end}）`, { birth: false, status: pinned })
  })
}

// #965（通し点検 #957 の A-1。体験の設計 V-05 の P-1〜P-3）：カナ22字の患者がいる日に、状態の列を留めたとき、
// 同じ行の患者ID・氏名・カナ・生年月日（年齢）・性別のますのどれとも重ならない。カナは省略せずに折り返す。
// 留まっていない幅では、見出しの行に「状態の列は右にあります（横に送ると見えます）」が出る。
function longKanaDay(): Json[] {
  const rows = longNameDay()
  Object.assign(rows[9] as Json, { name: '架空山　太郎', nameKana: 'カクウヤマ　タロウノスケカズヒコ' })
  Object.assign(rows[8] as Json, { name: '架空川原　美知恵莉子', nameKana: 'カクウガワ　ミチエリコノスケサブロウ', hasSameKana: true, hasActiveIdentityLink: true })
  return rows
}

for (const c of [
  { width: 1366, height: 768, scrollbar: false },
  { width: 1366, height: 768, scrollbar: true },
  { width: 1366, height: 660, scrollbar: false },
  { width: 1920, height: 1080, scrollbar: false },
] as const) {
  test(`#965 V-05 P-1・P-2：カナ22字・氏名10字・同じ読みの印と同一人物の疑いの印のある日（${c.width}×${c.height}${c.scrollbar ? '、スクロールバー 17px' : ''}）に、状態の列を留めたとき、全行の患者ID・氏名・カナ・生年月日（年齢）・性別のますが状態のますと重ならず、カナは省略されない`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    const items = longKanaDay()
    await serveList(page, items)
    await openReception(page)
    if (c.scrollbar) await takeScrollbarSpace(page)
    const pinned = await statusPinned(page)
    expect(pinned, `${c.width}×${c.height}：状態の列が留まらない（形：${await statusFit(page)}）`).toBe(true)
    const names = ['患者ID', '氏名', 'カナ', '生年月日（年齢）', '性別'] as const
    const idx: Record<string, number> = {}
    for (const n of names) idx[n] = await columnIndex(page, n)
    const status = await columnIndex(page, '状態')
    const count = await bodyRows(page).count()
    expect(count).toBe(items.length)
    for (let i = 0; i < count; i++) {
      const r = bodyRows(page).nth(i)
      const statusBox = await r.locator('td').nth(status).boundingBox()
      expect(statusBox, `行 ${i + 1} の状態のますがない`).not.toBeNull()
      for (const n of names) {
        const box = await r.locator('td').nth(idx[n] as number).boundingBox()
        expect(box, `行 ${i + 1} の「${n}」のますがない`).not.toBeNull()
        expect((box?.x ?? 0) + (box?.width ?? 0), `行 ${i + 1} の「${n}」のますの右端が状態のますに重なる`).toBeLessThanOrEqual((statusBox?.x ?? 0) + 0.5)
      }
      // P-2：カナの全字が読め（省略記号・字落ちなし）、ますの中に収まる
      const kana = r.locator('td').nth(idx['カナ'] as number)
      await expect(kana).toHaveText(String((items[i] as Json).nameKana))
      const fits = await kana.evaluate((td) => {
        const span = td.firstElementChild as HTMLElement
        return span.scrollWidth <= span.clientWidth + 1 && getComputedStyle(span).textOverflow !== 'ellipsis'
      })
      expect(fits, `行 ${i + 1} のカナが切れている`).toBe(true)
    }
  })
}

// P-3：状態の列が留まっていない幅（1093×614）では見出しの行に文が出る。留まる幅（1366×768）では出ない。
for (const c of [
  { width: 1366, height: 768, shown: false },
  { width: 1093, height: 614, shown: true },
] as const) {
  test(`#965 V-05 P-3：カナ22字の日（${c.width}×${c.height}）に、見出しの行の「状態の列は右にあります（横に送ると見えます）」が${c.shown ? '出る（状態の列を留めていない）' : '出ない（状態の列を留めている）'}`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    await serveList(page, longKanaDay())
    await openReception(page)
    expect(await statusPinned(page)).toBe(!c.shown)
    const note = page.getByText('状態の列は右にあります（横に送ると見えます）')
    if (c.shown) await expect(note).toBeVisible()
    else await expect(note).toHaveCount(0)
  })
}
