// 表のますから文字がはみ出していないかを測る（K1 の V-15 と K10 の V-54 で使う。missed-lab.e2e.ts から移した。PR #1251 のコードの推奨 R1、#825）。
import type { Locator } from '@playwright/test'

/** 文字が自分の列（ます）の右の端からはみ出しているます。はみ出すと、隣の列の文字に重なって読めない（PR #1076 の M1）。行の終わりに残る空白は見えないので測らない。 */
export async function cellsOverflowing(rows: Locator): Promise<string[]> {
  return rows.evaluateAll((trs) =>
    trs.flatMap((tr, i) =>
      Array.from(tr.children).flatMap((td, column) => {
        let right = 0
        const texts = document.createTreeWalker(td, NodeFilter.SHOW_TEXT)
        for (let node = texts.nextNode(); node !== null; node = texts.nextNode()) {
          for (const word of (node.textContent ?? '').matchAll(/\S+/g)) {
            const range = document.createRange()
            range.setStart(node, word.index)
            range.setEnd(node, word.index + word[0].length)
            for (const r of range.getClientRects()) right = Math.max(right, r.right)
          }
        }
        const over = right - td.getBoundingClientRect().right
        return over > 0 ? [`${i + 1}行目の${column + 1}列目「${td.textContent}」が ${Math.round(over)}px`] : []
      }),
    ),
  )
}
