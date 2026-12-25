// 継続管理の指標の集計（#558、REQ-811、docs/specs/care-metrics.md 14節・14.11）の画面の試験。偽の API（架空の数）で確かめる。
// 本物の API との突き合わせは、tests/Zero.Api.Tests/CareSupport/Issue558CareMetricsTests.cs。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../../auth/session'
import { Workspace } from '../../shell/Workspace'
import type { ConditionRow, ConditionValues, Drill, KindMetrics, Metrics } from './api'
import { columnSearch, conditionLine, conditionsOfKind, createdZero, drillSubtitle, drillTitle, lastRunsText, nowNotice, openZero } from './text'

const VISIT = 'missed_visit_follow_up'
const LAB = 'missed_lab_follow_up'
const T = (day: string, time = '10:00') => `2026-${day}T${time}:00+09:00`

function kindMetrics(kind: string, over: Partial<KindMetrics> = {}): KindMetrics {
  const zero = { count: 0, median: null, max: null }
  return {
    kind,
    search: { completed: 30, daysCompleted: 20, settingUnreadable: 0, notInUse: 0, lastCompletedAt: T('11-30') },
    created: { total: 0, byConditions: [] },
    openAtEnd: 0,
    neverAssignedAtEnd: 0,
    neverContactedAtEnd: 0,
    openAgeDays: zero,
    done: { total: 0, byOutcome: [] },
    cancelled: { total: 0, byReason: [] },
    daysToFirstAssignment: { ...zero, none: 0 },
    daysToFirstContact: { ...zero, none: 0 },
    daysToClose: zero,
    ...over,
  }
}

const values = (over: Partial<ConditionValues> = {}): ConditionValues => ({
  overdueDays: 14,
  sinceLastVisitDays: 90,
  labOverdueDays: 14,
  nextVisitOverdueDays: null,
  earlyWindowDays: 7,
  repickAfterCloseDays: null,
  visitClasses: ['AMB'],
  failsafeSettingKeys: [],
  ...over,
})
const conditionRow = (day: string, over: Partial<ConditionValues> = {}, time = '10:00'): ConditionRow => ({ runAt: T(day, time), asOfDate: `2026-${day}`, values: values(over) })

function metrics(over: Partial<Metrics> = {}): Metrics {
  return {
    period: { from: '2026-11-01', to: '2026-11-30', endsToday: false },
    computedAt: T('12-01', '09:00'),
    enrollments: { activeAtEnd: 120, started: 6, ended: { total: 0, byReason: [] }, toCheckAtLastRun: { count: 3, asOfDate: '2026-11-30' } },
    runs: { completed: 30, noCondition: 0, sourceFailed: 0, daysCompleted: 20, lastRunAt: T('11-30'), lastCompletedAt: T('11-30') },
    conditions: { before: null, changes: [conditionRow('11-02')], atEnd: conditionRow('11-30') },
    tasks: [
      kindMetrics(VISIT, { created: { total: 5, byConditions: [{ conditions: ['appointment_overdue'], count: 5 }] }, openAtEnd: 7, neverAssignedAtEnd: 2, neverContactedAtEnd: 3 }),
      kindMetrics(LAB),
    ],
    now: {
      lastRun: { runAt: T('11-30'), result: 'completed' },
      tasks: [
        { kind: VISIT, open: 6, unassigned: 3, stillMatchingAfterClose: 2, lastCompletedAt: T('11-30') },
        { kind: LAB, open: 0, unassigned: 0, stillMatchingAfterClose: 0, lastCompletedAt: T('11-30') },
      ],
      byAssignee: [],
      enrollmentsToCheck: { count: 3, lastCompletedAt: T('11-30') },
    },
    ...over,
  }
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const patient = (number: string, name: string) => ({
  patientKey: { system: 'https://example.invalid/sid', value: number }, readable: true, unreadableReason: null, name, kana: 'カクウ　カンジャ', birthDate: '1975-06-15', gender: 'male', sourceState: 'readable',
})
const row = (id: string) => ({
  taskId: id, version: 1, kind: VISIT, status: 'open', patient: patient('P-0001', '架空　患者一'),
  triggers: [{ text: '最後の受診から90日（90日以上の条件）' }], lastVisitDate: '2026-08-01', lastAppointment: null, assignee: null,
  contactCount: 0, lastContactResult: null, matchState: null, matchStateText: null, createdAt: T('11-05'),
})

type Server = {
  metrics?: (url: string) => Response | Promise<Response>
  tasks?: (url: string) => Response | Promise<Response>
}
const listBody = (items: unknown[], metric: unknown) => ({ items, stillMatchingAfterClose: [], enrollmentsToCheck: [], lastRun: null, ranToday: false, metric })

/** 頼まれた絞り込みをそのまま返す一覧。 */
function echoList(url: string) {
  const q = new URL(url, 'http://x').searchParams
  const code = q.get('metric')
  return json(listBody([row('t-1')], code === null ? null : { code, kind: q.get('kind'), breakdown: q.get('breakdown'), from: q.get('from'), to: q.get('to') }))
}

function fakeServer(server: Server = {}) {
  const calls: { method: string; url: string }[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    calls.push({ method: init?.method ?? 'GET', url })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url.startsWith('/api/care/metrics')) return (server.metrics ?? (() => json(metrics())))(url)
    if (url.startsWith('/api/care/tasks?')) return (server.tasks ?? echoList)(url)
    if (url === '/api/care/conditions') return json({ sourceKind: 'fixture', conditions: [], limitations: ['説明の全文'], enrollmentsToCheckCount: 0 })
    return new Response('', { status: 404 })
  }))
  return calls
}

