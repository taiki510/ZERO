// #84 の実装G1（職員の管理の画面 SM1〜SM5。リスクA）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/staff-administration.md 20節。部品の名前は設計にないので、業務の枠（Workspace）を描き、左の列の項目を役割と名前で探して入る
// （左の列の組み方は PR #1422 で変わるため、組・並びの要素に頼らない）。
// 偽のサーバーの決まりと応答の形は、取り込み済みの実装から写した：StaffLists.cs・StaffChanges.cs・StaffUsage.cs・StaffEndpoints.cs・StaffRegistration.cs・
// StaffChangeEndpoints.cs・AuthEndpoints.cs・AdminOperationGuard.cs（符号）。画面の側で使う項目は 20.1・6.5 の表のもの。
// 時計は 2026/12/26 08:53（日本時間）に止める（Date だけ。待ちのタイマーは本物）。職員・医療機関はすべて架空。
// ファイルの名前が *.test.tsx なのは、CI のジョブの選び方（scripts/ci-select-jobs.sh）が *.test.* でないファイルを実装と数えるため。末尾に偽のサーバー自身の試験を置く。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { bindUser } from '../auth/http'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

export type Json = Record<string, unknown>
export type Role = 'physician' | 'nurse' | 'dietitian' | 'clerk' | 'admin'
export type Usage = 'active' | 'suspended' | 'disabled'
export const roleOrder: readonly Role[] = ['physician', 'nurse', 'dietitian', 'clerk', 'admin']
export const roleNames: Record<Role, string> = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士', clerk: '医事職員', admin: '管理者' }
export const rolesText = (roles: readonly Role[]) => (roles.length === 0 ? '職種なし' : roles.map((r) => roleNames[r]).join('・'))

/** 日本時間の時刻を、応答の形（ISO 8601）にする。 */
export const jst = (time: string, day = '2026-12-26') => new Date(`${day}T${time}:00+09:00`).toISOString()
export const NOW = jst('08:53')

// ---- 職員と申請 ----

export type By = { readonly userId: string; readonly displayName: string }
type Issued = { at: string; by: By | null } | null
export type UsageRow = { usageRevision: number; statusBefore: Usage; statusAfter: Usage; changedAt: string; reason: string; actorKind: 'user' | 'operator'; changedBy: By | null; approvalKind: string; approvedBy: By | null }
export type RoleRow = { changedBy: string; changedAt: string; before: Role[]; after: Role[]; reason: string; changedByPerson: By; approvedBy: By | null; approvalKind: string }
export type Person = {
  readonly userId: string
  displayName: string
  roles: Role[]
  rolesRevision: number
  usage: Usage
  usageRevision: number
  lastLoginAt: string | null
  registeredAt: string
  registeredBy: By | null
  shared: boolean
  session: { state: 'none' | 'active' | 'locked'; lastActivityAt: string | null }
  credential: 'active' | 'not_issued' | 'awaiting_reissue'
  temporaryUntil: string | null
  hasSecondFactor: boolean
  lockedUntil: string | null
  passwordIssued: Issued
  secondFactorIssued: Issued
  usageHistory: UsageRow[]
  roleHistory: RoleRow[]
}
export const staffIdOf = (userId: string) => `s-${userId}`

export function person(userId: string, displayName: string, roles: Role[], over: Partial<Person> = {}): Person {
  return {
    userId, displayName, roles, rolesRevision: 3, usage: 'active', usageRevision: 0, lastLoginAt: jst('08:15', '2026-12-25'), registeredAt: jst('09:00', '2026-04-01'), registeredBy: null,
    shared: false, session: { state: 'none', lastActivityAt: null }, credential: 'active', temporaryUntil: null, hasSecondFactor: true, lockedUntil: null, passwordIssued: null, secondFactorIssued: null,
    usageHistory: [], roleHistory: [], ...over,
  }
}
export const kanriko: By = { userId: 'kanriko', displayName: '架空 管理子' }
export const mamoru: By = { userId: 'mamoru', displayName: '架空 守' }
/** 利用停止中の職員（履歴の先頭に、停止の行）。 */
export function suspended(userId: string, displayName: string, roles: Role[], reason: string, by: By | null = mamoru, over: Partial<Person> = {}): Person {
  return person(userId, displayName, roles, {
    usage: 'suspended', usageRevision: 1,
    usageHistory: [{ usageRevision: 1, statusBefore: 'active', statusAfter: 'suspended', changedAt: jst('18:10', '2026-12-25'), reason, actorKind: by === null ? 'operator' : 'user', changedBy: by, approvalKind: by === null ? 'operator' : 'not_required', approvedBy: null }],
    ...over,
  })
}
/** 無効の職員（停止 → 無効）。 */
export function disabled(userId: string, displayName: string, roles: Role[], over: Partial<Person> = {}): Person {
  const p = suspended(userId, displayName, roles, '今日で退職')
  return {
    ...p, usage: 'disabled', usageRevision: 2,
    usageHistory: [{ ...p.usageHistory[0]!, usageRevision: 2, statusBefore: 'suspended', statusAfter: 'disabled', changedAt: jst('09:30', '2026-12-25') , reason: '退職' }, ...p.usageHistory], ...over,
  }
}

