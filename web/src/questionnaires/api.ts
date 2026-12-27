// 問診（docs/specs/questionnaire-intake.md 6・7節）のAPIを呼ぶ口。形の正本は設計メモ。
// 読みも書き込みも、今の患者と受付をいつも名指しする（サーバーの照合の前提。6.1・7.3）。応答は使う項目だけを確かめて型にする。
// 画像（Blob）・添付（生の本文）・60秒ごとの読み直し（見出しの印）があるので、JSON だけの共通の口（patients/api.ts の call）は使わない。
import { requestToken, UnexpectedResponseError } from '../auth/session'
import { parseStaff, problemPrefix, type StaffRef } from '../patients/api'

export type StandardKind = 'allergies' | 'current_medications' | 'chief_complaint' | 'onset'
/** 画面の並び（17.5）。アレルギー・服用中の薬が先頭。 */
export const standardOrder: readonly StandardKind[] = ['allergies', 'current_medications', 'chief_complaint', 'onset']
export type Presence = 'yes' | 'no' | 'unknown'
export type ImageKind = 'questionnaire' | 'brought_document'
export type ChangeKind = 'linked' | 'unlinked' | 'entry_saved' | 'image_attached' | 'image_transferred' | 'image_removed'

export type Answer = {
  readonly itemId: string
  readonly itemName: string
  readonly itemKind: 'text' | 'presence'
  readonly standardKind: StandardKind | null
  readonly presence: Presence | null
  readonly text: string | null
}
export type Entry = { readonly versionNumber: number; readonly enteredAt: string; readonly enteredBy: StaffRef; readonly freeText: string | null; readonly answers: readonly Answer[] }
export type QuestionnaireImage = {
  readonly imageId: string
  readonly kind: ImageKind
  readonly width: number
  readonly height: number
  readonly attachedAt: string
  readonly attachedBy: StaffRef
}
export type StandardAnswer = { readonly standardKind: StandardKind; readonly answered: boolean; readonly presence: Presence | null; readonly text: string | null }
export type Confirmation =
  | { readonly state: 'unconfirmed' }
  | {
      readonly state: 'confirmed' | 'changed-after-confirmation'
      readonly confirmedAt: string
      readonly confirmedBy: StaffRef
      readonly confirmedProfession: string | null
      readonly confirmedThroughChangeNumber: number
      readonly confirmedEntryVersionNumber: number | null
      readonly confirmedEntryEnteredBy: StaffRef | null
      readonly confirmedByAlsoChanged: boolean
      readonly confirmedStandardAnswers: readonly StandardAnswer[]
    }
