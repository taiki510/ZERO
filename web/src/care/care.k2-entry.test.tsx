// 継続管理の画面（#556）の、実装のPRで足した試験。受入テスト（care.test.tsx）の実装前の確かめ（PR #606、臨床安全）で
// 「実装のPRで見る」とされた点を確かめる：
//  - UI-3-8 の知らせで［この画面に残る］を選ぶと、本体の患者と入力が残り K2 に入らない。行の click と Enter を続けても知らせは1つ。
//  - K2 を表の行以外から開く道（台帳の要確認の［受診中断の作業を開く］、閉じた後も当たり続けている患者の［閉じた作業を開く］）では、
//    同じ読みの患者の確かめをしていないことを書き、「同じ読みの患者がいます」も「いない」と読める表示も出さない（HZ-001、UI-6-10）。
//  - ［自分に割り当てる］の本文の expectedVersion は K2 に描いている応答の版（HZ-006）。
//  - 遅れた応答（HZ-007）：A の最初の読みが、一覧に戻って B を開いた後に届いても、次に開く作業の「患者が替わりました」の知らせを狂わせない。
// 架空の患者だけを使う。
import type { ComponentProps } from 'react'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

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

function patientView(number: string, name: string, kana: string) {
  return {
    patientKey: { system: 'https://example.invalid/sid', value: number },
    readable: true,
    unreadableReason: null,
    name,
    kana,
    birthDate: '1975-06-15',
    gender: 'male',
    sourceState: 'readable',
  }
}
const p2 = patientView('P-0002', '架空　夏男', 'カクウ　ナツオ')
const p3 = patientView('P-0003', '架空　夏雄', 'カクウ　ナツオ')
const p4 = patientView('P-0004', '架空　春子', 'カクウ　ハルコ')
const byTask: Record<string, ReturnType<typeof patientView>> = { 't-2': p2, 't-3': p3, 't-4': p4 }

function row(id: string, patient: Record<string, unknown>) {
  return {
    taskId: id, version: 3, kind: 'missed_visit_follow_up', status: 'open', patient,
    triggers: [{ text: '最後の受診（2026/10/29）から42日（42日以上の条件）' }],
    lastVisitDate: '2026-10-29', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null,
    matchState: null, matchStateText: null, createdAt: '2026-12-10T00:00:00Z',
  }
}
function detail(id: string, patient: Record<string, unknown>) {
  return {
    ...row(id, patient), version: 5, phone: '000-0000-0002', appointments: [], assignments: [], contacts: [],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staffA }, outcome: null, closedAt: null, closedBy: null, closeNote: null,
  }
}

const conditions = {
  sourceKind: 'fixture',
  conditions: [{ kind: 'since_last_visit', text: '最終受診からの期間：最後の受診から42日以上たち、先の予定がない（使っている）', inUse: true, source: 'stored' }],
  limitations: [],
  enrollmentsToCheckCount: 1,
}

const mainPatient = {
  patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: { staffId: 's-1', displayName: '架空 事務' } },
  postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: { staffId: 's-1', displayName: '架空 事務' },
  identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }

