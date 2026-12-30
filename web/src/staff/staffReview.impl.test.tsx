// #84 実装G1 の、実装者の試験の続き。PR #1449 のレビューで見つかったこと（docs/specs/staff-administration.md 20.5〜20.8・20.12・21.8）。
// 偽のサーバーの権限の設定の値は、本物の応答と同じ形（既定は null。StaffChanges.cs・PermissionSettingEndpoints.cs）で置く。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import App from '../App'
import {
  as, asKanriko, band, bandButton, card, change, dialog, doneNotices, focusOnNotice, go, holder, isDisabled, jst, kanriko, listPath, noDialog, offline, once, openChanges, openList, openStaff, person, press, problem, reasonBox, reply, rowOf, seen, select, sent, serve, settle, squeeze, staffOfClinic,
  suspended, textOf, usagePath, writeReason, type Change, type Person, type Server,
} from './staffKit.test'
import styles from './staff.module.css'

const has = (e: HTMLElement, ...parts: string[]) => {
  for (const p of parts) expect(textOf(e)).toContain(squeeze(p))
}
const hasNot = (e: HTMLElement, ...parts: string[]) => {
  for (const p of parts) expect(textOf(e)).not.toContain(squeeze(p))
}
/** 左の列から申請の画面へ移り、済んだものも含めて全部を出す。 */
const allRequests = async () => {
  await go(/^申請（/, '申請')
  fireEvent.click(within(screen.getByRole('main')).getByRole('button', { name: 'すべて' }))
}
const openRequest = async () => {
  await openChanges()
  fireEvent.click(await waitFor(() => within(screen.getByRole('main')).getAllByRole('row')[1]!))
  return waitFor(() => band())
}

describe('#84 権限の設定の申請：前か後が既定（サーバーは null で返す）でも、何が起きるかを出して承認できる（SM-V17）', () => {
  const setting = (key: string, before: unknown, after: unknown) => change('permission_setting', null, 'mamoru', { settingKey: key, before, after })
  const cases: [string, string, unknown, unknown, string, string[], string][] = [
    ['一度も変えていない設定を広げる（null → 看護師）', 'staff.delegated_entry.prescription', null, ['nurse'], '（なし → 看護師）', ['今できる職種なし', '承認した後看護師', 'できるようになる：看護師'], '権限の設定「代行入力（処方）」を変える申請を承認しました（08:53）。できるようになった職種：看護師。'],
    ['広げた設定を既定に戻す（看護師・医事職員 → null）', 'staff.delegated_entry.prescription', ['clerk', 'nurse'], null, '→ なし）', ['承認した後なし', 'できなくなる：看護師・医事職員'], '権限の設定「代行入力（処方）」を変える申請を承認しました（08:53）。できなくなった職種：看護師・医事職員。'],
    ['もともとできる職種がある設定を広げる（null → 看護師）', 'staff.prescription_print_roles', null, ['nurse'], '（なし → 看護師）', ['今できる職種医師・医事職員', '承認した後医師・看護師・医事職員', 'できるようになる：看護師', '医師・医事職員は、この設定にかかわらずできます。'], '権限の設定「処方箋の印刷」を変える申請を承認しました（08:53）。できるようになった職種：看護師。'],
  ]
  it.each(cases)('%s：帯・承認の窓の前後・完了の文', async (_, key, before, after, values, window, done) => {
    const server = serve(staffOfClinic(), [setting(key, before, after)])
    const where = await openRequest()
    has(where, values)
    hasNot(where, '画面に出せない値', '不明な設定')
    press(where, '内容を確かめて承認する')
    const box = await dialog()
    has(box, ...window)
    hasNot(box, '画面に出せない値', '不明な設定')
    press(box, '承認する')
    await noDialog()
    await focusOnNotice(done)
    expect(doneNotices().map((t) => t.replace(/^完了/, ''))).toEqual([squeeze(done)])
    expect(sent(server)).toHaveLength(1)
  })

  it.each([
    'staff.patient_registration_roles', 'staff.delegated_entry.record', 'staff.delegated_entry.prescription', 'staff.delegated_entry.lab_order', 'staff.delegated_entry.procedure', 'staff.prescription_print_roles',
  ])('6つの設定のどれでも、最初の変更を承認できる：%s', async (key) => {
    serve(staffOfClinic(), [setting(key, null, ['nurse'])])
    await openRequest()
    expect(isDisabled(bandButton('内容を確かめて承認する'))).toBe(false)
  })

  it.each<[string, unknown, unknown]>([
    ['並びでない値', 'nurse', ['nurse']],
    ['知らない職種', null, ['pharmacist']],
  ])('%sは、前と同じく承認させない', async (_, before, after) => {
    serve(staffOfClinic(), [setting('staff.delegated_entry.prescription', before, after)])
    has(await openRequest(), '何ができるようになるかを出せないので、この画面では承認できません。')
    expect(isDisabled(bandButton('内容を確かめて承認する'))).toBe(true)
  })
})

