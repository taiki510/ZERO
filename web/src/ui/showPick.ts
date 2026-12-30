import { useLayoutEffect, type RefObject } from 'react'

/**
 * 打って探して選ぶ欄で、候補が出たとき・↑↓で移ったとき・印が出たときに、欄と選んでいる候補が見える位置まで面を送る（#1475）。
 * 低い画面（1366×660）では、欄が面の下の端にあると候補が面の外に出て、見ていない薬を Enter で選んでしまうため。
 * 後に送るものほど優先する：全部は入らない面では、印より欄、欄より選んでいる候補（Enter で入るもの）を見せる。
 * フォーカスが欄にないとき（応答を待つ間にほかの欄へ移った後）は、書いている所を動かさないよう送らない。
 * shown は出している候補（出していなければ null）、active は選んでいる候補の番号、unpicked は印を出しているか。
 */
export function useShowPick(input: RefObject<HTMLInputElement | null>, shown: object | null, active: number, unpicked: boolean): void {
  useLayoutEffect(() => {
    const at = input.current
    if (at === null || document.activeElement !== at || (shown === null && !unpicked)) return
    const byId = (name: string) => document.getElementById(at.getAttribute(name) ?? '')
    const list = byId('aria-controls')
    const current = list?.querySelector('[aria-selected="true"]') ?? list?.firstElementChild
    // jsdom には scrollIntoView がない
    for (const el of [byId('aria-describedby')?.closest('[data-unpicked]'), at, current]) el?.scrollIntoView?.({ block: 'nearest' })
  }, [input, shown, active, unpicked])
}
