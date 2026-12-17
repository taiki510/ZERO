// 節I（保険・資格確認）の文を作る関数（docs/specs/insurance.md 13.3・13.4・13.8節）。部品から分け、同じ書き方を1か所に置く。
import { formatDate } from '../format'
import { formatDateTime } from '../../ui/format'
import { insuranceKindLabels, insuranceNumbers, methodLabels, periodText, relationshipLabels, validityLabels, validityOn, type Validity } from '../../reception/insuranceApi'
import type { InsuranceFieldKey, InsuranceFields, InsuranceKind, InsuranceVersion, InsuranceVerification, PatientInsurance } from './api'

export { insuranceKindLabels }

/** changedFields の符号と画面の言葉（13.8節の表）。表にない符号は「不明な項目（符号）」と出し、隠さない。 */
export const insuranceFieldLabels: Record<InsuranceFieldKey, string> = {
  insurerNumber: '保険者番号',
  insuredSymbol: '記号',
  insuredNumber: '番号',
  insuredBranch: '枝番',
  insuredRelationship: '本人・家族',
  payerNumber: '公費負担者番号',
  recipientNumber: '受給者番号',
  validFrom: '開始日',
  validTo: '終了日',
}

export function fieldLabel(code: string): string {
  return (insuranceFieldLabels as Record<string, string | undefined>)[code] ?? `不明な項目（${code}）`
}

/** 種類ごとに出す項目（主保険に公費の項目、公費に主保険の項目を出さない）。 */
export const kindFields: Record<InsuranceKind, readonly InsuranceFieldKey[]> = {
  medical: ['insurerNumber', 'insuredSymbol', 'insuredNumber', 'insuredBranch', 'insuredRelationship', 'validFrom', 'validTo'],
  public_expense: ['payerNumber', 'recipientNumber', 'validFrom', 'validTo'],
}

/** 項目の値を画面の文字にする（日付は YYYY/MM/DD、本人・家族は文字、値がなければ empty）。 */
export function fieldValueText(field: string, value: string | null, empty = '（空）'): string {
  if (value === null || value === '') return empty
  if (field === 'validFrom' || field === 'validTo') return formatDate(value)
  if (field === 'insuredRelationship') return relationshipLabels[value] ?? value
  return value
}

/** 保険の名前の番号の部分（13.3節）。 */
export const numbersOf = (kind: InsuranceKind, v: InsuranceFields) => insuranceNumbers(kind, v)

/** 期間の文字（13.3節）。 */
export const periodOf = (v: InsuranceFields) => periodText(v.validFrom, v.validTo)

/** 種類と番号と期間（ダイアログ・履歴の版の中身。13.3節）。 */
export const fullText = (kind: InsuranceKind, v: InsuranceFields) => `${insuranceKindLabels[kind]}　${numbersOf(kind, v)}　${periodOf(v)}`

/** 変わった項目の前 → 後（13.4節の「違う項目の出し方」）。 */
export function changesText(v: InsuranceVersion, before: InsuranceVersion | undefined): string {
  const fields = v.changedFields.length > 0 ? v.changedFields : []
  return fields
    .map((f) => {
      const key = f as InsuranceFieldKey
      const after = (v as Record<string, unknown>)[key]
      const prev = before === undefined ? null : (before as Record<string, unknown>)[key]
      return `${fieldLabel(f)}：${fieldValueText(f, typeof prev === 'string' ? prev : null)} → ${fieldValueText(f, typeof after === 'string' ? after : null)}`
    })
    .join('、')
}

/** 確かめ待ちの行の文（13.4節）：「第2版の訂正（番号：1234 → 1235）」、取消なら「取消」。 */
export function pendingLabel(v: InsuranceVersion, before: InsuranceVersion | undefined): string {
  if (v.changeKind === 'retracted') return '取消'
  const changes = changesText(v, before)
  return `第${v.version}版の訂正${changes === '' ? '' : `（${changes}）`}`
}

/** 版を古い順に並べる（履歴がなければ今の版だけ）。 */
export function versionsOldFirst(i: PatientInsurance): InsuranceVersion[] {
  const versions = i.history?.versions ?? [i.current]
  return [...versions].sort((a, b) => a.version - b.version)
}

/** 件の確かめ待ちの版（訂正・取消で、確かめ終わりのないもの）を古い順に（13.4節。1版1行）。 */
export function pendingVersions(i: PatientInsurance): InsuranceVersion[] {
  return versionsOldFirst(i).filter((v) => v.changeKind !== 'created' && v.reviewAcknowledgement === null)
}

/** 患者の保険の確かめ待ちの版の数（画面Cの知らせ。13.4節）。 */
export function pendingCount(list: readonly PatientInsurance[]): number {
  return list.reduce((n, i) => n + pendingVersions(i).length, 0)
}

export const staffName = (s: { displayName: string | null }) => s.displayName ?? '（職員）'

/** 最後の資格確認の行（13.4節）。確かめた日は応答の verifiedOn をそのまま出す（端末の時間帯で作らない）。 */
export function verificationText(v: InsuranceVerification | null): string {
  if (v === null) return '資格確認：記録なし'
  return `資格確認：${formatDate(v.verifiedOn)} ${methodText(v.method)}（${staffName(v.recordedBy)}）`
}

export function methodText(method: string): string {
  return (methodLabels as Record<string, string | undefined>)[method] ?? `不明な方法（${method}）`
}

/** 履歴の資格確認の行（13.4節）：「2026/12/10 電子資格確認（架空 事務子 2026/12/10 09:31 記録）」。 */
export function verificationHistoryText(v: InsuranceVerification): string {
  return `${formatDate(v.verifiedOn)} ${methodText(v.method)}（${staffName(v.recordedBy)} ${formatDateTime(v.recordedAt)} 記録）`
}

/** 医療機関の地域（Asia/Tokyo）の今日（YYYY-MM-DD）。端末の時間帯で作らない（HZ-144、13.4節）。 */
export function clinicToday(now: Date = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now)
}

/** 本日の判定（7.1節の規則を写した validityOn を、医療機関の地域の今日で当てる）。 */
export function todayValidity(v: InsuranceFields, now: Date = new Date()): { readonly validity: Validity; readonly text: string } {
  const validity = validityOn(v.validFrom, v.validTo, clinicToday(now))
  return { validity, text: validityLabels[validity] }
}

/** 履歴の版の種類（13.4節）：記録・訂正（変わった項目）・取消。 */
export function changeKindText(v: InsuranceVersion): string {
  if (v.changeKind === 'created') return '記録'
  if (v.changeKind === 'retracted') return '取消'
  return v.changedFields.length > 0 ? `訂正（${v.changedFields.map(fieldLabel).join('・')}）` : '訂正'
}
