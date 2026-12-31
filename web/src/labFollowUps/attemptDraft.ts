// 連絡の試みの書きかけ（docs/specs/lab-result-followups.md 13.4 の4・5）。画面の外（指示の並び）が、指示の ID ごとに持つ。
import type { AttemptInput } from './api'
import type { Fixed } from './sending'

/** 「連絡した日」「時刻」の欄に打った文字。 */
export type AttemptAt = { readonly date: string; readonly time: string }

/** 書きかけ。at は、職員が日時を変えたときだけ（変えていなければ null で、書式を開いた時刻から始める）。held は、記録できたか分からない送信。 */
export type AttemptDraft = { readonly at: AttemptAt | null; readonly method: string; readonly result: string; readonly note: string; readonly held: Fixed<AttemptInput> | null }

export const emptyDraft: AttemptDraft = { at: null, method: 'phone', result: '', note: '', held: null }

/** 離れると失われる入力があるか（UI-3-8）。 */
export const draftDirt = (d: AttemptDraft): 'unknown' | 'input' | false =>
  d.held !== null ? 'unknown' : d.at !== null || d.method !== emptyDraft.method || d.result !== '' || d.note !== '' ? 'input' : false
