// 画面B の「2. 会計連携の状態」の中途データの直し（BL-5：billing-link-m3.md 12.4・12.5）と、送った後に取消した病名の示し（diseases-ui.md 14.8）。
// 画面の設計は diseases-ui.md 14.16（状態ごとの出し分け・確かめの窓・結果が分からないとき・409・フォーカス）。見本 design/mocks/dc-billing.html。
// 「送った後に変わった」の印は受付で1つで、来院の状態（state）の側にだけ入る（12.3 の4）。中途データの状態の側では読まない（PR #934 の動作確認 M1）。
// ［中途データを削除する］［レセコンで直した］［新しい内容で送り直す］の鍵（idempotencyKey）は、確かめの窓を開くたびに作り、結果が分かるまで作り直さない（二重に送らない。HZ-107）。
// 会計済みの受付では［レセコンで直した］を主の操作にし、［中途データを削除する］は間を空けた別の組に、すすめないことを書いて置く（14.8。UI-2-6）。API は止めない。
// 取消した病名の数（cancelledDiseaseCount）は注意を出すかの判断にだけ使い、画面に数を出さない（14.9）。削除で病名が消える・消えないとは書かない（14.8）。
import { useEffect, useId, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type ApiResult, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { clinicToday } from '../patients/insurance/text'
import type { ChangedAfterSubmission, EncounterDetail, MedicalDataView } from '../reception/api'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, Mark, Notice, PatientNumber, ZeroLook, formatDateOf, formatTime } from '../ui'
import { deleteMedicalData, recordFixedAtReceipt, resendMedicalData } from './api'
import styles from './MedicalDataCorrection.module.css'

type Op ='delete' | 'fixed' | 'resend'

/** 確かめの窓（confirm・sending）と、結果が分からないまま窓を閉じた後（unknown・retrying）。鍵は窓を開いたときに作ったものを最後まで使う。 */
type Pending = { op: Op; submissionId: string; key: string; phase: 'confirm' | 'sending' | 'unknown' | 'retrying' }

type Props = {
  encounterId: string
  patient: PatientDetail
  /** 画面B が照らし済みの受付（患者が帯2と同じことを確かめた後の値）。窓の「対象の受付」に出す。 */
  encounter: EncounterDetail
  md: MedicalDataView | null
  /** 受付の「送った後に変わった」の印（来院の状態の側。billing-link-m3.md 12.3 の4）。 */
  changedAfterSubmission: ChangedAfterSubmission | null
  /** レセコンの受付の識別子（結び付け、なければ受理の結果の値）。読めなければ null。 */
  externalVisitRef: string | null
  canOperate: boolean
  /** 画面B が読み直し中・ほかの確かめの窓を開いている間は押させない。 */
  busy: boolean
  /** 401・403 の扱い（画面B と同じ）。 */
  onUnauthorized: () => void
  onForbidden: () => void
  /** 操作の後に、画面B の状態を読み直す。 */
  onReload: () => void
}

/** 削除できる中途データの状態（billing-link-m3.md 12.4。受理・警告つき受理・一部だけ登録）。 */
const deletable: readonly string[] = ['accepted', 'accepted_with_warning', 'partial']

const titles: Record<Op, string> = { delete: '中途データを削除する', fixed: 'レセコンで直したと記録する', resend: '新しい内容で送り直す' }

const bodies: Record<Op, (day: string) => string> = {
  delete: (day) => `レセコンにある、この受付（${day}）の中途データを削除します。削除の後に送り直すものがあれば、新しい内容で送り直します。`,
  fixed: (day) => `レセコンの、この受付（${day}）の中途データを、ZERO の今の内容に直したと記録します。送った後に変わった印が消えます。`,
  resend: (day) => `削除した中途データの代わりに、今の ZERO の内容を、この受付（${day}）の新しい中途データとして送ります。`,
}

const unknownTexts: Record<Op, string> = {
  delete: '削除できたかどうか確かめられませんでした。［削除されたか確かめる］を押してください（同じ削除としてもう一度送ります。二重には送りません）。',
  fixed: '記録できたかどうか確かめられませんでした。［記録されたか確かめる］を押してください（同じ記録としてもう一度送ります。二重には記録しません）。',
  resend: '送り直せたかどうか確かめられませんでした。［送り直されたか確かめる］を押してください（同じ送り直しとしてもう一度送ります。二重には送りません）。',
}

