// 画面AP2：患者の予約（画面Cの中の節）と、画面AP3：予約を作る（docs/specs/appointments.md 13.5）。
// 開いている患者に結び付く。別の患者を開いたら、この節と段は作り直され（画面Cの key に開いた回の印を入れる）、入力も予約も引き継がない（13.2）。
// 予約は患者を開いてからだけ作る。同じ読みの患者・同一人物の疑いの印がある患者では、聞いた生年月日を照らすまで予約できない（HZ-205）。
// 作った後の残る知らせの識別情報と印は、201 の応答（サーバーが予約した患者）の値で出す（HZ-205）。
import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react'
import { useHasPermission } from '../auth/permissions'
import { NetworkError, type IdentityRow, type PatientDetail } from '../patients/api'
import { rowMarks, useFailureText } from '../patients/env'
import { formatBirth, formatDate, formatPatientNumber, sexLabels } from '../patients/format'
import { Button, Notice, PatientNumber } from '../ui'
import { fetchOptions, type ReceptionOptions } from '../reception/api'
import { formatServiceDate } from '../reception/format'
import { GuideAndBooked, GuideSourceFrame } from '../nextVisit/GuideSourceParts'
import { setGuideOf, useGuideSource, type GuideSource } from '../nextVisit/useGuideSource'
import { createAppointment, type AppointmentKind, type AppointmentRow, type CreateAppointmentBody } from './api'
import { CancelAppointmentDialog, NoShowDialog, RevertNoShowDialog, type DialogTarget } from './AppointmentDialogs'
import { APPOINTMENT_PERM } from './permissions'
import { BirthCheck } from './BirthCheck'
import { checkBirth, kindLabels, parseDateInput, parseTimeInput, physicianText, statusCell, timeRange } from './format'

/** 画面Cが読んだ、この患者の予約（読み込み中・失敗を含む）。 */
export type PatientAppointmentsState = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; serverToday: string; items: readonly AppointmentRow[] }

type SectionProps = {
  detail: PatientDetail
  state: PatientAppointmentsState
  reload: () => void
  /** この予約で受け付ける（画面R2 の「予約から」）。 */
  onAccept: (row: AppointmentRow) => void
  /** ［患者を探し直す］（F2 と同じ。入力は引き継がない）。 */
  onSearch: () => void
  /** 予約を作る段に、職員が入れた入力があるか（UI-3-8・13.2。画面Cが別の患者を開く前の知らせに使う）。 */
  onCreateDirtyChange: (dirty: boolean) => void
  /** 受付一覧・「次回の目安・予約なし」の一覧の［次の予約を取る］で開いた回の、もとの受付（next-visit-guide.md 14.5）。段を開いた状態で出す。 */
  guideSource?: GuideSource | null
  /** 目安から開いた段を閉じた（やめた・予約した）。枠が、もとの受付を忘れる。 */
  onGuideSourceClosed?: () => void
}

type Created = { text: string; patient: IdentityRow; mismatch: boolean; booked: { serviceDate: string; startTime: string; kind: AppointmentKind } }

type Action = 'accept' | 'noshow' | 'revert' | 'cancel'

/** 13.4 の表を、画面Cの中（患者は開いている）に当てはめたもの。［患者を開く］は出さない（既に開いている）。 */
function actionsOf(row: AppointmentRow, today: string, canAccept: boolean): { left: Action[]; right: Action[]; note: string | null } {
  const isToday = row.serviceDate === today
  if (row.encounterMismatch) {
    return {
      left: [],
      right: [],
      note: isToday
        ? 'この予約の状態は、受付と食い違っています。受診したかどうかは受付（受付一覧）で確かめてください。この予約は画面からは直せません。管理者に知らせてください。'
        : 'この予約の状態は、受付と食い違っています。受診したかどうかは、この患者の受付と記録で確かめてください（受付一覧は本日の分だけです）。この予約は画面からは直せません。管理者に知らせてください。',
    }
  }
  switch (row.status) {
    case 'booked':
      if (row.overdue || row.serviceDate < today) {
        return { left: ['noshow'], right: ['cancel'], note: '予約の日が過ぎているため、この予約からは受け付けられません。来院したときは、来院せずにしてから予約なしで受け付けます。' }
      }
      if (isToday) return { left: [...(canAccept ? (['accept'] as const) : []), 'noshow'], right: ['cancel'], note: null }
      return { left: [], right: ['cancel'], note: '予約の日の前は、来院せず・受付はできません' }
    case 'noshow':
      return { left: [...(isToday && canAccept ? (['accept'] as const) : []), 'revert'], right: [], note: null }
    case 'arrived':
      return { left: [], right: [], note: '来院した予約は取り消せません。受付が誤りなら、受付一覧で受付を取り消すと予約は予約済みに戻ります。' }
    default:
      return { left: [], right: [], note: null }
  }
}

