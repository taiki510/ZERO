// 処方箋の印刷・再発行の確かめの窓と、印刷の後の窓（docs/specs/prescription-slips.md 17.3〜17.6。見本 ps-confirm.html・ps-reissue.html・ps-after.html・ps-resend.html）。
// - 窓の中身と previewDigest は、必ず同じ 8.1 の応答（win）から取る。片方だけ差し替えない（HZ-564）。
// - requestId は、結果が分からない間は同じ値・同じ本文のまま。発行されていないと分かった答えの後は作り直す（17.3 の「requestId の決まり」）。
// - 発行の応答は、窓がまだ開いていて、処方・患者・受付が合うときだけ #slip-print に置く（HZ-006・HZ-562）。窓が消えると、置いた中身も消える。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import type { EncounterDetail } from '../reception/api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, formatTime, Notice, TextField } from '../ui'
import { SlipPaper } from './SlipPaper'
import { blockersIn, issueSlip, type EncounterSlips, type IssueBody, type Issued, type ReissueCause, type SlipContent, type SlipPrescription } from './slipsApi'
import { CONTEXT_MISMATCH, DENIED, NOTE_HINT, ReasonDeclinedError, SlipContext, SlipPatient, slipPrintRoot, useAlive, type SlipMessage, type SlipsLoad, type WithReason } from './slipShared'
import { blockerLines, correctingText, dateWithWeekday, doctorText, insuranceText, isInside, pagesText, prescriptionHeading, shortDateTime, staffNameIn, waiverReasonText } from './slipText'
import styles from './Slips.module.css'

/** 窓の形（17.4 の表）。まだ発行していない／訂正の後の版の最初の紙／同じ版をもう一度。 */
type Form = 'first' | 'correction' | 'reissue'

export function slipForm(rx: SlipPrescription): Form {
  const reissue = rx.preview?.reissue ?? null
  if (reissue === null) return 'first'
  return reissue.cause === 'correction' ? 'correction' : 'reissue'
}

const titles: Record<Form, string> = { first: '処方箋を印刷する', correction: '処方箋を印刷する（訂正の後の版）', reissue: '処方箋を再発行する' }

/** 窓の中身。刷れるもの（preview と previewDigest がある）だけを入れる。 */
type Win = { readonly rx: SlipPrescription; readonly preview: SlipContent; readonly digest: string; readonly isToday: boolean; readonly serviceDate: string }

function winOf(data: EncounterSlips, prescriptionId: string): Win | null {
  const rx = data.prescriptions.find((p) => p.prescriptionId === prescriptionId)
  if (rx === undefined || rx.preview === null || rx.previewDigest === null) return null
  return { rx, preview: rx.preview, digest: rx.previewDigest, isToday: data.serviceDateIsToday, serviceDate: data.serviceDate }
}

type Phase =
  | { readonly kind: 'loading' }
  | { readonly kind: 'input' }
  | { readonly kind: 'sending' }
  /** 結果が分からない（503・応答が来ない）。同じ本文でだけ送り直す。 */
  | { readonly kind: 'unknown' }
  /** 送り直しで、発行済みだが訂正中で刷れないと分かった（17.6）。 */
  | { readonly kind: 'issued-correcting'; readonly text: string }
  | { readonly kind: 'printing'; readonly issued: Issued }
  | { readonly kind: 'done'; readonly issued: Issued; readonly at: Date; readonly lost: boolean }

const causes: readonly { cause: Exclude<ReissueCause, 'correction'>; label: string }[] = [
  { cause: 'print_failed', label: '紙が出なかった（紙詰まりなど）' },
  { cause: 'damaged', label: '汚れた・破れた（手元で破棄した）' },
  { cause: 'lost', label: '患者が紛失した' },
  { cause: 'other', label: 'その他（理由を書く）' },
]

const LOST = '前の処方箋が見つかったら使わないよう、患者に伝えてください。'
const REREAD = '刷る内容も読み直しました。もう一度確かめてください。'
const REASON_MAX = 200