/** 見本（sm-list.html）と同じ顔ぶれ。医師と医事職員に同じ氏名の人がいる（架空 一郎：dr-ichiro が上、ck-ichiro が下）。 */
export function staffOfClinic(): Person[] {
  return [
    person('kanriko', '架空 管理子', ['admin'], { lastLoginAt: jst('08:45'), session: { state: 'active', lastActivityAt: jst('08:52') } }),
    person('mamoru', '架空 守', ['clerk', 'admin'], { lastLoginAt: jst('18:03', '2026-12-25') }),
    person('dr-ichiro', '架空 一郎', ['physician'], { lastLoginAt: jst('08:21'), session: { state: 'active', lastActivityAt: jst('08:50') } }),
    person('ck-ichiro', '架空 一郎', ['clerk'], { lastLoginAt: jst('08:30'), session: { state: 'locked', lastActivityAt: jst('08:31') } }),
    person('ns-hanako', '架空 花子', ['nurse'], { lockedUntil: jst('09:07') }),
    suspended('ns-yasumi', '架空 休美', ['nurse'], '長い休み'),
    person('nt-sakae', '架空 栄', ['dietitian']),
    person('reception1', '架空 受付', ['clerk'], { shared: true }),
    person('dr-arata', '架空 新太', [], { rolesRevision: 0, lastLoginAt: null, credential: 'not_issued', hasSecondFactor: false, registeredAt: jst('08:40'), registeredBy: kanriko }),
    disabled('dr-saburo', '架空 三郎', ['physician']),
  ]
}

export type Kind = 'roles' | 'disable' | 'reactivate' | 'self_approval' | 'permission_setting'
export type Decision = { outcome: 'approved' | 'rejected' | 'withdrawn'; decidedBy: By; decidedAt: string; approvalKind: string | null; reason: string | null }
export type Change = {
  id: string
  kind: Kind
  target: string | null
  requester: string
  reason: string
  requestedAt: string
  expiresAt: string
  baseRoles: Role[]
  baseUsage: Usage
  requestedRoles: Role[]
  settingKey: string | null
  before: unknown
  after: unknown
  decision: Decision | null
  /** 申請の後に前提・申請者が変わった（サーバーは版番号で決める。ここでは試験が直に置く）。 */
  spoiled: 'stale' | 'requester_changed' | null
}
let made = 0
export function change(kind: Kind, target: string | null, requester: string, over: Partial<Change> = {}): Change {
  return {
    id: `c-${++made}`, kind, target, requester, reason: '架空の申請の理由', requestedAt: jst('08:40'), expiresAt: jst('08:40', '2027-01-02'), baseRoles: [], baseUsage: 'active', requestedRoles: [],
    settingKey: null, before: null, after: null, decision: null, spoiled: null, ...over,
  }
}

// ---- 偽のサーバー ----

export const reply = (body: unknown, status = 200) => new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'サーバーの題名は画面に出さない', status, ...extra }, status)

export type Call = { readonly method: string; readonly path: string; readonly query: URLSearchParams; readonly headers: Headers; readonly body: Json }
type Answer = Response | Promise<Response> | undefined
export type Server = {
  people: Person[]
  changes: Change[]
  policy: { selfApproval: boolean; revision: number; lastChange: Json | null }
  /** ログインしている管理者。 */
  me: string
  now: string
  first: (call: Call) => Answer
  readonly answer: (call: Call) => Promise<Response>
  readonly calls: Call[]
  readonly issuedPasswords: string[]
  readonly issuedSecrets: string[]
}

const settingRoles: Record<string, readonly Role[]> = { 'staff.delegated_entry.prescription': [] }
export const privileges: readonly (readonly [string, string])[] = [
  ['staff.roles.update', '職種を変える申請'], ['staff.read', '職員を見る・CSVで保存する'], ['staff.manage', '職員の登録・利用の停止・無効化・申請'], ['staff.approve', '申請の承認と却下'],
  ['user.credentials.update', 'パスワード・認証アプリ・ロックの操作'], ['settings.update', '設定を変える'], ['settings.read', '設定を見る'],
]

