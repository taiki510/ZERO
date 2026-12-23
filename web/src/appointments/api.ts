// 予約の API（docs/specs/appointments.md 7.1節・13.11）を呼ぶ口。API の形の正本は appointments.md 7.1節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつも操作の対象の患者 patientId を入れる（サーバーが予約の患者と照らす。409 appointment-patient-mismatch）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type IdentityRow, type StaffRef } from '../patients/api'
import { isSex } from '../patients/format'
import { parsePatientId, type PatientId } from '../patients/patientId'
import type { Department } from '../reception/api'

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

function optStr(value: unknown, what: string): string | null {
  if (value === null || value === undefined) return null
  return str(value, what)
}

function num(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isFinite(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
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

/** 予約の状態（6.1節の符号）。 */
export type AppointmentStatus = 'booked' | 'arrived' | 'fulfilled' | 'noshow' | 'cancelled'
export type AppointmentKind = 'consultation' | 'test_only' | 'nutrition_guidance'
export type CancelReasonKind = 'patient_request' | 'clinic' | 'entered_in_error' | 'other'

function status(value: unknown): AppointmentStatus {
  if (value === 'booked' || value === 'arrived' || value === 'fulfilled' || value === 'noshow' || value === 'cancelled') return value
  throw new UnexpectedResponseError('予約の状態の形が違います')
}

function kind(value: unknown): AppointmentKind {
  if (value === 'consultation' || value === 'test_only' || value === 'nutrition_guidance') return value
  throw new UnexpectedResponseError('予約の種類の形が違います')
}

function reasonKind(value: unknown): CancelReasonKind | null {
  if (value === null || value === undefined) return null
  if (value === 'patient_request' || value === 'clinic' || value === 'entered_in_error' || value === 'other') return value
  throw new UnexpectedResponseError('取り消しの理由の種類の形が違います')
}

function department(value: unknown): Department {
  const r = rec(value)
  return { id: str(r.id, '診療科ID'), code: str(r.code, '診療科の符号'), name: str(r.name, '診療科の名前') }
}

function staffRef(value: unknown): StaffRef | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: typeof r.displayName === 'string' ? r.displayName : null }
}

/** 予約の行（患者ごとの予約。識別情報を持たない）。 */
export type AppointmentRow = {
  readonly appointmentId: string
  readonly patientId: PatientId
  /** 予約の日（YYYY-MM-DD。Asia/Tokyo）。 */
  readonly serviceDate: string
  /** 開始（HH:MM）。 */
  readonly startTime: string
  readonly durationMinutes: number
  readonly department: Department
  readonly attendingPhysician: StaffRef | null
  readonly kind: AppointmentKind
  readonly status: AppointmentStatus
  /** 予約の日が今日より前で予約済み（サーバーが決める）。 */
  readonly overdue: boolean
  readonly encounterId: string | null
  readonly cancelReasonKind: CancelReasonKind | null
  readonly hasMemo: boolean
  readonly lastSequence: number
  /** 予約と受付の食い違い（HZ-206。13.11 の2）。 */
  readonly encounterMismatch: boolean
  /** (b) の食い違いで、予約の最後の出来事と違う、取り消していない受付（受付一覧で見る先）。 */
  readonly mismatchEncounterId: string | null
}

/** 予約一覧の行（識別情報つき。サーバーが患者ごとの今の版から組み立てたもの）。 */
export type AppointmentListRow = AppointmentRow & IdentityRow

export type AppointmentList = {
  readonly serverToday: string
  readonly serverNow: string | null
  /** 日ごとの一覧の日（overdue の一覧では null）。 */
  readonly date: string | null
  /** 件数（読めなければ null。0件と同じ見た目にしない。UI-6-10）。 */
  readonly overdueCount: number | null
  readonly mismatchCount: number | null
  readonly items: readonly AppointmentListRow[]
}

export type PatientAppointments = { readonly serverToday: string; readonly items: readonly AppointmentRow[] }

function parseRow(value: unknown): AppointmentRow {
  const r = rec(value)
  return {
    appointmentId: str(r.appointmentId, '予約ID'),
    patientId: pid(r.patientId),
    serviceDate: str(r.serviceDate, '予約の日'),
    startTime: str(r.startTime, '開始時刻'),
    durationMinutes: num(r.durationMinutes, '長さ'),
    department: department(r.department),
    attendingPhysician: staffRef(r.attendingPhysician),
    kind: kind(r.kind),
    status: status(r.status),
    overdue: r.overdue === true,
    encounterId: optStr(r.encounterId, '受付ID'),
    cancelReasonKind: reasonKind(r.cancelReasonKind),
    hasMemo: r.hasMemo === true,
    lastSequence: num(r.lastSequence, '予約の番号'),
    encounterMismatch: r.encounterMismatch === true,
    mismatchEncounterId: optStr(r.mismatchEncounterId, '食い違った受付ID'),
  }
}

function parseListRow(value: unknown): AppointmentListRow {
  const r = rec(value)
  if (typeof r.age !== 'number') throw new UnexpectedResponseError('年齢の形が違います')
  if (!isSex(r.sex)) throw new UnexpectedResponseError('性別の形が違います')
  return {
    ...parseRow(value),
    patientNumber: str(r.patientNumber, '患者番号'),
    name: str(r.name, '氏名'),
    nameKana: str(r.nameKana, 'カナ'),
    birthDate: str(r.birthDate, '生年月日'),
    age: r.age,
    sex: r.sex,
    hasSameKana: r.hasSameKana === true,
    hasActiveIdentityLink: r.hasActiveIdentityLink === true,
  }
}

