// 画面B の「3. 中途データ」（docs/specs/billing-link-m3-ui.md 14節。#543）：下見（処方・病名・検査・栄養指導）を見せ、確かめて送る・送り直す・照会する。
// 守ること：
// - 送る前に、止まる理由をすべて並べる（14.4）。「1つも送っていない」ことを理由より先に書く（HZ-171）。手で入れる案内は、手で入れるしかない理由だけのときに限る（HZ-106・HZ-168・HZ-170）。
// - 窓を開くたびに下見を読み直し、窓に出した下見の印（contentsVersion）を送る。読み直した印で自動で送り直さない（HZ-111、UI-5-2）。
// - 鍵は窓を開くたびに作り、結果が分かるまで同じ鍵・同じ本文で送る（HZ-107）。結果が分からない間は、ほかの送る操作を出さない。
// - 下見の患者・受付が、開いている患者・受付と違えば、表も窓も出さない。閉じた後に届いた応答は捨てる（HZ-106）。
// 削除・レセコンで直した の操作は MedicalDataCorrection.tsx（diseases-ui.md 14.16）。出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, staffName, type ApiResult, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { clinicToday } from '../patients/insurance/text'
import { parseInquiryWait, receiptVisitStop, type EncounterDetail, type MedicalDataView } from '../reception/api'
import { changedText, medicalDataText } from '../reception/format'
import { useStatusLabels } from '../reception/statusLabelsContext'
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContext,
  DialogPatient,
  Mark,
  Notice,
  Panel,
  PatientNumber,
  StateLabel,
  formatDate,
  formatDateOf,
  formatDateTime,
  formatTime,
  type NoticeKind,
} from '../ui'
import { fetchMedicalDataPreview, inquireMedicalData, resendSameMedicalData, submitMedicalData, type Ledger } from './api'
import { LabsNotSent, MedicalDataTable, RequestsNotice, type LabEntry } from './MedicalDataContents'
import { MedicalDataCorrection, type CorrectionUnsure } from './MedicalDataCorrection'
import { mayFocus } from './focus'
import { InquiryWaitNote, StopBody, ZeroAddress } from './PatientCheck'
import { arrivedAfter, isHold, medicalHeldText, medicalRecheckReason, patientStopOf, type PatientStop } from './patientCheck'
import { useInquiryWait } from './useInquiryWait'
import {
  heldCaution,
  mayBeAccepted,
  mayBeAtReceipt,
  notEnterText,
  physicianGuideOf,
  refusedUnreadText,
  requestsText,
  resultPending,
  sendTurnOf,
  stopOf,
  visitMissing,
  waitsBeforeEntering,
  type MedicalDataPreview,
  type SendTurn,
} from './medicalData'
import styles from './MedicalData.module.css'

type Props = {
  encounterId: string
  patient: PatientDetail
  /** 画面B が照らし済みの受付（患者が帯2と同じことを確かめた後の値）。 */
  encounter: EncounterDetail
  ledger: Ledger
  /** 患者を開いたときに選んだ開く理由（下見の読みにそのまま付ける。#1039）。 */
  accessReason: string | null
  canOperate: boolean
  /** 画面B が読み直し中・ほかの確かめの窓を開いている間は押させない。 */
  busy: boolean
  /**
   * 画面B が台帳を読み直せなかった（ledger・encounter は前に読んだ値）。送っている間の窓、結果が分からない操作の知らせと確かめ直し、断られた理由と
   * 最後に読めた台帳から決めた「レセコンに入れないで」の注意だけを残し、状態・表・ほかの操作は出さない（残すものがなければ節ごと出さない。14.5。
   * #1309・#1326・#1330。HZ-107・HZ-106）。
   */
  unread: boolean
  /** 来院の側に、今する操作（送信・照会・送り直し）がある。あれば、こちらの操作を主の形（塗り）にしない（主な操作は画面に1つ）。 */
  visitActionable: boolean
  /** 来院の側に、患者の照らしで止まった知らせ（「レセコンにも入れないで」）が残っている。送らない検査も入れさせない（15.3。HZ-106）。 */
  visitHold: boolean
  /** 来院が、番号の形が違って ZERO から送れない（2 の知らせ）。待っても中途データを送れるようにならない（15.3。HZ-168・HZ-171）。 */
  visitByHand: boolean
  /** 画面B が台帳を読むたびに増える。増えたら下見も読み直す（台帳と一緒に読む。14.2）。 */
  reloadToken: number
  /** 画面B が、来院の側に置き場がなくてフォーカスを見出しに置いたときに増える（14.11。この節の主な操作か、止まる理由の知らせに置く）。 */
  focusToken: number
  onUnauthorized: () => void
  onForbidden: () => void
  onReload: () => void
  /** この面に塗りの操作が出ているかが変わった（塗りは画面に1つ。会計の結果の側が合わせる）。 */
  onFilled: (filled: boolean) => void
}

type View =
  | { readonly kind: 'loading' }
  | { readonly kind: 'ok'; readonly preview: MedicalDataPreview; readonly at: string }
  | { readonly kind: 'mismatch' }
  | { readonly kind: 'error'; readonly text: string }

/** renew は、送り直しが「内容が変わった」で止まった後の、新しい世代の送り直し（14.5）。 */
type SendOp = SendTurn | 'renew'

/** 送る窓。key と preview は開いたときのものを、結果が分かるまで変えない。open が偽なら、結果が分からないまま窓を閉じた形（確かめ直しだけを出す）。 */
type SendWindow = {
  readonly op: SendOp
  readonly key: string
  readonly submissionId: string | null
  readonly preview: MedicalDataPreview
  readonly phase: 'confirm' | 'sending' | 'unknown'
  /** 一度送って、結果が分からないままか（確かめ直しを送っている間も真）。 */
  readonly unsure: boolean
  readonly open: boolean
}

type Message = {
  readonly kind: NoticeKind
  /** null なら、台帳を読み直せないときだけ出す（止まる理由の 409。読めれば 14.4 の知らせが答える）。 */
  readonly text: string | null
  /** 「レセコンに入れないで」に当たる知らせ（送信が受け付けられた・断られた・確かめ直しが断られた）だけが持つ：台帳を読み直せないときに代わりに出す文。 */
  readonly unreadText?: string
  /**
   * unreadText をいつ捨てるか。read は台帳を読めたら（結果は台帳の状態が答える）。progress は、読めた台帳で中途データがレセコンへ進んでいたら
   * （receipt-medical-data-exists。ZERO から送っていない中途データのことは、台帳を読めても分からない）。なければ、次の操作まで持つ。
   */
  readonly drop?: 'read' | 'progress'
  /** 送信が 409 で断られ、台帳をまだ読めていない（サーバーの答えのほうが、最後に読めた台帳より新しい）。 */
  readonly refused?: true
}

/** 台帳を読めた後の知らせ（unreadText を捨てるかを決める。14.5）。 */
function afterLedgerRead(m: Message, md: MedicalDataView | null): Message | null {
  if (m.drop === undefined) return m
  const { kind, text, unreadText, drop } = m
  if (drop === 'read' || (md !== null && mayBeAtReceipt(md))) return text === null ? null : { kind, text }
  return { kind, text, unreadText, drop }
}
type Target = 'main' | 'stop' | 'message' | 'retry' | 'unknown'

