// 自分のアカウント（SM7）の知らせの文と、日ごとのまとめ（docs/specs/staff-administration.md 20.9）。画面の部品を持たない計算だけを置く。
// 文は、サーバーが返した「行った人・申請した人・承認した人・対象」をそのまま使う。だれが行ったかを、画面で推し量らない。
import { roleLabel } from '../auth/roles'
import { formatDateWithWeekday } from '../ui'
import type { NoticeItem, Person } from './api'
import { alwaysAllowed, settingName, settingRoles } from './rules'
import { approvalPolicyText, operatorName, rolesLine, usageText, who, whoSan } from './text'

/** 知らせの文。known が false なら、この画面では中身を出せない（確かめたと記録させない）。 */
export type NoticeText = { readonly text: string; readonly known: boolean }

/** 認証の設定の名前と単位（安全設定の確かめ SM6 も同じ名前を使う）。 */
export const authSettings: Readonly<Record<string, { readonly name: string; readonly unit: string }>> = {
  'auth.lockout_failure_count': { name: 'ロックまでの失敗の回数', unit: '回' },
  'auth.lockout_duration': { name: 'ロックが続く時間', unit: '分' },
  'auth.idle_lock_after': { name: '操作がないときに画面をロックするまでの時間', unit: '分' },
}

const same = (a: Person | null, b: Person | null) => a !== null && b !== null && a.userId === b.userId

const appVerbs: Readonly<Record<string, string>> = { enrolled: '登録しました', re_enrolled: '登録し直しました', removed: '外しました' }

type UsageMove = 'suspend' | 'resume' | 'disable' | 'reactivate'
/** 前後の値から、利用に行ったことを決める。知らない状態・変わっていないものは null。 */
function usageMove(before: string | null | undefined, after: string | null | undefined): UsageMove | null {
  if (before === 'active' && after === 'suspended') return 'suspend'
  if (before === 'suspended' && after === 'active') return 'resume'
  if ((before === 'active' || before === 'suspended') && after === 'disabled') return 'disable'
  return before === 'disabled' && after === 'active' ? 'reactivate' : null
}

const unreadable = '画面に出せない値'
/** 権限の設定で許した職種。もともとできる職種は並べない（できるようになったと読ませない）。画面の知らない形なら null。 */
export function allowedRolesText(key: string | null, value: unknown): string | null {
  const roles = settingRoles(value)
  if (roles === null) return null
  const shown = roles.filter((r) => !alwaysAllowed(key).includes(r))
  return shown.length === 0 ? 'なし' : shown.map(roleLabel).join('・')
}

