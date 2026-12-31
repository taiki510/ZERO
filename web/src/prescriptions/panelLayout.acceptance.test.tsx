// #821 の (1)（リスクA）実装前の受入テスト：処方の面と、処方・検査に共通の操作の列の載せ替え。実装より先に、実装者とは別に qa が書いた。
// 正本は #821 の【画面の設計】（2026-12-30）の1・2・5・8節と、同じチケットの PR #1529 の申し送り。約束（患者・記録の同一性、状態の意味、確定）は変えない載せ替えなので、
//   (A) 並べ替えても、欄・印・誤りが、画面で隣にある薬のものであること（別の薬の量として保存しない）
//   (B) 下書き・確定・取消が札で見分けられ、確定できていない処方を「確定」と見せないこと
//   (C) 操作の列の部品と重さ、(D) 出ていないボタンを案内しない文、(E) 失敗したときに分からないことを隠さないこと
// を見る。大きさ・はみ出し・折れ・本物の Tab は jsdom では測れない：設計8節の通し試験（開発担当）と、web/e2e/prescription-dose-pairs.e2e.ts（時点と量の組）が受け持つ。
// 見せ方の細部（クラスの名前、行を1つの tr にするか）は決めない。1つの薬の範囲は「薬の欄から、次の薬の欄まで」で見分ける。架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { PrescriptionPanel } from './PrescriptionPanel'
import {
  buttonIn, cancellation, deferred, disabled, draft, drugX, drugY, drugZ, encounterJson, expectIn, expectNotIn, hold, isCreate, isFinalize, isRxList, isSave, isSources, json, line, listJson, lost, masterDrug, noButton, noDialog, NOW, openRx, p1, p1b, panel, problem, rx,
  screenText, seen, serve, settle, show, squeeze, textOf, ver, visit, world, YESTERDAY,
  type Call, type Json, type Rx, type Status, type World,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

// ---------- 画面の中を探す ----------

const SAVE = '下書きを保存する'
const CONFIRM = '内容を確かめて確定する'
const COPY = 'この処方を写す'
const press = (b: HTMLElement) => {
  b.focus()
  fireEvent.click(b)
}
const draftCard = () => within(panel()).getByRole('button', { name: CONFIRM }).closest('article') as HTMLElement
const drugBoxes = (c: HTMLElement) => within(c).getAllByRole<HTMLInputElement>('combobox', { name: '薬' })
const before = (a: Node, b: Node) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
type Role = 'textbox' | 'combobox' | 'checkbox' | 'button'
/** i 番目の薬の範囲（その薬の欄から、次の薬の欄まで）にある、その名前の欄。 */
function partsOf(c: HTMLElement, i: number, role: Role, name: string): HTMLElement[] {
  const boxes = drugBoxes(c)
  return within(c).queryAllByRole(role, { name }).filter((e) => (e === boxes[i] || before(boxes[i], e)) && (i + 1 >= boxes.length || before(e, boxes[i + 1])))
}
function part(c: HTMLElement, i: number, role: Role, name: string): HTMLInputElement {
  const found = partsOf(c, i, role, name)
  expect(found, `${i + 1}行目の薬の範囲に「${name}」が1つだけない`).toHaveLength(1)
  return found[0] as HTMLInputElement
}
/** i 番目の薬の範囲に出ている文字（印・誤り・1日量）。 */
function lineText(c: HTMLElement, i: number): string {
  const boxes = drugBoxes(c)
  const range = document.createRange()
  range.setStartAfter(boxes[i])
  if (i + 1 < boxes.length) range.setEndBefore(boxes[i + 1])
  else range.setEndAfter(part(c, i, 'button', '行を消す'))
  return squeeze(range.toString())
}
const change = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })

const mine = (lines = [line(1, 'ZX0001', drugX), line(2, 'ZX0014', drugY, '2')], over: Partial<Rx> = {}): Rx => rx(p1, 'rx-draft', { versions: [], draft: draft(1, { lines }), ...over })

