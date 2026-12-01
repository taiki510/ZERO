// 開いている患者を示す領域（REQ-204 の表示の場所、#93）。
// すべての業務画面の決まった位置に置き、患者を開いていないときも領域そのものは消さない。
// 表示の中身（年齢、同姓同名の印、アレルギーの印など）と、患者の取り違えの防止は #88（T-16）で作る。

export type Sex = 'male' | 'female' | 'other' | 'unknown'

/** 画面で開いている患者の識別情報（表示用）。 */
export type OpenPatient = {
  readonly patientId: string
  readonly name: string
  readonly kana: string
  /** YYYY-MM-DD */
  readonly birthDate: string
  readonly sex: Sex
}

const sexLabels: Record<Sex, string> = {
  male: '男',
  female: '女',
  other: 'その他',
  unknown: '不明',
}

export function PatientBanner({ patient }: { patient: OpenPatient | null }) {
  return (
    <section aria-label="開いている患者" className="patient-banner">
      {patient === null ? (
        <p className="patient-banner-empty">患者を開いていない</p>
      ) : (
        <dl className="patient-banner-fields">
          <dt>患者ID</dt>
          <dd>{patient.patientId}</dd>
          <dt>氏名</dt>
          <dd>{patient.name}</dd>
          <dt>カナ</dt>
          <dd>{patient.kana}</dd>
          <dt>生年月日</dt>
          <dd>{patient.birthDate}</dd>
          <dt>性別</dt>
          <dd>{sexLabels[patient.sex]}</dd>
        </dl>
      )}
    </section>
  )
}
