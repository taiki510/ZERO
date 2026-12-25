// X.参照「検査結果」（LX。lab-results-review.md 13.3。見本 design/mocks/lab-exam.html）。診察画面の参照の面のタブの中身。
// タブを開くたびに「開く報告」を決め直す（前に開いていた報告を引き継がない）：未確認の報告があれば、検査会社の緊急の印を含むもの → 採取日の古い順
// → 報告日の古い順の先頭。なければ採取日がいちばん新しい報告。
// 確認済みにする操作は、開いた報告の見出しにだけ置く（UI-5-9）。確認の後も同じ報告を開いたままにし（次の未確認の報告へ自動で移らない）、未確認の報告が
// 残っていれば、報告の並びの上に［次の未確認の報告を開く］を出す（13.5）。
// LX から LR へ移るボタンは置かない（13.2）。「項目ごと」の見方は、この PR では作っていない（PR 本文の「確かめていないこと」）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import { getPatientFollowUps, type PatientFollowUp } from '../labFollowUps/api'
import type { ExamVisit } from '../labFollowUps/visit'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, formatTime, Mark, Notice } from '../ui'
import type { LabReportSummary, LabValue } from './api'
import { ReportMarks, ReportView, ReviewStateLabel, type PreviousValue } from './LabReport'
import { chooseForExam } from './labText'
import { useLabResults } from './useLabResults'
import { useReportWindows, type FollowUpUse } from './useReportWindows'
import styles from './labResults.module.css'

function todayIso(): string {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
}

type Props = {
  patient: PatientDetail
  session?: Session
  canConfirm: boolean
  /** 患者を開いたときに選んだ開く理由（なければ null）。7.1・7.2 と、対応の指示の件数の読みに付ける。 */
  accessReason?: string | null
  /** 結果への対応（報告の「対応」の欄・確認の続き・受診時に説明の件数）を使う職種に渡す。省くと出さない。 */
  followUps?: FollowUpUse
  /** 診察画面で開いている受付（受診時に説明の記録に使う）。 */
  visit?: ExamVisit | null
  /** タブを開いた回数。変わるたびに読み直し、開く報告を 13.3 の決め方で選び直す（前に開いていた報告を引き継がない）。 */
  openCount?: number
  /** 変わるたびに、開いている報告のまま読み直す（引用が断られた後など。#535）。 */
  reloadToken?: number
  /** タブの名前に出す未確認の件数（7.1 の pendingCount。読めなければ null）。 */
  onPendingCount?: (count: number | null) => void
  /** タブの名前に出す、開いている「受診時に説明」の件数（lab-result-followups.md 13.7 の5。読めなければ null）。 */
  onExplainCount?: (count: number | null) => void
}

/** 開いている「受診時に説明」の指示。failed は、件数を読めなかった（0件と見分ける）。 */
type Explain = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; count: number; items: readonly PatientFollowUp[] }

/** 報告の並びの区画の中だけをスクロールして、選択中の行を見える位置に送る（V-08。画面全体はスクロールしない）。 */
function keepRowVisible(list: HTMLElement | null, row: HTMLElement | null) {
  if (list === null || row === null) return
  const top = row.offsetTop
  const bottom = top + row.offsetHeight
  if (top < list.scrollTop) list.scrollTop = top
  else if (bottom > list.scrollTop + list.clientHeight) list.scrollTop = bottom - list.clientHeight
}

/** 中身をスクロールする、いちばん近い祖先の区画。 */
function scrollArea(el: HTMLElement): HTMLElement | null {
  for (let p = el.parentElement; p !== null; p = p.parentElement) {
    const overflow = getComputedStyle(p).overflowY
    if (overflow === 'auto' || overflow === 'scroll') return p
  }
  return null
}

/**
 * 同じ検体かもしれない別の報告の取消の囲みが出ている報告を開いたら、囲みと先頭の値が区画の中に見えるところまで、要る分だけ区画を送る（LI-V19・V20）。
 * 低い画面では、報告の並びと見出しの下に囲みが収まらず、疑いに気づかないまま［確認済みにする］を押せるため。
 * 選択中の行は隠さない（V-08）。それでも囲みが入らなければ、囲みを優先する。
 */
function revealUnlinks(root: HTMLElement | null, row: HTMLElement | null) {
  const box = root?.querySelector('[data-part="previous-unlinks"]') ?? null
  const area = root === null ? null : scrollArea(root)
  if (box === null || area === null) return
  const seen = area.getBoundingClientRect()
  const firstValue = box.closest('article')?.querySelector('li') ?? box
  const toValue = firstValue.getBoundingClientRect().bottom - seen.bottom
  const toRow = row === null ? toValue : row.getBoundingClientRect().top - seen.top
  const move = Math.max(Math.min(toValue, toRow), box.getBoundingClientRect().bottom - seen.bottom)
  if (move > 0) area.scrollTop += Math.ceil(move)
}

