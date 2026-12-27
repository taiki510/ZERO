// 画面K2：継続管理の作業の詳細（docs/specs/care-followup.md 12.5〜12.8）。
// 患者の取り違えの守り（HZ-006・HZ-007）：開くたびに内容を消して読み直し、読みは「開いた回」の印で、最後に頼んだものだけを当てる。
// 応答の作業の ID・患者の鍵が頼んだものと違えば中身を出さない。書き込みの本文の patientKey と expectedVersion は、いま描いている応答から取る。
// 本体の「開いている患者」（帯2）とは別の物なので、この画面に入るときに本体の患者は閉じてあり、作業の患者は上に留めた見出しに出す（12.2 の案C）。
import { useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, Notice } from '../ui'
import { assignTask, fetchStaffCandidates, fetchTask, recordContact, type CarePatient, type ContactEntry, type PatientKey, type StaffCandidate, type TaskDetail } from './api'
import { AssignDialog, CancelDialog, CloseDialog, RetractDialog } from './CareTaskDialogs'
import type { OpenTaskRequest } from './CareListScreen'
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
}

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
type ContactForm = { date: string; time: string; method: string; result: string | null; note: string; requestId: string; checkedAt: number }

function newContactForm(): ContactForm {
  const now = tokyoParts(new Date().toISOString())
  return { date: now?.date ?? '', time: now?.time ?? '', method: 'phone', result: null, note: '', requestId: crypto.randomUUID(), checkedAt: Date.now() }
}

/** 日本時間の日付と時刻を、オフセットつきの日時にする。 */
function attemptedAtOf(form: ContactForm): string | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(form.date) || !/^\d{2}:\d{2}$/.test(form.time)) return null
  const iso = `${form.date}T${form.time}:00+09:00`
  return Number.isNaN(new Date(iso).getTime()) ? null : iso
}

