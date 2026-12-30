// 記録の API（docs/specs/visit-flow.md 7.2節）と、診察の開始（7.1節）を呼ぶ口。API の形の正本は visit-flow.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつもこの画面が開いた受付の encounterId と、その受付の患者 patientId を入れる（サーバーが照らす。REQ-301 の1、NFR-027 の3）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import { parseRxLine, type RxLine } from '../prescriptions/api'
import { isEncounterStatus, type EncounterStatus, type VisitKind } from '../reception/api'
import { parseVisit, type VisitValues } from '../reception/visit'
import { parseGuidance, parseRequestLink, type RequestLink } from '../nutritionRecords/api'
import { parsePreinterviewRow, type PreinterviewRow } from './preinterview'
import { groupQuotations, parseQuotations, type Quotation, type SourceRef } from './quotations'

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
  if (isEncounterStatus(value)) return value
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

/** 読むだけの表示に出す1欄の文。quoted：この欄（O）に引用した値がある（文がなくても、記録が空ではない。#1508）。 */
export function soapText(text: string, quoted = false): string {
  if (text.trim() !== '') return text
  return quoted ? '（文はありません。引用した値だけです）' : '（空）'
}

export function allBlank(soap: Soap): boolean {
  return soapFields.every((f) => soap[f].trim() === '')
}

function soap(r: Record<string, unknown>): Soap {
  return { subjective: str(r.subjective, 'S'), objective: str(r.objective, 'O'), assessment: str(r.assessment, 'A'), plan: str(r.plan, 'P') }
}

/** 取消（record-corrections.md 7.2・7.3）。 */
export type Voiding = { readonly voidedBy: StaffRef; readonly voidedAt: string; readonly reason: string }

/** 書き直しの元（写した元の記録の ID と、その取消の時刻だけ。写した元の患者は返らない。7.2）。 */
export type RewriteOf = { readonly recordId: string; readonly voidedAt: string | null }

function voiding(value: unknown): Voiding | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { voidedBy: staffRef(r.voidedBy), voidedAt: str(r.voidedAt, '取消の日時'), reason: str(r.reason, '取消の理由') }
}

function rewriteOf(value: unknown): RewriteOf | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { recordId: str(r.recordId, '写した元の記録ID'), voidedAt: typeof r.voidedAt === 'string' ? r.voidedAt : null }
}

// ---- 追記（#548。docs/specs/record-addenda.md 7・9節） ----

/** 元の記録の行に入れ子で出る追記の1件。確定した追記は最新の版、自分の下書きは status が draft（中身つき）。 */
export type AddendumEntry = Soap & {
  readonly recordId: string
  readonly status: 'finalized' | 'draft'
  readonly versionId: string | null
  readonly versionNumber: number
  readonly author: StaffRef
  /** 追記を書いた職員が今の職員か（［この追記を取消にする］を書き手にだけ出す表示の補助。許可はサーバーの 403 が決める）。 */
  readonly writtenByMe: boolean
  readonly finalizedAt: string | null
  readonly finalizedBy: StaffRef | null
  /** 追記を書き始めたときの元の版の番号（追記の訂正の後も変わらない。AD-4）。 */
  readonly addendumOfVersionNumber: number
  readonly clinicalAt: string
  readonly voiding: Voiding | null
} & QuotationSummary

/**
 * 追記の引用（record-quotations.md 14.7）。受付ごとの一覧は中身（quotations）を、時系列は件数だけ（quotations は null）を返す。
 * 件数は画面の並びの行の数（血圧の上と下は1件）。sourceChanged は「今の値と確かめられない引用があるか」で、「変わった」と言い切らない。
 */
export type QuotationSummary = { readonly quotations: readonly Quotation[] | null; readonly quotationCount: number; readonly quotationSourceChanged: boolean }

export function summaryOfQuotations(quotations: readonly Quotation[]): QuotationSummary {
  return { quotations, quotationCount: groupQuotations(quotations).length, quotationSourceChanged: quotations.some((q) => q.sourceState !== 'current') }
}

function quotationSummary(r: Record<string, unknown>): QuotationSummary {
  if (r.quotations !== undefined && r.quotations !== null) return summaryOfQuotations(parseQuotations(r.quotations))
  return {
    quotations: null,
    quotationCount: typeof r.quotationCount === 'number' ? num(r.quotationCount, '引用の件数') : 0,
    quotationSourceChanged: r.quotationSourceChanged === true,
  }
}

/** 自分の追記の下書き（受付ごとの一覧の myDrafts のうち addendumOf のあるもの）。 */
export type MyAddendumDraft = MyDraft & { readonly addendumOf: { readonly recordId: string; readonly versionNumber: number } }

/** 他の職員の追記の下書き（中身なし）。 */
export type OtherAddendumDraft = { readonly recordId: string; readonly author: StaffRef; readonly addendumOfRecordId: string }

function addendumEntry(value: unknown): AddendumEntry {
  const a = rec(value)
  const status = a.status
  if (status !== 'finalized' && status !== 'draft') throw new UnexpectedResponseError('追記の状態の形が違います')
  return {
    ...soap(a),
    ...quotationSummary(a),
    recordId: str(a.recordId, '追記の記録ID'),
    status,
    versionId: typeof a.versionId === 'string' ? a.versionId : null,
    versionNumber: num(a.versionNumber, '追記の版の番号'),
    author: staffRef(a.author),
    // 項目がなければ真（項目のない古いサーバーの応答では、これまでどおり入口を出し、許可はサーバーの 403 に任せる）。
    writtenByMe: a.writtenByMe !== false,
    finalizedAt: typeof a.finalizedAt === 'string' ? a.finalizedAt : null,
    finalizedBy: isRecord(a.finalizedBy) ? staffRef(a.finalizedBy) : null,
    addendumOfVersionNumber: num(a.addendumOfVersionNumber, '追記の元の版の番号'),
    clinicalAt: str(a.clinicalAt, '追記を書き始めた日時'),
    voiding: voiding(a.voiding),
  }
}

/** 追記の一覧（項目がなければ空。古いサーバーの応答で落とさないため）。 */
function addenda(value: unknown): AddendumEntry[] {
  return value === undefined ? [] : list(value).map(addendumEntry)
}

/** 取消した追記の件数。項目がなければ0（追記のない古い応答）。項目があるのに数でなければ、0件と読まずに読みの失敗にする（取消した追記を見落とさない）。 */
function voidedAddendumCount(value: unknown): number {
  return value === undefined ? 0 : num(value, '取消した追記の件数')
}

