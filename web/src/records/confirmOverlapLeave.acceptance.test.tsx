// #1322（リスクA）の受入テスト（Status=Pending：実装前。テスト担当）：離れる前の確かめと、待っている保存の結果（PR #1344 の申し送り b〜e）。
// (b) 確定の窓を開かずに終わったときのフォーカス、(c) 確かめが出ている間に保存が失敗したときのフォーカス、(d) 確かめ自身がほかの窓に重ならない、(e) 確かめの文が、保存が終わった後の事実と合う。
// 決まり：docs/specs/ui-guidelines.md UI-5-11・UI-7-6・UI-7-9・UI-4-7。場面と偽のサーバーは confirmOverlapKit.test.tsx。架空の患者・職員だけを使う。
// 設計にないので確かめないこと：(e) で保存が終わった後の文と［入力を捨てて移る］のボタンの言葉（「失われます」と「保存していない入力があります」が残らないことだけを見る）。
import { act, cleanup, configure, fireEvent, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { expectNeverStacked, expectOnly, startWatching, stopWatching } from '../shell/windowWatch.test'
import { addendum, button, correcting, dialog, draftCard, field, newDraft, noDialog, press, settle, type, type Addendum } from './addendumTestkit.test'
import { banner, expectNeverConfirmed, goList, kinds, leaveTitle, logout, logoutButton, logoutTitle, open, openHistory, openOther, openTab, stay, toConfirm, written } from './confirmOverlapKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

beforeEach(startWatching)
afterEach(() => {
  stopWatching()
  cleanup()
  vi.unstubAllGlobals()
})

const save = /^PUT \/api\/records\/a-1\/draft$/
const card = (id = 'a-1') => draftCard(id)!
const confirmButton = () => button(card(), '確定へ進む')
const makeDraft = () => newDraft('a-1', { objective: '前の所見' })
const second = () => correcting(addendum('a-2', { objective: '別の所見' }), { reason: '架空の理由' })

const places: [string, (addenda: Addendum[]) => ReturnType<typeof open>][] = [
  ['過去の記録（画面H）', openHistory],
  ['診察画面（画面X）', open],
]
const leaves = [
  ['別の画面へ移る', goList, leaveTitle],
  ['別の患者を開く', openOther, leaveTitle],
  ['ログアウトする', logout, logoutTitle],
] as const

describe.each(places)('#1322 %s の追記：保存を待つ間に、離れる前の確かめが出た', (_place, start) => {
  /** 追記を書いて［確定へ進む］を押し、保存を待つ間に離れようとして、確かめを出す。 */
  async function prompted(leave: () => Promise<void>, title: string, addenda: Addendum[] = [makeDraft()]) {
    const s = await start(addenda)
    type(field('a-1', 'O'), written)
    await settle()
    const release = s.hold(save)
    await press(confirmButton())
    await leave()
    await dialog(title)
    return { ...s, release }
  }

  it.each(leaves)('%s：保存が失敗した（500）。フォーカスは確かめの窓の中に残り（後ろの知らせへ移さない）、Esc で閉じられ、入力と失敗の知らせが残る（申し送り c。UI-7-6）', async (_, leave, title) => {
    const { server, asks, release } = await prompted(leave, title)
    asks.fail = save
    await release()
    const d = expectOnly(title)
    expect(d.textContent).toContain('失われます') // 保存できていないので、捨てれば失われる
    fireEvent.keyDown(document.activeElement ?? document.body, { key: 'Escape' })
    await settle()
    noDialog()
    expect(field('a-1', 'O').value).toBe(written)
    expect(field('a-1', 'O').readOnly).toBe(false)
    expect(card().textContent).toMatch(/保存できたかどうか確かめられませんでした|保存できませんでした/)
    expect(document.activeElement, 'フォーカスが body に落ちた').not.toBe(document.body)
    expectNeverConfirmed(server)
  })

  it.each(leaves)('%s：保存が終わった。確かめは出たままで、「保存していない入力がある」「失われます」と書き続けない（申し送り e。UI-4-7）', async (_, leave, title) => {
    const { server, release } = await prompted(leave, title)
    expect((await dialog(title)).textContent).toMatch(/保存していない入力があります.*失われます/)
    await release()
    const d = expectOnly(title)
    expect(server.find('a-1')?.a.draft?.soap.objective).toBe(written) // サーバーに残っている
    expect(d.textContent).not.toMatch(/失われます|保存していない入力があります/)
    await press(button(d, stay))
    noDialog()
    expect(field('a-1', 'O').value).toBe(written)
    expectNeverConfirmed(server)
  })

  it('保存は終わったが、別の追記に保存していない入力がある：「失われます」を残す（消しすぎない）', async () => {
    const s = await start([makeDraft(), second()])
    type(field('a-2', 'O'), '別の追記の書きかけ')
    type(field('a-1', 'O'), written)
    await settle()
    const release = s.hold(save)
    await press(confirmButton())
    await goList()
    await dialog(leaveTitle)
    await release()
    const d = expectOnly(leaveTitle)
    expect(d.textContent).toMatch(/保存していない入力があります.*失われます/)
    await press(button(d, stay))
    expect(field('a-2', 'O').value).toBe('別の追記の書きかけ')
    expectNeverConfirmed(s.server)
  })

  it('［入力を捨ててログアウトする］の応答を待つ間に保存が終わり、ログアウトに失敗して残った：確定の窓を開かずに終わっても、フォーカスを body に落とさない。もう一度押せば窓が開く（申し送り b。UI-7-6・UI-7-9）', async () => {
    const { server, release, onLogout } = await prompted(logout, logoutTitle)
    let failed: (e: Error) => void = () => undefined
    vi.mocked(onLogout).mockReturnValueOnce(new Promise<undefined>((_ok, reject) => (failed = reject)))
    await press(button(await dialog(logoutTitle), '入力を捨ててログアウトする'))
    expect(onLogout).toHaveBeenCalledTimes(1)
    // ブラウザでは、押したボタンが止まると（disabled）フォーカスは body に落ちる。jsdom では落ちないので、まねる
    act(() => {
      logoutButton().blur()
      confirmButton().blur()
    })
    expect(document.activeElement).toBe(document.body)
    await release()
    noDialog()
    expectNeverConfirmed(server)
    await act(async () => failed(new Error('架空の失敗')))
    await settle()
    expect(screen.getByText(/ログアウトできませんでした/)).toBeTruthy()
    expect(document.activeElement, 'フォーカスが body に落ちたまま').not.toBe(document.body)
    await press(confirmButton())
    expect(expectOnly('追記を確定する').textContent).toContain(written)
  })

  it('確定の窓を開かずに終わったとき、待つ間に職員がフォーカスを移した所から、奪わない（UI-7-9）', async () => {
    const { release, onLogout } = await prompted(logout, logoutTitle)
    vi.mocked(onLogout).mockReturnValueOnce(new Promise<undefined>(() => undefined))
    await press(button(await dialog(logoutTitle), '入力を捨ててログアウトする'))
    const elsewhere = button(banner(), '患者ID 0012357')
    act(() => elsewhere.focus())
    await release()
    noDialog()
    expect(document.activeElement).toBe(elsewhere)
  })
})

describe('#1322 離れる前の確かめ自身も、ほかの窓に重ねて開かない（申し送り d。UI-5-11）', () => {
  it.each(Object.values(kinds))('$name の保存を待って離れる途中に、追記の破棄の窓を開いた：保存が終わっても窓は1つで、フォーカスはその中。画面は移らず、何も捨てていない', async (o) => {
    const s = await open()
    type(field('a-1', 'O'), written) // 残る入力があるので、保存が終わると離れる前の確かめが出る
    await openTab(o.tab)
    o.write()
    const release = s.hold(o.save)
    await goList()
    await waitFor(() => expect(s.server.posts(/\/draft$/).length).toBe(1))
    noDialog()
    const b = button(card(), '追記の下書きを破棄する')
    if (!b.disabled && b.getAttribute('aria-disabled') !== 'true') {
      await press(b) // 離れる途中は押せない作りでもよい
      await dialog(/破棄/)
    }
    await release()
    const d = screen.getByRole('dialog')
    expect(d.contains(document.activeElement)).toBe(true)
    expectNeverStacked()
    expect(s.server.posts(/\/discard$/)).toEqual([])
    fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    await settle()
    expect(field('a-1', 'O').value).toBe(written)
    expect(o.value()).toBe(o.after)
    expect(toConfirm()).toBeTruthy()
    expectNeverStacked()
  })
})
