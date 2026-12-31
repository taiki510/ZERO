// 職員の管理のAPI（docs/specs/staff-administration.md 6節・20.1）を呼ぶ口。形の正本は設計メモと src/Modules/Zero.Modules.Access の StaffLists.cs・StaffChanges.cs。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない（知らない状態・種類・職種の値は、文字のまま持って画面に出す）。
import { sendRequest } from '../auth/http'
import { UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { call, ForbiddenError, NetworkError, type ApiResult } from '../patients/api'

export type Person = { readonly userId: string; readonly displayName: string }
/** 行った時刻と人。人が null なら、ZERO を動かしている運用者。 */
export type Issued = { readonly at: string; readonly by: Person | null }

/** 申請の前後の値。種類に関わる項目だけが入る。 */
export type Values = { readonly roles: readonly string[] | null; readonly usageStatus: string | null; readonly selfApproval: boolean | null; readonly settingValue: unknown }

export type PendingChange = {
  readonly id: string
  readonly kind: string
  readonly before: Values
  readonly after: Values
  readonly requester: Person
  readonly requestedAt: string
  readonly expiresAt: string
}

export type Decision = { readonly outcome: string; readonly decidedBy: Person | null; readonly decidedAt: string; readonly reason: string | null }

export type RolesRequest = Omit<PendingChange, 'kind'> & { readonly status: string; readonly decision: Decision | null }

export type StaffRow = {
  readonly staffId: string
  readonly userId: string
  readonly displayName: string
  readonly isMe: boolean
  readonly roles: readonly string[]
  readonly rolesRevision: number
  readonly usageStatus: string
  readonly usageRevision: number
  readonly lastLoginAt: string | null
  readonly registeredAt: string
  readonly registeredBy: Person | null
  readonly sharedUserIdSuspected: boolean
  /** 今、申請を承認できる管理者か（管理者・有効・ログインできる）。 */
  readonly usableAdmin: boolean
  readonly session: { readonly state: string; readonly lastActivityAt: string | null }
  readonly credentials: {
    readonly status: string
    readonly temporaryUntil: string | null
    readonly hasSecondFactor: boolean
    readonly lockedUntil: string | null
    readonly passwordIssued: Issued | null
    readonly secondFactorIssued: Issued | null
  }
  /** ok・self_target・user_disabled・needs_another_admin。 */
  readonly credentialActions: { readonly resetPassword: string; readonly enrolSecondFactor: string }
  readonly pendingChanges: readonly PendingChange[]
  readonly lastRolesRequest: RolesRequest | null
  readonly ownPendingRequests: number
}

export type StaffList = {
  readonly asOf: string
  readonly selfApproval: boolean
  readonly approversAvailable: number
  /** 自分が今申請したとき、すぐ変わる（self）か、別の管理者の承認が要る（other_admin）か。 */
  readonly approval: { readonly guarded: string; readonly normal: string }
  readonly staff: readonly StaffRow[]
}

export type ChangeSubject = Person & { readonly staffId: string; readonly roles: readonly string[]; readonly usageStatus: string }

export type Change = {
  readonly id: string
  readonly kind: string
  readonly status: string
  readonly reason: string
  readonly requestedAt: string
  readonly expiresAt: string
  readonly requester: ChangeSubject
  readonly target: ChangeSubject | null
  readonly targetIsMe: boolean
  readonly settingKey: string | null
  readonly before: Values
  readonly after: Values
  readonly decision: Decision | null
  readonly approveBlockedBy: string | null
  readonly canApprove: boolean
  readonly canReject: boolean
  readonly canWithdraw: boolean
}

export type ChangeList = { readonly changes: readonly Change[]; readonly selfApproval: boolean }

export type UsageChange = {
  readonly statusBefore: string
  readonly statusAfter: string
  readonly changedAt: string
  readonly reason: string
  readonly byOperator: boolean
  readonly changedBy: Person | null
  readonly approvalKind: string
  readonly approvedBy: Person | null
}

export type RolesChange = {
  readonly changedAt: string
  readonly before: readonly string[]
  readonly after: readonly string[]
  readonly reason: string
  readonly changedBy: Person | null
  readonly approvalKind: string
  readonly approvedBy: Person | null
}

export type Policy = { readonly selfApproval: boolean; readonly revision: number; readonly lastChange: { readonly changedAt: string; readonly byOperator: boolean; readonly changedBy: Person | null } | null }

export type Privilege = { readonly operation: string; readonly operationName: string; readonly holders: readonly (Person & { readonly staffId: string; readonly usageStatus: string })[] }

/** 本人・ほかの管理者への知らせの1件（UserNotices.cs の NoticeView）。種類・したこと・状態は、知らない値も文字のまま持つ。 */
export type NoticeItem = {
  readonly kind: string
  readonly id: string
  readonly action: string | null
  readonly occurredAt: string
  /** self は本人あて、admins はほかの管理者あて。 */
  readonly audience: string
  readonly byOperator: boolean
  /** 行った人。申請を経た変更では、承認した人。運用者なら null。 */
  readonly performedBy: Person | null
  readonly requestedBy: Person | null
  readonly approvedBy: Person | null
  readonly target: Person | null
  readonly before: Values | null
  readonly after: Values | null
  readonly settingKey: string | null
  readonly reason: string | null
  readonly trustedSource: string | null
  readonly acknowledged: boolean
}

/** 自分の知らせの件数と、承認できる人にだけ、承認待ちの申請の件数。 */
export type NoticeCounts = { readonly unacknowledged: number; readonly pendingApprovals: number | null }

/** 安全設定の差の中の、変えた1回（SecurityReviews.cs の SecurityDifference.Change）。requestedBy が null なら、ZERO を動かしている運用者。 */
export type ReviewChange = { readonly requestedBy: Person | null; readonly approvedBy: Person | null; readonly at: string; readonly reason: string | null }

/** 安全設定の差の1件。種類・理由の符号は、知らない値も文字のまま持つ。 */
export type Difference = {
  readonly category: string
  readonly settingKey: string | null
  readonly staff: Person | null
  readonly before: Values | null
  readonly after: Values | null
  readonly unrecordedReason: string | null
  readonly auditDetail: string | null
  readonly changes: readonly ReviewChange[]
}

export type Unchanged = { readonly settingKey: string | null; readonly staff: Person | null; readonly after: Values }

export type PreviousReview = { readonly reviewedAt: string; readonly reviewedBy: Person }

export type SecurityDiff = {
  readonly asOf: string
  readonly snapshotHash: string
  /** 一度も確かめていなければ null。 */
  readonly previous: PreviousReview | null
  readonly differences: readonly Difference[]
  readonly unchanged: readonly Unchanged[]
}

/** 申請になったときの応答（202）。 */
export type Submitted = { readonly change: Change; readonly approversAvailable: number }

// ---- 読み方 ----

type Rec = Record<string, unknown>
function rec(value: unknown): Rec {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value as Rec
}
function str(value: unknown): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError('文字の形が違います')
  return value
}
function num(value: unknown): number {
  if (typeof value !== 'number') throw new UnexpectedResponseError('数の形が違います')
  return value
}
function bool(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError('真偽の形が違います')
  return value
}
function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('並びの形が違います')
  return value
}
const orNull = <T>(value: unknown, read: (v: unknown) => T): T | null => (value === null || value === undefined ? null : read(value))
const strings = (value: unknown) => list(value).map(str)