export type FinalizedVersion = Soap & {
  /** O欄に引用した値（確定した版の写し）と、出所の今の状態（record-quotations.md 7.3）。 */
  readonly quotations: readonly Quotation[]
  /** この記録に結び付いた追記（取消した追記も含む。画面が畳む。record-addenda.md 7.2）。 */
  readonly addenda: readonly AddendumEntry[]
  readonly voiding: Voiding | null
  readonly rewriteOf: RewriteOf | null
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
  /** O欄に引用した値（外していないもの。record-quotations.md 7.3）。 */
  readonly quotations: readonly Quotation[]
  readonly recordId: string
  readonly versionNumber: number
  /** 下書きの試みの番号（破棄の本文に、このカードの値をそのまま送る。RC-2）。 */
  readonly attemptNumber: number
  /** 訂正の下書きの元の版（版1は null）。 */
  readonly baseVersionId: string | null
  readonly correctionReason: string | null
  readonly rewriteOf: RewriteOf | null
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
  /** 自分の医師の SOAP の下書き（追記の下書きは myAddendumDrafts に分ける）。 */
  readonly myDrafts: readonly MyDraft[]
  readonly otherDrafts: readonly OtherDraft[]
  /** 自分の追記の下書き（元の記録のカードの直下に出す。AD-2）。 */
  readonly myAddendumDrafts: readonly MyAddendumDraft[]
  /** 他の職員の追記の下書き（中身なし）。 */
  readonly otherAddendumDrafts: readonly OtherAddendumDraft[]
}

/** 受付の記録（過去の受付では、患者を開いたときに選んだ理由を付ける）。 */
export function fetchRecords(encounterId: string, accessReason: string | null = null): Promise<ApiResult<EncounterRecords>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/records${reasonQuery(accessReason)}`, (v) => {
    const r = rec(v)
    const drafts = list(r.myDrafts).map((x) => {
      const d = rec(x)
      const draft: MyDraft = {
        ...soap(d),
        quotations: parseQuotations(d.quotations),
        recordId: str(d.recordId, '記録ID'),
        versionNumber: num(d.versionNumber, '版の番号'),
        attemptNumber: num(d.attemptNumber, '試みの番号'),
        baseVersionId: typeof d.baseVersionId === 'string' ? d.baseVersionId : null,
        correctionReason: typeof d.correctionReason === 'string' ? d.correctionReason : null,
        rewriteOf: rewriteOf(d.rewriteOf),
        revision: num(d.revision, '下書きの版'),
        clinicalAt: str(d.clinicalAt, '診療の日時'),
        clinicalAtOutsideServiceDate: d.clinicalAtOutsideServiceDate === true,
        lastDraftedAt: str(d.lastDraftedAt, '記録を書いた日時'),
      }
      if (!isRecord(d.addendumOf)) return { draft, addendumOf: null }
      return { draft, addendumOf: { recordId: str(d.addendumOf.recordId, '追記の元の記録ID'), versionNumber: num(d.addendumOf.versionNumber, '追記の元の版の番号') } }
    })
    const others = list(r.otherDrafts).map((x) => {
      const o = rec(x)
      return { recordId: str(o.recordId, '記録ID'), author: staffRef(o.author), addendumOfRecordId: typeof o.addendumOfRecordId === 'string' ? o.addendumOfRecordId : null }
    })
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: str(r.patientId, '患者ID'),
      finalizedVersions: list(r.finalizedVersions).map((x) => {
        const f = rec(x)
        return {
          ...soap(f),
          quotations: parseQuotations(f.quotations),
          recordId: str(f.recordId, '記録ID'),
          versionId: str(f.versionId, '版ID'),
          versionNumber: num(f.versionNumber, '版の番号'),
          author: staffRef(f.author),
          finalizedAt: str(f.finalizedAt, '確定日時'),
          finalizedBy: staffRef(f.finalizedBy),
          clinicalAt: str(f.clinicalAt, '診療の日時'),
          lastDraftedAt: str(f.lastDraftedAt, '記録を書いた日時'),
          voiding: voiding(f.voiding),
          rewriteOf: rewriteOf(f.rewriteOf),
          addenda: addenda(f.addenda),
        }
      }),
      myDrafts: drafts.filter((d) => d.addendumOf === null).map((d) => d.draft),
      otherDrafts: others.filter((o) => o.addendumOfRecordId === null).map((o) => ({ recordId: o.recordId, author: o.author })),
      myAddendumDrafts: drafts.flatMap((d) => (d.addendumOf === null ? [] : [{ ...d.draft, addendumOf: d.addendumOf }])),
      otherAddendumDrafts: others.flatMap((o) => (o.addendumOfRecordId === null ? [] : [{ recordId: o.recordId, author: o.author, addendumOfRecordId: o.addendumOfRecordId }])),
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

export function createRecord(encounterId: string, patientId: PatientId, requestId: string, rewriteOfRecordId?: string): Promise<ApiResult<Created>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/records`, (v) => {
    const r = rec(v)
    return { recordId: str(r.recordId, '記録ID'), revision: num(r.revision, '下書きの版') }
  }, { requestId, patientId, recordType: 'physician_soap', ...(rewriteOfRecordId === undefined ? {} : { rewriteOfRecordId }) })
}

export type Saved = {
  readonly revision: number
  readonly lastDraftedAt: string
  readonly clinicalAtOutsideServiceDate: boolean
  /** 保存した後の引用（サーバーの写し）。応答になければ null（引用は前のまま）。 */
  readonly quotations: readonly Quotation[] | null
}

/** 保存・確定で名指しする下書き：同じ記録でも、確定して訂正を始める・やめて作り直すと、版か試みの番号が変わる（revision は版・試みごとに数え直すので、それだけでは見分けられない。#1183、HZ-104）。 */
export type DraftNumbers = { readonly versionNumber: number; readonly attemptNumber: number }

export function saveDraft(
  recordId: string,
  body: Soap & DraftNumbers & { patientId: PatientId; encounterId: string; expectedRevision: number; clinicalAt: string; correctionReason?: string; quotations?: readonly SourceRef[] },
): Promise<ApiResult<Saved>> {
  return call('PUT', `/api/records/${encodeURIComponent(recordId)}/draft`, (v) => {
    const r = rec(v)
    return { quotations: r.quotations === undefined ? null : parseQuotations(r.quotations), revision: num(r.revision, '下書きの版'), lastDraftedAt: str(r.lastDraftedAt, '保存した時刻'), clinicalAtOutsideServiceDate: r.clinicalAtOutsideServiceDate === true }
  }, body)
}

export type Finalized = { readonly versionId: string; readonly versionNumber: number; readonly finalizedAt: string; readonly encounterStatus: EncounterStatus }

export function finalizeRecord(recordId: string, body: DraftNumbers & { requestId: string; patientId: PatientId; encounterId: string; expectedRevision: number }): Promise<ApiResult<Finalized>> {
  return call('POST', `/api/records/${encodeURIComponent(recordId)}/finalize`, (v) => {
    const r = rec(v)
    return { versionId: str(r.versionId, '版ID'), versionNumber: num(r.versionNumber, '版の番号'), finalizedAt: str(r.finalizedAt, '確定日時'), encounterStatus: encounterStatus(r.encounterStatus) }
  }, body)
}

