// ログイン画面（NFR-001・NFR-002 の画面側、#93・#83）。認証の処理そのものはサーバー（#83）。
// 入力は医療機関コード・利用者ID・パスワード・ワンタイムコード（認証アプリの6桁）。
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { login, PasswordChangeRequiredError, type PendingUser, type Session } from '../auth/session'
import { loginErrorMessage } from './loginMessages'

type Props = {
  onLoggedIn: (session: Session) => void
  /** 管理者の再設定の後で、新しいパスワードを決める必要がある。 */
  onPasswordChangeRequired?: (user: PendingUser) => void
  /** 起動時にセッションを確かめられなかったときなどの知らせ。 */
  notice?: string
}

export function LoginScreen({ onLoggedIn, onPasswordChangeRequired, notice }: Props) {
  const [tenantCode, setTenantCode] = useState('')
  const [userId, setUserId] = useState('')
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  // 二重送信を防ぐ。state は次の描画まで変わらないので、同じ描画のうちに続けて送られても止まるよう ref でも持つ。
  // 誤ったパスワードが二重に送られると、失敗が続いたときのロック（NFR-003）の数え方が1回の操作で2つ進むため。
  const inFlight = useRef(false)
  // 開いたときは最初の空いている欄（医療機関コード）にフォーカスを置く（UI-7-4）。
  const firstField = useRef<HTMLInputElement>(null)
  useEffect(() => {
    firstField.current?.focus()
  }, [])

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current) return
    inFlight.current = true
    setSubmitting(true)
    setError(null)
    const entered = password
    const enteredCode = code
    // パスワードとワンタイムコードは送ったらすぐ画面の状態から消す。保存領域には書かない。
    setPassword('')
    setCode('')
    try {
      const session = await login({ tenantCode, userId, password: entered, secondFactorCode: enteredCode })
      onLoggedIn(session)
    } catch (e: unknown) {
      if (e instanceof PasswordChangeRequiredError && onPasswordChangeRequired !== undefined) {
        onPasswordChangeRequired(e.user)
        return
      }
      setError(loginErrorMessage(e))
      inFlight.current = false
      setSubmitting(false)
    }
  }

  return (
    <main className="login-screen">
      <h1>ZERO（試作・架空データ専用）</h1>
      <form onSubmit={(event) => void handleSubmit(event)} aria-label="ログイン">
        <h2>ログイン</h2>
        {notice !== undefined && (
          <div className="notice" role="status">
            {notice}
          </div>
        )}
        <div className="field">
          <label htmlFor="login-tenant-code">医療機関コード</label>
          <input
            id="login-tenant-code"
            ref={firstField}
            name="organization"
            autoComplete="organization"
            value={tenantCode}
            onChange={(event) => setTenantCode(event.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="login-user-id">利用者ID</label>
          <input
            id="login-user-id"
            name="username"
            autoComplete="username"
            required
            value={userId}
            onChange={(event) => setUserId(event.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="login-password">パスワード</label>
          <input
            id="login-password"
            name="password"
            type="password"
            autoComplete="current-password"
            required
            value={password}
            onChange={(event) => setPassword(event.target.value)}
          />
        </div>
        <div className="field">
          <label htmlFor="login-code">ワンタイムコード</label>
          <input
            id="login-code"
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
          ログイン
        </button>
      </form>
    </main>
  )
}
