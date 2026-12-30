// 応答を待ってから開く確かめの窓を、見ていない所で開かないための印（docs/specs/ui-guidelines.md UI-5-11。#1296）。
// 窓の有無を見るだけでは足りない：離れる前の確かめは保存が終わった後に出ることがあり、［入力を捨てて移る］の後は窓が閉じていても移る途中のことがある。
import { createContext, useCallback, useContext, useEffect, useRef, type RefObject } from 'react'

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

/** ほかの窓（どの画面のものでも）が出ているか。出ている間は、窓を重ねず、フォーカスも後ろの画面へ移さない（UI-5-11・UI-7-6）。 */
export const dialogIsOpen = (): boolean => document.querySelector('[role="dialog"]') !== null

/** フォーカスがどこにもないか（body に落ちた、または押せなくなった所に残っている）。職員が移した先からは奪わない（UI-7-9）。 */
export function focusIsLost(): boolean {
  const active = document.activeElement
  return active === null || active === document.body || active.matches(':disabled')
}

/**
 * 確定の窓を開かずに終わったときの知らせ（HZ-191。押しただけで確定したと思わせない）。button は、もう一度押すボタンの名前。
 * 前の確定の結果が分かっていない下書きでも事実と合うように、「確定していません」とは書かない。
 */
export const notProceeded = (button: string): string => `確定へ進んでいません。確定するときは、もう一度［${button}］を押してください。`

/**
 * 確かめの窓を開く操作を押したときに呼ぶ。返した関数は、応答を待った後、窓を開く直前に呼ぶ（真なら開いてよい）。
 * 画面が消えた・待つ間に離れようとした・ほかの窓が出ている、のどれかなら偽。偽なら開かず、後から開き直しもしない（職員がもう一度押す）。
 * place は、窓を描く面。タブを移って隠れている間も偽（見えない窓を開くと、見えないまま、ほかの窓も開かなくなる。#1322）。
 * 開くときは flushSync で開く（開いた窓が、続けて応答を受け取ったほかの操作の判定に、すぐ見えるように）。
 */
export function useWindowGate(place?: RefObject<HTMLElement | null>): () => () => boolean {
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
    const hidden = () => (place?.current?.closest('[hidden]') ?? null) !== null
    return () => mounted.current && !leaving.inProgress() && leaving.mark() === pressed && !hidden() && !dialogIsOpen()
  }, [leaving, place])
}

/** 要素を縦にスクロールする、いちばん近い区画。 */
export function scrollPane(el: Element): HTMLElement | null {
  for (let p = el.parentElement; p !== null; p = p.parentElement) {
    const y = getComputedStyle(p).overflowY
    if (y === 'auto' || y === 'scroll') return p
  }
  return null
}

/**
 * 確定の窓を開かずに終わった知らせ（el）が、面の外に隠れたままにならないようにする（UI-6-9）。知らせが見えるようになった時点で、面を1回だけそこまで送る。
 * 知らせが頼むボタンの行（actions。なければ、知らせのすぐ次の要素）も一緒に見せる（UI-6-2）。両方は入らない低い面では、知らせの1行目を優先する。
 * タブを移っている間に出た知らせは、その面に戻って見えたときに送る。フォーカスは移さない。同じ面の欄を書いている間は送らない。
 * shown は出している知らせ（出していなければ null）。
 */
export function useReveal(el: RefObject<HTMLElement | null>, shown: unknown, actions?: RefObject<HTMLElement | null>): void {
  useEffect(() => {
    const at = el.current
    if (shown === null || at === null || typeof ResizeObserver === 'undefined') return
    const seen = new ResizeObserver(() => {
      if (at.offsetHeight === 0) return // まだ隠れた面にある
      seen.disconnect()
      const active = document.activeElement
      const pane = scrollPane(at)
      if (active?.matches('input, textarea, select') === true && (at.closest('[role="tabpanel"]') ?? pane)?.contains(active) === true) return
      ;(actions?.current ?? at.nextElementSibling)?.scrollIntoView({ block: 'nearest' })
      // 後に送る知らせを優先する。面より高い知らせは、nearest だと下の端に合って1行目が隠れるので、上の端に合わせる
      at.scrollIntoView({ block: pane !== null && at.offsetHeight > pane.clientHeight ? 'start' : 'nearest' })
    })
    seen.observe(at)
    return () => seen.disconnect()
  }, [el, shown, actions])
}
