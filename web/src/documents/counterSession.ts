// 文書の一覧と窓口（DO）の保管役（docs/specs/documents.md 20.6・20.8〜20.10・20.13・28節）。画面（React）は、ここの状態を描くだけにする。
// 書き込みは、押したときの患者・受付・文書・版と窓の番号を持って送る。応答が届いたときにどれかが違えば、成功も失敗も当てず、知らせだけを出す（HZ-006・HZ-007）。
import { getPatient, type AccessReason, type PatientDetail } from '../patients/api'
import { formatTime } from '../ui'
import { discardDocumentDraft, fetchDocuments, type Acknowledged, type DocumentList, type DocumentRow, type DraftHead, type Target, type VersionRow, type Visit } from './api'
import {
  acknowledgeNotices, cancelDocument, fetchCounterDocument, fetchHandoverMethods, isSamePaper, printDocument, recordHandover, startCorrection,
  type AcknowledgeBody, type CounterDocument, type DocumentPaperPage, type HandoverBody, type HandoverMethod, type IssuedPaper, type PrintBody,
} from './counterApi'
import type { CopyWindow } from './copySession'
import * as C from './counterText'
import type { CountsBoard } from './documentCounts'
import { noticeKey, type LateWrite, type Loadable, type WriteName } from './draftSession'
import { refusalText, SessionBase, type BaseEnv, type Outcome } from './sessionBase'
import { documentName, mismatchText } from './text'

export type CounterEnv = BaseEnv & {
  readonly onLate: (late: LateWrite) => void
  /** 訂正を始めた：書く画面（DW）へ移る。 */
  readonly onWrite: (documentId: string, encounterId: string) => void
}

export type ListState = { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'ok'; readonly list: DocumentList; readonly at: Date }
export type ShownState = { readonly kind: 'idle' | 'loading' | 'failed' | 'mismatch' } | { readonly kind: 'ok'; readonly doc: CounterDocument }

/** 窓に出す文書と患者。どちらも、窓を開くとき（と 409 の後）に読み直した、版の合う組（20.8）。 */
type Seen = { readonly doc: CounterDocument; readonly version: VersionRow; readonly patient: PatientDetail }
type WindowBase = Seen & {
  /** 開いた回。同じ文書でも、開き直すたびに変える。 */
  readonly n: number
  readonly requestId: string
  readonly alert: string | null
  /** 氏名が変わった紙であることを確かめた。 */
  readonly nameChecked: boolean
}
/** stopped：この窓ではもう進めない（［閉じる］だけ）。retry：同じ本文をもう一度送れる（結果が分からない・確かめられない）。 */
type Phase = 'confirm' | 'sending' | 'retry' | 'stopped'

export type PrintWindow = WindowBase & {
  readonly kind: 'print'
  /** other：届いた紙が、この窓で確かめた紙ではなかった。printing：印刷の画面を出している。after：刷った後の読み直し。 */
  readonly phase: Phase | 'other' | 'printing' | 'after' | 'after-failed'
  /** 前に送ったものの結果が分からない（同じ本文で確かめ直す）。 */
  readonly unsure: boolean
  readonly paper: readonly DocumentPaperPage[]
  readonly body: PrintBody | null
  readonly issued: IssuedPaper | null
}
export type HandoverWindow = WindowBase & {
  readonly kind: 'handover'
  readonly phase: Phase
  readonly unsure: boolean
  /** この窓の前に刷った紙（帯から開いたときは null）。 */
  readonly issued: IssuedPaper | null
  readonly visits: readonly Visit[]
  /** 渡す受付。null は「選んでいない」（受付がないときも null）。 */
  readonly visitId: string | null
  /** 受付が変わった後は、1つでも選び直してもらう。 */
  readonly choosesVisit: boolean
  readonly methods: Loadable<readonly HandoverMethod[]>
  readonly methodId: string | null
  /** 最後に刷った版が、今の版でない（刷っていなければ version は null）。 */
  readonly lastPrinted: ReturnType<typeof C.lastPrinted>
  readonly notPrinted: { readonly lastVersion: number | null } | null
  readonly notPrintedChecked: boolean
  readonly body: HandoverBody | null
}
/** versions：渡した事実を見る版の並び。older が偽なら、前の版を読めていない（今の版だけが入る）。 */
export type SimpleWindow = WindowBase & { readonly kind: 'correct' | 'cancel'; readonly phase: Phase; readonly unsure: boolean; readonly versions: readonly VersionRow[]; readonly older: boolean }
export type DiscardWindow = { readonly kind: 'discard'; readonly n: number; readonly requestId: string; readonly alert: string | null; readonly phase: Phase; readonly unsure: boolean; readonly row: DocumentRow; readonly draft: DraftHead; readonly patient: PatientDetail }
export type CounterWindow = PrintWindow | HandoverWindow | SimpleWindow | DiscardWindow | CopyWindow

/** 交付は記録されているが、手元の紙（versionId の版）を今も渡してよいかを確かめている記録（20.9 の「200 の後」）。 */
type Recorded = { readonly handedAt: string; readonly documentId: string; readonly target: Target; readonly versionId: string; readonly versionNumber: number; readonly read: Named; readonly name: string; readonly nameKana: string }
/** wait：結果を待っている間の知らせ（閉じる操作を置かない）。 */
export type CounterNotice = { readonly kind: 'done' | 'warning' | 'error'; readonly text: string; readonly action: 'verify' | 'wait' | 'reopen' | 'exam' | null }
export type AckState = { readonly checks: ReadonlySet<string>; readonly phase: 'idle' | 'sending' | 'unknown'; readonly body: AcknowledgeBody | null; readonly alert: string | null }
export type Opening = 'print' | 'handover' | 'correct' | 'cancel' | 'discard' | 'copy'