const openLabels: Record<SendOp, string> = {
  first: '中途データを確かめて送る',
  retry: '中途データを確かめて送り直す',
  renew: '中途データを確かめて送り直す',
  replace: '新しい内容で送り直す',
}
const titles: Record<SendOp, string> = { first: '中途データを送る', retry: '中途データを送り直す', renew: '中途データを送り直す', replace: '新しい内容で送り直す' }

const unknownText = '送れたかどうか確かめられませんでした。［送られたか確かめる］を押してください（同じ送信としてもう一度送ります。二重には送りません）。'
const retryLabel = '送られたか確かめる'
/** 台帳も読み直せない間に足す文。画面のほかの所に、手で入れるのを止める文がない（14.5。HZ-107）。 */
const unknownUnreadText = '中途データの状態も読み直せていません。結果が分かるまで、レセコンに手で入れないでください（二重になります）。'
const mismatchText = 'この受付の内容を表示できません（開いている患者と合いません）。受付一覧から開き直してください。'
const unreadableText = '中途データの内容を読めませんでした。通信を確かめて、［状態を読み直す］を押してください。'
const reasonRequiredText = '中途データの内容を読めませんでした。この患者を開く理由が要ります。受付一覧から患者を開き直し、開く理由を選んでください。'
const settledText = '会計済みの受付です。中途データの送信をすすめません（レセコンで入れた分と二重になることがあります）。送る前に、レセコンで会計に入っているかを確かめてください。'
const notSentText = '中途データを送れませんでした（1つも送っていません）。状態を読み直しました。'

/**
 * 送信が受け付けられた（200）ときの知らせ（14.5）。200 の中身は「不明」「送信中」のことがある（同じ鍵の要求には今の状態が返る）。
 * 台帳を読み直せないときは、受理でもほかの状態でも、確かめるまで手で入れさせない（HZ-107）。
 */
function sentMessage(status: MedicalDataView['status'], at: string): Message {
  return status === 'accepted'
    ? {
        kind: 'done',
        text: `中途データを送りました（${at}）。レセコンが受理しました。`,
        unreadText: `中途データを送りました（${at}）。レセコンが受理しました。中途データの状態は、まだ読み直せていません。${notEnterText}`,
        drop: 'read',
      }
    : {
        kind: 'warning',
        text: `中途データを送りました（${at}）。結果は下の状態を確かめてください。`,
        unreadText: `中途データを送りました（${at}）。中途データの状態をまだ読み直せていないため、結果は分かりません。${notEnterText}`,
        drop: 'read',
      }
}

/** 止まる理由の 409（14.4 の理由の表）。1つだけ返るので、下見を読み直してすべての理由を出す。 */
const stopCodes: ReadonlySet<string> = new Set([
  'patient-link-changed',
  'encounter-not-finished',
  'no-finalized-record',
  'open-prescription-correction',
  'open-order-drafts',
  'open-nutrition-record-drafts',
  'physician-link-missing',
  'department-link-missing',
  'same-day-medical-data-submitted',
  'lab-claim-code-missing',
  'drug-claim-code-missing',
  'dose-not-convertible',
  'medical-data-too-large',
  'medical-data-empty',
])

/** ほかの 409 の文（14.5 の表）。表にない種類は notSentText。 */
function conflictMessage(op: SendOp, type: string): Message {
  switch (type) {
    case 'contents-changed':
      return { kind: 'warning', text: '確かめている間に内容が変わりました。1つも送っていません。内容を読み直しました。もう一度確かめてから送ってください。' }
    case 'source-changed-since-submission':
      return { kind: 'warning', text: '前に送った後で、ZERO の内容が変わりました。1つも送っていません。内容を読み直しました。もう一度確かめてから送ってください。' }
    case 'receipt-medical-data-exists':
      return {
        kind: 'error',
        text:
          op === 'replace'
            ? 'レセコンに、削除したはずの中途データが残っています。送り直していません。二重に入らないよう、レセコンの中途データを確かめてください。'
            : 'レセコンに、この患者・この日・この診療科の中途データが既にあります（ZERO から送ったものではありません）。二重にしないよう、1つも送っていません。レセコンで中身を確かめてください。',
      }
    case 'already-submitted':
    case 'submission-in-progress':
    case 'already-accepted':
    case 'inquiry-required':
    case 'not-latest-generation':
    case 'partial-needs-manual-fix':
    case 'replace-not-allowed':
      // ほかの職員が送った分がありうるので「1つも」と書かない
      return { kind: 'warning', text: 'この操作は受け付けられませんでした（ここからは送っていません）。状態を読み直しました。中途データの状態を確かめてください。' }
    case 'visit-link-missing':
    case 'visit-link-changed':
    case 'receipt-visit-cancelled':
    case 'visit-cancellation-unsettled':
      return { kind: 'error', text: 'レセコンの受付の状態が変わったため、1つも送っていません。状態を読み直しました。来院の状態を確かめてください。' }
    case 'encounter-cancelled':
      return { kind: 'error', text: 'この受付は取り消されています。何も送っていません。受付一覧を読み直してください。' }
    case 'record-context-mismatch':
      return { kind: 'error', text: 'この画面は、開いている患者・受付と合いません。何も送っていません。受付一覧から開き直してください。' }
    default:
      return { kind: 'error', text: notSentText }
  }
}

/**
 * 結果が分からない送信を確かめ直して、断られたときの文（14.5）。最初の送信は届いたかもしれないので、「1つも送っていません」「送っていません」と書かない
 * （信じてレセコンに手で入れると二重になる。HZ-107）。届いたかは、読み直した台帳の状態が答える。
 */
function recheckMessage(status: number, type: string, patient: PatientStop | null = null): Message {
  const unreadTail =
    `中途データの状態も読み直せなかったため、最初の送信がレセコンに届いたかは、まだ分かりません。${notEnterText}`
  const tail = '最初の送信がレセコンに届いたかは、読み直した中途データの状態で確かめてください。「受理」「送信中」「不明」なら、下の表の内容を、レセコンに手で入れないでください（二重になります）。'
  const reason = (): string => {
    if (status === 403) return 'この操作の権限がないため、送られたかどうかを確かめられませんでした。必要なら管理者に頼んでください。'
    if (status !== 409) return '送られたかどうかを確かめられませんでした。'
    if (patient !== null) return medicalRecheckReason(patient)
    if (stopCodes.has(type)) return '送れない理由ができたため、もう一度は送りませんでした。'
    switch (type) {
      case 'contents-changed':
      case 'source-changed-since-submission':
        return 'ZERO の内容が変わったため、もう一度は送りませんでした。'
      case 'receipt-medical-data-exists':
        return 'レセコンに、この患者・この日・この診療科の中途データが既にあるため、もう一度は送りませんでした（最初の送信で入ったものかもしれません）。レセコンで中身を確かめてください。'
      case 'visit-link-missing':
      case 'visit-link-changed':
      case 'receipt-visit-cancelled':
      case 'visit-cancellation-unsettled':
        return 'レセコンの受付の状態が変わったため、もう一度は送りませんでした。来院の状態も確かめてください。'
      case 'encounter-cancelled':
        return 'この受付は取り消されているため、もう一度は送りませんでした。'
      case 'record-context-mismatch':
        return 'この画面は、開いている患者・受付と合わないため、もう一度は送りませんでした。受付一覧から開き直してください。'
      default:
        return '確かめ直しは受け付けられませんでした。'
    }
  }
  return { kind: 'warning', text: `${reason()}${tail}`, unreadText: `${reason()}${unreadTail}` }
}