export type Questionnaire = {
  readonly questionnaireId: string
  readonly changeNumber: number
  readonly linkNumber: number
  readonly entry: Entry | null
  readonly images: readonly QuestionnaireImage[]
  /** 標準の項目のうち未入力のもの。画面は答えの一覧から推し量らず、これだけで決める（17.3、HZ-610）。 */
  readonly unansweredStandardKinds: readonly StandardKind[]
  readonly changeTiming: 'none' | 'after-examination-started' | 'after-examination-finished'
  readonly lastChangedAt: string
  readonly lastChangeKind: ChangeKind
  readonly confirmation: Confirmation
}
export type Unlinked = { readonly questionnaireId: string; readonly unlinkedAt: string; readonly unlinkedBy: StaffRef; readonly reason: string }
export type QuestionnaireRead = {
  readonly patientId: string
  readonly encounterId: string
  readonly questionnaire: Questionnaire | null
  readonly unlinked: readonly Unlinked[]
  readonly openToken: string | null
}
export type Change = { readonly changeNumber: number; readonly kind: ChangeKind; readonly at: string; readonly by: StaffRef }
export type HistoryEntry = Entry & { readonly changeNumber: number; readonly unansweredStandardKinds: readonly StandardKind[]; readonly correctionReason: string | null }
export type RemovalReason = 'wrong_patient' | 'unreadable' | 'duplicate' | 'other'
export type HistoryImage = QuestionnaireImage & {
  /** 加わった変更の番号（ない応答では、時刻で決める）。 */
  readonly changeNumber: number | null
  readonly removal: { readonly reasonKind: RemovalReason; readonly reason: string | null; readonly removedAt: string; readonly removedBy: StaffRef | null; readonly changeNumber: number } | null
}
export type HistoryLink = { readonly linkNumber: number; readonly linkedAt: string; readonly linkedBy: StaffRef; readonly unlinkedAt: string | null; readonly unlinkedBy: StaffRef | null; readonly reason: string | null }
export type History = {
  readonly changeNumber: number
  readonly changes: readonly Change[]
  readonly confirmations: readonly { readonly confirmedThroughChangeNumber: number; readonly confirmedAt: string; readonly confirmedBy: StaffRef; readonly confirmedProfession: string | null }[]
  readonly links: readonly HistoryLink[]
  readonly entries: readonly HistoryEntry[]
  readonly images: readonly HistoryImage[]
}
export type Item = { readonly itemId: string; readonly kind: 'text' | 'presence'; readonly standardKind: StandardKind | null; readonly name: string; readonly displayOrder: number }
/** 項目の設定の行（7.1。使わない項目も。画面QS）。code は送り直しの照らしだけに使い、画面に出さない。 */
export type ItemSetting = Item & { readonly code: string; readonly active: boolean; readonly revision: number }
/** 結び付けを待つ問診（7.5）。前の患者は応答にない。 */
export type WaitingQuestionnaire = {
  readonly questionnaireId: string
  readonly changeNumber: number
  readonly unlinkedAt: string
  readonly unlinkedBy: StaffRef
  readonly reason: string
  readonly imageCount: number
  readonly hasEntry: boolean
}
export type WaitingDetail = { readonly questionnaireId: string; readonly changeNumber: number; readonly entry: Entry | null; readonly images: readonly QuestionnaireImage[]; readonly unansweredStandardKinds: readonly StandardKind[] }
/** 移す先を待つ画像（7.6）。元の患者は応答にない。 */
export type MisfiledImage = { readonly imageId: string; readonly kind: ImageKind; readonly width: number; readonly height: number; readonly removedAt: string; readonly removedBy: StaffRef; readonly reason: string | null }

/** 今の患者と受付（と、患者を開くときに選んだ理由）。 */
export type Target = { readonly patientId: string; readonly encounterId: string; readonly accessReason: string | null }

/** 要求の結果。例外にせず、種類で分ける。offline は応答がない・5xx・読めない応答（書き込みでは「できたかどうか分からない」）。 */
export type Outcome<T> =
  | { readonly kind: 'ok'; readonly status: number; readonly value: T }
  | { readonly kind: 'problem'; readonly status: number; readonly code: string }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'offline' }

type Json = Record<string, unknown>
const bad = (what: string) => new UnexpectedResponseError(`問診の応答の形が違います（${what}）`)
const rec = (v: unknown, what: string): Json => {
  if (typeof v !== 'object' || v === null || Array.isArray(v)) throw bad(what)
  return v as Json
}
const str = (v: unknown, what: string): string => {
  if (typeof v !== 'string' || v === '') throw bad(what)
  return v
}
const optStr = (v: unknown): string | null => (typeof v === 'string' ? v : null)
const int = (v: unknown, what: string): number => {
  if (typeof v !== 'number' || !Number.isInteger(v)) throw bad(what)
  return v
}
const list = (v: unknown, what: string): unknown[] => {
  if (!Array.isArray(v)) throw bad(what)
  return v
}
function oneOf<T extends string>(v: unknown, values: readonly T[], what: string): T {
  if (typeof v !== 'string' || !(values as readonly string[]).includes(v)) throw bad(what)
  return v as T
}
const presences: readonly Presence[] = ['yes', 'no', 'unknown']
const standardKind = (v: unknown) => oneOf(v, standardOrder, 'standardKind')
const imageKind = (v: unknown) => oneOf(v, ['questionnaire', 'brought_document'] as const, 'image.kind')
const changeKind = (v: unknown) => oneOf(v, ['linked', 'unlinked', 'entry_saved', 'image_attached', 'image_transferred', 'image_removed'] as const, 'change.kind')
const kindsOf = (v: unknown) => list(v, 'unansweredStandardKinds').map(standardKind)

