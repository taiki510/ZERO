// 安全設定の確かめ（SM6。docs/specs/staff-administration.md 20.11）の、まとまりへの分け方と文。画面の部品を持たない計算だけを置く。
// 符号の正本は、サーバーの SecurityReviews.cs（DifferenceCategories）と SecurityHistory.cs（UnrecordedReasons・AuditDetails）。知らない符号は隠さず、値のまま出す。
import { roleLabel } from '../auth/roles'
import { formatDateTime } from '../ui'
import type { Difference, Person, ReviewChange, SecurityDiff, Values } from './api'
import { canonical, isMeasurementItem, rawText, renamed, reviewSettingName, reviewSettingValue } from './reviewSettings'
import { added, removed } from './rules'
import { approvalPolicyText, operatorName, rolesLine, usageText, who } from './text'

// ---- まとまり（出す順） ----

export type GroupKey = 'invalid' | 'unrecorded' | 'policy' | 'physician' | 'others' | 'settings' | 'staff'
export type Group = { readonly key: GroupKey; readonly rows: readonly Difference[] }

const groupNames: Readonly<Record<GroupKey, string>> = {
  invalid: '読めない設定',
  unrecorded: '変更の記録がない差',
  policy: '申請と承認',
  physician: '医師の職種を付けた・外した',
  others: 'そのほかの変更',
  settings: '今の設定',
  staff: '今の職員',
}
const groupOrder = Object.keys(groupNames) as GroupKey[]
const unitOf = (key: GroupKey) => (key === 'staff' ? '人' : '件')
export const groupTitle = (g: Group) => `${groupNames[g.key]}（${g.rows.length}${unitOf(g.key)}）`
export const seenText = (g: Group) => `この${g.rows.length}${unitOf(g.key)}を見た`

const knownCategories: readonly string[] = ['invalid', 'unrecorded', 'self_approval', 'physician', 'changed', 'added', 'removed']
const isPolicy = (d: Pick<Difference, 'settingKey' | 'staff' | 'before' | 'after'>) => d.settingKey === null && d.staff === null && (d.before?.selfApproval ?? d.after?.selfApproval ?? null) !== null

function groupOf(d: Difference, first: boolean): GroupKey {
  if (d.category === 'invalid' || d.category === 'unrecorded') return d.category
  // 「別の人が行う」に戻した変更は changed で届く。「そのほか」に埋もれさせない。
  if (isPolicy(d) && ['self_approval', 'changed', 'added'].includes(d.category)) return 'policy'
  if (first) return d.staff === null ? 'settings' : 'staff'
  return d.category === 'physician' ? 'physician' : 'others'
}

/** 0件のまとまりは入れない。まとまりの中は、応答の順のまま。 */
export function groupsOf(diff: SecurityDiff): readonly Group[] {
  const first = diff.previous === null
  return groupOrder.map((key) => ({ key, rows: diff.differences.filter((d) => groupOf(d, first) === key) })).filter((g) => g.rows.length > 0)
}

/** 申請と承認を同じ人が行えるか（上の注意を出すか）。兼務の口は別に読まない。 */
export const selfApprovalNow = (diff: SecurityDiff) => diff.differences.some((d) => d.category === 'self_approval')

export const unknownCategory = (d: Difference) => (knownCategories.includes(d.category) ? null : `不明な種類（${d.category}）`)

// ---- 項目と値 ----

/** 職員の項目は、氏名と利用者ID を分けて出す。ほかは name だけ。 */
export function itemName(d: Pick<Difference, 'settingKey' | 'staff' | 'before' | 'after'> & Partial<Pick<Difference, 'unrecordedReason'>>): { readonly name: string; readonly userId: string | null } {
  if (d.settingKey !== null) return { name: reviewSettingName(d.settingKey, d.before?.settingValue, d.after?.settingValue), userId: null }
  if (d.staff !== null) return { name: d.staff.displayName, userId: d.staff.userId }
  if (isPolicy(d)) return { name: '申請と承認の決まり', userId: null }
  return { name: d.unrecordedReason === 'audit_mismatch' ? '安全設定を確かめた記録' : '対象の分からない変更', userId: null }
}

/** 職員があって値がないものは、運用者の操作（ロックの解除・管理者の復旧）の記録。 */
export const isOperatorAction = (d: Difference) => d.category === 'unrecorded' && d.staff !== null && d.before === null && d.after === null

