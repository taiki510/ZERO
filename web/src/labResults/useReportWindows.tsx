// 開いた報告から開く窓（確認済みにする・対応を指示する・受診時に説明したと記録する）と、その後の読み直し・知らせ・フォーカス。
// 診察画面の検査結果（LX）と検査結果の画面（LR）で同じものを使う（lab-results-review.md 13.5、lab-result-followups.md 13.7・13.8）。
// - 窓は、開いたときの報告の写しを持ち、開くたびに作り直す（前の報告・前の患者の入力を持ち越さない。HZ-570）。患者が変わったら閉じる。
// - 窓を閉じたら読み直し、読み直した「対応」の欄にフォーカスを置く。欄が出せなければ［読み直す］に置く（UI-7-6・FS-7）。
// - 記録できたか分からないまま閉じたときは、読み直した欄で確かめるよう伝える（黙って「対応の指示なし」に見せない。HZ-575）。
import { useEffect, useLayoutEffect, useReducer, useRef, useState, type ReactNode, type RefObject } from 'react'
import { getPatientFollowUps, type FollowUpSummary } from '../labFollowUps/api'
import { ExplainDialog, type ExplainOutcome } from '../labFollowUps/ExplainDialog'
import type { FollowUpActions } from '../labFollowUps/FollowUpLines'
import { InstructDialog } from '../labFollowUps/InstructDialog'
import type { InstructOutcome } from '../labFollowUps/useInstructStep'
import { explainableVisit, type ExamVisit } from '../labFollowUps/visit'
import type { PatientDetail } from '../patients/api'
import { formatTime } from '../ui'
import type { LabReportDetail } from './api'
import { ConfirmDialog, notThisPatientText, type ConfirmOutcome, type ReportNotice } from './LabReport'
import { doneText } from './labText'
import type { DetailState, ReloadOutcome, TableState } from './useLabResults'

export type ListNotice = { kind: 'warning' | 'error'; text: string }

/** 結果への対応を使える職種に渡すもの（Workspace が決める。表示の補助で、許可はサーバー）。 */
export type FollowUpUse = {
  /** 自分の氏名（確認の完了の知らせに出す）。 */
  readonly staffName: string
  /** 指示の詳細（LF2）を開く。 */
  readonly onOpen?: (followUpId: string) => void
}

type Window = { readonly n: number; readonly patientId: string; readonly detail: LabReportDetail } & (
  | { readonly kind: 'confirm'; readonly items: readonly FollowUpSummary[] | null }
  | { readonly kind: 'instruct' }
  | { readonly kind: 'explain'; readonly followUp: FollowUpSummary }
)

type Args = {
  patient: PatientDetail
  accessReason: string | null
  table: TableState
  detail: DetailState
  openReportId: string | null
  reload: (reportId: string | null) => Promise<ReloadOutcome>
  /** 確認・指示・説明の記録ができる（医師）。 */
  canConfirm: boolean
  followUps?: FollowUpUse
  /** 診察画面で開いている受付（検査結果の画面では null）。 */
  visit: ExamVisit | null
  onReviewed?: () => void
  /** 画面が開いた時に自分でフォーカスを置く見出し。職員が移った所ではないので、窓を閉じた後にここへ戻っていても、対応の欄へ移す。 */
  arrivalRef?: RefObject<HTMLElement | null>
}

export type ReportWindows = {
  /** 開いた報告の見出しに出す知らせ。 */
  readonly notice: ReportNotice | null
  /** 報告の並びの上に出す知らせ（報告の表示が消えても残す。13.5）。 */
  readonly listNotice: ListNotice | null
  readonly clearNotices: () => void
  /** 画面の患者と違うと断られた後（確認・指示を出さない）。 */
  readonly readOnly: boolean
  readonly openConfirm: () => void
  readonly followUp: FollowUpActions | undefined
  /** この報告が開いたら（もう開いていればすぐ）、対応の欄を見える位置に送ってフォーカスを移す（件数の行の［採取 …］）。 */
  readonly showFollowUps: (reportId: string) => void
  readonly rereadRef: RefObject<HTMLButtonElement | null>
  readonly windows: ReactNode
}

const unknownInstruct = '対応の指示を記録できたか分かりません。「対応」の欄に指示が出ているかを確かめてください。'
const unknownExplain = '説明したと記録できたか分かりません。「対応」の欄の状態を確かめてください。'

/** 対応の欄はメモが長いと区画より高くなる。欄の全体でなく最初の行だけを、見える位置に送る。留めた見出しは、印・知らせ・折り返しで高さが変わるので、その場で測って、下に隠れない分を空ける。 */
function showFirstLine(lines: HTMLElement) {
  const first = lines.firstElementChild
  if (!(first instanceof HTMLElement)) return
  const head = lines.closest('article')?.querySelector('header')
  if (head != null) first.style.scrollMarginTop = `calc(${head.offsetHeight}px + var(--zero-space-2))`
  first.scrollIntoView?.({ block: 'nearest' })
}

