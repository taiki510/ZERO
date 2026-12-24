// 登録・終える・主担当の3つの窓に共通の、患者の枠（docs/specs/care-enrollment.md 11.4 の2）。
// 生年月日と患者IDを、氏名と同じ大きさ・太さで出す（REQ-801 の2）。値がない項目は「記録がありません」と書き、空欄にしない。
import { isSex, sexLabels } from '../../patients/format'
import { DialogPatient, formatDate, Mark, PatientNumber } from '../../ui'
import type { Item, ShownPatient } from './enrollmentText'

const NONE = '記録がありません'

export function PatientIdentity({ value, changed = [] }: { value: ShownPatient; changed?: readonly Item[] }) {
  const mark = (item: Item) =>
    changed.includes(item) && (
      <>
        {' '}
        <Mark kind="caution">変わった</Mark>
      </>
    )
  return (
    <DialogPatient
      strongIdentity
      name={
        <>
          {value.name ?? '氏名：記録がありません'}
          {mark('name')}
        </>
      }
      nameKana={
        <>
          {value.kana === null ? `カナ：${NONE}` : `（${value.kana}）`}
          {mark('kana')}
        </>
      }
      sex={
        <>
          {value.gender === null ? NONE : isSex(value.gender) ? sexLabels[value.gender] : `不明な値（${value.gender}）`}
          {mark('gender')}
        </>
      }
      birth={
        <>
          {value.birthDate === null ? NONE : `${formatDate(value.birthDate)}${value.age === null ? '' : `（満${value.age}歳）`}`}
          {mark('birthDate')}
        </>
      }
      patientNumber={<PatientNumber value={value.patientNumber} />}
    />
  )
}