const person = (value: unknown): Person => {
  const r = rec(value)
  return { userId: str(r.userId), displayName: str(r.displayName) }
}
const issued = (value: unknown): Issued => {
  const r = rec(value)
  return { at: str(r.at), by: orNull(r.by, person) }
}
const values = (value: unknown): Values => {
  const r = rec(value)
  return { roles: orNull(r.roles, strings), usageStatus: orNull(r.usageStatus, str), selfApproval: orNull(r.selfApproval, bool), settingValue: r.settingValue ?? null }
}
const decision = (value: unknown): Decision => {
  const r = rec(value)
  return { outcome: str(r.outcome), decidedBy: orNull(r.decidedBy, person), decidedAt: str(r.decidedAt), reason: orNull(r.reason, str) }
}
const request = (r: Rec) => ({ id: str(r.id), before: values(r.before), after: values(r.after), requester: person(r.requester), requestedAt: str(r.requestedAt), expiresAt: str(r.expiresAt) })

function staffRow(value: unknown): StaffRow {
  const r = rec(value)
  const [session, credentials, actions] = [rec(r.session), rec(r.credentials), rec(r.credentialActions)]
  return {
    staffId: str(r.staffId),
    ...person(r),
    isMe: bool(r.isMe),
    roles: strings(r.roles),
    rolesRevision: num(r.rolesRevision),
    usageStatus: str(r.usageStatus),
    usageRevision: num(r.usageRevision),
    lastLoginAt: orNull(r.lastLoginAt, str),
    registeredAt: str(r.registeredAt),
    registeredBy: orNull(r.registeredBy, person),
    sharedUserIdSuspected: bool(r.sharedUserIdSuspected),
    usableAdmin: bool(r.usableAdmin),
    session: { state: str(session.state), lastActivityAt: orNull(session.lastActivityAt, str) },
    credentials: {
      status: str(credentials.status),
      temporaryUntil: orNull(credentials.temporaryUntil, str),
      hasSecondFactor: bool(credentials.hasSecondFactor),
      lockedUntil: orNull(credentials.lockedUntil, str),
      passwordIssued: orNull(credentials.passwordIssued, issued),
      secondFactorIssued: orNull(credentials.secondFactorIssued, issued),
    },
    credentialActions: { resetPassword: str(actions.resetPassword), enrolSecondFactor: str(actions.enrolSecondFactor) },
    pendingChanges: list(r.pendingChanges).map((c) => ({ ...request(rec(c)), kind: str(rec(c).kind) })),
    lastRolesRequest: orNull(r.lastRolesRequest, (c) => ({ ...request(rec(c)), status: str(rec(c).status), decision: orNull(rec(c).decision, decision) })),
    ownPendingRequests: num(r.ownPendingRequests),
  }
}