export function useReportWindows({ patient, accessReason, table, detail, openReportId, reload, canConfirm, followUps, visit, onReviewed, arrivalRef }: Args): ReportWindows {
  const [win, setWin] = useState<Window | null>(null)
  const [notice, setNotice] = useState<ReportNotice | null>(null)
  const [listNotice, setListNotice] = useState<ListNotice | null>(null)
  const [readOnly, setReadOnly] = useState(false)
  const count = useRef(0)
  const linesRef = useRef<HTMLDivElement>(null)
  const rereadRef = useRef<HTMLButtonElement>(null)
  const shownPatient = useRef(patient.patientId)
  useLayoutEffect(() => {
    shownPatient.current = patient.patientId
  }, [patient.patientId])
  // 待つ間にこの画面が外れたら、続き（ほかの画面を開くなど）をしない。外れた後は shownPatient が前の患者のまま残り、それだけでは止まらない
  // （PR #1090 のセキュリティ R1。後から開いた患者の画面の書きかけが、確かめなしに消える）
  const alive = useRef(true)
  // 応答を待った後に指示を開くときは、押した時点でなく、いまの開き方（書きかけの確かめを含む）を使う
  const latestOpen = useRef(followUps?.onOpen)
  useLayoutEffect(() => {
    latestOpen.current = followUps?.onOpen
  })
  useLayoutEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  // 患者が変わったら、知らせ・窓を閉じる（前の患者の知らせ・入力を残さない）。
  const [shownFor, setShownFor] = useState(patient.patientId)
  if (shownFor !== patient.patientId) {
    setShownFor(patient.patientId)
    setWin(null)
    setNotice(null)
    setListNotice(null)
    setReadOnly(false)
  }

  /** 窓を閉じた後のフォーカスの求め。読み直しが終わってから、一度だけ当てる。 */
  const wantFocus = useRef(false)
  useEffect(() => {
    if (!wantFocus.current || win !== null || table.kind === 'loading' || detail.kind === 'loading') return
    wantFocus.current = false
    const active = document.activeElement
    if (active !== null && active !== document.body && active !== arrivalRef?.current) return
    const lines = linesRef.current
    if (lines === null) rereadRef.current?.focus()
    else {
      lines.focus({ preventScroll: true })
      showFirstLine(lines)
    }
  })

  /** 件数の行の［採取 …］の求め。押した報告が開いてから、一度だけ当てる。別の報告に替わったら捨てる。 */
  const wantLines = useRef<{ readonly reportId: string; readonly from: Element | null } | null>(null)
  const [, redraw] = useReducer((n: number) => n + 1, 0)
  const showFollowUps = (reportId: string) => {
    wantLines.current = { reportId, from: document.activeElement }
    redraw() // 報告がもう開いていても、下の効果を動かす
  }
  useEffect(() => {
    const want = wantLines.current
    if (want === null) return
    if (want.reportId !== openReportId) {
      wantLines.current = null
      return
    }
    if (table.kind === 'loading' || detail.kind === 'loading') return
    wantLines.current = null
    const lines = linesRef.current
    if (lines === null) return
    showFirstLine(lines)
    // 読み込みの間に、書いている欄などへ移っていたら、フォーカスを奪わない
    const now = document.activeElement
    if (now === null || now === document.body || now === want.from) lines.focus({ preventScroll: true })
  })

  const clearNotices = () => {
    setNotice(null)
    setListNotice(null)
  }

  /** 窓を閉じて読み直し、知らせを出す。list は、報告の表示が消えても読めるよう、いつも並びの上に出す知らせ。 */
  const closeAndReload = async (reportId: string, shown: ReportNotice | null, list = false): Promise<boolean> => {
    const requestedFor = patient.patientId
    wantFocus.current = true
    setWin(null)
    clearNotices()
    const outcome = await reload(reportId)
    if (!alive.current || shownPatient.current !== requestedFor) return false // 待つ間に画面が外れた・患者が変わった（前の患者の知らせを出さない）
    if (shown === null) return true
    const gone = outcome === 'gone' ? notThisPatientText : ''
    if (!list && outcome === 'kept') {
      setNotice(shown)
      return true
    }
    // 読み直しで報告を開けなかったときも、知らせを消さない。
    const text = shown.kind === 'already' ? 'この報告は、先に確認済みになっています。確認済みにしていません。' : shown.text
    setListNotice({ kind: shown.kind === 'error' ? 'error' : 'warning', text: `${text}${gone}` })
    return true
  }

  const confirmDone = async (reportId: string, o: ConfirmOutcome) => {
    if (o.kind === 'reread' && o.readOnly === true) setReadOnly(true)
    if (o.kind === 'reread') await closeAndReload(reportId, { kind: o.level, text: o.text }, o.link === true)
    else await closeAndReload(reportId, o.kind === 'done' ? { kind: 'done', text: doneText(o.at) } : { kind: 'already' })
    onReviewed?.()
  }

  /** 指示の段が終わった。reviewedAt は、同じ窓で確認を済ませたときの時刻（後から指示する窓では null）。 */
  const instructDone = async (reportId: string, o: InstructOutcome, reviewedAt: string | null) => {
    if (o.kind === 'instructed') {
      await closeAndReload(reportId, { kind: 'done', text: `${o.explained ? '説明したと記録しました' : '指示しました'}（${formatTime(new Date())}）。` })
      return
    }
    if (o.kind === 'reread') {
      await closeAndReload(reportId, { kind: 'warning', text: o.text })
      return
    }
    if (o.kind === 'existing') {
      if (!(await closeAndReload(reportId, reviewedAt === null ? null : { kind: 'done', text: doneText(reviewedAt) }))) return
      const requestedFor = patient.patientId
      const r = await getPatientFollowUps(requestedFor, accessReason).catch(() => null)
      if (!alive.current || shownPatient.current !== requestedFor || r === null || !r.ok || r.value.patientId !== requestedFor) return
      const found = r.value.items.find((f) => f.reportId === reportId && f.code === o.code && !f.linkUnlinked && (f.state === 'pending' || f.state === 'unreached'))
      if (found !== undefined) latestOpen.current?.(found.followUpId)
      return
    }
    if (o.unknown) await closeAndReload(reportId, { kind: 'warning', text: unknownInstruct }, true)
    else if (reviewedAt !== null) await closeAndReload(reportId, { kind: 'done', text: doneText(reviewedAt) })
    else setWin(null)
  }

  const explainDone = async (reportId: string, o: ExplainOutcome) => {
    if (o.kind === 'cancelled') setWin(null)
    else if (o.kind === 'done') await closeAndReload(reportId, { kind: 'done', text: `説明したと記録しました（${formatTime(new Date())}）。` })
    else if (o.kind === 'unknown') await closeAndReload(reportId, { kind: 'warning', text: unknownExplain }, true)
    else await closeAndReload(reportId, { kind: 'warning', text: o.text }, true)
  }

  const shown = detail.kind === 'ok' ? detail.detail : null
  const items = table.kind === 'ok' ? (table.table.reports.find((r) => r.reportId === openReportId)?.followUps ?? null) : null
  const open = (w: { kind: 'confirm'; items: readonly FollowUpSummary[] | null } | { kind: 'instruct' } | { kind: 'explain'; followUp: FollowUpSummary }) => {
    if (shown === null) return
    clearNotices()
    setWin({ ...w, n: ++count.current, patientId: patient.patientId, detail: shown })
  }
  const here = explainableVisit(visit, patient.patientId)
  const writes = canConfirm && !readOnly
  const followUp: FollowUpActions | undefined =
    followUps === undefined
      ? undefined
      : {
          items,
          explainHere: here !== null,
          onInstruct: writes ? () => open({ kind: 'instruct' }) : undefined,
          onExplain: writes ? (f) => open({ kind: 'explain', followUp: f }) : undefined,
          ref: linesRef,
        }

  // 窓の患者が開いている患者と違えば出さない（FS-3）
  const w = win !== null && win.patientId === patient.patientId ? win : null
  const windows: ReactNode =
    w === null ? null : w.kind === 'confirm' ? (
      <ConfirmDialog
        key={w.n}
        patient={patient}
        detail={w.detail}
        followUp={
          followUps === undefined
            ? undefined
            : { items: w.items, visit, staffName: followUps.staffName, onReviewed, onFinish: (o, reviewedAt) => void instructDone(w.detail.reportId, o, reviewedAt) }
        }
        onCancel={(changed) => (changed ? void closeAndReload(w.detail.reportId, null) : setWin(null))}
        onDone={(o) => void confirmDone(w.detail.reportId, o)}
      />
    ) : w.kind === 'instruct' ? (
      <InstructDialog key={w.n} patient={patient} detail={w.detail} visit={visit} onFinish={(o) => void instructDone(w.detail.reportId, o, null)} />
    ) : here !== null ? (
      <ExplainDialog key={w.n} patient={patient} followUp={w.followUp} collectedOn={w.detail.collectedOn} visit={here} onClose={(o) => void explainDone(w.detail.reportId, o)} />
    ) : null

  return { notice, listNotice, clearNotices, readOnly, openConfirm: () => open({ kind: 'confirm', items }), followUp, showFollowUps, rereadRef, windows }
}
