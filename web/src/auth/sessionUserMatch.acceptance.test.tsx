// #1287（リスクA）の2つ目のPRの、実装前の受入テスト（画面）。docs/specs/session-user-match.md 4節・8.1 の SU-12・14・15 と、【画面の設計】（#1287 のコメント）。qa が書いた。
//   SU-12：サーバーが 401 session-user-mismatch で断ったら、どの画面にいてもログイン画面と知らせになり、患者の情報も入力も残らない
//   SU-14：1回のページの読み込みは1人の利用者にだけ結び付く。別の利用者のログインが成功したら、業務画面を描かずに読み込み直す
//   SU-15：タブに戻ったとき・ロックの後・パスワードを変えた後・403 の後の問い合わせで、利用者が替わったことに気づく
// 本物のブラウザの2つのタブで通すのは web/e2e/session-user-match.e2e.ts（SU-17）。サーバーが断ることは API の試験（Issue1287*.cs）。
// 架空の利用者・医療機関・患者だけを使う。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { call } from '../patients/api'
import { callsTo } from '../questionnaires/testkit.test'
import { reportActivity, UnauthorizedError, type Session } from './session'
import {
  AppWithReload, changePassword, claimOf, elsewhere, expectChangedNotice, expectExpiredNotice, expectNothingLeft, expectStillTyping, expired, hanako, hanakoTyping, held, holdOnce, jiro,
  lockDialogOf, logInAs, loginForm, mismatch, openAndType, passwordForm, press, reauthenticateAs, serveSessions, settle, stateReply, workspace, workspaceOf, type Auth, type Held, type Kind,
} from './userSwitchKit.test'

const others: readonly (readonly [string, Session])[] = [['別の利用者', jiro], ['別の医療機関の同じ利用者ID の人', elsewhere]]
const kinds: readonly (readonly [string, Kind])[] = [['業務画面に進める', 'active'], ['ロック中', 'locked'], ['新しいパスワードが要る', 'passwordChange']]
const otherStates = others.flatMap(([name, who]) => kinds.map(([state, kind]) => [`${name}（${state}）`, held(who, kind)] as const))

const checkingText = 'ログインの状態を確かめています…'
const save = (): void => press('書き写しを保存する')
const operate = (): void => void fireEvent.keyDown(window, { key: 'a' })
const questions = (auth: Auth) => callsTo(auth.server, 'GET', /^\/api\/auth\/session$/).length
const claims = (auth: Auth) => auth.server.calls.filter((c) => !['/api/auth/session', '/api/auth/login', '/api/system/status'].includes(c.path)).map((c) => c.headers.get('X-Zero-Screen-User'))
const start = async (first: Held) => {
  const auth = serveSessions(first)
  const reloadPage = vi.fn()
  render(<AppWithReload reloadPage={reloadPage} />)
  await settle()
  return { auth, reloadPage }
}