const outcomeWords: Record<string, string> = {
  accepted: '受理',
  accepted_with_warning: '警告つき受理',
  partial: '一部だけ登録',
  rejected: '拒否',
  auth_failure: '拒否（認証の失敗）',
  other_terminal_in_use: '拒否（他端末使用中）',
  not_delivered: '届かなかった',
  not_found: '見つからなかった',
  found_different: '相違',
}

/** 「前回の結果：拒否（符号 E02）11:20」。今日でなければ日付も出す（前の日の結果を今日のものと読ませない）。 */
function lastResultText(md: MedicalDataView): string | null {
  const last = md.lastAttempt ?? null
  if (last === null || last.outcome === null) return null
  const at = last.at === null ? '' : ` ${formatDateOf(last.at) === formatDateOf(new Date()) ? formatTime(last.at) : formatDateTime(last.at)}`
  return `前回の結果：${outcomeWords[last.outcome] ?? last.outcome}${last.errorCode === null ? '' : `（符号 ${last.errorCode}）`}${at}`
}

/** 状態の文字（14.6）。中途データの送信がまだなければ「未送信」。 */
function stateOf(md: MedicalDataView | null, visitStop: ReturnType<typeof receiptVisitStop>): { text: string; attention: boolean } {
  if (md === null) return { text: '状態を読めません', attention: true }
  return medicalDataText(md, visitStop) ?? { text: '未送信', attention: false }
}

