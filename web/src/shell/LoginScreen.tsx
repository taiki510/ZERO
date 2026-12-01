// ログイン画面（NFR-001 の画面側、#93）。認証の処理そのものはサーバー（#83）。
import { useRef, useState, type FormEvent } from 'react'
import { login, UnauthorizedError, type Session } from '../auth/session'

/**
 * ログインに失敗したときの知らせ。利用者IDがないのか、パスワードが違うのかを分けて出さない
 * （利用者IDの有無を外から探れないようにするため）。
 */
export const loginFailedMessage = 'ログインできませんでした。利用者IDとパスワードを確かめてください。'
export const loginUnavailableMessage = 'ログインできませんでした。時間をおいてもう一度試してください。'

type Props = {
  onLoggedIn: (session: Session) => void
  /** 起動時にセッションを確かめられなかったときなどの知らせ。 */
  notice?: string
}

export function LoginScreen({ onLoggedIn, notice }: Props) {
  const [userId, setUserId] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  // 二重送信を防ぐ。state は次の描画まで変わらないので、同じ描画のうちに続けて送られても止まるよう ref でも持つ。
  // 誤ったパスワードが二重に送られると、失敗が続いたときのロック（NFR-003）の数え方が1回の操作で2つ進むため。
  const inFlight = useRef(false)

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current) return
    inFlight.current = true
    setSubmitting(true)
    setError(null)
    const entered = password
    // パスワードは送ったらすぐ画面の状態から消す。保存領域には書かない。
    setPassword('')
    try {
      const session = await login(userId, entered)
      onLoggedIn(session)
    } catch (e: unknown) {
      setError(e instanceof UnauthorizedError ? loginFailedMessage : loginUnavailableMessage)
      inFlight.current = false
      setSubmitting(false)
    }
  }

  return (
    <main className="login-screen">
      <h1>ZERO（試作・架空データ専用）</h1>
      <form onSubmit={(event) => void handleSubmit(event)} aria-label="ログイン">
        <h2>ログイン</h2>
        {notice !== undefined && <p>{notice}</p>}
        <p>
          <label htmlFor="login-user-id">利用者ID</label>
          <input
            id="login-user-id"
            name="username"
            autoComplete="username"
            required
            value={userId}
            onChange={(event) => setUserId(event.target.value)}
          />
        </p>
        <p>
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
        </p>
        {error !== null && <p role="alert">{error}</p>}
        <button type="submit" disabled={submitting}>
          ログイン
        </button>
      </form>
    </main>
  )
}
