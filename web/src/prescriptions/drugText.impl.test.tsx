// #1475（リスクA）の実装者の試験：薬の欄に打った文字を、行のデータとして持つようにしたことで新しく生まれうる誤りと、離れる前の知らせ。
// 受入条件の本体（確定へ進めない・選べば進める・量を止める）は drugText.acceptance.test.tsx（テスト担当）。画面の設計 4節の表の「開発担当」の行と、
// 実装前の確かめ（PR #1487）の「実装のPRで見る点」（別の患者・別の処方のカードに、文字・印・止めが移らない）を確かめる。
// ［元の薬に戻す］の2度押しの配置は、本物のブラウザの e2e/prescription-mixups.e2e.ts。架空の患者・職員・薬だけを使う。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  buttonIn, disabled, draft, drugX, drugY, drugZ, expectIn, expectNotIn, hold, isFinalize, isSave, line, masterDrug, nav, noDialog, NOW, openExam, openRx, p1, p1b, panel, rx, screenText, serve, settle, show, squeeze, twoLines, visit, ver, world,
  type Json, type Line, type World,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const typed = '架空の別の薬'
const MARK = '候補から選んでいません'
const RESTORE = '元の薬に戻す'
const LEFT = '処方に、候補から選んでいない薬の文字があります（保存されません。下書きの薬は、選んでいる薬のままです）。'
const LEAVE = '画面を移る前に確かめてください'
const fresh = (id: string, lines: Line[] = twoLines(), who = p1) => rx(who, id, { versions: [], draft: draft(1, { lines }) })

const boxes = (el: HTMLElement = panel()) => within(el).getAllByRole<HTMLInputElement>('combobox', { name: '薬' })
const cards = () => [...new Set(boxes().map((b) => b.closest('article') as HTMLElement))]
const toConfirm = (el: HTMLElement) => buttonIn(el, /^内容を確かめて(訂正を)?確定する$/)
const type = (box: HTMLElement, value: string) => fireEvent.change(box, { target: { value } })
const list = () => fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))

async function start(over: Partial<World>, who = p1) {
  const w = world(over)
  const calls = serve(w)
  show()
  await openRx(who)
  await within(panel()).findAllByRole('combobox', { name: '薬' })
  return { w, calls }
}

describe('#1475 打った文字・印・止めが、ほかの処方・ほかの患者に移らない', () => {
  it('同じ患者の処方が2つ：片方の薬の欄に打っても、もう片方の欄・理由・ボタンは変わらず、もう片方は自分の薬で確定できる', async () => {
    const { w, calls } = await start({ rxs: [fresh('rx-a'), fresh('rx-b', [line(1, 'ZX0020', drugZ)])] })
    const [a, b] = cards()
    await waitFor(() => expect(disabled(toConfirm(b))).toBe(false))
    type(boxes(a)[0], typed)
    expect(boxes().map((x) => x.value)).toEqual([typed, drugY, drugZ])
    expectIn(a, MARK)
    expect(disabled(toConfirm(a))).toBe(true)
    expectNotIn(b, MARK)
    expectNotIn(b, '薬の欄の文字は保存していません')
    expectIn(b, '確定できない理由：なし')
    fireEvent.click(toConfirm(b))
    const d = await screen.findByRole('dialog', { name: '処方を確定する' })
    expectIn(d, drugZ)
    fireEvent.click(buttonIn(d, '確定する'))
    await waitFor(() => expect(w.rxs[1].draft).toBeNull())
    await settle()
    expect(calls.filter(isFinalize).map((c) => c.path)).toEqual(['/api/prescriptions/rx-b/finalize'])
    // 確定の後の読み直しでも、もう片方に打った文字と止めは残る
    expect(boxes()[0].value).toBe(typed)
    expect(disabled(toConfirm(cards()[0]))).toBe(true)
  })

  it('同じ読みの別の患者を開く：先に知らせ、入力を捨てて移ると、次の患者の処方に文字・印・止めが出ず、その患者の薬で確定できる。戻っても、サーバーの薬だけが出る', async () => {
    const { w } = await start({ rxs: [fresh('rx-a'), fresh('rx-b', twoLines(), p1b)] })
    type(boxes()[0], typed)
    list()
    const leave = await screen.findByRole('dialog', { name: LEAVE })
    expectIn(leave, `${LEFT}離れると、入れた内容は失われます。`)
    fireEvent.click(buttonIn(leave, '入力を捨てて移る'))
    await screen.findByText(/時点の内容/)
    await openRx(p1b)
    await within(panel()).findAllByRole('combobox', { name: '薬' })
    expect(boxes().map((x) => x.value)).toEqual([drugX, drugY])
    expectNotIn(panel(), MARK)
    expect(screenText()).not.toContain(squeeze(typed))
    fireEvent.click(toConfirm(panel()))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '処方を確定する' }), '確定する'))
    await waitFor(() => expect(w.rxs[1].draft).toBeNull())
    await settle()
    expect(w.rxs[1].versions[0].lines.map((l) => l.drugName)).toEqual([drugX, drugY])
    await openRx(p1)
    await within(panel()).findAllByRole('combobox', { name: '薬' })
    expect(boxes().map((x) => x.value)).toEqual([drugX, drugY])
    expectNotIn(panel(), MARK)
    expect(disabled(toConfirm(panel()))).toBe(false)
  })
})

