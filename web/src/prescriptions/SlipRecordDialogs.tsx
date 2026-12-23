// 古い紙の始末と、出さないの記録の窓（docs/specs/prescription-slips.md 17.5・7.4・7.7。見本 ps-settle.html）。
// どちらも取り消せない記録なので、どの紙・どの版かを文字で出し、選ぶまで押せない。送った内容は、結果が分からない間は同じ本文のまま確かめ直す。
import { useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import type { EncounterDetail } from '../reception/api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, formatTime, Notice, TextField } from '../ui'
import { recordSettlement, recordWaiver, type EncounterSlips, type IssuedSlip, type SettlementOutcome, type SlipPrescription, type WaiverReason } from './slipsApi'
import { CONTEXT_MISMATCH, DENIED, NOTE_HINT, useAlive, type SlipMessage, type SlipsLoad } from './slipFlow'
import { SlipContext, SlipPatient } from './slipShared'
import { doctorText, handoverAdvice, isCancelled, isInside, prescriptionHeading, settlementText, shortDateTime, slipStatusText, staffNameIn } from './slipText'
import styles from './Slips.module.css'

const NOTE_MAX = 200
const UNKNOWN = '記録できたかどうか確かめられませんでした。［記録されたか確かめる］を押してください（同じ内容で確かめるので、二重には記録しません）。'

type Phase = 'input' | 'sending' | 'unknown'

/** 送る・確かめ直すの共通の流れ。後始末（409 の文）は窓ごとに違うので、答えだけを返す。 */
function useRecord<T>(late: () => void) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const [phase, setPhase] = useState<Phase>('input')
  const [error, setError] = useState<string | null>(null)
  const inFlight = useRef(false)
  /** 結果が分からない間に送り直す要求（同じ requestId・同じ本文）。 */
  const pending = useRef<(() => Promise<ApiResult<T>>) | null>(null)

  /** 答えが決まったら返す。結果が分からない・権限がない・窓が消えたときは null。 */
  const send = async (request: () => Promise<ApiResult<T>>): Promise<ApiResult<T> | null> => {
    if (inFlight.current) return null
    inFlight.current = true
    const resend = pending.current !== null
    pending.current = request
    setError(null)
    setPhase('sending')
    try {
      const r = await request()
      if (!alive.current) {
        // 閉じた後に届いた：PS の紙の一覧を読み直して、記録されたかを見せる
        late()
        return null
      }
      if (!r.ok && r.problem.status >= 500) {
        setPhase('unknown')
        return null
      }
      pending.current = null
      return r
    } catch (e) {
      if (!alive.current) {
        // 閉じた後に届いた：PS の紙の一覧を読み直して、記録されたかを見せる
        late()
        return null
      }
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return null
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        setError(DENIED)
        if (!resend) pending.current = null
        setPhase(resend ? 'unknown' : 'input')
        return null
      }
      setPhase('unknown')
      return null
    } finally {
      inFlight.current = false
    }
  }
  /** 断られた：窓を閉じずに文を出し、直せるようにする。 */
  const refuse = (text: string) => {
    setError(text)
    setPhase('input')
  }
  return { phase, error, alive, pending, send, refuse }
}

function RecordNotices({ phase, error }: { phase: Phase; error: string | null }) {
  const ref = useRef<HTMLDivElement>(null)
  const shown = error !== null || phase === 'unknown'
  useEffect(() => {
    if (shown) ref.current?.focus()
  }, [shown, error, phase])
  if (!shown) return null
  return (
    <div ref={ref} tabIndex={-1} className={styles.stack}>
      {error !== null && <Notice kind="error">{error}</Notice>}
      {phase === 'unknown' && <Notice kind="error">{UNKNOWN}</Notice>}
    </div>
  )
}

const refusedText = (type: string): string => {
  if (type === 'prescription-context-mismatch') return CONTEXT_MISMATCH
  return `この内容では記録できませんでした。窓を閉じ、処方箋の画面で今の状態を確かめてから、もう一度開いてください。（${type === '' ? '符号なし' : type}）`
}

type Common = {
  patient: PatientDetail
  encounter: EncounterDetail
  encounterId: string
  isToday: boolean
  rx: SlipPrescription
  myName: string
  load: SlipsLoad
  onClose: (message?: SlipMessage) => void
}

// ---- 古い紙の始末（7.4） ----

