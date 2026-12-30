// 文書の写しの窓の保管役（docs/specs/documents.md 20.8・20.10・20.13・30節）。文書の一覧と窓口（counterSession.ts）に、写しの窓だけを足す。
// 窓に出すのは、版の読み1回の中身（欄の印と copyPaper）だけ。届いた紙は、印刷の画面に渡す前に copyPaper と照らし、見せていない印の載った紙は刷らない（HZ-588）。
import { getPatient, type AccessReason, type PatientDetail } from '../patients/api'
import { purposeText, type PrintPurpose } from '../records/recordPrintApi'
import { formatTime } from '../ui'
import type { FieldSource, Target } from './api'
import { fetchCopyVersion, fieldSources, printCopy, type CopyBody, type CopyVersion, type CounterDocument, type IssuedCopy } from './counterApi'
import { comparePaper, markChanges } from './copyPaper'
import { CounterSession, MISMATCH, PAIR_TRIES } from './counterSession'
import * as C from './counterText'
import { refusalText, type Outcome } from './sessionBase'

/** 知らせ。strong は、変わった印（太字で出す）。 */
export type CopyAlert = { readonly text: string; readonly strong?: string; readonly after?: string }

export type CopyWindow = {
  readonly kind: 'copy'
  readonly n: number
  readonly requestId: string
  readonly doc: CounterDocument
  readonly versionId: string
  readonly versionNumber: number
  readonly patient: PatientDetail
  /** 窓に出している版。読み直している間と、読めなかった後は null（前の中身を出さない）。 */
  readonly seen: CopyVersion | null
  /** retry：結果が分からない（同じ本文でだけ送り直せる）。reading：断られた後の読み直し。other：この窓の紙でないものが届いた。 */
  readonly phase: 'confirm' | 'sending' | 'retry' | 'reading' | 'unread' | 'other' | 'printing'
  readonly unsure: boolean
  readonly purpose: PrintPurpose | null
  /** 別の患者の値が載ることを確かめた、差し込みの行。 */
  readonly checks: ReadonlySet<string>
  readonly body: CopyBody | null
  readonly issued: IssuedCopy | null
  readonly alert: CopyAlert | null
  /** 1回でも送った（閉じたら読み直す）。 */
  readonly touched: boolean
  /** 押せる形に戻った回数。続けての押しを受けない守りを、ここから数え直す（UI-5-6）。 */
  readonly turn: number
}

/** 確かめが要る、別の患者の値だった差し込みの行。 */
export const unlinkedOf = (seen: CopyVersion): readonly FieldSource[] => seen.content.fields.flatMap(fieldSources).filter((s) => s.state === 'unlinked')

/** 刷れない版。読めない元があれば、未確認かどうかも言い切れないので先に見る。 */
export function copyBlock(seen: CopyVersion): 'unreadable' | 'unreviewed' | null {
  const all = seen.content.fields.flatMap(fieldSources)
  return all.some((s) => s.state === 'unknown') ? 'unreadable' : all.some((s) => s.linkReviewMissing) ? 'unreviewed' : null
}

export function copyMissing(w: CopyWindow): string[] {
  const missing: string[] = []
  if (w.purpose === null) missing.push('目的を選んでいません')
  if (w.seen !== null && unlinkedOf(w.seen).some((s) => !w.checks.has(s.sourceRowId ?? ''))) missing.push('別の患者の値が載ることを確かめていません')
  return missing
}

const canSend = (w: CopyWindow): boolean => w.phase === 'retry' || (w.phase === 'confirm' && w.seen !== null && copyBlock(w.seen) === null && copyMissing(w).length === 0)

type Read = { readonly seen: CopyVersion; readonly patient: PatientDetail }