type Props = {
  patient: PatientDetail
  encounter: EncounterDetail
  encounterId: string
  /** 窓を開いたときに PS が出していた処方（読み直すまでの見出しにだけ使う）。 */
  initial: SlipPrescription
  /** PS と一緒に 8.1 を読み直す。読めなければ null（PS が失敗を出す）。 */
  load: SlipsLoad
  withReason: WithReason
  /** 窓を閉じる。message は PS の左の面の先頭に出す。 */
  onClose: (message?: SlipMessage) => void
  /** 窓が消えた後に応答が届いた。 */
  onLate: (result: 'issued' | 'unknown' | 'refused') => void
  onIssued: () => void
  onHandover: (slipId: string) => Promise<'close' | 'stay'>
  handover: { readonly busy: boolean; readonly message: SlipMessage | null; readonly slipId: string | null }
  /** 紙が出なかった：続けて再発行の窓を開く。 */
  onReissue: () => void
}

export function SlipIssueDialog({ patient, encounter, encounterId, initial, load, withReason, onClose, onLate, onIssued, onHandover, handover, onReissue }: Props) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const { prescriptionId } = initial
  const [win, setWin] = useState<Win | null>(null)
  const [phase, setPhase] = useState<Phase>({ kind: 'loading' })
  const [notice, setNotice] = useState<{ kind: 'warning' | 'error'; lines: readonly string[] } | null>(null)
  const [cause, setCause] = useState<ReissueCause | null>(null)
  const [reason, setReason] = useState('')
  const [checked, setChecked] = useState(false)
  const requestId = useRef<string>(crypto.randomUUID())
  /** 送った本文。結果が分からない間は、このまま送り直す（画面の値から作り直さない）。 */
  const sent = useRef<IssueBody | null>(null)
  const inFlight = useRef(false)

  // 窓を開いたとき（1回）に 8.1 を読み直す。窓の中身は、開いた時点の値（17.3）。
  const started = useRef(false)
  const openRef = useRef({ load, onClose })
  useEffect(() => {
    if (started.current) return
    started.current = true
    void openRef.current.load().then((data) => {
      if (!alive.current) return
      if (data === null) {
        openRef.current.onClose()
        return
      }
      const next = winOf(data, prescriptionId)
      if (next === null) {
        openRef.current.onClose({ kind: 'warning', text: unprintableText(data, prescriptionId) })
        return
      }
      setWin(next)
      setPhase({ kind: 'input' })
    })
  }, [alive, prescriptionId])

  // 発行の応答を置いた描画の後で、印刷の画面を1回だけ開く。閉じたら（afterprint）中身を捨て、窓を「印刷の後」の形に変える。
  const printed = useRef<string | null>(null)
  useEffect(() => {
    if (phase.kind !== 'printing') return
    const { issued } = phase
    const after = () => setPhase({ kind: 'done', issued, at: new Date(), lost: sent.current?.reissue?.cause === 'lost' })
    window.addEventListener('afterprint', after)
    if (printed.current !== issued.slipId) {
      printed.current = issued.slipId
      window.print()
    }
    return () => window.removeEventListener('afterprint', after)
  }, [phase])

  // フォーカス：送っている間は「発行しています…」の文、知らせを出したら知らせ、印刷の後は完了の文（17.3・17.5）。
  const progressRef = useRef<HTMLParagraphElement>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  const doneRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (phase.kind === 'sending') progressRef.current?.focus()
    else if (phase.kind === 'done') doneRef.current?.focus()
    else noticeRef.current?.focus()
  }, [phase.kind, notice])

  /** 窓の中身・previewDigest・requestId を一緒に差し替え、選びを空に戻す（17.3）。 */
  const switchTo = (next: Win, lines: readonly string[]) => {
    setWin(next)
    requestId.current = crypto.randomUUID()
    sent.current = null
    setCause(null)
    setReason('')
    setChecked(false)
    setNotice({ kind: 'warning', lines })
    setPhase({ kind: 'input' })
  }

  const refused = useCallback((lines: readonly string[]) => {
    // 発行されていないと分かった：次に送るときは新しい要求にする
    requestId.current = crypto.randomUUID()
    sent.current = null
    setNotice({ kind: 'warning', lines })
    setPhase({ kind: 'input' })
  }, [])

  const send = async (body: IssueBody, resend: boolean) => {
    if (inFlight.current || win === null) return
    inFlight.current = true
    sent.current = body
    setNotice(null)
    setPhase({ kind: 'sending' })
    let result: ApiResult<Issued> | 'unknown' | 'denied' | 'declined' | 'signed-out'
    try {
      result = await withReason((r) => issueSlip(prescriptionId, r === null ? body : { ...body, accessReason: r }))
    } catch (e) {
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        result = 'signed-out'
      } else if (e instanceof ReasonDeclinedError) result = 'declined'
      else if (e instanceof ForbiddenError) {
        env.onForbidden()
        result = 'denied'
      }
      // 通信の失敗・読めない応答：発行できたかどうか分からない
      else result = 'unknown'
    }
    inFlight.current = false
    if (typeof result === 'object' && !result.ok && result.problem.status >= 500) result = 'unknown'
    if (!alive.current) {
      onLate(result === 'unknown' ? 'unknown' : typeof result === 'object' && result.ok ? 'issued' : 'refused')
      return
    }
    if (result === 'signed-out') return
    if (result === 'unknown' || ((result === 'denied' || result === 'declined') && resend)) {
      setNotice(result === 'denied' ? { kind: 'error', lines: [DENIED] } : null)
      setPhase({ kind: 'unknown' })
      return
    }
    if (result === 'denied') return refused([`${DENIED}何も発行していません。`])
    if (result === 'declined') return refused(['この患者を開く理由を選んでいないため、何も発行していません。'])
    if (result.ok) {
      const { value } = result
      onIssued()
      if (value.prescriptionId !== prescriptionId || value.patientId !== patient.patientId || value.encounterId !== encounterId) {
        // この窓の患者・受付・処方のものでない応答は、置かずに捨てる（17.3 の2）
        void load()
        onClose({ kind: 'warning', text: OTHER_PATIENT_TEXT })
        return
      }
      setPhase({ kind: 'printing', issued: value })
      void load()
      return
    }
    await onProblem(result.problem.type, result.problem.body, resend, win)
  }

  /** 409・400 の答え（17.6）。氏名は、読み直した 8.1 から取る（本文の職員は ID だけ）。 */
  const onProblem = async (type: string, body: Record<string, unknown>, resend: boolean, shown: Win) => {
    const issueNumber = typeof body.issueNumber === 'number' ? body.issueNumber : null
    const notResent = resend ? '発行していません。' : ''
    switch (type) {
      case 'slip-already-issued':
      case 'reissue-cause-mismatch':
      case 'slip-waived': {
        const data = await load()
        if (!alive.current) return
        if (data === null) return onClose()
        const next = winOf(data, prescriptionId)
        const slips = data.prescriptions.find((p) => p.prescriptionId === prescriptionId)?.slips ?? []
        const latest = (issueNumber === null ? undefined : slips.find((s) => s.issueNumber === issueNumber)) ?? slips.at(-1)
        const already = latest === undefined ? 'すでに印刷されています。' : `すでに印刷されています（第${latest.issueNumber}回 ${formatTime(latest.issuedAt)} ${latest.issuedBy.displayName ?? '別の職員'}）。`
        // 読み直したら刷れなくなっていた：再発行の形にせず、PS の「刷れない理由」で確かめてもらう
        if (next === null) return onClose({ kind: 'warning', text: `${type === 'slip-waived' ? '' : already}${unprintableText(data, prescriptionId)}` })
        if (type === 'slip-waived') return switchTo(next, [REREAD])
        return switchTo(next, [`${already}もう1枚刷るなら、${slipForm(next.rx) === 'reissue' ? '理由を選んで［再発行する］' : '内容を確かめて［印刷する］'}を押してください。${REREAD}`])
      }
      case 'slip-preview-changed': {
        const data = await load()
        if (!alive.current) return
        if (data === null) return onClose()
        const before = new Set(shown.rx.slips.map((s) => s.slipId))
        const added = (data.prescriptions.find((p) => p.prescriptionId === prescriptionId)?.slips ?? []).filter((s) => !before.has(s.slipId))
        return onClose({
          kind: 'warning',
          text: '窓を開いた後に、この処方箋に刷る内容（患者の情報・保険・医療機関の情報・交付年月日・再発行の回など）が変わりました。何も発行していません。新しい内容を確かめてから印刷してください。',
          more:
            added.length === 0
              ? undefined
              : `${added.map((s) => `第${s.issueNumber}回が ${formatTime(s.issuedAt)} に発行されています（${s.issuedBy.displayName ?? '別の職員'}）。`).join('')}もう1枚要るかを確かめてください。`,
        })
      }
      case 'version-not-latest': {
        const data = await load()
        if (!alive.current) return
        return onClose(data === null ? undefined : { kind: 'warning', text: versionChangedText(data, prescriptionId) })
      }
      case 'prescription-cancelled':
        await load()
        if (alive.current) onClose({ kind: 'warning', text: 'この処方は取消されました。何も発行していません。処方箋は刷れません。' })
        return
      case 'slip-not-current':
        await load()
        if (alive.current) onClose({ kind: 'warning', text: '発行は済んでいますが、その後に処方か紙の状態が変わったため、紙は刷れません。紙の一覧で、今の状態を確かめてください。' })
        return
      case 'correction-in-progress': {
        const data = await load()
        if (!alive.current) return
        const doctor = staffNameIn(data, body.author)
        if (issueNumber === null) return refused([`${notResent}${correctingText(doctor)}`])
        const by = staffNameIn(data, body.issuedBy)
        const at = typeof body.issuedAt === 'string' ? shortDateTime(body.issuedAt) : ''
        // 発行は済んでいる：同じ requestId・同じ本文のまま、印刷できるようになったかだけを確かめる
        setPhase({ kind: 'issued-correcting', text: `第${issueNumber}回の処方箋は発行済みです（${`${at} ${by ?? ''}`.trim()}）が、紙は刷れません。${correctingText(doctor)}` })
        return
      }
      case 'slip-not-printable': {
        const lines = blockerLines(blockersIn(body), null).map((l) => l.text)
        await load()
        if (alive.current) refused([`${notResent}この処方箋は刷れません。何も発行していません。`, ...lines])
        return
      }
      case 'prescription-context-mismatch':
        return refused([CONTEXT_MISMATCH])
      case 'encounter-cancelled':
        return refused(['この受付は取り消されています。処方箋は刷れません。'])
      default:
        return refused([`この内容では送れませんでした。窓を閉じ、紙の一覧で発行されたかを確かめてから、もう一度開いてください。（${type === '' ? '符号なし' : type}）`])
    }
  }

  const close = () => onClose()

  // ---- 印刷の後の窓（17.5） ----
  if (phase.kind === 'done') {
    const { issued } = phase
    const mine = handover.slipId === issued.slipId
    return (
      <Dialog title="処方箋を印刷しました" onCancel={close}>
        <SlipPatient patient={patient} />
        <SlipContext encounter={encounter} isToday={win?.isToday ?? true}>
          {win !== null && prescriptionHeading(win.rx)}
        </SlipContext>
        <DialogBody label="印刷の後に行うこと">
          <div className={styles.stack}>
            <div ref={doneRef} tabIndex={-1}>
              <Notice kind="done">
                第{issued.issueNumber}回の処方箋を発行し、印刷の画面を開きました（{formatTime(phase.at)}。発行の番号 <span className={styles.mono}>{issued.document.slipLabel}</span>
                ）。紙が出たか、氏名と発行の番号を確かめてください。
              </Notice>
            </div>
            {phase.lost && <Notice kind="warning">{LOST}</Notice>}
            {mine && handover.message !== null && <Notice kind={handover.message.kind}>{handover.message.text}</Notice>}
            <p>その場で患者に渡したら［渡したと記録する］を押してください。紙が出なかった・汚れたときは［紙が出なかった（再発行する）］を押してください。</p>
          </div>
        </DialogBody>
        <DialogActions
          cancel={
            <>
              <Button onClick={close}>後で渡す（閉じる）</Button>
              <Button onClick={onReissue}>紙が出なかった（再発行する）</Button>
            </>
          }
          action={
            <Button
              variant="primary"
              busy={handover.busy}
              busyText="記録しています…"
              onClick={() =>
                void onHandover(issued.slipId).then((next) => {
                  if (next === 'close' && alive.current) onClose()
                })
              }
            >
              渡したと記録する
            </Button>
          }
        />
      </Dialog>
    )
  }

  const form = slipForm(win?.rx ?? initial)
  const needsDoctor = win !== null && (win.rx.slipWaiver !== null || win.rx.firstSlipAfterServiceDate)
  const cannotCause = form !== 'reissue' ? null : cause === null ? '再発行できない理由：理由を選んでいません' : cause === 'other' && reason.trim() === '' ? '理由を入れると［再発行する］を押せます。' : reason.trim().length > REASON_MAX ? `再発行できない理由：理由は${REASON_MAX}文字以内で入れてください` : null
  const cannotDoctor = needsDoctor && !checked ? `${form === 'reissue' ? '再発行' : '印刷'}できない理由：医師に確かめたことにチェックしていません` : null
  const locked = phase.kind !== 'input'

  const submit = () => {
    if (win === null || phase.kind !== 'input' || cannotCause !== null || cannotDoctor !== null) return
    const reissue: IssueBody['reissue'] =
      form === 'first' ? undefined : form === 'correction' ? { cause: 'correction' } : cause === null ? undefined : { cause, ...(cause === 'other' ? { reason: reason.trim() } : {}) }
    void send(
      {
        requestId: requestId.current,
        patientId: patient.patientId,
        encounterId,
        versionId: win.rx.versionId,
        previewDigest: win.digest,
        ...(reissue !== undefined ? { reissue } : {}),
        ...(win.rx.slipWaiver !== null && checked ? { waiverAcknowledged: true as const } : {}),
      },
      false,
    )
  }
  const resend = () => {
    if (sent.current !== null) void send(sent.current, true)
  }

  return (
    <>
      <Dialog title={titles[form]} onCancel={close} focusTitle>
        <SlipPatient patient={patient} />
        <SlipContext encounter={encounter} isToday={win?.isToday ?? true}>
          {win !== null && (
            <>
              {prescriptionHeading(win.rx)}
              {win.rx.finalized !== null && `　確定 ${shortDateTime(win.rx.finalized.finalizedAt)} ${win.rx.finalized.finalizedBy.displayName ?? '不明な職員'}`}
            </>
          )}
        </SlipContext>
        {(notice !== null || phase.kind === 'unknown' || phase.kind === 'issued-correcting') && (
          <div ref={noticeRef} tabIndex={-1} className={styles.stack}>
            {notice !== null && (
              <Notice kind={notice.kind}>
                {notice.lines.map((text) => (
                  <div key={text}>{text}</div>
                ))}
              </Notice>
            )}
            {phase.kind === 'unknown' && (
              <Notice kind="error">発行できたかどうか確かめられませんでした。［発行されたか確かめる］を押してください（同じ内容で確かめるので、2枚目にはなりません）。</Notice>
            )}
            {phase.kind === 'issued-correcting' && (
              <Notice kind="warning">
                <div>{phase.text}</div>
                <div>訂正が破棄されたら、［印刷できるか確かめる］で同じ紙を刷れます。窓を閉じた後に刷るときは、再発行（理由「紙が出なかった」）になります。</div>
              </Notice>
            )}
          </div>
        )}
        {win === null ? (
          <p role="status">内容を読み込んでいます…</p>
        ) : (
          <DialogBody label="刷る内容">
            <IssueContent
              win={win}
              form={form}
              cause={cause}
              onCause={setCause}
              reason={reason}
              onReason={setReason}
              checked={checked}
              onChecked={setChecked}
              locked={locked}
              cannotCause={cannotCause}
              cannotDoctor={cannotDoctor}
            />
          </DialogBody>
        )}
        {(phase.kind === 'sending' || phase.kind === 'unknown') && (
          <p ref={progressRef} tabIndex={-1} role="status">
            {phase.kind === 'sending' && '発行しています… '}閉じても、発行は進んでいることがあります。閉じた後は、処方箋の画面の紙の一覧で確かめてください。
          </p>
        )}
        {phase.kind === 'printing' && <p role="status">印刷の画面を開いています…</p>}
        {phase.kind === 'input' && (cannotDoctor ?? cannotCause) !== null && <DialogCannot>{cannotDoctor ?? cannotCause}</DialogCannot>}
        <DialogActions
          cancel={<Button onClick={close}>{phase.kind === 'loading' || phase.kind === 'input' ? 'やめる' : '閉じる'}</Button>}
          action={
            phase.kind === 'unknown' ? (
              <Button variant="heavy" onClick={resend}>
                発行されたか確かめる
              </Button>
            ) : phase.kind === 'issued-correcting' ? (
              <Button variant="heavy" onClick={resend}>
                印刷できるか確かめる
              </Button>
            ) : (
              <Button variant="heavy" busy={phase.kind === 'sending' || phase.kind === 'printing'} busyText="発行しています…" disabled={phase.kind !== 'input' || cannotCause !== null || cannotDoctor !== null} onClick={submit}>
                {form === 'reissue' ? '再発行する' : '印刷する'}
              </Button>
            )
          }
        />
      </Dialog>
      {phase.kind === 'printing' && createPortal(<SlipPaper content={phase.issued.document} slipLabel={phase.issued.document.slipLabel} />, slipPrintRoot())}
    </>
  )
}

