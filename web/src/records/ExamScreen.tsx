// 画面X：診察画面（SOAP の下書き・確定）と、画面X2：確定の確かめ（docs/specs/visit-flow.md 14.6・14.7節）。
// この画面は、開いた受付の encounterId と、その受付の患者（帯2と同じ患者）だけを要求に入れる（REQ-301 の1、NFR-027 の3）。
// 受付の患者と帯2の患者が違えば、何も出さない（別の患者の記録を書かせない）。別の患者を開いたら、この画面は閉じる（Workspace が閉じる）。
// 下書きはサーバーに保存し、画面の状態に頼らない（REQ-303 の2・5）。入力が止まって3秒・欄を離れたとき・画面を離れるときに保存する。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
// 配置は器（docs/specs/experience-design.md 5.2。#666）：見出しの行 ／ 参照｜記録｜指示 の面 ／ 確定の帯。面の中身の並びは段2で整える。
import { useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type RefObject, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type AccessReason, type ApiResult, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, DateTimeField, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDate, formatDateOf, formatDateTime, fromClinicInputValue, holdRepress, holdRepressKey, joinClinicInput, Mark, Notice, PatientNumber, splitClinicInput, StateLabel, Tabs, toClinicInputValue, ZeroLook, type TabItem } from '../ui'
import { dialogIsOpen, notProceeded, useWindowGate } from '../shell/leaving'
import type { MergeWatch } from '../shell/mergeLoss'
import type { BackgroundInput } from '../shell/unsaved'
import { TemplateDialog } from './TemplateDialog'
import { sectionLetters } from './templateText'
import styles from './ExamScreen.module.css'
import parts from './recordParts.module.css'
import { DiseasePanel, type DiseaseDirty, type DiseaseSummary } from '../diseases/DiseasePanel'
import { leftRxAsk, leftRxUnread } from '../prescriptions/correctionText'
import { PrescriptionPanel, type CreateDoubt, type PrescriptionSummary, type RxCounts, type RxFocusRequest } from '../prescriptions/PrescriptionPanel'
import { ReasonDeclinedError, useWithReason } from '../prescriptions/slipFlow'
import { LabOrderPanel, type LabSummary } from '../labOrders/LabOrderPanel'
import { NutritionReferenceTab, type NutritionPick } from '../nutritionRecords/NutritionReferenceTab'
import { NutritionRequestPanel, type NutritionSummary, type NutritionUnsaved } from '../nutritionRequests/NutritionRequestPanel'
import { timingLabels as labTimingLabels } from '../labOrders/format'
import { NextVisitGuidePanel, type GuideDirty } from '../nextVisit/NextVisitGuidePanel'
import { loadingSummary as guideLoading, type GuidePaneSummary } from '../nextVisit/format'
import type { ExamVisit } from '../labFollowUps/visit'
import { LabResultsExam } from '../labResults/LabResultsExam'
import type { FollowUpUse } from '../labResults/useReportWindows'
import { fetchEncounter, isBeforeExamination, type EncounterDetail } from '../reception/api'
import { PreinterviewPanel } from './PreinterviewPanel'
import { EarlierToday, LastVisit, LaterVisitsNotice, PastVisits, type PreviousUse } from './PreviousVisits'
import { usePreviousVisits, useShiftGuard } from './usePreviousVisits'
import type { Target as QuestionnaireTarget } from '../questionnaires/api'
import { DeclaredAllergy, QuestionnaireSummary } from '../questionnaires/QuestionnaireExam'
import { navText } from '../questionnaires/text'
import { useQuestionnaireRead } from '../questionnaires/useQuestionnaireRead'
import { allergyMarkClass, type AllergyLook } from '../patients/background/allergyMark'
import { formatTime, visitKindLabels } from '../reception/format'
import { todayIso } from '../billing/receiptFormat'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { RevertDialog } from '../reception/RevertDialog'
import { openWorkSummary, revertDoneText } from '../reception/revertText'
import { useHasPermission } from '../auth/permissions'
import {
  allBlank,
  createRecord,
  discardDraft,
  existingRecordId,
  fetchRecords,
  fieldMaxLength,
  finalizeRecord,
  liveAddendaOf,
  saveDraft,
  soapFields,
  soapLabels,
  soapText,
  startCorrection,
  startExamination,
  summaryOfQuotations,
  voidRecord,
  type EncounterRecords,
  type FinalizedVersion,
  type MyDraft,
  type RewriteOf,
  type Saved,
  type Soap,
  type SoapField,
} from './api'
import { ReasonDialogFrame, ReasonField, RewritePanel, VersionsPanel, VoidedContent } from './CorrectionParts'
import { SoapView } from './SoapView'
import { AddendaSection } from './AddendaParts'
import { choosingText, mergeFields, noPicks, takenText, unchosenInputs, unpickedText, viewOf, withoutMark, type Choosing, type FieldInput, type MergeView, type Picks, type Stopped } from './draftMerge'
import { DraftMergeChooser, TakenMark } from './DraftMergeChooser'
import { keptCautions } from './keptCautions'
import { KeptInputs, type KeptInput } from './KeptInputs'
import { usePressGuard } from './pressGuard'
import { useHeldWhileIn } from './useHeldWhileIn'
import { useTypingSettled } from './useTypingSettled'
import { useAddendaDirty, type AddendaChanged } from './addendaDirty'
import {
  examLeftHeads,
  howPrescriptionUnknown,
  howUnknown,
  isUnknownLeft,
  notMovedForFinalize,
  notMovedForRecord,
  notMovedToDocument,
  notReverted,
  notRevertedForBoth,
  notRevertedForFinalize,
  notRevertedForRecord,
  notRevertedForUnsaved,
  withoutPrescriptionUnknown,
  withoutRecordUnknown,
  withoutSaveFailure,
  withoutUnsavedInput,
  withSaveFailure,
  type AfterSaveUnknown,
  type ExamLeft,
  type RecordNow,
  type SaveUnknown,
} from './leaveExam'
import { RxNow } from './RxNow'
import lineStyles from './confirmLines.module.css'
import { draftKey, liveAddendaBadge, liveAddendaText, liveAddendumWho } from './addendumFormat'
import { revealBelowHeader } from './reveal'
import { CarePlanReviewLine, DocumentsPane } from '../documents/DocumentsPane'
import { documentsAfterFinalize, documentsBarText, documentsTabText, useExamDocuments, type DocumentsUse } from '../documents/examDocuments'
import { EXAM_UNSAVED } from '../documents/text'
import { blankReason, correctionReasonCaution } from './correctionFormat'
import { ObjectiveBox } from './ObjectiveBox'
import { QuoteContext, useQuotationCandidates, type QuoteContextValue } from './quotationContext'
import {
  CandidatesNotice,
  DraftQuotationItem,
  EarlierTodayPreinterviews,
  FinalizedQuotations,
  OpenSource,
  PendingQuotationItem,
  PreviousPreinterview,
  QuotationBox,
  QuotationItem,
  StateCounts,
} from './QuotationParts'
import {
  applyChangedStates,
  countStates,
  groupQuotations,
  hasPending,
  maxQuotations,
  noPending,
  quotationRefusal,
  mergeQuotes,
  refusedText,
  sourcesToSend,
  valueText,
  type PendingQuotes,
  type QuotationGroup,
  type QuotedValue,
  type Quotation,
  type QuoteAdd,
  type RefusedQuote,
  type SourceRef,
} from './quotations'
import quoteStyles from './quotations.module.css'
import { chooseDraft, draftName, emptyMemo, goneText, markOf, pickedGone, ReopenPlaceContext, reopenText, type DraftMemo, type DraftMemory, type ReopenPlace } from './draftMark'

type Props = {
  encounterId: string
  /** 帯2で開いている患者（この画面の要求の patientId はこの患者）。 */
  patient: PatientDetail
  onBack: () => void
  /** 保存していない入力があるか（Workspace が画面を離れる前の確かめに使う）。 */
  onDirtyChange: (dirty: boolean) => void
  /** 追記の下書きの書きかけの鍵が変わった（追記は自動では保存しない。離れる前の確かめの文を、終わった保存に合わせるため）。 */
  onAddendaChange?: AddendaChanged
  /** 画面を離れる前に呼ぶ保存（保存できた・保存するものがなければ true）。 */
  registerFlush: (flush: (() => Promise<ExamFlushResult>) | null) => void
  /** 節K2（既往歴・他院の処方薬。docs/specs/patient-background.md 13.5節）。参照の面の［病名・既往歴］のタブに置く（#666。experience-design.md 5.2）。 */
  background?: ReactNode
  /** 節K2 に、記録していない入力があるか。診察画面の下書きの保存では残せない（#1386）。 */
  backgroundInput?: BackgroundInput
  /** 参照の面の［検査結果］のタブ（LX。lab-results-review.md 13.3）を出すか（7.1 を読む権限 record.history.read.view）と、［確認済みにする］を出すか（lab_result.confirm。医師だけ）。表示の補助で、許可はサーバー。 */
  labResults?: { canConfirm: boolean; /** 結果への対応（報告の「対応」の欄・確認の続き・受診時に説明の件数。lab-result-followups.md 13.7）を使う職種に渡す。 */ followUps?: FollowUpUse; /** タブの件数を読み直した（左の列の未確認の結果の件数も読み直す。13.5 の「確認の後」）。 */ onPendingChanged?: () => void }
  /** 処方の面（docs/specs/prescriptions-ui.md 2.1節）を出すか（処方を読む権限 order.confirm.view。医師だけ）。表示の補助で、許可はサーバー。 */
  canPrescribe?: boolean
  /** 確定した院外処方の［処方箋を印刷する］：この受付の処方箋の画面を開く（処方箋を見る権限があるときだけ渡す。prescription-slips.md 17.1 の2）。 */
  onOpenSlips?: (prescriptionId: string) => void
  /** 帯2と同じアレルギーの文（処方の確定の確かめに出す。prescriptions-ui.md 5節）。 */
  allergyText?: string
  /** 帯2のアレルギーの印の状態（処方の面の先頭の文を、帯2と同じ形で出す。visual-design.md 5.4節、HZ-408）。 */
  allergyLook?: AllergyLook
  /** 帯2のアレルギーを読み直す（処方のタブに移ったとき・確定の確かめを開いたとき。R2）。 */
  onRereadAllergy?: () => void
  /** この患者を開いたときに選んだ理由（版の一覧にそのまま付ける。record-corrections.md 16.8）。 */
  accessReason?: string | null
  /** 開く理由を選ばせる窓（枠が持つ）。開いた後に今日の受付が取消された・日付が変わったなどで、サーバーが理由を求めたときに使う（prescriptions-ui.md 14.15）。 */
  askReason?: () => Promise<AccessReason | null>
  /** 処方の訂正の下書きを作った・確定した・破棄した（左の列の件数を読み直す。prescriptions-ui.md 14.9）。 */
  onCorrectionsChanged?: () => void
  /** 処方の訂正の下書きの一覧から開いたときの、最初に出す下書きの処方。受け取ったら onCorrectionOpened を呼ぶ（戻ってきたときにもう一度当てない）。 */
  openCorrectionOf?: string | null
  onCorrectionOpened?: () => void
  /** 予診の面を出すか（preinterview.record.view か height_weight.view。#531）。 */
  canReadPreinterview?: boolean
  /**
   * 状態を戻した後に、診察画面を開き直す（記録・指示の面を空にしてから読む。reception-list-remaining.md 14.8、UI-6-1）。
   * notice は開き直した画面の上に出す完了の知らせ。省くと［状態を戻す］を出さない。
   */
  onReopen?: (notice: string) => void
  /** 問診（患者の申告。questionnaire-intake.md 17.8・17.9）を出すか（読む権限 questionnaire.import.view）。onOpen は画面Q へ移る、onStatus は左の列に出す確認の状態。 */
  questionnaire?: { onOpen: () => void; onStatus: (text: string | null) => void }
  /** 引用した検査結果の報告を、検査結果の画面（LR）で開く（record-quotations.md 14.7）。 */
  onOpenLabReport?: (reportId: string) => void
  /** 文書（療養計画書など。docs/specs/documents.md 20.3・26節）を出すか（書く権限 document.write.view。医師だけ）。 */
  documents?: DocumentsUse
  /** 開き直した画面に出す完了の知らせ（onReopen で渡したもの）。 */
  reopenNotice?: string | null
  /** 最後に出していた下書きの印（枠が、患者を開いた回と受付に結び付けて持つ。unfinalized-records.md 12.6）。省くと、この画面の間だけ覚える。 */
  draftMemory?: DraftMemory
  /** ［記録の下書き］の一覧から開いた、前の日の受付か（開き直しを頼む文の行き先を、受付一覧にしない。12.6）。 */
  openedFromDrafts?: boolean
  /** 見出しの行の戻るボタンの名前（［記録の下書き］の一覧から開いたときだけ替わる）。 */
  backLabel?: string
  /** 記録・追記の下書きを作った・確定した・破棄した（左の列の件数を読み直す）。 */
  onDraftsChanged?: () => void
  /** 画面のロックで消えるもの（まだ選んでいない欄・選ばなかった文）があるか。ロックを解いた後に枠が知らせる（#1598。visit-flow.md 14.6.1 の5）。 */
  mergeWatch?: MergeWatch
}

const emptySoap: Soap = { subjective: '', objective: '', assessment: '', plan: '' }

/** 自動の保存までの待ち（最後の入力から。14.6節）。 */
const autosaveDelayMs = 3000

/** 書けない理由（4欄を読むだけにする）。 */
type Block =
  | { kind: 'mismatch' }
  | { kind: 'not-author' }
  | { kind: 'cancelled' }
  /** 別の画面の保存と重なり、両方で変わった欄を選ぶのを待っている（#1598。visit-flow.md 14.6.1 の3）。 */
  | ({ kind: 'conflict' } & Choosing)
  | { kind: 'unknown-finalize' }

/**
 * 開いている下書き（まだ記録がなければ recordId が null）。版の番号・試みの番号は、破棄の本文にこのカードの値をそのまま送る（RC-2）。
 * 版2以降は訂正の下書きで、理由（savedReason）も下書きの一部として保存する（record-corrections.md 6.2）。
 */
type Draft = {
  recordId: string | null
  revision: number
  saved: Soap
  clinicalAt: string
  lastDraftedAt: string | null
  outside: boolean
  versionNumber: number
  attemptNumber: number
  savedReason: string
  rewriteOf: RewriteOf | null
  /** O欄に引用した値（サーバーの写し）。 */
  quotations: readonly Quotation[]
  /** この画面で先に見ていた下書きが片付き、代わりに開いた、別の画面の下書き。医師が自分で選んで開いたものではないので、破棄の窓にそう書く（#1201、HZ-187）。 */
  other: boolean
  /** この画面で開いた回の印。保存しても、画面の文を新しい記録に保存し直しても変わらず、開き直す・別の下書きに替わると変わる（#1173）。 */
  opened: symbol
}

function draftOf(mine: MyDraft, other = false): Draft {
  return {
    recordId: mine.recordId,
    revision: mine.revision,
    saved: mine,
    clinicalAt: mine.clinicalAt,
    lastDraftedAt: mine.lastDraftedAt,
    outside: mine.clinicalAtOutsideServiceDate,
    versionNumber: mine.versionNumber,
    attemptNumber: mine.attemptNumber,
    savedReason: mine.correctionReason ?? '',
    rewriteOf: mine.rewriteOf,
    quotations: mine.quotations,
    other,
    opened: Symbol('draft'),
  }
}

/** まだ記録のない、空の下書き（最初の保存で記録を作る）。 */
function blankDraft(clinicalAt: string): Draft {
  return { recordId: null, revision: 0, saved: emptySoap, clinicalAt, lastDraftedAt: null, outside: false, versionNumber: 1, attemptNumber: 1, savedReason: '', rewriteOf: null, quotations: [], other: false, opened: Symbol('draft') }
}

/** 同じ下書き（同じ記録・版・試み）か。 */
function sameDraft(a: { recordId: string | null; versionNumber: number; attemptNumber: number }, b: { recordId: string | null; versionNumber: number; attemptNumber: number }): boolean {
  return a.recordId === b.recordId && a.versionNumber === b.versionNumber && a.attemptNumber === b.attemptNumber
}

/** 欄が別の下書きに替わったことの知らせ（seenVersion：見ていた下書きの版。同じ版の訂正の作り直しは、「別の」と書かないと同じものに見える。#1201）。 */
function nowOpenText(next: { versionNumber: number }, seenVersion: number | undefined): string {
  const name = next.versionNumber === 1 ? '別の下書き' : `${next.versionNumber === seenVersion ? '別の' : ''}訂正の下書き（第${next.versionNumber}版）`
  return `今は${name}を開いています。内容を確かめてください。`
}

/** 読み直した受付の記録から、画面で見ていた下書きがどうなったかを決める。 */
function fateOf(all: EncounterRecords, seen: Draft): '確定' | '破棄' {
  const finalized = all.finalizedVersions.some((v) => v.recordId === seen.recordId && v.versionNumber >= seen.versionNumber)
  return finalized ? '確定' : '破棄'
}

/** 記録の下書きの保存に失敗したときの文の始まり（onProblem が、保存の失敗かどうかをこれで見分ける）。 */
const saveFailedText = '保存できませんでした'
/** 記録の確定を断られたときの文の始まり（onProblem が、確定の失敗かどうかをこれで見分ける）。 */
const finalizeFailedText = '確定できませんでした'
/** 確定の帯の、保存の状態の文。断られたと決まるものと、サーバーで終わったか分からないものを分ける（visit-flow.md 14.6。#1521）。 */
const bandFailed = `${saveFailedText}（上の知らせを見てください）`
const bandUnknown = '保存できたか不明（上の知らせを見てください）'
/** 保存の結果が分からない（応答なし・5xx・読めない 200）：サーバーでは終わっていることがあるので、できなかったと言い切らない（#1508・#1521）。 */
const cannotTell = '保存できたか確かめられませんでした。入力は残っています。'
const cannotTellSaved = ({ noResponse }: SaveUnknown): string => `${cannotTell}${noResponse ? '通信を確かめて、' : ''}もう一度［下書きを保存する］を押してください。`
/** 前の保存が分からないまま、次の保存が断られた：前の保存は届いていたことがあるので「できませんでした」に戻さず、次にすることだけを今度の答えに合わせる（visit-flow.md 14.6。#1521）。 */
const stillCannotTell = {
  tooMany: `${cannotTell}少し待ってから、もう一度［下書きを保存する］を押してください。`,
  refused: `${cannotTell}入力を確かめて、もう一度［下書きを保存する］を押してください。`,
  forbidden: `${cannotTell}この操作の権限がありません。必要なら管理者に頼んでください。`,
} as const
const saveTooMany = '保存できませんでした。入力は残っています。少し待ってから、もう一度［下書きを保存する］を押してください。'
/** 確定を権限で断られた（最初の送信だけ。結果が分からない後の確かめ直しでは、前の確定が終わっていることがあるので使わない。#1508）。 */
const finalizeForbidden = '記録は確定していません。この操作をする権限がありません。'
/**
 * 確かめ直しの答えのうち、前に送った確定も終わっていないと決まるもの。サーバーは同じ requestId で確定した版を、これらの判定より先に見て 200 で返す
 * （RecordsEndpoints.cs の FinalizeCoreAsync）。ほかの断りは、前の確定が終わっていることがあるので、分からないままにする（#1521）。
 */
const notFinalizedTypes: ReadonlySet<string> = new Set([
  'draft-revision-conflict',
  'draft-discarded',
  'draft-not-found',
  'draft-already-finalized',
  'record-voided',
  'record-context-mismatch',
  'all-fields-empty',
  'correction-reason-required',
  'clinical-at-outside-service-date',
  'open-prescription-drafts',
  'open-order-drafts',
])

/** 記録の面の知らせ。ofSave：下書きの保存の失敗の知らせ（画面の文がすべて保存できたら消す。ほかの操作の知らせは残す。UI-4-7、#1361）。 */
/** held：確定の窓を開かずに終わった知らせ（HZ-191。誤りではなく注意の形で出す）。reveal：窓を閉じて出すので、知らせまで面を送る（UI-6-9）。 */
type PaneMessage = { readonly text: string; readonly ofSave: boolean; readonly held?: true; readonly reveal?: true; readonly caution?: boolean }

/** 引用し直した1件（O の文を確かめる知らせに、件ごとに残す。その引用を外す・引用し直すと消える。#1508）。 */
type Requoted = { readonly sourceIds: readonly string[]; readonly at: string; readonly text: string }

type SaveState = { kind: 'clean' } | { kind: 'saving' } | { kind: 'saved'; at: string } | { kind: 'failed'; message: string }

/** 確定の窓。版・試みの番号と revision は、窓を開いたときのもの（送り直しも同じ番号で送る。#1183、HZ-104）。 */
type Confirm = {
  recordId: string
  revision: number
  attemptNumber: number
  soap: Soap
  clinicalAt: string
  requestId: string
  phase: 'confirm' | 'sending' | 'unknown'
  versionNumber: number
  reason: string
  rewriteOf: RewriteOf | null
  quotations: readonly Quotation[]
  /** 引用が原因で確定できなかった知らせ。retry：もう一度押せる（検査結果を読めなかっただけ）。 */
  stop: { readonly text: string; readonly retry: boolean } | null
}

function sameSoap(a: Soap, b: Soap): boolean {
  return soapFields.every((f) => a[f] === b[f])
}

/** 節K2 の書きかけがある間は、画面を開き直す操作（状態を戻す）・別の画面へ移る操作へ進まない（#1386、HZ-110）。 */
const BACKGROUND_TAB = '参照の［病名・既往歴］のタブの既往歴・他院の処方薬に、'
const backgroundLeft: Record<Exclude<BackgroundInput, 'none'>, { readonly what: string; readonly how: string }> = {
  input: { what: `${BACKGROUND_TAB}入力が残っています（自動では記録されません）。`, how: '記録するか［やめる］を押して' },
  unclear: { what: `${BACKGROUND_TAB}記録できたか分かっていない入力が残っています。`, how: '同じ操作をもう一度して、記録できたか確かめて' },
  lost: { what: `${BACKGROUND_TAB}書いていた内容の知らせが残っています（今の記録には入っていないことがあります）。`, how: '内容を確かめ、［この知らせを閉じる］を押して' },
}
const notRevertedFor = (input: Exclude<BackgroundInput, 'none'>) => `${backgroundLeft[input].what}${notReverted}${backgroundLeft[input].how}から、もう一度［状態を戻す］を押してください。`
const notRevertedTexts = (['input', 'unclear', 'lost'] as const).map(notRevertedFor)
/** 画面を離れる前の保存の結果：残っているものの並び（leaveExam.ts）。空なら、全部保存できた（保存するものがない）。 */
export type ExamFlushResult = readonly ExamLeft[]

/** 指示の面のタブ（5.2 の X.指示）。#666 で［記録］のタブをなくし、記録の面（SOAP）を常に出す。 */
type OrderTab = 'prescription' | 'lab' | 'disease' | 'nutrition' | 'guide' | 'documents'
const orderTabs: readonly OrderTab[] = ['prescription', 'lab', 'disease', 'nutrition', 'guide', 'documents']
const orderTabNames: Record<OrderTab, string> = { prescription: '処方', lab: '検査', disease: '病名', nutrition: '依頼', guide: '次回の目安', documents: '文書' }

/** 記録の確定を止めた下書きの種類（409 の kinds。lab-orders-and-nutrition-requests.md 6.5・14.6）の言葉。知らない種類は「ほかの指示」と書く。 */
const draftKindNames: Record<string, string> = { prescription: '処方', lab_order: '検査の指示', nutrition_request: '栄養指導の依頼' }
function openDraftsText(body: Readonly<Record<string, unknown>>): string {
  const kinds = Array.isArray(body.kinds) ? body.kinds.filter((k): k is string => typeof k === 'string') : []
  const names = [...new Set((kinds.length === 0 ? [''] : kinds).map((k) => draftKindNames[k] ?? 'ほかの指示'))]
  return `${names.map((n) => `${n}の下書き`).join('・')}があります。確定するか破棄してから、記録を確定してください。`
}
/** 参照の面のタブ（5.2 の X.参照）。 */
type RefTab = 'today' | 'past' | 'lab' | 'nutrition' | 'background'

/**
 * 見出しの行が折れて増えた高さを、右の列（記録の面｜指示の面）の行の割り当てに足す（PR #924 の M3）。
 * quoteExtra は、O の欄の見出しが引用の状態の札で折れて増えた高さ。同じ分だけ記録の面を高くし、O の枠の行数（V-02）を保つ（PR #1016 の M2。
 * 段の割り当ては .soap の --quote-head-extra）。どちらも折れていないとき・3列（1600px 以上。.write が display: contents）のとき・測れないときは
 * null（CSS の割り当てのまま）。
 * 割り当ての比は CSS（.write の 1.1 : 1、記録を書かない .finished の 1 : 1.7）と同じにする。戻した受付の知らせがあるときと、残す文を選ぶ間は呼ばない
 * （指示の面が下限の高さで、残りはすべて記録の面。CSS の .write.withNotice）。
 */
function compensatedWriteRows(head: HTMLElement, write: HTMLElement, quoteExtra: number, finished: boolean): string | null {
  const headStyle = getComputedStyle(head)
  const tallest = Math.max(0, ...Array.from(head.children).map((el) => (el as HTMLElement).offsetHeight))
  const folded = head.clientHeight - parseFloat(headStyle.paddingTop || '0') - parseFloat(headStyle.paddingBottom || '0') - tallest
  const extra = folded > 1 ? folded : 0
  if (extra === 0 && quoteExtra === 0) return null
  const writeStyle = getComputedStyle(write)
  if (writeStyle.display === 'contents') return null
  const gap = parseFloat(writeStyle.rowGap || '0') || 0
  const height = write.clientHeight - gap
  const share = finished ? 1 / 2.7 : 1.1 / 2.1
  const record = (height + extra) * share + quoteExtra
  const order = height - record
  if (!(height > 0) || !(order > 0)) return null
  return `minmax(0, ${record.toFixed(1)}fr) minmax(0, ${order.toFixed(1)}fr)`
}

function newRequestId(): string {
  return crypto.randomUUID()
}

/** 診療の日時の欄の文字を、見比べに出す形にする（読めない入力は、打った文字のまま）。 */
const clinicalText = (typed: ClinicalText): string => {
  const iso = fromClinicInputValue(readClinical(typed) ?? '')
  return iso === null ? `${typed.date} ${typed.time}`.trim() : formatDateTime(iso)
}
/**
 * 保存で送った内容（結果が分からない間、読み直した内容がこの画面の保存かを見分ける。#1521）。
 * quotations は、引用を送らなかった保存（足す・外すがなく、サーバーは変えない）では null。全部外した空の並びと分ける：
 * 空で控えると、別の画面が外した引用を「この画面で外した」と数え、消えたことを知らせない（HZ-182、PR #1617 の M4）。
 */
type Sent = { readonly soap: Soap; readonly clinicalAt: string; readonly reason: string; readonly quotations: readonly SourceRef[] | null }

/** フォーカスがどこにもない（あった要素が消えると、ブラウザは body に落とす）。 */
const focusIsLost = (): boolean => document.activeElement === null || document.activeElement === document.body
/** 診療の日時の2つの欄の文字。 */
type ClinicalText = { readonly date: string; readonly time: string }
/** 欄の文字を日本時間の「2026-12-12T09:55」にする。読めなければ null。 */
const readClinical = (c: ClinicalText): string | null => joinClinicInput(c.date, c.time)

/** フォーカスのあるボタン・欄（診療の日時）が使えなくなった（ブラウザは、この後の描画でフォーカスを外す）。 */
const focusedIsOff = (): boolean => (document.activeElement instanceof HTMLButtonElement || document.activeElement instanceof HTMLInputElement) && document.activeElement.disabled

const noReasonDialog = (): Promise<AccessReason | null> => Promise.resolve(null)

/** 記録を取消した後の知らせの元（文は、今の処方の件数と合わせて voidedLines で作る）。 */
type VoidedAfter = { readonly done: string; readonly allVoided: boolean; readonly billed: boolean }

/** 記録を取消した後の知らせの文（record-corrections.md 16.5、prescriptions-ui.md 14.13）。rx は今の処方の件数（読めなければ null）。 */
function voidedLines(after: VoidedAfter, rx: RxCounts | null, canPrescribe: boolean): string[] {
  const lines = [after.done]
  const live = rx === null ? null : rx.finalized + rx.drafts
  if (rx !== null && live !== null && live > 0) {
    lines.push(`この受付の処方（確定 ${rx.finalized}件・下書き ${rx.drafts}件）は取消されていません。記録の取消では処方は取消されません。別の患者の処方なら、次の受診で写さないでください。`)
  } else if (rx === null) {
    // 処方を読める職種では、続く注意が確かめられなかったことと進む先を出す
    lines.push(canPrescribe ? '記録の取消では処方は取消されません。' : 'この受付の処方が残っているかを確かめられませんでした（記録の取消では処方は取消されません）。')
  }
  if (!after.allVoided) return lines
  if (after.billed) {
    lines.push('この受付の医師の記録は、すべて取消になりました。会計連携へ送った後のため、受付はここでは取り消せません（レセコンの側の取消が要ります）。医事職員に知らせてください。')
  } else if (live === 0) {
    lines.push('この受付の医師の記録は、すべて取消になりました。患者がこの受付で来院していないなら、医事職員に受付の取消を頼んでください（受付一覧に「記録はすべて取消」と出ます）。')
  } else {
    lines.push('この受付の医師の記録は、すべて取消になりました。処方が残っていると、受付はまだ取り消せません。')
  }
  return lines
}

