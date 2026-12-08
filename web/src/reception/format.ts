// 受付の画面の表示の形（docs/specs/visit-flow.md 14.3〜14.5節）。
// 時刻は診療日と同じ Asia/Tokyo で出す（診療日はサーバーが Asia/Tokyo で決める。visit-flow.md 5.1節）。
// 待ち時間は、一覧を読んだときのサーバーの時刻（serverNow）と受付時刻の差で出し、端末の時計を使わない（14.3節）。
import type { BillingView, EncounterRow, EncounterStatus, VisitKind } from './api'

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
  in_examination: '診察中',
  examination_finished: '診察終了',
  awaiting_billing: '会計待ち',
  cancelled: '取消',
}

export const visitKindLabels: Record<VisitKind, string> = { first: '初診', return: '再診' }

/**
 * 待ち時間（14.3節）。取消と会計待ちの行は「―」（待っていない）。
 * 受付時刻がサーバーの時刻より後（時計の誤差）は0分とする。
 */
export function waitingText(row: Pick<EncounterRow, 'status' | 'acceptedAt'>, serverNow: string): string {
  if (row.status === 'cancelled' || row.status === 'awaiting_billing') return '―'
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

/** 会計連携の列の文字と、注意の枠を付けるか（14.3節の表）。 */
export function billingCell(row: Pick<EncounterRow, 'status' | 'billing'> & { readonly recordsAllVoided?: boolean }): { text: string; attention: boolean } {
  if (row.status === 'cancelled') return { text: '―', attention: false }
  // 診察終了より前の行は送れないので「未送信」と出さない（送るべき行と、まだ送れない行を見分ける）。
  if (row.status === 'accepted' || row.status === 'in_examination') return { text: '―（診察の後）', attention: false }
  const b = row.billing
  switch (b.status) {
    case 'not_submitted':
      // 記録がすべて取消された「診察終了」の受付は送れない（409 no-finalized-record。record-corrections.md 16.9）。送るべき行と見分ける。
      if (row.status === 'examination_finished' && row.recordsAllVoided === true) return { text: '送れない（確定した記録がない）', attention: false }
      if (b.previousAttemptNotDelivered) return { text: '要対応：未送信（前回は届かなかった）', attention: true }
      // 同じ日・同じ診療科の2つ目の受付：送り忘れの未送信と見分ける（HZ-107、billing-link.md 6.4節）。ZERO からは送れず、レセコンで直接扱う。
      return b.sameDayVisitSubmittedElsewhere ? { text: '未送信（同じ日・同じ診療科は別の受付で送信済み）', attention: false } : { text: '未送信', attention: false }
    case 'sending':
      return { text: '送信中', attention: false }
    case 'accepted':
      return { text: '受理', attention: false }
    case 'rejected':
      return { text: `要対応：拒否（${b.rejectionCategory === null ? '理由の分類なし' : rejectionLabels[b.rejectionCategory]}）`, attention: true }
    case 'unknown':
      return { text: '要対応：不明（照会が要る）', attention: true }
    case 'conflict':
      // 受理・不明と同じ文字にしない（billing-link-m3.md 6.3、HZ-107。文言は billing-link-m3-ui.md 6.1）。
      return { text: '要対応：相違（レセコンに内容の違う受付がある）', attention: true }
  }
}

/** 見出しの「会計連携の要対応：N件（内訳）」（14.3節）。0件でも出す。 */
export function attentionSummary(rows: readonly Pick<EncounterRow, 'status' | 'billing'>[]): string {
  let rejected = 0
  let unknown = 0
  let conflict = 0
  let notDelivered = 0
  for (const row of rows) {
    if (!billingCell(row).attention) continue
    if (row.billing.status === 'rejected') rejected++
    else if (row.billing.status === 'unknown') unknown++
    else if (row.billing.status === 'conflict') conflict++
    else notDelivered++
  }
  const total = rejected + unknown + conflict + notDelivered
  const parts = [
    rejected > 0 ? `拒否 ${rejected}` : null,
    unknown > 0 ? `不明 ${unknown}` : null,
    conflict > 0 ? `相違 ${conflict}` : null,
    notDelivered > 0 ? `前回届かなかった ${notDelivered}` : null,
  ].filter((p) => p !== null)
  return parts.length === 0 ? `会計連携の要対応：${total}件` : `会計連携の要対応：${total}件（${parts.join('・')}）`
}

/**
 * 画面R1 の［受付を取り消す］を押せるか（record-corrections.md 16.9 の表、6.6）。
 * 「診察終了」は記録がすべて取消されているときだけ押せる。「会計待ち」は押せない（BL-5 #431）。
 */
export function canCancelEncounter(row: Pick<EncounterRow, 'status' | 'recordsAllVoided'>): boolean {
  if (row.status === 'cancelled' || row.status === 'awaiting_billing') return false
  if (row.status === 'examination_finished') return row.recordsAllVoided
  return true
}

/** 画面R1 の操作の帯に出す、［受付を取り消す］の近くの文（16.9 の表）。出す文がなければ null。 */
export function cancelHint(row: Pick<EncounterRow, 'status' | 'recordsAllVoided'>): string | null {
  if (row.status === 'awaiting_billing') return '会計連携へ送った後のため、ここでは取り消せません（レセコンの側の受付の取消が要ります）'
  if (row.status === 'examination_finished') {
    return row.recordsAllVoided
      ? 'この受付の医師の記録はすべて取消されています。処方が残っていなければ、来院していない患者の受付は取り消せます（記録の取消では処方は取消されません）'
      : '記録があるため取り消せません'
  }
  return null
}
