// 記録の API（docs/specs/visit-flow.md 7.2節）と、診察の開始（7.1節）を呼ぶ口。API の形の正本は visit-flow.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつもこの画面が開いた受付の encounterId と、その受付の患者 patientId を入れる（サーバーが照らす。REQ-301 の1、NFR-027 の3）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import type { EncounterStatus } from '../reception/api'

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

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function staffRef(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: typeof r.displayName === 'string' ? r.displayName : null }
}

function encounterStatus(value: unknown): EncounterStatus {
  if (value === 'accepted' || value === 'in_examination' || value === 'examination_finished' || value === 'awaiting_billing' || value === 'cancelled') return value
  throw new UnexpectedResponseError('受付の状態の形が違います')
}

/** SOAP の4欄（REQ-303 の1）。 */
export type Soap = { readonly subjective: string; readonly objective: string; readonly assessment: string; readonly plan: string }

export const soapFields = ['subjective', 'objective', 'assessment', 'plan'] as const
export type SoapField = (typeof soapFields)[number]

/** 欄の名前は記号と言葉の両方で出す（visit-flow.md 14.6節）。 */
export const soapLabels: Record<SoapField, string> = {
  subjective: 'S（患者の訴え）',
  objective: 'O（診察・検査で分かったこと）',
  assessment: 'A（評価）',
  plan: 'P（計画）',
}

/** 4欄の字数の上限（visit-flow.md 5.2節）。 */
export const fieldMaxLength = 20000

export function allBlank(soap: Soap): boolean {
  return soapFields.every((f) => soap[f].trim() === '')
}

function soap(r: Record<string, unknown>): Soap {
  return { subjective: str(r.subjective, 'S'), objective: str(r.objective, 'O'), assessment: str(r.assessment, 'A'), plan: str(r.plan, 'P') }
}

export type FinalizedVersion = Soap & {
  readonly recordId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly author: StaffRef
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly clinicalAt: string
  readonly lastDraftedAt: string
}

export type MyDraft = Soap & {
  readonly recordId: string
  readonly versionNumber: number
  readonly revision: number
  readonly clinicalAt: string
  readonly clinicalAtOutsideServiceDate: boolean
  readonly lastDraftedAt: string
}

export type OtherDraft = { readonly recordId: string; readonly author: StaffRef }

export type EncounterRecords = {
  readonly encounterId: string
  readonly patientId: string
  readonly finalizedVersions: readonly FinalizedVersion[]
  readonly myDrafts: readonly MyDraft[]
  readonly otherDrafts: readonly OtherDraft[]
}

export function fetchRecords(encounterId: string): Promise<ApiResult<EncounterRecords>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/records`, (v) => {
    const r = rec(v)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: str(r.patientId, '患者ID'),
      finalizedVersions: list(r.finalizedVersions).map((x) => {
        const f = rec(x)
        return {
          ...soap(f),
          recordId: str(f.recordId, '記録ID'),
          versionId: str(f.versionId, '版ID'),
          versionNumber: num(f.versionNumber, '版の番号'),
          author: staffRef(f.author),
          finalizedAt: str(f.finalizedAt, '確定日時'),
          finalizedBy: staffRef(f.finalizedBy),
          clinicalAt: str(f.clinicalAt, '診療の日時'),
          lastDraftedAt: str(f.lastDraftedAt, '記録を書いた日時'),
        }
      }),
      myDrafts: list(r.myDrafts).map((x) => {
        const d = rec(x)
        return {
          ...soap(d),
          recordId: str(d.recordId, '記録ID'),
          versionNumber: num(d.versionNumber, '版の番号'),
          revision: num(d.revision, '下書きの版'),
          clinicalAt: str(d.clinicalAt, '診療の日時'),
          clinicalAtOutsideServiceDate: d.clinicalAtOutsideServiceDate === true,
          lastDraftedAt: str(d.lastDraftedAt, '記録を書いた日時'),
        }
      }),
      otherDrafts: list(r.otherDrafts).map((x) => {
        const o = rec(x)
        return { recordId: str(o.recordId, '記録ID'), author: staffRef(o.author) }
      }),
    }
  })
}

export type Started = { readonly status: EncounterStatus; readonly startedNow: boolean; readonly startedBy: StaffRef | null; readonly startedAt: string | null }

/** 診察を始める（7.1節。既に診察中以降なら変えずに成功）。 */
export function startExamination(encounterId: string, patientId: PatientId): Promise<ApiResult<Started>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/start-examination`, (v) => {
    const r = rec(v)
    return {
      status: encounterStatus(r.status),
      startedNow: r.startedNow === true,
      startedBy: isRecord(r.startedBy) ? staffRef(r.startedBy) : null,
      startedAt: typeof r.startedAt === 'string' ? r.startedAt : null,
    }
  }, { patientId })
}

export type Created = { readonly recordId: string; readonly revision: number }

export function createRecord(encounterId: string, patientId: PatientId, requestId: string): Promise<ApiResult<Created>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/records`, (v) => {
    const r = rec(v)
    return { recordId: str(r.recordId, '記録ID'), revision: num(r.revision, '下書きの版') }
  }, { requestId, patientId, recordType: 'physician_soap' })
}

export type Saved = { readonly revision: number; readonly lastDraftedAt: string; readonly clinicalAtOutsideServiceDate: boolean }

export function saveDraft(recordId: string, body: Soap & { patientId: PatientId; encounterId: string; expectedRevision: number; clinicalAt: string }): Promise<ApiResult<Saved>> {
  return call('PUT', `/api/records/${encodeURIComponent(recordId)}/draft`, (v) => {
    const r = rec(v)
    return { revision: num(r.revision, '下書きの版'), lastDraftedAt: str(r.lastDraftedAt, '保存した時刻'), clinicalAtOutsideServiceDate: r.clinicalAtOutsideServiceDate === true }
  }, body)
}

export type Finalized = { readonly versionId: string; readonly versionNumber: number; readonly finalizedAt: string; readonly encounterStatus: EncounterStatus }

export function finalizeRecord(recordId: string, body: { requestId: string; patientId: PatientId; encounterId: string; expectedRevision: number }): Promise<ApiResult<Finalized>> {
  return call('POST', `/api/records/${encodeURIComponent(recordId)}/finalize`, (v) => {
    const r = rec(v)
    return { versionId: str(r.versionId, '版ID'), versionNumber: num(r.versionNumber, '版の番号'), finalizedAt: str(r.finalizedAt, '確定日時'), encounterStatus: encounterStatus(r.encounterStatus) }
  }, body)
}

/** 409 open-draft-exists の、既にある記録の ID。 */
export function existingRecordId(body: Record<string, unknown>): string | null {
  return typeof body.recordId === 'string' ? body.recordId : null
}