export class CopySession extends CounterSession {
  /** 版と患者を読む。頼んだ患者・文書・版の応答でなければ、読めなかったことにする（20.13 の4）。 */
  private async readCopy(documentId: string, versionId: string, target: Target): Promise<Read | Exclude<Outcome<never>, { kind: 'ok' }>> {
    for (let i = 0; i < PAIR_TRIES; i++) {
      const [version, patient] = await Promise.all([
        this.attempt(() => this.withReason((reason) => fetchCopyVersion(documentId, versionId, target, reason))),
        this.attempt(() => this.withReason((reason) => getPatient(this.patientId, reason as AccessReason | null))),
      ])
      if (version.kind !== 'ok') return version
      if (patient.kind !== 'ok') return patient
      const seen = version.value
      if (!this.alive || patient.value.patientId !== target.patientId || seen.documentId !== documentId || seen.patientId !== target.patientId || seen.version.versionId !== versionId) return { kind: 'unknown' }
      if (unlinkedOf(seen).some((s) => s.sourceRowId === null)) return { kind: 'unknown' } // 確かめた印を送れない
      if (seen.version.currentDemographicsVersionId === patient.value.currentVersionId) return { seen, patient: patient.value }
    }
    return { kind: 'unknown' }
  }

  /** 写しの窓を開く。versionId が null なら今の版（取消した文書なら最後の版）。古い版は、右の面の「前の版」の行から。 */
  readonly openCopy = async (versionId: string | null, mayOpen: () => boolean): Promise<void> => {
    const { shown, opening, window } = this.s
    const id = versionId ?? (shown.kind === 'ok' ? shown.doc.current?.versionId : undefined)
    if (shown.kind !== 'ok' || id === undefined || opening !== null || window !== null) return
    const { doc } = shown
    const token = ++this.openToken
    this.clearNotice()
    this.set({ opening: 'copy', openingCopyOf: id })
    const read = await this.readCopy(doc.documentId, id, this.targetOf(doc))
    if (!this.alive || token !== this.openToken) return
    this.set({ opening: null, openingCopyOf: null })
    if ('kind' in read) {
      if (read.kind === 'problem' && read.problem.type === MISMATCH) return this.mismatched()
      return this.notify('error', C.COPY_WINDOW_UNREAD)
    }
    if (!mayOpen()) return
    this.set({
      window: {
        ...read, kind: 'copy', n: ++this.windowCount, requestId: crypto.randomUUID(), doc, versionId: id, versionNumber: read.seen.version.versionNumber,
        phase: 'confirm', unsure: false, purpose: null, checks: new Set(), body: null, issued: null, alert: null, touched: false, turn: 0,
      },
    })
  }

  private get copy(): CopyWindow | null {
    return this.s.window?.kind === 'copy' ? this.s.window : null
  }
  readonly pickPurpose = (purpose: PrintPurpose): void => {
    const w = this.copy
    if (w?.phase === 'confirm') this.patch(w, { purpose })
  }
  readonly checkSource = (sourceRowId: string, on: boolean): void => {
    const w = this.copy
    if (w?.phase !== 'confirm') return
    const checks = new Set(w.checks)
    if (on) checks.add(sourceRowId)
    else checks.delete(sourceRowId)
    this.patch(w, { checks })
  }

