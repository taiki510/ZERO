// 職員の管理の画面の文（docs/specs/staff-administration.md 20.3〜20.12）。同じことを2つの画面で違う言葉にしないよう、ここに集める。
import { roleLabel, rolesText } from '../auth/roles'
import { formatDateTime, formatTime } from '../ui'
import { decisionIn, type Change, type Decision, type Person, type RolesChange, type StaffRow, type UsageChange, type StaffList } from './api'
import type { ShownValue } from './use'
import { added, inRoleOrder, removed, settingName, settingRoles, type UsageOp, otherIssuers, understood, hasRole } from './rules'

/** 氏名（利用者ID）。同じ氏名の人がいるので、知らせの文でもいつも並べる。 */
export const who = (p: Person) => `${p.displayName}（${p.userId}）`
export const whoSan = (p: Person) => `${who(p)}さん`
export const operatorName = 'ZERO を動かしている運用者'

const usageNames: Readonly<Record<string, string>> = { active: '有効', suspended: '利用停止中', disabled: '無効' }
export const usageText = (status: string) => (Object.hasOwn(usageNames, status) ? usageNames[status] : `不明な状態（${status}）`)
export const rolesLine = (roles: readonly string[]) => rolesText(inRoleOrder(roles))

const changeStates: Readonly<Record<string, string>> = {
  pending: '承認待ち',
  approved: '承認済み',
  rejected: '却下',
  withdrawn: '取り下げ',
  expired: '期限切れ',
  stale: '対象の状態が変わった',
  requester_changed: '申請者の状態が変わった',
}
export const changeStateText = (status: string) => (Object.hasOwn(changeStates, status) ? changeStates[status] : `不明な状態（${status}）`)

/** ログインの状態（一覧の列・窓の枠・選んだ行の帯で同じ文）。「画面ロック中」には必ず「画面」を付ける（回数によるロックと別のこと）。 */
export function sessionText(row: StaffRow): string {
  const { state, lastActivityAt } = row.session
  const last = lastActivityAt === null ? '' : `最後の操作 ${formatTime(lastActivityAt)}`
  if (state === 'none') return 'ログインしていない'
  const name = state === 'active' ? 'ログイン中' : state === 'locked' ? '画面ロック中' : `不明な状態（${state}）`
  return last === '' ? name : `${name}（${last}）`
}
/** 窓の枠では、いつの時点かを添える。 */
export function sessionTextAt(row: StaffRow, asOf: string): string {
  const { state, lastActivityAt } = row.session
  const at = `${formatTime(asOf)} 時点`
  if (state === 'none') return `ログインしていない（${at}）`
  const name = state === 'active' ? 'ログイン中' : state === 'locked' ? '画面ロック中' : `不明な状態（${state}）`
  return lastActivityAt === null ? `${name}（${at}）` : `${name}（最後の操作 ${formatTime(lastActivityAt)}。${at}）`
}
export const isLoggedIn = (row: StaffRow) => row.session.state !== 'none'

// ---- 申請の名前と中身 ----

/** 申請の名前（完了・お知らせの文の主語。だれの、何の申請かが分かる形）。 */
export function changeName(change: Pick<Change, 'kind' | 'target' | 'settingKey' | 'after'>): string {
  const target = change.target === null ? '対象の職員' : whoSan(change.target)
  if (change.kind === 'roles') return `${target}の職種を変える申請`
  if (change.kind === 'disable') return `${target}を無効にする申請`
  if (change.kind === 'reactivate') return `${target}を無効から戻す申請`
  if (change.kind === 'self_approval') return '申請と承認を同じ人が行えるようにする申請'
  if (change.kind === 'permission_setting') {
    const name = settingName(change.settingKey)
    return name === null ? `不明な設定（${change.settingKey ?? ''}）を変える申請` : `権限の設定「${name}」を変える申請`
  }
  return `不明な種類（${change.kind}）の申請`
}

