// 業務画面の枠（#93）。ログイン後のすべての業務画面は、この枠の中に描く。
// 枠の上部に、開いている患者を示す領域（REQ-204）を必ず置く。左に業務の行き先の列を置く（#87。docs/specs/patients-ui.md 2.3節）。
// 帯1には利用者の氏名と職種、「ロック」「ログアウト」を置く（#185。docs/specs/web-shell.md 2.0節、ui-guidelines.md UI-2-2・UI-2-3）。
// 権限の一覧は PermissionProvider で配り、画面の要素は Can で出し分ける。出し分けは表示の補助で、
// 許可の判断はサーバーが行う（ADR-0005。src/auth/Can.tsx の説明を参照）。
//
// 「患者を開く」はどの経路からでも openPatient を通る（2.2節）：詳細を1回で読み、開く理由が要れば選ばせ、
// 開くことが決まってから前の患者を閉じる。開いている患者はこのタブだけが持ち、URL に患者の情報を入れない。
import { emptyMemo, type DraftMemo, type DraftMemory } from '../records/draftMark'
import { AllDraftsScreen } from '../unfinalizedRecords/AllDraftsScreen'
import { fetchMyDraftCount, NUTRITION_GUIDANCE, PHYSICIAN_ADDENDUM, type MyDraftRow } from '../unfinalizedRecords/api'
import { MyDraftsScreen, type DraftKey } from '../unfinalizedRecords/MyDraftsScreen'
import { useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { PermissionProvider } from '../auth/Can'
import { rolesText } from '../auth/roles'
import { UnauthorizedError, type Session } from '../auth/session'
import { fetchReviewCount, ForbiddenError, getPatient, NetworkError, type AccessReason, type Candidate, type IdentityRow, type PatientDetail, type PatientId, type Registered, type ReviewItem } from '../patients/api'
import { digitsOnly, formatBirth, formatPatientNumber, orNone, sameText } from '../patients/format'
import { LinksScreen, ReviewsScreen } from '../patients/ListScreens'
import { PatientScreen, type ReloadPatient } from '../patients/PatientScreen'
import { mergeLostText, type MergeLoss, type MergeWatch } from './mergeLoss'
import { CANDIDATE_CLOSED, RECORDING_BLOCKED, registerLostText, type CompareStage, type RegisterLoss } from '../patients/compareStep'
import { ReasonDialog } from '../patients/ReasonDialog'
import { RegisterScreen } from '../patients/RegisterScreen'
import { lateRegistrationKind, lateRegistrationText, latePatientId, leftRegistration, putLateRegistration, type LateRegistration, type RegistrationResult, type SentRegistration } from '../patients/lateRegistration'
import { hasInput, newRegState, validateForm, type RegState } from '../patients/registration'
import { SearchScreen } from '../patients/SearchScreen'
import { BillingScreen } from '../billing/BillingScreen'
import { BillingSettingsScreen } from '../billing/BillingSettingsScreen'
import { ReceiptMatchScreen } from '../billing/ReceiptMatchScreen'
import { ReceiptVisitsScreen } from '../billing/ReceiptVisitsScreen'
import { fetchBillingSettings, type ReceiptVisitOwner, type ReceiptVisitRow } from '../billing/receiptVisitsApi'
import { todayIso } from '../billing/receiptFormat'
import { afterAddendaChange, type AddendaChanged, type LeftAddenda } from '../records/addendaDirty'
import { ExamScreen, type ExamFlushResult } from '../records/ExamScreen'
import { leaveExamLines, type ExamLeft } from '../records/leaveExam'
import { PreinterviewScreen } from '../records/PreinterviewScreen'
import { noHistoryFilter, type HistoryFilter } from '../records/api'
import { HistoryScreen } from '../records/HistoryScreen'
import type { LatePrint } from '../records/RecordPrintDialog'
import { TemplateManageScreen } from '../records/TemplateManageScreen'
import { fetchEncounter, type EncounterRow, type TodayEncounter } from '../reception/api'
import type { EncounterScreen } from '../reception/openActions'
import { ReceptionListScreen } from '../reception/ReceptionListScreen'
import { StatusLabelSettingsScreen } from '../reception/StatusLabelSettingsScreen'
import { FacilityProfileScreen } from '../facility/FacilityProfileScreen'
import { CareSettingsScreen } from '../care/CareSettingsScreen'
import { fetchOpenCorrections } from '../prescriptions/api'
import { OpenCorrectionsScreen, type OpenCorrectionTarget } from '../prescriptions/OpenCorrectionsScreen'
import { PatientSlipsScreen, SlipAttentionScreen, type OpenAttention, type OpenSlips } from '../prescriptions/SlipLists'
import { getAttentionCount } from '../prescriptions/slipsApi'
import { SlipsScreen } from '../prescriptions/SlipsScreen'
import { StatusLabelsProvider } from '../reception/StatusLabelsProvider'
import type { AppointmentListRow, AppointmentRow } from '../appointments/api'
import { AppointmentListScreen } from '../appointments/AppointmentListScreen'
import { identityText, PatientsEnvContext } from '../patients/env'
import { Button, formatDate, formatDateOf, formatDateTime, formatTime, Notice, PatientNumber, ZeroLook } from '../ui'
import { PatientBanner, type PatientRef } from './PatientBanner'
import { parseAllergies, parseMedical, type Allergies, type MedicalBackground } from '../patients/background/api'
import { AllergyBanner } from '../patients/background/AllergyBanner'
import { allergyLook } from '../patients/background/allergyMark'
import { AllergySection, MedicalSectionView } from '../patients/background/Sections'
import { summaryText } from '../patients/background/text'
import { hhmm, useBackgroundRead, type ReadView } from '../patients/background/useBackgroundRead'
import { InsuranceNotice, InsuranceSection, type InsuranceFocus, type InsuranceStage } from '../patients/insurance/InsuranceSection'
import { useInsuranceRead } from '../patients/insurance/useInsuranceRead'
import { dialogIsOpen, LeavingContext, type Leaving } from './leaving'
import { useNavScroll } from './navScroll'
import { useReasonAsks } from './reasonAsks'
import { EnvironmentBadge } from './EnvironmentBadge'
import { SystemStatusPanel } from './SystemStatusPanel'
import { LeaveDialog } from './LeaveDialog'
import { UnsavedContext, unsavedInputs, useBrowserLeavePrompt, useReportUnsaved, type BackgroundInput, type HoldUnsaved } from './unsaved'
import styles from './Workspace.module.css'
import { CareListScreen, type OpenTaskRequest } from '../care/CareListScreen'
import { newCareListCache } from '../care/listCache'
import { CareTaskScreen, type ContactInput } from '../care/CareTaskScreen'
import { MetricListScreen } from '../care/metrics/MetricListScreen'
import { MetricsScreen, type ListSection, type MetricsMemo } from '../care/metrics/MetricsScreen'
import type { Drill } from '../care/metrics/api'
import { UnbookedListScreen } from '../nextVisit/UnbookedListScreen'
import type { GuideSource } from '../nextVisit/useGuideSource'
import { getUnmatchedCount, type UnmatchedCount } from '../labMatching/api'
import { LabImportScreen } from '../labMatching/LabImportScreen'
import { LabLinkScreen } from '../labMatching/LabLinkScreen'
import { LabReportScreen } from '../labMatching/LabReportScreen'
import { LabSourcesScreen } from '../labMatching/LabSourcesScreen'
import { LabUnmatchedScreen, type LinkedNotice, type SearchedPatient } from '../labMatching/LabUnmatchedScreen'
import { navCountText } from '../labMatching/text'
import { LabPendingScreen, type LabPendingScope, type OpenLabReport, type OpenPatientHistory } from '../labResults/LabPendingScreen'
import { LabResultsScreen } from '../labResults/LabResultsScreen'
import { LabFollowUpListScreen, type LabFollowUpScope, type OpenLabFollowUp } from '../labFollowUps/LabFollowUpListScreen'
import { LabFollowUpsScreen } from '../labFollowUps/LabFollowUpsScreen'
import { getFollowUpCount, type FollowUpCount } from '../labFollowUps/listApi'
import { getPendingCount, type PendingCount } from '../labResults/pendingApi'
import { fetchConditions, type CarePatient, type PatientKey } from '../care/api'
import { visitConditionsState, type VisitConditions } from '../care/nextVisitGuide'
import { fetchUnreadCount } from '../nutritionRecords/api'
import { NutritionReadScreen } from '../nutritionRecords/NutritionReadScreen'
import { DOCUMENT_LOST, type LockGuard } from '../documents/lockGuard'
import { CountsBoard, documentsNavText, useCounts } from '../documents/documentCounts'
import { DocumentsScreen } from '../documents/DocumentsScreen'
import { DocumentWriteScreen } from '../documents/DocumentWriteScreen'
import type { LateWrite } from '../documents/draftSession'
import { addDocumentLate, type DocumentLate } from '../documents/lateNotices'
import { LATE_SAVE_FAILED } from '../documents/text'
import { NutritionRecordScreen, type NutritionEntry, type NutritionFlushResult } from '../nutritionRecords/NutritionRecordScreen'
import { NutritionUnreadScreen, type OpenNutritionRecord } from '../nutritionRecords/NutritionUnreadScreen'
import { NutritionRequestScreen } from '../nutritionRequests/NutritionRequestScreen'
import { QuestionnaireItemsScreen } from '../questionnaires/QuestionnaireItemsScreen'
import { MeasurementItemsScreen } from '../records/MeasurementItemsScreen'
import { DocumentSettingsScreen } from '../documents/DocumentSettingsScreen'
import { DepartmentSettingsScreen } from '../reception/DepartmentSettingsScreen'
import { FollowUpKindSettingsScreen } from '../labFollowUps/FollowUpKindSettingsScreen'
import { QuestionnaireScreen } from '../questionnaires/QuestionnaireScreen'
import { lostOnLockText } from '../questionnaires/text'
import { AccountDialog } from '../staff/AccountDialog'
import { getNoticeCounts, type NoticeCounts } from '../staff/api'
import { PrivilegesScreen } from '../staff/PrivilegesScreen'
import { SecurityReviewScreen } from '../staff/SecurityReviewScreen'
import type { StaffFilter } from '../staff/rules'
import { StaffChangesScreen } from '../staff/StaffChangesScreen'
import { StaffDetailScreen } from '../staff/StaffDetailScreen'
import { StaffListScreen } from '../staff/StaffListScreen'
import { StaffRegisterScreen } from '../staff/StaffRegisterScreen'
import { valueLostText } from '../staff/text'
import { StaffEnvContext, type ShownValue, type StaffEnv } from '../staff/use'
import { NutritionWorklistScreen, type OpenNutritionRequest } from '../nutritionRequests/NutritionWorklistScreen'

type Props = {
  session: Session
  /** このタブで開いていた患者（ロックを解いた後に読み直す）。 */
  patient: PatientRef | null
  onUnauthorized: () => void
  /** 403 を受けた：セッションを問い直し、ロック中ならロック画面に移す（UI-6-6）。 */
  onForbidden?: () => void
  onPatientChange?: (patient: PatientRef | null) => void
  /** 問診の画面の保存していない入力が、同じ利用者のロックで消えた後か（questionnaire-intake.md 17.16 の Q3）。 */
  questionnaireLost?: boolean
  /** 文書を書く画面の入力が、ロックで消えた（あったかどうかだけ。documents.md 28節）。 */
  documentLost?: boolean
  documentLock?: LockGuard
  /** 問診の画面に、保存していない入力があるか（ロックで消えたことを、解いた後に知らせるため）。 */
  onQuestionnaireDirtyChange?: (dirty: boolean) => void
  /** 職員の管理で、値の窓（仮のパスワード・認証アプリの鍵）を出したまま、ロックで消えた（だれの何か。値は持たない。staff-administration.md 20.8）。 */
  staffValueLost?: ShownValue | null
  /** 値の窓が出ている間だけ、だれの何かを渡す。閉じたら null。 */
  onStaffValueShown?: (value: ShownValue | null) => void
  /** 患者の登録の途中の入力が、同じ利用者のロックで消えた後か（あったかどうかだけ。中身も、照らし合わせていた候補の患者も持たない。patients-ui.md 4.3。#1510）。 */
  registerLost?: RegisterLoss
  /** ロックで消えた、まだ選んでいない欄・選ばなかった文（どの記録の・どの受付か）。閉じたか、その受付の記録を開いたら onMergeLostSeen で外す（#1598）。 */
  mergeLost?: readonly MergeLoss[]
  onMergeLostSeen?: (gone: readonly MergeLoss[]) => void
  /** ロックで消えるものの今（診察・栄養指導の記録の画面が知らせる）と、画面が消えた後に分かったもの。 */
  onMergeLeft?: (loss: MergeLoss, left: boolean) => void
  onMergeLate?: (loss: MergeLoss) => void
  /** 患者の登録の途中か（ロックで消えたことを、解いた後に知らせるため）。 */
  onRegisterInputChange?: (loss: RegisterLoss) => void
  /** 帯1の「ロック」（UI-2-3）。自動ロックと同じ経路で、サーバーにロックを知らせてロック画面に移す（App が行う）。 */
  onLock: () => void
  /**
   * 帯1の「ログアウト」（UI-2-3、authentication.md 3.5節）。サーバーのセッションを終えてからログイン画面に移す（App が行う）。
   * 終えられなかったら例外で返し、この画面のまま知らせる。
   */
  onLogout: () => Promise<void>
}

type View =
  | 'home'
  | 'reception'
  | 'appointments'
  | 'search'
  | 'register'
  | 'patient'
  | 'reviews'
  | 'links'
  | 'exam'
  | 'preinterview'
  | 'questionnaire'
  | 'billing'
  | 'history'
  | 'receiptVisits'
  | 'receiptMatch'
  | 'billingSettings'
  | 'statusLabelSettings'
  | 'care'
  | 'careTask'
  | 'careMetrics'
  | 'careMetricList'
  | 'labPending'
  | 'labResults'
  | 'labFollowUps'
  | 'labFollowUpList'
  | 'unbooked'
  | 'slips'
  | 'slipAttention'
  | 'openCorrections'
  | 'patientSlips'
  | 'facilityProfile'
  | 'careSettings'
  | 'nutritionList'
  | 'nutritionRequest'
  | 'nutritionRecord'
  | 'nutritionUnread'
  /** 記録の下書き（RD1。自分の分）・全職員の記録の下書き（RD2。管理者）（unfinalized-records.md 12節。#1599）。 */
  | 'recordDrafts'
  | 'allRecordDrafts'
  | 'nutritionReading'
  | 'documentWrite'
  | 'documents'
  | 'recordTemplates'
  | 'facilityTemplates'
  | 'labImport'
  | 'labUnmatched'
  | 'labLink'
  | 'labReport'
  | 'labSources'
  | 'questionnaireItems'
  | 'measurementItems'
  | 'documentSettings'
  | 'departmentSettings'
  | 'followUpKindSettings'
  | 'staffList'
  | 'staffDetail'
  | 'staffRegister'
  | 'staffChanges'
  | 'privileges'
  | 'securityReview'

/** 今出ている画面をもう一度選んでも、開き直さずにそのままにする画面（入力を持つもの）。過去の記録・新しい患者の登録などは開き直すので、入れない（確かめてから捨てる）。 */
const staysWhenPressedAgain: readonly View[] = [
  'patient', 'exam', 'preinterview', 'questionnaire', 'recordTemplates', 'facilityTemplates', 'questionnaireItems', 'measurementItems', 'documentSettings', 'departmentSettings', 'followUpKindSettings', 'staffRegister', 'billingSettings', 'statusLabelSettings', 'facilityProfile',
]

/** 開いている患者がいないと出せない画面（「開いている患者」の組）。 */
const patientViews: readonly View[] = [
  'patient', 'exam', 'preinterview', 'questionnaire', 'billing', 'history', 'labResults', 'labFollowUps', 'slips', 'patientSlips', 'nutritionRequest', 'nutritionRecord', 'nutritionReading', 'documentWrite', 'documents',
]

/** 職員の管理の画面（一覧の下に開く職員・登録を含む。左の列では「職員の管理」を今の画面として示す）。 */
const staffListViews: readonly View[] = ['staffList', 'staffDetail', 'staffRegister']

/**
 * 照合できなかった結果の一覧（LM1）と、そこから進む画面（LM2・LM3）。探している患者（継続管理の作業から来たとき）と結び付けた後の知らせは、
 * この間だけ持ち、ほかの画面へ移ったら消す（lab-results-import.md 13.5。消し忘れないよう、画面を替える口 setView で消す）。
 */
const labMatchingViews: readonly View[] = ['labUnmatched', 'labLink', 'labReport']

/** 離れる前の確かめを出した操作。見出し・ボタン・文の言葉を操作の名前に合わせるために使う。 */
type LeaveAction = 'move' | 'logout'
/** 追記の下書きの書きかけがある画面。 */
type AddendaPlace = 'exam' | 'history'
/** 離れる前の確かめ。left：診察画面に保存できずに残っているもの（文は出すときに作る）。addenda：この確かめが名指す、追記の下書きの書きかけ。 */
type LeavePrompt = {
  readonly action: LeaveAction
  readonly message: string | readonly string[] | { readonly left: readonly ExamLeft[] }
  readonly addenda?: LeftAddenda & { readonly of: AddendaPlace }
  readonly proceed: () => void
}
/** 出している確かめ。n は確かめごとに変わり、窓を作り直す。follows：前の確かめに替わって出た（続けての押しを受けない。LeaveDialog）。 */
type ShownLeavePrompt = LeavePrompt & { readonly n: number; readonly follows: boolean }
/** 登録の途中で離れる前の確かめの文（patients-ui.md 4.2・4.4節）。送った後は「登録されていません」と書かない（登録は取り消されない。HZ-003）。 */
function registerLeaveText(phase: RegState['phase'] | 'comparing', action: LeaveAction): string {
  const logout = action === 'logout'
  const verb = logout ? 'ログアウトしますか' : '移りますか'
  if (phase === 'comparing') return `登録の途中です。入力を捨てて${verb}。`
  if (phase === 'sending')
    return `登録を送りました。できたかどうかは、まだこの画面に出ていません。${
      logout ? 'ログアウトしても登録は取り消されませんが、結果の知らせは出ません。この画面に残って、結果を待ってください。' : '移っても、登録は取り消されません。結果は、移った先の画面の上に出します。'
    }`
  if (phase === 'reused')
    return `この登録の画面から、既に患者が登録されています。${
      logout ? 'ログアウトすると、この案内は消えます。先に、登録された患者を確かめてください。' : '移ると、入力した内容は消えます。登録された患者の確かめ方は、移った先の画面の上に出します。'
    }`
  return `入力した内容は登録されていません。入力を捨てて${verb}。`
}
const addendumSavedText = '追記の下書きは保存できました。保存していない入力はもうありません。'
/**
 * 確かめの文。出ている間に追記の書きかけがすべて保存できたら（保存の成功の応答を受け取ったときだけ）、残っているものだけにする。
 * 1つも残らなければ空。保存できた入力を「失われます」と書き続けない（UI-4-7）。欄が消えただけの入力は失われているので、文を変えない（HZ-185）。
 */
function linesOf(p: LeavePrompt): readonly string[] {
  const allSaved = p.addenda?.allSaved === true
  if (typeof p.message === 'string') return allSaved ? [] : [p.message]
  if (!('left' in p.message)) return p.message
  const left = p.message.left.filter((x) => x !== 'addendum-input' || !allSaved)
  return left.length === 0 ? [] : leaveExamLines(left, p.action === 'logout' ? 'ログアウトすると' : '離れると')
}

/** token：この患者をこの回に開いたことの印。開き直すたび・閉じるたびに変わる（読み直しの応答を、頼んだときの「開いた回」に当てるため）。 */
/**
 * stage：登録の重複の候補を照らし合わせている段（同じ人かをまだ決めていない）。登録の入力もここが持つ。段の間かどうかはこの1つだけで決めるので、
 * 段が消えるのは、同じ人と決めたとき・この患者を閉じたとき・別の患者を開けたときだけになる（開いたまま段だけが消えない。patients-ui.md 4.3。#1510・HZ-005）。
 */
type Opened = { ref: PatientRef; detail: PatientDetail; token: number; stage: CompareStage | null }

/** 節K1・K2（アレルギー・既往歴）に渡す、開いている患者。 */
const backgroundWho = ({ ref, detail }: Opened) => ({
  patientId: ref.patientId,
  name: detail.name,
  patientNumber: detail.patientNumber,
  accessReason: ref.accessReason,
  identity: { nameKana: detail.nameKana, birthDate: detail.birthDate, age: detail.age, sex: detail.sex },
})

/** 候補を照らし合わせる段。候補の一覧（B2）の登録の入力がなければ、段は作れない。 */
function compareStageOf(reg: RegState | null): CompareStage | null {
  if (reg === null || reg.phase !== 'candidates') return null
  const { body } = validateForm(reg.form)
  return body === null ? null : { reg, input: body }
}

/** 帯2の、患者を切り替えた知らせの初め（UI-3-6）。 */
const SWITCHED = '患者を切り替えました'
/** この画面の訂正が受け付けられた後だけの、帯2の文の頭（#1351）。 */
const CORRECTED = '基本情報を訂正しました'

type Load = { kind: 'ok'; detail: PatientDetail } | { kind: 'reason' } | { kind: 'failed'; message: string }

const BACK_TO_DRAFTS = '記録の下書きに戻る'

const PERM = {
  read: 'patient.basic.read',
  register: 'patient.register',
  reviews: 'patient.register.view',
  links: 'patient.duplicate_flag.view',
  /** 受付一覧（画面R1。docs/specs/visit-flow.md 14.2節）。医師・看護師・医事職員。 */
  reception: 'appointment.manage.view',
  /** 会計連携（画面B。visit-flow.md 14.2節）を見る。医師・看護師・医事職員。操作（billing.operate）は画面の中で出し分ける。 */
  billing: 'billing.operate.view',
  /** 過去の記録（画面H。docs/specs/record-history.md）。医師・看護師・管理栄養士。 */
  history: 'record.history.read.view',
  /** 結果への対応（LF2。docs/specs/lab-result-followups.md 13.2）：看護師・医事職員・医師、管理栄養士は読むだけ。 */
  labFollowUps: 'lab_result.respond.view',
  /** 検査結果を確認済みにする（docs/specs/lab-results-review.md 7.5。医師だけ）。診察画面の［検査結果］のタブ（LX）に［確認済みにする］を出す。 */
  labConfirm: 'lab_result.confirm',
  /** 未確認の結果の一覧（LP）と左の列の件数（lab-results-review.md 7.3・7.4・13.7。医師だけ）。 */
  labPending: 'lab_result.confirm.view',
  /** 検査結果の取り込み・結び付け・取消（LI1・LM2・LC2。lab-results-import.md 8節。医師・看護師・医事職員）と、照合できなかった結果を見る（LM1・LM3・左の列の件数）。 */
  labImport: 'lab_result.import',
  labUnmatched: 'lab_result.import.view',
  /** 医師の記録を書く（画面H の追記の入口。#548 の AD-1。医師だけ。表示の補助で、最後はサーバーの 403）。 */
  recordWrite: 'record.physician.write',
  /** 栄養指導の記録を書く（管理栄養士）。どちらかを持つ職員に、自分の下書きの一覧（RD1）と件数を出す（unfinalized-records.md 12.1）。 */
  nutritionWrite: 'record.nutrition.write',
  /** 全職員の記録の下書きの一覧（RD2。管理者）。 */
  allRecordDrafts: 'record.unfinalized.read_all',
  /** 確定した記録の版を印刷する（画面H の［この版を印刷する］。documents.md 7.4・8節。医師だけ。表示の補助で、最後はサーバーの 403）。 */
  recordPrint: 'record.version.print',
  /** 予約一覧（画面AP1。appointments.md 13.2）。どちらかの権限（管理栄養士は栄養指導の予約だけ）。 */
  appointments: 'appointment.manage.view',
  nutritionAppointments: 'appointment.manage.nutrition.view',
  /** 栄養指導の予約を取る（管理栄養士はこれだけを持つ。診察の予約を取るのは createEncounter と同じ権限）。 */
  bookNutrition: 'appointment.manage.nutrition',
  /** 保険を読む（docs/specs/insurance.md 5節。医師・看護師・医事職員）と、書く（医事職員）。 */
  insuranceView: 'insurance.record.view',
  insuranceRecord: 'insurance.record',
  /** アレルギー（薬・その他）と既往歴・他院の処方薬を見る（docs/specs/patient-background.md 5.4節）。 */
  allergy: 'allergy.record.view',
  /** 食物アレルギーを見る。 */
  foodAllergy: 'allergy.record.food.view',
  /** 処方を読む・書く（docs/specs/prescriptions.md 7節。医師だけ）。診察画面の処方の面を出す。 */
  prescription: 'order.confirm.view',
  /** 処方箋（画面 PS・この患者の処方箋・処方箋の対応待ち。docs/specs/prescription-slips.md 9節・17.1）を見る。医師・医事職員。 */
  slipsView: 'prescription.print.view',
  /** 処方箋の発行・再発行・交付・始末の記録。 */
  slipsPrint: 'prescription.print',
  /** 訂正の後の版の処方箋を出さないと記録する（医師だけ）。 */
  slipsWaive: 'order.confirm',
  /** 予診を記録する（看護師・医師は全部、管理栄養士は身長・体重だけ。中身の確かめはサーバー。preinterview.md 8節。#531）。 */
  preinterviewRecord: 'preinterview.record.height_weight',
  /** 聞き取りを記録する（医師・看護師）。予診のテンプレートの呼び出しと管理はこれで出し分ける（#993。管理栄養士は持たない）。 */
  preinterviewInterview: 'preinterview.record',
  /** 予診を読む（どちらかの権限。管理栄養士は身長・体重だけが返る）。 */
  preinterviewRead: 'preinterview.record.height_weight.view',
  /** 問診の取り込みと確認（画面Q。questionnaire-intake.md 8節・17.13）。書き込みは医事職員・看護師・医師、読むだけは管理栄養士も。 */
  questionnaireWrite: 'questionnaire.import',
  questionnaireRead: 'questionnaire.import.view',
  /** 本日の検査（段L5。lab-orders-ui.md 9節）を見る。医師・看護師。 */
  specimenCollectView: 'specimen.collect.view',
  /** 今の病名を読む（段D6。diseases-ui.md 14.6）。看護師・管理栄養士。医師は診察画面の面D1 を使う。 */
  diseaseRead: 'disease.read.view',
  /** レセコンの受付の一覧と照らし合わせ（画面L1・L2。billing-link-m3-ui.md 2節）。医事職員。持ち主の設定が receipt_system のときだけ行き先の列に出す。 */
  receiptVisits: 'billing.operate',
  /** レセコンの受付から ZERO の受付を作る（形A。表示の補助で、最後はサーバーの 403）。 */
  createEncounter: 'appointment.manage',
  /** 会計連携の設定の画面（#429 の受入条件1）。読むのは管理者、変えるのは settings.update。 */
  settingsRead: 'settings.read',
  settingsUpdate: 'settings.update',
  /** 会計連携の診療科・医師の対応づけ（#1641）。 */
  billingMappingManage: 'billing.mapping.manage',
  /** 継続管理（画面K1・K2。care-followup.md 12.3）。開くと抽出を動かすので care.extraction.run も要る（どちらも同じ職種）。 */
  careRead: 'care.task.read',
  careExtract: 'care.extraction.run',
  careHandle: 'care.task.handle',
  careEnrollment: 'care.enrollment.manage',
  /**
   * 栄養指導の一覧と依頼（NW1・NQ1。lab-orders-and-nutrition-requests.md 14.3。管理栄養士だけ）。医師・看護師は API では読める（.view）が出さない：
   * 一覧を読むだけで患者ごとに閲覧の記録が残り、使う場面もないため。
   */
  nutrition: 'record.nutrition.write',
  /** 栄養指導の記録を読む（nutrition-records.md 15.8・15.9。未読の一覧は、この権限を持つ医師にだけ出す）。 */
  nutritionRead: 'record.nutrition.write.view',
  /** 文書（療養計画書・紹介状）を書く（診察画面の「文書」のタブと、書く画面 DW。docs/specs/documents.md 8節。医師だけ）。 */
  documentWrite: 'document.write.view',
  documentPrint: 'document.print.view',
  // 職員の管理（staff-administration.md 20.2）。出し分けの補助で、許可はサーバーが決める
  staffRead: 'staff.read',
} as const

/** 帯2と同じアレルギーの文（処方の確定の確かめに出す。prescriptions-ui.md 5節）。読み込めないときは「ない」と読める文にしない。 */
function allergyLine(view: ReadView<Allergies>): string {
  if (view.phase === 'ok') return summaryText(view.data)
  if (view.phase === 'loading') return 'アレルギー：読み込んでいます…'
  if (view.phase === 'off') return 'アレルギー：この職種では表示しない'
  // 帯2と同じ文にする（HZ-408。面の文と帯2の文を食い違わせない）。
  if (view.phase === 'stale') return `アレルギー：読み直せていません（最後に読めたのは ${hhmm(view.lastReadAt)}）`
  return 'アレルギー：読み込めなかった（記録がないのではない）'
}

/** 読み直しで「変わった」を見分けるための印（まとめ・区分の版・件の版。8.1節）。 */
const allergySignature = (a: Allergies) =>
  JSON.stringify([a.summary, a.categories.map((c) => [c.category, c.stateEventId, c.entries.map((e) => e.versionId)]), a.linkedPatients])
const medicalSignature = (m: MedicalBackground) =>
  JSON.stringify([m.medicalHistory, m.outsideMedications].map((s) => [s.status, s.stateEventId, s.entries.map((e) => e.versionId), s.discontinuedEntries.map((e) => e.versionId)]))

/**
 * ログインの直後の行き先（experience-design.md 3.5。#819）。上の行から順に、当たったものにする（複数の職種を持つ職員も同じ）。
 * 職種は行き先を決めるだけに使い、出すかどうかは権限で決める（権限がなければ次の行へ。許可の判断はサーバー。ADR-0005）。
 * どれにも当たらなければ、システムの状態（'home'。帯1の［システムの状態］からも開く）。
 */
function landingView(roles: readonly string[], can: (permission: string) => boolean): View {
  const has = (...names: string[]) => names.some((n) => roles.includes(n))
  if (has('physician', 'nurse', 'clerk') && can(PERM.reception)) return 'reception'
  // 予約のない患者の依頼は栄養指導の一覧にしか出ないので、予約一覧より先にする（14.3。HZ-512。#752）
  if (has('dietitian') && can(PERM.nutrition)) return 'nutritionList'
  if (has('dietitian') && (can(PERM.appointments) || can(PERM.nutritionAppointments))) return 'appointments'
  if (has('admin') && can(PERM.settingsRead)) return 'billingSettings'
  return 'home'
}

/** 画面 TP（記録のテンプレート）を出す権限：使う場所（医師の記録・予診の聞き取り・栄養指導の記録）のどれかを書けること。 */
const templatePermissionOf = (permissions: readonly string[]): string => [PERM.recordWrite, PERM.preinterviewInterview].find((p) => permissions.includes(p)) ?? PERM.nutrition

const noLockGuard: LockGuard = { register: () => () => {}, setDirty: () => {} }
/** 文書の件数を読み直す画面（docs/specs/documents.md 20.6・20.13）。 */
const countingViews: readonly View[] = ['patient', 'exam', 'billing', 'slips']

const noLosses: readonly MergeLoss[] = []

export function Workspace({ session, patient, onUnauthorized, onForbidden, onPatientChange, questionnaireLost = false, documentLost = false, staffValueLost = null, onStaffValueShown, documentLock = noLockGuard, onQuestionnaireDirtyChange, registerLost = 'none', onRegisterInputChange, mergeLost = noLosses, onMergeLeft, onMergeLate, onMergeLostSeen, onLock, onLogout }: Props) {
  const can = useCallback((p: string) => session.permissions.includes(p), [session.permissions])
  /**
   * 戻した環境の、使い始める前の見直し中（見直し役の管理者だけが入れる。#1643）。最初の画面・左の列・帯1は、権限でなくこれで決める：
   * 設定を読む権限があるので、権限だけで決めると、使えない設定の画面が並び、最初の画面も「会計連携の設定」になる。止めるのはサーバー。
   */
  const reviewing = session.environment?.phase === 'reviewing'
  // 覚えていた患者を開き直すとき（ロックを解いた後など）は、今のまま基本情報（3.5 の例外）
  const [view, setViewOnly] = useState<View>(() => (reviewing ? 'staffList' : patient !== null ? 'patient' : landingView(session.roles, (p) => session.permissions.includes(p))))
  /** 継続管理の作業から来たときの、探している患者（LM1 の上に出すだけ）。画面の中の値だけで持ち、URL・保存領域・要求に入れない（LI-V7）。 */
  const [labSearched, setLabSearched] = useState<SearchedPatient | null>(null)
  /** 結び付けた後に一覧（LM1）に出す知らせ。 */
  const [labLinked, setLabLinked] = useState<LinkedNotice | null>(null)
  /** ロックで問診の書きかけが消えた知らせ。問診を開いた・別の患者を開いた・患者を閉じたら消す（時間では消さない。UI-4-7）。 */
  const [lostNotice, setLostNotice] = useState(questionnaireLost)
  // 業務画面ごと消えた後（ロックなど）に分かったものだけを伝える。画面を離れただけなら、離れる前の確かめで知らせている
  const workspaceGone = useRef(false)
  useEffect(() => {
    workspaceGone.current = false
    return () => {
      workspaceGone.current = true
    }
  }, [])
  const mergeWatch = useMemo(() => {
    const watch = (which: MergeLoss['which']): MergeWatch => ({
      set: (encounterId, left) => onMergeLeft?.({ which, encounterId }, left),
      late: (encounterId) => {
        if (workspaceGone.current) onMergeLate?.({ which, encounterId })
      },
      shown: (encounterId) => onMergeLostSeen?.([{ which, encounterId }]),
    })
    return { exam: watch('exam'), nutrition: watch('nutrition') }
  }, [onMergeLeft, onMergeLate, onMergeLostSeen])
  const [documentLostSeen, setDocumentLostSeen] = useState(false)
  const [staffValueSeen, setStaffValueSeen] = useState(false)
  /** ロックで登録の入力が消えた知らせ。閉じるか、登録の画面を開いたら消す。 */
  const [registerLostSeen, setRegisterLostSeen] = useState(false)
  /** ロックを解いた後は職員の画面でなく職種の入口の画面に戻るので、伝え終えていないことに気づけるよう、フォーカスがどこにもなければこの知らせに移す（UI-7-6。staff-administration.md 20.8）。 */
  const staffValueNotice = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (document.activeElement === null || document.activeElement === document.body) staffValueNotice.current?.focus()
  }, [])
  const [opening, setOpening] = useState<string | null>(patient !== null ? '患者の基本情報を読み込んでいます…' : null)
  /** 開いている途中の要求の世代（なければ null）。開く途中に届いた読み直しの応答も捨てる。 */
  const pendingOpen = useRef<number | null>(null)
  /** 開く理由の窓（1つ）と、窓を待っている求め（reasonAsks.ts。#1207）。 */
  const { prompt: reasonPrompt, ask: askReason, showNext: showNextReason, dropWaiting: dropWaitingReasons, endAll: endReasons } = useReasonAsks(pendingOpen)
  /** 登録した患者の読み込みを、開く前にやめたときに行うこと（登録できたことを知らせる。#1539）。 */
  const openingLeft = useRef<(() => void) | null>(null)
  const [openingsStopped, setOpeningsStopped] = useState(0)
  /**
   * 読み込んでいる途中の別の患者（と、その開く理由の求め）をやめる。後から届いた応答は当てず、失敗の文も理由の窓も出さない。
   * 行き先を押した時点（guard・go など）で呼ぶ（［この画面に残る］を選んでも戻さない。HZ-007・#1539）。画面を替える口 setView でも呼び、
   * 確かめを通らない移り方が残っていても、移った先が後から替わらないようにする。
   * 開いている患者と、その読み直しはそのまま（世代を進めない。#1510）。待たせていた読みの求めは、移らずに残ったときだけ後で出す。
   */
  const cancelOpening = useCallback(() => {
    if (pendingOpen.current === null) return
    pendingOpen.current = null
    dropWaitingReasons('open')
    setOpening(null)
    setOpeningsStopped((n) => n + 1)
    const left = openingLeft.current
    openingLeft.current = null
    left?.()
  }, [dropWaitingReasons])
  /** 記録の下書きの一覧（RD1）を開いた回と、開いた画面から戻ったときに選ぶ行（左の列から開いたときは null）。 */
  const [draftsVisit, setDraftsVisit] = useState<{ n: number; start: DraftKey | null }>({ n: 0, start: null })
  /**
   * RD1 から開いた受付（token は患者を開いた回の印）。here は、開いたその画面（screen）にまだいるか：いる間だけ、戻るボタンを［記録の下書きに戻る］にする。
   * ほかの画面へ移ったら戻るボタンは元に戻すが、開き直しを頼む文の行き先（前の日の受付は受付一覧にない）は、この受付を開いている間替えておく（12.6）。
   */
  const [draftsOpened, setDraftsOpened] = useState<{ token: number; encounterId: string; serviceDate: string; row: DraftKey; screen: 'exam' | 'nutritionRecord'; here: boolean } | null>(null)
  /** 最後に移った画面（離れる前の確かめに答えた後、移った先を見るため）。 */
  const viewNow = useRef(view)
  const setView = useCallback((next: View) => {
    cancelOpening()
    viewNow.current = next
    if (next === 'register') setRegisterLostSeen(true)
    if (next === 'questionnaire') setLostNotice(false)
    if (!labMatchingViews.includes(next)) {
      setLabSearched(null)
      setLabLinked(null)
    }
    setDraftsOpened((d) => (d !== null && d.here && d.screen !== next ? { ...d, here: false } : d))
    setViewOnly(next)
  }, [cancelOpening])
  const [opened, setOpened] = useState<Opened | null>(null)
  const [openError, setOpenError] = useState<string | null>(null)
  const [reg, setReg] = useState<RegState | null>(null)
  /** 登録の画面を離れた後の、登録の結果の知らせ（送った順に、登録ごとに1件。#1539）。ロック・ログアウトで画面ごと消える。 */
  const [lateRegistrations, setLateRegistrations] = useState<readonly LateRegistration[]>([])
  const noteLateRegistration = useCallback((late: LateRegistration) => setLateRegistrations((all) => putLateRegistration(all, late)), [])
  const [notices, setNotices] = useState<readonly ReactNode[]>([])
  const [searchNotice, setSearchNotice] = useState<string | null>(null)
  const [bannerNotice, setBannerNotice] = useState<string | null>(null)
  const [reviewCount, setReviewCount] = useState<number | 'error' | null>(null)
  /** 左の列の未確認の結果の件数（7.4。lab-results-review.md 13.7）。'error' は読めなかった。 */
  const [labCount, setLabCount] = useState<PendingCount | 'error' | null>(null)
  /** 未確認の結果の一覧（LP）を開く範囲。n は開き直しの印（左の列から開くたびに読み直す）。 */
  const [labPending, setLabPending] = useState<{ scope: LabPendingScope; n: number }>({ scope: 'mine', n: 0 })
  /**
   * 検査結果の画面（LR。13.6）で開く報告。patientId はその報告を開いた患者で、開いている患者が違えば当てない（LS-4）。
   * reportId が null なら、LR が採取日のいちばん新しい報告を開く。n は開き直しの印。
   */
  const [labResultsOpen, setLabResultsOpen] = useState<{ patientId: PatientId; reportId: string | null; n: number } | null>(null)
  /** 左の列の対応待ちと知らせの件数（lab-result-followups.md 7.3a・13.2）。'error' は読めなかった。 */
  /** 左の列の照合できなかった結果の件数（件数だけの口 7.9）。読めなければ 'failed'（0件と出さない）。 */
  const [unmatchedCount, setUnmatchedCount] = useState<UnmatchedCount | 'failed' | null>(null)
  /** 結び付け（LM2）・報告（LM3）で開いている報告と、一覧（LM1）の開き直しの印。n は開いた回：開くたびに画面を作り直し、前の報告への応答を今の報告に当てない（LI-V5）。 */
  const [labMatching, setLabMatching] = useState<{ reportId: string | null; n: number; returnedFrom?: string | null }>({ reportId: null, n: 0 })
  const [followUpCount, setFollowUpCount] = useState<FollowUpCount | 'error' | null>(null)
  /** 対応待ちの一覧（LF1）を開く範囲。n は開き直しの印（左の列から開くたびに読み直す）。範囲は画面の中で変えたときも持つ（左の列の今の項目に使う）。 */
  const [followUpList, setFollowUpList] = useState<{ scope: LabFollowUpScope; n: number }>({ scope: 'role', n: 0 })
  /** 対応待ちの一覧から開いた指示。token は患者を開いた回の印で、別の回（別の患者・開き直し）には当てない（HZ-570）。 */
  const [followUpOpen, setFollowUpOpen] = useState<{ token: number; followUpId: string | null; n: number } | null>(null)
  /**
   * 栄養指導の一覧から開いた依頼（NQ1。14.4）。token は患者を開いた回の印で、別の回（別の患者・開き直し）には当てない。
   * n は依頼を開いた回：開くたびに画面を作り直し、前の依頼への応答を今の依頼に当てない（HZ-007・HZ-510）。
   */
  const [nutritionOpen, setNutritionOpen] = useState<{ token: number; nutritionRequestId: string; n: number } | null>(null)
  const nutritionRound = useRef(0)
  /** 栄養指導の記録の画面（N。nutrition-records.md 15.2）。どこから来たか（entry）と、開いた回の印。 */
  const [nutritionRecord, setNutritionRecord] = useState<{ token: number; entry: NutritionEntry; n: number } | null>(null)
  /** 医師が読んでいる栄養指導の記録（NV。15.9）。 */
  const [nutritionReading, setNutritionReading] = useState<{ token: number; recordId: string; n: number } | null>(null)
  const [nutritionDirty, setNutritionDirty] = useState(false)
  const nutritionFlush = useRef<(() => Promise<NutritionFlushResult>) | null>(null)
  const registerNutritionFlush = useCallback((flush: (() => Promise<NutritionFlushResult>) | null) => {
    nutritionFlush.current = flush
  }, [])
  /** 書いている文書（DW。documents.md 20.4）。token は患者を開いた回の印で、別の回には当てない。n は開いた回（開くたびに作り直す）。 */
  const [documentWrite, setDocumentWrite] = useState<{ token: number; encounterId: string; documentId: string; from: 'exam' | 'documents'; n: number } | null>(null)
  /** 文書の一覧（DO）。start は、書く画面から戻った文書（選んだ状態で始める）。 */
  const [documentsAt, setDocumentsAt] = useState<{ token: number; start: { encounterId: string; documentId: string; title: string } | null; notice: string | null; n: number } | null>(null)
  /** 書く画面から診察画面へ戻る（「文書」のタブを開いて始める）。診察画面が受け取ったら消す。 */
  const [documentsBack, setDocumentsBack] = useState<{ token: number; encounterId: string; notice: string | null } | null>(null)
  /** 画面を離れた後に届いた、文書の書き込みの結果（null は作成）。どの患者のものかは、描くときに見る（HZ-006）。 */
  const [documentLates, setDocumentLates] = useState<readonly DocumentLate[]>([])
  const noteDocumentLate = (patientId: string, late: LateWrite | null) => setDocumentLates((all) => addDocumentLate(all, { patientId, late }))
  const documentFlush = useRef<(() => Promise<boolean>) | null>(null)
  /** 文書を書く画面の、離れると失われる入力。画面の中の移動は保存してから調べるので、これはブラウザの確かめに使う（#1363）。 */
  const [documentDirty, setDocumentDirty] = useState(false)
  const clearDocumentsBack = useCallback(() => setDocumentsBack(null), [])
  const registerDocumentFlush = useCallback((flush: (() => Promise<boolean>) | null) => {
    documentFlush.current = flush
  }, [])
  /** 左の列の栄養指導の記録・未読の件数（件数だけの口。7.7 の A4）。'error' は読めなかった。 */
  const [nutritionUnread, setNutritionUnread] = useState<number | 'error' | null>(null)
  /** 未読の一覧を開いた回。一覧を出したまま左の列の［栄養指導の記録・未読］をもう一度押したときも、読み直す。 */
  const [nutritionUnreadVisit, setNutritionUnreadVisit] = useState(0)
  /** 過去の記録を、種類で絞って開く（［過去の栄養指導をすべて見る］）。左の列から開いたら絞らない。 */
  const [historyFilter, setHistoryFilter] = useState<{ filter: HistoryFilter; n: number; /** 移ったらフォーカスを見出しに置く（押したボタンが前の画面と一緒に消える入口。UI-7-6）。 */ toHeading?: true }>({ filter: noHistoryFilter, n: 0 })
  const [searchFocus, setSearchFocus] = useState(0)
  const [patientDirty, setPatientDirty] = useState(false)
  /** 患者の基本情報の、アレルギー・既往歴の節で、記録・訂正の段を開いているか（主な操作を1つにする）。 */
  const [allergyEditing, setAllergyEditing] = useState(false)
  const [medicalEditing, setMedicalEditing] = useState(false)
  /** アレルギー・既往歴の節（診察画面では既往歴だけ）の段に、記録していない入力があるか（#1386）。 */
  const [allergyInput, setAllergyInput] = useState<BackgroundInput>('none')
  const [medicalInput, setMedicalInput] = useState<BackgroundInput>('none')
  /** 継続管理の作業の、連絡の記録の入力（#1386）。 */
  const [careContact, setCareContact] = useState<ContactInput | null>(null)
  /** 会計連携・受付の状態の名前・医療機関の情報の設定の、保存していない入力（#1386）。 */
  const [settingFormDirty, setSettingFormDirty] = useState(false)
  /** 節I（保険・資格確認）のダイアログ（取り消すの理由）に、保存していない入力があるか（insurance.md 13.6節。UI-3-8）。 */
  const [insuranceDialogDirty, setInsuranceDialogDirty] = useState(false)
  /** 節Iの入力の段。token は開いた回の印で、別の回（別の患者・開き直し）には当てない。患者を探す画面へ移って戻っても残す。 */
  const [insuranceStage, setInsuranceStage] = useState<{ token: number; stage: InsuranceStage | null }>({ token: -1, stage: null })
  /**
   * 節Iの中でフォーカスを移す先（画面Gの保険の行から開いたときの版、画面Cの知らせの［保険・資格確認の節に移る］。13.9節）。
   * patientId はその行の患者で、開いた患者が違えば当てない。
   */
  const [insuranceFocus, setInsuranceFocus] = useState<(InsuranceFocus & { patientId: PatientId }) | null>(null)
  /** 診察画面（画面X。visit-flow.md 14.6節）で開いている受付。帯2の患者の受付だけ。別の患者を開いたら閉じる。 */
  const [exam, setExam] = useState<{ encounterId: string; patientId: PatientId } | null>(null)
  /**
   * 診察画面が最後に出していた下書きの印（unfinalized-records.md 12.6）。患者を開いた回と受付に結び付けて1つだけ持つ。画面だけのメモリに置き、
   * 保存領域には入れない（ロック・ログアウトでは、この枠ごと消える。UI-6-12）。
   */
  const examDrafts = useRef<{ token: number; encounterId: string; memo: DraftMemo } | null>(null)
  const openedTokenNow = opened?.token ?? null
  const examEncounterId = exam?.encounterId ?? null
  const examMemory = useMemo<DraftMemory>(() => {
    const own = () => (examDrafts.current !== null && examDrafts.current.token === openedTokenNow && examDrafts.current.encounterId === examEncounterId ? examDrafts.current : null)
    return {
      get: () => own()?.memo ?? emptyMemo,
      // 別の受付・別の患者に替わった後に届いた、前の画面の続きでは、今の印を上書きしない
      set: (memo) => {
        const cur = own()
        if (cur !== null) examDrafts.current = { ...cur, memo }
      },
    }
  }, [openedTokenNow, examEncounterId])
  // 別の受付の診察画面を開いた・患者を開き直した・閉じたら、前の印は捨てる（戻っても使わない）
  useLayoutEffect(() => {
    const cur = examDrafts.current
    if (cur !== null && cur.token === openedTokenNow && cur.encounterId === examEncounterId) return
    examDrafts.current = openedTokenNow === null || examEncounterId === null ? null : { token: openedTokenNow, encounterId: examEncounterId, memo: emptyMemo }
  }, [openedTokenNow, examEncounterId])
  const [examDirty, setExamDirty] = useState(false)
  /** 診察画面の追記の下書きに、保存していない入力があるか（離れる前の確かめの文を、出ている間に終わった保存に合わせる。UI-4-7）。 */
  /**
   * 診察画面で状態を戻した後の開き直し（reception-list-remaining.md 14.8）。n を進めて診察画面を作り直し、notice を開き直した画面に出す。
   * at はどの受付・どの開いた回の画面で戻したか（別の受付・別の回の画面に知らせを持ち込まない）。
   */
  const [examReopen, setExamReopen] = useState<{ n: number; at: string; notice: string }>({ n: 0, at: '', notice: '' })
  /** 過去の記録（画面H）の追記の下書きの書きかけ（#548）。 */
  const [historyDirty, setHistoryDirty] = useState(false)
  /** 結果への対応（LF2）の連絡の試みの書きかけ（記録できたか分からない送信を含む。lab-result-followups.md 13.4 の4、UI-3-8）。 */
  const [followUpDirty, setFollowUpDirty] = useState<'input' | 'unknown' | false>(false)
  /** 画面 TP（記録のテンプレート #547、医療機関のテンプレート #992）の保存していない入力。消すのは画面自身（消えたときと保存できたとき）。 */
  const [templatesDirty, setTemplatesDirty] = useState(false)
  /** 問診の項目の設定（画面QS）の、保存していない入力。 */
  const [questionnaireItemsDirty, setQuestionnaireItemsDirty] = useState(false)
  /** 測定の項目の設定（画面MS）の、保存していない入力の文（書きかけの項目の名前を含む）。なければ null。 */
  const [measurementItemsDirty, setMeasurementItemsDirty] = useState<string | null>(null)
  const [departmentSettingsDirty, setDepartmentSettingsDirty] = useState<string | null>(null)
  const [followUpKindDirty, setFollowUpKindDirty] = useState<string | null>(null)
  const [documentSettingsDirty, setDocumentSettingsDirty] = useState(false)
  /** 職員の管理（20.2）：一覧の絞り込みと選んだ人（職員を開いて戻っても同じ行）、開いている職員、［申請を見る］で選ぶ申請、窓・欄の入力の印。 */
  const [staffFilter, setStaffFilter] = useState<StaffFilter>('usable')
  const [staffSelected, setStaffSelected] = useState<string | null>(null)
  const [staffOpen, setStaffOpen] = useState<{ id: string; n: number; arrival: string | null } | null>(null)
  const [staffRound, setStaffRound] = useState(0)
  const [staffChange, setStaffChange] = useState<{ id: string | null; n: number }>({ id: null, n: 0 })
  const [staffHolds, setStaffHolds] = useState<ReadonlySet<string>>(new Set())
  const [noticeCounts, setNoticeCounts] = useState<NoticeCounts | 'failed' | null>(null)
  const approvalCount = noticeCounts === null || noticeCounts === 'failed' ? noticeCounts : (noticeCounts.pendingApprovals ?? 'failed')
  /** 帯1の［自分のアカウント］（SM7）の対話を開いているか。 */
  const [accountOpen, setAccountOpen] = useState(false)
  /** 予診の画面（画面P）の、記録していない入力（#993）。面が知らせる。ここで先に「書きかけなし」にはしない。 */
  const [preinterviewDirty, setPreinterviewDirty] = useState(false)
  /** 予診を送って、記録できたか分かっていない（離れる前の確かめの文を替える。#1362）。 */
  const [preinterviewUnclear, setPreinterviewUnclear] = useState(false)
  /** 会計連携（画面B。visit-flow.md 14.8節）で開いている受付。帯2の患者の受付だけ。別の患者を開いたら閉じる。 */
  const [billing, setBilling] = useState<{ encounterId: string; patientId: PatientId } | null>(null)
  const [preinterview, setPreinterview] = useState<{ encounterId: string; patientId: PatientId } | null>(null)
  /** 問診（画面Q。questionnaire-intake.md 17節）で開いている受付。帯2の患者の受付だけ。別の患者を開いたら閉じる。 */
  const [questionnaire, setQuestionnaire] = useState<{ encounterId: string; patientId: PatientId } | null>(null)
  const [questionnaireDirty, setQuestionnaireDirty] = useState(false)
  const reportQuestionnaireDirty = useCallback(
    (dirty: boolean) => {
      setQuestionnaireDirty(dirty)
      onQuestionnaireDirtyChange?.(dirty)
    },
    [onQuestionnaireDirtyChange],
  )
  /** 左の列の「問診（未確認）」に出す確認の状態。問診を読んでいる画面（画面Q・診察画面）が知らせ、離れたら消す（古い状態を残さない）。 */
  const [questionnaireStatus, setQuestionnaireStatus] = useState<string | null>(null)
  /**
   * 栄養指導の一覧の行から患者を開いた回の、その行の本日の受付（管理栄養士が問診を読む入口 #546 のコメント 5 と、予診の身長・体重を記録する入口 preinterview.md 15.2）。
   * token は患者を開いた回の印で、別の回（別の患者・開き直し・一覧以外からの開き方）には当てない（HZ-006・HZ-601）。
   */
  const [nutritionEncounter, setNutritionEncounter] = useState<{ token: number; patientId: PatientId; encounterId: string } | null>(null)
  /**
   * 処方箋の画面（PS。prescription-slips.md 17.1）で開いている受付。帯2の患者の受付だけで、別の患者を開いたら閉じる。
   * prescriptionId は選んでおく処方、back は開いた元の一覧（見出しに戻るボタンを出す）、n は開き直しの印。
   */
  const [slips, setSlips] = useState<{ encounterId: string; patientId: PatientId; prescriptionId: string | null; back: 'slipAttention' | 'patientSlips' | null; n: number } | null>(null)
  /** 処方箋の対応の件数（受付一覧の見出しと左の列。17.9）。'error' は読めなかった。 */
  const [slipCount, setSlipCount] = useState<number | 'error' | null>(null)
  /** 自分の、確定も破棄もしていない処方の訂正の下書きの件数（左の列。prescriptions-ui.md 14.9）。'error' は読めなかった。 */
  const [openCorrectionCount, setOpenCorrectionCount] = useState<number | 'error' | null>(null)
  /** 処方の訂正の下書きの一覧から開いた診察画面で、最初に出す下書き。token は開いた回の印（別の患者・別の回に当てない）。当てたら空にする。 */
  const [examRxFocus, setExamRxFocus] = useState<{ token: number; prescriptionId: string } | null>(null)
  /** 処方箋の発行の応答が、画面を離れた後に届いた（17.3 の2）。 */
  const [slipLate, setSlipLate] = useState<string | null>(null)
  /** 記録の版の印刷の結果が、窓が消えた後に届いた（documents.md 20.13）。token は、刷った患者を開いた回。 */
  const [printLate, setPrintLate] = useState<{ token: number; result: LatePrint } | null>(null)
  /**
   * 左の列の受付の見出し（「本日 09:55 の受付」。experience-design.md 3.3）に出す、その受付の受付時刻。受付一覧の行から開くときは行の時刻を
   * 持ち回り、受付IDだけで開いたとき（会計連携の中の移動・レセコンの受付から）は受付を読んで出す。'failed' は読めなかった。
   */
  const [encounterTime, setEncounterTime] = useState<{ encounterId: string; patientId: PatientId; acceptedAt: string | 'failed' } | null>(null)
  /**
   * 予約一覧の［患者を開いて受け付ける］で開いた回の、結び付ける予約（appointments.md 13.6）。token は開いた回の印で、
   * 画面Cにはこの回だけに渡す（別の患者・別の回を開いたら当たらない。13.2）。
   */
  const [acceptFrom, setAcceptFrom] = useState<{ token: number; row: AppointmentRow; today: string } | null>(null)
  /**
   * ［次の予約を取る］（受付一覧・「次回の目安・予約なし」の一覧）で開いた回の、もとの受付（next-visit-guide.md 14.5）。
   * acceptFrom と同じく、開いた回の印が合う画面Cにだけ渡す。段を閉じたら消す（画面Cに戻っても、段を開き直さない）。
   */
  const [bookFrom, setBookFrom] = useState<{ token: number; source: GuideSource } | null>(null)
  /** レセコンの受付の持ち主の設定（行き先の列に画面L1 を出すか。表示の補助。billing-link-m3-ui.md 10節の6）。 */
  const [receiptOwner, setReceiptOwner] = useState<ReceiptVisitOwner | null>(null)
  /** 画面L1 を開くときの日付と選ぶ行（画面L2 から戻ったとき）。n は開き直しの印。 */
  const [receiptList, setReceiptList] = useState<{ date: string | null; select: string | null; n: number }>({ date: null, select: null, n: 0 })
  /** 画面L2 で照らし合わせているレセコンの受付と、一覧の日付。開くたびに n を進め、確かめの印などを作り直す（4.1）。 */
  const [receiptMatch, setReceiptMatch] = useState<{ row: ReceiptVisitRow; date: string; n: number } | null>(null)
  /**
   * 受付一覧を開いたときに選ぶ受付（［受付一覧で見る］）。null なら、開いていた受付（openEncounterId）を選ぶ。
   * 左の列・［受付一覧に戻る］で一覧へ戻るときは null に戻し、前の［受付一覧で見る］の受付を選ばない（#1363、HZ-015）。
   */
  const [receptionSelect, setReceptionSelect] = useState<{ id: string | null; n: number }>({ id: null, n: 0 })
  /**
   * 受付一覧の行の［患者を開く］［次の予約を取る］で開いた回の、その行の受付。左の列の「この受付」には出さず、一覧へ戻ったときに選ぶだけに使う。
   * token は患者を開いた回の印で、別の患者・別の回には当てない（HZ-015）。
   */
  const [openedRow, setOpenedRow] = useState<{ token: number; encounterId: string } | null>(null)
  /**
   * 継続管理の一覧（K1）を開く回。mode が extract なら抽出してから読む（左の列から開いたとき）、list なら一覧だけを読む（［一覧に戻る］）。
   * focus は前に開いた作業（その行にフォーカスを置く。12.3）。
   */
  const [careList, setCareList] = useState<{ mode: 'extract' | 'list'; n: number }>({ mode: 'extract', n: 0 })
  /** 一覧の前に読んだ内容（［一覧に戻る］で前の一覧を出したまま読み直す）。このタブの中だけに持つ。 */
  const [careListCache, setCareListCache] = useState(newCareListCache)
  /** 継続管理の作業の詳細（K2）で開いている作業。n は開いた回（開き直すたびに画面を作り直し、前の作業の内容を残さない）。 */
  const [careTask, setCareTask] = useState<(OpenTaskRequest & { n: number; returned?: boolean }) | null>(null)
  /** 継続管理の集計（K9）。期間とスクロールの位置は画面の中の値だけで持ち、URL・保存領域に入れない（care-metrics.md 14.2）。 */
  const [metricsRound, setMetricsRound] = useState(0)
  const [metricsMemo, setMetricsMemo] = useState<MetricsMemo | null>(null)
  /** 集計から開いた一覧（K10）の指定。n は読み直す回、focusTaskId は K2 から戻ったときに置く行。 */
  const [metricList, setMetricList] = useState<{ drill: Drill; n: number; focusTaskId: string | null } | null>(null)
  /** K1 を集計から開いたか（［集計に戻る］を出し、その欄へ寄せる）。 */
  const [careFromMetrics, setCareFromMetrics] = useState<{ on: boolean; section: ListSection | null }>({ on: false, section: null })
  /** K2 を開いた元（［一覧に戻る］の行き先）。 */
  const [careTaskFrom, setCareTaskFrom] = useState<'list' | 'metrics'>('list')
  /** 前に K2 で見出しに出した作業の患者（替わったら知らせる。12.5 の5）。 */
  const [lastCareKey, setLastCareKey] = useState<PatientKey | null>(null)
  /** 連携元の種類（本体のときだけ［本体で患者を開く］を出す。12.11 の1）。 */
  const [careSourceKind, setCareSourceKind] = useState<string | null>(null)
  /** 対応済みにした後の拾い直しの日数を使っているか（読めていなければ偽。missed-lab-follow-up.md 12.8 の3）。 */
  const [careRepick, setCareRepick] = useState(false)
  /** 受診中断の条件を使っているか（最初と、読み直しに失敗した後は「分からない」。next-visit-follow-up.md 12.3）。 */
  const [careVisitConditions, setCareVisitConditions] = useState<VisitConditions>('unknown')
  /** 患者を探す画面に入れておく患者ID（K2 の［本体で患者を開く］。URL に載せず、画面の中の状態で渡す。12.2）。 */
  const [searchPrefill, setSearchPrefill] = useState<{ number: string; n: number } | null>(null)
  /** 診察画面の「離れる前の保存」（保存できた・保存するものがなければ true）。 */
  const examFlush = useRef<(() => Promise<ExamFlushResult>) | null>(null)
  const registerExamFlush = useCallback((flush: (() => Promise<ExamFlushResult>) | null) => {
    examFlush.current = flush
  }, [])
  const [leavePrompt, setLeavePrompt] = useState<ShownLeavePrompt | null>(null)
  const leavePromptSeq = useRef(0)
  const leavePromptShown = useRef(false)
  useLayoutEffect(() => {
    leavePromptShown.current = leavePrompt !== null
  }, [leavePrompt])
  /** 画面ごとの、追記の下書きの書きかけの鍵。離れる前の確かめを出すときに写し、出ている間は保存できたものだけを外す。 */
  const addendaNow = useRef<Record<AddendaPlace, ReadonlySet<string>>>({ exam: new Set(), history: new Set() })
  const addendaChanged = useCallback((of: AddendaPlace, keys: ReadonlySet<string>, saved: string | null) => {
    addendaNow.current[of] = keys
    setLeavePrompt((p) => (p?.addenda?.of === of ? { ...p, addenda: { of, ...afterAddendaChange(p.addenda, keys, saved) } } : p))
  }, [])
  const examAddendaChanged = useCallback<AddendaChanged>((keys, saved) => addendaChanged('exam', keys, saved), [addendaChanged])
  const historyAddendaChanged = useCallback<AddendaChanged>((keys, saved) => addendaChanged('history', keys, saved), [addendaChanged])
  /** ログアウトの要求を送っている間（二度押しで二重に送らない。UI-5-6）。ref で同じ描画の中の二度目の押下も止める。 */
  const [loggingOut, setLoggingOut] = useState(false)
  const logoutInFlight = useRef(false)
  const [logoutError, setLogoutError] = useState<string | null>(null)
  /**
   * 開いている患者の世代。患者を開き始めたとき・開いたとき・閉じたときに進める。
   * 読み出しの応答は、頼んだときの世代のままのときだけ当てる。遅れて届いた前の患者の応答で、
   * 後から開いた患者が黙って入れ替わらないようにする（レビューの必須：患者の取り違え）。
   */
  const generation = useRef(0)
  /** いま開いている患者と登録の入力。応答を待った後・確かめの窓に答えた後に、古い描画の値で決めないため。 */
  const openedNow = useRef(opened)
  const regNow = useRef(reg)
  useLayoutEffect(() => {
    openedNow.current = opened
    regNow.current = reg
  }, [opened, reg])
  /** 業務画面が出ているか（ロック・ログアウトで消えた後は、届いた応答の続きをしない。UI-6-12）。 */
  const alive = useRef(false)
  useLayoutEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  /** 離れる前の確かめに答えるまで持っておく、登録の答え。 */
  const heldAnswer = useRef<{ readonly late: LateRegistration; readonly apply: () => void } | null>(null)
  /** 登録の途中のものを捨てる。送った登録があれば、その結果（または、待っていること）を移った先で知らせる。 */
  const dropRegistration = useCallback(() => {
    const left = regNow.current
    const held = heldAnswer.current
    regNow.current = null
    heldAnswer.current = null
    setReg(null)
    const late = held?.late ?? (left === null ? null : leftRegistration(left))
    if (late !== null) noteLateRegistration(late)
  }, [noteLateRegistration])
  /** 登録の答えが届いた。送ったときの登録の画面を離れていれば、当てずに知らせる（次の人の登録・別の患者の画面に当てない。HZ-007・HZ-003）。 */
  const onRegistrationAnswer = useCallback(
    (sent: SentRegistration, answer: RegistrationResult | { readonly kind: 'unauthorized' }, apply: () => void) => {
      if (!alive.current) return
      if (answer.kind === 'unauthorized') return onUnauthorized()
      const late = { ...sent, result: answer }
      const here = regNow.current?.requestId === sent.requestId
      const waits = here && (leavePromptShown.current || logoutInFlight.current)
      if (here && !waits) return apply()
      // 403 は、知らせる・持っておくより先に、セッションの状態を問い直す（UI-6-6）
      if (answer.kind === 'forbidden') onForbidden?.()
      if (waits) heldAnswer.current = { late, apply }
      else noteLateRegistration(late)
    },
    [noteLateRegistration, onForbidden, onUnauthorized],
  )
  // ［この画面に残る］を選んだ・ログアウトできなかった。持っていた答えを、ふつうの登録と同じに当てる
  useEffect(() => {
    if (leavePrompt !== null || loggingOut || heldAnswer.current === null) return
    const { apply } = heldAnswer.current
    heldAnswer.current = null
    apply()
  }, [leavePrompt, loggingOut])
  /** 読み直しの通し番号。同じ患者の読み直しが重なったときは、最後に頼んだものだけを当てる（古い内容で新しい内容を上書きしない）。 */
  const reloadSeq = useRef(0)
  /**
   * いま開いている患者の「開いた回」の印（Opened.token と同じ値。閉じたら新しい値にする）。
   * 読み直しは、閉包の中の患者の印がこれと同じときだけ当てる。書き込みの応答を待つ間に別の患者を開いてから
   * reload が呼ばれても、前の患者の読み直しを後から開いた患者に当てない（コードのレビューの必須：25e9dc4 の残り）。
   */
  const openedToken = useRef(0)
  /** 離れる操作の印と、終わりを待っている離れる前の保存の数。画面は、待った後に確かめの窓を開いてよいかをこれで決める（leaving.ts。UI-5-11、#1296）。 */
  const leaveMark = useRef(0)
  const leaveWaits = useRef(0)
  const leaving = useMemo<Leaving>(
    () => ({
      mark: () => leaveMark.current,
      inProgress: () => leaveWaits.current > 0 || pendingOpen.current !== null || logoutInFlight.current,
      begin: () => {
        leaveMark.current++
        leaveWaits.current++
        return () => {
          leaveMark.current++
          leaveWaits.current--
        }
      },
    }),
    [],
  )

  const env = useMemo(() => ({ onUnauthorized, onForbidden: onForbidden ?? (() => undefined) }), [onUnauthorized, onForbidden])

  // 持ち主の設定を読む（画面L1 を行き先の列に出すか）。読めなければ出さない（守りはサーバーの 409）。
  const canReadBillingSettings = can(PERM.receiptVisits)
  useEffect(() => {
    if (!canReadBillingSettings) return
    let live = true
    fetchBillingSettings()
      .then((r) => {
        if (live && r.ok) setReceiptOwner(r.value.receiptVisitOwner)
      })
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
      })
    return () => {
      live = false
    }
  }, [canReadBillingSettings, onUnauthorized])

  // アレルギー（帯2・節K1）と既往歴・他院の処方薬（節K2）。開いた回ごとに読み、開いたままの画面で読み直す（8.1節）。
  const round = opened === null ? null : { patientId: opened.ref.patientId, accessReason: opened.ref.accessReason, token: opened.token }
  const allergy = useBackgroundRead(round, 'allergies', can(PERM.allergy) || can(PERM.foodAllergy), parseAllergies, allergySignature, onUnauthorized)
  const medicalVisible = view === 'patient' || view === 'exam'
  const medical = useBackgroundRead(round, 'medical-background', can(PERM.allergy) && medicalVisible, parseMedical, medicalSignature, onUnauthorized)
  // 節I（保険・資格確認）：画面Cを開いた回ごとに、開いた回の患者と開く理由で読む（insurance.md 13.4・13.6節）。読めない職種は読む口を呼ばない（13.11）。
  const insurance = useInsuranceRead(round, can(PERM.insuranceView) && view === 'patient', onUnauthorized)
  const clearInsuranceFocus = useCallback(() => setInsuranceFocus(null), [])
  const openedStage = opened !== null && insuranceStage.token === opened.token ? insuranceStage.stage : null
  // 段に保存していない入力があるか（入れた・送った後で結果が分からない・送り直さず捨てるだけの状態。UI-3-8）。
  const insuranceDirty = insuranceDialogDirty || (openedStage !== null && (openedStage.touched || openedStage.phase !== 'input'))
  const discardInsuranceInput = useCallback(() => {
    setInsuranceStage({ token: -1, stage: null })
    setInsuranceDialogDirty(false)
  }, [])
  // R2：開いている患者の中で画面を切り替えたとき、帯のアレルギーを読み直す（前の内容は出したまま）。
  const lastView = useRef(view)
  const rereadAllergy = allergy.reread
  useEffect(() => {
    if (lastView.current === view) return
    lastView.current = view
    rereadAllergy('R2')
  }, [view, rereadAllergy])

  useEffect(() => {
    // 同じ人かを決めていない候補は、ロックを解いた後に開き直さない（#1510）
    onPatientChange?.(opened === null || opened.stage !== null ? null : opened.ref)
  }, [opened, onPatientChange])

  // 画面を移ったら、窓を待っている読みの求めは要らない（読んでいた画面がもうない。移った先に、関係のない理由の窓を後から出さない。#1207）。
  useEffect(() => dropWaitingReasons('read'), [view, dropWaitingReasons])
  // 別の患者の読み込みをやめて、同じ画面に残った。待たせていた、開いている患者の読みの求めを出す（離れる途中・確かめの窓の間は出さない）。
  useEffect(() => {
    if (leavePrompt === null && leaveWaits.current === 0) showNextReason()
  }, [openingsStopped, leavePrompt, showNextReason])

  // 帯2の変化の知らせは、切り替えた直後の短い間だけ出す（UI-3-6）。
  useEffect(() => {
    if (bannerNotice === null) return
    const timer = window.setTimeout(() => setBannerNotice(null), 8000)
    return () => window.clearTimeout(timer)
  }, [bannerNotice])

  const loadDetail = useCallback(
    async (patientId: PatientId, reason: AccessReason | null): Promise<Load> => {
      try {
        const r = await getPatient(patientId, reason)
        // 応答の患者が、頼んだ患者と違えば使わない（別の患者の氏名・電話番号を、開こうとした患者の指示と並べない。FS-1・HZ-570）
        if (r.ok && r.value.patientId !== patientId) return { kind: 'failed', message: '患者の基本情報を正しく読み込めませんでした。患者を探し直してください。' }
        if (r.ok) return { kind: 'ok', detail: r.value }
        if (r.problem.status === 404) return { kind: 'failed', message: 'この患者を開けませんでした。患者を探し直してください。' }
        return { kind: 'failed', message: '患者の基本情報を読み込めませんでした。時間をおいてもう一度開いてください。' }
      } catch (e) {
        if (e instanceof ForbiddenError && e.reasonRequired) return { kind: 'reason' }
        if (e instanceof UnauthorizedError) {
          onUnauthorized()
          return { kind: 'failed', message: '' }
        }
        if (e instanceof ForbiddenError) {
          onForbidden?.()
          return { kind: 'failed', message: 'この患者を開く権限がありません。必要なら管理者に頼んでください。' }
        }
        if (e instanceof NetworkError) return { kind: 'failed', message: '患者の基本情報を読み込めませんでした。通信を確かめて、もう一度開いてください。' }
        return { kind: 'failed', message: '患者の基本情報を読み込めませんでした。時間をおいてもう一度開いてください。' }
      }
    },
    [onUnauthorized, onForbidden],
  )

  /**
   * 受付の画面（診察・予診・会計連携）のうち、その受付のものだけを残し、ほかの受付のものを捨てる（null なら全部捨てる）。
   * 左の列の「この受付」の下には、いつも1つの受付の画面だけが並ぶようにする。同じ患者の別の受付（午前の受付と午後の再受付など）の
   * 画面が「この受付」に混ざり、別の受付の診察画面に書けてしまうことを防ぐ（HZ-101・HZ-113。PR #779 の臨床安全の必須1）。
   */
  const keepEncounterScreens = useCallback((encounterId: string | null) => {
    const keep = <T extends { encounterId: string }>(s: T | null): T | null => (s !== null && s.encounterId === encounterId ? s : null)
    setExam(keep)
    setPreinterview(keep)
    setQuestionnaire(keep)
    setBilling(keep)
    setSlips(keep)
  }, [])

  /** 開いている患者を閉じる。帯2の切り替えの知らせも消す（開いていない患者の氏名を帯2に残さない。UI-3-7）。受付の画面と、開く理由の求めも捨てる。 */
  const closePatient = useCallback(() => {
    generation.current++
    cancelOpening()
    openedToken.current++
    endReasons()
    setOpening(null)
    setOpened(null)
    setBannerNotice(null)
    setLostNotice(false)
    keepEncounterScreens(null)
    setNutritionOpen(null)
    setNutritionRecord(null)
    setNutritionReading(null)
    setNutritionEncounter(null)
  }, [keepEncounterScreens, endReasons, cancelOpening])

  /** 患者を開く（2.2節）。開けたら true。理由の段で［やめる］を選んだら false で、前の患者のまま。 */
  const openPatient = useCallback(
    async (
      patientId: PatientId,
      identity: string,
      after?: { notices?: readonly ReactNode[]; compare?: boolean; acceptFrom?: { row: AppointmentRow; today: string }; bookFrom?: GuideSource; encounterId?: string; rowEncounterId?: string; /** 開く前に離れた（別の患者を開き始めた・行き先を押した）。 */ onLeft?: () => void },
    ): Promise<boolean> => {
      const mine = ++generation.current
      openingLeft.current?.()
      openingLeft.current = after?.onLeft ?? null
      pendingOpen.current = mine
      leaveMark.current++
      // 前に開き始めた患者の、まだ出していない窓は出さない（後から頼んだほうだけを開く）
      dropWaitingReasons('open')
      setOpenError(null)
      // 前に切り替えた知らせが残ると、これから開く患者に切り替わったと読める（#1207）
      setBannerNotice((cur) => (cur !== null && cur.startsWith(SWITCHED) ? null : cur))
      setOpening('患者の基本情報を読み込んでいます…')
      try {
        let reason: AccessReason | null = null
        let result = await loadDetail(patientId, null)
        // 後から別の患者を開き始めた・閉じた・読み込みをやめた（cancelOpening）ときは、この応答を捨てる（後から頼んだほうだけを当てる）。
        if (pendingOpen.current !== mine) return false
        if (result.kind === 'reason') {
          setOpening(null)
          const chosen = await askReason({ kind: 'open', token: mine, identity })
          if (chosen === null || pendingOpen.current !== mine) return false
          reason = chosen
          setOpening('患者の基本情報を読み込んでいます…')
          result = await loadDetail(patientId, reason)
          if (pendingOpen.current !== mine) return false
        }
        setOpening(null)
        if (result.kind !== 'ok') {
          if (result.kind === 'failed' && result.message !== '') setOpenError(result.message)
          return false
        }
        // 照らし合わせる登録の入力がもうなければ、候補を開かない（段なしで開かない）
        const stage = after?.compare === true ? compareStageOf(regNow.current) : null
        if (after?.compare === true && stage === null) return false
        // 開けた。この後の画面の切り替え（setView）を、読み込みの途中の移動とみなさない
        pendingOpen.current = null
        openingLeft.current = null
        generation.current++
        const token = ++openedToken.current
        // 前の患者の求めは要らない。窓が出ていれば閉じる（切り替えた後の帯2の上に、前の患者の窓を残さない。#1207）
        endReasons()
        setOpenError(null)
        // 「照らし合わせていた患者を閉じました」は、次の患者を開けたら役目を終える（残すと、いま開いている患者を閉じたと読める）
        setSearchNotice((cur) => (cur === CANDIDATE_CLOSED ? null : cur))
        setOpened((previous) => {
          if (previous === null || previous.ref.patientId !== result.detail.patientId) {
            setBannerNotice(`${SWITCHED}：${result.detail.name}`)
            setLostNotice(false)
          }
          return { ref: { patientId: result.detail.patientId, accessReason: reason }, detail: result.detail, token, stage }
        })
        // 登録の途中の入力は、開けた今、捨てる（候補を開いたときは段が持つ）。開けなければ残る
        dropRegistration()
        setLateRegistrations((all) => all.filter((l) => latePatientId(l) !== result.detail.patientId))
        // 開き直したら、受付の画面は、これから開く受付のものだけを残す（受付を名指ししない開き方なら全部捨てる。同じ患者の開き直しでも）。
        keepEncounterScreens(after?.encounterId ?? null)
        setOpenedRow(after?.rowEncounterId === undefined ? null : { token, encounterId: after.rowEncounterId })
        // 前に開いていた栄養指導の依頼は捨てる（これから開く依頼は、開けた後に openNutritionRequest が当てる）。
        setNutritionOpen(null)
        setNutritionRecord(null)
        setNutritionReading(null)
        setNutritionEncounter(null)
        setNotices(after?.notices ?? [])
        // 結び付ける予約は、開いた患者が予約の患者と同じときだけ渡す（違えば渡さない。サーバーも 409 で止める）。
        setAcceptFrom(after?.acceptFrom !== undefined && after.acceptFrom.row.patientId === result.detail.patientId ? { token, ...after.acceptFrom } : null)
        // 次回の目安のもとの受付も、開いた患者のものだけを渡す（違えば渡さない。サーバーも 409 で止める。HZ-550）。
        setBookFrom(after?.bookFrom !== undefined && after.bookFrom.patientId === result.detail.patientId ? { token, source: after.bookFrom } : null)
        discardInsuranceInput()
        setView('patient')
        return true
      } finally {
        if (pendingOpen.current === mine) {
          pendingOpen.current = null
          openingLeft.current = null
          // 開かずに終わった（やめた・失敗した）。待たせていた、開いている患者の読みの求めを出す
          showNextReason()
        }
      }
    },
    [loadDetail, keepEncounterScreens, discardInsuranceInput, setView, askReason, showNextReason, dropWaitingReasons, endReasons, dropRegistration],
  )

  // ロックを解いた後など、このタブが覚えている患者を、覚えている理由で読み直す。
  const initial = useRef(patient)
  useEffect(() => {
    const ref = initial.current
    if (ref === null) return
    const mine = generation.current
    void loadDetail(ref.patientId, ref.accessReason as AccessReason | null).then((r) => {
      // 読み込みの間に別の患者を開き始めた・登録に移ったときは、覚えていた患者を当てない。
      if (generation.current !== mine) return
      setOpening(null)
      if (r.kind === 'ok') {
        generation.current++
        setOpened({ ref, detail: r.detail, token: ++openedToken.current, stage: null })
      }
      else {
        setView('home')
        if (r.kind === 'failed' && r.message !== '') setOpenError(r.message)
      }
    })
  }, [loadDetail, setView])

  const loadCount = useCallback(() => {
    if (!can(PERM.reviews)) return
    fetchReviewCount()
      .then((r) => setReviewCount(r.ok ? r.value : 'error'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else setReviewCount('error')
      })
  }, [can, onUnauthorized])

  useEffect(() => {
    loadCount()
  }, [view, loadCount])

  /** 左の列の未確認の結果の件数（7.4。医師だけ。13.7）。読めないときは「（件数を読み込めません）」（UI-6-10）。 */
  const loadLabCount = useCallback(() => {
    if (!can(PERM.labPending)) return
    getPendingCount()
      .then((r) => setLabCount(r.ok ? r.value : 'error'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else setLabCount('error')
      })
  }, [can, onUnauthorized])

  useEffect(() => {
    loadLabCount()
  }, [view, loadLabCount])

  /**
   * 左の列の照合できなかった結果の件数（lab-results-import.md 13.1）。画面を移ったとき、取り込み・結び付け・取消の後、60秒ごとに、件数だけの口で読む
   * （一覧の口は閲覧の記録が残り、無操作の時刻を進めるので使わない）。読む権限のない職種では呼ばない。後から頼んだ読みだけを当てる。
   */
  const canSeeUnmatched = can(PERM.labUnmatched)
  const unmatchedRound = useRef(0)
  const loadUnmatchedCount = useCallback(() => {
    if (!canSeeUnmatched) return
    const mine = ++unmatchedRound.current
    const settle = (next: UnmatchedCount | 'failed') => {
      if (mine === unmatchedRound.current) setUnmatchedCount(next)
    }
    getUnmatchedCount()
      .then((r) => settle(r.ok ? r.value : 'failed'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else settle('failed')
      })
  }, [canSeeUnmatched, onUnauthorized])
  useEffect(() => {
    loadUnmatchedCount()
    const timer = window.setInterval(loadUnmatchedCount, 60_000)
    return () => window.clearInterval(timer)
  }, [view, loadUnmatchedCount])

  /** 帯1の知らせの件数（全職種）と、左の列の承認待ちの申請の件数（staff-administration.md 20.2）。一覧の口は監査に残り、無操作の時刻を進めるので使わない。後から頼んだ読みだけを当てる。 */
  const canSeeStaff = can(PERM.staffRead)
  const noticeRound = useRef(0)
  const loadNoticeCounts = useCallback(() => {
    const mine = ++noticeRound.current
    const settle = (next: NoticeCounts | 'failed') => {
      if (mine === noticeRound.current) setNoticeCounts(next)
    }
    getNoticeCounts()
      .then((r) => settle(r.ok ? r.value : 'failed'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else settle('failed')
      })
  }, [onUnauthorized])
  useEffect(() => {
    loadNoticeCounts()
    const timer = window.setInterval(loadNoticeCounts, 60_000)
    return () => window.clearInterval(timer)
  }, [loadNoticeCounts])

  /** 対応待ちの一覧と左の列の項目を出す職種（13.2：看護師・医事職員・医師）。管理栄養士は読む権限を持つが担当にならないので、職種でも絞る（許可の判断はサーバー）。 */
  const showsFollowUpList = can(PERM.labFollowUps) && session.roles.some((r) => r === 'nurse' || r === 'clerk' || r === 'physician')
  /** 左の列の対応待ちの件数（7.3a）。読めないときは「（件数を読み込めません）」（UI-6-10）。後から頼んだ読みだけを当てる。 */
  const followUpCountRound = useRef(0)
  const loadFollowUpCount = useCallback(() => {
    if (!showsFollowUpList) return
    const mine = ++followUpCountRound.current
    const settle = (next: FollowUpCount | 'error') => {
      if (mine === followUpCountRound.current) setFollowUpCount(next)
    }
    getFollowUpCount()
      .then((r) => settle(r.ok ? r.value : 'error'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else settle('error')
      })
  }, [showsFollowUpList, onUnauthorized])

  useEffect(() => {
    loadFollowUpCount()
  }, [view, loadFollowUpCount])
  /** 処方箋の対応の件数（件数だけの口。患者の情報を返さず、無操作の時刻を進めない。17.9）。後から頼んだ読みだけを当て、読めなければ前の件数を残さない。 */
  const showsSlips = can(PERM.slipsView)
  const slipCountRound = useRef(0)
  const loadSlipCount = useCallback(() => {
    if (!showsSlips) return
    const mine = ++slipCountRound.current
    const settle = (next: number | 'error') => {
      if (mine === slipCountRound.current) setSlipCount(next)
    }
    getAttentionCount()
      .then((r) => settle(r.ok ? r.value : 'error'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else settle('error')
      })
  }, [showsSlips, onUnauthorized])

  useEffect(() => {
    loadSlipCount()
  }, [view, loadSlipCount])

  // 開いている患者の文書の件数（documents.md 20.6）。読めない職種（管理栄養士・管理者）では、口も呼ばない（拒否の記録を積もらせない）。
  // 患者を開いた回ごとに保管役を作り直し、前の患者の数を1度も見せない。
  const canDocuments = can(PERM.documentPrint) || can(PERM.documentWrite)
  const [countsFor, setCountsFor] = useState<{ token: number; board: CountsBoard } | null>(null)
  if (opened !== null && canDocuments && countsFor?.token !== opened.token) setCountsFor({ token: opened.token, board: new CountsBoard(opened.ref.patientId, opened.ref.accessReason, can(PERM.documentWrite)) })
  const documentCounts = opened !== null && canDocuments && countsFor?.token === opened.token ? countsFor.board : null
  const countsState = useCounts(documentCounts)
  useEffect(() => {
    documentCounts?.connect({ onUnauthorized, onForbidden: env.onForbidden })
    return () => documentCounts?.connect(null)
  }, [documentCounts, onUnauthorized, env.onForbidden])
  // 一覧を読む画面（DO と、書く画面から戻った診察画面）は、一覧の応答の件数を当てるので、件数の口を重ねて呼ばない
  const listsDocuments = useRef(false)
  useEffect(() => {
    listsDocuments.current = view === 'documents' || (view === 'exam' && documentsBack !== null)
  })
  useEffect(() => {
    if (documentCounts === null || listsDocuments.current) return
    // 患者を開いたとき（どの画面でも1回）と、数を見て動く画面を開いたときに読む。患者を開いた直後に診察画面へ進むときは、1回にまとめる
    if (!documentCounts.untouched() && !countingViews.includes(view)) return
    const timer = window.setTimeout(() => void documentCounts.load(), 0)
    return () => window.clearTimeout(timer)
  }, [view, documentCounts])

  const showsNutritionUnread = can(PERM.nutritionRead) && session.roles.includes('physician')
  const nutritionUnreadRound = useRef(0)
  const loadNutritionUnread = useCallback(() => {
    if (!showsNutritionUnread) return
    const mine = ++nutritionUnreadRound.current
    const settle = (next: number | 'error') => {
      if (mine === nutritionUnreadRound.current) setNutritionUnread(next)
    }
    fetchUnreadCount()
      .then((r) => settle(r.ok ? r.value : 'error'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else settle('error')
      })
  }, [showsNutritionUnread, onUnauthorized])
  // 画面を移ったときと、60秒ごとに読む（件数だけの口は患者の情報を返さず、無操作の時刻も進めない）。
  useEffect(() => {
    loadNutritionUnread()
  }, [view, loadNutritionUnread])
  useEffect(() => {
    const timer = window.setInterval(loadNutritionUnread, 60_000)
    return () => window.clearInterval(timer)
  }, [loadNutritionUnread])

  /**
   * 自分の記録の下書きの件数（unfinalized-records.md 12.2）。呼ぶのは RD1 を使える職員の画面だけ（ほかの職員が呼ぶと、そのたびに拒否の記録が残る）。
   * 403 ならセッションを問い直す：職種を外されていれば、権限が消えて項目も読みも止まる（60秒ごとに拒否の記録を積み続けない）。
   */
  const showsDrafts = can(PERM.recordWrite) || can(PERM.nutritionWrite)
  const [draftCount, setDraftCount] = useState<number | 'error' | null>(null)
  /** 件数の口で断られたときの権限の一覧。問い直した後も同じ権限のままなら、もう一度は呼ばない。 */
  const [draftsDenied, setDraftsDenied] = useState<string | null>(null)
  const permissionKey = session.permissions.join(' ')
  const readsDrafts = showsDrafts && draftsDenied !== permissionKey
  const draftCountRound = useRef(0)
  const loadDraftCount = useCallback(() => {
    if (!readsDrafts) return
    const mine = ++draftCountRound.current
    const settle = (next: number | 'error') => {
      if (mine === draftCountRound.current) setDraftCount(next)
    }
    fetchMyDraftCount()
      .then((r) => settle(r.ok ? r.value : 'error'))
      .catch((e: unknown) => {
        if (!alive.current) return
        if (e instanceof UnauthorizedError) return onUnauthorized()
        settle('error')
        if (e instanceof ForbiddenError) {
          setDraftsDenied(permissionKey)
          onForbidden?.()
        }
      })
  }, [readsDrafts, permissionKey, onUnauthorized, onForbidden])
  /** 一覧（RD1）が読んだ件数を、左の列にもそのまま当てる。その前に頼んだ左の列の読みは捨てる。 */
  const applyDraftCount = useCallback((next: number | 'error') => {
    draftCountRound.current++
    setDraftCount(next)
  }, [])
  useEffect(() => {
    // 一覧を開いたときは、一覧が読んだ件数を当てる（同じ件数を2つの口から読んで食い違わせない）
    if (view !== 'recordDrafts') loadDraftCount()
  }, [view, loadDraftCount])
  useEffect(() => {
    const timer = window.setInterval(loadDraftCount, 60_000)
    return () => window.clearInterval(timer)
  }, [loadDraftCount])

  /**
   * 処方の訂正の下書きの件数（医師だけ。prescriptions-ui.md 14.9）。患者の識別情報を返す口なので、時間ごとの自動の読み直しはしない。
   * 読むのは、最初の表示（ログイン・ロックを解いた後）、受付一覧を開いた・読み直したとき、訂正の作成・確定・破棄の後。
   * 一覧の画面は自分で読んだ件数を当てる（applyOpenCorrectionCount）。後から頼んだ読みだけを当てる。
   */
  const showsOpenCorrections = can(PERM.prescription)
  const clearExamRxFocus = useCallback(() => setExamRxFocus(null), [])
  const openCorrectionRound = useRef(0)
  const loadOpenCorrections = useCallback(() => {
    if (!showsOpenCorrections) return
    const mine = ++openCorrectionRound.current
    const settle = (next: number | 'error') => {
      if (mine === openCorrectionRound.current) setOpenCorrectionCount(next)
    }
    fetchOpenCorrections()
      .then((r) => settle(r.ok ? r.value.length : 'error'))
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else settle('error')
      })
  }, [showsOpenCorrections, onUnauthorized])
  const applyOpenCorrectionCount = useCallback((next: number | 'error') => {
    openCorrectionRound.current++
    setOpenCorrectionCount(next)
  }, [])
  const onReceptionView = view === 'reception'
  const openCorrectionsRead = useRef(false)
  useEffect(() => {
    if (openCorrectionsRead.current && !onReceptionView) return
    openCorrectionsRead.current = true
    loadOpenCorrections()
  }, [onReceptionView, loadOpenCorrections])

  /** 一覧（LF1）が読んだ件数を、左の列にもそのまま当てる（範囲の件数と食い違わせない）。その前に頼んだ左の列の読みは捨てる。 */
  const applyFollowUpCount = useCallback((next: FollowUpCount | 'error') => {
    followUpCountRound.current++
    setFollowUpCount(next)
  }, [])

  /** 離れると失われる入力。画面の中の移動（guard）とブラウザの確かめが、同じ答えを使う（unsaved.ts。#1363）。 */
  const comparing = opened !== null && opened.stage !== null
  const register = comparing ? 'input' : reg === null ? 'none' : reg.phase === 'unknown' ? 'unknown' : hasInput(reg) ? 'input' : 'none'
  // 結果を待っている・分かっていない登録（離れた後のものと、登録した患者を読み込んでいる間を含む）は、ロックで知らせごと消えるので、解いた後に知らせる（#1539）
  const registrationUnclear =
    (reg !== null && ['sending', 'unknown', 'reused'].includes(reg.phase)) || (view === 'register' && reg === null && opening !== null) || lateRegistrations.some((l) => l.result.kind === 'waiting' || l.result.kind === 'unclear')
  useReportUnsaved(onRegisterInputChange, registrationUnclear ? 'unclear' : register === 'none' ? 'none' : 'input', 'none')
  const hasPatient = opened !== null
  const unsaved = useMemo(
    () =>
      unsavedInputs({
        view,
        hasPatient,
        exam: examDirty,
        document: documentDirty,
        nutrition: nutritionDirty,
        register,
        history: historyDirty,
        questionnaire: questionnaireDirty,
        followUp: followUpDirty !== false,
        templates: templatesDirty,
        questionnaireItems: questionnaireItemsDirty,
        measurementItems: measurementItemsDirty !== null,
        departmentSettings: departmentSettingsDirty !== null,
        followUpKindSettings: followUpKindDirty !== null,
        documentSettings: documentSettingsDirty,
        staff: staffHolds.size > 0,
        settingForm: settingFormDirty,
        careContact: careContact !== null,
        preinterview: preinterviewDirty,
        patient: patientDirty,
        background: allergyInput !== 'none' || medicalInput !== 'none',
        insurance: insuranceDirty,
      }),
    [view, hasPatient, examDirty, documentDirty, nutritionDirty, register, historyDirty, questionnaireDirty, followUpDirty, templatesDirty, questionnaireItemsDirty, measurementItemsDirty, departmentSettingsDirty, followUpKindDirty, documentSettingsDirty, staffHolds, settingFormDirty, careContact, preinterviewDirty, patientDirty, allergyInput, medicalInput, insuranceDirty],
  )
  /** 離れる前の保存・先の確かめの後にも、今の印で決める（待つ間に書いた入力を落とさない）。 */
  const unsavedNow = useRef(unsaved)
  /** 節K1・K2 の書きかけ（確かめの文で名指しする）。 */
  const backgroundInputs = useRef<readonly (readonly [string, BackgroundInput])[]>([])
  useLayoutEffect(() => {
    unsavedNow.current = unsaved
    backgroundInputs.current = [['アレルギー', allergyInput], ['既往歴・他院の処方薬', medicalInput]]
  }, [unsaved, allergyInput, medicalInput])

  /**
   * 画面Cを読み直す（4.5節）。開いたときの理由を同じく渡し、もう一度選ばせない。
   * 氏名・カナ・生年月日が変わっていたときの帯2の文と、読めずに閉じるときに前に付ける文は、頼む側が決める（既定は置かない。ReloadPatient）。
   */
  const reload = useCallback<ReloadPatient>(async (cause, lead = '') => {
    // 書き込みの応答の後に呼ばれたときは、呼んだ時点で既に別の患者を開いている（閉じている）ことがある。
    // 閉包の患者の「開いた回」がいまと違えば、前の患者を読みにも行かず、何も当てない（呼んだ後の入れ替わりは下の世代で捨てる）。
    if (opened === null || openedToken.current !== opened.token) return
    // 前の「訂正しました」は、断られた後（ほかの操作の後も）には残さない。断られた訂正の完了と読むため（#1391）
    if (cause === 'others') setBannerNotice((cur) => (cur !== null && cur.startsWith(CORRECTED) ? null : cur))
    const mine = generation.current
    const seq = ++reloadSeq.current
    const r = await loadDetail(opened.ref.patientId, opened.ref.accessReason as AccessReason | null)
    // 読み直しの間に別の患者を開いた・開き始めた・閉じたとき、後から別の読み直しを頼んだときは、応答を捨てる（成功も失敗も）。
    if (generation.current !== mine || pendingOpen.current !== null || reloadSeq.current !== seq) return
    if (r.kind === 'ok') {
      if (r.detail.name !== opened.detail.name || r.detail.nameKana !== opened.detail.nameKana || r.detail.birthDate !== opened.detail.birthDate) {
        setBannerNotice(`${cause === 'others' ? '基本情報が変わっていました' : CORRECTED}：${r.detail.name}`)
      }
      // 待つ間に段を終えていることがあるので、今の値の中身だけを替える
      setOpened((cur) => (cur !== null && cur.token === opened.token ? { ...cur, detail: r.detail } : cur))
    } else {
      // 読めなかったときは画面Cを出さない（前の内容も出さない）。書きかけの入力も一緒に消えるので、何が失われたかを書く（#1492、HZ-110）。
      const whose = `${opened.detail.name}さん（患者ID ${formatPatientNumber(opened.detail.patientNumber)}）の`
      const lost = [
        ...backgroundInputs.current.flatMap(([section, input]) =>
          input === 'none'
            ? []
            : input === 'unclear'
              ? [`${whose}${section}は、送った内容を記録できたか分からないまま、入力が失われました。開き直して、記録されているかを確かめてください。`]
              : input === 'lost'
                ? [`${whose}${section}に出ていた、書いていた内容の知らせは失われました。開き直して、今の記録を確かめてください。`]
              : [`${whose}${section}に入れていた、記録していない内容は失われました。`],
        ),
        ...(unsavedNow.current.has('insurance') ? [`${whose}保険・資格確認に入れていた、記録していない内容は失われました。`] : []),
      ].join('')
      const stage = openedNow.current?.stage ?? null
      closePatient()
      // 照らし合わせの途中なら、登録の入力を持って候補の一覧に戻る
      if (stage !== null) setReg(stage.reg)
      setView(stage === null ? 'home' : 'register')
      setOpenError(lead + (r.kind === 'failed' && r.message !== '' ? r.message : '患者の基本情報を読み込めませんでした。患者を開き直してください。') + lost)
    }
  }, [opened, loadDetail, closePatient, setView])

  /** 閉じる前に確かめる入力がある窓の数（予診の訂正・テンプレート）。 */
  const [unsavedWindows, setUnsavedWindows] = useState(0)
  const holdUnsaved = useCallback<HoldUnsaved>(() => {
    setUnsavedWindows((n) => n + 1)
    return () => setUnsavedWindows((n) => n - 1)
  }, [])
  useBrowserLeavePrompt(unsaved.size > 0 || unsavedWindows > 0)

  /**
   * 画面を離れる前の確かめ（4.2・4.4節、UI-3-8）。確かめるかどうかは unsaved で決める（印を直接読まない）。確かめが要らなければすぐ進む。
   * target：別の患者を開こうとしているときの、開く患者の呼び方（「○○さん」）。知らせに閉じる患者と開く患者の両方を書く（UI-3-8）。
   * ここでは入力の印を消さない（unsaved.ts の頭の注）。移れば画面が消えて画面の側が消し、移れずに残ったら次も確かめる。
   * 患者の読み込み中に行き先を押したら、押した時点で読み込みをやめる。別の患者を開く操作（target あり）でも同じ：確かめの窓の後ろで前に頼んだ患者に替わらず、
   * ［この画面に残る］を選んだら、どちらの患者も開かない（#1539）。
   * action：押した操作。確かめの見出し・ボタン・文を操作の名前に合わせる（ログアウトなら「ログアウト」と書く。PR #263 の画面のレビューの推奨1）。
   */
  const guard = useCallback(
    (proceed: () => void, target?: string, action: LeaveAction = 'move', keepsPatient = false) => {
      cancelOpening()
      // 離れる前の保存を待った後に出す確かめ。待つ間にほかの窓（破棄・開く理由など）が開いていたら、重ねずに今の画面に残る（UI-5-11。#1322）。
      // 前の離れる操作の確かめが出ているときは、後に押した操作の確かめに替える。
      const askAfterWait = (next: LeavePrompt) => {
        const n = ++leavePromptSeq.current
        flushSync(() => setLeavePrompt((now) => (now !== null || !dialogIsOpen() ? { ...next, n, follows: now !== null } : null)))
      }
      /** 押した操作への、最初の確かめ。 */
      const askFirst = (next: LeavePrompt) => setLeavePrompt({ ...next, n: ++leavePromptSeq.current, follows: false })
      /** 前の確かめに答えた後の、続きの確かめ。 */
      const askNext = (next: LeavePrompt) => setLeavePrompt({ ...next, n: ++leavePromptSeq.current, follows: true })
      const verb = action === 'logout' ? 'ログアウトしますか' : '移りますか'
      /**
       * 患者の記録の、残りの入力（基本情報・受付・予約の段、アレルギー・既往歴などの段、保険・資格確認）を確かめてから進む。
       * 診察・予診などの確かめや、離れる前の保存の後にも続ける（先のものに答えた・保存できたことを理由に、残りを黙って捨てない。#1386）。
       */
      const askRest = (ask: (next: LeavePrompt) => void, next: () => void) => {
        const now = unsavedNow.current
        const written = now.has('patient') || now.has('background')
        if (opened === null || (!written && !now.has('insurance'))) return next()
        // 節I（保険・資格確認）の入力の段は、開いた回の間このタブが持つので、同じ患者のまま別の画面へ移るだけなら捨てない（知らせない）。
        // 別の患者を開く・患者を閉じる・ログアウトするときは知らせ、切り替えたら捨てて新しい患者に引き継がない（insurance.md 13.6節。UI-3-8）。
        if (!written && !insuranceDialogDirty && keepsPatient && target === undefined && action === 'move') return next()
        const { name } = opened.detail
        const leave = action === 'logout' ? 'ログアウトすると' : '離れると'
        // 何を失うかを書く。診察の記録は自動で保存されるので、「保存していない入力」だけでは保存済みと読んで捨てうる（#1386、HZ-110）
        const background = backgroundInputs.current
          .filter(([, input]) => input !== 'none')
          .map(([section, input]) =>
            input === 'unclear'
              ? `${name}さんの${section}を記録できたか分かっていません。${leave}、入れた内容は失われます。先に、もう一度同じ操作をして確かめてください（二重には記録されません）。`
              : input === 'lost'
                ? // もう記録できない内容なので、「戻れば記録できる」と読ませない
                  `${name}さんの${section}に、書いていた内容の知らせが残っています（今の記録には入っていないことがあります）。${leave}、その内容は読めなくなります。先に、${section}の知らせを確かめてください。`
              : `${name}さんの${section}に、記録していない入力があります（自動では記録されません）。${leave}、入れた内容は失われます。`,
          )
        const others = now.has('patient') || now.has('insurance')
        const close = `${name}さんの画面を閉じて${target === undefined ? verb : `${target}を開きますか`}。`
        ask({
          action,
          message: [...background, ...(others ? [`保存していない入力があります。${close}`] : target !== undefined ? [close] : [])],
          proceed: () => {
            // 別の患者を開くときは、開けた後に openPatient が捨てる。ログアウトは、終えられなければこの画面に残る
            if (target === undefined && action === 'move') discardInsuranceInput()
            next()
          },
        })
      }
      /** 確かめの窓で［入力を捨てて移る］を選んだ後。 */
      const onward = () => askRest(askNext, proceed)
      /** 残りを確かめてから、患者の登録の途中のもの（あれば）も捨てて進む。 */
      const leaveRest = (ask: (next: LeavePrompt) => void) =>
        askRest(ask, () => {
          // 別の患者を開けない・ログアウトできないときは、この画面に残る。登録の入力と段は、開けた後に openPatient が捨てる（#1510）
          if (action === 'logout' || target !== undefined) return proceed()
          const comparingNow = openedNow.current !== null && openedNow.current.stage !== null
          // 同じ人かを決めていない候補を、開いたまま残さない。読み込み中の候補も、後から届いても開かない
          if (comparingNow || regNow.current !== null) closePatient()
          dropRegistration()
          proceed()
          if (comparingNow && patientViews.includes(viewNow.current)) {
            setSearchFocus((n) => n + 1)
            setSearchPrefill(null)
            setSearchNotice(CANDIDATE_CLOSED)
            setView('search')
          }
        })
      leaveMark.current++
      // 診察画面を離れるときは、知らせより先に下書きの保存を試みる（visit-flow.md 14.6節）。保存できなければ確かめる。
      if (unsaved.has('exam') && examFlush.current !== null) {
        const flushed = leaving.begin()
        void examFlush.current().finally(flushed).then((left) => {
          if (left.length === 0) return askRest(askAfterWait, proceed)
          askAfterWait({
            action,
            message: { left },
            addenda: { of: 'exam', unsaved: addendaNow.current.exam, allSaved: false },
            proceed: onward,
          })
        })
        return
      }
      // 文書を書く画面（DW）も、先に保存してから移る。保存できない・保存できなくなった入力があれば確かめる（documents.md 20.4・26.7。HZ-110）。
      if (view === 'documentWrite' && documentFlush.current !== null) {
        const flushed = leaving.begin()
        void documentFlush.current().finally(flushed).then((saved) => {
          if (saved) return askRest(askAfterWait, proceed)
          askAfterWait({
            action,
            message: `${opened === null ? '' : `${opened.detail.name}さんの`}文書の下書きに、保存できていない入力があります。${action === 'logout' ? 'ログアウトすると' : '離れると'}、その入力は失われます。`,
            proceed: onward,
          })
        })
        return
      }
      // 栄養指導の記録（N）も、診察画面と同じく先に保存し、終わってから移る。保存できなければ確かめる（nutrition-records.md 15.2・15.5。HZ-110）。
      if (unsaved.has('nutrition') && nutritionFlush.current !== null) {
        const flushed = leaving.begin()
        void nutritionFlush.current().finally(flushed).then(({ saved, kept }) => {
          if (saved && !kept) return askRest(askAfterWait, proceed)
          askAfterWait({
            action,
            message: `${opened === null ? '' : `${opened.detail.name}さんの`}栄養指導の${saved ? '記録：' : '書きかけに、保存できていない入力があります。'}${kept ? '選ばなかった文が、記録の面に残っています。' : ''}${action === 'logout' ? 'ログアウトすると' : '離れると'}、${saved ? 'その文' : kept ? 'その入力と文' : 'その入力'}は失われます。`,
            proceed: onward,
          })
        })
        return
      }
      // 登録の入力は、すべての確かめに答えてから捨てる。ログアウトは、終えられなければこの画面に残るので、入力も［登録されたか確かめる］も残す
      if (unsaved.has('registerUnknown')) {
        askFirst({
          action,
          message:
            action === 'logout'
              ? '登録できたかどうか、まだ分かっていません。ログアウトすると、登録を確かめるための案内も消えます。先に［登録されたか確かめる］を押してください。'
              : '登録できたかどうか、まだ分かっていません。離れる前に［登録されたか確かめる］を押してください。',
          proceed: () => leaveRest(askNext),
        })
        return
      }
      if (unsaved.has('register')) {
        askFirst({
          action,
          message: registerLeaveText(comparing ? 'comparing' : (reg?.phase ?? 'input'), action),
          // 開いている患者の記録に書きかけがあれば、続けて確かめる（照らし合わせの段の間は書けないので、ない。#1499）
          proceed: () => leaveRest(askNext),
        })
        return
      }
      // 過去の記録（画面H）の追記の下書きの書きかけ（追記の下書きは自動では保存しない。#548 の画面の確認の必須3）。
      if (unsaved.has('history') && opened !== null) {
        const leave = action === 'logout' ? 'ログアウトすると' : '離れると'
        askFirst({
          action,
          addenda: { of: 'history', unsaved: addendaNow.current.history, allSaved: false },
          message:
            target === undefined
              ? `${opened.detail.name}さんの追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。${leave}、入れた内容は失われます。`
              : `${opened.detail.name}さんの追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。${opened.detail.name}さんの画面を閉じて${target}を開くと、入れた内容は失われます。`,
          proceed: onward,
        })
        return
      }
      // 画面Q（問診）の書き写しの書きかけ（自動では保存しない。questionnaire-intake.md 17.11、UI-3-8）。
      if (unsaved.has('questionnaire') && opened !== null) {
        const input = `${opened.detail.name}さんの問診に、保存していない入力があります。`
        askFirst({
          action,
          message:
            action === 'logout' ? `${input}入力を捨ててログアウトしますか。` : target === undefined ? `${input}入力を捨てて別の画面に移りますか。` : `${input}入力を捨てて${opened.detail.name}さんの画面を閉じ、${target}を開きますか。`,
          proceed: onward,
        })
        return
      }
      // 結果への対応（LF2）の連絡の試みの書きかけ（自動では保存しない。PR #1047 の臨床安全 E2）。
      if (unsaved.has('followUp') && opened !== null) {
        const leave = target === undefined ? (action === 'logout' ? 'ログアウトすると' : '離れると') : `${opened.detail.name}さんの画面を閉じて${target}を開くと`
        askFirst({
          action,
          message:
            followUpDirty === 'unknown'
              ? `${opened.detail.name}さんの連絡の試みを記録できたか分かっていません。${leave}、同じ操作として送り直せなくなります。先に［連絡の試みを記録する］をもう一度押してください。`
              : `${opened.detail.name}さんの連絡の試みに、記録していない入力があります。${leave}、入れた内容は失われます。`,
          proceed: onward,
        })
        return
      }
      // 継続管理の作業（K2）の連絡の記録。作業の患者の入力で、本体の患者は閉じてある（care-followup.md 12.2。#1386）。
      if (unsaved.has('careContact') && careContact !== null) {
        const leave = action === 'logout' ? 'ログアウトすると' : target === undefined ? '離れると' : `この作業を閉じて${target}を開くと`
        askFirst({
          action,
          message: careContact.unclear
            ? `${careContact.who}への連絡を記録できたか分かっていません。${leave}、同じ操作として送り直せなくなります。先に［記録する］をもう一度押してください。`
            : `${careContact.who}への連絡の記録に、記録していない入力があります。${leave}、入れた内容は失われます。`,
          proceed,
        })
        return
      }
      // 画面 TP の自分・医療機関のテンプレート、問診の項目の設定（画面QS）などの設定の、保存していない入力（患者に結び付かない入力。#547・#992・#546、UI-3-8）。
      if (unsaved.has('settings')) {
        const where = target === undefined ? '別の画面' : target
        askFirst({
          action,
          message: action === 'logout' ? '保存していない入力があります。入力を捨ててログアウトしますか。' : `保存していない入力があります。入力を捨てて${where}を開きますか。`,
          proceed: onward,
        })
        return
      }
      // 測定の項目の設定（画面MS）の書きかけ。どの項目かを文に出す（患者に結び付かない入力。preinterview.md 15.9）。印は、画面が消えたときに画面が消す。
      if (unsaved.has('measurementItems')) {
        askFirst({ action, message: `${measurementItemsDirty}入力を捨てて${action === 'logout' ? 'ログアウトしますか' : `${target ?? '別の画面'}を開きますか`}。`, proceed: onward })
        return
      }
      // 診療科の設定の書きかけ。どの診療科かを文に出す（測定の項目の設定と同じ）。
      if (unsaved.has('departmentSettings')) {
        askFirst({ action, message: `${departmentSettingsDirty}入力を捨てて${action === 'logout' ? 'ログアウトしますか' : `${target ?? '別の画面'}を開きますか`}。`, proceed: onward })
        return
      }
      // 検査結果への対応の設定の書きかけ（診療科の設定と同じ）。
      if (unsaved.has('followUpKindSettings')) {
        askFirst({ action, message: `${followUpKindDirty}入力を捨てて${action === 'logout' ? 'ログアウトしますか' : `${target ?? '別の画面'}を開きますか`}。`, proceed: onward })
        return
      }
      // 予診の書きかけ（予診は自動では保存しない。#993）。残りの入力（基本情報・保険）の確かめは、この後に続ける。
      if (unsaved.has('preinterview') && opened !== null) {
        const leave = target === undefined ? (action === 'logout' ? 'ログアウトすると' : '離れると') : `${opened.detail.name}さんの画面を閉じて${target}を開くと`
        askFirst({
          action,
          message: preinterviewUnclear
            ? `${opened.detail.name}さんの予診を記録できたか分かっていません。${leave}、同じ内容として送り直せなくなります。先に［もう一度送って確かめる］を押してください。`
            : `${opened.detail.name}さんの予診に、記録していない入力があります（予診は自動では保存されません）。${leave}、入れた内容は失われます。`,
          proceed: () => leaveRest(askNext),
        })
        return
      }
      leaveRest(askFirst)
    },
    [unsaved, reg, comparing, insuranceDialogDirty, discardInsuranceInput, opened, view, followUpDirty, careContact, measurementItemsDirty, departmentSettingsDirty, followUpKindDirty, preinterviewUnclear, leaving, closePatient, setView, cancelOpening, dropRegistration],
  )

  /**
   * 帯1の「ログアウト」。保存していない入力があれば、移る前と同じ確かめを出す（UI-3-8・5節の「中くらい」）。
   * 成功したら App がログイン画面に移す（この画面は消える）。失敗したらこの画面のまま知らせ、もう一度押せるようにする。
   */
  const logout = useCallback(() => {
    if (logoutInFlight.current) return
    guard(() => {
      if (logoutInFlight.current) return
      logoutInFlight.current = true
      setLoggingOut(true)
      setLogoutError(null)
      onLogout().catch(() => {
        logoutInFlight.current = false
        setLoggingOut(false)
        // 登録した患者の読み込みは押した時点でやめたので、戻る登録の画面がない。患者IDの知らせを使える、患者を探す画面にする（#1539）
        if (viewNow.current === 'register' && regNow.current === null) setView('search')
        setLogoutError('ログアウトできませんでした。この端末はまだあなたの名前で使える状態です。通信を確かめて、もう一度［ログアウト］を押してください。離席するときは［ロック］を押してください。')
      })
    }, undefined, 'logout')
  }, [guard, onLogout, setView])

  const go = useCallback(
    (next: View) => {
      cancelOpening()
      // 入力のある画面で、左の列の今の画面をもう一度押しても、何も離れないので確かめない。
      if (view === next && staysWhenPressedAgain.includes(next)) return
      guard(() => {
        setOpenError(null)
        if (next === 'register') {
          // 登録の間は、それまで開いていた患者を閉じる（3節。前の患者の帯2のまま新しい患者を入れない）。
          closePatient()
          setReg(newRegState())
        }
        if (next === 'search') {
          setSearchFocus((n) => n + 1)
          setSearchPrefill(null)
        }
        if (next !== 'search') setSearchNotice(null)
        // 行き先の列から職員の管理・申請・権限の一覧・安全設定の確かめをもう一度押したら、読み直す。
        if (next === 'staffList' || next === 'privileges' || next === 'securityReview') setStaffRound((n) => n + 1)
        if (next === 'staffChanges') setStaffChange((c) => ({ id: null, n: c.n + 1 }))
        if (next === 'reception' && view !== 'reception') setReceptionSelect((r) => ({ id: null, n: r.n }))
        // 栄養指導の一覧に戻ったら、開いていた依頼の回を終える（14.4 の6）。
        if (next === 'nutritionList') setNutritionOpen(null)
        if (next === 'nutritionUnread') setNutritionUnreadVisit((n) => n + 1)
        if (next === 'recordDrafts' || next === 'allRecordDrafts') setDraftsVisit((v) => ({ n: v.n + 1, start: null }))
        if (next === 'history') setHistoryFilter((h) => ({ filter: noHistoryFilter, n: h.n + 1 }))
        // 行き先の列から継続管理を開いたときは、抽出してから一覧を読む（12.4 の1）。
        if (next === 'care') {
          setCareList((l) => ({ mode: 'extract', n: l.n + 1 }))
          setCareFromMetrics({ on: false, section: null })
        }
        // 行き先の列から集計を開き直したら、期間を既定（前の月）に戻す（care-metrics.md 14.2）。
        if (next === 'careMetrics') {
          setMetricsMemo(null)
          setMetricsRound((n) => n + 1)
        }
        // 行き先の列から画面L1 を開いたときは、今日・選びなしから読み直す（billing-link-m3-ui.md 3節）。
        if (next === 'receiptVisits') setReceiptList((l) => ({ date: null, select: null, n: l.n + 1 }))
        // 行き先の列から照合できなかった結果を開いたときは、探している患者・知らせを消して読み直す（lab-results-import.md 13.5）。
        if (next === 'labUnmatched') {
          setLabSearched(null)
          setLabLinked(null)
          setLabMatching((m) => ({ reportId: null, n: m.n + 1 }))
        }
        setView(next)
      }, undefined, 'move', next !== 'register')
    },
    [guard, closePatient, setView, view, cancelOpening],
  )

  /**
   * 一覧・帯2・画面Cの印から別の患者を開く。name は開く患者の氏名（分からなければ null）。
   * 保存していない入力があれば、切り替える前に、閉じる患者と開く患者の両方を氏名で知らせる（UI-3-8）。
   */
  const openFromList = useCallback(
    (patientId: PatientId, identity: string, name: string | null, rowEncounterId?: string) => {
      guard(() => void openPatient(patientId, identity, { rowEncounterId }), name !== null ? `${name}さん` : identity)
    },
    [guard, openPatient],
  )

  const openRow = (row: IdentityRow) => openFromList(row.patientId, identityText(row), row.name)

  /**
   * 画面G（訂正の確かめ待ち）の行から開く。保険の行なら、開いた後に節Iの、行の versionId の「レセコンとの確かめ待ち」の行にフォーカスを移す
   * （見つからなければ節Iの見出し。insurance.md 13.9節）。開く口は同じ（開く理由の段も今のまま）。
   */
  const openReviewRow = (row: IdentityRow, item: ReviewItem) => {
    guard(
      () => {
        setInsuranceFocus(item.kind === 'insurance' ? { patientId: row.patientId, versionId: item.versionId, n: Date.now() } : null)
        void openPatient(row.patientId, identityText(row))
      },
      `${row.name}さん`,
    )
  }

  /** 受付一覧の行から診察画面を開く（14.2節）：患者を開く口をそのまま通し、開けたらその受付の診察画面にする。 */
  const openExam = (row: EncounterRow) => {
    guard(() => {
      void openPatient(row.patientId, identityText(row), { encounterId: row.encounterId }).then((ok) => {
        if (!ok) return
        setExam({ encounterId: row.encounterId, patientId: row.patientId })
        setEncounterTime({ encounterId: row.encounterId, patientId: row.patientId, acceptedAt: row.acceptedAt })
        setView('exam')
      })
    }, row.name !== null ? `${row.name}さん` : identityText(row))
  }

  /**
   * 未確認の結果の一覧（LP）の行・知らせから結果を開く（lab-results-review.md 13.2・13.8 の LS-4）：行の患者 ID で患者を開く口をそのまま通し
   * （帯2の切り替え・UI-3-6・保存していない入力があれば UI-3-8）、開けたら検査結果の画面（LR）でその報告を開く。LR はその患者の ID で 7.1・7.2 を読む。
   */
  const openLabReport = (target: OpenLabReport) => {
    guard(() => {
      void openPatient(target.patientId, target.identity).then((ok) => {
        if (!ok) return
        setLabResultsOpen((cur) => ({ patientId: target.patientId, reportId: target.reportId, n: (cur?.n ?? 0) + 1 }))
        setView('labResults')
      })
    }, `${target.name}さん`)
  }

  /** 取消の知らせの患者を開いて、過去の記録を出す（引用した記録の版を確かめるため）。取り消した版が載っていれば、取消した記録も出す。 */
  const openNoticeHistory = (target: OpenPatientHistory) => {
    guard(() => {
      void openPatient(target.patientId, target.identity).then((ok) => {
        if (!ok) return
        setHistoryFilter((h) => ({ filter: { ...noHistoryFilter, includeVoided: target.withVoided }, n: h.n + 1, toHeading: true }))
        setView('history')
      })
    }, `${target.name}さん`)
  }

  /** 開いている患者の検査結果の画面（LR）を開く（左の列の［検査結果］・過去の記録の行の［検査結果の画面で開く］。同じ患者なので患者は開き直さない）。 */
  const openLabResults = (reportId: string | null) => {
    if (opened === null) return
    const patientId = opened.ref.patientId
    guard(
      () => {
        setLabResultsOpen((cur) => ({ patientId, reportId, n: (cur?.n ?? 0) + 1 }))
        setView('labResults')
      },
      undefined,
      'move',
      true,
    )
  }

  /** 左の列から未確認の結果の一覧（LP）をその範囲で開く（13.7 の「左の列の件数」）。 */
  const openLabPending = (scope: LabPendingScope) => {
    guard(
      () => {
        setOpenError(null)
        setLabPending((cur) => ({ scope, n: cur.n + 1 }))
        setView('labPending')
      },
      undefined,
      'move',
      true,
    )
  }

  /** 左の列から対応待ちの一覧（LF1）をその範囲で開く（lab-result-followups.md 13.2）。 */
  const openFollowUpList = (scope: LabFollowUpScope) => {
    guard(
      () => {
        setOpenError(null)
        setFollowUpList((cur) => ({ scope, n: cur.n + 1 }))
        setView('labFollowUpList')
      },
      undefined,
      'move',
      true,
    )
  }

  /**
   * 対応待ちの一覧（LF1）の行・知らせから、患者を開いてその指示の詳細（LF2）を出す（13.2・13.3 の6・8）：患者を開く口をそのまま通し、
   * 開けたら、選んだ指示の ID を開いた回の印と一緒に渡す（別の患者・別の回に当てない。HZ-006・HZ-570）。
   */
  const openFollowUp = (target: OpenLabFollowUp) => {
    guard(() => {
      void openPatient(target.patientId, target.identity).then((ok) => {
        if (!ok) return
        const token = openedToken.current
        setFollowUpOpen((cur) => ({ token, followUpId: target.followUpId, n: (cur?.n ?? 0) + 1 }))
        setView('labFollowUps')
      })
    }, `${target.name}さん`)
  }

  /**
   * 開いている患者の「結果への対応」（LF2）を開く（左の列・報告の「対応」から）。同じ患者なので患者は開き直さない。followUpId を省くと並びの先頭。
   * 診察画面などの書きかけは、ほかの行き先と同じ確かめを通す。
   */
  const openOwnFollowUps = (followUpId: string | null) => {
    cancelOpening()
    if (opened === null || (view === 'labFollowUps' && followUpId === null)) return
    const token = opened.token
    guard(
      () => {
        setFollowUpOpen((cur) => ({ token, followUpId, n: (cur?.n ?? 0) + 1 }))
        setView('labFollowUps')
      },
      undefined,
      'move',
      true,
    )
  }

  /** 検査結果の画面・診察画面に渡す、結果への対応の使い方（読む権限があるときだけ。表示の補助で、許可はサーバー）。 */
  const followUpUse = can(PERM.labFollowUps) ? { staffName: session.displayName, onOpen: (followUpId: string) => openOwnFollowUps(followUpId) } : undefined

  /**
   * 栄養指導の一覧の行から依頼を開く（14.4）：患者を開く口をそのまま通し（保存していない入力の確かめ・開く理由もそこで出る）、
   * 開けたときだけ、選んだ依頼の ID を開いた回の印と一緒に渡す。
   */
  const openNutritionRequest = (target: OpenNutritionRequest) => {
    guard(() => {
      void openPatient(target.patientId, target.identity).then((ok) => {
        if (!ok) return
        const token = openedToken.current
        setNutritionOpen({ token, nutritionRequestId: target.nutritionRequestId, n: ++nutritionRound.current })
        setNutritionEncounter(target.encounterId === null ? null : { token, patientId: target.patientId, encounterId: target.encounterId })
        setView('nutritionRequest')
      })
    }, `${target.name}さん`)
  }

  /** 開いている患者の栄養指導の記録の画面（N）を開く。開くたびに作り直す（前の受付・前の選びを持ち越さない）。 */
  const openNutritionRecord = (entry: NutritionEntry) => {
    guard(
      () => {
        setNutritionRecord({ token: openedToken.current, entry, n: ++nutritionRound.current })
        setView('nutritionRecord')
      },
      undefined,
      'move',
      true,
    )
  }
  /** 診察画面の「文書」から、文書を書く画面（DW）を開く。作成の応答を待つ間に患者が替わっていたら開かない。 */
  const openDocument = (token: number, encounterId: string, documentId: string, from: 'exam' | 'documents' = 'exam') => {
    guard(
      () => {
        if (openedToken.current !== token) return
        setDocumentWrite((cur) => ({ token, encounterId, documentId, from, n: (cur?.n ?? 0) + 1 }))
        setView('documentWrite')
      },
      undefined,
      'move',
      true,
    )
  }
  /** 開いている患者の文書の一覧（DO）を開く。start は、選んだ状態で始める文書。 */
  const showDocuments = (token: number, start: { encounterId: string; documentId: string; title: string } | null, notice: string | null) => {
    if (openedToken.current !== token) return
    setDocumentsAt((cur) => ({ token, start, notice, n: (cur?.n ?? 0) + 1 }))
    setView('documents')
  }
  /** 左の列・会計連携・処方箋の「文書」。 */
  const openDocuments = () => {
    cancelOpening()
    if (opened === null || view === 'documents') return
    const { token } = opened
    guard(() => showDocuments(token, null, null), undefined, 'move', true)
  }
  const documentsUse = documentCounts === null ? undefined : { counts: documentCounts, onOpen: openDocuments }
  /** 文書を書く画面から、同じ受付の診察画面の「文書」の面へ戻る（26.0）。 */
  const backToExamDocuments = (token: number, encounterId: string, notice: string | null) => {
    if (openedToken.current !== token) return
    setDocumentsBack({ token, encounterId, notice })
    setView('exam')
  }
  /** 患者の取り違えの 409 の後：患者を開き直して、その受付の診察画面の「文書」へ進む（20.13。画面が患者・受付を推し量って送り直さない）。 */
  const reopenDocumentPatient = (encounterId: string, to: 'exam' | 'documents' = 'exam') => {
    if (opened === null) return
    const { ref, detail } = opened
    guard(() => {
      void openPatient(ref.patientId, `患者ID ${formatPatientNumber(detail.patientNumber)}  ${detail.name}  ${detail.nameKana}  ${formatBirth(detail.birthDate, detail.age)}`, { encounterId }).then((ok) => {
        if (!ok) return
        if (to === 'documents') return showDocuments(openedToken.current, null, null)
        setExam({ encounterId, patientId: ref.patientId })
        backToExamDocuments(openedToken.current, encounterId, null)
      })
    })
  }
  /** 開いている患者の栄養指導の記録を読む画面（NV）を開く（過去の記録の［開いて読む］）。 */
  const readNutritionRecord = (recordId: string) => {
    guard(
      () => {
        setNutritionReading({ token: openedToken.current, recordId, n: ++nutritionRound.current })
        setView('nutritionReading')
      },
      undefined,
      'move',
      true,
    )
  }
  /** 未読の一覧（NU1）の行から：患者を開く口をそのまま通し、開けたときだけ、その記録を開いた回の印と一緒に渡す。 */
  const openUnreadNutrition = (target: OpenNutritionRecord) => {
    guard(() => {
      void openPatient(target.patientId, target.identity).then((ok) => {
        if (!ok) return
        setNutritionReading({ token: openedToken.current, recordId: target.recordId, n: ++nutritionRound.current })
        setView('nutritionReading')
      })
    }, `${target.name}さん`)
  }
  /** 過去の記録を、栄養指導の記録だけに絞って開く（15.2 の参照の面・15.10 のタブ）。 */
  const openNutritionHistory = () => {
    guard(
      () => {
        setHistoryFilter((h) => ({ filter: { ...noHistoryFilter, recordType: 'nutrition_guidance' }, n: h.n + 1 }))
        setView('history')
      },
      undefined,
      'move',
      true,
    )
  }
  /** ロックの前に、栄養指導の書きかけの保存を送り始める（結果は待たない。離席の前に画面を隠すのを遅らせない）。 */
  const lock = () => {
    if (view === 'nutritionRecord' && nutritionDirty) void nutritionFlush.current?.()
    onLock()
  }

  /** 栄養指導の一覧の行から患者を開く：行に本日の受付があれば、その受付を開いた回の印と一緒に覚える（問診の入口。#546 のコメント 5）。 */
  const openNutritionPatient = (row: IdentityRow, encounterId: string | null) => {
    guard(() => {
      void openPatient(row.patientId, identityText(row)).then((ok) => {
        if (ok) setNutritionEncounter(encounterId === null ? null : { token: openedToken.current, patientId: row.patientId, encounterId })
      })
    }, `${row.name}さん`)
  }

  /** 受付一覧の行から予診の画面を開く（#531）：患者を開く口をそのまま通し、開けたらその受付の予診の面にする。 */
  const openPreinterview = (row: EncounterRow) => {
    guard(() => {
      void openPatient(row.patientId, identityText(row), { encounterId: row.encounterId }).then((ok) => {
        if (!ok) return
        setPreinterview({ encounterId: row.encounterId, patientId: row.patientId })
        setEncounterTime({ encounterId: row.encounterId, patientId: row.patientId, acceptedAt: row.acceptedAt })
        setView('preinterview')
      })
    }, row.name !== null ? `${row.name}さん` : identityText(row))
  }

  /** 受付一覧の行から問診（画面Q）を開く（questionnaire-intake.md 17.2）：患者を開く口をそのまま通し、開けたらその受付の問診にする。 */
  const openQuestionnaire = (row: EncounterRow) => {
    guard(() => {
      void openPatient(row.patientId, identityText(row), { encounterId: row.encounterId }).then((ok) => {
        if (!ok) return
        setQuestionnaire({ encounterId: row.encounterId, patientId: row.patientId })
        setEncounterTime({ encounterId: row.encounterId, patientId: row.patientId, acceptedAt: row.acceptedAt })
        setView('questionnaire')
      })
    }, row.name !== null ? `${row.name}さん` : identityText(row))
  }

  /** 受付一覧の行から会計連携を開く（14.2節）：患者を開く口をそのまま通し、開けたらその受付の会計連携（画面B）にする。 */
  const openBilling = (row: EncounterRow) => {
    guard(() => {
      void openPatient(row.patientId, identityText(row), { encounterId: row.encounterId }).then((ok) => {
        if (!ok) return
        setBilling({ encounterId: row.encounterId, patientId: row.patientId })
        setEncounterTime({ encounterId: row.encounterId, patientId: row.patientId, acceptedAt: row.acceptedAt })
        setView('billing')
      })
    }, row.name !== null ? `${row.name}さん` : identityText(row))
  }

  /** 受付一覧の行から処方箋の画面（PS）を開く（prescription-slips.md 17.1 の1）：患者を開く口をそのまま通し、開けたらその受付の PS にする。 */
  const openSlips = (row: EncounterRow) => {
    guard(() => {
      void openPatient(row.patientId, identityText(row), { encounterId: row.encounterId }).then((ok) => {
        if (!ok) return
        setSlips((cur) => ({ encounterId: row.encounterId, patientId: row.patientId, prescriptionId: null, back: null, n: (cur?.n ?? 0) + 1 }))
        setEncounterTime({ encounterId: row.encounterId, patientId: row.patientId, acceptedAt: row.acceptedAt })
        setView('slips')
      })
    }, row.name !== null ? `${row.name}さん` : identityText(row))
  }

  /** 処方箋の対応待ち（受付の日をまたぐ一覧）の行から（17.1 の4）：行の患者を開き、行の受付と処方の PS を出す。 */
  const openAttentionSlips = (target: OpenAttention) => {
    guard(() => {
      void openPatient(target.patientId, target.identity, { encounterId: target.encounterId }).then((ok) => {
        if (!ok) return
        setSlips((cur) => ({ encounterId: target.encounterId, patientId: target.patientId, prescriptionId: target.prescriptionId, back: 'slipAttention', n: (cur?.n ?? 0) + 1 }))
        setView('slips')
      })
    }, `${target.name}さん`)
  }

  /** 処方の訂正の下書きの一覧（受付の日をまたぐ）の行から（prescriptions-ui.md 14.9）：行の患者を開き、行の受付の診察画面で、その下書きのカードへ進む。 */
  const openCorrectionDraft = (target: OpenCorrectionTarget) => {
    guard(() => {
      void openPatient(target.patientId, target.identity, { encounterId: target.encounterId }).then((ok) => {
        if (!ok) return
        setExam({ encounterId: target.encounterId, patientId: target.patientId })
        setExamRxFocus({ token: openedToken.current, prescriptionId: target.prescriptionId })
        setView('exam')
      })
    }, `${target.name}さん`)
  }

  /**
   * 記録の下書きの一覧（RD1）の行から（unfinalized-records.md 12.6）：患者を開く口をそのまま通し、開けたら、選んだ下書き（記録・版）を渡してその受付の画面を開く。
   * 渡さないと、同じ受付にある別の下書き（先頭）が出て、選んだものと違う記録に書く（HZ-104・HZ-187）。
   */
  const openDraftRow = (row: MyDraftRow) => {
    const nutrition = row.recordType === NUTRITION_GUIDANCE
    const key: DraftKey = { recordId: row.recordId, versionNumber: row.versionNumber }
    const { encounterId, serviceDate } = row
    const { patientId } = row.patient
    guard(() => {
      void openPatient(patientId, identityText(row.patient), nutrition ? undefined : { encounterId }).then((ok) => {
        if (!ok) return
        const token = openedToken.current
        if (nutrition) {
          setNutritionRecord({ token, entry: { kind: 'record', encounterId, recordId: row.recordId, draft: true }, n: ++nutritionRound.current })
          setView('nutritionRecord')
        } else {
          examDrafts.current = {
            token,
            encounterId,
            memo: row.recordType === PHYSICIAN_ADDENDUM ? { ...emptyMemo, addendum: key } : { ...emptyMemo, mark: { ...key, attemptNumber: null }, fromList: true },
          }
          setExam({ encounterId, patientId })
          setView('exam')
        }
        setDraftsOpened({ token, encounterId, serviceDate, row: key, screen: nutrition ? 'nutritionRecord' : 'exam', here: true })
      })
    }, `${row.patient.name}さん`)
  }
  /** ［記録の下書きに戻る］：一覧を読み直し、開いた行が残っていれば選んだ形で出す。 */
  const backToDrafts = (start: DraftKey) => {
    cancelOpening()
    guard(
      () => {
        setOpenError(null)
        setDraftsVisit((v) => ({ n: v.n + 1, start }))
        setView('recordDrafts')
      },
      undefined,
      'move',
      true,
    )
  }

  /**
   * 開いている患者の受付の PS を開く（左の列・診察画面・この患者の処方箋。17.1 の2・3・5）。同じ患者なので開き直さず、開いたときの理由のまま読む。
   * ほかの受付の画面は捨てる（「この受付」に別の受付の画面を混ぜない。HZ-101）。
   */
  const openSlipsHere = (target: { encounterId: string; prescriptionId: string | null }, back: 'patientSlips' | null) => {
    if (opened === null) return
    const patientId = opened.ref.patientId
    guard(
      () => {
        setOpenError(null)
        keepEncounterScreens(target.encounterId)
        setSlips((cur) => ({ ...target, patientId, back, n: (cur?.n ?? 0) + 1 }))
        setView('slips')
      },
      undefined,
      'move',
      true,
    )
  }

  /**
   * 開いている患者の本日の受付の画面を開く（基本情報の「本日」の札。patient-today-encounters.md 7.4）。同じ患者なので開き直さない。
   * ほかの受付の画面は捨てる（「この受付」に別の受付の画面を混ぜない。HZ-101）。
   */
  const openEncounterHere = (screen: EncounterScreen, encounter: Pick<TodayEncounter, 'encounterId' | 'acceptedAt'>) => {
    if (opened === null) return
    const patientId = opened.ref.patientId
    const target = { encounterId: encounter.encounterId, patientId }
    guard(
      () => {
        setOpenError(null)
        keepEncounterScreens(target.encounterId)
        setEncounterTime({ ...target, acceptedAt: encounter.acceptedAt })
        if (screen === 'exam') setExam(target)
        else if (screen === 'preinterview') setPreinterview(target)
        else setBilling(target)
        setView(screen)
      },
      undefined,
      'move',
      true,
    )
  }

  /**
   * 開いている患者の読み・発行（処方箋・診察・保険の窓）で、サーバーが開く理由を求めた（9.2）。選んだ理由は、開いた患者の理由としても持つ（二度聞かない）。
   * 呼んだ時点で別の患者を開いている・閉じているときは、窓を出さずに「選ばずに閉じた」とする（遅れて届いた前の患者の求め。#1207）。
   */
  const askSlipReason = (): Promise<AccessReason | null> => {
    if (opened === null || openedToken.current !== opened.token) return Promise.resolve(null)
    const { token, detail } = opened
    return askReason({
      kind: 'read',
      token,
      identity: `患者ID ${formatPatientNumber(detail.patientNumber)}  ${detail.name}  ${detail.nameKana}  ${formatBirth(detail.birthDate, detail.age)}`,
      onChosen: (reason) => setOpened((cur) => (cur !== null && cur.token === token ? { ...cur, ref: { ...cur.ref, accessReason: reason } } : cur)),
    })
  }

  /** 発行の応答が、PS を離れた後に届いた。紙の中身は出さず、紙の一覧で確かめてもらう（17.3 の2。HZ-006・007）。 */
  const noteLateIssue = (token: number, result: 'issued' | 'unknown') => {
    const left = openedToken.current !== token ? '別の患者を開いたため' : '処方箋の画面を離れたため'
    setSlipLate(
      result === 'issued'
        ? `${left}、発行の結果を画面に出しませんでした。発行は記録されています。処方箋の画面を開き直して、紙の一覧を確かめてください。`
        : `${left}、処方箋を発行できたかどうか確かめられませんでした。処方箋の画面を開き直して、紙の一覧を確かめてください。`,
    )
  }

  /**
   * 画面L1 の［照らし合わせる］（billing-link-m3-ui.md 2節）：患者の対応がある行は患者を開く口をそのまま通し、開けたら画面L2。
   * 対応のない行（形C）は、前の患者を帯2に残さないよう患者を閉じてから画面L2 を出す（4.4）。
   */
  const openReceiptMatch = (row: ReceiptVisitRow, date: string) => {
    const zp = row.zeroPatient
    if (zp === null) {
      guard(() => {
        closePatient()
        setReceiptMatch((m) => ({ row, date, n: (m?.n ?? 0) + 1 }))
        setView('receiptMatch')
      })
      return
    }
    const identity = `患者ID ${formatPatientNumber(zp.patientNumber)}  ${zp.name}  ${zp.nameKana}  ${formatBirth(zp.birthDate)}`
    guard(() => {
      void openPatient(zp.patientId, identity).then((ok) => {
        if (!ok) return
        setReceiptMatch((m) => ({ row, date, n: (m?.n ?? 0) + 1 }))
        setView('receiptMatch')
      })
    }, `${zp.name}さん`)
  }

  /** 画面L1 の［結び付いた受付の会計連携を開く］：行の患者を開き、結び付いた受付の画面B を出す。 */
  const openReceiptBilling = (row: ReceiptVisitRow) => {
    const zp = row.zeroPatient
    const encounterId = row.linkedEncounterId
    if (zp === null || encounterId === null) return
    const identity = `患者ID ${formatPatientNumber(zp.patientNumber)}  ${zp.name}  ${zp.nameKana}  ${formatBirth(zp.birthDate)}`
    guard(() => {
      void openPatient(zp.patientId, identity, { encounterId }).then((ok) => {
        if (!ok) return
        setBilling({ encounterId, patientId: zp.patientId })
        setView('billing')
      })
    }, `${zp.name}さん`)
  }

  /** 予約一覧の［患者を開いて受け付ける］（13.6）：患者を開く口をそのまま通し、開いた回の画面Cで受付の段（予約から）を開く。 */
  const openAppointmentAccept = (row: AppointmentListRow, today: string) => {
    guard(() => void openPatient(row.patientId, identityText(row), { acceptFrom: { row, today } }), row.name !== null ? `${row.name}さん` : identityText(row))
  }

  /** ［次の予約を取る］（next-visit-guide.md 14.5）：患者を開く口をそのまま通し、開いた回の画面Cで、行の受付の目安から予約を作る段を開く。 */
  const openBookNext = (row: IdentityRow & { readonly encounterId: string }, rowEncounterId?: string) => {
    const source: GuideSource = { encounterId: row.encounterId, patientId: row.patientId, patientNumber: row.patientNumber, name: row.name }
    guard(() => void openPatient(row.patientId, identityText(row), { bookFrom: source, rowEncounterId }), `${row.name}さん`)
  }

  /** ［受付一覧で見る］：受付一覧を開き、その受付の行を選ぶ。 */
  const showEncounter = (encounterId: string | null) => {
    guard(() => {
      setReceptionSelect((r) => ({ id: encounterId, n: r.n + 1 }))
      setOpenError(null)
      setSearchNotice(null)
      setView('reception')
    })
  }

  /**
   * 継続管理の一覧から作業の詳細（K2）を開く（12.2 の案C・12.5 の1）。本体の患者が開いていれば閉じる（帯2は「患者を開いていません」）。
   * 保存していない入力があれば、閉じる患者と開く作業の患者の両方を書いて確かめる（UI-3-8）。
   */
  const openCareTask = (request: OpenTaskRequest, from?: 'list' | 'metrics') => {
    cancelOpening()
    guard(
      () => {
        closePatient()
        setOpenError(null)
        if (from !== undefined) setCareTaskFrom(from)
        setCareTask((t) => ({ ...request, n: (t?.n ?? 0) + 1 }))
        setView('careTask')
      },
      `継続管理の作業（${request.name !== null ? `${request.name}さん` : '患者ID で確かめる患者'}）`,
    )
  }

  const openMetricDrill = (drill: Drill, memo: MetricsMemo) => {
    setMetricsMemo(memo)
    setMetricList((l) => ({ drill, n: (l?.n ?? 0) + 1, focusTaskId: null }))
    setView('careMetricList')
  }
  /** 集計の「閉じた後も」「要確認」「説明」から対応候補へ。抽出を動かさずに一覧だけを読む（care-metrics.md 14.2）。 */
  const openListFromMetrics = (section: ListSection, memo: MetricsMemo) => {
    setMetricsMemo(memo)
    setCareListCache(newCareListCache())
    setCareTask(null)
    setCareFromMetrics({ on: true, section })
    setCareList((l) => ({ mode: 'list', n: l.n + 1 }))
    setView('care')
  }
  const backToMetrics = () => {
    setMetricsRound((n) => n + 1)
    setView('careMetrics')
  }

  /** K2 の［本体で患者を開く］：患者を探す画面を、患者IDを入れて検索した状態で開く。職員が結果を見て選び、共通の口（openPatient）を通る（12.2）。 */
  const openCareInMain = (patientNumber: string) => {
    guard(() => {
      setOpenError(null)
      setSearchNotice(null)
      setSearchPrefill((p) => ({ number: patientNumber, n: (p?.n ?? 0) + 1 }))
      setView('search')
    })
  }

  /**
   * K2 の［照合できなかった結果を開く］（lab-results-import.md 13.5）：作業の患者を「探している患者」として一覧の上に出す。
   * K2 では本体の患者は閉じてある（openCareTask）。患者の情報は画面の中の値だけで渡す。
   */
  const openUnmatchedFromCare = (taskId: string, p: CarePatient) => {
    guard(() => {
      setOpenError(null)
      setLabSearched({ taskId, patientNumber: p.patientKey.value, name: p.name, kana: p.kana, birthDate: p.birthDate, age: p.age, gender: p.gender })
      setLabLinked(null)
      setLabMatching((m) => ({ reportId: null, n: m.n + 1 }))
      setView('labUnmatched')
    })
  }
  /** 探している患者の作業（K2）を開き直す。作業は読み直す（結び付けで「結果なし」が解けていることがある）。 */
  const backToCareTask = () => {
    setCareTask((t) => (t === null ? t : { ...t, n: t.n + 1, returned: true }))
    setView('careTask')
  }

  /**
   * 1つの報告を結び付ける画面（LM2）・報告の画面（LM3）を開く（lab-results-import.md 13.2 の1）。どの患者のものかがまだ決まっていない（別の患者の
   * ものかもしれない）報告を扱うので、開いていた患者は閉じ、帯2に別の患者を残さない。保存していない入力（保険・資格確認の入力の途中を含む）が
   * あれば、入る前に確かめる（keepsPatient を付けない）。開くたびに画面を作り直す（key）。
   */
  const openLabMatching = (next: 'labLink' | 'labReport', reportId: string) => {
    guard(() => {
      closePatient()
      setOpenError(null)
      setLabLinked(null)
      setLabMatching((m) => ({ reportId, n: m.n + 1 }))
      setView(next)
    })
  }
  /** LM2・LM3 から一覧（LM1）に戻る。探している患者は残し、一覧は読み直す。 */
  const backToUnmatched = (linked: LinkedNotice | null) => {
    setLabLinked(linked)
    setLabMatching((m) => ({ reportId: null, n: m.n + 1, returnedFrom: m.reportId }))
    setView('labUnmatched')
  }

  // 連携元の種類を読む（継続管理を使える職員だけ。読めなければ［本体で患者を開く］を出さない）。
  const canReadCare = can(PERM.careRead)
  useEffect(() => {
    if (!canReadCare || (view !== 'care' && view !== 'careTask')) return
    let live = true
    fetchConditions()
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setCareVisitConditions('unknown')
          return
        }
        setCareSourceKind(r.value.sourceKind)
        setCareRepick(r.value.repickAfterCloseDays !== null)
        setCareVisitConditions(visitConditionsState(r.value))
      })
      .catch((e: unknown) => {
        if (e instanceof UnauthorizedError) onUnauthorized()
        else if (live) setCareVisitConditions('unknown')
      })
    return () => {
      live = false
    }
  }, [canReadCare, view, onUnauthorized])

  /** 帯2の「同一人物の疑い」から開く。帯2には相手の氏名を出さないが、開く前の知らせには、印の相手の氏名を書く（UI-3-8）。 */
  const openLinked = (patientId: PatientId, patientNumber: string) => {
    const other = opened?.detail.identityLinks.find((l) => l.otherPatient?.patientId === patientId)?.otherPatient ?? null
    openFromList(patientId, `患者ID ${formatPatientNumber(patientNumber)}`, other?.name ?? null)
  }

  // F2：患者を探す画面を開き、患者IDの欄にフォーカスを置く（7.3節）。ダイアログが開いているときは働かない。
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (reviewing || e.key !== 'F2' || document.querySelector('[role="dialog"]') !== null || !can(PERM.read)) return
      e.preventDefault()
      go('search')
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  })

  /** 登録した（既に登録されていた）患者を開く。開く前に離れたら、画面は替えずに、late を移った先で知らせる（#1539）。 */
  const openRegistered = async (registered: Registered, afterUnknown: boolean, late: LateRegistration | null) => {
    const number = formatPatientNumber(registered.patientNumber)
    let left = false
    setReg(null)
    // 描き直しより先に読みの応答が届いても、終えた登録を「待っています」と知らせない
    regNow.current = null
    const ok = await openPatient(registered.patientId, `患者ID ${number}`, {
      notices: [
        <span key="r">
          登録しました。患者ID <strong className={styles.registeredNumber} data-part="registered-number">{number}</strong>
        </span>,
        ...(afterUnknown ? ['入力を直したいときは、登録された内容を見てから［氏名・生年月日・性別を訂正する］で訂正してください。'] : []),
      ],
      onLeft: () => {
        left = true
        if (late !== null) noteLateRegistration(late)
      },
    })
    if (!ok && !left) {
      setView('search')
      setSearchNotice(`登録しました（患者ID ${number}）。患者は開いていません。`)
    }
  }

  const onOpenCandidate = async (c: Candidate) => {
    await openPatient(c.patientId, identityText(c), { compare: true })
  }

  const compareRequest =
    opened !== null && opened.stage !== null
      ? (() => {
          const candidate = opened.detail
          const { reg: kept, input: body } = opened.stage
          return {
            input: body,
            onDifferent: () => {
              closePatient()
              setReg({ ...kept, checkedDifferent: [...kept.checkedDifferent, candidate.patientId] })
              setView('register')
            },
            onSame: () => {
              // 押す直前に別の患者へ替わっていたら（描き直しの前）、その患者を「同じ人」にしない
              if (openedToken.current !== opened.token) return
              // 後に押した「同じ人」を優先する。読み込み中の別の患者が後から届いても、替わらない
              cancelOpening()
              const differs =
                digitsOnly(body.postalCode) !== digitsOnly(candidate.postalCode) ||
                !sameText(body.address, candidate.address) ||
                digitsOnly(body.phone) !== digitsOnly(candidate.phone)
              setOpened((cur) => (cur === null ? cur : { ...cur, stage: null }))
              setNotices([
                `登録をやめ、既にある患者（患者ID ${formatPatientNumber(candidate.patientNumber)}）を開いています。`,
                ...(differs
                  ? [
                      `住所・電話番号を変えるときは［住所・電話番号を変更する］で直してください（入力した内容：郵便番号 ${orNone(body.postalCode)}、住所 ${orNone(body.address)}、電話番号 ${orNone(body.phone)}）。`,
                    ]
                  : []),
              ])
            },
          }
        })()
      : null
  /** 照らし合わせの段の間は、候補の患者の節K1・K2・節Iを読むだけにする（来院した人の情報を、別人の記録に入れない。#1499・HZ-005）。 */
  const recordingBlocked = comparing ? RECORDING_BLOCKED : undefined

  /** 職員の画面・申請の画面を開く（一覧・窓の［職員を開く］［申請を見る］）。書きかけがあれば確かめてから移る。 */
  const showStaff = useCallback(
    (id: string, arrival: string | null) => {
      setOpenError(null)
      setStaffSelected(id)
      setStaffOpen((o) => ({ id, n: (o?.n ?? 0) + 1, arrival }))
      setView('staffDetail')
    },
    [setView],
  )
  const holdStaff = useCallback((key: string, dirty: boolean) => {
    setStaffHolds((held) => {
      if (held.has(key) === dirty) return held
      const next = new Set(held)
      if (dirty) next.add(key)
      else next.delete(key)
      return next
    })
  }, [])
  const reportStaffValue = useCallback((value: ShownValue | null) => onStaffValueShown?.(value), [onStaffValueShown])
  const staffEnv = useMemo<StaffEnv>(
    () => ({
      myUserId: session.userId,
      hold: holdStaff,
      openStaff: (id) => guard(() => showStaff(id, null)),
      openChanges: (id) =>
        guard(() => {
          setOpenError(null)
          setStaffChange((c) => ({ id, n: c.n + 1 }))
          setView('staffChanges')
        }),
      onChanged: loadNoticeCounts,
      valueShown: reportStaffValue,
    }),
    [session.userId, holdStaff, guard, showStaff, setView, loadNoticeCounts, reportStaffValue],
  )

  /** 列の現在の項目：照らし合わせの画面（L2）は［レセコンの受付］から入る下の画面なので、その項目を現在にする（V-01。#822）。 */
  const currentNav: View = view === 'receiptMatch' ? 'receiptVisits' : view
  const navItem = (target: View, label: ReactNode, permission: string) =>
    can(permission) ? (
      <li>
        <button type="button" className={styles.navItem} aria-current={currentNav === target ? 'page' : undefined} onClick={() => go(target)}>
          {label}
        </button>
      </li>
    ) : null
  // 開いている患者の組の、受付の画面（帯2の患者の受付だけ。別の患者の受付は出さない。UI-3-7。experience-design.md 3.3）。
  // 5つは keepEncounterScreens でいつも同じ1つの受付のものだけになる（別の受付の画面は開いたときに捨てる）。
  const examHere = opened !== null && exam !== null && exam.patientId === opened.ref.patientId
  const preinterviewHere = opened !== null && preinterview !== null && preinterview.patientId === opened.ref.patientId
  const billingHere = opened !== null && billing !== null && billing.patientId === opened.ref.patientId
  const questionnaireHere = opened !== null && questionnaire !== null && questionnaire.patientId === opened.ref.patientId
  /** 栄養指導の一覧から開いた回の、本日の受付（受付を名指しして開いた画面があれば、そちらを使う）。 */
  const nutritionEncounterHere =
    opened !== null && !questionnaireHere && nutritionEncounter !== null && nutritionEncounter.token === opened.token && nutritionEncounter.patientId === opened.ref.patientId ? nutritionEncounter : null
  const questionnaireOf = questionnaireHere ? questionnaire : nutritionEncounterHere
  /** 予診（画面P）の受付。受付一覧から開いたものか、栄養指導の一覧の行の本日の受付（preinterview.md 15.2）。 */
  const preinterviewOf = preinterviewHere ? preinterview : nutritionEncounterHere
  const questionnaireLabel = questionnaireStatus === null ? '問診' : `問診（${questionnaireStatus}）`
  /** 開いている患者の回で開いた、栄養指導の依頼（別の患者・別の回のものは出さない）。 */
  const nutritionHere = opened !== null && nutritionOpen !== null && nutritionOpen.token === opened.token ? nutritionOpen : null
  /** RD1 から開いた受付を、まだ開いているか（患者を開き直した・別の受付の画面を開いたら、前の回のものは使わない）。 */
  const draftsOpenedHere = opened !== null && draftsOpened !== null && draftsOpened.token === opened.token ? draftsOpened : null
  const draftsExam = draftsOpenedHere !== null && exam !== null && draftsOpenedHere.encounterId === exam.encounterId ? draftsOpenedHere : null
  const nutritionRecordHere = opened !== null && nutritionRecord !== null && nutritionRecord.token === opened.token ? nutritionRecord : null
  const nutritionReadingHere = opened !== null && nutritionReading !== null && nutritionReading.token === opened.token ? nutritionReading : null
  const slipsHere = opened !== null && slips !== null && slips.patientId === opened.ref.patientId
  const hereEncounter = examHere ? exam : preinterviewHere ? preinterview : questionnaireHere ? questionnaire : billingHere ? billing : slipsHere ? slips : null
  const hereTime = hereEncounter !== null && encounterTime !== null && encounterTime.encounterId === hereEncounter.encounterId && encounterTime.patientId === hereEncounter.patientId ? encounterTime.acceptedAt : null
  /**
   * 職員が開いていた受付（受付一覧へ戻ったときに選ぶ行）。左の列の「この受付」と同じ受付にする：同じ患者の別の受付の画面へ移った後は、
   * 移った先の受付。受付を通らずに患者を開いたとき・患者を閉じたときは null（どの行も選ばない。#1363、HZ-015）。
   */
  const openEncounterId = hereEncounter?.encounterId ?? (opened !== null && openedRow?.token === opened.token ? openedRow.encounterId : null)
  const encounterHeading =
    hereTime === null
      ? '受付（読み込んでいます）'
      : hereTime === 'failed'
        ? '受付（時刻を読み込めませんでした）'
        : `${formatDateOf(hereTime) === formatDate(todayIso()) ? `本日 ${formatTime(hereTime)}` : formatDateTime(hereTime)} の受付`
  // 受付IDだけで開いた受付（行の時刻を持ち回れない）は、受付を読んで見出しの時刻を出す。読めた受付の患者が違えば時刻を出さない（取り違えない）。
  const hereEncounterId = hereEncounter?.encounterId ?? null
  const herePatientId = hereEncounter?.patientId ?? null
  const hereTimeKnown = hereTime !== null
  const hereReason = opened?.ref.accessReason ?? null
  useEffect(() => {
    if (hereEncounterId === null || herePatientId === null || hereTimeKnown) return
    let live = true
    const settle = (acceptedAt: string | 'failed') => {
      if (!live) return
      setEncounterTime((cur) => (cur !== null && cur.encounterId === hereEncounterId && cur.patientId === herePatientId ? cur : { encounterId: hereEncounterId, patientId: herePatientId, acceptedAt }))
    }
    fetchEncounter(hereEncounterId, hereReason).then(
      (r) => settle(r.ok && r.value.encounterId === hereEncounterId && r.value.patientId === herePatientId ? r.value.acceptedAt : 'failed'),
      () => settle('failed'),
    )
    return () => {
      live = false
    }
  }, [hereEncounterId, herePatientId, hereTimeKnown, hereReason])

  const navId = useId()
  /** 左の行き先の列の2つの区画を、現在の項目が見えるように送る（V-01・V-59。experience-design.md 3.3.1）。 */
  const navScroll = useNavScroll(`${view}/${labPending.scope}/${followUpList.scope}`, opened?.token ?? null)

  /** ［この知らせを閉じる］：押したボタンは知らせと一緒に消えるので、今出ている画面の見出しに移す（UI-7-6）。どの画面でも出る知らせなので、見出しは本体から探す。 */
  const mainRef = useRef<HTMLElement>(null)
  const focusMainHeading = (options?: FocusOptions) => {
    const target = mainRef.current?.querySelector<HTMLElement>('h1, h2') ?? mainRef.current
    if (target == null) return
    if (!target.hasAttribute('tabindex')) target.tabIndex = -1
    target.focus(options)
  }
  const closeLate = (clear: () => void) => {
    // 面は動かさない：留めた知らせは、面を下へ送った所で押す。一番上へ戻すと、知らせが頼む［この版を印刷する］が画面の外に出る
    focusMainHeading({ preventScroll: true })
    clear()
  }
  // 取消の知らせから過去の記録へ移った後。待つ間に別の所へ移っていたら奪わない。
  useEffect(() => {
    if (view !== 'history' || historyFilter.toHeading !== true) return
    if (document.activeElement === null || document.activeElement === document.body) focusMainHeading()
  }, [view, historyFilter])
  /** 刷った患者を出しているかは、描くときに見る（知らせを出した後に別の患者へ移っても、今の患者の結果と読ませない。HZ-006）。 */
  const printLateText =
    printLate === null
      ? null
      : [
          opened?.token === printLate.token ? '印刷の窓を閉じたため、記録の版の印刷の結果を画面に出しませんでした。' : '前に開いていた患者の記録の版の印刷の結果を、画面に出しませんでした。',
          '紙は出ていません。',
          printLate.result === 'recorded' ? '印刷の記録は残っています。' : '印刷の記録が残っていることがあります。',
          `紙が要るときは、${opened?.token === printLate.token ? '' : 'その患者を開いて'}過去の記録で版を開き、もう一度印刷してください。`,
        ].join('')

  /** 前の患者の氏名は出さない（今の患者の画面に、別の患者の名前を置かない。documents.md 20.13 の5）。同じ患者かは、開いた回でなく患者で見る（開き直しただけの患者を「別の患者」と書かない）。 */
  const documentLateText = ({ patientId, late }: DocumentLate): string => {
    if (late?.saveFailed === true) return LATE_SAVE_FAILED
    // 捨てた応答の紙は置かないので、写しの紙が出ていないことは言い切れる（印刷の記録があるかは言い切らない）
    const aboutPaper = late?.write === '交付の記録' ? '確かめるまで、紙を渡さないでください。' : late?.write === '写しの印刷' ? '写しの紙は出ていません。' : ''
    if (opened?.ref.patientId !== patientId)
      return `${opened === null ? '患者を閉じたため' : '別の患者を開いたため'}、前の患者の文書の操作（${late?.write ?? '作成'}）の結果を画面に出しませんでした。前の患者の「文書」を開いて確かめてください。${aboutPaper}`
    if (late === null) return '文書の作成の結果を、画面に出しませんでした。診察画面の「文書」を開いて確かめてください。'
    return `${late.documentName}の${late.versionNumber === undefined ? '' : `第${late.versionNumber}版の`}${late.write}の結果を、画面に出しませんでした。文書を開いて確かめてください。${aboutPaper}`
  }
  const documentLateTexts = [...new Set(documentLates.map(documentLateText))]
  const documentsHere = opened !== null && documentsAt !== null && documentsAt.token === opened.token ? documentsAt : null
  const documentHere = opened !== null && documentWrite !== null && documentWrite.token === opened.token ? documentWrite : null

  const denied = <Notice kind="error">この画面を使う権限がありません。必要なら管理者に頼んでください。</Notice>
  const bannerPatient =
    opened === null
      ? null
      : {
          patientNumber: opened.detail.patientNumber,
          name: opened.detail.name,
          kana: opened.detail.nameKana,
          birthDate: opened.detail.birthDate,
          age: opened.detail.age,
          sex: opened.detail.sex,
          hasSameKana: opened.detail.hasSameKana,
          linkedPatients: opened.detail.identityLinks.flatMap((l) => (l.otherPatient === null ? [] : [{ patientId: l.otherPatient.patientId, patientNumber: l.otherPatient.patientNumber }])),
        }

  const unseenNotices = noticeCounts !== null && noticeCounts !== 'failed' && noticeCounts.unacknowledged > 0
  const accountLabel = `自分のアカウント${noticeCounts === 'failed' ? '（件数を読み込めません）' : unseenNotices ? `（知らせ ${noticeCounts.unacknowledged}件）` : ''}`

  const leaveLines = leavePrompt === null ? [] : linesOf(leavePrompt)

  return (
    <PermissionProvider permissions={session.permissions}>
      <StatusLabelsProvider reads={!reviewing}>
      <LeavingContext.Provider value={leaving}>
      <UnsavedContext.Provider value={holdUnsaved}>
      <PatientsEnvContext.Provider value={env}>
        <div className={styles.frame}>
        <header className={styles.header}>
          <div className={styles.band1}>
            <p className={styles.title}>
              ZERO（試作・架空データ専用）
            </p>
            {session.environment !== null && <EnvironmentBadge environment={session.environment} />}
            <p className={styles.user}>
              <span>利用者：{session.displayName}</span>
              <span>職種：{rolesText(session.roles)}</span>
            </p>
            <div className={styles.sessionActions}>
              {/* システムの状態は、ログインの直後の画面から外したので、帯1から開く（experience-design.md 3.5。#819）。左の列の項目は選ばれていない形になる */}
              {!reviewing && (
                <button type="button" onClick={() => go('home')}>
                  システムの状態
                </button>
              )}
              {/* 自分のアカウント（SM7）。ログインの直後に自動では開かず、件数と形で気づかせる（staff-administration.md 20.2・20.9） */}
              <button type="button" className={unseenNotices ? styles.hasNotice : undefined} onClick={() => setAccountOpen(true)}>
                {accountLabel}
              </button>
              {/* ロックはログアウトの応答を待つ間も押せる（ログアウトが返ってこなくても、離席の前に画面を隠せる）。 */}
              <button type="button" onClick={lock}>
                ロック
              </button>
              <button type="button" onClick={logout} disabled={loggingOut} aria-describedby={loggingOut ? 'logout-progress' : undefined}>
                ログアウト
              </button>
              {loggingOut && (
                <span id="logout-progress" role="status">
                  ログアウトしています…
                </span>
              )}
            </div>
          </div>
          {logoutError !== null && (
            <div className={styles.headerNotice}>
              <Notice kind="error">{logoutError}</Notice>
            </div>
          )}
          <PatientBanner
            patient={bannerPatient}
            registering={view === 'register' && reg !== null}
            loading={opened === null && opening !== null}
            notice={bannerNotice}
            onOpenLinked={openLinked}
            onShowLinks={() => document.getElementById('links-title')?.scrollIntoView()}
            allergy={
              bannerPatient === null ? null : (
                <AllergyBanner
                  view={allergy.view}
                  linkedFromDetail={bannerPatient.linkedPatients}
                  changedAt={allergy.changedAt}
                  onDismissChanged={allergy.dismissChanged}
                  onReread={() => allergy.reread('retry')}
                  onOpenSection={() => {
                    cancelOpening()
                    allergy.dismissChanged()
                    const focus = () => window.setTimeout(() => document.getElementById('allergy-title')?.focus(), 0)
                    if (view === 'patient') focus()
                    else
                      guard(() => {
                        setView('patient')
                        focus()
                      })
                  }}
                />
              )
            }
          />
        </header>
        <div className={styles.body}>
          {/* 2つの組を、別々に送る区画にする。高さが足りないときは「業務」の組だけが縮む（experience-design.md 3.3.1） */}
          <nav aria-label="業務の行き先" className={styles.nav}>
            {/* 「業務」の組：患者に結び付かない一覧・画面（experience-design.md 3.3）。見出しは読み上げにだけ残す */}
            <div ref={navScroll.businessRef} role="group" aria-labelledby={`${navId}-business`} className={styles.business}>
              <h2 id={`${navId}-business`} className="visually-hidden">
                業務
              </h2>
              <ul className={styles.list}>
                {/* 見直し中は、職員と権限の見直しに要る4つだけ（使えない項目を並べて 403 を見せない。UI-6-6） */}
                {!reviewing && (<>
                {navItem('reception', '受付一覧', PERM.reception)}
                {receiptOwner === 'receipt_system' && navItem('receiptVisits', 'レセコンの受付', PERM.receiptVisits)}
                {navItem('nutritionList', '栄養指導の一覧', PERM.nutrition)}
                {/* ここから［対応待ち］の「知らせ」までは、来たことに気づくべき件数。患者を開いている間、業務の組は上の数行しか見えないので、急ぐものから前に出す（experience-design.md 3.3.1。UI-4-4・HZ-524） */}
                {/* 未確認の結果（LP。13.7）：医師にだけ。その下に字下げして「全部の未確認」と「知らせ」。各項目は LP をその範囲で開く */}
                {can(PERM.labPending) && (
                  <li>
                    <button type="button" className={styles.navItem} aria-current={view === 'labPending' && labPending.scope === 'mine' ? 'page' : undefined} onClick={() => openLabPending('mine')}>
                      {labCount === 'error' ? '未確認の結果（件数を読み込めません）' : `未確認の結果${labCount === null ? '' : `（${labCount.mine}件）`}`}
                    </button>
                    {labCount !== 'error' && (
                      <ul className={`${styles.list} ${styles.indent}`}>
                        <li>
                          <button type="button" className={styles.navItem} aria-current={view === 'labPending' && labPending.scope === 'all' ? 'page' : undefined} onClick={() => openLabPending('all')}>
                            {labCount === null ? '全部の未確認' : `全部の未確認（${labCount.all}件${labCount.reviewerInactive > 0 ? `。うち使っていない医師 ${labCount.reviewerInactive}件` : ''}）`}
                          </button>
                        </li>
                        <li>
                          <button type="button" className={styles.navItem} aria-current={view === 'labPending' && labPending.scope === 'notices' ? 'page' : undefined} onClick={() => openLabPending('notices')}>
                            {labCount === null ? '知らせ' : `知らせ（${labCount.unlinkNotices + labCount.blockedNotices}件）`}
                          </button>
                        </li>
                      </ul>
                    )}
                  </li>
                )}
                {/* 照合できなかった結果（LM1。件数つき。lab-results-import.md 13.1） */}
                {canSeeUnmatched && navItem('labUnmatched', `照合できなかった結果${navCountText(unmatchedCount)}`, PERM.labUnmatched)}
                {/* 対応待ち（LF1。lab-result-followups.md 13.2）：看護師・医事職員・医師。その下に字下げして取消の「知らせ」 */}
                {showsFollowUpList && (
                  <li>
                    <button type="button" className={styles.navItem} aria-current={view === 'labFollowUpList' && followUpList.scope !== 'notices' ? 'page' : undefined} onClick={() => openFollowUpList('role')}>
                      {followUpCount === 'error' ? '対応待ち（件数を読み込めません）' : `対応待ち${followUpCount === null ? '' : `（${followUpCount.role}件）`}`}
                    </button>
                    <ul className={`${styles.list} ${styles.indent}`}>
                      <li>
                        <button type="button" className={styles.navItem} aria-current={view === 'labFollowUpList' && followUpList.scope === 'notices' ? 'page' : undefined} onClick={() => openFollowUpList('notices')}>
                          {followUpCount === 'error' ? '知らせ（件数を読み込めません）' : `知らせ${followUpCount === null ? '' : `（${followUpCount.unlinkNotices}件）`}`}
                        </button>
                      </li>
                    </ul>
                  </li>
                )}
                {navItem('appointments', '予約一覧', can(PERM.appointments) ? PERM.appointments : PERM.nutritionAppointments)}
                {/* 検査結果の取り込み（LI1。lab-results-import.md 13.1） */}
                {navItem('labImport', '検査結果の取り込み', PERM.labImport)}
                {/* 依頼した医師の未読（NU1。nutrition-records.md 15.8）：医師にだけ */}
                {showsNutritionUnread && navItem('nutritionUnread', `栄養指導の記録・未読${nutritionUnread === null ? '' : nutritionUnread === 'error' ? '（件数を読み込めません）' : `（${nutritionUnread}件）`}`, PERM.nutritionRead)}
                {readsDrafts &&
                  navItem('recordDrafts', `記録の下書き${draftCount === null ? '' : draftCount === 'error' ? '（件数を読み込めません）' : `（${draftCount}件）`}`, can(PERM.recordWrite) ? PERM.recordWrite : PERM.nutritionWrite)}
                {navItem('unbooked', '次回の目安・予約なし', PERM.appointments)}
                {navItem('search', '患者を探す（F2）', PERM.read)}
                {navItem('register', '新しい患者を登録する', PERM.register)}
                {/* 処方の訂正の下書き（prescriptions-ui.md 14.9）：医師にだけ。0件でも件数を出す */}
                {navItem(
                  'openCorrections',
                  `処方の訂正の下書き${openCorrectionCount === null ? '' : openCorrectionCount === 'error' ? '（件数を読み込めません）' : `（${openCorrectionCount}件）`}`,
                  PERM.prescription,
                )}
                {/* 処方箋の対応待ち（17.9）：古い紙の始末と刷り待ち。前の日の受付の分も数える */}
                {navItem(
                  'slipAttention',
                  `処方箋の対応待ち${slipCount === null ? '' : slipCount === 'error' ? '（件数を読み込めません）' : `（${slipCount}件）`}`,
                  PERM.slipsView,
                )}
                {navItem(
                  'reviews',
                  `訂正の確かめ待ち${reviewCount === null ? '' : reviewCount === 'error' ? '（件数を読み込めません）' : `（${reviewCount}件）`}`,
                  PERM.reviews,
                )}
                {navItem('links', '同一人物の疑いの一覧', PERM.links)}
                {can(PERM.careExtract) && navItem('care', '継続管理（対応候補）', PERM.careRead)}
                {can(PERM.careRead) && (
                  <li>
                    <ul className={`${styles.list} ${styles.indent}`}>{navItem('careMetrics', '集計', PERM.careRead)}</ul>
                  </li>
                )}
                {navItem('billingSettings', '会計連携の設定', PERM.settingsRead)}
                {navItem('statusLabelSettings', '受付の状態の名前の設定', PERM.settingsRead)}
                {navItem('facilityProfile', '医療機関の情報の設定', PERM.settingsRead)}
                {navItem('careSettings', '継続管理の設定', PERM.settingsRead)}
                {navItem('labSources', '検査会社', PERM.settingsRead)}
                {navItem('facilityTemplates', '医療機関のテンプレート', PERM.settingsRead)}
                {/* 問診の項目の設定（画面QS。questionnaire-intake.md 17.19）：設定の画面の最後 */}
                {navItem('questionnaireItems', '問診の項目の設定', PERM.settingsRead)}
                {/* 測定の項目の設定（画面MS。preinterview.md 15.8） */}
                {navItem('measurementItems', '測定の項目の設定', PERM.settingsRead)}
                {navItem('documentSettings', '文書の設定', PERM.settingsRead)}
                {navItem('departmentSettings', '診療科の設定', PERM.settingsRead)}
                {navItem('followUpKindSettings', '検査結果への対応の設定', PERM.settingsRead)}
                </>)}
                {/* 職員の管理（SM1）と、その下に字下げした申請（件数つき。0件でも出す）・管理者権限の一覧（staff-administration.md 20.2）：設定の画面の後ろ */}
                {canSeeStaff && (
                  <li>
                    <button type="button" className={styles.navItem} aria-current={staffListViews.includes(view) ? 'page' : undefined} onClick={() => go('staffList')}>
                      職員の管理
                    </button>
                    <ul className={`${styles.list} ${styles.indent}`}>
                      {navItem('staffChanges', `申請${approvalCount === null ? '' : approvalCount === 'failed' ? '（件数を読み込めません）' : `（承認待ち ${approvalCount}件）`}`, PERM.staffRead)}
                      {navItem('privileges', '管理者権限の一覧', PERM.staffRead)}
                    </ul>
                  </li>
                )}
                {/* 安全設定の確かめ（SM6）：設定と職員の両方の中身を出すので、両方を読める人だけ */}
                {!reviewing && navItem('allRecordDrafts', '全職員の記録の下書き', PERM.allRecordDrafts)}
                {canSeeStaff && navItem('securityReview', '安全設定の確かめ', PERM.settingsRead)}
                {/* 自分のテンプレート（画面 TP。record-templates.md 14.6）：呼び出す画面のある職種（医師・看護師・管理栄養士）に。「業務」の組の最後 */}
                {!reviewing && navItem('recordTemplates', '記録のテンプレート', templatePermissionOf(session.permissions))}
              </ul>
            </div>
            {/*
              「開いている患者」の組：帯2の患者の画面だけ。患者を開いているときだけ出し、見出しに氏名と患者ID（7桁）を出す（3.3、UI-3-7 の補助）。
              別の患者の画面へ移る経路はここに作らない（UI-3-8。列の患者の組は帯2の患者だけ）。
            */}
            {opened !== null && (
              <div ref={navScroll.patientRef} role="group" aria-labelledby={`${navId}-patient`} className={styles.patientGroup}>
                <h2 id={`${navId}-patient`} className={`${styles.groupTitle} ${styles.patientGroupTitle}`}>
                  <span>開いている患者</span>
                  <span>
                    {opened.detail.name}
                    <span className={styles.patientId}>
                      （<PatientNumber value={opened.detail.patientNumber} />）
                    </span>
                  </span>
                </h2>
                <ul className={styles.list}>
                  {navItem('patient', '基本情報', PERM.read)}
                  {hereEncounter !== null && (
                    <li>
                      <span className={`${styles.groupTitle} ${styles.subGroupTitle}`}>{encounterHeading}</span>
                      <ul className={`${styles.list} ${styles.indent}`}>
                        {preinterviewHere && navItem('preinterview', '予診', PERM.preinterviewRecord)}
                        {questionnaireHere && navItem('questionnaire', questionnaireLabel, PERM.questionnaireRead)}
                        {examHere && navItem('exam', '診察', PERM.read)}
                        {billingHere && navItem('billing', '会計連携', PERM.billing)}
                        {/* 処方箋は、処方の有無によらずいつも出す（院内へ訂正した後も、古い紙の始末の入口を消さない。17.1 の3） */}
                        {showsSlips && (
                          <li>
                            <button
                              type="button"
                              className={styles.navItem}
                              aria-current={view === 'slips' ? 'page' : undefined}
                              onClick={() => {
                                cancelOpening()
                                if (view === 'slips') return
                                if (slipsHere) go('slips')
                                else openSlipsHere({ encounterId: hereEncounter.encounterId, prescriptionId: null }, null)
                              }}
                            >
                              処方箋
                            </button>
                          </li>
                        )}
                      </ul>
                    </li>
                  )}
                  {/* 栄養指導の一覧から開いた患者の、本日の受付の予診（preinterview.md 15.2）と問診（#546 のコメント 5）。受付の時刻は読まない（管理栄養士に受付の読みの権限がない） */}
                  {nutritionEncounterHere !== null && (can(PERM.preinterviewRecord) || can(PERM.questionnaireRead)) && (
                    <li>
                      <span className={`${styles.groupTitle} ${styles.subGroupTitle}`}>本日の受付</span>
                      <ul className={`${styles.list} ${styles.indent}`}>
                        {navItem('preinterview', '予診', PERM.preinterviewRecord)}
                        {navItem('questionnaire', questionnaireLabel, PERM.questionnaireRead)}
                      </ul>
                    </li>
                  )}
                  {/* 栄養指導（N。nutrition-records.md 15.1）：管理栄養士にはいつも出す。依頼の画面（NQ1）を開いている間も、この項目を今の場所とする */}
                  {can(PERM.nutrition) && (
                    <li>
                      <button
                        type="button"
                        className={styles.navItem}
                        aria-current={view === 'nutritionRecord' || view === 'nutritionRequest' ? 'page' : undefined}
                        onClick={() => {
                          cancelOpening()
                          if (view !== 'nutritionRecord') openNutritionRecord({ kind: 'nav' })
                        }}
                      >
                        栄養指導
                      </button>
                    </li>
                  )}
                  {nutritionReadingHere !== null && navItem('nutritionReading', '栄養指導の記録', PERM.nutritionRead)}
                  {navItem('history', '過去の記録', PERM.history)}
                  {/* 文書（documents.md 20.6）：前の受付の未交付もあるので、受付の組の外に置く。件数は患者の単位 */}
                  {documentCounts !== null && (
                    <li>
                      <button type="button" className={styles.navItem} aria-current={view === 'documents' || view === 'documentWrite' ? 'page' : undefined} onClick={openDocuments}>
                        {documentsNavText(countsState)}
                      </button>
                    </li>
                  )}
                  {/* この患者の処方箋（17.9a）：前の日の受付の処方箋を開く入口。今日の受付の有無によらず出す */}
                  {navItem('patientSlips', 'この患者の処方箋', PERM.slipsView)}
                  {/* 検査結果の画面（LR。13.1・13.6）：医師・看護師・管理栄養士（record.history.read）。医事職員には出さない */}
                  {can(PERM.history) && (
                    <li>
                      <button type="button" className={styles.navItem} aria-current={view === 'labResults' ? 'page' : undefined} onClick={() => openLabResults(null)}>
                        検査結果
                      </button>
                    </li>
                  )}
                  {/* 結果への対応（LF2。lab-result-followups.md 13.2）。開いた後に指示の並びと詳細を出す */}
                  {can(PERM.labFollowUps) && (
                    <li>
                      <button type="button" className={styles.navItem} aria-current={view === 'labFollowUps' ? 'page' : undefined} onClick={() => openOwnFollowUps(null)}>
                        結果への対応
                      </button>
                    </li>
                  )}
                </ul>
              </div>
            )}
          </nav>
          {/* 作業の型（診察画面）と一覧の型（受付一覧。#819、予約一覧。#823）、患者の画面（探す・登録・基本情報・訂正の確かめ待ち・同一人物の疑い。#820）、会計連携（受付ごと・レセコンの受付・設定。#822）、検査結果・結果への対応・過去の記録（#1415）は、本体の高さいっぱいに画面を置き、画面の中の区画ごとにスクロールする */}
          <main ref={mainRef} className={view === 'exam' || view === 'preinterview' || view === 'patient' || view === 'search' || view === 'register' || view === 'reviews' || view === 'links' || view === 'questionnaire' || view === 'reception' || view === 'appointments' || view === 'labPending' || view === 'labResults' || view === 'labFollowUps' || view === 'labFollowUpList' || view === 'unbooked' || view === 'nutritionList' || view === 'nutritionRequest' || view === 'nutritionRecord' || view === 'nutritionUnread' || view === 'recordDrafts' || view === 'allRecordDrafts' || view === 'nutritionReading' || view === 'documentWrite' || view === 'documents' || view === 'recordTemplates' || view === 'facilityTemplates' || view === 'slips' || view === 'slipAttention' || view === 'openCorrections' || view === 'patientSlips' || view === 'history' || view === 'labImport' || view === 'labSources' || view === 'questionnaireItems' || view === 'measurementItems' || view === 'documentSettings' || view === 'departmentSettings' || view === 'followUpKindSettings' || staffListViews.includes(view) || view === 'staffChanges' || view === 'privileges' || view === 'securityReview' || view === 'care' || view === 'careTask' || view === 'careMetrics' || view === 'careMetricList' || view === 'billing' || view === 'receiptVisits' || view === 'receiptMatch' || view === 'billingSettings' || view === 'statusLabelSettings' || view === 'careSettings' || view === 'facilityProfile' || labMatchingViews.includes(view) ? styles.mainWork : styles.main}>
            {opening !== null && <p role="status">{opening}</p>}
            {openError !== null && <Notice kind="error">{openError}</Notice>}
            {slipLate !== null && (
              <Notice kind="warning">
                {slipLate} <Button onClick={() => closeLate(() => setSlipLate(null))}>この知らせを閉じる</Button>
              </Notice>
            )}
            {/* 過去の記録では、押したボタンが記録と版の一覧の下（区画を送った先）にある。知らせは送る区画の外（見出しの行の上）に出るので、送った所からも見える（UI-4-7）。
                出入りで区画が動いた分は、画面の側（records/steadyPane.ts）が送りで補う。書いている欄からフォーカスは奪わない */}
            {(printLateText !== null || lateRegistrations.length > 0) && (
              <div className={view === 'history' ? styles.lateNotice : undefined}>
                {printLateText !== null && (
                  <Notice kind="warning">
                    {printLateText} <Button onClick={() => closeLate(() => setPrintLate(null))}>この知らせを閉じる</Button>
                  </Notice>
                )}
                {/* 離れた後の、登録の結果（#1539）。同じ登録の知らせは、待っている知らせと同じ場所で替わる */}
                {lateRegistrations.map((late) => (
                  <Notice key={late.requestId} kind={lateRegistrationKind(late)} live>
                    {lateRegistrationText(late, opened?.ref.patientId ?? null, view === 'search')}{' '}
                    {late.result.kind !== 'waiting' && (
                      <Button onClick={() => closeLate(() => setLateRegistrations((all) => all.filter((l) => l.requestId !== late.requestId)))}>この知らせを閉じる</Button>
                    )}
                  </Notice>
                ))}
              </div>
            )}
            {documentLateTexts.map((text) => (
              <Notice key={text} kind="warning">
                {text} <Button onClick={() => closeLate(() => setDocumentLates((all) => all.filter((l) => documentLateText(l) !== text)))}>この知らせを閉じる</Button>
              </Notice>
            ))}
            {lostNotice && <Notice kind="warning">{lostOnLockText}</Notice>}
            {(['exam', 'nutrition'] as const).map((which) => {
              const gone = mergeLost.filter((l) => l.which === which)
              if (gone.length === 0) return null
              return (
                <Notice key={which} kind="warning">
                  {mergeLostText(which)} <Button onClick={() => closeLate(() => onMergeLostSeen?.(gone))}>この知らせを閉じる</Button>
                </Notice>
              )
            })}
            {registerLost !== 'none' && !registerLostSeen && (
              <Notice kind="warning">
                {registerLostText[registerLost]} <Button onClick={() => closeLate(() => setRegisterLostSeen(true))}>この知らせを閉じる</Button>
              </Notice>
            )}
            {documentLost && !documentLostSeen && (
              <Notice kind="warning">
                {DOCUMENT_LOST} <Button onClick={() => closeLate(() => setDocumentLostSeen(true))}>この知らせを閉じる</Button>
              </Notice>
            )}
            {staffValueLost !== null && !staffValueSeen && (
              <div ref={staffValueNotice} tabIndex={-1}>
                <Notice kind="warning">
                  {valueLostText(staffValueLost)} <Button onClick={() => closeLate(() => setStaffValueSeen(true))}>この知らせを閉じる</Button>
                </Notice>
              </div>
            )}
            {view === 'home' && <SystemStatusPanel onUnauthorized={onUnauthorized} />}
            {view === 'reception' &&
              (can(PERM.reception) ? (
                <ReceptionListScreen
                  key={receptionSelect.n}
                  initialSelect={receptionSelect.id ?? openEncounterId}
                  onOpenPatient={(row) => openFromList(row.patientId, identityText(row), row.name, row.encounterId)}
                  onSearch={() => go('search')}
                  onOpenExam={openExam}
                  onOpenPreinterview={openPreinterview}
                  onOpenBilling={openBilling}
                  onOpenQuestionnaire={openQuestionnaire}
                  onBookNext={(row) => openBookNext(row, row.encounterId)}
                  onReread={loadOpenCorrections}
                  slips={showsSlips ? { count: slipCount, onReread: loadSlipCount, onOpenAttention: () => go('slipAttention'), onOpen: openSlips } : null}
                />
              ) : (
                denied
              ))}
            {view === 'slipAttention' && (showsSlips ? <SlipAttentionScreen onOpen={openAttentionSlips} onLoaded={loadSlipCount} /> : denied)}
            {view === 'openCorrections' && (showsOpenCorrections ? <OpenCorrectionsScreen today={todayIso()} onOpen={openCorrectionDraft} onCount={applyOpenCorrectionCount} /> : denied)}
            {view === 'patientSlips' &&
              opened !== null &&
              (showsSlips ? (
                <PatientSlipsScreen
                  key={`${opened.ref.patientId}:${opened.token}`}
                  patient={opened.detail}
                  accessReason={opened.ref.accessReason as AccessReason | null}
                  askReason={askSlipReason}
                  today={todayIso()}
                  onOpen={(target: OpenSlips) => openSlipsHere({ encounterId: target.encounterId, prescriptionId: target.prescriptionId }, 'patientSlips')}
                />
              ) : (
                denied
              ))}
            {view === 'slips' &&
              slips !== null &&
              opened !== null &&
              opened.ref.patientId === slips.patientId &&
              (showsSlips ? (
                <SlipsScreen
                  key={`${slips.encounterId}:${opened.token}:${slips.n}`}
                  patient={opened.detail}
                  encounterId={slips.encounterId}
                  accessReason={opened.ref.accessReason as AccessReason | null}
                  initialPrescriptionId={slips.prescriptionId}
                  myName={session.displayName}
                  canPrint={can(PERM.slipsPrint)}
                  canWaive={can(PERM.slipsWaive)}
                  canInsurance={can(PERM.createEncounter) && can(PERM.insuranceView)}
                  back={slips.back === null ? null : { label: slips.back === 'slipAttention' ? '処方箋の対応待ちに戻る' : 'この患者の処方箋に戻る', run: () => go(slips.back ?? 'reception') }}
                  onReception={can(PERM.reception) ? () => go('reception') : null}
                  askReason={askSlipReason}
                  onLateIssue={(result) => noteLateIssue(opened.token, result)}
                  onChanged={loadSlipCount}
                  documents={documentsUse}
                />
              ) : (
                denied
              ))}
            {view === 'unbooked' &&
              (can(PERM.appointments) ? <UnbookedListScreen onOpenPatient={openRow} onBookNext={openBookNext} /> : denied)}
            {view === 'nutritionList' && (can(PERM.nutrition) ? <NutritionWorklistScreen onOpenRequest={openNutritionRequest} onOpenPatient={openNutritionPatient} /> : denied)}
            {view === 'nutritionRequest' &&
              opened !== null &&
              nutritionHere !== null &&
              (can(PERM.nutrition) ? (
                <NutritionRequestScreen
                  key={`${opened.token}:${nutritionHere.n}`}
                  patient={opened.detail}
                  nutritionRequestId={nutritionHere.nutritionRequestId}
                  accessReason={opened.ref.accessReason}
                  myName={session.displayName}
                  onBack={() => go('nutritionList')}
                  onOpenRecord={() => openNutritionRecord({ kind: 'request', nutritionRequestId: nutritionHere.nutritionRequestId })}
                />
              ) : (
                denied
              ))}
            {view === 'nutritionRecord' &&
              opened !== null &&
              nutritionRecordHere !== null &&
              (can(PERM.nutrition) ? (
                <NutritionRecordScreen
                  key={`${opened.token}:${nutritionRecordHere.n}`}
                  patient={opened.detail}
                  entry={nutritionRecordHere.entry}
                  accessReason={opened.ref.accessReason}
                  myName={session.displayName}
                  onBack={() => go('nutritionList')}
                  back={draftsOpenedHere !== null && draftsOpenedHere.here ? { label: BACK_TO_DRAFTS, run: () => backToDrafts(draftsOpenedHere.row) } : null}
                  onDraftsChanged={loadDraftCount}
                  onOpenLabResults={() => openLabResults(null)}
                  onOpenHistory={openNutritionHistory}
                  registerFlush={registerNutritionFlush}
                  mergeWatch={mergeWatch.nutrition}
                  onDirtyChange={setNutritionDirty}
                />
              ) : (
                denied
              ))}
            {view === 'documentWrite' &&
              opened !== null &&
              documentHere !== null &&
              (can(PERM.documentWrite) ? (
                <DocumentWriteScreen
                  key={`${opened.token}:${documentHere.n}`}
                  patient={opened.detail}
                  documentId={documentHere.documentId}
                  target={{ patientId: opened.ref.patientId, encounterId: documentHere.encounterId }}
                  accessReason={opened.ref.accessReason}
                  env={{
                    askReason: askSlipReason,
                    onUnauthorized,
                    onForbidden: env.onForbidden,
                    onLate: (late) => noteDocumentLate(opened.ref.patientId, late),
                    onDone: (notice, title) => showDocuments(documentHere.token, { encounterId: documentHere.encounterId, documentId: documentHere.documentId, title }, notice),
                  }}
                  back={
                    documentHere.from === 'exam'
                      ? { label: '診察に戻る', run: () => guard(() => backToExamDocuments(documentHere.token, documentHere.encounterId, null), undefined, 'move', true) }
                      : { label: '文書の一覧に戻る', run: () => guard(() => showDocuments(documentHere.token, null, null), undefined, 'move', true) }
                  }
                  onOpenResult={openLabResults}
                  onReopenPatient={() => reopenDocumentPatient(documentHere.encounterId, documentHere.from)}
                  registerFlush={registerDocumentFlush}
                  lockGuard={documentLock}
                  onDirtyChange={setDocumentDirty}
                />
              ) : (
                denied
              ))}
            {view === 'documents' &&
              opened !== null &&
              documentsHere !== null &&
              (documentCounts !== null ? (
                <DocumentsScreen
                  key={`${opened.token}:${documentsHere.n}`}
                  patient={opened.detail}
                  accessReason={opened.ref.accessReason}
                  counts={documentCounts}
                  env={{
                    askReason: askSlipReason,
                    onUnauthorized,
                    onForbidden: env.onForbidden,
                    onLate: (late) => noteDocumentLate(opened.ref.patientId, late),
                    onWrite: (documentId, encounterId) => openDocument(documentsHere.token, encounterId, documentId, 'documents'),
                  }}
                  start={documentsHere.start === null ? null : { documentId: documentsHere.start.documentId, title: documentsHere.start.title, target: { patientId: opened.ref.patientId, encounterId: documentsHere.start.encounterId } }}
                  startNotice={documentsHere.notice}
                  onBackToExam={
                    documentsHere.start !== null && exam !== null && exam.patientId === opened.ref.patientId && exam.encounterId === documentsHere.start.encounterId
                      ? () => backToExamDocuments(documentsHere.token, documentsHere.start!.encounterId, null)
                      : null
                  }
                  onOpenResult={openLabResults}
                  onReopenPatient={() => reopenDocumentPatient('', 'documents')}
                />
              ) : (
                denied
              ))}
            {view === 'nutritionUnread' && (showsNutritionUnread ? <NutritionUnreadScreen key={nutritionUnreadVisit} onOpen={openUnreadNutrition} onLoaded={loadNutritionUnread} /> : denied)}
            {view === 'recordDrafts' && (readsDrafts ? <MyDraftsScreen key={draftsVisit.n} permissions={session.permissions} start={draftsVisit.start} onOpen={openDraftRow} onCount={applyDraftCount} /> : denied)}
            {view === 'allRecordDrafts' && (can(PERM.allRecordDrafts) ? <AllDraftsScreen key={draftsVisit.n} canWriteOwn={showsDrafts} /> : denied)}
            {view === 'nutritionReading' &&
              opened !== null &&
              nutritionReadingHere !== null &&
              (can(PERM.nutritionRead) ? (
                <NutritionReadScreen
                  key={`${opened.token}:${nutritionReadingHere.n}`}
                  patient={opened.detail}
                  recordId={nutritionReadingHere.recordId}
                  accessReason={opened.ref.accessReason}
                  onBack={() => go('nutritionUnread')}
                  onChanged={loadNutritionUnread}
                />
              ) : (
                denied
              ))}
            {view === 'receiptVisits' &&
              (can(PERM.receiptVisits) ? (
                <ReceiptVisitsScreen
                  key={receiptList.n}
                  initialDate={receiptList.date}
                  initialSelect={receiptList.select}
                  onMatch={openReceiptMatch}
                  onOpenBilling={openReceiptBilling}
                />
              ) : (
                denied
              ))}
            {view === 'receiptMatch' &&
              receiptMatch !== null &&
              (can(PERM.receiptVisits) ? (
                <ReceiptMatchScreen
                  key={`${receiptMatch.n}:${receiptMatch.row.externalVisitRef}:${opened?.ref.patientId ?? 'none'}:${opened?.token ?? 0}`}
                  row={receiptMatch.row}
                  date={receiptMatch.date}
                  today={todayIso()}
                  patient={opened?.detail ?? null}
                  canCreate={can(PERM.createEncounter)}
                  onBack={() => {
                    setReceiptList((l) => ({ date: receiptMatch.date, select: receiptMatch.row.externalVisitRef, n: l.n + 1 }))
                    setView('receiptVisits')
                  }}
                  onOpenBilling={(encounterId) => {
                    if (opened === null) return
                    keepEncounterScreens(encounterId)
                    setBilling({ encounterId, patientId: opened.ref.patientId })
                    setView('billing')
                  }}
                  onSearchPatient={() => go('search')}
                  onOpenPatientScreen={() => setView('patient')}
                />
              ) : (
                denied
              ))}
            {view === 'billingSettings' && (can(PERM.settingsRead) ? <BillingSettingsScreen canUpdate={can(PERM.settingsUpdate)} canMap={can(PERM.billingMappingManage)} onDirtyChange={setSettingFormDirty} /> : denied)}
            {view === 'statusLabelSettings' && (can(PERM.settingsRead) ? <StatusLabelSettingsScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setSettingFormDirty} /> : denied)}
            {view === 'facilityProfile' && (can(PERM.settingsRead) ? <FacilityProfileScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setSettingFormDirty} /> : denied)}
            {view === 'careSettings' && (can(PERM.settingsRead) ? <CareSettingsScreen canUpdate={can(PERM.settingsUpdate)} /> : denied)}
            {view === 'appointments' &&
              (can(PERM.appointments) || can(PERM.nutritionAppointments) ? (
                <AppointmentListScreen
                  onOpenPatient={(row) => openFromList(row.patientId, identityText(row), row.name)}
                  onAccept={openAppointmentAccept}
                  onShowEncounter={showEncounter}
                />
              ) : (
                denied
              ))}
            {view === 'search' &&
              (can(PERM.read) ? (
                <SearchScreen
                  key={searchPrefill === null ? 'search' : `prefill-${searchPrefill.n}`}
                  onOpen={openRow}
                  onSearchStart={cancelOpening}
                  focusKey={searchFocus}
                  notice={searchNotice}
                  initialPatientNumber={searchPrefill?.number ?? null}
                />
              ) : (
                denied
              ))}
            {view === 'care' &&
              (can(PERM.careRead) && can(PERM.careExtract) ? (
                <CareListScreen
                  key={careList.n}
                  cache={careListCache}
                  onCache={setCareListCache}
                  mode={careList.mode}
                  focusTaskId={careTask?.taskId ?? null}
                  canManageEnrollment={can(PERM.careEnrollment)}
                  onOpenTask={(request) => openCareTask(request, 'list')}
                  onSearch={() => go('search')}
                  focusSection={careFromMetrics.section}
                  onBackToMetrics={careFromMetrics.on ? backToMetrics : null}
                />
              ) : (
                denied
              ))}
            {view === 'careMetrics' &&
              (can(PERM.careRead) ? <MetricsScreen key={metricsRound} memo={metricsMemo} onDrill={openMetricDrill} onOpenList={openListFromMetrics} /> : denied)}
            {view === 'careMetricList' &&
              metricList !== null &&
              (can(PERM.careRead) ? (
                <MetricListScreen
                  key={metricList.n}
                  drill={metricList.drill}
                  focusTaskId={metricList.focusTaskId}
                  onOpenTask={(request) => openCareTask(request, 'metrics')}
                  onBack={backToMetrics}
                />
              ) : (
                denied
              ))}
            {view === 'careTask' &&
              careTask !== null &&
              opened === null &&
              (can(PERM.careRead) ? (
                <CareTaskScreen
                  key={careTask.n}
                  taskId={careTask.taskId}
                  kind={careTask.kind}
                  switched={careTask.switched === true}
                  returned={careTask.returned === true}
                  repickAfterClose={careRepick}
                  canReadLabResults={can(PERM.history)}
                  canReadLabOrders={can(PERM.specimenCollectView)}
                  visitConditions={careVisitConditions}
                  canViewAppointments={can(PERM.appointments)}
                  booksNutritionOnly={can(PERM.bookNutrition) && !can(PERM.createEncounter)}
                  onOpenTask={openCareTask}
                  expectedKey={careTask.expectedKey}
                  sameKana={careTask.sameKana}
                  previousKey={lastCareKey}
                  sourceKind={careSourceKind}
                  canHandle={can(PERM.careHandle)}
                  canManageEnrollment={can(PERM.careEnrollment)}
                  onBack={() =>
                    guard(() => {
                      if (careTaskFrom === 'metrics' && metricList !== null) {
                        // 集計から開いた一覧へ戻り、同じ数で読み直して、開いた行にフォーカスを置く（care-metrics.md 14.6）。
                        setMetricList({ ...metricList, n: metricList.n + 1, focusTaskId: careTask.taskId })
                        setView('careMetricList')
                        return
                      }
                      // 戻った後の K1 では、欄へ寄せ直さず、開いた行にフォーカスを置く。
                      setCareFromMetrics((f) => ({ ...f, section: null }))
                      setCareList((l) => ({ mode: 'list', n: l.n + 1 }))
                      setView('care')
                    })
                  }
                  onContactInput={setCareContact}
                  onOpenInMain={can(PERM.read) ? openCareInMain : null}
                  onOpenUnmatched={canSeeUnmatched ? (p) => openUnmatchedFromCare(careTask.taskId, p) : null}
                  onPatientShown={setLastCareKey}
                />
              ) : (
                denied
              ))}
            {view === 'register' &&
              (!can(PERM.register) ? (
                denied
              ) : reg !== null ? (
                <RegisterScreen
                  state={reg}
                  setState={(update) => setReg((s) => (s === null ? s : typeof update === 'function' ? update(s) : update))}
                  onRegistered={(r, u, sent) => void openRegistered(r, u, { ...sent, result: { kind: 'registered', patient: r } })}
                  onOpenReused={(r) => void openRegistered(r, true, leftRegistration(reg))}
                  onAnswer={onRegistrationAnswer}
                  onOpenCandidate={(c) => void onOpenCandidate(c)}
                  onStopOpening={closePatient}
                />
              ) : null)}
            {view === 'patient' && opened !== null && (
              <PatientScreen
                key={`${opened.ref.patientId}:${opened.token}`}
                acceptFrom={acceptFrom !== null && acceptFrom.token === opened.token ? { row: acceptFrom.row, today: acceptFrom.today } : null}
                guideSource={bookFrom !== null && bookFrom.token === opened.token ? bookFrom.source : null}
                onGuideSourceClosed={() => setBookFrom(null)}
                onShowEncounter={showEncounter}
                onOpenEncounter={openEncounterHere}
                accessReason={opened.ref.accessReason as AccessReason | null}
                askReason={askSlipReason}
                onSearch={() => go('search')}
                onOpenHistory={can(PERM.history) ? () => go('history') : undefined}
                detail={opened.detail}
                reload={reload}
                myStaffId={session.staffId}
                notices={notices}
                compare={compareRequest}
                onOpenOther={openFromList}
                onDirtyChange={setPatientDirty}
                onReviewRecorded={loadCount}
                insuranceNotice={
                  <InsuranceNotice
                    view={insurance.view}
                    blocked={recordingBlocked !== undefined}
                    onMove={() => setInsuranceFocus({ patientId: opened.ref.patientId, versionId: null, n: Date.now() })}
                  />
                }
                insurance={
                  <InsuranceSection
                    who={{
                      patientId: opened.ref.patientId,
                      name: opened.detail.name,
                      nameKana: opened.detail.nameKana,
                      patientNumber: opened.detail.patientNumber,
                      birthDate: opened.detail.birthDate,
                      age: opened.detail.age,
                      sex: opened.detail.sex,
                    }}
                    view={insurance.view}
                    canWrite={can(PERM.insuranceRecord)}
                    blockedReason={recordingBlocked}
                    myName={session.displayName}
                    onReread={insurance.reread}
                    onRetry={insurance.retry}
                    stage={openedStage}
                    onStageChange={(stage) => setInsuranceStage({ token: opened.token, stage })}
                    onDirtyChange={setInsuranceDialogDirty}
                    onReviewRecorded={loadCount}
                    onUnauthorized={onUnauthorized}
                    focus={insuranceFocus !== null && insuranceFocus.patientId === opened.ref.patientId ? insuranceFocus : null}
                    onFocusDone={clearInsuranceFocus}
                  />
                }
                backgroundFormOpen={allergyEditing || medicalEditing}
                background={
                  <>
                    <AllergySection
                      who={backgroundWho(opened)}
                      view={allergy.view}
                      onEditingChange={setAllergyEditing}
                      onInputChange={setAllergyInput}
                      blockedReason={recordingBlocked}
                      onWritten={() => allergy.reread('R3')}
                      onReread={() => allergy.reread('retry')}
                      onUnauthorized={onUnauthorized}
                    />
                    <MedicalSectionView
                      who={backgroundWho(opened)}
                      view={medical.view}
                      onEditingChange={setMedicalEditing}
                      onInputChange={setMedicalInput}
                      blockedReason={recordingBlocked}
                      hidden={!can(PERM.allergy)}
                      onWritten={() => medical.reread('R3')}
                      onReread={() => medical.reread('retry')}
                      onUnauthorized={onUnauthorized}
                    />
                  </>
                }
              />
            )}
            {view === 'exam' && exam !== null && opened !== null && opened.ref.patientId === exam.patientId && (
              <ExamScreen
                key={`${exam.encounterId}:${opened.token}:${examReopen.at === `${exam.encounterId}:${opened.token}` ? examReopen.n : 0}`}
                encounterId={exam.encounterId}
                patient={opened.detail}
                onBack={() => (draftsExam !== null && draftsExam.here ? backToDrafts(draftsExam.row) : go('reception'))}
                backLabel={draftsExam !== null && draftsExam.here ? BACK_TO_DRAFTS : undefined}
                draftMemory={examMemory}
                openedFromDrafts={draftsExam !== null && draftsExam.serviceDate !== todayIso()}
                onDraftsChanged={loadDraftCount}
                onReopen={(notice) => {
                  const at = `${exam.encounterId}:${opened.token}`
                  setExamReopen((r) => ({ n: r.n + 1, at, notice }))
                }}
                reopenNotice={examReopen.at === `${exam.encounterId}:${opened.token}` ? examReopen.notice : null}
                onDirtyChange={setExamDirty}
                onAddendaChange={examAddendaChanged}
                onOpenLabReport={can(PERM.history) ? (reportId) => openLabResults(reportId) : undefined}
                registerFlush={registerExamFlush}
                mergeWatch={mergeWatch.exam}
                canPrescribe={can(PERM.prescription)}
                askReason={askSlipReason}
                onCorrectionsChanged={loadOpenCorrections}
                openCorrectionOf={examRxFocus !== null && examRxFocus.token === opened.token ? examRxFocus.prescriptionId : null}
                onCorrectionOpened={clearExamRxFocus}
                onOpenSlips={showsSlips ? (prescriptionId) => openSlipsHere({ encounterId: exam.encounterId, prescriptionId }, null) : undefined}
                canReadPreinterview={can(PERM.preinterviewRead)}
                labResults={can(PERM.history) ? { canConfirm: can(PERM.labConfirm), onPendingChanged: loadLabCount, followUps: followUpUse } : undefined}
                allergyText={allergyLine(allergy.view)}
                allergyLook={allergyLook(allergy.view)}
                onRereadAllergy={() => rereadAllergy('R2')}
                accessReason={opened.ref.accessReason}
                documents={
                  can(PERM.documentWrite) && documentCounts !== null
                    ? {
                        counts: documentCounts,
                        back: documentsBack !== null && documentsBack.token === opened.token && documentsBack.encounterId === exam.encounterId ? { notice: documentsBack.notice } : null,
                        onArrived: clearDocumentsBack,
                        onOpen: (documentId) => openDocument(opened.token, exam.encounterId, documentId),
                        onLate: (late) => noteDocumentLate(opened.ref.patientId, late),
                        onUnauthorized,
                        onForbidden: env.onForbidden,
                      }
                    : undefined
                }
                questionnaire={
                  can(PERM.questionnaireRead)
                    ? {
                        onOpen: () => {
                          const { encounterId, patientId } = exam
                          guard(() => {
                            setQuestionnaire({ encounterId, patientId })
                            setView('questionnaire')
                          }, undefined, 'move', true)
                        },
                        onStatus: setQuestionnaireStatus,
                      }
                    : undefined
                }
                backgroundInput={medicalInput}
                background={
                  <MedicalSectionView
                    who={backgroundWho(opened)}
                    view={medical.view}
                    hidden={!can(PERM.allergy)}
                    onInputChange={setMedicalInput}
                    onWritten={() => medical.reread('R3')}
                    onReread={() => medical.reread('retry')}
                    onUnauthorized={onUnauthorized}
                    collapsible
                  />
                }
              />
            )}
            {view === 'preinterview' &&
              preinterviewOf !== null &&
              opened !== null &&
              opened.ref.patientId === preinterviewOf.patientId &&
              (can(PERM.preinterviewRecord) ? (
                <PreinterviewScreen
                  key={`${preinterviewOf.encounterId}:${opened.token}`}
                  encounterId={preinterviewOf.encounterId}
                  patient={opened.detail}
                  accessReason={opened.ref.accessReason}
                  myStaffId={session.staffId}
                  askReason={askSlipReason}
                  // 段L5（本日の検査）は specimen.collect.view（医師・看護師）のときだけ。管理栄養士には出さない（読むと 403 のため）
                  showsLab={can(PERM.specimenCollectView)}
                  showsDiseases={can(PERM.diseaseRead)}
                  templateDestination={can(PERM.preinterviewInterview) ? `入れる先：${hereTime === null || hereTime === 'failed' ? 'この受付' : encounterHeading}の予診の聞き取り` : null}
                  // 受付一覧の権限がない管理栄養士は、開いてきた栄養指導の一覧へ（preinterview.md 15.2）
                  back={{ label: can(PERM.reception) ? '受付一覧に戻る' : '栄養指導の一覧に戻る', onPress: () => go(can(PERM.reception) ? 'reception' : 'nutritionList') }}
                  onDirtyChange={setPreinterviewDirty}
                  onUnclearChange={setPreinterviewUnclear}
                />
              ) : (
                denied
              ))}
            {view === 'questionnaire' &&
              questionnaireOf !== null &&
              opened !== null &&
              (can(PERM.questionnaireRead) ? (
                <QuestionnaireScreen
                  key={`${questionnaireOf.encounterId}:${opened.token}`}
                  encounterId={questionnaireOf.encounterId}
                  patient={opened.detail}
                  accessReason={opened.ref.accessReason}
                  canWrite={can(PERM.questionnaireWrite)}
                  fromNutrition={!questionnaireHere}
                  me={{ staffId: session.staffId, displayName: session.displayName }}
                  onBack={() => go(questionnaireHere ? 'reception' : 'nutritionList')}
                  onDirtyChange={reportQuestionnaireDirty}
                  onStatus={setQuestionnaireStatus}
                />
              ) : (
                denied
              ))}
            {view === 'billing' &&
              billing !== null &&
              opened !== null &&
              opened.ref.patientId === billing.patientId &&
              (can(PERM.billing) ? (
                <BillingScreen
                  key={`${billing.encounterId}:${opened.token}`}
                  encounterId={billing.encounterId}
                  patient={opened.detail}
                  accessReason={opened.ref.accessReason}
                  documents={documentsUse}
                  onBack={() => go('reception')}
                  onOpenEncounter={(encounterId) => {
                    // 会計連携の中で別の受付に移ったら、前の受付の診察・予診の画面を「この受付」に残さない
                    keepEncounterScreens(encounterId)
                    setBilling({ encounterId, patientId: opened.ref.patientId })
                  }}
                />
              ) : (
                denied
              ))}
            {view === 'history' &&
              opened !== null &&
              (can(PERM.history) ? (
                <HistoryScreen
                  key={`${opened.ref.patientId}:${opened.token}:${historyFilter.n}`}
                  patient={opened.detail}
                  accessReason={opened.ref.accessReason}
                  initialFilter={historyFilter.filter}
                  myStaffId={session.staffId}
                  askReason={askSlipReason}
                  nutrition={{
                    onRead: showsNutritionUnread ? readNutritionRecord : undefined,
                    onWrite: can(PERM.nutrition) ? { myName: session.displayName, open: (row) => openNutritionRecord({ kind: 'record', ...row }) } : undefined,
                  }}
                  canWriteAddendum={can(PERM.recordWrite)}
                  onDirtyChange={setHistoryDirty}
                  onAddendaChange={historyAddendaChanged}
                  onOpenLabReport={(reportId) => openLabResults(reportId)}
                  onLatePrint={can(PERM.recordPrint) ? (result) => setPrintLate({ token: opened.token, result }) : undefined}
                />
              ) : (
                denied
              ))}
            {view === 'labPending' &&
              (can(PERM.labPending) ? (
                <LabPendingScreen key={labPending.n} initialScope={labPending.scope} onOpenReport={openLabReport} onOpenHistory={can(PERM.history) ? openNoticeHistory : undefined} onChanged={loadLabCount} />
              ) : (
                denied
              ))}
            {view === 'labResults' &&
              opened !== null &&
              (can(PERM.history) ? (
                <LabResultsScreen
                  key={`${opened.ref.patientId}:${opened.token}:${labResultsOpen?.n ?? 0}`}
                  patient={opened.detail}
                  // 患者を開いたときの開く理由を 7.1・7.2 の読みに付ける（理由を求める設定で、LP・過去の記録から開いた予約のない患者を読むため）
                  accessReason={opened.ref.accessReason}
                  canConfirm={can(PERM.labConfirm)}
                  // 開く報告は、その報告を開いた患者が開いている患者と同じときだけ渡す（別の患者の報告 ID を当てない。LS-4）
                  initialReportId={labResultsOpen !== null && labResultsOpen.patientId === opened.ref.patientId ? (labResultsOpen.reportId ?? undefined) : undefined}
                  onReviewed={loadLabCount}
                  onCheckLink={can(PERM.labImport) ? (reportId) => openLabMatching('labReport', reportId) : undefined}
                  followUps={followUpUse}
                />
              ) : (
                denied
              ))}
            {view === 'labImport' &&
              (can(PERM.labImport) ? (
                <LabImportScreen onOpenUnmatched={() => go('labUnmatched')} onOpenReport={(reportId) => openLabMatching('labReport', reportId)} onChanged={loadUnmatchedCount} />
              ) : (
                denied
              ))}
            {view === 'labUnmatched' &&
              (canSeeUnmatched ? (
                <LabUnmatchedScreen
                  key={labMatching.n}
                  searched={labSearched}
                  onBackToTask={backToCareTask}
                  linked={labLinked}
                  returnedFrom={labMatching.returnedFrom ?? null}
                  onLink={(reportId) => openLabMatching('labLink', reportId)}
                  onOpenReport={(reportId) => openLabMatching('labReport', reportId)}
                  onOpenImport={can(PERM.labImport) ? () => go('labImport') : null}
                  onChanged={loadUnmatchedCount}
                />
              ) : (
                denied
              ))}
            {view === 'labLink' &&
              labMatching.reportId !== null &&
              (can(PERM.labImport) ? (
                <LabLinkScreen
                  key={labMatching.n}
                  reportId={labMatching.reportId}
                  onBack={() => backToUnmatched(null)}
                  onOpenReport={(reportId) => openLabMatching('labReport', reportId)}
                  onLinked={backToUnmatched}
                  onChanged={loadUnmatchedCount}
                />
              ) : (
                denied
              ))}
            {view === 'labReport' &&
              labMatching.reportId !== null &&
              (canSeeUnmatched ? (
                <LabReportScreen
                  key={labMatching.n}
                  reportId={labMatching.reportId}
                  canMatch={can(PERM.labImport)}
                  onBack={() => backToUnmatched(null)}
                  onLink={(reportId) => openLabMatching('labLink', reportId)}
                  onOpenReport={(reportId) => openLabMatching('labReport', reportId)}
                  // 医師・看護師だけに出す（13.8）。ふつうの患者を開く口（開く理由・帯2の切り替えの知らせ）を通す
                  onOpenPatient={
                    can(PERM.history) && can(PERM.read) ? (p) => openFromList(p.patientId, `患者ID ${formatPatientNumber(p.patientNumber)}  ${p.name}  ${p.nameKana}  ${formatBirth(p.birthDate)}`, p.name) : null
                  }
                  onChanged={loadUnmatchedCount}
                />
              ) : (
                denied
              ))}
            {view === 'labSources' && (can(PERM.settingsRead) ? <LabSourcesScreen canUpdate={can(PERM.settingsUpdate)} /> : denied)}
            {view === 'questionnaireItems' && (can(PERM.settingsRead) ? <QuestionnaireItemsScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setQuestionnaireItemsDirty} /> : denied)}
            {view === 'measurementItems' && (can(PERM.settingsRead) ? <MeasurementItemsScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setMeasurementItemsDirty} /> : denied)}
            {view === 'documentSettings' && (can(PERM.settingsRead) ? <DocumentSettingsScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setDocumentSettingsDirty} /> : denied)}
            {view === 'followUpKindSettings' && (can(PERM.settingsRead) ? <FollowUpKindSettingsScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setFollowUpKindDirty} /> : denied)}
            {view === 'departmentSettings' && (can(PERM.settingsRead) ? <DepartmentSettingsScreen canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setDepartmentSettingsDirty} /> : denied)}
            {(staffListViews.includes(view) || view === 'staffChanges' || view === 'privileges' || view === 'securityReview') &&
              (canSeeStaff && (view !== 'securityReview' || can(PERM.settingsRead)) ? (
                <StaffEnvContext value={staffEnv}>
                  <ZeroLook>
                    {view === 'staffList' && <StaffListScreen key={staffRound} filter={staffFilter} onFilter={setStaffFilter} selectedId={staffSelected} onSelect={setStaffSelected} onOpen={staffEnv.openStaff} onRegister={() => go('staffRegister')} />}
                    {view === 'staffDetail' && staffOpen !== null && (
                      <StaffDetailScreen key={`${staffOpen.id}:${staffOpen.n}`} staffId={staffOpen.id} arrival={staffOpen.arrival} onArrivalShown={() => setStaffOpen((o) => (o === null || o.arrival === null ? o : { ...o, arrival: null }))} onBack={() => go('staffList')} />
                    )}
                    {view === 'staffRegister' && <StaffRegisterScreen onRegistered={showStaff} onCancel={() => go('staffList')} />}
                    {view === 'staffChanges' && <StaffChangesScreen key={staffChange.n} initialId={staffChange.id} onInitialUsed={() => setStaffChange((c) => (c.id === null ? c : { ...c, id: null }))} onBack={() => go('staffList')} />}
                    {view === 'privileges' && <PrivilegesScreen key={staffRound} />}
                    {view === 'securityReview' && <SecurityReviewScreen key={staffRound} />}
                  </ZeroLook>
                </StaffEnvContext>
              ) : (
                denied
              ))}
            {view === 'labFollowUpList' &&
              (showsFollowUpList ? (
                <LabFollowUpListScreen
                  key={followUpList.n}
                  roles={session.roles}
                  initialScope={followUpList.scope}
                  onScopeChange={(scope) => setFollowUpList((cur) => ({ ...cur, scope }))}
                  onOpen={openFollowUp}
                  onCounts={applyFollowUpCount}
                />
              ) : (
                denied
              ))}
            {view === 'labFollowUps' &&
              opened !== null &&
              (can(PERM.labFollowUps) ? (
                <LabFollowUpsScreen
                  key={`${opened.ref.patientId}:${opened.token}:${followUpOpen !== null && followUpOpen.token === opened.token ? followUpOpen.n : 0}`}
                  patient={opened.detail}
                  session={session}
                  accessReason={opened.ref.accessReason}
                  initialFollowUpId={followUpOpen !== null && followUpOpen.token === opened.token ? followUpOpen.followUpId : null}
                  onRecorded={loadFollowUpCount}
                  onDirtyChange={setFollowUpDirty}
                  onBackToList={showsFollowUpList ? () => openFollowUpList(followUpList.scope) : undefined}
                  // 検査結果の画面を読める職種（医師・看護師）だけ。医事職員には出さない（13.4 の6）
                  onOpenReport={can(PERM.history) ? (reportId) => openLabResults(reportId) : undefined}
                />
              ) : (
                denied
              ))}
            {(view === 'recordTemplates' || view === 'facilityTemplates') &&
              (view === 'facilityTemplates' ? (
                can(PERM.settingsRead) ? (
                  // key で範囲ごとに作り直す。自分の画面の入力・版の番号・遅れた応答を、医療機関の画面に持ち越さない（#992）。
                  <TemplateManageScreen key="tenant" scope="tenant" canUpdate={can(PERM.settingsUpdate)} onDirtyChange={setTemplatesDirty} />
                ) : (
                  denied
                )
              ) : can(templatePermissionOf(session.permissions)) ? (
                // 使う場所は職員の権限で決まる（医師は2つ、看護師は予診だけ。#993。管理栄養士は栄養指導の記録だけ。#1126）。
                <TemplateManageScreen key="own" physician={can(PERM.recordWrite)} preinterview={can(PERM.preinterviewInterview)} nutrition={can(PERM.nutrition)} onDirtyChange={setTemplatesDirty} />
              ) : (
                denied
              ))}
            {view === 'reviews' && (can(PERM.reviews) ? <ReviewsScreen onOpen={openReviewRow} /> : denied)}
            {view === 'links' && (can(PERM.links) ? <LinksScreen onOpen={openRow} /> : denied)}
          </main>
        </div>
        </div>
        {reasonPrompt !== null && <ReasonDialog key={reasonPrompt.id} identity={reasonPrompt.identity} onChoose={reasonPrompt.choose} onCancel={reasonPrompt.cancel} />}
        {accountOpen && <AccountDialog session={session} readsAdmins={canSeeStaff} onChanged={loadNoticeCounts} onClose={() => setAccountOpen(false)} />}
        {leavePrompt !== null && (
          <LeaveDialog
            key={leavePrompt.n}
            action={leavePrompt.action}
            lines={leaveLines.length === 0 ? [addendumSavedText] : leaveLines}
            empty={leaveLines.length === 0}
            follows={leavePrompt.follows}
            mayRemain={typeof leavePrompt.message === 'object' && 'left' in leavePrompt.message && leavePrompt.message.left.includes('record-unknown')}
            onStay={() => setLeavePrompt(null)}
            onLeave={() => {
              const next = leavePrompt.proceed
              setLeavePrompt(null)
              next()
            }}
          />
        )}
      </PatientsEnvContext.Provider>
      </UnsavedContext.Provider>
      </LeavingContext.Provider>
      </StatusLabelsProvider>
    </PermissionProvider>
  )
}
