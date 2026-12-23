// 確定した記録への追記の画面の部品（#548。docs/specs/record-addenda.md 9節の AD-1〜AD-6）。画面X（ExamScreen）と画面H（HistoryScreen）が、
// 元の記録のカードの直下に置く。要求の patientId・encounterId は、呼ぶ側がカードを出した応答の値（画面X は開いた受付、画面H は行の受付）だけを渡す（AD-1）。
// baseVersionId はカードに出ている元の版の ID、版・試み・revision は操作した下書きのカードの値をそのまま送る（RC-2）。
// 出し分けは表示の補助で、許可はサーバーが決める（ADR-0005。書いた医師でなければ 403）。
import { useEffect, useRef, useState } from 'react'
import { ForbiddenError, staffName, type PatientDetail, type StaffRef } from '../patients/api'
import { useFailureText } from '../patients/env'
import { Dialog, Notice } from '../ui'
import { addendumBand, addendumBillingNote, liveAddendaBadge, staleVersionNote } from './addendumFormat'
import { PatientLine, ReasonDialogFrame, ReasonField, VoidedContent } from './CorrectionParts'
import { revealBelowHeader } from './reveal'
import {
  allBlank,
  createAddendum,
  discardDraft,
  fieldMaxLength,
  finalizeRecord,
  saveAddendumDraft,
  soapFields,
  soapLabels,
  voidRecord,
  type AddendumEntry,
  type Soap,
  type SoapField,
} from './api'

/** 追記の下書きのカード（自分の下書き。中身つき）。 */
export type AddendumDraftCard = Soap & {
  readonly recordId: string
  readonly versionNumber: number
  readonly attemptNumber: number
  readonly revision: number
  readonly correctionReason: string | null
  /** この追記が指す元の版の番号（作成のときに送った版。元を後で訂正しても変わらない。AD-2・AD-4）。 */
  readonly addendumOfVersionNumber: number
}

export type AddendaOriginal = {
  readonly recordId: string
  /** カードに出ている元の版（追記の作成の baseVersionId）。 */
  readonly versionId: string
  readonly versionNumber: number
  readonly voided: boolean
  /** 見出しに出す元の記録の名前（例：「記録1」「診療の日時 2026/12/01 09:00 の記録」）。 */
  readonly label: string
}

type Props = {
  readonly original: AddendaOriginal
  readonly patient: PatientDetail
  readonly encounterId: string
  /** 確定した追記（取消したものを含みうる）。 */
  readonly addenda: readonly AddendumEntry[]
  readonly myDrafts: readonly AddendumDraftCard[]
  readonly otherDraftAuthors: readonly StaffRef[]
  /** 一覧から除いた取消した追記の件数（画面H の既定。中身なし）。 */
  readonly hiddenVoidedCount?: number
  /** 医師で、追記を書ける画面か（表示の補助）。 */
  readonly canWrite: boolean
  readonly onChanged: () => Promise<void> | void
  readonly onDirtyChange?: (dirty: boolean) => void
}

function newRequestId(): string {
  return crypto.randomUUID()
}

type Message = { readonly kind: 'done' | 'error' | 'warning'; readonly text: string }

/** 追記の、中身のある欄だけ（追記の多くは1欄。空の欄は出さない）。 */
function AddendumSoap({ soap }: { soap: Soap }) {
  return (
    <>
      {soapFields.filter((f) => soap[f].trim() !== '').map((f) => (
        <div key={f}>
          <h6>{soapLabels[f]}</h6>
          <p className="soap-text">{soap[f]}</p>
        </div>
      ))}
    </>
  )
}

