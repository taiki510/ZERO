// 追記の下書きのカードと、確定・破棄の窓（#548・#658。docs/specs/record-addenda.md 6・9節、チケット #658 の画面の設計 2・4・5節）。
// 新しい追記（第1版）と、追記の訂正（第2版以降）で同じ部品を使う。要求の版・試み・revision は、このカードの下書きの値をそのまま送る（RC-2）。
// 結果が分からないとき（応答がない・5xx・符号のない 400）は「できなかった」と言い切らず、確定は同じ requestId・同じ revision で送り直す。
import { ReopenText } from './ReopenText'
import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type PatientDetail, type Problem } from '../patients/api'
import { useFailureText } from '../patients/env'
import { dialogIsOpen, focusIsLost, notProceeded, useReveal, useWindowGate } from '../shell/leaving'
import { Button, Dialog, DialogActions, DialogBody, formatTime, Notice } from '../ui'
import styles from './addenda.module.css'
import parts from './recordParts.module.css'
import type { ReportAddendum } from './addendaDirty'
import { AddendumSoap } from './AddendumContent'
import { addendumBillingNote, cannotFinalizeQuotation, draftKey, outcomeUnknown, staleVersionNote } from './addendumFormat'
import { blankReason, correctionReasonCaution } from './correctionFormat'
import { PatientLine, ReasonDialogFrame, ReasonField, WindowPatient } from './CorrectionParts'
import { CarriedQuotations } from './QuotationParts'
import { applyChangedStates, type Quotation } from './quotations'
import quoteStyles from './quotations.module.css'
import { revealBelowHeader } from './reveal'
import {
  allBlank,
  discardDraft,
  fieldMaxLength,
  finalizeRecord,
  saveAddendumDraft,
  soapFields,
  soapLabels,
  type DraftNumbers,
  type QuotationSummary,
  type Soap,
  type SoapField,
} from './api'

/** 追記の下書きのカード（自分の下書き。中身つき）。 */
export type AddendumDraftCard = Soap &
  QuotationSummary & {
    readonly recordId: string
    readonly versionNumber: number
    readonly attemptNumber: number
    readonly revision: number
    readonly correctionReason: string | null
    /** この追記が指す元の版の番号（作成のときに送った版。元を後で訂正しても変わらない。AD-2・AD-4）。 */
    readonly addendumOfVersionNumber: number
  }

/** 読み直した後の、自分の追記の下書きの鍵（draftKey。同じ追記でも、確定して訂正を始めた・やめて作り直した下書きは別のもの。#1183）の並び。読めなかった・一覧を差し替えなかったときは null。 */
export type Reread = () => Promise<readonly string[] | null>

type Props = {
  draft: AddendumDraftCard
  /** 訂正の下書きの、今の版の4欄（「（変更あり）」と「空」の比べ先）。新しい追記は null。 */
  base: Soap | null
  /** 元の記録の名前と、今の版の番号。 */
  label: string
  originalVersionNumber: number
  patient: PatientDetail
  encounterId: string
  onReread: Reread
  onDirtyChange: ReportAddendum
  /** 確定・破棄できた。このカードを消し、知らせを追記の節に出して読み直す。 */
  onFinished: (key: string, text: string) => void
  /** 読み直したら、この下書きがもうなかった（知らせだけを追記の節に出す）。 */
  onGone: (text: string) => void
  /** 入力を捨てて読み直した。この下書きが残っていれば、読み直した中身でカードを作り直す。 */
  onAbandoned: (key: string, recordId: string, alive: boolean) => void
  /** 作ったばかりの下書きなら、書く欄にフォーカスを置く（UI-7-4）。 */
  focusOnMount: boolean
}

/** サーバーにある下書きの1つの版：版・試みの番号と revision、その中身。確定の窓に出す内容と、確定で送る revision は、必ず同じ1つから取る（UI-5-2、NFR-022。AD-11）。 */
type SavedDraft = DraftNumbers & { readonly revision: number; readonly form: Soap; readonly reason: string; readonly quotations: readonly Quotation[] | null }

