// 患者のAPI（docs/specs/patients.md 5節）を呼ぶ口。APIの形の正本は patients.md。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 対象の患者は、いつもパスの患者ID（内部の uuid）で指す（サーバーのセッションに「開いている患者」を持たない。patients-ui.md 2.2節）。
import { sendRequest } from '../auth/http'
import { UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { isSex, type Sex } from './format'
import { parsePatientId, type PatientId } from './patientId'

export type { PatientId }

export const problemPrefix = 'urn:zero:problem:'

/** 通信そのものが失敗した（応答が届かない）。登録・保存では「できたかどうか分からない」として扱う。 */
export class NetworkError extends Error {
  constructor() {
    super('通信できませんでした')
    this.name = 'NetworkError'
  }
}

/** 403 を受けた。type が access-reason-required なら開く理由を選ばせる（2.2節）。それ以外はセッションを問い直す（UI-6-6）。 */
export class ForbiddenError extends Error {
  readonly reasonRequired: boolean
  constructor(reasonRequired: boolean) {
    super(reasonRequired ? '開く理由が要ります' : '権限がありません')
    this.name = 'ForbiddenError'
    this.reasonRequired = reasonRequired
  }
}

export type Problem = {
  readonly status: number
  /** urn:zero:problem: を除いた種類（なければ空）。 */
  readonly type: string
  readonly body: Record<string, unknown>
  /** 欄ごとの誤り（キーは欄の名前、値は職員に見せる文。5.2節）。 */
  readonly errors: Record<string, string>
}

export type ApiResult<T> = { ok: true; status: number; value: T } | { ok: false; problem: Problem }

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function readErrors(body: Record<string, unknown>): Record<string, string> {
  const result: Record<string, string> = {}
  if (isRecord(body.errors)) {
    for (const [key, value] of Object.entries(body.errors)) {
      if (Array.isArray(value) && typeof value[0] === 'string') result[key] = value[0]
    }
  }
  return result
}

/** API を呼ぶ共通の口（受付の API の口 reception/api.ts も使う）。 */
export async function call<T>(method: 'GET' | 'POST' | 'PUT' | 'PATCH', url: string, parse: (value: unknown) => T, body?: unknown): Promise<ApiResult<T>> {
  let response: Response
  const writes = method !== 'GET'
  try {
    response = await sendRequest(url, writes ? { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body ?? {}) } : { method })
  } catch {
    throw new NetworkError()
  }
  if (response.status === 401) throw new UnauthorizedError()
  const json: unknown = await response.json().catch(() => null)
  const record = isRecord(json) ? json : {}
  const type = typeof record.type === 'string' && record.type.startsWith(problemPrefix) ? record.type.slice(problemPrefix.length) : ''
  // 他人の下書きへの保存・確定（not-draft-author。docs/specs/visit-flow.md 14.6節）と、書き手でない記録の訂正・取消・書き直し
  // （not-record-author。record-corrections.md 6.1・6.3・6.4）、書き手でない検査の指示の取消（not-order-author。lab-orders-ui.md 7節）、
  // 確定した医師でない処方の訂正・取消（not-prescription-author。prescriptions-ui.md 14.10）、
  // 記録した職員でない予診の訂正・取消（not-preinterview-author。preinterview.md 15.6）は、
  // セッションを問い直さず、画面が受けて出し分ける。
  if (response.status === 403 && type !== 'not-draft-author' && type !== 'not-record-author' && type !== 'not-order-author' && type !== 'not-prescription-author' && type !== 'not-preinterview-author') throw new ForbiddenError(type === 'access-reason-required')
  if (!response.ok) return { ok: false, problem: { status: response.status, type, body: record, errors: readErrors(record) } }
  return { ok: true, status: response.status, value: parse(json) }
}

// ---- 応答の形 ----

export type StaffRef = { readonly staffId: string; readonly displayName: string | null }

/** 一覧の行から患者を見分けて開くのに要る項目（印を返さない一覧でも使う）。 */
export type PersonRow = Omit<IdentityRow, 'hasSameKana' | 'hasActiveIdentityLink'>

