// 文書の様式を作る・直すときの、欄の決まりと言葉（docs/specs/documents.md 5.2・20.12・29節）。画面の部品を持たない、計算だけの部分。
// 守ること：残る欄の fieldKey・同じ言葉の選択肢の choiceKey を変えない（変えると、前回からの写しが別の欄に入る）／
// 検査の項目は、どの検査会社のどの項目かを、いつも名前・〔符号〕・検査会社で書く（HZ-586）。欄の形の決まりはサーバー（TemplateRules）が最後に照らす。
import type { Choice, ItemCatalog, LabItemFacts, LabRef, Template, TemplateField } from './settingsApi'
import { isChoiceKind, isListKind, isValueKind, unitLabel } from './text'

export const nameMax = 60
export const unitMax = 20
export const maxFields = 80
export const maxChoices = 30
export const maxLabItems = 20

export const templateKinds = [
  { kind: 'care_plan', label: '療養計画書' },
  { kind: 'referral', label: '紹介状' },
  { kind: 'other', label: 'その他' },
] as const
export const templateKindLabel = (kind: string): string => templateKinds.find((k) => k.kind === kind)?.label ?? `知らない種類（${kind}）`

/** 欄の種類の言葉と、紙に何を載せるか（中身が種類だけで決まるもの）。並びは、窓に出す順。 */
const fieldKinds: readonly { readonly kind: string; readonly label: string; readonly content?: string }[] = [
  { kind: 'text', label: '文' },
  { kind: 'value', label: '値' },
  { kind: 'blood_pressure', label: '血圧（上と下）' },
  { kind: 'single_choice', label: '選択肢（1つ）' },
  { kind: 'multi_choice', label: '選択肢（複数）' },
  { kind: 'entry_date', label: '記入日', content: '医師が入れる' },
  { kind: 'plan_round', label: '初回・継続', content: '医師が入れる（継続なら何回目か）' },
  { kind: 'disease_list', label: '引用の一覧（病名）', content: '医師が選んで引用する' },
  { kind: 'prescription_list', label: '引用の一覧（処方）', content: '医師が選んで引用する' },
  { kind: 'lab_list', label: '引用の一覧（検査結果）', content: '医師が選んで引用する' },
  { kind: 'measurement_list', label: '引用の一覧（予診の測定値）', content: '医師が選んで引用する' },
  { kind: 'understood_check', label: '患者が理解したことの確かめ', content: '医師が印を付ける' },
  { kind: 'patient_signature', label: '署名欄', content: '紙に手で書く' },
  { kind: 'patient_sex', label: '性別', content: '患者の登録から自動' },
  { kind: 'patient_age', label: '年齢', content: '患者の登録から自動' },
  { kind: 'patient_number', label: '患者番号', content: '患者の登録から自動' },
  { kind: 'patient_address', label: '住所', content: '患者の登録から自動' },
  { kind: 'physician', label: '医師の氏名', content: '確定した医師' },
  { kind: 'facility', label: '医療機関の名称・所在地', content: '医療機関の情報から自動' },
]
export const identityKind = 'patient_identity'
export const identityLabel = '患者の氏名・生年月日'
export const fieldKindLabel = (kind: string): string => (kind === identityKind ? '患者' : (fieldKinds.find((k) => k.kind === kind)?.label ?? `知らない種類（${kind}）`))

/** 1つの紙に1つだけの種類。 */
const single = ['entry_date', 'plan_round']
/** ［欄を足す］で選べる種類。氏名・生年月日は、始めから1つ入っていて増やせない（HZ-590）。 */
export const addableKinds = (templateKind: string, fields: readonly TemplateField[]) =>
  fieldKinds.filter((k) => (k.kind !== 'plan_round' || templateKind === 'care_plan') && !(single.includes(k.kind) && fields.some((f) => f.kind === k.kind)))

