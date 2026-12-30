// 画面R1：受付一覧（docs/specs/visit-flow.md 14.3節）と、画面R3：受付を取り消す（14.5節）。
// 器は一覧の型（docs/specs/experience-design.md 4節・5.3）：見出しの行 ＋ 絞り込みの行 ＋ 知らせ ＋ 一覧（区画の中でスクロール。列の見出しは留める）＋ 選んだ行の帯（下に留める）。
// 画面の設計は #819 の【画面の設計】のコメント（ADR-0047）。ページはスクロールさせず、一覧の区画だけがスクロールする（3.1）。
// 一覧は今日の受付だけ。読み直すのは、開いたとき・［一覧を読み直す］・自分の操作の後と、見えている間の15秒ごとの自動の反映（#545。reception-list-remaining.md 14.5）。
// 行ごとにボタンを並べず、選んだ行の患者を「選んだ行の操作の帯」に大きく出してから操作させる（隣の行を押す誤りを防ぐ。UI-2-6）。
// 選んだ行は受付IDで持つ（行の位置で持たない。読み直しで並びが変わっても帯の患者は変わらない。5.3、HZ-010）。
// 画面の側から行を選ばない（#1363、HZ-015）：選ばれるのは、職員が選んだ受付と、職員が開いていた受付（initialSelect）だけ。なければ、どの行も選ばず、帯に操作を出さない。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
import { remainingRecordsText } from './remainingRecords'
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../auth/permissions'
import { guideMark, guideText, nextAppointmentText } from '../nextVisit/format'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { PatientsEnvContext, useFailureText } from '../patients/env'
import { formatBirth, formatDate, formatPatientNumber, sexLabels } from '../patients/format'
import { Button, Dialog, formatDateOf, Mark, Notice, PatientNumber, StateLabel, Table, ZeroLook, type Column, type MarkKind } from '../ui'
import { cancelEncounter, fetchEncounters, refreshEncounters, type EncounterList, type EncounterRow, type EncounterStatus, type StatusLabels } from './api'
import { InsuranceDialog } from './InsuranceDialog'
import { ENCOUNTER_SCREEN_PERM, encounterScreenLabels, encounterScreens, type EncounterScreen } from './openActions'
import { RevertDialog } from './RevertDialog'
import { StatusHistoryDialog } from './StatusHistoryDialog'
import { openWorkSummary, revertDoneText } from './revertText'
import { useReplaceStatusLabels, useStatusLabels } from './statusLabelsContext'
import { eligibilityRowLabels, type EligibilitySummary } from './insuranceApi'
import {
  attentionSummary,
  billingCell,
  billingFilterLabels,
  changedText,
  cancelHint,
  canCancelEncounter,
  formatServiceDate,
  formatTime,
  matchesBillingFilter,
  visitKindLabels,
  waitingText,
  type BillingFilter,
} from './format'
import styles from './ReceptionListScreen.module.css'

const PERM = {
  manage: 'appointment.manage',
  manageView: 'appointment.manage.view',
  ...ENCOUNTER_SCREEN_PERM,
  /** 問診（画面Q）を開く（読む権限。questionnaire-intake.md 17.2）。 */
  questionnaire: 'questionnaire.import.view',
} as const

type Props = {
  /** 行の患者を開く（patients-ui.md 2.2 の口。経路ごとに別の作りにしない）。 */
  onOpenPatient: (row: EncounterRow) => void
  /** ［受付を作る（患者を探す）］：患者を探す画面を開く（F2 と同じ）。 */
  onSearch: () => void
  /** ［診察画面を開く］（医師。14.3節）：行の患者を開いてから、その受付の診察画面（画面X）を開く。 */
  onOpenExam: (row: EncounterRow) => void
  /** ［会計連携を開く］（14.3節）：行の患者を開いてから、その受付の会計連携（画面B）を開く。 */
  onOpenBilling: (row: EncounterRow) => void
  /** ［予診を開く］（看護師。#531）：行の患者を開いてから、その受付の予診の面を開く。 */
  onOpenPreinterview?: (row: EncounterRow) => void
  /** 問診（画面Q）を開く。 */
  onOpenQuestionnaire?: (row: EncounterRow) => void
  /** ［次の予約を取る］（next-visit-guide.md 14.4）：行の患者を開いてから、この受付の目安から予約を作る段を開く。 */
  onBookNext?: (row: EncounterRow) => void
  /**
   * 処方箋（prescription-slips.md 17.1・17.9）。見る権限のない職員では null で、口も呼ばず、件数もボタンも置き場ごと出さない。
   * count は対応の件数（前の日を含む。'error' は読めなかった）、onReread は自動の読み直しのたびに件数だけを読み直す。
   */
  slips?: { readonly count: number | 'error' | null; readonly onReread: () => void; readonly onOpenAttention: () => void; readonly onOpen: (row: EncounterRow) => void } | null
  /** 職員が［一覧を読み直す］を押した（自動の反映では呼ばない。左の列の処方の訂正の下書きの件数を読み直す。prescriptions-ui.md 14.9）。 */
  onReread?: () => void
  /** 開いたときに選ぶ受付（［受付一覧で見る］の受付か、職員が開いていた受付。appointments.md 13.4、#1363）。なければ、どの行も選ばない。 */
  initialSelect?: string | null
}

type Load = { kind: 'loading' } | { kind: 'ok' } | { kind: 'failed'; message: string }

function physicianName(row: EncounterRow): string {
  return row.attendingPhysician.displayName ?? '（名前のない職員）'
}

/** 選んだ行・ダイアログの見出しに出す、患者と受付の文。 */
function rowIdentity(row: EncounterRow): string {
  return `患者ID ${formatPatientNumber(row.patientNumber)}  ${row.name}（${row.nameKana}）`
}

/** 資格確認のまとめの印の形（visual-design.md 5.4節の表）。「確認できなかった」だけを注意の形にし、「確認済み」は枠なしの控えめな文字。 */
const eligibilityMarkKinds: Record<EligibilitySummary, MarkKind> = {
  verified: 'muted',
  not_verified: 'caution',
  none: 'neutral',
  incomplete: 'neutral',
}

/**
 * 状態の列の2段目の印（#775 の1、visual-design.md 5.4節・VD-5-10）。順は 要対応：記録はすべて取消 → 処方の訂正中 → 処方はすべて取消 → 本日の検査あり → 資格確認 → 保険。
 * 注意の印を先頭に置き、折り返したときにも行の頭で読めるようにする。どの行にどの印を出すかの判定は、載せ替えの前のまま変えない：
 * 「要対応：記録はすべて取消」は状態によらず出し、ほかは取消の行には出さない。資格確認が読めていない行（eligibility が null）には
 * 資格確認の印を出さない（「確認済み」として扱わない。UI-6-10、HZ-146）。
 */
