// 通し試験の「窓の中の要素が、画面の中に全部見えているか」の判定（lab-remaining-resend.e2e.ts から中身を変えずに移した。#550）。
// visible.ts の判定と違うのは、固定（position: fixed）の窓の扱いだけ。固定の要素は、DOM の上の区画の overflow では切り取られず、画面で切り取られる。
// 窓を描く場所がスクロールする区画の中（LX・LP）でも、その区画の枠では測らない。窓そのものと窓の中の区画の枠では、今までどおり測る。
// 祖先に固定の基準を変える指定（transform など）が付いたら、本物のブラウザと同じく、その祖先から上の枠でまた測る。
import type { Locator } from '@playwright/test'

export async function hiddenBecause(target: Locator): Promise<string | null> {
  return target.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const boxes = Array.from(range.getClientRects()).filter((r) => r.width > 0 && r.height > 0)
    if (boxes.length === 0 || el instanceof HTMLButtonElement) boxes.push(el.getBoundingClientRect())
    const clip = { left: 0, top: 0, right: window.innerWidth, bottom: window.innerHeight }
    const holdsFixed = (s: CSSStyleDeclaration) =>
      [s.transform, s.translate, s.rotate, s.scale, s.perspective, s.filter, s.backdropFilter].some((v) => v !== 'none') ||
      /layout|paint|strict|content/.test(s.contain) ||
      /transform|translate|rotate|scale|perspective|filter|contain/.test(s.willChange)
    let outOfAncestors = false
    for (let n: Element | null = el; n !== null && n !== document.documentElement; n = n.parentElement) {
      const style = getComputedStyle(n)
      if (outOfAncestors && !holdsFixed(style)) continue
      outOfAncestors = style.position === 'fixed'
      if (n === el || (style.overflowX === 'visible' && style.overflowY === 'visible')) continue
      const r = n.getBoundingClientRect()
      if (style.overflowX !== 'visible') {
        clip.left = Math.max(clip.left, r.left)
        clip.right = Math.min(clip.right, r.right)
      }
      if (style.overflowY !== 'visible') {
        clip.top = Math.max(clip.top, r.top)
        clip.bottom = Math.min(clip.bottom, r.bottom)
      }
    }
    for (const b of boxes) {
      if (b.left < clip.left - 1 || b.right > clip.right + 1 || b.top < clip.top - 1 || b.bottom > clip.bottom + 1) {
        return `はみ出している（上${Math.round(b.top)} 下${Math.round(b.bottom)}、見える範囲 上${Math.round(clip.top)} 下${Math.round(clip.bottom)}）`
      }
      const hit = document.elementFromPoint((b.left + b.right) / 2, (b.top + b.bottom) / 2)
      if (hit !== null && !el.contains(hit) && !hit.contains(el)) return `ほかの要素（${hit.tagName}）が重なっている`
    }
    return null
  })
}
