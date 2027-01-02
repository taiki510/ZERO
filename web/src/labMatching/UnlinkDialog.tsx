// 窓 LC2：結び付けの取消の確かめ（docs/specs/lab-results-import.md 13.2 の8・9、13.9。見本 design/mocks/li-unlink.html）。
// - 送る reportId・linkNo・patientId は、3つとも窓に出している同じ1つの応答（7.7）から取る。開いている間に差し替えない。
// - requestId は窓を開くたびに新しく作る。同じ窓の送り直しは同じ requestId・同じ理由。400 で断られて理由を直したら新しく作る。
// - 送信中と、結果が分からない間は、理由を変えられない（サーバーの送り直しの判定は理由を比べないので、直した理由で送っても前の理由が記録される）。
import { useContext, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDate, formatDateTime, Notice, PatientNumber, TextArea } from '../ui'
import { postUnlink, type ReportDetail, type ReportLink } from './api'
import styles from './labMatching.module.css'
import { sortRemaining } from '../labResults/sameSpecimen'
import { IdentityChanged, RemainsAfterUnlink } from './parts'
import { useAlive } from './reader'
import { identityChanged, isBlank, methodText, reasonLimit, staffText } from './text'

export type UnlinkSnapshot = { readonly detail: ReportDetail; readonly link: ReportLink }

export type UnlinkOutcome =
  | { readonly kind: 'cancelled' | 'left-unknown' | 'already-unlinked' | 'link-conflict' | 'request-id-reused' | 'context-mismatch' | 'not-found' | 'refused' }
  /** resend：結果が分からない後の送り直しで成功した。 */
  | { readonly kind: 'done'; readonly resend: boolean }
  | { readonly kind: 'resend-refused'; readonly why: 'forbidden' | 'not-found' }

const conflicts: Record<string, UnlinkOutcome> = {
  'already-unlinked': { kind: 'already-unlinked' },
  'lab-report-link-conflict': { kind: 'link-conflict' },
  'request-id-reused': { kind: 'request-id-reused' },
  'lab-result-context-mismatch': { kind: 'context-mismatch' },
}

type State = 'idle' | 'sending' | 'unknown' | 'forbidden'

