// #84 実装G3 の実装前の受入テスト（qa）。安全設定の確かめ（SM6）：入口、チェックと記録、その結果、読み直し。
// 設計は docs/specs/staff-administration.md 11.2・20.2・20.11・20.12・20.14（SM-V11）と、#84 の【画面の設計】実装G3 のコメント（「設計○節」は、そのコメントの節）。
// 文と値の書き方は securityReviewText.acceptance.test.tsx、大きさ・本物のサーバーは web/e2e/staff-security-review.e2e.ts、
// だれに何を返すか（403・別の医療機関）は tests/Zero.Api.Tests/Access/Issue84SecurityReviewTests.cs。部品と偽のサーバーは securityReviewKit.test.tsx。
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  applied, boxes, boxOf, changeBehind, changedSetting, checkAll, confirmButton, confirmPath, diffPath, group, hanakoPromoted, has, hasGroup, hasNot, idleLonger, lockoutTampered, main, noticeTexts, openReview, policyValue, posted,
  pressConfirm, pressReload, reads, reload, rowIn, rowsOf, saburoLeft, says, serveReview, shownGroups, title, type Difference, type GroupName, type ReviewServer,
} from './securityReviewKit.test'
import {
  adminPermissions, focusOnNotice, go, holder, isDisabled, jst, kanriko, mamoru, mulberry32, navItem, navItems, offline, once, problem, processedOnly, reply, sessionOf, settle, show, spies, squeeze, textOf,
} from './staffKit.test'

const failed = (status = 503) => reply({ title: 'サーバーの題名は画面に出さない', status }, status)
const done = '安全設定を確かめたと記録しました（08:53）。'
const changedMark = '読んだ後に変わった'
const conflict = '読んだ後に、設定か職員が変わりました。まだ記録していません。変わったところを見て、もう一度チェックを入れてください。'
const cannotLoad = '安全設定を読み込めませんでした。［読み直す］を押してください。'
const notDone = () => expect(noticeTexts('完了')).toEqual([])
const focusOnTitle = () => waitFor(() => expect(textOf(document.activeElement)).toContain(squeeze(title)))
const cannotConfirm = (server: ReviewServer) => {
  const before = posted(server).length
  expect(isDisabled(confirmButton())).toBe(true)
  fireEvent.click(confirmButton())
  expect(posted(server)).toHaveLength(before)
}

describe('#84 安全設定の確かめの入口（20.2。認可）', () => {
  it('設定と職員の両方を読める人にだけ、管理の組の最後（［管理者権限の一覧］の次）に出る', async () => {
    serveReview()
    show()
    await waitFor(() => navItem(title))
    const names = navItems().map(textOf)
    expect(names.indexOf(title)).toBe(names.indexOf('管理者権限の一覧') + 1)
  })

  it.each([
    ['settings.read がない', adminPermissions.filter((p) => p !== 'settings.read')],
    ['staff.read がない', adminPermissions.filter((p) => p !== 'staff.read')],
    ['どちらもない（医師）', ['order.confirm']],
  ])('%s：項目を出さず、差の一覧の口も呼ばない', async (_, permissions) => {
    const server = serveReview()
    show(sessionOf('kanriko', '架空 管理子', ['admin'], permissions))
    await settle(80)
    expect(navItems().map(textOf)).not.toContain(title)
    expect(reads(server)).toBe(0)
  })

  it('読みの 403 はセッションを問い直し、差も「ありません」も出さない。401 はログイン画面へ', async () => {
    const server = serveReview()
    once(server, 'GET', diffPath, () => problem(403, 'forbidden'))
    await openReview()
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalled())
    hasNot(main(), '変更の記録がない差はありません', '前回から変わっていないことを見た')
    expect(shownGroups()).toEqual([])
    cleanup()
    const again = serveReview()
    once(again, 'GET', diffPath, () => reply({ title: '', status: 401 }, 401))
    await openReview()
    await waitFor(() => expect(spies.onUnauthorized).toHaveBeenCalled())
  })

  it('記録を送って 403：セッションを問い直し、それでも残れば決まった文。401 はログイン画面へ。どちらも、記録したと書かない', async () => {
    for (const status of [403, 401]) {
      const server = serveReview()
      await openReview()
      checkAll()
      once(server, 'POST', confirmPath, () => (status === 403 ? problem(403, 'forbidden') : reply({ title: '', status }, status)))
      pressConfirm()
      await waitFor(() => expect(status === 403 ? spies.onForbidden : spies.onUnauthorized).toHaveBeenCalled())
      if (status === 403) await waitFor(() => has(main(), 'この操作の権限がありません。必要なら管理者に頼んでください。'))
      notDone()
      expect(server.recorded).toEqual([])
      cleanup()
    }
  })
})

