// PR #872（#819。リスクA）の臨床安全のレビューの必須 S1 の直しを、本物のブラウザで確かめる通し試験。
// 受付一覧は 1366 の幅で横にはみ出す（16px の12列。UW-6-6 で一覧の区画の中の横のスクロールを許す）。はみ出すのは右の列からなので、
// 状態の列（受付の状態のラベル、注意の印、本日の検査あり）が「横に送る前」の位置で区画の外に出ると、看護師・医事職員が見落とす
// （HZ-501：本日の検査に気づかずに診察が進む。HZ-146：資格確認：確認できなかった・要対応：記録はすべて取消を見ずに進める。UI-4-3：取消のラベル）。
// そこで状態の列を右の端に留め、2段目の印を印の単位で折り返した。この試験は、横に送る前の位置で、
//   - すべての行の、受付の状態のラベルと状態の列のすべての印が、一覧の区画の中にあり、ほかの列に覆われていない
//   - 患者を見分ける列（患者ID・氏名と取り違えの印・カナ・生年月日（年齢））も区画の中にあり、状態の列に覆われていない
// ことを、1366×768・1366×660・1920×1080 で確かめる。右の端まで送ったときも、状態の列と患者を見分ける列が見えたままであることを確かめる。
// 会計連携の列は、1366 の幅では横に送る前の位置に入らない（見出しの行の「会計連携の要対応：N件」と絞り込みで補う）。どこにあるかを注記に残す。
// 受付一覧の中身は、ブラウザの中で GET /api/encounters の応答だけを差し替える（reception-frame.e2e.ts と同じ形。応答は visit-flow.md 7.1節の今の形）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep S1
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

type Json = Record<string, unknown>

const notSubmitted = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