  readonly printCopy = async (): Promise<void> => {
    const w = this.copy
    if (w === null || w.seen === null || !canSend(w)) return
    const { seen } = w
    const body: CopyBody =
      w.body ?? {
        requestId: w.requestId, ...this.targetOf(w.doc), versionId: w.versionId, printKind: 'copy', purpose: w.purpose!, acknowledgedUnlinkedSourceIds: unlinkedOf(seen).map((s) => s.sourceRowId!),
        ...(this.reason === null ? {} : { accessReason: this.reason }),
      }
    this.patch(w, { phase: 'sending', alert: null, body, touched: true })
    const out = await this.attempt(() => this.withReason((reason) => printCopy(w.doc.documentId, reason === null ? body : { ...body, accessReason: reason })))
    if (!this.alive || this.s.window?.n !== w.n) return this.dropped('写しの印刷', w.doc.read, w.versionNumber)
    if (out.kind === 'ok') {
      const same = comparePaper(seen.paper, out.value, w.doc.documentId)
      if (same === 'same') return this.patch(w, { phase: 'printing', issued: out.value })
      if (same === 'other') return this.patch(w, { phase: 'other' })
      const changes = markChanges(seen.paper, out.value, seen.content)
      return this.reread(w, { text: C.MARKS_CHANGED, ...(changes === null ? { after: C.MARKS_CHANGED_SOMEHOW } : { strong: `変わった印：${changes}`, after: C.CHECK_AND_PRINT }) }, { text: C.MARKS_CHANGED, ...(changes === null ? {} : { strong: `変わった印：${changes}` }) })
    }
    const code = out.kind === 'problem' ? out.problem.type : ''
    // 前に送った印刷の記録が残っているかは、この後の答えからは分からない
    const before = w.unsure ? C.EARLIER_COPY : ''
    if (code === MISMATCH) return this.mismatched(`${C.COPY_MISMATCH}${before}`)
    if (code === 'copy-unlinked-unacknowledged' || code === 'print-content-changed') return this.reread(w, { text: `${C.COPY_CHANGED}${before}` })
    if (code === 'lab-result-unreviewed') return this.reread(w, { text: `${C.COPY_CHANGED}${before}` }, w.unsure ? { text: before } : null)
    if (code === 'document-source-unreadable') return this.reread(w, { text: `${C.COPY_SOURCE_UNREAD}少し待って、もう一度試してください。${before}` }, w.unsure ? { text: before } : null)
    if (out.kind === 'unknown' || w.unsure) return this.patch(w, { phase: 'retry', unsure: true, alert: { text: C.PRINT_UNKNOWN } })
    this.patch(w, { phase: 'confirm', body: null, requestId: crypto.randomUUID(), turn: w.turn + 1, alert: { text: `写しを印刷できませんでした。紙は出ていません。${refusalText(out)}` } })
  }

  /**
   * 刷らずに、版と患者を読み直して確かめ直してもらう（409・503・印の変化）。目的は残し、チェックと送った本文は捨てる（同じ番号で別の内容を送らない）。
   * blocked：読み直した版が刷れないとき（窓が理由を出す）に、代わりに出す知らせ。
   */
  private async reread(w: CopyWindow, alert: CopyAlert | null, blocked: CopyAlert | null = alert): Promise<void> {
    this.patch(w, { phase: 'reading', seen: null, body: null, issued: null, checks: new Set(), unsure: false, alert })
    const read = await this.readCopy(w.doc.documentId, w.versionId, this.targetOf(w.doc))
    const now = this.copy
    if (!this.alive || now?.n !== w.n) return
    if ('kind' in read) {
      if (read.kind === 'problem' && read.problem.type === MISMATCH) return this.mismatched(C.COPY_MISMATCH)
      return this.patch(now, { phase: 'unread' })
    }
    this.patch(now, { ...read, phase: 'confirm', requestId: crypto.randomUUID(), turn: now.turn + 1, alert: copyBlock(read.seen) === null ? alert : blocked })
  }
  /** 読めなかった後の［読み直す］。刷らなかった理由の知らせは残す。 */
  readonly rereadCopy = (): void => {
    const w = this.copy
    if (w?.phase === 'unread') void this.reread(w, w.alert)
  }

  /** 印刷の画面が閉じた。写しは渡す文書の交付に数えないので、窓を閉じて終わる（交付の窓へ進まない）。 */
  readonly copyPrinted = (): void => {
    const w = this.copy
    if (w?.phase !== 'printing' || w.issued === null || w.seen === null) return
    const now = w.issued.pages[0]!.copyText
    const changed = now !== w.seen.paper.pages[0]!.copyText
    this.set({ window: null })
    this.notify(
      changed ? 'warning' : 'done',
      `${w.doc.title} 第${w.versionNumber}版の写しの印刷を記録し（目的：${purposeText(w.body!.purpose)}）、印刷の画面を開きました（${formatTime(w.issued.printedAt)}）。${C.COPY_PRINTED}${changed ? `刷る間に、版の状態が変わりました。紙には「${now}」と出ています。この版を渡してよいか確かめてください。` : ''}`,
    )
    void this.reloadNow()
  }
}
