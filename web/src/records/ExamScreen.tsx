// 画面X：診察画面（SOAP の下書き・確定）と、画面X2：確定の確かめ（docs/specs/visit-flow.md 14.6・14.7節）。
// この画面は、開いた受付の encounterId と、その受付の患者（帯2と同じ患者）だけを要求に入れる（REQ-301 の1、NFR-027 の3）。
// 受付の患者と帯2の患者が違えば、何も出さない（別の患者の記録を書かせない）。別の患者を開いたら、この画面は閉じる（Workspace が閉じる）。
// 下書きはサーバーに保存し、画面の状態に頼らない（REQ-303 の2・5）。入力が止まって3秒・欄を離れたとき・画面を離れるときに保存する。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type RefObject, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type ApiResult, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Dialog, Notice, PatientNumber } from '../patients/ui'
import { PrescriptionPanel, type PrescriptionSummary } from '../prescriptions/PrescriptionPanel'
import { fetchEncounter, type EncounterDetail } from '../reception/api'
import { formatTime, statusLabels, visitKindLabels } from '../reception/format'
import {
  allBlank,
  createRecord,
  existingRecordId,
  fetchRecords,
  fieldMaxLength,
  finalizeRecord,
  saveDraft,
  soapFields,
  soapLabels,
  startExamination,
  type EncounterRecords,
  type MyDraft,
  type Soap,
  type SoapField,
} from './api'

type Props = {
  encounterId: string
  /** 帯2で開いている患者（この画面の要求の patientId はこの患者）。 */
  patient: PatientDetail
  onBack: () => void
  /** 保存していない入力があるか（Workspace が画面を離れる前の確かめに使う）。 */
  onDirtyChange: (dirty: boolean) => void
  /** 画面を離れる前に呼ぶ保存（保存できた・保存するものがなければ true）。 */
  registerFlush: (flush: (() => Promise<boolean>) | null) => void
  /** 節K2（既往歴・他院の処方薬。docs/specs/patient-background.md 13.5節）。受付の見出しの下・4欄の上に置く。 */
  background?: ReactNode
  /** 処方の面（docs/specs/prescriptions-ui.md 2.1節）を出すか（処方を読む権限 order.confirm.view。医師だけ）。表示の補助で、許可はサーバー。 */
  canPrescribe?: boolean
  /** 帯2と同じアレルギーの文（処方の確定の確かめに出す。prescriptions-ui.md 5節）。 */
  allergyText?: string
  /** 帯2のアレルギーを読み直す（処方のタブに移ったとき・確定の確かめを開いたとき。R2）。 */
  onRereadAllergy?: () => void
}

const emptySoap: Soap = { subjective: '', objective: '', assessment: '', plan: '' }

/** 自動の保存までの待ち（最後の入力から。14.6節）。 */
const autosaveDelayMs = 3000

/** 書けない理由（4欄を読むだけにする）。 */
type Block =
  | { kind: 'mismatch' }
  | { kind: 'not-author' }
  | { kind: 'cancelled' }
  | { kind: 'conflict'; server: MyDraft; at: string }
  | { kind: 'unknown-finalize' }

/** 開いている下書き（まだ記録がなければ recordId が null）。 */
type Draft = { recordId: string | null; revision: number; saved: Soap; clinicalAt: string; lastDraftedAt: string | null; outside: boolean }

type SaveState = { kind: 'clean' } | { kind: 'saving' } | { kind: 'saved'; at: string } | { kind: 'failed'; message: string }

type Confirm = { recordId: string; revision: number; soap: Soap; clinicalAt: string; requestId: string; phase: 'confirm' | 'sending' | 'unknown' }

const tokyoParts = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })

function tokyo(iso: string): { date: string; time: string; input: string } | null {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return null
  const p = Object.fromEntries(tokyoParts.formatToParts(d).map((x) => [x.type, x.value]))
  const hour = p.hour === '24' ? '00' : p.hour
  return { date: `${p.year}/${p.month}/${p.day}`, time: `${hour}:${p.minute}`, input: `${p.year}-${p.month}-${p.day}T${hour}:${p.minute}` }
}

function formatClinical(iso: string): string {
  const t = tokyo(iso)
  return t === null ? iso : `${t.date} ${t.time}`
}

/** datetime-local の値（日本時間として読む）を、時差つきの ISO 8601 にする。読めなければ null。 */
function fromTokyoInput(value: string): string | null {
  return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(value) ? `${value}:00+09:00` : null
}

