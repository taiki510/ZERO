// 文書を書く画面（DW）の、下書きの保管役（docs/specs/documents.md 20.5「保存の順」・20.7・20.13・26.4・26.7）。
// 書き込みは1つの列に並べて順に送り、開いたときの患者・受付・下書きの番号を持ち続ける。画面（React）は、ここの状態を描くだけにする。
// 応答を待つたびに「この画面がまだ残っているか（alive）」を確かめ、消えた後は続きの要求を1つも送らない（HZ-006・HZ-007）。
import { flushSync } from 'react-dom'
import type { Problem } from '../patients/api'
import { formatTime } from '../ui'
import {
  copyToDraft, discardDocumentDraft, fetchCandidates, fetchCopySources, fetchDocument, fetchVersionNumbered, finalizeDocument, saveDocumentDraft,
  type Candidate, type CopySource, type DocumentField, type DocumentRead, type DraftNumbers, type FinalizeBody, type FinalizedVersion, type MyDraft, type SaveBody, type SentField, type Target,
} from './api'
import {
  draftInputOf, editableFields, emptyRequired, fieldInvalid, hasContent, headInvalid, reasonError, roundBlank, sameField, sameHead, sendableHead, sentEntryDate, sentField, sentReason, sentRound,
  type DraftInput, type FieldInput, type HeadInput, type SourceChange,
} from './draftInput'
import { because, SessionBase, titleOf, type BaseEnv, type Outcome } from './sessionBase'
import * as T from './text'
import { notProceeded } from '../shell/leaving'

/** 送った書き込みの種類（捨てた結果の知らせの名前）。 */
export type WriteName = '保存' | '差し込み' | '写し' | '確定' | '破棄' | '印刷' | '交付の記録' | '訂正の開始' | '取消' | '知らせの確かめ' | '写しの印刷'
/** 画面が消えた後に届いた書き込みの結果。 */
/** versionNumber は、どの版への操作かで紙が変わるもの（写しの印刷）だけに付ける。 */
export type LateWrite = { readonly documentName: string; readonly write: WriteName; readonly saveFailed: boolean; readonly versionNumber?: number }

export type SessionEnv = BaseEnv & {
  readonly onLate: (late: LateWrite) => void
  /** 確定・破棄を終えた。文書の一覧（DO）へ移って知らせる。 */
  readonly onDone: (notice: string, title: string) => void
}

export type Loadable<V> = { readonly kind: 'idle' } | { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'ready'; readonly value: V }
export type SaveState = { readonly kind: 'clean' | 'saving' } | { readonly kind: 'saved'; readonly at: Date } | { readonly kind: 'failed'; readonly text: string }
/** 応答を待っている・結果が分からない欄。blank の間は、前の値を見せない（前の値が別の患者のものだったことがある。20.5）。 */
export type FieldWait = { readonly state: 'waiting' | 'unknown'; readonly blank: boolean }
/** もう書けない下書き（26.7・20.13）。 */
export type Blocked =
  | { readonly kind: 'mismatch' | 'discarded'; readonly text: string }
  /** この画面の確定・破棄が済んだが、ほかの窓が開いていて診察画面へ戻っていない。 */
  | { readonly kind: 'done'; readonly text: string; readonly ended: 'finalized' | 'discarded' }
  | { readonly kind: 'finalized'; readonly text: string; readonly version: FinalizedVersion | null }
  | { readonly kind: 'unread'; readonly text: string; readonly during: 'save' | 'finalize' }

/** 止めた値（確定の 409）。 */
export type StoppedSource = { readonly fieldKey: string; readonly sourceId: string }
export type FinalizeWindow = {
  /** 窓の中身は、この1つの応答だけから作る。 */
  readonly doc: DocumentRead
  readonly draft: MyDraft
  readonly body: Omit<FinalizeBody, 'acknowledged'>
  readonly checks: ReadonlySet<string>
  /** stuck：この窓では通せない（閉じて直す）。 */
  readonly phase: 'confirm' | 'sending' | 'unknown' | 'stuck'
  readonly alert: string | null
  readonly unreviewed: readonly StoppedSource[]
  /** 前に送ったものの結果が分からないまま、確かめ直している。 */
  readonly rechecking: boolean
  readonly open: boolean
}
export type DiscardWindow = { readonly requestId: string; readonly phase: 'confirm' | 'sending' | 'unknown'; readonly alert: string | null; readonly open: boolean }

export type FieldCandidateList = { readonly items: readonly Candidate[]; readonly nextBefore: string | null; readonly more: 'idle' | 'loading' | 'failed' }

export type SessionState = {
  readonly load: { readonly kind: 'loading' | 'failed' | 'ready' } | { readonly kind: 'stopped'; readonly text: string }
  readonly doc: DocumentRead | null
  readonly draft: MyDraft | null
  readonly input: DraftInput
  readonly saved: DraftInput
  readonly save: SaveState
  readonly waits: Readonly<Record<string, FieldWait>>
  /** 差し込み・写しが断られた理由（欄ごと）。 */
  readonly fieldNotes: Readonly<Record<string, string>>
  readonly copyNote: string | null
  readonly copying: boolean
  readonly conflict: { readonly theirs: Loadable<DocumentRead> } | null
  readonly blocked: Blocked | null
  /** ［内容を確かめて確定する］を押してから窓が開くまで。 */
  readonly preparing: boolean
  readonly finalizeNote: string | null
  readonly window: FinalizeWindow | null
  readonly discard: DiscardWindow | null
  readonly candidates: Loadable<Readonly<Record<string, FieldCandidateList>>>
  readonly candidatesAt: Date | null
  readonly copySources: Loadable<readonly CopySource[]>
  /** フォーカスの行き先（番号が変わったら1回だけ当てる）。ask が true なら職員が別の欄へ移っていれば奪わず、'lost' ならフォーカスがどこにもないときだけ当てる。 */
  readonly focus: { readonly n: number; readonly at: string; readonly ask: FocusAsk } | null
}

export type FocusAsk = boolean | 'lost'
type Step = 'ok' | 'refused' | 'dropped'
/** 届いたか分からない書き込み。sent が null なら、届いたことは分かっていて、読み直しだけが済んでいない。 */
type Uncertain = { readonly base: number; readonly sent: string | null; readonly force: readonly string[]; readonly what: 'save' | 'insert' | 'copy' }

