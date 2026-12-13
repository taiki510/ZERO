// 過去の記録（画面H）の表示の形（docs/specs/record-history.md）。
import type { HistoryProfession, HistoryRecordType } from './api'

export const professionLabels: Record<HistoryProfession, string> = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士' }
export const recordTypeLabels: Record<HistoryRecordType, string> = { physician_soap: '医師の記録（SOAP）', prescription: '処方', preinterview: '予診', 'lab-order': '検査の指示' }

const tokyo = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })

/** 日時を「2026/12/04 10:05」の形にする（Asia/Tokyo）。読めなければそのまま。 */
export function formatDateTime(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  const get = (t: string) => tokyo.formatToParts(d).find((p) => p.type === t)?.value ?? ''
  return `${get('year')}/${get('month')}/${get('day')} ${get('hour').padStart(2, '0')}:${get('minute').padStart(2, '0')}`
}

/** 「2026-12-05」を「2026/12/05」にする。 */
function formatDate(date: string): string {
  return date.replaceAll('-', '/')
}

/**
 * いま一覧に当てている絞り込みの条件を文字にする（UI-6-10。欄の値ではなく、一覧を読んだときの条件を出す）。
 * 例：「職種 看護師、診療の日 2026/01/01〜2026/01/31」。何も絞っていなければ null。
 */
export function describeHistoryFilter(filter: { profession: HistoryProfession | ''; recordType: HistoryRecordType | ''; from: string; to: string; includeVoided?: boolean }): string | null {
  const parts: string[] = []
  if (filter.profession !== '') parts.push(`職種 ${professionLabels[filter.profession]}`)
  if (filter.recordType !== '') parts.push(`記録の種類 ${recordTypeLabels[filter.recordType]}`)
  if (filter.from !== '' || filter.to !== '') parts.push(`診療の日 ${filter.from === '' ? '' : formatDate(filter.from)}〜${filter.to === '' ? '' : formatDate(filter.to)}`)
  if (filter.includeVoided === true) parts.push('取消を含む')
  return parts.length === 0 ? null : parts.join('、')
}