const settleTitle = (status: string): string => (status === 'outdated' ? '古い処方箋の始末を記録する' : status === 'replaced' ? '前の紙の始末を記録する' : '今の紙の始末を記録する')

/** 紙の状態と、その下の文（17.5 の表）。取り消せない記録を、古い紙のつもりで今の紙に押させない（臨床安全の S4）。 */
function StatusText({ slip, rx }: { slip: IssuedSlip; rx: SlipPrescription }) {
  if (slip.status === 'outdated') {
    if (isCancelled(rx)) {
      const by = rx.outdatedBy
      return (
        <p>
          紙の状態：<strong>古い版の紙</strong>。処方が取消されました{by !== null && `（${shortDateTime(by.at)} ${by.by.displayName ?? '不明な職員'}）`}。
        </p>
      )
    }
    const finalized = rx.finalized === null ? '' : `。確定 ${shortDateTime(rx.finalized.finalizedAt)} ${rx.finalized.finalizedBy.displayName ?? '不明な職員'}`
    return (
      <p>
        紙の状態：<strong>古い版の紙</strong>（この紙は第{slip.versionNumber}版）。今の処方は第{rx.versionNumber}版（{isInside(rx) ? '院内' : '院外'}
        {finalized}）です。
      </p>
    )
  }
  if (slip.status === 'replaced') {
    return (
      <p>
        紙の状態：<strong>再発行で置き換わった紙</strong>。この紙は再発行で置き換わった紙です。前の紙が見つかって返ってきたときに記録してください。
      </p>
    )
  }
  return (
    <>
      <p>
        紙の状態：<strong>{slipStatusText(slip.status, null)}</strong>
      </p>
      <Notice kind="warning">
        この紙は今の紙です。始末を記録すると、この処方の有効な処方箋がなくなります。患者が紙を返したとき、または紙を刷らなかったときだけ記録してください。古い版の紙を始末するときは、閉じて、その紙の行の［始末を記録する］を押してください。
      </Notice>
    </>
  )
}

const outcomes: readonly { outcome: SettlementOutcome; label: string }[] = [
  { outcome: 'retrieved', label: '回収した（手元で破棄した。刷られなかった紙もこちら）' },
  { outcome: 'pharmacy_notified', label: '薬局に連絡した（紙が手元にない）' },
]

