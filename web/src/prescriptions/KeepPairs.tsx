// 時点と量の組（「昼 0.5錠」）を折らずに出す（#821 の画面の設計2節。HZ-104）。
// 「昼」が行の終わり、「0.5錠」が次の行の頭に分かれると、隣の時点の量と読み違える。折ってよいのは組と組の間（「・」の後ろ）だけ。
// 文そのもの（format.ts の timedText）は変えない：折れない空白や見えない文字を文に入れると、写して記録に貼ったときに残る。
import { Fragment, type ReactNode } from 'react'
import { timingLabels } from './api'
import styles from './KeepPairs.module.css'

/** 「時点の名前＋空白＋数字で始まる量と単位」と、続く「・」。 */
const pair = new RegExp(`((?:${Object.values(timingLabels).join('|')}) [0-9][^・（）\\s]{0,15}・?)`)

/** 処方の行の文（fullText・lineSummary・quantityText など）を、時点と量の組を折らずに出す。文の字は変えない。 */
export function KeepPairs({ children }: { children: string }): ReactNode {
  const pieces = children.split(pair)
  if (pieces.length === 1) return children
  // split は、括弧で取った組を奇数の位置に返す
  return pieces.map((text, i) =>
    i % 2 === 0 ? (
      text
    ) : (
      <Fragment key={i}>
        <span className={styles.pair}>{text}</span>
        <wbr />
      </Fragment>
    ),
  )
}
