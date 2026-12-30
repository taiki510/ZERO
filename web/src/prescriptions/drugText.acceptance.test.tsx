// #1475（リスクA）の受入テスト（実装前。テスト担当）：処方の薬の欄に、候補から選んでいない文字が残っている間は確定へ進めない。
// もとにしたもの：チケットの受入条件、コメントの【画面の設計】1節・3節・4節、PM の追記（今の文字で探した候補だけを出し、選べる）。
// 守りたいこと：欄に見えている薬・確定の窓に出る薬・確定された薬が、いつも同じ（取り違えの防止）。加えて、元の薬に別の薬の量が付かない。
// 確かめていないこと（画面の設計 4節の表で開発担当の受け持ち）：離れる前の知らせ、［元の薬に戻す］の2度押し、大きさと重なり。
// 病名の欄は diseases/nameText.acceptance.test.tsx、本物のブラウザの1本は web/e2e/prescription-mixups.e2e.ts。架空の患者・職員・薬だけを使う。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, disabled, draft, drugX, drugY, drugZ, expectIn, expectNotIn, hold, isFinalize, isSave, json, latest, line, masterDrug, noButton, noDialog, NOW, openRx, p1, panel, problem, rx, serve, settle, show, squeeze, textOf, twoLines, ver, world,
  type Call, type Json, type Line, type Rx, type World,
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

const drugW = '架空眠剤W錠 2'
const codes: Record<string, string> = { [drugX]: 'ZX0001', [drugY]: 'ZX0014', [drugZ]: 'ZX0020', [drugW]: 'ZX0031' }
/** どの薬の候補も出ない文字と、1つの薬だけが候補に出る文字。 */
const noHit = '架空の別の薬'
const onlyZ = '架空脂質'
const onlyW = '架空眠剤'
const isSearch = (c: Call) => c.path === '/api/order-masters/drugs'

// ---- 場面：新しい処方・写した処方・訂正の下書き（どれも2行。1行目は薬X、2行目は薬Y。そのまま確定できる） ----

type Scene = { readonly name: string; readonly title: string; readonly send: string; readonly rxs: (lines: Line[]) => Rx[] }
const target = 'rx-1'
const fresh: Scene = { name: '新しい処方', title: '処方を確定する', send: '確定する', rxs: (lines) => [rx(p1, target, { versions: [], draft: draft(1, { lines }) })] }
const copied: Scene = {
  name: '写した処方', title: '処方を確定する', send: '確定する',
  rxs: (lines) => [rx(p1, 'rx-0', { versions: [ver('rx-0', 1)] }), rx(p1, target, { versions: [], draft: draft(1, { lines }), copiedFrom: 'rx-0-v1' })],
}
const corrected: Scene = { name: '訂正の下書き', title: '処方の訂正を確定する', send: '訂正を確定する', rxs: (lines) => [rx(p1, target, { draft: draft(2, { lines }) })] }
const scenes = [fresh, copied, corrected]

async function start(scene: Scene, lines: Line[] = twoLines()): Promise<{ w: World; calls: Call[]; mine: () => Rx }> {
  const w = world({ rxs: scene.rxs(lines), drugs: Object.entries(codes).map(([name, code]) => masterDrug(code, name)) })
  const calls = serve(w)
  show()
  await openRx()
  await within(panel()).findAllByRole('combobox', { name: '薬' })
  await waitFor(() => expect(disabled(toConfirm())).toBe(false)) // 打ち替える前は確定へ進める（止まる理由がほかにない）
  return { w, calls, mine: () => w.rxs.find((r) => r.id === target)! }
}

// ---- 画面の中を探す ----

