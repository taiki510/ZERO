// 記録の訂正・取消・版の表示の文（#422。docs/specs/record-corrections.md 16.3・16.8）。部品（CorrectionParts.tsx）と画面が使う。
import { staffName } from '../patients/api'
import { formatDateTime } from './historyFormat'
import type { VersionRow, Voiding } from './api'

/** 取消・破棄・訂正の理由の上限（record-corrections.md 5.3）。 */
export const reasonMaxLength = 500

/** 訂正の理由の欄の注意（理由は記録に残り、版を読む人の全員に見える。documents.md 20.10）。 */
export const correctionReasonCaution = 'ほかの患者の氏名・患者IDは書かないでください'

/** 理由が空・空白だけ（全角の空白を含む）か。 */
export function blankReason(reason: string): boolean {
  return reason.trim() === ''
}

/** 取消の帯の文（RC-5）。 */
export function voidingBand(voiding: Voiding): string {
  return `取消した記録です。有効な記録ではありません（取消：${staffName(voiding.voidedBy)} ${formatDateTime(voiding.voidedAt)}　理由：${voiding.reason}）`
}

/** 版の状態の文（16.3）。 */
export function versionStatusText(v: VersionRow, all: readonly VersionRow[]): string {
  if (v.status === 'current') return v.versionNumber >= 2 ? '最新（訂正あり）' : '最新'
  if (v.status === 'voided') return '取消（この版のときに取消）'
  const by = all.find((x) => x.versionId === v.supersededByVersionId)
  return by === undefined ? '訂正済み' : `訂正済み（第${by.versionNumber}版に置き換え）`
}

/** 版の番号と状態の帯（開いた版の中身の上にいつも出す。16.3）。 */
export function versionBand(v: VersionRow, all: readonly VersionRow[]): string {
  return `第${v.versionNumber}版　${versionStatusText(v, all)}`
}
