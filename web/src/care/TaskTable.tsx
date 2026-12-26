// 継続管理の作業の表（画面K1の表。K10「集計から開いた作業」も同じ部品で出す。docs/specs/care-followup.md 12.4、care-metrics.md 14.6）。
// 行には書き込みの操作を置かない（12.5）。↑↓で行を移り、Enter で作業を開く。経過日数で色を付けない（REQ-805 の6、ADR-0007）。
import { Mark } from '../ui'
import type { CarePatient, TaskRow } from './api'
import { kindLabel, LAB_KIND, ownerText, resultsRemain } from './labFollowUp'
import styles from './MissedLab.module.css'
import { TaskKind } from './parts'
import {
  appointmentStatusLabel,
  birthText,
  dateWithWeekday,
  genderLabel,
  outcomeLabel,
  patientIdText,
  resultLabel,
  slashDate,
  sourceStateText,
  staffText,
  tokyoDateTime,
  tokyoParts,
  UNKNOWN_SOURCE,
  unreadableText,
} from './text'

type Props = {
  rows: readonly TaskRow[]
  caption: string
  /** mark：抽出の後の印。closed：閉じた内容。status：作った日といまの状態（集計から開いた一覧。開いた作業と閉じた作業が混ざる）。 */
  mode: 'mark' | 'closed' | 'status'
  selected: string | null
  onSelect: (taskId: string) => void
  rowRefs: { readonly current: Map<string, HTMLTableRowElement> }
  onOpen: (row: TaskRow) => void
  sameKana: (row: TaskRow) => boolean
  labOff: boolean
}

const day = (iso: string) => slashDate(tokyoParts(iso)?.date ?? iso)