export function SettleDialog({ patient, encounter, encounterId, isToday, rx, slip, myName, load, onClose }: Common & { slip: IssuedSlip }) {
  const { phase, error, alive, pending, send, refuse } = useRecord<{ settledAt: string; currentSlipSettled: boolean }>(() => void load())
  const [outcome, setOutcome] = useState<SettlementOutcome | null>(null)
  const [note, setNote] = useState('')
  const first = useRef<HTMLInputElement>(null)
  const locked = phase !== 'input'
  const cannot = outcome === null ? '記録できない理由：回収したか、薬局に連絡したかを選んでいません' : note.trim().length > NOTE_MAX ? `記録できない理由：補足は${NOTE_MAX}文字以内で入れてください` : null

  const run = async (request: () => ReturnType<typeof recordSettlement>) => {
    const r = await send(request)
    if (r === null) return
    if (r.ok) {
      void load()
      onClose({
        kind: 'done',
        text: `第${slip.issueNumber}回の紙（発行の番号 ${slip.slipLabel}）の始末を記録しました（${formatTime(r.value.settledAt)}。${settlementText(outcome ?? '')}）。`,
        more: r.value.currentSlipSettled ? 'この処方の処方箋で有効なものがなくなりました。患者に紙が要るなら［再発行する］で刷ってください。' : undefined,
      })
      return
    }
    if (r.problem.type === 'slip-already-settled') {
      const data = await load()
      if (!alive.current) return
      const by = staffNameIn(data, r.problem.body.settledBy)
      const at = typeof r.problem.body.settledAt === 'string' ? formatTime(r.problem.body.settledAt) : '時刻は不明'
      onClose({ kind: 'warning', text: by !== null && by === myName ? `あなたが先に記録しています（${at}）。` : `この紙は別の職員${by !== null ? `（${by}）` : ''}が先に始末を記録しました（${at}）。` })
      return
    }
    refuse(refusedText(r.problem.type))
  }
  const submit = () => {
    if (outcome === null || cannot !== null) return
    const body = { requestId: crypto.randomUUID(), patientId: patient.patientId, encounterId, outcome, ...(note.trim() !== '' ? { note: note.trim() } : {}) }
    void run(() => recordSettlement(slip.slipId, body))
  }

  return (
    <Dialog title={settleTitle(slip.status)} onCancel={() => onClose()} initialFocus={first}>
      <SlipPatient patient={patient} />
      <SlipContext encounter={encounter} isToday={isToday}>
        <strong>
          第{slip.issueNumber}回　版{slip.versionNumber}
        </strong>
        　発行 {shortDateTime(slip.issuedAt)} {slip.issuedBy.displayName ?? '不明な職員'}　発行の番号 <span className={styles.mono}>{slip.slipLabel}</span>
      </SlipContext>
      <RecordNotices phase={phase} error={error} />
      <DialogBody label="始末の内容">
        <div className={styles.stack}>
          <StatusText slip={slip} rx={rx} />
          <p>{handoverAdvice(slip)}</p>
          <fieldset className={styles.choices} disabled={locked}>
            <legend>どちらで記録しますか</legend>
            {outcomes.map((o, i) => (
              <label key={o.outcome} className={styles.choice}>
                <input ref={i === 0 ? first : undefined} type="radio" name="settlement-outcome" checked={outcome === o.outcome} onChange={() => setOutcome(o.outcome)} />
                {o.label}
              </label>
            ))}
          </fieldset>
          <TextField label="補足（任意。200文字まで）" hint={`例：架空薬局に電話 10:40。${NOTE_HINT}`} value={note} readOnly={locked} onChange={(e) => setNote(e.target.value)} />
          <p>この紙の始末を記録します。記録した後は直せません。</p>
        </div>
      </DialogBody>
      {phase === 'input' && cannot !== null && <DialogCannot>{cannot}</DialogCannot>}
      <DialogActions
        cancel={<Button onClick={() => onClose()}>{phase === 'input' ? 'やめる' : '閉じる'}</Button>}
        action={
          phase === 'unknown' ? (
            <Button variant="heavy" onClick={() => pending.current !== null && void run(pending.current)}>
              記録されたか確かめる
            </Button>
          ) : (
            <Button variant="heavy" busy={phase === 'sending'} busyText="記録しています…" disabled={cannot !== null} onClick={submit}>
              始末を記録する
            </Button>
          )
        }
      />
    </Dialog>
  )
}

// ---- 出さないの記録（7.7。医師だけ） ----

const waiverReasons: readonly { reason: WaiverReason; label: string }[] = [
  { reason: 'pharmacy_inquiry', label: '薬局の問い合わせで変更に同意し、薬局が調剤を済ませた' },
  { reason: 'not_handed_to_patient', label: 'この版の紙を患者に渡さない（医師の判断）' },
  { reason: 'other', label: 'その他（理由を書く）' },
]

/** 断られたときの文（17.5 の表。どれも「記録していません。」で始める）。 */
function waiverRefusedText(type: string, body: Record<string, unknown>, data: EncounterSlips | null, myName: string): string | null {
  switch (type) {
    case 'version-not-latest':
      return `記録していません。処方が訂正されました${typeof body.latestVersionNumber === 'number' ? `（第${body.latestVersionNumber}版）` : ''}。新しい内容を確かめてください。`
    case 'correction-in-progress':
      return `記録していません。${doctorText(staffNameIn(data, body.author))}が処方を訂正中です。訂正を確定するか破棄してから記録してください。`
    case 'prescription-cancelled':
      return '記録していません。この処方は取消されています。出さないの記録は要りません。'
    case 'not-outside-dispensing':
      return '記録していません。この処方は院内処方に訂正されています。出さないの記録は要りません。'
    case 'slip-waiver-not-applicable':
      return '記録していません。この版の処方箋はもう印刷されています。紙を患者に渡さないときは、紙の行の［始末を記録する］で記録してください。'
    case 'slip-waiver-already-recorded': {
      const by = staffNameIn(data, body.recordedBy)
      const at = typeof body.recordedAt === 'string' ? formatTime(body.recordedAt) : '時刻は不明'
      return by !== null && by === myName ? `記録していません。あなたが先に記録しています（${at}）。` : `記録していません。別の医師${by !== null ? `（${by}）` : ''}が先に記録しています（${at}）。`
    }
    default:
      return null
  }
}

