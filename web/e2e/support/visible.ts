// 通し試験の「画面の中に全部見えているか」の判定（missed-lab.e2e.ts から中身を変えずに移した。#561）。
// 「見える」は、文字の全部の行が、画面の中・切り取る祖先（スクロールする区画）の中に入り、上に何も重なっていないこと（1px までのずれは許す）。
import { expect, type Locator } from '@playwright/test'

/** 要素の文字（文字のない入力の欄は枠）の全部が見えているか。見えていなければ、隠れているわけを返す。 */
export async function hiddenBecause(target: Locator): Promise<string | null> {
  return target.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const boxes = Array.from(range.getClientRects()).filter((r) => r.width > 0 && r.height > 0)
    if (boxes.length === 0 || el instanceof HTMLTextAreaElement || el instanceof HTMLButtonElement) boxes.push(el.getBoundingClientRect())
    const clip = { left: 0, top: 0, right: window.innerWidth, bottom: window.innerHeight }
    // position: fixed の要素（窓の後ろの幕）は画面を基準に置かれ、その外側の区画（main など）では切り取られない（CSS の決まり。#823）。
    // 窓の中の区画での切り取りと、画面の端は、今までどおり数える。transform などで fixed の基準になる祖先があれば、そこからまた数える。
    let outsideFixed = false
    for (let n: Element | null = el; n !== null && n !== document.documentElement; n = n.parentElement) {
      const style = getComputedStyle(n)
      if (outsideFixed) {
        const holdsFixed =
          [style.transform, style.translate, style.scale, style.rotate, style.perspective, style.filter, style.backdropFilter].some((v) => v !== 'none' && v !== '') ||
          /transform|translate|scale|rotate|perspective|filter/.test(style.willChange) ||
          /paint|layout|strict|content/.test(style.contain)
        if (!holdsFixed) continue
      }
      outsideFixed = style.position === 'fixed'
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

export async function expectSeen(items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target, `${name} がない`).toHaveCount(1)
    expect.soft(await hiddenBecause(target), `${name} の全部が見えない`).toBeNull()
  }
}
