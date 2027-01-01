// 面P1：処方の面（docs/specs/prescriptions-ui.md 3〜7節）。診察画面（画面X）のタブの中に置き、画面X が開いた受付の encounterId と
// その受付の患者 patientId だけを要求に入れる（PU-1）。読みの応答は、頼んだときの「回」と、応答の先頭の encounterId・patientId を
// 開いた受付と照らし、合わなければ表示に使わず「読み込めませんでした」にする（PU-3）。量の換算は画面でしない（サーバーの review を出す）。
// 量の上限・相互作用・禁忌・重複の判定・印は持たない（REQ-402 の7）。出し分けは表示の補助で、許可の判断はサーバーが行う。
import { ReopenText } from '../records/ReopenText'
import { Fragment, useCallback, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type CSSProperties, type MouseEvent, type PointerEvent, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type ApiResult, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { clinicToday } from '../patients/insurance/text'
import { Button, Dialog, DialogActions, formatDate, formatDateTime, formatTime, isUnpicked, Mark, Notice, PatientNumber, PickOptions, StateLabel, TextArea, UnpickedNotice, useShowPick, ZeroLook } from '../ui'
import { holdRepress, holdRepressKey, repressMs } from '../ui/holdRepress'
import { dialogIsOpen, focusIsLost, notProceeded, scrollPane, useReveal, useWindowGate } from '../shell/leaving'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { finishedNotRevertableText } from '../reception/revertText'
import { fetchEncounter, type EncounterDetail } from '../reception/api'
import { visitReceptionText } from '../reception/visit'
import {
  cancelPrescription,
  createPrescription,
  discardPrescription,
  fetchPrescriptions,
  fetchSources,
  fetchUsages,
  fetchVersions,
  finalizePrescription,
  lineErrors,
  savePrescription,
  searchDrugs,
  startRxCorrection,
  timingLabels,
  timingOrder,
  type Availability,
  type CancelRxBody,
  type CopiedFrom,
  type Dose,
  type DraftBase,
  type Drug,
  type DrugUnit,
  type EncounterPrescriptions,
  type FinalizeBody,
  type FinalizedRx,
  type LineError,
  type MyRxDraft,
  type PrescriptionSources,
  type ReviewLine,
  type RxSource,
  type RxLine,
  type RxVersions,
  type SaveLine,
  type StartCorrectionBody,
  type Timing,
  type TotalUnit,
  type Usage,
} from './api'
import { CancelRxDialog, type CancelRxState } from './CancelRxDialog'
import { ConfirmRxDialog, type ConfirmRxState } from './ConfirmRxDialog'
import {
  alreadyCancelledText,
  billingAfter,
  blankText,
  cancelCannotTell,
  cancelGone,
  cancelReadFailed,
  cancelReplaced,
  cancelReplacedUnread,
  cancelStillUnknown,
  cancelUnknown,
  changedParts,
  copiedFromText,
  copySourceGoneText,
  copySourceText,
  createdText,
  createUnknownText,
  createUntellable,
  diffLines,
  dispensingText,
  doseText,
  encounterCancelledSentence,
  finalizeCannotTell,
  finalizeStillUnknown,
  finalizeUnknown,
  firstCancelNotDone,
  fullText,
  isBillingStage,
  mismatchSentence,
  mixupAfter,
  notAuthorSentence,
  oldPaperText,
  reasonMax,
  reasonRequiredText,
  reissueOf,
  rxName,
  viewOfLine,
  whoWhen,
  type CreateSource,
  type LineView,
} from './correctionText'
import styles from './PrescriptionPanel.module.css'
import { CancelledCard, FinalizedCard, RxLines } from './RxCards'
import cardStyles from './RxCards.module.css'
import { KeepPairs } from './KeepPairs'
import draftStyles from './DraftCard.module.css'
import actionStyles from '../records/draftActions.module.css'
import textStyles from '../records/panelText.module.css'
import { availabilityLabels, blockingText, durationText, lineErrorText, lineSummary, quantityText, substanceLabels, totalText } from './format'

/** 件数。drafts は記録の確定を止める新しい処方の下書き（ほかの医師の分 others を含む）。訂正の下書きは correcting に数える（14.3）。 */
export type RxCounts = { drafts: number; others: number; finalized: number; correcting: number; cancelled: number }
export type PrescriptionSummary = RxCounts | null
/**
 * 記録の確定の窓に出す、処方を作る・写す操作の今（#821）。unsure：作れたか分からない（この画面で確かめられなくなった untellable も含む）。
 * unread：作れたと分かったが、一覧でまだ開き終えていない（一覧は古く、「なし」と読める）。none：どちらでもない。
 */
export type CreateDoubt = 'none' | 'unsure' | 'unread'

/** 処方の面を開いた後のフォーカスの行き先。correctionOf は訂正の下書きの一覧から選んだ処方、null は最初の処方のカード。 */
export type RxFocusRequest = { readonly n: number; readonly correctionOf: string | null }

type Props = {
  encounterId: string
  patient: PatientDetail
  /** 開いている受付（確定の窓の受付の行と、状態による出し分けに使う）。 */
  encounter: EncounterDetail
  /** 帯2と同じアレルギーの文（patient-background.md 13.3節）。確定の確かめに出す。 */
  allergyText: string
  /** 帯2のアレルギーを読み直す（R2。確定の確かめを開いたとき）。 */
  onRereadAllergy: () => void
  /** タブの名前と記録の確定の止め方に使う件数（2.1・4.6節）。 */
  onSummary: (summary: PrescriptionSummary) => void
  onDirtyChange: (dirty: boolean) => void
  /** 薬の欄に、候補から選んでいない文字が残っているか（保存されないので、離れる前に保存の失敗とは別の文で知らせる。#1475）。 */
  onUnpickedChange?: (unpicked: boolean) => void
  /** 保存できていない入力が面に残っているか。onDirtyChange と違い、断られてもう保存を送らない下書きの入力も数える（印が消えたことを「保存できた」と読まない。#1507）。 */
  onInputLeftChange?: (left: boolean) => void
  /** 処方を作る・写す操作の結果が、まだ分かっていないか（応答を待つ間を含む）。離れると確かめられなくなるので、離れる前に知らせる（#1507）。 */
  onCreateUnknownChange?: (unknown: boolean) => void
  /** 記録の確定の窓に出す、作る・写す操作の今（離れる前の窓の条件 onCreateUnknownChange とは別。#821）。 */
  onCreateDoubtChange?: (doubt: CreateDoubt) => void
  registerFlush: (flush: (() => Promise<boolean>) | null) => void
  /**
   * 見出しの［状態を戻す］が押せる形で出ているか（今日の「診察終了」で、会計連携の止めがなく、要る操作を持つとき。14.6・14.8）。
   * 出ていないときに［状態を戻す］へ案内しない（PR #924 の臨床安全の S1）。
   */
  revertable?: boolean
  /** 確定した院外処方の［処方箋を印刷する］（処方箋を見る権限があるときだけ渡す）。 */
  onOpenSlips?: (prescriptionId: string) => void
  /** 患者を開いたときに選んだ理由。処方の読みのすべてに付ける（14.15）。 */
  accessReason?: string | null
  /** サーバーが理由を求めたときの理由の窓（選ばなければ null）。 */
  askReason?: () => Promise<string | null>
  /** 記録・病名の取消の後に、処方の一覧を読み直して件数を返す口（読めなければ null。14.13）。 */
  registerReread?: (reread: (() => Promise<RxCounts | null>) | null) => void
  /** 訂正の下書きの作成・確定・破棄があった（左の列の件数を読み直す。14.9）。 */
  onCorrectionsChanged?: () => void
  focusRequest?: RxFocusRequest | null
  /** 知らせのまとまりの下に置く、面の先頭の文（アレルギー。14.7：知らせはこれより上）。 */
  head?: ReactNode
}

const autosaveDelayMs = 3000

/** 全角の数字・小数点・カンマを半角にする（知らせを出すかの判定だけに使う。直した値はサーバーの応答のもの）。 */
const toHalfWidth = (s: string) => s.replace(/[０-９．，]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 0xfee0))

type LineForm = {
  key: string
  drug: { releaseId: string; code: string; name: string; units: readonly DrugUnit[] } | null
  /** 薬の欄に打っている途中の文字（選んだ薬の名前を出しているだけなら null）。保存しない（#1475）。 */
  typed: string | null
  per: 'once' | 'daily'
  timedMode: boolean
  unit: string
  amount: string
  timed: Partial<Record<Timing, string>>
  usage: { releaseId: string; code: string; name: string; timings: readonly Timing[]; durationKind: 'days' | 'times' } | null
  days: string
  note: string
  availability: Availability | null
  /** 投与総量が要る薬（注射・外用）か。要る行にだけ投与総量の欄を出す（prescription-slips.md 17.11）。 */
  totalRequired: boolean
  /** 選べる投与総量の単位（行の版のこの薬のもの）。 */
  totalUnits: readonly TotalUnit[]
  totalAmount: string
  totalUnit: string
  /** 投与総量の全角を半角に直した知らせ（欄の下に出す。書き換えたら消す）。 */
  totalNote?: string
}

type SaveState = { kind: 'clean' } | { kind: 'saving' } | { kind: 'saved'; at: string } | { kind: 'failed'; message: string }
type CardBlock = 'mismatch' | 'not-author' | 'discarded' | 'finalized' | 'rx-cancelled' | 'conflict' | null

type Card = {
  prescriptionId: string
  /** 版1は新しい処方の下書き、版2以上は訂正の下書き（14.4）。保存・確定・破棄は、この番号の下書きを指す（PU-8）。 */
  versionNumber: number
  attemptNumber: number
  base: DraftBase | null
  /** 訂正の理由（版2以上だけ）。 */
  reason: string
  reasonError: string | null
  revision: number
  lastDraftedAt: string | null
  dispensing: string
  copiedFrom: CopiedFrom | null
  lines: LineForm[]
  savedKey: string
  review: readonly ReviewLine[] | null
  reviewKey: string
  errors: readonly LineError[]
  save: SaveState
  block: CardBlock
  /**
   * もう保存できない下書き（別の画面で破棄・確定・取消された、入れ替わった）。書いた内容を読むためだけに、今の処方の下に残す。
   * 今の処方のカードを置き換えず、件数・自動の保存・離れるときの確かめに数えない（14.10）。
   */
  closed: boolean
  showSource: boolean
  normalizedNote: string | null
}

type ListView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: EncounterPrescriptions }
type SourcesView = null | { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: PrescriptionSources }

let keySeq = 0
const newKey = () => `l${++keySeq}`

function emptyLine(): LineForm {
  return {
    key: newKey(),
    drug: null,
    typed: null,
    per: 'once',
    timedMode: false,
    unit: '',
    amount: '',
    timed: {},
    usage: null,
    days: '',
    note: '',
    availability: null,
    totalRequired: false,
    totalUnits: [],
    totalAmount: '',
    totalUnit: '',
  }
}

function lineFromServer(l: RxLine, usages: readonly Usage[]): LineForm {
  const usage = l.usageCode === null ? null : usages.find((u) => u.code === l.usageCode && u.releaseId === l.usageReleaseId) ?? null
  const dose = l.dose
  const timings = usage?.timings ?? (dose?.mode === 'per_timing' ? dose.doses.map((d) => d.timing) : [])
  return {
    key: newKey(),
    drug: {
      releaseId: l.drugReleaseId,
      code: l.drugCode,
      name: l.drugName,
      units: dose === null ? [] : [{ code: dose.unit, label: l.unitLabel ?? dose.unit, substance: dose.substance, decimals: -1 }],
    },
    typed: null,
    per: dose?.mode === 'uniform' ? dose.per : 'once',
    timedMode: dose?.mode === 'per_timing',
    unit: dose?.unit ?? '',
    amount: dose?.mode === 'uniform' ? dose.amount : '',
    timed: dose?.mode === 'per_timing' ? Object.fromEntries(dose.doses.map((d) => [d.timing, d.amount])) : {},
    usage:
      l.usageCode === null || l.usageReleaseId === null
        ? null
        : { releaseId: l.usageReleaseId, code: l.usageCode, name: l.usageName ?? l.usageCode, timings, durationKind: l.duration?.kind ?? usage?.durationKind ?? 'days' },
    days: l.duration?.value ?? '',
    note: l.note,
    availability: l.availability,
    totalRequired: l.totalRequired,
    // 行の版にその単位がなくなっていても（古い版の行）、入れた値は出し続ける
    totalUnits:
      l.total !== null && !l.totalUnits.some((u) => u.code === l.total?.unit) ? [...l.totalUnits, { code: l.total.unit, label: l.total.unitLabel, decimals: -1 }] : l.totalUnits,
    totalAmount: l.total?.amount ?? '',
    totalUnit: l.total?.unit ?? l.totalUnits[0]?.code ?? '',
  }
}

/** 薬の欄に、候補から選んでいない文字が残っている行か（欄に見えている薬と、保存・確定される薬が違う。#1475）。 */
const unpickedLine = (l: LineForm) => isUnpicked(l.typed, l.drug?.name ?? '')
/** その行の番号（画面の並び）。 */
const unpickedRows = (c: Card): number[] => c.lines.flatMap((l, i) => (unpickedLine(l) ? [i + 1] : []))

/** 送る行（薬を選んでいない行は送らない。量・用法と日数は揃ったときだけ送る）。行の番号は画面の並びの番号。 */
function bodyLines(lines: readonly LineForm[]): SaveLine[] {
  const result: SaveLine[] = []
  lines.forEach((l, i) => {
    if (l.drug === null) return
    const line: SaveLine = { lineNo: i + 1, drugReleaseId: l.drug.releaseId, drugCode: l.drug.code, note: l.note }
    const unit = l.drug.units.find((u) => u.code === l.unit)
    if (l.timedMode) {
      const doses = timingOrder.filter((t) => (l.timed[t] ?? '') !== '').map((t) => ({ timing: t, amount: l.timed[t] ?? '' }))
      if (doses.length > 0 && unit !== undefined) line.dose = { mode: 'per_timing', unit: unit.code, substance: unit.substance, doses }
    } else if (l.amount !== '' && unit !== undefined) {
      line.dose = { mode: 'uniform', amount: l.amount, unit: unit.code, per: l.per, substance: unit.substance }
    }
    if (l.usage !== null && l.days !== '') {
      line.usageReleaseId = l.usage.releaseId
      line.usageCode = l.usage.code
      line.duration = { kind: l.usage.durationKind, value: l.days }
    }
    // 投与総量は数を入れたときだけ送る（単位がなければ送ってサーバーの 400 で知らせる）
    if (l.totalAmount !== '') line.total = { amount: l.totalAmount, unit: l.totalUnit }
    result.push(line)
  })
  return result
}

const keyOf = (lines: readonly LineForm[], dispensing: string, reason: string) => JSON.stringify([dispensing, bodyLines(lines), reason])
const cardKey = (c: Card) => keyOf(c.lines, c.dispensing, c.reason)
/** 下書きの番号。同じ処方でも、破棄して作り直した下書き・次の版の訂正の下書きは別のもの（PU-8）。 */
const draftKey = (d: { prescriptionId: string; versionNumber: number; attemptNumber: number }) => `${d.prescriptionId}:${d.versionNumber}:${d.attemptNumber}`
const isLive = (c: Card, id: string) => !c.closed && c.prescriptionId === id

function cardFromDraft(d: MyRxDraft, usages: readonly Usage[]): Card {
  const lines = d.lines.length === 0 ? [emptyLine()] : d.lines.map((l) => lineFromServer(l, usages))
  const reason = d.correctionReason ?? ''
  const key = keyOf(lines, d.dispensing, reason)
  return {
    prescriptionId: d.prescriptionId,
    versionNumber: d.versionNumber,
    attemptNumber: d.attemptNumber,
    base: d.base,
    reason,
    reasonError: null,
    revision: d.revision,
    lastDraftedAt: d.lastDraftedAt,
    dispensing: d.dispensing,
    copiedFrom: d.copiedFrom,
    lines,
    savedKey: key,
    review: d.review,
    reviewKey: key,
    errors: [],
    save: { kind: 'clean' },
    block: null,
    closed: false,
    showSource: false,
    normalizedNote: null,
  }
}

function newRequestId(): string {
  return crypto.randomUUID()
}

const mismatchText = 'この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。'

/** 書き込みの答え。lost は、届いたかどうか・何が起きたかが分からないもの（通信の途絶、503、形の違う応答）。 */
type Outcome<T> = { kind: 'ok'; value: T } | { kind: 'problem'; problem: Problem } | { kind: 'lost' } | { kind: 'forbidden' } | { kind: 'unauthorized' }
async function attempt<T>(request: Promise<ApiResult<T>>): Promise<Outcome<T>> {
  try {
    const r = await request
    if (r.ok) return { kind: 'ok', value: r.value }
    const p = r.problem
    if (p.status === 502 || p.status === 503 || p.status === 504 || p.type === 'commit-outcome-unknown') return { kind: 'lost' }
    return { kind: 'problem', problem: p }
  } catch (error) {
    if (error instanceof UnauthorizedError) return { kind: 'unauthorized' }
    if (error instanceof ForbiddenError) return { kind: 'forbidden' }
    return { kind: 'lost' }
  }
}

type Op = 'save' | 'finalize' | 'discard' | 'create'
const notDone: Record<Op, string> = { save: '保存していません。', finalize: '確定していません。', discard: '破棄していません。', create: '処方は作っていません。' }
const failed: Record<Op, string> = { save: '保存できませんでした', finalize: '確定できませんでした', discard: '破棄できませんでした', create: '処方を作れませんでした' }

const copySourceNotCurrent = '選んだ処方は、選んでから写すまでの間に訂正・取消されました。一覧を読み直しました。'

