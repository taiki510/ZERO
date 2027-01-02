// 会計連携の診療科・医師の対応づけの口（#1641。GET /api/billing/mappings と、POST /api/billing/{department,physician}-links）。
// 画面は「保存した」「していない」を、送った要求の成り行きが分からないときは、読み直した今の対応で言う。
import { UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { call, ForbiddenError, parseStaff, type ApiResult, type StaffRef } from '../patients/api'

export type MappingKind = 'department' | 'physician'

export type Link = { readonly code: string; readonly linkedAt: string; readonly linkedBy: StaffRef }
export type DepartmentRow = { readonly departmentId: string; readonly name: string; readonly active: boolean; readonly link: Link | null }
export type PhysicianRow = {
  readonly staffId: string
  readonly displayName: string
  readonly userId: string
  readonly usageStatus: string
  readonly isPhysician: boolean
  readonly link: Link | null
}
export type Mappings = { readonly departments: readonly DepartmentRow[]; readonly physicians: readonly PhysicianRow[] }

/** unknown は、応答がない・5xx・読めない応答（書き込みでは「できたか分からない」）。 */
export type Outcome<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'refused'; readonly status: number; readonly type: string; readonly errors: Readonly<Record<string, string>> }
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

const bad = (what: string) => new UnexpectedResponseError(`会計連携の対応の応答の形が違います（${what}）`)
const rec = (v: unknown, what: string): Record<string, unknown> => {
  if (typeof v !== 'object' || v === null || Array.isArray(v)) throw bad(what)
  return v as Record<string, unknown>
}
const text = (v: unknown, what: string): string => {
  if (typeof v !== 'string') throw bad(what)
  return v
}
const list = (v: unknown, what: string): unknown[] => {
  if (!Array.isArray(v)) throw bad(what)
  return v
}
const link = (v: unknown, codeKey: string): Link | null => {
  if (v === null) return null
  const r = rec(v, 'link')
  return { code: text(r[codeKey], codeKey), linkedAt: text(r.linkedAt, 'linkedAt'), linkedBy: parseStaff(r.linkedBy) }
}

function parseMappings(value: unknown): Mappings {
  const r = rec(value, 'mappings')
  return {
    departments: list(r.departments, 'departments').map((v) => {
      const d = rec(v, 'department')
      return { departmentId: text(d.departmentId, 'departmentId'), name: text(d.name, 'name'), active: d.active === true, link: link(d.link, 'receiptDepartmentCode') }
    }),
    physicians: list(r.physicians, 'physicians').map((v) => {
      const p = rec(v, 'physician')
      return {
        staffId: text(p.staffId, 'staffId'),
        displayName: text(p.displayName, 'displayName'),
        userId: text(p.userId, 'userId'),
        usageStatus: text(p.usageStatus, 'usageStatus'),
        isPhysician: p.isPhysician === true,
        link: link(p.link, 'receiptPhysicianCode'),
      }
    }),
  }
}

export const readMappings = () => outcome(call('GET', '/api/billing/mappings', parseMappings))

export type LinkRequest = {
  readonly kind: MappingKind
  readonly id: string
  readonly code: string
  /** 付け替えの理由。最初の対応づけでは null。 */
  readonly reason: string | null
  /** 画面で見ていた今のコード（対応なしは null）。違えばサーバーは断る。 */
  readonly expectedReceiptCode: string | null
}

export function saveLink({ kind, id, code, reason, expectedReceiptCode }: LinkRequest) {
  const body =
    kind === 'department'
      ? { departmentId: id, receiptDepartmentCode: code, reason, expectedReceiptCode }
      : { staffId: id, receiptPhysicianCode: code, reason, expectedReceiptCode }
  return outcome(call('POST', `/api/billing/${kind}-links`, () => undefined, body))
}