const nurse: Session = {
  userId: 'dev-nurse', displayName: '試験 看護師A', roles: ['nurse'],
  permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'patient.basic.read'], idleTimeoutSeconds: 600,
}

async function openMetrics() {
  render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '集計' }))
  await screen.findByRole('region', { name: '選んだ期間の数' })
}
const periodPane = () => screen.getByRole('region', { name: '選んだ期間の数' })
const nowPane = () => screen.getByRole('region', { name: 'いまの数' })

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-01T09:00:00+09:00'))
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('REQ-811 列の見出し（探したか）と0件の文（14.4、HZ-253）', () => {
  const m = metrics()
  const search = (over: Partial<KindMetrics['search']>, runs: Partial<Metrics['runs']> = {}) =>
    columnSearch(kindMetrics(VISIT, { search: { ...kindMetrics(VISIT).search, ...over } }), { ...m, runs: { ...m.runs, ...runs } })

  it('HZ-253：全部の抽出で探した月は印がなく、日数・回数・最後の日を出す', () => {
    expect(search({})).toEqual({ state: 'all', mark: null, lines: ['30日のうち20日探した（30回、最後 2026/11/30）'] })
  })

  it('HZ-253：一部だけ探した月は注意の印と、ほかの回が使っていない・読めないことを出す', () => {
    expect(search({ completed: 14, daysCompleted: 9, notInUse: 17, settingUnreadable: 3 })).toEqual({
      state: 'part',
      mark: '一部の日だけ探した',
      lines: ['30日のうち9日（14回、最後 2026/11/30）', 'ほかの17回は条件を使っていない', 'ほかの3回は条件の設定が読めない'],
    })
  })

  it('HZ-252・HZ-253：一度も探していない月は、理由の4つ（重なりも）を出し、0件を漏れがないと読ませない', () => {
    const none = { completed: 0, daysCompleted: 0, lastCompletedAt: null }
    expect(search(none, { completed: 0, noCondition: 0, sourceFailed: 0 }).lines).toEqual(['抽出をしていない'])
    const all = search({ ...none, notInUse: 31, settingUnreadable: 3 }, { sourceFailed: 1 })
    expect(all.mark).toBe('この期間は探していない')
    expect(all.lines).toEqual(['条件を使っていない（31回）。条件の設定が読めない（3回）。連携元を読めなかった（1回）'])
    expect(createdZero(kindMetrics(VISIT), all)).toEqual({ main: '探していない', note: '0件（漏れがないことにはなりません）' })
    expect(openZero(kindMetrics(VISIT), all, m)).toEqual({ main: '0件', note: 'この期間は探していない' })
  })

  it('HZ-253・HZ-227：途中で抽出が止まった月は「の後は探していない」を添え、月末まで探した月には添えない（日本時間の日付で比べる）', () => {
    const note = (lastCompletedAt: string) => {
      const k = kindMetrics(LAB, { search: { ...kindMetrics(LAB).search, lastCompletedAt } })
      return openZero(k, columnSearch(k, m), m).note
    }
    expect(note(T('11-18'))).toBe('2026/11/18 の後は探していない')
    expect(note(T('11-12'))).toBe('2026/11/12 の後は探していない')
    expect(note(T('11-30'))).toBeNull()
    // UTC では前の日になる時刻（日本時間の 11/30 08:55）。
    expect(note('2026-11-29T23:55:00Z')).toBeNull()
  })

  it('抽出の行の最後の日時は、同じ・違う・後の方だけ null・どちらも null で文が変わる', () => {
    const runs = (lastRunAt: string | null, lastCompletedAt: string | null) => lastRunsText({ ...m.runs, lastRunAt, lastCompletedAt })
    expect(runs(T('11-18', '17:02'), T('11-18', '17:02'))).toBe('この期間の最後の抽出：2026/11/18 17:02。')
    expect(runs(T('11-30', '17:40'), T('11-30', '17:05'))).toBe('この期間の最後の抽出：2026/11/30 17:40。条件を使って終えた最後の抽出：2026/11/30 17:05。')
    expect(runs(T('11-30', '17:40'), null)).toBe('この期間の最後の抽出：2026/11/30 17:40。条件を使って終えた抽出はありません。')
    expect(runs(null, null)).toBe('この期間は抽出をしていません。')
  })
})

