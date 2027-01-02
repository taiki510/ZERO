// #561（M5-07「次回の目安」による抽出、リスクA）の画面の受入試験の部品（実装前）。テスト担当が、実装者とは独立に書いた。
// 物差しは、#561 の【画面の設計】第1版と第2版（4.2・7節・10節の差し替え）、その確かめの推奨 R1〜R4・R6〜R10。
// 応答の項目名と符号は、PR #1175 で入った API（CareReadEndpoints.cs の nextVisitGuide・triggers[]・visitConfirmable、設定の行）から写した。
//
// 設計が決めていなくて推測した点（食い違えば、設計のコメントか試験のどちらかを直す）：
//  P1 文は、要素の切れ目や空白によらず、空白を除いてつないだ文字で照らす（文の途中の要素の分け方は決まっていないため）。
//  P2 「次回の目安」の節は、見出し（heading）を持つ section。中の見出しと値の組は、今の care-facts と同じ dt・dd。
//  P3 注意の形・エラーの知らせは、共通部品の Notice か Mark。形そのものは画面の確認で見て、ここでは文だけを照らす。
//  P4 R1・R3・R4・R9 は、足す文の中身だけが決まり、言い回しが決まっていない。決まっている部分は文の全体で、足す部分は「何を言うか・何を言わないか」で照らす。
// 架空の患者・職員だけを使う。このファイルの試験（部品自身の確かめ）は、直接流すときだけ動く（correctionKit.test.tsx と同じ形）。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

export type Json = Record<string, unknown>
export const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
/** 応答が届かない（送ったかどうか分からない）。 */
export const lost = () => Promise.reject(new TypeError('Failed to fetch'))
export function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

export const LAB = 'missed_lab_follow_up'
export const VISIT = 'missed_visit_follow_up'
export const C4 = 'next_visit_unbooked'
/** サーバーの今日。実行した日の端末の時計とは、いつも違う日（数え間違えると分かるように、実際の日より前に置く）。 */
export const TODAY = '2026-11-28'
export const staffA = { staffId: 'st-a', displayName: '試験 看護師A' }

export const person = (number: string, name: string, kana: string, over: Json = {}): Json => ({
  patientKey: { system: 'https://example.invalid/sid', value: number }, readable: true, unreadableReason: null,
  name, kana, birthDate: '1975-06-15', age: 51, gender: 'male', sourceState: 'readable', ...over,
})
export const p1 = person('P-0001', '架空　夏男', 'カクウ　ナツオ')
/** P-0001 と同じ読み（取り違えやすい組）。 */
export const p2 = person('P-0002', '架空　夏雄', 'カクウ　ナツオ', { birthDate: '1981-02-03', age: 45 })
export const unreadablePatient: Json = { patientKey: { system: 'https://example.invalid/sid', value: 'P-0001' }, readable: false, unreadableReason: 'source-unavailable', name: null }

// ---- 目安（詳細の nextVisitGuide） ----

/** 11/03 の受診で 11/04 を目安に記録し、予約がないまま今日（11/28）になった。 */
export const guide = (over: Json = {}): Json => ({
  readable: true, unreadableReason: null, state: 'unbooked', overdue: true, baseDate: '2026-11-03', targetDate: '2026-11-04', category: 'not_booked', latestVisitAfterBase: null, ...over,
})
export const unread = (reason: string): Json => ({
  readable: false, unreadableReason: reason, state: null, overdue: null, baseDate: null, targetDate: null, category: null, latestVisitAfterBase: null,
})
export const noGuide = guide({ state: 'none', overdue: false, baseDate: null, targetDate: null, category: null })
export const withdrawn = guide({ state: 'withdrawn', overdue: false, targetDate: null, category: null })

// ---- 作業 ----

const trigger = (condition: string, basis: string, text: string, referenceDate: string): Json => ({
  condition, basis, referenceRef: 'r', referenceDate, thresholdDays: 14, elapsedDays: 15, asOfDate: '2026-11-19', text,
})
export const guideTrigger = trigger(C4, 'next_visit_guide', '次回の目安の日（2026-11-04）から15日たって、目安の後の予約がない（14日以上の条件）', '2026-11-04')
export const lastVisitTrigger = trigger('since_last_visit', 'last_visit', '最後の受診（2026-11-03）から16日（14日以上の条件）', '2026-11-03')

