// 検査漏れの作業の画面（#562。docs/specs/missed-lab-follow-up.md 12.11 の、担当が「実装者」の行の画面の試験）。
// 受入試験（qa）は missedLab.acceptance.test.tsx、見える範囲は web/e2e/missed-lab.e2e.ts。架空の患者だけを使う。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import type { Conditions } from './api'
import { limitationLine } from './labFollowUp'

type Json = Record<string, unknown>
const LAB = 'missed_lab_follow_up'
const VISIT = 'missed_visit_follow_up'
const staffA = { staffId: 'st-a', displayName: '試験 看護師A' }
const key = (value: string) => ({ system: 'https://example.invalid/sid', value })
const person = (n: string, name: string, over: Json = {}): Json => ({
  patientKey: key(n), readable: true, unreadableReason: null, name, kana: 'シケン', birthDate: '1975-06-15', gender: 'male', sourceState: 'readable', ...over,
})
const order = (over: Json = {}): Json => ({
  orderedOn: '2026-11-25', due: 'dated', basisDate: '2026-11-25', elapsedDays: 28, state: 'no_result', coverage: 'in_task', linkedCollectedOn: null, ...over,
})

function task(over: Json = {}): Json {
  return {
    taskId: 't-lab', version: 5, kind: LAB, status: 'open', patient: person('P-0001', '架空　夏男'),
    triggers: [{ text: '検査の日（2026/11/25）から28日たって、結び付いた結果がない（14日以上の条件）', referenceDate: '2026-11-25' }],
    lastVisitDate: '2026-11-25', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null, matchState: 'matching', matchStateText: null, matchStateAsOf: '2026-12-22',
    createdAt: '2026-12-10T00:00:00Z', labReasonsResolved: false, uncoveredOrderCount: 0, otherOpenTasks: [], phone: null, serverToday: '2026-12-23', appointments: [], assignments: [], contacts: [],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staffA }, outcome: null, closedAt: null, closedBy: null, closeNote: null,
    labReadable: true, labUnreadableReason: null, labOrders: [order()], resultsWithoutOrderCount: 0, ...over,
  }
}
const visit = (over: Json = {}): Json =>
  task({ taskId: 't-visit', kind: VISIT, triggers: [{ text: '最後の受診（2026/11/25）から28日（14日以上の条件）' }], labReadable: null, labOrders: null, labReasonsResolved: null, uncoveredOrderCount: null, resultsWithoutOrderCount: null, ...over })

const condition = (kind: string, inUse: boolean, source = 'stored'): Json => ({ kind, name: null, text: `条件 ${kind}`, inUse, source })
const conditionsOf = (overdue: boolean, since: boolean, lab: boolean, source = 'stored') => [
  condition('appointment_overdue', overdue, source), condition('since_last_visit', since, source), condition('lab_order_without_result', lab, source),
]

type Server = { tasks?: Json[]; conditions?: Json[]; still?: Json[]; toCheck?: Json[]; limitations?: string[] }
function serve(server: Server) {
  const calls: string[] = []
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    calls.push(`${init?.method ?? 'GET'} ${url}`)
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/care/conditions')
      return json({ sourceKind: 'zero', repickAfterCloseDays: null, conditions: server.conditions ?? conditionsOf(false, true, true), limitations: server.limitations ?? ['説明1', '説明2'], enrollmentsToCheckCount: 0 })
    if (url === '/api/care/extraction-runs') return json({ runId: 'r', outcome: 'completed' })
    if (url.startsWith('/api/care/tasks?'))
      return json({ items: server.tasks ?? [], stillMatchingAfterClose: server.still ?? [], enrollmentsToCheck: server.toCheck ?? [], lastRun: { runAt: '2026-12-22T09:12:00+09:00' }, ranToday: true })
    const id = /^\/api\/care\/tasks\/([^/?]+)$/.exec(url)?.[1]
    const found = (server.tasks ?? []).find((t) => t.taskId === id)
    if (found !== undefined) return json(found)
    if (url.endsWith('/close')) return json({})
    return new Response('', { status: 404 })
  }))
  return calls
}

const nurse: Session = {
  userId: 'dev-nurse', displayName: '試験 看護師A', roles: ['nurse'], idleTimeoutSeconds: 600, environment: null,
  permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'patient.basic.read', 'record.history.read.view', 'specimen.collect.view'],
}
const squeeze = (t: string | null) => (t ?? '').replace(/\s+/g, '')
const text = () => squeeze(document.body.textContent)

