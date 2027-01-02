// 継続管理の画面（#556 M5-02、リスクA。docs/specs/care-followup.md 12節）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 偽の API で、患者の取り違え（HZ-006・HZ-007）、読めないことと「ない」の取り違え（HZ-202。12.11 の8）、台帳と作業を片方だけ終える危険（12.7）に関わる流れを、
// 設計メモの画面の文のとおりに確かめる。まだ存在しない部品は import せず、Workspace を使う人の操作（行き先の列・ボタン・表・ダイアログ）だけで確かめる。
// 設計メモが決めていなくて推測した点（実装のとき食い違えば、設計メモか試験のどちらかを直す）：
//  (1) 行き先の列のボタンの名前は「継続管理（対応候補）」（12.3）。権限の名前は care.task.read・care.extraction.run・care.task.handle・care.enrollment.manage（12.3の表）。
//  (2) 一覧は role=table、作業の詳細は role=region name=「この作業の患者」、ダイアログは role=dialog。ボタンの名前は設計メモの［］の中のとおり。
//  (3) API の JSON の項目名は、今の実装の形（CareReadEndpoints）に 12.11 の足す項目（sourceKind・appointments[].start・enrollment・assignee.isCurrentUser・
//      unreadableReason・staff-candidates の items）を足した形。409 version-conflict の変更者は lastChange（API 試験の H2 と同じ）。
//  (4) 「別の欄」の見出しは「台帳の要確認」「閉じた後も残っている患者」。ここの [見る] などの操作の名前は設計メモのとおり。
// 架空の患者だけを使う。保険者番号などは使わない。
import type { ComponentProps } from 'react'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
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

function patientView(number: string, name: string, kana: string, over: Record<string, unknown> = {}) {
  return {
    patientKey: { system: 'https://example.invalid/sid', value: number },
    readable: true,
    unreadableReason: null,
    name,
    kana,
    birthDate: '1975-06-15',
    gender: 'male',
    sourceState: 'readable',
    ...over,
  }
}
const unreadable = (number: string, reason = 'source-unavailable') => ({
  patientKey: { system: 'https://example.invalid/sid', value: number }, readable: false, unreadableReason: reason, name: null,
})

const p2 = patientView('P-0002', '架空　夏男', 'カクウ　ナツオ')
const p3 = patientView('P-0003', '架空　夏雄', 'カクウ　ナツオ')

function row(id: string, patient: Record<string, unknown>, over: Record<string, unknown> = {}) {
  return {
    taskId: id, version: 3, kind: 'missed_visit_follow_up', status: 'open', patient,
    triggers: [{ text: '最後の受診（2026/10/29）から42日（42日以上の条件）' }],
    lastVisitDate: '2026-10-29', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null,
    matchState: null, matchStateText: null, createdAt: '2026-12-10T00:00:00Z', ...over,
  }
}

function detail(id: string, patient: Record<string, unknown>, over: Record<string, unknown> = {}) {
  return {
    ...row(id, patient), version: 5, phone: '000-0000-0002', appointments: [], assignments: [], contacts: [],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staffA }, outcome: null, closedAt: null, closedBy: null, closeNote: null, ...over,
  }
}

const conditions = {
  sourceKind: 'fixture',
  conditions: [
    { kind: 'since_last_visit', text: '最終受診からの期間：最後の受診から42日以上たち、先の予定がない（使っている）', inUse: true, source: 'stored' },
    { kind: 'appointment_overdue', text: '予定の超過：使っていない', inUse: false, source: 'stored' },
  ],
  limitations: ['診療科で絞っていないので、他の診療科だけを受診している患者は拾えません'],
  enrollmentsToCheckCount: 0,
}

// 本体で開いている患者（K2 に入ると閉じられる側）。作業の患者（P-0002 架空 夏男）とは別の人。
const mainPatient = {
  patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: { staffId: 's-1', displayName: '架空 事務' } },
  postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: { staffId: 's-1', displayName: '架空 事務' },
  identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }
type Server = {
  conditions?: unknown
  extraction?: () => Response | Promise<Response>
  list?: (url: string) => Response | Promise<Response>
  detail?: (id: string) => Response | Promise<Response>
  post?: (url: string, body: Record<string, unknown> | null) => Response | Promise<Response> | undefined
  candidates?: unknown[]
  tasks?: Record<string, unknown>[]
  toCheck?: Record<string, unknown>[]
  stillMatching?: Record<string, unknown>[]
}

function listBody(server: Server, items: Record<string, unknown>[]) {
  return { items, stillMatchingAfterClose: server.stillMatching ?? [], enrollmentsToCheck: server.toCheck ?? [], lastRun: { runAt: '2026-12-10T09:12:00+09:00' }, ranToday: true }
}

function fakeServer(server: Server = {}) {
  const calls: Call[] = []
  const tasks = server.tasks ?? [row('t-2', p2), row('t-3', p3)]
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    const openPatient = /^\/api\/patients\/p-1(\?.*)?$/.exec(url)
    if (openPatient) return json(mainPatient)
    if (url === '/api/care/conditions') return json(server.conditions ?? conditions)
    if (url === '/api/care/extraction-runs' && method === 'POST') return (server.extraction ?? (() => json({ runId: 'r-1', outcome: 'completed' })))()
    if (url === '/api/care/staff-candidates') return json({ items: server.candidates ?? [{ staffId: 'st-b', displayName: '試験 看護師B', roles: 'nurse' }, { staffId: 'st-c', displayName: '試験 事務', roles: 'clerk' }] })
    if (method === 'POST' && url.startsWith('/api/care/tasks/')) {
      const custom = server.post?.(url, body)
      if (custom) return custom
      return json({ taskId: 'x', version: 6 })
    }
    if (method === 'POST' && url.startsWith('/api/care/enrollments/')) {
      const custom = server.post?.(url, body)
      if (custom) return custom
      return json({ enrollmentId: 'en-1' })
    }
    if (url.startsWith('/api/care/tasks?')) return (server.list ?? (() => json(listBody(server, tasks))))(url)
    const d = /^\/api\/care\/tasks\/([^/?]+)$/.exec(url)
    if (d) return (server.detail ?? ((id) => json(detail(id, id === 't-3' ? p3 : p2))))(d[1])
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
const clerk: Session = { ...nurse, userId: 'dev-clerk', roles: ['clerk'], permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'patient.basic.read'] }

