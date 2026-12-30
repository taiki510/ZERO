// #1475：打って探して選ぶ欄で、候補が出た・移った・印が出たときに、何をどの順で見える所へ送るか。
// jsdom は配置を計算しないので、送った先と順番だけを見る。本物の大きさ（1366×660 ほか）で見えることは e2e/pick-list-visible.e2e.ts。
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useRef, useState } from 'react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { PickList, UnpickedNotice, useShowPick } from '.'

let sent: string[] = []
beforeEach(() => {
  sent = []
  Element.prototype.scrollIntoView = function (this: Element) {
    sent.push(this.matches('[data-unpicked]') ? '印' : this.matches('input') ? '欄' : (this.textContent ?? ''))
  }
})
afterEach(() => {
  cleanup()
  Reflect.deleteProperty(Element.prototype, 'scrollIntoView')
})

const drugs = ['架空薬A', '架空薬B', '架空薬C']
function Field({ onPane }: { onPane?: () => void }) {
  const input = useRef<HTMLInputElement>(null)
  const [items, setItems] = useState<readonly string[] | null>(null)
  const [active, setActive] = useState(0)
  const [unpicked, setUnpicked] = useState(false)
  useShowPick(input, items, active, unpicked)
  return (
    <div onMouseDown={onPane}>
      <input ref={input} role="combobox" aria-expanded={items !== null} aria-controls="list" aria-describedby={unpicked ? 'text' : undefined} onChange={() => setUnpicked(true)} />
      {items !== null && (
        <PickList id="list">
          {items.length === 0 && <li>該当する薬はありません</li>}
          {items.map((d, i) => (
            <li key={d} role="option" aria-selected={i === active}>
              {d}
            </li>
          ))}
        </PickList>
      )}
      {unpicked && <UnpickedNotice id="text" text="候補から選んでいません" action="元の薬に戻す" disabled={false} onAction={() => undefined} />}
      <button onClick={() => setItems(drugs)}>候補が届く</button>
      <button onClick={() => setItems([])}>0件が届く</button>
      <button onClick={() => setActive(2)}>3番目へ</button>
      <input aria-label="ほかの欄" />
    </div>
  )
}
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const typing = () => {
  screen.getByRole('combobox').focus()
  fireEvent.change(screen.getByRole('combobox'), { target: { value: '架空' } })
}

describe('#1475 候補を見える所へ送る', () => {
  it('印が出たら印と欄を、候補が届いたら続けて選んでいる候補を送る（後に送る候補が、入りきらない面で優先される）', () => {
    render(<Field />)
    typing()
    expect(sent).toEqual(['印', '欄'])
    sent = []
    press('候補が届く')
    expect(sent).toEqual(['印', '欄', '架空薬A'])
    sent = []
    press('3番目へ')
    expect(sent).toEqual(['印', '欄', '架空薬C'])
  })

  it('候補が0件なら、その文を送る', () => {
    render(<Field />)
    typing()
    sent = []
    press('0件が届く')
    expect(sent).toEqual(['印', '欄', '該当する薬はありません'])
  })

  it('応答を待つ間にほかの欄へ移っていたら、書いている所を動かさない', () => {
    render(<Field />)
    typing()
    screen.getByRole('textbox', { name: 'ほかの欄' }).focus()
    sent = []
    press('候補が届く')
    expect(sent).toEqual([])
  })

  it('一覧は Tab の順に入らず、押しても欄からフォーカスを奪わない', () => {
    render(<Field />)
    typing()
    press('候補が届く')
    const list = screen.getByRole('listbox')
    expect(list.tabIndex).toBe(-1)
    expect(fireEvent.mouseDown(list), '既定の動き（フォーカスの移動）を止める').toBe(false)
  })
})
