// 記録の確定の窓の「この受付の処方」の行（prescriptions-ui.md 4.6。#821 の画面の設計の決定1。HZ-115・HZ-104）。
// 分からないことを「なし」と読ませない：一覧を読めていない・処方を作れたか分からない・窓を開いた後に下書きが現れた、を注意の形で書く。確定は止めない（下書きがあればサーバーが止める）。
import type { CreateDoubt, PrescriptionSummary } from '../prescriptions/PrescriptionPanel'
import { Mark } from '../ui'
import styles from './confirmLines.module.css'

type Props = {
  /** 処方の一覧から数えた件数。一覧を読めていなければ null。 */
  summary: PrescriptionSummary
  doubt: CreateDoubt
  /** 確定を送った後か（送信中・結果が分からない間）。［やめる］へは案内しない（［確定されたか確かめる］の案内と食い違うため）。 */
  sent: boolean
}

export function RxNow({ summary, doubt, sent }: Props) {
  const unsure = doubt === 'unsure'
  const unread = summary === null || doubt === 'unread'
  const drafts = unread ? 0 : summary.drafts
  const known = !unread && !unsure && drafts === 0
  return (
    <p className={styles.line}>
      この受付の処方：
      {unread ? (
        <Mark kind="caution">{`確かめられていません（処方の一覧を読み込めていません）。${unsure ? '前の操作で処方を作れたかも確かめられていません。' : ''}`}</Mark>
      ) : (
        <>
          {known && summary.finalized === 0 ? 'なし' : `確定 ${summary.finalized} 件`}
          {drafts === 0 ? '。' : '・'}
          {drafts > 0 && <Mark kind="caution">{`下書き ${drafts} 件。下書きを確定するか破棄するまで、記録は確定できません。`}</Mark>}
          {unsure && <Mark kind="caution">前の操作で処方を作れたか確かめられていません。</Mark>}
        </>
      )}
      記録を確定すると、この受付に処方を足せなくなります。
      {!known && !sent && '［やめる］を押して、処方の面を見てください。'}
    </p>
  )
}
