// 栄養指導の一覧（NW1。docs/specs/lab-orders-and-nutrition-requests.md 14.3・14.7・14.8。見本 design/mocks/nr-list.html）。管理栄養士の最初の画面。
// 器は一覧の型（対応待ちの一覧と同じ）：①見出しの行 ②絞り込み ③知らせ ④表 ⑤選んだ行の帯。
// - 予約と依頼は同じ患者でも1行にまとめない。行の患者は応答のその行の中の組のまま出す（ほかの行と組み替えない。HZ-010）。
// - 選んだ行は依頼ID・予約IDで持つ（行の番号で持たない）。読み直しで消えたら選びを外して知らせ、ほかの行に移さない。
// - 引き受ける操作・取消を確かめる操作は置かない（患者を開き、中身を見た画面からだけ。UI-5-9）。
// - 時間を決めた自動の読み直しを置かない（この口は閲覧の記録を残し、無操作の時刻も進める。NFR-012）。代わりに時点を出す。
import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { useRereadWhenVisible } from '../diseases/fresh'
import { ForbiddenError, type IdentityRow, type PatientId } from '../patients/api'
import { identityText, PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { Button, formatDate, formatDateWithWeekday, formatTime, Mark, Notice, PatientNumber, StateLabel, Table, ZeroLook, type Column } from '../ui'
import { fetchNutritionWorklist, type NutritionWorklist, type RowEncounter, type WorklistAppointment, type WorklistRequest } from './api'
import styles from './NutritionWorklistScreen.module.css'
import { RequestStateMark } from './RequestParts'
import { hasVisibleText, notWritten, requestState, shortDateTime, staffName, type RequestState } from './text'

type Filter = 'all' | 'requests' | 'appointments'

/** 依頼の行から依頼を開く／予約の行から患者を開く。 */
export type OpenNutritionRequest = { patientId: PatientId; identity: string; name: string; nutritionRequestId: string; /** 行の本日の受付（なければ null。左の列の問診の入口に使う）。 */ encounterId: string | null }

type Props = {
  onOpenRequest: (target: OpenNutritionRequest) => void
  onOpenPatient: (row: IdentityRow, encounterId: string | null) => void
}

type RequestRow = { kind: 'request'; key: string; patient: IdentityRow; encounter: RowEncounter | null; request: WorklistRequest; state: RequestState }
type AppointmentRow = { kind: 'appointment'; key: string; patient: IdentityRow; encounter: RowEncounter | null; appointment: WorklistAppointment; counts: { active: number; recorded: number; cancelled: number } }
type Row = RequestRow | AppointmentRow

/** 並びの順（14.3）：取消（確かめ待ち）→ 引き受け待ち → 引き受け済み（知らない状態を含む）→ 記録あり → 取消（確かめ済み）。 */
const order: Record<RequestState['kind'], number> = { awaitsAck: 0, waiting: 1, accepted: 2, drafting: 2, unknown: 2, recorded: 3, acknowledged: 4, voided: 4 }

const stateOf = (r: WorklistRequest) =>
  requestState({ cancelled: r.cancelled, accepted: r.acceptance !== null, acknowledged: r.acknowledgement !== null, recordState: r.record.state, finalizedCount: r.record.finalizedCount })

function requestRows(list: NutritionWorklist): RequestRow[] {
  return list.requests
    .map((request): RequestRow => ({ kind: 'request', key: `r:${request.nutritionRequestId}`, patient: request.patient, encounter: request.encounter, request, state: stateOf(request) }))
    .sort(
      (a, b) =>
        order[a.state.kind] - order[b.state.kind] ||
        Number(a.encounter === null) - Number(b.encounter === null) ||
        new Date(a.request.finalizedAt).getTime() - new Date(b.request.finalizedAt).getTime(),
    )
}

/** 予約の行。同じ患者の依頼を、一覧の応答の全体から、有効な依頼と取消した依頼に分けて数える（絞り込みで変えない。HZ-516）。 */
function appointmentRows(list: NutritionWorklist): AppointmentRow[] {
  return list.appointments
    .map((appointment): AppointmentRow => {
      const own = list.requests.filter((r) => r.patient.patientId === appointment.patient.patientId)
      const active = own.filter((r) => !r.cancelled)
      return {
        kind: 'appointment',
        key: `a:${appointment.appointmentId}`,
        patient: appointment.patient,
        encounter: appointment.encounter,
        appointment,
        counts: { active: active.length, recorded: active.filter((r) => r.record.state === 'finalized').length, cancelled: own.length - active.length },
      }
    })
    .sort((a, b) => a.appointment.startsAt.localeCompare(b.appointment.startsAt))
}

/** 依頼の状態の2段目：引き受けた人・日時、最後の確定の日時、確かめた人・日時。 */
function stateDetail({ request: r, state }: RequestRow): string | null {
  const accepted = r.acceptance === null ? null : `${staffName(r.acceptance.acceptedBy)} ${shortDateTime(r.acceptance.acceptedAt)}`
  switch (state.kind) {
    case 'acknowledged':
      return r.acknowledgement === null ? null : `確かめた人：${staffName(r.acknowledgement.ackedBy)} ${shortDateTime(r.acknowledgement.ackedAt)}`
    case 'awaitsAck':
      return accepted === null ? null : `引き受け：${accepted}`
    case 'recorded':
      return r.record.lastFinalizedAt === null ? null : `最後の確定：${shortDateTime(r.record.lastFinalizedAt)}`
    default:
      return accepted
  }
}

function RequestContent({ request: r }: { request: WorklistRequest }) {
  if (r.cancelled) {
    return <span className={styles.whole}>{r.cancellation === null ? '取消した依頼です。この依頼で指導しないでください' : `${shortDateTime(r.cancellation.cancelledAt)} に取消。この依頼で指導しないでください`}</span>
  }
  if (r.content === null) return <span className={styles.whole}>内容は、依頼を開いて見てください（本日の受付がないため、ここには出しません）</span>
  return (
    <span className={styles.lines}>
      {(
        [
          ['目的', r.content.purpose],
          ['指導', r.content.requestedGuidance],
          ['注意', r.content.cautions],
        ] as const
      ).map(([label, value]) => (
        <span key={label}>
          <b>{label}：</b>
          {hasVisibleText(value) ? value : <span className={styles.muted}>{notWritten}</span>}
        </span>
      ))}
    </span>
  )
}

/** 予約の行の「この一覧に依頼 N件」（14.3 の表）。取消した依頼は有効な依頼に数えず、注意の見た目の2段目に分ける。 */
function AppointmentCounts({ counts: c }: { counts: AppointmentRow['counts'] }) {
  return (
    <span className={styles.stack}>
      <span>{c.active === 0 ? 'この一覧に依頼なし' : `この一覧に依頼 ${c.active}件${c.recorded > 0 ? `（うち記録あり ${c.recorded}件）` : ''}`}</span>
      {c.cancelled > 0 && <Mark kind="caution">{`取消した依頼 ${c.cancelled}件`}</Mark>}
    </span>
  )
}

const kindText = (row: Row) => (row.kind === 'request' ? '依頼' : `予約 ${row.appointment.startsAt}`)

export function NutritionWorklistScreen({ onOpenRequest, onOpenPatient }: Props) {
  const env = useContext(PatientsEnvContext)
  const statusLabels = useStatusLabels()
  const [list, setList] = useState<NutritionWorklist | null>(null)
  const [busy, setBusy] = useState(true)
  const [failure, setFailure] = useState<'failed' | 'denied' | null>(null)
  const [filter, setFilter] = useState<Filter>('all')
  const [selectedKey, setSelectedKey] = useState<string | null>(null)
  const [vanished, setVanished] = useState(false)
  /** 最後に読めた時刻（画面の時計。タブがまた見えたときの15秒の下限にだけ使う。出す時点は応答の serverNow）。 */
  const [lastReadAt, setLastReadAt] = useState<number | null>(null)
  const round = useRef(0)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const selectedRef = useRef<string | null>(null)
  useEffect(() => {
    selectedRef.current = selectedKey
  }, [selectedKey])

  /** 読む。後から頼んだ読みだけを当てる（先に頼んだ読みが後に届いても、取消された依頼を引き受け待ちに戻さない。HZ-007）。 */
  const load = useCallback(async () => {
    const mine = ++round.current
    setBusy(true)
    try {
      const r = await fetchNutritionWorklist()
      if (mine !== round.current) return
      if (!r.ok) {
        setFailure('failed')
        return
      }
      setFailure(null)
      setList(r.value)
      setLastReadAt(Date.now())
      const wanted = selectedRef.current
      if (wanted !== null) {
        const there = r.value.requests.some((x) => `r:${x.nutritionRequestId}` === wanted) || r.value.appointments.some((x) => `a:${x.appointmentId}` === wanted)
        if (!there) setSelectedKey(null)
        setVanished(!there)
      }
    } catch (e) {
      if (mine !== round.current) return
      if (e instanceof ForbiddenError) {
        // 権限がない・ロックされた：前に読んだ患者の行も残さない（UI-6-6・6-8）
        setList(null)
        setSelectedKey(null)
        setFailure('denied')
        env.onForbidden()
        return
      }
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      setFailure('failed')
    } finally {
      if (mine === round.current) setBusy(false)
    }
  }, [env])

  useEffect(() => {
    const current = round
    void (async () => {
      await load()
    })()
    // ほかの画面の、押したボタンが消えて来たとき（［栄養指導の一覧に戻る］など）は、フォーカスを見出しに置く（UI-7-6）
    if (document.activeElement === null || document.activeElement === document.body) headingRef.current?.focus()
    return () => {
      current.current++
    }
  }, [load])

  const reread = useCallback(() => {
    void load()
  }, [load])
  useRereadWhenVisible(lastReadAt, reread)

  const requests = useMemo(() => (list === null ? [] : requestRows(list)), [list])
  const appointments = useMemo(() => (list === null ? [] : appointmentRows(list)), [list])
  const rows: Row[] = [...(filter === 'appointments' ? [] : requests), ...(filter === 'requests' ? [] : appointments)]
  // 絞り込みで隠れた行は、選んだままにして操作させない（見えない行の患者を開かせない）
  const selected = rows.find((r) => r.key === selectedKey) ?? null
  const asOf = list === null ? null : formatTime(list.serverNow)

  // 件数は絞り込みによらず全体の数。読めていなければ「―」（0件と出さない。HZ-512）
  const count = (n: number | null) => (n === null ? '―' : `${n}件`)
  const total = (has: (r: RequestRow) => boolean) => (list === null ? null : requests.filter(has).length)
  const headCounts = [
    `引き受け待ち ${count(total((r) => r.state.kind === 'waiting'))}`,
    `記録がまだ ${count(total((r) => r.state.kind === 'accepted' || r.state.kind === 'drafting'))}`,
    `取消の確かめ待ち ${count(total((r) => r.state.kind === 'awaitsAck'))}`,
    `予約 ${count(list === null ? null : appointments.length)}`,
  ].join('・')

  const filters: { key: Filter; label: string }[] = [
    { key: 'all', label: 'すべて' },
    { key: 'requests', label: `依頼（${count(list === null ? null : requests.length)}）` },
    { key: 'appointments', label: `予約（${count(list === null ? null : appointments.length)}）` },
  ]
  const noRequests = filter !== 'appointments' && requests.length === 0
  const noAppointments = filter !== 'requests' && appointments.length === 0
  const emptyText =
    list === null
      ? null
      : noRequests && noAppointments
        ? `引き受け待ち・記録がまだの依頼はありません。本日の栄養指導の予約もありません（${asOf} 時点）。`
        : noRequests
          ? `引き受け待ち・記録がまだの依頼はありません（${asOf} 時点）。`
          : noAppointments
            ? `本日の栄養指導の予約はありません（${asOf} 時点）。`
            : null

  const encounterText = (e: RowEncounter) => (statusLabels as Record<string, string | undefined>)[e.status] ?? `不明な状態（${e.status}）`

  const open = (row: Row) => {
    if (row.kind === 'request') onOpenRequest({ patientId: row.patient.patientId, identity: identityText(row.patient), name: row.patient.name, nutritionRequestId: row.request.nutritionRequestId, encounterId: row.encounter?.encounterId ?? null })
    else onOpenPatient(row.patient, row.encounter?.encounterId ?? null)
  }
  const select = (row: Row) => {
    setSelectedKey(row.key)
    setVanished(false)
  }

  const columns: Column<Row>[] = [
    {
      key: 'kind',
      header: '種類',
      noWrap: true,
      sticky: true,
      cell: (r) => (
        <span className={styles.stack}>
          <span>{kindText(r)}</span>
          {r.kind === 'appointment' && r.appointment.appointmentStatus === 'noshow' && <span>来院せず</span>}
        </span>
      ),
    },
    { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, cell: (r) => <PatientNumber value={r.patient.patientNumber} /> },
    {
      key: 'name',
      header: '氏名（カナ）',
      sticky: true,
      cell: (r) => (
        <span className={`${styles.stack} ${styles.name}`}>
          <span>{r.patient.name}</span>
          <span className={styles.second}>{r.patient.nameKana}</span>
          <RowIdentityMarks row={r.patient} />
        </span>
      ),
    },
    {
      key: 'birth',
      header: '生年月日',
      noWrap: true,
      cell: (r) => (
        <span className={styles.stack}>
          <span>{formatDate(r.patient.birthDate)}</span>
          <span className={styles.second}>（満{r.patient.age}歳）</span>
        </span>
      ),
    },
    { key: 'sex', header: '性別', noWrap: true, cell: (r) => sexLabels[r.patient.sex] },
    {
      key: 'encounter',
      header: '受付の状態',
      cell: (r) => <span className={styles.encounter}>{r.encounter === null ? '本日の受付なし' : <StateLabel kind="plain">{encounterText(r.encounter)}</StateLabel>}</span>,
    },
    {
      key: 'state',
      header: '依頼の状態',
      cell: (r) => {
        if (r.kind === 'appointment') return <AppointmentCounts counts={r.counts} />
        const detail = stateDetail(r)
        return (
          <span className={`${styles.stack} ${styles.state}`}>
            <RequestStateMark state={r.state} />
            {detail !== null && <span className={styles.second}>{detail}</span>}
          </span>
        )
      },
    },
    {
      key: 'requestedBy',
      header: '依頼した医師',
      cell: (r) =>
        r.kind === 'appointment' ? (
          '―'
        ) : (
          <span className={`${styles.stack} ${styles.requestedBy}`}>
            <span>{staffName(r.request.requestedBy)}</span>
            <span className={`${styles.second} ${styles.nowrap}`}>{shortDateTime(r.request.finalizedAt)}</span>
          </span>
        ),
    },
    { key: 'content', header: '依頼の内容', cell: (r) => <div className={styles.content}>{r.kind === 'appointment' ? '―' : <RequestContent request={r.request} />}</div> },
  ]

  return (
    <section aria-labelledby="nutrition-worklist-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行 */}
        <div className={styles.head}>
          <h1 id="nutrition-worklist-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            栄養指導の一覧{list !== null && `　${formatDateWithWeekday(`${list.date}T00:00:00+09:00`)}`}
          </h1>
          <span>{headCounts}</span>
          <span role="status" className={styles.second}>
            {busy ? (list === null ? '読み込んでいます…' : '読み直しています…') : asOf !== null && failure === null ? `${asOf} 時点の内容` : ''}
          </span>
          {/* 読み込み中も押せなくしない（押したボタンからフォーカスが落ちる。後から頼んだ読みだけが当たる） */}
          <Button onClick={reread}>一覧を読み直す</Button>
        </div>
        {/* ② 絞り込み */}
        <div className={styles.filters}>
          <span className={styles.seg} role="group" aria-label="絞り込み">
            {filters.map((f) => (
              <button key={f.key} type="button" aria-pressed={filter === f.key} onClick={() => setFilter(f.key)}>
                {f.label}
              </button>
            ))}
          </span>
          <span className={styles.second}>依頼は、日を限らずに出ます。予約は本日の分です。</span>
        </div>
        {/* ③ 知らせ。一覧と一緒にスクロールさせない */}
        {(failure !== null || vanished) && (
          <div className={styles.notices}>
            {failure !== null && (
              <Notice kind="error">
                {failure === 'denied'
                  ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。'
                  : asOf === null
                    ? '栄養指導の一覧を読み込めませんでした（依頼がないという意味ではありません）。通信を確かめて、［一覧を読み直す］を押してください。'
                    : `読み直せませんでした。${asOf} 時点の内容です。通信を確かめて、もう一度［一覧を読み直す］を押してください。`}
              </Notice>
            )}
            {vanished && <Notice kind="warning">選んでいた行は、一覧からなくなりました。</Notice>}
          </div>
        )}
        {/* ④ 表（この区画だけスクロールする） */}
        <div className={styles.list}>
          {list === null && busy && (
            <p role="status" className={styles.message}>
              栄養指導の一覧を読み込んでいます…
            </p>
          )}
          {emptyText !== null && <p className={styles.message}>{emptyText}</p>}
          {rows.length > 0 && (
            <Table
              caption="栄養指導の依頼と予約。↑↓ で行を選び、Enter で患者を開きます"
              captionHidden
              columns={columns}
              rows={rows}
              rowKey={(r) => r.key}
              rowLabel={(r) => `${kindText(r)}  ${identityText(r.patient)}${r.kind === 'request' ? `  ${r.state.text}  依頼した医師 ${staffName(r.request.requestedBy)}` : ''}`}
              emptyText=""
              groupOf={(r) => (r.kind === 'request' ? `依頼（${requests.length}件）` : `本日の栄養指導の予約（${appointments.length}件）`)}
              isVoided={(r) => r.kind === 'request' && r.request.cancelled}
              selectedKey={selectedKey}
              onSelect={select}
              onRowFocus={select}
              onOpen={open}
            />
          )}
        </div>
        {/* ⑤ 選んだ行の帯。引き受ける・取消を確かめる操作は置かない（14.3） */}
        {list !== null && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            <div className={styles.bandIdentity}>
              {selected === null ? (
                '行を選んでいません。一覧の行を選んでください。'
              ) : (
                <>
                  <span>選んだ行：{kindText(selected)}</span>
                  <span>
                    患者ID <PatientNumber value={selected.patient.patientNumber} />
                  </span>
                  <span>
                    {selected.patient.name}（{selected.patient.nameKana}）
                  </span>
                  <span className={styles.nowrap}>{formatBirth(selected.patient.birthDate, selected.patient.age)}</span>
                  <span>{sexLabels[selected.patient.sex]}</span>
                  <RowIdentityMarks row={selected.patient} />
                  {selected.kind === 'request' && (
                    <span className={styles.nowrap}>
                      依頼 {shortDateTime(selected.request.finalizedAt)} {staffName(selected.request.requestedBy)}
                    </span>
                  )}
                </>
              )}
            </div>
            <Button variant="primary" disabled={selected === null} onClick={() => selected !== null && open(selected)}>
              {selected?.kind === 'appointment' ? '患者を開く' : '患者を開いて依頼を見る'}
            </Button>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}
