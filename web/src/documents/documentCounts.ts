// 患者を開いた回ごとに1つ持つ、文書の件数の保管役（docs/specs/documents.md 20.6・26.1）。
// 左の列・診察画面・会計連携・処方箋・文書の画面（DO）が、同じ数と同じ「読めない」を見る。0件と読めないを混ぜない（HZ-599）。
import { useSyncExternalStore } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { fetchDocumentCounts, type DocumentCounts } from './api'

export type CountsState =
  | { readonly kind: 'loading' }
  | { readonly kind: 'failed' }
  /** 開く理由を求められた。この開いた回では自動で読み直さない（呼ぶたびに拒否の記録が残る。20.6 の5）。 */
  | { readonly kind: 'reason' }
  | { readonly kind: 'ok'; readonly counts: DocumentCounts; readonly at: Date }

export type CountsEnv = { readonly onUnauthorized: () => void; /** 403 を受けた。まずセッションを問い直す（UI-6-6）。 */ readonly onForbidden: () => void }

export class CountsBoard {
  private s: CountsState = { kind: 'loading' }
  private readonly listeners = new Set<() => void>()
  private env: CountsEnv | null = null
  private begun = 0
  private applied = 0
  private reason: string | null
  readonly patientId: string
  readonly physician: boolean

  constructor(patientId: string, accessReason: string | null, physician: boolean) {
    this.patientId = patientId
    this.reason = accessReason
    this.physician = physician
  }

  readonly subscribe = (f: () => void): (() => void) => {
    this.listeners.add(f)
    return () => this.listeners.delete(f)
  }
  readonly get = (): CountsState => this.s
  /** 画面がつながっている間だけ、401・403 を枠に知らせる。 */
  readonly connect = (env: CountsEnv | null): void => {
    this.env = env
  }

  /** 読みを始めた順の番号。一覧の応答の件数も、この番号で当てる。 */
  readonly begin = (): number => ++this.begun
  /**
   * 読んだ結果を当てる。読めた数は、最後に当てた数より後に始めた読みのものだけ、読めなかったことは、最後に始めた読みのものだけを当てる
   * （遅れて届いた古い数で新しい数を戻さず、後から始めた読みがあるうちに「読めない」にもしない）。
   */
  readonly settle = (n: number, next: { readonly counts: DocumentCounts } | 'failed' | 'reason'): void => {
    if (typeof next === 'object') {
      if (n < this.applied) return
      this.applied = n
      return this.set({ kind: 'ok', counts: next.counts, at: new Date() })
    }
    if (n === this.begun) this.set({ kind: next })
  }
  /** 職員が選んだ開く理由（以後の読みに付ける）。 */
  readonly useReason = (reason: string): void => {
    this.reason = reason
  }

  private set(s: CountsState): void {
    this.s = s
    for (const f of this.listeners) f()
  }

  /** この開いた回で、まだ1度も読み始めていない。 */
  readonly untouched = (): boolean => this.begun === 0

  readonly load = async (): Promise<void> => {
    if (this.s.kind === 'reason') return
    const n = this.begin()
    if (this.s.kind !== 'ok') this.set({ kind: 'loading' })
    try {
      const r = await fetchDocumentCounts(this.patientId, this.reason, this.physician)
      this.settle(n, r.ok && r.value.patientId === this.patientId ? { counts: r.value.counts } : 'failed')
    } catch (e) {
      const asked = e instanceof ForbiddenError && e.reasonRequired
      if (e instanceof UnauthorizedError) this.env?.onUnauthorized()
      else if (e instanceof ForbiddenError && !asked) this.env?.onForbidden()
      this.settle(n, asked ? 'reason' : 'failed')
    }
  }
}

const nothing = () => () => {}
const none = () => null
/** 件数を読めない職種・患者を開いていないときは null。 */
export const useCounts = (board: CountsBoard | null): CountsState | null => useSyncExternalStore<CountsState | null>(board?.subscribe ?? nothing, board?.get ?? none)

const joined = (c: DocumentCounts): string =>
  [
    c.needsAttention === null ? '対応が要る：確かめられません' : c.needsAttention === undefined || c.needsAttention === 0 ? null : `対応が要る ${c.needsAttention}`,
    c.undelivered === 0 ? null : `未交付 ${c.undelivered}`,
    c.inProgress === 0 ? null : `下書き ${c.inProgress}`,
  ]
    .filter((t) => t !== null)
    .join('・')

export const COUNTS_UNREAD = '件数を読み込めません'
/** 件数の文（なければ空）。左の列と、文書の画面の見出しで同じ（20.6 の1）。 */
export const countsText = (s: CountsState): string => (s.kind === 'ok' ? joined(s.counts) : s.kind === 'loading' ? '読み込み中' : COUNTS_UNREAD)

export function documentsNavText(s: CountsState | null): string {
  const text = s === null ? '' : countsText(s)
  return text === '' ? '文書' : `文書（${text}）`
}