export function CareTaskScreen({ taskId, kind, switched, returned, repickAfterClose, canReadLabResults, canReadLabOrders, visitConditions, canViewAppointments, booksNutritionOnly, onOpenTask, expectedKey, sameKana, previousKey, sourceKind, canHandle, canManageEnrollment, onBack, onOpenInMain, onOpenUnmatched, onPatientShown }: Props) {
  const env = useContext(PatientsEnvContext)
  const [view, setView] = useState<View>({ kind: 'loading' })
  const [notice, setNotice] = useState<{ kind: 'done' | 'error' | 'warning'; text: string } | null>(null)
  const [changed, setChanged] = useState<string | null>(null)
  /** 同じ患者のもう一方の作業に替わった知らせ（患者は同じなので、患者の枠は太くしない。12.4）。 */
  const [replaced, setReplaced] = useState<string | null>(null)
  const [contact, setContact] = useState<ContactForm | null>(null)
  const [contactSending, setContactSending] = useState(false)
  const [contactFieldError, setContactFieldError] = useState<string | null>(null)
  const [dialog, setDialog] = useState<DialogState>(null)
  /** 「この作業の患者」を留める位置（帯1・帯2の高さ。帯の高さは中身で変わるので測る）。#666 から帯は枠の固定の行で本体の区画だけがスクロールするので、.workspace-header は見つからず 0（本体の上端）になる。 */
  const [stickTop, setStickTop] = useState(0)
  useEffect(() => {
    const header = document.querySelector('.workspace-header')
    if (header === null || typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(() => setStickTop(header.getBoundingClientRect().height))
    observer.observe(header) // 見始めたときにも1回呼ばれる
    return () => observer.disconnect()
  }, [])
  /** ダイアログを開いたボタン（閉じたらフォーカスを戻す。UI-7-6）。 */
  const opener = useRef<HTMLElement | null>(null)
  /** K2 の見出し。戻す先のボタンが無くなったときのフォーカスの置き場（UI-7-6）。 */
  const heading = useRef<HTMLHeadingElement>(null)
  /** 「次回の目安」の節の見出し。節の［読み直す］が読めて消えたときのフォーカスの置き場。 */
  const guideHeading = useRef<HTMLHeadingElement>(null)
  /** 最後にフォーカスを戻す先として覚えたボタンが、「次回の目安」の節の［読み直す］か。 */
  const returnedToGuide = useRef(false)
  /** フォーカスを戻したボタン。実行の後の読み直しで消えたら（誤記の印・閉じる・取り消す）、見出しに移す。 */
  const returnedTo = useRef<HTMLElement | null>(null)
  const openDialog = (state: DialogState, from: HTMLElement) => {
    opener.current = from
    returnedTo.current = null
    returnedToGuide.current = false
    setDialog(state)
  }
  useEffect(() => {
    if (dialog !== null) return
    const el = opener.current
    opener.current = null
    if (el === null) return
    if (el.isConnected) {
      el.focus()
      returnedTo.current = el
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

  // 戻したボタンが読み直しで消え、フォーカスがページの先頭に落ちたら、見出しに置く（UI-7-6。PR #615 の画面の確認の必須2）。
  useEffect(() => {
    const el = returnedTo.current
    if (el === null || el.isConnected) return
    returnedTo.current = null
    const target = (returnedToGuide.current ? guideHeading.current : null) ?? heading.current
    returnedToGuide.current = false
    if (document.activeElement === null || document.activeElement === document.body) target?.focus()
  }, [view])

  /** 「次回の目安」の節の［読み直す］。読めるとボタンが消えるので、節の見出しにフォーカスを移す（待つ間にほかへ移っていれば移さない）。 */
  const reloadGuide = (button: HTMLElement) => {
    returnedTo.current = button
    returnedToGuide.current = true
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

  const openContact = () => {
    setNotice(null)
    setContactFieldError(null)
    setContact(newContactForm()) // 開くたびに新しい clientRequestId（12.6）
    window.setTimeout(() => firstContactField.current?.focus(), 0)
  }

  const contactAt = contact === null ? null : attemptedAtOf(contact)
  const contactFuture = contact !== null && contactAt !== null && new Date(contactAt).getTime() > contact.checkedAt + 60000
  const edit = (patch: Partial<ContactForm>) => setContact((c) => (c === null ? c : { ...c, ...patch, checkedAt: Date.now() }))
  const contactNoteMissing = contact !== null && (contact.method === 'other' || contact.result === 'other') && contact.note.trim() === ''
  const contactReady = contact !== null && contact.result !== null && contactAt !== null && !contactFuture && !contactNoteMissing && !contactSending

  const submitContact = async () => {
    if (detail === null || contact === null || !contactReady || contactInFlight.current || contactAt === null || contact.result === null) return
    contactInFlight.current = true
    setContactSending(true)
    setContactFieldError(null)
    const drawn = detail.patient
    const form = contact
    const summary = `${form.time} ${methodLabel(form.method)}・${resultLabel(form.result)}`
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
        setContact(null)
        contactButton.current?.focus()
        return
      }
      if (failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
      if (failure.field === 'attemptedAt') setContactFieldError(failure.message)
      if (failure.action !== 'keep') setContact(null) // patient-mismatch では入力と clientRequestId を捨てる（押し直しの道を作らない）
    } finally {
      contactInFlight.current = false
      setContactSending(false)
    }
  }

  const [loadingCandidates, setLoadingCandidates] = useState(false)
  /** K3 を開く前に担当の候補を読む（候補のないダイアログを出さない）。 */
  const openAssign = async (from: HTMLElement) => {
    setNotice(null)
    setLoadingCandidates(true)
    try {
      const r = await fetchStaffCandidates()
      if (r.ok) openDialog({ kind: 'assign', candidates: r.value }, from)
      else setNotice({ kind: 'error', text: '担当の候補を読み込めませんでした。もう一度押してください。' })
    } catch (e) {
      if (!handleThrown(e)) setNotice({ kind: 'error', text: '担当の候補を読み込めませんでした。通信を確かめて、もう一度押してください。' })
    } finally {
      setLoadingCandidates(false)
    }
  }

  const title = detail === null ? '' : statusTitle(detail)
  const lab = detail !== null && detail.kind === LAB_KIND
  const openOther = (to: { taskId: string; kind: string }) => {
    if (patient !== null) onOpenTask({ taskId: to.taskId, kind: to.kind, expectedKey: patient.patientKey, sameKana, name: patient.name, switched: true })
  }
  const operations = detail !== null && canHandle && view.kind === 'ok'

  return (
    <div className="care-task">
      {changed !== null && (
        <p role="status" className="care-changed">
          {changed}
        </p>
      )}
      {replaced !== null && (
        <p role="status" className="care-changed">
          {replaced}
        </p>
      )}
      {view.kind === 'ok' && patient !== null && detail !== null && (
        <PatientHeader detail={detail} contactOpen={contact !== null && operations && isOpen} onOpenOther={openOther} patient={patient} sameKana={sameKana} sourceKind={sourceKind} flash={changed !== null} onOpenInMain={onOpenInMain} top={stickTop} />
      )}
      <div className="care-task-head">
        <h1 ref={heading} tabIndex={-1}>
          {taskHeading(detail?.kind ?? kind)}{detail !== null && `　状態：${title}`}
        </h1>
        <button type="button" onClick={onBack}>
          一覧に戻る
        </button>
      </div>
      {view.kind === 'loading' && <p role="status">作業を読み込んでいます…</p>}
      {view.kind === 'mismatch' && <Notice kind="error">作業の患者を確かめられませんでした。一覧に戻って開き直してください。</Notice>}
      {view.kind === 'notFound' && <Notice kind="error">この作業は見つかりません（ほかの医療機関の作業か、ない作業です）。一覧に戻ってください。</Notice>}
      {view.kind === 'failed' && (
        <>
          <Notice kind="error">作業を読み込めませんでした。［読み直す］を押してください（作業が空なのではありません）。</Notice>
          <button type="button" onClick={() => void load(true)}>
            読み直す
          </button>
        </>
      )}
      {notice !== null && <Notice kind={notice.kind}>{notice.text}</Notice>}

      {detail !== null && patient !== null && (
        <>
          {operations && isOpen && (
            <div className="care-actions">
              <div className="care-actions-common">
                {(detail.assignee === null || !detail.assignee.valid) && (
                  <AssignSelfButton detail={detail} send={send} setNotice={setNotice} />
                )}
                <button type="button" onClick={(e) => void openAssign(e.currentTarget)} disabled={loadingCandidates}>
                  {detail.assignee === null ? '担当を決める' : '引き継ぐ'}
                </button>
                <button type="button" ref={contactButton} onClick={openContact} aria-expanded={contact !== null}>
                  連絡を記録する
                </button>
              </div>
              <span className="spacer" />
              <div className="care-actions-heavy">
                <button type="button" className="danger" onClick={(e) => openDialog({ kind: 'close' }, e.currentTarget)}>
                  作業を閉じる
                </button>
                <button type="button" className="outline" onClick={(e) => openDialog({ kind: 'cancel' }, e.currentTarget)}>
                  作業を取り消す
                </button>
              </div>
            </div>
          )}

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

          <section aria-labelledby="care-s1" className="care-section">
            <h2 id="care-s1">拾った理由と抽出の後の印</h2>
            <ul>
              {detail.triggers.map((t, i) => (
                <li key={i}>{t}</li>
              ))}
            </ul>
            {lab ? <LabMark detail={detail} /> : detail.matchStateText !== null && <p>{visitMarkText(detail)}</p>}
          </section>

          {lab && <LabOrders detail={detail} sourceKind={sourceKind} onReload={() => void load(false)} />}

          <NextVisitSection detail={detail} canOpenMainList={sourceKind === 'zero' && canViewAppointments} headingRef={guideHeading} onReload={reloadGuide} />

          <section aria-labelledby="care-s2" className="care-section">
            <h2 id="care-s2">連絡先と予定の経過</h2>
            <NutritionHandoff detail={detail} nutritionOnly={sourceKind === 'zero' && booksNutritionOnly} />
            <dl className="care-facts">
              <dt>電話番号</dt>
              <dd>
                {!patient.readable ? (
                  UNKNOWN_SOURCE
                ) : detail.phone !== null ? (
                  <span className="patient-number">{detail.phone}</span>
                ) : sourceKind === 'zero' ? (
                  '電話番号は本体の患者の画面で確かめてください'
                ) : (
                  '連携元に電話番号の記録がありません'
                )}
                {sourceStateText(patient) !== null && <strong className="tag care-attention">{sourceStateText(patient)}</strong>}
              </dd>
              <dt>最終受診日</dt>
              <dd>{!patient.readable ? UNKNOWN_SOURCE : detail.lastVisitDate === null ? '受診なし（400日以内）' : slashDate(detail.lastVisitDate)}</dd>
              <dt>主担当（台帳）</dt>
              <dd>{detail.enrollment?.primaryStaff == null ? 'なし' : staffText(detail.enrollment.primaryStaff)}</dd>
            </dl>
            <h3>予定の経過（古い順）</h3>
            {!patient.readable ? (
              <p>
                {UNKNOWN_SOURCE}{' '}
                <button type="button" onClick={() => void load(false)}>
                  予約を読み直す
                </button>
              </p>
            ) : detail.appointments.length === 0 ? (
              <p>予定なし（400日以内）</p>
            ) : (
              <table className="care-appointments">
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
          </section>

          <section aria-labelledby="care-s3" className="care-section">
            <h2 id="care-s3">連絡の記録（新しい順）</h2>
            {detail.otherOpenTasks.map((t) => (
              <p key={t.taskId}>「{kindLabel(t.kind)}」の作業の連絡は、その作業に記録されています。</p>
            ))}
            {contact !== null && operations && isOpen && (
              <fieldset className="care-contact-form">
                <legend>
                  {patient.readable && patient.name !== null ? `${patient.name}さん（患者ID ${patientIdText(patient.patientKey)}）` : `患者ID ${patientIdText(patient.patientKey)} の患者（氏名を読めません）`}
                  への連絡を記録する
                </legend>
                <div className="form-row">
                  <label>
                    試みた日
                    <input ref={firstContactField} type="date" value={contact.date} onChange={(e) => edit({ date: e.target.value })} />
                  </label>
                  <label>
                    時刻
                    <input type="time" value={contact.time} onChange={(e) => edit({ time: e.target.value })} />
                  </label>
                  <span className="field-hint">今の日時が入っています。未来の日時は入れられません。</span>
                </div>
                {(contactFuture || contactFieldError !== null) && <p className="field-error">未来の日時は入れられません。</p>}
                {contactAt === null && <p className="field-error">試みた日と時刻を入れてください。</p>}
                <fieldset>
                  <legend>方法</legend>
                  {methods.map((m) => (
                    <label key={m.code} className="choice">
                      <input type="radio" name="care-method" checked={contact.method === m.code} onChange={() => edit({ method: m.code })} />
                      {m.label}
                    </label>
                  ))}
                </fieldset>
                <fieldset>
                  <legend>結果（既定はありません）</legend>
                  {results.map((r) => (
                    <label key={r.code} className="choice">
                      <input type="radio" name="care-result" checked={contact.result === r.code} onChange={() => edit({ result: r.code })} />
                      {r.label}
                    </label>
                  ))}
                </fieldset>
                <label className="field">
                  メモ（方法か結果が「その他」のときは入れてください）
                  <textarea value={contact.note} onChange={(e) => edit({ note: e.target.value })} rows={2} maxLength={2000} />
                </label>
                {contact.result === null && <p className="field-hint">結果を選ぶと記録できます。</p>}
                {contactNoteMissing && <p className="field-error">メモを入れてください（「その他」を選んだときは必須です）。</p>}
                {contactSending && <p role="status">記録しています…</p>}
                <div className="form-actions">
                  <button
                    type="button"
                    disabled={contactSending}
                    onClick={() => {
                      setContact(null)
                      contactButton.current?.focus()
                    }}
                  >
                    やめる
                  </button>
                  <button type="button" className="primary" disabled={!contactReady} onClick={() => void submitContact()}>
                    記録する
                  </button>
                </div>
              </fieldset>
            )}
            {detail.contacts.length === 0 ? (
              <p>連絡の記録はまだありません。</p>
            ) : (
              <ul className="care-contacts">
                {[...detail.contacts].reverse().map((c) => (
                  <li key={c.attemptId} className={c.retraction !== null ? 'care-retracted' : undefined}>
                    {c.retraction !== null && (
                      <p className="care-retracted-band">
                        誤記の印あり（理由：{c.retraction.reason}、印：{staffText(c.retraction.recordedBy)} {tokyoDateTime(c.retraction.recordedAt)}）
                      </p>
                    )}
                    <div>
                      {tokyoDateTime(c.attemptedAt)}　{methodLabel(c.method)}・{resultLabel(c.result)}　記録：{staffText(c.recordedBy)} {tokyoDateTime(c.recordedAt)}
                    </div>
                    {c.note !== null && <div className="care-note">{c.note}</div>}
                    {operations && c.retraction === null && (
                      <button type="button" onClick={(e) => openDialog({ kind: 'retract', attempt: c }, e.currentTarget)}>
                        誤記の印を付ける（{tokyoDateTime(c.attemptedAt)}の記録）
                      </button>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section aria-labelledby="care-s4" className="care-section">
            <h2 id="care-s4">担当と引継ぎの履歴</h2>
            <p>
              担当：{detail.assignee === null ? '担当なし' : detail.assignee.valid ? staffText(detail.assignee) : `${staffText(detail.assignee)}（無効：作業を扱えない職員）`}
            </p>
            {detail.assignments.length === 0 ? (
              <p>割当・引継ぎの記録はまだありません。</p>
            ) : (
              <ul>
                {detail.assignments.map((a, i) => (
                  <li key={i}>
                    {tokyoDateTime(a.changedAt)}
                    {a.kind === 'handoff' ? `引継ぎ：${staffText(a.from)} → ${staffText(a.to)}` : a.kind === 'auto' ? `自動で割り当て（主担当）：${staffText(a.to)}` : `割り当て：${staffText(a.to)}`}
                    （{staffText(a.changedBy)}）{a.memo !== null && <div className="care-note">メモ：{a.memo}</div>}
                  </li>
                ))}
              </ul>
            )}
          </section>

          {!isOpen && (
            <section aria-labelledby="care-s5" className="care-section">
              <h2 id="care-s5">閉じた理由</h2>
              <p>
                {title}　閉じた職員：{staffText(detail.closedBy)}　日時：{detail.closedAt === null ? '不明' : tokyoDateTime(detail.closedAt)}
              </p>
              {detail.closeNote !== null && <p className="care-note">メモ：{detail.closeNote}</p>}
            </section>
          )}

          {dialog?.kind === 'assign' && (
            <AssignDialog
              detail={detail}
              candidates={dialog.candidates}
              onCancel={() => setDialog(null)}
              send={send}
              onDone={(failure) => {
                if (failure === null || failure.action !== 'keep') setDialog(null)
                if (failure !== null && failure.action !== 'keep' && failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
              }}
            />
          )}
          {dialog?.kind === 'retract' && (
            <RetractDialog
              detail={detail}
              attempt={dialog.attempt}
              visitConditions={visitConditions}
              send={send}
              onCancel={() => setDialog(null)}
              onDone={(failure) => {
                if (failure === null || failure.action !== 'keep') setDialog(null)
                if (failure !== null && failure.action !== 'keep' && failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
              }}
            />
          )}
          {dialog?.kind === 'close' && (
            <CloseDialog
              detail={detail}
              canManageEnrollment={canManageEnrollment}
              repickAfterClose={repickAfterClose}
              visitConditions={visitConditions}
              send={send}
              onReload={() => void load(false)}
              onCancel={() => setDialog(null)}
              onDone={(failure) => {
                if (failure === null || failure.action !== 'keep') setDialog(null)
                if (failure !== null && failure.action !== 'keep' && failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
              }}
            />
          )}
          {dialog?.kind === 'cancel' && (
            <CancelDialog
              detail={detail}
              visitConditions={visitConditions}
              send={send}
              onCancel={() => setDialog(null)}
              onDone={(failure) => {
                if (failure === null || failure.action !== 'keep') setDialog(null)
                if (failure !== null && failure.action !== 'keep' && failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
              }}
            />
          )}
        </>
      )}
    </div>
  )
}

export type Send = (request: () => Promise<ApiResult<null>>, button: string, patient: CarePatient, success: string, taskKind: string) => Promise<FailureHandling | null>

/** ［自分に割り当てる］（軽い操作。確かめを出さず、結果を K2 に残す。12.5）。自分の職員IDは担当の候補の isCurrentUser から取る（セッションに職員IDがないため）。 */
function AssignSelfButton({ detail, send, setNotice }: { detail: TaskDetail; send: Send; setNotice: (n: { kind: 'done' | 'error' | 'warning'; text: string } | null) => void }) {
  const env = useContext(PatientsEnvContext)
  const [sending, setSending] = useState(false)
  const inFlight = useRef(false)
  const click = async () => {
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
      const failure = await send(
        () => assignTask(detail.taskId, { patientKey: detail.patient.patientKey, expectedVersion: detail.version, toStaffId: staffId }),
        '自分に割り当てる',
        detail.patient,
        '自分に割り当てました。',
        detail.kind,
      )
      if (failure !== null && failure.message !== '') setNotice({ kind: failure.kind, text: failure.message })
    } finally {
      inFlight.current = false
      setSending(false)
    }
  }
  return (
    <button type="button" className="primary" disabled={sending} onClick={() => void click()}>
      自分に割り当てる
    </button>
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

/** 「この作業の患者」の見出し（帯2と同じ項目・同じ順。上に留める。UI-3-1・12.5）。 */
function PatientHeader({
  detail,
  contactOpen,
  onOpenOther,
  patient,
  sameKana,
  sourceKind,
  flash,
  onOpenInMain,
  top,
}: {
  detail: TaskDetail
  /** 連絡の記録を書いている間は、もう一方の作業を開けない（入力を失わないように。12.4）。 */
  contactOpen: boolean
  onOpenOther: (to: { taskId: string; kind: string }) => void
  top: number
  patient: CarePatient
  sameKana: boolean | null
  sourceKind: string | null
  flash: boolean
  onOpenInMain: ((patientNumber: string) => void) | null
}) {
  const state = sourceStateText(patient)
  const sourceName = sourceKind === 'zero' ? '本体' : sourceKind === 'fixture' ? '架空の連携元' : '不明'
  const openMain: ReactNode =
    sourceKind === 'zero' && onOpenInMain !== null ? (
      <button type="button" onClick={() => onOpenInMain(patient.patientKey.value)}>
        本体で患者を開く
      </button>
    ) : null
  return (
    <section aria-label="この作業の患者" className={flash ? 'care-patient-header care-patient-header-changed' : 'care-patient-header'} style={{ top }}>
      <p className="care-patient-header-label">この作業の患者</p>
      {patient.readable ? (
        <div className="care-patient-fields">
          <span>
            患者ID <span className="patient-number care-patient-id">{patientIdText(patient.patientKey)}</span>
          </span>
          <strong className="care-patient-name">{patient.name ?? '氏名なし'}</strong>
          {state !== null && <strong className="tag care-attention">{state}</strong>}
          <span>{patient.kana ?? 'カナなし'}</span>
          <span>{birthText(patient)}</span>
          <span>{genderLabel(patient.gender)}</span>
        </div>
      ) : (
        <div className="care-patient-fields">
          <span>
            患者ID <span className="patient-number care-patient-id">{patientIdText(patient.patientKey)}</span>
          </span>
          <Notice kind="warning">
            連携元からこの患者を読めませんでした（氏名・予定・受診・連絡先は分かりません）。理由：{unreadableText(patient.unreadableReason)}
          </Notice>
        </div>
      )}
      <div className="care-patient-marks">
        {detail.otherOpenTasks.map((t) => (
          <span key={t.taskId}>
            <span>
              ほかに開いている作業：{kindLabel(t.kind)}（{ownerText(t)}）
            </span>{' '}
            <Button
              disabled={contactOpen}
              disabledReason="連絡の記録を書いています。記録するか、やめてから開いてください"
              onClick={() => onOpenOther(t)}
            >
              {`${kindLabel(t.kind)}の作業を開く`}
            </Button>
          </span>
        ))}
        {sameKana === true && <span className="tag">同じ読みの患者がいます</span>}
        {sameKana === null && <span>同じ読みの患者の確かめ：この開き方ではしていません</span>}
        <span>連携元：{sourceName}</span>
        {openMain}
      </div>
    </section>
  )
}
