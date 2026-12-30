// #84 実装G1 の、実装者の試験。受入テストが骨だけを見ている文の全体と、実装で決めたこと（docs/specs/staff-administration.md 20.6・20.7・21.8）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  as, band, card, change, dialog, doneNotices, focusOnDone, focusOnNotice, go, isDisabled, jst, listPath, callsTo, noDialog, openChanges, openList, openStaff, person, press, rolesPath, run, seen, select, sent, serve, settle, squeeze, staffOfClinic, suspended, textOf, usagePath, writeReason,
  type Change, type Person, type Server,
} from './staffKit.test'
import { valueLostText } from './text'

const check = (box: HTMLElement) => fireEvent.click(within(box).getByRole('checkbox'))
/** 完了の文の全体（見出しの「完了」を除いて同じ）が出て、フォーカスも知らせの枠にある。 */
const whole = async (text: string) => {
  await focusOnNotice(text)
  expect(doneNotices().map((t) => t.replace(/^完了/, ''))).toEqual([squeeze(text)])
}

describe('#84 すぐ変わった操作の、完了の文の全体（20.6）。「ログインできます」と書かない', () => {
  const cases: [string, string, () => Person[], boolean, boolean, string][] = [
    ['利用を停止する', 'ck-ichiro', staffOfClinic, false, false, '架空 一郎（ck-ichiro）さんの利用を停止しました（08:53）。'],
    ['停止を解除する', 'ns-yasumi', staffOfClinic, false, false, '架空 休美（ns-yasumi）さんの停止を解除しました（08:53）。'],
    ['無効にする', 'ns-yasumi', staffOfClinic, true, false, '架空 休美（ns-yasumi）さんを無効にしました（08:53）。'],
    ['無効から戻す', 'dr-saburo', staffOfClinic, true, true, '架空 三郎（dr-saburo）さんを無効から戻しました（08:53）。職種は、前のまま（医師）です。'],
  ]
  it.each(cases)('%s', async (action, userId, people, needsCheck, selfApproval, text) => {
    const server = serve(people(), [], { policy: { selfApproval, revision: 0, lastChange: null } })
    await openList()
    await openStaff(userId, server.people.find((p) => p.userId === userId)!.displayName)
    press(await card('利用'), action)
    const box = await dialog()
    writeReason(box, '架空の理由')
    if (needsCheck) check(box)
    press(box, action)
    await noDialog()
    await whole(text)
  })
})

describe('#84 決めた後の文の全体（20.7）。5つの種類と、却下・取り下げ', () => {
  const nurse = person('ns-hanako', '架空 花子', ['nurse'])
  const make = (kind: Change['kind'], over: Partial<Change> = {}, requester = 'mamoru') => change(kind, kind === 'self_approval' || kind === 'permission_setting' ? null : 'ns-hanako', requester, over)
  const setting = { settingKey: 'staff.delegated_entry.prescription', before: [], after: ['nurse'] }
  const cases: [string, Person, () => Change, string, boolean, string][] = [
    ['職種', nurse, () => make('roles', { baseRoles: ['nurse'], requestedRoles: ['nurse', 'admin'] }), '承認', false, '架空 花子（ns-hanako）さんの職種を変える申請を承認しました（08:53）：看護師 → 看護師・管理者。'],
    ['無効にする', suspended('ns-hanako', '架空 花子', ['clerk'], '架空'), () => make('disable', { baseUsage: 'suspended', baseRoles: ['clerk'] }), '承認', false, '架空 花子（ns-hanako）さんを無効にする申請を承認しました（08:53）。無効になりました。'],
    ['無効から戻す', { ...suspended('ns-hanako', '架空 花子', ['nurse'], '架空'), usage: 'disabled' }, () => make('reactivate', { baseUsage: 'disabled', baseRoles: ['nurse'] }), '承認', true, '架空 花子（ns-hanako）さんを無効から戻す申請を承認しました（08:53）。有効に戻りました。職種は、前のまま（看護師）です。'],
    ['同じ人が行える', nurse, () => make('self_approval', { before: false, after: true }), '承認', false, '申請と承認を同じ人が行えるようにする申請を承認しました（08:53）。申請と承認を同じ人が行えます。'],
    ['権限の設定', nurse, () => make('permission_setting', setting), '承認', false, '権限の設定「代行入力（処方）」を変える申請を承認しました（08:53）。できるようになった職種：看護師。'],
    ['却下', nurse, () => make('roles', { baseRoles: ['nurse'], requestedRoles: ['nurse', 'admin'] }), '却下', false, '架空 花子（ns-hanako）さんの職種を変える申請を却下しました（08:53）。この申請による変更はありません。'],
    ['取り下げ', nurse, () => make('roles', { baseRoles: ['nurse'], requestedRoles: ['nurse', 'admin'] }, 'kanriko'), '取り下げ', false, '架空 花子（ns-hanako）さんの職種を変える申請を取り下げました（08:53）。この申請による変更はありません。'],
  ]
  it.each(cases)('%s', async (_, target, made, how, needsCheck, text) => {
    const people = staffOfClinic().map((p) => (p.userId === 'ns-hanako' ? target : p))
    serve(people, [made()])
    await openChanges()
    fireEvent.click(await waitFor(() => within(screen.getByRole('main')).getAllByRole('row')[1]!))
    press(await waitFor(() => band()), how === '承認' ? '内容を確かめて承認する' : how === '却下' ? '却下する' : '取り下げる')
    const box = await dialog()
    if (needsCheck) check(box)
    if (how === '却下') writeReason(box, '架空の理由')
    press(box, how === '承認' ? '承認する' : how === '却下' ? '却下する' : '取り下げる')
    await noDialog()
    await whole(text)
  })
})

