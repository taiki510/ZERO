// #1507 の実装の試験：処方を作る・写す操作の結果が分からないときの、確かめ直しの道・知らせ・フォーカス・離れる前の知らせ（#1507 の【画面の設計】の1〜4節）。
// 受入テスト（createUnknown.acceptance.test.tsx）が決めなかった細部を見る。偽のサーバーは correctionKit。架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { notRevertedForBoth, withoutPrescriptionUnknown, withoutUnsavedInput } from '../records/leaveExam'
import { Workspace } from '../shell/Workspace'
import {
  buttonIn, cancellation, card, disabled, draft, drugX, drugY, drugZ, expectIn, focused, hold, isCreate, isRxList, isSave, isSources, json, line, lost, nav, NOW, openRx, p1, p1b, panel, patientBand, physician, pressCancel, problem, rx, screenText, seen, serve, settle, show, squeeze, textOf, ver, visit, world, numberOf,
  type Call, type Rx, type World, YESTERDAY,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
  Reflect.deleteProperty(Element.prototype, 'scrollIntoView')
})

const UNKNOWN = '処方を作れたか確かめられませんでした。'
const COPYING = `${UNKNOWN}（${YESTERDAY.replaceAll('-', '/')} の受診の、${drugX} ほか1剤を写す操作）`
const HELD = '前の操作で処方を作れたか確かめるまで、押せません。'
const GONE = '写した元の処方は、写す元の一覧に今はありません（訂正・取消された可能性があります）。薬と量を確かめてください。'
const CHECK = '作れたか確かめる'
const NEW = '新しい処方を書く'
const COPY = 'この処方を写す'
type Op = '写す' | '新しく書く'
const ops: Op[] = ['写す', '新しく書く']
const OPENED: Record<Op, string> = { 写す: `${YESTERDAY.replaceAll('-', '/')} の受診の処方を写した下書きを開きました。`, 新しく書く: '新しい処方の下書きを開きました。' }

const scene = (over: Partial<World> = {}): World =>
  world({
    visits: [visit(p1), visit(p1, { encounterId: 'e-old-a', serviceDate: YESTERDAY, status: 'settled' }), visit(p1b)],
    rxs: [rx(p1, 'rx-a', { encounterId: 'e-old-a' }), rx(p1, 'rx-b', { encounterId: 'e-old-a', versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })],
    ...over,
  })
/** 前から面に開いている、同じ操作で作った自分の下書き。 */
const before = (op: Op): Rx =>
  rx(p1, 'rx-before', { versions: [], copiedFrom: op === '写す' ? 'rx-a-v1' : null, draft: draft(1, { lines: [line(1, 'ZX0014', drugY)], requestId: 'req-before' }) })

const button = (name: string) => buttonIn(panel(), name)
const copyRows = (drug: string) => within(panel()).queryAllByRole('row').filter((r) => textOf(r).includes(squeeze(drug)) && within(r).queryByRole('button', { name: COPY }) !== null)
const copyButton = (drug: string) => buttonIn(copyRows(drug)[0], COPY)
const press = (b: HTMLElement, detail = 1) => {
  b.focus()
  fireEvent.click(b, { detail })
}
async function openSources() {
  press(button('前回の処方を写す'))
  await waitFor(() => copyButton(drugZ))
}
const same = (op: Op) => (op === '写す' ? copyButton(drugX) : button(NEW))
const creates = (calls: Call[]) => calls.filter(isCreate(p1))
const drafts = (w: World) => w.rxs.filter((r) => r.draft !== null)
/** 結果が分からない知らせ（なければ null）。 */
const unknownNotice = () => panel().querySelector<HTMLElement>('[data-rx-create-unknown]')
/** 作れたが一覧を読めていない知らせ（なければ null）。 */
const madeNotice = () => panel().querySelector<HTMLElement>('[data-rx-create-made]')
const REREAD = '読み直す'
const head = (id: string) => panel().querySelector(`[data-rx-head="${id}"]`)
/** 開いた下書きのカードの中の、写した元がない注意（なければ null）。面の上の知らせのまとまりは数えない。 */
const goneIn = (id: string) => panel().querySelector<HTMLElement>(`[data-rx-card="${id}"] [data-rx-source-gone]`)
const goneAnywhere = () => textOf(panel()).split(squeeze(GONE)).length - 1
/** 面を送る先を、送った順に覚える（jsdom は scrollIntoView を持たない）。 */
function watchReveals(): Element[] {
  const to: Element[] = []
  Element.prototype.scrollIntoView = function (this: Element) {
    to.push(this)
  }
  return to
}
/** 写した応答が失われ、その間に写した元が訂正された。できていた下書きが開く所まで進める。 */
async function openStaleCopy(w: World) {
  w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); w.rxs[0].versions.push(ver('rx-a', 2)); return lost() } })
  press(copyButton(drugX))
  await seen(OPENED['写す'])
}
const focusIsIn = (el: () => Element | null) =>
  waitFor(() => {
    expect(el()).not.toBeNull()
    expect(focused()).toBe(el())
  })

async function start(w: World) {
  const calls = serve(w)
  show()
  await openRx()
  await openSources()
  return calls
}
/** 作る操作の応答を失う。作られていないまま、結果が分からない所まで進める。返す関数で、最初の要求を遅れてサーバーに届ける。 */
async function doubt(w: World, op: Op): Promise<() => void> {
  let late = () => undefined as unknown
  w.hooks.push({ when: isCreate(p1), reply: (go) => { late = go; return lost() } })
  press(same(op))
  await seen(UNKNOWN)
  await settle()
  return () => void late()
}