async function openList(server: Server) {
  const calls = serve(server)
  render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('heading', { name: '台帳の要確認' })
  return calls
}
const row = (name: RegExp) => screen.getByRole('row', { name })
async function openDetail(t: Json, more: Json[] = []) {
  const calls = await openList({ tasks: [t, ...more] })
  const target = within(screen.getByRole('table')).getAllByRole('row')[1]
  fireEvent.keyDown(target, { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
  return calls
}
const orders = () => screen.getByRole('region', { name: /検査の指示（この画面を開いたときの内容）/ })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('12.3 K1：種類と、もう一方の作業', () => {
  it('2種類の開いた作業を持つ患者：種類ともう一方の作業（担当）が、両方の行に出る', async () => {
    await openList({
      tasks: [
        visit({ otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee: null }] }),
        task({ otherOpenTasks: [{ taskId: 't-visit', kind: VISIT, assignee: { ...staffA, valid: true, isCurrentUser: false } }] }),
      ],
    })
    const [first, second] = within(screen.getByRole('table')).getAllByRole('row').slice(1)
    expect(squeeze(within(first).getAllByRole('cell')[0].textContent)).toContain('ほかに開いている作業：検査の結果なし（担当なし）')
    expect(squeeze(within(first).getAllByRole('cell')[1].textContent)).toMatch(/^受診中断/)
    expect(squeeze(within(second).getAllByRole('cell')[0].textContent)).toContain('ほかに開いている作業：受診中断（担当：試験看護師A）')
    expect(squeeze(within(second).getAllByRole('cell')[1].textContent)).toMatch(/^検査の結果なし/)
  })

  it('連携元で読めなくなった患者：要確認の欄と、登録を終える窓（K8）に、2つの作業が出る。拾わなくなることも書く', async () => {
    const openTasks = [{ taskId: 't-visit', kind: VISIT }, { taskId: 't-lab', kind: LAB }]
    await openList({ toCheck: [{ enrollmentId: 'en-1', version: 2, patientKey: key('P-0001'), state: 'not_found', stateText: '連携元で患者が見つからない', sinceDate: '2026-12-21', primaryStaff: staffA, openTasks }] })
    const section = screen.getByRole('region', { name: '台帳の要確認' })
    expect(squeeze(section.textContent)).toContain('開いた作業（2件）：')
    expect(within(section).getByRole('button', { name: '受診中断の作業を開く' })).toBeTruthy()
    expect(within(section).getByRole('button', { name: '検査の結果なしの作業を開く' })).toBeTruthy()
    fireEvent.click(within(section).getByRole('button', { name: '登録を終える' }))
    const dialog = squeeze((await screen.findByRole('dialog')).textContent)
    expect(dialog).toContain('受診中断・検査の結果なし（2件）')
    expect(dialog).toContain('登録を終えても、作業は開いたままです。それぞれ閉じるか取り消してください。')
    expect(dialog).toContain('登録を終えると、この患者の受診の途切れも、結果のない検査の指示も拾いません。')
  })

  it('種類で絞っても読み直さず、要確認と「閉じた後も」は絞らない。空のときは種類も書く。件数は全部の種類の数だと書く', async () => {
    const still = [LAB, VISIT].map((kind) => ({ enrollmentId: 'en-1', patientKey: key('P-0001'), patient: person('P-0001', '架空　夏男'), kind, closedTaskId: `c-${kind}`, closedStatus: 'done', closedOutcome: 'other', closedAt: null, text: '閉じた後も当たっている' }))
    const calls = await openList({ tasks: [visit()], still })
    const reads = () => calls.filter((c) => c.startsWith('GET /api/care/tasks?')).length
    const before = reads()
    fireEvent.change(screen.getByRole('combobox', { name: '種類' }), { target: { value: LAB } })
    expect(text()).toContain('開いている作業はありません（絞り込み：すべて、種類：検査の結果なし）')
    expect(text()).toContain('件数は、すべての種類の数です')
    expect(reads()).toBe(before)
    const rows = within(screen.getByRole('region', { name: '閉じた後も残っている患者' })).getAllByRole('listitem').map((li) => squeeze(li.textContent))
    expect(rows[0]).toMatch(/^検査の結果なし/)
    expect(rows[1]).toMatch(/^受診中断/)
    // 閉じた作業へ切り替えても、選んだ種類は保つ
    fireEvent.click(screen.getByRole('button', { name: '閉じた作業' }))
    await waitFor(() => expect(text()).toMatch(/閉じた作業はありません（\d{4}\/\d{2}\/\d{2}から、種類：検査の結果なし）/))
  })
})

