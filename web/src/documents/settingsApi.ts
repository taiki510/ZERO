// 管理者の設定（文書の様式・渡し方・見直しの月数）の API の口。API の形の正本は docs/specs/documents.md 7.2・7.3・6.1。
// 患者の情報は読まない。応答は使う項目だけを確かめて型にし、形が違えば UnexpectedResponseError にする（推測で補わない）。
import { ForbiddenError, call, type ApiResult } from '../patients/api'
import { UnauthorizedError } from '../auth/session'
import { enc, list, num, optNum, optStr, orNull, rec, str } from './api'

export type Choice = { readonly choiceKey: string; readonly label: string }
export type LabRef = { readonly sourceId: string; readonly itemCode: string }

/** 様式の欄1つ（5.2）。fieldKey は、版をまたいで同じ欄を指す（前回からの写しが使う）。 */
export type TemplateField = {
  readonly fieldKey: string
  readonly kind: string
  readonly label: string
  readonly role: string | null
  readonly required: boolean
  readonly unitText: string | null
  readonly valueOrigin: string | null
  readonly measurementItemId: string | null
  readonly choices: readonly Choice[]
  readonly labItems: readonly LabRef[]
}

/** 様式と、その今の版。revision は名前・使うかの版（版の番号とは別）。 */
export type Template = {
  readonly templateId: string
  readonly kind: string
  readonly name: string
  readonly active: boolean
  readonly revision: number
  readonly versionNumber: number
  readonly versionCreatedAt: string
  readonly title: string
  readonly fields: readonly TemplateField[]
}

export type LabItemFacts = { readonly itemCode: string; readonly names: readonly string[]; readonly units: readonly string[] }
export type LabSource = { readonly sourceId: string; readonly sourceName: string; readonly active: boolean; readonly items: readonly LabItemFacts[] }
export type MeasurementItem = { readonly measurementItemId: string; readonly name: string; readonly unitText: string; readonly active: boolean }
/** 欄が指せる検査の項目（届いたことのあるもの）と、予診の項目。 */
export type ItemCatalog = { readonly sources: readonly LabSource[]; readonly measurementItems: readonly MeasurementItem[] }

export type SettingMethod = { readonly methodId: string; readonly code: string; readonly label: string; readonly active: boolean; readonly displayOrder: number }

const flag = (value: unknown): boolean => value === true
const texts = (value: unknown): string[] => list(value).map((v) => str(v, '項目'))

function parseField(value: unknown): TemplateField {
  const f = rec(value)
  return {
    fieldKey: str(f.fieldKey, '欄の符号'), kind: str(f.kind, '欄の種類'), label: str(f.label, '欄の名前'), role: optStr(f.role), required: flag(f.required), unitText: optStr(f.unitText), valueOrigin: optStr(f.valueOrigin),
    measurementItemId: optStr(f.measurementItemId),
    choices: (orNull(f.choices, list) ?? []).map((c) => ({ choiceKey: str(rec(c).choiceKey, '選択肢の符号'), label: str(rec(c).label, '選択肢') })),
    labItems: (orNull(f.labItems, list) ?? []).map((l) => ({ sourceId: str(rec(l).sourceId, '検査会社'), itemCode: str(rec(l).itemCode, '検査の項目') })),
  }
}

function parseTemplate(value: unknown): Template {
  const t = rec(value)
  return {
    templateId: str(t.templateId, '様式の ID'), kind: str(t.kind, '様式の種類'), name: str(t.name, '様式の名前'), active: flag(t.active), revision: num(t.revision, '様式の revision'), versionNumber: num(t.versionNumber, '版の番号'),
    versionCreatedAt: str(t.versionCreatedAt, '版を作った時刻'), title: str(t.title, '紙の題'), fields: list(t.fields).map(parseField),
  }
}

export const fetchTemplates = (): Promise<ApiResult<readonly Template[]>> => call('GET', '/api/document-templates', (v) => list(rec(v).templates).map(parseTemplate))

