// #1636 の A（リスクA。HZ-108）の実装前の受入テスト：レセコンの受付の照らし合わせ（画面L2）に性別を足す。実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 画面の設計：docs/specs/billing-link-m3-ui.md 15.6（確かめの表 15.8 の OA-V15）。API：docs/specs/orca-adapter.md 4.1・OR-29（receiptIdentity.sex は male・female・null）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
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

describe('#1636 OA-V15（画面L2。HZ-108）：レセコンの受付の照らし合わせの性別', () => {
  const same = '合う（生年月日・読み・性別が同じ）'
  const withoutSex = '合う（生年月日と読みが同じ）'
  it.each([
    ['female', 'female', '女', '女', same],
    ['male', 'male', '男', '男', same],
    [null, 'female', '―（レセコンが返していない）', '女', withoutSex],
    ['male', 'other', '男', 'その他', withoutSex],
    ['female', 'unknown', '女', '不明', withoutSex],
  ] as const)('OA-V15_レセコン %s・ZERO %s の「合う」行：左右の性別を値のとおりに出し、性別を比べたと書くのは両方が男か女のときだけ', async (receipt, zero, left, right, result) => {
    serve({ receipt, zero, match: 'match' })
    await openMatch()
    expect(cells('性別')).toEqual([left, right])
    expect(cells('照らし合わせ')[0]).toBe(result)
  })

  it('OA-V15_性別だけが違う「合わない」行：性別も違いの候補に挙げて止め、作る操作がない', async () => {
    serve({ receipt: 'male', zero: 'female', match: 'mismatch' })
    await openMatch()
    expect(cells('性別')).toEqual(['男', '女'])
    expect(page()).toContain('合いません（生年月日・読み・性別のどれかが違います）')
    expect(page()).toContain('RS0001の患者の氏名・生年月日・性別を確かめてください')
    expect(page()).not.toContain('生年月日か読みが違います')
    expect(main().queryByRole('button', { name: 'ZERO の受付を作る' })).toBeNull()
  })

  it('OA-V15_送った直前の比べ直しで性別が違った（409 receipt-patient-identity-mismatch）：「合う」が残らず、性別も違いの候補に挙げる', async () => {
    const posts = serve({ receipt: 'female', zero: 'female', match: 'match', create: () => json({ type: 'urn:zero:problem:receipt-patient-identity-mismatch', title: 'x', status: 409, identityMatch: 'mismatch' }, 409) })
    await openMatch()
    fireEvent.click(await main().findByRole('checkbox', { name: /同じ人であることを、上の表で確かめました/ }))
    fireEvent.click(main().getByRole('radio', { name: '再診' }))
    const create = main().getByRole<HTMLButtonElement>('button', { name: 'ZERO の受付を作る' })
    await waitFor(() => expect(create.disabled || create.getAttribute('aria-disabled') === 'true').toBe(false))
    await act(async () => void fireEvent.click(create))
    await waitFor(() => expect(posts).toHaveLength(1))
    await waitFor(() => expect(page()).toContain('合いません（生年月日・読み・性別のどれかが違います）'))
    expect(page()).not.toContain('合う（')
  })
})