export function MedicalDataSection(props: Props) {
  const { encounterId, patient, encounter, ledger, accessReason, canOperate, busy, unread, visitActionable, visitHold, visitByHand, reloadToken, focusToken, onUnauthorized, onForbidden, onReload, onFilled } = props
  const md = ledger.medicalData ?? null
  const cancelled = encounter.status === 'cancelled'
  const settled = encounter.status === 'settled'
  const statusLabels = useStatusLabels()
  const [view, setView] = useState<View>({ kind: 'loading' })
  /** 読み終えた reloadToken（違う間は読み込み中）。 */
  const [readToken, setReadToken] = useState<number | null>(null)
  const [opening, setOpening] = useState(false)
  const [win, setWin] = useState<SendWindow | null>(null)
  const [message, setMessage] = useState<Message | null>(null)
  /** 送信・直しの操作が受け付けられた後か、確かめ直しが断られた後か（読み直しが終わるまで、読み直す前の状態の文字を出さない）。 */
  const [rechecked, setRechecked] = useState(false)
  const [inquiring, setInquiring] = useState(false)
  /** 削除を送っている間・結果が分からない間か（MedicalDataCorrection が知らせる）。 */
  const [deletionPending, setDeletionPending] = useState(false)
  /** 直しの操作（MedicalDataCorrection）に、結果が分からないままのものがあるか。 */
  const [correctionUnsure, setCorrectionUnsure] = useState<CorrectionUnsure>(null)
  /** 送り直しが「内容が変わった」で止まった送信（次の窓は、これを置き換える新しい世代で送る）。 */
  const [renewFor, setRenewFor] = useState<string | null>(null)
  /** 最後に読めた下見に patient-link-changed があったか（下見だけ読めないときは前の値を残す。14.5。HZ-106）。 */
  const [linkChanged, setLinkChanged] = useState(false)
  /** 最後に読めた下見で、待つ理由と手で入れるしかない理由が重なっていたか（linkChanged と同じ扱い。#1330 の申し送り。HZ-168）。 */
  const [waiting, setWaiting] = useState(false)
  /** 送信が、患者の照らしで止まった理由（15.3）。窓を開く・やめる・読み直す・503 では消さない。画面を離れると消える。 */
  const [patientStop, setPatientStop] = useState<PatientStop | null>(null)
  // 台帳を読めたら、受け付けられた・断られた送信の結果は台帳の状態が答える。次に読めないときの注意は台帳の状態から出す（heldCaution。HZ-107）
  const [seenToken, setSeenToken] = useState(reloadToken)
  if (seenToken !== reloadToken) {
    setSeenToken(reloadToken)
    if (message !== null) setMessage(afterLedgerRead(message, md))
    if (linkChanged && md !== null && sendTurnOf(md) === null) setLinkChanged(false)
    if (waiting && md !== null && sendTurnOf(md) === null) setWaiting(false)
    if (patientStop !== null && md !== null && arrivedAfter(patientStop, md.status)) setPatientStop(null)
  }
  // 台帳を読み直せなくなったら、まだ送っていない窓は捨てる（注意の手前に重い操作を残さない。隠すだけだと、読み直せたときに古い内容の窓がまた開く。14.5）。
  // 送っている間の窓は残す。結果が分からない送信は、鍵を残して窓だけ閉じる（節の確かめ直しにする。読み直せても、窓を自分から開き直さない。UI-5-11）
  if (unread && win?.phase === 'confirm') setWin(null)
  else if (unread && win !== null && win.unsure && win.open) setWin({ ...win, open: false })
  const alive = useRef(true)
  const seq = useRef(0)
  const working = useRef(false)
  /** 今、台帳を読み直せていないか（下見を待った後に見る）。 */
  const unreadNow = useRef(unread)
  /** 今、送る窓が開いているか（送信の答えを待った後に見る）。 */
  const openNow = useRef(false)
  useLayoutEffect(() => {
    unreadNow.current = unread
    openNow.current = win?.open === true
  }, [unread, win])
  const inquiryKey = useRef<{ target: string; key: string } | null>(null)
  /** 止まる理由の 409 の後、読み直した下見に理由がなければ出す文。 */
  const afterRead = useRef<Message | null>(null)
  const uid = useId()
  const ids: Record<Target | 'title', string> = {
    title: `${uid}-title`,
    main: `${uid}-main`,
    stop: `${uid}-stop`,
    message: `${uid}-message`,
    retry: `${uid}-retry`,
    unknown: `${uid}-unknown`,
  }

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  const visitStop = receiptVisitStop(ledger.state)
  /** この画面から送った中途データの、結果が分からない・断られた知らせか確かめ直しがある（どれも「レセコンに入れないで」を含む）。 */
  const sendUnsure = win?.unsure === true || message?.unreadText !== undefined
  /** 最後に読めた台帳・下見から決めた注意（台帳を読み直せない間だけ出す。#1326・#1330）。取消の受付では、読めている間も2つの知らせを出していない。 */
  const caution = heldCaution(md, { visitStop: cancelled ? null : visitStop, linkChanged: linkChanged && !cancelled, waiting: waiting && !cancelled })
  /** 台帳を読み直せない間に残すものがある（なければ、画面B の読み込みの失敗だけにする）。送っている間は、答えが届くまで窓を残す。 */
  const patientHold = isHold(patientStop)
  const holding = sendUnsure || win?.phase === 'sending' || correctionUnsure !== null || caution !== null || patientHold
  // 同じ注意を持つ知らせが必ず出ているときだけ重ねない（［レセコンで直した］の知らせには「手で直さない」注意がないので、直しの知らせがあるだけでは省かない）。
  // 取り消す受付・別の患者の会計に入るおそれは害が違うので、断られた知らせ（サーバーの答えのほうが新しい）があるときだけ省く
  const sameCautionShown = caution?.about === 'deletion' ? deletionPending : message?.refused === true || (caution?.about === 'send' && sendUnsure)
  // 照らしで止まった知らせは「確かめが済むまで」で終わる。「読み直して確かめるまで」の注意を並べると、読み直せたら入れてよいと読める（15.3。HZ-106）
  const showCaution = unread && caution !== null && !sameCautionShown && !(patientHold && (caution.about === 'send' || caution.about === 'wait'))

  const onCorrectionUnsure = useCallback((next: CorrectionUnsure) => {
    setCorrectionUnsure(next)
    if (next === 'reread') setRechecked(true)
  }, [])

  const clearMessage = useCallback(() => setMessage(null), [])

  /** ［レセコンで直した］が「見た後に変わった」で断られた：読み直しが終わるまで前の表を出さない（「今の内容の表」と書いた知らせの下に古い表を残さない。UI-6-11。#1327）。 */
  const onContentsChanged = useCallback(() => {
    seq.current++ // 断られる前に始めた読みは捨てる
    setView({ kind: 'loading' })
  }, [])

  const reading = !cancelled && readToken !== reloadToken

  // ---- フォーカス（body に落とさない。UI-7-6） ----

  const focusTarget = useRef<Target | null>(null)
  /** 頼んだ回数と、描いた画面が知っている回数。頼みと同じ描画に出る知らせ・ボタンを探すので、まだ描いていない頼みは、前の描画の遅れた効果に使い切らせない。 */
  const focusAsked = useRef(0)
  const [focusTick, setFocusTick] = useState(0)
  const focusOn = useCallback((target: Target) => {
    focusTarget.current = target
    focusAsked.current++
    setFocusTick(focusAsked.current)
  }, [])
  useEffect(() => {
    const target = focusTarget.current
    if (target === null || focusTick !== focusAsked.current) return
    const el = document.getElementById(ids[target])
    if (el !== null && !(el instanceof HTMLButtonElement && el.disabled)) {
      if (mayFocus(el)) el.focus()
      focusTarget.current = null
    } else if (!reading && !busy) {
      // 置くはずの知らせ・操作が、読み直した状態では出ない：節の見出しに置く
      const title = document.getElementById(ids.title)
      if (title !== null && mayFocus(title)) title.focus()
      focusTarget.current = null
    }
  })
  const focusHandled = useRef(focusToken)
  useEffect(() => {
    if (focusToken === focusHandled.current || reading || busy) return
    focusHandled.current = focusToken
    if (!canOperate) return
    // 開いた直後に見出しへ置いたフォーカスだけを動かす（職員が動かした後のフォーカスを奪わない）
    const active = document.activeElement
    if (active !== null && active !== document.body && active.id !== 'billing-title') return
    // 主な操作（data-main）。相違では重い方の［送り直す］でなく［照会する］、送った後に変わっていれば直しの操作（14.6・14.11）
    const title = document.getElementById(ids.title)
    const main = title?.closest('section')?.querySelector('button[data-main]') ?? (settled ? null : document.getElementById(ids.main))
    if (main instanceof HTMLButtonElement && !main.disabled) {
      main.focus()
      return
    }
    // すすめない操作しかない（会計済みの未送信、一部だけ登録・内容を読めないときの削除）：開いた直後の Enter で窓を開かせず、節の見出しに置く（14.11。#822）
    const discouraged = settled ? md !== null && sendTurnOf(md) !== null : md?.status === 'partial' || (md !== null && md.submissionId !== null && (view.kind === 'error' || view.kind === 'mismatch'))
    const stopped = document.getElementById(ids.stop)
    if (stopped !== null) stopped.focus()
    // 見出しに置いたフォーカスを渡されたときだけ（ほかの節の操作の途中で body に落ちたものは、その節が置き直す）
    else if (discouraged && active?.id === 'billing-title') title?.focus()
  })

  // 台帳を読み直せなかった・読み直せたときに、押していたボタンが消えて（押せなくなって）body に落ちたフォーカスを、残した知らせ・確かめ直しに置く（UI-7-6）。
  // 続けて読み直せなかったときは unread が変わらないので、読み直しが終わったこと（busy）でも見る
  const readSeen = useRef({ unread, busy, holding })
  useEffect(() => {
    const before = readSeen.current
    readSeen.current = { unread, busy, holding }
    if (before.unread === unread && !(unread && before.busy && !busy)) return
    // 読み直せたときは、結果を台帳が答えたので残すものがなくなっていても、直前まで残していた知らせに置く
    if (!holding && !before.holding) return
    const active = document.activeElement
    if (active !== null && active !== document.body) return
    // 送っている間の窓が開いていれば、フォーカスは窓が中に戻す（後ろの注意へ移さない。UI-7-6）
    if (document.querySelector('[role="dialog"]') !== null) return
    const title = document.getElementById(ids.title)
    const hold = title?.closest('section')?.querySelector('[data-hold]')
    if (hold instanceof HTMLElement) hold.focus()
    else title?.focus()
  })

  // ---- 下見を読む ----

  const read = useCallback(async (): Promise<View | null> => {
    const mine = ++seq.current
    let next: View
    try {
      const r = await fetchMedicalDataPreview(encounterId, accessReason)
      if (!r.ok) next = { kind: 'error', text: unreadableText }
      else if (r.value.patientId !== patient.patientId || r.value.encounterId !== encounterId) next = { kind: 'mismatch' }
      else next = { kind: 'ok', preview: r.value, at: formatTime(new Date()) }
    } catch (error) {
      if (!alive.current || seq.current !== mine) return null
      next = { kind: 'error', text: unreadableText }
      if (error instanceof UnauthorizedError) onUnauthorized()
      else if (error instanceof ForbiddenError) {
        // 開く理由が要る患者は、開き直して理由を選ぶ（セッションの権限の問題ではない）
        if (error.reasonRequired) next = { kind: 'error', text: reasonRequiredText }
        else onForbidden()
      }
    }
    if (!alive.current || seq.current !== mine) return null
    setView(next)
    if (next.kind === 'ok') {
      setLinkChanged(!visitMissing(next.preview) && next.preview.blockers.some((b) => b.code === 'patient-link-changed'))
      setWaiting(!visitMissing(next.preview) && waitsBeforeEntering(next.preview.blockers))
      // 番号の対応が替わったと分かったら、前の番号の患者について覚えた理由を捨てる（15.3）
      const number = next.preview.externalPatientNumber
      if (number !== null) setPatientStop((p) => (p !== null && p.number !== number ? null : p))
    }
    return next
  }, [encounterId, accessReason, patient.patientId, onUnauthorized, onForbidden])

  useEffect(() => {
    if (cancelled) return // 取消の受付では送るものがないので、患者の内容を読まない（閲覧の記録を増やさない）
    void (async () => {
      const next = await read()
      if (next === null) return
      setReadToken(reloadToken)
      setRechecked(false)
      const fallback = afterRead.current
      afterRead.current = null
      if (fallback === null) return
      if (next.kind === 'ok' && next.preview.blockers.length > 0) focusOn('stop')
      else {
        setMessage(fallback)
        focusOn('message')
      }
    })()
  }, [cancelled, reloadToken, read, focusOn])

  // ---- 送る窓 ----

  const turn = md === null || cancelled ? null : sendTurnOf(md)
  const op: SendOp | null = turn === 'retry' && renewFor !== null && renewFor === md?.submissionId ? 'renew' : turn

  /** 結果が分かった：窓を閉じて鍵を捨て、知らせにフォーカスを置いて読み直す。 */
  const settle = (next: Message | null) => {
    setWin(null)
    setMessage(next)
    // text のない知らせは、台帳を読めている間は出ない（読み直せなくなったら、body に落ちたフォーカスとして上の効果が置く）
    if (next !== null && (next.text !== null || unreadNow.current)) focusOn('message')
    onReload()
  }

  const openWindow = async () => {
    if (op === null || md === null || working.current) return
    working.current = true
    setMessage(null)
    setOpening(true)
    // 開く前に見た表を使い回さず、窓に出すものを読み直す（14.5）
    const next = await read()
    working.current = false
    if (!alive.current) return
    setOpening(false)
    // 待つ間に台帳を読み直せなくなった：窓を開かず、残した注意のフォーカスも動かさない（14.5。UI-5-11）
    if (next === null || unreadNow.current) return
    if (next.kind === 'ok' && next.preview.blockers.length === 0) {
      setWin({ op, key: crypto.randomUUID(), submissionId: md.submissionId, preview: next.preview, phase: 'confirm', unsure: false, open: true })
      return
    }
    focusOn(next.kind === 'ok' ? 'stop' : 'message')
  }

  const closeWindow = () => {
    if (win === null || win.phase === 'sending') return
    if (win.phase === 'unknown') {
      // 結果が分からないまま閉じたときは、鍵と本文を残す（画面に［送られたか確かめる］を出す）
      setWin({ ...win, open: false })
      focusOn('retry')
      return
    }
    setWin(null)
    focusOn('main')
  }

  const post = (w: SendWindow): Promise<ApiResult<MedicalDataView>> => {
    if (w.op === 'retry') return resendSameMedicalData(w.submissionId ?? '', patient.patientId, encounterId, w.key)
    return submitMedicalData(encounterId, patient.patientId, w.key, w.preview.contentsVersion ?? '', w.op === 'first' ? null : w.submissionId)
  }

  const send = async (w: SendWindow) => {
    if (working.current) return
    working.current = true
    /** 結果が分からない送信の確かめ直しか（失敗しても、最初の送信が届いたかもしれない）。 */
    const recheck = w.phase === 'unknown'
    setRechecked(recheck)
    setMessage(null)
    setWin({ ...w, phase: 'sending' })
    const unknown = () => {
      // 待つ間に窓を閉じていたら（台帳を読み直せなくなった）、開き直さない
      const open = openNow.current && !unreadNow.current
      setPatientStop((p) => (p === null ? null : { ...p, sentAfter: true }))
      setWin({ ...w, phase: 'unknown', unsure: true, open })
      focusOn(open ? 'unknown' : 'retry')
    }
    let r: ApiResult<MedicalDataView>
    try {
      r = await post(w)
    } catch (error) {
      working.current = false
      if (!alive.current) return
      if (error instanceof UnauthorizedError) {
        setWin(null)
        onUnauthorized()
      } else if (error instanceof ForbiddenError) {
        onForbidden()
        settle(recheck ? recheckMessage(403, '') : { kind: 'error', text: 'この操作の権限がありません。1つも送っていません。必要なら管理者に頼んでください。' })
      } else unknown() // 応答が届かない・形が読めない：結果が分からない（同じ鍵・同じ本文で確かめ直す）
      return
    }
    working.current = false
    if (!alive.current) return
    if (r.ok) {
      setRechecked(true)
      setPatientStop(null)
      settle(sentMessage(r.value.status, formatTime(new Date())))
      return
    }
    const p = r.problem
    // 確かめ直しでは、レセコンの一覧を読めなくても最初の送信が届いたかは分からないまま（下の 5xx と同じに、同じ鍵の確かめ直しを残す）
    if (!recheck && p.status === 503 && p.type === 'receipt-medical-data-list-unavailable') {
      settle({ kind: 'error', text: 'レセコンの中途データを読めなかったため、1つも送っていません。レセコンが動いているか確かめて、もう一度送ってください。' })
      return
    }
    if (!recheck && p.status === 503 && p.type === 'receipt-patient-unavailable') {
      settle({ kind: 'error', text: 'レセコンで患者を確かめられなかったため、1つも送っていません。レセコンが動いているか確かめて、もう一度送ってください。' })
      return
    }
    if (p.status >= 500) {
      unknown()
      return
    }
    // 患者の照らしで止まった：下見には出ない理由なので覚えて、止まる理由の知らせ（14.4）に足す。番号の対応の変更は、下見の理由として出る
    const stopped = p.status === 409 && p.type !== 'patient-link-changed' ? patientStopOf(p.type, p.body, w.preview.externalPatientNumber ?? '', recheck) : null
    if (stopped !== null) {
      setPatientStop(stopped)
      setRechecked(true)
      // 番号の形の確かめ直しだけは、14.5 の共通の文（「受理」などなら手で入れない）も出す
      settle(recheck && !isHold(stopped) ? recheckMessage(409, p.type, stopped) : null)
      focusOn('stop')
      return
    }
    if (p.status === 409 && p.type === 'source-changed-since-submission') setRenewFor(w.submissionId)
    // 新しい世代は作れない（送った後の中身が、元に戻っている）：次の窓は同じ世代の送り直しにする。持ち続けると、何度押しても同じ理由で断られる（PR #1067 のコード R1）
    if (p.status === 409 && p.type === 'replace-not-allowed') setRenewFor(null)
    if (recheck) {
      settle(recheckMessage(p.status, p.type))
      return
    }
    // 断られた理由が「レセコンに入れないで」に当たれば、台帳を読み直せない間も残す。読み直しが終わるまで、前に読んだ「未送信」などを出さない（14.5。#1330）
    const unreadText = p.status === 409 ? refusedUnreadText(p.type, w.op === 'replace') : null
    const refused = unreadText === null ? null : ({ unreadText, refused: true, drop: p.type === 'receipt-medical-data-exists' ? 'progress' : 'read' } as const)
    if (refused !== null) setRechecked(true)
    if (p.status === 409 && stopCodes.has(p.type)) {
      afterRead.current = { kind: 'error', text: notSentText }
      // 台帳だけ読めて下見を読めないまま、また台帳を読めなくなっても、対応が変わったことを忘れない
      if (p.type === 'patient-link-changed') setLinkChanged(true)
      settle(refused === null ? null : { kind: 'error', text: null, ...refused })
      return
    }
    settle(p.status === 409 ? { ...conflictMessage(w.op, p.type), ...refused } : { kind: 'error', text: notSentText })
  }

  // ---- 照会（軽い。窓を出さない。14.6） ----

  const inquire = async (target: string, label: string) => {
    if (working.current) return
    working.current = true
    // 結果が分かるまで、同じ送信への照会は同じ鍵で送る
    const key = inquiryKey.current?.target === target ? inquiryKey.current.key : crypto.randomUUID()
    inquiryKey.current = { target, key }
    setMessage(null)
    setInquiring(true)
    const finish = (next: Message | null, readAgain: boolean) => {
      setInquiring(false)
      setMessage(next)
      if (next !== null) focusOn('message')
      if (readAgain) onReload()
    }
    const unsure: Message = { kind: 'warning', text: `照会できたかどうか確かめられませんでした。少し待ってから、もう一度［${label}］を押してください（同じ照会としてもう一度送ります）。` }
    try {
      const r = await inquireMedicalData(target, patient.patientId, encounterId, key)
      working.current = false
      if (!alive.current) return
      if (!r.ok && r.problem.status >= 500) {
        finish(unsure, false)
        return
      }
      inquiryKey.current = null
      if (r.ok) finish({ kind: 'info', text: `照会しました（${formatTime(new Date())}）。結果は中途データの状態で確かめてください。` }, true)
      else if (r.problem.type === 'inquiry-too-early') {
        // 何も書かれていない。読み直して、待ちの形に戻す（15.4）
        const again = parseInquiryWait(r.problem.body)
        finish({ kind: 'warning', text: again === null ? `まだ照会していません。少し待ってから、もう一度［${label}］を押してください。` : `まだ照会していません。${formatTime(again.at)} ごろから照会できます。` }, true)
      } else if (r.problem.type === 'inquiry-not-needed') finish({ kind: 'warning', text: '結果が分かっているので、照会は要りません。状態を読み直しました。' }, true)
      else if (r.problem.type === 'submission-in-progress') finish({ kind: 'warning', text: '送信中です。状態を読み直しました。' }, true)
      else if (r.problem.type === 'record-context-mismatch') finish({ kind: 'error', text: '開いている患者・受付と合いません。受付一覧から開き直してください。' }, false)
      else finish({ kind: 'error', text: '照会できませんでした。状態を読み直しました。' }, true)
    } catch (error) {
      working.current = false
      if (!alive.current) return
      if (error instanceof UnauthorizedError) {
        setInquiring(false)
        onUnauthorized()
      } else if (error instanceof ForbiddenError) {
        onForbidden()
        finish({ kind: 'error', text: 'この操作の権限がありません。必要なら管理者に頼んでください。' }, false)
      } else finish(unsure, false)
    }
  }

  // ---- 描く ----

  // 送った後・確かめ直しの後の読み直しが終わるまで、古い状態（「未送信」など）を出さない。「読み直した状態で確かめて」の横にあると、手で入れてよいと読まれる（14.5。HZ-107）
  const rereading = rechecked && busy
  /** 送った結果が分からず、読んだ台帳も送る前のまま。送っていないとも届いたとも書かない（14.5）。 */
  const unsure = win !== null && win.unsure && turn !== null
  const state = rereading ? { text: '状態を読み直しています…', attention: false } : unsure ? { text: '送れたか確かめていません', attention: true } : stateOf(md, visitStop)
  const changed = ledger.state.changedAfterSubmission ?? null
  const preview = view.kind === 'ok' ? view.preview : null
  const missing = preview !== null && visitMissing(preview)
  /**
   * ［レセコンで直した］の前に職員が見た内容：台帳の印と、画面に出ている表の時刻（#1327。HZ-111）。台帳 → 下見の順に読むので、印は表と同じかそれより古い。
   * 読み直しの間（台帳だけが新しい）は busy で押せない。表が出ていなければ null（見ていない内容を「直した」と記録させない）。
   */
  const seen = view.kind === 'ok' && !missing && ledger.correctionContentsVersion !== null ? { version: ledger.correctionContentsVersion, at: view.at } : null
  const conflict = md?.status === 'conflict' && md.deletion === null
  const blockers = preview?.blockers ?? []
  /** 確かめ直しで返った理由で、読み直しが終わっていない間は、「1つも送っていません」と書く 14.4 の知らせにしない（最初の送信は届いているかもしれない。15.3）。 */
  const settling14 = rereading && patientStop !== null && patientStop.recheck && !patientStop.sentAfter
  const stop =
    !missing && turn !== null && visitStop === null && !settling14 && (blockers.length > 0 || patientStop !== null)
      ? // 結果が分からない間は、相違と同じに「1つも送っていません」もレセコンで入れる案内も出さない（理由は出す。HZ-107）
        stopOf(blockers, {
          turn,
          conflict: conflict || unsure,
          settled,
          requests: preview?.nutritionRequestsAwaitingRecord ?? 0,
          patient: patientStop === null ? null : { stop: patientStop, unsure },
        })
      : null
  /** 覚えた理由だけなら、送る操作は押せるままにする（直したことは、もう一度送らないと分からない。15.3）。 */
  const blocked = stop !== null && blockers.length > 0
  /** 14.4 の知らせにできない間（台帳を読み直せない・読み直している・「受理」「不明」など）も、「レセコンにも入れないで」を残す。 */
  const heldText = patientStop !== null && patientHold && (unread || stop === null) ? medicalHeldText(patientStop, { unread, unsure: unsure || win?.unsure === true || md?.status === 'unknown' || md?.status === 'sending' }) : null
  const requestCount = preview?.nutritionRequestsAwaitingRecord ?? 0
  /**
   * 医師コードの誤り（符号14）で拒否された後の、次の手（14.6）。送った後に内容が変わっていれば、次の送り直しは新しい世代になる。
   * 拒否された中途データでは、「送った後に変わった」の印は診察の記録の変更にしか付かないので、取消した病名があるかも見る（数は画面に出さない）。
   */
  const renew = md !== null && (op === 'renew' || changed !== null || (md.cancelledDiseaseCount ?? 0) > 0)
  const physician =
    md === null || preview === null || missing || visitStop !== null || turn !== 'retry' || unsure || rereading
      ? null
      : physicianGuideOf(md, { renew, stopped: stop !== null, settled, requests: requestCount })
  /** 送り直しても直らないので、すべてをレセコンで入れるよう案内しているか。 */
  const enterByHand = physician !== null && physician.ending !== null
  const day = formatDate(encounter.serviceDate)
  const today = encounter.serviceDate === clinicToday()
  const externalVisitRef = ledger.visitLink?.externalVisitRef ?? ledger.state.externalVisitRef
  const main = visitActionable || settled || enterByHand || patientStop !== null ? 'normal' : 'primary'
  const operate = canOperate && !cancelled && visitStop === null
  /** 結果が分からない送信がある間は、確かめ直しだけにする。 */
  const unsettledSend = win !== null && !win.open
  const lastResult = md === null ? null : lastResultText(md)
  /** 送っている間・送信や削除の結果が分からない間は、送らない検査も手で入れさせない（節の枠と窓の中の枠の両方。14.3。HZ-107）。 */
  const pendingResult = resultPending(md) || (win !== null && win.phase !== 'confirm') || deletionPending || rereading

  /**
   * 送らない検査を、今レセコンに入れてよいか（14.3。#822）。中途データを送れて、受理の見込みがあり、送信をすすめている受付でだけ「受理された後に」と順番を書く。
   * 止まる理由がある・会計済み・すべて手で入れる案内のある受付では、受理を待たせない（来ない受理を待って入れ忘れる。HZ-168）。
   */
  const afterAcceptance = md !== null && stop === null && visitStop === null && !missing && !settled && !enterByHand && mayBeAccepted(md, renew)
  const labEntry: LabEntry = pendingResult || patientHold || visitHold ? 'hold' : afterAcceptance ? 'after' : 'now'

  const requestsForm = turn === null || visitStop !== null ? 'sent' : stop === null ? (unsure ? 'blocked' : enterByHand ? 'enter-all' : 'sendable') : stop.enterAll ? 'enter-all' : 'blocked'
  const requests =
    preview === null || (requestsForm === 'sent' && (md === null || !mayBeAtReceipt(md))) ? null : requestsText(preview.nutritionRequestsAwaitingRecord, requestsForm)
  const contentsTitle =
    turn !== null && stop === null && visitStop === null && !unsure && !enterByHand
      ? '送る内容'
      : md !== null && !mayBeAtReceipt(md) && !unsure
        ? 'この受付の内容（送っていません）'
        : '今の ZERO の内容（送った時の内容とは違うことがあります）'

  const sendButton = operate && op !== null && !missing && !unsettledSend && (
    <Button
      id={ids.main}
      variant={conflict ? 'normal' : main}
      disabled={busy || reading || inquiring || preview === null || blocked}
      // 読み直している間も、押したボタンにフォーカスを残す（窓を閉じたときに戻る場所）
      aria-disabled={opening || undefined}
      aria-describedby={blocked ? `${uid}-beside` : undefined}
      onClick={() => void openWindow()}
    >
      {openLabels[op]}
    </Button>
  )
  const inquireTarget =
    md !== null && md.deletion === null && (md.status === 'unknown' || md.status === 'conflict') && md.submissionId !== null
      ? { id: md.submissionId, label: '中途データを照会する', wait: md.inquiryWait ?? null }
      : md !== null && md.deletion === 'unknown' && ledger.medicalDataDeletion !== null && ledger.medicalDataDeletion !== undefined
        ? { id: ledger.medicalDataDeletion.submissionId, label: '削除を照会する', wait: ledger.medicalDataDeletion.inquiryWait }
        : null
  const wait = inquireTarget?.wait ?? null
  const waitPhase = useInquiryWait(wait)
  const inquireButton = operate && inquireTarget !== null && !unsettledSend && (
    <Button
      id={sendButton === false || conflict ? `${uid}-inquire` : undefined}
      variant={visitActionable ? 'normal' : 'primary'}
      data-main=""
      disabled={busy || reading}
      // 待つ間も、フォーカスを受ける押せない形にする（15.4。UI-7-9）
      aria-disabled={inquiring || waitPhase === 'waiting' || undefined}
      aria-describedby={waitPhase === 'waiting' ? `${uid}-wait` : undefined}
      onClick={() => waitPhase !== 'waiting' && void inquire(inquireTarget.id, inquireTarget.label)}
    >
      {inquireTarget.label}
    </Button>
  )
  const beside = stop !== null && blocked && operate && !unsettledSend && (
    <span id={`${uid}-beside`} className={styles.sub}>
      {stop.beside}
    </span>
  )
  /** 会計済みの受付のすすめない送信は、区切り線の下に文とともに置く（14.9）。 */
  const apart = settled && sendButton !== false

  let visitNote: ReactNode = null
  if (cancelled) visitNote = <p>取り消された受付です。中途データは送れません。</p>
  else if (visitStop === 'cancelled') visitNote = <p>レセコンの受付は取消済みです。この受付の中途データは送れません。</p>
  else if (visitStop === 'unsettled')
    visitNote = <p>レセコンの受付の取消の結果が、まだ分かっていません。結果が分かるまで、中途データは送れません。レセコンにも手で入れないでください。</p>
  else if (visitByHand) visitNote = <p>この受付の来院は ZERO から送れないため、中途データも送れません（2 の知らせ）。</p>
  else if (missing) visitNote = <p>{ledger.state.mode === 'receipt_visit_link' ? 'レセコンの受付に結び付けると、中途データを送れます。' : '来院の送信が受理されると、中途データを送れます。'}</p>

  const patientBox = (
    <DialogPatient
      label="対象の患者："
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
      marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
    />
  )

  // 塗りの操作がこの面に出ているか。どのボタンを塗るかは、この部品と MedicalDataCorrection の条件が決めるので、描いた結果から数える（窓の中は数えない）
  const filled = useRef(false)
  useEffect(() => {
    const now = [...(document.getElementById(ids.title)?.closest('section')?.querySelectorAll('button[data-variant="primary"]') ?? [])].some((b) => b.closest('[role="dialog"]') === null)
    if (now === filled.current) return
    filled.current = now
    onFilled(now)
  })

  if (unread && !holding) return null
  const shownMessage = message === null ? null : unread ? (message.unreadText ?? null) : message.text

  return (
    <Panel
      title="3. 中途データ"
      level={3}
      headingId={ids.title}
      titleNote={
        <span className={styles.head}>
          {unread ? (
            <Mark kind="caution">状態を読めません</Mark>
          ) : state.attention ? (
            <Mark kind="caution">{state.text}</Mark>
          ) : (
            <StateLabel kind="plain">{state.text}</StateLabel>
          )}
          {!unread && changed !== null && <Mark kind="caution">{changedText(changed)}</Mark>}
          {!unread && stop !== null && !stop.onlyEmpty && <Mark kind="caution">{`送れない理由 ${stop.reasons.length}件`}</Mark>}
          {!unread && turn === 'first' && !missing && visitStop === null && <span className={styles.sub}>処方・病名・検査・栄養指導をまとめて1回で送ります</span>}
        </span>
      }
    >
      <div className={styles.section}>
        {!unread && md?.status === 'partial' && md.deletion === null && (
          <p>{md.partialRegistered.length === 1 ? 'レセコンで残りを入れてください。' : 'レセコンで、入っている部分を確かめてください。'}</p>
        )}
        {!unread && visitNote}
        {message !== null && shownMessage !== null && (
          <Notice kind={unread ? 'warning' : message.kind}>
            <span id={ids.message} tabIndex={-1} data-hold="">
              {shownMessage}
            </span>
          </Notice>
        )}
        {win !== null && !win.open && (
          <Notice kind="warning">
            {unknownText}
            {unread && unknownUnreadText}{' '}
            <Button id={ids.retry} variant={visitActionable ? 'normal' : 'primary'} data-hold="" aria-disabled={win.phase === 'sending' || undefined} onClick={() => void send(win)}>
              {retryLabel}
            </Button>
          </Notice>
        )}
        {showCaution && (
          <Notice kind="warning">
            <span tabIndex={-1} data-hold="">
              {caution.text}
            </span>
          </Notice>
        )}
        {!unread && view.kind === 'mismatch' && (
          <Notice kind="error">
            <span id={message === null ? ids.message : undefined} tabIndex={-1}>
              {mismatchText}
            </span>
          </Notice>
        )}
        {!unread && view.kind === 'error' && (
          <Notice kind="error">
            <span id={message === null ? ids.message : undefined} tabIndex={-1}>
              {view.text}
            </span>
          </Notice>
        )}
        {!unread && physician !== null && (
          <Notice kind="warning">
            <div className={styles.stop}>
              <p>{physician.text}</p>
              {physician.ending !== null && (
                <p>
                  {physician.ending.lead}
                  <strong>{physician.ending.strong}</strong>
                  {physician.ending.rest}
                </p>
              )}
            </div>
          </Notice>
        )}
        {/* 照らしで止まった知らせは、読み直しの前後で文が替わっても、同じ要素のまま残す（フォーカスを body に落とさない） */}
        {(heldText !== null || (!unread && stop !== null)) && (
          <Notice kind={heldText === null && stop?.onlyEmpty === true ? 'info' : 'warning'}>
            <div id={ids.stop} tabIndex={-1} className={styles.stop} data-hold={unread ? '' : undefined}>
              {heldText !== null ? (
                <StopBody text={heldText} />
              ) : (
                stop !== null && (
                  <>
                    {stop.lead !== null && (
                      <p>
                        <strong>{stop.lead}</strong>
                      </p>
                    )}
                    <ul className={styles.reasons}>
                      {stop.reasons.map((r) => (
                        <li key={r}>{r}</li>
                      ))}
                    </ul>
                    {stop.ending !== null && (
                      <p>
                        {stop.ending.lead}
                        <strong>{stop.ending.strong}</strong>
                        {stop.ending.rest}
                      </p>
                    )}
                  </>
                )
              )}
            </div>
          </Notice>
        )}
        {patientStop?.code === 'mismatch' && (heldText !== null || (!unread && stop !== null)) && <ZeroAddress address={patient.address} />}
        <MedicalDataCorrection
          encounterId={encounterId}
          patient={patient}
          encounter={encounter}
          md={md}
          deletionSubmissionId={ledger.medicalDataDeletion?.submissionId ?? null}
          changedAfterSubmission={changed}
          blockers={preview?.blockers ?? null}
          externalVisitRef={externalVisitRef}
          canOperate={canOperate}
          busy={busy || reading || inquiring || win !== null}
          unread={unread}
          primaryElsewhere={visitActionable || inquireButton !== false}
          onUnauthorized={onUnauthorized}
          onForbidden={onForbidden}
          onReload={onReload}
          onDeletionPending={setDeletionPending}
          rereading={rereading}
          settling={rereading || reading}
          seen={seen}
          unseen={view.kind === 'error' || view.kind === 'mismatch' || missing ? 'contents' : view.kind === 'ok' && seen === null ? 'version' : null}
          visitStopped={visitStop !== null}
          onContentsChanged={onContentsChanged}
          reloadToken={reloadToken}
          onStart={clearMessage}
          onUnsure={onCorrectionUnsure}
        />
        {!unread && !cancelled && (
          <div className={styles.ops}>
            {inquireButton}
            {!apart && (conflict && sendButton !== false ? <span className={styles.gap}>{sendButton}</span> : sendButton)}
            {!apart && beside}
            <span className={styles.reread}>
              {view.kind === 'ok' && <span className={styles.sub}>{view.at} 時点の内容</span>}
              <Button aria-disabled={busy || reading || opening || inquiring || undefined} onClick={() => !(busy || reading || opening || inquiring) && onReload()}>
                状態を読み直す
              </Button>
            </span>
          </div>
        )}
        {!unread && !cancelled && inquireButton !== false && <InquiryWaitNote id={`${uid}-wait`} wait={wait} phase={waitPhase} narrow={false} />}
        {!unread && apart && (
          <div className={styles.apart}>
            <span>{settledText}</span>
            {sendButton}
            {beside}
          </div>
        )}
        {!unread && opening && <p role="status">中途データの内容を読み直しています…</p>}
        {inquiring && <p role="status">照会しています…</p>}
        {!unread && !cancelled && view.kind === 'loading' && <p role="status">中途データの内容を読み込んでいます…</p>}
        {!unread && preview !== null && !missing && (
          <>
            <RequestsNotice text={requests} />
            <LabsNotSent preview={preview} entry={stop?.hold === true || visitStop !== null ? 'hold' : labEntry} />
            <h4 className={styles.contentsTitle}>{contentsTitle}</h4>
            <MedicalDataTable preview={preview} caption={contentsTitle} />
          </>
        )}
        {win !== null && win.open && (
          <Dialog title={titles[win.op]} onCancel={win.phase === 'sending' ? undefined : closeWindow} focusTitle>
            {patientBox}
            <DialogContext>
              <p className={styles.line}>
                {`対象の受付：${day} ${formatTime(encounter.acceptedAt)} 受付${today ? '（本日）' : ''}　${encounter.department.name}　担当 ${staffName(encounter.attendingPhysician)}　${statusLabels[encounter.status]}`}
              </p>
              <p className={styles.line}>{`レセコンの患者番号：${win.preview.externalPatientNumber ?? '読めません'}　レセコンの受付：${externalVisitRef ?? '読めません'}`}</p>
            </DialogContext>
            <DialogBody label="送る内容">
              <div className={styles.stack}>
                {settled && <p>{settledText}</p>}
                {win.op === 'replace' && <p>削除した中途データの代わりに、新しい中途データとして送ります。</p>}
                {(win.op === 'retry' || win.op === 'renew') && lastResult !== null && <p>{lastResult}</p>}
                {win.op === 'renew' && <p>前に送った後で内容が変わったため、今の内容を新しい中途データとして送ります。</p>}
                <p>
                  {`次の内容を、まとめて1回でレセコンへ送ります。処方 ${win.preview.drugs.length}行・病名 ${win.preview.diseases.length}件・検査 ${win.preview.labs.length}件・栄養指導 ${win.preview.nutrition.length}件。`}
                </p>
                <RequestsNotice text={requestsText(win.preview.nutritionRequestsAwaitingRecord, 'sendable')} />
                <LabsNotSent preview={win.preview} entry={labEntry} />
                <MedicalDataTable preview={win.preview} caption="送る内容" />
              </div>
            </DialogBody>
            {win.phase === 'sending' && <p role="status">送っています…（30秒ほどかかることがあります）</p>}
            {win.phase === 'unknown' && (
              <Notice kind="warning">
                <span id={ids.unknown} tabIndex={-1}>
                  {unknownText}
                </span>
              </Notice>
            )}
            <DialogActions
              cancel={
                <Button disabled={win.phase === 'sending'} onClick={closeWindow}>
                  やめる
                </Button>
              }
              action={
                <Button variant="heavy" disabled={win.phase === 'sending'} onClick={() => void send(win)}>
                  {win.phase === 'unknown' ? retryLabel : titles[win.op]}
                </Button>
              }
            />
          </Dialog>
        )}
      </div>
    </Panel>
  )
}
