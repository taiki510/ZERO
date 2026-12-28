// 受付の画面の表示の形（docs/specs/visit-flow.md 14.3〜14.5節）。
// 時刻は診療日と同じ Asia/Tokyo で出す（診療日はサーバーが Asia/Tokyo で決める。visit-flow.md 5.1節）。
// 待ち時間は、一覧を読んだときのサーバーの時刻（serverNow）と受付時刻の差で出し、端末の時計を使わない（14.3節）。
import { isBeforeExaminationFinished, receiptVisitStop, type BillingView, type ChangedAfterSubmission, type EncounterRow, type EncounterStatus, type MedicalDataView, type VisitKind } from './api'
import { formatDateTime } from '../ui/format'

const tokyoTime = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hour12: false })

/** 時刻を HH:MM で出す（Asia/Tokyo）。読めなければそのまま。 */
export function formatTime(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  const parts = tokyoTime.formatToParts(d)
  const h = parts.find((p) => p.type === 'hour')?.value ?? '00'
  const m = parts.find((p) => p.type === 'minute')?.value ?? '00'
  return `${h.padStart(2, '0')}:${m.padStart(2, '0')}`
}

const weekdays = ['日', '月', '火', '水', '木', '金', '土']

/** 診療日（YYYY-MM-DD）を「2026/12/04（金）」の形にする。 */
export function formatServiceDate(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso)
  if (m === null) return iso
  const day = new Date(Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]))).getUTCDay()
  return `${m[1]}/${m[2]}/${m[3]}（${weekdays[day]}）`
}

export const statusLabels: Record<EncounterStatus, string> = {
  accepted: '受付済み',
  pre_examined: '予診済み',
  in_examination: '診察中',
  examination_finished: '診察終了',
  awaiting_billing: '会計待ち',
  settled: '会計済み',
  cancelled: '取消',
}

export const visitKindLabels: Record<VisitKind, string> = { first: '初診', return: '再診' }

/**
 * 待ち時間（14.3節）。取消・会計待ち・会計済みの行は「―」（待っていない）。
 * 受付時刻がサーバーの時刻より後（時計の誤差）は0分とする。
 */
export function waitingText(row: Pick<EncounterRow, 'status' | 'acceptedAt'>, serverNow: string): string {
  if (row.status === 'cancelled' || row.status === 'awaiting_billing' || row.status === 'settled') return '―'
  const ms = new Date(serverNow).getTime() - new Date(row.acceptedAt).getTime()
  if (Number.isNaN(ms)) return '―'
  const minutes = Math.max(0, Math.floor(ms / 60000))
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  return h === 0 ? `${m}分` : `${h}時間${m}分`
}

const rejectionLabels: Record<NonNullable<BillingView['rejectionCategory']>, string> = {
  business_error: '業務のエラー',
  auth_failure: '認証の失敗',
  other_terminal_in_use: '他端末使用中',
}

/** 前回が届かなかった未送信の、列の文字（来院・中途データで同じ）。見出しの内訳の「前回届かなかった」は、この文字が出る行だけを数える（#1310）。 */
const notDeliveredText = '要対応：未送信（前回は届かなかった）'

/** 会計連携の列の文字と、注意の枠を付けるか（14.3節の表）。 */
export function billingCell(row: Pick<EncounterRow, 'status' | 'billing'> & { readonly recordsAllVoided?: boolean }): { text: string; attention: boolean } {
  if (row.status === 'cancelled') return { text: '―', attention: false }
  const visit = visitBillingCell(row)
  const medical = medicalDataText(row.billing.medicalData, receiptVisitStop(row.billing)) ?? (medicalDataNotSent(row) ? { text: '未送信', attention: false } : null)
  const sent = medical === null ? visit : { text: `${visit.text}／中途データ：${medical.text}`, attention: visit.attention || medical.attention }
  // 「送った後に変わった」（billing-link-m3-ui.md 14.7）。部分の名前は選んだ行の帯で出す。
  const cell = hasChanged(row) ? { text: `${sent.text}／送った後に変わった`, attention: true } : sent
  // 「会計確定済み」（REQ-502 の3）は、最新の会計の結果の照会が伝票を見つけたこと（billing-link-m3.md 14.2 の4・14.9）。
  // 受理・警告つき受理・要対応の文字は消さずに後ろに足す（会計連携の軸の印で、受付の状態「会計済み」とは別の軸）。
  return row.billing.settlement?.state === 'found' ? { text: `${cell.text}／会計確定済み`, attention: cell.attention } : cell
}

