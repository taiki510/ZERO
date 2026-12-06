// 画面AP4（来院せずにする）・AP5（予約を取り消す）・AP6（来院せずを戻す）のダイアログ（docs/specs/appointments.md 13.7〜13.9）。
// 来院せずと取り消しは、見出し・本文の1文目（何を記録するか）・使い分けの文・実行のボタンの文字で区別する（HZ-201）。
// どのダイアログにも対象の患者と予約の中身を出す（UI-5-1）。値は一覧（または画面Cの予約の節）の行の値で、本文の patientId もその行の患者。
// 最初のフォーカスはダイアログ（見出し）で、Enter 1回では実行しない（UI-5-4）。送信の間は実行のボタンを押せない（UI-5-6）。
import { useRef, useState } from 'react'
import { NetworkError, type ApiResult } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatPatientNumber, sexLabels, type Sex } from '../patients/format'
import type { PatientId } from '../patients/patientId'
import { Dialog, Notice, PatientNumber } from '../patients/ui'
import { cancelAppointment, changedStatus, markNoShow, revertNoShow, type AppointmentRow, type CancelReasonKind, type WriteResult } from './api'
import { appointmentStatusLabels, appointmentText, cancelReasonLabels, cancelReasonOrder, statusCell } from './format'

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

type Outcome =
  /** 書けた。text は残す知らせ。 */
  | { kind: 'done'; text: string }
  /** サーバーの状態が画面と違うと分かった。一覧を読み直す。 */
  | { kind: 'stale' }
  | { kind: 'closed' }

type Props = {
  target: DialogTarget
  onClose: (outcome: Outcome) => void
  /** サーバーの状態が画面と違うと分かった（409 など）。ダイアログを開いたまま、後ろの一覧を読み直す。 */
  onStale?: () => void
}

const REASON_MAX = 200

function Identity({ target }: { target: DialogTarget }) {
  const p = target.patient
  return (
    <>
      <p className="dialog-identity">
        患者ID <PatientNumber value={p.patientNumber} />　{p.name}（{p.nameKana}）　{formatBirth(p.birthDate, p.age)}　{sexLabels[p.sex]}
      </p>
      <p>
        予約：{appointmentText(target.row, null)}　状態：{statusCell(target.row).text}
      </p>
    </>
  )
}

function doneIdentity(target: DialogTarget): string {
  return `患者ID ${formatPatientNumber(target.patient.patientNumber)} ${target.patient.name}　${appointmentText(target.row, null)}`
}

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

/** 送信と失敗の扱い（3つのダイアログで同じ）。結果が分からない失敗では、同じ expectedSequence で送り直させる（10.1）。 */
function useSend(onClose: Props['onClose'], onStale?: () => void) {
  const [sending, setSending] = useState(false)
  const inFlight = useRef(false)
  const [failure, setFailure] = useState<Failure | null>(null)
  const failureText = useFailureText()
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
      if (r.ok) {
        onClose({ kind: 'done', text: doneText })
        return
      }
      const f = failureOf(r, extra)
      setFailure(f)
      if (f.stale) onStale?.()
    } catch (e) {
      if (e instanceof NetworkError) setFailure({ text: '', stale: false, unknown: true })
      else {
        const text = failureText(e, 'できませんでした')
        setFailure(text === '' ? null : { text, stale: false, unknown: false })
      }
    } finally {
      inFlight.current = false
      setSending(false)
    }
  }
  return { sending, failure, send }
}

function FailureView({ failure, unknownText, onClose }: { failure: Failure; unknownText: string; onClose: Props['onClose'] }) {
  if (failure.unknown) return <Notice kind="warning">{unknownText}</Notice>
  if (!failure.stale) return <Notice kind="error">{failure.text}</Notice>
  return (
    <>
      <Notice kind="error">{failure.text}</Notice>
      <div className="dialog-actions">
        <span className="spacer" />
        <button type="button" onClick={() => onClose({ kind: 'stale' })}>
          閉じる
        </button>
      </div>
    </>
  )
}

