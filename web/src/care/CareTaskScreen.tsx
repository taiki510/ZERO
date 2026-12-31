// 画面K2：継続管理の作業の詳細（docs/specs/care-followup.md 12.5〜12.8）。
// 患者の取り違えの守り（HZ-006・HZ-007）：開くたびに内容を消して読み直し、読みは「開いた回」の印で、最後に頼んだものだけを当てる。
// 応答の作業の ID・患者の鍵が頼んだものと違えば中身を出さない。書き込みの本文の patientKey と expectedVersion は、いま描いている応答から取る。
// 本体の「開いている患者」（帯2）とは別の物なので、この画面に入るときに本体の患者は閉じてあり、作業の患者は上の動かない枠に出す（12.2 の案C）。
// 置き場（#825 の画面の設計 3節）：①作業の患者 ②見出しの行 ③知らせ は動かず、④の区画だけがスクロールし、⑤操作の帯は下に留まる。
import { useCallback, useContext, useEffect, useId, useMemo, useRef, useState, type RefObject } from 'react'
import { parseDateInput, parseTimeInput } from '../appointments/format'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { useReportUnsaved } from '../shell/unsaved'
import { Button, Mark, Notice, Panel, TextArea, TextField, ZeroLook } from '../ui'
import { assignTask, fetchStaffCandidates, fetchTask, recordContact, type CarePatient, type ContactEntry, type PatientKey, type StaffCandidate, type TaskDetail } from './api'
import { AssignDialog, CancelDialog, CloseDialog, RetractDialog } from './CareTaskDialogs'
import type { OpenTaskRequest } from './CareListScreen'
import styles from './CareTask.module.css'
import { kindLabel, LAB_KIND, ownerText, taskHeading } from './labFollowUp'
import { BeforeContact, LabOrders, LabMark } from './LabSections'
import { visitMarkText, type VisitConditions } from './nextVisitGuide'
import { NextVisitSection, NutritionHandoff } from './NextVisitSection'
import {
  appointmentStatusLabel,
  appointmentWhen,
  birthText,
  cancelReasonLabel,
  genderLabel,
  methodLabel,
  outcomeLabel,
  resultLabel,
  slashDate,
  sourceStateText,
  staffText,
  tokyoDateTime,
  tokyoParts,
  UNKNOWN_SOURCE,
  unreadableText,
  patientIdText,
} from './text'
import { describeFailure, networkFailure, type FailureHandling } from './writeFailure'

type Props = {
  taskId: string
  /** 作業の種類（開く前から分かっているとき。読み込み中の見出しに使う）。 */
  kind: string | null
  /** 同じ患者のもう一方の作業から替えて開いたか（12.4）。 */
  switched: boolean
  /** 照合できなかった結果の一覧から［作業に戻る］で開き直したか（押したボタンが消えるので、見出しにフォーカスを置く。UI-7-6）。 */
  returned: boolean
  /** 対応済みにした後の拾い直しの日数を使っているか。 */
  repickAfterClose: boolean
  /** 本体の［検査結果］を開ける職種か・検査の指示の中身を見られる職種か（連絡する前に確かめることの文。12.4）。 */
  canReadLabResults: boolean
  canReadLabOrders: boolean
  /** 受診中断の条件を使っているかの、条件の表示から分かること（閉じる・取り消す・誤記の印の窓の文に使う）。 */
  visitConditions: VisitConditions
  /** 本体の診察の予約を見られる職種か・診察の予約を取れず栄養指導の予約だけを取れる職種か（予約への案内を出し分ける。next-visit-follow-up.md 12.2）。 */
  canViewAppointments: boolean
  booksNutritionOnly: boolean
  onOpenTask: (request: OpenTaskRequest) => void
  /** 一覧の行の患者の鍵（一覧から開いたとき）。応答の患者がこれと違えば中身を出さない（12.5 の4）。 */
  expectedKey: PatientKey | null
  /** 一覧の中で判定した「同じ読みの患者」。null は判定していない（K1 を通らずに開いた）。 */
  sameKana: boolean | null
  /** 前に開いていた作業の患者（替わったら知らせる。12.5 の5）。 */
  previousKey: PatientKey | null
  sourceKind: string | null
  canHandle: boolean
  canManageEnrollment: boolean
  onBack: () => void
  /** ［本体で患者を開く］：患者を探す画面を、患者IDを入れて検索した状態で開く（12.2）。 */
  onOpenInMain: ((patientNumber: string) => void) | null
  /** ［照合できなかった結果を開く］：作業の患者（探す相手）を一覧に渡して開く。一覧を開けない職種は null。 */
  onOpenUnmatched: ((patient: CarePatient) => void) | null
  /** 作業の患者を確かめた（見出しに出した）。 */
  onPatientShown: (key: PatientKey) => void
  /** 連絡の記録に、記録し終えていない入力があるか（なければ null。UI-3-8。#1386）。 */
  onContactInput?: (input: ContactInput | null) => void
}

/** who：入力を失う作業の患者（「○○さん」。氏名を読めなければ患者ID）。unclear：送ったが、記録できたか分かっていない。 */
export type ContactInput = { readonly who: string; readonly unclear: boolean }

type View = { kind: 'loading' } | { kind: 'ok'; detail: TaskDetail } | { kind: 'mismatch' } | { kind: 'notFound' } | { kind: 'failed' }

type DialogState = null | { kind: 'assign'; candidates: readonly StaffCandidate[] } | { kind: 'retract'; attempt: ContactEntry } | { kind: 'close' } | { kind: 'cancel' }

const sameKey = (a: PatientKey, b: PatientKey) => a.system === b.system && a.value === b.value

