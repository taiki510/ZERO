// #848 の受入テスト（実装前。リスクA）：会計連携の画面B の、送った後に取消した病名の示し（docs/specs/diseases-ui.md 14.8・14.9・DC-V8）。
// 要求：REQ-406 の15。危険事象：HZ-156（送った後に取消した病名がレセコンに残る）。API の形は diseases.md 15.7 の4・5（中途データの状態の cancelledDiseaseCount）。
// 医事職員が受付一覧から会計連携を開く形を、偽の API の上の Workspace で確かめる（web/src/billing/billing.test.tsx と同じ作り）。架空の患者だけを使う。
// 注：［中途データを削除する］［レセコンで直した］の操作（BL-5）は、この受入テストを書いた時点（main 2e45a6cd）の画面B にまだない。
//     14.8 の「会計済みでの操作の並び」の試験（DC-V8_会計済み…操作の並び）は、その操作が画面B にあることを前提にしている。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const taro = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }

const detail = {
  ...taro,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}

const acceptedAt = '2026-12-18T00:31:00Z' // 09:31（Asia/Tokyo）
const serverNow = '2026-12-18T05:55:00Z'

const visitState = {
  status: 'accepted',
  previousAttemptNotDelivered: false,
  rejectionCategory: null,
  needsInquiry: false,
  sameDayVisitSubmittedElsewhere: false,
  mode: 'submission',
  linked: false,
  unknownCause: null,
  submissionId: 's-1',
  lastAttempt: { submissionId: 's-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null },
  externalVisitRef: 'V-0001',
  serverNow,
}

/** 中途データの状態（billing-link-m3.md 12.3〜12.6 と diseases.md 15.7 の4。サーバーの StateJson と同じ項目）。 */
const medicalData = (cancelledDiseaseCount: number | null) => ({
  status: 'accepted',
  previousAttemptNotDelivered: false,
  rejectionCategory: null,
  needsInquiry: false,
  sameDayVisitSubmittedElsewhere: false,
  submissionId: 's-2',
  lastAttempt: null,
  externalVisitRef: null,
  differentItems: null,
  unknownCause: null,
  warningCode: null,
  partialRegistered: [],
  awaitingBillingMark: 'marked',
  // 送った後に変わった印は受付で1つで、来院の状態（state）の側だけに入る（billing-link-m3.md 12.3 の4、SubmissionLedger）。中途データの状態の側は常に null。
  changedAfterSubmission: null,
  receiptVisitCancellation: null,
  visitCancellation: null,
  deletion: null,
  automaticResend: null,
  automaticSend: null,
  serverNow,
  resendRequired: null,
  cancelledDiseaseCount,
})

/** 来院の状態（state）。取消した病名があれば、受付の「送った後に変わった」の印（parts に diseases）をここに入れる（本物のサーバーと同じ形。PR #934 の動作確認 M1）。 */
const stateOf = (md: ReturnType<typeof medicalData>) => ({
  ...visitState,
  changedAfterSubmission: md.cancelledDiseaseCount !== null && md.cancelledDiseaseCount > 0 ? { parts: ['diseases'], lastChangedAt: '2026-12-18T05:34:00Z' } : null,
})

/** 中途データの下見（billing-medical-data.md 6.1。節3 の表と、削除・送る窓が使う）。送れる形で、病名が1件だけある。 */
const preview = (over: Record<string, unknown> = {}) => ({
  patientId: 'p-1',
  encounterId: 'e-1',
  externalPatientNumber: '12345',
  contentsVersion: 'cv-1',
  drugs: [],
  diseases: [{ versionId: 'dv-1', name: '架空病名', coded: true, modifiers: [], changeKind: 'registration', primary: true, suspected: false, startedOn: '2026-12-01', outcome: 'none', outcomeOn: null }],
  labs: [],
  nutrition: [],
  labsNotSent: [],
  nutritionRequestsAwaitingRecord: 0,
  blockers: [],
  ...over,
})

function fakeServer(encounterStatus: 'awaiting_billing' | 'settled', md: ReturnType<typeof medicalData>) {
  const state = stateOf(md)
  const row = {
    encounterId: 'e-1',
    status: encounterStatus,
    patientId: taro.patientId,
    patientNumber: taro.patientNumber,
    name: taro.name,
    nameKana: taro.nameKana,
    birthDate: taro.birthDate,
    age: 46,
    sex: taro.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'first',
    billing: { ...state, medicalData: md },
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-18', serverNow, items: [row] })
      if (url === '/api/encounters/e-1')
        return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-18', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'first', status: encounterStatus })
      if (url === '/api/encounters/e-1/billing-submissions' && method === 'GET') return json({ correctionContentsVersion: 'ccv-1', state, attempts: [visitState.lastAttempt], medicalData: md })
      if (url === '/api/encounters/e-1/medical-data-preview') return json(preview())
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: '12345', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url) && method === 'GET') return json(detail)
      return new Response('', { status: 404 })
    }),
  )
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openBilling() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  // 中途データの文と操作は、節3「中途データ」にまとまった（billing-link-m3-ui.md 14.2。#543）
  return screen.findByRole('region', { name: /^3\. 中途データ/ })
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')

