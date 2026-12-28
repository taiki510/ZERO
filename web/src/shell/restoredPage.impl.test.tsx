// #1402（リスクA）の実装で決めた動きの試験（web-shell.md 2.3節）。受入テスト（restoredPage.acceptance.test.tsx）が決めていない所だけを確かめる。
//   - 離れる時点で見えなくする。復元の知らせだけが来ても見えなくする
//   - 同じ利用者なら、患者・入力・窓・フォーカスがそのまま戻る。別の利用者なら、その人の業務画面に切り替えずに知らせる
//   - 見えない間は、後から出た窓も見えず、キーの操作も動かない
//   - ロック中に離れたら、サーバーがどう答えても再認証なしでは解けない（#1408 の実装前の確かめの申し送り）
// 架空の利用者・医療機関・患者だけを使う。
import { act, cleanup, fireEvent, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import {
  elsewhere, expectChangedNotice, expectExpiredNotice, expectNothingLeft, expectStillTyping, hanako, hanakoTyping, held, holdOnce, jiro, logInAs, loginForm, logOut, passwordForm, press, reauthenticateAs, settle, stateReply, workspace, workspaceOf,
  type Kind,
} from '../auth/userSwitchKit.test'
import { lostOnLockText } from '../questionnaires/text'

afterEach(cleanup)

const send = (type: 'pagehide' | 'pageshow', persisted = true) => act(() => void window.dispatchEvent(Object.defineProperty(new Event(type), 'persisted', { value: persisted })))
const checking = () => screen.queryByText('ログインの状態を確かめています…')
const lockDialog = () => screen.queryByRole('dialog', { name: '画面ロック' })
/** 書きかけの欄。見えなくても DOM にはあるので、id でなく値で探す。 */
const box = () => [...document.querySelectorAll('input')].find((e) => e.value.includes('だるい'))
const visibilityOf = (e: Element | undefined | null) => (e ? getComputedStyle(e).visibility : 'ない')
const expectVeiled = () => {
  expect(visibilityOf(box()), '書きかけが見えている').toBe('hidden')
  expect(visibilityOf(checking())).toBe('visible')
}
const expectShownAgain = () => {
  expectStillTyping()
  expect(visibilityOf(box())).toBe('visible')
  expect(checking()).toBeNull()
  expect(document.body.style.visibility).toBe('')
}

describe('#1402 受入条件1〜3（NFR-012・HZ-112）：離れるときに見えなくし、復元されたら、同じ利用者と確かめてから見せる', () => {
  it('記憶に入って離れた時点で、もう見えない（visibility で見る。描かれる絵は見ない）。尋ねるのは復元されてから', async () => {
    const { auth } = await hanakoTyping()
    const before = auth.server.calls.length
    send('pagehide')
    expectVeiled()
    await settle()
    expectVeiled()
    expect(auth.server.calls.slice(before).map((c) => c.path)).toEqual([])
  })

  it('離れるときの知らせ（pagehide）が来ないまま復元されても、その場で見えなくする', async () => {
    await hanakoTyping()
    send('pageshow')
    expectVeiled()
    await settle()
    expectShownAgain()
  })

  it('同じ利用者なら、患者も入力もフォーカスも元のまま戻る。1回だけ尋ね、ページは読み込み直さない', async () => {
    const { auth, reloadPage } = await hanakoTyping()
    const asked = () => auth.server.calls.filter((c) => c.path === '/api/auth/session').length
    const before = asked()
    act(() => box()!.focus())
    send('pagehide')
    act(() => box()!.blur()) // 見えなくなった欄からは、ブラウザがフォーカスを外す（jsdom は外さないので真似る）
    send('pageshow')
    await settle()
    expectShownAgain()
    expect(document.activeElement).toBe(box())
    expect(asked()).toBe(before + 1)
    expect(reloadPage).not.toHaveBeenCalled()
  })

  it('同じ利用者なら、開いていた窓も戻る', async () => {
    await hanakoTyping()
    press('ログアウト')
    const title = screen.getByRole('dialog').textContent
    send('pagehide')
    expect(screen.queryByRole('dialog')).toBeNull()
    send('pageshow')
    await settle()
    expect(screen.getByRole('dialog').textContent).toBe(title)
  })

  it('見えない間は、後から body の直下に出た窓も見えず、F2 も動かない。戻った後は F2 で「患者を探す」に移ろうとする', async () => {
    const { auth } = await hanakoTyping()
    send('pagehide')
    const ask = holdOnce(auth, 'GET', /^\/api\/auth\/session$/)
    send('pageshow')
    const late = document.createElement('div')
    late.textContent = '後から出た窓'
    document.body.append(late)
    try {
      expect(visibilityOf(late)).toBe('hidden')
      fireEvent.keyDown(document.body, { key: 'F2' })
      await ask.held()
      await ask.deliver(stateReply(auth.held))
      expectShownAgain()
      expect(screen.queryByRole('dialog')).toBeNull()
      fireEvent.keyDown(document.body, { key: 'F2' })
      expect(screen.getByRole('dialog')).toBeDefined() // 書きかけがあるので、移る前の確かめ
    } finally {
      late.remove()
    }
  })

  it('離れている間に同じ利用者がサーバーの側でロックされていたら、ロック画面になり、再認証の後に、入力が消えたことを知らせる', async () => {
    const { auth } = await hanakoTyping()
    send('pagehide')
    auth.held = held(hanako, 'locked')
    send('pageshow')
    await settle()
    expect(visibilityOf(lockDialog())).toBe('visible')
    expectNothingLeft()
    await reauthenticateAs(auth, held(hanako))
    await workspaceOf(hanako)
    expect(screen.getByText(lostOnLockText)).toBeDefined()
  })

  it('別の利用者がログインしていたら、その人の業務画面に切り替えず、ログイン画面で知らせる', async () => {
    const { auth, reloadPage } = await hanakoTyping()
    send('pagehide')
    auth.held = held(jiro)
    send('pageshow')
    await settle()
    await expectChangedNotice()
    expect(visibilityOf(await loginForm())).toBe('visible')
    expect(reloadPage).not.toHaveBeenCalled()
  })

  it('ログアウト・失効していたら、セッションが終了したことを知らせる', async () => {
    const { auth } = await hanakoTyping()
    send('pagehide')
    auth.held = null
    send('pageshow')
    await settle()
    await expectExpiredNotice()
  })

  it('サーバーに届かなければ、入力ごと捨てて、ログイン画面で接続できなかったことを知らせる（起動時と同じ）', async () => {
    const { auth } = await hanakoTyping()
    auth.before = () => Promise.reject(new TypeError('通信の失敗'))
    send('pagehide')
    send('pageshow')
    await settle()
    expect(within(await loginForm()).getByText(/サーバーに接続できませんでした/)).toBeDefined()
    expectNothingLeft()
  })

  it('記憶に入らずに離れるとき（persisted が false）は、何も変えない', async () => {
    await hanakoTyping()
    send('pagehide', false)
    expectShownAgain()
  })

  it('新しいパスワードの画面で離れ、別の利用者がログインしていたら、ログイン画面で知らせる', async () => {
    const { auth } = await hanakoTyping()
    auth.held = held(hanako, 'passwordChange')
    act(() => void window.dispatchEvent(new Event('focus')))
    await settle()
    expect(passwordForm()).not.toBeNull()
    send('pagehide')
    expect(passwordForm()).toBeNull()
    auth.held = held(jiro)
    send('pageshow')
    await settle()
    await expectChangedNotice()
  })

  it('ログイン画面で離れたら、そのまま。知らせも消えない', async () => {
    await hanakoTyping()
    logOut()
    const form = await loginForm()
    send('pagehide')
    send('pageshow')
    await settle()
    expect(within(form).getByText('ログアウトしました。')).toBeDefined()
  })

  it('別の利用者がログインして読み込み直しを待つ間に離れても、復元されたらもう一度読み込み直す（確かめている表示で止まらない）', async () => {
    const { auth, reloadPage } = await hanakoTyping()
    logOut()
    await logInAs(auth, held(jiro))
    expect(reloadPage).toHaveBeenCalledTimes(1)
    send('pagehide')
    send('pageshow')
    expect(reloadPage).toHaveBeenCalledTimes(2)
    expect(workspace()).toBeNull()
  })
})

describe('#1402（NFR-012・HZ-112）：ロック中に離れて復元されても、再認証なしでは解けない', () => {
  /** ロックを押したが、サーバーには届いていない（サーバーのセッションは業務画面に進めるまま）。 */
  async function lockedOnlyHere() {
    const kit = await hanakoTyping()
    kit.auth.before = (c) => (c.path === '/api/auth/lock' ? new Response('', { status: 503 }) : undefined)
    press('ロック')
    await settle()
    expect(lockDialog()).not.toBeNull()
    expect(kit.auth.held, '準備：サーバーはロックを知らない').toEqual(held(hanako))
    const asked = () => kit.auth.server.calls.filter((c) => c.path === '/api/auth/session').length
    return { ...kit, asked }
  }

  it('サーバーが「業務画面に進める花子」と答えても、ロックのまま。再認証すると業務画面に戻る', async () => {
    const { auth, reloadPage, asked } = await lockedOnlyHere()
    const before = asked()
    send('pagehide')
    expect(lockDialog()).not.toBeNull()
    send('pageshow')
    expect(lockDialog()).not.toBeNull()
    await settle()
    expect(asked(), '復元の後に、利用者を尋ね直していない').toBe(before + 1)
    expect(lockDialog()).not.toBeNull()
    expect(workspace()).toBeNull()
    expectNothingLeft()
    expect(reloadPage).not.toHaveBeenCalled()
    await reauthenticateAs(auth, held(hanako))
    await workspaceOf(hanako)
  })

  it.each<[string, () => Response | Promise<Response>]>([
    ['サーバーに届かない', () => Promise.reject(new TypeError('通信の失敗'))],
    ['サーバーの障害（500）', () => new Response('', { status: 500 })],
  ])('確かめられなくても（%s）、ロックのまま', async (_, answer) => {
    const { auth } = await lockedOnlyHere()
    auth.before = (c) => (c.path === '/api/auth/session' ? answer() : undefined)
    send('pagehide')
    send('pageshow')
    await settle()
    expect(lockDialog()).not.toBeNull()
    expect(workspace()).toBeNull()
  })

  it('確かめている間に画面がロックしたら（サーバーには届いていない）、後から「業務画面に進める花子」と届いても、ロックのまま', async () => {
    const { auth } = await hanakoTyping()
    auth.before = (c) => (c.path === '/api/auth/lock' ? new Response('', { status: 503 }) : undefined)
    const lock = screen.getByRole('button', { name: 'ロック' })
    const ask = holdOnce(auth, 'GET', /^\/api\/auth\/session$/)
    send('pagehide')
    send('pageshow')
    await ask.held()
    fireEvent.click(lock)
    expect(visibilityOf(lockDialog())).toBe('visible')
    await settle() // ロックの後の問い合わせの答えは、先に届いている
    await ask.deliver(stateReply(held(hanako)))
    expect(lockDialog()).not.toBeNull()
    expect(workspace()).toBeNull()
    expectNothingLeft()
  })

  it.each<[string, Session, Kind]>([['別の利用者', jiro, 'active'], ['別の医療機関の同じ利用者ID の人', elsewhere, 'locked']])('離れている間に%sがログインしていたら、ログイン画面になる', async (_, who, kind) => {
    const { auth } = await lockedOnlyHere()
    send('pagehide')
    auth.held = held(who, kind)
    send('pageshow')
    await settle()
    await expectChangedNotice()
    expect(auth.held).toEqual(held(who, kind))
  })

  it('離れている間にログアウト・失効していたら、ログイン画面になる', async () => {
    const { auth } = await lockedOnlyHere()
    send('pagehide')
    auth.held = null
    send('pageshow')
    await settle()
    await expectExpiredNotice()
  })
})
