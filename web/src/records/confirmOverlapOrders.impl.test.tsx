// #1322 の実装の試験（開発担当）：受入テスト（confirmOverlapOrders・confirmOverlapLeave）が決めていない所と、実装前の確かめの申し送り。
// (1) 処方の［取消にする］も、読み直しを待つ間にほかの窓・離れる操作があれば窓を開かない。(2) 離れる操作の「保存」を待つ間に確定へ進んだ順番。
// (3) 確定の窓を開かずに終わったときの知らせ（HZ-191）。(4) 離れる前の確かめの、保存が終わった後のボタンの言葉と、書きかけの欄が消えたときの文（HZ-185）。
// 場面と偽のサーバーは confirmOverlapKit.test.tsx。架空の患者・職員・薬だけを使う。
import { act, cleanup, configure, fireEvent, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { expectNeverShown, expectNeverStacked, expectOnly, startWatching, stopWatching } from '../shell/windowWatch.test'
import { addendum, button, correcting, dialog, draftCard, field, json, newDraft, noDialog, press, problem, settle, type, type Addendum } from './addendumTestkit.test'
import { all, banner, confirmAgain, expectNeverConfirmed, goList, kinds, leaveTitle, logout, logoutTitle, open, openHistory, openOther, openTab, orders, pane, stay, toConfirm, waiting, written, type Desk } from './confirmOverlapKit.test'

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
    // どの処方のことかを取り違えないよう、その処方のカードの中（［取消にする］の行のすぐ上）に出す（UI-6-2）
    const note = within(pane()).getByText(/取消へ進んでいません。/)
    expect(note.closest('[data-rx-card]')).toBe(button(pane(), '取消にする').closest('[data-rx-card]'))
    expect(note.closest('[tabindex]')!.nextElementSibling!.contains(button(pane(), '取消にする'))).toBe(true)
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
    /** 送った順の、送り先の文字と合わせ方。 */
    const sent: { readonly text: string; readonly block: unknown }[] = []
    const revealed = () => shown.filter((t) => t.includes('確定へ進んでいません。'))
    beforeEach(() => {
      Sizes.all = []
      shown.length = 0
      sent.length = 0
      vi.stubGlobal('ResizeObserver', Sizes)
      vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (this: HTMLElement) {
        return this.closest('[hidden]') === null ? 40 : 0
      })
      HTMLElement.prototype.scrollIntoView = function (this: HTMLElement, options?: boolean | ScrollIntoViewOptions) {
        shown.push(this.textContent ?? '')
        sent.push({ text: this.textContent ?? '', block: typeof options === 'object' ? options.block : options })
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

    it.each([
      ['面に入る高さ', 200, 'nearest'],
      ['面より高い（低い面）', 30, 'start'],
    ] as const)('知らせが%s：押すボタンの行を先に、知らせを後に送り（両方は入らなければ知らせを優先）、面より高ければ1行目に合わせる（UI-6-2）', async (_, height, block) => {
      for (const o of all) {
        const { release } = await waiting(o, 'list', false)
        await openTab(/^次回の目安/)
        await release()
        await openTab(o.tab)
        const area = pane()
        area.style.overflowY = 'auto'
        Object.defineProperty(area, 'clientHeight', { configurable: true, value: height })
        sent.length = 0
        Sizes.changed()
        expect(sent, o.name).toHaveLength(2)
        expect(sent[0].text).toContain('内容を確かめて確定する')
        expect(sent[0].text).not.toContain('確定へ進んでいません。')
        expect(sent[1].text).toContain('確定へ進んでいません。')
        expect(sent[1].block).toBe(block)
        cleanup()
      }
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

  it.each([kinds.rx, kinds.lab])('$name：知らせは、その下書きのカードの中（押したボタンの行のすぐ上）に出す。どの指示のことかを取り違えない（UI-6-2）', async (o) => {
    const { release } = await waiting(o, 'list', true)
    await goList()
    await release()
    await press(button(expectOnly(leaveTitle), stay))
    const card = toConfirm().closest('article')!
    expect(within(card).getByText(held)).toBeTruthy()
    expect(within(pane()).getAllByText(held)).toHaveLength(1)
    expect(within(card).getByText(held).closest('[tabindex]')!.nextElementSibling!.contains(toConfirm())).toBe(true)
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

describe('#1322 離れる前の確かめ：出ている間に、保存していない追記の欄が消えた（HZ-185。「保存できました」は、保存の成功の応答だけを根拠に出す）', () => {
  const lines = { exam: /^GET \/api\/encounters\/e-1\/records$/, history: /^GET \/api\/record-history\/p-1/ }
  const savedText = '追記の下書きは保存できました'

  /** what に当たる次の読みを止める。返した関数で、reply の応答を返す（reply が undefined なら、ふつうに答える）。 */
  function holdRead(s: Desk, what: RegExp, reply: () => Response | undefined) {
    let open: () => void = () => undefined
    const wait = new Promise<void>((resolve) => (open = resolve))
    const inner = s.server.intercept!
    let caught = false
    s.server.intercept = async (c) => {
      if (caught || !what.test(`${c.method} ${c.url}`)) return inner(c)
      caught = true
      await wait
      return reply() ?? inner(c)
    }
    return {
      caught: () => caught,
      release: async () => {
        open()
        await settle()
      },
    }
  }
  /** 追記の訂正 a-2 を確定し、確定の後の一覧の読み直しを待たせる。その間に a-1 を書く（保存しない）。 */
  async function rereading(start: (addenda: Addendum[]) => Promise<Desk>, what: RegExp, reply: () => Response | undefined, more: string[] = []) {
    const s = await start([...['a-1', ...more].map((id) => newDraft(id, { objective: '前の所見' })), correcting(addendum('a-2', { objective: '別の所見' }), { reason: '架空の理由' })])
    await press(button(draftCard('a-2')!, '内容を確かめて訂正を確定する'))
    const read = holdRead(s, what, reply)
    await press(button(expectOnly('追記の訂正を確定する'), '訂正を確定する'))
    expect(read.caught(), '確定の後の読み直しが始まっていない').toBe(true)
    for (const id of ['a-1', ...more]) type(field(id, 'O'), written)
    await settle()
    return { ...s, read }
  }
  const saves = (s: Desk, id: string) => s.server.posts(new RegExp(`/${id}/draft$`)).length

  it.each([
    ['診察画面（500）', open, lines.exam, () => json({ status: 500 }, 500)],
    ['診察画面（404）', open, lines.exam, () => problem(404, 'encounter-not-found')],
    ['過去の記録（403）', openHistory, lines.history, () => problem(403, 'forbidden')],
    ['過去の記録（404）', openHistory, lines.history, () => problem(404, 'patient-not-found')],
  ] as const)('%s：読み直しに失敗して欄が消えた。「保存できました」と書かず、「失われます」と［入力を捨てて…］を残す（画面を移る・ログアウト）', async (_, start, what, reply) => {
    for (const [leave, title, go] of [
      [goList, leaveTitle, '入力を捨てて移る'],
      [logout, logoutTitle, '入力を捨ててログアウトする'],
    ] as const) {
      const s = await rereading(start, what, reply)
      await leave()
      expect((await dialog(title)).textContent).toContain('失われます')
      await s.read.release()
      expect(draftCard('a-1'), 'この試験の前提：欄が消えた').toBeNull()
      const d = expectOnly(title)
      expect(d.textContent).not.toContain(savedText)
      expect(d.textContent).toMatch(/保存していない入力があります.*失われます/)
      expect(button(d, go)).toBeTruthy()
      expect(saves(s, 'a-1')).toBe(0)
      expect(s.server.find('a-1')?.a.draft?.soap.objective).toBe('前の所見')
      cleanup()
      vi.unstubAllGlobals()
    }
  })

  it('過去の記録：読み直しに別の患者の記録が混ざって一覧を消した。「保存できました」と書かない', async () => {
    const s = await rereading(openHistory, lines.history, () => undefined)
    s.server.foreignRow = true
    await goList()
    await s.read.release()
    expect(draftCard('a-1')).toBeNull()
    const d = expectOnly(leaveTitle)
    expect(d.textContent).not.toContain(savedText)
    expect(d.textContent).toContain('失われます')
  })

  it('過去の記録（500）：前の一覧と入力が残る。「失われます」のまま', async () => {
    const s = await rereading(openHistory, lines.history, () => json({ status: 500 }, 500))
    await goList()
    await s.read.release()
    expect(expectOnly(leaveTitle).textContent).toContain('失われます')
    expect(field('a-1', 'O').value).toBe(written)
  })

  it.each([
    ['1つは保存でき、もう1つは欄が消えた：全部が保存できたのではないので、「失われます」を残す', ['a-3'], false],
    ['書きかけが保存できた後に欄が消えた：保存は済んでいるので、「保存できました」のまま', [], true],
  ] as const)('診察画面：%s', async (_, more, allSaved) => {
    const s = await rereading(open, lines.exam, () => json({ status: 500 }, 500), [...more])
    const save = s.hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(draftCard('a-1')!, '下書きを保存する'))
    await goList()
    await dialog(leaveTitle)
    await save()
    expect(s.server.find('a-1')?.a.draft?.soap.objective).toBe(written)
    await s.read.release()
    expect(draftCard('a-1')).toBeNull()
    const d = expectOnly(leaveTitle)
    expect(d.textContent!.includes(savedText)).toBe(allSaved)
    expect(d.textContent!.includes('失われます')).toBe(!allSaved)
    for (const id of more) expect(s.server.find(id)?.a.draft?.soap.objective).toBe('前の所見')
  })
})
