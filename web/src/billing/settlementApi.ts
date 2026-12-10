// 会計の結果の照会と「会計済み」の API（docs/specs/billing-link-m3.md 14.4・14.6・14.9）を呼ぶ口。API の形の正本はその節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 金額は「取得できた・できなかった」を値と別に持ち、取得できなかった金額を 0 円と読む余地を作らない（HZ-130）。合計は作らない（ADR-0006）。
// 書き込みの本文には、いつもこの画面が開いた受付の患者 patientId を入れる（サーバーが照らす。HZ-106）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import type { PatientId } from '../patients/patientId'

function rec(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value as Record<string, unknown>
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function optStr(value: unknown, what: string): string | null {
  if (value === null || value === undefined) return null
  return str(value, what)
}

function staffRef(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: typeof r.displayName === 'string' ? r.displayName : null }
}

/** 照会の結果（14.4 の表）。none は照会がまだない。 */
export type SettlementState = 'none' | 'found' | 'not_found' | 'ambiguous' | 'patient_mismatch' | 'unavailable'

const settlementStates: readonly string[] = ['none', 'found', 'not_found', 'ambiguous', 'patient_mismatch', 'unavailable']

export function isSettlementState(value: unknown): value is SettlementState {
  return typeof value === 'string' && settlementStates.includes(value)
}

/** 金額。取得できなかったときは yen が null（0 で埋めない）。 */
export type Amount = { readonly obtained: true; readonly yen: number } | { readonly obtained: false; readonly yen: null }

function amount(value: unknown): Amount {
  const r = rec(value)
  if (r.obtained === true) {
    if (typeof r.yen !== 'number' || !Number.isSafeInteger(r.yen)) throw new UnexpectedResponseError('金額の形が違います')
    return { obtained: true, yen: r.yen }
  }
  if (r.obtained === false) return { obtained: false, yen: null }
  throw new UnexpectedResponseError('金額の形が違います')
}

export type SettlementInvoice = {
  readonly invoiceNumber: string
  readonly groupInvoiceNumber: string | null
  readonly billed: Amount
  readonly paid: Amount
  readonly unpaid: Amount
}

export type SettlementConfirmation = {
  readonly confirmedAt: string
  readonly confirmedBy: StaffRef
  readonly mode: 'manual' | 'automatic'
}

/** 受付の会計の結果（14.9 の settlement）。 */
export type Settlement = {
  readonly state: SettlementState
  readonly inquiryId: string | null
  readonly inquiredAt: string | null
  readonly inquiredBy: StaffRef | null
  readonly cause: string | null
  readonly candidateCount: number | null
  /** found のときだけ中身がある。ほかは空（別の患者のものかもしれない金額を持たない）。 */
  readonly invoices: readonly SettlementInvoice[]
  readonly confirmation: SettlementConfirmation | null
  readonly canInquire: boolean
  readonly canConfirm: boolean
}

function confirmation(value: unknown): SettlementConfirmation | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  if (r.mode !== 'manual' && r.mode !== 'automatic') throw new UnexpectedResponseError('会計済みの形が違います')
  return { confirmedAt: str(r.confirmedAt, '会計済みにした日時'), confirmedBy: staffRef(r.confirmedBy), mode: r.mode }
}

export function parseSettlement(value: unknown): Settlement {
  const r = rec(value)
  if (!isSettlementState(r.state)) throw new UnexpectedResponseError('会計の結果の形が違います')
  const state = r.state
  if (!Array.isArray(r.invoices)) throw new UnexpectedResponseError('伝票の一覧の形が違います')
  const invoices = r.invoices.map((v) => {
    const i = rec(v)
    return {
      invoiceNumber: str(i.invoiceNumber, '伝票番号'),
      groupInvoiceNumber: optStr(i.groupInvoiceNumber, 'まとめ伝票番号'),
      billed: amount(i.billed),
      paid: amount(i.paid),
      unpaid: amount(i.unpaid),
    }
  })
  // found のほかで伝票が届いたら、形の誤りとして出さない（patient_mismatch などで金額を見せない。14.9）。
  if (state !== 'found' && invoices.length > 0) throw new UnexpectedResponseError('会計の結果の形が違います')
  if (state === 'found' && invoices.length === 0) throw new UnexpectedResponseError('会計の結果の形が違います')
  const actions = Array.isArray(r.allowedActions) ? r.allowedActions : []
  const count = r.candidateCount
  return {
    state,
    inquiryId: optStr(r.inquiryId, '照会の識別子'),
    inquiredAt: optStr(r.inquiredAt, '照会した日時'),
    inquiredBy: r.inquiredBy === null || r.inquiredBy === undefined ? null : staffRef(r.inquiredBy),
    cause: optStr(r.cause, '原因'),
    candidateCount: typeof count === 'number' && Number.isInteger(count) ? count : null,
    invoices,
    confirmation: confirmation(r.confirmation),
    canInquire: actions.includes('inquire'),
    canConfirm: actions.includes('confirm'),
  }
}

function settlementOf(value: unknown): Settlement {
  return parseSettlement(rec(value).settlement)
}

export type InquiryResult = { readonly settlement: Settlement; readonly autoSettleSkipped: string | null }

export function fetchSettlement(encounterId: string): Promise<ApiResult<Settlement>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/settlement`, settlementOf)
}

/** 照会する（読むだけの操作なので二重送信の鍵を持たない。14.4）。 */
export function inquireSettlement(encounterId: string, patientId: PatientId): Promise<ApiResult<InquiryResult>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/settlement-inquiries`, (v) => {
    const r = rec(v)
    return { settlement: parseSettlement(r.settlement), autoSettleSkipped: optStr(r.autoSettleSkipped, '自動の会計済みを見送った理由') }
  }, { patientId })
}

/** 会計済みにする（14.6）。応答は受付の状態と会計済みの記録だけ（金額は返らない。画面は読み直す）。 */
export function confirmSettlement(encounterId: string, patientId: PatientId, inquiryId: string, idempotencyKey: string): Promise<ApiResult<{ readonly status: string }>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/settlement-confirmations`, (v) => ({ status: str(rec(v).status, '受付の状態') }), {
    patientId,
    inquiryId,
    idempotencyKey,
  })
}