export function LabResultsExam({ patient, canConfirm, accessReason = null, followUps, visit = null, openCount, reloadToken = 0, onPendingCount, onExplainCount }: Props) {
  const { table, detail, openReportId, openReport, reload: reloadResults } = useLabResults(patient.patientId, undefined, chooseForExam, accessReason)
  // 受診時に説明する結果の件数（6.9 の openExplainAtVisitCount）。検査結果の読みと一緒に読み直す。応答の患者が違えば使わない（FS-1）
  const readsExplain = followUps !== undefined
  const [explain, setExplain] = useState<Explain>({ kind: 'loading' })
  const explainRound = useRef(0)
  const readExplain = useCallback(async () => {
    if (!readsExplain) return
    const mine = ++explainRound.current
    const r = await getPatientFollowUps(patient.patientId, accessReason).catch(() => null)
    if (mine !== explainRound.current) return
    if (r === null || !r.ok || r.value.patientId !== patient.patientId || r.value.openExplainAtVisitCount === null) {
      setExplain({ kind: 'failed' })
      return
    }
    const items = r.value.items.filter((f) => f.handling === 'explain_at_visit' && !f.linkUnlinked && (f.state === 'pending' || f.state === 'unreached'))
    setExplain({ kind: 'ok', count: r.value.openExplainAtVisitCount, items })
  }, [readsExplain, patient.patientId, accessReason])
  useEffect(() => {
    const gen = explainRound
    void (async () => {
      await readExplain()
    })()
    return () => {
      gen.current++
    }
  }, [readExplain])
  const reload = useCallback(
    (reportId: string | null) => {
      void readExplain()
      return reloadResults(reportId)
    },
    [readExplain, reloadResults],
  )
  const { notice, listNotice, clearNotices, readOnly, openConfirm, followUp, showFollowUps, rereadRef, windows } = useReportWindows({ patient, accessReason, table, detail, openReportId, reload, canConfirm, followUps, visit })
  const handledOpen = useRef(openCount)
  const listRef = useRef<HTMLUListElement>(null)
  const rowRefs = useRef(new Map<string, HTMLLIElement>())
  const rootRef = useRef<HTMLDivElement>(null)
  /** 囲みを見える位置へ送り終えた報告。同じ報告の読み直しでは、職員が読んでいる位置を動かさない。 */
  const revealedFor = useRef<string | null>(null)

  const clear = useRef(clearNotices)
  useEffect(() => {
    clear.current = clearNotices
  })
  useEffect(() => {
    if (openCount === handledOpen.current) return
    handledOpen.current = openCount
    revealedFor.current = null
    void (async () => {
      clear.current()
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

  useEffect(() => {
    if (onExplainCount === undefined) return
    if (explain.kind === 'ok') onExplainCount(explain.count)
    else if (explain.kind === 'failed') onExplainCount(null)
  }, [explain, onExplainCount])

  // 報告を開いたら（タブを開いた・行を選んだ・件数の行の日付を押した）、選択中の行を並びの区画の中で見える位置に送る。
  useLayoutEffect(() => {
    if (openReportId === null) return
    keepRowVisible(listRef.current, rowRefs.current.get(openReportId) ?? null)
  }, [openReportId, table])

  const shownReportId = detail.kind === 'ok' ? detail.detail.reportId : null
  useLayoutEffect(() => {
    if (shownReportId === null || shownReportId === revealedFor.current) return
    revealedFor.current = shownReportId
    revealUnlinks(rootRef.current, rowRefs.current.get(shownReportId) ?? null)
  }, [shownReportId])

  // 患者が変わったら、前の患者の件数を出さない（LS-6）。
  const [explainFor, setExplainFor] = useState(patient.patientId)
  if (explainFor !== patient.patientId) {
    setExplainFor(patient.patientId)
    setExplain({ kind: 'loading' })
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
          marks: [
            ...(p.blockedCorrection !== null ? [{ text: '取り込めていない訂正あり', caution: true }] : p.correctionState === 'corrected' ? [{ text: '訂正あり', caution: false }] : []),
            ...(p.sameSpecimenUnlinked ? [{ text: '別の報告で結び付けの取消あり', caution: true }] : []),
          ],
        }))
      return { values, otherUnits: series.otherUnits }
    },
    [table, detail],
  )

  // 窓は、読み直しの間（報告の表示が消える間）も消えないよう、どの状態でも同じ場所に描く
  if (table.kind === 'loading')
    return (
      <>
        <p className={styles.muted}>検査結果を読み込んでいます…</p>
        {windows}
      </>
    )
  if (table.kind === 'error')
    return (
      <>
        <div className={styles.root}>
          {listNotice !== null && <Notice kind={listNotice.kind}>{listNotice.text}</Notice>}
          <Notice kind="error">{table.text}</Notice>
          <Button ref={rereadRef} onClick={() => void reload(null)}>
            読み直す
          </Button>
        </div>
        {windows}
      </>
    )
  const reports = [...table.table.reports].sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
  if (reports.length === 0)
    return (
      <>
        <div className={styles.root}>
          {listNotice !== null && <Notice kind={listNotice.kind}>{listNotice.text}</Notice>}
          <p className={styles.muted}>この患者の検査結果はありません。</p>
          {/* 結び付けが変わって報告がなくなった後も、フォーカスをページの外に落とさない（UI-7-6） */}
          <div>
            <Button ref={rereadRef} variant="quiet" onClick={() => void reload(null)}>
              読み直す
            </Button>
          </div>
        </div>
        {windows}
      </>
    )
  const today = todayIso()
  // 取り込めていない訂正の件数の行（13.3。期間によらず、報告の並びの上に注意の形で。採取日を3件まで）。
  // 別の報告で結び付けの取消がある報告の件数の行も、同じ形で別の行に出す（lab-results-import.md 13.8）。
  const markedRows = [
    { text: '取り込めていない訂正あり', reports: reports.filter((r) => r.blockedCorrection !== null) },
    { text: '別の報告で結び付けの取消あり', reports: reports.filter((r) => r.sameSpecimenUnlinked) },
  ]
  // 受診時に説明する結果の行の採取日（13.7 の5）。押すと、その報告を開いて、対応の欄を見える位置へ送る。1つの報告に2件あっても、日付は1つ
  const explainReports = explain.kind === 'ok' ? reports.flatMap((r) => (explain.items.some((f) => f.reportId === r.reportId) ? [{ reportId: r.reportId, collectedOn: r.collectedOn }] : [])) : []
  const openSummary: LabReportSummary | undefined = reports.find((r) => r.reportId === openReportId)
  const pendingLeft = reports.some((r) => r.reviewState !== 'reviewed' && r.reportId !== openReportId)
  // 開いた報告が確認済み（確認の後など）か、何も開いていないときに、未確認の報告が残っていれば出す（13.5 の「確認の後」）。
  const showNext = pendingLeft && (openSummary === undefined || openSummary.reviewState === 'reviewed')
  return (
    <>
    <div className={styles.root} ref={rootRef}>
      <div className={styles.toolbar}>
        <span>見方：報告ごと</span>
        <span className={styles.spacer} />
        <span className={styles.muted}>{formatTime(table.at.toISOString())} 時点</span>
        <Button
          variant="quiet"
          ref={rereadRef}
          onClick={() => {
            // 読み直したら、前の確認の知らせを残さない（どの報告の知らせか分からなくなる。PR #874 の動作確認の推奨）
            clearNotices()
            void reload(openReportId)
          }}
        >
          読み直す
        </Button>
      </div>
      {listNotice !== null && <Notice kind={listNotice.kind}>{listNotice.text}</Notice>}
      {explain.kind === 'ok' && explain.count > 0 && (
        <p className={styles.explain}>
          <Mark kind="caution">{`受診時に説明する結果：${explain.count}件`}</Mark>
          {explainReports.map((f) => (
            <button
              key={f.reportId}
              type="button"
              className={styles.colButton}
              onClick={() => {
                clearNotices()
                showFollowUps(f.reportId)
                // もう開いている報告は読み直さず、対応の欄へ送るだけにする
                if (f.reportId !== openReportId || detail.kind !== 'ok') void openReport(f.reportId)
              }}
            >
              採取 {formatDate(f.collectedOn).slice(5)}
            </button>
          ))}
        </p>
      )}
      {explain.kind === 'failed' && <p className={styles.caution}>受診時に説明する結果の件数を読み込めませんでした。［読み直す］を押してください。</p>}
      {markedRows.map(
        (row) =>
          row.reports.length > 0 && (
            <p key={row.text} className={styles.caution}>
              {row.text} {row.reports.length}件（
              {row.reports.slice(0, 3).map((r, i) => (
                <span key={r.reportId}>
                  {i > 0 && '、'}
                  <button
                    type="button"
                    className={styles.colButton}
                    onClick={() => {
                      clearNotices()
                      void openReport(r.reportId)
                    }}
                  >
                    {formatDate(r.collectedOn).slice(5)}
                  </button>
                </span>
              ))}
              {row.reports.length > 3 && `、ほか${row.reports.length - 3}件`}）
            </p>
          ),
      )}
      {showNext && (
        <div>
          <Button
            onClick={() => {
              clearNotices()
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
                clearNotices()
                void openReport(r.reportId)
              }}
            >
              <span>{r.reportId === openReportId ? '選択中' : ''}</span>
              <span>{formatDate(r.collectedOn)}</span>
              <ReviewStateLabel state={r.reviewState} />
              <ReportMarks urgent={r.hasUrgentFlag} outside={r.hasOutOfReference} blocked={r.blockedCorrection !== null} unlinkedElsewhere={r.sameSpecimenUnlinked} />
            </button>
          </li>
        ))}
      </ul>
      {detail.kind === 'loading' && <p className={styles.muted}>検査結果を読み込んでいます…</p>}
      {detail.kind === 'error' && <Notice kind="error">{detail.text}</Notice>}
      {detail.kind === 'ok' && (
        <ReportView
          detail={detail.detail}
          place="exam"
          when={detail.detail.collectedOn === today ? '本日' : '前回'}
          canConfirm={canConfirm && !readOnly}
          onConfirm={openConfirm}
          previous={previous}
          notice={notice}
          followUp={followUp}
          quotable
        />
      )}
    </div>
    {windows}
    </>
  )
}
