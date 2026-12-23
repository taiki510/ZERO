// 候補の一覧（入力つきの一覧。薬・病名・検査の候補。visual-design.md 5.2節の入力欄と 5.5節の行の形を当てる。#664）。
// キーボード：↓↑ で候補を移り、Enter で選ぶ。日本語の変換を確定する Enter では選ばない（UI-7-8）。Esc で一覧を閉じる。
// 候補がない・読み込み中・読み込めないを、それぞれ別の文で出す（UI-6-10）。
import { useId, useState, type ReactNode, type Ref } from 'react'
import styles from './Candidates.module.css'

export type CandidatesStatus = 'idle' | 'loading' | 'failed' | 'ready'

type Props<T> = {
  /** 欄の名前（ラベル）。 */
  label: string
  /** 入れる前から出す条件（「2文字以上で探します」）。 */
  hint?: string
  value: string
  onChange: (value: string) => void
  /** idle：一覧を出さない。loading：読み込み中の文。failed：読み込めなかった文。ready：候補（items）を出す。 */
  status: CandidatesStatus
  items: readonly T[]
  itemKey: (item: T) => string
  renderItem: (item: T) => ReactNode
  onPick: (item: T) => void
  /** 候補がないときの文（何で探したか・今の一覧を添える。UI-6-10）。 */
  emptyText: string
  loadingText: string
  failedText: string
  /** 欄の要素（窓の最初のフォーカスを置くときなど）。 */
  inputRef?: Ref<HTMLInputElement>
  /** 一覧を閉じない：Esc を欄で受けず、外（窓）に渡す（窓の中の候補の一覧。#547）。 */
  keepOpen?: boolean
  /** 選べない（欄を押せなくし、候補を押しても選ばない）。 */
  disabled?: boolean
}

export function Candidates<T>({ label, hint, value, onChange, status, items, itemKey, renderItem, onPick, emptyText, loadingText, failedText, inputRef, keepOpen = false, disabled = false }: Props<T>) {
  const id = useId()
  const listId = `${id}-list`
  const hintId = `${id}-hint`
  const [active, setActive] = useState(0)
  // Esc で閉じた後は、入力が変わるまで一覧を出さない。
  const [closedFor, setClosedFor] = useState<string | null>(null)
  // 候補が入れ替わったら、先頭から選び直す（前の一覧の位置で別の候補を選ばない）。
  // 入れ替わりは、候補のキーの並びで見る。呼ぶ側が描くたびに新しい配列を渡しても（items={data.filter(…)}）、
  // 中身が同じなら選んでいる候補を保つ（親の描き直しで先頭に戻り、Enter で別の候補を選ぶことがないように）。
  const itemsKey = JSON.stringify(items.map(itemKey))
  const [seenKey, setSeenKey] = useState(itemsKey)
  if (seenKey !== itemsKey) {
    setSeenKey(itemsKey)
    setActive(0)
  }
  const open = status !== 'idle' && closedFor !== value
  const choosable = !disabled && open && status === 'ready' && items.length > 0
  const current = choosable ? Math.min(active, items.length - 1) : -1
  const optionId = (i: number) => `${id}-opt-${i}`
  return (
    <div className={styles.field}>
      <label htmlFor={id} className={styles.label}>
        {label}
      </label>
      <input
        id={id}
        ref={inputRef}
        disabled={disabled}
        role="combobox"
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={current >= 0 ? optionId(current) : undefined}
        aria-describedby={hint !== undefined ? hintId : undefined}
        className={styles.input}
        value={value}
        onChange={(e) => {
          setClosedFor(null)
          onChange(e.target.value)
        }}
        onKeyDown={(e) => {
          if (e.key === 'Escape' && open && !keepOpen) {
            e.preventDefault()
            e.stopPropagation()
            setClosedFor(value)
            return
          }
          if (!choosable) return
          if (e.key === 'ArrowDown') {
            e.preventDefault()
            setActive(Math.min(current + 1, items.length - 1))
          } else if (e.key === 'ArrowUp') {
            e.preventDefault()
            setActive(Math.max(current - 1, 0))
          } else if (e.key === 'Enter' && !e.nativeEvent.isComposing && e.keyCode !== 229) {
            const item = items[current]
            if (item === undefined) return
            e.preventDefault()
            onPick(item)
          }
        }}
      />
      {hint !== undefined && (
        <span id={hintId} className={styles.hint}>
          {hint}
        </span>
      )}
      {open && (
        <ul id={listId} role="listbox" aria-label={`${label}の候補`} className={styles.list}>
          {status === 'loading' && <li className={styles.message}>{loadingText}</li>}
          {status === 'failed' && <li className={`${styles.message} ${styles.failed}`}>{failedText}</li>}
          {status === 'ready' && items.length === 0 && <li className={styles.message}>{emptyText}</li>}
          {status === 'ready' &&
            items.map((item, i) => (
              <li
                key={itemKey(item)}
                id={optionId(i)}
                role="option"
                aria-selected={i === current}
                className={styles.option}
                onMouseDown={(e) => e.preventDefault()}
                aria-disabled={disabled || undefined}
                onClick={() => {
                  if (!disabled) onPick(item)
                }}
              >
                {renderItem(item)}
              </li>
            ))}
        </ul>
      )}
    </div>
  )
}
