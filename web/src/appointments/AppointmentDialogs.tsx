// 画面AP4（来院せずにする）・AP5（予約を取り消す）・AP6（来院せずを戻す）のダイアログ（docs/specs/appointments.md 13.7〜13.9）。
// 来院せずと取り消しは、見出し・本文の1文目（何を記録するか）・使い分けの文・実行のボタンの文字で区別する（HZ-201）。
// どのダイアログにも対象の患者と予約の中身を出す（UI-5-1）。値は一覧（または画面Cの予約の節）の行の値で、本文の patientId もその行の患者。
// 最初のフォーカスはダイアログ（見出し）で、Enter 1回では実行しない（UI-5-4）。送信の間は実行のボタンを押せない（UI-5-6）。
// 組み立て（#823 の画面の設計5節）：見出し → 患者の枠 → 予約と状態 → 何が起きるか → 中身 → 押せない理由 → 失敗の知らせ → 操作の列。
import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { ForbiddenError, NetworkError, type ApiResult } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatPatientNumber, sexLabels, type Sex } from '../patients/format'
import type { PatientId } from '../patients/patientId'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, Notice, PatientNumber, TextField, ZeroLook } from '../ui'
import { cancelAppointment, changedStatus, markNoShow, revertNoShow, type AppointmentRow, type CancelReasonKind, type WriteResult } from './api'
import { appointmentStatusLabels, appointmentText, cancelReasonLabels, cancelReasonOrder, statusCell } from './format'
import styles from './AppointmentDialogs.module.css'

/** ダイアログに出す対象の患者（一覧の行の識別情報、または開いている患者）。 */
export type DialogPatient = {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly age: number
  readonly sex: Sex
}

export type DialogTarget = { readonly row: AppointmentRow; readonly patient: DialogPatient; readonly today: string }

export type DialogOutcome =
  /** 書けた。text は残す知らせ。 */
  | { kind: 'done'; text: string }
  /** サーバーの状態が画面と違うと分かった。一覧を読み直す。 */
  | { kind: 'stale' }
  /** 結果が分からないまま閉じた。text は残す知らせ（患者と予約つき）。予約を読み直す。 */
  | { kind: 'unknown'; text: string }
  | { kind: 'closed' }

/** 送信の途中で窓を閉じた後に届いた失敗（#820 の画面の設計9節）。denied：断られた。unknown：結果が分からない（予約を読み直す）。 */
export type LateFailure = { kind: 'denied' | 'unknown'; text: string }

type Props = {
  target: DialogTarget
  onClose: (outcome: DialogOutcome) => void
  /** 窓を閉じた後に、権限がない・結果が分からないと分かった。窓の外に、患者と予約つきで知らせる。 */
  onLateFailure: (failure: LateFailure) => void
  /** サーバーの状態が画面と違うと分かった（409 など）。ダイアログを開いたまま、後ろの一覧を読み直す。 */
  onStale?: () => void
}

const REASON_MAX = 200

function Identity({ target }: { target: DialogTarget }) {
  const p = target.patient
  return (
    <>
      <DialogPatient name={p.name} nameKana={p.nameKana} patientNumber={<PatientNumber value={p.patientNumber} />} birth={formatBirth(p.birthDate, p.age)} sex={sexLabels[p.sex]} />
      <DialogContext>
        <span>
          予約：{appointmentText(target.row, null)}　状態：{statusCell(target.row).text}
        </span>
      </DialogContext>
    </>
  )
}

function doneIdentity(target: DialogTarget): string {
  return `患者ID ${formatPatientNumber(target.patient.patientNumber)} ${target.patient.name}　${appointmentText(target.row, null)}`
}

/** 窓の外に残す失敗の知らせの、頭の文。 */
type OutsideTexts = { denied: string; unknown: string }
const noShowTexts: OutsideTexts = { denied: '来院せずにできませんでした', unknown: '来院せずにできたかどうか確かめられませんでした' }
const cancelTexts: OutsideTexts = { denied: '予約を取り消せませんでした', unknown: '予約を取り消せたかどうか確かめられませんでした' }
const revertTexts: OutsideTexts = { denied: '来院せずを戻せませんでした', unknown: '来院せずを戻せたかどうか確かめられませんでした' }

type Failure = { text: string; stale: boolean; unknown: boolean }

