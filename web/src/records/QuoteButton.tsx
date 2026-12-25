// 参照の面の値の行に置く［O欄に引用］（#535。docs/specs/record-quotations.md 14.3・14.8）。予診の行と検査結果の項目の行が使う。
import { useContext, useEffect } from 'react'
import { Button } from '../ui'
import { QuoteContext } from './quotationContext'
import { valueText, type QuotedValue } from './quotations'
import styles from './quotations.module.css'

/** 値の行の［O欄に引用］。sourceIds は表示している値の ID（血圧は2つ）で、候補にあるものだけを引用に使う（QS-3）。 */
export function QuoteButton({ sourceIds, collectedOn, canReread = false }: { sourceIds: readonly string[]; collectedOn?: string; canReread?: boolean }) {
  const context = useContext(QuoteContext)
  const candidates = context?.candidates
  const lab = collectedOn !== undefined
  const data = candidates?.kind === 'ok' ? candidates.data : null
  const items: readonly QuotedValue[] | null = data === null ? null : lab ? data.labs : data.preinterviews
  const found = items === null ? [] : sourceIds.flatMap((id) => items.find((c) => c.sourceId === id) ?? [])
  const missing = items !== null && found.length !== sourceIds.length
  const truncated = data !== null && (lab ? data.labTruncated : data.preinterviewTruncated)
  const loadLabDay = context?.loadLabDay
  useEffect(() => {
    if (missing && truncated && collectedOn !== undefined) loadLabDay?.(collectedOn)
  }, [missing, truncated, collectedOn, loadLabDay])

  if (context === null || items === null) return null
  const text = found.length > 0 ? valueText(found) : ''
  const has = (ids: readonly string[]) => sourceIds.every((id) => ids.includes(id))
  const add = context.adds.find((a) => has(a.values.map((v) => v.sourceId)))
  if (add !== undefined) return <QuoteAction label={add.state === 'sending' ? '引用しています…' : '保存していない引用'} text={text} off />
  if (has(context.quotations.map((q) => q.sourceId).filter((id) => !context.removes.includes(id)))) return <QuoteAction label="引用済み" text={text} off />
  if (missing)
    return (
      <span className={styles.cannot}>
        {truncated ? '引用できません（候補の上限の外）' : '引用できません（今の値でありません。［読み直す］を押してください）'}
        {!truncated && canReread && <Button onClick={context.reread}>読み直す</Button>}
      </span>
    )
  return <QuoteAction label="O欄に引用" text={text} off={context.full || context.paused} onClick={() => context.quote(found)} />
}

/** 押せないときも disabled にせず aria-disabled にする：押した後にフォーカスをボタンに残し、Tab で次の値へ進めるため（14.3 の4、K-04）。 */
function QuoteAction({ label, text, off, onClick }: { label: string; text: string; off: boolean; onClick?: () => void }) {
  return (
    <Button className={off ? styles.offButton : styles.quoteButton} aria-disabled={off || undefined} aria-label={text === '' ? label : `${label}　${text}`} onClick={off ? undefined : onClick}>
      {label}
    </Button>
  )
}