const awaitingText =
  '送った後に、病名が取消されました。下の表の病名（今の ZERO の病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンを ZERO の内容に直してください。'
const settledText =
  '会計済みの受付です。送った後に、病名が取消されました。下の表の病名（今の ZERO の病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンで直してください。請求の済んだ月の訂正・返戻の扱いは、ZERO の外で行います。'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-406 の15・DC-V8：会計連携の画面B の、送った後に取消した病名の示し（14.8）', () => {
  it('DC-V8_会計待ち：cancelledDiseaseCount が1以上なら中途データの枠に注意の文を出し、数（版の数）を出さない。削除で病名が消える・消えないと書かない', async () => {
    fakeServer('awaiting_billing', medicalData(2))
    const state = await openBilling()
    await waitFor(() => expect(norm(state)).toContain(awaitingText))
    // 「下の表」と名指しした表が、同じ節にある
    expect(norm(await within(state).findByRole('table'))).toContain('架空病名')
    // 取消した病名の数は出さない（表の件数・時刻の数字は別）
    const t = norm(state)
    expect(t).not.toMatch(/2件|２件|2つ|病名が2/)
    expect(t).not.toMatch(/削除すると[^。]*病名[^。]*(消え|残)/)
    expect(t).not.toContain('会計済みの受付です。')
  })

  it('DC-V8_cancelledDiseaseCount が0・null なら、取消した病名の注意を出さない', async () => {
    for (const n of [0, null]) {
      fakeServer('awaiting_billing', medicalData(n))
      const state = await openBilling()
      await within(state).findByText(/中途データ/)
      expect(norm(state)).not.toContain('病名が取消されました')
      cleanup()
      vi.unstubAllGlobals()
    }
  })

  it('DC-V8_会計済み：注意の文を会計済みの文に替え（ZERO の外で行う請求の済んだ月の扱いを書く）、数を出さない', async () => {
    // 表に出る今の病名の件数（1件）と重ならない数で確かめる
    fakeServer('settled', medicalData(3))
    const state = await openBilling()
    await waitFor(() => expect(norm(state)).toContain(settledText))
    const t = norm(state)
    expect(t).not.toContain('レセコンを ZERO の内容に直してください')
    expect(t).not.toMatch(/3件|３件|3つ|病名が3/)
  })

  it('DC-V8_会計済み（BL-5 の操作が画面B にある前提）：操作の並びは［レセコンで直した］が主で、［中途データを削除する］は別の組にあり、すぐ左に「すすめません」の文を置く', async () => {
    fakeServer('settled', medicalData(1))
    await openBilling()
    const fixed = await screen.findByRole('button', { name: 'レセコンで直した' })
    const del = screen.getByRole('button', { name: '中途データを削除する' })
    // 同じ並び（親の要素）に置かない（UI-2-6）
    expect(fixed.parentElement).not.toBe(del.parentElement)
    expect(fixed.parentElement?.contains(del)).toBe(false)
    expect(norm(del.parentElement)).toContain('会計済みの受付では、中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。')
  })

  it('DC-V8_会計待ち（BL-5 の操作が画面B にある前提）：［中途データを削除する］と［レセコンで直した］を並べ、「すすめません」の文を出さない', async () => {
    fakeServer('awaiting_billing', medicalData(1))
    const state = await openBilling()
    expect(await screen.findByRole('button', { name: '中途データを削除する' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'レセコンで直した' })).toBeTruthy()
    expect(norm(state)).not.toContain('すすめません')
  })
})
