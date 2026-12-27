// 文書（療養計画書・紹介状など）の API（docs/specs/documents.md 6・7節、足した項目は 26.2）を呼ぶ口。API の形の正本は設計メモ。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 応答の患者・受付・文書の ID が、開いているものと同じかは、ここでは照らさない（照らす相手は画面が持つ。20.13 の4）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult } from '../patients/api'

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

const optNum = (value: unknown): number | null => (typeof value === 'number' ? value : null)

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

const strings = (value: unknown): string[] => list(value).map((v) => str(v, '項目'))
const orNull = <T>(value: unknown, parse: (v: unknown) => T): T | null => (value === null || value === undefined ? null : parse(value))
const enc = encodeURIComponent

// ---------- 件数と見直しの時期（6.10・26.1・26.2） ----------

/** 療養計画書の直前の交付と、設定の月数。日付の計算はサーバーがする（HZ-595）。 */
export type CarePlanReview = {
  readonly handedOverOn: string
  readonly months: number
  readonly days: number
  readonly highlight: boolean
  readonly highlightAfterMonths: number | null
  readonly settingUnreadable: boolean
}

export type DocumentCounts = {
  /** 生きている下書きの数（受付ごと。0件の受付は入らない）。 */
  readonly draftsByEncounter: readonly { readonly encounterId: string; readonly drafts: number }[]
  /** null は「交付の記録なし」。 */
  readonly review: CarePlanReview | null
}

const parseReview = (value: unknown): CarePlanReview | null =>
  orNull(value, (v) => {
    const r = rec(v)
    return {
      handedOverOn: str(r.handedOverOn, '直前の交付の日'),
      months: num(r.months, '経過の月数'),
      days: num(r.days, '経過の日数'),
      highlight: r.highlight === true,
      highlightAfterMonths: optNum(r.highlightAfterMonths),
      settingUnreadable: r.settingUnreadable === true,
    }
  })

/** 件数の口と一覧に共通の項目。医師に足した2つの項目が応答になければ、0件・記録なしとは読まず、形が違うとする（26.1。HZ-595・HZ-599）。 */
function parseCounts(r: Record<string, unknown>): DocumentCounts {
  const counts = rec(r.counts)
  if (r.carePlanReview === undefined) throw new UnexpectedResponseError('見直しの時期がありません')
  return {
    draftsByEncounter: list(counts.draftsByEncounter).map((v) => {
      const d = rec(v)
      return { encounterId: str(d.encounterId, '受付ID'), drafts: num(d.drafts, '下書きの件数') }
    }),
    review: parseReview(r.carePlanReview),
  }
}

const reasonQuery = (accessReason: string | null) => (accessReason === null ? '' : `accessReason=${enc(accessReason)}`)

export type PatientCounts = { readonly patientId: string; readonly counts: DocumentCounts }

export function fetchDocumentCounts(patientId: string, accessReason: string | null): Promise<ApiResult<PatientCounts>> {
  const q = reasonQuery(accessReason)
  return call('GET', `/api/patients/${enc(patientId)}/document-counts${q === '' ? '' : `?${q}`}`, (v) => {
    const r = rec(v)
    return { patientId: str(r.patientId, '患者ID'), counts: parseCounts(r) }
  })
}

// ---------- 一覧（7.1） ----------

export type DraftHead = {
  readonly kind: 'new' | 'correction'
  readonly authorName: string | null
  readonly lastSavedAt: string
  readonly isMine: boolean
  readonly versionNumber: number
  readonly attemptNumber: number
}

const parseDraftHead = (value: unknown): DraftHead => {
  const r = rec(value)
  return {
    kind: r.kind === 'correction' ? 'correction' : 'new',
    authorName: optStr(r.authorName),
    lastSavedAt: str(r.lastSavedAt, '最後の保存'),
    isMine: r.isMine === true,
    versionNumber: num(r.versionNumber, '版の番号'),
    attemptNumber: num(r.attemptNumber, '試みの番号'),
  }
}

export type DocumentRow = {
  readonly documentId: string
  readonly kind: string
  readonly title: string
  readonly encounterId: string
  readonly status: string
  readonly cancelledAt: string | null
  readonly draft: DraftHead | null
  /** 今の版（最も新しい確定版）。 */
  readonly latest: { readonly versionNumber: number; readonly finalizedAt: string } | null
}

