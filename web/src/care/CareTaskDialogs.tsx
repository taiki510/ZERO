// K3（担当を決める・引き継ぐ）・K5（誤記の印）・K6（作業を閉じる）・K7（作業を取り消す）のダイアログ（docs/specs/care-followup.md 12.6・12.7）。
// 共通：最初に作業の患者（氏名・カナ・生年月日と年齢・性別・患者ID）を出す（UI-5-1）。最初のフォーカスは選ぶ欄か理由の欄で、実行のボタンにしない（UI-5-4）。
// Enter だけで実行しない（form を使わず、実行はボタンの押下だけ）。Esc で閉じて、開く前のボタンにフォーカスを戻す（UI-7-6。Dialog が行う）。
// 送信中は押せなくし、二度押しで二重に送らない（UI-5-6）。選び・メモ・理由も変えられない（待つ間に書いたものが、閉じた後に知らせなしに消えないように。UI-5-10 の(3)、#1492）。送り直しは同じ clientRequestId（誤記の印）・同じ版（閉じる・取り消す）で行う。
// どの窓も見た目の決まりの形（visual-design.md 5.9節。K6・K7 は #562、K3・K5 は #825）。中身だけがスクロールし、患者・種類・
// 「閉じた後」・押せない理由・操作の列は見えたままにする（docs/specs/missed-lab-follow-up.md 12.6、V-17）。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { roleLabel } from '../auth/roles'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogPatient as PatientFrame, Notice, TextArea, ZeroLook } from '../ui'
import { assignTask, cancelTask, closeTask, retractContact, type CareAppointment, type ContactEntry, type StaffCandidate, type TaskDetail } from './api'
import type { Send } from './CareTaskScreen'
import {
  afterCancelText,
  afterCloseText,
  afterRetractText,
  isDropped,
  kindLabel,
  LAB_KIND,
  labResolvedBlocked,
  ordersLine,
  ownerText,
  repicksAfterCancel,
  uncoveredLine,
} from './labFollowUp'
import styles from './MissedLab.module.css'
import { guideAfterClose, visitCancelText, visitConfirmedBlocked, visitNotPickedText, visitRetractText, type VisitConditions } from './nextVisitGuide'
import { TaskKind } from './parts'
import { appointmentStatusLabel, appointmentWhen, birthText, genderLabel, methodLabel, patientIdText, outcomeLabel, resultLabel, staffText, tokyoDateTime, tokyoParts } from './text'
import type { FailureHandling } from './writeFailure'

type Done = (failure: FailureHandling | null) => void

/**
 * 送信の共通の流れ。成功・入力を残さない失敗なら onDone、入力を残す失敗ならダイアログに理由を出す。
 * written：入れている文の呼び方（メモ・理由）。入れていなければ null。ほかの職員の操作で同じ結果になっていて閉じるときに、記録していないことを知らせに足す。
 */
function useSubmit(send: Send, onDone: Done, written: string | null = null) {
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
      if (failure?.action === 'close' && written !== null) onDone({ ...failure, message: `${failure.message}いま送った${written}は記録していません。` })
      else if (failure === null || failure.action !== 'keep') onDone(failure)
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
  return { sending, error, run, clearError: () => setError(null) }
}

// ---- K3 ----

