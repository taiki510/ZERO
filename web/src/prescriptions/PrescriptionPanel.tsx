// 面P1：処方の面（docs/specs/prescriptions-ui.md 3〜7節）。診察画面（画面X）のタブの中に置き、画面X が開いた受付の encounterId と
// その受付の患者 patientId だけを要求に入れる（PU-1）。読みの応答は、頼んだときの「回」と、応答の先頭の encounterId・patientId を
// 開いた受付と照らし、合わなければ表示に使わず「読み込めませんでした」にする（PU-3）。量の換算は画面でしない（サーバーの review を出す）。
// 量の上限・相互作用・禁忌・重複の判定・印は持たない（REQ-402 の7）。出し分けは表示の補助で、許可の判断はサーバーが行う。
import { useCallback, useContext, useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Dialog, formatDateOf, Notice, PatientNumber } from '../ui'
import { formatTime } from '../reception/format'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { finishedNotRevertableText } from '../reception/revertText'
import type { EncounterStatus } from '../reception/api'
import {
  createPrescription,
  discardPrescription,
  fetchPrescriptions,
  fetchSources,
  fetchUsages,
  finalizePrescription,
  lineErrors,
  savePrescription,
  searchDrugs,
  timingLabels,
  timingOrder,
  type Availability,
  type CopiedFrom,
  type Drug,
  type DrugUnit,
  type EncounterPrescriptions,
  type FinalizedRx,
  type LineError,
  type MyRxDraft,
  type PrescriptionSources,
  type ReviewLine,
  type RxLine,
  type SaveLine,
  type Timing,
  type TotalUnit,
  type Usage,
} from './api'
import styles from './PrescriptionPanel.module.css'
import { availabilityLabels, blockingText, durationText, lineErrorText, lineSummary, perLabels, quantityText, substanceLabels, timedText, totalText } from './format'

export type PrescriptionSummary = { drafts: number; others: number; finalized: number } | null

type Props = {
  encounterId: string
  patient: PatientDetail
  encounterStatus: EncounterStatus
  /** 帯2と同じアレルギーの文（patient-background.md 13.3節）。確定の確かめに出す。 */
  allergyText: string
  /** 帯2のアレルギーを読み直す（R2。確定の確かめを開いたとき）。 */
  onRereadAllergy: () => void
  /** タブの名前と記録の確定の止め方に使う件数（2.1・4.6節）。 */
  onSummary: (summary: PrescriptionSummary) => void
  onDirtyChange: (dirty: boolean) => void
  registerFlush: (flush: (() => Promise<boolean>) | null) => void
  /**
   * 見出しの［状態を戻す］が押せる形で出ているか（今日の「診察終了」で、会計連携の止めがなく、要る操作を持つとき。14.6・14.8）。
   * 出ていないときに［状態を戻す］へ案内しない（PR #924 の臨床安全の S1）。
   */
  revertable?: boolean
  /** 確定した院外処方の［処方箋を印刷する］（処方箋を見る権限があるときだけ渡す）。 */
  onOpenSlips?: (prescriptionId: string) => void
}

const autosaveDelayMs = 3000

/** 全角の数字・小数点・カンマを半角にする（知らせを出すかの判定だけに使う。直した値はサーバーの応答のもの）。 */
const toHalfWidth = (s: string) => s.replace(/[０-９．，]/g, (c) => String.fromCharCode(c.charCodeAt(0) - 0xfee0))

type LineForm = {
  key: string
  drug: { releaseId: string; code: string; name: string; units: readonly DrugUnit[] } | null
  per: 'once' | 'daily'
  timedMode: boolean
  unit: string
  amount: string
  timed: Partial<Record<Timing, string>>
  usage: { releaseId: string; code: string; name: string; timings: readonly Timing[]; durationKind: 'days' | 'times' } | null
  days: string
  note: string
  availability: Availability | null
  /** 投与総量が要る薬（注射・外用）か。要る行にだけ投与総量の欄を出す（prescription-slips.md 17.11）。 */
  totalRequired: boolean
  /** 選べる投与総量の単位（行の版のこの薬のもの）。 */
  totalUnits: readonly TotalUnit[]
  totalAmount: string
  totalUnit: string
  /** 投与総量の全角を半角に直した知らせ（欄の下に出す。書き換えたら消す）。 */
  totalNote?: string
}

type SaveState = { kind: 'clean' } | { kind: 'saving' } | { kind: 'saved'; at: string } | { kind: 'failed'; message: string }
type CardBlock = 'mismatch' | 'not-author' | 'discarded' | 'finalized' | 'conflict' | null

type Card = {
  prescriptionId: string
  revision: number
  lastDraftedAt: string | null
  dispensing: string
  copiedFrom: CopiedFrom | null
  lines: LineForm[]
  savedKey: string
  review: readonly ReviewLine[] | null
  reviewKey: string
  errors: readonly LineError[]
  save: SaveState
  block: CardBlock
  showSource: boolean
  normalizedNote: string | null
}

type Confirm = { prescriptionId: string; revision: number; draft: MyRxDraft; requestId: string; acks: number[]; phase: 'confirm' | 'sending' | 'unknown' }

type ListView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: EncounterPrescriptions }
type SourcesView = null | { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: PrescriptionSources }

let keySeq = 0
const newKey = () => `l${++keySeq}`

function emptyLine(): LineForm {
  return {
    key: newKey(),
    drug: null,
    per: 'once',
    timedMode: false,
    unit: '',
    amount: '',
    timed: {},
    usage: null,
    days: '',
    note: '',
    availability: null,
    totalRequired: false,
    totalUnits: [],
    totalAmount: '',
    totalUnit: '',
  }
}

function lineFromServer(l: RxLine, usages: readonly Usage[]): LineForm {
  const usage = l.usageCode === null ? null : usages.find((u) => u.code === l.usageCode && u.releaseId === l.usageReleaseId) ?? null
  const dose = l.dose
  const timings = usage?.timings ?? (dose?.mode === 'per_timing' ? dose.doses.map((d) => d.timing) : [])
  return {
    key: newKey(),
    drug: {
      releaseId: l.drugReleaseId,
      code: l.drugCode,
      name: l.drugName,
      units: dose === null ? [] : [{ code: dose.unit, label: l.unitLabel ?? dose.unit, substance: dose.substance, decimals: -1 }],
    },
    per: dose?.mode === 'uniform' ? dose.per : 'once',
    timedMode: dose?.mode === 'per_timing',
    unit: dose?.unit ?? '',
    amount: dose?.mode === 'uniform' ? dose.amount : '',
    timed: dose?.mode === 'per_timing' ? Object.fromEntries(dose.doses.map((d) => [d.timing, d.amount])) : {},
    usage:
      l.usageCode === null || l.usageReleaseId === null
        ? null
        : { releaseId: l.usageReleaseId, code: l.usageCode, name: l.usageName ?? l.usageCode, timings, durationKind: l.duration?.kind ?? usage?.durationKind ?? 'days' },
    days: l.duration?.value ?? '',
    note: l.note,
    availability: l.availability,
    totalRequired: l.totalRequired,
    // 行の版にその単位がなくなっていても（古い版の行）、入れた値は出し続ける
    totalUnits:
      l.total !== null && !l.totalUnits.some((u) => u.code === l.total?.unit) ? [...l.totalUnits, { code: l.total.unit, label: l.total.unitLabel, decimals: -1 }] : l.totalUnits,
    totalAmount: l.total?.amount ?? '',
    totalUnit: l.total?.unit ?? l.totalUnits[0]?.code ?? '',
  }
}