describe('12.3 K1：抽出の後の印', () => {
  const REMAIN = '結果のない指示が残っている'
  const OTHER = 'この作業の理由にない、結果のない指示がほかに1件ある'
  const DONE = 'この作業の指示は、すべて結果が結び付いたか、取り消された。確かめて閉じてください'
  const DROPPED = 'この作業の指示は条件に当たらなくなったが、結果のないものがある（受診の取り消しか、日数の設定の変更）'
  const LAST = '最後に確かめたときは、この作業の理由にない、結果のない指示がほかに1件あった'
  it.each([
    ['matching・外0', { matchState: 'matching' }, null, false],
    ['matching・外1', { matchState: 'matching', uncoveredOrderCount: 1 }, OTHER, false],
    ['済んだ・外0', { matchState: 'no_longer_matching', labReasonsResolved: true }, DONE, false],
    ['済んだ・外1', { matchState: 'no_longer_matching', labReasonsResolved: true, uncoveredOrderCount: 1 }, `${DONE}。${OTHER}`, true],
    ['条件から外れた', { matchState: 'no_longer_matching', labReasonsResolved: false }, DROPPED, true],
    ['unreadable・外1', { matchState: 'unreadable', uncoveredOrderCount: 1 }, `連携元で患者を読めない。${LAST}`, false],
    ['out_of_scope・外1', { matchState: 'out_of_scope', uncoveredOrderCount: 1 }, `管理対象から外れた。${LAST}`, false],
  ] as [string, Json, string | null, boolean][])('%s', async (_label, over, words, attention) => {
    await openList({ tasks: [task({ ...over, matchStateText: words })] })
    const cell = squeeze(within(row(/P-0001/)).getAllByRole('cell')[6].textContent)
    expect(cell).toBe(squeeze(`${attention ? REMAIN : ''}${words ?? ''}`))
  })

  it('検査の条件をいま使っていないときだけ、検査の結果なしの行の印の前に抽出の日を付ける', async () => {
    const tasks = [task({ matchStateText: '印の文' }), visit({ patient: person('P-0002', '架空　次郎'), matchStateText: '印の文' })]
    await openList({ tasks, conditions: conditionsOf(false, true, false) })
    expect(squeeze(within(row(/P-0001/)).getAllByRole('cell')[6].textContent)).toBe('2026/12/22の抽出：印の文')
    expect(squeeze(within(row(/P-0002/)).getAllByRole('cell')[6].textContent)).toBe('印の文')
    cleanup()
    await openList({ tasks })
    expect(squeeze(within(row(/P-0001/)).getAllByRole('cell')[6].textContent)).toBe('印の文')
  })
})

describe('12.3 K1：拾えない漏れの1行と、説明の全文（HZ-202・HZ-216・HZ-227）', () => {
  const line = (conditions: Json[]) => limitationLine({ conditions } as unknown as Conditions)
  it.each([
    ['最終受診＋検査', conditionsOf(false, true, true), '別の用件の受診や予約がある患者、次の受診がまだない検査の指示、一部だけ届いた結果'],
    ['3つとも', conditionsOf(true, true, true), '別の用件の受診や予約がある患者、次の受診がまだない検査の指示、一部だけ届いた結果'],
    ['予定の超過＋検査', conditionsOf(true, false, true), '予約を取り消したままの患者、別の用件で受診した患者、次の受診がまだない検査の指示'],
    ['検査だけ', conditionsOf(false, false, true), '受診の途切れた患者、次の受診がまだない検査の指示、一部だけ届いた結果'],
    ['最終受診（検査は使わない）', conditionsOf(true, true, false), '別の用件の受診や予約がある患者、検査の結果がない指示'],
    ['予定の超過だけ', conditionsOf(true, false, false), '予約を取り消したままの患者、別の用件で受診した患者、検査の結果がない指示'],
  ])('%s：受診中断と検査の両方の例が出る', (_label, conditions, examples) => {
    expect(line(conditions)).toBe(`ここに出ない漏れもあります（${examples}など）`)
  })
  it('1つも使っていない・設定が読めない：例を並べず、何も拾っていないと書く', () => {
    expect(line(conditionsOf(false, false, false))).toBe('いまは何も拾っていません（抽出の条件を1つも使っていないため）。')
    expect(line(conditionsOf(false, false, false, 'failsafe'))).toBe('いまは何も拾っていません（抽出の条件の設定が読めないため）。')
  })

  it.each([
    ['使う', conditionsOf(false, true, true)],
    ['使わない', conditionsOf(false, true, false)],
  ])('検査の条件を%s：説明の全文が表の下に畳まずに出て、［説明を見る（N件）］で見出しにフォーカスが移る', async (_label, conditions) => {
    await openList({ tasks: [task()], conditions, limitations: ['架空の説明その1', '架空の説明その2', '架空の説明その3'] })
    const heading = screen.getByRole('heading', { name: /拾えない患者・指示と/ })
    const table = screen.getByRole('table')
    expect(table.compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(screen.getByText('架空の説明その3')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '説明を見る（3件）' }))
    expect(document.activeElement).toBe(heading)
  })
})

