// #186 ログイン・ロック・パスワード変更の画面を画面の決まりに合わせた点の試験（UI-6-8、UI-6-9、UI-7-4、UI-6-4）。
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { ChangePasswordScreen } from './ChangePasswordScreen'
import { LockScreen } from './LockScreen'
import { LoginScreen } from './LoginScreen'

afterEach(cleanup)

describe('#186 認証まわりの画面', () => {
  it('ログイン画面：開いたとき最初の欄にフォーカスがあり、戻された理由は role="status" で出る（UI-7-4、UI-6-8）', () => {
    render(<LoginScreen onLoggedIn={() => {}} notice="セッションが終了しました" />)
    expect(document.activeElement).toBe(screen.getByLabelText('医療機関コード'))
    expect(screen.getByRole('status').textContent).toBe('セッションが終了しました')
  })

  it('ロック画面：開いたときパスワードの欄にフォーカスがある（UI-7-4）', () => {
    render(<LockScreen user={{ userId: 'u1', tenantCode: 't' }} reason="manual" onUnlocked={() => {}} onSwitchUser={async () => {}} />)
    expect(document.activeElement).toBe(screen.getByLabelText('パスワード'))
  })

  it('パスワード変更：見出しは h1、条件が入力前から出ており、入力を表示する切り替えがある（UI-6-4）', () => {
    render(<ChangePasswordScreen user={{ userId: 'u1' }} onChanged={() => {}} onUnauthorized={() => {}} />)
    expect(screen.getByRole('heading', { level: 1 })).toBeTruthy()
    const next = screen.getByLabelText('新しいパスワード')
    expect(next.getAttribute('aria-describedby')).toBe('change-next-rule')
    expect(document.getElementById('change-next-rule')?.textContent).toContain('8文字以上')
    expect(next.getAttribute('type')).toBe('password')
    fireEvent.click(screen.getByLabelText(/入力を表示する/))
    expect(next.getAttribute('type')).toBe('text')
    // 表示中はブラウザのスペルチェックで外部に送られないようにする。仮の値の欄は表示を切り替えない
    expect(next.getAttribute('spellcheck')).toBe('false')
    expect(next.getAttribute('autocapitalize')).toBe('none')
    expect(next.getAttribute('autocorrect')).toBe('off')
    expect(screen.getByLabelText(/いまのパスワード/).getAttribute('type')).toBe('password')
  })
})
