// 療養計画書の見直しの目安（月）の設定（管理者。docs/specs/documents.md 12節・20.12・29節）。REQ-333。
// 守ること：既定の月数・例・勧める数を出さない（画面の数を治療の目安と読ませない。HZ-594、ADR-0007）／読めないことを「決めていない」と見せない／
// ほかの管理者の変更を見ずに上書きしない／応答が分からないときに言い切らない。
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { takesPress } from '../patients/pressGuard'
import { noPermission } from '../questionnaires/text'
import { Button, Notice, Panel, TextField } from '../ui'
import { fetchReviewMonths, outcomeOf, putReviewMonths, type ReviewMonths } from './settingsApi'
import { useAlive, useDenied, useResultFocus } from './settingsHooks'
import { Messages, type Message, type ReadFailure } from './settingsParts'
import styles from './documentSettings.module.css'

const reasonMax = 500
const shown = (value: number | null) => (value === null ? '空（強調しない）' : `${value}か月`)
/** 空は null（決めない）。読めなければ undefined。 */
function parseMonths(text: string): number | null | undefined {
  const t = text.normalize('NFKC').trim()
  if (t === '') return null
  const n = /^[0-9]{1,2}$/.test(t) ? Number(t) : 0
  return n >= 1 && n <= 24 ? n : undefined
}

