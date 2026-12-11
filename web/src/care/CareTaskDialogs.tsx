// K3（担当を決める・引き継ぐ）・K5（誤記の印）・K6（作業を閉じる）・K7（作業を取り消す）のダイアログ（docs/specs/care-followup.md 12.6・12.7）。
// 共通：最初に作業の患者（氏名・カナ・生年月日と年齢・性別・患者ID）を出す（UI-5-1）。最初のフォーカスは選ぶ欄か理由の欄で、実行のボタンにしない（UI-5-4）。
// Enter だけで実行しない（form を使わず、実行はボタンの押下だけ）。Esc で閉じて、開く前のボタンにフォーカスを戻す（UI-7-6。Dialog が行う）。
// 送信中は押せなくし、二度押しで二重に送らない（UI-5-6）。送り直しは同じ clientRequestId（誤記の印）・同じ版（閉じる・取り消す）で行う。
import { useRef, useState } from 'react'
import { roleLabel } from '../auth/roles'
import { Dialog, Notice } from '../patients/ui'
import { assignTask, cancelTask, closeTask, retractContact, type CareAppointment, type ContactEntry, type StaffCandidate, type TaskDetail } from './api'
import type { Send } from './CareTaskScreen'
import { appointmentStatusLabel, appointmentWhen, birthText, genderLabel, methodLabel, patientIdText, outcomeLabel, resultLabel, staffText, tokyoDateTime, tokyoParts } from './text'
import type { FailureHandling } from './writeFailure'

type Done = (failure: FailureHandling | null) => void

/** ダイアログの最初に出す作業の患者（UI-5-1）。 */
function DialogPatient({ detail }: { detail: TaskDetail }) {
  const p = detail.patient
  return (
    <p className="dialog-identity">
      作業の患者：
      {p.readable ? (
        <>
          <strong>{p.name ?? '氏名なし'}</strong>　{p.kana ?? 'カナなし'}　{birthText(p)}　{genderLabel(p.gender)}　患者ID{' '}
          <span className="patient-number">{patientIdText(p.patientKey)}</span>
        </>
      ) : (
        <>
          患者ID <span className="patient-number">{patientIdText(p.patientKey)}</span>（連携元から読めないため、氏名は出せません）
        </>
      )}
    </p>
  )
}

/** 送信の共通の流れ。成功・入力を残さない失敗なら onDone、入力を残す失敗ならダイアログに理由を出す。 */
function useSubmit(send: Send, onDone: Done) {
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<FailureHandling | null>(null)
  const inFlight = useRef(false)
  const run = async (...args: Parameters<Send>) => {
    if (inFlight.current) return
    inFlight.current = true
    setSending(true)
    setError(null)
    try {
      const failure = await send(...args)
      if (failure === null || failure.action !== 'keep') onDone(failure)
      else {
        setError(failure.message === '' ? null : failure)
        if (failure.message === '') onDone(failure)
      }
      return failure
    } finally {
      inFlight.current = false
      setSending(false)
    }
  }
  return { sending, error, run }
}

// ---- K3 ----

/** 担当の候補の職種の並び（ui-guidelines.md 9節の職種の順）。 */
const ROLE_ORDER = ['physician', 'nurse', 'dietitian', 'clerk', 'admin']

function roleRank(c: StaffCandidate): number {
  const ranks = c.roles.map((r) => ROLE_ORDER.indexOf(r)).filter((i) => i >= 0)
  return ranks.length === 0 ? ROLE_ORDER.length : Math.min(...ranks)
}

/** 自分を先頭に、職種の順、同じ職種の中は氏名の順（同じ氏名は職員ID の順）。 */
function candidateOrder(a: StaffCandidate, b: StaffCandidate): number {
  if (a.isCurrentUser !== b.isCurrentUser) return a.isCurrentUser ? -1 : 1
  return roleRank(a) - roleRank(b) || a.displayName.localeCompare(b.displayName, 'ja') || a.staffId.localeCompare(b.staffId)
}

