// 受付の API（docs/specs/visit-flow.md 7.1節）を呼ぶ口。API の形の正本は visit-flow.md 7.1節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつも操作の対象の患者 patientId を入れる（サーバーが受付の患者と照らす。REQ-301 の1）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type IdentityRow, type StaffRef } from '../patients/api'
import { isSex } from '../patients/format'
import { parsePatientId, type PatientId } from '../patients/patientId'
import { parseEligibility, type EligibilitySummary } from './insuranceApi'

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

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function pid(value: unknown): PatientId {
  const id = parsePatientId(value)
  if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
  return id
}

// ---- 型 ----

/** 受付の状態（visit-flow.md 5.1節の符号）。予診済み（pre_examined）は #531（preinterview.md 6.6）。「診察を始める前」の側に入る（isBeforeExamination）。会計済み（settled）は #542。 */
export type EncounterStatus = 'accepted' | 'pre_examined' | 'in_examination' | 'examination_finished' | 'awaiting_billing' | 'settled' | 'cancelled'

/** すべての状態の符号（API の値の確かめに使う。値を足したらここと statusLabels を直す。preinterview.md 6.6）。 */
export const encounterStatuses: readonly EncounterStatus[] = ['accepted', 'pre_examined', 'in_examination', 'examination_finished', 'awaiting_billing', 'settled', 'cancelled']

export function isEncounterStatus(value: unknown): value is EncounterStatus {
  return typeof value === 'string' && (encounterStatuses as readonly string[]).includes(value)
}

/** 診察を始める前（受付済み・予診済み）か（preinterview.md 6.6。状態を値と比べる所はこれを使う）。 */
export function isBeforeExamination(status: EncounterStatus): boolean {
  return status === 'accepted' || status === 'pre_examined'
}

/** 診察の後（記録の確定より前の状態でない）か。受付済み・予診済み・診察中は false。 */
export function isBeforeExaminationFinished(status: EncounterStatus): boolean {
  return isBeforeExamination(status) || status === 'in_examination'
}

export type VisitKind = 'first' | 'return'

function encounterStatus(value: unknown): EncounterStatus {
  if (isEncounterStatus(value)) return value
  throw new UnexpectedResponseError('受付の状態の形が違います')
}

function visitKind(value: unknown): VisitKind {
  if (value === 'first' || value === 'return') return value
  throw new UnexpectedResponseError('来院の種類の形が違います')
}

/** 連携の状態（visit-flow.md 4.2節の BillingLinkStatusView）。 */
export type BillingView = {
  readonly status: BillingStatus
  /** 相違（conflict）のときだけ：違う項目（billing-link-m3.md 6.3）。それ以外は空。 */
  readonly differentItems?: readonly DifferentItem[]
  readonly previousAttemptNotDelivered: boolean
  readonly rejectionCategory: 'business_error' | 'auth_failure' | 'other_terminal_in_use' | null
  readonly needsInquiry: boolean
  /**
   * 同じ患者・同じ日・同じ診療科の来院を、別の受付で既に送っている（billing-link.md 6.4節）。この受付は送れず、レセコンで直接扱う。
   * 送信のない未送信のときだけ true になりうる。
   */
  readonly sameDayVisitSubmittedElsewhere: boolean
  /**
   * 会計連携の形（billing-link-m3-ui.md 6.1・10節の2）：ZERO から来院を送る形（submission）か、レセコンの受付に結び付ける形（receipt_visit_link）か。
   * サーバーが受付ごとに決める（画面で設定と組み合わせて推し量らない）。
   */
  readonly mode: 'submission' | 'receipt_visit_link'
  /** レセコンの受付との結び付けがある。 */
  readonly linked: boolean
  /** 不明のときの原因（encounter_already_linked など。なければ null）。 */
  readonly unknownCause: string | null
  /** 警告つき受理のときだけ：レセコンの警告の符号（billing-medical-data.md 6.5）。 */
  readonly warningCode?: string | null
  /**
   * 中途データ（処方）の送信の状態（billing-medical-data.md 6.3。来院の送信の状態とまとめない）。受付一覧と画面B の口が返す。
   * 古い応答・中途データの状態そのものでは null。
   */
  readonly medicalData?: MedicalDataView | null
  /**
   * 最新の会計の結果の照会（billing-link-m3.md 14.9）。状態と照会日時だけで、金額は持たない（一覧は全患者の行を出すため）。
   * 照会がない・古い応答では null。state が found のときが「会計確定済み」（REQ-502 の3）。
   */
  readonly settlement?: SettlementSummary | null
}