describe('#1475 選んでいない間は、量の形も変えられない', () => {
  it('［時点ごとに量を変える］は、打ち替えた行だけ押せない。元の薬に戻すと、量の形は打ち替える前のままで、また押せる', async () => {
    await start({ rxs: [fresh('rx-a')] })
    const checks = () => within(panel()).getAllByRole<HTMLInputElement>('checkbox', { name: '時点ごとに量を変える' })
    expect(checks().map((c) => [c.checked, c.disabled])).toEqual([[false, false], [false, false]])
    type(boxes()[0], typed)
    expect(checks().map((c) => [c.checked, c.disabled])).toEqual([[false, true], [false, false]])
    fireEvent.click(buttonIn(panel(), RESTORE))
    expect(checks().map((c) => [c.checked, c.disabled])).toEqual([[false, false], [false, false]])
  })
})

describe('#1475 打った文字だけが残っているときも、離れる前に知らせる（UI-3-8）', () => {
  it('ほかの欄は保存したうえで知らせ、保存の失敗とは書かない。残れば打った文字と印が残り、元の薬に戻すと、知らせずに移る', async () => {
    const { w, calls } = await start({ rxs: [fresh('rx-a')] })
    await expectNoAsk('打つ前')
    type(boxes()[0], typed)
    await expectAsks('薬の文字だけが残っている')
    fireEvent.change(within(panel()).getAllByRole('textbox', { name: '日数' })[0], { target: { value: '14' } })
    list()
    const leave = await screen.findByRole('dialog', { name: LEAVE })
    expectIn(leave, LEFT)
    expectNotIn(leave, '下書きとして保存できませんでした')
    expect(calls.filter(isSave)).toHaveLength(1)
    expect(w.rxs[0].draft!.lines.map((l) => [l.drugName, (l.duration as Json).value])).toEqual([[drugX, '14'], [drugY, '28']])
    fireEvent.click(buttonIn(leave, 'この画面に残る'))
    expect(boxes()[0].value).toBe(typed)
    expectIn(panel(), MARK)
    fireEvent.click(buttonIn(panel(), RESTORE))
    await expectNoAsk('元の薬に戻した後')
    list()
    await screen.findByText(/時点の内容/)
    noDialog()
  })

  it('［状態を戻す］：窓を開かず、候補から選ぶか元の薬に戻すよう案内する。元の薬に戻した後は窓が開く', async () => {
    const back = { to: 'accepted', operation: 'record.physician.write', blockedBy: null }
    await start({ visits: [visit(p1, { revert: back }), visit(p1b)], rxs: [fresh('rx-a')] })
    type(boxes()[0], typed)
    fireEvent.click(screen.getByRole('button', { name: '状態を戻す' }))
    await waitFor(() => expect(screenText()).toContain(squeeze(`${LEFT}状態を戻していません。候補から選ぶか元の薬に戻してから、もう一度［状態を戻す］を押してください。`)))
    noDialog()
    fireEvent.click(buttonIn(panel(), RESTORE))
    fireEvent.click(screen.getByRole('button', { name: '状態を戻す' }))
    await screen.findByRole('dialog')
  })
})