/** 書き込みの失敗を、出す文と次の扱いにする（13.7 の応答）。 */
function failureOf(r: Extract<ApiResult<WriteResult>, { ok: false }>, extra: (type: string, body: Record<string, unknown>) => string | null): Failure {
  const p = r.problem
  const special = extra(p.type, p.body)
  if (special !== null) return { text: special, stale: true, unknown: false }
  if (p.status === 409 && p.type === 'appointment-changed') {
    const now = changedStatus(p.body)
    return { text: `この予約は、一覧を読んだ後に変更されています${now === null ? '' : `（今の状態：${appointmentStatusLabels[now]}）`}。一覧を読み直しました。`, stale: true, unknown: false }
  }
  if (p.status === 409 && p.type === 'appointment-patient-mismatch') return { text: '予約の患者が一覧と違います。一覧を読み直しました。', stale: true, unknown: false }
  if (p.status === 409 && p.type === 'appointment-transition-not-allowed') return { text: '今の予約の状態では、この操作はできません。一覧を読み直しました。', stale: true, unknown: false }
  if (p.status === 422 && p.type === 'appointment-not-yet-due') return { text: '予約の日の前は、来院せずにできません。', stale: true, unknown: false }
  if (p.status === 404) return { text: 'この予約が見つかりませんでした。一覧を読み直しました。', stale: true, unknown: false }
  if (p.status === 400) return { text: '入力を確かめてください。', stale: false, unknown: false }
  return { text: '', stale: false, unknown: true }
}

/**
 * 送信と失敗の扱い（3つのダイアログで同じ）。結果が分からない失敗では、同じ expectedSequence で送り直させる（10.1）。
 * 窓を閉じた後に届いた失敗は、窓の外の知らせにする。一度でも結果が分からなかった後は、続く送信が断られても「できませんでした」と言い切らない
 * （前の送信が届いているかもしれない）。
 */
function useSend({ target, onClose, onStale, onLateFailure }: Props, outside: OutsideTexts) {
  const [sending, setSending] = useState(false)
  const inFlight = useRef(false)
  const [failure, setFailure] = useState<Failure | null>(null)
  const [maybeSaved, setMaybeSaved] = useState(false)
  const maybeSavedNow = useRef(false)
  /** 窓が閉じた（この部品が消えた）。 */
  const gone = useRef(false)
  useEffect(() => {
    gone.current = false
    return () => {
      gone.current = true
    }
  }, [])
  const failureText = useFailureText()
  const unknownText = `${outside.unknown}：${doneIdentity(target)}。予約の今の状態を見て、変わっていなければ、もう一度操作してください。`
  const fail = (f: Failure, denied: boolean) => {
    if (f.unknown) {
      maybeSavedNow.current = true
      setMaybeSaved(true)
    }
    setFailure(f)
    if (f.stale) onStale?.()
    else if (gone.current) onLateFailure(denied && !maybeSavedNow.current ? { kind: 'denied', text: `${outside.denied}：${doneIdentity(target)}。${f.text}` } : { kind: 'unknown', text: unknownText })
  }
  const send = async (
    call: () => Promise<ApiResult<WriteResult>>,
    doneText: string,
    extra: (type: string, body: Record<string, unknown>) => string | null = () => null,
  ) => {
    if (inFlight.current) return
    inFlight.current = true
    setSending(true)
    setFailure(null)
    try {
      const r = await call()
      if (r.ok) onClose({ kind: 'done', text: doneText })
      else {
        const f = failureOf(r, extra)
        fail(f, !f.unknown)
      }
    } catch (e) {
      if (e instanceof NetworkError) fail({ text: '', stale: false, unknown: true }, false)
      else {
        const text = failureText(e, 'できませんでした')
        if (text === '') setFailure(null)
        else fail({ text, stale: false, unknown: false }, e instanceof ForbiddenError)
      }
    } finally {
      inFlight.current = false
      setSending(false)
    }
  }
  /** Esc・［やめる］・［閉じる］で閉じる。 */
  const leave = () => onClose(failure?.stale === true ? { kind: 'stale' } : maybeSaved && !sending ? { kind: 'unknown', text: unknownText } : { kind: 'closed' })
  return { sending, failure, send, leave }
}

/** 失敗の知らせ（操作の列のすぐ上。スクロールする区画の外）。結果が分からないときは、送り直しの案内にする。 */
function FailureNotice({ failure, unknownText }: { failure: Failure; unknownText: string }) {
  return failure.unknown ? <Notice kind="warning">{unknownText}</Notice> : <Notice kind="error">{failure.text}</Notice>
}

/**
 * 操作の列。断られた後（stale）は、実行のボタンをなくし、左の［やめる］の場所に［閉じる］を出す。
 * 実行のボタンのあった右に［閉じる］を置くと、続けて押した2回目が閉じてしまい、断られた理由を読めない（UI-5-6）。
 */
