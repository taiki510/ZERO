// #1598（HZ-901。PR #1617 の画面の確認 U3）：指示の面を操作している間は、面の高さの割り当てを替えない。大きさは e2e/draft-merge-focus.e2e.ts が測る。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useRef } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useHeldWhileIn } from './useHeldWhileIn'

function Panes({ want }: { want: boolean }) {
  const orders = useRef<HTMLElement>(null)
  const now = useHeldWhileIn(want, orders)
  return (
    <>
      <output>{String(now)}</output>
      <input aria-label="記録の欄" />
      <section ref={orders}>
        <input aria-label="薬の欄" />
        <p>指示の面の余白</p>
      </section>
      <div role="dialog">
        <button type="button">やめる</button>
      </div>
    </>
  )
}
const now = () => screen.getByRole('status').textContent
const focus = (el: HTMLElement) => act(() => el.focus())
const medicine = () => screen.getByLabelText('薬の欄')
const record = () => screen.getByLabelText('記録の欄')

describe('#1598・HZ-901・CF-V18：指示の面の高さは、そこを操作している間は替えない', () => {
  beforeEach(() => void vi.useFakeTimers())
  afterEach(() => {
    cleanup()
    vi.useRealTimers()
  })

  it('薬の欄を打っている間は、縮めるのも戻すのも待ち、記録の面へ移ってから替える', () => {
    const { rerender } = render(<Panes want={false} />)
    for (const want of [true, false]) {
      focus(medicine())
      rerender(<Panes want={want} />)
      expect(now(), '薬の欄にいる間').toBe(String(!want))
      focus(record())
      expect(now(), '記録の欄へ移った後').toBe(String(want))
    }
  })

  it('指示の面の余白を押した後（フォーカスは body）・窓の中にいる間も、指示の面を操作していると数える', () => {
    const { rerender } = render(<Panes want={false} />)
    fireEvent.mouseDown(screen.getByText('指示の面の余白'))
    fireEvent.mouseUp(screen.getByText('指示の面の余白'))
    rerender(<Panes want />)
    focus(screen.getByRole('button', { name: 'やめる' }))
    expect(now()).toBe('false')
  })

  it('記録の面をマウスで押して移った：押している間は替えず（押しが空振りする）、離した後に替える', () => {
    const { rerender } = render(<Panes want={false} />)
    focus(medicine())
    rerender(<Panes want />)
    fireEvent.mouseDown(record())
    focus(record())
    expect(now()).toBe('false')
    fireEvent.mouseUp(record())
    act(() => void vi.runAllTimers())
    expect(now()).toBe('true')
  })

  it('指示の面を使っていなければ、すぐ替える', () => {
    const { rerender } = render(<Panes want={false} />)
    focus(record())
    rerender(<Panes want />)
    expect(now()).toBe('true')
  })
})