function staffList(value: unknown): StaffList {
  const r = rec(value)
  const approval = rec(r.approval)
  return {
    asOf: str(r.asOf),
    selfApproval: bool(r.selfApproval),
    approversAvailable: num(r.approversAvailable),
    approval: { guarded: str(approval.guarded), normal: str(approval.normal) },
    staff: list(r.staff).map(staffRow),
  }
}

const subject = (value: unknown): ChangeSubject => {
  const r = rec(value)
  return { staffId: str(r.staffId), ...person(r), roles: strings(r.roles), usageStatus: str(r.usageStatus) }
}

function changeOf(value: unknown): Change {
  const r = rec(value)
  return {
    id: str(r.id),
    kind: str(r.kind),
    status: str(r.status),
    reason: str(r.reason),
    requestedAt: str(r.requestedAt),
    expiresAt: str(r.expiresAt),
    requester: subject(r.requester),
    target: orNull(r.target, subject),
    targetIsMe: bool(r.targetIsMe),
    settingKey: orNull(r.settingKey, str),
    before: values(r.before),
    after: values(r.after),
    decision: orNull(r.decision, decision),
    approveBlockedBy: orNull(r.approveBlockedBy, str),
    canApprove: bool(r.canApprove),
    canReject: bool(r.canReject),
    canWithdraw: bool(r.canWithdraw),
  }
}

const submitted = (value: unknown): Submitted => {
  const r = rec(value)
  return { change: changeOf(r.change), approversAvailable: num(r.approversAvailable) }
}

const usageChange = (value: unknown): UsageChange => {
  const r = rec(value)
  return {
    statusBefore: str(r.statusBefore),
    statusAfter: str(r.statusAfter),
    changedAt: str(r.changedAt),
    reason: str(r.reason),
    byOperator: str(r.actorKind) === 'operator',
    changedBy: orNull(r.changedBy, person),
    approvalKind: str(r.approvalKind),
    approvedBy: orNull(r.approvedBy, person),
  }
}

const rolesChange = (value: unknown): RolesChange => {
  const r = rec(value)
  return {
    changedAt: str(r.changedAt),
    before: strings(r.before),
    after: strings(r.after),
    reason: str(r.reason),
    changedBy: orNull(r.changedByPerson, person),
    approvalKind: str(r.approvalKind),
    approvedBy: orNull(r.approvedBy, person),
  }
}

const noticeItem = (value: unknown): NoticeItem => {
  const r = rec(value)
  return {
    kind: str(r.kind),
    id: str(r.id),
    action: orNull(r.action, str),
    occurredAt: str(r.occurredAt),
    audience: str(r.audience),
    byOperator: str(r.actorKind) === 'operator',
    performedBy: orNull(r.performedBy, person),
    requestedBy: orNull(r.requestedBy, person),
    approvedBy: orNull(r.approvedBy, person),
    target: orNull(r.target, person),
    before: orNull(r.before, values),
    after: orNull(r.after, values),
    settingKey: orNull(r.settingKey, str),
    reason: orNull(r.reason, str),
    trustedSource: orNull(r.trustedSource, str),
    acknowledged: bool(r.acknowledged),
  }
}

