// 検査漏れの作業の画面（#562 M5-08、リスクA。docs/specs/missed-lab-follow-up.md 12節）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 確かめるのは、設計メモ 12.11 の表のうち「画面の試験」で担当が qa の行だけ：連絡する前に確かめること、「結果を確かめた」を選べない理由、
// 「閉じた後」の文（HZ-231。K6・K7・K5・条件から外れた作業の知らせ・K2 の理由の外の指示）、どの作業か（HZ-230）、同じ読みの印、遅れて届いた応答、検査の名前が出ない。
// 通し試験（V-15〜V-17）はここでは確かめない。
// 偽の API で、Workspace を使う人の操作（行き先の列・表・ダイアログ）だけで確かめる。まだない部品は import しない。
// 設計メモが決めていなくて推測した点：
//  S1 API の項目名は設計メモ 7.2 のとおり（labOrders・labReadable・otherOpenTasks・matchState など）。matchState の値は 5.4 の文字列。
//  S2 画面の文は、要素の切れ目や空白によらず、窓・画面の文字を空白を除いてつないだもので照らす（文の途中の要素の分け方は決まっていないため）。
//  S3 「照合できなかった結果」の一覧の画面があるか（#713）で項目1の文が替わるので、12.4 の表の「画面がまだない間」の文でもよいことにする。
// 架空の患者だけを使う。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

type Json = Record<string, unknown>

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

const staffA = { staffId: 'st-a', displayName: '試験 看護師A' }
const staffB = { staffId: 'st-b', displayName: '試験 看護師B' }
const LAB = 'missed_lab_follow_up'
const VISIT = 'missed_visit_follow_up'

function patientView(number: string, name: string, kana: string, over: Json = {}): Json {
  return {
    patientKey: { system: 'https://example.invalid/sid', value: number }, readable: true, unreadableReason: null,
    name, kana, birthDate: '1975-06-15', gender: 'male', sourceState: 'readable', ...over,
  }
}
const p2 = patientView('P-0002', '架空　夏男', 'カクウ　ナツオ')
const p3 = patientView('P-0003', '架空　夏雄', 'カクウ　ナツオ') // P-0002 と同じ読み
const unreadablePatient: Json = { patientKey: { system: 'https://example.invalid/sid', value: 'P-0002' }, readable: false, unreadableReason: 'source-unavailable', name: null }

// ---- 指示（7.2 の labOrders[]） ----

const order = (over: Json = {}): Json => ({
  orderedOn: '2026-11-25', due: 'dated', basisDate: '2026-11-25', elapsedDays: 28, state: 'no_result', coverage: 'in_task', linkedCollectedOn: null, ...over,
})
const noResult = order()
const linked = order({ orderedOn: '2026-11-20', basisDate: '2026-11-20', elapsedDays: 33, state: 'result_linked', linkedCollectedOn: '2026-11-21' })
const unknownOrder = order({ orderedOn: null, due: null, basisDate: '2025-11-10', elapsedDays: null, state: 'unknown' })
const notYetVisited = order({ orderedOn: '2026-12-01', due: 'next_visit', basisDate: null, elapsedDays: null })
const uncovered = order({ orderedOn: '2026-12-02', basisDate: '2026-12-02', elapsedDays: 21, coverage: 'uncovered' })

// ---- 作業 ----

const labTrigger = { text: '検査の日（2026/11/25）から28日たって、結び付いた結果がない（14日以上の条件）' }

function labTask(over: Json = {}): Json {
  const orders = 'labOrders' in over ? (over.labOrders as Json[] | null) : [noResult]
  return {
    taskId: 't-lab', version: 5, kind: LAB, status: 'open', patient: p2, triggers: [labTrigger],
    lastVisitDate: '2026-11-25', lastAppointment: null, assignee: null, contactCount: 1, lastContactResult: 'not_reached',
    matchState: 'matching', matchStateText: null, matchStateAsOf: '2026-12-22', createdAt: '2026-12-10T00:00:00Z',
    labReasonsResolved: false, uncoveredOrderCount: (orders ?? []).filter((o) => o.coverage === 'uncovered').length, otherOpenTasks: [],
    phone: '000-0000-0002', serverToday: '2026-12-23',
    appointments: [{ appointmentRef: 'ap-1', date: '2026-12-28', start: '2026-12-28T10:00:00+09:00', status: 'booked', cancelReason: null }],
    assignments: [],
    contacts: [{ attemptId: 'at-1', attemptedAt: '2026-12-10T05:05:00Z', method: 'phone', result: 'not_reached', note: '試験のメモ', recordedAt: '2026-12-10T05:06:00Z', recordedBy: staffA, retraction: null }],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staffA }, outcome: null, closedAt: null, closedBy: null, closeNote: null,
    labReadable: true, labUnreadableReason: null, labOrders: orders, resultsWithoutOrderCount: 0, ...over,
  }
}
/** 検査を読めない・読まない応答（7.2）。理由の外の数は抽出の値だけが残る。 */
const notRead = (reason: string, over: Json = {}): Json => labTask({ labReadable: false, labUnreadableReason: reason, labOrders: null, resultsWithoutOrderCount: null, uncoveredOrderCount: 1, ...over })
const ended = { enrollmentId: 'en-1', version: 8, status: 'ended', primaryStaff: staffA }