describe('#821(1) HZ-104 欄と薬の組：並べ替えた後も、欄・印・誤りは、その薬のもの', () => {
  const plain: [Role, string][] = [['combobox', '薬'], ['combobox', '量の基準'], ['textbox', '量'], ['combobox', '単位'], ['combobox', '用法'], ['textbox', '日数'], ['textbox', '補足'], ['checkbox', '時点ごとに量を変える'], ['button', '行を消す']]
  const timed: [Role, string][] = [['combobox', '薬'], ['textbox', '朝の量'], ['textbox', '夕の量'], ['combobox', '単位'], ['combobox', '用法'], ['textbox', '日数'], ['textbox', '補足'], ['checkbox', '時点ごとに量を変える'], ['button', '行を消す']]

  it('欄は、薬ごとに、薬 → 基準・量・単位 → 用法 → 日数 → 補足 → 時点ごと → 行を消す の順に置く（時点ごとの量の行も。UI-7-2。Tab の実際の動きは通し試験）', async () => {
    serve(world({ rxs: [mine()] }))
    show()
    await openRx()
    const c = draftCard()
    fireEvent.click(part(c, 1, 'checkbox', '時点ごとに量を変える'))
    const wanted = [...plain.map(([r, n]) => part(c, 0, r, n)), ...timed.map(([r, n]) => part(c, 1, r, n))]
    const shown = Array.from(c.querySelectorAll<HTMLElement>('input, select, textarea, button')).filter((e) => wanted.includes(e as HTMLInputElement))
    const names = [...plain, ...timed].map(([, n]) => n)
    expect(shown.map((e) => names[wanted.indexOf(e as HTMLInputElement)])).toEqual(names)
    expect(shown).toEqual(wanted)
    expect(c.querySelectorAll('[tabindex]:not([tabindex="-1"]):not([tabindex="0"])')).toHaveLength(0)
  })

  it('表の意味を明示して残す：表・行・セル・列の見出しの role があり、1つの薬の薬・量・用法・日数は同じ行に、別の薬は別の行にある', async () => {
    serve(world({ rxs: [mine()] }))
    show()
    await openRx()
    const c = draftCard()
    const table = drugBoxes(c)[0].closest('[role="table"]')
    expect(table, '薬の表に role="table" がない（display: grid で役割が落ちる）').not.toBeNull()
    expect(Array.from(table!.querySelectorAll('[role="columnheader"]')).map((h) => textOf(h as HTMLElement))).toEqual(['行', '薬', '量', '用法', '日数'])
    const rows = [0, 1].map((i) => {
      const at = ([['combobox', '薬'], ['combobox', '量の基準'], ['textbox', '量'], ['combobox', '単位'], ['combobox', '用法'], ['textbox', '日数']] as [Role, string][]).map(([r, n]) => part(c, i, r, n))
      for (const e of at) expect(e.closest('[role="cell"], [role="rowheader"]'), 'セルの役割がない').not.toBeNull()
      const own = new Set(at.map((e) => e.closest('[role="row"]')))
      expect(own.size, '1つの薬の欄が、別々の行に分かれた').toBe(1)
      return [...own][0]
    })
    expect(rows[0]).not.toBeNull()
    expect(rows[0]).not.toBe(rows[1])
    for (const tr of table!.querySelectorAll('tr')) expect(tr.getAttribute('role')).toBe('row')
    for (const td of table!.querySelectorAll('td')) expect(td.getAttribute('role')).toMatch(/^(cell|rowheader)$/)
  })

  it.each([1, 2])('保存の誤り（400）・選び直しが要る印・保存した内容からの1日量は、%s行目の薬の範囲に出て、もう一方の薬には出ない', async (lineNo) => {
    const outdated = (n: number) => (n === lineNo ? { availability: 'drug-unavailable' } : {})
    const w = world({ rxs: [mine([line(1, 'ZX0001', drugX, '1', outdated(1)), line(2, 'ZX0014', drugY, '2', outdated(2))])] })
    serve(w)
    show()
    await openRx()
    const [at, other] = [lineNo - 1, 2 - lineNo]
    expect(lineText(draftCard(), 0)).toContain('1日量2錠')
    expect(lineText(draftCard(), 0)).not.toContain('1日量4錠')
    expect(lineText(draftCard(), 1)).toContain('1日量4錠')
    expect(lineText(draftCard(), at)).toContain('選び直しが要る：この薬は')
    expect(lineText(draftCard(), other)).not.toContain('選び直しが要る')
    w.hooks.push({ when: isSave, reply: () => json({ type: 'urn:zero:problem:invalid', status: 400, errors: [{ lineNo, field: 'dose.amount', code: 'not-a-number' }] }, 400) })
    change(part(draftCard(), at, 'textbox', '量'), '1..5')
    press(buttonIn(draftCard(), SAVE))
    await waitFor(() => expect(lineText(draftCard(), at)).toContain('数字で入れてください'))
    expect(lineText(draftCard(), other)).not.toContain('数字で入れてください')
    expect(part(draftCard(), at, 'textbox', '量').value).toBe('1..5')
    expect(w.rxs[0].draft!.lines.map((l) => (l.dose as Json).amount)).toEqual(['1', '2'])
  })

  // ---- 単位（製剤量か成分量か）と投与総量 ----

  type Unit = { code: string; label: string; substance: 'product' | 'ingredient'; decimals: number }
  const tablet: Unit = { code: 'tablet', label: '錠', substance: 'product', decimals: 1 }
  const mg: Unit = { code: 'mg', label: 'mg', substance: 'ingredient', decimals: 0 }
  const shot: Unit = { code: 'unit', label: '単位', substance: 'product', decimals: 0 }
  const kitOrBox = [{ code: 'kit', label: 'キット', decimals: 0 }, { code: 'box', label: '箱', decimals: 0 }]
  const [drugV, drugW] = ['架空インスリン注V', '架空持効薬注W']
  type Master = { code: string; name: string; units: Unit[]; totalUnits: typeof kitOrBox }
  const master: Master[] = [
    { code: 'ZX0001', name: drugX, units: [tablet, mg], totalUnits: [] }, { code: 'ZX0014', name: drugY, units: [tablet], totalUnits: [] }, { code: 'ZX0020', name: drugZ, units: [tablet, mg], totalUnits: [] },
    { code: 'ZX0031', name: '架空胃薬W錠 20', units: [tablet], totalUnits: [] }, { code: 'ZX0101', name: drugV, units: [shot], totalUnits: kitOrBox },
  ]
  const drugs = master.map((m) => ({ ...masterDrug(m.code, m.name), units: m.units, productUnit: m.units[0].code, route: m.totalUnits.length > 0 ? 'injection' : 'oral', totalRequired: m.totalUnits.length > 0, totalUnits: m.totalUnits }))
  const [TOTAL, TOTAL_UNIT] = ['投与総量（製剤量）', '投与総量の単位']
  /** i 番目の薬を、候補から選び直す（単位を選べるのは、マスタから選んだ薬だけ）。 */
  const choose = async (i: number, name: string) => {
    change(drugBoxes(draftCard())[i], name.slice(0, 5))
    fireEvent.click(await within(draftCard()).findByRole('option', { name: new RegExp(name.slice(0, 8)) }))
    await waitFor(() => expect(drugBoxes(draftCard())[i].value).toBe(name))
  }
  /** i 番目の薬の単位として見えている文字（「mg（成分量）」）。 */
  const unitShown = (i: number) => squeeze((part(draftCard(), i, 'combobox', '単位') as unknown as HTMLSelectElement).selectedOptions[0]?.textContent)
  /** i 番目の薬の範囲に見えている投与総量の [数, 単位]。欄がなければ空。 */
  const totalShown = (i: number) => [...partsOf(draftCard(), i, 'textbox', TOTAL), ...partsOf(draftCard(), i, 'combobox', TOTAL_UNIT)].map((e) => (e as HTMLInputElement).value)
  /** 保存して、送った行を返す。 */
  const saveLines = async (calls: Call[]): Promise<Json[]> => {
    const count = calls.filter(isSave).length
    press(buttonIn(draftCard(), SAVE))
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(count + 1))
    await seen('保存しました（')
    await settle()
    return calls.filter(isSave).at(-1)!.body.lines as Json[]
  }

  it.each([1, 2])('単位：%s行目の薬だけを「mg（成分量）」に変えると、その薬だけが成分量で見え、成分量で保存される。もう一方の行を消しても、残った薬の単位のまま', async (lineNo) => {
    const calls = serve(world({ rxs: [mine()], drugs }))
    show()
    await openRx()
    const names = [drugX, drugZ]
    const amounts = ['3', '4']
    for (const i of [0, 1]) {
      await choose(i, names[i])
      change(part(draftCard(), i, 'textbox', '量'), amounts[i])
    }
    expect([unitShown(0), unitShown(1)]).toEqual(['錠（製剤量）', '錠（製剤量）'])
    const [at, other] = [lineNo - 1, 2 - lineNo]
    change(part(draftCard(), at, 'combobox', '単位'), 'mg')
    const doseOf = (i: number) => ({ mode: 'uniform', per: 'once', amount: amounts[i], ...(i === at ? { unit: 'mg', substance: 'ingredient' } : { unit: 'tablet', substance: 'product' }) })
    const codes = ['ZX0001', 'ZX0020']
    expect([unitShown(at), unitShown(other)]).toEqual(['mg（成分量）', '錠（製剤量）'])
    expect((await saveLines(calls)).map((l) => [l.drugCode, l.dose])).toEqual([0, 1].map((i) => [codes[i], doseOf(i)]))
    expect([unitShown(at), unitShown(other)]).toEqual(['mg（成分量）', '錠（製剤量）'])

    fireEvent.click(part(draftCard(), other, 'button', '行を消す'))
    expect(drugBoxes(draftCard()).map((b) => b.value)).toEqual([names[at]])
    expect(unitShown(0)).toBe('mg（成分量）')
    expect((await saveLines(calls)).map((l) => [l.drugCode, l.dose])).toEqual([[codes[at], doseOf(at)]])
  })

  it('投与総量：要る薬の範囲にだけ数と単位の欄があり、入れたとおりにその行の total だけに付く。上の行を消しても、別の薬の投与総量にならない', async () => {
    const injection = (total: Json | null): Json => ({ dose: { mode: 'uniform', amount: '6', unit: 'unit', per: 'once', substance: 'product' }, unitLabel: '単位', total, totalRequired: true, totalUnits: kitOrBox })
    const calls = serve(world({ rxs: [mine([line(1, 'ZX0001', drugX), line(2, 'ZX0101', drugV, '6', injection(null)), line(3, 'ZX0102', drugW, '6', injection({ amount: '5', unit: 'box', unitLabel: '箱' }))])] }))
    show()
    await openRx()
    // 開いた時点：2行目は未入力、3行目は保存してある 5箱
    expect([0, 1, 2].map(totalShown)).toEqual([[], ['', 'kit'], ['5', 'box']])
    change(part(draftCard(), 1, 'textbox', TOTAL), '3')
    expect([0, 1, 2].map(totalShown)).toEqual([[], ['3', 'kit'], ['5', 'box']])
    const sent = async () => (await saveLines(calls)).map((l) => [l.drugCode, l.total])
    expect(await sent()).toEqual([['ZX0001', undefined], ['ZX0101', { amount: '3', unit: 'kit' }], ['ZX0102', { amount: '5', unit: 'box' }]])
    change(part(draftCard(), 2, 'textbox', TOTAL), '7')
    change(part(draftCard(), 2, 'combobox', TOTAL_UNIT), 'kit')
    change(part(draftCard(), 1, 'combobox', TOTAL_UNIT), 'box')
    expect([0, 1, 2].map(totalShown)).toEqual([[], ['3', 'box'], ['7', 'kit']])

    fireEvent.click(part(draftCard(), 0, 'button', '行を消す'))
    expect(drugBoxes(draftCard()).map((b) => b.value)).toEqual([drugV, drugW])
    expect([0, 1].map(totalShown)).toEqual([['3', 'box'], ['7', 'kit']])
    expect(await sent()).toEqual([['ZX0101', { amount: '3', unit: 'box' }], ['ZX0102', { amount: '7', unit: 'kit' }]])
    fireEvent.click(part(draftCard(), 0, 'button', '行を消す'))
    expect(drugBoxes(draftCard()).map((b) => b.value)).toEqual([drugW])
    expect(totalShown(0)).toEqual(['7', 'kit'])
    expect(await sent()).toEqual([['ZX0102', { amount: '7', unit: 'kit' }]])
  })

  // ---- 操作の順番を乱数で入れ替える（docs/process/design-and-verification.md 3.5） ----

  /** units・totalUnits は、その行で選べる単位（開いた時点の行は、保存してある「錠」だけ）。 */
  type Row = Master & { unit: string; total: string; totalUnit: string; per: 'once' | 'daily'; amount: string; timedMode: boolean; timed: { morning: string; evening: string }; usage: boolean; days: string; note: string }
  const kinds = ['amount', 'per', 'timing', 'timed', 'days', 'note', 'usage', 'unit', 'total', 'drug', 'add', 'remove', 'save'] as const
  type Kind = (typeof kinds)[number]
  const random = (seed: number) => {
    let s = seed
    return (n: number) => {
      s = (s + 0x6d2b79f5) | 0
      let t = Math.imul(s ^ (s >>> 15), 1 | s)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return Math.floor((((t ^ (t >>> 14)) >>> 0) / 4294967296) * n)
    }
  }
  /** その行として保存されるべき本文。 */
  const bodyOf = (r: Row, i: number): Json => {
    const doses = (['morning', 'evening'] as const).filter((t) => r.timed[t] !== '').map((t) => ({ timing: t, amount: r.timed[t] }))
    const { code: unit, substance } = r.units.find((u) => u.code === r.unit)!
    const dose = r.timedMode ? (doses.length === 0 ? null : { mode: 'per_timing', unit, substance, doses }) : r.amount === '' ? null : { mode: 'uniform', amount: r.amount, unit, per: r.per, substance }
    return {
      lineNo: i + 1, drugReleaseId: 'r-1', drugCode: r.code, note: r.note, ...(dose === null ? {} : { dose }),
      ...(r.usage && r.days !== '' ? { usageReleaseId: 'u-1', usageCode: 'ZU0102', duration: { kind: 'days', value: r.days } } : {}),
      ...(r.total !== '' ? { total: { amount: r.total, unit: r.totalUnit } } : {}),
    }
  }
  const expectShown = (rows: Row[], when: string) => {
    const c = draftCard()
    expect(drugBoxes(c).map((b) => b.value), when).toEqual(rows.map((r) => r.name))
    rows.forEach((r, i) => {
      const value = (role: Role, name: string) => part(c, i, role, name).value
      const shown = {
        usage: value('combobox', '用法'), days: value('textbox', '日数'), note: value('textbox', '補足'), timedMode: part(c, i, 'checkbox', '時点ごとに量を変える').checked, unit: unitShown(i), total: totalShown(i),
        dose: !r.timedMode ? [value('combobox', '量の基準'), value('textbox', '量')] : r.usage ? [value('textbox', '朝の量'), value('textbox', '夕の量')] : [],
      }
      const u = r.units.find((x) => x.code === r.unit)!
      expect(shown, `${when}：${i + 1}行目`).toEqual({
        usage: r.usage ? 'ZU0102' : '', days: r.days, note: r.note, timedMode: r.timedMode,
        unit: `${u.label}（${u.substance === 'product' ? '製剤量' : '成分量'}）`, total: r.totalUnits.length > 0 ? [r.total, r.totalUnit] : [],
        dose: !r.timedMode ? [r.per, r.amount] : r.usage ? [r.timed.morning, r.timed.evening] : [],
      })
    })
  }

  it.each([821, 1529, 20261231])('どの順番で直しても、見えている薬・量・単位・投与総量・用法・日数・補足の組のまま、開いている患者の下書きに保存する（種 %s）', async (seed) => {
    const pick = random(seed)
    const w = world({ rxs: [mine()], drugs })
    const calls = serve(w)
    show()
    await openRx()
    const emptied = (m: Master) => ({ ...m, unit: m.units[0].code, total: '', totalUnit: m.totalUnits[0]?.code ?? '', per: 'once' as const, amount: '', timed: { morning: '', evening: '' } })
    const row = (m: Master, over: Partial<Row> = {}): Row => ({ ...emptied(m), timedMode: false, usage: false, days: '', note: '', ...over })
    const rows: Row[] = [row(master[0], { units: [tablet], amount: '1', usage: true, days: '28' }), row(master[1], { amount: '2', usage: true, days: '28' })]
    const done = new Map<Kind, number>(kinds.map((k) => [k, 0]))
    const log: string[] = []
    let n = 0
    const next = () => String(++n) // 欄ごとに違う値（別の行の値と取り違えたら分かる）

    const swap = async (i: number, m: Master) => {
      await choose(i, m.name)
      rows[i] = { ...rows[i], ...emptied(m) }
    }
    const run = async (k: Kind, at?: number): Promise<boolean> => {
      const able = rows.flatMap((x, j) => ((k === 'unit' ? x.units.length > 1 : k === 'total' ? x.totalUnits.length > 0 : k === 'timing' ? x.timedMode && x.usage : k === 'amount' || k === 'per' ? !x.timedMode : true) ? [j] : []))
      if (at === undefined && able.length === 0) return false
      const i = at ?? able[pick(able.length)]
      const r = rows[i]
      const c = draftCard()
      log.push(`${k}(${i + 1})`)
      if (k === 'amount') change(part(c, i, 'textbox', '量'), (r.amount = next()))
      else if (k === 'per') change(part(c, i, 'combobox', '量の基準'), (r.per = r.per === 'once' ? 'daily' : 'once'))
      else if (k === 'timing') {
        const t = pick(2) === 0 ? 'morning' : 'evening'
        change(part(c, i, 'textbox', t === 'morning' ? '朝の量' : '夕の量'), (r.timed[t] = next()))
      } else if (k === 'timed') {
        fireEvent.click(part(c, i, 'checkbox', '時点ごとに量を変える'))
        r.timedMode = !r.timedMode
      } else if (k === 'days') change(part(c, i, 'textbox', '日数'), (r.days = next()))
      else if (k === 'note') change(part(c, i, 'textbox', '補足'), (r.note = `架空の補足${next()}`))
      else if (k === 'usage') {
        change(part(c, i, 'combobox', '用法'), r.usage ? '' : 'ZU0102')
        r.usage = !r.usage
      } else if (k === 'unit') change(part(c, i, 'combobox', '単位'), (r.unit = r.units.find((u) => u.code !== r.unit)!.code))
      else if (k === 'total') {
        change(part(c, i, 'textbox', TOTAL), (r.total = next()))
        change(part(c, i, 'combobox', TOTAL_UNIT), (r.totalUnit = r.totalUnits[pick(r.totalUnits.length)].code))
      } else if (k === 'drug') await swap(i, master[pick(master.length)])
      else if (k === 'add') {
        if (rows.length >= 4) return false
        fireEvent.click(buttonIn(c, '薬を足す'))
        const m = master[pick(master.length)]
        rows.push(row(m))
        await swap(rows.length - 1, m)
      } else if (k === 'remove') {
        if (rows.length <= 1) return false
        fireEvent.click(part(c, i, 'button', '行を消す'))
        rows.splice(i, 1)
      } else {
        const b = buttonIn(c, SAVE)
        if (disabled(b)) return false
        press(b)
        await waitFor(() => expect(textOf(draftCard())).toContain('保存しました（'))
        const last = calls.filter(isSave).at(-1)!
        expect(last.path).toBe('/api/prescriptions/rx-draft/draft')
        expect(last.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-p-1' })
        expect(last.body.lines, `送った本文が、見えている組と違う（種 ${seed}：${log.join(' ')}）`).toEqual(rows.map(bodyOf))
      }
      return true
    }
    const step = async (k: Kind, at?: number) => {
      if (await run(k, at)) done.set(k, done.get(k)! + 1)
      expectShown(rows, `種 ${seed}：${log.join(' ')}`)
    }
    // 種で並べた操作の列（6つごとに保存する）
    for (let i = 1; i <= 48; i++) await step(i % 6 === 0 ? 'save' : kinds[pick(kinds.length)])
    // 乱数で出にくい操作も、1行目で1回は行う：時点ごとの量を入れて保存し、ふつうの量に戻して保存する
    await step('note', 0)
    if (!rows[0].usage) await step('usage', 0)
    if (!rows[0].timedMode) await step('timed', 0)
    await step('timing', 0)
    await step('save')
    await step('timed', 0)
    for (const k of ['amount', 'per', 'days', 'drug', 'usage', 'add', 'remove', 'note', 'save'] as const) await step(k, k === 'add' || k === 'save' ? undefined : 0)
    // 単位と投与総量は、最後の行で1回は行う：単位を選べる薬、投与総量の要る薬に替えて、それぞれ保存する
    if (rows.length === 1) await step('add')
    for (const [m, k] of [[master[2], 'unit'], [master[4], 'total']] as const) {
      const i = rows.length - 1
      await swap(i, m)
      if (rows[i].timedMode) await step('timed', i)
      await step('amount', i)
      await step(k, i)
      await step('save')
    }
    for (const [k, count] of done) expect(count, `操作 ${k} が一度も行われていない（種 ${seed}：${log.join(' ')}）`).toBeGreaterThan(0)
    expect(calls.filter(isSave).every((c) => c.path === '/api/prescriptions/rx-draft/draft' && c.body.patientId === 'p-1')).toBe(true)
    expect(calls.filter(isFinalize)).toEqual([])
  })
})