const methods = [
  { code: 'phone', label: '電話' },
  { code: 'letter', label: '郵送' },
  { code: 'in_person', label: '対面' },
  { code: 'other', label: 'その他の方法' },
] as const
const results = [
  { code: 'reached', label: 'つながった' },
  { code: 'not_reached', label: 'つながらない' },
  { code: 'message_left', label: '伝言を残した' },
  { code: 'wrong_number', label: '番号が違う' },
  { code: 'other', label: 'その他' },
] as const

/** checkedAt：未来の日時の確かめに使う「いま」（欄を変えたときに取る。描画の中で時計を読まない）。 */
type ContactFields = { /** 欄の文字（2026/12/22・17:12）。 */ date: string; time: string; method: string; result: string | null; note: string }
/** initial：書式を開いたときの値。who・unclear は ContactInput と同じ。 */
type ContactForm = ContactFields & ContactInput & { requestId: string; checkedAt: number; initial: ContactFields }

function newContactForm(who: string): ContactForm {
  const now = tokyoParts(new Date().toISOString())
  const initial: ContactFields = { date: now === null ? '' : slashDate(now.date), time: now?.time ?? '', method: 'phone', result: null, note: '' }
  return { ...initial, initial, who, unclear: false, requestId: crypto.randomUUID(), checkedAt: Date.now() }
}

const contactTouched = (f: ContactForm) => f.date !== f.initial.date || f.time !== f.initial.time || f.method !== f.initial.method || f.result !== f.initial.result || f.note !== f.initial.note

/** 離れる前の確かめに出す、作業の患者の呼び方。 */
const contactWho = (p: CarePatient) => (p.readable && p.name !== null ? `${p.name}さん` : `患者ID ${patientIdText(p.patientKey)} の患者`)

/** 日本時間の日付と時刻の欄を、オフセットつきの日時にする。どちらかを読めなければ null。 */
function attemptedAtOf(form: ContactForm): string | null {
  const date = parseDateInput(form.date)
  const time = parseTimeInput(form.time)
  return date === null || time === null ? null : `${date}T${time}:00+09:00`
}

/** フォーカスを移してよいか：押したボタンか body にあるとき（または、いま消した欄にあったとき）だけ。ほかへ移っていたら奪わない（UI-7-6）。 */
const focusFree = (from: HTMLElement | null) => {
  const active = document.activeElement
  return active === null || active === document.body || active === from || (from !== null && from.contains(active))
}