/**
 * 記録の取消の窓の、送らずに見せる1行：この受付に取消されずに残るもの（record-corrections.md 16.5。HZ-118・HZ-503・HZ-508）。
 * count は生きている件数で、null は読み込み中・読めない（「なし」と読ませない）。依頼は栄養指導の依頼（［依頼］のタブと同じ短い名前）。詳しい文は、窓の送る区画の中にある。
 */
function VoidLeft({ items }: { items: readonly { readonly name: string; readonly count: number | null }[] }) {
  const left = items.filter((i) => i.count !== null && i.count > 0).map((i) => `${i.name} ${i.count}件`)
  const unread = items.filter((i) => i.count === null).map((i) => i.name)
  return (
    <>
      {left.length > 0 && (
        <>
          <strong>{left.join('・')}</strong>は、取消されずに残ります。
        </>
      )}
      {unread.length > 0 && (
        <strong>
          {unread.join('・')}が残っているかは、確かめられませんでした。
        </strong>
      )}
    </>
  )
}

/** 確かめ直して、確定は終わっていたと分かった知らせ。今の状態を読み直すまで（info）と、その後に取消・訂正されていた・読み直せなかったとき（warning）は、完了の形にしない（#1521）。 */
type Landed = { readonly told: string; readonly kind: 'info' | 'warning' }
type AfterWork = string | VoidedAfter | Landed
const isLanded = (notice: AfterWork | null): notice is Landed => notice !== null && typeof notice !== 'string' && 'told' in notice

/** 完了の知らせの文。 */
const finalizedText = (notice: AfterWork, rx: RxCounts | null, canPrescribe: boolean, reword: (text: string) => string): string =>
  typeof notice === 'string' ? notice : isLanded(notice) ? reword(notice.told) : voidedLines(notice, canPrescribe ? rx : null, canPrescribe).join(' ')
const finalizedKind = (notice: AfterWork) => (isLanded(notice) ? notice.kind : 'done')

/**
 * 戻した受付の知らせ（reception-list-remaining.md 14.8。HZ-158・HZ-159）。戻した職員と後で診る医師は別の人になりうるので、診察画面で残るものと確定し直しを示す。
 * 条件は状態・manualRevertCount・everExaminationFinished だけで決め、記録が生きているかは使わない（記録をすべて取消して戻した受付でも出す）。「診察終了」以後は出さない。
 */
function revertedNoticeOf(encounter: EncounterDetail, isToday = true): string | null {
  // 前の日の受付（処方の訂正の下書きの一覧から開いたとき）では、参照の面の組の見出しが「受付日」になる
  const group = isToday ? '本日' : '受付日'
  if (encounter.manualRevertCount < 1) return null
  if (encounter.status === 'in_examination' && encounter.everExaminationFinished) {
    return `この受付は「診察終了」から戻されています。前に確定した記録・処方・検査の指示・病名と、参照の「${group}」の予診を確かめ、別の患者のものなら取消してください。記録を確定し直すと「診察終了」になります（処方の確定だけでは会計連携に送れません）。`
  }
  if (!encounter.everExaminationFinished && (encounter.status === 'accepted' || encounter.status === 'pre_examined' || encounter.status === 'in_examination')) {
    return `この受付は状態を戻したことがあります。前に書いた下書きと、参照の「${group}」の予診を確かめ、別の患者のものなら破棄・取消してください（予診は予診の面で取消します）。`
  }
  return null
}

/** 診察画面。中の部品をすべて、見た目の決まりの形で出す（#821）。 */
export function ExamScreen(props: Props) {
  return (
    <ZeroLook>
      <ExamScreenBody {...props} />
    </ZeroLook>
  )
}

