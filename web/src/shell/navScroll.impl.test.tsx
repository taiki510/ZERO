// #1365：左の行き先の列の2つの区画を送る処理（navScroll.ts）の、実装者の試験。
// 根拠：docs/specs/experience-design.md 3.3.1 の「現在の項目を見せる処理」と、確かめの表の「職員が送った位置を戻さない」の行（画面の試験。実装者の担当）。
// jsdom は配置を計算しないので、区画の高さと項目の位置を差し替え、ResizeObserver を手で知らせる。
// 確かめないこと：本物の配置で見えるか・送った位置を引き継がないこと（web/e2e/nav-columns.e2e.ts）。
import { act, cleanup, render } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useNavScroll } from './navScroll'

const ROW = 30
/** 業務の区画の、見える高さ。帯2の伸び縮み・窓の大きさ・患者の組の行数で変わる。 */
let businessView = 210
const patientView = 300

class FakeObserver {
  static all: FakeObserver[] = []
  readonly tell: () => void
  readonly targets = new Set<Element>()
  constructor(tell: () => void) {
    this.tell = tell
    FakeObserver.all.push(this)
  }
  observe(el: Element) {
    this.targets.add(el)
  }
  unobserve() {}
  disconnect() {
    this.targets.clear()
  }
  static layoutChanged() {
    for (const o of FakeObserver.all) if (o.targets.size > 0) o.tell()
  }
}

const regionTop = (region: HTMLElement) => (region.dataset.region === 'business' ? 100 : 100 + businessView)
const viewHeight = (region: HTMLElement) => (region.dataset.region === 'business' ? businessView : patientView)
const rows = (region: HTMLElement) => [...region.querySelectorAll('li')]

beforeEach(() => {
  businessView = 210
  FakeObserver.all = []
  vi.stubGlobal('ResizeObserver', FakeObserver)
  vi.spyOn(HTMLElement.prototype, 'clientHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.dataset.region === undefined ? 0 : viewHeight(this)
  })
  vi.spyOn(HTMLElement.prototype, 'scrollHeight', 'get').mockImplementation(function (this: HTMLElement) {
    return this.dataset.region === undefined ? 0 : Math.max(viewHeight(this), rows(this).length * ROW)
  })
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    const region = this.closest<HTMLElement>('[data-region]')
    if (region === null) return new DOMRect(0, 0, 0, 0)
    if (region === this) return new DOMRect(0, regionTop(region), 176, viewHeight(region))
    const row = this.closest('li')
    return new DOMRect(0, regionTop(region) - region.scrollTop + rows(region).indexOf(row!) * ROW, 176, ROW)
  })
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

type Props = { view: string; patient: number | null; more?: number; patientItems?: number }
/** 業務の項目20（b0〜）と、患者の項目12（p0〜）。more は、件数が届いて業務の一番上に増えた行。 */
function Column({ view, patient, more = 0, patientItems = 12 }: Props) {
  const { businessRef, patientRef } = useNavScroll(view, patient)
  const item = (name: string) => (
    <li key={name}>
      <button type="button" aria-current={view === name ? 'page' : undefined}>
        {name}
      </button>
    </li>
  )
  return (
    <nav>
      <div ref={businessRef} data-region="business">
        <ul>
          {Array.from({ length: more }, (_, i) => item(`件数${i}`))}
          {Array.from({ length: 20 }, (_, i) => item(`b${i}`))}
        </ul>
      </div>
      {patient !== null && (
        <div ref={patientRef} data-region="patient">
          <ul>{Array.from({ length: patientItems }, (_, i) => item(`p${i}`))}</ul>
        </div>
      )}
    </nav>
  )
}
const region = (name: 'business' | 'patient') => document.querySelector<HTMLElement>(`[data-region="${name}"]`)!
/** 職員が区画を送る（ブラウザは、送った後に scroll を知らせる）。 */
const staffScrolls = (name: 'business' | 'patient', to: number) =>
  act(() => {
    region(name).scrollTop = to
    region(name).dispatchEvent(new Event('scroll'))
  })
const layoutChanged = () => act(() => FakeObserver.layoutChanged())
const seen = (name: string) => {
  const el = [...document.querySelectorAll('button')].find((b) => b.textContent === name)!
  const own = el.closest<HTMLElement>('[data-region]')!
  const [box, top] = [el.getBoundingClientRect(), regionTop(own)]
  return box.top >= top && box.bottom <= top + viewHeight(own)
}

