// #1322（リスクA）の受入テストの部品：出た窓（role="dialog"）を、描き直しの1回だけ出て消えたものも含めて全部数える（ui-guidelines.md UI-5-11 の「窓を2つ重ねない」）。
// すぐ消えた窓も数えるのは、2度押しの2回目が当たりうるため。名前を .tsx の部品にすると CI の規則が実装のファイルと数えるので、試験のファイルにした（addendumTestkit.test.tsx と同じ形）。
import { act, cleanup, render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'

export const titleOf = (d: Element) => d.querySelector('h2')?.textContent ?? ''

let shown: string[] = []
/** 数えた窓の要素。まとめて足された木の、親と子の両方の知らせで同じ窓を2回数えない。 */
let counted = new WeakSet<Element>()
let most = 0
let observer: MutationObserver | null = null

export function startWatching() {
  shown = []
  counted = new WeakSet()
  most = 0
  const count = (records: MutationRecord[]) => {
    for (const r of records)
      for (const n of r.addedNodes)
        if (n instanceof Element)
          for (const d of n.matches('[role="dialog"]') ? [n] : n.querySelectorAll('[role="dialog"]')) {
            if (counted.has(d)) continue
            counted.add(d)
            shown.push(titleOf(d))
          }
    most = Math.max(most, document.querySelectorAll('[role="dialog"]').length)
  }
  observer = new MutationObserver(count)
  observer.observe(document.body, { childList: true, subtree: true })
}
export function stopWatching() {
  observer?.disconnect()
  observer = null
}
/** 今までに出た窓の見出し（出た順）。 */
export const shownWindows = (): readonly string[] => shown
/** 窓が同時に2つ以上出たことがない。 */
export const expectNeverStacked = () => expect(most, `同時に出た窓の数。出た窓：${shown.join(' → ')}`).toBeLessThanOrEqual(1)
/** この見出しの窓が、一度も出ていない。 */
export const expectNeverShown = (titles: readonly string[]) => expect(shown.filter((t) => titles.includes(t)), `出た窓：${shown.join(' → ')}`).toEqual([])
/** 見えない所（隠れたタブの面の中など）に開いた窓がない。見えない窓があると、ほかの窓を開かない判定に当たり、理由の分からない行き止まりになる。 */
export const expectNoHiddenWindow = () => expect([...document.querySelectorAll('[role="dialog"]')].map(titleOf), '見えない所に開いた窓がある').toEqual(screen.queryAllByRole('dialog').map(titleOf))
/** この窓だけが出ていて、フォーカスもその中にある（後ろの画面に移っていると、Esc も Tab も窓に届かない）。 */
export function expectOnly(title: string | RegExp): HTMLElement {
  expectNoHiddenWindow()
  const all = screen.getAllByRole('dialog')
  expect(all.map(titleOf)).toEqual([expect.stringMatching(title)])
  expect(all[0].contains(document.activeElement), 'フォーカスが、出ている窓の中にない').toBe(true)
  return all[0]
}

if (expect.getState().testPath?.endsWith('windowWatch.test.tsx') === true)
  describe('試験の部品：出た窓を全部数える', () => {
    const Win = ({ title }: { title: string }) => (
      <div role="dialog">
        <h2>{title}</h2>
      </div>
    )
    it('すぐ消えた窓と、同時に出た数を数える', async () => {
      startWatching()
      const view = render(<div />)
      view.rerender(<div><Win title="一つ目" /></div>)
      await act(async () => undefined)
      view.rerender(<div />)
      await act(async () => undefined)
      expect(shownWindows()).toEqual(['一つ目'])
      expectNeverStacked()
      expect(() => expectNeverShown(['一つ目'])).toThrow()
      expectNeverShown(['二つ目'])
      view.rerender(<div><Win title="一つ目" /><Win title="二つ目" /></div>)
      await act(async () => undefined)
      expect(expectNeverStacked).toThrow()
      expect(() => expectOnly('一つ目')).toThrow()
      expectNoHiddenWindow()
      view.rerender(<div hidden><Win title="三つ目" /></div>)
      expect(expectNoHiddenWindow).toThrow()
      stopWatching()
      cleanup()
    })
  })