const emptyInput: DraftInput = { head: { entryDate: '', roundKind: '', roundNumber: '', correctionReason: '' }, fields: {} }
const mismatchCodes = ['document-context-mismatch', 'document-source-not-of-patient', 'copy-source-not-of-patient']
const AUTO_SAVE_MS = 3000
const PREPARE_UNREAD = '確定の前に、下書きを読み直せませんでした。確定していません。入力は残っています。'
const GONE_UNREAD = 'この下書きは、別の画面で確定されたか破棄されています。入力は残っていますが、保存できません。今の内容を読み込めませんでした。'

const without = <V>(all: Readonly<Record<string, V>>, keys: readonly string[]): Record<string, V> => Object.fromEntries(Object.entries(all).filter(([k]) => !keys.includes(k)))

const initial: SessionState = {
  load: { kind: 'loading' }, doc: null, draft: null, input: emptyInput, saved: emptyInput, save: { kind: 'clean' }, waits: {}, fieldNotes: {}, copyNote: null, copying: false, conflict: null, blocked: null,
  preparing: false, finalizeNote: null, window: null, discard: null, candidates: { kind: 'idle' }, candidatesAt: null, copySources: { kind: 'idle' }, focus: null,
}

/** 知らせの1件の印。 */
export const noticeKey = (n: { readonly fieldKey: string; readonly kind: string; readonly observedId: string }): string => `${n.fieldKey}\n${n.kind}\n${n.observedId}`

/** 読むだけにする間か（20.7「待つ間と窓の後」・26.4・26.7）。 */
export const isLocked = (s: SessionState): boolean => s.blocked !== null || s.preparing || s.window !== null || (s.discard !== null && s.discard.phase !== 'confirm')

/** 保存していない入力のある欄（様式の順）。 */
export function dirtyFields(s: SessionState): DocumentField[] {
  if (s.draft === null) return []
  return editableFields(s.draft.fields).filter((f) => {
    const [a, b] = [s.input.fields[f.fieldKey], s.saved.fields[f.fieldKey]]
    return a !== undefined && b !== undefined && !sameField(a, b)
  })
}
export const isDirty = (s: SessionState): boolean => s.draft !== null && (!sameHead(s.input.head, s.saved.head) || dirtyFields(s).length > 0)
/** 確定か破棄を送った後か。結果を待たずに離れられる（後から届いた結果は、枠で知らせる）。 */
const endingSent = (s: SessionState): boolean => (s.window !== null && s.window.phase !== 'confirm' && s.window.phase !== 'stuck') || (s.discard !== null && s.discard.phase !== 'confirm')
/** 今離れると失われる入力があるか（保存の途中・失敗・もう保存できない入力を含む）。flush が偽を返しうる条件と同じ。 */
export const losesOnLeave = (s: SessionState): boolean => isDirty(s) && !endingSent(s)
/** 直すまで送れない入力の欄。 */
export const invalidFields = (s: SessionState): DocumentField[] => (s.draft === null ? [] : editableFields(s.draft.fields).filter((f) => fieldInvalid(f, s.input.fields[f.fieldKey]!)))

const REASON = '訂正の理由'
/** 訂正の理由の欄を名指しする名前（様式の欄ではない。サーバーの document-incomplete も、この名前で返す）。 */
export const REASON_KEY = 'correctionReason'
const NOT_PROCEEDED = notProceeded('内容を確かめて確定する')

/** 確定できない理由（なければ null）。元の値のこと、入力の途中、空の欄の順に出す。 */
export function finalizeBlock(s: SessionState): string | null {
  const { draft, input } = s
  if (draft === null) return '下書きを読み込んでいません'
  for (const f of draft.fields) {
    for (const src of f.source === null ? f.sources : [f.source]) {
      if (src.state === 'unknown') return `${f.label} の元の値を読めませんでした`
      if (src.state !== 'current') return `${f.label} の元の値が変わりました`
      if (src.linkReviewMissing) return `${f.label} の検査結果が未確認です`
    }
  }
  if (Object.values(s.waits).some((w) => w.state === 'unknown')) return '差し込みか写しの結果が分かりません'
  if (Object.keys(s.waits).length > 0) return '差し込みか写しの途中です'
  const wrong = invalidFields(s)[0]
  if (wrong !== undefined) return `${wrong.label} の入力を直してください`
  if (roundBlank(input.head)) return `${draft.fields.find((f) => f.kind === 'plan_round')?.label ?? '継続'} の「何回目」が空です`
  if (reasonError(input.head) !== null) return `${REASON} の入力を直してください`
  if (headInvalid(input.head)) return '記入日か回の入力を直してください'
  const empty = emptyRequired(draft.fields, input)
  const names = [...(draft.kind === 'correction' && sentReason(input.head) === null ? [REASON] : []), ...empty.map((f) => f.label)]
  return names.length === 0 ? null : `${names.join('、')} が空です`
}

export class DraftSession extends SessionBase<SessionState, SessionEnv> {
  /** 開いたときの下書き。読み直した別の下書きの番号に替えない（26.7）。 */
  private numbers: DraftNumbers | null = null
  private revision = 0
  private tail: Promise<Step> = Promise.resolve('ok')
  private pending = 0
  /** 前の操作が断られるたびに進む。前の番号で並んだ操作は送らない（20.5 の5）。 */
  private generation = 0
  private uncertain: Uncertain | null = null
  /** 画面が消えた後に保存できた中身。 */
  private arrivedLate: DraftInput | null = null
  private timer: ReturnType<typeof setTimeout> | null = null
  private prepareToken = 0
  private focusCount = 0
  readonly documentId: string
  readonly target: Target

  constructor(documentId: string, target: Target, accessReason: string | null) {
    super(initial, accessReason)
    this.documentId = documentId
    this.target = target
  }

  private focusOn(at: string, ask: FocusAsk): void {
    this.set({ focus: { n: ++this.focusCount, at, ask } })
  }
  /** 押すと消えるボタンが、次の行き先を先に求める（UI-7-6）。 */
  readonly focusTo = (at: 'heading' | 'tab'): void => this.focusOn(at, false)

