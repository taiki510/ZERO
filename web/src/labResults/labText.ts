// 検査結果の画面で使う文と選び方（部品のファイルから分けた関数。lab-results-review.md 13.3〜13.5）。
import type { FollowUpSummary } from '../labFollowUps/api'
import { formatDate, formatDateTime, formatTime } from '../ui'
import type { LabReportDetail, LabTable, LabValue } from './api'

/** 基準範囲の文（13.4 の表）。 */
export function referenceText(v: Pick<LabValue, 'referenceLow' | 'referenceHigh' | 'referenceText'>): string {
  if (v.referenceLow !== null && v.referenceHigh !== null) return `基準範囲 ${v.referenceLow}〜${v.referenceHigh}`
  if (v.referenceLow !== null) return `基準範囲 ${v.referenceLow} 以上`
  if (v.referenceHigh !== null) return `基準範囲 ${v.referenceHigh} 以下`
  if (v.referenceText !== null && v.referenceText !== '') return `基準 ${v.referenceText}`
  return '基準範囲なし'
}

/** 項目の名前の並び（「HbA1c ほか5項目」。13.7 の一覧の行・知らせ）。 */
export function itemsText(names: readonly string[]): string {
  if (names.length === 0) return '項目なし'
  return names.length === 1 ? names[0] : `${names[0]} ほか${names.length - 1}項目`
}

/** 取り込めていない訂正の理由の言葉（13.12 の表の右の列。13.4 の囲みと 13.7 の知らせで同じ言葉）。 */
export const blockedReasonText: Record<string, string> = {
  'identity-changed': '患者・検体の情報が前の報告と違っていた',
  'item-missing': '前の報告にあった項目が欠けていた',
  'date-regressed': '届いた日が前の報告より前だった',
  'blocked-by-other': '同じファイルの別の報告を取り込めなかった',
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
  // 見た値は、報告の項目の順（検査会社の順。detail.items の順）に並べる。報告にない項目は最後に（PR #874 の画面の確認の推奨）
  const order = new Map(detail.items.map((v, i) => [v.itemCode, i]))
  const sorted = [...last.versions].sort((a, b) => (order.get(a.itemCode) ?? Number.MAX_SAFE_INTEGER) - (order.get(b.itemCode) ?? Number.MAX_SAFE_INTEGER))
  const seen = sorted.map((v) => `${names.get(v.itemCode) ?? v.itemCode} 第${v.versionNumber}版`).join('、')
  return `確認の履歴：最後の確認 ${last.reviewedBy?.displayName ?? '不明な職員'}　${formatDateTime(last.reviewedAt)}${seen !== '' ? `（見た値：${seen}）` : ''}`
}

/** 409 already-reviewed の後の文（13.5。読み直した 7.2 の最後の確認から書く。UI-6-7）。 */
export function alreadyReviewedText(detail: LabReportDetail | null): string {
  const last = detail?.liveLink?.reviews.at(-1)
  if (last === undefined) return 'この報告は、先に確認済みになっています。確認済みにしていません。'
  if (last.byMe) return `この報告は、あなたが先に確認済みにしています（${formatTime(last.reviewedAt)}）。`
  return `別の医師（${last.reviewedBy?.displayName ?? '不明な職員'}）が先に確認済みにしました（${formatTime(last.reviewedAt)}）。`
}

/**
 * 結び付けが変わった知らせ（13.5 の表）。報告の並びの上に出すので、どの報告のことかを採取日で書く（読み直した後に別の報告が開いても
 * 「この報告」を取り違えない。PR #874 の動作確認の推奨）。
 */
export function linkChangedText(collectedOn: string): string {
  return `この報告（採取 ${formatDate(collectedOn)}）の結び付けが変わりました（取消か結び付け直し）。確認済みにしていません。`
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

/**
 * 確認し直す窓の、スクロールしても隠れない1行（13.7 の3）。対応の表は値の表の下にあり、項目が多いと窓の下に隠れて、あることも分からない（PR #1090 の画面 U1）。
 * 指示を読めていないときは、対応がないように見せない（HZ-573）。
 */
export function followUpsAboveText(items: readonly FollowUpSummary[] | null): string | null {
  if (items === null) return 'この報告への対応を読み込めていません。患者に伝えた後かもしれません。［やめる］で閉じ、［読み直す］を押して確かめてください。'
  if (items.length === 0) return null
  const unreadable = items.filter((f) => f.toldPatient === null).length
  return `この報告への対応：${items.length}件（患者に伝えた ${items.filter((f) => f.toldPatient === true).length}件${unreadable > 0 ? `、伝えたか読み込めない ${unreadable}件` : ''}）。値の表の下にあります。`
}
