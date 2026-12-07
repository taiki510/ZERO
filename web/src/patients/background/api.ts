// アレルギー・既往歴・他院の処方薬の API（docs/specs/patient-background.md 6・7節）を呼ぶ口。API の形の正本は設計メモ。
// 読む口は AbortController で取り消せる（8.1節の20秒の時間切れ）。自動の読み直し（refresh）は、人の口の応答の openToken を
// 見出し X-Zero-Open-Token に付ける（URL に入れない）。応答は使う項目だけを確かめて型にし、形が違えば UnexpectedResponseError にする。
import { requestToken, UnauthorizedError, UnexpectedResponseError } from '../../auth/session'
import { call, ForbiddenError, NetworkError, parseStaff, problemPrefix, type ApiResult, type PatientId, type StaffRef } from '../api'
import { parsePatientId } from '../patientId'

export type Category = 'drug' | 'food' | 'other'
export const categoryOrder: readonly Category[] = ['drug', 'food', 'other']
export const categoryLabels: Record<Category, string> = { drug: '薬', food: '食物', other: 'その他' }

export type MedicalSection = 'medical_history' | 'outside_medication'

export const sourceLabels: Record<string, string> = {
  self_report: '本人の申告',
  family_report: '家族の申告',
  medication_notebook: 'お薬手帳',
  referral_letter: '紹介状',
  online_eligibility: 'オンライン資格確認',
  other: 'その他',
}
/** アレルギーの「なし」では online_eligibility を選ばせない（4.5節）。 */
export const allergySources = ['self_report', 'family_report', 'medication_notebook', 'referral_letter', 'other'] as const
export const medicalSources = ['self_report', 'family_report', 'medication_notebook', 'referral_letter', 'online_eligibility', 'other'] as const

export type NoneConfirmation = {
  readonly stateEventId: string
  readonly confirmedAt: string
  readonly confirmedOn: string
  readonly confirmedBy: StaffRef
  readonly source: string
  readonly lastCheckedOn: string | null
}

export type AllergyEntry = {
  readonly entryId: string
  readonly versionId: string
  readonly version: number
  readonly cause: string
  readonly symptom: string | null
  readonly recordedAt: string
  readonly recordedBy: StaffRef
}

export type AllergyCategory = {
  readonly category: Category
  readonly status: 'present' | 'none_confirmed' | 'unconfirmed'
  readonly stateEventId: string | null
  readonly noneConfirmation: NoneConfirmation | null
  readonly entries: readonly AllergyEntry[]
}

export type LinkedAllergy = { readonly patientId: PatientId; readonly patientNumber: string; readonly allergyInVisibleScope: 'present' | 'not_present' | 'unreadable' }

export type Overall = 'present' | 'unconfirmed' | 'none_confirmed' | 'none_confirmed_in_visible_scope'

export type Allergies = {
  readonly patientId: PatientId
  readonly visibleCategories: readonly Category[]
  readonly hiddenCategories: readonly Category[]
  readonly summary: {
    readonly overall: Overall
    readonly presentCategories: readonly Category[]
    readonly unconfirmedCategories: readonly Category[]
    readonly oldestConfirmedOn: string | null
  }
  readonly categories: readonly AllergyCategory[]
  readonly linkedPatients: readonly LinkedAllergy[]
  readonly history: readonly HistoryItem[] | null
  readonly openToken: string | null
}

export type MedicalEntry = {
  readonly entryId: string
  readonly versionId: string
  readonly version: number
  readonly conditionName: string | null
  readonly period: string | null
  readonly note: string | null
  readonly drugName: string | null
  readonly dosage: string | null
  readonly prescriber: { readonly kind: 'institution' | 'otc_supplement'; readonly name: string | null } | null
  readonly source: string
  readonly endedPeriod: string | null
  readonly lastCheckedOn: string | null
  readonly discontinuedOn: string | null
  readonly discontinuedBy: StaffRef | null
  readonly recordedAt: string
  readonly recordedBy: StaffRef
}

export type MedicalSectionState = {
  readonly status: 'present' | 'active_present' | 'none_confirmed' | 'unconfirmed'
  readonly stateEventId: string | null
  readonly noneConfirmation: NoneConfirmation | null
  readonly entries: readonly MedicalEntry[]
  readonly discontinuedEntries: readonly MedicalEntry[]
}