  // ---- 開く・閉じる ----

  readonly open = (): void => {
    this.alive = true
    if (this.s.load.kind !== 'ready') void this.reload()
  }
  readonly close = (): void => {
    this.alive = false
    this.prepareToken++
    this.stopTimer()
  }

  readonly reload = async (): Promise<void> => {
    this.set({ load: { kind: 'loading' } })
    const read = await this.read()
    if (!this.alive || this.s.load.kind === 'ready' || this.s.load.kind === 'stopped') return
    if (read === null) return this.set({ load: { kind: 'failed' } })
    if (read.mine === null) {
      const text =
        read.draft !== null
          ? `この下書きは${read.draft.authorName === null ? '別の医師' : ` ${read.draft.authorName} `}が書いています。ほかの医師は書けません。`
          : 'この文書に、書いている途中の下書きはありません。別の画面で確定されたか、破棄されています。'
      return this.set({ load: { kind: 'stopped', text } })
    }
    this.numbers = { versionNumber: read.mine.versionNumber, attemptNumber: read.mine.attemptNumber }
    this.revision = read.mine.revision
    const input = draftInputOf(read.mine)
    this.set({ load: { kind: 'ready' }, doc: read, draft: read.mine, input, saved: input })
    this.focusOn('first', true)
  }

  /** この文書を読む。患者・受付・文書のどれかが違う応答は当てず、取り違えとして止める（20.13 の4）。読めなければ null。 */
  private async read(): Promise<DocumentRead | null> {
    const out = await this.attempt(() => this.withReason((reason) => fetchDocument(this.documentId, this.target, reason)))
    if (!this.alive || out.kind !== 'ok') {
      if (this.alive && out.kind === 'problem' && out.problem.type === 'document-context-mismatch') this.stopMismatch(out.problem.type, false)
      return null
    }
    const doc = out.value
    if (doc.documentId === this.documentId && doc.patientId === this.target.patientId && doc.encounter.encounterId === this.target.encounterId) return doc
    this.stopMismatch('document-context-mismatch', false)
    return null
  }

  private stopMismatch(code: string, finalizing: boolean): void {
    this.stopTimer()
    const text = T.mismatchText(code, finalizing)
    if (this.s.load.kind !== 'ready') return this.set({ load: { kind: 'stopped', text } })
    this.set({ blocked: { kind: 'mismatch', text }, window: null, discard: null, preparing: false, waits: {} })
    this.focusOn('notice', false)
  }

  private isSameDraft = (doc: DocumentRead): boolean => doc.mine !== null && doc.mine.versionNumber === this.numbers?.versionNumber && doc.mine.attemptNumber === this.numbers.attemptNumber

  // ---- 入力と自動の保存 ----

  readonly type = (fieldKey: string, patch: Partial<FieldInput>): void => {
    const before = this.s.input.fields[fieldKey]
    if (before === undefined || isLocked(this.s) || this.s.waits[fieldKey] !== undefined) return
    this.set({ input: { ...this.s.input, fields: { ...this.s.input.fields, [fieldKey]: { ...before, ...patch } } }, fieldNotes: without(this.s.fieldNotes, [fieldKey]) })
    this.schedule()
  }
  readonly typeHead = (patch: Partial<HeadInput>): void => {
    if (isLocked(this.s)) return
    this.set({ input: { ...this.s.input, head: { ...this.s.input.head, ...patch } } })
    this.schedule()
  }
  private stopTimer(): void {
    if (this.timer !== null) clearTimeout(this.timer)
    this.timer = null
  }
  private schedule(): void {
    this.stopTimer()
    if (this.alive) this.timer = setTimeout(this.auto, AUTO_SAVE_MS)
  }
  private readonly auto = (): void => {
    this.timer = null
    if (this.alive && !isLocked(this.s) && this.s.conflict === null && this.canSend()) void this.enqueue(() => this.writeSave(null, '保存', true))
  }
  /**
   * 列に並べたときに止めた時計を、列が空いたら入れ直す。送れる入力が残っているのに、保存も始まらず失敗の知らせもない、という間を作らない
   * （［読み直す］で知らせが消えた後・送らなかった操作の後。HZ-110）。保存に失敗した後は、知らせが出ているので繰り返さない。
   */
  private resume(): void {
    if (this.pending === 0 && this.timer === null && this.s.save.kind !== 'failed' && this.canSend()) this.schedule()
  }
  /** 送れる入力の変わりがあるか（直すまで送れない欄しか変わっていなければ、送らない）。 */
  private canSend(): boolean {
    const { s } = this
    return !sameHead(sendableHead(s.input.head, s.saved.head), s.saved.head) || dirtyFields(s).some((f) => !fieldInvalid(f, s.input.fields[f.fieldKey]!))
  }

  // ---- 書き込みの列 ----

  private enqueue(run: () => Promise<boolean>): Promise<Step> {
    const { generation } = this
    this.stopTimer()
    this.pending++
    const step = this.tail.then(async (): Promise<Step> => {
      try {
        if (!this.alive || generation !== this.generation || this.s.blocked !== null) return 'dropped'
        if (await run()) return 'ok'
        this.generation++
        return 'refused'
      } finally {
        this.pending--
        this.resume()
      }
    })
    this.tail = step
    return step
  }

  private late(write: WriteName, out: Outcome<unknown>, auto: boolean): void {
    if (this.s.doc === null || (auto && out.kind === 'ok')) return
    this.env?.onLate({ documentName: T.documentName(this.s.doc), write, saveFailed: write === '保存' && out.kind !== 'ok' })
  }

