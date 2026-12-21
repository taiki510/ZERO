// 表の右の端に留める列（stickyEnd）の「縦のスクロールバー1本ぶんの見込み」の試験（#965 画面の設計 2.2、HZ-010・HZ-146・HZ-501）。
// ヘッドレスの Chromium はスクロールバーを描かず（幅 0）、通し試験では見込みの道を通れない。そこで jsdom で、配置の値（幅・高さ）を差し替えて確かめる。
// 架空の値だけを使う。
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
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

type Geometry = { areaClientWidth: number; scrollbarShown: boolean }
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
      const width = this.dataset.keepClear === 'true' ? KEEP_CLEAR_WIDTH : this.dataset.stickyEnd === 'true' ? END_WIDTH : 0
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