export type MedicalBackground = {
  readonly patientId: PatientId
  readonly medicalHistory: MedicalSectionState
  readonly outsideMedications: MedicalSectionState
  readonly history: readonly HistoryItem[] | null
  readonly openToken: string | null
}

/** 履歴の1行（7.1節の include=history）。表示に使う項目だけ。 */
export type HistoryItem = {
  readonly kind: 'entry_version' | 'state_event'
  readonly group: string
  readonly entryId: string | null
  readonly version: number | null
  readonly changeKind: string | null
  readonly eventKind: string | null
  readonly text: string
  readonly retractionReason: string | null
  readonly source: string | null
  readonly recordedAt: string
  readonly recordedBy: StaffRef
}

// ---- 形の確かめ ----

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function optStr(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function num(value: unknown, what: string): number {
  if (typeof value !== 'number') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function oneOf<T extends string>(value: unknown, allowed: readonly T[], what: string): T {
  if (typeof value !== 'string' || !(allowed as readonly string[]).includes(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value as T
}

function pid(value: unknown): PatientId {
  const id = parsePatientId(value)
  if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
  return id
}

const categories = (value: unknown) => list(value).map((c) => oneOf(c, categoryOrder, '分類'))

function parseNone(value: unknown): NoneConfirmation | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return {
    stateEventId: str(r.stateEventId, '台帳の行'),
    confirmedAt: str(r.confirmedAt, '確認の日時'),
    confirmedOn: str(r.confirmedOn, '確認日'),
    confirmedBy: parseStaff(r.confirmedBy),
    source: str(r.source, '出どころ'),
    lastCheckedOn: optStr(r.lastCheckedOn),
  }
}

function parseHistory(value: unknown): HistoryItem[] | null {
  if (value === null || value === undefined) return null
  return list(value).map((v) => {
    const r = rec(v)
    const kind = oneOf(r.kind, ['entry_version', 'state_event'] as const, '履歴の種類')
    const group = optStr(r.category) ?? optStr(r.section) ?? ''
    const prescriber = isRecord(r.prescriber) ? (r.prescriber.kind === 'institution' ? `処方元：${optStr(r.prescriber.name) ?? ''}` : '処方元：市販薬・サプリメント') : null
    const text =
      kind === 'state_event'
        ? ''
        : [optStr(r.cause), optStr(r.symptom) === null ? null : `症状：${optStr(r.symptom)}`, optStr(r.conditionName), optStr(r.period), optStr(r.note), optStr(r.drugName), optStr(r.dosage), prescriber, optStr(r.endedPeriod) === null ? null : `終了の時期：${optStr(r.endedPeriod)}`]
            .filter((x): x is string => x !== null && x !== '')
            .join('　')
    return {
      kind,
      group,
      entryId: optStr(r.entryId),
      version: typeof r.version === 'number' ? r.version : null,
      changeKind: optStr(r.changeKind),
      eventKind: optStr(r.eventKind),
      text,
      retractionReason: optStr(r.retractionReason),
      source: optStr(r.source),
      recordedAt: str(r.recordedAt, '記録の日時'),
      recordedBy: parseStaff(r.recordedBy),
    }
  })
}

export function parseAllergies(value: unknown): Allergies {
  const r = rec(value)
  const s = rec(r.summary)
  return {
    patientId: pid(r.patientId),
    visibleCategories: categories(r.visibleCategories),
    hiddenCategories: categories(r.hiddenCategories),
    summary: {
      overall: oneOf(s.overall, ['present', 'unconfirmed', 'none_confirmed', 'none_confirmed_in_visible_scope'] as const, 'まとめ'),
      presentCategories: categories(s.presentCategories),
      unconfirmedCategories: categories(s.unconfirmedCategories),
      oldestConfirmedOn: optStr(s.oldestConfirmedOn),
    },
    categories: list(r.categories).map((c) => {
      const x = rec(c)
      return {
        category: oneOf(x.category, categoryOrder, '分類'),
        status: oneOf(x.status, ['present', 'none_confirmed', 'unconfirmed'] as const, '状態'),
        stateEventId: optStr(x.stateEventId),
        noneConfirmation: parseNone(x.noneConfirmation),
        entries: list(x.entries).map((e) => {
          const y = rec(e)
          return {
            entryId: str(y.entryId, '件'),
            versionId: str(y.versionId, '版'),
            version: num(y.version, '版の番号'),
            cause: str(y.cause, '原因'),
            symptom: optStr(y.symptom),
            recordedAt: str(y.recordedAt, '記録の日時'),
            recordedBy: parseStaff(y.recordedBy),
          }
        }),
      }
    }),
    linkedPatients: list(r.linkedPatients).map((l) => {
      const x = rec(l)
      return {
        patientId: pid(x.patientId),
        patientNumber: str(x.patientNumber, '患者番号'),
        allergyInVisibleScope: oneOf(x.allergyInVisibleScope, ['present', 'not_present', 'unreadable'] as const, '相手の印'),
      }
    }),
    history: parseHistory(r.history),
    openToken: optStr(r.openToken),
  }
}

function parseMedicalEntry(value: unknown): MedicalEntry {
  const y = rec(value)
  const p = isRecord(y.prescriber) ? { kind: oneOf(y.prescriber.kind, ['institution', 'otc_supplement'] as const, '処方元'), name: optStr(y.prescriber.name) } : null
  return {
    entryId: str(y.entryId, '件'),
    versionId: str(y.versionId, '版'),
    version: num(y.version, '版の番号'),
    conditionName: optStr(y.conditionName),
    period: optStr(y.period),
    note: optStr(y.note),
    drugName: optStr(y.drugName),
    dosage: optStr(y.dosage),
    prescriber: p,
    source: str(y.source, '出どころ'),
    endedPeriod: optStr(y.endedPeriod),
    lastCheckedOn: optStr(y.lastCheckedOn),
    discontinuedOn: optStr(y.discontinuedOn),
    discontinuedBy: y.discontinuedBy === undefined || y.discontinuedBy === null ? null : parseStaff(y.discontinuedBy),
    recordedAt: str(y.recordedAt, '記録の日時'),
    recordedBy: parseStaff(y.recordedBy),
  }
}

function parseMedicalSection(value: unknown, outside: boolean): MedicalSectionState {
  const x = rec(value)
  return {
    status: oneOf(x.status, ['present', 'active_present', 'none_confirmed', 'unconfirmed'] as const, '状態'),
    stateEventId: optStr(x.stateEventId),
    noneConfirmation: parseNone(x.noneConfirmation),
    entries: list(outside ? x.activeEntries : x.entries).map(parseMedicalEntry),
    discontinuedEntries: outside ? list(x.discontinuedEntries).map(parseMedicalEntry) : [],
  }
}

export function parseMedical(value: unknown): MedicalBackground {
  const r = rec(value)
  return {
    patientId: pid(r.patientId),
    medicalHistory: parseMedicalSection(r.medicalHistory, false),
    outsideMedications: parseMedicalSection(r.outsideMedications, true),
    history: parseHistory(r.history),
    openToken: optStr(r.openToken),
  }
}

// ---- 読む口 ----

export type ReadKind = 'allergies' | 'medical-background'

/** 読む口の結果。失敗は種類だけ（画面は「読み込めなかった」に替える）。 */
export type ReadResult<T> = { ok: true; value: T } | { ok: false; refreshForbidden: boolean }

/**
 * 読む（人の口、または token を付けた自動の読み直し）。401 は UnauthorizedError。403 の refresh-not-opened は refreshForbidden で返す
 * （画面は人の口で読み直す。8.1節）。そのほかの失敗（4xx・5xx・通信の失敗・時間切れ・形の違い）は ok: false。
 */
export async function readBackground<T>(
  kind: ReadKind,
  patientId: PatientId,
  accessReason: string | null,
  options: { refreshToken?: string | null; history?: boolean; signal?: AbortSignal },
  parse: (value: unknown) => T,
): Promise<ReadResult<T>> {
  const refresh = options.refreshToken !== undefined
  const query = new URLSearchParams()
  if (accessReason !== null) query.set('accessReason', accessReason)
  if (options.history === true && !refresh) query.set('include', 'history')
  const qs = query.toString()
  const url = `/api/patients/${encodeURIComponent(patientId)}/${kind}${refresh ? '/refresh' : ''}${qs === '' ? '' : `?${qs}`}`
  let response: Response
  try {
    response = await fetch(url, {
      method: 'GET',
      credentials: 'same-origin',
      headers: refresh && options.refreshToken !== null ? { 'X-Zero-Open-Token': options.refreshToken ?? '' } : {},
      signal: options.signal,
    })
  } catch {
    return { ok: false, refreshForbidden: false }
  }
  if (response.status === 401) throw new UnauthorizedError()
  const json: unknown = await response.json().catch(() => null)
  if (!response.ok) {
    const type = isRecord(json) && typeof json.type === 'string' ? json.type : ''
    return { ok: false, refreshForbidden: response.status === 403 && type === `${problemPrefix}refresh-not-opened` }
  }
  try {
    return { ok: true, value: parse(json) }
  } catch {
    return { ok: false, refreshForbidden: false }
  }
}

// ---- 書く口（6節） ----

export type WriteMeta = { readonly versionId: string | null; readonly stateEventId: string | null; readonly recordedBy: StaffRef | null }

function parseWrite(value: unknown): WriteMeta {
  const r = rec(value)
  return { versionId: optStr(r.versionId), stateEventId: optStr(r.stateEventId), recordedBy: r.recordedBy === undefined ? null : parseStaff(r.recordedBy) }
}

const base = (patientId: PatientId) => `/api/patients/${encodeURIComponent(patientId)}`

export type AllergyContent = { category: Category; cause: string; symptom: string | null }
export type HistoryContent = { conditionName: string; period: string | null; note: string | null; source: string }
export type OutsideContent = { drugName: string; dosage: string | null; prescriber: { kind: 'institution'; name: string } | { kind: 'otc_supplement' }; source: string }

export function createAllergy(patientId: PatientId, requestId: string, content: AllergyContent): Promise<ApiResult<WriteMeta>> {
  return call('POST', `${base(patientId)}/allergies/entries`, parseWrite, { requestId, patientId, ...content })
}

export function createMedical(patientId: PatientId, section: MedicalSection, requestId: string, content: HistoryContent | OutsideContent): Promise<ApiResult<WriteMeta>> {
  const path = section === 'medical_history' ? 'medical-history' : 'outside-medications'
  return call('POST', `${base(patientId)}/medical-background/${path}/entries`, parseWrite, { requestId, patientId, ...content })
}

const entryBase = (patientId: PatientId, allergy: boolean, entryId: string) =>
  `${base(patientId)}/${allergy ? 'allergies' : 'medical-background'}/entries/${encodeURIComponent(entryId)}`

export function correctEntry(patientId: PatientId, allergy: boolean, entryId: string, expectedVersionId: string, body: Record<string, unknown>): Promise<ApiResult<WriteMeta>> {
  return call('POST', `${entryBase(patientId, allergy, entryId)}/versions`, parseWrite, { ...body, patientId, expectedVersionId })
}

export function retractEntry(patientId: PatientId, allergy: boolean, entryId: string, expectedVersionId: string, reason: string): Promise<ApiResult<WriteMeta>> {
  return call('POST', `${entryBase(patientId, allergy, entryId)}/retraction`, parseWrite, { patientId, expectedVersionId, reason })
}

export function reconfirmEntry(patientId: PatientId, entryId: string, expectedVersionId: string): Promise<ApiResult<WriteMeta>> {
  return call('POST', `${entryBase(patientId, false, entryId)}/reconfirmation`, parseWrite, { patientId, expectedVersionId })
}

export function discontinueEntry(patientId: PatientId, entryId: string, expectedVersionId: string, endedPeriod: string | null): Promise<ApiResult<WriteMeta>> {
  return call('POST', `${entryBase(patientId, false, entryId)}/discontinuation`, parseWrite, { patientId, expectedVersionId, endedPeriod })
}

export function confirmNone(patientId: PatientId, target: { category: Category } | { section: MedicalSection }, expectedStateEventId: string | null, source: string): Promise<ApiResult<WriteMeta>> {
  const path =
    'category' in target
      ? `allergies/categories/${target.category}/none-confirmations`
      : `medical-background/sections/${target.section === 'medical_history' ? 'medical-history' : 'outside-medications'}/none-confirmations`
  return call('POST', `${base(patientId)}/${path}`, parseWrite, { patientId, expectedStateEventId, source })
}

export function reconfirmNone(patientId: PatientId, section: MedicalSection, expectedStateEventId: string | null): Promise<ApiResult<WriteMeta>> {
  const path = section === 'medical_history' ? 'medical-history' : 'outside-medications'
  return call('POST', `${base(patientId)}/medical-background/sections/${path}/none-reconfirmations`, parseWrite, { patientId, expectedStateEventId })
}

export { ForbiddenError, NetworkError, requestToken }