const boxes = () => within(panel()).getAllByRole<HTMLInputElement>('combobox', { name: '薬' })
const box = (row = 1) => boxes()[row - 1]
const cardEl = () => box().closest('article') as HTMLElement
const cell = (row = 1) => box(row).closest('td') as HTMLElement
const toConfirm = () => buttonIn(panel(), /^内容を確かめて(訂正を)?確定する$/)
const amount = (row = 1) => within(cardEl()).getAllByRole<HTMLInputElement>('textbox', { name: '量' })[row - 1]
const days = (row = 1) => within(cardEl()).getAllByRole<HTMLInputElement>('textbox', { name: '日数' })[row - 1]
const option = (name: string, row = 1) => within(cell(row)).queryByRole('option', { name: new RegExp(name) })
const type = (text: string, row = 1) => fireEvent.change(box(row), { target: { value: text } })
const pause = (ms: number) => act(async () => void (await new Promise((r) => setTimeout(r, ms))))
type Field = HTMLInputElement | HTMLSelectElement
const locked = (el: Field) => el.disabled || ('readOnly' in el && el.readOnly)
/** 本物のブラウザと同じく、書けない欄では何も起きない。 */
const write = (el: Field, value: string) => {
  if (!locked(el)) fireEvent.change(el, { target: { value } })
}

async function choose(name: string, text: string, how: 'Enter で選ぶ' | '押す', row = 1) {
  type(text, row)
  await waitFor(() => expect(option(name, row)).not.toBeNull())
  if (how === '押す') fireEvent.click(option(name, row)!)
  else fireEvent.keyDown(box(row), { key: 'Enter' })
}

const reasonOf = (row: number) => `行${row}：薬を候補から選んでいません`
const keeps = (name: string) => `候補から選んでいません。今の薬は「${name}」のままです。`
const RESTORE = '元の薬に戻す'
const ERASE = '打った文字を消す'

/** 確定へ進めない：ボタンが押せず、押しても窓が開かず、確定の要求が出ない。理由の先頭に、その行が出る。 */
async function expectStopped(calls: Call[], row = 1) {
  expect(disabled(toConfirm()), '確定へ進むボタンが押せる').toBe(true)
  expectIn(cardEl(), `確定できない理由：${reasonOf(row)}`)
  fireEvent.click(toConfirm())
  await settle()
  noDialog()
  expect(calls.filter(isFinalize)).toEqual([])
}
/** 選んでいない文字の印と理由が、1つもない。 */
function expectClear() {
  expectNotIn(cardEl(), '候補から選んでいません')
  expectNotIn(cardEl(), '薬の欄が空です')
  expectNotIn(cardEl(), '薬の欄の文字は保存していません')
  noButton(cardEl(), RESTORE)
  noButton(cardEl(), ERASE)
}

async function openWindow(scene: Scene): Promise<HTMLElement> {
  await waitFor(() => expect(disabled(toConfirm())).toBe(false))
  fireEvent.click(toConfirm())
  return screen.findByRole('dialog', { name: scene.title })
}
/** 確定の窓の「確定する内容」の表の薬の名前（行の順）。 */
function drugsIn(d: HTMLElement): string[] {
  const table = within(d).getAllByRole('table').find((t) => within(t).queryByRole('columnheader', { name: '投与総量' }) !== null)!
  return within(table).getAllByRole('row').map((r) => [...r.children].map((c) => c.textContent ?? '')).filter((c) => /^\d+$/.test(c[0])).map((c) => c[1].replace(/（[^（]*）\s*$/, '').trim())
}
/** 窓を開いて確定し、欄・窓・確定された処方の薬が、すべて names であることを照らす。 */
async function finalizeAs(scene: Scene, s: { calls: Call[]; mine: () => Rx }, names: string[]): Promise<Line[]> {
  const d = await openWindow(scene)
  expect(drugsIn(d)).toEqual(names)
  expect(boxes().map((b) => b.value.trim())).toEqual(names)
  fireEvent.click(buttonIn(d, scene.send))
  await waitFor(() => expect(s.mine().draft).toBeNull())
  await settle()
  expect(s.calls.filter(isFinalize)).toHaveLength(1)
  expect(latest(s.mine()).lines.map((l) => [l.drugCode, l.drugName])).toEqual(names.map((n) => [codes[n], n]))
  return latest(s.mine()).lines
}
const doseOf = (l: Line) => (l.dose as { amount: string }).amount

