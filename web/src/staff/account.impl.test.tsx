// #84 実装G2 の、実装者の試験。受入テスト（accountNotices・accountPassword）が名指ししていない場面（docs/specs/staff-administration.md 21.9 の表）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  account, acked, ackPath, accountLabel, approved, asIchiro, byOperator, countPath, dayOf, failed, hasNoText, hasText, headings, ichiro, itemsOf, newPassword, notice, noticesPath, noticeTexts, offline, oldPassword, openPassword, openPasswordButton, record, reset, roles, says,
  serveAccount, setting, showAccount, stoppedAdmin, submitPassword, typePasswords,
} from './accountKit.test'
import { asKanriko, callsTo, change, focusOnNotice, holder, kanriko, mamoru, navItem, once, press, problem, processedOnly, settle, textOf } from './staffKit.test'
import type { NoticeItem } from './api'
import { groupByDay, noticeText } from './noticeText'

const d25 = '2026/12/25（金）'
const d24 = '2026/12/24（木）'

describe('確かめたと記録する：受入テストの場面の続き', () => {
  it('記録した直後は、次の日のボタンにフォーカスがあっても、続けて押した分（Enter の2度押し）を受けない。少し後なら受ける', async () => {
    const list = [reset('18:24'), reset('09:00', '2026-12-24')]
    const server = serveAccount(list)
    await showAccount()
    record('self', d25)
    await says('完了', `${d25}の1件を確かめたと記録しました（08:53）。`)
    const next = dayOf('self', d24).button!
    await waitFor(() => expect(document.activeElement).toBe(next))
    fireEvent.click(next)
    await settle()
    expect(acked(server)).toEqual([itemsOf(list[0]!)])
    expect(list[1]!.acknowledged).toBe(false)
    await settle(700)
    fireEvent.click(next)
    await says('完了', `${d24}の1件を確かめたと記録しました（08:53）。`)
    expect(acked(server)).toHaveLength(2)
  })

  it('分けて送った2回目が 404：前の分は残っているので「記録していません」と言わない', async () => {
    const server = serveAccount(Array.from({ length: 1001 }, () => reset('18:20')))
    await showAccount()
    const real = server.answer
    once(server, 'POST', ackPath, (call) => {
      once(server, 'POST', ackPath, () => problem(404, 'not-found'))
      return real(call)
    })
    record('self', d25)
    await says('注意', '確かめたと記録できたか、確かめられませんでした。読み直したところ、まだ記録されていない知らせがあります。もう一度、その日のボタンを押してください。')
    hasNoText('記録していません', '確かめたと記録しました')
    expect(acked(server)).toHaveLength(2)
    expect(dayOf('self', d25).items).toHaveLength(1)
  })

  it('応答がなく読み直しもできなかった後に、［知らせを読み直す］で読めたら、結果の文も今の知らせに合わせて替わり、フォーカスはその文へ', async () => {
    const server = serveAccount([reset('18:24')])
    await showAccount()
    once(server, 'POST', ackPath, processedOnly(server))
    once(server, 'GET', noticesPath, () => failed())
    record('self', d25)
    await says('エラー', '確かめたと記録できたか、確かめられませんでした。［知らせを読み直す］を押して確かめてください。')
    press(account(), '知らせを読み直す')
    await says('お知らせ', `${d25}の1件は、確かめたと記録されています。`)
    await focusOnNotice('確かめたと記録されています。')
    expect(noticeTexts('エラー')).toEqual([])
    expect(acked(server)).toHaveLength(1)
  })

  it('読めないまま［知らせを読み直す］を押しても読めない・読めた：フォーカスは body に落ちない', async () => {
    const server = serveAccount([reset('18:24')])
    once(server, 'GET', noticesPath, () => failed())
    await showAccount()
    once(server, 'GET', noticesPath, offline)
    press(account(), '知らせを読み直す')
    await waitFor(() => expect(document.activeElement).toBe(within(account()).getByRole('button', { name: '知らせを読み直す' })))
    press(account(), '知らせを読み直す')
    await focusOnNotice('確かめていない知らせ（1件）')
  })

  it('記録の結果は送る面の外に留まる。パスワードの節を開くと送る面の中へ移り（低い画面で節を隠さない）、消えない。次の記録でまた留まる', async () => {
    const server = serveAccount([reset('18:24'), reset('09:00', '2026-12-24')])
    await showAccount()
    const inScroll = () => within(account()).getByRole('region', { name: '知らせとパスワード' }).contains(within(account()).getByText(/を確かめたと記録しました（/))
    record('self', d25)
    await says('完了', `${d25}の1件を確かめたと記録しました（08:53）。`)
    expect(inScroll()).toBe(false)
    await openPassword()
    expect(inScroll()).toBe(true)
    // 記録の応答を待つ間に節を開いても、届いた結果は見える所（送る面の外）に出る
    press(account(), 'やめる')
    await settle(700)
    const held = holder()
    once(server, 'POST', ackPath, held.hold)
    record('self', d24)
    await openPassword()
    await held.deliver(server.answer)
    await says('完了', `${d24}の1件を確かめたと記録しました（08:53）。`)
    expect(inScroll()).toBe(false)
  })

  it('最初のフォーカスは［閉じる］。古い日から記録したら、次のフォーカスは残りのうち最も古い日。残りがどれも記録できない日なら結果の文', async () => {
    serveAccount([reset('18:24'), reset('09:00', '2026-12-24'), notice('kakuu_mirai', '09:00', {}, '2026-12-23')])
    await showAccount()
    expect(document.activeElement).toBe(within(account()).getByRole('button', { name: '閉じる' }))
    record('self', d24)
    await waitFor(() => expect(document.activeElement).toBe(dayOf('self', d25).button))
    await settle(700)
    record('self', d25)
    await focusOnNotice(`${d25}の1件を確かめたと記録しました（08:53）。`)
  })

  it('画面の権限にほかの管理者あてがなくても、サーバーが返した知らせは隠さない（帯1の件数と合う）', async () => {
    const server = serveAccount([reset('18:24', undefined, { target: kanriko }), stoppedAdmin('18:20')], 'kanriko')
    await showAccount({ ...asKanriko, permissions: [] })
    expect(headings()).toEqual(['確かめていない知らせ（1件）', 'ほかの管理者・運用者が行ったこと（1件）', '確かめた知らせ（90日以内）'])
    await accountLabel('自分のアカウント（知らせ 2件）')
    expect(callsTo(server, 'GET', noticesPath)).toHaveLength(1)
  })
})

