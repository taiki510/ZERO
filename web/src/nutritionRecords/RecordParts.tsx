// 栄養指導の記録の、画面をまたいで同じ形にする部品（4欄、時刻・時間・形・書いた人・依頼の行、窓の時刻の枠）。
import { hasVisibleText, notWritten } from '../nutritionRequests/text'
import type { StaffRef } from '../patients/api'
import { formatDateTime, Mark, StateLabel } from '../ui'
import type { Four, RequestLink } from './api'
import { letterNames, letters } from './draftEdit'
import styles from './nutrition.module.css'
import { formText, isUnread, minutesText, readStateText, requestText, staffName } from './text'

/** 4欄を読むだけで出す（空の欄は「記載なし」。改行は保つ）。 */
export function SoapList({ soap }: { soap: Four }) {
  return (
    <dl className={styles.soap}>
      {letters.map((k) => (
        <div key={k}>
          <dt>{letterNames[k]}</dt>
          <dd>{hasVisibleText(soap[k]) ? soap[k] : <span className={styles.none}>{notWritten}</span>}</dd>
        </div>
      ))}
    </dl>
  )
}

/** 指導を始めた時刻・時間・形・書いた人・依頼（「依頼なし」は文字で出す）。 */
export function RecordFacts({ record, request, now }: { record: { clinicalAt: string; guidanceMinutes: number | null; guidanceForm: string | null; author?: StaffRef }; request: RequestLink | null; now: string }) {
  return (
    <p className={styles.line}>
      <span>
        <span className={styles.key}>指導を始めた時刻</span>
        {formatDateTime(record.clinicalAt)}
      </span>
      <span>
        <span className={styles.key}>時間</span>
        {minutesText(record.guidanceMinutes)}
      </span>
      <span>
        <span className={styles.key}>形</span>
        {formText(record.guidanceForm)}
      </span>
      {record.author !== undefined && (
        <span>
          <span className={styles.key}>書いた人</span>
          {staffName(record.author)}
        </span>
      )}
      <span>
        <span className={styles.key}>依頼</span>
        {requestText(request, now)}
      </span>
    </p>
  )
}

/** 依頼した医師から見た状態の札（15.8）。未読は目に留まる形、取消（未確かめ）は注意の形、読んだものは静かな形。 */
export function ReadStateLabel({ state, unreadText }: { state: string; unreadText?: string }) {
  const text = state === 'unread' && unreadText !== undefined ? unreadText : readStateText(state)
  if (state === 'voided_unacknowledged') return <Mark kind="caution">{text}</Mark>
  if (isUnread(state)) return <StateLabel kind="unconfirmed">{text}</StateLabel>
  if (state === 'voided') return <StateLabel kind="voided">{text}</StateLabel>
  if (state === 'read') return <StateLabel kind="acknowledged">{text}</StateLabel>
  return <StateLabel kind="plain">{text}</StateLabel>
}