function visitTask(over: Json = {}): Json {
  return {
    ...labTask(), taskId: 't-visit', kind: VISIT, triggers: [{ text: '最後の受診（2026/11/25）から28日（14日以上の条件）' }],
    labReadable: undefined, labUnreadableReason: undefined, labOrders: undefined, resultsWithoutOrderCount: undefined, labReasonsResolved: null, uncoveredOrderCount: null, ...over,
  }
}

const conditions = {
  sourceKind: 'fixture', repickAfterCloseDays: null,
  conditions: [
    { kind: 'since_last_visit', text: '最終受診からの期間：最後の受診から14日以上たち、先の予定がない（使っている）', inUse: true, source: 'stored' },
    { kind: 'appointment_overdue', text: '予定の超過：使っていない', inUse: false, source: 'stored' },
    { kind: 'lab_order_without_result', text: '検査の結果なし：検査の日から14日以上たって、結び付いた結果がない（使っている）', inUse: true, source: 'stored' },
  ],
  limitations: ['次の受診がまだない検査の指示は拾えません'],
  enrollmentsToCheckCount: 0,
}

type Call = { method: string; url: string; body: Json | null }
type Server = {
  tasks: Json[]
  repick?: number
  detail?: (id: string) => Response | Promise<Response>
  post?: (url: string) => Response | Promise<Response> | undefined
}

function fakeServer(server: Server) {
  const calls: Call[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/care/conditions') return json({ ...conditions, repickAfterCloseDays: server.repick ?? null })
    if (url === '/api/care/extraction-runs' && method === 'POST') return json({ runId: 'r-1', outcome: 'completed' })
    if (url === '/api/care/staff-candidates') return json({ items: [] })
    if (method === 'POST' && url.startsWith('/api/care/tasks/')) return (await server.post?.(url)) ?? json({ taskId: 'x', version: 6 })
    if (url.startsWith('/api/care/tasks?'))
      return json({ items: server.tasks, stillMatchingAfterClose: [], enrollmentsToCheck: [], lastRun: { runAt: '2026-12-22T09:12:00+09:00' }, ranToday: true })
    const id = /^\/api\/care\/tasks\/([^/?]+)$/.exec(url)?.[1]
    if (id !== undefined) {
      const task = server.tasks.find((t) => t.taskId === id)
      return server.detail?.(id) ?? (task ? json(task) : new Response('', { status: 404 }))
    }
    return new Response('', { status: 404 })
  }))
  return calls
}

const care = ['care.task.read', 'care.extraction.run', 'care.task.handle', 'patient.basic.read']
const nurse: Session = {
  userId: 'dev-nurse-02', displayName: '試験 看護師A', roles: ['nurse'], idleTimeoutSeconds: 600, environment: null,
  permissions: [...care, 'care.enrollment.manage', 'lab_result.import.view', 'record.history.read.view', 'specimen.collect.view'],
}
const clerk: Session = { ...nurse, userId: 'dev-clerk', roles: ['clerk'], permissions: [...care, 'lab_result.import.view'] }
const dietitian: Session = { ...nurse, userId: 'dev-diet', roles: ['dietitian'], permissions: [...care, 'record.history.read.view'] }

/** 空白を除いた文字（S2）。 */
const squeeze = (text: string | null) => (text ?? '').replace(/\s+/g, '')
const screenText = () => squeeze(document.body.textContent)