export function serve(people: Person[] = staffOfClinic(), changes: Change[] = [], over: Partial<Pick<Server, 'policy' | 'me' | 'now'>> = {}): Server {
  const server: Server = {
    people, changes, policy: { selfApproval: false, revision: 0, lastChange: null }, me: 'kanriko', now: NOW, first: () => undefined, answer: (call) => Promise.resolve(respond(call)), calls: [],
    issuedPasswords: [], issuedSecrets: [], ...over,
  }
  const registered = new Map<string, { body: Json; userId: string }>()
  const find = (userId: string | null) => server.people.find((p) => p.userId === userId)
  const who = (userId: string): By => ({ userId, displayName: find(userId)!.displayName })
  const isAdmin = (p: Person) => p.roles.includes('admin')
  const usable = (p: Person) => isAdmin(p) && p.usage === 'active' && p.credential === 'active' && p.hasSecondFactor && (p.temporaryUntil === null || p.temporaryUntil > server.now)
  const counted = (p: Person) => isAdmin(p) && p.usage !== 'disabled' && p.credential !== 'not_issued'
  const otherCounted = (than: string) => server.people.some((p) => counted(p) && p.userId !== than)
  const available = () => server.people.filter((p) => usable(p) && p.userId !== server.me).length
  const ownOk = (guarded: boolean, requester: string) => server.policy.selfApproval && (!guarded || !otherCounted(requester))
  const guarded = (c: Change) => {
    const t = find(c.target)
    if (c.kind === 'roles') return t!.roles.includes('admin') !== c.requestedRoles.includes('admin') || (t!.userId === c.requester && c.requestedRoles.includes('physician') && !t!.roles.includes('physician'))
    return c.kind === 'self_approval' || (c.kind !== 'permission_setting' && isAdmin(t!))
  }
  const stateOf = (c: Change) => (c.decision !== null ? c.decision.outcome : server.now >= c.expiresAt ? 'expired' : (c.spoiled ?? 'pending'))
  const blockedBy = (c: Change): string | null => {
    const state = stateOf(c)
    if (state !== 'pending') return c.decision !== null ? 'decided' : state
    if (c.requester === server.me && (c.kind === 'self_approval' || !ownOk(guarded(c), server.me))) return 'own_request'
    const t = find(c.target)
    const removes = c.kind === 'disable' || (c.kind === 'roles' && isAdmin(t!) && !c.requestedRoles.includes('admin'))
    if (removes && !server.people.some((p) => usable(p) && p !== t)) return 'last_admin'
    return c.kind === 'roles' && t!.usage === 'disabled' ? 'staff_disabled' : null
  }
  const values = (roles: Role[] | null, usageStatus: Usage | null, selfApproval: boolean | null, settingValue: unknown): Json => ({ roles, usageStatus, selfApproval, settingValue })
  const before = (c: Change) => (c.kind === 'roles' ? values(c.baseRoles, null, null, null) : c.kind === 'self_approval' ? values(null, null, false, null) : c.kind === 'permission_setting' ? values(null, null, null, c.before) : values(c.baseRoles, c.baseUsage, null, null))
  const after = (c: Change) => (c.kind === 'roles' ? values(c.requestedRoles, null, null, null) : c.kind === 'self_approval' ? values(null, null, true, null) : c.kind === 'permission_setting' ? values(null, null, null, c.after) : values(c.baseRoles, c.kind === 'disable' ? 'disabled' : 'active', null, null))
  const subject = (userId: string): Json => ({ staffId: staffIdOf(userId), ...who(userId), roles: find(userId)!.roles, usageStatus: find(userId)!.usage })
  const viewOf = (c: Change): Json => {
    const state = stateOf(c)
    const open = state === 'pending' || state === 'stale' || state === 'requester_changed'
    const blocked = blockedBy(c)
    const last = find(c.target)?.usageHistory[0]
    return {
      id: c.id, kind: c.kind, status: state, reason: c.reason, requestedAt: c.requestedAt, expiresAt: c.expiresAt, requester: subject(c.requester), target: c.target === null ? null : subject(c.target),
      targetIsMe: c.target === server.me, settingKey: c.settingKey, before: before(c), after: after(c), decision: c.decision,
      targetLastUsageChange: last === undefined ? null : { statusAfter: last.statusAfter, changedAt: last.changedAt, actorKind: last.actorKind, changedBy: last.changedBy, reason: last.reason },
      approveBlockedBy: blocked, canApprove: blocked === null, canReject: open, canWithdraw: open && c.requester === server.me, selfApproval: server.policy.selfApproval,
    }
  }
  const staffView = (p: Person): Json => {
    const mine = p.userId === server.me
    const action = (otherHalf: Issued, live = true) => (mine ? 'self_target' : p.usage === 'disabled' ? 'user_disabled' : live && otherHalf?.by?.userId === server.me && otherCounted(server.me) ? 'needs_another_admin' : 'ok')
    const last = server.changes.findLast((c) => c.target === p.userId && c.kind === 'roles')
    const common = (c: Change) => ({ id: c.id, before: before(c), after: after(c), requester: who(c.requester), requestedAt: c.requestedAt, expiresAt: c.expiresAt })
    return {
      staffId: staffIdOf(p.userId), userId: p.userId, displayName: p.displayName, isMe: mine, roles: p.roles, rolesRevision: p.rolesRevision, permissions: [], usageStatus: p.usage, usageRevision: p.usageRevision,
      lastLoginAt: p.lastLoginAt, registeredAt: p.registeredAt, registeredBy: p.registeredBy, sharedUserIdSuspected: p.shared, usableAdmin: usable(p), countedAdmin: counted(p),
      session: p.usage === 'active' ? p.session : { state: 'none', lastActivityAt: null },
      credentials: { status: p.credential, temporaryUntil: p.temporaryUntil, hasSecondFactor: p.hasSecondFactor, lockedUntil: p.lockedUntil, passwordIssued: p.passwordIssued, secondFactorIssued: p.secondFactorIssued },
      credentialActions: { resetPassword: action(p.secondFactorIssued), enrolSecondFactor: action(p.passwordIssued, p.temporaryUntil !== null && p.temporaryUntil > server.now) },
      pendingChanges: server.changes.filter((c) => c.target === p.userId && stateOf(c) === 'pending').map((c) => ({ ...common(c), kind: c.kind })),
      lastRolesRequest: last === undefined ? null : { ...common(last), status: stateOf(last), decision: last.decision },
      ownPendingRequests: server.changes.filter((c) => c.requester === p.userId && stateOf(c) === 'pending').length,
    }
  }
  const applyUsage = (p: Person, to: Usage, requester: string, reason: string, approver: string | null, approvalKind: string) => {
    p.usageHistory = [{ usageRevision: p.usageRevision + 1, statusBefore: p.usage, statusAfter: to, changedAt: server.now, reason, actorKind: 'user', changedBy: who(requester), approvalKind, approvedBy: approver === null ? null : who(approver) }, ...p.usageHistory]
    p.usage = to
    p.usageRevision += 1
    if (to !== 'active') p.session = { state: 'none', lastActivityAt: null }
  }
  const approve = (c: Change) => {
    const approvalKind = c.requester === server.me ? 'self' : 'other_admin'
    c.decision = { outcome: 'approved', decidedBy: who(server.me), decidedAt: server.now, approvalKind, reason: null }
    const t = find(c.target)
    if (c.kind === 'roles') {
      t!.roleHistory.push({ changedBy: c.requester, changedAt: server.now, before: t!.roles, after: c.requestedRoles, reason: c.reason, changedByPerson: who(c.requester), approvedBy: who(server.me), approvalKind })
      t!.roles = c.requestedRoles
      t!.rolesRevision += 1
    } else if (c.kind === 'disable' || c.kind === 'reactivate') applyUsage(t!, c.kind === 'disable' ? 'disabled' : 'active', c.requester, c.reason, server.me, approvalKind)
    else if (c.kind === 'self_approval') server.policy = { selfApproval: true, revision: server.policy.revision + 1, lastChange: null }
  }
  const submit = (c: Change, applied: () => Json): Response => {
    const same = server.changes.find((x) => x.kind === c.kind && x.target === c.target && stateOf(x) === 'pending')
    if (same !== undefined && (same.requester !== c.requester || [...same.requestedRoles].sort().join() !== [...c.requestedRoles].sort().join())) return problem(409, 'change-pending', { changeId: same.id })
    if (same === undefined) server.changes.push(c)
    const mine = same ?? c
    if (c.kind !== 'self_approval' && ownOk(guarded(mine), server.me)) {
      approve(mine)
      return reply(applied())
    }
    return reply({ change: viewOf(mine), approversAvailable: available(), selfApproval: server.policy.selfApproval }, 202)
  }
  const newChange = (kind: Kind, target: string | null, reason: unknown, over_: Partial<Change> = {}) =>
    change(kind, target, server.me, { reason: String(reason), requestedAt: server.now, expiresAt: new Date(Date.parse(server.now) + 7 * 24 * 3600_000).toISOString(), ...over_ })
  const reasonOk = (body: Json) => typeof body.reason === 'string' && body.reason.trim() !== '' && body.reason.trim().length <= 500
  const known = (body: Json, ...names: string[]) => Object.keys(body).every((k) => names.includes(k)) && names.every((n) => n in body)

  const respond = (c: Call): Response => {
    const { method, path, body } = c
    const get = method === 'GET'
    if (path === '/api/system/status') return reply({ status: 'ok', instanceId: 'x', instanceCreatedAt: jst('08:00'), applicationVersion: '0' })
    if (path === '/api/auth/notices/count' && get) return reply({ unacknowledged: 0, pendingApprovals: server.changes.filter((x) => stateOf(x) === 'pending').length })
    if (path === '/api/admin/staff' && get)
      return reply({
        asOf: server.now, tenantCode: 'kakuu', tenantName: '架空内科', selfApproval: server.policy.selfApproval, approversAvailable: available(),
        approval: { guarded: ownOk(true, server.me) ? 'self' : 'other_admin', normal: ownOk(false, server.me) ? 'self' : 'other_admin' },
        staff: server.people.toSorted((a, b) => (a.userId < b.userId ? -1 : 1)).map(staffView),
      })
    if ((path === '/api/admin/staff/export' || path === '/api/admin/privileges/export') && get)
      return new Response('\uFEFF"架空"\r\n', { status: 200, headers: { 'Content-Type': 'text/csv; charset=utf-8', 'Content-Disposition': `attachment; filename=zero-${path.split('/')[3]!}-kakuu-20261226-0853.csv` } })
    if (path === '/api/admin/privileges' && get)
      return reply({
        asOf: server.now, operatorsNotIncluded: true,
        privileges: privileges.map(([operation, operationName]) => ({ operation, operationName, holders: server.people.filter(isAdmin).map((p) => ({ staffId: staffIdOf(p.userId), ...who(p.userId), usageStatus: p.usage })) })),
      })
    if (path === '/api/admin/approval-policy' && get) return reply(server.policy)
    if (path === '/api/admin/approval-policy' && method === 'PUT') {
      if (!known(body, 'selfApproval', 'reason', 'revision') || !reasonOk(body)) return reply({ errors: {} }, 400)
      if (body.revision !== server.policy.revision) return problem(409, 'revision-mismatch', { selfApproval: server.policy.selfApproval, revision: server.policy.revision })
      if (body.selfApproval === true) return submit(newChange('self_approval', null, body.reason), () => ({}))
      server.policy = { selfApproval: false, revision: server.policy.revision + 1, lastChange: { changedAt: server.now, actorKind: 'user', changedBy: who(server.me), approvedBy: null, approvalKind: 'not_required', reason: body.reason } }
      return reply(server.policy)
    }
    if (path === '/api/admin/staff-changes' && get) {
      const status = c.query.get('status')
      return reply({ changes: server.changes.filter((x) => status === null || stateOf(x) === status).toSorted((a, b) => (a.requestedAt > b.requestedAt ? -1 : 1)).map(viewOf), selfApproval: server.policy.selfApproval })
    }
    let m = /^\/api\/admin\/staff-changes\/([^/]+)(?:\/(approve|reject|withdraw))?$/.exec(path)
    if (m) {
      const x = server.changes.find((y) => y.id === m![1])
      if (x === undefined) return problem(404, 'not-found')
      if (get) return reply(viewOf(x))
      const outcome = m[2] === 'approve' ? 'approved' : m[2] === 'reject' ? 'rejected' : 'withdrawn'
      if (x.decision !== null) return x.decision.outcome === outcome && x.decision.decidedBy.userId === server.me ? reply(viewOf(x)) : problem(409, 'already-decided', { decision: x.decision })
      if (outcome === 'approved') {
        const blocked = blockedBy(x)
        if (blocked !== null) return problem(409, { own_request: 'needs-another-admin', last_admin: 'last-admin', staff_disabled: 'staff-disabled' }[blocked] ?? blocked)
        approve(x)
        return reply(viewOf(x))
      }
      if (outcome === 'rejected' && (!known(body, 'reason') || !reasonOk(body))) return reply({ errors: { reason: ['理由'] } }, 400)
      if (outcome === 'withdrawn' && x.requester !== server.me) return problem(403, 'not-requester')
      if (stateOf(x) === 'expired') return problem(409, 'expired')
      x.decision = { outcome, decidedBy: who(server.me), decidedAt: server.now, approvalKind: null, reason: outcome === 'rejected' ? String(body.reason) : null }
      return reply(viewOf(x))
    }
    if (path === '/api/admin/staff' && method === 'POST') {
      if (!known(body, 'userId', 'displayName', 'roles', 'reason', 'requestId') || !reasonOk(body) || (body.roles as Role[]).length === 0) return reply({ errors: {} }, 400)
      // 本物の検査（StaffRegistration.cs・LoginId）のうち、試験で使うものだけ。文は本物から写した。
      const errors: Record<string, string[]> = {}
      if (!/^[a-z0-9][a-z0-9._-]{2,63}$/.test(String(body.userId))) errors.userId = ['利用者IDは、半角の英小文字・数字・点・下線・ハイフンで3〜64文字、先頭は英小文字か数字で入力してください。']
      else if (/^(reception|uketsuke|nurse|staff)\d*$/.test(String(body.userId))) errors.userId = ['共用の利用者IDは作れません。']
      if (String(body.displayName).length > 40 || /^[\s\u3164\u2800]*$|\u200B/.test(String(body.displayName))) errors.displayName = ['氏名を1〜40文字で入力してください（改行や、見えない文字・文字の向きを変える文字は使えません）。']
      if (Object.keys(errors).length > 0) return reply({ title: 'One or more validation errors occurred.', status: 400, errors }, 400)
      const view = (userId: string, status: number) => {
        const c1 = server.changes.find((x) => x.kind === 'roles' && x.target === userId)!
        return reply({ staffId: staffIdOf(userId), change: viewOf(c1), approversAvailable: c1.decision === null ? available() : null, selfApproval: server.policy.selfApproval }, status)
      }
      const prior = registered.get(String(body.requestId))
      if (prior !== undefined) return JSON.stringify(prior.body) === JSON.stringify(body) ? view(prior.userId, 200) : problem(409, 'request-id-reused')
      if (find(String(body.userId)) !== undefined) return problem(409, 'login-id-taken')
      const p = person(String(body.userId), String(body.displayName), [], { rolesRevision: 0, lastLoginAt: null, credential: 'not_issued', hasSecondFactor: false, registeredAt: server.now, registeredBy: who(server.me) })
      server.people.push(p)
      registered.set(String(body.requestId), { body, userId: p.userId })
      submit(newChange('roles', p.userId, body.reason, { requestedRoles: body.roles as Role[] }), () => ({}))
      return view(p.userId, 201)
    }
    m = /^\/api\/admin\/staff\/s-([^/]+)\/(roles|usage)(\/history)?$/.exec(path)
    if (m) {
      const p = find(m[1]!)
      if (p === undefined) return problem(404, 'not-found')
      if (m[3] !== undefined) return reply(m[2] === 'roles' ? p.roleHistory : { changes: p.usageHistory })
      if (!reasonOk(body)) return reply({ errors: { reason: ['理由'] } }, 400)
      if (m[2] === 'roles' && method === 'PUT') {
        if (!known(body, 'roles', 'reason', 'rolesRevision')) return reply({ errors: {} }, 400)
        const wanted = roleOrder.filter((r) => (body.roles as Role[]).includes(r))
        const same = wanted.join() === roleOrder.filter((r) => p.roles.includes(r)).join()
        const current = () => ({ roles: p.roles, rolesRevision: p.rolesRevision, selfApproval: server.policy.selfApproval })
        if (body.rolesRevision !== p.rolesRevision) return same && p.roleHistory.at(-1)?.changedBy === server.me ? reply(current()) : problem(409, 'revision-mismatch', { roles: p.roles, rolesRevision: p.rolesRevision })
        if (same) return reply(current())
        if (p.usage === 'disabled') return problem(409, 'staff-disabled')
        return submit(newChange('roles', p.userId, body.reason, { baseRoles: p.roles, requestedRoles: wanted }), current)
      }
      if (m[2] === 'usage' && method === 'POST') {
        if (!known(body, 'status', 'reason', 'usageRevision')) return reply({ errors: {} }, 400)
        const to = body.status as Usage
        const current = () => ({ usageStatus: p.usage, usageRevision: p.usageRevision })
        if (p.userId === server.me && to === 'suspended') return problem(409, 'self-target')
        if (body.usageRevision !== p.usageRevision) return p.usage === to && p.usageHistory[0]?.changedBy?.userId === server.me ? reply(current()) : problem(409, 'revision-mismatch', current())
        if (p.usage === to) return reply(current())
        if (p.usage === 'disabled') return to === 'active' ? submit(newChange('reactivate', p.userId, body.reason, { baseRoles: p.roles, baseUsage: p.usage }), current) : problem(409, 'user-disabled')
        if (to === 'disabled' && !isAdmin(p) && p.usage === 'active') return problem(409, 'suspend-first')
        if (to !== 'active' && !server.people.some((x) => usable(x) && x !== p)) return problem(409, 'last-admin')
        if (to === 'disabled' && isAdmin(p)) return submit(newChange('disable', p.userId, body.reason, { baseRoles: p.roles, baseUsage: p.usage }), current)
        applyUsage(p, to, server.me, String(body.reason), null, 'not_required')
        return reply(current())
      }
    }
    m = /^\/api\/admin\/users\/([^/]+)\/(password-reset|unlock)$|^\/api\/auth\/second-factor\/([^/]+)$/.exec(path)
    if (m && !get) {
      const p = find(m[1] ?? m[3]!)
      if (p === undefined) return problem(404, 'not-found')
      const view = staffView(p).credentialActions as { resetPassword: string; enrolSecondFactor: string }
      const action = m[2] === 'unlock' ? (p.usage === 'disabled' ? 'user_disabled' : 'ok') : m[2] === 'password-reset' ? view.resetPassword : view.enrolSecondFactor
      if (m[2] !== 'unlock' && (!known(body, 'identityVerificationMethod') || String(body.identityVerificationMethod).trim() === '')) return reply({ errors: {} }, 400)
      if (action !== 'ok') return problem(409, action.replaceAll('_', '-'))
      if (m[2] === 'unlock') {
        p.lockedUntil = null
        return reply(null, 204)
      }
      p.session = { state: 'none', lastActivityAt: null }
      if (m[2] === 'password-reset') {
        const code = `Kq7mt4QpX9wRe${server.issuedPasswords.length}zT` // 16文字。画面が4文字ずつ空けて見せる
        server.issuedPasswords.push(code)
        p.temporaryUntil = jst('08:53', '2026-12-27')
        p.passwordIssued = { at: server.now, by: who(server.me) }
        if (p.hasSecondFactor) p.credential = 'active'
        return reply({ resetCode: code, expiresAt: p.temporaryUntil })
      }
      const secret = `JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PX${'ABCDEFGH'[server.issuedSecrets.length] ?? 'Z'}`
      server.issuedSecrets.push(secret)
      p.hasSecondFactor = true
      p.secondFactorIssued = { at: server.now, by: who(server.me) }
      if (p.temporaryUntil !== null) p.credential = 'active'
      return reply({ secret, otpauthUri: `otpauth://totp/ZERO:kakuu%2F${p.userId}?secret=${secret}&issuer=ZERO` })
    }
    return problem(404, 'not-found')
  }

  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const call: Call = {
      method: (init?.method ?? 'GET').toUpperCase(), path: url.pathname, query: url.searchParams, headers: new Headers(init?.headers),
      body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {},
    }
    server.calls.push(call)
    return (await server.first(call)) ?? respond(call)
  }))
  return server
}
export const settingBefore = (key: string) => settingRoles[key] ?? []