describe('#84 実装で決めたこと（21.8）', () => {
  it('窓を開く前に別の管理者が止めていたら、送らずに止め、「すでに利用停止中です。」と出す（人がしたことを自分の完了と読ませない）', async () => {
    const server = serve()
    await openList()
    await select('ck-ichiro')
    await as(server, 'mamoru', 'POST', usagePath('ck-ichiro'), { status: 'suspended', reason: '別の管理者の理由', usageRevision: 0 })
    press(band(), '利用を停止する')
    const box = await dialog()
    writeReason(box, '架空の理由')
    await waitFor(() => expect(textOf(box)).toContain('すでに利用停止中です。'))
    expect(isDisabled(run(box, '利用を停止する'))).toBe(true)
    fireEvent.click(run(box, '利用を停止する'))
    expect(sent(server)).toEqual([])
  })

  it('職員の画面を開いた後、窓を開く前に別の管理者が職種を変えていたら、職員の画面で見た版番号を送って 409 で止まる（見ていない変更を上書きしない）', async () => {
    const server = serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openList()
    await openStaff('nt-sakae', '架空 栄')
    server.now = jst('09:00')
    expect(await as(server, 'mamoru', 'PUT', rolesPath('nt-sakae'), { roles: ['nurse'], reason: '先', rolesRevision: 3 })).toBe(200)
    press(await card('職種'), '職種を変える')
    const box = await dialog()
    await settle()
    fireEvent.click(within(box).getByRole('checkbox', { name: /^医事職員/ }))
    writeReason(box, 'わたしの理由')
    press(box, '職種を変える')
    await seen('別の職員（架空 守）が先に変更しました（09:00）：管理栄養士 → 看護師。あなたの操作は行っていません。')
    expect(sent(server).map(([, , body]) => (body as { rolesRevision: number }).rolesRevision)).toEqual([3])
    expect(doneNotices()).toEqual([])
    expect(server.people.find((x) => x.userId === 'nt-sakae')!.roles).toEqual(['nurse'])
  })

  it('同じ行き先を左の列でもう一度押すと、読み直す（職員の管理・申請）。古い一覧のまま承認へ進ませない', async () => {
    const server: Server = serve()
    await openList()
    const before = callsTo(server, 'GET', listPath).length
    await go('職員の管理', '職員の管理')
    await waitFor(() => expect(callsTo(server, 'GET', listPath).length).toBe(before + 1))
    await go(/^申請（/, '申請')
    expect(within(screen.getByRole('main')).queryByText(/ns-hanako/)).toBeNull()
    server.changes.push(change('roles', 'ns-hanako', 'mamoru', { baseRoles: ['nurse'], requestedRoles: ['nurse', 'admin'] }))
    await go(/^申請（/, '申請')
    await waitFor(() => expect(textOf(screen.getByRole('main'))).toContain('ns-hanako'))
  })

  it('承認できる人がいない：候補が仮のパスワードの期限切れなら、出し直すと承認できると書く', async () => {
    serve(staffOfClinic().map((p) => (p.userId === 'mamoru' ? { ...p, temporaryUntil: jst('08:00', '2026-12-25') } : p)))
    await openList()
    await openStaff('ns-hanako', '架空 花子')
    press(await card('職種'), '職種を変える')
    const box = await dialog()
    fireEvent.click(within(box).getByRole('checkbox', { name: /^管理者/ }))
    await waitFor(() => expect(textOf(box)).toContain(squeeze('架空 守（mamoru）さんは管理者ですが、仮のパスワードの期限が切れているので、ログインできません。出し直すと承認できます。')))
  })

  it('ロックの後の認証アプリの文の全体。本人のスマートフォンに登録が済んでいることがあるので、出し直しを促すだけにしない', () => {
    expect(valueLostText({ kind: 'authenticator', displayName: '架空 新太', userId: 'dr-arata' })).toBe(
      '架空 新太（dr-arata）さんの認証アプリの鍵の表示は終わりました。本人の認証アプリに6桁の数字が出ていなければ、［職員の管理］からこの職員を開き、［認証アプリを登録し直す］を押してください。',
    )
    expect(valueLostText({ kind: 'password', displayName: '架空 新太', userId: 'dr-arata' })).toBe('架空 新太（dr-arata）さんの仮のパスワードの表示は終わりました。伝えていなければ、もう一度出してください。')
  })

  it('同じ人が行える → 別の人が行う：完了の文の全体', async () => {
    serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openChanges()
    press(screen.getByRole('main'), 'この決まりを変える')
    const box = await dialog()
    writeReason(box, '架空の理由')
    press(box, '別の人が行うに変える')
    await noDialog()
    await focusOnDone('申請と承認を「別の人が行う」に変えました（08:53）。')
  })
})
