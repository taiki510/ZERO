// 栄養指導の依頼の言葉（docs/specs/lab-orders-and-nutrition-requests.md 14.2・14.7・14.8）。一覧（NW1）・依頼（NQ1）・医師の面・過去の記録で同じ言葉を使う。
import type { StaffRef } from '../patients/api'
import type { Acceptance } from './api'
import { formatDateOf, formatDateTime, formatTime } from '../ui'

/**
 * 見える文字が1つでもあるか（6.7節の「空」の判定）。空白・制御文字・書式文字（ノーブレークスペース、ゼロ幅の空白など）だけなら空とみなす。
 * サーバーの入口（NutritionRequestsEndpoints.HasVisibleText）と同じ集まり。「記載なし」と、目的・取消の理由の「書いてください」に使う。
 */
export function hasVisibleText(text: string): boolean {
  return /[^\p{White_Space}\p{Cc}\p{Cf}]/u.test(text)
}

export const notWritten = '記載なし'

export const staffName = (s: StaffRef | null): string => s?.displayName ?? '不明な職員'

/** 月日と時刻（一覧の2段目など、年を省いてよいところ）。 */
export const shortDateTime = (at: string): string => formatDateTime(at).slice(5)

/** 応答の時点と同じ日なら時刻だけ、別の日なら月日も付ける（別の日の「10:32」を今日と読まない）。 */
export const timeOrDate = (at: string, now: string | Date): string => (formatDateOf(at) === formatDateOf(now) ? formatTime(at) : shortDateTime(at))

export const causeLabels: Record<string, string> = { mixup: '取り違え（別の患者・別の受付に確定した）', other: 'その他' }
export const causeText = (cause: string): string => causeLabels[cause] ?? `不明な区分（${cause}）`

/** 札を決める材料。一覧の record と、NQ1・医師の面の records を、同じ形にそろえて渡す。 */
export type StateInput = {
  readonly cancelled: boolean
  readonly accepted: boolean
  readonly acknowledged: boolean
  /** none・drafting・finalized。知らない値もそのまま渡す（「記録なし」に落とさない）。 */
  readonly recordState: string
  readonly finalizedCount: number
}

export type RequestStateKind = 'acknowledged' | 'awaitsAck' | 'voided' | 'recorded' | 'drafting' | 'waiting' | 'accepted' | 'unknown'
export type RequestState = { readonly kind: RequestStateKind; readonly text: string }

/** 依頼の状態の札（14.7。上から順に、最初に当たるもの）。 */
export function requestState(r: StateInput): RequestState {
  if (r.cancelled) {
    if (r.acknowledged) return { kind: 'acknowledged', text: '取消（確かめ済み）' }
    return r.accepted ? { kind: 'awaitsAck', text: '取消（確かめ待ち）' } : { kind: 'voided', text: '取消' }
  }
  if (r.recordState === 'finalized') return { kind: 'recorded', text: `記録あり（${r.finalizedCount}件）` }
  if (r.recordState === 'drafting') return { kind: 'drafting', text: '引き受け済み（記録中）' }
  if (!r.accepted) return { kind: 'waiting', text: '引き受け待ち' }
  if (r.recordState === 'none') return { kind: 'accepted', text: '引き受け済み（記録なし）' }
  return { kind: 'unknown', text: `不明な状態（${r.recordState}）` }
}

/** 取り消された依頼を開いたときの注意（14.5）。過去の記録でも同じ文を出す。 */
export const voidedText = 'この依頼は取り消されています。この依頼の内容で指導しないでください。'

// ---- 医師の面（14.6） ----

export const maxTextLength = 1000
export const maxReasonLength = 500

/** 文字数（サーバーと同じく、絵文字などの組も1文字と数える）。 */
export const lengthOf = (text: string): number => [...text].length

/** 引き受けた管理栄養士に直接伝える文（取消の窓と、取消の後の知らせ）。引き受けが別の日なら月日も付ける。 */
export const tellText = (a: Acceptance, now: string | Date): string =>
  `この依頼は、${staffName(a.acceptedBy)}（管理栄養士）が引き受けています（${timeOrDate(a.acceptedAt, now)}）。管理栄養士の画面は、読み直すまで前の内容のままです。取消したことを、直接伝えてください。`

/** 出し直しの文（区分「取り違え」のときだけ。検査の指示の lab-orders-ui.md 6節と同じ形）。 */
export const reissueTexts: readonly string[] = [
  '取消は、正しい患者への依頼ではありません。正しい患者への栄養指導の依頼は、まだ出ていません。',
  '正しい患者に今日の受付があり、記録の確定の前（「診察終了」の前）なら、その受付の依頼の面から新しく出してください。',
  '今日の受付がない、または記録を確定した後なら、ZERO の中では出し直せません。ZERO の外で控え、次の受診のときに出してください。',
]

/**
 * 記録がある依頼を取消せない理由と、次にすること（nutrition-records.md 15.10）。条件を先に書くのは、「もう要らない」だけの取消のために、
 * 正しく行った指導の記録まで取消させないため。authors は生きている記録と書きかけの書き手（分からなければ名前を出さない）。
 */
export function hasRecordsText(authors: readonly StaffRef[]): string {
  const names = [...new Set(authors.map(staffName))].join('、')
  return `栄養指導の記録があるため、取消できません。指導が正しく行われているなら、依頼は取消さずに残してください。別の患者に出したなど、依頼が誤っていたときは、書いた管理栄養士${names === '' ? '' : `（${names}）`}に直接伝えて、書きかけの破棄か、記録の取消をしてもらってください。その後で取消できます。`
}
