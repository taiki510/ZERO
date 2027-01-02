// 受付の API（docs/specs/visit-flow.md 7.1節）を呼ぶ口。API の形の正本は visit-flow.md 7.1節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつも操作の対象の患者 patientId を入れる（サーバーが受付の患者と照らす。REQ-301 の1）。
import { UnexpectedResponseError } from '../auth/session'
import { parseNextVisitSummary, type NextVisitSummary } from '../nextVisit/api'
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

/**
 * 早すぎる照会を止める待ち（orca-adapter.md 5節）。at は照会できるようになる時刻（見せるだけ）、seconds は応答の時点の残りの秒。
 * 押せるようになる時は、端末の時計でなく seconds からの経過で決める（端末の時計がずれていても片付けられるように。HZ-107）。
 */
export type InquiryWait = { readonly at: string; readonly seconds: number }

/** 待ちを読む。2つの項目は、両方あるか両方とも null（片方だけ・形違いは待ちなしとして扱う。早く押しても、サーバーが 409 で止める）。 */
export function parseInquiryWait(r: Record<string, unknown>): InquiryWait | null {
  const { inquirableAt: at, inquiryWaitSeconds: seconds } = r
  return typeof at === 'string' && typeof seconds === 'number' && Number.isFinite(seconds) && seconds > 0 ? { at, seconds } : null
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
  /** 送った後に変わった印（受付で1つ。来院の状態の側だけに入る。billing-link-m3.md 12.3 の4）。 */
  readonly changedAfterSubmission?: ChangedAfterSubmission | null
  /** レセコンの受付の取消の示し（billing-link-m3.md 12.6）。cancelled_at_receipt は、レセコンの受付を取り消したのに ZERO の受付が取消でない形。 */
  readonly receiptVisitCancellation?: string | null
  /** レセコンの受付の取消の送信の状態（cancelling・cancelled・unknown など）。取消を送っていなければ null。 */
  readonly visitCancellation?: string | null
  /** 照会を待つ間だけ（なければ null）。 */
  readonly inquiryWait?: InquiryWait | null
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
  /** 今の世代の中途データの送信（削除・レセコンで直した の対象。billing-link-m3.md 12.4・12.5）。 */
  readonly submissionId: string | null
  /** 今の世代の削除の状態（deleting・deleted・rejected・unknown・still_present・not_delivered）。削除していなければ null。 */
  readonly deletion: string | null
  /** 削除が deleted のとき、送り直しが要るか（送るものがなければ false）。それ以外は null。 */
  readonly resendRequired: boolean | null
  /** 送った後に取消された病名の数（diseases.md 15.7 の4）。画面には数を出さない（14.9）。 */
  readonly cancelledDiseaseCount: number | null
  /** 最後の試行（画面B の台帳の応答だけ。拒否の符号と、送り直しの窓の「前回の結果」に使う）。受付一覧の行では null。 */
  readonly lastAttempt?: { readonly outcome: string | null; readonly errorCode: string | null; readonly at: string | null } | null
  /** 照会を待つ間だけ（なければ null）。 */
  readonly inquiryWait?: InquiryWait | null
}

/**
 * 送った後に変わった部分（records・prescriptions・diseases・lab_orders・nutrition。billing-link-m3.md 12.3 の4、billing-medical-data.md 12.7）と、
 * 最後の変更の時刻。受付で1つで、来院の状態（state）の側だけに入る。
 */
export type ChangedAfterSubmission = { readonly parts: readonly string[]; readonly lastChangedAt?: string | null }

/** 送った後に変わった印を読む（なければ null）。中途データの状態の側には入らない（サーバーは常に null を返す。PR #934 の動作確認 M1）。 */
export function parseChangedAfterSubmission(value: unknown): ChangedAfterSubmission | null {
  if (typeof value !== 'object' || value === null) return null
  const { parts, lastChangedAt } = value as Record<string, unknown>
  return { parts: Array.isArray(parts) ? parts.filter((x): x is string => typeof x === 'string') : [], lastChangedAt: typeof lastChangedAt === 'string' ? lastChangedAt : null }
}

