// テンプレートの入力（画面 TP。#547・#992。record-templates.md 14.6節）の形と、送る前の確かめ（サーバーの 5.3節と同じ決まり。最後の判断はサーバー）。
import { targetSections, type TemplateContent, type TemplateDetail, type TemplateItem, type TemplateKind, type TemplateSection, type TemplateTarget } from './templateApi'

/** 編集中の項目。key は画面の中だけの印（並べ替えても欄の中身が入れ替わらないようにする）。 */
export type EditItem = {
  readonly key: number
  readonly kind: TemplateKind
  readonly section: TemplateSection
  readonly label: string
  /** 選択肢は1行に1つ。 */
  readonly choices: string
  readonly multiple: boolean
  readonly unit: string
  readonly decimals: number
  readonly body: string
}

/** target の '' は、使う場所をまだ選んでいない新しいテンプレート。 */
export type EditForm = { readonly target: TemplateTarget | ''; readonly name: string; readonly order: string; readonly active: boolean; readonly items: readonly EditItem[] }

let lastKey = 0
const nextKey = () => ++lastKey

export const emptyForm: EditForm = { target: '', name: '', order: '0', active: true, items: [] }

export function newItem(kind: TemplateKind, target: TemplateTarget): EditItem {
  return { key: nextKey(), kind, section: targetSections[target][0], label: '', choices: '', multiple: false, unit: '', decimals: 0, body: '' }
}

export function formOf(detail: TemplateDetail, target: TemplateTarget): EditForm {
  return {
    target,
    name: detail.name,
    order: String(detail.displayOrder),
    active: detail.active,
    items: detail.items.map((i) => ({
      key: nextKey(),
      kind: i.kind,
      section: i.section,
      label: i.label ?? '',
      choices: i.choices.join('\n'),
      multiple: i.selection === 'multiple',
      unit: i.unit ?? '',
      decimals: i.decimalPlaces ?? 0,
      body: i.body ?? '',
    })),
  }
}

/** 入力が変わったかを比べるための形（key は比べない）。 */
export function signature(form: EditForm): string {
  return JSON.stringify([form.target, form.name, form.order, form.active, form.items.map((i) => [i.kind, i.section, i.label, i.choices, i.multiple, i.unit, i.decimals, i.body])])
}

const choiceLines = (text: string) =>
  text
    .split('\n')
    .map((l) => l.trim())
    .filter((l) => l !== '')

/** 項目の中で誤りを出す欄。誤りは直す欄のすぐ下に出し、その欄を変えたらその欄の分だけ消す（UI-6-4）。 */
export type ItemField = 'label' | 'choices' | 'unit' | 'body'
export type ItemErrors = Readonly<Partial<Record<ItemField, string>>>

export type FormErrors = { readonly target?: string; readonly name?: string; readonly order?: string; readonly items?: string; readonly byKey: Readonly<Record<number, ItemErrors>> }

export function hasErrors(e: FormErrors): boolean {
  return e.target !== undefined || e.name !== undefined || e.order !== undefined || e.items !== undefined || Object.keys(e.byKey).length > 0
}

export const noErrors: FormErrors = { byKey: {} }

function labelError(label: string): string | null {
  if (label === '') return '見出しを入れてください。'
  return label.length > 40 ? '見出しは40文字までです。' : null
}

function choicesError(text: string): string | null {
  const lines = choiceLines(text)
  if (lines.length < 2 || lines.length > 20) return '選択肢は、1行に1つずつ、2個から20個まで入れてください。'
  if (lines.some((l) => l.length > 30)) return '選択肢は1つ30文字までです。'
  return new Set(lines).size === lines.length ? null : '同じ選択肢があります。'
}

function itemErrors(item: EditItem): ItemErrors {
  const errors: Partial<Record<ItemField, string>> = {}
  if (item.kind === 'text') {
    if (item.body.trim() === '') errors.body = '文を入れてください。'
    else if (item.body.length > 2000) errors.body = '文は2000文字までです。'
    return errors
  }
  const label = labelError(item.label.trim())
  if (label !== null) errors.label = label
  if (item.kind === 'number') {
    if (item.unit === '') errors.unit = '単位を選んでください。'
    return errors
  }
  const choices = choicesError(item.choices)
  if (choices !== null) errors.choices = choices
  return errors
}

export function validate(form: EditForm): FormErrors {
  const byKey: Record<number, ItemErrors> = {}
  for (const item of form.items) {
    const errors = itemErrors(item)
    if (Object.keys(errors).length > 0) byKey[item.key] = errors
  }
  const name = form.name.trim()
  const total = form.items.reduce((n, i) => n + (i.kind === 'text' ? i.body.length : 0), 0)
  return {
    byKey,
    ...(form.target === '' ? { target: '使う場所を選んでください。' } : {}),
    ...(name === '' ? { name: '名前を入れてください。' } : name.length > 50 ? { name: '名前は50文字までです。' } : {}),
    ...(/^[0-9]{1,5}$/.test(form.order) && Number(form.order) <= 32767 ? {} : { order: '並び順は0以上の半角の整数で入れてください（32767まで）。' }),
    ...(form.items.length === 0 && form.target !== ''
      ? { items: '項目を1つ以上足してください。' }
      : form.items.length > 50
        ? { items: '項目は50個までです。' }
        : total > 10000
          ? { items: '決まった文は合わせて10000文字までです。' }
          : {}),
  }
}

/** 送る本文（名前・見出し・選択肢は前後の空白を除く）。validate を通った入力だけに使う。 */
export function contentOf(form: EditForm): TemplateContent {
  return {
    name: form.name.trim(),
    displayOrder: Number(form.order),
    active: form.active,
    items: form.items.map(
      (i): TemplateItem =>
        i.kind === 'text'
          ? { section: i.section, kind: 'text', body: i.body.replace(/\r\n?/g, '\n'), label: null, selection: null, choices: [], unit: null, decimalPlaces: null }
          : i.kind === 'choice'
            ? { section: i.section, kind: 'choice', body: null, label: i.label.trim(), selection: i.multiple ? 'multiple' : 'single', choices: choiceLines(i.choices), unit: null, decimalPlaces: null }
            : { section: i.section, kind: 'number', body: null, label: i.label.trim(), selection: null, choices: [], unit: i.unit, decimalPlaces: i.decimals },
    ),
  }
}