// ---------- 状態 ----------

/** その薬のカードの、状態の札の種類（下書き draft・確定 confirmed・取消 voided）。 */
const cardOf = (drug: string) => within(panel()).getAllByRole('article').find((a) => textOf(a).includes(squeeze(drug)) || within(a).queryAllByDisplayValue(drug).length > 0)!
const states = (c: HTMLElement) => Array.from(c.querySelectorAll<HTMLElement>('[data-state]')).map((e) => [e.dataset.state, textOf(e)])
const kindsOf = (c: HTMLElement) => states(c).map(([k]) => k)

describe('#821(1) HZ-139 状態の札：下書き・確定・取消を取り違えない', () => {
  it('新しい処方の下書きは札「下書き」、確定した処方・取消した処方は別の札で、下書きの札はほかのカードに出ない。最後に保存した時刻も残る', async () => {
    serve(world({ rxs: [
      rx(p1, 'rx-fin', { versions: [ver('rx-fin', 1, { lines: [line(1, 'ZX0014', drugY)] })] }),
      mine([line(1, 'ZX0001', drugX)]),
      rx(p1, 'rx-void', { versions: [ver('rx-void', 1, { lines: [line(1, 'ZX0020', drugZ)] })], cancellation: cancellation() }),
    ] }))
    show()
    await openRx()
    expect(states(cardOf(drugX))).toEqual([['draft', '下書き']])
    expectIn(cardOf(drugX), '最後に保存 10:43')
    expect(kindsOf(cardOf(drugY))).toEqual(['confirmed'])
    expect(kindsOf(cardOf(drugZ))).toEqual(['voided'])
    expect(panel().querySelectorAll('[data-state="draft"]')).toHaveLength(1)
  })

  it('下書き → 確かめの窓 → 確定：窓を開くだけでは「下書き」のままで何も送らない。続けて2度押しても、窓は1つ、確定は1回で、その後だけ「確定」になる', async () => {
    const w = world({ rxs: [mine()] })
    const calls = serve(w)
    show()
    await openRx()
    const b = buttonIn(draftCard(), CONFIRM)
    press(b)
    fireEvent.click(b)
    const d = await screen.findByRole('dialog', { name: '処方を確定する' })
    await settle()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    for (const t of [p1.name, '0000101', '1958/03/14', drugX, drugY]) expectIn(d, t)
    expect(calls.filter(isFinalize)).toEqual([])
    expect(kindsOf(cardOf(drugX))).toEqual(['draft'])
    const send = buttonIn(d, '確定する')
    fireEvent.click(send)
    fireEvent.click(send)
    await waitFor(noDialog)
    await waitFor(() => expect(kindsOf(cardOf(drugX))).toEqual(['confirmed']))
    await settle()
    expect(calls.filter(isFinalize)).toHaveLength(1)
    expect(calls.filter(isFinalize)[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-p-1', versionNumber: 1 })
    expect(panel().querySelectorAll('[data-state="draft"]')).toHaveLength(0)
    expect(w.rxs[0].versions).toHaveLength(1)
  })

  it.each<[string, () => Response, boolean]>([
    ['応答が届かない', lost, true],
    ['503', () => problem(503, 'commit-outcome-unknown'), true],
    ['権限がない（403）', () => problem(403, 'forbidden'), false],
    ['別の画面で保存されていた（409）', () => problem(409, 'draft-revision-conflict', { lastDraftedAt: '2026-12-23T01:44:00Z' }), false],
    ['受付が取り消されていた（409）', () => problem(409, 'encounter-cancelled'), false],
    ['患者・受付が合わない（409）', () => problem(409, 'prescription-context-mismatch'), false],
  ])('確定が終わらなかった（%s）：カードは札「下書き」のまま残り、「確定」の札を出さず、続けて確定へ進めない', async (_, reply, unknown) => {
    const w = world({ rxs: [mine()] })
    const calls = serve(w)
    show()
    await openRx()
    press(buttonIn(draftCard(), CONFIRM))
    const d = await screen.findByRole('dialog', { name: '処方を確定する' })
    w.hooks.push({ when: isFinalize, reply })
    fireEvent.click(buttonIn(d, '確定する'))
    if (unknown) {
      await seen('確定できたかどうか確かめられませんでした')
      fireEvent.click(buttonIn(screen.getByRole('dialog'), 'やめる'))
    }
    await waitFor(noDialog)
    await settle()
    expect(states(cardOf(drugX))).toEqual([['draft', '下書き']])
    expect(panel().querySelectorAll('[data-state="confirmed"]')).toHaveLength(0)
    expect(screenText()).not.toContain('処方を確定しました')
    // 権限の断りの後だけは、押し直せてもよい（サーバーがまた断る）
    if (!_.includes('403')) expect(disabled(buttonIn(cardOf(drugX), CONFIRM))).toBe(true)
    expect(calls.filter(isFinalize)).toHaveLength(1)
    expect(w.rxs[0].versions).toHaveLength(0)
  })
})

// ---------- 操作の列 ----------

const variant = (b: HTMLElement) => b.getAttribute('data-variant')

describe('#821(1) 操作の列（VD-5-1・VD-5-14）', () => {
  it('処方の下書き：保存は通常、確定は重い操作。処方の面のボタンはどれも共通部品で、塗り（primary）はない（写した下書き・写す元の一覧を出した状態）', async () => {
    serve(world({
      visits: [visit(p1), visit(p1, { encounterId: 'e-old', serviceDate: YESTERDAY, status: 'settled' })],
      rxs: [rx(p1, 'rx-old', { encounterId: 'e-old' }), mine(undefined, { copiedFrom: 'rx-old-v1' })],
    }))
    show()
    await openRx()
    press(buttonIn(panel(), '前回の処方を写す'))
    await waitFor(() => buttonIn(panel(), COPY))
    expect(variant(buttonIn(draftCard(), CONFIRM))).toBe('heavy')
    expect(variant(buttonIn(draftCard(), SAVE))).toBe('normal')
    expect(variant(buttonIn(draftCard(), '下書きを破棄する'))).not.toBeNull()
    const buttons = within(panel()).getAllByRole('button')
    expect(buttons.length).toBeGreaterThanOrEqual(10)
    expect(buttons.filter((b) => variant(b) === null).map((b) => b.textContent), '共通部品でないボタン').toEqual([])
    expect(buttons.filter((b) => variant(b) === 'primary').map((b) => b.textContent)).toEqual([])
  })

  it('検査の指示の下書き：保存は通常、確定は重い操作で、破棄も共通部品。押すと確かめの窓が開き、それだけでは確定しない', async () => {
    const w = world({ rxs: [] })
    const item = { itemNo: 1, releaseId: 'rel-1', code: 'ZL0001', name: '架空検査ア', source: null, version: null, specimen: 'blood', availability: 'ok' }
    always(w, (c) => c.method === 'GET' && c.path === '/api/encounters/e-p-1/lab-orders', () => json({
      encounterId: 'e-p-1', patientId: 'p-1', finalized: [], cancelled: [], otherDrafts: [], due: [],
      myDrafts: [{ labOrderId: 'lab-1', versionNumber: 1, revision: 1, lastDraftedAt: NOW.toISOString(), complete: true, timing: 'same_day', scheduledOn: null, destination: 'outside', items: [item] }],
    }))
    const calls = serve(w)
    show()
    await openRx()
    fireEvent.click(screen.getByRole('tab', { name: /^検査/ }))
    const pane = screen.getByRole('tabpanel', { name: /^検査/ })
    const confirm = await within(pane).findByRole('button', { name: CONFIRM })
    expect(variant(confirm)).toBe('heavy')
    expect(variant(buttonIn(pane, SAVE))).toBe('normal')
    expect(variant(buttonIn(pane, '下書きを破棄する'))).not.toBeNull()
    press(confirm)
    expectIn(await screen.findByRole('dialog', { name: '検査の指示を確定する' }), '架空検査ア')
    expect(calls.filter((c) => c.method === 'POST' && c.path.startsWith('/api/lab-orders/'))).toEqual([])
  })

  it('保存を待つ間に続けて押しても、保存は1回だけ送り、終わったら「保存しました」と時刻を出す', async () => {
    const w = world({ rxs: [mine()] })
    const calls = serve(w)
    show()
    await openRx()
    const h = hold(isSave)
    w.hooks.push(h)
    change(part(draftCard(), 1, 'textbox', '日数'), '14')
    press(buttonIn(draftCard(), SAVE))
    await seen('保存しています…')
    fireEvent.click(buttonIn(draftCard(), SAVE))
    h.release()
    await seen('保存しました（10:45）')
    await settle()
    expect(calls.filter(isSave)).toHaveLength(1)
  })
})

// ---------- 文言 ----------

describe('#821(1) 出ていないボタンを案内しない（画面の設計5節）', () => {
  const only = (status: Status, rxs: Rx[] = []) => {
    const v = visit(p1, { status })
    const calls = serve(world({ visits: [v], rxs }))
    const view = render(
      <PrescriptionPanel encounterId="e-p-1" patient={p1 as never} encounter={encounterJson(v) as never} allergyText="アレルギー：未確認" onRereadAllergy={() => undefined} onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />,
    )
    return { calls, root: view.container }
  }
  const [NEW, SOURCES] = ['新しい処方を書く', '前回の処方を写す']

  it.each<[Status, string]>([['accepted', '受付済み'], ['pre_examined', '予診済み']])('診察を始める前（%s）：受付の状態の名前と、記録の［診察を始める］を案内し、処方は作れない', async (status, label) => {
    const { calls, root } = only(status)
    const b = await screen.findByRole('button', { name: NEW })
    expectIn(root, `まだ診察を始めていません（${label}）。記録の［診察を始める］を押すと、処方を書けます。`)
    expect(disabled(b)).toBe(true)
    fireEvent.click(b)
    await settle()
    expect(calls.filter(isCreate())).toEqual([])
  })

  it.each<Status>(['examination_finished', 'awaiting_billing', 'settled'])('記録の確定の後（%s）で処方が0件：「この受付の処方はありません。」とだけ書き、出ていない2つのボタンを案内しない', async (status) => {
    const { root } = only(status)
    await waitFor(() => expectIn(root, '記録を確定した後の受付には処方を足せません'))
    expectIn(root, 'この受付の処方はありません。')
    for (const name of [NEW, SOURCES]) {
      noButton(root, name)
      expectNotIn(root, `［${name}］`)
    }
  })

  it('記録の確定の後でも、取消した処方だけがあるときは「この受付の処方はありません」と言わず、取消した件数を出す', async () => {
    const { root } = only('examination_finished', [rx(p1, 'rx-void', { cancellation: cancellation() })])
    await waitFor(() => expectIn(root, '今の処方はありません（取消した処方が 1件あります）。'))
    expectNotIn(root, 'この受付の処方はありません。')
  })

  it('診察中で処方が0件：案内する2つのボタンが、どちらも押せる形で出ている', async () => {
    const { root } = only('in_examination')
    await waitFor(() => expectIn(root, `［${SOURCES}］か［${NEW}］で始めます`))
    for (const name of [NEW, SOURCES]) expect(disabled(buttonIn(root, name))).toBe(false)
  })
})

// ---------- PR #1529 の申し送り ----------

/** 当てはまる要求に、いつも同じ答えを返す。 */
function always(w: World, when: (c: Call) => boolean, reply: () => Response) {
  const hook: World['hooks'][number] = { when, reply: () => { w.hooks.push(hook); return reply() } }
  w.hooks.push(hook)
}
const copyButton = (drug: string) => buttonIn(within(panel()).getAllByRole('row').find((r) => textOf(r).includes(squeeze(drug)) && within(r).queryByRole('button', { name: COPY }) !== null)!, COPY)
/** 前の日の受診に、写す元の処方（X錠とY錠）がある。 */
const copyScene = (rxs: Rx[] = [], over: Partial<World> = {}): World =>
  world({ visits: [visit(p1), visit(p1, { encounterId: 'e-old', serviceDate: YESTERDAY, status: 'settled' }), visit(p1b)], rxs: [rx(p1, 'rx-old', { encounterId: 'e-old' }), ...rxs], ...over })
async function openCopy() {
  await openRx()
  press(buttonIn(panel(), '前回の処方を写す'))
  await waitFor(() => copyButton(drugX))
}
const UNREAD = '読み込めませんでした'
const MADE = '処方は作れています'

describe('#821(1) PR #1529 の申し送り：作れたと分かった後に一覧を読めない（HZ-104・HZ-006）', () => {
  /** 作れたが一覧を読めない所まで進め、読めなかったことが分かり、2件目を作れないことを確かめる。 */
  const expectUnread = (calls: Call[]) => {
    expectIn(panel(), MADE)
    expectIn(panel(), UNREAD)
    for (const name of ['新しい処方を書く', COPY]) for (const b of within(panel()).queryAllByRole('button', { name })) expect(disabled(b)).toBe(true)
    expect(calls.filter(isCreate(p1))).toHaveLength(1)
  }

  it.each<[string, (w: World) => Response]>([
    ['500', () => json({ title: 'x', status: 500 }, 500)],
    ['通信の失敗', lost],
    ['別の患者の一覧', (w) => json({ ...listJson(w, 'e-p-1'), patientId: 'p-2', finalized: [{ ...(listJson(w, 'e-old').finalized as Json[])[0], lines: [line(1, 'ZX0099', '別人の架空薬')] }] })],
  ])('一覧の読み直しが%s：作れていることに加え、処方を読み込めなかったことが面に出る。［読み直す］がまた失敗しても消えず、読めたら消えて下書きが1件開く', async (_, bad) => {
    const w = copyScene()
    const calls = serve(w)
    show()
    await openCopy()
    w.hooks.push({ when: isRxList(p1), reply: () => bad(w) })
    press(copyButton(drugX))
    await seen(MADE)
    await settle()
    expectUnread(calls)
    w.hooks.push({ when: isRxList(p1), reply: () => bad(w) })
    press(buttonIn(panel(), '読み直す'))
    await settle(80)
    expectUnread(calls)
    expect(screenText()).not.toContain('別人の架空薬')
    press(buttonIn(panel(), '読み直す'))
    await waitFor(() => expect(within(panel()).getAllByRole('button', { name: CONFIRM })).toHaveLength(1))
    await settle()
    expectNotIn(panel(), UNREAD)
    expectNotIn(panel(), MADE)
    expect(w.rxs.filter((r) => r.draft !== null)).toHaveLength(1)
  })

  it('前からある下書きの保存の失敗が先に出ていても、処方を読み込めなかったことが面に出る', async () => {
    const w = copyScene([rx(p1, 'rx-before', { versions: [], draft: draft(1, { lines: [line(1, 'ZX0020', drugZ)] }) })])
    const calls = serve(w)
    show()
    await openCopy()
    const [save, list] = [deferred(), deferred()]
    w.hooks.push({ when: isSave, reply: () => save.gate.then(() => problem(500, 'x')) }, { when: isRxList(p1), reply: () => list.gate.then(lost) })
    change(part(draftCard(), 0, 'textbox', '日数'), '14')
    press(buttonIn(draftCard(), SAVE))
    press(copyButton(drugX))
    await waitFor(() => expect(w.rxs.filter((r) => r.made !== undefined)).toHaveLength(1))
    save.release()
    await seen('保存できませんでした')
    list.release()
    await seen(MADE)
    await settle()
    expectUnread(calls)
  })
})

describe('#821(1) PR #1529 の申し送り：保存できた後に、前の失敗の理由を残さない（UI-4-7）', () => {
  const LEFT = '保存できなかった入力があるため、状態を戻していません。'
  async function failRevert() {
    const w = world({ visits: [visit(p1, { revert: { to: 'accepted', operation: 'record.physician.write', blockedBy: null } })], rxs: [mine()] })
    serve(w)
    show()
    await openRx()
    w.hooks.push({ when: isSave, reply: () => problem(500, 'x') })
    change(part(draftCard(), 0, 'textbox', '日数'), '14')
    fireEvent.click(screen.getByRole('button', { name: '状態を戻す' }))
    await seen(LEFT)
    noDialog()
    return w
  }

  it('処方の下書きの保存だけが失敗して［状態を戻す］が止まった：処方を保存できたら、その理由が消える', async () => {
    await failRevert()
    press(buttonIn(draftCard(), SAVE))
    await seen('保存しました（')
    await waitFor(() => expect(screenText()).not.toContain(squeeze(LEFT)))
    expect(screenText()).not.toContain('状態を戻していません')
  })

  it('もう一度保存しても失敗したら、その理由は残る（保存できていないのに消さない）', async () => {
    const w = await failRevert()
    const h = vi.fn(() => problem(500, 'x'))
    w.hooks.push({ when: isSave, reply: h })
    press(buttonIn(draftCard(), SAVE))
    await waitFor(() => expect(h).toHaveBeenCalledTimes(1))
    await settle()
    expect(screenText()).toContain(squeeze(LEFT))
    expect(part(draftCard(), 0, 'textbox', '日数').value).toBe('14')
  })
})

describe('#821(1) PR #1529 の申し送り：確定の窓で、分からないことを「なし」と見せない（HZ-115・HZ-140）', () => {
  // 窓の文は設計にない。言い切り（「なし」）を出さず、処方を確かめられていないことが窓の中で読めればよい。
  const NONE = 'この受付の処方：なし'
  const UNSURE = /処方[^。]*(確かめられ|確かめてい|分かって|分かりません|読み込め|読めま)/
  /** 記録の下書きが1つあり、記録の［内容を確かめて確定する］で窓を開く。 */
  function withRecord(w: World): World {
    always(w, (c) => c.method === 'GET' && c.path === '/api/encounters/e-p-1/records', () => json({
      encounterId: 'e-p-1', patientId: 'p-1', finalizedVersions: [], otherDrafts: [],
      myDrafts: [{ recordId: 'rec-1', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: '2026-12-23T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-23T01:30:00Z', subjective: '架空の訴え', objective: '', assessment: '', plan: '', quotations: [], baseVersionId: null, correctionReason: null, rewriteOf: null }],
    }))
    return w
  }
  async function openRecordConfirm(): Promise<HTMLElement> {
    const b = screen.getAllByRole('button', { name: CONFIRM }).find((x) => !panel().contains(x))!
    await waitFor(() => expect(disabled(b)).toBe(false))
    press(b)
    return screen.findByRole('dialog', { name: '記録を確定する' })
  }

  it.each<[string, Rx[]]>([
    ['ほかの処方は0件', []],
    ['ほかに確定した処方が1件。「確定 1 件」とだけ書かない', [rx(p1, 'rx-fin', { versions: [ver('rx-fin', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })]],
  ])('記録の確定の窓：処方を作れたか分からない間は「なし」と言わず、確かめられていない処方があると書く（%s）', async (_, others) => {
    const w = withRecord(copyScene(others))
    serve(w)
    show()
    await openCopy()
    w.hooks.push({ when: isCreate(p1), reply: lost })
    press(copyButton(drugX))
    await seen('処方を作れたか確かめられませんでした')
    await settle()
    const d = await openRecordConfirm()
    expect(textOf(d)).not.toContain(NONE)
    expect(textOf(d)).toMatch(UNSURE)
  })

  it('記録の確定の窓：処方の一覧を読めないときは、処方の行を黙って消さず、確かめられなかったと書く', async () => {
    const w = withRecord(world({ rxs: [] }))
    always(w, isRxList(p1), () => json({ title: 'x', status: 500 }, 500))
    serve(w)
    show()
    await openRx()
    const d = await openRecordConfirm()
    expect(textOf(d)).not.toContain(NONE)
    expect(textOf(d)).toMatch(UNSURE)
  })

  it('記録の確定の窓：処方がないと読めているときだけ「なし」と書く', async () => {
    serve(withRecord(world({ rxs: [] })))
    show()
    await openRx()
    const d = await openRecordConfirm()
    expect(textOf(d)).toContain(NONE)
    expect(textOf(d)).not.toMatch(UNSURE)
  })

  const GONE = /写した元[^。]*(ありません|訂正|取消)/
  /** 写した応答が失われ、その間に元が訂正された。できていた下書きが開く所まで進める。 */
  async function openStale(w: World) {
    w.hooks.push({ when: isCreate(p1), reply: (go) => { go(); w.rxs[0].versions.push(ver('rx-old', 2)); return lost() } })
    press(copyButton(drugX))
    await seen('写した下書きを開きました')
  }

  it.each([['窓を開く前に分かった', false], ['窓を開いた後に分かった', true]])('処方の確定の窓：写した元が今の一覧にない（%s）ことを、窓の中でも読める', async (_, late) => {
    const w = copyScene()
    serve(w)
    show()
    await openCopy()
    const h = hold(isSources)
    if (late) w.hooks.push(h)
    await openStale(w)
    if (!late) await seen('写した元の処方は')
    press(buttonIn(draftCard(), CONFIRM))
    const d = await screen.findByRole('dialog', { name: '処方を確定する' })
    if (late) {
      expect(textOf(d)).not.toMatch(GONE)
      h.release()
    }
    await waitFor(() => expect(textOf(d)).toMatch(GONE))
    for (const t of [drugX, drugY]) expectIn(d, t)
  })

  it('処方の確定の窓：写した元が今もあるときは、その注意を出さない', async () => {
    serve(copyScene())
    show()
    await openCopy()
    press(copyButton(drugX))
    await waitFor(() => draftCard())
    await settle()
    press(buttonIn(draftCard(), CONFIRM))
    const d = await screen.findByRole('dialog', { name: '処方を確定する' })
    await settle()
    expect(textOf(d)).not.toMatch(GONE)
  })
})