describe('SU-12（#1287）：401 session-user-mismatch を受けたら、ログイン画面と知らせになり、患者の氏名も入力も残らない', () => {
  describe('業務画面で患者を開いて書きかけたまま、別のタブで別の利用者がログインした', () => {
    const triggers: readonly (readonly [string, () => void])[] = [
      ['書き写しの保存', save],
      ['［読み直す］', () => press('読み直す')],
      ['操作が続いていることの知らせ', operate],
      ['帯1の［ロック］', () => press('ロック')],
      ['帯1の［ログアウト］', () => press('ログアウト')],
    ]
    it.each(others.flatMap(([who, other]) => triggers.map(([name, act_]) => [`${name}：${who}`, other, act_] as const)))('%s', async (_, other, trigger) => {
      const { auth, reloadPage } = await hanakoTyping()
      auth.held = held(other)
      trigger()
      await expectChangedNotice()
      // 後の利用者のセッションには触らない。前の利用者の画面が自動で後の利用者の画面に替わることもない
      expect(auth.held).toEqual(held(other))
      expect(reloadPage).not.toHaveBeenCalled()
      expect(JSON.stringify(auth.server.at['e-1'].questionnaire)).not.toContain('だるい')
    })

    it('60秒ごとの自動の読み直し（職員が何も押していない）', async () => {
      vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-12-17T01:05:00Z') })
      const { auth } = await hanakoTyping()
      auth.held = held(jiro)
      await act(async () => {
        await vi.advanceTimersByTimeAsync(61_000)
      })
      await expectChangedNotice()
    })
  })

  it.each(others)('ロック画面の［別の利用者でログインする］で断られた：%s。「ログアウトできませんでした」と出さず、後の利用者のセッションを終えない', async (_, other) => {
    const { auth } = await start(held(hanako, 'locked'))
    await lockDialogOf(hanako)
    auth.held = held(other)
    press('別の利用者でログインする')
    await expectChangedNotice()
    expect(auth.held).toEqual(held(other))
  })

  it.each(others)('新しいパスワードの画面の［変更する］で断られた：%s。「変更できませんでした」と出さない', async (_, other) => {
    const { auth } = await start(held(hanako, 'passwordChange'))
    await waitFor(() => expect(passwordForm()).not.toBeNull())
    auth.held = held(other)
    changePassword()
    await expectChangedNotice()
    expect(auth.held).toEqual(held(other))
  })

  describe('後から届いた type のない 401（失効）が、知らせを「セッションが終了しました」に上書きしない', () => {
    it('操作の知らせの応答が遅れて届いた（App が受ける 401）', async () => {
      const { auth } = await hanakoTyping()
      const late = holdOnce(auth, 'POST', /^\/api\/auth\/activity$/)
      operate()
      await late.held()
      auth.held = held(jiro)
      save()
      await expectChangedNotice()
      await late.deliver(expired())
      await expectChangedNotice()
    })

    it('業務の読みの応答が遅れて届いた（業務画面が受ける 401）', async () => {
      const { auth } = await hanakoTyping()
      const late = holdOnce(auth, 'GET', /^\/api\/encounters\/e-1\/questionnaire$/)
      press('読み直す')
      await late.held()
      auth.held = held(jiro)
      operate()
      await expectChangedNotice()
      await late.deliver(expired())
      await expectChangedNotice()
    })

    it('ロックの後の問い合わせの応答が遅れて届いた（ロック画面で断られた後）', async () => {
      const { auth } = await hanakoTyping()
      const late = holdOnce(auth, 'GET', /^\/api\/auth\/session$/)
      press('ロック')
      await late.held()
      await lockDialogOf(hanako)
      auth.held = held(jiro)
      press('別の利用者でログインする')
      await expectChangedNotice()
      await late.deliver(expired())
      await expectChangedNotice()
    })
  })

  it('知らせのある画面でログインに失敗しても、知らせは残る（誤りの知らせは別に出る）', async () => {
    const { auth } = await hanakoTyping()
    auth.held = held(jiro)
    save()
    await expectChangedNotice()
    const form = await loginForm()
    fireEvent.change(within(form).getByLabelText('利用者ID'), { target: { value: 'x' } })
    fireEvent.change(within(form).getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.click(within(form).getByRole('button', { name: 'ログイン' }))
    await screen.findByRole('alert')
    await expectChangedNotice(true)
  })

  it('比べる相手：失効（type のない 401）では、これまでどおり「セッションが終了しました」と出る', async () => {
    const { auth } = await hanakoTyping()
    auth.held = null
    save()
    await expectExpiredNotice()
  })

  // 知らせに従って本人がログインし直した後に、前の回に送った要求の応答が届く場面。届いた 401 で画面を終えると、書き直した入力が消える（HZ-110）。
  describe('同じ利用者がログインし直した後に、その前に送った要求の 401 session-user-mismatch が届いても、画面も入力も残る', () => {
    const requests: readonly (readonly [string, string, RegExp, () => void])[] = [
      ['操作の知らせ', 'POST', /^\/api\/auth\/activity$/, operate],
      ['業務の読み', 'GET', /^\/api\/encounters\/e-1\/questionnaire$/, () => press('読み直す')],
      ['業務の書き込み', 'POST', /^\/api\/questionnaires\/[^/]+\/entries$/, save],
    ]
    it.each(requests)('%s：知らせのあるログイン画面でログインし直した後', async (_, method, path, send) => {
      const { auth, reloadPage } = await hanakoTyping()
      const late = holdOnce(auth, method, path)
      send()
      await late.held()
      auth.held = held(jiro)
      press('ロック')
      await expectChangedNotice()
      await logInAs(auth, held(hanako))
      await workspaceOf(hanako)
      await openAndType()
      await late.deliver(mismatch())
      expectStillTyping()
      expect(reloadPage).not.toHaveBeenCalled()
    })

    it.each(requests)('%s：ロック画面で再認証した後', async (_, method, path, send) => {
      const { auth, reloadPage } = await hanakoTyping()
      const late = holdOnce(auth, method, path)
      send()
      await late.held()
      press('ロック')
      await lockDialogOf(hanako)
      await reauthenticateAs(auth, held(hanako))
      await workspaceOf(hanako)
      await openAndType()
      await late.deliver(mismatch())
      expectStillTyping()
      expect(reloadPage).not.toHaveBeenCalled()
    })

    it('呼び手には、401（ログインが要る）でなく通信の失敗として返る', async () => {
      const { auth } = await start(held(hanako))
      await workspaceOf(hanako)
      const results: unknown[] = []
      const watch = (sent: Promise<unknown>) => void sent.then((v) => results.push(v), (e: unknown) => results.push(e))
      const activity = holdOnce(auth, 'POST', /^\/api\/auth\/activity$/)
      watch(reportActivity())
      await activity.held()
      const read = holdOnce(auth, 'GET', /^\/api\/patients\/p-3$/)
      watch(call('GET', '/api/patients/p-3', (v) => v))
      await read.held()
      press('ロック')
      await lockDialogOf(hanako)
      await reauthenticateAs(auth, held(hanako))
      await workspaceOf(hanako)
      await activity.deliver(mismatch())
      await read.deliver(mismatch())
      expect(results).toHaveLength(2)
      for (const r of results) {
        expect(r).toBeInstanceOf(Error)
        expect(r).not.toBeInstanceOf(UnauthorizedError)
      }
      expect((results[1] as Error).name).toBe('NetworkError')
      expect(workspace()).not.toBeNull()
    })
  })
})

describe('SU-14（#1287）：1回のページの読み込みは、1人の利用者にだけ結び付く', () => {
  /** 花子の画面から、別の人が入れる2つの道。ログイン画面へは、帯1の［ログアウト］を通って行く。 */
  const ways: readonly (readonly [string, () => Promise<void>, (auth: Auth, next: Exclude<Held, null>) => Promise<void>])[] = [
    ['ログアウトした後のログイン画面', async () => {
      press('ログアウト')
      await loginForm()
    }, logInAs],
    ['ロック画面の再認証', async () => {
      press('ロック')
      await lockDialogOf(hanako)
    }, reauthenticateAs],
  ]
  const answers = [['200（業務画面に進める）', 'active'], ['403（新しいパスワードが要る）', 'passwordChange']] as const
  const switched = ways.flatMap(([way, leave, enter]) => answers.flatMap(([answer, kind]) => others.map(([name, who]) => [`${way}・${answer}・${name}`, leave, enter, held(who, kind)] as const)))

  /** 読み込み直しを待つ間：だれの業務画面も出さず、「確かめています」だけ。 */
  const expectWaiting = () => {
    expect(screen.getAllByRole('status').map((s) => s.textContent)).toEqual([checkingText])
    expect(workspace()).toBeNull()
    expect(passwordForm()).toBeNull()
    expect(screen.queryByRole('form', { name: 'ログイン' })).toBeNull()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByRole('alert')).toBeNull()
    for (const who of [hanako, jiro, elsewhere]) expect(document.body.textContent).not.toContain(who.displayName)
    expectNothingLeft()
  }

  it.each(switched)('別の利用者のログインが成功したら、業務画面を描かず、読み込み直しを1回だけ頼む。その後の要求の申告は前の利用者のまま：%s', async (_, leave, enter, next) => {
    const { auth, reloadPage } = await hanakoTyping()
    await leave()
    expect(reloadPage).not.toHaveBeenCalled()
    await enter(auth, next)
    await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
    await settle()
    expectWaiting()

    // 中心の守り：読み込み直しは、頼んでもすぐには起きない（ここでは何もしない関数にしてある）。その間に前の利用者の処理の続きが送る要求は、
    // 前の利用者の申告のままなので、サーバーが断る。
    const before = auth.server.calls.length
    await reportActivity().catch(() => undefined)
    await call('POST', '/api/encounters', (v) => v, {}).catch(() => undefined)
    await settle()
    const after = auth.server.calls.slice(before).filter((c) => c.path !== '/api/auth/session')
    expect(after.map((c) => [c.path, c.headers.get('X-Zero-Screen-User')])).toEqual([['/api/auth/activity', claimOf(hanako)], ['/api/encounters', claimOf(hanako)]])
    // 試験の間に、後の利用者の申告で送られた要求が1つもない
    expect(claims(auth).filter((c) => c !== claimOf(hanako))).toEqual([])
    // その要求が断られても、読み込み直しを待つ画面のまま。頼むのは1回だけ
    expect(reloadPage).toHaveBeenCalledTimes(1)
    expectWaiting()
  })

  it.each(otherStates.filter(([, h]) => h.kind !== 'locked'))('断られて出たログイン画面で、後の利用者がログインしても同じ：%s', async (_, next) => {
    const { auth, reloadPage } = await hanakoTyping()
    auth.held = held(next.who)
    save()
    await expectChangedNotice()
    await logInAs(auth, next)
    await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
    expectWaiting()
  })

  it.each(ways)('同じ利用者なら読み込み直さず、業務画面に戻る：%s', async (_, leave, enter) => {
    const { auth, reloadPage } = await hanakoTyping()
    await leave()
    await enter(auth, held(hanako))
    await workspaceOf(hanako)
    expect(reloadPage).not.toHaveBeenCalled()
    expect(claims(auth).filter((c) => c !== claimOf(hanako))).toEqual([])
  })

  it.each([['別の利用者', jiro], ['別の医療機関の人', elsewhere]] as const)('だれにも結び付いていないページの最初のログインでは、読み込み直さない：%s', async (_, who) => {
    const { auth, reloadPage } = await start(null)
    await logInAs(auth, held(who))
    await workspaceOf(who)
    expect(reloadPage).not.toHaveBeenCalled()
  })
})