/** 作業は 11/19（日本時間）に作った。最後の抽出は 11/27。 */
export function visitTask(over: Json = {}): Json {
  return {
    taskId: 't-1', version: 5, kind: VISIT, status: 'open', patient: p1, triggers: [guideTrigger],
    lastVisitDate: '2026-11-03', lastAppointment: null, assignee: null, contactCount: 1, lastContactResult: 'not_reached',
    matchState: 'matching', matchStateText: null, matchStateAsOf: '2026-11-27', visitConfirmable: true, createdAt: '2026-11-19T01:00:00Z',
    labReasonsResolved: null, uncoveredOrderCount: null, otherOpenTasks: [],
    phone: '000-0000-0001', serverToday: TODAY,
    appointments: [{ appointmentRef: 'ap-1', date: '2026-12-10', start: '2026-12-10T10:00:00+09:00', status: 'booked', cancelReason: null }],
    assignments: [],
    contacts: [{ attemptId: 'at-1', attemptedAt: '2026-11-20T05:05:00Z', method: 'phone', result: 'not_reached', note: '試験のメモ', recordedAt: '2026-11-20T05:06:00Z', recordedBy: staffA, retraction: null }],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staffA }, outcome: null, closedAt: null, closedBy: null, closeNote: null,
    labReadable: null, labUnreadableReason: null, labOrders: null, resultsWithoutOrderCount: null, nextVisitGuide: guide(), ...over,
  }
}
export const withGuide = (over: Json, task: Json = {}) => visitTask({ nextVisitGuide: guide(over), ...task })
export const labTask = (over: Json = {}): Json =>
  visitTask({
    taskId: 't-lab', kind: LAB, triggers: [trigger('lab_order_without_result', 'service_request', '検査の日（2026/11/03）から25日たって、結び付いた結果がない（14日以上の条件）', '2026-11-03')],
    visitConfirmable: false, labReasonsResolved: false, uncoveredOrderCount: 0, labReadable: true, resultsWithoutOrderCount: 0, nextVisitGuide: null,
    labOrders: [{ orderedOn: '2026-11-03', due: 'dated', basisDate: '2026-11-03', elapsedDays: 25, state: 'no_result', coverage: 'in_task', linkedCollectedOn: null }], ...over,
  })
export const closedTask = (over: Json = {}): Json =>
  visitTask({ status: 'done', outcome: 'other', closedAt: '2026-11-22T03:00:00Z', closedBy: staffA, closeNote: '試験の閉じたメモ', ...over })
export const ended = { enrollmentId: 'en-1', version: 8, status: 'ended', primaryStaff: staffA }

// ---- 抽出の条件 ----

const conditionTexts: Record<string, [string, string]> = {
  appointment_overdue: ['予定の超過', '最後の予定の日から14日以上たっても受診がなく、先の予定がない'],
  since_last_visit: ['最終受診からの期間', '最後の受診から14日以上たち、先の予定がない（400日以内に受診がなければすぐ拾う。今日来る患者は除く）'],
  lab_order_without_result: ['検査の結果なし', '検査の日から14日以上たっても、指示に結び付いた結果がない'],
  [C4]: ['次回の目安', '医師が記録した次回の目安の日から14日以上たっても、目安の後の予約がない'],
}
export type Use = 'overdue' | 'since' | 'lab' | 'guide'
const conditionKinds: Record<Use, string> = { overdue: 'appointment_overdue', since: 'since_last_visit', lab: 'lab_order_without_result', guide: C4 }
export const conditionsOf = (used: readonly Use[], source = 'stored'): Json[] =>
  (Object.keys(conditionKinds) as Use[]).map((u) => {
    const kind = conditionKinds[u]
    const inUse = used.includes(u)
    return { kind, name: conditionTexts[kind][0], text: inUse ? conditionTexts[kind][1] : '使っていない', inUse, source }
  })