const policy = (value: unknown): Policy => {
  const r = rec(value)
  return {
    selfApproval: bool(r.selfApproval),
    revision: num(r.revision),
    lastChange: orNull(r.lastChange, (c) => ({ changedAt: str(rec(c).changedAt), byOperator: rec(c).actorKind === 'operator', changedBy: orNull(rec(c).changedBy, person) })),
  }
}

const reviewChange = (value: unknown): ReviewChange => {
  const r = rec(value)
  return { requestedBy: orNull(r.requestedBy, person), approvedBy: orNull(r.approvedBy, person), at: str(r.at), reason: orNull(r.reason, str) }
}

const difference = (value: unknown): Difference => {
  const r = rec(value)
  return {
    category: str(r.category),
    settingKey: orNull(r.settingKey, str),
    staff: orNull(r.staff, person),
    before: orNull(r.before, values),
    after: orNull(r.after, values),
    unrecordedReason: orNull(r.unrecordedReason, str),
    auditDetail: orNull(r.auditDetail, str),
    changes: list(r.changes).map(reviewChange),
  }
}

const securityDiff = (value: unknown): SecurityDiff => {
  const r = rec(value)
  return {
    asOf: str(r.asOf),
    snapshotHash: str(r.snapshotHash),
    previous: orNull(r.previous, (p) => ({ reviewedAt: str(rec(p).reviewedAt), reviewedBy: person(rec(p).reviewedBy) })),
    differences: list(r.differences).map(difference),
    unchanged: list(r.unchanged).map((u) => ({ settingKey: orNull(rec(u).settingKey, str), staff: orNull(rec(u).staff, person), after: values(rec(u).after) })),
  }
}

/** 409 already-decided の本文にある決定。形が違えば null。 */
export function decisionIn(body: Record<string, unknown>): Decision | null {
  try {
    return decision(body.decision)
  } catch {
    return null
  }
}

// ---- 読み ----

const at = (staffId: string) => `/api/admin/staff/${encodeURIComponent(staffId)}`
const user = (userId: string) => encodeURIComponent(userId)

export const getStaff = () => call('GET', '/api/admin/staff', staffList)
export const getChanges = () => call('GET', '/api/admin/staff-changes', (v): ChangeList => ({ changes: list(rec(v).changes).map(changeOf), selfApproval: bool(rec(v).selfApproval) }))
export const getPolicy = () => call('GET', '/api/admin/approval-policy', policy)
/** 新しい順。 */
export const getUsageHistory = (staffId: string) => call('GET', `${at(staffId)}/usage/history`, (v) => list(rec(v).changes).map(usageChange))
/** 新しい順にそろえて返す（口は古い順に返す）。 */
export const getRolesHistory = (staffId: string) => call('GET', `${at(staffId)}/roles/history`, (v) => list(v).map(rolesChange).reverse())
export const getPrivileges = () =>
  call('GET', '/api/admin/privileges', (v) => ({
    asOf: str(rec(v).asOf),
    privileges: list(rec(v).privileges).map((p): Privilege => ({
      operation: str(rec(p).operation),
      operationName: str(rec(p).operationName),
      holders: list(rec(p).holders).map((h) => ({ staffId: str(rec(h).staffId), ...person(h), usageStatus: str(rec(h).usageStatus) })),
    })),
  }))
/** 帯1の知らせと左の列の承認待ちの件数。監査に残らず、無操作の時刻を進めない口（20.2）。 */
export const getNoticeCounts = () => call('GET', '/api/auth/notices/count', (v): NoticeCounts => ({ unacknowledged: num(rec(v).unacknowledged), pendingApprovals: orNull(rec(v).pendingApprovals, num) }))
/** 直近90日の知らせ。無操作の時刻を進めるので、自動では読まない（20.2）。 */
export const getNotices = () => call('GET', '/api/auth/notices', (v) => list(rec(v).items).map(noticeItem))

/** 前回確かめた時点からの、安全設定と職員の差（11.2）。監査に残り、無操作の時刻を進めるので、自動では読まない。 */
export const getSecurityDiff = () => call('GET', '/api/settings/security-review/diff', securityDiff)

// ---- 書き込み ----

export type UsageApplied = { readonly usageStatus: string; readonly usageRevision: number }
export type RolesApplied = { readonly roles: readonly string[]; readonly rolesRevision: number }
/** すぐ変わった（200）か、申請になった（202）か。予告でなく、応答の番号で決める（20.6）。 */
export type Outcome<T> = { readonly submitted: Submitted; readonly applied: null } | { readonly submitted: null; readonly applied: T }

