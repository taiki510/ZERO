// #1302（患者の基本情報に「今日の受付」を出す。リスクA）の、受付を開く操作の実装前の受入テスト（TE-15・TE-28・TE-29）。実装より先に、実装者とは別に qa が書いた。
// 照らしたもの：docs/specs/patient-today-encounters.md（v0.4）7.4・9.2・10.1・11節。偽のサーバーは questionnaires/testkit.test.tsx（受付一覧・受付1件・記録・予診の読みを持つ）に、
// 患者の検索と、患者ごとの今日の受付・予約を足して使う。P1 架空 春子は本日の受付が2件（E1 09:55・E3 14:00）、P2 架空 栄子は1件（E2 10:20）。
// TE-28 の「読んだだけでは受付一覧の行が選ばれない」は、#1363（先に取り込む）が入るまで落ちる。
import { act, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { asClerk, asDoctor, asNurse, doctor, jst, nav, people, reply, serve, show, visits, type EncounterKey, type Json, type Server } from '../questionnaires/testkit.test'
import { Button } from '../ui'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const withMore = (who: Session, ...more: string[]) => ({ ...who, permissions: [...new Set([...who.permissions, ...more])] }) as Session
const measure = ['preinterview.record', 'preinterview.record.view', 'preinterview.record.height_weight', 'preinterview.record.height_weight.view']
const nurse = withMore(asNurse, ...measure, 'billing.operate.view')
const physician = withMore(asDoctor, ...measure, 'billing.operate.view')
const clerk = withMore(asClerk, 'billing.operate', 'billing.operate.view', 'prescription.print', 'prescription.print.view', 'patient.register', 'patient.register.view')
/** 医師と医事職員の両方を持つ職員。 */
const both = withMore(physician, ...clerk.permissions)

type PersonId = keyof typeof people

/** 患者の検索と、患者ごとの今日の受付（設計メモ4節の形）・予約（0件）を足す。cancelled に挙げた受付は「取消」で返す。 */
function withToday(server: Server, cancelled: readonly EncounterKey[] = []): Server {
  const rest = server.first
  server.first = (c) => {
    if (c.path === '/api/patients/search') return reply({ results: Object.values(people).filter((p) => Number(p.patientNumber) === Number(c.body.patientNumber)).map((p) => ({ ...p, hasSameKana: false, hasActiveIdentityLink: false })), truncated: false })
    const m = /^\/api\/patients\/(p-[123])\/(encounters\/today|appointments)$/.exec(c.path)
    if (m === null || c.method !== 'GET') return rest(c)
    if (m[2] === 'appointments') return reply({ serverToday: '2026-12-17', items: [] })
    const items = (Object.keys(visits) as EncounterKey[]).filter((e) => visits[e].patientId === m[1]).map((e): Json => ({
      encounterId: e, acceptedAt: jst(visits[e].time), department: { id: 'dep-1', code: '01', name: '糖尿病内科' }, attendingPhysician: doctor, visitKind: 'return',
      status: cancelled.includes(e) ? 'cancelled' : server.status, appointmentId: null,
    }))
    return reply({ patientId: m[1], serviceDate: '2026-12-17', items })
  }
  return server
}

const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
const flat = (e: Element | null | undefined) => (e?.textContent ?? '').replace(/\s/g, '')
const go = (name: string | RegExp) => fireEvent.click(nav().getByRole('button', { name }))
const card = () => screen.getByRole('region', { name: /^本日/ })
const table = () => within(card()).findByRole('table', { name: '本日の受付（受付時刻の順）' })
const rowIn = async (e: EncounterKey) => within(await table()).getByRole('row', { name: new RegExp(visits[e].time) })
const chosenRows = () => screen.queryAllByRole('row', { selected: true })
const listRow = (e: EncounterKey) => screen.findByRole('row', { name: new RegExp(visits[e].time) })

/** 受付一覧を通らずに、患者を探して開く（F2 と同じ画面）。 */
async function openBySearch(id: PersonId) {
  go(/患者を探す/)
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: people[id].patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(people[id].patientNumber.padStart(7, '0')) }), { key: 'Enter' })
  await screen.findByRole('heading', { level: 1, name: new RegExp(`基本情報：${people[id].name}`) })
  await settle()
}
async function toList() {
  go('受付一覧')
  const discard = screen.queryByRole('button', { name: '入力を捨てて移る' })
  if (discard !== null) fireEvent.click(discard)
  await listRow('e-1')
  await settle()
}

