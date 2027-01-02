// 継続管理（K1 対応候補の一覧・K2 作業の詳細）を器に載せ替えるとき（#825、リスクA）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 決まりの元は #825 の【画面の設計】コメント（以下「設計」）の2〜5節と7節。画面を使う人の操作（ボタン・表・窓・欄の名前）だけで確かめ、内部の名前は見ない。
// ここで確かめるのは、載せ替えで変わる約束だけ：
//  - 絞り込みと閉じた日で、選んだものと違う一覧を出さない（抽出の間に押した・遅れて届いた）
//  - 作業の患者（K2）への操作の置き場：出してよいときだけ出し、操作の後のフォーカスを body に落とさない
//  - 失敗したとき：入力を残す・捨てる、結果が分からない、応答が返らない、二度押し
// 今ある試験で足りるもの（作業の患者の照合、patient-mismatch、版の比べ先、遅れた作業の応答など）は care.test.tsx・care.k2-entry.test.tsx・missedLab.acceptance.test.tsx。
// 見える位置（帯が動かない、ボタンが隠れない）は、配置を計算しない jsdom では確かめられないので web/e2e/care-frame.e2e.ts。
// 架空の患者だけを使う。
import type { ComponentProps } from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

type Json = Record<string, unknown>
type Call = { method: string; url: string; body: Json | null }
type Answer = Response | Promise<Response>

const SYSTEM = 'https://example.invalid/sid'
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: '試験の拒み', status }, status)
const lost = () => Promise.reject(new TypeError('network'))
function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

const me = { staffId: 'st-a', displayName: '試験 看護師A' }
const other = { staffId: 'st-b', displayName: '試験 看護師B' }

const patientView = (number: string, name: string, kana: string): Json => ({
  patientKey: { system: SYSTEM, value: number }, readable: true, unreadableReason: null, name, kana, birthDate: '1975-06-15', age: 51, gender: 'male', sourceState: 'readable',
})
const p2 = patientView('P-0002', '架空　夏男', 'カクウ　ナツオ')
const p3 = patientView('P-0003', '架空　秋子', 'カクウ　アキコ')
const p4 = patientView('P-0004', '架空　冬美', 'カクウ　フユミ')

const row = (id: string, patient: Json, over: Json = {}): Json => ({
  taskId: id, version: 3, kind: 'missed_visit_follow_up', status: 'open', patient, triggers: [{ text: '最後の受診（2026/10/29）から42日（42日以上の条件）' }],
  lastVisitDate: '2026-10-29', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null, matchState: null, matchStateText: null, createdAt: '2026-12-10T00:00:00Z', ...over,
})
const closedRow = (id: string, patient: Json) => row(id, patient, { status: 'done', outcome: 'other', closedAt: '2026-12-11T00:00:00Z', closedBy: me, closeNote: '試験' })
const detail = (id: string, patient: Json, over: Json = {}): Json => ({
  ...row(id, patient), version: 5, phone: '000-0000-0002', appointments: [], assignments: [], contacts: [],
  enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: me }, outcome: null, closedAt: null, closedBy: null, closeNote: null, ...over,
})
const attempt = (over: Json = {}): Json => ({
  attemptId: 'at-1', attemptedAt: '2026-12-10T05:05:00Z', method: 'phone', result: 'reached', note: '1行目の試験のメモ\n2行目の試験のメモ', recordedAt: '2026-12-10T05:06:00Z', recordedBy: me, retraction: null, ...over,
})
const toCheck = (n: string): Json => ({
  enrollmentId: `en-${n}`, version: 2, patientKey: { system: SYSTEM, value: `P-00${n}` }, state: 'deceased', stateText: '連携元で死亡', sinceDate: '2026-12-09', startedAt: '2026-06-01T01:20:00Z', primaryStaff: me, openTasks: [],
})

/** 一覧の応答。絞り込みごとに別の患者を返す（すべて：夏男、自分の作業：秋子、閉じた作業：冬美）。どの一覧が出ているかを、出ている患者で見分ける。 */
function listFor(url: string): Json[] {
  if (url.includes('state=closed')) return [closedRow('t-4', p4)]
  return url.includes('assignee=me') ? [row('t-3', p3, { assignee: { ...me, valid: true, isCurrentUser: true } })] : [row('t-2', p2)]
}
const listBody = (items: Json[], check: Json[] = []): Json => ({
  items, counts: { all: 2, unassigned: 1, mine: 1 }, stillMatchingAfterClose: [], enrollmentsToCheck: check, lastRun: { runAt: '2026-12-10T09:12:00+09:00' }, ranToday: true,
})

/** 本体の患者（基本情報の札の試験で開いている）。別の職員・自分の訂正で書き換わる。 */
const newMain = () => ({ name: '架空　夏子', nameKana: 'カクウ　ナツコ', birthDate: '1980-01-01', version: 1 })
type Main = ReturnType<typeof newMain>
function mainDetail(m: Main): Json {
  const version = { versionId: `v-${m.version}`, version: m.version, changeKind: m.version === 1 ? 'registration' : 'identity_correction', recordedAt: '2026-12-01T00:00:00Z', recordedBy: other }
  const values = { name: m.name, nameKana: m.nameKana, birthDate: m.birthDate, sex: 'female' }
  return {
    patientId: 'p-1', patientNumber: '12340', ...values, age: 46, hasSameKana: false, hasActiveIdentityLink: false, demographicsVersion: version, postalCode: null, address: null, phone: null,
    registeredAt: '2026-12-01T00:00:00Z', registeredBy: other, identityLinks: [], pendingCorrectionReview: false, identityLinkHistory: [],
    versions: [{ ...version, ...values, postalCode: null, address: null, phone: null, changedFields: [], reason: null, duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } }],
  }
}
const lookupBody = (m: Main, n: number): Json => ({
  lookupId: `lk-${n}`, patientKey: { system: SYSTEM, value: '12340' }, state: 'readable', stateText: null, exactlyOne: true, active: true, deceased: false, alreadyEnrolled: false,
  patient: { name: m.name, kana: m.nameKana, birthDate: m.birthDate, age: 46, gender: 'female', patientNumber: '12340' },
  similar: { sameKana: 0, sameBirthDate: 0, sameKanaAndBirthDate: 0 }, lookupExpiresAt: '2099-01-01T00:00:00Z',
})
const enrollment = (over: Json = {}): Json => ({
  enrollmentId: 'en-1', version: 3, program: 'diabetes', status: 'active', primaryStaffId: null, primaryStaff: { ...me, roles: ['nurse'], valid: true }, startedAt: '2026-06-01T01:20:00Z', startedBy: me,
  endedAt: null, endedBy: null, endReason: null, endNote: null, endNoteWithheld: false, openTasks: [], primaryStaffChanges: [],
  currentSourceState: 'readable', currentSourceStateText: null, lastSourceState: 'readable', lastSourceStateText: null, sourceStateSince: '2026-12-22', ...over,
})

type Server = {
  sourceKind?: 'fixture' | 'zero'
  /** n は、その種類の要求の何回目か（1から）。 */
  extraction?: (n: number) => Answer
  list?: (url: string, n: number) => Answer
  detail?: (id: string, n: number) => Answer
  candidates?: (n: number) => Answer
  /** 継続管理への書き込み（抽出を除く）。undefined なら成功を返す。 */
  post?: (url: string, body: Json | null) => Answer | undefined
  lookup?: (n: number) => Answer
  ledger?: () => Json[]
  main?: Main
}