function deletionStatus(value: unknown): string | null {
  if (typeof value === 'string') return value
  if (typeof value === 'object' && value !== null && typeof (value as Record<string, unknown>).status === 'string') return (value as Record<string, unknown>).status as string
  return null
}

function lastAttemptOf(value: unknown): MedicalDataView['lastAttempt'] {
  if (typeof value !== 'object' || value === null) return null
  const r = value as Record<string, unknown>
  const text = (v: unknown) => (typeof v === 'string' ? v : null)
  return { outcome: text(r.outcome), errorCode: text(r.errorCode), at: text(r.finishedAt) ?? text(r.startedAt) }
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
    submissionId: typeof r.submissionId === 'string' ? r.submissionId : null,
    deletion: deletionStatus(r.deletion),
    resendRequired: typeof r.resendRequired === 'boolean' ? r.resendRequired : null,
    cancelledDiseaseCount: typeof r.cancelledDiseaseCount === 'number' ? r.cancelledDiseaseCount : null,
    lastAttempt: lastAttemptOf(r.lastAttempt),
    inquiryWait: parseInquiryWait(r),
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
    changedAfterSubmission: parseChangedAfterSubmission(r.changedAfterSubmission),
    receiptVisitCancellation: typeof r.receiptVisitCancellation === 'string' ? r.receiptVisitCancellation : null,
    visitCancellation: typeof r.visitCancellation === 'string' ? r.visitCancellation : null,
    inquiryWait: parseInquiryWait(r),
  }
}