export function AssignDialog({ detail, candidates, send, onCancel, onDone }: { detail: TaskDetail; candidates: readonly StaffCandidate[]; send: Send; onCancel: () => void; onDone: Done }) {
  const current = detail.assignee
  const handoff = current !== null
  // 自分を先頭に、職種ごとにまとめて並べる（探しやすく、丸と名前の組を読み違えないように。PR #615 の画面の確認の必須3）
  const choices = candidates.filter((c) => current === null || c.staffId !== current.staffId).toSorted(candidateOrder)
  const [to, setTo] = useState('')
  const [memo, setMemo] = useState('')
  const firstRef = useRef<HTMLInputElement>(null)
  const memoRef = useRef<HTMLTextAreaElement>(null)
  const { sending, error, run } = useSubmit(send, onDone)
  const action = handoff ? '引き継ぐ' : '割り当てる'
  const nameCount = new Map<string, number>()
  for (const c of choices) nameCount.set(c.displayName, (nameCount.get(c.displayName) ?? 0) + 1)
  // 同じ氏名の職員を見分ける手がかりは、ログインに使わない職員IDの末尾（利用者IDは出さない。PR #581 の申し送り）。
  const optionText = (c: StaffCandidate) =>
    `${c.isCurrentUser ? `自分（${c.displayName}）` : c.displayName}（${c.roles.length === 0 ? '職種なし' : c.roles.map(roleLabel).join('・')}）${(nameCount.get(c.displayName) ?? 0) > 1 ? `・職員番号の末尾 ${c.staffId.slice(-4)}` : ''}`
  const chosen = choices.find((c) => c.staffId === to)

  return (
    <Dialog title={handoff ? `引き継ぐ（今の担当：${staffText(current)}）` : '担当を決める（担当なし）'} onCancel={sending ? undefined : onCancel} initialFocus={choices.length > 0 ? firstRef : memoRef}>
      <DialogPatient detail={detail} />
      <fieldset className="care-candidates">
        <legend>次の担当（作業を扱える職員だけ）</legend>
        {choices.map((c, i) => (
          <label key={c.staffId} className="care-candidate">
            <input ref={i === 0 ? firstRef : undefined} type="radio" name="care-assign-to" value={c.staffId} checked={to === c.staffId} onChange={() => setTo(c.staffId)} />
            {optionText(c)}
          </label>
        ))}
      </fieldset>
      {choices.length === 0 && <p className="field-hint">担当にできる職員がいません。</p>}
      <label className="field">
        引継ぎのメモ（任意。2000字まで）
        <textarea ref={memoRef} value={memo} onChange={(e) => setMemo(e.target.value)} rows={3} maxLength={2000} />
      </label>
      {chosen === undefined && <p className="field-hint">次の担当を選ぶと{action}ことができます。</p>}
      {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
      {sending && <p role="status">送っています…</p>}
      <div className="dialog-actions">
        <button type="button" onClick={onCancel} disabled={sending}>
          やめる
        </button>
        <span className="spacer" />
        <button
          type="button"
          className="primary"
          disabled={chosen === undefined || sending}
          onClick={() => {
            if (chosen === undefined) return
            void run(
              () =>
                assignTask(detail.taskId, {
                  patientKey: detail.patient.patientKey,
                  expectedVersion: detail.version,
                  toStaffId: chosen.staffId,
                  ...(memo.trim() === '' ? {} : { memo: memo.trim() }),
                }),
              action,
              detail.patient,
              handoff ? `${chosen.displayName}さんに引き継ぎました。` : `${chosen.displayName}さんに割り当てました。`,
            )
          }}
        >
          {action}
        </button>
      </div>
    </Dialog>
  )
}

// ---- K5 ----

export function RetractDialog({ detail, attempt, send, onCancel, onDone }: { detail: TaskDetail; attempt: ContactEntry; send: Send; onCancel: () => void; onDone: Done }) {
  const [reason, setReason] = useState('')
  const [requestId] = useState(() => crypto.randomUUID())
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  const { sending, error, run } = useSubmit(send, onDone)
  const ready = reason.trim() !== '' && !sending
  return (
    <Dialog title="誤記の印を付ける（取り消せません）" onCancel={sending ? undefined : onCancel} initialFocus={reasonRef}>
      <DialogPatient detail={detail} />
      <dl className="dialog-identity">
        <dt>試みた日時</dt>
        <dd>{tokyoDateTime(attempt.attemptedAt)}</dd>
        <dt>方法・結果</dt>
        <dd>
          {methodLabel(attempt.method)}・{resultLabel(attempt.result)}
        </dd>
        <dt>メモ</dt>
        <dd>{attempt.note ?? 'なし'}</dd>
        <dt>記録</dt>
        <dd>
          {staffText(attempt.recordedBy)} {tokyoDateTime(attempt.recordedAt)}
        </dd>
      </dl>
      <p>印を付けた記録も消えずに残り、「誤記の印あり」と理由を添えて出ます。閉じた作業では、次の抽出で拾い直すきっかけになります。</p>
      <label className="field">
        誤記の理由（必須）
        <textarea ref={reasonRef} value={reason} onChange={(e) => setReason(e.target.value)} rows={2} maxLength={2000} />
      </label>
      {!ready && !sending && <p className="field-hint">理由を入れると印を付けられます。</p>}
      {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
      {sending && <p role="status">送っています…</p>}
      <div className="dialog-actions">
        <button type="button" onClick={onCancel} disabled={sending}>
          やめる
        </button>
        <span className="spacer" />
        <button
          type="button"
          className="danger"
          disabled={!ready}
          onClick={() =>
            void run(
              () => retractContact(detail.taskId, attempt.attemptId, { patientKey: detail.patient.patientKey, clientRequestId: requestId, reason: reason.trim() }),
              '誤記の印を付ける',
              detail.patient,
              '誤記の印を付けました。',
            )
          }
        >
          誤記の印を付ける
        </button>
      </div>
    </Dialog>
  )
}

// ---- K6 ----

const outcomes = ['appointment_booked', 'visit_confirmed', 'transferred', 'declined', 'unreachable', 'other'] as const
type Outcome = (typeof outcomes)[number]
const outcomeChoiceLabels: Record<Outcome, string> = {
  appointment_booked: '予約あり',
  visit_confirmed: '受診を確かめた',
  transferred: '他院へ移った',
  declined: '本人が受診を望まない（メモ必須）',
  unreachable: '連絡がつかない',
  other: 'その他（メモ必須）',
}

/** 予約ありの候補：予約済み・仮の予約で、開始が今日以後のもの（判定はサーバーが最後に行う。6.5）。今日はサーバーの今日。 */
function bookable(detail: TaskDetail): CareAppointment[] {
  const today = detail.serverToday ?? tokyoParts(new Date().toISOString())?.date ?? ''
  return detail.appointments.filter((a) => (a.status === 'booked' || a.status === 'pending') && a.date >= today)
}

export function CloseDialog({
  detail,
  canManageEnrollment,
  send,
  onReload,
  onCancel,
  onDone,
}: {
  detail: TaskDetail
  canManageEnrollment: boolean
  send: Send
  onReload: () => void
  onCancel: () => void
  onDone: Done
}) {
  const [outcome, setOutcome] = useState<Outcome | null>(null)
  const [appointment, setAppointment] = useState<string | null>(null)
  const [endChoice, setEndChoice] = useState<'end' | 'keep' | null>(null)
  const [note, setNote] = useState('')
  const firstRef = useRef<HTMLInputElement>(null)
  const { sending, error, run } = useSubmit(send, onDone)
  const live = detail.contacts.filter((c) => c.retraction === null).length
  const disabledReason: Partial<Record<Outcome, string>> = {
    ...(detail.matchState !== 'no_longer_matching'
      ? { visit_confirmed: '条件に当たらなくなった印がないため選べません。受診を確かめたなら、次の抽出で印が付いてから閉じるか、その他とメモで閉じてください' }
      : {}),
    ...(live === 0 ? { unreachable: '連絡の記録がないため選べません' } : {}),
  }
  const candidates = bookable(detail)
  const chosenAppointment = candidates.find((a) => a.appointmentRef === appointment)
  const endEnrollment = outcome === 'transferred' && canManageEnrollment && endChoice === 'end' && detail.enrollment !== null
  const noteMissing = (outcome === 'declined' || outcome === 'other') && note.trim() === ''
  const missing =
    outcome === null
      ? '閉じ方を選んでください'
      : outcome === 'appointment_booked' && chosenAppointment === undefined
        ? '予約を選んでください'
        : outcome === 'transferred' && canManageEnrollment && endChoice === null
          ? '台帳の登録も終えるかを選んでください'
          : noteMissing
            ? 'この閉じ方はメモが要ります'
            : null
  const ready = missing === null && !sending
  const summary =
    outcome === null
      ? '（閉じ方を選んでいません）'
      : `対応済み（${outcomeLabel(outcome)}${outcome === 'appointment_booked' && chosenAppointment !== undefined ? `：${appointmentWhen(chosenAppointment)}` : ''}）${endEnrollment ? '・台帳の登録も終える' : ''}${note.trim() === '' ? '' : `・メモ「${note.trim().slice(0, 20)}${note.trim().length > 20 ? '…' : ''}」`}`

  const submit = () => {
    if (!ready || outcome === null) return
    void run(
      () =>
        closeTask(detail.taskId, {
          patientKey: detail.patient.patientKey,
          expectedVersion: detail.version,
          outcome,
          ...(outcome === 'appointment_booked' && chosenAppointment !== undefined ? { appointmentRef: chosenAppointment.appointmentRef } : {}),
          ...(note.trim() === '' ? {} : { note: note.trim() }),
          // 台帳の版は、いま描いている応答の enrollment.version から取る（12.5 の6）。台帳だけを終える2回目の要求は送らない（12.7）。
          ...(endEnrollment && detail.enrollment !== null ? { endEnrollment: { expectedVersion: detail.enrollment.version } } : {}),
        }),
      '作業を閉じる',
      detail.patient,
      `作業を閉じました：${summary}`,
    ).then((failure) => {
      if (failure?.clearOutcome === true) setOutcome(null)
      if (failure?.reload === true) setAppointment(null)
    })
  }

  return (
    <Dialog title="作業を閉じる（閉じた作業は開き直せません）" onCancel={sending ? undefined : onCancel} initialFocus={firstRef}>
      <DialogPatient detail={detail} />
      <fieldset>
        <legend>閉じ方（既定はありません）</legend>
        {outcomes.map((o, i) => {
          const reason = disabledReason[o]
          return (
            <div key={o} className="care-outcome">
              <label className="choice">
                <input
                  ref={i === 0 ? firstRef : undefined}
                  type="radio"
                  name="care-outcome"
                  checked={outcome === o}
                  disabled={reason !== undefined}
                  aria-describedby={reason !== undefined ? `care-outcome-why-${o}` : undefined}
                  onChange={() => setOutcome(o)}
                />
                {outcomeChoiceLabels[o]}
              </label>
              {reason !== undefined && (
                <span id={`care-outcome-why-${o}`} className="field-hint">
                  {reason}
                </span>
              )}
              {o === 'appointment_booked' && outcome === o && (
                <div className="care-outcome-sub">
                  {candidates.length > 0 ? (
                    <fieldset>
                      <legend>予約を選ぶ（今日以後の予約済み・仮の予約）</legend>
                      {candidates.map((a) => (
                        <label key={a.appointmentRef} className="choice">
                          <input type="radio" name="care-appointment" checked={appointment === a.appointmentRef} onChange={() => setAppointment(a.appointmentRef)} />
                          {appointmentWhen(a)} {appointmentStatusLabel(a.status)}
                        </label>
                      ))}
                    </fieldset>
                  ) : (
                    <p>
                      {detail.patient.readable
                        ? 'この患者の今日以後の予約が連携元にありません。予約を取ってから、［予約を読み直す］を押してください。'
                        : '連携元を読めないため、予約の候補を出せません。'}
                    </p>
                  )}
                  <button type="button" onClick={onReload} disabled={sending}>
                    予約を読み直す
                  </button>
                </div>
              )}
              {o === 'transferred' && outcome === o && (
                <div className="care-outcome-sub">
                  {canManageEnrollment ? (
                    <fieldset>
                      <legend>台帳の登録も終えますか（既定はありません。自動では終えません）</legend>
                      <label className="choice">
                        <input type="radio" name="care-end-enrollment" checked={endChoice === 'end'} onChange={() => setEndChoice('end')} />
                        終える
                      </label>
                      <label className="choice">
                        <input type="radio" name="care-end-enrollment" checked={endChoice === 'keep'} onChange={() => setEndChoice('keep')} />
                        終えない
                      </label>
                    </fieldset>
                  ) : (
                    <p>台帳の登録を終えるのは医師・看護師です。終えるかは医師・看護師に頼んでください。</p>
                  )}
                </div>
              )}
            </div>
          )
        })}
      </fieldset>
      <label className="field">
        メモ（「本人が受診を望まない」「その他」では入れてください）
        <textarea value={note} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={2000} />
      </label>
      <p className="care-close-summary">閉じる内容：{summary}</p>
      {missing !== null && <p className="field-hint">{missing}。</p>}
      {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
      {sending && <p role="status">送っています…</p>}
      <div className="dialog-actions">
        <button type="button" onClick={onCancel} disabled={sending}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="danger" disabled={!ready} onClick={submit}>
          作業を閉じる
        </button>
      </div>
    </Dialog>
  )
}

// ---- K7 ----

const cancelReasons = [
  { code: 'created_in_error', label: '誤って作った' },
  { code: 'duplicate', label: '重複' },
  { code: 'other', label: 'その他（メモ必須）' },
] as const

export function CancelDialog({ detail, send, onCancel, onDone }: { detail: TaskDetail; send: Send; onCancel: () => void; onDone: Done }) {
  const [reason, setReason] = useState<string | null>(null)
  const [note, setNote] = useState('')
  const firstRef = useRef<HTMLInputElement>(null)
  const { sending, error, run } = useSubmit(send, onDone)
  const noteMissing = reason === 'other' && note.trim() === ''
  const ready = reason !== null && !noteMissing && !sending
  return (
    <Dialog title="作業を取り消す（取り消せません）" onCancel={sending ? undefined : onCancel} initialFocus={firstRef}>
      <DialogPatient detail={detail} />
      <Notice kind="warning">取り消しは『この患者に対応が要らない』という意味ではありません。次の抽出で条件に当たれば、新しい作業ができます。</Notice>
      <fieldset>
        <legend>取り消す理由（既定はありません）</legend>
        {cancelReasons.map((r, i) => (
          <label key={r.code} className="choice">
            <input ref={i === 0 ? firstRef : undefined} type="radio" name="care-cancel-reason" checked={reason === r.code} onChange={() => setReason(r.code)} />
            {r.label}
          </label>
        ))}
      </fieldset>
      <label className="field">
        メモ（理由が「その他」のときは入れてください）
        <textarea value={note} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={2000} />
      </label>
      {reason === null && <p className="field-hint">理由を選んでください。</p>}
      {noteMissing && <p className="field-error">理由が「その他」なので、メモを入れてください。</p>}
      {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
      {sending && <p role="status">送っています…</p>}
      <div className="dialog-actions">
        <button type="button" onClick={onCancel} disabled={sending}>
          やめる
        </button>
        <span className="spacer" />
        <button
          type="button"
          className="danger"
          disabled={!ready}
          onClick={() => {
            if (reason === null) return
            void run(
              () => cancelTask(detail.taskId, { patientKey: detail.patient.patientKey, expectedVersion: detail.version, reason, ...(note.trim() === '' ? {} : { note: note.trim() }) }),
              '作業を取り消す',
              detail.patient,
              '作業を取り消しました。',
            )
          }}
        >
          作業を取り消す
        </button>
      </div>
    </Dialog>
  )
}
