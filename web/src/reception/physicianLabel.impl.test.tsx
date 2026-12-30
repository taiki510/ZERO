// #1451 の実装者の試験。受入テスト（namesakePhysician.acceptance.test.tsx）が照らさない、名前の付け方の端と、受付を作る段の予約の読み込み中の理由。
// 架空の職員・患者だけを使う。
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientId } from '../patients/patientId'
import { AcceptPanel, type AcceptTarget } from './AcceptPanel'
import type { PhysicianCandidate } from './api'
import { namesakeUserId, physicianLabel } from './physicianLabel'

const older: PhysicianCandidate = { staffId: 'd-old', displayName: '架空 一郎', userId: 'dr-ichiro' }
const newer: PhysicianCandidate = { staffId: 'd-new', displayName: '架空　一郎', userId: 'ichiro-2026' }
const other: PhysicianCandidate = { staffId: 'd-2', displayName: '架空 二郎', userId: 'dr-jiro' }

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1451・HZ-805：医師の名前の付け方', () => {
  it('同じ氏名の人が候補にいる医師だけに、利用者ID を添える', () => {
    const all = [older, other, newer]
    expect(all.map((p) => physicianLabel(all, p))).toEqual(['架空 一郎（利用者ID dr-ichiro）', '架空 二郎', '架空　一郎（利用者ID ichiro-2026）'])
    expect(namesakeUserId(all, '')).toBeNull()
  })

  it('候補にいない人（停止中の古い職員など）には、別の人の利用者ID を付けない', () => {
    expect(physicianLabel([newer, other], older)).toBe('架空 一郎')
    expect(physicianLabel([], older)).toBe('架空 一郎')
  })

  it('同じ氏名なのに利用者ID を読めないときは、氏名だけにせず、読めないことを出す', () => {
    expect(physicianLabel([{ ...older, userId: null }, newer], older)).toBe('架空 一郎（利用者ID 読めません）')
  })
})

describe('#1451 のコメントの改善候補（PR #1450 のレビュー）：受付を作る段', () => {
  it('本日の予約を読み込んでいる間は、押せない理由がボタンの横に出て、欄の Enter でも送らない。読み終わると理由は消える', async () => {
    const calls: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        calls.push(`${init?.method ?? 'GET'} ${String(input)}`)
        return new Response(JSON.stringify({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [older, other] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
      }),
    )
    const target: AcceptTarget = { patientId: 'p-1' as PatientId, patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, linkedPatients: [] }
    const panelWith = (todays: 'loading' | readonly []) => (
      <AcceptPanel target={target} onCancel={() => undefined} onAccepted={() => undefined} onOpenOther={() => undefined} onDirtyChange={() => undefined} todays={todays} today="2026-12-04" />
    )
    const { rerender } = render(panelWith('loading'))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(within(panel).getByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: other.staffId } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))

    expect(within(panel).getByText('予約を読み込み終わると押せます')).toBeTruthy()
    fireEvent.keyDown(within(panel).getByRole('radio', { name: '再診' }), { key: 'Enter' })
    expect(calls).toEqual(['GET /api/reception/options'])

    rerender(panelWith([]))
    expect(within(panel).queryByText('予約を読み込み終わると押せます')).toBeNull()
    expect(within(panel).getByRole<HTMLButtonElement>('button', { name: '受付する' }).disabled).toBe(false)
  })
})