describe('12.4・12.5 K2：検査の指示', () => {
  it('まとまり3つと、結果の言葉4つが別々に出る。確かめられない指示を「結び付いた結果がない」と出さず、日付は拾ったときのものと書く', async () => {
    await openDetail(
      task({
        labOrders: [
          order({ state: 'unknown', orderedOn: null, due: null, basisDate: '2025-11-10', elapsedDays: null }),
          order({ state: 'result_linked', linkedCollectedOn: '2026-11-26' }),
          order({ state: 'order_ended' }),
          order({ coverage: 'uncovered', due: 'next_visit', basisDate: null, elapsedDays: null }),
          order({ coverage: 'settled', due: 'next_visit' }),
        ],
      }),
    )
    const body = squeeze(orders().textContent)
    for (const heading of ['この作業の理由の指示（3件）', 'ほかの、結果のない指示（1件）', '前の作業で対応済みにした指示（1件）']) expect(body).toContain(heading)
    const rows = within(orders()).getAllByRole('row').map((r) => squeeze(r.textContent))
    const unknown = rows.find((r) => r.includes('確かめられない'))!
    expect(unknown).toBe('分かりません2025/11/10（拾ったとき）―確かめられない（指示を読めない）分かりません')
    expect(unknown).not.toContain('結び付いた結果がない')
    expect(rows.some((r) => r.includes('結果あり2026/11/26'))).toBe(true)
    expect(rows.some((r) => r.includes('指示は終わっている（取消など）'))).toBe(true)
    expect(rows.some((r) => r.includes('まだ受診がない（次回の受診時）―結び付いた結果がない'))).toBe(true)
    expect(rows.some((r) => r.includes('2026/11/25（次回の受診時）28日'))).toBe(true)
    expect(body).toContain('「結果あり」は、結果が1つでも結び付いていることです。指示した検査の全部とは限りません。')
    expect(body).toContain('確かめられない指示の結果は、本体の患者の画面で確かめてください。')
  })

  const gone = { readable: false, name: null }
  it.each([
    ['condition-not-in-use', {}, '分かりません（「検査の結果なし」の条件を使っていないため、指示と結果を読んでいません）。', false],
    ['condition-not-in-use', { ...gone, unreadableReason: 'source-unavailable' }, '分かりません（「検査の結果なし」の条件を使っていないため', false],
    ['setting-unreadable', {}, '分かりません（「検査の結果なし」の条件の設定が読めないため、指示と結果を読んでいません）。', false],
    ['source-state', { sourceState: 'deceased' }, '分かりません（連携元で死亡のため、指示と結果を読んでいません）。', false],
    ['source-unavailable', {}, '検査の指示と結果を読み込めませんでした（指示がないのではありません）。', true],
    ['source-unavailable', { ...gone, unreadableReason: 'source-unavailable' }, '分かりません（連携元を読めません）', true],
    ['malformed', {}, '検査の記録の形が正しくないため、読めませんでした（指示がないのではありません）。', false],
    ['malformed', { ...gone, unreadableReason: 'malformed' }, '分かりません（連携元を読めません）', false],
    ['not-found', { ...gone, unreadableReason: 'not-found' }, '分かりません（連携元を読めません）', false],
  ] as [string, Json, string, boolean][])('読めない理由 %s（患者 %o）：わけを書き、「指示はありません」と読ませない', async (reason, patient, words, retry) => {
    const calls = await openDetail(task({ labReadable: false, labUnreadableReason: reason, labOrders: null, resultsWithoutOrderCount: null, patient: person('P-0001', '架空　夏男', patient) }))
    const body = squeeze(orders().textContent)
    expect(body).toContain(squeeze(words))
    expect(body).not.toMatch(/指示はありません|0件/)
    expect(within(orders()).queryByRole('table')).toBeNull()
    const button = within(orders()).queryByRole('button', { name: '読み直す' })
    expect(button !== null).toBe(retry)
    if (button !== null) {
      const reads = () => calls.filter((c) => c === 'GET /api/care/tasks/t-lab').length
      const before = reads()
      fireEvent.click(button)
      await waitFor(() => expect(reads()).toBe(before + 1))
    }
  })

  it('検査の条件を使っていないときは、印がいつの抽出のものかと、その後の変化が入っていないことを書く', async () => {
    await openDetail(task({ labReadable: false, labUnreadableReason: 'condition-not-in-use', labOrders: null, matchStateText: '印の文', matchStateAsOf: '2026-12-18' }))
    expect(text()).toContain('印（2026/12/18の抽出）：印の文')
    expect(text()).toContain('「検査の結果なし」の条件は、いまは使っていません。上の印は2026/12/18の抽出のもので、その後の変化は入っていません。')
  })
})

