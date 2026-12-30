// 職員の管理の画面の決まり（docs/specs/staff-administration.md 4.4・20.4〜20.12）。画面の部品を持たない計算だけを置く。
// 許可を決めるのはサーバー。ここは、押す前に「申請になるか、すぐ変わるか」「押せるか」を正しく伝えるために使う。
import type { Change, PendingChange, StaffList, StaffRow } from './api'

export const roleOrder: readonly string[] = ['physician', 'nurse', 'dietitian', 'clerk', 'admin']
export const isKnownRole = (role: string) => roleOrder.includes(role)
export const hasRole = (roles: readonly string[], role: string) => roles.includes(role)
/** 決まった職種の順にそろえる。知らない職種は後ろに残す（落とすと、押しただけで外れてしまう）。 */
export const inRoleOrder = (roles: readonly string[]) => [...roleOrder.filter((r) => roles.includes(r)), ...roles.filter((r) => !isKnownRole(r))]
export const sameRoles = (a: readonly string[], b: readonly string[]) => a.length === b.length && a.every((r) => b.includes(r))
export const added = (before: readonly string[], after: readonly string[]) => inRoleOrder(after).filter((r) => !before.includes(r))
export const removed = (before: readonly string[], after: readonly string[]) => inRoleOrder(before).filter((r) => !after.includes(r))

// ---- 一覧（20.4） ----

const mainRole = (row: StaffRow) => {
  const at = roleOrder.findIndex((r) => row.roles.includes(r))
  return at === -1 ? roleOrder.length : at
}
/** 職種の順（複数ならその中の最初の職種。職種なしは最後）、同じなら利用者ID の順。状態では並べない（操作で行が動かないように）。 */
export const sortStaff = (staff: readonly StaffRow[]) => [...staff].sort((a, b) => mainRole(a) - mainRole(b) || (a.userId < b.userId ? -1 : a.userId > b.userId ? 1 : 0))

export type StaffFilter = 'usable' | 'waiting' | 'suspended' | 'disabled' | 'all'
/** 最初のログインの準備が要る人（やり直しを含む）と、承認待ちの申請がある人（無効から戻す申請の出ている無効の人も数える）。 */
const isWaiting = (row: StaffRow) => row.pendingChanges.length > 0 || (row.usageStatus !== 'disabled' && row.credentials.status !== 'active')
export const matches = (filter: StaffFilter, row: StaffRow): boolean => {
  if (filter === 'usable') return row.usageStatus !== 'disabled'
  if (filter === 'waiting') return isWaiting(row)
  return filter === 'all' || row.usageStatus === filter
}

/** 期限の切れた仮のパスワードか。時刻は、一覧を読んだ時点（サーバーの時計）で比べる。 */
export const temporaryExpired = (row: StaffRow, asOf: string) => row.credentials.temporaryUntil !== null && Date.parse(row.credentials.temporaryUntil) <= Date.parse(asOf)
/** 回数によるロックの途中か（「画面ロック中」とは別のこと）。 */
export const isLockedOut = (row: StaffRow, asOf: string) => row.credentials.lockedUntil !== null && Date.parse(row.credentials.lockedUntil) > Date.parse(asOf)

// ---- 申請になるか、すぐ変わるか（4.4・6.5） ----

export const guardsRoles = (row: Pick<StaffRow, 'isMe' | 'roles'>, next: readonly string[]) =>
  hasRole(row.roles, 'admin') !== hasRole(next, 'admin') || (row.isMe && !hasRole(row.roles, 'physician') && hasRole(next, 'physician'))
/** 無効にする・無効から戻す変更が、守る変更か。 */
export const guardsUsage = (row: Pick<StaffRow, 'roles'>) => hasRole(row.roles, 'admin')
export const appliesNow = (list: StaffList, guarded: boolean) => (guarded ? list.approval.guarded : list.approval.normal) === 'self'

// ---- 承認できる人（20.6・20.12） ----

/** 「別の管理者（…）」に書く人：今承認できる管理者。対象の本人は、ほかに誰もいないときだけ書く。 */
export function otherApprovers(list: StaffList, targetId: string | null): readonly StaffRow[] {
  const others = list.staff.filter((s) => s.usableAdmin && !s.isMe)
  const notTarget = others.filter((s) => s.staffId !== targetId)
  return notTarget.length > 0 ? notTarget : others
}

/** 仮のパスワード・認証アプリのもう片方を出せる、ほかの管理者。対象の本人は、自分の分を出せないので入れない（20.8）。 */
export const otherIssuers = (list: StaffList, targetId: string): readonly StaffRow[] => list.staff.filter((s) => s.usableAdmin && !s.isMe && s.staffId !== targetId)