export function UnlinkDialog({ snapshot, onDone, onLate }: { snapshot: UnlinkSnapshot; onDone: (o: UnlinkOutcome) => void; onLate: () => void }) {
  const { detail, link } = snapshot
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const cancelRef = useRef<HTMLButtonElement>(null)
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const [reason, setReason] = useState('')
  const [reasonError, setReasonError] = useState<string | null>(null)
  const [state, setState] = useState<State>('idle')
  const sending = useRef(false)

  const send = async () => {
    if (sending.current) return
    sending.current = true
    const resend = state === 'unknown'
    setState('sending')
    setReasonError(null)
    let outcome: UnlinkOutcome | 'unknown' | 'forbidden' | 'signed-out' | { kind: 'reason'; text: string }
    try {
      const r = await postUnlink(detail.reportId, link.linkNo, { requestId, patientId: link.patient.patientId, reason })
      if (r.ok) outcome = { kind: 'done', resend }
      else if (r.problem.status >= 500) outcome = 'unknown'
      else if (r.problem.status === 404) outcome = resend ? { kind: 'resend-refused', why: 'not-found' } : { kind: 'not-found' }
      else if (Object.hasOwn(conflicts, r.problem.type)) outcome = conflicts[r.problem.type]
      else if (r.problem.errors.reason !== undefined) outcome = { kind: 'reason', text: `${r.problem.errors.reason}。改行・タブのほかの見えない文字は使えません。` }
      else outcome = { kind: 'refused' }
    } catch (e) {
      if (e instanceof UnauthorizedError) outcome = 'signed-out'
      else if (e instanceof ForbiddenError) outcome = resend ? { kind: 'resend-refused', why: 'forbidden' } : 'forbidden'
      else outcome = 'unknown'
      if (e instanceof ForbiddenError) env.onForbidden()
    }
    if (outcome === 'signed-out') {
      env.onUnauthorized()
      return
    }
    // 画面が変わった後に届いた応答は、今の画面に当てない。件数だけを読み直す（13.2 の2）。
    if (!alive.current) {
      onLate()
      return
    }
    if (outcome === 'unknown' || outcome === 'forbidden') {
      sending.current = false
      setState(outcome)
      return
    }
    if (outcome.kind === 'reason') {
      // 何も記録されていない。理由を直して、新しい requestId で送る。
      sending.current = false
      setRequestId(crypto.randomUUID())
      setReasonError(outcome.text)
      setState('idle')
      return
    }
    onDone(outcome)
  }

  const cancel = () => onDone({ kind: state === 'unknown' ? 'left-unknown' : 'cancelled' })
  const busy = state === 'sending'
  const locked = busy || state === 'unknown'
  const cannot = isBlank(reason) ? '理由を入れると［結び付けを取り消す］を押せます。' : reason.length > reasonLimit ? `理由は${reasonLimit}字までです（いま ${reason.length}字）。` : null
  const p = link.patient
  return (
    <Dialog title="結び付けを取り消す" onCancel={busy ? undefined : cancel} initialFocus={cancelRef}>
      <DialogPatient name={p.name} nameKana={p.nameKana} patientNumber={<PatientNumber value={p.patientNumber} />} birth={formatBirth(p.birthDate, p.age)} sex={sexLabels[p.sex]} />
      <DialogContext>
        <span>この結果は、上の患者の検査結果から消え、「照合できなかった結果」に戻ります。この結び付けは元に戻せません。結び付け直すと、医師の確認は最初からになります。</span>
      </DialogContext>
      <DialogBody label="取り消す結び付け">
        <div className={styles.gap}>
          {identityChanged(detail.blockedReasons) && <IdentityChanged short />}
          <RemainsAfterUnlink remaining={sortRemaining(link.sameSpecimenLinks)} />
          <p>
            検査：採取 {formatDate(detail.collectedOn)}　届いた日 {formatDate(detail.reportedOn)}　{detail.sourceName}　受付番号 <span className={styles.breakAll}>{detail.accessionNo}</span>
          </p>
          <p>届いた項目：{detail.itemNames.join('、')}</p>
          <p>
            結び付け：{methodText(link, detail.subject.orderRef)}　{formatDateTime(link.linkedAt)}　検査の指示：
            {link.order !== null ? `${formatDate(link.order.serviceDate)}（${staffText(link.order.author)}）` : 'なし（指示を選ばずに結び付けた）'}
          </p>
          <ReviewLine detail={detail} link={link} />
          <p>この結果への対応の指示があれば、中止になり、担当の職種に知らせが出ます。</p>
        </div>
      </DialogBody>
      <TextArea
        label={`理由（必須。${reasonLimit}字まで）`}
        fill
        rows={2}
        value={reason}
        readOnly={locked}
        error={reasonError}
        onChange={(e) => {
          setReason(e.target.value)
          setReasonError(null)
        }}
      />
      {reasonError !== null && <Notice kind="error">取り消していません。理由を直して、もう一度［結び付けを取り消す］を押してください。</Notice>}
      {state === 'unknown' && (
        <Notice kind="error">
          取り消せたか、確かめられませんでした。もう一度［結び付けを取り消す］を押してください。同じ操作として送るので、二重には記録されません。理由を直すときは、［やめる］で閉じて、今の状態を確かめてからやり直してください。
        </Notice>
      )}
      {state === 'forbidden' && <Notice kind="error">この操作の権限がありません。必要なら管理者に頼んでください。</Notice>}
      {cannot !== null && <DialogCannot>{cannot}</DialogCannot>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={busy} onClick={cancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" disabled={cannot !== null} busy={busy} busyText="取り消しています…" onClick={() => void send()}>
            結び付けを取り消す
          </Button>
        }
      />
    </Dialog>
  )
}

/** 医師の確認（取り消すと誰に知らせが出るか）。訂正で確認が最初からになった報告では、訂正の前の値の確認と書く。 */
function ReviewLine({ detail, link }: UnlinkSnapshot) {
  const last = link.reviews.at(-1)
  if (last === undefined) return <p>医師はまだ確認していません。</p>
  const who = `${staffText(last.reviewedBy)}　${formatDateTime(last.reviewedAt)}。`
  return detail.reviewState === 'reviewed' ? (
    <p>
      <strong>医師が確認済みにしています：{who}</strong>取り消すと、この医師に知らせが出ます。
    </p>
  ) : (
    <p>
      <strong>医師が、訂正の前の値を確認しています：{who}</strong>訂正の後の値は、まだ確認していません。取り消すと、この医師に知らせが出ます。
    </p>
  )
}
