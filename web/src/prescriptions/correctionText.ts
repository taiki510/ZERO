// 確定した処方の訂正・取消の文と、版の違いの対応づけ（docs/specs/prescriptions-ui.md 14.3〜14.10、#1071）。
// ここは値から文を作るだけで、読み・送信はしない。量の増減・差・適否は判定しない（ADR-0007。14.4）。
import { staffName, type StaffRef } from '../patients/api'
import type { EncounterDetail, EncounterStatus, StatusLabels } from '../reception/api'
import { visitReceptionText } from '../reception/visit'
import { formatDate, formatDateOf, formatTime } from '../ui'
import { timingOrder, type CancelCause, type Cancellation, type CopiedFrom, type Dose, type RxLine } from './api'
import { durationText, perLabels, substanceLabels, timedText, totalText } from './format'

/** 訂正の理由・取消の理由の上限（prescriptions.md 15.6）。 */
export const reasonMax = 500
/** 空白だけ（全角を含む）は空と同じに扱う。 */
export const blankText = (text: string): boolean => text.trim() === ''

export const dispensingText = (dispensing: string): string => (dispensing === 'inside' ? '院内処方' : '院外処方')

export const mismatchSentence = 'この画面は、開いている患者・受付と合いません。受付一覧から開き直してください。'
export const notAuthorSentence = 'この処方を確定した医師だけが、訂正・取消をできます。'
export const encounterCancelledSentence = 'この受付は取り消されています。受付一覧を読み直してください。'
export const reasonRequiredText = `訂正の理由を入れてください（1〜${reasonMax}文字）`

/** 処方の名指し（14.3）。番号は取消で繰り上がるので使わず、中身で名指しする：「処方（架空血糖降下薬X錠 250 ほか1剤）」。 */
export function drugsText(lines: readonly { readonly drugName: string }[]): string {
  if (lines.length === 0) return '薬なし'
  return lines.length === 1 ? lines[0].drugName : `${lines[0].drugName} ほか${lines.length - 1}剤`
}
export const rxName = (lines: readonly { readonly drugName: string }[]): string => `処方（${drugsText(lines)}）`

/** 処方を作る・写す操作の写す元（押したときに見ていた受診の日と薬。#1507）。新しく書くときは null。 */
export type CreateSource = { readonly versionId: string; readonly serviceDate: string; readonly lines: readonly { readonly drugName: string }[] }
/** 文字の幅の見積もり（全角を1、半角を0.6とする）。 */
const widthOf = (text: string): number => Array.from(text).reduce((w, c) => w + (/[ -~｡-ﾟ]/.test(c) ? 0.6 : 1), 0)
/** 知らせに添える薬の名前の幅の上限。1366×660 の処方の面（高さ 121px）に、知らせの全文と［作れたか確かめる］が一緒に入る長さ（通し試験 prescription-create-unknown-layout が測る）。 */
const DRUGS_WIDTH = 22
/** 作れたか分からないときの1つ目の文。何の操作の結果を待っているかを添える（写した行が一覧から消えても分かるように）。長い薬の名前は途中で切らずに省く（強さが切れて別の薬と読めないように）。brief は、知らせにほかの文が足されて行が増えるとき（薬の名前を先に省く）。 */
export const createUnknownText = (source: CreateSource | null, brief = false): string => {
  const drugs = source === null ? '' : drugsText(source.lines)
  const what = source === null ? '新しい処方を書く操作' : `${formatDate(source.serviceDate)} の受診の${brief || widthOf(drugs) > DRUGS_WIDTH ? '処方' : `、${drugs}`}を写す操作`
  return `処方を作れたか確かめられませんでした。（${what}）`
}
export const createUntellable = '処方を作れたか確かめられませんでした。この画面では確かめられません。受付一覧から開き直して、処方の下書きがあるかを確かめてください。'
/** 結果が分からなくなった後に、作れていた（作れた）下書きを開いたときの知らせ。 */
export const createdText = (source: CreateSource | null): string => (source === null ? '新しい処方の下書きを開きました。' : `${formatDate(source.serviceDate)} の受診の処方を写した下書きを開きました。`)

/** 「氏名 日時」。 */
export const whoWhen = (who: StaffRef, at: string): string => `${staffName(who)} ${formatDateOf(at)} ${formatTime(at)}`

/** 写した下書き・確定の窓・確定したカードに添える元の処方（4.5）。選んだときと同じ手がかりの、元の受診の日を先に出す（#1397）。 */
export const copiedFromText = (c: CopiedFrom): string => `写し（元：${formatDate(c.serviceDate)} の受診。確定：${staffName(c.finalizedBy)} ${formatDateOf(c.finalizedAt)}）`

