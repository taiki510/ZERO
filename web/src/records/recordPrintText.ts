// 記録の版の印刷の窓の文（docs/specs/documents.md 20.11、#550 の画面の設計）。紙と同じ事実は、紙と同じ言葉で書く（PaperSheet.cs の PaperTexts）。
import type { PatientDetail } from '../patients/api'
import { formatDate, formatDateOf, formatPatientNumber } from '../ui'
import type { VersionRow, Voiding } from './api'
import type { PrintedPaper } from './recordPrintApi'
import type { Quotation } from './quotations'

/** 記録の種類の名前。知らない種類も「記録」と読めるように出し、ほかの種類に読み替えない。 */
export function recordName(recordType: string): string {
  if (recordType === 'physician_soap') return '診察の記録'
  if (recordType === 'physician_addendum') return '診察の記録の追記'
  if (recordType === 'nutrition_guidance') return '栄養指導の記録'
  return `不明な種類の記録（${recordType}）`
}

/** 紙の題と同じ言葉（種類と、書いた職種）。 */
export function recordTitle(recordType: string): string {
  if (recordType === 'physician_soap' || recordType === 'physician_addendum') return `${recordName(recordType)}（医師）`
  return recordType === 'nutrition_guidance' ? `${recordName(recordType)}（管理栄養士）` : recordName(recordType)
}

/** 版の状態。紙の写しの枠から「写し」を除いた文と同じにする（最新の版は、すぐ次の版でなく一番新しい版）。取消を先に見る。 */
export function printStateText(v: Pick<VersionRow, 'versionNumber' | 'status'>, voiding: Voiding | null, latest: number): string {
  const replaced = v.versionNumber < latest ? `第${latest}版に置き換え` : null
  if (voiding !== null || v.status === 'voided') {
    const at = voiding !== null && !Number.isNaN(Date.parse(voiding.voidedAt)) ? formatDateOf(voiding.voidedAt) : null
    if (at === null) return replaced === null ? '取消' : `取消（この版は${replaced}）`
    return replaced === null ? `取消（${at}）` : `取消（${at}。この版は${replaced}）`
  }
  return replaced === null ? '最新' : `訂正済み（${replaced}）`
}

/** 引用した検査結果の名指し（項目の名前と採取日）。 */
export function labName(q: Quotation): string {
  return `${q.itemName}　採取 ${q.collectedOn === null ? '不明' : formatDate(q.collectedOn)}`
}

/** 刷る前に読む知らせの1行（スクロールしない所に出す）。2件からは、先頭と件数。 */
export function beforePrintText(quotations: readonly Quotation[]): string {
  const rest = quotations.length - 1
  return `印刷の前に読む知らせが${quotations.length}件あります（${labName(quotations[0])}${rest > 0 ? ` ほか ${rest}件` : ''}）。`
}

/** 確定の後に変わった登録の項目（紙の頭と同じ事実。値は出さない）。 */
export function registrationChangeTexts(changed: { readonly name: boolean; readonly birthDate: boolean }): readonly string[] {
  return [
    ...(changed.name ? ['確定の後に、氏名の登録が変わりました。紙には、確定したときの氏名が載ります。'] : []),
    ...(changed.birthDate ? ['確定の後に、生年月日の登録が変わりました。紙には、確定したときの生年月日が載ります。'] : []),
  ]
}

/** 応答の紙が、窓で確かめた患者・版のものか。応答に患者と記録の ID はないので、紙に刷る患者番号と版で照らす。 */
export function paperMatches(paper: PrintedPaper, patient: PatientDetail, versionNumber: number): boolean {
  const reference = `患者番号 ${formatPatientNumber(patient.patientNumber)}`
  return paper.pages.every((p) => p.referenceText === reference && p.versionText === `第${versionNumber}版`)
}

/** 窓で見た版の状態と、紙に出た状態（写しの枠の文）が違えば、刷った後に出す知らせ。同じなら null（窓を開いている間の訂正・取消。20.11）。 */
export function paperStateNotice(paper: PrintedPaper, seen: string): string | null {
  const { copyText } = paper.pages[0]
  return copyText === null || copyText === `写し　${seen}` ? null : `刷る間に、版の状態が変わりました。紙には「${copyText}」と出ています。この版を渡してよいか確かめてください。`
}

export const texts = {
  unknown: '印刷の記録ができたか分かりません。紙は出ていません。',
  /** 結果が分からない後の送り直しが断られた。最初の送信のことは、断られても分からないまま。 */
  firstUnknown: '最初に送った印刷の記録ができたかは、分かりません。',
  changed: '刷る内容が変わりました。もう一度確かめてください。',
  acknowledge: '別の患者の値が載ることを確かめ、写しが要ると判断した',
  sameSpecimen: '同じ検体かもしれない別の報告で、この患者との結び付けが取り消されたことがあります。取消の理由は、結果を開くと読めます。',
  unreviewed:
    '紙は出ていません。次の検査結果を、医師がまだ確認していません。この結果か、同じ検体かもしれない別の結果で、この患者との結び付けが取り消されたことがあるため、確認するまで印刷できません。',
  unreviewedAfter: '確認すると、この結果は、確認する医師の「未確認の結果」から消えます。',
  unreadable: '引用した検査結果の元を読めないため、この版を印刷できません。',
  mismatch: '開いている患者と、この記録の患者か受付が合わないため、紙を出しませんでした。窓を閉じ、患者を開き直してください。',
  otherPaper: '開いている患者か版と違う紙が返ったため、紙を出しませんでした。窓を閉じ、患者を開き直してください。',
  denied: 'この操作の権限がありません。必要なら管理者に頼んでください。紙は出ていません。',
  declined: 'この患者を開く理由を選んでいないため、紙は出ていません。',
  gone: 'この版を読めなかったため、紙は出ていません。窓を閉じ、過去の記録を開き直してください。',
  rejected: 'この内容では送れなかったため、紙は出ていません。窓を閉じ、版を開き直してください。',
} as const
