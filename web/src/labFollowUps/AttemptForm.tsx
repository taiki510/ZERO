// 連絡の試みを記録する書式（docs/specs/lab-result-followups.md 13.4 の4・13.8。軽い操作で、窓を出さない）。
// - 結果に既定を置かない。方法か結果が「その他」のときはメモが必須。
// - 書きかけは onDraft で画面の外（指示の並び）が指示の ID ごとに持ち、同じ患者の別の指示を見て戻っても残す。別の指示の書式には移さない（HZ-570）。
// - 記録できたか分からない間は、欄を変えられない形にし、同じ操作として送り直す（書きかけと一緒に持つ）。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Button, DateTimeField, fromClinicInputValue, joinClinicInput, Panel, SelectField, splitClinicInput, TextArea } from '../ui'
import { recordAttempt, type AttemptInput } from './api'
import { draftDirt, emptyDraft, type AttemptAt, type AttemptDraft } from './attemptDraft'
import styles from './LabFollowUpDetail.module.css'
import { heldHint, useSender, type SendResult } from './sending'
import { RESULT_TEXT } from './state'

const nowInput = () => splitClinicInput(new Date())

export function AttemptForm({
  followUpId,
  patientId,
  initial,
  onDraft,
  onSend,
  onResult,
  notice,
}: {
  followUpId: string
  patientId: string
  initial: AttemptDraft | null
  /** 書きかけが変わった（null は、記録し終えた・何も入れていない）。 */
  onDraft: (d: AttemptDraft | null) => void
  /** 送り始めた。pressed は押したボタン（前の操作の読み直しが遅れて終わっても、フォーカスの行き先をこのボタンにする）。 */
  onSend: (pressed: HTMLElement | null) => void
  /** 記録の結果。pressed は押したボタン（送信中に押せなくなって外れたフォーカスを戻す先。UI-7-6）。 */
  onResult: (r: SendResult<null>, pressed: HTMLElement | null) => void
  /** 記録の結果の知らせ（書式の近くに残る形で出す。UI-4-7）。 */
  notice: ReactNode
}) {
  const [draft, setDraft] = useState<AttemptDraft>(initial ?? emptyDraft)
  const [opened, setOpened] = useState(nowInput)
  const [error, setError] = useState<string | null>(null)
  /** 読めない日付・時刻があるまま送ろうとした回数（欄の下に誤りを出して、違う欄へ移る）。 */
  const [atTries, setAtTries] = useState(0)
  const latest = useRef(draft)
  const buttonRef = useRef<HTMLButtonElement>(null)
  const change = (part: Partial<AttemptDraft>) => {
    latest.current = { ...latest.current, ...part }
    setDraft(latest.current)
    onDraft(draftDirt(latest.current) === false ? null : latest.current)
  }
  const { busy, unknown, send } = useSender<AttemptInput, null>((requestId, input) => recordAttempt(followUpId, patientId, requestId, input), draft.held, (held) => change({ held }))
  // 画面を離れた後に届いた答えで、離れた画面の状態を触らない
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const locked = busy || unknown
  const at = unknown && draft.held !== null ? splitClinicInput(draft.held.input.occurredAt) : (draft.at ?? opened)
  // 書き換えは、描き直しを待たずに続けて届くことがある（欄を離れたときの直し）ので、最新の書きかけから作る
  const changeAt = (part: Partial<AttemptAt>) => change({ at: { ...(latest.current.at ?? opened), ...part } })

  const submit = async () => {
    // 日付と時刻は書式の最初の欄なので、先に見る（UI-6-5）。誤りの文は欄の下に出る
    const occurredAt = fromClinicInputValue(joinClinicInput(at.date, at.time) ?? '')
    if (occurredAt === null) {
      setError(null)
      setAtTries((n) => n + 1)
      return
    }
    if (draft.result === '') {
      setError('結果を選んでください。')
      return
    }
    if ((draft.method === 'other' || draft.result === 'other') && draft.note.trim() === '') {
      setError('「その他」を選んだときは、メモを入れてください。')
      return
    }
    setError(null)
    onSend(buttonRef.current)
    const r = await send({ occurredAt, method: draft.method, result: draft.result, note: draft.note })
    if (r === null) return
    if (r.kind === 'ok') {
      change(emptyDraft)
      if (alive.current) setOpened(nowInput())
    }
    if (alive.current) onResult(r, buttonRef.current)
  }

  return (
    <Panel title="連絡の試みを記録する">
      <div className={styles.form}>
        <div className={styles.pair}>
          <div className={styles.fullRow}>
            <DateTimeField
              labelsAbove
              dateLabel="連絡した日"
              timeLabel="時刻"
              date={at.date}
              time={at.time}
              readOnly={locked}
              submitted={atTries}
              onDateChange={(date) => changeAt({ date })}
              onTimeChange={(time) => changeAt({ time })}
              beside={
              <SelectField label="方法" value={draft.method} disabled={locked} onChange={(e) => change({ method: e.target.value })}>
                <option value="phone">電話</option>
                <option value="letter">手紙</option>
                <option value="in_person">来院時に直接</option>
                <option value="other">その他</option>
              </SelectField>
              }
            />
          </div>
          <SelectField label="結果" value={draft.result} disabled={locked} onChange={(e) => change({ result: e.target.value })}>
            <option value="">選んでください</option>
            {Object.entries(RESULT_TEXT).map(([value, text]) => (
              <option key={value} value={value}>
                {text}
              </option>
            ))}
          </SelectField>
          <div className={styles.grow}>
            <TextArea label="メモ" value={draft.note} readOnly={locked} onChange={(e) => change({ note: e.target.value })} maxLength={500} rows={1} />
          </div>
        </div>
        {error !== null && (
          <p role="alert" className={styles.formError}>
            {error}
          </p>
        )}
        {notice}
        {/* 欄の条件はボタンの右に置く。下に積むと、1366×660 で［対応済みにする］の押せない理由が画面の外に出る（V-11）。ボタンは文の長さで動かない */}
        <div className={styles.submitRow}>
          <Button ref={buttonRef} onClick={() => void submit()} busy={busy} busyText="記録しています…">
            連絡の試みを記録する
          </Button>
          <p className={styles.reason}>{unknown ? heldHint : `メモは任意（「その他」を選んだときは必須）。500字まで（いま ${draft.note.length}字）`}</p>
        </div>
      </div>
    </Panel>
  )
}