function renderWorkspace(session: Session = nurse, openPatientId: string | null = null) {
  const patient = openPatientId ? ({ patientId: openPatientId, accessReason: null } as unknown as ComponentProps<typeof Workspace>['patient']) : null
  render(<Workspace session={session} patient={patient} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const openList = async () => {
  fireEvent.click(within(navigation()).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('table')
}
const click = (name: RegExp | string, scope?: HTMLElement) => fireEvent.click((scope ? within(scope) : screen).getByRole('button', { name }))
const openTask = async (name: RegExp) => {
  fireEvent.click(screen.getByRole('row', { name }))
  fireEvent.keyDown(screen.getByRole('row', { name }), { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
}
const posts = (calls: Call[], suffix = '') => calls.filter((c) => c.method === 'POST' && c.url.endsWith(suffix) && c.url !== '/api/care/extraction-runs' && !c.url.endsWith('/search'))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('K1：対応候補の一覧（12.4。REQ-803 の8・REQ-805、HZ-202）', () => {
  it('REQ-803-8：開くと抽出してから条件と一覧を読み、条件と限界の文を畳まずに出し、別の欄の件数は0件でも出す', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await openList()
    const order = calls.map((c) => `${c.method} ${c.url}`)
    expect(order.indexOf('POST /api/care/extraction-runs')).toBeLessThan(order.findIndex((u) => u.startsWith('GET /api/care/tasks?')))
    expect(screen.getByText(/最後の受診から42日以上たち/)).toBeTruthy()
    expect(screen.getByText(/予定の超過：使っていない/)).toBeTruthy()
    expect(screen.getByText(/他の診療科だけを受診している患者は拾えません/)).toBeTruthy()
    expect(screen.getByText(/台帳の要確認\s*0件/)).toBeTruthy()
    expect(screen.getByText(/閉じた後も残っている患者\s*0件/)).toBeTruthy()
  })

  it('CASE-02-S5：条件を2つとも使っていない（設定なし）と設定が読めない（failsafe）は、別の文で出し、「該当する患者はいません」にしない', async () => {
    const off = { ...conditions, conditions: conditions.conditions.map((c) => ({ ...c, inUse: false })) }
    fakeServer({ conditions: off, tasks: [] })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '継続管理（対応候補）' }))
    expect(await screen.findByText(/抽出の条件が設定されていないので、何も拾っていません/)).toBeTruthy()
    expect(screen.queryByText(/該当する患者はいません/)).toBeNull()
    cleanup()
    vi.unstubAllGlobals()
    const failsafe = { ...conditions, conditions: conditions.conditions.map((c) => ({ ...c, inUse: false, source: 'failsafe' })) }
    fakeServer({ conditions: failsafe, tasks: [] })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '継続管理（対応候補）' }))
    expect(await screen.findByText(/設定が読めないため、何も拾っていません/)).toBeTruthy()
    expect(screen.queryByText(/抽出の条件が設定されていないので/)).toBeNull()
  })

  it('12.11-8：連携元を読めなかった行は、最終受診日・最後の予定を「分かりません（連携元を読めません）」と出し、「受診なし」と同じにしない', async () => {
    fakeServer({ tasks: [row('t-2', unreadable('P-0002'), { lastVisitDate: null }), row('t-3', p3, { lastVisitDate: null })] })
    renderWorkspace()
    await openList()
    const unreadableRow = screen.getByRole('row', { name: /P-0002/ })
    expect(within(unreadableRow).getAllByText(/分かりません（連携元を読めません）/).length).toBeGreaterThanOrEqual(2)
    expect(within(unreadableRow).queryByText(/受診なし/)).toBeNull()
    expect(within(unreadableRow).queryByText(/予定なし/)).toBeNull()
    expect(within(screen.getByRole('row', { name: /P-0003/ })).getByText(/受診なし/)).toBeTruthy() // 読めて受診がないときは「受診なし」
  })

  it('REQ-805-6・ADR-0007：行に書き込みの操作を置かず、優先度・点数・順位の語を出さない。連携元で死亡の患者には状態の文を添える', async () => {
    fakeServer({ tasks: [row('t-2', patientView('P-0002', '架空　夏男', 'カクウ　ナツオ', { sourceState: 'deceased' }))] })
    renderWorkspace()
    await openList()
    const r = screen.getByRole('row', { name: /P-0002/ })
    expect(within(r).queryByRole('button', { name: /割り当て|閉じる|引き継ぐ|記録/ })).toBeNull()
    expect(within(r).getByText(/連携元で死亡/)).toBeTruthy()
    expect(screen.queryByText(/優先度|スコア|点数|順位|連絡を勧め/)).toBeNull()
  })

  it('HZ-007：絞り込みを替えた後に、前の絞り込みの読みの応答が遅れて届いても、その行を出さない', async () => {
    const slow = deferred<Response>()
    let first = true
    fakeServer({
      list: (url) => {
        if (url.includes('assignee=me')) return json(listBody({}, [row('t-3', p3, { assignee: { ...staffA, valid: true, isCurrentUser: true } })]))
        if (first) {
          first = false
          return json(listBody({}, [row('t-2', p2)]))
        }
        return slow.promise
      },
    })
    renderWorkspace()
    await openList()
    click('すべて') // 読み直しを頼む（応答は止めておく）
    click(/自分の作業/)
    await screen.findByRole('row', { name: /P-0003/ })
    slow.resolve(json(listBody({}, [row('t-2', p2)])))
    await new Promise((r) => setTimeout(r, 50))
    expect(screen.queryByRole('row', { name: /P-0002/ })).toBeNull()
  })

  it('REQ-802-4：台帳の要確認の行は氏名を出さず、台帳を終えられるのは care.enrollment.manage を持つ職員だけ（持たない職員には文で出す）', async () => {
    const toCheck = [{ enrollmentId: 'en-9', version: 2, patientKey: { system: 's', value: 'P-0009' }, state: 'deceased', stateText: '連携元で死亡', sinceDate: '2026-12-09', primaryStaff: staffA, openTasks: [] }]
    fakeServer({ toCheck, conditions: { ...conditions, enrollmentsToCheckCount: 1 } })
    renderWorkspace()
    await openList()
    const section = screen.getByRole('region', { name: /台帳の要確認/ })
    expect(within(section).getByText(/P-0009/)).toBeTruthy()
    expect(within(section).getByText(/連携元で死亡/)).toBeTruthy()
    expect(within(section).getByRole('button', { name: '登録を終える' })).toBeTruthy()
    cleanup()
    vi.unstubAllGlobals()
    fakeServer({ toCheck, conditions: { ...conditions, enrollmentsToCheckCount: 1 } })
    renderWorkspace(clerk)
    await openList()
    const clerkSection = screen.getByRole('region', { name: /台帳の要確認/ })
    expect(within(clerkSection).queryByRole('button', { name: '登録を終える' })).toBeNull()
    expect(within(clerkSection).getByText(/台帳の登録を終えるのは医師・看護師です/)).toBeTruthy()
  })

  it('K8：台帳の登録を終える。氏名がない注意の文、理由は既定なし、「その他」はメモ必須。送ると /enrollments/{id}/end に患者の鍵・版・理由を送る', async () => {
    const toCheck = [{ enrollmentId: 'en-9', version: 2, patientKey: { system: 's', value: 'P-0009' }, state: 'deceased', stateText: '連携元で死亡', sinceDate: '2026-12-09', primaryStaff: staffA, openTasks: [] }]
    const calls = fakeServer({ toCheck })
    renderWorkspace()
    await openList()
    click('登録を終える')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/氏名を出せない患者です。本体か連携元で患者IDを確かめてから終えてください/)).toBeTruthy()
    expect(within(dialog).getByText(/P-0009/)).toBeTruthy()
    const end = within(dialog).getByRole('button', { name: '登録を終える' })
    expect(end).toHaveProperty('disabled', true) // 理由に既定がない
    fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
    expect(end).toHaveProperty('disabled', false)
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    expect(end).toHaveProperty('disabled', true) // その他はメモが要る
    fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
    fireEvent.click(end)
    await waitFor(() => expect(posts(calls, '/end')).toHaveLength(1))
    expect(posts(calls, '/end')[0].url).toBe('/api/care/enrollments/en-9/end')
    expect(posts(calls, '/end')[0].body).toMatchObject({ patientKey: { value: 'P-0009' }, expectedVersion: 2, reason: 'deceased' })
  })
})