export function ReviewMonthsPanel({ canUpdate, onDirtyChange }: { canUpdate: boolean; onDirtyChange: (dirty: boolean) => void }) {
  const [current, setCurrent] = useState<ReviewMonths | null>(null)
  const [failure, setFailure] = useState<ReadFailure | null>(null)
  const [reading, setReading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [months, setMonths] = useState('')
  const [reason, setReason] = useState('')
  const [checked, setChecked] = useState(false)
  const [busy, setBusy] = useState(false)
  const alive = useAlive()
  const focus = useResultFocus()
  const denied = useDenied()
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  const replacedAt = useRef<number | null>(null)
  /** 送った結果が分からず、今の設定も読めていない値（読み直せたら、今の設定と照らす）。 */
  const pending = useRef<{ readonly sent: number | null; readonly conflict: boolean } | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const monthsRef = useRef<HTMLInputElement>(null)
  const reasonRef = useRef<HTMLInputElement>(null)

  /** 今の設定を読む。入力には触らない（欄を書き直すのは、呼ぶ側が決める）。 */
  const load = useCallback(async (): Promise<ReviewMonths | null> => {
    const mine = ++readNumber.current
    setReading(true)
    const r = await outcomeOf(fetchReviewMonths())
    if (!alive.current || readNumber.current !== mine) return null
    setReading(false)
    if (r.kind === 'ok') {
      setCurrent(r.value)
      setFailure(null)
      return r.value
    }
    denied(r)
    setFailure(r.kind === 'forbidden' ? 'forbidden' : 'other')
    return null
  }, [alive, denied])
  const open = useCallback(async () => {
    const read = await load()
    if (read !== null) setMonths(read.value === null ? '' : String(read.value))
  }, [load])
  useEffect(() => {
    void (async () => {
      await open()
    })()
  }, [open])

  const say = (kind: Message['kind'], lines: readonly string[]) => {
    replacedAt.current = performance.now()
    setMessage({ kind, lines })
    focus.move(() => messageRef.current)
  }
  const clear = (value: number | null) => {
    setMonths(value === null ? '' : String(value))
    setReason('')
    setChecked(false)
  }
  /** 読み直した今の設定と、送った値を照らして伝える。今の値が入力と同じなら、先の自分の保存か別の職員の同じ変更で、どちらでももう一度保存しなくてよい。 */
  const settle = (now: ReviewMonths, sent: number | null, conflict: boolean) => {
    if (!now.unreadable && now.value === sent) {
      clear(sent)
      return say('info', [`${conflict ? 'この設定は、保存の前に変わっていました（先に送った保存が後から届いたか、別の管理者の変更です）。' : '保存の応答は確かめられませんでした。'}今の設定は、入力と同じ「${shown(now.value)}」になっています。もう一度保存しなくてかまいません。`])
    }
    if (conflict) return say('warning', [`この設定は、開いた後に、先に変えられていました（今は「${now.unreadable ? '読めない値' : shown(now.value)}」）。入力は残っていて、まだ設定に入っていません。今の設定を見てから、変えるときは、もう一度［保存する］を押してください。`])
    say('warning', [`設定を変えられたか、確かめられませんでした。読み直したところ、今の設定は「${now.unreadable ? '読めない値' : shown(now.value)}」です。入力は残っています。もう一度［保存する］を押してください。`])
  }

  const value = parseMonths(months)
  const monthsError = value === undefined ? '1〜24 の整数で入れてください。強調しないときは、空にします。' : null
  const reasonLength = [...reason.trim()].length
  const reasonError = reasonLength === 0 ? '変える理由を入れてください。' : reasonLength > reasonMax ? `理由は${reasonMax}文字までです（今は${reasonLength}文字）。` : null
  const save = async (e: FormEvent) => {
    e.preventDefault()
    if (inFlight.current || current === null || failure !== null || reading) return
    setChecked(true)
    if (value === undefined) return monthsRef.current?.focus()
    if (reasonError !== null) return reasonRef.current?.focus()
    inFlight.current = true
    focus.mark()
    setMessage(null)
    setBusy(true)
    const r = await outcomeOf(putReviewMonths(value, current.revision, reason.trim()))
    if (!alive.current) return
    if (r.kind === 'ok') {
      setCurrent({ value, unreadable: false, revision: r.value.revision })
      clear(value)
      say('done', [`保存しました（${shown(value)}）。`])
    } else if (r.kind === 'forbidden') {
      denied(r)
      say('error', [noPermission, '設定は変わっていません。入力は残っています。'])
    } else if (!denied(r)) {
      if (r.kind === 'refused' && r.status !== 409) say('error', ['設定は変わっていません。入力は残っています。月数と理由を確かめて、もう一度［保存する］を押してください。'])
      else {
        const conflict = r.kind === 'refused'
        const now = await load()
        if (!alive.current) return
        if (now !== null) settle(now, value, conflict)
        else {
          pending.current = { sent: value, conflict }
          say('warning', [conflict ? 'この設定は、先に変えられていました。入力は残っていて、まだ設定に入っていません。' : '設定を変えられたか、確かめられませんでした。入力は残っています。'])
        }
      }
    }
    inFlight.current = false
    setBusy(false)
  }
  const readAgain = async () => {
    if (inFlight.current) return
    focus.mark()
    const first = current === null
    const now = await load()
    if (!alive.current) return
    const p = pending.current
    if (now !== null && p !== null) {
      pending.current = null
      return settle(now, p.sent, p.conflict)
    }
    if (now !== null) {
      setMessage(null)
      if (first) setMonths(now.value === null ? '' : String(now.value))
    }
    focus.move(() => messageRef.current ?? headingRef.current)
  }

  const dirty = current !== null && canUpdate && (value === undefined || value !== current.value || reason.trim() !== '')
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])

  return (
    <Panel title="療養計画書の見直しの目安" variant="card" headingRef={headingRef}>
      <div className={styles.gap}>
        <Messages ref={messageRef} message={message} failure={failure} what="見直しの目安の設定" reading={reading} onRead={() => void readAgain()} />
        {current === null && failure === null && <p role="status">見直しの目安の設定を読み込んでいます…</p>}
        {current !== null && failure === null && (
          <>
            {current.unreadable && <Notice kind="warning">保存してある月数を読めません。決めていないのとは違います。文書の画面では強調せず、読めないことを出しています。月数を入れるか空にして、保存し直してください。</Notice>}
            {canUpdate ? (
              <form noValidate className={styles.gap} onSubmit={(e) => void save(e)}>
                <TextField
                  ref={monthsRef} label="療養計画書の見直しの目安（月）。空なら強調しません。" hint="1〜24 の整数。前の計画書を渡してからこの月数が過ぎると、文書の画面で「渡した日」を強調します。" unit="か月" inputMode="numeric" autoComplete="off" numeric value={months} readOnly={busy}
                  error={checked ? monthsError : null} onChange={(e) => setMonths(e.target.value)}
                />
                <TextField ref={reasonRef} label="変える理由" fill className={styles.wide} hint={`${reasonMax}文字まで。患者の情報は書かないでください。`} autoComplete="off" value={reason} readOnly={busy} error={checked ? reasonError : null} onChange={(e) => setReason(e.target.value)} />
                <div>
                  <Button
                    type="submit" busy={busy} busyText="保存しています…" disabled={reading}
                    onClick={(e) => {
                      if (takesPress(replacedAt, e.detail)) return
                      e.preventDefault()
                      messageRef.current?.focus() // 押しでボタンに移ったフォーカスを、読むべき知らせへ戻す（続けての Enter で、読まずに上書きしない）
                    }}
                  >
                    保存する
                  </Button>
                </div>
              </form>
            ) : (
              <p>{`療養計画書の見直しの目安（月）。空なら強調しません。今は「${current.unreadable ? '読めない値' : shown(current.value)}」です。`}</p>
            )}
          </>
        )}
      </div>
    </Panel>
  )
}