const textRoles = [
  { role: 'goal', label: '達成の目標' },
  { role: 'behavior_goal', label: '行動の目標' },
  { role: 'guidance', label: '指導の内容' },
  { role: 'achievement', label: '達成の状況' },
  { role: 'general', label: 'その他' },
]
const choiceRoles = [
  { role: 'primary_disease', label: '主病' },
  { role: 'focus_area', label: '重点' },
  { role: 'general', label: 'その他' },
]
export const rolesOf = (kind: string) => (kind === 'text' ? textRoles : isChoiceKind(kind) ? choiceRoles : [])
/** 前回の計画から写せる役割（DocumentTypes.cs の FieldRoles.IsCopyable と同じ）。写しは療養計画書だけにある。 */
export const copyableRoles = ['goal', 'behavior_goal', 'guidance', 'focus_area']
const roleText = (kind: string, role: string | null, copies: boolean): string => {
  const label = rolesOf(kind).find((r) => r.role === role)?.label ?? `知らない役割（${role ?? 'なし'}）`
  return copies && role !== null && copyableRoles.includes(role) ? `${label}（前回から写せる）` : label
}
export const alwaysRequired = (kind: string) => single.includes(kind)
/** 「必須」を選べる種類（確定のときに、書かれているかを照らすもの。DocumentService の MissingItems）。 */
export const canRequire = (kind: string) => kind === 'text' || kind === 'understood_check' || isValueKind(kind) || isChoiceKind(kind) || isListKind(kind)
export const requiredText = (f: TemplateField): string => (f.kind === identityKind ? '必ず載る' : alwaysRequired(f.kind) ? '必ず入れる' : f.required && canRequire(f.kind) ? '必須' : '―')
export const unitText = (unit: string | null): string => (unit === '' ? '単位なし' : unitLabel(unit))

// ---- 検査の項目・予診の項目 ----

export const sameLab = (a: LabRef, b: LabRef) => a.sourceId === b.sourceId && a.itemCode === b.itemCode
const factsOf = (ref: LabRef, catalog: ItemCatalog): LabItemFacts | undefined => catalog.sources.find((s) => s.sourceId === ref.sourceId)?.items.find((i) => i.itemCode === ref.itemCode)
/** 「項目の名前」〔符号〕検査会社。名前が2通り届いていれば並べる。一覧を読めない・一覧にない項目は、符号とそのことを書く（空に見せない）。 */
export function labText(ref: LabRef, catalog: ItemCatalog | null): string {
  if (catalog === null) return `〔${ref.itemCode}〕（項目の名前と検査会社を読み込めていません）`
  const source = catalog.sources.find((s) => s.sourceId === ref.sourceId)
  const facts = factsOf(ref, catalog)
  const company = source === undefined ? '（検査会社が一覧にありません）' : `${source.sourceName}${source.active ? '' : '（使わない検査会社）'}`
  return facts === undefined ? `〔${ref.itemCode}〕${company}（届いた項目の一覧にありません）` : `「${namesText(facts)}」〔${ref.itemCode}〕${company}`
}
export const namesText = (facts: LabItemFacts) => facts.names.join('／')

/** 欄が何を載せるか。検査の欄は1項目1行（別々の検査会社の項目が2つあっても、どちらの会社のものか読み分けられるように。HZ-586）。 */
export function contentLines(f: TemplateField, catalog: ItemCatalog | null, copies: boolean): readonly string[] {
  if (f.kind === identityKind) return ['患者の登録']
  if (f.kind === 'text') return [`医師が書く：${roleText(f.kind, f.role, copies)}`]
  if (isChoiceKind(f.kind)) return [f.choices.map((c) => c.label).join('・'), `役割：${roleText(f.kind, f.role, copies)}`]
  if (!isValueKind(f.kind)) return [fieldKinds.find((k) => k.kind === f.kind)?.content ?? '―']
  if (f.valueOrigin === 'manual') return ['医師が手で入れる']
  if (f.valueOrigin === 'lab') return f.labItems.map((l) => `検査結果の${labText(l, catalog)}`)
  if (f.kind === 'blood_pressure') return ['予診の「血圧」']
  if (catalog === null) return ['予診の項目（名前を読み込めていません）']
  const item = catalog.measurementItems.find((m) => m.measurementItemId === f.measurementItemId)
  return [item === undefined ? '予診の項目（一覧にありません）' : `予診の「${item.name}」${item.active ? '' : '（使わない項目）'}`]
}