describe('#1365 3.3.1「現在の項目を見せる処理」：職員が送った位置を、件数の読み直しで戻さない', () => {
  it('業務の画面：現在の項目が隠れるまで業務の組を送った後に、件数が変わって行が増えても・区画の高さが変わっても、業務の組は動かない', () => {
    const { rerender } = render(<Column view="b0" patient={1} />)
    layoutChanged()
    staffScrolls('business', 200)
    expect(seen('b0'), '前提：現在の項目が隠れていない').toBe(false)

    rerender(<Column view="b0" patient={1} more={2} />)
    layoutChanged()
    expect(region('business').scrollTop).toBe(200)
    businessView = 150
    layoutChanged()
    expect(region('business').scrollTop).toBe(200)
  })

  it('患者の画面：業務の組を送った後に件数が変わっても、一番上へ戻らない。患者の組も動かない', () => {
    const { rerender } = render(<Column view="p3" patient={1} />)
    layoutChanged()
    staffScrolls('business', 200)
    staffScrolls('patient', 60)
    rerender(<Column view="p3" patient={1} more={2} patientItems={13} />)
    layoutChanged()
    businessView = 180
    layoutChanged()
    expect(region('business').scrollTop).toBe(200)
    expect(region('patient').scrollTop).toBe(60)
  })

  it('職員が現在の項目まで送り戻した後は、また見えるように保つ', () => {
    render(<Column view="b6" patient={1} />)
    layoutChanged()
    staffScrolls('business', 300)
    staffScrolls('business', 0)
    businessView = 150
    layoutChanged()
    expect(seen('b6')).toBe(true)
  })
})

describe('#1365 3.3.1「現在の項目を見せる処理」：V-01（左の列の現在の項目だけ）', () => {
  it('見えていた現在の項目は、区画が縮んでも（窓の高さ、帯2の伸び）、上に行が増えても見える。必要な分だけ送る', () => {
    const { rerender } = render(<Column view="b19" patient={1} />)
    expect(seen('b19')).toBe(true)
    businessView = 102
    layoutChanged()
    expect(seen('b19')).toBe(true)
    expect(region('business').scrollTop).toBe(20 * ROW - 102)

    rerender(<Column view="b19" patient={1} more={2} />)
    layoutChanged()
    expect(region('business').scrollTop).toBe(22 * ROW - 102)
  })

  it('配置が変わった後に、変わる前の送りの知らせが届いても、見えていた現在の項目を見失わない', () => {
    render(<Column view="b19" patient={1} />)
    layoutChanged()
    businessView = 102
    // 縮んだ後、ResizeObserver より先に scroll が届く
    act(() => void region('business').dispatchEvent(new Event('scroll')))
    layoutChanged()
    expect(seen('b19')).toBe(true)
  })

  it('画面を移ると、職員が送っていた位置によらず、移った先の現在の項目が見える', () => {
    const { rerender } = render(<Column view="b0" patient={1} />)
    layoutChanged()
    staffScrolls('business', 300)
    rerender(<Column view="b1" patient={1} />)
    expect(seen('b1')).toBe(true)
  })
})

describe('#1365 3.3.1「現在の項目を見せる処理」の3と、別の患者を開いたとき（UI-4-4・UI-3-7）', () => {
  it('業務の下の項目から患者の画面へ移ると、また患者の画面から別の患者の画面へ移ると、業務の組は一番上へ戻る', () => {
    const { rerender } = render(<Column view="b19" patient={1} />)
    expect(region('business').scrollTop).toBeGreaterThan(0)
    rerender(<Column view="p3" patient={1} />)
    expect(region('business').scrollTop).toBe(0)
    layoutChanged()
    staffScrolls('business', 200)
    rerender(<Column view="p5" patient={1} />)
    expect(region('business').scrollTop, '同じ患者の別の画面').toBe(0)
    staffScrolls('business', 200)
    rerender(<Column view="p5" patient={2} />)
    expect(region('business').scrollTop, '別の患者の同じ画面').toBe(0)
  })

  it('別の患者を開くと、患者の組は一番上から始まる。現在の項目が下にあれば、その後で見えるところまで送る。同じ患者の画面を移るだけなら、要らない分は動かさない', () => {
    const { rerender } = render(<Column view="p11" patient={1} />)
    expect(region('patient').scrollTop).toBe(12 * ROW - patientView)
    rerender(<Column view="p5" patient={1} />)
    expect(region('patient').scrollTop, '同じ患者').toBe(12 * ROW - patientView)
    rerender(<Column view="p5" patient={2} />)
    expect(region('patient').scrollTop, '別の患者').toBe(0)
    rerender(<Column view="p11" patient={3} />)
    expect(seen('p11')).toBe(true)
  })
})