describe('#84 仮のパスワード・認証アプリの出す前の窓は、開いたときに読み直す（20.6・20.8。HZ-802）', () => {
  const kinds = [
    ['仮のパスワード', '仮のパスワードを出す'],
    ['認証アプリ', '認証アプリを登録し直す'],
  ] as const
  /** 医師のログインがない状態で職員の画面を開き、その後にその医師がログインする。 */
  async function loggedInLater() {
    const server = serve([...staffOfClinic(), person('dr-goro', '架空 五郎', ['physician'])])
    await openList()
    await openStaff('dr-goro', '架空 五郎')
    has(await card('利用'), 'ログインしていない')
    server.now = jst('08:55')
    server.people.find((p) => p.userId === 'dr-goro')!.session = { state: 'active', lastActivityAt: jst('08:55') }
    return server
  }
  const method = (box: HTMLElement) => within(box).getByRole<HTMLInputElement>('textbox', { name: /^本人確認の方法/ })
  const warning = '今ログイン中です。保存していない入力は失われます。診察中でないかを確かめてください。'

  it.each(kinds)('%s：職員の画面を開いた後に医師がログインしていたら、枠が「ログイン中」になり、診察中でないかの確かめが出る', async (_, button) => {
    const server = await loggedInLater()
    press(await card('ログインに使うもの'), button)
    const box = await dialog()
    await waitFor(() => has(box, 'ログイン中（最後の操作 08:55。08:55 時点）', warning))
    hasNot(box, 'ログインしていない')
    expect(sent(server)).toEqual([])
  })

  it.each(kinds)('%s：読み直しが届く前に押したら、送らずに「ログイン中」を見せる。もう一度押せば出る', async (_, button) => {
    const server = await loggedInLater()
    const list = holder()
    once(server, 'GET', listPath, list.hold)
    press(await card('ログインに使うもの'), button)
    const box = await dialog()
    has(box, 'ログインしていない（08:53 時点）')
    fireEvent.change(method(box), { target: { value: '本人が目の前にいる' } })
    press(box, button)
    await settle()
    expect(sent(server)).toEqual([])
    await list.deliver((call) => server.answer(call))
    await waitFor(() => has(box, warning, `窓を開いた後に読み直すと、内容が変わっていました。まだ何も行っていません。今の内容を確かめて、もう一度［${button}］を押してください。`))
    expect(sent(server)).toEqual([])
    press(box, button)
    await waitFor(() => expect(sent(server)).toHaveLength(1))
  })

  it('読み直せなかったら、いつの内容かと、本人に確かめることを出す', async () => {
    const server = await loggedInLater()
    once(server, 'GET', listPath, offline)
    press(await card('ログインに使うもの'), '仮のパスワードを出す')
    const box = await dialog()
    await waitFor(() => has(box, '今の状態を読み込めませんでした。上は 08:53 時点の内容です。今ログイン中でないか、診察中でないかを、本人に確かめてください。'))
  })

  it('職員の画面を開いた後に別の管理者が認証アプリを登録していたら、「登録し直す」に替わり、今の認証アプリが使えなくなることを出す', async () => {
    const server = serve()
    await openList()
    await openStaff('dr-arata', '架空 新太')
    expect(await as(server, 'mamoru', 'PUT', '/api/auth/second-factor/dr-arata', { identityVerificationMethod: '架空' })).toBe(200)
    press(await card('ログインに使うもの'), '認証アプリを登録する')
    const box = await screen.findByRole('dialog', { name: '認証アプリを登録し直す' })
    has(box, '今の認証アプリはすぐに使えなくなり、開いている画面も使えなくなります。')
    expect(within(box).queryByRole('button', { name: '認証アプリを登録する' })).toBeNull()
  })
})

