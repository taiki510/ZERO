// 栄養指導の記録の言葉と、並び・行き先の決め方（docs/specs/nutrition-records.md 15節）。N・NU1・NV・診察画面・過去の記録で同じ言葉を使う。
import type { Problem, StaffRef } from '../patients/api'
import { formatServiceDate } from '../reception/format'
import { formatDate, formatDateOf, formatDateTime, formatTime } from '../ui'
import type { EncounterView, FinalizedRecord, Linkable, LinkableItem, LinkedRecords, RequestLink } from './api'

export const staffName = (s: StaffRef | null): string => s?.displayName ?? '不明な職員'

export const wrongContentText = '開いている患者と違う内容が届きました。表示していません。'
export const deniedText = 'この操作の権限がありません。必要なら管理者に頼んでください。'

export const formLabels: Record<string, string> = { individual: '個別', group: '集団' }
export const formText = (form: string | null): string => (form === null ? '選ばれていません' : (formLabels[form] ?? `不明な形（${form}）`))
export const minutesText = (minutes: number | null): string => (minutes === null ? '記入なし' : `${minutes}分`)

/** 月日と時刻。基準の日と年が違えば、年も出す（年をまたいだ日付を今年と読ませない）。 */
export function dateTimeNear(at: string, now: string): string {
  const full = formatDateTime(at)
  return full.slice(0, 4) === formatDateTime(now).slice(0, 4) ? full.slice(5) : full
}

/** 日付だけの短い形（「本日 12/12」「11/14」「2025/11/14」）。day は YYYY-MM-DD。 */
export function dayNear(day: string, now: string): string {
  const full = formatDate(day)
  const today = formatDateOf(now)
  if (full === today) return `本日 ${full.slice(5)}`
  return full.slice(0, 4) === today.slice(0, 4) ? full.slice(5) : full
}

/** 依頼を見分ける文（「架空 一郎（12/12 10:21 確定）」）。なければ「依頼なし」（空欄にしない。前書きの4）。 */
export function requestText(link: RequestLink | null, now: string): string {
  if (link === null) return '依頼なし'
  return `${staffName(link.requestedBy)}（${link.finalizedAt === null ? '確定の日時は不明' : `${dateTimeNear(link.finalizedAt, now)} 確定`}）`
}

/**
 * 書き始める前の帯の「依頼なし」。結び付けていない依頼があれば、件数を続ける（15.4 の3）。
 * 選んだ行の下の注意は、面を送ると見えなくなる。帯はいつも見えるので、書き始めるボタンの横でも気づける（HZ-532）。
 */
export function withoutRequestText(link: Linkable): string {
  const counts = [['引き受けた依頼', link.items.length], ['まだ引き受けていない依頼', link.notAcceptedCount], ['取消された依頼', link.cancelledCount]] as const
  const found = counts.filter(([, n]) => n > 0).map(([name, n]) => `${name} ${n}件`)
  return found.length === 0 ? '依頼なし' : `依頼なし（${found.join('・')}）`
}

/** 受付の行（「本日 09:55 受付・糖尿病内科・担当 架空 一郎」）。本日でなければ日付で書く（15.7）。 */
export function encounterText(e: EncounterView, now: string): string {
  const day = formatDate(e.serviceDate) === formatDateOf(now) ? `本日 ${formatTime(e.acceptedAt)}` : `${formatServiceDate(e.serviceDate)} ${formatTime(e.acceptedAt)}`
  return `${day} 受付　${e.departmentName ?? '診療科は未記入'}　担当 ${e.attendingPhysician === null ? '未定' : staffName(e.attendingPhysician)}`
}

export const isToday = (e: EncounterView, now: string): boolean => formatDate(e.serviceDate) === formatDateOf(now)

/** 依頼した医師から見た状態の文字（15.8）。知らない値は、未読とも読んだとも読ませない。 */
export function readStateText(state: string): string {
  switch (state) {
    case 'unread':
      return '未読'
    case 'unread_corrected':
      return '訂正あり（未読）'
    case 'voided_unacknowledged':
      return '取消（未確かめ）'
    case 'read':
      return '読んだ'
    case 'voided':
      return '取消'
    default:
      return `不明な状態（${state}）`
  }
}