// ---- 偽のサーバー ----

export type Call = { method: string; url: string; body: Json | null }
export type Reply = Response | Promise<Response> | undefined
export type Server = {
  tasks: Json[]
  repick?: number | null
  sourceKind?: string
  used?: readonly Use[]
  conditions?: Json[]
  still?: Json[]
  limitations?: string[]
  /** 詳細の読み。nth は、その作業の何回目の読みか（1から）。undefined なら tasks の値を返す。 */
  detail?: (id: string, nth: number) => Reply
  post?: (url: string, body: Json, nth: number) => Reply
}

export function serve(server: Server) {
  const calls: Call[] = []
  const reads = new Map<string, number>()
  let posts = 0
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-11-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/care/conditions')
      return json({
        sourceKind: server.sourceKind ?? 'zero', repickAfterCloseDays: server.repick ?? null, conditions: server.conditions ?? conditionsOf(server.used ?? ['guide']),
        limitations: server.limitations ?? ['架空の説明'], enrollmentsToCheckCount: 0,
      })
    if (url === '/api/care/extraction-runs' && method === 'POST') return json({ runId: 'r-1', outcome: 'completed' })
    if (url === '/api/care/staff-candidates') return json({ items: [] })
    if (method === 'POST' && url.startsWith('/api/care/tasks/')) return (await server.post?.(url, body ?? {}, ++posts)) ?? json({ taskId: 'x', version: 6 })
    if (url.startsWith('/api/care/tasks?')) {
      const closed = url.includes('state=closed')
      return json({
        items: server.tasks.filter((t) => (t.status !== 'open') === closed), stillMatchingAfterClose: server.still ?? [], enrollmentsToCheck: [],
        lastRun: { runAt: '2026-11-27T09:12:00+09:00' }, ranToday: false,
      })
    }
    const id = /^\/api\/care\/tasks\/([^/?]+)$/.exec(url)?.[1]
    if (id !== undefined) {
      const nth = (reads.get(id) ?? 0) + 1
      reads.set(id, nth)
      const task = server.tasks.find((t) => t.taskId === id)
      return (await server.detail?.(id, nth)) ?? (task ? json(task) : new Response('', { status: 404 }))
    }
    return new Response('', { status: 404 })
  }))
  return calls
}
export const readsOf = (calls: Call[], id: string) => calls.filter((c) => c.method === 'GET' && c.url === `/api/care/tasks/${id}`).length
export const closesOf = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url.endsWith('/close'))

// ---- 職種（権限の表 PermissionTable.cs の、画面が見る分） ----