describe('K2：作業の詳細を開く（12.5。患者の取り違えの守り。HZ-006・HZ-007）', () => {
  it('HZ-007：作業 A の読みを止めて作業 B を開き、A の応答が後から届いても、K2 に A の患者を出さない', async () => {
    const slowA = deferred<Response>()
    fakeServer({ detail: (id) => (id === 't-2' ? slowA.promise : json(detail('t-3', p3))) })
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    expect(await screen.findByText(/作業を読み込んでいます/)).toBeTruthy()
    click('一覧に戻る')
    await openTask(/P-0003/)
    slowA.resolve(json(detail('t-2', p2)))
    await new Promise((r) => setTimeout(r, 50))
    const header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s夏雄/)).toBeTruthy()
    expect(within(header).queryByText(/架空\s夏男/)).toBeNull()
  })

  it('HZ-006：応答の作業の ID・患者の鍵が、頼んだものと違うときは中身を出さず、書き込みの操作を押せなくする', async () => {
    fakeServer({ detail: () => json(detail('t-3', p3)) }) // t-2 を頼んだのに t-3 が返る
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    expect(await screen.findByText(/作業の患者を確かめられませんでした。一覧に戻って開き直してください/)).toBeTruthy()
    expect(screen.queryByText(/架空\s夏雄/)).toBeNull()
    for (const name of [/自分に割り当てる/, /連絡を記録する/, /作業を閉じる/, /作業を取り消す/]) expect(screen.queryByRole('button', { name })).toBeNull()
    cleanup()
    vi.unstubAllGlobals()
    fakeServer({ detail: () => json(detail('t-2', p3)) }) // 作業の ID は同じだが、患者の鍵が一覧の行と違う
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    expect(await screen.findByText(/作業の患者を確かめられませんでした/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: /連絡を記録する/ })).toBeNull()
  })

  it('UI-3-7・12.2：K2 に入ると、開いていた本体の患者を閉じる（帯2は「患者を開いていません」）。「この作業の患者」に患者ID・氏名・カナ・生年月日・性別を出す', async () => {
    fakeServer()
    renderWorkspace(nurse, 'p-1')
    expect((await screen.findAllByText(/架空\s太郎/)).length).toBeGreaterThan(0) // 本体の患者（太郎）を開いている（帯2と画面Cの両方に出る）
    await openList()
    expect(within(screen.getByRole('region', { name: '開いている患者' })).getByText(/架空\s太郎/)).toBeTruthy() // 一覧は患者に結び付かない画面なので、閉じない（12.2）。#666：左の列の患者の組の見出しにも氏名が出るので、帯2の中で確かめる
    await openTask(/P-0002/)
    expect(screen.queryByText(/架空\s太郎/)).toBeNull() // 食い違う患者を並べない
    expect(screen.getByText('患者を開いていません')).toBeTruthy()
    const header = screen.getByRole('region', { name: 'この作業の患者' })
    for (const text of [/P-0002/, /架空\s夏男/, /カクウ\sナツオ/, /1975\/06\/15/, /男性/]) expect(within(header).getByText(text)).toBeTruthy()
  })

  it('12.11-8：連携元を読めない作業では、氏名・予定・電話番号を「分かりません」と出し、理由を文で添える。「受診なし」「予定なし」「電話番号なし」と書かない。連絡の記録はできる', async () => {
    fakeServer({ detail: (id) => json(detail(id, unreadable('P-0002'), { phone: null, lastVisitDate: null })) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.getByText(/連携元からこの患者を読めませんでした/)).toBeTruthy()
    expect(screen.getAllByText(/分かりません（連携元を読めません）/).length).toBeGreaterThanOrEqual(3)
    expect(screen.queryByText(/受診なし|予定なし|電話番号なし/)).toBeNull()
    expect(screen.getByRole('button', { name: /連絡を記録する/ })).toHaveProperty('disabled', false)
  })

  it('12.5：連携元での状態が「読める」以外の患者は、氏名の隣と電話番号の隣に同じ状態の文を出す。判断や勧めの文は足さない', async () => {
    fakeServer({ detail: (id) => json(detail(id, patientView('P-0002', '架空　夏男', 'カクウ　ナツオ', { sourceState: 'deceased' }))) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.getAllByText(/連携元で死亡/).length).toBeGreaterThanOrEqual(2)
    expect(screen.queryByText(/連絡しないでください|連絡を控え/)).toBeNull()
  })

  it('12.5：［自分に割り当てる］は担当なしのときだけ。担当（有効）がいる作業には出さず、［引き継ぐ］だけにする', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.getByRole('button', { name: '自分に割り当てる' })).toBeTruthy()
    cleanup()
    vi.unstubAllGlobals()
    fakeServer({ detail: (id) => json(detail(id, p2, { assignee: { ...staffB, valid: true, isCurrentUser: false } })) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.queryByRole('button', { name: '自分に割り当てる' })).toBeNull()
    expect(screen.getByRole('button', { name: /引き継ぐ/ })).toBeTruthy()
  })

  it('12.5：閉じた作業は、［誤記の印を付ける］以外の書き込みのボタンを出さない', async () => {
    const attempt = { attemptId: 'at-1', attemptedAt: '2026-12-10T05:05:00Z', method: 'phone', result: 'not_reached', note: null, recordedAt: '2026-12-10T05:06:00Z', recordedBy: staffA, retraction: null }
    fakeServer({ detail: (id) => json(detail(id, p2, { status: 'done', outcome: 'other', closedAt: '2026-12-11T00:00:00Z', closedBy: staffA, closeNote: '試験', contacts: [attempt] })) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.getByRole('button', { name: /誤記の印を付ける/ })).toBeTruthy()
    for (const name of [/自分に割り当てる/, /引き継ぐ/, /連絡を記録する/, /作業を閉じる/, /作業を取り消す/]) expect(screen.queryByRole('button', { name })).toBeNull()
  })
})

