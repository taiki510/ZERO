// 次回の目安の表示の文と、入力の読み取り（docs/specs/next-visit-guide.md 14.2〜14.6）。
// 目安の日と予約の日は並べるだけで、差・「早い／遅い」を出さない（判断を足さない。14.8）。
import { addDays, appointmentStatusLabels, kindLabels, parseDateInput } from '../appointments/format'
import { staffName } from '../patients/api'
import { formatServiceDate } from '../reception/format'
import { formatDate, formatTime } from '../ui'
import type { Basis, EncounterGuide, GuideSummary, GuideValue, NextAppointment, PriorGuide } from './api'

/** 期間の数の上限（API の検査と同じ。6.2節）。 */
export const maxCount = { weeks: 104, months: 24 } as const
/** 目安の日の上限（受付の日から。API の検査と同じ。5.2節）。 */
export const maxDaysAhead = 731
export const memoMaxLength = 500
export const reasonMaxLength = 200

export const basisLabels: Record<Basis, string> = { date: '日付', weeks: '何週間後', months: '何か月後' }
export const basisOrder: readonly Basis[] = ['date', 'weeks', 'months']

/** 月を足す。その月に日がなければ月末に丸める（6.2 の6。サーバーの計算と同じ）。 */
export function addMonths(iso: string, months: number): string {
  const [y, m, d] = iso.split('-').map(Number) as [number, number, number]
  const last = new Date(Date.UTC(y, m - 1 + months + 1, 0)).getUTCDate()
  return new Date(Date.UTC(y, m - 1 + months, Math.min(d, last))).toISOString().slice(0, 10)
}

/** 月/日。基準の日から1年を超えて離れているときだけ年を付ける（14.4）。 */
export function shortDay(iso: string, base: string): string {
  const far = iso > addMonths(base, 12) || iso < addMonths(base, -12)
  return far ? formatDate(iso) : formatDate(iso).slice(5)
}

/** 「4週後」「3か月後」。日付で決めたときは空。 */
export function intervalText(v: GuideValue): string {
  if (v.basis === 'date') return ''
  return v.basis === 'weeks' ? `${v.intervalCount}週後` : `${v.intervalCount}か月後`
}

/** 「4週後 → 2027/01/09（土）」。日付で決めたときは日だけ。 */
export function guideText(v: GuideValue): string {
  const day = formatServiceDate(v.targetDate)
  return v.basis === 'date' ? day : `${intervalText(v)} → ${day}`
}

/** 「2026/12/26（土）10:00 栄養指導（予約済み）」。 */
export function nextAppointmentText(a: NextAppointment): string {
  return `${formatServiceDate(a.serviceDate)}${a.startTime} ${kindLabels[a.kind]}（${appointmentStatusLabels[a.status]}）`
}

// ---- 入力（14.2） ----

export type GuideForm = { readonly basis: Basis | null; readonly date: string; readonly count: string; readonly memo: string }
export const emptyForm: GuideForm = { basis: null, date: '', count: '', memo: '' }

export function sameForm(a: GuideForm, b: GuideForm): boolean {
  return a.basis === b.basis && a.date === b.date && a.count === b.count && a.memo === b.memo
}

export function formOf(v: GuideValue & { readonly memo: string | null }): GuideForm {
  return { basis: v.basis, date: v.basis === 'date' ? formatDate(v.targetDate) : '', count: v.intervalCount === null ? '' : String(v.intervalCount), memo: v.memo ?? '' }
}

export type GuideInput = { readonly basis: 'date'; readonly targetDate: string } | { readonly basis: 'weeks' | 'months'; readonly intervalCount: number; readonly targetDate: string }
export type FormErrors = { readonly basis?: string; readonly value?: string; readonly memo?: string }

