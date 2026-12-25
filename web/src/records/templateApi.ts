// 記録のテンプレート（ひな形）の API（#547・#992。docs/specs/record-templates.md 7.2・7.3節）。呼び出す画面は自分のものと医療機関の使っているものだけを扱う。
// 管理者の画面は、医療機関のものだけを管理者の口で扱う。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult } from '../patients/api'

export type TemplateScope = 'own' | 'tenant'
/** 使う場所。医師の記録・栄養指導の記録（#1126）・予診の聞き取り（#993）。医療機関のテンプレート（#992）は、この3つとも作れる。 */
export type TemplateTarget = 'physician_soap' | 'nutrition_guidance' | 'preinterview_interview'
export type TemplateSection = 'subjective' | 'objective' | 'assessment' | 'plan' | 'interview'
/** 使う場所ごとの、入れる欄。 */
export const targetSections: Readonly<Record<TemplateTarget, readonly TemplateSection[]>> = {
  physician_soap: ['subjective', 'objective', 'assessment', 'plan'],
  nutrition_guidance: ['subjective', 'objective', 'assessment', 'plan'],
  preinterview_interview: ['interview'],
}
export type TemplateKind = 'text' | 'choice' | 'number'

/** 単位の符号と表示名（record-templates.md 4.2節。サーバーの TemplateCodes.Units と同じ順）。 */
export const templateUnitLabels: Readonly<Record<string, string>> = {
  'mm[Hg]': 'mmHg',
  '/min': '回/分',
  Cel: '℃',
  cm: 'cm',
  kg: 'kg',
  '%': '%',
  'mg/dL': 'mg/dL',
  '/d': '回/日',
  '{steps}/d': '歩/日',
  'min/d': '分/日',
  'h/d': '時間/日',
  '{cigarettes}/d': '本/日',
  '/wk': '回/週',
  'd/wk': '日/週',
  a: '年',
  'kcal/d': 'kcal/日',
  'g/d': 'g/日',
}

export type TemplateItem = {
  readonly section: TemplateSection
  readonly kind: TemplateKind
  /** 決まった文（kind が text のときだけ）。 */
  readonly body: string | null
  /** 見出し（choice・number）。 */
  readonly label: string | null
  readonly selection: 'single' | 'multiple' | null
  readonly choices: readonly string[]
  readonly unit: string | null
  readonly decimalPlaces: number | null
}

export type TemplateSummary = {
  readonly templateId: string
  readonly scope: TemplateScope
  readonly name: string
  readonly displayOrder: number
  readonly active: boolean
  readonly revision: number
}

export type TemplateDetail = TemplateSummary & { readonly items: readonly TemplateItem[] }

/** 管理者の口の一覧の行。使う場所は行が持つ（1回で全部の場所が返る）。 */
export type FacilityTemplateSummary = TemplateSummary & { readonly target: TemplateTarget }

/** 作成と置き換えに共通の本文。 */
export type TemplateContent = {
  readonly name: string
  readonly displayOrder: number
  readonly active: boolean
  readonly items: readonly TemplateItem[]
}

function rec(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value as Record<string, unknown>
}

function str(value: unknown): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function oneOf<T extends string>(value: unknown, values: readonly T[]): T {
  if (typeof value === 'string' && (values as readonly string[]).includes(value)) return value as T
  throw new UnexpectedResponseError('テンプレートの形が違います')
}

function int(value: unknown): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function summary(value: unknown): TemplateSummary {
  const r = rec(value)
  if (typeof r.active !== 'boolean') throw new UnexpectedResponseError('応答の形が違います')
  return {
    templateId: str(r.templateId),
    scope: oneOf(r.scope, ['own', 'tenant']),
    name: str(r.name),
    displayOrder: int(r.displayOrder),
    active: r.active,
    revision: int(r.revision),
  }
}

function item(value: unknown): TemplateItem {
  const r = rec(value)
  const kind = oneOf(r.kind, ['text', 'choice', 'number'])
  const unit = kind === 'number' ? str(r.unit) : null
  // 知らない単位は、表示名を推測せずに読めないものとする。
  if (unit !== null && !(unit in templateUnitLabels)) throw new UnexpectedResponseError('単位の形が違います')
  return {
    section: oneOf<TemplateSection>(r.section, ['subjective', 'objective', 'assessment', 'plan', 'interview']),
    kind,
    body: kind === 'text' ? str(r.body) : null,
    label: kind === 'text' ? null : str(r.label),
    selection: kind === 'choice' ? oneOf<'single' | 'multiple'>(r.selection, ['single', 'multiple']) : null,
    choices: kind === 'choice' ? list(r.choices).map(str) : [],
    unit,
    decimalPlaces: kind === 'number' ? int(r.decimalPlaces) : null,
  }
}

function detail(value: unknown): TemplateDetail {
  return { ...summary(value), items: list(rec(value).items).map(item) }
}

const base = '/api/record-templates'
/** 医療機関のテンプレートを管理する口（record-templates.md 7.3）。 */
const adminBase = '/api/admin/record-templates'
/** own：自分のテンプレートの口。tenant：管理者の口。 */
const baseOf = (scope: TemplateScope) => (scope === 'tenant' ? adminBase : base)

/** 使う場所のテンプレートの一覧。順は API が返した順（自分 → 医療機関、並び順・名前）のまま使う。 */
export function fetchTemplates(target: TemplateTarget, includeInactive = false): Promise<ApiResult<readonly TemplateSummary[]>> {
  const query = includeInactive ? '&includeInactive=true' : ''
  return call('GET', `${base}?target=${target}${query}`, (v) => list(rec(v).templates).map(summary))
}

const facilitySummary = (value: unknown): FacilityTemplateSummary => ({
  ...summary(value),
  target: oneOf<TemplateTarget>(rec(value).target, ['physician_soap', 'nutrition_guidance', 'preinterview_interview']),
})

/** 医療機関のテンプレートの一覧（使わないものも、全部の使う場所）。 */
export function fetchFacilityTemplates(): Promise<ApiResult<readonly FacilityTemplateSummary[]>> {
  return call('GET', adminBase, (v) => list(rec(v).templates).map(facilitySummary))
}

export function fetchTemplate(templateId: string, scope: TemplateScope = 'own'): Promise<ApiResult<TemplateDetail>> {
  return call('GET', `${baseOf(scope)}/${encodeURIComponent(templateId)}`, detail)
}

const body = (content: TemplateContent) => ({
  name: content.name,
  displayOrder: content.displayOrder,
  active: content.active,
  items: content.items.map((i) =>
    i.kind === 'text'
      ? { section: i.section, kind: i.kind, body: i.body }
      : i.kind === 'choice'
        ? { section: i.section, kind: i.kind, label: i.label, selection: i.selection, choices: i.choices }
        : { section: i.section, kind: i.kind, label: i.label, unit: i.unit, decimalPlaces: i.decimalPlaces },
  ),
})

const saved = (v: unknown) => ({ templateId: str(rec(v).templateId), revision: int(rec(v).revision) })

export function createTemplate(requestId: string, target: TemplateTarget, content: TemplateContent, scope: TemplateScope = 'own'): Promise<ApiResult<{ templateId: string; revision: number }>> {
  return call('POST', baseOf(scope), saved, { requestId, target, ...body(content) })
}

export function updateTemplate(templateId: string, expectedRevision: number, content: TemplateContent, scope: TemplateScope = 'own'): Promise<ApiResult<{ templateId: string; revision: number }>> {
  return call('PUT', `${baseOf(scope)}/${encodeURIComponent(templateId)}`, saved, { ...body(content), expectedRevision })
}
