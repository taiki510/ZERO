// 栄養指導の記録の API（docs/specs/nutrition-records.md 6・7節。足した項目は 7.7）を呼ぶ口。API の形の正本は設計メモ。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 応答の patientId・encounterId・recordId・versionId は、ここでは照らさない（照らす相手は画面が開いている患者・受付・記録。15.12 の1。画面が照らす）。
import { UnexpectedResponseError } from '../auth/session'
import { call, parseIdentityRow, parseStaff, type ApiResult, type IdentityRow, type StaffRef } from '../patients/api'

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

const optStr = (value: unknown): string | null => (typeof value === 'string' ? value : null)

function num(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

const orNull = <T>(value: unknown, parse: (v: unknown) => T): T | null => (value === null || value === undefined ? null : parse(value))

const enc = encodeURIComponent
const reasonQuery = (accessReason: string | null): string => (accessReason === null ? '' : `?accessReason=${enc(accessReason)}`)

// ---------- 共通の形 ----------

export type Four = { readonly subjective: string; readonly objective: string; readonly assessment: string; readonly plan: string }

/** 記録の中身（4欄・指導を始めた時刻・時間・形）。時間と形は、下書きの間だけ空がある。 */
export type NutritionContent = Four & { readonly clinicalAt: string; readonly guidanceMinutes: number | null; readonly guidanceForm: string | null }

/** 記録に結び付いた依頼（なければ null＝「依頼なし」）。finalizedAt は依頼の確定の日時（分からなければ null）。 */
export type RequestLink = { readonly nutritionRequestId: string; readonly requestedBy: StaffRef; readonly finalizedAt: string | null }

export type NutritionVoiding = { readonly voidedBy: StaffRef; readonly voidedAt: string; readonly reason: string }

export function parseRequestLink(value: unknown): RequestLink | null {
  return orNull(value, (v) => {
    const r = rec(v)
    return { nutritionRequestId: str(r.nutritionRequestId, '依頼ID'), requestedBy: parseStaff(r.requestedBy), finalizedAt: optStr(r.finalizedAt) }
  })
}

function parseVoiding(value: unknown): NutritionVoiding | null {
  return orNull(value, (v) => {
    const r = rec(v)
    return { voidedBy: parseStaff(r.voidedBy), voidedAt: str(r.voidedAt, '取消の日時'), reason: str(r.reason, '取消の理由') }
  })
}

/** 時間と形（版の読み・時系列の行でも使う）。 */
export const parseGuidance = (r: Record<string, unknown>): { guidanceMinutes: number | null; guidanceForm: string | null } => ({
  guidanceMinutes: orNull(r.guidanceMinutes, (v) => num(v, '時間')),
  guidanceForm: optStr(r.guidanceForm),
})

function parseContent(r: Record<string, unknown>): NutritionContent {
  return {
    subjective: str(r.subjective, 'S'),
    objective: str(r.objective, 'O'),
    assessment: str(r.assessment, 'A'),
    plan: str(r.plan, 'P'),
    clinicalAt: str(r.clinicalAt, '指導を始めた時刻'),
    ...parseGuidance(r),
  }
}

export type EncounterView = {
  readonly encounterId: string
  readonly serviceDate: string
  readonly acceptedAt: string
  readonly departmentName: string | null
  readonly attendingPhysician: StaffRef | null
  readonly status: string
}

function parseEncounter(value: unknown): EncounterView {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    serviceDate: str(r.serviceDate, '診療日'),
    acceptedAt: str(r.acceptedAt, '受付の日時'),
    departmentName: optStr(r.departmentName),
    attendingPhysician: orNull(r.attendingPhysician, parseStaff),
    status: str(r.status, '受付の状態'),
  }
}

// ---------- 依頼ごとの記録の要約（7.5・7.6 の records） ----------

export type LinkedRecord = { readonly recordId: string; readonly versionNumber: number; readonly author: StaffRef; readonly finalizedAt: string; readonly readState: string | null }
export type LinkedVoided = { readonly recordId: string; readonly versionNumber: number; readonly author: StaffRef; readonly voidedAt: string; readonly readState: string | null }
export type MyLinkedDraft = { readonly recordId: string; readonly encounterId: string; readonly serviceDate: string; readonly versionNumber: number }

export type LinkedRecords = {
  readonly openDraftCount: number
  readonly finalizedCount: number
  readonly finalized: readonly LinkedRecord[]
  /** 自分の書きかけ。openDraftCount は別の職員の分も数えるので、「あなたの書きかけ」はこれだけで決める（15.3）。 */
  readonly myDrafts: readonly MyLinkedDraft[]
  readonly otherDraftAuthors: readonly StaffRef[]
  /** 確定した後に取消した記録（医師の口だけが返す。HZ-517）。 */
  readonly voided: readonly LinkedVoided[]
}

