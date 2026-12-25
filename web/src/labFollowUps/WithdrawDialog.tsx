// 指示を取り下げる窓（docs/specs/lab-result-followups.md 13.8。見本 design/mocks/lf-dialogs.html の4。医師だけ）。LF2 と、訂正の後に確認し直す窓から開く。
// 開くたびに作り直す（前の指示の理由を持ち越さない。HZ-570）。送る patientId は、開いている患者（FS-3）。
import { useRef, useState } from 'react'
import type { PatientDetail, StaffRef } from '../patients/api'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, formatDate, formatDateTime, Notice, TextArea, ZeroLook } from '../ui'
import { withdrawFollowUp } from './api'
import { refusalText } from './refusal'
import { heldHint, unknownText, useSender } from './sending'
import type { SpecimenDoubt } from './specimenDoubt'
import { followUpStateText } from './state'
import styles from './steps.module.css'
import { WhoBox } from './WhoBox'

export type WithdrawTarget = {
  readonly followUpId: string
  readonly name: string
  readonly memo: string | null
  readonly state: string
  readonly instructedBy: StaffRef | null
  readonly instructedAt: string
  readonly collectedOn: string | null
  readonly specimenDoubt: SpecimenDoubt | null
}

/** 閉じ方。unknown：記録できたか分からないまま。refused：断られたので、読み直してほしい（type・文を添える）。 */
export type WithdrawOutcome = { kind: 'done' } | { kind: 'cancelled' } | { kind: 'unknown' } | { kind: 'refused'; text: string }

/** 同じ検体の疑いがある指示：取り下げは、結果を患者から外す操作でも、判断を待つための操作でもないことを、理由を書く前に読ませる（13.8）。 */
function DoubtBeforeWithdraw({ doubt }: { doubt: SpecimenDoubt }) {
  return (
    <Notice kind="warning">
      <div className={styles.form}>
        <span>取り下げても、この結果はこの患者の結果のまま残ります。この患者のものでなければ、取り下げではなく、検査結果の画面の［結び付けを確かめる］から取り消してください。</span>
        <span>取り下げるのは、連絡の試みも止めたいときか、別の医師が指示し直すときです。この患者のものと分かったら、あらためて対応を指示してください。</span>
        {!doubt.confirmedByPhysician && <span>判断を待つだけなら、取り下げは要りません（対応済みにはできないままです）。</span>}
      </div>
    </Notice>
  )
}

export function WithdrawDialog({ patient, target, onClose }: { patient: PatientDetail; target: WithdrawTarget; onClose: (o: WithdrawOutcome) => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const [reason, setReason] = useState('')
  const [problem, setProblem] = useState<{ text: string; stale: boolean } | null>(null)
  const { busy, unknown, send } = useSender<string, null>((requestId, input) => withdrawFollowUp(target.followUpId, patient.patientId, requestId, input))

  const submit = async () => {
    setProblem(null)
    const r = await send(reason.trim())
    if (r === null) return
    if (r.kind === 'ok') onClose({ kind: 'done' })
    else if (r.kind === 'unknown') setProblem({ text: unknownText('取り下げる'), stale: false })
    else setProblem({ text: refusalText(r.type, r.status), stale: r.status === 409 || r.status === 404 })
  }
  const close = () => onClose(unknown ? { kind: 'unknown' } : problem?.stale === true ? { kind: 'refused', text: problem.text } : { kind: 'cancelled' })

  return (
    <ZeroLook>
      <Dialog title="指示を取り下げる" onCancel={busy ? undefined : close} initialFocus={cancelRef}>
        <WhoBox patient={patient} />
        <DialogContext>
          <p>
            対応：{target.name}（{followUpStateText(target.state, false)}）　指示：{target.instructedBy?.displayName ?? '不明な職員'} {formatDateTime(target.instructedAt)}
            {target.collectedOn !== null && `　結果：採取 ${formatDate(target.collectedOn)}`}
          </p>
        </DialogContext>
        <DialogBody label="取り下げる内容">
          <div className={styles.form}>
            {target.specimenDoubt !== null && <DoubtBeforeWithdraw doubt={target.specimenDoubt} />}
            <p className={styles.text}>指示のメモ：{target.memo ?? '（メモなし）'}</p>
            <TextArea
              label="取り下げる理由（必須）"
              value={reason}
              onChange={(e) => setReason(e.target.value)}
              readOnly={busy || unknown}
              hint={unknown ? heldHint : `500字まで（いま ${reason.length}字）`}
              maxLength={500}
              rows={3}
            />
            <p className={styles.text}>取り下げます。対応待ちの一覧から消え、取り下げた指示は元に戻せません。続けるときは、あらためて指示します。</p>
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
            <Button variant="heavy" busy={busy} busyText="取り下げています…" disabled={reason.trim() === ''} disabledReason="理由を入れてください。" onClick={() => void submit()}>
              取り下げる
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}