describe.each(scenes)('#1475 受入条件1（$name）：薬の欄に、選んでいない文字がある間は確定へ進めない', (scene) => {
  it('保存済みの行で打ち替えて欄を離れる：打った文字を残したまま、印・理由・［元の薬に戻す］が出て、確定の窓が開かない', async () => {
    const { calls, mine } = await start(scene)
    type(noHit)
    // 離れるのを待たない（打ち始めた時点から止める）
    expect(disabled(toConfirm()), '打った直後に確定へ進める').toBe(true)
    expectIn(cell(), keeps(drugX))
    fireEvent.blur(box())
    await settle()
    expect(box().value, '打った文字が消えた').toBe(noHit)
    expectIn(cell(), keeps(drugX))
    buttonIn(cell(), RESTORE)
    noButton(cell(), ERASE)
    expectIn(cardEl(), '行1の薬の欄の文字は保存していません')
    // 印の文は欄に結び付き、1文字ごとに読み上げさせない
    const described = (box().getAttribute('aria-describedby') ?? '').split(/\s+/).map((id) => squeeze(document.getElementById(id)?.textContent)).join('')
    expect(described).toContain(squeeze(keeps(drugX)))
    expect(within(cell()).queryAllByRole('alert')).toEqual([])
    await expectStopped(calls)
    expect(mine().draft!.lines[0].drugName).toBe(drugX)
  })

  it('保存していない変更があるときも、確定へ進めない（理由は「保存すると出ます」の前に出る）', async () => {
    const { calls } = await start(scene)
    fireEvent.change(days(), { target: { value: '14' } })
    expect(disabled(toConfirm())).toBe(false)
    type(noHit)
    expectIn(cardEl(), `確定できない理由：${reasonOf(1)}／保存すると出ます`)
    await expectStopped(calls)
  })

  it('文字を全部消したときも、確定へ進めない（「薬の欄が空です」と今の薬を出す）', async () => {
    const { calls } = await start(scene)
    type('')
    expectIn(cell(), `薬の欄が空です。今の薬は「${drugX}」のままです。`)
    buttonIn(cell(), RESTORE)
    fireEvent.blur(box())
    await expectStopped(calls)
    expect(box().value).toBe('')
  })

  it.each(['Enter で選ぶ', '押す'] as const)('候補を%sと印と理由が消えて量が空になり、量を入れると確定へ進める。欄・窓・確定された薬が、選んだ薬で同じ', async (how) => {
    const s = await start(scene)
    type(noHit)
    await expectStopped(s.calls)
    await choose(drugZ, onlyZ, how)
    expect(box().value).toBe(drugZ)
    expectClear()
    expect(amount().value, '前の薬の量が残った').toBe('')
    fireEvent.change(amount(), { target: { value: '3' } })
    const lines = await finalizeAs(scene, s, [drugZ, drugY])
    expect(lines.map(doseOf)).toEqual(['3', '1'])
  })
})

describe('#1475 受入条件1：止まる行の数え方', () => {
  it('2行で打ち替えると両方の行が理由に出て、片方を元に戻しただけでは確定へ進めない', async () => {
    const s = await start(fresh)
    type(noHit, 2)
    expectIn(cell(2), keeps(drugY))
    await expectStopped(s.calls, 2)
    type(onlyZ, 1)
    expectIn(cardEl(), `確定できない理由：${reasonOf(1)}／${reasonOf(2)}`)
    fireEvent.click(buttonIn(cell(1), RESTORE))
    await expectStopped(s.calls, 2)
    expectNotIn(cardEl(), reasonOf(1))
    fireEvent.click(buttonIn(cell(2), RESTORE))
    await finalizeAs(fresh, s, [drugX, drugY])
  })

  it('足した行に薬の名前を打っただけのときも止める（その行が抜けたまま確定しない）。［打った文字を消す］と、空の行は今までどおり止めない', async () => {
    const s = await start(fresh)
    fireEvent.click(buttonIn(cardEl(), '薬を足す'))
    expect(boxes()).toHaveLength(3)
    expectClear() // 欄も空の行は、当たらない
    type(noHit, 3)
    expectIn(cell(3), '候補から選んでいません。この行の薬はまだ空です。')
    noButton(cell(3), RESTORE)
    await expectStopped(s.calls, 3)
    fireEvent.click(buttonIn(cell(3), ERASE))
    expect(box(3).value).toBe('')
    expect(document.activeElement).toBe(box(3))
    expectClear()
    const d = await openWindow(fresh)
    expect(drugsIn(d)).toEqual([drugX, drugY])
  })

  it('打ち替えた行の上の行を消すと、印と理由は打ち替えた行に付いたまま動く。打ち替えた行を消すと止めなくなる', async () => {
    const s = await start(fresh)
    type(noHit, 2)
    fireEvent.click(within(cardEl()).getAllByRole('button', { name: '行を消す' })[0])
    expect(boxes().map((b) => b.value)).toEqual([noHit])
    expectIn(cell(1), keeps(drugY))
    await expectStopped(s.calls, 1)
    fireEvent.click(buttonIn(cardEl(), '薬を足す'))
    await choose(drugW, onlyW, '押す', 2)
    fireEvent.change(amount(2), { target: { value: '1' } })
    await expectStopped(s.calls, 1)
    fireEvent.click(within(cardEl()).getAllByRole('button', { name: '行を消す' })[0])
    expectClear()
    await finalizeAs(fresh, s, [drugW])
  })
})

