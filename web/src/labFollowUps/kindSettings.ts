// 検査結果への対応の設定（対応の種類。#1670）の、API の口・入力の確かめ・直している欄。画面の部品は持たない。
// 画面は「保存した」「していない」を、送った要求の成り行きが分からないときは、読み直した今の内容で言う。
import { UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { call, ForbiddenError, type ApiResult } from '../patients/api'
import { hasInvisible, invisibleText } from '../questionnaires/itemSettings'

export const nameMax = 30

export type Kind = {
  readonly kindId: string
  readonly code: string
  readonly name: string
  readonly handling: string
  readonly assigneeRole: string
  readonly active: boolean
  readonly displayOrder: number
}
export type NewKind = {
  readonly requestId: string
  readonly code: string
  readonly name: string
  readonly handling: string
  readonly assigneeRole: string
  readonly active: boolean
  readonly displayOrder: number
}
/** 変えられる3つ。 */
export type KindValues = { readonly name: string; readonly active: boolean; readonly displayOrder: number }
export type KindChange = KindValues & { readonly expected: KindValues }

/** 扱いと担当の職種の組。API が拒む組（受診時に説明で医師以外）を選べないように、1つの欄にする。 */
export const hows = [
  { value: 'explain', handling: 'explain_at_visit', assigneeRole: 'physician', label: '受診のときに医師が説明する' },
  { value: 'nurse', handling: 'contact', assigneeRole: 'nurse', label: '看護師が連絡する' },
  { value: 'clerk', handling: 'contact', assigneeRole: 'clerk', label: '医事職員が連絡する' },
  { value: 'physician', handling: 'contact', assigneeRole: 'physician', label: '医師が連絡する' },
] as const
export const howText = (handling: string, assigneeRole: string) =>
  hows.find((h) => h.handling === handling && h.assigneeRole === assigneeRole)?.label ?? `不明な対応のしかた（${handling}・${assigneeRole}）`

/** unknown は、応答がない・5xx・読めない応答（書き込みでは「できたか分からない」）。 */
export type Outcome<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'refused'; readonly status: number; readonly type: string; readonly errors: Record<string, string> }
  | { readonly kind: 'forbidden' }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'unknown' }

async function outcome<T>(request: Promise<ApiResult<T>>): Promise<Outcome<T>> {
  try {
    const r = await request
    if (r.ok) return { kind: 'ok', value: r.value }
    return r.problem.status >= 500 ? { kind: 'unknown' } : { kind: 'refused', status: r.problem.status, type: r.problem.type, errors: r.problem.errors }
  } catch (error) {
    if (error instanceof ForbiddenError) return { kind: 'forbidden' }
    return { kind: error instanceof UnauthorizedError ? 'unauthorized' : 'unknown' }
  }
}

const bad = (what: string) => new UnexpectedResponseError(`対応の種類の応答の形が違います（${what}）`)
const rec = (v: unknown, what: string): Record<string, unknown> => {
  if (typeof v !== 'object' || v === null || Array.isArray(v)) throw bad(what)
  return v as Record<string, unknown>
}
const text = (v: unknown, what: string): string => {
  if (typeof v !== 'string') throw bad(what)
  return v
}
function parseKind(value: unknown): Kind {
  const r = rec(value, 'kind')
  if (typeof r.displayOrder !== 'number' || typeof r.active !== 'boolean') throw bad('displayOrder・active')
  return {
    kindId: text(r.kindId, 'kindId'),
    code: text(r.code, 'code'),
    name: text(r.name, 'name'),
    handling: text(r.handling, 'handling'),
    assigneeRole: text(r.assigneeRole, 'assigneeRole'),
    active: r.active,
    displayOrder: r.displayOrder,
  }
}

const path = '/api/admin/lab-followup-kinds'
export const readKinds = () =>
  outcome(
    call('GET', path, (v) => {
      const { items } = rec(v, 'items')
      if (!Array.isArray(items)) throw bad('items')
      return items.map(parseKind) as readonly Kind[]
    }),
  )
export const createKind = (body: NewKind) => outcome(call('POST', path, (v) => text(rec(v, 'kind').kindId, 'kindId'), body))
export const updateKind = (kindId: string, body: KindChange) => outcome(call('PUT', `${path}/${encodeURIComponent(kindId)}`, () => undefined, body))

