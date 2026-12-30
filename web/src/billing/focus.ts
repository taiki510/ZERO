// 会計連携の画面で、操作の後のフォーカスを置くときの共通の決まり（UI-7-6。#1330）。

const openDialog = () => document.querySelector('[role="dialog"]')

/** 今、重なる窓が開いているか。 */
export const dialogOpen = () => openDialog() !== null

/**
 * el にフォーカスを移してよいか。窓が開いている間は、その中へだけ移してよい（窓を開いている間に届いた照会の結果などで、後ろへ奪わない）。
 * 移さなかったときは、窓を閉じると、窓を開いた所へ戻る（Dialog）。
 */
export function mayFocus(el: Element): boolean {
  const dialog = openDialog()
  return dialog === null || dialog.contains(el)
}

/** フォーカスがどこにもないか（押したボタンが消えた・押せなくなった）。職員が動かしたフォーカスは奪わない。 */
export function focusLost(): boolean {
  const active = document.activeElement
  return active === null || active === document.body || active.matches(':disabled')
}

/** 操作の結果の知らせを、面が送られていても見える位置まで送る（UI-6-9）。見えていれば動かさない。 */
export function reveal(el: Element | null): void {
  // jsdom には scrollIntoView がない
  el?.scrollIntoView?.({ block: 'nearest' })
}
