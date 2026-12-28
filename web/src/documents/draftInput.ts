// 文書の下書きの欄の入力（docs/specs/documents.md 6.4・20.5）：読んだ値から入力を作り、送る形にし、書けない入力を見分ける。
import { parseDateInput } from '../appointments/format'
import { todayIso } from '../billing/receiptFormat'
import { formatDate } from '../ui'
import type { DocumentField, MyDraft, PlanRound, SentField, SourceRef } from './api'
import { isChoiceKind, isListKind, isValueKind, originOf, type ValueOrigin } from './text'

/** 1つの欄の入力。どの種類の欄でも同じ形で持ち、使う項目は欄の種類で決まる。 */
export type FieldInput = { readonly text: string; readonly checked: boolean; readonly selected: readonly string[]; readonly value: string; readonly value2: string; readonly valueDate: string }

/** 欄の外の入力（記入日・初回か継続・何回目）。 */
/** correctionReason は、訂正の下書きだけで使う（新しい文書では空のまま）。 */
export type HeadInput = { readonly entryDate: string; readonly roundKind: '' | PlanRound['kind']; readonly roundNumber: string; readonly correctionReason: string }

export type DraftInput = { readonly head: HeadInput; readonly fields: Readonly<Record<string, FieldInput>> }

const isEditable = (f: DocumentField) => f.kind === 'text' || f.kind === 'understood_check' || isChoiceKind(f.kind) || isValueKind(f.kind) || isListKind(f.kind)
export const editableFields = (fields: readonly DocumentField[]) => fields.filter(isEditable)

export const inputOf = (f: DocumentField): FieldInput => ({
  text: f.text ?? '',
  checked: f.checked,
  selected: f.selected,
  value: f.value ?? '',
  value2: f.value2 ?? '',
  valueDate: f.valueDate === null ? '' : formatDate(f.valueDate),
})

export const draftInputOf = (d: MyDraft): DraftInput => ({
  head: { entryDate: d.entryDate === null ? '' : formatDate(d.entryDate), roundKind: d.planRound?.kind ?? '', roundNumber: d.planRound?.number == null ? '' : String(d.planRound.number), correctionReason: d.correctionReason ?? '' },
  fields: Object.fromEntries(editableFields(d.fields).map((f) => [f.fieldKey, inputOf(f)])),
})

export const sameField = (a: FieldInput, b: FieldInput): boolean =>
  a.text === b.text && a.checked === b.checked && a.value === b.value && a.value2 === b.value2 && a.valueDate === b.valueDate && a.selected.length === b.selected.length && a.selected.every((k) => b.selected.includes(k))
export const sameHead = (a: HeadInput, b: HeadInput): boolean => a.entryDate === b.entryDate && a.roundKind === b.roundKind && a.roundNumber === b.roundNumber && a.correctionReason === b.correctionReason

const blankToNull = (v: string): string | null => (v.trim() === '' ? null : v.trim().normalize('NFKC'))

/**
 * 値の欄の、比べる・送る値の組。全角の数字などを直すのは、手で打った値だけ。差し込んだ値と文字のまま同じなら、検査会社から届いた文字のまま扱う
 * （サーバーは文字のまま比べる。直して送ると、触っていない値が「手で直した・日付なし」に変わるか、下書き全体が断られる。HZ-587・HZ-110）。
 */
function valuesOf(f: DocumentField, input: FieldInput): { readonly value: string | null; readonly value2: string | null } {
  const { source } = f
  if (source !== null && input.value === (source.value ?? '') && input.value2 === (source.value2 ?? '')) return { value: source.value, value2: source.value2 }
  return { value: blankToNull(input.value), value2: blankToNull(input.value2) }
}

/** 今の入力での、値の由来（読んだ時の由来でなく、打った値と差し込んだ値を比べる）。 */
export const inputOrigin = (f: DocumentField, input: FieldInput): ValueOrigin => originOf({ source: f.source, ...valuesOf(f, input) })

const futureDate = () => `今日より後の日付は入れられません（例：${formatDate(todayIso())}）`
const badDate = () => `日付の形が違います（例：${formatDate(todayIso())}）`
/** 日付の入力の誤り（空は誤りにしない）。 */
export function dateError(text: string): string | null {
  if (text.trim() === '') return null
  const iso = parseDateInput(text)
  return iso === null ? badDate() : iso > todayIso() ? futureDate() : null
}

/** 値の欄の誤り（サーバーの決まりと同じ。CheckValue）。 */
export function valueError(f: DocumentField, input: FieldInput): string | null {
  const { value, value2 } = valuesOf(f, input)
  if (f.source !== null && value === null && value2 === null) return '差し込んだ値を消すときは、［差し込みを外す］を押してください'
  if (f.kind === 'blood_pressure' && (value === null) !== (value2 === null)) return '上と下の両方を入れてください'
  if (inputOrigin(f, input) === 'inserted') return null
  return [value, value2].some((v) => v !== null && (!/^[<>]?\d+(\.\d+)?$/.test(v) || v.length > 10)) ? '数字と小数点、先頭の < > だけを、10字までで入れてください（例：58.4）' : null
}

