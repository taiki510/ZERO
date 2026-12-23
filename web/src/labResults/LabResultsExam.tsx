// X.参照「検査結果」（LX。lab-results-review.md 13.3。見本 design/mocks/lab-exam.html）。診察画面の参照の面のタブの中身。
// タブを開くたびに「開く報告」を決め直す（前に開いていた報告を引き継がない）：未確認の報告があれば、検査会社の緊急の印を含むもの → 採取日の古い順
// → 報告日の古い順の先頭。なければ採取日がいちばん新しい報告。
// 確認済みにする操作は、開いた報告の見出しにだけ置く（UI-5-9）。確認の後も同じ報告を開いたままにし（次の未確認の報告へ自動で移らない）、未確認の報告が
// 残っていれば、報告の並びの上に［次の未確認の報告を開く］を出す（13.5）。
// LX から LR へ移るボタンは置かない（13.2）。「項目ごと」の見方は、この PR では作っていない（PR 本文の「確かめていないこと」）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, formatTime, Notice } from '../ui'
import type { LabReportSummary, LabValue } from './api'
import { ConfirmDialog, notThisPatientText, ReportMarks, ReportView, ReviewStateLabel, type ConfirmOutcome, type PreviousValue, type ReportNotice } from './LabReport'
import { CandidatesNotice } from '../records/QuotationParts'
import { chooseForExam, doneText } from './labText'
import { useLabResults } from './useLabResults'
import styles from './labResults.module.css'

function todayIso(): string {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
}

type Props = {
  patient: PatientDetail
  session?: Session
  canConfirm: boolean
  /** タブを開いた回数。変わるたびに読み直し、開く報告を 13.3 の決め方で選び直す（前に開いていた報告を引き継がない）。 */
  openCount?: number
  /** 変わるたびに、開いている報告のまま読み直す（引用が断られた後など。#535）。 */
  reloadToken?: number
  /** タブの名前に出す未確認の件数（7.1 の pendingCount。読めなければ null）。 */
  onPendingCount?: (count: number | null) => void
}

/** 報告の並びの区画の中だけをスクロールして、選択中の行を見える位置に送る（V-08。画面全体はスクロールしない）。 */
function keepRowVisible(list: HTMLElement | null, row: HTMLElement | null) {
  if (list === null || row === null) return
  const top = row.offsetTop
  const bottom = top + row.offsetHeight
  if (top < list.scrollTop) list.scrollTop = top
  else if (bottom > list.scrollTop + list.clientHeight) list.scrollTop = bottom - list.clientHeight
}

