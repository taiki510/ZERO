// 取消の窓（docs/specs/prescriptions-ui.md 14.6・14.10。REQ-405・REQ-323。重い操作）。見本 design/mocks/pc-cancel-*.html。
// 状態（窓を開く前に読み直した処方と受付・入力・送信の段）は処方の面（PrescriptionPanel）が持ち、この部品は出すだけにする。
// 中身・受付の状態・出し直しの注意は、同じ読みの結果（state.rx と state.encounter）だけから作る（PU-9）。
import { useEffect, useId, useRef } from 'react'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { EncounterDetail, StatusLabels } from '../reception/api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, Mark, Notice, PatientNumber, TextArea, ZeroLook } from '../ui'
import type { CancelCause, CancelRxBody, FinalizedRx } from './api'
import {
  cancelBlockers,
  dispensingText,
  encounterLineText,
  isBillingStage,
  mixupBefore,
  otherBefore,
  reasonMax,
  reissueCheck,
  reissueNotice,
  reissueOf,
  versionCheckText,
  viewOfLine,
  whoWhen,
} from './correctionText'
import styles from './RxDialogs.module.css'

export type CancelRxState = {
  readonly prescriptionId: string
  readonly requestId: string
  /** 窓に出ている版。送る versionId はこの版のもの（PU-8）。 */
  readonly rx: FinalizedRx
  /** rx と同じ読みで得た受付。 */
  readonly encounter: EncounterDetail
  readonly cause: CancelCause | null
  readonly reason: string
  /** 409 version-not-latest で中身を替えた（seq は替えた回数。替えるたびに見出しへフォーカスを移す）。 */
  readonly replaced: { readonly from: number; readonly checked: boolean; readonly seq: number } | null
  readonly reissueChecked: boolean
  readonly phase: 'input' | 'sending' | 'rereading' | 'unknown'
  readonly notice: string | null
  readonly causeError: string | null
  readonly reasonError: string | null
  /** 結果が分からない取消の本文。あるあいだは、これと同じ本文だけを送る（PU-12）。 */
  readonly sent: CancelRxBody | null
}

type Props = {
  state: CancelRxState
  patient: PatientDetail
  statusLabels: StatusLabels
  /** 医療機関の地域（Asia/Tokyo）の今日（YYYY-MM-DD）。 */
  today: string
  onChange: (patch: Partial<Pick<CancelRxState, 'cause' | 'reason' | 'replaced' | 'reissueChecked'>>) => void
  onCancel: () => void
  onSend: () => void
}

