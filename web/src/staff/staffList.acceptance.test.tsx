// #84 実装G1 の実装前の受入テスト（qa）。職員の一覧（SM1）と左の列。設計は docs/specs/staff-administration.md 20.2・20.4・20.12・20.13。
// 試験の部品（偽のサーバー・画面の操作）は staffKit.test.tsx。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  as, band, bandButton, callsTo, change, dialog, doneNotices, downloads, filterButton, focusOnDone, focusOnNotice, go, holder, isDisabled, jst, listPath, mainText, navItem, navItems, offline, once, openList,
  person, press, problem, reply, rowOf, seen, select, sent, serve, sessionOf, settle, show, shownIds, spies, squeeze, staffOfClinic, suspended, textOf, usagePath, writeReason, writes,
} from './staffKit.test'

const noStaff: readonly (readonly [string, readonly ('physician' | 'nurse' | 'dietitian' | 'clerk')[], readonly string[]])[] = [
  ['医師', ['physician'], ['patients.read', 'encounters.read', 'records.read', 'records.write']],
  ['看護師', ['nurse'], ['patients.read', 'encounters.read', 'records.read']],
  ['管理栄養士', ['dietitian'], ['patients.read', 'encounters.read', 'records.read']],
  ['医事職員', ['clerk'], ['patients.read', 'encounters.read']],
]

describe('#84 左の列（20.2）', () => {
  it('管理者に「職員の管理」「申請（承認待ち N件）」「管理者権限の一覧」がこの順で出て、前からある設定の項目より後ろにある。0件でも件数を出す', async () => {
    const server = serve()
    show()
    await waitFor(() => navItem('申請（承認待ち 0件）'))
    const names = navItems().map(textOf)
    const at = ['職員の管理', '申請（承認待ち0件）', '管理者権限の一覧'].map((n) => names.indexOf(n))
    expect(at.every((i) => i >= 0)).toBe(true)
    expect(at).toEqual(at.toSorted((a, b) => a - b))
    for (const before of ['会計連携の設定', '医療機関の情報の設定', '問診の項目の設定']) expect(names.indexOf(before)).toBeLessThan(at[0]!)
    // 件数は、監査に残りセッションを延ばす一覧の口でなく、件数の口から読む（20.2）。
    expect(callsTo(server, 'GET', /^\/api\/admin\/staff/)).toHaveLength(0)
  })

  it.each(noStaff)('SM-V13（左の列だけ。口の 403 は通し試験）：%sには3つとも出ず、職員の管理の口を呼ばない', async (_, roles, permissions) => {
    const server = serve()
    show(sessionOf('someone', '架空 他', roles, permissions))
    await settle(80)
    expect(navItems().map(textOf).filter((t) => /職員の管理|^申請（|管理者権限/.test(t))).toEqual([])
    expect(server.calls.filter((c) => c.path.startsWith('/api/admin/staff'))).toEqual([])
  })

  it('件数は60秒ごとに読み直し、読めないときは「（件数を読み込めません）」と出す。前の件数を今の件数として残さない', async () => {
    const ticks: (() => void)[] = []
    const real = window.setInterval.bind(window)
    vi.spyOn(window, 'setInterval').mockImplementation(((f: () => void, ms?: number) => {
      if (ms === 60_000) ticks.push(f)
      return real(f, ms)
    }) as unknown as typeof window.setInterval)
    const server = serve(staffOfClinic(), [change('disable', 'dr-saburo', 'mamoru')])
    show()
    await waitFor(() => navItem('申請（承認待ち 1件）'))
    const tick = () => act(async () => ticks.forEach((f) => f()))
    server.changes.push(change('reactivate', 'dr-saburo', 'mamoru'))
    await tick()
    await waitFor(() => navItem('申請（承認待ち 2件）'))
    once(server, 'GET', /^\/api\/auth\/notices\/count$/, offline)
    await tick()
    await waitFor(() => expect(textOf(navItem(/^申請/))).toBe('申請（件数を読み込めません）'))
  })
})