export const approvalPolicyText = (selfApproval: boolean) => (selfApproval ? '同じ人が行える' : '別の人が行う')
export const settingValueText = (value: unknown) => {
  const roles = settingRoles(value)
  return roles === null ? '画面に出せない値' : roles.length === 0 ? 'なし' : roles.map(roleLabel).join('・')
}

/** 変わるところ。「付く：医師」「外れる：看護師」。 */
export const rolesDiff = (before: readonly string[], after: readonly string[]): readonly string[] => [
  ...added(before, after).map((r) => `付く：${roleLabel(r)}`),
  ...removed(before, after).map((r) => `外れる：${roleLabel(r)}`),
]
export const settingDiff = (before: readonly string[], after: readonly string[], done: boolean): readonly string[] => [
  ...(added(before, after).length > 0 ? [`できるように${done ? 'なった職種' : 'なる'}：${added(before, after).map(roleLabel).join('・')}`] : []),
  ...(removed(before, after).length > 0 ? [`できなく${done ? 'なった職種' : 'なる'}：${removed(before, after).map(roleLabel).join('・')}`] : []),
]

/** 申請の中身（一覧の列・帯）。前の行が何をするか、後の行が前後の値。 */
export function changeSummary(change: Pick<Change, 'kind' | 'settingKey' | 'before' | 'after'>): { readonly what: readonly string[]; readonly values: string | null } {
  const { before, after } = change
  if (change.kind === 'roles') return { what: rolesDiff(before.roles ?? [], after.roles ?? []), values: `${rolesLine(before.roles ?? [])} → ${rolesLine(after.roles ?? [])}` }
  if (change.kind === 'disable') return { what: ['無効にする'], values: before.usageStatus === null ? null : `${usageText(before.usageStatus)} → 無効` }
  if (change.kind === 'reactivate') return { what: ['無効から戻す'], values: before.usageStatus === null ? null : `${usageText(before.usageStatus)} → 有効` }
  if (change.kind === 'self_approval') return { what: ['申請と承認を同じ人が行えるようにする'], values: `${approvalPolicyText(before.selfApproval === true)} → ${approvalPolicyText(after.selfApproval === true)}` }
  if (change.kind === 'permission_setting') {
    const name = settingName(change.settingKey)
    return { what: [name === null ? `権限の設定：不明な設定（${change.settingKey ?? ''}）` : `権限の設定：${name}`], values: `${settingValueText(before.settingValue)} → ${settingValueText(after.settingValue)}` }
  }
  return { what: [`不明な種類（${change.kind}）`], values: null }
}

const outcomeNames: Readonly<Record<string, string>> = { approved: '承認', rejected: '却下', withdrawn: '取り下げ' }

/** 決めた後の完了の文（20.7。画面の設計 2.2）。前後と時刻は、応答の申請から出す。 */
export function decidedText(change: Change): string {
  const at = change.decision === null ? '' : `（${formatTime(change.decision.decidedAt)}）`
  const name = changeName(change)
  if (change.status === 'rejected') return `${name}を却下しました${at}。この申請による変更はありません。`
  if (change.status === 'withdrawn') return `${name}を取り下げました${at}。この申請による変更はありません。`
  const head = `${name}を承認しました${at}`
  const { before, after } = change
  if (change.kind === 'roles') return `${head}：${rolesLine(before.roles ?? [])} → ${rolesLine(after.roles ?? [])}。`
  if (change.kind === 'disable') return `${head}。無効になりました。`
  if (change.kind === 'reactivate') return `${head}。有効に戻りました。職種は、前のまま（${rolesLine(change.target?.roles ?? [])}）です。`
  if (change.kind === 'self_approval') return `${head}。申請と承認を同じ人が行えます。`
  const [from, to] = [settingRoles(before.settingValue), settingRoles(after.settingValue)]
  return `${head}。${from === null || to === null ? '' : settingDiff(from, to, true).map((d) => `${d}。`).join('')}`
}