function parseAnswer(value: unknown): Answer {
  const r = rec(value, 'answer')
  const itemKind = oneOf(r.itemKind, ['text', 'presence'] as const, 'answer.itemKind')
  return {
    itemId: str(r.itemId, 'answer.itemId'),
    itemName: str(r.itemName, 'answer.itemName'),
    itemKind,
    standardKind: r.standardKind === null || r.standardKind === undefined ? null : standardKind(r.standardKind),
    // あり・なし・分からないの項目で読めない値は、推測で補わず応答の誤りにする
    presence: itemKind === 'presence' ? oneOf(r.presence, presences, 'answer.presence') : null,
    text: optStr(r.text),
  }
}
function parseEntry(value: unknown): Entry {
  const r = rec(value, 'entry')
  return { versionNumber: int(r.versionNumber, 'versionNumber'), enteredAt: str(r.enteredAt, 'enteredAt'), enteredBy: parseStaff(r.enteredBy), freeText: optStr(r.freeText), answers: list(r.answers, 'answers').map(parseAnswer) }
}
const parseEntryOrNull = (v: unknown): Entry | null => (v === null ? null : parseEntry(v))
function parseImage(value: unknown): QuestionnaireImage {
  const r = rec(value, 'image')
  return { imageId: str(r.imageId, 'imageId'), kind: imageKind(r.kind), width: int(r.width, 'width'), height: int(r.height, 'height'), attachedAt: str(r.attachedAt, 'attachedAt'), attachedBy: parseStaff(r.attachedBy) }
}
function parseConfirmation(value: unknown): Confirmation {
  const r = rec(value, 'confirmation')
  const state = oneOf(r.state, ['unconfirmed', 'confirmed', 'changed-after-confirmation'] as const, 'confirmation.state')
  if (state === 'unconfirmed') return { state }
  return {
    state,
    confirmedAt: str(r.confirmedAt, 'confirmedAt'),
    confirmedBy: parseStaff(r.confirmedBy),
    confirmedProfession: optStr(r.confirmedProfession),
    confirmedThroughChangeNumber: int(r.confirmedThroughChangeNumber, 'confirmedThroughChangeNumber'),
    confirmedEntryVersionNumber: r.confirmedEntryVersionNumber === null ? null : int(r.confirmedEntryVersionNumber, 'confirmedEntryVersionNumber'),
    confirmedEntryEnteredBy: r.confirmedEntryEnteredBy === null ? null : parseStaff(r.confirmedEntryEnteredBy),
    confirmedByAlsoChanged: r.confirmedByAlsoChanged === true,
    confirmedStandardAnswers: list(r.confirmedStandardAnswers, 'confirmedStandardAnswers').map((v) => {
      const a = rec(v, 'confirmedStandardAnswer')
      const answered = a.answered === true
      return { standardKind: standardKind(a.standardKind), answered, presence: answered ? oneOf(a.presence, presences, 'confirmed.presence') : null, text: optStr(a.text) }
    }),
  }
}
function parseQuestionnaire(value: unknown): Questionnaire {
  const r = rec(value, 'questionnaire')
  return {
    questionnaireId: str(r.questionnaireId, 'questionnaireId'),
    changeNumber: int(r.changeNumber, 'changeNumber'),
    linkNumber: int(r.linkNumber, 'linkNumber'),
    entry: parseEntryOrNull(r.entry),
    images: list(r.images, 'images').map(parseImage),
    unansweredStandardKinds: kindsOf(r.unansweredStandardKinds),
    changeTiming: oneOf(r.changeTiming, ['none', 'after-examination-started', 'after-examination-finished'] as const, 'changeTiming'),
    lastChangedAt: str(r.lastChangedAt, 'lastChangedAt'),
    lastChangeKind: changeKind(r.lastChangeKind),
    confirmation: parseConfirmation(r.confirmation),
  }
}
function parseRead(value: unknown, target: Target): QuestionnaireRead {
  const r = rec(value, 'read')
  // 応答の患者・受付が頼んだものと違えば、中身を使わない（HZ-006）
  if (r.patientId !== target.patientId || r.encounterId !== target.encounterId) throw bad('患者か受付が違う')
  return {
    patientId: target.patientId,
    encounterId: target.encounterId,
    questionnaire: r.questionnaire === null ? null : parseQuestionnaire(r.questionnaire),
    unlinked: list(r.unlinkedFromThisEncounter, 'unlinkedFromThisEncounter').map((v) => {
      const u = rec(v, 'unlinked')
      return { questionnaireId: str(u.questionnaireId, 'questionnaireId'), unlinkedAt: str(u.unlinkedAt, 'unlinkedAt'), unlinkedBy: parseStaff(u.unlinkedBy), reason: str(u.reason, 'reason') }
    }),
    openToken: optStr(r.openToken),
  }
}
function parseHistory(value: unknown): History {
  const r = rec(value, 'history')
  return {
    changeNumber: int(r.changeNumber, 'changeNumber'),
    changes: list(r.changes, 'changes').map((v) => {
      const c = rec(v, 'change')
      return { changeNumber: int(c.changeNumber, 'changeNumber'), kind: changeKind(c.kind), at: str(c.at, 'at'), by: parseStaff(c.by) }
    }),
    confirmations: list(r.confirmations, 'confirmations').map((v) => {
      const c = rec(v, 'confirmation')
      return { confirmedThroughChangeNumber: int(c.confirmedThroughChangeNumber, 'through'), confirmedAt: str(c.confirmedAt, 'confirmedAt'), confirmedBy: parseStaff(c.confirmedBy), confirmedProfession: optStr(c.confirmedProfession) }
    }),
    links: list(r.links, 'links').map((v) => {
      const l = rec(v, 'link')
      return {
        linkNumber: int(l.linkNumber, 'linkNumber'), linkedAt: str(l.linkedAt, 'linkedAt'), linkedBy: parseStaff(l.linkedBy),
        unlinkedAt: optStr(l.unlinkedAt), unlinkedBy: l.unlinkedBy === null || l.unlinkedBy === undefined ? null : parseStaff(l.unlinkedBy), reason: optStr(l.reason),
      }
    }),
    entries: list(r.entries, 'entries').map((v) => {
      const e = rec(v, 'entry')
      return { ...parseEntry(e), changeNumber: int(e.changeNumber, 'changeNumber'), unansweredStandardKinds: kindsOf(e.unansweredStandardKinds), correctionReason: optStr(e.correctionReason) }
    }),
    images: list(r.images, 'images').map((v) => {
      const i = rec(v, 'image')
      const removal = i.removal === null || i.removal === undefined ? null : rec(i.removal, 'removal')
      return {
        ...parseImage(i),
        changeNumber: typeof i.changeNumber === 'number' ? i.changeNumber : null,
        removal: removal === null ? null : {
          reasonKind: oneOf(removal.reasonKind, ['wrong_patient', 'unreadable', 'duplicate', 'other'] as const, 'reasonKind'),
          reason: optStr(removal.reason), removedAt: str(removal.removedAt, 'removedAt'),
          removedBy: removal.removedBy === null || removal.removedBy === undefined ? null : parseStaff(removal.removedBy), changeNumber: int(removal.changeNumber, 'changeNumber'),
        },
      }
    }),
  }
}