export type CounterState = {
  readonly list: ListState
  readonly refreshing: boolean
  readonly selected: { readonly documentId: string; readonly title: string; readonly target: Target } | null
  readonly shown: ShownState
  readonly opening: Opening | null
  /** 写しの窓を開くために読んでいる版（押したボタンにだけ、読み直し中と出す）。 */
  readonly openingCopyOf: string | null
  readonly window: CounterWindow | null
  readonly notice: CounterNotice | null
  readonly acks: AckState
  /** フォーカスの行き先（番号が変わったら1回だけ当てる）。lost なら、フォーカスがどこにもないときだけ当てる。 */
  readonly focus: { readonly n: number; readonly at: FocusAt; readonly lost: boolean } | null
}
export type FocusAt = 'notice' | 'detail' | 'reason' | 'title' | 'acks'

type Named = Parameters<typeof documentName>[0]
const noAcks: AckState = { checks: new Set(), phase: 'idle', body: null, alert: null }
const initial: CounterState = { list: { kind: 'loading' }, refreshing: false, selected: null, shown: { kind: 'idle' }, opening: null, openingCopyOf: null, window: null, notice: null, acks: noAcks, focus: null }

/** 表の行と患者の詳細の版が違う間に、読み直す回数の上限。 */
export const PAIR_TRIES = 3
export const MISMATCH = 'document-context-mismatch'

export class CounterSession extends SessionBase<CounterState, CounterEnv> {
  private listRound = 0
  private shownRound = 0
  protected windowCount = 0
  protected openToken = 0
  private focusCount = 0
  private started = false
  private recorded: Recorded | null = null
  /** 1度でも文書を選んだ。外した選択を、後から届いた一覧で自動に戻さない（20.9。HZ-590）。 */
  private everChose: boolean
  /** 結果が分からないまま窓を閉じた、手元の紙の版。読み直して版が替わっていたら、選択を外す。 */
  private closedUnsure: Pick<PrintWindow | HandoverWindow, 'doc' | 'version'> | null = null
  readonly patientId: PatientDetail['patientId']
  readonly physician: boolean
  private readonly counts: CountsBoard

  constructor(patientId: PatientDetail['patientId'], accessReason: string | null, counts: CountsBoard, start: { readonly documentId: string; readonly target: Target; readonly title: string } | null, notice: string | null) {
    super(
      {
        ...initial,
        selected: start,
        shown: { kind: start === null ? 'idle' : 'loading' },
        notice: notice === null ? null : { kind: 'done', text: notice, action: 'exam' },
        focus: { n: 1, at: notice === null ? 'title' : 'notice', lost: notice === null },
      },
      accessReason,
    )
    this.focusCount = 1
    this.everChose = start !== null
    this.patientId = patientId
    this.counts = counts
    this.physician = counts.physician
  }

  protected override reasonChosen(reason: string): void {
    super.reasonChosen(reason)
    this.counts.setReason(reason)
  }

  protected focusOn(at: FocusAt, lost = false): void {
    this.set({ focus: { n: ++this.focusCount, at, lost } })
  }
  protected notify(kind: CounterNotice['kind'], text: string, action: CounterNotice['action'] = null): void {
    this.leaveRecorded()
    this.set({ notice: { kind, text, action } })
    this.focusOn('notice')
  }
  /** 操作を始めるときに、前の知らせを消す。 */
  protected clearNotice(): void {
    this.leaveRecorded()
    this.set({ notice: null })
  }
  /**
   * 交付の後の確かめが済まないうちに、別の文書・別の窓・別の画面・別の患者へ移った（知らせが替わる）：
   * 後から届く結果は当てず、「確かめるまで、紙を渡さないでください」を枠の知らせに残す（20.13 の5。HZ-007・HZ-592）。
   */
  private leaveRecorded(): void {
    const r = this.recorded
    if (r === null) return
    this.recorded = null
    this.env?.onLate({ documentName: documentName(r.read), write: '交付の記録', saveFailed: false })
  }

  readonly open = (): void => {
    this.alive = true
    if (this.started) return
    this.started = true
    void this.loadList()
    if (this.s.selected !== null) void this.loadShown()
  }
  readonly close = (): void => {
    this.leaveRecorded()
    this.alive = false
    this.openToken++
  }

  // ---- 読み ----

  /** 読めた一覧を返す（読めない・後から始めた読みに追い越された・画面が消えたなら null）。 */
  private readonly loadList = async (): Promise<DocumentList | null> => {
    const round = ++this.listRound
    const ticket = this.counts.begin()
    this.set({ refreshing: true, ...(this.s.list.kind === 'ok' ? {} : { list: { kind: 'loading' } }) })
    const out = await this.attempt(() => this.withReason((reason) => fetchDocuments(this.patientId, reason, this.physician)))
    if (!this.alive || round !== this.listRound) return null
    if (out.kind !== 'ok' || out.value.patientId !== this.patientId) {
      this.counts.settle(ticket, 'failed')
      this.set({ refreshing: false, list: { kind: 'failed' } })
      return null
    }
    const first = this.s.list.kind !== 'ok'
    this.counts.settle(ticket, { counts: out.value.counts })
    this.set({ refreshing: false, list: { kind: 'ok', list: out.value, at: new Date() } })
    const { selected } = this.s
    if (selected !== null) {
      // 選んでいた文書が一覧から消えた（下書きだけの文書を破棄した）
      if (!out.value.documents.some((d) => d.documentId === selected.documentId && d.status !== 'discarded')) this.set({ selected: null, shown: { kind: 'idle' }, acks: noAcks })
      return out.value
    }
    if (!first || this.everChose) return out.value
    // 最初に選ぶのは、本日の受付の全部を合わせて未交付が1つのときだけ（別の文書を刷らせない。20.6）
    const waiting = out.value.documents.filter((d) => d.encounter.isToday && C.isUndelivered(d))
    if (waiting.length === 1) this.choose(waiting[0]!)
    return out.value
  }