describe('#84 出すもの（20.11。見本 sm-review の状態）', () => {
  it('前回（日時・人）と今の内容の時刻。まとまりは決まった順で、0件のものは出さない。値の良し悪しは書かない。患者の情報は読まない', async () => {
    const server = serveReview()
    await openReview()
    has(main(), '前回：2026/06/01 10:20', '架空 守', '今の内容：2026/12/26 08:53 時点')
    expect(shownGroups()).toEqual(['変更の記録がない差（1件）', '医師の職種を付けた・外した（2件）', 'そのほかの変更（1件）', '変わっていない設定と職員（設定3件、職員2人）'])
    has(group('変更の記録がない差'), 'ZERO の画面を通らずに変わった跡です。ZERO を動かしている運用者に、すぐ伝えてください。確かめたと記録しても、この差は消えません。')
    hasNot(main(), 'サーバーの', 'auth.', 'staff.', 'current_mismatch', '安全でない', '勧め')
    expect(server.calls.filter((c) => /\/patients|\/encounters\/[^/]+/.test(c.path))).toEqual([])
  })

  it('変わっていないものは閉じておき、［一覧を開く］で今の値を出して［一覧を閉じる］で戻す。チェックの対象にしない', async () => {
    serveReview()
    await openReview()
    const name: GroupName = '変わっていない設定と職員'
    hasNot(group(name), 'ロックが続く時間')
    expect(within(group(name)).queryAllByRole('checkbox')).toEqual([])
    fireEvent.click(within(group(name)).getByRole('button', { name: '一覧を開く' }))
    has(rowIn(name, 'ロックが続く時間'), '15分')
    has(rowIn(name, 'kanriko'), '架空 管理子', '管理者（有効）')
    has(rowIn(name, '申請と承認の決まり'), '別の人が行う')
    const texts = rowsOf(name).map(textOf)
    expect(texts.findIndex((t) => t.includes('kanriko')), '設定（申請と承認の決まりを含む）、職員の順').toBeGreaterThan(Math.max(...['ロックが続く時間', '申請と承認の決まり'].map((s) => texts.findIndex((t) => t.includes(s)))))
    fireEvent.click(within(group(name)).getByRole('button', { name: '一覧を閉じる' }))
    hasNot(group(name), 'ロックが続く時間')
  })

  it('同じ人が行える間（self_approval の差がある）だけ、画面の上に注意を出す。兼務を読む口は別に呼ばない', async () => {
    const warning = '今は、申請と承認を同じ人が行えます。管理者が2人以上になったら、［申請］の［この決まりを変える］で「別の人が行う」に戻してください。'
    const server = serveReview({ differences: [policyNow(0)] })
    await openReview()
    has(main(), warning)
    expect(shownGroups()[0]).toBe('申請と承認（1件）')
    expect(server.calls.filter((c) => c.path === '/api/admin/approval-policy')).toEqual([])
    cleanup()
    serveReview()
    await openReview()
    hasNot(main(), warning)
  })
})

