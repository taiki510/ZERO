// #1508：キーボードで押したボタンが消えて、書ける欄へフォーカスを移すときの、続けての押しの守り（holdRepressKey。UI-5-6）。
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { holdRepressKey, repressMs } from './holdRepress'

let field: HTMLTextAreaElement
beforeEach(() => {
  vi.useFakeTimers()
  field = document.createElement('textarea')
  document.body.append(field)
})
afterEach(() => {
  vi.advanceTimersByTime(repressMs * 2)
  vi.useRealTimers()
  field.remove()
})
/** 欄でキーを打つ。欄に届いて、既定の動き（改行・空白が入る）も止められていなければ true。 */
function key(name: string, init: KeyboardEventInit = {}): boolean {
  let arrived = false
  const listen = () => (arrived = true)
  field.addEventListener('keydown', listen)
  const allowed = field.dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true, cancelable: true, ...init }))
  field.removeEventListener('keydown', listen)
  return arrived && allowed
}

describe('#1508 holdRepressKey：切り替えの後の続けての押しを欄に渡さない', () => {
  it.each(['Enter', ' '])('続けての「%s」は、押し続け・3回目以降も渡さない。間を置けば渡す', (name) => {
    holdRepressKey()
    for (let i = 0; i < 3; i++) {
      vi.advanceTimersByTime(repressMs - 100)
      expect(key(name)).toBe(false)
    }
    vi.advanceTimersByTime(repressMs)
    expect(key(name)).toBe(true)
  })

  it('ほかのキー（文字・Tab）を打ったら渡し、その後の Enter も止めない', () => {
    for (const other of ['a', 'Tab']) {
      holdRepressKey()
      expect(key(other)).toBe(true)
      expect(key('Enter')).toBe(true)
    }
  })

  it('日本語入力の変換を確定する Enter は止めない', () => {
    holdRepressKey()
    expect(key('Enter', { isComposing: true })).toBe(true)
  })
})