/** 画面AP4：来院せずにする（中くらい。13.7）。 */
export function NoShowDialog({ target, onClose, onStale }: Props) {
  const { sending, failure, send } = useSend(onClose, onStale)
  const unknown = failure?.unknown === true
  return (
    <Dialog title="来院せずにする" onCancel={() => onClose(failure?.stale ? { kind: 'stale' } : { kind: 'closed' })}>
      <Identity target={target} />
      <p>予約の日に来院しなかったことを記録します。</p>
      <ul className="dialog-notes">
        <li>患者から連絡があって予約をやめるときは、これでなく［予約を取り消す］を使います。</li>
        <li>後で来院したときは「来院せずを戻す」で戻せます（どちらも履歴に残ります）。</li>
      </ul>
      {failure !== null && <FailureView failure={failure} onClose={onClose} unknownText="来院せずにできたかどうか確かめられませんでした。［来院せずにしたか確かめる］を押してください（同じ内容でもう一度送ります。二重にはなりません）。" />}
      {failure?.stale !== true && (
        <div className="dialog-actions">
          <button type="button" onClick={() => onClose({ kind: 'closed' })} disabled={sending}>
            やめる
          </button>
          <span className="spacer" />
          <button
            type="button"
            className="primary"
            disabled={sending}
            onClick={() =>
              void send(() => markNoShow(target.row.appointmentId, target.patient.patientId, target.row.lastSequence), `来院せずにしました：${doneIdentity(target)}`)
            }
          >
            {sending ? '送っています…' : unknown ? '来院せずにしたか確かめる' : '来院せずにする'}
          </button>
        </div>
      )}
    </Dialog>
  )
}

/** 画面AP6：来院せずを戻す（中くらい。13.9）。 */
export function RevertNoShowDialog({ target, onClose, onStale }: Props) {
  const { sending, failure, send } = useSend(onClose, onStale)
  const [reason, setReason] = useState('')
  const trimmed = reason.trim()
  const tooLong = trimmed.length > REASON_MAX
  const unknown = failure?.unknown === true
  return (
    <Dialog title="来院せずを戻す" onCancel={() => onClose(failure?.stale ? { kind: 'stale' } : { kind: 'closed' })}>
      <Identity target={target} />
      <p>
        来院せずを取り消し、予約済みに戻します（戻したことは履歴に残ります）。来院した患者を受け付けるときは、［来院せずを戻して受け付ける］を使うと1回で済みます。
      </p>
      <div className="form-row">
        <label htmlFor="revert-reason">戻す理由（任意。{REASON_MAX}文字まで）</label>
        <input
          id="revert-reason"
          className="wide"
          value={reason}
          disabled={sending || unknown}
          onChange={(e) => setReason(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter') e.preventDefault()
          }}
        />
        {tooLong && <span className="field-error">理由は{REASON_MAX}文字以内で入れてください（いま {trimmed.length}文字）</span>}
      </div>
      {target.row.serviceDate < target.today && <p>この予約は予約の日を過ぎているため、戻すと一覧では「要対応：予約日を過ぎて未処理」になります。</p>}
      {failure !== null && <FailureView failure={failure} onClose={onClose} unknownText="戻せたかどうか確かめられませんでした。［戻したか確かめる］を押してください（同じ内容でもう一度送ります。二重にはなりません）。" />}
      {failure?.stale !== true && (
        <div className="dialog-actions">
          <button type="button" onClick={() => onClose({ kind: 'closed' })} disabled={sending}>
            やめる
          </button>
          <span className="spacer" />
          <button
            type="button"
            className="primary"
            disabled={sending || tooLong}
            onClick={() =>
              void send(
                () => revertNoShow(target.row.appointmentId, target.patient.patientId, target.row.lastSequence, trimmed === '' ? null : trimmed),
                `来院せずを戻しました：${doneIdentity(target)}`,
              )
            }
          >
            {sending ? '送っています…' : unknown ? '戻したか確かめる' : '来院せずを戻す'}
          </button>
        </div>
      )}
    </Dialog>
  )
}