function fakeServer(server: Server = {}): Call[] {
  const calls: Call[] = []
  const counts = new Map<string, number>()
  const nth = (key: string) => {
    counts.set(key, (counts.get(key) ?? 0) + 1)
    return counts.get(key) as number
  }
  const main = server.main ?? newMain()
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/patients/search') return json({ results: [], truncated: false })
    if (url === '/api/patients/p-1/demographics-versions' && method === 'POST') {
      Object.assign(main, { name: body?.name, nameKana: body?.nameKana, birthDate: body?.birthDate, version: main.version + 1 })
      return json({ patientId: 'p-1', demographicsVersion: { versionId: `v-${main.version}`, version: main.version }, sameKanaAndBirthDatePatientCount: null }, 201)
    }
    if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(mainDetail(main))
    if (url === '/api/care/conditions')
      return json({
        sourceConfigured: true, sourceKind: server.sourceKind ?? 'fixture', patientIdentifierSystem: SYSTEM, repickAfterCloseDays: null, limitations: [], enrollmentsToCheckCount: 0,
        conditions: [{ kind: 'since_last_visit', name: '最終受診からの期間', text: '最後の受診から42日以上たち、先の予定がない', inUse: true, days: 42, source: 'stored' }],
      })
    if (url === '/api/care/extraction-runs') return server.extraction?.(nth('extraction')) ?? json({ runId: 'r-1', outcome: 'completed' })
    if (url === '/api/care/staff-candidates')
      return server.candidates?.(nth('candidates')) ?? json({ items: [{ ...me, roles: ['nurse'], isCurrentUser: true }, { ...other, roles: ['nurse'], isCurrentUser: false }] })
    if (url === '/api/care/source-patients/lookup') {
      const n = nth('lookup')
      return server.lookup?.(n) ?? json(lookupBody(main, n))
    }
    if (url === '/api/care/enrollments/search') return json({ items: server.ledger?.() ?? [] })
    if (method === 'POST' && url.startsWith('/api/care/')) return server.post?.(url, body) ?? json({}, 200)
    if (url.startsWith('/api/care/tasks?')) return server.list?.(url, nth('list')) ?? json(listBody(listFor(url)))
    const id = /^\/api\/care\/tasks\/([^/?]+)$/.exec(url)?.[1]
    if (id !== undefined) return server.detail?.(id, nth('detail')) ?? json(detail(id, id === 't-3' ? p3 : id === 't-4' ? p4 : p2))
    return new Response('', { status: 404 })
  }))
  return calls
}

const nurse: Session = {
  userId: 'dev-nurse-02',
  displayName: '試験 看護師A',
  roles: ['nurse'],
  permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'patient.basic.read', 'patient.register'],
  idleTimeoutSeconds: 600, environment: null,
}
const without = (...names: string[]): Session => ({ ...nurse, permissions: nurse.permissions.filter((p) => !names.includes(p)) })

