// 続けて届いた2回目の押し（2度押し）を受けない守り（docs/specs/preinterview.md 15.6。HZ-104・HZ-132。#531・#1362）。
// 予診の記録（画面P の帯）と、予診の訂正・取消の窓が同じ守りを使う。
import { useMemo, useRef } from 'react'

/**
 * 答えが届いてから（その後に受けなかった押しがあれば、最後のその押しから）、マウス・指の押しを受けるまでの長さ（ミリ秒）。
 * click の detail だけで見分けないのは、間が OS の2度押しの長さ（およそ500ミリ秒）を超えた2回目が、1回目の押しとして届くため。
 */
export const guardMs = 1000

export type PressGuard = {
  /** 同じ場所のボタンの働きが替わった・もう一度押せるようになった時に呼ぶ。ここから続けての押しを数え始める。 */
  readonly arm: () => void
  /**
   * 押しを受けてよいか。clicks は click の detail。
   * 受けなかった押しからも数え直す：連打の間隔が短ければ、何回目でも受けない（arm から数えるだけだと、約600ミリ秒おきの3回目が通る）。
   * キーボードは0で、答えの後はフォーカスがボタンを離れているので、Enter の続けての押しは届かない。
   */
  readonly takes: (clicks: number) => boolean
}

export function usePressGuard(): PressGuard {
  const from = useRef<number | null>(null)
  return useMemo(
    () => ({
      arm: () => {
        from.current = performance.now()
      },
      takes: (clicks) => {
        if (clicks === 0 || from.current === null) return true
        const now = performance.now()
        if (clicks === 1 && now - from.current >= guardMs) return true
        from.current = now
        return false
      },
    }),
    [],
  )
}
