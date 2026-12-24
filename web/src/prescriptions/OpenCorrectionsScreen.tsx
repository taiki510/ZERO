// 処方の訂正の下書きの一覧（docs/specs/prescriptions-ui.md 14.9。見本 design/mocks/pc-open-list.html。HZ-141）。
// 自分が書いて、確定も破棄もしていない処方の訂正の下書きを、受付の日をまたいで出す。医師だけが使う。
// 書き込みはしない。中身を見ずに閉じさせないため、確定・破棄のボタンは置かず、［診察画面を開く］でその下書きのカードへ進む。
// 患者の識別情報を返す口なので、時間ごとの自動の読み直しはしない。
import { useCallback } from 'react'
import { type PatientId } from '../patients/api'
import { formatBirth } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { formatPatientNumber, PatientNumber, StateLabel, type Column } from '../ui'
import { fetchOpenCorrections, type OpenCorrection } from './api'
import { ListFrame } from './ListFrame'
import { dateWithWeekday, shortDateTime } from './slipText'
import { useList } from './useList'
import styles from './Slips.module.css'

export type OpenCorrectionTarget = { readonly patientId: PatientId; readonly identity: string; readonly name: string; readonly encounterId: string; readonly prescriptionId: string }

const correctionText = (r: OpenCorrection) => `訂正の下書き（第${r.versionNumber}版）`

export function OpenCorrectionsScreen({ today, onOpen, onCount }: { today: string; onOpen: (target: OpenCorrectionTarget) => void; onCount: (count: number | 'error') => void }) {
  // 読んだ結果を左の列の件数にもそのまま当てる（同じ口を2回読まず、一覧と件数を食い違わせない）
  const read = useCallback(async () => {
    try {
      const r = await fetchOpenCorrections()
      onCount(r.ok ? r.value.length : 'error')
      return r
    } catch (e) {
      onCount('error')
      throw e
    }
  }, [onCount])
  const { data, busy, failure, load } = useList(read)
  const rows = data?.value ?? null
  const birth = (r: OpenCorrection) => formatBirth(r.birthDate, r.age)
  const columns: Column<OpenCorrection>[] = [
    {
      key: 'date',
      header: '受付の日',
      noWrap: true,
      sticky: true,
      cell: (r) => (
        <>
          {dateWithWeekday(r.serviceDate)}
          {r.serviceDate === today && '　本日'}
        </>
      ),
    },
    { key: 'number', header: '患者ID', noWrap: true, sticky: true, cell: (r) => <PatientNumber value={r.patientNumber} /> },
    {
      key: 'name',
      header: '氏名',
      sticky: true,
      cell: (r) => (
        <>
          {r.name}
          <RowIdentityMarks row={{ hasSameKana: r.hasSameKana, hasActiveIdentityLink: false }} />
        </>
      ),
    },
    { key: 'kana', header: 'カナ', cell: (r) => r.nameKana },
    { key: 'birth', header: '生年月日（年齢）', noWrap: true, cell: birth },
    { key: 'correction', header: '訂正', noWrap: true, cell: (r) => <StateLabel kind="draft">{correctionText(r)}</StateLabel> },
    { key: 'at', header: '書き始めた時刻', noWrap: true, cell: (r) => shortDateTime(r.createdAt) },
  ]
  return (
    <ListFrame
      title="処方の訂正の下書き"
      titleId="open-corrections-title"
      headText={`${rows?.length ?? 0}件（前の日の受付を含む。あなたが書いたもの）`}
      rereadLabel="一覧を読み直す"
      loadingText="処方の訂正の下書きを読み込んでいます…"
      failedText="処方の訂正の下書きを読み込めませんでした。［一覧を読み直す］を押してください（下書きがないという意味ではありません）。"
      emptyText="確定も破棄もしていない処方の訂正はありません。"
      lead={
        rows !== null &&
        rows.length > 0 && <p className={styles.listMessage}>確定も破棄もしていない訂正です。今の処方は訂正する前の内容のままで、会計連携の送信と処方箋の印刷は止まっています。</p>
      }
      caption="処方の訂正の下書き（古い順）。↑↓ で行を選び、Enter で診察画面を開きます"
      columns={columns}
      rows={rows}
      rowKey={(r) => r.prescriptionId}
      rowLabel={(r) => `受付の日 ${dateWithWeekday(r.serviceDate)}　患者ID ${formatPatientNumber(r.patientNumber)}　${r.name}　${correctionText(r)}`}
      at={data?.at ?? null}
      busy={busy}
      failure={failure}
      onReread={() => void load()}
      openLabel="診察画面を開く"
      onOpen={(r) =>
        onOpen({
          patientId: r.patientId,
          name: r.name,
          identity: `患者ID ${formatPatientNumber(r.patientNumber)}　${r.name}（${r.nameKana}）　${birth(r)}`,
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
          <span className={styles.nowrap}>{birth(r)}</span>
          <span className={styles.nowrap}>
            受付の日 {dateWithWeekday(r.serviceDate)}
            {r.serviceDate !== today && '（本日ではありません）'}
          </span>
        </>
      )}
    />
  )
}
