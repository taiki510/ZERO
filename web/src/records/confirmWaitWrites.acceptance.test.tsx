// #1460（リスクA）の受入テスト（実装前。テスト担当）の受入条件2：確定へ進む準備（保存と読み直し）を待つ間に書いた変更が知らせなく消えることが、
// 検査の指示と同じ準備を持つ画面（処方・栄養指導の依頼）で起きない（ui-guidelines.md UI-5-10 の(3)）。検査の指示の細かい場面は labOrders/labConfirmWait.acceptance.test.tsx。
// 書く操作は、本物のブラウザと同じく「書けない欄では何も起きない」ように作る。場面と偽のサーバーは confirmOverlapKit.test.tsx。架空の患者・職員・薬だけを使う。
// ほかの画面（診察の記録・追記・文書・栄養指導の記録）は、既にある試験が同じことを確かめている（PR の本文に一覧）。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { expectNeverStacked, expectOnly, startWatching, stopWatching } from '../shell/windowWatch.test'
import { button, json, noDialog, press, settle } from './addendumTestkit.test'
import { all, kinds, open, openTab, pane, toConfirm, waiting, type Order } from './confirmOverlapKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

beforeEach(startWatching)
afterEach(() => {
  stopWatching()
  cleanup()
  vi.unstubAllGlobals()
})

type Box = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement
const blocked = (el: Box) => el.matches(':disabled') || ('readOnly' in el && el.readOnly && !el.matches('[type="radio"], [type="checkbox"]'))
/** 今の面で書ける欄（選択・入力）。 */
const writable = () => [...pane().querySelectorAll<Box>('input, select, textarea')].filter((el) => !blocked(el))

/** 待つ間に、準備の前に書いたものと違う値へ直す。書けない欄では何も起きない。 */
const rewrite: Record<Order['name'], () => void> = {
  処方: () => {
    const el = within(pane()).getByRole<HTMLSelectElement>('combobox', { name: '院外・院内' })
    if (!blocked(el)) fireEvent.change(el, { target: { value: 'outside' } })
  },
  検査の指示: () => {
    const el = within(pane()).getByRole<HTMLInputElement>('radio', { name: /^次回の受診時/ })
    if (!blocked(el)) fireEvent.click(el)
  },
  栄養指導の依頼: () => {
    const el = within(pane()).getByLabelText<HTMLTextAreaElement>(/依頼の目的/)
    if (!blocked(el)) fireEvent.change(el, { target: { value: '待つ間に直した目的' } })
  },
}

describe.each(all)('#1460 $name の確定へ進む準備を待つ間（受入条件1・2。UI-5-10 の(3)）', (o) => {
  it.each([
    ['保存', 'save'],
    ['保存の後の読み直し', 'list'],
  ] as const)('%sを待つ間は、面の欄をどれも書けない。窓に出た中身・欄の値が同じで、その版が確定される。窓を閉じると、また書ける', async (_, stage) => {
    const { server, release } = await waiting(o, stage, false)
    expect(writable().map((el) => el.outerHTML), '待つ間に書ける欄').toEqual([])
    rewrite[o.name]()
    await settle()
    expect(o.value(), '待つ間に直した値が欄に出た').toBe(o.after)
    await release()
    const first = expectOnly(o.title)
    expect(first.textContent).toContain(o.shows)
    expect(o.value()).toBe(o.after)
    await press(button(first, 'やめる'))
    noDialog()
    expect(writable().length, '窓を閉じた後に書ける欄').toBeGreaterThan(0)
    expect(o.value()).toBe(o.after)
    await press(toConfirm())
    await press(button(expectOnly(o.title), '確定する'))
    expect(server.posts(/\/finalize$/).map((c) => [c.url, c.body.patientId, c.body.encounterId, c.body.expectedRevision])).toEqual([[o.finalize, 'p-1', 'e-1', 2]])
    expectNeverStacked()
  })
})

describe('#1460 処方の確定へ進む準備を待つ間に、出したままの薬の候補を押す（受入条件2）', () => {
  const before = '架空脂質薬Z錠 10'
  const other = '架空の別の薬Y錠 5'
  const drug = () => within(pane()).getByRole<HTMLInputElement>('combobox', { name: '薬' })
  const candidate = () => within(pane()).queryByRole('option', { name: new RegExp(other) })

  it.each([
    ['押す', 'save'],
    ['押す', 'list'],
    ['Enter で選ぶ', 'save'],
    ['Enter で選ぶ', 'list'],
    ['確定へ進んだ後に届いてから押す', 'list'],
  ] as const)('候補を%s（%s を待つ間）：別の薬に替わらない。欄に出ている薬と確定の窓に出る薬が同じで、その窓の版が確定される', async (how, stage) => {
    const o = kinds.rx
    const s = await open()
    const answer = s.server.intercept!
    s.server.intercept = (c) =>
      c.url.startsWith('/api/order-masters/drugs?')
        ? json({ items: [{ releaseId: 'r-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZX0099', name: other, productUnit: 'tablet', strength: null, route: 'oral', units: [{ code: 'tablet', label: '錠', substance: 'product', decimals: 1 }], totalRequired: false, totalUnits: [] }] })
        : answer(c)
    await openTab(o.tab)
    o.write()
    expect(drug().value).toContain(before)
    // 選んでいる薬と同じ名前を打って候補を出す。違う文字のままだと、待つ前に止まるため（#1475。止まることは prescriptions/drugText.acceptance.test.tsx）
    fireEvent.change(drug(), { target: { value: '架空脂質' } })
    fireEvent.change(drug(), { target: { value: before } })
    // 打ってから候補を頼むまで 200ms 空く
    if (how !== '確定へ進んだ後に届いてから押す') await waitFor(() => expect(candidate()).not.toBeNull())
    const release = s.hold(stage === 'save' ? o.save : o.list)
    await press(toConfirm())
    noDialog()
    await act(async () => void (await new Promise((r) => setTimeout(r, 300))))
    const shown = candidate()
    if (how === 'Enter で選ぶ') fireEvent.keyDown(drug(), { key: 'Enter' })
    else if (shown !== null && shown.getAttribute('aria-disabled') !== 'true') fireEvent.click(shown)
    await settle()
    await release()
    const d = expectOnly(o.title)
    expect(d.textContent).toContain(before)
    expect(d.textContent).not.toContain(other)
    expect(drug().value, '確定の窓と違う薬が、欄に出ている').not.toContain(other)
    await press(button(d, '確定する'))
    expect(s.server.posts(/\/finalize$/).map((c) => [c.url, c.body.expectedRevision])).toEqual([[o.finalize, 2]])
    await act(async () => undefined)
    expect(screen.queryByText(new RegExp(other))).toBeNull()
  })
})
