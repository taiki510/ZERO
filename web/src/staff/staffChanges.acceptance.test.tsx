// #84 実装G1 の実装前の受入テスト（qa）。申請の一覧と、承認・却下・取り下げ（SM4）、申請と承認の決まり。設計は docs/specs/staff-administration.md 20.7・20.12。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  as, band, bandButton, change, dialog, doneNotices, filterButton, focusOnDone, focusOnNotice, holder, isDisabled, jst, kanriko, navItem, noDialog, offline, once, openChanges, person, press, problem, processedOnly,
  reasonBox, reply, rowsWith, run, seen, sent, serve, settle, spies, squeeze, staffOfClinic, suspended, textOf, writeReason, writes, type Change, type Person, type Server,
} from './staffKit.test'

const has = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).toContain(squeeze(text))
}
const hasNot = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).not.toContain(squeeze(text))
}
const main = () => screen.getByRole('main')
/** 行を、行に出る語で1つに決めて選ぶ。 */
async function pick(...parts: string[]): Promise<HTMLElement> {
  const row = await waitFor(() => {
    const found = rowsWith(...parts)
    if (found.length !== 1) throw new Error(`「${parts.join('・')}」の行が ${found.length} 個`)
    return found[0]!
  })
  fireEvent.click(row)
  return waitFor(() => band())
}
const doctor = (over: Partial<Change> = {}) => change('roles', 'dr-arata', 'mamoru', { requestedRoles: ['physician'], reason: '医師免許の写しを確かめた', ...over })
const approvePath = (c: Change) => `/api/admin/staff-changes/${c.id}/approve`
const open = '内容を確かめて承認する'
async function openApproval(...parts: string[]): Promise<HTMLElement> {
  await pick(...parts)
  press(band(), open)
  return dialog()
}

describe('#84 申請の一覧（SM4）', () => {
  it('既定は「承認待ち」で、左の列の件数と同じ数。古い順。状態ごとの絞り込みに、7つの状態が1つずつ入る', async () => {
    const gone = (outcome: 'approved' | 'rejected' | 'withdrawn') => ({ outcome, decidedBy: kanriko, decidedAt: jst('08:50'), approvalKind: 'other_admin', reason: outcome === 'rejected' ? '免許を確かめられない' : null })
    const list = [
      doctor({ requestedAt: jst('08:40') }),
      change('disable', 'ns-yasumi', 'mamoru', { baseRoles: ['nurse'], baseUsage: 'suspended', requestedAt: jst('08:30') }),
      change('roles', 'ns-hanako', 'mamoru', { baseRoles: ['nurse'], requestedRoles: ['clerk'], requestedAt: jst('08:00', '2026-12-10'), expiresAt: jst('08:00', '2026-12-17') }),
      change('roles', 'nt-sakae', 'mamoru', { baseRoles: ['dietitian'], requestedRoles: ['clerk'], spoiled: 'stale' }),
      change('roles', 'reception1', 'mamoru', { baseRoles: ['clerk'], requestedRoles: ['nurse'], spoiled: 'requester_changed' }),
      change('roles', 'dr-ichiro', 'mamoru', { baseRoles: ['physician'], requestedRoles: ['clerk'], decision: gone('approved') }),
      change('roles', 'ck-ichiro', 'mamoru', { baseRoles: ['clerk'], requestedRoles: ['nurse'], decision: gone('rejected') }),
      change('reactivate', 'dr-saburo', 'mamoru', { baseRoles: ['physician'], baseUsage: 'disabled', decision: gone('withdrawn') }),
    ]
    serve(staffOfClinic(), list)
    await openChanges()
    const body = () => within(main()).getAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0).map(textOf)
    await waitFor(() => expect(body()).toHaveLength(2))
    expect(textOf(filterButton('承認待ち'))).toContain('（2）')
    expect(filterButton('承認待ち').getAttribute('aria-pressed')).toBe('true')
    expect(textOf(navItem(/^申請（/))).toBe('申請（承認待ち2件）')
    expect([body()[0]!.includes('ns-yasumi'), body()[1]!.includes('dr-arata')]).toEqual([true, true])
    for (const text of ['承認待ち', '付く：医師', '職種なし → 医師', '架空 新太', 'dr-arata', '架空 守', 'mamoru', '08:40']) expect(body()[1]).toContain(squeeze(text))
    expect(body()[0]).toContain('無効にする')
    fireEvent.click(filterButton('承認できない'))
    await waitFor(() => expect(body()).toHaveLength(3))
    expect(textOf(filterButton('承認できない'))).toContain('（3）')
    for (const [userId, state] of [['ns-hanako', '期限切れ'], ['nt-sakae', '対象の状態が変わった'], ['reception1', '申請者の状態が変わった']] as const) expect(rowsWith(userId, state)).toHaveLength(1)
    fireEvent.click(filterButton('済んだもの'))
    await waitFor(() => expect(body()).toHaveLength(3))
    for (const [userId, state] of [['dr-ichiro', '承認済み'], ['ck-ichiro', '却下'], ['dr-saburo', '取り下げ']] as const) expect(rowsWith(userId, state)).toHaveLength(1)
    expect(textOf(await pick('ck-ichiro'))).toContain('免許を確かめられない')
    has(band(), '架空 管理子')
    for (const name of [open, '却下する', '取り下げる']) expect(within(band()).queryByRole('button', { name })).toBeNull()
    fireEvent.click(filterButton('すべて'))
    await waitFor(() => expect(body()).toHaveLength(8))
  })

  it('空・読めない・403 を分ける', async () => {
    const server = serve()
    await openChanges()
    await seen('承認待ちの申請はありません。')
    has(main(), '申請と承認：別の人が行う')
    once(server, 'GET', /staff-changes$/, () => problem(403, 'forbidden'))
    press(main(), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    fireEvent.click(navItem(/^申請（/))
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalled())
    hasNot(main(), '承認待ちの申請はありません。')
  })
})