type CancelProps = Props & {
  /** ［来院せずにするに切り替える］：このダイアログを閉じて、同じ予約で来院せずにするのダイアログを開く（入力した理由は捨てる）。 */
  onSwitchToNoShow: () => void
  /** 409 appointment-arrived の［受付一覧で見る］（受付の一覧を見られる職員だけ）。 */
  onShowEncounter?: (encounterId: string | null) => void
}

/** 画面AP5：予約を取り消す（重い。13.8）。 */
export function CancelAppointmentDialog({ target, onClose, onStale, onSwitchToNoShow, onShowEncounter }: CancelProps) {
  const { sending, failure, send } = useSend(onClose, onStale)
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

  return (
    <Dialog title="予約を取り消す" onCancel={() => onClose(failure?.stale ? { kind: 'stale' } : { kind: 'closed' })}>
      <Identity target={target} />
      {pastOrToday && (
        <div className="notice notice-warning">
          <p>
            <strong className="notice-label">注意：</strong>
            {target.row.serviceDate === target.today ? 'この予約は本日の予約です。' : 'この予約は予約の日を過ぎています。'}
          </p>
          <p>予約の日に来院しなかったのなら、取り消しでなく「来院せず」にします。</p>
          <p>取り消した予約は、受診が途切れた患者の確認の対象から外れます。</p>
          <button type="button" disabled={sending} onClick={onSwitchToNoShow}>
            来院せずにするに切り替える
          </button>
        </div>
      )}
      <fieldset className="plain form-row">
        <legend className="label">取り消す理由の種類*</legend>
        {cancelReasonOrder.map((k) => (
          <label key={k} className="choice">
            <input type="radio" name="cancel-reason-kind" value={k} checked={kind === k} disabled={locked} onChange={() => setKind(k)} />
            {cancelReasonLabels[k]}
          </label>
        ))}
      </fieldset>
      {kind === 'entered_in_error' && <p className="field-hint">別の患者で予約していたときは、正しい患者を開いて予約を作り直してください。</p>}
      <div className="form-row">
        <label htmlFor="cancel-appointment-reason">理由（「その他」のときは必須。{REASON_MAX}文字まで）</label>
        <input
          id="cancel-appointment-reason"
          className="wide"
          value={reason}
          disabled={locked}
          onChange={(e) => setReason(e.target.value)}
          onKeyDown={(e) => {
            // 理由の欄の Enter では送らない（UI-5-4）。
            if (e.key === 'Enter') e.preventDefault()
          }}
        />
        {tooLong && <span className="field-error">理由は{REASON_MAX}文字以内で入れてください（いま {trimmed.length}文字）</span>}
      </div>
      {blocked !== null && <p className="field-hint">{blocked}</p>}
      <p>取り消した予約は元に戻せません。必要なら新しく予約を作ります。予約一覧には「取り消し」として残ります。</p>
      {failure !== null && <FailureView failure={failure} onClose={onClose} unknownText="取り消せたかどうか確かめられませんでした。［取り消したか確かめる］を押してください（同じ内容でもう一度送ります。二重にはなりません）。" />}
      {failure?.stale === true && arrivedEncounter !== undefined && onShowEncounter !== undefined && (
        <div className="dialog-actions">
          <button type="button" onClick={() => onShowEncounter(arrivedEncounter)}>
            受付一覧で見る
          </button>
        </div>
      )}
      {failure?.stale !== true && (
        <div className="dialog-actions">
          <button type="button" onClick={() => onClose({ kind: 'closed' })} disabled={sending}>
            やめる
          </button>
          <span className="spacer" />
          <button
            type="button"
            className="danger"
            disabled={sending || kind === null || needsText || tooLong}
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
            {sending ? '取り消しています…' : unknown ? '取り消したか確かめる' : '取り消す'}
          </button>
        </div>
      )}
    </Dialog>
  )
}