/** 承認できるようになりうる人：自分でも、この申請の対象でもない、無効でない管理者（準備中の人も入れる）。 */
export const candidates = (list: StaffList, targetId: string | null) =>
  sortStaff(list.staff.filter((s) => !s.isMe && s.staffId !== targetId && s.usageStatus !== 'disabled' && hasRole(s.roles, 'admin') && !s.usableAdmin))

// ---- 氏名と利用者ID ----

/** 空白を除き、全角と半角をそろえて比べる（20.5）。 */
export const comparableName = (name: string) => name.normalize('NFKC').replace(/\s/gu, '')
export function sameNames(staff: readonly StaffRow[], name: string, exceptId: string | null): readonly StaffRow[] {
  let wanted: string
  try {
    wanted = comparableName(name)
  } catch {
    return []
  }
  return wanted === '' ? [] : staff.filter((s) => s.staffId !== exceptId && comparableName(s.displayName) === wanted)
}

export const userIdForm = /^[a-z0-9][a-z0-9._-]{2,63}$/
export const nameMax = 40
/** 文字の数は、サーバーと同じに符号位置で数える（StaffRegistration.IsPersonName）。 */
export const nameLength = (name: string) => [...name.trim()].length
// 制御文字・見えない書式の文字・行と段落の区切りは、1つでもあれば断る。異体字の指定・埋め草・点字の空白は、それだけでできた氏名を断る（サーバーと同じ一覧）。
const refused = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\p{Cs}]/u
const unseen: readonly (readonly [number, number])[] = [
  [0x034f, 0x034f], [0x115f, 0x1160], [0x180b, 0x180d], [0x180f, 0x180f], [0x2800, 0x2800], [0x3164, 0x3164],
  [0xfe00, 0xfe0f], [0xffa0, 0xffa0], [0xfdd0, 0xfdef], [0xfffe, 0xffff], [0xe0100, 0xe01ef],
]
const isUnseen = (character: string) => {
  const code = character.codePointAt(0)!
  return /\s/u.test(character) || unseen.some(([from, to]) => from <= code && code <= to)
}
export const hasUnseen = (name: string) => refused.test(name.trim()) || (name.trim() !== '' && [...name].every(isUnseen))

// ---- 理由と本人確認の方法 ----

export const reasonMax = 500
export const identityMax = 200
/** 送る長さ。サーバーは前後の空白を除いた文字の数（UTF-16）で比べる。 */
export const sentLength = (text: string) => text.trim().length
/** 理由が送れない形のときの文。送れるなら null。 */
export function reasonProblem(reason: string, runLabel: string): string | null {
  const length = sentLength(reason)
  if (length === 0) return `理由を入れると［${runLabel}］を押せます。`
  return length > reasonMax ? `理由は ${reasonMax}文字までで入れてください（今 ${length}文字）。` : null
}

// ---- 本人にしかできないこと（無効にする窓と、その承認の窓。設計メモ15節の表と同じ中身） ----

export const onlyThem: Readonly<Record<string, readonly string[]>> = {
  physician: [
    '書きかけの記録・処方・検査の指示・栄養指導の依頼の、確定と破棄（残ると、その受付を閉じられません。処方と指示は、ほかの医師の記録の確定も止めます）',
    '確定した記録と処方の、訂正と取消（別の患者に出した処方も、取消せないまま残ります）',
    '確定した検査の指示・栄養指導の依頼の取消（残ると、次の受付で検査をすることがあります）',
    'この人が記録した予診の、訂正と取消',
  ],
  nurse: ['この人が記録した予診の、訂正と取消（残ると、誤った測定値がそのまま読まれます）'],
  dietitian: ['書きかけの栄養指導の記録の、確定と破棄（残ると、その受付の会計を送れません）', '確定した栄養指導の記録の、訂正と取消', 'この人が記録した予診（身長・体重）の、訂正と取消'],
}
export const hasOnlyThem = (roles: readonly string[]) => Object.keys(onlyThem).some((r) => roles.includes(r))

/** 申請の対象の職員の行。職員のいない申請と、一覧にいない人は null。 */
export const rowOf = (change: { readonly target: { readonly staffId: string } | null }, list: StaffList | null): StaffRow | null => list?.staff.find((s) => s.staffId === change.target?.staffId) ?? null

// ---- 権限の設定（20.7） ----