describe('HZ-104 #1507 知らせと、行に頼らない確かめ直し', () => {
  it('知らせに何の操作かを出し、フォーカスは知らせへ。押せない理由は［新しい処方を書く］の行と表の上に出て、ボタンと結び付く', async () => {
    const w = scene()
    await start(w)
    await doubt(w, '写す')
    expectIn(unknownNotice()!, COPYING)
    expectIn(unknownNotice()!, '［作れたか確かめる］を押してください。まだできていなければ、ここで作ります（2件にはなりません）。確かめるまで、ほかの処方を作る・写す操作は押せません。')
    await focusIsIn(unknownNotice)
    for (const b of [button(NEW), copyButton(drugZ)]) {
      expect(disabled(b)).toBe(true)
      expect(document.getElementById(b.getAttribute('aria-describedby')!)!.textContent).toBe(HELD)
    }
    expect(button(NEW).getAttribute('aria-describedby')).not.toBe(copyButton(drugZ).getAttribute('aria-describedby'))
    expect(copyButton(drugX).getAttribute('aria-describedby')).toBeNull()
  })

  it('新しく書くときは「（新しい処方を書く操作）」と書き、［新しい処方を書く］の行には押せない理由を出さない', async () => {
    const w = scene()
    await start(w)
    await doubt(w, '新しく書く')
    expectIn(unknownNotice()!, `${UNKNOWN}（新しい処方を書く操作）`)
    expect(textOf(panel()).split(squeeze(HELD))).toHaveLength(2) // 表の上の1か所
    press(button('やめる'))
    expect(textOf(panel())).not.toContain(squeeze(HELD))
  })

  it.each([
    ['作られていた', true],
    ['作られていない', false],
  ])('写す元が訂正され、一覧を開き直して行が消えた（最初の要求では%s）：［作れたか確かめる］から同じ要求で確かめ直せる', async (_, made) => {
    const w = scene()
    const calls = await start(w)
    const arrive = await doubt(w, '写す')
    if (made) arrive()
    w.rxs[0].versions.push(ver('rx-a', 2, { lines: [line(1, 'ZX0014', drugY)] }))
    press(button('やめる'))
    await openSources()
    expect(copyRows(drugX)).toHaveLength(0)
    expect(disabled(copyButton(drugY))).toBe(true) // 訂正後の版の行は、別の操作

    const check = button(CHECK)
    press(check)
    await waitFor(() => expect(creates(calls)).toHaveLength(2))
    expect(creates(calls)[1].body).toEqual(creates(calls)[0].body)
    if (made) {
      await card(drugX)
      await seen(OPENED['写す'])
      await seen(GONE)
      expect(drafts(w)).toHaveLength(1)
      await focusIsIn(() => head('rx-made-1'))
    } else {
      await seen('処方は作っていません。選んだ処方は、選んでから写すまでの間に訂正・取消されました。一覧を読み直しました。')
      expect(drafts(w)).toHaveLength(0)
      expect(focused()).not.toBe(document.body)
      expectIn(focused(), '処方は作っていません')
    }
    await waitFor(() => expect(disabled(button(NEW))).toBe(false))
    expect(unknownNotice()).toBeNull()
  })

  it.each([
    ['［状態を戻す］の後', (w: World) => void (w.visits[0].status = 'accepted')],
    ['記録の確定の後', (w: World) => void (w.visits[0].status = 'examination_finished')],
  ])('受付の状態が変わっても（%s）、作られていれば確かめ直せて、下書きは1件だけ', async (_, change) => {
    const w = scene()
    await start(w)
    const arrive = await doubt(w, '新しく書く')
    arrive()
    change(w)
    press(button(CHECK))
    await seen(OPENED['新しく書く'])
    expect(drafts(w)).toHaveLength(1)
  })

  it('確かめている間は「確かめています…」と出し、フォーカスを残す。続けて押しても送らない。まだ分からなければ［作れたか確かめる］に残る', async () => {
    const w = scene()
    const calls = await start(w)
    await doubt(w, '写す')
    const h = hold(isCreate(p1))
    w.hooks.push({ when: h.when, reply: async () => { await h.reply(() => json({}), {} as Call); return lost() } })
    const check = button(CHECK)
    press(check)
    await waitFor(() => expect(check.textContent).toBe('確かめています…'))
    expect(disabled(check)).toBe(true)
    expect(focused()).toBe(check)
    press(check)
    press(copyButton(drugX))
    check.focus()
    await settle()
    expect(creates(calls)).toHaveLength(2)
    h.release()
    await waitFor(() => expect(check.textContent).toBe(CHECK))
    await settle()
    expect(focused()).toBe(check)
    expect(disabled(copyButton(drugZ))).toBe(true)
  })

  it('同じ行から確かめ直して、まだ分からないときは、上の知らせへフォーカスを移す', async () => {
    const w = scene()
    await start(w)
    await doubt(w, '写す')
    w.hooks.push({ when: isCreate(p1), reply: lost })
    press(copyButton(drugX))
    await focusIsIn(unknownNotice)
  })

  it('止めるのは処方を作る操作だけ。前からある下書きの保存は続けられる', async () => {
    const w = scene()
    w.rxs.push(before('写す'))
    const calls = await start(w)
    await doubt(w, '写す')
    fireEvent.change(within(panel()).getByRole('textbox', { name: '日数' }), { target: { value: '14' } })
    press(button('下書きを保存する'))
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(1))
    await seen('保存しました')
    expect(unknownNotice()).not.toBeNull()
    expect(disabled(button('内容を確かめて確定する'))).toBe(false)
    expect(disabled(button('下書きを破棄する'))).toBe(false)
  })
})