describe('#1475 元の薬に戻す（薬・量・単位が打ち替える前と同じで、また確定へ進める）', () => {
  const ways: [string, () => void][] = [
    ['［元の薬に戻す］を押す', () => fireEvent.click(buttonIn(cell(), RESTORE))],
    ['Esc を押す', () => fireEvent.keyDown(box(), { key: 'Escape' })],
    ['元の薬の名前を打ち直す（前後の空白だけの違いは同じ）', () => type(` ${drugX}　`)],
  ]
  it.each(ways)('%s', async (_, back) => {
    const s = await start(corrected)
    box().focus()
    type(onlyZ)
    await waitFor(() => expect(option(drugZ)).not.toBeNull())
    await expectStopped(s.calls)
    back()
    expect(box().value.trim()).toBe(drugX)
    expectClear()
    expect(amount().value).toBe('1')
    expect(document.activeElement, 'フォーカスが薬の欄にない').toBe(box())
    const lines = await finalizeAs(corrected, s, [drugX, drugY])
    expect(lines.map((l) => l.dose)).toEqual(twoLines().map((l) => l.dose))
    expect(s.calls.filter(isSave), '戻しただけなのに保存した').toEqual([])
  })

  it.each(ways.slice(0, 2))('%s：候補を待つ間に戻した後、遅れて届いた候補は出さず、Enter でも薬が替わらない', async (_, back) => {
    const { w, calls } = await start(fresh)
    const late = hold(isSearch)
    w.hooks.push(late)
    type(onlyZ)
    await waitFor(() => expect(calls.filter(isSearch)).toHaveLength(1))
    back()
    late.release()
    await pause(300)
    expect(within(cell()).queryAllByRole('option')).toEqual([])
    fireEvent.keyDown(box(), { key: 'Enter' })
    expect(box().value).toBe(drugX)
    expect(amount().value).toBe('1')
    expectClear()
  })

  it('日本語の変換の途中：打っている間も止まり、変換の Enter では選ばず、変換の Esc では戻さない。↑↓でも選ばない。変換を終えた Enter で選べる', async () => {
    const { calls } = await start(fresh)
    fireEvent.compositionStart(box())
    type(onlyZ)
    expectIn(cell(), keeps(drugX))
    await waitFor(() => expect(option(drugZ)).not.toBeNull())
    fireEvent.keyDown(box(), { key: 'Enter', isComposing: true })
    fireEvent.keyDown(box(), { key: 'Escape', isComposing: true })
    fireEvent.compositionEnd(box())
    fireEvent.keyDown(box(), { key: 'ArrowDown' })
    fireEvent.keyDown(box(), { key: 'ArrowUp' })
    expect(box().value).toBe(onlyZ)
    expectIn(cell(), keeps(drugX))
    await expectStopped(calls)
    fireEvent.keyDown(box(), { key: 'Enter' })
    expect(box().value).toBe(drugZ)
    expectClear()
  })
})

