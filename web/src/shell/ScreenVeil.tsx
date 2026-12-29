// 残っている業務画面を見えなくして、「ログインの状態を確かめています…」だけを出す（#1402、docs/specs/web-shell.md 2.3節）。
//
// 業務画面だけでなく body の全体を見えなくする：窓と印刷用の写しは body の直下に出て、離れる前に送った要求の応答で後から増えることもある。
// display でなく visibility を使う：スクロールの位置と、測って決めた配置が、戻したときにそのまま残る。見えない要素は、押せず、Tab でも移れない。
import { useLayoutEffect } from 'react'
import { CheckingScreen } from './CheckingScreen'
import styles from './ScreenVeil.module.css'

export function ScreenVeil() {
  useLayoutEffect(() => {
    const before = document.activeElement
    const { visibility } = document.body.style
    document.body.style.visibility = 'hidden'
    // 見えない業務画面のキーの操作（F2 など）を動かさない。ブラウザのキー（再読み込みなど）は止めない。
    const hold = (event: KeyboardEvent) => event.stopPropagation()
    window.addEventListener('keydown', hold, true)
    return () => {
      window.removeEventListener('keydown', hold, true)
      document.body.style.visibility = visibility
      // 見えなくなった欄からは、ブラウザがフォーカスを外す。業務画面が残っていれば、離れる前の場所に戻す。
      const now = document.activeElement
      if ((now === null || now === document.body) && before instanceof HTMLElement && before.isConnected) before.focus({ preventScroll: true })
    }
  }, [])
  return (
    // 見えなくした body の中で、ここだけを見せる。
    <div className={styles.veil} style={{ visibility: 'visible' }}>
      <CheckingScreen />
    </div>
  )
}
