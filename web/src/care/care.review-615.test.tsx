// 継続管理の画面（#556）の、PR #615 の画面の確認（画面設計担当）の必須の直しを確かめる試験。
//  - 必須2：K5〜K7 を実行して開いたボタンが消えたら、フォーカスを K2 の見出しに置く（UI-7-6）。
//  - 必須3：K3 の担当の候補は、自分を先頭に、職種ごとにまとめた1人1行の並び。
//  - 必須4：連携元が本体のときの患者IDは、帯2・患者を探す画面と同じ形（0000045）で出す。
//  - 必須5：［閉じた作業］を選んでいる間も、ほかの絞り込みの件数を出す。
// 必須1（K1 の表の折り返し）は見た目なので、ここでは class の付け方だけを確かめる。1366×768 で表が3行以上見えることは、ブラウザで撮って確かめる（PR #615 のコメント）。
// 架空の患者・職員だけを使う。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const ZERO_SYSTEM = 'https://zero-emr.invalid/fhir/sid/patient-number'
const staffA = { staffId: 'st-a', displayName: '試験 看護師A' }

function patientView(system: string, number: string, name: string) {
  return { patientKey: { system, value: number }, readable: true, unreadableReason: null, name, kana: 'カクウ　ナツオ', birthDate: '1975-06-15', gender: 'male', sourceState: 'readable' }
}

function row(id: string, patient: Record<string, unknown>) {
  return {
    taskId: id, version: 3, kind: 'missed_visit_follow_up', status: 'open', patient,
    triggers: [{ text: '最後の受診（2026/10/29）から42日（42日以上の条件）' }],
    lastVisitDate: '2026-10-29', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null,
    matchState: 'no_longer_matching', matchStateText: '条件に当たらなくなった（先の予定か受診がある）。確かめて閉じてください', createdAt: '2026-12-10T00:00:00Z',
  }
}
function detail(id: string, patient: Record<string, unknown>, status: 'open' | 'cancelled') {
  return {
    ...row(id, patient), status, version: status === 'open' ? 5 : 6, phone: '000-0000-0002', appointments: [], assignments: [], contacts: [],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staffA },
    outcome: null, cancelReason: status === 'open' ? null : 'duplicate',
    closedAt: status === 'open' ? null : '2026-12-11T01:00:00Z', closedBy: status === 'open' ? null : staffA, closeNote: null,
  }
}

function fakeServer(options: { system?: string; candidates?: unknown[] } = {}) {
  const patient = patientView(options.system ?? ZERO_SYSTEM, '45', '架空　夏男')
  let status: 'open' | 'cancelled' = 'open'
  const counts = { all: 3, unassigned: 2, mine: 1 }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/care/conditions') return json({ sourceKind: 'zero', conditions: [{ kind: 'since_last_visit', text: '最終受診からの期間', inUse: true, source: 'stored' }], limitations: [], enrollmentsToCheckCount: 0 })
    if (url === '/api/care/extraction-runs' && method === 'POST') return json({ runId: 'r-1', outcome: 'completed' })
    if (url === '/api/care/staff-candidates') return json({ items: options.candidates ?? [] })
    if (method === 'POST' && url === '/api/care/tasks/t-1/cancel') {
      status = 'cancelled'
      return json({ taskId: 't-1', version: 6 })
    }
    if (url.startsWith('/api/care/tasks?state=closed')) return json({ items: [], enrollmentsToCheck: [], stillMatchingAfterClose: [], counts })
    if (url.startsWith('/api/care/tasks?')) return json({ items: [row('t-1', patient)], enrollmentsToCheck: [], stillMatchingAfterClose: [], counts })
    if (url === '/api/care/tasks/t-1') return json(detail('t-1', patient, status))
    return new Response('', { status: 404 })
  }))
}

const nurse: Session = {
  userId: 'dev-nurse-02',
  displayName: '試験 看護師A',
  roles: ['nurse'],
  permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'patient.basic.read'],
  idleTimeoutSeconds: 600,
}

