// 記録の下書きの一覧の文（docs/specs/unfinalized-records.md 12.3〜12.5）。
import { formatDateOf } from '../ui'
import { NUTRITION_GUIDANCE, PHYSICIAN_ADDENDUM, PHYSICIAN_SOAP, type AnyDraftRow, type DraftFacts, type DraftList } from './api'

const typeNames: Readonly<Record<string, string>> = { [PHYSICIAN_SOAP]: '医師の記録', [PHYSICIAN_ADDENDUM]: '追記', [NUTRITION_GUIDANCE]: '栄養指導の記録' }
/** 種類ごとの、書く権限と、その権限を持つ職種の名前。 */
const writers: Readonly<Record<string, { readonly permission: string; readonly role: string }>> = {
  [PHYSICIAN_SOAP]: { permission: 'record.physician.write', role: '医師' },
  [PHYSICIAN_ADDENDUM]: { permission: 'record.physician.write', role: '医師' },
  [NUTRITION_GUIDANCE]: { permission: 'record.nutrition.write', role: '管理栄養士' },
}

export const typeText = (recordType: string): string => typeNames[recordType] ?? `不明な種類（${recordType}）`

/** 開けない理由（開けるなら null）。職種を戻すことは勧めない（HZ-810）。表示の補助で、許可はサーバー。 */
export function cannotOpenText(recordType: string, permissions: readonly string[]): string | null {
  const writer = writers[recordType]
  if (writer === undefined) return '開けない理由：この種類の記録を開く画面が見つかりません。ブラウザでこのページを読み込み直してください。'
  if (permissions.includes(writer.permission)) return null
  return `開けない理由：${typeText(recordType)}は、${writer.role}の職種がないと開けません。確定も破棄もできないので、管理者に伝えて、そのまま残しておいてください。`
}

export const stateText = (versionNumber: number): string => (versionNumber === 1 ? '下書き' : `訂正の下書き（第${versionNumber}版）`)
/** 訂正の途中は、ほかの職員が今も前の版を読んでいる（新しい記録の書き残しと同じ重さに見せない。HZ-122・HZ-184）。 */
export const stillReadText = (r: DraftFacts): string | null => (r.versionNumber === 1 ? null : `今の${r.recordType === PHYSICIAN_ADDENDUM ? '追記' : '記録'}は第${r.versionNumber - 1}版のまま`)

/** 時点の、医療機関の地域（日本時間）の日付（YYYY-MM-DD）。 */
export const clinicDateOf = (at: string): string => formatDateOf(at).replaceAll('/', '-')
/** 診療の日が受付の日と違うか。追記は書き始めた日が入るのがふつうなので、見ない。 */
export const isOtherDay = (r: DraftFacts): boolean => r.recordType !== PHYSICIAN_ADDENDUM && clinicDateOf(r.clinicalAt) !== r.serviceDate

export const emptyListText = '確定していない記録の下書きはありません。'
export const notListedText = 'ここに出ないもの：まだ書き始めていない記録、保存できていない入力、処方・文書などの下書き。'

/** 見出しの件数。一部だけのときの「うち」は、読んだ分の中の数でしかないので出さない。 */
export function headText(list: DraftList<DraftFacts>, cannotOpen: number): string {
  const corrections = list.items.filter((r) => r.versionNumber > 1).length
  const parts = list.truncated ? [] : [...(corrections > 0 ? [`うち訂正の下書き ${corrections}件`] : []), ...(cannotOpen > 0 ? [`うち今の職種では開けない ${cannotOpen}件`] : [])]
  return `${list.total}件${parts.length === 0 ? '' : `（${parts.join('、')}）`}`
}

export const truncatedText = (list: DraftList<unknown>): string =>
  `診療の日時の古い ${list.items.length}件だけを出しています（全部で ${list.total}件）。新しい ${list.total - list.items.length}件は出ていません。`

export const authorText = (a: AnyDraftRow['author']): string => `${a.displayName}（${a.userId}）`

const usageNames: Readonly<Record<string, string>> = { suspended: '利用停止中', disabled: '無効' }
/** 書いた人が今は確定できない理由。 */
export const cannotFinalizeText = (r: AnyDraftRow): string => (r.author.usageStatus === 'active' ? `${writers[r.recordType]?.role ?? '書く'}の職種を外れています` : (usageNames[r.author.usageStatus] ?? `不明な状態（${r.author.usageStatus}）`))