describe('K4・書き込みと患者の照合（12.6・12.8。HZ-006、REQ-204 の3、REQ-807）', () => {
  async function openK4() {
    const calls = fakeServer({ detail: (id) => json(detail(id, p2, { version: 9 })), tasks: [row('t-2', p2, { version: 3 })] })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/連絡を記録する/)
    const form = await screen.findByRole('group', { name: /架空\s夏男さん.*P-0002.*への連絡を記録する/ })
    return { calls, form }
  }

  it('REQ-807-4：結果には既定を置かず、選ぶまで［記録する］を押せない。「その他」はメモが空のうちは押せず、理由を文字で出す', async () => {
    const { form } = await openK4()
    const record = within(form).getByRole('button', { name: '記録する' })
    expect(within(form).getByRole('radio', { name: '電話' })).toHaveProperty('checked', true) // 方法は既定が電話
    for (const radio of within(form).getAllByRole('radio', { name: /つながった|つながらない|伝言を残した|番号が違う/ })) expect(radio).toHaveProperty('checked', false)
    expect(record).toHaveProperty('disabled', true)
    fireEvent.click(within(form).getByRole('radio', { name: 'その他', checked: false }))
    expect(record).toHaveProperty('disabled', true)
    expect(within(form).getByText(/メモ.*必須|メモを入れてください/)).toBeTruthy()
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    expect(record).toHaveProperty('disabled', false)
  })

  it('HZ-006：書き込みの本文の patientKey と expectedVersion は、いま K2 に描いている応答から取る（一覧の行の値を使わない）', async () => {
    const { calls, form } = await openK4()
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    click('記録する', form)
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(1))
    const body = posts(calls, '/contacts')[0].body!
    expect(body.patientKey).toMatchObject({ value: 'P-0002' })
    expect(body.expectedVersion ?? 9).toBe(9) // 一覧の行の版（3）ではない
    expect(body.method).toBe('phone')
    expect(body.result).toBe('not_reached')
    expect(typeof body.clientRequestId).toBe('string')
  })

  it('REQ-807：［記録する］を続けて2回押しても送るのは1回。通信が失敗した後の押し直しは同じ clientRequestId を使い、入力は残る', async () => {
    let fail = true
    const { calls, form } = await openK4()
    vi.mocked(fetch)
    ;(fetch as unknown as ReturnType<typeof vi.fn>).mockImplementation(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      calls.push({ method: init?.method ?? 'GET', url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null })
      if ((init?.method ?? 'GET') === 'POST' && url.endsWith('/contacts')) {
        if (fail) return new Response('', { status: 500 })
        return json({ attemptId: 'at-9' }, 201)
      }
      if (url === '/api/care/tasks/t-2') return json(detail('t-2', p2, { version: 9 }))
      return json(listBody({}, []))
    })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    const record = within(form).getByRole('button', { name: '記録する' })
    fireEvent.click(record)
    fireEvent.click(record)
    await screen.findByText(/記録できませんでした。入力は残っています/)
    expect(posts(calls, '/contacts')).toHaveLength(1)
    expect(within(form).getByRole('radio', { name: 'つながらない' })).toHaveProperty('checked', true)
    fail = false
    click('記録する', form)
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(2))
    const [first, second] = posts(calls, '/contacts')
    expect(second.body!.clientRequestId).toBe(first.body!.clientRequestId)
  })

  it('HZ-006：409 patient-mismatch の後は、書式を閉じて入力を捨て、同じ入力を作業の本当の患者へ送り直す道を作らない（clientRequestId も新しくなる）', async () => {
    const calls = fakeServer({
      detail: (id) => json(detail(id, p2, { version: 9 })),
      tasks: [row('t-2', p2)],
      post: (url) => (url.endsWith('/contacts') ? problem(409, 'patient-mismatch') : undefined),
    })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/連絡を記録する/)
    let form = await screen.findByRole('group', { name: /連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    fireEvent.change(within(form).getByRole('textbox', { name: /メモ/ }), { target: { value: '折り返しを依頼（試験）' } })
    click('記録する', form)
    expect(await screen.findByText(/画面の患者と作業の患者が一致しないため、記録しませんでした/)).toBeTruthy()
    await waitFor(() => expect(screen.queryByRole('group', { name: /連絡を記録する/ })).toBeNull()) // 書式は閉じた
    expect(posts(calls, '/contacts')).toHaveLength(1) // 自動の送り直しをしない
    click(/連絡を記録する/)
    form = await screen.findByRole('group', { name: /連絡を記録する/ })
    expect(within(form).getByRole('textbox', { name: /メモ/ })).toHaveProperty('value', '') // 入力は消えている
    for (const radio of within(form).getAllByRole('radio', { name: /つながらない/ })) expect(radio).toHaveProperty('checked', false)
  })

  it('12.8：409 version-conflict と task-closed では入力を残し、記録していないことと読み直したことを書く', async () => {
    const calls = fakeServer({
      detail: (id) => json(detail(id, p2, { version: 9 })),
      tasks: [row('t-2', p2)],
      post: (url) => (url.endsWith('/contacts') ? problem(409, 'version-conflict', { lastChange: { displayName: '試験 看護師B', changedAt: '2026-12-10T05:10:00Z', isCurrentUser: false } }) : undefined),
    })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/連絡を記録する/)
    const form = await screen.findByRole('group', { name: /連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながった' }))
    click('記録する', form)
    expect(await screen.findByText(/この作業は、開いた後に変わりました/)).toBeTruthy()
    expect(screen.getByText(/試験 看護師B/)).toBeTruthy() // 誰が変えたか
    expect(within(screen.getByRole('group', { name: /連絡を記録する/ })).getByRole('radio', { name: 'つながった' })).toHaveProperty('checked', true)
    expect(calls.filter((c) => c.method === 'GET' && c.url === '/api/care/tasks/t-2').length).toBeGreaterThanOrEqual(2) // 読み直した
  })

  it('12.8：表にない 4xx は「記録しませんでした」と必ず書き、一般の失敗の文に落とさない', async () => {
    fakeServer({ detail: (id) => json(detail(id, p2)), tasks: [row('t-2', p2)], post: (url) => (url.endsWith('/contacts') ? problem(418, 'something-new') : undefined) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/連絡を記録する/)
    const form = await screen.findByRole('group', { name: /連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながった' }))
    click('記録する', form)
    expect(await screen.findByText(/記録しませんでした/)).toBeTruthy()
  })
})

describe('K3・K6・K7：担当と閉じる（12.5〜12.7）', () => {
  it('12.6：［引き継ぐ］のダイアログに作業の患者と候補（氏名と職種）を出す。候補のログイン用の利用者IDは出さず、次の担当を選ぶまで押せない。メモ欄で Enter は送信にならない', async () => {
    const calls = fakeServer({
      detail: (id) => json(detail(id, p2, { assignee: { ...staffA, valid: true, isCurrentUser: true } })),
      candidates: [{ staffId: 'st-b', displayName: '試験 看護師B', roles: 'nurse', userId: 'dev-nurse-03' }],
    })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/引き継ぐ/)
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/P-0002/)).toBeTruthy()
    expect(within(dialog).getByText(/架空\s夏男/)).toBeTruthy()
    expect(within(dialog).getByText(/試験 看護師B/)).toBeTruthy()
    expect(dialog.textContent).not.toContain('dev-nurse-03')
    const go = within(dialog).getByRole('button', { name: '引き継ぐ' })
    expect(go).toHaveProperty('disabled', true)
    fireEvent.keyDown(within(dialog).getByRole('textbox'), { key: 'Enter' })
    expect(posts(calls, '/assignment')).toHaveLength(0)
  })

  async function openClose(overDetail: Record<string, unknown>, session: Session = nurse, post?: Server['post']) {
    const calls = fakeServer({ detail: (id) => json(detail(id, p2, overDetail)), tasks: [row('t-2', p2)], post })
    renderWorkspace(session)
    await openList()
    await openTask(/P-0002/)
    click('作業を閉じる')
    const dialog = await screen.findByRole('dialog')
    return { calls, dialog }
  }

  it('REQ-809-1・HZ-219：閉じ方に既定を置かず、選べない閉じ方は隠さず押せない形で理由を出す（連絡の記録がない／抽出でまだ確かめていない）', async () => {
    const { dialog } = await openClose({})
    expect(within(dialog).getByText(/架空\s夏男/)).toBeTruthy()
    const unreachable = within(dialog).getByRole('radio', { name: /連絡がつかない/ })
    const confirmed = within(dialog).getByRole('radio', { name: /受診を確かめた/ })
    expect(unreachable).toHaveProperty('disabled', true)
    expect(confirmed).toHaveProperty('disabled', true)
    expect(within(dialog).getByText('選べません：連絡の記録がありません。')).toBeTruthy()
    expect(within(dialog).getByText('選べません：この作業は、作った後の抽出でまだ確かめていません。一覧の［抽出し直す］の後に選べることがあります。')).toBeTruthy()
    for (const radio of within(dialog).getAllByRole('radio')) expect(radio).toHaveProperty('checked', false)
    expect(within(dialog).getByRole('button', { name: '作業を閉じる' })).toHaveProperty('disabled', true)
  })

  it('#561・HZ-219：「受診を確かめた」を選べるかは、印でなくサーバーの visitConfirmable で決める（目安が取り除かれただけなら印があっても選べず、受診が確かめられていれば条件に当たったままでも選べる）', async () => {
    const removed = await openClose({ matchState: 'no_longer_matching', visitConfirmable: false })
    expect(within(removed.dialog).getByRole('radio', { name: /受診を確かめた/ })).toHaveProperty('disabled', true)
    expect(within(removed.dialog).getByText(/^選べません：次回の目安が変わったか、取り除かれただけです。先の予約がなく、受診が戻ったことも確かめられていません。/)).toBeTruthy()
    expect(within(removed.dialog).queryByText(/作った後の抽出でまだ確かめていません/)).toBeNull()
    cleanup()
    const visited = await openClose({ matchState: 'matching', visitConfirmable: true })
    const confirmed = within(visited.dialog).getByRole('radio', { name: /受診を確かめた/ })
    expect(confirmed).toHaveProperty('disabled', false)
    fireEvent.click(confirmed)
    expect(confirmed).toHaveProperty('checked', true)
  })

  it('REQ-809-1：予約ありの候補は今日以後の予約済み・仮の予約だけで時刻を出し、候補が1つでも既定で選ばない', async () => {
    const appts = [
      { appointmentRef: 'ap-1', date: '2026-12-14', start: '2026-12-14T10:00:00+09:00', status: 'booked', cancelReason: null },
      { appointmentRef: 'ap-0', date: '2026-12-01', start: '2026-12-01T10:00:00+09:00', status: 'booked', cancelReason: null },
      { appointmentRef: 'ap-x', date: '2026-12-15', start: '2026-12-15T10:00:00+09:00', status: 'cancelled', cancelReason: '患者の都合' },
    ]
    const { dialog } = await openClose({ appointments: appts, serverToday: '2026-12-11' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /予約あり/ }))
    expect(within(dialog).getByRole('radio', { name: /2026\/12\/14.*10:00.*予約済み/ })).toHaveProperty('checked', false)
    expect(within(dialog).queryByRole('radio', { name: /2026\/12\/01/ })).toBeNull()
    expect(within(dialog).queryByRole('radio', { name: /2026\/12\/15/ })).toBeNull()
  })

  it('12.7：連携元を読めないときの予約の候補は「連携元を読めないため、予約の候補を出せません」。「予約がありません」と書かない', async () => {
    const { dialog } = await openClose({ patient: unreadable('P-0002'), phone: null })
    fireEvent.click(within(dialog).getByRole('radio', { name: /予約あり/ }))
    expect(within(dialog).getByText(/連携元を読めないため、予約の候補を出せません/)).toBeTruthy()
    expect(within(dialog).queryByText(/この患者の予約がありません/)).toBeNull()
  })

  it('REQ-809-1・12.7：他院へ移った＋台帳も終える。医師・看護師は既定なしで選び、「終える」を選ぶと閉じるのと同じ1つの要求に、いま描いている応答の enrollment.version を載せる。台帳だけの2回目の要求は送らない', async () => {
    const { calls, dialog } = await openClose({})
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    expect(within(dialog).getByRole('radio', { name: '終える' })).toHaveProperty('checked', false)
    expect(within(dialog).getByRole('radio', { name: '終えない' })).toHaveProperty('checked', false)
    expect(within(dialog).getByRole('button', { name: '作業を閉じる' })).toHaveProperty('disabled', true) // 台帳をどうするかを選ぶまで
    fireEvent.click(within(dialog).getByRole('radio', { name: '終える' }))
    expect(within(dialog).getByText(/対応済み（他院へ移った）・台帳の登録も終える/)).toBeTruthy() // 「閉じる内容」の行
    click('作業を閉じる', dialog)
    await waitFor(() => expect(posts(calls, '/close')).toHaveLength(1))
    expect(posts(calls, '/close')[0].body).toMatchObject({ patientKey: { value: 'P-0002' }, outcome: 'transferred', endEnrollment: { expectedVersion: 7 } })
    expect(calls.some((c) => c.url.includes('/enrollments/') && c.url.endsWith('/end'))).toBe(false)
  })

  it('REQ-809-1：care.enrollment.manage を持たない職員には、台帳を終える選択を出さず、医師・看護師に頼む文を出す。送る本文に endEnrollment を含めない', async () => {
    const { calls, dialog } = await openClose({}, clerk)
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    expect(within(dialog).queryByRole('radio', { name: '終える' })).toBeNull()
    expect(within(dialog).getByText(/台帳の登録を終えるのは医師・看護師です。終えるかは医師・看護師に頼んでください/)).toBeTruthy()
    click('作業を閉じる', dialog)
    await waitFor(() => expect(posts(calls, '/close')).toHaveLength(1))
    expect(posts(calls, '/close')[0].body).not.toHaveProperty('endEnrollment')
  })

  it('12.8：台帳の版が古い（enrollment-version-conflict）ときは、作業も台帳も変えていないと書き、入力を残して読み直す', async () => {
    const { dialog } = await openClose({}, nurse, (url) => (url.endsWith('/close') ? problem(409, 'enrollment-version-conflict') : undefined))
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    fireEvent.click(within(dialog).getByRole('radio', { name: '終える' }))
    click('作業を閉じる', dialog)
    expect(await screen.findByText(/作業も台帳も変えていません/)).toBeTruthy()
    expect(within(screen.getByRole('dialog')).getByRole('radio', { name: '終える' })).toHaveProperty('checked', true)
  })

  it('UI-5-4：重い操作のダイアログは、最初のフォーカスを実行のボタンに置かず、Enter だけでは実行しない。Esc で閉じて元のボタンにフォーカスを戻す', async () => {
    const { calls, dialog } = await openClose({})
    expect(dialog.contains(document.activeElement)).toBe(true)
    expect(document.activeElement).not.toBe(within(dialog).getByRole('button', { name: '作業を閉じる' }))
    fireEvent.keyDown(dialog, { key: 'Enter' })
    fireEvent.keyDown(dialog, { key: 'Enter' })
    expect(posts(calls, '/close')).toHaveLength(0)
    fireEvent.keyDown(dialog, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '作業を閉じる' }))
  })

  it('REQ-809-2・12.7：作業を取り消すダイアログに「対応が要らないという意味ではありません」と書き、理由は既定なし、「その他」はメモ必須', async () => {
    const calls = fakeServer({ detail: (id) => json(detail(id, p2)), tasks: [row('t-2', p2)] })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click('作業を取り消す')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/この患者に対応が要らない.*という意味ではありません/)).toBeTruthy()
    const go = within(dialog).getByRole('button', { name: '作業を取り消す' })
    expect(go).toHaveProperty('disabled', true)
    fireEvent.click(within(dialog).getByRole('radio', { name: /その他/ }))
    expect(go).toHaveProperty('disabled', true)
    expect(posts(calls, '/cancel')).toHaveLength(0)
  })
})

