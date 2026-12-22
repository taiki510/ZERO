// X.指示「次回の目安」の面（docs/specs/next-visit-guide.md 14.2。REQ-512。見本 design/mocks/next-visit-exam.html・next-visit-states.html）。
// 画面X が開いた受付の encounterId と、その受付の患者 patientId だけを要求に入れる（6.1。HZ-549）。応答は頼んだときの「回」で受け、
// 回が変わった・面が消えた後の応答は捨てる（#224。HZ-006〜008）。画面X は患者・受付を開くたびに作り直すので、入力も前の目安も持ち越さない。
// 目安の既定・候補を出さない（決め方も初めは選ばない。4.4、ADR-0007）。下書きを持たないので、保存していない入力は残らない（3.2）。
import { useCallback, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, staffName, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { fetchEncounter, type EncounterStatus } from '../reception/api'
import { formatServiceDate } from '../reception/format'
import { Button, formatDate, formatTime, Notice, StateLabel, TextField, ZeroLook } from '../ui'
import { fetchGuide, putGuide, removeGuide, type EncounterGuide, type NextAppointment, type RecordGuideBody, type RemoveGuideBody, type Written } from './api'
import {
  basisLabels,
  basisOrder,
  emptyForm,
  failedSummary,
  formOf,
  guideText,
  loadingSummary,
  maxCount,
  memoMaxLength,
  nextAppointmentText,
  paneSummary,
  priorEffectText,
  priorText,
  readForm,
  sameForm,
  withdrawnText,
  type FormErrors,
  type GuideForm,
  type GuidePaneSummary,
} from './format'
import { RemoveGuideDialog, type RemoveState } from './RemoveGuideDialog'
import styles from './NextVisitGuidePanel.module.css'

/** 保存していない入力（input）・保存できたかどうか分からない（unknown）。画面を離れる前の確かめに使う（UI-3-8）。 */
export type GuideDirty = false | 'input' | 'unknown'

type Props = {
  encounterId: string
  patient: PatientDetail
  encounterStatus: EncounterStatus
  acceptedAt: string
  encounterLine: string
  /** 画面X が受付を読んだときの次の予約（保存の後は面が読み直す）。応答になければ undefined。 */
  nextAppointment: NextAppointment | null | undefined
  onSummary: (summary: GuidePaneSummary) => void
  onDirtyChange: (dirty: GuideDirty) => void
  /** 面に戻った回数。変わったら読み直す（入力中は読み直さない）。 */
  reloadToken: number
}

type Phase = { readonly kind: 'idle' } | { readonly kind: 'sending' } | { readonly kind: 'unknown'; readonly body: RecordGuideBody }

const idle: Phase = { kind: 'idle' }

export function NextVisitGuidePanel({ encounterId, patient, encounterStatus, acceptedAt, encounterLine, nextAppointment, onSummary, onDirtyChange, reloadToken }: Props) {
  const env = useContext(PatientsEnvContext)
  const radioName = useId()
  const headingId = useId()
  const [data, setData] = useState<EncounterGuide | null>(null)
  const [failed, setFailed] = useState(false)
  const [form, setForm] = useState<GuideForm>(emptyForm)
  /** 開いたときの値（変える前の目安。初めての記録では空）。入力があるかは、これとの違いで決める。 */
  const [base, setBase] = useState<GuideForm>(emptyForm)
  /** 記録済み・取り除いた後の目安で、入力の欄を開いているか。 */
  const [open, setOpen] = useState(false)
  const [errors, setErrors] = useState<FormErrors>({})
  const [phase, setPhase] = useState<Phase>(idle)
  const [message, setMessage] = useState<{ kind: 'done' | 'error'; text: string } | null>(null)
  /** 409 next-visit-guide-changed の後、読み直した今の目安を知らせに出す。 */
  const [conflict, setConflict] = useState(false)
  /** 患者と受付の食い違い（起きないはずの形）。入力を変えられないようにする。 */
  const [mismatch, setMismatch] = useState(false)
  const [appointment, setAppointment] = useState<NextAppointment | null | 'failed' | undefined>(nextAppointment)
  const [removing, setRemoving] = useState<RemoveState | null>(null)

  const alive = useRef(true)
  const readRound = useRef(0)
  const appointmentRound = useRef(0)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const firstRadioRef = useRef<HTMLInputElement>(null)
  const formRef = useRef<HTMLDivElement>(null)
  const pairRef = useRef<HTMLTableElement>(null)
  /** 押したボタンが消える操作の後のフォーカスの行き先（UI-7-6）。求めは当てたら空に戻す。 */
  const focusTo = useRef<'heading' | 'form' | null>(null)
  const [focusRequest, setFocusRequest] = useState(0)
  const moveFocus = (to: 'heading' | 'form') => {
    focusTo.current = to
    setFocusRequest((n) => n + 1)
  }
  useEffect(() => {
    const to = focusTo.current
    focusTo.current = null
    if (to === 'heading') headingRef.current?.focus()
    if (to === 'form') firstRadioRef.current?.focus()
  }, [focusRequest])

  // 決め方を選んだら、数・メモ・保存までの欄を面の区画の中に出す（高さの低い画面で、保存のボタンが区画の下に隠れたままにしない。14.9）
  useEffect(() => {
    if (form.basis !== null) formRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [form.basis])
  // 保存した後は、知らせと一緒に、目安と次の予約の表を区画の中に出す（予約とのずれに気づけるように並べて見せる。14.2）
  useEffect(() => {
    if (message?.kind === 'done') pairRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [message])

  const cancelled = encounterStatus === 'cancelled'
  const dirty: GuideDirty = phase.kind === 'unknown' ? 'unknown' : !sameForm(form, base) ? 'input' : false
  const busyRef = useRef(false)
  useLayoutEffect(() => {
    busyRef.current = dirty !== false || phase.kind !== 'idle' || removing !== null
  })

  const passToShell = useCallback(
    (e: unknown): string | null => {
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return ''
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return 'この操作の権限がありません。必要なら管理者に頼んでください。'
      }
      return null
    },
    [env],
  )

  /**
   * 目安を読む。force でない読み直し（面に戻ったとき）の応答は、その間に入力や送信が始まっていたら捨てる：
   * 今の版の番号だけが新しくなると、ほかの医師の変更を知らせずに置き換えてしまう（6.2 の5）。
   */
  const load = useCallback(
    async (force: boolean): Promise<void> => {
      const mine = ++readRound.current
      const current = () => alive.current && mine === readRound.current && (force || !busyRef.current)
      try {
        const result = await fetchGuide(encounterId, patient.patientId)
        if (!current()) return
        if (!result.ok || result.value.encounterId !== encounterId) {
          setFailed(true)
          return
        }
        setData(result.value)
        setFailed(false)
      } catch (e) {
        if (!current()) return
        passToShell(e)
        setFailed(true)
      }
    },
    [encounterId, patient.patientId, passToShell],
  )

  /** 次の予約を、受付の読みから読み直す（14.2 の保存の後）。受付の患者が開いている患者でなければ使わない。 */
  const loadAppointment = useCallback(async (): Promise<void> => {
    const mine = ++appointmentRound.current
    let next: NextAppointment | null | 'failed' = 'failed'
    try {
      const result = await fetchEncounter(encounterId)
      if (result.ok && result.value.encounterId === encounterId && result.value.patientId === patient.patientId && result.value.nextAppointment !== undefined) next = result.value.nextAppointment
    } catch (e) {
      if (alive.current && mine === appointmentRound.current) passToShell(e)
    }
    if (alive.current && mine === appointmentRound.current) setAppointment(next)
  }, [encounterId, patient.patientId, passToShell])

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const firstLoad = useRef(true)
  useEffect(() => {
    if (firstLoad.current) {
      firstLoad.current = false
      void load(true)
      return
    }
    if (busyRef.current) return
    void load(false)
    void loadAppointment()
  }, [load, loadAppointment, reloadToken])

  const summary = failed ? failedSummary : data === null ? loadingSummary : paneSummary(data, dirty !== false)
  const { tab, band, editing } = summary
  useEffect(() => {
    onSummary({ tab, band, editing })
  }, [onSummary, tab, band, editing])
  useEffect(() => {
    onDirtyChange(dirty)
  }, [onDirtyChange, dirty])

  const change = (patch: Partial<GuideForm>) => {
    setForm((prev) => ({ ...prev, ...patch }))
    setErrors({})
    setMessage(null)
  }
  const closeForm = () => {
    setForm(emptyForm)
    setBase(emptyForm)
    setOpen(false)
    setErrors({})
    setConflict(false)
  }

  /** 書き込みが通った後：入力を閉じ、今の版を当てる。送り直しで古い版が返ったときのために、読み直しもする。 */
  const applyWritten = (written: Written) => {
    closeForm()
    setPhase(idle)
    setData((prev) => (prev === null ? prev : { ...prev, guide: written.version }))
    if (!written.isCurrent) void load(true)
  }

  const send = async (body: RecordGuideBody) => {
    setPhase({ kind: 'sending' })
    setMessage(null)
    try {
      const result = await putGuide(encounterId, body)
      if (!alive.current) return
      if (result.ok) {
        applyWritten(result.value)
        setMessage({ kind: 'done', text: `次回の目安を保存しました（${formatTime(result.value.version.recordedAt)}）。` })
        moveFocus('heading')
        void loadAppointment()
        return
      }
      const p = result.problem
      if (p.status >= 500) {
        setPhase({ kind: 'unknown', body })
        return
      }
      setPhase(idle)
      if (p.type === 'next-visit-guide-changed') {
        setConflict(true)
        await load(true)
        return
      }
      if (p.type === 'next-visit-guide-context-mismatch') {
        setMismatch(true)
        setMessage({ kind: 'error', text: '開いている患者と受付の患者が違うため、保存していません。患者を開き直してください。' })
        return
      }
      if (p.type === 'encounter-cancelled') {
        setMessage({ kind: 'error', text: 'この受付は取り消されています。目安は保存していません。' })
        return
      }
      if (p.type === 'next-visit-guide-not-after-visit') {
        setErrors({ value: `受付の日（${formatDate(data?.baseDate ?? '')}）より後の日にしてください` })
        return
      }
      if (p.type === 'next-visit-guide-invalid') {
        const value = p.errors.targetDate ?? p.errors.intervalCount
        setErrors({ basis: p.errors.basis, value, memo: p.errors.memo })
        if (p.errors.basis !== undefined || value !== undefined || p.errors.memo !== undefined) return
      }
      setMessage({ kind: 'error', text: '保存していません。画面を開き直して、もう一度入れてください。' })
    } catch (e) {
      if (!alive.current) return
      const text = passToShell(e)
      if (text === null) {
        // 応答が届かない・読めない：保存できたかどうか分からない。同じ requestId で確かめる
        setPhase({ kind: 'unknown', body })
        return
      }
      setPhase(idle)
      if (text !== '') setMessage({ kind: 'error', text })
    }
  }

  const save = () => {
    if (data === null || failed || phase.kind !== 'idle' || mismatch) return
    const read = readForm(form, data.baseDate)
    if (!read.ok) {
      setErrors(read.errors)
      return
    }
    setErrors({})
    const memo = form.memo.trim()
    void send({
      requestId: crypto.randomUUID(),
      patientId: patient.patientId,
      expectedVersionNumber: data.guide?.versionNumber ?? null,
      basis: read.input.basis,
      ...(read.input.basis === 'date' ? { targetDate: read.input.targetDate } : { intervalCount: read.input.intervalCount }),
      ...(memo === '' ? {} : { memo }),
    })
  }
  /** 欄で Enter を押すと保存する（UI-7-5）。日本語の変換を決める Enter では送らない。 */
  const onEnter = (e: KeyboardEvent) => {
    if (e.key !== 'Enter' || e.nativeEvent.isComposing) return
    e.preventDefault()
    save()
  }

  // ---- 取り除き ----
  const sendRemoval = async (body: RemoveGuideBody) => {
    setRemoving((r) => (r === null ? r : { ...r, phase: 'sending', error: null }))
    const back = (error: string | null) => setRemoving((r) => (r === null ? r : { ...r, phase: 'input', error, sentBody: null }))
    const unknown = () => setRemoving((r) => (r === null ? r : { ...r, phase: 'unknown', sentBody: body }))
    try {
      const result = await removeGuide(encounterId, body)
      if (!alive.current) return
      if (result.ok) {
        applyWritten(result.value)
        setRemoving(null)
        setMessage({
          kind: 'done',
          text:
            body.cause === 'mixup'
              ? `次回の目安を取り違えとして取り除きました（${formatTime(result.value.version.recordedAt)}）。正しい患者・受付で記録し直してください。`
              : `次回の目安を出さないことにしました（${formatTime(result.value.version.recordedAt)}）。`,
        })
        moveFocus('heading')
        return
      }
      const p = result.problem
      if (p.status >= 500) {
        unknown()
        return
      }
      if (p.type === 'next-visit-guide-changed' || p.type === 'next-visit-guide-not-set') {
        // 窓に出した目安は古い。窓を閉じ、読み直した今の目安を見てから選び直させる
        setRemoving(null)
        setMessage({ kind: 'error', text: '取り除いていません。ほかの職員がこの目安を変えました。今の目安を確かめてください。' })
        moveFocus('heading')
        await load(true)
        return
      }
      if (p.type === 'next-visit-guide-context-mismatch') {
        setRemoving(null)
        setMismatch(true)
        setMessage({ kind: 'error', text: '開いている患者と受付の患者が違うため、取り除いていません。患者を開き直してください。' })
        moveFocus('heading')
        return
      }
      back(p.type === 'encounter-cancelled' ? 'この受付は取り消されています。取り除いていません。' : (p.errors.reason ?? '取り除いていません。画面を開き直して、もう一度試してください。'))
    } catch (e) {
      if (!alive.current) return
      const text = passToShell(e)
      if (text === null) unknown()
      else back(text === '' ? null : text)
    }
  }

  const heading = (
    <h2 id={headingId} ref={headingRef} tabIndex={-1} className={styles.title}>
      次回の目安（本日 {formatTime(acceptedAt)} の受付）
    </h2>
  )

  if (data === null || failed) {
    return (
      <ZeroLook>
        <section aria-labelledby={headingId}>
          <div className={styles.head}>{heading}</div>
          {failed ? (
            <Notice kind="error">
              次回の目安を読み込めませんでした。{' '}
              <Button
                onClick={() => {
                  setFailed(false)
                  moveFocus('heading')
                  void load(true)
                }}
              >
                読み直す
              </Button>
            </Notice>
          ) : (
            <p role="status">次回の目安を読み込んでいます…</p>
          )}
        </section>
      </ZeroLook>
    )
  }

  const { guide, priorGuide: prior, baseDate } = data
  const saved = guide?.kind === 'set' ? guide : null
  const withdrawn = guide?.kind === 'removed' && guide.removalCause === 'withdrawn'
  // 入力があるあいだは欄を出し続ける（初めての記録が 409 になり、読み直しで目安が「あり」に変わっても、入れた値を隠さない。UI-6-7）
  const showForm = !cancelled && (guide === null || open || dirty !== false)
  const locked = phase.kind !== 'idle' || mismatch
  const read = readForm(form, baseDate)
  const effect = saved === null && !withdrawn ? priorEffectText(prior, baseDate, dirty !== false ? 'editing' : 'unrecorded') : dirty !== false ? priorEffectText(prior, baseDate, 'editing') : null
  const stateLabel = dirty !== false ? '入力中（保存していない）' : saved !== null ? '保存済み' : withdrawn ? '出さない' : '未記録'

  return (
    <ZeroLook>
      <section aria-labelledby={headingId} data-guide-state={dirty !== false ? 'editing' : saved !== null ? 'saved' : withdrawn ? 'withdrawn' : 'unrecorded'}>
        <div className={styles.head}>
          {heading}
          <StateLabel kind={dirty !== false ? 'draft' : 'plain'}>{stateLabel}</StateLabel>
          <span className={styles.note}>次回の検査あり：{data.nextVisitLabCount === 0 ? 'なし' : `${data.nextVisitLabCount}件`}</span>
          {data.laterGuideBaseDate !== null && <span className={styles.note}>この受付より後の受診（{formatDate(data.laterGuideBaseDate).slice(5)}）の目安で、予約の有無を見ています。</span>}
        </div>
        {cancelled && <p className={styles.line}>この受付は取り消したため、この目安は「次回の目安・予約なし」の一覧の判定に使いません。</p>}
        {!cancelled && (
          <div className={styles.prior}>
            <p className={styles.line}>{priorText(prior, baseDate, acceptedAt)}</p>
            {effect !== null && <p className={`${styles.line} ${styles.note}`}>{effect}</p>}
          </div>
        )}
        {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
        {conflict && (
          <Notice kind="error">
            保存できませんでした。ほかの職員がこの目安を変えました。今の目安：{guide === null ? 'なし' : `${saved !== null ? guideText(saved) : 'なし（取り除かれています）'}（${formatTime(guide.recordedAt)} ${staffName(guide.recordedBy)}）`}。入れた値は残してあります。置き換えるときは、もう一度［目安を保存する］を押してください。
          </Notice>
        )}
        {withdrawn && !showForm && !cancelled && <p className={styles.line}>{withdrawnText(prior, baseDate)}</p>}

        {saved !== null && !showForm && (
          <table ref={pairRef} className={styles.pair}>
            <tbody>
              <tr>
                <th scope="row">次回の目安</th>
                <td className={styles.when}>{guideText(saved)}</td>
                <td className={styles.memo}>{saved.memo === null ? 'メモなし' : `メモ：${saved.memo}`}</td>
              </tr>
              <tr>
                <th scope="row">次の予約</th>
                <NextAppointmentCells value={appointment} onReread={() => void loadAppointment()} />
              </tr>
            </tbody>
          </table>
        )}

        {showForm && (
          <div ref={formRef} className={dirty !== false ? `${styles.form} ${styles.editing}` : styles.form}>
            <div className={styles.fields}>
              <fieldset className={styles.basis} disabled={locked}>
                <legend>決め方*</legend>
                {basisOrder.map((b, i) => (
                  <label key={b} className={styles.choice}>
                    {/* 決め方を変えたら、前の決め方の欄の値は捨てる（隠れた値を送らない） */}
                    <input ref={i === 0 ? firstRadioRef : undefined} type="radio" name={radioName} checked={form.basis === b} onChange={() => change({ basis: b, date: '', count: '' })} /> {basisLabels[b]}
                  </label>
                ))}
                {errors.basis !== undefined && (
                  <span className={styles.error} role="alert">
                    {errors.basis}
                  </span>
                )}
              </fieldset>
              {form.basis === 'date' && (
                <TextField label="目安の日*" labelHidden hint="8桁の数字か YYYY/MM/DD" numeric size={12} autoComplete="off" value={form.date} error={errors.value} disabled={locked} onChange={(e) => change({ date: e.target.value })} onKeyDown={onEnter} />
              )}
              {(form.basis === 'weeks' || form.basis === 'months') && (
                <TextField
                  label={form.basis === 'weeks' ? '週の数*' : '月の数*'}
                  labelHidden
                  unit={form.basis === 'weeks' ? '週後' : 'か月後'}
                  hint={`1〜${maxCount[form.basis]}`}
                  numeric
                  inputMode="numeric"
                  size={3}
                  autoComplete="off"
                  value={form.count}
                  error={errors.value}
                  disabled={locked}
                  onChange={(e) => change({ count: e.target.value })}
                  onKeyDown={onEnter}
                />
              )}
              {form.basis !== null && (
                <span className={styles.target} aria-live="polite">
                  {read.ok ? `→ ${formatServiceDate(read.input.targetDate)}` : ''}
                </span>
              )}
            </div>
            {/* メモの欄と保存を1行に並べる（14.9。1366×660 でも、決め方・数・メモ・保存が面の中に一緒に見える） */}
            <div className={styles.fields}>
              <div className={styles.memoField}>
                <TextField label="メモ" hint={`${memoMaxLength}文字まで`} maxLength={memoMaxLength} autoComplete="off" value={form.memo} error={errors.memo} disabled={locked} onChange={(e) => change({ memo: e.target.value })} onKeyDown={onEnter} />
              </div>
              {(open || dirty === 'input') && phase.kind === 'idle' && (
                <Button
                  onClick={() => {
                    closeForm()
                    setMessage(null)
                    moveFocus('heading')
                  }}
                >
                  入力をやめる
                </Button>
              )}
              {phase.kind === 'unknown' ? (
                <Button variant="primary" onClick={() => void send(phase.body)}>
                  保存されたか確かめる
                </Button>
              ) : (
                <Button variant="primary" busy={phase.kind === 'sending'} busyText="保存しています…" disabled={mismatch} onClick={save}>
                  目安を保存する
                </Button>
              )}
            </div>
            {phase.kind === 'unknown' && <Notice kind="warning">保存できたかどうか確かめられませんでした。［保存されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には保存されません）。</Notice>}
          </div>
        )}

        <div className={styles.actions}>
          {!cancelled && saved !== null && !showForm && (
            <>
              <Button
                disabled={mismatch}
                onClick={() => {
                  setForm(formOf(saved))
                  setBase(formOf(saved))
                  setOpen(true)
                  setMessage(null)
                  moveFocus('form')
                }}
              >
                目安を変える
              </Button>
              <Button
                disabled={mismatch}
                onClick={() => {
                  setMessage(null)
                  setRemoving({ cause: null, reason: '', phase: 'input', error: null, sentBody: null })
                }}
              >
                目安を取り除く
              </Button>
            </>
          )}
          {!cancelled && guide?.kind === 'removed' && !showForm && (
            <Button
              disabled={mismatch}
              onClick={() => {
                setOpen(true)
                setMessage(null)
                moveFocus('form')
              }}
            >
              目安を記録する
            </Button>
          )}
        </div>

        {removing !== null && saved !== null && (
          <RemoveGuideDialog
            state={removing}
            patient={patient}
            encounterLine={encounterLine}
            guide={saved}
            prior={prior}
            baseDate={baseDate}
            onChange={(patch) => setRemoving((r) => (r === null ? r : { ...r, ...patch, error: null }))}
            onCancel={() => {
              // 結果が分からないまま閉じたら、今の目安を読み直して見せる
              if (removing.phase === 'unknown') void load(true)
              setRemoving(null)
            }}
            onSend={() => {
              if (removing.phase === 'unknown' && removing.sentBody !== null) {
                void sendRemoval(removing.sentBody)
                return
              }
              if (removing.cause === null) return
              const reason = removing.reason.trim()
              void sendRemoval({
                // 送るたびに新しい印を使う（中身を変えて送り直すと、同じ印は別の内容として拒まれる）
                requestId: crypto.randomUUID(),
                patientId: patient.patientId,
                expectedVersionNumber: saved.versionNumber,
                cause: removing.cause,
                ...(reason === '' ? {} : { reason }),
              })
            }}
          />
        )}
      </section>
    </ZeroLook>
  )
}

function NextAppointmentCells({ value, onReread }: { value: NextAppointment | null | 'failed' | undefined; onReread: () => void }) {
  if (value === 'failed' || value === undefined)
    return (
      <td colSpan={2}>
        読み込めませんでした <Button onClick={onReread}>次の予約を読み直す</Button>
      </td>
    )
  return <td colSpan={2}>{value === null ? 'なし' : nextAppointmentText(value)}</td>
}
