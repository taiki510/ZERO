// 表（一覧の行。visual-design.md 5.5節・6節の一覧の型）。
// キーボード：表全体に1回の Tab で入り、↑↓ で行を移り、Enter で開く（onOpen）・Space で選ぶ（onSelect）（UI-7-1。patients/ui.tsx の患者の行の表と同じ操作）。
import { useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react'
import styles from './Table.module.css'

export type Column<T> = {
  key: string
  header: string
  cell: (row: T) => ReactNode
  /** 数値の列：等幅の字体と数字、右ぞろえ（VD-3-1、UI-8-5）。 */
  numeric?: boolean
  /** 折り返さない列（量と基準の名前のまとまりなど。途中で折り返すと読み違える）。 */
  noWrap?: boolean
  /**
   * 横にスクロールしても左に留める列（患者ID・氏名・カナなど、行の患者を見分ける列。ui-writing.md UW-6-6、HZ-010）。
   * 留める列は、留める列どうしの幅を足した位置で左に留まる。表は、横にスクロールする区画の中に置くこと。
   */
  sticky?: boolean
  /**
   * 横にスクロールしても右の端に留める列（受付の状態と注意の印のように、横に送らなくても見えなければならない列。HZ-146・HZ-501）。
   * 列の本来の位置が区画の右の外にあるあいだは右の端に重ねて描き、右の端まで送ると本来の位置に戻る（その右の列も見える）。
   * 1つの表で1列だけにする（2列にすると重なる）。この列の幅は、区画の幅から左の列（患者を見分ける列）の幅を引いた残りより十分に狭くすること。
   */
  stickyEnd?: boolean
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
  /** 表の名前を画面に出さず、読み上げだけにする（画面の見出しの行に名前があり、見える見出しにすると一覧が1行減るとき）。 */
  captionHidden?: boolean
  /** 行にフォーカスが移った（↑↓・Tab・クリック）。行を選ぶ画面は、ここでも選ぶ（↑↓ で選んだ行が変わる）。 */
  onRowFocus?: (row: T) => void
  /**
   * この行にフォーカスを移す（読み終えた後など）。n を変えるたびに、同じ行でも移し直す。
   * 求めは一度だけ当てる。当てたら（その行が表になくても）onFocusRequestHandled で知らせるので、画面は求めを null に戻すこと。
   * 表を描き始めたときにも求めを当てるので、戻さないと、表が描き直されたとき（絞り込みで0件になって表が消え、行が戻ったときなど）に
   * 同じ求めがもう一度当たり、利用者の操作なしにフォーカスと選んだ行が変わる（HZ-010）。
   */
  focusRequest?: { key: string; n: number } | null
  /** focusRequest を当て終えた（行にフォーカスを移した、またはその行が表になかった）。 */
  onFocusRequestHandled?: () => void
}

/** 表。見出しの行は上に留める。表は面（Panel）の上に置く（2.7節）。 */
export function Table<T>({ caption, columns, rows, rowKey, rowLabel, emptyText, selectedKey, isVoided, onSelect, onOpen, captionHidden, onRowFocus, focusRequest, onFocusRequestHandled }: Props<T>) {
  const refs = useRef<(HTMLTableRowElement | null)[]>([])
  const tableRef = useRef<HTMLTableElement>(null)
  const lefts = useStickyLefts(tableRef, columns, rows)
  const interactive = onSelect !== undefined || onOpen !== undefined
  const move = (index: number) => {
    const to = Math.max(0, Math.min(rows.length - 1, index))
    refs.current[to]?.focus()
    // 移った先の行にすでにフォーカスがあると（クリックで別の行を選んだ後など）、フォーカスの知らせが来ない。選びが行に付いてくるよう、ここでも知らせる
    const row = rows[to]
    if (row !== undefined) onRowFocus?.(row)
  }
  const selectedIndex = rows.findIndex((r) => rowKey(r) === selectedKey)
  // Tab で入る行：選んでいる行、なければ先頭の行（表の中の Tab の止まりは1つ）。
  const entry = selectedIndex >= 0 ? selectedIndex : 0

  // 求めがあったときだけ、その行にフォーカスを移す。行を描いた同じ確定の中で移す（求めと行は同じ描画で届く）。
  // この効果は表を描き始めたときにも動く。当て終えた求めは画面に知らせて空に戻してもらい、描き直しで当て直さない。
  // 知らせの関数は描くたびに変わりうるので、効果の依存に入れず、最新のものを ref から呼ぶ。
  const focusKey = focusRequest?.key ?? null
  const focusN = focusRequest?.n ?? null
  const handledRef = useRef(onFocusRequestHandled)
  useLayoutEffect(() => {
    handledRef.current = onFocusRequestHandled
  })
  useLayoutEffect(() => {
    if (focusKey === null) return
    const body = tableRef.current?.tBodies[0]
    const target = Array.from(body?.rows ?? []).find((tr) => tr.dataset.rowKey === focusKey)
    target?.focus()
    handledRef.current?.()
  }, [focusKey, focusN])

  return (
    <table ref={tableRef} className={styles.table}>
      <caption className={captionHidden === true ? styles.captionHidden : styles.caption}>{caption}</caption>
      <thead>
        <tr>
          {columns.map((c) => (
            <th key={c.key} scope="col" className={cellClass(c)} style={stickyStyle(c, lefts)} data-sticky={c.sticky === true ? c.key : undefined} data-sticky-end={c.stickyEnd === true ? 'true' : undefined}>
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
              data-row-key={key}
              data-voided={voided ? 'true' : undefined}
              aria-label={rowLabel(row)}
              aria-selected={onSelect !== undefined ? selected : undefined}
              tabIndex={interactive ? (index === entry ? 0 : -1) : undefined}
              className={[styles.row, interactive ? styles.interactive : '', selected ? styles.selected : '', voided ? styles.voided : ''].filter(Boolean).join(' ')}
              onClick={onSelect === undefined ? undefined : () => onSelect(row)}
              onFocus={
                onRowFocus === undefined
                  ? undefined
                  : (e) => {
                      if (e.target === e.currentTarget) onRowFocus(row)
                    }
              }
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
                <td key={c.key} className={cellClass(c)} style={stickyStyle(c, lefts)}>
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

function cellClass(c: { numeric?: boolean; noWrap?: boolean; sticky?: boolean; stickyEnd?: boolean }): string | undefined {
  const names = [c.numeric === true ? styles.numeric : '', c.noWrap === true ? styles.noWrap : '', c.sticky === true ? styles.sticky : '', c.stickyEnd === true ? styles.stickyEnd : '']
  return names.filter(Boolean).join(' ') || undefined
}

function stickyStyle(c: { key: string; sticky?: boolean }, lefts: Readonly<Record<string, number>>): { left: number } | undefined {
  return c.sticky === true ? { left: lefts[c.key] ?? 0 } : undefined
}

/**
 * 左に留める列の位置（その列より左にある、留める列の幅の和）。列の幅は中身で決まるので、描いた後に見出しのますの幅を測る。
 * 描くたびと、表の大きさが変わったとき（画面の幅が変わった）に測り直す。値が変わらなければ描き直さない。
 */
function useStickyLefts(tableRef: RefObject<HTMLTableElement | null>, columns: readonly { key: string; sticky?: boolean }[], rows: readonly unknown[]): Readonly<Record<string, number>> {
  const [lefts, setLefts] = useState<Readonly<Record<string, number>>>({})
  const anySticky = columns.some((c) => c.sticky === true)
  // 行や列が変わったら測る（中身が変わると列の幅が変わる。表の幅が同じでも列の幅は変わりうる）。
  useLayoutEffect(() => {
    if (anySticky) measureStickyLefts(tableRef.current, setLefts)
  }, [tableRef, anySticky, rows, columns])
  useLayoutEffect(() => {
    const table = tableRef.current
    if (!anySticky || table === null || typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(() => measureStickyLefts(table, setLefts))
    observer.observe(table)
    return () => observer.disconnect()
  }, [tableRef, anySticky])
  return lefts
}

/** 見出しの行のますから、留める列（data-sticky）の左の位置を測る。値が変わらなければ前の値のままにする（描き直さない）。 */
function measureStickyLefts(table: HTMLTableElement | null, set: (update: (prev: Readonly<Record<string, number>>) => Readonly<Record<string, number>>) => void) {
  if (table === null) return
  const next: Record<string, number> = {}
  let left = 0
  for (const th of Array.from(table.tHead?.rows[0]?.cells ?? [])) {
    const key = th.dataset.sticky
    if (key === undefined) continue
    next[key] = left
    left += th.getBoundingClientRect().width
  }
  set((prev) => {
    const same = Object.keys(next).length === Object.keys(prev).length && Object.entries(next).every(([k, v]) => prev[k] === v)
    return same ? prev : next
  })
}