/** 写した元の版が、写す元の一覧に今はないときの注意（下書きのカードと確定の窓。HZ-140）。 */
export const copySourceGoneText = '写した元の処方は、写す元の一覧に今はありません（訂正・取消された可能性があります）。薬と量を確かめてください。'

/** ［元を見る］を開いた所の見出し（4.5）。 */
export const copySourceText = (c: CopiedFrom): string =>
  `元の処方：${formatDate(c.serviceDate)} の受診（${visitReceptionText(c)}）。確定：${staffName(c.finalizedBy)} ${formatDateOf(c.finalizedAt)}（第${c.versionNumber}版）。写した元の処方は変わりません。`

/** 状態の文字（14.3・14.6）：第1版は「確定（第1版。…）」、第2版以上は「訂正あり（第N版。…）」。 */
export const finalizedStateText = (v: { readonly versionNumber: number; readonly finalizedBy: StaffRef; readonly finalizedAt: string }): string =>
  `${v.versionNumber > 1 ? '訂正あり' : '確定'}（第${v.versionNumber}版。確定：${whoWhen(v.finalizedBy, v.finalizedAt)}）`

/** 受付の行（14.5・14.6）。「（本日）」は診療日が今日（Asia/Tokyo）のときだけ付ける。 */
export function encounterLineText(e: Pick<EncounterDetail, 'serviceDate' | 'acceptedAt' | 'department' | 'attendingPhysician' | 'status'>, today: string, labels: StatusLabels): string {
  return `操作している受付：${formatDate(e.serviceDate)} ${formatTime(e.acceptedAt)} 受付${e.serviceDate === today ? '（本日）' : ''}　${e.department.name}　${staffName(e.attendingPhysician)}　${labels[e.status]}`
}

// ---- 版の違い（14.4・14.5） ----

/** 1行を、画面に出る文字に分けたもの（薬の一覧の版は持たない。版だけの違いを変更に数えないため）。 */
export type LineView = { readonly code: string; readonly drug: string; readonly dose: string; readonly total: string; readonly usage: string; readonly duration: string; readonly note: string }

export function doseText(dose: Dose | null, unitLabel: string): string {
  if (dose === null) return '量なし'
  const substance = substanceLabels[dose.substance]
  if (dose.mode === 'uniform') return `${perLabels[dose.per]} ${dose.amount}${unitLabel}（${substance}）`
  // 時点の順は画面の並び（朝・昼・夕・寝る前）にそろえる。届いた順の違いを変更に数えない
  const doses = [...dose.doses].sort((a, b) => timingOrder.indexOf(a.timing) - timingOrder.indexOf(b.timing))
  return `時点ごと ${timedText(doses, unitLabel)}（${substance}）`
}

export const viewOfLine = (l: RxLine): LineView => ({
  code: l.drugCode,
  drug: l.drugName,
  dose: doseText(l.dose, l.unitLabel ?? l.dose?.unit ?? ''),
  total: l.total === null ? '' : `投与総量 ${totalText(l.total)}`,
  usage: l.usageName ?? '',
  duration: l.duration === null ? '' : durationText(l.duration.kind, l.duration.value),
  note: l.note === '' ? '' : `補足：${l.note}`,
})

/** 行の全文（「架空の薬 1回量 1錠（製剤量） 1日2回 朝夕食後 28日分 補足：…」）。 */
export const fullText = (v: LineView): string => [v.drug, v.dose, v.usage, v.duration, v.total, v.note].filter((t) => t !== '').join(' ')

const parts = ['drug', 'dose', 'usage', 'duration', 'total', 'note'] as const
const emptyPart: Record<(typeof parts)[number], string> = { drug: '薬なし', dose: '量なし', usage: '用法なし', duration: '日数なし', total: '投与総量なし', note: '補足なし' }

export type LineDiff =
  | { readonly kind: 'same' | 'changed'; readonly index: number; readonly base: LineView; readonly next: LineView }
  | { readonly kind: 'added'; readonly index: number; readonly next: LineView }
  | { readonly kind: 'removed'; readonly base: LineView }

/** 違うところだけを、前と後で同じ所を並べた文にする。 */
export function changedParts(base: LineView, next: LineView): { base: string; next: string } {
  const different = parts.filter((p) => base[p] !== next[p])
  const text = (v: LineView) => different.map((p) => (v[p] === '' ? emptyPart[p] : v[p])).join('　')
  return { base: text(base), next: text(next) }
}

