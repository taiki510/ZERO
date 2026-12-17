// 患者の保険（docs/specs/insurance.md 5節）を画面Cの節I（13.4節）から呼ぶ口。API の形の正本は insurance.md 5節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みのパスの患者と本文の patientId は、呼ぶ側が渡す開いた回の患者（PatientRef）の値で、ここでは組み立て直さない（13.6節）。
import { UnexpectedResponseError } from '../../auth/session'
import { call, type ApiResult, type PatientId, type StaffRef } from '../api'
import { parsePatientId } from '../patientId'
import type { InsuranceKind, VerificationMethod } from '../../reception/insuranceApi'

export type { InsuranceKind, VerificationMethod }

/** 版の項目（4.2節）。値のない項目は null。 */
export const insuranceFieldKeys = ['insurerNumber', 'insuredSymbol', 'insuredNumber', 'insuredBranch', 'insuredRelationship', 'payerNumber', 'recipientNumber', 'validFrom', 'validTo'] as const
export type InsuranceFieldKey = (typeof insuranceFieldKeys)[number]
export type InsuranceFields = { readonly [K in InsuranceFieldKey]: string | null }

export type ChangeKind = 'created' | 'updated' | 'retracted'

export type ReviewAcknowledgement = { readonly acknowledgedAt: string; readonly acknowledgedBy: StaffRef }

export type InsuranceVersion = InsuranceFields & {
  readonly versionId: string
  readonly version: number
  readonly changeKind: ChangeKind
  readonly status: 'active' | 'retracted'
  readonly reason: string | null
  readonly recordedAt: string
  readonly recordedBy: StaffRef
  readonly reviewAcknowledgement: ReviewAcknowledgement | null
  /** 前の版から変わった項目（履歴の版だけ。版1は空）。 */
  readonly changedFields: readonly string[]
}

export type InsuranceVerification = { readonly verifiedOn: string; readonly method: string; readonly recordedAt: string; readonly recordedBy: StaffRef }

export type PatientInsurance = {
  readonly insuranceId: string
  readonly kind: InsuranceKind
  readonly current: InsuranceVersion
  readonly lastVerification: InsuranceVerification | null
  /** 版（新しい順）と確かめの記録（新しい順）。include=history で読んだときだけ。 */
  readonly history: { readonly versions: readonly InsuranceVersion[]; readonly verifications: readonly InsuranceVerification[] } | null
}

export type InsuranceList = { readonly patientId: PatientId; readonly insurances: readonly PatientInsurance[] }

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

