// 書き写しの欄の値と、履歴の読みの状態（questionnaire-intake.md 17.5・17.6）。部品（Parts.tsx）と画面で使う。
import type { Answer, History, Presence, Questionnaire } from './api'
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
  if (f.kind !== 'presence' || v.text.trim() === '') return null
  if (v.presence === null) return 'あり・なし・分からないのどれかを選んでください。'
  // 選び違いのほうに倒さない：詳細を黙って捨てず、「なし　ペニシリン」のまま保存もしない（HZ-614）
  if (v.presence === 'no') return '「なし」なのに詳細が入っています。選びを直すか、詳細を消してください。'
  return null
}

export const sameValue = (a: FieldValue, b: FieldValue) => a.presence === b.presence && a.text === b.text
/** 今の版に保存されている値。 */
export const storedValue = (q: Questionnaire | null, key: string): FieldValue => {
  if (key === 'free') return { presence: null, text: q?.entry?.freeText ?? '' }
  const a: Answer | undefined = q?.entry?.answers.find((x) => x.itemId === key)
  return a === undefined ? emptyValue : { presence: a.presence, text: a.text ?? '' }
}

/**
 * 書きかけ。触った欄だけを持ち、触っていない欄はいつも base の内容を出す（別の職員の直しを、古い申告で黙って戻さない。コメント 3-B、HZ-625）。
 * base は、欄と送る変更の番号のもと。書きかけがある間は［読み直す］か保存の 409 の後の読み直しでだけ進める。
 */
export type Form = { readonly base: Questionnaire | null; readonly touched: Readonly<Record<string, FieldValue>>; /** 読み直しをまたいだ触った欄（違えば「今保存されている内容」を添える）。 */ readonly compare: readonly string[] }
export const cleanForm: Form = { base: null, touched: {}, compare: [] }
export const hasInput = (f: Form) => Object.keys(f.touched).length > 0
/**
 * 読み直した内容に書きかけを載せ替える。保存されている内容と同じになった欄は、触っていない扱いに戻す：
 * 残すと、保存は届いたが応答がなかった欄が、後で別の職員が直した申告を戻す（HZ-625）。画面は前後の空白を落として送るので、それだけの違いも同じとみなす。
 */
export function rebase(f: Form, q: Questionnaire): Form {
  const touched = Object.fromEntries(
    Object.entries(f.touched).filter(([key, v]) => {
      const s = storedValue(q, key)
      return v.presence !== s.presence || v.text.trim() !== s.text.trim()
    }),
  )
  const keys = Object.keys(touched)
  return keys.length === 0 ? cleanForm : { base: q, touched, compare: keys }
}

export type HistoryView = { readonly status: 'none' | 'loading' | 'failed' } | { readonly status: 'ok'; readonly data: History }

/** 今の問診と同じ変更の番号の履歴だけを、差の表に使う。 */
export const differenceOf = (q: Questionnaire, history: HistoryView): Difference | null => (history.status === 'ok' && history.data.changeNumber === q.changeNumber ? difference(q, history.data) : null)
