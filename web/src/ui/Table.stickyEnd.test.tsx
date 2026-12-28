// 表の右の端に留める列（stickyEnd）の「縦のスクロールバー1本ぶんの見込み」の試験（#965 画面の設計 2.2、HZ-010・HZ-146・HZ-501）。
// ヘッドレスの Chromium はスクロールバーを描かず（幅 0）、通し試験では見込みの道を通れない。そこで jsdom で、配置の値（幅・高さ）を差し替えて確かめる。
// 架空の値だけを使う。
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { Table, type Column } from './Table'

type Row = { id: string }
const columns: Column<Row>[] = [
  { key: 'a', header: '氏名', cell: (r) => r.id, keepClear: true },
  { key: 'b', header: '状態', cell: () => '診察待ち', stickyEnd: true },
]
const rows: Row[] = [{ id: 'r1' }]

const SCROLLBAR = 17
const KEEP_CLEAR_WIDTH = 300
const END_WIDTH = 100

/** できれば覆わせない列（preferClear）と、狭める形（compact）にしたときの状態の列の幅（#1310）。 */
const PREFER_CLEAR_WIDTH = 80
const COMPACT_END_WIDTH = 60

type Geometry = { areaClientWidth: number; scrollbarShown: boolean; compactEndWidth?: number }
let geometry: Geometry = { areaClientWidth: 0, scrollbarShown: false }

const saved = new Map<string, PropertyDescriptor | undefined>()
function override(name: keyof HTMLElement, getter: (el: HTMLElement) => number) {
  saved.set(name, Object.getOwnPropertyDescriptor(HTMLElement.prototype, name))
  Object.defineProperty(HTMLElement.prototype, name, {
    configurable: true,
    get(this: HTMLElement) {
      return getter(this)
    },
  })
}
/** 状態の列の見出しの幅：表が狭める形のときは compactEndWidth（指定がなければ今の形と同じ）。 */
const endWidthOf = (th: HTMLElement) => (th.closest('table')?.dataset.stickyEndFit === 'compact' ? (geometry.compactEndWidth ?? END_WIDTH) : END_WIDTH)
const isArea = (el: HTMLElement) => el.dataset.testArea === 'true'
const isProbe = (el: HTMLElement) => el.style.overflow === 'scroll'

beforeEach(() => {
  // スクロールバーの幅を測る見えない div（overflow:scroll）：offsetWidth 50、clientWidth 33 → 17px
  override('offsetWidth', (el) => (isProbe(el) ? 50 : isArea(el) ? geometry.areaClientWidth + (geometry.scrollbarShown ? SCROLLBAR : 0) : 0))
  override('clientWidth', (el) => (isProbe(el) ? 50 - SCROLLBAR : isArea(el) ? geometry.areaClientWidth : 0))
  override('scrollHeight', (el) => (isArea(el) && geometry.scrollbarShown ? 500 : 300))
  override('clientHeight', () => 300)
  saved.set('getBoundingClientRect', Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'getBoundingClientRect'))
  Object.defineProperty(HTMLElement.prototype, 'getBoundingClientRect', {
    configurable: true,
    value(this: HTMLElement) {
      const width = this.dataset.keepClear === 'true' ? KEEP_CLEAR_WIDTH : this.dataset.preferClear === 'true' ? PREFER_CLEAR_WIDTH : this.dataset.stickyEnd === 'true' ? endWidthOf(this) : 0
      return { left: 0, right: width, top: 0, bottom: 0, width, height: 0, x: 0, y: 0, toJSON: () => ({}) }
    },
  })
})

afterEach(() => {
  cleanup()
  for (const [name, descriptor] of saved) {
    if (descriptor === undefined) delete (HTMLElement.prototype as unknown as Record<string, unknown>)[name]
    else Object.defineProperty(HTMLElement.prototype, name, descriptor)
  }
  saved.clear()
})

function pinnedState(g: Geometry): string | null {
  geometry = g
  render(
    <div data-test-area="true" style={{ overflowX: 'auto', overflowY: 'auto' }}>
      <Table caption="本日の受付" columns={columns} rows={rows} rowKey={(r) => r.id} rowLabel={(r) => r.id} emptyText="なし" />
    </div>,
  )
  return screen.getByRole('table').getAttribute('data-sticky-end')
}

