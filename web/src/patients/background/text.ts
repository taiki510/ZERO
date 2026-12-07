// 節K1・K2・帯2の文を作る関数（画面の部品から分ける）。docs/specs/patient-background.md 13.3〜13.5節。
import { formatDate } from '../format'
import { categoryLabels, type Allergies, type Category, type MedicalBackground } from './api'

export const names = (cs: readonly Category[]) => cs.map((c) => categoryLabels[c]).join('・')

/** まとめの文（13.3節の表）。 */
export function summaryText(a: Allergies): string {
  const s = a.summary
  const hidden = a.hiddenCategories.length > 0 ? `／${names(a.hiddenCategories)}：この職種では表示しない` : ''
  switch (s.overall) {
    case 'present':
      return `アレルギー：あり（${names(s.presentCategories)}）${s.unconfirmedCategories.length > 0 ? `／未確認（${names(s.unconfirmedCategories)}）` : ''}${hidden}`
    case 'unconfirmed':
      return `アレルギー：未確認（${names(s.unconfirmedCategories)}）${hidden}`
    case 'none_confirmed':
      return `アレルギー：なし（確認済み。最も古い確認日 ${formatDate(s.oldestConfirmedOn ?? '')}）`
    case 'none_confirmed_in_visible_scope': {
      const date = formatDate(s.oldestConfirmedOn ?? '')
      const head = a.visibleCategories.length === 1 ? `${names(a.visibleCategories)}アレルギー：なし（確認済み ${date}）` : `${names(a.visibleCategories)}のアレルギー：なし（確認済み。最も古い確認日 ${date}）`
      return `${head}${hidden}`
    }
  }
}


/** 日時を日本時間の YYYY/MM/DD HH:MM で出す（端末の時間帯の設定を使わない。7.1節の日付の決まり）。 */
export function tokyoDateTime(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  const parts = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false }).formatToParts(d)
  const get = (t: string) => parts.find((p) => p.type === t)?.value ?? ''
  return `${get('year')}/${get('month')}/${get('day')} ${get('hour')}:${get('minute')}`
}

/** 状態の1行（畳んだときにも残す。13.5節）。 */
export function medicalStatusLine(m: MedicalBackground): string {
  const h = m.medicalHistory
  const o = m.outsideMedications
  const hs = h.status === 'present' ? `あり（${h.entries.length}件）` : h.status === 'none_confirmed' ? 'なし（確認済み）' : '未確認'
  const os =
    o.status === 'active_present'
      ? `服用中あり（${o.entries.length}件）`
      : o.status === 'none_confirmed'
        ? 'なし（確認済み）'
        : o.discontinuedEntries.length > 0
          ? '未確認（服用中の薬の記録はありません）'
          : '未確認'
  return `既往歴：${hs}　他院の処方薬：${os}${o.discontinuedEntries.length > 0 ? `・服用終了${o.discontinuedEntries.length}件` : ''}`
}
