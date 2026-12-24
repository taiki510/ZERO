// 処方箋の一覧2つ（docs/specs/prescription-slips.md 17.9・17.9a。一覧の型。見本 ps-reception.html・ps-patient.html）。
// - 処方箋の対応待ち：受付の日をまたいで、古い紙の始末と刷り待ちが残っている処方。患者を開かずに気づくための画面。
// - この患者の処方箋：開いている患者の、前の日を含む受付の処方。患者が紙をなくしたときの再発行の入口。
// どちらも書き込みをせず、選んだ行の患者・受付・処方の処方箋の画面（PS）を開くだけ。患者の組は応答の行の中のまま出す（HZ-006・HZ-561）。
import { useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type AccessReason, type ApiResult, type PatientDetail, type PatientId } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, formatDate, formatDateTime, formatPatientNumber, formatTime, Mark, Notice, PatientNumber, Table, ZeroLook, type Column } from '../ui'
import { getAttention, getPatientSlips, type AttentionRow, type PatientSlipRow } from './slipsApi'
import { ReasonDeclinedError, useAlive, useWithReason } from './slipFlow'
import { dateWithWeekday, prescriptionTarget, shortDateTime, slipStatusText } from './slipText'
import styles from './Slips.module.css'

export type OpenSlips = { readonly encounterId: string; readonly prescriptionId: string }

const DENIED = 'この画面を使う権限がありません。必要なら管理者に頼んでください。'

const handoverText = (handover: string) => (handover === 'recorded' ? '記録あり' : handover === 'not-recorded' ? '記録がありません' : `不明（${handover}）`)

function Tasks({ row }: { row: { settlementRequired: boolean; newVersionPending: boolean } }) {
  if (!row.settlementRequired && !row.newVersionPending) return <>―</>
  return (
    <span className={styles.cell}>
      {row.settlementRequired && <Mark kind="caution">古い紙の始末</Mark>}
      {row.newVersionPending && <Mark kind="caution">刷り待ち（医師に確かめる）</Mark>}
    </span>
  )
}
const tasksText = (row: { settlementRequired: boolean; newVersionPending: boolean }) =>
  [...(row.settlementRequired ? ['古い紙の始末'] : []), ...(row.newVersionPending ? ['刷り待ち（医師に確かめる）'] : [])].join('、') || '対応なし'

/** reason は、開く理由を選ばずに閉じた（この患者の処方箋だけ）。 */
type ListFailure = 'failed' | 'denied' | 'reason'

/** 読む・読み直す。後から頼んだ読みだけを当て、読めなければ前の行を残さない（患者の行を古いまま出さない）。 */
function useList<T>(read: () => Promise<ApiResult<T> | 'mismatch'>) {
  const env = useContext(PatientsEnvContext)
  const [data, setData] = useState<{ value: T; at: Date } | null>(null)
  const [busy, setBusy] = useState(true)
  const [failure, setFailure] = useState<ListFailure | null>(null)
  const generation = useRef(0)
  const alive = useAlive()
  const load = useCallback(async () => {
    const mine = ++generation.current
    const current = () => alive.current && mine === generation.current
    const fail = (why: ListFailure) => {
      setData(null)
      setFailure(why)
      setBusy(false)
    }
    setBusy(true)
    try {
      const r = await read()
      if (!current()) return
      if (r === 'mismatch' || !r.ok) return fail('failed')
      setData({ value: r.value, at: new Date() })
      setFailure(null)
      setBusy(false)
    } catch (e) {
      if (!current()) return
      if (e instanceof ReasonDeclinedError) return fail('reason')
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      fail(e instanceof ForbiddenError ? 'denied' : 'failed')
    }
  }, [alive, env, read])
  useEffect(() => {
    const gen = generation
    void (async () => {
      await load()
    })()
    return () => {
      gen.current++
    }
  }, [load])
  return { data, busy, failure, load }
}