describe('HZ-104 #1507 どれを「作れた」と読むか', () => {
  it.each(ops)('%s：前からある下書きの横に開く。知らせは「開きました」に替わり、「分からない」と読む文と理由は消え、フォーカスは新しい下書きの見出しへ', async (op) => {
    const w = scene()
    w.rxs.push(before(op))
    await start(w)
    w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); return lost() } })
    press(same(op))
    await seen(OPENED[op])
    expect(screenText()).not.toContain('確かめられませんでした')
    expect(textOf(panel())).not.toContain(squeeze(HELD))
    expect(textOf(panel())).not.toContain(squeeze(GONE))
    await focusIsIn(() => head('rx-made-1'))
    expect(head('rx-before')).not.toBeNull()
    // 次の操作で消える
    await openSources()
    press(copyButton(drugZ))
    await card(drugZ)
    expect(textOf(panel())).not.toContain(squeeze(OPENED[op]))
  })

  it('最初から応答が届いたときは、今までどおり知らせを足さずに開く', async () => {
    const w = scene()
    const calls = await start(w)
    press(copyButton(drugX))
    await card(drugX)
    await settle()
    expect(screenText()).not.toContain('開きました')
    expect(creates(calls)).toHaveLength(1)
    expect(calls.filter(isSources)).toHaveLength(1)
  })

  it('同じ操作の下書きが、見ていない間に2件増えていたら、どちらとも決めずに止めを続ける。確かめ直した応答の処方で開く', async () => {
    const w = scene()
    const calls = await start(w)
    w.rxs.push({ ...before('写す'), id: 'rx-tab2' })
    w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); return lost() } })
    press(copyButton(drugX))
    await waitFor(() => expect(head('rx-made-1')).not.toBeNull())
    await settle()
    expect(unknownNotice()).not.toBeNull()
    expect(disabled(button(NEW))).toBe(true)
    press(button(CHECK))
    await seen(OPENED['写す'])
    await focusIsIn(() => head('rx-made-1'))
    expect(creates(calls)[1].body).toEqual(creates(calls)[0].body)
    expect(drafts(w)).toHaveLength(2)
  })

  it('写した元が、面に出ている一覧より後に訂正されていても、読み直して気づき、薬と量を確かめるよう知らせる', async () => {
    const w = scene()
    await start(w)
    w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); w.rxs[0].versions.push(ver('rx-a', 2)); return lost() } })
    press(copyButton(drugX))
    await seen(OPENED['写す'])
    await seen(GONE)
  })

  it('写す元の一覧を読めなければ、元があるともないとも書かない', async () => {
    const w = scene()
    await start(w)
    w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); return lost() } }, { when: isSources, reply: lost })
    press(copyButton(drugX))
    await seen(OPENED['写す'])
    await settle()
    expect(textOf(panel())).not.toContain('写した元の処方は')
    expect(textOf(panel())).not.toContain('写す元を読み込めませんでした')
  })
})

describe('HZ-104・REQ-404-3 #1507 作れたと分かってから、一覧で開き終えるまで', () => {
  const whens = ['最初の応答で作れた', '応答が失われ、確かめ直しで作れた'] as const
  it.each(ops.flatMap((op) => whens.map((x): [Op, (typeof whens)[number]] => [op, x])))('%s（%s）：一覧の応答を待つ間に、同じ操作・別の操作を続けて押しても、間を置いて押しても、Enter で押しても、作成の要求は増えず、下書きは1件だけ。開いた後は次を作れる', async (op, when) => {
    const w = scene()
    const calls = await start(w)
    const again = when !== '最初の応答で作れた'
    if (again) (await doubt(w, op))()
    const sent = again ? 2 : 1
    const list = hold(isRxList(p1))
    w.hooks.push(list)
    press(same(op))
    await waitFor(() => expect(creates(calls)).toHaveLength(sent))
    await waitFor(() => expect(w.hooks).toHaveLength(0)) // 一覧を頼んで、待っている
    await settle()

    const buttons = [same(op), button(NEW), copyButton(drugX), copyButton(drugZ)]
    for (const b of buttons) expect(disabled(b)).toBe(true)
    for (const detail of [1, 2, 0])
      for (const b of buttons) {
        press(b, detail)
        await settle(0)
      }
    expect(creates(calls)).toHaveLength(sent)
    list.release()
    await waitFor(() => expect(head('rx-made-1')).not.toBeNull())
    await settle()
    expect(creates(calls)).toHaveLength(sent)
    expect(drafts(w)).toHaveLength(1)
    expect(panel().querySelectorAll('[data-rx-card]')).toHaveLength(1)

    await waitFor(() => expect(disabled(button(NEW))).toBe(false))
    press(button(NEW))
    await waitFor(() => expect(drafts(w)).toHaveLength(2))
    expect(creates(calls)[sent].body.requestId).not.toBe(creates(calls)[0].body.requestId)
  })

  it.each([
    ['その後の一覧は読める', false],
    ['その後の一覧も読めない', true],
  ])('一覧の読み直しが、［取消にする］の前の読みに追い越され、その読みが失敗した（%s）：止まったままにならず、できた下書きが出る', async (_, unread) => {
    const w = scene()
    w.rxs.push(rx(p1, 'rx-today', { versions: [ver('rx-today', 1, { lines: [line(1, 'ZX0014', drugY)] })] }))
    const calls = await start(w)
    const list = hold(isRxList(p1))
    w.hooks.push(list, { when: isRxList(p1), reply: lost })
    if (unread) w.hooks.push({ when: isRxList(p1), reply: lost })
    press(copyButton(drugX))
    await waitFor(() => expect(creates(calls)).toHaveLength(1))
    await settle()
    const cards = () => within(panel()).getAllByRole('button', { name: '取消にする' })
    expect(cards()).toHaveLength(1)
    await pressCancel(drugY)
    await settle()
    list.release()
    if (unread) {
      await seen('処方は作れています。［読み直す］を押すと、一覧に出ます。')
      press(button('読み直す'))
    }
    await waitFor(() => expect(head('rx-made-1')).not.toBeNull())
    await waitFor(() => expect(disabled(button(NEW))).toBe(false))
    expect(creates(calls)).toHaveLength(1)
    expect(drafts(w)).toHaveLength(1)
  })
})

