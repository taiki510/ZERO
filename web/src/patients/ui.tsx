// 患者の画面で共有する部品：ダイアログ、知らせ、識別情報の並び、失敗の文（docs/specs/ui-guidelines.md 5〜7節）。
import { useEffect, useId, useLayoutEffect, useRef, type ReactNode, type RefObject } from 'react'
import type { IdentityRow } from './api'
import { identityText, rowMarks } from './env'
import { formatBirth, formatPatientNumber, sexLabels } from './format'

type NoticeKind = 'error' | 'warning' | 'done' | 'info'
const noticeLabels: Record<NoticeKind, string> = { error: 'エラー', warning: '注意', done: '完了', info: 'お知らせ' }

/** 知らせ（UI-6-9：誤り・注意・完了を文字と形で区別する）。誤りは role="alert"、それ以外は role="status"。 */
export function Notice({ kind, children }: { kind: NoticeKind; children: ReactNode }) {
  return (
    <div className={`notice notice-${kind}`} role={kind === 'error' ? 'alert' : 'status'}>
      <strong className="notice-label">{noticeLabels[kind]}：</strong>
      {children}
    </div>
  )
}

type DialogProps = {
  title: string
  /** Esc で閉じるとき（＝やめる）。省略すると Esc では閉じない。 */
  onCancel?: () => void
  /** 最初にフォーカスを置く要素（UI-5-4・7-4）。 */
  initialFocus?: RefObject<HTMLElement | null>
  /** 最初のフォーカスを見出しに置く（中身を読ませてから操作させる重い確かめ。initialFocus より後に見る）。 */
  focusTitle?: boolean
  /** 中身の枠（.confirm-content）を縮めて、見出しから操作のボタンまでを1画面に収める（本文が長ければ枠の中だけスクロール）。 */
  fit?: boolean
  children: ReactNode
}

/** 重なる画面（UI-7-6）：Esc で閉じ、開いている間フォーカスを外に出さず、閉じたら開く前の場所に戻す。 */
export function Dialog({ title, onCancel, initialFocus, focusTitle, fit, children }: DialogProps) {
  const id = useId()
  const ref = useRef<HTMLDivElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  // 開いたときに1回だけ（initialFocus は開いた時点のものを使う）。
  const firstFocus = useRef(initialFocus)
  const firstFocusTitle = useRef(focusTitle === true)
  useEffect(() => {
    const before = document.activeElement instanceof HTMLElement ? document.activeElement : null
    const target = firstFocus.current?.current ?? (firstFocusTitle.current ? titleRef.current : null) ?? ref.current
    target?.focus()
    // 見出しやダイアログ全体に置くときは、中のスクロールを一番上にする（見出し・対象の患者が見える位置で開く。UI-5-1）。
    if (target === titleRef.current || target === ref.current) ref.current?.scrollTo?.({ top: 0 })
    return () => before?.focus()
  }, [])
  // 開いている間、中のフォーカスが失われたら（押したボタンが押せなくなった・消えた。ブラウザは body に落とす）ダイアログに戻す。
  // 戻さないと、Tab が後ろの画面へ移り、Esc もダイアログに届かない（UI-7-6）。描画のたびに確かめ、遅れて落ちる分は focusout で拾う。
  useEffect(() => {
    const el = ref.current
    if (el !== null && focusLost(el)) el.focus()
  })
  return (
    <div className="dialog-backdrop">
      <div
        ref={ref}
        role="dialog"
        aria-modal="true"
        aria-labelledby={id}
        tabIndex={-1}
        className={fit === true ? 'dialog dialog-fit' : 'dialog'}
        onBlur={() => {
          // 押せなくなったボタンからフォーカスが外れたとき（focusout の先がない）。外れた後の状態を見てから戻す。
          window.setTimeout(() => {
            const el = ref.current
            if (el !== null && el.isConnected && focusLost(el)) el.focus()
          }, 0)
        }}
        onKeyDown={(e) => {
          if (e.key === 'Escape' && onCancel) {
            e.stopPropagation()
            onCancel()
            return
          }
          if (e.key !== 'Tab' || ref.current === null) return
          const items = Array.from(
            ref.current.querySelectorAll<HTMLElement>('button:not([disabled]), input:not([disabled]), textarea, select, [tabindex="0"]'),
          )
          // 押せる操作がない間（送信中など）は、フォーカスをダイアログの中に留める。
          if (items.length === 0) {
            e.preventDefault()
            return
          }
          const first = items[0]
          const last = items[items.length - 1]
          const active = document.activeElement
          // ダイアログそのもの・文（tabIndex=-1）にフォーカスがあるときも、外へ出さず中の操作へ移す。
          if (!(active instanceof HTMLElement) || !items.includes(active)) {
            e.preventDefault()
            ;(e.shiftKey ? last : first).focus()
          } else if (e.shiftKey && active === first) {
            e.preventDefault()
            last.focus()
          } else if (!e.shiftKey && active === last) {
            e.preventDefault()
            first.focus()
          }
        }}
      >
        <h2 id={id} ref={titleRef} tabIndex={focusTitle === true ? -1 : undefined}>
          {title}
        </h2>
        {children}
      </div>
    </div>
  )
}

