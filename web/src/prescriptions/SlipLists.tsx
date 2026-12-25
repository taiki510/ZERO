// 処方箋の一覧2つ（docs/specs/prescription-slips.md 17.9・17.9a。一覧の型。見本 ps-reception.html・ps-patient.html）。
// - 処方箋の対応待ち：受付の日をまたいで、古い紙の始末と刷り待ちが残っている処方。患者を開かずに気づくための画面。
// - この患者の処方箋：開いている患者の、前の日を含む受付の処方。患者が紙をなくしたときの再発行の入口。
// どちらも書き込みをせず、選んだ行の患者・受付・処方の処方箋の画面（PS）を開くだけ。患者の組は応答の行の中のまま出す（HZ-006・HZ-561）。
import { useCallback } from 'react'
import { type AccessReason, type PatientDetail, type PatientId } from '../patients/api'
import { formatDate, formatDateTime, formatPatientNumber, formatTime, Mark, PatientNumber, type Column } from '../ui'
import { ListFrame } from './ListFrame'
import { getAttention, getPatientSlips, type AttentionRow, type PatientSlipRow } from './slipsApi'
import { useAlive, useWithReason } from './slipFlow'
import { dateWithWeekday, prescriptionTarget, shortDateTime, slipStatusText } from './slipText'
import { useList } from './useList'
import styles from './Slips.module.css'

export type OpenSlips = { readonly encounterId: string; readonly prescriptionId: string }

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
      openLabel="処方箋の画面を開く"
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
      openLabel="処方箋の画面を開く"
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