export type DocumentList = { readonly patientId: string; readonly counts: DocumentCounts; readonly documents: readonly DocumentRow[] }

export function fetchDocuments(patientId: string, accessReason: string | null): Promise<ApiResult<DocumentList>> {
  const q = reasonQuery(accessReason)
  return call('GET', `/api/patients/${enc(patientId)}/documents${q === '' ? '' : `?${q}`}`, (v) => {
    const r = rec(v)
    return {
      patientId: str(r.patientId, '患者ID'),
      counts: parseCounts(r),
      documents: list(r.documents).map((item) => {
        const d = rec(item)
        const versions = list(d.versions).map((x) => {
          const ver = rec(x)
          return { versionNumber: num(ver.versionNumber, '版の番号'), finalizedAt: str(ver.finalizedAt, '確定の時刻') }
        })
        return {
          documentId: str(d.documentId, '文書ID'),
          kind: str(d.kind, '文書の種類'),
          title: str(d.title, '文書の題'),
          encounterId: str(rec(d.encounter).encounterId, '受付ID'),
          status: str(d.status, '文書の状態'),
          cancelledAt: optStr(d.cancelledAt),
          draft: orNull(d.draft, parseDraftHead),
          latest: versions.reduce<DocumentRow['latest']>((a, b) => (a === null || b.versionNumber > a.versionNumber ? b : a), null),
        }
      }),
    }
  })
}

// ---------- 様式（7.2） ----------

export type TemplateChoice = { readonly templateId: string; readonly kind: string; readonly name: string; readonly title: string }

/** 使っている様式（作るときに選ぶもの）。 */
export function fetchActiveTemplates(): Promise<ApiResult<readonly TemplateChoice[]>> {
  return call('GET', '/api/document-templates', (v) =>
    list(rec(v).templates)
      .map(rec)
      .filter((t) => t.active === true)
      .map((t) => ({ templateId: str(t.templateId, '様式ID'), kind: str(t.kind, '文書の種類'), name: str(t.name, '様式の名前'), title: str(t.title, '文書の題') })),
  )
}

// ---------- 文書の中身（7.1・8.1） ----------

/** 差し込みの元を指すもの（値は送らない。6.4 の2）。 */
export type SourceRef = { readonly sourceKind: string; readonly sourceId: string; readonly source2Id: string | null }

/** 差し込んだ時の値の写し。 */
export type SourceValue = SourceRef & {
  readonly itemCode: string | null
  readonly itemName: string | null
  readonly value: string | null
  readonly value2: string | null
  readonly unit: string | null
  readonly measuredAt: string | null
  readonly collectedOn: string | null
  readonly recordedByName: string | null
  readonly text: string | null
}

export type SourceState = 'current' | 'superseded' | 'withdrawn' | 'unlinked' | 'unknown'

/** 欄に差し込んだ値と、元の今の状態（20.10）。 */
export type FieldSource = SourceValue & {
  readonly state: SourceState
  readonly linkReviewMissing: boolean
  readonly blockedCorrection: boolean
  readonly reportId: string | null
  readonly currentValue: SourceValue | null
  readonly currentVersionNumber: number | null
}

const optRef = (value: unknown): string | null => (typeof value === 'string' && value !== '' ? value : null)

function parseSourceValue(r: Record<string, unknown>): SourceValue {
  return {
    sourceKind: str(r.sourceKind, '差し込みの種類'),
    sourceId: str(r.sourceId, '差し込みの元のID'),
    source2Id: optRef(r.source2Id),
    itemCode: optStr(r.itemCode),
    itemName: optStr(r.itemName),
    value: optStr(r.value),
    value2: optStr(r.value2),
    unit: optStr(r.unit),
    measuredAt: optStr(r.measuredAt),
    collectedOn: optStr(r.collectedOn),
    recordedByName: optStr(r.recordedByName),
    text: optStr(r.text),
  }
}

/** 知らない状態は「確かめられない」にする（今の値だと読ませない）。 */
const parseState = (value: unknown): SourceState => (value === 'current' || value === 'superseded' || value === 'withdrawn' || value === 'unlinked' ? value : 'unknown')

