// 検査結果の画面で使う文と選び方（部品のファイルから分けた関数。lab-results-review.md 13.3〜13.5）。
import { formatTime } from '../ui'
import type { LabTable, LabValue } from './api'

/** 基準範囲の文（13.4 の表）。 */
export function referenceText(v: Pick<LabValue, 'referenceLow' | 'referenceHigh' | 'referenceText'>): string {
  if (v.referenceLow !== null && v.referenceHigh !== null) return `基準範囲 ${v.referenceLow}〜${v.referenceHigh}`
  if (v.referenceLow !== null) return `基準範囲 ${v.referenceLow} 以上`
  if (v.referenceHigh !== null) return `基準範囲 ${v.referenceHigh} 以下`
  if (v.referenceText !== null && v.referenceText !== '') return `基準 ${v.referenceText}`
  return '基準範囲なし'
}

export function correctionText(v: Pick<LabValue, 'correctionState' | 'versionNumber'>): string | null {
  if (v.correctionState === 'corrected') return `訂正あり（第${v.versionNumber}版）`
  if (v.correctionState === 'added-by-correction') return '訂正で追加'
  return null
}

/** 確認の後の完了の知らせ（13.5 の「確認の後」）。 */
export function doneText(at: string): string {
  return `確認済みにしました（${formatTime(at)}）。`
}

/** 13.3 の「タブを開いたときに開く報告」：未確認があれば、検査会社の緊急の印を含むもの → 採取日の古い順 → 報告日の古い順の先頭。なければ採取日がいちばん新しい報告。 */
export function chooseForExam(table: LabTable): string | null {
  const pending = table.reports.filter((r) => r.reviewState !== 'reviewed')
  if (pending.length > 0) {
    const sorted = [...pending].sort(
      (a, b) =>
        Number(b.hasUrgentFlag) - Number(a.hasUrgentFlag) ||
        a.collectedOn.localeCompare(b.collectedOn) ||
        a.reportedOn.localeCompare(b.reportedOn),
    )
    return sorted[0].reportId
  }
  return newestReport(table)
}

/** 採取日がいちばん新しい報告。 */
export function newestReport(table: LabTable): string | null {
  return [...table.reports].sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))[0]?.reportId ?? null
}