export const isUnread = (state: string | null): boolean => state === 'unread' || state === 'unread_corrected'
/** 医師に知らせる状態（未読・訂正あり・取消の未確かめ。左の列とタブの件数）。 */
export const needsAttention = (state: string | null): boolean => isUnread(state) || state === 'voided_unacknowledged'

/** 自分が書いた記録か（［訂正する］［取消にする］を出すかの補助）。 */
export const isMine = (r: FinalizedRecord, myName: string): boolean => r.authoredByMe ?? r.author.displayName === myName

/** 受付の中の札の並び：自分の記録、別の管理栄養士の記録の順。それぞれ、指導を始めた時刻の新しい順（15.2）。 */
export function sortCards(records: readonly FinalizedRecord[], myName: string): FinalizedRecord[] {
  const mine = (r: FinalizedRecord) => (isMine(r, myName) ? 0 : 1)
  return [...records].sort((a, b) => mine(a) - mine(b) || new Date(b.clinicalAt).getTime() - new Date(a.clinicalAt).getTime())
}

/** 取消・破棄の後に、依頼がどうなったかの文（15.7）。draftHere は、この受付に自分の別の書きかけがあるか（あれば、すぐには新しく書けない）。 */
export function afterRemovalText(records: LinkedRecords, draftHere: boolean): string {
  const later = '書き直すときは、この受付の書きかけを確定するか破棄した後に、新しく書いてください。'
  if (records.finalizedCount > 0) {
    return `この依頼には、ほかに確定した記録が ${records.finalizedCount}件あります。依頼は「記録なし」に戻りません。${draftHere ? later : '書き直すときは、忘れないよう続けて書いてください。'}`
  }
  if (records.openDraftCount > 0) return 'この依頼には、書きかけの記録が残っています。'
  return `依頼は記録なしに戻りました。${draftHere ? later : '指導をやり直すときは、新しく書いてください。'}`
}

/**
 * 送った操作が行われたか分からない断り。5xx と、符号のない 4xx（サーバーが送り直しの判定をする前に断っていることがある。偽造リクエスト対策の
 * 400 など）、同じ要求の ID が別の内容で受け付け済み。これらを「していない」と言い切らない（15.11。PR #1119 のセキュリティ R1）。
 */
export const isUnclear = (p: Problem): boolean => p.status >= 500 || p.type === '' || p.type === 'request-id-reused'

/** 書き込みの断り（409 など）の文。画面が自分で扱う符号のほか。知らない符号は null。 */
export function problemText(type: string): string | null {
  switch (type) {
    case 'nutrition-request-cancelled':
      return 'この依頼は取消されました。この依頼では書き始められません。'
    case 'nutrition-request-not-accepted':
    case 'nutrition-request-not-finalized':
      return 'この依頼は、まだ引き受けていないか、確定していません。依頼の画面で確かめてください。'
    case 'nutrition-request-after-guidance':
      return 'この受付の後に出された依頼です。この受付の記録には結び付けられません。'
    case 'nutrition-request-patient-mismatch':
    case 'record-context-mismatch':
      return '開いている患者と違う依頼（記録）です。何も記録していません。患者を開き直してください。'
    case 'encounter-cancelled':
      return 'この受付は取消されています。記録を書けません。'
    default:
      return null
  }
}

// ---------- 時刻・時間の欄 ----------

const toHalf = (s: string) => s.replace(/[０-９：]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 0xfee0)).trim()

/** 時刻の欄（HH:MM）。読めなければ null。 */
export function parseTime(text: string): string | null {
  const m = /^(\d{1,2}):(\d{2})$/.exec(toHalf(text))
  if (m === null || Number(m[1]) > 23 || Number(m[2]) > 59) return null
  return `${m[1].padStart(2, '0')}:${m[2]}`
}

/** 時間の欄（1〜600 の整数）。空は 'empty'、範囲の外・数でないものは null。 */
export function parseMinutes(text: string): number | 'empty' | null {
  const t = toHalf(text)
  if (t === '') return 'empty'
  if (!/^\d{1,4}$/.test(t)) return null
  const n = Number(t)
  return n >= 1 && n <= 600 ? n : null
}

/** 選んだ受付の診療日より後に出された依頼か（409 nutrition-request-after-guidance を先に知らせる）。 */
export const isAfter = (item: LinkableItem, encounter: EncounterView | null): boolean => encounter !== null && item.serviceDate > encounter.serviceDate