/** 受付一覧・画面B の行に出す、最新の会計の結果の照会（14.9）。 */
export type SettlementSummary = {
  readonly state: 'found' | 'not_found' | 'ambiguous' | 'patient_mismatch' | 'unavailable'
  readonly inquiredAt: string
}

function settlementSummary(value: unknown): SettlementSummary | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  const s = r.state
  if (s !== 'found' && s !== 'not_found' && s !== 'ambiguous' && s !== 'patient_mismatch' && s !== 'unavailable') throw new UnexpectedResponseError('会計の結果の形が違います')
  if (typeof r.inquiredAt !== 'string') throw new UnexpectedResponseError('照会した日時の形が違います')
  return { state: s, inquiredAt: r.inquiredAt }
}

/** 連携の状態の値（visit-flow.md 5.3、billing-medical-data.md 6.3 の警告つき受理・一部だけ登録）。 */
export type BillingStatus = 'not_submitted' | 'sending' | 'accepted' | 'accepted_with_warning' | 'partial' | 'rejected' | 'unknown' | 'conflict'

const billingStatuses: readonly string[] = ['not_submitted', 'sending', 'accepted', 'accepted_with_warning', 'partial', 'rejected', 'unknown', 'conflict']

/** 中途データの送信の状態（billing-medical-data.md 6.3・6.6）。 */
export type MedicalDataView = {
  readonly status: BillingStatus
  /** 未送信で、前回の送信・送り直しが届かなかった（照会で見つからなかったを含む。billing-medical-data.md 6.3）。 */
  readonly previousAttemptNotDelivered: boolean
  readonly needsInquiry: boolean
  readonly warningCode: string | null
  /** 一部だけ登録のときに相手に残った部分（drugs・diseases）。 */
  readonly partialRegistered: readonly string[]
  /** 「会計待ち」の印（marked・failed・not_tried）。 */
  readonly awaitingBillingMark: string | null
}

export function parseMedicalDataView(value: unknown): MedicalDataView | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  if (typeof r.status !== 'string' || !billingStatuses.includes(r.status)) throw new UnexpectedResponseError('中途データの状態の形が違います')
  return {
    status: r.status as BillingStatus,
    previousAttemptNotDelivered: r.previousAttemptNotDelivered === true,
    needsInquiry: r.needsInquiry === true,
    warningCode: typeof r.warningCode === 'string' ? r.warningCode : null,
    partialRegistered: Array.isArray(r.partialRegistered) ? r.partialRegistered.filter((x): x is string => typeof x === 'string') : [],
    awaitingBillingMark: typeof r.awaitingBillingMark === 'string' ? r.awaitingBillingMark : null,
  }
}

/** 相違の違う項目（担当医・診療科・受付時刻。中途データでは登録の時刻）。 */
export type DifferentItem = 'physician' | 'department' | 'visit_time' | 'registered_at'

function differentItems(value: unknown, status: BillingView['status']): readonly DifferentItem[] {
  if (status !== 'conflict') return []
  if (!Array.isArray(value) || value.length === 0) throw new UnexpectedResponseError('相違の項目の形が違います')
  return value.map((v) => {
    if (v === 'physician' || v === 'department' || v === 'visit_time' || v === 'registered_at') return v
    throw new UnexpectedResponseError('相違の項目の形が違います')
  })
}

