// 会計連携の API（docs/specs/visit-flow.md 7.3節、docs/specs/billing-link.md 7節）を呼ぶ口。API の形の正本はその2つ。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつもこの画面が開いた受付の encounterId と、その受付の患者 patientId を入れる（サーバーが照らす。HZ-106）。
// 連携の状態は、サーバーが返した state をそのまま使い、試行から組み立て直さない（7.3節）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import { parsePreview, type MedicalDataPreview } from './medicalData'
import { parseBillingView, parseChangedAfterSubmission, parseInquiryWait, parseMedicalDataView, type BillingView, type ChangedAfterSubmission, type InquiryWait, type MedicalDataView } from '../reception/api'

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

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

// ---- 型 ----

/** 試行の種類（送信・照会）。 */
export type AttemptMode = 'send' | 'inquire'

/** 試行の結果の分類（billing-link.md 5.2節。結果がなければ null）。 */
export type AttemptOutcome = 'accepted' | 'accepted_with_warning' | 'partial' | 'rejected' | 'auth_failure' | 'other_terminal_in_use' | 'not_delivered' | 'unknown' | 'found' | 'found_different' | 'not_found'

const outcomes: readonly string[] = ['accepted', 'accepted_with_warning', 'partial', 'rejected', 'auth_failure', 'other_terminal_in_use', 'not_delivered', 'unknown', 'found', 'found_different', 'not_found']

export type Attempt = {
  readonly attemptNumber: number
  readonly mode: AttemptMode
  readonly startedAt: string
  readonly finishedAt: string | null
  readonly outcome: AttemptOutcome | null
  readonly errorCode: string | null
  /** 不明の原因（encounter_already_linked など）。 */
  readonly unknownCause: string | null
}

function attempt(value: unknown): Attempt {
  const r = rec(value)
  if (typeof r.attemptNumber !== 'number' || !Number.isInteger(r.attemptNumber)) throw new UnexpectedResponseError('試行の番号の形が違います')
  if (r.mode !== 'send' && r.mode !== 'inquire') throw new UnexpectedResponseError('試行の種類の形が違います')
  const o = r.outcome
  if (o !== null && o !== undefined && (typeof o !== 'string' || !outcomes.includes(o))) throw new UnexpectedResponseError('試行の結果の形が違います')
  return {
    attemptNumber: r.attemptNumber,
    mode: r.mode,
    startedAt: str(r.startedAt, '開始の時刻'),
    finishedAt: optStr(r.finishedAt, '終了の時刻'),
    outcome: (o ?? null) as AttemptOutcome | null,
    errorCode: optStr(r.errorCode, 'レセコンの符号'),
    unknownCause: optStr(r.unknownCause, '不明の原因'),
  }
}

/** 連携の今の状態（visit-flow.md 7.3節の state）。 */
export type BillingState = BillingView & {
  readonly submissionId: string | null
  readonly lastAttempt: Attempt | null
  readonly externalVisitRef: string | null
  readonly serverNow: string
  /** 送った後に変わった印（受付で1つ。billing-link-m3.md 12.3 の4）。中途データの直しの操作（BL-5）の出し分けに使う。 */
  readonly changedAfterSubmission?: ChangedAfterSubmission | null
}

export function parseState(value: unknown): BillingState {
  const r = rec(value)
  const last = r.lastAttempt === null || r.lastAttempt === undefined ? null : attempt(r.lastAttempt)
  const view = parseBillingView(r)
  return {
    ...view,
    // 不明の原因は状態の最後の試行から読む（billing-link-m3-ui.md 10節の5）。
    unknownCause: view.status === 'unknown' ? (last?.unknownCause ?? view.unknownCause) : null,
    submissionId: optStr(r.submissionId, '送信の識別子'),
    lastAttempt: last,
    externalVisitRef: optStr(r.externalVisitRef, 'レセコンの受付'),
    serverNow: str(r.serverNow, 'サーバーの時刻'),
    changedAfterSubmission: parseChangedAfterSubmission(r.changedAfterSubmission),
  }
}

/** 受付の結び付け（画面B に出す中身。billing-link-m3-ui.md 6.2・10節の2）。 */
/** linkedBy は、背景の処理の自動の送信の受理が足した結び付けでは null（職員がいない。billing-automation.md、ADR-0038 決定4）。 */
export type VisitLink = { readonly externalVisitRef: string; readonly owner: 'zero' | 'receipt_system'; readonly linkedAt: string; readonly linkedBy: StaffRef | null }

export type Ledger = {
  readonly state: BillingState
  readonly attempts: readonly Attempt[]
  readonly visitLink: VisitLink | null
  /** 中途データの送信の状態（billing-medical-data.md 6.3。来院の送信の状態とまとめない）。古い応答では null。 */
  readonly medicalData?: MedicalDataView | null
  /** 中途データの削除の送信（最大の世代の分。billing-link-m3.md 14節の10）。削除の照会・送り直しに使う。なければ null。 */
  readonly medicalDataDeletion?: { readonly submissionId: string; readonly inquiryWait: InquiryWait | null } | null
  /**
   * ［レセコンで直した］の前に職員が見た内容の印（billing-link-m3.md 12.5。#1327）。記録の本文にそのまま入れる。中身を読まず、画面・ログに出さない。
   * 送信がない・読めないときは null（押せない形にする）。state の中には入らない（操作の応答で state だけを差し替えても、印は表より新しくならない）。
   */
  readonly correctionContentsVersion: string | null
}