function statusMarks(row: EncounterRow): ReactNode[] {
  const marks: ReactNode[] = []
  if (row.recordsAllVoided) {
    marks.push(
      <Mark key="records" kind="caution">
        要対応：記録はすべて取消
      </Mark>,
    )
  }
  if (row.status === 'cancelled') return marks
  // 処方の訂正中（prescriptions-ui.md 14.11。HZ-141）：確定か破棄を医師に頼むまで、会計連携の送信と処方箋の印刷が止まるので注意の形
  if (row.prescriptionCorrectionInProgress === true) {
    marks.push(
      <Mark key="rx-correction" kind="caution">
        処方の訂正中
      </Mark>,
    )
  }
  // 処方はすべて取消（同じ節）：事実を示すだけで、この印だけではすることがないので枠だけにし、注意の件数に数えない
  if (row.prescriptionsAllCancelled === true) {
    marks.push(
      <Mark key="rx-cancelled" kind="neutral">
        処方はすべて取消
      </Mark>,
    )
  }
  // 戻した受付の印（#545、reception-list-remaining.md 14.4。HZ-160）。「診察終了」以後で戻したことのある受付だけ注意の形
  if (row.lastManualRevert !== null) {
    marks.push(
      <Mark key="reverted" kind="neutral">
        {`状態を戻した（${formatTime(row.lastManualRevert.at)}）`}
      </Mark>,
    )
  } else if (row.manualRevertCount >= 1) {
    marks.push(
      <Mark key="reverted" kind={afterExaminationStatuses.includes(row.status) ? 'caution' : 'neutral'}>
        状態を戻したことあり
      </Mark>,
    )
  }
  // 次回の目安と次の予約（next-visit-guide.md 14.4）：診察の後の行だけ。予約がなければ注意の形（会計の前に予約を取るきっかけ）
  const guide = guideMarkOf(row)
  if (guide !== null) {
    marks.push(
      <Mark key="next-guide" kind={guide.caution ? 'caution' : 'muted'}>
        {guide.text}
      </Mark>,
    )
  }
  // 処方箋の対応（prescription-slips.md 17.9）：両方なら、出回った紙の始末を先に出す
  const slip = slipMarkOf(row)
  if (slip !== null) {
    marks.push(
      <Mark key="slip" kind="caution">
        {slip}
      </Mark>,
    )
  }
  // 本日の検査あり（lab-orders-ui.md 8節）：数は出さない（指示の数で、項目の数ではないため）。数の読めない行（null）には出さない（見出しの文で知らせる）
  if (row.labDueCount !== null && row.labDueCount > 0) {
    marks.push(
      <Mark key="lab" kind="neutral">
        本日の検査あり
      </Mark>,
    )
  }
  if (guide !== null && (row.nextVisitLabCount ?? 0) > 0) {
    marks.push(
      <Mark key="next-lab" kind="neutral">
        次回の検査あり
      </Mark>,
    )
  }
  // 資格確認のまとめと、保険が選ばれていない受付（reception-insurance.md 6.3・6.4節。#530）。行の中だけの短い言葉で出す（ui-writing.md 6.5）
  // 2段目は印の単位で折り返すが、資格確認と保険の印は1つのまとまりにして、同じ行に並べる（#775 の1）
  const insurance: ReactNode[] = []
  if (row.eligibility !== null) {
    insurance.push(
      <Mark key="eligibility" kind={eligibilityMarkKinds[row.eligibility]}>
        {eligibilityRowLabels[row.eligibility]}
      </Mark>,
    )
  }
  if (row.insuranceSelected === false) {
    insurance.push(
      <Mark key="insurance" kind="neutral">
        保険：未選択
      </Mark>,
    )
  }
  if (insurance.length > 0) {
    marks.push(
      <span key="insurance-group" className={styles.markGroup}>
        {insurance}
      </span>,
    )
  }
  return marks
}

/** 行の処方箋の印（17.9）。 */
function slipMarkOf(row: EncounterRow): string | null {
  if (row.prescriptionSlipSettlementRequired === true) return '処方箋：古い紙の始末が要る'
  return row.prescriptionSlipReissueRequired === true ? '処方箋：刷り待ち' : null
}

/** 行に次回の目安の印を出すなら、その文（14.4）。診察の後の行だけで、応答に項目がなければ「未記録」と読まずに出さない（UI-6-10）。 */
function guideMarkOf(row: EncounterRow): { text: string; caution: boolean } | null {
  if (row.nextVisitGuide === undefined || !afterExaminationStatuses.includes(row.status)) return null
  return guideMark(row.nextVisitGuide, row.nextAppointment, formatDateOf(row.acceptedAt).replaceAll('/', '-'))
}

/**
 * 状態の列に注意の形の印がある受付か（14.5 の「状態の列の注意：N件」。PR #872 の申し送り1、HZ-146）。statusMarks の注意の形と同じ条件：
 * 要対応：記録はすべて取消（状態によらない）、資格確認：確認できなかった、状態を戻したことあり（注意の形のとき）、次回の目安があり予約がない（#539）、処方箋の対応（#996）、処方の訂正中（#1071）。
 */
function hasStatusCaution(row: EncounterRow): boolean {
  if (row.recordsAllVoided) return true
  if (row.status === 'cancelled') return false
  if (row.eligibility !== null && eligibilityMarkKinds[row.eligibility] === 'caution') return true
  if (guideMarkOf(row)?.caution === true || slipMarkOf(row) !== null || row.prescriptionCorrectionInProgress === true) return true
  return row.lastManualRevert === null && row.manualRevertCount >= 1 && afterExaminationStatuses.includes(row.status)
}

/** 診察の後の状態（会計連携に送る・送った後）。戻したことのある受付の印を注意の形にし（14.4）、次回の目安の印を出す（next-visit-guide.md 14.4）。 */
const afterExaminationStatuses: readonly EncounterStatus[] = ['examination_finished', 'awaiting_billing', 'settled']

/** 状態の絞り込み（14.3）。［予診待ち］［診察待ち］は状態の組の名前で、設定で変わらない。［診察終了］［会計待ち］は状態の名前（設定の名前）を使う。 */
type StatusFilter = 'all' | 'preinterview_wait' | 'exam_wait' | 'examination_finished' | 'awaiting_billing'

const statusFilterOrder: readonly StatusFilter[] = ['all', 'preinterview_wait', 'exam_wait', 'examination_finished', 'awaiting_billing']

function statusFilterName(f: StatusFilter, labels: StatusLabels): string {
  switch (f) {
    case 'all':
      return 'すべて'
    case 'preinterview_wait':
      return '予診待ち'
    case 'exam_wait':
      return '診察待ち'
    default:
      return labels[f]
  }
}

function matchesStatusFilter(row: EncounterRow, f: StatusFilter): boolean {
  switch (f) {
    case 'all':
      return true
    case 'preinterview_wait':
      return row.status === 'accepted'
    case 'exam_wait':
      return row.status === 'accepted' || row.status === 'pre_examined'
    default:
      return row.status === f
  }
}

/** 自動の反映の間隔（13節・7.4）。 */
const REFRESH_MS = 15_000

/** 画面を開いてから、利用者がフォーカスを動かしていない（何も選んでいないか、開いたときの要素のまま）。 */
function focusUntouchedSince(atOpen: Element | null): boolean {
  const now = document.activeElement
  return now === null || now === document.body || now === atOpen
}

/** 帯の操作のボタン。並びは職種によらず固定（5.3、P-11）。見えるものの先頭が、その職種の Enter の既定の操作になる。 */
type BandAction = { label: string; run: () => void; isDefault: boolean }