export const callsTo = (server: Server, method: string, path: RegExp) => server.calls.filter((c) => c.method === method && path.test(c.path))
/** 職員の管理の口への書き込み（GET のほか）。 */
export const writes = (server: Server) => server.calls.filter((c) => c.method !== 'GET' && /^\/api\/(admin\/|auth\/second-factor\/)/.test(c.path))
export const sent = (server: Server) => writes(server).map((c) => [c.method, c.path, c.body])
export const listPath = /^\/api\/admin\/staff$/
export const usagePath = (userId: string) => `/api/admin/staff/${staffIdOf(userId)}/usage`
export const rolesPath = (userId: string) => `/api/admin/staff/${staffIdOf(userId)}/roles`

/** 次の1回だけ、決めた答えを返す。 */
export function once(server: Server, method: string, path: RegExp, make: (call: Call) => Response | Promise<Response>): void {
  const before = server.first
  let used = false
  server.first = (call) => {
    if (used || call.method !== method || !path.test(call.path)) return before(call)
    used = true
    return make(call)
  }
}
export const offline = () => Promise.reject(new TypeError('offline'))
/** サーバーでは済んだが、応答が届かない。 */
export const processedOnly = (server: Server) => async (call: Call) => {
  await server.answer(call)
  return offline()
}
/** 応答を止めて、後から届ける。 */
export function holder() {
  const pending: { call: Call; resolve: (r: Response) => void }[] = []
  return {
    pending,
    hold: (call: Call) => new Promise<Response>((resolve) => pending.push({ call, resolve })),
    deliver: async (make: (call: Call) => Response | Promise<Response>) => {
      const held = pending.shift()
      if (held === undefined) throw new Error('止めている応答がない')
      const response = await make(held.call)
      await act(async () => {
        held.resolve(response)
        await new Promise((r) => setTimeout(r, 0))
      })
      await settle(20)
    },
  }
}
/** 別の管理者（サーバーの中だけが変わる。開いている画面には届かない）として、口を1つ呼ぶ。 */
export async function as(server: Server, userId: string, method: string, path: string, body: Json = {}): Promise<number> {
  const me = server.me
  server.me = userId
  try {
    return (await server.answer({ method, path, query: new URLSearchParams(), headers: new Headers(), body })).status
  } finally {
    server.me = me
  }
}

