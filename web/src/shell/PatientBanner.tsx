// 開いている患者を示す領域（帯2。REQ-204 の表示の場所、#93）。
// すべての業務画面の決まった位置に置き、患者を開いていないときも領域そのものは消さない（UI-3-3）。
// #87 では、識別情報5つ（UI-3-1）と同一人物の疑いの印（REQ-209 の2。相手の氏名は出さない）、
// 新しい患者を登録している間の表示（docs/specs/patients-ui.md 3節）を出す。#88 で、患者IDの専用の型（PatientId）、開いていないときの文（UI-3-3）を足した。アレルギーの印は #89。
import type { ReactNode } from 'react'
import { formatBirth, formatPatientNumber, sexLabels, type Sex } from '../patients/format'
import type { PatientId } from '../patients/patientId'
import styles from './PatientBanner.module.css'

export type { Sex, PatientId }

/** 業務画面で開いている患者（タブごとに持つ。サーバーのセッションには持たない）。 */
export type PatientRef = {
  /** 内部の患者ID（uuid）。画面には出さない。 */
  readonly patientId: PatientId
  /** 開くときに選んだ理由（選ばせる設定のときだけ）。読み直すときに同じ理由を渡す。 */
  readonly accessReason: string | null
}

/** 帯2に出す患者の識別情報。 */
export type OpenPatient = {
  readonly patientNumber: string
  readonly name: string
  readonly kana: string
  /** YYYY-MM-DD */
  readonly birthDate: string
  /** サーバーが返した年齢（画面では数えない） */
  readonly age?: number
  readonly sex: Sex
  readonly hasSameKana?: boolean
  /** 同一人物の疑いの相手（患者IDだけ。氏名は出さない）。 */
  readonly linkedPatients?: readonly { readonly patientId: PatientId; readonly patientNumber: string }[]
}

type Props = {
  patient: OpenPatient | null
  /** 新しい患者を登録している間（まだ登録されていない）。 */
  registering?: boolean
  /** 患者を読み込んでいる間（前の患者の内容を出さない。UI-6-1）。 */
  loading?: boolean
  /** 帯2の変化の知らせ（読み上げにも届ける。UI-3-6）。 */
  notice?: string | null
  onOpenLinked?: (patientId: PatientId, patientNumber: string) => void
  onShowLinks?: () => void
  /** 帯2のアレルギーの表示（#89。docs/specs/patient-background.md 13.3節）。患者を開いている間は常に出す。 */
  allergy?: ReactNode
}

export function PatientBanner({ patient, registering, loading, notice, onOpenLinked, onShowLinks, allergy }: Props) {
  const linked = patient?.linkedPatients ?? []
  // 切り替えの知らせ（UI-3-6）。印の行と同じ行に置く（帯2の高さを抑える。UI-2-7）。読み上げにも届けるため、要素は常に置く。
  const noticeLine = (
    <p role="status" className={styles.notice}>
      {notice ?? ''}
    </p>
  )
  return (
    <section aria-label="開いている患者" className={[styles.banner, notice ? styles.changed : ''].filter(Boolean).join(' ')}>
      {registering ? (
        <p className={styles.empty}>新しい患者を登録しています（まだ登録されていません）</p>
      ) : loading ? (
        <p className={styles.empty}>患者を読み込んでいます…</p>
      ) : patient === null ? (
        <p className={styles.empty}>患者を開いていません</p>
      ) : (
        // 項目名と値を組ごとの箱に入れ、折り返しを組の切れ目でだけ起こす（#966 の画面の設計 2.2。値だけが次の段へ分かれると、
        // どの項目の値かを読み違える）。並びの順は変えない（体験の設計 3.1）。
        <dl className={styles.fields}>
          <div className={styles.pair}>
            <dt>患者ID</dt>
            <dd className={`${styles.number} patient-number`}>{formatPatientNumber(patient.patientNumber)}</dd>
          </div>
          <div className={styles.pair}>
            <dt>カナ</dt>
            <dd>{patient.kana}</dd>
          </div>
          <div className={styles.pair}>
            <dt>氏名</dt>
            <dd className={styles.name}>{patient.name}</dd>
          </div>
          <div className={styles.pair}>
            <dt>生年月日</dt>
            <dd>{formatBirth(patient.birthDate, patient.age)}</dd>
          </div>
          <div className={styles.pair}>
            <dt>性別</dt>
            <dd>{sexLabels[patient.sex]}</dd>
          </div>
        </dl>
      )}
      <div className={styles.marksRow}>
        {!registering && !loading && patient !== null && (
          // 印の行。順は 同姓同名、アレルギー、同一人物の疑い（patients-ui.md 3節、patient-background.md 13.3節）。
          // 印の行は1行に収める（experience-design.md 3.1。アレルギーを別の行にすると帯2が高くなり、UI-2-7 の目安を超える）。
          <div className={styles.marks}>
            {patient.hasSameKana && <span className="tag">同じ読みの患者あり</span>}
            {allergy}
            {linked.slice(0, 2).map((l) => (
              <span key={l.patientId} className="tag">
                同一人物の疑い：
                <button type="button" className="link-button" onClick={() => onOpenLinked?.(l.patientId, l.patientNumber)}>
                  患者ID {formatPatientNumber(l.patientNumber)}
                </button>
              </span>
            ))}
            {linked.length > 2 && (
              <button type="button" className="link-button" onClick={onShowLinks}>
                ほか {linked.length - 2} 人
              </button>
            )}
          </div>
        )}
        {noticeLine}
      </div>
    </section>
  )
}