  /** 入力の全部を送る。change は、差し込む・外す欄（値を付けずに出所だけを送る）。 */
  private async writeSave(change: SourceChange | null, write: WriteName, auto: boolean): Promise<boolean> {
    this.set({ save: { kind: 'saving' } })
    if (!(await this.settle())) {
      if (this.alive && this.s.save.kind === 'saving') this.set({ save: { kind: 'failed', text: T.SAVE_UNKNOWN } })
      return false
    }
    if (this.s.draft === null || this.numbers === null) return false
    const { sent, body } = this.saveBody(change)
    const { head } = sent
    const sentFields = body.fields
    const out = await this.attempt(() => saveDocumentDraft(this.documentId, body))
    if (!this.alive) {
      this.arrivedLate = out.kind === 'ok' ? sent : null
      this.late(write, out, auto)
      return false
    }
    const force = change === null ? [] : [change.fieldKey]
    if (out.kind === 'unknown') {
      this.uncertain = { base: this.revision, sent: fingerprint(sentFields, head, force), force, what: change === null ? 'save' : 'insert' }
      this.set({ save: { kind: 'failed', text: T.SAVE_UNKNOWN }, waits: change === null ? this.s.waits : { ...this.s.waits, [change.fieldKey]: { state: 'unknown', blank: true } } })
      return false
    }
    if (out.kind !== 'ok') {
      const why = out.kind === 'forbidden' ? 'この操作をする権限がありません。' : (this.invalidText(out.problem) ?? because(titleOf(out.problem)))
      if (change !== null) this.set({ waits: without(this.s.waits, force), fieldNotes: { ...this.s.fieldNotes, [change.fieldKey]: `${change.add === null ? '差し込みを外せませんでした。' : '差し込めませんでした。'}${why}` } })
      this.set({ save: { kind: 'failed', text: `${T.SAVE_FAILED}${why}` } })
      if (out.kind === 'problem') await this.stopFor(out.problem, 'save')
      // 差し込もうとした元が、読んだ後に変わっていた：古い候補を選ばせ続けない（HZ-588）
      if (change !== null && this.alive && this.s.blocked === null && this.s.conflict === null) void this.loadCandidates()
      return false
    }
    this.revision = out.value
    this.set({ saved: sent, save: { kind: 'saved', at: new Date() } })
    if (change === null) return true
    this.uncertain = { base: out.value, sent: null, force, what: 'insert' }
    if (await this.settle()) return true
    this.markUnknown(force, true)
    return false
  }

  /** 送る中身。直すまで送れない欄は、保存してある値のまま送る。 */
  private saveBody(change: SourceChange | null): { readonly sent: DraftInput; readonly body: SaveBody } {
    const { draft, input, saved } = this.s
    const fields = editableFields(draft!.fields)
    const head = sendableHead(input.head, saved.head)
    const sent: DraftInput = { head, fields: Object.fromEntries(fields.map((f) => [f.fieldKey, fieldInvalid(f, input.fields[f.fieldKey]!) ? saved.fields[f.fieldKey]! : input.fields[f.fieldKey]!])) }
    const sentFields = fields.map((f) => sentField(f, sent.fields[f.fieldKey]!, change?.fieldKey === f.fieldKey ? change : null))
    return { sent, body: { ...this.target, ...this.numbers!, expectedRevision: this.revision, entryDate: sentEntryDate(head), planRound: sentRound(head), correctionReason: sentReason(head), fields: sentFields } }
  }

  /**
   * 画面をロックする直前の保存（28節）。画面はこの後すぐ消えるので、待たずに今すぐ1回だけ送る（ロックの知らせより先に出す）。
   * 答えは「失われた入力があるか」：送れない入力が残った・届かなかったときに true。
   */
  readonly saveBeforeLock = (): Promise<boolean> => {
    this.stopTimer()
    const { s } = this
    if (s.draft === null || !isDirty(s)) return Promise.resolve(false)
    const same = (a: DraftInput) => sameHead(a.head, s.input.head) && editableFields(s.draft!.fields).every((f) => sameField(a.fields[f.fieldKey]!, s.input.fields[f.fieldKey]!))
    if (this.pending > 0) return this.tail.then(() => this.arrivedLate === null || !same(this.arrivedLate)) // 送っている途中：その中身と今の入力が同じなら、届けば失われない
    if (s.blocked !== null || s.conflict !== null || this.uncertain !== null || !this.canSend()) return Promise.resolve(true)
    const { sent, body } = this.saveBody(null)
    return saveDocumentDraft(this.documentId, body).then((r) => !r.ok || !same(sent), () => true)
  }

  private markUnknown(keys: readonly string[], blank: boolean): void {
    if (this.alive && this.s.blocked === null && this.s.conflict === null) this.set({ waits: { ...this.s.waits, ...Object.fromEntries(keys.map((k) => [k, { state: 'unknown' as const, blank }])) } })
  }

  /**
   * 届いたか分からない書き込みがあれば、次を送る前に読み直して決める。同じ番号なら届いていない。1つ進んで中身が送ったものと同じなら届いていた。
   * ほかは、別の画面が保存した（重なり）。決められたら true。
   */
  private async settle(): Promise<boolean> {
    const u = this.uncertain
    if (u === null) return true
    const doc = await this.read()
    if (!this.alive || doc === null) return false
    if (!this.isSameDraft(doc)) {
      await this.stopGone('save', doc)
      return false
    }
    const mine = doc.mine!
    const arrived = u.sent === null ? mine.revision === u.base : mine.revision === u.base + 1 && contentPrint(mine, u.force) === u.sent
    if (!arrived && (u.sent === null || mine.revision !== u.base)) {
      this.uncertain = null
      this.enterConflict(doc)
      return false
    }
    this.uncertain = null
    this.revision = mine.revision
    this.apply(doc, u.force)
    // 届いたかが分かったので、「保存されたか分かりません」を残さない（残っている入力は、保存の状態が別に言う）
    if (this.s.save.kind === 'failed') this.set({ save: { kind: 'clean' } })
    if (!arrived && u.what !== 'save')
      this.set(u.what === 'copy' ? { copyNote: '写せませんでした。もう一度押してください。' } : { fieldNotes: { ...this.s.fieldNotes, ...Object.fromEntries(u.force.map((k) => [k, '差し込みは保存されていませんでした。もう一度押してください。'])) } })
    return true
  }