/** 読みの要求の時間切れ（patients/background の読みと同じ値）。書き込みには置かない（画面が先に諦めると「できたか分からない」が増えるため）。 */
const readTimeoutMs = 20_000

type Request = { method?: 'GET' | 'POST' | 'PUT'; body?: BodyInit; contentType?: string; headers?: Record<string, string>; signal?: AbortSignal }

/** 要求を1つ送り、結果の種類に分ける。例外は投げない。 */
async function send<T>(url: string, request: Request, read: (response: Response) => Promise<T>): Promise<Outcome<T>> {
  const write = request.method !== undefined && request.method !== 'GET'
  const controller = new AbortController()
  const abort = () => controller.abort()
  request.signal?.addEventListener('abort', abort)
  if (request.signal?.aborted === true) abort()
  const timer = write ? undefined : window.setTimeout(abort, readTimeoutMs)
  try {
    const response = await fetch(url, {
      method: request.method ?? 'GET',
      credentials: 'same-origin',
      headers: { ...(write ? { 'Content-Type': request.contentType ?? 'application/json', 'X-XSRF-TOKEN': requestToken() } : {}), ...request.headers },
      ...(request.body === undefined ? {} : { body: request.body }),
      signal: controller.signal,
    })
    if (response.status === 401) return { kind: 'unauthorized' }
    if (response.status >= 500) return { kind: 'offline' }
    if (!response.ok) {
      const json: unknown = await response.json().catch(() => null)
      const type = typeof json === 'object' && json !== null ? (json as Json).type : undefined
      return { kind: 'problem', status: response.status, code: typeof type === 'string' && type.startsWith(problemPrefix) ? type.slice(problemPrefix.length) : '' }
    }
    return { kind: 'ok', status: response.status, value: await read(response) }
  } catch {
    // 応答が届かない、形が読めない。中身は画面に出さない
    return { kind: 'offline' }
  } finally {
    window.clearTimeout(timer)
    request.signal?.removeEventListener('abort', abort)
  }
}
const json = <T>(parse: (value: unknown) => T) => async (response: Response): Promise<T> => parse(await response.json())
const id = encodeURIComponent
const query = (values: Record<string, string | null>): string => {
  const q = new URLSearchParams()
  for (const [key, value] of Object.entries(values)) if (value !== null) q.set(key, value)
  return q.toString()
}
const targetQuery = (t: Target) => query({ patientId: t.patientId, encounterId: t.encounterId, accessReason: t.accessReason })

