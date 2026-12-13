// 表（一覧の行。visual-design.md 5.5節・6節の一覧の型）。
// キーボード：表全体に1回の Tab で入り、↑↓ で行を移り、Enter で開く（onOpen）・Space で選ぶ（onSelect）（UI-7-1。patients/ui.tsx の患者の行の表と同じ操作）。
import { useRef, type ReactNode } from 'react'
import styles from './Table.module.css'

export type Column<T> = {
  key: string
  header: string
  cell: (row: T) => ReactNode
  /** 数値の列：等幅の字体と数字、右ぞろえ（VD-3-1、UI-8-5）。 */
  numeric?: boolean
  /** 折り返さない列（量と基準の名前のまとまりなど。途中で折り返すと読み違える）。 */
  noWrap?: boolean
}

type Props<T> = {
  /** 表の名前（読み上げ。見出しとして画面にも出す）。 */
  caption: string
  columns: readonly Column<T>[]
  rows: readonly T[]
  rowKey: (row: T) => string
  /** 行の読み上げの名前（患者の行なら患者ID・氏名など、行を見分けられる文字。UI-3-10）。 */
  rowLabel: (row: T) => string
  /** 空のときの文：空であることと、絞り込みの条件を書く（UI-6-10）。読み込みの失敗は表の代わりに知らせ（Notice）を出す。 */
  emptyText: string
  /** 選んでいる行のキー。先頭の列に「選択中」の文字を出す（色だけにしない。5.5節）。 */
  selectedKey?: string | null
  /** 取消の行（灰系の地と補足の色の文字）。状態の列にも「取消」のラベルを出すこと（UI-4-3）。 */
  isVoided?: (row: T) => boolean
  onSelect?: (row: T) => void
  onOpen?: (row: T) => void
}

/** 表。見出しの行は上に留める。表は面（Panel）の上に置く（2.7節）。 */
export function Table<T>({ caption, columns, rows, rowKey, rowLabel, emptyText, selectedKey, isVoided, onSelect, onOpen }: Props<T>) {
  const refs = useRef<(HTMLTableRowElement | null)[]>([])
  const interactive = onSelect !== undefined || onOpen !== undefined
  const move = (index: number) => refs.current[Math.max(0, Math.min(rows.length - 1, index))]?.focus()
  const selectedIndex = rows.findIndex((r) => rowKey(r) === selectedKey)
  // Tab で入る行：選んでいる行、なければ先頭の行（表の中の Tab の止まりは1つ）。
  const entry = selectedIndex >= 0 ? selectedIndex : 0
  return (
    <table className={styles.table}>
      <caption className={styles.caption}>{caption}</caption>
      <thead>
        <tr>
          {columns.map((c) => (
            <th key={c.key} scope="col" className={cellClass(c)}>
              {c.header}
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.length === 0 && (
          <tr>
            <td colSpan={columns.length} className={styles.empty}>
              {emptyText}
            </td>
          </tr>
        )}
        {rows.map((row, index) => {
          const key = rowKey(row)
          const selected = selectedKey !== undefined && selectedKey !== null && key === selectedKey
          const voided = isVoided?.(row) === true
          return (
            <tr
              key={key}
              ref={(el) => {
                refs.current[index] = el
              }}
              aria-label={rowLabel(row)}
              aria-selected={onSelect !== undefined ? selected : undefined}
              tabIndex={interactive ? (index === entry ? 0 : -1) : undefined}
              className={[styles.row, interactive ? styles.interactive : '', selected ? styles.selected : '', voided ? styles.voided : ''].filter(Boolean).join(' ')}
              onClick={onSelect === undefined ? undefined : () => onSelect(row)}
              onDoubleClick={onOpen === undefined ? undefined : () => onOpen(row)}
              onKeyDown={
                interactive
                  ? (e) => {
                      if (e.target !== e.currentTarget) return
                      if (e.key === 'ArrowDown') {
                        e.preventDefault()
                        move(index + 1)
                      } else if (e.key === 'ArrowUp') {
                        e.preventDefault()
                        move(index - 1)
                      } else if (e.key === 'Home') {
                        e.preventDefault()
                        move(0)
                      } else if (e.key === 'End') {
                        e.preventDefault()
                        move(rows.length - 1)
                      } else if (e.key === 'Enter' && onOpen !== undefined) {
                        e.preventDefault()
                        onOpen(row)
                      } else if ((e.key === ' ' || e.key === 'Enter') && onSelect !== undefined) {
                        e.preventDefault()
                        onSelect(row)
                      }
                    }
                  : undefined
              }
            >
              {columns.map((c, ci) => (
                <td key={c.key} className={cellClass(c)}>
                  {c.cell(row)}
                  {ci === 0 && selected && <span className={styles.selectedText}>選択中</span>}
                </td>
              ))}
            </tr>
          )
        })}
      </tbody>
    </table>
  )
}

function cellClass(c: { numeric?: boolean; noWrap?: boolean }): string | undefined {
  return [c.numeric === true ? styles.numeric : '', c.noWrap === true ? styles.noWrap : ''].filter(Boolean).join(' ') || undefined
}