function fakeServer(over: { detail?: (id: string) => Response | Promise<Response>; candidates?: unknown[] } = {}) {
  const calls: Call[] = []
  // 同じ読みの2人（P-0002・P-0003）が表にいる。台帳の要確認には P-0003 の開いた作業、閉じた後も当たり続けている患者には P-0002 の閉じた作業がある。
  const list = {
    items: [row('t-2', p2), row('t-3', p3), row('t-4', p4)],
    enrollmentsToCheck: [{ enrollmentId: 'en-3', version: 2, patientKey: p3.patientKey, state: 'deceased', stateText: '連携元で死亡', sinceDate: '2026-12-09', primaryStaff: staffA, openTasks: [{ taskId: 't-3', kind: 'missed_visit_follow_up' }] }],
    stillMatchingAfterClose: [{ enrollmentId: 'en-2', patientKey: p2.patientKey, patient: p2, kind: 'missed_visit_follow_up', closedTaskId: 't-2', closedStatus: 'done', closedOutcome: 'other', closedAt: '2026-12-01T00:00:00Z', text: '最後の受診から42日以上' }],
    lastRun: { runAt: '2026-12-10T09:12:00+09:00' },
    ranToday: true,
  }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(mainPatient)
    if (url === '/api/care/conditions') return json(conditions)
    if (url === '/api/care/extraction-runs' && method === 'POST') return json({ runId: 'r-1', outcome: 'completed' })
    if (url === '/api/care/staff-candidates') return json({ items: over.candidates ?? [] })
    if (method === 'POST' && url.startsWith('/api/care/tasks/')) return json({ taskId: 'x', version: 6 })
    if (url.startsWith('/api/care/tasks?')) return json(list)
    const d = /^\/api\/care\/tasks\/([^/?]+)$/.exec(url)
    if (d) return (over.detail ?? ((id) => json(detail(id, byTask[id]))))(d[1])
    return new Response('', { status: 404 })
  }))
  return calls
}

const nurse: Session = {
  userId: 'dev-nurse-02',
  displayName: '試験 看護師A',
  roles: ['nurse'],
  permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'patient.basic.read'],
  idleTimeoutSeconds: 600, environment: null,
}
/** 本体の患者の住所を変えられる職員（UI-3-8 の「保存していない入力」を作るため）。 */
const nurseWithRegister: Session = { ...nurse, permissions: [...nurse.permissions, 'patient.register'] }

function renderWorkspace(session: Session = nurse, openPatientId: string | null = null) {
  const patient = openPatientId ? ({ patientId: openPatientId, accessReason: null } as unknown as ComponentProps<typeof Workspace>['patient']) : null
  render(<Workspace session={session} patient={patient} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
const openList = async () => {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('table')
}
const openRow = async (name: RegExp) => {
  fireEvent.click(screen.getByRole('row', { name }))
  fireEvent.keyDown(screen.getByRole('row', { name }), { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
}
const settle = () => new Promise((r) => setTimeout(r, 0))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('12.2・UI-3-8：本体の患者に保存していない入力があるときの、K1・K2 への移り方', () => {
  // 本体の患者の入力は患者の画面の中にあるので、K1 へ移る時点で、ほかの行き先と同じ共通の知らせが出る（12.2：K1 は本体の患者を閉じない）。
  async function dirtyThenGoToCare() {
    fakeServer()
    renderWorkspace(nurseWithRegister, 'p-1')
    await screen.findByRole('heading', { name: /基本情報：架空\s太郎/ })
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県入力途中の住所' } })
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
    const dialog = await screen.findByRole('dialog')
    expect(dialog.textContent).toContain('保存していない入力があります')
    expect(dialog.textContent).toMatch(/架空\s太郎/)
    return dialog
  }
  const banner = () => screen.getByRole('region', { name: '開いている患者' })

  it('UI-3-8：［この画面に残る］を選ぶと K1 に移らず、本体の患者と入れかけの入力が残る', async () => {
    const dialog = await dirtyThenGoToCare()
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await settle()
    expect(screen.queryByText(/抽出の条件/)).toBeNull()
    expect(screen.queryByRole('region', { name: 'この作業の患者' })).toBeNull()
    expect(banner().textContent).toMatch(/架空\s太郎/)
    expect((screen.getByLabelText('住所') as HTMLInputElement).value).toBe('架空県入力途中の住所')
  })

  it('12.2：［入力を捨てて移る］で K1 に移っても本体の患者は閉じない。行の click と Enter を続けて K2 に入ると、知らせを出さずに本体の患者を閉じ、入力は残らない', async () => {
    const dialog = await dirtyThenGoToCare()
    fireEvent.click(within(dialog).getByRole('button', { name: /入力を捨てて/ }))
    await screen.findByRole('table')
    expect(banner().textContent).toMatch(/架空\s太郎/)
    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    const header = await screen.findByRole('region', { name: 'この作業の患者' })
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(within(header).getByText(/架空\s夏男/)).toBeTruthy()
    expect(banner().textContent).toContain('患者を開いていません')
    expect(screen.queryByDisplayValue('架空県入力途中の住所')).toBeNull()
  })
})

describe('HZ-001・UI-6-10：表の行以外から開いた K2 では、同じ読みの確かめをしていないことを書く', () => {
  it('台帳の要確認の［受診中断の作業を開く］で開いた K2（同じ読みの P-0003）：「この開き方ではしていません」を出し、「同じ読みの患者がいます」も「いない」と読める文も出さない', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('button', { name: '受診中断の作業を開く' }))
    const header = await screen.findByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s夏雄/)).toBeTruthy()
    expect(within(header).getByText('同じ読みの患者の確かめ：この開き方ではしていません')).toBeTruthy()
    expect(within(header).queryByText(/同じ読みの患者がいます/)).toBeNull()
    expect(screen.queryByText(/同じ読みの患者はいません|同じ読みの患者なし/)).toBeNull()
  })

  it('閉じた後も当たり続けている患者の［閉じた作業を開く］で開いた K2（同じ読みの P-0002）：同じく確かめていないことを書く', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('button', { name: '閉じた作業を開く' }))
    const header = await screen.findByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s夏男/)).toBeTruthy()
    expect(within(header).getByText('同じ読みの患者の確かめ：この開き方ではしていません')).toBeTruthy()
    expect(within(header).queryByText(/同じ読みの患者がいます/)).toBeNull()
    expect(screen.queryByText(/同じ読みの患者はいません|同じ読みの患者なし/)).toBeNull()
  })
})