const care = ['care.task.read', 'care.extraction.run', 'care.task.handle', 'patient.basic.read']
const clinic = ['appointment.manage', 'appointment.manage.view', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view']
export const nurse: Session = {
  userId: 'dev-nurse-02', displayName: '試験 看護師A', roles: ['nurse'], idleTimeoutSeconds: 600, environment: null, permissions: [...care, ...clinic, 'care.enrollment.manage', 'record.history.read.view'],
}
export const physician: Session = { ...nurse, userId: 'dev-physician', displayName: '試験 医師A', roles: ['physician'] }
export const clerk: Session = { ...nurse, userId: 'dev-clerk', displayName: '試験 医事A', roles: ['clerk'], permissions: [...care, ...clinic] }
export const dietitian: Session = {
  ...nurse, userId: 'dev-diet', displayName: '試験 管理栄養士A', roles: ['dietitian'], permissions: [...care, 'appointment.manage.nutrition', 'appointment.manage.nutrition.view', 'record.history.read.view'],
}

// ---- 使う人の操作 ----

/** 空白を除いた文字（P1）。 */
export const squeeze = (text: string | null | undefined) => (text ?? '').replace(/\s+/g, '')
export const screenText = () => squeeze(document.body.textContent)

export async function openList(server: Server, session: Session = nurse) {
  const calls = serve(server)
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('heading', { name: '台帳の要確認' })
  return calls
}
/** 一覧の行（患者ID）から作業を開く。閉じた作業は「閉じた作業」の絞り込みから。 */
export async function openRow(number: string) {
  const row = (await screen.findAllByRole('row')).find((r) => r.textContent?.includes(number))
  if (row === undefined) throw new Error(`一覧に ${number} の行がない`)
  fireEvent.click(row)
  fireEvent.keyDown(row, { key: 'Enter' })
}
export async function openDetail(server: Server, session: Session = nurse) {
  const calls = await openList(server, session)
  if (server.tasks[0].status !== 'open') {
    fireEvent.click(screen.getByRole('button', { name: '閉じた作業' }))
    await screen.findByRole('columnheader', { name: '閉じた内容' })
  }
  await openRow((server.tasks[0].patient as { patientKey: { value: string } }).patientKey.value)
  await screen.findByRole('region', { name: 'この作業の患者' })
  return calls
}
export async function backToList() {
  fireEvent.click(screen.getByRole('button', { name: '一覧に戻る' }))
  await screen.findByRole('heading', { name: '台帳の要確認' })
}

/** K2 の「次回の目安」の節（P2）。なければ null。 */
export const GUIDE_HEADING = '次回の目安（この画面を開いたときの内容）'
export function guideSection(): HTMLElement | null {
  const heading = screen.queryAllByRole('heading').find((h) => squeeze(h.textContent) === GUIDE_HEADING)
  return heading?.closest('section') ?? null
}
/** 節の文の全体（見出しと、共通の知らせの頭の「エラー」「注意」を除く。頭の後の「：」は、見た目の決まりの形（ZeroLook）では付かない）。 */
export const guideText = () => squeeze(guideSection()?.textContent).replace(GUIDE_HEADING, '').replace(/^(エラー|注意)：?/, '')
/** 節の中の、見出しと値の組（出た順）。 */
export const guideRows = (): [string, string][] => [...(guideSection()?.querySelectorAll('dt') ?? [])].map((dt) => [squeeze(dt.textContent), squeeze(dt.nextElementSibling?.textContent)])

export async function openClose(server: Server, session: Session = nurse) {
  const calls = await openDetail(server, session)
  return { calls, dialog: await openCloseDialog() }
}
export async function openCloseDialog() {
  fireEvent.click(screen.getByRole('button', { name: '作業を閉じる' }))
  return screen.findByRole('dialog', { name: '作業を閉じる（閉じた作業は開き直せません）' })
}
export const choose = (dialog: HTMLElement, name: RegExp | string) => fireEvent.click(within(dialog).getByRole('radio', { name }))
export const memoOf = (dialog: HTMLElement) => within(dialog).getByRole('textbox', { name: /^メモ/ }) as HTMLTextAreaElement
export const writeMemo = (dialog: HTMLElement, value: string) => fireEvent.change(memoOf(dialog), { target: { value } })
export const submitOf = (dialog: HTMLElement) => within(dialog).getByRole('button', { name: /^(作業を閉じる|送っています…)$/ }) as HTMLButtonElement
/** 窓の中の、文の全体（空白を除く）。 */
export const dialogText = (dialog: HTMLElement) => squeeze(dialog.textContent)

export function reset() {
  cleanup()
  vi.unstubAllGlobals()
}

// ---------- 部品自身の試験（このファイルを直接流すときだけ） ----------

if (expect.getState().testPath?.endsWith('nextVisitKit.test.tsx') === true)
  describe('試験の部品：偽のサーバーの応答で、今の画面の一覧・詳細・窓が開く', () => {
    it('開いている作業と閉じた作業を開け、閉じる窓から送った本文を拾える', async () => {
      const { calls, dialog } = await openClose({ tasks: [visitTask()] })
      choose(dialog, /その他/)
      writeMemo(dialog, '架空のメモ')
      fireEvent.click(submitOf(dialog))
      await waitFor(() => expect(closesOf(calls)).toHaveLength(1))
      expect(closesOf(calls)[0].body).toEqual({ patientKey: p1.patientKey, expectedVersion: 5, outcome: 'other', note: '架空のメモ' })
      reset()
      await openDetail({ tasks: [closedTask()] })
      expect(screenText()).toContain('閉じた理由')
      reset()
    })
  })
