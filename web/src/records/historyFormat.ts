// 過去の記録（画面H）の表示の形（docs/specs/record-history.md）。
import type { HistoryProfession, HistoryRecordType } from './api'

export const professionLabels: Record<HistoryProfession, string> = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士' }
export const recordTypeLabels: Record<HistoryRecordType, string> = { physician_soap: '医師の記録（SOAP）' }

const tokyo = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })

/** 日時を「2026/12/04 10:05」の形にする（Asia/Tokyo）。読めなければそのまま。 */
export function formatDateTime(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  const get = (t: string) => tokyo.formatToParts(d).find((p) => p.type === t)?.value ?? ''
  return `${get('year')}/${get('month')}/${get('day')} ${get('hour').padStart(2, '0')}:${get('minute').padStart(2, '0')}`
}
