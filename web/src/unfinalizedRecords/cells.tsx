// 記録の下書きの一覧（RD1・RD2）の、ますの中身（docs/specs/unfinalized-records.md 12.3・12.4）。
import type { ReactNode } from 'react'
import type { IdentityRow } from '../patients/api'
import { sexLabels } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { formatDate, formatDateOf, formatTime, StateLabel } from '../ui'
import type { DraftFacts } from './api'
import styles from './drafts.module.css'
import { stateText, stillReadText } from './text'

export const Two = ({ first, second }: { first: ReactNode; second: ReactNode }) => (
  <>
    {first}
    {second !== null && <span className={styles.row2}>{second}</span>}
  </>
)

/** 氏名（カナ）と取り違えの印。読めなかった患者を空欄にしない（「患者がいない」と読ませない）。 */
export function PatientName({ patient }: { patient: IdentityRow | null }) {
  if (patient === null) return <>患者の情報を読めませんでした</>
  return (
    <>
      <span className={styles.name}>{patient.name}</span>
      <span className={`${styles.row2} ${styles.name}`}>{patient.nameKana}</span>
      <RowIdentityMarks row={patient} />
    </>
  )
}

export const PatientBirth = ({ patient }: { patient: IdentityRow | null }) => (patient === null ? <>―</> : <Two first={formatDate(patient.birthDate)} second={`（満${patient.age}歳）　${sexLabels[patient.sex]}`} />)

export function DraftState({ row, children }: { row: DraftFacts; children?: ReactNode }) {
  const still = stillReadText(row)
  return (
    <>
      <StateLabel kind="draft">{stateText(row.versionNumber)}</StateLabel>
      {still !== null && <span className={styles.row2}>{still}</span>}
      {children}
    </>
  )
}

export const LastSaved = ({ at }: { at: string }) => <Two first={formatDateOf(at)} second={formatTime(at)} />