describe('誤記の印（12.7 の K5）', () => {
  it('UI-4-5：印の付いた連絡は、帯の文字（理由・印を付けた職員と日時）で示し、打ち消し線の要素を使わない', async () => {
    const attempt = {
      attemptId: 'at-1', attemptedAt: '2026-12-10T05:05:00Z', method: 'phone', result: 'reached', note: '試験のメモ', recordedAt: '2026-12-10T05:06:00Z', recordedBy: staffA,
      retraction: { reason: '別の患者に記録した', recordedAt: '2026-12-10T06:02:00Z', recordedBy: staffB },
    }
    fakeServer({ detail: (id) => json(detail(id, p2, { contacts: [attempt] })) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.getByText(/誤記の印あり/)).toBeTruthy()
    expect(screen.getByText(/別の患者に記録した/)).toBeTruthy()
    expect(screen.getByText(/試験のメモ/)).toBeTruthy() // 印の付いた記録も読める
    expect(document.querySelector('del, s, strike')).toBeNull()
  })

  it('K5：理由は必須（空白だけも不可）。印を付ける試みの中身を全部出す', async () => {
    const attempt = { attemptId: 'at-1', attemptedAt: '2026-12-10T05:05:00Z', method: 'phone', result: 'reached', note: '試験のメモ', recordedAt: '2026-12-10T05:06:00Z', recordedBy: staffA, retraction: null }
    const calls = fakeServer({ detail: (id) => json(detail(id, p2, { contacts: [attempt] })) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/誤記の印を付ける/)
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/試験のメモ/)).toBeTruthy()
    expect(within(dialog).getByText(/架空\s夏男/)).toBeTruthy()
    const go = within(dialog).getByRole('button', { name: '誤記の印を付ける' })
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '   ' } })
    expect(go).toHaveProperty('disabled', true)
    expect(posts(calls, '/retraction')).toHaveLength(0)
  })
})