const screens = { 診察画面を開く: '診察', 予診を開く: '予診', 会計連携を開く: '会計連携' } as const
type Action = keyof typeof screens
const roles: [string, Session, Action][] = [
  ['医師', physician, '診察画面を開く'],
  ['看護師', nurse, '予診を開く'],
  ['医事職員', clerk, '会計連携を開く'],
  ['医師と医事職員の両方', both, '診察画面を開く'],
]
/** 開いた受付の画面（見出しの先頭の言葉）。 */
const screenName = () => waitFor(() => {
  const h = screen.getAllByRole('heading').map(flat).find((t) => /^(診察|予診|会計連携)/.test(t) && t.includes('対象'))
  if (h === undefined) throw new Error('受付の画面が開いていない')
  return h
})
/** その操作の後に送った要求が、この受付だけを指している。 */
function expectOnly(server: Server, from: number, e: EncounterKey) {
  const ids = server.calls.slice(from).flatMap((c) => /^\/api\/encounters\/(e-\d)/.exec(c.path)?.slice(1, 2) ?? [])
  expect(ids.length, '受付を指す要求がない').toBeGreaterThan(0)
  expect([...new Set(ids)], '押した行と別の受付を読んだ').toEqual([e])
}

function primaryClass(): string {
  const { container, unmount } = render(<Button variant="primary">見本</Button>)
  const c = (container.querySelector('button') as HTMLButtonElement).className
  unmount()
  return c
}

describe('#1302 TE-15・TE-29 今日の受付を開く（HZ-101・REQ-105。設計メモ 7.4・9.2）', () => {
  it.each(roles)('TE-29（%s）：行のボタンは職種の既定の1つと［受付一覧で見る］だけで、どれも主な操作の形でない。説明に行の時刻・診療科・状態が結ばれている。開く画面は受付一覧の Enter と同じ', async (_, who, action) => {
    const server = withToday(serve({}))
    show(who)
    await listRow('e-3')
    fireEvent.click(await listRow('e-3'))
    fireEvent.keyDown(await listRow('e-3'), { key: 'Enter' })
    const byEnter = (await screenName()).slice(0, 2)
    expect(byEnter).toBe(screens[action].slice(0, 2))

    await openBySearch('p-1')
    for (const e of ['e-1', 'e-3'] as const) {
      const buttons = within(await rowIn(e)).getAllByRole('button')
      expect(buttons.map((b) => b.textContent)).toEqual([action, '受付一覧で見る'])
      for (const b of buttons) {
        expect(b.className).not.toBe(primaryClass())
        const described = (b.getAttribute('aria-describedby') ?? '').split(' ').map((id) => flat(document.getElementById(id))).join('')
        for (const value of [visits[e].time, '糖尿病内科', '診察中']) expect(described).toContain(value)
      }
    }
    const from = server.calls.length
    fireEvent.click(within(await rowIn('e-3')).getByRole('button', { name: action }))
    expect((await screenName()).slice(0, 2)).toBe(byEnter)
    await settle()
    expectOnly(server, from, 'e-3')
  })

  it('TE-29：開ける画面のない職員には既定のボタンを出さず、取消の行にはどの操作も出さない', async () => {
    withToday(serve({}), ['e-1'])
    show(asClerk) // 会計連携の権限がない
    await openBySearch('p-1')
    expect(within(await rowIn('e-3')).getAllByRole('button').map((b) => b.textContent)).toEqual(['受付一覧で見る'])
    expect(within(await rowIn('e-1')).queryAllByRole('button')).toHaveLength(0)
    expect(flat(await rowIn('e-1'))).toContain('取消')
  })

  it.each(['e-1', 'e-3'] as const)('TE-15・HZ-101：同じ患者の受付が2件のとき、押した行の受付（%s）の画面が、開いている患者のまま開く。患者は開き直さず、開いただけでは状態を進めない', async (e) => {
    const server = withToday(serve({}))
    show(physician)
    await listRow('e-1')
    await openBySearch('p-1')
    await table()
    const from = server.calls.length
    fireEvent.click(within(await rowIn(e)).getByRole('button', { name: '診察画面を開く' }))
    const title = await screenName()
    expect(title).toContain(visits[e].number)
    expect(await screen.findByText(new RegExp(`${visits[e].time} 受付`))).toBeTruthy()
    await settle()
    expectOnly(server, from, e)
    expect(flat(screen.getByRole('region', { name: '開いている患者' }))).toContain('架空春子')
    expect(server.calls.slice(from).filter((c) => c.method === 'GET' && c.path === '/api/patients/p-1')).toHaveLength(0)
    expect(server.calls.slice(from).filter((c) => c.method !== 'GET').map((c) => c.path)).toEqual([])
  })

  it('TE-15・HZ-101：E1 の診察画面を開いた後に、基本情報から E3 を開くと、左の列の［診察］も E3 になり、E1 の画面が残らない', async () => {
    const server = withToday(serve({}))
    show(physician)
    await listRow('e-1')
    await openBySearch('p-1')
    fireEvent.click(within(await rowIn('e-1')).getByRole('button', { name: '診察画面を開く' }))
    await screen.findByText(/09:55 受付/)
    go('基本情報')
    fireEvent.click(within(await rowIn('e-3')).getByRole('button', { name: '診察画面を開く' }))
    await screen.findByText(/14:00 受付/)
    await settle()
    const from = server.calls.length
    go('基本情報')
    await table()
    go('診察')
    expect(await screen.findByText(/14:00 受付/)).toBeTruthy()
    expect(screen.queryByText(/09:55 受付/)).toBeNull()
    expect(server.calls.slice(from).filter((c) => c.path.startsWith('/api/encounters/e-1'))).toHaveLength(0)
  })

  it('TE-15・HZ-101：E1 の別の種類の画面（予診）を開いた後に、基本情報から E3 の診察画面を開くと、左の列に E1 の［予診］が残らない', async () => {
    const server = withToday(serve({}))
    show(physician)
    fireEvent.click(await listRow('e-1'))
    fireEvent.click(await screen.findByRole('button', { name: '予診を開く' }))
    expect((await screenName()).slice(0, 2)).toBe('予診')
    expect(nav().queryByRole('button', { name: /^予診/ })).toBeTruthy() // 消える前にあることも確かめる
    go('基本情報')
    fireEvent.click(within(await rowIn('e-3')).getByRole('button', { name: '診察画面を開く' }))
    await screen.findByText(/14:00 受付/)
    await settle()
    expect(nav().queryByRole('button', { name: /^診察/ })).toBeTruthy()
    // 予診の行き先が残るなら、E3 のものでなければならない
    const left = nav().queryByRole('button', { name: /^予診/ })
    if (left !== null) {
      const from = server.calls.length
      fireEvent.click(left)
      await settle()
      expect(server.calls.slice(from).filter((c) => c.path.startsWith('/api/encounters/e-1')), '別の受付（E1）の予診が「この受付」に残っている').toHaveLength(0)
      expect(await screenName()).toContain('14:00')
    }
  })

  it('TE-15：保存していない入力があれば確かめが出て、やめれば画面も入力もそのまま。捨てれば押した行の受付が開く', async () => {
    const server = withToday(serve({}))
    show(both)
    await listRow('e-1')
    await openBySearch('p-1')
    await table()
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    const phone = within(screen.getByRole('region', { name: '患者の情報' })).getByLabelText<HTMLInputElement>(/^電話番号/)
    fireEvent.change(phone, { target: { value: '000-0000-0001' } })
    const from = server.calls.length
    fireEvent.click(within(await rowIn('e-3')).getByRole('button', { name: '診察画面を開く' }))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('button', { name: '入力を捨てて移る' })).toBeTruthy()
    expect(server.calls.slice(from).filter((c) => c.path.startsWith('/api/encounters/'))).toHaveLength(0)
    fireEvent.click(within(dialog).getAllByRole('button').find((b) => b.textContent !== '入力を捨てて移る') as HTMLElement)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(phone.value).toBe('000-0000-0001')
    expect(screen.getByRole('heading', { level: 1, name: /基本情報：架空　春子/ })).toBeTruthy()

    fireEvent.click(within(await rowIn('e-3')).getByRole('button', { name: '診察画面を開く' }))
    fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
    expect(await screen.findByText(/14:00 受付/)).toBeTruthy()
    await settle()
    expectOnly(server, from, 'e-3')
  })
})

