// 同じ受付の予診（自動では保存しない。#993）と問診（同じ。#546）を左の列で行き来するとき、それぞれの書きかけの確かめが働くこと。
// 2つの確かめは別々のPRで Workspace の同じ関数に足されたので、組み合わせをここで確かめる。架空の患者だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { asNurse, nav, openQuestionnaire, questionnaire, reply, serve, show, visits } from '../questionnaires/testkit.test'

const nurse: Session = { ...asNurse, permissions: [...asNurse.permissions, 'preinterview.record', 'preinterview.record.height_weight', 'preinterview.record.height_weight.view'] }
const pulse = { itemId: 'i-pulse', standardKind: 'pulse_rate', name: '脈拍', unit: '/min', decimalPlaces: 0, rangeLow: null, rangeHigh: null }
const preinterviewPrompt = '架空 春子さんの予診に、記録していない入力があります（予診は自動では保存されません）。離れると、入れた内容は失われます。'
const questionnairePrompt = '架空 春子さんの問診に、保存していない入力があります。入力を捨てて別の画面に移りますか。'

const box = (name: string) => screen.findByRole<HTMLInputElement>('textbox', { name })
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const toPreinterview = () => fireEvent.click(nav().getByRole('button', { name: '予診' }))
const toQuestionnaire = () => fireEvent.click(nav().getByRole('button', { name: /^問診/ }))

describe('UI-3-8（#546・#993）：同じ受付の予診と問診を行き来するとき', () => {
  it('どちらの書きかけも、離れる前に自分の文で確かめ、残れば入力が残り、捨てて移れば次の移動では確かめない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    server.first = (call) => (call.path.startsWith('/api/measurement-items') ? reply({ items: [pulse] }) : undefined)
    show(nurse)
    await openQuestionnaire('e-1')
    fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: new RegExp(visits['e-1'].time) }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '予診を開く' }))

    // 予診の書きかけ → 問診へ
    fireEvent.change(await box('聞き取り'), { target: { value: '聞いた内容（架空）' } })
    toQuestionnaire()
    expect(screen.getByText(preinterviewPrompt)).toBeTruthy()
    press('この画面に残る')
    expect((await box('聞き取り')).value).toBe('聞いた内容（架空）')
    toQuestionnaire()
    press('入力を捨てて移る')
    await screen.findByRole('heading', { name: new RegExp(`^問診\\s*対象：患者ID ${visits['e-1'].number}`) })

    // 問診の書きかけ → 予診へ
    fireEvent.change(await box('主訴'), { target: { value: 'だるい' } })
    toPreinterview()
    expect(screen.getByText(questionnairePrompt)).toBeTruthy()
    press('この画面に残る')
    expect((await box('主訴')).value).toBe('だるい')
    toPreinterview()
    press('入力を捨てて移る')
    expect((await box('聞き取り')).value).toBe('')

    // どちらも捨てた後は、書きかけが残っていない
    toQuestionnaire()
    expect(screen.queryByRole('button', { name: '入力を捨てて移る' })).toBeNull()
    await waitFor(async () => expect((await box('主訴')).value).toBe('のどが渇く'))
    toPreinterview()
    expect(screen.queryByRole('button', { name: '入力を捨てて移る' })).toBeNull()
    await box('聞き取り')
  })
})
