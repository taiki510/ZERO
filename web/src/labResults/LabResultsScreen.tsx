// 検査結果の画面（LR。lab-results-review.md 13.2・13.6。見本 design/mocks/lab-results.html）。患者の作業の中の画面で、左に時系列の表、右に開いた報告。
// 表は 7.1 の系列を行、報告（採取日）を列にし、値は届いた文字のまま出す（HZ-529）。列の見出しを押すと、その報告を右に開く。
// 開く報告は initialReportId（LP・時系列から渡す）。なければ採取日がいちばん新しい報告。入口は、左の列の「開いている患者」の組の［検査結果］、
// 未確認の結果の一覧（LP）の［結果を開く］、過去の記録の行の［検査結果の画面で開く］（枠 Workspace が開く）。グラフ（13.6 の「グラフ」）と期間の切り替え
// （と、期間で絞ったときの空の文の［すべて］。13.9）はまだ作っていない（#534 の残り）。期間は今は絞らない（7.1 を from なしで読む）。
import { useCallback, useLayoutEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, formatTime, Notice, PatientNumber, StateLabel } from '../ui'
import type { LabPoint, LabTable } from './api'
import { BlockedMarkText, ConfirmDialog, notThisPatientText, ReportView, ReviewStateLabel, type ConfirmOutcome, type ReportNotice } from './LabReport'
import { correctionText, doneText, newestReport } from './labText'
import { useLabResults } from './useLabResults'
import styles from './labResults.module.css'

type Props = {
  patient: PatientDetail
  /** 受入テストの部品の形（使わない）。 */
  session?: Session
  canConfirm: boolean
  /** 患者を開いたときに選んだ開く理由（なければ null）。7.1・7.2 の読みに付ける（理由を求める設定で、予約・受付のない患者を読むため）。 */
  accessReason?: string | null
  /** 開く報告（LP・時系列から渡す）。 */
  initialReportId?: string
  /** 確認の結果が出た（左の列の件数を読み直す。13.5 の「確認の後」）。 */
  onReviewed?: () => void
  /** ［結び付けを確かめる］：この報告の画面（LM3）を開く（結び付け・取消ができる職員だけ。lab-results-import.md 13.8）。 */
  onCheckLink?: (reportId: string) => void
}

/**
 * 表のます（13.6）：値（届いた文字）、範囲外なら比べの枠のラベル、基準範囲がない数は「範囲なし」、文字の値は「比べていない」（範囲内には何も添えない）、
 * 検査会社の印、訂正（第N版）、その報告に取り込めていない訂正があれば注意の形の印（見出しに加えて、ますごとにも出す）。
 */
function Cell({ p }: { p: LabPoint }) {
  const correction = correctionText(p)
  return (
    <>
      <span className={styles.value}>{p.valueText}</span>
      {p.referenceComparison === 'above' && <span className={styles.outside}>基準範囲より上</span>}
      {p.referenceComparison === 'below' && <span className={styles.outside}>基準範囲より下</span>}
      {p.referenceComparison === 'not-compared' && <span className={styles.quiet}>{p.valueNumeric === null ? '比べていない' : '範囲なし'}</span>}
      {p.labFlag !== '' && <span>検査会社の印：{p.labFlag}</span>}
      {correction !== null && <StateLabel kind="corrected">{correction}</StateLabel>}
      {p.blockedCorrection !== null && <BlockedMarkText />}
    </>
  )
}

