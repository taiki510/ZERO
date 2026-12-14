// 開いた段・知らせまで画面を動かす（#422 の画面の確認の指摘。上に留めた患者の帯の陰に入れない）。

/**
 * 要素の上端が、上に留めた業務画面の上部（患者の帯。.workspace-header）のすぐ下に来るように画面を動かす。
 * 開いた段・知らせが帯の陰に入らないようにする（ui-guidelines の「開いた所まで画面を動かす」）。
 * #666 から帯は枠の固定の行で、動くのは本体の区画の中だけなので、帯の陰には入らない（.workspace-header は見つからず、余白だけを付ける）。
 */
export function revealBelowHeader(el: HTMLElement | null): void {
  if (el === null || typeof el.scrollIntoView !== 'function') return
  const header = document.querySelector('.workspace-header')
  const offset = header instanceof HTMLElement ? header.getBoundingClientRect().height : 0
  el.style.scrollMarginTop = `${Math.ceil(offset) + 8}px`
  el.scrollIntoView({ block: 'start' })
}
