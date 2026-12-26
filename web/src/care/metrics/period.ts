// 集計の期間（docs/specs/care-metrics.md 14.4）：前後の月への移動と、期間の欄の検証。
import { slashDate } from '../text'

export type Period = { readonly from: string; readonly to: string }
export type Errors = { readonly from: string | null; readonly to: string | null }

const iso = (y: number, m: number, d: number) => new Date(Date.UTC(y, m - 1, d)).toISOString().slice(0, 10)

/** 始まりの月から delta か月動かした月。今月なら終わりは今日。先の月は null。 */
export function monthFrom(from: string, delta: number, now: string): Period | null {
  const [y, m] = from.split('-').map(Number) as [number, number]
  const start = iso(y, m + delta, 1)
  if (start > now) return null
  const end = iso(y, m + delta + 1, 0)
  return { from: start, to: end > now ? now : end }
}

/** 期間の欄の日付（2026/11/01 の形）。実在しない日は null。 */
function readDay(text: string): string | null {
  const m = /^\s*(\d{4})[/-](\d{1,2})[/-](\d{1,2})\s*$/.exec(text)
  if (m === null) return null
  const [y, mo, d] = [Number(m[1]), Number(m[2]), Number(m[3])]
  const made = iso(y, mo, d)
  return made === `${m[1]}-${String(mo).padStart(2, '0')}-${String(d).padStart(2, '0')}` ? made : null
}

export function checkPeriod(fromText: string, toText: string, now: string): { period: Period } | { errors: Errors } {
  const from = readDay(fromText)
  const to = readDay(toText)
  const form = (name: string) => `${name}は 2026/11/01 の形で入れてください。`
  if (from === null || to === null) return { errors: { from: from === null ? form('始まりの日') : null, to: to === null ? form('終わりの日') : null } }
  if (from < '2000-01-01') return { errors: { from: '始まりの日は 2000/01/01 からの日で入れてください。', to: null } }
  if (to > now) return { errors: { from: null, to: `終わりの日は今日（${slashDate(now)}）までの日で入れてください。` } }
  if (to < from) return { errors: { from: null, to: '終わりの日は、始まりの日と同じか、後の日で入れてください。' } }
  if ((Date.parse(to) - Date.parse(from)) / 86400000 + 1 > 366) return { errors: { from: null, to: '期間は366日以内で入れてください。' } }
  return { period: { from, to } }
}