describe('REQ-811 使っていた条件（14.5、HZ-259・HZ-260）', () => {
  const since = conditionsOfKind(VISIT)[1]!
  const bad = { sinceLastVisitDays: null, failsafeSettingKeys: ['care.extraction.since_last_visit_days'] }
  const line = (...rows: ConditionRow[]) => conditionLine(rows, since)

  it('HZ-259：途中の間だけ読めないときは、値の並びに入れず、間を出す', () => {
    expect(line(conditionRow('11-01'), conditionRow('11-02', bad), conditionRow('11-05', {}))).toEqual({
      code: 'since_last_visit', text: '最終受診からの期間：90日', span: '（2026/11/02 の抽出から、2026/11/05 の前まで）',
    })
  })

  it('HZ-259：期間の全部で読めなければ「使っていない」と書かず「設定が読めない」とする', () => {
    expect(line(conditionRow('11-02', bad))).toMatchObject({ text: '最終受診からの期間：設定が読めない', span: '（2026/11/02 の抽出から、期間の終わりまで）' })
    expect(line(conditionRow('11-02', { sinceLastVisitDays: null }))).toMatchObject({ text: '最終受診からの期間：使っていない', span: null })
  })

  it('HZ-259：同じ日に読めなくなって直ったときは時刻を添え、間が2つなら「ほかに1回」とする', () => {
    expect(line(conditionRow('11-02', bad, '09:10'), conditionRow('11-02', {}, '13:25')).span).toBe('（2026/11/02 09:10 の抽出から、2026/11/02 13:25 の前まで）')
    expect(line(conditionRow('11-02', bad), conditionRow('11-03'), conditionRow('11-04', bad), conditionRow('11-05')).span).toBe(
      '（2026/11/02 の抽出から、2026/11/03 の前まで。ほかに1回。下の「条件の値の移り変わり」）',
    )
  })

  it('HZ-260：値が変わったら前後と最初に抽出した日を出し、2回以上は縮める', () => {
    expect(line(conditionRow('11-02'), conditionRow('11-10', { sinceLastVisitDays: 120 })).text).toBe('最終受診からの期間：90日 → 120日（2026/11/10 の抽出から）')
    expect(line(conditionRow('11-02'), conditionRow('11-10', { sinceLastVisitDays: 120 }), conditionRow('11-20', { sinceLastVisitDays: 30 })).text).toBe(
      '最終受診からの期間：90日 → … → 30日（2回変わった。下の「条件の値の移り変わり」）',
    )
  })
})