/** レセコンの受付の取消の形：取消済み（送る相手の受付がない）か、結果待ち（結果が分かるまで送らない）。どちらでもなければ null（サーバーの送信の条件と同じ。billing-link-m3.md 12.6）。 */
export function receiptVisitStop(b: Pick<BillingView, 'receiptVisitCancellation' | 'visitCancellation'>): 'cancelled' | 'unsettled' | null {
  if (b.receiptVisitCancellation === 'cancelled_at_receipt' || b.visitCancellation === 'cancelled') return 'cancelled'
  return b.visitCancellation === 'cancelling' || b.visitCancellation === 'unknown' ? 'unsettled' : null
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
export type EncounterRow = IdentityRow & NextVisitSummary & {
  readonly encounterId: string
  readonly status: EncounterStatus
  readonly acceptedAt: string
  readonly department: Department
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly billing: BillingView
  /** 記録がすべて取消された「診察終了」「会計待ち」の受付か（#422、record-corrections.md 7.5）。 */
  readonly recordsAllVoided: boolean
  /** 処方箋の対応（docs/specs/prescription-slips.md 17.9）：古い紙の始末が要る・訂正の後の版が刷り待ち。応答に項目がなければ undefined（印を出さない）。 */
  readonly prescriptionSlipSettlementRequired?: boolean
  readonly prescriptionSlipReissueRequired?: boolean
  /** 確定した処方に、確定も破棄もしていない訂正の下書きがあるか（docs/specs/prescriptions-ui.md 14.11）。応答に項目がなければ undefined（「訂正はない」と読まない）。 */
  readonly prescriptionCorrectionInProgress?: boolean
  /** 確定した処方がすべて取消された受付か（同じ節）。出る受付はサーバーが決める。応答に項目がなければ undefined。 */
  readonly prescriptionsAllCancelled?: boolean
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
  /** 遷移の番号（いまの状態の版。戻すときの expectedSequence。reception-list-remaining.md 7.1）。読めなければ null（戻させない）。 */
  readonly statusSequence: number | null
  /** 今戻せるなら、戻す先・要る操作・止め（7.1）。戻せなければ null。 */
  readonly revert: RevertOption | null
  /** 最後の遷移が手での戻しなら、その時刻・職員・戻す前の状態（7.1）。 */
  readonly lastManualRevert: ManualRevertMark | null
  /** この受付の手での戻しの数（確定し直した後も残る。HZ-160）。 */
  readonly manualRevertCount: number
}

/** 戻す先と、要る操作（appointment.manage か record.physician.write）。blockedBy があれば、会計連携の行があって戻せない（7.1）。 */
export type RevertOption = { readonly to: EncounterStatus; readonly operation: string; readonly blockedBy: string | null }

export type ManualRevertMark = { readonly at: string; readonly by: StaffRef; readonly from: EncounterStatus }

/** 状態の表示名（7つの符号すべての有効な名前。reception-list-remaining.md 6.3・7.1）。 */
export type StatusLabels = Readonly<Record<EncounterStatus, string>>

export type EncounterList = {
  readonly serviceDate: string
  readonly serverNow: string
  readonly items: readonly EncounterRow[]
  /** 一覧の版（読み直しの口の knownVersion。7.4）。 */
  readonly listVersion: string | null
  /** 状態の表示名（応答になければ null。既定の名前で出す）。 */
  readonly statusLabels: StatusLabels | null
  /** 見ている職員（担当医の絞り込みの「自分の担当」）。 */
  readonly viewerStaffId: string | null
}

function revertOption(value: unknown): RevertOption | null {
  if (!isRecord(value)) return null
  return { to: encounterStatus(value.to), operation: str(value.operation, '要る操作'), blockedBy: typeof value.blockedBy === 'string' ? value.blockedBy : null }
}

function manualRevertMark(value: unknown): ManualRevertMark | null {
  if (!isRecord(value)) return null
  return { at: str(value.at, '戻した時刻'), by: staffRef(value.by), from: encounterStatus(value.from) }
}

/** 状態の表示名。7つの符号すべてが文字列でなければ null（混ざった名前で出さない）。 */
export function parseStatusLabels(value: unknown): StatusLabels | null {
  if (!isRecord(value)) return null
  const result: Partial<Record<EncounterStatus, string>> = {}
  for (const s of encounterStatuses) {
    const v = value[s]
    if (typeof v !== 'string' || v === '') return null
    result[s] = v
  }
  return result as StatusLabels
}

function count(value: unknown): number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0 ? value : 0
}

function parseEncounterList(v: unknown): EncounterList {
  const r = rec(v)
  return {
    serviceDate: str(r.serviceDate, '診療日'),
    serverNow: str(r.serverNow, 'サーバーの時刻'),
    items: list(r.items).map(parseEncounterRow),
    listVersion: typeof r.listVersion === 'string' ? r.listVersion : null,
    statusLabels: parseStatusLabels(r.statusLabels),
    viewerStaffId: typeof r.viewerStaffId === 'string' ? r.viewerStaffId : null,
  }
}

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
    ...(typeof r.prescriptionSlipSettlementRequired === 'boolean' ? { prescriptionSlipSettlementRequired: r.prescriptionSlipSettlementRequired } : {}),
    ...(typeof r.prescriptionSlipReissueRequired === 'boolean' ? { prescriptionSlipReissueRequired: r.prescriptionSlipReissueRequired } : {}),
    ...(typeof r.prescriptionCorrectionInProgress === 'boolean' ? { prescriptionCorrectionInProgress: r.prescriptionCorrectionInProgress } : {}),
    ...(typeof r.prescriptionsAllCancelled === 'boolean' ? { prescriptionsAllCancelled: r.prescriptionsAllCancelled } : {}),
    appointmentId: typeof r.appointmentId === 'string' ? r.appointmentId : null,
    labDueCount: typeof r.labDueCount === 'number' && Number.isInteger(r.labDueCount) && r.labDueCount >= 0 ? r.labDueCount : null,
    eligibility: parseEligibility(r.eligibility),
    insuranceSelected: typeof r.insuranceSelected === 'boolean' ? r.insuranceSelected : null,
    statusSequence: typeof r.statusSequence === 'number' && Number.isInteger(r.statusSequence) ? r.statusSequence : null,
    revert: revertOption(r.revert),
    lastManualRevert: manualRevertMark(r.lastManualRevert),
    manualRevertCount: count(r.manualRevertCount),
    ...parseNextVisitSummary(r),
  }
}

