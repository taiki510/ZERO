// 継続管理の指標の集計（K9・K10）の通し試験（#1228。docs/specs/care-metrics.md 14.11 の V-52〜V-54）。
// V-55 は画面の試験（web/src/care/metrics/metrics.test.tsx）、8.4 の「閉じた作業が数に入る」は case02.e2e.ts が受け持つ。
// ログインと画面は本物のアプリを使い、/api/care の集計と一覧の応答だけをブラウザの中で差し替える（14.11 の「応答は差し替えてよい」）。
// したがって、この試験は見える範囲と画面の出し方だけを確かめる。数え方と API は tests/Zero.Api.Tests の集計の試験。
// 場面と値は見本 design/mocks/cm-metrics.html・cm-list.html の組（すべて架空）。
// ヘッドレスの Chromium はスクロールバーを描かないので、スクロールバーが幅を取る場合はここでは確かめない。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e care-metrics
import type { Locator, Page } from '@playwright/test'
import { cellsOverflowing } from './support/cells.ts'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { namesHiddenGoingUp } from './support/rowNames.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

type Json = Record<string, unknown>

const VISIT = 'missed_visit_follow_up'
const LAB = 'missed_lab_follow_up'
const tall = { width: 1366, height: 768 } as const
const low = { width: 1366, height: 660 } as const
const at = (size: { width: number; height: number }) => `${size.width}×${size.height}`

// ---- 架空の応答（見本 cm-metrics.html の組） ----

const jst = (day: string, time: string) => `2026-${day}T${time}:00+09:00`

const values = (over: Json = {}): Json => ({
  overdueDays: 14, sinceLastVisitDays: 90, labOverdueDays: null, nextVisitOverdueDays: null,
  earlyWindowDays: 7, repickAfterCloseDays: 30, visitClasses: ['AMB'], failsafeSettingKeys: [], ...over,
})
const run = (day: string, over: Json = {}): Json => ({ runAt: jst(day, '09:00'), asOfDate: `2026-${day}`, values: values(over) })
/** 受診中断の条件が途中で変わり、最終受診からの期間の設定が読めない間があり、検査の結果なしは途中から使う。 */
const changes = (lab: number | null): Json[] => [
  run('11-02', { sinceLastVisitDays: null, failsafeSettingKeys: ['care.extraction.since_last_visit_days'] }),
  run('11-05'),
  run('11-10', { overdueDays: 21 }),
  run('11-16', { overdueDays: 21, labOverdueDays: lab }),
]

const stats = (count: number, median: number | null, max: number | null, none?: number): Json => ({ count, median, max, ...(none === undefined ? {} : { none }) })
const doneRows = (codes: readonly string[], counts: Record<string, number>): Json[] => codes.map((outcome) => ({ outcome, count: counts[outcome] ?? 0 }))
const cancelRows = (duplicate: number): Json[] => [
  { reason: 'duplicate', count: duplicate },
  { reason: 'created_in_error', count: 0 },
  { reason: 'other', count: 0 },
]
const visitOutcomes = ['appointment_booked', 'visit_confirmed', 'transferred', 'declined', 'unreachable', 'other'] as const
const labOutcomes = ['result_received', 'test_done', 'order_withdrawn', 'declined', 'unreachable', 'other'] as const

const visitKind: Json = {
  kind: VISIT,
  search: { completed: 31, daysCompleted: 18, settingUnreadable: 0, notInUse: 0, lastCompletedAt: jst('11-30', '17:05') },
  created: {
    total: 9,
    byConditions: [
      { conditions: ['appointment_overdue'], count: 5 },
      { conditions: ['since_last_visit'], count: 1 },
      { conditions: ['appointment_overdue', 'since_last_visit'], count: 3 },
    ],
  },
  openAtEnd: 7, neverAssignedAtEnd: 2, neverContactedAtEnd: 3, openAgeDays: stats(7, 6, 40),
  done: { total: 6, byOutcome: doneRows(visitOutcomes, { appointment_booked: 3, visit_confirmed: 1, unreachable: 2 }) },
  cancelled: { total: 1, byReason: cancelRows(1) },
  daysToFirstAssignment: stats(6, 0, 2, 0), daysToFirstContact: stats(5, 1, 6, 1), daysToClose: stats(6, 8, 21),
}