/** 「送った後に変わった」の印がある行か（取消の受付には出さない）。 */
function hasChanged(row: Pick<EncounterRow, 'status' | 'billing'>): boolean {
  return row.status !== 'cancelled' && (row.billing.changedAfterSubmission ?? null) !== null
}

/**
 * 来院は済んだ（受理・警告つき受理・結び付け済み）のに、中途データがまだ送られていない行か（billing-link-m3-ui.md 14.7。HZ-171）。
 * 「受理」だけでは、中途データも送れたと読めるため。送るものがない受付・レセコンで手で入れた受付も当たるので、要対応には数えない。
 */
function medicalDataNotSent(row: Pick<EncounterRow, 'status' | 'billing'>): boolean {
  const b = row.billing
  if (row.status === 'cancelled' || isBeforeExaminationFinished(row.status) || receiptVisitStop(b) !== null) return false
  if (b.medicalData?.status !== 'not_submitted') return false
  return b.mode === 'receipt_visit_link' ? b.linked : b.status === 'accepted' || b.status === 'accepted_with_warning'
}

/**
 * 中途データを削除したまま、新しい内容で送り直していない行か（billing-link-m3-ui.md 14.7。HZ-171・HZ-168）。レセコンに中身が1つもないので、要対応に数え、「中途データ：未送信」の絞り込みにも当てる。
 * 送り直すものがない（resendRequired が false）・レセコンの受付を取り消した（送り直せない）受付は当たらない。
 */
function awaitsResend(md: MedicalDataView | null | undefined, visitStop: ReturnType<typeof receiptVisitStop>): boolean {
  return md?.deletion === 'deleted' && md.resendRequired !== false && visitStop === null
}

/** 「送った後に変わった」の部分の名前（billing-link-m3-ui.md 14.7。並びはこの順）。 */
const changedPartLabels: readonly (readonly [string, string])[] = [
  ['records', '診察の記録'],
  ['prescriptions', '処方'],
  ['diseases', '病名'],
  ['lab_orders', '検査の指示'],
  ['nutrition', '栄養指導の記録'],
]

/** 「送った後に変わった：検査の指示、栄養指導の記録（最後の変更 2026/12/17 11:40）」。誰が何を変えたか・記録の中身は出さない（REQ-701）。 */
export function changedText(changed: ChangedAfterSubmission): string {
  const at = changed.lastChangedAt ?? null
  return `送った後に変わった：${changedPartsText(changed)}${at === null ? '' : `（最後の変更 ${formatDateTime(at)}）`}`
}

/** 送った後に変わった部分の名前（並びは changedPartLabels の順）。names で、部分の名前を場所に合わせて替えられる。 */
export function changedPartsText(changed: ChangedAfterSubmission, names: Readonly<Record<string, string>> = {}): string {
  const known = changedPartLabels.filter(([code]) => changed.parts.includes(code)).map(([code, label]) => names[code] ?? label)
  const unknown = changed.parts.filter((p) => !changedPartLabels.some(([code]) => code === p)).map((p) => `不明な部分（${p}）`)
  return [...known, ...unknown].join('、') || '不明な部分'
}

/** 一部だけ登録の、入った部分（billing-link-m3-ui.md 14.6）。drugs は薬・検査・栄養指導の部分を指す（「薬だけ」と書くと、入っている検査をもう一度入れて二重になる）。 */
function partialText(registered: readonly string[]): string {
  if (registered.length === 1 && registered[0] === 'drugs') return '薬・検査・栄養指導だけ入り、病名が入っていない'
  if (registered.length === 1 && registered[0] === 'diseases') return '病名だけ入り、薬・検査・栄養指導が入っていない'
  return '入った部分が分からない'
}