describe('#1475 選んでいない間は、その行の量を読むだけにする（元の薬に、打った薬の量を付けない）', () => {
  const dose = { mode: 'per_timing', unit: 'tablet', substance: 'product', doses: [{ timing: 'morning', amount: '1' }, { timing: 'evening', amount: '2' }] }
  const total = { total: { amount: '5', unit: 'tablet', unitLabel: '錠' }, totalRequired: true, totalUnits: [{ code: 'tablet', label: '錠', decimals: 0 }, { code: 'box', label: '箱', decimals: 0 }] }
  it.each([
    ['量・量の基準・単位', {}, ['量', '量の基準', '単位']],
    ['時点ごとの量', { dose }, ['朝の量', '夕の量', '単位']],
    ['投与総量とその単位', total, ['投与総量（製剤量）', '投与総量の単位']],
  ] as [string, Json, string[]][])('%s：打ち替えている間は書けず、［元の薬に戻す］の後は打ち替える前と同じで、また書ける', async (_, over, names) => {
    await start(fresh, [line(1, 'ZX0001', drugX, '1', over), line(2, 'ZX0014', drugY)])
    const fields = () => names.map((n) => within(cardEl()).getAllByLabelText<Field>(n)[0])
    const before = fields().map((f) => f.value)
    expect(fields().map(locked)).toEqual(names.map(() => false))
    type(noHit)
    expect(fields().map(locked), `書けないはずの欄：${names.join('・')}`).toEqual(names.map(() => true))
    for (const f of fields()) write(f, f instanceof HTMLSelectElement ? [...f.options].map((o) => o.value).find((v) => v !== f.value) ?? f.value : '9')
    // ほかの行の量は、今までどおり書ける
    const other = within(cardEl()).getAllByRole<HTMLInputElement>('textbox', { name: '量' })
    expect(locked(other[other.length - 1])).toBe(false)
    fireEvent.click(buttonIn(cell(), RESTORE))
    expect(fields().map((f) => f.value)).toEqual(before)
    expect(fields().map(locked)).toEqual(names.map(() => false))
  })
})

describe('#1475 保存は止めない。保存しても、打った文字と印は消えず、サーバーの薬は選んでいる薬のまま', () => {
  it('打ち替えたまま日数・補足を書いて保存する：薬Xの行として保存され、保存の後も確定へ進めない', async () => {
    const { calls, mine } = await start(corrected)
    type(noHit)
    expect(locked(days())).toBe(false)
    fireEvent.change(days(), { target: { value: '14' } })
    fireEvent.click(buttonIn(cardEl(), '下書きを保存する'))
    await waitFor(() => expect(mine().draft!.revision).toBe(3))
    await settle()
    expect((calls.find(isSave)!.body.lines as Json[]).map((l) => [l.drugCode, (l.duration as Json).value])).toEqual([['ZX0001', '14'], ['ZX0014', '28']])
    expect(JSON.stringify(calls.find(isSave)!.body), '打っただけの文字を送った').not.toContain(noHit)
    expect(box().value).toBe(noHit)
    expectIn(cell(), keeps(drugX))
    expectIn(cardEl(), '行1の薬の欄の文字は保存していません')
    await expectStopped(calls)
  })

  it.each([
    ['', '2', []],
    ['（全角の量を半角に直した応答）', '２', [{ lineNo: 1, amount: '2', duration: null, total: null }]],
  ] as [string, string, Json[]][])('保存の応答を待つ間に打ち替える：応答%sが届いても、打った文字・印・理由が消えない', async (_, typedAmount, normalized) => {
    const { w, calls } = await start(fresh)
    let release: () => void = () => undefined
    const gate = new Promise<void>((r) => (release = r))
    w.hooks.push({
      when: isSave,
      reply: async (go) => {
        const body = (await go().json()) as Json
        await gate
        return json({ ...body, normalized })
      },
    })
    fireEvent.change(amount(), { target: { value: typedAmount } })
    fireEvent.blur(amount())
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(1))
    type(noHit)
    release()
    await settle(80)
    expect(box().value).toBe(noHit)
    expectIn(cell(), keeps(drugX))
    await expectStopped(calls)
    fireEvent.click(buttonIn(cell(), RESTORE))
    expect([box().value, amount().value.normalize('NFKC')]).toEqual([drugX, '2'])
  })

  it('打ち替えている間に、別の画面で保存されていた（409）：文字と印は残り、戻すボタンは押せない。［保存されている内容に切り替える］で文字も消え、欄はサーバーの薬になる', async () => {
    const { mine, calls } = await start(fresh)
    const d = mine().draft!
    d.revision += 1
    d.lines = [line(1, 'ZX0031', drugW, '4'), line(2, 'ZX0014', drugY)]
    type(noHit)
    fireEvent.change(days(), { target: { value: '14' } })
    fireEvent.click(buttonIn(cardEl(), '下書きを保存する'))
    const swap = await within(panel()).findByRole('button', { name: '保存されている内容に切り替える' })
    expect(box().value).toBe(noHit)
    expectIn(cell(), keeps(drugX))
    expect(disabled(buttonIn(cell(), RESTORE))).toBe(true)
    fireEvent.click(swap)
    await waitFor(() => expect(boxes().map((b) => b.value)).toEqual([drugW, drugY]))
    expectClear()
    expect(calls.filter(isFinalize)).toEqual([])
  })
})

