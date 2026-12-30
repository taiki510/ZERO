// 画面AP1：予約一覧（docs/specs/appointments.md 13.3・13.4）。日ごとの一覧と、予約日を過ぎて未処理（overdue）の日をまたいだ一覧を切り替える。
// 行ごとにボタンを並べず、選んだ行の患者と予約を「選んだ行の操作の帯」に大きく出してから操作させる（隣の行を押す誤りを防ぐ。UI-2-6、HZ-201）。
// 選んだ行は予約IDで覚え、読み直した後に同じ予約がなければ選びを外す（添字で覚えると、並びが変わったときに別の予約の操作になる）。
// 画面の側から行を選ばない（#1409、HZ-015・HZ-001）：開いたとき・日付や担当医や表示を変えたときも、今の時刻に近い予約を選んでおかない。
// 来院せずにする・戻す・取り消すは、患者を開かずにダイアログで行う（受付の取消 画面R3 と同じ扱い。13.2）。予約から受付は、患者を開いてから画面Cの段で行う。
// 自動の反映はしない。出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
// 器は受付一覧と同じ一覧の型（#823 の画面の設計）：①見出しの行 ②日付と担当医の行 ③知らせ ④一覧（ここだけスクロール）⑤選んだ行の帯。
// 見出し・日付の欄・担当医・列は、いま出ている行を読んだときの条件（shown）から出す。頼んだ条件（request）から出すと、別の日の読み込みに失敗したとき、
// 前の日の行が、頼んだ日の見出しの下に残る（HZ-010・HZ-201）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, formatPatientNumber, sexLabels } from '../patients/format'
import { Button, ListArea, Notice, PatientNumber, Table, ZeroLook, type Column } from '../ui'
import { fetchOptions, type ReceptionOptions } from '../reception/api'
import { formatServiceDate, formatTime } from '../reception/format'
import { fetchAppointments, fetchOverdueAppointments, type AppointmentList, type AppointmentListRow, type AppointmentStatus } from './api'
import { CancelAppointmentDialog, NoShowDialog, RevertNoShowDialog, type DialogOutcome, type DialogTarget, type LateFailure } from './AppointmentDialogs'
import { APPOINTMENT_PERM } from './permissions'
import { StatusCell } from './StatusCell'
import { appointmentStatusLabels, appointmentText, addDays, kindLabels, parseDateInput, physicianText, statusCell, timeRange } from './format'
import styles from './AppointmentListScreen.module.css'

type Props = {
  /** 行の患者を開く（patients-ui.md 2.2 の口。開いた後は画面Cの予約の節）。 */
  onOpenPatient: (row: AppointmentListRow) => void
  /** ［患者を開いて受け付ける］［来院せずを戻して受け付ける］：患者を開いてから、画面Cで受付の段（予約から）を開く。 */
  onAccept: (row: AppointmentListRow, serverToday: string) => void
  /** ［受付一覧で見る］：受付一覧を開き、その受付の行を選ぶ。 */
  onShowEncounter: (encounterId: string | null) => void
}

/** 読み込みの状態。changing：一覧を選び直す読み込み（日付・担当医・表示の切り替え）だったか。 */
type Load = { kind: 'loading' } | { kind: 'ok' } | { kind: 'failed'; reason: 'forbidden' | 'date' | 'network' | 'server'; changing: boolean }
type Mode = { view: 'daily'; date: string | null; physician: string | null } | { view: 'overdue' }
/** 出ている一覧と、それを読んだときの条件。 */
type Shown = { list: AppointmentList; mode: Mode }
/**
 * 読み込みの求め。keep：選んでいた予約を選び直す（なければ選びを外す）。偽なら（一覧を選び直したとき）、どの行も選ばない。
 * focus：読んだ後に、選んだ行へフォーカスを移す（一覧を選び直したときは、一覧の区画へ）。origin：求めたときにフォーカスのあった要素（待つ間に職員が別の所へ移っていたら、フォーカスを奪わない）。
 * typed：求めたときの日付の欄の内容（待つ間に打ち直していたら、続きを打っている欄から奪わない。#1476、HZ-015）。
 * 画面を開いたときの読み込みでは origin・typed を持たず、いつも移す（日付の欄は、一覧を読めるまで出ない）。
 */
