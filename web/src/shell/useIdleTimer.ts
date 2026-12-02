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
//
// onActivity は、時間の内の操作があったときだけ呼ぶ（ロックする操作では呼ばない）。画面はこれでサーバーに操作を知らせ、
// 入力が続いている間にサーバーのセッションが失効しないようにする（authentication.md 3.3節の5。PR #115 の臨床安全レビュー必須1）。
import { useEffect, useRef } from 'react'

/**
 * 操作をサーバーに知らせる間隔（ミリ秒）。自動ロックの時間の5分の1（5秒〜60秒）。
 * サーバーの無操作の時刻は、最後の操作からこの間隔までしか遅れないので、入力が続く間は失効しない。
 */
export function activityReportIntervalMs(timeoutMs: number): number {
  return Math.min(60_000, Math.max(5_000, Math.floor(timeoutMs / 5)))
}

const activityEvents = ['keydown', 'mousedown', 'mousemove', 'pointerdown', 'wheel', 'touchstart', 'scroll'] as const

export function useIdleTimer(timeoutMs: number, onIdle: () => void, enabled: boolean, onActivity?: () => void): void {
  const onIdleRef = useRef(onIdle)
  const onActivityRef = useRef(onActivity)
  useEffect(() => {
    onIdleRef.current = onIdle
    onActivityRef.current = onActivity
  }, [onIdle, onActivity])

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
      const now = Date.now()
      // 端末の時計が戻ると、最後の操作の時刻が未来になり、ロックが戻った分だけ遅れる。
      // 戻りを検知したら基準を今に取り直し、遅れを timeoutMs までに抑える（#114）。
      if (now < lastActivity) lastActivity = now
      const remaining = Math.min(lastActivity + timeoutMs - now, timeoutMs)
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
      onActivityRef.current?.()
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
