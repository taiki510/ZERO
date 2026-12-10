// 離席時の自動ロックの画面（NFR-012 の画面側、#93・#83）。
//
// ロック中は業務画面を描かない（患者情報を画面から消す。NFR-012 の1）。この画面の中では、キー入力や
// マウスでは解けず、ロックした利用者の再認証（パスワードとワンタイムコード）が成功すると業務画面に戻る。
// ロックの強制はサーバーのセッションにある（#83）。再読み込みや別のタブで開き直しても、サーバーがロック中と答えるので
// この画面に戻る（docs/specs/web-shell.md 2.1節、authentication.md 3.3節）。
// 「別の利用者でログインする」はログアウトのAPIでサーバーのセッションを終えてからログイン画面に移る（NFR-012 の3）。
// 終えたことを確かめられなければ、ログイン画面に移らずに知らせる。
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { login, type PendingUser, type Session } from '../auth/session'
import { loginErrorMessage } from './loginMessages'

export const switchUserFailedMessage = 'ログアウトできませんでした。もう一度押してください。'

type Props = {
  /** ロックした利用者。再認証はこの利用者IDと医療機関コードで行う。 */
  user: PendingUser & { readonly displayName?: string }
  onUnlocked: (session: Session) => void
  /** サーバーのセッションを終える。失敗したら例外にする（ログイン画面に移らない）。 */
  onSwitchUser: () => Promise<void>
  /**
   * ロックした理由（#185）。画面の文を分け、自分で押したのに「操作がなかったため」と出さない。
   * 'idle' は無操作の自動ロック、'manual' は帯1の「ロック」、'server' はサーバーがロック中と答えたとき
   * （再読み込み・別のタブ・業務の API の 403 の後。どちらの理由でロックしたかは画面には分からない）。
   */
  reason: LockReason
}

export type LockReason = 'idle' | 'manual' | 'server'

const lockMessages: Readonly<Record<LockReason, string>> = {
  idle: '一定の時間、操作がなかったため、画面をロックしました。続けるには再認証してください。',
  manual: '画面をロックしました。続けるには再認証してください。',
  server: 'この画面はロックされています。続けるには再認証してください。',
}

export function LockScreen({ user, onUnlocked, onSwitchUser, reason }: Props) {
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [tenantCode, setTenantCode] = useState(user.tenantCode ?? '')
  const [error, setError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  // 二重送信を防ぐ。state は次の描画まで変わらないので、同じ描画のうちに続けて送られても止まるよう ref でも持つ。
  // 誤ったパスワードが二重に送られると、失敗が続いたときのロック（NFR-005）の数え方が1回の操作で2つ進むため。
  const inFlight = useRef(false)
  // 「別の利用者でログインする」の二度押しで、ログアウトのAPIを二度呼ばない。
  const switching = useRef(false)
  // 開いたときはパスワードの欄にフォーカスを置く（UI-7-4）。
  const passwordField = useRef<HTMLInputElement>(null)
  useEffect(() => {
    passwordField.current?.focus()
  }, [])

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current || switching.current) return
    inFlight.current = true
    setSubmitting(true)
    setError(null)
    const entered = password
    const enteredCode = code
    setPassword('')
    setCode('')
    try {
      onUnlocked(await login({ tenantCode, userId: user.userId, password: entered, secondFactorCode: enteredCode }))
    } catch (e: unknown) {
      setError(loginErrorMessage(e))
      inFlight.current = false
      setSubmitting(false)
    }
  }

  async function handleSwitchUser() {
    if (switching.current || inFlight.current) return
    switching.current = true
    setSubmitting(true)
    setError(null)
    try {
      await onSwitchUser()
    } catch {
      setError(switchUserFailedMessage)
      switching.current = false
      setSubmitting(false)
    }
  }

  return (
    <main className="lock-screen">
      <div role="dialog" aria-modal="true" aria-labelledby="lock-title">
        <h1 id="lock-title">画面ロック</h1>
        <p>{lockMessages[reason]}</p>
        <p>
          利用者：{user.displayName !== undefined && user.displayName !== '' ? `${user.displayName}（${user.userId}）` : user.userId}
        </p>
        <form onSubmit={(event) => void handleSubmit(event)}>
          {user.tenantCode === undefined && (
            <div className="field">
              <label htmlFor="lock-tenant-code">医療機関コード</label>
              <input
                id="lock-tenant-code"
                name="organization"
                autoComplete="organization"
                value={tenantCode}
                onChange={(event) => setTenantCode(event.target.value)}
              />
            </div>
          )}
          <div className="field">
            <label htmlFor="lock-password">パスワード</label>
            <input
              id="lock-password"
              ref={passwordField}
              name="password"
              type="password"
              autoComplete="current-password"
              required
              value={password}
              onChange={(event) => setPassword(event.target.value)}
            />
          </div>
          <div className="field">
            <label htmlFor="lock-code">ワンタイムコード</label>
            <input
              id="lock-code"
              name="one-time-code"
              autoComplete="one-time-code"
              inputMode="numeric"
              value={code}
              onChange={(event) => setCode(event.target.value)}
            />
          </div>
          {error !== null && (
            <div className="notice notice-error" role="alert">
              {error}
            </div>
          )}
          <button type="submit" className="primary" disabled={submitting}>
            再認証
          </button>
        </form>
        <div className="switch-user">
          <button type="button" className="link-button" onClick={() => void handleSwitchUser()}>
            別の利用者でログインする
          </button>
        </div>
      </div>
    </main>
  )
}
