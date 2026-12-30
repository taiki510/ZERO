// #1476 の実装者の試験：実装前の受入テスト（retypedSearch.acceptance.test.tsx）が決めていない、打ち直した後の選びと、一覧へ戻った直後の日付の欄。
// 架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ReceiptVisitsScreen } from '../billing/ReceiptVisitsScreen'
import { SearchScreen } from './SearchScreen'

const patient = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false }
const settle = () => act(async () => new Promise<void>((r) => setTimeout(r, 20)))

/** どの要求も、answer を呼ぶまで待たせる。 */
function hold(body: unknown): () => Promise<void> {
  let release: () => void = () => undefined
  const gate = new Promise<void>((r) => (release = r))
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => {
      await gate
      return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } })
    }),
  )
  return async () => {
    await act(async () => release())
    await settle()
  }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1476・HZ-015・HZ-001：待つ間に打ち直した後に届いた、前の条件の1件', () => {
  it('患者を探す：一覧には前の条件の結果として出すが、選ばれた形にせず、帯に患者も［患者を開く］も出さない。職員が行を選べば開ける', async () => {
    const answer = hold({ results: [patient], truncated: false })
    const onOpen = vi.fn()
    render(<SearchScreen onOpen={onOpen} focusKey={0} notice={null} />)
    const field = screen.getByLabelText<HTMLInputElement>('患者ID')
    fireEvent.change(field, { target: { value: '1234' } })
    fireEvent.submit(field.form!)
    fireEvent.change(field, { target: { value: '5679' } })
    await answer()

    expect(screen.getByText(/1人見つかりました（患者ID 1234）/)).toBeTruthy()
    const row = screen.getByRole('row', { name: /架空　太郎/ })
    expect(row.getAttribute('aria-selected')).not.toBe('true')
    expect(screen.getByText('患者を選んでいません。一覧の行を選んでください。')).toBeTruthy()
    expect(screen.queryByRole('button', { name: '患者を開く' })).toBeNull()
    expect(onOpen).not.toHaveBeenCalled()

    fireEvent.click(row)
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開く' }))
    expect(onOpen.mock.calls.map(([r]) => (r as typeof patient).patientId)).toEqual(['p-1'])
  })

  it('レセコンの受付：照らし合わせる画面から戻った読みを待つ間に日付を打ち直し、何もない所を押したら、開いていた受付の行へでなく、一覧の区画へフォーカスを移す', async () => {
    const answer = hold({
      date: '2026-12-01',
      items: [
        {
          externalVisitRef: 'r-1', externalPatientNumber: 'RS1234', serviceDate: '2026-12-01', receiptDepartmentCode: '01', receiptPhysicianCode: 'D0001', visitTime: '10:40',
          receiptIdentity: { nameKana: patient.nameKana, birthDate: patient.birthDate }, receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' }, receiptPhysician: { code: 'D0001', staffId: 'd-1', displayName: '架空 一郎' },
          zeroPatient: patient, zeroEncounters: [], identityMatch: 'match', linkedEncounterId: null, linkedToOtherPatient: false,
        },
      ],
    })
    const onMatch = vi.fn()
    render(<ReceiptVisitsScreen initialDate="2026-12-01" initialSelect="r-1" onMatch={onMatch} onOpenBilling={vi.fn()} />)
    const field = screen.getByLabelText<HTMLInputElement>('日付')
    act(() => field.focus())
    fireEvent.change(field, { target: { value: '2026/12/02' } })
    act(() => field.blur())
    expect(document.activeElement).toBe(document.body)
    await answer()

    const row = screen.getByRole('row', { name: /カクウ　タロウ/ })
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement).not.toBe(row)
    expect(document.activeElement!.contains(row)).toBe(true)
    fireEvent.keyDown(document.activeElement!, { key: 'Enter' })
    expect(onMatch).not.toHaveBeenCalled()
  })
})