describe('12.4・12.6：窓の行と、フォーカス', () => {
  it.each([
    ['読めた・いまは0件', { uncoveredOrderCount: 1 }, null],
    ['読めた・いまは2件', { uncoveredOrderCount: 1, labOrders: [order(), order({ coverage: 'uncovered' }), order({ coverage: 'uncovered' })] }, 'この作業の理由にない、結果のない指示がほかに2件あります。'],
    ['読めない', { uncoveredOrderCount: 1, labReadable: false, labUnreadableReason: 'malformed', labOrders: null }, '最後に確かめたときは、この作業の理由にない、結果のない指示がほかに1件ありました。'],
  ] as [string, Json, string | null][])('理由の外の指示の数（%s）：読めたときはいま読んだ数、読めないときは最後に確かめたときの数', async (_label, over, expected) => {
    await openDetail(task(over))
    for (const name of [/^作業を閉じる/, /^作業を取り消す/]) {
      fireEvent.click(screen.getByRole('button', { name }))
      const dialog = await screen.findByRole('dialog')
      if (expected === null) expect(squeeze(dialog.textContent)).not.toContain('この作業の理由にない')
      else expect(squeeze(dialog.textContent)).toContain(expected)
      if (over.labReadable === false) expect(squeeze(dialog.textContent)).toContain('この作業の指示：検査の日2026/11/25。いまの結果は分かりません')
      fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    }
  })

  it('「他院へ移った」と「終える」を選ぶと、閉じる内容に、もう一方の作業が開いたままだと書く', async () => {
    await openDetail(task({ otherOpenTasks: [{ taskId: 't-visit', kind: VISIT, assignee: null }] }))
    fireEvent.click(screen.getByRole('button', { name: /^作業を閉じる/ }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    fireEvent.click(within(dialog).getByRole('radio', { name: '終える' }))
    expect(squeeze(dialog.textContent)).toContain('台帳の登録も終える（「受診中断」の作業は開いたままです）')
  })

  it('もう一方の作業へ替えると、替わったことを知らせ、フォーカスは画面の見出しに移る。連絡の記録を書いている間は替えられない', async () => {
    const lab = task({ otherOpenTasks: [{ taskId: 't-visit', kind: VISIT, assignee: null }] })
    await openDetail(lab, [visit({ otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee: null }] })])
    fireEvent.click(screen.getByRole('button', { name: '連絡を記録する' }))
    expect(screen.getByRole('button', { name: '受診中断の作業を開く' })).toHaveProperty('disabled', true)
    expect(text()).toContain('連絡の記録を書いています。記録するか、やめてから開いてください')
    expect(text()).toContain('「受診中断」の作業の連絡は、その作業に記録されています')
    fireEvent.click(screen.getByRole('button', { name: 'やめる' }))
    fireEvent.click(screen.getByRole('button', { name: '受診中断の作業を開く' }))
    await screen.findByText('受診中断の作業に替わりました')
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: /受診中断の対応/ }))
    expect(text()).not.toContain('作業の患者が替わりました')
  })

  it('閉じた後も、文例を入れた後も、フォーカスは body に落ちない', async () => {
    await openDetail(task({ matchState: 'no_longer_matching' }))
    fireEvent.click(screen.getByRole('button', { name: /^作業を取り消す/ }))
    const cancel = await screen.findByRole('dialog')
    fireEvent.click(within(cancel).getByRole('button', { name: '文例を入れる' }))
    expect(document.activeElement).toBe(within(cancel).getByRole('textbox'))
    fireEvent.click(within(cancel).getByRole('button', { name: 'やめる' }))
    fireEvent.click(screen.getByRole('button', { name: /^作業を閉じる/ }))
    const close = await screen.findByRole('dialog')
    fireEvent.click(within(close).getByRole('radio', { name: /その他/ }))
    fireEvent.change(within(close).getByRole('textbox'), { target: { value: '架空のメモ' } })
    fireEvent.click(within(close).getByRole('button', { name: '作業を閉じる' }))
    await screen.findByText(/作業を閉じました/)
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
  })
})