// ---- 入力の誤り ----

const count = (text: string) => [...text].length
const invisible = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u
/** 名前（様式・紙の題・欄・渡し方）の誤り。サーバーの DocumentText.IsName と同じ決まり。 */
export function nameError(raw: string, what: string): string | null {
  const text = raw.trim()
  if (text === '') return `${what}を入れてください。`
  if (invisible.test(text)) return `${what}に、目に見えない文字が入っています。消して、手で入れ直してください。`
  return count(text) > nameMax ? `${what}は${nameMax}文字までです（今は${count(text)}文字）。` : null
}

// ---- 欄の窓の入力 ----

export type FieldInput = {
  readonly kind: string
  readonly label: string
  readonly required: boolean
  readonly role: string
  /** 1行に1つ。 */
  readonly choices: string
  readonly origin: string
  readonly measurementItemId: string
  /** 項目を並べている検査会社（選んだ項目は、会社を替えても残って見える）。 */
  readonly sourceId: string
  readonly labItems: readonly LabRef[]
  /** null は、まだ決まっていない。空文字は「単位なし」。 */
  readonly unit: string | null
}
const emptyValue = { origin: '', measurementItemId: '', sourceId: '', labItems: [], unit: null }
export const newInput: FieldInput = { kind: '', label: '', required: false, role: '', choices: '', ...emptyValue }
export const inputOf = (f: TemplateField): FieldInput => ({
  kind: f.kind, label: f.label, required: f.required, role: f.role ?? '', choices: f.choices.map((c) => c.label).join('\n'), origin: f.valueOrigin ?? '', measurementItemId: f.measurementItemId ?? '', sourceId: f.labItems[0]?.sourceId ?? '',
  labItems: f.labItems, unit: f.unitText,
})
/** 種類を選び直したら、名前と必須のほかは始めから（前の種類の中身を残さない）。 */
export const withKind = (input: FieldInput, kind: string): FieldInput => ({ ...newInput, label: input.label, required: input.required && canRequire(kind), kind })
/** 何を載せるかを選び直したら、前に選んだ項目と単位を残さない。 */
export const withOrigin = (input: FieldInput, origin: string): FieldInput => ({ ...input, ...emptyValue, origin, unit: origin === 'manual' ? '' : input.kind === 'blood_pressure' && origin === 'preinterview' ? 'mm[Hg]' : null })

/** 選んだ項目のすべてに届いている単位。一覧にない項目は照らせないので、数えない。1つも照らせなければ null。 */
export function commonUnits(items: readonly LabRef[], catalog: ItemCatalog | null): readonly string[] | null {
  if (catalog === null) return null
  const known = items.map((l) => factsOf(l, catalog)?.units).filter((u) => u !== undefined)
  return known.length === 0 ? null : known.reduce((a, b) => a.filter((u) => b.includes(u)))
}
/** その項目を一緒に選べない理由。選べれば null。単位の違う値を1つの欄に入れない。 */
export function cannotPick(facts: LabItemFacts, input: FieldInput, catalog: ItemCatalog): string | null {
  if (input.labItems.length >= maxLabItems) return `項目は${maxLabItems}までです`
  if (input.labItems.length === 0) return null
  const allowed = input.unit !== null ? [input.unit] : commonUnits(input.labItems, catalog)
  return allowed === null || facts.units.some((u) => allowed.includes(u)) ? null : '単位が違うので、一緒に選べません'
}
export function togglePick(input: FieldInput, ref: LabRef, catalog: ItemCatalog | null): FieldInput {
  const labItems = input.labItems.some((l) => sameLab(l, ref)) ? input.labItems.filter((l) => !sameLab(l, ref)) : [...input.labItems, ref]
  if (labItems.length === 0) return { ...input, labItems, unit: null }
  const units = commonUnits(labItems, catalog)
  return { ...input, labItems, unit: units === null || (input.unit !== null && units.includes(input.unit)) ? input.unit : units.length === 1 ? units[0]! : null }
}

