// 離席時の自動ロックの画面（NFR-012 の画面側、#93）。
//
// ロック中は業務画面を描かない（患者情報を画面から消す。NFR-012 の1）。キー入力やマウスでは解けず、
// ロックした利用者が再認証したときだけ戻る。別の利用者に替わるときは、前の利用者の画面の状態を
// 引き継がず、ログイン画面から始める（NFR-012 の3）。
import { useState, type FormEvent } from 'react'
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

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (submitting) return
    setSubmitting(true)
    setError(null)
    const entered = password
    setPassword('')
    try {
      onUnlocked(await login(session.userId, entered))
    } catch (e: unknown) {
      setError(e instanceof UnauthorizedError ? loginFailedMessage : loginUnavailableMessage)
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