/**
 * サーバーが、同じ requestId の処方を探した後に返す断り（PrescriptionsEndpoints の CreateCoreAsync）。確かめ直しで受けたら、最初の送信でも作られていない。
 * ここにない断りは、探す前に返ることがあるので、作られていないとは決めない（#1507）。
 */
const createRefusedAfterLookup: ReadonlySet<string> = new Set(['encounter-cancelled', 'encounter-examination-finished', 'copy-source-not-found', 'copy-source-mismatch', 'copy-source-not-current'])

/** 取消・確定の送信1つ（open は窓を開いているか。結果が分からないまま閉じたものは、面の上に確かめる道を残す。PU-12）。 */
type CancelEntry = CancelRxState & { readonly open: boolean }
type ConfirmEntry = ConfirmRxState & { readonly open: boolean }

/** 操作の後の注意（14.7 の2〜4）。同じ受付を開いている間は残す（会計連携の注意だけは、次の操作で消す）。 */
type AfterNote = { readonly id: string; readonly text: string; readonly slips: string | null }

/** saveOf は、どの下書きの保存の失敗を知らせる文か（その下書きを保存できたら消す）。 */
type PanelMessage = { readonly kind: 'error' | 'info'; readonly text: string; readonly saveOf?: string }

/**
 * 処方を作る・写す操作1つ（#1507）。結果が分かるまで持ち、分かるまでは、ほかの処方を作る・写す操作を送らない（同じ薬の下書きを2件にしない。HZ-104）。
 * - sending：最初の応答を待つ間。checking：確かめ直しの応答を待つ間
 * - unknown：結果が分からない。同じ requestId・同じ本文でだけ送り直せる（サーバーは、同じ requestId なら前の処方を返す）
 * - untellable：この画面では確かめられない（送り直しても答えが出ない断り）
 * - made：作れたと分かった（madeId）。次に読めた一覧から開く。開き終えるまでは、作る・写す操作を何も受けない（新しい要求を送ると、同じ下書きが2件になる）
 */
type CreateOp = {
  readonly body: { readonly requestId: string; readonly patientId: string; readonly copyFromVersionId?: string }
  /** 写す元の受診の日と薬（押したときに見ていたもの。行が一覧から消えても、何の結果を待っているかを知らせに出す）。新しく書くときは null。 */
  readonly source: CreateSource | null
  /** 最初に送った時点で画面が持っていた一覧の処方。送り直しで取り直さない（前からある下書きを「今作れた」と読まない）。 */
  readonly known: ReadonlySet<string>
  readonly phase: 'sending' | 'checking' | 'unknown' | 'untellable' | 'made'
  readonly madeId: string | null
  /** 一度でも結果が分からなくなったか、作れた後の一覧を読めなかったか（下書きを開いたときに、開いたことを知らせる）。 */
  readonly doubted: boolean
  /** 知らせに足す文（確かめ直しで権限がないと断られたとき）。 */
  readonly extra: string | null
  /** 押したボタン（フォーカスは、ここか body にあるときだけ移す。UI-7-9）。 */
  readonly from: HTMLElement
}

/** 結果が分からなくなった後に下書きを開いた知らせ（次の操作まで、その下書きの見出しのすぐ下に出す）。 */
type CreatedNote = { readonly id: string; readonly text: string }

/** 確定・取消へ進む操作を、窓を開かずに終えた処方と、その知らせ（HZ-191）。どの処方のことかを取り違えないよう、その処方のカードの中（押したボタンの行のすぐ上）に出す（UI-6-2）。 */
type Held = { readonly id: string; readonly of: 'finalize' | 'cancel'; readonly text: string }

/**
 * 次の描画の後に移すフォーカスの行き先（UI-7-6）。lost は、押した所が消えたり押せなくなったりしたときだけ移す。
 * unsaved は、押した［下書きを保存する］が失敗したとき（理由の欄・行の誤り・知らせの順に、直す所へ移す）。
 */
type FocusTarget = { kind: 'notice' } | { kind: 'unsaved'; id: string } | { kind: 'head'; id: string } | { kind: 'reason'; id: string } | { kind: 'cancel'; id: string } | { kind: 'first' } | { kind: 'lost'; id: string | null }
  /** 処方を作る・写す操作の結果（#1507）。押したボタン（from）か body にフォーカスがあるときだけ移す。 */
  | { kind: 'create'; at: 'unknown' | 'made' | 'notice' | 'head'; id: string; from: HTMLElement }

type Current =
  | { kind: 'ok'; rx: FinalizedRx; encounter: EncounterDetail; data: EncounterPrescriptions }
  | { kind: 'gone'; data: EncounterPrescriptions }
  | { kind: 'draft' | 'encounter-cancelled' | 'mismatch' | 'failed' }

