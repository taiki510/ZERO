// タブの部品に足した「選んでいないタブの中身も作ったままにする」形（#666。診察画面の指示の面で、処方・検査・病名の面を
// 切り替えても入力を消さず、見えていなくても保存を続けるため。prescriptions-ui.md 2.1節）を確かめる。
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it } from 'vitest'
import { Tabs } from './Tabs'

afterEach(() => cleanup())

function Harness() {
  const [tab, setTab] = useState('rx')
  return (
    <Tabs
      label="指示の面"
      selectedId={tab}
      onSelect={setTab}
      keepMounted
      idBase="exam"
      tabs={[
        { id: 'rx', label: '処方', panel: <textarea aria-label="処方の入力" defaultValue="" /> },
        { id: 'lab', label: '検査', panel: <p>検査の中身</p> },
      ]}
    />
  )
}

describe('#666 受入条件2・6：指示の面のタブは、切り替えても面を作ったままにし、隠すだけにする', () => {
  it('選んでいないタブの中身は隠れるが、入力は消えない。タブと中身の id は idBase から決まる', () => {
    render(<Harness />)
    const input = screen.getByLabelText('処方の入力') as HTMLTextAreaElement
    fireEvent.change(input, { target: { value: '入れかけの処方' } })

    fireEvent.click(screen.getByRole('tab', { name: '検査' }))
    expect(screen.getByRole('tabpanel').textContent).toBe('検査の中身')
    expect(screen.queryByLabelText('処方の入力')).not.toBeNull()
    expect(document.getElementById('exam-panel-rx')?.hidden).toBe(true)

    fireEvent.click(document.getElementById('exam-tab-rx')!)
    expect((within(screen.getByRole('tabpanel')).getByLabelText('処方の入力') as HTMLTextAreaElement).value).toBe('入れかけの処方')
    expect(document.getElementById('exam-tab-rx')?.getAttribute('aria-controls')).toBe('exam-panel-rx')
  })
})
