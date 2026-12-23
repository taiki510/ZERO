// 処方箋の画面（PS）と窓で共有する、小さな部品と決まり（docs/specs/prescription-slips.md 17節）。
import type { ReactNode } from 'react'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { DialogContext, DialogPatient, formatTime, PatientNumber } from '../ui'
import type { SlipVisit } from './slipFlow'
import { dateWithWeekday } from './slipText'

export function SlipPatient({ patient }: { patient: PatientDetail }) {
  return (
    <DialogPatient
      label="対象の患者："
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
    />
  )
}

/**
 * 対象の受付（日付・時刻・診療科・担当医）。今日の受付でなければ、日付を太字にして「（本日の受付ではありません）」を添える（17.2）。
 * 受付の項目を読めなかったときは、診療日だけで出し、読めなかったことを文字で出す（17.18）。
 */
export function VisitText({ visit }: { visit: SlipVisit }) {
  const { detail, isToday } = visit
  return (
    <span>
      {isToday ? '本日' : <strong>{dateWithWeekday(visit.serviceDate)}</strong>} {detail !== null && `${formatTime(detail.acceptedAt)} `}受付
      {!isToday && <strong>（本日の受付ではありません）</strong>}
      {'　'}
      {detail === null ? '受付の時刻・診療科・担当医を読み込めませんでした。' : `${detail.department.name}　担当 ${detail.attendingPhysician.displayName ?? '不明な職員'}`}
    </span>
  )
}

export function SlipContext({ visit, children }: { visit: SlipVisit; children: ReactNode }) {
  return (
    <DialogContext>
      <VisitText visit={visit} />
      <span>{children}</span>
    </DialogContext>
  )
}
