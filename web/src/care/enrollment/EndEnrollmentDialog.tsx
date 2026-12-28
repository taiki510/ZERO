// 台帳の登録を終える窓（K8。docs/specs/care-followup.md 12.7、docs/specs/care-enrollment.md 11.6）。
// 継続管理の一覧（氏名を出せない患者）と、基本情報の札（開いている患者）の2か所から、同じ部品で開く。違うのは、患者の出し方・添える言葉・結果の文だけ。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import type { Problem } from '../../patients/api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, Notice, TextArea, ZeroLook } from '../../ui'
import { endEnrollment, type PatientKey } from '../api'
import { kindLabel } from '../labFollowUp'
import styles from './Enrollment.module.css'
import { limited } from './limited'

export type EndTarget = {
  readonly enrollmentId: string
  readonly version: number
  readonly patientKey: PatientKey
  readonly openTasks: readonly { readonly taskId: string; readonly kind: string }[]
}

/** 窓を閉じる結果。終えたか、開いた後に変わっていて何も変えていないか。 */
export type EndResult = 'ended' | 'enrollment-ended' | 'version-conflict' | 'patient-mismatch'

const reasons = [
  { code: 'transferred', label: '他院へ移った' },
  { code: 'deceased', label: '死亡' },
  { code: 'other', label: 'その他' },
] as const

const isResult = (type: string): type is EndResult => type === 'enrollment-ended' || type === 'version-conflict' || type === 'patient-mismatch'

export function EndEnrollmentDialog({
  target,
  identity,
  facts,
  warning,
  otherNote,
  unknownText,
  onThrown,
  onCancel,
  onDone,
}: {
  target: EndTarget
  /** 患者の枠（氏名を出せない一覧では、患者IDと状態）。スクロールする区画の外に、いつも出す。 */
  identity: ReactNode
  /** 登録・主担当の行（dt・dd の並び）。 */
  facts: ReactNode
  /** 登録の行の上に出す注意。 */
  warning?: string
  /** 理由「その他」に添える言葉。 */
  otherNote?: string
  /** 終えられたか分からないときの文。 */
  unknownText: string
  /** 投げられた失敗のうち、文を決められるもの（権限がないなど）。null を返すと「分からない」とする。 */
  onThrown: (e: unknown) => string | null
  /** unsure：終えられたか分からないまま閉じた。 */
  onCancel: (unsure: boolean) => void
  onDone: (result: EndResult) => void
}) {
  const [reason, setReason] = useState<string | null>(null)
  const [note, setNote] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [unsure, setUnsure] = useState(false)
  const firstRef = useRef<HTMLInputElement>(null)
  const inFlight = useRef(false)
  const live = useRef(false)

  // 閉じた後・外れた後（ロックなど）に届いた答えは使わない（後から開いた別の患者の窓を閉じない。HZ-007）
  useEffect(() => {
    live.current = true
    return () => {
      live.current = false
    }
  }, [])

  const missing = reason === null ? '終えられない理由：終える理由を選んでください。' : reason === 'other' && note.trim() === '' ? '終えられない理由：理由が「その他」なので、メモを入れてください。' : null
  const ready = missing === null && !sending && !unsure

  const refused = (p: Problem) => `終えられませんでした（理由：${typeof p.body.title === 'string' ? p.body.title : '不明'}）。何も変えていません。`

  const submit = async () => {
    if (!ready || inFlight.current || reason === null) return
    inFlight.current = true
    setSending(true)
    setError(null)
    const unknown = () => {
      setUnsure(true)
      setError(unknownText)
    }
    try {
      const r = await limited(
        endEnrollment(target.enrollmentId, {
          patientKey: target.patientKey,
          expectedVersion: target.version,
          reason,
          ...(note.trim() === '' ? {} : { note: note.trim() }),
        }),
      )
      if (!live.current) return
      if (r.ok) onDone('ended')
      else if (isResult(r.problem.type)) onDone(r.problem.type)
      else if (r.problem.status >= 500) unknown()
      else setError(refused(r.problem))
    } catch (e) {
      if (!live.current) return
      const text = onThrown(e)
      if (text === null) unknown()
      else if (text !== '') setError(text)
    } finally {
      inFlight.current = false
      if (live.current) setSending(false)
    }
  }

  const cancel = () => onCancel(unsure)
  return createPortal(
    <ZeroLook>
      <Dialog title="台帳の登録を終える" onCancel={sending ? undefined : cancel} initialFocus={firstRef}>
        {identity}
        <DialogBody label="登録の内容">
          <div className={styles.body}>
            {warning !== undefined && <Notice kind="warning">{warning}</Notice>}
            <dl className={styles.facts}>
              {facts}
              <dt>開いた作業</dt>
              <dd>
                {target.openTasks.length === 0 ? 'なし' : <strong>{`${target.openTasks.map((t) => kindLabel(t.kind)).join('・')}（${target.openTasks.length}件）`}</strong>}
                {target.openTasks.length > 0 && '　登録を終えても、作業は開いたままです。それぞれ閉じるか取り消してください。'}
              </dd>
            </dl>
            <p>登録を終えると、この患者の受診の途切れも、結果のない検査の指示も拾いません。</p>
            <fieldset className={styles.choices} disabled={sending || unsure}>
              <legend>終える理由</legend>
              {reasons.map((r, i) => (
                <label key={r.code} className={styles.choice}>
                  <input ref={i === 0 ? firstRef : undefined} type="radio" name="end-reason" checked={reason === r.code} onChange={() => setReason(r.code)} />
                  {r.code === 'other' && otherNote !== undefined ? `${r.label}${otherNote}` : r.label}
                </label>
              ))}
            </fieldset>
            <TextArea label="メモ（理由が「その他」のときは入れてください）" fill value={note} disabled={sending || unsure} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={2000} />
          </div>
        </DialogBody>
        {missing !== null && !sending && <DialogCannot>{missing}</DialogCannot>}
        {error !== null && <Notice kind="error">{error}</Notice>}
        <DialogActions
          cancel={
            <Button onClick={cancel} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" disabled={!ready} busy={sending} busyText="送っています…" onClick={() => void submit()}>
              登録を終える
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>,
    document.body,
  )
}
