// 予約を作る段の「次回の目安から」の枠と、予約した後に目安と予約を並べる表（docs/specs/next-visit-guide.md 14.5。見本 design/mocks/next-visit-booking.html）。
// 差・「早い／遅い」は出さず、並べるだけにする（14.8）。
import { staffName } from '../patients/api'
import { kindLabels } from '../appointments/format'
import type { AppointmentKind } from '../appointments/api'
import { formatServiceDate } from '../reception/format'
import { formatDate, formatTime, PatientNumber } from '../ui'
import { guideText, nextAppointmentText } from './format'
import { setGuideOf, useGuideSource, type GuideSource, type SourceReads } from './useGuideSource'
import styles from './GuideSource.module.css'

function encounterText(reads: SourceReads): string {
  const e = reads.encounter
  if (e.kind === 'loading') return '受付の内容を読み込んでいます…'
  if (e.kind === 'failed') return '受付の内容を読み込めませんでした。'
  return `${formatDate(e.value.serviceDate).slice(5)} ${formatTime(e.value.acceptedAt)} の受付（${e.value.department.name}　担当 ${staffName(e.value.attendingPhysician)}）`
}

export function GuideSourceFrame({ source, reads }: { source: GuideSource; reads: SourceReads }) {
  const { encounter, guide } = reads
  const set = setGuideOf(guide)
  const failed = encounter.kind === 'failed' || guide.kind === 'failed'
  return (
    <div role="group" aria-label="次回の目安から" className={styles.source}>
      <p>
        <strong>次回の目安から：</strong>
        {encounterText(reads)}　目安の患者：患者ID <PatientNumber value={source.patientNumber} /> {source.name}
      </p>
      <p>
        {guide.kind === 'loading' && '次回の目安を読み込んでいます…'}
        {guide.kind === 'failed' && '次回の目安を読み込めませんでした。'}
        {guide.kind === 'ok' && (
          <>
            {set === null ? '次回の目安：未記録' : `${guideText(set)}　${set.memo === null ? 'メモなし' : `メモ：${set.memo}`}`}
            {`　次回の検査あり：${guide.value.nextVisitLabCount === 0 ? 'なし' : `${guide.value.nextVisitLabCount}件`}`}
          </>
        )}
      </p>
      {encounter.kind === 'ok' && encounter.value.nextAppointment !== undefined && <p>次の予約：{encounter.value.nextAppointment === null ? 'なし' : nextAppointmentText(encounter.value.nextAppointment)}</p>}
      {failed && (
        <p>
          <button type="button" onClick={reads.reread}>
            読み直す
          </button>
        </p>
      )}
    </div>
  )
}

/** 予約した後：目安を読み直し、この予約と並べる（読み直すあいだに医師が変えていれば、新しい目安が出る。9節）。 */
export function GuideAndBooked({ source, booked }: { source: GuideSource; booked: { serviceDate: string; startTime: string; kind: AppointmentKind } }) {
  const reads = useGuideSource(source)
  const { guide, encounter } = reads
  const set = setGuideOf(guide)
  return (
    <table className={styles.pair}>
      <tbody>
        <tr>
          <th scope="row">次回の目安{guide.kind === 'ok' ? `（${formatTime(guide.at)} 時点）` : ''}</th>
          <td>
            {guide.kind === 'loading' && '読み込んでいます…'}
            {guide.kind === 'failed' && (
              <>
                読み込めませんでした{' '}
                <button type="button" onClick={reads.reread}>
                  次回の目安を読み直す
                </button>
              </>
            )}
            {guide.kind === 'ok' && (set === null ? '未記録' : guideText(set))}
          </td>
          <td>{encounter.kind === 'ok' ? `${formatDate(encounter.value.serviceDate).slice(5)} ${formatTime(encounter.value.acceptedAt)} の受付` : ''}</td>
        </tr>
        <tr>
          <th scope="row">この予約</th>
          <td>
            {formatServiceDate(booked.serviceDate)}
            {booked.startTime}
          </td>
          <td>{kindLabels[booked.kind]}</td>
        </tr>
      </tbody>
    </table>
  )
}
