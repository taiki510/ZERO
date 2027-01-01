// 画面AP2：患者の予約（画面Cの「予約」の札）と、画面AP3：予約を作る（docs/specs/appointments.md 13.5）。
// 開いている患者に結び付く。別の患者を開いたら、この節と段は作り直され（画面Cの key に開いた回の印を入れる）、入力も予約も引き継がない（13.2）。
// 予約は患者を開いてからだけ作る。同じ読みの患者・同一人物の疑いの印がある患者では、聞いた生年月日を照らすまで予約できない（HZ-205）。
// 受け付ける操作はここに置かない（「本日」の札だけに置く。patients/TodayCard.tsx。#820 の画面の設計3節）。
// 作った後の残る知らせの識別情報と印は、201 の応答（サーバーが予約した患者）の値で出す（HZ-205）。
import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react'
import { useHasPermission } from '../auth/permissions'
import { NetworkError, type IdentityRow, type PatientDetail } from '../patients/api'
import { Choice, Choices } from '../patients/Choices'
import { rowMarks, useFailureText } from '../patients/env'
import { takesPress } from '../patients/pressGuard'
import { formatBirth, formatDate, formatPatientNumber, sexLabels } from '../patients/format'
import { Button, Notice, Panel, PatientNumber, SelectField, Table, TextField, type Column } from '../ui'
import { fetchOptions, type ReceptionOptions } from '../reception/api'
import { formatServiceDate } from '../reception/format'
import { GuideAndBooked, GuideSourceFrame } from '../nextVisit/GuideSourceParts'
import { setGuideOf, useGuideSource, type GuideSource } from '../nextVisit/useGuideSource'
import { createAppointment, type AppointmentKind, type AppointmentRow, type CreateAppointmentBody } from './api'
import { CancelAppointmentDialog, NoShowDialog, RevertNoShowDialog, type DialogOutcome, type DialogTarget, type LateFailure } from './AppointmentDialogs'
import { actionsOf } from './patientActions'
import { StatusCell } from './StatusCell'
import { APPOINTMENT_PERM } from './permissions'
import { BirthCheck } from './BirthCheck'
import { checkBirth, kindLabels, parseDateInput, parseTimeInput, physicianText, statusCell, timeRange } from './format'
import styles from './PatientAppointments.module.css'

/** 画面Cが読んだ、この患者の予約（読み込み中・失敗を含む）。 */
export type PatientAppointmentsState = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; serverToday: string; items: readonly AppointmentRow[] }

type SectionProps = {
  detail: PatientDetail
  state: PatientAppointmentsState
  reload: () => void
  /** ［患者を探し直す］（F2 と同じ。入力は引き継がない）。 */
  onSearch: () => void
  /** 予約を作る段を開いているか（開いている間は、主な操作を［予約する］だけにする。VD-2-1）。 */
  onCreatingChange?: (creating: boolean) => void
  /** 予約を作る段に、職員が入れた入力があるか（UI-3-8・13.2。画面Cが別の患者を開く前の知らせに使う）。 */
  onCreateDirtyChange: (dirty: boolean) => void
  /** 受付一覧・「次回の目安・予約なし」の一覧の［次の予約を取る］で開いた回の、もとの受付（next-visit-guide.md 14.5）。段を開いた状態で出す。 */
  guideSource?: GuideSource | null
  /** 目安から開いた段を閉じた（やめた・予約した）。枠が、もとの受付を忘れる。 */
  onGuideSourceClosed?: () => void
  /** 今は記録・変更させない理由（登録の重複の候補を照らし合わせている間。#1499・HZ-005）。予約の操作と操作の注を出さず、書ける職員に理由を出す。患者の開き直しも頼まない（開き直すと、照らし合わせを終えないまま書ける。#1510）。 */
  blockedReason?: string
}

type Created = { text: string; patient: IdentityRow; mismatch: boolean; booked: { serviceDate: string; startTime: string; kind: AppointmentKind } }

