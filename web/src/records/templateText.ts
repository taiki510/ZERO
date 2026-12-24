// テンプレートの答えを文にする決まりと、下書きの欄の後ろに足す決まり（#547。docs/specs/record-templates.md 6.1〜6.3節）。
// 画面の中の純粋な関数だけを置く。サーバーは文を作らない。答えのない項目に「なし」などを補わない。
import { fieldLabels as nutritionLabels } from '../nutritionRecords/draftEdit'
import { fieldMaxLength, soapFields, soapLabels, type Soap, type SoapField } from './api'
import { templateUnitLabels, type TemplateItem, type TemplateSection, type TemplateTarget } from './templateApi'

/** 1つの項目への答え。choices は選んだ選択肢の番号（並びの順）、value は数値の欄に打った文字、include は決まった文を入れるか。 */
export type Answer = { readonly choices: readonly number[]; readonly value: string; readonly include: boolean }

export const noAnswer: Answer = { choices: [], value: '', include: false }

/** 答えは項目の番号（並びの順）で持つ。 */
export type Answers = Readonly<Record<number, Answer>>

export const sectionLetters: Record<SoapField, string> = { subjective: 'S', objective: 'O', assessment: 'A', plan: 'P' }

/** 4欄の名前。栄養指導の記録は O の名前が違う（nutrition-records.md 15.5）。 */
export const soapLabelsOf = (target: TemplateTarget | ''): Readonly<Record<SoapField, string>> => (target === 'nutrition_guidance' ? nutritionLabels : soapLabels)

/** 数値の欄の誤りの文（なければ null。空は「答えていない」で誤りではない）。0以上、整数部6桁まで、小数は項目の桁まで。直さず、丸めない。 */
export function numberError(item: TemplateItem, value: string): string | null {
  if (value === '') return null
  const label = item.label ?? ''
  const decimals = item.decimalPlaces ?? 0
  const match = /^([0-9]+)(?:\.([0-9]+))?$/.exec(value)
  if (match === null) return `${label}は半角の数字で入れてください（例：12）。`
  if (match[1].length > 6) return `${label}は整数の部分を6桁までで入れてください。`
  if (match[2] !== undefined && match[2].length > decimals)
    return decimals === 0 ? `${label}は整数で入れてください（例：12）。` : `${label}は小数${decimals}桁までで入れてください（例：7.5）。`
  return null
}

/** 何か1つでも答えたか（誤りのある数値も「答えた」に数え、押したときに誤りを示す）。 */
export function hasAnswer(items: readonly TemplateItem[], answers: Answers): boolean {
  return items.some((item, i) => {
    const a = answers[i] ?? noAnswer
    return item.kind === 'text' ? a.include : item.kind === 'choice' ? a.choices.length > 0 : a.value !== ''
  })
}

/** 誤りのある数値の欄の、最初の項目の番号（なければ null）。 */
export function firstInvalid(items: readonly TemplateItem[], answers: Answers): number | null {
  const i = items.findIndex((item, n) => item.kind === 'number' && numberError(item, (answers[n] ?? noAnswer).value) !== null)
  return i < 0 ? null : i
}

/** 1つの項目の文（入らなければ null）。 */
function lineOf(item: TemplateItem, a: Answer): string | null {
  if (item.kind === 'text') return a.include ? item.body : null
  if (item.kind === 'choice') {
    const picked = item.choices.filter((_, i) => a.choices.includes(i))
    return picked.length === 0 ? null : `${item.label}：${picked.join('、')}`
  }
  if (a.value === '' || numberError(item, a.value) !== null) return null
  return `${item.label}：${a.value} ${templateUnitLabels[item.unit ?? '']}`
}

/** 欄ごとの入る文（項目の番号の順に改行でつなぐ。入る文のない欄はない）。 */
export function composedText(items: readonly TemplateItem[], answers: Answers): Partial<Record<TemplateSection, string>> {
  const out: Partial<Record<TemplateSection, string>> = {}
  items.forEach((item, i) => {
    const line = lineOf(item, answers[i] ?? noAnswer)
    if (line === null) return
    const before = out[item.section]
    out[item.section] = before === undefined ? line : `${before}\n${line}`
  })
  return out
}

/** 「入らない項目」の並び（欄の順、欄の中は項目の順）。欄が1つの場所（予診の聞き取り）では、欄の頭の文字を付けない。 */
export function excludedItems(items: readonly TemplateItem[], answers: Answers, sections: readonly TemplateSection[] = soapFields): string[] {
  const head = (field: TemplateSection) => (sections.length === 1 || field === 'interview' ? '' : `${sectionLetters[field]}：`)
  return sections.flatMap((field) =>
    items.flatMap((item, i) => {
      if (item.section !== field) return []
      const a = answers[i] ?? noAnswer
      if (lineOf(item, a) !== null) return []
      if (item.kind === 'text') {
        const start = Array.from((item.body ?? '').split('\n')[0]).slice(0, 10).join('')
        return [`${head(field)}文「${start}…」`]
      }
      const invalid = item.kind === 'number' && numberError(item, a.value) !== null
      return [`${head(field)}${item.label}${invalid ? '（直してください）' : ''}`]
    }),
  )
}

export type InsertPlan =
  | { readonly ok: true; readonly next: Soap; readonly addedLines: Partial<Record<SoapField, number>> }
  | { readonly ok: false; readonly field: SoapField; readonly length: number }

/** 1つの欄の今の文の後ろに足す。今の文は置き換えない・消さない。上限を超えるかは ok で返す。 */
export function appendText(now: string, text: string, maxLength: number): { readonly ok: boolean; readonly next: string; readonly addedLines: number } {
  const next = now === '' || now.endsWith('\n') ? `${now}${text}` : `${now}\n${text}`
  return { ok: next.length <= maxLength, next, addedLines: text.split('\n').length }
}

/** SOAP の欄の後ろに足す。どれかの欄が上限を超えるなら、どの欄にも入れない。 */
export function planInsert(current: Soap, added: Partial<Record<TemplateSection, string>>): InsertPlan {
  const next: Record<SoapField, string> = { subjective: current.subjective, objective: current.objective, assessment: current.assessment, plan: current.plan }
  const addedLines: Partial<Record<SoapField, number>> = {}
  for (const field of soapFields) {
    const text = added[field]
    if (text === undefined) continue
    const one = appendText(current[field], text, fieldMaxLength)
    if (!one.ok) return { ok: false, field, length: one.next.length }
    next[field] = one.next
    addedLines[field] = one.addedLines
  }
  return { ok: true, next, addedLines }
}