export function ReceptionListScreen({ onOpenPatient, onSearch, onOpenExam, onOpenBilling, onOpenPreinterview, onOpenQuestionnaire, onBookNext, slips = null, onReread, initialSelect = null }: Props) {
  const canManage = useHasPermission(PERM.manage)
  const canExam = useHasPermission(PERM.exam)
  const canBilling = useHasPermission(PERM.billing)
  const canQuestionnaire = useHasPermission(PERM.questionnaire) && onOpenQuestionnaire !== undefined
  const canPreinterview = useHasPermission(PERM.preinterview) && onOpenPreinterview !== undefined
  const canOpen = useHasPermission(PERM.read)
  /** 状態の履歴を読める（7.3 の口の権限。表示の補助で、許可はサーバー）。 */
  const canViewHistory = useHasPermission(PERM.manageView)
  const env = useContext(PatientsEnvContext)
  const [list, setList] = useState<EncounterList | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selectedId, setSelectedId] = useState<string | null>(null)
  /** 選んでいた受付が、読み直した一覧になかったので選びを外した（帯の文で知らせる。別の行を選んだら消す）。 */
  const [selectionGone, setSelectionGone] = useState(false)
  /**
   * 会計連携の絞り込み（billing-link-m3-ui.md 6.3）。画面の中だけで絞り、API は変えない。タブの中に持ち、読み直しでは保つ。
   * 画面を開き直したら「すべて」に戻す（この部品を作り直すので、初めの値に戻る）。
   */
  const [filter, setFilter] = useState<BillingFilter>('all')
  /** 状態の絞り込み（14.3）。会計連携の絞り込みと同じく、タブの中に持ち、読み直しでは保つ。 */
  const [statusFilter, setStatusFilter] = useState<StatusFilter>('all')
  /** 担当医の絞り込み（14.3）：'all'・'mine'（自分の担当）・職員ID。 */
  const [physicianFilter, setPhysicianFilter] = useState<string>('all')
  const [cancelTarget, setCancelTarget] = useState<EncounterRow | null>(null)
  /** 状態を戻す窓の対象（押したときの行。14.7）。 */
  const [revertTarget, setRevertTarget] = useState<EncounterRow | null>(null)
  /** 状態の履歴の窓の対象（14.10）。 */
  const [historyTarget, setHistoryTarget] = useState<EncounterRow | null>(null)
  /** 戻した後の、受付に残るものの注意（14.7 の 200 の行）。 */
  const [revertLeft, setRevertLeft] = useState<string | null>(null)
  /** 自動の読み直しが続けて失敗した（14.5）。 */
  const [stalled, setStalled] = useState(false)
  /** 状態の列を右の端に留めているか（留まっていなければ、見出しの行で右にあることを知らせる。#965）。 */
  const [statusPinned, setStatusPinned] = useState(true)
  /** 右の端に留めた状態の列が、会計連携の列に掛かっているか（掛かっていれば、見出しの行で知らせる。#1310）。 */
  const [billingCovered, setBillingCovered] = useState(false)
  /**
   * 一覧の応答の順（13節・14.5。HZ-165）：人の口の読みと自動の読み直しに、頼んだ順の番号を振る。後に頼んだ応答を当てた後は、先に頼んだ応答を捨てる。
   */
  const issued = useRef(0)
  const applied = useRef(0)
  /** 読み終えるたびに進める（次の自動の読み直しを、前の読みから15秒後にする）。 */
  const [readTick, setReadTick] = useState(0)
  const listRef = useRef<EncounterList | null>(null)
  useEffect(() => {
    listRef.current = list
  }, [list])
  const [insuranceTarget, setInsuranceTarget] = useState<EncounterRow | null>(null)
  const [done, setDone] = useState<string | null>(null)
  /** 受付の取消で予約が戻らなかった（予約から作った受付なのに restoredAppointmentId がない。HZ-206。appointments.md 13.10）。 */
  const [notRestored, setNotRestored] = useState(false)
  /** 読む求め。n を進めると読み直す。select はその後に選ぶ受付、focus はその行にフォーカスを移すか。 */
  const [request, setRequest] = useState<{ n: number; select?: string; focus: boolean }>({ n: 0, focus: true, select: initialSelect ?? undefined })
  /**
   * 読み終えた後にフォーカスを移す行（n は求めの番号。同じ行でも求めのたびに移す）。
   * 一度だけ当てる：表が当て終えたら null に戻す。表が出ていなくて当てられなかった求めも、絞り込みを変えたときと次の読み直しで捨てる。
   * 残すと、表が描き直されたとき（絞り込みで0件になって表が消え、行が戻ったときなど）に前の求めが当たり直し、
   * 利用者の操作なしに選んだ受付（帯の患者）が変わる（HZ-010。PR #872 のレビューの M1）。
   */
  const [focusTarget, setFocusTarget] = useState<{ key: string; n: number } | null>(null)
  /** いま選んでいる受付（読み終えたときに、選び直す行を決めるために効果の中から読む）。 */
  const selectedRef = useRef<string | null>(null)
  useEffect(() => {
    selectedRef.current = selectedId
  }, [selectedId])
  /** 読み直しを頼んだ後に、職員が行を選んだか。選んでいれば、届いた応答で前の行へ戻さない（#1363、HZ-015）。 */
  const chosenSince = useRef(false)
  /** 職員が行を選んだ。 */
  const choose = (row: EncounterRow) => {
    chosenSince.current = true
    setSelectedId(row.encounterId)
    setSelectionGone(false)
  }
  /** 一覧の区画。どの行も選んでいないときのフォーカスの置き場（areaFocus を進めるたびに1回移す）。 */
  const listAreaRef = useRef<HTMLDivElement>(null)
  const [areaFocus, setAreaFocus] = useState(0)
  useLayoutEffect(() => {
    if (areaFocus > 0) listAreaRef.current?.focus()
  }, [areaFocus])
  /** 状態の［すべて］（［絞り込みを外す］を押したら、ここへフォーカスを移す。押したボタンが消えるため。14.3、UI-7-6。PR #924 の M5）。 */
  const allStatusRef = useRef<HTMLButtonElement>(null)
  /**
   * 画面を開いたときにフォーカスがあった要素（初めの読み込みの後に、行へフォーカスを移してよいかを決める）。
   * ログインの直後の行き先になったので（experience-design.md 3.5。#819）、読み込みの間に利用者が帯1の［ログアウト］などへ
   * フォーカスを移していたら、読み終えたときに行へ奪い取らない（奪うと、Enter が行の既定の操作になり、別の操作が働く）。
   */
  const focusAtOpen = useRef<Element | null>(null)
  useEffect(() => {
    focusAtOpen.current = document.activeElement
  }, [])

  const reload = useCallback((after?: { select?: string; focus?: boolean }) => {
    setLoad({ kind: 'loading' })
    setFocusTarget(null)
    chosenSince.current = false
    setRequest((r) => ({ n: r.n + 1, select: after?.select, focus: after?.focus ?? false }))
  }, [])

  /** 絞り込みを変える。当てていないフォーカスの求めは捨てる（変えた後に表が出ても、前の求めで行へ移さない）。 */
  const changeFilter = (next: BillingFilter) => {
    setFilter(next)
    setFocusTarget(null)
  }

  useEffect(() => {
    let live = true
    const mine = ++issued.current
    fetchEncounters()
      .then((r) => {
        if (!live) return
        setReadTick((t) => t + 1)
        if (!r.ok) {
          setLoad({ kind: 'failed', message: '受付一覧を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。' })
          return
        }
        if (mine < applied.current) {
          // 後に頼んだ自動の読み直しの応答を、もう当てている（古い一覧で上書きしない。HZ-165）
          setLoad({ kind: 'ok' })
          return
        }
        applied.current = mine
        setStalled(false)
        const wanted = chosenSince.current ? selectedRef.current : (request.select ?? selectedRef.current)
        // 選ぶ受付が分からない・一覧にないときは、代わりの行を選ばない（#1363、HZ-015）
        const chosen = wanted !== null && r.value.items.some((i) => i.encounterId === wanted) ? wanted : null
        setList(r.value)
        setLoad({ kind: 'ok' })
        setSelectedId(chosen)
        setSelectionGone(wanted !== null && chosen === null)
        // 初めの読み込みは、その間に利用者がフォーカスを動かしていなければ移す。読み直しの求め（取消・保険の窓の後）は、求めのとおり移す
        // 移す先は選んだ行。どの行も選んでいなければ一覧の区画（そこから ↓ か Tab で先頭の行に入る。Enter では何も開かない）
        // 待つ間に職員が行を選んでいたら動かさない（選んだ行が消えたときだけ、一覧の区画へ）
        if (chosenSince.current) {
          if (chosen === null && listAreaRef.current?.contains(document.activeElement) === true) setAreaFocus((n) => n + 1)
        } else if (request.focus && (request.n > 0 || focusUntouchedSince(focusAtOpen.current))) {
          if (chosen !== null) setFocusTarget({ key: chosen, n: request.n })
          else if (wanted !== null || r.value.items.length > 0) setAreaFocus((n) => n + 1)
        }
      })
      .catch((e: unknown) => {
        if (!live) return
        setReadTick((t) => t + 1)
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          setLoad({ kind: 'failed', message: 'この画面を使う権限がありません。必要なら管理者に頼んでください。' })
          return
        }
        setLoad({
          kind: 'failed',
          message:
            e instanceof NetworkError
              ? '受付一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。'
              : '受付一覧を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。',
        })
      })
    return () => {
      live = false
    }
  }, [request, env])

  /**
   * 自動の反映（13節・7.4・14.5）：一覧が見えている間、前の読みから15秒ごとに読み直しの口を呼ぶ。変わっていれば行をその場で差し替え、
   * 選んだ受付（受付ID）とフォーカスのある行は保つ（帯の患者は変わらない。HZ-010）。続けて2回失敗したら、時刻を注意の形にする。
   */
  const failures = useRef(0)
  const waitingVisible = useRef(false)
  const rereadSlips = slips?.onReread
  const runRefresh = useCallback(() => {
    const current = listRef.current
    if (current === null || current.listVersion === null) return
    if (document.visibilityState === 'hidden') {
      waitingVisible.current = true
      return
    }
    // 処方箋の対応の件数も一緒に読み直す（前の日の受付の訂正では、今日の一覧の版が変わらない。17.9）
    rereadSlips?.()
    const mine = ++issued.current
    refreshEncounters(current.serviceDate, current.listVersion)
      .then((r) => {
        if (!r.ok) throw new Error('読み直しに失敗')
        failures.current = 0
        setStalled(false)
        if (mine < applied.current) return // 後に頼んだ読みを当てた後（HZ-165）
        applied.current = mine
        const v = r.value
        if (v.changed) {
          setList(v.list)
          const chosen = selectedRef.current
          if (chosen !== null && !v.list.items.some((i) => i.encounterId === chosen)) {
            // 選んでいた受付が消えた：選びを外す。消える行にあったフォーカスは一覧の区画に残す（ほかの所にあれば奪わない）
            setSelectedId(null)
            setSelectionGone(true)
            if (listAreaRef.current?.contains(document.activeElement) === true) setAreaFocus((n) => n + 1)
          }
        } else setList((l) => (l === null ? l : { ...l, serverNow: v.serverNow }))
      })
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        failures.current++
        if (failures.current >= 2) setStalled(true)
      })
      .finally(() => setReadTick((t) => t + 1))
  }, [env, rereadSlips])

  const hasList = list !== null
  useEffect(() => {
    if (!hasList) return
    const timer = setTimeout(runRefresh, REFRESH_MS)
    return () => clearTimeout(timer)
  }, [readTick, hasList, runRefresh])

  useEffect(() => {
    const onVisible = () => {
      if (document.visibilityState === 'visible' && waitingVisible.current) {
        waitingVisible.current = false
        runRefresh()
      }
    }
    document.addEventListener('visibilitychange', onVisible)
    return () => document.removeEventListener('visibilitychange', onVisible)
  }, [runRefresh])

  // 状態の名前：一覧の応答の値を出し、共有の名前（ほかの画面が使う）もその値で差し替える（14.9）。応答になければ共有の名前
  const sharedLabels = useStatusLabels()
  const replaceSharedLabels = useReplaceStatusLabels()
  const listLabels = list?.statusLabels ?? null
  useEffect(() => {
    if (listLabels !== null) replaceSharedLabels(listLabels)
  }, [listLabels, replaceSharedLabels])
  const labels: StatusLabels = listLabels ?? sharedLabels
  const allItems = list?.items ?? []
  // 担当医の絞り込みの選択肢（14.3）：すべて・自分の担当（医師だけ）・その日の担当医（名前の順）。件数は取消を除いた数
  const viewer = list?.viewerStaffId ?? null
  const liveRows = allItems.filter((i) => i.status !== 'cancelled')
  const physicianOptions = [...new Map(allItems.map((i) => [i.attendingPhysician.staffId, physicianName(i)])).entries()]
    .map(([staffId, name]) => ({ staffId, name, count: liveRows.filter((i) => i.attendingPhysician.staffId === staffId).length }))
    .sort((a, b) => a.name.localeCompare(b.name, 'ja'))
  const showMine = canExam && viewer !== null
  const physicianWanted = physicianFilter === 'all' ? null : physicianFilter === 'mine' ? (showMine ? viewer : null) : physicianFilter
  const items = allItems.filter(
    (i) => matchesBillingFilter(i, filter) && matchesStatusFilter(i, statusFilter) && (physicianWanted === null || i.attendingPhysician.staffId === physicianWanted),
  )
  const physicianFilterName =
    physicianWanted === null ? null : physicianFilter === 'mine' ? '自分の担当' : (physicianOptions.find((o) => o.staffId === physicianWanted)?.name ?? '担当医')
  const filterNames = [statusFilter !== 'all' ? statusFilterName(statusFilter, labels) : null, physicianFilterName, filter !== 'all' ? billingFilterLabels[filter] : null]
    .filter((n) => n !== null)
    .join('・')
  const filtering = filterNames !== ''
  // 絞り込みで隠れた行は選ばない（隠れた行を選んだまま、操作の帯から別の患者の操作をしない。6.3）。
  const selected = items.find((i) => i.encounterId === selectedId) ?? null
  /**
   * 選んでいた受付が絞り込み（自動の反映で状態が変わって外れたときを含む）で隠れたか（14.3 の「選んだ行」。PR #924 の画面の確認の M8）。
   * 隠れている間は、帯にも操作にもその受付を使わず（selected が null）、帯でそのことを知らせる。別の行を自動で選ばない（HZ-010）。
   * 受付ID は持ったままにするので、絞り込みを外すと、職員が選んだ同じ受付が帯に戻る（別の受付にはならない）。
   */
  const selectionHidden = list !== null && selectedId !== null && selected === null && filtering && allItems.some((i) => i.encounterId === selectedId)
  const busy = load.kind === 'loading'

  const screensOf = (row: EncounterRow) => encounterScreens(row.status, { open: canOpen, exam: canExam, preinterview: canPreinterview, billing: canBilling })
  const openScreen = (screen: EncounterScreen, row: EncounterRow) => {
    if (screen === 'exam') onOpenExam(row)
    else if (screen === 'preinterview') onOpenPreinterview?.(row)
    else onOpenBilling(row)
  }

  /** 行の上の Enter（とダブルクリック）で働く既定の操作（14.3節）。開ける画面の先頭（reception/openActions.ts）、なければ患者を開く。取消の行では何もしない。 */
  const defaultAction = (row: EncounterRow) => {
    if (busy || row.status === 'cancelled' || !canOpen) return
    const first = screensOf(row)[0]
    if (first !== undefined) openScreen(first, row)
    else onOpenPatient(row)
  }

  /** 選んだ行の帯のボタン（取消の行には［問診を開く］だけを出す）。並びは固定：診察画面 → 予診 → 会計連携 → 問診 → 患者 → 保険と資格確認 → 処方箋 → 次の予約。先頭が defaultAction と同じ操作になる。 */
  const bandActions = (row: EncounterRow): BandAction[] => {
    // 取り消した受付は、問診だけを開ける（別の患者の問診票が残っていたら、画像の取り除きと結び付けの取消ができる。questionnaire-intake.md 17.11）
    if (row.status === 'cancelled') return canOpen && canQuestionnaire ? [{ label: '問診を開く', run: () => onOpenQuestionnaire?.(row), isDefault: false }] : []
    const opens: { label: string; run: () => void; show: boolean }[] = [
      ...screensOf(row).map((screen) => ({ label: encounterScreenLabels[screen], run: () => openScreen(screen, row), show: true })),
      { label: '問診を開く', run: () => onOpenQuestionnaire?.(row), show: canOpen && canQuestionnaire },
      { label: '患者を開く', run: () => onOpenPatient(row), show: canOpen },
    ]
    const shown = opens.filter((a) => a.show).map((a, i) => ({ label: a.label, run: a.run, isDefault: i === 0 }))
    if (canManage) shown.push({ label: '保険と資格確認', run: () => setInsuranceTarget(row), isDefault: false })
    if (slips !== null && canOpen) shown.push({ label: '処方箋を印刷する', run: () => slips.onOpen(row), isDefault: false })
    if (canManage && canOpen && onBookNext !== undefined) shown.push({ label: '次の予約を取る', run: () => onBookNext(row), isDefault: false })
    return shown
  }

  const cancelled = allItems.filter((i) => i.status === 'cancelled').length
  // 「本日の検査あり」の受付の数（lab-orders-ui.md 8節）。取消の行は数えない。数の読めない行があれば件数を出さず「確かめられませんでした」にする（0件と見分ける。UI-6-10）。
  const live = allItems.filter((i) => i.status !== 'cancelled')
  const labDueUnknown = live.some((i) => i.labDueCount === null)
  const labDue = live.filter((i) => (i.labDueCount ?? 0) > 0).length
  const asOf = list === null ? null : formatTime(list.serverNow)

  const columns: Column<EncounterRow>[] = [
    {
      // 受付時刻と待ち時間は1つの列の2段にする（会計連携を横に送らずに読める場所に置く幅を空けるため。#1310）
      key: 'accepted',
      header: '受付・待ち',
      noWrap: true,
      cell: (row) => (
        <>
          <span className={styles.line}>
            {formatTime(row.acceptedAt)}
            {row.appointmentId !== null && <span className={styles.appointment}>予約</span>}
          </span>
          <span className={styles.line}>{list === null ? '―' : waitingText(row, list.serverNow)}</span>
        </>
      ),
    },
    // 患者ID・氏名・カナは、一覧を横にスクロールしても左に留める（ui-writing.md UW-6-6、HZ-010。PR #828 の申し送り R1）。
    // 患者ID〜生年月日・性別は、右の端に留める状態の列に覆わせない（keepClear。入らない幅では状態の列を留めない。PR #872 の S2）。
    // 「選択中」は患者ID の下に出す（先頭の列は2段なので、置くと選んだ行だけ3段になる。左に留める列なので横に送っても見える。#1310）
    { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, keepClear: true, showsSelected: true, cell: (row) => <PatientNumber value={row.patientNumber} /> },
    {
      // 氏名もカナも省略せず、全角12字で折り返す（長い氏名・カナの日にも状態の列と両方が区画に入るように。取り違え防止の手がかりなので字は落とさない。VD-6-2、#965）
      key: 'name',
      header: '氏名',
      sticky: true,
      keepClear: true,
      cell: (row) => (
        <>
          <span className={styles.person}>{row.name}</span>
          <RowIdentityMarks row={row} />
        </>
      ),
    },
    { key: 'kana', header: 'カナ', sticky: true, keepClear: true, cell: (row) => <span className={styles.person}>{row.nameKana}</span> },
    {
      // 生年月日と、年齢・性別を1つの列の2段にする（UI-3-1 と同じ順。段の中では折り返さない。#1310）
      key: 'birth',
      header: '生年月日・性別',
      noWrap: true,
      keepClear: true,
      cell: (row) => (
        <>
          <span className={styles.line}>{formatDate(row.birthDate)}</span>
          <span className={styles.line}>{`満${row.age}歳・${sexLabels[row.sex]}`}</span>
        </>
      ),
    },
    {
      key: 'billing',
      header: '会計連携',
      // 生年月日・性別のすぐ右に置き、できれば右の端に留めた状態の列に覆わせない（1366 の幅で横に送らずに読めるように。#1310）
      preferClear: true,
      cell: (row) => {
        const billing = billingCell(row)
        // 要対応の文は注意の印（5.4節）。それ以外の文（未送信・受理・―など）は素の文字のまま。この列だけ文で折り返してよい
        return <span className={styles.billing}>{billing.attention ? <Mark kind="caution">{billing.text}</Mark> : billing.text}</span>
      },
    },
    { key: 'department', header: '診療科', noWrap: true, cell: (row) => row.department.name },
    { key: 'physician', header: '担当医', noWrap: true, cell: (row) => physicianName(row) },
    { key: 'visit', header: '来院', noWrap: true, cell: (row) => visitKindLabels[row.visitKind] },
    {
      key: 'status',
      header: '状態',
      // 状態の列は、一覧が横にはみ出しても右の端に留める（HZ-146・HZ-501・UI-4-3。PR #872 の臨床安全の必須 S1）。
      // 列の並び（5.3）は変えず、横に送らなくても、受付の状態のラベルと注意の印・本日の検査ありが見えるようにする。
      // ただし患者を見分ける列（keepClear）と両方が区画に入る幅のときだけ留める。入らない幅（狭い画面・拡大）では留めず、
      // 状態の列は横に送って見る。そのときも本日の検査あり・会計連携の要対応の件数は見出しの行に出る（PR #872 の S2）
      stickyEnd: true,
      cell: (row) => {
        const marks = statusMarks(row)
        return (
          <span className={styles.status}>
            {/* 受付の状態はラベルにする（5.3節・UI-4-3）。状態ごとに色を付けない（VD-2-7）。取消は「取消」の形 */}
            {row.status === 'cancelled' ? <StateLabel kind="voided" /> : <StateLabel kind="plain">{labels[row.status]}</StateLabel>}
            {marks.length > 0 && <span className={styles.marks}>{marks}</span>}
          </span>
        )
      },
    },
  ]

  const actions = selected === null ? [] : bandActions(selected)
  const cancelReason = selected === null || selected.status === 'cancelled' || !canManage ? null : cancelHint(selected)
  // ［状態を戻す］の出し分け（14.6 の表。表示の補助で、許可はサーバー）：戻せる行で、要る操作を持つ職員だけに出す。会計連携の止めがあれば押せない形
  const revertOf = (row: EncounterRow) =>
    row.status !== 'cancelled' && row.revert !== null && row.statusSequence !== null && (row.revert.operation === PERM.exam ? canExam : row.revert.operation === PERM.manage ? canManage : false)
      ? row.revert
      : null
  const revertOption = selected === null ? null : revertOf(selected)
  const revertBlocked = revertOption !== null && revertOption.blockedBy !== null
  const hint = [revertBlocked ? '会計連携で送信などが始まったため、状態を戻せません' : null, cancelReason].filter((h) => h !== null && h !== '').join('／')
  /** 帯の下の行の左：戻した受付の長い言葉（14.4 の表）。 */
  const revertedText =
    selected === null || selected.status === 'cancelled'
      ? null
      : selected.lastManualRevert !== null
        ? `状態を戻しました：${formatTime(selected.lastManualRevert.at)} ${selected.lastManualRevert.by.displayName ?? '（名前のない職員）'}（「${labels[selected.lastManualRevert.from]}」から）`
        : selected.manualRevertCount >= 1
          ? `この受付は状態を戻したことがあります（${selected.manualRevertCount}回）`
          : null

  return (
    <section aria-labelledby="reception-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行（留める） */}
        <div className={styles.head}>
          <div className={styles.headLine}>
            <h1 id="reception-title" className={styles.title}>
              受付一覧
            </h1>
            {list !== null && (
              <>
                <span className={styles.headItem}>{formatServiceDate(list.serviceDate)}</span>
                <span className={styles.headItem}>
                  受付 {allItems.length}件（うち取消 {cancelled}件）
                </span>
                <span className={styles.headItem}>{attentionSummary(allItems)}</span>
                <span className={styles.headItem} data-testid="lab-due-total">
                  本日の検査あり：{labDueUnknown ? '確かめられませんでした' : `${labDue}件`}
                </span>
              </>
            )}
          </div>
          <div className={styles.headLine}>
            <span role="status" className={[styles.asOf, stalled && !busy ? styles.asOfStalled : ''].filter(Boolean).join(' ')}>
              {busy
                ? '読み込んでいます…'
                : asOf === null
                  ? ''
                  : load.kind === 'failed'
                    ? `${asOf} 時点の内容（読み直しに失敗）`
                    : stalled
                      ? `${asOf} 時点の内容（自動の読み直しが止まっています）`
                      : `${asOf} 時点の内容`}
            </span>
            {/* 読み込み中も disabled にせず aria-disabled で押しても何もしない形にし、フォーカスをボタンに残す（14.5。disabled だとフォーカスが body へ落ちる） */}
            <Button
              aria-disabled={busy || undefined}
              onClick={() => {
                if (busy) return
                reload()
                onReread?.()
              }}
            >
              一覧を読み直す
            </Button>
            {list !== null && <span className={styles.headItem}>状態の列の注意：{allItems.filter(hasStatusCaution).length}件</span>}
            {list !== null && items.length > 0 && !statusPinned && (
              <span className={[styles.headItem, styles.pinNote].join(' ')} data-testid="status-column-note">
                状態の列は右にあります（横に送ると見えます）
              </span>
            )}
            {/* 会計連携の文が途中で切れて「受理」だけに読めることがあるので、掛かっているあいだは知らせる（#1310、HZ-107） */}
            {list !== null && items.length > 0 && billingCovered && (
              <span className={[styles.headItem, styles.pinNote].join(' ')} data-testid="billing-column-note">
                会計連携の列の一部が状態の列に隠れています（横に送ると見えます）
              </span>
            )}
            {/* 処方箋の対応（prescription-slips.md 17.9）：前の日の受付の分も数えるので、今日の一覧の行の数とは合わない。0件でも出す。
                件数が届く前から同じ所に出し、届いたときに見出しの高さと一覧の行の位置を動かさない（V-05。PR #1082） */}
            {slips !== null && (
              <Button variant="quiet" onClick={slips.onOpenAttention}>
                {slips.count === null ? '処方箋の対応：読み込んでいます…' : slips.count === 'error' ? '処方箋の対応：（件数を読み込めません）' : `処方箋の対応：${slips.count}件（前の日を含む）`}
              </Button>
            )}
            <span className={styles.spacer} />
            {canOpen && <Button onClick={onSearch}>受付を作る（患者を探す）</Button>}
          </div>
        </div>
        {/* ② 絞り込みの行（留める）。M3-16 の状態・担当医の絞り込みは、この行の会計連携の左に入る */}
        {list !== null && (
          <div className={styles.filters}>
            <span className={styles.filter} role="group" aria-label="状態で絞る">
              <span aria-hidden="true">状態</span>
              <span className={styles.statusButtons}>
                {statusFilterOrder.map((f) => (
                  <Button
                    key={f}
                    ref={f === 'all' ? allStatusRef : undefined}
                    variant="quiet"
                    aria-pressed={statusFilter === f}
                    onClick={() => {
                      setStatusFilter(f)
                      setFocusTarget(null)
                      setDone(null)
                    }}
                  >
                    {statusFilterName(f, labels)}
                  </Button>
                ))}
              </span>
            </span>
            <span className={styles.filter}>
              <label htmlFor="reception-physician-filter">担当医</label>
              <select
                id="reception-physician-filter"
                className={styles.select}
                value={physicianFilter}
                onChange={(e) => {
                  setPhysicianFilter(e.target.value)
                  setFocusTarget(null)
                  setDone(null)
                }}
              >
                <option value="all">すべて</option>
                {showMine && (
                  <option value="mine">
                    自分の担当（{physicianOptions.find((o) => o.staffId === viewer)?.name ?? '担当の受付なし'}）（{liveRows.filter((i) => i.attendingPhysician.staffId === viewer).length}件）
                  </option>
                )}
                {physicianOptions.map((o) => (
                  <option key={o.staffId} value={o.staffId}>
                    {o.name}（{o.count}件）
                  </option>
                ))}
              </select>
            </span>
            <span className={styles.filter}>
              <label htmlFor="reception-billing-filter">会計連携で絞る</label>
              <select
                id="reception-billing-filter"
                className={styles.select}
                value={filter}
                onChange={(e) => {
                  changeFilter(e.target.value as BillingFilter)
                  setDone(null)
                }}
              >
                {(Object.keys(billingFilterLabels) as BillingFilter[]).map((f) => (
                  <option key={f} value={f}>
                    {billingFilterLabels[f]}
                  </option>
                ))}
              </select>
            </span>
            {filtering && (
              <span className={styles.filter}>
                {/* 何で絞っているかは、押しているボタンと欄の値で読む（14.3。文に絞り込みの名前を入れると長くなり、1366 の幅で行が折れる。PR #924 の M7） */}
                <span role="status">
                  絞り込み中　{items.length}件／全 {allItems.length}件
                </span>
                <Button
                  onClick={() => {
                    changeFilter('all')
                    setStatusFilter('all')
                    setPhysicianFilter('all')
                    // 押したボタンは消えるので、状態の［すべて］へ移す（14.3、UI-7-6。PR #924 の M5）
                    allStatusRef.current?.focus()
                  }}
                >
                  絞り込みを外す
                </Button>
              </span>
            )}
          </div>
        )}
        {/* ③ 知らせ（あるときだけ）。一覧と一緒にスクロールさせない */}
        {(done !== null || notRestored || revertLeft !== null || load.kind === 'failed') && (
          <div className={styles.notices}>
            {done !== null && <Notice kind="done">{done}</Notice>}
            {revertLeft !== null && <Notice kind="warning">{revertLeft}</Notice>}
            {notRestored && (
              <Notice kind="warning">
                要確認：受付は取り消しましたが、結び付いていた予約を予約済みに戻せませんでした（予約の状態が受付と食い違っています）。予約一覧で確かめ、管理者に知らせてください。
              </Notice>
            )}
            {load.kind === 'failed' && <Notice kind="error">{load.message}</Notice>}
          </div>
        )}
        {/* ④ 一覧（残りの高さ。この区画の中だけスクロールし、列の見出しは留める） */}
        <div className={styles.listArea}>
          <div
            ref={listAreaRef}
            className={styles.list}
            tabIndex={-1}
            onKeyDown={(e) => {
              // 区画にフォーカスがあるとき：↓ で表に入る（選んでいる行、なければ先頭の行。Tab で入る行と同じ）。Enter は何もしない
              if (e.target !== e.currentTarget || e.key !== 'ArrowDown') return
              const entry = e.currentTarget.querySelector<HTMLElement>('tbody tr[tabindex="0"]')
              if (entry === null) return
              e.preventDefault()
              entry.focus()
            }}
          >
            {list === null && busy && (
              <p role="status" className={styles.message}>
                本日の受付を読み込んでいます…
              </p>
            )}
            {list !== null && allItems.length === 0 && load.kind === 'ok' && <p className={styles.message}>本日（{formatServiceDate(list.serviceDate)}）の受付はまだありません。</p>}
            {list !== null && allItems.length > 0 && items.length === 0 && (
              <p className={styles.message}>
                {filterNames}の受付はありません（絞り込み中。全 {allItems.length}件）。
              </p>
            )}
            {items.length > 0 && (
              <Table
                caption="本日の受付（受付時刻の早い順）。↑↓ で行を選び、Enter で開きます"
                captionHidden
                columns={columns}
                onStickyEndChange={(pinned, covering) => {
                  setStatusPinned(pinned)
                  setBillingCovered(covering)
                }}
                rows={items}
                rowKey={(row) => row.encounterId}
                rowLabel={(row) => `${formatTime(row.acceptedAt)} 受付  ${rowIdentity(row)}  ${row.department.name}  ${labels[row.status]}`}
                emptyText=""
                selectedKey={selectedId}
                isVoided={(row) => row.status === 'cancelled'}
                onSelect={choose}
                onRowFocus={choose}
                onOpen={defaultAction}
                focusRequest={focusTarget}
                onFocusRequestHandled={() => setFocusTarget(null)}
              />
            )}
          </div>
          <span aria-hidden="true" className={styles.listRing} />
        </div>
        {/* ⑤ 選んだ行の帯（下に留める）。初めの読み込みの間は出さない（前の内容がない） */}
        {list !== null && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            <div className={styles.bandTop}>
              <div className={styles.bandTexts}>
                <p className={styles.bandIdentity}>
                  {selected === null ? (
                    selectionHidden ? (
                      '選んだ受付は一覧にありません（絞り込みから外れました）。一覧の行を選んでください。'
                    ) : selectionGone ? (
                      '選んだ受付は一覧にありません。一覧の行を選んでください。'
                    ) : (
                      '受付を選んでいません。一覧の行を選んでください。'
                    )
                  ) : (
                    <>
                      選んだ行：患者ID <PatientNumber value={selected.patientNumber} />
                      {/* 性別も帯の識別の文に入れる（14.4・14.6 の見本。状態の列が右の端に留まって性別の列が覆われても帯で読める。PR #924 の M6・Q4） */}
                      {`　${selected.name}（${selected.nameKana}）　${formatBirth(selected.birthDate, selected.age)}　${sexLabels[selected.sex]}　${formatTime(selected.acceptedAt)} 受付　${selected.department.name}`}
                    </>
                  )}
                </p>
                {/* 帯の2行目（next-visit-guide.md 14.4）：行の状態によらず、目安・次回の検査・次の予約を長い言葉で並べる。選んでいないときも高さを取る（P-11） */}
                <p className={styles.bandNext}>
                  {selected !== null && selected.status !== 'cancelled' && (
                    <>
                      {selected.nextVisitGuide !== undefined && (
                        <span>次回の目安：{selected.nextVisitGuide === null ? '未記録' : `${guideText(selected.nextVisitGuide)}　メモ${selected.nextVisitGuide.hasMemo ? 'あり' : 'なし'}`}</span>
                      )}
                      {selected.nextVisitLabCount !== undefined && <span>次回の検査あり：{selected.nextVisitLabCount === 0 ? 'なし' : `${selected.nextVisitLabCount}件`}</span>}
                      {(selected.billing.changedAfterSubmission ?? null) !== null && <span>{changedText(selected.billing.changedAfterSubmission!)}</span>}
                      {selected.nextAppointment !== undefined && <span>次の予約：{selected.nextAppointment === null ? 'なし' : nextAppointmentText(selected.nextAppointment)}</span>}
                    </>
                  )}
                </p>
                {/* 処方の訂正中（prescriptions-ui.md 14.11）：止まっているものと、頼む相手。帯は下に留まるので、文が増えても下のボタンの位置は変わらない */}
                {selected !== null && selected.status !== 'cancelled' && selected.prescriptionCorrectionInProgress === true && (
                  <p className={styles.bandCorrection}>処方の訂正が確定していません。会計連携の送信と処方箋の印刷は止まっています。医師に、訂正の確定か破棄を頼んでください。</p>
                )}
              </div>
              {/* ［状態を戻す］は帯の右上（14.6）。ボタンの並びに混ぜると、1366 の幅で並びが2段に折れ、［受付を取り消す］が開くボタンの場所に来る（PR #1082 の M3）。
                  識別の文は残りの幅で折り返すので、長い氏名でもボタンと重ならない。窓を開くだけなので、ふつうの形 */}
              {revertOption !== null && selected !== null && (
                <Button
                  disabled={busy || revertBlocked}
                  onClick={() => {
                    setDone(null)
                    setRevertLeft(null)
                    setNotRestored(false)
                    setRevertTarget(selected)
                  }}
                >
                  状態を戻す
                </Button>
              )}
            </div>
            <div className={styles.bandActions}>
              <div className={styles.bandOpens}>
                {selected !== null && selected.status === 'cancelled' && <p className={styles.bandNote}>{actions.length === 0 ? '取り消した受付です。この行に操作はありません。' : '取り消した受付です。問診だけを開けます。'}</p>}
                {actions.map((a) => (
                  <Button key={a.label} variant={a.isDefault ? 'primary' : 'normal'} disabled={busy} onClick={a.run}>
                    {a.label}
                  </Button>
                ))}
              </div>
              {/* 開くボタンが2段に折れても、［受付を取り消す］は右の端のまま（開くボタンの場所に来させない。VD-4-2・UI-2-6） */}
              {selected !== null && selected.status !== 'cancelled' && canManage && (
                <Button
                  variant="heavy"
                  disabled={busy || !canCancelEncounter(selected)}
                  onClick={() => {
                    setDone(null)
                    setRevertLeft(null)
                    setNotRestored(false)
                    setCancelTarget(selected)
                  }}
                >
                  受付を取り消す
                </Button>
              )}
            </div>
            {/* 帯の下の行：左に戻した受付の長い言葉、右に取り消せない・戻せない理由（VD-5-8・VD-5-3）。理由のない行でもこの行の高さを取り、行を移っても帯の高さとボタンの位置を変えない */}
            {(canManage || canExam) && (
              <div className={styles.bandFoot}>
                {revertedText !== null && selected !== null && (
                  <p className={styles.bandReverted}>
                    {revertedText}
                    {canViewHistory && (
                      <>
                        {' '}
                        <Button variant="quiet" onClick={() => setHistoryTarget(selected)}>
                          状態の履歴を見る
                        </Button>
                      </>
                    )}
                  </p>
                )}
                <p className={styles.bandHint}>{hint}</p>
              </div>
            )}
          </section>
        )}
      </ZeroLook>
      {/* 確かめの窓（R3）と保険と資格確認の窓は、中身を変えない（今の見た目のまま） */}
      {insuranceTarget !== null && (
        <InsuranceDialog
          row={insuranceTarget}
          onClose={(changed) => {
            const target = insuranceTarget
            setInsuranceTarget(null)
            if (changed) reload({ select: target.encounterId, focus: true })
          }}
        />
      )}
      {historyTarget !== null && <StatusHistoryDialog row={historyTarget} labels={labels} onClose={() => setHistoryTarget(null)} />}
      {revertTarget !== null && (
        <RevertDialog
          row={revertTarget}
          labels={labels}
          onClose={(reloadList) => {
            const target = revertTarget
            setRevertTarget(null)
            if (reloadList) reload({ select: target.encounterId, focus: true })
          }}
          onDone={(result) => {
            const target = revertTarget
            setRevertTarget(null)
            setDone(revertDoneText(target, labels, result.revertedAt, result.from, result.to))
            setRevertLeft(result.openWork.length > 0 ? `この受付に残っているもの：${openWorkSummary(result.openWork)}。別の患者のものなら、診察画面で取消・破棄してください。` : null)
            reload({ select: target.encounterId, focus: true })
          }}
        />
      )}
      {cancelTarget !== null && (
        <CancelDialog
          row={cancelTarget}
          onClose={(reloadList) => {
            const target = cancelTarget
            setCancelTarget(null)
            if (reloadList) reload({ select: target.encounterId, focus: true })
          }}
          onDone={(restoredAppointmentId) => {
            const target = cancelTarget
            setCancelTarget(null)
            // 予約から作った受付なら、予約が戻ったかを知らせる（13.10）。戻らなかったときは受付の取消は成功として出し、別に「要確認」を出す（HZ-206）。
            const restored = restoredAppointmentId !== null ? '　結び付いていた予約を予約済みに戻しました。正しい患者で受け付け直すときは、予約一覧から開いてください。' : ''
            setNotRestored(target.appointmentId !== null && restoredAppointmentId === null)
            setDone(`受付を取り消しました：${rowIdentity(target)}  ${formatTime(target.acceptedAt)} 受付${restored}`)
            reload({ select: target.encounterId, focus: true })
          }}
        />
      )}
    </section>
  )
}