type FrameProps<T> = {
  title: string
  titleId: string
  who?: ReactNode
  headText: string
  rereadLabel: string
  loadingText: string
  failedText: string
  emptyText: string
  caption: string
  columns: Column<T>[]
  rows: readonly T[] | null
  rowKey: (row: T) => string
  rowLabel: (row: T) => string
  at: Date | null
  busy: boolean
  failure: ListFailure | null
  onReread: () => void
  onOpen: (row: T) => void
  /** 帯に出す、選んだ行の識別。 */
  band: (row: T) => ReactNode
  /** 先頭の行を選んでおく（この患者の処方箋だけ。患者が1人なので、取り違える別の患者の行がない）。 */
  selectFirst?: boolean
  footer?: ReactNode
}

/** 一覧の型の器：見出しの行 → 知らせ → 一覧（この区画だけスクロール）→ 選んだ行の帯。 */
function ListFrame<T>(p: FrameProps<T>) {
  const [chosen, setChosen] = useState<string | null>(null)
  const rows = p.rows ?? []
  const selected = rows.find((r) => p.rowKey(r) === chosen) ?? (p.selectFirst === true && chosen === null ? (rows.at(0) ?? null) : null)

  // 開いたとき、押したボタンが前の画面と一緒に消えていれば見出しに置く（UI-7-6。17.14）。左の列から開いたときは、押した項目が残るので動かさない。
  // 先頭の行を選んでおく一覧では、行が届いたら選んである行へ移す。待つ間に職員がほかへ移っていれば動かさない。
  const titleRef = useRef<HTMLHeadingElement>(null)
  const listRef = useRef<HTMLDivElement>(null)
  const awaitingRow = useRef(false)
  useEffect(() => {
    if (document.activeElement !== null && document.activeElement !== document.body) return
    titleRef.current?.focus()
    awaitingRow.current = true
  }, [])
  const loaded = p.rows !== null
  const { selectFirst } = p
  useEffect(() => {
    if (!loaded || !awaitingRow.current) return
    awaitingRow.current = false
    // 表の中で Tab の止まる行＝選んである行。行がなければ見出しのまま
    if (selectFirst === true && document.activeElement === titleRef.current) listRef.current?.querySelector<HTMLElement>('tbody tr[tabindex="0"]')?.focus()
  }, [loaded, selectFirst])
  return (
    <section aria-labelledby={p.titleId} className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id={p.titleId} ref={titleRef} tabIndex={-1} className={styles.title}>
            {p.title}
          </h1>
          {p.who}
          {p.rows !== null && <span>{p.headText}</span>}
          <span role="status" className={`${styles.muted} ${styles.nowrap}`}>
            {p.busy ? '読み込んでいます…' : p.at === null ? '' : `${formatTime(p.at)} 時点の内容`}
          </span>
          <Button onClick={p.onReread}>{p.rereadLabel}</Button>
        </div>
        {p.failure !== null && (
          <div className={styles.listNotice}>
            {p.failure === 'reason' ? (
              <Notice kind="warning">この患者を開く理由を選んでいないため、処方箋を出していません。［{p.rereadLabel}］を押すと、理由を選べます。</Notice>
            ) : (
              <Notice kind="error">{p.failure === 'denied' ? DENIED : p.failedText}</Notice>
            )}
          </div>
        )}
        <div ref={listRef} className={styles.list}>
          {p.rows === null && p.busy && (
            <p role="status" className={styles.listMessage}>
              {p.loadingText}
            </p>
          )}
          {p.rows !== null && (
            <Table
              caption={p.caption}
              captionHidden
              columns={p.columns}
              rows={rows}
              rowKey={p.rowKey}
              rowLabel={p.rowLabel}
              emptyText={p.emptyText}
              selectedKey={selected === null ? null : p.rowKey(selected)}
              onSelect={(r) => setChosen(p.rowKey(r))}
              onRowFocus={(r) => setChosen(p.rowKey(r))}
              onOpen={p.onOpen}
            />
          )}
          {p.footer}
        </div>
        {p.rows !== null && rows.length > 0 && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            {selected === null ? <span>行を選んでいません。一覧の行を選んでください。</span> : p.band(selected)}
            <Button variant="primary" disabled={selected === null} onClick={() => selected !== null && p.onOpen(selected)}>
              処方箋の画面を開く
            </Button>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}

// ---- 処方箋の対応待ち（8.3） ----

const attentionColumns: Column<AttentionRow>[] = [
  { key: 'date', header: '受付の日', noWrap: true, sticky: true, cell: (r) => dateWithWeekday(r.serviceDate) },
  { key: 'number', header: '患者ID', noWrap: true, sticky: true, cell: (r) => <PatientNumber value={r.patientNumber} /> },
  { key: 'name', header: '氏名', sticky: true, cell: (r) => r.name },
  { key: 'kana', header: 'カナ', cell: (r) => r.nameKana },
  { key: 'birth', header: '生年月日', noWrap: true, cell: (r) => formatDate(r.birthDate) },
  { key: 'task', header: '対応', cell: (r) => <Tasks row={r} /> },
  {
    key: 'slips',
    header: '紙',
    cell: (r) =>
      r.slips.length === 0 ? (
        '―'
      ) : (
        <span className={styles.cell}>
          {r.slips.map((s) => (
            <span key={s.slipId}>
              第{s.issueNumber}回　交付：{handoverText(s.handover)}
            </span>
          ))}
        </span>
      ),
  },
  { key: 'at', header: '古くなった時刻', noWrap: true, cell: (r) => (r.outdatedAt === null ? '―' : formatDateTime(r.outdatedAt)) },
]

export type OpenAttention = OpenSlips & { readonly patientId: PatientId; readonly identity: string; readonly name: string }

export function SlipAttentionScreen({ onOpen, onLoaded }: { onOpen: (target: OpenAttention) => void; onLoaded: () => void }) {
  // 一覧を読むたびに、左の列の件数も読み直す（一覧と件数を食い違わせない）
  const read = useCallback(async () => {
    const r = await getAttention()
    onLoaded()
    return r
  }, [onLoaded])
  const { data, busy, failure, load } = useList(read)
  const rows = data?.value ?? null
  return (
    <ListFrame
      title="処方箋の対応待ち"
      titleId="slip-attention-title"
      headText={`${rows?.length ?? 0}件（前の日を含む）`}
      rereadLabel="一覧を読み直す"
      loadingText="処方箋の対応待ちを読み込んでいます…"
      failedText="処方箋の対応待ちを読み込めませんでした。［一覧を読み直す］を押してください。"
      emptyText="処方箋の対応待ちはありません。"
      caption="処方箋の対応待ち。↑↓ で行を選び、Enter で処方箋の画面を開きます"
      columns={attentionColumns}
      rows={rows}
      rowKey={(r) => r.prescriptionId}
      rowLabel={(r) => `受付の日 ${dateWithWeekday(r.serviceDate)}　患者ID ${formatPatientNumber(r.patientNumber)}　${r.name}　${tasksText(r)}`}
      at={data?.at ?? null}
      busy={busy}
      failure={failure}
      onReread={() => void load()}
      onOpen={(r) =>
        onOpen({
          patientId: r.patientId,
          name: r.name,
          identity: `患者ID ${formatPatientNumber(r.patientNumber)}　${r.name}（${r.nameKana}）　${formatDate(r.birthDate)}`,
          encounterId: r.encounterId,
          prescriptionId: r.prescriptionId,
        })
      }
      band={(r) => (
        <>
          <span>
            患者ID <PatientNumber value={r.patientNumber} />
          </span>
          <span className={styles.strong}>{r.name}</span>
          <span>{r.nameKana}</span>
          <span className={styles.nowrap}>{formatDate(r.birthDate)}</span>
          <span className={styles.nowrap}>受付の日 {dateWithWeekday(r.serviceDate)}</span>
        </>
      )}
    />
  )
}

// ---- この患者の処方箋（8.4） ----

const rxText = (r: PatientSlipRow) => prescriptionTarget(r).replace(/^処方 /, '')
const lastSlipText = (r: PatientSlipRow) =>
  r.lastSlip === null ? 'まだ発行していません' : `第${r.lastSlip.issueNumber}回　発行 ${shortDateTime(r.lastSlip.issuedAt)}　${r.lastSlip.slipLabel}`

export function PatientSlipsScreen({
  patient,
  accessReason,
  askReason,
  today,
  onOpen,
}: {
  patient: PatientDetail
  accessReason: AccessReason | null
  /** 開く理由を選ばせる窓（枠が持つ）。開いた後に今日の受付が取消された・日付が変わったとき（17.6・17.13）。 */
  askReason: () => Promise<AccessReason | null>
  today: string
  onOpen: (target: OpenSlips) => void
}) {
  const { patientId } = patient
  const alive = useAlive()
  const { withReason } = useWithReason(accessReason, askReason, alive)
  const read = useCallback(async () => {
    const r = await withReason((reason) => getPatientSlips(patientId, reason))
    // 開いている患者のものでない応答は出さない（HZ-006）
    return r.ok && r.value.patientId !== patientId ? ('mismatch' as const) : r
  }, [patientId, withReason])
  const { data, busy, failure, load } = useList(read)
  const acceptedText = (r: PatientSlipRow) => `${dateWithWeekday(r.serviceDate)} ${formatTime(r.acceptedAt)}`
  const columns: Column<PatientSlipRow>[] = [
    {
      key: 'accepted',
      header: '受付',
      noWrap: true,
      sticky: true,
      cell: (r) => (
        <>
          {acceptedText(r)}
          {r.serviceDate === today && '　本日'}
        </>
      ),
    },
    { key: 'department', header: '診療科', cell: (r) => r.departmentName ?? '―' },
    { key: 'physician', header: '担当医', cell: (r) => r.attendingPhysician?.displayName ?? '―' },
    { key: 'rx', header: '処方', noWrap: true, cell: rxText },
    { key: 'last', header: '最後の紙', cell: lastSlipText },
    { key: 'status', header: '紙の状態', cell: (r) => (r.lastSlip === null ? '―' : slipStatusText(r.lastSlip.status, null)) },
    { key: 'handover', header: '交付', noWrap: true, cell: (r) => (r.lastSlip === null ? '―' : handoverText(r.lastSlip.handover)) },
    { key: 'task', header: '対応', cell: (r) => <Tasks row={r} /> },
  ]
  return (
    <ListFrame
      title="この患者の処方箋"
      titleId="patient-slips-title"
      who={
        <span>
          <strong>{patient.name}</strong>（患者ID <PatientNumber value={patient.patientNumber} />）
        </span>
      }
      headText=""
      rereadLabel="読み直す"
      loadingText="この患者の処方箋を読み込んでいます…"
      failedText="この患者の処方箋を読み込めませんでした。［読み直す］を押してください。"
      emptyText="この患者に、処方箋を刷る処方はありません。"
      caption="この患者の処方箋（受付の新しい順）。↑↓ で行を選び、Enter で処方箋の画面を開きます"
      columns={columns}
      rows={data?.value.rows ?? null}
      rowKey={(r) => r.prescriptionId}
      rowLabel={(r) => `${acceptedText(r)} 受付　処方 ${rxText(r)}　${lastSlipText(r)}　${tasksText(r)}`}
      at={data?.at ?? null}
      busy={busy}
      failure={failure}
      onReread={() => void load()}
      onOpen={onOpen}
      selectFirst
      band={(r) => (
        <span className={styles.strong}>
          選んだ行：{acceptedText(r)} 受付　{r.departmentName ?? '診療科なし'}　{r.attendingPhysician === null ? '担当医なし' : `担当 ${r.attendingPhysician.displayName ?? '不明な職員'}`}　処方 {rxText(r)}
        </span>
      )}
      footer={data?.value.truncated === true && <p className={styles.listMessage}>新しい受付から50件を出しています。それより前は出していません。</p>}
    />
  )
}
