// #1451 の実装者の試験：レセコンの受付の照らし合わせで、受入テスト（namesakePhysician.acceptance.test.tsx）が照らさない2つの注意（PR #1519 の臨床安全の推奨 R2）。
// 同じ氏名の別の医師を選ぶと「架空 一郎と違います」とだけ出て、正しい側を直しうる（HZ-805）。架空の職員・患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import { ReceiptMatchScreen } from './ReceiptMatchScreen'
import type { ReceiptVisitRow } from './receiptVisitsApi'
import { todayIso } from './receiptFormat'

configure({ asyncUtilTimeout: 5000 })

const older = { staffId: 'd-old', displayName: '架空 一郎', userId: 'dr-ichiro' }
const newer = { staffId: 'd-new', displayName: '架空 一郎', userId: 'ichiro-2026' }
const other = { staffId: 'd-2', displayName: '架空 二郎', userId: 'dr-jiro' }
const today = todayIso()
const department = { id: 'dep-1', code: '01', name: '内科' }
const person = { patientId: 'p-1' as PatientId, patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', hasSameKana: false, hasActiveIdentityLink: false }
const row = {
  externalVisitRef: 'dev-RS0001',
  externalPatientNumber: 'RS0001',
  serviceDate: today,
  visitTime: '09:02',
  receiptIdentity: { nameKana: person.nameKana, birthDate: person.birthDate },
  receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
  receiptPhysician: { code: 'D0001', staffId: older.staffId, displayName: older.displayName },
  zeroPatient: person,
  zeroEncounters: [],
  identityMatch: 'match',
  linkedEncounterId: null,
  linkedToOtherPatient: false,
} as unknown as ReceiptVisitRow
const patient = { ...person, sex: 'male', age: 46, address: null } as unknown as PatientDetail

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** 本日の予約（担当は古い職員）がある患者の照らし合わせを開き、担当医の欄を返す。 */
async function open(physicians: readonly (typeof older)[]): Promise<HTMLSelectElement> {
  const appointment = {
    appointmentId: 'a-1',
    patientId: 'p-1',
    serviceDate: today,
    startTime: '10:00',
    durationMinutes: 15,
    department,
    attendingPhysician: { staffId: older.staffId, displayName: older.displayName },
    kind: 'consultation',
    status: 'booked',
    overdue: false,
    encounterId: null,
    cancelReasonKind: null,
    hasMemo: false,
    lastSequence: 1,
    encounterMismatch: false,
    mismatchEncounterId: null,
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/api/reception/options') return json({ departments: [department], physicians })
      if (url === '/api/patients/p-1/appointments') return json({ serverToday: today, items: [appointment] })
      if (url === '/api/billing/receipt-visits/encounters') {
        const body = JSON.parse(String(init?.body)) as { attendingPhysician: string }
        return json({ encounterId: 'e-new', patient: { patientId: 'p-1', patientNumber: '1234', name: person.name }, physicianDiffers: body.attendingPhysician !== older.staffId, appointmentId: 'a-1' }, 201)
      }
      return new Response('', { status: 404 })
    }),
  )
  const nothing = () => undefined
  render(<ReceiptMatchScreen row={row} date={today} today={today} patient={patient} canCreate onBack={nothing} onOpenBilling={nothing} onSearchPatient={nothing} onOpenPatientScreen={nothing} />)
  const select = (await screen.findByLabelText('担当医*')) as HTMLSelectElement
  await waitFor(() => expect(select.value).toBe(older.staffId))
  await waitFor(() => expect(screen.getByRole<HTMLInputElement>('radio', { name: /の予約で受け付ける/ }).checked).toBe(true))
  return select
}

async function create() {
  fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
  fireEvent.click(screen.getByRole('radio', { name: '再診' }))
  fireEvent.click(screen.getByRole('button', { name: 'ZERO の受付を作る' }))
  return screen.findByText(/^担当医が、レセコンの受付/)
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1451・HZ-805（レセコンの受付の照らし合わせの注意）', () => {
  it('同じ氏名の別の医師を選ぶ：「予約の担当医（…）と違います」と、作った後の「レセコンの受付（…）と ZERO の受付で違います」に、比べた相手の利用者ID が出る。選んだ人の利用者ID は欄の外にも出る', async () => {
    const select = await open([older, newer])
    fireEvent.change(select, { target: { value: newer.staffId } })

    expect(screen.getByText('予約の担当医（架空 一郎（利用者ID dr-ichiro））と違います')).toBeTruthy()
    expect(screen.getByText(/^選んだ担当医の利用者ID：/).textContent).toBe('選んだ担当医の利用者ID：ichiro-2026')
    expect((await create()).textContent).toBe('担当医が、レセコンの受付（架空 一郎（利用者ID dr-ichiro））と ZERO の受付で違います。どちらが正しいか確かめ、誤っている側を直してください。')
    expect(screen.getByText(/^ZERO の受付を作り/).textContent).toContain('担当 架空 一郎（利用者ID ichiro-2026）')
  })

  it('同じ氏名の医師がいない：2つの注意は今と同じ（氏名だけ）で、欄の外の利用者ID も出ない', async () => {
    const select = await open([older, other])
    fireEvent.change(select, { target: { value: other.staffId } })

    expect(screen.getByText('予約の担当医（架空 一郎）と違います')).toBeTruthy()
    expect(screen.queryByText(/選んだ担当医の利用者ID/)).toBeNull()
    expect((await create()).textContent).toBe('担当医が、レセコンの受付（架空 一郎）と ZERO の受付で違います。どちらが正しいか確かめ、誤っている側を直してください。')
    for (const p of [older, other]) expect(document.body.textContent).not.toContain(p.userId)
  })
})