// ---- 読み（7節） ----

/** 受付ごとの読み。refreshToken があれば60秒ごとの読み直しの口（閲覧の記録を残さず、無操作の時刻を進めない）。 */
export function readQuestionnaire(target: Target, refreshToken: string | null, signal: AbortSignal): Promise<Outcome<QuestionnaireRead>> {
  const path = `/api/encounters/${id(target.encounterId)}/questionnaire${refreshToken === null ? '' : '/refresh'}`
  return send(`${path}?${query({ patientId: target.patientId, accessReason: target.accessReason })}`, { signal, headers: refreshToken === null ? {} : { 'X-Zero-Open-Token': refreshToken } }, json((v) => parseRead(v, target)))
}
/** 履歴。人の操作のときだけ呼ぶ（6.9。自動の読み直しでは呼ばない）。 */
export const readHistory = (questionnaireId: string, target: Target) => send(`/api/questionnaires/${id(questionnaireId)}/history?${targetQuery(target)}`, {}, json(parseHistory))
export const imageUrl = (questionnaireId: string, imageId: string, target: Target) => `/api/questionnaires/${id(questionnaireId)}/images/${id(imageId)}/content?${targetQuery(target)}`
export const waitingImageUrl = (questionnaireId: string, imageId: string) => `/api/unlinked-questionnaires/${id(questionnaireId)}/images/${id(imageId)}/content`
export const misfiledImageUrl = (imageId: string) => `/api/misfiled-questionnaire-images/${id(imageId)}/content`
export const fetchImage = (url: string, signal: AbortSignal) => send(url, { signal }, (r) => r.blob())

