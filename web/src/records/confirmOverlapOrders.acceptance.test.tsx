// #1322（リスクA）の受入テスト（Status=Pending：実装前。テスト担当）：処方・検査の指示・栄養指導の依頼の確定で、確定へ進む保存と読み直しを待つ間に、
// ほかの窓が開いた・離れ始めた・患者が替わったら、確定の窓を開かない（docs/specs/ui-guidelines.md UI-5-11。HZ-191 のうち、この3つの確定の窓の分だけ）。
// 画面の試験には Pending を外から外す仕組みがないので、実装前に落ちる試験は PR の本文に一覧にした（test/ のブランチでは CI と verify.sh が画面の試験を流さない）。
// 確かめるのは「確定の窓が一度も出ない」「窓が同時に2つ出ない」こと（windowWatch.test.tsx）。どう防ぐかは決めない。
// 設計にないので確かめないこと：待つ間に開いた窓を、保存が終わる前に閉じたときに確定の窓を開くか。窓を開かずに終わったときに短い知らせを出すか。
// Workspace ごと開く（離れる前の確かめは Workspace が出す）。場面と偽のサーバーは confirmOverlapKit.test.tsx。架空の患者・職員・薬だけを使う。
import { act, cleanup, configure, fireEvent, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { expectNeverStacked, expectNoHiddenWindow, expectOnly, shownWindows, startWatching, stopWatching } from '../shell/windowWatch.test'
import { button, dialog, draftCard, field, noDialog, press, settle, type } from './addendumTestkit.test'
import {
  all, banner, confirmAgain, expectNeverConfirmed, goList, kinds, leaveTitle, logout, logoutButton, logoutTitle, open, openOther, openTab, pane, reasonTitle, stay, toConfirm, waiting, written, type Order,
} from './confirmOverlapKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

beforeEach(startWatching)
afterEach(() => {
  stopWatching()
  cleanup()
  vi.unstubAllGlobals()
})

const stages = [
  ['保存', 'save'],
  ['保存の後の読み直し', 'list'],
] as const
const leaves = [
  ['別の画面へ移る', goList, leaveTitle],
  ['別の患者を開く', openOther, leaveTitle],
  ['ログアウトする', logout, logoutTitle],
] as const

describe.each(all)('#1322 $name の確定：待つ間に、離れる前の確かめが出た（UI-5-11。受入条件1）', (o) => {
  const cases = stages.flatMap(([at, stage]) => leaves.map(([how, leave, title]) => ({ name: `${at}を待つ間に${how}`, stage, leave, title })))

  it.each(cases)('$name（追記の書きかけが残るので確かめが出る）：確定の窓を開かず、離れる前の確かめだけが出る。残った後も後から開かず、もう一度押せば開いて、その患者・受付・版で1回だけ確定できる', async ({ stage, leave, title }) => {
    const { server, release, onLogout } = await waiting(o, stage, true)
    await leave()
    await release()
    const d = expectOnly(title)
    expectNeverConfirmed(server)
    await press(button(d, stay))
    noDialog()
    expectNeverConfirmed(server)
    expect(onLogout).not.toHaveBeenCalled()
    expect(banner().textContent).toContain('架空　太郎')
    expect(field('a-1', 'O').value).toBe(written)
    await confirmAgain(o, server)
  })

  it('離れる操作の間に保存が失敗した（500）：離れる前の確かめだけが出て、フォーカスもその中にある。残ると書いた内容があり、もう一度押せば確定できる', async () => {
    const { server, asks, release } = await waiting(o, 'save', false)
    asks.fail = o.save
    await goList()
    await release()
    const d = expectOnly(leaveTitle)
    expectNeverConfirmed(server)
    await press(button(d, stay))
    noDialog()
    asks.fail = null
    await confirmAgain(o, server)
  })
})

describe.each(all)('#1322 $name の確定：待つ間に、別の患者を開いた・ログアウトした（UI-5-11。受入条件2）', (o) => {
  it.each(stages)('%sを待つ間に別の患者を開いた（残る入力がないので、確かめずに移る）：移った先の患者を読む間も、替わった後も、前の患者の確定の窓を開かない', async (_, stage) => {
    const { server, hold, release } = await waiting(o, stage, false)
    const releaseOther = hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    await release()
    expect(server.calls.some((c) => c.url.startsWith('/api/patients/p-2'))).toBe(true) // 移り始めている
    expect(screen.queryByRole('heading', { name: /基本情報：架空　花子/ })).toBeNull() // まだ読めていない
    noDialog()
    expectNeverConfirmed(server)
    await releaseOther()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    noDialog()
    expect(banner().textContent).toContain('架空　花子')
    expectNeverConfirmed(server)
  })

  it('離れる操作の後に確定へ進んだ（別の患者を読む間に［内容を確かめて確定する］を押した）：前の患者の確定の窓を開かない', async () => {
    const s = await open()
    await openTab(o.tab)
    const releaseOther = s.hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    const b = within(pane()).queryByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
    if (b !== null) fireEvent.click(b) // 離れる途中は押せない作りでもよい
    await settle()
    noDialog()
    expectNeverConfirmed(s.server)
    await releaseOther()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    expectNeverConfirmed(s.server)
  })

  it('別の患者の読みに失敗して、前の患者の画面に残った：後から確定の窓を開かず、もう一度押せば開いて、その患者で確定できる', async () => {
    const { server, asks, hold, release } = await waiting(o, 'list', false)
    const releaseOther = hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    await release()
    noDialog()
    asks.fail = /^GET \/api\/patients\/p-2(\?|$)/
    await releaseOther()
    asks.fail = null
    noDialog()
    expectNeverConfirmed(server)
    expect(banner().textContent).toContain('架空　太郎')
    await confirmAgain(o, server)
  })

  it('離れる前の確かめで［入力を捨てて移る］を押し、移った先の患者を読む間に読み直しが終わった：前の患者の確定の窓を開かない', async () => {
    const { server, hold, release } = await waiting(o, 'list', true)
    const releaseOther = hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    await press(button(await dialog(leaveTitle), '入力を捨てて移る'))
    expect(server.calls.some((c) => c.url.startsWith('/api/patients/p-2'))).toBe(true)
    noDialog()
    await release()
    noDialog()
    expectNeverConfirmed(server)
    await releaseOther()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    noDialog()
    expectNeverConfirmed(server)
  })

  it('ログアウトの応答を待つ間に読み直しが終わった：確定の窓を開かない。ログアウトに失敗して残ったら、フォーカスを失わず、もう一度押せば確定できる', async () => {
    const { server, release, onLogout } = await waiting(o, 'list', false)
    let failed: (e: Error) => void = () => undefined
    vi.mocked(onLogout).mockReturnValueOnce(new Promise<undefined>((_, reject) => (failed = reject)))
    await logout()
    expect(onLogout).toHaveBeenCalledTimes(1)
    // ブラウザでは、押したボタンが止まると（disabled）フォーカスは body に落ちる。jsdom では落ちないので、まねる
    act(() => logoutButton().blur())
    expect(document.activeElement).toBe(document.body)
    await release()
    noDialog()
    expectNeverConfirmed(server)
    await act(async () => failed(new Error('架空の失敗')))
    await settle()
    expect(screen.getByText(/ログアウトできませんでした/)).toBeTruthy()
    noDialog()
    expectNeverConfirmed(server)
    expect(document.activeElement, 'フォーカスが body に落ちたまま（UI-7-6）').not.toBe(document.body)
    await confirmAgain(o, server)
  })
})

describe.each(all)('#1322 $name の確定：待つ間に、同じ画面のほかの窓を開いた（UI-5-11。受入条件1）', (o) => {
  it.each(stages)('%sを待つ間に、追記の破棄の窓を開いた：確定の窓を重ねず、破棄の窓とそのフォーカスを残す。閉じてもう一度押せば確定できる', async (_, stage) => {
    const { server, release } = await waiting(o, stage, false)
    await press(button(draftCard('a-1')!, '追記の下書きを破棄する'))
    await dialog(/破棄/)
    await release()
    const d = expectOnly(/破棄/)
    expectNeverConfirmed(server)
    await press(button(d, 'やめる'))
    noDialog()
    expect(server.posts(/\/discard$/)).toEqual([])
    await confirmAgain(o, server)
  })

  it('読み直しを待つ間に、同じ面の確定したものの［取消にする］の窓を開いた：確定の窓を重ねず、フォーカスは出ている窓の中', async () => {
    const { server, release } = await waiting(o, 'list', false)
    const b = button(pane(), '取消にする')
    // 待つ間は取消のボタンを止める作りなら、窓は重ならない。止めない作りなら、押したうえで重ならないことを確かめる
    const pressed = !b.disabled && b.getAttribute('aria-disabled') !== 'true'
    if (pressed) await press(b)
    await release()
    const d = screen.getByRole('dialog')
    expect(d.contains(document.activeElement)).toBe(true)
    expectNeverStacked()
    expect([o.cancelTitle, o.title]).toContain(d.querySelector('h2')?.textContent)
    expect(server.posts(/\/(finalize|cancel)$/)).toEqual([])
  })

  it('［内容を確かめて確定する］を続けて2度押した：確定の窓は1つだけ開き、確定は1回だけ送る', async () => {
    const { server, release } = await waiting(o, 'save', false)
    const b = within(pane()).queryByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
    if (b !== null) fireEvent.click(b)
    await release()
    const d = expectOnly(o.title)
    expect(shownWindows()).toEqual([o.title])
    const send = button(d, '確定する')
    fireEvent.click(send)
    fireEvent.click(send)
    await settle()
    expect(server.posts(/\/finalize$/)).toHaveLength(1)
    expectNeverStacked()
  })

  it('ほかの窓がなく、離れてもいない：今までどおり、書いた内容の確定の窓が1回だけ開き、その患者・受付・版で確定できる', async () => {
    const { server, release } = await waiting(o, 'save', false)
    await release()
    const d = expectOnly(o.title)
    expect(d.textContent).toContain(o.shows)
    await press(button(d, '確定する'))
    expect(shownWindows()).toEqual([o.title])
    expect(server.posts(/\/finalize$/).map((c) => [c.url, c.body.patientId, c.body.encounterId, c.body.expectedRevision])).toEqual([[o.finalize, 'p-1', 'e-1', 2]])
  })

  it('保存が失敗した（500）：窓を開かず、書いた内容が残り、フォーカスを失わない（UI-7-9）。もう一度押せば確定できる', async () => {
    const s = await open()
    await openTab(o.tab)
    o.write()
    s.asks.fail = o.save
    await press(toConfirm())
    expect(s.server.posts(/\/draft$/)).toHaveLength(1)
    s.asks.fail = null
    noDialog()
    expectNeverConfirmed(s.server)
    expect(document.activeElement).not.toBe(document.body)
    await confirmAgain(o, s.server)
  })
})

describe('#1322 検査の指示の確定：待つ間に、その下書き自身の破棄の窓を開いた（UI-5-11。受入条件1）', () => {
  it.each(stages)('%sを待つ間：確定の窓を重ねず、破棄の窓だけが残る。破棄した後も、消えた下書きの確定の窓を開かない', async (_, stage) => {
    const { server, release } = await waiting(kinds.lab, stage, false)
    const b = button(pane(), '下書きを破棄する')
    const pressed = !b.disabled && b.getAttribute('aria-disabled') !== 'true'
    if (!pressed) {
      await release() // 待つ間は破棄のボタンを止める作り：確定の窓だけが開く
      expectOnly(kinds.lab.title)
      expectNeverStacked()
      return
    }
    await press(b)
    await release()
    expectOnly('検査の指示の下書きを破棄する')
    expectNeverConfirmed(server)
  })
})

// ---- 2つの確定を続けて進めた ----

describe('#1322 2つの指示の確定へ続けて進んだ（UI-5-11。窓を2つ重ねない。受入条件1）', () => {
  const pairs: [Order, Order][] = [
    [kinds.rx, kinds.lab],
    [kinds.lab, kinds.nr],
    [kinds.nr, kinds.rx],
  ]
  // 先に押した方の面は、後の面へ移った時点で隠れている。そこに窓を開くと見えない（重なりの判定だけを足すと、見えない窓のせいで次の確定も開けなくなる）
  it.each(pairs.flatMap(([a, b]) => [
    { name: `${a.name}と${b.name}。先に押した方（隠れた面）が先に終わる`, a, b, order: [0, 1] },
    { name: `${a.name}と${b.name}。後に押した方が先に終わる`, a, b, order: [1, 0] },
  ]))('$name：窓は1つだけで、見える所に出て、フォーカスもその中にある', async ({ a, b, order }) => {
    const s = await open()
    const releases: (() => Promise<void>)[] = []
    for (const o of [a, b]) {
      await openTab(o.tab)
      o.write()
      releases.push(s.hold(o.save))
      await press(toConfirm())
    }
    await releases[order[0]]()
    expectNoHiddenWindow()
    if (order[0] === 1) expectOnly(b.title)
    await releases[order[1]]()
    const d = screen.getByRole('dialog')
    expectOnly(d.querySelector('h2')!.textContent!)
    expect([a.title, b.title]).toContain(d.querySelector('h2')!.textContent)
    if (order[0] === 1) expect(d.querySelector('h2')!.textContent).toBe(b.title)
    expectNeverStacked()
    expect(s.server.posts(/\/finalize$/)).toEqual([])
  })

  it.each(pairs.map(([a, b]) => ({ from: a.name, to: b.name, a, b })))('$from の確定を待つ間に、$to のタブへ移った：見えない所に確定の窓を開かず、移った先の指示を確定できる', async ({ a, b }) => {
    const { server, release } = await waiting(a, 'list', false)
    await openTab(b.tab)
    await release()
    expectNoHiddenWindow()
    expectNeverStacked()
    // 移った先に窓を出すか（元の面を見せて開くか、開かないか）は決めない。出したなら、閉じてから続ける
    const d = screen.queryByRole('dialog')
    if (d !== null) {
      expectOnly(a.title)
      await press(button(d, 'やめる'))
      await openTab(b.tab)
    }
    await press(toConfirm())
    await press(button(expectOnly(b.title), '確定する'))
    expect(server.posts(/\/finalize$/).map((c) => [c.url, c.body.patientId, c.body.encounterId])).toEqual([[b.finalize, 'p-1', 'e-1']])
  })

  it.each(all)('追記の確定と $name の確定：窓は1つしか出ない', async (o) => {
    const { server, hold, release } = await waiting(o, 'save', true)
    const releaseAddendum = hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(draftCard('a-1')!, '確定へ進む'))
    await releaseAddendum()
    expectOnly('追記を確定する')
    await release()
    expectOnly('追記を確定する')
    expectNeverStacked()
    expect(shownWindows()).toEqual(['追記を確定する'])
    expect(server.posts(/\/finalize$/)).toEqual([])
  })

  it.each(all)('$name の確定と、保存を待ってから開く［状態を戻す］：窓は1つしか出ない', async (o) => {
    const { server, release } = await waiting(o, 'save', false)
    await press(button(screen.getByRole('main'), '状態を戻す'))
    await release()
    const d = screen.getByRole('dialog')
    expect(d.contains(document.activeElement)).toBe(true)
    expectNeverStacked()
    expect(shownWindows()).toHaveLength(1)
    expect(server.posts(/\/(finalize|revert[a-z-]*)$/)).toEqual([])
  })
})

