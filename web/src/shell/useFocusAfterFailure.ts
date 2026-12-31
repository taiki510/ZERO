// 認証まわりで送ったものが失敗した後の、フォーカスの行き先（#824）。送っている間はボタンを押せなくするので、そのままだと
// フォーカスが body に落ち、ロック画面では続く Tab・Enter で「別の利用者でログインする」が押せてしまう。
import { useLayoutEffect, useState, type RefObject } from 'react'

export type FocusAfterFailure = {
  /** 送ったときにフォーカスがあった要素（押したボタン・Enter を押した欄）。 */
  origin: Element | null
  /** 移す先。 */
  target: RefObject<HTMLElement | null>
  /** 送るときに消した欄。どれかに書き始めていたら移さない。 */
  cleared: readonly RefObject<HTMLInputElement | null>[]
  /** フォーカスを移した後にすること（移した先のまわりまで見えるように送る、など）。移さなかったときは呼ばない。 */
  moved?: (target: HTMLElement) => void
}

/**
 * 失敗の知らせを出すのと同じ更新で呼ぶと、知らせが出てボタンが押せる状態に戻った描画の後に、フォーカスを移す。
 * 待つ間に職員が別の所（欄・ボタン）へ移っていた・消した欄に書き始めていたら、動かさない。
 */
export function useFocusAfterFailure(): (request: FocusAfterFailure) => void {
  const [request, setRequest] = useState<FocusAfterFailure | null>(null)
  useLayoutEffect(() => {
    if (request === null) return
    const active = document.activeElement
    // 対話は、押せなくなったボタンのフォーカスを自分（枠）へ戻す。body と同じく、移す先を含む要素にあるだけなら、別の所へ移ったとみなさない。
    if (active !== null && active !== request.origin && !active.contains(request.target.current)) return
    if (request.cleared.some((field) => (field.current?.value ?? '') !== '')) return
    const target = request.target.current
    target?.focus()
    if (target !== null) request.moved?.(target)
  }, [request])
  return setRequest
}