function Actions({ stale, sending, onClose, staleExtra, action }: { stale: boolean; sending: boolean; onClose: () => void; staleExtra?: ReactNode; action: ReactNode }) {
  if (stale)
    return (
      <DialogActions
        cancel={
          <>
            <Button key="close" onClick={onClose}>
              閉じる
            </Button>
            {staleExtra}
          </>
        }
        action={null}
      />
    )
  return (
    <DialogActions
      cancel={
        <Button key="cancel" disabled={sending} onClick={onClose}>
          やめる
        </Button>
      }
      action={action}
    />
  )
}

/** 画面AP4：来院せずにする（中くらい。13.7）。 */
export function NoShowDialog(props: Props) {
  const { target } = props
  const { sending, failure, send, leave } = useSend(props, noShowTexts)
  const unknown = failure?.unknown === true
  return (
    <ZeroLook>
      <Dialog title="来院せずにする" onCancel={leave}>
        <Identity target={target} />
        <p>予約の日に来院しなかったことを記録します。</p>
        <ul className={styles.notes}>
          <li>患者から連絡があって予約をやめるときは、これでなく［予約を取り消す］を使います。</li>
          <li>後で来院したときは「来院せずを戻す」で戻せます（どちらも履歴に残ります）。</li>
        </ul>
        {failure !== null && <FailureNotice failure={failure} unknownText="来院せずにできたかどうか確かめられませんでした。［来院せずにしたか確かめる］を押してください（同じ内容でもう一度送ります。二重にはなりません）。" />}
        <Actions
          stale={failure?.stale === true}
          sending={sending}
          onClose={leave}
          action={
            <Button
              variant="primary"
              busy={sending}
              busyText="送っています…"
              onClick={() => void send(() => markNoShow(target.row.appointmentId, target.patient.patientId, target.row.lastSequence), `来院せずにしました：${doneIdentity(target)}`)}
            >
              {unknown ? '来院せずにしたか確かめる' : '来院せずにする'}
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}

/** 画面AP6：来院せずを戻す（中くらい。13.9）。 */
export function RevertNoShowDialog(props: Props) {
  const { target } = props
  const { sending, failure, send, leave } = useSend(props, revertTexts)
  const [reason, setReason] = useState('')
  const trimmed = reason.trim()
  const tooLong = trimmed.length > REASON_MAX
  const unknown = failure?.unknown === true
  return (
    <ZeroLook>
      <Dialog title="来院せずを戻す" onCancel={leave}>
        <Identity target={target} />
        <p>
          来院せずを取り消し、予約済みに戻します（戻したことは履歴に残ります）。来院した患者を受け付けるときは、［来院せずを戻して受け付ける］を使うと1回で済みます。
        </p>
        <ReasonField label={`戻す理由（任意。${REASON_MAX}文字まで）`} value={reason} disabled={sending || unknown} onChange={setReason} />
        {target.row.serviceDate < target.today && <p>この予約は予約の日を過ぎているため、戻すと一覧では「要対応：予約日を過ぎて未処理」になります。</p>}
        {failure !== null && <FailureNotice failure={failure} unknownText="戻せたかどうか確かめられませんでした。［戻したか確かめる］を押してください（同じ内容でもう一度送ります。二重にはなりません）。" />}
        <Actions
          stale={failure?.stale === true}
          sending={sending}
          onClose={leave}
          action={
            <Button
              variant="primary"
              busy={sending}
              busyText="送っています…"
              disabled={tooLong}
              onClick={() =>
                void send(
                  () => revertNoShow(target.row.appointmentId, target.patient.patientId, target.row.lastSequence, trimmed === '' ? null : trimmed),
                  `来院せずを戻しました：${doneIdentity(target)}`,
                )
              }
            >
              {unknown ? '戻したか確かめる' : '来院せずを戻す'}
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}

/** 理由の欄（AP5・AP6）。欄の Enter では送らない（UI-5-4）。 */
function ReasonField({ label, value, disabled, onChange }: { label: string; value: string; disabled: boolean; onChange: (value: string) => void }) {
  const length = value.trim().length
  return (
    <TextField
      label={label}
      fill
      className={styles.reason}
      value={value}
      disabled={disabled}
      error={length > REASON_MAX ? `理由は${REASON_MAX}文字以内で入れてください（いま ${length}文字）` : null}
      onChange={(e) => onChange(e.target.value)}
      onKeyDown={(e) => {
        if (e.key === 'Enter') e.preventDefault()
      }}
    />
  )
}

type CancelProps = Props & {
  /** ［来院せずにするに切り替える］：このダイアログを閉じて、同じ予約で来院せずにするのダイアログを開く（入力した理由は捨てる）。 */
  onSwitchToNoShow: () => void
  /** 409 appointment-arrived の［受付一覧で見る］（受付の一覧を見られる職員だけ）。 */
  onShowEncounter?: (encounterId: string | null) => void
}

/** 画面AP5：予約を取り消す（重い。13.8）。 */
export function CancelAppointmentDialog(props: CancelProps) {
  const { target, onSwitchToNoShow, onShowEncounter } = props
  const { sending, failure, send, leave } = useSend(props, cancelTexts)
  const [kind, setKind] = useState<CancelReasonKind | null>(null)
  const [reason, setReason] = useState('')
  const [arrivedEncounter, setArrivedEncounter] = useState<string | null | undefined>(undefined)
  const trimmed = reason.trim()
  const tooLong = trimmed.length > REASON_MAX
  const needsText = kind === 'other' && trimmed === ''
  const unknown = failure?.unknown === true
  const locked = sending || unknown
  const pastOrToday = target.row.serviceDate <= target.today
  const blocked = kind === null ? '理由の種類を選ぶと［取り消す］を押せます' : needsText ? '「その他」のときは理由を入れると［取り消す］を押せます' : null

  // 「その他」を選ぶと理由が必須になる。高さの低い画面では欄が区画の下に隠れるので、見える所まで区画を送る。
  // フォーカスは動かさない（動かすと、矢印キーで種類を選べなくなる）。
  const reasonRef = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    if (kind === 'other') reasonRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [kind])

  return (
    <ZeroLook>
      <Dialog title="予約を取り消す" onCancel={leave}>
        <Identity target={target} />
        <p>取り消した予約は元に戻せません。必要なら新しく予約を作ります。予約一覧には「取り消し」として残ります。</p>
        {/* 高さの低い画面では、この区画だけがスクロールする。患者・元に戻せないこと・押せない理由・失敗の知らせ・操作の列は、いつも見える */}
        <DialogBody label="取り消しの内容">
          <div className={styles.content}>
            {/* 断られた後は出さない（来院済みなのに「来院しなかったのなら」と読ませない）。結果が分からない間は、取り消せているかもしれないので押せない */}
            {pastOrToday && failure?.stale !== true && (
              <Notice kind="warning">
                <p className={styles.line}>{target.row.serviceDate === target.today ? 'この予約は本日の予約です。' : 'この予約は予約の日を過ぎています。'}</p>
                <p className={styles.line}>予約の日に来院しなかったのなら、取り消しでなく「来院せず」にします。</p>
                <p className={styles.line}>取り消した予約は、受診が途切れた患者の確認の対象から外れます。</p>
                <Button disabled={locked} onClick={onSwitchToNoShow}>
                  来院せずにするに切り替える
                </Button>
              </Notice>
            )}
            <fieldset className={styles.choices}>
              <legend>取り消す理由の種類*</legend>
              {cancelReasonOrder.map((k) => (
                <label key={k} className={styles.choice}>
                  <input type="radio" name="cancel-reason-kind" value={k} checked={kind === k} disabled={locked} onChange={() => setKind(k)} />
                  {cancelReasonLabels[k]}
                </label>
              ))}
            </fieldset>
            {kind === 'entered_in_error' && <p className={styles.hint}>別の患者で予約していたときは、正しい患者を開いて予約を作り直してください。</p>}
            <div ref={reasonRef}>
              <ReasonField label={`理由（「その他」のときは必須。${REASON_MAX}文字まで）`} value={reason} disabled={locked} onChange={setReason} />
            </div>
          </div>
        </DialogBody>
        {blocked !== null && <DialogCannot>{blocked}</DialogCannot>}
        {failure !== null && <FailureNotice failure={failure} unknownText="取り消せたかどうか確かめられませんでした。［取り消したか確かめる］を押してください（同じ内容でもう一度送ります。二重にはなりません）。" />}
        <Actions
          stale={failure?.stale === true}
          sending={sending}
          onClose={leave}
          staleExtra={arrivedEncounter !== undefined && onShowEncounter !== undefined && <Button onClick={() => onShowEncounter(arrivedEncounter)}>受付一覧で見る</Button>}
          action={
            <Button
              variant="heavy"
              busy={sending}
              busyText="取り消しています…"
              disabled={kind === null || needsText || tooLong}
              onClick={() => {
                if (kind === null) return
                void send(
                  () => cancelAppointment(target.row.appointmentId, target.patient.patientId, target.row.lastSequence, kind, trimmed === '' ? null : trimmed),
                  `予約を取り消しました（${cancelReasonLabels[kind]}）：${doneIdentity(target)}`,
                  (type, body) => {
                    if (type !== 'appointment-arrived') return null
                    setArrivedEncounter(typeof body.encounterId === 'string' ? body.encounterId : null)
                    return 'この予約は来院済みのため取り消せません。受付が誤りなら、受付一覧で受付を取り消してください（予約は予約済みに戻ります）。'
                  },
                )
              }}
            >
              {unknown ? '取り消したか確かめる' : '取り消す'}
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}