async function openTask(taskId: string, tasks: Json[]) {
  // 行は、患者の番号と種類の見出しで1つに決まるように並べる：順番で引く
  const index = tasks.findIndex((t) => t.taskId === taskId)
  const rows = within(screen.getByRole('table')).getAllByRole('row').filter((r) => /P-\d{4}/.test(r.textContent ?? ''))
  fireEvent.click(rows[index])
  fireEvent.keyDown(rows[index], { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
}

/** 一覧から作業を開く（最初の作業）。 */
async function openDetail(server: Partial<Server> & { tasks: Json[] }, session: Session = nurse) {
  const calls = fakeServer(server)
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('table')
  await openTask(server.tasks[0].taskId as string, server.tasks)
  return calls
}

async function openDialog(button: RegExp) {
  fireEvent.click(screen.getByRole('button', { name: button }))
  return screen.findByRole('dialog')
}
async function openClose(task: Json, session: Session = nurse, repick?: number) {
  const calls = await openDetail({ tasks: [task], repick }, session)
  return { calls, dialog: await openDialog(/^作業を閉じる/) }
}
const choose = (dialog: HTMLElement, name: RegExp | string) => fireEvent.click(within(dialog).getByRole('radio', { name }))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 「閉じた後」の文（12.6） ----

const SILENT = '結果のない指示が残っていても拾いません。「閉じた後も残っている患者」にも出ません。'
const NOT_PICKED: Record<string, string> = {
  登録なし: `台帳の登録を終えているので、${SILENT}`,
  条件なし: `「検査の結果なし」の条件をいまは使っていないので、${SILENT}`,
  設定が読めない: `「検査の結果なし」の条件の設定が読めないので、${SILENT}`,
  読めない: `この患者の検査をいまは読めないので、${SILENT}残りの指示は、本体で確かめてください。`,
}
const CANCEL_NOT_PICKED: Record<string, string> = {
  登録なし: 'ただし、台帳の登録を終えているので、新しい作業はできません。',
  条件なし: 'ただし、「検査の結果なし」の条件をいまは使っていないので、新しい作業はできません。',
  設定が読めない: 'ただし、「検査の結果なし」の条件の設定が読めないので、新しい作業はできません。',
  読めない: 'ただし、この患者の検査をいまは読めないので、新しい作業はできません。残りの指示は、本体で確かめてください。',
}
const END_NOW = `台帳の登録も終えるので、${SILENT}`
const END_UNDECIDED = '台帳の登録も終えると、結果のない指示が残っていても拾いません。'
const UNCOVERED_ONE = 'この作業の理由にない1件は、次の抽出でも条件に当たれば、新しい作業になります。'
const UNKNOWN_ONE = '確かめられない指示1件は、この後は拾いません。「閉じた後も残っている患者」にも出ません。結果を本体で確かめてください。'
const NOT_YET_ONE = 'まだ受診がない指示（次回の受診時）1件は、次の受診があるまで拾いません。'
const booked = (subject = 'この作業の指示は') => `${subject}、予約の日から設定の日数がたっても結果がなければ、もう一度拾います（400日を過ぎた指示は拾いません）。`
const settledAlone = (subject = 'この作業の指示は') => `${subject}、条件に当たっても、新しい作業になりません。当たっている間は「閉じた後も残っている患者」に出ます。`
const settledWithOthers = (subject = 'この作業の指示は') => `${subject}、条件に当たっても、新しい作業になりません。`
const OTHERS = 'この作業のほかの指示は'
/** 拾うと読める文（「拾う」のほかの場合には、どこにも出ない）。 */
const PICKS_UP = /新しい作業になります|もう一度拾います|拾い直します|新しい作業ができます/

/** 「閉じた後：」の行の全体。行がなければ null。文の後は、押せない理由かボタンの列なので、文の終わりは「次に拾う・拾わないの文が続かない」ことで見る。 */
function expectAfterClose(dialog: HTMLElement, expected: string | null, because = '') {
  const text = squeeze(dialog.textContent)
  if (expected === null) {
    expect(text, because).not.toContain('閉じた後：')
    return
  }
  expect(text, because).toContain(`閉じた後：${expected}`)
  const rest = text.slice(text.indexOf(`閉じた後：${expected}`) + `閉じた後：${expected}`.length)
  expect(rest, `${because}：決めた文の後に、別の拾う・拾わないの文が続いている`).not.toMatch(/拾い(ません|ます|直します)|新しい作業(になり|ができ|はでき)/)
}

/** 5つの場合のうち「拾う」のほか。理由の外の指示が1件ある。 */
const notPicked: [string, string, Json][] = [
  ['登録なし', '登録が終わっている', labTask({ labOrders: [noResult, uncovered], enrollment: ended })],
  ['登録なし', '知らない登録の状態', labTask({ labOrders: [noResult, uncovered], enrollment: { ...ended, status: 'suspended-x' } })],
  ['条件なし', '条件を使っていない', notRead('condition-not-in-use')],
  ['設定が読めない', '設定が読めない', notRead('setting-unreadable')],
  ['読めない', '死亡など（source-state）', notRead('source-state')],
  ['読めない', '連携元を読めない（source-unavailable）', notRead('source-unavailable')],
  ['読めない', '記録の形の崩れ（malformed）', notRead('malformed')],
  ['読めない', '患者も読めない', notRead('source-unavailable', { patient: unreadablePatient })],
]

describe('HZ-231：閉じる窓（K6）の「閉じた後」の文', () => {
  it.each(notPicked)('%s（%s）：どの閉じ方でも、拾わないと書き、拾うと読める文がどこにも出ない', async (scene, _label, task) => {
    const { dialog } = await openClose(task)
    expectAfterClose(dialog, NOT_PICKED[scene], 'まだ選んでいない')
    for (const outcome of [/予約あり/, /本人が受診を望まない/, /その他/]) {
      choose(dialog, outcome)
      expectAfterClose(dialog, NOT_PICKED[scene], String(outcome))
      expect(squeeze(dialog.textContent)).not.toMatch(PICKS_UP)
    }
  })

  it('登録が終わっているときは、K2 の「ほかの、結果のない指示」にも、新しい作業にならないと書く。登録中なら、なると書く', async () => {
    await openDetail({ tasks: [labTask({ labOrders: [noResult, uncovered], enrollment: ended })] })
    expect(screenText()).toContain('この作業の理由には入っていません。台帳の登録を終えているので、新しい作業になりません。')
    expect(screenText()).not.toMatch(PICKS_UP)
    cleanup()
    vi.unstubAllGlobals()
    await openDetail({ tasks: [labTask({ labOrders: [noResult, uncovered] })] })
    expect(screenText()).toContain('この作業の理由には入っていません。作業を閉じた後、次の抽出でも条件に当たれば、新しい作業になります。')
  })

  it('拾う：選び直すたびに文が替わる（予約あり → 他院へ移った → 終える → 終えない → その他）。理由の外の指示が1件', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [noResult, uncovered] }))
    expectAfterClose(dialog, UNCOVERED_ONE, 'まだ選んでいない')
    choose(dialog, /予約あり/)
    expectAfterClose(dialog, booked() + UNCOVERED_ONE, '予約あり')
    choose(dialog, /他院へ移った/)
    expectAfterClose(dialog, END_UNDECIDED, '他院へ移った（終えるかを選ぶ前）')
    choose(dialog, '終える')
    expectAfterClose(dialog, END_NOW, '終える')
    expect(squeeze(dialog.textContent)).not.toMatch(PICKS_UP)
    choose(dialog, '終えない')
    expectAfterClose(dialog, settledWithOthers() + UNCOVERED_ONE, '終えない')
    choose(dialog, /その他/)
    expectAfterClose(dialog, settledWithOthers() + UNCOVERED_ONE, 'その他')
    // 文は読み上げにも届く
    expect(within(dialog).getAllByRole('status').some((e) => squeeze(e.textContent).includes('新しい作業になりません'))).toBe(true)
  })

  it('拾う：医事職員には終える欄が出ないので、「他院へ移った」は「終えない」と同じ文', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [noResult, uncovered] }), clerk)
    choose(dialog, /他院へ移った/)
    expect(within(dialog).queryByRole('radio', { name: '終える' })).toBeNull()
    expectAfterClose(dialog, settledWithOthers() + UNCOVERED_ONE)
  })

  it('拾う：理由の外の指示がないときは、「閉じた後も」に出ると書く。まだ選んでいない間は行を出さない', async () => {
    const { dialog } = await openClose(labTask())
    expectAfterClose(dialog, null)
    choose(dialog, /その他/)
    expectAfterClose(dialog, settledAlone())
    choose(dialog, /予約あり/)
    expectAfterClose(dialog, booked())
  })

  it('拾う：拾い直しの日数を使っているときの「その他」は、「閉じてから設定の日数がたつまでは、」と、400日の限りを添える', async () => {
    const { dialog } = await openClose(labTask(), nurse, 30)
    choose(dialog, /その他/)
    const text = squeeze(dialog.textContent)
    expect(text).toContain('閉じた後：この作業の指示は、閉じてから設定の日数がたつまでは、条件に当たっても、新しい作業になりません。')
    expect(text).toContain('400日を過ぎた指示は、その後も拾いません。')
  })

  it('確かめられない指示だけ：この後は拾わないと先頭に出し、「もう一度拾います」はどこにも出ない', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [unknownOrder] }))
    expectAfterClose(dialog, UNKNOWN_ONE, 'まだ選んでいない')
    for (const outcome of [/予約あり/, /その他/]) {
      choose(dialog, outcome)
      expectAfterClose(dialog, UNKNOWN_ONE, String(outcome))
      expect(squeeze(dialog.textContent)).not.toMatch(PICKS_UP)
    }
    choose(dialog, /他院へ移った/)
    expectAfterClose(dialog, UNKNOWN_ONE + END_UNDECIDED, '終えるかを選ぶ前も先頭')
    choose(dialog, '終える')
    expectAfterClose(dialog, UNKNOWN_ONE + END_NOW, '終える')
  })

  it('確かめられない指示と、結果のない指示：先頭の文の後は「この作業のほかの指示は」になる', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [unknownOrder, noResult] }))
    expectAfterClose(dialog, UNKNOWN_ONE, 'まだ選んでいない')
    choose(dialog, /予約あり/)
    expectAfterClose(dialog, UNKNOWN_ONE + booked(OTHERS), '予約あり')
    choose(dialog, /その他/)
    expectAfterClose(dialog, UNKNOWN_ONE + settledAlone(OTHERS), 'その他')
  })

  it('まだ受診がない指示だけ：まだ選ばないとき・「予約あり」で「次の受診があるまで拾いません」。「もう一度拾います」はどこにも出ない。「その他」では、次の受診の文を出さない（臨床安全の R10）', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [notYetVisited] }))
    expectAfterClose(dialog, NOT_YET_ONE, 'まだ選んでいない')
    choose(dialog, /予約あり/)
    expectAfterClose(dialog, NOT_YET_ONE, '予約あり')
    expect(squeeze(dialog.textContent)).not.toMatch(PICKS_UP)
    for (const outcome of [/本人が受診を望まない/, /連絡がつかない/, /その他/]) {
      choose(dialog, outcome)
      expectAfterClose(dialog, settledAlone(), String(outcome))
      expect(squeeze(dialog.textContent)).not.toContain('次の受診があるまで')
    }
    choose(dialog, /他院へ移った/)
    choose(dialog, '終えない')
    expectAfterClose(dialog, settledAlone(), '他院へ移った・終えない')
  })

  it('まだ受診がない指示と、基準の日がある指示：「予約あり」は「この作業のほかの指示は」、「その他」は「この作業の指示は」', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [notYetVisited, noResult] }))
    choose(dialog, /予約あり/)
    expectAfterClose(dialog, NOT_YET_ONE + booked(OTHERS), '予約あり')
    choose(dialog, /その他/)
    expectAfterClose(dialog, settledAlone(), 'その他')
  })

  it('3つが混ざる：確かめられない → まだ受診がない → ほかの指示、の順に出す', async () => {
    const { dialog } = await openClose(labTask({ labOrders: [noResult, notYetVisited, unknownOrder] }))
    choose(dialog, /予約あり/)
    expectAfterClose(dialog, UNKNOWN_ONE + NOT_YET_ONE + booked(OTHERS), '予約あり')
    choose(dialog, /その他/)
    expectAfterClose(dialog, UNKNOWN_ONE + settledAlone(OTHERS), 'その他')
  })
})