describe('#1475 PM の追記：今の文字で探した候補だけを出し、選べる', () => {
  const press = (how: 'Enter' | '押す') => {
    const old = option(drugZ)
    if (how === 'Enter') fireEvent.keyDown(box(), { key: 'Enter' })
    else if (old !== null && old.getAttribute('aria-disabled') !== 'true') fireEvent.click(old)
  }
  const both = ['Enter', '押す'] as const
  const times = [
    ['打ち直した直後', onlyW],
    ['打ち直した文字の応答を待つ間', onlyW],
    ['探せない短さ（1文字）に縮めた後', '架'],
    ['全部消した後', ''],
  ] as const
  it.each(times.flatMap(([when, text]) => both.map((how) => [when, how, text] as const)))('%s に%s：前の文字の候補（薬Z）は出ておらず、選ばれない。確定へも進めない', async (when, how, text) => {
    const { w, calls, mine } = await start(fresh)
    type(onlyZ)
    await waitFor(() => expect(option(drugZ)).not.toBeNull())
    const slow = hold(isSearch)
    w.hooks.push(slow)
    type(text)
    if (when !== '打ち直した直後') await pause(300)
    if (when === '打ち直した文字の応答を待つ間') expect(calls.filter(isSearch)).toHaveLength(2)
    press(how)
    expect(box().value, '前の文字の候補が選ばれた').toBe(text)
    expect(option(drugZ), '前の文字の候補が残っている').toBeNull()
    expect(amount().value).toBe('1')
    await expectStopped(calls)
    expect(mine().draft!.lines[0].drugName).toBe(drugX)
    if (text !== onlyW) return
    slow.release()
    await waitFor(() => expect(option(drugW)).not.toBeNull())
    expect(option(drugZ)).toBeNull()
    fireEvent.keyDown(box(), { key: 'Enter' })
    expect(box().value).toBe(drugW)
  })

  it('探すのに失敗したら「薬を探せませんでした」と出し、「該当する薬はありません」とも、前の候補も出さない。打ち直すと選べる', async () => {
    const { w, calls } = await start(fresh)
    type(onlyZ)
    await waitFor(() => expect(option(drugZ)).not.toBeNull())
    w.hooks.push({ when: isSearch, reply: () => problem(500, 'x') })
    type(onlyW)
    await waitFor(() => expectIn(cell(), '薬を探せませんでした。もう一度打ち直してください'))
    expectNotIn(cell(), '該当する薬はありません')
    expect(option(drugZ)).toBeNull()
    fireEvent.keyDown(box(), { key: 'Enter' })
    expect(box().value).toBe(onlyW)
    await expectStopped(calls)
    type(noHit)
    await waitFor(() => expectIn(cell(), '該当する薬はありません'))
    expectNotIn(cell(), '薬を探せませんでした')
    await choose(drugZ, onlyZ, 'Enter で選ぶ')
    expect(box().value).toBe(drugZ)
  })
})

