// 「本日」の札（画面C。#820 の画面の設計2節、HZ-204）。この患者の本日の予約と、受付の段（画面R2）を1つの枠に置く。
// 受け付ける操作は、画面Cではここだけに置く（取り消しなどの重い操作から離す）。日付はサーバーの今日を使い、読めるまでは端末の日付で埋めない。
// 登録の途中（同じ人かを決める前）は、別人かもしれない患者を受け付けないよう、受付のボタンをどれも出さない（UI-5-7・HZ-001）。
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useHasPermission } from '../auth/permissions'
import type { AppointmentRow } from '../appointments/api'
import { kindLabels, physicianText, statusCell, timeRange } from '../appointments/format'
import { actionsOf } from '../appointments/patientActions'
import type { PatientAppointmentsState } from '../appointments/PatientAppointments'
import { APPOINTMENT_PERM } from '../appointments/permissions'
import { StatusCell } from '../appointments/StatusCell'
import { AcceptPanel } from '../reception/AcceptPanel'
import { formatServiceDate } from '../reception/format'
import { Button, Notice, Panel, Table, type Column } from '../ui'
import type { PatientDetail } from './api'
import type { PatientId } from './patientId'
import styles from './PatientScreen.module.css'

type Accepting = { row: AppointmentRow; today: string } | null

type Props = {
  detail: PatientDetail
  appointments: PatientAppointmentsState
  canViewAppointments: boolean
  /** 予約一覧の［患者を開いて受け付ける］から開いた回の、結び付ける予約。受付の段を開いた状態で出す。 */
  acceptFrom: Accepting
  /** 登録の途中（開いて確かめる段が出ている間）。 */
  comparing: boolean
  /** ほかの札で入力の段を開いている（主な操作はその段の1つだけにする。VD-2-1）。 */
  otherFormOpen: boolean
  onDirtyChange: (dirty: boolean) => void
  /** 受け付けた（予約を読み直す）。 */
  onAccepted: () => void
  onShowEncounter?: (encounterId: string | null) => void
  onOpenOther: (patientId: PatientId, identity: string, name: string) => void
}

/** 開いたボタンを見分ける名前（予約なしの［受付する］）。 */
const WITHOUT_APPOINTMENT = ''

export function TodayCard({ detail, appointments, canViewAppointments, acceptFrom, comparing, otherFormOpen, onDirtyChange, onAccepted, onShowEncounter, onOpenOther }: Props) {
  const canAccept = useHasPermission(APPOINTMENT_PERM.accept)
  const canViewAll = useHasPermission(APPOINTMENT_PERM.view)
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

  if (!canAccept && !canViewAppointments) return null

  const today = appointments.kind === 'ok' ? appointments.serverToday : null
  const rows = appointments.kind === 'ok' ? appointments.items.filter((r) => r.serviceDate === appointments.serverToday).sort((a, b) => a.startTime.localeCompare(b.startTime)) : []
  const acceptable = today === null || !canAccept || comparing ? [] : rows.filter((r) => actionsOf(r, today, true).left.includes('accept'))
  const known = canViewAppointments && appointments.kind === 'ok'
  const primaryRow = acceptable.length === 1 && !otherFormOpen

  const open = (appointment: Accepting) => {
    setResult(null)
    setPanel({ appointment })
  }
  const close = () => {
    setPanel(null)
    setDirty(false)
  }

  const columns: Column<AppointmentRow>[] = [
    { key: 'time', header: '時刻', noWrap: true, cell: (r) => <span className={styles.time}>{timeRange(r)}</span> },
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
            <Button ref={opener(r.appointmentId)} variant={primaryRow ? 'primary' : 'normal'} onClick={() => open({ row: r, today })}>
              {r.status === 'noshow' ? '来院せずを戻して受け付ける' : 'この予約で受け付ける'}
            </Button>
          )
        if (r.status === 'arrived' && !r.encounterMismatch && canViewAll && onShowEncounter !== undefined)
          return (
            <Button variant="quiet" onClick={() => onShowEncounter(r.encounterId)}>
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
      title={today === null ? '本日' : `本日 ${formatServiceDate(today)}`}
      headingRef={headingRef}
      actions={
        canAccept && !comparing && panel === null ? (
          <Button ref={opener(WITHOUT_APPOINTMENT)} variant={known && acceptable.length === 0 && !otherFormOpen ? 'primary' : 'normal'} onClick={() => open(null)}>
            受付する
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
            onAccepted()
          }}
          onOpenOther={(patientId, identity, name) => onOpenOther(patientId, identity, name ?? identity)}
          onDirtyChange={setDirty}
        />
      ) : !canViewAppointments ? null : appointments.kind === 'loading' ? (
        <p role="status" className={styles.text}>
          本日の予約を読み込んでいます…
        </p>
      ) : appointments.kind === 'failed' ? (
        <Notice kind="warning">{failedText(canAccept, canViewAll, comparing)}</Notice>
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
    </Panel>
  )
}

/**
 * 読めなかったときの文。次にすることは、その職員の権限でできる操作にする（ui-writing.md UW-3-1）。
 * 登録の途中は、受付を頼む文を出さない（別人かもしれない患者の受付を促さない。先に決めることは、上の文が出している）。
 */
function failedText(canAccept: boolean, canViewAll: boolean, comparing: boolean): string {
  if (!canAccept) return `この患者の本日の${canViewAll ? '' : '栄養指導の'}予約を読み込めませんでした。時間をおいて、患者を開き直してください。`
  return comparing ? 'この患者の本日の予約を読み込めませんでした。' : 'この患者の本日の予約を読み込めませんでした。予約のある患者は、予約一覧から受け付けてください。'
}