function ExamScreenBody({ encounterId, patient, onBack, onDirtyChange, onAddendaChange, registerFlush, background, backgroundInput = 'none', labResults, canPrescribe = false, allergyText = '', allergyLook = 'loading', onRereadAllergy, accessReason = null, canReadPreinterview = false, onReopen, reopenNotice = null, onOpenLabReport, onOpenSlips, askReason, onCorrectionsChanged, openCorrectionOf = null, onCorrectionOpened, questionnaire, documents, draftMemory, openedFromDrafts = false, backLabel = '受付一覧に戻る', onDraftsChanged, mergeWatch }: Props) {
  // 問診：1つの読みを、参照の面のまとまりと処方の面の申告の行の両方に使う（食い違わせない）
  const questionnaireTarget: QuestionnaireTarget | null = questionnaire === undefined ? null : { patientId: patient.patientId, encounterId, accessReason }
  const questionnaireReader = useQuestionnaireRead(questionnaireTarget)
  const declared = questionnaireReader.view.data?.questionnaire ?? null
  const declaredStatus = declared === null ? null : navText(declared)
  const onQuestionnaireStatus = questionnaire?.onStatus
  useLayoutEffect(() => {
    onQuestionnaireStatus?.(declaredStatus)
    return () => onQuestionnaireStatus?.(null)
  }, [onQuestionnaireStatus, declaredStatus])
  const statusLabels = useStatusLabels()
  const canExamWrite = useHasPermission('record.physician.write')
  const canManageReception = useHasPermission('appointment.manage')
  const [revertOpen, setRevertOpen] = useState(false)
  /** ［状態を戻す］を押した後、窓を開く前の保存の間（二度押しを止める）。 */
  const [revertSaving, setRevertSaving] = useState(false)
  const revertButtonRef = useRef<HTMLButtonElement>(null)
  const env = useContext(PatientsEnvContext)
  const [encounter, setEncounter] = useState<EncounterDetail | null>(null)
  const [records, setRecords] = useState<EncounterRecords | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [draft, setDraft] = useState<Draft | null>(null)
  /** 画面が消えた後（患者・受付を切り替えた後）は、断られた引用の送り直しをせず（QS-2）、枠が持つ下書きの印も変えない（HZ-104）。 */
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const ownMemo = useRef<DraftMemo>(emptyMemo)
  /**
   * 下書きの印（draftMark.ts）。消えた画面に遅れて届いた応答では書き換えない。書き換えると、職員に見せていない下書きが「前に出していた下書き」になり、
   * 戻ったときに、替わったことを知らせられない。読み直しを待つ所ごとに確かめず、ここでまとめて止める。
   */
  const memory = useMemo<DraftMemory>(
    () => ({
      get: () => (draftMemory === undefined ? ownMemo.current : draftMemory.get()),
      set: (next) => {
        if (!alive.current) return
        if (draftMemory === undefined) ownMemo.current = next
        else draftMemory.set(next)
      },
    }),
    [draftMemory],
  )
  const draftsChanged = useRef(onDraftsChanged)
  useLayoutEffect(() => {
    draftsChanged.current = onDraftsChanged
  })
  /** ［記録の下書き］の一覧から開いた最初の1回だけ：読み終えたら、選んだ下書きの見出しへフォーカスを置く（欄には置かない。12.6）。 */
  const [arrived, setArrived] = useState<{ readonly addendum: string | null } | null>(null)
  const recordHeadRef = useRef<HTMLSpanElement>(null)
  const [form, setForm] = useState<Soap>(emptySoap)
  /** 訂正の理由の入力（版2以降の下書きだけ。REQ-321 の3）。 */
  const [reasonInput, setReasonInput] = useState('')
  /** 取消の確かめ（画面C1）・破棄の確かめ（画面D1）・書き直しの段（段W1）・版の一覧（段V1）。 */
  const [voidTarget, setVoidTarget] = useState<{ version: FinalizedVersion; index: number; requestId: string; sending: boolean; error: string | null } | null>(null)
  /** target は窓を開いたときの下書き。送る前に、今の下書きと同じかを照らす（HZ-187）。 */
  const [discardOpen, setDiscardOpen] = useState<{ target: Draft; /** 窓を開いたときまでに、別の画面の保存と重なった回数。送る前に、増えていないかを照らす（#1598）。 */ merges: number; sending: boolean; error: string | null } | null>(null)
  const [rewriteOpen, setRewriteOpen] = useState(false)
  const [rewriteSending, setRewriteSending] = useState(false)
  const rewriteEntryRef = useRef<HTMLButtonElement>(null)
  const rewriteNoticeRef = useRef<HTMLDivElement>(null)
  const rewriteRequestId = useRef(newRequestId())
  const [versionsOf, setVersionsOf] = useState<string | null>(null)
  const [correcting, setCorrecting] = useState(false)
  /** 診療の日時を直している欄に打った文字のまま（null は欄を開いていない）。比べる・送るときは readClinical で読む。 */
  const [clinicalInput, setClinicalInput] = useState<ClinicalText | null>(null)
  const [save, setSave] = useState<SaveState>({ kind: 'clean' })
  const [block, setBlock] = useState<Block | null>(null)
  const [paneMessage, setPaneMessage] = useState<PaneMessage | null>(null)
  const message = paneMessage?.text ?? null
  /** 記録の面の知らせを替える（保存の失敗は setSaveFailure で出す）。関数で渡して同じ文のままなら、何の知らせかも変えない。 */
  const setMessage = useCallback((next: string | null | ((now: string | null) => string | null)) => {
    setPaneMessage((now) => {
      const text = typeof next === 'function' ? next(now?.text ?? null) : next
      if (typeof next === 'function' && text === (now?.text ?? null)) return now
      return text === null ? null : { text, ofSave: false }
    })
  }, [])
  /** 頼んだ操作（破棄・［状態を戻す］）をしていない知らせ。衝突の知らせが同時に出ても、上にあるこちらから見せる（UI-6-9。#1521） */
  const tellNotDone = (text: string, caution = false) => setPaneMessage({ text, ofSave: false, reveal: true, caution })
  const setSaveFailure = useCallback((text: string) => setPaneMessage((now) => ({ text: withSaveFailure(now?.text ?? null, text), ofSave: true })), [])
  const clearSaveFailure = useCallback(() => {
    setPaneMessage((now) => {
      if (now?.ofSave !== true) return now
      const text = withoutSaveFailure(now.text)
      return text === null ? null : { text, ofSave: false }
    })
  }, [])
  /** 出したままの知らせから、済んだ理由だけを外す。残る文が保存の失敗なら、保存できたときに消す印（ofSave）も残す（#821 の PR #1571 のコードレビュー M1）。面は送らない（書いている欄を動かさない）。 */
  const dropFromMessage = useCallback((without: (text: string) => string | null) => {
    setPaneMessage((now) => {
      if (now === null) return now
      const text = without(now.text)
      return text === null ? null : text === now.text ? now : { text, ofSave: now.ofSave }
    })
  }, [])
  const [clinicalMessage, setClinicalMessage] = useState<string | null>(null)
  /** 診療の日時が読めないまま送ろうとした回数（欄の下に誤りを出して、違う欄へ移る）。 */
  const [clinicalTries, setClinicalTries] = useState(0)
  const [startInfo, setStartInfo] = useState<string | null>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [finalizedNotice, setFinalizedNotice] = useState<AfterWork | null>(null)
  /** 記録を確定した知らせの文。この知らせが出ている間だけ、書いている途中の文書を知らせる（取消・破棄の知らせには足さない）。 */
  const [recordFinalized, setRecordFinalized] = useState<string | null>(null)
  // ---- テンプレート（#547。record-templates.md 14節）。答えは窓の中にだけ持ち、ここには持たない ----
  /** 下書きが別のものに替わるたびに進める番号。窓を開いた回の番号と違えば、その窓からは入れない（14.8）。 */
  const [draftRound, setDraftRound] = useState(0)
  /** 確定できた後、読み直しが終わるまで（画面の下書きは確定済みのもの）。 */
  const [draftStale, setDraftStale] = useState(false)
  /** 開いている窓（開いた回の番号と、開いたときの入れる先の行）。 */
  const [templateOpen, setTemplateOpen] = useState<{ round: number; destination: ReactNode } | null>(null)
  /** ［入れる前に戻す］の控え。4欄の文が次に変わったら・下書きが替わったら・確定できたら捨てる（14.5）。 */
  const [templateUndo, setTemplateUndo] = useState<{ before: Soap; lines: Partial<Record<SoapField, number>> } | null>(null)
  const [templateStatus, setTemplateStatus] = useState('')
  /** 確定した記録がある受付で、［この受付に新しい記録を書く］を押したか（押すまで4欄を出さない。14.6節）。 */
  const [composingNew, setComposingNew] = useState(false)
  /** 次に新しい記録を作る要求の番号。空の下書きから始めるたびに作り直す（前の番号のままだと、サーバーは破棄した記録を返す。#1173）。 */
  const createRequestId = useRef(newRequestId())
  /** 破棄できたか分からない下書き。後の保存で「破棄済み」と分かっても、画面に書いた文を消さない（#1173）。 */
  const unknownDiscard = useRef<Draft | null>(null)
  /** 破棄できたか分からないことの知らせ。後の保存で分かったら、分かったことに替える（「分からない」と「保存しました」を並べない。#1201）。 */
  const unknownDiscardText = useRef<string | null>(null)
  /** 別の画面で下書きが確定・破棄されていて、保存できなかった入力。別の下書きには書かず、職員が消すまで記録の面に残す（#1183、HZ-104）。 */
  const [kept, setKept] = useState<readonly KeptInput[]>([])
  const keptRef = useRef<readonly KeptInput[]>([])
  const keptId = useRef(0)
  const keptBoxRef = useRef<HTMLDivElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const saveButtonRef = useRef<HTMLButtonElement>(null)
  /** 保存の状態の文（保存の後、押したボタン・消える知らせから、フォーカスをここへ移す）。 */
  const saveStateRef = useRef<HTMLSpanElement>(null)
  /** 診療の日時の［直す］と、押すと替わる欄（保存できると、欄が閉じて［直す］に戻る）。 */
  const clinicalEditRef = useRef<HTMLButtonElement>(null)
  const clinicalBoxRef = useRef<HTMLDivElement>(null)
  /** 保存できた時点（描き直す前）にフォーカスがあった所。どこにもなければ null。 */
  const focusAtSaved = useRef<'clinical' | 'other' | null>(null)
  // ---- 別の画面の保存と重なったとき（#1598。visit-flow.md 14.6.1） ----
  /** 両方で変わった欄の、選んだほう。 */
  const [picks, setPicks] = useState<Picks>(noPicks)
  /** 取り込んだことの知らせと、替えた欄の印。文が空（残った入力だけ）のときも持ち、確定・破棄を止めたときに書く。 */
  const [mergeView, setMergeView] = useState<MergeView | null>(null)
  const mergeViewRef = useRef<MergeView | null>(null)
  const changeMergeView = useCallback((next: MergeView | null) => {
    mergeViewRef.current = next
    setMergeView(next)
  }, [])
  const mergeNoticeRef = useRef<HTMLDivElement>(null)
  /** 確定・破棄・［状態を戻す］を止めたので、次に描いたときに知らせへ移す（1回だけ。知らせの中身が変わるたびに移すと、知らせに頼まれて欄を直し始めた人からフォーカスを奪う）。 */
  const moveToMergeNotice = useRef(false)
  /** 打っている欄を見える所まで送ったときの、重なった回数（印を外しただけの描き直しでは送らない）。 */
  const keptInView = useRef(0)
  /** 重なって読み直した回数。確定・破棄・［状態を戻す］は、待つ間に増えていたら進めない（押した人が見ていない内容のまま進めない）。 */
  const merges = useRef(0)
  /** 取り込んだ直後・選び終えた直後の、続けての押しを受けない守り。 */
  const pressGuard = usePressGuard()
  const typingSettled = useTypingSettled()
  /** 保存し直しもまた重なったときの入力。ここから何も変えていない間は、自動では送らない（2つの画面が交互に送り続けない）。 */
  const heldAt = useRef<{ readonly form: Soap; readonly reason: string; readonly clinical: ClinicalText | null } | null>(null)
  /** 結果の分からない保存で送った内容。 */
  const sentUnknown = useRef<readonly Sent[]>([])
  /** ［選んだ内容で書き続ける］の後に、フォーカスを移す欄（4欄でなければ state：保存の状態の文）。 */
  const resumeAt = useRef<SoapField | 'state' | null>(null)
  const templateButtonRef = useRef<HTMLButtonElement>(null)
  /** 消える［入れる前に戻す］にフォーカスがあった。 */
  const undoHadFocus = useRef(false)
  const undoButtonRef = useRef<HTMLButtonElement>(null)
  const dropTemplateUndo = useCallback(() => {
    undoHadFocus.current = undoButtonRef.current !== null && document.activeElement === undoButtonRef.current
    setTemplateUndo(null)
  }, [])
  const watchRef = useRef(mergeWatch)
  useLayoutEffect(() => {
    watchRef.current = mergeWatch
  })
  /** 重なった保存が、まだ片付いていない（409 を受けてから、解き終えて保存できるまで）。 */
  const unsettled = useRef(false)
  const tellWatch = useCallback(() => {
    // 画面が消えた後（ロックなど）に届いた応答では知らせない：消えるときに外した印が付き直し、次のロックのたびに、何も失っていないのに「消えています」と出る
    if (alive.current) watchRef.current?.set(encounterId, unsettled.current || keptRef.current.some((k) => k.kind === 'choice'))
  }, [encounterId])
  const setUnsettled = useCallback(
    (now: boolean) => {
      if (unsettled.current === now) return
      unsettled.current = now
      tellWatch()
    },
    [tellWatch],
  )
  useEffect(() => () => watchRef.current?.set(encounterId, false), [encounterId])
  /** 書けなくなった理由の知らせ（別の画面での保存との衝突など。block ごとに1つだけ出る）。 */
  const blockNoticeRef = useRef<HTMLDivElement>(null)
  /** 下書きが別のものに替わったので、記録の面を理由の知らせまで送る求め（毎回新しい値を入れる）。focus：残した入力があるので、書いていた欄・下の帯からフォーカスも移す。done：理由でなく、完了の知らせ（破棄しました）まで送る。 */
  const [replacedView, setReplacedView] = useState<{ readonly focus: boolean; readonly done?: boolean } | null>(null)
  const finalizedTitleRef = useRef<HTMLHeadingElement>(null)
  const barRef = useRef<HTMLElement>(null)
  /** 確定・破棄のボタンを押し始めたときに開いていた下書き（takePress が比べる）。 */
  const pressedDraft = useRef<symbol | null>(null)
  const errorTitleRef = useRef<HTMLHeadingElement>(null)
  /** 別の画面で片付いていたために、最後に別のものへ替えた下書きと、その片付き方（破棄の窓を閉じるときの知らせに書く）。 */
  const replacedDraft = useRef<{ opened: symbol; how: '破棄' | '取消' | '確定' | null } | null>(null)
  /** 結果が分からない確定（同じ requestId・同じ revision で送り直すだけにする。ADR-0012、14.7節）。 */
  const [unknownFinalize, setUnknownFinalize] = useState<Confirm | null>(null)
  /**
   * 記録の下書きを保存できたか分からないまま（#1521）。保存できた・衝突で選び終えた・下書きが替わったときに終える。
   * この間は、欄が前に保存した内容と同じでも「保存していない変更がある」と扱い、必ず送る（消したはずの文がサーバーに残りうる）。
   * ref は、保存の処理と離れる前の確かめが、描き直しを待たずに読むため。
   */
  const [saveUnknown, setSaveUnknown] = useState<SaveUnknown | null>(null)
  const saveUnknownRef = useRef<SaveUnknown | null>(null)
  const markSaveUnknown = useCallback((next: SaveUnknown | null) => {
    saveUnknownRef.current = next
    if (next === null) sentUnknown.current = []
    setSaveUnknown(next)
  }, [])
  const unknownNoticeRef = useRef<HTMLDivElement>(null)
  const saving = useRef<Promise<Draft | null> | null>(null)
  /**
   * 確定へ進む操作を押してから、窓が開く（か、進めないと分かる）まで。この間に書き足した文は、窓にも確定された版にも入らず、
   * 確定の後の読み直しで消えるので、4欄・訂正の理由・診療の日時・引用を書けなくする（#1138。追記の HZ-186 と同じ形）。
   * ref は、描き直しの前に続けて押された分も止めるため。
   */
  const [toConfirm, setToConfirm] = useState(false)
  const toConfirmRef = useRef(false)
  const finalizeButtonRef = useRef<HTMLButtonElement>(null)
  const recheckButtonRef = useRef<HTMLButtonElement>(null)
  /** 指示の面のタブ（処方・検査・病名。prescriptions-ui.md 2.1節、diseases-ui.md 2.1節）。3つの面は同時に作り、切り替えでは隠すだけにする。 */
  // 文書を書く画面から戻ったときは、「文書」のタブを開いて始める（documents.md 26.0）
  const [cameFromDocument] = useState(documents !== undefined && documents.back !== null)
  const [tab, setTab] = useState<OrderTab>(cameFromDocument ? 'documents' : 'prescription')
  const examDocuments = useExamDocuments(patient.patientId, accessReason, askReason, documents)
  /** 参照の面のタブ。既定は「本日と前回」（5.2 の参照の面の決まりの5）。この画面は患者・受付を開くたびに作り直すので、前のタブを引き継がない。 */
  const [refTab, setRefTab] = useState<RefTab>('today')
  /** ［検査結果］のタブを開いた回数（開くたびに開く報告を選び直す。lab-results-review.md 13.3）と、タブの名前の未確認の件数（7.1 の pendingCount）。 */
  const [labOpenCount, setLabOpenCount] = useState(0)
  const [labPending, setLabPending] = useState<number | null | undefined>(undefined)
  /** タブの名前に出す、開いている「受診時に説明」の件数（lab-result-followups.md 13.7 の5）。null は読めなかった。 */
  const [labExplain, setLabExplain] = useState<number | null | undefined>(undefined)
  // タブの件数が変わったら（確認済みにした後など）、左の列の未確認の結果の件数も読み直す（13.5 の「確認の後」）。呼び先は描くたびに変わりうるので ref から呼ぶ。
  const labPendingChanged = useRef(labResults?.onPendingChanged)
  useEffect(() => {
    labPendingChanged.current = labResults?.onPendingChanged
  })
  useEffect(() => {
    if (labPending !== undefined) labPendingChanged.current?.()
  }, [labPending])
  const [rxSummary, setRxSummary] = useState<PrescriptionSummary>(null)
  const [rxDirty, setRxDirty] = useState(false)
  /** 処方・検査・依頼の面に、保存できていない入力が残っているか（断られて、もう保存を送らないものも数える。#1507）。 */
  const [rxInputLeft, setRxInputLeft] = useState(false)
  const [labInputLeft, setLabInputLeft] = useState(false)
  const [nrInputLeft, setNrInputLeft] = useState(false)
  /** 処方の面の中で、フォーカスを置く先の求め（一覧から開いた訂正の下書き・［処方の面を開く］。prescriptions-ui.md 14.9・14.13）。 */
  const [rxFocus, setRxFocus] = useState<RxFocusRequest | null>(openCorrectionOf === null ? null : { n: 1, correctionOf: openCorrectionOf })
  const correctionOpened = useRef(onCorrectionOpened)
  useEffect(() => {
    correctionOpened.current?.()
  }, [])
  const rxReread = useRef<(() => Promise<RxCounts | null>) | null>(null)
  const registerRxReread = useCallback((reread: (() => Promise<RxCounts | null>) | null) => {
    rxReread.current = reread
  }, [])
  /** 処方の一覧を読み直して、今の件数にする（記録・病名の取消の後。読めなければ null。14.13）。 */
  const rereadRx = async (): Promise<void> => {
    const counts = await (rxReread.current?.() ?? Promise.resolve(null))
    if (alive.current) setRxSummary(counts)
  }
  const [dxSummary, setDxSummary] = useState<DiseaseSummary>(null)
  const [dxDirty, setDxDirty] = useState<DiseaseDirty>(false)
  /** 次回の目安の面の状態（タブの名前・確定の帯・確かめの窓に出す。next-visit-guide.md 14.2・14.3）と、保存していない入力。 */
  const [guideSummary, setGuideSummary] = useState<GuidePaneSummary>(guideLoading)
  const [guideDirty, setGuideDirty] = useState<GuideDirty>(false)
  const guideDirtyRef = useRef<GuideDirty>(false)
  const [guideReload, setGuideReload] = useState(0)
  // 追記の下書きの書きかけ（下書きごと。#548・#658）。画面を離れる前の確かめに足す。
  const { keys: addendaDirty, current: addendaDirtyNow, report: reportAddendumDirty } = useAddendaDirty(onAddendaChange)
  // AD-5：有効な追記がある元の記録の［取消にする］を止めた知らせ。押した元の記録のカードの中に出し、そこへ画面を動かす（UI-6-2。#548 の画面の確認の必須1）。
  const [addendaBlock, setAddendaBlock] = useState<{ readonly recordId: string; readonly text: string } | null>(null)
  const addendaBlockRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (addendaBlock === null) return
    revealBelowHeader(addendaBlockRef.current)
    addendaBlockRef.current?.focus({ preventScroll: true })
  }, [addendaBlock])
  const dxDirtyRef = useRef<DiseaseDirty>(false)
  /** 処方の薬の欄に、候補から選んでいない文字が残っているか（保存できないので、離れる前に知らせる。#1475）。 */
  const rxUnpickedRef = useRef(false)
  const reportRxUnpicked = useCallback((unpicked: boolean) => {
    rxUnpickedRef.current = unpicked
  }, [])
  /** 処方を作る・写す操作の結果が、まだ分かっていないか（離れると確かめ直せないので、離れる前に知らせる。#1507）。 */
  const [rxUnknown, setRxUnknown] = useState(false)
  const rxUnknownRef = useRef(false)
  const reportRxUnknown = useCallback((unknown: boolean) => {
    rxUnknownRef.current = unknown
    setRxUnknown(unknown)
  }, [])
  /** 記録の確定の窓の「この受付の処方」の行に使う、処方を作る・写す操作の今（離れる条件の rxUnknown とは別。#821）。 */
  const [rxDoubt, setRxDoubt] = useState<CreateDoubt>('none')
  const rxFlush = useRef<(() => Promise<boolean>) | null>(null)
  /** 検査の面（lab-orders-ui.md 2.1節）。処方と同じく隠すだけにし、見えていなくても保存を続ける。 */
  const [labSummary, setLabSummary] = useState<LabSummary>({ kind: 'loading' })
  const [labDirty, setLabDirty] = useState(false)
  const labFlush = useRef<(() => Promise<boolean>) | null>(null)
  /** 依頼の面（lab-orders-and-nutrition-requests.md 14.6）。権限がなければタブを出さず、読みも送らない。 */
  const canRequestNutrition = useHasPermission('order.nutrition_request.confirm.view') && canPrescribe
  const [nrSummary, setNrSummary] = useState<NutritionSummary>({ kind: 'loading' })
  const [nrDirty, setNrDirty] = useState(false)
  /** 下書きの件数に出ない、保存できていない依頼の入力（14.6。HZ-511）。あるあいだは記録を確定させない。 */
  const [nrUnsaved, setNrUnsaved] = useState<NutritionUnsaved>('none')
  const nrHeld: NutritionUnsaved = canRequestNutrition ? nrUnsaved : 'none'
  const nrFlush = useRef<(() => Promise<boolean>) | null>(null)
  const [nrReload, setNrReload] = useState(0)
  const registerNrFlush = useCallback((flush: (() => Promise<boolean>) | null) => {
    nrFlush.current = flush
  }, [])
  /** 記録の確定が下書きで止まったとき、検査の一覧を読み直す（4.8節）。 */
  const [labReload, setLabReload] = useState(0)
  /** 病名の面に戻ったとき、病名の一覧を読み直す（diseases-ui.md 14.7。#941）。 */
  const [dxReload, setDxReload] = useState(0)
  const registerLabFlush = useCallback((flush: (() => Promise<boolean>) | null) => {
    labFlush.current = flush
  }, [])
  /** 参照の「栄養指導」（nutrition-records.md 15.10）。依頼の札の［記録を読む］は、画面を移らずにこのタブで開く。 */
  const canReadNutrition = useHasPermission('record.nutrition.write.view')
  const [nutritionOpenCount, setNutritionOpenCount] = useState(0)
  const [nutritionPick, setNutritionPick] = useState<NutritionPick | null>(null)
  const [nutritionAttention, setNutritionAttention] = useState<number | null>(null)
  const readNutrition = (recordId: string) => {
    setNutritionPick((p) => ({ recordId, n: (p?.n ?? 0) + 1 }))
    if (refTab !== 'nutrition') setNutritionOpenCount((n) => n + 1)
    setRefTab('nutrition')
  }
  /** タブを移る。処方のタブに移るときは帯2のアレルギーを読み直す（R2）。 */
  const selectTab = (next: OrderTab) => {
    if (next === 'prescription' && tab !== 'prescription') onRereadAllergy?.()
    // 検査の面に移ったときにも一覧を読み直す（lab-orders-ui.md 2.1節。入力中のカードは残す）。
    if (next === 'lab' && tab !== 'lab') setLabReload((n) => n + 1)
    // 病名の面に戻ったときにも一覧を読み直す（diseases-ui.md 14.7 の「受付の中で画面を切り替えたとき」。REQ-407 の8、HZ-155。#941）
    if (next === 'disease' && tab !== 'disease') setDxReload((n) => n + 1)
    // 引き受けは管理栄養士の操作で変わるので、依頼の面に移ったときに読み直す（14.6。入力中の欄は残す）
    if (next === 'nutrition' && tab !== 'nutrition') setNrReload((n) => n + 1)
    if (next === 'guide' && tab !== 'guide') setGuideReload((n) => n + 1)
    // 文書の一覧は、タブを選んだときに1回だけ読む（documents.md 26.1。閲覧の記録が残る）
    if (next === 'documents') examDocuments.openList()
    setTab(next)
  }
  /** ［処方の面を開く］：処方のタブに移り、最初の確定した処方（なければ下書き）のカードにフォーカスを置く。 */
  const openRxPane = () => {
    selectTab('prescription')
    setRxFocus((cur) => ({ n: (cur?.n ?? 0) + 1, correctionOf: null }))
  }
  const registerRxFlush = useCallback((flush: (() => Promise<boolean>) | null) => {
    rxFlush.current = flush
  }, [])
  // 保存の処理（非同期）が、描いた後の最新の入力・下書き・状態を読むための写し。描く処理の中では書かない。
  const formRef = useRef(form)
  const reasonRef = useRef(reasonInput)
  const draftRef = useRef(draft)
  const clinicalRef = useRef(clinicalInput)
  const blockRef = useRef(block)
  /** 依頼の面に、確定か破棄を待つものがあるか（記録の保存を待つあいだに書き始めた依頼も拾う）。 */
  const nrOpenRef = useRef(false)
  useLayoutEffect(() => {
    nrOpenRef.current = nrHeld !== 'none' || (canRequestNutrition && nrSummary.kind === 'ok' && nrSummary.drafts > 0)
    formRef.current = form
    reasonRef.current = reasonInput
    draftRef.current = draft
    clinicalRef.current = clinicalInput
    blockRef.current = block
  })
  // ---- O欄への引用（#535。record-quotations.md 14.3〜14.6） ----
  /** まだ保存していない引用の出し入れ。ref は保存の処理が最新の値を読むため（描き直しを待たない）。 */
  const [pending, setPending] = useState<PendingQuotes>(noPending)
  const pendingRef = useRef<PendingQuotes>(noPending)
  const changePending = useCallback((f: (now: PendingQuotes) => PendingQuotes) => {
    pendingRef.current = f(pendingRef.current)
    setPending(pendingRef.current)
  }, [])
  /** 引用が断られた知らせ。次に引用を足す・外すまで残す（保存の失敗・衝突では消さない）。 */
  const [quoteNotice, setQuoteNotice] = useState<{ kind: 'warning' | 'error'; text: string } | null>(null)
  const quoteNoticeRef = useRef<HTMLDivElement>(null)
  /** 引用し直したもの。今の下書きにある分だけを、O の文を確かめる知らせに出す。 */
  const [requotes, setRequotes] = useState<readonly Requoted[]>([])
  const requoteNoticeRef = useRef<HTMLDivElement>(null)
  const quotedIds = new Set(draft?.quotations.map((q) => q.sourceId))
  const requoteLeft = requotes.filter((r) => r.sourceIds.every((id) => quotedIds.has(id)))
  const requoteText =
    requoteLeft.length === 0
      ? null
      : `引用し直しました（${[...new Set(requoteLeft.map((r) => formatTime(r.at)))].join('・')}）：${requoteLeft.map((r) => r.text).join('、')}。O欄の文に前の値を書いていないか確かめてください。`
  /** 引用の保存が、引用を除いても 403 だったときの入力。ここから何も変えていない間は、自動の保存で送り直さない（断られる保存を、操作なしで繰り返さない）。 */
  const deniedAt = useRef<{ readonly form: Soap; readonly reason: string; readonly clinical: ClinicalText | null } | null>(null)
  /** 引用が断られた回数。確定へ進む操作は、待つ間に増えていたら窓を開かない（断られたことを読む前に、引用のない内容を確かめさせない。#1508）。 */
  const refusals = useRef(0)
  /** 引用の操作の結果で、押したボタンが消える（作り直される）ときのフォーカスの行き先の求め（14.5・14.6、UI-7-6）。1つの結果に1回だけ当てる。 */
  const [quoteFocus, setQuoteFocus] = useState<{ readonly after: 'refused' | 'requoted' } | null>(null)
  const refPaneRef = useRef<HTMLElement>(null)
  /** O の欄の見出しが、状態の札で折れて増えた高さ（指示の面から取る。V-02）。 */
  const [quoteHeadExtra, setQuoteHeadExtra] = useState(0)
  /** 読み上げに届ける完了の文（見た目は並びに足した行と「引用済み」で分かる）。 */
  const [quoteStatus, setQuoteStatus] = useState('')
  const [quoteReload, setQuoteReload] = useState(0)
  const objectiveBoxRef = useRef<HTMLDivElement>(null)
  const quoteNoticeText = quoteNotice?.text ?? null
  useEffect(() => {
    if (quoteNoticeText !== null) quoteNoticeRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [quoteNoticeText])
  useEffect(() => {
    if (requoteText !== null) requoteNoticeRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [requoteText])
  /** 出所が変わった最初の行の、直す操作（［今の値で引用し直す］、なければ［外す］）へ移す。当たった行がなければ false。 */
  const focusStoppedRow = useCallback((): boolean => {
    const row = objectiveBoxRef.current?.querySelector<HTMLElement>('li[data-source-state="superseded"], li[data-source-state="withdrawn"]')
    const button = row?.querySelector<HTMLElement>('button[data-requote]') ?? row?.querySelector<HTMLElement>('button[data-remove]')
    if (row === undefined || row === null || button === undefined || button === null) return false
    // 行が欄より高いときは、行の先頭（取り消された検査結果の囲み。値より先に読む文）を見せる。ボタンへ移すときに送り直さない（UI-4-7、HZ-528）
    row.scrollIntoView?.({ block: 'nearest' })
    row.firstElementChild?.scrollIntoView?.({ block: 'nearest' })
    button.focus({ preventScroll: true })
    return true
  }, [])
  useLayoutEffect(() => {
    if (quoteFocus === null) return
    const now = document.activeElement
    const lost = now === null || now === document.body
    if (quoteFocus.after === 'requoted') {
      if (lost && !focusStoppedRow()) requoteNoticeRef.current?.focus()
      return
    }
    // 断られた後は参照の面と引用の行を読み直し、押したボタンが作り直される。消える前に知らせへ移す。ほかの欄に入力しているときは動かさない。
    const rebuilt =
      now instanceof HTMLButtonElement &&
      now.closest('dialog, [role="dialog"]') === null &&
      (objectiveBoxRef.current?.contains(now) === true || (refPaneRef.current?.contains(now) === true && now.closest('[role="tabpanel"]') !== null))
    // 確定へ進む操作の途中で断られたときも知らせへ移す（続けての Enter が、読む前に確定の窓を開かないように。#1508）
    if (lost || rebuilt || now === finalizeButtonRef.current) quoteNoticeRef.current?.focus()
  }, [quoteFocus, focusStoppedRow])
  // 確定の窓を開いた後に、区画の先頭の行（処方・検査の指示・依頼）が新しく注意になったら、区画を先頭まで送る：長い記録を読んでいる途中で、
  // 送って隠れた注意に気づかずに確定しない（HZ-115）。フォーカスは動かさない。送った後は、確定を止める判断に使えないので送らない（#821）
  const confirmBodyRef = useRef<HTMLElement>(null)
  const cautions = [
    canPrescribe && (rxSummary === null || rxDoubt === 'unread'),
    canPrescribe && rxDoubt === 'unsure',
    canPrescribe && rxSummary !== null && rxSummary.drafts > 0,
    canPrescribe && labSummary.kind !== 'ok',
    canRequestNutrition && (nrSummary.kind !== 'ok' || nrHeld !== 'none'),
  ]
    .map(Number)
    .join('')
  const cautionsBefore = useRef(cautions)
  const confirmPhase = confirm?.phase ?? null
  useLayoutEffect(() => {
    const before = cautionsBefore.current
    cautionsBefore.current = cautions
    if (confirmPhase !== 'confirm' || confirmBodyRef.current === null) return
    if ([...cautions].some((c, i) => c === '1' && before[i] !== '1')) confirmBodyRef.current.scrollTop = 0
  }, [cautions, confirmPhase])
  const stopNoticeRef = useRef<HTMLDivElement>(null)
  const stopText = confirm?.stop?.text ?? null
  useEffect(() => {
    if (stopText !== null) stopNoticeRef.current?.focus()
  }, [stopText])
  // 確定の窓を閉じた後、押したボタンにフォーカスを戻す（14.7、UI-7-6）。確定のボタンは窓を開くと押せない形になり、ブラウザがフォーカスを外すので、
  // 窓（Dialog）が覚えた「開く前の場所」は body のことがある。どこにもないときだけ動かす。
  const confirmOpen = confirm !== null
  const confirmWasOpen = useRef(false)
  useEffect(() => {
    const closed = confirmWasOpen.current && !confirmOpen
    confirmWasOpen.current = confirmOpen
    if (!closed) return
    if (recheckButtonRef.current !== null) {
      // 確定できたか分からないまま閉じた：知らせの文と［確定されたか確かめる］を一緒に見せ、ボタンへ移す（UI-6-2・UI-7-6。#1521）
      revealBelowHeader(unknownNoticeRef.current)
      recheckButtonRef.current.focus({ preventScroll: true })
      return
    }
    if (focusIsLost()) finalizeButtonRef.current?.focus()
  }, [confirmOpen])
  const windowGate = useWindowGate()
  // 確定の窓を開かずに終わった知らせは記録の面の上のほうに出る。下へ送ったままだと見えないので、そこまで送る（UI-6-9。#1322）
  useEffect(() => {
    if (paneMessage?.held === true || paneMessage?.reveal === true) revealBelowHeader(messageRef.current)
  }, [paneMessage])
  const backRef = useRef<HTMLButtonElement>(null)
  // 開けなかった画面に替わると、押したボタンは消える。どこにもフォーカスがなければ見出しへ移す（UI-7-6。#1201）
  useEffect(() => {
    if (loadError !== null && (document.activeElement === null || document.activeElement === document.body)) errorTitleRef.current?.focus()
  }, [loadError])
  /** 記録を取消した後の知らせのまとまりと、残る処方の注意・その［処方の面を開く］（prescriptions-ui.md 14.13）。 */
  const voidedRef = useRef<HTMLDivElement>(null)
  /** 確定は終わっていたと分かり、今の状態を読み直している。窓は閉じたので、どこにもフォーカスがなければ、この知らせへ移す（#1521）。 */
  const readingLanded = isLanded(finalizedNotice) && finalizedNotice.kind === 'info'
  useEffect(() => {
    if (!readingLanded) return
    revealBelowHeader(voidedRef.current)
    if (focusIsLost() || focusedIsOff()) voidedRef.current?.focus({ preventScroll: true })
  }, [readingLanded])
  const leftRxRef = useRef<HTMLDivElement>(null)
  const leftRxButtonRef = useRef<HTMLButtonElement>(null)
  const startRef = useRef<HTMLButtonElement>(null)
  const firstFieldRef = useRef<HTMLTextAreaElement>(null)

  /** 失敗を、職員に見せる文にする（UI-6-2）。401 はログインへ、他の 403 はセッションを問い直す（UI-6-6）。 */
  const failure = useCallback(
    (error: unknown, what: string): string => {
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return ''
      }
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return 'この操作の権限がありません。必要なら管理者に頼んでください。'
      }
      if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
      return `${what}。時間をおいてもう一度試してください。`
    },
    [env],
  )

  /** 受付と記録を読み直す。自分の下書きがあれば、それを開く（入力は読み直した内容にする）。 */
  const { withReason } = useWithReason(accessReason as AccessReason | null, askReason ?? noReasonDialog, alive)
  const loadAll = useCallback(async (): Promise<EncounterRecords | null> => {
    // 操作の応答を待つ間に画面が消えていたら読まない（ロックの後に同じタブで別の利用者がログインしていると、その人の閲覧として残る。#1201）
    if (!alive.current) return null
    try {
      const [e, r] = await Promise.all([withReason((reason) => fetchEncounter(encounterId, reason)), withReason((reason) => fetchRecords(encounterId, reason))])
      if (!e.ok || !r.ok) {
        setLoadError('この受付の診察画面を開けませんでした。受付一覧から開き直してください。')
        return null
      }
      // 受付の患者が帯2の患者と違えば、何も出さない（取り違えを防ぐ。14.2節）。
      if (e.value.patientId !== patient.patientId || r.value.patientId !== patient.patientId || r.value.encounterId !== encounterId) {
        setLoadError('この受付は、開いている患者のものではありません。受付一覧から開き直してください。')
        return null
      }
      setEncounter(e.value)
      setRecords(r.value)
      return r.value
    } catch (error) {
      setLoadError(error instanceof ReasonDeclinedError ? 'この患者を開く理由を選んでいないため、診察画面を開いていません。受付一覧から開き直してください。' : failure(error, '診察画面を開けませんでした'))
      return null
    }
  }, [encounterId, patient.patientId, failure, withReason])

  /**
   * 1件の受付だけを読み直す（［診察を始める］の後。［状態を戻す］の出し分けと窓の前提を、サーバーの今の値にそろえる）。
   * 読めないときは前の表示のまま（［状態を戻す］は出さない）。受付の患者が帯2の患者と違えば、loadAll と同じく何も出さない（14.2節）。
   */
  const rereadEncounter = useCallback(async (): Promise<void> => {
    if (!alive.current) return
    const e = await withReason((reason) => fetchEncounter(encounterId, reason)).catch(() => null)
    if (e === null || !e.ok) return
    if (e.value.patientId !== patient.patientId || e.value.encounterId !== encounterId) {
      setLoadError('この受付は、開いている患者のものではありません。受付一覧から開き直してください。')
      return
    }
    setEncounter(e.value)
  }, [encounterId, patient.patientId, withReason])

  /** other：先に見ていた下書きの代わりに開く、別の画面の下書き（Draft の other）。 */
  const takeDraft = useCallback((mine: MyDraft | undefined, acceptedAt: string, other = false) => {
    const next: Draft = mine === undefined ? blankDraft(acceptedAt) : draftOf(mine, other)
    const nextForm: Soap = { subjective: next.saved.subjective, objective: next.saved.objective, assessment: next.saved.assessment, plan: next.saved.plan }
    if (mine === undefined) createRequestId.current = newRequestId()
    unknownDiscard.current = null
    memory.set({ ...memory.get(), mark: markOf(mine), fromList: false }) // 出した下書きが、戻ったときに出す下書きになる
    setBlock((b) => (b?.kind === 'conflict' ? null : b)) // 前の下書きの食い違いを、替わった後の下書きに残さない（「破棄しました」と「まだ保存されていません」が並ぶ）
    // 順番を待っている保存が、描き直しの前に前の下書き・前の入力を送らないよう、写しも一緒に替える（#1173）
    draftRef.current = next
    formRef.current = nextForm
    reasonRef.current = next.savedReason
    clinicalRef.current = null
    setDraft(next)
    setForm(nextForm)
    setReasonInput(next.savedReason)
    setClinicalInput(null)
    setSave({ kind: 'clean' })
    markSaveUnknown(null)
    changeMergeView(null)
    heldAt.current = null
    setUnsettled(false)
    clearSaveFailure() // 前の下書きの保存の失敗を、替わった後の下書きのものに見せない（#1361）
    changePending(() => noPending)
    setQuoteNotice(null)
    setRequotes([])
    setQuoteStatus('')
    setDraftRound((n) => n + 1)
    setDraftStale(false)
    setTemplateUndo(null)
    setTemplateStatus('')
  }, [changePending, changeMergeView, setUnsettled, clearSaveFailure, markSaveUnknown, memory])
  /** 読んだ記録から、出す下書きを選ぶ（選び直すすべての所がここを通す。先頭を直に取らない。12.6、HZ-104）。自分で片付けた後の知らせは、読めたので役目を終える。 */
  const pickDraft = useCallback(
    (all: EncounterRecords | null): MyDraft | undefined => {
      if (all === null) return undefined
      const memo = memory.get()
      memory.set({ ...memo, finished: null })
      return chooseDraft(all.myDrafts, memo.mark)
    },
    [memory],
  )
  /**
   * 自分で確定・破棄した下書きの印を、応答を受けた時点で捨てる（読み直しを待たない。待つと、戻ったときに「もう残っていません」が出る）。
   * 読み直せないまま離れて戻ったときに、替わったことを知らせられるよう、片付けたことは覚えておく。
   */
  const settleDraft = (done: { readonly recordId: string | null; readonly versionNumber: number; readonly attemptNumber: number }) => {
    memory.set({ ...memory.get(), mark: null, fromList: false, finished: done.versionNumber })
    setRecords((now) => (now === null ? now : { ...now, myDrafts: now.myDrafts.filter((d) => !sameDraft(d, done)) }))
    draftsChanged.current?.()
  }

  // ---- 前回の記録・処方（#1364。record-history.md 6節）。2つのタブが同じ読みの結果を使う ----
  const previousReader = usePreviousVisits({ encounterId, patientId: patient.patientId, ready: encounter !== null, withReason, alive })
  const previousUse: PreviousUse = { reader: previousReader, patient, withReason, onOpenLabReport }
  const rereadPrevious = previousReader.reread
  const takesReferencePress = useShiftGuard(previousReader.view)

  useEffect(() => {
    let alive = true
    void (async () => {
      const r = await loadAll()
      if (!alive || r === null) return
      const e = await withReason((reason) => fetchEncounter(encounterId, reason)).catch(() => null)
      if (!alive || e === null || !e.ok) return
      const memo = memory.get()
      const chosen = pickDraft(r)
      takeDraft(chosen, e.value.acceptedAt)
      // 選んだ追記は、見つけたら最初の1回だけそこまで送る
      const { addendum } = memo
      const addendumGone = addendum !== null && !r.myAddendumDrafts.some((d) => d.recordId === addendum.recordId && d.versionNumber === addendum.versionNumber)
      if (addendum !== null) memory.set({ ...memory.get(), addendum: null })
      const gone = addendumGone ? pickedGone : goneText(memo, chosen)
      // 自分で片付けた後に読み直せないまま離れていた：「もう残っていません」とは書かず、替わったことだけを知らせる
      const now = chosen === undefined || (gone === null && memo.finished === null) ? '' : nowOpenText(chosen, memo.mark?.versionNumber ?? memo.finished ?? undefined)
      if (gone !== null || now !== '') setPaneMessage({ text: `${gone ?? ''}${now}`, ofSave: false, held: true })
      if (memo.fromList || addendum !== null) setArrived({ addendum: addendumGone ? null : (addendum?.recordId ?? null) })
    })()
    return () => {
      alive = false
    }
  }, [loadAll, takeDraft, encounterId, withReason, memory, pickDraft])

  /** 送る診療の日時（ref だけを読む。saveNow の依存に入れなくてよい）。 */
  const clinicalAtToSend = (): string | null => {
    const d = draftRef.current
    if (d === null) return null
    if (clinicalRef.current === null) return d.clinicalAt
    return fromClinicInputValue(readClinical(clinicalRef.current) ?? '')
  }

  const dirty =
    draft !== null && (saveUnknown !== null || hasPending(pending) || !sameSoap(form, draft.saved) || (draft.versionNumber > 1 && reasonInput !== draft.savedReason) || (clinicalInput !== null && readClinical(clinicalInput) !== null && readClinical(clinicalInput) !== toClinicInputValue(draft.clinicalAt)))

  /** 保存していない内容があるか。日時として読めない診療の日時（空にしたなど）は送れないので dirty に入れていないが、保存できてはいない。 */
  const unsaved = dirty || (clinicalInput !== null && readClinical(clinicalInput) === null)
  // 前の保存の失敗の知らせは、画面の文がすべて保存できたら、「保存しました」と出すのと同じ描き直しで消す（#1361、UI-4-7）。
  // 応答を待つ間に書いた続きが残るうちは消さない（消すと、続きも保存できたと読まれる）。
  if (save.kind === 'saved' && !unsaved && paneMessage?.ofSave === true) clearSaveFailure()
  // 保存できて［下書きを保存する］が押せなくなるとき、フォーカスがそこにあれば、保存の状態の文へ移す（UI-7-9 の(2)）。書いている欄からは奪わない。
  // 保存できたことでフォーカスのあった所が消えたとき（診療の日時の欄、失敗の知らせなど）も移す（UI-7-6、#1361）。
  // 診療の日時は、欄のあった所に戻る［直す］へ。続きが残って消えなかったときは動かさない。
  useLayoutEffect(() => {
    if (save.kind !== 'saved') return
    const from = focusAtSaved.current
    focusAtSaved.current = null
    const now = document.activeElement
    const button = saveButtonRef.current
    const pressed = !dirty && button !== null && button.disabled && button === now
    const vanished = from !== null && focusIsLost() && !dialogIsOpen()
    if (!pressed && !vanished) return
    const edit = clinicalEditRef.current
    ;(vanished && from === 'clinical' && edit !== null && !edit.disabled ? edit : saveStateRef.current)?.focus({ preventScroll: true })
  }, [save, dirty])
  // 保存が断られて書けなくなったとき（別の画面での保存との衝突など）：書いていた欄が消え、［下書きを保存する］も押せなくなる。
  // フォーカスが失われたときだけ、書けなくなった理由の知らせへ移す（UI-7-9 の(4)）。
  useLayoutEffect(() => {
    const resume = resumeAt.current
    resumeAt.current = null
    // 衝突は、そのたびに知らせが見えるまで面を送る（続けて2回起きると、2回目の知らせが面の上に隠れる）。フォーカスは、下の帯（保存の状態の文・ボタン）にあるときも移す（#1521）
    const conflict = block?.kind === 'conflict'
    if (conflict) revealBelowHeader(blockNoticeRef.current)
    // 確定・破棄・［状態を戻す］を止めたときは、どこにあっても知らせへ移す（読む前に、続けての Enter で次の操作を始めない）
    const stopped = block?.kind === 'conflict' && block.stopped !== null
    // 窓が開いている間は動かさない（窓の中のフォーカスが失われたときは、窓が自分で戻す）
    if (!(stopped || focusIsLost() || focusedIsOff() || (conflict && barRef.current?.contains(document.activeElement) === true)) || dialogIsOpen()) return
    if (block === null) {
      // ［選んだ内容で書き続ける］：押したボタンが並べた表示ごと消える。選んだ最初の欄へ、4欄になければ、これから保存する状態の文へ（UI-7-6、#1598）
      // 先に「選ばなかった文」まで戻してから移す：選んでいた所から移すと、要るより下へ送られて、残した文の知らせが面の上に隠れる（画面の確認 R1）
      if (resume !== null) {
        revealBelowHeader(keptBoxRef.current)
        ;(resume === 'state' ? saveStateRef.current : document.getElementById(`soap-${resume}`))?.focus()
      }
      return
    }
    if (blockNoticeRef.current === null) return
    revealBelowHeader(blockNoticeRef.current)
    blockNoticeRef.current.focus({ preventScroll: true })
    if (stopped) holdRepressKey()
  }, [block])
  // 取り込んだことの知らせ。打っている欄・フォーカスは動かさない（知らせの分だけ欄が下がって面の外に出たら、見える所まで送る）。
  // 確定・破棄・［状態を戻す］を止めたときは、知らせまで送ってフォーカスを移す。
  useLayoutEffect(() => {
    const undone = undoHadFocus.current
    undoHadFocus.current = false
    const move = moveToMergeNotice.current
    moveToMergeNotice.current = false
    if (mergeView === null) return
    const notice = mergeNoticeRef.current
    if (move && notice !== null) {
      revealBelowHeader(notice)
      if (dialogIsOpen()) return
      notice.focus({ preventScroll: true })
      holdRepressKey()
      // 閉じた窓が、開いた元のボタンへフォーカスを戻した後に、もう一度移す
      const timer = window.setTimeout(() => {
        if (barRef.current?.contains(document.activeElement) === true || focusIsLost()) notice.focus({ preventScroll: true })
      }, 0)
      return () => window.clearTimeout(timer)
    }
    if (undone && focusIsLost()) templateButtonRef.current?.focus({ preventScroll: true })
    if (keptInView.current === merges.current) return
    keptInView.current = merges.current
    const now = document.activeElement
    if (now instanceof HTMLElement && now.closest('[data-record-editor]') !== null) now.scrollIntoView?.({ block: 'nearest' })
  }, [mergeView])

  useEffect(() => {
    dxDirtyRef.current = dxDirty
    guideDirtyRef.current = guideDirty
    onDirtyChange(dirty || rxDirty || rxUnknown || labDirty || nrDirty || dxDirty !== false || guideDirty !== false || addendaDirty.size > 0 || kept.length > 0)
  }, [dirty, rxDirty, rxUnknown, labDirty, nrDirty, dxDirty, guideDirty, addendaDirty, kept, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])

  const changeKept = useCallback((next: readonly KeptInput[]) => {
    keptRef.current = next
    setKept(next)
    tellWatch()
  }, [tellWatch])
  /**
   * 下書きが別のものに替わる前に、保存していない入力（変えた欄・訂正の理由・診療の日時・足す引用）を画面に残し、替わったことの知らせを見せる（#1183、HZ-104）。
   * 残したものがあれば true。how：書いていた下書きの片付き方（同じ版の別の下書きに替わったとき、残した入力の名前で見分ける）。
   * onlyIfLeft：残す入力がなければ何も見せない（下書きが替わるのが、自分の操作の決まった結果のとき）。
   */
  const keepInput = useCallback((how: '破棄' | '取消' | '確定' | null, onlyIfLeft = false): boolean => {
    const d = draftRef.current
    if (d === null) return false
    const items: { label: string; text: string }[] = soapFields.filter((f) => formRef.current[f] !== d.saved[f]).map((f) => ({ label: soapLabels[f], text: formRef.current[f] }))
    const quotes = pendingRef.current.adds.map((a) => valueText(a.values))
    if (quotes.length > 0) items.push({ label: 'O欄に引用しようとした値', text: quotes.join('、') })
    if (d.versionNumber > 1 && reasonRef.current !== d.savedReason) items.push({ label: '訂正の理由', text: reasonRef.current })
    const typedAt = clinicalRef.current === null ? null : readClinical(clinicalRef.current)
    const clinicalAt = typedAt === null || typedAt === toClinicInputValue(d.clinicalAt) ? null : fromClinicInputValue(typedAt)
    if (clinicalAt !== null) items.push({ label: '診療の日時', text: formatDateTime(clinicalAt) })
    if (items.length > 0 || !onlyIfLeft) setReplacedView({ focus: items.length > 0 })
    if (items.length === 0) return false
    // 新しいものを上に置く（すぐ上の理由の文は、新しいほうの話）
    const from = `${how === '破棄' ? '破棄された' : ''}${d.versionNumber > 1 ? `訂正の下書き（第${d.versionNumber}版）` : '下書き'}`
    changeKept([{ kind: 'input', id: ++keptId.current, opened: d.opened, from, items }, ...keptRef.current.filter((k) => k.kind !== 'input' || k.opened !== d.opened)])
    return true
  }, [changeKept])
  // 欄の中身が別の下書きに替わったので、フォーカスがどこにあっても、記録の面を理由の知らせまで送る（黙って替わったように見せない。UI-6-9）。
  // 入力を残したときは、続けて打った文が別の下書きへ入らないよう、書いていた欄から残した入力へフォーカスを移す。
  // 下の帯のボタンから押したときも移す（押したボタンは押せなくなるので、放っておくと body に落ちる。UI-7-6）。ほかの面・窓に移っていれば動かさない。
  useLayoutEffect(() => {
    if (replacedView === null) return
    const box = keptBoxRef.current
    const notice = replacedView.done === true ? voidedRef.current : messageRef.current
    revealBelowHeader(notice ?? box) // 理由の文から見せる（その下に残した入力が続く）
    const now = document.activeElement
    const lost = now === null || now === document.body
    if (!replacedView.focus || box === null) {
      // 残した入力がないときは、書いていた欄・押したボタンが消えた（押せなくなった）ときだけ、理由の知らせへ移す（UI-7-6）
      if (lost || (now instanceof HTMLButtonElement && now.disabled)) (notice ?? errorTitleRef.current)?.focus({ preventScroll: true })
      return
    }
    const writing = (now instanceof HTMLTextAreaElement || now instanceof HTMLInputElement) && now.closest('[data-record-editor]') !== null
    if (!(lost || writing || barRef.current?.contains(now) === true)) return
    box.focus({ preventScroll: true })
    // フォーカスを移しても、前の欄の選択位置は残る。日本語入力などの文字の挿入はそこへ入りうるので、選択も消す。
    document.getSelection()?.removeAllRanges()
  }, [replacedView])

  /**
   * 別の画面の保存と重なった：読み直した下書きを、欄ごとに決めて当てる（#1598、HZ-110。visit-flow.md 14.6.1 の1）。
   * 触っていない欄は別の画面の内容に替え、この画面だけで変えた欄は残す。両方で変わった欄があれば、選ぶのを待つ（choose）。
   * 待つ間に書いた文も入れるため、呼ぶ時点の欄の値（写し）で決める。
   */
  const absorb = useCallback(
    (server: MyDraft): 'merged' | 'choose' => {
      const d = draftRef.current ?? blankDraft(server.clinicalAt)
      const sent = sentUnknown.current
      const typed = clinicalRef.current
      const correction = server.versionNumber > 1
      const savedReason = server.correctionReason ?? ''
      const fields: FieldInput[] = [
        ...soapFields.map((f): FieldInput => ({ key: f, label: soapLabels[f], short: sectionLetters[f], noun: '文', base: d.saved[f], server: server[f], mine: formRef.current[f], sent: sent.map((x) => x.soap[f]) })),
        { key: 'clinicalAt', label: '診療の日時', short: '日時', noun: '日時', base: formatDateTime(d.clinicalAt), server: formatDateTime(server.clinicalAt), mine: typed === null ? formatDateTime(d.clinicalAt) : clinicalText(typed), sent: sent.map((x) => formatDateTime(x.clinicalAt)) },
        ...(correction ? [{ key: 'reason', label: '訂正の理由', short: '理由', noun: '理由', base: d.savedReason, server: savedReason, mine: reasonRef.current, sent: sent.map((x) => x.reason) } as const] : []),
      ]
      const merged = mergeFields(fields)
      const quotes = mergeQuotes(d.quotations, server.quotations, pendingRef.current, sent.flatMap((x) => (x.quotations === null ? [] : [x.quotations])))
      const at = formatTime(server.lastDraftedAt)
      const view = viewOf(merged, at, mergeViewRef.current, correction, quotes)
      const takes = (key: string) => merged.decisions[key] === 'server'
      const now = formRef.current
      const soap: Soap = {
        subjective: takes('subjective') ? server.subjective : now.subjective,
        objective: takes('objective') ? server.objective : now.objective,
        assessment: takes('assessment') ? server.assessment : now.assessment,
        plan: takes('plan') ? server.plan : now.plan,
      }
      const reason = takes('reason') ? savedReason : reasonRef.current
      // 欄を開いていなければ閉じたままにする（残すときは、保存されている日時と違うことが分かるよう、欄を開いて入れる）
      const clinical = takes('clinicalAt') ? (typed === null ? null : splitClinicInput(server.clinicalAt)) : merged.decisions.clinicalAt === 'same' ? typed : (typed ?? splitClinicInput(d.clinicalAt))
      const maybeMine = saveUnknownRef.current !== null
      const choosing = merged.choices.length > 0
      const next: Draft = { ...draftOf(server, d.other), opened: d.opened }
      // 順番を待っている保存・破棄が、描き直しの前に前の内容を読まないよう、写しも一緒に替える
      draftRef.current = next
      formRef.current = soap
      reasonRef.current = reason
      clinicalRef.current = clinical
      setDraft(next)
      setForm(soap)
      setReasonInput(reason)
      setClinicalInput(clinical)
      changePending(() => quotes.pending)
      memory.set({ ...memory.get(), mark: markOf(next), fromList: false })
      // 控えは4欄の全部を持つ。残すと、別の画面の文が入れる前の古い文に戻り、次の保存でサーバーからも消える
      if (choosing || soapFields.some(takes)) dropTemplateUndo()
      merges.current += 1
      pressGuard.arm()
      clearSaveFailure() // 前の保存の失敗の知らせは、済んだことか、今は押せない［下書きを保存する］を頼んでいる（#1521）
      if (choosing) {
        const block: Block = { kind: 'conflict', set: merges.current, at, maybeMine, choices: merged.choices, merged: view, stopped: null }
        blockRef.current = block // 保存を待っていた破棄が、描き直しの前に読む
        setPicks(noPicks)
        setBlock(block)
        setSave({ kind: 'failed', message: maybeMine ? bandUnknown : bandFailed })
        return 'choose'
      }
      markSaveUnknown(null)
      changeMergeView(view)
      const left = hasPending(quotes.pending) || !sameSoap(soap, server) || (correction && reason !== savedReason) || (clinical !== null && clinicalText(clinical) !== formatDateTime(server.clinicalAt))
      // 送るものがもうなければ（前の保存が届いていて応答だけ失われたときなど）、サーバーに保存した時刻を出す（#1361）
      if (!left) setUnsettled(false)
      setSave(left ? { kind: 'clean' } : { kind: 'saved', at: server.lastDraftedAt })
      return 'merged'
    },
    [changePending, changeMergeView, clearSaveFailure, dropTemplateUndo, markSaveUnknown, memory, pressGuard, setUnsettled],
  )
  /** 重なったために、頼んだ操作を止めたことを、取り込み・選ぶときの知らせに書き足す（1つの知らせにする）。 */
  const stopFor = (stopped: Stopped) => {
    const now = blockRef.current
    if (now?.kind === 'conflict') {
      const next: Block = { ...now, stopped }
      blockRef.current = next
      setBlock(next)
    } else if (mergeViewRef.current !== null) {
      moveToMergeNotice.current = true
      changeMergeView({ ...mergeViewRef.current, stopped })
    }
  }

  /** 失敗の応答を受ける（保存・作成で共通）。別の画面の保存と重なって、読み直した内容を当てたときだけ、その結果を返す。 */
  const onProblem = useCallback(
    async (problem: Problem, what: string): Promise<'merged' | 'choose' | null> => {
      /** 開いている下書きは別の画面で片付いていた：知らせて、読み直した下書き（なければ空）に替える。 */
      const replaceDraft = async (how: '破棄' | '取消' | '確定' | null, text: string, read?: EncounterRecords, held = false): Promise<void> => {
        const seen = draftRef.current?.opened
        const seenVersion = draftRef.current?.versionNumber
        setMessage(text)
        if (seen !== undefined) replacedDraft.current = { opened: seen, how }
        const r = read ?? (await loadAll())
        if (draftRef.current?.opened !== seen) return // 待つ間に、もう別の下書きに替わっている
        keepInput(how) // 読み直しを待つ間に書いた分も含めて残す（読めなかったときは、読めなかった画面に出す）
        const next = pickDraft(r)
        if (r !== null && encounter !== null) takeDraft(next, encounter.acceptedAt, true)
        // 待つ間の別の操作が知らせを消していることがあるので、次の下書きがなくても出し直す
        const now = next === undefined || held ? '' : nowOpenText(next, seenVersion)
        // 確定の窓で見た文と、別の画面で確定された文は違うことがある
        if (held) setPaneMessage({ text, ofSave: false, held: true })
        else setMessage(`${text}${now}${how === '確定' && what === finalizeFailedText ? '確定した内容を下で確かめてください。' : ''}`)
      }
      if (problem.type === 'record-context-mismatch') {
        setBlock({ kind: 'mismatch' })
        return null
      }
      if (problem.type === 'not-draft-author') {
        setBlock({ kind: 'not-author' })
        return null
      }
      // 下書きが別のものに替わると分かった時点で、開いているテンプレートの窓からは入れない（読み直しを待たない。14.8）。
      if (problem.type === 'draft-discarded' || problem.type === 'record-voided' || problem.type === 'draft-already-finalized' || problem.type === 'draft-not-found') setDraftRound((n) => n + 1)
      if (problem.type === 'draft-discarded') {
        await replaceDraft('破棄', 'この下書きは破棄されています（別の画面で破棄した可能性があります）。')
        return null
      }
      if (problem.type === 'record-voided') {
        await replaceDraft('取消', 'この記録は取消されています（別の画面で取消した可能性があります）。')
        return null
      }
      if (problem.type === 'draft-not-found') {
        await replaceDraft(null, 'この下書きは見つかりません（別の画面で片付けた可能性があります）。')
        return null
      }
      if (problem.type === 'encounter-cancelled') {
        setBlock({ kind: 'cancelled' })
        return null
      }
      if (problem.type === 'draft-revision-conflict' || problem.type === 'open-draft-exists') {
        // 画面が消えた後（ロックなど）に届いた：読み直し・取り込みを続けず、失われたことだけを伝える（14.6.1 の5）
        if (!alive.current) {
          watchRef.current?.late(encounterId)
          return null
        }
        setUnsettled(true)
        const r = await loadAll()
        if (r === null) {
          keepInput(null)
          return null
        }
        await typingSettled()
        if (!alive.current) return null
        const seen = draftRef.current
        const exists = problem.type === 'open-draft-exists'
        const server = r.myDrafts.find((d) => (exists ? d.recordId === existingRecordId(problem.body) : seen !== null && sameDraft(d, seen)))
        // 取消した記録の書き直しの下書きには、新しい記録の入力を混ぜない（写した元の文と、別の記録の文が1つの下書きになる）
        if (server !== undefined && exists && server.rewriteOf !== null) {
          await replaceDraft(null, 'この受付には、別の画面で始めた、取消した記録の書き直しの下書きがあります。その下書きを開きました。この画面の入力は、入れていません。', { ...r, myDrafts: [server] }, true)
          return null
        }
        // 欄ごとに決めるのは、同じ下書き（同じ版・試み）か、初版の下書きだけ。訂正の下書きに、別の下書きの入力を混ぜない（#1183、HZ-104）
        if (server !== undefined && (!exists || server.versionNumber === 1)) return absorb(server)
        if (server !== undefined) {
          await replaceDraft(null, 'この受付には、別の画面で始めた訂正の下書きがあります。', r)
          return null
        }
        if (!exists && seen !== null) {
          const how = fateOf(r, seen)
          setDraftRound((n) => n + 1)
          await replaceDraft(how, how === '確定' ? 'この記録は、既に確定されています（別の画面で確定した可能性があります）。' : 'この下書きは破棄されています（別の画面で破棄した可能性があります）。', r)
          return null
        }
      }
      if (problem.type === 'draft-already-finalized') {
        await replaceDraft('確定', 'この記録は、既に確定されています（別の画面で確定した可能性があります）。')
        return null
      }
      if (problem.errors.clinicalAt !== undefined) setClinicalMessage(problem.errors.clinicalAt)
      if (what === saveFailedText && saveUnknownRef.current !== null) {
        setSave({ kind: 'failed', message: bandUnknown })
        setSaveFailure(problem.status === 429 ? stillCannotTell.tooMany : stillCannotTell.refused)
        return null
      }
      if (problem.errors.clinicalAt !== undefined) {
        setSave({ kind: 'failed', message: bandFailed })
        return null
      }
      setSave({ kind: 'failed', message: `${what}（上の知らせを見てください）` })
      if (what === saveFailedText && problem.status === 429) {
        setSaveFailure(saveTooMany)
        return null
      }
      const text = `${what}。入力を確かめて、もう一度保存してください。`
      if (what === saveFailedText) setSaveFailure(text)
      else setMessage(text)
      return null
    },
    [encounterId, loadAll, encounter, takeDraft, pickDraft, keepInput, setMessage, setSaveFailure, absorb, setUnsettled, typingSettled],
  )

  /** 今の入力を下書きとして保存し、保存できた下書きを返す（保存するものがなければ今の下書き）。保存できなければ null。重ならないよう1件ずつ送る。 */
  // afterMerge：取り込んだ後の保存し直し（また重なっても、自動ではもう送らない）
  const saveDraftNow = useCallback(async (afterMerge = false): Promise<Draft | null> => {
    while (saving.current !== null) {
      await saving.current
      // 順番を待つ間に画面が消えた（ロックなど）：前の医師の文を、同じ端末で次にログインした医師の下書きとして送らない（#1201、HZ-102）
      if (!alive.current) return null
    }
    let attempted: PendingQuotes = noPending
    /** この保存の中で、もう保存し直したか（1回だけ）。 */
    let retried = afterMerge
    /** 最後の答えで、読み直した内容を当てたか（引用の足す・外すは、当てたときに決めてある）。 */
    let absorbed = false
    /** この回で断られた引用（送り直しが失敗しても、入っていないことを知らせる。#1508）。 */
    let refused: RefusedQuote[] = []
    const tellRefused = (savedAt: string | null) => {
      if (refused.length === 0) return
      refusals.current += 1
      setQuoteNotice(refusedText(refused, savedAt))
      setQuoteFocus({ after: 'refused' })
      setQuoteReload((n) => n + 1)
    }
    const saveOnce = async (): Promise<Draft | null> => {
      const d = draftRef.current
      if (d === null || blockRef.current !== null) return null
      refused = []
      absorbed = false
      deniedAt.current = null
      heldAt.current = null
      if (pendingRef.current.adds.some((a) => a.state === 'unsent')) changePending((now) => ({ ...now, adds: now.adds.map((a) => ({ ...a, state: 'sending' })) }))
      const quotes = pendingRef.current
      attempted = quotes
      const content = formRef.current
      const reason = reasonRef.current
      const clinical = clinicalRef.current
      const clinicalAt = clinicalAtToSend()
      if (clinicalAt === null) {
        setClinicalMessage('診療の日時を正しく入れてください')
        return null
      }
      if (new Date(clinicalAt).getTime() > Date.now()) {
        setClinicalMessage('今より後の日時は入れられません')
        return null
      }
      if (saveUnknownRef.current === null && !hasPending(quotes) && sameSoap(content, d.saved) && clinicalAt === d.clinicalAt && (d.versionNumber === 1 || reason === d.savedReason)) return d
      setSave({ kind: 'saving' })
      /** 保存を断られた：衝突などで書けなくなったときも、帯を「保存しています…」のままにしない（#1361）。下書きが替わったなど、もう別の状態なら触らない。 */
      const refusedToSave = async (problem: Problem): Promise<Draft | null> => {
        if (problem.status >= 500) {
          outcomeUnknown({ noResponse: false })
          return null
        }
        answered()
        const merged = await onProblem(problem, saveFailedText)
        absorbed = merged !== null
        if (merged === 'merged') {
          if (!retried) {
            // 残った入力を、読み直した版に当てて1回だけ保存し直す（なければ何も送らない）
            retried = true
            return saveOnce()
          }
          if (!unsettled.current) return draftRef.current // 送るものが残っていない
          heldAt.current = { form: formRef.current, reason: reasonRef.current, clinical: clinicalRef.current }
          return null
        }
        setSave((now) => (now.kind === 'saving' ? { kind: 'failed', message: bandFailed } : now))
        return null
      }
      /** 送った内容（記録を作れただけのうちは null）。 */
      let sent: Sent | null = null
      /** 保存できたか分からない：できなかったと言い切らず、もう一度送るよう頼む（#1521）。 */
      const outcomeUnknown = (how: SaveUnknown) => {
        markSaveUnknown(how)
        if (sent !== null) sentUnknown.current = [...sentUnknown.current, sent]
        setSave({ kind: 'failed', message: bandUnknown })
        setSaveFailure(cannotTellSaved(how))
      }
      /** 答えは届いた（断られた）：前の保存が分からないままなら、それは残し、通信を確かめる案内だけをやめる。 */
      const answered = () => {
        if (saveUnknownRef.current !== null) markSaveUnknown({ noResponse: false })
      }
      try {
        let recordId = d.recordId
        let revision = d.revision
        if (recordId === null) {
          // 最初の保存で記録を作る（画面を開いただけ・診察を始めただけでは作らない。記録を作ると受付を取り消せなくなる。14.6節）。
          const created = await createRecord(encounterId, patient.patientId, createRequestId.current)
          if (!created.ok) {
            return await refusedToSave(created.problem)
          }
          recordId = created.value.recordId
          revision = created.value.revision
          draftRef.current = { ...d, recordId, revision }
          setDraft(draftRef.current)
          if (alive.current) {
            memory.set({ ...memory.get(), mark: markOf(draftRef.current), fromList: false })
            draftsChanged.current?.()
          }
        }
        // 引用が断られても4欄の保存は続ける（14.5）：1回目は当たった引用だけを除き、2回目は足す分を全部やめる。［外す］はどの回でも送る。
        let adds = quotes.adds
        const refuse = (dropped: readonly QuoteAdd[], why: (a: QuoteAdd) => RefusedQuote['why']) => {
          refused.push(...dropped.map((a) => ({ values: a.values, why: why(a) })))
          adds = adds.filter((a) => !dropped.includes(a))
          changePending((now) => ({ ...now, adds: now.adds.filter((a) => !dropped.includes(a)) }))
        }
        let result: ApiResult<Saved>
        for (let attempt = 0; ; attempt++) {
          const sources = adds.length > 0 || quotes.removes.length > 0 ? sourcesToSend(d.quotations, adds, quotes.removes) : undefined
          sent = { soap: content, clinicalAt, reason, quotations: sources ?? null }
          try {
            result = await saveDraft(recordId, {
              patientId: patient.patientId,
              encounterId,
              versionNumber: d.versionNumber,
              attemptNumber: d.attemptNumber,
              expectedRevision: revision,
              clinicalAt,
              ...content,
              // 訂正の理由は版2以降の下書きだけに送る（版1に送ると 400。record-corrections.md 6.2）。
              ...(d.versionNumber > 1 ? { correctionReason: reason } : {}),
              // 引用は、足す・外すがあるときだけ送る（省くと変わらない。record-quotations.md 6.2）。
              ...(sources === undefined ? {} : { quotations: sources }),
            })
          } catch (error) {
            // 引用の種類の権限がないだけなら、引用をやめて4欄を保存する（ロック中などの 403 は、引用を除いた送り直しでも返るので下で扱う）。
            if (!(error instanceof ForbiddenError) || adds.length === 0 || !alive.current) throw error
            refuse(adds, () => ({ kind: 'forbidden' }))
            continue
          }
          if (result.ok || adds.length === 0 || !alive.current) break
          const refusal = quotationRefusal(result.problem.type, result.problem.body)
          if (refusal === null) break
          const states = new Map([...refusal.hit].flatMap(([position, state]) => (sources?.[position - 1] === undefined ? [] : [[sources[position - 1].sourceId, state] as const])))
          const hits = adds.filter((a) => a.values.some((v) => states.has(v.sourceId)))
          const type = result.problem.type
          refuse(attempt === 0 && hits.length > 0 ? hits : adds, (a) => {
            const hit = a.values.find((v) => states.has(v.sourceId))
            return refusal.kind === 'other' || hit === undefined ? { kind: 'other', type } : { kind: refusal.kind, state: states.get(hit.sourceId) }
          })
        }
        tellRefused(result.ok ? formatTime(result.value.lastDraftedAt) : null)
        const unsure = unknownDiscard.current
        if (!result.ok && result.problem.type === 'draft-discarded' && unsure !== null && sameDraft(unsure, d)) {
          // 応答の分からなかった自分の破棄が、サーバーでは終わっていた。その後に書いた文を消さない（HZ-110、#1173）。
          markSaveUnknown(null) // 前の保存が届いていても、破棄した下書きと一緒に終わっている
          if (d.versionNumber > 1 || d.rewriteOf !== null || d.quotations.length > 0) {
            // 訂正・書き直し・引用のある下書きは、元の記録とのつながりを失うので新しい記録にはしない。文を欄に残して知らせる。
            setSave({ kind: 'failed', message: bandFailed })
            setMessage('この下書きは破棄されています（別の画面で破棄した可能性があります）。画面の文は、この下書きには保存できません。要る文を写してから、［下書きを破棄する］を押して片付けてください。')
            return null
          }
          // 画面が消えた後（ロックなど）は作らない：応答が遅れている間に、同じ端末で別の医師がログインしていることがある。
          if (!alive.current) return null
          // 画面の文を、新しい記録の下書きとして保存し直す（破棄した記録には書かない）。
          unknownDiscard.current = null
          createRequestId.current = newRequestId()
          draftRef.current = { ...blankDraft(d.clinicalAt), outside: d.outside, opened: d.opened }
          setDraft(draftRef.current)
          setComposingNew(true) // 確定した記録がある受付でも、新しい記録ができるまで欄を閉じない
          setDraftRound((n) => n + 1)
          setTemplateUndo(null)
          setSave({ kind: 'clean' })
          setMessage((now) => (now === unknownDiscardText.current ? null : now))
          const again = await saveOnce()
          if (again !== null) setFinalizedNotice('前の下書きは破棄されていました。画面の文は、新しい下書きとして保存しました。')
          return again
        }
        if (!result.ok) {
          return await refusedToSave(result.problem)
        }
        if (unsure?.recordId === recordId) {
          unknownDiscard.current = null // 保存で revision が進んだので、遅れて届いた破棄はサーバーが断る
          setMessage((now) => (now !== null && now === unknownDiscardText.current ? '下書きは破棄されていません。破棄するときは、もう一度［下書きを破棄する］を押してください。' : now))
        }
        const next: Draft = {
          ...d,
          recordId,
          revision: result.value.revision,
          saved: content,
          clinicalAt,
          lastDraftedAt: result.value.lastDraftedAt,
          outside: result.value.clinicalAtOutsideServiceDate,
          savedReason: d.versionNumber > 1 ? reason : '',
          quotations: result.value.quotations ?? d.quotations,
        }
        const requoted = adds.filter((a) => a.replaces.length > 0)
        const quoted = adds.filter((a) => a.replaces.length === 0)
        changePending((now) => ({ adds: now.adds.filter((a) => !adds.includes(a)), removes: now.removes.filter((id) => !quotes.removes.includes(id)) }))
        if (quoted.length > 0) setQuoteStatus(`O欄に引用しました：${quoted.map((a) => valueText(a.values)).join('、')}`)
        if (requoted.length > 0) {
          if (refused.length === 0) setQuoteFocus({ after: 'requoted' })
          const requotedAt = result.value.lastDraftedAt
          setRequotes((now) => [...now, ...requoted.map((a) => ({ sourceIds: a.values.map((v) => v.sourceId), at: requotedAt, text: valueText(a.values) }))])
        }
        markSaveUnknown(null)
        setUnsettled(false)
        draftRef.current = next // 続けて確定の確かめを開くときに、描き直しを待たずに使う
        setDraft(next)
        if (clinicalRef.current !== null && fromClinicInputValue(readClinical(clinicalRef.current) ?? '') === clinicalAt) setClinicalInput(null)
        setClinicalMessage(null)
        // 日時の欄・失敗の知らせなどは、この後の描き直しで消える。フォーカスがどこにあったかを、消える前に覚える（UI-7-6、#1361）
        focusAtSaved.current = focusIsLost() ? null : clinicalBoxRef.current?.contains(document.activeElement) === true ? 'clinical' : 'other'
        setSave({ kind: 'saved', at: result.value.lastDraftedAt })
        return next
      } catch (error) {
        if (error instanceof ForbiddenError && refused.length > 0 && refused.every((r) => r.why.kind === 'forbidden')) {
          // 引用を除いても 403：引用の種類の権限ではなく、保存そのものを断られた（ロック中など）。引用は「保存していない引用」に戻す
          deniedAt.current = { form: content, reason, clinical } // 応答を待つ間に書き足した分は、今までどおり自動で保存する
          changePending((now) => ({ ...now, adds: [...attempted.adds.filter((a) => !now.adds.includes(a)), ...now.adds] }))
        } else tellRefused(null)
        if (!(error instanceof ForbiddenError || error instanceof UnauthorizedError)) {
          outcomeUnknown({ noResponse: error instanceof NetworkError })
          return null
        }
        answered()
        const text = failure(error, saveFailedText)
        const still = error instanceof ForbiddenError && saveUnknownRef.current !== null
        setSave({ kind: 'failed', message: still ? bandUnknown : bandFailed })
        if (text !== '') setSaveFailure(still ? stillCannotTell.forbidden : text)
        return null
      }
    }
    const run = saveOnce()
    saving.current = run
    try {
      const done = await run
      // 保存できなかった：足す引用は「保存していない引用」として残し、次の保存で送る。外す操作は行に戻す（［外す］をもう一度押せる）。
      // 待っている間に押された分（この回で送っていないもの）は、次の保存が送るので触らない。
      // 別の画面の保存と重なって読み直したときは、何を足す・外すかを当てたときに決めてあるので、触らない（#1598）。
      if (done === null && !absorbed && hasPending(attempted))
        changePending((now) => ({
          adds: now.adds.map((a) => (attempted.adds.includes(a) ? { ...a, state: 'unsent' } : a)),
          removes: now.removes.filter((id) => !attempted.removes.includes(id)),
        }))
      return done
    } finally {
      if (saving.current === run) saving.current = null
    }
  }, [encounterId, patient.patientId, onProblem, failure, changePending, setMessage, setSaveFailure, markSaveUnknown, memory, setUnsettled])

  const saveNow = useCallback(async (): Promise<boolean> => (await saveDraftNow()) !== null, [saveDraftNow])
  /** 保存し直しもまた重なってから、何も変えていない：職員の入力か［下書きを保存する］を待つ。 */
  const isHeld = useCallback((): boolean => {
    const held = heldAt.current
    return held !== null && held.form === formRef.current && held.reason === reasonRef.current && held.clinical === clinicalRef.current
  }, [])
  /** 欄を離れたとき・入力が止まって3秒たったときの保存。 */
  const saveUnlessHeld = useCallback(() => {
    if (!isHeld()) void saveNow()
  }, [isHeld, saveNow])

  // 画面を離れる前の保存：記録と処方の両方（処方の面は見えていなくても保存を続ける。prescriptions-ui.md 2.1節）。
  // 病名は下書きを持たないので保存できない。入れかけ・結果の分からない確定があれば、それを知らせる（diseases-ui.md 7節・7.1・9節）。
  const saveBoth = useCallback(async (): Promise<ExamFlushResult> => {
    const record = await saveNow()
    const rx = rxFlush.current === null ? true : await rxFlush.current()
    const lab = labFlush.current === null ? true : await labFlush.current()
    const nr = nrFlush.current === null ? true : await nrFlush.current()
    const dx = dxDirtyRef.current
    const guide = guideDirtyRef.current
    // 1つだけでなく全部を返す：知らせに書かれていない入力が、［入力を捨てて移る］で一緒に消えないようにする（PR #656 の臨床安全の推奨2。#658）。
    // 結果が分からないものを先頭にする（先に確かめる操作の案内を読ませる）。
    const left: ExamLeft[] = []
    // 記録の結果が分からない間は、記録を「保存できなかった」に数えない（確定が分からない間は保存を送らないので、saveNow はいつも false。#1521）
    const finalizeUnknown = blockRef.current?.kind === 'unknown-finalize'
    const recordUnknown = !finalizeUnknown && !record && saveUnknownRef.current !== null
    const ordersFailed = !rx || !lab || !nr
    if (finalizeUnknown) left.push('finalize-unknown')
    if (dx === 'unknown') left.push('disease-unknown')
    if (guide === 'unknown') left.push('guide-unknown')
    if (rxUnknownRef.current) left.push('prescription-unknown')
    if (recordUnknown) left.push('record-unknown')
    if (finalizeUnknown || recordUnknown) {
      if (ordersFailed) left.push('orders-unsaved')
    } else if (!record || ordersFailed) left.push('unsaved')
    if (rxUnpickedRef.current) left.push('prescription-unpicked')
    if (keptRef.current.some((k) => k.kind === 'input')) left.push('kept-input')
    if (keptRef.current.some((k) => k.kind === 'choice')) left.push('kept-choice')
    if (dx === 'input') left.push('disease-input')
    if (guide === 'input') left.push('guide-input')
    if (addendaDirtyNow.current.size > 0) left.push('addendum-input')
    return left
  }, [saveNow, addendaDirtyNow])

  useEffect(() => {
    registerFlush(saveBoth)
    return () => registerFlush(null)
  }, [registerFlush, saveBoth])

  // 既往歴などを記録した・やめたら、戻さなかった理由は事実と合わなくなるので捨てる（UI-4-7。#1386）
  if (notRevertedTexts.some((t) => t === message) && (backgroundInput === 'none' || message !== notRevertedFor(backgroundInput))) setMessage(null)
  // 処方を作れたかが分かったら、「分かっていません」の理由も捨てる（保存できなかった入力などの理由は残す。#1507）
  if (message !== null && !rxUnknown && withoutPrescriptionUnknown(message) !== message) dropFromMessage(withoutPrescriptionUnknown)
  // 保存できなかった入力がどの面にもなくなったら、「保存できなかった入力があります」の理由も捨てる（この描き直しで「保存しました」が出る）。
  // 断られて書けなくなった入力（block・kept）は、保存できていないので残す
  const inputLeft = unsaved || block !== null || kept.length > 0 || rxInputLeft || labInputLeft || nrInputLeft
  // 入力はないのに面が止まっていて保存を断った（一覧が別の患者のものだった、など）ときの理由も同じ文なので、残っていた入力がなくなったときにだけ捨てる
  const [inputWasLeft, setInputWasLeft] = useState(inputLeft)
  if (inputWasLeft !== inputLeft) setInputWasLeft(inputLeft)
  const inputSettled = inputWasLeft && !inputLeft
  if (message !== null && !inputLeft && (inputSettled || message !== notRevertedForUnsaved) && withoutUnsavedInput(message) !== message) dropFromMessage(withoutUnsavedInput)
  // 記録を保存できたか・確定できたかが分かったら、出したままの「分かりません」の理由も捨てる（#1521）
  const recordNow: RecordNow = { save: saveUnknown === null ? 'settled' : block?.kind === 'conflict' ? 'conflict' : 'open', finalizeUnknown: block?.kind === 'unknown-finalize' }
  if (message !== null && withoutRecordUnknown(message, recordNow) !== message) dropFromMessage((text) => withoutRecordUnknown(text, recordNow))
  /** 保存できたか分からないまま離れようとしたときの、記録の今（保存を待った後に読むので、写しから作る）。 */
  const afterSaveUnknown = (): AfterSaveUnknown => {
    const now = blockRef.current
    return { noResponse: saveUnknownRef.current?.noResponse === true, now: now === null ? 'open' : now.kind === 'conflict' ? 'conflict' : 'stopped' }
  }
  const backgroundInputNow = useRef(backgroundInput)
  useLayoutEffect(() => {
    backgroundInputNow.current = backgroundInput
  }, [backgroundInput])

  // 自動の保存：最後の入力から3秒たったとき（14.6節）。読むだけのとき・確定の確かめの間・破棄の窓を開いている間（record-corrections.md 16.6）は止める。
  const discarding = discardOpen !== null
  useEffect(() => {
    if (!dirty || block !== null || confirm !== null || discarding) return
    const timer = window.setTimeout(() => {
      const denied = deniedAt.current
      if (denied === null || denied.form !== form || denied.reason !== reasonInput || denied.clinical !== clinicalInput) saveUnlessHeld()
    }, autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [form, reasonInput, clinicalInput, dirty, block, confirm, discarding, saveUnlessHeld])

  // 引用できるのは、診察を始めた受付で、自分の下書きを書いているときだけ（読むだけのときはボタンを出さない。14.3）。
  const canQuote =
    encounter !== null &&
    records !== null &&
    draft !== null &&
    block === null &&
    encounter.status !== 'cancelled' &&
    !isBeforeExamination(encounter.status) &&
    (draft.recordId !== null || records.finalizedVersions.length === 0 || composingNew)
  const { state: candidates, loadLabDay } = useQuotationCandidates(
    { recordId: canQuote ? draft.recordId : null, patientId: patient.patientId, encounterId, accessReason },
    quoteReload,
  )
  /** 確定へ進む間と、確定できた後の読み直しが終わるまで：引用も受け付けない（確定された版に入らないまま消えるため。#1138）。 */
  const quotePaused = toConfirm || draftStale
  const addQuote = (values: readonly QuotedValue[], replaces: readonly string[]) => {
    if (quotePaused) return
    const asked = new Set(pendingRef.current.adds.flatMap((a) => a.values.map((v) => v.sourceId)))
    if (values.length === 0 || values.some((v) => asked.has(v.sourceId))) return
    setQuoteNotice(null)
    setQuoteStatus('')
    changePending((now) => ({ ...now, adds: [...now.adds, { values, replaces, state: 'sending' }] }))
    void saveNow()
  }
  const removeQuote = async (group: QuotationGroup, index: number) => {
    setQuoteNotice(null)
    setQuoteStatus('')
    changePending((now) => ({ ...now, removes: [...now.removes, ...group.map((q) => q.sourceId)] }))
    if (!(await saveNow()) || !alive.current) return
    setQuoteStatus(`引用を外しました：${valueText(group)}`)
    // フォーカスは次の行の［外す］へ、なければ O の文へ（14.2）。
    window.setTimeout(() => {
      const box = objectiveBoxRef.current
      const rows = box?.querySelectorAll<HTMLElement>('button[data-remove]')
      ;(rows?.[index] ?? box?.querySelector<HTMLElement>('textarea'))?.focus()
    }, 0)
  }
  const closeConfirm = () => {
    const stopped = confirm !== null && countStates(groupQuotations(confirm.quotations)).changed > 0
    setConfirm(null)
    // 出所が変わって確定できなかったときは、当たった行の操作へ移す（14.6）。窓がフォーカスを元に戻した後に動かす。
    if (stopped) window.setTimeout(focusStoppedRow, 0)
  }

  const doStart = async () => {
    if (encounter === null) return
    try {
      const r = await startExamination(encounterId, patient.patientId)
      if (!r.ok) {
        if (r.problem.type === 'encounter-cancelled') setBlock({ kind: 'cancelled' })
        else if (r.problem.type === 'record-context-mismatch') setBlock({ kind: 'mismatch' })
        else setMessage('診察を始められませんでした。受付一覧から開き直してください。')
        return
      }
      // 始めると、戻す先・状態の番号もサーバーで変わる（「受付済み」から始めれば戻す先ができ、「予診済み」から始めれば戻す先が変わる）。
      // 前の読みの revert と番号を残すと、［状態を戻す］が出ない・窓が誤った戻す先で開くので、読み直すまでは出さず、1件の受付を読み直す（PR #924 の M1）
      setEncounter({ ...encounter, status: r.value.status, revert: null, statusSequence: null })
      void rereadEncounter()
      if (!r.value.startedNow && r.value.startedBy !== null && r.value.startedAt !== null) {
        setStartInfo(`この受付は、${staffName(r.value.startedBy)} 医師が ${formatTime(r.value.startedAt)} に診察を始めています。`)
      }
      window.setTimeout(() => firstFieldRef.current?.focus(), 0)
    } catch (error) {
      setMessage(failure(error, '診察を始められませんでした'))
    }
  }

  // 受付済みの受付を開いたら、フォーカスを［診察を始める］に置く（14.6節）。下書きを読み終えて段が描かれてから。
  const ready = draft !== null
  // この受付の記録を開けた：ロックで消えたことの知らせは役目を終える（14.6.1 の5）
  useEffect(() => {
    if (ready) watchRef.current?.shown(encounterId)
  }, [ready, encounterId])
  const beforeExamination = encounter !== null && isBeforeExamination(encounter.status) // 予診済みも「診察を始める前」（preinterview.md 6.6）
  // 状態を戻して開き直したときは、完了の知らせ（残るものを含む）まで記録の面を動かし、知らせにフォーカスを置く（UI-4-7。PR #924 の画面の確認の M4）。
  // ［診察を始める］へ置くと、記録の面がそこまでスクロールして知らせが面の外に出る。知らせの次の Tab で［診察を始める］に進める。
  const showReopenNotice = reopenNotice !== null && reopenNotice !== ''
  const reopenNoticeRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    // 文書を書く画面から戻ったときは、「文書」の面がフォーカスを受け持つ。［記録の下書き］の一覧から開いたときは、下の効果が受け持つ
    if (!ready || cameFromDocument || arrived !== null) return
    if (showReopenNotice) {
      revealBelowHeader(reopenNoticeRef.current)
      reopenNoticeRef.current?.focus({ preventScroll: true })
      return
    }
    if (beforeExamination) startRef.current?.focus()
  }, [ready, beforeExamination, showReopenNotice, cameFromDocument, arrived])
  // ［記録の下書き］の一覧から開いた：記録の面の見出し、追記ならその下書きの見出しへ（患者が替わった直後の打鍵を記録に入れない。12.6）
  useLayoutEffect(() => {
    if (!ready || arrived === null) return
    const addendum = arrived.addendum === null ? null : document.querySelector<HTMLElement>(`[data-addendum-heading="${CSS.escape(arrived.addendum)}"]`)
    if (addendum !== null) revealBelowHeader(addendum)
    ;(addendum ?? recordHeadRef.current)?.focus({ preventScroll: true })
  }, [ready, arrived])

  /**
   * ［内容を確かめて確定する］［下書きを破棄する］の押下を受けてよいか。替わった下書きの確定・破棄の窓を、替わったことの知らせを読む前に開かない（HZ-104・HZ-187）。
   * 応答は1回の押下の途中でも返る（ボタンを押し下げた時点で、書いていた欄を離れたときの保存が始まる）ので、押した時点でなく、押し始めたときの下書きと比べる。
   */
  const startPress = () => {
    pressedDraft.current = draftRef.current?.opened ?? null
  }
  const takePress = (clicks: number): boolean => {
    const from = pressedDraft.current
    pressedDraft.current = null
    if (clicks <= 1 && (clicks === 0 || from === null || from === draftRef.current?.opened)) return true // キーボードの操作は clicks が0
    // 2度押しの2回目など：窓を開かず、知らせも消さない。押したことでボタンに移ったフォーカスは、残した入力に戻す
    if (keptRef.current.length > 0) setReplacedView({ focus: true })
    return false
  }
  /**
   * 診療の日時が読めないまま送ろうとされたら、欄の下に誤りを出して違う欄へ移る（面も送られる。UI-6-9）。読めないなら true。
   * 欄を離れたときの保存・自動の保存では移さない（書いている所からフォーカスを奪わない）。
   */
  const showWrongClinical = (): boolean => {
    if (clinicalRef.current === null || fromClinicInputValue(readClinical(clinicalRef.current) ?? '') !== null) return false
    setClinicalTries((n) => n + 1)
    return true
  }
  /** ［下書きを保存する］。取り込みの知らせは、その後に改めて押して保存できたら消す（きっかけになった押しと、その保存し直しでは消さない）。 */
  const pressSave = async () => {
    showWrongClinical()
    const mergesBefore = merges.current
    if ((await saveDraftNow()) !== null && merges.current === mergesBefore) changeMergeView(null)
  }
  const pressFinalize = (clicks: number) => {
    if (toConfirmRef.current) return // もう進んでいる（窓は1つだけ開く）
    if (!takePress(clicks) || !pressGuard.takes(clicks)) return
    // 確定の準備を始めると欄が使えなくなりフォーカスを移せないので、読めない日時はここで止める
    if (showWrongClinical()) {
      setClinicalMessage('診療の日時を正しく入れてください')
      return
    }
    void openConfirm()
  }
  const pressDiscard = (clicks: number) => {
    if (draft !== null && takePress(clicks) && pressGuard.takes(clicks)) setDiscardOpen({ target: draft, merges: merges.current, sending: false, error: null })
  }
  const openConfirm = async () => {
    const mayOpen = windowGate()
    setMessage(null)
    setFinalizedNotice(null)
    // 窓に出す内容と確定の revision を同じ保存の結果から取るので、押してから窓が開くまでは書けなくする（#1138）
    toConfirmRef.current = true
    setToConfirm(true)
    try {
      // 保存していない変更があれば先に保存し、保存できた内容（その revision）で確かめさせる（NFR-022 の1、UI-5-2）。
      const pressed = draftRef.current?.opened
      const refusedBefore = refusals.current
      const mergesBefore = merges.current
      const d = await saveDraftNow()
      // 別の画面の保存と重なった：取り込んだ内容・選ぶ欄を読む前に、確定の窓で覆わない（#1598）
      if (alive.current && draftRef.current?.opened === pressed && merges.current !== mergesBefore) {
        stopFor('finalize')
        return
      }
      if (d === null || d.recordId === null) return
      // 待つ間に別の下書きへ替わった（2度押しの2回目など）：替わったことの知らせを、押したときに見ていない下書きの窓で覆わない（HZ-104）
      if (d.opened !== pressed) return
      // 保存を待つあいだに依頼を書き始めた：窓を開かない（止まる理由は確定の帯に出ている。HZ-511）
      if (nrOpenRef.current) return
      // 待つ間に離れようとした・ほかの窓が出た：確定の窓を開かない（UI-5-11。#1296）
      // 引用が断られた：入っていないことの知らせを、窓で覆わない（#1508）
      if (!mayOpen() || refusals.current !== refusedBefore) {
        setPaneMessage({ text: notProceeded(d.versionNumber > 1 ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する'), ofSave: false, held: true })
        return
      }
      const next: Confirm = {
        recordId: d.recordId,
        revision: d.revision,
        attemptNumber: d.attemptNumber,
        soap: d.saved,
        clinicalAt: d.clinicalAt,
        requestId: newRequestId(),
        phase: 'confirm',
        versionNumber: d.versionNumber,
        reason: d.savedReason,
        rewriteOf: d.rewriteOf,
        quotations: d.quotations,
        stop: null,
      }
      changeMergeView(null) // 確かめる内容は窓に全部出る
      // 窓を開くのと同じ描き直しで外す（窓を開いている間は confirm が欄を止める）
      flushSync(() => {
        setConfirm(next)
        setToConfirm(false)
      })
    } finally {
      // 進めなかったときは、また書ける
      toConfirmRef.current = false
      setToConfirm(false)
    }
  }

  const sendFinalize = async (c: Confirm) => {
    /** 前に送った確定の結果が分からず、同じ要求で確かめ直している（前の確定は終わっていることがある）。 */
    const rechecking = c.phase === 'unknown'
    setConfirm({ ...c, phase: 'sending', stop: null })
    /** 確定できたか分からない（まま）。同じ requestId・同じ revision で送り直すだけにする（ADR-0012）。処理の途中を「下書き」と読ませないよう、自動では読み直さない（#1521）。 */
    const stillUnknown = () => {
      setUnknownFinalize({ ...c, phase: 'unknown' })
      setConfirm({ ...c, phase: 'unknown' })
      setBlock({ kind: 'unknown-finalize' })
    }
    let r: Awaited<ReturnType<typeof finalizeRecord>>
    try {
      r = await finalizeRecord(c.recordId, { requestId: c.requestId, patientId: patient.patientId, encounterId, versionNumber: c.versionNumber, attemptNumber: c.attemptNumber, expectedRevision: c.revision })
    } catch (error) {
      if (!alive.current) return
      const refused = error instanceof ForbiddenError || error instanceof UnauthorizedError
      if (refused) failure(error, finalizeFailedText) // 確かめ直しでも、ログイン・ロックを先に確かめる（UI-6-6）
      if (!refused || rechecking) return stillUnknown()
      setConfirm(null)
      if (error instanceof ForbiddenError) setPaneMessage({ text: finalizeForbidden, ofSave: false, reveal: true })
      return
    }
    // 答えを待つ間に画面が消えた（ロック・別の患者など）：続きの要求を送らない
    if (!alive.current) return
    if (r.ok) {
      // 確定の成功を受けた時点で［入れる前に戻す］の控えを捨てる（読み直しを待つ間に、確定した文と画面を食い違わせない。HZ-104）。
      setTemplateUndo(null)
      setDraftStale(true)
      setUnknownFinalize(null)
      setConfirm(null)
      setBlock(null)
      setComposingNew(false)
      settleDraft(c)
      const { versionId, versionNumber } = r.value
      const at = formatTime(r.value.finalizedAt)
      const doneLine =
        versionNumber > 1 ? `訂正を確定しました（${at}）。第${versionNumber - 1}版は［古い版を見る］で読めます` : `確定しました（${at}）。受付の状態：${statusLabels[r.value.encounterStatus]}`
      // 残る下書きが出たら、替わったことを完了の知らせに続けて書く（確定した下書きの続きと読ませない。12.6）
      const tellDone = (now = '') => {
        setFinalizedNotice(`${doneLine}${now}`)
        setRecordFinalized(`${doneLine}${now}`)
      }
      // 確かめ直しの 200 は、前の確定が終わっていたことの答え。その後に別の画面で取消・訂正されていることがあるので、読み直すまで完了と書かない（#1521）
      const landed = `${versionNumber > 1 ? '訂正の' : ''}確定は終わっていました（${at}）。`
      if (rechecking) setFinalizedNotice({ told: `${landed}今の状態を読み込んでいます…`, kind: 'info' })
      else tellDone()
      examDocuments.reloadCounts()
      const all = await loadAll()
      const next = pickDraft(all)
      const nowOpen = next === undefined || encounter === null ? '' : `。${nowOpenText(next, c.versionNumber)}`
      if (rechecking) {
        const now = all?.finalizedVersions.filter((v) => v.recordId === c.recordId).at(-1)
        const changed = now === undefined ? null : now.voiding !== null ? '取消されて' : now.versionId !== versionId ? '訂正されて' : ''
        if (changed === '') tellDone(nowOpen)
        else
          setFinalizedNotice({
            told: changed === null ? `${landed}その後に取消・訂正されていないかは、確かめられていません。［受付一覧に戻る］を押し、この受付を開き直して確かめてください。` : `${landed}その後、この記録は${changed}います。下で確かめてください。${next === undefined ? '' : nowOpenText(next, c.versionNumber)}`,
            kind: 'warning',
          })
        if (all !== null && encounter !== null) takeDraft(next, encounter.acceptedAt, true)
        // 待つ間にほかの所へ移っていれば動かさない。完了でない知らせは、読ませるためにフォーカスを残す
        if (changed === '' && (focusIsLost() || voidedRef.current?.contains(document.activeElement) === true)) window.setTimeout(() => backRef.current?.focus(), 0)
        return
      }
      if (all !== null && encounter !== null) takeDraft(next, encounter.acceptedAt, true)
      if (nowOpen !== '') tellDone(nowOpen)
      window.setTimeout(() => backRef.current?.focus(), 0)
      return
    }
    const p = r.problem
    if (p.type === 'quotation-source-changed' || p.type === 'quotation-source-not-of-patient' || p.type === 'quotation-source-unreadable') {
      // 引用が原因で何も確定していない（14.6）。窓を開いたまま知らせ、入力は残す。
      setUnknownFinalize(null)
      if (block?.kind === 'unknown-finalize') setBlock(null)
      const quotations = p.type === 'quotation-source-changed' ? applyChangedStates(c.quotations, p.body) : c.quotations
      const { changed } = countStates(groupQuotations(quotations))
      const text =
        p.type === 'quotation-source-changed'
          ? `確定できませんでした。引用した値のうち ${changed}件の出所が、引用の後に変わりました。印の付いた引用を外すか、今の値で引用し直してから、もう一度確定してください。入力は残っています。`
          : p.type === 'quotation-source-unreadable'
            ? '確定できませんでした。検査結果を読めないため、引用した値が今の値かを確かめられませんでした。入力は残っています。しばらくしてから、もう一度確定してください。検査結果の引用を外せば確定できます。'
            : '確定できませんでした：引用した値に、開いている患者の値でないものがあります。入力は残っています。画面を開き直してから、引用を確かめてください。'
      setDraft((now) => (now === null || now.recordId !== c.recordId ? now : { ...now, quotations }))
      setConfirm({ ...c, phase: 'confirm', quotations, stop: { text, retry: p.type === 'quotation-source-unreadable' } })
      setQuoteReload((n) => n + 1)
      return
    }
    if (p.status >= 500 || (rechecking && !notFinalizedTypes.has(p.type))) return stillUnknown()
    setUnknownFinalize(null)
    setConfirm(null)
    if (block?.kind === 'unknown-finalize') setBlock(null)
    if (p.type === 'draft-revision-conflict') {
      setMessage(null)
      if ((await onProblem(p, finalizeFailedText)) !== null) {
        stopFor('finalize')
        void saveDraftNow(true) // 残った入力があれば、1回だけ保存し直す
      }
    } else if (p.type === 'clinical-at-outside-service-date') {
      setClinicalMessage('診療の日時が受付の日と違うため、確定できませんでした。日付を直してから確定してください。')
    } else if (p.type === 'all-fields-empty') {
      setMessage('4つの欄がすべて空のため、確定できませんでした。')
    } else if (p.type === 'correction-reason-required') {
      setMessage('訂正の理由が空のため、確定できませんでした。何を、なぜ直したかを入れてください。')
    } else if (p.type === 'open-prescription-drafts' || p.type === 'open-order-drafts') {
      // どの種類の下書きで止まったかは、応答の kinds で決める（原因でない種類を案内しない。lab-orders-and-nutrition-requests.md 14.6）。
      // 件数と、誰の下書きかは、面の一覧を読み直して出す（lab-orders-ui.md 4.8節）。
      setMessage(
        p.type === 'open-prescription-drafts' && !(Array.isArray(p.body.kinds) && p.body.kinds.some((k) => k !== 'prescription'))
          ? `処方の下書きが ${typeof p.body.count === 'number' ? p.body.count : ''} 件あります。処方を確定するか破棄してから、記録を確定してください。`
          : openDraftsText(p.body),
      )
      setLabReload((n) => n + 1)
      setNrReload((n) => n + 1)
    } else {
      await onProblem(p, finalizeFailedText)
    }
  }

  // ---- 訂正・取消・破棄・書き直し（#422。record-corrections.md 16.4〜16.7） ----

  /** 書き手でない・取消した記録など、訂正・取消・書き直しの 409・403 を、職員に見せる文にする。 */
  const correctionProblemText = (type: string, what: string): string => {
    switch (type) {
      case 'not-record-author':
        return `${what}。この記録を書いた医師だけが、訂正・取消・書き直しをできます。`
      case 'record-voided':
      case 'record-already-voided':
        return `${what}。この記録は既に取消されています。`
      case 'version-not-latest':
        return `${what}。この記録には、画面で見ている版より新しい版があります（別の画面で訂正した可能性があります）。一覧を読み直しました。`
      case 'open-draft-exists':
        return `${what}。この記録には確定していない下書きがあります。先に確定するか破棄してください。`
      case 'record-context-mismatch':
        return 'この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。'
      case 'rewrite-source-already-rewritten':
        return `${what}。この取消は既に書き直されています。`
      case 'rewrite-service-date-mismatch':
        return `${what}。写す元の記録の診療日と、この受付の診療日が違います。別の日の受付には書き直せません。`
      case 'rewrite-same-patient':
        return `${what}。同じ患者の記録は、取消からでなく訂正で直してください。`
      case 'rewrite-source-is-rewrite':
        return `${what}。書き直しの記録の取消は写す元にできません。元の取消から写してください。`
      case 'rewrite-source-not-voided':
        return `${what}。取消していない記録は写せません。`
      default:
        return `${what}。受付一覧から開き直して、もう一度試してください。`
    }
  }

  /**
   * 読み直して、残っている自分の下書きを開く。待つ間に書き始めた・まだ保存できていない文は、画面に残してから替える（残したら true）。
   * wanted：この操作で作った下書きの記録。それ以外の下書きが開いたら、別の画面のものとして扱う。
   */
  const reloadAndTake = async (wanted: string | null = null): Promise<boolean> => {
    for (;;) {
      // 待つ間に書いた文の保存が途中：終わった後の一覧で決める（保存できた文を「保存できなかった」と書かない）
      while (saving.current !== null) await saving.current
      const before = draftRef.current
      const all = await loadAll()
      if (!alive.current) return false
      const now = draftRef.current
      // 読む間に保存が始まった・終わったら、届いた一覧は保存の前のもの。それで替えると、保存できた文が知らせなしに欄から消える（#1201、HZ-110）
      if (all !== null && (saving.current !== null || before?.opened !== now?.opened || before?.recordId !== now?.recordId || before?.revision !== now?.revision)) continue
      // この操作で作った下書きがあればそれ。なければ、出していた下書き
      const mine = all?.myDrafts.find((d) => d.recordId === wanted) ?? pickDraft(all)
      if (mine !== undefined && now !== null && sameDraft(mine, now) && mine.revision === now.revision) return false // 欄に出ている下書きのまま
      const left = keepInput(null, true)
      if (all !== null && encounter !== null) takeDraft(mine, encounter.acceptedAt, mine?.recordId !== wanted)
      return left
    }
  }

  const doStartCorrection = async (v: FinalizedVersion) => {
    setMessage(null)
    setFinalizedNotice(null)
    setCorrecting(true)
    try {
      const r = await startCorrection(v.recordId, { requestId: newRequestId(), patientId: patient.patientId, encounterId, baseVersionId: v.versionId })
      if (!r.ok) {
        if (r.problem.type === 'record-context-mismatch') setBlock({ kind: 'mismatch' })
        else setMessage(correctionProblemText(r.problem.type, '訂正を始められませんでした'))
        await reloadAndTake()
        return
      }
      draftsChanged.current?.()
      if (!(await reloadAndTake(v.recordId))) window.setTimeout(() => firstFieldRef.current?.focus(), 0)
    } catch (error) {
      setMessage(failure(error, '訂正を始められませんでした'))
    } finally {
      setCorrecting(false)
    }
  }

  const sendVoid = async (reason: string) => {
    if (voidTarget === null) return
    const t = voidTarget
    setVoidTarget({ ...t, sending: true, error: null })
    try {
      const r = await voidRecord(t.version.recordId, { requestId: t.requestId, patientId: patient.patientId, encounterId, versionId: t.version.versionId, reason })
      if (!r.ok) {
        if (r.problem.type === 'record-context-mismatch') {
          setVoidTarget(null)
          setBlock({ kind: 'mismatch' })
          return
        }
        if (r.problem.status === 400) {
          setVoidTarget({ ...t, sending: false, error: '取消の理由を入れてください（500文字まで）。' })
          return
        }
        setVoidTarget(null)
        if (r.problem.type === 'record-has-live-addenda') {
          // AD-5：取消した記録の下に有効な追記を残さない（サーバーと DB が止める）。追記ごとの書き手と状態を、押した元の記録のカードの中に出す。
          const live = liveAddendaOf(r.problem.body)
          setAddendaBlock({ recordId: t.version.recordId, text: liveAddendaText(live.map((a) => liveAddendumWho(staffName(a.author), a.status))) })
        } else {
          setMessage(correctionProblemText(r.problem.type, '取消できませんでした'))
        }
        await reloadAndTake()
        return
      }
      setVoidTarget(null)
      setVersionsOf(null) // 開いていた版の一覧は取消の前の状態なので閉じる
      // 取消は書き直しではないことと、この受付に残る処方を知らせる（11節の「取消を書き直しと思い込む」、10節の4、16.5）。
      // 残る処方は、窓を開いたときの件数でなく、取消の後に読み直した一覧で数える（prescriptions-ui.md 14.13）。
      if (canPrescribe) await rereadRx()
      setFinalizedNotice({
        done: `記録${t.index + 1}を取消しました（${formatTime(r.value.voidedAt)}）。正しい患者への書き直しはまだです。書き直すときは、正しい患者の同じ日の受付を開き、［取消した記録を写して書き直す］を押してください。`,
        allVoided: r.value.encounterRecordsAllVoided,
        billed: r.value.encounterStatus === 'awaiting_billing' || r.value.encounterStatus === 'settled',
      })
      await reloadAndTake()
      // 知らせは記録の面の先頭に出る。［取消にする］を押した所は記録の面の下の方なので、知らせまで面を送る（UI-4-7）。
      // 処方が残る（読めない）ときは、することの文とボタンの全体を見せ、フォーカスをボタンに置く。残らなければ［受付一覧に戻る］（16.5）
      window.setTimeout(() => {
        revealBelowHeader(voidedRef.current)
        if (leftRxButtonRef.current === null) {
          backRef.current?.focus()
          return
        }
        leftRxRef.current?.scrollIntoView?.({ block: 'nearest' })
        leftRxButtonRef.current.focus({ preventScroll: true })
      }, 0)
    } catch (error) {
      setVoidTarget(null)
      setMessage(failure(error, '取消できませんでした'))
    }
  }

  /**
   * 破棄が終わったと分かった後の画面（at は破棄の時刻。応答を受け取れず、読み直して分かったときは null）。
   * 読み直しを待つ間に書かれた文が破棄した記録へ向かわず、読み直しで消えもしないよう、先に空の下書きに替える（#1173）。
   */
  const showDiscarded = (card: Draft, at: string | null): string => {
    const time = at === null ? '' : `（${formatTime(at)}）`
    const text =
      card.versionNumber > 1
        ? `訂正の下書きを破棄しました${time}。記録は第${card.versionNumber - 1}版のままです。`
        : card.rewriteOf !== null
          ? `書き直しの下書きを破棄しました${time}。写した元の取消は、もう一度書き直しの候補に出ます。`
          : `下書きを破棄しました${time}。`
    setDiscardOpen(null)
    setComposingNew(false)
    setFinalizedNotice(text)
    settleDraft(card)
    setReplacedView({ focus: false, done: true }) // 窓を開いたボタンは消える。フォーカスを body に落とさず、知らせへ移す（UI-7-6）
    if (encounter !== null) takeDraft(undefined, encounter.acceptedAt)
    return text
  }
  /** done：出してある「破棄しました」の知らせ。別の下書きを開いたら、そのことを続けて書く（破棄できずに残った下書きと読み違えないように。#1201）。 */
  const reloadAfterDiscard = async (card: Draft, done: string): Promise<void> => {
    const another = pickDraft(await loadAll())
    // 残っている別の下書きを開くのは、待つ間に何も書かれていないときだけ
    const untouched = saving.current === null && draftRef.current?.recordId === null && sameSoap(formRef.current, emptySoap) && clinicalRef.current === null && !hasPending(pendingRef.current)
    if (another === undefined || encounter === null || !untouched) return
    takeDraft(another, encounter.acceptedAt, true)
    setFinalizedNotice(`${done}${nowOpenText(another, card.versionNumber)}`)
    setReplacedView({ focus: false, done: true })
  }
  /** 破棄の応答が分からないとき、記録を読み直して確かめる。読めなければ unknown（画面は閉じない）。 */
  const discardOutcome = async (card: Draft): Promise<'discarded' | 'finalized' | 'live' | 'unknown'> => {
    if (!alive.current) return 'unknown'
    const r = await withReason((reason) => fetchRecords(encounterId, reason)).catch(() => null)
    if (r === null || !r.ok || r.value.patientId !== patient.patientId || r.value.encounterId !== encounterId) return 'unknown'
    if (r.value.myDrafts.some((m) => sameDraft(m, card))) return 'live'
    return r.value.finalizedVersions.some((v) => v.recordId === card.recordId && v.versionNumber >= card.versionNumber) ? 'finalized' : 'discarded'
  }

  const sendDiscard = async (reason: string) => {
    if (discardOpen === null) return
    const { target, merges: seenMerges } = discardOpen
    // 保存を待つ間から、［やめる］と二度押しを受けない（待った後に破棄を送るため）
    setDiscardOpen({ target, merges: seenMerges, sending: true, error: null })
    // 保存の途中なら終わるのを待ち、その revision をカードの値として使う（16.6）。
    while (saving.current !== null) await saving.current
    if (!alive.current) return // 待つ間に画面が消えた：次にログインした人の操作として送らない（#1201）
    // 前の知らせを残すと、「破棄しました」（前の下書き）と「破棄できませんでした」（この下書き）が並ぶ（確定・訂正の操作と同じく先に消す）
    setFinalizedNotice(null)
    const card = draftRef.current
    // 破棄するのは、窓を開いたときの下書きだけ。窓を開いてから・保存を待つ間に替わっていたら、何も送らずに知らせる（HZ-187）。
    if (card === null || card.opened !== target.opened || card.recordId === null) {
      setDiscardOpen(null)
      if (card?.opened === target.opened) {
        // 前の破棄がサーバーでは終わっていて、画面の文を新しい記録に保存し直せなかった
        setSaveFailure(`この下書きは既に破棄されています。画面の文は、まだ保存できていません。残すときは［下書きを保存する］を押してください。`)
        return
      }
      // 欄には別の下書きが出ていることがあるので、「この下書き」と書かない
      const how = replacedDraft.current?.opened === target.opened ? replacedDraft.current.how : null
      const why = how === null ? '別のものに替わりました。' : `既に${how}されていました（別の画面で${how}した可能性があります）。`
      setMessage(`破棄しようとした下書きは、${why}今の操作では何も破棄していません。${card !== null && card.recordId !== null ? nowOpenText(card, target.versionNumber) : ''}`)
      return
    }
    // 窓を開いた後・保存を待つ間に、別の画面の保存と重なった：読んでいない内容を破棄しない（#1598）
    if (merges.current !== seenMerges) {
      setDiscardOpen(null)
      stopFor('discard')
      return
    }
    setMessage(null)
    // 破棄の結果が分かるまで、保存（自動の保存・画面を離れる前の保存）を待たせる。待った保存は、替わった後の下書きを読む（#1173）。
    let release = () => {}
    const hold = new Promise<null>((resolve) => {
      release = () => {
        if (saving.current === hold) saving.current = null
        resolve(null)
      }
    })
    saving.current = hold
    const done = async (at: string | null) => {
      const text = showDiscarded(card, at)
      release()
      await reloadAfterDiscard(card, text)
    }
    /** 結果が分からない：終わっていれば破棄できたときと同じにする。そうでなければ、入力を残して notDone を出す。 */
    const settleUnknown = async (notDone: string) => {
      const outcome = await discardOutcome(card)
      if (outcome === 'discarded') {
        await done(null)
        return
      }
      setDiscardOpen(null)
      if (outcome === 'finalized') {
        const text = 'この記録は、既に確定されています（別の画面で確定した可能性があります）。'
        setMessage(text)
        const all = await loadAll()
        keepInput('確定') // 読み直しを待つ間に書いた分も残す
        const next = pickDraft(all)
        if (all !== null && encounter !== null) takeDraft(next, encounter.acceptedAt, true)
        setMessage(`${text}${next === undefined ? '' : nowOpenText(next, card.versionNumber)}`)
        return
      }
      unknownDiscard.current = card // 要求が遅れて届いて破棄されることもある
      // 読み直せなかったときは、サーバーでは破棄が終わっていることがあるので、「できませんでした」と言い切らない
      const unsure = '破棄できたかどうか確かめられませんでした。画面の文は残っています。破棄するときは、通信を確かめてから、もう一度［下書きを破棄する］を押してください。'
      unknownDiscardText.current = outcome === 'unknown' ? unsure : null
      setMessage(outcome === 'unknown' ? unsure : notDone)
    }
    try {
      const r = await discardDraft(card.recordId, {
        patientId: patient.patientId,
        encounterId,
        versionNumber: card.versionNumber,
        attemptNumber: card.attemptNumber,
        expectedRevision: card.revision,
        reason,
      })
      if (!r.ok) {
        if (r.problem.status === 400) {
          setDiscardOpen({ target, merges: seenMerges, sending: false, error: '破棄の理由を入れてください（500文字まで）。' })
          return
        }
        if (r.problem.status >= 500 || r.problem.type === 'commit-outcome-unknown') {
          await settleUnknown(correctionProblemText(r.problem.type, '破棄できませんでした'))
          return
        }
        setDiscardOpen(null)
        if (r.problem.type === 'draft-revision-conflict') {
          // 読み直せなかった・別の下書きに替わったときは、その知らせが出ている
          if ((await onProblem(r.problem, '破棄できませんでした')) !== null) {
            stopFor('discard')
            void saveDraftNow(true) // 残った入力があれば、1回だけ保存し直す（破棄の待ちを外した後に送られる）
          }
          return
        }
        if (r.problem.type === 'record-context-mismatch') {
          setBlock({ kind: 'mismatch' })
          return
        }
        setMessage(correctionProblemText(r.problem.type, '破棄できませんでした'))
        return
      }
      await done(r.value.discardedAt)
    } catch (error) {
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
        setDiscardOpen(null)
        setMessage(failure(error, '破棄できませんでした'))
      } else {
        await settleUnknown(failure(error, '破棄できませんでした'))
      }
    } finally {
      release()
    }
  }

  const copyForRewrite = async (sourceRecordId: string) => {
    setRewriteSending(true)
    setMessage(null)
    try {
      const r = await createRecord(encounterId, patient.patientId, rewriteRequestId.current, sourceRecordId)
      if (!r.ok) {
        setMessage(correctionProblemText(r.problem.type, '写せませんでした'))
        return
      }
      setRewriteOpen(false)
      setComposingNew(true)
      draftsChanged.current?.()
      // 待つ間に書いた文を残したときは、フォーカスを S の欄へ移さない（続けて打った文が、写した下書きに入る。[訂正する] と同じ。#1201）
      if (await reloadAndTake(r.value.recordId)) return
      // 写した文章の知らせを、上に留めた患者の帯の陰に入れずに見せてから、S の欄にフォーカスを置く（16.7）。
      window.setTimeout(() => {
        revealBelowHeader(rewriteNoticeRef.current)
        firstFieldRef.current?.focus({ preventScroll: true })
      }, 0)
    } catch (error) {
      setMessage(failure(error, '写せませんでした'))
    } finally {
      setRewriteSending(false)
    }
  }

  const startNewRecord = () => {
    setComposingNew(true)
    setFinalizedNotice(null)
    if (encounter !== null) takeDraft(undefined, encounter.acceptedAt)
    window.setTimeout(() => firstFieldRef.current?.focus(), 0)
  }

  // 見出しの行が2行に折れたとき（長い氏名・診療科・担当医の名前に［状態を戻す］が並んだとき）、増えた高さを指示の面から取り、
  // 記録の面（SOAP の欄。V-02）の高さを折れる前と同じに保つ（PR #924 の画面の確認の M3。知らせ A と同じ考え。1600px 未満の2段のときだけ）
  const headRef = useRef<HTMLElement>(null)
  const writeRef = useRef<HTMLDivElement>(null)
  const layoutReady = encounter !== null && records !== null && draft !== null && loadError === null
  /** 残す文を選ぶ間は、左右の文を見比べるので、指示の面を下限の高さにして記録の面を広げる（#1598。戻した受付の知らせと同じ割り当て）。 */
  const ordersRef = useRef<HTMLElement>(null)
  /** 指示の面を操作している間は、縮めるのも戻すのも待つ（U3。候補の一覧が動いて、別の薬を選ばせない）。 */
  const comparing = useHeldWhileIn(block?.kind === 'conflict', ordersRef)
  const noticeInColumn = encounter !== null && encounter.status === 'in_examination' && revertedNoticeOf(encounter) !== null
  // 診察終了以後で、記録の下書き（訂正の下書きを含む）がない：記録は読むだけなので、1600px 未満では指示の面を広くする（prescriptions-ui.md 14.3）
  const recordFinished =
    encounter !== null &&
    (encounter.status === 'examination_finished' || encounter.status === 'awaiting_billing' || encounter.status === 'settled') &&
    records !== null &&
    records.finalizedVersions.length > 0 &&
    draft !== null &&
    draft.recordId === null &&
    !composingNew
  useLayoutEffect(() => {
    const head = headRef.current
    const write = writeRef.current
    if (!layoutReady || head === null || write === null || typeof ResizeObserver === 'undefined') return
    const measure = () => {
      write.style.gridTemplateRows = (noticeInColumn || comparing ? null : compensatedWriteRows(head, write, quoteHeadExtra, recordFinished)) ?? ''
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(head)
    observer.observe(write)
    return () => observer.disconnect()
  }, [layoutReady, noticeInColumn, comparing, quoteHeadExtra, recordFinished])

  // 同じ受付に残る、自分のほかの下書き（いま出しているものは数えない）。受付一覧から開いたときは、もう1件に気づく道がこれだけになる（12.6）
  const moreDrafts = (records?.myDrafts ?? []).filter((d) => draft === null || !sameDraft(d, draft))
  // 開き直しを頼む文の行き先。前の日の受付は受付一覧にない。下書きが残っていなければ［記録の下書き］の一覧にもない
  const draftLeft = records === null || (draft !== null && draft.recordId !== null && !draftStale) || moreDrafts.length > 0 || records.myAddendumDrafts.length > 0
  const reopenPlace: ReopenPlace = !openedFromDrafts ? 'reception' : draftLeft ? 'drafts' : 'history'
  const reword = (text: string): string => reopenText(text, reopenPlace)

  // ---- 器（experience-design.md 5.2）：見出しの行 ／ 参照｜記録｜指示 の面 ／ 確定の帯。ページはスクロールさせず、面ごとにスクロールする ----
  const title = (
    <h2 id="exam-title" className={styles.title}>
      診察　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
    </h2>
  )

  const removeKept = (id: number) => {
    changeKept(keptRef.current.filter((k) => k.id !== id))
    // 押したボタンは窓ごと消える。フォーカスが body に落ちていたら、残りの入力、なければ S の欄（欄がなければ確定した記録か画面の見出し）へ移す（UI-7-6）。
    window.setTimeout(() => {
      if (document.activeElement !== null && document.activeElement !== document.body) return
      ;(keptBoxRef.current ?? firstFieldRef.current ?? finalizedTitleRef.current ?? errorTitleRef.current)?.focus()
    }, 0)
  }
  /** ［選んだ内容で書き続ける］：選んだ文を欄に入れ、選ばなかった文を残して、すぐ保存する（14.6.1 の3・4）。 */
  const resumeWriting = (click: { readonly detail: number; readonly clientX: number; readonly clientY: number }) => {
    const now = blockRef.current
    const d = draftRef.current
    if (now?.kind !== 'conflict' || d === null || now.choices.some((c) => picks[c.key] === undefined)) return
    const soap = { ...formRef.current }
    for (const f of soapFields) if (picks[f] === 'server') soap[f] = d.saved[f]
    formRef.current = soap
    setForm(soap)
    if (picks.reason === 'server') {
      reasonRef.current = d.savedReason
      setReasonInput(d.savedReason)
    }
    if (picks.clinicalAt === 'server') {
      clinicalRef.current = null
      setClinicalInput(null)
    }
    const unchosen = unchosenInputs(now, picks)
    if (unchosen.length > 0) changeKept([...unchosen.map((k): KeptInput => ({ ...k, kind: 'choice', id: ++keptId.current, opened: d.opened })), ...keptRef.current])
    resumeAt.current = soapFields.find((f) => picks[f] !== undefined) ?? 'state'
    // 同じ場所に［テンプレート］が戻る。続けての押しを当てない（UI-5-6）
    pressGuard.arm()
    if (click.detail === 0) holdRepressKey()
    else holdRepress(click)
    markSaveUnknown(null)
    changeMergeView(now.merged)
    blockRef.current = null
    setBlock(null)
    setSave({ kind: 'saved', at: d.lastDraftedAt ?? '' }) // 選んだ結果が保存されている内容と同じなら、送るものはない
    setMessage(null)
    void saveDraftNow().then((done) => {
      if (done !== null) setUnsettled(false)
    })
  }
  const keptInputs = <KeptInputs inputs={kept} boxRef={keptBoxRef} onRemove={removeKept} />

  if (loadError !== null) {
    return (
      <section aria-labelledby="exam-title" className={styles.screen}>
        <header className={styles.head}>
          <h2 id="exam-title" ref={errorTitleRef} tabIndex={-1} className={styles.title}>
            診察
          </h2>
          <Button ref={backRef} className={styles.back} onClick={onBack}>
            {backLabel}
          </Button>
        </header>
        <div className={styles.errorBody}>
          {/* 確定・取消・破棄は終わったのに、後の読み直しだけが失敗した：できていないと思わせない（#1201） */}
          {finalizedNotice !== null && <Notice kind={finalizedKind(finalizedNotice)}>{finalizedText(finalizedNotice, null, canPrescribe, reword)}</Notice>}
          <Notice kind="error">{reword(loadError)}</Notice>
          {message !== null && kept.length > 0 && <Notice kind="error">{reword(message)}</Notice>}
          {keptInputs}
        </div>
      </section>
    )
  }

  const loadingNote = <p className={styles.paneNote}>読み込んでいます…</p>
  // 参照の面のタブ（5.2 の参照の面）。既定は「本日と前回」で、開くたびにこのタブで始める（決まりの5。この画面は患者・受付を開くたびに作り直す）。
  // ［検査結果］のタブ（LX。lab-results-review.md 13.3）。件数をタブの名前に出すため、タブを開く前から 7.1 を読む（keepMounted）。
  // 受診時に説明する結果があるときは、未確認が0件でもその数と並べて出す（どの面を開いていても見える。lab-result-followups.md 13.7 の5）
  const labLabel =
    labPending === null
      ? '検査結果（件数を読み込めません）'
      : labExplain === null
        ? `検査結果（${labPending !== undefined && labPending > 0 ? `未確認 ${labPending}・` : ''}受診時に説明の件数を読み込めません）`
        : labExplain !== undefined && labExplain > 0 && labPending !== undefined
          ? `検査結果（未確認 ${labPending}・受診時に説明 ${labExplain}）`
          : labPending !== undefined && labPending > 0
            ? `検査結果（未確認 ${labPending}）`
            : '検査結果'
  // 受診時に説明の記録に使う受付（この画面で開いている受付。lab-result-followups.md 6.4）
  const labVisit: ExamVisit | null =
    encounter === null
      ? null
      : {
          encounterId: encounter.encounterId,
          patientId: encounter.patientId,
          serviceDate: encounter.serviceDate,
          acceptedAt: encounter.acceptedAt,
          departmentName: encounter.department.name,
          status: encounter.status,
        }
  // 受付を読み込む間は LX を作らない（読み込み後の面で作り直すと 7.1 を二度読むため）。
  const labTab = (loaded: boolean): TabItem[] =>
    labResults === undefined
      ? []
      : [
          {
            id: 'lab',
            label: labLabel,
            panel: loaded ? (
              <LabResultsExam
                patient={patient}
                canConfirm={labResults.canConfirm}
                accessReason={accessReason}
                followUps={labResults.followUps}
                visit={labVisit}
                openCount={labOpenCount}
                reloadToken={quoteReload}
                onPendingCount={setLabPending}
                onExplainCount={setLabExplain}
              />
            ) : loadingNote,
          },
        ]
  const refTabItems = (loaded: { today: ReactNode; past: ReactNode; background: ReactNode } | null): TabItem[] => [
    { id: 'today', label: encounter === null || encounter.serviceDate === todayIso() ? '本日と前回' : '受付日と前回', panel: loaded?.today ?? loadingNote },
    { id: 'past', label: '前回まで', panel: loaded?.past ?? loadingNote },
    // ［検査結果］の前に置く：後ろに置くと、検査のタブの名前が長いとき（未確認 0・受診時に説明 1）に 1366 の幅で3段に折れ、面の中身が1段分隠れる（V-04・V-12）
    ...(canReadNutrition
      ? [
          {
            id: 'nutrition',
            label: nutritionAttention === null || nutritionAttention === 0 ? '栄養指導' : `栄養指導（未読 ${nutritionAttention}）`,
            panel:
              loaded === null ? (
                loadingNote
              ) : (
                <NutritionReferenceTab
                  patient={patient}
                  accessReason={accessReason}
                  serviceDate={encounter?.serviceDate ?? ''}
                  active={refTab === 'nutrition'}
                  openCount={nutritionOpenCount}
                  pick={nutritionPick}
                  onAttention={setNutritionAttention}
                  onChanged={() => setNrReload((n) => n + 1)}
                />
              ),
          },
        ]
      : []),
    ...labTab(loaded !== null),
    { id: 'background', label: '病名・既往歴', panel: loaded?.background ?? loadingNote },
  ]
  const refPane = (items: TabItem[]) => (
    <section ref={refPaneRef} aria-label="参照" className={styles.pane}>
      <Tabs
        label="参照の面"
        tabs={items}
        selectedId={refTab}
        onSelect={(id) => {
          if (id === 'lab' && refTab !== 'lab') setLabOpenCount((n) => n + 1)
          if (id === 'nutrition' && refTab !== 'nutrition') setNutritionOpenCount((n) => n + 1)
          if (id === 'past' && refTab !== 'past' && encounter !== null) rereadPrevious()
          setRefTab(id as RefTab)
        }}
        keepMounted
        fill
      />
    </section>
  )
  /** 指示の面（5.2 の X.指示）。処方・検査・病名の面は同時に作り、切り替えでは隠すだけにする（見えていなくても保存を続ける）。 */
  const ordersPane = (items: TabItem[] | null) => (
    <section ref={ordersRef} aria-label="今回の指示" className={styles.pane}>
      {items === null ? (
        <p className={styles.paneNote}>処方・検査の指示・病名・次回の目安は、この職種では表示しません。</p>
      ) : (
        <Tabs label="指示の面" tabs={items} selectedId={tab} onSelect={(id) => selectTab(id as OrderTab)} keepMounted idBase="exam" fill />
      )}
    </section>
  )

  if (encounter === null || records === null || draft === null) {
    // 読み込み中も面の置き場は変えない（P-11）。前の患者の内容は出さない（この画面は開くたびに作り直す。UI-6-1）。
    return (
      // 完成した画面と同じ部品で包む（包み方が違うと、読み終えたときに面を作り直し、開いた途端の操作を失う）
      <ReopenPlaceContext value={reopenPlace}>
        <section aria-label="診察" className={styles.screen}>
          <header className={styles.head}>
            {/* 見出し（対象の患者と受付）は、受付を読んで帯2の患者のものと確かめてから出す */}
            <p role="status" className={styles.title}>
              診察画面を読み込んでいます…
            </p>
            <Button className={styles.back} onClick={onBack}>
              {backLabel}
            </Button>
          </header>
          <div className={styles.panes}>
            {/* 読み込みの後の知らせの場所。子の並びをそろえ、指示の面（.write の中）を作り直さない */}
            {false}
            {refPane(refTabItems(null))}
            <div className={styles.write}>
              <section aria-label="記録（SOAP）" className={styles.recordPane}>
                <p className={styles.paneNote}>読み込んでいます…</p>
              </section>
              {ordersPane(
                canPrescribe
                  ? orderTabs.filter((t) => (t !== 'nutrition' || canRequestNutrition) && (t !== 'documents' || documents !== undefined)).map((t) => ({ id: t, label: t === 'documents' ? '文書（読み込み中）' : orderTabNames[t], panel: loadingNote }))
                  : null,
              )}
            </div>
          </div>
          <div className={styles.bar}>
            <div className={styles.barTexts}>{canPrescribe && <span>{guideLoading.band}</span>}</div>
          </div>
        </section>
      </ReopenPlaceContext>
    )
  }

  const started = !isBeforeExamination(encounter.status) // 予診済みも「診察を始める前」（preinterview.md 6.6）
  // 確定へ進む保存の間（toConfirm）・窓を開いている間・確定できた後の読み直しが終わるまで（draftStale）は、書き足しても確定された版に入らないので書けない（#1138）。
  const cannotFinalizeNow = !started || block !== null || confirm !== null || draftStale || encounter.status === 'cancelled'
  const readOnly = cannotFinalizeNow || toConfirm
  // 前の日の受付（処方の訂正の下書きの一覧から開いたとき。prescriptions-ui.md 14.9）を、画面のどこでも「本日」と書かない
  const isToday = encounter.serviceDate === todayIso()
  const dayText = isToday ? '本日' : `${formatDate(encounter.serviceDate)}（本日ではありません）`
  const revertedNotice = revertedNoticeOf(encounter, isToday)
  // テンプレートと［入れる前に戻す］が押せないのは、4欄が読むだけの間（確定の結果が分からない間・衝突を解いている間を含む）。
  const templateOff = readOnly
  /** 足した文の最後の行が見えるまで各欄を送り、足した最初の欄の文の終わりにフォーカスを置く（14.5）。 */
  const revealFields = (fields: readonly SoapField[]) => {
    window.setTimeout(() => {
      for (const field of [...fields].reverse()) {
        const el = document.getElementById(`soap-${field}`) as HTMLTextAreaElement | null
        if (el === null) continue
        if (field === 'objective') {
          const box = el.parentElement
          if (box !== null) box.scrollTop = Math.max(0, el.offsetTop + el.offsetHeight - box.clientHeight)
        } else el.scrollTop = el.scrollHeight
        if (field === fields[0]) {
          el.focus()
          el.setSelectionRange(el.value.length, el.value.length)
        }
      }
    }, 0)
  }
  const openTemplate = () => {
    const destination = (
      <>
        <span>
          入れる先：{dayText} {formatTime(encounter.acceptedAt)} 受付（{encounter.department.name}）の記録
          {draft.versionNumber > 1 && `（訂正の下書き 第${draft.versionNumber}版）`}
        </span>
        <StateLabel kind="draft" />
      </>
    )
    setTemplateOpen({ round: draftRound, destination })
  }
  const insertTemplate = (next: Soap, lines: Partial<Record<SoapField, number>>) => {
    const round = templateOpen?.round
    setTemplateOpen(null)
    if (templateOff || round !== draftRound) return
    const fields = soapFields.filter((f) => lines[f] !== undefined)
    setTemplateUndo({ before: form, lines })
    setForm(next)
    setTemplateStatus(`テンプレートの文を ${fields.map((f) => sectionLetters[f]).join('・')} に足しました。まだ確定していません。`)
    revealFields(fields)
  }
  /** 4欄の文だけを直前の文に戻す（引用の行には触れない）。 */
  const undoTemplate = () => {
    if (templateOff || templateUndo === null) return
    const fields = soapFields.filter((f) => templateUndo.lines[f] !== undefined)
    setForm(templateUndo.before)
    setTemplateUndo(null)
    setTemplateStatus('入れる前に戻しました。')
    revealFields(fields)
  }
  /** 4欄の文が変わったら、［入れる前に戻す］と「＋N行」を消す（書き足した文まで戻さないため）。 */
  const changeField = (field: SoapField, value: string) => {
    setForm((f) => ({ ...f, [field]: value }))
    setTemplateUndo(null)
    changeMergeView(withoutMark(mergeViewRef.current, field))
  }
  const choosing = block?.kind === 'conflict' ? block : null
  /** 重なったことの知らせの文（取り込んだとき）。替えた欄がなければ空。 */
  const finalizeName = draft.versionNumber > 1 ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する'
  const mergeText = mergeView === null || choosing !== null ? '' : takenText(mergeView.taken, mergeView.stopped, mergeView.stopped === 'finalize' ? finalizeName : mergeView.stopped === 'discard' ? '下書きを破棄する' : '状態を戻す')
  const takenMark = (key: string) => <TakenMark at={choosing === null ? mergeView?.marks[key] : undefined} />
  const addedMark = (field: SoapField) => (templateUndo?.lines[field] === undefined ? null : <span className={styles.added}>＋{templateUndo.lines[field]}行</span>)
  const fieldMark = (field: SoapField) =>
    templateUndo?.lines[field] === undefined && mergeView?.marks[field] === undefined ? null : (
      <>
        {addedMark(field)}
        {takenMark(field)}
      </>
    )
  /** 戻した受付の知らせを記録の面の上に置くか（「診察中」のとき。「受付済み」「予診済み」は［診察を始める］の上。14.8） */
  const columnNotice = revertedNotice !== null && encounter.status === 'in_examination'
  // ［状態を戻す］の出し分け（14.8。14.6 の表と同じ。表示の補助で、許可はサーバー）。開き直す口がないときは出さない
  const revertOption =
    onReopen !== undefined &&
    encounter.status !== 'cancelled' &&
    encounter.revert !== null &&
    encounter.statusSequence !== null &&
    (encounter.revert.operation === 'record.physician.write' ? canExamWrite : encounter.revert.operation === 'appointment.manage' ? canManageReception : false)
      ? encounter.revert
      : null
  /** 診察を始めると［状態を戻す］が出る（始める前と、始めた後の読み直しを待つ間）。 */
  const revertLater = onReopen !== undefined && canExamWrite && (encounter.status === 'accepted' || (encounter.status === 'in_examination' && encounter.revert === null && encounter.statusSequence === null))
  /** ［状態を戻す］が押せる形で出ているか（処方・検査の面の案内の出し分け。PR #924 の臨床安全の S1） */
  const revertable = revertOption !== null && revertOption.blockedBy === null
  /** 保存していない入力（戻した後は画面を開き直すので、入力があるうちは戻させない）。 */
  const anyDirty = dirty || rxDirty || rxUnknown || labDirty || nrDirty || dxDirty !== false || guideDirty !== false || addendaDirty.size > 0 || kept.length > 0
  /**
   * ［状態を戻す］を押したとき（14.8）。戻した後は画面を開き直す（入力の欄を空にして読み直す）ので、保存していない入力があれば、
   * 画面を離れるときと同じ保存（記録・処方・検査の下書き）をしてから窓を開く。保存できない入力（入れかけの病名・追記、保存の失敗）が
   * 残るときは窓を開かず、記録の面の知らせに理由を出す。
   * 入力の間はボタンを押せない形にして理由の文を見出しの行に出すと、見出しの行が2行に折れて SOAP の欄が V-02 の行数を割るため、
   * 押せる形のまま押したときに確かめる（#666 の受入条件3。PR #924 の CI）。
   */
  const pressRevert = async (): Promise<void> => {
    if (backgroundInput !== 'none') {
      tellNotDone(notRevertedFor(backgroundInput))
      return
    }
    if (!anyDirty) {
      // 確定できたか分からない間に開き直すと、［確定されたか確かめる］が消える（#1521）
      if (block?.kind === 'unknown-finalize') tellNotDone(notRevertedForFinalize)
      else setRevertOpen(true)
      return
    }
    const mayOpen = windowGate()
    setRevertSaving(true)
    const mergesBefore = merges.current
    try {
      const saved = await saveBoth()
      // 別の画面の保存と重なった・まだ選んでいない：保存し直せていても、取り込んだ内容を読む前に戻さない（#1598）
      if (alive.current && (merges.current !== mergesBefore || (blockRef.current?.kind === 'conflict' && !saved.includes('record-unknown')))) {
        flushSync(() => setRevertSaving(false))
        stopFor('revert')
        return
      }
      if (saved.length === 0) {
        // 待つ間に離れようとした・確定の窓などが出た：窓を重ねない（UI-5-11。#1296）
        if (!mayOpen()) return
        // 待つ間に既往歴などを書き始めた：戻すと画面を開き直すので、窓を開かない
        if (backgroundInputNow.current !== 'none') {
          tellNotDone(notRevertedFor(backgroundInputNow.current))
          return
        }
        // 保存の間はボタンが押せない形になり、フォーカスが body に落ちている。窓は開いた時点のフォーカスを「閉じたら戻す先」として覚えるので、
        // 先に押せる形に戻してフォーカスを［状態を戻す］に置き直してから開く（UI-7-6。PR #924 の動作確認の Q3）
        flushSync(() => setRevertSaving(false))
        revertButtonRef.current?.focus()
        flushSync(() => setRevertOpen(true))
        return
      }
      // 押せる形に戻す。待つ間に押せなくなって失われたフォーカスも戻す（理由の知らせなどへ移っていれば動かさない。UI-7-9 の(4)）。
      // ここで描き直すので、記録の保存ができて消える前の失敗の知らせを、下で「理由がもう出ている」と数えない（#1361）
      flushSync(() => setRevertSaving(false))
      if (alive.current && focusIsLost() && !dialogIsOpen()) revertButtonRef.current?.focus({ preventScroll: true })
      const again = '、もう一度［状態を戻す］を押してください。'
      if (saved.includes('finalize-unknown')) {
        // 先に確定を確かめるのが順番なので、ほかの理由は並べない（各面の知らせに出ている。#1521 の画面の設計14節）
        tellNotDone(notRevertedForFinalize)
        return
      }
      if (saved.includes('record-unknown')) {
        // 保存の失敗の知らせを、戻していないことまで書いた1つに置き換える（#1521）
        tellNotDone(notRevertedForRecord(afterSaveUnknown(), saved.filter((x) => x !== 'record-unknown')))
        return
      }
      const how: Record<Exclude<ExamLeft, 'unsaved' | 'record-unknown' | 'orders-unsaved'>, string> = {
        ...howUnknown,
        'prescription-unpicked': `候補から選ぶか元の薬に戻してから${again}`,
        'kept-input': `要る文を写して［保存できなかった入力を消す］を押してから${again}`,
        'kept-choice': `要る文を写して［選ばなかった文を消す］を押してから${again}`,
        'disease-input': `病名を確定するか入力を消してから${again}`,
        'guide-input': `目安を保存するか［入力をやめる］を押してから${again}`,
        'addendum-input': `追記を保存するか入力を消してから${again}`,
      }
      const rest = saved.filter((x) => x !== 'unsaved' && x !== 'record-unknown' && x !== 'orders-unsaved')
      if (rest.length === 1 && rest[0] === 'kept-choice' && saved.length === 1) tellNotDone(`${examLeftHeads['kept-choice']}状態は戻していません。${how['kept-choice']}`, true)
      else if (rest.includes('kept-input') && rest.includes('kept-choice') && rest.length === 2 && saved.length === 2)
        tellNotDone(`${examLeftHeads['kept-input']}${examLeftHeads['kept-choice']}${notReverted}要る文を写して［保存できなかった入力を消す］と［選ばなかった文を消す］を押してから${again}`)
      else if (rest.length === saved.length)
        tellNotDone(
          rest.length === 1
            ? `${examLeftHeads[rest[0]]}${notReverted}${how[rest[0]]}`
            : `${rest.map((x) => examLeftHeads[x]).join('')}${notReverted}${rest.filter(isUnknownLeft).map((x) => how[x]).join('')}残っている入力を保存・確定するか消してから${again}`,
        )
      // 保存の失敗は、記録の面・処方の面・検査の面がそれぞれ理由を出している。記録の面に理由がまだなければ、戻していないことを出す
      // （処方を作れたかが分からないことは、保存の失敗に隠さない。#1507）
      else if (rest.includes('prescription-unknown')) tellNotDone(notRevertedForBoth)
      else setPaneMessage((now) => ({ ...(now ?? { text: notRevertedForUnsaved, ofSave: false }), reveal: true }))
    } finally {
      setRevertSaving(false)
    }
  }
  const outsideDate = draft.outside && clinicalInput === null
  const canFinalize = draft.recordId !== null || !allBlank(form)
  const rxDrafts = canPrescribe && rxSummary !== null ? rxSummary.drafts : 0
  const labDrafts = canPrescribe && labSummary.kind === 'ok' ? labSummary.drafts : 0
  const nrDrafts = canRequestNutrition && nrSummary.kind === 'ok' ? nrSummary.drafts : 0
  // 下書きの数は、記録の確定の応答に頼らず、面の一覧から出す（lab-orders-ui.md 4.8節）。
  // 種類ごとに文を並べず、1つの短い文にまとめる（確定の帯の高さを下書きの数で変えない。P-11・V-02。PR #779 の画面の再確認の必須1。
  // 種類が3つになっても 1366 の幅で2行に収める。lab-orders-and-nutrition-requests.md 14.6）。0件の種類は書かない。誰の下書きかは面に任せる。
  // 面を開くボタンは1つにし、最初に下書きのある面を開く。
  const draftTabs = ([['prescription', rxDrafts], ['lab', labDrafts], ['nutrition', nrDrafts]] as const).filter(([, n]) => n > 0)
  // 依頼は、最初の保存が終わるまでサーバーに下書きがなく、件数にもサーバーの 409 にも出ない。保存できていない入力そのものを理由にする（HZ-511）。
  const firstDraftTab = nrHeld === 'stopped' ? 'nutrition' : (draftTabs[0]?.[0] ?? (nrHeld === 'input' ? 'nutrition' : undefined))
  const draftCounts = draftTabs.map(([t, n]) => `${orderTabNames[t]} ${n}`).join('・')
  const draftsReason =
    nrHeld === 'stopped'
      ? reword('依頼の面が止まっているため、確定できません。受付一覧から開き直してください')
      : nrHeld === 'input'
        ? draftTabs.length === 0
          ? '先に、依頼の保存していない入力を保存か破棄してください'
          : `先に、${draftCounts} の下書きと、依頼の保存していない入力を確定か破棄してください`
        : draftTabs.length === 0
          ? null
          : `先に、${draftCounts} の下書きを確定か破棄してください`
  const isCorrection = draft.versionNumber > 1
  /** 破棄の窓に書く下書き。窓を開いた後に下書きが別のものに替わっても、窓は開いたときの下書きを指したままにする（HZ-187）。 */
  const discardShown = discardOpen === null || discardOpen.target.opened === draft.opened ? draft : discardOpen.target
  const baseVersion = isCorrection ? records.finalizedVersions.find((v) => v.recordId === draft.recordId) : undefined
  // 確定の帯に出す理由は、どの組み合わせでも1つの文だけにする（帯の2行の高さに収める）。
  // 下書きの理由を先にする：下書きは記録の面の外（指示の面）にあり、訂正の理由の欄は4欄のすぐ上に見えているため。
  const finalizeBlockedReason = draftsReason !== null
    ? draftsReason
    : isCorrection && blankReason(reasonInput)
    ? '訂正の理由が空のため、確定できません'
    : allBlank(form)
    ? '4つの欄がすべて空のため、確定できません'
    : outsideDate
      ? '診療の日時が受付の日と違うため、確定できません（上の注意を見てください）'
      : null
  // 確定した記録がある受付では、自分の下書きがないとき4欄を出さない（気づかずに2つ目の記録を作らせない）。
  const showEditor = draft.recordId !== null || records.finalizedVersions.length === 0 || composingNew
  const lastFinalized = records.finalizedVersions.at(-1)
  const encounterLine = `${dayText} ${formatTime(encounter.acceptedAt)} 受付　${encounter.department.name}　担当 ${staffName(encounter.attendingPhysician)}　${visitKindLabels[encounter.visitKind]}`
  // 書き直しの入口と段W1（16.7）。この受付にまだ記録がない（確定した記録も自分の下書きもない）ときは、入口を確定の帯に出し、
  // P1 の受付を開いた直後に見える位置で押せるようにする。開いた段W1 は4欄の上に出す。記録があるとき・書き始めたときは「この受付の確定した記録」の下。
  // 入口を4欄の上に置かないのは、1366×660／768 で記録の面の4欄（各3行・4行以上。V-02）を区画の中に収めるため（PR #779 の動作確認の必須1）。
  const rewriteAtTop = records.finalizedVersions.length === 0 && draft.recordId === null && !composingNew
  const rewriteAvailable = started && block === null && encounter.status !== 'cancelled'
  /** 入口を確定の帯に出すとき（書き始めて書きかけになったら、理由の文と一緒に4欄の下へ移す。開いている段W1 は動かさない）。 */
  const rewriteInBar = rewriteAvailable && rewriteAtTop && (rewriteOpen || !dirty)
  const rewriteEntryButton = (
    <Button
      variant="quiet"
      ref={rewriteEntryRef}
      disabled={draft.recordId !== null || dirty || rewriteOpen}
      onClick={() => {
        rewriteRequestId.current = newRequestId()
        setRewriteOpen(true)
      }}
    >
      取消した記録を写して書き直す
    </Button>
  )
  const rewritePanel =
    rewriteAvailable && rewriteOpen ? (
      <RewritePanel
        encounterId={encounterId}
        patient={patient}
        encounterLine={encounterLine}
        serviceDate={formatDateOf(encounter.acceptedAt)}
        sending={rewriteSending}
        onCopy={(id) => void copyForRewrite(id)}
        onClose={() => {
          setRewriteOpen(false)
          window.setTimeout(() => rewriteEntryRef.current?.focus(), 0)
        }}
      />
    ) : null
  const rewriteBlock = rewriteAvailable ? (
    <>
      <p>
        {rewriteEntryButton}
        {(draft.recordId !== null || dirty) && <span className={styles.hint}>書きかけの下書きがあるため写せません。下書きを確定するか破棄してから写してください</span>}
      </p>
      {rewritePanel}
    </>
  ) : null

  const recordStateText =
    !showEditor && lastFinalized !== undefined
      ? records.finalizedVersions.every((v) => v.voiding !== null)
        ? 'すべて取消（この受付に有効な記録はありません）'
        : `確定（確定：${staffName(lastFinalized.finalizedBy)} ${formatDateTime(lastFinalized.finalizedAt)}）`
      : isCorrection
        ? `訂正の下書き（第${draft.versionNumber}版。元：第${draft.versionNumber - 1}版）${draft.lastDraftedAt !== null ? `（最後に保存 ${formatTime(draft.lastDraftedAt)}）` : ''}`
        : draft.rewriteOf !== null && draft.versionNumber === 1
          ? `下書き・書き直し（取消した記録から写した。写した元の取消：${draft.rewriteOf.voidedAt === null ? '―' : formatDateTime(draft.rewriteOf.voidedAt)}）`
          : draft.recordId === null
            ? 'まだありません（書き始めると下書きを保存します）'
            : `下書き${draft.lastDraftedAt !== null ? `（最後に保存 ${formatTime(draft.lastDraftedAt)}）` : ''}`

  // ［テンプレート］の2つのボタンがある見出しの行を1行に収めるため、入りきらない状態では括弧の補足を画面には出さない（V-02。
  // record-templates.md 14.2）。読み上げの文は全文のまま。最後に保存した時刻は確定の帯にも出る。
  // 残す文を選ぶ間は、選んでいない欄の名前とボタンを1段に並べるので、どの下書きでも短くする（版・保存の時刻は読み上げの文が持つ。CF-V4）
  const choosingStateShort = isCorrection ? '訂正の下書き' : draft.rewriteOf !== null ? '下書き・書き直し' : '下書き'
  const recordStateShort = choosing !== null
    ? choosingStateShort
    : !showEditor
      ? null
      : isCorrection
        ? draft.lastDraftedAt !== null
          ? `訂正の下書き（第${draft.versionNumber}版。元：第${draft.versionNumber - 1}版）`
          : null
        : draft.rewriteOf !== null && draft.versionNumber === 1
          ? null
          : draft.recordId === null
            ? 'まだありません'
            : templateUndo !== null && draft.lastDraftedAt !== null
              ? '下書き'
              : null

  const todayPanel = (
    <div
      onClickCapture={(e) => {
        if (takesReferencePress(e.detail)) return
        e.preventDefault()
        e.stopPropagation()
      }}
    >
      {/* 「本日」の組と「前回から」の組を、組の見出しと区切りの線で分ける（5.2 の参照の面の決まりの2）。「本日」の組を上に置く */}
      <h3 className={styles.group}>{isToday ? `本日（${formatDate(encounter.serviceDate)}）` : `受付日（${formatDate(encounter.serviceDate)}。本日ではありません）`}</h3>
      <LaterVisitsNotice reader={previousReader} />
      {questionnaireTarget !== null && (
        <QuestionnaireSummary reader={questionnaireReader} target={questionnaireTarget} patient={patient} receptionText={`${dayText} ${formatTime(encounter.acceptedAt)} 受付　${encounter.department.name}`} onOpenScreen={questionnaire?.onOpen} />
      )}
      {canReadPreinterview ? (
        <>
          <PreinterviewPanel encounterId={encounterId} patientId={patient.patientId} accessReason={accessReason} canRecord={false} quotable reloadToken={quoteReload} operations={{ patient, editable: false, askReason }} />
          {/* 引用のボタンの案内は値の下に置く：上に置くと、問診のまとまりと合わせて血圧を画面の外へ押し出す（V-04・V-QI-11） */}
          <CandidatesNotice kind="preinterview" />
          <EarlierTodayPreinterviews serviceDate={encounter.serviceDate} />
        </>
      ) : (
        <p className={styles.paneNote}>予診は、この職種では表示しません。</p>
      )}
      <EarlierToday {...previousUse} />
      <h3 className={styles.group}>前回から（{isToday ? '本日でない' : '受付日より前'}）</h3>
      {canReadPreinterview && <PreviousPreinterview serviceDate={encounter.serviceDate} />}
      {documents !== undefined && <CarePlanReviewLine counts={examDocuments.counts} onReread={examDocuments.reloadCounts} />}
      <LastVisit {...previousUse} labTab={labResults !== undefined} />
    </div>
  )
  const pastPanel = <PastVisits {...previousUse} receptionText={formatTime(encounter.acceptedAt)} />
  const backgroundPanel = (
    <>
      {background}
      {canPrescribe && <p className={styles.paneNote}>病名の一覧と、付ける・転帰の操作は、今回の指示の［病名］のタブにあります。</p>}
    </>
  )

  // 参照の面のボタンに渡すもの。読むだけのときは null（ボタンも知らせも出さない）
  const lastPosition = Math.max(0, ...draft.quotations.map((q) => q.position))
  const pendingValues = pending.adds.reduce((n, a) => n + a.values.length, 0)
  const quoting: QuoteContextValue | null = canQuote
    ? {
        candidates,
        quotations: draft.quotations,
        adds: pending.adds,
        removes: pending.removes,
        full: lastPosition + pendingValues >= maxQuotations,
        paused: quotePaused,
        quote: (values) => addQuote(values, []),
        reread: () => setQuoteReload((n) => n + 1),
        loadLabDay,
      }
    : null
  const quoteGroups = groupQuotations(draft.quotations)
  const openSourceOf = (q: Quotation) => <OpenSource quotation={q} patient={patient} accessReason={accessReason} onOpenLabReport={onOpenLabReport} />
  const quoteHead =
    quoteGroups.length === 0 ? null : (
      <>
        <span>引用 {quoteGroups.length}件</span>
        <StateCounts groups={quoteGroups} />
      </>
    )
  const quoteRows =
    quoteGroups.length + pending.adds.length === 0 ? null : (
      <QuotationBox groups={quoteGroups} count={false}>
        {quoteGroups.map((g, i) => (
          <DraftQuotationItem
            key={g[0].quotationId}
            group={g}
            readOnly={readOnly}
            busy={g.some((q) => pending.removes.includes(q.sourceId))}
            onRemove={(group) => void removeQuote(group, i)}
            onRequote={(group, values) => addQuote(values, group.map((q) => q.sourceId))}
            openSource={openSourceOf(g[0])}
          />
        ))}
        {pending.adds.map((a) => (
          <PendingQuotationItem key={a.values[0].sourceId} values={a.values} state={a.state} />
        ))}
      </QuotationBox>
    )

  /** 文書を書く画面へ移る前の保存。残ったものがあれば、移らずにその文を出す（documents.md 20.3）。 */
  const saveBeforeDocument = async (): Promise<string | null> => {
    const left = await saveBoth()
    // 節K2 の書きかけは、保存を待つ間に書き始めたものも含めて、保存の後に見る
    if (left.length === 0) return backgroundInputNow.current === 'none' ? null : `${backgroundLeft[backgroundInputNow.current].what}${notMovedToDocument}`
    const unknown = left.includes('prescription-unknown') ? `${examLeftHeads['prescription-unknown']}${howPrescriptionUnknown}` : ''
    const heads = left.filter((x) => x !== 'prescription-unknown' && x !== 'record-unknown').map((x) => examLeftHeads[x]).join('')
    // 先に確定を確かめるのが順番なので、ほかの理由は並べない（#1521 の画面の設計14節）
    if (left.includes('finalize-unknown')) return notMovedForFinalize
    if (left.includes('record-unknown')) return `${unknown}${heads}${notMovedForRecord(afterSaveUnknown())}`
    if (left.includes('unsaved')) return `${unknown}${EXAM_UNSAVED}`
    return `${unknown}${heads}${notMovedToDocument}`
  }
  const documentsBar = documents === undefined ? null : documentsBarText(examDocuments.counts, encounterId)
  const documentsLeft = documents === undefined || finalizedNotice === null || finalizedNotice !== recordFinalized ? null : documentsAfterFinalize(examDocuments.counts, encounterId)
  const orderItems: TabItem[] | null = canPrescribe
    ? [
        {
          id: 'prescription',
          label: `処方${rxSummary === null ? '' : `（下書き ${rxSummary.drafts}${rxSummary.others > 0 ? `（うち他の医師 ${rxSummary.others}）` : ''}・確定 ${rxSummary.finalized}${rxSummary.correcting > 0 ? `・訂正中 ${rxSummary.correcting}` : ''}${rxSummary.cancelled > 0 ? `・取消 ${rxSummary.cancelled}` : ''}）`}`,
          panel: (
            <PrescriptionPanel
              encounterId={encounterId}
              patient={patient}
              encounter={encounter}
              allergyText={allergyText}
              onRereadAllergy={() => onRereadAllergy?.()}
              onSummary={setRxSummary}
              onDirtyChange={setRxDirty}
              onInputLeftChange={setRxInputLeft}
              onUnpickedChange={reportRxUnpicked}
              onCreateUnknownChange={reportRxUnknown}
              onCreateDoubtChange={setRxDoubt}
              registerFlush={registerRxFlush}
              revertable={revertable}
              onOpenSlips={onOpenSlips}
              accessReason={accessReason as AccessReason | null}
              askReason={askReason}
              registerReread={registerRxReread}
              onCorrectionsChanged={onCorrectionsChanged}
              focusRequest={rxFocus}
              // 処方の面の先頭（訂正・取消の知らせの下）に、帯2と同じ文と同じ形（同じ読みから作る。別に読まない）で出す（P-14、HZ-408。visual-design.md 5.4節）
              head={
                <div className={styles.allergyRow}>
                  <p className={`${styles.allergyLine} ${allergyMarkClass(allergyLook)}`} data-allergy-look={allergyLook}>
                    {allergyText}
                  </p>
                  {/* 患者の申告は、台帳の文と別の枠・別の言葉で右に並べる（17.9。申告を台帳の記録と読み違えない） */}
                  <DeclaredAllergy reader={questionnaireReader} />
                </div>
              }
            />
          ),
        },
        {
          id: 'lab',
          label: `検査${
            labSummary.kind === 'loading'
              ? ''
              : labSummary.kind === 'failed'
                ? '（読み込めませんでした）'
                : `（下書き ${labSummary.drafts}${labSummary.others > 0 ? `（うち他の医師 ${labSummary.others}）` : ''}・確定 ${labSummary.finalized}${labSummary.due > 0 ? `・${isToday ? '本日' : '受付日'} ${labSummary.due}` : ''}）`
          }`,
          panel: (
            <LabOrderPanel
              encounterId={encounterId}
              patient={patient}
              encounterStatus={encounter.status}
              serviceDate={encounter.serviceDate}
              encounterLine={encounterLine}
              accessReason={accessReason}
              onSummary={setLabSummary}
              onDirtyChange={setLabDirty}
              onInputLeftChange={setLabInputLeft}
              registerFlush={registerLabFlush}
              reloadToken={labReload}
              revertable={revertable}
            />
          ),
        },
        {
          id: 'disease',
          label: `病名${dxSummary === null ? '' : `（継続 ${dxSummary.open}・この受付で確定 ${dxSummary.changedHere}）`}`,
          panel: (
            <DiseasePanel
              encounterId={encounterId}
              patient={patient}
              encounterStatus={encounter.status}
              serviceDate={encounter.serviceDate}
              encounterLine={encounterLine}
              accessReason={accessReason}
              onSummary={setDxSummary}
              onDirtyChange={setDxDirty}
              reloadToken={dxReload}
              leftRx={{ counts: rxSummary, reread: rereadRx, onOpen: openRxPane }}
            />
          ),
        },
        ...(canRequestNutrition
          ? [
              {
                id: 'nutrition',
                label: `依頼${nrHeld === 'stopped' ? '（止まっています）' : nrHeld === 'input' ? '（保存していない入力あり）' : nrSummary.kind === 'loading' ? '' : nrSummary.kind === 'failed' ? '（読めません）' : `（下書き ${nrSummary.drafts}・確定 ${nrSummary.finalized}）`}`,
                panel: (
                  <NutritionRequestPanel
                    key={`${patient.patientId}:${encounterId}`}
                    encounterId={encounterId}
                    patient={patient}
                    encounterStatus={encounter.status}
                    encounterLine={encounterLine}
                    accessReason={accessReason}
                    onSummary={setNrSummary}
                    onDirtyChange={setNrDirty}
                    onInputLeftChange={setNrInputLeft}
                    onUnsavedChange={setNrUnsaved}
                    registerFlush={registerNrFlush}
                    reloadToken={nrReload}
                    revertable={revertable}
                    onReadRecord={canReadNutrition ? readNutrition : undefined}
                  />
                ),
              },
            ]
          : []),
        {
          id: 'guide',
          label: `次回の目安${guideSummary.tab}`,
          panel: (
            <NextVisitGuidePanel
              key={`${patient.patientId}:${encounterId}`}
              encounterId={encounterId}
              patient={patient}
              encounterStatus={encounter.status}
              acceptedAt={encounter.acceptedAt}
              serviceDate={encounter.serviceDate}
              encounterLine={encounterLine}
              nextAppointment={encounter.nextAppointment}
              onSummary={setGuideSummary}
              onDirtyChange={setGuideDirty}
              reloadToken={guideReload}
            />
          ),
        },
        ...(documents !== undefined
          ? [
              {
                id: 'documents',
                label: documentsTabText(examDocuments.counts, encounterId),
                panel: <DocumentsPane encounterId={encounterId} patientId={patient.patientId} documents={examDocuments} use={documents} cancelled={encounter.status === 'cancelled'} saveBefore={saveBeforeDocument} rxUnknown={rxUnknown} recordNow={recordNow} />,
              },
            ]
          : []),
      ]
    : null

  const nutritionUnread = nrSummary.kind !== 'ok' || nrHeld !== 'none'
  const confirmGroups = groupQuotations(confirm?.quotations ?? [])
  const confirmCounts = countStates(confirmGroups)

  return (
    <ReopenPlaceContext value={reopenPlace}>
    <section aria-labelledby="exam-title" className={styles.screen}>
      {/* 見出しの行（対象の患者と受付、受付の状態）。上に留める（UI-3-7。今は書き始めると画面の外に出ていた） */}
      <header ref={headRef} className={styles.head}>
        {title}
        <span className={styles.encounterLine}>{encounterLine}</span>
        <span>
          受付の状態：<strong className={styles.status}>{statusLabels[encounter.status]}</strong>
        </span>
        {/* ［状態を戻す］（14.8）：出し分けは受付一覧の帯と同じ（14.6 の表。1件の受付の応答の revert と自分の権限）。窓を開くだけなので、ふつうの形 */}
        {revertOption !== null && (
          <Button
            ref={revertButtonRef}
            disabled={revertOption.blockedBy !== null}
            disabledReason={revertOption.blockedBy !== null ? '会計連携で送信などが始まったため、状態を戻せません' : undefined}
            busy={revertSaving}
            busyText="保存しています…"
            onClick={() => void pressRevert()}
          >
            状態を戻す
          </Button>
        )}
        {/* 診察を始めると［状態を戻す］が後から出る職員には、同じ幅の空きを先に取る：見出しの段の数と、下の面の位置を変えない（P-11、UI-6-1。#821） */}
        {revertOption === null && revertLater && <span aria-hidden="true" className={styles.revertSpace} data-text="状態を戻す" />}
        <Button ref={backRef} className={styles.back} onClick={onBack}>
          {backLabel}
        </Button>
      </header>

      <div className={[styles.panes, columnNotice ? styles.panesWithNotice : ''].filter(Boolean).join(' ')}>
        {/* 戻した受付の知らせ（「診察中」のとき）：参照の面と記録の面の両方を確かめるよう頼む文なので、1600px 未満では両方の上に置く（14.8） */}
        {columnNotice && (
          <div className={styles.noticeSlot}>
            <Notice kind="info">{revertedNotice}</Notice>
          </div>
        )}
        <QuoteContext value={quoting}>{refPane(refTabItems({ today: todayPanel, past: pastPanel, background: backgroundPanel }))}</QuoteContext>

        <div ref={writeRef} className={[styles.write, columnNotice || comparing ? styles.withNotice : '', recordFinished ? styles.finished : ''].filter(Boolean).join(' ')}>
          <div className={styles.soapCol}>
          {/* 記録の面（SOAP の4欄と、記録の状態・診療の日時）。医師がいちばん長くいる所（5.2 の優先順位の2） */}
          <section aria-label="記録（SOAP）" className={choosing === null ? styles.recordPane : `${styles.recordPane} ${styles.choosing}`}>
            <div className={styles.recordHead}>
              <span role="status" ref={recordHeadRef} tabIndex={-1}>
                {recordStateShort === null ? (
                  <>記録：{recordStateText}</>
                ) : (
                  <>
                    <span aria-hidden="true" className={styles.stateShort} data-text={`記録：${recordStateShort}`} />
                    <span className="visually-hidden">記録：{recordStateText}</span>
                  </>
                )}
              </span>
              {choosing !== null ? (
                <span className={styles.headActs}>
                  <span>{unpickedText(choosing.choices, picks)}</span>
                  <Button variant="primary" disabled={choosing.choices.some((c) => picks[c.key] === undefined)} onClick={resumeWriting}>
                    選んだ内容で書き続ける
                  </Button>
                </span>
              ) : clinicalInput === null ? (
                <span>
                  診療の日時：{formatDateTime(draft.clinicalAt)}
                  {takenMark('clinicalAt')}{' '}
                  <Button variant="quiet" ref={clinicalEditRef} disabled={readOnly || !showEditor} onClick={() => setClinicalInput(splitClinicInput(draft.clinicalAt))}>
                    直す
                  </Button>
                </span>
              ) : (
                // 2つの欄で1つの値なので、欄を離れたときの保存は、フォーカスが1組の外へ出たときだけ（日付から時刻へ移った時点で保存すると、新しい日付と古い時刻の組が残る。#777）
                <div
                  ref={clinicalBoxRef}
                  onBlur={(e) => {
                    if (!e.currentTarget.contains(e.relatedTarget)) saveUnlessHeld()
                  }}
                  onMouseDown={(e) => {
                    // ラベルや例の文を押しても、フォーカスを1組の外へ出さない
                    if (!(e.target instanceof HTMLInputElement)) e.preventDefault()
                  }}
                >
                  <DateTimeField
                    dateLabel="診療の日"
                    timeLabel="時刻"
                    date={clinicalInput.date}
                    time={clinicalInput.time}
                    disabled={readOnly}
                    submitted={clinicalTries}
                    onDateChange={(date) => setClinicalInput((now) => (now === null ? now : { ...now, date }))}
                    onTimeChange={(time) => setClinicalInput((now) => (now === null ? now : { ...now, time }))}
                  />
                </div>
              )}
              {showEditor && choosing === null && (
                <span className={styles.headActs}>
                  {templateUndo !== null && (
                    <Button ref={undoButtonRef} variant="quiet" disabled={templateOff} onClick={undoTemplate}>
                      入れる前に戻す
                    </Button>
                  )}
                  <Button ref={templateButtonRef} variant="quiet" disabled={templateOff} onClick={(e) => { if (pressGuard.takes(e.detail)) openTemplate() }}>
                    テンプレート
                  </Button>
                </span>
              )}
            </div>
            <p role="status" className="visually-hidden">
              {templateStatus}
            </p>
            {clinicalMessage !== null && <Notice kind="error">{clinicalMessage}</Notice>}
            {outsideDate && (
              <Notice kind="warning">
                要対応：診療の日時（{formatDateOf(draft.clinicalAt)}）が受付の日（{formatDateOf(encounter.acceptedAt)}）と違います。このままでは確定できません。日付を確かめてください。
              </Notice>
            )}

            {/* 知らせがないときは包む div も出さない。空の div でも記録の面の行間（gap）を1つ取り、A・P の欄が下がって V-02 を満たさなくなる */}
            {finalizedNotice !== null && (
              <div ref={voidedRef} tabIndex={-1}>
                <Notice kind={finalizedKind(finalizedNotice)}>{finalizedText(finalizedNotice, rxSummary, canPrescribe, reword)}</Notice>
              </div>
            )}
            {/* 書いている途中の文書は、記録の確定に入らない（documents.md 26.3、HZ-599）。フォーカスは動かさない */}
            {documentsLeft !== null && (
              <Notice kind="info">
                {documentsLeft}{' '}
                <Button
                  onClick={() => {
                    selectTab('documents')
                    document.getElementById('exam-tab-documents')?.focus()
                  }}
                >
                  文書の面を開く
                </Button>
              </Notice>
            )}
            {/* 記録を取消した後に残る処方（prescriptions-ui.md 14.13、HZ-140）：することと、処方の面へ進むボタン。件数は今の一覧から出すので、処方を取消・破棄すると消える */}
            {canPrescribe && finalizedNotice !== null && typeof finalizedNotice !== 'string' && !isLanded(finalizedNotice) && (rxSummary === null || rxSummary.finalized + rxSummary.drafts > 0) && (
              <div ref={leftRxRef}>
                <Notice kind="warning">
                  <p>{rxSummary === null ? leftRxUnread : leftRxAsk}</p>
                  <Button ref={leftRxButtonRef} onClick={openRxPane}>処方の面を開く</Button>
                </Notice>
              </div>
            )}
            {showReopenNotice && (
              <div ref={reopenNoticeRef} tabIndex={-1}>
                <Notice kind="done">{reopenNotice}</Notice>
              </div>
            )}
            {startInfo !== null && <Notice kind="info">{startInfo}</Notice>}
            {message !== null && (
              <div ref={messageRef} tabIndex={-1}>
                <Notice kind={paneMessage?.held === true || paneMessage?.caution === true ? 'warning' : 'error'}>{reword(message)}</Notice>
              </div>
            )}
            {mergeText !== '' && (
              <div ref={mergeNoticeRef} tabIndex={-1}>
                <Notice kind="warning">{mergeText}</Notice>
              </div>
            )}
            {/* 確定できたか分からないまま窓を閉じた後：文とボタンを1つの知らせにまとめ、4欄の上に出す（検査の指示と同じ形。#1521） */}
            {block?.kind === 'unknown-finalize' && confirm === null && unknownFinalize !== null && (
              <div ref={unknownNoticeRef}>
                <Notice kind="warning">
                  <p>確定できたかどうか分かっていません。［確定されたか確かめる］を押してください。</p>
                  <Button ref={recheckButtonRef} onClick={() => setConfirm(unknownFinalize)}>
                    確定されたか確かめる
                  </Button>
                </Notice>
              </div>
            )}
            {keptInputs}

            {encounter.status === 'cancelled' || block?.kind === 'cancelled' ? (
              <div ref={blockNoticeRef} tabIndex={-1}>
                <Notice kind="error">{reword('この受付は取り消されています。受付一覧を読み直してください。')}</Notice>
              </div>
            ) : !started ? (
              <div>
                <p>まだ診察を始めていません（{statusLabels[encounter.status]}）。［診察を始める］を押すと記録を書けます。</p>
                {revertedNotice !== null && <Notice kind="info">{revertedNotice}</Notice>}
                <Button variant="primary" ref={startRef} onClick={() => void doStart()}>
                  診察を始める
                </Button>
              </div>
            ) : null}

            {block?.kind === 'mismatch' && (
              <div ref={blockNoticeRef} tabIndex={-1}>
                <Notice kind="error">{reword('この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。')}</Notice>
              </div>
            )}
            {block?.kind === 'not-author' && (
              <div ref={blockNoticeRef} tabIndex={-1}>
                <Notice kind="error">この下書きは別の利用者のものなので、保存・確定できません。</Notice>
              </div>
            )}
            {records.otherDrafts.map((o) => (
              <Notice key={o.recordId} kind="info">
                この受付には、{staffName(o.author)} 医師の下書き（未確定）があります。中身は書いた医師だけが見られます。あなたが書くと、別の記録になります。
              </Notice>
            ))}

            {moreDrafts.length > 0 && (
              <Notice kind="info">
                この受付には、あなたの記録の下書きがほかに {moreDrafts.length}件あります（{moreDrafts.map((d) => `${draftName(d.versionNumber)}、診療の日時 ${formatDateTime(d.clinicalAt)}`).join('／')}）。開くときは、［記録の下書き］の一覧から選んでください。
              </Notice>
            )}

            {rewriteInBar && rewritePanel}

            {/* 引用の知らせ：衝突を見比べている間も残す（#1508） */}
            {(showEditor || block?.kind === 'conflict') && quoteNotice !== null && (
              <div ref={quoteNoticeRef} tabIndex={-1} className={quoteStyles.noticeSlot}>
                <Notice kind={quoteNotice.kind}>{quoteNotice.text}</Notice>
              </div>
            )}
            {showEditor && block?.kind !== 'conflict' && requoteText !== null && (
              <div ref={requoteNoticeRef} tabIndex={-1} className={quoteStyles.noticeSlot}>
                <Notice kind="done">{requoteText}</Notice>
              </div>
            )}

            {choosing !== null ? (
              <>
                <div ref={blockNoticeRef} tabIndex={-1} className={styles.choosingNotice}>
                  <Notice kind="warning">{choosingText(choosing)}</Notice>
                </div>
                <DraftMergeChooser choices={choosing.choices} set={choosing.set} at={choosing.at} maybeMine={choosing.maybeMine} picks={picks} onPick={(key, side) => setPicks((now) => ({ ...now, [key]: side }))} />
              </>
            ) : !showEditor ? null : (
              <>
              {draft.rewriteOf !== null && draft.versionNumber === 1 && (
                <div ref={rewriteNoticeRef}>
                  <Notice kind="info">
                    取消した記録から写した文章です。この患者（{patient.name}）の診察の内容か確かめ、要るところを直してから確定してください。診療の日時は、写した元のまま（{formatDateTime(draft.clinicalAt)}）です。
                  </Notice>
                </div>
              )}
              <p role="status" className="visually-hidden">
                {quoteStatus}
              </p>
              <QuoteContext value={quoting}>
              <div
                className={[styles.soap, draft.recordId === null && allBlank(form) ? '' : `${parts.draft} soap-draft`].filter(Boolean).join(' ')}
                data-record-editor=""
                style={{ '--quote-head-extra': `${quoteHeadExtra}px` } as CSSProperties}
              >
                {soapFields.map((field, i) => {
                  const common = {
                    value: form[field],
                    readOnly,
                    onChange: (v: string) => changeField(field, v),
                    onBlur: saveUnlessHeld,
                    changed: baseVersion !== undefined && baseVersion[field] !== form[field],
                  }
                  return field === 'objective' ? (
                    <ObjectiveBox
                      key={field}
                      {...common}
                      head={quoteHead}
                      mark={fieldMark(field)}
quotes={quoteRows} savedCount={quoteGroups.length} pendingCount={pending.adds.length} boxRef={objectiveBoxRef} onHeadExtra={setQuoteHeadExtra} />
                  ) : (
                    <SoapBox key={field} field={field} {...common} mark={fieldMark(field)} inputRef={i === 0 ? firstFieldRef : undefined} />
                  )
                })}
              </div>
              </QuoteContext>
              {isCorrection && (
                <div data-record-editor="">
                  <ReasonField id="correction-reason" label="訂正の理由*" caution={correctionReasonCaution} value={reasonInput} readOnly={readOnly} mark={takenMark('reason')} onChange={(v) => { setReasonInput(v); changeMergeView(withoutMark(mergeViewRef.current, 'reason')) }} />
                  <p className={parts.hint}>訂正を確定するには理由が要ります（何を、なぜ直したか）</p>
                  {baseVersion !== undefined && (
                    <details className={styles.baseVersion}>
                      <summary>元の版（第{baseVersion.versionNumber}版）を見る</summary>
                      <p className={parts.band}>
                        元の版（第{baseVersion.versionNumber}版。確定：{staffName(baseVersion.finalizedBy)} {formatDateTime(baseVersion.finalizedAt)}）。訂正を確定すると「訂正済み」になります
                      </p>
                      <SoapView
                        soap={baseVersion}
                        quoted={baseVersion.quotations.length > 0}
                        quotations={<FinalizedQuotations quotations={baseVersion.quotations} place="own" patient={patient} accessReason={accessReason} onOpenLabReport={onOpenLabReport} />}
                      />
                    </details>
                  )}
                </div>
              )}
              </>
            )}


            <section aria-labelledby="finalized-title">
              <h3 id="finalized-title" ref={finalizedTitleRef} tabIndex={-1}>この受付の確定した記録</h3>
              {records.finalizedVersions.length === 0 ? (
                <p>まだありません。</p>
              ) : (
                records.finalizedVersions.map((v, i) => {
                  const correctingThis = draft.recordId === v.recordId
                  const quoted = <FinalizedQuotations quotations={v.quotations} place="own" patient={patient} accessReason={accessReason} onOpenLabReport={onOpenLabReport} />
                  const canAct = v.voiding === null && started && block === null && encounter.status !== 'cancelled' && draft.recordId === null
                  return (
                    <article key={v.versionId} className={`finalized-record ${styles.card} ${v.voiding !== null ? styles.cardVoided : ''}`} data-record-id={v.recordId}>
                      <h4>
                        {`記録${i + 1}　`}
                        {/* 状態は札の文字で読ませる（ui-guidelines.md 4節）。札は折り返さないので、職員・日時・理由は札の外に置く */}
                        {v.voiding !== null ? <StateLabel kind="voided" /> : v.versionNumber >= 2 ? <StateLabel kind="corrected">訂正あり</StateLabel> : <StateLabel kind="confirmed" />}
                        {v.voiding !== null
                          ? `（取消：${staffName(v.voiding.voidedBy)} ${formatDateTime(v.voiding.voidedAt)}　理由：${v.voiding.reason}）`
                          : `（第${v.versionNumber}版。確定：${staffName(v.finalizedBy)} ${formatDateTime(v.finalizedAt)}）`}
                        {v.rewriteOf !== null && '　書き直し（取消した記録から写した）'}　診療の日時 {formatDateTime(v.clinicalAt)}
                        {liveAddendaBadge(v.addenda) !== null && `　${liveAddendaBadge(v.addenda)}`}
                      </h4>
                      {v.voiding !== null ? <VoidedContent voiding={v.voiding} soap={v} quoted={v.quotations.length > 0} quotations={quoted} /> : <SoapView soap={v} quoted={v.quotations.length > 0} quotations={quoted} />}
                      {correctingThis && <p className={parts.hint}>この記録の訂正の下書きを、上で書いています。</p>}
                      <div className={parts.actions}>
                        {canAct && (
                          <Button disabled={correcting} onClick={() => void doStartCorrection(v)}>
                            訂正する
                          </Button>
                        )}
                        {(v.versionNumber >= 2 || v.voiding !== null) && (
                          <Button aria-expanded={versionsOf === v.recordId} onClick={() => setVersionsOf(versionsOf === v.recordId ? null : v.recordId)}>
                            古い版を見る
                          </Button>
                        )}
                        {canAct && (
                          <Button
                            variant="heavy"
                            className={parts.heavy}
                            onClick={() => {
                              // AD-5：有効な追記があれば、取消の確かめを開かずに先に知らせる（最後はサーバーの 409 が止める）。
                              const live = [
                                ...v.addenda.filter((a) => a.voiding === null).map((a) => liveAddendumWho(staffName(a.author), 'finalized')),
                                ...records.myAddendumDrafts.filter((d) => d.addendumOf.recordId === v.recordId).map(() => liveAddendumWho('あなた', 'draft')),
                                ...records.otherAddendumDrafts.filter((o) => o.addendumOfRecordId === v.recordId).map((o) => liveAddendumWho(staffName(o.author), 'draft')),
                              ]
                              if (live.length > 0) {
                                setAddendaBlock({ recordId: v.recordId, text: liveAddendaText(live) })
                                return
                              }
                              setAddendaBlock(null)
                              setVoidTarget({ version: v, index: i, requestId: newRequestId(), sending: false, error: null })
                            }}
                          >
                            取消にする
                          </Button>
                        )}
                        {correctingThis && <span className={parts.hint}>訂正の下書きがあるため取消できません。取消すには、先に訂正の下書きを破棄してください</span>}
                      </div>
                      {addendaBlock?.recordId === v.recordId && (
                        <div ref={addendaBlockRef} tabIndex={-1}>
                          <Notice kind="warning">{addendaBlock.text}</Notice>
                        </div>
                      )}
                      {versionsOf === v.recordId && <VersionsPanel recordId={v.recordId} patient={patient} accessReason={accessReason} onClose={() => setVersionsOf(null)} place="own" onOpenLabReport={onOpenLabReport} />}
                      <AddendaSection
                        original={{ recordId: v.recordId, versionId: v.versionId, versionNumber: v.versionNumber, voided: v.voiding !== null, label: `記録${i + 1}` }}
                        patient={patient}
                        encounterId={encounterId}
                        addenda={v.addenda}
                        myDrafts={records.myAddendumDrafts.filter((d) => d.addendumOf.recordId === v.recordId).map((d) => ({ ...d, ...summaryOfQuotations(d.quotations), addendumOfVersionNumber: d.addendumOf.versionNumber }))}
                        otherDraftAuthors={records.otherAddendumDrafts.filter((o) => o.addendumOfRecordId === v.recordId).map((o) => o.author)}
                        canWrite={block === null && encounter.status !== 'cancelled'}
                        place="own"
                        accessReason={accessReason}
                        onOpenLabReport={onOpenLabReport}
                        onReread={async () => {
                          setAddendaBlock(null)
                          draftsChanged.current?.()
                          return (await loadAll())?.myAddendumDrafts.map((d) => draftKey(d)) ?? null
                        }}
                        onDirtyChange={reportAddendumDirty}
                      />
                    </article>
                  )
                })
              )}
              {!showEditor && started && block === null && (
                <p>
                  <Button onClick={startNewRecord}>この受付に新しい記録を書く</Button>{' '}
                  確定した記録は書き換わりません。直すときは［訂正する］、別の患者に書いたときは［取消にする］を使います。
                </p>
              )}
              {!rewriteInBar && rewriteBlock}
            </section>

          </section>
          </div>

          {ordersPane(orderItems)}
        </div>
      </div>

      {/*
        確定の帯（X.確定の帯）：上の段は、左の組に保存の操作、伸びる空きを挟んで右の組に確定の操作（UI-2-6、visual-design.md 6節の入力の型）。
        下の段は文だけ：左に次回の目安の今の状態（next-visit-guide.md 14.3。下書きを持たないので件数に数えない）、右に確定できない理由
        （どの組み合わせでも1つの文だけ）。文が出ても消えても帯の高さを変えず、確定のボタンは状態によらず右端に留める（P-11。PR #779 の画面の必須2）。
      */}
      <footer ref={barRef} className={styles.bar}>
        {showEditor && (
          <div className={styles.barActions}>
            <div className={styles.barSave}>
              <Button ref={saveButtonRef} disabled={readOnly || !dirty} onClick={() => void pressSave()}>
                下書きを保存する
              </Button>
              <span role="status" ref={saveStateRef} tabIndex={-1} className="save-state">
                {save.kind === 'saving' && '保存しています…'}
                {save.kind !== 'saving' && save.kind !== 'failed' && unsaved && '保存していない変更があります'}
                {save.kind === 'saved' && !unsaved && `保存しました（${formatTime(save.at)}）`}
                {save.kind === 'failed' && save.message}
              </span>
              {rewriteInBar && rewriteEntryButton}
              {draft.recordId !== null && (
                <Button variant="quiet" disabled={block !== null || confirm !== null || toConfirm || draftStale} onPointerDown={startPress} onClick={(e) => pressDiscard(e.detail)}>
                  下書きを破棄する
                </Button>
              )}
            </div>
            <div className={styles.barFinalize}>
              {firstDraftTab !== undefined && started && block === null && (
                <Button
                  onClick={() => {
                    selectTab(firstDraftTab)
                    document.getElementById(`exam-tab-${firstDraftTab}`)?.focus()
                  }}
                >
                  {orderTabNames[firstDraftTab]}の面を開く
                </Button>
              )}
              <Button
                variant="heavy"
                ref={finalizeButtonRef}
                disabled={cannotFinalizeNow || !canFinalize || finalizeBlockedReason !== null}
                // 進んでいる間は disabled にしない（フォーカスをボタンに残す。UI-7-6）。押しても何もしない（pressFinalize）
                aria-disabled={toConfirm || undefined}
                onPointerDown={startPress}
                onClick={(e) => pressFinalize(e.detail)}
              >
                {finalizeName}
              </Button>
            </div>
          </div>
        )}
        <div className={styles.barTexts}>
          {nrDrafts > 0 && <span>依頼 {nrDrafts}件（下書き）</span>}
          {documentsBar !== null && <span>{documentsBar}</span>}
          {/* 処方の訂正の下書きは記録の確定を止めず、記録の確定では確定しない（prescriptions-ui.md 14.4） */}
          {canPrescribe && rxSummary !== null && rxSummary.correcting > 0 && <span>処方の訂正中：{rxSummary.correcting}件（この確定には入りません）</span>}
          {canPrescribe && (guideSummary.editing ? <Mark kind="caution">{guideSummary.band}</Mark> : <span>{guideSummary.band}</span>)}
          {showEditor && finalizeBlockedReason !== null && started && block === null && <span className={styles.barReason}>{finalizeBlockedReason}</span>}
        </div>
      </footer>

      {confirm !== null && (
        <Dialog title={confirm.versionNumber > 1 ? '訂正を確定する' : '記録を確定する'} onCancel={confirm.phase === 'sending' ? undefined : closeConfirm}>
          <DialogPatient
            name={patient.name}
            nameKana={patient.nameKana}
            patientNumber={<PatientNumber value={patient.patientNumber} />}
            birth={formatBirth(patient.birthDate, patient.age)}
            sex={sexLabels[patient.sex]}
          />
          <DialogContext>
            <span>{encounterLine}</span>
            <span>診療の日時 {formatDateTime(confirm.clinicalAt)}</span>
          </DialogContext>
          {confirm.versionNumber > 1 ? (
            <p>
              第{confirm.versionNumber - 1}版 → 第{confirm.versionNumber}版（第{confirm.versionNumber - 1}版は「訂正済み」として残り、書き換えられません）。
              {/* 「診察終了」から戻した「診察中」の受付では、訂正の確定でも「診察終了」に進む（設計 4.2 の注。PR #924 の M2） */}
              {encounter.status === 'in_examination' ? `受付の状態は「${statusLabels.examination_finished}」になります。` : '受付の状態は変わりません。'}
            </p>
          ) : (
            <p>確定すると、この内容は書き換えられません（直すときは訂正として新しい版になります）。受付の状態は「診察終了」になります。</p>
          )}
          {/* 次回の目安は確定の対象でない（窓の［確定する］は目安を送らない。14.3）ので、送ると隠れる区画には入れない。入力中でも確定は止めない */}
          {canPrescribe && <p className={lineStyles.line}>{guideSummary.editing ? <Mark kind="caution">次回の目安を入力していますが、保存していません。確定しても目安は残りません。</Mark> : guideSummary.band}</p>}
          {/* 中身の区画だけがスクロールする（V-07）。Tab で入れて、キーボードだけで最後まで読める（UI-7-1） */}
          <DialogBody label="確定する記録の内容" bodyRef={confirmBodyRef}>
            {/* この受付の処方・検査の指示・依頼は、開いた直後に送らずに読める区画の先頭に置く（HZ-115。#821 の画面の設計の追補2節）。読めないことを「なし」と読ませない */}
            <div className={lineStyles.lines}>
              {canPrescribe && <RxNow summary={rxSummary} doubt={rxDoubt} sent={confirm.phase !== 'confirm'} />}
              {canPrescribe && (
                <p className={lineStyles.line}>
                  この受付の検査の指示：
                  {labSummary.kind !== 'ok' ? (
                    <Mark kind="caution">確かめられませんでした</Mark>
                  ) : labSummary.finalized === 0 ? (
                    'なし'
                  ) : (
                    `確定 ${labSummary.finalized} 件（${(['same_day', 'next_visit', 'date'] as const)
                      .filter((t) => labSummary.finalizedByTiming[t] > 0)
                      .map((t) => `${labTimingLabels[t] === '日付を決める' ? '日付' : labTimingLabels[t]} ${labSummary.finalizedByTiming[t]}`)
                      .join('・')}）`
                  )}
                  。記録を確定すると、この受付に検査の指示を足せなくなります。
                </p>
              )}
              {canRequestNutrition && (
                <p className={lineStyles.line}>
                  この受付の栄養指導の依頼：
                  {nutritionUnread ? <Mark kind="caution">確かめられませんでした</Mark> : nrSummary.kind === 'ok' && nrSummary.finalized > 0 ? `確定 ${nrSummary.finalized} 件` : 'なし'}
                  。記録を確定すると、この受付に依頼を足せなくなります。
                </p>
              )}
              {/* 注意・理由（500文字まで）・書き直しの行は、区画の外に置くと低い画面でボタンが窓の外に出る */}
              {keptCautions(kept).map((text) => (
                <p key={text} className={lineStyles.line}>
                  <Mark kind="caution">{text}</Mark>
                </p>
              ))}
            </div>
            {confirmCounts.unknown > 0 && <Notice kind="warning">出所の状態を確かめられなかった引用が {confirmCounts.unknown}件あります（確定のときにサーバーが確かめます）。</Notice>}
            {confirm.versionNumber > 1 && <p className={parts.text}>訂正の理由：{confirm.reason}</p>}
            {confirm.rewriteOf !== null && (
              <p>書き直し：取消した記録（{confirm.rewriteOf.voidedAt === null ? '―' : formatDateTime(confirm.rewriteOf.voidedAt)} 取消）から写した文章です。</p>
            )}
            {soapFields.map((f) => (
              <div key={f}>
                <h4 className={parts.fieldTitle}>{soapLabels[f]}</h4>
                <p className={`${parts.text} ${styles.confirmText}`}>{soapText(confirm.soap[f], f === 'objective' && confirm.quotations.length > 0)}</p>
                {f === 'objective' && confirmGroups.length > 0 && (
                  <QuotationBox groups={confirmGroups}>
                    {confirmGroups.map((g) => (
                      <QuotationItem key={g[0].quotationId} group={g} place="confirm" />
                    ))}
                  </QuotationBox>
                )}
              </div>
            ))}
          </DialogBody>
          {confirm.stop !== null && (
            <div ref={stopNoticeRef} tabIndex={-1} className={lineStyles.notice}>
              <Notice kind="error">{confirm.stop.text}</Notice>
            </div>
          )}
          {confirm.phase === 'unknown' && (
            <div className={lineStyles.notice}>
              <Notice kind="warning">確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。</Notice>
            </div>
          )}
          {confirm.phase === 'sending' && <p role="status">確定しています…</p>}
          {confirm.stop === null && confirmCounts.changed > 0 && (
            <DialogCannot>確定できない理由：出所が変わった引用が {confirmCounts.changed}件あります。外すか、今の値で引用し直してください。</DialogCannot>
          )}
          <DialogActions
            cancel={
              <Button disabled={confirm.phase === 'sending'} onClick={closeConfirm}>
                やめる
              </Button>
            }
            action={
              confirm.phase === 'unknown' ? (
                <Button variant="heavy" onClick={() => void sendFinalize(confirm)}>
                  確定されたか確かめる
                </Button>
              ) : (
                <Button variant="heavy" disabled={confirm.phase === 'sending' || confirmCounts.changed > 0 || (confirm.stop !== null && !confirm.stop.retry)} onClick={() => void sendFinalize(confirm)}>
                  {confirm.versionNumber > 1 ? '訂正を確定する' : '確定する'}
                </Button>
              )
            }
          />
        </Dialog>
      )}
      {templateOpen !== null && (
        <TemplateDialog
          patient={patient}
          destination={templateOpen.destination}
          current={form}
          readOnly={templateOff}
          replaced={templateOpen.round !== draftRound}
          onCancel={() => setTemplateOpen(null)}
          onInsert={insertTemplate}
        />
      )}
      {voidTarget !== null && (
        <ReasonDialogFrame
          title="記録を取消にする"
          patient={patient}
          lines={[
            `${encounterLine}　受付の状態：${statusLabels[encounter.status]}`,
            `記録${voidTarget.index + 1}　第${voidTarget.version.versionNumber}版（確定：${staffName(voidTarget.version.finalizedBy)} ${formatDateTime(voidTarget.version.finalizedAt)}）　診療の日時 ${formatDateTime(voidTarget.version.clinicalAt)}`,
          ]}
          reasonLabel="取消の理由*"
          actionLabel="取消にする"
          sendingLabel="取消しています…"
          sending={voidTarget.sending}
          error={voidTarget.error}
          onCancel={() => setVoidTarget(null)}
          onSubmit={(reason) => void sendVoid(reason)}
        >
          <DialogBody label="取消する記録の内容">
            {/* 取消す版の中身を先頭に置く：同じ受付に記録が2件あるとき、開いた直後に取り違えに気づけるように（16.5。#821） */}
            <SoapView
              soap={voidTarget.version}
              quoted={voidTarget.version.quotations.length > 0}
              quotations={<FinalizedQuotations quotations={voidTarget.version.quotations} place="own" patient={patient} accessReason={accessReason} />}
            />
            <p>取消した記録は消えません。「取消」の印と理由をつけて残り、元に戻せません。</p>
            {canPrescribe && rxSummary !== null && rxSummary.finalized + rxSummary.drafts > 0 && (
              <p>
                この受付の処方（確定 {rxSummary.finalized}件・下書き {rxSummary.drafts}件）は、記録を取消しても取消されません。
              </p>
            )}
            {canPrescribe && rxSummary === null && <p>この受付の処方が残っているかを確かめられませんでした（記録を取消しても、処方は取消されません）。</p>}
            {canPrescribe && labSummary.kind === 'ok' && labSummary.finalized > 0 && (
              <p>
                この受付の検査の指示（確定 {labSummary.finalized} 件）は、記録を取消しても取消されません。別の患者の指示なら、検査の面で［取消にする］を使ってください（取消さないと、次の受付で「本日の検査あり」と出ます）。
              </p>
            )}
            {canPrescribe && labSummary.kind !== 'ok' && <p>この受付の検査の指示が残っているかを確かめられませんでした（記録を取消しても、検査の指示は取消されません）。</p>}
            {canRequestNutrition && nrSummary.kind === 'ok' && nrSummary.finalized > 0 && (
              <p>
                この受付の栄養指導の依頼（確定 {nrSummary.finalized} 件）は、記録を取消しても取消されません。別の患者の依頼なら、依頼の面で［取消にする］を使ってください（取消さないと、管理栄養士の一覧に出たままです）。
              </p>
            )}
            {canRequestNutrition && nrSummary.kind !== 'ok' && <p>この受付の栄養指導の依頼が残っているかを確かめられませんでした（記録を取消しても、依頼は取消されません）。</p>}
            <p>書き直せるのは、同じ日（{formatDateOf(encounter.acceptedAt)}）の受付だけです。別の日の受付には書き直せません。</p>
          </DialogBody>
          {/* 短い記録でも送らないと見えなくなるので、戻せないこと・残るもの・書き直しでないことは、区画の外（理由の欄のすぐ上）に留める（HZ-118。16.5）。
              高さ 660 の画面で区画に4行ほど残すため、残るものは1行、書き直しの文は2行に収まる長さにする（詳しい文は区画の中） */}
          <div className={styles.voidNotes}>
            <p>
              <strong>取消は元に戻せません。</strong>
              <VoidLeft
                items={[
                  ...(canPrescribe ? [{ name: '処方', count: rxSummary === null ? null : rxSummary.finalized + rxSummary.drafts }] : []),
                  ...(canPrescribe ? [{ name: '検査の指示', count: labSummary.kind === 'ok' ? labSummary.finalized : null }] : []),
                  ...(canRequestNutrition ? [{ name: '依頼', count: nrSummary.kind === 'ok' ? nrSummary.finalized : null }] : []),
                ]}
              />
            </p>
            <p>
              <strong>取消は、正しい患者への書き直しではありません。</strong>
              別の患者の記録なら、取消の後に、正しい患者の同じ日の受付を開き、［取消した記録を写して書き直す］を押してください。
            </p>
          </div>
        </ReasonDialogFrame>
      )}
      {discardOpen !== null && (
        <ReasonDialogFrame
          title="下書きを破棄する"
          patient={patient}
          lines={[
            `${encounterLine}　${discardShown.versionNumber > 1 ? `訂正の下書き（第${discardShown.versionNumber}版）` : discardShown.rewriteOf !== null ? '書き直しの下書き' : '下書き'}${discardShown.lastDraftedAt !== null ? `　最後に保存 ${formatTime(discardShown.lastDraftedAt)}` : ''}`,
            '破棄した下書きは戻せません。破棄したことと理由は記録に残ります。保存していない変更も破棄されます。',
            ...(discardShown.versionNumber > 1 ? [`元の確定した版（第${discardShown.versionNumber - 1}版）はそのまま残ります。`] : []),
          ]}
          reasonLabel="破棄の理由*"
          actionLabel="破棄する"
          sendingLabel="破棄しています…"
          sending={discardOpen.sending}
          error={discardOpen.error}
          onCancel={() => setDiscardOpen(null)}
          onSubmit={(reason) => void sendDiscard(reason)}
        >
          {discardShown.other && (
            <Notice kind="warning">この画面で先に見ていた下書きとは別の下書きです（別の画面で書いたもの）。残す文がないか、欄の内容を確かめてから破棄してください。</Notice>
          )}
        </ReasonDialogFrame>
      )}
      {revertOpen && revertOption !== null && onReopen !== undefined && (
        <RevertDialog
          row={{
            encounterId: encounter.encounterId,
            patientId: encounter.patientId,
            status: encounter.status,
            statusSequence: encounter.statusSequence,
            revert: encounter.revert,
            name: patient.name,
            nameKana: patient.nameKana,
            patientNumber: patient.patientNumber,
            birthDate: patient.birthDate,
            age: patient.age,
            sex: patient.sex,
            acceptedAt: encounter.acceptedAt,
            department: encounter.department,
            attendingPhysician: encounter.attendingPhysician,
            visitKind: encounter.visitKind,
          }}
          labels={statusLabels}
          onClose={(reload) => {
            setRevertOpen(false)
            // 別の職員が先に変えた・読めなかったなど、サーバーの状態が画面と違うと分かったときは開き直す
            if (reload) onReopen('')
          }}
          onDone={(result) => {
            setRevertOpen(false)
            const done = revertDoneText(patient, statusLabels, result.revertedAt, result.from, result.to)
            const left = result.openWork.length > 0 ? `この受付に残っているもの：${openWorkSummary(result.openWork)}。別の患者のものなら、それぞれの面で取消・破棄してください。` : ''
            onReopen(left === '' ? done : `${done}${left}`)
          }}
        />
      )}
    </section>
    </ReopenPlaceContext>
  )
}

function SoapBox({
  field,
  value,
  readOnly,
  inputRef,
  onChange,
  onBlur,
  changed = false,
  mark = null,
}: {
  /** 欄の見出しの後ろの印（テンプレートで足した行数）。 */
  mark?: ReactNode
  field: SoapField
  value: string
  readOnly: boolean
  inputRef?: RefObject<HTMLTextAreaElement | null>
  onChange: (value: string) => void
  onBlur: () => void
  /** 訂正の下書きで、元の版と文字が違う欄か（画面で比べるだけ。16.4）。 */
  changed?: boolean
}) {
  const id = `soap-${field}`
  const left = fieldMaxLength - value.length
  return (
    <div className={`${parts.box} soap-box`}>
      <label htmlFor={id}>
        {soapLabels[field]}
        {changed && '（変更あり）'}
        {mark}
      </label>
      <textarea id={id} ref={inputRef} value={value} readOnly={readOnly} maxLength={fieldMaxLength} rows={6} onChange={(e) => onChange(e.target.value)} onBlur={onBlur} />
      {left < fieldMaxLength * 0.1 && <p className={parts.hint}>あと {left} 文字</p>}
    </div>
  )
}