/** 入力を読む。読めなければ、欄の近くに出す文を返す（UI-6-4・6-5）。基準は受付の診療日。 */
export function readForm(form: GuideForm, baseDate: string): { ok: true; input: GuideInput } | { ok: false; errors: FormErrors } {
  if (form.basis === null) return { ok: false, errors: { basis: '決め方を選んでください' } }
  if (form.basis === 'date') {
    const date = parseDateInput(form.date)
    if (date === null) return { ok: false, errors: { value: '目安の日を、8桁の数字か YYYY/MM/DD で入れてください' } }
    if (date <= baseDate) return { ok: false, errors: { value: `受付の日（${formatDate(baseDate)}）より後の日にしてください` } }
    const last = addDays(baseDate, maxDaysAhead)
    if (date > last) return { ok: false, errors: { value: `${formatDate(last)} までの日にしてください` } }
    return { ok: true, input: { basis: 'date', targetDate: date } }
  }
  const text = form.count.normalize('NFKC').trim()
  const max = maxCount[form.basis]
  const count = /^\d{1,3}$/.test(text) ? Number(text) : 0
  if (count < 1 || count > max) return { ok: false, errors: { value: `1〜${max} の数字を入れてください` } }
  return { ok: true, input: { basis: form.basis, intervalCount: count, targetDate: form.basis === 'weeks' ? addDays(baseDate, 7 * count) : addMonths(baseDate, count) } }
}

// ---- 前の目安（14.2 の priorGuide） ----

/** 前の目安が、この受付と同じ日の別の受付の「記録」なら、それ（同じ日の「記録」は打ち消されない。6.7 の1）。 */
function sameDayPrior(prior: PriorGuide, baseDate: string): Extract<PriorGuide, { kind: 'set' }> | null {
  return prior.kind === 'set' && prior.baseDate === baseDate ? prior : null
}

/** 前の目安の行の文。isToday は、この受付が今日のものか（前の日の受付では、同じ日の別の受付を「本日」と書かない）。 */
export function priorText(prior: PriorGuide, baseDate: string, acceptedAt: string, isToday: boolean): string {
  if (prior.kind === 'none') return '前の目安：なし'
  if (prior.kind === 'withdrawn') return `前の目安：なし（${shortDay(prior.baseDate, baseDate)} の受診で、次回の目安を出さないことにしました）`
  const who = `${prior.departmentName} ${staffName(prior.recordedBy)}`
  const when = sameDayPrior(prior, baseDate) !== null
    ? `${isToday ? '本日 ' : '同じ日の'}${new Date(prior.acceptedAt).getTime() > new Date(acceptedAt).getTime() ? '後' : '先'}の受付（${formatTime(prior.acceptedAt)} ${who}）`
    : `前回（${shortDay(prior.baseDate, baseDate)} ${who}）`
  return `前の目安：${when}${guideText(prior)}`
}

/** 前の目安の行の下の1文（この受付の目安の効き方）。出す文がなければ null。 */
export function priorEffectText(prior: PriorGuide, baseDate: string, state: 'unrecorded' | 'editing'): string | null {
  if (prior.kind !== 'set') return null
  if (state === 'unrecorded') return 'この受付で保存しなければ、前の目安で予約の有無を見ます。'
  if (sameDayPrior(prior, baseDate) !== null) return `保存すると、同じ日の別の受付の目安（${formatDate(prior.targetDate)}）と、目安の日の早い方で予約の有無を見ます。`
  return '保存すると、前の目安に代わって、この目安で予約の有無を見ます。'
}

/** 取り除きの窓で、選んだ理由の種類の効き方（14.2）。 */
export function removalEffectText(cause: 'mixup' | 'withdrawn', prior: PriorGuide, baseDate: string): string {
  const same = sameDayPrior(prior, baseDate)
  if (same !== null) {
    const other = `同じ日の別の受付の目安（${formatTime(same.acceptedAt)}・${formatDate(same.targetDate)}）で、予約の有無を見ます。`
    return cause === 'mixup' ? `この目安はなかったものになり、${other}` : other
  }
  if (prior.kind === 'set') {
    const which = `前の目安（${shortDay(prior.baseDate, baseDate)} ${prior.departmentName}・${formatDate(prior.targetDate)}）`
    return cause === 'mixup' ? `この目安はなかったものになり、${which}で予約の有無を見ます。` : `${which}も含めて、この患者は「次回の目安・予約なし」の一覧に載らなくなります。`
  }
  return cause === 'mixup' ? '前の目安はありません。この患者は一覧に載らなくなります。' : 'この患者は一覧に載らなくなります。'
}

/** 「出さない」にした後の文（14.2）。 */
export function withdrawnText(prior: PriorGuide, baseDate: string): string {
  const head = 'この受診では次回の目安を出さないことにしました。'
  const same = sameDayPrior(prior, baseDate)
  if (same !== null) return `${head}同じ日の別の受付の目安（${formatTime(same.acceptedAt)}・${formatDate(same.targetDate)}）で、予約の有無を見ます。`
  if (prior.kind === 'set') return `${head}前の目安（${shortDay(prior.baseDate, baseDate)}・${formatDate(prior.targetDate)}）も、予約の有無を見る元になりません。`
  return head
}