const emptyLab: Json = {
  created: { total: 0, byConditions: [] },
  openAtEnd: 0, neverAssignedAtEnd: 0, neverContactedAtEnd: 0, openAgeDays: stats(0, null, null),
  done: { total: 0, byOutcome: doneRows(labOutcomes, {}) },
  cancelled: { total: 0, byReason: cancelRows(0) },
  daysToFirstAssignment: stats(0, null, null, 0), daysToFirstContact: stats(0, null, null, 0), daysToClose: stats(0, null, null),
}
/** 検査の結果なしを月の途中から使った。 */
const labPartly: Json = { kind: LAB, search: { completed: 14, daysCompleted: 9, settingUnreadable: 0, notInUse: 17, lastCompletedAt: jst('11-30', '17:05') }, ...emptyLab }
/** 検査の結果なしを期間に一度も探していないが、前から開いた作業が1件ある。 */
const labNotSearched: Json = {
  kind: LAB,
  search: { completed: 0, daysCompleted: 0, settingUnreadable: 0, notInUse: 31, lastCompletedAt: null },
  ...emptyLab,
  openAtEnd: 1, neverAssignedAtEnd: 1, neverContactedAtEnd: 1, openAgeDays: stats(1, 45, 45),
}

function metrics(lab: Json, labDays: number | null): Json {
  return {
    period: { from: '2026-11-01', to: '2026-11-30', endsToday: false },
    computedAt: jst('12-01', '09:00'),
    enrollments: {
      activeAtEnd: 120, started: 6,
      ended: { total: 2, byReason: [{ reason: 'transferred', count: 1 }, { reason: 'deceased', count: 0 }, { reason: 'other', count: 1 }] },
      toCheckAtLastRun: { count: 3, asOfDate: '2026-11-30' },
    },
    runs: { completed: 31, noCondition: 0, sourceFailed: 1, daysCompleted: 18, lastRunAt: jst('11-30', '17:40'), lastCompletedAt: jst('11-30', '17:05') },
    conditions: { before: { runAt: jst('10-31', '09:00'), asOfDate: '2026-10-31', values: values() }, changes: changes(labDays), atEnd: changes(labDays)[3] },
    tasks: [visitKind, lab],
    now: {
      lastRun: { runAt: jst('12-01', '08:55'), result: 'source_failed' },
      tasks: [
        { kind: VISIT, open: 6, unassigned: 3, stillMatchingAfterClose: 2, lastCompletedAt: jst('11-30', '17:05') },
        { kind: LAB, open: 0, unassigned: 0, stillMatchingAfterClose: 0, lastCompletedAt: jst('11-30', '17:05') },
      ],
      byAssignee: [
        { staffId: 'st-a', displayName: '架空 看子', isCurrentUser: false, tasks: [{ kind: VISIT, open: 1 }] },
        { staffId: 'st-b', displayName: '架空 美咲', isCurrentUser: false, tasks: [{ kind: VISIT, open: 2 }] },
      ],
      enrollmentsToCheck: { count: 3, lastCompletedAt: jst('11-30', '17:05') },
    },
  }
}

// ---- K10 の一覧の行（見本 cm-list.html の形） ----

const key = (value: string): Json => ({ system: 'https://example.invalid/sid', value })
const patient = (value: string, name: string, kana: string): Json => ({
  patientKey: key(value), readable: true, unreadableReason: null, name, kana, birthDate: '1949-11-30', age: 77, gender: 'male', sourceState: 'readable',
})
const trigger = (text: string): Json => ({ condition: 'appointment_overdue', referenceDate: '2026-10-07', text })
const overdueReason = '予定の日（2026/10/07）から14日たって、受診がない（14日以上の条件）'
const sinceReason = '最後の受診（2026/07/23）から90日（90日以上の条件）'
const assignee: Json = { staffId: 'st-b', displayName: '架空 美咲', valid: true, isCurrentUser: false }