const choiceLines = (text: string) => text.split(/\r\n|\r|\n/).map((l) => l.trim()).filter((l) => l !== '')
export type FieldErrors = { readonly [K in 'kind' | 'label' | 'role' | 'choices' | 'origin' | 'measurementItemId' | 'labItems' | 'unit']?: string }
export function inputErrors(input: FieldInput): FieldErrors {
  const errors: { -readonly [K in keyof FieldErrors]: string } = {}
  if (input.kind === '') return { kind: '種類を選んでください。' }
  const label = nameError(input.label, '欄の名前')
  if (label !== null) errors.label = label
  if (rolesOf(input.kind).length > 0 && input.role === '') errors.role = '役割を選んでください。'
  if (isChoiceKind(input.kind)) {
    const lines = choiceLines(input.choices)
    const long = lines.find((l) => count(l) > nameMax)
    const twice = lines.find((l, i) => lines.indexOf(l) !== i)
    if (lines.length === 0) errors.choices = '選択肢を、1行に1つ入れてください。'
    else if (lines.length > maxChoices) errors.choices = `選択肢は${maxChoices}までです（今は${lines.length}）。`
    else if (long !== undefined) errors.choices = `選択肢は1つ${nameMax}文字までです（「${[...long].slice(0, 10).join('')}…」は${count(long)}文字）。`
    else if (twice !== undefined) errors.choices = `「${twice}」が2つあります。1つにしてください。`
    else if (lines.some((l) => invisible.test(l))) errors.choices = '選択肢に、目に見えない文字が入っています。消して、手で入れ直してください。'
  }
  if (isValueKind(input.kind)) {
    if (input.origin === '') errors.origin = '何を載せるかを選んでください。'
    else if (input.kind === 'value' && input.origin === 'preinterview' && input.measurementItemId === '') errors.measurementItemId = '予診の項目を選んでください。'
    else if (input.origin === 'lab' && input.labItems.length === 0) errors.labItems = '検査の項目を選んでください。'
    else if (input.origin === 'lab' && input.labItems.length > maxLabItems) errors.labItems = `検査の項目は${maxLabItems}までです（今は${input.labItems.length}）。`
    else if (input.unit === null) errors.unit = '単位を選んでください。'
    else if (input.origin === 'manual' && (count(input.unit.trim()) > unitMax || invisible.test(input.unit.trim()))) errors.unit = `単位は${unitMax}文字までで、目に見えない文字を除いて入れてください。`
  }
  return errors
}

/** 符号（小文字・数字・_、40字まで）。欄の名前から作らない（名前を直すと変わる・同じ名前で重なるため）。 */
const newKey = (head: string) => `${head}_${crypto.randomUUID().replaceAll('-', '')}`

/**
 * 窓の入力から欄を作る。base は直す前の欄（足すときは null）。
 * known は、この欄に付いていたことのある選択肢（開いたときの版と、今の下書き）。同じ言葉なら前の符号を使い、変えた言葉には新しい符号を付ける。
 */