describe('#84 職員の一覧（SM1。20.4）', () => {
  it('既定は「無効を除く」。絞り込みはどれも件数つきで、件数と出る行の数が合う。無効の人は「無効」「すべて」にだけ出る', async () => {
    const server = serve()
    await openList()
    const expected: [string, string[]][] = [
      ['無効を除く', server.people.filter((p) => p.usage !== 'disabled').map((p) => p.userId)], ['準備中・承認待ち', ['dr-arata']], ['利用停止中', ['ns-yasumi']], ['無効', ['dr-saburo']],
      ['すべて', server.people.map((p) => p.userId)],
    ]
    expect(filterButton('無効を除く').getAttribute('aria-pressed')).toBe('true')
    for (const [name, ids] of expected) {
      expect(textOf(filterButton(name)), name).toContain(`（${ids.length}）`)
      fireEvent.click(filterButton(name))
      await waitFor(() => expect(shownIds(server).toSorted(), name).toEqual(ids.toSorted()))
    }
    expect(mainText()).toContain('08:53時点の内容')
  })

  it('「準備中・承認待ち」は、無効から戻す申請が出ている無効の人と、承認待ちの申請がある有効な人も数える', async () => {
    const server = serve(staffOfClinic(), [change('reactivate', 'dr-saburo', 'mamoru'), change('roles', 'nt-sakae', 'mamoru', { baseRoles: ['dietitian'], requestedRoles: ['clerk'] })])
    await openList()
    fireEvent.click(filterButton('準備中・承認待ち'))
    await waitFor(() => expect(shownIds(server).toSorted()).toEqual(['dr-arata', 'dr-saburo', 'nt-sakae']))
  })

  it('並びは、職種の順（複数なら最初の職種）、同じなら利用者ID の順。停止しても行が動かない', async () => {
    const server = serve()
    await openList()
    const order = ['dr-ichiro', 'ns-hanako', 'ns-yasumi', 'nt-sakae', 'ck-ichiro', 'mamoru', 'reception1', 'kanriko', 'dr-arata']
    expect(shownIds(server)).toEqual(order)
    await as(server, 'mamoru', 'POST', usagePath('dr-ichiro'), { status: 'suspended', reason: '確認のため', usageRevision: 0 })
    fireEvent.click(within(screen.getByRole('main')).getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(async () => expect(textOf(await rowOf('dr-ichiro'))).toContain('利用停止中'))
    expect(shownIds(server)).toEqual(order)
  })

  it('行に、利用・氏名と利用者ID・職種・ログイン・印が出る。「画面ロック中」と、失敗の回数による「ロック中」を別の文にする', async () => {
    const people = [
      ...staffOfClinic(),
      person('dr-kigen', '架空 期限', ['physician'], { temporaryUntil: jst('08:00') }),
      person('dr-modoshi', '架空 戻', ['physician'], { credential: 'awaiting_reissue', hasSecondFactor: false }),
    ]
    serve(people, [change('roles', 'nt-sakae', 'mamoru', { baseRoles: ['dietitian'], requestedRoles: ['dietitian', 'clerk'] })])
    await openList()
    const rows: [string, string[]][] = [
      ['kanriko', ['有効', '架空 管理子', '（あなた）', '管理者', 'ログイン中（最後の操作 08:52）']],
      ['dr-ichiro', ['有効', '架空 一郎', '医師', 'ログイン中（最後の操作 08:50）', '最後のログイン：']],
      ['ck-ichiro', ['架空 一郎', '医事職員', '画面ロック中（最後の操作 08:31）']],
      ['ns-hanako', ['架空 花子', '看護師', 'ログインしていない', 'ロック中（09:07 まで）']],
      ['ns-yasumi', ['利用停止中']],
      ['nt-sakae', ['申請：', '承認待ち']],
      ['reception1', ['共用に見える利用者ID']],
      ['dr-arata', ['職種なし', 'まだない', '最初のログインの準備中']],
      ['dr-kigen', ['仮のパスワードの期限切れ']],
      ['dr-modoshi', ['ログインの準備のやり直しが要る']],
    ]
    for (const [userId, texts] of rows) for (const text of texts) expect(textOf(await rowOf(userId)), userId).toContain(squeeze(text))
    expect(textOf(await rowOf('ck-ichiro')).replaceAll('画面ロック中', '')).not.toContain('ロック中')
    expect(textOf(await rowOf('ns-hanako'))).not.toContain('画面ロック中')
    expect(textOf(await rowOf('mamoru'))).not.toContain('あなた')
  })

  it('選んだ行の帯に、その人の氏名・利用者ID・職種・利用が出る。操作は利用の状態で替わり、停止と解除が並ばない', async () => {
    serve()
    await openList()
    const cases: [string, string[], string][] = [
      ['dr-ichiro', ['架空 一郎', 'dr-ichiro', '医師', '有効'], '利用を停止する'],
      ['ck-ichiro', ['架空 一郎', 'ck-ichiro', '医事職員', '有効'], '利用を停止する'],
      ['ns-yasumi', ['架空 休美', 'ns-yasumi', '看護師', '利用停止中'], '停止を解除する'],
      ['dr-saburo', ['架空 三郎', 'dr-saburo', '医師', '無効'], '無効から戻す'],
    ]
    fireEvent.click(filterButton('すべて'))
    for (const [userId, texts, action] of cases) {
      await select(userId)
      await waitFor(() => expect(textOf(band())).toContain(userId))
      for (const text of texts) expect(textOf(band()), userId).toContain(squeeze(text))
      const actions = within(band()).getAllByRole('button').map(textOf).filter((t) => ['利用を停止する', '停止を解除する', '無効から戻す'].includes(t))
      expect(actions, userId).toEqual([action])
      expect(isDisabled(bandButton(action))).toBe(false)
    }
  })

  it('自分の行：［利用を停止する］は押せない形で残り、「自分の利用は停止できません。」と出る。押しても何も送らない', async () => {
    const server = serve()
    await openList()
    await select('kanriko')
    expect(isDisabled(bandButton('利用を停止する'))).toBe(true)
    expect(textOf(band())).toContain('自分の利用は停止できません。')
    fireEvent.click(bandButton('利用を停止する'))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('Enter で［職員を開く］と同じ画面へ移り、戻ると同じ行を選んだまま読み直す。↓で次の行を選ぶ', async () => {
    const server = serve()
    await openList()
    await select('dr-ichiro')
    const row = await rowOf('dr-ichiro')
    row.focus()
    fireEvent.keyDown(row, { key: 'ArrowDown' })
    await waitFor(() => expect(textOf(band())).toContain('ns-hanako'))
    fireEvent.keyDown(await rowOf('ns-hanako'), { key: 'Enter' })
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 花子/ })
    const before = callsTo(server, 'GET', listPath).length
    press(screen.getByRole('main'), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    await waitFor(() => expect(textOf(band())).toContain('ns-hanako'))
    expect(callsTo(server, 'GET', listPath).length).toBeGreaterThan(before)
  })
})

describe('#84 ロックを解く（20.4。SM-K2）', () => {
  it('窓を出さずに解き、名指しの完了の文にフォーカスが移る。送り先は選んだ人だけ。ロックされていない人では押せない', async () => {
    const server = serve()
    await openList()
    await select('dr-ichiro')
    expect(isDisabled(bandButton('ロックを解く'))).toBe(true)
    await select('ns-hanako')
    press(band(), 'ロックを解く')
    await focusOnNotice('架空 花子（ns-hanako）さんのロックを解きました（08:53）。パスワードは変わっていません。')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server).map((c) => [c.method, c.path])).toEqual([['POST', '/api/admin/users/ns-hanako/unlock']])
    await waitFor(async () => expect(textOf(await rowOf('ns-hanako'))).not.toContain('ロック中'))
  })

  it('二重に押しても送るのは1回。失敗したら「解きました」と書かない', async () => {
    const server = serve()
    await openList()
    await select('ns-hanako')
    const held = holder()
    once(server, 'POST', /unlock$/, held.hold)
    const button = bandButton('ロックを解く')
    fireEvent.click(button)
    fireEvent.click(button)
    await settle()
    expect(writes(server)).toHaveLength(1)
    await held.deliver(() => reply({}, 503))
    await settle(80)
    expect(mainText()).not.toContain('ロックを解きました')
    expect(doneNotices()).toEqual([])
    expect(within(screen.getByRole('main')).queryAllByRole('alert').length + within(screen.getByRole('main')).queryAllByRole('status').length).toBeGreaterThan(0)
  })
})