describe('HZ-140・HZ-104・UI-6-9 #1507 写した元が今の一覧にない注意は、その下書きのカードに残る', () => {
  const inCard = (id: string, name: string) => buttonIn(panel().querySelector<HTMLElement>(`[data-rx-card="${id}"]`)!, name)
  const openConfirm = async (id: string) => {
    await waitFor(() => expect(disabled(inCard(id, '内容を確かめて確定する'))).toBe(false))
    press(inCard(id, '内容を確かめて確定する'))
    return screen.findByRole('dialog', { name: /処方を確定する/ })
  }

  it.each(['破棄', '確定'])('見出しのすぐ下に出し、ほかの下書きには出さない。確定の窓を開いて閉じても、保存しても、別の処方を作っても残る。%sすると消える', async (end) => {
    const w = scene()
    w.rxs.push(before('写す'))
    await start(w)
    await openStaleCopy(w)
    await waitFor(() => expect(goneIn('rx-made-1')).not.toBeNull())
    expectIn(goneIn('rx-made-1')!, GONE)
    expect(goneAnywhere()).toBe(1)
    // 見出し → 注意 → 「開きました」の順に並ぶ
    const opened = panel().querySelector('[data-rx-card="rx-made-1"] [data-rx-created]')!
    expect(head('rx-made-1')!.compareDocumentPosition(goneIn('rx-made-1')!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(goneIn('rx-made-1')!.compareDocumentPosition(opened) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()

    fireEvent.click(buttonIn(await openConfirm('rx-made-1'), 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(goneIn('rx-made-1')).not.toBeNull()
    expect(textOf(panel())).not.toContain(squeeze(OPENED['写す'])) // 「開きました」は次の操作で消える
    fireEvent.change(within(panel().querySelector<HTMLElement>('[data-rx-card="rx-made-1"]')!).getAllByRole('textbox', { name: '日数' })[0], { target: { value: '14' } })
    press(inCard('rx-made-1', '下書きを保存する'))
    await seen('保存しました')
    expect(goneIn('rx-made-1')).not.toBeNull()
    press(button(NEW))
    await waitFor(() => expect(head('rx-made-2')).not.toBeNull())
    await settle()
    expect(goneIn('rx-made-1')).not.toBeNull()
    expect(goneAnywhere()).toBe(1)

    if (end === '破棄') {
      press(inCard('rx-made-1', '下書きを破棄する'))
      fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '処方の下書きを破棄する' }), '破棄する'))
      await seen('処方の下書きを破棄しました')
    } else {
      fireEvent.click(buttonIn(await openConfirm('rx-made-1'), '確定する'))
      await seen('処方を確定しました')
      // 確定した処方の訂正の下書きにも出さない（直すのは確定した中身で、写した元ではない）
      await settle()
      const made = Array.from(panel().querySelectorAll<HTMLElement>('article')).find((a) => within(a).queryByRole('button', { name: '訂正する' }) !== null)!
      press(buttonIn(made, '訂正する'))
      await within(panel()).findByRole('textbox', { name: /訂正の理由/ })
      await settle()
    }
    expect(goneAnywhere()).toBe(0)
  })

  it('下書きを破棄したら、「写した下書きを開きました」も残さない', async () => {
    const w = scene()
    await start(w)
    await doubt(w, '写す')
    press(button(CHECK))
    await seen(OPENED['写す'])
    press(inCard('rx-made-1', '下書きを破棄する'))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '処方の下書きを破棄する' }), '破棄する'))
    await seen('処方の下書きを破棄しました')
    expect(screenText()).not.toContain(squeeze(OPENED['写す']))
  })

  it.each([
    ['下書きの見出しにいるときは、注意が見えるまで面を送る', true],
    ['欄へ移っているときは、面を動かさない', false],
  ])('注意が後から届いた。職員が%s。どちらでもフォーカスは動かさない', async (_, stays) => {
    const w = scene()
    await start(w)
    const h = hold(isSources)
    w.hooks.push(h)
    const revealed = watchReveals()
    await openStaleCopy(w)
    await focusIsIn(() => head('rx-made-1'))
    expect(revealed.at(-1)).toBe(head('rx-made-1'))
    expect(goneIn('rx-made-1')).toBeNull()
    const at = stays ? (head('rx-made-1') as HTMLElement) : within(panel()).getAllByRole('textbox', { name: '日数' })[0]
    at.focus()
    revealed.length = 0
    h.release()
    await waitFor(() => expect(goneIn('rx-made-1')).not.toBeNull())
    await settle()
    expect(focused()).toBe(at)
    if (stays) expect(revealed.at(-1)).toBe(goneIn('rx-made-1'))
    else expect(revealed).toEqual([])
  })

  it.each([
    ['権限がなくなっていた', 'forbidden', 1],
    ['開く理由を求められた', 'access-reason-required', 0],
  ])('写した元の読み直しで、%s（403）：権限の変化だけを画面の全体へ伝え、元があるともないとも書かない', async (_, type, times) => {
    const w = scene()
    const onForbidden = vi.fn()
    serve(w)
    render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onForbidden={onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
    await openRx()
    await openSources()
    w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); return lost() } }, { when: isSources, reply: () => problem(403, type) })
    press(copyButton(drugX))
    await seen(OPENED['写す'])
    await settle()
    expect(onForbidden).toHaveBeenCalledTimes(times)
    expect(textOf(panel())).not.toContain('写した元の処方は')
  })
})