// ---- PR #606 の実装前の確かめ（clinical-safety-reviewer）で足した試験 ----
// Testing Library は文字の空白をまとめて半角にするので、正規表現の空白は \s と書く（全角の空白を書くと当たらない）。

const p4 = patientView('P-0004', '架空　春子', 'カクウ　ハルコ')

describe('HZ-007：書き込みの後の遅れた応答（12.14 の3。GET と POST の両方）', () => {
  async function openAThenBWith(held: 'post' | 'reread') {
    const slow = deferred<Response>()
    let t2Reads = 0
    const calls = fakeServer({
      detail: (id) => {
        if (id === 't-3') return json(detail('t-3', p3))
        t2Reads += 1
        return held === 'reread' && t2Reads >= 2 ? slow.promise : json(detail('t-2', p2))
      },
      post: (url) => (held === 'post' && url.endsWith('/contacts') ? slow.promise : undefined),
    })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/連絡を記録する/)
    const form = await screen.findByRole('group', { name: /連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
    click('記録する', form)
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(1))
    if (held === 'reread') await waitFor(() => expect(t2Reads).toBeGreaterThanOrEqual(2))
    click('一覧に戻る')
    // 応答を待っている間は、記録できたか分からないので、離れる前に確かめる（#1386）。記録できた後の読み直しだけなら確かめない。
    if (held === 'post') {
      const asked = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
      expect(within(asked).getByText(/記録できたか分かっていません/)).toBeTruthy()
      click('入力を捨てて移る', asked)
    }
    await openTask(/P-0003/)
    return { slow }
  }

  it('HZ-007：［記録する］の POST の応答が止まっている間に作業 B を開き、A の応答が後から届いても、B の K2 に A の患者も A についての文も出さない', async () => {
    const { slow } = await openAThenBWith('post')
    slow.resolve(json({ attemptId: 'at-1' }, 201))
    await new Promise((r) => setTimeout(r, 50))
    const header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s夏雄/)).toBeTruthy()
    expect(within(header).queryByText(/架空\s夏男/)).toBeNull()
    expect(screen.queryByText(/連絡を記録しました/)).toBeNull()
    expect(screen.queryByText(/P-0002/)).toBeNull()
  })

  it('HZ-007：記録した後の GET /tasks/t-2 の読み直しが止まっている間に作業 B を開き、A の応答が後から届いても、B の K2 は B のまま', async () => {
    const { slow } = await openAThenBWith('reread')
    slow.resolve(json(detail('t-2', p2, { version: 6 })))
    await new Promise((r) => setTimeout(r, 50))
    const header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s夏雄/)).toBeTruthy()
    expect(within(header).queryByText(/架空\s夏男/)).toBeNull()
    expect(screen.queryByText(/連絡を記録しました/)).toBeNull()
    expect(screen.queryByText(/P-0002/)).toBeNull()
  })

  it('HZ-007：［作業を閉じる］の POST の 409 task-closed の応答が、B を開いた後に届いても、B の K2 に A の409の知らせを出さない', async () => {
    const slow = deferred<Response>()
    const calls = fakeServer({ post: (url) => (url.endsWith('/close') ? slow.promise : undefined) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click('作業を閉じる')
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    fireEvent.click(within(dialog).getByRole('radio', { name: '終えない' }))
    click('作業を閉じる', dialog)
    await waitFor(() => expect(posts(calls, '/close')).toHaveLength(1))
    click('一覧に戻る')
    await openTask(/P-0003/)
    slow.resolve(problem(409, 'task-closed'))
    await new Promise((r) => setTimeout(r, 50))
    expect(screen.queryByText(/この作業はすでに閉じています/)).toBeNull()
    const header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s夏雄/)).toBeTruthy()
    expect(within(header).queryByText(/架空\s夏男/)).toBeNull()
  })
})