export function PatientAppointmentsSection({ detail, state, reload, onAccept, onSearch, onCreateDirtyChange, guideSource = null, onGuideSourceClosed }: SectionProps) {
  const canManageAll = useHasPermission(APPOINTMENT_PERM.manage)
  const canManageNutrition = useHasPermission(APPOINTMENT_PERM.nutritionManage)
  const canWrite = canManageAll || canManageNutrition
  const canAccept = canManageAll
  /** もとの受付は、開いている患者のものだけを使い、段を閉じるまで変えない（別の患者の受付なら使わない。サーバーも 409 で止める。HZ-550）。 */
  const [source, setSource] = useState(guideSource !== null && guideSource.patientId === detail.patientId && canManageAll ? guideSource : null)
  const closeSource = () => {
    setSource(null)
    if (source !== null) onGuideSourceClosed?.()
  }
  const [creating, setCreating] = useState(source !== null)
  const [created, setCreated] = useState<(Created & { source: GuideSource | null }) | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [dialog, setDialog] = useState<{ kind: 'noshow' | 'cancel' | 'revert'; target: DialogTarget } | null>(null)
  const [done, setDone] = useState<string | null>(null)
  const createdRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (created !== null) createdRef.current?.focus()
  }, [created])

  const today = state.kind === 'ok' ? state.serverToday : null
  const items = state.kind === 'ok' ? state.items : []
  const upcoming = today === null ? [] : items.filter((r) => r.serviceDate >= today)
  const past = today === null ? [] : [...items.filter((r) => r.serviceDate < today)].reverse()
  const selected = items.find((r) => r.appointmentId === selectedId) ?? null
  const band = selected === null || today === null ? null : actionsOf(selected, today, canAccept)

  const run = (a: Action, row: AppointmentRow) => {
    setDone(null)
    if (a === 'accept') {
      onAccept(row)
      return
    }
    if (today === null) return
    setDialog({ kind: a, target: { row, patient: detail, today } })
  }

  /** from の窓だけを閉じる（送信中に閉じて別の予約の窓を開いていたら、遅れて届いた応答でその窓を閉じない）。 */
  const close = (from: typeof dialog, outcome: { kind: 'done'; text: string } | { kind: 'stale' } | { kind: 'closed' }) => {
    setDialog((now) => (now === from ? null : now))
    if (outcome.kind === 'done') setDone(outcome.text)
    if (outcome.kind !== 'closed') reload()
  }

  const table = (rows: readonly AppointmentRow[], caption: string) => (
    <table className="patient-table">
      <caption className="visually-hidden">{caption}</caption>
      <thead>
        <tr>
          <th scope="col">予約の日</th>
          <th scope="col">時刻</th>
          <th scope="col">診療科</th>
          <th scope="col">担当医</th>
          <th scope="col">種類</th>
          <th scope="col">状態</th>
          <th scope="col">メモ</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => {
          const state = statusCell(r)
          const isSelected = r.appointmentId === selectedId
          return (
            <tr
              key={r.appointmentId}
              tabIndex={0}
              aria-selected={isSelected}
              aria-label={`${formatServiceDate(r.serviceDate)} ${timeRange(r)}  ${r.department.name}  ${kindLabels[r.kind]}  ${state.text}`}
              className={`selectable-row${isSelected ? ' selected-row' : ''}${r.status === 'cancelled' && !r.encounterMismatch ? ' cancelled-row' : ''}${state.attention ? ' attention-row' : ''}`}
              onClick={() => setSelectedId(r.appointmentId)}
              onFocus={() => setSelectedId(r.appointmentId)}
            >
              <td className="nowrap">{formatServiceDate(r.serviceDate)}</td>
              <td className="nowrap">{timeRange(r)}</td>
              <td className="nowrap">{r.department.name}</td>
              <td className="nowrap">{physicianText(r)}</td>
              <td className="nowrap">{kindLabels[r.kind]}</td>
              <td className={state.attention ? 'billing-attention' : undefined}>{state.text}</td>
              <td className="nowrap">{r.hasMemo ? 'メモあり' : ''}</td>
            </tr>
          )
        })}
      </tbody>
    </table>
  )

  return (
    <section aria-labelledby="appointments-section-title" className="panel">
      <h2 id="appointments-section-title">予約</h2>
      {created !== null && (
        <div ref={createdRef} tabIndex={-1}>
          {created.mismatch ? (
            <Notice kind="error">予約した患者が、開いている患者と違います。予約を確かめてください。</Notice>
          ) : (
            <Notice kind="done">
              <span>{created.text}</span>
              <br />
              <span>
                予約した患者：患者ID {formatPatientNumber(created.patient.patientNumber)} {created.patient.name}（{created.patient.nameKana}）{formatBirth(created.patient.birthDate, created.patient.age)}{' '}
                {sexLabels[created.patient.sex]}
                {rowMarks(created.patient) !== '―' && `　［${rowMarks(created.patient)}］`}
              </span>
              {created.source !== null && <GuideAndBooked source={created.source} booked={created.booked} />}
            </Notice>
          )}
        </div>
      )}
      {done !== null && <Notice kind="done">{done}</Notice>}
      {canWrite && !creating && (
        <div className="form-actions">
          <Button
            onClick={() => {
              setCreated(null)
              setCreating(true)
            }}
          >
            予約を作る
          </Button>
        </div>
      )}
      {creating && (
        <CreateAppointmentPanel
          detail={detail}
          today={today}
          source={source}
          onCancel={() => {
            setCreating(false)
            closeSource()
          }}
          onSearch={onSearch}
          onDirtyChange={onCreateDirtyChange}
          onCreated={(c) => {
            setCreating(false)
            setCreated({ ...c, source })
            closeSource()
            reload()
          }}
        />
      )}
      {state.kind === 'loading' && <p role="status">この患者の予約を読み込んでいます…</p>}
      {state.kind === 'failed' && <Notice kind="error">この患者の予約を読み込めませんでした。時間をおいて、患者を開き直してください。</Notice>}
      {state.kind === 'ok' && (
        <>
          <h3>これからの予約</h3>
          {upcoming.length === 0 ? <p>これからの予約はありません。</p> : table(upcoming, 'これからの予約（日時の早い順）')}
          <h3>過去の予約（90日）</h3>
          {past.length === 0 ? <p>過去90日の予約はありません。</p> : table(past, '過去90日の予約（新しい順）')}
        </>
      )}
      {selected !== null && band !== null && (
        <div aria-label="選んだ予約の操作" role="group" className="selected-band">
          <p className="selected-band-identity">
            選んだ行：{formatServiceDate(selected.serviceDate)} {timeRange(selected)}　{selected.department.name}　{kindLabels[selected.kind]}　{statusCell(selected).text}
          </p>
          {band.note !== null && <p className="field-hint">{band.note}</p>}
          <div className="form-actions">
            {band.left
              .filter((a) => a === 'accept' || canWrite)
              .map((a, i) => (
                // 予約を作る段が開いている間は、主な操作（1つの画面に1つ。VD-2-1）を［予約する］にする
                <Button key={a} variant={i === 0 && !creating ? 'primary' : 'normal'} onClick={() => run(a, selected)}>
                  {a === 'accept' ? (selected.status === 'noshow' ? '来院せずを戻して受け付ける' : 'この予約で受け付ける') : a === 'noshow' ? '来院せずにする' : '来院せずを戻す'}
                </Button>
              ))}
            <span className="spacer" />
            {canWrite &&
              band.right.map((a) => (
                <Button key={a} variant="heavy" onClick={() => run(a, selected)}>
                  予約を取り消す
                </Button>
              ))}
          </div>
        </div>
      )}
      {dialog?.kind === 'noshow' && <NoShowDialog target={dialog.target} onClose={(o) => close(dialog, o)} onStale={reload} />}
      {dialog?.kind === 'revert' && <RevertNoShowDialog target={dialog.target} onClose={(o) => close(dialog, o)} onStale={reload} />}
      {dialog?.kind === 'cancel' && (
        <CancelAppointmentDialog target={dialog.target} onClose={(o) => close(dialog, o)} onStale={reload} onSwitchToNoShow={() => setDialog({ kind: 'noshow', target: dialog.target })} />
      )}
    </section>
  )
}