async function outcome<T>(method: 'POST' | 'PUT', url: string, body: unknown, applied: (value: unknown) => T): Promise<ApiResult<Outcome<T>>> {
  const result = await call(method, url, (v) => v, body)
  if (!result.ok) return result
  return { ok: true, status: result.status, value: result.status === 202 ? { submitted: submitted(result.value), applied: null } : { submitted: null, applied: applied(result.value) } }
}

export const postUsage = (staffId: string, body: { status: string; reason: string; usageRevision: number }) =>
  outcome('POST', `${at(staffId)}/usage`, body, (v): UsageApplied => ({ usageStatus: str(rec(v).usageStatus), usageRevision: num(rec(v).usageRevision) }))
export const putRoles = (staffId: string, body: { roles: readonly string[]; reason: string; rolesRevision: number }) =>
  outcome('PUT', `${at(staffId)}/roles`, body, (v): RolesApplied => ({ roles: strings(rec(v).roles), rolesRevision: num(rec(v).rolesRevision) }))
export const putPolicy = (body: { selfApproval: boolean; reason: string; revision: number }) => outcome('PUT', '/api/admin/approval-policy', body, policy)

export type Registration = { readonly userId: string; readonly displayName: string; readonly roles: readonly string[]; readonly reason: string; readonly requestId: string }
export const postStaff = (body: Registration) => call('POST', '/api/admin/staff', (v) => ({ staffId: str(rec(v).staffId) }), body)

export const postDecision = (id: string, action: 'approve' | 'reject' | 'withdraw', body: { reason?: string } = {}) =>
  call('POST', `/api/admin/staff-changes/${encodeURIComponent(id)}/${action}`, changeOf, body)

export const postUnlock = (userId: string) => call('POST', `/api/admin/users/${user(userId)}/unlock`, () => null)
export const postPasswordReset = (userId: string, identityVerificationMethod: string) =>
  call('POST', `/api/admin/users/${user(userId)}/password-reset`, (v) => ({ code: str(rec(v).resetCode), expiresAt: str(rec(v).expiresAt) }), { identityVerificationMethod })
export const putSecondFactor = (userId: string, identityVerificationMethod: string) =>
  call('PUT', `/api/auth/second-factor/${user(userId)}`, (v) => ({ secret: str(rec(v).secret), otpauthUri: str(rec(v).otpauthUri) }), { identityVerificationMethod })

/** 1回に確かめられる件数の上限（サーバーと同じ）。 */
export const noticesPerRequest = 1000
export const postNoticesSeen = (items: readonly { readonly kind: string; readonly id: string }[]) => call('POST', '/api/auth/notices/ack', () => null, { items: items.map(({ kind, id }) => ({ kind, id })) })
/** 自分のパスワードを変える。今のパスワードが違うときも、失敗が続いてロックしたときも、同じ 403 が返る。 */
export const postOwnPassword = (currentPassword: string, newPassword: string) => call('POST', '/api/auth/password', () => null, { currentPassword, newPassword })

/** 安全設定を確かめたと記録する。画面が読んだ写しのハッシュを送り、今の写しと違えば 409 snapshot-changed。 */
export const postSecurityReview = (snapshotHash: string) => call('POST', '/api/settings/security-review', (v) => ({ reviewedAt: str(rec(v).reviewedAt) }), { snapshotHash })

// ---- CSV ----

/** サーバーが決めた名前（Content-Disposition）。読めなければ null。 */
function fileNameOf(header: string | null): string | null {
  const found = /filename="?([^";]+)"?/.exec(header ?? '')
  return found === null ? null : found[1].trim()
}

/**
 * CSV を取り、ブラウザに保存させる。リンクで直接開かないのは、「この画面が表示している利用者」の申告（X-Zero-Screen-User）を付けて、
 * 別のタブで利用者が替わったときに断られるようにするため（session-user-match.md 4.1）。
 */
export async function saveCsv(url: string): Promise<boolean> {
  let response: Response
  let blob: Blob
  try {
    response = await sendRequest(url)
    if (response.status === 401) throw new UnauthorizedError()
    if (response.status === 403) throw new ForbiddenError(false)
    if (!response.ok) return false
    blob = await response.blob()
  } catch (e) {
    if (e instanceof UnauthorizedError || e instanceof ForbiddenError) throw e
    throw new NetworkError()
  }
  const name = fileNameOf(response.headers.get('Content-Disposition'))
  if (name === null) return false
  const href = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = href
  link.download = name
  link.click()
  // 保存が始まる前に消さないよう、少し後で手放す。
  window.setTimeout(() => URL.revokeObjectURL(href), 10_000)
  return true
}