export function parseLinkedRecords(value: unknown): LinkedRecords {
  const r = rec(value)
  const finalized = list(r.finalized).map((v) => {
    const f = rec(v)
    return { recordId: str(f.recordId, '記録ID'), versionNumber: num(f.versionNumber, '版の番号'), author: parseStaff(f.author), finalizedAt: str(f.finalizedAt, '確定の日時'), readState: optStr(f.readStateForViewer) }
  })
  return {
    openDraftCount: num(r.openDraftCount, '記録の下書きの件数'),
    finalizedCount: finalized.length,
    finalized,
    myDrafts: list(r.myDrafts ?? []).map((v) => {
      const d = rec(v)
      return { recordId: str(d.recordId, '記録ID'), encounterId: str(d.encounterId, '受付ID'), serviceDate: str(d.serviceDate, '診療日'), versionNumber: num(d.versionNumber, '版の番号') }
    }),
    otherDraftAuthors: list(r.otherDraftAuthors ?? []).map(parseStaff),
    voided: list(r.voided ?? []).map((v) => {
      const d = rec(v)
      return { recordId: str(d.recordId, '記録ID'), versionNumber: num(d.versionNumber, '版の番号'), author: parseStaff(d.author), voidedAt: str(d.voidedAt, '取消の日時'), readState: optStr(d.readStateForViewer) }
    }),
  }
}

// ---------- 書き始める前（linkable。7.6・7.7 の A2・A3・A8） ----------

export type LinkableItem = {
  readonly nutritionRequestId: string
  readonly requestedBy: StaffRef
  readonly finalizedAt: string
  readonly serviceDate: string
  readonly purpose: string
  readonly records: LinkedRecords
}

export type OpenDraft = {
  readonly recordId: string
  readonly encounter: EncounterView
  readonly versionNumber: number
  /** 版1の下書きを書き始めた日時。訂正の下書きでは null（臨床安全の R12）。 */
  readonly draftStartedAt: string | null
  readonly lastDraftedAt: string
  readonly nutritionRequest: RequestLink | null
}

export type Linkable = {
  readonly patientId: string
  readonly serverNow: string
  readonly encounters: readonly EncounterView[]
  readonly notAcceptedCount: number
  readonly cancelledCount: number
  readonly myOpenDrafts: readonly OpenDraft[]
  readonly items: readonly LinkableItem[]
}

export const fetchLinkable = (patientId: string, accessReason: string | null): Promise<ApiResult<Linkable>> =>
  call('GET', `/api/patients/${enc(patientId)}/nutrition-requests/linkable${reasonQuery(accessReason)}`, (value) => {
    const r = rec(value)
    const other = rec(r.otherRequests)
    return {
      patientId: str(r.patientId, '患者ID'),
      serverNow: str(r.serverNow, '時点'),
      encounters: list(r.encounters).map(parseEncounter),
      notAcceptedCount: num(other.notAcceptedCount, '件数'),
      cancelledCount: num(other.cancelledCount, '件数'),
      myOpenDrafts: list(r.myOpenDrafts).map((v) => {
        const d = rec(v)
        return {
          recordId: str(d.recordId, '記録ID'),
          encounter: parseEncounter(d.encounter),
          versionNumber: num(d.versionNumber, '版の番号'),
          draftStartedAt: optStr(d.draftStartedAt),
          lastDraftedAt: str(d.lastDraftedAt, '保存の日時'),
          nutritionRequest: parseRequestLink(d.nutritionRequest),
        }
      }),
      items: list(r.items).map((v) => {
        const i = rec(v)
        return {
          nutritionRequestId: str(i.nutritionRequestId, '依頼ID'),
          requestedBy: parseStaff(i.requestedBy),
          finalizedAt: str(i.finalizedAt, '確定の日時'),
          serviceDate: str(i.serviceDate, '依頼を出した受付の日'),
          purpose: str(i.purpose, '依頼の目的'),
          records: parseLinkedRecords(i.records),
        }
      }),
    }
  })

// ---------- 受付ごとの記録（7.2） ----------

export type FinalizedRecord = NutritionContent & {
  readonly recordId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly author: StaffRef
  /** 書き手が今の職員か。応答にない（古いサーバー）ときは null で、表示名で見分ける。許可は書き込みの口が決める。 */
  readonly authoredByMe: boolean | null
  readonly voiding: NutritionVoiding | null
  readonly nutritionRequest: RequestLink | null
}