/** 担当医の候補。userId は利用者ID で、同じ氏名の候補を見分けるときだけ画面に出す（physicianLabel.ts。#1451）。応答になければ null。 */
export type PhysicianCandidate = StaffRef & { readonly userId: string | null }

export type ReceptionOptions = { readonly departments: readonly Department[]; readonly physicians: readonly PhysicianCandidate[] }

function physicianCandidate(value: unknown): PhysicianCandidate {
  const userId = rec(value).userId
  return { ...staffRef(value), userId: typeof userId === 'string' && userId !== '' ? userId : null }
}

/** 1件の受付（visit-flow.md 7.1節）。患者の識別情報は持たない。 */
export type EncounterDetail = NextVisitSummary & {
  readonly encounterId: string
  readonly patientId: PatientId
  /** 診療日（YYYY-MM-DD。Asia/Tokyo）。 */
  readonly serviceDate: string
  readonly acceptedAt: string
  readonly department: Department
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly status: EncounterStatus
  /** 以下は #545（reception-list-remaining.md 7.1）。読めなければ null・0・偽。 */
  readonly statusSequence: number | null
  readonly revert: RevertOption | null
  readonly manualRevertCount: number
  readonly everExaminationFinished: boolean
  /** この受付に残るもの（revert が null なら null）。 */
  readonly openWork: readonly OpenWorkItem[] | null
}

/** 受付に残るもの（種類・下書きか確定か・件数。7.1）。種類は知らない値も隠さずに持つ。 */
export type OpenWorkItem = { readonly kind: string; readonly state: 'draft' | 'finalized'; readonly count: number }

function openWorkItems(value: unknown): readonly OpenWorkItem[] | null {
  if (!Array.isArray(value)) return null
  return value.map((v) => {
    const r = rec(v)
    if (r.state !== 'draft' && r.state !== 'finalized') throw new UnexpectedResponseError('残るものの状態の形が違います')
    if (typeof r.count !== 'number' || !Number.isInteger(r.count) || r.count < 0) throw new UnexpectedResponseError('残るものの件数の形が違います')
    return { kind: str(r.kind, '残るものの種類'), state: r.state, count: r.count }
  })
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
    return { departments: list(r.departments).map(department), physicians: list(r.physicians).map(physicianCandidate) }
  })
}

/** 今日の受付の一覧（M2.5 は今日だけ。serviceDate を渡さず、サーバーの今日に任せる）。 */
export function fetchEncounters(): Promise<ApiResult<EncounterList>> {
  return call('GET', '/api/encounters', parseEncounterList)
}

/** 患者の今日の受付の1件（patient-today-encounters.md 4節）。 */
export type TodayEncounter = {
  readonly encounterId: string
  readonly acceptedAt: string
  readonly department: Department
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly status: EncounterStatus
  /** 予約から作った受付の予約（予約なしの受付は null）。 */
  readonly appointmentId: string | null
}

export type TodayEncounters = { readonly patientId: PatientId; readonly serviceDate: string; readonly items: readonly TodayEncounter[] }

function todayEncounter(value: unknown): TodayEncounter {
  const r = rec(value)
  const acceptedAt = str(r.acceptedAt, '受付時刻')
  if (Number.isNaN(new Date(acceptedAt).getTime())) throw new UnexpectedResponseError('受付時刻の形が違います')
  return {
    encounterId: str(r.encounterId, '受付ID'),
    acceptedAt,
    department: department(r.department),
    attendingPhysician: staffRef(r.attendingPhysician),
    visitKind: visitKind(r.visitKind),
    status: encounterStatus(r.status),
    appointmentId: r.appointmentId === null ? null : str(r.appointmentId, '予約ID'),
  }
}