export function parseBillingView(value: unknown): BillingView {
  const r = rec(value)
  const s = r.status
  if (typeof s !== 'string' || !billingStatuses.includes(s)) {
    throw new UnexpectedResponseError('連携の状態の形が違います')
  }
  const c = r.rejectionCategory
  if (c !== null && c !== undefined && c !== 'business_error' && c !== 'auth_failure' && c !== 'other_terminal_in_use') throw new UnexpectedResponseError('拒否の分類の形が違います')
  return {
    status: s as BillingStatus,
    differentItems: differentItems(r.differentItems, s as BillingStatus),
    previousAttemptNotDelivered: r.previousAttemptNotDelivered === true,
    rejectionCategory: c ?? null,
    needsInquiry: r.needsInquiry === true,
    sameDayVisitSubmittedElsewhere: r.sameDayVisitSubmittedElsewhere === true,
    mode: r.mode === 'receipt_visit_link' ? 'receipt_visit_link' : 'submission',
    linked: r.linked === true,
    unknownCause: typeof r.unknownCause === 'string' ? r.unknownCause : null,
    warningCode: typeof r.warningCode === 'string' ? r.warningCode : null,
    medicalData: parseMedicalDataView(r.medicalData),
    settlement: settlementSummary(r.settlement),
  }
}

export type Department = { readonly id: string; readonly code: string; readonly name: string }

function department(value: unknown): Department {
  const r = rec(value)
  return { id: str(r.id, '診療科ID'), code: str(r.code, '診療科の符号'), name: str(r.name, '診療科の名前') }
}

function staffRef(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: typeof r.displayName === 'string' ? r.displayName : null }
}

/** 受付一覧の1行（visit-flow.md 7.1節）。識別情報は、サーバーが患者ごとの今の版から組み立てたもの。 */
export type EncounterRow = IdentityRow & {
  readonly encounterId: string
  readonly status: EncounterStatus
  readonly acceptedAt: string
  readonly department: Department
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly billing: BillingView
  /** 記録がすべて取消された「診察終了」「会計待ち」の受付か（#422、record-corrections.md 7.5）。 */
  readonly recordsAllVoided: boolean
  /** 予約から作った受付の予約（予約なしの受付は null。appointments.md 13.10）。 */
  readonly appointmentId: string | null
  /**
   * この受付に当たる検査の指示の数（「本日の検査あり」。lab-orders-and-nutrition-requests.md 6.6、lab-orders-ui.md 8節）。指示の数で、検査の項目の数ではない。
   * 応答に整数がないときは null（0 と読まない。UI-6-10）。
   */
  readonly labDueCount: number | null
  /** 受付の資格確認のまとめ（reception-insurance.md 6.3節。#530）。読めなければ null。 */
  readonly eligibility: EligibilitySummary | null
  /** 今の選択に保険が1件以上あるか（6.4節）。読めなければ null。 */
  readonly insuranceSelected: boolean | null
}

export type EncounterList = { readonly serviceDate: string; readonly serverNow: string; readonly items: readonly EncounterRow[] }

export function parseEncounterRow(value: unknown): EncounterRow {
  const r = rec(value)
  if (typeof r.age !== 'number') throw new UnexpectedResponseError('年齢の形が違います')
  if (!isSex(r.sex)) throw new UnexpectedResponseError('性別の形が違います')
  return {
    encounterId: str(r.encounterId, '受付ID'),
    status: encounterStatus(r.status),
    patientId: pid(r.patientId),
    patientNumber: str(r.patientNumber, '患者番号'),
    name: str(r.name, '氏名'),
    nameKana: str(r.nameKana, 'カナ'),
    birthDate: str(r.birthDate, '生年月日'),
    age: r.age,
    sex: r.sex,
    hasSameKana: r.hasSameKana === true,
    hasActiveIdentityLink: r.hasActiveIdentityLink === true,
    acceptedAt: str(r.acceptedAt, '受付時刻'),
    department: department(r.department),
    attendingPhysician: staffRef(r.attendingPhysician),
    visitKind: visitKind(r.visitKind),
    billing: parseBillingView(r.billing),
    recordsAllVoided: r.recordsAllVoided === true,
    appointmentId: typeof r.appointmentId === 'string' ? r.appointmentId : null,
    labDueCount: typeof r.labDueCount === 'number' && Number.isInteger(r.labDueCount) && r.labDueCount >= 0 ? r.labDueCount : null,
    eligibility: parseEligibility(r.eligibility),
    insuranceSelected: typeof r.insuranceSelected === 'boolean' ? r.insuranceSelected : null,
  }
}

