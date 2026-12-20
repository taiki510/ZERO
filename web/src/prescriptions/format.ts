// 処方の画面の文（docs/specs/prescriptions-ui.md 4.3・4.5・5・6節）。量はいつも「基準・数値・単位」を並べて出す。
import type { Availability, ReviewQuantity, RxLine, Timing } from './api'
import { timingLabels } from './api'

export const perLabels = { once: '1回量', daily: '1日量' } as const
export const substanceLabels = { product: '製剤量', ingredient: '成分量' } as const

/** 変換できない理由（4.3節。空欄にしない）。 */
export const notConvertibleLabels: Record<string, string> = {
  'varies-by-timing': '変換できない（時点ごとに量が違う）',
  'usage-has-no-daily-count': '変換できない（頓用で1日の回数がない）',
  'not-exactly-divisible': '変換できない（割り切れない）',
  'no-strength': '変換できない（含量がない）',
  'unit-mismatch': '変換できない（単位が合わない）',
  'no-target-unit': '変換できない（換算の先の単位がない）',
  incomplete: '量が揃っていません',
}

/** 保存の 400 の符号ごとの文（4.3節の表）。 */
export function lineErrorText(code: string, allowedDecimals: number | null): string {
  switch (code) {
    case 'comma-not-allowed':
      return '「,」は使えません。小数点は「.」で入れてください（例：1.5）'
    case 'not-a-number':
      return '数字で入れてください（例：1.5。「.5」ではなく「0.5」）'
    case 'not-positive':
      return '0 は入れられません'
    case 'too-many-decimals':
      return allowedDecimals === 0 ? 'この単位は整数で入れてください。丸めずに、入れ直してください' : `この単位は小数 ${allowedDecimals ?? '?'} 桁までです。丸めずに、入れ直してください`
    case 'not-a-positive-integer':
      return '日数・回数は 1〜999 の整数で入れてください'
    case 'unit-not-allowed':
      return 'この薬に使えない単位です。単位を選び直してください'
    case 'dose-basis-mismatch':
      return '量の基準と単位が合いません。単位を選び直してください'
    case 'dose-incomplete':
      return '量・単位・基準のどれかが空です'
    case 'timing-not-in-usage':
      return '選んだ用法にない時点の量があります'
    case 'drug-not-in-master':
      return 'この薬は薬の一覧にありません。選び直してください'
    case 'usage-not-in-master':
      return 'この用法は用法の一覧にありません。選び直してください'
    case 'duration-kind-mismatch':
      return '日数・回数の種類が用法と合いません'
    case 'total-unit-not-allowed':
      return 'この薬の投与総量に使えない単位です。単位を選び直してください'
    case 'total-incomplete':
      return '投与総量は数と単位の両方を入れてください'
    case 'as-needed-requires-once':
      return '頓用の量は1回量で入れてください'
    case 'as-needed-requires-times':
      return '頓用は回数で入れてください'
    default:
      return '入力を確かめてください'
  }
}

/** 写した行の「選び直しが要る」印（4.5節）。 */
export const availabilityLabels: Record<Exclude<Availability, 'ok'>, string> = {
  'drug-unavailable': '選び直しが要る：この薬は今の一覧で使えません（販売中止など）',
  'usage-unavailable': '選び直しが要る：この用法は今の一覧で使えません',
  'release-outdated': '選び直しが要る：薬・用法の一覧の版が変わりました。選び直してください',
}

export function timedText(doses: readonly { readonly timing: Timing; readonly amount: string }[], unitLabel: string): string {
  return doses.map((d) => `${timingLabels[d.timing]} ${d.amount}${unitLabel}`).join('・')
}

/** review の量を文にする（基準の名前は列の見出しで読むので、ここでは数値・単位・製剤量か成分量か）。 */
export function quantityText(q: ReviewQuantity): string {
  if (q.kind === 'none') return notConvertibleLabels[q.reason] ?? '変換できない'
  if (q.kind === 'timed') return `時点ごと ${timedText(q.doses, q.unitLabel)}（${substanceLabels[q.substance]}）`
  return `${q.amount}${q.unitLabel}（${substanceLabels[q.substance]}）`
}

/** 投与総量（いつも製剤量。prescription-slips.md 17.11 の「3キット（製剤量）」）。 */
export function totalText(total: { readonly amount: string; readonly unitLabel: string }): string {
  return `${total.amount}${total.unitLabel}（製剤量）`
}

/** 投与総量が要るのにないときの理由（確定できない理由。サーバーの totalQuantityCause）。 */
export function totalMissingText(cause: string | null): string {
  switch (cause) {
    case 'reselect-current-drug':
      return '投与総量の単位がない古い一覧の薬です。今の一覧の薬を選び直して、投与総量を入れてください'
    case 'master-update-required':
      return '医薬品マスタにこの薬の投与総量の単位がありません。マスタの更新が要ります（管理者に連絡してください）'
    default:
      return '投与総量（製剤量）が入っていません'
  }
}

/** review の止める理由の1つを文にする（行の番号は呼ぶ側で付ける）。 */
export function blockingText(code: string, cause: string | null, availability: Availability | null): string {
  if (code === 'incomplete') return '量・用法・日数のどれかが空です'
  if (code === 'total-quantity-missing') return totalMissingText(cause)
  return availability !== null && availability !== 'ok' ? availabilityLabels[availability] : '選び直しが要ります'
}

export function durationText(kind: 'days' | 'times', value: string): string {
  return kind === 'days' ? `${value}日分` : `${value}回分`
}

/** 処方の1行を1つの文にする（薬・量・用法・日数）。 */
export function lineSummary(l: RxLine): string {
  const dose = l.dose === null ? '量なし' : l.dose.mode === 'uniform' ? `${perLabels[l.dose.per]} ${l.dose.amount}${l.unitLabel ?? l.dose.unit}` : `時点ごと ${timedText(l.dose.doses, l.unitLabel ?? l.dose.unit)}`
  const total = l.total === null ? '' : ` 投与総量 ${totalText(l.total)}`
  return `${l.drugName} ${dose} ${l.usageName ?? ''} ${l.duration === null ? '' : durationText(l.duration.kind, l.duration.value)}${total}`.trim()
}
