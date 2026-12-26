// ログイン画面（NFR-001・NFR-002 の画面側、#93・#83）。認証の処理そのものはサーバー（#83）。
// 入力は医療機関コード・利用者ID・パスワード・ワンタイムコード（認証アプリの6桁）。
import { Button, Notice, TextField } from '../ui'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { login, PasswordChangeRequiredError, type PendingUser, type Session } from '../auth/session'
import { AuthFrame } from './AuthFrame'
import styles from './AuthFrame.module.css'
import { loginErrorMessage } from './loginMessages'
import { useFocusAfterFailure } from './useFocusAfterFailure'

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
  const passwordField = useRef<HTMLInputElement>(null)
  const codeField = useRef<HTMLInputElement>(null)
  const focusAfterFailure = useFocusAfterFailure()
  useEffect(() => {
    firstField.current?.focus()
  }, [])

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current) return
    inFlight.current = true
    const origin = document.activeElement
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
      focusAfterFailure({ origin, target: passwordField, cleared: [passwordField, codeField] })
    }
  }

  return (
    <AuthFrame productAsHeading>
      <form className={styles.card} onSubmit={(event) => void handleSubmit(event)} aria-label="ログイン">
        <h2 className={styles.subtitle}>ログイン</h2>
        {notice !== undefined && (
          // お知らせの部品は読み上げの役割を持たないので、包んで知らせる（UI-6-8）
          <div role="status">
            <Notice kind="info">{notice}</Notice>
          </div>
        )}
        <TextField
          label="医療機関コード"
          fill
          numeric
          className={styles.input}
          ref={firstField}
          name="organization"
          autoComplete="organization"
          value={tenantCode}
          onChange={(event) => setTenantCode(event.target.value)}
        />
        <TextField
          label="利用者ID"
          fill
          numeric
          className={styles.input}
          name="username"
          autoComplete="username"
          required
          value={userId}
          onChange={(event) => setUserId(event.target.value)}
        />
        <TextField
          label="パスワード"
          fill
          className={styles.input}
          ref={passwordField}
          name="password"
          type="password"
          autoComplete="current-password"
          required
          value={password}
          onChange={(event) => setPassword(event.target.value)}
        />
        <TextField
          label="ワンタイムコード"
          fill
          numeric
          className={styles.input}
          ref={codeField}
          name="one-time-code"
          autoComplete="one-time-code"
          inputMode="numeric"
          value={code}
          onChange={(event) => setCode(event.target.value)}
        />
        {error !== null && <Notice kind="error">{error}</Notice>}
        <div className={styles.actions}>
          <Button type="submit" variant="primary" busy={submitting} busyText="ログインしています…">
            ログイン
          </Button>
        </div>
      </form>
    </AuthFrame>
  )
}