const parseItem = (value: unknown): ItemSetting => {
  const r = rec(value, 'item')
  return {
    itemId: str(r.itemId, 'itemId'), code: str(r.code, 'item.code'), kind: oneOf(r.kind, ['text', 'presence'] as const, 'item.kind'),
    standardKind: r.standardKind === null || r.standardKind === undefined ? null : standardKind(r.standardKind),
    name: str(r.name, 'name'), displayOrder: int(r.displayOrder, 'displayOrder'), active: r.active === true, revision: int(r.revision, 'item.revision'),
  }
}
const parseItems = json((v) => list(rec(v, 'items').items, 'items').map(parseItem))
/** 書き写しの欄に使う項目（使うものだけ）。 */
export const readItems = (): Promise<Outcome<readonly Item[]>> => send('/api/questionnaire-items', {}, async (response) => (await parseItems(response)).filter((i) => i.active))
/** 項目の設定（使わない項目も。画面QS）。 */
export const readItemSettings = (): Promise<Outcome<readonly ItemSetting[]>> => send('/api/questionnaire-items?includeInactive=true', {}, parseItems)
export const readWaiting = () =>
  send('/api/unlinked-questionnaires', {}, json((v) =>
    list(rec(v, 'waiting').items, 'items').map((x): WaitingQuestionnaire => {
      const r = rec(x, 'waiting')
      return {
        questionnaireId: str(r.questionnaireId, 'questionnaireId'), changeNumber: int(r.changeNumber, 'changeNumber'), unlinkedAt: str(r.unlinkedAt, 'unlinkedAt'), unlinkedBy: parseStaff(r.unlinkedBy),
        reason: str(r.reason, 'reason'), imageCount: int(r.imageCount, 'imageCount'), hasEntry: r.hasEntry === true,
      }
    })))
export const readWaitingDetail = (questionnaireId: string) =>
  send(`/api/unlinked-questionnaires/${id(questionnaireId)}`, {}, json((v): WaitingDetail => {
    const r = rec(v, 'waitingDetail')
    if (r.questionnaireId !== questionnaireId) throw bad('問診が違う')
    return { questionnaireId, changeNumber: int(r.changeNumber, 'changeNumber'), entry: parseEntryOrNull(r.entry), images: list(r.images, 'images').map(parseImage), unansweredStandardKinds: kindsOf(r.unansweredStandardKinds) }
  }))
export const readMisfiled = () =>
  send('/api/misfiled-questionnaire-images', {}, json((v) =>
    list(rec(v, 'misfiled').items, 'items').map((x): MisfiledImage => {
      const r = rec(x, 'misfiled')
      return { imageId: str(r.imageId, 'imageId'), kind: imageKind(r.kind), width: int(r.width, 'width'), height: int(r.height, 'height'), removedAt: str(r.removedAt, 'removedAt'), removedBy: parseStaff(r.removedBy), reason: optStr(r.reason) }
    })))

// ---- 書き込み（6節）。requestId は呼ぶ側が持ち、同じ中身の送り直しは同じものを使う ----

export type AnswerInput = { readonly itemId: string; readonly presence?: Presence; readonly text?: string }
/** 書き込みの共通の本文（6.0）：対象の患者・受付と、画面に出している変更の番号。 */
export type WriteBase = { readonly requestId: string; readonly patientId: string; readonly encounterId: string; readonly expectedChangeNumber: number }

const post = <T>(url: string, body: object, parse: (value: Json) => T) => send(url, { method: 'POST', body: JSON.stringify(body) }, json((v) => parse(rec(v, 'write'))))
const changeNumberOf = (r: Json) => ({ changeNumber: int(r.changeNumber, 'changeNumber') })
/** 作られた画像。画像の移しは問診を作ってから続けることがあるので、書き込んだ問診（要求のパスのもの）を添える。 */
const imageCreated = (questionnaireId: string) => (r: Json) => ({ questionnaireId, imageId: str(r.imageId, 'imageId'), changeNumber: int(r.changeNumber, 'changeNumber') })

export const createQuestionnaire = (encounterId: string, body: { requestId: string; patientId: string }) =>
  post(`/api/encounters/${id(encounterId)}/questionnaires`, body, (r) => ({ questionnaireId: str(r.questionnaireId, 'questionnaireId'), changeNumber: int(r.changeNumber, 'changeNumber') }))