describe('#965 P-6：右に留める列の、縦のスクロールバー1本ぶんの見込み（scrollbarReserve）', () => {
  it('スクロールバーがまだ出ていないとき：1本ぶんを引き、ぎりぎりの幅（400px）では留めない', () => {
    // 区画の幅 410px。識別の列 300 + 状態の列 100 = 400 は入るが、後からスクロールバー（17px）が出ると 393px になり覆う
    expect(pinnedState({ areaClientWidth: KEEP_CLEAR_WIDTH + END_WIDTH + 10, scrollbarShown: false })).toBe('unpinned')
  })

  it('スクロールバーがまだ出ていなくても、1本ぶんの余りがあれば留める', () => {
    expect(pinnedState({ areaClientWidth: KEEP_CLEAR_WIDTH + END_WIDTH + SCROLLBAR, scrollbarShown: false })).toBe('pinned')
  })

  it('スクロールバーがもう出ているとき（clientWidth が除いている）：さらに引かず、同じ幅（410px）で留める', () => {
    expect(pinnedState({ areaClientWidth: KEEP_CLEAR_WIDTH + END_WIDTH + 10, scrollbarShown: true })).toBe('pinned')
  })

  it('スクロールバーが出ていて、それでも入らない幅（399px）では留めない', () => {
    expect(pinnedState({ areaClientWidth: KEEP_CLEAR_WIDTH + END_WIDTH - 1, scrollbarShown: true })).toBe('unpinned')
  })
})

describe('#1310 画面の設計1節：できれば覆わせない列（preferClear）と、状態の列の留め方の順', () => {
  const withPrefer: Column<Row>[] = [
    { key: 'a', header: '氏名・カナ', cell: (r) => r.id, keepClear: true },
    { key: 'p', header: '会計連携', cell: () => '受理', preferClear: true },
    { key: 'b', header: '状態', cell: () => '診察待ち', stickyEnd: true },
  ]
  const all = KEEP_CLEAR_WIDTH + PREFER_CLEAR_WIDTH

  function decide(areaClientWidth: number, scrollbarShown = true, compactEndWidth = COMPACT_END_WIDTH) {
    geometry = { areaClientWidth, scrollbarShown, compactEndWidth }
    const onStickyEndChange = vi.fn()
    render(
      <div data-test-area="true" style={{ overflowX: 'auto', overflowY: 'auto' }}>
        <Table caption="本日の受付" columns={withPrefer} rows={rows} rowKey={(r) => r.id} rowLabel={(r) => r.id} emptyText="なし" onStickyEndChange={onStickyEndChange} />
      </div>,
    )
    const { stickyEnd, stickyEndFit } = screen.getByRole('table').dataset
    const [pinned, covering] = onStickyEndChange.mock.lastCall ?? []
    return { stickyEnd, stickyEndFit, pinned, covering }
  }

  // 幅の境：1px でも足りなければ、次の形に移る
  it.each([
    ['1. 今の形で会計連携も覆わない', all + END_WIDTH, 'pinned', 'full', false],
    ['2. 狭める形なら会計連携も覆わない', all + END_WIDTH - 1, 'pinned', 'compact', false],
    ['2. 狭める形の境', all + COMPACT_END_WIDTH, 'pinned', 'compact', false],
    ['3. 今の形で患者の列だけ覆わない', all + COMPACT_END_WIDTH - 1, 'pinned', 'full', true],
    ['3. 今の形の境', KEEP_CLEAR_WIDTH + END_WIDTH, 'pinned', 'full', true],
    ['4. 狭める形なら患者の列は覆わない', KEEP_CLEAR_WIDTH + END_WIDTH - 1, 'pinned', 'compact', true],
    ['4. 狭める形の境', KEEP_CLEAR_WIDTH + COMPACT_END_WIDTH, 'pinned', 'compact', true],
    ['5. 患者の列を覆うくらいなら留めない', KEEP_CLEAR_WIDTH + COMPACT_END_WIDTH - 1, 'unpinned', 'full', false],
  ])('%s（区画 %ipx）：%s・%s、会計連携に掛かっているか %s', (_name, width, state, fit, covering) => {
    expect(decide(width)).toEqual({ stickyEnd: state, stickyEndFit: fit, pinned: state === 'pinned', covering })
  })

  it('スクロールバーの見込みのために会計連携を守る形を選べないだけで、今は掛かっていないとき：「掛かっている」と知らせない', () => {
    // 区画は今の形の境ちょうど。狭める形（90px）にしてもスクロールバー（17px）の見込みに足りないので、患者の列だけを守る形（3）になるが、今は掛かっていない
    expect(decide(all + END_WIDTH, false, END_WIDTH - 10)).toEqual({ stickyEnd: 'pinned', stickyEndFit: 'full', pinned: true, covering: false })
  })
})