export const noValue = '―'
export function valueText(key: string | null, v: Values | null): string {
  if (v === null) return noValue
  if (key !== null) return reviewSettingValue(key, v.settingValue)
  if (v.selfApproval !== null) return approvalPolicyText(v.selfApproval)
  if (v.roles !== null) return v.usageStatus === null ? rolesLine(v.roles) : `${rolesLine(v.roles)}（${usageText(v.usageStatus)}）`
  if (v.usageStatus !== null) return usageText(v.usageStatus)
  return v.settingValue === null ? noValue : rawText(v.settingValue)
}

/** 前と後の文。値が違うのに同じ文になるもの（画面が名前を付けていない部分だけが違う）は、届いた値も添える。 */
function valuePair(d: Difference): readonly [string, string] {
  const pair = [valueText(d.settingKey, d.before), valueText(d.settingKey, d.after)] as const
  if (d.settingKey === null || d.before === null || d.after === null || pair[0] !== pair[1] || sameValue(d) || renamed(d.settingKey, d.before.settingValue, d.after.settingValue) !== null) return pair
  return [`${pair[0]}（届いた値：${rawText(d.before.settingValue)}）`, `${pair[1]}（届いた値：${rawText(d.after.settingValue)}）`]
}

const sameValue = (d: Difference) => d.before !== null && d.after !== null && canonical(d.before) === canonical(d.after)

/** 「前回」「今」の欄。notes は、値の下に添える文。 */
export type Cells = { readonly before: string; readonly after: string; readonly notes: readonly string[] }

function staffNotes(before: Values, after: Values): readonly string[] {
  const [from, to] = [before.roles ?? [], after.roles ?? []]
  const usage = after.usageStatus
  return [
    ...(added(from, to).length > 0 ? [`付いた：${added(from, to).map(roleLabel).join('・')}`] : []),
    ...(removed(from, to).length > 0 ? [`外れた：${removed(from, to).map(roleLabel).join('・')}`] : []),
    ...(usage !== null && usage !== before.usageStatus ? [`${usageText(usage)}になった`] : []),
  ]
}

export function cellsOf(d: Difference): Cells {
  const staff = d.staff !== null
  const [from, to] = valuePair(d)
  const before = d.before === null && d.after !== null ? (staff ? 'まだいなかった' : 'まだなかった') : from
  const after = d.after === null && d.before !== null ? '使われなくなった' : to
  const notes: string[] = []
  if (sameValue(d)) {
    notes.push('前回と同じ値')
    // 読めない設定と「同じ人が行える」は、変わっていなくても出る。
    if (d.category === 'self_approval') notes.push('同じ人が行える間は、確かめた後も出ます。')
    if (d.category !== 'invalid' && (d.category !== 'self_approval' || d.changes.length > 0)) notes.push('間に変更か保存し直しがあったか、ZERO の更新で扱いが変わりました。')
  } else if (d.before !== null && d.after !== null) {
    if (staff) notes.push(...staffNotes(d.before, d.after))
    const name = renamed(d.settingKey, d.before.settingValue, d.after.settingValue)
    if (name !== null) notes.push(`名前：${name}`)
  }
  if (d.category === 'invalid')
    notes.push(
      d.after === null
        ? `この項目の値を出せません（ZERO の中の誤り）。${operatorName}に伝えてください。`
        : `保存された値を読めないため、「今」の値で動いています。${operatorName}に伝えてください。`,
    )
  return { before, after, notes }
}

/** 「変更の記録がない差」の「値」の欄。応答の before は前回確かめた値ではないので、「前回」と書かない。 */
export function unrecordedValue(d: Difference): { readonly recorded: string; readonly now: string } | { readonly text: string } {
  const [from, to] = valuePair(d)
  if (d.unrecordedReason === 'current_mismatch') return { recorded: from, now: to }
  const known = [...(d.before === null ? [] : [from]), ...(d.after === null ? [] : [to])]
  return { text: known.length === 0 ? noValue : known.join(' → ') }
}

