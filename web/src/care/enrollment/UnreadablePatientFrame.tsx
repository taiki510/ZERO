// 氏名を出せない患者の枠（継続管理の一覧から開く、登録を終える窓。#825 の画面の設計 5節の U3）。
// 基本情報の札から開く窓の患者の枠（PatientIdentity）と同じ形にし、1行目に患者IDだけを 20px の太字、2行目に連携元での状態を出す（UI-5-1）。
import { Notice } from '../../ui'
import type { PatientKey } from '../api'
import { patientIdText } from '../text'
import styles from './Enrollment.module.css'

export function UnreadablePatientFrame({ patientKey, state, warning }: { patientKey: PatientKey; state: string; warning: string }) {
  return (
    <div>
      <div className={styles.unreadable} data-part="dialog-patient">
        <span className={styles.sub}>対象の患者</span>
        <div>
          <span className={styles.sub}>患者ID</span> <span className={styles.unreadableId}>{patientIdText(patientKey)}</span>
        </div>
        <div>連携元での状態：{state}</div>
      </div>
      <Notice kind="warning">{warning}</Notice>
    </div>
  )
}