  protected targetOf = (d: { readonly encounter: { readonly encounterId: string } }): Target => ({ patientId: this.patientId, encounterId: d.encounter.encounterId })

  private choose(d: DocumentRow): void {
    this.openToken++
    this.everChose = true
    this.closedUnsure = null
    this.set({ selected: { documentId: d.documentId, title: d.title, target: this.targetOf(d) }, shown: { kind: 'loading' }, opening: null, openingCopyOf: null, acks: noAcks })
    void this.loadShown()
  }
  /** 一覧の行を選ぶ。 */
  readonly select = (d: DocumentRow): void => {
    if (this.s.window !== null || (this.s.selected?.documentId === d.documentId && this.s.shown.kind !== 'failed')) return
    this.clearNotice()
    this.choose(d)
  }

  /** 患者・受付・文書のどれかが違う応答は当てない（20.13 の4）。 */
  private async readDocument(documentId: string, target: Target): Promise<Outcome<CounterDocument>> {
    const out = await this.attempt(() => this.withReason((reason) => fetchCounterDocument(documentId, target, reason)))
    if (out.kind !== 'ok') return out
    const d = out.value
    if (d.documentId === documentId && d.patientId === target.patientId && d.encounter.encounterId === target.encounterId) return out
    return { kind: 'problem', problem: { status: 409, type: MISMATCH, body: {}, errors: {} } }
  }

  private readonly loadShown = async (): Promise<void> => {
    const { selected } = this.s
    if (selected === null) return
    const round = ++this.shownRound
    const out = await this.readDocument(selected.documentId, selected.target)
    if (!this.alive || round !== this.shownRound || this.s.selected !== selected) return
    if (out.kind === 'ok') {
      this.showDocument(out.value)
      return this.afterUnsure(out.value)
    }
    this.set({ shown: { kind: out.kind === 'problem' && out.problem.type === MISMATCH ? 'mismatch' : 'failed' }, acks: noAcks })
  }

  private showDocument(doc: CounterDocument): void {
    this.shownRound++ // 前に始めた読みは、もう当てない
    // 知らせの並びが変わったら、チェックを持ち越さない（送った結果が分からない間は、本文ごと残す）
    const before = this.s.shown.kind === 'ok' ? this.s.shown.doc : null
    const keys = (d: CounterDocument | null) => (d?.current?.notices ?? []).map(noticeKey).join('\n\n')
    const same = before !== null && before.documentId === doc.documentId && before.current?.versionId === doc.current?.versionId && keys(before) === keys(doc)
    this.set({ shown: { kind: 'ok', doc }, ...(same ? {} : { acks: noAcks }) })
  }

  /** 一覧と、選んでいる文書を読み直す。 */
  readonly reload = (): void => {
    void this.loadList()
    if (this.s.selected === null) return
    if (this.s.shown.kind !== 'ok') this.set({ shown: { kind: 'loading' } })
    void this.loadShown()
  }
  /** 押すと消える［読み直す］から：先に見出しへ移してから読み直す（UI-7-6）。 */
  readonly reloadFrom = (at: 'title' | 'detail'): void => {
    this.focusOn(at)
    this.reload()
  }
  protected async reloadNow(): Promise<void> {
    await Promise.all([this.loadList(), this.loadShown()])
  }

  // ---- 窓 ----

  /**
   * 窓に出す文書と患者を読み直し、紙の時点と比べた基本情報の版と、患者の詳細の版がそろうまで読み直す（見せた氏名と違う版の ID を送らない。20.8）。
   */
  private async readPair(documentId: string, target: Target): Promise<Seen | Exclude<Outcome<never>, { kind: 'ok' }>> {
    for (let i = 0; i < PAIR_TRIES; i++) {
      const [doc, patient] = await Promise.all([this.readDocument(documentId, target), this.attempt(() => this.withReason((reason) => getPatient(this.patientId, reason as AccessReason | null)))])
      if (doc.kind !== 'ok') return doc
      if (patient.kind !== 'ok') return patient
      if (!this.alive) return { kind: 'unknown' }
      if (patient.value.patientId !== target.patientId || doc.value.current === null) return { kind: 'unknown' }
      if (doc.value.current.currentDemographicsVersionId === patient.value.currentVersionId) return { doc: doc.value, version: doc.value.current, patient: patient.value }
    }
    return { kind: 'unknown' }
  }

  protected mismatched(text = mismatchText(MISMATCH, false)): void {
    this.set({ window: null, opening: null })
    this.notify('error', text, 'reopen')
  }

  /** 一覧の版の並びに、読み直した今の版を当てたもの。 */
  private versionsOf(list: DocumentList | null, doc: CounterDocument): readonly VersionRow[] {
    const old = (list?.documents.find((d) => d.documentId === doc.documentId)?.versions ?? []).filter((v) => v.versionId !== doc.current?.versionId)
    return doc.current === null ? old : [doc.current, ...old]
  }

  private base(seen: Seen): WindowBase {
    return { ...seen, n: ++this.windowCount, requestId: crypto.randomUUID(), alert: null, nameChecked: false }
  }