/**
 * ダイアログの中のフォーカスが失われたか（どこにもない・body に落ちた、または中の押せなくなった要素に残っている）。
 * 別の重なる画面など、外の要素にあるフォーカスは奪わない。
 */
function focusLost(dialog: HTMLElement): boolean {
  const active = document.activeElement
  if (active === null || active === document.body) return true
  return dialog.contains(active) && (active as HTMLButtonElement | HTMLInputElement).disabled === true
}

/** 患者IDを7桁で出す（ID・数値の欄の字体。UI-8-5）。 */
export function PatientNumber({ value }: { value: string }) {
  return <span className="patient-number">{formatPatientNumber(value)}</span>
}

type RowTableProps = {
  caption: string
  rows: readonly IdentityRow[]
  onOpen: (row: IdentityRow) => void
  /** 表に入ったときに最初の行にフォーカスを置く。 */
  focusFirst?: boolean
}

/**
 * 患者の行の表（画面A・画面Gなど）。表全体に1回の Tab で入り、↑↓ で行を移り、Enter で開く（7.2節）。
 * どの行にも、患者ID・氏名・カナ・生年月日（年齢）・性別・印を列で出す（UI-3-10）。
 */
export function PatientRowsTable({ caption, rows, onOpen, focusFirst }: RowTableProps) {
  const refs = useRef<(HTMLTableRowElement | null)[]>([])
  // 行が出たのと同じ描画でフォーカスを移す（描画の後の効果に回すと、行が見えてからフォーカスが来るまでに間ができる）。
  useLayoutEffect(() => {
    if (focusFirst) refs.current[0]?.focus()
  }, [focusFirst, rows])
  const move = (index: number) => refs.current[Math.max(0, Math.min(rows.length - 1, index))]?.focus()
  return (
    <table className="patient-table">
      <caption>{caption}</caption>
      <thead>
        <tr>
          <th scope="col">患者ID</th>
          <th scope="col">氏名</th>
          <th scope="col">カナ</th>
          <th scope="col">生年月日（年齢）</th>
          <th scope="col">性別</th>
          <th scope="col">印</th>
          <th scope="col">操作</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((row, index) => (
          <tr
            key={row.patientId}
            ref={(el) => {
              refs.current[index] = el
            }}
            tabIndex={index === 0 ? 0 : -1}
            aria-label={identityText(row)}
            className="selectable-row"
            onKeyDown={(e) => {
              if (e.key === 'ArrowDown') {
                e.preventDefault()
                move(index + 1)
              } else if (e.key === 'ArrowUp') {
                e.preventDefault()
                move(index - 1)
              } else if (e.key === 'Enter' && e.target === e.currentTarget) {
                e.preventDefault()
                onOpen(row)
              }
            }}
            onDoubleClick={() => onOpen(row)}
          >
            <td>
              <PatientNumber value={row.patientNumber} />
            </td>
            <td>{row.name}</td>
            <td>{row.nameKana}</td>
            <td>{formatBirth(row.birthDate, row.age)}</td>
            <td>{sexLabels[row.sex]}</td>
            <td>{rowMarks(row)}</td>
            <td>
              <button type="button" tabIndex={-1} onClick={() => onOpen(row)}>
                開く
              </button>
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