export function AddendaSection({ original, patient, encounterId, addenda, myDrafts, otherDraftAuthors, hiddenVoidedCount = 0, canWrite, onChanged, onDirtyChange }: Props) {
  const failure = useFailureText()
  const [creating, setCreating] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  // 操作の結果は、押した元の記録のカードの中（この節）に出し、そこまで画面を動かしてフォーカスを移す（UI-6-2。#548 の画面の確認の必須2）。
  const noticeRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (message === null) return
    revealBelowHeader(noticeRef.current)
    noticeRef.current?.focus({ preventScroll: true })
  }, [message])
  // 作った追記の下書きの S の欄にフォーカスを置く（UI-7-4。#548 の画面の確認の推奨1）。
  const [createdId, setCreatedId] = useState<string | null>(null)
  const [voidTarget, setVoidTarget] = useState<{ addendum: AddendumEntry; requestId: string; sending: boolean; error: string | null } | null>(null)
  const live = addenda.filter((a) => a.status === 'finalized' && a.voiding === null)
  const voided = addenda.filter((a) => a.status === 'finalized' && a.voiding !== null)
  const createRequest = useRef<string | null>(null)

  const startAddendum = async () => {
    setMessage(null)
    setCreatedId(null)
    setCreating(true)
    createRequest.current ??= newRequestId()
    try {
      const r = await createAddendum(original.recordId, { requestId: createRequest.current, patientId: patient.patientId, encounterId, baseVersionId: original.versionId })
      createRequest.current = null
      if (!r.ok) {
        switch (r.problem.type) {
          case 'open-draft-exists':
            setMessage({ kind: 'warning', text: 'この記録には、確定していないあなたの追記があります。下に出ている下書きに書いてください。' })
            break
          case 'version-not-latest':
            setMessage({ kind: 'warning', text: 'この記録には、画面で見ている版より新しい版があります（別の画面で訂正した可能性があります）。一覧を読み直しました。もう一度［追記する］を押してください。' })
            break
          case 'record-voided':
            setMessage({ kind: 'error', text: 'この記録は取消されているため、追記できません。' })
            break
          case 'record-context-mismatch':
            setMessage({ kind: 'error', text: 'この画面は、開いている患者・受付と合いません。追記を作っていません。受付一覧から開き直してください。' })
            break
          default:
            setMessage({ kind: 'error', text: r.problem.status === 403 ? '追記を書けるのは医師だけです。' : '追記を始められませんでした。開き直して、もう一度試してください。' })
        }
        await onChanged()
        return
      }
      setCreatedId(r.value.recordId)
      await onChanged()
    } catch (error) {
      setMessage({ kind: 'error', text: failure(error, '追記を始められませんでした') })
    } finally {
      setCreating(false)
    }
  }

  const sendVoid = async (reason: string) => {
    if (voidTarget === null || voidTarget.addendum.versionId === null) return
    const t = voidTarget
    setVoidTarget({ ...t, sending: true, error: null })
    try {
      const r = await voidRecord(t.addendum.recordId, { requestId: t.requestId, patientId: patient.patientId, encounterId, versionId: t.addendum.versionId!, reason })
      if (!r.ok) {
        if (r.problem.status === 400) {
          setVoidTarget({ ...t, sending: false, error: '取消の理由を入れてください（500文字まで）。' })
          return
        }
        setVoidTarget(null)
        setMessage({
          kind: 'error',
          text: r.problem.type === 'not-record-author' ? '追記を取消できるのは、その追記を書いた医師だけです。' : '追記を取消できませんでした。一覧を読み直しました。',
        })
        await onChanged()
        return
      }
      setVoidTarget(null)
      setMessage({ kind: 'done', text: `${original.label}への追記（書いた職員：${staffName(t.addendum.author)}）を取消しました。元の記録は変わりません。` })
      await onChanged()
    } catch (error) {
      setVoidTarget(null)
      setMessage({
        kind: 'error',
        text: error instanceof ForbiddenError ? '追記を取消できるのは、その追記を書いた医師だけです。' : failure(error, '追記を取消できませんでした'),
      })
    }
  }

  return (
    <section className="addenda" aria-label={`${original.label}の追記`} data-original-record-id={original.recordId}>
      {liveAddendaBadge(addenda) !== null && <p className="addenda-badge">{liveAddendaBadge(addenda)}</p>}
      {otherDraftAuthors.length > 0 && (
        <p className="field-hint">
          他の医師（{otherDraftAuthors.map(staffName).join('、')}）が、この記録に追記を書いています（確定前）。中身は書いた医師だけが見られます。
        </p>
      )}
      {live.map((a) => (
        <article key={a.recordId} className="addendum" data-addendum-record-id={a.recordId}>
          <h5>
            {addendumBand(a)}　書いた職員：{staffName(a.author)}
          </h5>
          {staleVersionNote(a, original.versionNumber) !== null && <p className="field-hint">{staleVersionNote(a, original.versionNumber)}</p>}
          <AddendumSoap soap={a} />
          {/* 追記を取消せるのは書いた医師だけなので、書き手にだけ出す（表示の補助。最後はサーバーの 403。#548 の画面の確認の必須2） */}
          {canWrite && a.writtenByMe && (
            <div className="form-actions">
              <span className="spacer" />
              <button type="button" className="danger" onClick={() => setVoidTarget({ addendum: a, requestId: newRequestId(), sending: false, error: null })}>
                この追記を取消にする
              </button>
            </div>
          )}
        </article>
      ))}
      {voided.length > 0 && (
        <details className="addenda-voided">
          <summary>取消した追記（{voided.length}件）</summary>
          {voided.map((a) => (
            <article key={a.recordId} className="addendum voided" data-addendum-record-id={a.recordId}>
              <h5 className="voided-band">
                {addendumBand(a)}　書いた職員：{staffName(a.author)}
              </h5>
              {a.voiding !== null && <VoidedContent voiding={a.voiding} soap={a} />}
            </article>
          ))}
        </details>
      )}
      {hiddenVoidedCount > 0 && <p className="field-hint">取消した追記が{hiddenVoidedCount}件あります（［取消を表示］に印を付けて絞り込むと見られます）。</p>}

      {myDrafts.map((d) => (
        <AddendumDraftEditor
          key={`${d.recordId}:${d.versionNumber}:${d.attemptNumber}`}
          draft={d}
          original={original}
          patient={patient}
          encounterId={encounterId}
          onChanged={onChanged}
          onDirtyChange={onDirtyChange}
          focusOnMount={createdId === d.recordId}
        />
      ))}

      {canWrite && !original.voided && myDrafts.length === 0 && (
        <div className="form-actions">
          <button type="button" disabled={creating} onClick={() => void startAddendum()}>
            追記する
          </button>
          <span className="field-hint">確定した記録は書き換わりません。後から分かったことを、この記録に結び付けて足します。</span>
        </div>
      )}
      <div ref={noticeRef} tabIndex={-1} className="addenda-notice">
        {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
      </div>

      {voidTarget !== null && (
        <ReasonDialogFrame
          title="追記を取消にする"
          patient={patient}
          lines={[`${original.label}への${addendumBand(voidTarget.addendum)}　書いた職員：${staffName(voidTarget.addendum.author)}`]}
          reasonLabel="取消の理由*"
          actionLabel="取消にする"
          sendingLabel="取消しています…"
          sending={voidTarget.sending}
          error={voidTarget.error}
          onCancel={() => setVoidTarget(null)}
          onSubmit={(reason) => void sendVoid(reason)}
        >
          <div className="confirm-content">
            <AddendumSoap soap={voidTarget.addendum} />
          </div>
          <p>取消した追記は消えません。「取消」の印と理由をつけて残り、元に戻せません。元の記録は変わりません。</p>
        </ReasonDialogFrame>
      )}
    </section>
  )
}