/** 送る行（薬を選んでいない行は送らない。量・用法と日数は揃ったときだけ送る）。行の番号は画面の並びの番号。 */
function bodyLines(lines: readonly LineForm[]): SaveLine[] {
  const result: SaveLine[] = []
  lines.forEach((l, i) => {
    if (l.drug === null) return
    const line: SaveLine = { lineNo: i + 1, drugReleaseId: l.drug.releaseId, drugCode: l.drug.code, note: l.note }
    const unit = l.drug.units.find((u) => u.code === l.unit)
    if (l.timedMode) {
      const doses = timingOrder.filter((t) => (l.timed[t] ?? '') !== '').map((t) => ({ timing: t, amount: l.timed[t] ?? '' }))
      if (doses.length > 0 && unit !== undefined) line.dose = { mode: 'per_timing', unit: unit.code, substance: unit.substance, doses }
    } else if (l.amount !== '' && unit !== undefined) {
      line.dose = { mode: 'uniform', amount: l.amount, unit: unit.code, per: l.per, substance: unit.substance }
    }
    if (l.usage !== null && l.days !== '') {
      line.usageReleaseId = l.usage.releaseId
      line.usageCode = l.usage.code
      line.duration = { kind: l.usage.durationKind, value: l.days }
    }
    // 投与総量は数を入れたときだけ送る（単位がなければ送ってサーバーの 400 で知らせる）
    if (l.totalAmount !== '') line.total = { amount: l.totalAmount, unit: l.totalUnit }
    result.push(line)
  })
  return result
}

const keyOf = (lines: readonly LineForm[], dispensing: string) => JSON.stringify([dispensing, bodyLines(lines)])

function cardFromDraft(d: MyRxDraft, usages: readonly Usage[]): Card {
  const lines = d.lines.length === 0 ? [emptyLine()] : d.lines.map((l) => lineFromServer(l, usages))
  const key = keyOf(lines, d.dispensing)
  return {
    prescriptionId: d.prescriptionId,
    revision: d.revision,
    lastDraftedAt: d.lastDraftedAt,
    dispensing: d.dispensing,
    copiedFrom: d.copiedFrom,
    lines,
    savedKey: key,
    review: d.review,
    reviewKey: key,
    errors: [],
    save: { kind: 'clean' },
    block: null,
    showSource: false,
    normalizedNote: null,
  }
}

function newRequestId(): string {
  return crypto.randomUUID()
}

// 日付の書式は ui/format.ts に寄せる（#666。#724 の推奨4）。
const formatDate = (iso: string) => formatDateOf(iso)

const mismatchText = 'この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。'

