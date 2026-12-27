// 応答を待ってから開く確かめの窓を、見ていない所で開かないための印（docs/specs/ui-guidelines.md UI-5-11。#1296）。
// 窓の有無を見るだけでは足りない：離れる前の確かめは保存が終わった後に出ることがあり、［入力を捨てて移る］の後は窓が閉じていても移る途中のことがある。
import { createContext, useCallback, useContext, useEffect, useRef } from 'react'

/** 今の画面を離れる操作（画面の移動・別の患者・ログアウト・文書を書く画面）の進み具合。 */
export type Leaving = {
  /** 離れる操作が始まるか進むたびに変わる値。待つ前の値と違えば、その間に離れようとした。 */
  readonly mark: () => number
  /** 離れる操作の応答（離れる前の保存・移る先の読み出し・ログアウト）を待っているか。 */
  readonly inProgress: () => boolean
  /** 離れる操作を始める。返した関数で、応答を待つ間が終わったことを伝える。 */
  readonly begin: () => () => void
}

export const LeavingContext = createContext<Leaving>({ mark: () => 0, inProgress: () => false, begin: () => () => undefined })

/**
 * 確かめの窓を開く操作を押したときに呼ぶ。返した関数は、応答を待った後、窓を開く直前に呼ぶ（真なら開いてよい）。
 * 画面が消えた・待つ間に離れようとした・ほかの窓が出ている、のどれかなら偽。偽なら開かず、後から開き直しもしない（職員がもう一度押す）。
 * 開くときは flushSync で開く（開いた窓が、続けて応答を受け取ったほかの操作の判定に、すぐ見えるように）。
 */
export function useWindowGate(): () => () => boolean {
  const leaving = useContext(LeavingContext)
  const mounted = useRef(true)
  useEffect(() => {
    mounted.current = true
    return () => {
      mounted.current = false
    }
  }, [])
  return useCallback(() => {
    const pressed = leaving.mark()
    return () => mounted.current && !leaving.inProgress() && leaving.mark() === pressed && document.querySelector('[role="dialog"]') === null
  }, [leaving])
}