function parseFieldSource(value: unknown): FieldSource {
  const r = rec(value)
  return {
    ...parseSourceValue(r),
    state: parseState(r.sourceState),
    linkReviewMissing: r.linkReviewMissing === true,
    blockedCorrection: r.blockedCorrection === true,
    reportId: optRef(r.reportId),
    currentValue: orNull(r.currentValue, (v) => parseSourceValue(rec(v))),
    currentVersionNumber: optNum(r.currentVersionNumber),
  }
}

/** 写した元（または知らせが指す元）の文書の版。 */
export type OtherVersion = { readonly number: number; readonly currentNumber: number; readonly date: string }

const parseOther = (value: unknown): OtherVersion | null =>
  orNull(value, (v) => {
    const r = rec(v)
    return { number: num(r.number, '版の番号'), currentNumber: num(r.currentNumber, '今の版の番号'), date: str(r.date, '文書の日付') }
  })

export type DocumentField = {
  readonly fieldKey: string
  readonly kind: string
  readonly label: string
  readonly role: string | null
  readonly required: boolean
  readonly unitText: string | null
  readonly valueOrigin: string | null
  readonly text: string | null
  readonly checked: boolean
  readonly choices: readonly { readonly choiceKey: string; readonly label: string }[]
  readonly selected: readonly string[]
  readonly value: string | null
  readonly value2: string | null
  readonly valueDate: string | null
  readonly source: FieldSource | null
  readonly sources: readonly FieldSource[]
  readonly copied: { readonly state: 'current' | 'superseded' | 'cancelled' | 'unknown'; readonly from: OtherVersion | null; readonly unchanged: boolean | null } | null
}

function parseField(value: unknown): DocumentField {
  const r = rec(value)
  const state = r.copiedSourceState
  return {
    fieldKey: str(r.fieldKey, '欄の名前'),
    kind: str(r.kind, '欄の種類'),
    label: str(r.label, '欄の見出し'),
    role: optStr(r.role),
    required: r.required === true,
    unitText: optStr(r.unitText),
    valueOrigin: optStr(r.valueOrigin),
    text: optStr(r.text),
    checked: r.checked === true,
    choices: r.choices === undefined || r.choices === null ? [] : list(r.choices).map((c) => ({ choiceKey: str(rec(c).choiceKey, '選択肢'), label: str(rec(c).label, '選択肢の名前') })),
    selected: r.selected === undefined || r.selected === null ? [] : strings(r.selected),
    value: optStr(r.value),
    value2: optStr(r.value2),
    valueDate: optStr(r.valueDate),
    source: orNull(r.source, parseFieldSource),
    sources: r.sources === undefined || r.sources === null ? [] : list(r.sources).map(parseFieldSource),
    copied:
      state === undefined || state === null
        ? null
        : { state: state === 'current' || state === 'superseded' || state === 'cancelled' ? state : 'unknown', from: parseOther(r.copiedFrom), unchanged: typeof r.copiedUnchanged === 'boolean' ? r.copiedUnchanged : null },
  }
}

export type PlanRound = { readonly kind: 'initial' | 'continuation'; readonly number: number | null }

const parseRound = (value: unknown): PlanRound | null =>
  orNull(value, (v) => {
    const r = rec(v)
    if (r.kind !== 'initial' && r.kind !== 'continuation') throw new UnexpectedResponseError('回の形が違います')
    return { kind: r.kind, number: optNum(r.number) }
  })

/** 確定の前に1件ずつ確かめる知らせ（6.7）。 */
export type DocumentNotice = { readonly fieldKey: string; readonly kind: string; readonly observedId: string; readonly document: OtherVersion | null }

const parseNotice = (value: unknown): DocumentNotice => {
  const r = rec(value)
  return { fieldKey: str(r.fieldKey, '欄の名前'), kind: str(r.kind, '知らせの種類'), observedId: str(r.observedId, '知らせのID'), document: parseOther(r.document) }
}

/** 下書き・版に共通の中身。 */
export type DocumentContent = { readonly entryDate: string | null; readonly planRound: PlanRound | null; readonly fields: readonly DocumentField[] }

export type MyDraft = DraftHead & DocumentContent & { readonly revision: number; readonly correctionReason: string | null; readonly notices: readonly DocumentNotice[] }