type CreateProps = {
  detail: PatientDetail
  today: string | null
  onCancel: () => void
  onSearch: () => void
  onCreated: (created: Created) => void
  /** 次回の目安から開いたときの、もとの受付（なければ null）。 */
  source: GuideSource | null
  onDirtyChange: (dirty: boolean) => void
}

type Phase = 'input' | 'sending' | 'unknown'
type Field = 'serviceDate' | 'startTime' | 'durationMinutes' | 'departmentId' | 'kind' | 'memo'

const MEMO_MAX = 500
/** ［予約する］が［それでも予約する］に替わった後、続けて押した2回目を受けない長さ（知らせを読む前に2件目を入れない。#1273）。 */
const REPLACED_GUARD_MS = 1000
const kinds: readonly AppointmentKind[] = ['consultation', 'test_only', 'nutrition_guidance']

/** 画面AP3：予約を作る（13.5。確かめの重さは「軽い」で、ダイアログを出さない）。 */
function CreateAppointmentPanel({ detail, today, onCancel, onSearch, onCreated, onDirtyChange, source }: CreateProps) {
  const nutritionOnly = !useHasPermission(APPOINTMENT_PERM.manage)
  const [options, setOptions] = useState<ReceptionOptions | null>(null)
  const [optionsError, setOptionsError] = useState<string | null>(null)
  const [heard, setHeard] = useState('')
  const [date, setDate] = useState('')
  const [start, setStart] = useState('')
  const [duration, setDuration] = useState('')
  const [departmentId, setDepartmentId] = useState('')
  const [physician, setPhysician] = useState('')
  const [kind, setKind] = useState<AppointmentKind | ''>(nutritionOnly ? 'nutrition_guidance' : '')
  const [memo, setMemo] = useState('')
  const [acknowledged, setAcknowledged] = useState(false)
  const [sameDay, setSameDay] = useState<string | null>(null)
  const [phase, setPhase] = useState<Phase>('input')
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const requestId = useRef(crypto.randomUUID())
  const lastBody = useRef<CreateAppointmentBody | null>(null)
  const heardRef = useRef<HTMLInputElement>(null)
  const sameDayRef = useRef<HTMLDivElement>(null)
  /** ［予約する］が［それでも予約する］に替わった時刻（受けなかった押しがあれば、最後のその押し）。 */
  const replacedAt = useRef<number | null>(null)
  const dateRef = useRef<HTMLInputElement>(null)
  const startRef = useRef<HTMLInputElement>(null)
  const durationRef = useRef<HTMLInputElement>(null)
  const deptRef = useRef<HTMLInputElement>(null)
  const kindRef = useRef<HTMLInputElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const failureText = useFailureText()
  const reads = useGuideSource(source)
  const guide = setGuideOf(reads.guide)
  const sourceEncounter = reads.encounter.kind === 'ok' ? reads.encounter.value : null
  /** もとの受付から初めに入れた診療科・担当医（職員が入れた値ではないので、保存していない入力に数えない。14.5）。 */
  const [prefilled, setPrefilled] = useState<{ departmentId: string; physician: string } | null>(null)
  /** もとの受付の患者が予約の患者と違うと断られた。入力も送信も止める（14.5。HZ-550）。 */
  const [sourceMismatch, setSourceMismatch] = useState(false)

  const links = detail.identityLinks.filter((l) => l.otherPatient !== null)
  const needsBirth = detail.hasSameKana || links.length > 0
  const birthOk = !needsBirth || checkBirth(heard, detail.birthDate) === 'match'
  const needsAck = links.length > 0
  const locked = phase !== 'input' || sourceMismatch
  const parsedDate = parseDateInput(date)

  // 職員が入れた欄だけを「保存していない入力」に数える（受付の段と同じ考え。UI-3-8・13.2）。
  // 栄養指導だけの職員の種類の初めの値（栄養指導）は、職員が入れた値ではないので数えない。何も入れていない段では知らせない。
  const dirty =
    heard !== '' ||
    date !== '' ||
    start !== '' ||
    duration !== '' ||
    departmentId !== (prefilled?.departmentId ?? '') ||
    physician !== (prefilled?.physician ?? '') ||
    (kind !== '' && !nutritionOnly) ||
    memo !== '' ||
    acknowledged ||
    phase === 'unknown'
  useEffect(() => {
    onDirtyChange(dirty)
  }, [dirty, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])

  useEffect(() => {
    let live = true
    fetchOptions()
      .then((r) => {
        if (!live) return
        if (r.ok) setOptions(r.value)
        else setOptionsError('予約を作るための診療科の一覧を読めません。管理者に知らせてください。')
      })
      .catch((e: unknown) => {
        if (!live) return
        const text = failureText(e, '予約を作るための診療科の一覧を読めません')
        if (text !== '') setOptionsError(text)
      })
    return () => {
      live = false
    }
  }, [failureText])

  useEffect(() => {
    ;(needsBirth ? heardRef.current : dateRef.current)?.focus()
  }, [needsBirth])

  // もとの受付の診療科・担当医を、まだ何も選んでいないときに1回だけ入れる（選べる値にあるものだけ。種類・日・開始・長さは入れない。14.5）。
  if (options !== null && sourceEncounter !== null && prefilled === null) {
    const next = {
      departmentId: departmentId === '' && options.departments.some((d) => d.id === sourceEncounter.department.id) ? sourceEncounter.department.id : '',
      physician: physician === '' && options.physicians.some((s) => s.staffId === sourceEncounter.attendingPhysician.staffId) ? sourceEncounter.attendingPhysician.staffId : '',
    }
    setPrefilled(next)
    if (next.departmentId !== '') setDepartmentId(next.departmentId)
    if (next.physician !== '') setPhysician(next.physician)
  }
  // 目安から開いたときは、画面を開いた直後のフォーカス（画面の見出し）から、選択肢が出たところで段の最初の欄へ移し、段の見出しから見せる。
  const ready = source !== null && options !== null
  useEffect(() => {
    if (!ready) return
    ;(needsBirth ? heardRef.current : dateRef.current)?.focus({ preventScroll: true })
    titleRef.current?.scrollIntoView?.({ block: 'start' })
  }, [ready, needsBirth])

  const empty = options !== null && options.departments.length === 0

  // 409 で［予約する］が［それでも予約する］に入れ替わると、フォーカスが失われる。知らせに移して、読んでから選べるようにする（UI-7-6 の考え）。
  // 描き直しと同じ番で移す（後の番に回すと、間に入った続けての Enter が、替わったボタンを押す。#1273）。
  useLayoutEffect(() => {
    if (sameDay === null) return
    replacedAt.current = performance.now()
    sameDayRef.current?.focus()
  }, [sameDay])

  /**
   * ［それでも予約する］の押しを受けてよいか。同じ場所の［予約する］を続けて押した2回目では、知らせを読む前に2件目の予約が入る（#1273）。
   * 読みの後の予診の直しと同じ形（records/preinterviewEditFlow.ts）：続けての押し（2回目以降）と、替わってから1秒までの押しは受けず、
   * 受けなかった押しから数え直す。キーボードの押し（detail が 0）は、フォーカスが知らせに移った後に職員がボタンまで進んだものなので受ける。
   */
  const takesPress = (clicks: number): boolean => {
    if (clicks === 0 || replacedAt.current === null) return true
    const now = performance.now()
    if (clicks === 1 && now - replacedAt.current >= REPLACED_GUARD_MS) return true
    replacedAt.current = now
    return false
  }

  const send = async (body: CreateAppointmentBody) => {
    lastBody.current = body
    setPhase('sending')
    setFormError(null)
    try {
      const r = await createAppointment(body)
      if (r.ok) {
        const c = r.value
        const department = options?.departments.find((d) => d.id === body.departmentId)?.name ?? ''
        const ph = body.attendingPhysician === null ? '' : `　担当 ${options?.physicians.find((s) => s.staffId === body.attendingPhysician)?.displayName ?? ''}`
        const end = timeRange({ startTime: body.startTime, durationMinutes: body.durationMinutes })
        onCreated({
          text: `予約しました：${formatServiceDate(body.serviceDate)} ${end}　${department}${ph}　${kindLabels[body.kind]}`,
          patient: c.patient,
          mismatch: c.patient.patientId !== detail.patientId,
          booked: { serviceDate: body.serviceDate, startTime: body.startTime, kind: body.kind },
        })
        return
      }
      const p = r.problem
      setPhase('input')
      if (p.status === 409 && p.type === 'same-day-appointment-exists') {
        // API は同じ日の予約を配列（existingAppointments：ID・時刻・種類）で返す（8.1節）。全件を「10:00 診察、14:00 栄養指導」の形で並べる。
        const list = Array.isArray(p.body.existingAppointments) ? (p.body.existingAppointments as unknown[]) : []
        const what = list
          .flatMap((x) => {
            if (typeof x !== 'object' || x === null) return []
            const e = x as Record<string, unknown>
            if (typeof e.startTime !== 'string') return []
            const k = typeof e.kind === 'string' && e.kind in kindLabels ? ` ${kindLabels[e.kind as AppointmentKind]}` : ''
            return [`${e.startTime}${k}`]
          })
          .join('、')
        // 「注意：」は知らせの枠（Notice の warning）が付けるので、文には入れない。
        setSameDay(`この患者には、${formatServiceDate(body.serviceDate)}にすでに予約があります${what === '' ? '' : `：${what}`}。もう1件入れるときは［それでも予約する］を押してください。`)
      } else if (p.status === 409 && p.type === 'identity-link-acknowledgement-required') {
        setAcknowledged(false)
        setFormError('同一人物の疑いの印がある患者です。この患者で予約するかを選んでください。')
      } else if (p.type === 'appointment-source-patient-mismatch') {
        setSourceMismatch(true)
        setFormError('予約していません。次回の目安の受付の患者と、予約の患者が違います。受付一覧から選び直してください。')
      } else if (p.type === 'source-encounter-not-found' || p.type === 'source-encounter-cancelled') {
        setFormError('予約していません。次回の目安の受付が見つからないか、取り消されています。受付一覧を読み直してください。')
        requestId.current = crypto.randomUUID()
      } else if (p.type === 'appointment-not-after-source-encounter') {
        setErrors({ serviceDate: `目安の受付の日${sourceEncounter === null ? '' : `（${formatDate(sourceEncounter.serviceDate)}）`}より後の日にしてください` })
        requestId.current = crypto.randomUUID()
        window.setTimeout(() => dateRef.current?.focus(), 0)
      } else if (p.status === 422 && p.type === 'appointment-in-past') {
        setErrors({ serviceDate: '今日より前の日には予約できません（今日で、時刻が過ぎているときも同じです）' })
        requestId.current = crypto.randomUUID()
      } else if (p.status === 409 && p.type === 'request-id-reused') {
        requestId.current = crypto.randomUUID()
        setFormError('この入力は既に別の内容で送られています。予約の一覧を読み直しました。')
      } else if (p.status === 400 || p.status === 422) {
        setErrors({
          serviceDate: p.errors.serviceDate,
          startTime: p.errors.startTime,
          durationMinutes: p.errors.durationMinutes,
          departmentId: p.errors.departmentId ?? p.errors.attendingPhysician,
          kind: p.errors.kind,
          memo: p.errors.memo,
        })
        setFormError('予約できませんでした。欄の近くの文を見て直してください。')
        requestId.current = crypto.randomUUID()
      } else if (p.status === 404) {
        setFormError('この患者で予約できませんでした。患者を開き直してください。')
      } else {
        setPhase('unknown')
      }
    } catch (e) {
      if (e instanceof NetworkError) {
        setPhase('unknown')
        return
      }
      const text = failureText(e, '予約できませんでした。入力は残っています')
      setFormError(text === '' ? null : text)
      setPhase('input')
    }
  }

  const submit = (sameDayAcknowledged: boolean) => {
    if (locked || options === null || empty) return
    if (!birthOk) return heardRef.current?.focus()
    const missing: Partial<Record<Field, string>> = {}
    const time = parseTimeInput(start)
    const minutes = Number(duration.normalize('NFKC').trim())
    if (parsedDate === null) missing.serviceDate = date.trim() === '' ? '予約の日を入れてください' : '日付は 2026/12/06 か 20261206 の形で入れてください'
    else if (today !== null && parsedDate < today) missing.serviceDate = '今日より前の日には予約できません'
    if (time === null) missing.startTime = start.trim() === '' ? '開始を入れてください' : '開始は 10:00 の形で入れてください'
    if (!Number.isInteger(minutes) || minutes < 5 || minutes > 480) missing.durationMinutes = '長さは5〜480（分）で入れてください'
    if (departmentId === '') missing.departmentId = '診療科を選んでください'
    if (kind === '') missing.kind = '種類を選んでください'
    if (memo.trim().length > MEMO_MAX) missing.memo = `メモは${MEMO_MAX}文字以内で入れてください`
    setErrors(missing)
    if (missing.serviceDate) return dateRef.current?.focus()
    if (missing.startTime) return startRef.current?.focus()
    if (missing.durationMinutes) return durationRef.current?.focus()
    if (missing.departmentId) return deptRef.current?.focus()
    if (missing.kind || kind === '') return kindRef.current?.focus()
    if (missing.memo || parsedDate === null || time === null) return
    if (needsAck && !acknowledged) {
      setFormError('同一人物の疑いの印がある患者です。この患者で予約するかを選んでください。')
      return
    }
    void send({
      requestId: requestId.current,
      patientId: detail.patientId,
      serviceDate: parsedDate,
      startTime: time,
      durationMinutes: minutes,
      departmentId,
      attendingPhysician: physician === '' ? null : physician,
      kind,
      memo: memo.trim() === '' ? null : memo.trim(),
      sameDayAcknowledged,
      identityLinkAcknowledged: needsAck && acknowledged,
      ...(source === null ? {} : { sourceEncounterId: source.encounterId }),
    })
  }

  const onEnter = (e: KeyboardEvent) => {
    // 知らせにフォーカスがあるときの Enter では送らない（Enter を続けて押して、知らせを読まずに［それでも予約する］にしないため）。
    if (e.key === 'Enter' && !e.nativeEvent.isComposing && !(e.target instanceof HTMLButtonElement) && e.target !== sameDayRef.current) {
      e.preventDefault()
      submit(sameDay !== null)
    }
  }

  const err = (f: Field) => (errors[f] ? <span className="field-error">{errors[f]}</span> : null)

  return (
    <section aria-labelledby="create-appointment-title" className="panel panel-attention" onKeyDown={locked ? undefined : onEnter}>
      <h3 id="create-appointment-title" ref={titleRef}>
        予約を作る　対象：患者ID <PatientNumber value={detail.patientNumber} />　{detail.name}（{detail.nameKana}）{formatBirth(detail.birthDate, detail.age)}　{sexLabels[detail.sex]}
      </h3>
      {source !== null && <GuideSourceFrame source={source} reads={reads} />}
      {needsBirth && (
        <BirthCheck
          label="聞いた生年月日"
          lead="電話のときは、相手に生年月日を言ってもらい、入れてください。"
          mismatchText={`開いている患者の生年月日（${formatDate(detail.birthDate)}）と合いません。別の患者かもしれません。`}
          mismatchAction={
            <Button onClick={onSearch}>患者を探し直す</Button>
          }
          birthDate={detail.birthDate}
          value={heard}
          onChange={setHeard}
          disabled={locked}
          inputRef={heardRef}
        />
      )}
      {needsAck && (
        <fieldset className="plain form-row">
          <legend className="label">同一人物の疑いの印があります</legend>
          <label className="choice">
            <input type="checkbox" checked={acknowledged} disabled={locked} onChange={(e) => setAcknowledged(e.target.checked)} />
            この患者（患者ID {formatPatientNumber(detail.patientNumber)}）で予約する
          </label>
        </fieldset>
      )}
      {options === null && optionsError === null && <p role="status">予約の選択肢を読み込んでいます…</p>}
      {optionsError !== null && <Notice kind="error">{optionsError}</Notice>}
      {empty && <Notice kind="error">予約に使う診療科（または担当医の候補）が登録されていません。管理者に知らせてください。</Notice>}
      {options !== null && (
        <>
          <div className="form-row">
            <label htmlFor="appt-date" className="label">
              予約の日*
            </label>
            <input id="appt-date" ref={dateRef} value={date} disabled={locked} inputMode="numeric" onChange={(e) => setDate(e.target.value)} />
            {parsedDate !== null && <span className="field-hint">→ {formatServiceDate(parsedDate)}</span>}
            {/* 目安の日は候補として出すだけで、初めから入れない（14.5）。過ぎた日は予約できないので、候補に出さない */}
            {guide !== null && today !== null && guide.targetDate >= today && (
              <>
                <Button
                  disabled={locked}
                  onClick={() => {
                    setDate(formatDate(guide.targetDate))
                    setErrors((prev) => ({ ...prev, serviceDate: undefined }))
                    startRef.current?.focus()
                  }}
                >
                  {formatServiceDate(guide.targetDate)}を入れる
                </Button>
                <span className="field-hint">次回の目安の日</span>
              </>
            )}
            {guide !== null && today !== null && guide.targetDate < today && <span className="field-hint">次回の目安の日（{formatServiceDate(guide.targetDate)}）は過ぎています</span>}
            {err('serviceDate')}
          </div>
          <div className="form-row">
            <label htmlFor="appt-start" className="label">
              開始*
            </label>
            <input id="appt-start" ref={startRef} value={start} disabled={locked} placeholder="10:00" onChange={(e) => setStart(e.target.value)} />
            {err('startTime')}
            <label htmlFor="appt-duration" className="label">
              長さ*（分）
            </label>
            <input id="appt-duration" ref={durationRef} value={duration} disabled={locked} inputMode="numeric" aria-describedby="appt-duration-hint" onChange={(e) => setDuration(e.target.value)} />
            <span id="appt-duration-hint" className="field-hint">
              5〜480（分）
            </span>
            {err('durationMinutes')}
          </div>
          <fieldset className="plain form-row">
            <legend className="label">診療科*</legend>
            {options.departments.map((d, i) => (
              <label key={d.id} className="choice">
                <input ref={i === 0 ? deptRef : undefined} type="radio" name="appt-department" checked={departmentId === d.id} disabled={locked} onChange={() => setDepartmentId(d.id)} />
                {d.name}
              </label>
            ))}
            {err('departmentId')}
          </fieldset>
          <div className="form-row">
            <label htmlFor="appt-physician" className="label">
              担当医
            </label>
            <select id="appt-physician" value={physician} disabled={locked} onChange={(e) => setPhysician(e.target.value)}>
              <option value="">指定なし</option>
              {options.physicians.map((s) => (
                <option key={s.staffId} value={s.staffId}>
                  {s.displayName ?? '（名前のない職員）'}
                </option>
              ))}
            </select>
            {prefilled !== null && (prefilled.departmentId !== '' || prefilled.physician !== '') && <span className="field-hint">診療科と担当医は、もとの受付から</span>}
          </div>
          <fieldset className="plain form-row">
            <legend className="label">種類*</legend>
            {kinds
              .filter((k) => !nutritionOnly || k === 'nutrition_guidance')
              .map((k, i) => (
                <label key={k} className="choice">
                  <input ref={i === 0 ? kindRef : undefined} type="radio" name="appt-kind" checked={kind === k} disabled={locked} onChange={() => setKind(k)} />
                  {kindLabels[k]}
                </label>
              ))}
            {err('kind')}
          </fieldset>
          <div className="form-row">
            <label htmlFor="appt-memo" className="label">
              メモ
            </label>
            <input id="appt-memo" className="wide" value={memo} disabled={locked} onChange={(e) => setMemo(e.target.value)} />
            <span className="field-hint">（{MEMO_MAX}文字まで。患者に関わることを書く欄。ログには出ません）</span>
            {err('memo')}
          </div>
          {sameDay !== null && (
            <div ref={sameDayRef} tabIndex={-1}>
              <Notice kind="warning">{sameDay}</Notice>
            </div>
          )}
          {formError !== null && <Notice kind="error">{formError}</Notice>}
          {phase === 'unknown' && (
            <Notice kind="warning">予約できたかどうか確かめられませんでした。［予約されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には予約しません）。</Notice>
          )}
          <div className="form-actions">
            <Button onClick={onCancel} disabled={phase === 'sending'}>
              やめる
            </Button>
            <span className="spacer" />
            {!birthOk && <span className="field-hint">聞いた生年月日が開いている患者と合うと押せます</span>}
            {phase === 'unknown' ? (
              <Button variant="primary" onClick={() => lastBody.current !== null && void send(lastBody.current)}>
                予約されたか確かめる
              </Button>
            ) : sameDay !== null ? (
              <Button variant="primary" disabled={locked || !birthOk} onClick={(e) => takesPress(e.detail) && submit(true)}>
                それでも予約する
              </Button>
            ) : (
              <Button variant="primary" busy={phase === 'sending'} busyText="予約しています…" disabled={locked || empty || !birthOk} onClick={() => submit(false)}>
                予約する
              </Button>
            )}
          </div>
        </>
      )}
    </section>
  )
}
