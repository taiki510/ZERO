// 管理者が様式の欄を直した後に、前回の計画から写す場面の試験（HZ-584。#550 の E2c、PR #1420 の臨床安全 S1・動作確認 M1 の直し）。実装者が書いた。架空のデータだけを使う。
// サーバーが写さないこと（名前・役割・選んだ言葉の照らし）は tests/Zero.Api.Tests の DOC09_HZ584_a_field_whose_name_role_or_chosen_wording…、画面で様式を直してからの流れは web/e2e/document-settings.e2e.ts。
import { fireEvent, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { box, copyCheck, copyPost, copySourcesRead, earlier, focusText, json, openRef, openWriting, page, plan, refPane, squeeze, start, stop, versionIdOf, waitPage, type Desk, type Json } from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })
afterEach(stop)

const previousTab = () => openRef(/^前回の計画/)
const text = (label: string) => (box(label) as HTMLTextAreaElement).value
/** 前回の版の欄を、今の様式と違う形にして返す（直す前の様式で書いた計画）。 */
function previousFields(d: Desk, edit: Record<string, Json>): void {
  d.answer(copySourcesRead, () => {
    const doc = d.find('doc-aug')
    const fields = d.fields(doc).map((f) => ({ ...f, ...edit[String(f.fieldKey)] }))
    return json({ sources: [{ documentId: doc.documentId, versionId: versionIdOf(doc), versionNumber: 1, entryDate: doc.entryDate, planRound: doc.planRound, finalizedAt: doc.finalizedAt, finalizedByName: doc.author.name, fields }] })
  }, true)
}
/** 写しに、サーバーが写さなかった欄を付けて答える。 */
function copiesOnly(d: Desk, copied: readonly string[]): void {
  d.answer(copyPost, (c) => {
    const doc = d.find('doc-1')
    const source = d.find('doc-aug')
    for (const key of copied) doc.cells[key] = { ...source.cells[key], copiedFrom: versionIdOf(source) }
    if (copied.length > 0) doc.revision += 1
    return json({ revision: doc.revision, notCopied: (c.body.fieldKeys as string[]).filter((k) => !copied.includes(k)) })
  })
}

/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
function pressCopy(count: number): void {
  const b = within(refPane()).getByRole('button', { name: `選んだ欄を写す（${count}）` })
  b.focus()
  fireEvent.click(b)
}

describe('HZ-584 様式の欄が直されて意味が変わった欄には、前回の文を写させない', () => {
  it('名前だけ・役割だけ・選んだ言葉だけが変わった欄：写すチェックがなく、前回の文の下に「写せません」と理由が出る。変わっていない欄だけを写せる', async () => {
    const desk = start([plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, behavior_goal: { text: '今回の行動の文' } } }), earlier()], (d) =>
      previousFields(d, {
        behavior_goal: { label: '食事の目標' },
        guidance: { role: 'behavior_goal' },
        focus: { choices: [{ choiceKey: 'diet', label: '間食' }, { choiceKey: 'exercise', label: '運動' }] },
      }))
    await openWriting('')
    await previousTab()
    await waitFor(() => expect(copyCheck('達成の目標')).not.toBeNull())
    for (const label of ['食事の目標', '指導の内容', '重点を置く領域']) expect(copyCheck(label), label).toBeNull()
    const pane = squeeze(refPane().textContent)
    // 前回の文と理由が、同じ欄の並びの中で続く
    expect(pane).toContain(squeeze('食事の目標前回の行動の文写せません。今回の様式では、この欄の名前が「行動の目標」に変わっています。'))
    expect(pane).toContain(squeeze('指導の内容前回の指導の文写せません。今回の様式では、この欄の役割（目標・行動・指導など）が変わっています。'))
    expect(pane).toContain(squeeze('重点を置く領域間食写せません。前回選んだ「間食」が、今回の選択肢にありません。'))
    expect(pane, '写せない欄に、写すと置き換わると書かない').not.toContain(squeeze('写すと置き換わります'))

    fireEvent.click(copyCheck('達成の目標')!)
    pressCopy(1)
    await waitFor(() => expect(text('達成の目標')).toBe('前回の目標の文'))
    expect(desk.of(copyPost).map((c) => c.body.fieldKeys)).toEqual([['goal']])
    expect(text('行動の目標')).toBe('今回の行動の文')
    expect(text('指導の内容')).toBe('')
  })

  it('選んでいない選択肢の言葉だけが変わった欄は、写せる', async () => {
    start([plan('doc-1'), earlier()], (d) => previousFields(d, { focus: { choices: [{ choiceKey: 'diet', label: '食事' }, { choiceKey: 'exercise', label: '体操' }] } }))
    await openWriting()
    await previousTab()
    await waitFor(() => expect(copyCheck('重点を置く領域')).not.toBeNull())
    expect(page()).not.toContain('写せません。')
  })
})

describe('HZ-584・HZ-110 選んだのに、サーバーが写さなかった欄を知らせる', () => {
  it('一部だけ写った：写さなかった欄の名前と理由が出て、フォーカスは写った欄へ移る', async () => {
    start([plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] } } }), earlier('doc-aug', { cells: { goal: { text: '前回の目標の文' }, guidance: { text: '前回の指導の文' } } })], (d) => copiesOnly(d, ['guidance']))
    await openWriting('')
    await previousTab()
    await waitFor(() => expect(copyCheck('達成の目標')).not.toBeNull())
    for (const label of ['達成の目標', '行動の目標', '指導の内容']) fireEvent.click(copyCheck(label)!)
    pressCopy(3)
    await waitPage('「達成の目標」は写していません。前回と今回で、欄の内容が合いません。「行動の目標」は写していません。前回の欄が空です。今回の内容を確かめて入れてください。')
    expect(page()).not.toContain(squeeze('「指導の内容」は写していません'))
    expect(text('指導の内容')).toBe('前回の指導の文')
    expect(text('達成の目標')).toBe('')
    await waitFor(() => expect(document.activeElement).toBe(box('指導の内容')))
  })

  it('1つも写らなかった：写したことにせず、フォーカスを知らせへ移す', async () => {
    start([plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] } } }), earlier()], (d) => copiesOnly(d, []))
    await openWriting('')
    await previousTab()
    await waitFor(() => expect(copyCheck('達成の目標')).not.toBeNull())
    fireEvent.click(copyCheck('達成の目標')!)
    pressCopy(1)
    await waitPage('「達成の目標」は写していません。')
    await waitFor(() => expect(focusText()).toContain(squeeze('「達成の目標」は写していません。')))
    expect(text('達成の目標')).toBe('')
    expect(page()).not.toContain(squeeze('前回から写したまま'))
  })
})