export function CareTaskScreen({ taskId, kind, switched, returned, repickAfterClose, canReadLabResults, canReadLabOrders, visitConditions, canViewAppointments, booksNutritionOnly, onOpenTask, expectedKey, sameKana, previousKey, sourceKind, canHandle, canManageEnrollment, onBack, onOpenInMain, onOpenUnmatched, onPatientShown, onContactInput }: Props) {
  const env = useContext(PatientsEnvContext)
  const [view, setView] = useState<View>({ kind: 'loading' })
  const [notice, setNotice] = useState<{ kind: 'done' | 'error' | 'warning'; text: string } | null>(null)
  const [changed, setChanged] = useState<string | null>(null)
  /** 同じ患者のもう一方の作業に替わった知らせ（患者は同じなので、患者の枠は太くしない。12.4）。 */
  const [replaced, setReplaced] = useState<string | null>(null)
  const [contact, setContact] = useState<ContactForm | null>(null)
  /** 送って応答を待つ間は、入力を変えられない（待つ間に書いたものが、記録された後に知らせなしに消えないように。UI-5-10 の(3)、#1492、HZ-110）。 */
  const [contactSending, setContactSending] = useState(false)
  /** 書いている間に作業が閉じられて、記録できなくなった連絡。中身を、職員が閉じるまで見せる（#1492、HZ-110）。 */
  const [lostContact, setLostContact] = useState<ContactForm | null>(null)
  const lostContactNote = useRef<HTMLDivElement>(null)
  /** サーバーが未来の日時として断った（端末の時計が進んでいるとき）。日か時刻を直すまで欄に出す。 */
  const [contactRefusedAsFuture, setContactRefusedAsFuture] = useState(false)
  /** 欄を離れたときに読めなかったか。読める値に直したら誤りは消える。 */
  const [contactWrong, setContactWrong] = useState({ date: false, time: false })
  const [dialog, setDialog] = useState<DialogState>(null)
  /** ダイアログを開いたボタン（閉じたらフォーカスを戻す。UI-7-6）。 */
  const opener = useRef<HTMLElement | null>(null)
  /** K2 の見出し。戻す先のボタンが無くなったときのフォーカスの置き場（UI-7-6）。 */
  const heading = useRef<HTMLHeadingElement>(null)
  const futureId = useId()
  /** 「次回の目安」の節の見出し。節の［読み直す］が読めて消えたときのフォーカスの置き場。 */
  const guideHeading = useRef<HTMLHeadingElement>(null)
  /** ③の知らせの包み。操作の結果でボタンや書式が消えるときのフォーカスの置き場。 */
  const notices = useRef<HTMLDivElement>(null)
  /** フォーカスのあるボタンと、読み直しでそれが消えたときに移す先（誤記の印・閉じる・取り消すは画面の見出し。節の［読み直す］は節の見出し）。 */
  const returnedTo = useRef<{ el: HTMLElement; to: RefObject<HTMLElement | null> } | null>(null)
  /** 次の知らせが出たら、フォーカスをその知らせに移す（値は、押したボタンか、消える書式）。 */
  const toNotice = useRef<HTMLElement | null>(null)
  const dialogNow = useRef<DialogState>(null)
  const openDialog = (state: DialogState, from: HTMLElement) => {
    opener.current = from
    returnedTo.current = null
    setDialog(state)
  }
  useEffect(() => {
    dialogNow.current = dialog
    if (dialog !== null) return
    const el = opener.current
    opener.current = null
    if (el === null) return
    if (el.isConnected) {
      el.focus()
      returnedTo.current = { el, to: heading }
    } else heading.current?.focus()
  }, [dialog])
  const readSeq = useRef(0)
  /** この画面がまだ出ているか。外れた後（一覧に戻って別の作業を開いた後など）に届いた読みの応答は、本体の状態（前に見た作業の患者）にも当てない（HZ-007）。 */
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const announced = useRef(false)
  /** 確かめた作業の患者の鍵（最初の読みで決め、以後の読み直しでも照らす）。 */
  const verifiedKey = useRef<PatientKey | null>(expectedKey)
  const contactInFlight = useRef(false)
  const firstContactField = useRef<HTMLInputElement>(null)
  const contactButton = useRef<HTMLButtonElement>(null)
  const contactForm = useRef<HTMLFieldSetElement>(null)
  const contactActions = useRef<HTMLDivElement>(null)
  /** 記録に失敗した知らせが③に出て④が低くなった後も、［記録する］とメモが見えるように送る。 */
  const showContactActions = useRef(false)

  const handleThrown = useCallback(
    (e: unknown): boolean => {
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return true
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return true
      }
      return false
    },
    [env],
  )

  /** 作業を読む。reset なら内容を消してから読む（開いたとき・［読み直す］）。最後に頼んだ読みの応答だけを当てる（成功も失敗も）。 */
  const load = useCallback(
    async (reset: boolean) => {
      const mine = ++readSeq.current
      if (reset) setView({ kind: 'loading' })
      let r: ApiResult<TaskDetail>
      try {
        r = await fetchTask(taskId)
      } catch (e) {
        if (readSeq.current !== mine || !alive.current) return
        if (!handleThrown(e)) setView({ kind: 'failed' })
        return
      }
      if (readSeq.current !== mine || !alive.current) return
      if (!r.ok) {
        setView(r.problem.status === 404 ? { kind: 'notFound' } : { kind: 'failed' })
        return
      }
      const d = r.value
      const key = verifiedKey.current
      if (d.taskId.toLowerCase() !== taskId.toLowerCase() || (key !== null && !sameKey(key, d.patient.patientKey))) {
        // 作業の患者が変わることは設計上ないので、起きれば読み違い。中身を出さず、書き込みの操作を押せなくする。
        setView({ kind: 'mismatch' })
        setContact(null)
        setDialog(null)
        return
      }
      verifiedKey.current = d.patient.patientKey
      setView({ kind: 'ok', detail: d })
      if (!announced.current) {
        // 作業の患者が替わったときの知らせ（UI-3-6）。見出しの枠を短い間だけ太くする。
        announced.current = true
        if (switched) setReplaced(`${kindLabel(d.kind)}の作業に替わりました`)
        onPatientShown(d.patient.patientKey)
        if (previousKey !== null && !sameKey(previousKey, d.patient.patientKey)) {
          const p = d.patient
          setChanged(`作業の患者が替わりました：${p.readable && p.name !== null ? p.name : `患者ID ${patientIdText(p.patientKey)}`}`)
        }
      }
    },
    [taskId, handleThrown, previousKey, onPatientShown, switched],
  )

  // もう一方の作業へ替えた・照合できなかった結果の一覧から戻ったら、押したボタンは消えるので、画面の見出しにフォーカスを置く（UI-7-6）。
  useEffect(() => {
    if (switched || returned) heading.current?.focus()
  }, [switched, returned])

  const firstLoad = useRef(true)
  useEffect(() => {
    if (!firstLoad.current) return
    firstLoad.current = false
    void load(true)
  }, [load])

  // 覚えたボタンが読み直しで消え、フォーカスがページの先頭に落ちたら、決めた先に置く（UI-7-6。PR #615 の画面の確認の必須2）。
  useEffect(() => {
    const kept = returnedTo.current
    if (kept === null || kept.el.isConnected) return
    returnedTo.current = null
    if (focusFree(null)) (kept.to.current ?? heading.current)?.focus()
  }, [view])

  // 操作の結果の知らせに移す（［自分に割り当てる］は割り当てると消える。書式は患者の食い違いで閉じる）。
  useEffect(() => {
    if (notice === null) return
    const from = toNotice.current
    toNotice.current = null
    if (from !== null && focusFree(from)) notices.current?.focus()
    if (showContactActions.current && focusFree(contactForm.current)) contactActions.current?.scrollIntoView?.({ block: 'nearest' })
    showContactActions.current = false
  }, [notice])

  /** 「次回の目安」の節の［読み直す］。読めるとボタンが消えるので、節の見出しにフォーカスを移す（待つ間にほかへ移っていれば移さない）。 */
  const reloadGuide = (button: HTMLElement) => {
    returnedTo.current = { el: button, to: guideHeading }
    void load(false)
  }

  useEffect(() => {
    if (changed === null) return
    const timer = window.setTimeout(() => setChanged(null), 8000)
    return () => window.clearTimeout(timer)
  }, [changed])

  /** 書き込みを送り、結果を扱う。成功なら null、失敗なら扱い（呼ぶ側が入力の扱いを決める）。 */
  const send = useCallback(
    async (request: () => Promise<ApiResult<null>>, button: string, patient: CarePatient, success: string, taskKind: string): Promise<FailureHandling | null> => {
      let failure: FailureHandling
      try {
        const r = await request()
        if (r.ok) {
          setNotice({ kind: 'done', text: success })
          void load(false)
          return null
        }
        failure = describeFailure(r.problem, button, patient, taskKind)
      } catch (e) {
        if (handleThrown(e)) return { action: 'keep', kind: 'error', reload: false, message: '' }
        failure = networkFailure(button)
      }
      if (failure.reload) void load(false)
      return failure
    },
    [load, handleThrown],
  )

  const detail = view.kind === 'ok' ? view.detail : null
  const patient = detail?.patient ?? null
  const isOpen = detail !== null && detail.status === 'open'
  if (contact !== null && detail !== null && !isOpen && !contactSending) {
    if (contactTouched(contact)) setLostContact(contact)
    setContact(null)
  }
  // 書いていた書式ごと消えてフォーカスが落ちたときだけ、残した中身へ移す（UI-7-6）
  useEffect(() => {
    if (lostContact === null || !focusFree(null)) return
    lostContactNote.current?.focus({ preventScroll: true })
    lostContactNote.current?.scrollIntoView?.({ block: 'nearest' })
  }, [lostContact])

  /**
   * ［連絡を記録する］。閉じているときだけ新しい書式（新しい clientRequestId。12.6）を作る。書いている間に押したら、その書式へ戻るだけにし、
   * 入力・欄の誤り・失敗の知らせ・clientRequestId を変えない（同じ連絡を2件残さない）。送っている間は何もしない（#825 の相談への答えの1節）。
   */
  const openContact = () => {
    if (contactInFlight.current) return
    if (contact === null && patient !== null) {
      setNotice(null)
      setContactRefusedAsFuture(false)
      setContactWrong({ date: false, time: false })
      setContact(newContactForm(contactWho(patient)))
    }
    window.setTimeout(() => {
      contactForm.current?.scrollIntoView?.({ block: 'start' })
      firstContactField.current?.focus({ preventScroll: true })
    }, 0)
  }

  const contactAt = contact === null ? null : attemptedAtOf(contact)
  const contactTooLate = contact !== null && contactAt !== null && new Date(contactAt).getTime() > contact.checkedAt + 60000
  const contactFuture = contactTooLate || contactRefusedAsFuture
  const contactDateWrong = contact !== null && contactWrong.date && parseDateInput(contact.date) === null
  const contactTimeWrong = contact !== null && contactWrong.time && parseTimeInput(contact.time) === null
  const edit = (patch: Partial<ContactForm>) => setContact((c) => (c === null ? c : { ...c, ...patch, checkedAt: Date.now() }))
  const editWhen = (patch: Partial<Pick<ContactForm, 'date' | 'time'>>) => {
    setContactRefusedAsFuture(false)
    edit(patch)
  }
  /** 日・時刻の欄を離れた：読めたら決まりの形にそろえ、読めなければ欄の下に誤りを出す。 */
  const leaveDate = () => {
    if (contact === null || contactSending) return
    const date = parseDateInput(contact.date)
    setContactWrong((w) => ({ ...w, date: date === null }))
    if (date !== null && slashDate(date) !== contact.date) edit({ date: slashDate(date) })
  }
  const leaveTime = () => {
    if (contact === null || contactSending) return
    const time = parseTimeInput(contact.time)
    setContactWrong((w) => ({ ...w, time: time === null }))
    if (time !== null && time !== contact.time) edit({ time })
  }
  const contactNoteMissing = contact !== null && (contact.method === 'other' || contact.result === 'other') && contact.note.trim() === ''
  const contactReady = contact !== null && contact.result !== null && contactAt !== null && !contactTooLate && !contactNoteMissing

  const submitContact = async () => {
    if (detail === null || contact === null || !contactReady || contactInFlight.current || contactAt === null || contact.result === null) return
    contactInFlight.current = true
    setContactSending(true)
    setContactRefusedAsFuture(false)
    const drawn = detail.patient
    const form = contact
    const summary = `${contactAt.slice(11, 16)} ${methodLabel(form.method)}・${resultLabel(form.result)}`
    try {
      const failure = await send(
        () =>
          recordContact(detail.taskId, {
            patientKey: drawn.patientKey,
            clientRequestId: form.requestId,
            attemptedAt: contactAt,
            method: form.method,
            result: form.result as string,
            ...(form.note.trim() === '' ? {} : { note: form.note.trim() }),
          }),
        '記録する',
        drawn,
        `連絡を記録しました（${summary}）`,
        detail.kind,
      )
      if (failure === null) {
        const free = focusFree(contactForm.current)
        setContact(null)
        if (free) contactButton.current?.focus()
        return
      }
      if (failure.action !== 'keep') {
        toNotice.current = contactForm.current
        setContact(null) // patient-mismatch では入力と clientRequestId を捨てる（押し直しの道を作らない）
      }
      if (failure.message !== '') {
        showContactActions.current = failure.action === 'keep'
        setNotice({ kind: failure.kind, text: failure.message })
      }
      if (failure.field === 'attemptedAt') setContactRefusedAsFuture(true)
      if (failure.unclear === true) setContact((c) => (c === null ? c : { ...c, unclear: true }))
      // 前に送った分とは別の連絡として送る（12.8）。同じ鍵のままだと、何度押しても断られて記録できない
      if (failure.newRequest === true) setContact((c) => (c === null ? c : { ...c, unclear: false, requestId: crypto.randomUUID() }))
    } finally {
      contactInFlight.current = false
      setContactSending(false)
    }
  }

  /** ［自分に割り当てる］：割り当てられたら知らせへ。断られたらボタンに残し、読み直しで消えたときだけ知らせへ。 */
  const noticeAfterSelf = (button: HTMLElement) => {
    toNotice.current = button
  }
  const keepSelf = (button: HTMLElement) => {
    toNotice.current = null
    returnedTo.current = { el: button, to: notices }
  }

  /** 窓の結果。入力を残す失敗のほかは閉じ、理由を③に出す。 */
  const dialogDone = (failure: FailureHandling | null) => {
    if (failure !== null && failure.action === 'keep') return
    setDialog(null)
    if (failure !== null && failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
  }

  const [loadingCandidates, setLoadingCandidates] = useState(false)
  const candidatesInFlight = useRef(false)
  /** K3 を開く前に担当の候補を読む（候補のないダイアログを出さない）。待つ間もフォーカスをボタンに残す（disabled にしない。UI-7-9）。 */
  const openAssign = async (from: HTMLElement) => {
    if (candidatesInFlight.current) return
    candidatesInFlight.current = true
    setNotice(null)
    setLoadingCandidates(true)
    try {
      const r = await fetchStaffCandidates()
      if (!alive.current || dialogNow.current !== null) return // 待つ間に画面を離れた・ほかの窓を開いた
      if (r.ok) openDialog({ kind: 'assign', candidates: r.value }, from)
      else setNotice({ kind: 'error', text: '担当の候補を読み込めませんでした。もう一度押してください。' })
    } catch (e) {
      if (!handleThrown(e)) setNotice({ kind: 'error', text: '担当の候補を読み込めませんでした。通信を確かめて、もう一度押してください。' })
    } finally {
      candidatesInFlight.current = false
      setLoadingCandidates(false)
    }
  }

  const title = detail === null ? '' : statusTitle(detail)
  const lab = detail !== null && detail.kind === LAB_KIND
  const openOther = (to: { taskId: string; kind: string }) => {
    if (patient !== null) onOpenTask({ taskId: to.taskId, kind: to.kind, expectedKey: patient.patientKey, sameKana, name: patient.name, switched: true })
  }
  const operations = detail !== null && canHandle && view.kind === 'ok'

  const writing = contact !== null && operations && isOpen
  // 作業を読めているのに書式が出ない（ほかの職員が閉じた）ときは、書きかけに戻る道がないので知らせない。読み直しの間・失敗では、読めれば戻る
  const contactLeft = contact !== null && contactTouched(contact) && (writing || detail === null)
  const contactOf = contactLeft ? contact.who : null
  const contactUnclear = contactLeft && (contact.unclear || contactSending)
  const contactInput = useMemo<ContactInput | null>(() => (contactOf === null ? null : { who: contactOf, unclear: contactUnclear }), [contactOf, contactUnclear])
  useReportUnsaved(onContactInput, contactInput, null)
  const canTakeSelf = detail !== null && (detail.assignee === null || !detail.assignee.valid)

  return (
    <div className={styles.screen}>
      <ZeroLook>
        {/* ① この作業の患者 */}
        {view.kind === 'ok' && patient !== null && detail !== null && (
          <PatientHeader detail={detail} contactOpen={writing} onOpenOther={openOther} patient={patient} sameKana={sameKana} sourceKind={sourceKind} flash={changed !== null} onOpenInMain={onOpenInMain} />
        )}

        {/* ② 見出しの行 */}
        <div className={styles.head}>
          <h1 ref={heading} tabIndex={-1} className={styles.title}>
            {taskHeading(detail?.kind ?? kind)}{detail !== null && `　状態：${title}`}
          </h1>
          <Button onClick={onBack}>一覧に戻る</Button>
        </div>

        {/* ③ 知らせ */}
        {(changed !== null || replaced !== null || notice !== null) && (
          <div ref={notices} tabIndex={-1} className={styles.notices}>
            {changed !== null && <p role="status">{changed}</p>}
            {replaced !== null && <p role="status">{replaced}</p>}
            {notice !== null && <Notice kind={notice.kind}>{notice.text}</Notice>}
          </div>
        )}

        {/* ④ スクロールする区画 */}
        <div className={styles.region}>
          {view.kind === 'loading' && <p role="status">作業を読み込んでいます…</p>}
          {view.kind === 'mismatch' && <Notice kind="error">作業の患者を確かめられませんでした。一覧に戻って開き直してください。</Notice>}
          {view.kind === 'notFound' && <Notice kind="error">この作業は見つかりません（ほかの医療機関の作業か、ない作業です）。一覧に戻ってください。</Notice>}
          {view.kind === 'failed' && (
            <>
              <Notice kind="error">作業を読み込めませんでした。［読み直す］を押してください（作業が空なのではありません）。</Notice>
              <span className={styles.alone}>
                <Button
                  onClick={() => {
                    heading.current?.focus() // 押したボタンは消える（UI-7-6）
                    void load(true)
                  }}
                >
                  読み直す
                </Button>
              </span>
            </>
          )}

          {detail !== null && patient !== null && (
            <>
              {lab && isOpen && (
                <BeforeContact
                  detail={detail}
                  sourceKind={sourceKind}
                  canReadLabResults={canReadLabResults}
                  canReadLabOrders={canReadLabOrders}
                  onOpenInMain={onOpenInMain}
                  onOpenUnmatched={onOpenUnmatched !== null ? () => onOpenUnmatched(detail.patient) : null}
                />
              )}

              <Panel title="拾った理由と抽出の後の印">
                <ul>
                  {detail.triggers.map((t, i) => (
                    <li key={i}>{t}</li>
                  ))}
                </ul>
                {lab ? <LabMark detail={detail} /> : detail.matchStateText !== null && <p>{visitMarkText(detail)}</p>}
              </Panel>

              {lab && <LabOrders detail={detail} sourceKind={sourceKind} onReload={() => void load(false)} />}

              <NextVisitSection detail={detail} canOpenMainList={sourceKind === 'zero' && canViewAppointments} headingRef={guideHeading} onReload={reloadGuide} />

              <Panel title="連絡先と予定の経過">
                <NutritionHandoff detail={detail} nutritionOnly={sourceKind === 'zero' && booksNutritionOnly} />
                <dl className={styles.facts}>
                  <dt>電話番号</dt>
                  <dd>
                    {!patient.readable ? (
                      UNKNOWN_SOURCE
                    ) : detail.phone !== null ? (
                      <span className={styles.number}>{detail.phone}</span>
                    ) : sourceKind === 'zero' ? (
                      '電話番号は本体の患者の画面で確かめてください'
                    ) : (
                      '連携元に電話番号の記録がありません'
                    )}
                    {sourceStateText(patient) !== null && (
                      <>
                        {'　'}
                        <Mark kind="caution">{sourceStateText(patient) ?? ''}</Mark>
                      </>
                    )}
                  </dd>
                  <dt>最終受診日</dt>
                  <dd>{!patient.readable ? UNKNOWN_SOURCE : detail.lastVisitDate === null ? '受診なし（400日以内）' : slashDate(detail.lastVisitDate)}</dd>
                  <dt>主担当（台帳）</dt>
                  <dd>{detail.enrollment?.primaryStaff == null ? 'なし' : staffText(detail.enrollment.primaryStaff)}</dd>
                </dl>
                <h3>予定の経過（古い順）</h3>
                {!patient.readable ? (
                  <p>
                    {UNKNOWN_SOURCE} <Button onClick={() => void load(false)}>予約を読み直す</Button>
                  </p>
                ) : detail.appointments.length === 0 ? (
                  <p>予定なし（400日以内）</p>
                ) : (
                  <table className={styles.table}>
                    <thead>
                      <tr>
                        <th scope="col">日時</th>
                        <th scope="col">状態</th>
                        <th scope="col">取り消しの理由</th>
                      </tr>
                    </thead>
                    <tbody>
                      {detail.appointments.map((a) => (
                        <tr key={a.appointmentRef}>
                          <td>{appointmentWhen(a)}</td>
                          <td>{appointmentStatusLabel(a.status)}</td>
                          <td>{a.cancelReason ?? ''}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                )}
              </Panel>

              <Panel title="連絡の記録（新しい順）">
                {detail.otherOpenTasks.map((t) => (
                  <p key={t.taskId}>「{kindLabel(t.kind)}」の作業の連絡は、その作業に記録されています。</p>
                ))}
                {lostContact !== null && (
                  <div ref={lostContactNote} tabIndex={-1} className={styles.lost}>
                    <Notice kind="warning">
                      <p>
                        {lostContact.who}への連絡を書いている間に、この作業が閉じられました。
                        {lostContact.unclear ? '書いていた連絡を記録できたかどうかは、分かっていません。下の連絡の記録で確かめてください。' : '書いていた連絡は、記録していません。'}
                      </p>
                      <p className={styles.note}>
                        書いていた内容：{lostContact.date} {lostContact.time}　{methodLabel(lostContact.method)}・{lostContact.result === null ? '結果は選んでいません' : resultLabel(lostContact.result)}
                        {lostContact.note.trim() !== '' && `　メモ：${lostContact.note}`}
                      </p>
                      <Button
                        onClick={() => {
                          setLostContact(null)
                          heading.current?.focus() // 押したボタンは消える（UI-7-6）
                        }}
                      >
                        この知らせを閉じる
                      </Button>
                    </Notice>
                  </div>
                )}
                {writing && (
                  <fieldset ref={contactForm} className={styles.form}>
                    <legend>
                      {patient.readable && patient.name !== null ? `${patient.name}さん（患者ID ${patientIdText(patient.patientKey)}）` : `患者ID ${patientIdText(patient.patientKey)} の患者（氏名を読めません）`}
                      への連絡を記録する
                    </legend>
                    <div className={styles.when}>
                      <TextField
                        ref={firstContactField}
                        label="試みた日"
                        hint="例：2026/12/22"
                        error={contactDateWrong ? '試みた日は 2026/12/22 の形で入れてください。' : null}
                        invalid={contactFuture}
                        describedBy={contactFuture ? futureId : undefined}
                        value={contact.date}
                        readOnly={contactSending}
                        onChange={(e) => editWhen({ date: e.target.value })}
                        onBlur={leaveDate}
                      />
                      <TextField
                        label="時刻"
                        hint="24時間制。例：09:55"
                        error={contactTimeWrong ? '時刻は 24時間制の 09:55 の形で入れてください。' : null}
                        invalid={contactFuture}
                        describedBy={contactFuture ? futureId : undefined}
                        value={contact.time}
                        readOnly={contactSending}
                        onChange={(e) => editWhen({ time: e.target.value })}
                        onBlur={leaveTime}
                      />
                      <span className={styles.hint}>今の日時が入っています。未来の日時は入れられません。</span>
                    </div>
                    {contactFuture && (
                      <p id={futureId} className={styles.error}>
                        未来の日時は入れられません。
                      </p>
                    )}
                    <fieldset className={styles.radios}>
                      <legend>方法</legend>
                      {methods.map((m) => (
                        <label key={m.code}>
                          <input type="radio" name="care-method" disabled={contactSending} checked={contact.method === m.code} onChange={() => edit({ method: m.code })} />
                          {m.label}
                        </label>
                      ))}
                    </fieldset>
                    <fieldset className={styles.radios}>
                      <legend>結果（既定はありません）</legend>
                      {results.map((r) => (
                        <label key={r.code}>
                          <input type="radio" name="care-result" disabled={contactSending} checked={contact.result === r.code} onChange={() => edit({ result: r.code })} />
                          {r.label}
                        </label>
                      ))}
                    </fieldset>
                    <TextArea
                      label="メモ（方法か結果が「その他」のときは入れてください）"
                      error={contactNoteMissing ? 'メモを入れてください（「その他」を選んだときは必須です）。' : null}
                      value={contact.note}
                      readOnly={contactSending}
                      onChange={(e) => edit({ note: e.target.value })}
                      rows={2}
                      maxLength={2000}
                    />
                    <div ref={contactActions} className={styles.formActions}>
                      <Button
                        disabled={contactSending}
                        onClick={() => {
                          setContact(null)
                          contactButton.current?.focus()
                        }}
                      >
                        やめる
                      </Button>
                      <span className={styles.spacer} />
                      {contact.result === null && <span className={styles.hint}>結果を選ぶと記録できます。</span>}
                      {contactSending && (
                        <span role="status" className={styles.hint}>
                          終わるまで、入力は変えられません。
                        </span>
                      )}
                      {/* 送っている間も、押したボタンからフォーカスを落とさない（disabled にしない。UI-7-9） */}
                      <Button variant="primary" disabled={!contactReady} aria-disabled={contactSending || undefined} aria-busy={contactSending || undefined} onClick={() => void submitContact()}>
                        {contactSending ? '記録しています…' : '記録する'}
                      </Button>
                    </div>
                  </fieldset>
                )}
                {detail.contacts.length === 0 ? (
                  <p>連絡の記録はまだありません。</p>
                ) : (
                  <ul className={styles.entries}>
                    {[...detail.contacts].reverse().map((c) => (
                      <li key={c.attemptId} className={c.retraction !== null ? styles.retracted : undefined}>
                        {c.retraction !== null && (
                          <p className={styles.retractedBand}>
                            誤記の印あり（理由：{c.retraction.reason}、印：{staffText(c.retraction.recordedBy)} {tokyoDateTime(c.retraction.recordedAt)}）
                          </p>
                        )}
                        <div>
                          {tokyoDateTime(c.attemptedAt)}　{methodLabel(c.method)}・{resultLabel(c.result)}　記録：{staffText(c.recordedBy)} {tokyoDateTime(c.recordedAt)}
                        </div>
                        {c.note !== null && <div className={styles.note}>{c.note}</div>}
                        {operations && c.retraction === null && (
                          <Button onClick={(e) => openDialog({ kind: 'retract', attempt: c }, e.currentTarget)}>{`誤記の印を付ける（${tokyoDateTime(c.attemptedAt)}の記録）`}</Button>
                        )}
                      </li>
                    ))}
                  </ul>
                )}
              </Panel>

              <Panel title="担当と引継ぎの履歴">
                <p>
                  担当：{detail.assignee === null ? '担当なし' : detail.assignee.valid ? staffText(detail.assignee) : `${staffText(detail.assignee)}（無効：作業を扱えない職員）`}
                </p>
                {detail.assignments.length === 0 ? (
                  <p>割当・引継ぎの記録はまだありません。</p>
                ) : (
                  <ul className={styles.entries}>
                    {detail.assignments.map((a, i) => (
                      <li key={i}>
                        {tokyoDateTime(a.changedAt)}{'　'}
                        {a.kind === 'handoff' ? `引継ぎ：${staffText(a.from)} → ${staffText(a.to)}` : a.kind === 'auto' ? `自動で割り当て（主担当）：${staffText(a.to)}` : `割り当て：${staffText(a.to)}`}
                        （{staffText(a.changedBy)}）{a.memo !== null && <div className={styles.note}>メモ：{a.memo}</div>}
                      </li>
                    ))}
                  </ul>
                )}
              </Panel>

              {!isOpen && (
                <Panel title="閉じた理由">
                  <p>
                    {title}　閉じた職員：{staffText(detail.closedBy)}　日時：{detail.closedAt === null ? '不明' : tokyoDateTime(detail.closedAt)}
                  </p>
                  {detail.closeNote !== null && <p className={styles.note}>メモ：{detail.closeNote}</p>}
                </Panel>
              )}
            </>
          )}
        </div>

        {/* ⑤ 操作の帯。主な操作（primary）は1つだけ：書式を開いている間は書式の［記録する］ */}
        {detail !== null && operations && isOpen && (
          <div className={styles.actions}>
            {canTakeSelf && <AssignSelfButton detail={detail} primary={!writing} send={send} setNotice={setNotice} onSend={noticeAfterSelf} onFailed={keepSelf} />}
            <Button onClick={(e) => void openAssign(e.currentTarget)} aria-disabled={loadingCandidates || undefined}>
              {detail.assignee === null ? '担当を決める' : '引き継ぐ'}
            </Button>
            <Button ref={contactButton} variant={canTakeSelf || writing ? 'normal' : 'primary'} onClick={openContact}>
              連絡を記録する
            </Button>
            <span className={styles.spacer} />
            <Button variant="heavy" onClick={(e) => openDialog({ kind: 'close' }, e.currentTarget)}>
              作業を閉じる
            </Button>
            <Button onClick={(e) => openDialog({ kind: 'cancel' }, e.currentTarget)}>作業を取り消す</Button>
          </div>
        )}
      </ZeroLook>

      {detail !== null && dialog?.kind === 'assign' && <AssignDialog detail={detail} candidates={dialog.candidates} onCancel={() => setDialog(null)} send={send} onDone={dialogDone} />}
      {detail !== null && dialog?.kind === 'retract' && (
        <RetractDialog detail={detail} attempt={dialog.attempt} visitConditions={visitConditions} send={send} onCancel={() => setDialog(null)} onDone={dialogDone} />
      )}
      {detail !== null && dialog?.kind === 'close' && (
        <CloseDialog
          detail={detail}
          canManageEnrollment={canManageEnrollment}
          repickAfterClose={repickAfterClose}
          visitConditions={visitConditions}
          send={send}
          onReload={() => void load(false)}
          onCancel={() => setDialog(null)}
          onDone={dialogDone}
        />
      )}
      {detail !== null && dialog?.kind === 'cancel' && <CancelDialog detail={detail} visitConditions={visitConditions} send={send} onCancel={() => setDialog(null)} onDone={dialogDone} />}
    </div>
  )
}

export type Send = (request: () => Promise<ApiResult<null>>, button: string, patient: CarePatient, success: string, taskKind: string) => Promise<FailureHandling | null>

/** ［自分に割り当てる］（軽い操作。確かめを出さず、結果を K2 に残す。12.5）。自分の職員IDは担当の候補の isCurrentUser から取る（セッションに職員IDがないため）。 */
function AssignSelfButton({
  detail,
  primary,
  send,
  setNotice,
  onSend,
  onFailed,
}: {
  detail: TaskDetail
  primary: boolean
  send: Send
  setNotice: (n: { kind: 'done' | 'error' | 'warning'; text: string } | null) => void
  /** 割り当てるとこのボタンは消えるので、完了の知らせにフォーカスを移してもらう（UI-7-6）。 */
  onSend: (button: HTMLElement) => void
  /** 断られた：ボタンは残ることが多い。読み直しで消えたときだけ知らせに移す。 */
  onFailed: (button: HTMLElement) => void
}) {
  const env = useContext(PatientsEnvContext)
  const [sending, setSending] = useState(false)
  const inFlight = useRef(false)
  const click = async (button: HTMLElement) => {
    if (inFlight.current) return
    inFlight.current = true
    setSending(true)
    setNotice(null)
    try {
      let me: StaffCandidate | undefined
      try {
        const r = await fetchStaffCandidates()
        me = r.ok ? r.value.find((c) => c.isCurrentUser) : undefined
      } catch (e) {
        if (e instanceof UnauthorizedError) env.onUnauthorized()
        else if (e instanceof ForbiddenError) env.onForbidden()
      }
      if (me === undefined) {
        setNotice({ kind: 'error', text: '自分を担当にできるかを確かめられませんでした。割り当てていません。通信を確かめて、もう一度押してください。' })
        return
      }
      const staffId = me.staffId
      onSend(button)
      const failure = await send(
        () => assignTask(detail.taskId, { patientKey: detail.patient.patientKey, expectedVersion: detail.version, toStaffId: staffId }),
        '自分に割り当てる',
        detail.patient,
        '自分に割り当てました。',
        detail.kind,
      )
      if (failure === null) return
      onFailed(button)
      if (failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
    } finally {
      inFlight.current = false
      setSending(false)
    }
  }
  return (
    <Button variant={primary ? 'primary' : 'normal'} aria-disabled={sending || undefined} onClick={(e) => void click(e.currentTarget)}>
      自分に割り当てる
    </Button>
  )
}

function statusTitle(d: TaskDetail): string {
  const assignee = d.assignee === null ? '担当なし' : staffText(d.assignee)
  if (d.status === 'open') return `開いている（担当：${assignee}）`
  if (d.status === 'cancelled') return `取消（${cancelReasonLabel(d.cancelReason)}）`
  if (d.outcome === 'appointment_booked') {
    const a = d.appointments.find((x) => x.appointmentRef === d.outcomeAppointmentRef)
    return `対応済み（予約あり${a === undefined ? '' : `：${appointmentWhen(a)}`}）`
  }
  return `対応済み（${outcomeLabel(d.outcome)}）`
}

/** 「この作業の患者」の枠（帯2と同じ項目・同じ順。④の区画の外に置き、いつも見せる。UI-3-1・12.5、HZ-006）。 */
function PatientHeader({
  detail,
  contactOpen,
  onOpenOther,
  patient,
  sameKana,
  sourceKind,
  flash,
  onOpenInMain,
}: {
  detail: TaskDetail
  /** 連絡の記録を書いている間は、もう一方の作業を開けない（入力を失わないように。12.4）。 */
  contactOpen: boolean
  onOpenOther: (to: { taskId: string; kind: string }) => void
  patient: CarePatient
  sameKana: boolean | null
  sourceKind: string | null
  flash: boolean
  onOpenInMain: ((patientNumber: string) => void) | null
}) {
  const state = sourceStateText(patient)
  const sourceName = sourceKind === 'zero' ? '本体' : sourceKind === 'fixture' ? '架空の連携元' : '不明'
  return (
    <section aria-label="この作業の患者" className={flash ? `${styles.patient} ${styles.patientChanged}` : styles.patient}>
      <div className={styles.fields}>
        <span className={styles.patientLabel}>この作業の患者</span>
        <span>
          患者ID <span className={styles.patientId}>{patientIdText(patient.patientKey)}</span>
        </span>
        {patient.readable && (
          <>
            <strong className={styles.patientName}>{patient.name ?? '氏名なし'}</strong>
            {state !== null && <Mark kind="caution">{state}</Mark>}
            <span>{patient.kana ?? 'カナなし'}</span>
            <span>{birthText(patient)}</span>
            <span>{genderLabel(patient.gender)}</span>
          </>
        )}
      </div>
      {!patient.readable && (
        <Notice kind="warning">
          連携元からこの患者を読めませんでした（氏名・予定・受診・連絡先は分かりません）。理由：{unreadableText(patient.unreadableReason)}
        </Notice>
      )}
      <div className={styles.marks}>
        {detail.otherOpenTasks.map((t) => (
          <span key={t.taskId}>
            <span>
              ほかに開いている作業：{kindLabel(t.kind)}（{ownerText(t)}）
            </span>{' '}
            <Button disabled={contactOpen} disabledReason="連絡の記録を書いています。記録するか、やめてから開いてください" onClick={() => onOpenOther(t)}>
              {`${kindLabel(t.kind)}の作業を開く`}
            </Button>
          </span>
        ))}
        {sameKana === true && <Mark kind="identity">同じ読みの患者がいます</Mark>}
        {sameKana === null && <span>同じ読みの患者の確かめ：この開き方ではしていません</span>}
        <span>連携元：{sourceName}</span>
        {sourceKind === 'zero' && onOpenInMain !== null && <Button onClick={() => onOpenInMain(patient.patientKey.value)}>本体で患者を開く</Button>}
      </div>
    </section>
  )
}
