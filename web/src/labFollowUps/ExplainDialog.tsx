// 受診時に説明したと記録する窓（docs/specs/lab-result-followups.md 13.8。見本 design/mocks/lf-dialogs.html の2。医師だけ・診察画面から開いたときだけ）。
// 患者の枠のすぐ下に受付（日時・診療科）を出し、受付の患者と報告の患者が同じことを見せる。診察の記録（SOAP）には書かない（6.4）。
// 日時の初期値は、窓を開いた時刻。空の間は送らない（黙って今の時刻を送らない。#950）。
import { useRef, useState } from 'react'
import type { PatientDetail } from '../patients/api'
import { Button, DateTimeField, Dialog, DialogActions, DialogBody, DialogContext, formatDate, formatDateTime, formatTime, fromClinicInputValue, joinClinicInput, Notice, splitClinicInput, TextArea, ZeroLook } from '../ui'
import { recordExplained, type ExplainInput, type FollowUpSummary } from './api'
import { refusalText } from './refusal'
import { heldHint, unknownText, useSender } from './sending'
import styles from './steps.module.css'
import type { ExamVisit } from './visit'
import { WhoBox } from './WhoBox'

export type ExplainOutcome = { kind: 'done' } | { kind: 'cancelled' } | { kind: 'unknown' } | { kind: 'refused'; text: string }

const button = '説明したと記録する'

export function ExplainDialog({
  patient,
  followUp,
  collectedOn,
  visit,
  onClose,
}: {
  patient: PatientDetail
  followUp: FollowUpSummary
  collectedOn: string
  visit: ExamVisit
  onClose: (o: ExplainOutcome) => void
}) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const [at, setAt] = useState(() => splitClinicInput(new Date()))
  const [note, setNote] = useState('')
  const [problem, setProblem] = useState<{ text: string; stale: boolean } | null>(null)
  const { busy, unknown, send } = useSender<ExplainInput, null>((requestId, input) => recordExplained(followUp.followUpId, patient.patientId, requestId, input))
  const occurredAt = fromClinicInputValue(joinClinicInput(at.date, at.time) ?? '')

  const submit = async () => {
    if (occurredAt === null) return
    setProblem(null)
    const r = await send({ encounterId: visit.encounterId, occurredAt, note: note.trim() === '' ? null : note })
    if (r === null) return
    if (r.kind === 'ok') onClose({ kind: 'done' })
    else if (r.kind === 'unknown') setProblem({ text: unknownText(button), stale: false })
    else setProblem({ text: refusalText(r.type, r.status, 'explain'), stale: r.status === 409 || r.status === 404 })
  }
  const close = () => onClose(unknown ? { kind: 'unknown' } : problem?.stale === true ? { kind: 'refused', text: problem.text } : { kind: 'cancelled' })

  return (
    <ZeroLook>
      <Dialog title="受診時に説明したと記録する" onCancel={busy ? undefined : close} initialFocus={cancelRef}>
        <WhoBox patient={patient} />
        <DialogContext>
          <p>
            受付：本日 {formatTime(visit.acceptedAt)}　{visit.departmentName}
          </p>
          <p>
            対応：{followUp.name}　指示：{followUp.instructedBy?.displayName ?? '不明な職員'} {formatDateTime(followUp.instructedAt)}　結果：採取 {formatDate(collectedOn)}
          </p>
        </DialogContext>
        <DialogBody label="記録する内容">
          <div className={styles.form}>
            <p className={styles.text}>指示のメモ：{followUp.memo ?? '（メモなし）'}</p>
            <DateTimeField
              labelsAbove
              dateLabel="説明した日"
              timeLabel="時刻"
              date={at.date}
              time={at.time}
              readOnly={busy || unknown}
              onDateChange={(date) => setAt((now) => ({ ...now, date }))}
              onTimeChange={(time) => setAt((now) => ({ ...now, time }))}
            />
            {unknown && <p className={styles.text}>{heldHint}</p>}
            <TextArea label="記録のメモ" value={note} onChange={(e) => setNote(e.target.value)} readOnly={busy || unknown} hint={unknown ? undefined : `任意。500字まで（いま ${note.length}字）`} maxLength={500} rows={2} />
            <p className={styles.text}>この受付で説明したと記録し、対応済みにします。間違えて記録したときは、誤記の印で戻せます。</p>
            <p className={styles.text}>診察の記録（SOAP）への書き込みは、別に行います。</p>
          </div>
        </DialogBody>
        {problem !== null && <Notice kind="error">{problem.text}</Notice>}
        <DialogActions
          cancel={
            <Button ref={cancelRef} onClick={close} disabled={busy}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" busy={busy} busyText="記録しています…" disabled={occurredAt === null} disabledReason="説明した日と時刻を、欄の下の形で入れてください。" onClick={() => void submit()}>
              {button}
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}
