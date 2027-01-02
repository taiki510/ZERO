// 作業の詳細（K2・K4）を器に載せ替えたとき（#825）に、実装で決めた振る舞いの試験（書き手は開発担当）。
// 画面の設計が決めた約束の試験は careFrame.acceptance.test.tsx（受入テスト）。ここは、その間を埋めるところだけ：
//  - 待つ間に別の窓を開いた・ボタンが消えた・書式が閉じたときの、窓とフォーカスの扱い（UI-7-6・UI-7-9、HZ-006）
//  - サーバーが未来の日時として断った後の、欄の誤りの消え方（UI-6-9）
// 架空の患者・職員だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: '試験の拒み', status }, status)
function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

const me = { staffId: 'st-a', displayName: '試験 看護師A' }
const other = { staffId: 'st-b', displayName: '試験 看護師B' }
const patient = {
  patientKey: { system: 'https://example.invalid/sid', value: 'P-0002' }, readable: true, unreadableReason: null, name: '架空　夏男', kana: 'カクウ　ナツオ', birthDate: '1975-06-15', age: 51, gender: 'male', sourceState: 'readable',
}
const task = (over: Json = {}): Json => ({
  taskId: 't-2', version: 5, kind: 'missed_visit_follow_up', status: 'open', patient, triggers: [{ text: '最後の受診（2026/10/29）から42日（42日以上の条件）' }],
  lastVisitDate: '2026-10-29', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null, matchState: null, matchStateText: null, createdAt: '2026-12-10T00:00:00Z',
  phone: '000-0000-0002', appointments: [], assignments: [], contacts: [], enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: me }, outcome: null, closedAt: null, closedBy: null, closeNote: null, ...over,
})

type Server = { detail?: () => Json; candidates?: () => Promise<Response> | Response; post?: (url: string) => Promise<Response> | Response }
function fakeServer(server: Server = {}) {
  const posts: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/care/conditions') return json({ sourceKind: 'fixture', conditions: [], limitations: [], enrollmentsToCheckCount: 0 })
    if (url === '/api/care/extraction-runs') return json({ runId: 'r-1', outcome: 'completed' })
    if (url === '/api/care/staff-candidates') return server.candidates?.() ?? json({ items: [{ ...me, roles: ['nurse'], isCurrentUser: true }, { ...other, roles: ['nurse'], isCurrentUser: false }] })
    if (init?.method === 'POST' && url.startsWith('/api/care/')) {
      posts.push(url)
      return server.post?.(url) ?? json({})
    }
    if (url.startsWith('/api/care/tasks?')) return json({ items: [task()], counts: { all: 1, unassigned: 1, mine: 0 }, stillMatchingAfterClose: [], enrollmentsToCheck: [], lastRun: { runAt: '2026-12-10T09:12:00+09:00' }, ranToday: true })
    if (url === '/api/care/tasks/t-2') return json(server.detail?.() ?? task())
    return new Response('', { status: 404 })
  }))
  return posts
}