/** 値の日付を付けられるのは、手で直した・手で入れた値だけ。 */
export const datable = (origin: ValueOrigin) => origin === 'edited' || origin === 'manual'
export const maxTextLength = 1000
export const textError = (input: FieldInput): string | null => (input.text.length > maxTextLength ? `${maxTextLength}文字までで入れてください（今 ${input.text.length}文字）` : null)
/** 継続を選んだが、何回目かをまだ入れていない。誤りの形にはせず、確定できない理由にだけ出す（UI-6-4）。 */
export const roundBlank = (head: HeadInput): boolean => head.roundKind === 'continuation' && head.roundNumber.trim() === ''
export const roundError = (head: HeadInput): string | null =>
  head.roundKind !== 'continuation' || /^([2-9]|[1-9]\d{1,2})$/.test(head.roundNumber.trim().normalize('NFKC')) ? null : '継続の何回目かを、2〜999 の数字で入れてください（例：2）'

/** 送れない入力のある欄か。 */
export const fieldInvalid = (f: DocumentField, input: FieldInput): boolean =>
  f.kind === 'text' ? textError(input) !== null : isValueKind(f.kind) && (valueError(f, input) !== null || (datable(inputOrigin(f, input)) && dateError(input.valueDate) !== null))
const datesInvalid = (head: HeadInput): boolean => dateError(head.entryDate) !== null || roundError(head) !== null
const REASON_MAX = 200
/** 訂正の理由（1〜200字。空は、書いている間は誤りにしない）。 */
export const reasonError = (head: HeadInput): string | null => {
  const n = head.correctionReason.trim().length
  return n > REASON_MAX ? `${REASON_MAX}文字までで入れてください（今 ${n}文字）` : null
}
export const headInvalid = (head: HeadInput): boolean => datesInvalid(head) || reasonError(head) !== null
/** 今の入力のうち、送れるもの（直すまで送れないものは、保存してある値のまま）。 */
export const sendableHead = (now: HeadInput, saved: HeadInput): HeadInput => ({
  ...(datesInvalid(now) ? saved : now),
  correctionReason: reasonError(now) === null ? now.correctionReason : saved.correctionReason,
})
export const sentReason = (head: HeadInput): string | null => (head.correctionReason.trim() === '' ? null : head.correctionReason.trim())

const refOf = (s: SourceRef): SourceRef => ({ sourceKind: s.sourceKind, sourceId: s.sourceId, source2Id: s.source2Id })

/** 差し込む・外す操作。値は送らない（6.4 の3。前の差し込みの値が、新しい出所つきの値として残らないように）。 */
export type SourceChange = { readonly fieldKey: string; readonly add: SourceRef | null; readonly remove: string | null }

/** 1つの欄を、保存の本文の形にする。 */
export function sentField(f: DocumentField, input: FieldInput, change: SourceChange | null): SentField {
  const { fieldKey } = f
  if (f.kind === 'text') return { fieldKey, text: input.text === '' ? null : input.text }
  if (f.kind === 'understood_check') return { fieldKey, checked: input.checked }
  if (isChoiceKind(f.kind)) return { fieldKey, selected: f.choices.filter((c) => input.selected.includes(c.choiceKey)).map((c) => c.choiceKey) }
  if (isListKind(f.kind)) {
    const kept = f.sources.filter((s) => change === null || change.remove !== s.sourceId).map(refOf)
    return { fieldKey, sources: change?.add == null ? kept : [...kept, refOf(change.add)] }
  }
  if (change !== null) return { fieldKey, value: null, value2: null, valueDate: null, source: change.add === null ? null : refOf(change.add) }
  return {
    fieldKey,
    ...valuesOf(f, input),
    valueDate: datable(inputOrigin(f, input)) ? parseDateInput(input.valueDate) : null,
    source: f.source === null ? null : refOf(f.source),
  }
}

export const sentRound = (head: HeadInput): PlanRound | null =>
  head.roundKind === '' ? null : { kind: head.roundKind, number: head.roundKind === 'initial' || head.roundNumber.trim() === '' ? null : Number(head.roundNumber.trim().normalize('NFKC')) }
export const sentEntryDate = (head: HeadInput): string | null => parseDateInput(head.entryDate)

/** 欄に何か書いてあるか（写すと消える文があるか）。 */
export const hasContent = (f: DocumentField, input: FieldInput): boolean => (f.kind === 'text' ? input.text !== '' : isChoiceKind(f.kind) && input.selected.length > 0)

/** 確定に要るのに空の欄（DocumentService.MissingItems と同じ決まり。様式の順）。 */
export function emptyRequired(fields: readonly DocumentField[], input: DraftInput): DocumentField[] {
  return fields.filter((f) => {
    if (f.kind === 'entry_date') return sentEntryDate(input.head) === null
    if (f.kind === 'plan_round') return input.head.roundKind === ''
    const v = input.fields[f.fieldKey]
    if (!f.required || v === undefined) return false
    if (f.kind === 'text') return v.text.trim() === ''
    if (f.kind === 'understood_check') return !v.checked
    if (isChoiceKind(f.kind)) return v.selected.length === 0
    if (isValueKind(f.kind)) return blankToNull(v.value) === null
    return isListKind(f.kind) && f.sources.length === 0
  })
}