export type FinalizedVersion = DocumentContent & { readonly versionId: string; readonly versionNumber: number; readonly finalizedAt: string; readonly finalizedByName: string | null }

const parseContent = (r: Record<string, unknown>): DocumentContent => ({ entryDate: optStr(r.entryDate), planRound: parseRound(r.planRound), fields: list(r.fields).map(parseField) })

const parseVersion = (value: unknown): FinalizedVersion => {
  const r = rec(value)
  return { ...parseContent(r), versionId: str(r.versionId, '版ID'), versionNumber: num(r.versionNumber, '版の番号'), finalizedAt: str(r.finalizedAt, '確定の時刻'), finalizedByName: optStr(r.finalizedByName) }
}

export type DocumentRead = {
  readonly documentId: string
  readonly patientId: string
  readonly kind: string
  readonly title: string
  readonly encounter: { readonly encounterId: string; readonly acceptedAt: string; readonly isToday: boolean; readonly departmentName: string | null }
  /** 生きている下書き。中身（mine）は、書き手にだけ返る。 */
  readonly draft: DraftHead | null
  readonly mine: MyDraft | null
  readonly version: FinalizedVersion | null
}

function parseDocument(v: unknown): DocumentRead {
  const r = rec(v)
  const e = rec(r.encounter)
  const draft = orNull(r.draft, parseDraftHead)
  return {
    documentId: str(r.documentId, '文書ID'),
    patientId: str(r.patientId, '患者ID'),
    kind: str(r.kind, '文書の種類'),
    title: str(r.title, '文書の題'),
    encounter: { encounterId: str(e.encounterId, '受付ID'), acceptedAt: str(e.acceptedAt, '受付の時刻'), isToday: e.isToday === true, departmentName: optStr(e.departmentName) },
    draft,
    mine:
      draft === null || !draft.isMine
        ? null
        : ((d) => ({ ...draft, ...parseContent(d), revision: num(d.revision, '下書きの番号'), correctionReason: optStr(d.correctionReason), notices: list(d.notices).map(parseNotice) }))(rec(r.draft)),
    version: orNull(r.version, (x) => (rec(x).fields === undefined ? null : parseVersion(x))),
  }
}

/** 開いている患者・受付（どの口にも付ける）。 */
export type Target = { readonly patientId: string; readonly encounterId: string }

const targetQuery = (t: Target, accessReason: string | null) => `patientId=${enc(t.patientId)}&encounterId=${enc(t.encounterId)}${accessReason === null ? '' : `&${reasonQuery(accessReason)}`}`
const at = (documentId: string) => `/api/documents/${enc(documentId)}`

export const fetchDocument = (documentId: string, t: Target, accessReason: string | null): Promise<ApiResult<DocumentRead>> => call('GET', `${at(documentId)}?${targetQuery(t, accessReason)}`, parseDocument)

/** 番号の合う版の中身（今の版でなければ、版の一覧から ID を探して読む）。その番号の版がなければ null。 */
export async function fetchVersionNumbered(documentId: string, versionNumber: number, t: Target, accessReason: string | null): Promise<FinalizedVersion | null> {
  const q = targetQuery(t, accessReason)
  const all = await call('GET', `${at(documentId)}/versions?${q}`, (v) =>
    list(rec(v).versions).map((x) => {
      const r = rec(x)
      return { versionId: str(r.versionId, '版ID'), versionNumber: num(r.versionNumber, '版の番号') }
    }),
  )
  if (!all.ok) throw new UnexpectedResponseError('版の一覧を読めませんでした')
  const found = all.value.find((v) => v.versionNumber === versionNumber)
  if (found === undefined) return null
  const one = await call('GET', `${at(documentId)}/versions/${enc(found.versionId)}?${q}`, (v) => {
    const r = rec(v)
    return parseVersion(isRecord(r.version) ? r.version : r)
  })
  if (!one.ok) throw new UnexpectedResponseError('版を読めませんでした')
  return one.value
}

// ---------- 候補と写す元 ----------

export type Candidate = SourceValue & { readonly date: string | null; readonly sourceName: string | null; readonly insertable: boolean; readonly reason: string | null; readonly reportId: string | null }

