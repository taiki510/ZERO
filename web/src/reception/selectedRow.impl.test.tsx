// #1363 の実装者の試験：受付一覧の選んだ行（HZ-015）のうち、実装前の受入テスト（selectedRow.acceptance.test.tsx）にない場面。
// 自動の読み直しで選んだ受付が消えた場合と、同じ患者のまま別の受付の画面へ移ってから戻った場合は、#1376 の臨床安全の推奨1・2。
import { act, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { asClerk, asNurse, doctor, jst, nav, reply, serve, show, visits, type EncounterKey, type Json, type Server } from '../questionnaires/testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => vi.useRealTimers())

const nothingChosen = '受付を選んでいません。一覧の行を選んでください。'
const chosenIsGone = '選んだ受付は一覧にありません。一覧の行を選んでください。'
const nurse: Session = { ...asNurse, permissions: [...asNurse.permissions, 'preinterview.record', 'preinterview.record.view'] }
const clerk: Session = { ...asClerk, permissions: [...asClerk.permissions, 'appointment.manage', 'prescription.print', 'prescription.print.view'] }

const chosenRows = () => screen.queryAllByRole('row', { selected: true })
const rowOf = (e: EncounterKey) => screen.findByRole('row', { name: new RegExp(visits[e].time) })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const press = (name: string) => fireEvent.click(within(band()).getByRole('button', { name }))
const go = (name: string) => fireEvent.click(nav().getByRole('button', { name }))
const area = async () => (await rowOf('e-1')).closest<HTMLElement>('[tabindex="-1"]:not(tr)')!

const before = (server: Server, answer: Server['first']) => {
  const rest = server.first
  server.first = (c) => answer(c) ?? rest(c)
}

describe('#1363・HZ-015：15秒ごとの自動の読み直しで、選んでいた受付が一覧から消えたとき', () => {
  /** 一覧に版を付けて、自動の読み直しが働くようにする。次の読み直しの答えは next で決める。 */
  async function autoReread() {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const server = serve({})
    let items: Json[] = []
    let gone: EncounterKey | null = null
    let version = 1
    const list = () => ({ serviceDate: '2026-12-17', serverNow: jst('15:00'), listVersion: `v${version}`, items: items.filter((i) => i.encounterId !== gone) })
    before(server, (c) => {
      if (c.path === '/api/encounters')
        return Promise.resolve(server.answer(c)!).then(async (r) => {
          items = ((await r.json()) as { items: Json[] }).items
          return reply(list())
        })
      if (c.path === '/api/encounters/refresh') return reply({ changed: true, ...list() })
      return undefined
    })
    show(nurse)
    await rowOf('e-1')
    await act(async () => {})
    return async (next: EncounterKey | null) => {
      gone = next
      version++
      await act(async () => {
        await vi.advanceTimersByTimeAsync(15_000)
      })
    }
  }

  it('別の行を選ばず、帯にそのことを書いて操作を出さない。行にあったフォーカスは一覧の区画へ移り、Enter では何も開かない。受付が一覧に戻っても、選び直さない', async () => {
    const reread = await autoReread()
    const chosen = await rowOf('e-2')
    chosen.focus()
    fireEvent.click(chosen)
    await waitFor(() => expect(band().textContent).toContain(visits['e-2'].number))

    await reread('e-2')
    await waitFor(() => expect(screen.queryByRole('row', { name: new RegExp(visits['e-2'].time) })).toBeNull())
    expect(chosenRows()).toEqual([])
    expect(band().textContent).toContain(chosenIsGone)
    expect(within(band()).queryAllByRole('button')).toEqual([])
    expect(document.activeElement).toBe(await area())
    fireEvent.keyDown(document.activeElement!, { key: 'Enter' })
    expect(screen.queryByRole('heading', { name: '受付一覧' })).not.toBeNull()

    await reread(null)
    await rowOf('e-2')
    expect(chosenRows()).toEqual([])
    expect(within(band()).queryAllByRole('button')).toEqual([])
  })

  it('職員がほかの所（左の列）にフォーカスを置いていたら、奪わない', async () => {
    const reread = await autoReread()
    fireEvent.click(await rowOf('e-2'))
    const elsewhere = nav().getByRole('button', { name: '予約一覧' })
    elsewhere.focus()
    await reread('e-2')
    await waitFor(() => expect(band().textContent).toContain(chosenIsGone))
    expect(document.activeElement).toBe(elsewhere)
  })

  it('どの行も選んでいないあいだの自動の読み直しでも、行を選ばず、フォーカスは一覧の区画のまま', async () => {
    const reread = await autoReread()
    await waitFor(async () => expect(document.activeElement).toBe(await area()))
    await reread('e-4')
    await waitFor(() => expect(screen.queryByRole('row', { name: new RegExp(visits['e-4'].time) })).toBeNull())
    expect(chosenRows()).toEqual([])
    expect(band().textContent).toContain(nothingChosen)
    expect(document.activeElement).toBe(await area())
  })
})

describe('#1363・HZ-015：一覧へ戻ったときに選ばれるのは、左の列の「この受付」と同じ受付', () => {
  it('同じ患者の1つ目の受付を開き、［この患者の処方箋］から2つ目の受付の処方箋へ移って戻ると、2つ目の受付が選ばれる', async () => {
    const server = serve({})
    before(server, (c) =>
      c.path === '/api/patients/p-1/prescription-slips'
        ? reply({
            patientId: 'p-1', truncated: false,
            encounters: [{
              encounterId: 'e-3', serviceDate: '2026-12-17', acceptedAt: jst('14:00'), departmentName: '糖尿病内科', attendingPhysician: doctor,
              prescriptions: [{ prescriptionId: 'rx-1', versionNumber: 1, state: 'finalized', dispensing: 'outside', lastSlip: null, settlementRequired: false, newVersionPending: false }],
            }],
          })
        : undefined)
    show(clerk)
    fireEvent.click(await rowOf('e-1'))
    press('問診を開く')
    await screen.findByRole('heading', { name: /^問診\s*対象/ })
    go('この患者の処方箋')
    fireEvent.doubleClick(await screen.findByRole('row', { name: /14:00/ }))
    await waitFor(() => expect(nav().getByRole('button', { name: '処方箋' }).getAttribute('aria-current')).toBe('page'))
    expect(nav().queryByRole('button', { name: /^問診/ }), '左の列の「この受付」に、前の受付の画面が残っている').toBeNull()
    go('受付一覧')
    const second = await rowOf('e-3')
    await waitFor(() => expect(chosenRows()).toEqual([second]))
    expect(band().textContent).toContain('14:00 受付')
  })

  it('［次の予約を取る］で患者を開いて戻ると、その行の受付が選ばれる', async () => {
    serve({})
    show(clerk)
    fireEvent.click(await rowOf('e-3'))
    press('次の予約を取る')
    await waitFor(() => expect(screen.queryByRole('heading', { name: '受付一覧' })).toBeNull())
    await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(visits['e-3'].number))
    go('受付一覧')
    // 予約の段を開いたままなので、捨てるかを確かめられることがある
    const discard = screen.queryByRole('button', { name: '入力を捨てて移る' })
    if (discard !== null) fireEvent.click(discard)
    const row = await rowOf('e-3')
    await waitFor(() => expect(chosenRows()).toEqual([row]))
  })
})