type Confirm = {
  readonly kind: 'confirm'
  /** 確定する下書き（今の欄の値ではない）。 */
  readonly content: SavedDraft
  readonly sending: boolean
  readonly requestId: string
  readonly quotations: readonly Quotation[]
  /** ready：送れる。stopped：引用で断られたので送れない。unknown：結果が分からない（同じ内容で送り直す）。unsure：送り直しても分からない（読み直して確かめる）。 */
  readonly mode: 'ready' | 'stopped' | 'unknown' | 'unsure'
  readonly text: string | null
}
/** saving の forConfirm：確定の窓を開く前の保存（待つ間、欄を書けなくする）。 */
type Phase = { readonly kind: 'idle' } | { readonly kind: 'saving'; readonly forConfirm: boolean } | Confirm | { readonly kind: 'discard'; readonly sending: boolean; readonly error: string | null }

/** カードの中の知らせ。locked：もう送れない入力。欄は写せる形で残し、［入力を捨てて読み直す］だけを出す。 */
/** quiet：確定へ進まなかった知らせ（HZ-191）。すぐ下のボタンへフォーカスを戻すので、知らせへは移さない。 */
type CardMessage = { readonly text: string; readonly kind: 'error' | 'warning'; readonly locked: 'conflict' | 'ended' | null; readonly quiet?: true }

const unsureText = '確定できたかどうか分かりません。一覧を読み直して確かめてください。'
const copyThenReread = 'この入力は、もう保存できません。要る文を写してから、［入力を捨てて読み直す］を押してください。'

