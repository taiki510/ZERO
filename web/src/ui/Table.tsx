// 表（一覧の行。visual-design.md 5.5節・6節の一覧の型）。
// キーボード：表全体に1回の Tab で入り、↑↓ で行を移り、Enter で開く（onOpen）・Space で選ぶ（onSelect）（UI-7-1。patients/ui.tsx の患者の行の表と同じ操作）。
import { Fragment, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react'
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
   * 1つの表で1列だけにする（2列にすると重なる）。
   * 留めるのは、区画の見える幅（縦のスクロールバーを除いた幅）に、keepClear の列（表の左の端からその列の右の端まで）とこの列が両方入るときだけ。
   * 入らないときは、留めるのをやめる前に、表に data-sticky-end-fit="compact" を付けて測り直す。置いた画面は、この属性の下でこの列を
   * 狭める形（印を折り返すなど）を CSS で決めてよい（氏名・カナの長い患者のいる日でも留められるように。PR #872 の画面の確認の必須 M1）。
   * 狭めても入らない幅（狭い画面・ブラウザの拡大・縦のスクロールバー）では留めず（data-sticky-end-fit は full に戻す）、この列は横に送って見る
   * （患者を見分ける列を覆わない。PR #872 の臨床安全の必須 S2、HZ-010）。留めているかは、表の data-sticky-end（pinned・unpinned）に出す。
   */
  stickyEnd?: boolean
  /**
   * 右の端に留める列（stickyEnd）に覆わせない列（患者ID・氏名・カナ・生年月日（年齢）のような、行の患者を見分ける列。HZ-010）。
   * 表の左の端から、この印の付いたいちばん右の列の右の端までと、stickyEnd の列とが区画に両方入るときだけ、stickyEnd の列を留める。
   */
  keepClear?: boolean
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
  /**
   * 行のまとまりの名前（「目安の日から14日以上過ぎた（2人）」など）。前の行と違う行の上に、まとまりの見出しの行を出す。
   * 行の順は変えないので、同じまとまりの行を続けて渡すこと。見出しの行は選べず、↑↓ でも止まらない。
   */
  groupOf?: (row: T) => string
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
  /** stickyEnd の列を留めているかが変わった（描き始めにも知らせる）。留めないとき、画面は「状態の列は右にあります」などを出せる（#965）。 */
  onStickyEndChange?: (pinned: boolean) => void
}

/** 表。見出しの行は上に留める。表は面（Panel）の上に置く（2.7節）。 */
export function Table<T>({ caption, columns, rows, rowKey, rowLabel, emptyText, selectedKey, isVoided, onSelect, onOpen, groupOf, captionHidden, onRowFocus, focusRequest, onFocusRequestHandled, onStickyEndChange }: Props<T>) {
  const refs = useRef<(HTMLTableRowElement | null)[]>([])
  const tableRef = useRef<HTMLTableElement>(null)
  const lefts = useStickyLefts(tableRef, columns, rows)
  const hasStickyEnd = columns.some((c) => c.stickyEnd === true)
  const endPinned = useStickyEndPinned(tableRef, hasStickyEnd, rows, columns)
  const stickyChangeRef = useRef(onStickyEndChange)
  useLayoutEffect(() => {
    stickyChangeRef.current = onStickyEndChange
  })
  useLayoutEffect(() => {
    if (hasStickyEnd) stickyChangeRef.current?.(endPinned)
  }, [hasStickyEnd, endPinned])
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
    <table ref={tableRef} className={styles.table} data-sticky-end={hasStickyEnd ? (endPinned ? 'pinned' : 'unpinned') : undefined}>
      <caption className={captionHidden === true ? styles.captionHidden : styles.caption}>{caption}</caption>
      <thead>
        <tr>
          {columns.map((c) => (
            <th
              key={c.key}
              scope="col"
              className={cellClass(c, endPinned)}
              style={stickyStyle(c, lefts)}
              data-sticky={c.sticky === true ? c.key : undefined}
              data-sticky-end={c.stickyEnd === true ? 'true' : undefined}
              data-keep-clear={c.keepClear === true ? 'true' : undefined}
            >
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
          const group = groupOf?.(row)
          const previous = rows[index - 1]
          const startsGroup = group !== undefined && (previous === undefined || groupOf?.(previous) !== group)
          return (
            <Fragment key={key}>
            {startsGroup && (
              <tr className={styles.group} data-group>
                <td colSpan={columns.length}>{group}</td>
              </tr>
            )}
            <tr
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
                <td key={c.key} className={cellClass(c, endPinned)} style={stickyStyle(c, lefts)}>
                  {c.cell(row)}
                  {ci === 0 && selected && <span className={styles.selectedText}>選択中</span>}
                </td>
              ))}
            </tr>
            </Fragment>
          )
        })}
      </tbody>
    </table>
  )
}

