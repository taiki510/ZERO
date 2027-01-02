// レセコンの受付の一覧・結び付け・作る口と、会計連携の設定の今の値（docs/specs/billing-link-m3.md 6.4・6.4.1・6.4.2、
// 画面は docs/specs/billing-link-m3-ui.md の画面L1・L2）。応答は使う項目だけを確かめて型にし、形が違えば UnexpectedResponseError にする。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import { parsePatientId, type PatientId } from '../patients/patientId'
import { encounterStatuses, type EncounterStatus, type VisitKind } from '../reception/api'

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function strOrNull(value: unknown, what: string): string | null {
  if (value === null || value === undefined) return null
  return str(value, what)
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function pid(value: unknown): PatientId {
  const id = parsePatientId(value)
  if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
  return id
}

// ---- 設定 ----

export type ReceiptVisitOwner = 'zero' | 'receipt_system'

export type BillingSettings = { readonly receiptVisitOwner: ReceiptVisitOwner; readonly revision: number }

export function fetchBillingSettings(): Promise<ApiResult<BillingSettings>> {
  return call('GET', '/api/billing/settings', (v) => {
    const r = rec(v)
    const owner = r.receiptVisitOwner
    if (owner !== 'zero' && owner !== 'receipt_system') throw new UnexpectedResponseError('持ち主の設定の形が違います')
    if (typeof r.receiptVisitOwnerRevision !== 'number') throw new UnexpectedResponseError('設定の版の形が違います')
    return { receiptVisitOwner: owner, revision: r.receiptVisitOwnerRevision }
  })
}

/** 持ち主の設定を変える（PUT /api/settings/{key}。settings.update。tenant-settings.md 8節の形）。 */
export function putReceiptVisitOwner(owner: ReceiptVisitOwner, expectedRevision: number, reason: string): Promise<ApiResult<null>> {
  return call('PUT', '/api/settings/billing_link.receipt_visit_owner', () => null, { value: owner, useDefault: false, expectedRevision, reason })
}

// ---- 一覧 ----

export type IdentityMatch = 'match' | 'mismatch' | 'not_comparable'

/** 行の ZERO の患者の、その日の受付（取消を除く。billing-link-m3-ui.md 10節の1）。 */
export type ZeroEncounter = {
  readonly encounterId: string
  readonly acceptedAt: string
  readonly departmentName: string
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly status: EncounterStatus
  readonly linked: boolean
  readonly submitted: boolean
  /** レセコンの受付と同じ診療科（診療科の対応で決まる）。 */
  readonly sameDepartment: boolean
}

export type ReceiptVisitRow = {
  readonly externalVisitRef: string
  readonly externalPatientNumber: string
  readonly serviceDate: string
  /** レセコンの受付時刻（HH:MM。なければ null）。 */
  readonly visitTime: string | null
  /** レセコンの側の識別情報。sex は male・female、レセコンが返さなければ null（orca-adapter.md 4.1）。 */
  readonly receiptIdentity: { readonly nameKana: string | null; readonly birthDate: string | null; readonly sex: 'male' | 'female' | null }
  readonly receiptDepartment: { readonly code: string; readonly departmentId: string | null; readonly name: string | null }
  readonly receiptPhysician: { readonly code: string; readonly staffId: string | null; readonly displayName: string | null } | null
  readonly zeroPatient: {
    readonly patientId: PatientId
    readonly patientNumber: string
    readonly name: string
    readonly nameKana: string
    readonly birthDate: string
    readonly hasSameKana: boolean
    readonly hasActiveIdentityLink: boolean
  } | null
  /** 患者の対応がない行では null。 */
  readonly identityMatch: IdentityMatch | null
  readonly linkedEncounterId: string | null
  readonly linkedToOtherPatient: boolean
  readonly zeroEncounters: readonly ZeroEncounter[]
}

export type ReceiptVisitList = { readonly date: string; readonly items: readonly ReceiptVisitRow[] }

const statuses: readonly EncounterStatus[] = encounterStatuses

function zeroEncounter(value: unknown): ZeroEncounter {
  const r = rec(value)
  const status = r.status
  if (!statuses.includes(status as EncounterStatus)) throw new UnexpectedResponseError('受付の状態の形が違います')
  if (r.visitKind !== 'first' && r.visitKind !== 'return') throw new UnexpectedResponseError('来院の種類の形が違います')
  const physician = rec(r.attendingPhysician)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    acceptedAt: str(r.acceptedAt, '受付時刻'),
    departmentName: str(rec(r.department).name, '診療科の名前'),
    attendingPhysician: { staffId: str(physician.staffId, '職員ID'), displayName: strOrNull(physician.displayName, '医師の名前') },
    visitKind: r.visitKind,
    status: status as EncounterStatus,
    linked: r.linked === true,
    submitted: r.submitted === true,
    sameDepartment: r.sameDepartment === true,
  }
}