function sameSoap(a: Soap, b: Soap): boolean {
  return soapFields.every((f) => a[f] === b[f])
}

function newRequestId(): string {
  return crypto.randomUUID()
}

export function ExamScreen({ encounterId, patient, onBack, onDirtyChange, registerFlush, background, canPrescribe = false, allergyText = '', onRereadAllergy }: Props) {
  const env = useContext(PatientsEnvContext)
  const [encounter, setEncounter] = useState<EncounterDetail | null>(null)
  const [records, setRecords] = useState<EncounterRecords | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [draft, setDraft] = useState<Draft | null>(null)
  const [form, setForm] = useState<Soap>(emptySoap)
  const [clinicalInput, setClinicalInput] = useState<string | null>(null)
  const [save, setSave] = useState<SaveState>({ kind: 'clean' })
  const [block, setBlock] = useState<Block | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [clinicalMessage, setClinicalMessage] = useState<string | null>(null)
  const [startInfo, setStartInfo] = useState<string | null>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [finalizedNotice, setFinalizedNotice] = useState<string | null>(null)
  /** 確定した記録がある受付で、［この受付に新しい記録を書く］を押したか（押すまで4欄を出さない。14.6節）。 */
  const [composingNew, setComposingNew] = useState(false)
  const createRequestId = useRef(newRequestId())
  /** 結果が分からない確定（同じ requestId・同じ revision で送り直すだけにする。ADR-0012、14.7節）。 */
  const [unknownFinalize, setUnknownFinalize] = useState<Confirm | null>(null)
  const saving = useRef<Promise<Draft | null> | null>(null)
  /** 記録と処方のタブ（prescriptions-ui.md 2.1節）。2つの面は同時に作り、切り替えでは隠すだけにする。 */
  const [tab, setTab] = useState<'record' | 'prescription'>('record')
  const [rxSummary, setRxSummary] = useState<PrescriptionSummary>(null)
  const [rxDirty, setRxDirty] = useState(false)
  const rxFlush = useRef<(() => Promise<boolean>) | null>(null)
  const registerRxFlush = useCallback((flush: (() => Promise<boolean>) | null) => {
    rxFlush.current = flush
  }, [])
  // 保存の処理（非同期）が、描いた後の最新の入力・下書き・状態を読むための写し。描く処理の中では書かない。
  const formRef = useRef(form)
  const draftRef = useRef(draft)
  const clinicalRef = useRef(clinicalInput)
  const blockRef = useRef(block)
  useLayoutEffect(() => {
    formRef.current = form
    draftRef.current = draft
    clinicalRef.current = clinicalInput
    blockRef.current = block
  })
  const backRef = useRef<HTMLButtonElement>(null)
  const startRef = useRef<HTMLButtonElement>(null)
  const firstFieldRef = useRef<HTMLTextAreaElement>(null)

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

  /** 受付と記録を読み直す。自分の下書きがあれば、それを開く（入力は読み直した内容にする）。 */
  const loadAll = useCallback(async (): Promise<EncounterRecords | null> => {
    try {
      const [e, r] = await Promise.all([fetchEncounter(encounterId), fetchRecords(encounterId)])
      if (!e.ok || !r.ok) {
        setLoadError('この受付の診察画面を開けませんでした。受付一覧から開き直してください。')
        return null
      }
      // 受付の患者が帯2の患者と違えば、何も出さない（取り違えを防ぐ。14.2節）。
      if (e.value.patientId !== patient.patientId || r.value.patientId !== patient.patientId || r.value.encounterId !== encounterId) {
        setLoadError('この受付は、開いている患者のものではありません。受付一覧から開き直してください。')
        return null
      }
      setEncounter(e.value)
      setRecords(r.value)
      return r.value
    } catch (error) {
      setLoadError(failure(error, '診察画面を開けませんでした'))
      return null
    }
  }, [encounterId, patient.patientId, failure])

  const takeDraft = useCallback((mine: MyDraft | undefined, acceptedAt: string) => {
    const next: Draft =
      mine === undefined
        ? { recordId: null, revision: 0, saved: emptySoap, clinicalAt: acceptedAt, lastDraftedAt: null, outside: false }
        : { recordId: mine.recordId, revision: mine.revision, saved: mine, clinicalAt: mine.clinicalAt, lastDraftedAt: mine.lastDraftedAt, outside: mine.clinicalAtOutsideServiceDate }
    setDraft(next)
    setForm({ subjective: next.saved.subjective, objective: next.saved.objective, assessment: next.saved.assessment, plan: next.saved.plan })
    setClinicalInput(null)
    setSave({ kind: 'clean' })
  }, [])

  useEffect(() => {
    let alive = true
    void (async () => {
      const r = await loadAll()
      if (!alive || r === null) return
      const e = await fetchEncounter(encounterId).catch(() => null)
      if (!alive || e === null || !e.ok) return
      takeDraft(r.myDrafts[0], e.value.acceptedAt)
    })()
    return () => {
      alive = false
    }
  }, [loadAll, takeDraft, encounterId])

  /** 送る診療の日時（ref だけを読む。saveNow の依存に入れなくてよい）。 */
  const clinicalAtToSend = (): string | null => {
    const d = draftRef.current
    if (d === null) return null
    if (clinicalRef.current === null) return d.clinicalAt
    return fromTokyoInput(clinicalRef.current)
  }

  const dirty =
    draft !== null && (!sameSoap(form, draft.saved) || (clinicalInput !== null && fromTokyoInput(clinicalInput) !== null && clinicalInput !== tokyo(draft.clinicalAt)?.input))

  useEffect(() => {
    onDirtyChange(dirty || rxDirty)
  }, [dirty, rxDirty, onDirtyChange])

  /** 失敗の応答を受ける（保存・作成で共通）。 */
  const onProblem = useCallback(
    async (problem: Problem, what: string): Promise<void> => {
      if (problem.type === 'record-context-mismatch') {
        setBlock({ kind: 'mismatch' })
        return
      }
      if (problem.type === 'not-draft-author') {
        setBlock({ kind: 'not-author' })
        return
      }
      if (problem.type === 'encounter-cancelled') {
        setBlock({ kind: 'cancelled' })
        return
      }
      if (problem.type === 'draft-revision-conflict' || problem.type === 'open-draft-exists') {
        const r = await loadAll()
        const server = r?.myDrafts.find((d) => problem.type === 'open-draft-exists' ? d.recordId === existingRecordId(problem.body) : d.recordId === draftRef.current?.recordId)
        if (server !== undefined) {
          setBlock({ kind: 'conflict', server, at: server.lastDraftedAt })
          return
        }
      }
      if (problem.type === 'draft-already-finalized') {
        setMessage('この記録は、既に確定されています（別の画面で確定した可能性があります）。')
        const r = await loadAll()
        if (r !== null && encounter !== null) takeDraft(r.myDrafts[0], encounter.acceptedAt)
        return
      }
      if (problem.errors.clinicalAt !== undefined) {
        setClinicalMessage(problem.errors.clinicalAt)
        setSave({ kind: 'failed', message: '保存できませんでした（下を見てください）' })
        return
      }
      setSave({ kind: 'failed', message: `${what}（下を見てください）` })
      setMessage(`${what}。入力を確かめて、もう一度保存してください。`)
    },
    [loadAll, encounter, takeDraft],
  )

  /** 今の入力を下書きとして保存し、保存できた下書きを返す（保存するものがなければ今の下書き）。保存できなければ null。重ならないよう1件ずつ送る。 */
  const saveDraftNow = useCallback(async (): Promise<Draft | null> => {
    while (saving.current !== null) await saving.current
    const run = (async (): Promise<Draft | null> => {
      const d = draftRef.current
      if (d === null || blockRef.current !== null) return null
      const content = formRef.current
      const clinicalAt = clinicalAtToSend()
      if (clinicalAt === null) {
        setClinicalMessage('診療の日時を正しく入れてください')
        return null
      }
      if (new Date(clinicalAt).getTime() > Date.now()) {
        setClinicalMessage('今より後の日時は入れられません')
        return null
      }
      if (sameSoap(content, d.saved) && clinicalAt === d.clinicalAt) return d
      setSave({ kind: 'saving' })
      try {
        let recordId = d.recordId
        let revision = d.revision
        if (recordId === null) {
          // 最初の保存で記録を作る（画面を開いただけ・診察を始めただけでは作らない。記録を作ると受付を取り消せなくなる。14.6節）。
          const created = await createRecord(encounterId, patient.patientId, createRequestId.current)
          if (!created.ok) {
            await onProblem(created.problem, '保存できませんでした')
            return null
          }
          recordId = created.value.recordId
          revision = created.value.revision
          draftRef.current = { ...d, recordId, revision }
          setDraft(draftRef.current)
        }
        const result: ApiResult<{ revision: number; lastDraftedAt: string; clinicalAtOutsideServiceDate: boolean }> = await saveDraft(recordId, {
          patientId: patient.patientId,
          encounterId,
          expectedRevision: revision,
          clinicalAt,
          ...content,
        })
        if (!result.ok) {
          await onProblem(result.problem, '保存できませんでした')
          return null
        }
        const next: Draft = { recordId, revision: result.value.revision, saved: content, clinicalAt, lastDraftedAt: result.value.lastDraftedAt, outside: result.value.clinicalAtOutsideServiceDate }
        draftRef.current = next // 続けて確定の確かめを開くときに、描き直しを待たずに使う
        setDraft(next)
        if (clinicalRef.current !== null && fromTokyoInput(clinicalRef.current) === clinicalAt) setClinicalInput(null)
        setClinicalMessage(null)
        setSave({ kind: 'saved', at: result.value.lastDraftedAt })
        return next
      } catch (error) {
        const text = failure(error, '保存できませんでした')
        setSave({ kind: 'failed', message: '保存できませんでした（下を見てください）' })
        if (text !== '') setMessage(text)
        return null
      }
    })()
    saving.current = run
    try {
      return await run
    } finally {
      if (saving.current === run) saving.current = null
    }
  }, [encounterId, patient.patientId, onProblem, failure])

  const saveNow = useCallback(async (): Promise<boolean> => (await saveDraftNow()) !== null, [saveDraftNow])

  // 画面を離れる前の保存：記録と処方の両方（処方の面は見えていなくても保存を続ける。prescriptions-ui.md 2.1節）。
  const saveBoth = useCallback(async (): Promise<boolean> => {
    const record = await saveNow()
    const rx = rxFlush.current === null ? true : await rxFlush.current()
    return record && rx
  }, [saveNow])

  useEffect(() => {
    registerFlush(saveBoth)
    return () => registerFlush(null)
  }, [registerFlush, saveBoth])

  // 自動の保存：最後の入力から3秒たったとき（14.6節）。読むだけのとき・確定の確かめの間は止める。
  useEffect(() => {
    if (!dirty || block !== null || confirm !== null) return
    const timer = window.setTimeout(() => void saveNow(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [form, clinicalInput, dirty, block, confirm, saveNow])

  const doStart = async () => {
    if (encounter === null) return
    try {
      const r = await startExamination(encounterId, patient.patientId)
      if (!r.ok) {
        if (r.problem.type === 'encounter-cancelled') setBlock({ kind: 'cancelled' })
        else if (r.problem.type === 'record-context-mismatch') setBlock({ kind: 'mismatch' })
        else setMessage('診察を始められませんでした。受付一覧から開き直してください。')
        return
      }
      setEncounter({ ...encounter, status: r.value.status })
      if (!r.value.startedNow && r.value.startedBy !== null && r.value.startedAt !== null) {
        setStartInfo(`この受付は、${staffName(r.value.startedBy)} 医師が ${formatTime(r.value.startedAt)} に診察を始めています。`)
      }
      window.setTimeout(() => firstFieldRef.current?.focus(), 0)
    } catch (error) {
      setMessage(failure(error, '診察を始められませんでした'))
    }
  }

  // 受付済みの受付を開いたら、フォーカスを［診察を始める］に置く（14.6節）。下書きを読み終えて段が描かれてから。
  const ready = draft !== null
  useEffect(() => {
    if (ready && encounter?.status === 'accepted') startRef.current?.focus()
  }, [ready, encounter?.status])

  const openConfirm = async () => {
    setMessage(null)
    setFinalizedNotice(null)
    // 保存していない変更があれば先に保存し、保存できた内容（その revision）で確かめさせる（NFR-022 の1、UI-5-2）。
    const d = await saveDraftNow()
    if (d === null || d.recordId === null) return
    setConfirm({ recordId: d.recordId, revision: d.revision, soap: d.saved, clinicalAt: d.clinicalAt, requestId: newRequestId(), phase: 'confirm' })
  }

  const sendFinalize = async (c: Confirm) => {
    setConfirm({ ...c, phase: 'sending' })
    try {
      const r = await finalizeRecord(c.recordId, { requestId: c.requestId, patientId: patient.patientId, encounterId, expectedRevision: c.revision })
      if (r.ok) {
        setUnknownFinalize(null)
        setConfirm(null)
        setBlock(null)
        setComposingNew(false)
        setFinalizedNotice(`確定しました（${formatTime(r.value.finalizedAt)}）。受付の状態：${statusLabels[r.value.encounterStatus]}`)
        const all = await loadAll()
        if (all !== null && encounter !== null) takeDraft(all.myDrafts[0], encounter.acceptedAt)
        window.setTimeout(() => backRef.current?.focus(), 0)
        return
      }
      const p = r.problem
      if (p.status === 503 || p.type === 'commit-outcome-unknown') {
        setUnknownFinalize({ ...c, phase: 'unknown' })
        setConfirm({ ...c, phase: 'unknown' })
        setBlock({ kind: 'unknown-finalize' })
        return
      }
      setUnknownFinalize(null)
      setConfirm(null)
      if (block?.kind === 'unknown-finalize') setBlock(null)
      if (p.type === 'draft-revision-conflict') {
        setMessage(`確かめている間に、別の画面でこの下書きが保存されました。最新の内容で確かめ直してください。`)
        await onProblem(p, '確定できませんでした')
      } else if (p.type === 'clinical-at-outside-service-date') {
        setClinicalMessage('診療の日時が受付の日と違うため、確定できませんでした。日付を直してから確定してください。')
      } else if (p.type === 'all-fields-empty') {
        setMessage('4つの欄がすべて空のため、確定できませんでした。')
      } else if (p.type === 'open-prescription-drafts') {
        setMessage(`処方の下書きが ${typeof p.body.count === 'number' ? p.body.count : ''} 件あります。処方を確定するか破棄してから、記録を確定してください。`)
      } else {
        await onProblem(p, '確定できませんでした')
      }
    } catch (error) {
      if (error instanceof NetworkError) {
        // 応答が届かない：確定できたか分からない。同じ requestId・同じ revision で送り直すだけにする（ADR-0012）。
        setUnknownFinalize({ ...c, phase: 'unknown' })
        setConfirm({ ...c, phase: 'unknown' })
        setBlock({ kind: 'unknown-finalize' })
        return
      }
      setConfirm(null)
      setMessage(failure(error, '確定できませんでした'))
    }
  }

  const startNewRecord = () => {
    createRequestId.current = newRequestId()
    setComposingNew(true)
    setFinalizedNotice(null)
    if (encounter !== null) takeDraft(undefined, encounter.acceptedAt)
    window.setTimeout(() => firstFieldRef.current?.focus(), 0)
  }

  if (loadError !== null) {
    return (
      <section aria-labelledby="exam-title">
        <h2 id="exam-title">診察</h2>
        <Notice kind="error">{loadError}</Notice>
        <button type="button" onClick={onBack}>
          受付一覧に戻る
        </button>
      </section>
    )
  }
  if (encounter === null || records === null || draft === null) return <p role="status">診察画面を読み込んでいます…</p>

  const started = encounter.status !== 'accepted'
  const readOnly = !started || block !== null || confirm !== null || encounter.status === 'cancelled'
  const outsideDate = draft.outside && clinicalInput === null
  const canFinalize = draft.recordId !== null || !allBlank(form)
  const rxDrafts = canPrescribe && rxSummary !== null ? rxSummary.drafts : 0
  const finalizeBlockedReason = rxDrafts > 0
    ? `処方の下書きが ${rxDrafts} 件あります。処方を確定するか破棄してから、記録を確定してください`
    : allBlank(form)
    ? '4つの欄がすべて空のため、確定できません'
    : outsideDate
      ? '診療の日時が受付の日と違うため、確定できません（上の注意を見てください）'
      : null
  const clinical = tokyo(draft.clinicalAt)
  // 確定した記録がある受付では、自分の下書きがないとき4欄を出さない（気づかずに2つ目の記録を作らせない）。
  const showEditor = draft.recordId !== null || records.finalizedVersions.length === 0 || composingNew
  const lastFinalized = records.finalizedVersions.at(-1)
  const encounterLine = `本日 ${formatTime(encounter.acceptedAt)} 受付　${encounter.department.name}　担当 ${staffName(encounter.attendingPhysician)}　${visitKindLabels[encounter.visitKind]}`

  return (
    <section aria-labelledby="exam-title" className="exam-screen">
      <header className="exam-header">
        <h2 id="exam-title">
          診察　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
        </h2>
        <p>
          {encounterLine}　受付の状態：<strong>{statusLabels[encounter.status]}</strong>
        </p>
        <p>
          記録：
          {!showEditor && lastFinalized !== undefined
            ? `確定（確定：${staffName(lastFinalized.finalizedBy)} ${formatClinical(lastFinalized.finalizedAt)}）`
            : draft.recordId === null
            ? 'まだありません（書き始めると下書きを保存します）'
            : `下書き${draft.lastDraftedAt !== null ? `（最後に保存 ${formatTime(draft.lastDraftedAt)}）` : ''}`}
          　診療の日時：
          {clinicalInput === null ? (
            <>
              {clinical === null ? draft.clinicalAt : `${clinical.date} ${clinical.time}`}{' '}
              <button type="button" disabled={readOnly || !showEditor} onClick={() => setClinicalInput(clinical?.input ?? '')}>
                直す
              </button>
            </>
          ) : (
            <label>
              <span className="visually-hidden">診療の日時（日本時間）</span>
              <input type="datetime-local" value={clinicalInput} disabled={readOnly} onChange={(e) => setClinicalInput(e.target.value)} onBlur={() => void saveNow()} />
            </label>
          )}
          <span className="spacer" />
          <button type="button" ref={backRef} onClick={onBack}>
            受付一覧に戻る
          </button>
        </p>
        {clinicalMessage !== null && <Notice kind="error">{clinicalMessage}</Notice>}
        {outsideDate && (
          <Notice kind="warning">
            要対応：診療の日時（{clinical?.date}）が受付の日（{tokyo(encounter.acceptedAt)?.date}）と違います。このままでは確定できません。日付を確かめてください。
          </Notice>
        )}
      </header>
      {background}

      {canPrescribe && (
        <div role="tablist" aria-label="診察画面の面" className="exam-tabs">
          <button
            type="button"
            role="tab"
            id="exam-tab-record"
            aria-controls="exam-panel-record"
            aria-selected={tab === 'record'}
            tabIndex={tab === 'record' ? 0 : -1}
            onClick={() => setTab('record')}
            onKeyDown={(e) => {
              if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
                setTab('prescription')
                onRereadAllergy?.()
                document.getElementById('exam-tab-prescription')?.focus()
              }
            }}
          >
            記録（{draft.recordId === null ? (records.finalizedVersions.length === 0 ? 'まだありません' : '確定') : '下書き'}）
          </button>
          <button
            type="button"
            role="tab"
            id="exam-tab-prescription"
            aria-controls="exam-panel-prescription"
            aria-selected={tab === 'prescription'}
            tabIndex={tab === 'prescription' ? 0 : -1}
            onClick={() => {
              if (tab !== 'prescription') onRereadAllergy?.()
              setTab('prescription')
            }}
            onKeyDown={(e) => {
              if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
                setTab('record')
                document.getElementById('exam-tab-record')?.focus()
              }
            }}
          >
            処方
            {rxSummary !== null &&
              `（下書き ${rxSummary.drafts}${rxSummary.others > 0 ? `（うち他の医師 ${rxSummary.others}）` : ''}・確定 ${rxSummary.finalized}）`}
          </button>
        </div>
      )}

      <div
        {...(canPrescribe ? { role: 'tabpanel', id: 'exam-panel-record', 'aria-labelledby': 'exam-tab-record' } : {})}
        hidden={canPrescribe && tab !== 'record'}
      >

      {finalizedNotice !== null && <Notice kind="done">{finalizedNotice}</Notice>}
      {startInfo !== null && <Notice kind="info">{startInfo}</Notice>}
      {message !== null && <Notice kind="error">{message}</Notice>}

      {encounter.status === 'cancelled' || block?.kind === 'cancelled' ? (
        <Notice kind="error">この受付は取り消されています。受付一覧を読み直してください。</Notice>
      ) : !started ? (
        <div className="exam-start">
          <p>この受付はまだ「受付済み」です。患者を呼んだら［診察を始める］を押してください（受付の状態が「診察中」になります）。</p>
          <button type="button" ref={startRef} className="primary" onClick={() => void doStart()}>
            診察を始める
          </button>
        </div>
      ) : null}

      {block?.kind === 'mismatch' && (
        <Notice kind="error">この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。</Notice>
      )}
      {block?.kind === 'not-author' && <Notice kind="error">この下書きは別の利用者のものなので、保存・確定できません。</Notice>}
      {records.otherDrafts.map((o) => (
        <Notice key={o.recordId} kind="info">
          この受付には、{staffName(o.author)} 医師の下書き（未確定）があります。中身は書いた医師だけが見られます。あなたが書くと、別の記録になります。
        </Notice>
      ))}

      {block?.kind === 'conflict' ? (
        <ConflictView
          server={block.server}
          mine={form}
          onUseMine={() => {
            const server = block.server
            setDraft({ recordId: server.recordId, revision: server.revision, saved: server, clinicalAt: server.clinicalAt, lastDraftedAt: server.lastDraftedAt, outside: server.clinicalAtOutsideServiceDate })
            setBlock(null)
            setMessage(null)
          }}
          onUseServer={() => {
            setBlock(null)
            setMessage(null)
            takeDraft(block.server, encounter.acceptedAt)
          }}
        />
      ) : !showEditor ? null : (
        <div className={`soap-grid ${draft.recordId === null && allBlank(form) ? '' : 'soap-draft'}`}>
          {soapFields.map((field, i) => (
            <SoapBox
              key={field}
              field={field}
              value={form[field]}
              readOnly={readOnly}
              inputRef={i === 0 ? firstFieldRef : undefined}
              onChange={(v) => setForm((f) => ({ ...f, [field]: v }))}
              onBlur={() => void saveNow()}
            />
          ))}
        </div>
      )}

      {showEditor && (
      <div className="form-actions exam-actions">
        <button type="button" disabled={readOnly || !dirty} onClick={() => void saveNow()}>
          下書きを保存する
        </button>
        <span role="status" className="save-state">
          {save.kind === 'saving' && '保存しています…'}
          {save.kind !== 'saving' && save.kind !== 'failed' && dirty && '保存していない変更があります'}
          {save.kind === 'saved' && !dirty && `保存しました（${formatTime(save.at)}）`}
          {save.kind === 'failed' && save.message}
        </span>
        <span className="spacer" />
        {finalizeBlockedReason !== null && started && block === null && <span className="field-hint">{finalizeBlockedReason}</span>}
        <button type="button" className="primary" disabled={readOnly || !canFinalize || finalizeBlockedReason !== null} onClick={() => void openConfirm()}>
          内容を確かめて確定する
        </button>
      </div>
      )}

      {block?.kind === 'unknown-finalize' && confirm === null && (
        <Notice kind="warning">確定できたかどうか分かっていません。［確定されたか確かめる］を押してください。</Notice>
      )}

      <section aria-labelledby="finalized-title">
        <h3 id="finalized-title">この受付の確定した記録</h3>
        {records.finalizedVersions.length === 0 ? (
          <p>まだありません。</p>
        ) : (
          records.finalizedVersions.map((v, i) => (
            <article key={v.versionId} className="finalized-record">
              <h4>
                記録{i + 1}　確定（確定：{staffName(v.finalizedBy)} {formatClinical(v.finalizedAt)}）　診療の日時 {formatClinical(v.clinicalAt)}
              </h4>
              {soapFields.map((f) => (
                <div key={f}>
                  <h5>{soapLabels[f]}</h5>
                  <p className="soap-text">{v[f] === '' ? '（空）' : v[f]}</p>
                </div>
              ))}
            </article>
          ))
        )}
        {!showEditor && started && block === null && (
          <p>
            <button type="button" onClick={startNewRecord}>
              この受付に新しい記録を書く
            </button>{' '}
            確定した記録は直せません（訂正はまだ使えません）。書き足すことは新しい記録として残ります。
          </p>
        )}
      </section>

      </div>

      {canPrescribe && (
        <div role="tabpanel" id="exam-panel-prescription" aria-labelledby="exam-tab-prescription" hidden={tab !== 'prescription'}>
          <PrescriptionPanel
            encounterId={encounterId}
            patient={patient}
            encounterStatus={encounter.status}
            allergyText={allergyText}
            onRereadAllergy={() => onRereadAllergy?.()}
            onSummary={setRxSummary}
            onDirtyChange={setRxDirty}
            registerFlush={registerRxFlush}
          />
        </div>
      )}

      {confirm !== null && (
        <Dialog title="記録を確定する" onCancel={confirm.phase === 'sending' ? undefined : () => setConfirm(null)}>
          <p>
            患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}（{patient.nameKana}）{formatBirth(patient.birthDate, patient.age)}　{sexLabels[patient.sex]}
          </p>
          <p>
            {encounterLine}　診療の日時 {formatClinical(confirm.clinicalAt)}
          </p>
          <p>確定すると、この内容は書き換えられません（訂正はまだ使えません）。受付の状態は「診察終了」になります。</p>
          {canPrescribe && rxSummary !== null && (
            <p>
              この受付の処方：{rxSummary.finalized === 0 ? 'なし' : `確定 ${rxSummary.finalized} 件`}。記録を確定すると、この受付に処方を足せなくなります。
            </p>
          )}
          <div className="confirm-content">
            {soapFields.map((f) => (
              <div key={f}>
                <h4>{soapLabels[f]}</h4>
                <p className="soap-text">{confirm.soap[f].trim() === '' ? '（空）' : confirm.soap[f]}</p>
              </div>
            ))}
          </div>
          {confirm.phase === 'unknown' && (
            <Notice kind="warning">確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。</Notice>
          )}
          {confirm.phase === 'sending' && <p role="status">確定しています…</p>}
          <div className="dialog-actions">
            <button type="button" disabled={confirm.phase === 'sending'} onClick={() => setConfirm(null)}>
              やめる
            </button>
            <span className="spacer" />
            {confirm.phase === 'unknown' ? (
              <button type="button" className="primary" onClick={() => void sendFinalize(confirm)}>
                確定されたか確かめる
              </button>
            ) : (
              <button type="button" className="primary" disabled={confirm.phase === 'sending'} onClick={() => void sendFinalize(confirm)}>
                確定する
              </button>
            )}
          </div>
        </Dialog>
      )}
      {block?.kind === 'unknown-finalize' && confirm === null && unknownFinalize !== null && (
        <button type="button" className="primary" onClick={() => setConfirm(unknownFinalize)}>
          確定されたか確かめる
        </button>
      )}
    </section>
  )
}

