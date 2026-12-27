// 診察画面（X）が持つ文書の件数・直前の交付・この患者の一覧（docs/specs/documents.md 26.1）。
// 件数は画面を開いたときに1回、一覧は「文書」のタブを選んだときに1回だけ読む（一覧は閲覧の記録が残る。HZ-600）。0件と読めないを混ぜない（HZ-599）。
import { useCallback, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { fetchDocumentCounts, fetchDocuments, type DocumentCounts, type DocumentList } from './api'
import type { LateWrite } from './draftSession'

/** 診察画面に渡す、文書の使い方（書く権限 document.write.view があるときだけ渡す）。 */
export type DocumentsUse = {
  /** 文書を書く画面から戻ってきた（「文書」のタブを開いて始める）。notice は、確定・破棄の完了の知らせ。 */
  readonly back: { readonly notice: string | null } | null
  /** 戻ってきたことを受け取った（次に開いたときに当て直さない）。 */
  readonly onArrived: () => void
  /** 文書を書く画面を開く。 */
  readonly onOpen: (documentId: string) => void
  /** 作成の応答が、画面を離れた後に届いた。 */
  readonly onLate: (late: LateWrite | null) => void
  readonly onUnauthorized: () => void
  /** 403 を受けた。まずセッションを問い直す（UI-6-6）。開く理由の求めでは呼ばない。 */
  readonly onForbidden: () => void
}

export type CountsState = { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'reason' } | { readonly kind: 'ok'; readonly counts: DocumentCounts }
export type ListState = { readonly kind: 'idle' } | { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'ok'; readonly list: DocumentList }

export type ExamDocuments = {
  readonly counts: CountsState
  readonly list: ListState
  readonly reloadCounts: () => void
  /** 「文書」のタブを選んだ（この画面で1回だけ読む）。 */
  readonly openList: () => void
  readonly reloadList: () => void
}

export function useExamDocuments(patientId: string, accessReason: string | null, askReason: (() => Promise<string | null>) | undefined, use: DocumentsUse | undefined): ExamDocuments {
  const enabled = use !== undefined
  const [startsOpen] = useState(use !== undefined && use.back !== null)
  const [counts, setCounts] = useState<CountsState>({ kind: 'loading' })
  const [list, setList] = useState<ListState>({ kind: 'idle' })
  const alive = useRef(false)
  const reason = useRef(accessReason)
  const begun = useRef(false)
  const listed = useRef(false)
  /** 後から始めた読みだけを当てる（件数と一覧で共通。遅れて届いた古い数で、新しい数を戻さない）。 */
  const round = useRef(0)
  const latest = useRef({ askReason, use })
  useEffect(() => {
    latest.current = { askReason, use }
  })

  /** 401・403 を枠に知らせる（画面が残っているときだけ）。 */
  const noteRefused = useCallback((e: unknown) => {
    if (!alive.current) return
    if (e instanceof UnauthorizedError) latest.current.use?.onUnauthorized()
    else if (e instanceof ForbiddenError && !e.reasonRequired) latest.current.use?.onForbidden()
  }, [])

  const loadCounts = useCallback(async () => {
    const mine = ++round.current
    let next: CountsState = { kind: 'failed' }
    try {
      const r = await fetchDocumentCounts(patientId, reason.current)
      if (r.ok && r.value.patientId === patientId) next = { kind: 'ok', counts: r.value.counts }
    } catch (e) {
      if (e instanceof ForbiddenError && e.reasonRequired) next = { kind: 'reason' }
      noteRefused(e)
    }
    if (alive.current && mine === round.current) setCounts(next)
  }, [patientId, noteRefused])

  const loadList = useCallback(async () => {
    const mine = ++round.current
    setList({ kind: 'loading' })
    let read: DocumentList | null = null
    const readWith = async (r: string | null) => {
      const answer = await fetchDocuments(patientId, r)
      read = answer.ok && answer.value.patientId === patientId ? answer.value : null
    }
    try {
      await readWith(reason.current)
    } catch (e) {
      noteRefused(e)
      if (e instanceof ForbiddenError && e.reasonRequired && alive.current) {
        const chosen = (await latest.current.askReason?.()) ?? null
        if (chosen !== null && alive.current) {
          reason.current = chosen
          await readWith(chosen).catch(noteRefused)
        }
      }
    }
    if (!alive.current || mine !== round.current) return
    const value = read as DocumentList | null
    if (value === null) {
      setList({ kind: 'failed' })
      // 件数は、読めたものを残す。まだ読めていなければ「読めない」にする（0件に見せない）
      setCounts((c) => (c.kind === 'loading' ? { kind: 'failed' } : c))
      return
    }
    setList({ kind: 'ok', list: value })
    setCounts({ kind: 'ok', counts: value.counts })
  }, [patientId, noteRefused])

  const openList = useCallback(() => {
    if (!enabled || listed.current) return
    listed.current = true
    void loadList()
  }, [enabled, loadList])

  useEffect(() => {
    alive.current = true
    if (enabled && !begun.current) {
      begun.current = true
      if (startsOpen) openList()
      else void loadCounts()
    }
    return () => {
      alive.current = false
    }
  }, [enabled, startsOpen, openList, loadCounts])

  return {
    counts,
    list,
    // 理由を求められた後は、自動で読み直さない（26.1）
    reloadCounts: () => {
      if (enabled && counts.kind !== 'reason') void loadCounts()
    },
    openList,
    reloadList: () => void loadList(),
  }
}

/** この受付の、書いている途中の文書の数。読めない・読んでいる間は null。 */
export const draftsHere = (counts: CountsState, encounterId: string): number | null => (counts.kind !== 'ok' ? null : (counts.counts.draftsByEncounter.find((d) => d.encounterId === encounterId)?.drafts ?? 0))

export function documentsTabText(counts: CountsState, encounterId: string): string {
  if (counts.kind === 'loading') return '文書（読み込み中）'
  const n = draftsHere(counts, encounterId)
  return n === null ? '文書（読めません）' : n === 0 ? '文書' : `文書（下書き ${n}）`
}

/** 確定の帯の文。0件・読み込み中は出さない。 */
export function documentsBarText(counts: CountsState, encounterId: string): string | null {
  if (counts.kind === 'loading') return null
  const n = draftsHere(counts, encounterId)
  return n === null ? '文書の下書き：読めません' : n === 0 ? null : `文書の下書き：${n}件（この確定には入りません）`
}

/** 記録を確定した後の知らせ。0件なら出さない。 */
export function documentsAfterFinalize(counts: CountsState, encounterId: string): string | null {
  if (counts.kind === 'loading') return null
  const n = draftsHere(counts, encounterId)
  return n === null ? '書いている途中の文書があるかを読み込めませんでした。文書の面で確かめてください。' : n === 0 ? null : `この受付に、書いている途中の文書が${n}件あります。`
}