/** 担当の候補の職種の並び（ui-writing.md 6.2節の職種の順）。 */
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
  const { sending, error, run } = useSubmit(send, onDone, memo.trim() === '' ? null : 'メモ')
  const action = handoff ? '引き継ぐ' : '割り当てる'
  const nameCount = new Map<string, number>()
  for (const c of choices) nameCount.set(c.displayName, (nameCount.get(c.displayName) ?? 0) + 1)
  // 同じ氏名の職員を見分ける手がかりは、ログインに使わない職員IDの末尾（利用者IDは出さない。PR #581 の申し送り）。
  const optionText = (c: StaffCandidate) =>
    `${c.isCurrentUser ? `自分（${c.displayName}）` : c.displayName}（${c.roles.length === 0 ? '職種なし' : c.roles.map(roleLabel).join('・')}）${(nameCount.get(c.displayName) ?? 0) > 1 ? `・職員番号の末尾 ${c.staffId.slice(-4)}` : ''}`
  const chosen = choices.find((c) => c.staffId === to)

  const assign = () => {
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
      detail.kind,
    )
  }

  return (
    <Window>
      <Dialog title={handoff ? `引き継ぐ（今の担当：${staffText(current)}）` : '担当を決める（担当なし）'} onCancel={sending ? undefined : onCancel} initialFocus={choices.length > 0 ? firstRef : memoRef}>
        <TaskIdentity detail={detail} />
        <DialogBody label="次の担当とメモ">
          <fieldset className={styles.choices}>
            <legend>次の担当（作業を扱える職員だけ）</legend>
            {choices.map((c, i) => (
              <label key={c.staffId} className={styles.choice} data-candidate>
                <input ref={i === 0 ? firstRef : undefined} type="radio" name="care-assign-to" disabled={sending} value={c.staffId} checked={to === c.staffId} onChange={() => setTo(c.staffId)} />
                {optionText(c)}
              </label>
            ))}
            {choices.length === 0 && <p>担当にできる職員がいません。</p>}
          </fieldset>
          <TextArea ref={memoRef} label="引継ぎのメモ（任意。2000字まで）" value={memo} readOnly={sending} onChange={(e) => setMemo(e.target.value)} rows={3} maxLength={2000} />
        </DialogBody>
        {chosen === undefined && !sending && (
          <DialogCannot>
            {handoff ? '引き継げない理由' : '割り当てられない理由'}：{choices.length === 0 ? '担当にできる職員がいません。' : '次の担当を選んでください。'}
          </DialogCannot>
        )}
        {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
        <DialogActions
          cancel={
            <Button onClick={onCancel} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button variant="primary" disabled={chosen === undefined} busy={sending} busyText="送っています…" onClick={assign}>
              {action}
            </Button>
          }
        />
      </Dialog>
    </Window>
  )
}

// ---- K5 ----

