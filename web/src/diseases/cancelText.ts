// 病名の取消の確かめの窓D5 の文（docs/specs/diseases-ui.md 14.3）。値はすべて取消の前の読みの応答と、画面X の受付から作る（DU-9・DU-10）。
// 「今日」は医療機関の地域の日付（Asia/Tokyo）で決める（UTC の日付や端末の地域の日付で決めない。HZ-152 の (b)）。
// 受付を指す札には、どこでも診療日を入れる。「本日」は診療日が今日のときだけ日付に添える（14.3 の「受付を指す札」）。
import { clinicToday } from '../patients/insurance/text'
import type { CancellationPreview } from './api'
import { formatDay, trimName } from './format'

export { clinicToday }

/** 取消の理由の上限（diseases.md 15.5.1。空白を除いた長さで数える）。 */
export const cancelReasonMax = 500

/** 操作している受付で付けた病名の札：「この受付（2026/12/10）」「この受付（2026/12/18・本日）」。 */
export function thisEncounterTag(serviceDate: string, today: string, extra: readonly string[] = []): string {
  return `この受付（${[formatDay(serviceDate), ...(serviceDate === today ? ['本日'] : []), ...extra].join('・')}）`
}

/** ほかの受付の札：「2026/12/10 の受付（操作している受付と別）」「2026/12/18 の受付（本日・診察中）」。 */
export function otherEncounterTag(serviceDate: string, today: string, notes: readonly string[] = []): string {
  const inner = [...(serviceDate === today ? ['本日'] : []), ...notes]
  return `${formatDay(serviceDate)} の受付${inner.length === 0 ? '' : `（${inner.join('・')}）`}`
}

/** 前からある病名の注意（14.3 の (a)〜(c)。当たる最初の1つ）。当たらなければ null。 */
export function olderDiseaseNotice(p: CancellationPreview, today: string): string | null {
  const created = formatDay(p.createdEncounter.serviceDate)
  if (!p.createdEncounter.createdInThisEncounter) return `${created} の受付で付いた病名です（操作している受付で付けた病名ではありません）。取消にすると、ほかの受付の版も含めて病名ごと外れます。`
  if (p.createdEncounter.serviceDate < today) return `${created} の受付で付いた病名です（今日付けた病名ではありません）。取消にすると、ほかの受付の版も含めて病名ごと外れます。`
  const others = Array.from(new Set(p.versions.filter((v) => v.encounterId !== p.encounterId).map((v) => formatDay(v.serviceDate))))
  if (others.length > 0) return `ほかの受付（${others.join('、')}）で変えた版がある病名です。取消にすると、その版も含めて病名ごと外れます。`
  return null
}

export const noAddableNotice = 'この患者には、病名を付けられる受付（受付済み・診察中）がありません。誤って取消にすると、次の受付まで付け直せません。'

/** 送った受付の注意（受付の日を「、」で並べる。数は出さない。14.9）。送っていなければ null。 */
export function sentNotice(p: CancellationPreview): string | null {
  if (p.sentEncounters.length === 0) return null
  return `会計連携で送られています（${p.sentEncounters.map((s) => `${formatDay(s.serviceDate)} の受付`).join('、')}）。取消にすると、その受付に「送った後に変わった」の印が付きます。`
}

export const olderAckText = '前の日・ほかの受付の版がある病名を、その版も含めて病名ごと取消にすることを確かめた'
export const noAddableAckText = '付け直せる受付がなく、誤って取消にすると次の受付まで付け直せないことを確かめた'

/** 要る確かめのチェック（最大2つ。DU-10：取消の前の読みの値で決める）。 */
export function requiredAcks(p: CancellationPreview, today: string): { older: boolean; noAddable: boolean } {
  return { older: olderDiseaseNotice(p, today) !== null, noAddable: p.addableEncounters.length === 0 }
}

/** 確定できない理由（UI-5-7。足りないものだけ）。なければ null。 */
export function cancelBlockers(input: { cause: string | null; reason: string; missingAcks: number }): string | null {
  const r = trimName(input.reason)
  const empty: string[] = []
  if (input.cause === null) empty.push('区分')
  if (r === '') empty.push('理由')
  const parts: string[] = []
  if (empty.length > 0) parts.push(`${empty.join('と')}が未入力です。`)
  if (r.length > cancelReasonMax) parts.push(`理由が${cancelReasonMax}文字を超えています。`)
  if (input.missingAcks > 0) parts.push(`確かめのチェックが${input.missingAcks}つ入っていません。`)
  return parts.length === 0 ? null : `確定できない理由：${parts.join('')}`
}
