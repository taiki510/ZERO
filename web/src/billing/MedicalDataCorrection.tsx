// 画面B の「2. 会計連携の状態」の中途データの直し（BL-5：billing-link-m3.md 12.4・12.5）と、送った後に取消した病名の示し（diseases-ui.md 14.8。見本 design/mocks/dc-billing.html）。
// ［中途データを削除する］［レセコンで直した］［新しい内容で送り直す］の鍵（idempotencyKey）は、確かめの窓を開くたびに作り、結果が分かるまで作り直さない（二重に送らない）。
// 会計済みの受付では［レセコンで直した］を主の操作にし、［中途データを削除する］は間を空けた別の組に、すすめないことを書いて置く（14.8。UI-2-6）。API は止めない。
// 取消した病名の数（cancelledDiseaseCount）は注意を出すかの判断にだけ使い、画面に数を出さない（14.9）。削除で病名が消える・消えないとは書かない（14.8）。
import { useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, type ApiResult, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { EncounterStatus, MedicalDataView } from '../reception/api'
import { Button, Dialog, DialogActions, DialogBody, DialogPatient, Notice, PatientNumber, ZeroLook, formatDateOf } from '../ui'
import { deleteMedicalData, recordFixedAtReceipt, resendMedicalData } from './api'
import styles from './MedicalDataCorrection.module.css'

type Op = 'delete' | 'fixed' | 'resend'

type Confirm = { op: Op; submissionId: string; key: string; phase: 'confirm' | 'sending' | 'unknown' }

type Props = {
  encounterId: string
  patient: PatientDetail
  encounterStatus: EncounterStatus
  /** 受付の診療日（YYYY-MM-DD）。 */
  serviceDate: string
  md: MedicalDataView | null
  canOperate: boolean
  /** 401・403 の扱い（画面B と同じ）。 */
  onUnauthorized: () => void
  onForbidden: () => void
  /** 操作の後に、画面B の状態を読み直す。 */
  onReload: () => void
}

/** 削除できる中途データの状態（billing-link-m3.md 12.4。受理・警告つき受理・一部だけ登録）。 */
const deletable: readonly string[] = ['accepted', 'accepted_with_warning', 'partial']

const titles: Record<Op, string> = { delete: '中途データを削除する', fixed: 'レセコンで直したと記録する', resend: '新しい内容で送り直す' }

const bodies: Record<Op, string> = {
  delete: 'レセコンにある、この受付の中途データを削除します。削除した後は、新しい内容で送り直します。',
  fixed: 'レセコンの中途データを、ZERO の今の内容に直したと記録します。送った後に変わった印が消えます。',
  resend: '削除した中途データの代わりに、今の ZERO の内容を新しい中途データとして送ります。',
}

const unknownTexts: Record<Op, string> = {
  delete: '削除できたかどうか確かめられませんでした。［削除されたか確かめる］を押してください（同じ削除としてもう一度送ります。二重には送りません）。',
  fixed: '記録できたかどうか確かめられませんでした。［記録されたか確かめる］を押してください（同じ記録としてもう一度送ります。二重には記録しません）。',
  resend: '送り直せたかどうか確かめられませんでした。［送り直されたか確かめる］を押してください（同じ送り直しとしてもう一度送ります。二重には送りません）。',
}

const retryLabels: Record<Op, string> = { delete: '削除されたか確かめる', fixed: '記録されたか確かめる', resend: '送り直されたか確かめる' }

const deletionTexts: Record<string, string> = {
  deleting: '中途データの削除：削除を送っています。',
  deleted: '中途データの削除：削除しました。',
  rejected: '要対応：中途データの削除をレセコンが受け付けませんでした。レセコンで直したら［レセコンで直した］を押してください。',
  unknown: '要対応：中途データを削除できたかどうか分かりません。照会で確かめるまで、レセコンで中途データを手で直さないでください。',
  still_present: '要対応：レセコンに中途データが残っています。',
  not_delivered: '要対応：中途データの削除が届きませんでした。',
}

export function MedicalDataCorrection({ encounterId, patient, encounterStatus, serviceDate, md, canOperate, onUnauthorized, onForbidden, onReload }: Props) {
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [error, setError] = useState<string | null>(null)
  const sending = useRef(false)
  if (md === null) return null

  const settled = encounterStatus === 'settled'
  const cancelledDiseases = md.cancelledDiseaseCount !== null && md.cancelledDiseaseCount > 0
  const changed = md.changedAfterSubmission !== null
  const submissionId = md.submissionId
  const canDelete = submissionId !== null && md.deletion === null && deletable.includes(md.status) && (changed || md.status === 'partial')
  const canFix = submissionId !== null && ((changed && md.deletion === null && md.status !== 'not_submitted') || md.deletion === 'rejected')
  const canResend = submissionId !== null && md.deletion === 'deleted' && md.resendRequired === true
  const ops = canOperate && encounterStatus !== 'cancelled'

  const open = (op: Op) => {
    if (submissionId === null) return
    setError(null)
    setConfirm({ op, submissionId, key: crypto.randomUUID(), phase: 'confirm' })
  }

  const send = async (c: Confirm) => {
    if (sending.current) return
    sending.current = true
    setConfirm({ ...c, phase: 'sending' })
    try {
      let r: ApiResult<null>
      if (c.op === 'delete') r = await deleteMedicalData(c.submissionId, patient.patientId, encounterId, c.key)
      else if (c.op === 'fixed') r = await recordFixedAtReceipt(encounterId, patient.patientId, c.submissionId, c.key)
      else r = await resendMedicalData(encounterId, patient.patientId, c.submissionId, c.key)
      if (r.ok) {
        setConfirm(null)
        onReload()
        return
      }
      if (r.problem.status === 503) {
        setConfirm({ ...c, phase: 'unknown' })
        return
      }
      setConfirm(null)
      setError(`${titles[c.op]}ことができませんでした（何も変えていません）。状態を読み直しました。もう一度確かめてください。`)
      onReload()
    } catch (e) {
      if (e instanceof NetworkError) {
        setConfirm({ ...c, phase: 'unknown' })
        return
      }
      setConfirm(null)
      if (e instanceof UnauthorizedError) onUnauthorized()
      else if (e instanceof ForbiddenError) {
        onForbidden()
        setError('この操作の権限がありません。必要なら管理者に頼んでください。')
      } else setError('操作できませんでした。時間をおいてもう一度試してください。')
    } finally {
      sending.current = false
    }
  }

  const fixButton = (primary: boolean) =>
    canFix && (
      <Button variant={primary ? 'primary' : 'normal'} disabled={confirm !== null} onClick={() => open('fixed')}>
        レセコンで直した
      </Button>
    )

  return (
    <>
      {cancelledDiseases && (
        <Notice kind="warning">
          {settled
            ? '会計済みの受付です。送った後に、病名が取消されました。送る内容の下見の病名（今 ZERO から送る病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンで直してください。請求の済んだ月の訂正・返戻の扱いは、ZERO の外で行います。'
            : '送った後に、病名が取消されました。送る内容の下見の病名（今 ZERO から送る病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンを ZERO の内容に直してください。'}
          {/* 比べる範囲を、この受付で送った病名に絞る（#928 の臨床安全 R6） */}
          {`比べるのは、レセコンのこの受付（${formatDateOf(`${serviceDate}T00:00:00+09:00`)}）の病名です。`}
        </Notice>
      )}
      {md.deletion !== null && deletionTexts[md.deletion] !== undefined && (
        <p className={md.deletion === 'deleting' || md.deletion === 'deleted' ? 'billing-guide' : 'billing-attention billing-guide'}>
          {deletionTexts[md.deletion]}
          {md.deletion === 'deleted' && md.resendRequired === false && '送り直すものはありません（送った処方・病名がすべて取消されています）。'}
        </p>
      )}
      {error !== null && <Notice kind="error">{error}</Notice>}
      {confirm?.phase === 'unknown' && (
        <Notice kind="warning">
          {unknownTexts[confirm.op]}{' '}
          <Button variant="primary" onClick={() => void send(confirm)}>
            {retryLabels[confirm.op]}
          </Button>
        </Notice>
      )}
      {ops && (canDelete || canFix || canResend) && confirm?.phase !== 'unknown' && (
        <ZeroLook>
          {settled ? (
            <div className={styles.ops}>
              <div className={styles.acts}>
                {fixButton(true)}
                {canResend && (
                  <Button disabled={confirm !== null} onClick={() => open('resend')}>
                    新しい内容で送り直す
                  </Button>
                )}
              </div>
              {canDelete && (
                <>
                  <hr className={styles.divider} />
                  <div className={styles.apart}>
                    <span className={styles.note}>会計済みの受付では、中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。</span>
                    <Button disabled={confirm !== null} onClick={() => open('delete')}>
                      中途データを削除する
                    </Button>
                  </div>
                </>
              )}
            </div>
          ) : (
            <div className={styles.acts}>
              {canDelete && (
                <Button variant="primary" disabled={confirm !== null} onClick={() => open('delete')}>
                  中途データを削除する
                </Button>
              )}
              {canResend && (
                <Button variant="primary" disabled={confirm !== null} onClick={() => open('resend')}>
                  新しい内容で送り直す
                </Button>
              )}
              {fixButton(false)}
              {canDelete && <span className={styles.note}>削除した後は、新しい内容で送り直します（取消した病名は送りません）。</span>}
            </div>
          )}
        </ZeroLook>
      )}
      {confirm !== null && confirm.phase !== 'unknown' && (
        <ZeroLook>
          <Dialog title={titles[confirm.op]} onCancel={confirm.phase === 'sending' ? undefined : () => setConfirm(null)}>
            <DialogPatient
              label="対象の患者："
              name={patient.name}
              nameKana={patient.nameKana}
              patientNumber={<PatientNumber value={patient.patientNumber} />}
              birth={formatBirth(patient.birthDate, patient.age)}
              sex={sexLabels[patient.sex]}
            />
            <DialogBody label="操作の内容">
              <p>{bodies[confirm.op]}</p>
              {confirm.op === 'delete' && settled && <p>会計済みの受付です。締めた会計と食い違うことがあります。</p>}
            </DialogBody>
            <DialogActions
              cancel={
                <Button disabled={confirm.phase === 'sending'} onClick={() => setConfirm(null)}>
                  やめる
                </Button>
              }
              action={
                <Button variant={confirm.op === 'delete' ? 'heavy' : 'primary'} busy={confirm.phase === 'sending'} busyText="送っています…" onClick={() => void send(confirm)}>
                  {titles[confirm.op]}
                </Button>
              }
            />
          </Dialog>
        </ZeroLook>
      )}
    </>
  )
}