  /** 読み直した下書きを当てる。force の欄と、送った後に触っていない欄だけ（待つ間に打った文を消さない。20.5 の4）。 */
  private apply(doc: DocumentRead, force: readonly string[]): void {
    const mine = doc.mine!
    const read = draftInputOf(mine)
    const { input, saved } = this.s
    const next: Record<string, FieldInput> = {}
    const base: Record<string, FieldInput> = {}
    for (const f of editableFields(mine.fields)) {
      const [now, before, stored] = [input.fields[f.fieldKey], saved.fields[f.fieldKey], read.fields[f.fieldKey]!]
      const typed = !force.includes(f.fieldKey) && now !== undefined && before !== undefined && !sameField(now, before)
      const same = typed && !fieldInvalid(f, now) && JSON.stringify(sentField(f, now, null)) === JSON.stringify(sentField(f, stored, null))
      next[f.fieldKey] = typed ? now : stored
      base[f.fieldKey] = same ? now : stored
    }
    const head = sameHead(input.head, saved.head) ? read.head : input.head
    this.set({ doc, draft: mine, input: { head, fields: next }, saved: { head: read.head, fields: base }, waits: without(this.s.waits, force), fieldNotes: without(this.s.fieldNotes, force) })
  }

  /** 400 field-invalid：どの欄を直すか（28節）。 */
  private invalidText(problem: Problem): string | null {
    if (problem.type !== 'field-invalid') return null
    const f = this.s.draft?.fields.find((x) => x.fieldKey === problem.body.fieldKey)
    const label = f?.label ?? (problem.body.fieldKey === REASON_KEY ? REASON : null)
    return label === null ? null : f?.kind === 'text' || f === undefined ? `「${label}」に、使えない文字があります。貼り付けた文なら、その所を消して打ち直してください。` : `「${label}」の入力を直してください。`
  }

  /** 書き込みの 409 のうち、下書きそのものが止まるもの。 */
  private async stopFor(problem: Problem, during: 'save' | 'finalize'): Promise<boolean> {
    if (mismatchCodes.includes(problem.type)) this.stopMismatch(problem.type, during === 'finalize')
    else if (problem.type === 'draft-revision-conflict') this.enterConflict(null)
    else if (problem.type === 'no-open-draft') await this.stopGone(during, null)
    else return false
    return true
  }

  private enterConflict(doc: DocumentRead | null): void {
    this.stopTimer()
    const finalizing = this.s.window !== null || this.s.preparing
    this.set({ conflict: { theirs: doc === null ? { kind: 'idle' } : { kind: 'ready', value: doc } }, window: null, preparing: false, waits: {}, finalizeNote: null, save: { kind: 'failed', text: T.CONFLICT } })
    // 自動の保存なら、書いている欄から奪わない。押した［下書きを保存する］が押せなくなったときだけ、知らせへ移す
    this.focusOn('notice', finalizing ? false : 'lost')
  }

  /** 見ていた下書きが、確定か破棄で終わっていた（26.7）。版の有無で見分け、文書の status では見ない。 */
  private async stopGone(during: 'save' | 'finalize' | 'recheck', read: DocumentRead | null): Promise<void> {
    this.stopTimer()
    this.uncertain = null
    const mode = during === 'save' ? 'save' : 'finalize'
    const doc = read ?? (await this.read())
    if (!this.alive || this.s.blocked?.kind === 'mismatch') return
    let blocked: Blocked = { kind: 'unread', text: GONE_UNREAD, during: mode }
    const seen = this.numbers!.versionNumber
    if (doc !== null && this.isSameDraft(doc)) return this.enterConflict(doc)
    if (doc !== null) {
      let version = doc.version
      try {
        if (version !== null && version.versionNumber > seen) version = await this.withReason((reason) => fetchVersionNumbered(this.documentId, seen, this.target, reason))
        else if (version !== null && version.versionNumber < seen) version = null
        blocked =
          version === null ? { kind: 'discarded', text: T.DISCARDED_ELSEWHERE } : { kind: 'finalized', version, text: during === 'recheck' ? T.finalizedSomehow(version.finalizedAt) : T.finalizedElsewhere(version.finalizedAt, mode) }
      } catch (e) {
        this.noteRefused(e)
        // 版を読めない：確定か破棄かを言い切らず、［読み直す］を残す
      }
    }
    if (!this.alive) return
    this.set({ blocked, window: null, discard: null, preparing: false, waits: {}, conflict: null, finalizeNote: null })
    this.focusOn('notice', false)
  }
  readonly rereadGone = (): void => {
    const b = this.s.blocked
    if (b?.kind === 'unread') void this.stopGone(b.during, null)
  }

  // ---- 職員の操作 ----

  readonly saveNow = (): void => {
    if (!isLocked(this.s) && this.s.conflict === null) void this.enqueue(() => this.writeSave(null, '保存', false))
  }

  /** 差し込む・外す。 */
  readonly change = async (change: SourceChange): Promise<void> => {
    const { fieldKey } = change
    if (isLocked(this.s) || this.s.conflict !== null || this.s.waits[fieldKey] !== undefined) return
    this.set({ waits: { ...this.s.waits, [fieldKey]: { state: 'waiting', blank: true } }, fieldNotes: without(this.s.fieldNotes, [fieldKey]) })
    const step = await this.enqueue(() => this.writeSave(change, '差し込み', false))
    if (!this.alive || step !== 'dropped') return
    this.set({ waits: without(this.s.waits, [fieldKey]), fieldNotes: { ...this.s.fieldNotes, [fieldKey]: `${change.add === null ? '差し込みを外せませんでした。' : '差し込めませんでした。'}前の保存が済んでいません。` } })
  }
  /** 結果が分からない欄の［読み直す］。分かれば知らせごと消えるので、その欄へ移す。 */
  readonly reread = async (fieldKey: string): Promise<void> => {
    if (isLocked(this.s)) return
    await this.enqueue(() => this.settle())
    if (this.alive && this.s.blocked === null && this.s.conflict === null) this.focusOn(fieldKey, 'lost')
  }

