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
