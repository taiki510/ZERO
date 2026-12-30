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
import { fetchEncounter, receiptVisitStop, type EncounterDetail } from '../reception/api'
import { formatTime, visitBillingCell, visitKindLabels } from '../reception/format'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { dialogOpen, focusLost, reveal } from './focus'
import { guideOf, outcomeLabel } from './format'
import { MedicalDataSection } from './MedicalDataSection'
import { SettlementPanel } from './SettlementPanel'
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
  const [linkConfirm, setLinkConfirm] = useState<{ number: string; sending: boolean } | null>(null)
  const [linkMessage, setLinkMessage] = useState<Message | null>(null)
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
  const focused = useRef(false)
  /** 操作の結果が出た後に「次にすること」へフォーカスを置く頼み（数が増えたら、読み直しが終わってから置く）。 */
  const [focusRequest, setFocusRequest] = useState(0)
  const focusHandled = useRef(0)
  const requestFocus = useCallback(() => setFocusRequest((n) => n + 1), [])
  /** 操作を始めたときにフォーカスのあった所（押したボタンか入力の欄）。窓を閉じるとここへ戻る。結果の後は、ここから職員が動かしていないときだけ置き直す（UI-7-6）。 */
  const startedAt = useRef<Element | null>(null)
  const markStart = () => {
    startedAt.current = document.activeElement
  }
  /** 来院・対応づけの知らせ（左の面が送られていても、見える位置まで送る。UI-6-9）。 */
  const messageRef = useRef<HTMLDivElement>(null)
  const linkMessageRef = useRef<HTMLDivElement>(null)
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
      focusNext()
      reveal(messageRef.current ?? linkMessageRef.current)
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
  useEffect(() => {
    if (linkSending) linkSendingRef.current?.focus()
  }, [linkSending])

  const applyState = (next: BillingState) => {
    setLedger((l) => (l === null ? l : { ...l, state: next }))
  }

  // ---- 対応づけ（14.8節の 1） ----

  const openLinkConfirm = () => {
    setLinkMessage(null)
    const value = normalizeExternalNumber(numberInput)
    setNumberInput(value)
    if (!externalNumberPattern.test(value)) {
      setNumberError('半角の英数字（20文字まで）で入れてください')
      numberRef.current?.focus()
      return
    }
    setNumberError(null)
    markStart()
    setLinkConfirm({ number: value, sending: false })
  }

  const sendLink = async (number: string) => {
    setLinkConfirm({ number, sending: true })
    try {
      const r = await linkPatient(patient.patientId, number, patient.patientNumber)
      if (!alive.current) return
      setLinkConfirm(null)
      requestFocus()
      if (r.ok) {
        setLink(r.value)
        setNumberInput('')
        setLinkMessage({ kind: 'done', text: `レセコンの患者番号 ${number} を対応づけました（未確認）。` })
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'external-number-in-use') {
        setNumberError('この番号は、既に別の患者に対応づけられています。番号を確かめてください')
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
  const settle = (text: Message | null, readAgain: boolean) => {
    setConfirm(null)
    setPending(null)
    setMessage(text)
    requestFocus()
    if (readAgain) reload()
  }

  const sendConfirmed = async (c: Confirm) => {
    if (state === null) return
    const submissionId = state.submissionId
    setConfirm({ ...c, phase: 'sending' })
    const unknown = () => {
      if (!alive.current) return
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
      applyState(r.value)
      settle(null, true)
      return
    }
    const p = r.problem
    if (p.status === 503 && p.type === 'receipt-visit-list-unavailable') {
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
    if (state === null || state.submissionId === null || inquiring) return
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
        <Button ref={actionRef} variant="primary" disabled={busy} onClick={() => void runInquiry()}>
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
  const visitStop = state === null ? null : receiptVisitStop(state)

  const left = encounter === null || state === null || guide === null || statusText === null ? null : (
    <Panel title="来院と会計" titleHidden>
      <section aria-labelledby="billing-link-title" className={`${styles.part} ${styles.part1}`}>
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
              {link.verified ? '' : '（未確認：レセコンの患者情報とは照らしていません）'}　対応づけ：{staffName(link.linkedBy)} {monthDayTime(link.linkedAt)}
            </p>
            <p className={styles.sub}>番号の誤りに気づいたら、送信しないで管理者に知らせてください（付け替えは今の版ではできません）。</p>
          </>
        )}
        {linkMessage !== null && (
          <div ref={linkMessageRef}>
            <Notice kind={linkMessage.kind}>{linkMessage.text}</Notice>
          </div>
        )}
      </section>

      <section aria-labelledby="billing-state-title" className={`${styles.part} ${styles.part2}`}>
        <h3 id="billing-state-title">
          2. 来院：{statusText.attention ? <Mark kind="caution">{statusText.text}</Mark> : <StateLabel kind="plain">{statusText.text}</StateLabel>}
          {visitStop !== null && <span>{visitStop === 'cancelled' ? '（レセコンの受付は取消済み）' : '（レセコンの受付の取消の結果待ち）'}</span>}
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
        {(pending !== null || message !== null) && (
          <div ref={messageRef} className={styles.messages}>
            {pending !== null && <Notice kind="warning">{unknownText[pending.op]}</Notice>}
            {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
          </div>
        )}
        {actionButton !== null && <div className={styles.ops}>{actionButton}</div>}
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
              <p>レセコンの画面で、この番号の患者の氏名・生年月日がこの患者と同じかを見比べてください。</p>
              <p>対応づけた後は、今の版では付け替えられません。</p>
            </div>
          </DialogBody>
          {linkConfirm.sending && (
            <p role="status" ref={linkSendingRef} tabIndex={-1} className={styles.line}>
              対応づけています…
            </p>
          )}
          <DialogActions
            cancel={
              <Button disabled={linkConfirm.sending} onClick={() => setLinkConfirm(null)}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" disabled={linkConfirm.sending} onClick={() => void sendLink(linkConfirm.number)}>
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
                送る内容：レセコンの患者番号 <span className={styles.number}>{link.externalPatientNumber}</span>（未確認）／診療日 {formatDate(encounter.serviceDate)}／診療科 {encounter.department.name}
              </p>
              <p>
                担当医 {staffName(encounter.attendingPhysician)}／来院の種類 {visitKindLabels[encounter.visitKind]}／確定した記録：あり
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
