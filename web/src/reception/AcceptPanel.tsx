// 画面R2：受付を作る（docs/specs/visit-flow.md 14.4節）。患者の基本情報（画面C）の中の入力の段。
// 患者を開かずに受付を作る経路は置かない（受付の対象の患者を帯2と同じ患者に限る。UI-3-7）。
// 3つの欄（診療科・担当医・来院の種類）には既定の値を入れない（前の患者の値や既定の値のまま、見ずに送られることを防ぐ）。
// requestId は段を開くたびに作り、結果が分からない失敗では入力を変えさせずに同じ requestId・同じ内容で送り直す（7.1節）。
import { useEffect, useRef, useState, type KeyboardEvent } from 'react'
import { NetworkError } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatPatientNumber } from '../patients/format'
import type { PatientId } from '../patients/patientId'
import { Notice, PatientNumber } from '../patients/ui'
import {
  createEncounter,
  existingAcceptedAt,
  fetchEncounter,
  fetchOptions,
  linkedPatientsOf,
  type CreateBody,
  type ReceptionOptions,
  type VisitKind,
} from './api'
import { formatTime, visitKindLabels } from './format'

/** 段の見出しに出す、受付の対象の患者。 */
export type AcceptTarget = {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly age: number
  /** 有効な同一人物の疑いの印の相手（帯2と同じ情報。REQ-103 の7）。 */
  readonly linkedPatients: readonly { readonly patientId: PatientId; readonly patientNumber: string; readonly name: string | null }[]
}

type Props = {
  target: AcceptTarget
  onCancel: () => void
  /** 受け付けた。text は画面Cに残す「受付しました：…」の文。 */
  onAccepted: (text: string) => void
  /** 印の相手の患者を開く（入力は引き継がない）。 */
  onOpenOther: (patientId: PatientId, identity: string, name: string | null) => void
  onDirtyChange: (dirty: boolean) => void
}

type Phase = 'input' | 'sending' | 'unknown'

const REASON_MAX = 200

const fieldLabels = { departmentId: '診療科', attendingPhysician: '担当医', visitKind: '来院の種類' } as const
type Field = keyof typeof fieldLabels