/** 検索の結果・候補・一覧に出る患者の識別情報（5.3節）。 */
export type IdentityRow = {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly age: number
  readonly sex: Sex
  readonly hasSameKana: boolean
  readonly hasActiveIdentityLink: boolean
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function pid(value: unknown): PatientId {
  const id = parsePatientId(value)
  if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
  return id
}

function optStr(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function sex(value: unknown): Sex {
  if (!isSex(value)) throw new UnexpectedResponseError('性別の形が違います')
  return value
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

export function parseStaff(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: optStr(r.displayName) }
}

export function parseIdentityRow(value: unknown): IdentityRow {
  const r = rec(value)
  if (typeof r.age !== 'number') throw new UnexpectedResponseError('年齢の形が違います')
  return {
    patientId: pid(r.patientId),
    patientNumber: str(r.patientNumber, '患者番号'),
    name: str(r.name, '氏名'),
    nameKana: str(r.nameKana, 'カナ'),
    birthDate: str(r.birthDate, '生年月日'),
    age: r.age,
    sex: sex(r.sex),
    hasSameKana: r.hasSameKana === true,
    hasActiveIdentityLink: r.hasActiveIdentityLink === true,
  }
}

export type Demographics = {
  readonly name: string
  readonly nameKana: string
  /** YYYY-MM-DD */
  readonly birthDate: string
  readonly sex: Sex
  readonly postalCode: string | null
  readonly address: string | null
  readonly phone: string | null
}

function parseDemographics(r: Record<string, unknown>): Demographics {
  return {
    name: str(r.name, '氏名'),
    nameKana: str(r.nameKana, 'カナ'),
    birthDate: str(r.birthDate, '生年月日'),
    sex: sex(r.sex),
    postalCode: optStr(r.postalCode),
    address: optStr(r.address),
    phone: optStr(r.phone),
  }
}

export type LinkedPatient = {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly sex: Sex
}

export type IdentityLink = {
  readonly linkId: string
  readonly otherPatient: LinkedPatient | null
  readonly reason: string
  readonly createdAt: string
  readonly createdBy: StaffRef
  readonly removal: { readonly reason: string; readonly removedAt: string; readonly removedBy: StaffRef } | null
}

function parseLink(value: unknown): IdentityLink {
  const r = rec(value)
  const o = isRecord(r.otherPatient) ? r.otherPatient : null
  const removal = isRecord(r.removal) ? r.removal : null
  return {
    linkId: str(r.linkId, '印の識別子'),
    otherPatient:
      o === null
        ? null
        : {
            patientId: pid(o.patientId),
            patientNumber: str(o.patientNumber, '患者番号'),
            name: str(o.name, '氏名'),
            nameKana: str(o.nameKana, 'カナ'),
            birthDate: str(o.birthDate, '生年月日'),
            sex: sex(o.sex),
          },
    reason: str(r.reason, '理由'),
    createdAt: str(r.createdAt, '日時'),
    createdBy: parseStaff(r.createdBy),
    removal:
      removal === null
        ? null
        : { reason: str(removal.reason, '理由'), removedAt: str(removal.removedAt, '日時'), removedBy: parseStaff(removal.removedBy) },
  }
}

export type ChangeKind = 'registration' | 'contact_update' | 'identity_correction'

export type Version = Demographics & {
  readonly versionId: string
  readonly version: number
  readonly changeKind: ChangeKind
  readonly changedFields: readonly string[]
  readonly reason: string | null
  readonly recordedAt: string
  readonly recordedBy: StaffRef
  readonly reviewAcknowledgement: { readonly acknowledgedAt: string; readonly acknowledgedBy: StaffRef } | null
  readonly duplicateCheck: { readonly result: string; readonly dismissedCandidates: readonly { patientId: PatientId; patientNumber: string }[] } | null
}

function changeKind(value: unknown): ChangeKind {
  if (value === 'registration' || value === 'contact_update' || value === 'identity_correction') return value
  throw new UnexpectedResponseError('変更の種類の形が違います')
}

function parseVersion(value: unknown): Version {
  const r = rec(value)
  const ack = isRecord(r.reviewAcknowledgement) ? r.reviewAcknowledgement : null
  const dup = isRecord(r.duplicateCheck) ? r.duplicateCheck : null
  if (typeof r.version !== 'number') throw new UnexpectedResponseError('版の形が違います')
  return {
    ...parseDemographics(r),
    versionId: str(r.versionId, '版の識別子'),
    version: r.version,
    changeKind: changeKind(r.changeKind),
    changedFields: list(r.changedFields).filter((f): f is string => typeof f === 'string'),
    reason: optStr(r.reason),
    recordedAt: str(r.recordedAt, '日時'),
    recordedBy: parseStaff(r.recordedBy),
    reviewAcknowledgement: ack === null ? null : { acknowledgedAt: str(ack.acknowledgedAt, '日時'), acknowledgedBy: parseStaff(ack.acknowledgedBy) },
    duplicateCheck:
      dup === null
        ? null
        : {
            result: str(dup.result, '重複の確かめ'),
            dismissedCandidates: list(dup.dismissedCandidates).map((d) => {
              const x = rec(d)
              return { patientId: pid(x.patientId), patientNumber: str(x.patientNumber, '患者番号') }
            }),
          },
  }
}

/** 患者の詳細（5.4節。include=versions,identityLinkHistory）。 */
export type PatientDetail = Demographics & {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly age: number
  readonly currentVersionId: string
  readonly hasSameKana: boolean
  readonly registeredAt: string
  readonly registeredBy: StaffRef
  readonly identityLinks: readonly IdentityLink[]
  readonly pendingCorrectionReview: boolean
  readonly versions: readonly Version[]
  readonly identityLinkHistory: readonly IdentityLink[]
}

export function parseDetail(value: unknown): PatientDetail {
  const r = rec(value)
  const current = rec(r.demographicsVersion)
  if (typeof r.age !== 'number') throw new UnexpectedResponseError('年齢の形が違います')
  return {
    ...parseDemographics(r),
    patientId: pid(r.patientId),
    patientNumber: str(r.patientNumber, '患者番号'),
    age: r.age,
    currentVersionId: str(current.versionId, '版の識別子'),
    hasSameKana: r.hasSameKana === true,
    registeredAt: str(r.registeredAt, '日時'),
    registeredBy: parseStaff(r.registeredBy),
    identityLinks: list(r.identityLinks).map(parseLink),
    pendingCorrectionReview: r.pendingCorrectionReview === true,
    versions: list(r.versions).map(parseVersion),
    identityLinkHistory: list(r.identityLinkHistory).map(parseLink),
  }
}

// ---- 呼び出し ----

export type AccessReason = 'emergency_contact' | 'result_followup' | 'document_preparation' | 'visit_preparation' | 'other'

export function getPatient(patientId: PatientId, accessReason: AccessReason | null): Promise<ApiResult<PatientDetail>> {
  const params = new URLSearchParams({ include: 'versions,identityLinkHistory' })
  if (accessReason !== null) params.set('accessReason', accessReason)
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}?${params.toString()}`, parseDetail)
}

export type SearchQuery = {
  patientNumber?: string
  nameKanaPrefix?: string
  nameKanaExact?: string
  birthDate?: string
  phone?: string
}

export type SearchResult = { readonly results: readonly IdentityRow[]; readonly truncated: boolean }

export function searchPatients(query: SearchQuery): Promise<ApiResult<SearchResult>> {
  return call('POST', '/api/patients/search', (v) => {
    const r = rec(v)
    return { results: list(r.results).map(parseIdentityRow), truncated: r.truncated === true }
  }, query)
}

export type RegisterBody = Demographics & {
  readonly requestId: string
  readonly duplicateDecision?: { readonly kind: 'register_as_distinct'; readonly candidatePatientIds: readonly PatientId[] }
}

export type Registered = { readonly patientId: PatientId; readonly patientNumber: string }

export type Candidate = Omit<IdentityRow, 'hasSameKana'> & { readonly lastVisitDate: string | null }

export function parseCandidates(body: Record<string, unknown>): { candidates: Candidate[]; truncated: boolean; visitInfoAvailable: boolean } {
  return {
    candidates: list(body.candidates).map((c) => {
      const r = rec(c)
      return { ...parseIdentityRow({ ...r, hasSameKana: false }), lastVisitDate: optStr(r.lastVisitDate) }
    }),
    truncated: body.truncated === true,
    visitInfoAvailable: body.visitInfoAvailable === true,
  }
}

export function parseRegistered(value: unknown): Registered {
  const r = rec(value)
  return { patientId: pid(r.patientId), patientNumber: str(r.patientNumber, '患者番号') }
}

export function registerPatient(body: RegisterBody): Promise<ApiResult<Registered>> {
  return call('POST', '/api/patients', parseRegistered, body)
}

export type CorrectionBody = Demographics & { readonly expectedVersionId: string; readonly reason: string | null }

export type Corrected = { readonly sameKanaAndBirthDatePatientCount: number | null }

export function correctPatient(patientId: PatientId, body: CorrectionBody): Promise<ApiResult<Corrected>> {
  return call('POST', `/api/patients/${encodeURIComponent(patientId)}/demographics-versions`, (v) => {
    const r = rec(v)
    return { sameKanaAndBirthDatePatientCount: typeof r.sameKanaAndBirthDatePatientCount === 'number' ? r.sameKanaAndBirthDatePatientCount : null }
  }, body)
}

export type Acknowledged = { readonly acknowledgedAt: string; readonly acknowledgedBy: StaffRef }

export function acknowledgeReview(patientId: PatientId, versionId: string): Promise<ApiResult<Acknowledged>> {
  return call(
    'POST',
    `/api/patients/${encodeURIComponent(patientId)}/demographics-versions/${encodeURIComponent(versionId)}/review-acknowledgement`,
    (v) => {
      const r = rec(v)
      return { acknowledgedAt: str(r.acknowledgedAt, '日時'), acknowledgedBy: parseStaff(r.acknowledgedBy) }
    },
  )
}

export function addIdentityLink(patientId: PatientId, otherPatientId: PatientId, reason: string): Promise<ApiResult<null>> {
  return call('POST', `/api/patients/${encodeURIComponent(patientId)}/identity-links`, () => null, { otherPatientId, reason })
}

export function removeIdentityLink(patientId: PatientId, linkId: string, reason: string): Promise<ApiResult<null>> {
  return call(
    'POST',
    `/api/patients/${encodeURIComponent(patientId)}/identity-links/${encodeURIComponent(linkId)}/removal`,
    () => null,
    { reason },
  )
}

export function fetchReviewCount(): Promise<ApiResult<number>> {
  return call('GET', '/api/patients/correction-reviews/count', (v) => {
    const r = rec(v)
    if (typeof r.count !== 'number') throw new UnexpectedResponseError('件数の形が違います')
    return r.count
  })
}

/**
 * 確かめ待ちの行（patients.md 5.7節・insurance.md 5.7節）。kind は demographics（基本情報）・insurance（保険）で、
 * 表にない kind の行も落とさずに持つ（画面Gが「不明な種類（符号）」と出す。13.9節）。保険の行は番号を持たない（5.7節）。
 */
export type ReviewItem = {
  readonly kind: string
  readonly patient: IdentityRow
  readonly versionId: string
  readonly changedFields: readonly string[]
  readonly recordedAt: string
  readonly recordedBy: StaffRef
  /** 保険の行だけ：訂正（updated）か取消（retracted）か。 */
  readonly changeKind: string | null
  /** 保険の行だけ：主保険（medical）か公費（public_expense）か（13.12 の要望1。来なければ null）。 */
  readonly insuranceKind: string | null
}

export function fetchReviews(): Promise<ApiResult<{ items: ReviewItem[]; truncated: boolean }>> {
  return call('GET', '/api/patients/correction-reviews', (v) => {
    const r = rec(v)
    return {
      items: list(r.items).map((i) => {
        const x = rec(i)
        return {
          // kind のない古い応答は基本情報の行として読む（保険の行を足す前の形。patients.md 5.7節）。
          kind: typeof x.kind === 'string' ? x.kind : 'demographics',
          patient: parseIdentityRow(x.patient),
          versionId: str(x.versionId, '版の識別子'),
          changedFields: Array.isArray(x.changedFields) ? x.changedFields.filter((f): f is string => typeof f === 'string') : [],
          recordedAt: str(x.recordedAt, '日時'),
          recordedBy: parseStaff(x.recordedBy),
          changeKind: optStr(x.changeKind),
          insuranceKind: optStr(x.insuranceKind),
        }
      }),
      truncated: r.truncated === true,
    }
  })
}

export type LinkListItem = { readonly linkId: string; readonly createdAt: string; readonly createdBy: StaffRef; readonly patients: readonly IdentityRow[] }

export function fetchActiveLinks(offset: number): Promise<ApiResult<{ items: LinkListItem[]; total: number }>> {
  return call('GET', `/api/patients/identity-links?offset=${offset}&limit=100`, (v) => {
    const r = rec(v)
    if (typeof r.total !== 'number') throw new UnexpectedResponseError('件数の形が違います')
    return {
      items: list(r.items).map((i) => {
        const x = rec(i)
        return { linkId: str(x.linkId, '印の識別子'), createdAt: str(x.createdAt, '日時'), createdBy: parseStaff(x.createdBy), patients: list(x.patients).map(parseIdentityRow) }
      }),
      total: r.total,
    }
  })
}

/** 項目の名前を画面の言葉にする（履歴・確かめ待ちの「訂正した項目」）。 */
export const fieldLabels: Record<string, string> = {
  name: '氏名',
  nameKana: 'カナ',
  birthDate: '生年月日',
  sex: '性別',
  postalCode: '郵便番号',
  address: '住所',
  phone: '電話番号',
}

export function staffName(staff: StaffRef): string {
  return staff.displayName ?? '（名前のない職員）'
}

// ---- レセコンの患者番号の重なり（画面H の2つ目のタブ。orca-adapter.md 4.4、billing-link-m3-ui.md 15.5。#1636） ----

/** 同じレセコンの患者番号に対応づいている患者の組。レセコンの番号は応答になく、画面にも出さない。 */
export type NumberOverlapGroup = { readonly key: string; readonly people: readonly PersonRow[] }
export type NumberOverlaps = { readonly groups: readonly NumberOverlapGroup[]; readonly groupCount: number; readonly truncated: boolean }

/** 読むたびに監査が1件残るので、画面H を開いたときと［読み直す］のときだけ読む。 */
export function fetchNumberOverlaps(): Promise<ApiResult<NumberOverlaps>> {
  return call('GET', '/api/billing/patient-link-reviews', (v) => {
    const r = rec(v)
    if (typeof r.groupCount !== 'number' || typeof r.truncated !== 'boolean') throw new UnexpectedResponseError('重なりの組の数の形が違います')
    // 組と患者の順は応答のまま
    const groups = new Map<string, PersonRow[]>()
    for (const item of list(r.items)) {
      const x = rec(item)
      if (typeof x.group !== 'number' || typeof x.age !== 'number') throw new UnexpectedResponseError('重なりの行の形が違います')
      const key = String(x.group)
      const people = groups.get(key) ?? []
      people.push({
        patientId: pid(x.patientId),
        patientNumber: str(x.patientNumber, '患者番号'),
        name: str(x.name, '氏名'),
        nameKana: str(x.nameKana, 'カナ'),
        birthDate: str(x.birthDate, '生年月日'),
        age: x.age,
        sex: sex(x.sex),
      })
      groups.set(key, people)
    }
    return { groups: [...groups].map(([key, people]) => ({ key, people })), groupCount: r.groupCount, truncated: r.truncated }
  })
}