// ---- 画面の操作 ----

export const downloads: { name: string; size: number }[] = []
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(NOW) })
  downloads.length = 0
  const sizes = new Map<string, number>()
  Object.assign(URL, {
    createObjectURL: (blob: Blob) => {
      const url = `blob:http://localhost/${sizes.size + 1}`
      sizes.set(url, blob.size)
      return url
    },
    revokeObjectURL: () => undefined,
  })
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    downloads.push({ name: this.download, size: sizes.get(this.href) ?? -1 })
  })
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

export const adminPermissions = [
  'staff.roles.update', 'staff.roles.read', 'staff.manage', 'staff.read', 'staff.approve', 'settings.update', 'settings.read', 'security_review.confirm', 'user.credentials.update', 'audit.verify', 'audit.read',
  'billing.mapping.manage', 'access.admin',
]
export const sessionOf = (userId: string, displayName: string, roles: readonly Role[], permissions: readonly string[]): Session =>
  ({ userId, displayName, staffId: staffIdOf(userId), tenantCode: 'kakuu', roles, permissions, idleTimeoutSeconds: 3600, environment: null })
export const asKanriko = sessionOf('kanriko', '架空 管理子', ['admin'], adminPermissions)

export const spies = { onUnauthorized: vi.fn(), onForbidden: vi.fn() }
export function show(who: Session = asKanriko) {
  spies.onUnauthorized = vi.fn()
  spies.onForbidden = vi.fn()
  bindUser(who)
  return render(<Workspace session={who} patient={null} onUnauthorized={() => spies.onUnauthorized()} onForbidden={() => spies.onForbidden()} onLock={() => undefined} onLogout={async () => undefined} />)
}

