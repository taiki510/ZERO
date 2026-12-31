// 検査結果の画面（LR。lab-results-review.md 13.2・13.6。見本 design/mocks/lab-results.html）。患者の作業の中の画面で、左に時系列の表、右に開いた報告。
// 器は画面の設計（#1415）：見出しの行と知らせを固定し、表と報告をそれぞれの区画の中で送る。
// 表は 7.1 の系列を行、報告（採取日）を列にし、値は届いた文字のまま出す（HZ-529）。列の見出しを押すと、その報告を右に開く。
// 開く報告は initialReportId（LP・時系列から渡す）。渡されなければ採取日がいちばん新しい報告。渡された報告が表にないとき（知らせを開いた後に結び付けが
// 取り消された、など）は、別の報告を開かずにそのことを書く（選んだ結果のつもりで、別の報告の値を読ませない。HZ-555）。入口は、左の列の「開いている患者」の組の［検査結果］、
// 未確認の結果の一覧（LP）の［結果を開く］、過去の記録の行の［検査結果の画面で開く］（枠 Workspace が開く）。グラフ（13.6 の「グラフ」）と期間の切り替え
// （と、期間で絞ったときの空の文の［すべて］。13.9）はまだ作っていない（#534 の残り）。期間は今は絞らない（7.1 を from なしで読む）。
import { useCallback, useEffect, useLayoutEffect, useRef, type FocusEvent } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import frame from '../patients/PatientFrame.module.css'
import { Button, formatDate, formatTime, Notice, PatientNumber, StateLabel, ZeroLook } from '../ui'
import type { LabPoint, LabTable } from './api'
import { BlockedMarkText, ReportView, ReviewStateLabel, UnlinkedElsewhereMarkText } from './LabReport'
import { correctionText, newestReport } from './labText'
import { useLabResults } from './useLabResults'
import { useReportWindows, type FollowUpUse } from './useReportWindows'
import styles from './labResults.module.css'
import lr from './LabResultsScreen.module.css'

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

/**
 * キーボードで列の見出しへ移ったとき、留めた項目の列の下に入る分だけ表を送る（UI-7-3）。横は scroll-padding では直らない：Chrome は、
 * 一部が留めた列の下でも、区画の中にあれば見えているとみなして送らない。マウスで押したときは送らない（押している間に、押した所がずれる）。
 */