export function LabResultsExam({ patient, canConfirm, openCount, reloadToken = 0, onPendingCount }: Props) {
  const { table, detail, openReportId, openReport, reload } = useLabResults(patient.patientId, undefined, chooseForExam)
  const [confirming, setConfirming] = useState(false)
  /** 開いた報告の見出しに出す知らせ（確認の後・訂正が届いた 409・先に確認済み）。 */
  const [notice, setNotice] = useState<ReportNotice | null>(null)
  /** 報告の並びの上に出す知らせ（結び付けが変わった・読み直しで報告が外れた。報告の表示が消えても残す。13.5）。 */
  const [listNotice, setListNotice] = useState<{ kind: 'warning' | 'error'; text: string } | null>(null)
  const [readOnly, setReadOnly] = useState(false)
  const handledOpen = useRef(openCount)
  const shownPatient = useRef(patient.patientId)
  useLayoutEffect(() => {
    shownPatient.current = patient.patientId
  }, [patient.patientId])
  const listRef = useRef<HTMLUListElement>(null)
  const rowRefs = useRef(new Map<string, HTMLLIElement>())

  useEffect(() => {
    if (openCount === handledOpen.current) return
    handledOpen.current = openCount
    void (async () => {
      setNotice(null)
      setListNotice(null)
      await reload(null)
    })()
  }, [openCount, reload])

  const handledReload = useRef(reloadToken)
  useEffect(() => {
    if (reloadToken === handledReload.current) return
    handledReload.current = reloadToken
    void (async () => {
      await reload(openReportId)
    })()
  }, [reloadToken, reload, openReportId])

  useEffect(() => {
    if (onPendingCount === undefined) return
    if (table.kind === 'ok') onPendingCount(table.table.pendingCount)
    else if (table.kind === 'error') onPendingCount(null)
  }, [table, onPendingCount])

  // 報告を開いたら（タブを開いた・行を選んだ・件数の行の日付を押した）、選択中の行を並びの区画の中で見える位置に送る。
  useLayoutEffect(() => {
    if (openReportId === null) return
    keepRowVisible(listRef.current, rowRefs.current.get(openReportId) ?? null)
  }, [openReportId, table])

  const [shownFor, setShownFor] = useState(patient.patientId)

  // 患者が変わったら、知らせ・窓を閉じる（前の患者の知らせを残さない）。
  if (shownFor !== patient.patientId) {
    setShownFor(patient.patientId)
    setConfirming(false)
    setNotice(null)
    setListNotice(null)
    setReadOnly(false)
  }

  // 「これまで」は同じ系列（6.1 の鍵：検査会社・項目の符号・単位）の前の値だけ。検査会社をまたいでつながない（REQ-603 の1）。
  const previous = useCallback(
    (v: LabValue): { values: readonly PreviousValue[]; otherUnits: readonly string[] } => {
      if (table.kind !== 'ok' || detail.kind !== 'ok') return { values: [], otherUnits: [] }
      const current = detail.detail
      const series = table.table.series.find((s) => s.sourceId === current.sourceId && s.itemCode === v.itemCode && s.unit === v.unit)
      if (series === undefined) return { values: [], otherUnits: [] }
      const values = series.points
        .filter((p) => p.reportId !== current.reportId && p.collectedOn <= current.collectedOn)
        .sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
        .slice(0, 2)
        .map((p) => ({
          valueText: p.valueText,
          unit: p.unit,
          collectedOn: p.collectedOn,
          mark: p.blockedCorrection !== null ? '取り込めていない訂正あり' : p.correctionState === 'corrected' ? '訂正あり' : null,
          blocked: p.blockedCorrection !== null,
        }))
      return { values, otherUnits: series.otherUnits }
    },
    [table, detail],
  )

  const onDone = async (o: ConfirmOutcome) => {
    setConfirming(false)
    const requestedFor = patient.patientId
    const reportId = openReportId
    if (o.kind === 'reread' && o.readOnly === true) setReadOnly(true)
    setNotice(null)
    setListNotice(null)
    const outcome = await reload(reportId)
    if (shownPatient.current !== requestedFor) return // 待つ間に患者が変わった（前の患者の知らせを出さない）
    const gone = outcome === 'gone' ? `${notThisPatientText}` : ''
    if (o.kind === 'reread' && o.link === true) {
      // 結び付けが変わった：報告の表示が消えても読めるよう、報告の並びの上に出す（13.5。UW-3-1）。
      setListNotice({ kind: 'warning', text: `${o.text}${gone}` })
      return
    }
    const shown: ReportNotice =
      o.kind === 'done' ? { kind: 'done', text: doneText(o.at) } : o.kind === 'already' ? { kind: 'already' } : { kind: o.level, text: o.text }
    if (outcome === 'kept') {
      setNotice(shown)
      return
    }
    // 読み直しで報告を開けなかったときも、断られた知らせを消さない。
    const text = shown.kind === 'already' ? 'この報告は、先に確認済みになっています。確認済みにしていません。' : shown.text
    setListNotice({ kind: shown.kind === 'error' ? 'error' : 'warning', text: `${text}${gone}` })
  }

  if (table.kind === 'loading') return <p className={styles.muted}>検査結果を読み込んでいます…</p>
  if (table.kind === 'error')
    return (
      <div className={styles.root}>
        {listNotice !== null && <Notice kind={listNotice.kind}>{listNotice.text}</Notice>}
        <Notice kind="error">{table.text}</Notice>
        <Button onClick={() => void reload(null)}>読み直す</Button>
      </div>
    )
  const reports = [...table.table.reports].sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
  if (reports.length === 0)
    return (
      <div className={styles.root}>
        {listNotice !== null && <Notice kind={listNotice.kind}>{listNotice.text}</Notice>}
        <p className={styles.muted}>この患者の検査結果はありません。</p>
      </div>
    )
  const today = todayIso()
  // 取り込めていない訂正の件数の行（13.3。期間によらず、報告の並びの上に注意の形で。採取日を3件まで）。
  const blocked = [...table.table.reports].filter((r) => r.blockedCorrection !== null).sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
  const openSummary: LabReportSummary | undefined = reports.find((r) => r.reportId === openReportId)
  const pendingLeft = reports.some((r) => r.reviewState !== 'reviewed' && r.reportId !== openReportId)
  // 開いた報告が確認済み（確認の後など）か、何も開いていないときに、未確認の報告が残っていれば出す（13.5 の「確認の後」）。
  const showNext = pendingLeft && (openSummary === undefined || openSummary.reviewState === 'reviewed')
  return (
    <div className={styles.root}>
      <div className={styles.toolbar}>
        <span>見方：報告ごと</span>
        <span className={styles.spacer} />
        <span className={styles.muted}>{formatTime(table.at.toISOString())} 時点</span>
        <Button
          variant="quiet"
          onClick={() => {
            // 読み直したら、前の確認の知らせを残さない（どの報告の知らせか分からなくなる。PR #874 の動作確認の推奨）
            setNotice(null)
            setListNotice(null)
            void reload(openReportId)
          }}
        >
          読み直す
        </Button>
      </div>
      {listNotice !== null && <Notice kind={listNotice.kind}>{listNotice.text}</Notice>}
      <CandidatesNotice kind="lab" />
      {blocked.length > 0 && (
        <p className={styles.caution}>
          取り込めていない訂正あり {blocked.length}件（
          {blocked.slice(0, 3).map((r, i) => (
            <span key={r.reportId}>
              {i > 0 && '、'}
              <button
                type="button"
                className={styles.colButton}
                onClick={() => {
                  setNotice(null)
                  setListNotice(null)
                  void openReport(r.reportId)
                }}
              >
                {formatDate(r.collectedOn).slice(5)}
              </button>
            </span>
          ))}
          {blocked.length > 3 && `、ほか${blocked.length - 3}件`}）
        </p>
      )}
      {showNext && (
        <div>
          <Button
            onClick={() => {
              setNotice(null)
              setListNotice(null)
              void openReport(chooseForExam({ ...table.table, reports: table.table.reports.filter((r) => r.reviewState !== 'reviewed') }))
            }}
          >
            次の未確認の報告を開く
          </Button>
        </div>
      )}
      <ul className={styles.reportList} aria-label="報告の並び" ref={listRef}>
        {reports.map((r) => (
          <li
            key={r.reportId}
            ref={(el) => {
              if (el === null) rowRefs.current.delete(r.reportId)
              else rowRefs.current.set(r.reportId, el)
            }}
          >
            <button
              type="button"
              className={styles.reportRow}
              aria-current={r.reportId === openReportId}
              onClick={() => {
                setNotice(null)
                setListNotice(null)
                void openReport(r.reportId)
              }}
            >
              <span>{r.reportId === openReportId ? '選択中' : ''}</span>
              <span>{formatDate(r.collectedOn)}</span>
              <ReviewStateLabel state={r.reviewState} />
              <ReportMarks urgent={r.hasUrgentFlag} outside={r.hasOutOfReference} blocked={r.blockedCorrection !== null} />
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
          quotable
        />
      )}
      {confirming && detail.kind === 'ok' && (
        <ConfirmDialog patient={patient} detail={detail.detail} onCancel={() => setConfirming(false)} onDone={(o) => void onDone(o)} />
      )}
    </div>
  )
}