export function TaskTable({ rows, caption, mode, selected, onSelect, rowRefs, onOpen, sameKana, labOff }: Props) {
  const moveFocus = (index: number) => {
    const row = rows[Math.max(0, Math.min(rows.length - 1, index))]
    if (row !== undefined) rowRefs.current.get(row.taskId)?.focus()
  }
  const marks = (row: TaskRow) =>
    (row.matchStateText !== null || resultsRemain(row)) && (
      <div className={styles.marks}>
        {resultsRemain(row) && <Mark kind="caution">結果のない指示が残っている</Mark>}
        {row.matchStateText !== null && (
          <div className={styles.sub}>
            {row.kind === LAB_KIND && labOff && row.matchStateAsOf !== null && `${slashDate(row.matchStateAsOf)} の抽出：`}
            <BreakBeforeParen text={row.matchStateText} />
          </div>
        )}
      </div>
    )
  const lastColumn = (row: TaskRow) => {
    if (mode === 'closed') return row.status === 'cancelled' ? `取消（${row.closedAt === null ? '' : day(row.closedAt)}）` : `対応済み（${outcomeLabel(row.outcome)}）`
    if (mode === 'mark') return marks(row)
    if (row.status === 'open')
      return (
        <>
          <div>開いている</div>
          {marks(row)}
        </>
      )
    return (
      <>
        <div>{row.status === 'cancelled' ? '取消' : `対応済み（${outcomeLabel(row.outcome)}）`}</div>
        {row.closedAt !== null && <div className={styles.sub}>{tokyoDateTime(row.closedAt)} に閉じた</div>}
      </>
    )
  }
  return (
    <div className="table-scroll">
      <table className={`care-table ${styles.table}${mode === 'status' ? ` ${styles.withCreated}` : ''}`}>
        <caption className="visually-hidden">{caption}</caption>
        <thead>
          <tr>
            <th scope="col" className={styles.colPatient}>患者</th>
            <th scope="col" className={styles.colReason}>種類と拾った理由</th>
            {mode === 'status' && <th scope="col" className={styles.colDate}>作った日</th>}
            <th scope="col" className={styles.colDate}>最終受診日</th>
            <th scope="col" className={styles.colDate}>最後の予定</th>
            <th scope="col" className={styles.colWho}>担当</th>
            <th scope="col" className={styles.colContact}>連絡</th>
            <th scope="col">{mode === 'closed' ? '閉じた内容' : mode === 'status' ? 'いまの状態' : '抽出の後の印'}</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row, index) => (
            <tr
              key={row.taskId}
              ref={(el) => {
                if (el === null) rowRefs.current.delete(row.taskId)
                else rowRefs.current.set(row.taskId, el)
              }}
              tabIndex={0}
              className={selected === row.taskId ? 'selectable-row selected-row' : 'selectable-row'}
              aria-selected={selected === row.taskId}
              onFocus={() => onSelect(row.taskId)}
              onClick={() => onSelect(row.taskId)}
              onKeyDown={(e) => {
                if (e.target !== e.currentTarget) return
                if (e.key === 'Enter') {
                  e.preventDefault()
                  onOpen(row)
                } else if (e.key === 'ArrowDown') {
                  e.preventDefault()
                  moveFocus(index + 1)
                } else if (e.key === 'ArrowUp') {
                  e.preventDefault()
                  moveFocus(index - 1)
                }
              }}
            >
              <td className="care-col-patient">
                <PatientCell patient={row.patient} sameKana={sameKana(row)} onOpen={() => onOpen(row)} />
                {row.otherOpenTasks.length > 0 && (
                  <div className={styles.sub}>
                    ほかに開いている作業：
                    {row.otherOpenTasks.map((t) => (
                      <span key={t.taskId}>
                        <strong>{kindLabel(t.kind)}</strong>（{ownerText(t)}）
                      </span>
                    ))}
                  </div>
                )}
              </td>
              <td className="care-col-reason">
                <TaskKind kind={row.kind} />
                {row.triggers.map((t, i) => (
                  <div key={i} className={styles.sub}>
                    <BreakBeforeParen text={t} />
                  </div>
                ))}
              </td>
              {mode === 'status' && (
                <td>
                  <span className="care-nowrap">{day(row.createdAt)}</span>
                </td>
              )}
              <td>
                {!row.patient.readable ? (
                  UNKNOWN_SOURCE
                ) : row.lastVisitDate === null ? (
                  <NoneWithinLookback text="受診なし" />
                ) : (
                  <span className="care-nowrap">{slashDate(row.lastVisitDate)}</span>
                )}
              </td>
              <td>
                {!row.patient.readable ? (
                  UNKNOWN_SOURCE
                ) : row.lastAppointment === null ? (
                  <NoneWithinLookback text="予定なし" />
                ) : (
                  <>
                    <DateThenWeekday iso={row.lastAppointment.date} /> <span className={styles.whole}>{appointmentStatusLabel(row.lastAppointment.status)}</span>
                    {row.lastAppointment.fulfilledWithoutVisit && <div>受診済みの予定だが、受診の記録がない</div>}
                  </>
                )}
              </td>
              <td>{row.assignee === null ? '担当なし' : row.assignee.valid ? staffText(row.assignee) : `${staffText(row.assignee)}（無効：作業を扱えない職員）`}</td>
              <td>{row.contactCount === 0 ? 'なし' : `${row.contactCount}回・最後：${resultLabel(row.lastContactResult)}`}</td>
              <td className="care-col-mark">{lastColumn(row)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/**
 * 括弧書き（「（42日以上の条件）」「（400日以内）」）の前では折れてよく、括弧の中では折れないようにする。
 * 「42日以／上の条件」のように数字と単位の途中で折れて読み違えないため（12.4。1366×768 で表を3行以上見せる。UI-2-7）。
 */
function BreakBeforeParen({ text }: { text: string }) {
  return (
    <>
      {text
        .split(/(（[^（）]*）)/)
        .filter((part) => part !== '')
        .map((part, i) =>
          part.startsWith('（') ? (
            <span key={i} className="care-nowrap">
              {part}
            </span>
          ) : (
            <span key={i}>{part}</span>
          ),
        )}
    </>
  )
}

/** 「2026/12/31（木）」。列の幅が足りないときは、日付と曜日の間でだけ折れる（折れないと、曜日が隣の「担当」に重なる。V-15）。 */
function DateThenWeekday({ iso }: { iso: string }) {
  const text = dateWithWeekday(iso)
  const at = text.indexOf('（')
  return (
    <>
      <span className="care-nowrap">{at < 0 ? text : text.slice(0, at)}</span>
      {at >= 0 && <span className="care-nowrap">{text.slice(at)}</span>}
    </>
  )
}

/** 「受診なし（400日以内）」「予定なし（400日以内）」。括弧の中で折らずに列に収めるため、括弧書きは補足の大きさにする（V-15）。 */
function NoneWithinLookback({ text }: { text: string }) {
  return (
    <>
      {text}
      <span className={`care-nowrap ${styles.sub}`}>（400日以内）</span>
    </>
  )
}

function PatientCell({ patient, sameKana, onOpen }: { patient: CarePatient; sameKana: boolean; onOpen: () => void }) {
  if (!patient.readable) {
    return (
      <>
        <div>
          <button type="button" className="link-button" tabIndex={-1} onClick={onOpen}>
            連携元で患者を読めない（氏名を出せません）
          </button>
        </div>
        <div>
          <span className="care-nowrap">
            患者ID <span className="patient-number">{patientIdText(patient.patientKey)}</span>
          </span>
          （{unreadableText(patient.unreadableReason)}）
        </div>
      </>
    )
  }
  const state = sourceStateText(patient)
  return (
    <>
      <div>
        <button type="button" className="link-button care-row-name" tabIndex={-1} onClick={onOpen}>
          {patient.name ?? '氏名なし'}
        </button>
        {state !== null && <strong className="tag care-attention">{state}</strong>}
      </div>
      <div className={styles.sub}>
        <span className="care-nowrap">{patient.kana ?? 'カナなし'}</span>
        {'　'}
        <span className="care-nowrap">{birthText(patient)}</span>
        {'　'}
        <span className="care-nowrap">{genderLabel(patient.gender)}</span>
        {'　'}
        <span className="care-nowrap">
          患者ID <span className="patient-number">{patientIdText(patient.patientKey)}</span>
        </span>
        {sameKana && <span className="tag care-nowrap">同じ読みの患者がいます</span>}
      </div>
    </>
  )
}