describe('#84 SM-V11：全部のまとまりにチェックを入れるまで押せない（記録のない差1件・医師の職種2件・そのほか1件）', () => {
  it('チェックは、変わったまとまりごとに1つ。3つがそろうまで押せず、1つ外せばまた押せない。画面が読んだハッシュだけを1回送る', async () => {
    const server = serveReview()
    await openReview()
    expect(boxes().map((b) => textOf(b.closest('label') ?? b.parentElement))).toEqual(['この1件を見た', 'この2件を見た', 'この1件を見た'])
    for (const name of ['変更の記録がない差', '医師の職種を付けた・外した', 'そのほかの変更'] as const) expect(boxOf(name).checked).toBe(false)
    has(main(), '上の3つのまとまりにチェックを入れると、押せます。')
    cannotConfirm(server)
    fireEvent.click(boxOf('変更の記録がない差'))
    cannotConfirm(server)
    fireEvent.click(boxOf('そのほかの変更'))
    cannotConfirm(server)
    fireEvent.click(boxOf('医師の職種を付けた・外した'))
    expect(isDisabled(confirmButton())).toBe(false)
    fireEvent.click(boxOf('変更の記録がない差'))
    cannotConfirm(server)
    fireEvent.click(boxOf('変更の記録がない差'))
    pressConfirm()
    await says('完了', done)
    expect(posted(server)).toEqual([{ snapshotHash: server.review.hash }])
    expect(server.recorded).toHaveLength(1)
    expect(screen.queryByRole('dialog'), '別の窓は出さない（UI-5-8）').toBeNull()
  })

  it('まとまりが1つなら「上のチェックを入れると、押せます。」。差が1つもなければ「前回から変わっていないことを見た」の1つだけ', async () => {
    serveReview({ differences: [idleLonger()] })
    await openReview()
    expect(boxes()).toHaveLength(1)
    has(main(), '上のチェックを入れると、押せます。')
    cleanup()
    const server = serveReview({ differences: [] })
    await openReview()
    expect(shownGroups().filter((g) => !g.startsWith('変わっていない') && !g.startsWith('変更の記録がない差'))).toEqual([])
    expect(boxes()).toHaveLength(1)
    const box = within(main()).getByRole('checkbox', { name: '前回から変わっていないことを見た' })
    cannotConfirm(server)
    fireEvent.click(box)
    pressConfirm()
    await says('完了', done)
  })

  it('チェックを入れたまま離れるときは、確かめを出さない。戻ったら読み直し、チェックは入っていない', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    await go('管理者権限の一覧', '管理者権限の一覧')
    expect(screen.queryByRole('dialog')).toBeNull()
    const before = reads(server)
    await go(title, title)
    expect(reads(server)).toBeGreaterThan(before)
    expect(boxes().map((b) => b.checked)).toEqual([false, false, false])
    cannotConfirm(server)
  })
})

describe('#84 記録した後（設計6節）', () => {
  it('200：完了の文にフォーカス。差を読み直し、直るまで残る差は残す。この間はチェックを出さず、押せない。［読み直す］の後に、また確かめられる', async () => {
    const server = serveReview()
    server.now = jst('09:32')
    await openReview()
    const before = reads(server)
    checkAll()
    pressConfirm()
    await says('完了', '安全設定を確かめたと記録しました（09:32）。') // サーバーの reviewedAt（端末の時計は 08:53 のまま）
    await focusOnNotice('安全設定を確かめたと記録しました')
    expect(reads(server)).toBe(before + 1)
    await waitFor(() => has(main(), '前回：2026/12/26 09:32', '架空 管理子', '09:32 に記録しました。もう一度確かめるときは［読み直す］を押してください。'))
    expect(hasGroup('変更の記録がない差')).toBe(true)
    expect([hasGroup('医師の職種を付けた・外した'), hasGroup('そのほかの変更')]).toEqual([false, false])
    expect(boxes()).toEqual([])
    cannotConfirm(server)
    pressReload()
    await waitFor(() => expect(boxes()).toHaveLength(1))
    checkAll()
    pressConfirm()
    await waitFor(() => expect(server.recorded).toHaveLength(2))
  })

  it('記録はできたが、続く読み直しができない：完了の文は残し、記録した後の内容を読めなかったことを足す。押せない', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'GET', diffPath, () => failed())
    pressConfirm()
    await waitFor(() => has(main(), '記録した後の内容を読み込めませんでした。［読み直す］を押してください。'))
    expect(noticeTexts('完了').some((t) => t.startsWith(squeeze(done)))).toBe(true)
    cannotConfirm(server)
    expect(server.recorded).toHaveLength(1)
  })

  it('応答の前に2回押しても1回だけ送る。送っている間は「記録しています…」で、チェックと［読み直す］も止め、「記録しました」と書かない', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    const held = holder()
    once(server, 'POST', confirmPath, held.hold)
    pressConfirm()
    fireEvent.click(confirmButton())
    await settle()
    expect(textOf(confirmButton())).toBe('記録しています…')
    expect(isDisabled(reload())).toBe(true)
    for (const box of boxes()) expect(isDisabled(box)).toBe(true)
    notDone()
    await held.deliver(server.answer)
    await says('完了', done)
    expect(posted(server)).toHaveLength(1)
  })

  it.each([100, 200])('2度押し（%dms の間隔。応答と読み直しが先に返る）でも、2つ目の記録ができない', async (gap) => {
    const server = serveReview()
    await openReview()
    checkAll()
    pressConfirm()
    await settle(gap)
    fireEvent.click(confirmButton())
    await settle()
    expect(posted(server)).toHaveLength(1)
    expect(server.recorded).toHaveLength(1)
  })

  it('応答を待つ間に別の所へ移ったら、フォーカスを奪わない。画面が消えたら（ロックなど）、その後は何も送らない', async () => {
    let server = serveReview()
    await openReview()
    checkAll()
    let held = holder()
    once(server, 'POST', confirmPath, held.hold)
    pressConfirm()
    navItem('管理者権限の一覧').focus()
    const elsewhere = document.activeElement
    await held.deliver(server.answer)
    await says('完了', done)
    expect(document.activeElement).toBe(elsewhere)
    cleanup()

    server = serveReview()
    await openReview()
    checkAll()
    held = holder()
    once(server, 'POST', confirmPath, held.hold)
    pressConfirm()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const calls = server.calls.length
    await held.deliver(server.answer)
    await settle(80)
    expect(server.calls.length, '画面が消えた後に、前の人の操作の続きを送った').toBe(calls)
  })
})