describe('SU-15（#1287）：セッションの問い合わせで、利用者が替わったことに気づく', () => {
  afterEach(() => {
    Reflect.deleteProperty(document, 'visibilityState')
  })
  const visibility = (state: 'visible' | 'hidden') => {
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => state })
    fireEvent(document, new Event('visibilitychange'))
  }
  const backs = [
    ['タブが見えるようになった', () => {
      visibility('hidden')
      visibility('visible')
    }],
    ['窓に戻った', () => void fireEvent.focus(window)],
  ] as const
  const [, back] = backs[1]

  describe('業務画面のタブに戻ったとき（4.2 の表の5つの場合）', () => {
    it.each(backs.flatMap(([how, go]) => otherStates.map(([name, h]) => [`${how}：${name}`, go, h] as const)))('①利用者か医療機関が違えば、どの状態でもログイン画面と知らせ：%s', async (_, go, next) => {
      const { auth } = await hanakoTyping()
      auth.held = next
      go()
      await expectChangedNotice()
      expect(auth.held).toEqual(next)
    })

    it.each(backs)('②同じ利用者で、ロック中ならロック画面：%s', async (_, go) => {
      const { auth } = await hanakoTyping()
      auth.held = held(hanako, 'locked')
      go()
      await lockDialogOf(hanako)
      expectNothingLeft()
    })

    it.each(backs)('③同じ利用者で、新しいパスワードが要るなら、その画面：%s', async (_, go) => {
      const { auth } = await hanakoTyping()
      auth.held = held(hanako, 'passwordChange')
      go()
      await waitFor(() => expect(passwordForm()).not.toBeNull())
      expect(passwordForm()!.textContent).toContain(hanako.userId)
      expectNothingLeft()
    })

    it.each(backs)('④同じ利用者で、業務画面に進めるなら、そのまま。1回だけ問い合わせ、書きかけも残る：%s', async (_, go) => {
      const { auth } = await hanakoTyping()
      const before = questions(auth)
      go()
      await waitFor(() => expect(questions(auth)).toBe(before + 1))
      await settle()
      expect(questions(auth)).toBe(before + 1)
      expectStillTyping()
    })

    it.each(backs)('⑤ 401 なら、ログイン画面と「セッションが終了しました」：%s', async (_, go) => {
      const { auth } = await hanakoTyping()
      auth.held = null
      go()
      await expectExpiredNotice()
    })
  })

  it('隠れたときは問い合わせない', async () => {
    const { auth } = await hanakoTyping()
    const before = questions(auth)
    visibility('hidden')
    await settle()
    expect(questions(auth)).toBe(before)
    visibility('visible')
    await waitFor(() => expect(questions(auth)).toBe(before + 1))
  })

  it('答えを待つ間にもう一度戻っても、重ねて送らない。答えが届いた後に戻れば、また問い合わせる', async () => {
    const { auth } = await hanakoTyping()
    const before = questions(auth)
    const first = holdOnce(auth, 'GET', /^\/api\/auth\/session$/)
    for (const [, go] of [...backs, ...backs]) go()
    await first.held()
    await settle()
    expect(questions(auth)).toBe(before + 1)
    await first.deliver(stateReply(held(hanako)))
    expectStillTyping()
    back()
    await waitFor(() => expect(questions(auth)).toBe(before + 2))
  })

  it.each([
    ['通信の失敗', () => Promise.reject<Response>(new TypeError('offline'))],
    ['サーバーの不調（503）', () => new Response('', { status: 503 })],
  ] as const)('問い合わせが失敗したら何もせず、書きかけが残る。次に戻れば、また問い合わせて気づく：%s', async (_, fail) => {
    const { auth } = await hanakoTyping()
    const before = questions(auth)
    auth.before = (c) => (c.path === '/api/auth/session' ? fail() : undefined)
    back()
    await waitFor(() => expect(questions(auth)).toBe(before + 1))
    await settle()
    expectStillTyping()
    expect(screen.queryByRole('alert')).toBeNull()
    auth.before = () => undefined
    auth.held = held(jiro)
    back()
    await expectChangedNotice()
  })

  // どれも、要求そのものは花子のものとして通り、その後の問い合わせの前に別の人が入った場合（要求の照合では気づけない）。
  it.each(otherStates)('［ロック］の後の問い合わせが別の人を答えたら、ログイン画面と知らせ：%s', async (_, next) => {
    const { auth } = await hanakoTyping()
    auth.switchAfter = { path: '/api/auth/lock', to: next }
    press('ロック')
    await expectChangedNotice()
    expect(auth.switchAfter).toBeNull()
  })

  it.each(otherStates)('パスワードを変えた後の問い合わせが別の人を答えたら、業務画面に進まず、ログイン画面と知らせ：%s', async (_, next) => {
    const { auth, reloadPage } = await start(held(hanako, 'passwordChange'))
    await waitFor(() => expect(passwordForm()).not.toBeNull())
    auth.switchAfter = { path: '/api/auth/password', to: next }
    changePassword()
    await expectChangedNotice()
    expect(auth.switchAfter).toBeNull()
    expect(reloadPage).not.toHaveBeenCalled()
    expect(claims(auth)).toEqual([claimOf(hanako)])
  })

  it('比べる相手：パスワードを変えた後の問い合わせが本人を答えたら、業務画面に進む', async () => {
    await start(held(hanako, 'passwordChange'))
    await waitFor(() => expect(passwordForm()).not.toBeNull())
    changePassword()
    await workspaceOf(hanako)
  })

  it.each(otherStates)('業務の口の 403 の後の問い合わせが別の人を答えたら、ログイン画面と知らせ：%s', async (_, next) => {
    const { auth } = await hanakoTyping()
    let refused = false
    auth.before = (c) => {
      if (refused || !c.path.endsWith('/entries')) return undefined
      refused = true
      auth.held = next
      return new Response(JSON.stringify({ type: 'urn:zero:problem:session-locked', status: 403 }), { status: 403, headers: { 'Content-Type': 'application/json' } })
    }
    save()
    await expectChangedNotice()
    expect(refused).toBe(true)
  })

  describe('前のログインの回に出した問い合わせの答えは捨てる', () => {
    const stale: readonly (readonly [string, () => Response])[] = [
      ['別の利用者', () => stateReply(held(jiro))],
      ['別の医療機関の同じ利用者ID の人', () => stateReply(held(elsewhere))],
      ['同じ利用者で、ロック中', () => stateReply(held(hanako, 'locked'))],
      ['401', expired],
    ]
    it.each(stale)('ログアウトしてログインし直した後に届いた答え：%s', async (_, answer) => {
      const { auth } = await hanakoTyping()
      const late = holdOnce(auth, 'GET', /^\/api\/auth\/session$/)
      back()
      await late.held()
      press('ログアウト')
      await logInAs(auth, held(hanako))
      await workspaceOf(hanako)
      await openAndType()
      await late.deliver(answer())
      expectStillTyping()
    })

    it.each(stale)('ロックを解いた後に届いた答え：%s', async (_, answer) => {
      const { auth } = await hanakoTyping()
      const late = holdOnce(auth, 'GET', /^\/api\/auth\/session$/)
      back()
      await late.held()
      press('ロック')
      await lockDialogOf(hanako)
      await reauthenticateAs(auth, held(hanako))
      await workspaceOf(hanako)
      await openAndType()
      await late.deliver(answer())
      expectStillTyping()
    })
  })
})