export type FieldCandidates = { readonly fieldKey: string; readonly truncated: boolean; readonly nextBefore: string | null; readonly candidates: readonly Candidate[] }

export function fetchCandidates(documentId: string, t: Target, accessReason: string | null, before: string | null = null): Promise<ApiResult<readonly FieldCandidates[]>> {
  return call('GET', `${at(documentId)}/source-candidates?${targetQuery(t, accessReason)}${before === null ? '' : `&before=${enc(before)}`}`, (v) =>
    list(rec(v).fields).map((x) => {
      const r = rec(x)
      return {
        fieldKey: str(r.fieldKey, '欄の名前'),
        truncated: r.truncated === true,
        nextBefore: optStr(r.nextBefore),
        candidates: list(r.candidates).map((y) => {
          const c = rec(y)
          return { ...parseSourceValue(c), date: optStr(c.date), sourceName: optStr(c.sourceName), insertable: c.insertable === true, reason: optStr(c.reason), reportId: optRef(c.reportId) }
        }),
      }
    }),
  )
}

export type CopySource = FinalizedVersion & { readonly documentId: string }

export function fetchCopySources(documentId: string, t: Target, accessReason: string | null): Promise<ApiResult<readonly CopySource[]>> {
  return call('GET', `${at(documentId)}/copy-sources?${targetQuery(t, accessReason)}`, (v) => list(rec(v).sources).map((x) => ({ ...parseVersion(x), documentId: str(rec(x).documentId, '文書ID') })))
}

// ---------- 書き込み（6.2・6.4・6.5・6.6） ----------

export type CreatedDocument = { readonly documentId: string }

export const createDocument = (encounterId: string, body: { readonly requestId: string; readonly patientId: string; readonly templateId: string }): Promise<ApiResult<CreatedDocument>> =>
  call('POST', `/api/encounters/${enc(encounterId)}/documents`, (v) => ({ documentId: str(rec(v).documentId, '文書ID') }), body)

/** 見ている下書きを名指しする番号（#1306）。revision は下書きごとに1から数えるので、それだけでは別の下書きと見分けられない。 */
export type DraftNumbers = { readonly versionNumber: number; readonly attemptNumber: number }

export type SentField = {
  readonly fieldKey: string
  readonly text?: string | null
  readonly checked?: boolean
  readonly selected?: readonly string[]
  readonly value?: string | null
  readonly value2?: string | null
  readonly valueDate?: string | null
  readonly source?: SourceRef | null
  readonly sources?: readonly SourceRef[]
}

export type SaveBody = Target &
  DraftNumbers & {
    readonly expectedRevision: number
    readonly entryDate: string | null
    readonly planRound: PlanRound | null
    readonly correctionReason: string | null
    readonly fields: readonly SentField[]
  }

const parseRevision = (v: unknown) => num(rec(v).revision, '下書きの番号')

export const saveDocumentDraft = (documentId: string, body: SaveBody): Promise<ApiResult<number>> => call('PUT', `${at(documentId)}/draft`, parseRevision, body)

export type CopyBody = Target & DraftNumbers & { readonly expectedRevision: number; readonly sourceVersionId: string; readonly fieldKeys: readonly string[]; readonly overwrite: readonly string[] }

export const copyToDraft = (documentId: string, body: CopyBody): Promise<ApiResult<number>> => call('POST', `${at(documentId)}/draft/copies`, parseRevision, body)

export type DiscardBody = Target & DraftNumbers & { readonly requestId: string; readonly reason: string }

export const discardDocumentDraft = (documentId: string, body: DiscardBody): Promise<ApiResult<null>> => call('POST', `${at(documentId)}/draft/discard`, () => null, body)

export type Acknowledged = { readonly fieldKey: string; readonly kind: string; readonly observedId: string }
export type FinalizeBody = Target & DraftNumbers & { readonly requestId: string; readonly expectedRevision: number; readonly acknowledged: readonly Acknowledged[] }

export const finalizeDocument = (documentId: string, body: FinalizeBody): Promise<ApiResult<{ readonly versionNumber: number }>> =>
  call('POST', `${at(documentId)}/finalize`, (v) => ({ versionNumber: num(rec(v).versionNumber, '版の番号') }), body)