export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
export const textOf = (e: Element | null | undefined) => squeeze(e?.textContent)
export const mainText = () => textOf(screen.getByRole('main'))
export const settle = async (ms = 40) => {
  await act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
}
/** 今ある場所に、その文が出るまで待つ（空白と要素の切れ目によらない）。 */
export const seen = (text: string, where: () => HTMLElement = () => document.body) => waitFor(() => expect(textOf(where())).toContain(squeeze(text)))
export const isDisabled = (e: HTMLElement) => (e as HTMLButtonElement).disabled || e.getAttribute('aria-disabled') === 'true'

/** 左の列の項目（どの組にあっても）。 */
export const navItems = () => screen.getAllByRole('navigation').flatMap((n) => [...within(n).queryAllByRole('button'), ...within(n).queryAllByRole('link')])
export function navItem(name: string | RegExp): HTMLElement {
  const found = navItems().filter((i) => (typeof name === 'string' ? textOf(i) === squeeze(name) : name.test(textOf(i))))
  if (found.length !== 1) throw new Error(`左の列の「${String(name)}」が ${found.length} 個：${navItems().map(textOf).join('／')}`)
  return found[0]!
}
export async function go(name: string | RegExp, heading: string): Promise<void> {
  fireEvent.click(await waitFor(() => navItem(name)))
  await screen.findByRole('heading', { level: 1, name: heading })
  await settle()
}
const idPattern = (userId: string) => new RegExp(`(?<![\\w.-])${userId.replaceAll('.', '\\.')}(?![\\w.-])`)
/** 本体の表の行のうち、書いたものを全部含むもの。 */
export const rowsWith = (...parts: string[]) =>
  within(screen.getByRole('main')).queryAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0 && parts.every((p) => textOf(r).includes(squeeze(p))))
