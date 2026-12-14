// 追記の状態の文言（#548。docs/specs/record-addenda.md 9節。AddendaParts と試験が使う）。
import { staffName } from '../patients/api'
import { formatDateTime } from './historyFormat'
import type { AddendumEntry } from './api'

/** 追記の状態の印（ui-guidelines 4節の「追記」の語。画面の確認で文言を決める）。 */
export function addendumBand(a: AddendumEntry): string {
  if (a.voiding !== null) return `取消した追記（取消：${staffName(a.voiding.voidedBy)} ${formatDateTime(a.voiding.voidedAt)}　理由：${a.voiding.reason}）`
  const fin = a.finalizedBy !== null && a.finalizedAt !== null ? `確定：${staffName(a.finalizedBy)} ${formatDateTime(a.finalizedAt)}` : '確定'
  return a.versionNumber >= 2 ? `追記・訂正あり（第${a.versionNumber}版。${fin}）` : `追記（${fin}）`
}

/** AD-4：元を後で訂正したときの、追記が指す版の注意。 */
export function staleVersionNote(a: Pick<AddendumEntry, 'addendumOfVersionNumber'>, originalVersionNumber: number): string | null {
  return a.addendumOfVersionNumber < originalVersionNumber ? `第${a.addendumOfVersionNumber}版に対して書いた追記です（今は第${originalVersionNumber}版）` : null
}

/** 追記ではなく指示で入れるものの注意（AD-6。record-addenda.md 3.6）。 */
export const addendumBillingNote = '会計に関わる内容（行った検査・処方など）は、追記ではなく指示で入れてください。追記は会計に送られません。'

/** AD-3：有効な（取消していない、確定した）追記の件数の印。なければ null。元の記録の見出しの行とカードの中の両方に出す。 */
export function liveAddendaBadge(addenda: readonly Pick<AddendumEntry, 'status' | 'voiding'>[]): string | null {
  const n = addenda.filter((a) => a.status === 'finalized' && a.voiding === null).length
  return n > 0 ? `追記あり（${n}件）` : null
}

/**
 * AD-5 の文の、追記ごとの書き手と状態（「架空 医師の確定した追記」「あなたの追記の下書き」）。
 * 括弧の中に括弧を入れない（#548 の画面の確認の必須1）。
 */
export function liveAddendumWho(who: string, status: 'finalized' | 'draft'): string {
  return status === 'draft' ? `${who}の追記の下書き` : `${who}の確定した追記`
}

/** AD-5：有効な追記がある元の記録の取消を止めたときの文（record-addenda.md 9節）。 */
export function liveAddendaText(who: readonly string[]): string {
  return `この記録には有効な追記が${who.length}件あります（${who.join('、')}）。取消すには、追記を書いた医師が先に追記を取消（下書きなら破棄）してください。この記録はまだ取消されていません。`
}