  /** 待っている印だけを外す（「分からない」印は残す）。 */
  private waitingOff = (keys: readonly string[]) => Object.fromEntries(Object.entries(this.s.waits).filter(([k, w]) => !(keys.includes(k) && w.state === 'waiting')))
  readonly copy = async (source: CopySource, keys: readonly string[]): Promise<void> => {
    if (isLocked(this.s) || this.s.conflict !== null || this.s.copying || keys.length === 0) return
    // 写す先の欄は、押した時から読むだけにする（保存を待つ間に打った文が、写しで消えない。HZ-110・HZ-593）
    this.set({ copying: true, copyNote: null, waits: { ...this.s.waits, ...Object.fromEntries(keys.map((k) => [k, { state: 'waiting' as const, blank: false }])) } })
    let missed: readonly string[] = []
    const step = await this.enqueue(async () => {
      if ((this.canSend() || this.uncertain !== null) && !(await this.writeSave(null, '写し', true))) {
        if (this.alive) this.set({ copyNote: T.COPY_AFTER_SAVE_FAILED, waits: this.waitingOff(keys) })
        return false
      }
      const { draft, saved } = this.s
      if (!this.alive || draft === null || this.numbers === null) return false
      const overwrite = draft.fields.filter((f) => keys.includes(f.fieldKey) && hasContent(f, saved.fields[f.fieldKey]!)).map((f) => f.fieldKey)
      const base = this.revision
      const out = await this.attempt(() => copyToDraft(this.documentId, { ...this.target, ...this.numbers!, expectedRevision: base, sourceVersionId: source.versionId, fieldKeys: keys, overwrite }))
      if (!this.alive) {
        this.late('写し', out, false)
        return false
      }
      if (out.kind === 'forbidden' || out.kind === 'problem') {
        const why = out.kind === 'forbidden' ? 'この操作をする権限がありません。' : because(titleOf(out.problem))
        this.set({ waits: without(this.s.waits, keys), copyNote: `写せませんでした。${why}` })
        if (out.kind === 'problem') await this.stopFor(out.problem, 'save')
        return false
      }
      this.uncertain =
        out.kind === 'ok'
          ? { base: out.value.revision, sent: null, force: keys, what: 'copy' }
          : { base, sent: fingerprint(editableFields(draft.fields).map((f) => sentField(f, saved.fields[f.fieldKey]!, null)), saved.head, keys), force: keys, what: 'copy' }
      if (out.kind === 'ok' && (await this.settle())) {
        missed = out.value.notCopied
        if (missed.length > 0) this.set({ copyNote: T.notCopiedText(source.fields, this.s.draft!.fields, missed) })
        return true
      }
      if (!this.alive || this.s.blocked !== null || this.s.conflict !== null) return false
      this.markUnknown(keys, false)
      this.set({ copyNote: '写せたか分かりません。' })
      return false
    })
    if (!this.alive) return
    this.set({ copying: false, ...(step === 'dropped' ? { copyNote: this.s.copyNote ?? T.COPY_AFTER_SAVE_FAILED, waits: this.waitingOff(keys) } : {}) })
    const first = this.s.draft?.fields.find((f) => keys.includes(f.fieldKey) && !missed.includes(f.fieldKey))
    if (step === 'ok' && first !== undefined) this.focusOn(first.fieldKey, true)
    else if ((step !== 'ok' || missed.length > 0) && this.s.blocked === null && this.s.conflict === null) this.focusOn('copy-note', 'lost')
  }

  // ---- 重なり ----

  readonly compare = async (): Promise<void> => {
    if (this.s.conflict === null) return
    this.set({ conflict: { theirs: { kind: 'loading' } } })
    this.focusOn('tab', false)
    const doc = await this.read()
    if (!this.alive || this.s.conflict === null) return
    if (doc !== null && !this.isSameDraft(doc)) return this.stopGone('save', doc)
    this.set({ conflict: { theirs: doc === null ? { kind: 'failed' } : { kind: 'ready', value: doc } } })
  }
  /** 自分の入力を捨て、見比べた下書きに替える。 */
  readonly takeTheirs = (): void => {
    const theirs = this.s.conflict?.theirs
    if (theirs?.kind !== 'ready') return
    const mine = theirs.value.mine!
    this.uncertain = null
    this.revision = mine.revision
    const input = draftInputOf(mine)
    this.set({ conflict: null, doc: theirs.value, draft: mine, input, saved: input, waits: {}, fieldNotes: {}, copyNote: null, save: { kind: 'clean' } })
    this.focusOn('first', false)
  }

  // ---- 確定 ----

  /** mayOpen：待った後に、確定の窓を開いてよいか（離れる途中・ほかの窓が出ているなら開かない。UI-5-11。shell/leaving.ts）。 */
  readonly prepare = async (mayOpen: () => boolean): Promise<void> => {
    if (isLocked(this.s) || this.s.conflict !== null || finalizeBlock(this.s) !== null) return
    const token = ++this.prepareToken
    this.stopTimer()
    this.set({ preparing: true, finalizeNote: null })
    const waiting = this.pending > 0
    const before = await this.tail
    const mine = () => this.alive && token === this.prepareToken && this.s.preparing
    if (!mine()) return
    if (waiting && before !== 'ok') return this.unprepare()
    if ((this.canSend() || this.uncertain !== null) && (await this.enqueue(() => this.writeSave(null, '保存', true))) !== 'ok') return mine() ? this.unprepare() : undefined
    if (!mine()) return
    const doc = await this.read()
    if (!mine()) return
    if (doc === null) {
      this.set({ finalizeNote: PREPARE_UNREAD })
      return this.unprepare()
    }
    if (!this.isSameDraft(doc)) return this.stopGone('save', doc)
    if (doc.mine!.revision !== this.revision) return this.enterConflict(doc)
    this.apply(doc, [])
    const stop = finalizeBlock(this.s)
    if (stop !== null) return this.unprepare()
    if (!mayOpen()) {
      this.set({ finalizeNote: NOT_PROCEEDED })
      this.unprepare()
      return this.focusOn('button:finalize', 'lost')
    }
    // 続けて応答を受け取ったほかの操作の判定に、開いた窓がすぐ見えるように描く
    flushSync(() => this.set({ preparing: false, window: this.newWindow(doc, {}) }))
  }
  private unprepare(): void {
    this.set({ preparing: false })
    if (isDirty(this.s)) this.schedule()
  }
  private newWindow(doc: DocumentRead, more: Partial<FinalizeWindow>): FinalizeWindow {
    const draft = doc.mine!
    const body = { requestId: crypto.randomUUID(), ...this.target, versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, expectedRevision: draft.revision }
    return { doc, draft, body, checks: new Set(), phase: 'confirm', alert: null, unreviewed: [], rechecking: false, open: true, ...more }
  }
  readonly check = (key: string, on: boolean): void => {
    const w = this.s.window
    if (w === null || w.phase !== 'confirm') return
    const checks = new Set(w.checks)
    if (on) checks.add(key)
    else checks.delete(key)
    this.set({ window: { ...w, checks } })
  }
  /** 窓を閉じる。送った後なら、欄は読むだけのまま、結果を待つか確かめ直す道を残す（26.4）。 */
  readonly closeWindow = (): void => {
    const w = this.s.window
    if (w === null) return
    if (w.phase === 'sending' || w.phase === 'unknown') {
      // 押したボタンはまだ押せないので、確かめ直す操作のある知らせへ移す
      this.set({ window: { ...w, open: false } })
      this.focusOn('notice', false)
    } else {
      this.set({ window: null })
      this.focusOn('button:finalize', false)
      if (isDirty(this.s)) this.schedule()
    }
  }