export function parseReceiptVisitRow(value: unknown): ReceiptVisitRow {
  const r = rec(value)
  const identity = rec(r.receiptIdentity)
  const department = rec(r.receiptDepartment)
  const physician = r.receiptPhysician === null || r.receiptPhysician === undefined ? null : rec(r.receiptPhysician)
  const zp = r.zeroPatient === null || r.zeroPatient === undefined ? null : rec(r.zeroPatient)
  const match = r.identityMatch
  if (match !== 'match' && match !== 'mismatch' && match !== 'not_comparable') throw new UnexpectedResponseError('照らし合わせの形が違います')
  return {
    externalVisitRef: str(r.externalVisitRef, 'レセコンの受付の識別子'),
    externalPatientNumber: str(r.externalPatientNumber, 'レセコンの患者番号'),
    serviceDate: str(r.serviceDate, '診療日'),
    visitTime: strOrNull(r.visitTime, '受付時刻'),
    receiptIdentity: { nameKana: strOrNull(identity.nameKana, 'カナ'), birthDate: strOrNull(identity.birthDate, '生年月日'), sex: identity.sex === 'male' || identity.sex === 'female' ? identity.sex : null },
    receiptDepartment: { code: str(department.code, '診療科コード'), departmentId: strOrNull(department.departmentId, '診療科ID'), name: strOrNull(department.name, '診療科の名前') },
    receiptPhysician:
      physician === null
        ? null
        : { code: str(physician.code, '医師コード'), staffId: strOrNull(physician.staffId, '職員ID'), displayName: strOrNull(physician.displayName, '医師の名前') },
    zeroPatient:
      zp === null
        ? null
        : {
            patientId: pid(zp.patientId),
            patientNumber: str(zp.patientNumber, '患者番号'),
            name: str(zp.name, '氏名'),
            nameKana: str(zp.nameKana, 'カナ'),
            birthDate: str(zp.birthDate, '生年月日'),
            hasSameKana: zp.hasSameKana === true,
            hasActiveIdentityLink: zp.hasActiveIdentityLink === true,
          },
    // 患者の対応がない行は、サーバーの値（not_comparable）でなく「―」で出す（billing-link-m3-ui.md 3節の表）。
    identityMatch: zp === null ? null : match,
    linkedEncounterId: strOrNull(r.linkedEncounterId, '結び付いた受付'),
    linkedToOtherPatient: r.linkedToOtherPatient === true,
    zeroEncounters: zp === null || r.zeroEncounters === null || r.zeroEncounters === undefined ? [] : list(r.zeroEncounters).map(zeroEncounter),
  }
}

export function fetchReceiptVisits(date: string, patientId?: PatientId): Promise<ApiResult<ReceiptVisitList>> {
  const params = new URLSearchParams({ date })
  if (patientId !== undefined) params.set('patientId', patientId)
  return call('GET', `/api/billing/receipt-visits?${params.toString()}`, (v) => {
    const r = rec(v)
    return { date: str(r.date, '日付'), items: list(r.items).map(parseReceiptVisitRow) }
  })
}

// ---- 結び付け・作る ----

/** 結び付け・作るの応答（患者は応答の値で出す。billing-link-m3.md 6.4.1 の手順11、HZ-108）。 */
export type LinkAnswer = {
  readonly encounterId: string
  readonly patient: { readonly patientId: PatientId; readonly patientNumber: string; readonly name: string }
  /** 担当医の違い。同じ requestId の送り直しの 200 では null（比べていない）。 */
  readonly physicianDiffers: boolean | null
  readonly appointmentId: string | null
}

function parseAnswer(value: unknown): LinkAnswer {
  const r = rec(value)
  const p = rec(r.patient)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patient: { patientId: pid(p.patientId), patientNumber: str(p.patientNumber, '患者番号'), name: str(p.name, '氏名') },
    physicianDiffers: typeof r.physicianDiffers === 'boolean' ? r.physicianDiffers : null,
    appointmentId: typeof r.appointmentId === 'string' ? r.appointmentId : null,
  }
}

export function linkReceiptVisit(encounterId: string, patientId: PatientId, serviceDate: string, externalVisitRef: string): Promise<ApiResult<LinkAnswer>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/receipt-visit-link`, parseAnswer, {
    patientId,
    serviceDate,
    externalVisitRef,
    identityConfirmed: true,
  })
}

export type CreateFromReceiptBody = {
  readonly requestId: string
  readonly serviceDate: string
  readonly externalVisitRef: string
  readonly patientId: PatientId
  readonly attendingPhysician: string
  readonly visitKind: VisitKind
  readonly appointmentId?: string
  readonly revertNoShow?: boolean
  readonly identityConfirmed: true
  readonly identityLinkAcknowledged?: boolean
}

export function createFromReceiptVisit(body: CreateFromReceiptBody): Promise<ApiResult<LinkAnswer>> {
  return call('POST', '/api/billing/receipt-visits/encounters', parseAnswer, body)
}