describe('HZ-001・UI-3-10：同じ読みの患者の印（12.4・12.5・12.12）', () => {
  const three = () => fakeServer({ tasks: [row('t-2', p2), row('t-3', p3), row('t-4', p4)], detail: (id) => json(detail(id, id === 't-3' ? p3 : id === 't-4' ? p4 : p2)) })

  it('K1：同じ読みの2人（夏男・夏雄）の両方の行に「同じ読みの患者がいます」が文字で出て、読みの違う行（春子）には出ない', async () => {
    three()
    renderWorkspace()
    await openList()
    for (const name of [/P-0002/, /P-0003/]) expect(within(screen.getByRole('row', { name })).getByText(/同じ読みの患者がいます/)).toBeTruthy()
    expect(within(screen.getByRole('row', { name: /P-0004/ })).queryByText(/同じ読みの患者がいます/)).toBeNull()
  })

  it('K1 から開いた K2 の見出しにも印が出る（読みの違う作業では出ない）。K1 から開いたので「この開き方ではしていません」は出ない', async () => {
    three()
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    let header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/同じ読みの患者がいます/)).toBeTruthy()
    expect(screen.queryByText(/同じ読みの患者の確かめ：この開き方ではしていません/)).toBeNull()
    click('一覧に戻る')
    await openTask(/P-0004/)
    header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).queryByText(/同じ読みの患者がいます/)).toBeNull()
  })

  it('一覧に同じ読みの人が1人しかいない（もう1人は一覧に読めていない）ときは印を出さない。判定は読んだ一覧の中だけ', async () => {
    fakeServer({ tasks: [row('t-2', p2)] })
    renderWorkspace()
    await openList()
    expect(within(screen.getByRole('row', { name: /P-0002/ })).queryByText(/同じ読みの患者がいます/)).toBeNull()
  })
})