describe('#84 SM-V3（画面の側だけ。実際のサーバーでは通し試験）：同じ氏名の2人を取り違えない', () => {
  it('下の一郎（ck-ichiro）の窓を開いたまま読み直しで行の順と版が変わっても、窓の対象は替わらず、選んだ人へだけ送る', async () => {
    const server = serve()
    await openList()
    await select('ck-ichiro')
    const held = holder()
    // 窓を開くときの読み直しを止め、その間に、同じ氏名の別の人が増え、上の一郎の版が進む。
    once(server, 'GET', listPath, held.hold)
    press(band(), '利用を停止する')
    server.people.unshift(person('ck-aichiro', '架空 一郎', ['clerk']))
    await as(server, 'mamoru', 'POST', usagePath('dr-ichiro'), { status: 'suspended', reason: '確認のため', usageRevision: 0 })
    if (held.pending.length > 0) await held.deliver(server.answer)
    const box = await dialog()
    for (const text of ['架空 一郎', 'ck-ichiro', '医事職員', '有効']) expect(textOf(within(box).getByRole('region', { name: '対象の職員' }))).toContain(squeeze(text))
    await waitFor(() => expect(textOf(box)).toContain('同じ氏名の職員がほかに2人います'))
    expect(textOf(box)).toContain('dr-ichiro')
    writeReason(box, '確認のため')
    press(box, '利用を停止する')
    await seen('架空 一郎（ck-ichiro）さんの利用を停止しました（08:53）。')
    expect(sent(server)).toEqual([['POST', usagePath('ck-ichiro'), { status: 'suspended', reason: '確認のため', usageRevision: 0 }]])
    expect(server.people.find((p) => p.userId === 'dr-ichiro')!.usageRevision).toBe(1) // 別の管理者の1回だけ
  })

  it('同じ氏名の判定は、空白を除き全角と半角をそろえて比べ、無効の人も数える。氏名が違う人の窓には出ない', async () => {
    serve([...staffOfClinic(), person('dr-abc', 'ＡＢＣ　太郎', ['physician']), person('ns-abc', 'ABC太郎', ['nurse'], { usage: 'disabled', usageRevision: 1 })])
    await openList()
    await select('dr-abc')
    press(band(), '利用を停止する')
    const box = await dialog()
    await waitFor(() => expect(textOf(box)).toContain('同じ氏名の職員がほかに1人います'))
    for (const text of ['ns-abc', '看護師', '無効']) expect(textOf(box)).toContain(text)
    press(box, 'やめる')
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await select('ns-hanako')
    press(band(), '利用を停止する')
    expect(textOf(await dialog())).not.toContain('同じ氏名の職員')
  })

  it('遅れて届いた窓の前の読み直しが、後から開いた別の人の窓を替えない', async () => {
    const server = serve()
    await openList()
    await select('dr-ichiro')
    const held = holder()
    once(server, 'GET', listPath, held.hold)
    press(band(), '利用を停止する')
    await settle()
    const early = screen.queryByRole('dialog')
    if (early !== null) {
      press(early, 'やめる')
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    }
    await select('ns-hanako')
    press(band(), '利用を停止する')
    const box = await dialog()
    expect(textOf(within(box).getByRole('region', { name: '対象の職員' }))).toContain('ns-hanako')
    if (held.pending.length > 0) await held.deliver(server.answer)
    expect(textOf(within(await dialog()).getByRole('region', { name: '対象の職員' }))).toContain('ns-hanako')
    writeReason(await dialog(), '確認のため')
    press(await dialog(), '利用を停止する')
    await seen('架空 花子（ns-hanako）さんの利用を停止しました')
    expect(sent(server).map((s) => s[1])).toEqual([usagePath('ns-hanako')])
  })
})

