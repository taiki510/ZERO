// 予診の面（#531、docs/specs/preinterview.md 6.2 の6・15節）の範囲の外の確かめを、偽のAPIで確かめる（#593 のコードのレビュー必須3）。
// 「値を確かめたので保存する」は、422 で範囲の外と示した値にだけ確かめの印を付け、示していない値に「確かめた」を残さない（REQ-106 の3(b)）。値はすべて架空。
// 終わりの組は、端末の時間帯が日本以外のときの「測った日時」（#531 の残り）。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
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

// 端末の時間帯を日本以外にして、予診の面から送る「測った日時」を確かめる（#664 の PR #724 からの申し送り。REQ-106 の4、UW-4-2）。
const env = (globalThis as unknown as { process: { env: { TZ?: string } } }).process.env

describe.each([
  ['America/New_York', 19],
  ['UTC', 0],
])('REQ-106-4・UW-4-2：端末の時間帯が %s でも、予診の「測った日時」は日本時間として送る', (zone, deviceHour) => {
  // 日本時間 2026/12/12 09:55:20
  const now = '2026-12-12T00:55:20Z'
  let before: string | undefined
  beforeEach(() => {
    before = env.TZ
    env.TZ = zone
    vi.useFakeTimers({ toFake: ['Date'], now: new Date(now) })
    // 端末の時間帯が本当に変わっていること（変わっていなければ、下の試験は何も確かめない）
    expect(new Date(now).getHours()).toBe(deviceHour)
  })
  afterEach(() => {
    vi.useRealTimers()
    if (before === undefined) delete env.TZ
    else env.TZ = before
  })

  /** 送った本文の measuredAt（1件だけ送ったことも確かめる）。 */
  async function sentMeasuredAt(): Promise<string> {
    fireEvent.change(screen.getByLabelText('聞き取り'), { target: { value: '架空の聞き取り' } })
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    await screen.findByText(/予診を記録しました/)
    const posts = vi.mocked(fetch).mock.calls.filter(([, init]) => init?.method === 'POST')
    expect(posts).toHaveLength(1)
    return (JSON.parse(String(posts[0][1]?.body)) as { measuredAt: string }).measuredAt
  }

  it('欄を変えずに送ると、欄に出ていた今の日本時間と同じ時点になる', async () => {
    fakeServer()
    await openPanel()
    expect((screen.getByLabelText('測った日') as HTMLInputElement).value).toBe('2026/12/12')
    expect((screen.getByLabelText('時刻') as HTMLInputElement).value).toBe('09:55')
    expect(new Date(await sentMeasuredAt()).toISOString()).toBe('2026-12-12T00:55:00.000Z')
  })

  it.each([
    ['時刻だけを 00:00 に（入れた日付の始まり）', null, '00:00', '2026-12-11T15:00:00.000Z'],
    ['時刻だけを 23:59 に', null, '23:59', '2026-12-12T14:59:00.000Z'],
    ['日付だけを前の日に', '2026/12/11', null, '2026-12-11T00:55:00.000Z'],
    ['全角と区切りなし', '２０２６１２１２', '０８１０', '2026-12-11T23:10:00.000Z'],
  ])('#777：%s して送ると、今と同じく日本時間の時点になる', async (_, date, time, instant) => {
    fakeServer()
    await openPanel()
    if (date !== null) fireEvent.change(screen.getByLabelText('測った日'), { target: { value: date } })
    if (time !== null) fireEvent.change(screen.getByLabelText('時刻'), { target: { value: time } })
    expect(new Date(await sentMeasuredAt()).toISOString()).toBe(instant)
  })

  it.each([
    ['2026/12/12 08:10', '2026-12-11T23:10:00.000Z'],
    ['2026/12/12 00:05', '2026-12-11T15:05:00.000Z'],
  ])('欄に %s と入れて送ると、その日本時間と同じ時点（%s）になる', async (input, instant) => {
    fakeServer()
    await openPanel()
    const [date, time] = input.split(' ')
    fireEvent.change(screen.getByLabelText('測った日'), { target: { value: date } })
    fireEvent.change(screen.getByLabelText('時刻'), { target: { value: time } })
    expect(new Date(await sentMeasuredAt()).toISOString()).toBe(instant)
  })
})