export function AddendumDraftEditor({ draft, base, label, originalVersionNumber, patient, encounterId, onReread, onDirtyChange, onFinished, onGone, onAbandoned, focusOnMount }: Props) {
  const failure = useFailureText()
  const key = draftKey(draft)
  const isCorrection = draft.versionNumber >= 2
  const [form, setForm] = useState<Soap>({ subjective: draft.subjective, objective: draft.objective, assessment: draft.assessment, plan: draft.plan })
  const [reason, setReason] = useState(draft.correctionReason ?? '')
  const [revision, setRevision] = useState(draft.revision)
  const [saved, setSaved] = useState<Soap>(form)
  const [savedReason, setSavedReason] = useState(reason)
  const [phase, setPhase] = useState<Phase>({ kind: 'idle' })
  const [message, setMessage] = useState<CardMessage | null>(null)
  const [reasonMissing, setReasonMissing] = useState(false)
  const [rereading, setRereading] = useState(false)
  /** 最後に保存できた時刻（UI-4-7）。focus：［下書きを保存する］の保存（押したボタンが押せなくなるので、この知らせにフォーカスを移す）。 */
  const [savedNote, setSavedNote] = useState<{ readonly at: string; readonly focus: boolean } | null>(null)
  // 追記の多くは S か O の1欄で足りるので、A・P は既定で畳む（中身があれば開く。訂正で空にした欄も開く。record-addenda.md 9節）。
  const [showAll, setShowAll] = useState(draft.assessment !== '' || draft.plan !== '' || (base !== null && (base.assessment !== '' || base.plan !== '')))
  const dirty = soapFields.some((f) => form[f] !== saved[f]) || (isCorrection && reason !== savedReason)

  const fieldRefs = useRef<Partial<Record<SoapField, HTMLTextAreaElement | null>>>({})
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  // 作ったばかりの下書き：中身のある最初の欄（訂正の写し）。どれも空なら S（UI-7-4）。
  const focusFirst = useRef(focusOnMount ? (soapFields.find((f) => form[f] !== '') ?? 'subjective') : null)
  useEffect(() => {
    if (focusFirst.current !== null) fieldRefs.current[focusFirst.current]?.focus()
    focusFirst.current = null
  }, [])
  // ［A（評価）・P（計画）の欄も開く］を押したら、開いた A の欄にフォーカスを移す（押したボタンは消えるため。UI-7-4）。
  const focusAssessment = useRef(false)
  useEffect(() => {
    if (showAll && focusAssessment.current) fieldRefs.current.assessment?.focus()
    focusAssessment.current = false
  }, [showAll])
  // 操作の結果は、押したカードの中に出し、そこまで画面を動かしてフォーカスを移す（UI-6-2）。
  const messageRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    // ほかの窓（離れる前の確かめなど）が出ている間は、後ろの知らせへ移さない（Esc も Tab も窓に届かなくなる。UI-7-6）
    if (message === null || message.quiet === true || dialogIsOpen()) return
    revealBelowHeader(messageRef.current)
    messageRef.current?.focus({ preventScroll: true })
  }, [message])
  const actionsRef = useRef<HTMLDivElement>(null)
  useReveal(messageRef, message?.quiet === true ? message : null, actionsRef)
  useEffect(() => {
    if (reasonMissing) reasonRef.current?.focus()
  }, [reasonMissing])
  // 保存の間はボタンが押せず、フォーカスが body に落ちる（UI-7-6）。保存だけなら「保存しました」へ移す。保存の間に職員が欄へ移っていれば、そのまま。
  const statusRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => {
    if (savedNote?.focus === true && focusIsLost()) statusRef.current?.focus()
  }, [savedNote])
  // 確定の窓を開くなら、押したボタンに戻してから開く（窓は開いたときのフォーカスの場所を覚え、閉じたらそこへ戻す。窓の effect より先に走る layout effect で行う）。
  const confirmRef = useRef<HTMLButtonElement>(null)
  const confirming = phase.kind === 'confirm'
  useLayoutEffect(() => {
    if (confirming && focusIsLost()) confirmRef.current?.focus({ preventScroll: true })
  }, [confirming])

  // 呼ぶ側の関数は描画ごとに変わりうるので、最新のものを ref に持ち、書きかけの有無が変わったときだけ知らせる（描画の繰り返しを起こさない）。
  const dirtyChange = useRef(onDirtyChange)
  useEffect(() => {
    dirtyChange.current = onDirtyChange
  })
  /** 今の中身は、保存の成功の応答を受け取ったものか（書き足すと偽に戻る）。欄が消えて書きかけでなくなったことと分ける（HZ-185）。 */
  const savedHere = useRef(false)
  useEffect(() => {
    if (dirty) savedHere.current = false
    dirtyChange.current(key, dirty, savedHere.current)
  }, [key, dirty])
  const mounted = useRef(true)
  useEffect(() => {
    mounted.current = true
    return () => {
      mounted.current = false
      dirtyChange.current(key, false)
    }
  }, [key])

  /** 前の送信の結果が分からないまま残っているか（断られた理由が、自分の前の送信のことがある）。 */
  const saveUnknown = useRef(false)
  const discardUnknown = useRef(false)
  /** 確定の requestId。窓を閉じて開き直しても、同じ revision なら同じものを使う（結果の分からない送信と、同じ操作として送る）。 */
  const finalizeRequest = useRef<{ readonly revision: number; readonly id: string } | null>(null)

  const fail = (text: string) => setMessage(text === '' ? null : { text, kind: 'error', locked: null })
  const warn = (text: string) => setMessage({ text, kind: 'warning', locked: null })

  /** 保存・確定・破棄に共通の断り（別の画面で下書きが変わった・終わった）。当てはまれば知らせを出して true。入力は消さない。 */
  const refusedElsewhere = (problem: Problem): boolean => {
    if (problem.type === 'draft-revision-conflict') {
      const by = saveUnknown.current ? 'この下書きは、さきほどの保存か、別の画面での保存で、サーバーの内容が変わっています。' : 'この下書きは、あなたが別の画面で保存しています。'
      setMessage({ kind: 'warning', locked: 'conflict', text: `${by}いま書いた内容は、この欄に残っています。要る文を写してから、［入力を捨てて読み直す］を押してください。` })
      return true
    }
    const ended =
      problem.type === 'draft-discarded'
        ? 'この下書きは、別の画面で破棄されています。'
        : problem.type === 'draft-already-finalized'
          ? 'この下書きは、別の画面で確定されています。'
          : problem.type === 'draft-not-found'
            ? 'この下書きは見つかりません（別の画面で片付けた可能性があります）。'
          : problem.type === 'record-voided'
            ? isCorrection
              ? 'この追記は、別の画面で取消されています。'
              : '元の記録が取消されているため、この追記は保存も確定もできません。'
            : null
    if (ended === null) return false
    setMessage({ kind: 'warning', locked: 'ended', text: `${ended}${copyThenReread}` })
    return true
  }
  const mismatch = (done: string) => `この画面は、開いている患者・受付と合いません。${done}受付一覧から開き直してください。`
  const saveButton = '［下書きを保存する］'

  /** 下書きを保存し、保存できた版を返す。forConfirm なら、続けて窓を開くまで「保存しています…」のままにする（呼ぶ側が次の phase を決める）。 */
  const save = async (forConfirm: boolean): Promise<SavedDraft | null> => {
    setMessage(null)
    setSavedNote(null)
    setPhase({ kind: 'saving', forConfirm })
    const sent = { form, reason }
    try {
      const r = await saveAddendumDraft(draft.recordId, { ...form, patientId: patient.patientId, encounterId, versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, expectedRevision: revision, ...(isCorrection ? { correctionReason: reason } : {}) })
      if (!r.ok || !forConfirm) setPhase({ kind: 'idle' })
      if (!r.ok) {
        if (outcomeUnknown(r.problem)) {
          saveUnknown.current = true
          warn(`追記の下書きを保存できたかどうか確かめられませんでした。入力は残っています。もう一度${saveButton}を押してください。`)
        } else if (!refusedElsewhere(r.problem))
          fail(
            r.problem.type === 'record-context-mismatch'
              ? mismatch('保存していません。')
              : r.problem.status === 403
                ? 'この下書きは別の利用者のものなので、保存できません。'
                : '追記の下書きを保存できませんでした。入力は残っています。',
          )
        return null
      }
      saveUnknown.current = false
      savedHere.current = true
      setRevision(r.value.revision)
      setSaved(sent.form)
      setSavedReason(sent.reason)
      setSavedNote({ at: r.value.lastDraftedAt, focus: !forConfirm })
      return { versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, revision: r.value.revision, ...sent, quotations: r.value.quotations }
    } catch (e) {
      setPhase({ kind: 'idle' })
      if (e instanceof UnauthorizedError || e instanceof ForbiddenError) fail(failure(e, '追記の下書きを保存できませんでした'))
      else {
        saveUnknown.current = true
        warn(`追記の下書きを保存できたかどうか確かめられませんでした。入力は残っています。通信を確かめて、もう一度${saveButton}を押してください。`)
      }
      return null
    }
  }

  const windowGate = useWindowGate()
  const openConfirm = async () => {
    const mayOpen = windowGate()
    // 引用がある下書きは、変更がなくても保存し、その応答の値を窓に出す（画面H の一覧には値がない。確定する値の全部を見せる。UI-5-1）。
    const quoted = draft.quotationCount > 0
    const done: SavedDraft | null = dirty || quoted ? await save(true) : { versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, revision, form: saved, reason: savedReason, quotations: draft.quotations }
    if (done === null) return
    // 待つ間に離れようとした・ほかの窓が出た：確定の窓を開かず、欄を書ける形に戻す（UI-5-11。#1296）
    if (!mayOpen()) {
      if (!mounted.current) return
      flushSync(() => {
        setPhase({ kind: 'idle' })
        setMessage({ text: notProceeded(isCorrection ? '内容を確かめて訂正を確定する' : '確定へ進む'), kind: 'warning', locked: null, quiet: true })
      })
      // 保存の間に押せなくなって失われたフォーカスを、押したボタンに戻す（UI-7-6・UI-7-9）
      if (focusIsLost() && !dialogIsOpen()) confirmRef.current?.focus()
      return
    }
    if (quoted && done.quotations === null) {
      setPhase({ kind: 'idle' })
      fail('引用した値を読めなかったため、確定へ進めません。一覧を読み直してから、もう一度試してください。')
      return
    }
    const quotations = done.quotations ?? []
    const stopped = quotations.some((q) => q.sourceState === 'superseded' || q.sourceState === 'withdrawn')
    if (finalizeRequest.current?.revision !== done.revision) finalizeRequest.current = { revision: done.revision, id: crypto.randomUUID() }
    const requestId = finalizeRequest.current.id
    flushSync(() => {
      setMessage(null)
      setPhase({ kind: 'confirm', content: done, sending: false, requestId, quotations, mode: stopped ? 'stopped' : 'ready', text: stopped ? cannotFinalizeQuotation('changed', isCorrection) : null })
    })
  }

  const finalizeName = isCorrection ? '訂正を確定する' : '確定する'

  const sendFinalize = async (c: Confirm) => {
    /** 前の送信の結果が分からないままの送り直しか。断られても、1回目が済んでいるかもしれないので「確定していません」と言い切らない。 */
    const again = c.mode === 'unknown'
    const next = (mode: Confirm['mode'], text: string, quotations = c.quotations) => setPhase({ ...c, sending: false, mode, text, quotations })
    const close = () => setPhase({ kind: 'idle' })
    setPhase({ ...c, sending: true })
    const unknownText = '確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。'
    try {
      const r = await finalizeRecord(draft.recordId, { requestId: c.requestId, patientId: patient.patientId, encounterId, versionNumber: c.content.versionNumber, attemptNumber: c.content.attemptNumber, expectedRevision: c.content.revision })
      if (r.ok) {
        close()
        onFinished(key, isCorrection ? `${label}への追記を訂正しました（第${r.value.versionNumber}版）。前の版は［この追記の古い版を見る］で読めます。` : `${label}への追記を確定しました。`)
        return
      }
      const { type } = r.problem
      if (type === 'quotation-source-changed') next('stopped', cannotFinalizeQuotation('changed', isCorrection), applyChangedStates(c.quotations, r.problem.body))
      else if (type === 'quotation-source-not-of-patient') next('stopped', cannotFinalizeQuotation('not-of-patient', isCorrection))
      else if (type === 'quotation-source-unreadable') {
        // 同じ 503 でも、この符号は「確定していない」とはっきり分かる答え。ただし送り直しでは言い切らない。
        if (again) next('unknown', '引用した値の出所を確かめられず、確定できたかどうか分かりません。時間をおいて、もう一度［確定されたか確かめる］を押してください。')
        else next('ready', `引用した値の出所を確かめられなかったため、確定していません。時間をおいて、もう一度［${finalizeName}］を押してください。`)
      } else if (outcomeUnknown(r.problem)) {
        if (again && r.problem.status === 400) next('unsure', unsureText)
        else next('unknown', unknownText)
      } else if (type === 'correction-reason-required') {
        close()
        setReasonMissing(true)
      } else if (type === 'all-fields-empty') {
        close()
        fail('どの欄も空のため、確定できません。')
      } else if (refusedElsewhere(r.problem)) close()
      else if (again) next('unsure', unsureText)
      else {
        close()
        fail(type === 'record-context-mismatch' ? mismatch('確定していません。') : '追記を確定できませんでした。一覧を読み直してから、もう一度試してください。')
      }
    } catch (e) {
      if (e instanceof UnauthorizedError) {
        close()
        fail(failure(e, '追記を確定できませんでした'))
      } else if (e instanceof ForbiddenError) {
        const text = failure(e, '追記を確定できませんでした') // セッションを問い直す（UI-6-6）
        if (again) next('unsure', unsureText)
        else {
          close()
          fail(text)
        }
      } else next('unknown', unknownText)
    }
  }

  /** 結果が分からないまま窓を閉じる：一覧を読み直して、実際の状態を出す。 */
  const rereadAfterUnknown = async () => {
    setPhase({ kind: 'idle' })
    setRereading(true)
    const drafts = await onReread()
    setRereading(false)
    if (drafts === null) warn('一覧を読み直せませんでした。この下書きを確定できたかどうかは、まだ分かっていません。もう一度確定へ進むと、同じ操作として送ります。')
    else if (drafts.includes(key)) warn('一覧を読み直しました。この下書きは、読み直した時点ではまだ確定されていません。')
    else onGone(`一覧を読み直しました。${label}への追記の下書きは、確定されたか破棄されています。今の追記を一覧で確かめてください。`)
  }

  const sendDiscard = async (why: string) => {
    setPhase({ kind: 'discard', sending: true, error: null })
    const finished = isCorrection ? `訂正の下書きを破棄しました。今の追記は第${draft.versionNumber - 1}版のままです。` : '追記の下書きを破棄しました。'
    const unknown = () => {
      discardUnknown.current = true
      warn(`下書きを破棄できたかどうか確かめられませんでした。もう一度［${discardTitle}］を押してください（二重には破棄しません）。`)
    }
    try {
      const r = await discardDraft(draft.recordId, {
        patientId: patient.patientId,
        encounterId,
        versionNumber: draft.versionNumber,
        attemptNumber: draft.attemptNumber,
        expectedRevision: revision,
        reason: why,
      })
      if (r.ok || (discardUnknown.current && r.problem.type === 'draft-discarded')) {
        setPhase({ kind: 'idle' })
        onFinished(key, finished)
        return
      }
      if (r.problem.status === 400 && r.problem.type !== '') {
        setPhase({ kind: 'discard', sending: false, error: '破棄の理由を入れてください（500文字まで）。' })
        return
      }
      setPhase({ kind: 'idle' })
      if (outcomeUnknown(r.problem)) unknown()
      else if (!refusedElsewhere(r.problem)) fail(r.problem.type === 'record-context-mismatch' ? mismatch('破棄していません。') : '下書きを破棄できませんでした。一覧を読み直してから、もう一度試してください。')
    } catch (e) {
      setPhase({ kind: 'idle' })
      if (e instanceof UnauthorizedError || e instanceof ForbiddenError) fail(failure(e, '下書きを破棄できませんでした'))
      else unknown()
    }
  }

  /** ［入力を捨てて読み直す］。読み直せなければ、入力を残したままにする。 */
  const abandon = async () => {
    setRereading(true)
    onDirtyChange(key, false)
    const drafts = await onReread()
    setRereading(false)
    if (drafts === null) {
      if (mounted.current) onDirtyChange(key, dirty)
      setMessage((m) => (m === null ? null : { ...m, text: `一覧を読み直せませんでした。入力は残っています。通信を確かめて、もう一度［入力を捨てて読み直す］を押してください。` }))
      return
    }
    onAbandoned(key, draft.recordId, drafts.includes(key))
  }

  const fields: readonly SoapField[] = showAll ? soapFields : ['subjective', 'objective']
  // 見出しと確定の確かめには、元の今の版ではなく、この追記が実際に指す版を出す（下書きの後に元が訂正されても読み違えない。AD-2・AD-4、HZ-149）。
  const target = `${label} 第${draft.addendumOfVersionNumber}版への追記`
  const title = isCorrection ? `追記の訂正の下書き（追記の第${draft.versionNumber}版。今の追記は第${draft.versionNumber - 1}版のまま）：${target}` : `追記（下書き）：${target}`
  const discardTitle = isCorrection ? '訂正の下書きを破棄する' : '追記の下書きを破棄する'
  const stale = staleVersionNote(draft, originalVersionNumber)
  const locked = message?.locked ?? null
  const busy = phase.kind === 'saving' || rereading
  const blankWhy = isCorrection && blankReason(reason)
  // 確定へ進む保存の間と、窓を開いている間は書けない：窓に出す内容（保存した版）に入らない書き足しを作らせない。
  const readOnly = locked === 'ended' || confirming || (phase.kind === 'saving' && phase.forConfirm)
  const status =
    phase.kind === 'saving'
      ? '保存しています…'
      : rereading
        ? '一覧を読み直しています…'
        : locked !== null
          ? ''
          : dirty
            ? message === null || message.quiet === true
              ? '保存していない変更があります'
              : ''
            : savedNote !== null
              ? `保存しました（${formatTime(savedNote.at)}）`
              : ''
  const quotationText = `引用した値 ${draft.quotationCount}件（${isCorrection ? '前の版から引き継ぎます。' : ''}追記の画面では、引用を足す・外すことはできません）`

  return (
    <article className={`addendum addendum-draft ${styles.card} ${styles.draft} ${parts.draft}`} data-addendum-record-id={draft.recordId}>
      <h5 tabIndex={-1} data-addendum-heading={draft.recordId}>{title}</h5>
      <PatientLine patient={patient} />
      {stale !== null && <Notice kind="warning">{stale}。今の版の中身を読み直してから確定してください。</Notice>}
      <p className={parts.hint}>{addendumBillingNote}</p>
      {fields.map((f) => (
        <div key={f} className={`${parts.box} soap-box`}>
          <label htmlFor={`addendum-${draft.recordId}-${f}`}>
            {soapLabels[f]}
            {base !== null && form[f] !== base[f] && '（変更あり）'}
          </label>
          <textarea
            id={`addendum-${draft.recordId}-${f}`}
            ref={(el) => {
              fieldRefs.current[f] = el
            }}
            rows={4}
            value={form[f]}
            maxLength={fieldMaxLength}
            readOnly={readOnly}
            onChange={(e) => setForm({ ...form, [f]: e.target.value })}
          />
          {f === 'objective' &&
            draft.quotationCount > 0 &&
            (draft.quotations !== null ? (
              <CarriedQuotations quotations={draft.quotations} place="draft" title={quotationText} />
            ) : (
              <p className={styles.quotationLine}>
                {quotationText}
                {draft.quotationSourceChanged && <span className={quoteStyles.mark}>出所の確かめが要る引用あり</span>}
              </p>
            ))}
        </div>
      ))}
      {!showAll && (
        <div className={styles.openRest}>
          <Button
            onClick={() => {
              focusAssessment.current = true
              setShowAll(true)
            }}
          >
            A（評価）・P（計画）の欄も開く
          </Button>
        </div>
      )}
      {isCorrection && (
        <>
          <ReasonField
            id={`addendum-${draft.recordId}-reason`}
            label="訂正の理由*"
            caution={correctionReasonCaution}
            value={reason}
            inputRef={reasonRef}
            readOnly={readOnly}
            onChange={(v) => {
              setReason(v)
              setReasonMissing(false)
            }}
          />
          {reasonMissing && <Notice kind="error">訂正の理由を入れてください</Notice>}
          <p className={parts.hint}>訂正を確定するには理由が要ります（何を、なぜ直したか）</p>
        </>
      )}
      <div ref={messageRef} tabIndex={-1} className="addenda-notice">
        {message !== null && (
          <Notice kind={message.kind}>
            <ReopenText>{message.text}</ReopenText>
            {locked !== null && (
              // 直前に押したボタン（左端の［下書きを保存する］など）の場所に出さない：知らせの次の行の右端に置く（2度押しで入力を捨てない）。
              <div className={styles.abandon}>
                <Button disabled={rereading} onClick={() => void abandon()}>
                  入力を捨てて読み直す
                </Button>
              </div>
            )}
          </Notice>
        )}
      </div>
      {/* 文がなくても行を残す：保存の前後で下のボタンの位置を動かさない（2回目の押しが別の操作に当たらない）。 */}
      <p role="status" ref={statusRef} tabIndex={-1} className={styles.saveStatus}>
        {status}
      </p>
      {locked === null && (
        <div ref={actionsRef} className={parts.actions}>
          <Button disabled={busy || !dirty} onClick={() => void save(false)}>
            下書きを保存する
          </Button>
          <Button ref={confirmRef} disabled={busy || allBlank(form) || blankWhy} disabledReason={busy ? undefined : allBlank(form) ? 'どれかの欄を書くと確定へ進めます' : '訂正の理由が空のため、確定できません'} onClick={() => void openConfirm()}>
            {isCorrection ? '内容を確かめて訂正を確定する' : '確定へ進む'}
          </Button>
          <Button variant="heavy" className={parts.heavy} disabled={busy} onClick={() => setPhase({ kind: 'discard', sending: false, error: null })}>
            {discardTitle}
          </Button>
        </div>
      )}

      {phase.kind === 'confirm' && (
        <ConfirmDialog
          confirm={phase}
          title={isCorrection ? '追記の訂正を確定する' : '追記を確定する'}
          actionLabel={finalizeName}
          patient={patient}
          target={isCorrection ? `${target}　追記の第${draft.versionNumber - 1}版 → 第${draft.versionNumber}版（第${draft.versionNumber - 1}版は「訂正済み」として残り、書き換えられません）` : target}
          stale={stale}
          regionLabel={isCorrection ? '確定する訂正の内容' : '確定する追記の内容'}
          closing={isCorrection ? '元の記録の中身と確定日時、受付の状態は変わりません。' : '確定した追記は書き換わりません。元の記録の中身と確定日時は変わりません。'}
          base={base}
          isCorrection={isCorrection}
          onCancel={() => (phase.mode === 'unknown' || phase.mode === 'unsure' ? void rereadAfterUnknown() : setPhase({ kind: 'idle' }))}
          onSend={() => void sendFinalize(phase)}
          onReread={() => void rereadAfterUnknown()}
        />
      )}
      {phase.kind === 'discard' && (
        <ReasonDialogFrame
          title={discardTitle}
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
          {isCorrection && <p>今の追記（第{draft.versionNumber - 1}版）はそのまま残ります。</p>}
          <p>破棄した下書きは消えません。「破棄」の印と理由をつけて残り、元に戻せません。</p>
        </ReasonDialogFrame>
      )}
    </article>
  )
}

