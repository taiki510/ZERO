// 新しいパスワードを決める画面（NFR-006 の2、#83）。管理者がパスワードを再設定した後の最初のログインでは、
// 本人が新しいパスワードを決めるまで、ほかの操作はできない（サーバーが業務のAPIを拒む）。
// 新しいパスワードは本人だけが入力する。管理者に渡された仮の値は、ここで「いまのパスワード」として入れる。
import { useRef, useState, type FormEvent } from 'react'
import { changePassword, fetchSessionState, UnauthorizedError, type PendingUser, type Session } from '../auth/session'

export const changePasswordFailedMessage =
  '変更できませんでした。いまのパスワードと、新しいパスワードの条件（8文字以上で英字と数字を含む、利用者ID・氏名を含まない）を確かめてください。'

type Props = {
  user: PendingUser
  onChanged: (session: Session) => void
  onUnauthorized: () => void
}

export function ChangePasswordScreen({ user, onChanged, onUnauthorized }: Props) {
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const inFlight = useRef(false)

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current) return
    inFlight.current = true
    setSubmitting(true)
    setError(null)
    const enteredCurrent = current
    const enteredNext = next
    // パスワードは送ったらすぐ画面の状態から消す。保存領域には書かない。
    setCurrent('')
    setNext('')
    try {
      await changePassword(enteredCurrent, enteredNext)
    } catch {
      setError(changePasswordFailedMessage)
      inFlight.current = false
      setSubmitting(false)
      return
    }

    try {
      const server = await fetchSessionState()
      if (server.kind === 'active') {
        onChanged(server.session)
        return
      }
      setError(changePasswordFailedMessage)
    } catch (e: unknown) {
      if (e instanceof UnauthorizedError) {
        onUnauthorized()
        return
      }
      setError(changePasswordFailedMessage)
    }
    inFlight.current = false
    setSubmitting(false)
  }

  return (
    <main className="login-screen">
      <form onSubmit={(event) => void handleSubmit(event)} aria-label="パスワードの変更">
        <h2>新しいパスワードを決めてください</h2>
        <p>利用者：{user.userId}</p>
        <p>
          <label htmlFor="change-current">いまのパスワード（管理者から伝えられた仮の値）</label>
          <input
            id="change-current"
            type="password"
            autoComplete="current-password"
            required
            value={current}
            onChange={(event) => setCurrent(event.target.value)}
          />
        </p>
        <p>
          <label htmlFor="change-next">新しいパスワード</label>
          <input
            id="change-next"
            type="password"
            autoComplete="new-password"
            required
            value={next}
            onChange={(event) => setNext(event.target.value)}
          />
        </p>
        {error !== null && <p role="alert">{error}</p>}
        <button type="submit" disabled={submitting}>
          変更する
        </button>
      </form>
    </main>
  )
}
