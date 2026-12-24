// 継続管理の台帳に登録する窓（docs/specs/care-enrollment.md 11.4・11.5・11.7）。
// - 患者は、開いた画面の写しでなく、ここで引いた確かめ（lookup）の1つの応答だけから出し、同じ応答の値だけを送る（11.7 の3。HZ-001）
// - 応答は、頼んだときの窓・確かめの回が今と同じときだけ使う。窓は患者を開いた回ごとに作り直され、外れたら（患者の切り替え・ロック）何も当てない
// - 結果が分からないときは、まったく同じ本文だけを送り直す。「登録していません」と書くのは、保存していないと分かる答えのときだけ
import { useEffect, useId, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError, NetworkError, type PatientDetail } from '../../patients/api'
import { useFailureText } from '../../patients/env'
import { formatPatientNumber } from '../../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, formatTime, Notice, SelectField, ZeroLook, type NoticeKind } from '../../ui'
import { enroll, lookupSourcePatient, type EnrollBody, type PatientKey, type SimilarCounts, type SourceLookup } from '../api'
import styles from './Enrollment.module.css'
import {
  cannotEnroll,
  candidateText,
  changedItems,
  countText,
  firstFailure,
  resendFailure,
  RESEND_REFUSED,
  samePatient,
  screenOf,
  shownOf,
  similarView,
  UNKNOWN_RESULT,
  type EnrollFailure,
  type Item,
} from './enrollmentText'
import { PatientIdentity } from './PatientIdentity'
import { useStaffCandidates } from './useStaffCandidates'

export type CardNotice = { readonly kind: NoticeKind; readonly text: string }

export type EnrollClosed = {
  /** 札に残す知らせ。 */
  readonly notice: CardNotice | null
  /** 確かめた値が開いている画面と違った：基本情報と帯2も読み直す。 */
  readonly patientChanged: boolean
  /** 登録できたか分からないまま閉じた：札を読めるまで「登録できたか分かりません。」を残す。 */
  readonly unknown: boolean
}

type Check = { kind: 'checking' } | { kind: 'failed'; text: string } | { kind: 'read'; lookup: SourceLookup; changed: readonly Item[] }
type Sending = 'idle' | 'sending' | 'unknown' | 'refused'

/** 応答を待つ上限。これを過ぎたら「登録できたか分かりません」にする（止まった通信で窓を閉じられないままにしない）。 */
const SEND_LIMIT_MS = 30_000
/** 開いたボタンの二度押しの2回目が、描いたばかりの［台帳に登録する］に当たらないよう、描いた後に押せなくしておく間（11.7 の4）。 */
const ARM_MS = 500

function limited<T>(promise: Promise<T>): Promise<T> {
  let timer = 0
  const limit = new Promise<never>((_, reject) => {
    timer = window.setTimeout(() => reject(new NetworkError()), SEND_LIMIT_MS)
  })
  return Promise.race([promise, limit]).finally(() => window.clearTimeout(timer))
}