type Phase = { kind: 'idle' } | { kind: 'saving' } | { kind: 'confirm'; sending: boolean; requestId: string } | { kind: 'discard'; sending: boolean; error: string | null }

/** 追記の下書きのカード（AD-2：元の記録のカードの直下に入れ子で、見出しに元の記録・版と患者を出す）。 */
function AddendumDraftEditor({
  draft,
  original,
  patient,
  encounterId,
  onChanged,
  onDirtyChange,
  focusOnMount,
}: {
  draft: AddendumDraftCard
  original: AddendaOriginal
  patient: PatientDetail
  encounterId: string
  onChanged: () => Promise<void> | void
  onDirtyChange?: (dirty: boolean) => void
  /** ［追記する］で作ったばかりの下書きなら、S の欄にフォーカスを置く（UI-7-4）。 */
  focusOnMount: boolean
}) {
  const failure = useFailureText()
  const [form, setForm] = useState<Soap>({ subjective: draft.subjective, objective: draft.objective, assessment: draft.assessment, plan: draft.plan })
  const [reason, setReason] = useState(draft.correctionReason ?? '')
  const [revision, setRevision] = useState(draft.revision)
  const [saved, setSaved] = useState<Soap>(form)
  const [savedReason, setSavedReason] = useState(reason)
  const [phase, setPhase] = useState<Phase>({ kind: 'idle' })
  const [error, setError] = useState<string | null>(null)
  // 追記の多くは S か O の1欄で足りるので、A・P は既定で畳む（中身があれば開く。record-addenda.md 9節）。
  const [showAll, setShowAll] = useState(draft.assessment !== '' || draft.plan !== '')
  const subjectiveRef = useRef<HTMLTextAreaElement>(null)
  const assessmentRef = useRef<HTMLTextAreaElement>(null)
  const focusFirst = useRef(focusOnMount)
  useEffect(() => {
    if (focusFirst.current) subjectiveRef.current?.focus()
    focusFirst.current = false
  }, [])
  // ［A（評価）・P（計画）の欄も開く］を押したら、開いた A の欄にフォーカスを移す（押したボタンは消えるため。UI-7-4）。
  const focusAssessment = useRef(false)
  useEffect(() => {
    if (showAll && focusAssessment.current) assessmentRef.current?.focus()
    focusAssessment.current = false
  }, [showAll])
  const isCorrection = draft.versionNumber >= 2
  const dirty = soapFields.some((f) => form[f] !== saved[f]) || (isCorrection && reason !== savedReason)

  // 呼ぶ側の関数は描画ごとに変わりうるので、最新のものを ref に持ち、書きかけの有無が変わったときだけ知らせる（描画の繰り返しを起こさない）。
  const dirtyChange = useRef(onDirtyChange)
  useEffect(() => {
    dirtyChange.current = onDirtyChange
  })
  useEffect(() => {
    dirtyChange.current?.(dirty)
  }, [dirty])
  useEffect(() => () => dirtyChange.current?.(false), [])

  const body = { ...form, patientId: patient.patientId, encounterId, expectedRevision: revision, ...(isCorrection ? { correctionReason: reason } : {}) }

  const save = async (): Promise<number | null> => {
    setError(null)
    setPhase({ kind: 'saving' })
    try {
      const r = await saveAddendumDraft(draft.recordId, body)
      if (!r.ok) {
        setError(
          r.problem.type === 'draft-revision-conflict'
            ? 'この追記の下書きは別の画面で保存されています。一覧を読み直してから書いてください（いま書いた内容は、この欄に残っています）。'
            : r.problem.type === 'record-context-mismatch'
              ? 'この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。'
              : r.problem.status === 403
                ? 'この下書きは別の利用者のものなので、保存できません。'
                : '追記を保存できませんでした。',
        )
        setPhase({ kind: 'idle' })
        return null
      }
      setRevision(r.value.revision)
      setSaved(form)
      setSavedReason(reason)
      setPhase({ kind: 'idle' })
      return r.value.revision
    } catch (e) {
      setError(failure(e, '追記を保存できませんでした'))
      setPhase({ kind: 'idle' })
      return null
    }
  }

  const openConfirm = async () => {
    const current = dirty ? await save() : revision
    if (current === null) return
    setPhase({ kind: 'confirm', sending: false, requestId: newRequestId() })
  }

  const sendFinalize = async (requestId: string) => {
    setPhase({ kind: 'confirm', sending: true, requestId })
    try {
      const r = await finalizeRecord(draft.recordId, { requestId, patientId: patient.patientId, encounterId, expectedRevision: revision })
      if (!r.ok) {
        setPhase({ kind: 'idle' })
        setError(
          r.problem.type === 'all-fields-empty'
            ? 'どの欄も空のため、確定できません。'
            : r.problem.type === 'correction-reason-required'
              ? '訂正の理由を入れてください。'
              : r.problem.type === 'record-voided'
                ? '元の記録が取消されているため、追記を確定できません。'
                : '追記を確定できませんでした。一覧を読み直してから、もう一度試してください。',
        )
        return
      }
      setPhase({ kind: 'idle' })
      onDirtyChange?.(false)
      await onChanged()
    } catch (e) {
      setPhase({ kind: 'idle' })
      setError(failure(e, '追記を確定できたかどうか分かりません。一覧を読み直して確かめてください'))
    }
  }

  const sendDiscard = async (why: string) => {
    setPhase({ kind: 'discard', sending: true, error: null })
    try {
      const r = await discardDraft(draft.recordId, {
        patientId: patient.patientId,
        encounterId,
        versionNumber: draft.versionNumber,
        attemptNumber: draft.attemptNumber,
        expectedRevision: revision,
        reason: why,
      })
      if (!r.ok) {
        if (r.problem.status === 400) {
          setPhase({ kind: 'discard', sending: false, error: '破棄の理由を入れてください（500文字まで）。' })
          return
        }
        setPhase({ kind: 'idle' })
        setError('追記の下書きを破棄できませんでした。一覧を読み直してから、もう一度試してください。')
        return
      }
      setPhase({ kind: 'idle' })
      onDirtyChange?.(false)
      await onChanged()
    } catch (e) {
      setPhase({ kind: 'idle' })
      setError(failure(e, '追記の下書きを破棄できませんでした'))
    }
  }

  const fields: readonly SoapField[] = showAll ? soapFields : ['subjective', 'objective']
  // 見出しと確定の確かめには、元の今の版ではなく、この追記が実際に指す版を出す（下書きの後に元が訂正されても読み違えない。AD-2・AD-4、HZ-149）。
  const target = `${original.label} 第${draft.addendumOfVersionNumber}版への追記`
  const title = `追記（${isCorrection ? `訂正の下書き・第${draft.versionNumber}版` : '下書き'}）：${target}`
  const stale = staleVersionNote(draft, original.versionNumber)
  const busy = phase.kind === 'saving' || (phase.kind === 'confirm' && phase.sending)

  return (
    <article className="addendum addendum-draft" data-addendum-record-id={draft.recordId}>
      <h5>{title}</h5>
      <PatientLine patient={patient} />
      {stale !== null && <Notice kind="warning">{stale}。今の版の中身を読み直してから確定してください。</Notice>}
      <p className="field-hint">{addendumBillingNote}</p>
      {fields.map((f) => (
        <div key={f} className="soap-box">
          <label htmlFor={`addendum-${draft.recordId}-${f}`}>{soapLabels[f]}</label>
          <textarea
            id={`addendum-${draft.recordId}-${f}`}
            ref={f === 'subjective' ? subjectiveRef : f === 'assessment' ? assessmentRef : undefined}
            rows={4}
            value={form[f]}
            maxLength={fieldMaxLength}
            onChange={(e) => setForm({ ...form, [f]: e.target.value })}
          />
        </div>
      ))}
      {!showAll && (
        <button
          type="button"
          onClick={() => {
            focusAssessment.current = true
            setShowAll(true)
          }}
        >
          A（評価）・P（計画）の欄も開く
        </button>
      )}
      {isCorrection && <ReasonField id={`addendum-${draft.recordId}-reason`} label="訂正の理由*" value={reason} onChange={setReason} />}
      {error !== null && <Notice kind="error">{error}</Notice>}
      {phase.kind === 'saving' && <p role="status">保存しています…</p>}
      <div className="form-actions">
        <button type="button" disabled={busy || !dirty} onClick={() => void save()}>
          下書きを保存する
        </button>
        <button type="button" className="primary" disabled={busy || allBlank(form)} onClick={() => void openConfirm()}>
          確定へ進む
        </button>
        {allBlank(form) && <span className="field-hint">どれかの欄を書くと確定へ進めます</span>}
        <span className="spacer" />
        <button type="button" className="danger" disabled={busy} onClick={() => setPhase({ kind: 'discard', sending: false, error: null })}>
          追記の下書きを破棄する
        </button>
      </div>

      {phase.kind === 'confirm' && (
        <Dialog title="追記を確定する" onCancel={phase.sending ? undefined : () => setPhase({ kind: 'idle' })} focusTitle fit>
          <PatientLine patient={patient} />
          <p>
            {target}
            {isCorrection ? `（訂正・第${draft.versionNumber}版）` : ''}
          </p>
          {stale !== null && <Notice kind="warning">{stale}。今の版の中身を読み直してから確定してください。</Notice>}
          <div className="confirm-content" role="region" tabIndex={0} aria-label="確定する追記の内容">
            <AddendumSoap soap={form} />
          </div>
          <p>確定した追記は書き換わりません。元の記録の中身と確定日時は変わりません。{addendumBillingNote}</p>
          {phase.sending && <p role="status">確定しています…</p>}
          <div className="dialog-actions">
            <button type="button" disabled={phase.sending} onClick={() => setPhase({ kind: 'idle' })}>
              戻る
            </button>
            <span className="spacer" />
            <button type="button" className="primary" disabled={phase.sending} onClick={() => void sendFinalize(phase.requestId)}>
              確定する
            </button>
          </div>
        </Dialog>
      )}
      {phase.kind === 'discard' && (
        <ReasonDialogFrame
          title="追記の下書きを破棄する"
          patient={patient}
          lines={[title]}
          reasonLabel="破棄の理由*"
          actionLabel="破棄する"
          sendingLabel="破棄しています…"
          sending={phase.sending}
          error={phase.error}
          onCancel={() => setPhase({ kind: 'idle' })}
          onSubmit={(why) => void sendDiscard(why)}
        >
          <p>破棄した下書きは消えません。「破棄」の印と理由をつけて残り、元に戻せません。</p>
        </ReasonDialogFrame>
      )}
    </article>
  )
}
