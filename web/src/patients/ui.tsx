// 患者の画面で共有する部品：患者の行の表（docs/specs/ui-guidelines.md 3節・7節）。
// ダイアログ・知らせ・患者IDの表示は、共通部品として web/src/ui/ に移した（#664）。
import { useLayoutEffect, useRef } from 'react'
import { PatientNumber } from '../ui'
import type { IdentityRow } from './api'
import { identityText, rowMarks } from './env'
import { formatBirth, sexLabels } from './format'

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