describe('HZ-231：取り消す窓（K7）の続く文', () => {
  const lead = '取り消しは『この患者に対応が要らない』という意味ではありません。'
  const NEXT = '次の抽出で条件に当たれば、新しい作業ができます。'
  const quotes = (text: string) => text.replace(/[『「]/g, '「').replace(/[』」]/g, '」')

  async function cancelText(task: Json) {
    await openDetail({ tasks: [task] })
    return quotes(squeeze((await openDialog(/^作業を取り消す/)).textContent))
  }

  it.each(notPicked)('%s（%s）：新しい作業はできないと書く', async (scene, _label, task) => {
    const text = await cancelText(task)
    expect(text).toContain(quotes(lead + CANCEL_NOT_PICKED[scene]))
    expect(text).not.toMatch(PICKS_UP)
  })

  it.each([
    ['基準の日がある指示', [noResult], NEXT],
    ['理由の指示は結果あり、理由の外の指示が1件', [linked, uncovered], NEXT],
    ['確かめられない指示だけ', [unknownOrder], UNKNOWN_ONE],
    ['確かめられない指示と、基準の日がある指示', [unknownOrder, noResult], `${UNKNOWN_ONE}ほかの指示は、${NEXT}`],
    ['まだ受診がない指示だけ', [notYetVisited], NOT_YET_ONE],
    ['3つが混ざる', [noResult, notYetVisited, unknownOrder], `${UNKNOWN_ONE}${NOT_YET_ONE}ほかの指示は、${NEXT}`],
  ] as [string, Json[], string][])('拾う：%s', async (_label, labOrders, expected) => {
    const text = await cancelText(labTask({ labOrders }))
    expect(text).toContain(quotes(lead + expected))
    if (!expected.includes(NEXT)) expect(text).not.toMatch(PICKS_UP)
  })
})

