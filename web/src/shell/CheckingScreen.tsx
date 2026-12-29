// セッションを確かめている間の画面（起動時・読み込み直しを待つ間・記憶からの復元の後）。
import { AuthFrame } from './AuthFrame'
import styles from './AuthFrame.module.css'

export function CheckingScreen() {
  return (
    <AuthFrame>
      <div className={styles.card}>
        <p role="status">ログインの状態を確かめています…</p>
      </div>
    </AuthFrame>
  )
}
