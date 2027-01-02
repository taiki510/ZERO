// 画面B：会計連携と、画面B2：対応づけ・送信・送り直しの確かめ（docs/specs/visit-flow.md 14.8節）。
// この画面は、開いた受付の encounterId と、その受付の患者（帯2と同じ患者）だけを要求に入れる（HZ-106）。
// 受付の患者と帯2の患者が違えば、何も出さない。別の患者を開いたら、この画面は閉じる（Workspace が閉じる）。
// 状態ごとに出す文と操作を一つに決める（14.8節の表。REQ-502 の2、REQ-503 の3）。「不明」には照会だけを出し、送り直しを出さない。
// 送信・送り直しの鍵（idempotencyKey・attemptKey）は、確かめの画面を開くたびに作り、結果が分かるまで作り直さない（新しい鍵で送り直す経路を作らない）。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
import { DocumentCountsLine, type DocumentCountsUse } from '../documents/DocumentCountsLine'
import { useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type ApiResult, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, formatDate, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDateOf, Mark, Notice, Panel, PatientNumber, StateLabel, TextField, ZeroLook } from '../ui'
import { fetchEncounter, parseInquiryWait, receiptVisitStop, type EncounterDetail } from '../reception/api'
import { formatTime, visitBillingCell, visitKindLabels } from '../reception/format'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { dialogOpen, focusLost, reveal } from './focus'
import { guideOf, outcomeLabel } from './format'
import { MedicalDataSection } from './MedicalDataSection'
import { InquiryWaitNote, StopBody, ZeroAddress } from './PatientCheck'
import { arrivedAfter, isHold, linkMismatchText, patientStopOf, sexComparable, visitStopForm, visitStopText, type PatientStop } from './patientCheck'
import { SettlementPanel } from './SettlementPanel'
import { useInquiryWait } from './useInquiryWait'
import styles from './BillingScreen.module.css'
import {
  externalNumberPattern,
  fetchLedger,
  fetchLink,
  inquire,
  linkPatient,
  normalizeExternalNumber,
  resend,
  sameDayEncounterOf,
  submit,
  type BillingState,
  type Ledger,
  type PatientLink,
} from './api'

const PERM = { operate: 'billing.operate' } as const

type Props = {
  /** 文書の件数の1行（読める職種だけ。documents.md 20.6 の2）。 */
  documents?: DocumentCountsUse | undefined
  encounterId: string
  /** 帯2で開いている患者（この画面の要求の patientId はこの患者）。 */
  patient: PatientDetail
  /** 患者を開いたときに選んだ開く理由（なければ null）。中途データの下見の読みに付ける（#1039）。 */
  accessReason: string | null
  onBack: () => void
  /** 同じ患者の別の受付の会計連携を開く（409 same-day-visit-already-submitted の［その受付の会計連携を開く］）。 */
  onOpenEncounter: (encounterId: string) => void
}

type Message = { kind: 'error' | 'warning' | 'done'; text: string }

/** 送信・送り直しの確かめ（画面B2）。key は開いたときに作り、結果が分かるまで変えない。 */
type Confirm = { op: 'send' | 'resend'; key: string; phase: 'confirm' | 'sending' | 'unknown' }

/**
 * 対応づけの確かめ（画面B2）。askSex は、サーバーが「性別を比べられない」と答えた後（確かめの欄を出す）。confirmed は確かめの欄（窓を開くたびに空）。
 * 最初の送信では、いつも印を付けない（先に「性別は比べられない」と決めてかからない。billing-link-m3-ui.md 15.2）。
 */
type LinkConfirm = { number: string; sending: boolean; askSex: boolean; confirmed: boolean }

/** 操作の結果の後に、フォーカスを置く所（next は「次にすること」の最初の操作）。 */
type FocusPlace = 'next' | 'message' | 'stop' | 'linkMessage'

type SameDay = { encounterId: string | null; acceptedAt: string | null }

const tokyoMonthDay = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', month: '2-digit', day: '2-digit' })

function monthDayTime(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  return `${tokyoMonthDay.format(d)} ${formatTime(iso)}`
}

const modeLabels = { send: '送信', inquire: '照会' } as const

/** 受付の日時（「2026/12/17 09:55 受付（本日）」）。日付は必ず出し、今日（医療機関の地域の日付）の受付だけ「（本日）」を添える（前の日の受付を今日のものと読ませない。HZ-106）。 */
function acceptedText(iso: string): string {
  const day = formatDateOf(iso)
  return `${day} ${formatTime(iso)} 受付${day === formatDateOf(new Date()) ? '（本日）' : ''}`
}

function newKey(): string {
  return crypto.randomUUID()
}

