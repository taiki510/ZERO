// #1636 の A（リスクA。HZ-001・HZ-003）の実装前の受入テスト：画面H の2つ目のタブ「レセコンの患者番号の重なり」。実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 画面の設計：docs/specs/billing-link-m3-ui.md 15.5（確かめの表 15.8 の OA-V14）。API の応答の形：docs/specs/orca-adapter.md 4.4。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
type Row = { linkId: string; patientId: string; reason: string; group: number; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: string }
const row = (group: number, n: number, name: string, sex = 'female'): Row => ({ linkId: `l-${n}`, patientId: `p-${n}`, reason: 'same-number', group, patientNumber: String(n), name, nameKana: 'カサナリ　ハルコ', birthDate: '1955-03-14', age: 71, sex })
// 1組目は3人。組と患者の順は応答のまま（患者番号の順ではない）
const two = [row(1, 302, '架空　重子'), row(1, 301, '架空　重代'), row(1, 303, '架空　重郎', 'male'), row(2, 205, '架空　別子'), row(2, 204, '架空　別代')]
const answer = (items: Row[], groupCount: number, truncated = false) => () => json({ items, groupCount, truncated })
const path = '/api/billing/patient-link-reviews'

type Reply = () => Response | Promise<Response>
/** 重なりの一覧への答え（順に。最後の答えを繰り返す）。 */
function serve(...replies: Reply[]) {
  const reads: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input)
    reads.push(url)
    if (url === path) return replies[Math.min(reads.filter((u) => u === path).length, replies.length) - 1]()
    if (url.startsWith('/api/patients/identity-links')) return json({ items: [], total: 0 })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    return new Response('', { status: 404 })
  }))
  return () => reads.filter((u) => u === path).length
}

const base = ['patient.basic.read', 'patient.duplicate_flag.view', 'appointment.manage.view']
const session = (permissions: string[]): Session => ({ userId: 'dev-clerk', displayName: '架空 医事', roles: ['clerk'], permissions, idleTimeoutSeconds: 600 })
const clerk = session([...base, 'billing.operate.view'])

