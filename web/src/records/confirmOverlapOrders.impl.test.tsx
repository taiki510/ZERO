// #1322 の実装の試験（開発担当）：受入テスト（confirmOverlapOrders・confirmOverlapLeave）が決めていない所と、実装前の確かめの申し送り。
// (1) 処方の［取消にする］も、読み直しを待つ間にほかの窓・離れる操作があれば窓を開かない。(2) 離れる操作の「保存」を待つ間に確定へ進んだ順番。
// (3) 確定の窓を開かずに終わったときの知らせ（HZ-191）。(4) 離れる前の確かめの、保存が終わった後のボタンの言葉。
// 場面と偽のサーバーは confirmOverlapKit.test.tsx。架空の患者・職員・薬だけを使う。
import { act, cleanup, configure, fireEvent, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { expectNeverShown, expectNeverStacked, expectOnly, startWatching, stopWatching } from '../shell/windowWatch.test'
import { button, dialog, draftCard, field, newDraft, noDialog, press, settle, type } from './addendumTestkit.test'
import { all, banner, confirmAgain, expectNeverConfirmed, goList, kinds, leaveTitle, logout, logoutTitle, open, openHistory, openOther, openTab, orders, pane, stay, toConfirm, waiting, written } from './confirmOverlapKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

beforeEach(startWatching)
afterEach(() => {
  stopWatching()
  cleanup()
  vi.unstubAllGlobals()
})

const held = '確定へ進んでいません。確定するときは、もう一度［内容を確かめて確定する］を押してください。'

describe('#1322 処方の［取消にする］：読み直しを待つ間に、ほかの窓が出た・離れようとした（UI-5-11。実装前の確かめの申し送り1）', () => {
  /** ［取消にする］を押し、窓を開く前の読み直しを待たせる。 */
  async function cancelling() {
    const s = await open()
    type(field('a-1', 'O'), written) // 離れると確かめが出る
    await openTab(kinds.rx.tab)
    const release = s.hold(kinds.rx.list)
    await press(button(pane(), '取消にする'))
    noDialog()
    return { ...s, release }
  }

  it.each([
    ['離れる前の確かめ', goList, leaveTitle, stay],
    ['追記の破棄の窓', () => press(button(draftCard('a-1')!, '追記の下書きを破棄する')), /破棄/, 'やめる'],
  ] as const)('%sが出た：取消の窓を重ねない。閉じてもう一度押せば、取消の窓が開く', async (_, leave, title, close) => {
    const { server, release } = await cancelling()
    await leave()
    await dialog(title)
    await release()
    const d = expectOnly(title)
    expectNeverShown([kinds.rx.cancelTitle])
    expectNeverStacked()
    await press(button(d, close))
    noDialog()
    expect(pane().textContent).toContain('取消へ進んでいません。')
    await press(button(pane(), '取消にする'))
    expectOnly(kinds.rx.cancelTitle)
    expect(server.posts(/\/cancel$/)).toEqual([])
  })

  it('別の患者を読む間に読み直しが終わった：前の患者の取消の窓を開かない', async () => {
    const { hold, release } = await cancelling()
    const other = hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    await press(button(await dialog(leaveTitle), '入力を捨てて移る'))
    await release()
    noDialog()
    await other()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    expectNeverShown([kinds.rx.cancelTitle])
  })

  it('ほかの窓がなく、離れてもいない：今までどおり取消の窓が1つだけ開く', async () => {
    const { release } = await cancelling()
    await release()
    expectOnly(kinds.rx.cancelTitle)
    expectNeverStacked()
  })
})

describe.each(all)('#1322 $name の確定：離れる操作の保存を待つ間に確定へ進んだ（UI-5-11。実装前の確かめの申し送り2）', (o) => {
  it('保存が終わって別の患者へ移る：移った先を読む間も、替わった後も、前の患者の確定の窓を開かない', async () => {
    const s = await open()
    await openTab(o.tab)
    o.write()
    await settle()
    const release = s.hold(o.save)
    const other = s.hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    const b = within(pane()).queryByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
    if (b !== null) await press(b)
    await release()
    noDialog()
    expect(s.server.calls.some((c) => c.url.startsWith('/api/patients/p-2'))).toBe(true)
    await other()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    expect(banner().textContent).toContain('架空　花子')
    expectNeverConfirmed(s.server)
  })

  it('保存が終わって離れる前の確かめが出る：確定の窓を重ねず、残ると、もう一度押せば確定できる', async () => {
    const s = await open()
    type(field('a-1', 'O'), written)
    await openTab(o.tab)
    o.write()
    await settle()
    const release = s.hold(o.save)
    await goList()
    await press(toConfirm())
    await release()
    const d = expectOnly(leaveTitle)
    expectNeverConfirmed(s.server)
    await press(button(d, stay))
    expectNeverConfirmed(s.server)
    await confirmAgain(o, s.server)
  })
})

describe('#1322 確定の窓を開かずに終わったときの知らせ（HZ-191）', () => {
  it.each(all)('$name：面の中に「確定へ進んでいません」と出し、もう一度押すと消える', async (o) => {
    const { server, release } = await waiting(o, 'list', true)
    await goList()
    await release()
    await press(button(expectOnly(leaveTitle), stay))
    expect(within(pane()).getByText(held)).toBeTruthy()
    await confirmAgain(o, server)
    expect(within(orders()).queryByText(held)).toBeNull()
  })

  describe('面を下へ送っていても見える（UI-6-9）', () => {
    /** 大きさが変わった要素を見張っているときだけ知らせる（隠れた面の中は高さ 0）。 */
    class Sizes {
      static all: Sizes[] = []
      static changed = () => act(() => Sizes.all.forEach((o) => o.check()))
      private readonly seen = new Map<Element, number>()
      private readonly tell: () => void
      constructor(tell: () => void) {
        this.tell = tell
        Sizes.all.push(this)
      }
      observe = (el: Element) => void this.seen.set(el, 0)
      unobserve = (el: Element) => void this.seen.delete(el)
      disconnect = () => this.seen.clear()
      check = () => {
        const now = [...this.seen].filter(([el, was]) => (el as HTMLElement).offsetHeight !== was)
        for (const [el] of now) this.seen.set(el, (el as HTMLElement).offsetHeight)
        if (now.length > 0) this.tell()
      }
    }
    const shown: string[] = []
    const revealed = () => shown.filter((t) => t.includes('確定へ進んでいません。'))
    beforeEach(() => {
      Sizes.all = []
      shown.length = 0
      vi.stubGlobal('ResizeObserver', Sizes)
      vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (this: HTMLElement) {
        return this.closest('[hidden]') === null ? 40 : 0
      })
      HTMLElement.prototype.scrollIntoView = function (this: HTMLElement) {
        shown.push(this.textContent ?? '')
      }
    })
    afterEach(() => {
      vi.restoreAllMocks()
      Reflect.deleteProperty(HTMLElement.prototype, 'scrollIntoView')
    })

    it.each(all)('$name：別のタブへ移っている間に終わったら、戻って見えたときに、知らせまで1回だけ送る', async (o) => {
      const { release } = await waiting(o, 'list', false)
      await openTab(/^次回の目安/)
      await release()
      Sizes.changed()
      expect(revealed()).toEqual([]) // 見えない間に送っても、戻ったときに見えない
      await openTab(o.tab)
      Sizes.changed()
      expect(revealed()).toHaveLength(1)
      Sizes.changed()
      expect(revealed()).toHaveLength(1)
    })

    it.each(all)('$name：離れる前の確かめが出ている間に終わったら、閉じたときに見えるように送ってある。フォーカスは窓に残す', async (o) => {
      const { release } = await waiting(o, 'list', true)
      await goList()
      await release()
      Sizes.changed()
      expect(revealed()).toHaveLength(1)
      expect(expectOnly(leaveTitle).contains(document.activeElement)).toBe(true)
    })

    it.each(all)('$name：同じ面の欄を書いている間は、書いている所を動かさない', async (o) => {
      const { release } = await waiting(o, 'list', false)
      await openTab(/^次回の目安/)
      await release()
      await openTab(o.tab)
      act(() => pane().querySelector<HTMLElement>('input:enabled, textarea:enabled, select:enabled')!.focus())
      Sizes.changed()
      expect(revealed()).toEqual([])
    })
  })

  it('検査の指示：知らせは、その下書きのカードの中（押したボタンのすぐ上）に出す', async () => {
    const { release } = await waiting(kinds.lab, 'list', true)
    await goList()
    await release()
    await press(button(expectOnly(leaveTitle), stay))
    const card = toConfirm().closest('article')!
    expect(within(card).getByText(held)).toBeTruthy()
    expect(within(card).getByText(held).compareDocumentPosition(toConfirm()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it.each(all)('$name：窓が開いたときは出さない（2度押しの2回目でも）', async (o) => {
    const { release } = await waiting(o, 'save', false)
    fireEvent.click(toConfirm())
    await release()
    expectOnly(o.title)
    expect(within(orders()).queryByText(held)).toBeNull()
  })

  it('追記：カードの中に、このカードのボタンの名前で出す。書き足すと「保存していない変更があります」も出る', async () => {
    const s = await open()
    type(field('a-1', 'O'), written)
    const release = s.hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(draftCard('a-1')!, '確定へ進む'))
    await goList()
    await release()
    await press(button(expectOnly(leaveTitle), stay))
    expect(draftCard('a-1')!.textContent).toContain('確定へ進んでいません。確定するときは、もう一度［確定へ進む］を押してください。')
    type(field('a-1', 'O'), `${written}。続き`)
    await settle()
    expect(draftCard('a-1')!.textContent).toContain('保存していない変更があります')
    expectNeverConfirmed(s.server)
  })
})

describe('#1322 離れる前の確かめ：出ている間に追記の保存が終わった後（UI-4-7）', () => {
  it.each([
    ['過去の記録（画面H）', openHistory],
    ['診察画面（画面X）', open],
  ] as const)('%s：「入力を捨てて」の言葉をボタンからも消し、押すと移る・ログアウトする', async (_, start) => {
    for (const [leave, title, before, after] of [
      [goList, leaveTitle, '入力を捨てて移る', '移る'],
      [logout, logoutTitle, '入力を捨ててログアウトする', 'ログアウトする'],
    ] as const) {
      const s = await start([newDraft('a-1', { objective: '前の所見' })])
      type(field('a-1', 'O'), written)
      await settle()
      const release = s.hold(/^PUT \/api\/records\/a-1\/draft$/)
      await press(button(draftCard('a-1')!, '確定へ進む'))
      await leave()
      expect(button(await dialog(title), before)).toBeTruthy()
      await release()
      const d = expectOnly(title)
      expect(d.textContent).toContain('追記の下書きは保存できました。保存していない入力はもうありません。')
      expect(within(d).queryByRole('button', { name: before })).toBeNull()
      await press(button(d, after))
      if (leave === logout) expect(s.onLogout).toHaveBeenCalledTimes(1)
      else expect(draftCard('a-1')).toBeNull()
      expectNeverConfirmed(s.server)
      cleanup()
      vi.unstubAllGlobals()
    }
  })
})
