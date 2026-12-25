// 診察画面の参照の面「栄養指導」（docs/specs/nutrition-records.md 15.10。見本 design/mocks/ng-exam.html）。
// - 並びを読むのは、診察画面を開いたとき（タブの件数のため）・タブを開いたとき・［読み直す］・［読んだ］と取消の確かめの後だけ。
//   閲覧の記録が残る読みなので、自動では読み直さない（7.7）。記録の中身は、タブを開くまで読まない。
// - 開いているのは1件だけ。はじめは、札で選んだもの → 取消（未確かめ） → 未読 → いちばん新しいもの（HZ-517）。
// - SOAP へ写す操作・栄養指導を書く操作は置かない（前書きの8）。
import { useEffect, useRef, useState } from 'react'
import type { PatientDetail } from '../patients/api'
import { fetchRecordHistory, noHistoryFilter, type HistoryNutritionRecord } from '../records/api'
import { Button, formatDate, formatDateOf, formatDateTime, formatTime, Notice, StateLabel, ZeroLook } from '../ui'
import styles from './nutrition.module.css'
import { ReaderActions, ReaderCard } from './ReaderCard'
import { ReadStateLabel } from './RecordParts'
import { isUnread, needsAttention, staffName } from './text'
import { failureTextOf, useRead } from './useReads'
import { useRecordReader } from './useRecordReader'

/** 札の［記録を読む］で選んだ記録。n は押した回（同じ記録をもう一度押しても開き直す）。 */
export type NutritionPick = { readonly recordId: string; readonly n: number }

type Props = {
  patient: PatientDetail
  accessReason: string | null
  /** 開いている受付の診療日（YYYY-MM-DD）。「本日」の組は、参照の面のほかのタブと同じく、この受付の日で決める（端末の時計で決めない）。 */
  serviceDate: string
  /** このタブが選ばれているか。選ばれるまで、記録の中身を読まない。 */
  active: boolean
  /** タブを開くたびに増える。並びと開いている記録を読み直す。 */
  openCount: number
  pick: NutritionPick | null
  /** 知らせる件数（未読・訂正あり・取消の未確かめ）。読む前・読めないときは null（「0件」と読ませない）。 */
  onAttention: (count: number | null) => void
  /** ［読んだ］・取消の確かめの後（依頼の札を読み直す）。 */
  onChanged: () => void
}

/** はじめに開く1件：取消（未確かめ） → 未読 → いちばん新しいもの。rows は新しい順。 */
const firstToOpen = (rows: readonly HistoryNutritionRecord[]): string | null =>
  (rows.find((r) => r.readState === 'voided_unacknowledged') ?? rows.find((r) => isUnread(r.readState)) ?? rows[0])?.recordId ?? null

