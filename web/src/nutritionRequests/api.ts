// 栄養指導の依頼の API（docs/specs/lab-orders-and-nutrition-requests.md 7.5・7.6）を呼ぶ口。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない（一覧がないことを「0件」と読まない。HZ-512）。
// 取消の理由は、管理栄養士の読みの応答にあっても受け取らない（別の患者のことが書かれうる。HZ-535）。
import { parseLinkedRecords, type LinkedRecords } from '../nutritionRecords/api'
import { UnexpectedResponseError } from '../auth/session'
import { call, parseIdentityRow, parseStaff, type ApiResult, type IdentityRow, type PatientId, type StaffRef } from '../patients/api'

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

function num(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function bool(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

const orNull = <T>(value: unknown, parse: (v: unknown) => T): T | null => (value === null || value === undefined ? null : parse(value))

export type Acceptance = { readonly acceptedBy: StaffRef; readonly acceptedAt: string }
export type Cancellation = { readonly cancelledAt: string; readonly cancelledBy: StaffRef; readonly cause: string }
export type Acknowledgement = { readonly ackedBy: StaffRef; readonly ackedAt: string }
export type RequestText = { readonly purpose: string; readonly requestedGuidance: string; readonly cautions: string }

export function parseAcceptance(value: unknown): Acceptance {
  const r = rec(value)
  return { acceptedBy: parseStaff(r.acceptedBy), acceptedAt: str(r.acceptedAt, '引き受けの日時') }
}

export function parseCancellation(value: unknown): Cancellation {
  const r = rec(value)
  return { cancelledAt: str(r.cancelledAt, '取消の日時'), cancelledBy: parseStaff(r.cancelledBy), cause: str(r.cause, '取消の区分') }
}

function parseAck(value: unknown): Acknowledgement {
  const r = rec(value)
  return { ackedBy: parseStaff(r.ackedBy), ackedAt: str(r.ackedAt, '確かめた日時') }
}

export function parseText(r: Record<string, unknown>): RequestText {
  return { purpose: str(r.purpose, '依頼の目的'), requestedGuidance: str(r.requestedGuidance, '指導してほしいこと'), cautions: str(r.cautions, '注意点') }
}

// ---- 管理栄養士の一覧（7.6） ----

/** その日の受付（なければ null）。 */
export type RowEncounter = { readonly encounterId: string; readonly status: string }

function parseEncounter(value: unknown): RowEncounter {
  const r = rec(value)
  return { encounterId: str(r.encounterId, '受付ID'), status: str(r.status, '受付の状態') }
}

export type WorklistAppointment = {
  readonly appointmentId: string
  readonly patient: IdentityRow
  readonly startsAt: string
  readonly appointmentStatus: string
  readonly encounter: RowEncounter | null
}

export type WorklistRequest = {
  readonly nutritionRequestId: string
  readonly patient: IdentityRow
  readonly requestedBy: StaffRef
  readonly finalizedAt: string
  /** 今日の受付がないので中身を除いた（「記載なし」と見分ける。HZ-536）。 */
  readonly contentWithheld: boolean
  /** 中身。除いた行・取消した依頼では null（取消した依頼は、応答に中身があっても受け取らない。HZ-516）。 */
  readonly content: RequestText | null
  readonly acceptance: Acceptance | null
  readonly cancelled: boolean
  readonly cancellation: Cancellation | null
  readonly acknowledgement: Acknowledgement | null
  readonly record: { readonly state: string; readonly finalizedCount: number; readonly lastFinalizedAt: string | null }
  readonly encounter: RowEncounter | null
}

export type NutritionWorklist = {
  readonly date: string
  readonly serverNow: string
  readonly appointments: readonly WorklistAppointment[]
  readonly requests: readonly WorklistRequest[]
}

function parseWorklistRequest(value: unknown): WorklistRequest {
  const r = rec(value)
  const cancelled = bool(r.cancelled, '取消の印')
  const contentWithheld = bool(r.contentWithheld, '中身の印')
  const record = rec(r.record)
  return {
    nutritionRequestId: str(r.nutritionRequestId, '依頼ID'),
    patient: parseIdentityRow(r.patient),
    requestedBy: parseStaff(r.requestedBy),
    finalizedAt: str(r.finalizedAt, '確定の日時'),
    contentWithheld,
    content: cancelled || contentWithheld ? null : parseText(r),
    acceptance: orNull(r.acceptance, parseAcceptance),
    cancelled,
    cancellation: orNull(r.cancellation, parseCancellation),
    acknowledgement: orNull(r.cancellationAcknowledgement, parseAck),
    record: { state: str(record.state, '記録の状態'), finalizedCount: num(record.finalizedCount, '記録の件数'), lastFinalizedAt: orNull(record.lastFinalizedAt, (v) => str(v, '記録の日時')) },
    encounter: orNull(r.encounter, parseEncounter),
  }
}

function parseWorklist(value: unknown): NutritionWorklist {
  const r = rec(value)
  return {
    date: str(r.date, '日付'),
    serverNow: str(r.serverNow, '時点'),
    appointments: list(r.appointments).map((v) => {
      const a = rec(v)
      return {
        appointmentId: str(a.appointmentId, '予約ID'),
        patient: parseIdentityRow(a.patient),
        startsAt: str(a.startsAt, '予約の時刻'),
        appointmentStatus: str(a.appointmentStatus, '予約の状態'),
        encounter: orNull(a.encounter, parseEncounter),
      }
    }),
    requests: list(r.requests).map(parseWorklistRequest),
  }
}

/** 常に今日で読む（date を送らない。14.3）。読むたびに閲覧の記録が残り、無操作の時刻も進むので、時間を決めた自動の読み直しに使わない（NFR-012）。 */
export const fetchNutritionWorklist = (): Promise<ApiResult<NutritionWorklist>> => call('GET', '/api/nutrition-worklist', parseWorklist)

// ---- 依頼を開く・引き受ける・取消を確かめる（7.6） ----

/** 依頼に結び付く栄養指導の記録（nutrition-records.md 7.5・7.7。形は nutritionRecords/api.ts）。 */
export type RequestRecords = LinkedRecords
const parseRecords = parseLinkedRecords

/** 札を決めるときの record の形（14.7。NQ1・医師の面）。 */
export const recordStateOf = (r: Pick<RequestRecords, 'openDraftCount' | 'finalizedCount'>): { recordState: string; finalizedCount: number } => ({
  recordState: r.finalizedCount > 0 ? 'finalized' : r.openDraftCount > 0 ? 'drafting' : 'none',
  finalizedCount: r.finalizedCount,
})

export type NutritionRequestDetail = RequestText & {
  readonly patientId: string
  readonly nutritionRequestId: string
  readonly versionId: string
  readonly serverNow: string
  readonly requestedBy: StaffRef
  readonly finalizedAt: string
  readonly acceptance: Acceptance | null
  readonly cancelled: boolean
  readonly cancellation: Cancellation | null
  readonly acknowledgement: Acknowledgement | null
  readonly records: RequestRecords
}

function parseDetail(value: unknown): NutritionRequestDetail {
  const r = rec(value)
  return {
    ...parseText(r),
    patientId: str(r.patientId, '患者ID'),
    nutritionRequestId: str(r.nutritionRequestId, '依頼ID'),
    versionId: str(r.versionId, '版ID'),
    serverNow: str(r.serverNow, '時点'),
    requestedBy: parseStaff(r.requestedBy),
    finalizedAt: str(r.finalizedAt, '確定の日時'),
    acceptance: orNull(r.acceptance, parseAcceptance),
    cancelled: bool(r.cancelled, '取消の印'),
    cancellation: orNull(r.cancellation, parseCancellation),
    acknowledgement: orNull(r.cancellationAcknowledgement, parseAck),
    records: parseRecords(r.records),
  }
}

const enc = encodeURIComponent

export const fetchNutritionRequest = (id: string, accessReason: string | null): Promise<ApiResult<NutritionRequestDetail>> =>
  call('GET', `/api/nutrition-requests/${enc(id)}${accessReason === null ? '' : `?accessReason=${enc(accessReason)}`}`, parseDetail)

export const acceptNutritionRequest = (id: string, body: { requestId: string; patientId: PatientId; expectedVersionId: string }): Promise<ApiResult<string>> =>
  call('POST', `/api/nutrition-requests/${enc(id)}/accept`, (v) => str(rec(v).acceptedAt, '引き受けの日時'), body)

export const acknowledgeCancellation = (id: string, body: { requestId: string; patientId: PatientId }): Promise<ApiResult<Acknowledgement>> =>
  call('POST', `/api/nutrition-requests/${enc(id)}/cancellation-acknowledgements`, parseAck, body)

// ---- 医師の面（7.5） ----

/** 確定した依頼（この受付の finalized と、ほかの受付で出した earlierOpen の共通の形）。 */
export type FinalizedRequest = RequestText & {
  readonly nutritionRequestId: string
  readonly versionId: string
  readonly requestedBy: StaffRef
  readonly finalizedAt: string
  readonly acceptance: Acceptance | null
  readonly records: RequestRecords
  /** 依頼した医師が今の利用者か（［取消にする］を出すかの補助。許可はサーバーの 403 not-order-author）。 */
  readonly authoredByMe: boolean
}

/** ほかの受付で出した、記録がまだの依頼。encounterId は依頼を出した受付（開いている受付ではない）。取消にはこの値を送る（HZ-533）。 */
export type EarlierRequest = FinalizedRequest & { readonly encounterId: string; readonly serviceDate: string }

export type CancelledRequest = RequestText & {
  readonly nutritionRequestId: string
  readonly versionId: string
  readonly requestedBy: StaffRef
  readonly finalizedAt: string
  readonly acceptance: Acceptance | null
  readonly cause: string
  /** 医師の一覧だけが返す。 */
  readonly reason: string
  readonly cancelledBy: StaffRef
  readonly cancelledAt: string
  /** 結び付いていた記録のうち、確定した後に取消したもの（未確かめの知らせ。HZ-517）。 */
  readonly voidedRecords: LinkedRecords['voided']
}

export type RequestDraft = RequestText & { readonly nutritionRequestId: string; readonly revision: number; readonly lastDraftedAt: string }

export type EncounterNutritionRequests = {
  readonly encounterId: string
  readonly patientId: string
  readonly serverNow: string
  readonly finalized: readonly FinalizedRequest[]
  readonly cancelled: readonly CancelledRequest[]
  readonly myDrafts: readonly RequestDraft[]
  readonly otherDrafts: readonly { readonly nutritionRequestId: string; readonly author: StaffRef }[]
  readonly earlierOpen: readonly EarlierRequest[]
  readonly earlierOpenTruncated: boolean
}

function parseFinalized(value: unknown): FinalizedRequest {
  const r = rec(value)
  return {
    ...parseText(r),
    nutritionRequestId: str(r.nutritionRequestId, '依頼ID'),
    versionId: str(r.versionId, '版ID'),
    requestedBy: parseStaff(r.requestedBy),
    finalizedAt: str(r.finalizedAt, '確定の日時'),
    acceptance: orNull(r.acceptance, parseAcceptance),
    records: parseRecords(r.records),
    authoredByMe: r.authoredByMe === true,
  }
}

export function parseEncounterRequests(value: unknown): EncounterNutritionRequests {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    serverNow: str(r.serverNow, '時点'),
    finalized: list(r.finalized).map(parseFinalized),
    cancelled: list(r.cancelled).map((v) => {
      const c = rec(v)
      return {
        ...parseText(c),
        nutritionRequestId: str(c.nutritionRequestId, '依頼ID'),
        versionId: str(c.versionId, '版ID'),
        requestedBy: parseStaff(c.requestedBy),
        finalizedAt: str(c.finalizedAt, '確定の日時'),
        acceptance: orNull(c.acceptance, parseAcceptance),
        cause: str(c.cause, '取消の区分'),
        reason: str(c.reason, '取消の理由'),
        cancelledBy: parseStaff(c.cancelledBy),
        cancelledAt: str(c.cancelledAt, '取消の日時'),
        voidedRecords: c.records === undefined || c.records === null ? [] : parseRecords(c.records).voided,
      }
    }),
    myDrafts: list(r.myDrafts).map((v) => {
      const d = rec(v)
      return { ...parseText(d), nutritionRequestId: str(d.nutritionRequestId, '依頼ID'), revision: num(d.revision, '下書きの版'), lastDraftedAt: str(d.lastDraftedAt, '保存日時') }
    }),
    otherDrafts: list(r.otherDrafts).map((v) => ({ nutritionRequestId: str(rec(v).nutritionRequestId, '依頼ID'), author: parseStaff(rec(v).author) })),
    earlierOpen: list(r.earlierOpen).map((v) => ({ ...parseFinalized(v), encounterId: str(rec(v).encounterId, '依頼を出した受付'), serviceDate: str(rec(v).serviceDate, '受付の日') })),
    earlierOpenTruncated: bool(r.earlierOpenTruncated, '件数の印'),
  }
}

export const fetchEncounterRequests = (encounterId: string, accessReason: string | null): Promise<ApiResult<EncounterNutritionRequests>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/nutrition-requests${accessReason === null ? '' : `?accessReason=${enc(accessReason)}`}`, parseEncounterRequests)

export const createRequest = (encounterId: string, body: { requestId: string; patientId: string }) =>
  call('POST', `/api/encounters/${enc(encounterId)}/nutrition-requests`, (v) => ({ nutritionRequestId: str(rec(v).nutritionRequestId, '依頼ID'), revision: num(rec(v).revision, '下書きの版') }), body)

export const saveRequest = (id: string, body: RequestText & { patientId: string; encounterId: string; expectedRevision: number }) =>
  call('PUT', `/api/nutrition-requests/${enc(id)}/draft`, (v) => ({ revision: num(rec(v).revision, '下書きの版'), lastDraftedAt: str(rec(v).lastDraftedAt, '保存日時') }), body)

export const finalizeRequest = (id: string, body: { requestId: string; patientId: string; encounterId: string; expectedRevision: number }) =>
  call('POST', `/api/nutrition-requests/${enc(id)}/finalize`, (v) => ({ versionId: str(rec(v).versionId, '版ID'), finalizedAt: str(rec(v).finalizedAt, '確定日時') }), body)

export const discardRequest = (id: string, body: { patientId: string; encounterId: string; expectedRevision: number }) =>
  call('POST', `/api/nutrition-requests/${enc(id)}/discard`, () => null, body)

export type CancelCause = 'mixup' | 'other'

export const cancelRequest = (id: string, body: { requestId: string; patientId: string; encounterId: string; expectedVersionId: string; cause: CancelCause; reason: string }) =>
  call('POST', `/api/nutrition-requests/${enc(id)}/cancel`, (v) => ({ cancelledAt: str(rec(v).cancelledAt, '取消日時') }), body)
