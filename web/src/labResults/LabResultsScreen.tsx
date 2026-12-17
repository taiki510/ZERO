// 検査結果の画面（LR。lab-results-review.md 13.2。見本 design/mocks/lab-results.html）。患者の作業の中の画面で、左に時系列の表、右に開いた報告。
// 表は 7.1 の系列を行、報告（採取日）を列にし、値は届いた文字のまま出す（HZ-529）。列の見出しを押すと、その報告を右に開く。
// 開く報告は initialReportId（LP・時系列から渡す）。なければ採取日がいちばん新しい報告。グラフ（13.2 の「グラフ」）と期間の切り替えは、この PR では作っていない。
import { useCallback, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, formatTime, Notice } from '../ui'
import type { LabTable } from './api'
import { BlockedMarkText, ComparisonLabel, ConfirmDialog, ReportView, ReviewStateLabel, type ConfirmOutcome } from './LabReport'
import { doneText, newestReport } from './labText'
import { useLabResults } from './useLabResults'
import styles from './labResults.module.css'

type Props = {
  patient: PatientDetail
  session: Session
  canConfirm: boolean
  /** 開く報告（LP・時系列から渡す）。 */
  initialReportId?: string
}

export function LabResultsScreen({ patient, canConfirm, initialReportId }: Props) {
  const choose = useCallback(
    (table: LabTable) => (initialReportId !== undefined && table.reports.some((r) => r.reportId === initialReportId) ? initialReportId : newestReport(table)),
    [initialReportId],
  )
  const { table, detail, openReportId, openReport, reload } = useLabResults(patient.patientId, undefined, choose)
  const [confirming, setConfirming] = useState(false)
  const [notice, setNotice] = useState<{ kind: 'done' | 'warning' | 'error'; text: string } | null>(null)
  const [readOnly, setReadOnly] = useState(false)
  const [shownFor, setShownFor] = useState(patient.patientId)

  // 患者が変わったら、知らせ・窓を閉じる（前の患者の知らせを残さない）。
  if (shownFor !== patient.patientId) {
    setShownFor(patient.patientId)
    setConfirming(false)
    setNotice(null)
    setReadOnly(false)
  }

  const onDone = (o: ConfirmOutcome) => {
    setConfirming(false)
    if (o.kind === 'done') setNotice({ kind: 'done', text: doneText(o.at) })
    else {
      setNotice({ kind: o.level, text: o.text })
      if (o.readOnly === true) setReadOnly(true)
    }
    void reload(openReportId)
  }

  if (table.kind === 'loading') return <p className={styles.muted}>検査結果を読み込んでいます…</p>
  if (table.kind === 'error')
    return (
      <div className={styles.root}>
        <Notice kind="error">{table.text}</Notice>
        <Button onClick={() => void reload(null)}>読み直す</Button>
      </div>
    )
  const reports = [...table.table.reports].sort((a, b) => a.collectedOn.localeCompare(b.collectedOn))
  if (reports.length === 0) return <p className={styles.muted}>この患者の検査結果はありません。</p>
  return (
    <div className={styles.root}>
      <div className={styles.toolbar}>
        <h2>検査結果</h2>
        <span className={styles.muted}>未確認 {table.table.pendingCount}件</span>
        <span className={styles.spacer} />
        <span className={styles.muted}>{formatTime(table.at.toISOString())} 時点</span>
        <Button variant="quiet" onClick={() => void reload(openReportId)}>
          読み直す
        </Button>
      </div>
      <div className={styles.split}>
        <div className={styles.tableWrap}>
          <table className={styles.table} aria-label="検査結果の時系列">
            <thead>
              <tr>
                <th scope="col">項目</th>
                {reports.map((r) => (
                  <th key={r.reportId} scope="col" aria-current={r.reportId === openReportId}>
                    <button
                      type="button"
                      className={styles.colButton}
                      onClick={() => {
                        setNotice(null)
                        void openReport(r.reportId)
                      }}
                    >
                      {formatDate(r.collectedOn)}
                    </button>
                    <ReviewStateLabel state={r.reviewState} />
                    {r.blockedCorrection !== null && <BlockedMarkText />}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {table.table.series.map((s) => (
                <tr key={s.key}>
                  <th scope="row">
                    {s.itemName}
                    {s.unit !== '' ? `（${s.unit}）` : ''}
                    {s.otherUnits.length > 0 && <span className={styles.muted}> 単位が違う系列あり</span>}
                  </th>
                  {reports.map((r) => {
                    const p = s.points.find((x) => x.reportId === r.reportId)
                    return (
                      <td key={r.reportId} className={styles.cell}>
                        {p === undefined ? (
                          <span className={styles.quiet}>—</span>
                        ) : (
                          <>
                            <span className={styles.value}>{p.valueText}</span> <ComparisonLabel v={p} />
                            {p.labFlag !== '' && <span className={styles.muted}> 印 {p.labFlag}</span>}
                          </>
                        )}
                      </td>
                    )
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div>
          {detail.kind === 'loading' && <p className={styles.muted}>検査結果を読み込んでいます…</p>}
          {detail.kind === 'error' && <Notice kind="error">{detail.text}</Notice>}
          {detail.kind === 'ok' && (
            <ReportView detail={detail.detail} canConfirm={canConfirm && !readOnly} onConfirm={() => setConfirming(true)} notice={notice} />
          )}
        </div>
      </div>
      {confirming && detail.kind === 'ok' && <ConfirmDialog patient={patient} detail={detail.detail} onCancel={() => setConfirming(false)} onDone={onDone} />}
    </div>
  )
}