// ---- 先に変わっていた（409 next-visit-guide-changed。14.2） ----

/** 誰が先に変えたか。自分が別のタブなどで先に変えたときは「ほかの職員」と出さない（UI-6-7）。 */
export function changedWho({ guide, recordedByMe }: EncounterGuide): string {
  return guide !== null && recordedByMe ? `この目安は、あなたが先に変えています（${formatTime(guide.recordedAt)}）。` : 'ほかの職員がこの目安を変えました。'
}

/** 誰が先に変えたかと、今の目安。メモは中身を出さず、あることだけを出す（置き換えると今の版から消えるため）。 */
export function changedText(data: EncounterGuide): string {
  const { guide, recordedByMe } = data
  if (guide === null) return `${changedWho(data)}今の目安：なし。`
  const now = guide.kind === 'set' ? guideText(guide) : 'なし（取り除かれています）'
  const notes = [recordedByMe ? '' : `${formatTime(guide.recordedAt)} ${staffName(guide.recordedBy)}`, guide.kind === 'set' && guide.memo !== null ? 'メモあり' : ''].filter((t) => t !== '')
  return `${changedWho(data)}今の目安：${now}${notes.length === 0 ? '' : `（${notes.join('、')}）`}。`
}

// ---- 状態（タブの名前・確定の帯。14.2・14.3） ----

/** 面の状態を、タブの名前と確定の帯に出す文にしたもの。 */
export type GuidePaneSummary = { readonly tab: string; readonly band: string; readonly editing: boolean }

export const loadingSummary: GuidePaneSummary = { tab: '', band: '次回の目安：読み込んでいます…', editing: false }
export const failedSummary: GuidePaneSummary = { tab: '（読み込めませんでした）', band: '次回の目安：読み込めません', editing: false }

export function paneSummary(data: EncounterGuide, editing: boolean, cancelled: boolean): GuidePaneSummary {
  if (editing) return { tab: '（入力中）', band: '次回の目安：入力中（保存していない）', editing: true }
  const { guide, priorGuide: prior, baseDate } = data
  // 取り消した受付の目安は判定に使わず、「出さない」も前の目安を打ち消さない（6.7 の1。面の文と同じ向きにする）
  if (cancelled && (guide?.kind === 'set' || guide?.removalCause === 'withdrawn')) {
    const state = guide.kind === 'set' ? '保存済み' : '出さない'
    return { tab: `（${state}）`, band: `次回の目安：${state}（受付を取り消したため、判定に使いません）`, editing: false }
  }
  if (guide?.kind === 'set') {
    const interval = intervalText(guide)
    return { tab: '（保存済み）', band: `次回の目安：保存済み（${interval === '' ? '' : `${interval} `}${formatDate(guide.targetDate)}）`, editing: false }
  }
  if (guide?.kind === 'removed' && guide.removalCause === 'withdrawn') {
    const same = sameDayPrior(prior, baseDate)
    const note = same !== null
      ? `（同じ日の別の受付の目安 ${formatDate(same.targetDate)} で予約を見ます）`
      : prior.kind === 'set'
        ? `（前の目安 ${formatDate(prior.targetDate)} も見ません）`
        : ''
    return { tab: '（出さない）', band: `次回の目安：出さない${note}`, editing: false }
  }
  return { tab: '（未記録）', band: `次回の目安：未記録${prior.kind === 'set' ? `（前の目安 ${formatDate(prior.targetDate)} で予約を見ます）` : ''}`, editing: false }
}

// ---- 受付一覧（R1）の行と帯（14.4） ----

/** 受付の行の印の文。目安の日と予約の日を並べ、「予約あり」だけにしない。「予約」と日の間は折り返さない空白（狭い列で2行になっても離れない）。 */
export function guideMark(guide: GuideSummary | null, appointment: NextAppointment | null | undefined, serviceDate: string): { text: string; caution: boolean } {
  if (guide === null) return { text: '次回の目安：未記録', caution: false }
  const head = `次回の目安：${shortDay(guide.targetDate, serviceDate)}`
  if (appointment === undefined) return { text: head, caution: false }
  return appointment === null ? { text: `${head}・予約なし`, caution: true } : { text: `${head}・予約\u00a0${shortDay(appointment.serviceDate, serviceDate)}`, caution: false }
}
