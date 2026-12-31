// 固定の行の下にある「送る区画」の中身を、固定の行が伸び縮みしても画面の同じ位置に保つ（過去の記録。#1415 の PR B）。
//
// 知らせを固定の行に置くと、知らせが出た・消えたときに区画の上の端が動き、読んでいる行や押したボタンが知らせの高さだけ動く。
// 区画の中の動き（読み直しで行が増えたなど）はブラウザが補う（scroll anchoring）が、区画そのものが動いた分は補わないので、ここで送りを足し引きする。
import { useCallback, useLayoutEffect, useRef, type RefObject } from 'react'

/** pad：区画の頭の余白。知らせの高さを先に空けておく画面では、知らせと入れ替わりに詰まるので、中身の始まり（top + pad）で動きを数える。 */
type Place = { readonly top: number; readonly bottom: number; readonly pad: number; readonly scroll: number }

function placeOf(pane: HTMLElement): Place {
  const box = pane.getBoundingClientRect()
  return { top: box.top, bottom: box.bottom, pad: Number.parseFloat(getComputedStyle(pane).paddingTop) || 0, scroll: pane.scrollTop }
}

/** フォーカスの印が端で切れないように空ける幅（px）。 */
const ring = 4

/** 区画の中の操作（重なる窓の中のものと、区画そのものを除く）で、フォーカスのあるもの。 */
function focusedIn(pane: HTMLElement): HTMLElement | null {
  const el = document.activeElement
  return el instanceof HTMLElement && el !== pane && pane.contains(el) && el.closest('[role="dialog"]') === null ? el : null
}

function keepPlace(pane: HTMLElement, before: Place): void {
  const box = placeOf(pane)
  const moved = box.top + box.pad - (before.top + before.pad)
  if (Math.abs(moved) < 0.5 && Math.abs(box.top - before.top) < 0.5) return
  // 区画が広がると、下の端まで送っていた分はブラウザが先に送りを戻している。戻す前の送りから数え、二重に引かない。
  const atEnd = pane.scrollTop >= pane.scrollHeight - pane.clientHeight - 1
  const was = moved < 0 && atEnd ? Math.min(Math.max(before.scroll, pane.scrollTop), pane.scrollTop - moved) : pane.scrollTop
  // 一番上にあるときに知らせが出たら、そのまま下げる（絞り込みの欄の上を隠さない）。
  if (was > 0 && Math.abs(moved) >= 0.5) pane.scrollTop = Math.max(0, was + moved)

  // 見えていた欄・ボタンが、狭くなった区画の外に出たら、見える所まで送る（打っている欄を知らせの陰に入れない。UI-4-7）。
  const el = focusedIn(pane)
  if (el === null) return
  const now = el.getBoundingClientRect()
  const beforeTop = before.top + before.pad + (now.top - box.top - box.pad + pane.scrollTop) - was
  if (beforeTop < before.top - 1 || beforeTop + now.height > before.bottom + 1) return
  if (now.top < box.top + ring) pane.scrollTop -= box.top + ring - now.top
  else if (now.bottom > box.bottom - ring) pane.scrollTop += Math.min(now.bottom - box.bottom + ring, now.top - box.top - ring)
}

/** 区画の頭に空けておく高さ（px）の性質の名前。初めの値（0px）は画面が style で入れ、画面の CSS が区画の頭の余白に足す。 */
const heldName = '--pane-held'

/**
 * 区画の頭に空けておく高さ（held）を決め直して当てる。区画の中のボタンを押して（pressed）知らせが消えたときは、消えた分を空けたままにする：
 * 詰めると中身が上がり、続けての押しが、上がってきた別の操作（一覧の［取消にする］など）に当たる。次に知らせが出たら、空けた分から先に使う。
 */
function holdRoom(pane: HTMLElement, before: Place, held: number, pressed: boolean): number {
  const now = placeOf(pane)
  const moved = now.top + now.pad - (before.top + before.pad)
  const rose = pressed && moved < 0
  const next = rose || moved > 0 ? Math.max(0, held - moved) : held
  if (next === held) return held
  pane.style.setProperty(heldName, `${next}px`)
  // 区画が広がったときに、下の端まで送っていた分をブラウザが先に戻していたら、元に戻す。
  if (rose) pane.scrollTop = before.scroll
  return next
}

/**
 * 送る区画の ref を渡す。描画のたびと、区画の大きさが変わったとき（描画を伴わない、帯2の高さの変化など）に照らす。
 * presses：区画の中の、知らせを消しうるボタンを押した回数。押した後の描画で知らせが消えても、ボタンを動かさない。
 */
export function useSteadyPane(ref: RefObject<HTMLElement | null>, presses: number): void {
  const last = useRef<Place | null>(null)
  const held = useRef(0)
  const seen = useRef(presses)
  const keep = useCallback(() => {
    const pane = ref.current
    if (pane === null) return
    if (last.current !== null) keepPlace(pane, last.current)
    last.current = placeOf(pane)
  }, [ref])
  useLayoutEffect(() => {
    const pane = ref.current
    if (pane !== null && last.current !== null) held.current = holdRoom(pane, last.current, held.current, presses !== seen.current)
    seen.current = presses
    keep()
  })
  useLayoutEffect(() => {
    const pane = ref.current
    if (pane === null) return
    const scrolled = () => {
      if (last.current !== null) last.current = { ...last.current, scroll: pane.scrollTop }
    }
    // 空けた所が画面の外に出たら、空けるのをやめる。同じ分だけ送りも戻すので、見えている中身は動かない。
    const settled = () => {
      if (held.current === 0 || pane.scrollTop < held.current) return
      held.current = 0
      pane.style.setProperty(heldName, '0px')
      keep()
    }
    pane.addEventListener('scroll', scrolled, { passive: true })
    pane.addEventListener('scrollend', settled)
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(keep)
    observer?.observe(pane)
    return () => {
      pane.removeEventListener('scroll', scrolled)
      pane.removeEventListener('scrollend', settled)
      observer?.disconnect()
    }
  }, [ref, keep])
}