describe('#1475 操作の順番を変えても、欄・確定の窓・確定された薬が同じ（design-and-verification.md 3.5）', () => {
  /** 固定した種の乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  const kinds = ['打つ', '選ぶ', '戻す', 'Esc', '量', '量', '日数を保存', '確定へ進む', '確定へ進む'] as const

  it.each([14751, 14753, 14754])('種 %i：打つ・選ぶ・戻す・量・保存・確定へ進むを混ぜても、選んでいない文字がある間は窓が開かず、開いた窓の薬は欄と同じ', async (seed) => {
    const s = await start(fresh)
    const next = random(seed)
    const of = <T,>(list: readonly T[]) => list[Math.floor(next() * list.length)]
    const model = [{ drug: drugX, text: drugX, amount: '1' }, { drug: drugY, text: drugY, amount: '1' }]
    const loose = () => model.some((m) => m.text.trim() !== m.drug)
    const log: string[] = []
    const done = new Set<string>()
    const check = () => {
      const at = `種 ${seed}：${log.join(' → ')}`
      expect(boxes().map((b) => b.value.trim()), at).toEqual(model.map((m) => m.text.trim())) // 前後の空白だけの違いは同じ
      expect([1, 2].map((r) => amount(r).value), at).toEqual(model.map((m) => m.amount))
      if (loose()) expect(disabled(toConfirm()), at).toBe(true)
      else if (model.every((m) => m.amount !== '')) expect(disabled(toConfirm()), at).toBe(false)
    }
    for (let i = 0; i < 50; i++) {
      const kind = of(kinds)
      const row = of([1, 2])
      const m = model[row - 1]
      log.push(`${kind}${row}`)
      if (kind === '打つ') {
        m.text = of([noHit, onlyZ, '架空', '', `${m.drug} `].filter((t) => t !== m.text))
        type(m.text, row)
      } else if (kind === '選ぶ') {
        const [name, text] = of([[drugX, '架空血糖'], [drugY, '架空降圧'], [drugZ, onlyZ], [drugW, onlyW]].filter(([, t]) => t !== m.text))
        await choose(name, text, of(['Enter で選ぶ', '押す'] as const), row)
        Object.assign(m, { drug: name, text: name, amount: '' })
      } else if (kind === '戻す') {
        // 打ち替えた行があれば、その行を戻す
        const at = model.findIndex((x) => x.text.trim() !== x.drug)
        if (at < 0) continue
        fireEvent.click(buttonIn(cell(at + 1), RESTORE))
        model[at].text = model[at].drug
      } else if (kind === 'Esc') {
        fireEvent.keyDown(box(row), { key: 'Escape' })
        m.text = m.drug
      } else if (kind === '量') {
        const value = of(['1', '2', '3'])
        if (m.text.trim() === m.drug) m.amount = value
        write(amount(row), value)
      } else if (kind === '日数を保存') {
        fireEvent.change(days(row), { target: { value: of(['7', '14', '28']) } })
        fireEvent.blur(days(row))
        await settle()
        expect(s.mine().draft!.lines.map((l) => l.drugName), log.join(' → ')).toEqual(model.map((x) => x.drug))
      } else if (loose()) {
        await expectStopped(s.calls, model[0].text.trim() !== model[0].drug ? 1 : 2)
        done.add('止まる')
        continue
      } else if (model.every((x) => x.amount !== '')) {
        const d = await openWindow(fresh)
        expect(drugsIn(d), log.join(' → ')).toEqual(model.map((x) => x.drug))
        fireEvent.click(buttonIn(d, 'やめる'))
        noDialog()
      } else continue
      done.add(kind)
      check()
    }
    // どの操作も1回は成り立った（選ばれない・飛ばされただけで通ったことにしない）
    expect([...done].sort()).toEqual([...new Set(kinds), '止まる'].sort())
    for (const [i, m] of model.entries()) {
      fireEvent.keyDown(box(i + 1), { key: 'Escape' })
      if (m.amount === '') m.amount = '2'
      write(amount(i + 1), m.amount)
    }
    const lines = await finalizeAs(fresh, s, model.map((m) => m.drug))
    expect(lines.map(doseOf)).toEqual(model.map((m) => m.amount))
    expect(textOf(panel())).not.toContain('候補から選んでいません')
  })
})