describe('#84 CSV（20.4）', () => {
  it('利用者を添えて口を呼び、サーバーの名前で保存し、「無効の人を含む全員（10人）を保存しました」と出す', async () => {
    const server = serve()
    await openList()
    press(screen.getByRole('main'), 'CSVで保存する')
    await seen('無効の人を含む全員（10人）を保存しました（08:53）。')
    const calls = callsTo(server, 'GET', /^\/api\/admin\/staff\/export$/)
    expect(calls.map((c) => decodeURIComponent(c.headers.get('X-Zero-Screen-User') ?? ''))).toEqual(['kakuu/kanriko'])
    expect(downloads.map((d) => d.name)).toEqual(['zero-staff-kakuu-20261226-0853.csv'])
    expect(downloads[0]!.size).toBeGreaterThan(0)
  })

  it('保存できなければ、保存したと書かず、もう一度押すよう出す。ファイルを作らない', async () => {
    const server = serve()
    await openList()
    once(server, 'GET', /export$/, () => reply({}, 500))
    press(screen.getByRole('main'), 'CSVで保存する')
    await seen('CSVを保存できませんでした。もう一度［CSVで保存する］を押してください。')
    expect(downloads).toEqual([])
    expect(mainText()).not.toContain('保存しました')
  })
})

describe('#84 読めない・権限がない・決まりの注意（20.12）', () => {
  it('最初の読み込みの失敗：エラーと読み直しの案内。読み直せば出る', async () => {
    const server = serve()
    once(server, 'GET', listPath, () => reply({}, 500))
    show()
    await go('職員の管理', '職員の管理')
    await seen('職員の一覧を読み込めませんでした。［一覧を読み直す］を押してください。')
    expect(mainText()).not.toContain('職員はいません')
    press(screen.getByRole('main'), '一覧を読み直す')
    await rowOf('kanriko')
  })

  it('読み直しの失敗：前の内容に「下は 08:53 に読んだ内容です。」を添え、変える操作を押せなくする', async () => {
    const server = serve()
    await openList()
    await select('dr-ichiro')
    once(server, 'GET', listPath, offline)
    press(screen.getByRole('main'), '一覧を読み直す')
    await seen('下は 08:53 に読んだ内容です。')
    await rowOf('dr-ichiro')
    const stop = within(screen.getByRole('main')).queryByRole<HTMLButtonElement>('button', { name: '利用を停止する' })
    expect(stop === null || isDisabled(stop)).toBe(true)
    expect(writes(server)).toEqual([])
  })

  it('403：読みでも書き込みでも、セッションを問い直し（onForbidden）、「停止しました」と書かない。401：onUnauthorized', async () => {
    const server = serve()
    await openList()
    once(server, 'GET', listPath, () => problem(403, 'forbidden'))
    press(screen.getByRole('main'), '一覧を読み直す')
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalledTimes(1))
    press(screen.getByRole('main'), '一覧を読み直す')
    await rowOf('dr-ichiro')
    await select('dr-ichiro')
    await waitFor(() => expect(isDisabled(bandButton('利用を停止する'))).toBe(false))
    press(band(), '利用を停止する')
    const box = await dialog()
    writeReason(box, '確認のため')
    once(server, 'POST', /usage$/, () => problem(403, 'forbidden'))
    press(box, '利用を停止する')
    await waitFor(() => expect(spies.onForbidden).toHaveBeenCalledTimes(2))
    expect(textOf(document.body)).not.toContain('利用を停止しました')
    expect(spies.onUnauthorized).not.toHaveBeenCalled()
    once(server, 'POST', /usage$/, () => reply({}, 401))
    const again = screen.queryByRole('dialog')
    if (again === null) {
      press(band(), '利用を停止する')
      writeReason(await dialog(), '確認のため')
    }
    press(await dialog(), '利用を停止する')
    await waitFor(() => expect(spies.onUnauthorized).toHaveBeenCalledTimes(1))
  })

  it('空の絞り込みの文。該当がないことを、読めないことと分ける', async () => {
    serve([person('kanriko', '架空 管理子', ['admin'])])
    await openList()
    fireEvent.click(filterButton('準備中・承認待ち'))
    await seen('準備中・承認待ちの職員はいません。')
    fireEvent.click(filterButton('利用停止中'))
    await seen('利用停止中の職員はいません。')
  })

  it('申請と承認を同じ人が行える間は、SM1・SM2・SM4 の上に常に注意が出る。別の人が行う間は出ない', async () => {
    const text = '今は、申請と承認を同じ人が行えます。管理者が2人以上になったら、［申請］の［この決まりを変える］で「別の人が行う」に戻してください。'
    serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openList()
    await seen(text, () => screen.getByRole('main'))
    await select('dr-ichiro')
    press(band(), '職員を開く')
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 一郎/ })
    await seen(text, () => screen.getByRole('main'))
    await go(/^申請（/, '申請')
    await seen(text, () => screen.getByRole('main'))
  })

  it('別の人が行う間は、その注意が出ない', async () => {
    serve()
    await openList()
    expect(mainText()).not.toContain('今は、申請と承認を同じ人が行えます')
  })
})