describe('#84 SM-V11（後半）：読んだ後に別の管理者が変えていたら、記録しない（409 snapshot-changed）', () => {
  it('差を読み直してチェックを全部外し、「まだ記録していません」。変わった行にだけ印。見直してからの記録は、新しいハッシュで送る', async () => {
    const server = serveReview()
    await openReview()
    const old = server.review.hash
    checkAll()
    changeBehind(server, (d) => [...d.slice(0, 1), hanakoPromoted(), ...d.slice(1)])
    pressConfirm()
    await says('注意', conflict)
    await focusOnNotice('まだ記録していません')
    notDone()
    expect(server.recorded).toEqual([])
    expect(shownGroups()).toContain('医師の職種を付けた・外した（3件）')
    expect(boxes().map((b) => b.checked), '変わっていないまとまりのチェックも外す').toEqual([false, false, false])
    has(rowIn('医師の職種を付けた・外した', 'ns-hanako'), changedMark)
    for (const row of [rowIn('医師の職種を付けた・外した', 'dr-arata'), rowIn('医師の職種を付けた・外した', 'dr-saburo'), ...rowsOf('変更の記録がない差'), ...rowsOf('そのほかの変更')]) hasNot(row, changedMark)
    cannotConfirm(server)
    checkAll()
    pressConfirm()
    await says('完了', done)
    expect(posted(server)).toEqual([{ snapshotHash: old }, { snapshotHash: server.review.hash }])
    hasNot(main(), changedMark, 'まだ記録していません')
  })

  it('前からある行の、変えた人・理由だけが増えたときも、その行に印が付く', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    changeBehind(server, (d) => d.map((x) => (x.settingKey === 'auth.idle_lock_after' ? { ...x, changes: [...x.changes, applied(mamoru, null, jst('08:51'), '同じ値で保存し直した')] } : x)))
    pressConfirm()
    await says('注意', conflict)
    has(rowIn('そのほかの変更', '操作がないときに'), changedMark, '同じ値で保存し直した')
    hasNot(rowIn('医師の職種を付けた・外した', 'dr-arata'), changedMark)
  })

  it('印の付く行が1つもなければ、「変わったところを見て」でなく「全部を見て」と頼む', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    changeBehind(server, (d) => d)
    pressConfirm()
    await says('注意', conflict.replace('変わったところを見て', '全部を見て'))
    hasNot(main(), changedMark, '変わったところを見て')
    expect(boxes().every((b) => !b.checked)).toBe(true)
  })

  it('409 の後に読み直せない：記録していないことと、読めないことの両方。前に読んだ内容を残さず、押せない', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    changeBehind(server, (d) => [...d, hanakoPromoted()])
    once(server, 'GET', diffPath, () => failed())
    pressConfirm()
    await says('エラー', '読んだ後に、設定か職員が変わりました。まだ記録していません。今の内容を読み込めませんでした。［読み直す］を押してください。')
    hasNot(main(), 'dr-arata')
    cannotConfirm(server)
    pressReload()
    await waitFor(() => expect(shownGroups()).toContain('医師の職種を付けた・外した（3件）'))
    expect(boxes().every((b) => !b.checked)).toBe(true)
  })
})