export type ReceptionOptions = { readonly departments: readonly Department[]; readonly physicians: readonly StaffRef[] }

/** 1件の受付（visit-flow.md 7.1節）。患者の識別情報は持たない。 */
export type EncounterDetail = {
  readonly encounterId: string
  readonly patientId: PatientId
  /** 診療日（YYYY-MM-DD。Asia/Tokyo）。 */
  readonly serviceDate: string
  readonly acceptedAt: string
  readonly department: Department
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly status: EncounterStatus
}

export type CreateBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly departmentId: string
  readonly attendingPhysician: string
  readonly visitKind: VisitKind
  readonly sameDayReason?: string
  readonly identityLinkAcknowledged: boolean
  /** 予約から受け付けるときの予約（appointments.md 6.3・7.2）。予約なしでは送らない。 */
  readonly appointmentId?: string
  /** 来院せずの予約から受け付けるとき、来院せずを戻してから受け付ける（appointments.md 13.6）。 */
  readonly revertNoShow?: boolean
}

export type Created = { readonly encounterId: string; readonly status: EncounterStatus }

// ---- 呼び出し ----

export function fetchOptions(): Promise<ApiResult<ReceptionOptions>> {
  return call('GET', '/api/reception/options', (v) => {
    const r = rec(v)
    return { departments: list(r.departments).map(department), physicians: list(r.physicians).map(staffRef) }
  })
}

/** 今日の受付の一覧（M2.5 は今日だけ。serviceDate を渡さず、サーバーの今日に任せる）。 */
export function fetchEncounters(): Promise<ApiResult<EncounterList>> {
  return call('GET', '/api/encounters', (v) => {
    const r = rec(v)
    return { serviceDate: str(r.serviceDate, '診療日'), serverNow: str(r.serverNow, 'サーバーの時刻'), items: list(r.items).map(parseEncounterRow) }
  })
}

export function fetchEncounter(encounterId: string): Promise<ApiResult<EncounterDetail>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}`, (v) => {
    const r = rec(v)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: pid(r.patientId),
      serviceDate: str(r.serviceDate, '診療日'),
      acceptedAt: str(r.acceptedAt, '受付時刻'),
      department: department(r.department),
      attendingPhysician: staffRef(r.attendingPhysician),
      visitKind: visitKind(r.visitKind),
      status: encounterStatus(r.status),
    }
  })
}

export function createEncounter(body: CreateBody): Promise<ApiResult<Created>> {
  return call('POST', '/api/encounters', (v) => {
    const r = rec(v)
    return { encounterId: str(r.encounterId, '受付ID'), status: encounterStatus(r.status) }
  }, body)
}

/** 受付の取消の応答。restoredAppointmentId は、この取消で予約済みに戻した予約（なければ null。appointments.md 7.2・13.10）。 */
export type Cancelled = Created & { readonly restoredAppointmentId: string | null }

export function cancelEncounter(encounterId: string, patientId: PatientId, reason: string): Promise<ApiResult<Cancelled>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/cancel`, (v) => {
    const r = rec(v)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      status: encounterStatus(r.status),
      restoredAppointmentId: typeof r.restoredAppointmentId === 'string' ? r.restoredAppointmentId : null,
    }
  }, { patientId, reason })
}

/** 409 same-day-encounter-exists の、既にある受付の受付時刻（なければ null）。 */
export function existingAcceptedAt(body: Record<string, unknown>): string | null {
  const e = body.existingEncounter
  return isRecord(e) && typeof e.acceptedAt === 'string' ? e.acceptedAt : null
}

/** 409 identity-link-acknowledgement-required の、印の相手の患者（患者ID・患者番号）。 */
export function linkedPatientsOf(body: Record<string, unknown>): { patientId: PatientId; patientNumber: string }[] {
  if (!Array.isArray(body.linkedPatients)) return []
  return body.linkedPatients.flatMap((l) => {
    if (!isRecord(l)) return []
    const id = parsePatientId(l.patientId)
    return id === null || typeof l.patientNumber !== 'string' ? [] : [{ patientId: id, patientNumber: l.patientNumber }]
  })
}
