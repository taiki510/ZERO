// 日時と、数値と単位の書式（#664。UI-8-5・UI-8-7、ui-writing.md の UW-4-1〜4-4）。
// 端末の時間帯を日本以外にしても、日本時間で出ることを確かめる（UW-4-2。#659 の背景の6：患者の画面の時刻が端末の時間帯で出ていた）。
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { formatDateTime as patientsFormatDateTime } from '../patients/format'
import { tokyoDateTime } from '../patients/background/text'
import { hhmm } from '../patients/background/useBackgroundRead'
import { formatDateTime as historyFormatDateTime } from '../records/historyFormat'
import {
  formatDate,
  formatDateOf,
  formatDateTime,
  formatDateWithWeekday,
  formatNumber,
  formatPatientNumber,
  formatQuantity,
  formatTime,
  fromClinicInputValue,
  toClinicInputValue,
} from './format'

type Env = { TZ?: string }
const env = (globalThis as unknown as { process: { env: Env } }).process.env

/** 端末の時間帯を変える（Node は process.env.TZ を書き換えると、Date の時間帯を切り替える）。 */
function useDeviceTimeZone(zone: string) {
  let before: string | undefined
  beforeEach(() => {
    before = env.TZ
    env.TZ = zone
  })
  afterEach(() => {
    if (before === undefined) delete env.TZ
    else env.TZ = before
  })
}

// 日本時間 2026/12/12 09:55（UTC 00:55）。ニューヨークでは前の日の 19:55、UTC では 00:55。
const instant = '2026-12-12T00:55:00Z'

describe.each(['America/New_York', 'UTC', 'Asia/Tokyo'])('UW-4-2：端末の時間帯が %s でも、日時は日本時間で出す', (zone) => {
  useDeviceTimeZone(zone)

  it('UW-4-1：日時は YYYY/MM/DD HH:MM、時刻は HH:MM、日付は YYYY/MM/DD（日本時間）', () => {
    expect(formatDateTime(instant)).toBe('2026/12/12 09:55')
    expect(formatTime(instant)).toBe('09:55')
    expect(formatDateOf(instant)).toBe('2026/12/12')
    expect(formatDateWithWeekday(instant)).toBe('2026/12/12（土）')
    expect(formatDateTime(Date.parse(instant))).toBe('2026/12/12 09:55')
    expect(formatDateTime(new Date(instant))).toBe('2026/12/12 09:55')
  })

  it('UW-4-2：今の画面が使う日時の書式（患者の画面・過去の記録・背景の情報）も、同じ日本時間の文字になる', () => {
    expect(patientsFormatDateTime(instant)).toBe('2026/12/12 09:55')
    expect(historyFormatDateTime(instant)).toBe('2026/12/12 09:55')
    expect(tokyoDateTime(instant)).toBe('2026/12/12 09:55')
    expect(hhmm(Date.parse(instant))).toBe('09:55')
  })

  it('0時は「00」と出す（「24」にしない）', () => {
    expect(formatDateTime('2026-12-11T15:00:00Z')).toBe('2026/12/12 00:00')
    expect(formatTime('2026-12-11T15:00:00Z')).toBe('00:00')
  })

  it('datetime-local の欄の値は日本時間で作り、日本時間として読む', () => {
    expect(toClinicInputValue(instant)).toBe('2026-12-12T09:55')
    expect(fromClinicInputValue('2026-12-12T09:55')).toBe('2026-12-12T09:55:00+09:00')
    expect(new Date(fromClinicInputValue(toClinicInputValue(instant) ?? '') ?? '').toISOString()).toBe('2026-12-12T00:55:00.000Z')
  })
})

describe('時間帯の切り替えが試験で効いていること（上の試験が空振りしていない確かめ）', () => {
  useDeviceTimeZone('America/New_York')

  it('ニューヨークの端末では、端末の時間帯の時刻（以前の患者の画面の書き方）が日本時間と違う', () => {
    const d = new Date(instant)
    expect(`${d.getHours()}:${d.getMinutes()}`).toBe('19:55')
    expect(formatTime(instant)).toBe('09:55')
  })
})

describe('日付と読めない値', () => {
  it('UW-4-1：日付だけの値（生年月日など）は、時間帯で日をずらさずに YYYY/MM/DD にする', () => {
    expect(formatDate('1958-03-14')).toBe('1958/03/14')
  })

  it('読めない時点は、受け取った文字をそのまま返す（空の文字にして黙って消さない）', () => {
    expect(formatDateTime('不明')).toBe('不明')
    expect(formatTime('')).toBe('')
    expect(toClinicInputValue('不明')).toBeNull()
    expect(fromClinicInputValue('2026/12/12 09:55')).toBeNull()
  })

  it('UI-3-9：患者IDは7桁にそろえる（7桁を超える番号はそのまま）', () => {
    expect(formatPatientNumber('101')).toBe('0000101')
    expect(formatPatientNumber('123456789')).toBe('123456789')
  })
})

describe('UI-8-5・UW-4-3・UW-4-4：数と単位', () => {
  it.each([
    ['.5', '0.5'],
    ['0.5', '0.5'],
    ['5.0', '5'],
    ['5.00', '5'],
    ['5', '5'],
    ['10', '10'],
    ['007', '7'],
    ['0.25', '0.25'],
    ['7.25', '7.25'],
    ['-.5', '-0.5'],
    ['1.50', '1.50'],
  ])('UW-4-4：「%s」は「%s」と書く（.5 を 0.5 に、整数に .0 を付けない）', (input, expected) => {
    expect(formatNumber(input)).toBe(expected)
  })

  it('UW-4-4：数で渡したときも同じ', () => {
    expect(formatNumber(0.5)).toBe('0.5')
    expect(formatNumber(5)).toBe('5')
    expect(formatNumber(58.4)).toBe('58.4')
  })

  it('数でない文字は、そのまま返す（勝手に数に直さない）', () => {
    expect(formatNumber('1/2')).toBe('1/2')
    expect(formatNumber('')).toBe('')
  })

  it.each([
    [58.4, 'kg', '58.4 kg'],
    ['5.0', 'mg', '5 mg'],
    [7.4, '%', '7.4 %'],
    [126, 'mg/dL', '126 mg/dL'],
    [138, 'mmHg', '138 mmHg'],
    ['.5', '錠', '0.5錠'],
    [28, '日分', '28日分'],
    [3, '回', '3回'],
    [2, 'ｶﾌﾟｾﾙ', '2ｶﾌﾟｾﾙ'],
  ])('UW-4-3：%s と単位「%s」は「%s」（英字の単位は半角の空白を1つ挟み、日本語の単位は挟まない）', (value, unit, expected) => {
    expect(formatQuantity(value, unit)).toBe(expected)
  })
})