/**
 * 患者の今日の受付（取消を含む。patient-today-encounters.md 4節）。形の違う行・知らない状態が1つでもあれば全体を失敗にする
 * （その行だけを除くと「受付なし」に見える。7.1 の4）。患者の照らしは呼ぶ側がする（応答を当てる時点の患者と比べる）。
 */
export function fetchTodayEncounters(patientId: PatientId, accessReason: string | null): Promise<ApiResult<TodayEncounters>> {
  const query = accessReason === null ? '' : `?accessReason=${encodeURIComponent(accessReason)}`
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}/encounters/today${query}`, (v) => {
    const r = rec(v)
    const serviceDate = str(r.serviceDate, '診療日')
    if (!/^\d{4}-\d{2}-\d{2}$/.test(serviceDate)) throw new UnexpectedResponseError('診療日の形が違います')
    return { patientId: pid(r.patientId), serviceDate, items: list(r.items).map(todayEncounter) }
  })
}

/** 読み直しの口の応答（7.4）。変わっていなければ一覧を持たない。 */
export type Refreshed = { readonly changed: false; readonly listVersion: string; readonly serverNow: string } | { readonly changed: true; readonly list: EncounterList }

/** 自動の反映の読み直し（7.4。セッションの無操作の時刻を進めない口）。 */
export function refreshEncounters(serviceDate: string, knownVersion: string): Promise<ApiResult<Refreshed>> {
  const query = `serviceDate=${encodeURIComponent(serviceDate)}&knownVersion=${encodeURIComponent(knownVersion)}`
  return call('GET', `/api/encounters/refresh?${query}`, (v): Refreshed => {
    const r = rec(v)
    if (r.changed === false) return { changed: false, listVersion: str(r.listVersion, '一覧の版'), serverNow: str(r.serverNow, 'サーバーの時刻') }
    return { changed: true, list: parseEncounterList(r) }
  })
}

/** 状態の表示名を読む口（7.5）。 */
export function fetchStatusLabels(): Promise<ApiResult<StatusLabels | null>> {
  return call('GET', '/api/reception/status-labels', (v) => parseStatusLabels(rec(v).statusLabels))
}

/** 状態の表示名の設定のキー（6.3）。 */
export const statusLabelsSettingKey = 'reception.status_labels'

/**
 * 状態の表示名の設定のいまの値（GET /api/settings の reception.status_labels の行。settings.read）。
 * labels は保存した名前を既定に重ねた7つ（読めない・既定なら既定の名前）。source は stored・default・failSafe。revision は保存の expectedRevision。
 */
export type StatusLabelsSetting = { readonly labels: StatusLabels | null; readonly source: 'stored' | 'default' | 'failSafe'; readonly revision: number }

export function fetchStatusLabelsSetting(): Promise<ApiResult<StatusLabelsSetting>> {
  return call('GET', '/api/settings', (v): StatusLabelsSetting => {
    const row = list(v).map(rec).find((r) => r.key === statusLabelsSettingKey)
    if (row === undefined) throw new UnexpectedResponseError('状態の表示名の設定がありません')
    const source = row.source
    if (source !== 'stored' && source !== 'default' && source !== 'failSafe') throw new UnexpectedResponseError('設定の出どころの形が違います')
    if (typeof row.revision !== 'number' || !Number.isInteger(row.revision) || row.revision < 0) throw new UnexpectedResponseError('設定の版の形が違います')
    return { labels: row.value === null || row.value === undefined ? null : parseStatusLabels(row.value), source, revision: row.revision }
  })
}

/**
 * 状態の表示名を保存する（PUT /api/settings/reception.status_labels。settings.update。tenant-settings.md 8節の形）。
 * overrides は既定と違う名前だけ。空なら既定に戻す（useDefault）。
 */
export function putStatusLabels(overrides: Partial<Record<EncounterStatus, string>>, expectedRevision: number, reason: string): Promise<ApiResult<{ revision: number }>> {
  const useDefault = Object.keys(overrides).length === 0
  const body = useDefault ? { useDefault: true, expectedRevision, reason } : { value: overrides, useDefault: false, expectedRevision, reason }
  return call('PUT', `/api/settings/${statusLabelsSettingKey}`, (v) => {
    const r = rec(v)
    if (typeof r.revision !== 'number') throw new UnexpectedResponseError('設定の版の形が違います')
    return { revision: r.revision }
  }, body)
}

/** 状態の履歴の1行（7.3）。changedBy は職員なら名前つき、自動なら null。理由は取消と手での戻しだけ。 */
export type StatusTransition = {
  readonly sequence: number
  readonly fromStatus: EncounterStatus | null
  readonly toStatus: EncounterStatus
  readonly cause: string
  readonly changedAt: string
  readonly changedBy: StaffRef | null
  readonly reason: string | null
}

export type StatusHistory = { readonly encounterId: string; readonly patientId: PatientId; readonly transitions: readonly StatusTransition[]; readonly statusLabels: StatusLabels | null }

/** 受付の状態の履歴（7.3。閲覧の記録が残る）。 */
export function fetchStatusHistory(encounterId: string): Promise<ApiResult<StatusHistory>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/status-history`, (v) => {
    const r = rec(v)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: pid(r.patientId),
      statusLabels: parseStatusLabels(r.statusLabels),
      transitions: list(r.transitions).map((t) => {
        const x = rec(t)
        if (typeof x.sequence !== 'number') throw new UnexpectedResponseError('遷移の番号の形が違います')
        return {
          sequence: x.sequence,
          fromStatus: x.fromStatus === null ? null : encounterStatus(x.fromStatus),
          toStatus: encounterStatus(x.toStatus),
          cause: str(x.cause, 'きっかけ'),
          changedAt: str(x.changedAt, '時刻'),
          changedBy: isRecord(x.changedBy) && typeof x.changedBy.staffId === 'string' ? staffRef(x.changedBy) : null,
          reason: typeof x.reason === 'string' ? x.reason : null,
        }
      }),
    }
  })
}