function renderWorkspace() {
  render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
const openList = async () => {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  await screen.findByRole('table')
}
const openTask = async () => {
  const r = screen.getByRole('row', { name: /架空　夏男/ })
  fireEvent.click(r)
  fireEvent.keyDown(r, { key: 'Enter' })
  return screen.findByRole('region', { name: 'この作業の患者' })
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('PR #615 の画面の確認の必須', () => {
  it('必須4：連携元が本体の患者IDは、K1 と K2 で 0000045 の形で出す（帯2・患者を探す画面と同じ形）', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    const r = screen.getByRole('row', { name: /架空　夏男/ })
    expect(within(r).getByText('0000045')).toBeTruthy()
    const header = await openTask()
    expect(within(header).getByText('0000045')).toBeTruthy()
    expect(within(header).queryByText('45')).toBeNull()
  })

  it('必須4：本体でない連携元の鍵は、値のまま出す（形を推し量らない）', async () => {
    fakeServer({ system: 'https://example.invalid/sid' })
    renderWorkspace()
    await openList()
    const r = screen.getByRole('row', { name: /架空　夏男/ })
    expect(within(r).getByText('45')).toBeTruthy()
    expect(within(r).queryByText('0000045')).toBeNull()
  })

  it('必須1：K1 の表は、患者の列に最小の幅の class を付け、長い印の文の列は折り返させる（列の番号で折り返しを止めない）', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    const cells = within(screen.getByRole('row', { name: /架空　夏男/ })).getAllByRole('cell')
    expect(cells[0].classList.contains('care-col-patient')).toBe(true)
    expect(cells[6].textContent).toContain('条件に当たらなくなった')
    expect(cells[6].classList.contains('care-nowrap')).toBe(false)
    const patientPieces = Array.from(cells[0].querySelectorAll('.care-nowrap')).map((e) => e.textContent ?? '')
    expect(patientPieces.some((t) => t.startsWith('患者ID'))).toBe(true)
    // カナ・生年月日・性別も、それぞれの途中では折れない（「男／性」と折らない。2回目の必須1）
    expect(patientPieces).toContain('カクウ　ナツオ')
    expect(patientPieces).toContain('男性')
    expect(patientPieces.some((t) => t.startsWith('1975/06/15'))).toBe(true)
  })

  it('必須1（2回目）：拾った理由の列に最小の幅の class を付け、括弧書きの前では折れてよく、括弧の中では折れない（「42日以／上の条件」と折らない）', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    const cells = within(screen.getByRole('row', { name: /架空　夏男/ })).getAllByRole('cell')
    expect(cells[1].classList.contains('care-col-reason')).toBe(true)
    expect(cells[1].classList.contains('care-nowrap')).toBe(false)
    expect(cells[1].textContent).toBe('受診中断最後の受診（2026/10/29）から42日（42日以上の条件）')
    const unbroken = Array.from(cells[1].querySelectorAll('.care-nowrap')).map((e) => e.textContent)
    expect(unbroken).toEqual(['（2026/10/29）', '（42日以上の条件）'])
    // 最後の予定がないときの「予定なし（400日以内）」も、括弧の前でだけ折れてよい
    expect(cells[3].classList.contains('care-nowrap')).toBe(false)
    expect(cells[3].querySelector('.care-nowrap')?.textContent).toBe('（400日以内）')
    // 抽出の後の印の長い文も、括弧書きの中では折れない
    expect(cells[6].classList.contains('care-col-mark')).toBe(true)
    expect(cells[6].querySelector('.care-nowrap')?.textContent).toBe('（先の予定か受診がある）')
  })

  it('必須5：［閉じた作業］を選んでいる間も、担当なし・自分の作業・すべての件数を出す', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('button', { name: '閉じた作業' }))
    await screen.findByText(/閉じた作業はありません/)
    const filters = screen.getByRole('group', { name: '絞り込み' })
    expect(within(filters).getByText('2件')).toBeTruthy()
    expect(within(filters).getByText('1件')).toBeTruthy()
    expect(within(filters).getByText('3件')).toBeTruthy()
  })

  it('必須3：K3 の担当の候補は、自分を先頭に、職種の順（医師・看護師・管理栄養士・医事職員）に1人1行で並べる', async () => {
    fakeServer({
      candidates: [
        { staffId: 'st-c', displayName: '試験 事務C', roles: ['clerk'], isCurrentUser: false },
        { staffId: 'st-n', displayName: '試験 看護師B', roles: ['nurse'], isCurrentUser: false },
        { staffId: 'st-a', displayName: '試験 看護師A', roles: ['nurse'], isCurrentUser: true },
        { staffId: 'st-d', displayName: '試験 医師D', roles: ['physician'], isCurrentUser: false },
      ],
    })
    renderWorkspace()
    await openList()
    await openTask()
    fireEvent.click(await screen.findByRole('button', { name: /担当を決める/ }))
    const dialog = await screen.findByRole('dialog')
    const radios = await within(dialog).findAllByRole('radio')
    const names = radios.map((r) => r.closest('label')?.textContent ?? '')
    expect(names.map((n) => n.replace(/（.*$/, ''))).toEqual(['自分', '試験 医師D', '試験 看護師B', '試験 事務C'])
    for (const r of radios) expect(r.closest('label')?.classList.contains('care-candidate')).toBe(true)
  })

  it('必須2：K7 で取り消した後、開いたボタンが消えたら、フォーカスを K2 の見出しに置く（ページの先頭に落とさない。UI-7-6）', async () => {
    fakeServer()
    renderWorkspace()
    await openList()
    await openTask()
    fireEvent.click(screen.getByRole('button', { name: '作業を取り消す' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('radio', { name: '重複' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '作業を取り消す' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(screen.queryByRole('button', { name: '作業を取り消す' })).toBeNull())
    await waitFor(() => expect(document.activeElement?.tagName).toBe('H1'))
    expect(document.activeElement?.textContent).toContain('受診中断の対応')
  })
})
