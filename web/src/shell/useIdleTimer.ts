// 離席時の自動ロックの、画面側の時計（NFR-012 の画面側、#93）。
//
// 操作（キー入力・マウス・タッチ・スクロール）がないまま timeoutMs が過ぎたら onIdle を呼ぶ。
// enabled が false の間（ロック中など）は数えず、操作でも何も起きない。
// これは画面の内容を隠すための補助で、セッションが有効かどうかはサーバーが判断する（NFR-012 の2）。
//
// 時間は「最後に操作した時刻」と Date.now() の差で判断する。setTimeout の経過だけで数えると、
// 隠れたタブでのタイマーの間引きや端末のスリープで時計が遅れ、ロックの時間を過ぎても患者の画面が
// 見えたままになるため。タイマーは確かめる時機を作るだけで、次の時機にも時刻の差で判断する。
// - タイマーが動いたとき、タブが見えるようになったとき（visibilitychange）、窓に戻ったとき（focus）に確かめる
// - 操作があったときも、先に時刻の差を確かめる。スリープから戻った直後のマウスの動きで、
//   数え直してロックを逃すことがないようにする
import { useEffect, useRef } from 'react'

const activityEvents = ['keydown', 'mousedown', 'mousemove', 'pointerdown', 'wheel', 'touchstart', 'scroll'] as const

export function useIdleTimer(timeoutMs: number, onIdle: () => void, enabled: boolean): void {
  const onIdleRef = useRef(onIdle)
  useEffect(() => {
    onIdleRef.current = onIdle
  }, [onIdle])

  useEffect(() => {
    if (!enabled) return undefined
    let lastActivity = Date.now()
    let fired = false
    let timer: ReturnType<typeof setTimeout> | undefined

    const schedule = (delayMs: number) => {
      if (timer !== undefined) clearTimeout(timer)
      timer = setTimeout(checkElapsed, delayMs)
    }

    /** 最後の操作からの経過を確かめ、過ぎていればロックする。過ぎていなければ残りの時間で確かめ直す。 */
    function checkElapsed(): boolean {
      if (fired) return true
      const remaining = lastActivity + timeoutMs - Date.now()
      if (remaining <= 0) {
        fired = true
        if (timer !== undefined) clearTimeout(timer)
        timer = undefined
        onIdleRef.current()
        return true
      }
      schedule(remaining)
      return false
    }

    const onActivity = () => {
      // 時間を過ぎていたら、操作で数え直さずにロックする。
      if (checkElapsed()) return
      lastActivity = Date.now()
      schedule(timeoutMs)
    }

    const onVisibleOrFocus = () => {
      checkElapsed()
    }

    schedule(timeoutMs)
    for (const type of activityEvents) {
      window.addEventListener(type, onActivity, { capture: true, passive: true })
    }
    document.addEventListener('visibilitychange', onVisibleOrFocus)
    window.addEventListener('focus', onVisibleOrFocus)
    return () => {
      if (timer !== undefined) clearTimeout(timer)
      for (const type of activityEvents) {
        window.removeEventListener(type, onActivity, { capture: true })
      }
      document.removeEventListener('visibilitychange', onVisibleOrFocus)
      window.removeEventListener('focus', onVisibleOrFocus)
    }
  }, [timeoutMs, enabled])
}
