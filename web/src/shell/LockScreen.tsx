// 離席時の自動ロックの画面（NFR-012 の画面側、#93）。
//
// ロック中は業務画面を描かない（患者情報を画面から消す。NFR-012 の1）。この画面の中では、キー入力や
// マウスでは解けず、再認証が成功すると業務画面に戻る。別の利用者に替わるときは、前の利用者の画面の
// 状態を引き継がず、ログイン画面から始める（NFR-012 の3）。
//
// 限界：ロックは画面のメモリの中の状態だけで、サーバーのセッションは有効なまま。ページの再読み込みや
// 別のタブで開き直すと、起動時のセッションの問い合わせが通り、再認証なしで業務画面に戻る。
// 「別の利用者でログインする」も、いまは画面の状態を捨てるだけで、サーバーのセッションを終わらせない。
// ロックの強制はサーバー（#83）で行う。#83 に渡す事項は docs/specs/web-shell.md 3節。
import { useRef, useState, type FormEvent } from 'react'
import { login, UnauthorizedError, type Session } from '../auth/session'
import { loginFailedMessage, loginUnavailableMessage } from './LoginScreen'

type Props = {
  /** ロックした利用者。再認証はこの利用者IDで行う。 */
  session: Session
  onUnlocked: (session: Session) => void
  onSwitchUser: () => void
}

export function LockScreen({ session, onUnlocked, onSwitchUser }: Props) {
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
    setPassword('')
    try {
      onUnlocked(await login(session.userId, entered))
    } catch (e: unknown) {
      setError(e instanceof UnauthorizedError ? loginFailedMessage : loginUnavailableMessage)
      inFlight.current = false
      setSubmitting(false)
    }
  }

  return (
    <main className="lock-screen">
      <div role="dialog" aria-modal="true" aria-labelledby="lock-title">
        <h1 id="lock-title">画面ロック</h1>
        <p>一定の時間、操作がなかったため、画面をロックしました。続けるには再認証してください。</p>
        <p>利用者：{session.displayName}（{session.userId}）</p>
        <form onSubmit={(event) => void handleSubmit(event)}>
          <p>
            <label htmlFor="lock-password">パスワード</label>
            <input
              id="lock-password"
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
            再認証
          </button>
        </form>
        <p>
          <button type="button" onClick={onSwitchUser}>
            別の利用者でログインする
          </button>
        </p>
      </div>
    </main>
  )
}