function cellClass(c: { numeric?: boolean; noWrap?: boolean; sticky?: boolean; stickyEnd?: boolean }, endPinned: boolean): string | undefined {
  const names = [c.numeric === true ? styles.numeric : '', c.noWrap === true ? styles.noWrap : '', c.sticky === true ? styles.sticky : '', c.stickyEnd === true && endPinned ? styles.stickyEnd : '']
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

/**
 * 右の端に留める列（stickyEnd）を、今の幅で留めてよいか。区画の見える幅（clientWidth。縦のスクロールバーを除く）に、
 * 表の左の端から keepClear のいちばん右の列の右の端までと、stickyEnd の列とが両方入るときだけ留める（HZ-010。PR #872 の S2）。
 * 今の形（full）で入らなければ、列を狭める形（compact）で測り直す（PR #872 の画面の確認の M1。decideStickyEnd）。
 * 測る前と、区画が見つからないときは留めない（患者を見分ける列を覆う側に倒さない）。描くたびと、表・区画の大きさが変わったとき
 * （画面の幅・ブラウザの拡大・縦のスクロールバーが出た・消えた）に測り直す。留めても外しても列の幅は変わらず、狭める形は測るたびに
 * full から決め直すので、測り直しで行き来しない。
 */
function useStickyEndPinned(tableRef: RefObject<HTMLTableElement | null>, anyEnd: boolean, rows: readonly unknown[], columns: readonly unknown[]): boolean {
  const [pinned, setPinned] = useState(false)
  // 行や列が変わったら測る（中身が変わると列の幅が変わる）
  useLayoutEffect(() => {
    if (anyEnd) setPinned(decideStickyEnd(tableRef.current) !== 'none')
  }, [tableRef, anyEnd, rows, columns])
  useLayoutEffect(() => {
    const table = tableRef.current
    if (!anyEnd || table === null || typeof ResizeObserver === 'undefined') return
    // 狭める形に変えると表の大きさが変わるので、知らせの中では測らず、次の描画の前に測る（大きさの知らせを同じ回の中で繰り返させない）
    let frame: number | null = null
    const observer = new ResizeObserver(() => {
      if (frame !== null) cancelAnimationFrame(frame)
      frame = requestAnimationFrame(() => {
        frame = null
        setPinned(decideStickyEnd(table) !== 'none')
      })
    })
    observer.observe(table)
    const area = scrollArea(table)
    if (area !== null) observer.observe(area)
    return () => {
      observer.disconnect()
      if (frame !== null) cancelAnimationFrame(frame)
    }
  }, [tableRef, anyEnd])
  return anyEnd && pinned
}

/**
 * stickyEnd の列を留める形を決め、表の data-sticky-end-fit に出す（置いた画面の CSS が、この属性で列の形を変える）。
 * full：今の形で入る。compact：狭める形でなら入る。none：狭めても入らない（留めない。列は今の形（full）に戻す）。
 * 属性を変えるたびに幅を測り直す（getBoundingClientRect がその場で配置を計算する）。
 */
function decideStickyEnd(table: HTMLTableElement | null): 'full' | 'compact' | 'none' {
  if (table === null) return 'none'
  table.dataset.stickyEndFit = 'full'
  if (stickyEndFits(table)) return 'full'
  table.dataset.stickyEndFit = 'compact'
  if (stickyEndFits(table)) return 'compact'
  table.dataset.stickyEndFit = 'full'
  return 'none'
}

/** 表を横にスクロールさせる区画（overflow-x が auto か scroll の、いちばん近い祖先）。 */
function scrollArea(table: HTMLElement): HTMLElement | null {
  for (let n = table.parentElement; n !== null; n = n.parentElement) {
    if (/(auto|scroll)/.test(getComputedStyle(n).overflowX)) return n
  }
  return null
}

/**
 * 列は本来の位置（留める前の位置）で測る：見出しの行のますの幅を左から足す。
 * 留めた列は描く位置が横の送りで動くので、描いた位置は使わない（送るたびに答えが変わらないように）。
 */
function stickyEndFits(table: HTMLTableElement | null): boolean {
  if (table === null) return false
  const area = scrollArea(table)
  if (area === null) return false
  let x = 0
  let keepRight = 0
  let endWidth: number | null = null
  for (const th of Array.from(table.tHead?.rows[0]?.cells ?? [])) {
    const width = th.getBoundingClientRect().width
    x += width
    if (th.dataset.keepClear === 'true') keepRight = x
    if (th.dataset.stickyEnd === 'true') endWidth = width
  }
  if (endWidth === null) return false
  // 表が区画の中身のどこから始まるか（今の横の送りによらない）
  const areaLeft = area.getBoundingClientRect().left + area.clientLeft
  const tableStart = table.getBoundingClientRect().left - areaLeft + area.scrollLeft
  // 縦のスクロールバーがまだ出ていなければ、あとで出ても（行が高くなるなど）覆わないよう、1本ぶんを見込む（#965）
  return tableStart + keepRight + endWidth <= area.clientWidth - scrollbarReserve(area)
}

let probedScrollbarWidth: number | null = null

/** 縦のスクロールバーが今出ていれば 0（clientWidth が除いている）。出ていなければ、1本ぶんの幅。 */
function scrollbarReserve(area: HTMLElement): number {
  const borders = area.offsetWidth - area.clientWidth
  const shown = area.scrollHeight > area.clientHeight && getComputedStyle(area).overflowY !== 'hidden'
  if (shown || borders < 0) return 0
  if (probedScrollbarWidth === null) {
    const probe = document.createElement('div')
    probe.style.cssText = 'position:absolute;visibility:hidden;width:50px;height:50px;overflow:scroll'
    document.body.appendChild(probe)
    probedScrollbarWidth = probe.offsetWidth - probe.clientWidth
    probe.remove()
  }
  return probedScrollbarWidth
}