export function CancelRxDialog({ state, patient, statusLabels, today, onChange, onCancel, onSend }: Props) {
  const radioName = useId()
  const headRef = useRef<HTMLHeadingElement>(null)
  const seq = state.replaced?.seq ?? 0
  useEffect(() => {
    if (seq === 0) return
    // 中身が替わったら、内容の区画を先頭に戻して見出しから読ませる（14.10 の4）
    const body = headRef.current?.closest('section')
    if (body !== null && body !== undefined) body.scrollTop = 0
    headRef.current?.focus()
  }, [seq])

  const { rx, encounter } = state
  const sending = state.phase === 'sending'
  const unknown = state.sent !== null
  const locked = state.phase !== 'input' || unknown
  const reissue = reissueOf(encounter)
  const check = reissue === null ? null : reissueCheck(reissue)
  const blockers =
    locked
      ? []
      : cancelBlockers({
          cause: state.cause,
          reason: state.reason,
          versionCheck: state.replaced === null ? null : { now: rx.versionNumber, checked: state.replaced.checked },
          reissueCheck: check === null ? null : state.reissueChecked,
        })
  const label = statusLabels[encounter.status]

  return (
    <ZeroLook>
      <Dialog title="処方を取消にする" onCancel={sending ? undefined : onCancel} focusTitle fit>
        <DialogPatient
          label="対象の患者："
          name={patient.name}
          nameKana={patient.nameKana}
          patientNumber={<PatientNumber value={patient.patientNumber} />}
          birth={formatBirth(patient.birthDate, patient.age)}
          sex={sexLabels[patient.sex]}
          marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
        />
        <DialogContext>
          <p className={styles.line}>{encounterLineText(encounter, today, statusLabels)}</p>
        </DialogContext>
        <p className={styles.strong}>次の処方を取消にします。取消にした処方は元に戻せません。</p>
        <DialogBody label="取消にする処方と確かめ">
          <div className={styles.content}>
            <h3 ref={headRef} tabIndex={-1} className={styles.contentTitle}>
              {`${dispensingText(rx.dispensing)}　第${rx.versionNumber}版（${rx.versionNumber > 1 ? '訂正あり。' : ''}確定：${whoWhen(rx.finalizedBy, rx.finalizedAt)}）`}
            </h3>
            {rx.versionNumber > 1 && <p className={styles.line}>第1版も含めて取消になります。</p>}
            <table className={styles.table}>
              <thead>
                <tr>
                  <th scope="col">行</th>
                  <th scope="col">薬</th>
                  <th scope="col">量（入れた量）</th>
                  <th scope="col">用法</th>
                  <th scope="col">日数</th>
                </tr>
              </thead>
              <tbody>
                {rx.lines.map((l) => {
                  const v = viewOfLine(l)
                  return (
                    <tr key={l.lineNo}>
                      <td>{l.lineNo}</td>
                      <td>
                        {v.drug}
                        {v.note !== '' && <div>{v.note}</div>}
                      </td>
                      <td>
                        {v.dose}
                        {v.total !== '' && <div>{v.total}</div>}
                      </td>
                      <td>{v.usage === '' ? '—' : v.usage}</td>
                      <td>{v.duration === '' ? '—' : v.duration}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
            {state.replaced !== null && (
              <label className={styles.ack}>
                <input
                  type="checkbox"
                  checked={state.replaced.checked}
                  disabled={locked}
                  onChange={(e) => state.replaced !== null && onChange({ replaced: { ...state.replaced, checked: e.target.checked } })}
                />{' '}
                {versionCheckText(rx.versionNumber, state.replaced.from)}
              </label>
            )}
            {reissue !== null && <Notice kind={check === null ? 'info' : 'warning'}>{reissueNotice(reissue, encounter.status, statusLabels)}</Notice>}
            {isBillingStage(encounter.status) && (
              <Notice kind="warning">この受付は「{label}」です。取消にしたら、会計連携で送った内容やレセコンの内容との違いを、医事職員に確かめてもらってください。</Notice>
            )}
            <fieldset className={styles.radios}>
              <legend className={styles.sectionTitle}>区分</legend>
              <label>
                <input type="radio" name={radioName} checked={state.cause === 'mixup'} disabled={locked} onChange={() => onChange({ cause: 'mixup' })} /> 取り違え（別の患者・別の受付に確定した）
              </label>
              <label>
                <input type="radio" name={radioName} checked={state.cause === 'other'} disabled={locked} onChange={() => onChange({ cause: 'other' })} /> その他
              </label>
            </fieldset>
            {state.causeError !== null && <p className={styles.error}>{state.causeError}</p>}
            {state.cause === 'mixup' && <Notice kind="warning">{mixupBefore}</Notice>}
            {state.cause === 'other' && <Notice kind="info">{otherBefore}</Notice>}
            <TextArea
              label={`理由（1〜${reasonMax}文字。空白だけは入れられません）`}
              rows={2}
              value={state.reason}
              error={state.reasonError}
              disabled={locked}
              onChange={(e) => onChange({ reason: e.target.value })}
            />
            {check !== null && (
              <label className={styles.ack}>
                <input type="checkbox" checked={state.reissueChecked} disabled={locked} onChange={(e) => onChange({ reissueChecked: e.target.checked })} /> {check}
              </label>
            )}
          </div>
        </DialogBody>
        {state.phase === 'rereading' && (
          <p role="status" className={styles.line}>
            最新の版を読み込んでいます…
          </p>
        )}
        {state.phase !== 'rereading' && state.notice !== null && <Notice kind={unknown ? 'warning' : 'error'}>{state.notice}</Notice>}
        {blockers.length > 0 && <DialogCannot>{`取消できない理由：${blockers.join('／')}`}</DialogCannot>}
        <DialogActions
          cancel={
            <Button disabled={sending} onClick={onCancel}>
              やめる
            </Button>
          }
          action={
            unknown ? (
              <Button variant="heavy" busy={sending} busyText="確かめています…" onClick={onSend}>
                取消にできたか確かめる
              </Button>
            ) : (
              <Button variant="heavy" busy={sending} busyText="取消にしています…" disabled={state.phase !== 'input' || blockers.length > 0} onClick={onSend}>
                取消にする
              </Button>
            )
          }
        />
      </Dialog>
    </ZeroLook>
  )
}