describe('HZ-231：結果がないまま条件から外れた作業の知らせ（K6 の上）', () => {
  const NOTICE = 'この作業は、結果がないまま条件から外れました。片付けるときは、閉じずに［作業を取り消す］を使ってください。'
  const AGAIN = '取り消すと、また条件に当たったときに拾い直します。'
  const off = { matchState: 'no_longer_matching', labReasonsResolved: false }

  it.each([
    ['基準の日がある指示だけ', labTask({ ...off, labOrders: [noResult] }), true],
    ['確かめられない指示が混ざる', labTask({ ...off, labOrders: [noResult, unknownOrder] }), false],
    ['まだ受診がない指示だけ', labTask({ ...off, labOrders: [notYetVisited] }), false],
    ['登録が終わっている', labTask({ ...off, enrollment: ended }), false],
    ['条件を使っていない', notRead('condition-not-in-use', off), false],
  ] as [string, Json, boolean][])('%s：取消を案内し、「拾い直します」は拾うときだけ続ける', async (_label, task, again) => {
    const { dialog } = await openClose(task)
    const text = squeeze(dialog.textContent)
    expect(text).toContain(NOTICE)
    if (again) expect(text).toContain(NOTICE + AGAIN)
    else expect(text).not.toContain('拾い直します')
  })
})

describe('HZ-231：誤記の印の窓（K5）', () => {
  const PICK = 'この作業の結果のない指示は、次の抽出で条件に当たれば、拾い直します。'
  const PICK_OTHERS = 'この作業のほかの、結果のない指示は、次の抽出で条件に当たれば、拾い直します。'
  const closed = (task: Json, outcome = 'other'): Json => ({ ...task, status: 'done', outcome, closedAt: '2026-12-22T00:00:00Z', closedBy: staffA, closeNote: '試験' })

  async function retractText(task: Json) {
    await openDetail({ tasks: [task] })
    return squeeze((await openDialog(/誤記の印を付ける/)).textContent)
  }

  it.each([
    ['登録なし', closed(labTask({ enrollment: ended })), '印を付けても、拾い直しません（台帳の登録を終えているため）。'],
    ['条件なし', closed(notRead('condition-not-in-use')), '印を付けても、いまは拾い直しません（「検査の結果なし」の条件を使っていないため）。'],
    ['設定が読めない', closed(notRead('setting-unreadable')), '印を付けても、いまは拾い直しません（「検査の結果なし」の条件の設定が読めないため）。'],
    ['読めない', closed(notRead('source-state')), '印を付けても、いまは拾い直しません（この患者の検査を読めないため）。'],
  ] as [string, Json, string][])('「その他」で閉じた作業・%s：拾い直さないと書く（「いまは」は登録なしには付けない。臨床安全の R11）', async (scene, task, expected) => {
    const text = await retractText(task)
    expect(text).toContain(expected)
    expect(text).not.toContain('拾い直します')
    expect(text).not.toContain('拾い直すきっかけになります') // 今の文は、拾わない場面でも出てしまう
    if (scene === '登録なし') expect(text).not.toContain('いまは拾い直しません')
  })

  it.each([
    ['基準の日がある指示', [noResult], PICK],
    ['確かめられない指示と、基準の日がある指示', [unknownOrder, noResult], UNKNOWN_ONE + PICK_OTHERS],
    ['まだ受診がない指示だけ', [notYetVisited], NOT_YET_ONE],
  ] as [string, Json[], string][])('「その他」で閉じた作業・拾う：%s', async (_label, labOrders, expected) => {
    const text = await retractText(closed(labTask({ labOrders })))
    expect(text).toContain(expected)
    if (!expected.includes('拾い直します')) expect(text).not.toContain('拾い直します')
  })

  it.each([
    ['開いている作業', labTask()],
    ['取り消した作業', { ...closed(labTask()), status: 'cancelled', outcome: null }],
    ['「結果を確かめた」で閉じた作業', closed(labTask({ labOrders: [linked] }), 'lab_resolved')],
  ] as [string, Json][])('%s：拾い直しの文を出さない', async (_label, task) => {
    expect(await retractText(task)).not.toMatch(/拾い直/)
  })
})

