// 画面R2：受付を作る（docs/specs/visit-flow.md 14.4節）。患者の基本情報（画面C）の「本日」の札の中に開く入力の段（#820）。
// 患者を開かずに受付を作る経路は置かない（受付の対象の患者を帯2と同じ患者に限る。UI-3-7）。
// 3つの欄（診療科・担当医・来院の種類）には既定の値を入れない（前の患者の値や既定の値のまま、見ずに送られることを防ぐ）。
// requestId は段を開くたびに作り、結果が分からない失敗では入力を変えさせずに同じ requestId・同じ内容で送り直す（7.1節）。
// 予約から受け付ける形（docs/specs/appointments.md 13.6）：結び付ける予約を見せ、診療科・担当医に予約の値を入れ（14.4 の例外）、
// 同じ読みの患者・同一人物の疑いの印がある患者では来院した方の生年月日を照らさせる（HZ-205）。本日の予約がある患者を［受付する］から
// 開いたときは、どの予約で受け付けるか（予約なしを含む）を選ばせる（HZ-204）。
// 本日の受付の知らせ（docs/specs/patient-today-encounters.md 9.5）：診療科が違えばサーバーは2つ目の受付を止めないので、この知らせが守りになる。
// 読み終えるまで送らせず、知らせが出た・替わった直後の押しも受けない（読む前の押しで2つ目を作らない）。
import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react'
import type { AppointmentRow } from '../appointments/api'
import { BirthCheck } from '../appointments/BirthCheck'
import { appointmentText, checkBirth, kindLabels, timeRange } from '../appointments/format'
import { NetworkError } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatDate, formatPatientNumber, sexLabels, type Sex } from '../patients/format'
import type { PatientId } from '../patients/patientId'
import type { TodayEncountersState } from '../patients/usePatientToday'
import { guardMs, usePressGuard } from '../records/pressGuard'
import { shownWithoutScroll } from '../records/shownWithoutScroll'
import { Choice, Choices } from '../patients/Choices'
import { Button, Notice, PatientNumber, SelectField, TextField } from '../ui'
import styles from './AcceptPanel.module.css'
import { ChosenUserId } from './ChosenUserId'
import {
  createEncounter,
  existingAcceptedAt,
  fetchEncounter,
  fetchOptions,
  linkedPatientsOf,
  type CreateBody,
  type ReceptionOptions,
  type VisitKind,
} from './api'
import { formatTime, visitKindLabels } from './format'
import { namesakeUserId, physicianLabel } from './physicianLabel'
import { useStatusLabels } from './statusLabelsContext'
import { isLive, physicianName, readFailedText } from './todayEncounters'

/** 段の見出しに出す、受付の対象の患者。 */
export type AcceptTarget = {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly age: number
  readonly sex?: Sex
  /** 同じ読みの患者がいる（帯2と同じ情報。予約から受け付けるときの本人の確かめに使う。HZ-205）。 */
  readonly hasSameKana?: boolean
  /** 有効な同一人物の疑いの印の相手（帯2と同じ情報。REQ-103 の7）。 */
  readonly linkedPatients: readonly { readonly patientId: PatientId; readonly patientNumber: string; readonly name: string | null }[]
}

type Props = {
  target: AcceptTarget
  onCancel: () => void
  /** 受け付けた。text は画面Cに残す「受付しました：…」の文。 */
  onAccepted: (text: string) => void
  /** 印の相手の患者を開く（入力は引き継がない）。 */
  onOpenOther: (patientId: PatientId, identity: string, name: string | null) => void
  onDirtyChange: (dirty: boolean) => void
  /** 予約一覧から開いたときの、結び付ける予約（予約一覧の行の値。患者は target と同じ）。 */
  fromAppointment?: AppointmentRow | null
  /**
   * この患者の本日の予約（画面Cの予約の節で読んだもの。読み込み中は 'loading'、読めなければ 'failed'、予約を見る権限がなければ null）。
   * 「本日のほかの予約」と「どの予約で受け付けるか」に使う。
   */
  todays?: readonly AppointmentRow[] | 'loading' | 'failed' | null
  /** サーバーの今日（YYYY-MM-DD）。 */
  today?: string | null
  /** 段を閉じて、画面Cに誤りを残す（409 appointment-patient-mismatch など）。 */
  onAbort?: (text: string) => void
  /** ［受付一覧で見る］（409 appointment-already-arrived）。 */
  onShowEncounter?: (encounterId: string | null) => void
  /** この患者の本日の受付（画面Cの読み。段を開いたときに読み直したもの）。受付を見る権限がなければ null。 */
  encounters?: TodayEncountersState | null
  /** 本日の受付を読み直す（［読み直す］と、409 same-day-encounter-exists の後）。 */
  onRereadEncounters?: () => void
  /** 送信中・結果が分からない間か（この間は、開く理由の窓を出さない。9.5）。 */
  onHoldChange?: (held: boolean) => void
}