describe('#84 承認（20.7）', () => {
  it('同じ氏名の人への申請が2つある：選んだ申請の中身と対象・申請した人を窓に出し、その申請へだけ送る。完了の文にフォーカスが移り、対象の職種が変わる', async () => {
    const other = change('roles', 'dr-ichiro', 'mamoru', { baseRoles: ['physician'], requestedRoles: ['physician', 'clerk'], reason: '上の一郎' })
    const mine = change('roles', 'ck-ichiro', 'mamoru', { baseRoles: ['clerk'], requestedRoles: ['physician', 'clerk'], reason: '免許の写しを確かめた' })
    const server = serve(staffOfClinic(), [other, mine])
    await openChanges()
    const box = await openApproval('ck-ichiro')
    has(box, '架空 一郎', 'ck-ichiro', '承認すると、すぐに職種が変わります。戻すには、もう一度申請と承認が要ります。', '付く：医師', '医事職員', '架空 守', 'mamoru', '免許の写しを確かめた', 'この人が医師であることを確かめてください。',
      '処方・検査の指示・記録を、医師として確定できるようになります。', '2027/01/02 08:40')
    hasNot(box, '上の一郎', '対象はあなたです。')
    press(box, '承認する')
    await focusOnDone('架空 一郎（ck-ichiro）', '承認しました')
    await noDialog()
    expect(writes(server).map((c) => [c.method, c.path])).toEqual([['POST', approvePath(mine)]])
    expect(server.people.find((p) => p.userId === 'ck-ichiro')!.roles).toEqual(['physician', 'clerk'])
    expect(server.people.find((p) => p.userId === 'dr-ichiro')!.roles).toEqual(['physician'])
    await waitFor(() => expect(rowsWith('ck-ichiro')).toHaveLength(0))
  })

  it('窓を開いたまま一覧が入れ替わり、別の申請が先頭に来ても、開いたときの申請へ送る', async () => {
    const mine = doctor({ requestedAt: jst('08:30') })
    const server = serve(staffOfClinic(), [mine, change('roles', 'nt-sakae', 'mamoru', { baseRoles: ['dietitian'], requestedRoles: ['clerk'] })])
    await openChanges()
    const held = holder()
    await pick('dr-arata')
    once(server, 'GET', /staff-changes/, held.hold)
    press(band(), open)
    server.changes.unshift(change('roles', 'ck-ichiro', 'mamoru', { baseRoles: ['clerk'], requestedRoles: ['nurse'], requestedAt: jst('08:10') }))
    await settle()
    if (held.pending.length > 0) await held.deliver(server.answer)
    const box = await dialog()
    has(box, '架空 新太', 'dr-arata')
    press(box, '承認する')
    await focusOnDone('架空 新太（dr-arata）', '承認しました')
    expect(writes(server).map((c) => c.path)).toEqual([approvePath(mine)])
  })

  it('対象が自分なら「対象はあなたです。」。Enter で窓が開き、窓の中では Enter だけで承認しない', async () => {
    const server = serve(staffOfClinic(), [change('roles', 'kanriko', 'mamoru', { baseRoles: ['admin'], requestedRoles: ['physician', 'admin'] })])
    await openChanges()
    await pick('kanriko')
    fireEvent.keyDown(rowsWith('kanriko')[0]!, { key: 'Enter' })
    const box = await dialog()
    has(box, '対象はあなたです。', '架空 管理子')
    fireEvent.keyDown(document.activeElement!, { key: 'Enter' })
    await settle()
    expect(writes(server)).toEqual([])
  })

  it('二重に押しても送るのは1回。待つ間は「承認しました」と書かない', async () => {
    const c = doctor()
    const server = serve(staffOfClinic(), [c])
    await openChanges()
    const box = await openApproval('dr-arata')
    const held = holder()
    once(server, 'POST', /approve$/, held.hold)
    const button = run(box, '承認する')
    fireEvent.click(button)
    fireEvent.click(button)
    await settle()
    expect(writes(server)).toHaveLength(1)
    expect(doneNotices()).toEqual([])
    await held.deliver(server.answer)
    await focusOnDone('承認しました')
  })
})