describe('#84 もう片方の資格情報を「別の管理者」に頼む文に、対象の本人を挙げない（20.8）', () => {
  it.each([
    ['仮のパスワード', { secondFactorIssued: { at: jst('08:40'), by: kanriko } }, `認証アプリをあなたが登録したので、仮のパスワードをあなたは出せません。ほかに出せる管理者がいないので、ZERO を動かしている運用者に頼んでください。`],
    ['認証アプリ', { passwordIssued: { at: jst('08:40'), by: kanriko }, temporaryUntil: jst('08:40', '2026-12-27') }, `仮のパスワードをあなたが出したので、認証アプリをあなたは登録できません。ほかに登録できる管理者がいないので、ZERO を動かしている運用者に頼んでください。`],
  ] as const)('管理者が2人だけで、対象がもう1人の管理者（%s）：運用者に頼むよう出す', async (_, over, text) => {
    serve(staffOfClinic().map((p): Person => (p.userId === 'mamoru' ? { ...p, ...over } : p)))
    await openList()
    await openStaff('mamoru', '架空 守')
    const login = await card('ログインに使うもの')
    has(login, text)
    hasNot(login, '別の管理者（架空 守）')
  })

  it('手順の表の「誰の番か」も同じ：まだログインしたことのない2人目の管理者', async () => {
    serve(staffOfClinic().map((p): Person => (p.userId === 'mamoru' ? { ...p, lastLoginAt: null, hasSecondFactor: true, secondFactorIssued: { at: jst('08:40'), by: kanriko }, temporaryUntil: jst('08:00'), passwordIssued: null } : p)))
    await openList()
    await openStaff('mamoru', '架空 守')
    const steps = await card('最初のログインまで')
    has(steps, 'ZERO を動かしている運用者（3をあなたが行ったため）')
    hasNot(steps, '架空 守（3をあなたが行ったため）')
  })
})

describe('#84 書かれた理由の改行を、読む場所のすべてで保つ（UI-8-10）', () => {
  const reason = '端末をなくした\n連絡：本人から電話\n戻し：未定'
  /** 改行を保つ形（styles.reason は white-space: pre-wrap。効いていることは通し試験で見る）で、理由がそのまま出ている数。 */
  const kept = (where: HTMLElement) => [...where.querySelectorAll(`.${styles.reason}`)].filter((e) => e.textContent!.includes(reason)).length
  const nurseStopped = () => staffOfClinic().map((p) => (p.userId === 'ns-yasumi' ? suspended('ns-yasumi', '架空 休美', ['nurse'], reason) : p))
  const request = (over: Partial<Change> = {}) => change('roles', 'ns-hanako', 'mamoru', { baseRoles: ['nurse'], requestedRoles: ['nurse', 'admin'], reason, ...over })

  it('登録の確かめの窓', async () => {
    serve()
    await openList()
    press(screen.getByRole('main'), '職員を登録する')
    await screen.findByRole('heading', { level: 1, name: '職員を登録する' })
    const main = screen.getByRole('main')
    fireEvent.change(within(main).getByRole('textbox', { name: /^氏名/ }), { target: { value: '架空 新' } })
    fireEvent.change(within(main).getByRole('textbox', { name: /^利用者ID/ }), { target: { value: 'dr-shin' } })
    fireEvent.click(within(main).getByRole('checkbox', { name: /^医師/ }))
    writeReason(main, reason)
    press(main, '内容を確かめて登録する')
    expect(kept(await dialog())).toBe(1)
  })

  it('停止を解除する窓の「そのときの理由」、職員の画面の「最後の変更」と履歴', async () => {
    serve(nurseStopped())
    await openList()
    await openStaff('ns-yasumi', '架空 休美')
    expect(kept(await card('利用'))).toBe(1)
    expect(kept(await card('履歴'))).toBe(1)
    press(await card('利用'), '停止を解除する')
    const box = await dialog()
    await waitFor(() => expect(kept(box)).toBe(1))
  })

  it('申請の帯と、承認の窓の「申請の理由」', async () => {
    serve(staffOfClinic(), [request()])
    expect(kept(await openRequest())).toBe(1)
    press(band(), '内容を確かめて承認する')
    expect(kept(await dialog())).toBe(1)
  })

  it('却下の理由：申請の帯と、「最初のログインまで」', async () => {
    const rejected = request({ target: 'dr-arata', baseRoles: [], requestedRoles: ['physician'], reason: '架空の申請', decision: { outcome: 'rejected', decidedBy: kanriko, decidedAt: jst('08:50'), approvalKind: null, reason } })
    serve(staffOfClinic(), [rejected])
    await openList()
    await openStaff('dr-arata', '架空 新太')
    expect(kept(await card('最初のログインまで'))).toBe(1)
    await allRequests()
    fireEvent.click(await waitFor(() => within(screen.getByRole('main')).getAllByRole('row')[1]!))
    await waitFor(() => expect(kept(band())).toBe(1))
  })

  it('承認できる人がいないときの、候補の停止の理由', async () => {
    serve(staffOfClinic().map((p) => (p.userId === 'mamoru' ? suspended('mamoru', '架空 守', ['clerk', 'admin'], reason, kanriko) : p)))
    await openList()
    await openStaff('ns-hanako', '架空 花子')
    press(await card('職種'), '職種を変える')
    const box = await dialog()
    fireEvent.click(within(box).getByRole('checkbox', { name: /^管理者/ }))
    await waitFor(() => expect(kept(box)).toBe(1))
  })
})