describe('#84 SM-V14（画面の側だけ。位置のずれと2度押しの当たりは通し試験）', () => {
  it('停止 → 解除：どちらの完了の後もフォーカスが完了の文にあり、窓をやめたら開いたボタンに戻る', async () => {
    const server = serve([...staffOfClinic().filter((p) => p.userId !== 'ns-yasumi'), suspended('ns-yasumi', '架空 休美', ['nurse'], '長い休み')])
    await openList()
    await select('ns-hanako')
    press(band(), '利用を停止する')
    press(await dialog(), 'やめる')
    await waitFor(() => expect(document.activeElement).toBe(bandButton('利用を停止する')))
    press(band(), '利用を停止する')
    writeReason(await dialog(), '確認のため')
    press(await dialog(), '利用を停止する')
    await focusOnNotice('架空 花子（ns-hanako）さんの利用を停止しました（08:53）。')
    await waitFor(() => expect(isDisabled(bandButton('停止を解除する'))).toBe(false))
    press(band(), '停止を解除する')
    writeReason(await dialog(), '誤って止めた')
    press(await dialog(), '停止を解除する')
    await focusOnDone('架空 花子（ns-hanako）さん', '解除しました', '08:53')
    expect(writes(server).map((c) => c.body.usageRevision)).toEqual([0, 1])
  })

  it('停止の後の読み直しが遅れて届いても、待つ間に移した選択とフォーカスを奪わない', async () => {
    const server = serve()
    await openList()
    await select('ns-hanako')
    press(band(), '利用を停止する')
    writeReason(await dialog(), '確認のため')
    const held = holder()
    once(server, 'GET', listPath, held.hold)
    press(await dialog(), '利用を停止する')
    await waitFor(() => expect(held.pending).toHaveLength(1)) // 操作の後は一覧を読み直す（20.2）
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await select('dr-ichiro')
    filterButton('すべて').focus()
    await held.deliver(server.answer)
    await waitFor(async () => expect(textOf(await rowOf('ns-hanako'))).toContain('利用停止中'))
    expect(document.activeElement).toBe(filterButton('すべて'))
    expect(textOf(band())).toContain('dr-ichiro')
  })
})