describe('REQ-811 いまの数の知らせ（14.4、V-55、HZ-254）', () => {
  const now = (result: string, visit: string | null, lab: string | null, check: string | null): Metrics['now'] => ({
    lastRun: { runAt: T('12-01', '08:55'), result },
    tasks: [
      { kind: VISIT, open: 0, unassigned: 0, stillMatchingAfterClose: visit === null ? null : 0, lastCompletedAt: visit },
      { kind: LAB, open: 0, unassigned: 0, stillMatchingAfterClose: lab === null ? null : 0, lastCompletedAt: lab },
    ],
    byAssignee: [],
    enrollmentsToCheck: check === null ? null : { count: 0, lastCompletedAt: check },
  })
  const old = T('11-30', '17:05')
  const fresh = T('12-01', '08:55')

  it('HZ-254：連携元の失敗・条件なしの後は、前の抽出の数であることを、開いている作業が0件でも出す', () => {
    expect(nowNotice(now('source_failed', old, old, old))).toBe(
      '最後の抽出（2026/12/01 08:55）は連携元を読めませんでした。「閉じた後も残っている患者」と「台帳の要確認」は、前の抽出の数です。その抽出の後に条件に当たった患者は、「開いている作業」にも入っていません。',
    )
    expect(nowNotice(now('no_condition', old, old, old))).toContain('条件を1つも使っていません')
  })

  it('HZ-254：片方の種類だけ古ければ、その種類の名前で出す', () => {
    expect(nowNotice(now('completed', fresh, old, fresh))).toBe(
      '最後の抽出（2026/12/01 08:55）は「検査の結果なし」を探していません。「検査の結果なし」の「閉じた後も残っている患者」は、前の抽出の数です。その抽出の後に「検査の結果なし」の条件に当たった患者は、「開いている作業」にも入っていません。',
    )
  })

  it('HZ-254：一度も抽出していない・どの数も確かめていない・確かめ済みの片方だけ、の3つを分ける', () => {
    expect(nowNotice({ ...now('completed', null, null, null), lastRun: null })).toBe('まだ一度も抽出していません。')
    expect(nowNotice(now('source_failed', null, null, null))).toBe('最後の抽出（2026/12/01 08:55）は連携元を読めませんでした。')
    expect(nowNotice(now('completed', fresh, null, fresh))).toBeNull()
  })
})

describe('REQ-811 K10 の見出し（14.6、HZ-257・HZ-258）', () => {
  const drill = (metric: string, breakdown: string | null = null): Drill => ({ type: 'metric', metric, kind: VISIT, from: '2026-11-01', to: '2026-11-30', breakdown, count: 1 })

  it('HZ-258：数の種類と内訳が見出しに出る', () => {
    expect(drillTitle(drill('created', 'appointment_overdue'), 5)).toBe('受診中断：この期間に拾った作業（予定の超過だけ）　5件')
    expect(drillTitle(drill('open_at_end'), 7)).toBe('受診中断：期間の終わりに開いていた作業　7件')
    expect(drillTitle(drill('never_assigned_at_end'), 2)).toBe('受診中断：期間の終わりに、一度も担当を決めていなかった作業　2件')
    expect(drillTitle(drill('never_contacted_at_end'), 3)).toBe('受診中断：期間の終わりに、一度も連絡を試みていなかった作業　3件')
    expect(drillTitle(drill('done', 'other'), 2)).toContain('この期間に対応済みにした作業（')
  })

  it('HZ-257：期間の終わりの数には、終わりより後に閉じた作業が入ることを書き、今日までの期間には書かない', () => {
    const read = T('12-01', '09:04')
    expect(drillSubtitle(drill('open_at_end'), read, '2026-12-01')).toBe(
      '期間 2026/11/01〜2026/11/30。2026/12/01 09:04 に読んだ一覧です。期間の終わり（2026/11/30）より後に閉じた作業も入っています。',
    )
    expect(drillSubtitle(drill('never_contacted_at_end'), read, '2026-12-01')).toContain('より後に連絡した作業・閉じた作業も入っています。')
    expect(drillSubtitle(drill('open_at_end'), read, '2026-11-30')).toBe('期間 2026/11/01〜2026/11/30（今日までの途中）。2026/12/01 09:04 に読んだ一覧です。')
  })
})