describe('LM-9：「結果を確かめた」を選べない理由（12.6 の表。上から最初に当たるもの）', () => {
  const resolved = { matchState: 'no_longer_matching', labReasonsResolved: true }
  const memo = '結果を本体で確かめたなら、「その他」とメモで閉じてください。'
  const cases: [string, Json, string][] = [
    ['条件を使っていない', notRead('condition-not-in-use', resolved), '選べません：「検査の結果なし」の条件をいまは使っていない'],
    ['設定が読めない', notRead('setting-unreadable', resolved), '選べません：「検査の結果なし」の条件をいまは使っていない（設定を読めない）'],
    ['台帳の登録が終わっている（印は当たらなくなった）', labTask({ ...resolved, labOrders: [linked], enrollment: ended }), `選べません：台帳の登録を終えているため、抽出で確かめられません。${memo}`],
    ['印が unreadable', labTask({ matchState: 'unreadable' }), `選べません：最後の抽出で、この患者の指示を確かめられませんでした。${memo}`],
    ['印が out_of_scope', labTask({ matchState: 'out_of_scope' }), `選べません：最後の抽出で、この患者の指示を確かめられませんでした。${memo}`],
    ['結果がないまま条件から外れた', labTask({ matchState: 'no_longer_matching' }), '選べません：結果のないまま条件から外れた指示があります。'],
    ['いま検査を読めない（連携元）', notRead('source-unavailable', resolved), '選べません：いまの結果を読めません。［やめる］で窓を閉じ、「検査の指示」の［読み直す］を押してください。'],
    ['いま検査を読めない（読み直しても読めない）', notRead('malformed', resolved), `選べません：この患者の検査の記録を読めません。${memo}`],
    ['いま検査を読めない（知らない理由）', notRead('something-new', resolved), `選べません：この患者の検査の記録を読めません。${memo}`],
    ['確かめられない指示がある', labTask({ ...resolved, labOrders: [linked, unknownOrder] }), `選べません：確かめられない指示があります。${memo}`],
    ['抽出の後に結び付けが取り消された', labTask({ ...resolved, labOrders: [linked, noResult] }), '選べません：抽出の後に変わり、結び付いた結果のない指示があります。一覧の［抽出し直す］の後に確かめてください。'],
    ['まだ条件に当たっている', labTask(), '選べません：まだ結果のない指示があります。結果を結び付けた直後なら、一覧の［抽出し直す］の後に選べます。'],
    ['印がまだない', labTask({ matchState: null }), '選べません：まだ結果のない指示があります。'],
  ]
  it.each(cases)('%s', async (_label, task, reason) => {
    const { dialog } = await openClose(task)
    expect(within(dialog).getByRole('radio', { name: /結果を確かめた/ })).toHaveProperty('disabled', true)
    const text = squeeze(dialog.textContent)
    expect(text).toContain(squeeze(reason))
    expect(text.match(/選べません：/g)).toHaveLength(1) // 最初に当たる1つだけ
    expect(within(dialog).queryByRole('radio', { name: /受診を確かめた/ })).toBeNull() // この種類では使えない閉じ方
  })

  it('対照：理由の指示のすべてに結果があり、印も付いていれば選べる。既定では選ばれていない', async () => {
    const { calls, dialog } = await openClose(labTask({ ...resolved, labOrders: [linked] }))
    const radio = within(dialog).getByRole('radio', { name: /結果を確かめた/ })
    expect(radio).toHaveProperty('disabled', false)
    expect(radio).toHaveProperty('checked', false)
    fireEvent.click(radio)
    fireEvent.click(within(dialog).getByRole('button', { name: '作業を閉じる' }))
    await waitFor(() => expect(calls.filter((c) => c.url.endsWith('/close'))).toHaveLength(1))
    expect(calls.find((c) => c.url.endsWith('/close'))).toMatchObject({ url: '/api/care/tasks/t-lab/close', body: { outcome: 'lab_resolved', patientKey: { value: 'P-0002' }, expectedVersion: 5 } })
  })

  it('取り消す理由の文例：［文例を入れる］は「その他」を選び、書いたメモを消さずに末尾に足し、二度押しても二度足さない', async () => {
    await openDetail({ tasks: [labTask({ matchState: 'no_longer_matching' })] })
    const dialog = await openDialog(/^作業を取り消す/)
    const memoBox = within(dialog).getByRole('textbox')
    fireEvent.change(memoBox, { target: { value: '先に書いたメモ' } })
    fireEvent.click(within(dialog).getByRole('button', { name: /文例を入れる/ }))
    fireEvent.click(within(dialog).getByRole('button', { name: /文例を入れる/ }))
    const value = (within(dialog).getByRole('textbox') as HTMLTextAreaElement).value
    expect(value.startsWith('先に書いたメモ')).toBe(true)
    expect(value.split('結果がないまま、抽出の条件から外れたため')).toHaveLength(2)
    expect(within(dialog).getByRole('radio', { name: /その他/ })).toHaveProperty('checked', true)
  })
})