/** 同じ薬の符号の行を、出てくる順に対応づける（14.4 の「比べ方」）。index は新しい版の行の並びの位置。 */
export function diffLines(base: readonly LineView[], next: readonly (LineView | null)[]): LineDiff[] {
  const used = new Set<number>()
  const result: LineDiff[] = []
  next.forEach((n, index) => {
    if (n === null) return
    const at = base.findIndex((b, i) => !used.has(i) && b.code === n.code)
    if (at < 0) {
      result.push({ kind: 'added', index, next: n })
      return
    }
    used.add(at)
    result.push({ kind: parts.some((p) => base[at][p] !== n[p]) ? 'changed' : 'same', index, base: base[at], next: n })
  })
  base.forEach((b, i) => {
    if (!used.has(i)) result.push({ kind: 'removed', base: b })
  })
  return result
}

/** 確定の窓の変更の表の見出し（14.5）。何も変わっていなければ null（表の代わりに「同じです」を出す）。 */
export function changesTitle(baseVersion: number, dispensingChanged: boolean, lines: number): string | null {
  if (!dispensingChanged && lines === 0) return null
  const what = dispensingChanged ? (lines === 0 ? `院外・院内だけ。薬の行は第${baseVersion}版と同じです` : `院外・院内と、薬 ${lines}行`) : `薬 ${lines}行`
  return `第${baseVersion}版からの変更（${what}）`
}

// ---- 取消の窓（14.6） ----

/** 取消した後に、この受付で処方を出し直せるか（受付1件の応答だけで決める）。知らない状態は null（窓を開かない。PU-9）。 */
export type Reissue = 'now' | 'start-first' | 'revert-first' | 'impossible'
export function reissueOf(e: Pick<EncounterDetail, 'status' | 'revert'>): Reissue | null {
  switch (e.status) {
    case 'in_examination':
      return 'now'
    case 'accepted':
    case 'pre_examined':
      return 'start-first'
    case 'examination_finished':
      return e.revert !== null && e.revert.blockedBy === null ? 'revert-first' : 'impossible'
    case 'awaiting_billing':
    case 'settled':
      return 'impossible'
    default:
      return null
  }
}

export function reissueNotice(kind: Reissue, status: EncounterStatus, labels: StatusLabels): string {
  const label = labels[status]
  switch (kind) {
    case 'now':
      return '出し直すときは、この受付で新しく処方を書きます。'
    case 'start-first':
      return `この受付は「${label}」です。出し直すときは、［診察を始める］を押してから、この受付で新しく処方を書きます。`
    case 'revert-first':
      return `この受付は「${label}」なので、このままでは処方を出し直せません。出し直すときは、診察画面の見出しの［状態を戻す］で「${labels.in_examination}」に戻してから書きます（会計連携の送信が始まると戻せません）。`
    case 'impossible':
      return `この受付は「${label}」で、状態を戻せないため、取消した処方をこの受付では出し直せません。出し直しが要るときは、レセコンでの入力や手書きの処方箋など、ZERO の外での対応になります。`
  }
}

/** 出し直しの確かめのチェック（出し直せない場面だけ。診察中などには置かない。UI-5-8）。 */
export function reissueCheck(kind: Reissue): string | null {
  if (kind === 'revert-first') return 'この受付では、このままでは処方を出し直せないことを確かめた'
  return kind === 'impossible' ? 'この受付では処方を出し直せないことを確かめた' : null
}

export const isBillingStage = (status: EncounterStatus): boolean => status === 'awaiting_billing' || status === 'settled'

export const mixupBefore = '正しい患者・受付の処方は、まだ出ていません。取消の後に、正しい受付を開いて、新しく処方を書いてください。'
export const otherBefore = '量・日数などを直すだけなら、取消でなく［やめる］から［訂正する］を使います。'
/** 取り違えの取消の後の注意（14.7 の2）。 */
export const mixupAfter = (labels: StatusLabels): string =>
  `正しい患者・受付の処方は、まだ出ていません。正しい受付を開いて、新しく処方を書いてください（取消した処方は写せません）。「${labels.examination_finished}」以後の受付では、見出しの［状態を戻す］で戻せるときだけ書けます。戻せないときは、レセコンでの入力や手書きの処方箋など、ZERO の外での対応になります。`

export const versionCheckText = (now: number, before: number): string => `第${now}版の内容を確かめた（第${before}版から替わりました）`

/** 取消できない理由（UI-5-7。足りないものだけ）。 */
export function cancelBlockers(input: { cause: CancelCause | null; reason: string; versionCheck: { now: number; checked: boolean } | null; reissueCheck: boolean | null }): string[] {
  const result: string[] = []
  if (input.versionCheck !== null && !input.versionCheck.checked) result.push(`第${input.versionCheck.now}版の内容を確かめたチェックが入っていません`)
  if (input.cause === null) result.push('区分を選んでいません')
  if (blankText(input.reason)) result.push('理由が空です')
  else if (input.reason.length > reasonMax) result.push(`理由が${reasonMax}文字を超えています`)
  if (input.reissueCheck === false) result.push('処方を出し直せないことを確かめたチェックが入っていません')
  return result
}

