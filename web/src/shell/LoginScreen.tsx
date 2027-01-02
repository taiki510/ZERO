// ログイン画面（NFR-001・NFR-002 の画面側、#93・#83）。認証の処理そのものはサーバー（#83）。
// 入力は医療機関コード・利用者ID・パスワード・ワンタイムコード（認証アプリの6桁）。
import { Button, Notice, TextField } from '../ui'
import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { login, PasswordChangeRequiredError, type PendingUser, type Session } from '../auth/session'
import { AuthFrame } from './AuthFrame'
import styles from './AuthFrame.module.css'
import { LoginFailureNotice } from './LoginFailureNotice'
import { loginFailureOf, type LoginFailure } from './loginMessages'
import { useFocusAfterFailure } from './useFocusAfterFailure'

type Props = {
  onLoggedIn: (session: Session) => void
  /** 管理者の再設定の後で、新しいパスワードを決める必要がある。 */
  onPasswordChangeRequired?: (user: PendingUser) => void
  /** 起動時にセッションを確かめられなかったときなどの知らせ。 */
  notice?: string
  /** 別のタブで別の利用者がログインしたため、前の画面を終えた（docs/specs/session-user-match.md 4.2）。知らせの文はどこから来ても同じ。 */
  userSwitched?: boolean
}

/** 利用者が替わったときの知らせ（文言と段落は、#1287 の【画面の設計】）。1366×660 で［ログイン］まで見える長さなので、変えるときは測り直す。 */
const userSwitchedParagraphs = [
  '別のタブで別の利用者がログインし、この画面は終わり、保存していない入力は消えました。',
  'ここでログインすると、その人の画面も終わり、保存していない入力が消えます。まだ使っていれば、先に保存を頼んでください。',
  '直前の操作（登録・確定・印刷など）は、やり直す前に済んだか確かめてください。',
]

export function LoginScreen({ onLoggedIn, onPasswordChangeRequired, notice, userSwitched = false }: Props) {
  const [tenantCode, setTenantCode] = useState('')
  const [userId, setUserId] = useState('')
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [error, setError] = useState<LoginFailure | null>(null)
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
  // 知らせと誤りが両方出ると、低い画面（1366×660）では誤りの文と［ログイン］が下に切れるので、見えるまで送る。
  // フォーカスを移した後に送る（この順に書く。useFocusAfterFailure も同じ描画の後に働く）。
  const actionsRow = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    if (error !== null) actionsRow.current?.scrollIntoView?.({ block: 'nearest' })
  }, [error])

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
      setError(loginFailureOf(e))
      inFlight.current = false
      setSubmitting(false)
      focusAfterFailure({ origin, target: passwordField, cleared: [passwordField, codeField] })
    }
  }

  return (
    <AuthFrame productAsHeading>
      <form className={styles.card} onSubmit={(event) => void handleSubmit(event)} aria-label="ログイン">
        <h2 className={styles.subtitle}>ログイン</h2>
        {userSwitched && (
          <Notice kind="warning">
            <div className={styles.paragraphs}>
              {userSwitchedParagraphs.map((text) => (
                <p key={text}>{text}</p>
              ))}
            </div>
          </Notice>
        )}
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
        {error !== null && <LoginFailureNotice failure={error} />}
        <div className={styles.actions} ref={actionsRow}>
          <Button type="submit" variant="primary" busy={submitting} busyText="ログインしています…">
            ログイン
          </Button>
        </div>
      </form>
    </AuthFrame>
  )
}