/** 結果が分からず読み直したら、もう決まっていた（画面の設計 2.4）。 */
export function alreadyDecidedState(change: Change): string {
  const d = change.decision
  const state = change.status === 'approved' ? '承認されています' : change.status === 'rejected' ? '却下されています' : '取り下げられています'
  return `${changeName(change)}は、${state}${d === null ? '' : `（${formatTime(d.decidedAt)}${d.decidedBy === null ? '' : ` ${d.decidedBy.displayName}`}）`}。`
}

/** 409 already-decided。だれが先に決めたかを書き、自分が決めたとは書かない。 */
export function decidedByOther(body: Record<string, unknown>): string {
  const d: Decision | null = decisionIn(body)
  if (d === null || !Object.hasOwn(outcomeNames, d.outcome)) return 'この申請は、先に決まっています。今の内容を確かめてください。'
  const verb = d.outcome === 'withdrawn' ? '取り下げました' : `${outcomeNames[d.outcome]}しました`
  return `この申請は、${d.decidedBy === null ? '別の職員' : d.decidedBy.displayName}が先に${verb}（${formatTime(d.decidedAt)}）。`
}

// ---- 利用と職種の操作 ----

export const usageOpName: Record<UsageOp, string> = { suspend: '利用を停止する', resume: '停止を解除する', disable: '無効にする', reactivate: '無効から戻す' }

/** すぐ変わったときの完了の文（画面の設計 2.1）。「ログインできます」とは書かない（パスワードや認証アプリがそろっているとは限らない）。 */
export function usageDone(op: UsageOp, row: StaffRow, at: string): string {
  const san = whoSan(row)
  const time = formatTime(at)
  if (op === 'suspend') return `${san}の利用を停止しました（${time}）。`
  if (op === 'resume') return `${san}の停止を解除しました（${time}）。`
  if (op === 'disable') return `${san}を無効にしました（${time}）。`
  return `${san}を無効から戻しました（${time}）。職種は、前のまま（${rolesLine(row.roles)}）です。`
}

/** 結果が分からないときの、したことの言い方（「停止できたか、確かめられませんでした」）。 */
export const usageUncertain: Record<UsageOp, string> = {
  suspend: '停止できたか、確かめられませんでした。',
  resume: '停止を解除できたか、確かめられませんでした。',
  disable: '無効にできたか、確かめられませんでした。',
  reactivate: '無効から戻せたか、確かめられませんでした。',
}
export const usageFailed: Record<UsageOp, string> = {
  suspend: '利用を停止できませんでした。',
  resume: '停止を解除できませんでした。',
  disable: '無効にできませんでした。',
  reactivate: '無効から戻せませんでした。',
}

export type LastChange = { readonly at: string; readonly byOperator: boolean; readonly by: Person | null; readonly diff: string }
export const lastUsage = (c: UsageChange): LastChange => ({ at: c.changedAt, byOperator: c.byOperator, by: c.changedBy, diff: `${usageText(c.statusBefore)} → ${usageText(c.statusAfter)}` })
export const lastRoles = (c: RolesChange): LastChange => ({ at: c.changedAt, byOperator: c.changedBy === null, by: c.changedBy, diff: `${rolesLine(c.before)} → ${rolesLine(c.after)}` })

/** 409 revision-mismatch（20.12）。最後の変更が自分でも「先に行っています」とは書かない。 */
export function changedFirst(last: LastChange, myUserId: string, tail: string): string {
  const what = `（${formatTime(last.at)}）：${last.diff}。`
  if (last.by !== null && last.by.userId === myUserId) return `あなたが別の画面で先に変更しました${what}今の操作は行っていません。${tail}`
  const subject = last.byOperator || last.by === null ? operatorName : `別の職員（${last.by.displayName}）`
  return `${subject}が先に変更しました${what}あなたの操作は行っていません。${tail}`
}

