// 過去の記録（画面H）の表示の形（docs/specs/record-history.md）。
import { formatDate } from '../ui/format'
import type { HistoryProfession, HistoryRecordType } from './api'

// 日時の書式は全画面で共通の関数（web/src/ui/format.ts。日本時間）を使う（#664）。
export { formatDateTime } from '../ui/format'

export const professionLabels: Record<HistoryProfession, string> = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士' }
export const recordTypeLabels: Record<HistoryRecordType, string> = { physician_soap: '医師の記録（SOAP）', nutrition_guidance: '栄養指導の記録', prescription: '処方', preinterview: '予診', 'lab-order': '検査の指示', 'nutrition-request': '栄養指導の依頼' }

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