export type MyDraft = NutritionContent & {
  readonly recordId: string
  readonly versionNumber: number
  readonly attemptNumber: number
  readonly revision: number
  readonly lastDraftedAt: string
  readonly correctionReason: string | null
  readonly clinicalAtOutsideServiceDate: boolean
  readonly draftStartedAt: string | null
  readonly nutritionRequest: RequestLink | null
}

export type EncounterRecords = {
  readonly encounterId: string
  readonly patientId: string
  readonly encounter: EncounterView
  readonly serverNow: string
  readonly finalizedVersions: readonly FinalizedRecord[]
  readonly myDrafts: readonly MyDraft[]
  readonly otherDrafts: readonly { readonly recordId: string; readonly author: StaffRef }[]
}

export const fetchEncounterRecords = (encounterId: string, accessReason: string | null): Promise<ApiResult<EncounterRecords>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/nutrition-records${reasonQuery(accessReason)}`, (value) => {
    const r = rec(value)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: str(r.patientId, '患者ID'),
      encounter: parseEncounter(r.encounter),
      serverNow: str(r.serverNow, '時点'),
      finalizedVersions: list(r.finalizedVersions).map((v) => {
        const f = rec(v)
        return {
          ...parseContent(f),
          recordId: str(f.recordId, '記録ID'),
          versionId: str(f.versionId, '版ID'),
          versionNumber: num(f.versionNumber, '版の番号'),
          finalizedAt: str(f.finalizedAt, '確定の日時'),
          author: parseStaff(f.author),
          authoredByMe: typeof f.authoredByMe === 'boolean' ? f.authoredByMe : null,
          voiding: parseVoiding(f.voiding),
          nutritionRequest: parseRequestLink(f.nutritionRequest),
        }
      }),
      myDrafts: list(r.myDrafts).map((v) => {
        const d = rec(v)
        return {
          ...parseContent(d),
          recordId: str(d.recordId, '記録ID'),
          versionNumber: num(d.versionNumber, '版の番号'),
          attemptNumber: num(d.attemptNumber, '試みの番号'),
          revision: num(d.revision, '下書きの版'),
          lastDraftedAt: str(d.lastDraftedAt, '保存の日時'),
          correctionReason: optStr(d.correctionReason),
          clinicalAtOutsideServiceDate: d.clinicalAtOutsideServiceDate === true,
          draftStartedAt: optStr(d.draftStartedAt),
          nutritionRequest: parseRequestLink(d.nutritionRequest),
        }
      }),
      otherDrafts: list(r.otherDrafts).map((v) => ({ recordId: str(rec(v).recordId, '記録ID'), author: parseStaff(rec(v).author) })),
    }
  })

// ---------- 書き込み（6節） ----------

export type Target = { readonly patientId: string; readonly encounterId: string }

export const createRecord = (encounterId: string, body: { requestId: string; patientId: string; nutritionRequestId: string | null }) =>
  call('POST', `/api/encounters/${enc(encounterId)}/nutrition-records`, (v) => ({ recordId: str(rec(v).recordId, '記録ID') }), body)

/** 保存・確定で名指しする下書きの版と試みの番号（#1183、HZ-104）。 */
export type DraftNumbers = { readonly versionNumber: number; readonly attemptNumber: number }

export type DraftBody = Target & DraftNumbers & NutritionContent & { readonly expectedRevision: number; readonly correctionReason?: string }

export const saveDraft = (recordId: string, body: DraftBody) =>
  call(
    'PUT',
    `/api/nutrition-records/${enc(recordId)}/draft`,
    (v) => ({ revision: num(rec(v).revision, '下書きの版'), lastDraftedAt: str(rec(v).lastDraftedAt, '保存の日時'), clinicalAtOutsideServiceDate: rec(v).clinicalAtOutsideServiceDate === true }),
    body,
  )

export const finalizeRecord = (recordId: string, body: Target & DraftNumbers & { requestId: string; expectedRevision: number }) =>
  call('POST', `/api/nutrition-records/${enc(recordId)}/finalize`, (v) => ({ versionNumber: num(rec(v).versionNumber, '版の番号'), at: str(rec(v).finalizedAt, '確定の日時') }), body)

export const startCorrection = (recordId: string, body: Target & { requestId: string; baseVersionId: string }) =>
  call('POST', `/api/nutrition-records/${enc(recordId)}/corrections`, (v) => ({ recordId: str(rec(v).recordId, '記録ID') }), body)

export const voidRecord = (recordId: string, body: Target & { requestId: string; versionId: string; reason: string }) =>
  call('POST', `/api/nutrition-records/${enc(recordId)}/void`, (v) => ({ at: str(rec(v).voidedAt, '取消の日時') }), body)

export const discardDraft = (recordId: string, body: Target & { versionNumber: number; attemptNumber: number; expectedRevision: number; reason: string }) =>
  call('POST', `/api/nutrition-records/${enc(recordId)}/discard`, (v) => ({ at: str(rec(v).discardedAt, '破棄の日時') }), body)

export const readRecord = (recordId: string, body: { requestId: string; patientId: string; versionId: string }) =>
  call('POST', `/api/nutrition-records/${enc(recordId)}/reads`, (v) => ({ at: str(rec(v).readAt, '読んだ日時') }), body)

export const acknowledgeVoid = (recordId: string, body: { requestId: string; patientId: string }) =>
  call('POST', `/api/nutrition-records/${enc(recordId)}/void-acknowledgements`, (v) => ({ at: str(rec(v).ackedAt, '確かめた日時') }), body)

// ---------- 版（7.4） ----------

export type RecordVersionRow = {
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly correctionReason: string | null
}

export type NutritionVersions = {
  readonly patientId: string
  readonly recordId: string
  readonly author: StaffRef
  readonly voiding: NutritionVoiding | null
  readonly versions: readonly RecordVersionRow[]
  readonly nutritionRequest: RequestLink | null
  /** 今の職員から見た状態（依頼した医師だけ。ほかの職員では null）。 */
  readonly readState: string | null
  readonly readVersionIds: readonly string[]
}

const parseVersionRow = (r: Record<string, unknown>): RecordVersionRow => ({
  versionId: str(r.versionId, '版ID'),
  versionNumber: num(r.versionNumber, '版の番号'),
  finalizedAt: str(r.finalizedAt, '確定の日時'),
  correctionReason: optStr(r.correctionReason),
})

export const fetchNutritionVersions = (recordId: string, accessReason: string | null): Promise<ApiResult<NutritionVersions>> =>
  call('GET', `/api/records/${enc(recordId)}/versions${reasonQuery(accessReason)}`, (value) => {
    const r = rec(value)
    if (r.recordType !== 'nutrition_guidance') throw new UnexpectedResponseError('記録の種類が違います')
    return {
      patientId: str(r.patientId, '患者ID'),
      recordId: str(r.recordId, '記録ID'),
      author: parseStaff(r.author),
      voiding: parseVoiding(r.voiding),
      versions: list(r.versions).map((v) => parseVersionRow(rec(v))),
      nutritionRequest: parseRequestLink(r.nutritionRequest),
      readState: optStr(r.readStateForViewer),
      readVersionIds: list(r.readVersionIds ?? []).map((v) => str(v, '版ID')),
    }
  })

export type NutritionVersion = NutritionContent & RecordVersionRow & { readonly patientId: string; readonly recordId: string }

export const fetchNutritionVersion = (recordId: string, versionId: string, accessReason: string | null): Promise<ApiResult<NutritionVersion>> =>
  call('GET', `/api/records/${enc(recordId)}/versions/${enc(versionId)}${reasonQuery(accessReason)}`, (value) => {
    const r = rec(value)
    return { ...parseContent(r), ...parseVersionRow(r), patientId: str(r.patientId, '患者ID'), recordId: str(r.recordId, '記録ID') }
  })

// ---------- 医師の未読（6.7・7.7 の A4） ----------

export type UnreadRow = {
  readonly recordId: string
  readonly patient: IdentityRow
  readonly nutritionRequestId: string
  readonly state: string
  readonly versionNumber: number
  readonly author: StaffRef
  readonly finalizedAt: string
  readonly clinicalAt: string
  readonly guidanceMinutes: number | null
  readonly guidanceForm: string | null
  readonly voidedAt: string | null
}

export const fetchUnread = (): Promise<ApiResult<{ readonly items: readonly UnreadRow[]; readonly truncated: boolean }>> =>
  call('GET', '/api/nutrition-records/unread', (value) => {
    const r = rec(value)
    return {
      truncated: r.truncated === true,
      items: list(r.items).map((v) => {
        const i = rec(v)
        return {
          recordId: str(i.recordId, '記録ID'),
          patient: parseIdentityRow(i.patient),
          nutritionRequestId: str(i.nutritionRequestId, '依頼ID'),
          state: str(i.state, '状態'),
          versionNumber: num(i.versionNumber, '版の番号'),
          author: parseStaff(i.author),
          finalizedAt: str(i.finalizedAt, '確定の日時'),
          clinicalAt: str(i.clinicalAt, '指導を始めた時刻'),
          ...parseGuidance(i),
          voidedAt: optStr(i.voidedAt),
        }
      }),
    }
  })

/** 件数だけの口（患者の情報を返さず、閲覧の記録も残さず、無操作の時刻も進めない。左の列はこれだけを読む）。 */
export const fetchUnreadCount = (): Promise<ApiResult<number>> => call('GET', '/api/nutrition-records/unread/count', (v) => num(rec(v).count, '件数'))