function optStr(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function staff(value: unknown): StaffRef {
  const s = rec(value)
  return { staffId: str(s.staffId, '職員ID'), displayName: optStr(s.displayName) }
}

function kind(value: unknown): InsuranceKind {
  if (value === 'medical' || value === 'public_expense') return value
  throw new UnexpectedResponseError('保険の種類の形が違います')
}

function changeKind(value: unknown): ChangeKind {
  if (value === 'created' || value === 'updated' || value === 'retracted') return value
  throw new UnexpectedResponseError('版の種類の形が違います')
}

function status(value: unknown): 'active' | 'retracted' {
  if (value === 'active' || value === 'retracted') return value
  throw new UnexpectedResponseError('版の状態の形が違います')
}

function parseVersion(value: unknown): InsuranceVersion {
  const v = rec(value)
  const fields = Object.fromEntries(insuranceFieldKeys.map((k) => [k, optStr(v[k])])) as InsuranceFields
  if (typeof v.version !== 'number') throw new UnexpectedResponseError('版の番号の形が違います')
  const ack = isRecord(v.reviewAcknowledgement) ? { acknowledgedAt: str(v.reviewAcknowledgement.acknowledgedAt, '確かめた日時'), acknowledgedBy: staff(v.reviewAcknowledgement.acknowledgedBy) } : null
  return {
    ...fields,
    versionId: str(v.versionId, '版ID'),
    version: v.version,
    changeKind: changeKind(v.changeKind),
    status: status(v.status),
    reason: optStr(v.reason),
    recordedAt: str(v.recordedAt, '記録の日時'),
    recordedBy: staff(v.recordedBy),
    reviewAcknowledgement: ack,
    changedFields: Array.isArray(v.changedFields) ? v.changedFields.filter((f): f is string => typeof f === 'string') : [],
  }
}

function parseVerification(value: unknown): InsuranceVerification {
  const v = rec(value)
  return { verifiedOn: str(v.verifiedOn, '確かめた日'), method: str(v.method, '方法'), recordedAt: str(v.recordedAt, '記録の日時'), recordedBy: staff(v.recordedBy) }
}

export function parseInsuranceList(value: unknown): InsuranceList {
  const r = rec(value)
  const patientId = parsePatientId(r.patientId)
  if (patientId === null) throw new UnexpectedResponseError('患者IDの形が違います')
  return {
    patientId,
    insurances: list(r.insurances).map((item) => {
      const i = rec(item)
      const h = isRecord(i.history) ? i.history : null
      return {
        insuranceId: str(i.insuranceId, '保険ID'),
        kind: kind(i.kind),
        current: parseVersion(i.currentVersion),
        lastVerification: i.lastVerification === null || i.lastVerification === undefined ? null : parseVerification(i.lastVerification),
        history: h === null ? null : { versions: list(h.versions).map(parseVersion), verifications: list(h.verifications).map(parseVerification) },
      }
    }),
  }
}

/** 節Iの読み（5.6節）。いつも include=history で読む（13.4節。閲覧の記録は include によらず1回）。開く理由は開いた回の値。 */
export function readInsurances(patientId: PatientId, accessReason: string | null): Promise<ApiResult<InsuranceList>> {
  const query = new URLSearchParams({ include: 'history' })
  if (accessReason !== null) query.set('accessReason', accessReason)
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}/insurances?${query.toString()}`, parseInsuranceList)
}

/** 書き込みの応答（5.8節）。番号・期間は返らない（読み直して出す）。 */
export type WriteResult = { readonly insuranceId: string; readonly versionId: string; readonly version: number; readonly recordedBy: StaffRef }

function parseWrite(value: unknown): WriteResult {
  const r = rec(value)
  const v = rec(r.version)
  if (typeof v.version !== 'number') throw new UnexpectedResponseError('版の番号の形が違います')
  return { insuranceId: str(r.insuranceId, '保険ID'), versionId: str(v.versionId, '版ID'), version: v.version, recordedBy: staff(v.recordedBy) }
}

/** 送る項目（全項目。値のない項目は null）。 */
export type FieldsBody = { readonly [K in InsuranceFieldKey]: string | null }

export type RecordBody = FieldsBody & { readonly patientId: PatientId; readonly requestId: string; readonly kind: InsuranceKind }
export type CorrectBody = FieldsBody & { readonly patientId: PatientId; readonly expectedVersionId: string; readonly reason: string | null }
export type RetractBody = { readonly patientId: PatientId; readonly expectedVersionId: string; readonly reason: string }
export type VerifyBody = { readonly patientId: PatientId; readonly requestId: string; readonly verifiedOn: string; readonly method: VerificationMethod }

const base = (patientId: PatientId) => `/api/patients/${encodeURIComponent(patientId)}/insurances`

export function recordInsurance(patientId: PatientId, body: RecordBody): Promise<ApiResult<WriteResult>> {
  return call('POST', base(patientId), parseWrite, body)
}

export function correctInsurance(patientId: PatientId, insuranceId: string, body: CorrectBody): Promise<ApiResult<WriteResult>> {
  return call('POST', `${base(patientId)}/${encodeURIComponent(insuranceId)}/versions`, parseWrite, body)
}

export function retractInsurance(patientId: PatientId, insuranceId: string, body: RetractBody): Promise<ApiResult<WriteResult>> {
  return call('POST', `${base(patientId)}/${encodeURIComponent(insuranceId)}/retraction`, parseWrite, body)
}

export function verifyInsurance(patientId: PatientId, insuranceId: string, body: VerifyBody): Promise<ApiResult<{ readonly verificationId: string }>> {
  return call('POST', `${base(patientId)}/${encodeURIComponent(insuranceId)}/verifications`, (v) => ({ verificationId: str(rec(v).verificationId, '確かめの記録ID') }), body)
}

export function acknowledgeInsuranceReview(patientId: PatientId, insuranceId: string, versionId: string): Promise<ApiResult<ReviewAcknowledgement>> {
  return call(
    'POST',
    `${base(patientId)}/${encodeURIComponent(insuranceId)}/versions/${encodeURIComponent(versionId)}/review-acknowledgement`,
    (v) => {
      const r = rec(v)
      return { acknowledgedAt: str(r.acknowledgedAt, '確かめた日時'), acknowledgedBy: staff(r.acknowledgedBy) }
    },
    {},
  )
}
