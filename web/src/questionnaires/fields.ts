// 書き写しの欄の値と、履歴の読みの状態（questionnaire-intake.md 17.5・17.6）。部品（Parts.tsx）と画面で使う。
import type { History, Presence, Questionnaire } from './api'
import { difference, type Difference } from './text'

/** 1つの欄の入力。あり・なし・分からないと詳細は、合わせて1つの欄として扱う（コメント 3-B）。 */
export type FieldValue = { readonly presence: Presence | null; readonly text: string; /** ［なし］を選んで消した詳細（選び直したら戻す）。 */ readonly kept?: string }
export const emptyValue: FieldValue = { presence: null, text: '' }
export type Field = { readonly key: string; readonly name: string; readonly kind: 'presence' | 'text' | 'free'; readonly standardKind?: string | null }
export const isAnswered = (f: Field, v: FieldValue) => (f.kind === 'presence' ? v.presence !== null : v.text.trim() !== '')
export const maxLength = (f: Field) => (f.kind === 'free' ? 4000 : 1000)
/** 送れない入力の文。なければ null。 */
export function fieldError(f: Field, v: FieldValue): string | null {
  if (v.text.trim().length > maxLength(f)) return `${maxLength(f)}文字までにしてください（今 ${v.text.trim().length}文字）。`
  if (f.kind === 'presence' && v.presence === null && v.text.trim() !== '') return 'あり・なし・分からないのどれかを選んでください。'
  return null
}

export type HistoryView = { readonly status: 'none' | 'loading' | 'failed' } | { readonly status: 'ok'; readonly data: History }

/** 今の問診と同じ変更の番号の履歴だけを、差の表に使う。 */
export const differenceOf = (q: Questionnaire, history: HistoryView): Difference | null => (history.status === 'ok' && history.data.changeNumber === q.changeNumber ? difference(q, history.data) : null)
