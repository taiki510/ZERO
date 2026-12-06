// 画面AP1：予約一覧（docs/specs/appointments.md 13.3・13.4）。日ごとの一覧と、予約日を過ぎて未処理（overdue）の日をまたいだ一覧を切り替える。
// 行ごとにボタンを並べず、選んだ行の患者と予約を「選んだ行の操作の帯」に大きく出してから操作させる（隣の行を押す誤りを防ぐ。UI-2-6、HZ-201）。
// 選んだ行は予約IDで覚え、読み直した後に同じ予約がなければ選びを外す（添字で覚えると、並びが変わったときに別の予約の操作になる）。
// 来院せずにする・戻す・取り消すは、患者を開かずにダイアログで行う（受付の取消 画面R3 と同じ扱い。13.2）。予約から受付は、患者を開いてから画面Cの段で行う。
// 自動の反映はしない。出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { PatientsEnvContext, rowMarks } from '../patients/env'
import { formatBirth, formatPatientNumber, sexLabels } from '../patients/format'
import { Notice, PatientNumber } from '../patients/ui'
import { fetchOptions, type ReceptionOptions } from '../reception/api'
import { formatServiceDate, formatTime } from '../reception/format'
import { fetchAppointments, fetchOverdueAppointments, type AppointmentList, type AppointmentListRow, type AppointmentStatus } from './api'
import { CancelAppointmentDialog, NoShowDialog, RevertNoShowDialog, type DialogTarget } from './AppointmentDialogs'
import { APPOINTMENT_PERM } from './permissions'
import { appointmentStatusLabels, appointmentText, addDays, kindLabels, parseDateInput, physicianText, statusCell, timeRange } from './format'


type Props = {
  /** 行の患者を開く（patients-ui.md 2.2 の口。開いた後は画面Cの予約の節）。 */
  onOpenPatient: (row: AppointmentListRow) => void
  /** ［患者を開いて受け付ける］［来院せずを戻して受け付ける］：患者を開いてから、画面Cで受付の段（予約から）を開く。 */
  onAccept: (row: AppointmentListRow, serverToday: string) => void
  /** ［受付一覧で見る］：受付一覧を開き、その受付の行を選ぶ。 */
  onShowEncounter: (encounterId: string | null) => void
}

type Load = { kind: 'loading' } | { kind: 'ok' } | { kind: 'failed'; message: string }
type Mode = { view: 'daily'; date: string | null; physician: string | null } | { view: 'overdue' }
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