export const fetchItemCatalog = (): Promise<ApiResult<ItemCatalog>> =>
  call('GET', '/api/document-templates/lab-items', (v) => ({
    sources: list(rec(v).sources).map((s) => {
      const r = rec(s)
      return {
        sourceId: str(r.sourceId, '検査会社'), sourceName: str(r.sourceName, '検査会社の名前'), active: flag(r.active),
        items: list(r.items).map((i) => ({ itemCode: str(rec(i).itemCode, '検査の項目'), names: texts(rec(i).names), units: texts(rec(i).units) })),
      }
    }),
    measurementItems: list(rec(v).measurementItems).map((m) => ({
      measurementItemId: str(rec(m).measurementItemId, '予診の項目'), name: str(rec(m).name, '予診の項目の名前'), unitText: str(rec(m).unitText, '単位'), active: flag(rec(m).active),
    })),
  }))

export type NewTemplate = { readonly requestId: string; readonly kind: string; readonly name: string; readonly title: string; readonly fields: readonly TemplateField[] }
export type NewVersion = { readonly requestId: string; readonly expectedVersion: number; readonly title: string; readonly fields: readonly TemplateField[] }
export type SavedVersion = { readonly templateId: string; readonly versionNumber: number }
const parseSaved = (v: unknown): SavedVersion => ({ templateId: str(rec(v).templateId, '様式の ID'), versionNumber: num(rec(v).versionNumber, '版の番号') })

export const createTemplate = (body: NewTemplate) => call('POST', '/api/document-templates', parseSaved, body)
export const addVersion = (templateId: string, body: NewVersion) => call('POST', `/api/document-templates/${enc(templateId)}/versions`, parseSaved, body)
export const changeTemplate = (templateId: string, body: { readonly expectedRevision: number; readonly name?: string; readonly active?: boolean }) =>
  call('PATCH', `/api/document-templates/${enc(templateId)}`, (v) => ({ revision: num(rec(v).revision, '様式の revision') }), body)

export const fetchSettingMethods = (): Promise<ApiResult<readonly SettingMethod[]>> =>
  call('GET', '/api/document-handover-methods', (v) =>
    list(rec(v).methods).map((m) => ({ methodId: str(rec(m).methodId, '渡し方の ID'), code: str(rec(m).code, '渡し方の符号'), label: str(rec(m).label, '渡し方の名前'), active: flag(rec(m).active), displayOrder: num(rec(m).displayOrder, '並び順') })),
  )
export type NewMethod = { readonly requestId: string; readonly label: string; readonly displayOrder: number }
export const addMethod = (body: NewMethod) => call('POST', '/api/document-handover-methods', () => undefined, body)
export const changeMethod = (methodId: string, active: boolean) => call('PATCH', `/api/document-handover-methods/${enc(methodId)}`, () => undefined, { active })

/** 見直しの月数の今の設定。unreadable は、保存した値が読めない（決めていないのとは違う。HZ-594）。 */
export type ReviewMonths = { readonly value: number | null; readonly unreadable: boolean; readonly revision: number }
const reviewKey = 'documents.care_plan.review_highlight_after_months'

export const fetchReviewMonths = (): Promise<ApiResult<ReviewMonths>> =>
  call('GET', '/api/settings', (v) => {
    const row = rec(list(v).find((r) => rec(r).key === reviewKey))
    return { value: optNum(row.value), unreadable: row.source === 'failSafe', revision: num(row.revision, '設定の revision') }
  })
/** months が null なら「決めない」（既定に戻す。既定の月数はない）。 */
export const putReviewMonths = (months: number | null, expectedRevision: number, reason: string) =>
  call('PUT', `/api/settings/${reviewKey}`, (v) => ({ revision: num(rec(v).revision, '設定の revision') }), { ...(months === null ? { useDefault: true } : { value: months }), expectedRevision, reason })

/**
 * 送った結果。unknown は、サーバーで済んだか分からない（応答が届かない、5xx、応答の形が読めない）。
 * unknown のときに「保存した」とも「保存していない」とも書かない。
 */
export type Outcome<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'refused'; readonly status: number; readonly type: string }
  | { readonly kind: 'forbidden' }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'unknown' }

export async function outcomeOf<T>(request: Promise<ApiResult<T>>): Promise<Outcome<T>> {
  try {
    const r = await request
    if (r.ok) return { kind: 'ok', value: r.value }
    return r.problem.status >= 500 ? { kind: 'unknown' } : { kind: 'refused', status: r.problem.status, type: r.problem.type }
  } catch (e) {
    if (e instanceof UnauthorizedError) return { kind: 'unauthorized' }
    if (e instanceof ForbiddenError) return { kind: 'forbidden' }
    return { kind: 'unknown' }
  }
}