describe('#84 記録の結果が分からない（設計6節）：記録できたとも、できていないとも言い切らない', () => {
  const lost = [['応答がない', offline], ['5xx', () => failed(500)]] as const
  const mine = '安全設定は、08:53 にあなたが確かめたと記録されています。'
  const cannotTell = '確かめたと記録できたか、確かめられませんでした。［読み直す］を押して確かめてください。'

  it.each(lost)('%s が、記録は残っていた：読み直して、記録された時刻を「お知らせ」で言う', async (_, answer) => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, async (call) => {
      await server.answer(call)
      return answer()
    })
    pressConfirm()
    await says('お知らせ', mine)
    await focusOnNotice('あなたが確かめたと記録されています')
    notDone()
    expect(posted(server), '確かめるために、もう一度送らない').toHaveLength(1)
  })

  it.each(lost)('%s で、記録されていなかった（前回の記録も自分のもの）：「まだ記録されていません」。チェックは外れ、見直せば記録できる', async (_, answer) => {
    const server = serveReview({ previous: { reviewedAt: jst('08:10'), reviewedBy: kanriko } })
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, () => answer())
    pressConfirm()
    await says('注意', '確かめたと記録できたか、確かめられませんでした。読み直したところ、まだ記録されていません。もう一度見て、チェックを入れてください。')
    notDone()
    cannotConfirm(server)
    checkAll()
    pressConfirm()
    await says('完了', done)
    expect(server.recorded).toHaveLength(1)
  })

  it('応答がなく、読み直すと別の人の記録になっていた：自分の記録が残ったかは分からない、と言う', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, () => {
      server.review = { ...server.review, previous: { reviewedAt: jst('09:33'), reviewedBy: mamoru } }
      return offline()
    })
    pressConfirm()
    await says('注意', 'あなたの記録が残ったか、確かめられませんでした。最後の記録は、架空 守（mamoru）の 09:33 です。自分も記録するなら、もう一度見て、チェックを入れてください。')
    notDone()
    cannotConfirm(server)
  })

  it('読み直しもできない：「まだ記録していません」と言い切らず、押せない。［読み直す］で読めたら、記録されていたことを言う', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, processedOnly(server))
    once(server, 'GET', diffPath, () => offline())
    pressConfirm()
    await says('エラー', cannotTell)
    hasNot(main(), '記録していません', '記録されていません', 'dr-arata')
    notDone()
    cannotConfirm(server)
    pressReload()
    await says('お知らせ', mine)
    hasNot(main(), cannotTell)
    expect(posted(server)).toHaveLength(1)
  })

  it('400 など、ほかの断り：「記録できませんでした」と、読み直すこと。読み直して見直せば記録できる', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'POST', confirmPath, () => reply({ title: 'One or more validation errors occurred.', status: 400, errors: {} }, 400))
    pressConfirm()
    await says('エラー', '記録できませんでした。［読み直す］を押して、もう一度確かめてください。')
    notDone()
    pressReload()
    await waitFor(() => expect(boxes()).toHaveLength(3))
    checkAll()
    pressConfirm()
    await says('完了', done)
  })
})