function row(taskId: string, over: Json = {}): Json {
  return {
    taskId, version: 1, kind: VISIT, status: 'open', patient: patient('0000215', '架空　夏男', 'カクウ　ナツオ'), triggers: [trigger(overdueReason)],
    lastVisitDate: '2026-09-30', lastAppointment: null, assignee, contactCount: 0, lastContactResult: null,
    matchState: 'matching', matchStateText: null, matchStateAsOf: null, visitConfirmable: false, otherOpenTasks: [],
    createdAt: '2026-11-18T00:00:00Z', closedAt: null, outcome: null, ...over,
  }
}

/** 先頭は理由が2つ・氏名9字・カナ15字。2行目はもう一方の種類の作業がある閉じた作業。3行目は読めない患者。全部で7件。 */
function listRows(): Json[] {
  return [
    row('t-1', {
      patient: patient('0000312', '架空川原　美知恵莉', 'カクウガワ　ジュンイチロウエモ'),
      triggers: [trigger(overdueReason), trigger(sinceReason)],
      assignee: null, createdAt: '2026-10-21T00:00:00Z',
    }),
    row('t-2', {
      status: 'done', outcome: 'appointment_booked', closedAt: jst('12-01', '08:58'), contactCount: 2, lastContactResult: 'reached',
      lastAppointment: { appointmentRef: 'ap-1', date: '2026-12-08', status: 'booked', fulfilledWithoutVisit: false },
      otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee }],
    }),
    row('t-3', {
      patient: { patientKey: key('0000404'), readable: false, unreadableReason: 'not-found' },
      contactCount: 1, lastContactResult: 'not_reached', matchStateText: '連携元で患者を読めない',
    }),
    ...Array.from({ length: 4 }, (_, i) => row(`t-r${i}`, { patient: patient(`000050${i}`, `試験　患者${i}`, `シケン　カンジャ${'アイウエ'[i]}`) })),
  ]
}

// ---- 共通の操作 ----

async function openMetrics(page: Page, body: Json): Promise<void> {
  await page.route('**/api/care/**', async (route) => {
    const url = new URL(route.request().url())
    const reply = (json: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(json) })
    if (url.pathname === '/api/care/metrics') return reply(body)
    if (url.pathname === '/api/care/tasks' && url.searchParams.get('metric') === 'open_at_end') {
      const q = url.searchParams
      return reply({
        items: listRows(), counts: { all: 6, unassigned: 3, mine: 0 }, stillMatchingAfterClose: [], enrollmentsToCheck: [],
        lastRun: null, ranToday: false,
        metric: { code: 'open_at_end', kind: q.get('kind'), breakdown: q.get('breakdown'), from: q.get('from'), to: q.get('to') },
      })
    }
    return route.fallback()
  })
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '集計', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: '継続管理の集計' })).toBeVisible()
  await expect(left(page).getByRole('table').first()).toBeVisible()
}

const left = (page: Page): Locator => page.getByRole('region', { name: '選んだ期間の数' })
const right = (page: Page): Locator => page.getByRole('region', { name: 'いまの数' })
const tableRow = (scope: Locator, id: string): Locator => scope.locator(`tr:has(> th[data-row="${id}"])`)
/** 左の表の、種類の列（0＝受診中断、1＝検査の結果なし）のます。 */
const cell = (page: Page, id: string, column: 0 | 1): Locator => tableRow(left(page), id).locator('td').nth(column)
const columnHead = (page: Page, kind: string): Locator => left(page).locator('thead th').filter({ hasText: kind }).first()

// ---- V-52 ----