export const OTHER_PATIENT_TEXT = '別の患者を開いたため、発行の結果を画面に出しませんでした。発行は記録されています。処方箋の画面を開き直して、紙の一覧を確かめてください。'

/** 処方が一覧から消えている（発行が1枚もないまま院内へ訂正・取消された）。 */
const GONE = 'この処方は、院内処方に訂正されたか、取消されました。何も発行していません。処方箋は刷れません。'

/** 窓を開いた・読み直したら、刷れなくなっていた。 */
function unprintableText(data: EncounterSlips, prescriptionId: string): string {
  const rx = data.prescriptions.find((p) => p.prescriptionId === prescriptionId)
  return rx === undefined ? GONE : 'この処方箋は、今は刷れません。何も発行していません。下の「刷れない理由」を確かめてください。'
}

/** 窓を開いている間に処方が訂正された（17.6）。読み直した結果で文を分け、できない操作を頼まない。 */
function versionChangedText(data: EncounterSlips, prescriptionId: string): string {
  const rx = data.prescriptions.find((p) => p.prescriptionId === prescriptionId)
  if (rx === undefined) return GONE
  if (isInside(rx)) return '院内処方に訂正されました。何も発行していません。処方箋は刷れません。'
  const head = `処方が訂正されました（第${rx.versionNumber}版）。何も発行していません。`
  return rx.previewDigest !== null ? `${head}新しい内容を確かめてから印刷してください。` : `${head}下の「刷れない理由」を確かめてください。`
}