describe('#1302 TE-28 受付一覧の選んだ行：職員が開いた・選んだ受付だけ（設計メモ 9.2、#1363。HZ-101・HZ-108）', () => {
  it.each([['p-2', 1], ['p-1', 2]] as const)('TE-28：%s を開いて本日の受付が %i件 出ただけでは、受付一覧に戻っても、どの行も選ばれない', async (id, count) => {
    withToday(serve({}))
    show(nurse)
    await listRow('e-1')
    await openBySearch(id)
    expect(within(await table()).getAllByRole('row')).toHaveLength(count + 1)
    await toList()
    expect(chosenRows().map(flat)).toEqual([])
  })

  it('TE-28：2行目の受付を開いてから左の列で戻ると2行目の受付が、［受付一覧で見る］ではその受付が選ばれる', async () => {
    withToday(serve({}))
    show(nurse)
    await listRow('e-1')
    await openBySearch('p-1')
    fireEvent.click(within(await rowIn('e-3')).getByRole('button', { name: '予診を開く' }))
    await screenName()
    await toList()
    await listRow('e-3')
    expect(chosenRows()).toEqual([await listRow('e-3')])

    await openBySearch('p-1')
    fireEvent.click(within(await rowIn('e-1')).getByRole('button', { name: '受付一覧で見る' }))
    await screen.findByRole('heading', { name: '受付一覧' })
    await listRow('e-1')
    await settle()
    expect(chosenRows()).toEqual([await listRow('e-1')])
    // 選んだ後に、受付を開かずに別の患者を開いて戻ると、前の選択も残らない
    await openBySearch('p-2')
    await table()
    await toList()
    expect(chosenRows().map(flat)).toEqual([])
  })
})
