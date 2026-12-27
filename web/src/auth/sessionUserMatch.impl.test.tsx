// #1287 の2つ目のPRで、実装の担当が決めた細かい分かれ（docs/specs/session-user-match.md 4節）。受入テスト（sessionUserMatch.acceptance.test.tsx）が見ていない場面だけ。
// 架空の利用者・医療機関・患者だけを使う。
import { screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  expectChangedNotice, expectNothingLeft, expectStillTyping, expired, hanako, hanakoTyping, held, holdOnce, jiro, lockDialogOf, logInAs, logOut, loginForm, openAndType, passwordForm, press,
  reauthenticateAs, workspaceOf,
} from './userSwitchKit.test'

describe('#1287 前のログインの回に送った要求の、type のない 401（前のセッションの失効）', () => {
  // main に前からあった不具合（PR #1289 の臨床安全「既存の問題」）：遅れて届くと、ログインし直した後の正しい画面がログイン画面に戻り、入力が消える（HZ-110）。
  it.each([
    ['操作の知らせ（App が受ける 401）', 'POST', /^\/api\/auth\/activity$/],
    ['業務の読み（業務画面が受ける 401）', 'GET', /^\/api\/encounters\/e-1\/questionnaire$/],
  ] as const)('本人がロックを解いた後に届いても、画面も入力も残る：%s', async (_, method, path) => {
    const { auth, reloadPage } = await hanakoTyping()
    const late = holdOnce(auth, method, path)
    if (method === 'POST') window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }))
    else press('読み直す')
    await late.held()
    press('ロック')
    await lockDialogOf(hanako)
    await reauthenticateAs(auth, held(hanako))
    await workspaceOf(hanako)
    await openAndType()
    await late.deliver(expired())
    expectStillTyping()
    expect(reloadPage).not.toHaveBeenCalled()
  })
})

describe('#1287 ログアウトの応答を待つ間に、利用者が替わったと分かった', () => {
  it('後から届いた 204 が、「利用者が替わった」の知らせを「ログアウトしました」に上書きしない', async () => {
    const { auth } = await hanakoTyping()
    const late = holdOnce(auth, 'POST', /^\/api\/auth\/logout$/)
    logOut()
    await late.held()
    auth.held = held(jiro)
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' })) // 操作の知らせが断られる
    await expectChangedNotice()
    await late.deliver(new Response(null, { status: 204 }))
    await expectChangedNotice()
  })

  it('本人がログインし直した後に届いた 204 で、ログイン画面に戻らず、入力が残る', async () => {
    const { auth } = await hanakoTyping()
    const late = holdOnce(auth, 'POST', /^\/api\/auth\/logout$/)
    logOut()
    await late.held()
    auth.held = held(jiro)
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }))
    await expectChangedNotice()
    await logInAs(auth, held(hanako))
    await workspaceOf(hanako)
    await openAndType()
    await late.deliver(new Response(null, { status: 204 }))
    expectStillTyping()
  })
})

describe('#1287 ロック画面の再認証が 403（新しいパスワードが要る）', () => {
  it('同じ利用者なら、ログイン画面から入ったときと同じく新しいパスワードの画面になる。「ログインできませんでした」と出さず、読み込み直さない', async () => {
    const { auth, reloadPage } = await hanakoTyping()
    press('ロック')
    await lockDialogOf(hanako)
    await reauthenticateAs(auth, held(hanako, 'passwordChange'))
    await waitFor(() => expect(passwordForm()).not.toBeNull())
    expect(passwordForm()!.textContent).toContain(hanako.userId)
    expect(screen.queryByRole('alert')).toBeNull()
    expect(reloadPage).not.toHaveBeenCalled()
    expectNothingLeft()
  })
})

describe('#1287 「利用者が替わった」の知らせは、終えたときの1回だけ', () => {
  it('本人がログインし直してからログアウトすると、「ログアウトしました」だけが出る', async () => {
    const { auth } = await hanakoTyping()
    auth.held = held(jiro)
    press('ロック')
    await expectChangedNotice()
    await logInAs(auth, held(hanako))
    await workspaceOf(hanako)
    press('ログアウト')
    const form = await loginForm()
    expect(within(form).getByRole('status').textContent).toBe('お知らせログアウトしました。')
  })
})
