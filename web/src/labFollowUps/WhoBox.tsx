// 窓の対象の患者の枠（UI-5-1）。帯2と同じ識別（氏名・カナ・患者ID・生年月日と年齢・性別・同じ読みの印）を出す。対応の窓はどれもこれを使う。
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { DialogPatient, formatPatientNumber, Mark } from '../ui'

export function WhoBox({ patient }: { patient: PatientDetail }) {
  return (
    <DialogPatient
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={formatPatientNumber(patient.patientNumber)}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
      marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
    />
  )
}