describe('#84 読む・読み直す（設計6節）', () => {
  it('読み込み中は「安全設定と職員を読み込んでいます…」で、「差はありません」と書かず、押せない', async () => {
    const server = serveReview()
    const held = holder()
    once(server, 'GET', diffPath, held.hold)
    await openReview()
    has(main(), '安全設定と職員を読み込んでいます…')
    hasNot(main(), '変更の記録がない差はありません')
    expect(boxes()).toEqual([])
    const early = within(main()).queryByRole('button', { name: '確かめたと記録する' })
    if (early !== null) cannotConfirm(server)
    await held.deliver(server.answer)
    hasNot(main(), '読み込んでいます…')
    expect(boxes()).toHaveLength(3)
  })

  it('読めない：前に読めた内容を残さず、押せない。読み直せたら戻る', async () => {
    const server = serveReview()
    await openReview()
    checkAll()
    once(server, 'GET', diffPath, () => failed())
    pressReload()
    await says('エラー', cannotLoad)
    hasNot(main(), 'dr-arata', '変更の記録がない差はありません')
    cannotConfirm(server)
    pressReload()
    await waitFor(() => expect(boxes()).toHaveLength(3))
    hasNot(main(), cannotLoad)
  })

  it('［読み直す］：内容もハッシュも同じでも、チェックを全部外す（記録がない差が増えてもハッシュは変わらない）。フォーカスは画面の見出し', async () => {
    const server = serveReview({ differences: [saburoLeft()] })
    await openReview()
    checkAll()
    pressReload()
    await waitFor(() => expect(boxes().map((b) => b.checked)).toEqual([false]))
    await focusOnTitle()
    checkAll()
    // DB の履歴だけが消された：写しのハッシュは同じまま、差が増える
    server.review.differences = [lockoutTampered(), saburoLeft()]
    pressReload()
    await waitFor(() => expect(hasGroup('変更の記録がない差')).toBe(true))
    expect(boxes().map((b) => b.checked)).toEqual([false, false])
    cannotConfirm(server)
  })

  it('60秒ごとの自動の読み直しはしない（チェックの途中で行が変わらない）', async () => {
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'], now: new Date(jst('08:53')) })
    const server = serveReview()
    show()
    await settle()
    fireEvent.click(navItem(title))
    await settle(80)
    checkAll()
    const before = reads(server)
    expect(before).toBe(1)
    await act(async () => {
      vi.advanceTimersByTime(5 * 60_000)
    })
    await settle()
    expect(reads(server)).toBe(before)
    expect(boxes().every((b) => b.checked)).toBe(true)
  })

  it('画面を離れて開き直した後に、前の読みが遅れて届いても、今の内容を置き換えない', async () => {
    const server = serveReview({ differences: [idleLonger()] })
    const held = holder()
    once(server, 'GET', diffPath, held.hold)
    await openReview()
    const old = reply({ asOf: jst('08:40'), snapshotHash: 'f'.repeat(64), previous: null, differences: [], unchanged: [] })
    await go('管理者権限の一覧', '管理者権限の一覧')
    await go(title, title)
    await waitFor(() => expect(boxes()).toHaveLength(1))
    checkAll()
    await held.deliver(() => old)
    expect(shownGroups()).toContain('そのほかの変更（1件）')
    hasNot(main(), '08:40')
    pressConfirm()
    await says('完了', done)
    expect(posted(server)).toEqual([{ snapshotHash: server.review.hash }])
  })

  it('［読み直す］を続けて押して読みが重なっても、最後に頼んだ読みの内容だけが残る（前の読みが遅れて届いても戻さない）', async () => {
    const server = serveReview({ differences: [idleLonger()] })
    await openReview()
    const before = { ...server.review }
    const held = holder()
    once(server, 'GET', diffPath, held.hold)
    fireEvent.click(reload())
    changeBehind(server, (d) => [...d, hanakoPromoted()])
    fireEvent.click(reload()) // 読んでいる間は押せない作りなら、読みは1つのまま
    await settle()
    const overlapped = reads(server) === 3
    await held.deliver(overlapped ? () => reply({ asOf: jst('08:40'), snapshotHash: before.hash, previous: before.previous, differences: before.differences, unchanged: before.unchanged }) : server.answer)
    await waitFor(() => expect(shownGroups()).toContain('医師の職種を付けた・外した（1件）'))
    hasNot(main(), '08:40')
    checkAll()
    pressConfirm()
    await says('完了', done)
    expect(posted(server)).toEqual([{ snapshotHash: server.review.hash }])
  })
})

