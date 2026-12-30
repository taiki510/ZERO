// 一覧の区画（#1409・#1363、experience-design.md 5.3）：どの行も選んでいないときのフォーカスの置き場。
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { ListArea } from './ListArea'

afterEach(cleanup)

const area = () => screen.getByText('一覧').closest<HTMLElement>('[tabindex="-1"]')!
const view = (focusRequest: number, rows = true) => (
  <>
    <input aria-label="欄" />
    <ListArea focusRequest={focusRequest}>
      <p>一覧</p>
      <input aria-label="中の欄" />
      <table>
        <tbody>
          {rows && (
            <>
              <tr tabIndex={-1}>
                <td>1行目</td>
              </tr>
              <tr tabIndex={0}>
                <td>2行目</td>
              </tr>
            </>
          )}
        </tbody>
      </table>
    </ListArea>
  </>
)

describe('#1409・HZ-015：一覧の区画 ListArea', () => {
  it('求めの数を進めたときだけ、区画へフォーカスを移す。0 のとき・同じ数の描き直しでは、欄から奪わない', () => {
    const { rerender } = render(view(0))
    expect(document.activeElement).toBe(document.body)
    rerender(view(1))
    expect(document.activeElement).toBe(area())
    screen.getByLabelText('欄').focus()
    rerender(view(1))
    expect(document.activeElement).toBe(screen.getByLabelText('欄'))
    rerender(view(2))
    expect(document.activeElement).toBe(area())
  })

  it('区画の ↓ は、Tab で入る行（1つだけの止まり）に入る。行がなければ動かない', () => {
    const { rerender } = render(view(1, false))
    fireEvent.keyDown(area(), { key: 'ArrowDown' })
    expect(document.activeElement).toBe(area())
    rerender(view(1))
    fireEvent.keyDown(area(), { key: 'ArrowDown' })
    expect(document.activeElement).toBe(screen.getByText('2行目').closest('tr'))
  })

  it('区画の中の欄での ↓ と、区画での Enter では、行へ移らない', () => {
    render(view(1))
    fireEvent.keyDown(area(), { key: 'Enter' })
    expect(document.activeElement).toBe(area())
    const inner = screen.getByLabelText('中の欄')
    inner.focus()
    fireEvent.keyDown(inner, { key: 'ArrowDown' })
    expect(document.activeElement).toBe(inner)
  })
})
