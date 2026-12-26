// 書き写しの欄の値と、履歴の読みの状態（questionnaire-intake.md 17.5・17.6）。部品（Parts.tsx）と画面で使う。
import type { KeyboardEvent } from 'react'
import { standardOrder, type Answer, type History, type Item, type Presence, type Questionnaire } from './api'
import { difference, droppedText, freeTextName, renamedText, savedAsText, type Difference } from './text'

/** 1つの欄の入力。あり・なし・分からないと詳細は、合わせて1つの欄として扱う（コメント 3-B）。 */
export type FieldValue = { readonly presence: Presence | null; readonly text: string; /** ［なし］を選んで消した詳細（選び直したら戻す）。 */ readonly kept?: string }
export const emptyValue: FieldValue = { presence: null, text: '' }
export type Field = { readonly key: string; readonly name: string; readonly kind: 'presence' | 'text' | 'free'; readonly standardKind?: string | null; /** 今は使わない項目。今の版に答えがあるので出している（未入力に戻して保存すると、入れ直せない）。 */ readonly inactive?: boolean; /** 前に読んだ項目の一覧になく、使う項目かは、一覧を読み直すまで分からない。added は、一覧を読んだ後にこの問診へ書き写された答え。unknown は、一覧を読んだ後に問診ごと替わったので、いつの答えかも分からない。 */ readonly unlisted?: 'added' | 'unknown' }
/** 項目の一覧を読んだときの問診（なければ null）と、その版にあった答えの項目。 */
export type Listed = { readonly questionnaireId: string | null; readonly ids: ReadonlySet<string> }
export const listedOf = (q: Questionnaire | null): Listed => ({ questionnaireId: q?.questionnaireId ?? null, ids: new Set((q?.entry?.answers ?? []).map((a) => a.itemId)) })
export const isAnswered = (f: Field, v: FieldValue) => (f.kind === 'presence' ? v.presence !== null : v.text.trim() !== '')
export const maxLength = (f: Field) => (f.kind === 'free' ? 4000 : 1000)
/** 送れない入力の文。なければ null。 */
export function fieldError(f: Field, v: FieldValue): string | null {
  if (v.text.trim().length > maxLength(f)) return `${maxLength(f)}文字までにしてください（今 ${v.text.trim().length}文字）。`
  if (f.kind !== 'presence' || v.text.trim() === '') return null
  if (v.presence === null) return 'あり・なし・分からないのどれかを選んでください。'
  // 選び違いのほうに倒さない：詳細を黙って捨てず、「なし」と薬の名前のまま保存もしない（HZ-614）
  if (v.presence === 'no') return '「なし」なのに詳細が入っています。選びを直すか、詳細を消してください。'
  return null
}

/** 1行の欄の Enter で保存する。日本語の変換を決める Enter では保存しない（17.12、UI-7-5・UI-7-8）。 */
export const saveOnEnter = (e: KeyboardEvent<HTMLInputElement>, save: () => void) => {
  if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.keyCode === 229) return
  e.preventDefault()
  save()
}

export const sameValue = (a: FieldValue, b: FieldValue) => a.presence === b.presence && a.text === b.text
/** 今の版に保存されている値。 */
export const storedValue = (q: Questionnaire | null, key: string): FieldValue => {
  if (key === 'free') return { presence: null, text: q?.entry?.freeText ?? '' }
  const a: Answer | undefined = q?.entry?.answers.find((x) => x.itemId === key)
  return a === undefined ? emptyValue : { presence: a.presence, text: a.text ?? '' }
}

/**
 * 書き写しの欄の並び：標準の4つ → 医療機関の項目 → いまは使わない項目の答え → 自由記述（17.5）。
 * 一覧にも listed にもない答えは、一覧を読んだ後に足された項目かもしれないので、「使わない」と決めつけない（使う項目を未入力に戻させない。HZ-630）。
 * 問診が替わっていたら、listed と比べられない：「開いた後に書き写された」とも言わない。listed が null なら、一覧を読んだ後の変更をまだ受け取っていない。
 */
export const fieldsOf = (items: readonly Item[], q: Questionnaire | null, listed: Listed | null = null): Field[] => {
  const since = (itemId: string): Pick<Field, 'inactive' | 'unlisted'> =>
    listed === null ? { inactive: true } : listed.questionnaireId !== (q?.questionnaireId ?? null) ? { unlisted: 'unknown' } : listed.ids.has(itemId) ? { inactive: true } : { unlisted: 'added' }
  const rank = (kind: string | null) => (kind === null ? standardOrder.length : (standardOrder as readonly string[]).indexOf(kind))
  const known = [...items].sort((a, b) => rank(a.standardKind) - rank(b.standardKind) || a.displayOrder - b.displayOrder)
  // 今の版に答えのある、いまは使わない項目も出す（出さずに保存すると、答えが黙って消える）
  const carried = (q?.entry?.answers ?? []).filter((a) => !known.some((i) => i.itemId === a.itemId))
  return [
    ...known.map((i): Field => ({ key: i.itemId, name: i.name, kind: i.kind, standardKind: i.standardKind })),
    ...carried.map((a): Field => ({ key: a.itemId, name: a.itemName, kind: a.itemKind, standardKind: a.standardKind, ...since(a.itemId) })),
    { key: 'free', name: freeTextName, kind: 'free' },
  ]
}

