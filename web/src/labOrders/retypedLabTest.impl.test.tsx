// #1484 の実装の試験：検査を足す欄で、文字を変えたら前の候補を消し、次の候補を待つ間は「探しています…」を同じ高さで出す（lab-orders-ui.md 4.2）。
// 受入テスト（retypedLabTest.acceptance.test.tsx）は、待つ間の見せ方を決めていない。ここでは決めた見せ方を確かめる。検査の符号は架空。
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { LabOrderPanel } from './LabOrderPanel'

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const testOf = (code: string, name: string) => ({ releaseId: 'rel-1', source: 'ZERO架空マスタ', version: '2026.12.1', code, name, nameKana: '', specimen: 'blood' })
const master = [testOf('ZL0001', '空腹時血糖'), testOf('ZL0002', '随時血糖'), testOf('ZL0003', '尿一般')]
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const settle = () => act(async () => new Promise<void>((resolve) => setTimeout(resolve, 0)))
const box = () => screen.getByRole<HTMLInputElement>('combobox', { name: '検査を足す' })
const type = (value: string) => fireEvent.change(box(), { target: { value } })
const list = () => screen.queryByRole('listbox')

let searches: { q: string; answer: () => Promise<void> }[] = []

beforeEach(async () => {
  searches = []
  vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.getAttribute('role') === 'listbox' ? 64 : 0
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input), 'http://localhost')
      if (url.pathname === '/api/encounters/e-1/lab-orders')
        return json({
          encounterId: 'e-1', patientId: 'p-1', finalized: [], cancelled: [], otherDrafts: [], due: [],
          myDrafts: [{ labOrderId: 'lo-1', versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-04T01:30:00Z', timing: 'next_visit', scheduledOn: null, destination: 'outside', complete: false, items: [] }],
        })
      if (url.pathname === '/api/lab-sets') return json({ sets: [] })
      if (url.pathname !== '/api/order-masters/lab-tests') return json({}, 404)
      const q = url.searchParams.get('q') ?? ''
      if (q === '') return json({ items: [master[0]] })
      return new Promise<Response>((resolve) => {
        searches.push({
          q,
          answer: async () => {
            await act(async () => resolve(json({ items: master.filter((t) => t.name.includes(q)) })))
            await settle()
          },
        })
      })
    }),
  )
  render(
    <LabOrderPanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科　担当 架空 一郎　再診"
      onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
    />,
  )
  await screen.findByRole('combobox', { name: '検査を足す' })
  await settle()
  type('血糖')
  await waitFor(() => expect(searches).toHaveLength(1))
  await searches[0].answer()
  expect(screen.getAllByRole('option')).toHaveLength(2)
})
afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('#1484（lab-orders-ui.md 4.2）：次の候補を待つ間の見せ方', () => {
  it('文字を変えたら前の候補を消し、「探しています…」を前の一覧と同じ高さで出す。続けて打っても高さは変わらず、届いたら今の候補だけになる', async () => {
    for (const q of ['尿', '尿一']) {
      type(q)
      expect(list()?.textContent).toBe('探しています…')
      expect(list()?.style.minHeight).toBe('64px')
      expect(box().getAttribute('aria-expanded')).toBe('false')
    }
    await waitFor(() => expect(searches.at(-1)?.q).toBe('尿一'))
    await searches.at(-1)!.answer()
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual([expect.stringContaining('尿一般')])
    expect(list()?.style.minHeight).toBe('')
  })

  it('文字を全部消すと、一覧も「探しています…」も出さない', () => {
    type('')
    expect(list()).toBeNull()
  })

  it('同じ文字に戻しても、探し直した候補が届くまで選べない。届けば、今までどおり ↓ で動ける', async () => {
    type('尿')
    type('血糖')
    expect(screen.queryAllByRole('option')).toEqual([])
    await waitFor(() => expect(searches).toHaveLength(2))
    await searches[1].answer()
    fireEvent.keyDown(box(), { key: 'ArrowDown' })
    await settle()
    expect(screen.getAllByRole('option').map((o) => o.getAttribute('aria-selected'))).toEqual(['false', 'true'])
  })

  it('後ろに空白を足しただけなら、同じ文字とみなす（候補も選んでいる位置も変えず、探し直さない）', async () => {
    fireEvent.keyDown(box(), { key: 'ArrowDown' })
    type('血糖 ')
    await act(async () => new Promise<void>((resolve) => setTimeout(resolve, 250)))
    expect(searches).toHaveLength(1)
    expect(screen.getAllByRole('option').map((o) => o.getAttribute('aria-selected'))).toEqual(['false', 'true'])
  })
})
