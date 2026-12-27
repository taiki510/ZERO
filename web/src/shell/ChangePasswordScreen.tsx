// 新しいパスワードを決める画面（NFR-006 の2、#83）。管理者がパスワードを再設定した後の最初のログインでは、
// 本人が新しいパスワードを決めるまで、ほかの操作はできない（サーバーが業務のAPIを拒む）。
// 新しいパスワードは本人だけが入力する。管理者に渡された仮の値は、ここで「いまのパスワード」として入れる。
import { Button, Notice, TextField } from '../ui'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { askSessionState, changePassword, isAnotherUser, UnauthorizedError, userOf, type PendingUser, type Session } from '../auth/session'
import { AuthFrame } from './AuthFrame'
import styles from './AuthFrame.module.css'
import { useFocusAfterFailure } from './useFocusAfterFailure'

/** 新しいパスワードの条件（サーバーの PasswordPolicy と同じ。条件の表示と失敗の知らせで同じ文を使う）。 */
const passwordRule = '8〜128文字で、英字と数字を含み、利用者ID・氏名を含まず、よく使われる単純なものでないこと'

export const changePasswordFailedMessage = `変更できませんでした。いまのパスワードと、新しいパスワードの条件（${passwordRule}）を確かめて、両方を入れ直してください。`
/** 変更は通ったのに、その後の状態の確かめで失敗したとき。「変更できませんでした」と言うと事実と逆になる。 */
export const passwordChangedButNotOpenedMessage =
  'パスワードは変わりましたが、業務画面を開けませんでした。ブラウザで画面を読み直してください。'

type Props = {
  user: PendingUser
  onChanged: (session: Session) => void
  onUnauthorized: () => void
  /** 変えた後の問い合わせが、別の利用者を答えた（別のタブで別の利用者がログインした）。 */
  onUserSwitched: () => void
}

export function ChangePasswordScreen({ user, onChanged, onUnauthorized, onUserSwitched }: Props) {
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const inFlight = useRef(false)
  // 入れ間違いに気づく手段：入力を表示する切り替え（もう一度入れる欄より、操作が増えず、貼り付けの手間も増えない）。
  const [reveal, setReveal] = useState(false)
  const currentField = useRef<HTMLInputElement>(null)
  const nextField = useRef<HTMLInputElement>(null)
  const errorBox = useRef<HTMLDivElement>(null)
  const focusAfterFailure = useFocusAfterFailure()
  useEffect(() => {
    currentField.current?.focus()
  }, [])

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current) return
    inFlight.current = true
    const origin = document.activeElement
    const cleared = [currentField, nextField]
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
      focusAfterFailure({ origin, target: currentField, cleared })
      return
    }

    try {
      const server = await askSessionState()
      if (server === null) return // 待つ間にログインし直した。この画面はもう出ていない
      if (isAnotherUser(user, userOf(server))) {
        onUserSwitched()
        return
      }
      if (server.kind === 'active') {
        onChanged(server.session)
        return
      }
      setError(passwordChangedButNotOpenedMessage)
    } catch (e: unknown) {
      if (e instanceof UnauthorizedError) {
        onUnauthorized()
        return
      }
      setError(passwordChangedButNotOpenedMessage)
    }
    inFlight.current = false
    setSubmitting(false)
    // もう一度入れる場面ではないので、欄でなく知らせへ移す。
    focusAfterFailure({ origin, target: errorBox, cleared })
  }

  return (
    <AuthFrame>
      <form className={styles.card} onSubmit={(event) => void handleSubmit(event)} aria-label="パスワードの変更">
        <h1 className={styles.title}>新しいパスワードを決めてください</h1>
        <p>
          利用者：<strong>{user.userId}</strong>
        </p>
        <TextField
          label="いまのパスワード（管理者から伝えられた仮の値）"
          fill
          className={styles.input}
          ref={currentField}
          type="password"
          autoComplete="current-password"
          required
          value={current}
          onChange={(event) => setCurrent(event.target.value)}
        />
        <TextField
          label="新しいパスワード"
          hint={`条件：${passwordRule}。`}
          fill
          numeric
          className={styles.input}
          ref={nextField}
          type={reveal ? 'text' : 'password'}
          spellCheck={false}
          autoCapitalize="none"
          autoCorrect="off"
          autoComplete="new-password"
          required
          value={next}
          onChange={(event) => setNext(event.target.value)}
        />
        <label className={styles.check}>
          <input type="checkbox" checked={reveal} onChange={(event) => setReveal(event.target.checked)} />
          入力を表示する（まわりに人がいないときだけ）
        </label>
        {error !== null && (
          <div ref={errorBox} tabIndex={-1}>
            <Notice kind="error">{error}</Notice>
          </div>
        )}
        <div className={styles.actions}>
          <Button type="submit" variant="primary" busy={submitting} busyText="変更しています…">
            変更する
          </Button>
        </div>
      </form>
    </AuthFrame>
  )
}