/**
 * 削除を送った後の、削除の状態の文字（billing-link-m3-ui.md 14.6）。レセコンに中身が残っている・残っているかもしれない間なので、送信の状態の文字の後ろに足す。
 * rejected は「レセコンで直した」を記録した後も残る値なので、それだけでは要対応にしない（直すまでは「送った後に変わった」の印・「一部だけ登録」が要対応にする）。
 */
const deletionTexts: Record<string, { readonly text: string; readonly attention: boolean }> = {
  deleting: { text: '削除を送信中', attention: false },
  rejected: { text: 'レセコンが削除を受け付けなかった', attention: false },
  unknown: { text: '要対応：削除の結果が不明（照会が要る）', attention: true },
  still_present: { text: '要対応：削除できず、レセコンに残っている', attention: true },
  not_delivered: { text: '要対応：削除が届かなかった', attention: true },
  auth_failure: { text: '要対応：削除を送れなかった（認証の失敗）', attention: true },
  other_terminal_in_use: { text: '要対応：削除を送れなかった（他端末使用中）', attention: true },
}
const deletionText = (deletion: string) => deletionTexts[deletion] ?? { text: `要対応：削除の状態を読めない（${deletion}）`, attention: true }

/**
 * 中途データの状態の文字。削除を送っていれば、送信の状態（「受理」など）だけを出さない（送った中身がレセコンにないのに済んだと読まれる。HZ-171・HZ-168）。
 * visitStop は、レセコンの受付の取消（receiptVisitStop）。取り消した受付には送り直せないので、「送り直していない」と促さない。
 */
export function medicalDataText(md: MedicalDataView | null | undefined, visitStop: ReturnType<typeof receiptVisitStop> = null): { text: string; attention: boolean } | null {
  const deletion = md?.deletion ?? null
  if (deletion === 'deleted') return awaitsResend(md, visitStop) ? { text: '要対応：削除済み（送り直していない）', attention: true } : { text: '削除済み', attention: false }
  const sent = sentText(md)
  if (deletion === null || sent === null) return sent
  const d = deletionText(deletion)
  return { text: `${sent.text}・${d.text}`, attention: sent.attention || d.attention }
}

/**
 * 中途データの送信の状態の文字（billing-medical-data.md 6.3〜6.6）。送信がなければ（前回が届かなかった未送信を除き）null（列に足さない）。
 * 「不明」の間は、レセコンで中途データを手で入れないよう示す（6.4 の残る見落とし。手入力を ZERO の受理と読みうるため。HZ-107）。
 */
function sentText(md: MedicalDataView | null | undefined): { text: string; attention: boolean } | null {
  if (md === null || md === undefined) return null
  switch (md.status) {
    case 'not_submitted':
      // 前回が届かなかった（照会で見つからなかったを含む）未送信は、来院の送信と同じく要対応にする。
      // 黙ると、照会の前の「不明」が消えて片付いたと読まれ、処方が会計に入らない漏れになる（HZ-107）。
      return md.previousAttemptNotDelivered ? { text: notDeliveredText, attention: true } : null
    case 'sending':
      return { text: '送信中', attention: false }
    case 'accepted':
    case 'accepted_with_warning': {
      const head = md.status === 'accepted' ? '受理' : `警告つき受理（符号 ${md.warningCode ?? '―'}。レセコンで内容を確かめる）`
      if (md.awaitingBillingMark === 'failed') return { text: `${head}・要対応：レセコンの受付に会計待ちが付いていない`, attention: true }
      return { text: head, attention: md.status === 'accepted_with_warning' }
    }
    case 'partial':
      return { text: `要対応：一部だけ登録（${partialText(md.partialRegistered)}）`, attention: true }
    case 'rejected': {
      const code = md.lastAttempt?.errorCode ?? null
      return { text: code === null ? '要対応：拒否' : `要対応：拒否（符号 ${code}）`, attention: true }
    }
    case 'unknown':
      return { text: '要対応：不明（照会が要る。照会で確かめるまで、レセコンで中途データを手で入れない）', attention: true }
    case 'conflict':
      return { text: '要対応：相違（レセコンに内容の違う中途データがある）', attention: true }
    default:
      return null
  }
}