  /**
   * 帯のボタン。読み直して、渡せるときだけ窓を開く。待つ間に別の文書を選んだら開かない。
   * 本日の受付（交付）と前の版を渡した事実（取消）は一覧にだけあるので、その窓では一覧も読み直す。
   * mayOpen：読み直しを待った後に、窓を開いてよいか（離れる途中・ほかの窓が出ているなら開かない。UI-5-11。shell/leaving.ts）。
   */
  readonly openWindow = async (what: Exclude<Opening, 'discard' | 'copy'>, mayOpen: () => boolean): Promise<void> => {
    const { selected, opening, window } = this.s
    if (selected === null || opening !== null || window !== null) return
    const token = ++this.openToken
    this.clearNotice()
    this.set({ opening: what })
    const [seen, list] = await Promise.all([this.readPair(selected.documentId, selected.target), what === 'handover' || what === 'cancel' ? this.loadList() : null])
    if (!this.alive || token !== this.openToken) return
    this.set({ opening: null })
    if ('kind' in seen) {
      if (seen.kind === 'problem' && seen.problem.type === MISMATCH) return this.mismatched()
      return this.notify('error', C.WINDOW_UNREAD)
    }
    this.showDocument(seen.doc)
    if (!mayOpen()) return
    const { doc } = seen
    if (what === 'print' || what === 'handover' ? stopCode(seen, seen.version.versionId) !== null : C.isCancelled(doc) || (what === 'correct' && doc.draft !== null) || doc.content === null) {
      // 右の面だけが新しくならないように、一覧と件数も読み直す
      if (what === 'print' || what === 'correct') void this.loadList()
      return this.focusOn('reason')
    }
    if (what === 'handover') return list === null ? this.notify('error', C.VISITS_UNREAD) : this.openHandover(seen, list, null)
    if (what === 'print') return this.set({ window: { ...this.base(seen), kind: 'print', phase: 'confirm', unsure: false, paper: doc.paper!, body: null, issued: null } })
    this.set({ window: { ...this.base(seen), kind: what, phase: 'confirm', unsure: false, versions: this.versionsOf(list, doc), older: list !== null || seen.version.versionNumber === 1 } })
  }

  /** 今の窓が、覚えた回のままなら書き換える。 */
  protected patch<W extends CounterWindow>(w: W, patch: Partial<W>): void {
    if (this.s.window?.n === w.n) this.set({ window: { ...this.s.window, ...patch } as CounterWindow })
  }

  /**
   * 書き込みの応答を当ててよいか。画面が消えた・窓を閉じた・開き直したなら、当てずに枠の知らせにし、残っている画面は読み直す（20.13 の5・6）。
   */
  private landed(n: number, write: WriteName, doc: { readonly read: Named } | DocumentRow): boolean {
    if (this.alive && this.s.window?.n === n) return true
    this.dropped(write, 'read' in doc ? doc.read : doc)
    return false
  }
  protected dropped(write: WriteName, d: Named, versionNumber?: number): void {
    this.env?.onLate({ documentName: documentName(d), write, saveFailed: false, ...(versionNumber === undefined ? {} : { versionNumber }) })
    if (this.alive) void this.reloadNow()
  }

  readonly closeWindow = (): void => {
    const w = this.s.window
    if (w === null) return
    this.set({ window: null })
    const { shown } = this.s
    if ((w.kind === 'print' || w.kind === 'handover') && w.phase === 'stopped' && shown.kind === 'ok' && shown.doc.current !== null && shown.doc.current.versionId !== w.version.versionId) {
      // 手元の紙と違う版に置き換わった：新しい版をそのまま刷らせず、選び直してもらう
      this.replaced(w.doc.title, shown.doc.current.versionNumber, '')
      return void this.loadList()
    }
    if ((w.kind === 'print' || w.kind === 'handover') && (w.phase === 'sending' || w.phase === 'retry')) this.closedUnsure = w
    // 送った後・断られた後に閉じたら、一覧の今の状態を見せる
    if (w.kind === 'copy' ? w.touched : w.phase !== 'confirm' && w.phase !== 'printing') void this.reloadNow()
    if ((w.kind === 'print' || w.kind === 'copy') && w.phase === 'other') this.focusOn('detail', true)
  }

  /** 手元の紙と違う版に置き換わった：新しい版を選んだままにしない。 */
  private replaced(title: string, versionNumber: number, stop: string): void {
    this.set({ selected: null, shown: { kind: 'idle' }, acks: noAcks })
    this.notify('warning', `${title}は、新しい版（第${versionNumber}版）に置き換わりました。${stop}一覧から選び直してください。`)
  }
  /** 結果が分からないまま窓を閉じた後の読み直し。断られて閉じたとき（closeWindow）と同じに扱う。 */
  private afterUnsure(doc: CounterDocument): void {
    const w = this.closedUnsure
    if (w === null || w.doc.documentId !== doc.documentId || this.s.window !== null || this.s.opening !== null) return
    this.closedUnsure = null
    if (doc.current !== null && doc.current.versionId !== w.version.versionId) this.replaced(w.doc.title, doc.current.versionNumber, C.DO_NOT_HAND)
  }

  readonly checkName = (on: boolean): void => {
    const w = this.s.window
    if (w !== null && w.kind !== 'discard' && w.kind !== 'copy' && w.phase === 'confirm') this.set({ window: { ...w, nameChecked: on } })
  }

  private demographics = (w: WindowBase) => (w.version.nameChanged ? { acknowledgedDemographicsVersionId: w.patient.currentVersionId } : {})