describe('HZ-006：作業の患者が替わったことの知らせ（12.5 の5、12.2・12.14 の2）', () => {
  it('UI-3-6：作業 A を開いた後に作業 B を開くと、role=status で「作業の患者が替わりました：（B の氏名）」が出る。最初に開いたときは出ない', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    expect(screen.queryByText(/作業の患者が替わりました/)).toBeNull()
    click('一覧に戻る')
    await openTask(/P-0003/)
    const notice = await screen.findByText(/作業の患者が替わりました：架空\s夏雄/)
    expect(notice.closest('[role="status"]')).toBeTruthy()
  })

  // 本体の患者の画面に保存していない入力を作り、左の列の［継続管理（対応候補）］を押すところで止める。
  // 入力は患者の画面の中にしかなく、K1 へ移ると消えるので、確かめは K1 へ移る時点で出る（12.2。PR #615 の画面設計担当の回答）。
  async function openMainWithUnsavedInput() {
    fakeServer()
    renderWorkspace(nurse, 'p-1')
    await screen.findByRole('heading', { name: /基本情報：架空\s太郎/ })
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県入力途中の住所' } })
    fireEvent.click(within(navigation()).getByRole('button', { name: '継続管理（対応候補）' }))
  }

  it('UI-3-8・12.2：保存していない入力があるまま K1 へ移ろうとすると、本体の患者の氏名で知らせ、［この画面に残る］なら患者の画面と入力が残り K1 に移らない', async () => {
    await openMainWithUnsavedInput()
    const dialog = await screen.findByRole('dialog')
    expect(dialog.textContent).toContain('保存していない入力があります')
    expect(dialog.textContent).toMatch(/架空\s太郎/)
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screen.getByRole('heading', { name: /基本情報：架空\s太郎/ })).toBeTruthy()
    expect(screen.getByDisplayValue('架空県入力途中の住所')).toBeTruthy()
    expect(screen.queryByRole('heading', { name: '継続管理 対応候補' })).toBeNull() // K1 に移っていない
    expect(screen.queryByText('患者を開いていません')).toBeNull()
  })

  it('UI-3-8：知らせで入力を捨てて移ると K1 が出て、本体の患者は閉じない（12.3）。続けて K2 に入ると知らせなしに本体の患者が閉じ、入力は引き継がれない', async () => {
    await openMainWithUnsavedInput()
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByRole('heading', { name: '継続管理 対応候補' })
    await screen.findByRole('row', { name: /P-0002/ })
    expect(screen.queryByText('患者を開いていません')).toBeNull() // K1 では閉じない
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toMatch(/架空\s太郎/) // 帯2は前の患者のまま
    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    await screen.findByRole('region', { name: 'この作業の患者' })
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText('患者を開いていません')).toBeTruthy()
    expect(screen.queryByDisplayValue('架空県入力途中の住所')).toBeNull()
  })

  it('UI-3-8：入力がなければ知らせを出さずに K2 に入り、本体の患者を閉じる', async () => {
    fakeServer()
    renderWorkspace(nurse, 'p-1')
    await screen.findByRole('heading', { name: /基本情報：架空\s太郎/ })
    await openList()
    await openTask(/P-0002/)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText('患者を開いていません')).toBeTruthy()
  })
})

describe('推奨の補強：版の比べ先・task-closed・patient-mismatch の入力破棄', () => {
  it('HZ-006：閉じる・割り当てる・取り消すの本文の expectedVersion は、いま K2 に描いている応答の版（5）で、一覧の行の版（3）ではない', async () => {
    const calls = fakeServer({ candidates: [{ staffId: 'st-b', displayName: '試験 看護師B', roles: 'nurse' }, { staffId: 'st-a', displayName: '試験 看護師A', roles: 'nurse', isCurrentUser: true }] })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/) // 行の版は 3、詳細の版は 5
    click('自分に割り当てる')
    await waitFor(() => expect(posts(calls, '/assignment')).toHaveLength(1))
    expect(posts(calls, '/assignment')[0].body!.expectedVersion).toBe(5)
    click('作業を閉じる')
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    fireEvent.click(within(dialog).getByRole('radio', { name: '終えない' }))
    click('作業を閉じる', dialog)
    await waitFor(() => expect(posts(calls, '/close')).toHaveLength(1))
    expect(posts(calls, '/close')[0].body!.expectedVersion).toBe(5)
  })

  it('12.8：409 task-closed では連絡の入力を残し、すでに閉じていることを書く', async () => {
    fakeServer({ post: (url) => (url.endsWith('/contacts') ? problem(409, 'task-closed') : undefined) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/連絡を記録する/)
    const form = await screen.findByRole('group', { name: /連絡を記録する/ })
    fireEvent.click(within(form).getByRole('radio', { name: 'つながった' }))
    click('記録する', form)
    expect(await screen.findByText(/この作業はすでに閉じています/)).toBeTruthy()
    expect(within(screen.getByRole('group', { name: /連絡を記録する/ })).getByRole('radio', { name: 'つながった' })).toHaveProperty('checked', true)
  })

  it('HZ-006：K6（作業を閉じる）で 409 patient-mismatch が返ると、ダイアログを閉じて選んだ閉じ方を捨てる。開き直すと何も選ばれていない', async () => {
    const calls = fakeServer({ post: (url) => (url.endsWith('/close') ? problem(409, 'patient-mismatch') : undefined) })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click('作業を閉じる')
    let dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('radio', { name: /他院へ移った/ }))
    fireEvent.click(within(dialog).getByRole('radio', { name: '終えない' }))
    click('作業を閉じる', dialog)
    expect(await screen.findByText(/画面の患者と作業の患者が一致しないため/)).toBeTruthy()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls, '/close')).toHaveLength(1)
    click('作業を閉じる')
    dialog = await screen.findByRole('dialog')
    for (const radio of within(dialog).getAllByRole('radio')) expect(radio).toHaveProperty('checked', false)
  })

  it('HZ-006：K3（引き継ぐ）で 409 patient-mismatch が返ると、ダイアログを閉じて選んだ担当とメモを捨てる', async () => {
    const calls = fakeServer({
      detail: (id) => json(detail(id, p2, { assignee: { ...staffA, valid: true, isCurrentUser: true } })),
      post: (url) => (url.endsWith('/assignment') ? problem(409, 'patient-mismatch') : undefined),
    })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    click(/引き継ぐ/)
    let dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('radio', { name: /試験 看護師B/ }))
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '引継ぎのメモ（試験）' } })
    click('引き継ぐ', dialog)
    expect(await screen.findByText(/画面の患者と作業の患者が一致しないため/)).toBeTruthy()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(calls.filter((c) => c.method === 'POST' && c.url.startsWith('/api/care/tasks/')).length).toBe(1)
    click(/引き継ぐ/)
    dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('textbox')).toHaveProperty('value', '')
  })

  it('HZ-006：409 patient-mismatch の後に開き直した書式で送り直すと、前とは別の clientRequestId になる', async () => {
    let first = true
    const calls = fakeServer({ post: (url) => { if (!url.endsWith('/contacts')) return undefined; if (first) { first = false; return problem(409, 'patient-mismatch') } return undefined } })
    renderWorkspace()
    await openList()
    await openTask(/P-0002/)
    for (let i = 0; i < 2; i += 1) {
      click(/連絡を記録する/)
      const form = await screen.findByRole('group', { name: /連絡を記録する/ })
      fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
      click('記録する', form)
      if (i === 0) {
        await screen.findByText(/画面の患者と作業の患者が一致しないため/)
        await waitFor(() => expect(screen.queryByRole('group', { name: /連絡を記録する/ })).toBeNull())
      }
    }
    await waitFor(() => expect(posts(calls, '/contacts')).toHaveLength(2))
    const [a, b] = posts(calls, '/contacts')
    expect(b.body!.clientRequestId).not.toBe(a.body!.clientRequestId)
  })
})