type CancelProps = {
  row: EncounterRow
  /** 閉じる。reloadList が true なら一覧を読み直す（サーバーの状態が画面と違うと分かったとき）。 */
  onClose: (reloadList: boolean) => void
  /** 取り消した。restoredAppointmentId は、この取消で予約済みに戻した予約（なければ null）。 */
  onDone: (restoredAppointmentId: string | null) => void
}

const REASON_MAX = 200

/** 画面R3：受付を取り消す（14.5節）。重い操作。最初のフォーカスは理由の欄で、Enter 1回では取り消さない（UI-5-4）。 */
function CancelDialog({ row, onClose, onDone }: CancelProps) {
  const labels = useStatusLabels()
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fieldError, setFieldError] = useState<string | null>(null)
  /** 取り消せないと分かった（記録がある・既に取り消されている）。［閉じる］だけを出す。 */
  const [final, setFinal] = useState<{ text: string; reloadList: boolean } | null>(null)
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  const failureText = useFailureText()
  const trimmed = reason.trim()
  const tooLong = trimmed.length > REASON_MAX

  const submit = async () => {
    if (sending || trimmed === '' || tooLong) return
    setSending(true)
    setError(null)
    setFieldError(null)
    try {
      const r = await cancelEncounter(row.encounterId, row.patientId, trimmed)
      if (r.ok) {
        onDone(r.value.restoredAppointmentId)
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'encounter-has-records') {
        const remaining = remainingRecordsText(p.body.remainingRecordKinds)
        // 16.9：「下書きなら破棄」だけを示さない（記録をすべて取消した受付で残るのが確定した処方なら、医師に破棄する下書きはない）。
        const withQuestionnaire = Array.isArray(p.body.remainingRecordKinds) && p.body.remainingRecordKinds.includes('questionnaire')
        const lead = row.recordsAllVoided && !withQuestionnaire ? 'この受付の医師の記録はすべて取消されていますが、処方が残っている可能性があります。' : ''
        setFinal({
          text: remaining !== null ? `${lead}${remaining}` : `${lead}この受付には、記録か処方（確定したもの・下書き）が残っているため、取り消せません。記録をすべて取消しても、処方は取消されません。どれが残っているかを、診察した医師に確かめてもらってください（下書きなら、書いた医師が破棄すると取り消せます）。`,
          reloadList: true,
        })
      } else if (p.status === 409 && p.type === 'encounter-billing-submitted') {
        setFinal({ text: '会計連携へ送った後の受付は、ここでは取り消せません（レセコンの側の取消が要ります）。', reloadList: true })
      } else if (p.status === 409 && p.type === 'encounter-already-cancelled') {
        setFinal({ text: 'この受付は既に取り消されています。', reloadList: true })
      } else if (p.status === 409 && p.type === 'record-context-mismatch') {
        setFinal({ text: '一覧の内容が古くなっています。一覧を読み直してから、もう一度選んでください。', reloadList: true })
      } else if (p.status === 404) {
        setFinal({ text: 'この受付が見つかりませんでした。一覧を読み直してください。', reloadList: true })
      } else if (p.status === 400) {
        setFieldError(p.errors.reason ?? '理由を確かめてください。')
      } else {
        setError('取り消せたかどうか確かめられませんでした。通信を確かめて、もう一度［取消にする］を押してください（同じ理由で送り直しても、二重にはなりません）。')
      }
    } catch (e) {
      const text = failureText(e, '取り消せたかどうか確かめられませんでした')
      if (text !== '') setError(e instanceof NetworkError ? `${text}（同じ理由で送り直しても、二重にはなりません）` : text)
    } finally {
      setSending(false)
    }
  }

  return (
    <Dialog title="受付を取り消す" onCancel={() => onClose(final?.reloadList ?? false)} initialFocus={reasonRef}>
      <p className="dialog-identity">
        患者ID <PatientNumber value={row.patientNumber} />　{row.name}（{row.nameKana}）　{formatBirth(row.birthDate, row.age)}　{sexLabels[row.sex]}
      </p>
      <p>
        本日 {formatTime(row.acceptedAt)} 受付　{row.department.name}　担当 {physicianName(row)}　{visitKindLabels[row.visitKind]}　状態：{labels[row.status]}
      </p>
      {row.recordsAllVoided && <p>この受付の医師の記録は、すべて取消されています（取消した記録は消えずに残ります）。</p>}
      {final !== null ? (
        <>
          <Notice kind="error">{final.text}</Notice>
          <div className="dialog-actions">
            <span className="spacer" />
            <button type="button" onClick={() => onClose(final.reloadList)}>
              閉じる
            </button>
          </div>
        </>
      ) : (
        <>
          <div className="form-row">
            <label htmlFor="cancel-reason">取り消す理由*（{REASON_MAX}文字まで）</label>
            <textarea
              id="cancel-reason"
              ref={reasonRef}
              rows={2}
              cols={40}
              value={reason}
              disabled={sending}
              aria-describedby="cancel-reason-hint"
              onChange={(e) => setReason(e.target.value)}
              onKeyDown={(e) => {
                // 理由の欄の Enter では送らない（UI-5-4）。改行も入れない（理由は1行）。
                if (e.key === 'Enter') e.preventDefault()
              }}
            />
          </div>
          <p id="cancel-reason-hint" className="field-hint">
            {trimmed === '' ? '理由を入れると［取消にする］を押せます' : tooLong ? `理由は${REASON_MAX}文字以内で入れてください（いま ${trimmed.length}文字）` : `${trimmed.length}／${REASON_MAX}文字`}
          </p>
          {fieldError !== null && <span className="field-error">{fieldError}</span>}
          {row.appointmentId !== null && (
            <p>
              この受付は予約から作りました。取り消すと、予約は『予約済み』に戻ります（予約は取り消されません）。予約の患者が誤っていたときは、予約一覧で予約を『登録の誤り』で取り消してください。
            </p>
          )}
          <p>取り消した受付は元に戻せません。受付一覧には「取消」として残ります。</p>
          {error !== null && <Notice kind="error">{error}</Notice>}
          <div className="dialog-actions">
            <button type="button" onClick={() => onClose(false)} disabled={sending}>
              やめる
            </button>
            <span className="spacer" />
            <button type="button" className="danger" disabled={sending || trimmed === '' || tooLong} onClick={() => void submit()}>
              {sending ? '取り消しています…' : '取消にする'}
            </button>
          </div>
        </>
      )}
    </Dialog>
  )
}