function open(who: Session = clerk, onForbidden: () => void = () => undefined) {
  const view = render(<Workspace session={who} patient={null} onUnauthorized={() => undefined} onForbidden={onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '同一人物の疑いの一覧' }))
  return view
}
const settle = () => act(async () => new Promise((r) => setTimeout(r, 50)))
const flat = (e: Element | null) => (e?.textContent ?? '').replace(/\s+/g, '')
const page = () => flat(screen.getByRole('main'))
const overlap = (count: string) => screen.findByRole('tab', { name: new RegExp(`^レセコンの患者番号の重なり\\s*（${count}）$`) })
const shown = () => screen.queryAllByRole('button').map((b) => flat(b)).filter((t) => /^0000\d{3}$/.test(t)).map(Number)

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1636 OA-V14（画面H の表と知らせ。HZ-001・HZ-003）：レセコンの患者番号の重なりの一覧', () => {
  it('OA-V14_2組：初めに開くのは今の一覧で、タブの件数は組の数。表は応答の順に患者を並べ、患者を見分ける5項目が出て、直し方は管理者に頼むと書く', async () => {
    const reads = serve(answer(two, 2))
    open()
    const tab = await overlap('2組')
    expect(screen.getByRole('tab', { name: /^同一人物の疑いの印/ }).getAttribute('aria-selected')).toBe('true')
    expect(shown()).toEqual([])
    fireEvent.click(tab)
    await waitFor(() => expect(shown()).toEqual([302, 301, 303, 205, 204]))
    const third = screen.getAllByRole('row').find((r) => flat(r).includes('重郎'))!
    for (const t of ['0000303', '架空重郎', 'カサナリハルコ', '1955', '71', '男']) expect(flat(third)).toContain(t)
    expect(page()).toContain('1組の患者は、レセコンの同じ患者番号に対応づけられています（先頭の0や、大文字・小文字だけが違う番号を含む）。')
    expect(page()).toContain('レセコンの画面で確かめて、管理者に知らせてください。付け替えは今の版ではできません。')
    await settle()
    expect(reads()).toBe(1) // 読むたびに監査が残るので、続けて読まない
  })

  it('OA-V14_患者IDを押すと、その行の患者を開く（組の別の患者でない）', async () => {
    serve(answer(two, 2))
    open()
    fireEvent.click(await overlap('2組'))
    await waitFor(() => expect(shown()).toHaveLength(5))
    fireEvent.click(screen.getByRole('button', { name: /0*301$/ }))
    await settle()
    const asked = vi.mocked(fetch).mock.calls.map(([u]) => String(u)).filter((u) => /^\/api\/patients\/p-/.test(u))
    expect(asked.length).toBeGreaterThan(0)
    expect(asked.every((u) => /^\/api\/patients\/p-301(\/|\?|$)/.test(u))).toBe(true)
  })

  it('OA-V14_0組：0組でもタブが出て、重なりがないことを言い切る', async () => {
    serve(answer([], 0))
    open()
    fireEvent.click(await overlap('0組'))
    await waitFor(() => expect(page()).toContain('レセコンの患者番号が重なっている患者はいません。'))
  })

  it('OA-V14_100組を超えた：まだほかにあることが、タブの名前と表の上の両方で分かる', async () => {
    serve(answer(two, 100, true))
    open()
    fireEvent.click(await overlap('100組以上'))
    await waitFor(() => expect(page()).toContain('重なりが多いため、はじめの100組だけを出しています。ほかにもあります。'))
  })

  it.each([
    ['500', () => new Response('<html></html>', { status: 500 })],
    ['形の違う 200', () => json({ items: [] })],
    ['応答なし', () => Promise.reject(new TypeError('Failed to fetch'))],
  ] as [string, Reply][])('OA-V14_読めない（%s）：「0組」「いません」と言わず、読み直せる', async (_name, reply) => {
    serve(reply, answer(two, 2))
    open()
    fireEvent.click(await overlap('件数を読み込めません'))
    await waitFor(() => expect(page()).toContain('重なりの一覧を読み込めませんでした。'))
    expect(page()).not.toContain('重なっている患者はいません')
    expect(page()).not.toContain('0組')
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await overlap('2組')
    await waitFor(() => expect(shown()).toHaveLength(5))
  })

  it('OA-V14_読み込み中：読み込んでいると出し、「いません」と言わない', async () => {
    serve(() => new Promise<Response>(() => undefined))
    open()
    fireEvent.click(await screen.findByRole('tab', { name: /^レセコンの患者番号の重なり/ }))
    await waitFor(() => expect(page()).toContain('重なりの一覧を読み込んでいます…'))
    expect(page()).not.toContain('重なっている患者はいません')
  })

  it('OA-V14_billing.operate.view のない職員には、タブを出さず、一覧も読まない', async () => {
    const reads = serve(answer(two, 2))
    open(session(base))
    await waitFor(() => expect(page()).toContain('同一人物の疑いの印が付いた患者はいません。'))
    await settle()
    expect(screen.queryAllByRole('tab')).toHaveLength(0)
    expect(reads()).toBe(0)
  })

  it('OA-V14_読み直しが 403：出ていた患者の行が消え、セッションを問い直す', async () => {
    const onForbidden = vi.fn()
    serve(answer(two, 2), () => json({ type: 'urn:zero:problem:forbidden', title: 'x', status: 403 }, 403))
    open(clerk, onForbidden)
    fireEvent.click(await overlap('2組'))
    await waitFor(() => expect(shown()).toHaveLength(5))
    expect(onForbidden).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
    await waitFor(() => expect(page()).not.toContain('架空重子'))
    expect(shown()).toEqual([])
  })

  it.each(['別の画面へ移った', 'ロックした'])('OA-V14_%s後に届いた一覧：患者の行を出さない', async (where) => {
    let arrive: (r: Response) => void = () => undefined
    const reads = serve(() => new Promise<Response>((r) => { arrive = r }))
    const view = open()
    await waitFor(() => expect(reads()).toBe(1))
    if (where === 'ロックした') view.unmount()
    else fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    await settle()
    await act(async () => arrive(answer(two, 2)()))
    await settle()
    expect(document.body.textContent).not.toContain('重子')
    expect(reads()).toBe(1)
  })
})