export function EnrollDialog({ detail, patientKey, openedByPointer, onClose }: { detail: PatientDetail; patientKey: PatientKey; openedByPointer: boolean; onClose: (result: EnrollClosed) => void }) {
  const failureText = useFailureText()
  const ackId = useId()
  const [check, setCheck] = useState<Check>({ kind: 'checking' })
  /** 確かめの相手は、窓を開いたときの患者と画面の値に固定する。 */
  const [target] = useState({ detail, patientKey })
  /** 確かめの求め（回）。before は、引き直す前に窓に出していた確かめ。 */
  const [request, setRequest] = useState<{ before: SourceLookup | null }>({ before: null })
  const { candidates, reload: reloadCandidates } = useStaffCandidates()
  const [primary, setPrimary] = useState('')
  const [ack, setAck] = useState(false)
  const [sending, setSending] = useState<Sending>('idle')
  const [failure, setFailure] = useState<EnrollFailure | null>(null)
  const [armed, setArmed] = useState(!openedByPointer)
  const live = useRef(false)
  /** 送った本文。結果が分からない間は、これをそのまま送り直す。 */
  const sent = useRef<EnrollBody | null>(null)
  const inFlight = useRef(false)
  /** 確かめた値が、開いている画面と違ったことがあるか（閉じた後に基本情報を読み直す）。 */
  const patientChanged = useRef(false)
  const content = useRef<HTMLDivElement>(null)

  // 開いたときと［もう一度確かめる］で引く。遅れて届いた前の確かめ（前の回・外れた窓）は、成功も失敗も捨てる（11.7 の1）。
  useEffect(() => {
    let current = true
    const failed = (text = '患者を確かめられませんでした。登録はしていません。') => setCheck({ kind: 'failed', text })
    lookupSourcePatient(target.patientKey)
      .then((r) => {
        if (!current) return
        if (!r.ok) {
          failed(r.problem.type === 'care-source-not-configured' ? '登録していません。継続管理の連携元が設定されていません。管理者に確かめてください。' : undefined)
          return
        }
        if (!samePatient(r.value.patientKey, target.patientKey)) {
          failed() // 別の人の値は、窓に出さない（11.7 の2）
          return
        }
        const shown = shownOf(r.value)
        const fromScreen = r.value.patient === null ? [] : changedItems(shown, screenOf(target.detail))
        const fromBefore = r.value.patient === null || request.before === null ? [] : changedItems(shown, shownOf(request.before))
        if (fromScreen.length > 0) patientChanged.current = true
        setCheck({ kind: 'read', lookup: r.value, changed: [...new Set([...fromScreen, ...fromBefore])] })
      })
      .catch((e: unknown) => {
        if (!current) return
        const text = failureText(e, '')
        failed(e instanceof ForbiddenError ? text : undefined)
      })
    return () => {
      current = false
    }
  }, [request, target, failureText])

  useEffect(() => {
    live.current = true
    return () => {
      live.current = false
    }
  }, [])

  const readable = check.kind === 'read'
  useEffect(() => {
    if (!readable || armed) return
    const timer = window.setTimeout(() => setArmed(true), ARM_MS)
    return () => window.clearTimeout(timer)
  }, [readable, armed])

  const focusTitle = () => content.current?.closest('[role="dialog"]')?.querySelector<HTMLElement>('h2')?.focus()

  const recheck = () => {
    sent.current = null
    setSending('idle')
    setCheck({ kind: 'checking' })
    setFailure(null)
    setAck(false)
    setRequest({ before: check.kind === 'read' ? check.lookup : null })
    focusTitle()
  }

  const lookup = check.kind === 'read' ? check.lookup : null
  const refusal = lookup === null ? null : cannotEnroll(lookup)
  const usable = lookup !== null && lookup.patient !== null && refusal === null
  const similar = usable ? similarView(lookup.similar) : null
  const needsAck = similar === 'some' || similar === 'unknown'
  /** 送った後（結果が分からない・拒まれた送り直し）は、中身を変えさせない。 */
  const locked = sending !== 'idle'
  const afterSend = sending === 'unknown' || sending === 'refused' || failure?.kind === 'unknown'
  const blocked = failure?.kind === 'recheck' || failure?.kind === 'stop' || sending === 'refused'
  const ready = usable && (!needsAck || ack || sending === 'unknown') && !blocked && sending !== 'sending' && armed

  const close = (notice: CardNotice | null, changed = false) =>
    onClose({ notice, patientChanged: patientChanged.current || changed, unknown: notice === null && (sending === 'unknown' || sending === 'refused') })

  const submit = async () => {
    if (!ready || inFlight.current || lookup === null || lookup.lookupId === null || lookup.patient === null) return
    const resend = sent.current !== null
    // 窓に出している1つの応答からだけ作る（11.7 の3）。送り直しは前とまったく同じ本文にする
    const body: EnrollBody = sent.current ?? {
      lookupId: lookup.lookupId,
      patientKey: lookup.patientKey,
      confirmedName: lookup.patient.name,
      confirmedKana: lookup.patient.kana,
      confirmedBirthDate: lookup.patient.birthDate,
      confirmedGender: lookup.patient.gender,
      similarAcknowledged: needsAck && ack,
      program: 'diabetes',
      primaryStaffId: primary === '' ? null : primary,
    }
    inFlight.current = true
    setSending('sending')
    if (!resend) setFailure(null)
    let next: EnrollFailure
    try {
      const r = await limited(enroll(body))
      if (!live.current) return
      if (r.ok) {
        close(
          r.value.status === 'active'
            ? { kind: 'done', text: `${lookup.patient.name ?? `患者ID ${formatPatientNumber(lookup.patientKey.value)} の患者`}さんを台帳に登録しました（${formatTime(Date.now())}）。` }
            : { kind: 'warning', text: 'この登録は、その後に終えられています。' },
        )
        return
      }
      next = resend ? resendFailure(r.problem) : firstFailure(r.problem)
    } catch (e) {
      if (!live.current) return
      if (e instanceof UnauthorizedError) {
        failureText(e, '')
        return
      }
      if (e instanceof ForbiddenError) {
        const text = failureText(e, '') // 先にセッションを問い直す（UI-6-6）
        next = { kind: 'stop', text: resend ? RESEND_REFUSED : `登録していません。${text}` }
      } else next = { kind: 'unknown', answered: !(e instanceof NetworkError) }
    } finally {
      inFlight.current = false
    }
    if (next.kind === 'close') {
      close({ kind: next.notice, text: next.text })
      return
    }
    setFailure(next)
    if (next.kind === 'unknown') {
      sent.current = body
      setSending('unknown')
    } else if (resend) setSending('refused')
    else {
      sent.current = null
      setSending('idle')
      if (next.kind === 'recheck' && next.patientChanged) patientChanged.current = true
      if (next.kind === 'assignee') {
        setPrimary('')
        reloadCandidates()
      }
    }
  }

  const missing = usable && needsAck && !ack && !locked && !blocked ? '登録できない理由：患者を確かめたチェックが入っていません。' : null
  const again = (
    <Button onClick={recheck} disabled={sending === 'sending'}>
      もう一度確かめる
    </Button>
  )
  return createPortal(
    <ZeroLook>
      <Dialog title="継続管理の台帳に登録する" onCancel={sending === 'sending' ? undefined : () => close(null)} focusTitle>
        <div ref={content} hidden />
        {check.kind === 'checking' && <p role="status">患者を確かめています…</p>}
        {check.kind === 'failed' && (
          <Notice kind="error">
            {check.text} {again}
          </Notice>
        )}
        {lookup !== null && lookup.patient !== null && (
          <PatientIdentity value={{ ...lookup.patient, patientNumber: lookup.patientKey.value }} changed={check.kind === 'read' ? check.changed : []} />
        )}
        {check.kind === 'read' && check.changed.length > 0 && <p>この画面を開いた後に、患者の情報が変わりました。</p>}
        {refusal !== null && <Notice kind="warning">{refusal}</Notice>}
        {usable && (
          <DialogBody label="登録の内容">
            <div className={styles.body}>
              <SimilarPatients view={similarView(lookup.similar)} counts={lookup.similar} />
              <LinkedPatients detail={detail} />
              <p>「糖尿病」の台帳に登録します。継続管理の抽出の対象になります。登録した記録は消せません。対象から外すときは、登録を終えます。</p>
              <div className={styles.select}>
                <SelectField
                  label="主担当（任意）"
                  value={primary}
                  disabled={locked}
                  error={failure?.kind === 'assignee' ? failure.text : null}
                  hint={candidates === 'failed' ? '主担当の候補を読み込めませんでした。主担当を決めずに登録できます。' : undefined}
                  onChange={(e) => {
                    setPrimary(e.target.value)
                    if (failure?.kind === 'assignee') setFailure(null)
                  }}
                >
                  <option value="">決めない</option>
                  {Array.isArray(candidates) &&
                    candidates.map((c) => (
                      <option key={c.staffId} value={c.staffId}>
                        {candidateText(c, candidates)}
                      </option>
                    ))}
                </SelectField>
              </div>
            </div>
          </DialogBody>
        )}
        {usable && needsAck && !afterSend && (
          <div className={styles.ack}>
            <input id={ackId} type="checkbox" checked={ack} disabled={locked || blocked} onChange={(e) => setAck(e.target.checked)} />
            <label htmlFor={ackId}>上の氏名・カナ・生年月日・性別・患者IDを読み、登録する患者だと確かめた</label>
          </div>
        )}
        {missing !== null && <DialogCannot>{missing}</DialogCannot>}
        {failure !== null && failure.kind === 'recheck' && (
          <Notice kind="error">
            {failure.text} {again}
          </Notice>
        )}
        {failure !== null && (failure.kind === 'retry' || failure.kind === 'stop') && <Notice kind="error">{failure.text}</Notice>}
        {failure !== null && failure.kind === 'unknown' && (
          <Notice kind="error">
            {failure.answered ? UNKNOWN_RESULT : '登録できたか分かりません（通信が切れました）。'}
            ［もう一度登録する］を押してください。すでに登録できていた場合も、二重には登録されません。
          </Notice>
        )}
        <DialogActions
          cancel={
            <Button onClick={() => close(null)} disabled={sending === 'sending'}>
              やめる
            </Button>
          }
          action={
            (check.kind === 'checking' || usable) && (
              <Button variant="heavy" disabled={!ready} busy={sending === 'sending'} busyText="登録しています…" onClick={() => void submit()}>
                {sending === 'unknown' || sending === 'refused' ? 'もう一度登録する' : '台帳に登録する'}
              </Button>
            )
          }
        />
      </Dialog>
    </ZeroLook>,
    document.body,
  )
}