const retryLabels: Record<Op, string> = { delete: '削除されたか確かめる', fixed: '記録されたか確かめる', resend: '送り直されたか確かめる' }

const doneTexts: Record<Op, (time: string) => string> = {
  delete: (t) => `中途データの削除を送りました（${t}）。結果は「中途データの削除」の文で確かめてください。`,
  fixed: (t) => `レセコンで直したと記録しました（${t}）。`,
  resend: (t) => `新しい内容で中途データを送り直しました（${t}）。結果は「中途データ（処方）」の文で確かめてください。`,
}

const failTexts: Record<Op, string> = { delete: '中途データを削除できませんでした', fixed: '記録できませんでした', resend: '送り直せませんでした' }

/** 409 の種類ごとの文（diseases-ui.md 14.16 の表。どれも、何も送っていない・書いていないことを先に書く）。 */
function conflictText(op: Op, type: string | undefined): string {
  switch (type) {
    case 'already-deleting':
    case 'already-completed':
    case 'already-submitted':
      return 'この操作は、別の画面ですでに行われています（ここからは送っていません）。状態を読み直しました。中途データの状態を確かめてください。'
    case 'inquiry-required':
    case 'submission-in-progress':
      return '中途データの送信の結果が、まだ分かっていません（ここからは送っていません）。状態を読み直しました。結果が分かってから、もう一度確かめてください。'
    case 'receipt-medical-data-exists':
      return 'レセコンに、削除したはずの中途データが残っています。送り直していません。二重に入らないよう、レセコンの中途データを確かめてください。'
    case 'no-prescriptions-to-resend':
      return 'この受付には、ZERO から送り直せる処方・病名がありません。削除していません（削除すると、レセコンの中途データだけが消えます）。レセコンで直接直してから、［レセコンで直した］を押してください。'
    case 'resend-required':
      return '削除した中途データは、新しい内容で送り直してください。記録していません。'
    case 'encounter-cancelled':
      return 'この受付は取り消されています。何も送っていません。受付一覧を読み直してください。'
    case 'record-context-mismatch':
      return 'この画面は、開いている患者・受付と合いません。何も送っていません。受付一覧から開き直してください。'
    default:
      return `${failTexts[op]}（何も変えていません）。状態を読み直しました。中途データの状態を確かめてから、もう一度操作してください。`
  }
}

const deletionTexts: Record<string, string> = {
  deleting: '中途データの削除：削除を送っています。',
  deleted: '中途データの削除：削除しました。',
  rejected: '要対応：中途データの削除をレセコンが受け付けませんでした。レセコンで直したら［レセコンで直した］を押してください。',
  unknown: '要対応：中途データを削除できたかどうか分かりません。照会で確かめるまで、レセコンで中途データを手で直さないでください。',
  still_present: '要対応：レセコンに中途データが残っています。',
  not_delivered: '要対応：中途データの削除が届きませんでした。',
}

/** どの操作を出すか（diseases-ui.md 14.16 の表。サーバーの受ける条件 billing-link-m3.md 12.4・12.5・prescriptions.md 15.8 の5 の内側）。 */
function availableOps(md: MedicalDataView, changed: boolean): { canDelete: boolean; canFix: boolean; canResend: boolean } {
  const hasSubmission = md.submissionId !== null
  return {
    canDelete: hasSubmission && md.deletion === null && deletable.includes(md.status) && (changed || md.status === 'partial'),
    canFix:
      hasSubmission &&
      // 不明・送信中の間はレセコンで手で直させない（HZ-107。照会で確かめるまで待つ）。レセコンに中身がない状態（拒否など）にも出さない
      ((changed && md.deletion === null && deletable.includes(md.status)) || md.deletion === 'rejected' || (changed && md.deletion === 'deleted' && md.resendRequired === false)),
    canResend: hasSubmission && md.deletion === 'deleted' && md.resendRequired === true,
  }
}