/** 版ごとに理由の違う変更を持つ、確かめた後も残る差（同じ人が行える決まり）。画面が今の版を見せているかを、理由の文で見分ける。 */
const policyNow = (version: number): Difference => ({
  category: 'self_approval', settingKey: null, staff: null, before: policyValue(true), after: policyValue(true), unrecordedReason: null, auditDetail: null, changes: [applied(mamoru, null, jst('08:50'), `理由その${version}。`)],
})
describe('#84 順番を変えても、見ていない変更を「確かめた」と記録しない（design-and-verification.md 3.5。乱数の種は試験の名前）', () => {
  it.each([84, 1184, 2184, 3184])('種 %d：チェックを入れる・外す・読み直す・別の管理者の変更・記録・応答なしを、無作為に60回並べる', async (seed) => {
    const random = mulberry32(seed)
    const server = serveReview({ differences: [policyNow(0), idleLonger()] })
    await openReview()
    const log: string[] = []
    const at = () => `種 ${seed}：${log.join(' → ')}`
    const happened = { change: 0, recorded: 0, conflict: 0, lost: 0 }
    let version = 0
    for (let i = 0; i < 60; i++) {
      const op = (['toggle', 'checkAll', 'checkAll', 'reload', 'change', 'confirm', 'confirm', 'lost'] as const)[Math.floor(random() * 8)]!
      log.push(op)
      if (op === 'toggle') {
        const list = boxes()
        if (list.length > 0) fireEvent.click(list[Math.floor(random() * list.length)]!)
      } else if (op === 'checkAll') checkAll()
      else if (op === 'reload') {
        pressReload()
        await settle()
        expect(boxes().length, at()).toBeGreaterThan(0)
        expect(boxes().some((b) => b.checked), `${at()}：読み直したのにチェックが残っている`).toBe(false)
      } else if (op === 'change') {
        version += 1
        happened.change += 1
        const next = version
        changeBehind(server, (d) => [policyNow(next), ...d.filter((x) => x.category !== 'self_approval')])
      } else {
        const usual = server.first
        const ready = !isDisabled(confirmButton())
        const seenNow = textOf(main()).includes(squeeze(`理由その${version}。`))
        expect(ready && !(boxes().length > 0 && boxes().every((b) => b.checked)), `${at()}：チェックがそろわないのに押せる`).toBe(false)
        const before = server.recorded.length
        if (op === 'lost') once(server, 'POST', confirmPath, processedOnly(server))
        fireEvent.click(confirmButton())
        await settle()
        server.first = usual
        expect(server.recorded.length, `${at()}：今の内容を見て、全部にチェックを入れたときだけ、1回記録される`).toBe(before + (ready && seenNow ? 1 : 0))
        if (!ready) continue
        expect(noticeTexts('完了').length, `${at()}：完了と書くのは、記録の応答が届いたときだけ`).toBe(op === 'confirm' && seenNow ? 1 : 0)
        happened[op === 'lost' ? 'lost' : seenNow ? 'recorded' : 'conflict'] += 1
      }
    }
    // 名乗った操作が、1回も起きないまま通らないように
    for (const [name, count] of Object.entries(happened)) expect(count, `${at()}：${name} が1回も起きていない`).toBeGreaterThan(0)
  })
})

describe('#84 決まった順番：見た → 別の管理者が変えた → 記録（409。読み直される）→ 見た → 記録', () => {
  it('会計連携の設定が変わったときも、見る前の内容では記録されない', async () => {
    const server = serveReview({ differences: [idleLonger()] })
    await openReview()
    checkAll()
    changeBehind(server, (d) => [...d, changedSetting('billing_link.terminal_busy_resend_max', 3, 0)])
    pressConfirm()
    await says('注意', conflict)
    expect(server.recorded).toEqual([])
    has(rowIn('そのほかの変更', '自動で送り直す回数'), changedMark)
    checkAll()
    pressConfirm()
    await says('完了', done)
    expect(server.recorded.map((r) => r.hash)).toEqual([server.review.hash])
  })
})