export function PrescriptionPanel({
  encounterId,
  patient,
  encounter,
  allergyText,
  onRereadAllergy,
  onSummary,
  onDirtyChange,
  onUnpickedChange,
  onInputLeftChange,
  onCreateUnknownChange,
  onCreateDoubtChange,
  registerFlush,
  revertable = false,
  onOpenSlips,
  accessReason = null,
  askReason,
  registerReread,
  onCorrectionsChanged,
  focusRequest = null,
  head,
}: Props) {
  const statusLabels = useStatusLabels()
  const env = useContext(PatientsEnvContext)
  const encounterStatus = encounter.status
  const [list, setList] = useState<ListView>({ phase: 'loading' })
  const [usages, setUsages] = useState<readonly Usage[] | null>(null)
  const [cards, setCards] = useState<Card[]>([])
  const [sources, setSources] = useState<SourcesView>(null)
  const [confirms, setConfirms] = useState<readonly ConfirmEntry[]>([])
  const [cancels, setCancels] = useState<readonly CancelEntry[]>([])
  const [discard, setDiscard] = useState<Card | null>(null)
  /** 確定の窓を開くための保存と読み直しの間（この間は欄を書き換えさせない。窓の中身と欄がずれるため。UI-5-2）。 */
  const [opening, setOpening] = useState<string | null>(null)
  const openingRef = useRef(false)
  /** 取消の前の読み直しの間の処方（PU-9）。 */
  const [reading, setReading] = useState<string | null>(null)
  const [starting, setStarting] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)
  const [after, setAfter] = useState<readonly AfterNote[]>([])
  const [message, setMessage] = useState<PanelMessage | null>(null)
  const [held, setHeld] = useState<Held | null>(null)
  const heldRef = useRef<HTMLDivElement>(null)
  const [panelBlock, setPanelBlock] = useState<string | null>(null)
  /** 開いている患者・受付と合わない、受付が取り消されている：この画面からの書き込みをすべて止める（PU-5・PU-11）。 */
  const [stopped, setStopped] = useState(false)
  const stoppedRef = useRef(false)
  const [blockers, setBlockers] = useState<Record<string, string[]>>({})
  const cardsRef = useRef(cards)
  const usagesRef = useRef(usages)
  const confirmsRef = useRef<readonly ConfirmEntry[]>([])
  const cancelsRef = useRef<readonly CancelEntry[]>([])
  const reasonRef = useRef(accessReason)
  const askRef = useRef(askReason)
  useLayoutEffect(() => {
    cardsRef.current = cards
    usagesRef.current = usages
    askRef.current = askReason
  })
  useLayoutEffect(() => {
    reasonRef.current = accessReason
  }, [accessReason])
  /** 読みの通し番号（PU-3：最後に頼んだ読みだけを当てる）。画面が閉じたら当てない。 */
  const listSeq = useRef(0)
  const sourcesSeq = useRef(0)
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const savingChains = useRef(new Map<string, Promise<unknown>>())
  /** 結果を待っている・分からない、処方を作る・写す操作（#1507）。 */
  const createOpRef = useRef<CreateOp | null>(null)
  const [createOp, setCreateOp] = useState<CreateOp | null>(null)
  const writeCreateOp = useCallback((op: CreateOp | null) => {
    createOpRef.current = op
    setCreateOp(op)
  }, [])
  const [created, setCreated] = useState<CreatedNote | null>(null)
  /** 写した元の版が、写す元の一覧にもうない下書き。次の操作では消さず、その下書きを確定・破棄するまで、カードの中に注意を出す（HZ-140）。 */
  const [sourceGone, setSourceGone] = useState<ReadonlySet<string>>(new Set())
  /** 注意が後から届いた下書き（描いた後に、見える位置へ送る）。 */
  const lateGone = useRef<string | null>(null)
  /** この画面が一覧で見た処方（作る操作の前からあったものを見分ける）。 */
  const seenRx = useRef(new Set<string>())
  /** 作る・写す操作の結果が出た時刻（続けての押しの2回目を受けない。UI-5-6）。 */
  const createEndedAt = useRef(-Infinity)
  const sourcesRef = useRef(sources)
  useLayoutEffect(() => {
    sourcesRef.current = sources
  }, [sources])
  const newReasonId = useId()
  const copyReasonId = useId()
  /** 訂正の作成の要求（処方ごと。結果が分からない間は同じ requestId・同じ本文で送り直す。PU-12）。 */
  const startRequests = useRef(new Map<string, { body: StartCorrectionBody; unknown: boolean }>())
  const busy = useRef<'start' | 'read' | null>(null)

  const writeConfirms = useCallback((f: (now: readonly ConfirmEntry[]) => readonly ConfirmEntry[]) => {
    confirmsRef.current = f(confirmsRef.current)
    setConfirms(confirmsRef.current)
  }, [])
  const writeCancels = useCallback((f: (now: readonly CancelEntry[]) => readonly CancelEntry[]) => {
    cancelsRef.current = f(cancelsRef.current)
    setCancels(cancelsRef.current)
  }, [])

  // ---- フォーカス ----
  const rootRef = useRef<HTMLDivElement>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  const nextFocus = useRef<FocusTarget | null>(null)
  const [, setFocusTick] = useState(0)
  const focusSoon = useCallback((target: FocusTarget) => {
    nextFocus.current = target
    setFocusTick((n) => n + 1)
  }, [])
  const windowOpen = confirms.some((c) => c.open) || cancels.some((c) => c.open) || discard !== null
  useEffect(() => {
    const target = nextFocus.current
    const root = rootRef.current
    if (target === null || root === null) return
    if (windowOpen) {
      // 窓を閉じた後の行き先は、その窓が決める（後から知らせ・下書きへ移さない）
      if (target.kind === 'create') nextFocus.current = null
      return
    }
    // ほかの窓（離れる前の確かめなど）が出ている間は、後ろの面へ移さない。後から移すこともしない（閉じたときの行き先は、その窓が決める）
    if (dialogIsOpen()) {
      nextFocus.current = null
      return
    }
    const find = (attribute: string, id: string) => Array.from(root.querySelectorAll<HTMLElement>(`[${attribute}]`)).find((e) => e.getAttribute(attribute) === id) ?? null
    const shown = () => (noticeRef.current?.firstElementChild ?? null) as HTMLElement | null
    const first = () =>
      root.querySelector<HTMLElement>('[data-rx-list="finalized"] [data-rx-head]') ?? root.querySelector<HTMLElement>('[data-rx-head]') ?? root.querySelector<HTMLElement>('[data-rx-other]') ?? shown() ?? root.querySelector<HTMLElement>('h3')
    let el: HTMLElement | null = null
    if (target.kind === 'create') {
      el = target.at === 'head' ? find('data-rx-head', target.id) : target.at === 'unknown' ? root.querySelector<HTMLElement>('[data-rx-create-unknown]') : target.at === 'made' ? root.querySelector<HTMLElement>('[data-rx-create-made]') : shown()
      if (el === null) return
      nextFocus.current = null
      if (!focusIsLost() && document.activeElement !== target.from) return
      el.focus()
      if (target.at === 'head') revealOpened(el)
      else el.scrollIntoView?.({ block: 'nearest' })
      return
    }
    if (target.kind === 'notice') el = shown()
    else if (target.kind === 'head') el = find('data-rx-head', target.id)
    else if (target.kind === 'reason') el = find('data-rx-card', target.id)?.querySelector<HTMLElement>('textarea') ?? null
    else if (target.kind === 'cancel') el = find('data-rx-cancel', target.id)
    else if (target.kind === 'unsaved') {
      nextFocus.current = null
      const card = cards.find((c) => isLive(c, target.id))
      const at = find('data-rx-card', target.id)
      if (card !== undefined && card.reasonError !== null) el = at?.querySelector<HTMLElement>('textarea') ?? null
      else if (card !== undefined && card.errors.length > 0 && message === null) el = at?.querySelector<HTMLElement>('[data-rx-error]') ?? null
      el ??= shown() ?? find('data-rx-unsaved', target.id)
    } else if (target.kind === 'first') el = first()
    else {
      nextFocus.current = null
      if (!focusIsLost()) return
      // id が null は［読み直す］の後。知らせがなければ、読めた一覧の先頭へ（body に落としたままにしない。UI-7-6）
      el = heldRef.current ?? shown() ?? (target.id === null ? first() : find('data-rx-head', target.id))
    }
    if (el === null) return
    nextFocus.current = null
    el.focus()
    // 知らせ・見出しが面の外に隠れたままにしない（14.10）
    el.scrollIntoView?.({ block: 'nearest' })
    // 処方のカードへ移ったときは、カードの頭を面の上にそろえる（訂正の下書きの理由と1行目の量が、開いた直後に見えるように。14.17 の PC-V15）
    const card = target.kind === 'cancel' || target.kind === 'unsaved' || el === heldRef.current ? null : el.closest('[data-rx-card]')
    const pane = card === null ? null : scrollPane(card)
    if (card !== null && pane !== null) pane.scrollTop += card.getBoundingClientRect().top - pane.getBoundingClientRect().top
  })

  useReveal(heldRef, held)

  // 写した元がない注意が後から届いた：職員がまだ下書きの見出しにいるときだけ、注意が見えるまで面を送る（フォーカスは動かさない）
  useLayoutEffect(() => {
    const id = lateGone.current
    lateGone.current = null
    if (id === null || dialogIsOpen()) return
    const at = Array.from(rootRef.current?.querySelectorAll<HTMLElement>('[data-rx-head]') ?? []).find((e) => e.getAttribute('data-rx-head') === id)
    if (at !== undefined && (focusIsLost() || document.activeElement === at)) revealOpened(at)
  }, [sourceGone])

  // 「作れたか確かめられませんでした」を読んでいる間に、上に別の知らせ（一覧も読めなかった）が入ったら、文とボタンがまた見えるように送る
  const listPhase = list.phase
  useLayoutEffect(() => {
    const el = rootRef.current?.querySelector('[data-rx-create-unknown]') ?? null
    if (el?.contains(document.activeElement) === true) el.scrollIntoView?.({ block: 'nearest' })
  }, [message, listPhase])

  const say = useCallback((text: string, kind: PanelMessage['kind'] = 'error', saveOf?: string) => setMessage({ kind, text, saveOf }), [])
  const clearNotices = useCallback(() => {
    setMessage(null)
    setHeld(null)
    setNotice(null)
    setCreated(null)
    setAfter((now) => now.filter((a) => a.id !== 'billing'))
  }, [])
  const stop = useCallback((text: string) => {
    stoppedRef.current = true
    setStopped(true)
    setPanelBlock(text)
  }, [])

  const failure = useCallback(
    (error: unknown, what: string): string => {
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return ''
      }
      if (error instanceof ForbiddenError) {
        // 理由が要るのに選ばれなかった。権限がないとは書かない（14.15）
        if (error.reasonRequired) return `${what}。この患者を開く理由を選ぶと読み込めます。`
        env.onForbidden()
        return '処方を書く権限がありません。'
      }
      if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
      return `${what}。時間をおいてもう一度試してください。`
    },
    [env],
  )

  /** 患者を開いたときの理由を付けて読む。サーバーが理由を求めたら、理由の窓で選んだ後に付けて読み直す（14.15、PR #1077 の S1）。 */
  const withReason = useCallback(async <T,>(read: (reason: string | null) => Promise<T>): Promise<T> => {
    try {
      return await read(reasonRef.current)
    } catch (error) {
      if (!(error instanceof ForbiddenError && error.reasonRequired) || askRef.current === undefined || !alive.current) throw error
      const reason = await askRef.current()
      if (reason === null || !alive.current) throw error
      reasonRef.current = reason
      return await read(reason)
    }
  }, [])

  /** 開いた受付・患者の応答か（PU-3）。 */
  const matches = useCallback((r: { encounterId: string; patientId: string }) => r.encounterId === encounterId && r.patientId === patient.patientId, [encounterId, patient.patientId])

  /** 写した元の版が、写す元の一覧にもうないか（訂正・取消された。写した下書きには、その前の内容が入っている）を読み直して足す。読めなければ何も足さない。 */
  const checkCopySource = useCallback(
    async (id: string, versionId: string) => {
      try {
        const r = await fetchSources(encounterId, reasonRef.current)
        if (!alive.current || !r.ok || !matches(r.value) || r.value.items.some((s) => s.versionId === versionId)) return
        lateGone.current = id
        setSourceGone((now) => new Set([...now, id]))
      } catch (error) {
        // 権限・セッションがなくなったことは、ここでも伝える（知らせの文は足さない）
        if (alive.current) failure(error, '')
      }
    },
    [encounterId, matches, failure],
  )

  /**
   * 結果を待っている処方を、読めた一覧と照らす（#1507。一覧を読めるたびに行う）。
   * 応答で処方のIDが分かっていればそれで、分からなければ、最初に送った時点の一覧になかった・写した元が同じ・自分の版1の下書きが、ちょうど1件のときだけ「作れた」とする。
   * 0件・2件以上は分からないままにする（要求が遅れて届くことがあるので、「作られていない」とは決めない）。
   */
  const settleCreate = useCallback(
    (data: EncounterPrescriptions) => {
      const op = createOpRef.current
      if (op === null || op.phase === 'sending' || op.phase === 'checking') return // 応答が決める
      const { madeId, source, from } = op
      const found = data.myDrafts.filter((d) =>
        madeId !== null ? d.prescriptionId === madeId : d.versionNumber === 1 && !op.known.has(d.prescriptionId) && (d.copiedFrom?.versionId ?? null) === (source?.versionId ?? null),
      )
      if (found.length !== 1 && madeId === null) return
      writeCreateOp(null)
      createEndedAt.current = performance.now()
      if (found.length !== 1) {
        const text = data.cancelled.some((c) => c.prescriptionId === madeId)
          ? '作った処方は、取消になっています。'
          : data.finalized.some((f) => f.prescriptionId === madeId)
            ? '作った処方は、別の画面で確定されています。'
            : '作った下書きは、別の画面で破棄されています。'
        setMessage({ kind: 'info', text })
        focusSoon({ kind: 'create', at: 'notice', id: '', from })
        return
      }
      const [draft] = found
      const id = draft.prescriptionId
      setCards((cs) => (cs.some((c) => isLive(c, id)) ? cs : [...cs, cardFromDraft(draft, usagesRef.current ?? [])]))
      const held = sourcesRef.current
      setSources(null)
      if (!op.doubted) return
      setCreated({ id, text: createdText(source) })
      focusSoon({ kind: 'create', at: 'head', id, from })
      if (source === null) return
      // 面に出ていた一覧にもうなければ、すぐに注意を出す。あっても、一覧は古いことがあるので読み直して確かめる
      if (held?.phase === 'ok' && !held.data.items.some((s) => s.versionId === source.versionId)) setSourceGone((now) => new Set([...now, id]))
      else void checkCopySource(id, source.versionId)
    },
    [writeCreateOp, focusSoon, checkCopySource],
  )

  /** 読めた一覧を面に当てる。 */
  const applyList = useCallback(
    (data: EncounterPrescriptions) => {
      setList({ phase: 'ok', data })
      settleCreate(data)
      for (const x of [...data.finalized, ...data.cancelled, ...data.myDrafts]) seenRx.current.add(x.prescriptionId)
    },
    [settleCreate],
  )

  /** 一覧を読めなかった。作れたと分かった処方をまだ開けていなければ、開けたときに、どれを開いたかを知らせる（ほかの下書きと見分ける。#1507）。 */
  const listFailed = useCallback(() => {
    setList({ phase: 'failed' })
    const op = createOpRef.current
    if (op?.phase === 'made') writeCreateOp({ ...op, doubted: true })
  }, [writeCreateOp])

  /** 受付の処方の一覧を読み直す。合わない・失敗なら null（表示は「読み込めませんでした」）。 */
  const loadList = useCallback(async (): Promise<EncounterPrescriptions | null> => {
    const mine = ++listSeq.current
    try {
      const r = await withReason((reason) => fetchPrescriptions(encounterId, reason))
      if (!alive.current || mine !== listSeq.current) return null
      if (!r.ok || !matches(r.value)) {
        listFailed()
        return null
      }
      applyList(r.value)
      return r.value
    } catch (error) {
      if (!alive.current || mine !== listSeq.current) return null
      listFailed()
      const text = failure(error, '処方を読み込めませんでした')
      if (text !== '') setMessage((now) => now ?? { kind: 'error', text })
      return null
    }
  }, [encounterId, matches, failure, withReason, applyList, listFailed])

  /**
   * 一覧の自分の下書きを、カードに当てる。手元のカードを残すのは、版と試みの番号まで同じ下書きだけ（PU-8）。
   * 一覧になくなった下書きのうち、書いた内容を失わせられないもの（断られたもの、保存していない入力があるもの）は、
   * 読むだけの「もう保存できない下書き」にして残す（書いた理由と量を、読み直しで黙って消さない。14.10）。
   */
  const takeDrafts = useCallback((data: EncounterPrescriptions, replace: string[] = []) => {
    const u = usagesRef.current ?? []
    setCards((current) => {
      const next = data.myDrafts.map((d) => (replace.includes(d.prescriptionId) ? undefined : current.find((c) => !c.closed && draftKey(c) === draftKey(d))) ?? cardFromDraft(d, u))
      const kept = current.filter((c) => c.closed || (!next.includes(c) && !replace.includes(c.prescriptionId) && (c.block === 'discarded' || c.block === 'rx-cancelled' || cardKey(c) !== c.savedKey || unpickedRows(c).length > 0)))
      return [...next, ...kept.map((c) => (c.closed ? c : { ...c, closed: true }))]
    })
  }, [])

  const reload = useCallback(
    async (replace: string[] = []): Promise<EncounterPrescriptions | null> => {
      const data = await loadList()
      if (data !== null) takeDrafts(data, replace)
      return data
    },
    [loadList, takeDrafts],
  )

  useEffect(() => {
    let stop = false
    void (async () => {
      const u = await fetchUsages().catch(() => null)
      if (stop) return
      const usageList = u !== null && u.ok ? u.value : []
      usagesRef.current = usageList
      setUsages(usageList)
      const data = await loadList()
      if (stop || data === null) return
      takeDrafts(data)
    })()
    return () => {
      stop = true
    }
  }, [loadList, takeDrafts])

  // 記録・病名を取消した後に、今の件数を読み直して数える口（14.13）。
  useEffect(() => {
    registerReread?.(async () => {
      const data = await reload()
      return data === null ? null : countsOf(data)
    })
    return () => registerReread?.(null)
  }, [registerReread, reload])

  // タブの名前の件数（2.1節）。自分の下書きは画面のカード、他の医師の下書きと確定は一覧から。訂正の下書きは「下書き」に数えない（14.3）。
  const live = cards.filter((c) => !c.closed)
  const newDrafts = live.filter((c) => c.versionNumber === 1).length
  useEffect(() => {
    if (list.phase !== 'ok') {
      onSummary(null)
      return
    }
    const c = countsOf(list.data)
    onSummary({ ...c, drafts: newDrafts + c.others })
  }, [list, newDrafts, onSummary])

  // ［処方の面を開く］・訂正の下書きの一覧から来たときの行き先（14.9・14.13）。一覧を読み終えてから当てる。
  const handledFocus = useRef(0)
  useEffect(() => {
    if (focusRequest === null || focusRequest.n === handledFocus.current || list.phase === 'loading') return
    handledFocus.current = focusRequest.n
    const id = focusRequest.correctionOf
    const gone = id !== null && list.phase === 'ok' && !list.data.myDrafts.some((d) => d.prescriptionId === id && d.versionNumber > 1)
    const failed = list.phase !== 'ok'
    void (async () => {
      await Promise.resolve() // 描き終えた後に当てる
      if (id === null) focusSoon({ kind: 'first' })
      else if (gone) {
        say('この処方の訂正の下書きは、もうありません（別の画面で確定か破棄をしています）。', 'info')
        focusSoon({ kind: 'notice' })
      } else if (!failed) focusSoon({ kind: 'head', id })
    })()
  }, [focusRequest, list, focusSoon, say])

  const unpicked = live.some((c) => c.block === null && unpickedRows(c).length > 0)
  useEffect(() => {
    onUnpickedChange?.(unpicked)
  }, [unpicked, onUnpickedChange])
  const dirty = unpicked || live.some((c) => c.block === null && cardKey(c) !== c.savedKey)
  useEffect(() => {
    onDirtyChange(dirty)
  }, [dirty, onDirtyChange])

  const inputLeft = cards.some((c) => cardKey(c) !== c.savedKey)
  useEffect(() => {
    onInputLeftChange?.(inputLeft)
  }, [inputLeft, onInputLeftChange])

  /** 作れたかどうかが、まだ分かっていない（離れる前に知らせる。この画面で確かめられなくなった後は、できない操作を頼まないので知らせない）。 */
  const createPending = createOp !== null && (createOp.phase === 'sending' || createOp.phase === 'checking' || createOp.phase === 'unknown')
  useEffect(() => {
    onCreateUnknownChange?.(createPending)
  }, [createPending, onCreateUnknownChange])
  const createDoubt: CreateDoubt = createOp === null ? 'none' : createOp.phase === 'made' ? 'unread' : 'unsure'
  useEffect(() => {
    onCreateDoubtChange?.(createDoubt)
  }, [createDoubt, onCreateDoubtChange])

  // f は後から（やり直しで2回以上）呼ばれることがある。中で e.target を読むと、欄が前の値に戻った後に読んで入力が消えるので、値は呼ぶ前に取り出す（#1071）
  const updateCard = useCallback((id: string, f: (c: Card) => Card) => {
    setCards((cs) => cs.map((c) => (isLive(c, id) ? f(c) : c)))
  }, [])

  /** 指した下書きがもうない（別の画面で破棄・確定・取消された）。先に保存を止め、一覧を読み直してから、今の処方がどの版かを添えて知らせる（14.10）。 */
  const refuse = useCallback(
    async (id: string, block: 'discarded' | 'finalized' | 'rx-cancelled', op: Op, text: string) => {
      const card = cardsRef.current.find((c) => isLive(c, id))
      updateCard(id, (c) => ({ ...c, block, save: op === 'save' ? { kind: 'failed', message: failed.save } : { kind: 'clean' } }))
      const data = await reload()
      if (!alive.current) return
      say(`${text}${card === undefined || block === 'rx-cancelled' ? '' : nowSentence(data, id, card.versionNumber - 1)}`)
      if (nextFocus.current === null) focusSoon({ kind: 'lost', id })
      if (card !== undefined && card.versionNumber > 1) onCorrectionsChanged?.()
    },
    [updateCard, reload, say, focusSoon, onCorrectionsChanged],
  )

  const onProblem = useCallback(
    async (id: string | null, p: Problem, op: Op) => {
      const card = id === null ? undefined : cardsRef.current.find((c) => isLive(c, id))
      /** 保存の失敗の知らせは、その下書きを保存できたら消す。 */
      const tell = (text: string) => say(text, 'error', op === 'save' && card !== undefined ? draftKey(card) : undefined)
      switch (p.type) {
        case 'prescription-context-mismatch':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'mismatch', save: { kind: 'failed', message: '保存していません' } }))
          stop(mismatchText)
          return
        case 'copy-source-mismatch':
          setSources(null)
          setPanelBlock('この画面は、開いている患者・受付と合いません。処方は作っていません。受付一覧から開き直してください。')
          return
        case 'not-draft-author':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'not-author' }))
          tell('この下書きは別の利用者のものなので、保存・確定できません。')
          return
        case 'not-prescription-author':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'not-author' }))
          tell(`${notDone[op]}${notAuthorSentence}`)
          return
        case 'draft-discarded':
        case 'draft-not-found':
          if (id !== null) await refuse(id, 'discarded', op, 'この下書きは、別の画面で破棄されています。')
          return
        case 'draft-already-finalized':
          if (id !== null) await refuse(id, 'finalized', op, 'この処方は、既に確定されています（別の画面で確定した可能性があります）。')
          return
        case 'prescription-cancelled':
          if (id !== null) await refuse(id, 'rx-cancelled', op, `${notDone[op]}この処方は、既に取消になっています。`)
          return
        case 'draft-revision-conflict':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'conflict', save: op === 'save' ? { kind: 'failed', message: failed.save } : { kind: 'clean' } }))
          tell(conflictText(typeof p.body.lastDraftedAt === 'string' ? p.body.lastDraftedAt : null))
          return
        case 'correction-reason-required':
        case 'correction-reason-too-long':
          if (id !== null) updateCard(id, (c) => ({ ...c, reasonError: reasonRequiredText, save: { kind: 'failed', message: failed[op] } }))
          return
        case 'master-release-changed': {
          tell('薬・用法の一覧が新しい版に変わりました。印の付いた行を選び直してください。')
          const u = await fetchUsages().catch(() => null)
          if (u !== null && u.ok) setUsages(u.value)
          if (id !== null) updateCard(id, (c) => ({ ...c, lines: c.lines.map((l) => ({ ...l, availability: 'release-outdated' })), save: { kind: 'failed', message: '保存できませんでした' } }))
          return
        }
        case 'master-not-loaded':
          setPanelBlock('この医療機関には薬・用法の一覧が読み込まれていません。管理者に頼んでください。')
          return
        case 'encounter-cancelled':
          stop(`${notDone[op]}${encounterCancelledSentence}`)
          return
        case 'encounter-examination-finished':
          setPanelBlock('記録が確定したため、この受付に処方を足せません。')
          return
        case 'copy-source-not-current':
          say(copySourceNotCurrent)
          return
        case 'request-id-reused':
          tell('同じ操作が別の内容で送られています。画面を読み直してください。')
          return
        default:
          if (p.status === 400 && id !== null && op === 'save') {
            // 直す所は行の誤りの文。前の保存の失敗の知らせを残さない
            setMessage((now) => (now?.saveOf === undefined ? now : null))
            const errors = lineErrors(p.body)
            updateCard(id, (c) => ({ ...c, errors, save: { kind: 'failed', message: `保存できませんでした（入力の誤り ${errors.length || 1} 件）` } }))
            return
          }
          tell(`${failed[op]}。時間をおいてもう一度試してください。`)
      }
    },
    [updateCard, refuse, say, stop],
  )

  /** カードを保存する（同じカードへの保存は1件ずつ）。保存できた（保存するものがない）ら最新のカード、だめなら null。 */
  const saveCard = useCallback(
    (id: string): Promise<Card | null> => {
      const previous = savingChains.current.get(id) ?? Promise.resolve()
      const run = previous.then(async (): Promise<Card | null> => {
        const card = cardsRef.current.find((c) => isLive(c, id))
        if (card === undefined || card.block !== null) return null
        const lines = bodyLines(card.lines)
        const key = cardKey(card)
        /** この下書きの、前の保存の失敗の知らせを消す（直ったのに「保存できませんでした」を残さない）。 */
        const settled = () => setMessage((now) => (now?.saveOf === draftKey(card) ? null : now))
        if (key === card.savedKey) {
          if (card.save.kind === 'failed') {
            settled()
            updateCard(id, (c) => ({ ...c, errors: [], save: { kind: 'clean' } }))
          }
          return card
        }
        if (stoppedRef.current) return null
        updateCard(id, (c) => ({ ...c, save: { kind: 'saving' } }))
        try {
          const r = await savePrescription(id, {
            patientId: patient.patientId,
            encounterId,
            versionNumber: card.versionNumber,
            attemptNumber: card.attemptNumber,
            expectedRevision: card.revision,
            dispensing: card.dispensing,
            lines,
            ...(card.versionNumber > 1 ? { correctionReason: card.reason } : {}),
          })
          if (!alive.current) return null
          if (!r.ok) {
            await onProblem(id, r.problem, 'save')
            // どの断りでも「保存しています…」のまま残さない
            updateCard(id, (c) => (c.save.kind === 'saving' ? { ...c, save: { kind: 'failed', message: failed.save } } : c))
            return null
          }
          // 保存できた内容をカードに当てる（純な関数。次の保存がすぐ読めるよう、写し cardsRef にも先に当てる）。
          const apply = (c: Card): Card => {
            let converted = false
            // 全角を直した値は、送った後に欄が書き換わっていないときだけ入れる（どの入力への答えかを持つ。4.3節）。
            const fixes = new Map<string, Partial<LineForm>>()
            card.lines.forEach((l, i) => {
              const n = r.value.normalized.find((x) => x.lineNo === i + 1)
              if (n === undefined) return
              const amount = n.amount !== null && !l.timedMode && l.amount !== n.amount ? n.amount : l.amount
              const days = n.duration !== null && l.days !== n.duration ? n.duration : l.days
              if (amount !== l.amount || days !== l.days) converted = true
              // 投与総量は、直した値を欄に入れ、何をどう直したかを欄の下に出す（prescription-slips.md 17.11）
              const total = n.total !== null && l.totalAmount !== n.total ? n.total : l.totalAmount
              const totalNote = total !== l.totalAmount && toHalfWidth(l.totalAmount) !== l.totalAmount ? `全角の数字を半角に直しました（${l.totalAmount} → ${total}）` : l.totalNote
              fixes.set(l.key, { amount, days, totalAmount: total, totalNote })
            })
            // 直した値だけを今の行に重ねる。送った時点の行で置き換えると、待つ間に薬の欄へ打った文字・足した行（どちらも保存の対象でない）が消える（#1475）
            const fixed = (lines: readonly LineForm[]) => lines.map((l) => ({ ...l, ...fixes.get(l.key) }))
            const savedKey = keyOf(fixed(card.lines), card.dispensing, card.reason)
            const unchanged = cardKey(c) === key
            const lines2 = (unchanged ? fixed(c.lines) : c.lines).map((l, i) => {
              const a = r.value.availability.find((x) => x.lineNo === i + 1)
              return a === undefined ? l : { ...l, availability: a.availability }
            })
            return {
              ...c,
              lines: lines2,
              revision: r.value.revision,
              lastDraftedAt: r.value.lastDraftedAt,
              savedKey,
              review: r.value.review,
              reviewKey: savedKey,
              errors: [],
              save: { kind: 'saved', at: r.value.lastDraftedAt },
              normalizedNote: converted ? '全角の数字を半角に直しました' : null,
            }
          }
          settled()
          const latest = cardsRef.current.find((c) => isLive(c, id))
          const result = latest === undefined ? null : apply(latest)
          if (result !== null) cardsRef.current = cardsRef.current.map((c) => (isLive(c, id) ? result : c))
          setCards((cs) => cs.map((c) => (isLive(c, id) ? apply(c) : c)))
          return result
        } catch (error) {
          const text = failure(error, '保存できませんでした')
          updateCard(id, (c) => ({ ...c, save: { kind: 'failed', message: '保存できませんでした' } }))
          if (text !== '') say(text, 'error', draftKey(card))
          return null
        }
      })
      savingChains.current.set(id, run.catch(() => null))
      return run
    },
    [encounterId, patient.patientId, onProblem, failure, updateCard, say],
  )

  const flushAll = useCallback(async (): Promise<boolean> => {
    let ok = true
    for (const c of cardsRef.current) {
      if (c.closed || c.block !== null) continue
      if ((await saveCard(c.prescriptionId)) === null) ok = false
    }
    return ok
  }, [saveCard])

  useEffect(() => {
    registerFlush(flushAll)
    return () => registerFlush(null)
  }, [registerFlush, flushAll])

  // 自動の保存：最後の入力から3秒（4.7節）。確定の確かめ・破棄の窓の間は止める。
  const dirtyKeys = live.filter((c) => c.block === null && cardKey(c) !== c.savedKey).map((c) => `${c.prescriptionId}:${cardKey(c)}`).join('|')
  const holdSaves = stopped || opening !== null || discard !== null || confirms.some((c) => c.open)
  useEffect(() => {
    if (dirtyKeys === '' || holdSaves) return
    const timer = window.setTimeout(() => void flushAll(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [dirtyKeys, holdSaves, flushAll])

  const started = encounterStatus === 'in_examination'
  const finished = encounterStatus === 'examination_finished' || encounterStatus === 'awaiting_billing' || encounterStatus === 'settled'
  const canCreate = started && panelBlock === null

  /**
   * 処方を作る・写す（#1507）。結果が分からない操作が残る間は、同じ操作だけを、同じ requestId・同じ本文の確かめ直しとして受ける。
   * 作れたと分かってから、読み直した一覧で開き終えるまで（made）は、何も受けない。
   * source は写す元の一覧の行（新しく書くときは null）、from は押したボタン。
   */
  const create = async (source: RxSource | null, from: HTMLElement) => {
    const now = createOpRef.current
    if (now !== null) {
      if (now.phase !== 'made' && (now.source?.versionId ?? null) === (source?.versionId ?? null)) await recheckCreate(from)
      return
    }
    clearNotices()
    await sendCreate({
      body: { requestId: newRequestId(), patientId: patient.patientId, ...(source === null ? {} : { copyFromVersionId: source.versionId }) },
      source: source === null ? null : { versionId: source.versionId, serviceDate: source.serviceDate, lines: source.lines },
      known: new Set(seenRx.current),
      phase: 'sending',
      madeId: null,
      doubted: false,
      extra: null,
      from,
    })
  }

  /** ［作れたか確かめる］・同じ操作の押し直し：最初と同じ要求を送る。受付の状態が変わっていても送る（サーバーは受付の状態より先に、同じ requestId の処方を探す）。 */
  const recheckCreate = async (from: HTMLElement) => {
    const op = createOpRef.current
    if (op?.phase !== 'unknown') return
    clearNotices()
    await sendCreate({ ...op, phase: 'checking', extra: null, from })
  }

  const sendCreate = async (op: CreateOp) => {
    writeCreateOp(op)
    const again = op.phase === 'checking'
    /** 作られていないと分かった。 */
    const notMade = () => {
      writeCreateOp(null)
      createEndedAt.current = performance.now()
      focusSoon({ kind: 'create', at: 'notice', id: '', from: op.from })
    }
    /** 作れたか分からない：同じ要求を残し、一覧を読み直して照らす。 */
    const unclear = async (extra: string | null = null) => {
      createEndedAt.current = performance.now()
      writeCreateOp({ ...op, phase: 'unknown', doubted: true, extra })
      // ［作れたか確かめる］から押して、まだ分からないときは、そのボタンに残す
      if (!(again && op.from.closest('[data-rx-create-unknown]') !== null)) focusSoon({ kind: 'create', at: 'unknown', id: '', from: op.from })
      await reload()
    }
    let r: Awaited<ReturnType<typeof createPrescription>>
    try {
      r = await createPrescription(encounterId, op.body)
    } catch (error) {
      if (!alive.current) return
      if (error instanceof UnauthorizedError) {
        writeCreateOp(again ? { ...op, phase: 'unknown' } : null)
        env.onUnauthorized()
        return
      }
      if (!(error instanceof ForbiddenError)) return unclear()
      const text = failure(error, failed.create)
      // 権限の断りは、同じ requestId の処方を探すより先に返る。確かめ直しで受けても、最初の送信で作られていないとは決まらない
      if (again) return unclear(error.reasonRequired ? null : text)
      say(text)
      notMade()
      return
    }
    if (!alive.current) return
    if (r.ok) {
      writeCreateOp({ ...op, phase: 'made', madeId: r.value.prescriptionId })
      const mine = listSeq.current + 1
      const data = await loadList()
      if (data !== null) takeDrafts(data)
      // 読めなかった：「処方は作れています」を出す（madeUnread）。後から頼んだ読みに追い越されたときは、その読みの一覧で開く
      else if (alive.current && listSeq.current === mine) focusSoon({ kind: 'create', at: 'made', id: '', from: op.from })
      return
    }
    const p = r.problem
    if (p.status >= 500) return unclear()
    if (again && !createRefusedAfterLookup.has(p.type)) {
      if (p.type !== 'not-found' && p.type !== 'prescription-context-mismatch' && p.type !== 'request-id-reused') return unclear()
      if (p.type === 'prescription-context-mismatch') {
        // 患者・受付が合わない：ほかの書き込みも止める（PU-5）。理由は、作れたか確かめられない知らせに書く
        stoppedRef.current = true
        setStopped(true)
      }
      createEndedAt.current = performance.now()
      writeCreateOp({ ...op, phase: 'untellable', extra: null })
      focusSoon({ kind: 'create', at: 'unknown', id: '', from: op.from })
      return
    }
    notMade()
    if (again && p.type === 'copy-source-not-current') say(`${notDone.create}${copySourceNotCurrent}`)
    else await onProblem(null, p, 'create')
    if (p.type === 'copy-source-not-current') await openSources()
  }

  const openSources = async () => {
    const mine = ++sourcesSeq.current
    setSources({ phase: 'loading' })
    try {
      const r = await withReason((reason) => fetchSources(encounterId, reason))
      if (!alive.current || mine !== sourcesSeq.current) return
      setSources(r.ok && matches(r.value) ? { phase: 'ok', data: r.value } : { phase: 'failed' })
    } catch (error) {
      if (!alive.current || mine !== sourcesSeq.current) return
      setSources({ phase: 'failed' })
      failure(error, '写す元を読み込めませんでした')
    }
  }

  /** 版の一覧（PU-10：患者・受付・処方が合わない応答は使わない）。 */
  const readVersions = useCallback(
    async (prescriptionId: string): Promise<RxVersions | null> => {
      try {
        const r = await withReason((reason) => fetchVersions(prescriptionId, reason))
        return r.ok && matches(r.value) && r.value.prescriptionId === prescriptionId && r.value.versions.length > 0 ? r.value : null
      } catch (error) {
        if (alive.current) failure(error, '')
        return null
      }
    },
    [withReason, matches, failure],
  )

  const addAfter = (notes: readonly AfterNote[]) => setAfter((now) => [...now.filter((a) => notes.every((n) => n.id !== a.id)), ...notes])
  const paperNote = (id: string, kind: 'outside' | 'inside' | 'cancelled'): AfterNote => ({ id: `paper:${id}`, text: oldPaperText(kind), slips: id })

  // ---- 確定（5節・14.5） ----

  const windowGate = useWindowGate(rootRef)
  const openConfirm = async (id: string) => {
    if (openingRef.current) return // もう進んでいる（窓は1つだけ開く）
    // 欄に見えている薬と違う薬で確定へ進めない（ボタンを押せなくするだけに頼らない。待つ間は欄を書けない。#1475）
    if (cardsRef.current.some((c) => isLive(c, id) && unpickedRows(c).length > 0)) return
    openingRef.current = true
    const mayOpen = windowGate()
    clearNotices()
    setOpening(id)
    try {
      const saved = await saveCard(id)
      if (saved === null) {
        focusSoon({ kind: 'unsaved', id })
        return
      }
      const data = await loadList()
      if (data === null) return
      const draft = data.myDrafts.find((d) => draftKey(d) === draftKey(saved))
      if (draft === undefined) {
        // 一覧から分かることだけを書く。版が進んでいても、この下書きが確定されたのか、破棄の後の別の下書きが確定されたのかは分からない
        const now = data.finalized.find((f) => f.prescriptionId === id)
        if (data.cancelled.some((c) => c.prescriptionId === id)) await refuse(id, 'rx-cancelled', 'finalize', `${notDone.finalize}この処方は、既に取消になっています。`)
        else if (now !== undefined && now.versionNumber >= saved.versionNumber) await refuse(id, 'discarded', 'finalize', `${notDone.finalize}この下書きは、もうありません（別の画面で確定か破棄をしています）。`)
        else await refuse(id, 'discarded', 'finalize', 'この下書きは、別の画面で破棄されています。')
        return
      }
      // 保存の後に別の画面で保存されていたら、欄と中身がずれたまま続けない
      if (draft.revision !== saved.revision) {
        updateCard(id, (c) => ({ ...c, block: 'conflict', save: { kind: 'clean' } }))
        say(conflictText(draft.lastDraftedAt))
        return
      }
      updateCard(id, (c) => ({ ...c, review: draft.review, reviewKey: c.savedKey }))
      const reasons = draft.review.flatMap((r) =>
        r.blocking.map((b) => `行${r.lineNo}：${b === 'incomplete' || b === 'total-quantity-missing' ? blockingText(b, r.totalQuantityCause, null) : '選び直しが要る（薬・用法が今の一覧で使えません）'}`),
      )
      if (!draft.complete && draft.lines.length === 0) reasons.push('薬が1つもありません')
      setBlockers((b) => ({ ...b, [draftKey(draft)]: reasons }))
      if (reasons.length > 0) return
      // 待つ間に離れようとした・ほかの窓が出た・別のタブへ移った：確定の窓を開かず、欄を書ける形に戻す（UI-5-11。#1322）
      if (!mayOpen()) {
        setHeld({ id, of: 'finalize', text: notProceeded(draft.versionNumber > 1 ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する') })
        return
      }
      onRereadAllergy()
      flushSync(() => writeConfirms((now) => [...now.filter((c) => c.prescriptionId !== id), { prescriptionId: id, draft, requestId: newRequestId(), acks: [], phase: 'confirm', notice: null, sent: null, open: true }]))
    } finally {
      openingRef.current = false
      setOpening(null)
      if (nextFocus.current === null) focusSoon({ kind: 'lost', id })
    }
  }

  const patchConfirm = (id: string, patch: Partial<ConfirmEntry>) => writeConfirms((now) => now.map((c) => (c.prescriptionId === id ? { ...c, ...patch } : c)))
  const dropConfirm = (id: string) => writeConfirms((now) => now.filter((c) => c.prescriptionId !== id))

  const sendFinalize = async (id: string) => {
    const c = confirmsRef.current.find((x) => x.prescriptionId === id)
    if (c === undefined || c.phase === 'sending') return
    const d = c.draft
    /** 結果が分からない後の確かめ直し。最初の確定が行われていないと決まらない限り、「確定していません」と書かない（14.10）。 */
    const again = c.sent !== null
    const correction = d.versionNumber > 1
    const body: FinalizeBody = c.sent ?? {
      requestId: c.requestId,
      patientId: patient.patientId,
      encounterId,
      versionNumber: d.versionNumber,
      attemptNumber: d.attemptNumber,
      expectedRevision: d.revision,
      acknowledgedNoteLines: [...c.acks],
    }
    patchConfirm(id, { phase: 'sending' })
    const r = await attempt(finalizePrescription(id, body))
    if (!alive.current) return
    if (r.kind === 'ok') {
      dropConfirm(id)
      const at = formatTime(r.value.finalizedAt)
      const affected = correction && r.value.printedSlipAffected
      const count = after.filter((a) => a.id !== 'billing' && a.id !== `paper:${id}`).length + (affected ? 1 : 0)
      setMessage(null)
      setNotice(
        correction
          ? `${rxName(d.lines)}の訂正を確定しました（${at}）。第${d.versionNumber - 1}版は［古い版を見る］で読めます。${belowText(count)}`
          : `処方を確定しました（${at}）。受付の状態は変わりません（記録を確定すると「診察終了」になります）。`,
      )
      if (affected) addAfter([paperNote(id, d.dispensing === 'inside' ? 'inside' : 'outside')])
      focusSoon({ kind: 'notice' })
      await reload()
      if (correction) onCorrectionsChanged?.()
      return
    }
    if (r.kind === 'unauthorized') {
      patchConfirm(id, { phase: again ? 'unknown' : 'confirm' })
      env.onUnauthorized()
      return
    }
    if (r.kind === 'forbidden') {
      env.onForbidden()
      if (again) {
        patchConfirm(id, { phase: 'unknown', notice: `この操作の権限がありません。${finalizeStillUnknown}` })
        return
      }
      dropConfirm(id)
      say('処方を書く権限がありません。')
      focusSoon({ kind: 'notice' })
      return
    }
    if (r.kind === 'lost') {
      patchConfirm(id, { phase: 'unknown', sent: body, notice: again ? finalizeStillUnknown : finalizeUnknown })
      return
    }
    const p = r.problem
    if (again) {
      // サーバーは、同じ requestId の確定より先に、患者・受付の照らしと受付の取消を見る。最初の確定がなかったとは決まらない
      if (p.type === 'prescription-context-mismatch' || p.type === 'encounter-cancelled' || p.status === 404 || p.type === 'request-id-reused') {
        dropConfirm(id)
        stop(finalizeCannotTell)
        focusSoon({ kind: 'notice' })
        return
      }
      if (p.type === 'prescription-cancelled') {
        // 訂正が確定した後に取消された場合もある。確定したかは、読み直した取消した処方の版の一覧で分かる（PR #1077 の R4）
        dropConfirm(id)
        say('この処方は、既に取消になっています。確定できていたかは、読み直した取消した処方の［古い版を見る］で確かめてください。')
        focusSoon({ kind: 'notice' })
        await reload()
        if (correction) onCorrectionsChanged?.()
        return
      }
      const decided = p.type === 'draft-already-finalized' || p.type === 'draft-discarded' || p.type === 'draft-not-found' || p.type === 'draft-revision-conflict' ||
        // この3つも、同じ requestId の確定がなかったと確かめた後の判定（最初の確定は行われていない）
        p.type === 'master-entry-unavailable' || p.type === 'prescription-incomplete' || p.type === 'note-quantity-unacknowledged'
      if (!decided) {
        patchConfirm(id, { phase: 'unknown', notice: finalizeStillUnknown })
        return
      }
    }
    if (p.type === 'note-quantity-unacknowledged') {
      // sent を残さない：次は、入れ直したチェックで送る
      if (c.open) patchConfirm(id, { phase: 'confirm', sent: null, notice: '補足に量が書かれた行を確かめてください。' })
      else {
        dropConfirm(id)
        say(`${notDone.finalize}補足に量が書かれた行があります。もう一度、内容を確かめて確定してください。`)
        focusSoon({ kind: 'notice' })
      }
      return
    }
    dropConfirm(id)
    focusSoon({ kind: 'notice' })
    if (p.type === 'master-entry-unavailable' || p.type === 'prescription-incomplete') {
      say('確定できない行があります。印の付いた行を直してください。')
      await reload([id])
      return
    }
    await onProblem(id, p, 'finalize')
    focusSoon(p.type === 'correction-reason-required' || p.type === 'correction-reason-too-long' ? { kind: 'reason', id } : { kind: 'notice' })
  }

  const closeConfirm = (id: string) => {
    const c = confirmsRef.current.find((x) => x.prescriptionId === id)
    if (c === undefined) return
    if (c.sent === null) {
      dropConfirm(id)
      focusSoon({ kind: 'lost', id })
      return
    }
    // 結果が分からないまま閉じた：面の上に確かめる道を残し、その処方の操作を止める（PU-12）
    patchConfirm(id, { open: false })
    focusSoon({ kind: 'notice' })
  }

  // ---- 訂正を始める（14.4・14.10） ----

  const startCorrection = async (rx: FinalizedRx) => {
    if (busy.current !== null) return
    busy.current = 'start'
    setStarting(true)
    clearNotices()
    const id = rx.prescriptionId
    const kept = startRequests.current.get(id)
    const request = kept !== undefined && kept.body.baseVersionId === rx.versionId ? kept : { body: { requestId: newRequestId(), patientId: patient.patientId, encounterId, baseVersionId: rx.versionId }, unknown: false }
    startRequests.current.set(id, request)
    /** 前の送信の結果が分からないまま送り直したときは、「始めていません」と言い切らない。 */
    const head = request.unknown ? '' : '訂正を始めていません。'
    const unknownText = '訂正を始められたか確かめられませんでした。［訂正する］をもう一度押してください（二重にはなりません）。'
    try {
      const r = await attempt(startRxCorrection(id, request.body))
      if (!alive.current) return
      const opened = (data: EncounterPrescriptions | null) => data !== null && data.myDrafts.some((d) => d.prescriptionId === id && d.versionNumber > 1)
      if (r.kind === 'ok') {
        startRequests.current.delete(id)
        const data = await reload([id])
        if (opened(data)) focusSoon({ kind: 'reason', id })
        onCorrectionsChanged?.()
        return
      }
      if (r.kind === 'lost') {
        startRequests.current.set(id, { ...request, unknown: true })
        const data = await reload()
        if (!alive.current) return
        if (opened(data)) {
          startRequests.current.delete(id)
          focusSoon({ kind: 'reason', id })
          onCorrectionsChanged?.()
          return
        }
        say(unknownText)
        focusSoon({ kind: 'notice' })
        return
      }
      if (r.kind === 'unauthorized') {
        env.onUnauthorized()
        return
      }
      focusSoon({ kind: 'notice' })
      if (r.kind === 'forbidden') {
        env.onForbidden()
        say(`${head}この操作の権限がありません。`)
        return
      }
      const p = r.problem
      if (p.status >= 500) {
        say(request.unknown ? unknownText : '訂正を始められませんでした。処方は変わっていません。もう一度押してください。')
        return
      }
      if (p.type !== '') startRequests.current.delete(id)
      switch (p.type) {
        case 'prescription-context-mismatch':
          stop(`${head}${mismatchSentence}`)
          return
        case 'encounter-cancelled':
          stop(`${head}${encounterCancelledSentence}`)
          return
        case 'not-prescription-author':
          say(`${head}${notAuthorSentence}`)
          return
        case 'version-not-latest': {
          const latest = p.body.latestVersionNumber
          say(`訂正を始めていません。この処方は、別の画面で訂正されて${typeof latest === 'number' ? `第${latest}版になっています` : '新しい版になっています'}。一覧を読み直しました。`)
          await reload()
          focusSoon({ kind: 'head', id })
          return
        }
        case 'open-draft-exists': {
          const data = await reload()
          if (opened(data)) {
            say('訂正の下書きが既にあります。続きから書けます。', 'info')
            focusSoon({ kind: 'head', id })
          } else say('訂正を始めていません。この処方の訂正の下書きが、別の画面で始まっています。一覧を読み直しました。')
          onCorrectionsChanged?.()
          return
        }
        case 'prescription-cancelled':
          say('訂正を始めていません。この処方は、既に取消になっています。一覧を読み直しました。')
          await reload()
          return
        default:
          say(request.unknown ? unknownText : '訂正を始められませんでした。処方は変わっていません。もう一度押してください。')
      }
    } finally {
      busy.current = null
      if (alive.current) setStarting(false)
    }
  }

  // ---- 取消（14.6・14.10） ----

  /**
   * 取消の窓の中身にする、今の処方と受付（PU-9）。一覧と受付1件を読み直して、患者・受付を照らす。
   * 読めないときは一覧の表示を変えない（もう一度［取消にする］を押せるように）。読めたときだけ、面の一覧にも当てる。
   */
  const readCurrent = async (id: string): Promise<Current> => {
    const mine = ++listSeq.current
    const now = await readCurrentOnce(id, mine)
    // 作った処方を開くための読み直しを追い越したまま、一覧を読めなかった：開き直しを頼む（作る・写す操作を止めたままにしない。#1507）
    if (alive.current && mine === listSeq.current && createOpRef.current?.phase === 'made') void reload()
    return now
  }
  const readCurrentOnce = async (id: string, mine: number): Promise<Current> => {
    try {
      const [l, e] = await Promise.all([withReason((reason) => fetchPrescriptions(encounterId, reason)), withReason((reason) => fetchEncounter(encounterId, reason))])
      if (!l.ok || !e.ok) return { kind: 'failed' }
      if (!matches(l.value) || !matches(e.value)) return { kind: 'mismatch' }
      const data = l.value
      if (alive.current && mine === listSeq.current) {
        applyList(data)
        takeDrafts(data)
      }
      if (e.value.status === 'cancelled') return { kind: 'encounter-cancelled' }
      const rx = data.finalized.find((f) => f.prescriptionId === id)
      if (rx === undefined) return { kind: 'gone', data }
      if (rx.correctionInProgress !== null || data.myDrafts.some((d) => d.prescriptionId === id && d.versionNumber > 1)) return { kind: 'draft' }
      return reissueOf(e.value) === null ? { kind: 'failed' } : { kind: 'ok', rx, encounter: e.value, data }
    } catch (error) {
      if (alive.current) failure(error, '')
      return { kind: 'failed' }
    }
  }

  const draftFirst = '訂正の下書きがあります。取消すには、先に訂正の下書きを破棄してください。'

  const openCancel = async (rx: FinalizedRx) => {
    if (busy.current !== null) return
    busy.current = 'read'
    const mayOpen = windowGate()
    const id = rx.prescriptionId
    clearNotices()
    setReading(id)
    const now = await readCurrent(id)
    busy.current = null
    if (!alive.current) return
    setReading(null)
    if (now.kind === 'ok') {
      // 確定の窓と同じ：読み直しを待つ間に離れようとした・ほかの窓が出たなら、取消の窓を開かない（UI-5-11。#1322）
      if (!mayOpen()) {
        setHeld({ id, of: 'cancel', text: '取消へ進んでいません。取消すときは、もう一度［取消にする］を押してください。' })
        focusSoon({ kind: 'lost', id })
        return
      }
      const entry: CancelEntry = {
        prescriptionId: id,
        requestId: newRequestId(),
        rx: now.rx,
        encounter: now.encounter,
        cause: null,
        reason: '',
        replaced: null,
        reissueChecked: false,
        phase: 'input',
        notice: null,
        causeError: null,
        reasonError: null,
        sent: null,
        open: true,
      }
      flushSync(() => writeCancels((c) => [...c.filter((x) => x.prescriptionId !== id), entry]))
      return
    }
    focusSoon({ kind: 'notice' })
    if (now.kind === 'mismatch') stop(`取消にしていません。${mismatchSentence}`)
    else if (now.kind === 'encounter-cancelled') stop(`取消にしていません。${encounterCancelledSentence}`)
    else say(now.kind === 'gone' ? cancelGone : now.kind === 'draft' ? `取消にしていません。${draftFirst}` : cancelReadFailed)
  }

  const patchCancel = (id: string, patch: Partial<CancelEntry>) => writeCancels((now) => now.map((c) => (c.prescriptionId === id ? { ...c, ...patch } : c)))
  const dropCancel = (id: string) => writeCancels((now) => now.filter((c) => c.prescriptionId !== id))

  /** 「既に取消になっています」：誰がいつ取消したかと、取り違えの注意は、読み直した一覧から作る（自分が送った値で決めない）。 */
  const sayAlreadyCancelled = (id: string, data: EncounterPrescriptions | null) => {
    const c = data?.cancelled.find((x) => x.prescriptionId === id)?.cancellation ?? null
    say(alreadyCancelledText(c))
    if (c?.cause === 'mixup') addAfter([{ id: 'mixup', text: mixupAfter(statusLabels), slips: null }])
  }

  const sendCancel = async (id: string) => {
    const s = cancelsRef.current.find((x) => x.prescriptionId === id)
    if (s === undefined || s.phase === 'sending' || s.phase === 'rereading') return
    /** 結果が分からない後の確かめ直し（14.10「確かめ直しの答え」）。 */
    const again = s.sent !== null
    if (!again && s.cause === null) return
    const body: CancelRxBody = s.sent ?? { requestId: s.requestId, patientId: patient.patientId, encounterId, versionId: s.rx.versionId, cause: s.cause ?? 'other', reason: s.reason }
    patchCancel(id, { phase: 'sending', notice: null, causeError: null, reasonError: null })
    const r = await attempt(cancelPrescription(id, body))
    if (!alive.current) return
    const first = again ? firstCancelNotDone : ''
    const close = () => {
      dropCancel(id)
      focusSoon({ kind: 'notice' })
    }
    if (r.kind === 'ok') {
      close()
      const billing = isBillingStage(r.value.encounterStatus)
      const notes: AfterNote[] = [
        ...(body.cause === 'mixup' ? [{ id: 'mixup', text: mixupAfter(statusLabels), slips: null }] : []),
        ...(r.value.printedSlipAffected ? [paperNote(id, 'cancelled')] : []),
        ...(billing ? [{ id: 'billing', text: billingAfter(r.value.encounterStatus, statusLabels, r.value.encounterPrescriptionsAllCancelled), slips: null }] : []),
      ]
      const count = after.filter((a) => a.id !== 'billing' && notes.every((n) => n.id !== a.id)).length + notes.length
      setMessage(null)
      setNotice(`${rxName(s.rx.lines)}を取消にしました（${formatTime(r.value.cancelledAt)}）。${belowText(count)}`)
      addAfter(notes)
      await reload()
      return
    }
    if (r.kind === 'unauthorized') {
      patchCancel(id, { phase: again ? 'unknown' : 'input', notice: again ? s.notice : null })
      env.onUnauthorized()
      return
    }
    if (r.kind === 'lost') {
      patchCancel(id, { phase: 'unknown', sent: body, notice: again ? cancelStillUnknown : cancelUnknown })
      return
    }
    if (r.kind === 'forbidden') {
      env.onForbidden()
      patchCancel(id, again ? { phase: 'unknown', notice: `この操作の権限がありません。${cancelStillUnknown}` } : { phase: 'input', notice: '取消にしていません。この操作の権限がありません。' })
      return
    }
    const p = r.problem
    switch (p.type) {
      case 'version-not-latest':
        await replaceCancel(id, first)
        return
      case 'open-draft-exists':
        close()
        say(`${first}取消にしていません。${draftFirst}`)
        await reload()
        onCorrectionsChanged?.()
        return
      case 'not-prescription-author':
        close()
        say(`${first}取消にしていません。${notAuthorSentence}`)
        return
      case 'encounter-cancelled':
        close()
        stop(`${first}取消にしていません。${encounterCancelledSentence}`)
        return
      case 'prescription-already-cancelled': {
        const data = await reload()
        if (!alive.current) return
        close()
        sayAlreadyCancelled(id, data)
        return
      }
    }
    if (p.type === 'prescription-context-mismatch' || p.status === 404 || p.type === 'request-id-reused') {
      close()
      if (again) stop(cancelCannotTell)
      else if (p.type === 'prescription-context-mismatch') stop(`取消にしていません。${mismatchSentence}`)
      else {
        say(p.status === 404 ? cancelGone : '取消にできたかは、読み直した一覧で確かめてください。')
        await reload()
      }
      return
    }
    if (again) {
      patchCancel(id, { phase: 'unknown', notice: cancelStillUnknown })
      return
    }
    if (p.type === 'invalid-cancel-cause') patchCancel(id, { phase: 'input', causeError: '区分を選んでください' })
    else if (p.type === 'cancel-reason-required' || p.type === 'cancel-reason-too-long') patchCancel(id, { phase: 'input', reasonError: `取消の理由を入れてください（1〜${reasonMax}文字）` })
    else patchCancel(id, { phase: 'input', notice: '取消にできませんでした。処方は変わっていません。もう一度［取消にする］を押してください。' })
  }

  /** 409 version-not-latest：同じ2つを読み直し、窓の中身を今の版に替える。チェックを入れるまで送れない（14.10「中身が替わったとき」）。 */
  const replaceCancel = async (id: string, first: string) => {
    patchCancel(id, { phase: 'rereading', sent: null, open: true })
    const requestId = cancelsRef.current.find((x) => x.prescriptionId === id)?.requestId
    const now = await readCurrent(id)
    const s = cancelsRef.current.find((x) => x.prescriptionId === id)
    // 待つ間に窓を閉じた・開き直した・画面が外れたら、何も替えない（PU-9・PU-10）
    if (!alive.current || s === undefined || s.requestId !== requestId || s.phase !== 'rereading') return
    if (now.kind === 'ok' && now.rx.versionId !== s.rx.versionId) {
      const n = now.rx.versionNumber
      patchCancel(id, {
        phase: 'input',
        requestId: newRequestId(),
        rx: now.rx,
        encounter: now.encounter,
        replaced: { from: s.rx.versionNumber, checked: false, seq: (s.replaced?.seq ?? 0) + 1 },
        reissueChecked: false,
        notice: `${first}${cancelReplaced(n)}`,
      })
      return
    }
    dropCancel(id)
    focusSoon({ kind: 'notice' })
    if (now.kind === 'gone') {
      if (now.data.cancelled.some((c) => c.prescriptionId === id)) sayAlreadyCancelled(id, now.data)
      else say(`${first}${cancelGone}`)
    } else if (now.kind === 'draft') say(`${first}取消にしていません。${draftFirst}`)
    else if (now.kind === 'encounter-cancelled') stop(`${first}取消にしていません。${encounterCancelledSentence}`)
    else if (now.kind === 'mismatch') stop(`${first}取消にしていません。${mismatchSentence}`)
    else {
      // 古い版のカードから続けさせない。一覧も［読み直す］の形にする
      setList({ phase: 'failed' })
      say(`${first}${cancelReplacedUnread}`)
    }
  }

  const closeCancel = (id: string) => {
    const s = cancelsRef.current.find((x) => x.prescriptionId === id)
    if (s === undefined) return
    if (s.sent !== null) {
      patchCancel(id, { open: false })
      focusSoon({ kind: 'notice' })
      return
    }
    dropCancel(id)
    focusSoon({ kind: 'cancel', id })
    // 版が替わったことが分かった後に閉じたら、面のカードも今の版にする
    if (s.phase === 'rereading') void reload()
  }

  // ---- 破棄 ----

  const doDiscard = async (target: Card) => {
    const id = target.prescriptionId
    setDiscard(null)
    focusSoon({ kind: 'notice' })
    // 走っている自動の保存が終わってから、いちばん新しい revision で破棄する
    await savingChains.current.get(id)
    const card = cardsRef.current.find((c) => isLive(c, id))
    if (!alive.current || card === undefined || card.block !== null) return
    if (draftKey(card) !== draftKey(target)) {
      say(`${notDone.discard}窓を開いている間に、下書きが入れ替わりました。今の下書きを確かめてください。`)
      return
    }
    const correction = card.versionNumber > 1
    const r = await attempt(discardPrescription(id, { patientId: patient.patientId, encounterId, versionNumber: card.versionNumber, attemptNumber: card.attemptNumber, expectedRevision: card.revision }))
    if (!alive.current) return
    if (r.kind === 'unauthorized') {
      env.onUnauthorized()
      return
    }
    focusSoon({ kind: 'notice' })
    if (r.kind === 'ok') {
      const at = formatTime(new Date().toISOString())
      setCards((cs) => cs.filter((c) => !isLive(c, id)))
      // 二度目の破棄も 200 になる。その間に別の画面で訂正が確定していることがあるので、今の版は読み直した一覧から書く
      const data = await reload()
      if (!alive.current) return
      setMessage(null)
      setNotice(`${correction ? '訂正' : '処方'}の下書きを破棄しました（${at}）。${nowSentence(data, id, card.versionNumber - 1)}`)
      focusSoon({ kind: 'notice' })
      if (correction) onCorrectionsChanged?.()
      return
    }
    if (r.kind === 'forbidden') {
      env.onForbidden()
      say('処方を書く権限がありません。')
      return
    }
    if (r.kind === 'lost') {
      say('下書きを破棄できたか確かめられませんでした。読み直した一覧で確かめてください。')
      await reload()
      if (correction) onCorrectionsChanged?.()
      return
    }
    await onProblem(id, r.problem, 'discard')
    focusSoon({ kind: 'notice' })
  }

  /** 保存されている内容に切り替える・もう保存できない下書きを閉じて今の処方に戻る。閉じるときは、同じ処方の書きかけの下書きには触らない。 */
  const reloadCard = async (card: Card) => {
    const id = card.prescriptionId
    const data = await loadList()
    if (data === null) return
    clearNotices()
    if (card.closed) setCards((cs) => cs.filter((c) => !(c.closed && draftKey(c) === draftKey(card))))
    takeDrafts(data, card.closed ? [] : [id])
    const remains = [...data.finalized, ...data.cancelled, ...data.myDrafts].some((x) => x.prescriptionId === id)
    focusSoon(remains ? { kind: 'head', id } : { kind: 'first' })
  }

  const confirmOpen = confirms.find((c) => c.open)
  const cancelOpen = cancels.find((c) => c.open)
  const lockedIds = new Set([...confirms, ...cancels].filter((c) => c.sent !== null).map((c) => c.prescriptionId))
  const today = clinicToday()

  const dialogs = (
    <>
      {confirmOpen !== undefined && (
        <ConfirmRxDialog
          confirm={confirmOpen}
          patient={patient}
          encounter={encounter}
          statusLabels={statusLabels}
          today={today}
          allergyText={allergyText}
          sourceGone={confirmOpen.draft.versionNumber === 1 && sourceGone.has(confirmOpen.prescriptionId)}
          createDoubt={createDoubt}
          otherFinalized={list.phase !== 'ok' ? null : list.data.finalized.filter((f) => f.prescriptionId !== confirmOpen.prescriptionId).length}
          otherDrafts={live.length - 1}
          onAck={(lineNo, checked) =>
            patchConfirm(confirmOpen.prescriptionId, { acks: checked ? [...confirmOpen.acks, lineNo].sort((a, b) => a - b) : confirmOpen.acks.filter((n) => n !== lineNo) })
          }
          onCancel={() => closeConfirm(confirmOpen.prescriptionId)}
          onSend={() => void sendFinalize(confirmOpen.prescriptionId)}
        />
      )}
      {cancelOpen !== undefined && (
        <CancelRxDialog
          state={cancelOpen}
          patient={patient}
          statusLabels={statusLabels}
          today={today}
          onChange={(patch) => patchCancel(cancelOpen.prescriptionId, patch)}
          onCancel={() => closeCancel(cancelOpen.prescriptionId)}
          onSend={() => void sendCancel(cancelOpen.prescriptionId)}
        />
      )}
      {discard !== null && (
        <ZeroLook>
          <Dialog title={discard.versionNumber > 1 ? '訂正の下書きを破棄する' : '処方の下書きを破棄する'} onCancel={() => setDiscard(null)}>
            <p>
              {discard.versionNumber > 1
                ? `訂正の下書き（第${discard.versionNumber}版）を破棄します。入れた内容と理由は戻せません。今の処方は第${discard.versionNumber - 1}版のままです。`
                : `この処方（${discard.dispensing === 'inside' ? '院内' : '院外'}、${bodyLines(discard.lines).length}剤）の下書きを破棄します。破棄した下書きは戻せません（破棄したことは記録に残ります）。`}
            </p>
            <DialogActions cancel={<Button onClick={() => setDiscard(null)}>やめる</Button>} action={<Button onClick={() => void doDiscard(discard)}>破棄する</Button>} />
          </Dialog>
        </ZeroLook>
      )}
    </>
  )

  /** 作れたと分かったが、一覧を読めていない（読み直す間も、読み直しがまた失敗しても、作れていることを消さない）。 */
  const madeUnread = createOp?.phase === 'made' && list.phase !== 'ok'
  /** ［読み直す］：読めなかった一覧を、もう一度読む。 */
  const rereadList = async () => {
    if (list.phase === 'loading') return
    clearNotices()
    setList({ phase: 'loading' })
    await reload()
    if (nextFocus.current === null) focusSoon({ kind: 'lost', id: null })
  }
  const notices = (
    <ZeroLook>
      <div className={cardStyles.notices} ref={noticeRef} data-rx-notices="">
        {panelBlock !== null && (
          <div tabIndex={-1}>
            <Notice kind="error"><ReopenText>{panelBlock}</ReopenText></Notice>
          </div>
        )}
        {madeUnread && (
          // ボタンは、名指しする文と同じ段に続ける（分けて面の下に置くと、低い画面で見えない。UI-6-2）
          <div tabIndex={-1} data-rx-create-made="">
            <Notice kind="warning">
              <p className={cardStyles.text}>
                この受付の処方を読み込めませんでした。確定した処方も下書きも、今は見えていません。処方は作れています。［読み直す］を押すと、一覧に出ます。{' '}
                {/* 待つ間も disabled にせず、フォーカスを残す（UI-7-9 の(1)） */}
                <Button className={cardStyles.small} aria-disabled={list.phase === 'loading' || undefined} aria-busy={list.phase === 'loading' || undefined} onClick={() => void rereadList()}>
                  {list.phase === 'loading' ? '読み直しています…' : '読み直す'}
                </Button>
              </p>
            </Notice>
          </div>
        )}
        {message !== null && (
          <div tabIndex={-1}>
            <Notice kind={message.kind}>{message.text}</Notice>
          </div>
        )}
        {notice !== null && (
          <div tabIndex={-1}>
            <Notice kind="done">{notice}</Notice>
          </div>
        )}
        {createOp !== null && (createOp.phase === 'unknown' || createOp.phase === 'checking' || createOp.phase === 'untellable') && (
          <div tabIndex={-1} data-rx-create-unknown="">
            <Notice kind="warning">
              {createOp.phase === 'untellable' ? (
                <p className={cardStyles.text}><ReopenText>{createUntellable}</ReopenText></p>
              ) : (
                // 文とボタンを1つの段に続ける。分けると、1366×660 の面（高さ 121px）に入らず、文かボタンのどちらかが切れる
                <p className={cardStyles.text}>
                  {createUnknownText(createOp.source, createOp.extra !== null)}
                  ［作れたか確かめる］を押してください。まだできていなければ、ここで作ります（2件にはなりません）。確かめるまで、ほかの処方を作る・写す操作は押せません。{createOp.extra}{' '}
                  {/* 待つ間も disabled にせず、フォーカスを残す（UI-7-9 の(1)） */}
                  <Button
                    className={cardStyles.small}
                    aria-disabled={createOp.phase === 'checking' || undefined}
                    aria-busy={createOp.phase === 'checking' || undefined}
                    onClick={(e) => void recheckCreate(e.currentTarget)}
                  >
                    {createOp.phase === 'checking' ? '確かめています…' : '作れたか確かめる'}
                  </Button>
                </p>
              )}
            </Notice>
          </div>
        )}
        {confirms
          .filter((c) => !c.open)
          .map((c) => (
            <div key={`f:${c.prescriptionId}`} tabIndex={-1}>
              <Notice kind="warning">
                <p className={cardStyles.text}>
                  {`${rxName(c.draft.lines)}${c.draft.versionNumber > 1 ? 'の訂正' : ''}を確定できたかどうか、まだ確かめていません。${c.notice === finalizeUnknown || c.notice === null ? '' : c.notice}`}
                </p>
                <Button className={cardStyles.small} busy={c.phase === 'sending'} busyText="確かめています…" onClick={() => void sendFinalize(c.prescriptionId)}>
                  確定されたか確かめる
                </Button>
              </Notice>
            </div>
          ))}
        {cancels
          .filter((c) => !c.open)
          .map((c) => (
            <div key={`c:${c.prescriptionId}`} tabIndex={-1}>
              <Notice kind="warning">
                <p className={cardStyles.text}>{`${rxName(c.rx.lines)}を取消にできたかどうか、まだ確かめていません。${c.notice === cancelUnknown || c.notice === null ? '' : c.notice}`}</p>
                <Button className={cardStyles.small} busy={c.phase === 'sending'} busyText="確かめています…" onClick={() => void sendCancel(c.prescriptionId)}>
                  取消にできたか確かめる
                </Button>
              </Notice>
            </div>
          ))}
        {after.map((a) => (
          <div key={a.id} tabIndex={-1}>
            <Notice kind="warning">
              <p className={cardStyles.text}>{a.text}</p>
              {a.slips !== null && onOpenSlips !== undefined && (
                <Button className={cardStyles.small} onClick={() => a.slips !== null && onOpenSlips(a.slips)}>
                  処方箋の画面を開く
                </Button>
              )}
            </Notice>
          </div>
        ))}
      </div>
    </ZeroLook>
  )

  /** 作る・写す操作の結果が出た直後の、続けての押しの2回目を受けない（同じ所に来た作る・写す・破棄などに当たる。UI-5-6）。 */
  const skipRepeat = (e: MouseEvent<HTMLElement>) => {
    if (e.detail < 2 || performance.now() - createEndedAt.current > repressMs) return
    if (!(e.target instanceof Element) || e.target.closest('button') === null) return
    e.preventDefault()
    e.stopPropagation()
  }

  if (list.phase !== 'ok') {
    return (
      <div ref={rootRef} className="prescription-panel" onClickCapture={skipRepeat}>
        {notices}
        {head}
        {list.phase === 'loading' ? (
          <p role="status">処方を読み込んでいます…</p>
        ) : (
          // 「処方は作れています」の知らせに［読み直す］があるときは、同じボタンを2つ並べない
          !madeUnread && (
            <>
              <Notice kind="error">処方を読み込めませんでした。［読み直す］を押してください。</Notice>
              <Button onClick={() => void rereadList()}>読み直す</Button>
            </>
          )
        )}
        {dialogs}
      </div>
    )
  }

  const data = list.data
  const masterLine = usages !== null && usages.length > 0 ? `用法 ${usages[0].source} ${usages[0].version}` : null
  const others = newOtherDrafts(data)
  const newCards = live.filter((c) => c.versionNumber === 1)
  const corrections = live.filter((c) => c.versionNumber > 1)
  const known = (c: Card) => data.finalized.some((f) => f.prescriptionId === c.prescriptionId) || data.cancelled.some((x) => x.prescriptionId === c.prescriptionId)
  const closedCard = (card: Card) => (
    <DraftCard
      key={`closed:${draftKey(card)}`}
      index={0}
      card={card}
      now={nowSentence(data, card.prescriptionId, -1)}
      usages={usages ?? []}
      readOnly
      canDiscard={false}
      blockers={null}
      onChange={() => undefined}
      onSave={() => undefined}
      onSaveClick={() => undefined}
      onFinalize={() => undefined}
      onDiscard={() => undefined}
      onReload={() => void reloadCard(card)}
    />
  )
  /** もう保存できない下書き。その処方の今のカードのすぐ下に置く（処方がもうないものは、書きかけの下書きの後）。 */
  const closedOf = (id: string) => cards.filter((c) => c.closed && c.prescriptionId === id).map(closedCard)

  const heldNote = (id: string, of: Held['of']) =>
    held?.id !== id || held.of !== of ? null : (
      <div ref={heldRef} tabIndex={-1}>
        <Notice kind="warning">{held.text}</Notice>
      </div>
    )

  /**
   * 作れたか分からなかった処方を開いた知らせと、写した元がない注意。面の上でなく、その下書きの見出しのすぐ下に出す
   * （下書きが複数あると、面の上の知らせは、開いた下書きから離れて見えない。#1507）。
   */
  const openedNote = (card: Card) => {
    if (card.versionNumber !== 1) return null
    const gone = sourceGone.has(card.prescriptionId)
    const opened = created?.id === card.prescriptionId ? created.text : null
    if (!gone && opened === null) return null
    return (
      <ZeroLook>
        <div className={cardStyles.notices}>
          {gone && (
            <div data-rx-source-gone="">
              <Notice kind="warning">{copySourceGoneText}</Notice>
            </div>
          )}
          {opened !== null && (
            <div data-rx-created="">
              <Notice kind="done">{opened}</Notice>
            </div>
          )}
        </div>
      </ZeroLook>
    )
  }

  const draftCard = (card: Card, index: number) => {
    const correction = card.versionNumber > 1
    const stuck = card.block !== null || stopped || opening !== null || confirmOpen !== undefined || lockedIds.has(card.prescriptionId)
    return (
      <DraftCard
        key={`draft:${card.prescriptionId}`}
        index={index}
        card={card}
        usages={usages ?? []}
        // 訂正の下書きは「診察終了」以後も書ける。版1の下書きは診察中だけ（14.4）
        readOnly={stuck || !(started || (correction && finished))}
        canDiscard={!stuck && encounterStatus !== 'cancelled'}
        blockers={blockers[draftKey(card)] ?? null}
        openedNote={openedNote(card)}
        heldNote={heldNote(card.prescriptionId, 'finalize')}
        onChange={(f) => updateCard(card.prescriptionId, f)}
        onSave={() => void saveCard(card.prescriptionId)}
        onSaveClick={() => void saveCard(card.prescriptionId).then((saved) => focusSoon({ kind: saved === null ? 'unsaved' : 'lost', id: card.prescriptionId }))}
        onFinalize={() => void openConfirm(card.prescriptionId)}
        onDiscard={() => setDiscard(card)}
        onReload={() => void reloadCard(card)}
      />
    )
  }

  /**
   * 作る・写すボタンの押せない形。結果が出るまで別の操作は押せず、同じ操作は確かめ直しとして押せる（待つ間は、押したボタンにフォーカスを残すため aria-disabled）。
   * 作れたと分かっても、一覧で開き終えるまでは押せない。
   */
  const creating = createOp
  /** 押せない理由を出すか（最初の応答と、作れた後の一覧を待つ短い間は出さない。文が出入りして、押す所が動くため）。 */
  const createHeld = creating !== null && creating.phase !== 'sending' && creating.phase !== 'made'
  const createHeldText = '前の操作で処方を作れたか確かめるまで、押せません。'
  /** 結果を待っている操作と同じ操作か（同じ操作だけは、確かめ直しとして押せる）。 */
  const isSameCreate = (versionId: string | null) => creating !== null && creating.phase !== 'untellable' && (creating.source?.versionId ?? null) === versionId
  const createState = (versionId: string | null, reasonId: string) => {
    const same = isSameCreate(versionId)
    const waiting = creating?.phase === 'sending' || creating?.phase === 'checking' || creating?.phase === 'made'
    return {
      disabled: !canCreate || (creating !== null && !same),
      'aria-disabled': (same && waiting) || undefined,
      'aria-describedby': createHeld && !same ? reasonId : undefined,
      className: cardStyles.small,
    }
  }

  return (
    <div ref={rootRef} className="prescription-panel" onClickCapture={skipRepeat}>
      {notices}
      {head}
      {!started && !finished && encounterStatus !== 'cancelled' && <p>まだ診察を始めていません（{statusLabels[encounterStatus]}）。記録の［診察を始める］を押すと、処方を書けます。</p>}
      {others.map((o) => (
        <div key={o.prescriptionId} tabIndex={-1} data-rx-other="">
          <Notice kind="info">
            この受付には、{staffName(o.author)} 医師の処方の下書き（未確定）があります。中身は書いた医師だけが見られます。この下書きが確定か破棄されるまで、記録を確定できません。
          </Notice>
        </div>
      ))}

      {newCards.map((card, i) => draftCard(card, i + 1))}
      {cards.filter((c) => c.closed && !known(c)).map(closedCard)}

      <section aria-labelledby="rx-finalized-title" className="rx-finalized">
        <h3 id="rx-finalized-title" tabIndex={-1}>
          この受付の確定した処方（{data.finalized.length}件）
        </h3>
        {data.finalized.length === 0 &&
          live.length === 0 &&
          others.length === 0 &&
          (data.cancelled.length === 0 ? (
            // 記録の確定の後は、2つのボタンが出ていないので案内しない
            <p>{finished ? 'この受付の処方はありません。' : 'この受付の処方はまだありません（［前回の処方を写す］か［新しい処方を書く］で始めます）'}</p>
          ) : (
            <p>今の処方はありません（取消した処方が {data.cancelled.length}件あります）。</p>
          ))}
        <div data-rx-list="finalized">
          {data.finalized.map((f, i) => {
            const correction = corrections.find((c) => c.prescriptionId === f.prescriptionId)
            if (correction !== undefined)
              return (
                <Fragment key={f.prescriptionId}>
                  {draftCard(correction, i + 1)}
                  {closedOf(f.prescriptionId)}
                </Fragment>
              )
            return (
              <Fragment key={f.prescriptionId}>
                <FinalizedCard
                  key={f.versionId}
                  index={i + 1}
                  rx={f}
                  encounterStatus={encounterStatus}
                  viewerStaffId={data.viewerStaffId}
                  locked={stopped || starting || (reading !== null && reading !== f.prescriptionId) || lockedIds.has(f.prescriptionId)}
                  reading={reading === f.prescriptionId}
                  heldNote={heldNote(f.prescriptionId, 'cancel')}
                  readVersions={readVersions}
                  onStart={() => void startCorrection(f)}
                  onCancel={() => void openCancel(f)}
                  onOpenSlips={onOpenSlips === undefined ? undefined : () => onOpenSlips(f.prescriptionId)}
                />
                {closedOf(f.prescriptionId)}
              </Fragment>
            )
          })}
        </div>
        {data.cancelled.map((c) => (
          <Fragment key={`cancelled:${c.prescriptionId}`}>
            <CancelledCard rx={c} readVersions={readVersions} />
            {closedOf(c.prescriptionId)}
          </Fragment>
        ))}
      </section>

      {/* 足せないことの知らせは、足すボタンのあった所に出す（上に置くと、カードの操作が 1366×768 で面の外へ押し出される。14.3 の見本 pc-exam） */}
      {finished && (
        <Notice kind="info">
          {revertable
            ? <>記録を確定した後の受付には処方を足せません。足すときは、見出しの［状態を戻す］で受付を「{statusLabels.in_examination}」に戻してください。</>
            : finishedNotRevertableText('処方')}
        </Notice>
      )}
      {!finished && (
        <p className={styles.starts}>
          <Button className={cardStyles.small} onClick={() => void openSources()} disabled={panelBlock !== null}>
            前回の処方を写す
          </Button>
          <Button {...createState(null, newReasonId)} onClick={(e) => void create(null, e.currentTarget)}>
            新しい処方を書く
          </Button>
          {createHeld && !isSameCreate(null) && (
            <span id={newReasonId} className={textStyles.hint}>
              {createHeldText}
            </span>
          )}
        </p>
      )}

      {sources !== null && (
        <section aria-labelledby="rx-sources-title" className="rx-sources">
          {sources.phase === 'loading' && <p role="status">写す元を読み込んでいます…</p>}
          {sources.phase === 'failed' && <Notice kind="error">写す元を読み込めませんでした。もう一度［前回の処方を写す］を押してください。</Notice>}
          {sources.phase === 'ok' &&
            (sources.data.items.length === 0 ? (
              <p id="rx-sources-title">
                患者ID <PatientNumber value={patient.patientNumber} />　{patient.name} さんの確定した処方はありません。
              </p>
            ) : (
              <>
                <h3 id="rx-sources-title">
                  患者ID <PatientNumber value={patient.patientNumber} />　{patient.name} さんの処方（今の確定版。受診の新しい順）
                </h3>
                {createHeld && (
                  <p id={copyReasonId} className={textStyles.hint}>
                    {createHeldText}
                  </p>
                )}
                <table className={styles.sources}>
                  <thead>
                    <tr>
                      <th scope="col">受診の日</th>
                      <th scope="col">確定</th>
                      <th scope="col">院外/院内</th>
                      <th scope="col">薬（量・用法・日数）</th>
                      <th scope="col">印</th>
                      <th scope="col">操作</th>
                    </tr>
                  </thead>
                  <tbody>
                    {sources.data.items.map((s) => (
                      <tr key={s.versionId}>
                        {/* 選ぶ手がかりは受診の日。後の日に訂正した確定の日時は、隣の列に分けて出す（#1397） */}
                        <td>
                          <div>{formatDate(s.serviceDate)}</div>
                          <div>{visitReceptionText(s)}</div>
                          {s.encounterId === encounterId && <Mark kind="neutral">この受付</Mark>}
                        </td>
                        <td>
                          <div>{staffName(s.finalizedBy)}</div>
                          <div>{formatDateTime(s.finalizedAt)}</div>
                          {s.versionNumber > 1 && <StateLabel kind="corrected">{`訂正あり（第${s.versionNumber}版）`}</StateLabel>}
                        </td>
                        <td className={styles.sourceDispensing}>{s.dispensing === 'inside' ? '院内' : '院外'}</td>
                        {/* 1剤ごとに行を分ける。つなげると、狭い列で隣の受診の薬・量と読み違える（#1397） */}
                        <td className={styles.sourceDrugs}>
                          <ul>
                            {s.lines.map((l) => (
                              <li key={l.lineNo}>
                                <KeepPairs>{lineSummary(l)}</KeepPairs>
                              </li>
                            ))}
                          </ul>
                        </td>
                        <td>
                          {/* 写すことは止めない。前の版の内容であることだけを、同じ行に出す（14.12。HZ-141） */}
                          {s.correctionInProgress !== null && (
                            <>
                              <Mark kind="caution">訂正中</Mark> 訂正する前の内容です。{' '}
                            </>
                          )}
                          {s.lines.some((l) => l.availability !== null && l.availability !== 'ok') ? '選び直しが要る行があります' : s.correctionInProgress === null ? 'なし' : ''}
                        </td>
                        <td className={styles.sourceAction}>
                          <Button {...createState(s.versionId, copyReasonId)} onClick={(e) => void create(s, e.currentTarget)}>
                            この処方を写す
                          </Button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </>
            ))}
          <Button className={cardStyles.small} onClick={() => setSources(null)}>
            やめる
          </Button>
        </section>
      )}

      <p className={textStyles.hint}>薬・用法の一覧：{masterLine ?? '読み込んでいません'}</p>

      {dialogs}
    </div>
  )
}

/**
 * 開いた下書きを見える位置へ送る：「開きました」、見出し、写した元がない注意の順に送り、全部は入らないときは後のものを優先する
 * （注意の全文 → 見出し → 「開きました」。#1507、UI-6-9）。
 */
function revealOpened(head: HTMLElement) {
  const card = head.closest('[data-rx-card]')
  card?.querySelector('[data-rx-created]')?.scrollIntoView?.({ block: 'nearest' })
  head.scrollIntoView?.({ block: 'nearest' })
  card?.querySelector('[data-rx-source-gone]')?.scrollIntoView?.({ block: 'nearest' })
}

/** 記録の確定を止める下書き（新しい処方の、ほかの医師の下書き）。訂正の下書きは、元の確定した処方の印で示し、数えない（14.3）。 */
function newOtherDrafts(data: EncounterPrescriptions) {
  const correcting = new Set(data.finalized.filter((f) => f.correctionInProgress !== null).map((f) => f.prescriptionId))
  return data.otherDrafts.filter((o) => !correcting.has(o.prescriptionId))
}

/** 件数（2.1・14.3・14.13）。訂正の下書きは、元の確定した処方で数えるので下書きに足さない。 */
function countsOf(data: EncounterPrescriptions): RxCounts {
  const others = newOtherDrafts(data).length
  return {
    drafts: data.myDrafts.filter((d) => d.versionNumber === 1).length + others,
    others,
    finalized: data.finalized.length,
    correcting: data.finalized.filter((f) => f.correctionInProgress !== null || data.myDrafts.some((d) => d.prescriptionId === f.prescriptionId && d.versionNumber > 1)).length,
    cancelled: data.cancelled.length,
  }
}

const belowText = (count: number): string => (count === 0 ? '' : `下の注意 ${count}件を確かめてください。`)

/**
 * 断られた・破棄した後に添える「今の処方」の文。手元のカードの番号から推し量らず、読み直した一覧から作る（読めなければ何も書かない。14.10）。
 * base は、その下書きの元の版（新しい処方なら 0、比べないなら -1）。
 */
function nowSentence(data: EncounterPrescriptions | null, id: string, base: number): string {
  if (data === null) return ''
  if (data.cancelled.some((c) => c.prescriptionId === id)) return 'この処方は取消になっています。'
  const n = data.finalized.find((f) => f.prescriptionId === id)?.versionNumber
  return n === undefined ? '' : n === base ? `処方は第${n}版のままです。` : `今の処方は第${n}版です。`
}

const conflictText = (at: string | null): string =>
  `この下書きは、別の画面で保存されています${at === null ? '' : `（${formatTime(at)}）`}。この画面の入力は、まだ保存されていません。［保存されている内容に切り替える］で読み直してください。`

/** 入力中の行を、画面に出る文字に分ける（元の版との違い。14.4）。薬を選んでいない行は null。 */
function viewOfForm(l: LineForm): LineView | null {
  if (l.drug === null) return null
  const unit = l.drug.units.find((u) => u.code === l.unit)
  const unitLabel = unit?.label ?? l.unit
  const substance = unit?.substance ?? 'product'
  const doses = timingOrder.filter((t) => (l.timed[t] ?? '') !== '').map((t) => ({ timing: t, amount: l.timed[t] ?? '' }))
  const dose: Dose | null = l.timedMode ? (doses.length === 0 ? null : { mode: 'per_timing', unit: l.unit, substance, doses }) : l.amount === '' ? null : { mode: 'uniform', amount: l.amount, unit: l.unit, per: l.per, substance }
  return {
    code: l.drug.code,
    drug: l.drug.name,
    dose: doseText(dose, unitLabel),
    total: l.totalAmount === '' ? '' : `投与総量 ${totalText({ amount: l.totalAmount, unitLabel: l.totalUnits.find((u) => u.code === l.totalUnit)?.label ?? l.totalUnit })}`,
    usage: l.usage?.name ?? '',
    duration: l.days === '' ? '' : durationText(l.usage?.durationKind ?? 'days', l.days),
    note: l.note === '' ? '' : `補足：${l.note}`,
  }
}

function DraftCard({
  index,
  card: latest,
  now = '',
  usages,
  readOnly,
  canDiscard,
  blockers: latestBlockers,
  openedNote = null,
  heldNote = null,
  onChange,
  onSave,
  onSaveClick,
  onFinalize,
  onDiscard,
  onReload,
}: {
  index: number
  card: Card
  /** もう保存できない下書きに添える、今の処方がどの版かの文。 */
  now?: string
  usages: readonly Usage[]
  readOnly: boolean
  /** 破棄だけは、受付済み・予診済みに戻した受付でもできる（14.3。残った下書きを片付けるために診察を始めさせない）。 */
  canDiscard: boolean
  blockers: string[] | null
  /** 開いた知らせと、写した元がない注意（なければ null）。見出しのすぐ下に出す。 */
  openedNote?: ReactNode
  /** 確定の窓を開かずに終わった知らせ（なければ null）。［内容を確かめて確定する］の行のすぐ上に出す。 */
  heldNote?: ReactNode
  onChange: (f: (c: Card) => Card) => void
  /** 欄を離れたとき・行の操作の保存。 */
  onSave: () => void
  onSaveClick: () => void
  onFinalize: () => void
  onDiscard: () => void
  onReload: () => void
}) {
  /**
   * ボタンを押している間（押してから離すまで）は、押した時点の見え方のままにする。欄を離れた自動の保存がその間に済むと、
   * 上の文（半角に直した知らせ、量の誤りなど）が増減してボタンが動き、押しが失われる（PR #1571 の動作確認 M1）。操作は、いつも最新のカードに行う。
   */
  const [pressed, setPressed] = useState<{ readonly card: Card; readonly blockers: string[] | null } | null>(null)
  const { card, blockers } = pressed ?? { card: latest, blockers: latestBlockers }
  const holdWhilePressed = (e: PointerEvent<HTMLElement>) => {
    if (e.button === 0 && e.target instanceof Element && e.target.closest('button') !== null) setPressed({ card: latest, blockers: latestBlockers })
  }
  useLayoutEffect(() => {
    if (pressed === null) return
    // 離した直後の click が、押したボタンに届いてから戻す
    let timer = 0
    const release = () => {
      timer = window.setTimeout(() => setPressed(null), 0)
    }
    const ends = ['pointerup', 'pointercancel', 'blur'] as const
    for (const end of ends) window.addEventListener(end, release)
    return () => {
      window.clearTimeout(timer)
      for (const end of ends) window.removeEventListener(end, release)
    }
  }, [pressed])
  const key = cardKey(card)
  const dirty = key !== card.savedKey
  const review = card.reviewKey === key ? card.review : null
  const correction = card.versionNumber > 1
  const { base, closed } = card
  /** 保存の失敗。書いている所から見えるように、カードの下の端（カードの終わりが面の外なら面の下の端）に留める（14.10）。 */
  const unsaved = card.save.kind === 'failed' && !closed ? `${card.save.message}${dirty ? '。この画面の入力は、まだ保存されていません。' : ''}` : null
  const cardRef = useRef<HTMLElement>(null)
  const failedNow = unsaved !== null
  useLayoutEffect(() => {
    // 留めた知らせが、書いている欄を一瞬でも隠さない（知らせを描くのと同じ確定の中で、欄の scroll-margin のぶん面を送る）
    const active = document.activeElement
    if (failedNow && active !== null && cardRef.current?.contains(active) === true) active.scrollIntoView?.({ block: 'nearest' })
  }, [failedNow])
  /** 行を消した後のフォーカスの行き先（検査の面と同じ。lab-orders-ui.md 4.2）：次の行の［行を消す］、最後の行なら［薬を足す］、1行だけなら空になった薬の欄。 */
  const afterRemove = useRef<string | null>(null)
  useLayoutEffect(() => {
    const to = afterRemove.current
    if (to === null || pressed !== null) return
    afterRemove.current = null
    if (focusIsLost() && !dialogIsOpen()) cardRef.current?.querySelector<HTMLElement>(to)?.focus()
  })
  const removeLine = (i: number) => {
    const { key: k } = card.lines[i]
    const next = card.lines.at(i + 1)
    afterRemove.current = next !== undefined ? `[data-rx-remove="${next.key}"]` : card.lines.length === 1 ? '[role="combobox"]' : '[data-rx-add]'
    onChange((c) => ({ ...c, lines: c.lines.length === 1 ? [emptyLine()] : c.lines.filter((x) => x.key !== k) }))
  }
  const baseVersion = base?.versionNumber ?? card.versionNumber - 1
  const setLine = (k: string, f: (l: LineForm) => LineForm) => onChange((c) => ({ ...c, lines: c.lines.map((l) => (l.key === k ? f(l) : l)) }))
  const reasons =
    review === null
      ? null
      : review.flatMap((r) =>
          r.blocking.map((b) => {
            const l = card.lines[r.lineNo - 1]
            return `行${r.lineNo}：${blockingText(b, r.totalQuantityCause, l?.availability ?? null)}`
          }),
        )
  const shown = blockers !== null && blockers.length > 0 ? blockers : reasons
  /** 訂正の理由が足りない（保存を待たずに、入力から分かる）。 */
  const reasonProblem = !correction ? null : blankText(card.reason) ? '訂正の理由が空です' : card.reason.length > reasonMax ? `訂正の理由が${reasonMax}文字を超えています` : null
  /** 薬の欄に、候補から選んでいない文字が残っている行（保存を待たずに、入力から分かる）。未保存の変更があるときも確定へ進めない（#1475）。 */
  const unpicked = unpickedRows(card)
  const cannot = [...unpicked.map((n) => `行${n}：薬を候補から選んでいません`), ...(reasonProblem === null ? [] : [reasonProblem]), ...(shown === null ? (dirty ? ['保存すると出ます'] : []) : shown)]
  const diffs = correction && base !== null ? diffLines(base.lines.map(viewOfLine), card.lines.map(viewOfForm)) : []
  const diffAt = (i: number): string | null => {
    const d = diffs.find((x) => x.kind !== 'removed' && x.index === i)
    if (d?.kind === 'added') return '足した行'
    return d?.kind === 'changed' ? `変更あり　第${baseVersion}版：${changedParts(d.base, d.next).base}` : null
  }
  return (
    <article
      ref={cardRef}
      onPointerDown={holdWhilePressed}
      className={`${cardStyles.card} ${closed ? cardStyles.voided : cardStyles.correction}${failedNow ? ` ${cardStyles.hasUnsaved}` : ''}`}
      aria-label={closed ? `もう保存できない${correction ? '訂正の' : ''}下書き` : `処方${index}`}
      data-rx-card={closed ? undefined : card.prescriptionId}
      data-rx-closed={closed ? card.prescriptionId : undefined}
    >
      <h4 className={cardStyles.title} tabIndex={-1} data-rx-head={closed ? undefined : card.prescriptionId}>
        {!closed && `処方${index}`}
        <label>
          <span className="visually-hidden">院外・院内</span>
          <select value={card.dispensing} disabled={readOnly} onChange={(e) => { const { value } = e.target; onChange((c) => ({ ...c, dispensing: value })) }}>
            <option value="outside">院外処方</option>
            <option value="inside">院内処方</option>
          </select>
        </label>
        {closed ? (
          <StateLabel kind="superseded">{correction ? `もう保存できない訂正の下書き（第${card.versionNumber}版。元：第${baseVersion}版）` : 'もう保存できない下書き'}</StateLabel>
        ) : correction ? (
          <StateLabel kind="draft">{`訂正の下書き（第${card.versionNumber}版。元：第${baseVersion}版）`}</StateLabel>
        ) : (
          <StateLabel kind="draft">下書き</StateLabel>
        )}
        {card.lastDraftedAt !== null && <span className={draftStyles.meta}>{`（最後に保存 ${formatTime(card.lastDraftedAt)}）`}</span>}
        {!correction && !closed && card.copiedFrom !== null && (
          <>
            <span className={draftStyles.meta}>{copiedFromText(card.copiedFrom)}</span>
            <Button className={cardStyles.small} onClick={() => onChange((c) => ({ ...c, showSource: !c.showSource }))}>
              元を見る
            </Button>
          </>
        )}
      </h4>
      {openedNote}
      {correction && !closed && (
        <div className={cardStyles.ops}>
          <strong>今の処方は第{baseVersion}版のままです</strong>
          {base !== null && base.dispensing !== card.dispensing && <span>{`変更あり　第${baseVersion}版：${dispensingText(base.dispensing)}`}</span>}
          {base !== null && (
            <Button className={cardStyles.small} aria-expanded={card.showSource} onClick={() => onChange((c) => ({ ...c, showSource: !c.showSource }))}>
              {card.showSource ? '元の版を閉じる' : '元の版を見る'}
            </Button>
          )}
        </div>
      )}
      {correction && !closed && card.showSource && base !== null && (
        <div className={cardStyles.stage}>
          <p className={cardStyles.text}>
            {`元の版：${dispensingText(base.dispensing)}　第${base.versionNumber}版（確定：${whoWhen(base.finalizedBy, base.finalizedAt)}）。訂正を確定するまで、今の処方はこの版です。`}
          </p>
          <RxLines lines={base.lines} />
        </div>
      )}
      {!correction && !closed && card.showSource && card.copiedFrom !== null && (
        <div className={cardStyles.stage}>
          {card.copiedFrom.correctionInProgress !== null && (
            <p>
              <Mark kind="caution">訂正中</Mark>　訂正する前の内容です。
            </p>
          )}
          <p>{copySourceText(card.copiedFrom)}</p>
          <ul>{(card.copiedFrom.lines ?? []).map((l) => <li key={l.lineNo}><KeepPairs>{lineSummary(l)}</KeepPairs></li>)}</ul>
        </div>
      )}
      {card.block === 'mismatch' && <p>この処方は読むだけにしました（保存していません）。</p>}
      {card.block === 'conflict' && (
        <p>
          <Button className={cardStyles.small} onClick={onReload}>
            保存されている内容に切り替える
          </Button>
        </p>
      )}
      {(closed || card.block === 'discarded' || card.block === 'finalized' || card.block === 'rx-cancelled' || card.block === 'not-author') && (
        <div className={cardStyles.ops}>
          {now !== '' && <strong>{now}</strong>}
          <span>この{correction ? '訂正の' : ''}下書きは、もう保存・確定できません。書いた内容は、閉じるまで読めます。</span>
          <Button className={cardStyles.small} onClick={onReload}>
            書いた内容を閉じて読み直す
          </Button>
        </div>
      )}
      {correction && (
        <div className={cardStyles.reason}>
          <TextArea
            label={`訂正の理由（1〜${reasonMax}文字）`}
            fill
            rows={2}
            value={card.reason}
            error={card.reasonError}
            readOnly={readOnly}
            onChange={(e) => { const { value } = e.target; onChange((c) => ({ ...c, reason: value, reasonError: null })) }}
            onBlur={onSave}
          />
        </div>
      )}
      <table className={draftStyles.table} role="table">
        <thead role="rowgroup">
          <tr role="row">
            {['行', '薬', '量', '用法', '日数'].map((name) => (
              <th key={name} scope="col" role="columnheader">
                {name}
              </th>
            ))}
          </tr>
        </thead>
        <tbody role="rowgroup">
          {card.lines.map((l, i) => (
            <Fragment key={l.key}>
              <LineEditor
                lineNo={i + 1}
                line={l}
                usages={usages}
                readOnly={readOnly}
                errors={card.errors.filter((e) => e.lineNo === i + 1)}
                review={review?.find((r) => r.lineNo === i + 1) ?? null}
                onChange={(f) => setLine(l.key, f)}
                onRemove={() => removeLine(i)}
                onBlur={onSave}
              />
              {diffAt(i) !== null && (
                <tr role="row" className={draftStyles.sub}>
                  <td role="cell" colSpan={5} className={draftStyles.diff}>
                    <strong>
                      <KeepPairs>{diffAt(i) ?? ''}</KeepPairs>
                    </strong>
                  </td>
                </tr>
              )}
            </Fragment>
          ))}
        </tbody>
      </table>
      {diffs.map((d, i) => d.kind === 'removed' && <p key={i} className={cardStyles.text}><KeepPairs>{`消した行：${fullText(d.base)}`}</KeepPairs></p>)}
      {card.normalizedNote !== null && <p className={textStyles.hint}>{card.normalizedNote}</p>}
      {!correction && !closed && (
        <p>
          <Button className={cardStyles.small} data-rx-add="" disabled={readOnly || card.lines.length >= 50} onClick={() => onChange((c) => ({ ...c, lines: [...c.lines, emptyLine()] }))}>
            薬を足す
          </Button>
        </p>
      )}
      {!correction && !closed && <p>確定できない理由：{cannot.length === 0 ? 'なし' : cannot.join('／')}</p>}
      {!correction && heldNote}
      {!closed && (
        <div className={actionStyles.actions}>
          {correction && (
            <Button className={cardStyles.small} data-rx-add="" disabled={readOnly || card.lines.length >= 50} onClick={() => onChange((c) => ({ ...c, lines: [...c.lines, emptyLine()] }))}>
              薬を足す
            </Button>
          )}
          <Button className={cardStyles.small} disabled={readOnly || !dirty} onClick={onSaveClick}>
            下書きを保存する
          </Button>
          <span role="status" className={`save-state ${actionStyles.state}${unpicked.length > 0 ? ` ${actionStyles.long}` : ''}`}>
            {card.save.kind === 'saving' && '保存しています…'}
            {card.save.kind !== 'saving' && card.save.kind !== 'failed' && dirty && '保存していない変更があります'}
            {card.save.kind === 'saved' && !dirty && `保存しました（${formatTime(card.save.at)}）`}
            {/* 見える文はカードの下の端に留めた1か所だけ。読み上げはここで行う */}
            {unsaved !== null && <span className="visually-hidden">{unsaved}</span>}
            {unpicked.length > 0 && <span>{`${unpicked.map((n) => `行${n}`).join('・')}の薬の欄の文字は保存していません`}</span>}
          </span>
          <span className={actionStyles.ends}>
            <Button className={cardStyles.small} disabled={!canDiscard} onClick={onDiscard}>
              {correction ? '訂正の下書きを破棄する' : '下書きを破棄する'}
            </Button>
            {!correction && (
              <Button variant="heavy" className={cardStyles.small} disabled={readOnly || unpicked.length > 0 || (!dirty && shown !== null && shown.length > 0)} onClick={onFinalize}>
                内容を確かめて確定する
              </Button>
            )}
          </span>
        </div>
      )}
      {correction && heldNote}
      {correction && !closed && (
        <div className={cardStyles.ops}>
          <p className={cardStyles.text}>確定できない理由：{cannot.length === 0 ? 'なし' : cannot.join('／')}</p>
          <Button variant="heavy" className={cardStyles.end} disabled={readOnly || unpicked.length > 0 || reasonProblem !== null || (!dirty && shown !== null && shown.length > 0)} onClick={onFinalize}>
            内容を確かめて訂正を確定する
          </Button>
        </div>
      )}
      {unsaved !== null && (
        <p className={cardStyles.unsaved} tabIndex={-1} data-rx-unsaved={card.prescriptionId}>
          {unsaved}
        </p>
      )}
    </article>
  )
}

/** 文字の幅の目安（半角を1、全角を2と数える）。 */
const halfWidths = (text: string): number => Array.from(text).reduce((n, c) => n + (c >= ' ' && c <= '~' ? 1 : 2), 0)
/** 量の欄の幅に使う、入れた文字の数（DraftCard.module.css の .quantity。末尾の桁を切らない。HZ-114）。 */
const quantityWidth = (value: string) => ({ '--rx-chars': halfWidths(value) }) as CSSProperties
/** 用法の名前がこれより長ければ、次の段へ送って広げる（「1日2回 朝夕食後」までは、いつもの欄に入る）。 */
const usageUsual = 15

function LineEditor({
  lineNo,
  line,
  usages,
  readOnly,
  errors,
  review,
  onChange,
  onRemove,
  onBlur,
}: {
  lineNo: number
  line: LineForm
  usages: readonly Usage[]
  readOnly: boolean
  errors: readonly LineError[]
  review: ReviewLine | null
  onChange: (f: (l: LineForm) => LineForm) => void
  onRemove: () => void
  onBlur: () => void
}) {
  /** 候補から選んでいない間は、量と単位を読むだけにする（打った薬のつもりの量が、元の薬に付かないように。#1475）。用法・日数・補足は書ける。 */
  const doseReadOnly = readOnly || unpickedLine(line)
  const unit = line.drug?.units.find((u) => u.code === line.unit)
  /** 量の単位で入れられる小数の桁（分からなければ null）。 */
  const decimals = unit === undefined || unit.decimals < 0 ? null : unit.decimals === 0 ? '整数で' : `小数は${unit.decimals}桁まで`
  /** 保存した内容の量が出ている間（そのまま保存できている）は、桁の案内を出さない（下の段を1段に収める。V-03）。書き直すとまた出る。 */
  const showDecimals = decimals !== null && review === null
  const hintId = useId()
  const totalUnit = line.totalUnits.find((u) => u.code === line.totalUnit)
  const errorFor = (prefix: string) => errors.filter((e) => e.field === prefix || e.field.startsWith(`${prefix}.`) || (prefix === 'dose' && e.field.startsWith('doses[')))
  const doseErrors = errorFor('dose')
  const usageTimings = line.usage?.timings ?? []
  const dropped = line.timedMode ? timingOrder.filter((t) => (line.timed[t] ?? '') !== '' && !usageTimings.includes(t)) : []
  return (
    <>
      <tr role="row" className={draftStyles.main}>
        <td role="cell" className={draftStyles.number}>
          {lineNo}
        </td>
        <td role="cell" className={draftStyles.drug} data-label="薬">
          <DrugPicker
            value={line.drug}
            typed={line.typed}
            readOnly={readOnly}
            onType={(typed) => onChange((l) => ({ ...l, typed }))}
            onPick={(d) =>
              onChange((l) => ({
                ...l,
                drug: { releaseId: d.releaseId, code: d.code, name: d.name, units: d.units },
                typed: null,
                unit: d.units.find((u) => u.code === d.productUnit)?.code ?? d.units[0]?.code ?? '',
                per: 'once',
                amount: '',
                timed: {},
                availability: null,
                // 薬を選び直したら投与総量も入れ直す（単位は薬ごと）
                totalRequired: d.totalRequired,
                totalUnits: d.totalUnits,
                totalAmount: '',
                totalNote: undefined,
                totalUnit: d.totalUnits[0]?.code ?? '',
              }))
            }
          />
        </td>
        <td role="cell" className={draftStyles.dose} data-label="量">
          {line.timedMode ? (
            <span className={draftStyles.amount}>
              <span>時点ごと（1回量・{unit !== undefined ? substanceLabels[unit.substance] : '—'}）</span>
              {usageTimings.length === 0 && <span>先に用法を選んでください（時点は用法で決まります）</span>}
              {usageTimings.map((t) => (
                <label key={t} className={draftStyles.timing}>
                  {timingLabels[t]}
                  <input
                    aria-label={`${timingLabels[t]}の量`}
                    inputMode="decimal"
                    size={6}
                    className={draftStyles.quantity}
                    style={quantityWidth(line.timed[t] ?? '')}
                    value={line.timed[t] ?? ''}
                    readOnly={doseReadOnly}
                    onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, timed: { ...l.timed, [t]: value } })) }}
                    onBlur={onBlur}
                  />
                </label>
              ))}
            </span>
          ) : (
            <span className={draftStyles.amount}>
              <select aria-label="量の基準" value={line.per} disabled={doseReadOnly} onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, per: value === 'daily' ? 'daily' : 'once' })) }}>
                <option value="once">1回量</option>
                <option value="daily">1日量</option>
              </select>
              <input
                aria-label="量"
                aria-describedby={showDecimals ? hintId : undefined}
                inputMode="decimal"
                size={8}
                className={draftStyles.quantity}
                style={quantityWidth(line.amount)}
                value={line.amount}
                readOnly={doseReadOnly}
                onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, amount: value })) }}
                onBlur={onBlur}
              />
            </span>
          )}
          <select className={draftStyles.unit} aria-label="単位" value={line.unit} disabled={doseReadOnly || line.drug === null} onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, unit: value })) }}>
            {(line.drug?.units ?? []).map((u) => (
              <option key={u.code} value={u.code}>
                {u.label}（{substanceLabels[u.substance]}）
              </option>
            ))}
          </select>
        </td>
        <td role="cell" className={halfWidths(line.usage?.name ?? '') > usageUsual ? `${draftStyles.usage} ${draftStyles.usageLong}` : draftStyles.usage} data-label="用法">
          <select
            aria-label="用法"
            value={line.usage?.code ?? ''}
            disabled={readOnly}
            onChange={(e) => {
              const u = usages.find((x) => x.code === e.target.value)
              onChange((l) => ({ ...l, usage: u === undefined ? null : { releaseId: u.releaseId, code: u.code, name: u.name, timings: u.timings, durationKind: u.durationKind } }))
            }}
            onBlur={onBlur}
          >
            <option value="">（選ぶ）</option>
            {line.usage !== null && !usages.some((u) => u.code === line.usage?.code && u.releaseId === line.usage.releaseId) && <option value={line.usage.code}>{line.usage.name}</option>}
            {usages.map((u) => (
              <option key={u.code} value={u.code}>
                {u.name}
              </option>
            ))}
          </select>
        </td>
        <td role="cell" className={draftStyles.days} data-label="日数">
          <input aria-label="日数" inputMode="numeric" size={4} value={line.days} readOnly={readOnly} onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, days: value })) }} onBlur={onBlur} />
          {line.usage?.durationKind === 'times' ? '回分' : '日分'}
        </td>
      </tr>
      <tr role="row" className={draftStyles.sub}>
        <td role="cell" colSpan={5} className={draftStyles.rest}>
          {(line.totalRequired || line.totalAmount !== '') && (
            <span className={draftStyles.total}>
              <label>
                投与総量（製剤量）
                <input
                  aria-label="投与総量（製剤量）"
                  inputMode="decimal"
                  size={6}
                  className={draftStyles.quantity}
                  style={quantityWidth(line.totalAmount)}
                  value={line.totalAmount}
                  readOnly={doseReadOnly}
                  onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, totalAmount: value, totalNote: undefined })) }}
                  onBlur={onBlur}
                />
              </label>
              <select aria-label="投与総量の単位" value={line.totalUnit} disabled={doseReadOnly || line.totalUnits.length === 0} onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, totalUnit: value })) }}>
                {line.totalUnits.length === 0 && <option value="">（単位がありません）</option>}
                {line.totalUnits.map((u) => (
                  <option key={u.code} value={u.code}>
                    {u.label}
                  </option>
                ))}
              </select>
              {totalUnit !== undefined && totalUnit.decimals >= 0 && <span className={draftStyles.hint}>{totalUnit.decimals === 0 ? '整数で' : `小数は${totalUnit.decimals}桁まで`}</span>}
              {line.totalNote !== undefined && (
                <span role="status" className={draftStyles.hint}>
                  {line.totalNote}
                </span>
              )}
            </span>
          )}
          <label className={line.note.length > 5 ? `${draftStyles.note} ${draftStyles.noteLong}` : draftStyles.note}>
            補足
            <input value={line.note} maxLength={200} readOnly={readOnly} onChange={(e) => { const { value } = e.target; onChange((l) => ({ ...l, note: value })) }} onBlur={onBlur} />
          </label>
          {/* 保存の前後で文の長さが変わっても、ほかの欄・ボタンが動かないよう、1日量と桁の案内は同じ場所に出す */}
          <span className={draftStyles.daily}>
            {review === null ? (
              line.drug !== null && <span>1日量：保存すると出ます</span>
            ) : (
              <span>
                <KeepPairs>
                  {review.daily.kind !== 'none' && review.daily.kind === 'value' && review.daily.entered
                    ? `1回量 ${quantityText(review.once)}（保存した内容から）`
                    : `1日量 ${quantityText(review.daily)}（保存した内容から）`}
                </KeepPairs>
              </span>
            )}
            {showDecimals && (
              <span id={hintId} className={draftStyles.hint}>
                {decimals}
              </span>
            )}
          </span>
          {review?.noteHasQuantity === true && <span className={draftStyles.hint}>補足に量が書かれています（確定の前に確かめます）</span>}
          {line.availability !== null && line.availability !== 'ok' && <strong className="rx-mark">{availabilityLabels[line.availability]}</strong>}
          {dropped.map((t) => (
            <span key={t} className={draftStyles.hint}>
              {timingLabels[t]}の {line.timed[t]} は、選んだ用法にない時点のため送りません
            </span>
          ))}
          {[...doseErrors, ...errors.filter((e) => !doseErrors.includes(e))].map((e, i) => (
            <span key={i} className={textStyles.error} data-rx-error="" role="alert" tabIndex={-1}>
              {lineErrorText(e.code, e.allowedDecimals)}
            </span>
          ))}
          <span className={draftStyles.lineActions}>
            <label>
              <input type="checkbox" checked={line.timedMode} disabled={doseReadOnly || line.drug === null} onChange={(e) => { const { checked } = e.target; onChange((l) => ({ ...l, timedMode: checked })) }} />
              時点ごとに量を変える
            </label>
            <Button
              variant="quiet"
              data-rx-remove={line.key}
              disabled={readOnly}
              onClick={(e) => {
                // 次の行がこの行の場所へ上がってくる。続けての押し（マウスは同じ所、キーボードはフォーカスの移った先）で、その行まで消さない
                if (e.detail === 0) holdRepressKey()
                else holdRepress(e)
                onRemove()
              }}
            >
              行を消す
            </Button>
          </span>
        </td>
      </tr>
    </>
  )
}