// ---- 窓を開かずに終わったときのフォーカス ----

describe.each(all)('#1322 $name の確定：窓を開かずに終わったときのフォーカス（UI-7-6・UI-7-9。申し送り b）', (o) => {
  it('待つ間に職員がフォーカスを移した欄（追記の所見）から、奪わない', async () => {
    const { release, onLogout } = await waiting(o, 'list', false)
    vi.mocked(onLogout).mockReturnValueOnce(new Promise<undefined>(() => undefined))
    await logout()
    const box = field('a-1', 'O')
    act(() => box.focus())
    await release()
    noDialog()
    expect(document.activeElement).toBe(box)
  })
})

// ---- 開く理由の窓（保存の後の読み直しが 403 access-reason-required） ----

describe('#1322 処方の確定：読み直しが開く理由を求めた（UI-5-11。ほかの窓を見る判定で、確定できなくならない）', () => {
  it('理由を選ぶ間は確定の窓を重ねず、選んだ後に確定の窓が1回だけ開いて、確定できる', async () => {
    const s = await open()
    await openTab(kinds.rx.tab)
    kinds.rx.write()
    s.asks.reason = true
    await press(toConfirm())
    const ask = expectOnly(reasonTitle)
    expectNeverConfirmed(s.server)
    fireEvent.click(within(ask).getByRole('radio', { name: /結果の確認と連絡/ }))
    await press(button(ask, '開く'))
    const d = expectOnly(kinds.rx.title)
    expectNeverStacked()
    expect(d.textContent).toContain('院内')
    await press(button(d, '確定する'))
    expect(s.server.posts(/\/finalize$/).map((c) => [c.url, c.body.patientId, c.body.expectedRevision])).toEqual([[kinds.rx.finalize, 'p-1', 2]])
  })
})