export const cancelUnknown = '取消にできたかどうか確かめられませんでした。［取消にできたか確かめる］を押してください（同じ取消を確かめるので、二重にはなりません）。'
export const cancelStillUnknown = '取消にできたかどうか、まだ確かめられません。［取消にできたか確かめる］をもう一度押してください（同じ取消を確かめるので、二重にはなりません）。'
export const cancelCannotTell = '取消にできたかどうか確かめられませんでした。受付一覧から開き直して、この処方が取消になっているかを確かめてください。'
export const cancelReadFailed = '処方と受付の今の状態を読み込めませんでした。取消にしていません。もう一度［取消にする］を押してください。'
export const cancelGone = '取消にしていません。この処方は変わっています。一覧を読み直しました。'
export const cancelReplacedUnread = '取消にしていません。この処方は、別の画面で訂正されています。最新の内容を読み込めませんでした。［読み直す］を押してください。'
export const cancelReplaced = (n: number): string =>
  `取消にしていません。この処方は、別の画面で訂正されて第${n}版になっています。上の内容を第${n}版に替えました。内容を確かめて、チェックを入れてから、もう一度［取消にする］を押してください。`
export const firstCancelNotDone = '最初の取消も行われていませんでした。'

/** 「既に取消になっています」（14.10）。誰がいつ取消したかは、読み直した一覧から作る（読めなければ書かない）。 */
export const alreadyCancelledText = (c: Cancellation | null): string =>
  c === null ? 'この処方は、既に取消になっています。' : `この処方は、既に取消になっています（${formatTime(c.cancelledAt)} ${staffName(c.cancelledBy)}）。一覧を読み直しました。`

export const causeLabels: Record<CancelCause, string> = { mixup: '取り違え', other: 'その他' }

// ---- 確定の窓・確かめ直し（5節・6節・14.10） ----

export const finalizeUnknown = '確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。'
export const finalizeStillUnknown = '確定できたかどうか、まだ確かめられません。［確定されたか確かめる］をもう一度押してください（同じ内容でもう一度送ります。二重には確定しません）。'
export const finalizeCannotTell = '確定できたかどうか確かめられませんでした。受付一覧から開き直して、この処方が確定されているかを確かめてください。'

// ---- 訂正・取消の後の知らせ（14.7） ----

export const billingAfter = (status: EncounterStatus, labels: StatusLabels, allCancelled: boolean): string =>
  `${allCancelled ? 'この受付の処方は、すべて取消になりました。' : ''}この受付は「${labels[status]}」です。会計連携で送った内容やレセコンの内容との違いを、医事職員に確かめてもらってください。`

/** 古くなった紙の文（prescription-slips.md 17.5）。回の番号は、処方箋の口を読まずに分からないので書かない（14.7）。 */
export function oldPaperText(kind: 'outside' | 'inside' | 'cancelled'): string {
  const head = 'この処方の処方箋は古い版の紙になりました。'
  if (kind === 'outside') return `${head}新しい紙を刷るか出さないかを決めてください。`
  if (kind === 'cancelled') return `${head}古い紙の始末を医事職員に頼んでください。`
  return `${head}院内処方になったので、新しい処方箋は刷りません。患者がすでに薬局で薬を受け取っていると、院内の薬と二重に渡ります。院内の薬を渡す前に、薬局で受け取っていないかを確かめ、古い紙の始末を医事職員に頼んでください。`
}

// ---- 記録・病名を取消した後に残る処方（14.13） ----

/** 別の患者のものなら何をするか。 */
export const leftRxAsk = '別の患者のものなら、確定した処方は取消に、下書きは破棄してください。'
export const leftRxUnread = 'この受付に処方が残っているか、確かめられませんでした。［処方の面を開く］で確かめてください。'

/** 病名の取り違えの取消の後の注意。0件の種類は書かない。どちらも0件なら null。 */
export function leftRxText(count: { readonly finalized: number; readonly drafts: number }): string | null {
  const kinds = [...(count.finalized > 0 ? [`確定 ${count.finalized}件`] : []), ...(count.drafts > 0 ? [`下書き ${count.drafts}件`] : [])]
  return kinds.length === 0 ? null : `この受付に処方（${kinds.join('・')}）が残っています。${leftRxAsk}`
}
