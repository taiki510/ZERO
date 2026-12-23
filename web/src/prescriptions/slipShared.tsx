// 処方箋の画面（PS）と窓で共有する、小さな部品と決まり（docs/specs/prescription-slips.md 17節）。
import type { ReactNode } from 'react'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { EncounterDetail } from '../reception/api'
import { DialogContext, DialogPatient, formatDateOf, formatDate, formatTime, PatientNumber } from '../ui'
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
 * 今日かどうかはサーバーの serviceDateIsToday で決め、画面で計算しない。
 */
export function EncounterText({ encounter, isToday }: { encounter: EncounterDetail; isToday: boolean }) {
  // 日付をまたいで受け付けた記録はないので、受付の日付は診療日で出す
  const date = formatDateOf(encounter.acceptedAt) === formatDate(encounter.serviceDate) ? dateWithWeekday(encounter.serviceDate) : formatDateOf(encounter.acceptedAt)
  return (
    <span>
      {isToday ? '本日' : <strong>{date}</strong>} {formatTime(encounter.acceptedAt)} 受付
      {!isToday && <strong>（本日の受付ではありません）</strong>}　{encounter.department.name}　担当 {encounter.attendingPhysician.displayName ?? '不明な職員'}
    </span>
  )
}

export function SlipContext({ encounter, isToday, children }: { encounter: EncounterDetail; isToday: boolean; children: ReactNode }) {
  return (
    <DialogContext>
      <EncounterText encounter={encounter} isToday={isToday} />
      <span>{children}</span>
    </DialogContext>
  )
}