function renderWorkspace(session: Session = nurse, openPatientId: string | null = null) {
  const patient = openPatientId ? ({ patientId: openPatientId, accessReason: null } as unknown as ComponentProps<typeof Workspace>['patient']) : null
  const onForbidden = vi.fn()
  render(<Workspace session={session} patient={patient} onUnauthorized={() => undefined} onForbidden={onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
  return { onForbidden }
}

const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
/** 使う人の押し方：押したボタンにフォーカスがある。 */
const press = (name: string | RegExp, scope?: HTMLElement) => {
  const b = button(name, scope)
  b.focus()
  fireEvent.click(b)
}
const enter = () => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
const openList = async () => {
  enter()
  await screen.findByRole('table')
}
const pressRow = (name: RegExp) => {
  fireEvent.click(screen.getByRole('row', { name }))
  fireEvent.keyDown(screen.getByRole('row', { name }), { key: 'Enter' })
}
const openTask = async (name: RegExp) => {
  pressRow(name)
  await screen.findByRole('region', { name: 'この作業の患者' })
}
const filterButton = (name: string) => button(name, screen.getByRole('group', { name: '絞り込み' }))
const lists = (calls: Call[]) => calls.filter((c) => c.url.startsWith('/api/care/tasks?')).map((c) => c.url)
const extractions = (calls: Call[]) => calls.filter((c) => c.url === '/api/care/extraction-runs')
const posts = (calls: Call[], suffix: string) => calls.filter((c) => c.method === 'POST' && c.url.endsWith(suffix))
const squeeze = (text: string | null) => (text ?? '').replace(/\s+/g, '')
const screenText = () => squeeze(document.body.textContent)
const settled = () => act(async () => {
  await new Promise((r) => setTimeout(r, 30))
})
const closedDate = () => screen.getByLabelText<HTMLInputElement>(/閉じた日/)

/** フォーカスが、その文の知らせに置かれていること（画面の全体や、見出し・ボタンを含む大きな区画では足りない）。 */
async function expectFocusOnNotice(text: RegExp) {
  await screen.findByText(text)
  await waitFor(() => {
    const active = document.activeElement
    expect(active === null || active === document.body, 'フォーカスが body に落ちている').toBe(false)
    expect(squeeze(active?.textContent ?? ''), 'フォーカスの置き場').toMatch(text)
    expect(active?.querySelector('h1, h2, table') ?? null, '知らせより大きい区画に置いている').toBeNull()
  })
}

// 「閉じた日」の初期値は今日（日本時間）の30日前。試験が入れる日（12/01・12/05）が既定の日と重ならないように、今日を固定する（#1504）。
beforeEach(() => {
  vi.setSystemTime(new Date('2026-12-28T10:00:00+09:00'))
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

// ================================================================================================================
describe('K1：抽出の間に押した絞り込みと、後に出る一覧が合う（設計 5節・UI-6-12。取り違えた一覧から別の作業を開かない）', () => {
  const choices = {
    '閉じた作業': { shown: /P-0004/, query: 'state=closed' },
    '自分の作業': { shown: /P-0003/, query: 'assignee=me' },
    'すべて': { shown: /P-0002/, query: 'state=open' },
  } as const
  type Choice = keyof typeof choices

  /** 最初の抽出か［抽出し直す］の応答を止めた場面まで進める。before は、止める前までの一覧の読みの数。 */
  async function holdExtraction(when: '最初の抽出' | '［抽出し直す］', over: Server = {}) {
    const held = deferred<Response>()
    const at = when === '最初の抽出' ? 1 : 2
    const calls = fakeServer({ ...over, extraction: (n) => (n === at ? held.promise : json({ runId: 'r-1', outcome: 'completed' })) })
    renderWorkspace()
    if (at === 1) enter()
    else {
      await openList()
      press('抽出し直す')
    }
    await waitFor(() => expect(extractions(calls)).toHaveLength(at))
    return { calls, held, before: lists(calls).length }
  }
  const choose = (name: Choice) => fireEvent.click(filterButton(name))

  /** 抽出を待つ間：選んだ形だけが変わり、一覧は読まず、出さず、「ありません」とも書かない。 */
  async function expectWaiting(calls: Call[], before: number, chosen: Choice) {
    await settled()
    expect(filterButton(chosen).getAttribute('aria-pressed')).toBe('true')
    expect(screen.getByText(/抽出しています/)).toBeTruthy()
    expect(screen.queryByText(/作業はありません/)).toBeNull()
    expect(screen.queryAllByRole('row', { name: /P-000/ })).toHaveLength(0)
    expect(lists(calls), '抽出の間は一覧を読まない').toHaveLength(before)
  }
  /** 抽出の後：一覧は1回だけ、いまの選び方で読み、その一覧だけを出し続ける。 */
  async function expectOnly(calls: Call[], before: number, chosen: Choice) {
    await screen.findByRole('row', { name: choices[chosen].shown })
    await settled()
    expect(screen.getAllByRole('row', { name: /P-000/ })).toHaveLength(1)
    expect(screen.getByRole('row', { name: choices[chosen].shown })).toBeTruthy()
    expect(filterButton(chosen).getAttribute('aria-pressed')).toBe('true')
    expect(screen.queryByText(/作業はありません/)).toBeNull()
    expect(lists(calls).slice(before), '抽出の後に1回だけ読む').toEqual([expect.stringContaining(choices[chosen].query)])
  }

  it.each(
    (['最初の抽出', '［抽出し直す］'] as const).flatMap((when) =>
      ([['閉じた作業'], ['自分の作業'], ['閉じた作業', '自分の作業'], ['自分の作業', '閉じた作業', 'すべて']] as Choice[][]).map((pressed) => [when, pressed.join(' → '), pressed] as const),
    ),
  )('%s の応答を待つ間に %s を押すと、抽出の後に、最後に押した絞り込みの一覧だけが出る', async (when, _label, pressed) => {
    const { calls, held, before } = await holdExtraction(when)
    for (const name of pressed) choose(name)
    const last = pressed.at(-1) as Choice
    await expectWaiting(calls, before, last)
    await act(async () => held.resolve(json({ runId: 'r-1', outcome: 'completed' })))
    await expectOnly(calls, before, last)
  })

  it.each([
    ['503 care-source-unavailable', () => problem(503, 'care-source-unavailable'), /連携元を読めなかったため、今回は抽出していません/],
    ['409 extraction-in-progress', () => problem(409, 'extraction-in-progress'), /ほかの職員の抽出が動いています/],
  ])('抽出が失敗（%s）しても、待つ間に押した絞り込みの一覧だけが出て、失敗の知らせも残る', async (_, answer, text) => {
    const { calls, held, before } = await holdExtraction('［抽出し直す］')
    choose('自分の作業')
    await act(async () => held.resolve(answer()))
    await expectOnly(calls, before, '自分の作業')
    expect(screen.getByText(text)).toBeTruthy()
  })

  it('待つ間に押した絞り込みは、作業を開いて［一覧に戻る］の後も保たれ、違う一覧を出さない', async () => {
    const { calls, held, before } = await holdExtraction('最初の抽出')
    choose('自分の作業')
    await act(async () => held.resolve(json({ runId: 'r-1', outcome: 'completed' })))
    await expectOnly(calls, before, '自分の作業')
    await openTask(/P-0003/)
    press('一覧に戻る')
    await screen.findByRole('row', { name: /P-0003/ })
    await settled()
    expect(filterButton('自分の作業').getAttribute('aria-pressed')).toBe('true')
    expect(screen.queryByRole('row', { name: /P-0002/ })).toBeNull()
    expect(lists(calls).at(-1)).toContain('assignee=me')
  })

  it('抽出の間に［閉じた作業］を選んで閉じた日も変えると、抽出の後に1回だけ、変えた日で読む', async () => {
    const { calls, held, before } = await holdExtraction('最初の抽出')
    choose('閉じた作業')
    fireEvent.change(closedDate(), { target: { value: '2026/12/01' } })
    fireEvent.blur(closedDate())
    await expectWaiting(calls, before, '閉じた作業')
    await act(async () => held.resolve(json({ runId: 'r-1', outcome: 'completed' })))
    await expectOnly(calls, before, '閉じた作業')
    expect(lists(calls).at(-1)).toContain('from=2026-12-01')
  })

  it.each([
    ['成功', () => json(listBody([closedRow('t-2', p2)]))],
    ['失敗', () => problem(500, 'x')],
  ])('閉じた日を変えた後に、前の日の一覧の応答（%s）が遅れて届いても、いまの日の一覧のまま', async (_, late) => {
    const held = deferred<Response>()
    const calls = fakeServer({ list: (url) => (url.includes('state=closed') && !url.includes('from=2026-12-01') ? held.promise : json(listBody(listFor(url)))) })
    renderWorkspace()
    await openList()
    choose('閉じた作業')
    fireEvent.change(closedDate(), { target: { value: '2026/12/01' } })
    fireEvent.blur(closedDate())
    await screen.findByRole('row', { name: /P-0004/ })
    expect(lists(calls).at(-1)).toContain('from=2026-12-01')
    await act(async () => held.resolve(late()))
    await settled()
    expect(screen.getByRole('row', { name: /P-0004/ })).toBeTruthy()
    expect(screen.queryByRole('row', { name: /P-0002/ })).toBeNull()
    expect(screen.queryByText(/一覧を読み込めませんでした/)).toBeNull()
  })

  it('絞り込みを替えた後に、前の絞り込みの読みの失敗が遅れて届いても、いまの一覧を消さない', async () => {
    const held = deferred<Response>()
    fakeServer({ list: (url) => (url.includes('state=closed') ? held.promise : json(listBody(listFor(url)))) })
    renderWorkspace()
    await openList()
    choose('閉じた作業')
    choose('自分の作業')
    await screen.findByRole('row', { name: /P-0003/ })
    await act(async () => held.resolve(problem(500, 'x')))
    await settled()
    expect(screen.getByRole('row', { name: /P-0003/ })).toBeTruthy()
    expect(screen.queryByText(/一覧を読み込めませんでした/)).toBeNull()
  })
})

// ================================================================================================================
describe('K1：閉じた日の欄（設計 2節。VD-5-9）', () => {
  async function openClosed() {
    const calls = fakeServer()
    renderWorkspace()
    await openList()
    fireEvent.click(filterButton('閉じた作業'))
    await screen.findByRole('row', { name: /P-0004/ })
    return { calls, before: lists(calls).length }
  }

  it('最初の値は YYYY/MM/DD で、その日で読んでいる', async () => {
    const { calls } = await openClosed()
    expect(closedDate().value).toMatch(/^\d{4}\/\d{2}\/\d{2}$/)
    expect(lists(calls).at(-1)).toContain(`from=${closedDate().value.replaceAll('/', '-')}`)
  })

  it.each([
    ['2026/12/01', 'blur'],
    ['2026-12-01', 'blur'],
    ['20261201', 'Enter'],
  ] as const)('「%s」は、打っている間は読み直さず、%s で 2026-12-01 から読み直す', async (value, how) => {
    const { calls, before } = await openClosed()
    fireEvent.change(closedDate(), { target: { value } })
    await settled()
    expect(lists(calls)).toHaveLength(before)
    if (how === 'blur') fireEvent.blur(closedDate())
    else fireEvent.keyDown(closedDate(), { key: 'Enter' })
    await waitFor(() => expect(lists(calls).length).toBeGreaterThan(before))
    expect(lists(calls).at(-1)).toContain('from=2026-12-01')
  })

  it.each(['2026/13/40', '2026/02/30', '12月1日', ''])('誤り「%s」では読み直さず、形を欄に書き、前の一覧を残す', async (value) => {
    const { calls, before } = await openClosed()
    const used = closedDate().value
    fireEvent.change(closedDate(), { target: { value } })
    fireEvent.keyDown(closedDate(), { key: 'Enter' })
    fireEvent.blur(closedDate())
    await settled()
    expect(lists(calls)).toHaveLength(before)
    expect(screenText()).toMatch(/閉じた日は\d{4}\/\d{2}\/\d{2}の形で入れてください。/)
    expect(screenText(), 'いまの一覧がどの日からか').toContain(`一覧に使う日は${used}のままです。`)
    expect(screen.getByRole('row', { name: /P-0004/ })).toBeTruthy()
    expect(screen.queryByText(/作業はありません/)).toBeNull()
  })
})

// ================================================================================================================
describe('K1：閉じた日が誤ったまま、ほかの操作をしたとき（#825 の画面の設計の答えの2節。UI-6-10・UI-6-11。一覧は、いつも最後に正しく入った日で読む）', () => {
  /** 閉じた日ごとに別の患者を返す（12/01 から：冬美、12/05 から：初夫、既定の日から：夏男）。どの日の一覧が出ているかを、出ている患者で見分ける。 */
  const p5 = patientView('P-0005', '架空　初夫', 'カクウ　ハツオ')
  const byDay = (url: string): Json[] => {
    if (!url.includes('state=closed')) return listFor(url)
    return [url.includes('from=2026-12-01') ? closedRow('t-4', p4) : url.includes('from=2026-12-05') ? closedRow('t-5', p5) : closedRow('t-2', p2)]
  }
  const typeDay = (value: string) => {
    closedDate().focus()
    fireEvent.change(closedDate(), { target: { value } })
  }
  const enterDay = (value: string) => {
    typeDay(value)
    fireEvent.keyDown(closedDate(), { key: 'Enter' })
    closedDate().blur()
  }
  const wrongText = /閉じた日は\d{4}\/\d{2}\/\d{2}の形で入れてください。一覧に使う日は2026\/12\/01のままです。/
  const expectNoError = () => expect(screenText()).not.toMatch(/閉じた日は\d{4}|一覧に使う日は/)
  const expectWrongKept = (value: string) => {
    expect(closedDate().value, '欄の誤った文字').toBe(value)
    expect(screenText()).toMatch(wrongText)
    expect(screen.queryByText(/作業はありません/)).toBeNull()
  }
  /** 出ている一覧が、その患者の1行だけであること。 */
  const expectOnlyRow = (name: RegExp) => {
    expect(screen.getAllByRole('row', { name: /P-000/ })).toHaveLength(1)
    expect(screen.getByRole('row', { name })).toBeTruthy()
  }
  const from1201 = expect.stringMatching(/state=closed.*from=2026-12-01/)

  /** ［閉じた作業］で、正しい日（2026/12/01。既定の日ではない）を入れて読んだところ。 */
  async function openFrom1201(over: Server = {}) {
    const calls = fakeServer({ list: (url) => json(listBody(byDay(url), [toCheck('09')])), ...over })
    renderWorkspace()
    await openList()
    fireEvent.click(filterButton('閉じた作業'))
    await screen.findByRole('row', { name: /P-0002/ })
    enterDay('2026/12/01')
    await screen.findByRole('row', { name: /P-0004/ })
    await settled()
    return calls
  }
  /** その後に誤った日を入れたところ。 */
  async function openWrong(value: string, over: Server = {}) {
    const calls = await openFrom1201(over)
    const before = lists(calls).length
    enterDay(value)
    await settled()
    expectWrongKept(value)
    expectOnlyRow(/P-0004/)
    expect(lists(calls), '誤った日では読み直さない').toHaveLength(before)
    return { calls, before }
  }
  const wrongDays = ['12月1日', ''] as const

  it.each(wrongDays)('誤り「%s」のまま［抽出し直す］を押すと、抽出し、最後に正しく入った日で1回だけ読む。欄の文字と誤りの文は、抽出の間も後も残る', async (value) => {
    const held = deferred<Response>()
    const { calls, before } = await openWrong(value, { extraction: (n) => (n === 2 ? held.promise : json({ runId: 'r-1', outcome: 'completed' })) })
    press('抽出し直す')
    await waitFor(() => expect(extractions(calls)).toHaveLength(2))
    await settled()
    expectWrongKept(value)
    expect(lists(calls)).toHaveLength(before)
    await act(async () => held.resolve(json({ runId: 'r-1', outcome: 'completed' })))
    await screen.findByRole('row', { name: /P-0004/ })
    await settled()
    expectWrongKept(value)
    expectOnlyRow(/P-0004/)
    expect(extractions(calls)).toHaveLength(2)
    expect(lists(calls).slice(before)).toEqual([from1201])
  })

  it.each(wrongDays)('抽出の応答を待つ間に誤り「%s」を入れても、抽出の後に、最後に正しく入った日で1回だけ読む', async (value) => {
    const held = deferred<Response>()
    const calls = await openFrom1201({ extraction: (n) => (n === 2 ? held.promise : json({ runId: 'r-1', outcome: 'completed' })) })
    const before = lists(calls).length
    press('抽出し直す')
    await waitFor(() => expect(extractions(calls)).toHaveLength(2))
    enterDay(value)
    await settled()
    expect(lists(calls), '抽出の間は一覧を読まない').toHaveLength(before)
    await act(async () => held.resolve(json({ runId: 'r-1', outcome: 'completed' })))
    await screen.findByRole('row', { name: /P-0004/ })
    await settled()
    expectWrongKept(value)
    expectOnlyRow(/P-0004/)
    expect(lists(calls).slice(before)).toEqual([from1201])
  })

  it.each(wrongDays)('誤り「%s」のまま、押してある［閉じた作業］をもう一度押すと、最後に正しく入った日で読み直し、欄の文字と誤りの文は残る', async (value) => {
    const { calls, before } = await openWrong(value)
    press('閉じた作業', screen.getByRole('group', { name: '絞り込み' }))
    await waitFor(() => expect(lists(calls).length).toBeGreaterThan(before))
    await screen.findByRole('row', { name: /P-0004/ })
    await settled()
    expectWrongKept(value)
    expectOnlyRow(/P-0004/)
    expect(lists(calls).slice(before)).toEqual([from1201])
  })

  it.each(wrongDays)('誤り「%s」のまま台帳の登録を終えると、その後の一覧も、最後に正しく入った日で読む', async (value) => {
    const { calls, before } = await openWrong(value)
    press('登録を終える', screen.getByRole('region', { name: /台帳の要確認/ }))
    const dialog = await screen.findByRole('dialog', { name: '台帳の登録を終える' })
    fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
    press('登録を終える', dialog)
    await waitFor(() => expect(lists(calls).length).toBeGreaterThan(before))
    await screen.findByRole('row', { name: /P-0004/ })
    await settled()
    expectWrongKept(value)
    expectOnlyRow(/P-0004/)
    expect(lists(calls).slice(before)).toEqual([from1201])
  })

  /** 欄が最後の正しい日に戻り、誤りの文がなく、その日の一覧が出ている。 */
  const expectBackTo1201 = async (calls: Call[]) => {
    await screen.findByRole('row', { name: /P-0004/ })
    await settled()
    expect(closedDate().value).toBe('2026/12/01')
    expectNoError()
    expectOnlyRow(/P-0004/)
    expect(lists(calls).at(-1)).toEqual(from1201)
  }

  it.each(wrongDays)('誤り「%s」のまま［自分の作業］を押すと、止めずに切り替わり、欄と誤りの文が消える。［閉じた作業］に戻ると、欄も一覧も最後に正しく入った日', async (value) => {
    const { calls, before } = await openWrong(value)
    press('自分の作業', screen.getByRole('group', { name: '絞り込み' }))
    await screen.findByRole('row', { name: /P-0003/ })
    await settled()
    expect(lists(calls).slice(before)).toEqual([expect.stringContaining('assignee=me')])
    expect(screen.queryByLabelText(/閉じた日/)).toBeNull()
    expectNoError()
    expectOnlyRow(/P-0003/)
    press('閉じた作業', screen.getByRole('group', { name: '絞り込み' }))
    await expectBackTo1201(calls)
  })

  it.each(wrongDays.flatMap((value) => [[value, 'そのまま', false], [value, '種類を選び直してから', true]] as const))(
    '誤り「%s」のまま、%s作業を開いて［一覧に戻る］と、欄も一覧も最後に正しく入った日',
    async (value, _, chooseKind) => {
      const { calls } = await openWrong(value)
      if (chooseKind) {
        fireEvent.change(screen.getByRole('combobox', { name: '種類' }), { target: { value: 'missed_visit_follow_up' } })
        expectWrongKept(value)
      }
      await openTask(/P-0004/)
      press('一覧に戻る')
      await expectBackTo1201(calls)
    },
  )

  it.each([
    ['［抽出し直す］を押す', '抽出し直す'],
    ['［自分の作業］を押し、［閉じた作業］に戻る', '自分の作業'],
  ])('新しい正しい日を入れ、Enter を押さずに%sと、最後に出る一覧は新しい日のもの', async (_, name) => {
    const calls = await openFrom1201()
    const field = closedDate()
    typeDay('2026/12/05')
    expect(document.activeElement, '場面：欄に打っている').toBe(field)
    press(name) // ここで欄を離れる
    if (name === '抽出し直す') await waitFor(() => expect(extractions(calls)).toHaveLength(2))
    else {
      await screen.findByRole('row', { name: /P-0003/ })
      press('閉じた作業', screen.getByRole('group', { name: '絞り込み' }))
    }
    await screen.findByRole('row', { name: /P-0005/ })
    await settled()
    expect(closedDate().value).toBe('2026/12/05')
    expectNoError()
    expectOnlyRow(/P-0005/)
    expect(lists(calls).at(-1)).toMatch(/state=closed.*from=2026-12-05/)
  })

  it.each([
    ['新しい日', '2026/12/05', '2026-12-05', /P-0005/],
    ['最後に正しく入った日と同じ日', '2026/12/01', '2026-12-01', /P-0004/],
  ])('誤りの後に正しい日（%s）を入れると、誤りの文が消え、その日の一覧が出る', async (_, value, from, shown) => {
    const { calls } = await openWrong('12月1日')
    enterDay(value)
    await screen.findByRole('row', { name: shown })
    await settled()
    expect(closedDate().value).toBe(value)
    expectNoError()
    expectOnlyRow(shown)
    expect(lists(calls).at(-1)).toContain(`from=${from}`)
  })
})

// ================================================================================================================
describe('K2：操作を出すとき・出さないとき（設計 3節。REQ-204、認可）', () => {
  const operations = [/^自分に割り当てる/, /^担当を決める/, /^引き継ぐ/, /^連絡を記録する/, /^作業を閉じる/, /^作業を取り消す/, /誤記の印を付ける/]
  const expectNoOperations = () => {
    for (const name of operations) expect(screen.queryByRole('button', { name }), String(name)).toBeNull()
    expect(button('一覧に戻る')).toBeTruthy()
  }

  it('作業を扱う権限のない職員には、作業の患者は出すが、書き込みの操作を1つも出さない（権限のある職員には出る）', async () => {
    fakeServer({ detail: () => json(detail('t-2', p2, { contacts: [attempt()] })) })
    renderWorkspace(without('care.task.handle', 'care.enrollment.manage'))
    await openList()
    await openTask(/P-0002/)
    expectNoOperations()
    cleanup()
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    for (const name of operations.filter((o) => String(o) !== String(/^引き継ぐ/))) expect(button(name)).toBeTruthy()
  })

  it('読み込みの間・読めない・見つからないときは、操作を出さず［一覧に戻る］を出す。読めたら出る', async () => {
    const held = deferred<Response>()
    fakeServer({ detail: (_, n) => (n === 1 ? held.promise : n === 2 ? json(detail('t-2', p2)) : problem(404, 'not-found')) })
    renderWorkspace()
    await openList()
    pressRow(/P-0002/)
    await screen.findByText(/作業を読み込んでいます/)
    expectNoOperations()
    await act(async () => held.resolve(problem(500, 'x')))
    await screen.findByText(/作業を読み込めませんでした/)
    expectNoOperations()
    press('読み直す')
    await screen.findByRole('region', { name: 'この作業の患者' })
    expect(button('作業を閉じる')).toBeTruthy()
    press('一覧に戻る')
    await screen.findByRole('row', { name: /P-0002/ })
    pressRow(/P-0002/)
    await screen.findByText(/この作業は見つかりません/)
    expectNoOperations()
  })

  it('書き込みが 403 なら、セッションを問い直し、完了と書かず、入れた内容を残す', async () => {
    const calls = fakeServer({ post: (url) => (url.endsWith('/contacts') ? problem(403, 'forbidden') : undefined) })
    const { onForbidden } = renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press('連絡を記録する')
    const form = await screen.findByRole('group', { name: /への連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    press('記録する', form)
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
    await settled()
    expect(posts(calls, '/contacts')).toHaveLength(1)
    expect(screen.queryByText(/連絡を記録しました/)).toBeNull()
    expect(within(screen.getByRole('group', { name: /への連絡を記録する/ })).getByRole('radio', { name: 'つながらない' })).toHaveProperty('checked', true)
  })
})

// ================================================================================================================
describe('K2：操作の後のフォーカスが body に落ちない（設計 3節。UI-7-6・UI-7-9）', () => {
  /** 割り当てると担当が自分になり、［自分に割り当てる］が消える偽のサーバー。 */
  function assignable(held?: Promise<Response>) {
    let assigned = false
    return fakeServer({
      detail: () => json(detail('t-2', p2, assigned ? { version: 6, assignee: { ...me, valid: true, isCurrentUser: true } } : {})),
      post: (url) => {
        if (!url.endsWith('/assignment')) return undefined
        assigned = true
        return held ?? json({})
      },
    })
  }

  it('［自分に割り当てる］の後は、完了の知らせに置く', async () => {
    assignable()
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press('自分に割り当てる')
    await waitFor(() => expect(screen.queryByRole('button', { name: '自分に割り当てる' })).toBeNull())
    await expectFocusOnNotice(/自分に割り当てました/)
  })

  it('［自分に割り当てる］の応答を待つ間にほかのボタンへ移っていたら、フォーカスを奪わない', async () => {
    const held = deferred<Response>()
    const calls = assignable(held.promise)
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press('自分に割り当てる')
    await waitFor(() => expect(posts(calls, '/assignment')).toHaveLength(1))
    button('一覧に戻る').focus()
    await act(async () => held.resolve(json({})))
    await waitFor(() => expect(screen.queryByRole('button', { name: '自分に割り当てる' })).toBeNull())
    await settled()
    expect(document.activeElement).toBe(button('一覧に戻る'))
  })

  it.each([
    ['担当を決める', {}],
    ['引き継ぐ', { assignee: { ...other, valid: true, isCurrentUser: false } }],
  ])('［%s］は、候補を読む間 aria-disabled でフォーカスを保ち、二度押ししても読むのは1回・窓は1つ', async (name, over) => {
    const held = deferred<Response>()
    const calls = fakeServer({ detail: () => json(detail('t-2', p2, over)), candidates: () => held.promise })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press(name)
    await settled()
    const pressed = button(name)
    expect(pressed.getAttribute('aria-disabled')).toBe('true')
    expect(pressed).toHaveProperty('disabled', false)
    expect(document.activeElement).toBe(pressed)
    fireEvent.click(pressed)
    await act(async () => held.resolve(json({ items: [{ ...other, staffId: 'st-c', displayName: '試験 看護師C', roles: ['nurse'], isCurrentUser: false }] })))
    expect(await screen.findAllByRole('dialog')).toHaveLength(1)
    expect(calls.filter((c) => c.url === '/api/care/staff-candidates')).toHaveLength(1)
  })

  it('候補を読めなかったら、押したボタンにフォーカスを残し、もう一度押せる', async () => {
    fakeServer({ candidates: (n) => (n === 1 ? problem(500, 'x') : json({ items: [{ ...other, roles: ['nurse'], isCurrentUser: false }] })) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press('担当を決める')
    await screen.findByText(/担当の候補を読み込めませんでした/)
    await settled()
    expect(document.activeElement).toBe(button('担当を決める'))
    press('担当を決める')
    expect(await screen.findByRole('dialog')).toBeTruthy()
  })

  it('候補の応答が、一覧に戻って別の作業を開いた後に届いても、別の患者の作業に担当の窓を出さない（HZ-007）', async () => {
    const held = deferred<Response>()
    fakeServer({ list: () => json(listBody([row('t-2', p2), row('t-3', p3)])), candidates: () => held.promise })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press('担当を決める')
    press('一覧に戻る')
    await screen.findByRole('row', { name: /P-0003/ })
    await openTask(/P-0003/)
    await act(async () => held.resolve(json({ items: [{ ...other, roles: ['nurse'], isCurrentUser: false }] })))
    await settled()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByRole('region', { name: 'この作業の患者' }).textContent).toContain('P-0003')
  })

  it('読み込みに失敗した後の［読み直す］は、押したら見出しに置く', async () => {
    fakeServer({ detail: (_, n) => (n === 1 ? problem(500, 'x') : json(detail('t-2', p2))) })
    renderWorkspace()
    await openList()
    pressRow(/P-0002/)
    await screen.findByText(/作業を読み込めませんでした/)
    press('読み直す')
    await screen.findByRole('region', { name: 'この作業の患者' })
    await settled()
    expect(document.activeElement).toBe(screen.getByRole('heading', { level: 1, name: /受診/ }))
  })
})

// ================================================================================================================
describe('K4：連絡の記録の日付・時刻の欄と、失敗したとき（設計 3節。REQ-807）', () => {
  async function openContact(over: Server = {}) {
    const calls = fakeServer(over)
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press('連絡を記録する')
    const form = await screen.findByRole('group', { name: /架空\s夏男さん.*P-0002.*への連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    const date = within(form).getByLabelText<HTMLInputElement>(/試みた日/)
    const time = within(form).getByLabelText<HTMLInputElement>(/時刻/)
    const fill = (d: string, t: string) => {
      for (const [field, value] of [[date, d], [time, t]] as const) {
        fireEvent.change(field, { target: { value } })
        fireEvent.blur(field)
      }
    }
    return { calls, form, date, time, fill }
  }

  it('開いたときは、今の日時が YYYY/MM/DD と HH:MM で入っている', async () => {
    const { date, time } = await openContact()
    expect(date.value).toMatch(/^\d{4}\/\d{2}\/\d{2}$/)
    expect(time.value).toMatch(/^\d{2}:\d{2}$/)
  })

  it.each([
    ['2026/12/01', '09:55'],
    ['2026-12-01', '09:55'],
    ['20261201', '0955'],
  ])('「%s」「%s」を、日本時間の 2026-12-01 09:55 として、画面の患者の鍵と一緒に送る', async (d, t) => {
    const { calls, form, fill } = await openContact()
    fill(d, t)
    press('記録する', form)
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(1))
    const body = posts(calls, '/contacts')[0].body as Json
    expect(new Date(String(body.attemptedAt)).toISOString()).toBe('2026-12-01T00:55:00.000Z')
    expect(body.patientKey).toEqual({ system: SYSTEM, value: 'P-0002' })
  })

  it.each([
    ['ない日', '2026/02/30', '09:55', /試みた日は\d{4}\/\d{2}\/\d{2}の形で入れてください。/],
    ['日の形の誤り', '12月1日', '09:55', /試みた日は\d{4}\/\d{2}\/\d{2}の形で入れてください。/],
    ['ない時刻', '2026/12/01', '25:00', /時刻は24時間制の\d{2}:\d{2}の形で入れてください。/],
    ['時刻の形の誤り', '2026/12/01', '午前9時', /時刻は24時間制の\d{2}:\d{2}の形で入れてください。/],
    ['先の日時', '2099/01/01', '09:55', /未来の日時は入れられません。/],
  ])('%s では送らず、理由を出す。直すと送れる', async (_, d, t, text) => {
    const { calls, form, fill } = await openContact()
    // 「未来の日時は入れられません。」は、欄の説明としていつも出ていることがあるので、出ている数が増えたことで見る
    const shown = () => screenText().match(new RegExp(text, 'g'))?.length ?? 0
    const before = shown()
    fill(d, t)
    fireEvent.click(button('記録する', form))
    await settled()
    expect(posts(calls, '/contacts')).toHaveLength(0)
    expect(shown(), '誤りの文').toBeGreaterThan(before)
    fill('2026/12/01', '09:55')
    fireEvent.click(button('記録する', form))
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(1))
  })

  it.each<[string, () => Answer]>([
    ['応答なし', lost],
    ['500', () => json({}, 500)],
    ['422', () => problem(422, 'something-new')],
  ])('失敗（%s）の後も、日・時刻・方法・結果・メモが残り、送り直しは同じ日時・同じ requestId', async (_, answer) => {
    let first = true
    const { calls, form, date, time, fill } = await openContact({
      post: (url) => {
        if (!url.endsWith('/contacts') || !first) return undefined
        first = false
        return answer()
      },
    })
    fill('2026/12/01', '09:55')
    fireEvent.click(within(form).getByRole('radio', { name: '郵送' }))
    const memo = within(form).getByRole<HTMLTextAreaElement>('textbox', { name: /メモ/ })
    fireEvent.change(memo, { target: { value: '折り返しを依頼（試験）' } })
    press('記録する', form)
    await screen.findByText(/記録できませんでした|記録しませんでした/)
    await settled()
    expect(form.isConnected).toBe(true)
    expect([date.value, time.value, memo.value]).toEqual(['2026/12/01', '09:55', '折り返しを依頼（試験）'])
    for (const name of ['郵送', 'つながらない']) expect(within(form).getByRole('radio', { name })).toHaveProperty('checked', true)
    press('記録する', form)
    await screen.findByText(/連絡を記録しました/)
    const [a, b] = posts(calls, '/contacts').map((c) => c.body as Json)
    expect(b).toEqual(a)
  })

  // ---- 書いている間にもう一度［連絡を記録する］を押したとき（#825 の画面の設計の答えの1節。二重に記録しない・入力を黙って消さない） ----

  /** いま出ている書式（2つあれば落ちる）と、その中身。押し直しで作り直されても、画面に出ているものを読む。 */
  const formNow = () => screen.getByRole('group', { name: /への連絡を記録する/ })
  const formValues = () => {
    const form = formNow()
    const checked = within(form).getAllByRole<HTMLInputElement>('radio').filter((r) => r.checked)
    return [
      within(form).getByLabelText<HTMLInputElement>(/試みた日/).value,
      within(form).getByLabelText<HTMLInputElement>(/時刻/).value,
      ...checked.map((r) => squeeze(r.closest('label')?.textContent ?? null)),
      within(form).getByRole<HTMLTextAreaElement>('textbox', { name: /メモ/ }).value,
    ]
  }
  const written = ['2026/12/01', '09:55', '郵送', 'つながらない', '折り返しを依頼（試験）']
  /** 5つの欄を、どれも開いたときと違う値にする。 */
  async function openWritten(over: Server = {}) {
    const opened = await openContact(over)
    opened.fill('2026/12/01', '09:55')
    fireEvent.click(within(opened.form).getByRole('radio', { name: '郵送' }))
    fireEvent.change(within(opened.form).getByRole('textbox', { name: /メモ/ }), { target: { value: written[4] } })
    expect(formValues(), '場面：5つの欄を書いた').toEqual(written)
    return opened
  }
  const expectFocusOnDate = () => waitFor(() => expect(document.activeElement).toBe(within(formNow()).getByLabelText(/試みた日/)))
  /** 最初の書き込みだけ answer を返し、2回目からは記録できる。 */
  const failFirst = (answer: () => Answer): Server => {
    let first = true
    return {
      post: (url) => {
        if (!url.endsWith('/contacts') || !first) return undefined
        first = false
        return answer()
      },
    }
  }

  it('書いている途中でもう一度［連絡を記録する］を押しても、書式は1つのままで5つの値が残り、「試みた日」に戻るだけで、何も送らない', async () => {
    const { calls } = await openWritten()
    press('連絡を記録する')
    await expectFocusOnDate()
    await settled()
    expect(formValues()).toEqual(written)
    expect(posts(calls, '/contacts')).toHaveLength(0)
    expect(button('連絡を記録する').hasAttribute('aria-expanded'), '押しても閉じないので、開閉のボタンとして読み上げさせない').toBe(false)
  })

  it('日の形の誤りが出ているときにもう一度［連絡を記録する］を押しても、誤りの文と入れた文字が残る', async () => {
    const { fill } = await openWritten()
    fill('12月1日', '09:55')
    await waitFor(() => expect(screenText()).toMatch(/試みた日は\d{4}\/\d{2}\/\d{2}の形で入れてください。/))
    press('連絡を記録する')
    await expectFocusOnDate()
    await settled()
    expect(formValues()).toEqual(['12月1日', ...written.slice(1)])
    expect(screenText()).toMatch(/試みた日は\d{4}\/\d{2}\/\d{2}の形で入れてください。/)
  })

  it.each<[string, () => Answer]>([
    ['応答なし', lost],
    ['500', () => json({}, 500)],
    ['422 attempted-at-in-future', () => problem(422, 'attempted-at-in-future')],
  ])('失敗（%s）の後にもう一度［連絡を記録する］を押しても、失敗の文と入力が残り、送り直しの本文は clientRequestId を含めて全部同じ（同じ連絡を2件残さない）', async (_, answer) => {
    const failures = () => screenText().match(/記録できませんでした|記録しませんでした|未来の日時は入れられません/g)?.length ?? 0
    const { calls } = await openWritten(failFirst(answer))
    const without = failures() // 欄の説明としていつも出ている文
    press('記録する', formNow())
    await waitFor(() => expect(failures()).toBeGreaterThan(without))
    await settled()
    const shown = failures()
    press('連絡を記録する')
    await expectFocusOnDate()
    await settled()
    expect(formValues()).toEqual(written)
    expect(failures(), '失敗の知らせと欄の誤り').toBe(shown)
    expect(posts(calls, '/contacts')).toHaveLength(1)
    press('記録する', formNow())
    await screen.findByText(/連絡を記録しました/)
    const [a, b, ...more] = posts(calls, '/contacts').map((c) => c.body as Json)
    expect(typeof a.clientRequestId).toBe('string')
    expect(b).toEqual(a)
    expect(more).toHaveLength(0)
  })

  /** ［記録する］の応答を待つ間に［連絡を記録する］を押したところまで進め、何も起きないことを確かめる。 */
  async function pressWhileSending(answer: () => Answer) {
    const held = deferred<void>()
    const { calls } = await openWritten(failFirst(() => held.promise.then(answer)))
    press('記録する', formNow())
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(1))
    press('連絡を記録する')
    await settled()
    expect(posts(calls, '/contacts')).toHaveLength(1)
    expect(formValues()).toEqual(written)
    expect(document.activeElement, 'フォーカスは押したボタンに残す').toBe(button('連絡を記録する'))
    await act(async () => held.resolve())
    return calls
  }

  it('送っている間にもう一度［連絡を記録する］を押しても何も起きず、記録できたら書式が閉じて完了の知らせが出て、フォーカスは body に落ちない', async () => {
    const calls = await pressWhileSending(() => json({}))
    await screen.findByText(/連絡を記録しました（09:55\s*郵送・つながらない）/)
    await settled()
    expect(screen.queryByRole('group', { name: /への連絡を記録する/ })).toBeNull()
    expect(document.activeElement).not.toBe(document.body)
    expect(posts(calls, '/contacts')).toHaveLength(1)
  })

  it.each<[string, () => Answer]>([
    ['応答なし', lost],
    ['500', () => json({}, 500)],
  ])('送っている間にもう一度［連絡を記録する］を押し、その後に失敗（%s）しても、入力と失敗の知らせが残り、送り直しの本文は全部同じ', async (_, answer) => {
    const calls = await pressWhileSending(answer)
    await screen.findByText(/記録できませんでした/)
    await settled()
    expect(formValues()).toEqual(written)
    press('記録する', formNow())
    await screen.findByText(/連絡を記録しました/)
    const [a, b, ...more] = posts(calls, '/contacts').map((c) => c.body as Json)
    expect(b).toEqual(a)
    expect(more).toHaveLength(0)
  })

  it.each([
    ['失敗して［やめる］で閉じた後', true],
    ['記録できた後', false],
  ])('%sに［連絡を記録する］を押すと、結果とメモが空の新しい書式になり、前と違う clientRequestId で送る', async (_, failed) => {
    const { calls } = await openWritten(failed ? failFirst(lost) : {})
    press('記録する', formNow())
    await screen.findByText(failed ? /記録できませんでした/ : /連絡を記録しました/)
    await settled()
    if (failed) press('やめる', formNow())
    await waitFor(() => expect(screen.queryByRole('group', { name: /への連絡を記録する/ })).toBeNull())
    press('連絡を記録する')
    await expectFocusOnDate()
    for (const name of ['つながった', 'つながらない', '伝言を残した', '番号が違う', 'その他']) expect(within(formNow()).getByRole('radio', { name })).toHaveProperty('checked', false)
    expect(formValues().at(-1), 'メモ').toBe('')
    fireEvent.click(within(formNow()).getByRole('radio', { name: 'つながった' }))
    press('記録する', formNow())
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(2))
    const [a, b] = posts(calls, '/contacts').map((c) => c.body as Json)
    expect(typeof b.clientRequestId).toBe('string')
    expect(b.clientRequestId).not.toBe(a.clientRequestId)
  })
})

// ================================================================================================================
describe('K3・K5：窓の押せない理由と、失敗したとき（設計 4節。HZ-006）', () => {
  it.each([
    ['担当を決める', {}, '割り当てられない理由：次の担当を選んでください。', '割り当てる'],
    ['引き継ぐ', { assignee: { ...me, valid: true, isCurrentUser: true } }, '引き継げない理由：次の担当を選んでください。', '引き継ぐ'],
  ])('K3［%s］：作業の患者と押せない理由を出し、選ぶと理由が消えて、画面の患者の鍵と版で送る', async (name, over, reason, run) => {
    const calls = fakeServer({ detail: () => json(detail('t-2', p2, over)) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press(name)
    const dialog = await screen.findByRole('dialog')
    for (const text of ['P-0002', '架空夏男', '1975/06/15', reason]) expect(squeeze(dialog.textContent)).toContain(text)
    expect(button(run, dialog)).toHaveProperty('disabled', true)
    fireEvent.click(within(dialog).getByRole('radio', { name: /試験 看護師B/ }))
    expect(squeeze(dialog.textContent)).not.toContain('理由：')
    press(run, dialog)
    await waitFor(() => expect(posts(calls, '/assignment')).toHaveLength(1))
    expect(posts(calls, '/assignment')[0].body).toMatchObject({ patientKey: { system: SYSTEM, value: 'P-0002' }, expectedVersion: 5, toStaffId: 'st-b' })
  })

  async function openRetract(over: Server = {}) {
    const calls = fakeServer({ detail: () => json(detail('t-2', p2, { contacts: [attempt()] })), ...over })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    press(/誤記の印を付ける/)
    return { calls, dialog: await screen.findByRole('dialog') }
  }

  it('K5：作業の患者・試みのメモの全部の行・押せない理由を出し、理由を入れると送れる', async () => {
    const { calls, dialog } = await openRetract()
    for (const text of ['P-0002', '架空夏男', '1975/06/15', '1行目の試験のメモ2行目の試験のメモ', '誤記の印を付けられない理由：理由を入れてください。']) expect(squeeze(dialog.textContent)).toContain(text)
    expect(button('誤記の印を付ける', dialog)).toHaveProperty('disabled', true)
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '別の患者に記録した（試験）' } })
    expect(squeeze(dialog.textContent)).not.toContain('誤記の印を付けられない理由')
    press('誤記の印を付ける', dialog)
    await waitFor(() => expect(posts(calls, '/contacts/at-1/retraction')).toHaveLength(1))
    expect(posts(calls, '/retraction')[0].body).toMatchObject({ patientKey: { system: SYSTEM, value: 'P-0002' }, reason: '別の患者に記録した（試験）' })
  })

  it.each<[string, () => Answer]>([
    ['応答なし', lost],
    ['500', () => json({}, 500)],
  ])('K5：失敗（%s）では窓と入力を残し、失敗を窓の中に出し、送り直しは同じ requestId', async (_, answer) => {
    let first = true
    const { calls, dialog } = await openRetract({
      post: () => {
        if (!first) return undefined
        first = false
        return answer()
      },
    })
    const reason = within(dialog).getByRole<HTMLTextAreaElement>('textbox')
    fireEvent.change(reason, { target: { value: '別の患者に記録した（試験）' } })
    press('誤記の印を付ける', dialog)
    await within(dialog).findByText(/記録できませんでした/)
    expect(reason.value).toBe('別の患者に記録した（試験）')
    press('誤記の印を付ける', dialog)
    await waitFor(() => expect(posts(calls, '/retraction')).toHaveLength(2))
    const [a, b] = posts(calls, '/retraction').map((c) => c.body)
    expect(b).toEqual(a)
  })

  it('K5：409 patient-mismatch では窓を閉じて入れた理由を捨て、送り直さない', async () => {
    const { calls, dialog } = await openRetract({ post: () => problem(409, 'patient-mismatch') })
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '別の患者に記録した（試験）' } })
    press('誤記の印を付ける', dialog)
    await screen.findByText(/画面の患者と作業の患者が一致しないため/)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls, '/retraction')).toHaveLength(1)
    press(/誤記の印を付ける/)
    expect(within(await screen.findByRole('dialog')).getByRole('textbox')).toHaveProperty('value', '')
  })
})