describe('#1475 保存・読み直しで、打った文字を黙って消さない', () => {
  it('保存の応答を待つ間に行を足して打つ：応答の後も、足した行・文字・印・止めが残る（足した行が抜けたまま確定しない）', async () => {
    const { w, calls } = await start({ rxs: [fresh('rx-a')], drugs: [masterDrug('ZX0020', drugZ)] })
    const slow = hold(isSave)
    w.hooks.push(slow)
    const days = within(panel()).getAllByRole('textbox', { name: '日数' })[0]
    fireEvent.change(days, { target: { value: '14' } })
    fireEvent.blur(days)
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(1))
    fireEvent.click(buttonIn(panel(), '薬を足す'))
    type(boxes()[2], '架空脂質')
    slow.release()
    await settle(80)
    expect(boxes().map((b) => b.value)).toEqual([drugX, drugY, '架空脂質'])
    expectIn(panel(), '確定できない理由：行3：薬を候補から選んでいません')
    expect(disabled(toConfirm(panel()))).toBe(true)
    // 保存できた値（日数）は、保存済みとして扱われている
    expect(disabled(buttonIn(panel(), '下書きを保存する'))).toBe(true)
  })

  it.each([
    ['破棄', (w: World): void => void (w.rxs[0].draft = null)],
    [
      '確定',
      (w: World): void => {
        w.rxs[0].versions.push(ver('rx-a', 1))
        w.rxs[0].draft = null
      },
    ],
  ] as const)('別の画面で%sされていた下書き：打った文字と印は、読むだけのカードに残り、［元の薬に戻す］は押せない。今の処方には出ない', async (_, elsewhere) => {
    const { w, calls } = await start({ rxs: [fresh('rx-a')] })
    type(boxes()[0], typed)
    elsewhere(w)
    fireEvent.change(within(panel()).getAllByRole('textbox', { name: '日数' })[0], { target: { value: '14' } })
    fireEvent.click(buttonIn(panel(), '下書きを保存する'))
    const closed = await within(panel()).findByRole('article', { name: 'もう保存できない下書き' })
    expect(boxes(closed).map((b) => b.value)).toEqual([typed, drugY])
    expectIn(closed, `候補から選んでいません。今の薬は「${drugX}」のままです。`)
    expect(disabled(buttonIn(closed, RESTORE))).toBe(true)
    expect(cards()).toEqual([closed])
    // もう保存できないので、離れる前の「残っている入力」には数えない（書いた量などと同じ。14.10）
    await expectNoAsk('もう保存できない下書き')
    await act(async () => fireEvent.click(buttonIn(closed, '書いた内容を閉じて読み直す')))
    await waitFor(() => expect(screenText()).not.toContain(squeeze(typed)))
    expect(calls.filter(isFinalize)).toEqual([])
  })

  it('打った文字だけが残っている間に、ほかの処方の確定で読み直しても、一覧から消えた下書きの文字を黙って消さない', async () => {
    const { w } = await start({ rxs: [fresh('rx-a'), fresh('rx-b', [line(1, 'ZX0020', drugZ)])] })
    const [a, b] = cards()
    type(boxes(a)[0], typed)
    w.rxs[0].draft = null // 別の画面で破棄された（この画面はまだ知らない）
    fireEvent.click(toConfirm(b))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '処方を確定する' }), '確定する'))
    const closed = await within(panel()).findByRole('article', { name: 'もう保存できない下書き' })
    expect(boxes(closed)[0].value).toBe(typed)
    expectIn(closed, MARK)
  })
})

describe('#1475 開いた受付を替えても、前の受付に打った文字が残らない', () => {
  it('同じ患者の本日の別の受付', async () => {
    const second = visit(p1, { encounterId: 'e-second', acceptedAt: '01:20' })
    const w = world({ visits: [visit(p1), second], rxs: [fresh('rx-a'), { ...fresh('rx-b'), encounterId: 'e-second' }] })
    serve(w)
    show()
    await openRx(p1, '09:55')
    await within(panel()).findAllByRole('combobox', { name: '薬' })
    type(boxes()[0], typed)
    list()
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: LEAVE }), '入力を捨てて移る'))
    await screen.findByText(/時点の内容/)
    await openExam(p1, '10:20')
    await within(panel()).findAllByRole('combobox', { name: '薬' })
    expect(boxes().map((x) => x.value)).toEqual([drugX, drugY])
    expectNotIn(panel(), MARK)
    await waitFor(() => expect(disabled(toConfirm(panel()))).toBe(false))
  })
})

it('#1475 候補の一覧は欄のすぐ下、印はその下（間に印を置くと、低い画面で候補が面の外へ出て、見ていない薬を Enter で選ぶ）', async () => {
  await start({ rxs: [fresh('rx-a')] })
  type(boxes()[0], drugY.slice(0, 2))
  const found = await screen.findByRole('listbox')
  expect(boxes()[0].nextElementSibling).toBe(found)
  expect(squeeze(found.nextElementSibling?.textContent ?? '')).toContain(MARK)
})