/** 「分かっていること」の文。偽の記録から来た氏名で、関係のない人を疑わせないよう、食い違いには「限りません」を付ける。 */
export function unrecordedText(d: Difference): string {
  const { unrecordedReason: reason, auditDetail: detail } = d
  switch (reason) {
    case 'current_mismatch':
      return sameValue(d) ? '値は最後の記録と同じですが、変えた回数が記録と合いません。' : '変えた記録がありません。今の値が、最後の記録と違います。'
    case 'missing_row':
      return d.settingKey !== null || d.staff !== null || isPolicy(d)
        ? '申請・承認の決定・変更のどれかの記録が、なくなっています。'
        : '操作の記録はありますが、変更の内容がなくなっています。だれの、どの設定の変更かは分かりません。'
    case 'request_mismatch':
      return '承認された申請と、変更の中身が合いません。右に出ている人が申請・承認した変更とは限りません。'
    case 'audit_mismatch': {
      if (detail === 'no_record') {
        const what = isOperatorAction(d) ? '運用者の操作の内容' : d.settingKey === null && d.staff === null && !isPolicy(d) ? '確かめた記録' : '変更か申請の内容'
        return `${what}は残っていますが、だれが操作したかの記録がありません。`
      }
      if (detail === 'actor_mismatch') return '操作した人が、操作の記録と違います。右に出ている人が行ったとは限りません。'
      if (detail === 'unexpected_record') return '操作の記録には、ふだん使う接続元を認めたとありますが、運用者の操作の内容には残っていません。'
      return `記録が合いません（${detail ?? reason}）。`
    }
    default:
      return `記録が合いません（${reason ?? '理由なし'}）。`
  }
}

// ---- 変えた人・日時・理由 ----

const personOrOperator = (p: Person | null) => (p === null ? operatorName : who(p))

/** 変えた1回の、日時と人（理由は別に出す）。single は、承認した人がいないときの、人の前の言葉。 */
export function changeLine(c: ReviewChange, single: string): string {
  const people =
    c.approvedBy === null
      ? `${single}：${personOrOperator(c.requestedBy)}`
      : c.requestedBy?.userId === c.approvedBy.userId
        ? `申請と承認：${who(c.approvedBy)}`
        : `申請：${personOrOperator(c.requestedBy)}、承認：${who(c.approvedBy)}`
  return `${formatDateTime(c.at)}　${people}`
}

/** 測定の項目は、範囲か「使う・使わない」の最後の変更だけが届く。名前の変更の人は分からない。 */
export const measurementChangeLine = (c: ReviewChange) => `範囲か「使う・使わない」の最後の変更：${formatDateTime(c.at)}　${personOrOperator(c.requestedBy)}`

export const isMeasurementChange = (d: Difference) => isMeasurementItem(d.settingKey)

/** 同じ項目が「変更の記録がない差」にもあるか。運用者の操作の記録は、職種・利用の変更ではないので数えない。 */
export function alsoUnrecorded(d: Difference, diff: SecurityDiff): boolean {
  return diff.differences.some((u) => {
    if (u.category !== 'unrecorded' || isOperatorAction(u)) return false
    if (d.settingKey !== null) return u.settingKey === d.settingKey
    if (d.staff !== null) return u.staff?.userId === d.staff.userId
    return isPolicy(d) && isPolicy(u)
  })
}

/** 記録の食い違いがある項目の、変えた人の下に添える文。偽の記録の氏名を、事実として読ませない。 */
export const doubtfulText = 'この項目には、記録が合わないところがあります。ここに出ている人が変えたとは限りません。上の「変更の記録がない差」を見てください。'

/** 変えた人が届いていないときの文。「だれも変えていない」と読ませない（ほかのモジュールの設定は、変えた人がいつも届かない）。 */
export function noChangeText(d: Difference, diff: SecurityDiff): string {
  if (alsoUnrecorded(d, diff)) return '変えた記録がありません。上の「変更の記録がない差」を見てください。'
  if (d.category === 'self_approval' && sameValue(d)) return '前回から変わっていません。'
  if (diff.previous === null || d.category === 'invalid') return '変えた人は、この画面では分かりません。'
  if (d.category === 'added' && d.settingKey !== null) return 'ZERO の更新で増えた設定か、新しく足した項目です。'
  return '変えた人は、この画面では分かりません。職員が変えたか、ZERO の更新で変わりました。'
}

// ---- 読み直した内容との比べ ----

/** before になかった行（中身が1つでも違う行）の位置。同じ中身の行が増えたときは、増えた分だけを数える。 */
export function changedRows(before: SecurityDiff, after: SecurityDiff): ReadonlySet<Difference> {
  const left = new Map<string, number>()
  for (const d of before.differences) left.set(canonical(d), (left.get(canonical(d)) ?? 0) + 1)
  const changed = new Set<Difference>()
  for (const d of after.differences) {
    const count = left.get(canonical(d)) ?? 0
    if (count === 0) changed.add(d)
    else left.set(canonical(d), count - 1)
  }
  return changed
}

/** 確かめた記録が、送る前に読んだものから変わったか。端末の時計とは比べない。 */
export const reviewMoved = (before: SecurityDiff, after: SecurityDiff) => canonical(before.previous) !== canonical(after.previous)