function clearOfItemColumn(e: FocusEvent<HTMLButtonElement>) {
  const table = e.currentTarget.closest('table')
  const item = table?.querySelector('th')
  const pane = table?.parentElement
  if (item == null || pane == null) return
  const hidden = item.getBoundingClientRect().right - (e.currentTarget.closest('th') ?? e.currentTarget).getBoundingClientRect().left
  if (hidden > 0 && e.currentTarget.matches(':focus-visible')) pane.scrollLeft -= hidden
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
    // 見出しにあるのは、開いた時に下の効果が置いたもの、［読み直す］にあるのは、押してから読み終わるまで置いてあったもの（どちらも職員が移った所ではない）なので、知らせへ移す
    const active = document.activeElement
    if (missing && (active === null || active === document.body || active === headingRef.current || active === rereadRef.current)) missingRef.current?.focus()
  }, [missing, rereadRef])
  // ほかの画面のボタンから開くと、押したボタンは消えている。開いて読み終えるまで、見出しへ移す（UI-7-6）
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

  // ［読み直す］を押すと、押したボタンが知らせの下から見出しの行へ（失敗すれば逆へ）移る。フォーカスがページの外（body）に落ちていたら、今ある［読み直す］に置く（UI-7-6）
  const pressedReread = useRef(false)
  useLayoutEffect(() => {
    if (!pressedReread.current) return
    if (table.kind !== 'loading') pressedReread.current = false
    if (document.activeElement === null || document.activeElement === document.body) rereadRef.current?.focus()
  }, [table.kind, rereadRef])

  // 報告の区画で、↑・Shift+Tab で戻った行を、留めた報告の見出しの下に隠さない。見出しは印・知らせ・折り返しで高さが変わるので、その場で測る
  const reportPane = useRef<HTMLDivElement>(null)
  const shownReport = detail.kind === 'ok' ? detail.detail : null
  useEffect(() => {
    const pane = reportPane.current
    const head = pane?.querySelector('article > header')
    if (pane === null || !(head instanceof HTMLElement) || typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(() => {
      pane.style.scrollPaddingTop = `${head.offsetHeight}px`
    })
    observer.observe(head)
    return () => {
      observer.disconnect()
      pane.style.scrollPaddingTop = ''
    }
  }, [shownReport])

  const reports = table.kind === 'ok' ? [...table.table.reports].sort((a, b) => a.collectedOn.localeCompare(b.collectedOn)) : []
  const loading = table.kind === 'loading'
  // 見出しの行・知らせ・区画・窓は、どの状態でも同じ場所に描く。見出しと［読み直す］は、読み直しの間も作り直さない（フォーカスを残す）。窓も、報告の表示が消える間も作り直さない
  return (
    <ZeroLook>
      <div className={frame.screen}>
        <div className={frame.head}>
          <h1 ref={headingRef} tabIndex={-1} className={frame.title}>
            検査結果　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
          </h1>
          {reports.length > 0 && table.kind === 'ok' && <span>未確認 {table.table.pendingCount}件</span>}
          <span className={frame.spacer} />
          {reports.length > 0 && table.kind === 'ok' && <span className={frame.muted}>{formatTime(table.at.toISOString())} 時点</span>}
          {/* 読めなかったときは、知らせの文が名指しするので、知らせのすぐ下に置く（UI-6-2。同じボタンを2つ並べない） */}
          {table.kind !== 'error' && (
            <Button
              ref={rereadRef}
              variant="quiet"
              // 読んでいる間に押しても、頼み直さない。disabled にすると、押したボタンからフォーカスが外れる
              aria-disabled={loading || undefined}
              onClick={() => {
                if (loading) return
                // 読み直したら、前の確認の知らせを残さない（どの報告の知らせか分からなくなる。PR #874 の動作確認の推奨）
                if (reports.length > 0) clearNotices()
                pressedReread.current = true
                void reload(openReportId)
              }}
            >
              読み直す
            </Button>
          )}
        </div>
        {sideNotice !== null && !loading && (
          <div className={frame.notices}>
            <Notice kind={sideNotice.kind}>{sideNotice.text}</Notice>
          </div>
        )}
        {table.kind === 'loading' && <p className={lr.message}>検査結果を読み込んでいます…</p>}
        {table.kind === 'error' && (
          <div className={lr.failed}>
            <Notice kind="error">{table.text}</Notice>
            <Button
              ref={rereadRef}
              onClick={() => {
                pressedReread.current = true
                void reload(null)
              }}
            >
              読み直す
            </Button>
          </div>
        )}
        {table.kind === 'ok' && reports.length === 0 && (
          <div className={`${frame.area} ${lr.empty}`}>
            {missingNotice}
            <p className={lr.message}>この患者の検査結果はありません。</p>
          </div>
        )}
        {table.kind === 'ok' && reports.length > 0 && (
          <div className={lr.split}>
            <div className={lr.tableWrap}>
              <table className={lr.table} aria-label="検査結果の時系列">
                <thead>
                  <tr>
                    <th scope="col">項目</th>
                    {reports.map((r) => (
                      <th key={r.reportId} scope="col" aria-current={r.reportId === openReportId}>
                        <button
                          type="button"
                          className={styles.colButton}
                          onFocus={clearOfItemColumn}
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
                            <div className={lr.cell}>{p === undefined ? <span className={styles.quiet}>―</span> : <Cell p={p} />}</div>
                          </td>
                        )
                      })}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div ref={reportPane} className={lr.reportPane}>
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
        )}
        {windows}
      </div>
    </ZeroLook>
  )
}