export function fieldFrom(input: FieldInput, base: TemplateField | null, known: readonly Choice[] = []): TemplateField {
  const value = isValueKind(input.kind)
  return {
    fieldKey: base?.fieldKey ?? newKey('f'), kind: input.kind, label: input.label.trim(), role: input.role === '' ? null : input.role, required: input.required, unitText: value ? (input.origin === 'manual' ? (input.unit ?? '').trim() : input.unit) : null,
    valueOrigin: value ? input.origin : null, measurementItemId: input.measurementItemId === '' ? null : input.measurementItemId,
    choices: isChoiceKind(input.kind) ? choiceLines(input.choices).map((label) => ({ choiceKey: known.find((c) => c.label === label)?.choiceKey ?? newKey('c'), label })) : [], labItems: input.labItems,
  }
}
export const identityField = (): TemplateField => ({
  fieldKey: newKey('f'), kind: identityKind, label: identityLabel, role: null, required: false, unitText: null, valueOrigin: null, measurementItemId: null, choices: [], labItems: [],
})

// ---- 比べる ----

/** 様式の中身（種類を除く）。名前だけが版の外（変えても版は増えない）。 */
export type Content = { readonly name: string; readonly title: string; readonly fields: readonly TemplateField[] }
export const contentOf = (t: Template): Content => ({ name: t.name, title: t.title, fields: t.fields })

const sameItems = (a: readonly LabRef[], b: readonly LabRef[]) => a.length === b.length && a.every((x) => b.some((y) => sameLab(x, y)))
const sameField = (a: TemplateField, b: TemplateField) =>
  a.fieldKey === b.fieldKey && a.kind === b.kind && a.label === b.label && a.role === b.role && a.required === b.required && a.unitText === b.unitText && a.valueOrigin === b.valueOrigin && a.measurementItemId === b.measurementItemId &&
  a.choices.length === b.choices.length && a.choices.every((c, i) => c.choiceKey === b.choices[i]!.choiceKey && c.label === b.choices[i]!.label) && sameItems(a.labItems, b.labItems)
/** 版の中身（題と欄）が同じか。名前は版の外なので見ない。 */
export const sameVersion = (a: Content, b: Content) => a.title.trim() === b.title.trim() && a.fields.length === b.fields.length && a.fields.every((f, i) => sameField(f, b.fields[i]!))
export const sameContent = (a: Content, b: Content) => a.name.trim() === b.name.trim() && sameVersion(a, b)

const describe = (f: TemplateField, catalog: ItemCatalog | null, copies: boolean) =>
  [fieldKindLabel(f.kind), ...contentLines(f, catalog, copies), ...(isValueKind(f.kind) ? [unitText(f.unitText)] : []), ...(requiredText(f) === '必須' ? ['必須'] : [])].join('、')

/** 別の職員が先に変えた所（前に読んだ版 → 今の版）。1つの欄を1行で、検査の項目は名前・〔符号〕・検査会社まで書く（409 の後に見比べる。HZ-586）。 */
export function changesBetween(before: Content, after: Content, catalog: ItemCatalog | null, copies: boolean): readonly string[] {
  const old = (f: TemplateField) => before.fields.find((b) => b.fieldKey === f.fieldKey)
  const stays = (list: readonly TemplateField[], other: readonly TemplateField[]) => list.filter((f) => other.some((o) => o.fieldKey === f.fieldKey)).map((f) => f.fieldKey).join(' ')
  return [
    ...(before.name === after.name ? [] : [`様式の名前：「${after.name}」（前は「${before.name}」）`]),
    ...(before.title === after.title ? [] : [`紙の題：「${after.title}」（前は「${before.title}」）`]),
    ...after.fields.flatMap((f) => {
      const was = old(f)
      if (was === undefined) return [`足された欄「${f.label}」：${describe(f, catalog, copies)}`]
      return sameField(was, f) ? [] : [`変わった欄「${f.label}」：${describe(f, catalog, copies)}（前は${was.label === f.label ? '' : `「${was.label}」：`}${describe(was, catalog, copies)}）`]
    }),
    ...before.fields.filter((b) => !after.fields.some((f) => f.fieldKey === b.fieldKey)).map((b) => `外された欄「${b.label}」：${describe(b, catalog, copies)}`),
    ...(stays(before.fields, after.fields) === stays(after.fields, before.fields) ? [] : ['欄の並び順']),
  ]
}