export function noticeText(notice: NoticeItem, myUserId: string): NoticeText {
  const { performedBy, requestedBy, approvedBy, target, before, after } = notice
  const unknown = (value: string | null | undefined): NoticeText => ({ known: false, text: `この知らせの内容を、この画面では出せません（種類：${value ?? notice.kind}）。ブラウザで画面を読み直してください。` })
  const known = (text: string): NoticeText => ({ known: true, text })
  /** 知らない設定か、値を読めない設定の変更。だれが変えたかは出すが、何がどう変わったかを出せないので、確かめたと記録させない（申請の承認と同じ扱い）。 */
  const hidden = (text: string): NoticeText => ({ known: false, text })
  const name = (p: Person) => (p.userId === myUserId ? 'あなた' : who(p))
  const forMe = notice.audience === 'self'
  if (!forMe && notice.audience !== 'admins') return unknown(notice.kind)

  const actor = notice.byOperator ? operatorName : performedBy === null ? null : name(performedBy)
  if (actor === null) return unknown(notice.kind)
  /** 対象の人（「あなた」「自分」「架空 守（mamoru）さん」）。対象のない知らせでは使わない。 */
  const whom = forMe ? 'あなた' : target === null ? null : same(target, performedBy) ? '自分' : whoSan(target)
  const aboutPerson = ['password_reset', 'second_factor_change', 'staff_role_change', 'user_usage_change', 'operator_account_action', 'auth_event'].includes(notice.kind)
  if (aboutPerson && whom === null) return unknown(notice.kind)

  /** 1人で申請して承認したか。 */
  const alone = same(requestedBy, approvedBy)
  const people =
    requestedBy === null
      ? `（変えた人：${actor}）`
      : alone
        ? `（申請と承認：${name(requestedBy)}）`
        : `（申請：${name(requestedBy)}${approvedBy === null ? '' : `、承認：${name(approvedBy)}`}）`

  switch (notice.kind) {
    case 'password_reset':
      return known(`${actor}が、${whom}の仮のパスワードを出しました。`)

    case 'second_factor_change': {
      const verb = notice.action !== null && Object.hasOwn(appVerbs, notice.action) ? appVerbs[notice.action] : null
      return verb === null ? unknown(notice.action) : known(`${actor}が、${whom}の認証アプリを${verb}。`)
    }

    case 'staff_role_change': {
      if (before?.roles == null || after?.roles == null) return unknown(notice.kind)
      const values = `${rolesLine(before.roles)} → ${rolesLine(after.roles)}`
      if (forMe || (requestedBy !== null && !alone)) return known(`${whom}の職種が変わりました：${values}${people}。`)
      return known(`${actor}が、${whom}の職種を変え${alone ? '、自分で承認しました' : 'ました'}：${values}`)
    }

    case 'user_usage_change': {
      const move = usageMove(before?.usageStatus, after?.usageStatus)
      if (move === null) return unknown(`${before?.usageStatus ?? '値なし'} → ${after?.usageStatus ?? '値なし'}`)
      if (requestedBy !== null && (forMe || !alone)) return known(`${whom}の利用が変わりました：${usageText(before?.usageStatus ?? '')} → ${usageText(after?.usageStatus ?? '')}${people}。`)
      if (move === 'suspend') return known(`${actor}が、${whom}の利用を停止しました。`)
      if (move === 'resume') return known(`${actor}が、${whom}の利用の停止を解除しました。`)
      const did = move === 'disable' ? ['無効にし', '無効にしました'] : ['無効から戻し', '無効から戻しました']
      return known(`${actor}が、${whom}を${alone ? `${did[0]}、自分で承認しました` : did[1]}。`)
    }

    case 'operator_account_action': {
      if (notice.action === 'recovered') return known(`${actor}が、${whom}の仮のパスワードと、認証アプリの新しい鍵を出しました。`)
      if (notice.action !== 'unlocked') return unknown(notice.action)
      const trusted = notice.trustedSource === null ? '' : `あわせて、接続元（インターネットの番地）${notice.trustedSource} を、ふだん使う接続元として認めました。`
      return known(`${actor}が、${whom}のロックを解きました。${trusted}`)
    }

    case 'auth_event':
      // 取り込みの後の再発行のパスワードには期限がなく、変更も求めないので、「仮の」と書かない。
      return notice.action === 'imported_admin.reissued' ? known(`${actor}が、データの取り込みの後に、${whom}の新しいパスワードと、認証アプリの新しい鍵を設定しました。`) : unknown(notice.action)

    case 'permission_setting_change': {
      const setting = settingName(notice.settingKey)
      if (setting === null) return hidden(`${actor}が、不明な設定（${notice.settingKey ?? ''}）を変えました。`)
      const [from, to] = [allowedRolesText(notice.settingKey, before?.settingValue ?? null), allowedRolesText(notice.settingKey, after?.settingValue ?? null)]
      if (from === null || to === null) return hidden(`${actor}が、「${setting}」を許す職種を変え${alone ? '、自分で承認しました' : 'ました'}：${from ?? unreadable} → ${to ?? unreadable}`)
      if (from === to) return known(`${actor}が、「${setting}」を許す職種を、同じ内容（${to}）で保存し${alone ? '、自分で承認しました' : 'ました'}。`)
      return known(`${actor}が、「${setting}」を許す職種を変え${alone ? '、自分で承認しました' : 'ました'}：${from} → ${to}`)
    }

    case 'approval_policy_change': {
      if (before?.selfApproval == null || after?.selfApproval == null) return unknown(notice.kind)
      const values = `${approvalPolicyText(before.selfApproval)} → ${approvalPolicyText(after.selfApproval)}`
      return known(requestedBy !== null ? `申請と承認の決まりが変わりました：${values}${people}。` : `${actor}が、申請と承認の決まりを変えました：${values}`)
    }

    case 'auth_setting_change': {
      const setting = notice.settingKey !== null && Object.hasOwn(authSettings, notice.settingKey) ? authSettings[notice.settingKey] : null
      if (setting === null) return hidden(`${actor}が、不明な設定（${notice.settingKey ?? ''}）を変えました。`)
      const value = (v: unknown) => (typeof v === 'number' ? `${v}${setting.unit}` : null)
      const [from, to] = [value(before?.settingValue), value(after?.settingValue)]
      if (from === null || to === null) return hidden(`${actor}が、${setting.name}を変えました：${from ?? unreadable} → ${to ?? unreadable}`)
      return known(from === to ? `${actor}が、${setting.name}を、同じ値（${to}）で保存しました。` : `${actor}が、${setting.name}を変えました：${from} → ${to}`)
    }

    case 'security_review':
      return known(`${actor}が、安全設定を確かめたと記録しました。`)

    default:
      return unknown(notice.kind)
  }
}

/** 1つの日の知らせ。date は曜日つきの日付（日本時間）。 */
export type NoticeDay = { readonly date: string; readonly items: readonly NoticeItem[] }

/** 日ごとにまとめる。日も、日の中も、新しい順。 */
export function groupByDay(items: readonly NoticeItem[]): readonly NoticeDay[] {
  const days = new Map<string, NoticeItem[]>()
  for (const item of [...items].sort((a, b) => Date.parse(b.occurredAt) - Date.parse(a.occurredAt))) {
    const date = formatDateWithWeekday(item.occurredAt)
    const day = days.get(date)
    if (day === undefined) days.set(date, [item])
    else day.push(item)
  }
  return [...days].map(([date, dayItems]) => ({ date, items: dayItems }))
}

export const noticeKey = (n: { readonly kind: string; readonly id: string }) => `${n.kind}\n${n.id}`
