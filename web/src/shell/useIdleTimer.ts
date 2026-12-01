// 離席時の自動ロックの、画面側の時計（NFR-012 の画面側、#93）。
//
// 操作（キー入力・マウス・タッチ・スクロール）がないまま timeoutMs が過ぎたら onIdle を呼ぶ。
// 操作があるたびに数え直す。enabled が false の間（ロック中など）は数えず、操作でも何も起きない。
// これは画面の内容を隠すための補助で、セッションが有効かどうかはサーバーが判断する（NFR-012 の2）。
import { useEffect, useRef } from 'react'

const activityEvents = ['keydown', 'mousedown', 'mousemove', 'pointerdown', 'wheel', 'touchstart', 'scroll'] as const

export function useIdleTimer(timeoutMs: number, onIdle: () => void, enabled: boolean): void {
  const onIdleRef = useRef(onIdle)
  useEffect(() => {
    onIdleRef.current = onIdle
  }, [onIdle])

  useEffect(() => {
    if (!enabled) return undefined
    let timer: ReturnType<typeof setTimeout> | undefined
    const restart = () => {
      if (timer !== undefined) clearTimeout(timer)
      timer = setTimeout(() => onIdleRef.current(), timeoutMs)
    }
    restart()
    for (const type of activityEvents) {
      window.addEventListener(type, restart, { capture: true, passive: true })
    }
    return () => {
      if (timer !== undefined) clearTimeout(timer)
      for (const type of activityEvents) {
        window.removeEventListener(type, restart, { capture: true })
      }
    }
  }, [timeoutMs, enabled])
}