/** 職員の一覧の行（利用者ID で1人に決める）。 */
export async function rowOf(userId: string): Promise<HTMLElement> {
  return waitFor(() => {
    const found = within(screen.getByRole('main')).queryAllByRole('row').filter((r) => idPattern(userId).test(cellTexts(r)))
    if (found.length !== 1) throw new Error(`「${userId}」の行が ${found.length} 個`)
    return found[0]!
  })
}
/** 要素の切れ目を空白にした行の文（氏名と利用者ID がくっついて、別の ID に見えないように）。 */
function cellTexts(row: Element): string {
  const parts: string[] = []
  const walker = document.createTreeWalker(row, NodeFilter.SHOW_TEXT)
  for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) parts.push(n.textContent ?? '')
  return parts.join(' ')
}
/** 一覧の行の利用者ID を、出ている順に。 */
export const shownIds = (server: Server) =>
  within(screen.getByRole('main')).queryAllByRole('row').flatMap((r) => server.people.filter((p) => idPattern(p.userId).test(cellTexts(r))).map((p) => p.userId).slice(0, 1))
export const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
export const bandButton = (name: string) => within(band()).getByRole<HTMLButtonElement>('button', { name })
/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
export function press(where: HTMLElement, name: string): void {
  const button = within(where).getByRole<HTMLButtonElement>('button', { name })
  expect(isDisabled(button), `［${name}］が押せない`).toBe(false)
  button.focus()
  fireEvent.click(button)
}
export const dialog = () => screen.findByRole('dialog')
export const run = (where: HTMLElement, name: string) => within(where).getByRole<HTMLButtonElement>('button', { name })
export const reasonBox = (where: HTMLElement) => within(where).getByRole<HTMLTextAreaElement>('textbox', { name: /^理由/ })
export const writeReason = (where: HTMLElement, text: string) => fireEvent.change(reasonBox(where), { target: { value: text } })
export const noDialog = () => waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
/** 知らせにフォーカスがあり、body に落ちていない。 */
export const focusOnNotice = (text: string) => waitFor(() => {
  expect(document.activeElement).not.toBe(document.body)
  expect(textOf(document.activeElement)).toContain(squeeze(text))
})
/** 完了の形の知らせ（見出しの文字「完了」。UI-6-9）に、その文があるか。 */
export const doneNotices = () => screen.queryAllByRole('status').map(textOf).filter((t) => t.startsWith('完了'))

/** 完了の形の知らせに全部の語があり、フォーカスもそこにある（文の全体が設計にない完了に使う）。 */
export const focusOnDone = (...parts: string[]) => waitFor(() => {
  const all = parts.map(squeeze)
  expect(doneNotices().filter((t) => all.every((p) => t.includes(p))), `完了：${all.join('・')}`).toHaveLength(1)
  for (const p of all) expect(textOf(document.activeElement)).toContain(p)
  expect(document.activeElement).not.toBe(document.body)
})

/** 職員の一覧（SM1）を開く。 */
export async function openList(who?: Session): Promise<void> {
  show(who)
  await go('職員の管理', '職員の管理')
  await rowOf('kanriko')
}
export async function select(userId: string): Promise<HTMLElement> {
  fireEvent.click(await rowOf(userId))
  return waitFor(() => band())
}
/** 絞り込み（件数つきのボタン）。 */
export const filterButton = (name: string) => {
  const found = within(screen.getByRole('main')).getAllByRole('button').filter((b) => textOf(b).startsWith(`${name}（`) || textOf(b) === name)
  if (found.length !== 1) throw new Error(`絞り込み「${name}」が ${found.length} 個`)
  return found[0]!
}
/** 職員の画面（SM2）を、一覧の行から開く。 */
export async function openStaff(userId: string, name: string): Promise<void> {
  fireEvent.click(filterButton('すべて'))
  await select(userId)
  press(band(), '職員を開く')
  await screen.findByRole('heading', { level: 1, name: new RegExp(`^職員：${name}`) })
  await settle()
}
export const card = (name: string) => screen.findByRole('region', { name })
/** 申請の一覧（SM4）を開く。 */
export async function openChanges(who?: Session): Promise<void> {
  show(who)
  await go(/^申請（/, '申請')
}