export function PatientAppointmentsSection({ detail, state, reload, onSearch, onCreateDirtyChange, onCreatingChange, guideSource = null, onGuideSourceClosed, blockedReason }: SectionProps) {
  const canManageAll = useHasPermission(APPOINTMENT_PERM.manage)
  const canManageNutrition = useHasPermission(APPOINTMENT_PERM.nutritionManage)
  const canManage = canManageAll || canManageNutrition
  const canWrite = canManage && blockedReason === undefined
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
  /** 窓を閉じた後に分かった失敗・結果の分からない操作。次の操作まで消さない。別の窓の完了の知らせで上書きもしない。 */
  const [failures, setFailures] = useState<readonly LateFailure[]>([])
  const createdRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  /** 窓を閉じた・読み直した後に、フォーカスを拾うか（押したボタンが、読み直した結果でなくなることがある。UI-7-6）。 */
  const recover = useRef({ closed: false, reread: false })

  useEffect(() => {
    onCreatingChange?.(creating)
  }, [creating, onCreatingChange])

  useEffect(() => {
    if (created !== null) createdRef.current?.focus()
  }, [created])

  // body に落ちたときだけ、札の見出しへ移す（ほかの所へ移っていれば奪わない）。窓の後片付け（開く前の場所へ戻す）の後に見るため、useEffect に置く。
  // 閉じた直後と、読み直しが届いた後（閉じた直後にはあったボタンが、その結果でなくなる）の、それぞれで1回ずつ見る。
  const rescueFocus = () => {
    if (document.activeElement === null || document.activeElement === document.body) headingRef.current?.focus()
  }
  useEffect(() => {
    if (!recover.current.closed || dialog !== null) return
    recover.current.closed = false
    rescueFocus()
  }, [dialog])
  useEffect(() => {
    if (!recover.current.reread) return
    recover.current.reread = false
    rescueFocus()
  }, [state])

  // 失敗の知らせは札の先頭に出るが、予約の多い患者では、押したボタン（表の下）から見えない。知らせが足されたら、見える所まで送る（UI-6-9）。
  // フォーカスは動かさない。窓が開いている間は、閉じるまで待つ。ほかの札や入力の欄へ移っていれば、書いている所・読んでいる所を動かさないため送らない。
  // 窓の後片付け（開く前の場所へフォーカスを戻し、そこまで送る）の後に見るため、useEffect に置く。
  const failuresRef = useRef<HTMLDivElement>(null)
  const shownFailures = useRef(0)
  useEffect(() => {
    // 次の操作で消した分は、窓が開いている間でも数え直す（数え直さないと、次の失敗を「足された」と見ない）
    shownFailures.current = Math.min(shownFailures.current, failures.length)
    if (dialog !== null || failures.length === shownFailures.current) return
    shownFailures.current = failures.length
    const at = document.activeElement
    const lost = at === null || at === document.body
    const inCard = headingRef.current?.closest('section')?.contains(at) === true
    if (lost || (inCard && at?.matches('input, select, textarea') !== true)) failuresRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [failures, dialog])

  const today = state.kind === 'ok' ? state.serverToday : null
  const items =state.kind === 'ok' ? state.items : []
  const upcoming = today === null ? [] : items.filter((r) => r.serviceDate >= today)
  const past = today === null ? [] : [...items.filter((r) => r.serviceDate < today)].reverse()
  const selected = items.find((r) => r.appointmentId === selectedId) ?? null
  const band = selected === null || today === null ? null : actionsOf(selected, today, false)

  const clearNotices = () => {
    setDone(null)
    setFailures([])
  }

  const run = (kind: 'noshow' | 'cancel' | 'revert', row: AppointmentRow) => {
    clearNotices()
    if (today === null) return
    setDialog({ kind, target: { row, patient: detail, today } })
  }

  const reread = () => {
    recover.current.reread = true
    reload()
  }

  /** from の窓だけを閉じる（送信中に閉じて別の予約の窓を開いていたら、遅れて届いた応答でその窓を閉じない）。 */
  const close = (from: typeof dialog, outcome: DialogOutcome) => {
    recover.current.closed = true
    setDialog((now) => (now === from ? null : now))
    if (outcome.kind === 'done') setDone(outcome.text)
    if (outcome.kind === 'unknown') setFailures((now) => [...now, { kind: 'unknown', text: outcome.text }])
    if (outcome.kind !== 'closed') reread()
  }

  /** 窓を閉じた後に届いた失敗。別の患者を開いた後は、この札が作り直されているので出ない（UI-6-12）。 */
  const lateFailure = (failure: LateFailure) => {
    setFailures((now) => [...now, failure])
    if (failure.kind === 'unknown') reread()
  }

  const columns: Column<AppointmentRow>[] = [
    {
      key: 'when',
      header: '日時',
      noWrap: true,
      cell: (r) => (
        <>
          <span className={styles.line}>{formatServiceDate(r.serviceDate)}</span>
          <span className={styles.line}>{timeRange(r)}</span>
        </>
      ),
    },
    {
      key: 'where',
      header: '診療科・担当医',
      cell: (r) => (
        <>
          <span className={styles.line}>{r.department.name}</span>
          <span className={styles.line}>{physicianText(r)}</span>
        </>
      ),
    },
    { key: 'kind', header: '種類', noWrap: true, cell: (r) => kindLabels[r.kind] },
    {
      key: 'status',
      header: '状態',
      cell: (r) => (
        <>
          <StatusCell row={r} />
          {r.hasMemo && <span className={styles.line}>メモあり</span>}
        </>
      ),
    },
  ]
  const table = (rows: readonly AppointmentRow[], caption: string) => (
    <div className={styles.table}>
      <Table
        caption={caption}
        captionHidden
        columns={columns}
        rows={rows}
        rowKey={(r) => r.appointmentId}
        rowLabel={(r) => `${formatServiceDate(r.serviceDate)} ${timeRange(r)}  ${r.department.name}  ${kindLabels[r.kind]}  ${statusCell(r).text}`}
        emptyText=""
        selectedKey={selectedId}
        isVoided={(r) => r.status === 'cancelled' && !r.encounterMismatch}
        onSelect={(r) => setSelectedId(r.appointmentId)}
        onRowFocus={(r) => setSelectedId(r.appointmentId)}
      />
    </div>
  )

  return (
    <Panel
      title="予約"
      headingRef={headingRef}
      actions={
        canWrite && !creating ? (
          <Button
            onClick={() => {
              clearNotices()
              setCreated(null)
              setCreating(true)
            }}
          >
            予約を作る
          </Button>
        ) : undefined
      }
    >
      {blockedReason !== undefined && canManage && <p className={styles.text}>{blockedReason}</p>}
      {failures.length > 0 && (
        <div ref={failuresRef} className={styles.failures}>
          {failures.map((f, i) => (
            <Notice key={i} kind={f.kind === 'denied' ? 'error' : 'warning'}>
              {f.text}
            </Notice>
          ))}
        </div>
      )}
      {created !== null && (
        <div ref={createdRef} tabIndex={-1} className={styles.focusable}>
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
      {state.kind === 'failed' && <Notice kind="error">この患者の予約を読み込めませんでした。{blockedReason === undefined && '時間をおいて、患者を開き直してください。'}</Notice>}
      {state.kind === 'ok' && (
        <>
          <h3 className={styles.subtitle}>これからの予約</h3>
          {upcoming.length === 0 ? <p className={styles.text}>これからの予約はありません。</p> : table(upcoming, 'これからの予約（日時の早い順）')}
          <h3 className={styles.subtitle}>過去の予約（90日）</h3>
          {past.length === 0 ? <p className={styles.text}>過去90日の予約はありません。</p> : table(past, '過去90日の予約（新しい順）')}
        </>
      )}
      {selected !== null && band !== null && (
        <div aria-label="選んだ予約の操作" role="group" className={styles.band}>
          <p className={styles.bandIdentity}>
            選んだ行：{formatServiceDate(selected.serviceDate)} {timeRange(selected)}　{selected.department.name}　{kindLabels[selected.kind]}　{statusCell(selected).text}
          </p>
          {/* 注は「来院せずにしてから…」のように操作を頼むので、操作を止めている間は出さない */}
          {band.note !== null && blockedReason === undefined && <p className={styles.bandNote}>{band.note}</p>}
          {canWrite && (
            <div className={styles.actions}>
              {band.left.map((a) =>
                a === 'accept' ? null : (
                  <Button key={a} onClick={() => run(a, selected)}>
                    {a === 'noshow' ? '来院せずにする' : '来院せずを戻す'}
                  </Button>
                ),
              )}
              <span className={styles.spacer} />
              {band.right.length > 0 && (
                <Button variant="heavy" onClick={() => run('cancel', selected)}>
                  予約を取り消す
                </Button>
              )}
            </div>
          )}
        </div>
      )}
      {dialog?.kind === 'noshow' && <NoShowDialog target={dialog.target} onClose={(o) => close(dialog, o)} onStale={reread} onLateFailure={lateFailure} />}
      {dialog?.kind === 'revert' && <RevertNoShowDialog target={dialog.target} onClose={(o) => close(dialog, o)} onStale={reread} onLateFailure={lateFailure} />}
      {dialog?.kind === 'cancel' && (
        <CancelAppointmentDialog
          target={dialog.target}
          onClose={(o) => close(dialog, o)}
          onStale={reread}
          onLateFailure={lateFailure}
          onSwitchToNoShow={() => setDialog({ kind: 'noshow', target: dialog.target })}
        />
      )}
    </Panel>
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
  /** 409 same-day-appointment-exists の知らせと、それがどの日のものか（日が変わったら消す。前の日の確かめで、別の日の2件目を入れない。HZ-205）。 */
  const [sameDay, setSameDay] = useState<{ serviceDate: string; text: string } | null>(null)
  const [phase, setPhase] = useState<Phase>('input')
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const requestId = useRef(crypto.randomUUID())
  const lastBody = useRef<CreateAppointmentBody | null>(null)
  const heardRef = useRef<HTMLInputElement>(null)
  const sameDayRef = useRef<HTMLDivElement>(null)
  /** 知らせから操作の列までの区画（知らせを出したとき、両方が見える所まで送る）。 */
  const sendAreaRef = useRef<HTMLDivElement>(null)
  /** ［予約する］が［それでも予約する］に替わった時刻（受けなかった押しがあれば、最後のその押し）。 */
  const replacedAt = useRef<number | null>(null)
  const dateRef = useRef<HTMLInputElement>(null)
  const startRef = useRef<HTMLInputElement>(null)
  const durationRef = useRef<HTMLInputElement>(null)
  const deptRef = useRef<HTMLInputElement>(null)
  const kindRef = useRef<HTMLInputElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const panelRef = useRef<HTMLElement>(null)
  /** ポインタを押している間（その間に送ると、押した物が指の下から動いて、押しが失われる）。 */
  const pointerDown = useRef(false)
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
  /**
   * 下に留めた操作の行に、欄とその下の文（誤り・補足）が隠れない所まで送る（UI-7-3・UI-6-4。#1600）。
   * 行は知らせの分だけ伸びるので、送るたびに実際の高さを測る。
   */
  const reveal = (el: Element | null) => {
    const row = sendAreaRef.current
    if (row === null || !(el instanceof HTMLElement) || row.contains(el) || panelRef.current?.contains(el) !== true) return
    const own = el.getBoundingClientRect().bottom
    const texts = (el.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id))
    const bottom = Math.max(own, ...[el.closest('fieldset'), ...texts].map((part) => part?.getBoundingClientRect().bottom ?? own))
    el.style.scrollMarginBlockEnd = `${row.offsetHeight + bottom - own}px`
    el.scrollIntoView?.({ block: 'nearest' })
  }
  // 目安から開いたときは、画面を開いた直後のフォーカス（画面の見出し）から、選択肢が出たところで段の最初の欄へ移し、段の見出しから見せる。
  const ready = source !== null && options !== null
  useEffect(() => {
    if (!ready) return
    const first = needsBirth ? heardRef.current : dateRef.current
    first?.focus({ preventScroll: true })
    titleRef.current?.scrollIntoView?.({ block: 'start' })
    // 見出しから見せると欄が下に留めた操作の行に隠れる大きさでは、欄が見える所まで送る。
    reveal(first)
  }, [ready, needsBirth])

  // 欄の下の文や知らせが出て、欄の位置や行の高さが変わったとき。
  const mismatch = needsBirth && checkBirth(heard, detail.birthDate) === 'mismatch'
  useLayoutEffect(() => {
    reveal(document.activeElement)
  }, [mismatch, errors, formError, phase, sameDay, options])
  // 開いた直後の送りより後にも、目安の枠や患者の画面のほかの区画の中身が届いて伸び、欄が下へ押される。
  // 職員が何か操作するまでの間は、周りの高さが変わるたびに送り直す。欄を移っていれば送らない。
  const shown = options !== null
  useEffect(() => {
    const panel = panelRef.current
    if (!shown || panel === null || typeof ResizeObserver === 'undefined') return
    const first = needsBirth ? heardRef.current : dateRef.current
    const observer = new ResizeObserver(() => {
      if (document.activeElement === first) reveal(first)
    })
    for (let node: Element = panel; node.parentElement !== null; node = node.parentElement) {
      for (const child of node.parentElement.children) observer.observe(child)
    }
    const events = ['keydown', 'pointerdown', 'wheel'] as const
    const stop = () => {
      observer.disconnect()
      for (const type of events) window.removeEventListener(type, stop, true)
    }
    for (const type of events) window.addEventListener(type, stop, true)
    return stop
  }, [shown, needsBirth])

  const empty = options !== null && options.departments.length === 0

  // 409 で［予約する］が［それでも予約する］に入れ替わると、フォーカスが失われる。知らせに移して、読んでから選べるようにする（UI-7-6 の考え）。
  // 描き直しと同じ番で移す（後の番に回すと、間に入った続けての Enter が、替わったボタンを押す。#1273）。
  // 知らせの上端から操作の列までが入る位置へ送る（［それでも予約する］が画面の下の外に出ない。入りきらなければ知らせの先頭を優先する）。
  useLayoutEffect(() => {
    if (sameDay === null) return
    replacedAt.current = performance.now()
    sameDayRef.current?.focus({ preventScroll: true })
    sendAreaRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [sameDay])

  /** 予約の日を変える（［○○を入れる］を含む）。同じ日の予約の知らせは、その日のものだけを残す。 */
  const changeDate = (value: string) => {
    setDate(value)
    if (sameDay !== null && parseDateInput(value) !== sameDay.serviceDate) setSameDay(null)
  }

  /**
   * ［それでも予約する］。同じ場所の［予約する］を続けて押した2回目では、知らせを読む前に2件目の予約が入るので受けない（#1273）。
   * 受けなかったら、フォーカスを知らせへ戻す（押したボタンに残すと、続く Enter・Space で2件目が入る。#820）。
   */
  const pressAgain = (clicks: number) => {
    if (takesPress(replacedAt, clicks)) submit(true)
    else sameDayRef.current?.focus()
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
        setSameDay({
          serviceDate: body.serviceDate,
          text: `この患者には、${formatServiceDate(body.serviceDate)}にすでに予約があります${what === '' ? '' : `：${what}`}。もう1件入れるときは［それでも予約する］を押してください。`,
        })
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

  const titleId = useId()

  return (
    <section
      ref={panelRef}
      aria-labelledby={titleId}
      className={styles.create}
      onKeyDown={locked ? undefined : onEnter}
      onKeyDownCapture={() => {
        pointerDown.current = false
      }}
      onPointerDownCapture={() => {
        pointerDown.current = true
      }}
      onPointerUpCapture={() => {
        pointerDown.current = false
      }}
      onPointerCancelCapture={() => {
        pointerDown.current = false
      }}
      onFocus={(e) => {
        if (!pointerDown.current) reveal(e.target)
      }}
    >
      <h3 id={titleId} ref={titleRef} className={styles.createTitle}>
        予約を作る　対象：患者ID <PatientNumber value={detail.patientNumber} />　{detail.name}（{detail.nameKana}）{formatBirth(detail.birthDate, detail.age)}　{sexLabels[detail.sex]}
      </h3>
      {source !== null && <GuideSourceFrame source={source} reads={reads} />}
      {needsBirth && (
        <BirthCheck
          label="聞いた生年月日"
          lead="電話のときは、相手に生年月日を言ってもらい、入れてください。"
          mismatchText={`開いている患者の生年月日（${formatDate(detail.birthDate)}）と合いません。別の患者かもしれません。`}
          mismatchAction={<Button onClick={onSearch}>患者を探し直す</Button>}
          birthDate={detail.birthDate}
          value={heard}
          onChange={setHeard}
          disabled={locked}
          inputRef={heardRef}
        />
      )}
      {needsAck && (
        <Choices legend="同一人物の疑いの印があります">
          <Choice>
            <input type="checkbox" checked={acknowledged} disabled={locked} onChange={(e) => setAcknowledged(e.target.checked)} />
            この患者（患者ID {formatPatientNumber(detail.patientNumber)}）で予約する
          </Choice>
        </Choices>
      )}
      {options === null && optionsError === null && <p role="status">予約の選択肢を読み込んでいます…</p>}
      {optionsError !== null && <Notice kind="error">{optionsError}</Notice>}
      {empty && <Notice kind="error">予約に使う診療科（または担当医の候補）が登録されていません。管理者に知らせてください。</Notice>}
      {options !== null && (
        <>
          <div className={styles.fields}>
            <div className={styles.dateField}>
              <TextField label="予約の日*" hint={parsedDate !== null ? `→ ${formatServiceDate(parsedDate)}` : '例：2026/12/06'} error={errors.serviceDate} ref={dateRef} value={date} disabled={locked} inputMode="numeric" size={12} onChange={(e) => changeDate(e.target.value)} />
              {/* 目安の日は候補として出すだけで、初めから入れない（14.5）。過ぎた日は予約できないので、候補に出さない */}
              {guide !== null && today !== null && guide.targetDate >= today && (
                <div className={styles.guide}>
                  <Button
                    disabled={locked}
                    onClick={() => {
                      changeDate(formatDate(guide.targetDate))
                      setErrors((prev) => ({ ...prev, serviceDate: undefined }))
                      startRef.current?.focus()
                    }}
                  >
                    {formatServiceDate(guide.targetDate)}を入れる
                  </Button>
                  <span className={styles.hint}>次回の目安の日</span>
                </div>
              )}
              {guide !== null && today !== null && guide.targetDate < today && <span className={styles.hint}>次回の目安の日（{formatServiceDate(guide.targetDate)}）は過ぎています</span>}
            </div>
            <TextField label="開始*" hint="例：10:00" error={errors.startTime} ref={startRef} value={start} disabled={locked} size={8} onChange={(e) => setStart(e.target.value)} />
            <TextField label="長さ*（分）" hint="5〜480（分）" error={errors.durationMinutes} ref={durationRef} value={duration} disabled={locked} inputMode="numeric" size={6} onChange={(e) => setDuration(e.target.value)} />
          </div>
          <Choices legend="診療科*" error={errors.departmentId}>
            {options.departments.map((d, i) => (
              <Choice key={d.id}>
                <input ref={i === 0 ? deptRef : undefined} type="radio" name="appt-department" checked={departmentId === d.id} disabled={locked} onChange={() => setDepartmentId(d.id)} />
                {d.name}
              </Choice>
            ))}
          </Choices>
          <SelectField
            label="担当医"
            hint={prefilled !== null && (prefilled.departmentId !== '' || prefilled.physician !== '') ? '診療科と担当医は、もとの受付から' : undefined}
            value={physician}
            disabled={locked}
            onChange={(e) => setPhysician(e.target.value)}
          >
            <option value="">指定なし</option>
            {options.physicians.map((s) => (
              <option key={s.staffId} value={s.staffId}>
                {s.displayName ?? '（名前のない職員）'}
              </option>
            ))}
          </SelectField>
          <Choices legend="種類*" error={errors.kind}>
            {kinds
              .filter((k) => !nutritionOnly || k === 'nutrition_guidance')
              .map((k, i) => (
                <Choice key={k}>
                  <input ref={i === 0 ? kindRef : undefined} type="radio" name="appt-kind" checked={kind === k} disabled={locked} onChange={() => setKind(k)} />
                  {kindLabels[k]}
                </Choice>
              ))}
          </Choices>
          <TextField label="メモ" fill className={styles.memo} hint={`（${MEMO_MAX}文字まで。患者に関わることを書く欄。ログには出ません）`} error={errors.memo} value={memo} disabled={locked} onChange={(e) => setMemo(e.target.value)} />
          <div ref={sendAreaRef} className={styles.sendArea} data-send-area>
            {sameDay !== null && (
              <div ref={sameDayRef} tabIndex={-1} className={styles.focusable}>
                <Notice kind="warning">{sameDay.text}</Notice>
              </div>
            )}
            {formError !== null && <Notice kind="error">{formError}</Notice>}
            {phase === 'unknown' && (
              <Notice kind="warning">予約できたかどうか確かめられませんでした。［予約されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には予約しません）。</Notice>
            )}
            <div className={styles.actions}>
              <Button onClick={onCancel} disabled={phase === 'sending'}>
                やめる
              </Button>
              <span className={styles.spacer} />
              {!birthOk && <span className={styles.hint}>聞いた生年月日が開いている患者と合うと押せます</span>}
              {phase === 'unknown' ? (
                <Button variant="primary" onClick={() => lastBody.current !== null && void send(lastBody.current)}>
                  予約されたか確かめる
                </Button>
              ) : sameDay !== null ? (
                <Button variant="primary" disabled={locked || !birthOk} onClick={(e) => pressAgain(e.detail)}>
                  それでも予約する
                </Button>
              ) : (
                <Button variant="primary" busy={phase === 'sending'} busyText="予約しています…" disabled={locked || empty || !birthOk} onClick={() => submit(false)}>
                  予約する
                </Button>
              )}
            </div>
          </div>
        </>
      )}
    </section>
  )
}