export function LabResultsScreen({ patient, canConfirm, accessReason = null, initialReportId, onReviewed, onCheckLink }: Props) {
  const choose = useCallback(
    (table: LabTable) => (initialReportId !== undefined && table.reports.some((r) => r.reportId === initialReportId) ? initialReportId : newestReport(table)),
    [initialReportId],
  )
  const { table, detail, openReportId, openReport, reload } = useLabResults(patient.patientId, undefined, choose, accessReason)
  const [confirming, setConfirming] = useState(false)
  const [notice, setNotice] = useState<ReportNotice | null>(null)
  const [sideNotice, setSideNotice] = useState<{ kind: 'warning' | 'error'; text: string } | null>(null)
  const [readOnly, setReadOnly] = useState(false)
  const [shownFor, setShownFor] = useState(patient.patientId)
  const shownPatient = useRef(patient.patientId)
  useLayoutEffect(() => {
    shownPatient.current = patient.patientId
  }, [patient.patientId])

  // 患者が変わったら、知らせ・窓を閉じる（前の患者の知らせを残さない）。
  if (shownFor !== patient.patientId) {
    setShownFor(patient.patientId)
    setConfirming(false)
    setNotice(null)
    setSideNotice(null)
    setReadOnly(false)
  }

  // 断られた知らせは、読み直しで報告が外れても消さない（LX と同じ。13.5）。
  const onDone = async (o: ConfirmOutcome) => {
    setConfirming(false)
    const requestedFor = patient.patientId
    if (o.kind === 'reread' && o.readOnly === true) setReadOnly(true)
    setNotice(null)
    setSideNotice(null)
    const outcome = await reload(openReportId)
    onReviewed?.()
    if (shownPatient.current !== requestedFor) return
    const gone = outcome === 'gone' ? notThisPatientText : ''
    if (o.kind === 'reread' && o.link === true) {
      setSideNotice({ kind: 'warning', text: `${o.text}${gone}` })
      return
    }
    const shown: ReportNotice =
      o.kind === 'done' ? { kind: 'done', text: doneText(o.at) } : o.kind === 'already' ? { kind: 'already' } : { kind: o.level, text: o.text }
    if (outcome === 'kept') {
      setNotice(shown)
      return
    }
    const text = shown.kind === 'already' ? 'この報告は、先に確認済みになっています。確認済みにしていません。' : shown.text
    setSideNotice({ kind: shown.kind === 'error' ? 'error' : 'warning', text: `${text}${gone}` })
  }

  const heading = (
    <h2>
      検査結果　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
    </h2>
  )
  if (table.kind === 'loading')
    return (
      <div className={styles.root}>
        {heading}
        <p className={styles.muted}>検査結果を読み込んでいます…</p>
      </div>
    )
  if (table.kind === 'error')
    return (
      <div className={styles.root}>
        {heading}
        {sideNotice !== null && <Notice kind={sideNotice.kind}>{sideNotice.text}</Notice>}
        <Notice kind="error">{table.text}</Notice>
        <Button onClick={() => void reload(null)}>読み直す</Button>
      </div>
    )
  const reports = [...table.table.reports].sort((a, b) => a.collectedOn.localeCompare(b.collectedOn))
  if (reports.length === 0)
    return (
      <div className={styles.root}>
        {heading}
        {sideNotice !== null && <Notice kind={sideNotice.kind}>{sideNotice.text}</Notice>}
        <p className={styles.muted}>この患者の検査結果はありません。</p>
      </div>
    )
  return (
    <div className={styles.root}>
      <div className={styles.toolbar}>
        {heading}
        <span className={styles.muted}>未確認 {table.table.pendingCount}件</span>
        <span className={styles.spacer} />
        <span className={styles.muted}>{formatTime(table.at.toISOString())} 時点</span>
        <Button
          variant="quiet"
          onClick={() => {
            // 読み直したら、前の確認の知らせを残さない（どの報告の知らせか分からなくなる。PR #874 の動作確認の推奨）
            setNotice(null)
            setSideNotice(null)
            void reload(openReportId)
          }}
        >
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
                        setSideNotice(null)
                        void openReport(r.reportId)
                      }}
                    >
                      {formatDate(r.collectedOn)}
                    </button>
                    <ReviewStateLabel state={r.reviewState} />
                    {r.corrected && <StateLabel kind="corrected">訂正あり</StateLabel>}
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
                    {s.otherUnits.length > 0 && <span className={styles.muted}> 単位が違う系列あり（{s.otherUnits.join('、')}）</span>}
                  </th>
                  {reports.map((r) => {
                    const p = s.points.find((x) => x.reportId === r.reportId)
                    return (
                      <td key={r.reportId}>
                        {/* flex は td でなく中の div に置く（td を flex にすると表の列から外れ、値が1列目に縦に積まれる） */}
                        <div className={styles.cell}>{p === undefined ? <span className={styles.quiet}>―</span> : <Cell p={p} />}</div>
                      </td>
                    )
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div>
          {sideNotice !== null && <Notice kind={sideNotice.kind}>{sideNotice.text}</Notice>}
          {detail.kind === 'none' && <p className={styles.muted}>表の列の見出し（採取日）を選ぶと、ここに報告を開きます。</p>}
          {detail.kind === 'loading' && <p className={styles.muted}>検査結果を読み込んでいます…</p>}
          {detail.kind === 'error' && <Notice kind="error">{detail.text}</Notice>}
          {detail.kind === 'ok' && (
            <ReportView
              detail={detail.detail}
              canConfirm={canConfirm && !readOnly}
              onConfirm={() => setConfirming(true)}
              notice={notice}
              onCheckLink={onCheckLink !== undefined ? () => onCheckLink(detail.detail.reportId) : undefined}
            />
          )}
        </div>
      </div>
      {confirming && detail.kind === 'ok' && (
        <ConfirmDialog patient={patient} detail={detail.detail} onCancel={() => setConfirming(false)} onDone={(o) => void onDone(o)} />
      )}
    </div>
  )
}