describe('HZ-006・HZ-007：版の比べ先と遅れた応答', () => {
  it('HZ-006：［自分に割り当てる］の本文の expectedVersion は K2 に描いている応答の版（5）で、一覧の行の版（3）ではない', async () => {
    const calls = fakeServer({ candidates: [{ staffId: 'st-a', displayName: '試験 看護師A', roles: 'nurse', isCurrentUser: true }] })
    renderWorkspace()
    await openList()
    await openRow(/P-0002/)
    fireEvent.click(screen.getByRole('button', { name: '自分に割り当てる' }))
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST' && c.url.endsWith('/assignment'))).toHaveLength(1))
    const sent = calls.find((c) => c.method === 'POST' && c.url.endsWith('/assignment'))!
    expect(sent.body!.expectedVersion).toBe(5)
    expect(sent.body!.toStaffId).toBe('st-a')
  })

  it('HZ-007：A（P-0002）の最初の読みが止まっている間に一覧に戻り B（P-0004）を開き、A の応答が後から届いても、前に見た作業の患者は B のまま（B を開き直しても「替わりました」を出さない）', async () => {
    const slowA = deferred<Response>()
    let aReads = 0
    fakeServer({
      detail: (id) => {
        if (id === 't-2' && (aReads += 1) === 1) return slowA.promise
        return json(detail(id, byTask[id]))
      },
    })
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('row', { name: /P-0002/ }))
    fireEvent.keyDown(screen.getByRole('row', { name: /P-0002/ }), { key: 'Enter' })
    await waitFor(() => expect(aReads).toBe(1))
    fireEvent.click(await screen.findByRole('button', { name: '一覧に戻る' }))
    await screen.findByRole('table')
    await openRow(/P-0004/)
    slowA.resolve(json(detail('t-2', p2)))
    await settle()
    await settle()
    let header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s春子/)).toBeTruthy()
    expect(screen.queryByText(/P-0002/)).toBeNull()
    expect(screen.queryByText(/作業の患者が替わりました/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '一覧に戻る' }))
    await screen.findByRole('table')
    await openRow(/P-0004/)
    await settle()
    header = screen.getByRole('region', { name: 'この作業の患者' })
    expect(within(header).getByText(/架空\s春子/)).toBeTruthy()
    expect(screen.queryByText(/作業の患者が替わりました/)).toBeNull()
  })
})