  /**
   * 確定・破棄を終えた：診察画面の「文書」の面へ戻って知らせる（26.0）。窓を閉じた後に分かったときも同じ。ほかの窓（開く理由を選ぶ窓など）が
   * 開いていれば、その下で画面を替えず、ここで知らせて、札と面を終わった形にする（UI-4-1）。
   */
  private finish(text: string, ended: 'finalized' | 'discarded', open: boolean): void {
    if (open || document.querySelector('[role="dialog"]') === null) return this.env?.onDone(text, this.s.doc?.title ?? '文書')
    this.set({ window: null, discard: null, blocked: { kind: 'done', text, ended } })
    this.focusOn('notice', true)
  }

  /** 確定を送る。結果が分からない後は、同じ本文をもう一度送って確かめる。 */
  readonly finalize = async (): Promise<void> => {
    const w = this.s.window
    if (w === null || w.phase === 'sending' || w.phase === 'stuck' || w.draft.notices.some((n) => !w.checks.has(noticeKey(n)))) return
    const recheck = w.phase === 'unknown'
    this.set({ window: { ...w, phase: 'sending', alert: null, rechecking: recheck } })
    if (!w.open) this.focusOn('notice', false)
    const acknowledged = w.draft.notices.map((n) => ({ fieldKey: n.fieldKey, kind: n.kind, observedId: n.observedId }))
    const out = await this.attempt(() => finalizeDocument(this.documentId, { ...w.body, acknowledged }))
    if (!this.alive) return this.late('確定', out, false)
    const open = this.s.window?.open ?? false
    if (out.kind === 'ok') return this.finish(`${T.finalizedText(w.doc.title, out.value.versionNumber, new Date())}窓口で印刷して渡せます。`, 'finalized', open)
    const code = out.kind === 'problem' ? out.problem.type : ''
    if (out.kind === 'unknown' && !recheck) return this.set({ window: { ...this.s.window!, phase: 'unknown', alert: T.FINALIZE_UNKNOWN } })
    if (out.kind === 'problem' && (await this.stopFor(out.problem, 'finalize'))) return
    const changed = code === 'document-notices-unacknowledged' || code === 'document-source-changed' || code === 'lab-result-unreviewed'
    if (changed || recheck) return this.afterRefusal(w, code, out.kind === 'problem' ? out.problem : null, recheck, changed)
    if (code === 'document-incomplete') {
      const keys = out.kind === 'problem' && Array.isArray(out.problem.body.fields) ? (out.problem.body.fields as unknown[]) : []
      const first = w.draft.fields.find((f) => keys.includes(f.fieldKey))
      const reason = first === undefined && keys.includes(REASON_KEY)
      this.set({ window: null, finalizeNote: `確定していません。${reason ? REASON : first === undefined ? '要る欄' : first.label} が空です。` })
      return this.focusOn(reason ? REASON_KEY : (first?.fieldKey ?? 'notice'), false)
    }
    const why =
      code === 'document-too-long' ? '紙が10枚を超えるため確定できません。長い欄を短くしてください。'
        : code === 'facility-profile-missing' ? '医療機関の情報が登録されていません。管理者に頼んでください。'
          : `確定していません。${out.kind === 'forbidden' ? 'この操作をする権限がありません。' : out.kind === 'problem' ? because(titleOf(out.problem)) : ''}`
    if (!open) {
      this.set({ window: null, finalizeNote: why })
      return this.focusOn('notice', true)
    }
    this.set({ window: { ...w, body: { ...w.body, requestId: crypto.randomUUID() }, phase: code === 'document-too-long' ? 'stuck' : 'confirm', alert: why } })
  }

  /** 断られた後に読み直し、その状態で決める（20.7・26.4・26.7）。 */
  private async afterRefusal(w: FinalizeWindow, code: string, problem: Problem | null, recheck: boolean, changed: boolean): Promise<void> {
    const doc = await this.read()
    if (!this.alive || this.s.window === null) return
    const { open } = this.s.window
    const lead = recheck ? T.FINALIZE_UNCONFIRMED : ''
    const text = code === 'lab-result-unreviewed' ? `${recheck ? lead : '確定していません。'}${T.UNREVIEWED}` : `${lead}${T.CHANGED_IN_WINDOW}`
    if (doc === null) {
      if (recheck) return this.set({ window: { ...this.s.window, phase: 'unknown', alert: T.FINALIZE_UNCONFIRMED } })
      return this.set({ window: { ...this.s.window, phase: 'stuck', alert: `${text}今の内容を読み直せませんでした。` } })
    }
    if (!this.isSameDraft(doc)) return this.stopGone('recheck', doc)
    if (doc.mine!.revision !== w.body.expectedRevision) return this.enterConflict(doc)
    this.apply(doc, [])
    if (!changed || !open) {
      this.set({ window: null, finalizeNote: changed ? text : T.FINALIZE_UNCONFIRMED })
      return this.focusOn('notice', !recheck)
    }
    const sources = Array.isArray(problem?.body.sources) ? (problem.body.sources as { fieldKey?: unknown; sourceId?: unknown }[]) : []
    const unreviewed = code === 'lab-result-unreviewed' ? sources.map((s) => ({ fieldKey: String(s.fieldKey), sourceId: String(s.sourceId) })) : []
    this.set({ window: this.newWindow(doc, { phase: code === 'document-notices-unacknowledged' ? 'confirm' : 'stuck', alert: text, unreviewed }) })
  }

