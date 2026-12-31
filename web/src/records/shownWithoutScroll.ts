// 要素が、面を送らなくても見えているかの判定。予診の記録（PreinterviewPanel.tsx。#1362）、受付の段の知らせ（AcceptPanel.tsx。#1302）、住所・電話番号の変更の知らせ（PatientScreen.tsx。#1391）が使う。

/** 面を送らなくても、要素の上から下までが見えているか（スクロールする区画と画面の中に入っているか）。 */
export function shownWithoutScroll(el: HTMLElement): boolean {
  const box = el.getBoundingClientRect()
  let top = 0
  let bottom = window.innerHeight
  for (let p = el.parentElement; p !== null; p = p.parentElement) {
    if (getComputedStyle(p).overflowY === 'visible') continue
    const clip = p.getBoundingClientRect()
    top = Math.max(top, clip.top)
    bottom = Math.min(bottom, clip.bottom)
  }
  return box.top >= top - 1 && box.bottom <= bottom + 1
}
