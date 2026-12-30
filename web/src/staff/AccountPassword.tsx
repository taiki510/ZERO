// 自分のアカウント（SM7）の、自分のパスワードを変える節（docs/specs/staff-administration.md 20.9）。
// 入れた値は、送ったらすぐ画面の状態から消す。保存領域・記録（console）・知らせの文に書かない。
import { useContext, useEffect, useRef, useState, type FormEvent } from 'react'
import { UnauthorizedError } from '../auth/session'
import { useAlive } from '../labMatching/reader'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { passwordRule } from '../shell/passwordRule'
import { useFocusAfterFailure } from '../shell/useFocusAfterFailure'
import { Button, formatTime, Notice, TextField, type NoticeKind } from '../ui'
import styles from './account.module.css'
import { postOwnPassword } from './api'

type Failure = { readonly kind: Extract<NoticeKind, 'error' | 'warning'>; readonly text: string }

/** 今のパスワードが違うときも、失敗が続いてロックしたときも同じ 403 なので、どちらとも言い切らない。欄は空にしたので、入れ直すよう書く。 */
const refused: Failure = {
  kind: 'error',
  text: 'パスワードを変えられませんでした。今のパスワードが違うか、失敗が続いたため、今は変えられません。両方の欄を入れ直してください。正しく入れても変えられないときは、しばらく待ってからやり直してください。',
}
const badNext: Failure = { kind: 'error', text: 'パスワードを変えられませんでした。新しいパスワードが条件に合いません。欄の下の条件を確かめて、両方の欄を入れ直してください。' }
const otherRefusal: Failure = { kind: 'error', text: 'パスワードを変えられませんでした。両方の欄を入れ直して、もう一度［変える］を押してください。' }
/** 応答がない・5xx。サーバーでは変わっていることがある。 */
const uncertain: Failure = {
  kind: 'warning',
  text: 'パスワードを変えられたか、確かめられませんでした。新しいパスワードに変わっているかもしれません。もう一度変えるときは、まず前のパスワードを「今のパスワード」に入れ、変えられなければ新しいほうを入れてください。',
}

type Props = {
  /** 管理者が変えると、自分が出した承認待ちの申請は承認できなくなる（4.3）。 */
  isAdmin: boolean
  /** 送っている間は、対話を閉じさせない（変わったかを見ないまま離れさせない）。 */
  onBusyChange: (busy: boolean) => void
  /** 変わった。at は時刻、origin は押したときにフォーカスがあった要素。 */
  onChanged: (at: string, origin: Element | null) => void
  onCancel: () => void
}

export function AccountPassword({ isAdmin, onBusyChange, onChanged, onCancel }: Props) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [reveal, setReveal] = useState(false)
  const [empty, setEmpty] = useState({ current: false, next: false })
  const [failure, setFailure] = useState<Failure | null>(null)
  const [busy, setBusy] = useState(false)
  const inFlight = useRef(false)
  const section = useRef<HTMLElement>(null)
  const currentField = useRef<HTMLInputElement>(null)
  const nextField = useRef<HTMLInputElement>(null)
  const focusAfterFailure = useFocusAfterFailure()

  useEffect(() => {
    currentField.current?.focus({ preventScroll: true })
  }, [])
  // 開いた直後も失敗の後も、［変える］までの全部が見える位置に送る（フォーカスの移動の後に合わせる）。
  useEffect(() => {
    section.current?.scrollIntoView?.({ block: 'end' })
  }, [failure])

  const settleBusy = (now: boolean) => {
    inFlight.current = now
    setBusy(now)
    onBusyChange(now)
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inFlight.current) return
    const missing = { current: current === '', next: next === '' }
    setEmpty(missing)
    if (missing.current || missing.next) {
      ;(missing.current ? currentField : nextField).current?.focus()
      return
    }
    const origin = document.activeElement
    const [enteredCurrent, enteredNext] = [current, next]
    setCurrent('')
    setNext('')
    setFailure(null)
    settleBusy(true)
    let failed: Failure
    try {
      const result = await postOwnPassword(enteredCurrent, enteredNext)
      if (!alive.current) return
      if (result.ok) {
        settleBusy(false)
        onChanged(formatTime(new Date()), origin)
        return
      }
      failed = result.problem.status >= 500 ? uncertain : result.problem.errors.newPassword !== undefined ? badNext : otherRefusal
    } catch (e) {
      if (!alive.current) return
      if (e instanceof UnauthorizedError) {
        // ログイン画面へ移る。変わったかどうかは書かない。
        settleBusy(false)
        env.onUnauthorized()
        return
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        failed = refused
      } else failed = uncertain
    }
    settleBusy(false)
    setFailure(failed)
    focusAfterFailure({ origin, target: currentField, cleared: [currentField, nextField] })
  }

  return (
    <section ref={section} className={styles.password} aria-label="パスワードを変える">
      <h3 className={styles.heading}>パスワードを変える</h3>
      {isAdmin && <Notice kind="warning">あなたが出した承認待ちの申請は、承認できなくなります。</Notice>}
      <form noValidate className={styles.form} onSubmit={(event) => void submit(event)}>
        <TextField
          label="今のパスワード"
          fill
          className={styles.input}
          ref={currentField}
          type="password"
          autoComplete="current-password"
          value={current}
          error={empty.current ? '今のパスワードを入れてください。' : null}
          onChange={(event) => {
            setCurrent(event.target.value)
            setEmpty((e) => ({ ...e, current: false }))
          }}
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
          value={next}
          error={empty.next ? '新しいパスワードを入れてください。' : null}
          onChange={(event) => {
            setNext(event.target.value)
            setEmpty((e) => ({ ...e, next: false }))
          }}
        />
        <label className={styles.check}>
          <input type="checkbox" checked={reveal} onChange={(event) => setReveal(event.target.checked)} />
          入力を表示する（まわりに人がいないときだけ）
        </label>
        {failure !== null && <Notice kind={failure.kind}>{failure.text}</Notice>}
        <div className={styles.passwordActions}>
          <Button disabled={busy} onClick={onCancel}>
            やめる
          </Button>
          <span className={styles.spacer} />
          <Button type="submit" variant="primary" busy={busy} busyText="変えています…">
            変える
          </Button>
        </div>
      </form>
    </section>
  )
}