/** 来院の状態だけの文字（中途データ・会計の結果を混ぜない。画面B の節2 の見出しと、列の先頭）。 */
export function visitBillingCell(row: Pick<EncounterRow, 'status' | 'billing'> & { readonly recordsAllVoided?: boolean }): { text: string; attention: boolean } {
  const b = row.billing
  // 不明で、原因が encounter_already_linked：照会では片付かないので、ほかの不明と文字を分ける（billing-link-m3-ui.md 6.1）。
  // 結び付けがあっても「結び付け済み」に隠さない（来院の送信の行と結び付けが同じ受付に並ぶ唯一の組）。
  if (b.status === 'unknown' && b.unknownCause === 'encounter_already_linked') return { text: '要対応：不明（レセコンに余分な受付ができた）', attention: true }
  // 結び付けの形（6.1）：来院は ZERO から送らない。結び付けがなければ、診察終了より前は「未結び付け」、以降は要対応。
  if (b.mode === 'receipt_visit_link') {
    if (b.linked) return { text: '結び付け済み', attention: false }
    return isBeforeExaminationFinished(row.status) ? { text: '未結び付け', attention: false } : { text: '要対応：未結び付け', attention: true }
  }
  // 診察終了より前の行は送れないので「未送信」と出さない（送るべき行と、まだ送れない行を見分ける）。
  if (isBeforeExaminationFinished(row.status)) return { text: '―（診察の後）', attention: false }
  switch (b.status) {
    case 'not_submitted':
      // 記録がすべて取消された「診察終了」の受付は送れない（409 no-finalized-record。record-corrections.md 16.9）。送るべき行と見分ける。
      if (row.status === 'examination_finished' && row.recordsAllVoided === true) return { text: '送れない（確定した記録がない）', attention: false }
      if (b.previousAttemptNotDelivered) return { text: notDeliveredText, attention: true }
      // 同じ日・同じ診療科の2つ目の受付：送り忘れの未送信と見分ける（HZ-107、billing-link.md 6.4節）。ZERO からは送れず、レセコンで直接扱う。
      return b.sameDayVisitSubmittedElsewhere ? { text: '未送信（同じ日・同じ診療科は別の受付で送信済み）', attention: false } : { text: '未送信', attention: false }
    case 'sending':
      return { text: '送信中', attention: false }
    case 'accepted':
      return { text: '受理', attention: false }
    case 'accepted_with_warning':
      // 受理と同じ見た目にしない（billing-medical-data.md 6.5。REQ-502 の2）。
      return { text: `警告つき受理（符号 ${b.warningCode ?? '―'}。レセコンで内容を確かめる）`, attention: true }
    case 'partial':
      return { text: '要対応：一部だけ登録', attention: true }
    case 'rejected':
      return { text: `要対応：拒否（${b.rejectionCategory === null ? '理由の分類なし' : rejectionLabels[b.rejectionCategory]}）`, attention: true }
    case 'unknown':
      return { text: '要対応：不明（照会が要る）', attention: true }
    case 'conflict':
      // 受理・不明と同じ文字にしない（billing-link-m3.md 6.3、HZ-107。文言は billing-link-m3-ui.md 6.1）。
      return { text: '要対応：相違（レセコンに内容の違う受付がある）', attention: true }
  }
}

/** 会計連携の絞り込みの選択肢（billing-link-m3-ui.md 6.3）。文字は列の文字の「要対応：」を除いたもの。警告つき受理は BL-4 で足す。 */
export type BillingFilter = 'all' | 'attention' | 'rejected' | 'unknown' | 'conflict' | 'unlinked' | 'accepted_with_warning' | 'partial' | 'changed' | 'medical_data_not_sent'

