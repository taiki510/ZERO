// 検査結果の画面で使う文と選び方（部品のファイルから分けた関数。lab-results-review.md 13.3〜13.5）。
import { formatDateTime, formatTime } from '../ui'
import type { LabReportDetail, LabTable, LabValue } from './api'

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

/**
 * 確認の履歴（13.4 の「項目の後に出すもの」）：「確認の履歴：なし」か、最後の確認の医師・日時と見た値の版。状態によらず「確認済み」の言葉を使わない
 * （訂正で未確認に戻った報告で、確認済みと読ませない。REQ-604 の6）。
 */
export function reviewHistoryLine(detail: LabReportDetail): string {
  const last = detail.liveLink?.reviews.at(-1)
  if (last === undefined) return '確認の履歴：なし'
  const names = new Map(detail.items.map((v) => [v.itemCode, v.itemName]))
  const seen = last.versions.map((v) => `${names.get(v.itemCode) ?? v.itemCode} 第${v.versionNumber}版`).join('、')
  return `確認の履歴：最後の確認 ${last.reviewedBy?.displayName ?? '不明な職員'}　${formatDateTime(last.reviewedAt)}${seen !== '' ? `（見た値：${seen}）` : ''}`
}

/** 409 already-reviewed の後の文（13.5。読み直した 7.2 の最後の確認から書く。UI-6-7）。 */
export function alreadyReviewedText(detail: LabReportDetail | null): string {
  const last = detail?.liveLink?.reviews.at(-1)
  if (last === undefined) return 'この報告は、先に確認済みになっています。確認済みにしていません。'
  if (last.byMe) return `この報告は、あなたが先に確認済みにしています（${formatTime(last.reviewedAt)}）。`
  return `別の医師（${last.reviewedBy?.displayName ?? '不明な職員'}）が先に確認済みにしました（${formatTime(last.reviewedAt)}）。`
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