/** 確定した記録に追記の下書きを作る（baseVersionId は操作したカードに出ている元の版。AD-1）。 */
export function createAddendum(
  originalRecordId: string,
  body: { requestId: string; patientId: PatientId; encounterId: string; baseVersionId: string },
): Promise<ApiResult<Created>> {
  return call('POST', `/api/records/${encodeURIComponent(originalRecordId)}/addenda`, (v) => {
    const r = rec(v)
    return { recordId: str(r.recordId, '追記の記録ID'), revision: num(r.revision, '下書きの版') }
  }, body)
}

/** 追記の下書きを保存する（日時は書き始めた時刻のまま変えられないので送らない。record-addenda.md 6.2）。 */
export function saveAddendumDraft(
  recordId: string,
  body: Soap & DraftNumbers & { patientId: PatientId; encounterId: string; expectedRevision: number; correctionReason?: string },
): Promise<ApiResult<Saved>> {
  return call('PUT', `/api/records/${encodeURIComponent(recordId)}/draft`, (v) => {
    const r = rec(v)
    return { quotations: r.quotations === undefined ? null : parseQuotations(r.quotations), revision: num(r.revision, '下書きの版'), lastDraftedAt: str(r.lastDraftedAt, '保存した時刻'), clinicalAtOutsideServiceDate: false }
  }, body)
}

/** 元の記録の取消の 409 record-has-live-addenda の、追記ごとの書き手と状態（中身は返らない。AD-5）。 */
export function liveAddendaOf(body: Record<string, unknown>): { readonly author: StaffRef; readonly status: 'draft' | 'finalized' }[] {
  if (!Array.isArray(body.addenda)) return []
  return body.addenda.filter(isRecord).map((a) => ({ author: staffRef(a.author), status: a.status === 'draft' ? 'draft' as const : 'finalized' as const }))
}

// ---- 訂正・取消・破棄・書き直し・版（#422。docs/specs/record-corrections.md 7節） ----

/** 訂正の下書きを作る（baseVersionId は操作したカードの版。RC-2）。 */
export function startCorrection(
  recordId: string,
  body: { requestId: string; patientId: PatientId; encounterId: string; baseVersionId: string },
): Promise<ApiResult<{ readonly versionNumber: number; readonly revision: number }>> {
  return call('POST', `/api/records/${encodeURIComponent(recordId)}/corrections`, (v) => {
    const r = rec(v)
    return { versionNumber: num(r.versionNumber, '版の番号'), revision: num(r.revision, '下書きの版') }
  }, body)
}

export type Voided = { readonly voidedAt: string; readonly encounterStatus: EncounterStatus; readonly encounterRecordsAllVoided: boolean }

/** 記録を取消す（versionId は操作したカードの版。RC-2）。 */
export function voidRecord(
  recordId: string,
  body: { requestId: string; patientId: PatientId; encounterId: string; versionId: string; reason: string },
): Promise<ApiResult<Voided>> {
  return call('POST', `/api/records/${encodeURIComponent(recordId)}/void`, (v) => {
    const r = rec(v)
    return { voidedAt: str(r.voidedAt, '取消の日時'), encounterStatus: encounterStatus(r.encounterStatus), encounterRecordsAllVoided: r.encounterRecordsAllVoided === true }
  }, body)
}

/** 下書きを破棄する（版・試み・revision は操作した下書きのカードの値。RC-2）。 */
export function discardDraft(
  recordId: string,
  body: { patientId: PatientId; encounterId: string; versionNumber: number; attemptNumber: number; expectedRevision: number; reason: string },
): Promise<ApiResult<{ readonly discardedAt: string }>> {
  return call('POST', `/api/records/${encodeURIComponent(recordId)}/discard`, (v) => ({ discardedAt: str(rec(v).discardedAt, '破棄した日時') }), body)
}

export type RewriteSource = {
  readonly recordId: string
  readonly patient: { readonly patientNumber: string; readonly name: string; readonly nameKana: string; readonly birthDate: string }
  readonly clinicalAt: string
  readonly voidedAt: string
  readonly reason: string
  /** この記録に付いていた取消した追記の件数（追記は写されない。record-addenda.md 12節の2、HZ-150）。 */
  readonly voidedAddendumCount: number
  /** この記録に引用があるか（引用は写されない。record-quotations.md 14.2）。 */
  readonly hasQuotations: boolean
}

export type RewriteSources = { readonly encounterId: string; readonly patientId: string; readonly items: readonly RewriteSource[] }

/** 書き直しの写す元の候補（押したときにだけ読む。返した患者ごとに監査が残る。16.7）。 */
export function fetchRewriteSources(encounterId: string): Promise<ApiResult<RewriteSources>> {
  return call('GET', `/api/records/rewrite-sources?encounterId=${encodeURIComponent(encounterId)}`, (v) => {
    const r = rec(v)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: str(r.patientId, '患者ID'),
      items: list(r.items).map((x) => {
        const i = rec(x)
        const p = rec(i.patient)
        return {
          recordId: str(i.recordId, '記録ID'),
          patient: { patientNumber: str(p.patientNumber, '患者番号'), name: str(p.name, '氏名'), nameKana: typeof p.nameKana === 'string' ? p.nameKana : '', birthDate: str(p.birthDate, '生年月日') },
          clinicalAt: str(i.clinicalAt, '診療の日時'),
          voidedAt: str(i.voidedAt, '取消の日時'),
          reason: str(i.reason, '取消の理由'),
          voidedAddendumCount: voidedAddendumCount(i.voidedAddendumCount),
          hasQuotations: i.hasQuotations === true,
        }
      }),
    }
  })
}

export type VersionStatus = 'current' | 'superseded' | 'voided'

export type VersionRow = {
  readonly versionId: string
  readonly versionNumber: number
  readonly status: VersionStatus
  readonly supersededByVersionId: string | null
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly correctionReason: string | null
  readonly clinicalAt: string
}

export type RecordVersions = {
  readonly patientId: string
  readonly recordId: string
  readonly author: StaffRef
  readonly voiding: Voiding | null
  readonly versions: readonly VersionRow[]
  /** 受付・記録の種類・確定した取消していない追記の件数（版の印刷の窓だけが使う。documents.md 20.11）。応答になければ null で、窓は開かない。 */
  readonly encounterId: string | null
  readonly recordType: string | null
  readonly liveAddendumCount: number | null
  /** 栄養指導の記録だけにある項目（依頼か「依頼なし」と、依頼した医師から見た状態。nutrition-records.md 7.4）。ほかの記録では null。 */
  readonly nutrition: { readonly request: RequestLink | null; readonly readState: string | null } | null
}

function versionStatus(value: unknown): VersionStatus {
  if (value === 'current' || value === 'superseded' || value === 'voided') return value
  throw new UnexpectedResponseError('版の状態の形が違います')
}

