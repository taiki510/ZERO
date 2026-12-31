// 「本日」の札（画面C。#820 の画面の設計2節、HZ-204）。この患者の本日の受付・予約と、受付の段（画面R2）を1つの枠に置く。
// 本日の受付（#1302。docs/specs/patient-today-encounters.md 9節）：受付があることを、受け付けるボタンを押す前に分かる所に出す。読めない・読み込み中と
// 「受付はない」を混ぜず（UI-6-10）、来院した方と受付を結び付けて言い切らない（HZ-108）。受付が決まるまで予約の表を出さない（押す場所を後から動かさない）。
// 受け付ける操作は、画面Cではここだけに置く（取り消しなどの重い操作から離す）。日付はサーバーの今日を使い、読めるまでは端末の日付で埋めない。
// 登録の途中（同じ人かを決める前）は、別人かもしれない患者を受け付けないよう、受付のボタンをどれも出さない（UI-5-7・HZ-001）。
import { useEffect, useId, useLayoutEffect, useRef, useState, type MouseEvent } from 'react'
import { useHasPermission } from '../auth/permissions'
import type { AppointmentRow } from '../appointments/api'
import { kindLabels, physicianText, statusCell, timeRange } from '../appointments/format'
import { actionsOf } from '../appointments/patientActions'
import { APPOINTMENT_PERM } from '../appointments/permissions'
import { StatusCell } from '../appointments/StatusCell'
import { AcceptPanel } from '../reception/AcceptPanel'
import type { TodayEncounter } from '../reception/api'
import { formatServiceDate, formatTime, visitKindLabels } from '../reception/format'
import { ENCOUNTER_SCREEN_PERM, encounterScreenLabels, encounterScreens, type EncounterScreen } from '../reception/openActions'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { countText, isLive, physicianName, readFailedText } from '../reception/todayEncounters'
import { Button, Notice, Panel, PatientNumber, StateLabel, Table, type Column } from '../ui'
import type { PatientDetail } from './api'
import type { PatientId } from './patientId'
import { takesPress } from './pressGuard'
import type { PatientToday } from './usePatientToday'
import styles from './PatientScreen.module.css'

type Accepting = { row: AppointmentRow; today: string } | null

type Props = {
  detail: PatientDetail
  /** 本日の受付と予約の読み。 */
  today: PatientToday
  canViewAppointments: boolean
  /** 予約一覧の［患者を開いて受け付ける］から開いた回の、結び付ける予約。受付の段を開いた状態で出す。 */
  acceptFrom: Accepting
  /** 登録の途中（開いて確かめる段が出ている間）。 */
  comparing: boolean
  /** ほかの札で入力の段を開いている（主な操作はその段の1つだけにする。VD-2-1）。 */
  otherFormOpen: boolean
  onDirtyChange: (dirty: boolean) => void
  onShowEncounter?: (encounterId: string | null) => void
  /** 本日の受付の画面を開く（患者は開き直さない。7.4）。 */
  onOpenEncounter?: (screen: EncounterScreen, encounter: TodayEncounter) => void
  onOpenOther: (patientId: PatientId, identity: string, name: string) => void
}

/** 開いたボタンを見分ける名前（予約なしの［受付する］）。 */
const WITHOUT_APPOINTMENT = ''