describe('#84 SM-V5：承認できない理由が4つの状態で正しい文になり、ボタンが押せない', () => {
  const again = '必要なら、もう一度申請を出してください。'
  const cases: [string, Change, string, boolean, boolean][] = [
    ['own_request', doctor({ requester: 'kanriko' }), '自分が出した申請です。別の管理者（架空 守）が承認します。', false, true],
    ['expired', doctor({ requestedAt: jst('08:00', '2026-12-10'), expiresAt: jst('08:00', '2026-12-17') }), `承認できません：期限（2026/12/17 08:00）を過ぎました。${again}`, false, false],
    ['stale', doctor({ spoiled: 'stale' }), `承認できません：申請した後に、対象の職員の職種か利用が変わりました。今の内容を確かめて、${again}`, true, false],
    ['requester_changed', doctor({ spoiled: 'requester_changed' }), `承認できません：申請した後に、申請した人（架空 守）の職種・利用・パスワードなどが変わりました。${again}`, true, false],
  ]
  it.each(cases)('%s', async (state, c, text, canReject, canWithdraw) => {
    const server = serve(staffOfClinic(), [c])
    await openChanges()
    if (state !== 'own_request') fireEvent.click(filterButton('承認できない'))
    await pick('dr-arata')
    has(band(), text)
    const approval = within(band()).queryByRole<HTMLButtonElement>('button', { name: open })
    // 自分の申請では、右は［取り下げる］だけ（20.7）。ほかの3つでは、押せない形で残す。
    if (state !== 'own_request') expect(approval).not.toBeNull()
    if (approval !== null) {
      expect(isDisabled(approval)).toBe(true)
      fireEvent.click(approval)
    }
    const reject = within(band()).queryByRole('button', { name: '却下する' })
    const withdraw = within(band()).queryByRole('button', { name: '取り下げる' })
    expect(reject !== null && !isDisabled(reject)).toBe(canReject)
    expect(withdraw !== null && !isDisabled(withdraw)).toBe(canWithdraw)
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('兼務・権限の設定の stale は「対象の設定が変わりました」。自分の期限切れの申請では［取り下げる］も押せない', async () => {
    serve(staffOfClinic(), [change('self_approval', null, 'mamoru', { spoiled: 'stale' }), doctor({ requester: 'kanriko', requestedAt: jst('08:00', '2026-12-10'), expiresAt: jst('08:00', '2026-12-17') })])
    await openChanges()
    fireEvent.click(filterButton('承認できない'))
    await pick('申請と承認を同じ人が行えるようにする')
    has(band(), '医療機関の決まり', '対象の設定が変わりました')
    expect(within(band()).queryByRole('button', { name: '職員を開く' })).toBeNull()
    await pick('dr-arata')
    const withdraw = within(band()).queryByRole('button', { name: '取り下げる' })
    expect(withdraw !== null && isDisabled(withdraw)).toBe(true)
  })

  it('同じ人が行える決まりで、守る変更でない自分の申請：［取り下げる］と［内容を確かめて承認する］の両方が押せる', async () => {
    const c = change('roles', 'nt-sakae', 'kanriko', { baseRoles: ['dietitian'], requestedRoles: ['dietitian', 'clerk'] })
    const server = serve(staffOfClinic(), [c], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openChanges()
    has(main(), '申請と承認：同じ人が行える')
    await pick('nt-sakae')
    expect(isDisabled(bandButton('取り下げる'))).toBe(false)
    press(band(), open)
    press(await dialog(), '承認する')
    await focusOnDone('架空 栄（nt-sakae）', '承認しました')
    expect(writes(server).map((x) => x.path)).toEqual([approvePath(c)])
  })
})

describe('#84 SM-V17：5つの種類のどれでも「承認すると何が起きるか」が出る。知らない設定では承認できない', () => {
  const onlyYou = '管理者1人だけで、次のことができるようになります：ほかの職員に医師などの職種を付ける・外す／管理者でない無効の職員を戻す／職種に許す操作を変える。管理者の職種の付け外し、自分に医師を付けること、管理者を無効にする・戻すことは、ほかに管理者がいる間は、別の管理者の承認が要るままです。管理者が2人以上いるなら、ふつうは要りません。'

  it('無効にする：起きること・本人にしかできないことを出し、チェックがないと押せない', async () => {
    const c = change('disable', 'dr-kan', 'mamoru', { baseRoles: ['physician', 'admin'], baseUsage: 'active', reason: '退職' })
    const server = serve([...staffOfClinic(), person('dr-kan', '架空 兼子', ['physician', 'admin'])], [c])
    await openChanges()
    const box = await openApproval('dr-kan')
    has(box, '架空 兼子', 'dr-kan', '承認すると、すぐに無効になり、ログインできなくなります。戻すには、もう一度申請と承認が要ります。', '次のことは、本人にしかできません。',
      '書きかけの記録・処方・検査の指示・栄養指導の依頼の、確定と破棄（残ると、その受付を閉じられません。処方と指示は、ほかの医師の記録の確定も止めます）', '退職')
    expect(isDisabled(run(box, '承認する'))).toBe(true)
    fireEvent.click(within(box).getByRole('checkbox', { name: /残っていないことを確かめた/ }))
    press(box, '承認する')
    await focusOnDone('架空 兼子（dr-kan）', '承認しました')
    expect(server.people.find((p) => p.userId === 'dr-kan')!.usage).toBe('disabled')
  })

  it('無効から戻す：前の職種・注意・チェック', async () => {
    const server = serve(staffOfClinic(), [change('reactivate', 'dr-saburo', 'mamoru', { baseRoles: ['physician'], baseUsage: 'disabled' })])
    await openChanges()
    const box = await openApproval('dr-saburo')
    has(box, '承認すると、すぐに有効に戻ります。前の職種（医師）のまま使えます。', '本人がまた働くときだけ戻してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。')
    expect(isDisabled(run(box, '承認する'))).toBe(true)
    fireEvent.click(run(box, '承認する'))
    await settle()
    expect(writes(server)).toEqual([])
    fireEvent.click(within(box).getByRole('checkbox', { name: '本人がまた働くことを確かめた' }))
    press(box, '承認する')
    await focusOnDone('架空 三郎（dr-saburo）', '承認しました')
  })

  it('申請と承認を同じ人が行えるようにする：対象は「医療機関の決まり」。できるようになることを全部書く', async () => {
    const server = serve(staffOfClinic(), [change('self_approval', null, 'mamoru', { reason: '管理者が1人になる' })])
    await openChanges()
    const box = await openApproval('申請と承認を同じ人が行えるようにする')
    has(box, '医療機関の決まり', '承認すると、すぐに、申請と承認を同じ人が行えるようになります。「別の人が行う」に戻すのは、管理者1人でできます。', onlyYou, '管理者が1人になる', '架空 守')
    press(box, '承認する')
    await focusOnDone('承認しました')
    expect(server.policy.selfApproval).toBe(true)
    await seen('今は、申請と承認を同じ人が行えます。', main)
  })

  const setting = (settingKey: string, before: unknown, after: unknown) => change('permission_setting', null, 'mamoru', { settingKey, before, after, reason: '架空の設定の理由' })
  it('権限の設定（代行入力（処方）を看護師に広げる）：できる職種の今と後・変わるところ・正式な指示にならないこと', async () => {
    const server = serve(staffOfClinic(), [setting('staff.delegated_entry.prescription', ['clerk'], ['clerk', 'nurse'])])
    await openChanges()
    const box = await openApproval('権限の設定')
    has(box, '医療機関の決まり', '代行入力（処方）', '承認すると、すぐに、「', '」をできる職種が変わります。', 'できるようになる：看護師', '医師が確定するまでは、正式な記録・指示になりません。')
    hasNot(box, 'できなくなる：', 'staff.delegated_entry', 'nurse')
    press(box, '承認する')
    await focusOnDone('承認しました')
    expect(writes(server)).toHaveLength(1)
  })

  it('権限の設定で外れる職種があれば「できなくなる：」。代行入力でなければ、正式な指示の文を出さない', async () => {
    serve(staffOfClinic(), [setting('staff.prescription_print_roles', ['clerk'], [])])
    await openChanges()
    const box = await openApproval('権限の設定')
    has(box, '処方箋の印刷', 'できなくなる：医事職員')
    hasNot(box, '医師が確定するまでは')
  })

  it.each<[string, Change, string[], string]>([
    ['まだ一度も変えていない設定を広げる（前が null）', setting('staff.delegated_entry.prescription', null, ['nurse']), ['代行入力（処方）', 'できるようになる：看護師'], 'できなくなる：'],
    ['広げた設定を元に戻す（後が null）', setting('staff.delegated_entry.prescription', ['nurse'], null), ['代行入力（処方）', 'できなくなる：看護師'], 'できるようになる：'],
  ])('権限の設定の値がサーバーの既定（null）でも、知らない設定と扱わず、変わるところを出して承認できる：%s', async (_, c, texts, not) => {
    const server = serve(staffOfClinic(), [c])
    await openChanges()
    const box = await openApproval('権限の設定')
    has(box, ...texts)
    hasNot(box, not, '不明な設定', 'null')
    press(box, '承認する')
    await focusOnDone('承認しました')
    expect(writes(server)).toHaveLength(1)
  })

  it.each<[string, Change]>([
    ['対応表にない設定', setting('staff.mada_nai', ['clerk'], ['nurse'])],
    ['知らない職種の入った値', setting('staff.prescription_print_roles', ['clerk'], ['clerk', 'pharmacist'])],
  ])('%s：理由を出して承認を押せない形にする。却下はできる', async (_, c) => {
    const server = serve(staffOfClinic(), [c])
    await openChanges()
    await pick('権限の設定')
    const approval = bandButton(open)
    if (!isDisabled(approval)) press(band(), open)
    await seen(`不明な設定（${c.settingKey}）です。何ができるようになるかを出せないので、この画面では承認できません。ZERO を動かしている運用者に伝えてください。`)
    const box = screen.queryByRole('dialog')
    if (box !== null) {
      expect(isDisabled(run(box, '承認する'))).toBe(true)
      fireEvent.click(run(box, '承認する'))
      press(box, 'やめる')
      await noDialog()
    }
    expect(writes(server)).toEqual([])
    press(band(), '却下する')
    writeReason(await dialog(), '中身が分からない')
    press(await dialog(), '却下する')
    await focusOnDone('却下しました')
  })
})

describe('#84 SM-V19：承認を押した後の 409 で「承認していません」と理由が出る', () => {
  const again = '必要なら、もう一度申請を出してください。'
  const cases: [string, Change, (server: Server, c: Change) => void | Promise<unknown>, string][] = [
    ['requester_changed（申請した人が変わった）', doctor(), (_, c) => void (c.spoiled = 'requester_changed'), `承認できません：申請した後に、申請した人（架空 守）の職種・利用・パスワードなどが変わりました。${again}`],
    ['stale', doctor(), (_, c) => void (c.spoiled = 'stale'), `承認できません：申請した後に、対象の職員の職種か利用が変わりました。今の内容を確かめて、${again}`],
    ['expired', doctor({ expiresAt: jst('08:55') }), (server) => void (server.now = jst('08:56')), `承認できません：期限（2026/12/26 08:55）を過ぎました。${again}`],
    ['needs-another-admin（決まりが戻された）', doctor({ requester: 'kanriko' }), (server) => as(server, 'mamoru', 'PUT', '/api/admin/approval-policy', { selfApproval: false, reason: '戻す', revision: 1 }), '自分が出した申請です。別の管理者（架空 守）が承認します。'],
  ]
  it.each(cases)('%s：窓を閉じて読み直し、フォーカスはその文。職種は変わらず、もう一度押すよう書かない', async (_, c, spoil, text) => {
    const server = serve(staffOfClinic(), [c], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openChanges()
    const box = await openApproval('dr-arata')
    await spoil(server, c)
    press(box, '承認する')
    await focusOnNotice('承認していません。')
    await noDialog()
    has(main(), text)
    hasNot(main(), 'もう一度［内容を確かめて承認する］', 'もう一度［承認する］', '承認しました')
    expect(doneNotices()).toEqual([])
    expect(server.people.find((p) => p.userId === 'dr-arata')!.roles).toEqual([])
  })

  it.each([
    ['approve', 'この申請は、架空 守が先に承認しました（09:00）。', {}],
    ['reject', 'この申請は、架空 守が先に却下しました（09:00）。', { reason: '免許を確かめられない' }],
  ])('already-decided（別の管理者が先に %s）：だれがいつ決めたかを出し、自分が承認したとは書かない', async (action, text, body) => {
    const c = doctor({ requester: 'kanriko' })
    const server = serve(staffOfClinic(), [c], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openChanges()
    const box = await openApproval('dr-arata')
    server.now = jst('09:00')
    expect(await as(server, 'mamoru', 'POST', `/api/admin/staff-changes/${c.id}/${action}`, body)).toBe(200)
    press(box, '承認する')
    await seen(text)
    expect(doneNotices()).toEqual([])
    await waitFor(() => expect(textOf(navItem(/^申請（/))).toBe('申請（承認待ち0件）'))
  })
})

describe('#84 承認の結果が分からない（20.12）', () => {
  it('サーバーでは済んでいた：申請を読み直し、決まった中身と決めた人を出す', async () => {
    const server = serve(staffOfClinic(), [doctor()])
    await openChanges()
    const box = await openApproval('dr-arata')
    once(server, 'POST', /approve$/, processedOnly(server))
    press(box, '承認する')
    await waitFor(() => expect(textOf(document.activeElement)).toContain('架空管理子'))
    hasNot(document.body, '承認していません', 'まだ決まっていません')
    expect(writes(server)).toHaveLength(1)
  })

  it('届いていなかった：「まだ決まっていません。」と、もう一度押すよう書く。もう一度押せば承認できる', async () => {
    const c = doctor()
    const server = serve(staffOfClinic(), [c])
    await openChanges()
    const box = await openApproval('dr-arata')
    once(server, 'POST', /approve$/, offline)
    press(box, '承認する')
    await seen('まだ決まっていません。')
    expect(doneNotices()).toEqual([])
    if (screen.queryByRole('dialog') === null) await openApproval('dr-arata')
    press(await dialog(), '承認する')
    await focusOnDone('架空 新太（dr-arata）', '承認しました')
    expect(writes(server).map((x) => x.path)).toEqual([approvePath(c), approvePath(c)])
  })

  it('403：セッションを問い直し（onForbidden）、「承認しました」と書かない', async () => {
    const server = serve(staffOfClinic(), [doctor()])
    await openChanges()
    const box = await openApproval('dr-arata')
    once(server, 'POST', /approve$/, () => problem(403, 'forbidden'))
    press(box, '承認する')
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalledTimes(1))
    hasNot(document.body, '承認しました')
  })
})

describe('#84 却下と取り下げ（20.7）', () => {
  it('却下：同じ枠と中身・理由が必須。送った後、対象の職種は変わらない', async () => {
    const c = doctor()
    const server = serve(staffOfClinic(), [c])
    await openChanges()
    await pick('dr-arata')
    press(band(), '却下する')
    const box = await dialog()
    has(box, '架空 新太', 'dr-arata', '付く：医師', '架空 守', '申請した人が読みます。')
    expect(isDisabled(run(box, '却下する'))).toBe(true)
    writeReason(box, '免許を確かめられない')
    press(box, '却下する')
    await focusOnDone('架空 新太（dr-arata）', '却下しました')
    expect(sent(server)).toEqual([['POST', `/api/admin/staff-changes/${c.id}/reject`, { reason: '免許を確かめられない' }]])
    expect(server.people.find((p) => p.userId === 'dr-arata')!.roles).toEqual([])
  })

  it('取り下げ：「職種・利用は変わりません」と書き、自分の申請へだけ送る', async () => {
    const c = doctor({ requester: 'kanriko' })
    const server = serve(staffOfClinic(), [c, change('roles', 'nt-sakae', 'mamoru', { baseRoles: ['dietitian'], requestedRoles: ['clerk'] })])
    await openChanges()
    await pick('dr-arata')
    press(band(), '取り下げる')
    const box = await dialog()
    has(box, '架空 新太', 'dr-arata', '申請を取り下げます。職種・利用は変わりません。')
    press(box, '取り下げる')
    await focusOnDone('架空 新太（dr-arata）', '取り下げました')
    expect(writes(server).map((x) => x.path)).toEqual([`/api/admin/staff-changes/${c.id}/withdraw`])
    await waitFor(() => expect(rowsWith('dr-arata')).toHaveLength(0))
    expect(rowsWith('nt-sakae')).toHaveLength(1)
  })

  it('却下の応答が失敗：理由を残し、「却下しました」と書かない', async () => {
    const server = serve(staffOfClinic(), [doctor()])
    await openChanges()
    await pick('dr-arata')
    press(band(), '却下する')
    writeReason(await dialog(), '残る理由')
    once(server, 'POST', /reject$/, () => reply({}, 503))
    press(await dialog(), '却下する')
    await seen('まだ決まっていません。')
    expect(doneNotices()).toEqual([])
    const kept = screen.queryByRole('dialog')
    if (kept !== null) expect(reasonBox(kept).value).toBe('残る理由')
  })
})

describe('#84 ［この決まりを変える］（20.7）と、承認できる人がいない申請（SM-V18 の SM4 の側）', () => {
  const change_ = 'この決まりを変える'
  const alone = () => staffOfClinic().filter((p) => p.userId !== 'mamoru')

  it('別の人 → 同じ人：申請になり、できるようになることの全部を出す。202 の後も「別の人が行う」のまま', async () => {
    const server = serve()
    await openChanges()
    press(main(), change_)
    const box = await dialog()
    has(box, '申請を出します。別の管理者（架空 守）が承認するまで変わりません。', '管理者1人だけで、次のことができるようになります', 'ほかの職員に医師などの職種を付ける・外す', '管理者が2人以上いるなら、ふつうは要りません。')
    writeReason(box, '管理者が1人になる')
    press(box, '申請を出す')
    await seen('まだ変わっていません。')
    expect(doneNotices()).toEqual([])
    has(main(), '申請と承認：別の人が行う')
    expect(sent(server)).toEqual([['PUT', '/api/admin/approval-policy', { selfApproval: true, reason: '管理者が1人になる', revision: 0 }]])
  })

  it('同じ人 → 別の人：すぐに変わり、常の注意が消える', async () => {
    const server = serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 4, lastChange: null } })
    await openChanges()
    press(main(), change_)
    const box = await dialog()
    has(box, 'すぐに変わります。')
    hasNot(box, '申請を出します。')
    writeReason(box, '管理者が2人になった')
    press(box, '別の人が行うに変える')
    await waitFor(() => has(main(), '申請と承認：別の人が行う'))
    expect(doneNotices()).toHaveLength(1)
    hasNot(main(), '今は、申請と承認を同じ人が行えます。')
    expect(sent(server)).toEqual([['PUT', '/api/admin/approval-policy', { selfApproval: false, reason: '管理者が2人になった', revision: 4 }]])
  })

  it('ほかに管理者がいない：窓に、運用者への頼み方と「運用者が変えれば、この申請は要りません。」を出す', async () => {
    serve(alone())
    await openChanges()
    press(main(), change_)
    const box = await dialog()
    await waitFor(() => has(box, '承認できる管理者がいません。', 'ZERO を動かしている運用者に「管理者が1人なので、申請と承認を同じ人が行えるようにしてほしい」と伝えてください。運用者が変えれば、この申請は要りません。'))
    hasNot(box, 'その後、この申請を自分で承認できます。')
  })

  const only = doctor({ requester: 'kanriko' })
  const stopped = suspended('mamoru', '架空 守', ['admin'], '端末をなくした', kanriko)
  it.each<[string, Person[], Change, string, string]>([
    ['ほかに管理者がいない', alone(), only, 'その後、この申請を自分で承認できます。', '停止を解除'],
    ['ほかの管理者が停止中', [...alone(), stopped], only, '承認のためだけに、停止を解除しないでください。', '同じ人が行えるようにしてほしい'],
    ['対象が停止中の管理者', [...alone(), stopped], change('disable', 'mamoru', 'kanriko', { baseRoles: ['admin'], baseUsage: 'suspended' }), '停止を解除しないでください。無効にするには、ZERO を動かしている運用者に「架空 守（mamoru）を無効にしてほしい」と伝えてください。', '停止を解除すると承認できます'],
  ])('自分の申請を選んだ帯（%s）：その場合の文だけが出る', async (_, people, c, text, not) => {
    serve(people, [{ ...c }])
    await openChanges()
    await pick('架空 管理子')
    await waitFor(() => has(band(), '承認できる管理者がいません。', text))
    hasNot(band(), not, '別の管理者（）')
  })

  it('決まりを、窓を開いた後に別の画面で変えていた（409 revision-mismatch）：変えたと書かず、今の決まりを出す', async () => {
    const server = serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 4, lastChange: null } })
    await openChanges()
    press(main(), change_)
    writeReason(await dialog(), '戻す')
    expect(await as(server, 'mamoru', 'PUT', '/api/admin/approval-policy', { selfApproval: false, reason: '先に戻す', revision: 4 })).toBe(200)
    press(await dialog(), '別の人が行うに変える')
    await seen('先に変更しました')
    expect(doneNotices()).toEqual([])
    await waitFor(() => has(main(), '申請と承認：別の人が行う'))
  })
})