describe('パスワードを変えた後', () => {
  it('管理者：自分が出した申請が承認できなくなるので、件数を読み直す。完了の文は、もう一度節を開くと消える', async () => {
    const server = serveAccount([], 'kanriko', undefined, [change('roles', 'nt-sakae', 'kanriko', { requestedRoles: ['clerk'] })])
    await showAccount(asKanriko)
    await waitFor(() => expect(textOf(navItem(/^申請（/))).toBe('申請（承認待ち1件）'))
    await openPassword()
    typePasswords(oldPassword, newPassword)
    server.changes[0]!.spoiled = 'requester_changed'
    const before = callsTo(server, 'GET', countPath).length
    submitPassword()
    await says('完了', 'パスワードを変えました（08:53）。ほかの端末のログインは終わりました。')
    await waitFor(() => expect(callsTo(server, 'GET', countPath).length).toBeGreaterThan(before))
    await waitFor(() => expect(textOf(navItem(/^申請（/))).toBe('申請（承認待ち0件）'))
    fireEvent.click(openPasswordButton()!)
    await waitFor(() => expect(within(account()).getByLabelText('今のパスワード')).toBe(document.activeElement))
    expect(noticeTexts('完了')).toEqual([])
  })

  it('欄が空のときは、空の欄へフォーカスを移す', async () => {
    serveAccount([])
    await showAccount(asIchiro)
    await openPassword()
    typePasswords(oldPassword, '')
    submitPassword()
    hasText('新しいパスワードを入れてください。')
    expect(document.activeElement).toBe(within(account()).getByLabelText(/^新しいパスワード/))
    expect(screen.queryByText('今のパスワードを入れてください。')).toBeNull()
  })
})

