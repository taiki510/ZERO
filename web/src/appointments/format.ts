// 予約の画面の表示の形（docs/specs/appointments.md 13.3・13.4・13.9）。
// 状態の文字は 6.1 の名前に合わせる（受付の「取消」と別の言葉「取り消し」にして、受付の取消と予約の取り消しを混ぜない。13.3）。
import { parseBirthDate } from '../patients/format'
import { formatServiceDate } from '../reception/format'
import type { AppointmentKind, AppointmentRow, AppointmentStatus, CancelReasonKind } from './api'

export const appointmentStatusLabels: Record<AppointmentStatus, string> = {
  booked: '予約済み',
  arrived: '来院',
  fulfilled: '受診済み',
  noshow: '来院せず',
  cancelled: '取り消し',
}

export const kindLabels: Record<AppointmentKind, string> = { consultation: '診察', test_only: '検査のみ', nutrition_guidance: '栄養指導' }

/** 取り消す理由の種類（7.1 の cancelReasonKind）。並びは画面の選択肢の順（13.8）。 */
export const cancelReasonLabels: Record<CancelReasonKind, string> = {
  patient_request: '患者の都合',
  clinic: '医療機関の都合',
  entered_in_error: '登録の誤り',
  other: 'その他',
}

export const cancelReasonOrder: readonly CancelReasonKind[] = ['patient_request', 'clinic', 'entered_in_error', 'other']

/** 開始〜終了（終了は開始＋長さを画面で足す。13.3）。日をまたぐ長さは 24 時を超えた時刻のまま出す。 */
export function timeRange(row: Pick<AppointmentRow, 'startTime' | 'durationMinutes'>): string {
  const m = /^(\d{2}):(\d{2})$/.exec(row.startTime)
  if (m === null) return row.startTime
  const end = Number(m[1]) * 60 + Number(m[2]) + row.durationMinutes
  const p = (n: number) => String(n).padStart(2, '0')
  return `${row.startTime}〜${p(Math.floor(end / 60))}:${p(end % 60)}`
}

/** 状態の列の文字と、注意の枠を付けるか（13.3 の表）。 */
export function statusCell(row: Pick<AppointmentRow, 'status' | 'overdue' | 'encounterMismatch' | 'cancelReasonKind'>): { text: string; attention: boolean } {
  if (row.encounterMismatch) return { text: `要確認：受付と食い違い（予約は${appointmentStatusLabels[row.status]}）`, attention: true }
  if (row.status === 'booked' && row.overdue) return { text: '要対応：予約日を過ぎて未処理（予約済み）', attention: true }
  if (row.status === 'cancelled') return { text: row.cancelReasonKind === null ? '取り消し' : `取り消し（${cancelReasonLabels[row.cancelReasonKind]}）`, attention: false }
  return { text: appointmentStatusLabels[row.status], attention: false }
}

export function physicianText(row: Pick<AppointmentRow, 'attendingPhysician'>): string {
  if (row.attendingPhysician === null) return '―'
  return row.attendingPhysician.displayName ?? '（名前のない職員）'
}

/** 予約の中身の1行（「2026/12/06（日）10:00〜10:15 内科 担当 架空 一郎 診察」）。本日なら日付の代わりに「本日」。 */
export function appointmentText(row: AppointmentRow, today: string | null): string {
  const day = today !== null && row.serviceDate === today ? '本日' : formatServiceDate(row.serviceDate)
  const physician = row.attendingPhysician === null ? '' : `　担当 ${physicianText(row)}`
  return `${day} ${timeRange(row)}　${row.department.name}${physician}　${kindLabels[row.kind]}`
}

/** 日付の入力（8桁の数字か YYYY/MM/DD）を YYYY-MM-DD にする。読めなければ null。 */
export function parseDateInput(value: string): string | null {
  const text = value.normalize('NFKC').trim()
  const m = /^(\d{4})(\d{2})(\d{2})$/.exec(text) ?? /^(\d{4})[/-](\d{1,2})[/-](\d{1,2})$/.exec(text)
  if (m === null) return null
  const y = Number(m[1])
  const mo = Number(m[2])
  const d = Number(m[3])
  const date = new Date(Date.UTC(y, mo - 1, d))
  if (y < 1900 || mo < 1 || mo > 12 || date.getUTCMonth() !== mo - 1 || date.getUTCDate() !== d) return null
  const p = (n: number) => String(n).padStart(2, '0')
  return `${y}-${p(mo)}-${p(d)}`
}

/** YYYY-MM-DD に日数を足す。 */
export function addDays(iso: string, days: number): string {
  const [y, m, d] = iso.split('-').map(Number)
  const date = new Date(Date.UTC(y, m - 1, d + days))
  return date.toISOString().slice(0, 10)
}

/** 時刻の入力（HH:MM か 4桁の数字）を HH:MM にする。読めなければ null。 */
export function parseTimeInput(value: string): string | null {
  const text = value.normalize('NFKC').trim()
  const m = /^(\d{1,2}):(\d{2})$/.exec(text) ?? /^(\d{2})(\d{2})$/.exec(text)
  if (m === null) return null
  const h = Number(m[1])
  const mi = Number(m[2])
  if (h > 23 || mi > 59) return null
  return `${String(h).padStart(2, '0')}:${String(mi).padStart(2, '0')}`
}

// 本人の確かめ（HZ-205。13.5・13.6）の照らし。画面だけのもので、サーバーには送らない。
export type BirthCheckState = 'empty' | 'match' | 'mismatch' | 'invalid'

/** 入力と患者の生年月日（YYYY-MM-DD）を照らす。 */
export function checkBirth(input: string, birthDate: string): BirthCheckState {
  const p = parseBirthDate(input)
  if (p.kind === 'empty') return 'empty'
  if (p.kind === 'error') return 'invalid'
  return p.iso === birthDate ? 'match' : 'mismatch'
}

