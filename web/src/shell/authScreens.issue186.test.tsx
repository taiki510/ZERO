// #186 ログイン・ロック・パスワード変更の画面を画面の決まりに合わせた点の試験（UI-6-8、UI-6-9、UI-7-4、UI-6-4）。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ChangePasswordScreen } from './ChangePasswordScreen'
import { LockScreen } from './LockScreen'
import { LoginScreen } from './LoginScreen'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#186 認証まわりの画面', () => {
  it('ログイン画面：開いたとき最初の欄にフォーカスがあり、戻された理由は role="status" で出る（UI-7-4、UI-6-8）', () => {
    render(<LoginScreen onLoggedIn={() => {}} notice="セッションが終了しました" />)
    expect(document.activeElement).toBe(screen.getByLabelText('医療機関コード'))
    expect(screen.getByRole('status').textContent).toBe('お知らせセッションが終了しました')
  })

  it('ロック画面：開いたときパスワードの欄にフォーカスがある（UI-7-4）', () => {
    render(<LockScreen user={{ userId: 'u1', tenantCode: 't' }} reason="manual" onUnlocked={() => {}} onPasswordChangeRequired={() => {}} onSwitchUser={async () => {}} />)
    expect(document.activeElement).toBe(screen.getByLabelText('パスワード'))
  })

  it('パスワード変更：見出しは h1、条件が入力前から出ており、入力を表示する切り替えがある（UI-6-4）', () => {
    render(<ChangePasswordScreen user={{ userId: 'u1' }} onChanged={() => {}} onUnauthorized={() => {}} onUserSwitched={() => {}} />)
    expect(screen.getByRole('heading', { level: 1 })).toBeTruthy()
    const next = screen.getByLabelText('新しいパスワード')
    const rule = document.getElementById(next.getAttribute('aria-describedby') ?? '')
    expect(rule?.textContent).toContain('8〜128文字')
    expect(rule?.textContent).toContain('よく使われる単純なもの')
    expect(next.getAttribute('type')).toBe('password')
    fireEvent.click(screen.getByLabelText(/入力を表示する/))
    expect(next.getAttribute('type')).toBe('text')
    // 表示中はブラウザのスペルチェックで外部に送られないようにする。仮の値の欄は表示を切り替えない
    expect(next.getAttribute('spellcheck')).toBe('false')
    expect(next.getAttribute('autocapitalize')).toBe('none')
    expect(next.getAttribute('autocorrect')).toBe('off')
    expect(screen.getByLabelText(/いまのパスワード/).getAttribute('type')).toBe('password')
  })

  it('ロック画面：医療機関コードの欄があっても、開いたときパスワードの欄にフォーカスがある（UI-7-4）', () => {
    render(<LockScreen user={{ userId: 'u1' }} reason="manual" onUnlocked={() => {}} onPasswordChangeRequired={() => {}} onSwitchUser={async () => {}} />)
    expect(screen.getByLabelText('医療機関コード')).toBeTruthy()
    expect(document.activeElement).toBe(screen.getByLabelText('パスワード'))
  })

  it('パスワード変更：失敗は「エラー」の見出しつきの role="alert" で出て、条件の文は表示と同じ（UI-6-9、UI-8-3）', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 400 })))
    render(<ChangePasswordScreen user={{ userId: 'u1' }} onChanged={() => {}} onUnauthorized={() => {}} onUserSwitched={() => {}} />)
    fireEvent.change(screen.getByLabelText(/いまのパスワード/), { target: { value: 'oldpass1' } })
    fireEvent.change(screen.getByLabelText('新しいパスワード'), { target: { value: 'password1' } })
    fireEvent.click(screen.getByRole('button', { name: '変更する' }))
    const alert = await waitFor(() => screen.getByRole('alert'))
    expect(alert.textContent).toContain('エラー変更できませんでした。')
    expect(alert.textContent).toContain('よく使われる単純なもの')
  })
})
