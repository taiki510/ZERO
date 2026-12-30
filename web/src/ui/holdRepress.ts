// 押すと自分が消えるボタンの、2度押しの2回目を受けない守り（#1475、UI-7-6）。
// ボタンが消えて面が詰まると、同じ所に別の欄・ボタン（［行を消す］など）が来る。2回目がそこに当たって、フォーカスが移る・行が消えるのを防ぐ。

/** 1回目の押しから、同じ所の続けての押しを受けない長さ（ミリ秒）。OS の2度押しの長さ（およそ500ミリ秒）より長くとる。 */
export const repressMs = 1000
/** 「同じ所」とみなす、ポインターのずれ（ピクセル）。別の所を押した操作は止めない。 */
const nearPx = 8
const kinds = ['mousedown', 'click', 'dblclick'] as const

/** 押したボタンの click で呼ぶ。キーボードで押したとき（detail が 0）は、フォーカスを移した先に2回目が届くので何もしない。 */
export function holdRepress(first: { readonly detail: number; readonly clientX: number; readonly clientY: number }): void {
  if (first.detail === 0) return
  let timer = 0
  const release = () => {
    for (const kind of kinds) document.removeEventListener(kind, hold, true)
  }
  const wait = () => {
    window.clearTimeout(timer)
    timer = window.setTimeout(release, repressMs)
  }
  function hold(e: MouseEvent) {
    if (Math.hypot(e.clientX - first.clientX, e.clientY - first.clientY) > nearPx) return
    e.preventDefault()
    e.stopPropagation()
    wait() // 3回目以降も、続いている間は受けない
  }
  for (const kind of kinds) document.addEventListener(kind, hold, true)
  wait()
}

/**
 * キーボードで押したボタンが消えて、フォーカスを書ける欄へ移すときに呼ぶ。続けての Enter・空白キーを受けない（欄に空の行や空白が入るのを防ぐ。#1508、UI-5-6）。
 * ほかのキーを打ったら、職員が欄に書き始めたものとして、そこで止めるのをやめる（日本語入力の確定の Enter も止めない）。
 */
export function holdRepressKey(): void {
  let timer = 0
  const release = () => {
    window.clearTimeout(timer)
    document.removeEventListener('keydown', hold, true)
  }
  const wait = () => {
    window.clearTimeout(timer)
    timer = window.setTimeout(release, repressMs)
  }
  function hold(e: KeyboardEvent) {
    if (e.isComposing || (e.key !== 'Enter' && e.key !== ' ')) {
      release()
      return
    }
    e.preventDefault()
    e.stopPropagation()
    wait() // 押し続け・3回目以降も、続いている間は受けない
  }
  document.addEventListener('keydown', hold, true)
  wait()
}
