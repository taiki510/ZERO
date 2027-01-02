// #1598（REQ-326、HZ-110）の、開発担当の試験：確定・破棄・［状態を戻す］を止めた知らせの後に、知らせに頼まれたとおり取り込んだ欄を直し始めても、打っている欄からフォーカスを奪わない。
// PR #1617 のコードと臨床安全のレビュー（M1）で見つかった。下のまとまりは、同じ PR のコードの再確認（M4）で見つかった、引用の取り込みの知らせ。受入テストは draftMerge.acceptance.test.tsx。実際のキー入力の分は e2e/draft-merge-focus.e2e.ts。架空の患者だけを使う。
import { act, fireEvent, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { autosave, before, choices, correction, dialogs, discardNow, draftOf, field, isPut, labels, markedFields, MergeDesk, noticeTexts, noticeWith, openDesk, openExam, pass, press, problem, quoted, quotedIn, reasonField, squeeze, toFinalize, write } from './draftMergeKit.test'

const told = (head: string) => {
  const at = document.activeElement
  expect(at?.textContent, 'フォーカスは、止めた知らせへ1回移る').toContain(head)
  expect(at?.matches('div')).toBe(true)
}
/** その欄に移って1文字ずつ打つ。打つたびに、フォーカスが欄にあることを照らす。 */
function typeIn(el: HTMLTextAreaElement, added: string) {
  act(() => el.focus())
  for (const one of added) {
    fireEvent.change(el, { target: { value: el.value + one } })
    expect(document.activeElement, `「${one}」を打った後のフォーカス`).toBe(el)
  }
}

describe('#1598・HZ-110・CF-V19：操作を止めた知らせの後に、取り込んだ欄を直す', () => {
  it('確定を止めた：「別の画面の内容」の印がある A と S を続けて打っても、フォーカスは打っている欄に残り、打った文が全部保存される', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ subjective: '別の画面の訴え', assessment: 'インスリン 12 単位' })
    write({ plan: 'この画面の計画' })
    await press(toFinalize)
    told('まだ確定へ進んでいません。')
    expect(markedFields()).toEqual([labels.subjective, labels.assessment])
    typeIn(field('assessment'), 'に増やす')
    expect(markedFields()).toEqual([labels.subjective])
    typeIn(field('subjective'), 'あり')
    await pass(5000)
    expect(document.activeElement).toBe(field('subjective'))
    expect(desk.draft.soap).toEqual({ ...before, subjective: '別の画面の訴えあり', assessment: 'インスリン 12 単位に増やす', plan: 'この画面の計画' })
  })

  it('訂正の確定を止めた：印のある訂正の理由を打っても、フォーカスは理由の欄に残る', async () => {
    const desk = new MergeDesk()
    desk.drafts['e-1'] = correction()
    await openExam(desk)
    desk.otherSaves({ reason: '別の画面の理由' })
    write({ plan: 'この画面の計画' })
    await press('内容を確かめて訂正を確定する')
    told('まだ確定へ進んでいません。')
    expect(markedFields()).toEqual(['訂正の理由'])
    typeIn(reasonField(), 'と用量')
    expect(markedFields()).toEqual([])
  })

  it('破棄を止めた：印のある A を打っても、フォーカスは A に残る', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await press('下書きを破棄する')
    desk.otherSaves({ assessment: '別の画面の評価' })
    await press('やめる', screen.getByRole('dialog'))
    await discardNow()
    await pass(100)
    told('何も破棄していません。')
    typeIn(field('assessment'), 'に続き')
  })

  it('［状態を戻す］を止めた：印のある A を打っても、フォーカスは A に残る', async () => {
    const desk = new MergeDesk()
    await openDesk(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    await press('状態を戻す')
    await pass(1000)
    told('戻していません。')
    typeIn(field('assessment'), 'に続き')
  })

  it('直した後にまた重なって、もう一度止めた：そのたびに、知らせへ1回移る', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    for (const n of [1, 2]) {
      desk.otherSaves({ assessment: `別の画面の評価${n}` })
      write({ plan: `この画面の計画${n}` })
      await pass(1100)
      await press(toFinalize)
      told('まだ確定へ進んでいません。')
      typeIn(field('subjective'), '。')
      await pass(5000)
    }
  })
})

describe('#1598・HZ-110・HZ-182：結果の分からない保存の後の、引用の取り込み', () => {
  const taken = 'O の引用（外した 体重 64.2 kg）'
  const answers = [['5xx', () => problem(500, 'internal-error')], ['応答なし', undefined]] as const
  /** 体重を引用した下書きで、次の保存はサーバーに届くが、答えが分からない。 */
  async function openWithWeight(instead: (() => Response) | undefined) {
    const desk = new MergeDesk()
    desk.drafts['e-1'] = draftOf({ quotations: [quoted('m-weight')] })
    await openExam(desk)
    desk.unclear(isPut, instead)
    return desk
  }
  /** この画面は P だけを書いて結果が分からず、その後に別の画面が体重の引用を外した。 */
  async function otherRemoves(instead: (() => Response) | undefined) {
    const desk = await openWithWeight(instead)
    write({ plan: 'この画面の計画' })
    await autosave()
    expect(desk.puts()).toHaveLength(1)
    expect(desk.puts()[0], '引用に触らない保存では、引用を送らない').not.toHaveProperty('quotations')
    expect(quotedIn(desk.draft)).toEqual(['m-weight'])
    desk.otherSaves({ quotations: [] })
    write({ plan: 'この画面の計画の続き' })
    return desk
  }

  it.each(answers)('引用に触らない保存の結果が分からないまま（%s）、別の画面が引用を外し、自動の保存で重なった：引用を外したことを知らせ、P の続きは保存される', async (_, instead) => {
    const desk = await otherRemoves(instead)
    await autosave()
    expect(noticeWith(taken), noticeTexts().join(' / ')).toHaveLength(1)
    expect(choices()).toEqual([])
    expect(quotedIn(desk.draft)).toEqual([])
    expect(desk.draft.soap).toEqual({ ...before, plan: 'この画面の計画の続き' })
  })

  it.each(answers)('引用に触らない保存の結果が分からないまま（%s）、別の画面が引用を外し、確定へ進む保存で重なった：確定を止めた知らせに、引用を外したことも書く', async (_, instead) => {
    const desk = await otherRemoves(instead)
    await press(toFinalize)
    expect(dialogs()).toEqual([])
    told('まだ確定へ進んでいません。')
    const stopped = noticeWith('まだ確定へ進んでいません。')
    expect(stopped).toHaveLength(1)
    expect(stopped[0]).toContain(squeeze(taken))
    expect(desk.finalized).toEqual([])
    expect(quotedIn(desk.draft)).toEqual([])
    expect(desk.draft.soap).toEqual({ ...before, plan: 'この画面の計画の続き' })
  })

  it.each(answers)('この画面で引用を外した保存の結果が分からず（%s）、サーバーには届いていた：別の画面で外したとは書かない', async (_, instead) => {
    const desk = await openWithWeight(instead)
    await press(/^外す　体重/)
    await autosave()
    expect(desk.puts()[0]).toMatchObject({ quotations: [] })
    expect(quotedIn(desk.draft)).toEqual([])
    write({ plan: 'この画面の計画' })
    await autosave()
    expect(noticeWith('O の引用'), noticeTexts().join(' / ')).toEqual([])
    expect(quotedIn(desk.draft)).toEqual([])
    expect(desk.draft.soap).toEqual({ ...before, plan: 'この画面の計画' })
  })
})
