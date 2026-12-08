// CASE-01 の時刻の扱い（caseClock.ts）を、時刻を差し替えて確かめる（#396）。日付をまたぐ時間帯に流しても、止まらず、予約の日と受付の日がずれないこと。
import { describe, expect, it } from 'vitest'
import { appointmentTimes, waitBeforeDayChange } from './caseClock.ts'

/** Asia/Tokyo の日時（UTC+9）を Date に。 */
const dateFormat = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tokyo' })
const dateOf = (d: Date): string => dateFormat.format(d)
const tokyo = (date: string, time: string): Date => new Date(`${date}T${time}+09:00`)

describe('Issue396 CASE-01 の時刻：日付をまたぐ時間帯でも止まらない', () => {
  it('23:38 より前は待たずに流し始める', () => {
    expect(waitBeforeDayChange(tokyo('2026-12-07', '10:00:00'))).toBe(0)
    expect(waitBeforeDayChange(tokyo('2026-12-07', '23:37:59'))).toBe(0)
    expect(waitBeforeDayChange(tokyo('2026-12-07', '00:00:00'))).toBe(0)
  })

  it('23:38 から後は、翌日の 00:00:30 まで待つ（最長22分30秒）', () => {
    expect(waitBeforeDayChange(tokyo('2026-12-07', '23:38:00'))).toBe((22 * 60 + 30) * 1000)
    expect(waitBeforeDayChange(tokyo('2026-12-07', '23:45:10'))).toBe((14 * 60 + 50 + 30) * 1000)
    expect(waitBeforeDayChange(tokyo('2026-12-07', '23:59:59'))).toBe(31 * 1000)
  })

  it('23:28 から 24:00 までのどの秒に流し始めても、待った後の時刻（見出しを読んでから準備まで最長3分かかっても）で予約を本日に3つ置け、流す間（5分）に日付をまたがない', () => {
    for (let s = 23 * 3600 + 28 * 60; s < 24 * 3600; s += 1) {
      const startedAt = new Date(tokyo('2026-12-07', '00:00:00').getTime() + s * 1000)
      const resumedAt = new Date(startedAt.getTime() + waitBeforeDayChange(startedAt))
      const times = appointmentTimes(new Date(resumedAt.getTime() + 180_000)) // 止まらない（throw しない）
      expect(times.every((t) => t <= '23:55')).toBe(true)
      // 流し始めてから持ち時間（5分）が過ぎても、流し始めた日と同じ日付のまま。
      expect(dateOf(new Date(resumedAt.getTime() + 300_000))).toBe(dateOf(resumedAt))
    }
  })

  it('待ちの最長は、CI の e2e ジョブの持ち時間30分から待たないときのジョブ全体（約2分30秒）と余裕を引いた中に収まる', () => {
    let longest = 0
    for (let s = 0; s < 24 * 3600; s += 1) {
      longest = Math.max(longest, waitBeforeDayChange(new Date(tokyo('2026-12-07', '00:00:00').getTime() + s * 1000)))
    }
    expect(longest).toBe((22 * 60 + 30) * 1000)
    expect(longest + 150_000).toBeLessThanOrEqual(25 * 60 * 1000)
  })

  it('待つ処理を通さずに 23:40 より後で呼んだときは、黙って日付をまたがず止める', () => {
    expect(() => appointmentTimes(tokyo('2026-12-07', '23:41:00'))).toThrow()
    expect(appointmentTimes(tokyo('2026-12-07', '23:29:00'))).toEqual(['23:35', '23:40', '23:45'])
    expect(appointmentTimes(tokyo('2026-12-07', '09:52:00'))).toEqual(['10:00', '10:40', '11:45'])
  })
})
