// 栄養指導の記録・未読（NU1。docs/specs/nutrition-records.md 15.8。見本 design/mocks/ng-unread.html）。自分が依頼した記録だけが出る。
// 一覧に［読んだ］は置かない（中身を読まずに外させない。前書きの6）。自動では読み直さない（患者ごとに閲覧の記録が残る読みのため）。
import { useEffect, useRef, useState } from 'react'
import { type IdentityRow } from '../patients/api'
import { identityText } from '../patients/env'
import { sexLabels } from '../patients/format'
import type { PatientId } from '../patients/patientId'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { formatServiceDate } from '../reception/format'
import { Button, formatDate, formatDateOf, formatDateTime, formatTime, Notice, PatientNumber, Table, ZeroLook, type Column } from '../ui'
import { fetchUnread, type UnreadRow } from './api'
import styles from './nutrition.module.css'
import { ReadStateLabel } from './RecordParts'
import { formText, minutesText, staffName } from './text'
import { failureTextOf, useRead } from './useReads'

export type OpenNutritionRecord = { readonly patientId: PatientId; readonly identity: string; readonly name: string; readonly recordId: string }

type Props = {
  onOpen: (target: OpenNutritionRecord) => void
  /** 一覧を読めたとき（左の列の件数を読み直す）。 */
  onLoaded: () => void
}

/** 取消（未確かめ）を先頭に集める。ほかは API の並び（確定の新しい順）のまま。 */
const inOrder = (rows: readonly UnreadRow[]): UnreadRow[] => [...rows.filter((r) => r.state === 'voided_unacknowledged'), ...rows.filter((r) => r.state !== 'voided_unacknowledged')]

const Two = ({ first, second }: { first: React.ReactNode; second: React.ReactNode }) => (
  <span>
    {first}
    <span className={styles.row2}>{second}</span>
  </span>
)

export function NutritionUnreadScreen({ onOpen, onLoaded }: Props) {
  const { read, reload } = useRead('unread', fetchUnread, () => true)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    if (document.activeElement === null || document.activeElement === document.body) headingRef.current?.focus()
  }, [])
  const readOk = read.kind === 'ok'
  const loaded = useRef(onLoaded)
  useEffect(() => {
    loaded.current = onLoaded
  })
  useEffect(() => {
    if (readOk) loaded.current()
  }, [readOk])

  const rows = read.kind === 'ok' ? inOrder(read.value.items) : []
  const selected = rows.find((r) => r.recordId === selectedId) ?? null
  const count = (state: string) => rows.filter((r) => r.state === state).length
  const open = (r: UnreadRow) => onOpen({ patientId: r.patient.patientId, identity: identityText(r.patient), name: r.patient.name, recordId: r.recordId })

  const columns: Column<UnreadRow>[] = [
    { key: 'state', header: '状態', noWrap: true, sticky: true, cell: (r) => <ReadStateLabel state={r.state} /> },
    { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, cell: (r) => <PatientNumber value={r.patient.patientNumber} /> },
    { key: 'name', header: '氏名（カナ）', sticky: true, cell: (r) => <Name row={r.patient} /> },
    { key: 'birth', header: '生年月日', noWrap: true, cell: (r) => <Two first={formatDate(r.patient.birthDate)} second={`（満${r.patient.age}歳）`} /> },
    { key: 'sex', header: '性別', noWrap: true, cell: (r) => sexLabels[r.patient.sex] },
    {
      key: 'guidance',
      header: '指導した日',
      noWrap: true,
      cell: (r) => <Two first={`${formatServiceDate(formatDateOf(r.clinicalAt).replaceAll('/', '-'))} ${formatTime(r.clinicalAt)}`} second={`${minutesText(r.guidanceMinutes)}　${formText(r.guidanceForm)}`} />,
    },
    {
      key: 'author',
      header: '書いた管理栄養士',
      noWrap: true,
      cell: (r) => <Two first={staffName(r.author)} second={r.voidedAt !== null ? `${formatDateTime(r.voidedAt)} 取消` : `${formatDateTime(r.finalizedAt)} 確定${r.versionNumber >= 2 ? `（第${r.versionNumber}版）` : ''}`} />,
    },
  ]

  return (
    <ZeroLook>
      <section className={styles.screen} aria-labelledby="nutrition-unread-title">
        <div className={styles.head}>
          <h1 id="nutrition-unread-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            栄養指導の記録・未読
          </h1>
          <span>{read.kind === 'ok' ? `取消（未確かめ） ${count('voided_unacknowledged')}件・訂正あり（未読） ${count('unread_corrected')}件・未読 ${count('unread')}件` : '件数 ―'}</span>
          <span role="status" className={styles.sub}>
            {read.kind === 'loading' ? '読み込んでいます…' : read.kind === 'ok' ? `${formatTime(read.at)} 時点の内容` : ''}
          </span>
          <Button onClick={() => void reload()}>一覧を読み直す</Button>
        </div>
        <div className={`${styles.pad} ${styles.listBody}`}>
          <p>あなたが出した依頼の記録だけが出ます。開いて［読んだ］を押すと一覧から外れます。</p>
          {read.kind !== 'loading' && read.kind !== 'ok' && <Notice kind="error">{read.kind === 'denied' ? failureTextOf(read, '') : '未読の一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。'}</Notice>}
          {read.kind === 'ok' && read.value.truncated && <Notice kind="warning">新しい 100件だけを出しています。読むと、続きが出ます。古い記録の取消（未確かめ）が、まだ出ていないことがあります。</Notice>}
          {read.kind === 'ok' && (
            <Table
              caption="栄養指導の記録・未読"
              captionHidden
              columns={columns}
              rows={rows}
              rowKey={(r) => r.recordId}
              rowLabel={(r) => identityText(r.patient)}
              emptyText="読んでいない栄養指導の記録はありません。"
              selectedKey={selectedId}
              isVoided={(r) => r.state === 'voided_unacknowledged'}
              onSelect={(r) => setSelectedId(r.recordId)}
              onOpen={open}
            />
          )}
        </div>
        {selected !== null && (
          <div className={styles.foot} role="region" aria-label="選んだ行の操作">
            <span>{identityText(selected.patient)}</span>
            <span className={styles.spacer} />
            <Button variant="primary" onClick={() => open(selected)}>
              患者を開いて記録を読む
            </Button>
          </div>
        )}
      </section>
    </ZeroLook>
  )
}

function Name({ row }: { row: IdentityRow }) {
  return (
    <span>
      {row.name}
      <span className={styles.row2}>{row.nameKana}</span>
      <RowIdentityMarks row={row} />
    </span>
  )
}