export const saveEntry = (questionnaireId: string, body: WriteBase & { freeText: string | null; answers: readonly AnswerInput[]; correctionReason?: string }) =>
  post(`/api/questionnaires/${id(questionnaireId)}/entries`, body, (r) => ({ ...changeNumberOf(r), versionNumber: int(r.versionNumber, 'versionNumber') }))
export const confirmQuestionnaire = (questionnaireId: string, body: WriteBase) => post(`/api/questionnaires/${id(questionnaireId)}/confirmations`, body, changeNumberOf)
export const removeImage = (questionnaireId: string, imageId: string, body: WriteBase & { reasonKind: RemovalReason; reason?: string; disposition?: 'awaiting_transfer' | 'set_aside' }) =>
  post(`/api/questionnaires/${id(questionnaireId)}/images/${id(imageId)}/removal`, body, changeNumberOf)
export const unlinkQuestionnaire = (questionnaireId: string, body: WriteBase & { reason: string; disposition: 'awaiting_relink' | 'set_aside' }) =>
  post(`/api/questionnaires/${id(questionnaireId)}/unlink`, body, changeNumberOf)
export const linkQuestionnaire = (encounterId: string, body: { requestId: string; patientId: string; questionnaireId: string; expectedChangeNumber: number }) =>
  post(`/api/encounters/${id(encounterId)}/questionnaire-links`, body, changeNumberOf)
export const transferImage = (questionnaireId: string, body: WriteBase & { sourceImageId: string }) => post(`/api/questionnaires/${id(questionnaireId)}/image-transfers`, body, imageCreated(questionnaireId))
/** 画像の添付：ファイルのバイト列をそのまま本文にする（6.3）。ファイルの名前は送らない。 */
const postImage = <T>(url: string, file: File, parse: (value: Json) => T) =>
  send(url, { method: 'POST', body: file, contentType: file.type === '' ? 'application/octet-stream' : file.type }, json((v) => parse(rec(v, 'image'))))
export const attachImage = (questionnaireId: string, body: WriteBase & { kind: ImageKind }, file: File) =>
  postImage(
    `/api/questionnaires/${id(questionnaireId)}/images?${query({ patientId: body.patientId, encounterId: body.encounterId, expectedChangeNumber: String(body.expectedChangeNumber), kind: body.kind, requestId: body.requestId })}`,
    file, imageCreated(questionnaireId),
  )
/** 問診のない受付への最初の添付（6.2a）。作成と添付が1つの要求なので、画像が断られても中身のない問診が残らない。 */
export const createWithImage = (encounterId: string, body: { requestId: string; patientId: string; kind: ImageKind }, file: File) =>
  postImage(
    `/api/encounters/${id(encounterId)}/questionnaires/images?${query({ patientId: body.patientId, kind: body.kind, requestId: body.requestId })}`,
    file, (r) => imageCreated(str(r.questionnaireId, 'questionnaireId'))(r),
  )

// ---- 項目の設定の書き込み（7.1。画面QS。settings.update）。作成の二重は、画面が作って送り直しでも使い回す code の一意で止まる（17.19 の3） ----

export type ItemContent = { readonly name: string; readonly displayOrder: number; readonly active: boolean }
export type NewItem = { readonly code: string; readonly name: string; readonly kind: 'text' | 'presence'; readonly standardKind: StandardKind | null; readonly displayOrder: number }
const itemsAdmin = '/api/admin/questionnaire-items'
export const createItem = (body: NewItem) => post(itemsAdmin, body, (r) => ({ itemId: str(r.itemId, 'itemId') }))
export const addStandardItems = () => post(`${itemsAdmin}/standard`, {}, (r) => ({ added: int(r.added, 'added') }))
export const updateItem = (itemId: string, body: ItemContent & { readonly expectedRevision: number }) =>
  send(`${itemsAdmin}/${id(itemId)}`, { method: 'PUT', body: JSON.stringify(body) }, json((v) => ({ revision: int(rec(v, 'item').revision, 'item.revision') })))
