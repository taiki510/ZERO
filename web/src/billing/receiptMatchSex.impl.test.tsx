// #1636 の A の実装の試験：レセコンの受付（画面L1・L2）の性別のうち、受入テスト（receiptMatchSex.acceptance.test.tsx）が決めていない場面。架空の患者だけを使う。
// 設計：docs/specs/billing-link-m3-ui.md 4.1・15.6。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { todayIso } from './receiptFormat'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const today = todayIso()
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const who = { patientId: 'p-1', patientNumber: '1234', name: '架空　薫', nameKana: 'カクウ　カオル', birthDate: '1980-01-01' }
type Match = 'match' | 'mismatch' | 'not_comparable'
type State = { receipt: 'male' | 'female' | null; zero: string; match: Match; create?: () => Response }

function serve(s: State) {
  const posts: string[] = []
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input)
    if ((init?.method ?? 'GET') === 'POST') {
      posts.push(url)
      return s.create?.() ?? new Response('', { status: 404 })
    }
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
    if (url.startsWith('/api/billing/receipt-visits?'))
      return json({
        date: today,
        items: [{
          externalVisitRef: 'dev-RS0001', externalPatientNumber: 'RS0001', serviceDate: today, receiptDepartmentCode: '01', receiptPhysicianCode: 'D0001', visitTime: '09:02',
          receiptIdentity: { nameKana: who.nameKana, birthDate: who.birthDate, sex: s.receipt }, receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' }, receiptPhysician: { code: 'D0001', ...doctor },
          zeroPatient: { ...who, hasSameKana: false, hasActiveIdentityLink: false }, zeroEncounters: [], identityMatch: s.match, linkedEncounterId: null, linkedToOtherPatient: false,
        }],
      })
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [doctor] })
    if (/^\/api\/patients\/[^/]+\/appointments$/.test(url)) return json({ serverToday: today, items: [] })
    if (/^\/api\/patients\/p-1(\?.*)?$/.test(url))
      return json({
        ...who, sex: s.zero, age: 46, hasSameKana: false, hasActiveIdentityLink: false,
        demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
        postalCode: null, address: '架空県架空市1-2-3', phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
      })
    return new Response('', { status: 404 })
  })
  return posts
}
const clerk: Session = { userId: 'dev-clerk', displayName: '架空 医事', roles: ['clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'], idleTimeoutSeconds: 600 }
const main = () => within(screen.getByRole('main'))
const flat = (e: Element | null) => (e?.textContent ?? '').replace(/\s+/g, '')
const page = () => flat(screen.getByRole('main'))
const cells = (label: string) => main().getAllByRole('row').filter((r) => within(r).queryByRole('rowheader', { name: label }) !== null).map((r) => within(r).getAllByRole('cell').map(flat))[0]
async function openMatch() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: 'レセコンの受付' }))
  fireEvent.click(await main().findByRole('row', { name: /RS0001/ }))
  fireEvent.click(main().getByRole('button', { name: '照らし合わせる' }))
  await main().findByRole('rowheader', { name: '照らし合わせ' })
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('OA-V15（HZ-108）：性別だけが違う・替わったとき', () => {
  it('OA-V15（画面L1）_性別だけが違う行は「合わない」と出て、生年月日か読みの違いとは書かない', async () => {
    serve({ receipt: 'male', zero: 'female', match: 'mismatch' })
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: 'レセコンの受付' }))
    const row = await main().findByRole('row', { name: /RS0001/ })
    fireEvent.click(row)
    expect(flat(row)).toContain('合わない')
    expect(page()).not.toContain('生年月日か読みが違います')
  })

  it('OA-V15_確かめの印を入れて戻り、性別だけが替わった行を開き直すと、印が空に戻って作れない', async () => {
    const state: State = { receipt: null, zero: 'female', match: 'match' }
    const posts = serve(state)
    await openMatch()
    const mark = () => main().findByRole<HTMLInputElement>('checkbox', { name: /同じ人であることを、上の表で確かめました/ })
    fireEvent.click(await mark())
    expect((await mark()).checked).toBe(true)
    state.receipt = 'female'
    fireEvent.click(main().getByRole('button', { name: 'レセコンの受付に戻る' })) // 戻ると一覧を読み直す
    fireEvent.click(await main().findByRole('row', { name: /RS0001/ }))
    await waitFor(() => expect(main().getByRole<HTMLButtonElement>('button', { name: '照らし合わせる' }).disabled).toBe(false))
    fireEvent.click(main().getByRole('button', { name: '照らし合わせる' }))
    await waitFor(() => expect(cells('性別')).toEqual(['女', '女']))
    expect((await mark()).checked).toBe(false)
    fireEvent.click(main().getByRole('radio', { name: '再診' }))
    const create = main().getByRole<HTMLButtonElement>('button', { name: 'ZERO の受付を作る' })
    expect(create.disabled || create.getAttribute('aria-disabled') === 'true').toBe(true)
    expect(posts).toHaveLength(0)
  })
})
