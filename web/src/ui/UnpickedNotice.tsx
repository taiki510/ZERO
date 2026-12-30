import type { MouseEventHandler } from 'react'
import { Button } from './Button'
import styles from './UnpickedNotice.module.css'

type Props = {
  /** 文の id。欄の aria-describedby に渡す（1文字ごとに読み上げないよう、role="alert" にはしない）。 */
  id: string
  /** 何が起きていて、今どの値のままか（「候補から選んでいません。今の薬は「…」のままです。」）。 */
  text: string
  /** 戻すボタンの文字（［元の薬に戻す］［打った文字を消す］）。 */
  action: string
  disabled: boolean
  onAction: MouseEventHandler<HTMLButtonElement>
}

/** 打って探して選ぶ欄に、候補から選んでいない文字が残っている間の印と、戻すボタン（#1475、ui-guidelines.md 4節）。欄のすぐ下、候補の一覧の上に置く。 */
export function UnpickedNotice({ id, text, action, disabled, onAction }: Props) {
  return (
    <span className={styles.box} data-unpicked="">
      <span id={id} className={styles.text}>
        {text}
      </span>
      <Button className={styles.action} disabled={disabled} onClick={onAction}>
        {action}
      </Button>
    </span>
  )
}
