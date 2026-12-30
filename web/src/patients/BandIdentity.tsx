// 選んだ行の帯の、患者の識別（患者ID・氏名・カナ・生年月日（年齢）・性別・取り違えの印）。押す前に大きく読ませる（HZ-001・UI-3-10。#820）。
import type { ReactNode } from 'react'
import { PatientNumber } from '../ui'
import type { IdentityRow } from './api'
import { formatBirth, sexLabels } from './format'
import { RowIdentityMarks } from './RowIdentityMarks'
import frame from './PatientFrame.module.css'

export function BandIdentity({ row, children }: { row: IdentityRow; /** 識別の後ろに続ける、行の中身（対象など）。 */ children?: ReactNode }) {
  return (
    <div className={frame.bandIdentity}>
      選んだ行：患者ID <PatientNumber value={row.patientNumber} />
      {`　${row.name}（${row.nameKana}）　${formatBirth(row.birthDate, row.age)}　${sexLabels[row.sex]}`}
      {(row.hasSameKana || row.hasActiveIdentityLink) && (
        <span className={frame.inlineMarks}>
          <RowIdentityMarks row={row} />
        </span>
      )}
      {children}
    </div>
  )
}

/** どの行も選んでいない間の帯。操作は出さない。選んだときに一覧が縮んで、選んだ行が帯の下に隠れないよう、選んだときと同じ高さを取る（#1409）。 */
export function BandNotChosen({ text }: { text: string }) {
  return (
    <div className={frame.band}>
      <div className={frame.bandIdentity}>{text}</div>
      <div className={frame.bandActions} />
    </div>
  )
}