type Phase = 'input' | 'sending' | 'unknown'

const REASON_MAX = 200

const fieldLabels = { departmentId: '診療科', attendingPhysician: '担当医', visitKind: '来院の種類' } as const
type Field = keyof typeof fieldLabels

/** 受け付けられる本日の予約（予約済み・来院せず。取り消し・受診済み・来院は除く）。 */
function bookable(rows: readonly AppointmentRow[], today: string | null | undefined): AppointmentRow[] {
  return rows.filter((r) => r.serviceDate === today && (r.status === 'booked' || r.status === 'noshow') && !r.encounterMismatch)
}

export function AcceptPanel({ target, onCancel, onAccepted, onOpenOther, onDirtyChange, fromAppointment = null, todays = null, today = null, onAbort, onShowEncounter, encounters = null, onRereadEncounters, onHoldChange }: Props) {
  const todaysRows = Array.isArray(todays) ? (todays as readonly AppointmentRow[]) : []
  /** 画面Cの［受付する］から開き、本日の予約があるときは、どの予約で受け付けるかを選ばせる（最初はどれも選ばない）。 */
  const choices = fromAppointment === null ? bookable(todaysRows, today) : []
  /** 選んだ予約（'none' は予約なし、null はまだ選んでいない）。 */
  const [choice, setChoice] = useState<string | null>(fromAppointment?.appointmentId ?? null)
  /** 409 appointment-not-today・appointment-cancelled の後に［予約なしで受け付ける］を押した。 */
  const [withoutAppointment, setWithoutAppointment] = useState(false)
  const appointment = withoutAppointment
    ? null
    : fromAppointment ?? (choice !== null && choice !== 'none' ? (choices.find((c) => c.appointmentId === choice) ?? null) : null)
  /** 409 appointment-noshow を受けた（段を開いた後に別の職員が来院せずにした）。 */
  const [noShowNow, setNoShowNow] = useState(false)
  const revert = appointment !== null && (appointment.status === 'noshow' || noShowNow)
  const [birth, setBirth] = useState('')
  const needsBirth = appointment !== null && (target.hasSameKana === true || target.linkedPatients.length > 0)
  const birthOk = !needsBirth || checkBirth(birth, target.birthDate) === 'match'
  const appointmentContext = fromAppointment !== null || choices.length > 0
  const needsChoice = choices.length > 0 && choice === null
  const todaysLoading = todays === 'loading'
  const others = appointment === null ? [] : todaysRows.filter((r) => r.appointmentId !== appointment.appointmentId && r.serviceDate === today && r.status !== 'cancelled' && r.status !== 'fulfilled')
  /** 409 の後に段の中に出す文と次の操作（13.6 の表）。 */
  const [appointmentProblem, setAppointmentProblem] = useState<{ text: string; next: 'without' | 'show'; encounterId?: string | null } | null>(null)
  const birthRef = useRef<HTMLInputElement>(null)
  const choiceRef = useRef<HTMLInputElement>(null)
  const [options, setOptions] = useState<ReceptionOptions | null>(null)
  const [optionsError, setOptionsError] = useState<string | null>(null)
  const [departmentId, setDepartmentId] = useState('')
  const [physician, setPhysician] = useState('')
  const [visitKind, setVisitKind] = useState<VisitKind | ''>('')
  /** 印の相手がいるとき、「この患者で受け付ける」を選んだか。 */
  const [acknowledged, setAcknowledged] = useState(false)
  /** サーバーが 409 で返した、印の相手（帯2を読んだ後に付いた印）。 */
  const [serverLinks, setServerLinks] = useState<readonly { patientId: PatientId; patientNumber: string }[] | null>(null)
  /**
   * 409 same-day-encounter-exists を受けた：そのとき送った診療科と、既にある受付の受付時刻（分からなければ空）。
   * 409 は送った診療科についての答えなので、選んでいる診療科が違う間は注意と理由を出さず、理由も送らない。
   */
  const [sameDay, setSameDay] = useState<{ departmentId: string; acceptedAt: string | null } | null>(null)
  const [reason, setReason] = useState('')
  const [phase, setPhase] = useState<Phase>('input')
  const [errors, setErrors] = useState<Partial<Record<Field | 'sameDayReason', string>>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const requestId = useRef(crypto.randomUUID())
  /** 結果が分からない失敗のときに、そのまま送り直す本文。 */
  const lastBody = useRef<CreateBody | null>(null)
  const firstRef = useRef<HTMLInputElement>(null)
  const ackRef = useRef<HTMLInputElement>(null)
  const physicianRef = useRef<HTMLSelectElement>(null)
  const visitRef = useRef<HTMLInputElement>(null)
  const reasonRef = useRef<HTMLInputElement>(null)
  const failureText = useFailureText()

  const links = serverLinks ?? target.linkedPatients
  const needsAck = links.length > 0
  /** 選んでいる診療科に、本日すでに受付がある（409 を受けた診療科と同じ）。 */
  const sameDayActive = sameDay !== null && sameDay.departmentId === departmentId
  const locked = phase !== 'input'

  /**
   * 知らせに出している本日の受付。送信中・結果が分からない間は動かさず、入力に戻ったら、届いていた分に替える
   * （今送った受付そのものを「既にある受付」と読ませないため。9.5）。
   */
  const [shown, setShown] = useState(encounters)
  if (!locked && shown !== encounters) setShown(encounters)
  const checking = shown?.kind === 'loading'
  const existing = shown?.kind === 'ok' ? shown.items.filter(isLive) : []
  const hasNotice = shown?.kind === 'failed' || existing.length > 0
  const statusLabels = useStatusLabels()
  const titleRef = useRef<HTMLHeadingElement>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  /** 知らせが出た・替わった時（その後に受けなかった押しがあれば、最後のその押し）。知らせがなければ null。 */
  const noticeSince = useRef<number | null>(null)
  /**
   * 今の知らせを、受けなかった押しの後に一度見える所へ出したか。出した後は、見えているかをもう問わない
   * （知らせが面より長いときや、出した後に欄へ戻ったときに、送れなくならないようにする）。
   */
  const noticeBrought = useRef(false)
  const drawn = options !== null
  useLayoutEffect(() => {
    noticeSince.current = drawn && hasNotice ? performance.now() : null
    noticeBrought.current = false
  }, [shown, hasNotice, drawn])
  /**
   * 知らせを読む前の押しを受けない（9.5）。知らせが出てから1秒たっていても、知らせの全体が見えていなければ受けない
   * （段が長いと、欄の Enter は知らせが画面の外にあるまま押せる）。受けなければ、知らせを見える所へ出してフォーカスを移し、
   * その時から数え直す。clicks は click の detail。
   * records/pressGuard.ts と違い、キーボードの押し（0）も数える：フォーカスが欄に残ったまま Enter を続けて押す使い方があるため。
   */
  const refuses = (clicks: number) => {
    const notice = noticeRef.current
    if (noticeSince.current === null || notice === null) return false
    const now = performance.now()
    if (clicks < 2 && now - noticeSince.current >= guardMs && (noticeBrought.current || shownWithoutScroll(notice))) return false
    noticeSince.current = now
    noticeBrought.current = true
    notice.focus({ preventScroll: true })
    notice.scrollIntoView?.({ block: 'nearest' })
    return true
  }
  /** ［読み直す］で知らせが縮むと、［やめる］がその場所へ上がってくる。続けての2回目の押しで、段を閉じて入力を捨てない。 */
  const cancelPress = usePressGuard()
  const reread = (e: MouseEvent<HTMLButtonElement>) => {
    const at = document.activeElement
    if (at === null || at === document.body || at === e.currentTarget) titleRef.current?.focus()
    cancelPress.arm()
    onRereadEncounters?.()
  }
  useEffect(() => {
    onHoldChange?.(locked)
    return () => onHoldChange?.(false)
  }, [locked, onHoldChange])

  /** 予約の値で入れた診療科・担当医（職員が入れた値ではないので、入力があることに数えない）。 */
  const [prefilledValues, setPrefilledValues] = useState<{ departmentId: string; physician: string }>({ departmentId: '', physician: '' })
  useEffect(() => {
    onDirtyChange(
      (departmentId !== '' && departmentId !== prefilledValues.departmentId) ||
        (physician !== '' && physician !== prefilledValues.physician) ||
        visitKind !== '' ||
        reason !== '' ||
        birth !== '' ||
        phase === 'unknown',
    )
  }, [departmentId, physician, visitKind, reason, birth, phase, prefilledValues, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])

  useEffect(() => {
    let live = true
    fetchOptions()
      .then((r) => {
        if (!live) return
        if (r.ok) setOptions(r.value)
        else setOptionsError('受付の選択肢を読み込めませんでした。時間をおいて、段を開き直してください。')
      })
      .catch((e: unknown) => {
        if (!live) return
        const text = failureText(e, '受付の選択肢を読み込めませんでした')
        if (text !== '') setOptionsError(text)
      })
    return () => {
      live = false
    }
  }, [failureText])

  // 開いたときのフォーカス（14.11節）：印があるときはその選択、なければ診療科。
  const focusedOnce = useRef(false)
  useEffect(() => {
    if (options === null || focusedOnce.current) return
    focusedOnce.current = true
    if (needsAck) ackRef.current?.focus()
    else if (needsBirth) birthRef.current?.focus()
    else if (choices.length > 0) choiceRef.current?.focus()
    else if (appointment !== null) visitRef.current?.focus()
    else firstRef.current?.focus()
  }, [options, needsAck, needsBirth, choices.length, appointment])

  // 理由の欄は送信中（locked）だと disabled で、フォーカスを受けられない。409 の結果が先に描画され
  // phase が 'input' に戻るのが後になる順序でも移るよう、入力に戻ったときに、この 409 ごとに1回だけ移す。
  const focusedSameDay = useRef<typeof sameDay>(null)
  useEffect(() => {
    if (sameDay === null || locked || focusedSameDay.current === sameDay) return
    focusedSameDay.current = sameDay
    reasonRef.current?.focus()
  }, [sameDay, locked])

  const empty = options !== null && (options.departments.length === 0 || options.physicians.length === 0)

  // 予約の値を診療科・担当医の初めの値にする（13.6。14.4 の「既定の値を入れない」の例外）。来院の種類は入れない。
  const prefilled = useRef<string | null>(null)
  useEffect(() => {
    if (options === null || appointment === null || prefilled.current === appointment.appointmentId) return
    prefilled.current = appointment.appointmentId
    const dept = options.departments.some((d) => d.id === appointment.department.id) ? appointment.department.id : ''
    const ph = appointment.attendingPhysician
    const phys = ph !== null && options.physicians.some((s) => s.staffId === ph.staffId) ? ph.staffId : ''
    setDepartmentId(dept)
    setPhysician(phys)
    setPrefilledValues({ departmentId: dept, physician: phys })
  }, [options, appointment])

  const send = async (body: CreateBody) => {
    lastBody.current = body
    setPhase('sending')
    setFormError(null)
    try {
      const r = await createEncounter(body)
      if (r.ok) {
        await finish(r.value.encounterId, body)
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'appointment-patient-mismatch') {
        onAbort?.('開いている患者と、予約の患者が違います。受け付けていません。予約一覧から、予約の患者を開き直してください。')
        return
      } else if (p.status === 404 && p.type === 'appointment-not-found') {
        onAbort?.('この予約が見つかりません。予約一覧を読み直してください。')
        return
      } else if (p.status === 409 && p.type === 'appointment-not-today') {
        setAppointmentProblem({ text: 'この予約は本日の予約ではありません。受け付けていません。来院した場合は予約なしで受け付けます。', next: 'without' })
        setPhase('input')
      } else if (p.status === 409 && p.type === 'appointment-cancelled') {
        setAppointmentProblem({ text: 'この予約は取り消されています。受け付けていません。', next: 'without' })
        setPhase('input')
      } else if (p.status === 409 && p.type === 'appointment-noshow') {
        // 送り直す本文が変わる（revertNoShow）ので、新しい requestId にする（7.1 の request-id-reused を避ける）。自動では送り直さない。
        requestId.current = crypto.randomUUID()
        setNoShowNow(true)
        setPhase('input')
      } else if (p.status === 409 && p.type === 'appointment-already-arrived') {
        setAppointmentProblem({ text: 'この予約は、既に受け付けられています。', next: 'show', encounterId: typeof p.body.encounterId === 'string' ? p.body.encounterId : null })
        setPhase('input')
      } else if (p.status === 409 && p.type === 'same-day-encounter-exists') {
        setSameDay({ departmentId: body.departmentId, acceptedAt: existingAcceptedAt(p.body) })
        setPhase('input')
        // 段を開いた後に受け付けられていた。読み直して出す（診療科を変えて 409 の知らせが消えても、受付があることが残る）
        onRereadEncounters?.()
      } else if (p.status === 409 && p.type === 'identity-link-acknowledgement-required') {
        setServerLinks(linkedPatientsOf(p.body))
        setAcknowledged(false)
        setPhase('input')
        ackRef.current?.focus()
      } else if (p.status === 409 && p.type === 'request-id-reused') {
        requestId.current = crypto.randomUUID()
        setFormError('受付できませんでした。入力を確かめて、もう一度［受付する］を押してください。')
        setPhase('input')
      } else if (p.status === 400) {
        setErrors({
          departmentId: p.errors.departmentId,
          attendingPhysician: p.errors.attendingPhysician,
          visitKind: p.errors.visitKind,
          sameDayReason: p.errors.sameDayReason,
        })
        setFormError('受付できませんでした。欄の近くの文を見て直してください。')
        // 中身を直して送るので、新しい requestId にする（7.1 の request-id-reused を避ける）。
        requestId.current = crypto.randomUUID()
        setPhase('input')
      } else if (p.status === 404) {
        setFormError('この患者を受け付けられませんでした。患者を開き直してください。')
        setPhase('input')
      } else {
        // 503 commit-outcome-unknown・temporarily-unavailable など：受付できたかどうか分からない。
        setPhase('unknown')
      }
    } catch (e) {
      if (e instanceof NetworkError) {
        setPhase('unknown')
        return
      }
      const text = failureText(e, '受付できませんでした。入力は残っています')
      setFormError(text === '' ? null : text)
      setPhase('input')
    }
  }

  /** 受け付けた後：受付時刻はサーバーの値で出す（読めなければ時刻を出さない）。 */
  const finish = async (encounterId: string, body: CreateBody) => {
    const departmentName = options?.departments.find((d) => d.id === body.departmentId)?.name ?? ''
    const chosen = options?.physicians.find((s) => s.staffId === body.attendingPhysician)
    const physicianText = options === null || chosen === undefined ? '' : physicianLabel(options.physicians, chosen)
    let time = ''
    try {
      const r = await fetchEncounter(encounterId)
      if (r.ok) time = `　${formatTime(r.value.acceptedAt)}`
    } catch {
      // 時刻だけを出さない（受付はできている）。
    }
    const from = body.appointmentId === undefined ? '' : `（予約 ${appointment?.startTime ?? ''} から${body.revertNoShow === true ? '。来院せずを戻しました' : ''}）`
    onAccepted(
      `受付しました：患者ID ${formatPatientNumber(target.patientNumber)} ${target.name}　${departmentName}　担当 ${physicianText}　${visitKindLabels[body.visitKind]}${time}${from}`,
    )
  }

  const submit = (clicks: number) => {
    if (phase !== 'input' || options === null || empty || todaysLoading || checking) return
    if (refuses(clicks)) return
    if (needsChoice) {
      setFormError('この患者には本日の予約があります。どれで受け付けるか（予約なしを含む）を選んでください。')
      choiceRef.current?.focus()
      return
    }
    if (!birthOk) {
      birthRef.current?.focus()
      return
    }
    const missing: Partial<Record<Field, string>> = {}
    if (departmentId === '') missing.departmentId = '診療科を選んでください'
    if (physician === '') missing.attendingPhysician = '担当医を選んでください'
    if (visitKind === '') missing.visitKind = '来院の種類を選んでください'
    setErrors(missing)
    if (needsAck && !acknowledged) {
      setFormError('同一人物の疑いの印がある患者です。この患者で受け付けるか、相手の患者を開くかを選んでください。')
      ackRef.current?.focus()
      return
    }
    if (missing.departmentId) return firstRef.current?.focus()
    if (missing.attendingPhysician) return physicianRef.current?.focus()
    if (missing.visitKind || visitKind === '') return visitRef.current?.focus()
    let sameDayReason: string | undefined
    if (sameDayActive) {
      const t = reason.trim()
      if (t === '' || t.length > REASON_MAX) return reasonRef.current?.focus()
      sameDayReason = t
    }
    // 409 の後の送信は中身が変わる（理由を付ける、または診療科を変える）ので、
    // 新しい requestId で送る（7.1 の request-id-reused を避ける）。
    if (sameDay !== null) requestId.current = crypto.randomUUID()
    void send({
      requestId: requestId.current,
      patientId: target.patientId,
      departmentId,
      attendingPhysician: physician,
      visitKind,
      ...(sameDayReason !== undefined ? { sameDayReason } : {}),
      identityLinkAcknowledged: needsAck && acknowledged,
      ...(appointment !== null ? { appointmentId: appointment.appointmentId, revertNoShow: revert } : {}),
    })
  }

  const sendWithout = () => {
    requestId.current = crypto.randomUUID()
    setWithoutAppointment(true)
    setAppointmentProblem(null)
  }

  const onEnter = (e: KeyboardEvent) => {
    // 知らせの上の Enter では送らない（読む前の押しの後、フォーカスは知らせにある）
    if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement) && noticeRef.current?.contains(e.target as Node) !== true) {
      e.preventDefault()
      submit(0)
    }
  }

  const titleId = useId()
  const reasonTrimmed = reason.trim()
  const ackMissing = needsAck && !acknowledged
  const fromBooking = appointment !== null && physician !== '' && physician === prefilledValues.physician
  const chosenUserId = options === null ? null : namesakeUserId(options.physicians, physician)

  // 選択肢を読み終えるまでは段（region）を出さない（読み込み中の段で、対象の患者と結び付ける予約だけが先に出て、欄のない段を操作させないため）。
  if (options === null && optionsError === null) return <p role="status">受付の選択肢を読み込んでいます…</p>

  return (
    <section aria-labelledby={titleId} className={styles.panel} onKeyDown={locked ? undefined : onEnter}>
      <h3 id={titleId} ref={titleRef} tabIndex={-1} className={styles.title}>
        {appointment !== null ? '受付を作る（予約から）' : '受付を作る'}　対象：患者ID <PatientNumber value={target.patientNumber} />　{target.name}（{target.nameKana}）
        {formatBirth(target.birthDate, target.age)}
        {target.sex !== undefined ? `　${sexLabels[target.sex]}` : ''}
      </h3>
      {appointmentContext && <p className={styles.text}>本人の確かめ：来院した方の診察券の患者ID、または氏名と生年月日を、上の対象の患者と照らしてください。</p>}
      {needsBirth && (
        <BirthCheck
          label="来院した方の生年月日"
          lead="来院した方に生年月日を言ってもらうか、保険証で確かめて入れてください。"
          mismatchText={`対象の患者の生年月日（${formatDate(target.birthDate)}）と合いません。予約の患者が来院した方と違うかもしれません。受け付けずに、予約の患者を確かめてください。`}
          remedy="予約の患者が誤っていたときは、予約を「登録の誤り」で取り消し、正しい患者を開いて予約なしで受け付けます。"
          birthDate={target.birthDate}
          value={birth}
          onChange={setBirth}
          disabled={locked}
          inputRef={birthRef}
        />
      )}
      {todaysLoading && <p role="status">予約を読み込んでいます…</p>}
      {todays === 'failed' && fromAppointment === null && (
        <Notice kind="warning">この患者の本日の予約を読み込めませんでした。予約のある患者は、予約一覧から受け付けてください。</Notice>
      )}
      {choices.length > 0 && !withoutAppointment && (
        <Choices legend="この患者には本日の予約があります。どれで受け付けますか*" column>
          {choices.map((c, i) => (
            <Choice key={c.appointmentId}>
              <input
                ref={i === 0 ? choiceRef : undefined}
                type="radio"
                name="accept-appointment"
                checked={choice === c.appointmentId}
                disabled={locked}
                onChange={() => {
                  setChoice(c.appointmentId)
                  setNoShowNow(false)
                }}
              />
              {`${timeRange(c)} ${c.department.name}${c.attendingPhysician === null ? '' : ` 担当 ${c.attendingPhysician.displayName ?? ''}`} ${kindLabels[c.kind]}${c.status === 'noshow' ? '（来院せず）' : ''} の予約で受け付ける`}
            </Choice>
          ))}
          <Choice>
            <input type="radio" name="accept-appointment" checked={choice === 'none'} disabled={locked} onChange={() => setChoice('none')} />
            予約なしで受け付ける
          </Choice>
        </Choices>
      )}
      {appointment !== null && (
        <div>
          <p className={styles.text}>
            <strong>結び付ける予約：{appointmentText(appointment, today)}</strong>
            {appointment.hasMemo ? '（予約のメモあり）' : ''}
          </p>
          {others.length > 0 && (
            <p className={styles.text}>
              この患者の本日のほかの予約：
              {others.map((o) => `${timeRange(o)} ${kindLabels[o.kind]}（${o.status === 'noshow' ? '来院せず' : o.status === 'arrived' ? '来院' : '予約済み'}）`).join('、')}
            </p>
          )}
          {revert && <Notice kind="warning">この予約は「来院せず」になっています。受け付けると、来院せずを戻してから受け付けます（戻したことは予約の履歴に残ります）。</Notice>}
        </div>
      )}
      {optionsError !== null && <Notice kind="error">{optionsError}</Notice>}
      {empty && <Notice kind="error">受付に使う診療科（または担当医の候補）が登録されていません。管理者に知らせてください。</Notice>}
      {options !== null && (
        <>
          {needsAck && (
            <Choices legend="同一人物の疑いの印があります">
              <Choice>
                <input ref={ackRef} type="checkbox" checked={acknowledged} disabled={locked} onChange={(e) => setAcknowledged(e.target.checked)} />
                この患者（患者ID {formatPatientNumber(target.patientNumber)}）で受け付ける
              </Choice>
              {links.map((l) => {
                const name = 'name' in l ? (l.name as string | null) : null
                return (
                  <Button key={l.patientId} disabled={phase === 'sending'} onClick={() => onOpenOther(l.patientId, `患者ID ${formatPatientNumber(l.patientNumber)}`, name)}>
                    相手の患者（患者ID {formatPatientNumber(l.patientNumber)}）を開く
                  </Button>
                )
              })}
            </Choices>
          )}
          <div className={styles.fields}>
            <Choices legend="診療科*" error={errors.departmentId} hint={appointment !== null && departmentId !== '' && departmentId === prefilledValues.departmentId ? '（予約の値）' : undefined}>
              {options.departments.map((d, i) => (
                <Choice key={d.id}>
                  <input ref={i === 0 ? firstRef : undefined} type="radio" name="accept-department" value={d.id} checked={departmentId === d.id} disabled={locked} onChange={() => setDepartmentId(d.id)} />
                  {d.name}
                </Choice>
              ))}
            </Choices>
            <SelectField
              label="担当医*"
              ref={physicianRef}
              value={physician}
              disabled={locked}
              error={errors.attendingPhysician}
              className={styles.physician}
              hint={
                fromBooking || chosenUserId !== null ? (
                  <>
                    {fromBooking && '（予約の値）'}
                    {chosenUserId !== null && <ChosenUserId userId={chosenUserId} />}
                  </>
                ) : undefined
              }
              onChange={(e) => setPhysician(e.target.value)}
            >
              <option value="">選んでください</option>
              {options.physicians.map((s) => (
                <option key={s.staffId} value={s.staffId}>
                  {physicianLabel(options.physicians, s)}
                </option>
              ))}
            </SelectField>
            <Choices legend="来院の種類*" error={errors.visitKind}>
              {(['first', 'return'] as const).map((k, i) => (
                <Choice key={k}>
                  <input ref={i === 0 ? visitRef : undefined} type="radio" name="accept-visit-kind" value={k} checked={visitKind === k} disabled={locked} onChange={() => setVisitKind(k)} />
                  {visitKindLabels[k]}
                </Choice>
              ))}
            </Choices>
          </div>
          {shown !== null && (
            <div ref={noticeRef} tabIndex={-1} className={styles.today}>
              {checking && (
                <p role="status" className={styles.text}>
                  本日の受付を確かめています…
                </p>
              )}
              {existing.length > 0 && (
                <Notice kind="warning">
                  <p className={styles.text}>この患者には、本日の受付が{existing.length}件あります。</p>
                  <ul className={styles.todayList}>
                    {existing.map((e) => (
                      <li key={e.encounterId}>
                        ・{formatTime(e.acceptedAt)} 受付　{e.department.name}　担当 {physicianName(e)}　{statusLabels[e.status]}
                      </li>
                    ))}
                  </ul>
                  {!locked && <p className={styles.text}>受け付けると別の受付がもう1つでき、予診・記録・会計が分かれます。続きの診療なら［やめる］を押し、上の受付を開いてください。</p>}
                </Notice>
              )}
              {shown.kind === 'failed' && (
                <Notice kind="warning">
                  <p className={styles.text}>{readFailedText({ next: locked ? 'none' : 'accept' })}</p>
                  {!locked && <Button onClick={reread}>読み直す</Button>}
                </Notice>
              )}
            </div>
          )}
          {sameDay !== null && sameDayActive && (
            <Notice kind="warning">
              <p className={styles.text}>
                この患者には、本日すでに同じ診療科（{options.departments.find((d) => d.id === sameDay.departmentId)?.name ?? '選んだ診療科'}）の受付があります
                {sameDay.acceptedAt !== null ? `（${formatTime(sameDay.acceptedAt)} 受付）` : ''}。
              </p>
              <TextField
                label={`二つ目の受付を作るときは、理由を入れてください（${REASON_MAX}文字まで）`}
                fill
                className={styles.reason}
                ref={reasonRef}
                value={reason}
                disabled={locked}
                error={errors.sameDayReason}
                hint={
                  reasonTrimmed === ''
                    ? '理由を入れると［理由を付けて受付する］を押せます'
                    : reasonTrimmed.length > REASON_MAX
                      ? `理由は${REASON_MAX}文字以内で入れてください（いま ${reasonTrimmed.length}文字）`
                      : `${reasonTrimmed.length}／${REASON_MAX}文字`
                }
                onChange={(e) => setReason(e.target.value)}
              />
            </Notice>
          )}
          {appointmentProblem !== null && (
            <Notice kind="error">
              {appointmentProblem.text}{' '}
              {appointmentProblem.next === 'without' && <Button onClick={sendWithout}>予約なしで受け付ける</Button>}
              {appointmentProblem.next === 'show' && onShowEncounter !== undefined && <Button onClick={() => onShowEncounter(appointmentProblem.encounterId ?? null)}>受付一覧で見る</Button>}
            </Notice>
          )}
          {formError !== null && <Notice kind="error">{formError}</Notice>}
          {phase === 'unknown' && (
            <Notice kind="warning">
              受付できたかどうか確かめられませんでした。［受付されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には受け付けません）。
            </Notice>
          )}
          <div className={styles.actions}>
            <Button
              onClick={(e) => {
                if (cancelPress.takes(e.detail)) onCancel()
              }}
              disabled={phase !== 'input'}
            >
              やめる
            </Button>
            <span className={styles.spacer} />
            {todaysLoading && <span className={styles.hint}>予約を読み込み終わると押せます</span>}
            {checking && <span className={styles.hint}>本日の受付を確かめ終わると押せます</span>}
            {ackMissing && <span className={styles.hint}>先に、この患者で受け付けるかを選んでください</span>}
            {needsChoice && <span className={styles.hint}>先に、どの予約で受け付けるかを選んでください</span>}
            {!birthOk && <span className={styles.hint}>来院した方の生年月日が対象の患者と合うと押せます</span>}
            {phase === 'unknown' ? (
              <Button variant="primary" onClick={() => lastBody.current !== null && void send(lastBody.current)}>
                受付されたか確かめる
              </Button>
            ) : (
              <Button
                variant={checking || hasNotice ? 'normal' : 'primary'}
                busy={phase === 'sending'}
                busyText="受け付けています…"
                disabled={empty || ackMissing || needsChoice || !birthOk || todaysLoading || checking || (sameDayActive && (reasonTrimmed === '' || reasonTrimmed.length > REASON_MAX))}
                onClick={(e) => submit(e.detail)}
              >
                {sameDayActive ? '理由を付けて受付する' : revert ? '来院せずを戻して受け付ける' : appointmentContext ? '受け付ける' : '受付する'}
              </Button>
            )}
          </div>
        </>
      )}
    </section>
  )
}