/** 種を固定した乱数（依存部品を足さない）。 */
export function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('staffKit.test.tsx') === true)
  describe('試験の部品：職員の管理の偽のサーバーが、本物と同じ決まりで答える', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      return { status: r.status, json: (r.status === 204 ? {} : await r.json()) as Json }
    }
    const one = async (userId: string) => ((await call('GET', '/api/admin/staff')).json.staff as Json[]).find((s) => s.userId === userId)!

    it('停止：200。版が古く、今の状態が求めた状態と同じで最後の変更が自分なら 200、ほかは 409。自分・停止していない人の無効・最後の管理者は 409', async () => {
      const server = serve()
      const stop = { status: 'suspended', reason: '確認のため', usageRevision: 0 }
      expect(await call('POST', usagePath('dr-ichiro'), stop)).toEqual({ status: 200, json: { usageStatus: 'suspended', usageRevision: 1 } })
      expect((await call('POST', usagePath('dr-ichiro'), stop)).status).toBe(200)
      expect((await call('POST', usagePath('dr-ichiro'), { status: 'active', reason: '戻す', usageRevision: 1 })).status).toBe(200)
      expect(await call('POST', usagePath('dr-ichiro'), stop)).toMatchObject({ status: 409, json: { type: 'urn:zero:problem:revision-mismatch', usageStatus: 'active', usageRevision: 2 } })
      expect(await call('POST', usagePath('kanriko'), stop)).toMatchObject({ json: { type: 'urn:zero:problem:self-target' } })
      expect(await call('POST', usagePath('ns-hanako'), { ...stop, status: 'disabled' })).toMatchObject({ json: { type: 'urn:zero:problem:suspend-first' } })
      expect(await as(server, 'mamoru', 'POST', usagePath('kanriko'), stop)).toBe(200)
      server.me = 'mamoru'
      expect(await call('POST', usagePath('mamoru'), { ...stop, status: 'disabled' })).toMatchObject({ json: { type: 'urn:zero:problem:last-admin' } })
    })

    it('4.4 の表：兼務とほかの管理者の有無で、予告（approval）と、実際の応答（200・202）が合う', async () => {
      for (const selfApproval of [false, true])
        for (const alone of [false, true]) {
          const people = staffOfClinic().filter((p) => !alone || p.userId !== 'mamoru')
          const server = serve(people, [], { policy: { selfApproval, revision: 1, lastChange: null } })
          const { approval } = (await call('GET', '/api/admin/staff')).json as { approval: { guarded: string; normal: string } }
          const change_ = (userId: string, roles: Role[]) => call('PUT', rolesPath(userId), { roles, reason: '試験', rolesRevision: 3 })
          expect((await change_('nt-sakae', ['dietitian', 'clerk'])).status).toBe(approval.normal === 'self' ? 200 : 202)
          expect((await change_('ns-hanako', ['nurse', 'admin'])).status).toBe(approval.guarded === 'self' ? 200 : 202)
          expect([approval.normal, approval.guarded]).toEqual([selfApproval ? 'self' : 'other_admin', selfApproval && alone ? 'self' : 'other_admin'])
          expect(server.people.find((p) => p.userId === 'ns-hanako')!.roles.includes('admin')).toBe(selfApproval && alone)
        }
    })

    it('申請：別の管理者だけが承認できる。同じ人の同じ決定の送り直しは 200、別の決定は 409。別の人の中身の違う申請があれば 409', async () => {
      const server = serve()
      const roles = { roles: ['dietitian', 'clerk'], reason: '受付も受け持つ', rolesRevision: 3 }
      const made_ = (await call('PUT', rolesPath('nt-sakae'), roles)).json as { change: { id: string; approveBlockedBy: string }; approversAvailable: number }
      expect([made_.change.approveBlockedBy, made_.approversAvailable]).toEqual(['own_request', 1])
      expect((await one('nt-sakae')).roles).toEqual(['dietitian'])
      const path = `/api/admin/staff-changes/${made_.change.id}/approve`
      expect(await call('POST', path)).toMatchObject({ status: 409, json: { type: 'urn:zero:problem:needs-another-admin' } })
      expect(await as(server, 'mamoru', 'PUT', rolesPath('nt-sakae'), { ...roles, roles: ['clerk'] })).toBe(409)
      expect(await as(server, 'mamoru', 'POST', path)).toBe(200)
      expect(await as(server, 'mamoru', 'POST', path)).toBe(200)
      expect((await one('nt-sakae')).rolesRevision).toBe(4)
      expect(await call('POST', path.replace('approve', 'withdraw'))).toMatchObject({ json: { type: 'urn:zero:problem:already-decided', decision: { outcome: 'approved', decidedBy: mamoru } } })
    })

    it('資格情報：片方を自分が出したら、もう片方は別の管理者。ほかに管理者がいなければ両方できる', async () => {
      for (const alone of [false, true]) {
        serve(staffOfClinic().filter((p) => !alone || p.userId !== 'mamoru'))
        const method = { identityVerificationMethod: '本人が目の前にいる' }
        expect((await call('POST', '/api/admin/users/dr-arata/password-reset', method)).status).toBe(200)
        expect((await one('dr-arata')).credentialActions).toEqual({ resetPassword: 'ok', enrolSecondFactor: alone ? 'ok' : 'needs_another_admin' })
        expect((await call('PUT', '/api/auth/second-factor/dr-arata', method)).status).toBe(alone ? 200 : 409)
        expect(await call('POST', '/api/admin/users/kanriko/password-reset', method)).toMatchObject({ json: { type: 'urn:zero:problem:self-target' } })
      }
    })

    it('登録：同じ requestId の同じ中身は 200、違う中身は 409。使われている利用者ID は 409。人は1人だけ増える', async () => {
      const server = serve()
      const body = { userId: 'dr-shin', displayName: '架空 新', roles: ['physician'], reason: '着任', requestId: 'r-1' }
      expect((await call('POST', '/api/admin/staff', body)).status).toBe(201)
      expect((await call('POST', '/api/admin/staff', body)).status).toBe(200)
      expect(await call('POST', '/api/admin/staff', { ...body, displayName: '架空 真' })).toMatchObject({ json: { type: 'urn:zero:problem:request-id-reused' } })
      expect(await call('POST', '/api/admin/staff', { ...body, requestId: 'r-2' })).toMatchObject({ json: { type: 'urn:zero:problem:login-id-taken' } })
      expect(server.people.filter((p) => p.userId === 'dr-shin')).toHaveLength(1)
      expect(await one('dr-shin')).toMatchObject({ roles: [], lastRolesRequest: { status: 'pending', after: { roles: ['physician'] } }, registeredBy: kanriko })
    })
  })