describe('HZ-104・UI-6-2 #1507 確かめ直しの答えごとの表示', () => {
  it.each<[string, (r: Rx) => void, string]>([
    ['破棄', () => undefined, '作った下書きは、別の画面で破棄されています。'],
    ['確定', (r) => void r.versions.push(ver(r.id, 1, { lines: [line(1, 'ZX0014', drugY)] })), '作った処方は、別の画面で確定されています。'],
    ['取消', (r) => { r.versions.push(ver(r.id, 1, { lines: [line(1, 'ZX0014', drugY)] })); r.cancellation = cancellation() }, '作った処方は、取消になっています。'],
  ])('作られた後に別の画面で%sされていた：止めを外し、一覧で確かめた今の状態を書く', async (_, change, text) => {
    const w = scene()
    await start(w)
    const arrive = await doubt(w, '写す')
    arrive()
    const made = w.rxs.find((r) => r.id === 'rx-made-1')!
    made.draft = null
    change(made)
    press(button(CHECK))
    await seen(text)
    expect(unknownNotice()).toBeNull()
    expect(screenText()).not.toContain('開きました')
    expect(disabled(button(NEW))).toBe(false)
    await waitFor(() => expectIn(focused(), text))
  })

  it.each<[string, boolean]>([
    ['応答が失われ、確かめ直しで作れた', true],
    ['最初の応答で作れた', false],
  ])('作れていたが、一覧を読めない（%s）：「処方は作れています」の知らせの中に［読み直す］を1つだけ出し、フォーカスは知らせへ。読む間も、また失敗しても、知らせとフォーカスは残る。読めたら、前からの下書きと見分けられるよう、作れた下書きの見出しへ移す', async (_, again) => {
    const w = scene()
    w.rxs.push(before('写す'), { ...before('写す'), id: 'rx-before-2' })
    const calls = await start(w)
    if (again) await doubt(w, '写す')
    w.hooks.push({ when: isRxList(p1), reply: lost })
    press(again ? button(CHECK) : copyButton(drugX))
    await seen('処方は作れています。［読み直す］を押すと、一覧に出ます。')
    expect(unknownNotice()).toBeNull()
    await focusIsIn(madeNotice)
    /** 押すボタンは知らせの中の1つだけ。面の下の「［読み直す］を押してください。」は出さない。 */
    const onlyInNotice = () => {
      expect(within(panel()).getAllByRole('button', { name: /^読み直/ })).toHaveLength(1)
      expect(within(madeNotice()!).getAllByRole('button', { name: /^読み直/ })).toHaveLength(1)
      expect(textOf(panel())).not.toContain('［読み直す］を押してください。')
    }
    onlyInNotice()

    const list = hold(isRxList(p1))
    w.hooks.push({ when: list.when, reply: async (go) => { await list.reply(go, {} as Call); return lost() } })
    press(button(REREAD))
    const waiting = button('読み直しています…')
    onlyInNotice()
    expect(disabled(waiting)).toBe(true)
    const reads = calls.filter(isRxList(p1)).length
    press(waiting)
    await settle()
    expect(calls.filter(isRxList(p1))).toHaveLength(reads)
    expect(focused()).toBe(waiting)
    list.release()
    await seen('処方を読み込めませんでした。通信を確かめて')
    onlyInNotice()
    expect(disabled(button(REREAD))).toBe(false)
    expect(focused()).toBe(button(REREAD))

    press(button(REREAD))
    await seen(OPENED['写す'])
    expect(screenText()).not.toContain('処方は作れています')
    await focusIsIn(() => head('rx-made-1'))
    expect(creates(calls)).toHaveLength(again ? 2 : 1)
    expect(drafts(w)).toHaveLength(3)
  })

  it.each(['下書きがある', '処方が1件もない'])('ふだんの［読み直す］で一覧を読めた後（%s）、フォーカスを body に落としたままにしない', async (when) => {
    const w = scene()
    if (when === '下書きがある') w.rxs.push(before('写す'))
    w.hooks.push({ when: isRxList(p1), reply: lost })
    serve(w)
    show()
    await openRx()
    await seen('処方を読み込めませんでした。［読み直す］を押してください。')
    press(button(REREAD))
    await waitFor(() => button(NEW))
    if (when === '下書きがある') await focusIsIn(() => head('rx-before'))
    else await focusIsIn(() => within(panel()).queryByRole('heading', { name: 'この受付の確定した処方（0件）' }))
  })

  it('403：権限がないことも知らせに出し、知らせとボタンを残す。行が増えるので、薬の名前は省く', async () => {
    const w = scene()
    await start(w)
    await doubt(w, '写す')
    w.hooks.push({ when: isCreate(p1), reply: () => problem(403, 'forbidden') })
    press(button(CHECK))
    await seen('処方を書く権限がありません。')
    expectIn(unknownNotice()!, `${UNKNOWN}（${YESTERDAY.replaceAll('-', '/')} の受診の処方を写す操作）`)
    expect(textOf(unknownNotice()!)).not.toContain(squeeze(drugX))
    await waitFor(() => expect(disabled(button(CHECK))).toBe(false))
  })

  it.each([
    [404, 'not-found'],
    [409, 'prescription-context-mismatch'],
    [409, 'request-id-reused'],
  ])('%i %s：ボタンのない文に替え、同じ操作も含めて止める。離れる前の知らせは出さない', async (status, type) => {
    const w = scene()
    const calls = await start(w)
    await doubt(w, '写す')
    w.hooks.push({ when: isCreate(p1), reply: () => problem(status, type) })
    press(button(CHECK))
    await seen('この画面では確かめられません。受付一覧から開き直して、処方の下書きがあるかを確かめてください。')
    expect(within(unknownNotice()!).queryByRole('button')).toBeNull()
    await focusIsIn(unknownNotice)
    for (const b of [button(NEW), copyButton(drugX), copyButton(drugZ)]) {
      expect(disabled(b)).toBe(true)
      expect(b.getAttribute('aria-describedby')).not.toBeNull()
      press(b)
    }
    await settle()
    expect(creates(calls)).toHaveLength(2)
    press(within(nav()).getByRole('button', { name: '受付一覧' }))
    await screen.findByText(/時点の内容/)
    expect(screen.queryByRole('dialog')).toBeNull()
  })
})