type Request = { n: number; mode: Mode; keep: boolean; focus: boolean; origin?: Element | null; typed?: string }
type DialogState = { kind: 'noshow' | 'cancel' | 'revert'; target: DialogTarget } | null

const statusOrder: readonly AppointmentStatus[] = ['booked', 'arrived', 'fulfilled', 'noshow', 'cancelled']

function rowIdentity(row: AppointmentListRow): string {
  return `患者ID ${formatPatientNumber(row.patientNumber)}  ${row.name}（${row.nameKana}）`
}

/** 13.4 の表：状態ごとに出す操作と、出さない理由の文。 */
type Action = 'accept' | 'revertAccept' | 'open' | 'noshow' | 'revert' | 'showEncounter' | 'cancel'

function actionsOf(row: AppointmentListRow, today: string, canAccept: boolean, canWrite: boolean): { left: Action[]; right: Action[]; note: string | null } {
  const isToday = row.serviceDate === today
  if (row.encounterMismatch) {
    return {
      left: ['open', ...(isToday ? (['showEncounter'] as const) : [])],
      right: [],
      note: isToday
        ? 'この予約の状態は、受付と食い違っています。受診したかどうかは受付（受付一覧）で確かめてください。この予約は画面からは直せません。管理者に知らせてください。'
        : 'この予約の状態は、受付と食い違っています。受診したかどうかは、この患者の受付と記録で確かめてください（受付一覧は本日の分だけです）。この予約は画面からは直せません。管理者に知らせてください。',
    }
  }
  const w = <T extends Action>(a: T[]) => (canWrite ? a : [])
  switch (row.status) {
    case 'booked':
      if (row.overdue || row.serviceDate < today) {
        return {
          left: [...w(['noshow']), 'open'],
          right: w(['cancel']),
          note: '予約の日が過ぎているため、この予約からは受け付けられません。来院したときは、来院せずにしてから予約なしで受け付けます。',
        }
      }
      if (isToday) return { left: [...(canAccept ? (['accept'] as const) : []), 'open', ...w(['noshow'])], right: w(['cancel']), note: null }
      return { left: ['open'], right: w(['cancel']), note: '予約の日の前は、来院せず・受付はできません' }
    case 'noshow':
      if (isToday) return { left: [...(canAccept ? (['revertAccept'] as const) : []), 'open', ...w(['revert'])], right: [], note: null }
      return { left: ['open', ...w(['revert'])], right: [], note: null }
    case 'arrived':
      return {
        left: ['open', ...(isToday ? (['showEncounter'] as const) : [])],
        right: [],
        note: '来院した予約は取り消せません。受付が誤りなら、受付一覧で受付を取り消すと予約は予約済みに戻ります。',
      }
    default:
      return { left: ['open'], right: [], note: null }
  }
}

const actionLabels: Record<Action, string> = {
  accept: '患者を開いて受け付ける',
  revertAccept: '来院せずを戻して受け付ける',
  open: '患者を開く',
  noshow: '来院せずにする',
  revert: '来院せずを戻す',
  showEncounter: '受付一覧で見る',
  cancel: '予約を取り消す',
}

/** 出ている一覧の名前（別の一覧の読み込みに失敗したときの知らせに使う）。 */
function listName({ list, mode }: Shown): string {
  return mode.view === 'overdue' ? '予約日を過ぎて未処理' : list.date === null ? '予約一覧' : formatServiceDate(list.date)
}

/** 読み込みの失敗の文。別の一覧を選んで失敗したときは、残っているのが前に読んだ一覧であることを、その名前で書く。 */
function failureMessage(load: Extract<Load, { kind: 'failed' }>, shown: Shown | null): string {
  if (load.reason === 'forbidden') return 'この画面を使う権限がありません。必要なら管理者に頼んでください。'
  if (load.reason === 'date') return '日付は 2026/12/06 か 20261206 の形で入れてください。'
  const how = load.reason === 'network' ? '通信を確かめて、' : '時間をおいて、'
  if (load.changing && shown !== null) return `予約一覧を読み込めませんでした。${how}もう一度選んでください。出ているのは、前に読んだ一覧（${listName(shown)}）です。`
  return `予約一覧を読み込めませんでした。${how}［一覧を読み直す］を押してください。`
}