export function TodayCard({ detail, today: reads, canViewAppointments, acceptFrom, comparing, otherFormOpen, onDirtyChange, onShowEncounter, onOpenEncounter, onOpenOther }: Props) {
  const { encounters, appointments } = reads
  const canAccept = useHasPermission(APPOINTMENT_PERM.accept)
  const canViewAll = useHasPermission(APPOINTMENT_PERM.view)
  const can = {
    open: useHasPermission(ENCOUNTER_SCREEN_PERM.read) && onOpenEncounter !== undefined && !comparing,
    exam: useHasPermission(ENCOUNTER_SCREEN_PERM.exam),
    preinterview: useHasPermission(ENCOUNTER_SCREEN_PERM.preinterview),
    billing: useHasPermission(ENCOUNTER_SCREEN_PERM.billing),
  }
  const statusLabels = useStatusLabels()
  const rowId = useId()
  /** 開いている受付の段（結び付ける予約。予約なしなら appointment が null）。 */
  const [panel, setPanel] = useState<{ appointment: Accepting } | null>(acceptFrom === null ? null : { appointment: acceptFrom })
  const [dirty, setDirty] = useState(false)
  const [result, setResult] = useState<{ kind: 'done' | 'error'; text: string } | null>(null)
  const resultRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const openers = useRef(new Map<string, HTMLButtonElement>())
  /** ［やめる］で閉じた後に、フォーカスを戻すボタン。 */
  const returnTo = useRef<string | null>(null)
  const opener = (key: string) => (el: HTMLButtonElement | null) => {
    if (el === null) openers.current.delete(key)
    else openers.current.set(key, el)
  }

  useEffect(() => {
    onDirtyChange(panel !== null && dirty)
  }, [panel, dirty, onDirtyChange])

  // 受け付けた後と、受け付けられずに段が閉じたときは、フォーカスを残る知らせへ移す（visit-flow.md 14.4節・UI-6-5）。
  useEffect(() => {
    if (result !== null) resultRef.current?.focus()
  }, [result])

  useLayoutEffect(() => {
    if (panel !== null || returnTo.current === null) return
    const target = openers.current.get(returnTo.current) ?? headingRef.current
    returnTo.current = null
    target?.focus()
  }, [panel])

  /**
   * 段が消えると、［同じ人だった］を押した場所へ、この札のボタンが上がってくる。続けての2回目の押しで、受付の段や別の画面を開かない（UI-5-6。#1510）。
   */
  const stageEndedAt = useRef<number | null>(null)
  const wasComparing = useRef(comparing)
  useLayoutEffect(() => {
    if (wasComparing.current && !comparing) stageEndedAt.current = performance.now()
    wasComparing.current = comparing
  }, [comparing])
  const press = (run: () => void) => (e: MouseEvent<HTMLButtonElement>) => {
    if (takesPress(stageEndedAt, e.detail)) run()
    else headingRef.current?.focus()
  }

  if (!canAccept && !canViewAppointments) return null

  const today = appointments.kind === 'ok' ? appointments.serverToday : null
  const rows = appointments.kind === 'ok' ? appointments.items.filter((r) => r.serviceDate === appointments.serverToday).sort((a, b) => a.startTime.localeCompare(b.startTime)) : []
  const acceptable = today === null || !canAccept || comparing ? [] : rows.filter((r) => actionsOf(r, today, true).left.includes('accept'))
  const items = encounters?.kind === 'ok' ? encounters.items : []
  /** 取消でない本日の受付。 */
  const live = items.filter(isLive)
  /** 受け付けるボタンを主な操作の形にしてよいか：本日の受付がないと読めたときだけ（読み込み中・読めない・受付ありでは勧めない。7.2）。 */
  const noneYet = encounters === null || (encounters.kind === 'ok' && live.length === 0)
  const known = canViewAppointments && appointments.kind === 'ok'
  const primaryRow = acceptable.length === 1 && !otherFormOpen && noneYet
  /** 見出しの日付：受付か予約の、読めた方のサーバーの日付。端末の日付で埋めない。 */
  const date = encounters?.kind === 'ok' ? encounters.serviceDate : today

  const open = (appointment: Accepting) => {
    setResult(null)
    setPanel({ appointment })
    // 札を読んだ後に、別の職員が受け付けていることがある（7.3）
    reads.rereadEncounters()
  }
  const close = () => {
    setPanel(null)
    setDirty(false)
  }

  /** ［読み直す］：押したボタンは消えるので、フォーカスを札の見出しへ移す（ほかの所にあれば動かさない。UI-7-6）。 */
  const reread = (e: MouseEvent<HTMLButtonElement>) => {
    const at = document.activeElement
    if (at === null || at === document.body || at === e.currentTarget) headingRef.current?.focus()
    reads.rereadFailed()
  }
  const rereadButton = <Button onClick={reread}>読み直す</Button>

  /** 受付の来院の種類。予約から作った受付は、どの予約からかを添える（食い違いのある予約・見つからない予約では時刻を出さない。9.1）。 */
  const visitText = (e: TodayEncounter) => {
    if (e.appointmentId === null) return visitKindLabels[e.visitKind]
    const from = rows.find((r) => r.appointmentId === e.appointmentId && !r.encounterMismatch)
    return `${visitKindLabels[e.visitKind]}（予約${from === undefined ? '' : ` ${from.startTime} `}から）`
  }
  const idOf = (e: TodayEncounter, part: string) => `${rowId}-${e.encounterId}-${part}`
  const encounterColumns: Column<TodayEncounter>[] = [
    { key: 'time', header: '受付時刻', noWrap: true, cell: (e) => <span id={idOf(e, 'time')} className={styles.time}>{formatTime(e.acceptedAt)}</span> },
    { key: 'department', header: '診療科', cell: (e) => <span id={idOf(e, 'department')}>{e.department.name}</span> },
    { key: 'physician', header: '担当医', cell: (e) => physicianName(e) },
    { key: 'kind', header: '来院の種類', noWrap: true, cell: visitText },
    {
      key: 'status',
      header: '状態',
      cell: (e) => (
        <span id={idOf(e, 'status')}>
          <StateLabel kind={isLive(e) ? 'plain' : 'voided'}>{statusLabels[e.status]}</StateLabel>
        </span>
      ),
    },
    {
      key: 'action',
      header: '操作',
      noWrap: true,
      cell: (e) => {
        if (!isLive(e) || comparing) return '―'
        const screen = encounterScreens(e.status, can)[0]
        // 同じ名前のボタンが行ごとに並ぶので、どの受付かを説明に結ぶ（ボタンの名前は変えない）
        const described = ['time', 'department', 'status'].map((part) => idOf(e, part)).join(' ')
        if (screen === undefined && onShowEncounter === undefined) return '―'
        return (
          <span className={styles.rowActions}>
            {screen !== undefined && (
              <Button aria-describedby={described} onClick={press(() => onOpenEncounter?.(screen, e))}>
                {encounterScreenLabels[screen]}
              </Button>
            )}
            {onShowEncounter !== undefined && (
              <Button variant="quiet" aria-describedby={described} onClick={press(() => onShowEncounter(e.encounterId))}>
                受付一覧で見る
              </Button>
            )}
          </span>
        )
      },
    },
  ]

  const columns: Column<AppointmentRow>[] = [
    { key: 'time', header: '予約時刻', noWrap: true, cell: (r) => <span className={styles.time}>{timeRange(r)}</span> },
    { key: 'department', header: '診療科', cell: (r) => r.department.name },
    { key: 'physician', header: '担当医', cell: (r) => physicianText(r) },
    { key: 'kind', header: '種類', noWrap: true, cell: (r) => kindLabels[r.kind] },
    { key: 'status', header: '状態', cell: (r) => <StatusCell row={r} /> },
    {
      key: 'action',
      header: '操作',
      noWrap: true,
      cell: (r) => {
        if (acceptable.includes(r) && today !== null)
          return (
            <Button ref={opener(r.appointmentId)} variant={primaryRow ? 'primary' : 'normal'} onClick={press(() => open({ row: r, today }))}>
              {r.status === 'noshow' ? '来院せずを戻して受け付ける' : 'この予約で受け付ける'}
            </Button>
          )
        const made = r.encounterMismatch || (r.status !== 'arrived' && r.status !== 'fulfilled') ? undefined : live.find((e) => e.appointmentId === r.appointmentId)
        if (made !== undefined) return `${formatTime(made.acceptedAt)} の受付`
        if (r.status === 'arrived' && !r.encounterMismatch && canViewAll && !comparing && onShowEncounter !== undefined)
          return (
            <Button variant="quiet" onClick={press(() => onShowEncounter(r.encounterId))}>
              受付一覧で見る
            </Button>
          )
        return '―'
      },
    },
  ]

  return (
    <Panel
      variant="today"
      title={date === null ? '本日' : `本日 ${formatServiceDate(date)}`}
      titleNote={
        encounters === null || encounters.kind === 'failed' || panel !== null ? undefined : (
          <span role="status">{encounters.kind === 'loading' ? '本日の受付を読み込んでいます…' : countText(items)}</span>
        )
      }
      headingRef={headingRef}
      actions={
        canAccept && !comparing && panel === null ? (
          <Button ref={opener(WITHOUT_APPOINTMENT)} variant={known && noneYet && acceptable.length === 0 && !otherFormOpen ? 'primary' : 'normal'} onClick={press(() => open(null))}>
            {live.length > 0 ? '受付をもう1つ作る' : '受付する'}
          </Button>
        ) : undefined
      }
    >
      {result !== null && (
        <div ref={resultRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind={result.kind}>{result.text}</Notice>
        </div>
      )}
      {comparing && canAccept && <p className={styles.text}>先に、同じ人かどうかを決めてください。</p>}
      {panel !== null ? (
        <AcceptPanel
          key={panel.appointment?.row.appointmentId ?? 'none'}
          target={{
            patientId: detail.patientId,
            patientNumber: detail.patientNumber,
            name: detail.name,
            nameKana: detail.nameKana,
            birthDate: detail.birthDate,
            age: detail.age,
            sex: detail.sex,
            hasSameKana: detail.hasSameKana,
            linkedPatients: detail.identityLinks.flatMap((l) =>
              l.otherPatient === null ? [] : [{ patientId: l.otherPatient.patientId, patientNumber: l.otherPatient.patientNumber, name: l.otherPatient.name }],
            ),
          }}
          fromAppointment={panel.appointment?.row ?? null}
          encounters={encounters}
          onRereadEncounters={reads.rereadEncounters}
          onHoldChange={reads.hold}
          todays={!canViewAppointments ? null : appointments.kind === 'ok' ? appointments.items : appointments.kind}
          today={panel.appointment?.today ?? today}
          onAbort={(text) => {
            close()
            setResult({ kind: 'error', text })
          }}
          onShowEncounter={onShowEncounter}
          onCancel={() => {
            returnTo.current = panel.appointment?.row.appointmentId ?? WITHOUT_APPOINTMENT
            close()
          }}
          onAccepted={(text) => {
            close()
            setResult({ kind: 'done', text })
            reads.rereadBoth()
          }}
          onOpenOther={(patientId, identity, name) => onOpenOther(patientId, identity, name ?? identity)}
          onDirtyChange={setDirty}
        />
      ) : (
        <div className={styles.today}>
          {encounters !== null && detail.identityLinks.length > 0 && (
            <p className={styles.text}>
              この患者ID（
              <PatientNumber value={detail.patientNumber} />
              ）の受付だけを出しています。{comparing ? '同一人物の疑いの印の相手の受付は出ません。' : '同一人物の疑いの印の相手の受付は、相手の患者を開いて確かめてください。'}
            </p>
          )}
          {live.length > 0 && detail.hasSameKana && (
            <p className={styles.text}>同じ読みの患者がいます。受付の時刻・診療科・担当医が、来院した方の話と合うかを確かめてください。合わなければ、受付一覧で確かめてください。</p>
          )}
          {encounters?.kind === 'failed' && (
            <Notice kind="warning">
              <p className={styles.text}>{readFailedText({ bookedToo: appointments.kind === 'failed', next: comparing ? 'none' : canAccept ? 'accept' : 'check' })}</p>
              {rereadButton}
            </Notice>
          )}
          {items.length > 0 && (
            <Table
              caption="本日の受付（受付時刻の順）"
              captionHidden
              columns={encounterColumns}
              rows={items}
              rowKey={(e) => e.encounterId}
              rowLabel={(e) => `${formatTime(e.acceptedAt)}  ${e.department.name}  ${physicianName(e)}  ${statusLabels[e.status]}`}
              emptyText=""
              isVoided={(e) => !isLive(e)}
            />
          )}
          {!canViewAppointments || encounters?.kind === 'loading' ? null : appointments.kind === 'loading' ? (
            <p role="status" className={styles.text}>
              本日の予約を読み込んでいます…
            </p>
          ) : appointments.kind === 'failed' ? (
            encounters?.kind === 'failed' ? null : (
              <Notice kind="warning">
                <p className={styles.text}>{failedText(canAccept, canViewAll, comparing, live.length > 0)}</p>
                {encounters !== null && rereadButton}
              </Notice>
            )
          ) : rows.length === 0 ? (
            <p className={styles.text}>{canViewAll ? '本日の予約はありません。' : '本日の栄養指導の予約はありません。'}</p>
          ) : (
            <Table
              caption="本日の予約（時刻の順）"
              captionHidden
              columns={columns}
              rows={rows}
              rowKey={(r) => r.appointmentId}
              rowLabel={(r) => `${timeRange(r)}  ${r.department.name}  ${kindLabels[r.kind]}  ${statusCell(r).text}`}
              emptyText=""
              isVoided={(r) => r.status === 'cancelled' && !r.encounterMismatch}
            />
          )}
        </div>
      )}
    </Panel>
  )
}

/**
 * 予約を読めなかったときの文。次にすることは、その職員の権限でできる操作にする（ui-writing.md UW-3-1）。
 * 登録の途中は、受付を頼む文を出さない（別人かもしれない患者の受付を促さない。先に決めることは、上の文が出している）。
 * 本日の受付があるとき（accepted）は、もう一度の受付を頼む文にしない（patient-today-encounters.md 9.3）。
 */
function failedText(canAccept: boolean, canViewAll: boolean, comparing: boolean, accepted: boolean): string {
  const lead = `この患者の本日の${canViewAll ? '' : '栄養指導の'}予約を読み込めませんでした。`
  if (comparing) return lead
  if (accepted) return `${lead}予約は予約一覧で確かめてください。`
  return canAccept ? `${lead}予約のある患者は、予約一覧から受け付けてください。` : `${lead}時間をおいて、患者を開き直してください。`
}