export const billingFilterLabels: Record<BillingFilter, string> = {
  all: 'すべて',
  attention: '会計連携の要対応だけ',
  rejected: '拒否',
  unknown: '不明',
  conflict: '相違',
  unlinked: '未結び付け',
  accepted_with_warning: '警告つき受理',
  partial: '一部だけ登録',
  changed: '送った後に変わった',
  medical_data_not_sent: '中途データ：未送信',
}

/** 行の会計連携の状態を、絞り込みの値で読む（取消の行と、選択肢にない状態は null）。 */
function billingFilterKey(row: Pick<EncounterRow, 'status' | 'billing'>): Exclude<BillingFilter, 'all' | 'attention'> | null {
  if (row.status === 'cancelled') return null
  const b = row.billing
  if (b.status === 'unknown') return 'unknown'
  if (b.mode === 'receipt_visit_link') return b.linked ? null : 'unlinked'
  if (b.status === 'rejected') return 'rejected'
  if (b.status === 'conflict') return 'conflict'
  return null
}

/** 絞り込みに行が当たるか（6.3）。「要対応だけ」は見出しの件数と同じ数え方（列の注意の枠）。 */
export function matchesBillingFilter(row: Pick<EncounterRow, 'status' | 'billing'> & { readonly recordsAllVoided?: boolean }, filter: BillingFilter): boolean {
  if (filter === 'all') return true
  if (filter === 'attention') return billingCell(row).attention
  if (filter === 'changed') return hasChanged(row)
  if (filter === 'medical_data_not_sent') return medicalDataNotSent(row) || (row.status !== 'cancelled' && awaitsResend(row.billing.medicalData, receiptVisitStop(row.billing)))
  // 来院の送信か中途データの送信のどちらかの状態が当たる受付を出す（billing-medical-data.md 6.3。REQ-502 の4）。
  const md = row.status === 'cancelled' ? null : row.billing.medicalData
  if (md !== null && md !== undefined && (filter === 'rejected' || filter === 'unknown' || filter === 'conflict' || filter === 'accepted_with_warning' || filter === 'partial')) {
    // 削除済みの行は、送信の状態の文字（「一部だけ登録」など）を列に出さないので当てない
    if (md.status === filter && md.deletion !== 'deleted') return true
    if (filter === 'unknown' && md.deletion === 'unknown') return true
  }
  if (filter === 'accepted_with_warning' || filter === 'partial') return row.status !== 'cancelled' && row.billing.status === filter
  return billingFilterKey(row) === filter
}

/** 見出しの内訳の言葉。並びは表示の順（billing-link-m3-ui.md 6.3。列と絞り込みの言葉にそろえる）。 */
const attentionParts = [
  ['rejected', '拒否'],
  ['unknown', '不明'],
  ['conflict', '相違'],
  ['unlinked', '未結び付け'],
  ['partial', '一部だけ登録'],
  ['not_delivered', '前回届かなかった'],
  ['no_billing_mark', '会計待ちが付いていない'],
  ['accepted_with_warning', '警告つき受理'],
  ['changed', '送った後に変わった'],
  ['resend', '削除の後に送り直していない'],
  ['deletion', '削除できていない'],
  ['other', 'そのほか'],
] as const
type AttentionKey = (typeof attentionParts)[number][0]

type AttentionRow = Pick<EncounterRow, 'status' | 'billing'> & { readonly recordsAllVoided?: boolean }

/**
 * 要対応の行を、見出しの内訳のどれに数えるか（1つの行は1つだけ。billing-link-m3-ui.md 6.3 の順）。
 * 当てはまらない行を、具体的な名前の区分に落とさない（「前回届かなかった」と読むと、レセコンに入っている分をもう一度入れる。HZ-107）。
 */
