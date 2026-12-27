// 検査結果の画面（LR。lab-results-review.md 13.2・13.6。見本 design/mocks/lab-results.html）。患者の作業の中の画面で、左に時系列の表、右に開いた報告。
// 表は 7.1 の系列を行、報告（採取日）を列にし、値は届いた文字のまま出す（HZ-529）。列の見出しを押すと、その報告を右に開く。
// 開く報告は initialReportId（LP・時系列から渡す）。渡されなければ採取日がいちばん新しい報告。渡された報告が表にないとき（知らせを開いた後に結び付けが
// 取り消された、など）は、別の報告を開かずにそのことを書く（選んだ結果のつもりで、別の報告の値を読ませない。HZ-555）。入口は、左の列の「開いている患者」の組の［検査結果］、
// 未確認の結果の一覧（LP）の［結果を開く］、過去の記録の行の［検査結果の画面で開く］（枠 Workspace が開く）。グラフ（13.6 の「グラフ」）と期間の切り替え
// （と、期間で絞ったときの空の文の［すべて］。13.9）はまだ作っていない（#534 の残り）。期間は今は絞らない（7.1 を from なしで読む）。
import { useCallback, useEffect, useRef } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, formatTime, Notice, PatientNumber, StateLabel } from '../ui'
import type { LabPoint, LabTable } from './api'
import { BlockedMarkText, ReportView, ReviewStateLabel, UnlinkedElsewhereMarkText } from './LabReport'
import { correctionText, newestReport } from './labText'
import { useLabResults } from './useLabResults'
import { useReportWindows, type FollowUpUse } from './useReportWindows'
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
  /** 結果への対応（報告の「対応」の欄・確認の続き）を使う職種に渡す。省くと出さない。 */
  followUps?: FollowUpUse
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
      {p.sameSpecimenUnlinked && <UnlinkedElsewhereMarkText />}
    </>
  )
}

export function LabResultsScreen({ patient, canConfirm, accessReason = null, initialReportId, onReviewed, onCheckLink, followUps }: Props) {
  const choose = useCallback(
    (table: LabTable) => (initialReportId === undefined ? newestReport(table) : table.reports.some((r) => r.reportId === initialReportId) ? initialReportId : null),
    [initialReportId],
  )
  const { table, detail, openReportId, openReport, reload } = useLabResults(patient.patientId, undefined, choose, accessReason)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const { notice, listNotice: sideNotice, clearNotices, readOnly, openConfirm, followUp, rereadRef, windows } = useReportWindows({
    patient,
    accessReason,
    table,
    detail,
    openReportId,
    reload,
    canConfirm,
    followUps,
    visit: null,
    onReviewed,
    arrivalRef: headingRef,
  })

  // 渡された報告が、もうこの患者の結果にない。職員が報告を選ぶまで出す（確認の後などの、結び付けが変わった知らせが出ていれば、重ねない）。
  const missing = initialReportId !== undefined && table.kind === 'ok' && openReportId === null && sideNotice === null && !table.table.reports.some((r) => r.reportId === initialReportId)
  const missingRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    // 押したボタンは前の画面・読み直しの間に消えている。職員がこの画面の外の欄などへ移っていたら、動かさない（UI-7-6）
    // 見出しにあるのは、開いた時に下の効果が置いたもの（職員が移った所ではない）なので、知らせへ移す
    const active = document.activeElement
    if (missing && (active === null || active === document.body || active === headingRef.current)) missingRef.current?.focus()
  }, [missing])
  // ほかの画面のボタンから開くと、押したボタンは消えている。開いて読み終えるまで（見出しは読み終えると作り直される）、見出しへ移す（UI-7-6）
  const arriving = useRef(true)
  useEffect(() => {
    if (!arriving.current) return
    if (table.kind !== 'loading') arriving.current = false
    if (document.activeElement === null || document.activeElement === document.body) headingRef.current?.focus()
  }, [table.kind])
  const missingNotice = missing && (
    <div ref={missingRef} tabIndex={-1} className={styles.focusable}>
      <Notice kind="warning">
        選んだ結果は、もうこの患者の結果ではありません（結び付けが変わりました）。別の報告は開いていません。
        {table.table.reports.length > 0 && '表の列の見出し（採取日）を選ぶと、報告を開きます。'}
      </Notice>
    </div>
  )

  const heading = (
    <h2 ref={headingRef} tabIndex={-1} className={styles.focusable}>
      検査結果　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
    </h2>
  )
  // 窓は、読み直しの間（報告の表示が消える間）も作り直さないよう、どの状態でも同じ場所に描く
  if (table.kind === 'loading')
    return (
      <>
        <div className={styles.root}>
          {heading}
          <p className={styles.muted}>検査結果を読み込んでいます…</p>
        </div>
        {windows}
      </>
    )
  const reread = (
    <div>
      <Button ref={rereadRef} onClick={() => void reload(null)}>
        読み直す
      </Button>
    </div>
  )
  if (table.kind === 'error')
    return (
      <>
        <div className={styles.root}>
          {heading}
          {sideNotice !== null && <Notice kind={sideNotice.kind}>{sideNotice.text}</Notice>}
          <Notice kind="error">{table.text}</Notice>
          {reread}
        </div>
        {windows}
      </>
    )
  const reports = [...table.table.reports].sort((a, b) => a.collectedOn.localeCompare(b.collectedOn))
  if (reports.length === 0)
    return (
      <>
        <div className={styles.root}>
          {heading}
          {sideNotice !== null && <Notice kind={sideNotice.kind}>{sideNotice.text}</Notice>}
          {missingNotice}
          <p className={styles.muted}>この患者の検査結果はありません。</p>
          {reread}
        </div>
        {windows}
      </>
    )
  return (
    <>
    <div className={styles.root}>
      <div className={styles.toolbar}>
        {heading}
        <span className={styles.muted}>未確認 {table.table.pendingCount}件</span>
        <span className={styles.spacer} />
        <span className={styles.muted}>{formatTime(table.at.toISOString())} 時点</span>
        <Button
          ref={rereadRef}
          variant="quiet"
          onClick={() => {
            // 読み直したら、前の確認の知らせを残さない（どの報告の知らせか分からなくなる。PR #874 の動作確認の推奨）
            clearNotices()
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
                        clearNotices()
                        void openReport(r.reportId)
                      }}
                    >
                      {formatDate(r.collectedOn)}
                    </button>
                    <ReviewStateLabel state={r.reviewState} />
                    {r.corrected && <StateLabel kind="corrected">訂正あり</StateLabel>}
                    {r.blockedCorrection !== null && <BlockedMarkText />}
                    {r.sameSpecimenUnlinked && <UnlinkedElsewhereMarkText />}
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
          {missingNotice}
          {detail.kind === 'none' && !missing && <p className={styles.muted}>表の列の見出し（採取日）を選ぶと、ここに報告を開きます。</p>}
          {detail.kind === 'loading' && <p className={styles.muted}>検査結果を読み込んでいます…</p>}
          {detail.kind === 'error' && <Notice kind="error">{detail.text}</Notice>}
          {detail.kind === 'ok' && (
            <ReportView
              detail={detail.detail}
              place="results"
              canConfirm={canConfirm && !readOnly}
              onConfirm={openConfirm}
              notice={notice}
              followUp={followUp}
              onCheckLink={onCheckLink !== undefined ? () => onCheckLink(detail.detail.reportId) : undefined}
            />
          )}
        </div>
      </div>
    </div>
    {windows}
    </>
  )
}
