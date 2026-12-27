// 本人の確かめ（HZ-205。docs/specs/appointments.md 13.5・13.6）：同じ読みの患者がいる・同一人物の疑いの印がある患者のときだけ、
// 生年月日を入れさせ、開いている患者の生年月日と合うまで実行のボタンを押せなくする。この照らしは画面だけのもので、サーバーには送らない。
import type { ReactNode, Ref } from 'react'
import { Notice, TextField } from '../ui'
import { checkBirth } from './format'
import styles from './BirthCheck.module.css'

type Props = {
  /** 欄の名前（「聞いた生年月日」「来院した方の生年月日」）。 */
  label: string
  /** 欄の前に出す1文。 */
  lead: string
  /** 合わないときの文（生年月日を含む）。 */
  mismatchText: string
  birthDate: string
  value: string
  onChange: (value: string) => void
  disabled?: boolean
  inputRef?: Ref<HTMLInputElement>
  /** 合わないときに文の後ろに置くもの（［患者を探し直す］など）。 */
  mismatchAction?: ReactNode
  /** 合わないときに文の下に出す直し方。 */
  remedy?: string
}

export function BirthCheck({ label, lead, mismatchText, birthDate, value, onChange, disabled, inputRef, mismatchAction, remedy }: Props) {
  const state = checkBirth(value, birthDate)
  const format = '19800101 か 1980/01/01 の形で入れてください'
  return (
    <Notice kind="warning">
      <p className={styles.lead}>同じ読みの患者（または同一人物の疑いの印のある患者）がいます。{lead}</p>
      <div className={styles.row}>
        <TextField
          label={`${label}*`}
          hint={state === 'empty' ? format : state === 'match' ? 'この患者と合っています' : undefined}
          error={state === 'invalid' ? `生年月日は ${format}` : state === 'mismatch' ? mismatchText : null}
          ref={inputRef}
          value={value}
          disabled={disabled}
          inputMode="numeric"
          autoComplete="off"
          size={12}
          onChange={(e) => onChange(e.target.value)}
        />
        {state === 'mismatch' && mismatchAction}
      </div>
      {state === 'mismatch' && remedy !== undefined && <p className={styles.lead}>{remedy}</p>}
    </Notice>
  )
}