export function MedicalDataCorrection({ encounterId, patient, encounter, md, changedAfterSubmission, externalVisitRef, canOperate, busy, onUnauthorized, onForbidden, onReload }: Props) {
  const [pending, setPending] = useState<Pending | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [done, setDone] = useState<string | null>(null)
  const statusLabels = useStatusLabels()
  const sending = useRef(false)
  const uid = useId()
  const ids = { done: `${uid}-done`, error: `${uid}-error`, retry: `${uid}-retry`, op: (op: Op) => `${uid}-op-${op}` }
  // 操作の後のフォーカス（描いた後に置く。置き終えたら空にする。UI-7-6：body に落とさない）
  const focusTarget = useRef<string | null>(null)
  const [, setFocusTick] = useState(0)
  useEffect(() => {
    const id = focusTarget.current
    if (id === null) return
    const el = document.getElementById(id)
    if (el === null) return
    el.focus()
    focusTarget.current = null
  })
  const focusOn = (id: string) => {
    focusTarget.current = id
    setFocusTick((n) => n + 1)
  }
  if (md === null) return null

  const settled = encounter.status === 'settled'
  const cancelledDiseases = md.cancelledDiseaseCount !== null && md.cancelledDiseaseCount > 0
  const { canDelete, canFix, canResend } = availableOps(md, changedAfterSubmission !== null)
  const ops = canOperate && encounter.status !== 'cancelled'
  const day = formatDateOf(`${encounter.serviceDate}T00:00:00+09:00`)
  const inFlight = pending !== null && pending.phase !== 'confirm'

  const open = (op: Op) => {
    if (md.submissionId === null) return
    setError(null)
    setDone(null)
    // 窓を開くたびに新しい鍵（前の操作の鍵を使い回さない。HZ-111）
    setPending({ op, submissionId: md.submissionId, key: crypto.randomUUID(), phase: 'confirm' })
  }

  const cancelConfirm = () => {
    if (pending === null || pending.phase !== 'confirm') return
    const op = pending.op
    setPending(null)
    focusOn(ids.op(op))
  }

  const send = async (p: Pending) => {
    if (sending.current) return
    sending.current = true
    const retry = p.phase === 'unknown'
    setPending({ ...p, phase: retry ? 'retrying' : 'sending' })
    const unknown = () => {
      setPending({ ...p, phase: 'unknown' })
      focusOn(ids.retry)
    }
    try {
      let r: ApiResult<null>
      if (p.op === 'delete') r = await deleteMedicalData(p.submissionId, patient.patientId, encounterId, p.key)
      else if (p.op === 'fixed') r = await recordFixedAtReceipt(encounterId, patient.patientId, p.submissionId, p.key)
      else r = await resendMedicalData(encounterId, patient.patientId, p.submissionId, p.key)
      if (r.ok) {
        setPending(null)
        setDone(doneTexts[p.op](formatTime(new Date())))
        focusOn(ids.done)
        onReload()
        return
      }
      if (r.problem.status === 503) {
        unknown()
        return
      }
      setPending(null)
      setError(conflictText(p.op, r.problem.type))
      focusOn(ids.error)
      onReload()
    } catch (e) {
      if (e instanceof NetworkError) {
        unknown()
        return
      }
      setPending(null)
      if (e instanceof UnauthorizedError) {
        onUnauthorized()
        return
      }
      if (e instanceof ForbiddenError) {
        onForbidden()
        setError('この操作の権限がありません。必要なら管理者に頼んでください。')
      } else setError(`${failTexts[p.op]}。時間をおいてもう一度試してください。`)
      focusOn(ids.error)
    } finally {
      sending.current = false
    }
  }

  const off = busy || pending !== null
  const fixButton = (primary: boolean) =>
    canFix && (
      <Button id={ids.op('fixed')} variant={primary ? 'primary' : 'normal'} disabled={off} onClick={() => open('fixed')}>
        レセコンで直した
      </Button>
    )
  const resendButton = (primary: boolean) =>
    canResend && (
      <Button id={ids.op('resend')} variant={primary ? 'primary' : 'normal'} disabled={off} onClick={() => open('resend')}>
        新しい内容で送り直す
      </Button>
    )
  const deleteButton = (primary: boolean) =>
    canDelete && (
      <Button id={ids.op('delete')} variant={primary ? 'primary' : 'normal'} disabled={off} onClick={() => open('delete')}>
        中途データを削除する
      </Button>
    )

  const today = encounter.serviceDate === clinicToday()
  const encounterText = `対象の受付：${day} ${formatTime(encounter.acceptedAt)} 受付${today ? '（本日）' : ''}　${encounter.department.name}　担当 ${staffName(encounter.attendingPhysician)}　${statusLabels[encounter.status]}`

  return (
    <>
      {cancelledDiseases && (
        <Notice kind="warning">
          {settled
            ? '会計済みの受付です。送った後に、病名が取消されました。送る内容の下見の病名（今 ZERO から送る病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンで直してください。請求の済んだ月の訂正・返戻の扱いは、ZERO の外で行います。'
            : '送った後に、病名が取消されました。送る内容の下見の病名（今 ZERO から送る病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンを ZERO の内容に直してください。'}
          {/* 比べる範囲を、この受付で送った病名に絞る（#928 の臨床安全 R6） */}
          {`比べるのは、レセコンのこの受付（${day}）の病名です。`}
        </Notice>
      )}
      {md.deletion !== null && deletionTexts[md.deletion] !== undefined && (
        <p className={md.deletion === 'deleting' || md.deletion === 'deleted' ? 'billing-guide' : 'billing-attention billing-guide'}>
          {deletionTexts[md.deletion]}
          {md.deletion === 'deleted' && md.resendRequired === false && '送り直すものはありません（送った処方・病名がすべて取消されています）。'}
        </p>
      )}
      <ZeroLook>
        {done !== null && (
          <Notice kind="done">
            <span id={ids.done} tabIndex={-1}>
              {done}
            </span>
          </Notice>
        )}
        {error !== null && (
          <Notice kind="error">
            <span id={ids.error} tabIndex={-1}>
              {error}
            </span>
          </Notice>
        )}
        {pending !== null && (pending.phase === 'unknown' || pending.phase === 'retrying') && (
          <Notice kind="warning">
            {unknownTexts[pending.op]}{' '}
            <Button id={ids.retry} variant="primary" busy={pending.phase === 'retrying'} busyText="確かめています…" onClick={() => void send(pending)}>
              {retryLabels[pending.op]}
            </Button>
          </Notice>
        )}
        {/* 結果が分からない間は、ほかの操作を出さない（確かめ直しだけにする） */}
        {ops && (canDelete || canFix || canResend) && !inFlight && (
          <>
            {settled ? (
              <div className={styles.ops}>
                <div className={styles.acts}>
                  {fixButton(true)}
                  {resendButton(false)}
                </div>
                {canDelete && (
                  <>
                    <hr className={styles.divider} />
                    <div className={styles.apart}>
                      <span className={styles.note}>会計済みの受付では、中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。</span>
                      {deleteButton(false)}
                    </div>
                  </>
                )}
              </div>
            ) : (
              <div className={styles.acts}>
                {deleteButton(true)}
                {resendButton(true)}
                {fixButton(false)}
                {canDelete && <span className={styles.note}>削除の後に送り直すものがあれば、新しい内容で送り直します（取消した病名は送りません）。</span>}
              </div>
            )}
          </>
        )}
        {pending !== null && (pending.phase === 'confirm' || pending.phase === 'sending') && (
          <Dialog title={titles[pending.op]} onCancel={pending.phase === 'sending' ? undefined : cancelConfirm} focusTitle>
            <DialogPatient
              label="対象の患者："
              name={patient.name}
              nameKana={patient.nameKana}
              patientNumber={<PatientNumber value={patient.patientNumber} />}
              birth={formatBirth(patient.birthDate, patient.age)}
              sex={sexLabels[patient.sex]}
              marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
            />
            {/* どの受付の中途データか（billing-link-m3.md 12.12 の約束。窓D5 の「操作している受付」と同じ形。受付を指す札には日付を入れる） */}
            <DialogContext>
              <p className={styles.line}>{encounterText}</p>
              {externalVisitRef !== null && <p className={styles.line}>{`レセコンの受付：${externalVisitRef}`}</p>}
            </DialogContext>
            <DialogBody label="操作の内容">
              <p>{bodies[pending.op](day)}</p>
              {pending.op === 'delete' && settled && <p>会計済みの受付です。中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。</p>}
            </DialogBody>
            <DialogActions
              cancel={
                <Button disabled={pending.phase === 'sending'} onClick={cancelConfirm}>
                  やめる
                </Button>
              }
              action={
                <Button variant={pending.op === 'delete' ? 'heavy' : 'primary'} busy={pending.phase === 'sending'} busyText="送っています…" onClick={() => void send(pending)}>
                  {titles[pending.op]}
                </Button>
              }
            />
          </Dialog>
        )}
      </ZeroLook>
    </>
  )
}
