// #821(2) の画面の試験（開発担当）：検査の下書きの［行を消す］。続けての押し（マウスの2度押し・Enter や空白キーの2回）で、上がってきた次の行まで消さない（HZ-104）。
// 札・窓・ボタンの部品は labPanelLayout.acceptance.test.tsx、本物のブラウザの配置と2度押しは web/e2e/lab-panel-rows.e2e.ts が見る。架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { LabOrderPanel } from './LabOrderPanel'

configure({ asyncUtilTimeout: 5000 })

const names = ['ア', 'イ', 'ウ', 'エ'].map((x) => `架空検査${x}`)
const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } })
const items = names.map((name, i) => ({ itemNo: i + 1, releaseId: 'rel-1', code: `ZL000${i + 1}`, name, source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' }))
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail

beforeEach(async () => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url === '/api/encounters/e-1/lab-orders')
        return json({
          encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], finalized: [], due: [], cancelled: [],
          myDrafts: [{ labOrderId: 'lo-1', versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-04T01:30:00Z', complete: true, timing: 'same_day', scheduledOn: null, destination: 'outside', items }],
        })
      return json({ sets: [], items: [] })
    }),
  )
  render(
    <LabOrderPanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科"
      onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
    />,
  )
  await waitFor(() => expect(left()).toEqual(names))
  // 押しの間の時間だけを進める（読み出しは済んでいる）
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
})
afterEach(() => {
  vi.advanceTimersByTime(5000)
  vi.useRealTimers()
  cleanup()
  vi.unstubAllGlobals()
})

const removes = () => within(screen.getByRole('article', { name: /^検査の指示1/ })).queryAllByRole<HTMLButtonElement>('button', { name: '行を消す' })
/** 残っている行の検査の名前（上から）。 */
const left = () => {
  const text = document.body.textContent ?? ''
  return names.filter((n) => text.includes(n))
}
const wait = (ms: number) => act(() => void vi.advanceTimersByTime(ms))
/** その所（y）にある行の［行を消す］を押す。行の高さは 40px とみなし、消えると下の行が上がってくる。 */
const clickAt = (index: number, detail: number) => {
  fireEvent.click(removes()[index]!, { detail, clientX: 600, clientY: 100 + 40 * index })
  wait(0)
}
/** フォーカスのあるボタンで Enter か空白キーを打つ。ブラウザと同じく、打鍵が止められなければ click（detail 0）になる。 */
const typeKey = (key: string) => {
  const el = document.activeElement as HTMLElement
  if (fireEvent.keyDown(el, { key })) fireEvent.click(el, { detail: 0 })
  wait(0)
}

describe('#821(2)・HZ-104 検査の［行を消す］：続けての押しで、上がってきた次の行まで消さない', () => {
  it.each([
    [0, 2],
    [150, 2],
    [600, 1],
  ])('マウスで押した %i ミリ秒後に、同じ所をもう一度押しても（続けての押しの数 %i）、消えるのは1行だけ', (ms, detail) => {
    clickAt(0, 1)
    expect(left()).toEqual(names.slice(1))
    wait(ms)
    clickAt(0, detail)
    expect(left()).toEqual(names.slice(1))
  })

  it('受けなかった押しからも数え直し、間をあければ次の行も消せる。離れた所の行は、すぐに消せる', () => {
    clickAt(0, 1)
    for (let i = 0; i < 3; i++) {
      wait(700)
      clickAt(0, 1)
    }
    expect(left()).toEqual(names.slice(1))
    clickAt(2, 1) // 架空検査エ（80px 下）
    expect(left()).toEqual([names[1], names[2]])
    wait(1500)
    clickAt(0, 1)
    expect(left()).toEqual([names[2]])
  })

  it.each(['Enter', ' '])('キー「%s」を続けて打っても、消えるのは1行だけ。フォーカスは次の行の［行を消す］にあり、間をあければ消せる', (key) => {
    removes()[0]!.focus()
    const second = removes()[1]
    typeKey(key)
    expect(left()).toEqual(names.slice(1))
    expect(document.activeElement).toBe(second)
    wait(150)
    typeKey(key)
    typeKey(key)
    expect(left()).toEqual(names.slice(1))
    expect(document.activeElement).toBe(second)
    wait(1500)
    typeKey(key)
    expect(left()).toEqual(names.slice(2))
  })

  it('最後の行を消したら、フォーカスは検査を足す欄に移る（body に落ちない。UI-7-6）', () => {
    clickAt(3, 1)
    expect(left()).toEqual(names.slice(0, 3))
    expect(document.activeElement).toBe(screen.getByRole('combobox', { name: '検査を足す' }))
  })
})