export function AppointmentListScreen({ onOpenPatient, onAccept, onShowEncounter }: Props) {
  const fullView = useHasPermission(APPOINTMENT_PERM.view)
  const canManageAll = useHasPermission(APPOINTMENT_PERM.manage)
  const canManageNutrition = useHasPermission(APPOINTMENT_PERM.nutritionManage)
  const canWrite = canManageAll || canManageNutrition
  const canAccept = useHasPermission(APPOINTMENT_PERM.accept)
  const canOpen = useHasPermission(APPOINTMENT_PERM.read)
  const canReception = useHasPermission('appointment.manage.view')
  const env = useContext(PatientsEnvContext)
  const [shown, setShown] = useState<Shown | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [dialog, setDialog] = useState<DialogState>(null)
  const [done, setDone] = useState<string | null>(null)
  /** 窓を閉じた後に分かった失敗・結果の分からない操作（送った予約の患者つき）。次の操作まで消さない。別の窓の完了の知らせで上書きもしない。 */
  const [failures, setFailures] = useState<readonly LateFailure[]>([])
  const [dateInput, setDateInput] = useState('')
  const [dateError, setDateError] = useState<string | null>(null)
  const [options, setOptions] = useState<ReceptionOptions | null>(null)
  const [request, setRequest] = useState<Request>({ n: 0, mode: { view: 'daily', date: null, physician: null }, keep: false, focus: true })
  const [focusTarget, setFocusTarget] = useState<{ key: string; n: number } | null>(null)
  /** どの行も選んでいないときに、一覧の区画へフォーカスを移す求めの数（区画では Enter を押しても何も開かない）。 */
  const [areaFocus, setAreaFocus] = useState(0)
  /** フォーカスを求めた読み込みが終わった回（行へ移せず、押したボタンも消えていれば、見出しへ移す）。 */
  const [settled, setSettled] = useState(0)
  /** 状態の列が右の端に留まっているか（表が知らせる）。留まっていないとき、見出しの行に「右にあります」を出す。 */
  const [statusPinned, setStatusPinned] = useState(false)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const listRef = useRef<HTMLDivElement>(null)
  const bandRef = useRef<HTMLElement>(null)
  const focusCount = useRef(0)
  /** 今の値。遅れて届いた応答の続きは、送ったときの描画の値を持っているので、選び・窓・読み込みの状態はここから読む（HZ-010）。 */
  const latest = useRef<{ selectedId: string | null; shown: Shown | null; dialog: DialogState; loading: boolean; dateInput: string }>({ selectedId: null, shown: null, dialog: null, loading: true, dateInput: '' })
  useEffect(() => {
    latest.current = { selectedId, shown, dialog, loading: load.kind === 'loading', dateInput }
  }, [selectedId, shown, dialog, load, dateInput])

  const focusRow = useCallback((key: string) => setFocusTarget({ key, n: ++focusCount.current }), [])

  /**
   * 出ている一覧を読み直す（別の一覧の読み込みに失敗した後も、出ている方を読む）。選んでいた予約は選び直す。
   * 読み込みの途中なら、同じ求めをもう一度読む（窓の応答が遅れて届いたときに、職員が選び直した日付を取り消さない）。
   */
  const reload = useCallback((after?: { focus?: boolean }) => {
    const { shown: now, loading, dateInput: typed } = latest.current
    const focus = after?.focus ?? false
    const origin = document.activeElement
    setLoad({ kind: 'loading' })
    setRequest((r) =>
      loading ? { ...r, n: r.n + 1, focus: r.focus || focus, origin: r.focus ? r.origin : origin } : { n: r.n + 1, mode: now?.mode ?? r.mode, keep: true, focus, origin, typed },
    )
  }, [])

  useEffect(() => {
    let live = true
    fetchOptions()
      .then((r) => {
        if (live && r.ok) setOptions(r.value)
      })
      .catch(() => undefined) // 担当医で絞る欄だけを出さない（一覧そのものは読める）
    return () => {
      live = false
    }
  }, [])

  useEffect(() => {
    let live = true
    const { mode } = request
    const settle = () => {
      if (request.focus) setSettled((n) => n + 1)
    }
    const fail = (reason: Extract<Load, { kind: 'failed' }>['reason']) => {
      const kept = latest.current.shown
      setLoad({ kind: 'failed', reason, changing: !request.keep })
      // 欄の日付を、残っている行の日に戻す（打った日のまま残すと、前の日の行をその日の予約と読む）
      if (kept !== null && kept.list.date !== null) setDateInput(formatServiceDate(kept.list.date).slice(0, 10))
      settle()
    }
    const get = mode.view === 'overdue' ? fetchOverdueAppointments() : fetchAppointments(mode.date, mode.physician)
    get
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          fail(r.problem.status === 400 ? 'date' : 'network')
          return
        }
        const items = r.value.items
        const wanted = latest.current.selectedId
        const chosen = request.keep && items.some((i) => i.appointmentId === wanted) ? wanted : null
        const active = document.activeElement
        const retyped = request.typed !== undefined && latest.current.dateInput !== request.typed
        const free = !retyped && (request.origin === undefined || active === null || active === document.body || active === request.origin || listRef.current?.contains(active) === true)
        setShown({ list: r.value, mode })
        setLoad({ kind: 'ok' })
        setSelectedId(chosen)
        setDateError(null)
        if (r.value.date !== null) setDateInput(formatServiceDate(r.value.date).slice(0, 10))
        if (request.focus && free) {
          if (chosen !== null) focusRow(chosen)
          else if (!request.keep && items.length > 0) setAreaFocus((n) => n + 1)
        }
        settle()
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          fail('forbidden')
          return
        }
        fail(e instanceof NetworkError ? 'network' : 'server')
      })
    return () => {
      live = false
    }
  }, [request, env, focusRow])

  // 押したボタンや、フォーカスのあった行が、読んだ結果で消えたとき（0件・［表示する］・来院せずにした行）：body に落とさず、見出しへ移す（UI-7-6）。
  // 残った別の行へは移さない（行へ移すと、その行の患者が選ばれる。HZ-010）。行や一覧の区画へ移すときは、部品が先に移し終えている。
  useLayoutEffect(() => {
    if (settled > 0 && (document.activeElement === null || document.activeElement === document.body)) titleRef.current?.focus()
  }, [settled])

  const list = shown?.list ?? null
  const items = list?.items ?? []
  const selected = items.find((i) => i.appointmentId === selectedId) ?? null
  const busy = load.kind === 'loading'
  const today = list?.serverToday ?? null
  const overdueView = shown?.mode.view === 'overdue'
  const shownDate = list?.date ?? null
  const asOf = list?.serverNow == null ? null : formatTime(list.serverNow)

  const clearNotices = () => {
    setDone(null)
    setFailures([])
  }

  /** 一覧を選び直す。読み込みの間は受けない（ボタンを押せない形にしても、フォーカスを残すために disabled にしないので、ここで止める）。 */
  const changeMode = (next: Mode) => {
    clearNotices()
    setDateError(null)
    setLoad({ kind: 'loading' })
    setRequest((r) => ({ n: r.n + 1, mode: next, keep: false, focus: true, origin: document.activeElement, typed: dateInput }))
  }
  const ifIdle = (run: () => void) => () => {
    if (!busy) run()
  }

  /** 担当医の欄に出す値：読み込みの間は選んだ値、ふだんは出ている一覧の値。 */
  const modeNow = busy || shown === null ? request.mode : shown.mode
  const goDate = (date: string | null) => changeMode({ view: 'daily', date, physician: modeNow.view === 'daily' ? modeNow.physician : null })

  const submitDate = () => {
    const iso = parseDateInput(dateInput)
    if (iso === null) {
      setDateError('日付は 2026/12/06 か 20261206 の形で入れてください')
      return
    }
    goDate(iso)
  }

  const targetOf = (row: AppointmentListRow): DialogTarget => ({ row, patient: row, today: today ?? '' })

  const run = (action: Action, row: AppointmentListRow) => {
    clearNotices()
    switch (action) {
      case 'accept':
      case 'revertAccept':
        if (today !== null) onAccept(row, today)
        return
      case 'open':
        onOpenPatient(row)
        return
      case 'noshow':
        setDialog({ kind: 'noshow', target: targetOf(row) })
        return
      case 'revert':
        setDialog({ kind: 'revert', target: targetOf(row) })
        return
      case 'cancel':
        setDialog({ kind: 'cancel', target: targetOf(row) })
        return
      case 'showEncounter':
        onShowEncounter(row.encounterMismatch && row.mismatchEncounterId !== null ? row.mismatchEncounterId : row.encounterId)
        return
    }
  }

  const band = selected === null || today === null ? null : actionsOf(selected, today, canAccept, canWrite)
  const visible = (a: Action) => (a === 'open' || a === 'accept' || a === 'revertAccept' ? canOpen : a === 'showEncounter' ? canReception : true)

  /** Enter の既定の操作（13.4 の表の左端）。 */
  const defaultAction = (row: AppointmentListRow) => {
    if (busy || today === null) return
    const first = actionsOf(row, today, canAccept, canWrite).left.find(visible)
    if (first !== undefined) run(first, row)
  }

  const physicianFilter = shown?.mode.view === 'daily' ? shown.mode.physician : null
  const physicianName = options?.physicians.find((p) => p.staffId === physicianFilter)?.displayName ?? null
  const counts = statusOrder.map((s) => `${appointmentStatusLabels[s]} ${items.filter((i) => i.status === s).length}`).join('・')

  /**
   * 窓を閉じた後に、一覧の行へフォーカスを戻してよいか。窓が開いたままならよい。
   * 送信の途中で窓を閉じ、応答が後から届いたときは、フォーカスが一覧・帯の中か body に残っているときだけ（別の窓・日付の欄などから奪わない）。
   * 帯のボタン（窓を開いたボタン）は、読み直しの間は押せなくなってフォーカスを失うので、選んでいる行へ移しておく。
   */
  const mayFocusRow = (from: DialogState) => {
    if (latest.current.dialog === from) return true
    const active = document.activeElement
    return latest.current.dialog === null && (active === null || active === document.body || listRef.current?.contains(active) === true || bandRef.current?.contains(active) === true)
  }
  /** いま選んでいる行へフォーカスを移す（選んでいなければ見出し）。 */
  const focusSelected = () => {
    if (latest.current.selectedId !== null) focusRow(latest.current.selectedId)
    else titleRef.current?.focus()
  }

  /** from の窓が終わった。ほかの窓は閉じず、選びは今のものを使う（送信中に閉じて別の患者を選んでいることがある。HZ-010・HZ-201）。 */
  const closeDialog = (from: DialogState, outcome: DialogOutcome) => {
    const focus = mayFocusRow(from)
    setDialog((now) => (now === from ? null : now))
    // 窓を開いたボタンは読み直しの間は押せない（フォーカスを受け取れない）ので、先に、いま選んでいる行へ戻しておく（UI-7-6）
    if (focus) focusSelected()
    if (outcome.kind === 'done') setDone(outcome.text)
    // 取り消せているかもしれないまま、前の状態の行だけを残さない（#820 の画面の設計9節）
    if (outcome.kind === 'unknown') setFailures((now) => [...now, { kind: 'unknown', text: outcome.text }])
    if (outcome.kind !== 'closed') reload({ focus })
  }

  /** 断られて一覧を読み直す。窓が開いていればフォーカスは窓に残し、閉じた後に届いたときだけ、消えた行・押せなくなるボタンのフォーカスを拾う。 */
  const reloadStale = (from: DialogState) => {
    const focus = latest.current.dialog !== from && mayFocusRow(from)
    if (focus) focusSelected()
    reload({ focus })
  }

  /** 窓を閉じた後に届いた失敗。開いている別の窓と選んでいる行は変えない。 */
  const lateFailure = (from: DialogState, failure: LateFailure) => {
    setFailures((now) => [...now, failure])
    if (failure.kind === 'unknown') reloadStale(from)
  }

  const columns: Column<AppointmentListRow>[] = [
    ...(overdueView ? [{ key: 'date', header: '予約の日', noWrap: true, cell: (row: AppointmentListRow) => formatServiceDate(row.serviceDate) }] : []),
    { key: 'time', header: '時刻', noWrap: true, cell: (row) => timeRange(row) },
    // 患者ID・氏名・カナは横に送っても左に留め、患者ID〜性別は、右の端に留める状態の列に覆わせない（受付一覧と同じ。HZ-010）
    { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, keepClear: true, cell: (row) => <PatientNumber value={row.patientNumber} /> },
    {
      key: 'name',
      header: '氏名',
      sticky: true,
      keepClear: true,
      cell: (row) => (
        <>
          <span className={styles.nowrap}>{row.name}</span>
          <RowIdentityMarks row={row} />
        </>
      ),
    },
    { key: 'kana', header: 'カナ', sticky: true, keepClear: true, cell: (row) => <span className={styles.kana}>{row.nameKana}</span> },
    { key: 'birth', header: '生年月日（年齢）', noWrap: true, keepClear: true, cell: (row) => formatBirth(row.birthDate, row.age) },
    { key: 'sex', header: '性別', noWrap: true, keepClear: true, cell: (row) => sexLabels[row.sex] },
    { key: 'department', header: '診療科', noWrap: true, cell: (row) => row.department.name },
    { key: 'physician', header: '担当医', noWrap: true, cell: (row) => physicianText(row) },
    { key: 'kind', header: '種類', noWrap: true, cell: (row) => kindLabels[row.kind] },
    { key: 'status', header: '状態', stickyEnd: true, cell: (row) => <StatusCell row={row} /> },
    { key: 'memo', header: 'メモ', noWrap: true, cell: (row) => (row.hasMemo ? 'あり' : '') },
  ]

  return (
    <section aria-labelledby="appointments-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行（留める） */}
        <div className={styles.head}>
          <div className={styles.headLine}>
            <h1 id="appointments-title" ref={titleRef} tabIndex={-1} className={styles.title}>
              {overdueView ? '予約一覧：予約日を過ぎて未処理' : '予約一覧'}
            </h1>
            {list !== null && (
              <>
                <span className={styles.headItem}>
                  予約 {items.length}件（{counts}）
                </span>
                {physicianFilter !== null && <span className={styles.headItem}>担当 {physicianName ?? '選んだ医師'} だけを表示</span>}
                {!fullView && <span className={styles.headItem}>栄養指導の予約だけを表示しています</span>}
              </>
            )}
          </div>
          <div className={styles.headLine}>
            <span role="status" className={styles.asOf}>
              {busy ? '読み込んでいます…' : asOf === null ? '' : load.kind === 'failed' ? `${asOf} 時点の内容（読み直しに失敗）` : `${asOf} 時点の内容`}
            </span>
            {/* 読み込みの間も disabled にせず、押しても何もしない形にして、フォーカスをボタンに残す（受付一覧と同じ。UI-7-6） */}
            <Button aria-disabled={busy || undefined} onClick={ifIdle(() => reload())}>
              一覧を読み直す
            </Button>
            {list !== null && (
              <>
                <span className={styles.attention}>
                  <span>{list.overdueCount === null ? '要対応：予約日を過ぎて未処理の予約の件数を読み込めません' : `要対応：予約日を過ぎて未処理の予約 ${list.overdueCount}件`}</span>
                  {!overdueView && (
                    <Button variant="quiet" aria-disabled={busy || undefined} onClick={ifIdle(() => changeMode({ view: 'overdue' }))}>
                      表示する
                    </Button>
                  )}
                </span>
                <span className={styles.attention}>{list.mismatchCount === null ? '要確認：受付と食い違いのある予約の件数を読み込めません' : `要確認：受付と食い違いのある予約 ${list.mismatchCount}件`}</span>
              </>
            )}
            {items.length > 0 && !statusPinned && <span className={[styles.headItem, styles.pinNote].join(' ')}>状態の列は右にあります（横に送ると見えます）</span>}
          </div>
        </div>
        {/* ② 日付と担当医の行（留める）。何を出すかを選ぶ操作を並べる。一覧をまだ読めていない間は出さない（どの日を起点にするかが決まらない） */}
        {list !== null && (
          <div className={styles.filters}>
            {overdueView ? (
              <Button aria-disabled={busy || undefined} onClick={ifIdle(() => goDate(null))}>
                日ごとの一覧に戻る
              </Button>
            ) : (
              <>
                <div className={styles.dates}>
                  <Button variant="quiet" aria-disabled={busy || shownDate === null || undefined} onClick={ifIdle(() => shownDate !== null && goDate(addDays(shownDate, -1)))}>
                    前の日
                  </Button>
                  <div className={styles.dateField}>
                    <span className={styles.filter}>
                      <label htmlFor="appointments-date" className="visually-hidden">
                        予約の日
                      </label>
                      <input
                        id="appointments-date"
                        className={`${styles.control} ${styles.date}`}
                        value={dateInput}
                        aria-invalid={dateError !== null || undefined}
                        aria-describedby={dateError === null ? 'appointments-date-hint' : 'appointments-date-error appointments-date-hint'}
                        onChange={(e) => setDateInput(e.target.value)}
                        onKeyDown={(e) => {
                          if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
                            e.preventDefault()
                            submitDate()
                          }
                        }}
                        onBlur={() => {
                          const iso = parseDateInput(dateInput)
                          const asked = busy && request.mode.view === 'daily' ? request.mode.date : shownDate
                          if (iso !== null && iso !== asked) goDate(iso)
                        }}
                      />
                      <span id="appointments-date-hint">
                        {shownDate !== null && formatServiceDate(shownDate).slice(10)}
                        {shownDate !== null && today !== null && shownDate !== today && <strong>（本日ではありません）</strong>}
                      </span>
                    </span>
                    {dateError !== null && (
                      <span id="appointments-date-error" className={styles.dateError}>
                        {dateError}
                      </span>
                    )}
                  </div>
                  <Button variant="quiet" aria-disabled={busy || shownDate === null || undefined} onClick={ifIdle(() => shownDate !== null && goDate(addDays(shownDate, 1)))}>
                    次の日
                  </Button>
                  <Button variant="quiet" aria-disabled={busy || undefined} onClick={ifIdle(() => goDate(null))}>
                    今日
                  </Button>
                </div>
                {options !== null && (
                  <span className={styles.filter}>
                    <label htmlFor="appointments-physician">担当医</label>
                    <select
                      id="appointments-physician"
                      className={styles.control}
                      value={modeNow.view === 'daily' ? (modeNow.physician ?? '') : ''}
                      onChange={(e) => changeMode({ view: 'daily', date: modeNow.view === 'daily' && busy ? modeNow.date : shownDate, physician: e.target.value === '' ? null : e.target.value })}
                    >
                      <option value="">すべて</option>
                      {options.physicians.map((p) => (
                        <option key={p.staffId} value={p.staffId}>
                          {p.displayName ?? '（名前のない職員）'}
                        </option>
                      ))}
                    </select>
                  </span>
                )}
              </>
            )}
          </div>
        )}
        {/* ③ 知らせ（あるときだけ）。一覧と一緒にスクロールさせない */}
        {(done !== null || failures.length > 0 || load.kind === 'failed') && (
          <div className={styles.notices}>
            {done !== null && <Notice kind="done">{done}</Notice>}
            {failures.map((f, i) => (
              <Notice key={i} kind={f.kind === 'denied' ? 'error' : 'warning'}>
                {f.text}
              </Notice>
            ))}
            {load.kind === 'failed' && <Notice kind="error">{failureMessage(load, shown)}</Notice>}
          </div>
        )}
        {/* ④ 一覧（残りの高さ。この区画の中だけスクロールし、列の見出しは留める） */}
        <ListArea className={styles.list} areaRef={listRef} focusRequest={areaFocus}>
          {list === null && busy && (
            <p role="status" className={styles.message}>
              予約を読み込んでいます…
            </p>
          )}
          {list !== null && items.length === 0 && load.kind === 'ok' && (
            <p className={styles.message}>
              {overdueView
                ? '予約日を過ぎて未処理の予約はありません。'
                : `${shownDate === null ? '' : formatServiceDate(shownDate)}の予約はありません${physicianFilter !== null ? `（担当 ${physicianName ?? '選んだ医師'} だけを表示）` : ''}。`}
            </p>
          )}
          {items.length > 0 && (
            <Table
              caption={`${overdueView ? '予約日を過ぎて未処理の予約（予約の日の古い順）' : '予約（開始時刻の順）'}。↑↓ で行を選び、Enter で既定の操作をします`}
              captionHidden
              columns={columns}
              onStickyEndChange={setStatusPinned}
              rows={items}
              rowKey={(row) => row.appointmentId}
              rowLabel={(row) => `${overdueView ? `${formatServiceDate(row.serviceDate)} ` : ''}${timeRange(row)}  ${rowIdentity(row)}  ${kindLabels[row.kind]}  ${statusCell(row).text}`}
              emptyText=""
              selectedKey={selectedId}
              isVoided={(row) => row.status === 'cancelled' && !row.encounterMismatch}
              onSelect={(row) => {
                // 選んだ行にフォーカスも移す（ダイアログを閉じたときに、前にフォーカスのあった別の行へ戻って選びが替わらないように）
                setSelectedId(row.appointmentId)
                focusRow(row.appointmentId)
              }}
              onRowFocus={(row) => setSelectedId(row.appointmentId)}
              onOpen={defaultAction}
              focusRequest={focusTarget}
              onFocusRequestHandled={() => setFocusTarget(null)}
            />
          )}
        </ListArea>
        {/* ⑤ 選んだ行の帯（下に留める）。予約が0件の日は出さない */}
        {items.length > 0 && (
          <section aria-label="選んだ行の操作" ref={bandRef} className={styles.band}>
            {/* 識別の文と理由の文は、短い行でも長い行の分（2行ずつ）の高さを取る。行を移っても帯の高さとボタンの位置が変わらない（UI-2-6） */}
            <p className={styles.bandIdentity}>
              {selected === null || today === null ? (
                '予約を選んでいません。一覧の行を選んでください。'
              ) : (
                <>
                  選んだ行：患者ID <PatientNumber value={selected.patientNumber} />
                  {`　${selected.name}（${selected.nameKana}）　${formatBirth(selected.birthDate, selected.age)}　${sexLabels[selected.sex]}　${appointmentText(selected, today)}　${statusCell(selected).text}`}
                </>
              )}
            </p>
            {/* 操作を出さない理由。食い違いの文だけは、次にすることを頼む文なので強くする */}
            <p className={[styles.bandNote, selected?.encounterMismatch === true ? styles.bandRequest : ''].filter(Boolean).join(' ')}>{band?.note}</p>
            <div className={styles.bandActions}>
              <div className={styles.bandOpens}>
                {selected !== null &&
                  band !== null &&
                  band.left.filter(visible).map((a, i) => (
                    <Button key={a} variant={i === 0 ? 'primary' : 'normal'} disabled={busy} onClick={() => run(a, selected)}>
                      {actionLabels[a]}
                    </Button>
                  ))}
              </div>
              {selected !== null &&
                band !== null &&
                band.right.map((a) => (
                  <Button key={a} variant="heavy" disabled={busy} onClick={() => run(a, selected)}>
                    {actionLabels[a]}
                  </Button>
                ))}
            </div>
          </section>
        )}
      </ZeroLook>
      {dialog?.kind === 'noshow' && <NoShowDialog target={dialog.target} onClose={(o) => closeDialog(dialog, o)} onStale={() => reloadStale(dialog)} onLateFailure={(f) => lateFailure(dialog, f)} />}
      {dialog?.kind === 'revert' && <RevertNoShowDialog target={dialog.target} onClose={(o) => closeDialog(dialog, o)} onStale={() => reloadStale(dialog)} onLateFailure={(f) => lateFailure(dialog, f)} />}
      {dialog?.kind === 'cancel' && (
        <CancelAppointmentDialog
          target={dialog.target}
          onClose={(o) => closeDialog(dialog, o)}
          onStale={() => reloadStale(dialog)}
          onLateFailure={(f) => lateFailure(dialog, f)}
          onSwitchToNoShow={() => setDialog({ kind: 'noshow', target: dialog.target })}
          onShowEncounter={canReception ? onShowEncounter : undefined}
        />
      )}
    </section>
  )
}
