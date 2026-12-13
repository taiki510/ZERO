// 患者IDの表示（UI-8-5・UI-3-9、visual-design.md 3.1節）。7桁にそろえ、0とO・1とlを見分けやすい等幅の字体で出す。
import { formatPatientNumber } from './format'
import { useZeroLook } from './lookContext'
import styles from './PatientNumber.module.css'

/** 患者IDを7桁で出す（ID・数値の欄の字体。UI-8-5）。 */
export function PatientNumber({ value }: { value: string }) {
  const zero = useZeroLook()
  return <span className={zero ? styles.patientNumber : 'patient-number'}>{formatPatientNumber(value)}</span>
}