function attentionKey(row: AttentionRow): AttentionKey {
  // 1. 来院の状態
  const visit = billingFilterKey(row)
  if (visit === 'rejected' || visit === 'unknown' || visit === 'conflict' || visit === 'unlinked') return visit
  // 2. 中途データの削除
  const md = row.billing.medicalData ?? null
  if (awaitsResend(md, receiptVisitStop(row.billing))) return 'resend'
  if (md !== null && md.deletion !== null && md.deletion !== 'deleted' && deletionText(md.deletion).attention) return md.deletion === 'unknown' ? 'unknown' : 'deletion'
  // 3. 中途データの状態。削除済みの行は、送信の状態の文字を列に出さないので、ここから下のどれにも数えない
  const sent = md !== null && md.deletion !== 'deleted' ? md : null
  if (sent?.status === 'rejected' || sent?.status === 'unknown' || sent?.status === 'conflict') return sent.status
  // 4〜7. レセコンに一部だけ入った・届いていない・会計待ちが付いていない・警告つきで入った（来院か中途データのどちらか）
  if (row.billing.status === 'partial' || sent?.status === 'partial') return 'partial'
  if (visitBillingCell(row).text === notDeliveredText || sentText(sent)?.text === notDeliveredText) return 'not_delivered'
  // 警告つき受理で会計待ちも付いていない中途データは、ここに数える（絞り込みのない、すぐに直す方の言葉を見出しに残す。警告は絞り込みでも拾える）
  if ((sent?.status === 'accepted' || sent?.status === 'accepted_with_warning') && sent.awaitingBillingMark === 'failed') return 'no_billing_mark'
  if (row.billing.status === 'accepted_with_warning' || sent?.status === 'accepted_with_warning') return 'accepted_with_warning'
  // 8. 上のどれでもなく、印だけで要対応の行。9. どれにも当たらない要対応の行（起きない想定）
  const withoutChange = { ...row, billing: { ...row.billing, changedAfterSubmission: null } }
  return hasChanged(row) && !billingCell(withoutChange).attention ? 'changed' : 'other'
}

/** 見出しの「会計連携の要対応：N件（内訳）」（14.3節）。0件でも出す。内訳の合計は N と同じで、0件の区分は出さない。 */
export function attentionSummary(rows: readonly AttentionRow[]): string {
  const keys = rows.filter((row) => billingCell(row).attention).map(attentionKey)
  const parts = attentionParts.map(([key, label]) => ({ label, count: keys.filter((k) => k === key).length })).filter((p) => p.count > 0)
  return parts.length === 0 ? `会計連携の要対応：${keys.length}件` : `会計連携の要対応：${keys.length}件（${parts.map((p) => `${p.label} ${p.count}`).join('・')}）`
}

/**
 * 画面R1 の［受付を取り消す］を押せるか（record-corrections.md 16.9 の表、6.6）。
 * 「診察終了」は記録がすべて取消されているときだけ押せる。「会計待ち」は押せない（BL-5 #431）。「会計済み」も押せない（記録がある。#542）。
 */
export function canCancelEncounter(row: Pick<EncounterRow, 'status' | 'recordsAllVoided'>): boolean {
  if (row.status === 'cancelled' || row.status === 'awaiting_billing' || row.status === 'settled') return false
  if (row.status === 'examination_finished') return row.recordsAllVoided
  return true
}

/** 画面R1 の操作の帯に出す、［受付を取り消す］の近くの文（16.9 の表）。出す文がなければ null。 */
export function cancelHint(row: Pick<EncounterRow, 'status' | 'recordsAllVoided'>): string | null {
  if (row.status === 'awaiting_billing') return '会計連携へ送った後のため、ここでは取り消せません（レセコンの側の受付の取消が要ります）'
  if (row.status === 'settled') return '会計済みのため、ここでは取り消せません（レセコンの側で確かめてください）'
  if (row.status === 'examination_finished') {
    return row.recordsAllVoided
      ? 'この受付の医師の記録はすべて取消されています。処方が残っていなければ、来院していない患者の受付は取り消せます（記録の取消では処方は取消されません）'
      : '記録があるため取り消せません'
  }
  return null
}