/** 変えた時刻と人（「08:53 架空 管理子」）。 */
export const stamp = (last: LastChange) => `${formatTime(last.at)} ${last.byOperator || last.by === null ? operatorName : last.by.displayName}`
export const stampFull = (at: string, by: Person | null) => `${formatDateTime(at)} ${by === null ? operatorName : by.displayName}`

export const names = (people: readonly Person[]) => people.map((p) => p.displayName).join('・')
/** 「別の管理者（架空 守）」。承認できる人がいなければ、括弧を出さない（文は NoApprover が続ける）。 */
export const anotherAdmin = (people: readonly Person[]) => (people.length === 0 ? '別の管理者' : `別の管理者（${names(people)}）`)

/** 値の窓を出したまま、ロックで画面が消えた後の知らせ（画面の設計 3）。値は残していないので、だれの何だったかだけを言う。 */
export const valueLostText = (lost: ShownValue) =>
  lost.kind === 'password'
    ? `${whoSan(lost)}の仮のパスワードの表示は終わりました。伝えていなければ、もう一度出してください。`
    : `${whoSan(lost)}の認証アプリの鍵の表示は終わりました。本人の認証アプリに6桁の数字が出ていなければ、［職員の管理］からこの職員を開き、［認証アプリを登録し直す］を押してください。`

export const forbiddenText = 'この操作をする権限がありません。画面を閉じるか、管理者に確かめてください。'
export const selfApprovalWarning = '今は、申請と承認を同じ人が行えます。管理者が2人以上になったら、［申請］の［この決まりを変える］で「別の人が行う」に戻してください。'

/** この画面では中身を出せない申請の文。却下はできる。 */
export function unknownText(change: Change): string | null {
  if (understood(change)) return null
  const what = change.kind === 'permission_setting' ? `不明な設定（${change.settingKey ?? ''}）` : `不明な内容（${change.kind}）`
  return `${what}です。何ができるようになるかを出せないので、この画面では承認できません。ZERO を動かしている運用者に伝えてください。`
}

// ---- 仮のパスワードと認証アプリ（20.8） ----

export type CredentialKind = 'password' | 'authenticator'
/** 出すボタンの名前。登録済みの人には「登録し直す」（今の認証アプリが使えなくなるため）。 */
export const credentialLabel = (kind: CredentialKind, row: StaffRow) => (kind === 'password' ? '仮のパスワードを出す' : row.credentials.hasSecondFactor ? '認証アプリを登録し直す' : '認証アプリを登録する')

/** 今出せない理由（20.8）。出せるなら null。自分の分・無効・もう片方を自分が行った、の3つ。 */
export function credentialBlocked(kind: CredentialKind, row: StaffRow, list: StaffList): string | null {
  const state = kind === 'password' ? row.credentialActions.resetPassword : row.credentialActions.enrolSecondFactor
  if (state === 'ok') return null
  if (state === 'user_disabled') return '無効の職員です。'
  if (state === 'self_target') return '自分のものは、ここでは変えられません。'
  if (state === 'needs_another_admin') return needsAnother(kind, row, list)
  return `今は出せません（${state}）。`
}
export function needsAnother(kind: CredentialKind, row: StaffRow, list: StaffList) {
  const issuers = otherIssuers(list, row.staffId)
  // 対象の本人のほかに管理者がいない（管理者が2人の医療機関）。本人は自分の分を出せないので、名前を出すと行き止まりになる。
  if (issuers.length === 0 && hasRole(row.roles, 'admin'))
    return kind === 'password'
      ? `認証アプリをあなたが登録したので、仮のパスワードをあなたは出せません。ほかに出せる管理者がいないので、${operatorName}に頼んでください。`
      : `仮のパスワードをあなたが出したので、認証アプリをあなたは登録できません。ほかに登録できる管理者がいないので、${operatorName}に頼んでください。`
  const admin = anotherAdmin(issuers)
  return kind === 'password' ? `認証アプリをあなたが登録したので、仮のパスワードは${admin}が出します。` : `仮のパスワードをあなたが出したので、認証アプリは${admin}が登録します。`
}
