// 予診の面（#531、docs/specs/preinterview.md 6.2 の6・15節）の範囲の外の確かめを、偽のAPIで確かめる（#593 のコードのレビュー必須3）。
// 「値を確かめたので保存する」は、422 で範囲の外と示した値にだけ確かめの印を付け、示していない値に「確かめた」を残さない（REQ-106 の3(b)）。値はすべて架空。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { parsePatientId } from '../patients/patientId'
import { PreinterviewPanel } from './PreinterviewPanel'
import { measurementInputs } from './preinterview'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const items = [
  { itemId: 'i-temp', standardKind: 'body_temperature', name: '体温', unit: 'Cel', decimalPlaces: 1, rangeLow: '34.0', rangeHigh: '42.0' },
  { itemId: 'i-pulse', standardKind: 'pulse_rate', name: '脈拍', unit: '/min', decimalPlaces: 0, rangeLow: '40', rangeHigh: '200' },
]

type Sent = { itemId: string; value: number; confirmOutOfRange: boolean }

/** 体温 365 と脈拍 720 を範囲の外として扱う偽のサーバー（確かめの印のない範囲の外の値は 422）。 */
function fakeServer() {
  const posts: Sent[][] = []
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.toString() : input.url
    if (url.startsWith('/api/measurement-items')) return json({ items })
    if (init?.method === 'POST') {
      const body = JSON.parse(String(init.body)) as { measurements: Sent[] }
      posts.push(body.measurements)
      const outside = body.measurements.filter(
        (m) => !m.confirmOutOfRange && ((m.itemId === 'i-temp' && (m.value < 34 || m.value > 42)) || (m.itemId === 'i-pulse' && (m.value < 40 || m.value > 200))),
      )
      if (outside.length > 0) {
        return json(
          {
            type: 'urn:zero:problem:out-of-range-unconfirmed',
            title: 'x',
            status: 422,
            outOfRange: outside.map((m) => {
              const item = items.find((i) => i.itemId === m.itemId)!
              return { itemId: m.itemId, value: String(m.value), rangeLow: item.rangeLow, rangeHigh: item.rangeHigh }
            }),
          },
          422,
        )
      }
      return json({ preinterviewId: 'pi-1', versionId: 'v-1', encounterStatus: 'pre_examined' }, 201)
    }
    return json({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [] })
  })
  vi.stubGlobal('fetch', fetchMock)
  return posts
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

async function openPanel() {
  render(<PreinterviewPanel encounterId="e-1" patientId={parsePatientId('p-1')!} accessReason={null} canRecord={true} />)
  return {
    temp: await screen.findByLabelText('体温', { exact: false }),
    pulse: await screen.findByLabelText('脈拍', { exact: false }),
  }
}

describe('予診の範囲の外の確かめ（PI-04、REQ-106 の3(b)）', () => {
  it('PI-04：422 の後に別の項目を範囲の外に変えて確かめのボタンを押しても、その項目には確かめの印を付けない', async () => {
    const posts = fakeServer()
    const { temp, pulse } = await openPanel()
    fireEvent.change(temp, { target: { value: '365' } })
    fireEvent.change(pulse, { target: { value: '72' } })
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    await screen.findByRole('button', { name: '値を確かめたので保存する' })

    // 脈拍を打ち間違える。測定値が変わったので、前の答えと確かめのボタンは消える。
    fireEvent.change(pulse, { target: { value: '720' } })
    expect(screen.queryByRole('button', { name: '値を確かめたので保存する' })).toBeNull()

    // 送り直すと、体温と脈拍の両方が範囲の外として示される。確かめて保存すると、示した2つにだけ印が付く。
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    fireEvent.click(await screen.findByRole('button', { name: '値を確かめたので保存する' }))
    await waitFor(() => expect(posts).toHaveLength(3))
    expect(posts[1]).toEqual([
      { itemId: 'i-temp', unit: 'Cel', value: 365, confirmOutOfRange: false },
      { itemId: 'i-pulse', unit: '/min', value: 720, confirmOutOfRange: false },
    ])
    expect(posts[2]).toEqual([
      { itemId: 'i-temp', unit: 'Cel', value: 365, confirmOutOfRange: true },
      { itemId: 'i-pulse', unit: '/min', value: 720, confirmOutOfRange: true },
    ])
  })

  it('PI-04：範囲の中の値には、確かめて保存するときも確かめの印を付けない', async () => {
    const posts = fakeServer()
    const { temp, pulse } = await openPanel()
    fireEvent.change(temp, { target: { value: '365' } })
    fireEvent.change(pulse, { target: { value: '72' } })
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    fireEvent.click(await screen.findByRole('button', { name: '値を確かめたので保存する' }))
    await screen.findByText(/予診を記録しました/)
    expect(posts[1]).toEqual([
      { itemId: 'i-temp', unit: 'Cel', value: 365, confirmOutOfRange: true },
      { itemId: 'i-pulse', unit: '/min', value: 72, confirmOutOfRange: false },
    ])
  })

  it('PI-04：送る値の組み立ては、答えの入力と今の入力が同じ項目にだけ印を付ける', () => {
    const its = [
      { itemId: 'a', unit: 'Cel' as const },
      { itemId: 'b', unit: '/min' as const },
      { itemId: 'c', unit: 'kg' as const },
    ]
    const answers = [
      { itemId: 'a', value: '365', rangeLow: '34.0', rangeHigh: '42.0', input: '365' },
      { itemId: 'b', value: '720', rangeLow: '40', rangeHigh: '200', input: '720' },
    ]
    expect(measurementInputs(its, { a: '365', b: '72', c: ' ' }, answers, true)).toEqual([
      { itemId: 'a', unit: 'Cel', value: 365, confirmOutOfRange: true },
      { itemId: 'b', unit: '/min', value: 72, confirmOutOfRange: false },
    ])
    expect(measurementInputs(its, { a: '365' }, answers, false)).toEqual([{ itemId: 'a', unit: 'Cel', value: 365, confirmOutOfRange: false }])
  })
})