export type RevertBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly fromStatus: EncounterStatus
  readonly toStatus: EncounterStatus
  readonly expectedSequence: number
  readonly reason: string
}

export type Reverted = { readonly encounterId: string; readonly status: EncounterStatus; readonly revertedAt: string; readonly openWork: readonly OpenWorkItem[] }

/** 受付の状態を手で戻す（7.2）。送り直しは同じ requestId と同じ本文で（二重にならない）。 */
export function revertEncounterStatus(encounterId: string, body: RevertBody): Promise<ApiResult<Reverted>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/status-reverts`, (v) => {
    const r = rec(v)
    return { encounterId: str(r.encounterId, '受付ID'), status: encounterStatus(r.status), revertedAt: str(r.revertedAt, '戻した時刻'), openWork: openWorkItems(r.openWork) ?? [] }
  }, body)
}

/** accessReason は、患者を開いたときに選んだ理由（診察画面の読みがそろって付ける。prescriptions-ui.md 14.15）。なければ付けない。 */
export function fetchEncounter(encounterId: string, accessReason: string | null = null): Promise<ApiResult<EncounterDetail>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}${accessReason === null ? '' : `?accessReason=${encodeURIComponent(accessReason)}`}`, (v) => {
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
      statusSequence: typeof r.statusSequence === 'number' && Number.isInteger(r.statusSequence) ? r.statusSequence : null,
      revert: revertOption(r.revert),
      manualRevertCount: count(r.manualRevertCount),
      everExaminationFinished: r.everExaminationFinished === true,
      openWork: openWorkItems(r.openWork),
      ...parseNextVisitSummary(r),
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
