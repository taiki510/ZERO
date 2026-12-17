// X.参照「検査結果」（LX。lab-results-review.md 13.3。見本 design/mocks/lab-exam.html）。診察画面の参照の面のタブの中身。
// タブを開くたびに「開く報告」を決め直す（前に開いていた報告を引き継がない）：未確認の報告があれば、検査会社の緊急の印を含むもの → 採取日の古い順
// → 報告日の古い順の先頭。なければ採取日がいちばん新しい報告。
// 確認済みにする操作は、開いた報告の見出しにだけ置く（UI-5-9）。確認の後も同じ報告を開いたままにする（次の未確認の報告へ自動で移らない）。
// LX から LR へ移るボタンは置かない（13.2）。「項目ごと」の見方と、報告の並びの上の件数の行は、この PR では作っていない（PR 本文の「確かめていないこと」）。
import { useCallback, useEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, formatTime, Notice } from '../ui'
import type { LabReportSummary, LabValue } from './api'
import { BlockedMarkText, ConfirmDialog, ReportView, ReviewStateLabel, type ConfirmOutcome } from './LabReport'
import { chooseForExam, doneText } from './labText'
import { useLabResults } from './useLabResults'
import styles from './labResults.module.css'

function todayIso(): string {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
}

function marks(r: LabReportSummary): string {
  const list = [r.hasUrgentFlag ? '検査会社の緊急の印あり' : null, r.hasOutOfReference ? '基準範囲外あり' : null].filter((x) => x !== null)
  return list.length > 0 ? list.join('・') : r.blockedCorrection !== null ? '' : '印なし'
}

type Props = {
  patient: PatientDetail
  session?: Session
  canConfirm: boolean
  /** タブを開いた回数。変わるたびに読み直し、開く報告を 13.3 の決め方で選び直す（前に開いていた報告を引き継がない）。 */
  openCount?: number
  /** タブの名前に出す未確認の件数（7.1 の pendingCount。読めなければ null）。 */
  onPendingCount?: (count: number | null) => void
}

export function LabResultsExam({ patient, canConfirm, openCount, onPendingCount }: Props) {
  const { table, detail, openReportId, openReport, reload } = useLabResults(patient.patientId, undefined, chooseForExam)
  const [confirming, setConfirming] = useState(false)
  const [notice, setNotice] = useState<{ kind: 'done' | 'warning' | 'error'; text: string } | null>(null)
  const [readOnly, setReadOnly] = useState(false)
  const handledOpen = useRef(openCount)

  useEffect(() => {
    if (openCount === handledOpen.current) return
    handledOpen.current = openCount
    void (async () => {
      setNotice(null)
      await reload(null)
    })()
  }, [openCount, reload])

  useEffect(() => {
    if (onPendingCount === undefined) return
    if (table.kind === 'ok') onPendingCount(table.table.pendingCount)
    else if (table.kind === 'error') onPendingCount(null)
  }, [table, onPendingCount])

  const [shownFor, setShownFor] = useState(patient.patientId)

  // 患者が変わったら、知らせ・窓を閉じる（前の患者の知らせを残さない）。
  if (shownFor !== patient.patientId) {
    setShownFor(patient.patientId)
    setConfirming(false)
    setNotice(null)
    setReadOnly(false)
  }

  const previous = useCallback(
    (v: LabValue) => {
      if (table.kind !== 'ok' || detail.kind !== 'ok') return []
      const series = table.table.series.find((s) => s.itemCode === v.itemCode && s.unit === v.unit)
      if (series === undefined) return []
      const current = detail.detail
      return series.points
        .filter((p) => p.reportId !== current.reportId && p.collectedOn <= current.collectedOn)
        .sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
        .slice(0, 2)
        .map((p) => ({
          valueText: p.valueText,
          unit: p.unit,
          collectedOn: p.collectedOn,
          mark: p.blockedCorrection !== null ? '取り込めていない訂正あり' : p.correctionState === 'corrected' ? '訂正あり' : null,
        }))
    },
    [table, detail],
  )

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
  const reports = [...table.table.reports].sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
  if (reports.length === 0) return <p className={styles.muted}>この患者の検査結果はありません。</p>
  const today = todayIso()
  // 取り込めていない訂正の件数の行（13.3。期間によらず、報告の並びの上に注意の形で。採取日を3件まで）。
  const blocked = [...table.table.reports].filter((r) => r.blockedCorrection !== null).sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
  return (
    <div className={styles.root}>
      <div className={styles.toolbar}>
        <span>見方：報告ごと</span>
        <span className={styles.spacer} />
        <span className={styles.muted}>{formatTime(table.at.toISOString())} 時点</span>
        <Button variant="quiet" onClick={() => void reload(openReportId)}>
          読み直す
        </Button>
      </div>
      {blocked.length > 0 && (
        <p className={styles.caution}>
          取り込めていない訂正あり {blocked.length}件（
          {blocked.slice(0, 3).map((r, i) => (
            <span key={r.reportId}>
              {i > 0 && '、'}
              <button type="button" className={styles.colButton} onClick={() => void openReport(r.reportId)}>
                {formatDate(r.collectedOn).slice(5)}
              </button>
            </span>
          ))}
          {blocked.length > 3 && `、ほか${blocked.length - 3}件`}）
        </p>
      )}
      <ul className={styles.reportList} aria-label="報告の並び">
        {reports.map((r) => (
          <li key={r.reportId}>
            <button
              type="button"
              className={styles.reportRow}
              aria-current={r.reportId === openReportId}
              onClick={() => {
                setNotice(null)
                void openReport(r.reportId)
              }}
            >
              <span>{r.reportId === openReportId ? '選択中' : ''}</span>
              <span>{formatDate(r.collectedOn)}</span>
              <ReviewStateLabel state={r.reviewState} />
              {r.blockedCorrection !== null && <BlockedMarkText />}
              <span className={styles.muted}>{marks(r)}</span>
            </button>
          </li>
        ))}
      </ul>
      {detail.kind === 'loading' && <p className={styles.muted}>検査結果を読み込んでいます…</p>}
      {detail.kind === 'error' && <Notice kind="error">{detail.text}</Notice>}
      {detail.kind === 'ok' && (
        <ReportView
          detail={detail.detail}
          when={detail.detail.collectedOn === today ? '本日' : '前回'}
          canConfirm={canConfirm && !readOnly}
          onConfirm={() => setConfirming(true)}
          previous={previous}
          notice={notice}
        />
      )}
      {confirming && detail.kind === 'ok' && <ConfirmDialog patient={patient} detail={detail.detail} onCancel={() => setConfirming(false)} onDone={onDone} />}
    </div>
  )
}