export function NutritionReferenceTab({ patient, accessReason, serviceDate, active, openCount, pick, onAttention, onChanged }: Props) {
  const id = patient.patientId
  const { read, reload } = useRead(
    `reference:${id}`,
    () => fetchRecordHistory(id, accessReason, { ...noHistoryFilter, recordType: 'nutrition_guidance', includeVoided: true }),
    (h) => h.patientId === id && h.nutritionRecords.every((r) => r.patientId === id),
  )
  // 下書きは管理栄養士の書きかけなので並べない（サーバーも書き手だけに返す）
  const rows = read.kind === 'ok' ? read.value.nutritionRecords.filter((r) => r.status === 'finalized').sort((a, b) => Date.parse(b.clinicalAt) - Date.parse(a.clinicalAt)) : null
  const count = rows === null ? null : rows.filter((r) => needsAttention(r.readState)).length

  const [opened, setOpened] = useState<{ recordId: string; n: number } | null>(null)
  const [seenPick, setSeenPick] = useState(0)
  const [seenOpen, setSeenOpen] = useState(openCount)
  if (pick !== null && pick.n !== seenPick) {
    setSeenPick(pick.n)
    setOpened((o) => ({ recordId: pick.recordId, n: (o?.n ?? 0) + 1 }))
    setSeenOpen(openCount)
  } else if (openCount !== seenOpen) {
    setSeenOpen(openCount)
    setOpened((o) => (o === null ? o : { ...o, n: o.n + 1 }))
  } else if (active && opened === null && rows !== null) {
    const first = firstToOpen(rows)
    if (first !== null) setOpened({ recordId: first, n: 1 })
  }

  useEffect(() => {
    onAttention(count)
  }, [count, onAttention])

  const firstCount = useRef(openCount)
  useEffect(() => {
    if (openCount === firstCount.current) return
    firstCount.current = openCount
    void reload()
  }, [openCount, reload])

  const openRef = useRef<HTMLLIElement>(null)
  const [focusN, setFocusN] = useState(0)
  // ［開く］は、押すとその行ごと札に替わる。フォーカスを札に移す（UI-7-6）
  useEffect(() => {
    if (focusN > 0) openRef.current?.focus()
  }, [focusN])
  const open = (recordId: string) => {
    setOpened((o) => ({ recordId, n: (o?.n ?? 0) + 1 }))
    setFocusN((n) => n + 1)
  }
  const reader = (recordId: string) => (
    <OpenRecord
      key={`${recordId}:${opened?.n ?? 0}`}
      patientId={id}
      recordId={recordId}
      accessReason={accessReason}
      onChanged={() => {
        void reload()
        onChanged()
      }}
    />
  )
  const today = formatDate(serviceDate)
  const groups = [
    { name: '本日', rows: (rows ?? []).filter((r) => formatDateOf(r.clinicalAt) === today) },
    { name: '前回から', rows: (rows ?? []).filter((r) => formatDateOf(r.clinicalAt) !== today) },
  ]
  return (
    <ZeroLook>
      <div className={styles.refTab}>
        <div className={styles.cardHead}>
          <span role="status" className={styles.sub}>
            {read.kind === 'loading' ? '栄養指導の記録を読み込んでいます…' : read.kind === 'ok' ? `${formatTime(read.at)} 時点の内容` : ''}
          </span>
          <Button
            variant="quiet"
            onClick={() => {
              void reload()
              setOpened((o) => (o === null ? o : { ...o, n: o.n + 1 }))
            }}
          >
            読み直す
          </Button>
        </div>
        {read.kind !== 'loading' && read.kind !== 'ok' && <Notice kind="error">{failureTextOf(read, '栄養指導の記録を読み込めませんでした')}</Notice>}
        {rows !== null && rows.length === 0 && opened === null && <p>この患者の栄養指導の記録は、まだありません。</p>}
        {active && opened !== null && read.kind !== 'loading' && !(rows ?? []).some((r) => r.recordId === opened.recordId) && reader(opened.recordId)}
        {groups.map(
          (g) =>
            g.rows.length > 0 && (
              <section key={g.name} aria-label={g.name}>
                <h3 className={styles.sub}>{g.name}</h3>
                <ul className={styles.refRows}>
                  {g.rows.map((r) =>
                    active && r.recordId === opened?.recordId ? (
                      <li key={r.recordId} ref={openRef} tabIndex={-1}>
                        {reader(r.recordId)}
                      </li>
                    ) : (
                      <li key={r.recordId} className={styles.refRow}>
                        <span className={styles.line}>
                          <span>{formatDateTime(r.clinicalAt)}</span>
                          <RowState row={r} />
                          <span>{staffName(r.author)}</span>
                        </span>
                        <Button aria-label={`開く　${formatDateTime(r.clinicalAt)}　${staffName(r.author)}`} onClick={() => open(r.recordId)}>
                          開く
                        </Button>
                      </li>
                    ),
                  )}
                </ul>
              </section>
            ),
        )}
      </div>
    </ZeroLook>
  )
}

function RowState({ row }: { row: HistoryNutritionRecord }) {
  if (row.readState !== null) return <ReadStateLabel state={row.readState} />
  if (row.voiding !== null) return <StateLabel kind="voided" />
  return row.versionNumber >= 2 ? <StateLabel kind="corrected">{`訂正あり（第${row.versionNumber}版）`}</StateLabel> : <StateLabel kind="confirmed" />
}

/** 開いている1件。中身は NV の札と同じで、最後に［読んだ］を置く。 */
function OpenRecord({ patientId, recordId, accessReason, onChanged }: { patientId: string; recordId: string; accessReason: string | null; onChanged: () => void }) {
  const reader = useRecordReader(patientId, recordId, accessReason, onChanged)
  return (
    <>
      <ReaderCard reader={reader} />
      <div className={styles.under}>
        <ReaderActions reader={reader} primary={false} />
      </div>
    </>
  )
}
