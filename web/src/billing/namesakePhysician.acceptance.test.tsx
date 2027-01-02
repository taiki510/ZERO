// #1451（受付の担当医の候補で、同じ氏名の医師を利用者ID で見分ける。リスクA）の実装前の受入テスト。
// 受付を作るもう1つの画面、レセコンの受付の照らし合わせ（画面L2。docs/specs/billing-link-m3-ui.md 4節）の側。同じ候補の口（GET /api/reception/options）から担当医を選んで受付を作る。
// 受付を作る段の側は src/reception/namesakePhysician.acceptance.test.tsx。危険事象の一覧 HZ-805。
// 名前の頭の【回帰】は、実装の前から通る試験。架空の職員・患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { todayIso } from './receiptFormat'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Physician = { staffId: string; displayName: string; userId: string }
/** レセコンの医師コードが対応づいているのは古い職員（登録し直した医師へは、まだ付け替えていない）。 */
const older: Physician = { staffId: 'd-old', displayName: '架空 一郎', userId: 'dr-ichiro' }
const newer: Physician = { staffId: 'd-new', displayName: '架空 一郎', userId: 'ichiro-2026' }
const other: Physician = { staffId: 'd-2', displayName: '架空 二郎', userId: 'dr-jiro' }

const today = todayIso()
const staff = { staffId: 's-1', displayName: '架空 事務' }
const taro = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01' }
const receiptVisit = {
  externalVisitRef: 'dev-RS0001',
  externalPatientNumber: 'RS0001',
  serviceDate: today,
  receiptDepartmentCode: '01',
  receiptPhysicianCode: 'D0001',
  visitTime: '09:02',
  receiptIdentity: { nameKana: taro.nameKana, birthDate: taro.birthDate },
  receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
  receiptPhysician: { code: 'D0001', staffId: older.staffId, displayName: older.displayName },
  zeroPatient: { ...taro, hasSameKana: false, hasActiveIdentityLink: false },
  zeroEncounters: [],
  identityMatch: 'match',
  linkedEncounterId: null,
  linkedToOtherPatient: false,
}
const detail = {
  ...taro,
  sex: 'male',
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: staff,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

function serve(physicians: readonly Physician[]) {
  const sent: Record<string, unknown>[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
      if (url.startsWith('/api/billing/receipt-visits?')) return json({ date: today, items: [receiptVisit] })
      if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians })
      if (/^\/api\/patients\/[^/]+\/appointments$/.test(url)) return json({ serverToday: today, items: [] })
      if (url === '/api/billing/receipt-visits/encounters' && method === 'POST') {
        const body = JSON.parse(String(init?.body)) as Record<string, unknown>
        sent.push(body)
        return json({ encounterId: 'e-new', patient: { patientId: 'p-1', patientNumber: '1234', name: taro.name }, physicianDiffers: body.attendingPhysician !== older.staffId, appointmentId: null }, 201)
      }
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url) && method === 'GET') return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return sent
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openMatch(): Promise<HTMLSelectElement> {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: 'レセコンの受付' }))
  await screen.findByText(/時点の内容（レセコンから読んだ時刻）/)
  const row = screen.getAllByRole('row').find((r) => (r.getAttribute('aria-label') ?? '').includes(' RS0001 '))
  if (row === undefined) throw new Error('RS0001 の行がない')
  fireEvent.click(row)
  fireEvent.click(screen.getByRole('button', { name: '照らし合わせる' }))
  const select = (await screen.findByLabelText('担当医*')) as HTMLSelectElement
  await waitFor(() => expect(select.value).toBe(older.staffId)) // レセコンの医師コードから引いた医師が初めの値
  return select
}

const optionText = (select: HTMLSelectElement, p: Physician) => Array.from(select.options).find((o) => o.value === p.staffId)?.textContent ?? ''

async function createVisit(): Promise<string> {
  fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
  fireEvent.click(screen.getByRole('radio', { name: '再診' }))
  fireEvent.click(screen.getByRole('button', { name: 'ZERO の受付を作る' }))
  return (await screen.findByText(/ZERO の受付を作り、レセコンの受付（09:02）に結び付けました/)).textContent
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1451・HZ-805（レセコンの受付の照らし合わせだけ）', () => {
  it('同じ氏名の医師が2人いる：候補・初めの値・選び直した後の欄に、それぞれの利用者ID が出る。「（レセコンの受付の値）」は、対応づいている人だけに付く', async () => {
    serve([older, other, newer])
    const select = await openMatch()

    expect(optionText(select, older)).toContain(older.userId)
    expect(optionText(select, older)).not.toContain(newer.userId)
    expect(optionText(select, older)).toContain('（レセコンの受付の値）')
    expect(optionText(select, newer)).toContain(newer.userId)
    expect(optionText(select, newer)).not.toContain(older.userId)
    expect(optionText(select, newer)).not.toContain('（レセコンの受付の値）')
    expect(select.selectedOptions[0]?.textContent).toContain(older.userId)
    fireEvent.change(select, { target: { value: newer.staffId } })
    expect(select.selectedOptions[0]?.textContent).toContain(newer.userId)
  })

  it('同じ氏名の別の医師に選び直す：「レセコンの受付の担当医（…）と違います」に、レセコンの側の人の利用者ID が出る（氏名だけだと、選んだ人と同じ名前と違うと言うことになる）', async () => {
    serve([older, newer])
    const select = await openMatch()
    fireEvent.change(select, { target: { value: newer.staffId } })

    const caution = await screen.findByText(/^レセコンの受付の担当医（.*）と違います$/)
    expect(caution.textContent).toContain('架空 一郎')
    expect(caution.textContent).toContain(older.userId)
    expect(caution.textContent).not.toContain(newer.userId)
  })

  it.each([
    ['初めの値のまま（対応づいている人）', older, newer],
    ['同じ氏名の別の医師に選び直す', newer, older],
  ])('受付を作る。%s：選んだ人の職員ID を送り、作った後の知らせに、その人の利用者ID だけが出る', async (_, self, twin) => {
    const sent = serve([older, other, newer])
    const select = await openMatch()
    fireEvent.change(select, { target: { value: self.staffId } })

    const done = await createVisit()
    expect(sent.map((b) => b.attendingPhysician)).toEqual([self.staffId])
    expect(done).toContain('担当 架空 一郎')
    expect(done).toContain(self.userId)
    expect(done).not.toContain(twin.userId)
  })

  it('【回帰】同じ氏名の医師がいない：候補・違うときの注意・作った後の知らせは今と同じ（氏名だけ）。応答に利用者ID があっても出さない', async () => {
    serve([older, other])
    const select = await openMatch()
    expect(Array.from(select.options).map((o) => o.textContent)).toEqual(['選んでください', '架空 一郎（レセコンの受付の値）', '架空 二郎'])
    fireEvent.change(select, { target: { value: other.staffId } })
    expect(await screen.findByText('レセコンの受付の担当医（架空 一郎）と違います')).toBeTruthy()

    expect(await createVisit()).toMatch(/　内科　担当 架空 二郎　再診$/)
    for (const p of [older, other]) expect(document.body.textContent).not.toContain(p.userId)
  })
})