describe('#84 状態のラベルの形（ui-guidelines.md 4節の表。UI-4-2）', () => {
  const state = (where: HTMLElement, text: string) => within(where).getByText(text, { selector: '[data-state]' }).getAttribute('data-state')

  it('利用：無効は灰系の地で、有効（細い枠）・利用停止中（2px の枠）と形が違う。一覧と窓の枠', async () => {
    serve()
    await openList()
    fireEvent.click(within(screen.getByRole('main')).getByRole('button', { name: /^すべて/ }))
    expect([state(await rowOf('dr-ichiro'), '有効'), state(await rowOf('ns-yasumi'), '利用停止中'), state(await rowOf('dr-saburo'), '無効')]).toEqual(['plain', 'unconfirmed', 'voided'])
    await openStaff('dr-saburo', '架空 三郎')
    press(await card('利用'), '無効から戻す')
    expect(state(await dialog(), '無効')).toBe('voided')
  })

  const decided = (outcome: 'approved' | 'rejected' | 'withdrawn') => ({ decision: { outcome, decidedBy: kanriko, decidedAt: jst('08:50'), approvalKind: outcome === 'approved' ? 'other_admin' : null, reason: outcome === 'rejected' ? '架空' : null } })
  const states: [string, Partial<Change>, string][] = [
    ['承認待ち', {}, 'unconfirmed'],
    ['承認済み', decided('approved'), 'plain'],
    ['却下', decided('rejected'), 'voided'],
    ['取り下げ', decided('withdrawn'), 'voided'],
    ['期限切れ', { expiresAt: jst('08:00') }, 'voided'],
    ['対象の状態が変わった', { spoiled: 'stale' }, 'voided'],
    ['申請者の状態が変わった', { spoiled: 'requester_changed' }, 'voided'],
  ]
  it.each(states)('申請「%s」：申請の一覧と、職員の画面の「最初のログインまで」で同じ形', async (text, over, shape) => {
    serve(staffOfClinic(), [change('roles', 'dr-arata', 'mamoru', { requestedRoles: ['physician'], ...over })])
    await openList()
    await openStaff('dr-arata', '架空 新太')
    expect(state(await card('最初のログインまで'), text)).toBe(shape)
    await allRequests()
    await waitFor(() => expect(state(within(screen.getByRole('main')).getAllByRole('row')[1]!, text)).toBe(shape))
  })
})