describe('UI-5-6・UI-7-9 #1507 続けての押しと、待つ間に移ったフォーカス', () => {
  it.each(['下書きを破棄する', '前回の処方を写す', NEW])('下書きが開いた直後に、2度押しの2回目が［%s］に当たっても受けない。間を置いた押しは受ける', async (name) => {
    const w = scene()
    const calls = await start(w)
    await doubt(w, '新しく書く')
    press(button(CHECK))
    await seen(OPENED['新しく書く'])
    press(button(name), 2)
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(within(panel()).queryAllByRole('button', { name: COPY })).toHaveLength(0)
    expect(creates(calls)).toHaveLength(2)
    if (name !== '下書きを破棄する') return
    press(button(name))
    await screen.findByRole('dialog', { name: '処方の下書きを破棄する' })
  })

  it('待つ間に別の欄へ移っていたら、結果が分からなくなっても、下書きが開いても、フォーカスを奪わない', async () => {
    const w = scene()
    w.rxs.push(before('写す'))
    await start(w)
    const h = hold(isCreate(p1))
    const list = hold(isRxList(p1))
    w.hooks.push({ when: h.when, reply: async (go) => { await h.reply(go, {} as Call); return lost() } }, list)
    press(copyButton(drugX))
    const days = within(panel()).getByRole('textbox', { name: '日数' })
    days.focus()
    h.release()
    await seen(UNKNOWN)
    expect(focused()).toBe(days)
    list.release()
    await seen(OPENED['写す'])
    await settle()
    expect(focused()).toBe(days)
  })
})

describe('UI-6-9 #1507 一覧の読み直しも失敗したとき', () => {
  it('「処方を読み込めませんでした」が後から上に入っても、［作れたか確かめる］の知らせが見えるように送り直す。フォーカスは知らせのまま', async () => {
    const w = scene()
    await start(w)
    const revealed = watchReveals()
    const list = hold(isRxList(p1))
    w.hooks.push({ when: isCreate(p1), reply: lost }, { when: list.when, reply: async (go) => { await list.reply(go, {} as Call); return lost() } })
    press(copyButton(drugX))
    await seen(UNKNOWN)
    await focusIsIn(unknownNotice)
    await settle()
    revealed.length = 0
    list.release()
    await seen('処方を読み込めませんでした。通信を確かめて')
    await settle()
    expect(revealed.at(-1)).toBe(unknownNotice())
    expect(focused()).toBe(unknownNotice())
  })
})