export function AcceptPanel({ target, onCancel, onAccepted, onOpenOther, onDirtyChange }: Props) {
  const [options, setOptions] = useState<ReceptionOptions | null>(null)
  const [optionsError, setOptionsError] = useState<string | null>(null)
  const [departmentId, setDepartmentId] = useState('')
  const [physician, setPhysician] = useState('')
  const [visitKind, setVisitKind] = useState<VisitKind | ''>('')
  /** 印の相手がいるとき、「この患者で受け付ける」を選んだか。 */
  const [acknowledged, setAcknowledged] = useState(false)
  /** サーバーが 409 で返した、印の相手（帯2を読んだ後に付いた印）。 */
  const [serverLinks, setServerLinks] = useState<readonly { patientId: PatientId; patientNumber: string }[] | null>(null)
  /**
   * 409 same-day-encounter-exists を受けた：そのとき送った診療科と、既にある受付の受付時刻（分からなければ空）。
   * 409 は送った診療科についての答えなので、選んでいる診療科が違う間は注意と理由を出さず、理由も送らない。
   */
  const [sameDay, setSameDay] = useState<{ departmentId: string; acceptedAt: string | null } | null>(null)
  const [reason, setReason] = useState('')
  const [phase, setPhase] = useState<Phase>('input')
  const [errors, setErrors] = useState<Partial<Record<Field | 'sameDayReason', string>>>({})
  const [formError, setFormError] = useState<string | null>(null)
  const requestId = useRef(crypto.randomUUID())
  /** 結果が分からない失敗のときに、そのまま送り直す本文。 */
  const lastBody = useRef<CreateBody | null>(null)
  const firstRef = useRef<HTMLInputElement>(null)
  const ackRef = useRef<HTMLInputElement>(null)
  const physicianRef = useRef<HTMLSelectElement>(null)
  const visitRef = useRef<HTMLInputElement>(null)
  const reasonRef = useRef<HTMLInputElement>(null)
  const failureText = useFailureText()

  const links = serverLinks ?? target.linkedPatients
  const needsAck = links.length > 0
  /** 選んでいる診療科に、本日すでに受付がある（409 を受けた診療科と同じ）。 */
  const sameDayActive = sameDay !== null && sameDay.departmentId === departmentId
  const locked = phase !== 'input'

  useEffect(() => {
    onDirtyChange(departmentId !== '' || physician !== '' || visitKind !== '' || reason !== '' || phase === 'unknown')
  }, [departmentId, physician, visitKind, reason, phase, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])

  useEffect(() => {
    let live = true
    fetchOptions()
      .then((r) => {
        if (!live) return
        if (r.ok) setOptions(r.value)
        else setOptionsError('受付の選択肢を読み込めませんでした。時間をおいて、段を開き直してください。')
      })
      .catch((e: unknown) => {
        if (!live) return
        const text = failureText(e, '受付の選択肢を読み込めませんでした')
        if (text !== '') setOptionsError(text)
      })
    return () => {
      live = false
    }
  }, [failureText])

  // 開いたときのフォーカス（14.11節）：印があるときはその選択、なければ診療科。
  const focusedOnce = useRef(false)
  useEffect(() => {
    if (options === null || focusedOnce.current) return
    focusedOnce.current = true
    ;(needsAck ? ackRef.current : firstRef.current)?.focus()
  }, [options, needsAck])

  useEffect(() => {
    if (sameDay !== null) reasonRef.current?.focus()
  }, [sameDay])

  const empty = options !== null && (options.departments.length === 0 || options.physicians.length === 0)

  const send = async (body: CreateBody) => {
    lastBody.current = body
    setPhase('sending')
    setFormError(null)
    try {
      const r = await createEncounter(body)
      if (r.ok) {
        await finish(r.value.encounterId, body)
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'same-day-encounter-exists') {
        setSameDay({ departmentId: body.departmentId, acceptedAt: existingAcceptedAt(p.body) })
        setPhase('input')
      } else if (p.status === 409 && p.type === 'identity-link-acknowledgement-required') {
        setServerLinks(linkedPatientsOf(p.body))
        setAcknowledged(false)
        setPhase('input')
        ackRef.current?.focus()
      } else if (p.status === 409 && p.type === 'request-id-reused') {
        requestId.current = crypto.randomUUID()
        setFormError('受付できませんでした。入力を確かめて、もう一度［受付する］を押してください。')
        setPhase('input')
      } else if (p.status === 400) {
        setErrors({
          departmentId: p.errors.departmentId,
          attendingPhysician: p.errors.attendingPhysician,
          visitKind: p.errors.visitKind,
          sameDayReason: p.errors.sameDayReason,
        })
        setFormError('受付できませんでした。欄の近くの文を見て直してください。')
        // 中身を直して送るので、新しい requestId にする（7.1 の request-id-reused を避ける）。
        requestId.current = crypto.randomUUID()
        setPhase('input')
      } else if (p.status === 404) {
        setFormError('この患者を受け付けられませんでした。患者を開き直してください。')
        setPhase('input')
      } else {
        // 503 commit-outcome-unknown・temporarily-unavailable など：受付できたかどうか分からない。
        setPhase('unknown')
      }
    } catch (e) {
      if (e instanceof NetworkError) {
        setPhase('unknown')
        return
      }
      const text = failureText(e, '受付できませんでした。入力は残っています')
      setFormError(text === '' ? null : text)
      setPhase('input')
    }
  }

  /** 受け付けた後：受付時刻はサーバーの値で出す（読めなければ時刻を出さない）。 */
  const finish = async (encounterId: string, body: CreateBody) => {
    const departmentName = options?.departments.find((d) => d.id === body.departmentId)?.name ?? ''
    const physicianName = options?.physicians.find((s) => s.staffId === body.attendingPhysician)?.displayName ?? ''
    let time = ''
    try {
      const r = await fetchEncounter(encounterId)
      if (r.ok) time = `　${formatTime(r.value.acceptedAt)}`
    } catch {
      // 時刻だけを出さない（受付はできている）。
    }
    onAccepted(
      `受付しました：患者ID ${formatPatientNumber(target.patientNumber)} ${target.name}　${departmentName}　担当 ${physicianName}　${visitKindLabels[body.visitKind]}${time}`,
    )
  }

  const submit = () => {
    if (phase !== 'input' || options === null || empty) return
    const missing: Partial<Record<Field, string>> = {}
    if (departmentId === '') missing.departmentId = '診療科を選んでください'
    if (physician === '') missing.attendingPhysician = '担当医を選んでください'
    if (visitKind === '') missing.visitKind = '来院の種類を選んでください'
    setErrors(missing)
    if (needsAck && !acknowledged) {
      setFormError('同一人物の疑いの印がある患者です。この患者で受け付けるか、相手の患者を開くかを選んでください。')
      ackRef.current?.focus()
      return
    }
    if (missing.departmentId) return firstRef.current?.focus()
    if (missing.attendingPhysician) return physicianRef.current?.focus()
    if (missing.visitKind || visitKind === '') return visitRef.current?.focus()
    let sameDayReason: string | undefined
    if (sameDayActive) {
      const t = reason.trim()
      if (t === '' || t.length > REASON_MAX) return reasonRef.current?.focus()
      sameDayReason = t
    }
    // 409 の後の送信は中身が変わる（理由を付ける、または診療科を変える）ので、
    // 新しい requestId で送る（7.1 の request-id-reused を避ける）。
    if (sameDay !== null) requestId.current = crypto.randomUUID()
    void send({
      requestId: requestId.current,
      patientId: target.patientId,
      departmentId,
      attendingPhysician: physician,
      visitKind,
      ...(sameDayReason !== undefined ? { sameDayReason } : {}),
      identityLinkAcknowledged: needsAck && acknowledged,
    })
  }

  const onEnter = (e: KeyboardEvent) => {
    if (e.key === 'Enter' && !(e.target instanceof HTMLButtonElement)) {
      e.preventDefault()
      submit()
    }
  }

  const reasonTrimmed = reason.trim()
  const ackMissing = needsAck && !acknowledged

  return (
    <section aria-labelledby="accept-title" className="panel panel-attention" onKeyDown={locked ? undefined : onEnter}>
      <h2 id="accept-title">
        受付を作る　対象：患者ID <PatientNumber value={target.patientNumber} />　{target.name}（{target.nameKana}）{formatBirth(target.birthDate, target.age)}
      </h2>
      {options === null && optionsError === null && <p role="status">受付の選択肢を読み込んでいます…</p>}
      {optionsError !== null && <Notice kind="error">{optionsError}</Notice>}
      {empty && <Notice kind="error">受付に使う診療科（または担当医の候補）が登録されていません。管理者に知らせてください。</Notice>}
      {options !== null && (
        <>
          {needsAck && (
            <fieldset className="plain form-row">
              <legend className="label">同一人物の疑いの印があります</legend>
              <label className="choice">
                <input ref={ackRef} type="checkbox" checked={acknowledged} disabled={locked} onChange={(e) => setAcknowledged(e.target.checked)} />
                この患者（患者ID {formatPatientNumber(target.patientNumber)}）で受け付ける
              </label>
              {links.map((l) => {
                const name = 'name' in l ? (l.name as string | null) : null
                return (
                  <button
                    key={l.patientId}
                    type="button"
                    disabled={phase === 'sending'}
                    onClick={() => onOpenOther(l.patientId, `患者ID ${formatPatientNumber(l.patientNumber)}`, name)}
                  >
                    相手の患者（患者ID {formatPatientNumber(l.patientNumber)}）を開く
                  </button>
                )
              })}
            </fieldset>
          )}
          <fieldset className="plain form-row" aria-describedby={errors.departmentId ? 'accept-dept-error' : undefined}>
            <legend className="label">診療科*</legend>
            {options.departments.map((d, i) => (
              <label key={d.id} className="choice">
                <input
                  ref={i === 0 ? firstRef : undefined}
                  type="radio"
                  name="accept-department"
                  value={d.id}
                  checked={departmentId === d.id}
                  disabled={locked}
                  onChange={() => setDepartmentId(d.id)}
                />
                {d.name}
              </label>
            ))}
            {errors.departmentId && (
              <span id="accept-dept-error" className="field-error">
                {errors.departmentId}
              </span>
            )}
          </fieldset>
          <div className="form-row">
            <label htmlFor="accept-physician" className="label">
              担当医*
            </label>
            <select
              id="accept-physician"
              ref={physicianRef}
              value={physician}
              disabled={locked}
              aria-describedby={errors.attendingPhysician ? 'accept-physician-error' : undefined}
              onChange={(e) => setPhysician(e.target.value)}
            >
              <option value="">選んでください</option>
              {options.physicians.map((s) => (
                <option key={s.staffId} value={s.staffId}>
                  {s.displayName ?? '（名前のない職員）'}
                </option>
              ))}
            </select>
            {errors.attendingPhysician && (
              <span id="accept-physician-error" className="field-error">
                {errors.attendingPhysician}
              </span>
            )}
          </div>
          <fieldset className="plain form-row" aria-describedby={errors.visitKind ? 'accept-visit-error' : undefined}>
            <legend className="label">来院の種類*</legend>
            {(['first', 'return'] as const).map((k, i) => (
              <label key={k} className="choice">
                <input
                  ref={i === 0 ? visitRef : undefined}
                  type="radio"
                  name="accept-visit-kind"
                  value={k}
                  checked={visitKind === k}
                  disabled={locked}
                  onChange={() => setVisitKind(k)}
                />
                {visitKindLabels[k]}
              </label>
            ))}
            {errors.visitKind && (
              <span id="accept-visit-error" className="field-error">
                {errors.visitKind}
              </span>
            )}
          </fieldset>
          {sameDay !== null && sameDayActive && (
            <div className="notice notice-warning" role="status">
              <p>
                <strong className="notice-label">注意：</strong>
                この患者には、本日すでに同じ診療科（{options.departments.find((d) => d.id === sameDay.departmentId)?.name ?? '選んだ診療科'}）の受付があります
                {sameDay.acceptedAt !== null ? `（${formatTime(sameDay.acceptedAt)} 受付）` : ''}。
              </p>
              <div className="form-row">
                <label htmlFor="accept-reason">二つ目の受付を作るときは、理由を入れてください（{REASON_MAX}文字まで）</label>
                <input
                  id="accept-reason"
                  ref={reasonRef}
                  className="wide"
                  value={reason}
                  disabled={locked}
                  aria-describedby="accept-reason-hint"
                  onChange={(e) => setReason(e.target.value)}
                />
              </div>
              <p id="accept-reason-hint" className="field-hint">
                {reasonTrimmed === ''
                  ? '理由を入れると［理由を付けて受付する］を押せます'
                  : reasonTrimmed.length > REASON_MAX
                    ? `理由は${REASON_MAX}文字以内で入れてください（いま ${reasonTrimmed.length}文字）`
                    : `${reasonTrimmed.length}／${REASON_MAX}文字`}
              </p>
              {errors.sameDayReason && <span className="field-error">{errors.sameDayReason}</span>}
            </div>
          )}
          {formError !== null && <Notice kind="error">{formError}</Notice>}
          {phase === 'unknown' && (
            <Notice kind="warning">
              受付できたかどうか確かめられませんでした。［受付されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には受け付けません）。
            </Notice>
          )}
          <div className="form-actions">
            <button type="button" onClick={onCancel} disabled={phase !== 'input'}>
              やめる
            </button>
            <span className="spacer" />
            {ackMissing && <span className="field-hint">先に、この患者で受け付けるかを選んでください</span>}
            {phase === 'unknown' ? (
              <button type="button" className="primary" onClick={() => lastBody.current !== null && void send(lastBody.current)}>
                受付されたか確かめる
              </button>
            ) : (
              <button
                type="button"
                className="primary"
                disabled={phase === 'sending' || empty || ackMissing || (sameDayActive && (reasonTrimmed === '' || reasonTrimmed.length > REASON_MAX))}
                onClick={submit}
              >
                {phase === 'sending' ? '受け付けています…' : sameDayActive ? '理由を付けて受付する' : '受付する'}
              </button>
            )}
          </div>
        </>
      )}
    </section>
  )
}