export function PrescriptionPanel({ encounterId, patient, encounterStatus, allergyText, onRereadAllergy, onSummary, onDirtyChange, registerFlush, revertable = false, onOpenSlips }: Props) {
  const statusLabels = useStatusLabels()
  const env = useContext(PatientsEnvContext)
  const [list, setList] = useState<ListView>({ phase: 'loading' })
  const [usages, setUsages] = useState<readonly Usage[] | null>(null)
  const [cards, setCards] = useState<Card[]>([])
  const [sources, setSources] = useState<SourcesView>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [discard, setDiscard] = useState<Card | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [panelBlock, setPanelBlock] = useState<string | null>(null)
  const [blockers, setBlockers] = useState<Record<string, string[]>>({})
  const cardsRef = useRef(cards)
  const usagesRef = useRef(usages)
  useLayoutEffect(() => {
    cardsRef.current = cards
    usagesRef.current = usages
  })
  /** 読みの通し番号（PU-3：最後に頼んだ読みだけを当てる）。画面が閉じたら当てない。 */
  const listSeq = useRef(0)
  const sourcesSeq = useRef(0)
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const savingChains = useRef(new Map<string, Promise<unknown>>())
  const createRequest = useRef<string | null>(null)

  const failure = useCallback(
    (error: unknown, what: string): string => {
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return ''
      }
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return '処方を書く権限がありません。'
      }
      if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
      return `${what}。時間をおいてもう一度試してください。`
    },
    [env],
  )

  /** 開いた受付・患者の応答か（PU-3）。 */
  const matches = useCallback((r: { encounterId: string; patientId: string }) => r.encounterId === encounterId && r.patientId === patient.patientId, [encounterId, patient.patientId])

  /** 受付の処方の一覧を読み直す。合わない・失敗なら null（表示は「読み込めませんでした」）。 */
  const loadList = useCallback(async (): Promise<EncounterPrescriptions | null> => {
    const mine = ++listSeq.current
    try {
      const r = await fetchPrescriptions(encounterId)
      if (!alive.current || mine !== listSeq.current) return null
      if (!r.ok || !matches(r.value)) {
        setList({ phase: 'failed' })
        return null
      }
      setList({ phase: 'ok', data: r.value })
      return r.value
    } catch (error) {
      if (!alive.current || mine !== listSeq.current) return null
      setList({ phase: 'failed' })
      const text = failure(error, '処方を読み込めませんでした')
      if (text !== '') setMessage(text)
      return null
    }
  }, [encounterId, matches, failure])

  /** 一覧の自分の下書きを、カードに当てる（入力中のカードは残し、なくなったカードは消す）。 */
  const takeDrafts = useCallback((data: EncounterPrescriptions, replace: string[] = []) => {
    const u = usagesRef.current ?? []
    setCards((current) => {
      const next: Card[] = []
      for (const d of data.myDrafts) {
        const existing = current.find((c) => c.prescriptionId === d.prescriptionId)
        next.push(existing !== undefined && !replace.includes(d.prescriptionId) ? existing : cardFromDraft(d, u))
      }
      return next
    })
  }, [])

  useEffect(() => {
    let stop = false
    void (async () => {
      const u = await fetchUsages().catch(() => null)
      if (stop) return
      const usageList = u !== null && u.ok ? u.value : []
      usagesRef.current = usageList
      setUsages(usageList)
      const data = await loadList()
      if (stop || data === null) return
      takeDrafts(data)
    })()
    return () => {
      stop = true
    }
  }, [loadList, takeDrafts])

  // タブの名前の件数（2.1節）。自分の下書きは画面のカード、他の医師の下書きと確定は一覧から。
  useEffect(() => {
    if (list.phase !== 'ok') {
      onSummary(null)
      return
    }
    onSummary({ drafts: cards.length + list.data.otherDrafts.length, others: list.data.otherDrafts.length, finalized: list.data.finalized.length })
  }, [list, cards.length, onSummary])

  const dirty = cards.some((c) => c.block === null && keyOf(c.lines, c.dispensing) !== c.savedKey)
  useEffect(() => {
    onDirtyChange(dirty)
  }, [dirty, onDirtyChange])

  const updateCard = useCallback((id: string, f: (c: Card) => Card) => {
    setCards((cs) => cs.map((c) => (c.prescriptionId === id ? f(c) : c)))
  }, [])

  const onProblem = useCallback(
    async (id: string | null, p: Problem, what: string) => {
      switch (p.type) {
        case 'prescription-context-mismatch':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'mismatch', save: { kind: 'failed', message: '保存していません' } }))
          setPanelBlock(mismatchText)
          return
        case 'copy-source-mismatch':
          setSources(null)
          setPanelBlock('この画面は、開いている患者・受付と合いません。処方は作っていません。受付一覧から開き直してください。')
          return
        case 'not-draft-author':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'not-author' }))
          setMessage('この下書きは別の利用者のものなので、保存・確定できません。')
          return
        case 'draft-discarded':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'discarded' }))
          setMessage('この下書きは、別の画面で破棄されています。')
          return
        case 'draft-already-finalized': {
          setMessage('この処方は、既に確定されています（別の画面で確定した可能性があります）。')
          const data = await loadList()
          if (data !== null) takeDrafts(data)
          return
        }
        case 'draft-revision-conflict':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'conflict' }))
          setMessage(
            `この下書きは、別の画面で保存されています${typeof p.body.lastDraftedAt === 'string' ? `（${formatTime(p.body.lastDraftedAt)}）` : ''}。この画面の入力は、まだ保存されていません。［保存されている内容に切り替える］で読み直してください。`,
          )
          return
        case 'master-release-changed': {
          setMessage('薬・用法の一覧が新しい版に変わりました。印の付いた行を選び直してください。')
          const u = await fetchUsages().catch(() => null)
          if (u !== null && u.ok) setUsages(u.value)
          if (id !== null) updateCard(id, (c) => ({ ...c, lines: c.lines.map((l) => ({ ...l, availability: 'release-outdated' })), save: { kind: 'failed', message: '保存できませんでした' } }))
          return
        }
        case 'master-not-loaded':
          setPanelBlock('この医療機関には薬・用法の一覧が読み込まれていません。管理者に頼んでください。')
          return
        case 'encounter-cancelled':
          setPanelBlock('この受付は取り消されています。受付一覧を読み直してください。')
          return
        case 'encounter-examination-finished':
          setPanelBlock('記録が確定したため、この受付に処方を足せません。')
          return
        case 'copy-source-not-current':
          setMessage('選んだ処方は、選んでから写すまでの間に訂正・取消されました。一覧を読み直しました。')
          return
        case 'request-id-reused':
          setMessage('同じ操作が別の内容で送られています。画面を読み直してください。')
          return
        default:
          if (p.status === 400 && id !== null) {
            const errors = lineErrors(p.body)
            updateCard(id, (c) => ({ ...c, errors, save: { kind: 'failed', message: `保存できませんでした（入力の誤り ${errors.length || 1} 件）` } }))
            return
          }
          setMessage(`${what}。時間をおいてもう一度試してください。`)
      }
    },
    [updateCard, loadList, takeDrafts],
  )

  /** カードを保存する（同じカードへの保存は1件ずつ）。保存できた（保存するものがない）ら最新のカード、だめなら null。 */
  const saveCard = useCallback(
    (id: string): Promise<Card | null> => {
      const previous = savingChains.current.get(id) ?? Promise.resolve()
      const run = previous.then(async (): Promise<Card | null> => {
        const card = cardsRef.current.find((c) => c.prescriptionId === id)
        if (card === undefined || card.block !== null) return null
        const lines = bodyLines(card.lines)
        const key = keyOf(card.lines, card.dispensing)
        if (key === card.savedKey) return card
        updateCard(id, (c) => ({ ...c, save: { kind: 'saving' } }))
        try {
          const r = await savePrescription(id, { patientId: patient.patientId, encounterId, expectedRevision: card.revision, dispensing: card.dispensing, lines })
          if (!alive.current) return null
          if (!r.ok) {
            await onProblem(id, r.problem, '保存できませんでした')
            return null
          }
          // 保存できた内容をカードに当てる（純な関数。次の保存がすぐ読めるよう、写し cardsRef にも先に当てる）。
          const apply = (c: Card): Card => {
            let converted = false
            // 全角を直した値は、送った後に欄が書き換わっていないときだけ入れる（どの入力への答えかを持つ。4.3節）。
            const sentLines = card.lines.map((l, i) => {
              const n = r.value.normalized.find((x) => x.lineNo === i + 1)
              if (n === undefined) return l
              const amount = n.amount !== null && !l.timedMode && l.amount !== n.amount ? n.amount : l.amount
              const days = n.duration !== null && l.days !== n.duration ? n.duration : l.days
              if (amount !== l.amount || days !== l.days) converted = true
              // 投与総量は、直した値を欄に入れ、何をどう直したかを欄の下に出す（prescription-slips.md 17.11）
              const total = n.total !== null && l.totalAmount !== n.total ? n.total : l.totalAmount
              const totalNote = total !== l.totalAmount && toHalfWidth(l.totalAmount) !== l.totalAmount ? `全角の数字を半角に直しました（${l.totalAmount} → ${total}）` : l.totalNote
              return { ...l, amount, days, totalAmount: total, totalNote }
            })
            const savedKey = keyOf(sentLines, card.dispensing)
            const unchanged = keyOf(c.lines, c.dispensing) === key
            const lines2 = (unchanged ? sentLines : c.lines).map((l, i) => {
              const a = r.value.availability.find((x) => x.lineNo === i + 1)
              return a === undefined ? l : { ...l, availability: a.availability }
            })
            return {
              ...c,
              lines: lines2,
              revision: r.value.revision,
              lastDraftedAt: r.value.lastDraftedAt,
              savedKey,
              review: r.value.review,
              reviewKey: savedKey,
              errors: [],
              save: { kind: 'saved', at: r.value.lastDraftedAt },
              normalizedNote: converted ? '全角の数字を半角に直しました' : null,
            }
          }
          const latest = cardsRef.current.find((c) => c.prescriptionId === id)
          const result = latest === undefined ? null : apply(latest)
          if (result !== null) cardsRef.current = cardsRef.current.map((c) => (c.prescriptionId === id ? result : c))
          setCards((cs) => cs.map((c) => (c.prescriptionId === id ? apply(c) : c)))
          return result
        } catch (error) {
          const text = failure(error, '保存できませんでした')
          updateCard(id, (c) => ({ ...c, save: { kind: 'failed', message: '保存できませんでした' } }))
          if (text !== '') setMessage(text)
          return null
        }
      })
      savingChains.current.set(id, run.catch(() => null))
      return run
    },
    [encounterId, patient.patientId, onProblem, failure, updateCard],
  )

  const flushAll = useCallback(async (): Promise<boolean> => {
    let ok = true
    for (const c of cardsRef.current) {
      if (c.block !== null) continue
      if ((await saveCard(c.prescriptionId)) === null) ok = false
    }
    return ok
  }, [saveCard])

  useEffect(() => {
    registerFlush(flushAll)
    return () => registerFlush(null)
  }, [registerFlush, flushAll])

  // 自動の保存：最後の入力から3秒（4.7節）。確定の確かめの間は止める。
  const dirtyKeys = cards.filter((c) => c.block === null && keyOf(c.lines, c.dispensing) !== c.savedKey).map((c) => `${c.prescriptionId}:${keyOf(c.lines, c.dispensing)}`).join('|')
  useEffect(() => {
    if (dirtyKeys === '' || confirm !== null) return
    const timer = window.setTimeout(() => void flushAll(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [dirtyKeys, confirm, flushAll])

  const started = encounterStatus === 'in_examination'
  const finished = encounterStatus === 'examination_finished' || encounterStatus === 'awaiting_billing' || encounterStatus === 'settled'
  const canCreate = started && panelBlock === null

  const create = async (copyFromVersionId?: string) => {
    setMessage(null)
    setNotice(null)
    if (createRequest.current === null) createRequest.current = newRequestId()
    try {
      const r = await createPrescription(encounterId, { requestId: createRequest.current, patientId: patient.patientId, ...(copyFromVersionId === undefined ? {} : { copyFromVersionId }) })
      createRequest.current = null
      if (!r.ok) {
        await onProblem(null, r.problem, '処方を作れませんでした')
        if (r.problem.type === 'copy-source-not-current') await openSources()
        return
      }
      setSources(null)
      const data = await loadList()
      if (data === null) return
      const created = data.myDrafts.find((d) => d.prescriptionId === r.value.prescriptionId)
      takeDrafts(data)
      if (created !== undefined && cardsRef.current.every((c) => c.prescriptionId !== created.prescriptionId)) {
        setCards((cs) => [...cs.filter((c) => c.prescriptionId !== created.prescriptionId), cardFromDraft(created, usagesRef.current ?? [])])
      }
    } catch (error) {
      const text = failure(error, '処方を作れませんでした')
      if (text !== '') setMessage(text)
    }
  }

  const openSources = async () => {
    const mine = ++sourcesSeq.current
    setSources({ phase: 'loading' })
    try {
      const r = await fetchSources(encounterId)
      if (!alive.current || mine !== sourcesSeq.current) return
      setSources(r.ok && matches(r.value) ? { phase: 'ok', data: r.value } : { phase: 'failed' })
    } catch (error) {
      if (!alive.current || mine !== sourcesSeq.current) return
      setSources({ phase: 'failed' })
      failure(error, '写す元を読み込めませんでした')
    }
  }

  const openConfirm = async (id: string) => {
    setMessage(null)
    setNotice(null)
    const saved = await saveCard(id)
    if (saved === null) return
    const data = await loadList()
    if (data === null) return
    const draft = data.myDrafts.find((d) => d.prescriptionId === id)
    if (draft === undefined) {
      setMessage('この下書きが見つかりません。画面を読み直してください。')
      return
    }
    updateCard(id, (c) => ({ ...c, review: draft.review, reviewKey: c.savedKey, revision: draft.revision }))
    const reasons = draft.review.flatMap((r) =>
      r.blocking.map((b) => `行${r.lineNo}：${b === 'incomplete' || b === 'total-quantity-missing' ? blockingText(b, r.totalQuantityCause, null) : '選び直しが要る（薬・用法が今の一覧で使えません）'}`),
    )
    if (!draft.complete && draft.lines.length === 0) reasons.push('薬が1つもありません')
    if (reasons.length > 0) {
      setBlockers((b) => ({ ...b, [id]: reasons }))
      return
    }
    setBlockers((b) => ({ ...b, [id]: [] }))
    onRereadAllergy()
    setConfirm({ prescriptionId: id, revision: draft.revision, draft, requestId: newRequestId(), acks: [], phase: 'confirm' })
  }

  const sendFinalize = async (c: Confirm) => {
    setConfirm({ ...c, phase: 'sending' })
    try {
      const r = await finalizePrescription(c.prescriptionId, { requestId: c.requestId, patientId: patient.patientId, encounterId, expectedRevision: c.revision, acknowledgedNoteLines: c.acks })
      if (!alive.current) return
      if (r.ok) {
        setConfirm(null)
        setNotice(`処方を確定しました（${formatTime(r.value.finalizedAt)}）。受付の状態は変わりません（記録を確定すると「診察終了」になります）。`)
        const data = await loadList()
        if (data !== null) takeDrafts(data)
        return
      }
      if (r.problem.status === 503 || r.problem.type === 'commit-outcome-unknown') {
        setConfirm({ ...c, phase: 'unknown' })
        return
      }
      if (r.problem.type === 'note-quantity-unacknowledged') {
        setConfirm({ ...c, phase: 'confirm' })
        setMessage('補足に量が書かれた行を確かめてください。')
        return
      }
      setConfirm(null)
      if (r.problem.type === 'master-entry-unavailable' || r.problem.type === 'prescription-incomplete') {
        setMessage('確定できない行があります。印の付いた行を直してください。')
        const data = await loadList()
        if (data !== null) takeDrafts(data, [c.prescriptionId])
        return
      }
      await onProblem(c.prescriptionId, r.problem, '確定できませんでした')
    } catch (error) {
      if (error instanceof NetworkError) {
        setConfirm({ ...c, phase: 'unknown' })
        return
      }
      setConfirm(null)
      const text = failure(error, '確定できませんでした')
      if (text !== '') setMessage(text)
    }
  }

  const doDiscard = async (card: Card) => {
    setDiscard(null)
    try {
      const r = await discardPrescription(card.prescriptionId, { patientId: patient.patientId, encounterId, expectedRevision: card.revision })
      if (!r.ok) {
        await onProblem(card.prescriptionId, r.problem, '破棄できませんでした')
        return
      }
      setNotice(`処方の下書きを破棄しました（${formatTime(new Date().toISOString())}）。`)
      setCards((cs) => cs.filter((c) => c.prescriptionId !== card.prescriptionId))
      const data = await loadList()
      if (data !== null) takeDrafts(data)
    } catch (error) {
      const text = failure(error, '破棄できませんでした')
      if (text !== '') setMessage(text)
    }
  }

  const reloadCard = async (id: string) => {
    const data = await loadList()
    if (data === null) return
    setMessage(null)
    updateCard(id, (c) => ({ ...c, block: null }))
    takeDrafts(data, [id])
  }

  if (list.phase === 'loading') return <p role="status">処方を読み込んでいます…</p>
  if (list.phase === 'failed') {
    return (
      <div>
        <Notice kind="error">処方を読み込めませんでした。［読み直す］を押してください。</Notice>
        {message !== null && <Notice kind="error">{message}</Notice>}
        <button
          type="button"
          onClick={() =>
            void (async () => {
              setList({ phase: 'loading' })
              const data = await loadList()
              if (data !== null) takeDrafts(data)
            })()
          }
        >
          読み直す
        </button>
      </div>
    )
  }

  const data = list.data
  const masterLine = usages !== null && usages.length > 0 ? `用法 ${usages[0].source} ${usages[0].version}` : null

  return (
    <div className="prescription-panel">
      {notice !== null && <Notice kind="done">{notice}</Notice>}
      {panelBlock !== null && <Notice kind="error">{panelBlock}</Notice>}
      {message !== null && <Notice kind="error">{message}</Notice>}
      {finished && (
        <Notice kind="info">
          {revertable
            ? <>記録を確定した後の受付には処方を足せません。足すときは、見出しの［状態を戻す］で受付を「{statusLabels.in_examination}」に戻してください。</>
            : finishedNotRevertableText('処方')}
        </Notice>
      )}
      {!started && !finished && encounterStatus !== 'cancelled' && <p>この受付はまだ「{statusLabels[encounterStatus]}」です。処方を書くには、記録の面で［診察を始める］を押してください。</p>}
      {data.otherDrafts.map((o) => (
        <Notice key={o.prescriptionId} kind="info">
          この受付には、{staffName(o.author)} 医師の処方の下書き（未確定）があります。中身は書いた医師だけが見られます。この下書きが確定か破棄されるまで、記録を確定できません。
        </Notice>
      ))}

      {cards.map((card, i) => (
        <DraftCard
          key={card.prescriptionId}
          index={i + 1}
          card={card}
          usages={usages ?? []}
          readOnly={card.block !== null || confirm !== null || !started}
          blockers={blockers[card.prescriptionId] ?? null}
          onChange={(f) => updateCard(card.prescriptionId, f)}
          onSave={() => void saveCard(card.prescriptionId)}
          onFinalize={() => void openConfirm(card.prescriptionId)}
          onDiscard={() => setDiscard(card)}
          onReload={() => void reloadCard(card.prescriptionId)}
        />
      ))}

      <section aria-labelledby="rx-finalized-title" className="rx-finalized">
        <h3 id="rx-finalized-title">この受付の確定した処方（{data.finalized.length}件）</h3>
        {data.finalized.length === 0 && cards.length === 0 && data.otherDrafts.length === 0 && <p>この受付の処方はまだありません（［前回の処方を写す］か［新しい処方を書く］で始めます）</p>}
        {data.finalized.map((f, i) => (
          <FinalizedCard key={f.versionId} index={i + 1} rx={f} onOpenSlips={onOpenSlips === undefined ? undefined : () => onOpenSlips(f.prescriptionId)} />
        ))}
      </section>

      {!finished && (
        <p className="form-actions">
          <button type="button" onClick={() => void openSources()} disabled={panelBlock !== null}>
            前回の処方を写す
          </button>
          <button type="button" disabled={!canCreate} onClick={() => void create()}>
            新しい処方を書く
          </button>
        </p>
      )}

      {sources !== null && (
        <section aria-labelledby="rx-sources-title" className="rx-sources">
          {sources.phase === 'loading' && <p role="status">写す元を読み込んでいます…</p>}
          {sources.phase === 'failed' && <Notice kind="error">写す元を読み込めませんでした。もう一度［前回の処方を写す］を押してください。</Notice>}
          {sources.phase === 'ok' &&
            (sources.data.items.length === 0 ? (
              <p id="rx-sources-title">
                患者ID <PatientNumber value={patient.patientNumber} />　{patient.name} さんの確定した処方はありません。
              </p>
            ) : (
              <>
                <h3 id="rx-sources-title">
                  患者ID <PatientNumber value={patient.patientNumber} />　{patient.name} さんの処方（今の確定版。新しい順）
                </h3>
                <table>
                  <thead>
                    <tr>
                      <th scope="col">確定日</th>
                      <th scope="col">医師</th>
                      <th scope="col">院外/院内</th>
                      <th scope="col">薬（量・用法・日数）</th>
                      <th scope="col">印</th>
                      <th scope="col">操作</th>
                    </tr>
                  </thead>
                  <tbody>
                    {sources.data.items.map((s) => (
                      <tr key={s.versionId}>
                        <td>{formatDate(s.finalizedAt)}</td>
                        <td>{staffName(s.finalizedBy)}</td>
                        <td>{s.dispensing === 'inside' ? '院内' : '院外'}</td>
                        <td>{s.lines.map((l) => lineSummary(l)).join('／')}</td>
                        <td>{s.lines.some((l) => l.availability !== null && l.availability !== 'ok') ? '選び直しが要る行があります' : 'なし'}</td>
                        <td>
                          <button type="button" disabled={!canCreate} onClick={() => void create(s.versionId)}>
                            この処方を写す
                          </button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </>
            ))}
          <button type="button" onClick={() => setSources(null)}>
            やめる
          </button>
        </section>
      )}

      <p className="field-hint">薬・用法の一覧：{masterLine ?? '読み込んでいません'}</p>

      {confirm !== null && (
        <ConfirmDialog
          confirm={confirm}
          patient={patient}
          allergyText={allergyText}
          otherFinalized={data.finalized.length}
          otherDrafts={cards.length - 1}
          onAck={(lineNo, checked) => setConfirm({ ...confirm, acks: checked ? [...confirm.acks, lineNo].sort((a, b) => a - b) : confirm.acks.filter((n) => n !== lineNo) })}
          onCancel={() => setConfirm(null)}
          onSend={() => void sendFinalize(confirm)}
        />
      )}
      {discard !== null && (
        <Dialog title="処方の下書きを破棄する" onCancel={() => setDiscard(null)}>
          <p>この処方（{discard.dispensing === 'inside' ? '院内' : '院外'}、{bodyLines(discard.lines).length}剤）の下書きを破棄します。破棄した下書きは戻せません（破棄したことは記録に残ります）。</p>
          <div className="dialog-actions">
            <button type="button" onClick={() => setDiscard(null)}>
              やめる
            </button>
            <span className="spacer" />
            <button type="button" className="danger" onClick={() => void doDiscard(discard)}>
              破棄する
            </button>
          </div>
        </Dialog>
      )}
    </div>
  )
}

function FinalizedCard({ index, rx, onOpenSlips }: { index: number; rx: FinalizedRx; onOpenSlips?: () => void }) {
  return (
    <article className="rx-card rx-card-finalized">
      <h4>
        処方{index}　{rx.dispensing === 'inside' ? '院内処方' : '院外処方'}　確定（確定：{staffName(rx.finalizedBy)} {formatDate(rx.finalizedAt)} {formatTime(rx.finalizedAt)}）
        {rx.copiedFrom !== null && `　写し（元：${formatDate(rx.copiedFrom.finalizedAt)} ${staffName(rx.copiedFrom.finalizedBy)} 確定）`}
      </h4>
      <ul>
        {rx.lines.map((l) => (
          <li key={l.lineNo}>
            {lineSummary(l)}
            {l.note !== '' && `　補足：${l.note}`}
          </li>
        ))}
      </ul>
      {/* 確定した院外処方から、この受付の処方箋の画面を開く（医師が刷る医療機関。prescription-slips.md 17.1 の2） */}
      {onOpenSlips !== undefined && rx.dispensing === 'outside' && (
        <p className="form-actions">
          <button type="button" onClick={onOpenSlips}>
            処方箋を印刷する
          </button>
        </p>
      )}
    </article>
  )
}

function DraftCard({
  index,
  card,
  usages,
  readOnly,
  blockers,
  onChange,
  onSave,
  onFinalize,
  onDiscard,
  onReload,
}: {
  index: number
  card: Card
  usages: readonly Usage[]
  readOnly: boolean
  blockers: string[] | null
  onChange: (f: (c: Card) => Card) => void
  onSave: () => void
  onFinalize: () => void
  onDiscard: () => void
  onReload: () => void
}) {
  const key = keyOf(card.lines, card.dispensing)
  const dirty = key !== card.savedKey
  const review = card.reviewKey === key ? card.review : null
  const setLine = (k: string, f: (l: LineForm) => LineForm) => onChange((c) => ({ ...c, lines: c.lines.map((l) => (l.key === k ? f(l) : l)) }))
  const reasons =
    review === null
      ? null
      : review.flatMap((r) =>
          r.blocking.map((b) => {
            const l = card.lines[r.lineNo - 1]
            return `行${r.lineNo}：${blockingText(b, r.totalQuantityCause, l?.availability ?? null)}`
          }),
        )
  const shown = blockers !== null && blockers.length > 0 ? blockers : reasons
  return (
    <article className="rx-card" aria-label={`処方${index}`}>
      <h4>
        処方{index}
        <label>
          <span className="visually-hidden">院外・院内</span>
          <select value={card.dispensing} disabled={readOnly} onChange={(e) => onChange((c) => ({ ...c, dispensing: e.target.value }))}>
            <option value="outside">院外処方</option>
            <option value="inside">院内処方</option>
          </select>
        </label>
        　下書き{card.lastDraftedAt !== null && `（最後に保存 ${formatTime(card.lastDraftedAt)}）`}
        {card.copiedFrom !== null && (
          <>
            　写し（元：{formatDate(card.copiedFrom.finalizedAt)} {staffName(card.copiedFrom.finalizedBy)} 確定）
            <button type="button" onClick={() => onChange((c) => ({ ...c, showSource: !c.showSource }))}>
              元を見る
            </button>
          </>
        )}
      </h4>
      {card.showSource && card.copiedFrom !== null && (
        <div className="rx-source-view">
          <p>
            元の処方：{formatDate(card.copiedFrom.finalizedAt)} {staffName(card.copiedFrom.finalizedBy)} 確定（第{card.copiedFrom.versionNumber}版）。写した元の処方は変わりません。
          </p>
          <ul>{(card.copiedFrom.lines ?? []).map((l) => <li key={l.lineNo}>{lineSummary(l)}</li>)}</ul>
        </div>
      )}
      {card.block === 'mismatch' && <p>この処方は読むだけにしました（保存していません）。</p>}
      {card.block === 'conflict' && (
        <p>
          <button type="button" onClick={onReload}>
            保存されている内容に切り替える
          </button>
        </p>
      )}
      <table className="rx-lines">
        <thead>
          <tr>
            <th scope="col">行</th>
            <th scope="col">薬</th>
            <th scope="col">量</th>
            <th scope="col">用法</th>
            <th scope="col">日数</th>
          </tr>
        </thead>
        <tbody>
          {card.lines.map((l, i) => (
            <LineEditor
              key={l.key}
              lineNo={i + 1}
              line={l}
              usages={usages}
              readOnly={readOnly}
              errors={card.errors.filter((e) => e.lineNo === i + 1)}
              review={review?.find((r) => r.lineNo === i + 1) ?? null}
              onChange={(f) => setLine(l.key, f)}
              onRemove={() => onChange((c) => ({ ...c, lines: c.lines.length === 1 ? [emptyLine()] : c.lines.filter((x) => x.key !== l.key) }))}
              onBlur={onSave}
            />
          ))}
        </tbody>
      </table>
      {card.normalizedNote !== null && <p className="field-hint">{card.normalizedNote}</p>}
      <p>
        <button type="button" disabled={readOnly || card.lines.length >= 50} onClick={() => onChange((c) => ({ ...c, lines: [...c.lines, emptyLine()] }))}>
          薬を足す
        </button>
      </p>
      <p>確定できない理由：{shown === null ? (dirty ? '保存すると出ます' : 'なし') : shown.length === 0 ? 'なし' : shown.join('／')}</p>
      <div className="form-actions">
        <button type="button" disabled={readOnly || !dirty} onClick={onSave}>
          下書きを保存する
        </button>
        <span role="status" className="save-state">
          {card.save.kind === 'saving' && '保存しています…'}
          {card.save.kind !== 'saving' && card.save.kind !== 'failed' && dirty && '保存していない変更があります'}
          {card.save.kind === 'saved' && !dirty && `保存しました（${formatTime(card.save.at)}）`}
          {card.save.kind === 'failed' && card.save.message}
        </span>
        <button type="button" disabled={readOnly} onClick={onDiscard}>
          下書きを破棄する
        </button>
        <span className="spacer" />
        <button type="button" className="primary" disabled={readOnly || (!dirty && shown !== null && shown.length > 0)} onClick={onFinalize}>
          内容を確かめて確定する
        </button>
      </div>
    </article>
  )
}

function LineEditor({
  lineNo,
  line,
  usages,
  readOnly,
  errors,
  review,
  onChange,
  onRemove,
  onBlur,
}: {
  lineNo: number
  line: LineForm
  usages: readonly Usage[]
  readOnly: boolean
  errors: readonly LineError[]
  review: ReviewLine | null
  onChange: (f: (l: LineForm) => LineForm) => void
  onRemove: () => void
  onBlur: () => void
}) {
  const unit = line.drug?.units.find((u) => u.code === line.unit)
  const totalUnit = line.totalUnits.find((u) => u.code === line.totalUnit)
  const errorFor = (prefix: string) => errors.filter((e) => e.field === prefix || e.field.startsWith(`${prefix}.`) || (prefix === 'dose' && e.field.startsWith('doses[')))
  const doseErrors = errorFor('dose')
  const usageTimings = line.usage?.timings ?? []
  const dropped = line.timedMode ? timingOrder.filter((t) => (line.timed[t] ?? '') !== '' && !usageTimings.includes(t)) : []
  return (
    <>
      <tr>
        <td>{lineNo}</td>
        <td>
          <DrugPicker
            value={line.drug}
            readOnly={readOnly}
            onPick={(d) =>
              onChange((l) => ({
                ...l,
                drug: { releaseId: d.releaseId, code: d.code, name: d.name, units: d.units },
                unit: d.units.find((u) => u.code === d.productUnit)?.code ?? d.units[0]?.code ?? '',
                per: 'once',
                amount: '',
                timed: {},
                availability: null,
                // 薬を選び直したら投与総量も入れ直す（単位は薬ごと）
                totalRequired: d.totalRequired,
                totalUnits: d.totalUnits,
                totalAmount: '',
                totalNote: undefined,
                totalUnit: d.totalUnits[0]?.code ?? '',
              }))
            }
          />
        </td>
        <td>
          {line.timedMode ? (
            <span>
              時点ごと（1回量・{unit !== undefined ? substanceLabels[unit.substance] : '—'}）
              {usageTimings.length === 0 && '　先に用法を選んでください（時点は用法で決まります）'}
              {usageTimings.map((t) => (
                <label key={t}>
                  {timingLabels[t]}
                  <input
                    aria-label={`${timingLabels[t]}の量`}
                    inputMode="decimal"
                    size={6}
                    value={line.timed[t] ?? ''}
                    readOnly={readOnly}
                    onChange={(e) => onChange((l) => ({ ...l, timed: { ...l.timed, [t]: e.target.value } }))}
                    onBlur={onBlur}
                  />
                </label>
              ))}
            </span>
          ) : (
            <span>
              <label>
                <span className="visually-hidden">量の基準</span>
                <select aria-label="量の基準" value={line.per} disabled={readOnly} onChange={(e) => onChange((l) => ({ ...l, per: e.target.value === 'daily' ? 'daily' : 'once' }))}>
                  <option value="once">1回量</option>
                  <option value="daily">1日量</option>
                </select>
              </label>
              <input aria-label="量" inputMode="decimal" size={8} value={line.amount} readOnly={readOnly} onChange={(e) => onChange((l) => ({ ...l, amount: e.target.value }))} onBlur={onBlur} />
            </span>
          )}
          <select aria-label="単位" value={line.unit} disabled={readOnly || line.drug === null} onChange={(e) => onChange((l) => ({ ...l, unit: e.target.value }))}>
            {(line.drug?.units ?? []).map((u) => (
              <option key={u.code} value={u.code}>
                {u.label}（{substanceLabels[u.substance]}）
              </option>
            ))}
          </select>
          {unit !== undefined && unit.decimals >= 0 && <span className="field-hint">{unit.decimals === 0 ? '整数で' : `小数は${unit.decimals}桁まで`}</span>}
          <label>
            <input type="checkbox" checked={line.timedMode} disabled={readOnly || line.drug === null} onChange={(e) => onChange((l) => ({ ...l, timedMode: e.target.checked }))} />
            時点ごとに量を変える
          </label>
          {(line.totalRequired || line.totalAmount !== '') && (
            <span className={styles.total}>
              <label>
                投与総量（製剤量）
                <input
                  aria-label="投与総量（製剤量）"
                  inputMode="decimal"
                  size={6}
                  value={line.totalAmount}
                  readOnly={readOnly}
                  onChange={(e) => onChange((l) => ({ ...l, totalAmount: e.target.value, totalNote: undefined }))}
                  onBlur={onBlur}
                />
              </label>
              <select aria-label="投与総量の単位" value={line.totalUnit} disabled={readOnly || line.totalUnits.length === 0} onChange={(e) => onChange((l) => ({ ...l, totalUnit: e.target.value }))}>
                {line.totalUnits.length === 0 && <option value="">（単位がありません）</option>}
                {line.totalUnits.map((u) => (
                  <option key={u.code} value={u.code}>
                    {u.label}
                  </option>
                ))}
              </select>
              {totalUnit !== undefined && totalUnit.decimals >= 0 && <span className="field-hint">{totalUnit.decimals === 0 ? '整数で' : `小数は${totalUnit.decimals}桁まで`}</span>}
              {line.totalNote !== undefined && (
                <span role="status" className="field-hint">
                  {line.totalNote}
                </span>
              )}
            </span>
          )}
        </td>
        <td>
          <select
            aria-label="用法"
            value={line.usage?.code ?? ''}
            disabled={readOnly}
            onChange={(e) => {
              const u = usages.find((x) => x.code === e.target.value)
              onChange((l) => ({ ...l, usage: u === undefined ? null : { releaseId: u.releaseId, code: u.code, name: u.name, timings: u.timings, durationKind: u.durationKind } }))
            }}
            onBlur={onBlur}
          >
            <option value="">（選ぶ）</option>
            {line.usage !== null && !usages.some((u) => u.code === line.usage?.code && u.releaseId === line.usage.releaseId) && <option value={line.usage.code}>{line.usage.name}</option>}
            {usages.map((u) => (
              <option key={u.code} value={u.code}>
                {u.name}
              </option>
            ))}
          </select>
        </td>
        <td>
          <input aria-label="日数" inputMode="numeric" size={4} value={line.days} readOnly={readOnly} onChange={(e) => onChange((l) => ({ ...l, days: e.target.value }))} onBlur={onBlur} />
          {line.usage?.durationKind === 'times' ? '回分' : '日分'}
        </td>
      </tr>
      <tr className="rx-line-sub">
        <td />
        <td colSpan={4}>
          <label>
            補足
            <input value={line.note} maxLength={200} readOnly={readOnly} onChange={(e) => onChange((l) => ({ ...l, note: e.target.value }))} onBlur={onBlur} />
          </label>

          {review === null
            ? line.drug !== null && '1日量：保存すると出ます'
            : review.daily.kind !== 'none' && review.daily.kind === 'value' && review.daily.entered
              ? `1回量 ${quantityText(review.once)}（保存した内容から）`
              : `1日量 ${quantityText(review.daily)}（保存した内容から）`}
          {review?.noteHasQuantity === true && <span className="field-hint">　補足に量が書かれています（確定の前に確かめます）</span>}
          {line.availability !== null && line.availability !== 'ok' && <strong className="rx-mark">　{availabilityLabels[line.availability]}</strong>}
          {dropped.map((t) => (
            <span key={t} className="field-hint">
              　{timingLabels[t]}の {line.timed[t]} は、選んだ用法にない時点のため送りません
            </span>
          ))}
          {[...doseErrors, ...errors.filter((e) => !doseErrors.includes(e))].map((e, i) => (
            <span key={i} className="field-error" role="alert">
              　{lineErrorText(e.code, e.allowedDecimals)}
            </span>
          ))}
          <button type="button" disabled={readOnly} onClick={onRemove}>
            行を消す
          </button>
        </td>
      </tr>
    </>
  )
}

/** 薬を探す入力つきの一覧（4.2節）。2文字以上で探す。日本語の変換の Enter では選ばない。 */
function DrugPicker({ value, readOnly, onPick }: { value: LineForm['drug']; readOnly: boolean; onPick: (d: Drug) => void }) {
  /** 打っている途中の文字（選んだら null に戻し、選んだ薬の名前を出す）。 */
  const [typed, setTyped] = useState<string | null>(null)
  const [options, setOptions] = useState<readonly Drug[] | null>(null)
  const [active, setActive] = useState(0)
  const seq = useRef(0)
  const listId = useId()
  const text = typed ?? value?.name ?? ''
  useEffect(() => {
    if (typed === null || typed.trim().length < 2) return
    const mine = ++seq.current
    const timer = window.setTimeout(() => {
      void searchDrugs(typed.trim())
        .then((r) => {
          if (mine !== seq.current) return
          setOptions(r.ok ? r.value : [])
          setActive(0)
        })
        .catch(() => {
          if (mine === seq.current) setOptions([])
        })
    }, 200)
    return () => window.clearTimeout(timer)
  }, [typed])
  const open = typed !== null
  const pick = (d: Drug) => {
    onPick(d)
    setTyped(null)
    setOptions(null)
  }
  return (
    <span className="drug-picker">
      <input
        role="combobox"
        aria-label="薬"
        aria-expanded={open && options !== null}
        aria-controls={listId}
        aria-autocomplete="list"
        value={text}
        readOnly={readOnly}
        onChange={(e) => setTyped(e.target.value)}
        onKeyDown={(e) => {
          if (options === null || options.length === 0) return
          if (e.key === 'ArrowDown') {
            e.preventDefault()
            setActive((a) => Math.min(a + 1, options.length - 1))
          } else if (e.key === 'ArrowUp') {
            e.preventDefault()
            setActive((a) => Math.max(a - 1, 0))
          } else if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
            e.preventDefault()
            pick(options[active])
          }
        }}
      />
      {open && options !== null && (
        <ul role="listbox" id={listId} className="drug-options">
          {options.length === 0 && <li>該当する薬はありません</li>}
          {options.map((d, i) => (
            <li key={`${d.releaseId}:${d.code}`} role="option" aria-selected={i === active} onMouseDown={(e) => e.preventDefault()} onClick={() => pick(d)}>
              {d.name}　{d.strength !== null && `${d.strength.amount}${d.strength.unit}／`}
              {d.units.find((u) => u.code === d.productUnit)?.label ?? d.productUnit}　{d.route === 'oral' ? '内服' : d.route === 'injection' ? '注射' : '外用'}　{d.code}
            </li>
          ))}
        </ul>
      )}
    </span>
  )
}

function ConfirmDialog({
  confirm,
  patient,
  allergyText,
  otherFinalized,
  otherDrafts,
  onAck,
  onCancel,
  onSend,
}: {
  confirm: Confirm
  patient: PatientDetail
  allergyText: string
  otherFinalized: number
  otherDrafts: number
  onAck: (lineNo: number, checked: boolean) => void
  onCancel: () => void
  onSend: () => void
}) {
  const d = confirm.draft
  const flagged = d.review.filter((r) => r.noteHasQuantity).map((r) => r.lineNo)
  const missing = flagged.filter((n) => !confirm.acks.includes(n))
  const sending = confirm.phase === 'sending'
  return (
    <Dialog title="処方を確定する" onCancel={sending ? undefined : onCancel}>
      <p>
        患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}（{patient.nameKana}）{formatBirth(patient.birthDate, patient.age)}　{sexLabels[patient.sex]}
      </p>
      <p>
        {d.dispensing === 'inside' ? '院内処方' : '院外処方'}
        {d.copiedFrom !== null && `　写し（元：${formatDate(d.copiedFrom.finalizedAt)} ${staffName(d.copiedFrom.finalizedBy)} 確定）`}
      </p>
      <p className="rx-confirm-allergy">{allergyText}</p>
      <p>確定すると、この処方は書き換えられません（訂正はまだ使えません）。受付の状態は変わりません。</p>
      <div className="confirm-content">
        <table>
          <thead>
            <tr>
              <th scope="col">行</th>
              <th scope="col">薬</th>
              <th scope="col">1回量</th>
              <th scope="col">1日量</th>
              <th scope="col">投与総量</th>
              <th scope="col">用法</th>
              <th scope="col">日数</th>
            </tr>
          </thead>
          <tbody>
            {d.lines.map((l) => {
              const r = d.review.find((x) => x.lineNo === l.lineNo)
              return (
                <ConfirmRow key={l.lineNo} line={l} review={r ?? null} acked={confirm.acks.includes(l.lineNo)} disabled={sending} onAck={(checked) => onAck(l.lineNo, checked)} />
              )
            })}
          </tbody>
        </table>
      </div>
      <p>
        この受付の他の処方（見比べるため）：確定 {otherFinalized} 件・あなたの下書き {Math.max(otherDrafts, 0)} 件
      </p>
      <p>確定できない理由：{missing.length === 0 ? 'なし' : missing.map((n) => `行${n}の補足の量を確かめていません`).join('／')}</p>
      {confirm.phase === 'unknown' && <Notice kind="warning">確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。</Notice>}
      {sending && <p role="status">確定しています…</p>}
      <div className="dialog-actions">
        <button type="button" disabled={sending} onClick={onCancel}>
          やめる
        </button>
        <span className="spacer" />
        {confirm.phase === 'unknown' ? (
          <button type="button" className="primary" onClick={onSend}>
            確定されたか確かめる
          </button>
        ) : (
          <button type="button" className="primary" disabled={sending || missing.length > 0} onClick={onSend}>
            確定する
          </button>
        )}
      </div>
    </Dialog>
  )
}

function ConfirmRow({ line, review, acked, disabled, onAck }: { line: RxLine; review: ReviewLine | null; acked: boolean; disabled: boolean; onAck: (checked: boolean) => void }) {
  const cell = (q: ReviewLine['once'] | undefined) =>
    q === undefined ? (
      '—'
    ) : (
      <>
        {q.kind !== 'none' && q.entered ? <strong>{quantityText(q)}</strong> : quantityText(q)}
        {q.kind !== 'none' && q.entered && <small>　入れた量</small>}
      </>
    )
  const ingredient = review?.ingredient
  return (
    <>
      <tr>
        <td>{line.lineNo}</td>
        <td>
          {line.drugName}（{line.drugCode}）
        </td>
        <td>{cell(review?.once)}</td>
        <td>{cell(review?.daily)}</td>
        {/* 投与総量は review の total のまま並べる。1日量×日数との比べ・計算はしない（prescription-slips.md 3.4・17.11） */}
        <td>
          {review?.total != null ? (
            totalText(review.total)
          ) : review?.totalRequired === true ? (
            <span className={styles.totalMissing}>未入力</span>
          ) : (
            '―'
          )}
        </td>
        <td>{line.usageName ?? '—'}</td>
        <td>{line.duration === null ? '—' : durationText(line.duration.kind, line.duration.value)}</td>
      </tr>
      {(ingredient !== undefined && ingredient.kind !== 'none') || line.note !== '' ? (
        <tr className="rx-line-sub">
          <td />
          <td colSpan={6}>
            {ingredient !== undefined && ingredient.kind !== 'none' && (
              <span>
                {ingredient.substance === 'ingredient' ? '成分量にすると' : '製剤量にすると'}{' '}
                {ingredient.kind === 'timed' ? timedText(ingredient.doses, ingredient.unitLabel) : `${perLabels[ingredient.per] === '1回量' ? '1回' : '1日'} ${ingredient.amount}${ingredient.unitLabel}`}
                （入れた{ingredient.kind === 'timed' ? '時点ごとの量' : perLabels[ingredient.per]}から）　一覧：{line.drugSource ?? ''} {line.drugVersion ?? ''}
              </span>
            )}
            {line.note !== '' && <span>　補足：「{line.note}」</span>}
            {review?.noteHasQuantity === true && (
              <label>
                　<input type="checkbox" checked={acked} disabled={disabled} onChange={(e) => onAck(e.target.checked)} />行{line.lineNo}の補足の量を確かめた（構造化した量と食い違っていない）
              </label>
            )}
          </td>
        </tr>
      ) : null}
    </>
  )
}