  /** 氏名が変わった 409 の後：読み直した表に替え、チェックを外し、新しい番号にする（20.8）。 */
  private async refreshSeen(w: PrintWindow | HandoverWindow, alert: string): Promise<void> {
    const seen = await this.readPair(w.doc.documentId, this.targetOf(w.doc))
    if (!this.alive || this.s.window?.n !== w.n) return
    if ('kind' in seen) return this.patch(w, { phase: 'stopped', alert: `${C.STOP_PAPER}${C.WINDOW_UNREAD.replace('窓は開いていません。もう一度押してください。', '閉じて、もう一度開いてください。')}` })
    this.showDocument(seen.doc)
    // 待つ間に版が替わっていれば、刷った紙・確かめた中身と違う（新しい版を「刷った」「確かめた」ことにしない）
    const code = stopCode(seen, w.version.versionId)
    if (code !== null) return this.stopWith(w, code, seen.doc)
    const next = { ...seen, requestId: crypto.randomUUID(), alert, nameChecked: false, unsure: false, body: null, phase: 'confirm' as const }
    this.patch(w, w.kind === 'print' ? { ...next, paper: seen.doc.paper! } : next)
  }

  /** 渡せない理由の 409：理由と［閉じる］だけにする。欄で何が起きたかは、読み直した文書から出す。 */
  private async stop(w: PrintWindow | HandoverWindow, code: string): Promise<void> {
    this.stopWith(w, code, w.doc)
    const out = await this.readDocument(w.doc.documentId, this.targetOf(w.doc))
    if (!this.alive || out.kind !== 'ok') return
    if (this.s.selected?.documentId === w.doc.documentId) this.showDocument(out.value)
    if (this.s.window?.n === w.n) this.stopWith(w, code, out.value)
  }
  private stopWith(w: PrintWindow | HandoverWindow, code: string, doc: CounterDocument): void {
    this.patch(w, { phase: 'stopped', doc, alert: `${w.kind === 'handover' ? `${w.unsure ? '' : C.NOT_RECORDED}${C.STOP_PAPER}` : w.unsure ? C.PRINT_UNKNOWN : '印刷していません。'}${this.whyNot(code, doc)}${w.kind === 'print' ? C.DO_NOT_HAND : ''}` })
  }
  /** 渡せない理由と、医師にだけ出す、欄で起きたこと。 */
  private whyNot(code: string, doc: CounterDocument): string {
    const reason = C.blockReason(code, doc, this.physician)
    return `${reason.text}${reason.marks.map((m) => `${m.mark}：${m.text}`).join('')}`
  }

  // ---- 印刷（20.8） ----

  readonly print = async (): Promise<void> => {
    const w = this.s.window
    if (w?.kind !== 'print' || (w.phase !== 'confirm' && w.phase !== 'retry') || (w.version.nameChanged && !w.nameChecked)) return
    const body: PrintBody =
      w.body ?? { requestId: w.requestId, ...this.targetOf(w.doc), versionId: w.version.versionId, printKind: 'handout', ...this.demographics(w), ...(this.reason === null ? {} : { accessReason: this.reason }) }
    this.set({ window: { ...w, phase: 'sending', alert: null, body } })
    const out = await this.attempt(() => this.withReason((reason) => printDocument(w.doc.documentId, reason === null ? body : { ...body, accessReason: reason })))
    if (!this.landed(w.n, '印刷', w.doc)) return
    if (out.kind === 'ok') {
      if (!isSamePaper(w.paper, out.value, w.doc.documentId)) return this.patch(w, { phase: 'other', alert: null })
      return this.patch(w, { phase: 'printing', issued: out.value })
    }
    if (out.kind === 'unknown' || (w.unsure && (out.kind === 'forbidden' || out.problem.type === ''))) return this.patch(w, { phase: 'retry', unsure: true, alert: C.PRINT_UNKNOWN })
    const code = out.kind === 'problem' ? out.problem.type : ''
    if (code === MISMATCH) return this.mismatched()
    if (code === 'patient-demographics-changed') return this.refreshSeen(w, C.NAME_CHANGED)
    if (C.blockCodes.includes(code)) return this.stop(w, code)
    if (code === 'document-source-unreadable') return this.patch(w, { phase: 'retry', alert: `印刷していません。${C.HANDOVER_UNREAD}` })
    this.patch(w, { phase: 'confirm', body: null, requestId: crypto.randomUUID(), alert: `印刷していません。${refusalText(out)}` })
  }

  /** ブラウザの印刷の画面が閉じた：同じ窓の中身を、交付の記録に替える（20.9）。 */
  readonly printed = async (): Promise<void> => {
    const w = this.s.window
    if (w?.kind !== 'print' || (w.phase !== 'printing' && w.phase !== 'after-failed')) return
    this.set({ window: { ...w, phase: 'after', alert: null } })
    const [seen, list] = await Promise.all([this.readPair(w.doc.documentId, this.targetOf(w.doc)), this.loadList()])
    if (!this.alive || this.s.window?.n !== w.n) return
    if ('kind' in seen) {
      if (seen.kind === 'problem' && seen.problem.type === MISMATCH) return this.mismatched()
      return this.patch(w, { phase: 'after-failed', alert: C.HANDOVER_UNREAD })
    }
    this.showDocument(seen.doc)
    const code = stopCode(seen, w.version.versionId)
    if (code !== null) return this.patch(w, { phase: 'stopped', alert: `${C.STOP_PAPER}${this.whyNot(code, seen.doc)}${C.DO_NOT_HAND}` })
    // 本日の受付を読めないことを「受付がない」と読ませない
    if (list === null) return this.patch(w, { phase: 'after-failed', alert: C.VISITS_UNREAD_AFTER })
    this.openHandover(seen, list, w.issued)
  }

  // ---- 交付（20.9） ----