/** 設定で増やせる操作の名前と、設定にかかわらずできる職種。サーバーの権限の一覧（Access の Permissions.cs）と合わせる。 */
const permissionSettings: Readonly<Record<string, { readonly name: string; readonly always: readonly string[]; readonly delegated: boolean }>> = {
  'staff.patient_registration_roles': { name: '患者の登録・基本情報の訂正', always: ['physician', 'clerk'], delegated: false },
  'staff.delegated_entry.record': { name: '代行入力（記録）', always: [], delegated: true },
  'staff.delegated_entry.prescription': { name: '代行入力（処方）', always: [], delegated: true },
  'staff.delegated_entry.lab_order': { name: '代行入力（検査）', always: [], delegated: true },
  'staff.delegated_entry.procedure': { name: '代行入力（処置）', always: [], delegated: true },
  'staff.prescription_print_roles': { name: '処方箋の印刷', always: ['physician', 'clerk'], delegated: false },
}
export const settingName = (key: string | null) => (key !== null && Object.hasOwn(permissionSettings, key) ? permissionSettings[key].name : null)
export const isDelegated = (key: string | null) => key !== null && Object.hasOwn(permissionSettings, key) && permissionSettings[key].delegated
export const alwaysAllowed = (key: string | null) => (key !== null && Object.hasOwn(permissionSettings, key) ? permissionSettings[key].always : [])
/**
 * 設定の値が、画面の知っている職種の並びなら返す。ほかの形・知らない職種なら null（何ができるようになるかを出せない）。
 * サーバーは既定の値（だれにも広げない）を null で返す（一度も変えていない設定の前の値と、既定に戻す申請の後の値）ので、空の並びとして読む。
 */
export const settingRoles = (value: unknown): readonly string[] | null => (value === null ? [] : Array.isArray(value) && value.every((v) => typeof v === 'string' && isKnownRole(v)) ? (value as string[]) : null)

/** この画面が、承認すると何が起きるかを全部出せる申請か。出せないものは承認させない（知らない種類・設定・職種）。 */
export function understood(change: Change): boolean {
  if (change.kind === 'roles') return change.target !== null && change.before.roles !== null && change.after.roles !== null && change.after.roles.every(isKnownRole) && change.before.roles.every(isKnownRole)
  if (change.kind === 'disable' || change.kind === 'reactivate') return change.target !== null && change.target.roles.every(isKnownRole)
  if (change.kind === 'self_approval') return change.after.selfApproval === true
  return change.kind === 'permission_setting' && settingName(change.settingKey) !== null && settingRoles(change.before.settingValue) !== null && settingRoles(change.after.settingValue) !== null
}

// ---- 申請の一覧（20.7） ----

export type ChangeFilter = 'pending' | 'blocked' | 'decided' | 'all'
export const changeMatches = (filter: ChangeFilter, change: Change) => {
  if (filter === 'all') return true
  if (filter === 'pending') return change.status === 'pending'
  if (filter === 'decided') return ['approved', 'rejected', 'withdrawn'].includes(change.status)
  return !['pending', 'approved', 'rejected', 'withdrawn'].includes(change.status)
}
/** 古い順（期限の近い順）。 */
export const sortChanges = (changes: readonly Change[]) => [...changes].sort((a, b) => Date.parse(a.requestedAt) - Date.parse(b.requestedAt) || (a.id < b.id ? -1 : 1))

/** その職員の、使える・使えないを変える承認待ちの申請（ほかの申請と同時には出せない）。 */
export const pendingOf = (row: StaffRow): PendingChange | null => row.pendingChanges[0] ?? null

// ---- 利用を変える操作（20.6） ----

export type UsageOp = 'suspend' | 'resume' | 'disable' | 'reactivate'
export const usageAfter: Record<UsageOp, string> = { suspend: 'suspended', resume: 'active', disable: 'disabled', reactivate: 'active' }

/**
 * 今の状態で、この操作を出せない理由。押す前・窓を開いて読み直した後・409 の後に同じ判定をする。
 * とくに、もう求めた状態になっているときに送ると 200 が返るので（6.3）、「停止しました」と読ませないために止める。
 */
export function usageBlocked(op: UsageOp, row: StaffRow): string | null {
  const s = row.usageStatus
  if (op === 'suspend') {
    if (row.isMe) return '自分の利用は停止できません。'
    if (s === 'suspended') return 'すでに利用停止中です。'
    if (s === 'disabled') return '無効の職員です。'
  }
  if (op === 'resume') {
    if (s === 'active') return 'すでに有効です。'
    if (s === 'disabled') return '無効の職員です。先に、無効から戻してください。'
  }
  if (op === 'disable') {
    if (s === 'disabled') return 'すでに無効です。'
    if (s === 'active' && !hasRole(row.roles, 'admin')) return '先に利用を停止すると、無効にできます。'
  }
  if (op === 'reactivate') {
    if (s === 'active') return 'すでに有効です。'
    if (s === 'suspended') return '利用停止中の職員です。［停止を解除する］で戻してください。'
  }
  if ((op === 'disable' || op === 'reactivate') && row.pendingChanges.length > 0) return `承認待ちの申請があるので、${op === 'disable' ? '無効にできません' : '無効から戻せません'}。`
  return s === 'active' || s === 'suspended' || s === 'disabled' ? null : '利用の状態が分からないので、変えられません。'
}