/** 符号は画面が作る（職員は使わない）。送り直しが済むまで同じ値を使い、二重の登録を符号の一意で防ぐ。 */
export const newCode = () => `k_${crypto.randomUUID().replaceAll('-', '').slice(0, 30)}`

// ---- 入力の確かめ ----

const comparable = (name: string) => name.normalize('NFKC').trim()
export const sameNameText = '同じ名前の対応の種類があります。別の名前を入れてください。'
export const sameStoppedNameText = '同じ名前の対応の種類があります（使わない）。その種類を「使う」に戻すか、別の名前を入れてください。'
export const orderError = '並び順は 1〜9999 の数字で入れてください（例：20）。'
export const howError = '対応のしかたを選んでください。'

/** 名前の誤り。誤りは1つだけ返す。self は、直している種類（自分とは比べない）。同じ名前は API が拒まないので、画面だけの確かめ。 */
export function nameError(raw: string, kinds: readonly Kind[], self: string | null): string | null {
  const name = raw.trim()
  if (hasInvisible(name)) return invisibleText
  if (name === '') return '名前を入れてください。'
  if (name.length > nameMax) return `名前は ${nameMax}文字までで入れてください（今 ${name.length}文字）。`
  const same = kinds.filter((k) => k.kindId !== self && comparable(k.name) === comparable(name))
  if (same.length === 0) return null
  return same.every((k) => !k.active) ? sameStoppedNameText : sameNameText
}

/** 並び順（1〜9999）。読めなければ null。 */
export function parseOrder(raw: string): number | null {
  const digits = raw.normalize('NFKC').trim()
  return /^\d{1,4}$/.test(digits) && Number(digits) >= 1 ? Number(digits) : null
}
/** 足すときの並び順の始めの値：使わないものも含めた最大＋10（なければ 10）。 */
export const nextOrder = (kinds: readonly Kind[]) => Math.min(9999, kinds.reduce((n, k) => Math.max(n, k.displayOrder), 0) + 10)

// ---- 直している欄 ----

export type Edit = {
  /** 直し始めたとき（読み直して載せ替えた後は、その内容）。送る「変える前の値」のもと。 */
  readonly base: Kind
  readonly name: string
  readonly order: string
  readonly active: boolean
  /** 「同じ対応で、呼び方だけを直す」のチェック。名前を書き換えたら、内容を読み直したら外す。 */
  readonly agreed: boolean
  /** 「今保存されている内容」を添える（先に変えられていた後）。 */
  readonly compare: boolean
}
export const startEdit = (k: Kind): Edit => ({ base: k, name: k.name, order: String(k.displayOrder), active: k.active, agreed: false, compare: false })
export const renamed = (e: Edit) => e.name !== e.base.name && e.name.trim() !== e.base.name
/** API の上限（32767）までは 9999 を超える値がありうるので、触っていなければ、読んだ値のままにする。 */
export const orderTouched = (e: Edit) => e.order !== String(e.base.displayOrder) && parseOrder(e.order) !== e.base.displayOrder
export const isTouched = (e: Edit) => renamed(e) || orderTouched(e) || e.active !== e.base.active
const valuesOf = (k: KindValues): KindValues => ({ name: k.name, active: k.active, displayOrder: k.displayOrder })
/** 送る中身。触っていない欄は、読んだままを送る。 */
export const changeOf = (e: Edit): KindChange => ({
  name: renamed(e) ? e.name.trim() : e.base.name,
  displayOrder: orderTouched(e) ? (parseOrder(e.order) ?? e.base.displayOrder) : e.base.displayOrder,
  active: e.active,
  expected: valuesOf(e.base),
})
export const sameValues = (a: KindValues, b: KindValues) => a.name === b.name && a.displayOrder === b.displayOrder && a.active === b.active
/** 読み直した今の内容に、触った欄だけを載せ替える。 */
export const rebase = (e: Edit, now: Kind): Edit => ({
  base: now,
  name: renamed(e) ? e.name : now.name,
  order: orderTouched(e) ? e.order : String(now.displayOrder),
  active: e.active !== e.base.active ? e.active : now.active,
  agreed: false,
  compare: true,
})
