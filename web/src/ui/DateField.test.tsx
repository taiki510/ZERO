// 日付・時刻の欄（#777。VD-5-9・VD-5-16・UW-4-7）。受ける形・受けない形、欄を離れたときの直し、誤りを出す時、欄の下の文。
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it } from 'vitest'
import { DateField, DateTimeField } from './DateField'
import { parseDateInput, parseTimeInput } from './format'

afterEach(cleanup)

describe('#777 受ける形・受けない形', () => {
  it.each([
    ['2026/12/15', '2026-12-15'],
    ['2026-12-15', '2026-12-15'],
    ['20261215', '2026-12-15'],
    ['２０２６／１２／１５', '2026-12-15'],
    ['2026/1/5', '2026-01-05'],
  ])('日付 %s を受ける', (text, iso) => expect(parseDateInput(text)).toBe(iso))

  it.each(['12/15', '2026/02/30', '令和8年12月15日', 'R8/12/15', '2026/12', ''])('日付「%s」は受けない', (text) => expect(parseDateInput(text)).toBeNull())

  it.each([
    ['09:55', '09:55'],
    ['0955', '09:55'],
    ['０９：５５', '09:55'],
    ['9:05', '09:05'],
    ['00:00', '00:00'],
    ['23:59', '23:59'],
  ])('時刻 %s を受ける', (text, value) => expect(parseTimeInput(text)).toBe(value))

  it.each(['955', '24:00', '9:5', '09:55 AM', '午前9:55', ''])('時刻「%s」は受けない', (text) => expect(parseTimeInput(text)).toBeNull())
})

function Pair() {
  const [date, setDate] = useState('2026/12/15')
  const [time, setTime] = useState('09:55')
  const [tries, setTries] = useState(0)
  return (
    <form aria-label="組">
      <DateTimeField submitted={tries} dateLabel="測った日" timeLabel="時刻" date={date} time={time} onDateChange={setDate} onTimeChange={setTime} />
      <button type="button" onClick={() => setTries((n) => n + 1)}>
        送る
      </button>
    </form>
  )
}

const dateBox = () => screen.getByLabelText<HTMLInputElement>('測った日')
const timeBox = () => screen.getByLabelText<HTMLInputElement>('時刻')
const type = (el: HTMLInputElement, value: string) => fireEvent.change(el, { target: { value } })
const described = (el: HTMLElement) =>
  (el.getAttribute('aria-describedby') ?? '')
    .split(' ')
    .map((id) => document.getElementById(id)?.textContent ?? '')
    .join('')
const dateError = '測った日は 2026/12/15 の形で入れてください。'
const timeError = '時刻は 24時間制の 09:55 の形で入れてください。'
const bothError = '測った日は 2026/12/15、時刻は 24時間制の 09:55 の形で入れてください。'

describe('#777 DateTimeField：欄の下の1行と、誤りを出す時', () => {
  it('ふだんは欄ごとの例を出し、ブラウザの日付の部品を使わない', () => {
    render(<Pair />)
    expect([dateBox().type, timeBox().type]).toEqual(['text', 'text'])
    expect(described(dateBox())).toBe('例：2026/12/15')
    expect(described(timeBox())).toBe('24時間制。例：09:55')
  })

  it('打っている間は文字を動かさず誤りも出さない。欄を離れたら形を直す', () => {
    render(<Pair />)
    type(dateBox(), '２０２６／１／５')
    type(timeBox(), '0905')
    expect([dateBox().value, timeBox().value]).toEqual(['２０２６／１／５', '0905'])
    expect(screen.queryByText(dateError)).toBeNull()
    fireEvent.blur(dateBox())
    fireEvent.blur(timeBox())
    expect([dateBox().value, timeBox().value]).toEqual(['2026/01/05', '09:05'])
  })

  it('日付を離れたときは日付の誤りだけを見て、違う欄だけを誤りの形にする。直すと消える', () => {
    render(<Pair />)
    type(timeBox(), '955')
    type(dateBox(), '12/15')
    fireEvent.blur(dateBox())
    expect(screen.getByText(dateError)).toBeTruthy()
    expect(screen.queryByText(bothError)).toBeNull()
    expect([dateBox().getAttribute('aria-invalid'), timeBox().getAttribute('aria-invalid')]).toEqual(['true', null])
    fireEvent.blur(timeBox())
    expect(screen.getByText(bothError)).toBeTruthy()
    expect(described(timeBox())).toBe(bothError)
    type(dateBox(), '2026/12/15')
    expect(screen.getByText(timeError)).toBeTruthy()
    expect(dateBox().getAttribute('aria-invalid')).toBeNull()
  })

  it('送ろうとしたとき（submitted）：欄を離れていなくても誤りを出し、空も誤りにして、最初の違う欄へ移る', () => {
    render(<Pair />)
    const submit = () => fireEvent.click(screen.getByRole('button', { name: '送る' }))
    type(timeBox(), '24:00')
    expect(screen.queryByText(timeError)).toBeNull()
    submit()
    expect(screen.getByText(timeError)).toBeTruthy()
    expect(document.activeElement).toBe(timeBox())
    type(dateBox(), '')
    submit()
    expect(screen.getByText(bothError)).toBeTruthy()
    expect(document.activeElement).toBe(dateBox())
  })

  it('組の外で分かった誤り（invalid）は、2つの欄を誤りの形にする', () => {
    render(<DateTimeField dateLabel="測った日" timeLabel="時刻" date="2026/12/15" time="09:55" onDateChange={() => {}} onTimeChange={() => {}} invalid />)
    expect([dateBox().getAttribute('aria-invalid'), timeBox().getAttribute('aria-invalid')]).toEqual(['true', 'true'])
  })
})

describe('#777 DateField', () => {
  function One({ required = false }: { required?: boolean }) {
    const [value, setValue] = useState('')
    return <DateField label="診療の日（から）" value={value} onChange={setValue} required={required} />
  }
  const box = () => screen.getByLabelText<HTMLInputElement>('診療の日（から）')
  const error = '診療の日（から）は 2026/12/15 の形で入れてください。'

  it('必須でない欄は、空で離れても誤りにしない', () => {
    render(<One />)
    fireEvent.blur(box())
    expect(screen.queryByText(error)).toBeNull()
    expect(described(box())).toBe('例：2026/12/15')
  })

  it('読めない字で離れたら誤りを出し、直すと消える', () => {
    render(<One />)
    type(box(), '2026/02/30')
    fireEvent.blur(box())
    expect(screen.getByText(error)).toBeTruthy()
    expect(box().value).toBe('2026/02/30')
    type(box(), '2026/02/28')
    expect(screen.queryByText(error)).toBeNull()
  })
})