export function WaiverDialog({ patient, encounter, encounterId, isToday, rx, myName, load, onClose }: Common) {
  const { phase, error, alive, pending, send, refuse } = useRecord<{ recordedAt: string }>(() => void load())
  const [reason, setReason] = useState<WaiverReason | null>(null)
  const [note, setNote] = useState('')
  const first = useRef<HTMLInputElement>(null)
  const locked = phase !== 'input'
  const cannot =
    reason === null
      ? '記録できない理由：理由を選んでいません'
      : reason === 'other' && note.trim() === ''
        ? '記録できない理由：「その他」のときは、補足に理由を入れてください'
        : note.trim().length > NOTE_MAX
          ? `記録できない理由：補足は${NOTE_MAX}文字以内で入れてください`
          : null
  const old = rx.slips.filter((s) => s.status === 'outdated')

  const run = async (request: () => ReturnType<typeof recordWaiver>) => {
    const r = await send(request)
    if (r === null) return
    if (r.ok) {
      void load()
      onClose({ kind: 'done', text: `第${rx.versionNumber}版の処方箋を出さないと記録しました（${formatTime(r.value.recordedAt)}）。` })
      return
    }
    const data = await load()
    if (!alive.current) return
    const text = waiverRefusedText(r.problem.type, r.problem.body, data, myName)
    if (text !== null) onClose({ kind: 'warning', text })
    else refuse(refusedText(r.problem.type))
  }
  const submit = () => {
    if (reason === null || cannot !== null) return
    const body = { requestId: crypto.randomUUID(), patientId: patient.patientId, encounterId, versionId: rx.versionId, reason, ...(note.trim() !== '' ? { note: note.trim() } : {}) }
    void run(() => recordWaiver(rx.prescriptionId, body))
  }

  return (
    <Dialog title="この版の処方箋を出さないと記録する" onCancel={() => onClose()} initialFocus={first}>
      <SlipPatient patient={patient} />
      <SlipContext encounter={encounter} isToday={isToday}>
        {prescriptionHeading(rx)}
        {rx.finalized !== null && `　確定 ${shortDateTime(rx.finalized.finalizedAt)} ${rx.finalized.finalizedBy.displayName ?? '不明な職員'}`}
      </SlipContext>
      <RecordNotices phase={phase} error={error} />
      <DialogBody label="出さないの記録の内容">
        <div className={styles.stack}>
          <p>
            前の版の紙：
            {rx.slips.map((s) => `第${s.issueNumber}回（第${s.versionNumber}版）${slipStatusText(s.status, s.settlement?.outcome ?? null)}`).join('、') || 'なし'}
          </p>
          <fieldset className={styles.choices} disabled={locked}>
            <legend>理由</legend>
            {waiverReasons.map((w, i) => (
              <label key={w.reason} className={styles.choice}>
                <input ref={i === 0 ? first : undefined} type="radio" name="waiver-reason" checked={reason === w.reason} onChange={() => setReason(w.reason)} />
                {w.label}
              </label>
            ))}
          </fieldset>
          <TextField label={`補足（${reason === 'other' ? '「その他」のときは必ず入れる' : '任意'}。200文字まで）`} hint={NOTE_HINT} value={note} readOnly={locked} onChange={(e) => setNote(e.target.value)} />
          <p>
            第{rx.versionNumber}版の処方箋を出さないと記録します。記録は取り消せません。後で紙が要るときは印刷できます。
            {old.length > 0 && `古い版の紙（${old.map((s) => `第${s.issueNumber}回`).join('・')}）の始末は、この記録では済みません。`}
          </p>
        </div>
      </DialogBody>
      {phase === 'input' && cannot !== null && <DialogCannot>{cannot}</DialogCannot>}
      <DialogActions
        cancel={<Button onClick={() => onClose()}>{phase === 'input' ? 'やめる' : '閉じる'}</Button>}
        action={
          phase === 'unknown' ? (
            <Button variant="heavy" onClick={() => pending.current !== null && void run(pending.current)}>
              記録されたか確かめる
            </Button>
          ) : (
            <Button variant="heavy" busy={phase === 'sending'} busyText="記録しています…" disabled={cannot !== null} onClick={submit}>
              出さないと記録する
            </Button>
          )
        }
      />
    </Dialog>
  )
}