function deletionOf(value: unknown): { submissionId: string; inquiryWait: InquiryWait | null } | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { submissionId: str(r.submissionId, '削除の送信の識別子'), inquiryWait: parseInquiryWait(r) }
}

const seenVersionOf = (value: unknown): string | null => (typeof value === 'string' && value !== '' ? value : null)

function visitLink(value: unknown): VisitLink | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  const by = r.linkedBy === null || r.linkedBy === undefined ? null : rec(r.linkedBy)
  if (r.owner !== 'zero' && r.owner !== 'receipt_system') throw new UnexpectedResponseError('結び付けの持ち主の形が違います')
  return {
    externalVisitRef: str(r.externalVisitRef, 'レセコンの受付'),
    owner: r.owner,
    linkedAt: str(r.linkedAt, '結び付けた日時'),
    linkedBy: by === null ? null : { staffId: str(by.staffId, '職員ID'), displayName: typeof by.displayName === 'string' ? by.displayName : null },
  }
}

/** レセコンの患者番号の対応（visit-flow.md 7.3節、orca-adapter.md 4.6）。 */
export type PatientLink = {
  readonly externalPatientNumber: string
  readonly linkedAt: string
  readonly linkedBy: StaffRef
  /** 対応づけたときに、レセコンの患者と照らして合ったか（matched）、照らし終えていないか（not_verified）。 */
  readonly verification: 'matched' | 'not_verified'
}

function patientLink(value: unknown): PatientLink | null {
  if (value === null) return null
  const r = rec(value)
  const by = rec(r.linkedBy)
  return {
    externalPatientNumber: str(r.externalPatientNumber, 'レセコンの患者番号'),
    linkedAt: str(r.linkedAt, '対応づけた日時'),
    linkedBy: { staffId: str(by.staffId, '職員ID'), displayName: typeof by.displayName === 'string' ? by.displayName : null },
    // 「確かめた」と読めるのは matched のときだけ。ほかの値は未確認として出す（取り違えの見逃しを防ぐ側に倒す）。
    verification: r.verification === 'matched' ? 'matched' : 'not_verified',
  }
}

/** レセコンの患者番号の形（billing-link.md 5.1節。半角の英数字1〜20文字）。 */
export const externalNumberPattern = /^[0-9A-Za-z]{1,20}$/

/** 入力を、全角の英数字は半角にして見せる（visit-flow.md 14.8節）。前後の空白は除く。それ以外は直さない（形の確かめは別）。 */
export function normalizeExternalNumber(value: string): string {
  return value.replace(/[０-９Ａ-Ｚａ-ｚ]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 0xfee0)).trim()
}

// ---- 呼び出し ----

export function fetchLedger(encounterId: string): Promise<ApiResult<Ledger>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/billing-submissions`, (v) => {
    const r = rec(v)
    const link = visitLink(r.visitLink)
    // 会計連携の形と結び付けの有無は、台帳の応答の値で決める（サーバーが受付ごとに決める。10節の2）。
    const state = { ...parseState(r.state), mode: r.mode === 'receipt_visit_link' ? ('receipt_visit_link' as const) : ('submission' as const), linked: link !== null }
    return { state, attempts: list(r.attempts).map(attempt), visitLink: link, medicalData: parseMedicalDataView(r.medicalData), medicalDataDeletion: deletionOf(r.medicalDataDeletion), correctionContentsVersion: seenVersionOf(r.correctionContentsVersion) }
  })
}

export function fetchLink(patientId: PatientId): Promise<ApiResult<PatientLink | null>> {
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}/receipt-system-link`, patientLink)
}

/**
 * 対応づける。confirmedPatientNumber は、確かめの画面に出した ZERO の患者番号（帯2と同じ値。7.3節）。
 * sexNotComparedConfirmed は、サーバーが「性別を比べられない」と答えた後に、職員が確かめの欄を入れたときだけ付ける（orca-adapter.md 4.3）。
 */
export function linkPatient(patientId: PatientId, externalPatientNumber: string, confirmedPatientNumber: string, sexNotComparedConfirmed: boolean): Promise<ApiResult<PatientLink | null>> {
  const body = { externalPatientNumber, confirmedPatientNumber }
  return call('POST', `/api/patients/${encodeURIComponent(patientId)}/receipt-system-link`, patientLink, sexNotComparedConfirmed ? { ...body, sexNotComparedConfirmed: true } : body)
}

