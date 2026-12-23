// @vitest-environment node
// CASE-01 の時刻の扱い（caseClock.ts）を、時刻を差し替えて確かめる（#396）。日付をまたぐ時間帯に流しても、止まらず、予約の日と受付の日がずれないこと。
import { readFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'
import { appointmentTimes, waitBeforeDayChange } from './caseClock.ts'

/** Asia/Tokyo の日時（UTC+9）を Date に。 */
const dateFormat = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tokyo' })
const dateOf = (d: Date): string => dateFormat.format(d)
const tokyo = (date: string, time: string): Date => new Date(`${date}T${time}+09:00`)

const workflows = join(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', '.github', 'workflows')
/** ワークフローのジョブ1つの持ち時間（timeout-minutes）をミリ秒で。1つに決まらなければ止める。 */
const jobTimeoutMs = (file: string, job: string): number => {
  const jobs = readFileSync(join(workflows, file), 'utf8').split(/^(?= {2}[a-z][a-z0-9_-]*:\s*$)/m).filter((j) => j.startsWith(`  ${job}:`))
  expect(jobs, `${file} のジョブ ${job}`).toHaveLength(1)
  const values = [...(jobs[0] as string).matchAll(/^ {4}timeout-minutes: (\d+)\s*$/gm)].map((m) => Number(m[1]))
  expect(values, `${file} の ${job} の timeout-minutes`).toHaveLength(1)
  return (values[0] as number) * 60_000
}
/** CASE-01 を流すジョブの、待たないときの全体の実測の最長（ci.yml は 2026-12-22 の run 50980282282、screen-album.yml は 2026-12-23 の run 51279668948）。 */
const WITHOUT_WAIT_MS = { e2e: (14 * 60 + 16) * 1000, album: (15 * 60 + 6) * 1000 }
/** 実測の揺れと、通し試験が増える分の余裕。 */
const MARGIN_MS = 5 * 60_000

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

  it('Issue1002 待ちの最長に、待たないときのジョブ全体の実測と余裕5分を足しても、CASE-01 を流すジョブ（ci.yml の e2e、screen-album.yml の build）の持ち時間に収まる', () => {
    let longest = 0
    for (let s = 0; s < 24 * 3600; s += 1) {
      longest = Math.max(longest, waitBeforeDayChange(new Date(tokyo('2026-12-07', '00:00:00').getTime() + s * 1000)))
    }
    expect(longest).toBe((22 * 60 + 30) * 1000)
    expect(longest + WITHOUT_WAIT_MS.e2e + MARGIN_MS).toBeLessThanOrEqual(jobTimeoutMs('ci.yml', 'e2e'))
    expect(longest + WITHOUT_WAIT_MS.album + MARGIN_MS).toBeLessThanOrEqual(jobTimeoutMs('screen-album.yml', 'build'))
  })

  it('待つ処理を通さずに 23:40 より後で呼んだときは、黙って日付をまたがず止める', () => {
    expect(() => appointmentTimes(tokyo('2026-12-07', '23:41:00'))).toThrow()
    expect(appointmentTimes(tokyo('2026-12-07', '23:29:00'))).toEqual(['23:35', '23:40', '23:45'])
    expect(appointmentTimes(tokyo('2026-12-07', '09:52:00'))).toEqual(['10:00', '10:40', '11:45'])
  })
})
