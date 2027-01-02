// 次回の目安の画面の試験の、架空の患者・受付と偽の API（docs/specs/next-visit-guide.md 7.1 の応答の形）。架空の患者だけを使う。
import { vi } from 'vitest'
import type { Session } from '../auth/session'

export const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
export const otherDoctor = { staffId: 'd-3', displayName: '架空 三郎' }

export function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
export function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

/** 同じ読みの2人（取り違えを確かめる）。 */
export const haruko = { patientId: 'p-1', patientNumber: '101', name: '架空 春子', nameKana: 'カクウ ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
export const haruko2 = { patientId: 'p-2', patientNumber: '202', name: '架空 晴子', nameKana: 'カクウ ハルコ', birthDate: '1955-02-20', age: 71, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }

export const detailOf = (p: typeof haruko) => ({
  ...p,
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-01-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-01-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

/** 受付の日は 2026/12/12（土）、受付は 09:55。 */
export const serviceDate = '2026-12-12'
export const acceptedAt = '2026-12-12T00:55:00Z'
const department = { id: 'dep-1', code: '01', name: '糖尿病内科' }

export const encounterRow = (id: string, p: typeof haruko, over: Record<string, unknown> = {}) => ({
  encounterId: id,
  status: 'in_examination',
  ...p,
  acceptedAt,
  department,
  attendingPhysician: doctor,
  visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  labDueCount: 0,
  nextVisitGuide: null,
  nextVisitLabCount: 0,
  nextAppointment: null,
  ...over,
})

export const encounterDetail = (id: string, p: typeof haruko, over: Record<string, unknown> = {}) => ({
  encounterId: id,
  patientId: p.patientId,
  serviceDate,
  acceptedAt,
  department,
  attendingPhysician: doctor,
  visitKind: 'return',
  status: 'in_examination',
  nextVisitGuide: null,
  nextVisitLabCount: 0,
  nextAppointment: null,
  ...over,
})

export const setVersion = (over: Record<string, unknown> = {}) => ({
  guideId: 'g-1',
  versionNumber: 1,
  kind: 'set',
  basis: 'weeks',
  intervalCount: 4,
  targetDate: '2027-01-09',
  memo: null,
  recordedBy: doctor,
  recordedAt: '2026-12-12T01:21:00Z',
  removalCause: null,
  removalReason: null,
  ...over,
})
export const removedVersion = (removalCause: 'mixup' | 'withdrawn', versionNumber = 2) =>
  setVersion({ versionNumber, kind: 'removed', basis: null, intervalCount: null, targetDate: null, removalCause, recordedAt: '2026-12-12T01:30:00Z' })

/** 前の目安：11/14 の受診（糖尿病内科）、4週後 → 2026/12/19。 */
export const prior = {
  kind: 'set',
  encounterId: 'e-old',
  baseDate: '2026-11-14',
  acceptedAt: '2026-11-14T00:10:00Z',
  departmentName: '糖尿病内科',
  recordedBy: doctor,
  basis: 'weeks',
  intervalCount: 5,
  targetDate: '2026-12-19',
  hasMemo: false,
}
export const guideRead = (id: string, over: Record<string, unknown> = {}) => ({
  encounterId: id,
  baseDate: serviceDate,
  guide: null,
  versions: [],
  nextVisitLabCount: 0,
  priorGuide: { kind: 'none' },
  laterGuideBaseDate: null,
  ...over,
})

export const nutrition = { appointmentId: 'a-9', serviceDate: '2026-12-26', startTime: '10:00', kind: 'nutrition_guidance', status: 'booked' }

export type Call = { method: string; url: string; body: Record<string, unknown> | null }
type Handler = (call: Call) => Response | Promise<Response> | undefined

/** 偽の API。handlers を先に見て、なければ共通の応答（患者・システムの状態）、それもなければ 404。 */
export function fakeApi(handler: Handler): Call[] {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const call: Call = { method: init?.method ?? 'GET', url: String(input), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null }
      calls.push(call)
      const own = await handler(call)
      if (own !== undefined) return own
      if (call.url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (call.url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-01-01T00:00:00Z', applicationVersion: '0' })
      for (const p of [haruko, haruko2]) if (call.url.split('?')[0] === `/api/patients/${p.patientId}`) return json(detailOf(p))
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const viewPermissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view']
export const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: [...viewPermissions, 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view'],
  idleTimeoutSeconds: 600, environment: null,
}
export const clerk: Session = { userId: 'dev-clerk', displayName: '架空 事務', roles: ['medical_clerk'], permissions: viewPermissions, idleTimeoutSeconds: 600, environment: null }
export const dietitian: Session = { userId: 'dev-dietitian', displayName: '架空 栄養', roles: ['dietitian'], permissions: ['patient.basic.read', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view'], idleTimeoutSeconds: 600, environment: null }
