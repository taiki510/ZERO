// 診療科の設定（#1635）の、API の口・入力の確かめ・直している欄。画面の部品は持たない。
// 画面は「保存した」「していない」を、送った要求の成り行きが分からないときは、読み直した今の内容で言う。
import { UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { call, ForbiddenError, parseStaff, type ApiResult, type StaffRef } from '../patients/api'
import { hasInvisible, invisibleText, orderError, parseOrder } from '../questionnaires/itemSettings'

export const nameMax = 40

export type Department = {
  readonly departmentId: string
  readonly name: string
  readonly displayOrder: number
  readonly active: boolean
  readonly revision: number
  /** 最後の変更（日時・職員・そのとき名前が変わっていれば前の名前）。記録がなければ null。 */
  readonly lastChange: { readonly changedAt: string; readonly changedBy: StaffRef; readonly previousName: string | null } | null
}
export type NewDepartment = { readonly requestId: string; readonly name: string; readonly displayOrder: number }
export type DepartmentChange = { readonly name: string; readonly displayOrder: number; readonly active: boolean; readonly expectedRevision: number }

/** unknown は、応答がない・5xx・読めない応答（書き込みでは「できたか分からない」）。 */
export type Outcome<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'refused'; readonly status: number; readonly type: string }
  | { readonly kind: 'forbidden' }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'unknown' }

async function outcome<T>(request: Promise<ApiResult<T>>): Promise<Outcome<T>> {
  try {
    const r = await request
    if (r.ok) return { kind: 'ok', value: r.value }
    return r.problem.status >= 500 ? { kind: 'unknown' } : { kind: 'refused', status: r.problem.status, type: r.problem.type }
  } catch (error) {
    if (error instanceof ForbiddenError) return { kind: 'forbidden' }
    return { kind: error instanceof UnauthorizedError ? 'unauthorized' : 'unknown' }
  }
}

const bad = (what: string) => new UnexpectedResponseError(`診療科の応答の形が違います（${what}）`)
const rec = (v: unknown, what: string): Record<string, unknown> => {
  if (typeof v !== 'object' || v === null || Array.isArray(v)) throw bad(what)
  return v as Record<string, unknown>
}
const text = (v: unknown, what: string): string => {
  if (typeof v !== 'string') throw bad(what)
  return v
}
const int = (v: unknown, what: string): number => {
  if (typeof v !== 'number' || !Number.isInteger(v)) throw bad(what)
  return v
}
function parseDepartment(value: unknown): Department {
  const r = rec(value, 'department')
  const change = r.lastChange === null || r.lastChange === undefined ? null : rec(r.lastChange, 'lastChange')
  return {
    departmentId: text(r.departmentId, 'departmentId'),
    name: text(r.name, 'name'),
    displayOrder: int(r.displayOrder, 'displayOrder'),
    active: r.active === true,
    revision: int(r.revision, 'revision'),
    lastChange:
      change === null
        ? null
        : { changedAt: text(change.changedAt, 'changedAt'), changedBy: parseStaff(change.changedBy), previousName: change.previousName === null || change.previousName === undefined ? null : text(change.previousName, 'previousName') },
  }
}

const path = '/api/admin/departments'
export const readDepartments = () =>
  outcome(
    call('GET', path, (v) => {
      const { departments } = rec(v, 'departments')
      if (!Array.isArray(departments)) throw bad('departments')
      return departments.map(parseDepartment) as readonly Department[]
    }),
  )
export const createDepartment = (body: NewDepartment) => outcome(call('POST', path, (v) => parseDepartment(v).departmentId, body))
export const updateDepartment = (departmentId: string, body: DepartmentChange) => outcome(call('PUT', `${path}/${encodeURIComponent(departmentId)}`, () => undefined, body))

/** 同じ名前かを比べる形（サーバーの DepartmentNames.Key と同じ決まり）。決めるのはサーバーで、ここは押す前に知らせるため。 */
const unseen = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\p{Variation_Selector}\u034f\u115f\u1160\u2800\u3164\uffa0]/gu
const comparable = (name: string) => name.replace(unseen, '').normalize('NFKC').replace(unseen, '').trim()
export const sameNameText = '同じ名前の診療科があります。別の名前を入れてください。'
export const sameStoppedNameText = '同じ名前の診療科があります（使わない）。その診療科を「使う」に戻すか、別の名前を入れてください。'
export const emptyNameText = '名前を入れてください。'

/** 名前の誤り。誤りは1つだけ返す。self は、直している診療科（自分とは比べない）。 */
export function nameError(raw: string, departments: readonly Department[], self: string | null): string | null {
  const name = raw.trim()
  if (hasInvisible(name)) return invisibleText
  if (comparable(name) === '') return emptyNameText
  if (name.length > nameMax) return `名前は ${nameMax}文字までで入れてください（今 ${name.length}文字）。`
  const same = departments.filter((d) => d.departmentId !== self && comparable(d.name) === comparable(name))
  if (same.length === 0) return null
  return same.every((d) => !d.active) ? sameStoppedNameText : sameNameText
}

export { orderError, parseOrder }
/** 足すときの並び順の始めの値：使わないものも含めた最大＋10（なければ 10）。 */
export const nextOrder = (departments: readonly Department[]) => Math.min(9999, departments.reduce((n, d) => Math.max(n, d.displayOrder), 0) + 10)

// ---- 直している欄 ----

export type Edit = {
  /** 直し始めたとき（読み直して載せ替えた後は、その内容）。送る版のもと。 */
  readonly base: Department
  readonly name: string
  readonly order: string
  readonly active: boolean
  /** 「同じ診療科で、呼び方だけを直す」のチェック。名前を書き換えたら、内容を読み直したら外す。 */
  readonly agreed: boolean
  /** 「今保存されている内容」を添える（先に変えられていた後）。 */
  readonly compare: boolean
}
export const startEdit = (d: Department): Edit => ({ base: d, name: d.name, order: String(d.displayOrder), active: d.active, agreed: false, compare: false })
export const renamed = (e: Edit) => e.name !== e.base.name && e.name.trim() !== e.base.name
const orderTouched = (e: Edit) => parseOrder(e.order) !== e.base.displayOrder
export const isTouched = (e: Edit) => renamed(e) || orderTouched(e) || e.active !== e.base.active
/** 送る中身。触っていない名前は、読んだままを送る。 */
export const changeOf = (e: Edit): DepartmentChange => ({
  name: renamed(e) ? e.name.trim() : e.base.name,
  displayOrder: parseOrder(e.order) ?? e.base.displayOrder,
  active: e.active,
  expectedRevision: e.base.revision,
})
export const sameAs = (d: Department, sent: DepartmentChange) => d.name === sent.name && d.displayOrder === sent.displayOrder && d.active === sent.active
/** 読み直した今の内容に、触った欄だけを載せ替える。 */
export const rebase = (e: Edit, now: Department): Edit => ({
  base: now,
  name: renamed(e) ? e.name : now.name,
  order: orderTouched(e) ? e.order : String(now.displayOrder),
  active: e.active !== e.base.active ? e.active : now.active,
  agreed: false,
  compare: true,
})
