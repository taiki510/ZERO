// 会計連携（B）と処方箋（PS。印刷の後の窓も）に出す、渡し忘れの1行（docs/specs/documents.md 20.6 の2）。
// 数はサーバーの件数だけを使い、読んだ時刻を添える。0件と「読めない」を混ぜない（HZ-599）。
import { useRef } from 'react'
import { Button, formatTime, Notice } from '../ui'
import { useCounts, type CountsBoard } from './documentCounts'
import styles from './documents.module.css'

/** 文書の件数を読める職種の画面だけに渡す。 */
export type DocumentCountsUse = { readonly counts: CountsBoard; readonly onOpen: () => void }

export function DocumentCountsLine({ use }: { use: DocumentCountsUse }) {
  const state = useCounts(use.counts)
  const line = useRef<HTMLDivElement>(null)
  const content = () => {
    if (state === null || state.kind === 'loading') return <p className={styles.sub}>渡す文書：読み込んでいます…</p>
    if (state.kind !== 'ok')
      return (
        <Notice kind="warning">
          渡す文書：読み込めませんでした。ないとは限りません。{' '}
          {state.kind === 'reason' ? (
            // 開く理由を求められた後は、件数の口を呼び直さない（拒否の記録を積もらせない）。理由は文書を開いたときに聞く
            <Button onClick={use.onOpen}>文書を開く</Button>
          ) : (
            <Button
              onClick={() => {
                line.current?.focus() // 押すと消えるので、先にこの行へ移す（UI-7-6）
                void use.counts.load()
              }}
            >
              読み直す
            </Button>
          )}
        </Notice>
      )
    const { undelivered, undeliveredPreviousEncounters: before, inProgress, needsAttention } = state.counts
    const parts = [
      undelivered === 0 ? null : `渡していない文書が${undelivered}件あります${before === 0 ? '' : `（うち前の受付 ${before}件）`}。`,
      inProgress === 0 ? null : `書いている途中の文書が${inProgress}件あります。`,
      needsAttention === null ? '対応が要る文書があるかを確かめられません。' : needsAttention === undefined || needsAttention === 0 ? null : `対応が要る文書が${needsAttention}件あります。`,
    ].filter((t) => t !== null)
    if (parts.length === 0) return <p className={styles.sub}>渡す文書：ありません（{formatTime(state.at)} 時点）</p>
    return (
      <Notice kind="warning">
        この患者に、{parts.join('')}（{formatTime(state.at)} 時点） <Button onClick={use.onOpen}>文書を開く</Button>
      </Notice>
    )
  }
  return (
    <div ref={line} tabIndex={-1} className={styles.countsLine}>
      {content()}
    </div>
  )
}