// ---- 操作の順番を入れ替えても成り立つ（docs/process/design-and-verification.md 3.5） ----

describe('#1322 操作の順番を乱数（種 1322・13221・13222）で入れ替えても、窓は同時に1つまでで、確定は職員が窓の［確定する］を押したものだけが、その患者・受付で送られる（UI-5-11）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  const done: Record<string, number> = {}

  it.each([1322, 13221, 13222])('種 %i', async (seed) => {
    const s = await open()
    type(field('a-1', 'O'), written) // 離れる操作で、いつも確かめが出る
    const next = random(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(next() * xs.length)]
    const log: string[] = []
    const count = (what: string) => {
      done[what] = (done[what] ?? 0) + 1
      log.push(what)
    }
    let held: (() => Promise<void>)[] = []
    const usable = (b: HTMLButtonElement | null) => b !== null && !b.disabled && b.getAttribute('aria-disabled') !== 'true'
    const windowOpen = () => screen.queryByRole('dialog') !== null
    const steps: Record<string, () => Promise<boolean>> = {
      確定へ進む: async () => {
        if (windowOpen()) return false
        const o = pick(all)
        await openTab(o.tab)
        const b = within(pane()).queryByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
        if (!usable(b)) return false
        held.push(s.hold(pick([o.save, o.list])))
        await press(b!)
        return true
      },
      放す: async () => {
        const release = held.shift()
        if (release === undefined) return false
        await release()
        return true
      },
      離れる: async () => {
        if (windowOpen()) return false
        await pick([goList, openOther, logout])()
        return true
      },
      追記の破棄: async () => {
        if (windowOpen()) return false
        await press(button(draftCard('a-1')!, '追記の下書きを破棄する'))
        return true
      },
      窓を閉じる: async () => {
        const d = screen.queryByRole('dialog')
        if (d === null) return false
        await press(within(d).queryByRole<HTMLButtonElement>('button', { name: stay }) ?? button(d, 'やめる'))
        return true
      },
    }
    for (let i = 0; i < 40; i++) {
      const what = pick(Object.keys(steps))
      if (await steps[what]()) count(what)
      const where = `種 ${seed}、操作：${log.join(' → ')}`
      expect(screen.queryAllByRole('dialog').length, where).toBeLessThanOrEqual(1)
      expectNoHiddenWindow()
      const d = screen.queryByRole('dialog')
      if (d !== null) expect(d.contains(document.activeElement), `フォーカスが窓の外。${where}`).toBe(true)
      expect(s.server.posts(/\/finalize$/), where).toEqual([])
      expect(banner().textContent, where).toContain('架空　太郎')
    }
    expectNeverStacked()
    // 終わりに全部放して窓を閉じると、まだ残っている指示は、その患者・受付で確定できる
    for (const release of held) await release()
    held = []
    while (windowOpen()) await steps['窓を閉じる']()
    await openTab(kinds.nr.tab)
    await press(toConfirm())
    await press(button(expectOnly(kinds.nr.title), '確定する'))
    expect(s.server.posts(/\/finalize$/).map((c) => [c.url, c.body.patientId, c.body.encounterId])).toEqual([[kinds.nr.finalize, 'p-1', 'e-1']])
    expectNeverStacked()
  }, 60000)

  it('どの操作も、1回以上は実際に行われた（空振りで通っていない）', () => {
    for (const what of ['確定へ進む', '放す', '離れる', '追記の破棄', '窓を閉じる']) expect(done[what] ?? 0, what).toBeGreaterThan(0)
  })
})