/** 今の時刻に一番近い予約の行（初めに選ぶ行。13.15）。 */
function nearest(items: readonly AppointmentListRow[], serverNow: string | null): string | null {
  if (items.length === 0) return null
  const now = serverNow === null ? null : formatTime(serverNow)
  if (now === null) return items[0].appointmentId
  const minutes = (hm: string) => Number(hm.slice(0, 2)) * 60 + Number(hm.slice(3, 5))
  let best = items[0]
  for (const i of items) if (Math.abs(minutes(i.startTime) - minutes(now)) < Math.abs(minutes(best.startTime) - minutes(now))) best = i
  return best.appointmentId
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
  const [mode, setMode] = useState<Mode>({ view: 'daily', date: null, physician: null })
  const [list, setList] = useState<AppointmentList | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [dialog, setDialog] = useState<DialogState>(null)
  const [done, setDone] = useState<string | null>(null)
  const [dateInput, setDateInput] = useState('')
  const [dateError, setDateError] = useState<string | null>(null)
  const [options, setOptions] = useState<ReceptionOptions | null>(null)
  const [request, setRequest] = useState<{ n: number; focus: boolean; keep: boolean }>({ n: 0, focus: true, keep: false })
  const [focusTarget, setFocusTarget] = useState<{ id: string; n: number } | null>(null)
  const rowRefs = useRef(new Map<string, HTMLTableRowElement>())
  const selectedRef = useRef<string | null>(null)
  useEffect(() => {
    selectedRef.current = selectedId
  }, [selectedId])

  /** 読み直す。keep：選んでいた予約を選び直す（なければ選びを外す）。 */
  const reload = useCallback((after?: { focus?: boolean; keep?: boolean }) => {
    setLoad({ kind: 'loading' })
    setRequest((r) => ({ n: r.n + 1, focus: after?.focus ?? false, keep: after?.keep ?? true }))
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
    const get = mode.view === 'overdue' ? fetchOverdueAppointments() : fetchAppointments(mode.date, mode.physician)
    get
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setLoad({
            kind: 'failed',
            message: r.problem.status === 400 ? '日付は 2026/12/06 か 20261206 の形で入れてください。' : '予約一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。',
          })
          return
        }
        const items = r.value.items
        const wanted = selectedRef.current
        const chosen = request.keep
          ? wanted !== null && items.some((i) => i.appointmentId === wanted)
            ? wanted
            : null
          : nearest(items, r.value.serverNow)
        setList(r.value)
        setLoad({ kind: 'ok' })
        setSelectedId(chosen)
        if (r.value.date !== null) setDateInput(formatServiceDate(r.value.date).slice(0, 10))
        if (request.focus && chosen !== null) setFocusTarget({ id: chosen, n: request.n })
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          setLoad({ kind: 'failed', message: 'この画面を使う権限がありません。必要なら管理者に頼んでください。' })
          return
        }
        setLoad({
          kind: 'failed',
          message:
            e instanceof NetworkError
              ? '予約一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。'
              : '予約一覧を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。',
        })
      })
    return () => {
      live = false
    }
  }, [request, mode, env])

  useLayoutEffect(() => {
    if (focusTarget !== null) rowRefs.current.get(focusTarget.id)?.focus()
  }, [focusTarget])

  const items = list?.items ?? []
  const selected = items.find((i) => i.appointmentId === selectedId) ?? null
  const busy = load.kind === 'loading'
  const today = list?.serverToday ?? null
  const overdueView = mode.view === 'overdue'
  const shownDate = list?.date ?? null
  const asOf = list?.serverNow == null ? null : formatTime(list.serverNow)

  const changeMode = (next: Mode) => {
    setDone(null)
    setLoad({ kind: 'loading' })
    setSelectedId(null)
    setMode(next)
    setRequest((r) => ({ n: r.n + 1, focus: true, keep: false }))
  }

  const goDate = (date: string | null) => changeMode({ view: 'daily', date, physician: mode.view === 'daily' ? mode.physician : null })

  const submitDate = () => {
    const iso = parseDateInput(dateInput)
    if (iso === null) {
      setDateError('日付は 2026/12/06 か 20261206 の形で入れてください')
      return
    }
    setDateError(null)
    goDate(iso)
  }

  const select = (index: number) => {
    const row = items[Math.max(0, Math.min(items.length - 1, index))]
    if (row === undefined) return
    setSelectedId(row.appointmentId)
    rowRefs.current.get(row.appointmentId)?.focus()
  }

  const targetOf = (row: AppointmentListRow): DialogTarget => ({ row, patient: row, today: today ?? '' })

  const run = (action: Action, row: AppointmentListRow) => {
    setDone(null)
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

  const physicianFilter = mode.view === 'daily' ? mode.physician : null
  const physicianName = options?.physicians.find((p) => p.staffId === physicianFilter)?.displayName ?? null
  const counts = statusOrder.map((s) => `${appointmentStatusLabels[s]} ${items.filter((i) => i.status === s).length}`).join('・')

  const closeDialog = (outcome: { kind: 'done'; text: string } | { kind: 'stale' } | { kind: 'closed' }) => {
    setDialog(null)
    if (outcome.kind === 'done') {
      setDone(outcome.text)
      reload({ focus: true, keep: true })
    } else if (outcome.kind === 'stale') {
      reload({ focus: true, keep: true })
    } else if (selectedId !== null) {
      rowRefs.current.get(selectedId)?.focus()
    }
  }

  return (
    <section aria-labelledby="appointments-title">
      <div className="reception-head">
        <h1 id="appointments-title">{overdueView ? '予約一覧：予約日を過ぎて未処理' : '予約一覧'}</h1>
        {overdueView ? (
          <button type="button" onClick={() => goDate(null)}>
            日ごとの一覧に戻る
          </button>
        ) : (
          <>
            <button type="button" disabled={busy || shownDate === null} onClick={() => shownDate !== null && goDate(addDays(shownDate, -1))}>
              前の日
            </button>
            <label htmlFor="appointments-date" className="visually-hidden">
              予約の日
            </label>
            <input
              id="appointments-date"
              className="date-input"
              value={dateInput}
              aria-describedby="appointments-date-hint"
              onChange={(e) => setDateInput(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
                  e.preventDefault()
                  submitDate()
                }
              }}
              onBlur={() => {
                const iso = parseDateInput(dateInput)
                if (iso !== null && iso !== shownDate) goDate(iso)
              }}
            />
            <span id="appointments-date-hint">
              {shownDate !== null && formatServiceDate(shownDate).slice(10)}
              {shownDate !== null && today !== null && shownDate !== today && <strong>（本日ではありません）</strong>}
            </span>
            <button type="button" disabled={busy || shownDate === null} onClick={() => shownDate !== null && goDate(addDays(shownDate, 1))}>
              次の日
            </button>
            <button type="button" disabled={busy} onClick={() => goDate(null)}>
              今日
            </button>
            {options !== null && (
              <>
                <label htmlFor="appointments-physician">担当医</label>
                <select
                  id="appointments-physician"
                  value={physicianFilter ?? ''}
                  onChange={(e) => changeMode({ view: 'daily', date: shownDate, physician: e.target.value === '' ? null : e.target.value })}
                >
                  <option value="">すべて</option>
                  {options.physicians.map((p) => (
                    <option key={p.staffId} value={p.staffId}>
                      {p.displayName ?? '（名前のない職員）'}
                    </option>
                  ))}
                </select>
              </>
            )}
          </>
        )}
        <span role="status" className="reception-asof">
          {busy ? '読み込んでいます…' : asOf === null ? '' : load.kind === 'failed' ? `${asOf} 時点の内容（読み直しに失敗）` : `${asOf} 時点の内容`}
        </span>
        <button type="button" onClick={() => reload({ keep: true })} disabled={busy}>
          一覧を読み直す
        </button>
      </div>
      {dateError !== null && <p className="field-error">{dateError}</p>}
      {list !== null && (
        <>
          <p>
            予約 {items.length}件（{counts}）{physicianFilter !== null && `　担当 ${physicianName ?? '選んだ医師'} だけを表示`}
            {!fullView && '　栄養指導の予約だけを表示しています'}
          </p>
          <p className="reception-attention appointment-attention">
            <span>
              {list.overdueCount === null ? '要対応：予約日を過ぎて未処理の予約の件数を読み込めません' : `要対応：予約日を過ぎて未処理の予約 ${list.overdueCount}件`}
            </span>
            {!overdueView && (
              <button type="button" disabled={busy} onClick={() => changeMode({ view: 'overdue' })}>
                表示する
              </button>
            )}
            <span>{list.mismatchCount === null ? '要確認：受付と食い違いのある予約の件数を読み込めません' : `要確認：受付と食い違いのある予約 ${list.mismatchCount}件`}</span>
          </p>
        </>
      )}
      {done !== null && <Notice kind="done">{done}</Notice>}
      {load.kind === 'failed' && <Notice kind="error">{load.message}</Notice>}
      {list === null && busy && <p role="status">予約を読み込んでいます…</p>}
      {list !== null && items.length === 0 && load.kind === 'ok' && (
        <p>
          {overdueView
            ? '予約日を過ぎて未処理の予約はありません。'
            : `${shownDate === null ? '' : formatServiceDate(shownDate)}の予約はありません${physicianFilter !== null ? `（担当 ${physicianName ?? '選んだ医師'} だけを表示）` : ''}。`}
        </p>
      )}
      {items.length > 0 && (
        <div className="table-scroll reception-scroll">
          <table className="patient-table reception-table">
            <caption className="visually-hidden">
              {overdueView ? '予約日を過ぎて未処理の予約（予約の日の古い順）' : '予約（開始時刻の順）'}。↑↓ で行を選び、Enter で既定の操作をします
            </caption>
            <thead>
              <tr>
                {overdueView && <th scope="col">予約の日</th>}
                <th scope="col">時刻</th>
                <th scope="col">患者ID</th>
                <th scope="col">氏名</th>
                <th scope="col">カナ</th>
                <th scope="col">生年月日（年齢）</th>
                <th scope="col">性別</th>
                <th scope="col">診療科</th>
                <th scope="col">担当医</th>
                <th scope="col">種類</th>
                <th scope="col">状態</th>
                <th scope="col">メモ</th>
              </tr>
            </thead>
            <tbody>
              {items.map((row, index) => {
                const marks = rowMarks(row)
                const state = statusCell(row)
                const isSelected = row.appointmentId === selectedId
                return (
                  <tr
                    key={row.appointmentId}
                    ref={(el) => {
                      if (el === null) rowRefs.current.delete(row.appointmentId)
                      else rowRefs.current.set(row.appointmentId, el)
                    }}
                    tabIndex={isSelected || (selectedId === null && index === 0) ? 0 : -1}
                    aria-selected={isSelected}
                    aria-label={`${overdueView ? `${formatServiceDate(row.serviceDate)} ` : ''}${timeRange(row)}  ${rowIdentity(row)}  ${kindLabels[row.kind]}  ${state.text}`}
                    className={`selectable-row${isSelected ? ' selected-row' : ''}${row.status === 'cancelled' && !row.encounterMismatch ? ' cancelled-row' : ''}${state.attention ? ' attention-row' : ''}`}
                    onClick={(e) => {
                      // 選んだ行にフォーカスも移す（ダイアログを閉じたときに、前にフォーカスのあった別の行へ戻って選びが替わらないように）
                      setSelectedId(row.appointmentId)
                      e.currentTarget.focus()
                    }}
                    onFocus={() => setSelectedId(row.appointmentId)}
                    onDoubleClick={() => defaultAction(row)}
                    onKeyDown={(e) => {
                      if (e.key === 'ArrowDown') {
                        e.preventDefault()
                        select(index + 1)
                      } else if (e.key === 'ArrowUp') {
                        e.preventDefault()
                        select(index - 1)
                      } else if (e.key === 'Enter' && e.target === e.currentTarget) {
                        e.preventDefault()
                        defaultAction(row)
                      }
                    }}
                  >
                    {overdueView && <td className="nowrap">{formatServiceDate(row.serviceDate)}</td>}
                    <td className="nowrap">{timeRange(row)}</td>
                    <td className="nowrap">
                      <PatientNumber value={row.patientNumber} />
                    </td>
                    <td className="nowrap">
                      {row.name}
                      {marks !== '―' && <span className="row-marks">{marks}</span>}
                    </td>
                    <td className="nowrap">{row.nameKana}</td>
                    <td className="nowrap">{formatBirth(row.birthDate, row.age)}</td>
                    <td className="nowrap">{sexLabels[row.sex]}</td>
                    <td className="nowrap">{row.department.name}</td>
                    <td className="nowrap">{physicianText(row)}</td>
                    <td className="nowrap">{kindLabels[row.kind]}</td>
                    <td className={state.attention ? 'billing-attention' : undefined}>{state.text}</td>
                    <td className="nowrap">{row.hasMemo ? 'あり' : ''}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
      {selected !== null && band !== null && today !== null && (
        <section aria-label="選んだ行の操作" className="selected-band">
          <p className="selected-band-identity">
            選んだ行：患者ID <PatientNumber value={selected.patientNumber} />　{selected.name}（{selected.nameKana}）{formatBirth(selected.birthDate, selected.age)}
            {appointmentText(selected, today)}　{statusCell(selected).text}
          </p>
          {band.note !== null && <p className="field-hint">{band.note}</p>}
          <div className="form-actions">
            {band.left.filter(visible).map((a) => (
              <button key={a} type="button" disabled={busy} onClick={() => run(a, selected)}>
                {actionLabels[a]}
              </button>
            ))}
            <span className="spacer" />
            {band.right.map((a) => (
              <button key={a} type="button" className="danger" disabled={busy} onClick={() => run(a, selected)}>
                {actionLabels[a]}
              </button>
            ))}
          </div>
        </section>
      )}
      {dialog?.kind === 'noshow' && <NoShowDialog target={dialog.target} onClose={closeDialog} onStale={() => reload({ keep: true })} />}
      {dialog?.kind === 'revert' && <RevertNoShowDialog target={dialog.target} onClose={closeDialog} onStale={() => reload({ keep: true })} />}
      {dialog?.kind === 'cancel' && (
        <CancelAppointmentDialog
          target={dialog.target}
          onClose={closeDialog}
          onStale={() => reload({ keep: true })}
          onSwitchToNoShow={() => setDialog({ kind: 'noshow', target: dialog.target })}
          onShowEncounter={canReception ? onShowEncounter : undefined}
        />
      )}
    </section>
  )
}
