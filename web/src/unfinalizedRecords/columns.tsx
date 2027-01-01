// 記録の下書きの一覧（RD1・RD2）の、両方の表にある列（docs/specs/unfinalized-records.md 12.3・12.4）。
import { formatServiceDate } from '../reception/format'
import { formatTime, Mark, type Column } from '../ui'
import { PHYSICIAN_ADDENDUM, type DraftFacts } from './api'
import { Two } from './cells'
import styles from './drafts.module.css'
import { clinicDateOf, isOtherDay, typeText } from './text'

export const clinicalAtColumn = <T extends DraftFacts>(): Column<T> => ({
  key: 'clinicalAt',
  header: '診療の日時',
  noWrap: true,
  cell: (r) => <Two first={formatServiceDate(clinicDateOf(r.clinicalAt))} second={`${formatTime(r.clinicalAt)}${r.recordType === PHYSICIAN_ADDENDUM ? '　追記の書き始め' : ''}`} />,
})

export const serviceDateColumn = <T extends DraftFacts>(today: string): Column<T> => ({
  key: 'serviceDate',
  header: '受付の日',
  noWrap: true,
  cell: (r) => {
    const other = isOtherDay(r)
    return (
      <>
        {formatServiceDate(r.serviceDate)}
        {(r.serviceDate === today || other) && (
          <span className={styles.row2}>
            {r.serviceDate === today && '本日'}
            {r.serviceDate === today && other && '　'}
            {other && <Mark kind="caution">診療の日と違う</Mark>}
          </span>
        )}
      </>
    )
  },
})

export const typeColumn = <T extends DraftFacts>(): Column<T> => ({ key: 'type', header: '種類', cell: (r) => <span className={styles.name}>{typeText(r.recordType)}</span> })
