// #1475：候補から選んでいない文字の印と、押すと自分が消えるボタンの2度押しの守り（holdRepress。UI-7-6）。
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { repressMs } from './holdRepress'
import { isUnpicked } from './unpicked'
import { UnpickedNotice } from './UnpickedNotice'

beforeEach(() => void vi.useFakeTimers())
afterEach(() => {
  vi.advanceTimersByTime(repressMs * 2)
  cleanup()
  vi.useRealTimers()
})

describe('#1475 isUnpicked：打った文字が、選んでいる値と違うか', () => {
  it.each([
    [null, '薬X', false],
    ['薬X', '薬X', false],
    [' 薬X ', '薬X', false],
    ['薬', '薬X', true],
    ['', '薬X', true],
    ['薬', '', true],
    ['', '', false],
  ])('打った文字=%j・選んでいる値=%j → %s', (typed, picked, expected) => {
    expect(isUnpicked(typed, picked)).toBe(expected)
  })
})

// 印が消えた所に［行を消す］が詰まってくる画面
function Screen({ onRemove }: { onRemove: () => void }) {
  const [open, setOpen] = useState(true)
  return (
    <>
      {open && <UnpickedNotice id="n" text="候補から選んでいません。" action="元の薬に戻す" disabled={false} onAction={() => setOpen(false)} />}
      <button type="button" onClick={onRemove}>行を消す</button>
    </>
  )
}
const at = (x: number, y: number, detail = 1) => ({ clientX: x, clientY: y, detail })
const restore = (init: object) => fireEvent.click(screen.getByRole('button', { name: '元の薬に戻す' }), init)
const remove = () => screen.getByRole('button', { name: '行を消す' })

describe('#1475 ［元の薬に戻す］の2度押しの2回目を、詰まってきたボタンに渡さない', () => {
  function start() {
    const onRemove = vi.fn<() => void>()
    render(<Screen onRemove={onRemove} />)
    return onRemove
  }

  it.each([0, 100, 200, repressMs - 1])('同じ所の2回目（%i ミリ秒後）は、ボタンにもフォーカスにも渡さない', (ms) => {
    const onRemove = start()
    restore(at(50, 60))
    vi.advanceTimersByTime(ms)
    expect(fireEvent.mouseDown(remove(), at(52, 61, 2))).toBe(false) // 既定の動き（フォーカスが移る）も止める
    fireEvent.click(remove(), at(52, 61, 2))
    expect(onRemove).not.toHaveBeenCalled()
  })

  it('続けて押している間は、3回目以降も渡さない。押すのをやめれば、同じ所でも押せる', () => {
    const onRemove = start()
    restore(at(50, 60))
    for (let i = 0; i < 3; i++) {
      vi.advanceTimersByTime(repressMs - 100)
      fireEvent.click(remove(), at(50, 60, i + 2))
    }
    expect(onRemove).not.toHaveBeenCalled()
    vi.advanceTimersByTime(repressMs)
    fireEvent.click(remove(), at(50, 60))
    expect(onRemove).toHaveBeenCalledOnce()
  })

  it('別の所の押しと、キーボードで押したときは、すぐに受ける', () => {
    const onRemove = start()
    restore(at(50, 60))
    fireEvent.click(remove(), at(50, 90))
    expect(onRemove).toHaveBeenCalledTimes(1)
    cleanup()
    vi.advanceTimersByTime(repressMs * 2)
    const byKey = start()
    restore(at(0, 0, 0))
    fireEvent.click(remove(), at(0, 0, 0))
    expect(byKey).toHaveBeenCalledOnce()
  })
})