// ================================================================================================================
describe('K8：一覧から登録を終える窓（設計 5節。氏名を出せない患者。HZ-001・UI-7-6）', () => {
  /** 台帳の要確認に P-0009・P-0010 がいる一覧。removed に入れた登録は、次の読みから消える。 */
  function checkServer(end: () => Answer) {
    const removed = new Set<string>()
    const calls = fakeServer({
      list: (url) => json(listBody(listFor(url), [toCheck('09'), toCheck('10')].filter((c) => !removed.has(String(c.enrollmentId))))),
      post: (url) => (url.endsWith('/end') ? end() : undefined),
    })
    return { calls, removed }
  }
  const checkSection = () => screen.getByRole('region', { name: /台帳の要確認/ })
  const endButtonOf = (number: string) => {
    const item = within(checkSection()).getAllByRole('listitem').find((li) => li.textContent?.includes(number))
    return within(item as HTMLElement).getByRole('button', { name: '登録を終える' })
  }
  async function openEnd(number = 'P-0009') {
    const opener = endButtonOf(number)
    opener.focus()
    fireEvent.click(opener)
    const dialog = await screen.findByRole('dialog', { name: '台帳の登録を終える' })
    expect(dialog.textContent).toContain(number)
    return dialog
  }
  const send = (dialog: HTMLElement) => {
    fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
    press('登録を終える', dialog)
  }

  it('押せない理由を「終えられない理由：」の形で出す（理由を選んでいない・「その他」でメモがない）', async () => {
    checkServer(() => json({}))
    renderWorkspace()
    await openList()
    const dialog = await openEnd()
    expect(squeeze(dialog.textContent)).toContain('終えられない理由：終える理由を選んでください。')
    fireEvent.click(within(dialog).getByRole('radio', { name: /^その他/ }))
    expect(squeeze(dialog.textContent)).toContain('終えられない理由：理由が「その他」なので、メモを入れてください。')
    fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
    expect(squeeze(dialog.textContent)).not.toContain('終えられない理由')
  })

  it.each<[string, () => Answer, boolean, RegExp]>([
    ['終えた', () => json({}), true, /台帳の登録を終えました（患者ID\s*P-0009）/],
    ['すでに終わっていた', () => problem(409, 'enrollment-ended'), true, /すでに終わっています/],
    ['変わっていた', () => problem(409, 'version-conflict'), false, /開いた後に変わりました/],
    ['患者が一致しない', () => problem(409, 'patient-mismatch'), false, /一致しないため、何も変えていません/],
  ])('%s：フォーカスは結果の知らせに置く', async (_, answer, gone, text) => {
    const { removed } = checkServer(() => {
      if (gone) removed.add('en-09')
      return answer()
    })
    renderWorkspace()
    await openList()
    send(await openEnd())
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await screen.findByRole('region', { name: /台帳の要確認/ })
    await settled()
    await expectFocusOnNotice(text)
  })

  it('［やめる］：フォーカスは、押した行の［登録を終える］に戻り、何も送らない', async () => {
    const { calls } = checkServer(() => json({}))
    renderWorkspace()
    await openList()
    press('やめる', await openEnd('P-0010'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await settled()
    expect(document.activeElement).toBe(endButtonOf('P-0010'))
    expect(posts(calls, '/end')).toHaveLength(0)
  })

  it.each([
    ['行が消えた（終わっていた）', true],
    ['行が残った', false],
  ])('終えられたか分からないまま閉じ、読み直すと%s：完了と書かず、フォーカスを body に落とさない', async (_, gone) => {
    const { removed } = checkServer(() => {
      if (gone) removed.add('en-09')
      return lost()
    })
    renderWorkspace()
    await openList()
    const dialog = await openEnd()
    send(dialog)
    await within(dialog).findByText(/終えられたか分かりません/)
    press('やめる', dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(checkSection().textContent?.includes('P-0009')).toBe(!gone))
    await settled()
    expect(screenText()).not.toContain('台帳の登録を終えました')
    if (gone) expect(document.activeElement).toBe(within(checkSection()).getByRole('heading', { name: '台帳の要確認' }))
    else expect(document.activeElement).not.toBe(document.body)
  })

  it('応答が返らなくても30秒で「分かりません」になり、閉じられる。その後に届いた応答で、別の患者の窓を閉じず、完了とも書かない（HZ-007）', async () => {
    const held = deferred<Response>()
    const { calls } = checkServer(() => held.promise)
    renderWorkspace()
    await openList()
    const dialog = await openEnd()
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    send(dialog)
    await act(async () => vi.advanceTimersByTimeAsync(29_900))
    expect(squeeze(dialog.textContent)).not.toContain('分かりません。')
    expect(button('やめる', dialog)).toHaveProperty('disabled', true)
    await act(async () => vi.advanceTimersByTimeAsync(200))
    expect(squeeze(dialog.textContent)).toContain('終えられたか分かりません。')
    expect(button('登録を終える', dialog)).toHaveProperty('disabled', true)
    press('やめる', dialog)
    vi.useRealTimers()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(checkSection()).toBeTruthy())
    await openEnd('P-0010')
    await act(async () => held.resolve(json({})))
    await settled()
    expect(screen.getByRole('dialog').textContent).toContain('P-0010')
    expect(screenText()).not.toContain('台帳の登録を終えました')
    expect(posts(calls, '/end')).toHaveLength(1)
  })
})

// ================================================================================================================
describe('基本情報の札から開く窓（設計 5節。HZ-001・HZ-213）', () => {
  async function openCard(server: Server = {}, session: Session = nurse) {
    const calls = fakeServer({ sourceKind: 'zero', ...server })
    renderWorkspace(session, 'p-1')
    await screen.findByRole('heading', { name: /基本情報：架空\s夏子/ })
    await waitFor(() => expect(screenText()).toContain('糖尿病の台帳：'))
    return calls
  }
  const enrolls = (calls: Call[]) => calls.filter((c) => c.url === '/api/care/enrollments')

  it.each<[string, string, string]>([
    ['登録を終える', '/end', '終えられたか分かりません。'],
    ['主担当を変える', '/primary-staff', '変えられたか分かりません。'],
  ])('［%s］の応答が返らなくても30秒で「分かりません」になり、閉じられ、遅れて届いた応答で完了と書かない', async (name, path, text) => {
    const held = deferred<Response>()
    const calls = await openCard({ ledger: () => [enrollment()], post: (url) => (url.endsWith(path) ? held.promise : undefined) })
    press(name)
    const dialog = await screen.findByRole('dialog', { name: name === '登録を終える' ? '台帳の登録を終える' : name })
    if (name === '登録を終える') fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
    else fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'none' } })
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    press(name, dialog)
    await act(async () => vi.advanceTimersByTimeAsync(29_900))
    expect(squeeze(dialog.textContent)).not.toContain(text)
    await act(async () => vi.advanceTimersByTimeAsync(200))
    expect(squeeze(dialog.textContent)).toContain(text)
    expect(squeeze(dialog.textContent)).not.toContain('何も変えていません')
    expect(button(name, dialog)).toHaveProperty('disabled', true)
    vi.useRealTimers()
    press('やめる', dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await act(async () => held.resolve(json({})))
    await settled()
    expect(screenText()).not.toMatch(/台帳の登録を終えました|主担当を変えました/)
    expect(posts(calls, path)).toHaveLength(1)
  })

  it.each<[string, Server]>([
    ['患者を確かめられなかった後', { lookup: (n) => (n === 1 ? problem(503, 'care-source-unavailable') : json(lookupBody(newMain(), n))) }],
    ['登録が断られた後（confirmation-expired）', {}],
  ])('%sの［もう一度確かめる］をマウスで二度押ししても、似た患者のいない患者の登録は送られず、0.5秒の後に押せる', async (_, over) => {
    const again = deferred<Response>()
    let refused = 'lookup' in over
    const calls = await openCard({
      lookup: (n) => (n === 2 ? again.promise : (over.lookup?.(n) ?? json(lookupBody(newMain(), n)))),
      post: (url) => {
        if (url !== '/api/care/enrollments' || refused) return json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)
        refused = true
        return problem(409, 'confirmation-expired')
      },
    })
    press('確かめて台帳に登録する')
    const dialog = await screen.findByRole('dialog', { name: '継続管理の台帳に登録する' })
    if (!('lookup' in over)) {
      await waitFor(() => expect(button('台帳に登録する', dialog)).toHaveProperty('disabled', false))
      press('台帳に登録する', dialog)
    }
    const recheck = await within(dialog).findByRole('button', { name: 'もう一度確かめる' })
    const before = enrolls(calls).length
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
    recheck.focus()
    fireEvent.click(recheck, { detail: 1 })
    await act(async () => vi.advanceTimersByTimeAsync(0))
    // 応答が返る前の2回目
    const go = () => within(dialog).queryByRole<HTMLButtonElement>('button', { name: '台帳に登録する' })
    const second = () => {
      const b = go()
      if (b !== null) fireEvent.click(b, { detail: 2 })
    }
    second()
    await act(async () => again.resolve(json(lookupBody(newMain(), 2))))
    await act(async () => vi.advanceTimersByTimeAsync(0))
    expect(squeeze(dialog.textContent)).toContain('0012340') // 確かめ直した患者が出た
    second()
    await act(async () => vi.advanceTimersByTimeAsync(150))
    second()
    expect(enrolls(calls), '二度押しの2回目で登録が送られた').toHaveLength(before)
    expect(go()).toHaveProperty('disabled', true)
    await act(async () => vi.advanceTimersByTimeAsync(400))
    expect(go()).toHaveProperty('disabled', false)
    vi.useRealTimers()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(enrolls(calls)).toHaveLength(before + 1))
    expect(enrolls(calls).at(-1)?.body).toMatchObject({ lookupId: 'lk-2', patientKey: { value: '12340' } })
  })

  it('別の職員の訂正を台帳の窓の後に読み直したときは、帯2に「基本情報が変わっていました」と出し、自分が訂正したように書かない（UI-6-7）', async () => {
    const main = newMain()
    await openCard({ main })
    Object.assign(main, { name: '架空　春子', nameKana: 'カクウ　ハルコ', version: 2 }) // 画面を開いた後の、別の職員の訂正
    press('確かめて台帳に登録する')
    const dialog = await screen.findByRole('dialog', { name: '継続管理の台帳に登録する' })
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('架空春子'))
    press('やめる', dialog)
    await waitFor(() => expect(screenText()).toContain('基本情報が変わっていました：架空春子'))
    expect(screenText()).not.toContain('基本情報を訂正しました')
    expect(squeeze(screen.getByRole('region', { name: '開いている患者' }).textContent)).toContain('架空春子')
  })

  it('自分が訂正したときは、今の文「基本情報を訂正しました」のまま', async () => {
    const calls = await openCard()
    press('氏名・生年月日・性別を訂正する')
    fireEvent.change(screen.getByLabelText('氏名'), { target: { value: '架空 春子' } })
    fireEvent.change(screen.getByLabelText('訂正の理由*'), { target: { value: '登録時の漢字の誤り（試験）' } })
    press('訂正の内容を確かめる')
    press('訂正する', await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' }))
    await waitFor(() => expect(posts(calls, '/demographics-versions')).toHaveLength(1))
    await waitFor(() => expect(screenText()).toContain('基本情報を訂正しました：架空春子'))
    expect(screenText()).not.toContain('基本情報が変わっていました')
  })

  it('本人の確かめの記録がない登録（identity_unconfirmed）の注意に、職種に合う次の操作を添える', async () => {
    const ledger = () => [enrollment({ currentSourceState: 'identity_unconfirmed', currentSourceStateText: '登録のときの本人の確かめの記録がない' })]
    const own = '登録を終えてから、患者を確かめて登録し直してください。'
    const ask = '医師か看護師に、登録し直すよう頼んでください。'
    await openCard({ ledger })
    expect(screenText()).toContain('登録のときの本人の確かめの記録がない')
    expect(screenText()).toContain(own)
    expect(screenText()).not.toContain(ask)
    cleanup()
    await openCard({ ledger }, without('care.enrollment.manage'))
    expect(screenText()).toContain(ask)
    expect(screenText()).not.toContain(own)
  })
})
