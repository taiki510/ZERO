// 離席時の自動ロックの画面（NFR-012 の画面側、#93・#83）。
//
// ロック中は業務画面を描かない（患者情報を画面から消す。NFR-012 の1）。この画面の中では、キー入力や
// マウスでは解けず、ロックした利用者の再認証（パスワードとワンタイムコード）が成功すると業務画面に戻る。
// ロックの強制はサーバーのセッションにある（#83）。再読み込みや別のタブで開き直しても、サーバーがロック中と答えるので
// この画面に戻る（docs/specs/web-shell.md 2.1節、authentication.md 3.3節）。
// 「別の利用者でログインする」はログアウトのAPIでサーバーのセッションを終えてからログイン画面に移る（NFR-012 の3）。
// 終えたことを確かめられなければ、ログイン画面に移らずに知らせる。
import { Button, TextField } from '../ui'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { login, PasswordChangeRequiredError, type PendingUser, type Session } from '../auth/session'
import { AuthFrame } from './AuthFrame'
import styles from './AuthFrame.module.css'
import { LoginFailureNotice } from './LoginFailureNotice'
import { loginFailureOf, reauthFailedMessage, type LoginFailure } from './loginMessages'
import { useFocusAfterFailure } from './useFocusAfterFailure'

export const switchUserFailedMessage = 'ログアウトできませんでした。もう一度［別の利用者でログインする］を押してください。'

type Props = {
  /** ロックした利用者。再認証はこの利用者IDと医療機関コードで行う。 */
  user: PendingUser & { readonly displayName?: string }
  onUnlocked: (session: Session) => void
  /** 再認証はできたが、新しいパスワードを決める必要がある（ロックの間に管理者が再設定した）。 */
  onPasswordChangeRequired: (user: PendingUser) => void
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

export function LockScreen({ user, onUnlocked, onPasswordChangeRequired, onSwitchUser, reason }: Props) {
  const [password, setPassword] = useState('')
  const [code, setCode] = useState('')
  const [tenantCode, setTenantCode] = useState(user.tenantCode ?? '')
  const [error, setError] = useState<LoginFailure | null>(null)
  // 送っている操作。どちらかを送っている間は、両方のボタンを押せなくする。
  const [pending, setPending] = useState<'reauth' | 'switch' | null>(null)
  // 二重送信を防ぐ。state は次の描画まで変わらないので、同じ描画のうちに続けて送られても止まるよう ref でも持つ。
  // 誤ったパスワードが二重に送られると、失敗が続いたときのロック（NFR-005）の数え方が1回の操作で2つ進むため。
  const inFlight = useRef(false)
  // 「別の利用者でログインする」の二度押しで、ログアウトのAPIを二度呼ばない。
  const switching = useRef(false)
  // 開いたときはパスワードの欄にフォーカスを置く（UI-7-4）。
  const passwordField = useRef<HTMLInputElement>(null)
  const codeField = useRef<HTMLInputElement>(null)
  const switchButton = useRef<HTMLButtonElement>(null)
  const focusAfterFailure = useFocusAfterFailure()
  useEffect(() => {
    passwordField.current?.focus()
  }, [])

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current || switching.current) return
    inFlight.current = true
    const origin = document.activeElement
    setPending('reauth')
    setError(null)
    const entered = password
    const enteredCode = code
    setPassword('')
    setCode('')
    try {
      onUnlocked(await login({ tenantCode, userId: user.userId, password: entered, secondFactorCode: enteredCode }))
    } catch (e: unknown) {
      if (e instanceof PasswordChangeRequiredError) {
        onPasswordChangeRequired(e.user)
        return
      }
      setError(loginFailureOf(e, reauthFailedMessage))
      inFlight.current = false
      setPending(null)
      focusAfterFailure({ origin, target: passwordField, cleared: [passwordField, codeField] })
    }
  }

  async function handleSwitchUser() {
    if (switching.current || inFlight.current) return
    switching.current = true
    const origin = document.activeElement
    setPending('switch')
    setError(null)
    try {
      await onSwitchUser()
    } catch {
      setError({ kind: 'error', paragraphs: [switchUserFailedMessage] })
      switching.current = false
      setPending(null)
      focusAfterFailure({ origin, target: switchButton, cleared: [] })
    }
  }

  const userLabel = user.displayName !== undefined && user.displayName !== '' ? `${user.displayName}（${user.userId}）` : user.userId

  return (
    <AuthFrame>
      <div className={styles.card} role="dialog" aria-modal="true" aria-labelledby="lock-title">
        <h1 id="lock-title" className={styles.title}>
          画面ロック
        </h1>
        <p>{lockMessages[reason]}</p>
        <p>
          利用者：<strong>{userLabel}</strong>
        </p>
        <form className={styles.form} onSubmit={(event) => void handleSubmit(event)}>
          {user.tenantCode === undefined && (
            <TextField
              label="医療機関コード"
              fill
              numeric
              className={styles.input}
              name="organization"
              autoComplete="organization"
              value={tenantCode}
              onChange={(event) => setTenantCode(event.target.value)}
            />
          )}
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
          <div className={styles.actions}>
            <Button
              type="submit"
              variant="primary"
              busy={pending === 'reauth'}
              busyText="再認証しています…"
              disabled={pending !== null}
            >
              再認証
            </Button>
          </div>
        </form>
        <div className={styles.switchUser}>
          <Button
            ref={switchButton}
            busy={pending === 'switch'}
            busyText="ログアウトしています…"
            disabled={pending !== null}
            onClick={() => void handleSwitchUser()}
          >
            別の利用者でログインする
          </Button>
        </div>
      </div>
    </AuthFrame>
  )
}