/** 刷る内容の全体（17.3）。値はすべて同じ 8.1 の応答のもので、別の口から集めず、画面で数えない。 */
function IssueContent({
  win,
  form,
  cause,
  onCause,
  reason,
  onReason,
  checked,
  onChecked,
  locked,
  cannotCause,
  cannotDoctor,
}: {
  win: Win
  form: Form
  cause: ReissueCause | null
  onCause: (cause: ReissueCause) => void
  reason: string
  onReason: (reason: string) => void
  checked: boolean
  onChecked: (checked: boolean) => void
  locked: boolean
  cannotCause: string | null
  cannotDoctor: string | null
}) {
  const { rx, preview } = win
  const nth = /第\d+回/.exec(preview.reissue?.headline ?? '')?.[0] ?? '次の回'
  const previous = rx.slips.at(-1)
  const outdated = rx.slips.filter((s) => s.status === 'outdated')
  const waiver = rx.slipWaiver
  const doctorCheck = (
    <>
      <label className={styles.choice}>
        <input type="checkbox" checked={checked} disabled={locked} onChange={(e) => onChecked(e.target.checked)} />
        医師に確かめ、刷ることにした
      </label>
      {cannotDoctor !== null && <p className={styles.cannot}>{cannotDoctor}</p>}
    </>
  )
  return (
    <div className={styles.stack}>
      {waiver !== null && (
        <Notice kind="warning">
          {doctorText(waiver.recordedBy.displayName)}がこの版の処方箋を出さないと記録しています（{shortDateTime(waiver.recordedAt)}。理由：{waiverReasonText(waiver)}）。刷る前に医師に確かめてください。
        </Notice>
      )}
      {rx.firstSlipAfterServiceDate && <Notice kind="warning">{firstLateText(win.serviceDate, preview)}</Notice>}
      {(waiver !== null || rx.firstSlipAfterServiceDate) && doctorCheck}
      {rx.usePeriodElapsed && (
        <Notice kind="warning">
          使用期間を過ぎています（交付年月日 {preview.slipDateText}。4日以内）。再発行しても、この処方箋は薬局で受け付けられません。刷る前に医師に相談してください。
        </Notice>
      )}
      {form === 'reissue' && (
        <>
          <fieldset className={styles.choices} disabled={locked}>
            <legend>再発行の理由</legend>
            {causes.map((c) => (
              <label key={c.cause} className={styles.choice}>
                <input type="radio" name="reissue-cause" checked={cause === c.cause} onChange={() => onCause(c.cause)} />
                {c.label}
              </label>
            ))}
            {cause === 'other' && (
              <TextField label="理由（200文字まで）" hint={NOTE_HINT} value={reason} readOnly={locked} onChange={(e) => onReason(e.target.value)} />
            )}
          </fieldset>
          {cannotCause !== null && <p className={styles.cannot}>{cannotCause}</p>}
          {cause === 'lost' && <Notice kind="warning">{LOST}</Notice>}
          <p>
            {nth}として再発行します。紙の上に「再発行（{nth}）」と、前の処方箋を使わない旨が刷られます。交付年月日は前の紙と同じ（{preview.slipDateText}）で、使用期間は延びません。
            {!rx.usePeriodElapsed && rx.usePeriodLastDate !== null && `薬局に出せるのは ${dateWithWeekday(rx.usePeriodLastDate)}までです。`}
          </p>
        </>
      )}
      {form === 'correction' && (
        <>
          <p className={styles.strong}>
            処方の訂正による再発行（{previous !== undefined ? `第${previous.versionNumber}版` : '前の版'} → 第{rx.versionNumber}版）
          </p>
          {outdated.length > 0 && (
            <Notice kind="warning">
              {outdated.map((s) => `第${s.issueNumber}回の紙（第${s.versionNumber}版）`).join('・')}の始末がまだです。新しい紙を刷っても、古い紙の始末は別に記録してください。
            </Notice>
          )}
        </>
      )}
      {form !== 'reissue' && <p>次の処方箋を発行して印刷します。発行は記録に残り、取り消せません。刷り直すと「再発行」になります。</p>}
      <table className={styles.lines}>
        <thead>
          <tr>
            <th scope="col">薬名</th>
            <th scope="col">分量</th>
            <th scope="col">用法及び用量・留意事項</th>
          </tr>
        </thead>
        <tbody>
          {preview.pages
            .flatMap((p) => p.lines)
            .map((l) => (
              <tr key={l.lineNo}>
                <td>
                  {l.lineNo}) {l.drugName}
                </td>
                <td>
                  {l.quantityLabel} {l.quantityText}
                </td>
                <td>
                  <div>{l.directionsText}</div>
                  {l.noteText !== null && <div>留意事項：{l.noteText}</div>}
                </td>
              </tr>
            ))}
        </tbody>
      </table>
      <dl className={styles.facts}>
        <dt>保険</dt>
        <dd>
          {insuranceText(preview)}
          {rx.insuranceOutOfPeriod && <strong>　保険の有効期間の外です（交付年月日の時点）</strong>}
        </dd>
        <dt>医療機関</dt>
        <dd>
          {preview.facility.name}（{preview.facility.address}）
        </dd>
        <dt>医師</dt>
        <dd>{preview.prescriber.signatureMode === 'seal' ? `${preview.prescriber.name ?? '（氏名なし）'}（記名押印。紙に押印してください）` : '署名（氏名は刷りません。紙に医師が署名してください）'}</dd>
        <dt>交付年月日</dt>
        <dd>
          {preview.slipDateText}
          {form === 'reissue' && '（前の紙と同じ）'}
          {rx.usePeriodElapsed && <strong>　使用期間を過ぎています</strong>}
        </dd>
        {(preview.reissue !== null || preview.remarks.length > 0) && (
          <>
            <dt>備考</dt>
            <dd>
              {[...(preview.reissue !== null ? [preview.reissue.remark] : []), ...preview.remarks].map((r) => (
                <div key={r}>{r}</div>
              ))}
            </dd>
          </>
        )}
        <dt>紙</dt>
        <dd>{pagesText(preview)}</dd>
      </dl>
      <p>印刷の画面で、用紙「A5」、余白「なし」、倍率「100%」、「ヘッダーとフッター」を外す、になっているかを確かめてください。</p>
    </div>
  )
}

/** 前の日の受付の処方を、初めて刷るときの注意（17.3）。日付は 8.1 の値で、画面で計算しない。 */
export function firstLateText(serviceDate: string, preview: SlipContent): string {
  return `この処方は ${dateWithWeekday(serviceDate)}の受付のもので、処方箋をまだ一度も発行していません。今刷ると、交付年月日が今日（${preview.slipDateText}）の新しい処方箋になり、薬局でそのまま使えます。刷る前に医師に確かめてください。`
}