function versionRow(r: Record<string, unknown>): VersionRow {
  return {
    versionId: str(r.versionId, '版ID'),
    versionNumber: num(r.versionNumber, '版の番号'),
    status: versionStatus(r.status),
    supersededByVersionId: typeof r.supersededByVersionId === 'string' ? r.supersededByVersionId : null,
    finalizedAt: str(r.finalizedAt, '確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    correctionReason: typeof r.correctionReason === 'string' ? r.correctionReason : null,
    clinicalAt: str(r.clinicalAt, '診療の日時'),
  }
}

function reasonQuery(accessReason: string | null): string {
  return accessReason === null ? '' : `?accessReason=${encodeURIComponent(accessReason)}`
}

/** 記録の版の一覧（7.3。画面を開いたときの accessReason をそのまま付ける。16.8）。 */
export function fetchVersions(recordId: string, accessReason: string | null): Promise<ApiResult<RecordVersions>> {
  return call('GET', `/api/records/${encodeURIComponent(recordId)}/versions${reasonQuery(accessReason)}`, (v) => {
    const r = rec(v)
    return {
      patientId: str(r.patientId, '患者ID'),
      recordId: str(r.recordId, '記録ID'),
      author: staffRef(r.author),
      voiding: voiding(r.voiding),
      versions: list(r.versions).map((x) => versionRow(rec(x))),
      encounterId: typeof r.encounterId === 'string' ? r.encounterId : null,
      recordType: typeof r.recordType === 'string' ? r.recordType : null,
      liveAddendumCount: Array.isArray(r.addenda) ? r.addenda.filter((a) => rec(a).status !== 'voided').length : null,
      nutrition: r.recordType === 'nutrition_guidance' ? { request: parseRequestLink(r.nutritionRequest), readState: typeof r.readStateForViewer === 'string' ? r.readStateForViewer : null } : null,
    }
  })
}

export type VersionContent = Soap &
  VersionRow & {
    readonly quotations: readonly Quotation[]
    readonly patientId: string
    readonly recordId: string
    /** 栄養指導の時間と形（ほかの記録では null）。 */
    readonly guidance: Guidance | null
    /** 追記した元の記録の版の番号（追記だけ。版の印刷の窓が使う。documents.md 20.11）。ほかの記録と、応答にないときは null。 */
    readonly addendumOfVersionNumber: number | null
    /** 確定の後に変わった患者の登録の項目（医師の読みだけにある。ほかの職種の読みでは null）。 */
    readonly demographicsChanged: { readonly name: boolean; readonly birthDate: boolean } | null
  }

export type Guidance = { readonly guidanceMinutes: number | null; readonly guidanceForm: string | null }

/** 1つの版の中身（確定した時点のまま。7.3）。 */
export function fetchVersion(recordId: string, versionId: string, accessReason: string | null): Promise<ApiResult<VersionContent>> {
  return call('GET', `/api/records/${encodeURIComponent(recordId)}/versions/${encodeURIComponent(versionId)}${reasonQuery(accessReason)}`, (v) => {
    const r = rec(v)
    const changed = r.patientDemographicsChanged
    const base = typeof r.addendumOf === 'object' && r.addendumOf !== null ? (r.addendumOf as Record<string, unknown>).versionNumber : null
    return {
      ...soap(r),
      ...versionRow(r),
      quotations: parseQuotations(r.quotations),
      patientId: str(r.patientId, '患者ID'),
      recordId: str(r.recordId, '記録ID'),
      guidance: r.recordType === 'nutrition_guidance' ? parseGuidance(r) : null,
      addendumOfVersionNumber: typeof base === 'number' ? base : null,
      demographicsChanged: Array.isArray(changed) ? { name: changed.includes('name'), birthDate: changed.includes('birth_date') } : null,
    }
  })
}

/** 409 open-draft-exists の、既にある記録の ID。 */
export function existingRecordId(body: Record<string, unknown>): string | null {
  return typeof body.recordId === 'string' ? body.recordId : null
}

// ---- 過去の記録（受付をまたぐ時系列。REQ-302。docs/specs/record-history.md） ----

/** 記録の種類。 */
export type HistoryRecordType = 'physician_soap' | 'nutrition_guidance' | 'prescription' | 'preinterview' | 'lab-order' | 'nutrition-request'
/** 書いた職員の職種。 */
export type HistoryProfession = 'physician' | 'nurse' | 'dietitian'

export type HistoryRow = Soap & {
  /** O欄に引用した値の件数（値は返らない。版の中身で見る。record-quotations.md 7.3）。 */
  readonly quotationCount: number
  /** 出所が変わった・確かめられない引用がある。 */
  readonly quotationSourceChanged: boolean
  /** この行の患者。画面は開いている患者と照らし、違えば出さない（後で写す・引用する操作が、行の患者と記録・版の ID を使う）。 */
  readonly patientId: string
  readonly recordId: string
  /** 確定した版の ID（下書きは null）。 */
  readonly versionId: string | null
  readonly versionNumber: number
  readonly encounterId: string | null
  readonly recordType: 'physician_soap'
  readonly profession: HistoryProfession
  readonly status: 'finalized' | 'draft'
  readonly author: StaffRef
  readonly clinicalAt: string
  readonly finalizedAt: string | null
  readonly finalizedBy: StaffRef | null
  /** 取消（取消を表示したときだけ返る行）。 */
  readonly voiding: Voiding | null
  readonly rewriteOf: RewriteOf | null
  /** この記録の追記（取消を表示しないときは取消した追記を除く）と、自分の追記の下書き（status が draft）。record-addenda.md 7.3。 */
  readonly addenda: readonly HistoryAddendum[]
  /** 除いた取消した追記の件数（中身なし）。 */
  readonly voidedAddendumCount: number
}

/** 過去の記録の追記（自分の下書きは試みの番号と revision も持つ）。 */
export type HistoryAddendum = AddendumEntry & { readonly attemptNumber: number; readonly revision: number | null; readonly correctionReason: string | null }

/** 時系列に足した前回の処方（今の確定版。訂正した版は versionNumber が2以上。REQ-302 の5。#448）。 */
export type HistoryPrescription = VisitValues & {
  readonly patientId: string
  readonly prescriptionId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly encounterId: string
  readonly profession: HistoryProfession
  readonly author: StaffRef
  /** 時系列を並べ合わせる時刻（受付の時刻）。どの受診のものかは serviceDate・acceptedAt、確定した日時は finalizedAt で出す（#1397）。 */
  readonly clinicalAt: string
  /** 今の版の確定の日時（訂正した版なら、訂正を確定した日時）。 */
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly dispensing: string
  readonly lines: readonly RxLine[]
  /** finalized＝今の確定版。cancelled＝取消した処方（取消を表示したときだけ返る。prescriptions.md 15.7。HZ-139）。 */
  readonly status: 'finalized' | 'cancelled'
  /** 取消（status が cancelled のときだけ値がある）。 */
  readonly cancellation: HistoryPrescriptionCancellation | null
  /** 訂正の下書きがある（訂正中）。写す前に確かめる印（prescriptions.md 15.7）。 */
  readonly correctionInProgress: { readonly author: StaffRef; readonly versionNumber: number } | null
}

/** 処方の取消の区分（mixup＝別の患者・別の受付に確定した）。 */
export type PrescriptionCancelCause = 'mixup' | 'other'

export type HistoryPrescriptionCancellation = {
  readonly cancelledAt: string
  readonly cancelledBy: StaffRef
  readonly cause: PrescriptionCancelCause
  readonly reason: string
}

function prescriptionCancellation(value: unknown): HistoryPrescriptionCancellation | null {
  if (value === null || value === undefined) return null
  const c = rec(value)
  const cause = c.cause
  if (cause !== 'mixup' && cause !== 'other') throw new UnexpectedResponseError('取消の区分の形が違います')
  return { cancelledAt: str(c.cancelledAt, '取消の日時'), cancelledBy: staffRef(c.cancelledBy), cause, reason: str(c.reason, '取消の理由') }
}

/** 時系列に足した確定した検査の指示（lab-orders-ui.md 10節。#532）。読めるのは医師・看護師だけ。 */
export type HistoryLabOrder = VisitValues & {
  readonly patientId: string
  readonly labOrderId: string
  readonly versionId: string
  readonly encounterId: string
  readonly author: StaffRef
  /** 並べ合わせる時刻（受付の時刻。処方の行と同じ）。 */
  readonly clinicalAt: string
  readonly finalizedAt: string
  readonly orderedOn: string
  readonly timing: 'same_day' | 'next_visit' | 'date' | null
  readonly scheduledOn: string | null
  readonly destination: 'outside' | 'inside' | null
  readonly items: readonly { readonly itemNo: number; readonly code: string; readonly name: string; readonly specimen: string | null }[]
  readonly status: 'finalized' | 'cancelled'
  /** 取消（status が cancelled のときだけ）。区分の値は処方と同じ（mixup・other）。 */
  readonly cancellation: { readonly cause: string; readonly reason: string | null; readonly cancelledAt: string; readonly cancelledBy: StaffRef } | null
}

function parseHistoryLabOrder(x: unknown): HistoryLabOrder {
  const f = rec(x)
  // 状態と取消の印は必ず読む。取消した指示を「確定」と出さないため（HZ-139 の形）。食い違えば出さずに止める。
  const status = f.status
  if (status !== 'finalized' && status !== 'cancelled') throw new UnexpectedResponseError('検査の指示の状態の形が違います')
  const c = f.cancellation === null || f.cancellation === undefined ? null : rec(f.cancellation)
  if ((status === 'cancelled') !== (c !== null)) throw new UnexpectedResponseError('検査の指示の状態と取消の印が食い違います')
  const timing = f.timing === 'same_day' || f.timing === 'next_visit' || f.timing === 'date' ? f.timing : null
  const destination = f.destination === 'outside' || f.destination === 'inside' ? f.destination : null
  return {
    patientId: str(f.patientId, '患者ID'),
    labOrderId: str(f.labOrderId, '指示ID'),
    versionId: str(f.versionId, '版ID'),
    encounterId: str(f.encounterId, '受付ID'),
    author: staffRef(f.author),
    clinicalAt: str(f.clinicalAt, '診療の日時'),
    finalizedAt: str(f.finalizedAt, '確定の日時'),
    ...parseVisit(f),
    orderedOn: str(f.orderedOn, '指示の日'),
    timing,
    scheduledOn: typeof f.scheduledOn === 'string' ? f.scheduledOn : null,
    destination,
    items: list(f.items).map((i) => {
      const r = rec(i)
      return { itemNo: num(r.itemNo, '行の番号'), code: str(r.code, '符号'), name: str(r.name, '検査の名前'), specimen: typeof r.specimen === 'string' ? r.specimen : null }
    }),
    status,
    cancellation:
      c === null
        ? null
        : { cause: str(c.cause, '取消の区分'), reason: typeof c.reason === 'string' ? c.reason : null, cancelledAt: str(c.cancelledAt, '取消の日時'), cancelledBy: staffRef(c.cancelledBy) },
  }
}

/** 栄養指導の記録（nutrition-records.md 7.4・15.10）。readState は、読んだ職員が依頼した医師のときだけ値がある。 */
export type HistoryNutritionRecord = Soap &
  Guidance & {
    readonly patientId: string
    readonly recordId: string
    readonly versionId: string | null
    readonly versionNumber: number
    readonly encounterId: string
    readonly status: 'finalized' | 'draft'
    readonly author: StaffRef
    readonly clinicalAt: string
    readonly finalizedAt: string | null
    readonly voiding: Voiding | null
    readonly request: RequestLink | null
    readonly readState: string | null
  }

function parseHistoryNutritionRecord(f: Record<string, unknown>): HistoryNutritionRecord {
  if (f.status !== 'finalized' && f.status !== 'draft') throw new UnexpectedResponseError('記録の状態の形が違います')
  return {
    ...soap(f),
    ...parseGuidance(f),
    patientId: str(f.patientId, '患者ID'),
    recordId: str(f.recordId, '記録ID'),
    versionId: typeof f.versionId === 'string' ? f.versionId : null,
    versionNumber: num(f.versionNumber, '版の番号'),
    encounterId: str(f.encounterId, '受付ID'),
    status: f.status,
    author: staffRef(f.author),
    clinicalAt: str(f.clinicalAt, '診療の日時'),
    finalizedAt: typeof f.finalizedAt === 'string' ? f.finalizedAt : null,
    voiding: voiding(f.voiding),
    request: parseRequestLink(f.nutritionRequest),
    readState: typeof f.readStateForViewer === 'string' ? f.readStateForViewer : null,
  }
}

/** 時系列に足した確定した栄養指導の依頼（lab-orders-and-nutrition-requests.md 7.7。#752）。読めるのは医師・看護師・管理栄養士。 */
export type HistoryNutritionRequest = VisitValues & {
  readonly patientId: string
  readonly nutritionRequestId: string
  readonly versionId: string
  readonly author: StaffRef
  /** 並べ合わせる時刻（受付の時刻。処方の行と同じ）。 */
  readonly clinicalAt: string
  readonly finalizedAt: string
  readonly purpose: string
  readonly requestedGuidance: string
  readonly cautions: string
  readonly status: 'finalized' | 'cancelled'
  /** 取消（status が cancelled のときだけ）。理由は、応答に入っていても受け取らない（取り違えた別の患者のことが書かれうる。HZ-535）。 */
  readonly cancellation: { readonly cause: string; readonly cancelledAt: string; readonly cancelledBy: StaffRef } | null
}

function parseHistoryNutritionRequest(x: unknown): HistoryNutritionRequest {
  const f = rec(x)
  // 取消した依頼を「確定」と出さない（HZ-516）。状態と取消の印が食い違えば、出さずに止める。
  const status = f.status
  if (status !== 'finalized' && status !== 'cancelled') throw new UnexpectedResponseError('栄養指導の依頼の状態の形が違います')
  const c = f.cancellation === null || f.cancellation === undefined ? null : rec(f.cancellation)
  if ((status === 'cancelled') !== (c !== null)) throw new UnexpectedResponseError('栄養指導の依頼の状態と取消の印が食い違います')
  return {
    patientId: str(f.patientId, '患者ID'),
    nutritionRequestId: str(f.nutritionRequestId, '依頼ID'),
    versionId: str(f.versionId, '版ID'),
    author: staffRef(f.author),
    clinicalAt: str(f.clinicalAt, '診療の日時'),
    finalizedAt: str(f.finalizedAt, '確定の日時'),
    ...parseVisit(f),
    purpose: str(f.purpose, '依頼の目的'),
    requestedGuidance: str(f.requestedGuidance, '指導してほしいこと'),
    cautions: str(f.cautions, '注意点'),
    status,
    cancellation: c === null ? null : { cause: str(c.cause, '取消の区分'), cancelledAt: str(c.cancelledAt, '取消の日時'), cancelledBy: staffRef(c.cancelledBy) },
  }
}

/**
 * 時系列に足した検査結果の報告（lab-results-review.md 6.8・13.10。#534）。値は返らない（報告の要約だけ）。読めるのは医師・看護師・管理栄養士。
 * 知らない状態は「未確認」の側に倒す（確認済みと読ませない）。
 */
export type HistoryLabReport = {
  readonly patientId: string
  readonly reportId: string
  readonly clinicalAt: string
  readonly collectedOn: string
  readonly reportedOn: string
  readonly sourceName: string
  readonly itemNames: string
  readonly reviewState: 'pending' | 'pending-corrected' | 'reviewed'
  readonly corrected: boolean
  readonly hasUrgentFlag: boolean
  readonly hasOutOfReference: boolean
  readonly blockedCorrection: boolean
  /** 別の報告で結び付けの取消あり（lab-results-import.md 6.4.1。HZ-528）。 */
  readonly sameSpecimenUnlinked: boolean
}

function parseHistoryLabReport(x: unknown): HistoryLabReport {
  const f = rec(x)
  const state = f.reviewState === 'reviewed' || f.reviewState === 'pending-corrected' ? f.reviewState : 'pending'
  return {
    patientId: str(f.patientId, '患者ID'),
    reportId: str(f.reportId, '報告ID'),
    clinicalAt: str(f.clinicalAt, '採取日'),
    collectedOn: str(f.collectedOn, '採取日'),
    reportedOn: str(f.reportedOn, '届いた日'),
    sourceName: typeof f.sourceName === 'string' ? f.sourceName : '',
    itemNames: typeof f.itemNames === 'string' ? f.itemNames : '',
    reviewState: state,
    corrected: f.correctionState === 'corrected',
    hasUrgentFlag: f.hasUrgentFlag === true,
    hasOutOfReference: f.hasOutOfReference === true,
    blockedCorrection: isRecord(f.blockedCorrection),
    sameSpecimenUnlinked: f.sameSpecimenUnlinked === true,
  }
}

/** 時系列の他のモジュールの項目のうち、画面が種類ごとに分けて読むもの（ここに挙げない種類は処方として読み、形が違えば止める）。 */
const separatelyReadItemTypes = new Set(['preinterview', 'lab-order', 'lab-report', 'nutrition-request'])

export type HistoryOtherDraft = {
  readonly patientId: string
  readonly recordId: string
  readonly encounterId: string | null
  readonly author: StaffRef
  /** 追記の下書きなら元の記録の ID（元の行に「他の医師が追記を書いているか、訂正しています」を出す）。 */
  readonly addendumOfRecordId: string | null
}

/** 時系列の予診の行（preinterview.md 6.8）。 */
export type HistoryPreinterview = PreinterviewRow & { readonly patientId: string; readonly encounterId: string; readonly clinicalAt: string; readonly author: StaffRef }

export type RecordHistory = {
  readonly patientId: string
  readonly records: readonly HistoryRow[]
  /** 栄養指導の記録（#1126、nutrition-records.md 7.4・15.10）。 */
  readonly nutritionRecords: readonly HistoryNutritionRecord[]
  /** この画面が知らない種類の記録の件数。1件でも全体を止めず、出していないことを知らせる（15.13 の前提の直し）。 */
  readonly unknownRecordCount: number
  /** 他のモジュールの項目（いまは処方）。画面が records と診療の日時で並べ合わせる。処方を読めない職種には空。 */
  readonly prescriptions: readonly HistoryPrescription[]
  /** 確定した検査の指示（#532、lab-orders-ui.md 10節）。読めない職種には空。 */
  readonly labOrders: readonly HistoryLabOrder[]
  /** 確定した栄養指導の依頼（#752、lab-orders-and-nutrition-requests.md 7.7）。読めない職種には空。 */
  readonly nutritionRequests: readonly HistoryNutritionRequest[]
  /** 検査結果の報告（#534、lab-results-review.md 6.8・13.10）。値は返らない。読めない職種には空。 */
  readonly labReports: readonly HistoryLabReport[]
  /** 予診（#531、preinterview.md 6.8）。今の版を、測った日時を診療の日時として持つ。管理栄養士には身長・体重だけ（withheld）。 */
  readonly preinterviews: readonly HistoryPreinterview[]
  /** 権限のため一覧に出さなかった項目の種類（中身・件数は返らない）。「ない」ではなく「見せていない」を伝えるのに使う。 */
  readonly omittedItemTypes: readonly (HistoryRecordType | 'lab-report')[]
  readonly truncated: boolean
  readonly otherDrafts: readonly HistoryOtherDraft[]
}

export type HistoryFilter = {
  readonly profession: HistoryProfession | ''
  readonly recordType: HistoryRecordType | ''
  readonly from: string
  readonly to: string
  /** 取消を表示する（既定は出さない。REQ-323 の2、record-corrections.md 7.4）。 */
  readonly includeVoided?: boolean
}

export const noHistoryFilter: HistoryFilter = { profession: '', recordType: '', from: '', to: '', includeVoided: false }

function historyProfession(value: unknown): HistoryProfession {
  if (value === 'physician' || value === 'nurse' || value === 'dietitian') return value
  throw new UnexpectedResponseError('職種の形が違います')
}

/** 時系列の記録を種類ごとに分ける。種類が文字でない行は、応答の形が違うので止める。 */
function rowsOfRecordType(value: unknown): { soap: Record<string, unknown>[]; nutrition: Record<string, unknown>[]; unknown: Record<string, unknown>[] } {
  const rows = list(value).map(rec)
  const typeOf = (r: Record<string, unknown>) => str(r.recordType, '記録の種類')
  return {
    soap: rows.filter((r) => typeOf(r) === 'physician_soap'),
    nutrition: rows.filter((r) => typeOf(r) === 'nutrition_guidance'),
    unknown: rows.filter((r) => typeOf(r) !== 'physician_soap' && typeOf(r) !== 'nutrition_guidance'),
  }
}

/** 患者の過去の記録を読む（患者IDを必ず指定する。応答の患者IDと各行の患者IDは、呼んだ側が開いている患者と照らす）。 */
export function fetchRecordHistory(patientId: PatientId, accessReason: string | null, filter: HistoryFilter): Promise<ApiResult<RecordHistory>> {
  const params = new URLSearchParams()
  if (accessReason !== null) params.set('accessReason', accessReason)
  if (filter.profession !== '') params.set('profession', filter.profession)
  if (filter.recordType !== '') params.set('recordType', filter.recordType)
  if (filter.from !== '') params.set('from', filter.from)
  if (filter.to !== '') params.set('to', filter.to)
  if (filter.includeVoided === true) params.set('includeVoided', 'true')
  const query = params.toString()
  return call('GET', `/api/record-history/${encodeURIComponent(patientId)}${query === '' ? '' : `?${query}`}`, (v) => {
    const r = rec(v)
    const rows = rowsOfRecordType(r.records)
    return {
      patientId: str(r.patientId, '患者ID'),
      nutritionRecords: rows.nutrition.map(parseHistoryNutritionRecord),
      unknownRecordCount: rows.unknown.length,
      omittedItemTypes: r.omittedItemTypes === undefined ? [] : list(r.omittedItemTypes).map((t) => {
        if (t === 'physician_soap' || t === 'nutrition_guidance' || t === 'prescription' || t === 'preinterview' || t === 'lab-order' || t === 'lab-report' || t === 'nutrition-request') return t
        throw new UnexpectedResponseError('記録の種類の形が違います')
      }),
      truncated: r.truncated === true,
      records: rows.soap.map((f): HistoryRow => {
        const status = f.status
        if (status !== 'finalized' && status !== 'draft') throw new UnexpectedResponseError('記録の状態の形が違います')
        return {
          ...soap(f),
          patientId: str(f.patientId, '患者ID'),
          recordId: str(f.recordId, '記録ID'),
          versionId: typeof f.versionId === 'string' ? f.versionId : null,
          versionNumber: num(f.versionNumber, '版の番号'),
          encounterId: typeof f.encounterId === 'string' ? f.encounterId : null,
          recordType: 'physician_soap',
          profession: historyProfession(f.profession),
          status,
          author: staffRef(f.author),
          clinicalAt: str(f.clinicalAt, '診療の日時'),
          finalizedAt: typeof f.finalizedAt === 'string' ? f.finalizedAt : null,
          finalizedBy: isRecord(f.finalizedBy) ? staffRef(f.finalizedBy) : null,
          voiding: voiding(f.voiding),
          rewriteOf: rewriteOf(f.rewriteOf),
          addenda: f.addenda === undefined ? [] : list(f.addenda).map((a): HistoryAddendum => {
            const x = rec(a)
            return {
              ...addendumEntry(x),
              // 自分の下書きの行には必ず入る。保存・確定で送る番号なので、ないときに推し量らず読めない応答とする（#1183）。確定した版の行にはない（使わない）。
              attemptNumber: x.status === 'draft' || x.attemptNumber !== undefined ? num(x.attemptNumber, '試みの番号') : 1,
              revision: typeof x.revision === 'number' ? num(x.revision, '下書きの版') : null,
              correctionReason: typeof x.correctionReason === 'string' ? x.correctionReason : null,
            }
          }),
          voidedAddendumCount: voidedAddendumCount(f.voidedAddendumCount),
          quotationCount: typeof f.quotationCount === 'number' ? num(f.quotationCount, '引用の件数') : 0,
          quotationSourceChanged: f.quotationSourceChanged === true,
        }
      }),
      preinterviews: list(r.otherItems).filter((x) => isRecord(x) && x.recordType === 'preinterview').map((x): HistoryPreinterview => {
        const f = rec(x)
        return { ...parsePreinterviewRow(f), patientId: str(f.patientId, '患者ID'), encounterId: str(f.encounterId, '受付ID'), clinicalAt: str(f.clinicalAt, '診療の日時'), author: staffRef(f.author) }
      }),
      labOrders: list(r.otherItems).filter((x) => isRecord(x) && x.recordType === 'lab-order').map(parseHistoryLabOrder),
      nutritionRequests: list(r.otherItems).filter((x) => isRecord(x) && x.recordType === 'nutrition-request').map(parseHistoryNutritionRequest),
      labReports: list(r.otherItems).filter((x) => isRecord(x) && x.recordType === 'lab-report').map(parseHistoryLabReport),
      prescriptions: list(r.otherItems).filter((x) => !(isRecord(x) && typeof x.recordType === 'string' && separatelyReadItemTypes.has(x.recordType))).map((x): HistoryPrescription => {
        const f = rec(x)
        if (f.recordType !== 'prescription') throw new UnexpectedResponseError('記録の種類の形が違います')
        // 状態と取消の印は必ず読む。取消した処方を「確定」と出さないため（HZ-139）。状態と取消の有無が食い違えば、出さずに止める。
        const status = f.status
        if (status !== 'finalized' && status !== 'cancelled') throw new UnexpectedResponseError('処方の状態の形が違います')
        const cancellation = prescriptionCancellation(f.cancellation)
        if ((status === 'cancelled') !== (cancellation !== null)) throw new UnexpectedResponseError('処方の状態と取消の印が食い違います')
        const progress = f.correctionInProgress
        return {
          patientId: str(f.patientId, '患者ID'),
          prescriptionId: str(f.prescriptionId, '処方ID'),
          versionId: str(f.versionId, '版ID'),
          versionNumber: num(f.versionNumber, '版の番号'),
          encounterId: str(f.encounterId, '受付ID'),
          profession: historyProfession(f.profession),
          author: staffRef(f.author),
          clinicalAt: str(f.clinicalAt, '診療の日時'),
          finalizedAt: str(f.finalizedAt, '確定の日時'),
          ...parseVisit(f),
          finalizedBy: staffRef(f.finalizedBy),
          dispensing: str(f.dispensing, '院内・院外'),
          lines: list(f.lines).map(parseRxLine),
          status,
          cancellation,
          correctionInProgress: isRecord(progress) ? { author: staffRef(progress.author), versionNumber: num(progress.versionNumber, '訂正の版の番号') } : null,
        }
      }),
      otherDrafts: list(r.otherDrafts).map((x): HistoryOtherDraft => {
        const o = rec(x)
        return {
          patientId: str(o.patientId, '患者ID'),
          recordId: str(o.recordId, '記録ID'),
          encounterId: typeof o.encounterId === 'string' ? o.encounterId : null,
          author: staffRef(o.author),
          addendumOfRecordId: typeof o.addendumOfRecordId === 'string' ? o.addendumOfRecordId : null,
        }
      }),
    }
  })
}

// ---- この受付より前の受診（#1364。docs/specs/record-history.md 7節） ----

/** 訂正の下書きがある（書いている職員と、書いている版の番号だけ。中身は返らない）。 */
export type InProgress = { readonly author: StaffRef; readonly versionNumber: number }
/** まだ一度も確定していない下書き（書き手だけ）。 */
export type PastDraft = { readonly author: StaffRef; readonly mine: boolean }

export type PastAddendum = AddendumEntry & { readonly patientId: string; readonly correctionInProgress: InProgress | null }

export type PastRecord = Soap & {
  readonly patientId: string
  readonly encounterId: string
  readonly recordId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly author: StaffRef
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly quotations: readonly Quotation[]
  /** 取消した記録から写して書き直したもの。 */
  readonly rewritten: boolean
  readonly correctionInProgress: InProgress | null
  readonly addenda: readonly PastAddendum[]
  readonly voidedAddendumCount: number
}

export type PastPrescription = {
  readonly patientId: string
  readonly encounterId: string
  readonly prescriptionId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly dispensing: string
  readonly lines: readonly RxLine[]
  readonly correctionInProgress: InProgress | null
}

/** 前の受診の1件。処方を読めない職種には、処方の3つが null（「ない」と「読めない」を分ける）。 */
export type PastVisit = VisitValues & {
  readonly encounterId: string
  readonly patientId: string
  readonly attendingPhysician: StaffRef
  readonly visitKind: VisitKind
  readonly records: readonly PastRecord[]
  readonly voidedRecordCount: number
  readonly recordDrafts: readonly PastDraft[]
  readonly prescriptions: readonly PastPrescription[] | null
  readonly cancelledPrescriptionCount: number | null
  readonly prescriptionDrafts: readonly PastDraft[] | null
}

/** 「前回」の指定（7.4。サーバーが決める）。serviceDate が null なら、当たる受診がない。 */
export type PastDay = { readonly serviceDate: string | null; readonly encounterIds: readonly string[] }
export type PickedDay = PastDay & { readonly skippedEncounterCount: number }

export type PreviousVisits = {
  readonly encounterId: string
  readonly patientId: string
  readonly serviceDate: string
  readonly serviceDateIsToday: boolean
  readonly readAt: string
  readonly hasLaterVisits: boolean
  /** 続きの読みでは null。 */
  readonly previous: { readonly visit: PastDay; readonly records: PickedDay; readonly prescriptions: PickedDay | null } | null
  readonly visits: readonly PastVisit[]
  readonly referencedVisits: readonly PastVisit[]
  readonly nextBefore: string | null
}

function flag(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function inProgress(value: unknown): InProgress | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { author: staffRef(r.author), versionNumber: num(r.versionNumber, '訂正の下書きの版の番号') }
}

const pastDrafts = (value: unknown): PastDraft[] =>
  list(value).map((x) => {
    const d = rec(x)
    return { author: staffRef(d.author), mine: d.mine === true }
  })

function pastRecord(value: unknown): PastRecord {
  const r = rec(value)
  return {
    ...soap(r),
    patientId: str(r.patientId, '記録の患者ID'),
    encounterId: str(r.encounterId, '記録の受付ID'),
    recordId: str(r.recordId, '記録ID'),
    versionId: str(r.versionId, '版ID'),
    versionNumber: num(r.versionNumber, '版の番号'),
    author: staffRef(r.author),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    quotations: parseQuotations(r.quotations),
    rewritten: r.rewriteOf !== null && r.rewriteOf !== undefined,
    correctionInProgress: inProgress(r.correctionInProgress),
    addenda: list(r.addenda).map((x) => ({ ...addendumEntry(x), patientId: str(rec(x).patientId, '追記の患者ID'), correctionInProgress: inProgress(rec(x).correctionInProgress) })),
    voidedAddendumCount: num(r.voidedAddendumCount, '取消した追記の件数'),
  }
}

function pastPrescription(value: unknown): PastPrescription {
  const r = rec(value)
  return {
    patientId: str(r.patientId, '処方の患者ID'),
    encounterId: str(r.encounterId, '処方の受付ID'),
    prescriptionId: str(r.prescriptionId, '処方ID'),
    versionId: str(r.versionId, '処方の版ID'),
    versionNumber: num(r.versionNumber, '処方の版の番号'),
    finalizedAt: str(r.finalizedAt, '処方の確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    dispensing: str(r.dispensing, '院外・院内'),
    lines: list(r.lines).map(parseRxLine),
    correctionInProgress: inProgress(r.correctionInProgress),
  }
}

function pastVisit(value: unknown): PastVisit {
  const v = rec(value)
  if (v.visitKind !== 'first' && v.visitKind !== 'return') throw new UnexpectedResponseError('来院の種類の形が違います')
  return {
    ...parseVisit(v),
    encounterId: str(v.encounterId, '受付ID'),
    patientId: str(v.patientId, '受診の患者ID'),
    attendingPhysician: staffRef(v.attendingPhysician),
    visitKind: v.visitKind,
    records: list(v.records).map(pastRecord),
    voidedRecordCount: num(v.voidedRecordCount, '取消した記録の件数'),
    recordDrafts: pastDrafts(v.recordDrafts),
    prescriptions: v.prescriptions === null ? null : list(v.prescriptions).map(pastPrescription),
    cancelledPrescriptionCount: v.cancelledPrescriptionCount === null ? null : num(v.cancelledPrescriptionCount, '取消した処方の件数'),
    prescriptionDrafts: v.prescriptionDrafts === null ? null : pastDrafts(v.prescriptionDrafts),
  }
}

function pastDay(value: unknown): PastDay {
  const d = rec(value)
  return { serviceDate: d.serviceDate === null ? null : str(d.serviceDate, '前回の診療日'), encounterIds: list(d.encounterIds).map((id) => str(id, '前回の受付ID')) }
}

const pickedDay = (value: unknown): PickedDay => ({ ...pastDay(value), skippedEncounterCount: num(rec(value).skippedEncounterCount, '間の受付の件数') })

/** この受付より前の受診と、「前回」の指定。before は続きの位置（前の応答の nextBefore）。 */
export function fetchPreviousVisits(encounterId: string, accessReason: string | null, before: string | null = null): Promise<ApiResult<PreviousVisits>> {
  const query = [...(accessReason === null ? [] : [`accessReason=${encodeURIComponent(accessReason)}`]), ...(before === null ? [] : [`before=${encodeURIComponent(before)}`])].join('&')
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/previous-visits${query === '' ? '' : `?${query}`}`, (v) => {
    const r = rec(v)
    const p = r.previous === null ? null : rec(r.previous)
    if (p === null && before === null) throw new UnexpectedResponseError('前回の指定がありません')
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: str(r.patientId, '患者ID'),
      serviceDate: str(r.serviceDate, '診療日'),
      serviceDateIsToday: flag(r.serviceDateIsToday, '今日の受付か'),
      readAt: str(r.readAt, '読んだ時刻'),
      hasLaterVisits: flag(r.hasLaterVisits, '後の受診があるか'),
      previous: p === null ? null : { visit: pastDay(p.visit), records: pickedDay(p.records), prescriptions: p.prescriptions === null ? null : pickedDay(p.prescriptions) },
      visits: list(r.visits).map(pastVisit),
      referencedVisits: list(r.referencedVisits).map(pastVisit),
      nextBefore: r.nextBefore === null ? null : str(r.nextBefore, '続きの位置'),
    }
  })
}