/** 架空の受付の行。番号は 0087201〜（実在しない架空の値）。 */
function row(i: number, over: Json = {}): Json {
  const minutes = 9 * 60 + i * 7
  const at = new Date(Date.UTC(2026, 11, 15, Math.floor(minutes / 60) - 9, minutes % 60))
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
 * 印の多い日（reception-frame.e2e.ts の busyDay と同じ混ざり方）に、印のいちばん多い行（要対応：記録はすべて取消・本日の検査あり・
 * 資格確認：確認できなかった・保険：未選択）と、取消の行と、長い会計連携の文の行を足した日。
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

/** 列の名前から、行のますの番号を引く（列の並びが変わっても、試験が別の列を見ないように）。 */
async function columnIndex(page: Page, header: string): Promise<number> {
  const headers = await table(page).locator('thead th').allTextContents()
  const index = headers.indexOf(header)
  expect(index, `列「${header}」がない`).toBeGreaterThanOrEqual(0)
  return index
}

type Area = { left: number; right: number; top: number; bottom: number; scrollLeft: number; scrollWidth: number; clientWidth: number }

/** 一覧の区画（横にスクロールする、表のいちばん近い祖先）の、見えている範囲（列の見出しの下から）。 */
async function listArea(page: Page): Promise<Area> {
  return table(page).evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
    const el = n ?? document.documentElement
    const r = el.getBoundingClientRect()
    const head = (t as HTMLTableElement).tHead?.getBoundingClientRect()
    return { left: r.x, right: r.x + el.clientWidth, top: head?.bottom ?? r.y, bottom: r.y + el.clientHeight, scrollLeft: el.scrollLeft, scrollWidth: el.scrollWidth, clientWidth: el.clientWidth }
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

/** 要素が区画の中に横も縦も入り、その真ん中を指したときに、ほかの列のますや区画の外のもの（選んだ行の帯など）に覆われていない。 */
async function seenInArea(l: Locator, area: Area): Promise<{ inside: boolean; onTop: boolean; x: number; right: number }> {
  return l.evaluate(
    (el, a) => {
      const r = el.getBoundingClientRect()
      const inside = r.x >= a.left - 1 && r.right <= a.right + 1 && r.y >= a.top - 1 && r.bottom <= a.bottom + 1
      const hit = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2)
      return { inside, onTop: hit !== null && el.contains(hit), x: Math.round(r.x - a.left), right: Math.round(r.right - a.left) }
    },
    area,
  )
}

async function expectStatusAndIdentitySeen(page: Page, label: string): Promise<void> {
  const status = await columnIndex(page, '状態')
  const identity = [await columnIndex(page, '患者ID'), await columnIndex(page, '氏名'), await columnIndex(page, 'カナ')]
  const count = await bodyRows(page).count()
  for (let i = 0; i < count; i++) {
    await scrollRowToTop(page, i)
    const area = await listArea(page)
    const r = bodyRows(page).nth(i)
    const cell = r.locator('td').nth(status)
    // 1段目：受付の状態のラベル（取消の行は「取消」。UI-4-3）
    const stateLabel = cell.locator('[data-state]')
    await expect(stateLabel, `${label}：行 ${i + 1} に状態のラベルがない`).toHaveCount(1)
    const s = await seenInArea(stateLabel, area)
    expect(s.inside && s.onTop, `${label}：行 ${i + 1} の状態のラベル「${await stateLabel.textContent()}」が横に送る前の位置で見えない（${s.x}〜${s.right}px）`).toBe(true)
    // 2段目：注意の印（資格確認：確認できなかった・要対応：記録はすべて取消）・本日の検査あり・ほかの印のすべて
    const marks = cell.locator('[data-mark]')
    const n = await marks.count()
    for (let m = 0; m < n; m++) {
      const mark = marks.nth(m)
      const seen = await seenInArea(mark, area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の印「${await mark.textContent()}」が横に送る前の位置で見えない（${seen.x}〜${seen.right}px）`).toBe(true)
    }
    // 患者を見分ける列（取り違えの印を含む）を、状態の列が覆っていない
    for (const c of identity) {
      const td = r.locator('td').nth(c)
      const seen = await seenInArea(td, area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の患者を見分ける列（${c + 1}列目）が見えない`).toBe(true)
    }
    for (const id of await r.locator('[data-mark="identity"]').all()) {
      const seen = await seenInArea(id, area)
      expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の取り違えの印が見えない`).toBe(true)
    }
  }
}

for (const size of [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
  { width: 1920, height: 1080 },
]) {
  test(`PR #872 S1・HZ-146・HZ-501・UI-4-3：${size.width}×${size.height} の横に送る前の位置で、すべての行の状態のラベルと注意の印・本日の検査ありが一覧の区画の中に見え、患者を見分ける列も隠れない`, async ({ page }) => {
    await page.setViewportSize(size)
    await serveList(page, markedDay())
    await openReception(page)

    const start = await listArea(page)
    expect(start.scrollLeft, '一覧の区画が、開いたときに横に送られている').toBe(0)
    await expectStatusAndIdentitySeen(page, `${size.width}×${size.height}`)

    // 生年月日（年齢）：同じ読みの2人を見分ける列。横に送る前の位置では、状態の列に覆われていない
    const birth = await columnIndex(page, '生年月日（年齢）')
    await scrollRowToTop(page, 1)
    for (const i of [1, 2]) {
      const seen = await seenInArea(bodyRows(page).nth(i).locator('td').nth(birth), await listArea(page))
      expect(seen.inside && seen.onTop, `${size.width}×${size.height}：行 ${i + 1}（同じ読みの患者）の生年月日が、横に送る前の位置で見えない`).toBe(true)
    }

    // 会計連携の列がどこまで入るか（1366 の幅では入らない。見出しの行の件数と絞り込みで補う）
    const billing = await columnIndex(page, '会計連携')
    await scrollRowToTop(page, 0)
    const area = await listArea(page)
    const b = await seenInArea(bodyRows(page).first().locator('td').nth(billing), area)
    test.info().annotations.push({ type: '横に送る前の位置', description: `${size.width}×${size.height}：一覧の区画の幅 ${start.clientWidth}px・表の幅 ${start.scrollWidth}px。会計連携の列は ${b.x}〜${b.right}px（${b.inside ? '区画の中' : '区画の外'}）` })
    if (size.width >= 1920) {
      expect(b.inside && b.onTop, '1920×1080 で、会計連携の列が横に送る前の位置で見えない').toBe(true)
      await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()
    } else {
      // 1366 の幅で入らない会計連携の列の要対応は、見出しの行の件数で知らせる（区画の外でも件数が見える）
      await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()
    }

    // 右の端まで送っても、状態の列と患者を見分ける列は見えたまま（状態の列は本来の位置に戻り、会計連携の列も見える）
    if (start.scrollWidth > start.clientWidth) {
      await table(page).evaluate((t) => {
        let n: HTMLElement | null = t.parentElement
        while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
        if (n !== null) n.scrollLeft = n.scrollWidth
      })
      await expectStatusAndIdentitySeen(page, `${size.width}×${size.height}（右の端まで送った後）`)
      await scrollRowToTop(page, 0)
      const end = await seenInArea(bodyRows(page).first().locator('td').nth(billing), await listArea(page))
      expect(end.inside && end.onTop, '右の端まで送っても会計連携の列が見えない').toBe(true)
    }
  })
}