/** 薬の検索の答え。q は探した文字（今の欄の文字と違えば出さない）。items が null なら探せなかった。 */
type DrugSearch = { readonly q: string; readonly items: readonly Drug[] | null }

/**
 * 薬を探す入力つきの一覧（4.2節）。2文字以上で探す。日本語の変換の Enter では選ばない。
 * 打った文字（typed）は行が持つ：候補から選んでいない文字が残る間、行の量と確定へ進む操作を止めるため（#1475）。
 */
function DrugPicker({ value, typed, readOnly, onType, onPick }: { value: LineForm['drug']; typed: string | null; readOnly: boolean; onType: (typed: string | null) => void; onPick: (d: Drug) => void }) {
  const [found, setFound] = useState<DrugSearch | null>(null)
  const [active, setActive] = useState(0)
  const seq = useRef(0)
  const inputRef = useRef<HTMLInputElement>(null)
  const listId = useId()
  const noticeId = useId()
  const text = typed ?? value?.name ?? ''
  const q = typed === null ? '' : typed.trim()
  useEffect(() => {
    // 前の文字の検索の答えは、欄の文字が替わった時点で使わない
    const mine = ++seq.current
    if (q.length < 2) return
    const answer = (items: readonly Drug[] | null) => {
      if (mine !== seq.current) return
      setFound({ q, items })
      setActive(0)
    }
    const timer = window.setTimeout(() => {
      void searchDrugs(q)
        .then((r) => answer(r.ok ? r.value : null))
        .catch(() => answer(null))
    }, 200)
    return () => window.clearTimeout(timer)
  }, [q])
  // 今の文字で探した候補だけを出し、選べる（打ち直した直後・応答を待つ間に、前の文字の候補を Enter で選ばない。#1475）
  const shown = q.length >= 2 && found !== null && found.q === q ? found : null
  const options = shown?.items ?? []
  const unpicked = isUnpicked(typed, value?.name ?? '')
  useShowPick(inputRef, shown, active, unpicked)
  const pick = (d: Drug) => {
    // 候補を出したまま読むだけになった（確定へ進む準備を待つ間など）。候補は消さず（下の操作の位置を動かさない）、選べなくする（#1460）
    if (readOnly) return
    onPick(d)
    setFound(null)
  }
  /** 打った文字を捨てて、選んでいる薬（なければ空）に戻す。続けて打てるよう、フォーカスは薬の欄に置く。 */
  const restore = () => {
    if (readOnly) return
    onType(null)
    setFound(null)
    inputRef.current?.focus()
  }
  return (
    <span className={draftStyles.picker}>
      <input
        ref={inputRef}
        className={styles.pickField}
        role="combobox"
        aria-label="薬"
        aria-expanded={shown !== null}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-describedby={unpicked ? noticeId : undefined}
        value={text}
        readOnly={readOnly}
        onChange={(e) => onType(e.target.value)}
        onKeyDown={(e) => {
          if (e.nativeEvent.isComposing) return
          if (e.key === 'Escape' && typed !== null) {
            e.stopPropagation()
            restore()
            return
          }
          if (options.length === 0) return
          if (e.key === 'ArrowDown') {
            e.preventDefault()
            setActive((a) => Math.min(a + 1, options.length - 1))
          } else if (e.key === 'ArrowUp') {
            e.preventDefault()
            setActive((a) => Math.max(a - 1, 0))
          } else if (e.key === 'Enter') {
            e.preventDefault()
            pick(options[active])
          }
        }}
      />
      {shown !== null && (
        <PickOptions id={listId}>
          {shown.items === null ? <li>薬を探せませんでした。もう一度打ち直してください</li> : options.length === 0 && <li>該当する薬はありません</li>}
          {options.map((d, i) => (
            <li key={`${d.releaseId}:${d.code}`} role="option" aria-selected={i === active} aria-disabled={readOnly || undefined} onMouseDown={(e) => e.preventDefault()} onClick={() => pick(d)}>
              {d.name}　{d.strength !== null && `${d.strength.amount}${d.strength.unit}／`}
              {d.units.find((u) => u.code === d.productUnit)?.label ?? d.productUnit}　{d.route === 'oral' ? '内服' : d.route === 'injection' ? '注射' : '外用'}　{d.code}
            </li>
          ))}
        </PickOptions>
      )}
      {unpicked && (
        <UnpickedNotice
          id={noticeId}
          text={
            value === null
              ? '候補から選んでいません。この行の薬はまだ空です。'
              : `${q === '' ? '薬の欄が空です。' : '候補から選んでいません。'}今の薬は「${value.name}」のままです。`
          }
          action={value === null ? '打った文字を消す' : '元の薬に戻す'}
          disabled={readOnly}
          onAction={restore}
        />
      )}
    </span>
  )
}