  private openHandover(seen: Seen, list: DocumentList, issued: IssuedPaper | null): void {
    const visits = list.todayEncounters
    const last = C.lastPrinted(this.versionsOf(list, seen.doc))
    const base = this.base(seen)
    this.set({
      window: {
        ...base, kind: 'handover', phase: 'confirm', unsure: false, issued, visits, visitId: visits.length === 1 ? visits[0]!.encounterId : null, choosesVisit: visits.length > 1,
        methods: { kind: 'loading' }, methodId: null, lastPrinted: last, notPrinted: last?.version.versionId === seen.version.versionId ? null : { lastVersion: last?.version.versionNumber ?? null }, notPrintedChecked: false, body: null,
      },
    })
    void this.loadMethods(base.n)
  }
  readonly loadMethods = async (n: number): Promise<void> => {
    const put = (methods: HandoverWindow['methods']) => {
      const w = this.s.window
      if (this.alive && w?.kind === 'handover' && w.n === n) this.set({ window: { ...w, methods, methodId: methods.kind === 'ready' && methods.value.some((m) => m.methodId === w.methodId) ? w.methodId : null } })
    }
    put({ kind: 'loading' })
    const out = await this.attempt(fetchHandoverMethods)
    put(out.kind === 'ok' ? { kind: 'ready', value: out.value } : { kind: 'failed' })
  }
  readonly pick = (patch: Partial<Pick<HandoverWindow, 'visitId' | 'methodId' | 'notPrintedChecked'>>): void => {
    const w = this.s.window
    if (w?.kind === 'handover' && w.phase === 'confirm') this.set({ window: { ...w, ...patch } })
  }
  /** 紙が出なかった：印刷の窓を、読み直して開き直す（新しい番号）。 */
  readonly printAgain = async (mayOpen: () => boolean): Promise<void> => {
    if (this.s.window?.kind !== 'handover' || this.s.window.phase !== 'confirm') return
    this.set({ window: null })
    await this.openWindow('print', mayOpen)
  }

  readonly handOver = async (): Promise<void> => {
    const w = this.s.window
    if (w?.kind !== 'handover' || (w.phase !== 'confirm' && w.phase !== 'retry') || handoverMissing(w).length > 0) return
    const body: HandoverBody =
      w.body ?? { requestId: w.requestId, ...this.targetOf(w.doc), versionId: w.version.versionId, methodId: w.methodId!, handoverEncounterId: w.visitId, ...this.demographics(w), ...(w.notPrinted === null ? {} : { notPrintedAcknowledged: true }) }
    this.set({ window: { ...w, phase: 'sending', alert: null, body } })
    const out = await this.attempt(() => recordHandover(w.doc.documentId, body))
    if (!this.landed(w.n, '交付の記録', w.doc)) return
    if (out.kind === 'ok') {
      this.set({ window: null })
      // 201 は、今この要求で記録した（渡してよいかも、サーバーが今確かめた）。200 は前に記録したもので、今も渡してよいとは限らない
      if (out.status === 201) {
        this.notify('done', `交付を記録しました（${formatTime(out.value.handedAt)}）。紙を患者に渡してください。`)
        return void this.reloadNow()
      }
      this.recorded = { handedAt: out.value.handedAt, documentId: w.doc.documentId, target: this.targetOf(w.doc), versionId: body.versionId, versionNumber: w.version.versionNumber, read: w.doc.read, name: w.patient.name, nameKana: w.patient.nameKana }
      return this.verifyRecorded()
    }
    const code = out.kind === 'problem' ? out.problem.type : ''
    if (code === MISMATCH) return this.mismatched()
    // 前の送信が届いたかが分からないまま断られた：記録していないとは言い切らない（HZ-592）
    if (w.unsure) return this.patch(w, code === '' ? { phase: 'retry', alert: C.HANDOVER_UNKNOWN } : { phase: 'stopped', alert: `${C.HANDOVER_UNCONFIRMED}文書の一覧で、渡した記録があるかを確かめてください。` })
    if (out.kind === 'unknown') return this.patch(w, { phase: 'retry', unsure: true, alert: C.HANDOVER_UNKNOWN })
    if (code === 'patient-demographics-changed') return this.refreshSeen(w, `${C.NOT_RECORDED}${C.NAME_CHANGED}`)
    if (C.blockCodes.includes(code)) return this.stop(w, code)
    if (code === 'document-source-unreadable') return this.patch(w, { phase: 'retry', alert: `${C.NOT_RECORDED}${C.HANDOVER_UNREAD}` })
    const again = { phase: 'confirm' as const, body: null, requestId: crypto.randomUUID() }
    if (code === 'version-not-printed') {
      const last = out.kind === 'problem' ? out.problem.body.lastPrintedVersionNumber : null
      const lastVersion = typeof last === 'number' ? last : null
      return this.patch(w, { ...again, notPrinted: { lastVersion }, notPrintedChecked: false, alert: `${C.NOT_RECORDED}${lastVersion === null ? 'この文書はまだ刷っていません。' : `最後に刷ったのは第${lastVersion}版です。`}` })
    }
    if (code === 'handover-encounter-required' || code === 'handover-encounter-invalid') {
      this.patch(w, { ...again, visitId: null, choosesVisit: true, alert: `${C.NOT_RECORDED}${C.VISIT_CHANGED}` })
      const list = await this.loadList()
      if (this.alive) this.patch(w, list !== null ? { visits: list.todayEncounters } : { phase: 'stopped', alert: `${C.NOT_RECORDED}本日の受付を読み込めませんでした。閉じて、もう一度開いてください。` })
      return
    }
    if (code === 'handover-method-unavailable') {
      this.patch(w, { ...again, methodId: null, alert: `${C.NOT_RECORDED}${C.METHOD_GONE}` })
      return this.loadMethods(w.n)
    }
    this.patch(w, { ...again, alert: `${C.NOT_RECORDED}${refusalText(out)}` })
  }