function SoapBox({
  field,
  value,
  readOnly,
  inputRef,
  onChange,
  onBlur,
}: {
  field: SoapField
  value: string
  readOnly: boolean
  inputRef?: RefObject<HTMLTextAreaElement | null>
  onChange: (value: string) => void
  onBlur: () => void
}) {
  const id = `soap-${field}`
  const left = fieldMaxLength - value.length
  return (
    <div className="soap-box">
      <label htmlFor={id}>{soapLabels[field]}</label>
      <textarea id={id} ref={inputRef} value={value} readOnly={readOnly} maxLength={fieldMaxLength} rows={6} onChange={(e) => onChange(e.target.value)} onBlur={onBlur} />
      {left < fieldMaxLength * 0.1 && <p className="field-hint">あと {left} 文字</p>}
    </div>
  )
}

function ConflictView({ server, mine, onUseMine, onUseServer }: { server: MyDraft; mine: Soap; onUseMine: () => void; onUseServer: () => void }) {
  const [confirmDiscard, setConfirmDiscard] = useState(false)
  return (
    <div className="conflict-view">
      <Notice kind="warning">この下書きは、別の画面であなたが {formatTime(server.lastDraftedAt)} に保存しています。この画面の入力は、まだ保存されていません。</Notice>
      <div className="conflict-columns">
        <div>
          <h3>保存されている内容</h3>
          {soapFields.map((f) => (
            <p key={f} className="soap-text">
              <strong>{soapLabels[f]}</strong>：{server[f] === '' ? '（空）' : server[f]}
            </p>
          ))}
        </div>
        <div>
          <h3>この画面の入力</h3>
          {soapFields.map((f) => (
            <p key={f} className="soap-text">
              <strong>{soapLabels[f]}</strong>：{mine[f] === '' ? '（空）' : mine[f]}
            </p>
          ))}
        </div>
      </div>
      <div className="form-actions">
        <button type="button" className="primary" onClick={onUseMine}>
          この画面の入力で保存する
        </button>
        <span className="spacer" />
        <button type="button" onClick={() => setConfirmDiscard(true)}>
          保存されている内容に切り替える
        </button>
      </div>
      {confirmDiscard && (
        <Dialog title="この画面の入力を捨てます" onCancel={() => setConfirmDiscard(false)}>
          <p>この画面の入力を捨てて、保存されている内容に切り替えます。</p>
          <div className="dialog-actions">
            <button type="button" onClick={() => setConfirmDiscard(false)}>
              やめる
            </button>
            <span className="spacer" />
            <button type="button" className="danger" onClick={onUseServer}>
              入力を捨てて切り替える
            </button>
          </div>
        </Dialog>
      )}
    </div>
  )
}