/**
 * 書きかけ。触った欄だけを持ち、触っていない欄はいつも base の内容を出す（別の職員の直しを、古い申告で黙って戻さない。コメント 3-B、HZ-625）。
 * base は、欄と送る変更の番号のもと。書きかけがある間は［読み直す］か保存の断りの後の読み直しでだけ進める。
 * names は、触った欄ごとの「入力したときの名前」。項目の名前が後で変わっても替えない（選んだ答えの問いを、黙って入れ替えない。17.19 の6の6）。
 */
export type Form = {
  readonly base: Questionnaire | null
  readonly touched: Readonly<Record<string, FieldValue>>
  readonly names: Readonly<Record<string, string>>
  /** 読み直しをまたいだ触った欄（違えば「今保存されている内容」を添える）。 */
  readonly compare: readonly string[]
}
export const cleanForm: Form = { base: null, touched: {}, names: {}, compare: [] }
export const hasInput = (f: Form) => Object.keys(f.touched).length > 0
const pickNames = (names: Form['names'], keys: readonly string[]) => Object.fromEntries(Object.entries(names).filter(([key]) => keys.includes(key)))
/** 1つの欄に入れる。元の内容に戻したら、触っていない扱いに戻す。name は、いま画面に出ている欄の名前（初めて触ったときに覚える）。 */
export function touched(f: Form, q: Questionnaire | null, key: string, value: FieldValue, name: string): Form {
  const base = hasInput(f) ? f.base : q
  const values = { ...f.touched, [key]: value }
  if (sameValue(value, storedValue(base, key))) delete values[key]
  const keys = Object.keys(values)
  return keys.length === 0 ? cleanForm : { ...f, base, touched: values, names: pickNames({ [key]: name, ...f.names }, keys) }
}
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
  return keys.length === 0 ? cleanForm : { base: q, touched, names: pickNames(f.names, keys), compare: keys }
}

// ---- 項目の設定が変わったとき（17.19 の6） ----

/** 書きかけのうち、使わない項目になって欄のなくなったもの。黙って消さず、読める形で残す（6の4）。 */
export type Orphan = { readonly key: string; readonly name: string; readonly value: FieldValue }
export const orphansOf = (f: Form, fields: readonly Field[]): Orphan[] =>
  Object.entries(f.touched).filter(([key]) => !fields.some((x) => x.key === key)).map(([key, value]) => ({ key, name: f.names[key] ?? '', value }))
/** 読み直した項目の一覧と書きかけの食い違いの知らせ：名前が変わった項目（6の6）と、使わなくなった項目（6の4）。 */
export function draftNotes(f: Form, fields: readonly Field[]): string[] {
  const renamed = fields.flatMap((x) => {
    const typed = f.names[x.key]
    // 使わない項目の答えの欄は書き写したときの名前で出るので、項目の名前が変わったとは言えない（欄の下の注記だけを出す）
    return typed === undefined || x.kind === 'free' || x.inactive === true || x.unlisted !== undefined || typed === x.name ? [] : [renamedText(typed, x.name)]
  })
  return [...orphansOf(f, fields).map((o) => droppedText(o.name)), ...renamed]
}

/** 送った書き写しの、答えごとの前の名前。応答の後の読み直しで、保存された答えの名前と比べる（6の5）。 */
export type SentNames = { readonly questionnaireId: string; /** 保存する前の版。 */ readonly versionNumber: number; readonly names: Readonly<Record<string, string>> }
/** 書きかけの欄は「入力したときの名前」、触っていない欄は保存する前の版の名前。 */
export const sentNames = (q: Questionnaire, f: Form, answered: readonly Field[]): SentNames => ({
  questionnaireId: q.questionnaireId, versionNumber: q.entry?.versionNumber ?? 0,
  names: Object.fromEntries(answered.filter((x) => x.kind !== 'free').map((x) => [x.key, f.names[x.key] ?? q.entry?.answers.find((a) => a.itemId === x.key)?.itemName ?? x.name])),
})
/** 読み直した版の答えの名前が、前の名前と違う項目の注意。 */
export const savedAsNotes = (names: Readonly<Record<string, string>>, q: Questionnaire): string[] =>
  (q.entry?.answers ?? []).flatMap((a) => {
    const before = names[a.itemId]
    return before === undefined || before === a.itemName ? [] : [savedAsText(before, a.itemName)]
  })

export type HistoryView = { readonly status: 'none' | 'loading' | 'failed' } | { readonly status: 'ok'; readonly data: History }

/** 今の問診と同じ変更の番号の履歴だけを、差の表に使う。 */
export const differenceOf = (q: Questionnaire, history: HistoryView): Difference | null => (history.status === 'ok' && history.data.changeNumber === q.changeNumber ? difference(q, history.data) : null)