  /**
   * 交付は記録されている。手元の紙（記録した版）を今も渡してよいかを、読み直した文書と患者で決める（20.9 の「200 の後」）。
   * 待つ間も「渡さないで」を出し続ける。待つ間に別の文書・窓・患者へ移ったら、leaveRecorded が覚えを消すので、ここでは何も当てない。
   */
  readonly verifyRecorded = async (): Promise<void> => {
    const r = this.recorded
    if (r === null) return
    const what = `${documentName(r.read)}第${r.versionNumber}版の交付は記録されています`
    // 書き換えるのは自分の知らせだけ。フォーカスは、押したボタンが消えたときに知らせへ移し、結果が届いたときは奪わない
    const tell = (kind: CounterNotice['kind'], text: string, action: CounterNotice['action'], lost = true): void => {
      this.set({ notice: { kind, text: `${what}${text}`, action } })
      this.focusOn('notice', lost)
    }
    const at = `（${formatTime(r.handedAt)}）`
    tell('warning', `${at}。今も渡してよいかを確かめています。確かめるまで紙を渡さないでください。`, 'wait', false)
    void this.loadList()
    const seen = await this.readPair(r.documentId, r.target)
    if (!this.alive || this.recorded !== r) return
    if ('kind' in seen) {
      if (this.s.selected?.documentId === r.documentId) void this.loadShown()
      return tell('warning', '。渡してよいかを確かめられませんでした。確かめるまで紙を渡さないでください。', 'verify')
    }
    this.recorded = null
    const code = stopCode(seen, r.versionId)
    // 手元の紙と違う版に置き換わった：新しい版を選んだままにしない（窓を閉じたときと同じ）
    if (code === 'version-not-latest') this.set({ selected: null, shown: { kind: 'idle' }, acks: noAcks })
    else if (this.s.selected?.documentId === r.documentId) this.showDocument(seen.doc)
    if (code !== null) return tell('warning', `が、紙を渡さないでください。${this.whyNot(code, seen.doc)}${code === 'version-not-latest' ? '一覧から選び直してください。' : ''}`, null)
    if (seen.patient.name !== r.name || seen.patient.nameKana !== r.nameKana) return tell('warning', 'が、紙を渡さないでください。窓を開いた後に、患者の氏名が変わりました。', null)
    tell('done', `${at}。紙を患者に渡してください。`, null)
  }

  // ---- 訂正の開始・取消・破棄（20.10） ----

  readonly correct = async (): Promise<void> => {
    const w = this.s.window
    if (w?.kind !== 'correct' || (w.phase !== 'confirm' && w.phase !== 'retry')) return
    this.set({ window: { ...w, phase: 'sending', alert: null } })
    const out = await this.attempt(() => startCorrection(w.doc.documentId, { requestId: w.requestId, ...this.targetOf(w.doc), baseVersionId: w.version.versionId }))
    if (!this.landed(w.n, '訂正の開始', w.doc)) return
    if (out.kind === 'ok') return this.env?.onWrite(w.doc.documentId, w.doc.encounter.encounterId)
    this.simpleRefused(w, out, '訂正を始められたか分かりません。', '訂正を始めていません。', { 'open-correction-exists': 'この文書の訂正は、すでに始まっています。', ...changedElsewhere })
  }

  readonly cancel = async (reason: string): Promise<void> => {
    const w = this.s.window
    if (w?.kind !== 'cancel' || (w.phase !== 'confirm' && w.phase !== 'retry')) return
    this.set({ window: { ...w, phase: 'sending', alert: null } })
    const out = await this.attempt(() => cancelDocument(w.doc.documentId, { requestId: w.requestId, ...this.targetOf(w.doc), versionId: w.version.versionId, reason }))
    if (!this.landed(w.n, '取消', w.doc)) return
    if (out.kind === 'ok') return this.finished(`${w.doc.title}を取消にしました（${formatTime(new Date())}）。`)
    this.simpleRefused(w, out, '取消にできたか分かりません。', '取消は記録されていません。', { 'open-correction-exists': 'この文書は訂正中のため、取消にできません。', ...changedElsewhere })
  }

  /** ほかの医師の下書きを破棄する窓。中身は返らないので、一覧の行から作る。 */
  readonly openDiscard = async (row: DocumentRow, mayOpen: () => boolean): Promise<void> => {
    if (this.s.window !== null || this.s.opening !== null || row.draft === null) return
    const token = ++this.openToken
    this.clearNotice()
    this.set({ opening: 'discard' })
    const patient = await this.attempt(() => this.withReason((reason) => getPatient(this.patientId, reason as AccessReason | null)))
    if (!this.alive || token !== this.openToken) return
    this.set({ opening: null })
    if (patient.kind !== 'ok' || patient.value.patientId !== this.patientId) return this.notify('error', C.WINDOW_UNREAD)
    if (!mayOpen()) return
    this.set({ window: { kind: 'discard', n: ++this.windowCount, requestId: crypto.randomUUID(), alert: null, phase: 'confirm', unsure: false, row, draft: row.draft, patient: patient.value } })
  }
  readonly discard = async (reason: string): Promise<void> => {
    const w = this.s.window
    if (w?.kind !== 'discard' || (w.phase !== 'confirm' && w.phase !== 'retry')) return
    this.set({ window: { ...w, phase: 'sending', alert: null } })
    const { versionNumber, attemptNumber } = w.draft
    const out = await this.attempt(() => discardDocumentDraft(w.row.documentId, { ...this.targetOf(w.row), versionNumber, attemptNumber, requestId: w.requestId, reason }))
    if (!this.landed(w.n, '破棄', w.row)) return
    if (out.kind === 'ok') return this.finished(`${w.row.title}の下書きを破棄しました（${formatTime(new Date())}）。`)
    this.simpleRefused(w, out, '破棄できたか分かりません。', '破棄できませんでした。', { 'no-open-draft': 'この下書きは、すでに確定されたか破棄されています。' })
  }