  // ---- 破棄 ----

  readonly openDiscard = (): void => {
    if (!isLocked(this.s)) this.set({ discard: { requestId: crypto.randomUUID(), phase: 'confirm', alert: null, open: true } })
  }
  readonly closeDiscard = (): void => {
    const d = this.s.discard
    if (d === null) return
    this.set({ discard: d.phase === 'confirm' ? null : { ...d, open: false } })
    if (d.phase !== 'confirm') this.focusOn('notice', false)
  }
  readonly discard = async (reason: string): Promise<void> => {
    const d = this.s.discard
    if (d === null || d.phase === 'sending' || this.numbers === null) return
    const recheck = d.phase === 'unknown'
    this.stopTimer()
    this.set({ discard: { ...d, phase: 'sending', alert: null } })
    await this.tail
    if (!this.alive || this.s.discard === null) return
    const out = await this.attempt(() => discardDocumentDraft(this.documentId, { ...this.target, ...this.numbers!, requestId: d.requestId, reason }))
    if (!this.alive) return this.late('破棄', out, false)
    const open = this.s.discard?.open ?? false
    if (out.kind === 'ok') return this.finish(`${this.s.doc?.title ?? '文書'}の下書きを破棄しました（${formatTime(new Date())}）。`, 'discarded', open)
    // 確かめ直しが断られても、最初の送信が届いていることがある。破棄していないとは言い切らない
    if (out.kind === 'unknown' || (recheck && (out.kind === 'forbidden' || out.problem.type === ''))) return this.set({ discard: { ...d, open, phase: 'unknown', alert: '破棄できたか分かりません。' } })
    if (out.kind === 'problem' && (await this.stopFor(out.problem, 'save'))) return
    const why = `破棄できませんでした。${out.kind === 'forbidden' ? 'この操作をする権限がありません。' : because(titleOf(out.problem))}`
    this.set({ discard: open ? { ...d, open, phase: 'confirm', alert: why } : null, finalizeNote: open ? null : why })
    this.resume() // 破棄を送るときに止めた自動の保存
  }

  // ---- 離れる ----

  /** 離れる前に、書きかけを保存する。残った入力がなければ true。準備中の確定の窓は開かない。 */
  readonly flush = async (): Promise<boolean> => {
    this.prepareToken++
    this.stopTimer()
    const { s } = this
    if (s.draft === null) return true
    if (s.preparing) this.set({ preparing: false, finalizeNote: NOT_PROCEEDED })
    if (endingSent(s)) return true
    const waiting = this.pending > 0
    const before = await this.tail
    if (!this.alive || !isDirty(this.s)) return true
    if (this.s.blocked !== null || this.s.conflict !== null || (waiting && before !== 'ok') || !this.canSend()) return false
    await this.enqueue(() => this.writeSave(null, '保存', true))
    if (!this.alive) return true
    if (isDirty(this.s)) return false
    return true
  }

  // ---- 参照の面 ----

  readonly loadCandidates = async (): Promise<void> => {
    if (this.s.candidates.kind === 'loading') return
    this.set({ candidates: { kind: 'loading' } })
    const out = await this.attempt(() => this.withReason((reason) => fetchCandidates(this.documentId, this.target, reason)))
    if (!this.alive) return
    if (out.kind !== 'ok') return this.set({ candidates: { kind: 'failed' } })
    this.set({ candidates: { kind: 'ready', value: Object.fromEntries(out.value.map((f) => [f.fieldKey, { items: f.candidates, nextBefore: f.truncated ? f.nextBefore : null, more: 'idle' as const }])) }, candidatesAt: new Date() })
  }
  /** この欄の前の値を読み足す。 */
  readonly loadOlder = async (fieldKey: string): Promise<void> => {
    const put = (patch: Partial<FieldCandidateList>) => {
      const c = this.s.candidates
      if (c.kind === 'ready' && c.value[fieldKey] !== undefined) this.set({ candidates: { kind: 'ready', value: { ...c.value, [fieldKey]: { ...c.value[fieldKey], ...patch } } } })
    }
    const now = this.s.candidates.kind === 'ready' ? this.s.candidates.value[fieldKey] : undefined
    if (now === undefined || now.nextBefore === null || now.more === 'loading') return
    put({ more: 'loading' })
    const at = `candidates:${fieldKey}` // 読み足し終えるとボタンが消えることがある
    const out = await this.attempt(() => this.withReason((reason) => fetchCandidates(this.documentId, this.target, reason, now.nextBefore)))
    if (!this.alive) return
    const found = out.kind === 'ok' ? out.value.find((f) => f.fieldKey === fieldKey) : undefined
    if (found === undefined) {
      put({ more: 'failed' })
      return this.focusOn(at, 'lost')
    }
    const known = new Set(now.items.map((c) => c.sourceId))
    put({ items: [...now.items, ...found.candidates.filter((c) => !known.has(c.sourceId))], nextBefore: found.truncated ? found.nextBefore : null, more: 'idle' })
    this.focusOn(at, 'lost')
  }
  readonly loadCopySources = async (): Promise<void> => {
    if (this.s.copySources.kind === 'loading') return
    this.set({ copySources: { kind: 'loading' } })
    const out = await this.attempt(() => this.withReason((reason) => fetchCopySources(this.documentId, this.target, reason)))
    if (this.alive) this.set({ copySources: out.kind === 'ok' ? { kind: 'ready', value: out.value } : { kind: 'failed' } })
  }
}

/** 送った中身と読み直した中身が同じかを比べる文字（force の欄は、値をサーバーが入れるので外す）。 */
function fingerprint(fields: readonly SentField[], head: HeadInput, force: readonly string[]): string {
  return JSON.stringify([sentEntryDate(head), sentRound(head), sentReason(head), fields.filter((f) => !force.includes(f.fieldKey))])
}
const contentPrint = (mine: MyDraft, force: readonly string[]): string => {
  const read = draftInputOf(mine)
  return fingerprint(editableFields(mine.fields).map((f) => sentField(f, read.fields[f.fieldKey]!, null)), read.head, force)
}
