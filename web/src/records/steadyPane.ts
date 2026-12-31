// 固定の行の下にある「送る区画」の中身を、固定の行が伸び縮みしても画面の同じ位置に保つ（過去の記録。#1415 の PR B）。
//
// 知らせを固定の行に置くと、知らせが出た・消えたときに区画の上の端が動き、読んでいる行や押したボタンが知らせの高さだけ動く。
// 区画の中の動き（読み直しで行が増えたなど）はブラウザが補う（scroll anchoring）が、区画そのものが動いた分は補わないので、ここで送りを足し引きする。
import { useCallback, useLayoutEffect, useRef, type RefObject } from 'react'

type Place = { readonly top: number; readonly bottom: number; readonly scroll: number }

/** フォーカスの印が端で切れないように空ける幅（px）。 */
const ring = 4

/** 区画の中の操作（重なる窓の中のものと、区画そのものを除く）で、フォーカスのあるもの。 */
function focusedIn(pane: HTMLElement): HTMLElement | null {
  const el = document.activeElement
  return el instanceof HTMLElement && el !== pane && pane.contains(el) && el.closest('[role="dialog"]') === null ? el : null
}

function keepPlace(pane: HTMLElement, before: Place): void {
  const box = pane.getBoundingClientRect()
  const moved = box.top - before.top
  if (Math.abs(moved) < 0.5) return
  // 区画が広がると、下の端まで送っていた分はブラウザが先に送りを戻している。戻す前の送りから数え、二重に引かない。
  const atEnd = pane.scrollTop >= pane.scrollHeight - pane.clientHeight - 1
  const was = moved < 0 && atEnd ? Math.min(Math.max(before.scroll, pane.scrollTop), pane.scrollTop - moved) : pane.scrollTop
  // 一番上にあるときに知らせが出たら、そのまま下げる（絞り込みの欄の上を隠さない）。
  if (was > 0) pane.scrollTop = Math.max(0, was + moved)

  // 見えていた欄・ボタンが、狭くなった区画の外に出たら、見える所まで送る（打っている欄を知らせの陰に入れない。UI-4-7）。
  const el = focusedIn(pane)
  if (el === null) return
  const now = el.getBoundingClientRect()
  const beforeTop = before.top + (now.top - box.top + pane.scrollTop) - was
  if (beforeTop < before.top - 1 || beforeTop + now.height > before.bottom + 1) return
  if (now.top < box.top + ring) pane.scrollTop -= box.top + ring - now.top
  else if (now.bottom > box.bottom - ring) pane.scrollTop += Math.min(now.bottom - box.bottom + ring, now.top - box.top - ring)
}

/** 送る区画の ref を渡す。描画のたびと、区画の大きさが変わったとき（描画を伴わない、帯2の高さの変化など）に照らす。 */
export function useSteadyPane(ref: RefObject<HTMLElement | null>): void {
  const last = useRef<Place | null>(null)
  const keep = useCallback(() => {
    const pane = ref.current
    if (pane === null) return
    if (last.current !== null) keepPlace(pane, last.current)
    const box = pane.getBoundingClientRect()
    last.current = { top: box.top, bottom: box.bottom, scroll: pane.scrollTop }
  }, [ref])
  useLayoutEffect(keep)
  useLayoutEffect(() => {
    const pane = ref.current
    if (pane === null) return
    const scrolled = () => {
      if (last.current !== null) last.current = { ...last.current, scroll: pane.scrollTop }
    }
    pane.addEventListener('scroll', scrolled, { passive: true })
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(keep)
    observer?.observe(pane)
    return () => {
      pane.removeEventListener('scroll', scrolled)
      observer?.disconnect()
    }
  }, [ref, keep])
}