export function RetractDialog({ detail, attempt, visitConditions, send, onCancel, onDone }: { detail: TaskDetail; attempt: ContactEntry; visitConditions: VisitConditions; send: Send; onCancel: () => void; onDone: Done }) {
  const [reason, setReason] = useState('')
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  const { sending, error, run } = useSubmit(send, onDone, '理由')
  const retract = async () => {
    const failure = await run(
      () => retractContact(detail.taskId, attempt.attemptId, { patientKey: detail.patient.patientKey, clientRequestId: requestId, reason: reason.trim() }),
      '誤記の印を付ける',
      detail.patient,
      '誤記の印を付けました。',
      detail.kind,
    )
    // 同じ番号のままだと、案内のとおりにもう一度押しても断られ続ける（連絡の書式と同じ。#1492）
    if (failure?.newRequest === true) setRequestId(crypto.randomUUID())
  }
  const missing = reason.trim() === ''
  const after = detail.kind === LAB_KIND ? afterRetractText(detail) : visitRetractText(detail, visitConditions)
  return (
    <Window>
      <Dialog title="誤記の印を付ける（取り消せません）" onCancel={sending ? undefined : onCancel} initialFocus={reasonRef}>
        <TaskIdentity detail={detail} />
        <DialogBody label="印を付ける記録と理由">
          <dl className={styles.attempt}>
            <dt>試みた日時</dt>
            <dd>{tokyoDateTime(attempt.attemptedAt)}</dd>
            <dt>方法・結果</dt>
            <dd>
              {methodLabel(attempt.method)}・{resultLabel(attempt.result)}
            </dd>
            <dt>メモ</dt>
            <dd className={styles.memo}>{attempt.note ?? 'なし'}</dd>
            <dt>記録</dt>
            <dd>
              {staffText(attempt.recordedBy)} {tokyoDateTime(attempt.recordedAt)}
            </dd>
          </dl>
          <p>
            印を付けた記録も消えずに残り、「誤記の印あり」と理由を添えて出ます。{after}
          </p>
          <TextArea ref={reasonRef} label="誤記の理由（必須）" value={reason} readOnly={sending} onChange={(e) => setReason(e.target.value)} rows={2} maxLength={2000} />
        </DialogBody>
        {missing && !sending && <DialogCannot>誤記の印を付けられない理由：理由を入れてください。</DialogCannot>}
        {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
        <DialogActions
          cancel={
            <Button onClick={onCancel} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button
              variant="heavy"
              disabled={missing}
              busy={sending}
              busyText="送っています…"
              onClick={() => void retract()}
            >
              誤記の印を付ける
            </Button>
          }
        />
      </Dialog>
    </Window>
  )
}

// ---- 窓の共通（missed-lab-follow-up.md 12.6） ----

/** 閉じ方・理由の並びの見える高さの下限（3行ぶん）。下回るときは、種類のほかの行を中身の先頭に移す（12.6 の「窓が低いとき」）。 */
const MIN_BODY = 96
/** 移した行の間隔の見込み。大きめに取る（小さいと、移した後に戻す判定になりうる）。 */
const ROW_GAP = 16

/**
 * 窓。作業の詳細はスクロールする区画の中にあるので、窓は区画の外（body の直下）に出す
 * （留めた患者の枠やスクロールの切り取りの影響を受けずに、窓の全部が見えるように）。
 */
function Window({ children }: { children: ReactNode }) {
  return createPortal(<ZeroLook>{children}</ZeroLook>, document.body)
}

/** 患者の枠（UI-5-1）と、その下の種類の行。読めない患者は、患者IDと読めないことだけを出す。 */
function TaskIdentity({ detail, children }: { detail: TaskDetail; children?: ReactNode }) {
  const p = detail.patient
  const number = <span className={styles.patientId}>{patientIdText(p.patientKey)}</span>
  return (
    <>
      {p.readable ? (
        <PatientFrame label="作業の患者" name={p.name ?? '氏名なし'} nameKana={p.kana ?? 'カナなし'} patientNumber={number} birth={birthText(p)} sex={genderLabel(p.gender)} />
      ) : (
        <p>
          作業の患者：患者ID {number}（連携元から読めないため、氏名は出せません）
        </p>
      )}
      <div className={styles.context}>
        <TaskKind kind={detail.kind} />
        {children}
      </div>
    </>
  )
}

/** いまの事実の行：この作業の指示、理由の外の指示、開いたままのもう一方の作業。閉じた後にどうなるかはここに書かない（12.6）。 */
function TaskFacts({ detail }: { detail: TaskDetail }) {
  const uncovered = detail.kind === LAB_KIND ? uncoveredLine(detail) : null
  return (
    <div className={styles.facts}>
      {detail.kind === LAB_KIND && <p>{ordersLine(detail)}</p>}
      {uncovered !== null && <p>{uncovered}</p>}
      {detail.otherOpenTasks.map((t) => (
        <p key={t.taskId}>
          「{kindLabel(t.kind)}」の作業（{ownerText(t)}）は、開いたままです。
        </p>
      ))}
    </div>
  )
}

/**
 * 中身の見える高さが足りないとき、いまの事実の行（K6 では「閉じる内容」も）を中身の中に移すかを決める。
 * 移すと高さが戻るので、移した行（data-moved）の高さと間隔を引いて比べる（引かないと、移す・戻すを繰り返す）。
 * 測れない環境（ResizeObserver がない）では移さない。
 */
function useCompact() {
  const inner = useRef<HTMLDivElement>(null)
  const [compact, setCompact] = useState(false)
  useEffect(() => {
    const body = inner.current?.parentElement
    if (body == null || typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(() => {
      const moved = Array.from(body.querySelectorAll<HTMLElement>('[data-moved]')).reduce((sum, el) => sum + el.offsetHeight + ROW_GAP, 0)
      setCompact((now) => (now ? body.clientHeight - moved : body.clientHeight) < MIN_BODY && body.scrollHeight > body.clientHeight)
    })
    observer.observe(body)
    return () => observer.disconnect()
  }, [])
  return { inner, compact }
}

// ---- K6 ----

type Outcome = 'lab_resolved' | 'appointment_booked' | 'visit_confirmed' | 'transferred' | 'declined' | 'unreachable' | 'other'
/** 種類ごとの閉じ方。その種類で使えない閉じ方は出さない（5.5・12.6）。 */
const visitOutcomes: readonly Outcome[] = ['appointment_booked', 'visit_confirmed', 'transferred', 'declined', 'unreachable', 'other']
const labOutcomes: readonly Outcome[] = ['lab_resolved', 'appointment_booked', 'transferred', 'declined', 'unreachable', 'other']
const outcomeChoiceLabels: Record<Outcome, string> = {
  lab_resolved: '結果を確かめた（指示の取消を含む）',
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

/** 選べない閉じ方と、その理由。 */
function blockedOutcomes(detail: TaskDetail, visitConditions: VisitConditions): Partial<Record<Outcome, string>> {
  const noContact = detail.contacts.every((c) => c.retraction !== null)
  const [confirmed, why] =
    detail.kind === LAB_KIND ? (['lab_resolved', labResolvedBlocked(detail)] as const) : (['visit_confirmed', visitConfirmedBlocked(detail, visitConditions)] as const)
  return { ...(why !== null ? { [confirmed]: why } : {}), ...(noContact ? { unreachable: '選べません：連絡の記録がありません。' } : {}) }
}

export function CloseDialog({
  detail,
  canManageEnrollment,
  repickAfterClose,
  visitConditions,
  send,
  onReload,
  onCancel,
  onDone,
}: {
  detail: TaskDetail
  canManageEnrollment: boolean
  /** 対応済みにした後の拾い直しの日数を使っているか（読めていなければ偽。12.8 の3）。 */
  repickAfterClose: boolean
  /** 受診中断の条件を使っているかの、条件の表示から分かること（next-visit-follow-up.md 12.3）。 */
  visitConditions: VisitConditions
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
  const noteBox = useRef<HTMLDivElement>(null)
  const choices = useRef<HTMLFieldSetElement>(null)
  const { inner, compact } = useCompact()
  const { sending, error, run, clearError } = useSubmit(send, onDone)
  const outcomes = detail.kind === LAB_KIND ? labOutcomes : visitOutcomes
  const disabledReason = blockedOutcomes(detail, visitConditions)
  const first = outcomes.find((o) => disabledReason[o] === undefined)
  const candidates = bookable(detail)
  const chosenAppointment = candidates.find((a) => a.appointmentRef === appointment)
  const endEnrollment = outcome === 'transferred' && canManageEnrollment && endChoice === 'end' && detail.enrollment !== null
  const noteRequired = outcome === 'declined' || outcome === 'other'
  const noteMissing = noteRequired && note.trim() === ''
  // 読み直しで選べなくなった閉じ方は、選んだままにしない（押せない理由を出す）。
  const blocked = outcome !== null && disabledReason[outcome] !== undefined
  const missing =
    outcome === null
      ? '閉じ方を選んでください'
      : blocked
        ? 'この閉じ方は、いまは選べません'
        : outcome === 'appointment_booked' && chosenAppointment === undefined
          ? '予約を選んでください'
          : outcome === 'transferred' && canManageEnrollment && endChoice === null
            ? '台帳の登録も終えるかを選んでください'
            : noteMissing
              ? 'この閉じ方はメモが要ります'
              : null
  const ready = missing === null && !sending
  const others = detail.otherOpenTasks.map((t) => `「${kindLabel(t.kind)}」`).join('')
  const summary =
    outcome === null
      ? '（閉じ方を選んでいません）'
      : `対応済み（${outcomeLabel(outcome)}${outcome === 'appointment_booked' && chosenAppointment !== undefined ? `：${appointmentWhen(chosenAppointment)}` : ''}）${endEnrollment ? `・台帳の登録も終える${others === '' ? '' : `（${others}の作業は開いたままです）`}` : ''}${note.trim() === '' ? '' : `・メモ「${note.trim().slice(0, 20)}${note.trim().length > 20 ? '…' : ''}」`}`
  const ending = canManageEnrollment ? endChoice : 'keep'
  const after = detail.kind === LAB_KIND ? afterCloseText(detail, outcome, ending, repickAfterClose) : null
  const guide = guideAfterClose(detail, outcome, ending)
  const notPicked = guide === null ? visitNotPickedText(detail, visitConditions, outcome, ending) : null
  // 受診中断で、選んだ閉じ方が断られた（422 outcome-not-allowed）。次の閉じ方を選ぶまで知らせを残し、「閉じ方を選んでください」と重ねない（next-visit-follow-up.md 12.3）。
  const refused = detail.kind !== LAB_KIND && error?.clearOutcome === true
  const choose = (o: Outcome) => {
    if (refused) clearError()
    setOutcome(o)
  }

  // メモが必須の閉じ方を選んだら、メモの欄が見える位置まで中身を送る（フォーカスは選んだ閉じ方に残す。12.6）。
  useEffect(() => {
    if (noteRequired) {
      noteBox.current?.scrollIntoView?.({ block: 'nearest' })
      return
    }
    if (outcome === null || !compact) return
    // 窓が低いときは、中身の先頭に移した行の分だけ送って閉じ方の並びを見せ、そのうえで選んだ閉じ方が外れていれば見える位置に戻す。
    choices.current?.scrollIntoView?.({ block: 'start' })
    choices.current?.querySelector('input[name="care-outcome"]:checked')?.scrollIntoView?.({ block: 'nearest' })
  }, [noteRequired, outcome, compact, error])

  // 断られた後は、閉じ方の並びの先頭（どの閉じ方がなぜ選べないか）を見せる。読み直しで行が増え、送った位置がずれるので、届いた後にも送る。
  useEffect(() => {
    if (refused) choices.current?.scrollIntoView?.({ block: 'start' })
  }, [refused, compact, detail])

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
      detail.kind,
    ).then((failure) => {
      if (failure?.clearOutcome === true) setOutcome(null)
      if (failure?.reload === true) setAppointment(null)
    })
  }

  return (
    <Window>
      <Dialog title="作業を閉じる（閉じた作業は開き直せません）" onCancel={sending ? undefined : onCancel} initialFocus={firstRef}>
        <TaskIdentity detail={detail}>{!compact && <TaskFacts detail={detail} />}</TaskIdentity>
        <DialogBody label="閉じ方とメモ">
          <div ref={inner}>
            {compact && (
              <div data-moved="">
                <TaskFacts detail={detail} />
              </div>
            )}
            {detail.kind === LAB_KIND && isDropped(detail) && (
              <Notice kind="warning">
                この作業は、結果がないまま条件から外れました。片付けるときは、閉じずに［作業を取り消す］を使ってください。
                {repicksAfterCancel(detail) && '取り消すと、また条件に当たったときに拾い直します。'}
              </Notice>
            )}
            <fieldset ref={choices} className={styles.choices}>
              <legend>閉じ方（既定はありません）</legend>
              {outcomes.map((o) => {
                const reason = disabledReason[o]
                return (
                  <div key={o}>
                    <label className={styles.choice}>
                      <input
                        ref={o === first ? firstRef : undefined}
                        type="radio"
                        name="care-outcome"
                        checked={outcome === o}
                        disabled={reason !== undefined || sending}
                        aria-describedby={reason !== undefined ? `care-outcome-why-${o}` : undefined}
                        onChange={() => choose(o)}
                      />
                      {outcomeChoiceLabels[o]}
                    </label>
                    {reason !== undefined && (
                      <span id={`care-outcome-why-${o}`} className={styles.why}>
                        {reason}
                      </span>
                    )}
                    {o === 'appointment_booked' && outcome === o && (
                      <div className={styles.nested}>
                        {candidates.length > 0 ? (
                          <fieldset className={styles.choices}>
                            <legend>予約を選ぶ（今日以後の予約済み・仮の予約）</legend>
                            {candidates.map((a) => (
                              <label key={a.appointmentRef} className={styles.choice}>
                                <input type="radio" name="care-appointment" disabled={sending} checked={appointment === a.appointmentRef} onChange={() => setAppointment(a.appointmentRef)} />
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
                        {detail.kind !== LAB_KIND && candidates.length > 0 && (
                          <p>
                            この画面では、予約の種類（診察・栄養指導）は分かりません。診察の予約かを確かめてください。栄養指導の予約だけなら、閉じずに、診察の予約を取るか、医事職員か看護師に頼んでください。
                          </p>
                        )}
                        <Button onClick={onReload} disabled={sending}>
                          予約を読み直す
                        </Button>
                      </div>
                    )}
                    {o === 'transferred' && outcome === o && (
                      <div className={styles.nested}>
                        {canManageEnrollment ? (
                          <fieldset className={styles.choices}>
                            <legend>台帳の登録も終えますか（既定はありません。自動では終えません）</legend>
                            <label className={styles.choice}>
                              <input type="radio" name="care-end-enrollment" disabled={sending} checked={endChoice === 'end'} onChange={() => setEndChoice('end')} />
                              終える
                            </label>
                            <label className={styles.choice}>
                              <input type="radio" name="care-end-enrollment" disabled={sending} checked={endChoice === 'keep'} onChange={() => setEndChoice('keep')} />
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
              <div ref={noteBox}>
                <TextArea label="メモ（「本人が受診を望まない」「その他」では入れてください）" value={note} readOnly={sending} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={2000} />
              </div>
            </fieldset>
            {compact && <p data-moved="">閉じる内容：{summary}</p>}
          </div>
        </DialogBody>
        {!compact && <p>閉じる内容：{summary}</p>}
        {after !== null &&
          (after.attention ? (
            <Notice kind="warning">閉じた後：{after.text}</Notice>
          ) : (
            <p role="status" className={styles.after}>
              閉じた後：{after.text}
            </p>
          ))}
        {guide !== null && (
          <div className={styles.tight}>
            <Notice kind="warning">
              <p>{guide.fact}</p>
              <p>閉じた後：{guide.after}</p>
            </Notice>
          </div>
        )}
        {notPicked !== null && (
          <div className={styles.tight}>
            <Notice kind="warning">閉じた後：{notPicked}</Notice>
          </div>
        )}
        {missing !== null && !sending && !(refused && outcome === null) && <DialogCannot>{missing}。</DialogCannot>}
        {error !== null && (
          <div className={refused ? styles.tight : undefined}>
            <Notice kind={error.kind}>{error.message}</Notice>
          </div>
        )}
        <DialogActions
          cancel={
            <Button onClick={onCancel} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" disabled={!ready} busy={sending} busyText="送っています…" onClick={submit}>
              作業を閉じる
            </Button>
          }
        />
      </Dialog>
    </Window>
  )
}

// ---- K7 ----

const cancelReasons = [
  { code: 'created_in_error', label: '誤って作った' },
  { code: 'duplicate', label: '重複' },
  { code: 'other', label: 'その他（メモ必須）' },
] as const

/** 結果がないまま条件から外れた作業を取り消すときの、メモの文例（12.6）。 */
const DROPPED_NOTE = '結果がないまま、抽出の条件から外れたため'

export function CancelDialog({ detail, visitConditions, send, onCancel, onDone }: { detail: TaskDetail; visitConditions: VisitConditions; send: Send; onCancel: () => void; onDone: Done }) {
  const [reason, setReason] = useState<string | null>(null)
  const [note, setNote] = useState('')
  const firstRef = useRef<HTMLInputElement>(null)
  const noteBox = useRef<HTMLDivElement>(null)
  const { inner, compact } = useCompact()
  const { sending, error, run } = useSubmit(send, onDone)
  const lab = detail.kind === LAB_KIND
  const noteMissing = reason === 'other' && note.trim() === ''
  const missing = reason === null ? '理由を選んでください。' : noteMissing ? '理由が「その他」なので、メモを入れてください。' : null
  const ready = missing === null && !sending
  useEffect(() => {
    if (reason === 'other') noteBox.current?.scrollIntoView?.({ block: 'nearest' })
  }, [reason, compact, error])

  /** 文例をメモの末尾に足す。書いた文は消さず、二度押しても二度足さない。続けて書けるように、フォーカスをメモに移す。 */
  const insertExample = () => {
    setReason('other')
    setNote((n) => (n.includes(DROPPED_NOTE) ? n : n.trim() === '' ? DROPPED_NOTE : `${n.trimEnd()}\n${DROPPED_NOTE}`))
    noteBox.current?.querySelector('textarea')?.focus()
  }

  return (
    <Window>
      <Dialog title="作業を取り消す（取り消せません）" onCancel={sending ? undefined : onCancel} initialFocus={firstRef}>
        <TaskIdentity detail={detail}>{!compact && <TaskFacts detail={detail} />}</TaskIdentity>
        <Notice kind="warning">
          取り消しは『この患者に対応が要らない』という意味ではありません。{lab ? afterCancelText(detail) : visitCancelText(detail, visitConditions)}
        </Notice>
        <DialogBody label="取り消す理由とメモ">
          <div ref={inner}>
            {compact && (
              <div data-moved="">
                <TaskFacts detail={detail} />
              </div>
            )}
            <fieldset className={styles.choices}>
              <legend>取り消す理由（既定はありません）</legend>
              {cancelReasons.map((r, i) => (
                <label key={r.code} className={styles.choice}>
                  <input ref={i === 0 ? firstRef : undefined} type="radio" name="care-cancel-reason" disabled={sending} checked={reason === r.code} onChange={() => setReason(r.code)} />
                  {r.label}
                </label>
              ))}
              {lab && isDropped(detail) && (
                <p className={styles.why}>
                  結果がないまま条件から外れた作業は、「その他」を選びます。 <Button disabled={sending} onClick={insertExample}>文例を入れる</Button>
                </p>
              )}
              <div ref={noteBox}>
                <TextArea label="メモ（理由が「その他」のときは入れてください）" value={note} readOnly={sending} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={2000} />
              </div>
            </fieldset>
          </div>
        </DialogBody>
        {missing !== null && !sending && <DialogCannot>{missing}</DialogCannot>}
        {error !== null && <Notice kind={error.kind}>{error.message}</Notice>}
        <DialogActions
          cancel={
            <Button onClick={onCancel} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button
              variant="heavy"
              disabled={!ready}
              busy={sending}
              busyText="送っています…"
              onClick={() => {
                if (reason === null) return
                void run(
                  () => cancelTask(detail.taskId, { patientKey: detail.patient.patientKey, expectedVersion: detail.version, reason, ...(note.trim() === '' ? {} : { note: note.trim() }) }),
                  '作業を取り消す',
                  detail.patient,
                  '作業を取り消しました。',
                  detail.kind,
                )
              }}
            >
              作業を取り消す
            </Button>
          }
        />
      </Dialog>
    </Window>
  )
}