describe('HZ-223：患者に連絡する前に確かめること（12.4）', () => {
  const LEAD = '検査は済んでいて、結果がまだ届いていないか、指示に結び付いていないだけのことがあります。'
  const NO_SCREEN = '「照合できなかった結果」の一覧を開く画面が、まだありません。'
  const unmatched: Record<string, string> = {
    看護師: 'この患者の結果が「照合できなかった結果」の一覧に残っていないか、氏名・生年月日で探してください。',
    医事職員: 'この患者の結果が「照合できなかった結果」の一覧に残っていないか、氏名・生年月日で探してください。',
    管理栄養士: '「照合できなかった結果」の一覧に、この患者の結果が残っていないか、医師・看護師・医事職員に確かめてもらってください。',
  }
  const linkedOnly: Record<string, string> = {
    看護師: 'この患者に結び付いているが、指示に結び付いていない結果です。本体の［検査結果］で確かめてください。',
    医事職員: 'この患者に結び付いているが、指示に結び付いていない結果です。連絡の前に、医師か看護師に確かめてもらってください。',
    管理栄養士: 'この患者に結び付いているが、指示に結び付いていない結果です。本体の［検査結果］で確かめてください。',
  }
  const content: Record<string, string> = {
    看護師: '検査の名前と、この患者への指示で合っているかを、本体の［過去の記録］で確かめてください。',
    医事職員: '検査の名前はこの画面に出ません。連絡の前に、医師か看護師に指示の中身を確かめてもらってください。',
    管理栄養士: '検査の名前はこの画面に出ません。連絡の前に、医師か看護師に指示の中身を確かめてもらってください。',
  }
  const sessions: Record<string, Session> = { 看護師: nurse, 医事職員: clerk, 管理栄養士: dietitian }
  /** 連携元が本体でない構成では「本体」を「連携元の電子カルテ」と書く（12.4）。偽の API の連携元は架空（fixture）。 */
  const either = (text: string) => [text, text.replaceAll('本体', '連携元の電子カルテ')]
  const expectOneOf = (text: string, options: string[]) => expect(options.some((o) => text.includes(squeeze(o))), `どれも出ていない：${options.join(' ／ ')}`).toBe(true)

  it.each(['看護師', '医事職員', '管理栄養士'].flatMap((role) => ([1, 0, null] as const).map((count) => [role, count] as const)))('%s、指示を選ばずに結び付けた結果が %s：3項目が職種と件数のとおりに出る', async (role, count) => {
    await openDetail({ tasks: [labTask({ resultsWithoutOrderCount: count })] }, sessions[role])
    const text = screenText()
    expect(text).toContain(LEAD)
    expectOneOf(text, [unmatched[role], NO_SCREEN]) // 項目1は件数が0でも出る（S3）
    expectOneOf(text, either(content[role]))
    if (count === 1) {
      expect(text).toContain('1件あります')
      expectOneOf(text, either(linkedOnly[role]))
    } else {
      for (const line of either(linkedOnly[role])) expect(text).not.toContain(squeeze(line))
    }
    const zero = '0件です。まだ照合できていない結果は、この数に入りません。'
    if (count === 0) expect(text).toContain(zero)
    else expect(text).not.toContain(zero)
    if (count === null) expect(text).toContain('分かりません（検査の結果を読んでいません）') // 0件と書かない
  })

  it('対照：受診中断の作業には、この節を出さない', async () => {
    await openDetail({ tasks: [visitTask()] })
    expect(screenText()).not.toContain(LEAD)
  })
})

