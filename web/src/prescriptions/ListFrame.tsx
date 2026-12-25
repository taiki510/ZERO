// 一覧の型の器（処方箋の対応待ち・この患者の処方箋・処方の訂正の下書き。docs/specs/prescription-slips.md 17.9、prescriptions-ui.md 14.9）。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Button, formatTime, Notice, Table, ZeroLook, type Column } from '../ui'
import { DENIED_SCREEN } from './slipFlow'
import type { ListFailure } from './useList'
import styles from './Slips.module.css'

type FrameProps<T> = {
  title: string
  titleId: string
  who?: ReactNode
  headText: string
  rereadLabel: string
  loadingText: string
  failedText: string
  emptyText: string
  caption: string
  columns: Column<T>[]
  rows: readonly T[] | null
  rowKey: (row: T) => string
  rowLabel: (row: T) => string
  at: Date | null
  busy: boolean
  failure: ListFailure | null
  onReread: () => void
  onOpen: (row: T) => void
  /** 行を開くボタンの名前。 */
  openLabel: string
  /** 一覧の上の文（一覧が読めたときだけ出す）。 */
  lead?: ReactNode
  /** 帯に出す、選んだ行の識別。 */
  band: (row: T) => ReactNode
  /** 先頭の行を選んでおく（この患者の処方箋だけ。患者が1人なので、取り違える別の患者の行がない）。 */
  selectFirst?: boolean
  footer?: ReactNode
}

/** 一覧の型の器：見出しの行 → 知らせ → 一覧（この区画だけスクロール）→ 選んだ行の帯。 */
export function ListFrame<T>(p: FrameProps<T>) {
  const [chosen, setChosen] = useState<string | null>(null)
  const rows = p.rows ?? []
  const selected = rows.find((r) => p.rowKey(r) === chosen) ?? (p.selectFirst === true && chosen === null ? (rows.at(0) ?? null) : null)

  // 開いたとき、押したボタンが前の画面と一緒に消えていれば見出しに置く（UI-7-6。17.14）。左の列から開いたときは、押した項目が残るので動かさない。
  // 先頭の行を選んでおく一覧では、行が届いたら選んである行へ移す。待つ間に職員がほかへ移っていれば動かさない。
  const titleRef = useRef<HTMLHeadingElement>(null)
  const listRef = useRef<HTMLDivElement>(null)
  const awaitingRow = useRef(false)
  useEffect(() => {
    if (document.activeElement !== null && document.activeElement !== document.body) return
    titleRef.current?.focus()
    awaitingRow.current = true
  }, [])
  const loaded = p.rows !== null
  const { selectFirst } = p
  useEffect(() => {
    if (!loaded || !awaitingRow.current) return
    awaitingRow.current = false
    // 表の中で Tab の止まる行＝選んである行。行がなければ見出しのまま
    if (selectFirst === true && document.activeElement === titleRef.current) listRef.current?.querySelector<HTMLElement>('tbody tr[tabindex="0"]')?.focus()
  }, [loaded, selectFirst])
  return (
    <section aria-labelledby={p.titleId} className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id={p.titleId} ref={titleRef} tabIndex={-1} className={styles.title}>
            {p.title}
          </h1>
          {p.who}
          {p.rows !== null && <span>{p.headText}</span>}
          <span role="status" className={`${styles.muted} ${styles.nowrap}`}>
            {p.busy ? '読み込んでいます…' : p.at === null ? '' : `${formatTime(p.at)} 時点の内容`}
          </span>
          <Button onClick={p.onReread}>{p.rereadLabel}</Button>
        </div>
        {p.failure !== null && (
          <div className={styles.listNotice}>
            {p.failure === 'reason' ? (
              <Notice kind="warning">この患者を開く理由を選んでいないため、処方箋を出していません。［{p.rereadLabel}］を押すと、理由を選べます。</Notice>
            ) : (
              <Notice kind="error">{p.failure === 'denied' ? DENIED_SCREEN : p.failedText}</Notice>
            )}
          </div>
        )}
        <div ref={listRef} className={styles.list}>
          {p.rows === null && p.busy && (
            <p role="status" className={styles.listMessage}>
              {p.loadingText}
            </p>
          )}
          {p.rows !== null && p.lead}
          {p.rows !== null && (
            <Table
              caption={p.caption}
              captionHidden
              columns={p.columns}
              rows={rows}
              rowKey={p.rowKey}
              rowLabel={p.rowLabel}
              emptyText={p.emptyText}
              selectedKey={selected === null ? null : p.rowKey(selected)}
              onSelect={(r) => setChosen(p.rowKey(r))}
              onRowFocus={(r) => setChosen(p.rowKey(r))}
              onOpen={p.onOpen}
            />
          )}
          {p.footer}
        </div>
        {p.rows !== null && rows.length > 0 && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            {selected === null ? <span>行を選んでいません。一覧の行を選んでください。</span> : p.band(selected)}
            <Button variant="primary" disabled={selected === null} onClick={() => selected !== null && p.onOpen(selected)}>
              {p.openLabel}
            </Button>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}