for (const size of [tall, low]) {
  const scope = size === low ? '開いていた作業の件数まで' : '一度も担当を決めていない作業まで'
  test(`V-52（通し試験の分。条件が途中で変わり、検査は途中から、最後の抽出は連携元の失敗の組。応答は差し替え）：K9 を開いた直後、${at(size)} で、期間・説明・探したかと最後に探した日・条件・拾った作業・対応済み・${scope}と、いまの数の知らせと4つの行が、送らずに見える（医師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openMetrics(page, metrics(labPartly, 14))
    const visit = columnHead(page, '受診中断')
    const lab = columnHead(page, '検査の結果なし')

    // 測るデータが「確かめる状態」のとおりか（短い中身で通っていないこと）
    await expect(visit).toContainText('30日のうち18日探した（31回、最後 2026/11/30）')
    await expect(lab).toContainText('一部の日だけ探した')
    await expect(lab).toContainText('30日のうち9日（14回、最後 2026/11/30）')
    await expect(lab).toContainText('ほかの17回は条件を使っていない')
    for (const text of [
      '予定の超過：14日 → 21日（2026/11/10 の抽出から）',
      '最終受診からの期間：90日',
      '設定が読めない間があった',
      '（2026/11/02 の抽出から、2026/11/05 の前まで）',
      '次回の目安：使っていない',
    ]) await expect(cell(page, 'conditions', 0)).toContainText(text)
    await expect(cell(page, 'conditions', 1)).toContainText('検査の結果なし：使っていない → 14日（2026/11/16 の抽出から）')
    for (const text of ['9件', '設定が読めない間があった', '予定の超過だけ5件', '最終受診からの期間だけ1件', '予定の超過と最終受診からの期間3件']) {
      await expect(cell(page, 'created', 0)).toContainText(text)
    }
    await expect(cell(page, 'created', 1)).toContainText('探した9日の中で0件')
    await expect(cell(page, 'done', 0).locator('li')).toHaveText(['予約あり3件', '受診を確かめた1件', '連絡がつかない2件', 'ほかの閉じ方（3つ）0件', '合計6件'])
    await expect(cell(page, 'done', 1)).toHaveText('0件')
    await expect(cell(page, 'open', 0)).toHaveText('7件作ってから：中央値 6日・最長 40日')
    await expect(cell(page, 'open', 1)).toHaveText('0件')
    await expect(cell(page, 'unassigned', 0)).toHaveText('2件')
    await expect(cell(page, 'unassigned', 1)).toHaveText('0件')

    const notice =
      '最後の抽出（2026/12/01 08:55）は連携元を読めませんでした。「閉じた後も残っている患者」と「台帳の要確認」は、前の抽出の数です。その抽出の後に条件に当たった患者は、「開いている作業」にも入っていません。'
    await expect(tableRow(right(page), 'now-still')).toContainText('2026/11/30 17:05 の抽出')
    await expect(tableRow(right(page), 'now-check')).toContainText('2026/11/30 17:05 の抽出')

    const openItems: [string, Locator][] =
      size === low
        ? [
            ['開いていた作業（受診中断）の件数', cell(page, 'open', 0).getByRole('button')],
            ['開いていた作業（検査の結果なし）の件数', cell(page, 'open', 1)],
          ]
        : [
            ['開いていた作業の見出し', tableRow(left(page), 'open').locator('th')],
            ['開いていた作業（受診中断）', cell(page, 'open', 0)],
            ['開いていた作業（検査の結果なし）', cell(page, 'open', 1)],
            ['担当を決めていない作業の見出し', tableRow(left(page), 'unassigned').locator('th')],
            ['担当を決めていない作業（受診中断）', cell(page, 'unassigned', 0)],
            ['担当を決めていない作業（検査の結果なし）', cell(page, 'unassigned', 1)],
          ]

    await expectSeen([
      ['期間', page.getByRole('group', { name: '集計の期間' }).getByText('2026/11/01〜2026/11/30', { exact: true })],
      ['説明の1行目', page.locator('p').filter({ hasText: '院内の手順の見直しに使う数です。' })],
      ['説明の2行目', page.locator('p').filter({ hasText: '抽出の条件を使っていても、拾えない患者・指示があります' })],
      ['列の見出し（受診中断）', visit],
      ['列の見出し（検査の結果なし）', lab],
      ['使っていた条件（受診中断）', cell(page, 'conditions', 0)],
      ['使っていた条件（検査の結果なし）', cell(page, 'conditions', 1)],
      ['拾った作業（受診中断）', cell(page, 'created', 0)],
      ['拾った作業（検査の結果なし）', cell(page, 'created', 1)],
      ['対応済み（受診中断）', cell(page, 'done', 0)],
      ['対応済み（検査の結果なし）', cell(page, 'done', 1)],
      ...openItems,
      ['いまの数の知らせ', right(page).getByRole('status').filter({ hasText: notice })],
      ['開いている作業の行', tableRow(right(page), 'now-open')],
      ['担当なし・担当が無効の行', tableRow(right(page), 'now-unassigned')],
      ['閉じた後も残っている患者の行', tableRow(right(page), 'now-still')],
      ['台帳の要確認の行', tableRow(right(page), 'now-check')],
    ])
    // 「送らずに」：試験の側も画面の側も、面を送っていない。
    expect(await page.evaluate(() => window.scrollY)).toBe(0)
    expect(await left(page).evaluate((el) => el.scrollTop)).toBe(0)
    expect(await right(page).evaluate((el) => el.scrollTop)).toBe(0)

    // VD-4-3（#1596）：押せる数は、隣の段の数と重ならない（重なると、下の端を押して別の内訳の一覧が開く）。
    const overlaps = await page.locator('button[data-key]').evaluateAll((buttons) => {
      const boxes = buttons.map((b) => ({ key: b.getAttribute('data-key'), r: b.getBoundingClientRect() }))
      return boxes.flatMap((a, i) =>
        boxes
          .slice(i + 1)
          .filter((b) => a.r.left < b.r.right && b.r.left < a.r.right && a.r.top < b.r.bottom && b.r.top < a.r.bottom)
          .map((b) => `${a.key} と ${b.key}`),
      )
    })
    expect(await page.locator('button[data-key]').count()).toBeGreaterThan(5)
    expect(overlaps).toEqual([])
  })
}

// ---- V-53 ----

test(`V-53（検査の結果なしを一度も探していない期間に、前から開いた作業が1件の組。応答は差し替え）：${at(low)} で左の区画を「取り消した作業」まで送る間、表のどの行を読んでいても、探していない種類の印と理由が見える（医師）`, async ({ page }) => {
  await page.setViewportSize(low)
  await openMetrics(page, metrics(labNotSearched, null))
  const head = columnHead(page, '検査の結果なし')
  const mark = head.getByText('この期間は探していない', { exact: true })
  const reason = head.getByText('条件を使っていない（31回）。連携元を読めなかった（1回）', { exact: true })
  await expect(cell(page, 'open', 1)).toContainText('1件')

  const pane = left(page)
  const ids = await pane.locator('th[data-row]').evaluateAll((all) => all.map((th) => th.getAttribute('data-row') ?? ''))
  expect(ids).toEqual(['conditions', 'created', 'done', 'open', 'unassigned', 'uncontacted', 'toAssign', 'toContact', 'toClose', 'cancelled'])
  for (const id of ids) {
    const rowHead = tableRow(pane, id).locator('th')
    // この行が、留まった見出しのすぐ下に来るまで送る。
    await rowHead.evaluate((th) => {
      const scroller = th.closest('section') as HTMLElement
      const header = th.closest('table')?.tHead?.rows[0]?.cells[0] as HTMLElement
      scroller.scrollTop += th.getBoundingClientRect().top - header.getBoundingClientRect().bottom
    })
    await expectSeen([
      [`「${id}」を読んでいる間の印`, mark],
      [`「${id}」を読んでいる間の理由`, reason],
      [`「${id}」の行の見出し`, rowHead],
    ])
  }
  // 実際に下まで送った状態で測っている（先頭の行は隠れた）。
  expect(await pane.evaluate((el) => el.scrollTop)).toBeGreaterThan(0)
  expect(await hiddenBecause(tableRow(pane, 'conditions').locator('th'))).not.toBeNull()
  await expectSeen([['取り消した作業（検査の結果なし）', cell(page, 'cancelled', 1)]])
})

// ---- V-54 ----

for (const { size, rows } of [
  { size: tall, rows: 3 },
  { size: low, rows: 2 },
]) {
  test(`V-54（期間の終わりに開いていた作業の一覧。応答は差し替え）：K10 で、何の数か・件数・期間が見え、行が ${at(size)} で${rows}行以上、送らずに全部見える（医師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openMetrics(page, metrics(labPartly, 14))
    await page.getByRole('button', { name: '受診中断、期間の終わりに開いていた作業7件の一覧を開く' }).click()
    const table = page.getByRole('table', { name: /集計から開いた作業/ })
    const body = table.locator('tbody tr')
    await expect(body).toHaveCount(7)

    // 測るデータが「確かめる状態」のとおりか
    await expect(body.nth(0)).toContainText('架空川原　美知恵莉')
    await expect(body.nth(0)).toContainText('カクウガワ　ジュンイチロウエモ')
    await expect(body.nth(0)).toContainText('予定の日（2026/10/07）から14日')
    await expect(body.nth(0)).toContainText('最後の受診（2026/07/23）から90日')
    await expect(body.nth(1)).toContainText('対応済み（予約あり）')
    await expect(body.nth(1)).toContainText('ほかに開いている作業：検査の結果なし')
    await expect(body.nth(2)).toContainText('連携元で患者を読めない（氏名を出せません）')

    await expectSeen([
      ['何の数かと件数', page.getByText('受診中断：期間の終わりに開いていた作業　7件', { exact: true })],
      ['期間と読んだ日時', page.getByText(/^期間 2026\/11\/01〜2026\/11\/30。.+ に読んだ一覧です。期間の終わり（2026\/11\/30）より後に閉じた作業も入っています。$/)],
    ])
    // 上から続けて、全部が入りきった行の数
    const seen = await body.evaluateAll((trs) => {
      const owner = trs[0]?.closest('table') ?? null
      const head = owner?.tHead?.rows[0]?.cells[0]?.getBoundingClientRect().bottom ?? 0
      let bottom = window.innerHeight
      for (let n = owner?.parentElement ?? null; n !== null; n = n.parentElement) {
        if (getComputedStyle(n).overflowY !== 'visible') bottom = Math.min(bottom, n.getBoundingClientRect().bottom)
      }
      const cut = trs.findIndex((tr) => tr.getBoundingClientRect().top < head - 1 || tr.getBoundingClientRect().bottom > bottom + 1)
      return cut === -1 ? trs.length : cut
    })
    expect(seen, '入りきった行の数').toBeGreaterThanOrEqual(rows)
    console.log(`V-54 ${at(size)}：入りきった行 ${seen}`)
    expect.soft(await cellsOverflowing(body), '列の外へはみ出した文字').toEqual([])
  })
}

// PR #1349 の画面の確認の U1 の直しに、開発担当が足した試験（K10 は K1 と同じ表の部品と CSS を使う）。
for (const size of [tall, low]) {
  test(`#825・HZ-010（K10 で ↑ で戻る）：最後の行まで送ってから ↑ で先頭まで戻る間、${at(size)} で、選んだ行の氏名が列の見出しに隠れない（医師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openMetrics(page, metrics(labPartly, 14))
    await page.getByRole('button', { name: '受診中断、期間の終わりに開いていた作業7件の一覧を開く' }).click()
    const table = page.getByRole('table', { name: /集計から開いた作業/ })
    await expect(table.locator('tbody tr')).toHaveCount(7)
    expect(await namesHiddenGoingUp(page, table)).toEqual([])
  })
}