export function submit(encounterId: string, patientId: PatientId, idempotencyKey: string): Promise<ApiResult<BillingState>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/billing-submissions`, parseState, { idempotencyKey, patientId })
}

export function inquire(submissionId: string, patientId: PatientId, encounterId: string, attemptKey: string): Promise<ApiResult<BillingState>> {
  return call('POST', `/api/billing-submissions/${encodeURIComponent(submissionId)}/inquiries`, parseState, { attemptKey, patientId, encounterId })
}

export function resend(submissionId: string, patientId: PatientId, encounterId: string, attemptKey: string): Promise<ApiResult<BillingState>> {
  return call('POST', `/api/billing-submissions/${encodeURIComponent(submissionId)}/resends`, parseState, { attemptKey, patientId, encounterId })
}

/** 応答の中身は使わない（操作の後に状態を読み直す）。 */
const ignoreBody = (): null => null

/** 中途データの削除（billing-link-m3.md 12.4。BL-5）。鍵は確かめの窓を開くたびに作り、結果が分かるまで作り直さない。 */
export function deleteMedicalData(submissionId: string, patientId: PatientId, encounterId: string, idempotencyKey: string): Promise<ApiResult<null>> {
  return call('POST', `/api/billing-submissions/${encodeURIComponent(submissionId)}/deletions`, ignoreBody, { patientId, encounterId, idempotencyKey })
}

/**
 * 「レセコンで直した」の記録（billing-link-m3.md 12.5。kind = fixed_at_receipt）。expectedCorrectionContentsVersion は、窓を開いた時点の台帳の印
 * （職員が見た内容）。送る直前に読み直した値を入れない（見ていない後の訂正まで「直した」になる。HZ-111）。
 */
export function recordFixedAtReceipt(
  encounterId: string,
  patientId: PatientId,
  submissionId: string,
  idempotencyKey: string,
  expectedCorrectionContentsVersion: string,
): Promise<ApiResult<null>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/billing-manual-resolutions`, ignoreBody, {
    patientId,
    kind: 'fixed_at_receipt',
    submissionId,
    idempotencyKey,
    expectedCorrectionContentsVersion,
  })
}

/**
 * 中途データの下見（billing-medical-data.md 6.1）。患者の内容を返すので、患者を開いたときに選んだ開く理由があれば付ける（#1039）。
 * 理由が要るのに付いていなければ 403 access-reason-required（ForbiddenError の reasonRequired）。
 */
export function fetchMedicalDataPreview(encounterId: string, accessReason: string | null): Promise<ApiResult<MedicalDataPreview>> {
  const query = accessReason === null ? '' : `?accessReason=${encodeURIComponent(accessReason)}`
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/medical-data-preview${query}`, parsePreview)
}

/** 応答の中途データの状態。形が読めなければ「結果が分からない」として扱う（呼ぶ側が同じ鍵で確かめ直す）。 */
function sentState(value: unknown): MedicalDataView {
  const view = parseMedicalDataView(value)
  if (view === null) throw new UnexpectedResponseError('中途データの状態の形が違います')
  return view
}

/**
 * 中途データの送信（billing-medical-data.md 6.1。replacesSubmissionId があれば新しい世代。billing-link-m3.md 12.4）。
 * expectedContentsVersion は、窓に出した下見の印（職員が見た内容）。開く前の下見や、送る直前に読み直した値を入れない。
 */
export function submitMedicalData(
  encounterId: string,
  patientId: PatientId,
  idempotencyKey: string,
  expectedContentsVersion: string,
  replacesSubmissionId: string | null,
): Promise<ApiResult<MedicalDataView>> {
  const body = { idempotencyKey, patientId, expectedContentsVersion }
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/medical-data-submissions`, sentState, replacesSubmissionId === null ? body : { ...body, replacesSubmissionId })
}

/** 同じ世代の中途データの送り直し（前に送った明細をそのまま送る。今の内容と違えばサーバーが 409 source-changed-since-submission で止める）。 */
export function resendSameMedicalData(submissionId: string, patientId: PatientId, encounterId: string, attemptKey: string): Promise<ApiResult<MedicalDataView>> {
  return call('POST', `/api/billing-submissions/${encodeURIComponent(submissionId)}/resends`, sentState, { attemptKey, patientId, encounterId })
}

/** 中途データ・中途データの削除の照会（結果は使わず、状態を読み直す）。 */
export function inquireMedicalData(submissionId: string, patientId: PatientId, encounterId: string, attemptKey: string): Promise<ApiResult<null>> {
  return call('POST', `/api/billing-submissions/${encodeURIComponent(submissionId)}/inquiries`, ignoreBody, { attemptKey, patientId, encounterId })
}

/** 中途データの削除の送り直し（billing-link-m3.md 12.4。submissionId は削除の送信）。 */
export function resendDeletion(submissionId: string, patientId: PatientId, encounterId: string, attemptKey: string): Promise<ApiResult<null>> {
  return call('POST', `/api/billing-submissions/${encodeURIComponent(submissionId)}/resends`, ignoreBody, { attemptKey, patientId, encounterId })
}

/** 409 same-day-visit-already-submitted の、同じ患者の別の受付（なければ null。別の患者の受付はサーバーが返さない）。 */
export function sameDayEncounterOf(body: Record<string, unknown>): string | null {
  return typeof body.encounterId === 'string' ? body.encounterId : null
}