/**
 * 確定の窓（重い操作。UI-5-1・5-4）。スクロールするのは中身の区画だけで、患者・知らせ・ボタンは見えたままにする（V-07 の物差し）。
 * 訂正の理由（500文字まで）も区画の中の先頭に置く（外に置くと、低い画面でボタンが押し出される）。
 */
function ConfirmDialog({
  confirm,
  title,
  actionLabel,
  patient,
  target,
  stale,
  regionLabel,
  closing,
  base,
  isCorrection,
  onCancel,
  onSend,
  onReread,
}: {
  confirm: Confirm
  title: string
  actionLabel: string
  patient: PatientDetail
  target: string
  stale: string | null
  regionLabel: string
  closing: string
  base: Soap | null
  isCorrection: boolean
  onCancel: () => void
  onSend: () => void
  onReread: () => void
}) {
  const { sending, mode, text, quotations } = confirm
  // 出すのは保存した版だけ（今の欄の値を受け取らない。AD-11）。
  const { form, reason } = confirm.content
  const unchanged = base !== null && soapFields.every((f) => form[f] === base[f])
  return (
    <Dialog title={title} onCancel={sending ? undefined : onCancel} focusTitle>
      <WindowPatient patient={patient} />
      <p>{target}</p>
      {stale !== null && <Notice kind="warning">{stale}。今の版の中身を読み直してから確定してください。</Notice>}
      <DialogBody label={regionLabel}>
        {isCorrection && <p className={parts.text}>訂正の理由：{reason}</p>}
        {unchanged && <p>4欄は今の版と同じです</p>}
        <AddendumSoap soap={form} base={base ?? undefined} quotations={quotations.length === 0 ? null : <CarriedQuotations quotations={quotations} place="confirm" />} />
      </DialogBody>
      <p>
        {closing}
        {addendumBillingNote}
      </p>
      {text !== null && !sending && <Notice kind={mode === 'stopped' ? 'error' : 'warning'}>{text}</Notice>}
      {sending && <p role="status">{mode === 'unknown' ? '確かめています…' : '確定しています…'}</p>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          mode === 'unsure' ? (
            <Button onClick={onReread}>一覧を読み直す</Button>
          ) : (
            <Button variant="heavy" disabled={sending || mode === 'stopped'} onClick={onSend}>
              {mode === 'unknown' ? '確定されたか確かめる' : actionLabel}
            </Button>
          )
        }
      />
    </Dialog>
  )
}