export function BillingScreen({ encounterId, patient, accessReason, onBack, onOpenEncounter, documents }: Props) {
  const statusLabels = useStatusLabels()
  const env = useContext(PatientsEnvContext)
  const canOperate = useHasPermission(PERM.operate)
  const [readEncounter, setEncounter] = useState<EncounterDetail | null>(null)
  /** 最後の読み直しが失敗した（readEncounter・ledger は前に読んだ値で、画面には出さない）。 */
  const [unread, setUnread] = useState(false)
  const encounter = unread ? null : readEncounter
  const [link, setLink] = useState<PatientLink | null>(null)
  const [ledger, setLedger] = useState<Ledger | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  /** 読み込みが（失敗も含めて）終わった回数。終わるたびに、落ちたフォーカスを見る。 */
  const [loadsEnded, setLoadsEnded] = useState(0)
  /** 台帳を読み終えた回数（中途データの下見を、台帳と一緒に読み直すため）。 */
  const [readCount, setReadCount] = useState(0)
  /** 来院の側に置く操作がなく、中途データの節へフォーカスを渡した回数（billing-link-m3-ui.md 14.11）。 */
  const [sectionFocus, setSectionFocus] = useState(0)
  const [message, setMessage] = useState<Message | null>(null)
  const [sameDay, setSameDay] = useState<SameDay | null>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  /** 結果が分からないまま閉じた送信・送り直し（同じ鍵で確かめ直すだけにする）。 */
  const [pending, setPending] = useState<Confirm | null>(null)
  /** 照会の鍵（結果が分かるまで同じ鍵で送り直す）。 */
  const inquiryKey = useRef<string | null>(null)
  const [inquiring, setInquiring] = useState(false)
  const [numberInput, setNumberInput] = useState('')
  const [numberError, setNumberError] = useState<string | null>(null)
  const [linkConfirm, setLinkConfirm] = useState<LinkConfirm | null>(null)
  const [linkMessage, setLinkMessage] = useState<Message | null>(null)
  /** 対応づけで患者が合わなかった答え（番号の欄の入力は残す。次に対応づけるまで出す）。 */
  const [linkMismatch, setLinkMismatch] = useState<PatientStop | null>(null)
  /** 来院の送信が、患者の照らしで止まった理由（15.3）。窓を開く・やめる・読み直す・503 では消さない。画面を離れると消える。 */
  const [visitStop, setVisitStop] = useState<PatientStop | null>(null)
  /** その送信が送り直しだったか（文の言い分けだけに使う）。 */
  const [stoppedResend, setStoppedResend] = useState(false)
  const alive = useRef(true)
  const seq = useRef(0)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const numberRef = useRef<HTMLInputElement>(null)
  const actionRef = useRef<HTMLButtonElement>(null)
  /** 読み込みの失敗の横の［状態を読み直す］。 */
  const reloadRef = useRef<HTMLButtonElement>(null)
  /** 確かめの画面の「送信しています…」「対応づけています…」と、結果が分からないときの文（押せる操作がない間・慎重に読ませたい間のフォーカスの置き場）。 */
  const sendingRef = useRef<HTMLParagraphElement>(null)
  const unknownRef = useRef<HTMLDivElement>(null)
  const linkSendingRef = useRef<HTMLParagraphElement>(null)
  const linkSexRef = useRef<HTMLDivElement>(null)
  const focused = useRef(false)
  /** 操作の結果が出た後に「次にすること」へフォーカスを置く頼み（数が増えたら、読み直しが終わってから置く）。 */
  const [focusRequest, setFocusRequest] = useState(0)
  const focusHandled = useRef(0)
  const focusPlace = useRef<FocusPlace>('next')
  const requestFocus = useCallback((place: FocusPlace = 'next') => {
    focusPlace.current = place
    setFocusRequest((n) => n + 1)
  }, [])
  /** 操作を始めたときにフォーカスのあった所（押したボタンか入力の欄）。窓を閉じるとここへ戻る。結果の後は、ここから職員が動かしていないときだけ置き直す（UI-7-6）。 */
  const startedAt = useRef<Element | null>(null)
  const markStart = () => {
    startedAt.current = document.activeElement
  }
  /** 来院・対応づけの知らせ（左の面が送られていても、見える位置まで送る。UI-6-9）。 */
  const messageRef = useRef<HTMLDivElement>(null)
  const linkMessageRef = useRef<HTMLDivElement>(null)
  /** 来院の知らせの文（フォーカスの置き場）と、照らしで止まった理由。 */
  const messageTextRef = useRef<HTMLDivElement>(null)
  const stopRef = useRef<HTMLDivElement>(null)
  /** 節1の全体（番号の欄・ボタン・知らせを同時に見せる。15.2）。 */
  const linkPartRef = useRef<HTMLElement>(null)
  /** 中途データの面に塗りの操作が出ているか（塗りは画面に1つ。会計の結果の確かめ直しの形を決める。VD-2-1）。 */
  const [medicalFilled, setMedicalFilled] = useState(false)

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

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

  /** 受付・対応・台帳を読み直す。後から頼んだ読み直しだけを当てる（古い内容で新しい内容を上書きしない）。読めなければ前の内容を出さない（中途データの結果が分からないときの注意と確かめ直しだけは残す。#1309・#1326）。 */
  const load = useCallback(async () => {
    const mine = ++seq.current
    try {
      const [e, l, g] = await Promise.all([fetchEncounter(encounterId), fetchLink(patient.patientId), fetchLedger(encounterId)])
      if (!alive.current || seq.current !== mine) return
      const failed = [e, l, g].find((x) => !x.ok)
      if (!e.ok || !l.ok || !g.ok) {
        setUnread(true)
        // 500 系は一時の失敗のことがある。開き直させると、結果が分からない送信の確かめ直し（同じ鍵）が失われる（HZ-107）
        setLoadError(
          failed !== undefined && !failed.ok && failed.problem.status >= 500
            ? '会計連携の状態を読み込めませんでした。少し待ってから、［状態を読み直す］を押してください。'
            : 'この受付の会計連携を開けませんでした。受付一覧から開き直してください。',
        )
        return
      }
      // 受付の患者が帯2の患者と違えば、何も出さない（取り違えを防ぐ。14.2節）。
      if (e.value.patientId !== patient.patientId) {
        setEncounter(null)
        setLedger(null)
        setLoadError('この受付は、開いている患者のものではありません。受付一覧から開き直してください。')
        return
      }
      setUnread(false)
      setEncounter(e.value)
      setLink(l.value)
      setLedger(g.value)
      setReadCount((n) => n + 1)
      setLoadError(null)
      // 送信の結果が分からないまま閉じていても、サーバーに送信があれば結果はサーバーの状態で分かる（同じ鍵で確かめ直す必要がない）。
      if (g.value.state.submissionId !== null) setPending((p) => (p?.op === 'send' ? null : p))
      // 照らしで止まった理由を捨てる：その後の送信が届いていた、番号の対応が替わった（15.3）。ほかの読み直しでは捨てない
      const status = g.value.state.status
      const number = l.value?.externalPatientNumber ?? null
      setVisitStop((v) => (v !== null && (arrivedAfter(v, status) || (v.code !== 'link-changed' && number !== null && number !== v.number)) ? null : v))
    } catch (error) {
      if (!alive.current || seq.current !== mine) return
      setUnread(true)
      const text = failure(error, '会計連携の状態を読み込めませんでした')
      setLoadError(text === '' ? null : text)
    } finally {
      if (alive.current && seq.current === mine) {
        setLoading(false)
        setLoadsEnded((n) => n + 1)
      }
    }
  }, [encounterId, patient.patientId, failure])

  /** 読み直す（読み込み中は操作を押せなくする）。 */
  const reload = useCallback(() => {
    setLoading(true)
    void load()
  }, [load])

  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  const state = ledger?.state ?? null
  const guide = encounter !== null && state !== null ? guideOf(encounter, link !== null, state, ledger?.visitLink ?? null) : null

  /**
   * 「次にすること」の最初の操作にフォーカスを置く（14.11節）。無ければ見出し。
   * 番号の入力の欄は、医事職員で・対応がなく・取り消されていない受付のときだけ出る。
   */
  const focusNext = useCallback(() => {
    if (!alive.current) return
    const input = numberRef.current
    const action = actionRef.current
    if (canOperate && input !== null && !input.disabled) input.focus()
    else if (canOperate && action !== null && !action.disabled) action.focus()
    else {
      // 来院の側に押せる操作がない：見出しに置き、中途データの節に渡す（下見を読み終えたら、主な操作か止まる理由へ移す）
      headingRef.current?.focus()
      setSectionFocus((n) => n + 1)
    }
  }, [canOperate])

  // 開いたときのフォーカス（14.11節）：「次にすること」の最初の操作。無ければ見出し。
  // guide は描き直すたびに作り直されるので、依存には「読めたか」だけを置く。置いた印は実際に置くときに付ける
  // （先に付けると、置く前の描き直しでタイマーが取り消されたとき、二度と置かれず body に残る）。
  const opened = encounter !== null && guide !== null
  useEffect(() => {
    if (focused.current || !opened) return
    // 患者を開いた直後の描画（帯2・前の画面のフォーカスの片付け）の後に移す（診察画面と同じ。ExamScreen）。
    const timer = window.setTimeout(() => {
      focused.current = true
      // 置く前に職員が確かめの窓を開いていたら、窓の中のフォーカスを後ろの画面へ奪わない（UI-7-6）
      if (!dialogOpen()) focusNext()
    }, 0)
    return () => window.clearTimeout(timer)
  }, [opened, focusNext])

  // 確かめの画面を閉じた後・照会の後・対応づけの後（UI-7-6）：開いた元のボタンは読み直しの間に押せなくなるか別の操作に替わるので、
  // 読み直しが終わってから、開いたときと同じ規則でフォーカスを置く（body に落としたままにしない）。
  useEffect(() => {
    if (focusRequest === focusHandled.current) return
    if (loading || inquiring || confirm !== null || linkConfirm !== null) return
    // ダイアログが閉じるときの「開く前の場所に戻す」の後に置く。頼みは実際に置くときに使い切る：置く前に次の読み直しが始まったら残し、終わってから置く（#1012 と同じ）。
    const timer = window.setTimeout(() => {
      focusHandled.current = focusRequest
      // 待つ間に中途データの確かめの窓を開いていたら、窓の後ろへ奪わない（#1330）。職員が別の所（［受付一覧に戻る］など）へ移っていても奪わない（#822）
      const active = document.activeElement
      if (dialogOpen() || !(focusLost() || active === startedAt.current || active === headingRef.current)) return
      const place = focusPlace.current
      focusPlace.current = 'next'
      const target = place === 'stop' ? stopRef.current : place === 'message' ? messageTextRef.current : place === 'linkMessage' ? linkMessageRef.current : null
      if (target === null) {
        focusNext()
        reveal(messageRef.current ?? linkMessageRef.current)
        return
      }
      // 止まった理由・「していません」と言い切る知らせは、次の操作より先に読ませる（15.2・15.3）
      target.focus()
      reveal(place === 'linkMessage' ? linkPartRef.current : target)
    }, 0)
    return () => window.clearTimeout(timer)
  }, [focusRequest, loading, inquiring, confirm, linkConfirm, focusNext])

  // 操作の結果の知らせは、面が送られていても見える位置まで送る（UI-6-9）
  useEffect(() => {
    if (message !== null || linkMessage !== null || pending !== null) reveal(messageRef.current ?? linkMessageRef.current)
  }, [message, linkMessage, pending])

  // 読み直しが失敗した・失敗から読み直せたときに、押したボタンや窓が消えて body に落ちたフォーカスを置き直す（UI-7-6。#1330）。
  // 中途データの節に残した注意があれば、先に節がそこへ置いている（子の効果が先に走る）。開いたときの置き場は、上の開いたときの効果が決める。
  const failed = loadError !== null
  const loadSeen = useRef({ loadsEnded, failed })
  useEffect(() => {
    const before = loadSeen.current
    if (loading || before.loadsEnded === loadsEnded) return
    loadSeen.current = { loadsEnded, failed }
    if (!(failed || before.failed) || !focusLost() || dialogOpen()) return
    if (failed) reloadRef.current?.focus()
    else if (focused.current) focusNext()
  }, [loading, loadsEnded, failed, focusNext])

  // 確かめの画面の中：送信の間は「送信しています…」、結果が分からないときはその文にフォーカスを置く（押せなくなったボタンに残さない。UI-7-6）。
  const confirmPhase = confirm?.phase ?? null
  useEffect(() => {
    if (confirmPhase === 'sending') sendingRef.current?.focus()
    else if (confirmPhase === 'unknown') unknownRef.current?.focus()
  }, [confirmPhase])
  const linkSending = linkConfirm?.sending ?? false
  const askingSex = linkConfirm !== null && linkConfirm.askSex && !linkConfirm.sending
  useEffect(() => {
    if (linkSending) linkSendingRef.current?.focus()
    else if (askingSex) linkSexRef.current?.focus()
  }, [linkSending, askingSex])

  // 照会を待つ間（15.4）：残りの秒がたつまで、［照会する］を押せない形にする
  const wait = state?.inquiryWait ?? null
  const waitPhase = useInquiryWait(wait)

  const applyState = (next: BillingState) => {
    setLedger((l) => (l === null ? l : { ...l, state: next }))
  }

  // ---- 対応づけ（14.8節の 1） ----

  const openLinkConfirm = () => {
    setLinkMessage(null)
    setLinkMismatch(null)
    const value = normalizeExternalNumber(numberInput)
    setNumberInput(value)
    if (!externalNumberPattern.test(value)) {
      setNumberError('半角の英数字（20文字まで）で入れてください')
      numberRef.current?.focus()
      return
    }
    setNumberError(null)
    markStart()
    setLinkConfirm({ number: value, sending: false, askSex: false, confirmed: false })
  }

  const sendLink = async (c: LinkConfirm) => {
    const { number } = c
    const sexConfirmed = c.askSex && c.confirmed
    setLinkConfirm({ ...c, sending: true })
    try {
      const r = await linkPatient(patient.patientId, number, patient.patientNumber, sexConfirmed)
      if (!alive.current) return
      if (!r.ok && r.problem.status === 409 && r.problem.type === 'receipt-patient-sex-not-comparable') {
        // 窓を閉じず、確かめの欄を出す（まだ対応づけていない）
        setLinkConfirm({ number, sending: false, askSex: true, confirmed: false })
        return
      }
      setLinkConfirm(null)
      if (!r.ok && r.problem.status === 409 && r.problem.type === 'receipt-patient-identity-mismatch') {
        setLinkMismatch(patientStopOf(r.problem.type, r.problem.body, number, false))
        requestFocus('linkMessage')
        return
      }
      if (!r.ok && r.problem.status === 503 && r.problem.type === 'receipt-patient-unavailable') {
        // この符号のときだけ「対応づけていません」と言い切る（ほかの 5xx は、対応ができていることがある）
        setLinkMessage({ kind: 'error', text: 'レセコンで患者を確かめられなかったため、対応づけていません。レセコンが動いているか確かめて、もう一度［対応づける…］を押してください。続くときは管理者に知らせてください。' })
        requestFocus('linkMessage')
        return
      }
      requestFocus()
      if (r.ok) {
        setLink(r.value)
        setNumberInput('')
        const recorded = r.value?.externalPatientNumber ?? number
        const result =
          r.value?.verification === 'matched'
            ? 'を対応づけました。氏名カナ・生年月日・性別が、レセコンの患者と合いました。'
            : sexConfirmed
              ? 'を対応づけました。性別は比べられなかったため、職員が確かめたことを記録しました。'
              : 'を対応づけました（未確認）。'
        setLinkMessage({
          kind: 'done',
          text: `レセコンの患者番号 ${recorded} ${result}${recorded === number ? '' : `入れた番号は ${number} ですが、レセコンの形の ${recorded} で記録しました。`}`,
        })
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'external-number-in-use') {
        setNumberError('この番号は、既に別の患者に対応づけられています（先頭の 0 や、大文字・小文字だけが違う番号も同じ番号とみなします）。番号を確かめてください。番号が正しいときは、管理者に知らせてください。')
      } else if (p.status === 409 && p.type === 'receipt-patient-not-found') {
        setNumberError('レセコンに、この番号の患者が見つかりません。番号を確かめてください。レセコンにまだ登録していない患者なら、先にレセコンで登録してください。')
      } else if (p.status === 409 && p.type === 'patient-number-mismatch') {
        setLinkMessage({ kind: 'error', text: '開いている患者と合いません。患者を開き直してください。' })
      } else if (p.status === 409 && p.type === 'patient-link-exists') {
        setLinkMessage({ kind: 'warning', text: '既に対応づけられています。' })
        reload()
      } else if (p.status === 400) {
        setNumberError('半角の英数字（20文字まで）で入れてください')
      } else if (p.status === 404) {
        setLinkMessage({ kind: 'error', text: 'この患者が見つかりませんでした。受付一覧から開き直してください。' })
      } else {
        setLinkMessage({ kind: 'error', text: '対応づけできたかどうか確かめられませんでした。状態を読み直しました。対応がなければ、もう一度［対応づける…］を押してください。' })
        reload()
      }
    } catch (error) {
      if (!alive.current) return
      setLinkConfirm(null)
      requestFocus()
      if (error instanceof NetworkError) {
        setLinkMessage({ kind: 'error', text: '対応づけできたかどうか確かめられませんでした。通信を確かめて、［状態を読み直す］で対応を確かめてください。' })
        return
      }
      const text = failure(error, '対応づけできませんでした')
      if (text !== '') setLinkMessage({ kind: 'error', text })
    }
  }

  // ---- 送信・送り直し（画面B2） ----

  const openConfirm = (op: 'send' | 'resend') => {
    setMessage(null)
    setLinkMessage(null)
    setSameDay(null)
    markStart()
    setConfirm({ op, key: newKey(), phase: 'confirm' })
  }

  /** 結果が分かった：鍵を捨てる。 */
  const settle = (text: Message | null, readAgain: boolean, place: FocusPlace = 'next') => {
    setConfirm(null)
    setPending(null)
    setMessage(text)
    requestFocus(place)
    if (readAgain) reload()
  }

  const sendConfirmed = async (c: Confirm) => {
    if (state === null) return
    const submissionId = state.submissionId
    /** 結果が分からない送信の確かめ直しか（最初の送信は届いているかもしれないので、「送っていません」と言い切らない。15.3）。 */
    const recheck = c.phase === 'unknown'
    setConfirm({ ...c, phase: 'sending' })
    const unknown = () => {
      if (!alive.current) return
      setVisitStop((v) => (v === null ? null : { ...v, sentAfter: true }))
      setConfirm({ ...c, phase: 'unknown' })
    }
    let r: ApiResult<BillingState>
    try {
      if (c.op === 'send') r = await submit(encounterId, patient.patientId, c.key)
      else if (submissionId !== null) r = await resend(submissionId, patient.patientId, encounterId, c.key)
      else {
        settle({ kind: 'error', text: '送り直す送信が見つかりませんでした。状態を読み直しました。' }, true)
        return
      }
    } catch (error) {
      if (!alive.current) return
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
        const text = failure(error, '送信できませんでした')
        setConfirm(null)
        requestFocus()
        if (text !== '') setMessage({ kind: 'error', text })
        return
      }
      // 応答が届かない・形が読めない：結果が分からない（同じ鍵で確かめ直す。6.5 の2・6.6）。
      unknown()
      return
    }
    if (!alive.current) return
    if (r.ok) {
      setVisitStop(null)
      applyState(r.value)
      settle(null, true)
      return
    }
    const p = r.problem
    if (!recheck && p.status === 503 && p.type === 'receipt-patient-unavailable') {
      settle({ kind: 'error', text: 'レセコンで患者を確かめられなかったため、来院を送っていません。レセコンが動いているか確かめて、もう一度送ってください。' }, false, 'message')
      return
    }
    const stopped = p.status === 409 ? patientStopOf(p.type, p.body, link?.externalPatientNumber ?? '', recheck) : null
    if (stopped !== null) {
      setVisitStop(stopped)
      setStoppedResend(c.op === 'resend')
      settle(null, true, 'stop')
      return
    }
    // 確かめ直しでは、レセコンの一覧を読めなくても最初の送信が届いたかは分からないまま（下の 5xx と同じに、同じ鍵の確かめ直しを残す）
    if (!recheck && p.status === 503 && p.type === 'receipt-visit-list-unavailable') {
      // 送る前の確かめで相手の一覧を読めなかった：何も書いていない（結果が分からない、ではない。billing-link-m3.md 6.1）。
      settle({ kind: 'error', text: 'レセコンから受付の一覧を読めなかったため、送りませんでした（何も登録していません）。レセコンが動いているか確かめて、もう一度押してください。' }, false)
      return
    }
    if (p.status >= 500) {
      unknown()
      return
    }
    if (p.status === 409) {
      switch (p.type) {
        case 'receipt-visit-exists-elsewhere':
          settle({
            kind: 'error',
            text:
              '要対応：レセコンに、この患者・この日・この診療科の受付が既にあります（ZERO から送ったものではありません。会計済みのものも含みます）。' +
              '二重に登録しないよう、送りませんでした（何も登録していません）。レセコンでその受付を確かめ、誤りなら取り消してから送り直してください。' +
              'レセコンの受付画面で受け付ける運用なら、管理者に設定を確かめてもらってください。',
          }, false)
          return
        case 'visit-registration-not-used':
          settle({ kind: 'warning', text: 'この受付はレセコンの受付に結び付けて扱うため、ZERO から来院を送りません。' }, true)
          return
        case 'no-finalized-record':
          settle({ kind: 'error', text: '確定した記録がないため、送れません。医師に記録の確定を頼んでください。' }, true)
          return
        case 'patient-link-missing':
          settle({ kind: 'error', text: 'レセコンの患者番号が対応づけられていないため、送れません（上の1）。' }, true)
          return
        // 医師・診療科の対応表（#427、billing-link-m3.md 6.5）。対応づけは管理者の操作なので、頼むよう出す。
        case 'physician-link-missing':
          settle({ kind: 'error', text: '担当医にレセコンの医師コードが対応づけられていないため、送れません。管理者に医師の対応づけを頼んでください。' }, true)
          return
        case 'department-link-missing':
          settle({ kind: 'error', text: '受付の診療科にレセコンの診療科コードが対応づけられていないため、送れません。管理者に診療科の対応づけを頼んでください。' }, true)
          return
        case 'legacy-submission':
          settle({ kind: 'error', text: 'この送信は医師・診療科の対応表より前の形のため、送り直せません。レセコンで直接確かめてください。' }, true)
          return
        case 'already-submitted':
          settle({ kind: 'warning', text: 'この受付は既に送信されています。状態を読み直しました。' }, true)
          return
        case 'encounter-cancelled':
          settle({ kind: 'error', text: 'この受付は取り消されています。' }, true)
          return
        case 'record-context-mismatch':
          settle({ kind: 'error', text: '開いている患者・受付と合いません。受付一覧から開き直してください。' }, false)
          return
        case 'inquiry-required':
          settle({ kind: 'warning', text: '先に照会が要ります。状態を読み直しました。' }, true)
          return
        case 'submission-in-progress':
          settle({ kind: 'warning', text: '送信中です。状態を読み直しました。' }, true)
          return
        case 'already-accepted':
          settle({ kind: 'warning', text: 'レセコンが既に受け付けています。状態を読み直しました。' }, true)
          return
        case 'same-day-visit-already-submitted': {
          settle(null, true)
          const other = sameDayEncounterOf(p.body)
          setSameDay({ encounterId: null, acceptedAt: null })
          if (other !== null) {
            // その受付を読んで受付時刻を文に入れる。同じ患者の受付と確かめられたときだけ、開く操作を置く（別の患者の受付を開く入口にしない）。
            void fetchEncounter(other)
              .then((e) => {
                if (alive.current && e.ok && e.value.patientId === patient.patientId) setSameDay({ encounterId: other, acceptedAt: e.value.acceptedAt })
              })
              .catch(() => undefined)
          }
          return
        }
        default:
          settle({ kind: 'error', text: '送れませんでした。状態を読み直しました。内容を確かめて、もう一度操作してください。' }, true)
          return
      }
    }
    if (p.status === 404) {
      settle({ kind: 'error', text: 'この受付が見つかりませんでした。受付一覧から開き直してください。' }, false)
      return
    }
    settle({ kind: 'error', text: '送れませんでした。状態を読み直しました。内容を確かめて、もう一度操作してください。' }, true)
  }

  const closeConfirm = () => {
    if (confirm === null || confirm.phase === 'sending') return
    // 結果が分からないまま閉じたときは、鍵を残す（画面に［送信されたか確かめる］を出す）。
    if (confirm.phase === 'unknown') {
      setPending(confirm)
      requestFocus()
    }
    setConfirm(null)
  }

  // ---- 照会（軽い。確かめの画面を出さない） ----

  const runInquiry = async () => {
    if (state === null || state.submissionId === null || inquiring || waitPhase === 'waiting') return
    const key = inquiryKey.current ?? newKey()
    inquiryKey.current = key
    markStart()
    setInquiring(true)
    setMessage(null)
    setLinkMessage(null)
    try {
      const r = await inquire(state.submissionId, patient.patientId, encounterId, key)
      if (!alive.current) return
      if (r.ok) {
        inquiryKey.current = null
        applyState(r.value)
        reload()
        return
      }
      const p = r.problem
      if (p.status >= 500) {
        setMessage({ kind: 'warning', text: '照会できたかどうか確かめられませんでした。少し待ってから、もう一度［照会する］を押してください（同じ照会としてもう一度送ります）。' })
        return
      }
      inquiryKey.current = null
      if (p.status === 409 && p.type === 'inquiry-too-early') {
        // 何も書かれていない。応答の待ちを当てて、待ちの形に戻す（画面の時計で早く押せても、サーバーが止める。15.4）
        const again = parseInquiryWait(p.body)
        setMessage({ kind: 'warning', text: again === null ? 'まだ照会していません。少し待ってから、もう一度［照会する］を押してください。' : `まだ照会していません。${formatTime(again.at)} ごろから照会できます。` })
        if (again === null) reload()
        else applyState({ ...state, inquiryWait: again })
        return
      }
      if (p.status === 409 && p.type === 'inquiry-not-needed') setMessage({ kind: 'warning', text: '結果が分かっているので、照会は要りません。状態を読み直しました。' })
      else if (p.status === 409 && p.type === 'submission-in-progress') setMessage({ kind: 'warning', text: '送信中です。状態を読み直しました。' })
      else if (p.status === 409 && p.type === 'legacy-submission') setMessage({ kind: 'error', text: 'この送信は医師・診療科の対応表より前の形のため、照会できません。レセコンで直接確かめてください。' })
      else if (p.status === 409 && p.type === 'visit-registration-not-used') setMessage({ kind: 'warning', text: 'この受付はレセコンの受付に結び付いているため、照会・送り直しはしません。' })
      else if (p.status === 409 && p.type === 'record-context-mismatch') {
        setMessage({ kind: 'error', text: '開いている患者・受付と合いません。受付一覧から開き直してください。' })
        return
      } else setMessage({ kind: 'error', text: '照会できませんでした。状態を読み直しました。' })
      reload()
    } catch (error) {
      if (!alive.current) return
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
        inquiryKey.current = null
        const text = failure(error, '照会できませんでした')
        if (text !== '') setMessage({ kind: 'error', text })
        return
      }
      // 応答が届かない・形が読めない：結果が分からない（送信と同じに、同じ鍵で確かめ直す。6.5 の2・6.6）。
      setMessage({ kind: 'warning', text: '照会できたかどうか確かめられませんでした。通信を確かめて、もう一度［照会する］を押してください（同じ照会としてもう一度送ります）。' })
    } finally {
      if (alive.current) {
        setInquiring(false)
        requestFocus()
      }
    }
  }

  // ---- 描く ----

  const heading = (
    // exam-header：見た目は持たない（CSS は BillingScreen.module.css）。通し試験（case01.e2e.ts）がこの名前で見出しの行を探すので残す（#666）
    <header className={`${styles.head} exam-header`}>
      <div className={styles.headLine}>
        <h1 id="billing-title" ref={headingRef} tabIndex={-1}>
          会計連携　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
        </h1>
        <Button onClick={onBack}>受付一覧に戻る</Button>
      </div>
      {encounter !== null && (
        <p>
          {acceptedText(encounter.acceptedAt)}　{encounter.department.name}　担当 {staffName(encounter.attendingPhysician)}　{visitKindLabels[encounter.visitKind]}　受付の状態：
          <strong>{statusLabels[encounter.status]}</strong>
        </p>
      )}
      {encounter !== null && ledger !== null && !canOperate && <p>この画面は見るだけです。対応づけ・送信・照会・送り直し・会計の結果の照会・会計済みは医事職員が行います。</p>}
    </header>
  )
  const header = (
    <>
      {heading}
      {documents !== undefined && <DocumentCountsLine use={documents} />}
    </>
  )

  const busy = loading || inquiring || confirm !== null || linkConfirm !== null
  /** 覚えた理由の後に送った分の結果が分からない間（「送っていません」と言い切らず、直接受け付ける案内も出さない。15.3。HZ-107）。 */
  const visitUnsure =
    visitStop !== null &&
    ((confirm !== null && confirm.phase !== 'confirm') || pending !== null || (visitStop.sentAfter && (state?.status === 'unknown' || state?.status === 'sending')))
  const stopForm = visitStop === null ? null : visitStopForm(visitStop, { unsure: visitUnsure, read: !loading && !unread, unread, notSubmitted: state?.status === 'not_submitted' })
  /** 番号の形が違って、レセコンで直接受け付けるよう案内しているか（節3にも、待っていても送れないことを出す）。 */
  const enterVisitByHand = visitStop?.code === 'not-canonical' && stopForm === 'now'
  const stopNotice = visitStop !== null && stopForm !== null && (
    <div className={styles.messages}>
      <Notice kind="warning">
        <div ref={stopRef} tabIndex={-1}>
          <StopBody text={visitStopText(visitStop, stopForm, stoppedResend)} />
        </div>
      </Notice>
      {visitStop.code === 'mismatch' && <ZeroAddress address={patient.address} />}
    </div>
  )
  /** 来院の側に今する操作がある（中途データの操作を主の形にしない。14.6）。 */
  const visitActionable = guide !== null && canOperate && (pending !== null || ((guide.action === 'send' || guide.action === 'resend') && !guide.actionDisabled) || guide.action === 'inquire')
  /**
   * 中途データの節（右の面）。台帳を読み直せなかったときも、同じ親（panes の中の右の面）の下に同じ key で置いて、作り直さない：結果が分からない送信の鍵と
   * 「手で入れないで」の知らせを失わせない（billing-link-m3-ui.md 14.5。#1309。HZ-107）。
   */
  const medicalSection = readEncounter !== null && ledger !== null && (
    <MedicalDataSection
      // 別の患者・別の受付では作り直す（前の下見・鍵・窓を持ち越さない。HZ-106）
      key={`${patient.patientId}:${encounterId}`}
      encounterId={encounterId}
      patient={patient}
      encounter={readEncounter}
      ledger={ledger}
      accessReason={accessReason}
      canOperate={canOperate}
      busy={busy}
      unread={unread}
      visitActionable={visitActionable}
      visitHold={isHold(visitStop)}
      visitByHand={enterVisitByHand}
      reloadToken={readCount}
      focusToken={sectionFocus}
      onUnauthorized={env.onUnauthorized}
      onForbidden={env.onForbidden}
      onReload={reload}
      onFilled={setMedicalFilled}
    />
  )

  const sameDayText = (s: SameDay): ReactNode => (
    <>
      要対応：同じ日・同じ診療科の別の受付{s.acceptedAt !== null ? `（${formatTime(s.acceptedAt)} 受付）` : ''}
      で、この患者の来院を既にレセコンへ送っています。この受付はレセコンで直接扱ってください（今の版では、同じ日・同じ診療科の2つ目の来院は送れません）。
    </>
  )
  const showSameDay = sameDay ?? (state !== null && state.status === 'not_submitted' && state.sameDayVisitSubmittedElsewhere ? { encounterId: null, acceptedAt: null } : null)

  let actionButton: ReactNode = null
  if (guide === null) actionButton = null
  else if (pending !== null) {
    actionButton = (
      <Button ref={actionRef} variant="primary" disabled={busy} onClick={() => {
          markStart()
          setConfirm(pending)
        }}>
        {pending.op === 'send' ? '送信されたか確かめる' : '送り直されたか確かめる'}
      </Button>
    )
  } else if (guide.action === 'reload') {
    actionButton = (
      <Button ref={actionRef} disabled={busy} onClick={reload}>
        状態を読み直す
      </Button>
    )
  } else if (canOperate && guide.action === 'send') {
    actionButton = (
      <Button ref={actionRef} variant="primary" disabled={busy || guide.actionDisabled} aria-describedby={guide.text !== null && pending === null ? 'billing-guide' : undefined} onClick={() => openConfirm('send')}>
        送信の内容を確かめる…
      </Button>
    )
  } else if (canOperate && guide.action === 'resend') {
    actionButton = (
      <Button ref={actionRef} variant="primary" disabled={busy} onClick={() => openConfirm('resend')}>
        送り直しの内容を確かめる…
      </Button>
    )
  } else if (canOperate && guide.action === 'inquire') {
    actionButton = (
      <>
        <Button
          ref={actionRef}
          variant="primary"
          disabled={busy}
          // 待つ間も、フォーカスを受ける押せない形にする（UI-7-9）。時刻になると、その場所のまま押せる形に替わる
          aria-disabled={waitPhase === 'waiting' || undefined}
          aria-describedby={waitPhase === 'waiting' ? 'billing-inquiry-wait' : undefined}
          onClick={() => void runInquiry()}
        >
          照会する
        </Button>
        {guide.secondary === 'resend' && (
          // 相違：重い方（送り直し）を間を空けて後ろに置く（billing-link-m3-ui.md 6.2、UI-2-6）。
          <span className={styles.apart}>
            <Button disabled={busy} onClick={() => openConfirm('resend')}>
              送り直しの内容を確かめる…
            </Button>
          </span>
        )}
      </>
    )
  }

  const unknownText = {
    send: '送信できたかどうか確かめられませんでした。［送信されたか確かめる］を押してください（同じ送信としてもう一度送ります。二重には送りません）。',
    resend: '送り直せたかどうか確かめられませんでした。［送り直されたか確かめる］を押してください（同じ送り直しとしてもう一度送ります。二重には送りません）。',
  } as const
  const statusText = encounter === null || state === null ? null : visitBillingCell({ status: encounter.status, billing: state })
  const receiptStop = state === null ? null : receiptVisitStop(state)

  const left = encounter === null || state === null || guide === null || statusText === null ? null : (
    <Panel title="来院と会計" titleHidden>
      <section ref={linkPartRef} aria-labelledby="billing-link-title" className={`${styles.part} ${styles.part1}`}>
        <h3 id="billing-link-title">1. レセコンの患者番号</h3>
        {link === null ? (
          canOperate && encounter.status !== 'cancelled' ? (
            <>
              <p>まだ対応づけていません。</p>
              <TextField
                label="レセコンの患者番号"
                hint="半角の英数字、20文字まで"
                error={numberError}
                numeric
                ref={numberRef}
                value={numberInput}
                maxLength={40}
                size={22}
                autoComplete="off"
                disabled={busy}
                onChange={(e) => {
                  setNumberInput(normalizeExternalNumber(e.target.value))
                  setNumberError(null)
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    e.preventDefault()
                    openLinkConfirm()
                  }
                }}
              />
              <div className={styles.ops}>
                <Button disabled={busy} onClick={openLinkConfirm}>
                  対応づける…
                </Button>
              </div>
            </>
          ) : (
            <p>まだ対応づけていません。</p>
          )
        ) : (
          <>
            <p>
              <span className={styles.externalNumber}>{link.externalPatientNumber}</span>
              {link.verification === 'matched' ? '（対応づけたときに、レセコンの患者と合うことを確かめました）' : '（未確認：対応づけたときは、レセコンの患者と照らし終えていません。送る前に照らします）'}　対応づけ：{staffName(link.linkedBy)} {monthDayTime(link.linkedAt)}
            </p>
            <p className={styles.sub}>番号の誤りに気づいたら、送信しないで管理者に知らせてください（付け替えは今の版ではできません）。</p>
          </>
        )}
        {linkMessage !== null && (
          <div ref={linkMessageRef} tabIndex={-1}>
            <Notice kind={linkMessage.kind}>{linkMessage.text}</Notice>
          </div>
        )}
        {linkMismatch !== null && link === null && (
          <div className={styles.messages}>
            <Notice kind="warning">
              <div ref={linkMessageRef} tabIndex={-1}>
                <StopBody text={linkMismatchText(linkMismatch)} />
              </div>
            </Notice>
            <ZeroAddress address={patient.address} />
          </div>
        )}
      </section>

      <section aria-labelledby="billing-state-title" className={`${styles.part} ${styles.part2}`}>
        <h3 id="billing-state-title">
          2. 来院：{statusText.attention ? <Mark kind="caution">{statusText.text}</Mark> : <StateLabel kind="plain">{statusText.text}</StateLabel>}
          {receiptStop !== null && <span>{receiptStop === 'cancelled' ? '（レセコンの受付は取消済み）' : '（レセコンの受付の取消の結果待ち）'}</span>}
        </h3>
        {/* 結果の分からない送信・送り直しがあるときは、操作は［…確かめる］だけなので、状態の文（「送り直せます」など）を出さず下の注意の文だけにする。 */}
        {guide.text !== null &&
          pending === null &&
          (guide.attention ? (
            <Notice kind="warning">
              <p id="billing-guide">{guide.text}</p>
            </Notice>
          ) : (
            <p id="billing-guide">{guide.text}</p>
          ))}
        {showSameDay !== null && (
          <Notice kind="warning">
            <p>{sameDayText(showSameDay)}</p>
            {showSameDay.encounterId !== null && <Button onClick={() => onOpenEncounter(showSameDay.encounterId!)}>その受付の会計連携を開く</Button>}
          </Notice>
        )}
        {inquiring && <p role="status">照会しています…</p>}
        {stopNotice}
        {(pending !== null || message !== null) && (
          <div ref={messageRef} className={styles.messages}>
            {pending !== null && <Notice kind="warning">{unknownText[pending.op]}</Notice>}
            {message !== null && (
              <Notice kind={message.kind}>
                <div ref={messageTextRef} tabIndex={-1}>
                  {message.text}
                </div>
              </Notice>
            )}
          </div>
        )}
        {actionButton !== null && <div className={styles.ops}>{actionButton}</div>}
        {/* 時刻の前も後も、照会しても分からなかった後も残す（時刻で終わる文は、過ぎたら入れてよいと読める。15.4。HZ-107）。既に別の受付に結び付いている「不明」は照会で片付かないので除く */}
        {state.status === 'unknown' && state.unknownCause !== 'encounter_already_linked' && encounter.status !== 'cancelled' && (
          <p>
            <strong>照会で結果が分かるまで、レセコンに手で入れないでください。</strong>
          </p>
        )}
        {guide.action === 'inquire' && pending === null && canOperate && <InquiryWaitNote id="billing-inquiry-wait" wait={wait} phase={waitPhase} narrow />}
      </section>

      <SettlementPanel
        encounter={encounter}
        patient={patient}
        linked={ledger?.visitLink !== null && ledger?.visitLink !== undefined}
        primaryElsewhere={visitActionable || medicalFilled}
        className={`${styles.part} ${styles.part4}`}
        onEncounterChanged={reload}
        onUnauthorized={env.onUnauthorized}
        onForbidden={env.onForbidden}
      />

      <section aria-labelledby="billing-ledger-title" className={`${styles.part} ${styles.part5}`}>
        <h3 id="billing-ledger-title">5. 来院の送信の記録</h3>
        {ledger !== null && ledger.attempts.length === 0 ? (
          <p>まだ送信していません。</p>
        ) : (
          <div className={styles.records}>
            <table className={styles.ledger}>
              <caption className="visually-hidden">この受付の送信と照会の記録（番号の順）</caption>
              <thead>
                <tr>
                  <th scope="col">番号</th>
                  <th scope="col">種類</th>
                  <th scope="col">開始</th>
                  <th scope="col">終了</th>
                  <th scope="col">結果</th>
                  <th scope="col">レセコンの符号</th>
                </tr>
              </thead>
              <tbody>
                {[...(ledger?.attempts ?? [])]
                  .sort((a, b) => a.attemptNumber - b.attemptNumber)
                  .map((a) => (
                    <tr key={a.attemptNumber}>
                      <td>{a.attemptNumber}</td>
                      <td>{modeLabels[a.mode]}</td>
                      <td>{formatTime(a.startedAt)}</td>
                      <td>{a.finishedAt === null ? '―' : formatTime(a.finishedAt)}</td>
                      <td>{outcomeLabel(a)}</td>
                      <td className={styles.number}>{a.errorCode ?? '―'}</td>
                    </tr>
                  ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </Panel>
  )

  const patientBox = (label?: string) => (
    <DialogPatient
      label={label ?? '対象の患者：'}
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
      marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
    />
  )
  const contextLine = encounter !== null && (
    <DialogContext>
      <p className={styles.line}>
        対象の受付：{acceptedText(encounter.acceptedAt)}　{encounter.department.name}　担当 {staffName(encounter.attendingPhysician)}　{statusLabels[encounter.status]}
      </p>
    </DialogContext>
  )

  // 台帳を読み直せない間は、窓も出さない（前に読んだ状態を見て、対応づけ・送信をさせない）。
  const dialogs = left !== null && encounter !== null && state !== null && (
    <>
      {linkConfirm !== null && (
        <Dialog title="レセコンの患者番号を対応づける" onCancel={linkConfirm.sending ? undefined : () => setLinkConfirm(null)}>
          {patientBox('ZERO の患者：')}
          <DialogBody label="対応づける番号">
            <div className={styles.stack}>
              <p>
                レセコンの患者番号：<span className={styles.numberLarge}>{linkConfirm.number}</span>
              </p>
              <p>住所（ZERO）：{patient.address === null || patient.address.trim() === '' ? '（登録なし）' : patient.address}</p>
              {!linkConfirm.askSex && (
                <p>
                  レセコンの画面で、この番号の患者の氏名（漢字）と住所が、この患者と同じかを見比べてください。
                  {sexComparable(patient.sex)
                    ? '氏名カナ・生年月日・性別は、ZERO がレセコンと照らします。'
                    : '氏名カナ・生年月日は、ZERO がレセコンと照らします。性別は比べられないので、レセコンの画面で見てください。'}
                </p>
              )}
              <p>対応づけた後は、今の版では付け替えられません。</p>
              {linkConfirm.askSex && (
                <>
                  <div ref={linkSexRef} tabIndex={-1}>
                    <Notice kind="warning">
                      氏名カナと生年月日は合いましたが、性別を比べられませんでした（性別が「不明」か「その他」の患者、またはレセコンに性別がない患者です）。まだ対応づけていません。
                    </Notice>
                  </div>
                  <label className={styles.check}>
                    <input type="checkbox" checked={linkConfirm.confirmed} disabled={linkConfirm.sending} onChange={(e) => setLinkConfirm({ ...linkConfirm, confirmed: e.target.checked })} />
                    <span>
                      レセコンの画面で {linkConfirm.number} の患者の氏名（漢字）・住所・性別を見て、この患者（{patient.name}　<PatientNumber value={patient.patientNumber} />）と同じ人であることを確かめました*
                    </span>
                  </label>
                </>
              )}
            </div>
          </DialogBody>
          {linkConfirm.sending && (
            <p role="status" ref={linkSendingRef} tabIndex={-1} className={styles.line}>
              レセコンの患者と照らして、対応づけています…（30秒ほどかかることがあります）
            </p>
          )}
          <DialogActions
            cancel={
              <Button disabled={linkConfirm.sending} onClick={() => setLinkConfirm(null)}>
                やめる
              </Button>
            }
            action={
              <Button
                variant="heavy"
                disabled={linkConfirm.sending || (linkConfirm.askSex && !linkConfirm.confirmed)}
                disabledReason={linkConfirm.sending ? undefined : '確かめの欄を入れると押せます。'}
                onClick={() => void sendLink(linkConfirm)}
              >
                対応づける
              </Button>
            }
          />
        </Dialog>
      )}

      {confirm !== null && link !== null && (
        <Dialog title={confirm.op === 'send' ? '会計連携に送信する' : '会計連携に送り直す'} onCancel={confirm.phase === 'sending' ? undefined : closeConfirm}>
          {patientBox()}
          {contextLine}
          <DialogBody label="送る内容">
            <div className={styles.stack}>
              <p>
                送る内容：レセコンの患者番号 <span className={styles.number}>{link.externalPatientNumber}</span>
                {link.verification === 'matched' ? '' : '（未確認）'}／診療日 {formatDate(encounter.serviceDate)}／診療科 {encounter.department.name}
              </p>
              <p>
                担当医 {staffName(encounter.attendingPhysician)}／来院の種類 {visitKindLabels[encounter.visitKind]}／確定した記録：あり
              </p>
              <p>
                {sexComparable(patient.sex)
                  ? '送る前に、氏名カナ・生年月日・性別をレセコンの患者と照らします。違えば送りません。'
                  : '送る前に、氏名カナ・生年月日をレセコンの患者と照らします（性別は比べられません）。違えば送りません。'}
              </p>
              {confirm.op === 'resend' && state.lastAttempt !== null && (
                <p>
                  前回の結果：{outcomeLabel(state.lastAttempt)}
                  {state.lastAttempt.errorCode !== null ? `（符号 ${state.lastAttempt.errorCode}）` : ''} {formatTime(state.lastAttempt.finishedAt ?? state.lastAttempt.startedAt)}。前回と同じ内容を送ります。
                </p>
              )}
            </div>
          </DialogBody>
          {confirm.phase === 'sending' && (
            <p role="status" ref={sendingRef} tabIndex={-1} className={styles.line}>
              送信しています…（30秒ほどかかることがあります）
            </p>
          )}
          {confirm.phase === 'unknown' && (
            <div ref={unknownRef} tabIndex={-1}>
              <Notice kind="warning">{unknownText[confirm.op]}</Notice>
            </div>
          )}
          <DialogActions
            cancel={
              <Button disabled={confirm.phase === 'sending'} onClick={closeConfirm}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" disabled={confirm.phase === 'sending'} onClick={() => void sendConfirmed(confirm)}>
                {confirm.phase === 'unknown'
                  ? confirm.op === 'send'
                    ? '送信されたか確かめる'
                    : '送り直されたか確かめる'
                  : confirm.op === 'send'
                    ? '送信する'
                    : '送り直す'}
              </Button>
            }
          />
        </Dialog>
      )}
    </>
  )

  return (
    <section aria-labelledby="billing-title" className={`${styles.screen} billing-screen`}>
      <ZeroLook>
        {header}
        {/* 読み込み中・失敗は見出しの下に出し、左の面は出さない（前に読んだ状態を今のものと読ませない）。右の面は、残す注意と確かめ直しがあるときだけ残る（#1309・#1330） */}
        {left === null && (
          <div className={styles.loadState}>
            {loadError !== null ? (
              <>
                <Notice kind="error">{loadError}</Notice>
                <Button ref={reloadRef} onClick={reload} disabled={loading}>
                  状態を読み直す
                </Button>
              </>
            ) : (
              <p role="status">会計連携の状態を読み込んでいます…</p>
            )}
            {/* 照らしで止まった理由は、台帳を読み直せない間も残す（「レセコンにも入れないで」を失わせない。15.3。HZ-106・HZ-107） */}
            {unread && visitStop !== null && (isHold(visitStop) || visitStop.recheck) && (
              <section aria-labelledby="billing-stop-title" className={styles.messages}>
                <h3 id="billing-stop-title">
                  2. 来院：<Mark kind="caution">状態を読めません</Mark>
                </h3>
                {stopNotice}
              </section>
            )}
          </div>
        )}
        <div className={left === null ? `${styles.panes} ${styles.single}` : styles.panes}>
          {left !== null && (
            <div key="left" className={`${styles.pane} ${styles.left}`}>
              {left}
            </div>
          )}
          <div key="right" className={`${styles.pane} ${styles.right}`}>
            {medicalSection}
          </div>
        </div>
        {dialogs}
      </ZeroLook>
    </section>
  )
}