describe('知らせの文：設計の表にない組み合わせで、事実と違うことを書かない', () => {
  const item = (over: Parameters<typeof notice>[2], kind = 'staff_role_change'): NoticeItem => {
    const { actorKind, ...rest } = notice(kind, '18:20', over)
    return { ...rest, byOperator: actorKind === 'operator' }
  }
  const text = (n: NoticeItem) => noticeText(n, ichiro.userId)

  it('運用者が職種を変えた：「変えた人」は運用者', () => {
    expect(text(item({ ...byOperator, ...roles(['nurse'], ['nurse', 'admin']) }))).toEqual({ known: true, text: 'あなたの職種が変わりました：看護師 → 看護師・管理者（変えた人：ZERO を動かしている運用者）。' })
  })

  it('行った人・対象・前後の値がない：推し量らず、内容を出せない知らせにする', () => {
    for (const n of [item({ performedBy: null, ...roles([], ['nurse']) }), item({}), item({ audience: 'admins', target: null, ...roles([], ['nurse']) }), item({ audience: 'self' }, 'approval_policy_change')]) expect(text(n).known).toBe(false)
  })

  it('別の人が承認した職種の変更が、ほかの管理者あてに届いた：「自分で承認しました」と書かない', () => {
    const n = item({ audience: 'admins', target: { userId: 'ns-hanako', displayName: '架空 花子' }, ...approved(kanriko, mamoru), ...roles(['nurse'], ['clerk']) })
    expect(text(n).text).toBe('架空 花子（ns-hanako）さんの職種が変わりました：看護師 → 医事職員（申請：架空 管理子（kanriko）、承認：架空 守（mamoru））。')
  })

  it('値を読めない設定の変更を、「同じ内容・同じ値で保存しました」と書かない', () => {
    const prescription = item({ audience: 'admins', performedBy: kanriko, target: null, ...setting('staff.delegated_entry.prescription', ['kakuu-role'], ['kakuu-other']) }, 'permission_setting_change')
    const lockout = item({ audience: 'admins', performedBy: kanriko, target: null, ...setting('auth.lockout_duration', null, null) }, 'auth_setting_change')
    for (const n of [prescription, lockout]) expect(text(n).text).toContain('変えました：画面に出せない値 → 画面に出せない値')
  })

  it('中身を出せない設定の変更（知らない設定・前後のどちらかの値を読めない）は、確かめたと記録させない。読めるものは記録できる（HZ-803）', () => {
    const change = (kind: string, key: string, before: unknown, after: unknown) => text(item({ audience: 'admins', performedBy: kanriko, target: null, ...setting(key, before, after) }, kind)).known
    expect(change('permission_setting_change', 'staff.kakuu_future', ['nurse'], [])).toBe(false)
    expect(change('auth_setting_change', 'auth.kakuu_future', 7, 8)).toBe(false)
    expect(change('permission_setting_change', 'staff.delegated_entry.prescription', null, ['kakuu-role'])).toBe(false)
    expect(change('auth_setting_change', 'auth.lockout_duration', 'PT15M', 15)).toBe(false)
    expect(change('permission_setting_change', 'staff.delegated_entry.prescription', null, ['nurse'])).toBe(true)
    expect(change('auth_setting_change', 'auth.lockout_duration', 15, 30)).toBe(true)
  })

  it('日のまとめは、届いた順によらず、日も日の中も新しい順', () => {
    const list = [notice('password_reset', '09:00', {}, '2026-12-24'), notice('password_reset', '18:20'), notice('password_reset', '18:24')].map(({ actorKind, ...n }) => ({ ...n, byOperator: actorKind === 'operator' }))
    expect(groupByDay(list).map((d) => [d.date, d.items.map((n) => n.id)])).toEqual([[d25, [list[2]!.id, list[1]!.id]], [d24, [list[0]!.id]]])
  })
})