  private finished(text: string): void {
    this.set({ window: null })
    this.notify('done', text)
    void this.reloadNow()
  }

  /** elsewhere：別の画面で先に変わっていた（窓を閉じ、読み直した一覧で見てもらう）。前の結果が分からないときは、していないと言い切らない。 */
  private simpleRefused(w: SimpleWindow | DiscardWindow, out: Exclude<Outcome<unknown>, { kind: 'ok' }>, unknown: string, refused: string, elsewhere: Readonly<Record<string, string>>): void {
    const code = out.kind === 'problem' ? out.problem.type : ''
    if (code === MISMATCH) return this.mismatched()
    if (out.kind === 'unknown' || (w.unsure && code === '')) return this.patch(w, { phase: 'retry', unsure: true, alert: `${unknown}もう一度押すと、同じ操作として確かめます。` })
    const gone = elsewhere[code]
    if (gone !== undefined) {
      this.set({ window: null })
      this.notify('warning', w.unsure ? `${gone}この画面の操作が届いていたか、別の画面で変わりました。一覧で確かめてください。` : `${gone}一覧で確かめてください。`)
      return void this.reloadNow()
    }
    this.patch(w, { phase: 'confirm', requestId: crypto.randomUUID(), unsure: false, alert: `${w.unsure ? unknown : refused}${refusalText(out)}` })
  }

  // ---- 知らせの確かめ（20.10） ----

  readonly checkNotice = (key: string, on: boolean): void => {
    const { acks } = this.s
    if (acks.phase !== 'idle') return
    const checks = new Set(acks.checks)
    if (on) checks.add(key)
    else checks.delete(key)
    this.set({ acks: { ...acks, checks } })
  }
  readonly acknowledge = async (): Promise<void> => {
    const { shown, acks, selected } = this.s
    if (shown.kind !== 'ok' || shown.doc.current === null || acks.phase === 'sending' || selected === null) return
    const { doc } = shown
    const { notices, versionId } = shown.doc.current
    if (acks.body === null && (notices.length === 0 || notices.some((n) => !acks.checks.has(noticeKey(n))))) return
    const acknowledged: readonly Acknowledged[] = notices.map((n) => ({ fieldKey: n.fieldKey, kind: n.kind, observedId: n.observedId }))
    const body: AcknowledgeBody = acks.body ?? { requestId: crypto.randomUUID(), ...this.targetOf(doc), versionId, acknowledged }
    this.set({ acks: { ...acks, phase: 'sending', body, alert: null } })
    const out = await this.attempt(() => acknowledgeNotices(doc.documentId, body))
    if (!this.alive || this.s.selected !== selected) return this.dropped('知らせの確かめ', doc.read)
    const code = out.kind === 'problem' ? out.problem.type : ''
    if (out.kind === 'ok') {
      this.set({ acks: noAcks })
      this.notify('done', `知らせを確かめたことを記録しました（${formatTime(new Date())}）。`)
      return void this.reloadNow()
    }
    if (code === MISMATCH) return this.mismatched()
    if (out.kind === 'unknown' || (acks.body !== null && code === '')) return this.failAcks({ checks: acks.checks, phase: 'unknown', body, alert: '記録できたか分かりません。もう一度押すと、同じ操作として確かめます。' })
    const changed = code === 'document-notices-changed'
    this.failAcks({ ...noAcks, alert: changed ? C.NOTICES_CHANGED : `記録していません。${refusalText(out)}` })
    if (!changed && !C.blockCodes.includes(code)) return
    const { alert } = this.s.acks
    await this.reloadNow()
    if (this.alive && this.s.selected === selected) this.set({ acks: { ...noAcks, alert } })
  }
  private failAcks(acks: AckState): void {
    this.set({ acks })
    this.focusOn('acks', true)
  }

  readonly closeNotice = (): void => {
    this.set({ notice: null })
    this.focusOn('title')
  }
}

const changedElsewhere: Readonly<Record<string, string>> = {
  'document-cancelled': 'この文書は、すでに取消されています。',
  'version-not-latest': 'この文書は、新しい版に置き換わっています。',
}

/** 版 versionId の紙を、今も渡してよいか。渡せないなら理由の符号（空の符号は、理由が分からない）、渡せるなら null。 */
function stopCode({ doc, version }: Seen, versionId: string): string | null {
  if (C.isCancelled(doc)) return 'document-cancelled'
  if (version.versionId !== versionId) return 'version-not-latest'
  return version.handoutBlock ?? (doc.paper === null ? '' : null)
}

/** 交付を記録できない理由（足りない選び・チェック）。 */
export function handoverMissing(w: HandoverWindow): string[] {
  const missing: string[] = []
  if (w.version.nameChanged && !w.nameChecked) missing.push('氏名の確かめ')
  if (w.notPrinted !== null && !w.notPrintedChecked) missing.push('手元の紙の版の確かめ')
  if (w.visits.length > 0 && w.visitId === null) missing.push('渡す受付')
  if (w.methodId === null) missing.push('渡し方')
  return missing
}