function count(value: unknown): number | null {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0 ? value : null
}

function parseList(v: unknown): AppointmentList {
  const r = rec(v)
  return {
    serverToday: str(r.serverToday, 'サーバーの今日'),
    serverNow: typeof r.serverNow === 'string' ? r.serverNow : null,
    date: typeof r.date === 'string' ? r.date : null,
    overdueCount: count(r.overdueCount),
    mismatchCount: count(r.mismatchCount),
    items: list(r.items).map(parseListRow),
  }
}

/** 予約の作成の 201（7.1節）。識別情報と印はサーバーが予約した患者の値（HZ-205）。 */
export type CreatedAppointment = {
  readonly appointmentId: string
  readonly status: AppointmentStatus
  readonly lastSequence: number
  readonly patient: IdentityRow
}

export type CreateAppointmentBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly serviceDate: string
  readonly startTime: string
  readonly durationMinutes: number
  readonly departmentId: string
  readonly attendingPhysician: string | null
  readonly kind: AppointmentKind
  readonly memo: string | null
  readonly sameDayAcknowledged: boolean
  readonly identityLinkAcknowledged: boolean
  /** 次回の目安から作るときの、もとの受付（next-visit-guide.md 6.6）。サーバーが予約の患者と受付の患者を照らす。目安からでなければ送らない。 */
  readonly sourceEncounterId?: string
}

export type WriteResult = { readonly appointmentId: string; readonly status: AppointmentStatus; readonly lastSequence: number }

function parseWrite(v: unknown): WriteResult {
  const r = rec(v)
  return { appointmentId: str(r.appointmentId, '予約ID'), status: status(r.status), lastSequence: num(r.lastSequence, '予約の番号') }
}

// ---- 呼び出し ----

/** 日ごとの一覧。date を渡さなければサーバーの今日。physician で担当医を絞る。 */
export function fetchAppointments(date: string | null, physician: string | null): Promise<ApiResult<AppointmentList>> {
  const params = new URLSearchParams()
  if (date !== null) params.set('date', date)
  if (physician !== null) params.set('physician', physician)
  const q = params.toString()
  return call('GET', q === '' ? '/api/appointments' : `/api/appointments?${q}`, parseList)
}

/** 予約日を過ぎて未処理の一覧（13.11 の1。日をまたぐ。予約の日の古い順）。 */
export function fetchOverdueAppointments(): Promise<ApiResult<AppointmentList>> {
  return call('GET', '/api/appointments?view=overdue', parseList)
}

/** 患者ごとの予約（既定は今日から先と過去90日）。識別情報は返らない（帯2と画面Cの見出しで見る）。 */
export function fetchPatientAppointments(patientId: PatientId): Promise<ApiResult<PatientAppointments>> {
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}/appointments`, (v) => {
    const r = rec(v)
    return { serverToday: str(r.serverToday, 'サーバーの今日'), items: list(r.items).map(parseRow) }
  })
}

export function createAppointment(body: CreateAppointmentBody): Promise<ApiResult<CreatedAppointment>> {
  return call(
    'POST',
    '/api/appointments',
    (v) => {
      const r = rec(v)
      return { ...parseWrite(v), patient: parseIdentity(r) }
    },
    body,
  )
}

function parseIdentity(r: Record<string, unknown>): IdentityRow {
  if (typeof r.age !== 'number') throw new UnexpectedResponseError('年齢の形が違います')
  if (!isSex(r.sex)) throw new UnexpectedResponseError('性別の形が違います')
  return {
    patientId: pid(r.patientId),
    patientNumber: str(r.patientNumber, '患者番号'),
    name: str(r.name, '氏名'),
    nameKana: str(r.nameKana, 'カナ'),
    birthDate: str(r.birthDate, '生年月日'),
    age: r.age,
    sex: r.sex,
    hasSameKana: r.hasSameKana === true,
    hasActiveIdentityLink: r.hasActiveIdentityLink === true,
  }
}

const path = (appointmentId: string, op: string) => `/api/appointments/${encodeURIComponent(appointmentId)}/${op}`

export function markNoShow(appointmentId: string, patientId: PatientId, expectedSequence: number): Promise<ApiResult<WriteResult>> {
  return call('POST', path(appointmentId, 'no-show'), parseWrite, { patientId, expectedSequence })
}

export function revertNoShow(appointmentId: string, patientId: PatientId, expectedSequence: number, reason: string | null): Promise<ApiResult<WriteResult>> {
  return call('POST', path(appointmentId, 'revert-no-show'), parseWrite, { patientId, expectedSequence, ...(reason !== null ? { reason } : {}) })
}

export function cancelAppointment(
  appointmentId: string,
  patientId: PatientId,
  expectedSequence: number,
  cancelReasonKind: CancelReasonKind,
  reason: string | null,
): Promise<ApiResult<WriteResult>> {
  return call('POST', path(appointmentId, 'cancel'), parseWrite, { patientId, expectedSequence, cancelReasonKind, ...(reason !== null ? { reason } : {}) })
}

/** 409 appointment-changed の今の状態（7.1節。なければ null）。 */
export function changedStatus(body: Record<string, unknown>): AppointmentStatus | null {
  const s = body.appointmentStatus
  return s === 'booked' || s === 'arrived' || s === 'fulfilled' || s === 'noshow' || s === 'cancelled' ? s : null
}
