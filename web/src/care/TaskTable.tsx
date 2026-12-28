// 継続管理の作業の表（画面K1の表。K10「集計から開いた作業」も同じ部品で出す。docs/specs/care-followup.md 12.4、care-metrics.md 14.6）。
// 行には書き込みの操作を置かない（12.5）。↑↓で行を移り、Enter で作業を開く。経過日数で色を付けない（REQ-805 の6、ADR-0007）。
import type { ReactNode } from 'react'
import { Mark, Table, type Column } from '../ui'
import type { CarePatient, TaskRow } from './api'
import styles from './CareFrame.module.css'
import { kindLabel, LAB_KIND, ownerText, resultsRemain } from './labFollowUp'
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
  onOpen: (row: TaskRow) => void
  sameKana: (row: TaskRow) => boolean
  labOff: boolean
  /** 前に開いた作業の行へフォーカスを移す求め（共通の Table の focusRequest。当てたら画面が null に戻す）。 */
  focusRequest: { key: string; n: number } | null
  onFocusRequestHandled: () => void
}

const day = (iso: string) => slashDate(tokyoParts(iso)?.date ?? iso)

const assigneeText = (row: TaskRow) => (row.assignee === null ? '担当なし' : row.assignee.valid ? staffText(row.assignee) : `${staffText(row.assignee)}（無効：作業を扱えない職員）`)

/** 行の読み上げの名前：種類、患者を見分ける項目、担当（#825 の画面の設計 2節。UI-3-10）。 */
function rowLabel(row: TaskRow): string {
  const p = row.patient
  const id = `患者ID ${patientIdText(p.patientKey)}`
  const who = p.readable ? [p.name ?? '氏名なし', p.kana ?? 'カナなし', birthText(p), genderLabel(p.gender), id] : ['連携元で患者を読めない', id]
  return [kindLabel(row.kind), ...who, assigneeText(row)].join('、')
}

export function TaskTable({ rows, caption, mode, selected, onSelect, onOpen, sameKana, labOff, focusRequest, onFocusRequestHandled }: Props) {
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
  const columns: Column<TaskRow>[] = [
    {
      key: 'patient',
      header: '患者',
      cell: (row) => (
        <>
          <span className={styles.selectedRoom} aria-hidden="true" />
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
        </>
      ),
    },
    {
      key: 'reason',
      header: '種類と拾った理由',
      cell: (row) => (
        <>
          <TaskKind kind={row.kind} />
          {row.triggers.map((t, i) => (
            <div key={i} className={styles.sub}>
              <BreakBeforeParen text={t} />
            </div>
          ))}
        </>
      ),
    },
    ...(mode === 'status' ? [{ key: 'created', header: '作った日', cell: (row: TaskRow) => <Unbroken>{day(row.createdAt)}</Unbroken> }] : []),
    {
      key: 'lastVisit',
      header: '最終受診日',
      cell: (row) =>
        !row.patient.readable ? UNKNOWN_SOURCE : row.lastVisitDate === null ? <NoneWithinLookback text="受診なし" /> : <Unbroken>{slashDate(row.lastVisitDate)}</Unbroken>,
    },
    {
      key: 'lastAppointment',
      header: '最後の予定',
      cell: (row) =>
        !row.patient.readable ? (
          UNKNOWN_SOURCE
        ) : row.lastAppointment === null ? (
          <NoneWithinLookback text="予定なし" />
        ) : (
          <>
            <DateThenWeekday iso={row.lastAppointment.date} /> <span className={styles.whole}>{appointmentStatusLabel(row.lastAppointment.status)}</span>
            {row.lastAppointment.fulfilledWithoutVisit && <div>受診済みの予定だが、受診の記録がない</div>}
          </>
        ),
    },
    { key: 'assignee', header: '担当', cell: assigneeText },
    { key: 'contacts', header: '連絡', cell: (row) => (row.contactCount === 0 ? 'なし' : <>{row.contactCount}回・最後：<Unbroken>{resultLabel(row.lastContactResult)}</Unbroken></>) },
    { key: 'last', header: mode === 'closed' ? '閉じた内容' : mode === 'status' ? 'いまの状態' : '抽出の後の印', cell: lastColumn },
  ]
  return (
    <div className={mode === 'status' ? `${styles.table} ${styles.withCreated}` : styles.table}>
      <Table
        caption={caption}
        captionHidden
        columns={columns}
        rows={rows}
        rowKey={(row) => row.taskId}
        rowLabel={rowLabel}
        emptyText=""
        selectedKey={selected}
        onSelect={(row) => onSelect(row.taskId)}
        onRowFocus={(row) => onSelect(row.taskId)}
        onOpen={onOpen}
        focusRequest={focusRequest}
        onFocusRequestHandled={onFocusRequestHandled}
      />
    </div>
  )
}

/** 途中で折らない短い値（日付・患者ID・カナ・括弧書き）。 */
function Unbroken({ children, className }: { children: ReactNode; className?: string }) {
  return (
    <span className={className === undefined ? styles.unbroken : `${styles.unbroken} ${className}`} data-unbroken>
      {children}
    </span>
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
            <Unbroken key={i}>{part}</Unbroken>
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
      <Unbroken>{at < 0 ? text : text.slice(0, at)}</Unbroken>
      {at >= 0 && <Unbroken>{text.slice(at)}</Unbroken>}
    </>
  )
}

/** 「受診なし（400日以内）」「予定なし（400日以内）」。括弧の中で折らずに列に収めるため、括弧書きは補足の大きさにする（V-15）。 */
function NoneWithinLookback({ text }: { text: string }) {
  return (
    <>
      {text}
      <Unbroken className={styles.sub}>（400日以内）</Unbroken>
    </>
  )
}

function PatientCell({ patient, sameKana, onOpen }: { patient: CarePatient; sameKana: boolean; onOpen: () => void }) {
  if (!patient.readable) {
    return (
      <>
        <div>
          <button type="button" className={`${styles.name} ${styles.nameless}`} tabIndex={-1} onClick={onOpen}>
            連携元で患者を読めない（氏名を出せません）
          </button>
        </div>
        <div>
          <Unbroken>
            患者ID <span className={styles.number}>{patientIdText(patient.patientKey)}</span>
          </Unbroken>
          （{unreadableText(patient.unreadableReason)}）
        </div>
      </>
    )
  }
  const state = sourceStateText(patient)
  return (
    <>
      <div>
        <button type="button" className={styles.name} tabIndex={-1} onClick={onOpen}>
          {patient.name ?? '氏名なし'}
        </button>
      </div>
      {state !== null && (
        <div className={styles.marks}>
          <Mark kind="caution">{state}</Mark>
        </div>
      )}
      <div className={styles.sub}>
        <Unbroken>{patient.kana ?? 'カナなし'}</Unbroken>
        {'　'}
        <Unbroken>{birthText(patient)}</Unbroken>
        {'　'}
        <Unbroken>{genderLabel(patient.gender)}</Unbroken>
        {'　'}
        <Unbroken>
          患者ID <span className={styles.number}>{patientIdText(patient.patientKey)}</span>
        </Unbroken>
        {sameKana && (
          <span className={styles.patientMarks}>
            <Mark kind="identity">同じ読みの患者がいます</Mark>
          </span>
        )}
      </div>
    </>
  )
}