const nurse: Session = {
  userId: 'dev-nurse-02', displayName: '試験 看護師A', roles: ['nurse'],
  permissions: ['care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'patient.basic.read'], idleTimeoutSeconds: 600, environment: null,
}
const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
const press = (name: string | RegExp, scope?: HTMLElement) => {
  const b = button(name, scope)
  b.focus()
  fireEvent.click(b)
}
const settled = () => act(async () => {
  await new Promise((r) => setTimeout(r, 30))
})
async function openTask(server: Server = {}) {
  const posts = fakeServer(server)
  render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onForbidden={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '継続管理（対応候補）' }))
  const row = await screen.findByRole('row', { name: /P-0002/ })
  fireEvent.keyDown(row, { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
  return posts
}
async function openContact(server: Server) {
  const posts = await openTask(server)
  press('連絡を記録する')
  const form = await screen.findByRole('group', { name: /への連絡を記録する/ })
  await settled()
  fireEvent.click(within(form).getByRole('radio', { name: 'つながらない' }))
  return { posts, form }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#825 K2：待つ間に画面が変わったときの、窓とフォーカス', () => {
  it('担当の候補を待つ間に［作業を閉じる］の窓を開いたら、届いた候補で窓を差し替えない（書きかけの閉じ方を失わない）', async () => {
    const held = deferred<Response>()
    await openTask({ candidates: () => held.promise })
    press('担当を決める')
    press('作業を閉じる')
    const dialog = await screen.findByRole('dialog', { name: /作業を閉じる/ })
    await act(async () => held.resolve(json({ items: [{ ...other, roles: ['nurse'], isCurrentUser: false }] })))
    await settled()
    expect(screen.getAllByRole('dialog')).toEqual([dialog])
  })

  it('［自分に割り当てる］が断られ、読み直しで（ほかの職員が担当になって）ボタンが消えたら、断られた知らせにフォーカスを置く', async () => {
    let taken = false
    await openTask({
      detail: () => task(taken ? { version: 6, assignee: { ...other, valid: true, isCurrentUser: false } } : {}),
      post: () => {
        taken = true
        return problem(409, 'version-conflict')
      },
    })
    press('自分に割り当てる')
    await waitFor(() => expect(screen.queryByRole('button', { name: '自分に割り当てる' })).toBeNull())
    await waitFor(() => expect(document.activeElement?.textContent).toContain('この作業は、開いた後に変わりました'))
    expect(document.activeElement?.querySelector('h1')).toBeNull()
  })

  it('［自分に割り当てる］が断られ、ボタンが残るなら、フォーカスはボタンに残る（知らせは出る）', async () => {
    await openTask({ post: () => json({}, 500) })
    press('自分に割り当てる')
    await screen.findByText(/記録できませんでした/)
    await settled()
    expect(document.activeElement).toBe(button('自分に割り当てる'))
  })
})

describe('#825 K4：送っている間と、断られた後', () => {
  it('送っている間も［記録する］は disabled にせず、フォーカスが残る。失敗の後も同じボタンにある', async () => {
    const held = deferred<Response>()
    const { posts, form } = await openContact({ post: () => held.promise })
    press('記録する', form)
    const sending = await within(form).findByRole('button', { name: '記録しています…' })
    expect(sending).toHaveProperty('disabled', false)
    expect(sending.getAttribute('aria-disabled')).toBe('true')
    fireEvent.click(sending)
    await act(async () => held.resolve(json({}, 500)))
    await screen.findByText(/記録できませんでした/)
    await settled()
    expect(posts).toHaveLength(1)
    expect(document.activeElement).toBe(button('記録する', form))
  })

  it('HZ-006：409 patient-mismatch で書式が閉じたら、フォーカスは食い違いの知らせに移る', async () => {
    const { form } = await openContact({ post: () => problem(409, 'patient-mismatch') })
    press('記録する', form)
    await waitFor(() => expect(screen.queryByRole('group', { name: /への連絡を記録する/ })).toBeNull())
    await waitFor(() => expect(document.activeElement?.textContent).toContain('画面の患者と作業の患者が一致しないため'))
    expect(document.activeElement?.querySelector('h1')).toBeNull()
  })

  it('サーバーが未来の日時として断った誤りは、欄に出て、時刻を直すと消える（③の知らせは次に送るまで残る）', async () => {
    const { form } = await openContact({ post: () => problem(422, 'attempted-at-in-future') })
    const date = within(form).getByLabelText(/試みた日/)
    press('記録する', form)
    await waitFor(() => expect(date.getAttribute('aria-invalid')).toBe('true'))
    const described = (date.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent)
    expect(described).toContain('未来の日時は入れられません。')
    fireEvent.change(within(form).getByLabelText(/時刻/), { target: { value: '00:00' } })
    expect(date.getAttribute('aria-invalid')).toBeNull()
    expect(screen.getAllByRole('alert').map((e) => e.textContent).join()).toContain('未来の日時は入れられません。')
  })
})