describe('REQ-811 画面K9・K10（14.3〜14.7）', () => {
  it('HZ-253・HZ-255：期間といまを分け、開いても抽出を動かさず、null は0件と出さない', async () => {
    const calls = fakeServer({
      metrics: () => json(metrics({
        enrollments: { activeAtEnd: 0, started: 0, ended: { total: 0, byReason: [] }, toCheckAtLastRun: null },
        now: {
          lastRun: null,
          tasks: [
            { kind: VISIT, open: 0, unassigned: 0, stillMatchingAfterClose: null, lastCompletedAt: null },
            { kind: LAB, open: 0, unassigned: 0, stillMatchingAfterClose: null, lastCompletedAt: null },
          ],
          byAssignee: [],
          enrollmentsToCheck: null,
        },
      })),
    })
    await openMetrics()
    expect(within(periodPane()).getByText('まだ確かめていない', { exact: false })).toBeTruthy()
    expect(within(nowPane()).getAllByText('まだ確かめていない', { exact: false }).length).toBeGreaterThanOrEqual(3)
    expect(screen.getByText(/受診した人数ではありません/)).toBeTruthy()
    expect(calls.filter((c) => c.method === 'POST')).toEqual([])
  })

  it('HZ-258：数を押すと、その数の条件で一覧を読み、戻るとフォーカスが押した数に戻り、抽出は動かない', async () => {
    const calls = fakeServer()
    await openMetrics()
    const open = within(periodPane()).getByRole('button', { name: /期間の終わりに開いていた作業7件の一覧を開く/ })
    fireEvent.click(open)
    await screen.findByText(/^受診中断：期間の終わりに開いていた作業\s1件$/)
    expect(calls.at(-1)!.url).toBe('/api/care/tasks?metric=open_at_end&kind=missed_visit_follow_up&from=2026-11-01&to=2026-11-30')
    expect(screen.getByText('集計では7件でした（その後に変わっています）。')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '集計に戻る' }))
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toContain('期間の終わりに開いていた作業7件'))
    expect(calls.filter((c) => c.method === 'POST')).toEqual([])
  })

  it('HZ-258：「一度も連絡を試みていない」の数からも降りられる', async () => {
    const calls = fakeServer()
    await openMetrics()
    fireEvent.click(within(periodPane()).getByRole('button', { name: /一度も連絡を試みていない.*3件の一覧を開く/ }))
    await screen.findByText(/^受診中断：期間の終わりに、一度も連絡を試みていなかった作業\s1件$/)
    expect(calls.at(-1)!.url).toContain('metric=never_contacted_at_end&')
  })

  it('HZ-258：応答の絞り込みが頼んだものと違えば、行を出さず失敗にする', async () => {
    fakeServer({ tasks: () => json(listBody([row('t-1')], null)) })
    await openMetrics()
    fireEvent.click(within(periodPane()).getByRole('button', { name: /期間の終わりに開いていた作業7件の一覧を開く/ }))
    await screen.findByText(/一覧を読み込めませんでした（作業がないのではありません）/)
    expect(screen.queryByRole('table')).toBeNull()
  })

  it('HZ-257：前の月を続けて押し、前の応答が後から届いても、後に頼んだ期間だけを出す', async () => {
    const pending: ((r: Response) => void)[] = []
    fakeServer({ metrics: (url) => (url.includes('from=') ? new Promise<Response>((resolve) => pending.push(resolve)) : json(metrics())) })
    await openMetrics()
    const previous = () => screen.getByRole('button', { name: '前の月' })
    fireEvent.click(previous())
    fireEvent.click(previous())
    const month = (from: string, to: string) => json(metrics({ period: { from, to, endsToday: false } }))
    await act(async () => pending[1]!(month('2026-09-01', '2026-09-30')))
    await act(async () => pending[0]!(month('2026-10-01', '2026-10-31')))
    const heading = () => within(screen.getByRole('group', { name: '集計の期間' }))
    expect(heading().getByText('2026/09/01〜2026/09/30')).toBeTruthy()
    expect(heading().queryByText('2026/10/01〜2026/10/31')).toBeNull()
  })

  it('HZ-257：サーバーの400では、見出しの期間と数を両方とも前の応答に戻し、欄の下に誤りを出す', async () => {
    fakeServer({ metrics: (url) => (url.includes('from=') ? json({ type: 'about:blank', status: 400, errors: { to: ['期間を確かめてください。'] } }, 400) : json(metrics())) })
    await openMetrics()
    fireEvent.click(screen.getByRole('button', { name: '前の月' }))
    await screen.findByText('期間を確かめてください。')
    expect(within(screen.getByRole('group', { name: '集計の期間' })).getByText('2026/11/01〜2026/11/30')).toBeTruthy()
    expect(within(periodPane()).getAllByRole('table').length).toBeGreaterThan(0)
  })

  it('最初の読み込みの失敗は0件と読ませず、前の月と次の月を押せなくする', async () => {
    fakeServer({ metrics: () => new Response('', { status: 500 }) })
    render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '集計' }))
    await screen.findByText('継続管理の数を集計できませんでした（0件なのではありません）。通信を確かめて、［数え直す］を押してください。')
    expect(screen.getByRole('button', { name: '前の月' })).toHaveProperty('disabled', true)
    expect(screen.getByRole('button', { name: '次の月' })).toHaveProperty('disabled', true)
  })

  it('［数え直す］の失敗は前の数を残し、いつの数かを出す', async () => {
    let fail = false
    fakeServer({ metrics: () => (fail ? new Response('', { status: 500 }) : json(metrics())) })
    await openMetrics()
    fail = true
    fireEvent.click(screen.getByRole('button', { name: '数え直す' }))
    await screen.findByText('数え直せませんでした。下は 2026/12/01 09:00 に数えた数です。')
    expect(within(periodPane()).getAllByRole('table').length).toBeGreaterThan(0)
  })
})