describe('#84 窓の中の知らせは、注意の文と見分けられる共通の知らせで出す（UI-6-9・20.12）', () => {
  const stop = async (server: Server, answer: () => void) => {
    await openList()
    await select('ck-ichiro')
    press(band(), '利用を停止する')
    const box = await dialog()
    writeReason(box, '架空の理由')
    answer()
    press(box, '利用を停止する')
    await waitFor(() => expect(sent(server)).toHaveLength(1))
    return box
  }
  /** 見出しの文字と、知らせの文。 */
  const notice = (box: HTMLElement, kind: string) => [...box.querySelectorAll(`[data-kind="${kind}"]`)].map(textOf)

  it('409 last-admin は「エラー」', async () => {
    const server = serve()
    const box = await stop(server, () => once(server, 'POST', /\/usage$/, () => problem(409, 'last-admin')))
    await waitFor(() => expect(notice(box, 'error')).toEqual([squeeze('エラー利用を停止できませんでした。ログインできる管理者が1人もいなくなるためです。先に、別の管理者がログインできるようにしてください。')]))
    expect(within(box).getByRole('alert')).toBeTruthy()
    expect(textOf(document.activeElement)).toContain('利用を停止できませんでした。')
  })

  it('先に変わっていた（409 revision-mismatch）と、結果が分からないは「注意」', async () => {
    const server = serve()
    const box = await stop(server, () => once(server, 'POST', /\/usage$/, async (call) => {
      await as(server, 'mamoru', 'POST', usagePath('ck-ichiro'), { status: 'suspended', reason: '先', usageRevision: 0 })
      return server.answer(call)
    }))
    await waitFor(() => expect(notice(box, 'warning').filter((t) => t.startsWith(squeeze('注意別の職員（架空 守）が先に変更しました')))).toHaveLength(1))
    expect(notice(box, 'error')).toEqual([])
    press(box, 'やめる')
    await noDialog()
    await select('nt-sakae')
    press(band(), '利用を停止する')
    const next = await dialog()
    expect(reasonBox(next).value).toBe('')
    writeReason(next, '架空の理由')
    once(server, 'POST', /\/usage$/, offline)
    press(next, '利用を停止する')
    await waitFor(() => expect(notice(next, 'warning').filter((t) => t.startsWith(squeeze('注意停止できたか、確かめられませんでした。')))).toHaveLength(1))
    expect(notice(next, 'error')).toEqual([])
  })

  it('仮のパスワードの窓も同じ：断られたら「エラー」、結果が分からなければ「注意」', async () => {
    const server = serve()
    await openList()
    await openStaff('dr-arata', '架空 新太')
    press(await card('ログインに使うもの'), '仮のパスワードを出す')
    const box = await dialog()
    fireEvent.change(within(box).getByRole('textbox', { name: /^本人確認の方法/ }), { target: { value: '架空' } })
    once(server, 'POST', /password-reset$/, offline)
    press(box, '仮のパスワードを出す')
    await waitFor(() => expect(notice(box, 'warning').filter((t) => t.includes(squeeze('仮のパスワードを出せたか、確かめられませんでした。')))).toHaveLength(1))
    once(server, 'POST', /password-reset$/, () => problem(409, 'user-disabled'))
    press(box, '仮のパスワードを出す')
    await waitFor(() => expect(notice(box, 'error')).toEqual([squeeze('エラー無効の職員です。')]))
  })
})

describe('#84 ロックを解いた後、「表示は終わりました」の知らせにフォーカスを移す（画面の設計 実装G1 の3。UI-7-6）', () => {
  it('仮のパスワードの窓を出したまま無操作でロックし、解いた後のフォーカスが、その知らせにある', async () => {
    const server = serve()
    let locked = false
    server.first = (call) => {
      if (call.path === '/api/auth/session') return reply(locked ? { locked: true, userId: asKanriko.userId, tenantCode: asKanriko.tenantCode } : asKanriko)
      if (call.path === '/api/auth/lock' || call.path === '/api/auth/login') {
        locked = call.path === '/api/auth/lock'
        return locked ? reply(null, 204) : reply(asKanriko)
      }
      if (locked) return problem(403, 'session-locked')
      return call.path === '/api/auth/activity' ? reply(null, 204) : undefined
    }
    render(<App reloadPage={() => undefined} />)
    await go('職員の管理', '職員の管理')
    await openStaff('dr-arata', '架空 新太')
    press(await card('ログインに使うもの'), '仮のパスワードを出す')
    const box = await dialog()
    fireEvent.change(within(box).getByRole('textbox', { name: /^本人確認の方法/ }), { target: { value: '架空' } })
    press(box, '仮のパスワードを出す')
    await screen.findByRole('dialog', { name: '仮のパスワードを出しました' })
    await act(async () => {
      vi.setSystemTime(Date.now() + asKanriko.idleTimeoutSeconds * 1000 + 1000)
      window.dispatchEvent(new Event('focus'))
    })
    const lock = await screen.findByRole('dialog', { name: '画面ロック' })
    await settle()
    fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: 'kakuu-no-password' } })
    fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
    press(lock, '再認証')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull())
    await seen('架空 新太（dr-arata）さんの仮のパスワードの表示は終わりました。')
    await settle()
    await focusOnNotice('架空 新太（dr-arata）さんの仮のパスワードの表示は終わりました。')
    // 閉じた後も、フォーカスは body に落ちない
    press(screen.getByRole('main'), 'この知らせを閉じる')
    await settle()
    expect(document.activeElement).not.toBe(document.body)
  })
})