describe('HZ-230：どの作業か', () => {
  const other = (taskId: string, kind: string) => [{ taskId, kind, assignee: staffB }]
  const pair = () => [labTask({ otherOpenTasks: other('t-visit', VISIT) }), visitTask({ otherOpenTasks: other('t-lab', LAB) })]

  it('閉じる・取り消す窓に種類と、開いたままのもう一方の作業が出る', async () => {
    await openDetail({ tasks: pair() })
    for (const button of [/^作業を閉じる/, /^作業を取り消す/]) {
      const dialog = await openDialog(button)
      const text = squeeze(dialog.textContent)
      expect(text).toContain('検査の結果なし')
      expect(text).toContain(squeeze('「受診中断」の作業（担当：試験 看護師B）は、開いたままです。'))
      fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    }
  })

  it.each([
    [/^作業を閉じる/, '作業を閉じる', '/close'],
    [/^作業を取り消す/, '作業を取り消す', '/cancel'],
  ])('もう一方の作業へ替えた後の %s は、いま開いている作業の ID に、1回だけ送る', async (open, submit, suffix) => {
    const calls = await openDetail({ tasks: pair() })
    fireEvent.click(screen.getByRole('button', { name: '受診中断の作業を開く' }))
    await screen.findByRole('button', { name: '検査の結果なしの作業を開く' })
    const dialog = await openDialog(open)
    expect(squeeze(dialog.textContent)).toContain('「検査の結果なし」の作業')
    choose(dialog, /その他/)
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '試験のメモ' } })
    fireEvent.click(within(dialog).getByRole('button', { name: submit }))
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST' && c.url.endsWith(suffix))).toHaveLength(1))
    expect(calls.find((c) => c.method === 'POST' && c.url.endsWith(suffix))!.url).toBe(`/api/care/tasks/t-visit${suffix}`)
  })

  it('HZ-001・UI-3-10：同じ読みの患者の印は、種類で絞っても、もう一方の作業へ替えても消えない', async () => {
    const tasks = [...pair(), labTask({ taskId: 't-3', patient: p3 })]
    fakeServer({ tasks })
    render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
    await screen.findByRole('table')
    fireEvent.change(screen.getByRole('combobox', { name: /種類/ }), { target: { value: within(screen.getByRole('combobox', { name: /種類/ })).getByRole<HTMLOptionElement>('option', { name: '受診中断' }).value } })
    await waitFor(() => expect(screen.queryByRole('row', { name: /P-0003/ })).toBeNull()) // P-0003 は検査の結果なしだけ
    expect(within(screen.getByRole('row', { name: /P-0002/ })).getByText(/同じ読みの患者がいます/)).toBeTruthy()

    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    expect(within(await screen.findByRole('region', { name: 'この作業の患者' })).getByText(/同じ読みの患者がいます/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '検査の結果なしの作業を開く' }))
    await screen.findByRole('button', { name: '受診中断の作業を開く' })
    expect(within(screen.getByRole('region', { name: 'この作業の患者' })).getByText(/同じ読みの患者がいます/)).toBeTruthy()
    expect(screenText()).not.toContain('この開き方ではしていません')
  })

  it('読み：もう一方の作業へ替えた後に、前の作業の応答が遅れて届いても、前の作業の中身が出ない', async () => {
    const late = deferred<Response>()
    const tasks = pair()
    let labReads = 0
    await openDetail({
      tasks,
      detail: (id) => {
        if (id !== 't-lab') return json(tasks[1])
        labReads += 1
        return labReads === 1 ? json(tasks[0]) : late.promise
      },
    })
    // 受診中断 → 検査（応答を止める）→ 受診中断
    fireEvent.click(screen.getByRole('button', { name: '受診中断の作業を開く' }))
    fireEvent.click(await screen.findByRole('button', { name: '検査の結果なしの作業を開く' }))
    await waitFor(() => expect(labReads).toBe(2))
    // 応答を待つ間に一覧へ戻り、受診中断の作業を開く
    fireEvent.click(screen.getByRole('button', { name: /一覧に戻る/ }))
    await screen.findByRole('table')
    await openTask('t-visit', tasks)
    await screen.findByRole('button', { name: '検査の結果なしの作業を開く' })
    late.resolve(json(labTask({ triggers: [{ text: '遅れて届いた検査の作業の理由' }] })))
    await new Promise((r) => setTimeout(r, 0))
    await waitFor(() => expect(screen.getByRole('button', { name: '検査の結果なしの作業を開く' })).toBeTruthy())
    expect(screenText()).not.toContain('遅れて届いた検査の作業の理由')
    expect(screenText()).not.toContain('検査の結果がない指示の対応')
  })

  it('書き：閉じた後の読み直しの応答が遅れて届いても、その間に開いたもう一方の作業の中身を、前の作業で置き換えない', async () => {
    const late = deferred<Response>()
    const tasks = pair()
    let labReads = 0
    const calls = await openDetail({
      tasks,
      detail: (id) => {
        if (id !== 't-lab') return json(tasks[1])
        labReads += 1
        return labReads === 1 ? json(tasks[0]) : late.promise
      },
    })
    const dialog = await openDialog(/^作業を閉じる/)
    choose(dialog, /その他/)
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '試験のメモ' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '作業を閉じる' }))
    await waitFor(() => expect(calls.filter((c) => c.url === '/api/care/tasks/t-lab/close')).toHaveLength(1))
    await waitFor(() => expect(labReads).toBe(2)) // 閉じた後の読み直しを止めている
    fireEvent.click(screen.getByRole('button', { name: /一覧に戻る/ }))
    await screen.findByRole('table')
    await openTask('t-visit', tasks)
    expect(await screen.findByRole('button', { name: '検査の結果なしの作業を開く' })).toBeTruthy()
    late.resolve(json(labTask({ status: 'done', triggers: [{ text: '遅れて届いた検査の作業の理由' }] })))
    await new Promise((r) => setTimeout(r, 0))
    await waitFor(() => expect(screen.getByRole('button', { name: '検査の結果なしの作業を開く' })).toBeTruthy())
    expect(screenText()).not.toContain('遅れて届いた検査の作業の理由')
    expect(screen.getByRole('button', { name: /^作業を閉じる/ })).toBeTruthy() // 受診中断の作業は開いたまま
  })
})

describe('LM-4：検査の中身と、してはいけない言い方が画面に出ない', () => {
  it('応答に検査の名前・値の目印が紛れても、一覧・詳細・閉じる窓・取り消す窓のどこにも出ない。検査をしていない・受けてください・推奨と書かない', async () => {
    const marked = { ...noResult, testName: 'メジルシ検査名', value: '97.53', display: 'メジルシ表示' }
    const task = labTask({ labOrders: [marked, uncovered], labOrderNames: ['メジルシ検査名'] })
    fakeServer({ tasks: [task] })
    render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
    await screen.findByRole('table')
    const forbidden = /メジルシ|97\.53|検査をしていない|検査を受けてください|推奨/
    expect(screenText()).not.toMatch(forbidden)
    await openTask('t-lab', [task])
    expect(screenText()).toContain('検査の結果がない指示の対応') // 対照：検査漏れの詳細を開いている
    expect(screenText()).not.toMatch(forbidden)
    for (const button of [/^作業を閉じる/, /^作業を取り消す/]) {
      const dialog = await openDialog(button)
      expect(screenText()).not.toMatch(forbidden)
      fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    }
  })
})
