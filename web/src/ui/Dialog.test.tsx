// 重なる画面（Dialog）の部品の、フォーカスの決まり（UI-7-6）を確かめる。架空の文だけを使う（patients/ui.test.tsx から移した。#664）。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it } from 'vitest'
import { Dialog } from './Dialog'

afterEach(() => cleanup())

/** 押すと自分を押せなくする（送信の間の確かめの画面と同じ形）。 */
function Sending({ removeButton = false }: { removeButton?: boolean }) {
  const [sending, setSending] = useState(false)
  return (
    <>
      <button type="button">後ろの画面のボタン</button>
      <Dialog title="送る前に確かめてください">
        <p>送る内容</p>
        {!(removeButton && sending) && (
          <button type="button" disabled={sending} onClick={() => setSending(true)}>
            送る
          </button>
        )}
      </Dialog>
    </>
  )
}

describe('Dialog（UI-7-6）', () => {
  it('UI-7-6：押したボタンが押せなくなっても、フォーカスはダイアログの中に残り、Tab で後ろの画面へ出ない', async () => {
    render(<Sending />)
    const dialog = screen.getByRole('dialog', { name: '送る前に確かめてください' })
    const send = screen.getByRole('button', { name: '送る' })
    send.focus()
    fireEvent.click(send)
    await act(async () => {})
    expect(document.activeElement).toBe(dialog)
    // 押せる操作がないので、Tab は既定の動き（後ろの画面へ移る）を止める。
    expect(fireEvent.keyDown(dialog, { key: 'Tab' })).toBe(false)
    expect(fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true })).toBe(false)
  })

  it('UI-7-6：押したボタンが消えて body に落ちても、ダイアログに戻す', async () => {
    render(<Sending removeButton />)
    const dialog = screen.getByRole('dialog', { name: '送る前に確かめてください' })
    const send = screen.getByRole('button', { name: '送る' })
    send.focus()
    fireEvent.click(send)
    await act(async () => {
      await new Promise((r) => window.setTimeout(r, 0))
    })
    expect(document.activeElement).toBe(dialog)
  })

  it('UI-7-6：ダイアログそのものにフォーカスがあるとき、Tab・Shift+Tab は中の最初・最後の操作へ移す（外へ出さない）', () => {
    render(
      <Dialog title="確かめ" onCancel={() => undefined}>
        <button type="button">やめる</button>
        <button type="button">送る</button>
      </Dialog>,
    )
    const dialog = screen.getByRole('dialog', { name: '確かめ' })
    expect(document.activeElement).toBe(dialog)
    expect(fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true })).toBe(false)
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '送る' }))
    dialog.focus()
    expect(fireEvent.keyDown(dialog, { key: 'Tab' })).toBe(false)
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'やめる' }))
  })

  it('UI-7-6：外の別の要素にあるフォーカスは奪わない（重なる画面どうしで取り合わない）', async () => {
    function Two() {
      const [n, setN] = useState(0)
      return (
        <>
          <input aria-label="外の欄" onChange={() => setN((x) => x + 1)} />
          <Dialog title="確かめ">
            <p>{n}</p>
          </Dialog>
        </>
      )
    }
    render(<Two />)
    const outside = screen.getByLabelText('外の欄')
    outside.focus()
    fireEvent.change(outside, { target: { value: 'a' } })
    await act(async () => {})
    expect(document.activeElement).toBe(outside)
  })

  // 窓が、フォーカスを受ける枠（指示の面のタブの中身）の中に出る形。#821（窓を開くボタンの2度押しの2回目は、背景に当たる）
  function InPane({ onCancel }: { onCancel?: () => void }) {
    const [cause, setCause] = useState('')
    return (
      <div role="tabpanel" tabIndex={0} aria-label="後ろの面">
        <button type="button">後ろの操作</button>
        <Dialog title="取消にする" onCancel={onCancel}>
          {['取り違え', 'その他'].map((c) => (
            <label key={c}>
              <input type="radio" name="cause" checked={cause === c} onChange={() => setCause(c)} />
              {c}
            </label>
          ))}
          <button type="button">やめる</button>
        </Dialog>
        <button type="button">後ろの次の操作</button>
      </div>
    )
  }

  it('#821・HZ-006・HZ-104：背景を押しても、ブラウザの既定の動き（後ろの枠へのフォーカスの移動）を止める。窓の中の押下は止めない', () => {
    render(<InPane />)
    const dialog = screen.getByRole('dialog')
    expect(fireEvent.mouseDown(dialog.parentElement!), '背景').toBe(false)
    expect(fireEvent.mouseDown(screen.getByRole('button', { name: 'やめる' })), '窓の中のボタン').toBe(true)
    expect(fireEvent.mouseDown(screen.getByRole('radio', { name: '取り違え' })), '窓の中の選択肢').toBe(true)
  })

  it('#821・HZ-006・HZ-104：窓を包む後ろの枠へフォーカスが出たら、窓に戻す', async () => {
    render(<InPane />)
    screen.getByRole('tabpanel').focus()
    await act(async () => {
      await new Promise((r) => window.setTimeout(r, 0))
    })
    expect(document.activeElement).toBe(screen.getByRole('dialog'))
  })

  it.each([
    ['何も選んでいない', null, '取り違え'],
    ['2つ目を選んでいる', 'その他', 'その他'],
  ])('#821・UI-7-6：窓の先頭が選択肢の組のとき（%s）、組のどこからでも Shift+Tab は最後の操作へ折り返し、最後の操作の Tab は組へ戻る', (_, chosen, stop) => {
    render(<InPane />)
    if (chosen !== null) fireEvent.click(screen.getByRole('radio', { name: chosen }))
    const last = screen.getByRole('button', { name: 'やめる' })
    for (const name of ['取り違え', 'その他']) {
      const radio = screen.getByRole('radio', { name })
      radio.focus()
      expect(fireEvent.keyDown(radio, { key: 'Tab', shiftKey: true }), name).toBe(false)
      expect(document.activeElement, name).toBe(last)
    }
    expect(fireEvent.keyDown(last, { key: 'Tab' })).toBe(false)
    expect(document.activeElement).toBe(screen.getByRole('radio', { name: stop }))
  })
})
