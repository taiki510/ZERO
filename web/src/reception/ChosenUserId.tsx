// 担当医の欄の下に出す、選んだ医師の利用者ID（同じ氏名の候補がいるときだけ。#1451）。
// 選択の欄は幅を超えた文字を黙って切るので、長い氏名・利用者ID でも全部が読めるように、欄の外にも出す。
import styles from './ChosenUserId.module.css'

export function ChosenUserId({ userId }: { userId: string }) {
  return (
    <span className={styles.line}>
      選んだ担当医の利用者ID：<span className={styles.userId}>{userId}</span>
    </span>
  )
}