/** 似た患者の数（11.4 の3）。氏名・番号は出さない。数えられなかったものを「いない」と読ませない（HZ-215）。 */
function SimilarPatients({ view, counts }: { view: ReturnType<typeof similarView>; counts: SimilarCounts | null }) {
  if (view === 'none') return <p>読みか生年月日が同じ患者：ほかにいません。</p>
  const both = counts?.sameKanaAndBirthDate ?? null
  return (
    <Notice kind="warning">
      <div className={styles.stack}>
        <span>{view === 'unknown' ? '確かめられなかった項目があります。似た患者がいないとは限りません。' : 'ほかに、似た患者がいます。'}</span>
        <ul className={styles.similar}>
          <li>
            <span>読みが同じ患者</span>
            <strong>{countText(counts?.sameKana ?? null)}</strong>
          </li>
          <li>
            <span>生年月日が同じ患者</span>
            <strong>{countText(counts?.sameBirthDate ?? null)}</strong>
          </li>
          <li>
            <span>読みも生年月日も同じ患者</span>
            <strong>{countText(both)}</strong>
            {both !== null && both > 0 && <span className={styles.sub}>（上の2つにも数えています）</span>}
          </li>
        </ul>
        <span>見分けられないときは、住所・電話番号でも確かめてください。</span>
      </div>
    </Notice>
  )
}

/** 同一人物の疑いの印（11.4 の3）。もう一方の患者IDの受診・予約は数えないことを知らせる。値は基本情報と一緒に読んだもの。 */
function LinkedPatients({ detail }: { detail: PatientDetail }) {
  if (detail.identityLinks.length === 0) return null
  const others = detail.identityLinks.map((l) => (l.otherPatient === null ? '表示できない患者' : `患者ID ${formatPatientNumber(l.otherPatient.patientNumber)}`)).join('、')
  return (
    <Notice kind="warning">
      同一人物の疑いの印があります（{others}）。もう一方の患者IDでの受診・予約は数えないので、来ている患者を拾うことも、来ていない患者を拾えないこともあります。
    </Notice>
  )
}