describe('UI-3-8・HZ-006 #1507 離れる前に知らせる', () => {
  const LEFT = '処方を作れたかどうか分かっていません。'
  const LEAVE = `${LEFT}離れると、確かめられなくなります。先に処方のタブで、作れたかを確かめてください。`
  const goList = () => press(within(nav()).getByRole('button', { name: '受付一覧' }))
  const leaveDialog = (name = '画面を移る前に確かめてください') => screen.findByRole('dialog', { name })

  it.each(['分からない間', '最初の応答を待つ間'])('%s：画面を移る前・ログアウトの前に窓を出す。残れば、知らせと確かめ直しの道がそのまま使える', async (when) => {
    const w = scene()
    await start(w)
    const h = hold(isCreate(p1))
    if (when === '分からない間') await doubt(w, '写す')
    else {
      w.hooks.push({ when: h.when, reply: async (go) => { await h.reply(go, {} as Call); return lost() } })
      press(copyButton(drugX))
      await settle()
    }
    goList()
    const d = await leaveDialog()
    expect(within(d).getAllByRole('paragraph').map(textOf)).toEqual([squeeze(LEAVE)])
    fireEvent.click(buttonIn(d, 'この画面に残る'))
    press(screen.getByRole('button', { name: 'ログアウト' }))
    const out = await leaveDialog('ログアウトする前に確かめてください')
    expectIn(out, `${LEFT}ログアウトすると、確かめられなくなります。先に処方のタブで、作れたかを確かめてください。`)
    fireEvent.click(buttonIn(out, 'この画面に残る'))
    if (when !== '分からない間') {
      h.release()
      await seen(OPENED['写す'])
    } else {
      expectIn(unknownNotice()!, COPYING)
      press(button(CHECK))
      await seen(OPENED['写す'])
    }
    // 分かった後は、知らせずに移る
    goList()
    await screen.findByText(/時点の内容/)
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it.each([
    ['応答が失われた', true],
    ['作れた', false],
  ])("最初の応答を待つ間に窓で移って、同じ読みの別の患者 P1' を開いた。%s応答が届いても P1' の面は変わらず、P1 の読み直しも送らず、P1' の処方は新しい requestId・P1' の患者IDで作れる", async (_, isLost) => {
    const w = scene()
    const calls = await start(w)
    const h = hold(isCreate(p1))
    w.hooks.push({ when: h.when, reply: async (go) => { const r = await h.reply(go, {} as Call); return isLost ? lost() : r } })
    press(copyButton(drugX))
    await settle()
    goList()
    fireEvent.click(buttonIn(await leaveDialog(), '入力を捨てて移る'))
    await openRx(p1b)
    const sent = calls.length
    h.release()
    await settle(100)
    expect(calls.slice(sent).filter((c) => c.path.includes('/e-p-1/'))).toEqual([])
    expect(patientBand().textContent).toContain(numberOf(p1b))
    expect(unknownNotice()).toBeNull()
    expect(textOf(panel())).not.toContain(squeeze(drugX))
    expect(disabled(button(NEW))).toBe(false)
    press(button(NEW))
    await waitFor(() => expect(w.rxs.filter((r) => r.encounterId === 'e-p-2' && r.draft !== null)).toHaveLength(1))
    const second = calls.filter(isCreate(p1b))[0]
    expect(second.body.patientId).toBe('p-2')
    expect(second.body.requestId).not.toBe(creates(calls)[0].body.requestId)
  })

  it('分からないまま移って戻ると、止めは続けず、できていた下書きをふつうのカードとして1件だけ出す', async () => {
    const w = scene()
    const calls = await start(w)
    const arrive = await doubt(w, '写す')
    arrive()
    goList()
    fireEvent.click(buttonIn(await leaveDialog(), '入力を捨てて移る'))
    await openRx(p1b)
    expect(unknownNotice()).toBeNull()
    await openRx(p1)
    await card(drugX)
    expect(drafts(w)).toHaveLength(1)
    expect(creates(calls)).toHaveLength(1)
    expect(unknownNotice()).toBeNull()
    expect(screenText()).not.toContain('開きました')
    expect(disabled(button(NEW))).toBe(false)
  })

  const ONLY_RX = `${LEFT}状態を戻していません。処方のタブで、作れたかを確かめてください。`
  const BOTH = `${ONLY_RX}保存できなかった入力もあります。保存するか破棄してから、もう一度［状態を戻す］を押してください。`
  const UNSAVED = '状態を戻していません。保存できなかった入力があります。保存するか破棄してから、もう一度［状態を戻す］を押してください。'
  type Unsaved = '記録' | '処方' | '検査' | '依頼'
  const unsavedKinds: Unsaved[] = ['記録', '処方', '検査', '依頼']
  const isRecordCreate = (c: Call) => c.method === 'POST' && c.path === '/api/encounters/e-p-1/records'
  const isRecordSave = (c: Call) => c.method === 'PUT' && c.path === '/api/records/rec-new/draft'
  const showTab = (name: string) => fireEvent.click(screen.getByRole('tab', { name: new RegExp(`^${name}`) }))
  const tabPanel = (name: string) => screen.getByRole('tabpanel', { name: new RegExp(`^${name}`) })
  const isLabSave = (c: Call) => c.method === 'PUT' && c.path === '/api/lab-orders/lab-1/draft'
  const isRequestSave = (c: Call) => c.method === 'PUT' && c.path === '/api/nutrition-requests/nr-1/draft'
  /** 検査・依頼の面の読み（偽のサーバーが持たないもの）。自分の下書きが1件ずつある。 */
  function serveOrders(w: World) {
    const always = (path: string, body: object) => {
      const hook: World['hooks'][number] = { when: (c) => c.method === 'GET' && c.path === path, reply: () => { w.hooks.push(hook); return json(body) } }
      w.hooks.push(hook)
    }
    const empty = { encounterId: 'e-p-1', patientId: 'p-1', finalized: [], cancelled: [], otherDrafts: [] }
    const lab = { itemNo: 1, releaseId: 'rel-1', code: 'ZL1', name: '架空の検査', source: null, version: null, specimen: 'blood', availability: 'ok' }
    always('/api/encounters/e-p-1/lab-orders', { ...empty, due: [], myDrafts: [{ labOrderId: 'lab-1', revision: 1, lastDraftedAt: NOW.toISOString(), complete: true, timing: 'same_day', scheduledOn: null, destination: 'outside', items: [lab] }] })
    always('/api/encounters/e-p-1/nutrition-requests', { ...empty, serverNow: NOW.toISOString(), earlierOpen: [], earlierOpenTruncated: false, myDrafts: [{ nutritionRequestId: 'nr-1', revision: 1, lastDraftedAt: NOW.toISOString(), purpose: '架空の目的', requestedGuidance: '', cautions: '' }] })
  }
  /** 記録（400）か、処方・検査・依頼（500 か応答なし）の下書きの保存が失敗したまま、［状態を戻す］を押した所まで進める。save は、同じ下書きをもう一度保存する。 */
  async function pressRevertWith(unsaved: Unsaved | null) {
    const w = scene({ visits: [visit(p1, { revert: { to: 'accepted', operation: 'record.physician.write', blockedBy: null } }), visit(p1, { encounterId: 'e-old-a', serviceDate: YESTERDAY, status: 'settled' })] })
    w.rxs.push(before('写す'))
    serveOrders(w)
    serve(w)
    show({ ...physician, permissions: [...physician.permissions, 'order.nutrition_request.confirm', 'order.nutrition_request.confirm.view'] } as typeof physician)
    await openRx()
    await openSources()
    await doubt(w, '写す')
    if (unsaved === '検査') {
      w.hooks.push({ when: isLabSave, reply: () => problem(500, 'x') })
      showTab('検査')
      fireEvent.click(await within(tabPanel('検査')).findByRole('radio', { name: /次回/ }))
    } else if (unsaved === '依頼') {
      w.hooks.push({ when: isRequestSave, reply: () => problem(500, 'x') })
      showTab('依頼')
      fireEvent.change(await within(tabPanel('依頼')).findByDisplayValue('架空の目的'), { target: { value: '架空の目的の続き' } })
    } else if (unsaved === '処方') {
      w.hooks.push({ when: isSave, reply: lost })
      fireEvent.change(within(panel()).getByRole('textbox', { name: '日数' }), { target: { value: '14' } })
    } else if (unsaved === '記録') {
      w.hooks.push({ when: isRecordCreate, reply: () => json({ recordId: 'rec-new', revision: 1 }, 201) }, { when: isRecordSave, reply: () => problem(400, 'x') }) // 5xx は「保存できなかった」と言い切らない（#1521。その組は records/examOutcomeUnknown.impl.test.tsx）
      fireEvent.change(screen.getByRole('textbox', { name: /^S/ }), { target: { value: '架空の訴え' } })
    }
    fireEvent.click(screen.getByRole('button', { name: '状態を戻す' }))
    await seen(unsaved === null ? ONLY_RX : BOTH)
    expect(screen.queryByRole('dialog')).toBeNull()
    showTab('処方')
    const save = async () => {
      if (unsaved === '検査' || unsaved === '依頼') {
        const saves = vi.fn(() => json({ revision: 2, lastDraftedAt: new Date().toISOString(), complete: true }))
        w.hooks.push({ when: unsaved === '検査' ? isLabSave : isRequestSave, reply: saves })
        showTab(unsaved)
        press(buttonIn(tabPanel(unsaved), '下書きを保存する'))
        await waitFor(() => expect(saves).toHaveBeenCalledTimes(1))
        await settle()
        showTab('処方')
        return
      }
      if (unsaved === '記録') {
        w.hooks.push({ when: isRecordSave, reply: () => json({ revision: 2, lastDraftedAt: new Date().toISOString(), clinicalAtOutsideServiceDate: false }) })
        press(screen.getAllByRole('button', { name: '下書きを保存する' }).find((b) => !panel().contains(b))!)
        await waitFor(() => expect(w.hooks.some((h) => h.when({ method: 'PUT', path: '/api/records/rec-new/draft' } as Call))).toBe(false))
      } else press(buttonIn(panel().querySelector<HTMLElement>('[data-rx-card="rx-before"]')!, '下書きを保存する'))
      await seen('保存しました（')
      await settle()
    }
    return { w, save }
  }
  const check = async () => {
    press(button(CHECK))
    await seen(OPENED['写す'])
    await waitFor(() => expect(screenText()).not.toContain(squeeze(LEFT)))
    expect(screenText()).not.toContain('作れたかを確かめてください')
  }

  it('［状態を戻す］（処方のことだけ）：窓を開かず、作れたかを確かめるよう案内する。作れたと分かったら、その案内は消える', async () => {
    await pressRevertWith(null)
    await check()
    expect(screenText()).not.toContain('状態を戻していません')
  })

  it.each(unsavedKinds)('［状態を戻す］（%sの下書きも保存できなかった）：作れたと分かったら、保存できなかった入力の理由だけが残る。保存できたら、それも消える（「保存しました」と一緒に出さない。UI-4-7）', async (unsaved) => {
    const { save } = await pressRevertWith(unsaved)
    await check()
    await seen(UNSAVED)
    await save()
    expect(screenText()).not.toContain('保存できなかった入力')
    expect(screenText()).not.toContain('状態を戻していません')
  })

  it.each(unsavedKinds)('［状態を戻す］（%sの下書きも保存できなかった）：先に保存できたら、作れたかを確かめる案内だけが残る', async (unsaved) => {
    const { save } = await pressRevertWith(unsaved)
    await save()
    await seen(ONLY_RX)
    expect(screenText()).not.toContain('保存できなかった入力')
    await check()
    expect(screenText()).not.toContain('状態を戻していません')
  })

  it('［状態を戻す］：保存し直しが別の画面の保存と衝突して断られ、書きかけの印が消えても、保存できたとは読まず、理由を残す', async () => {
    const { w } = await pressRevertWith('処方')
    await check()
    w.hooks.push({ when: isSave, reply: () => problem(409, 'draft-revision-conflict', { lastDraftedAt: '2026-12-23T01:43:00Z' }) })
    press(buttonIn(panel().querySelector<HTMLElement>('[data-rx-card="rx-before"]')!, '下書きを保存する'))
    await seen('別の画面で保存されています')
    await settle()
    await seen(UNSAVED)
  })

  it.each([
    [notRevertedForBoth, ONLY_RX],
    [withoutPrescriptionUnknown(notRevertedForBoth), null],
    ['保存できませんでした。入力を確かめて、もう一度保存してください。', '保存できませんでした。入力を確かめて、もう一度保存してください。'],
  ])('保存できなかった入力がなくなった後の案内：ほかの理由は残し、関係のない知らせは変えない（%s）', (before, after) => {
    expect(withoutUnsavedInput(before!)).toBe(after)
  })

  it.each([
    [`入れかけの病名があります。${LEFT}状態を戻していません。処方のタブで、作れたかを確かめてください。残っている入力を保存・確定するか消してから、もう一度押してください。`, '入れかけの病名があります。状態を戻していません。残っている入力を保存・確定するか消してから、もう一度押してください。'],
    ['保存できなかった入力があるため、状態を戻していません。', '保存できなかった入力があるため、状態を戻していません。'],
  ])('作れたと分かった後の案内：ほかの理由は残し、関係のない知らせは変えない（%s）', (before, after) => {
    expect(withoutPrescriptionUnknown(before)).toBe(after)
  })
})
