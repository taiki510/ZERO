// #561（M5-07「次回の目安」による抽出）の画面の、実装者の試験。受入試験（nextVisit*.acceptance.test.tsx）にない3つを確かめる：
//  1. 確かめの推奨 R1 の後半：受診中断の条件を1つも使っていない間は、抽出し直しても「受診を確かめた」を選べるようにならないので、［抽出し直す］を案内しない。
//  2. 閉じ方が断られた（422）後、閉じ方の並びの先頭（どれがなぜ選べないか）を見せる。
//  3. 応答に目安の項目がない（形の誤り）とき、節を隠さない。
// 架空の患者・職員だけを使う。
import { fireEvent, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { choose, conditionsOf, dialogText, guideSection, guideText, json, openClose, openDetail, problem, reset, squeeze, submitOf, unread, visitTask, type Json, type Use } from './nextVisitKit.test'

afterEach(() => {
  reset()
  vi.restoreAllMocks()
})

const whyConfirmed = (dialog: HTMLElement) => {
  const id = within(dialog).getByRole('radio', { name: /受診を確かめた/ }).getAttribute('aria-describedby')
  return squeeze(id === null ? '' : document.getElementById(id)?.textContent)
}
const OFF = '受診中断の条件をいまは1つも使っていないので、抽出し直しても変わりません。受診を本体で確かめたなら、「その他」とメモで閉じてください。'
const lead: Record<string, string> = {
  matching: '選べません：最後の抽出（2026/11/27）では、先の予約がなく、受診が戻ったことも確かめられていません。',
  null: '選べません：この作業は、作った後の抽出でまだ確かめていません。',
}
const blocked = (over: Json = {}) => visitTask({ visitConfirmable: false, nextVisitGuide: unread('condition-not-in-use'), ...over })

describe('R1 の後半：受診中断の条件を1つも使っていないとき、効かない［抽出し直す］を頼まない（HZ-219）', () => {
  it.each([
    ['matching', [], 'stored'],
    ['matching', ['lab'], 'stored'], // 検査の条件だけでは、受診中断の印は変わらない
    ['matching', [], 'failsafe'], // 設定が読めない間も使っていない
    [null, [], 'stored'],
  ] as [string | null, Use[], string][])('印 %s・使っている条件 %j（%s）：「その他」とメモを案内する', async (matchState, used, source) => {
    const { dialog } = await openClose({ tasks: [blocked({ matchState })], conditions: conditionsOf(used, source) })
    await waitFor(() => expect(whyConfirmed(dialog)).toBe(squeeze(lead[String(matchState)] + OFF)))
    expect(dialogText(dialog)).not.toContain('［抽出し直す］')
  })

  it.each([['overdue'], ['since'], ['guide']] as [Use][])('受診中断の条件を1つでも使っていれば（%s）、［抽出し直す］を案内する', async (used) => {
    const { dialog } = await openClose({ tasks: [blocked({ matchState: 'matching' })], used: [used] })
    expect(whyConfirmed(dialog)).toContain('一覧の［抽出し直す］の後に選べることがあります。')
    expect(dialogText(dialog)).not.toContain('1つも使っていない')
  })

  it.each([
    ['条件の一部が応答にない', conditionsOf([]).slice(0, 2)],
    ['条件が応答にない', []],
  ] as [string, Json[]][])('使っていないと言い切れないとき（%s）は、使っていないと書かない', async (_label, conditions) => {
    const { dialog } = await openClose({ tasks: [blocked({ matchState: 'matching' })], conditions })
    expect(dialogText(dialog)).not.toContain('1つも使っていない')
  })

  it('台帳の登録を終えた患者では、登録を終えたことを理由にする（条件より先）', async () => {
    const { dialog } = await openClose({
      tasks: [blocked({ matchState: 'matching', enrollment: { enrollmentId: 'en-1', version: 8, status: 'ended', primaryStaff: null } })], used: [],
    })
    expect(whyConfirmed(dialog)).toContain('台帳の登録を終えているため')
    expect(dialogText(dialog)).not.toContain('1つも使っていない')
  })
})

describe('閉じ方が断られた後（422）', () => {
  it('読み直した内容が届いた後にも、閉じ方の並びの先頭へ送る。メモを書いている間は送り直さない', async () => {
    const scrolled: string[] = []
    Element.prototype.scrollIntoView = function (this: Element, arg?: boolean | ScrollIntoViewOptions) {
      if (this.tagName === 'FIELDSET' && typeof arg === 'object' && arg.block === 'start') scrolled.push(squeeze(this.textContent).includes('選べません：最後の抽出') ? '理由つき' : '理由なし')
    }
    try {
      const { dialog } = await openClose({
        tasks: [visitTask()], detail: (_id, nth) => (nth >= 2 ? json(visitTask({ version: 6, visitConfirmable: false })) : undefined), post: () => problem(422, 'outcome-not-allowed'),
      })
      choose(dialog, /受診を確かめた/)
      expect(scrolled).toEqual([])
      fireEvent.click(submitOf(dialog))
      await waitFor(() => expect(scrolled.at(-1)).toBe('理由つき'))
      const times = scrolled.length
      fireEvent.change(within(dialog).getByRole('textbox', { name: /^メモ/ }), { target: { value: '架空のメモ' } })
      expect(scrolled).toHaveLength(times)
    } finally {
      delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView
    }
  })
})

describe('応答に次回の目安の項目がないとき（形の誤り）', () => {
  it('受診中断の作業では、節を隠さず、読めなかったことと［読み直す］を出す（隠すと「目安がない」と読める。UI-6-10）', async () => {
    await openDetail({ tasks: [visitTask({ nextVisitGuide: null })] })
    expect(guideText()).toContain('次回の目安を読めませんでした（理由：不明。目安がないのではありません）。')
    expect(within(guideSection()!).queryByRole('button', { name: '読み直す' })).not.toBeNull()
  })
})
