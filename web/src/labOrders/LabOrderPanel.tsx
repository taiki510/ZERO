// 面L1：検査の面（docs/specs/lab-orders-ui.md 4〜7節）。診察画面（画面X）のタブの中に置き、画面X が開いた受付の encounterId と
// その受付の患者 patientId だけを要求に入れる（LU-1。例外は前の受付の指示の取消で、encounterId に照らした応答の orderEncounterId を入れる）。
// 読みの応答は、頼んだときの「回」と、応答の先頭の encounterId・patientId を開いた受付と照らし、合わなければ表示に使わず「読み込めませんでした」にする（LU-3）。
// 検査の推奨・既定の日・既定の外注か院内か・重なりの判定・印は持たない（ADR-0007、検査メモ 4.4）。出し分けは表示の補助で、許可の判断はサーバーが行う。
import { ReopenText } from '../records/ReopenText'
import { useCallback, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, DateField, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, formatDateOf, holdRepress, holdRepressKey, Mark, Notice, parseDateInput, SelectField, PickOptions, StateLabel, Table, TextArea, TextField, useShowPick } from '../ui'
import { formatServiceDate, formatTime } from '../reception/format'
import { dialogIsOpen, focusIsLost, notProceeded, useReveal, useWindowGate } from '../shell/leaving'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { finishedNotRevertableText } from '../reception/revertText'
import type { EncounterStatus } from '../reception/api'
import {
  cancelLabOrder,
  createLabOrder,
  discardLabOrder,
  fetchLabOrders,
  fetchLabSets,
  finalizeLabOrder,
  saveLabOrder,
  searchLabTests,
  type CancelledLab,
  type DueLab,
  type EncounterLabOrders,
  type FinalizedLab,
  type LabAvailability,
  type LabCancelCause,
  type LabContent,
  type LabDestination,
  type LabSaveBody,
  type LabSet,
  type LabTest,
  type LabTiming,
  type MyLabDraft,
} from './api'
import {
  availabilityLabels,
  cancelCauseLabels,
  cancelCauseText,
  contentLineOf,
  destinationLabels,
  groupBySpecimen,
  progressText,
  reissueTexts,
  shownAfterFinalizeText,
  sortDue,
  specimenText,
  staleDisplayText,
  timingLabels,
  timingText,
  whereShownText,
} from './format'
import { WindowPatient } from '../records/CorrectionParts'
import styles from './LabOrderPanel.module.css'
import actionStyles from '../records/draftActions.module.css'
import textStyles from '../records/panelText.module.css'

/** タブの名前と記録の確定の止め方に使う件数（2.1・4.8節）。 */
export type LabSummary =
  | { kind: 'loading' }
  | { kind: 'failed' }
  | { kind: 'ok'; drafts: number; others: number; otherAuthors: readonly string[]; finalized: number; due: number; finalizedByTiming: Readonly<Record<LabTiming, number>> }

type Props = {
  encounterId: string
  patient: PatientDetail
  encounterStatus: EncounterStatus
  /** 受付の診療日（YYYY-MM-DD）。指示の日になる（検査メモ 5.4）。 */
  serviceDate: string
  /** 画面X の見出しの受付の行（「本日 09:02 受付 内科 担当 …」）。確定・取消の確かめに出す（LU-5）。 */
  encounterLine: string
  /** この患者を開いたときに選んだ理由（一覧の読みにそのまま付ける）。 */
  accessReason?: string | null
  onSummary: (summary: LabSummary) => void
  onDirtyChange: (dirty: boolean) => void
  /** 保存できていない入力が面に残っているか（断られて、もう保存を送らない下書きの入力も数える。#1507）。 */
  onInputLeftChange?: (left: boolean) => void
  registerFlush: (flush: (() => Promise<boolean>) | null) => void
  /** 増えるたびに一覧を読み直す（記録の確定が下書きで止まったとき。4.8節）。 */
  reloadToken?: number
  /** 見出しの［状態を戻す］が押せる形で出ているか（処方の面と同じ。出ていないときに［状態を戻す］へ案内しない。PR #924 の臨床安全の S1）。 */
  revertable?: boolean
}

const autosaveDelayMs = 3000

type Row = { key: string; releaseId: string; code: string; name: string; specimen: string | null; availability: LabAvailability }
type SaveState = { kind: 'clean' } | { kind: 'saving' } | { kind: 'saved'; at: string } | { kind: 'failed'; message: string }
type CardBlock = 'mismatch' | 'not-author' | 'discarded' | 'conflict' | null

type Card = {
  labOrderId: string
  revision: number
  lastDraftedAt: string | null
  rows: Row[]
  timing: LabTiming | null
  scheduledOn: string
  destination: LabDestination | null
  savedKey: string
  save: SaveState
  block: CardBlock
  errors: { scheduledOn?: string; search?: string }
  /** セットから足した後の知らせ（4.3。閉じるか、確定・破棄するまで残す）。 */
  setNotice: string | null
}

type Confirm = { labOrderId: string; index: number; revision: number; draft: MyLabDraft; requestId: string; phase: 'confirm' | 'sending' | 'unknown'; showOthers: boolean }

type CancelTarget = {
  /** here：この受付の確定した指示。due：前の受付で出した、この受付に当たる指示（6.1）。 */
  kind: 'here' | 'due'
  order: FinalizedLab | DueLab
  /** 取消の要求に入れる受付（here は開いた受付、due は照らした応答の orderEncounterId。LU-1）。 */
  orderEncounterId: string
  orderedOn: string
  requestId: string
  cause: LabCancelCause | null
  reason: string
  phase: 'input' | 'sending' | 'unknown'
  error: string | null
}

/**
 * 終わったか分からないまま離れた取消・作成（5xx・応答なし。#1508）。一覧を読み直せたら、そこで見えた今の状態を書く。
 * unread：まだ読み直せていない。found：一覧で終わっていることが分かった。absent：一覧では終わっていない（遅れて終わることはある）。
 */
type Unsettled = { readonly key: string; readonly state: 'unread' | 'found' | 'absent'; readonly lines: readonly string[] } & (
  | { readonly kind: 'cancel'; readonly target: CancelTarget }
  | { readonly kind: 'create'; /** 作る前からあった下書き。 */ readonly known: readonly string[] }
)

const createKey = 'create'
const cannotTellCreate = '検査の指示を作れたか確かめられませんでした。'
/** 知らせで、どの指示のことかを言う名前（続けて取消したとき、前の知らせを今の答えと読ませない）。番号は取消すと繰り上がるので使わない。長い指示は先頭の2項目まで。 */
const orderName = (t: CancelTarget): string => {
  const items = [...t.order.items].sort((a, b) => a.itemNo - b.itemNo)
  const rest = items.length - 2
  return `${t.kind === 'due' ? `${formatServiceDate(t.orderedOn)}の受付で出した` : ''}検査の指示（${groupBySpecimen(items.slice(0, 2))}${rest > 0 ? ` ほか${rest}件` : ''}）`
}
const cannotTellCancel = (t: CancelTarget) => `${orderName(t)}を取消できたか確かめられませんでした。`

/** 読み直した一覧で、終わったか分からない取消・作成の今の状態を見る。一度終わっていると分かったものは変えない。 */
function settleBy(u: Unsettled, data: EncounterLabOrders): Unsettled {
  if (u.state === 'found') return u
  if (u.kind === 'create') {
    return data.myDrafts.some((d) => !u.known.includes(d.labOrderId))
      ? { ...u, state: 'found', lines: [`${cannotTellCreate}読み直したところ、新しい下書きができています。続きは、その下書きに書いてください。`] }
      : { ...u, state: 'absent', lines: [`${cannotTellCreate}読み直した一覧に、新しい下書きはありません。作るときは［もう一度作る］を押してください（二重には作りません）。`] }
  }
  const t = u.target
  const id = t.order.labOrderId
  if ((t.kind === 'due' ? data.due : data.finalized).some((x) => x.labOrderId === id)) {
    return { ...u, state: 'absent', lines: [`${cannotTellCancel(t)}読み直したところ、まだ取消されていません。取消すときは、もう一度［取消にする］を押してください。`] }
  }
  const after = [...(t.kind === 'due' || t.order.timing === 'same_day' ? [staleDisplayText] : []), ...(t.cause === 'mixup' ? reissueTexts : [])]
  const cancelled = data.cancelled.find((x) => x.labOrderId === id)
  if (cancelled !== undefined) return { ...u, state: 'found', lines: [`${orderName(t)}は取消されていました（${formatTime(cancelled.cancelledAt)}）。`, ...after] }
  // 前の受付の指示は、取消した記録がこの受付の一覧に出ない。一覧から消えたことだけを書き、取消されたと言い切らない
  return { ...u, state: 'found', lines: [`${cannotTellCancel(t)}読み直したところ、この指示は一覧に出なくなりました。`, ...after] }
}

type ListView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: EncounterLabOrders }
type SetsView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; sets: readonly LabSet[] }
/** 使っている検査の一覧の出典と版（4.1 の最後の行。ADR-0036 の決定2）。今の版の検査を1件読んで決める。読めた検査がなければ「読み込まれていない」。 */
type MasterView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'none' } | { phase: 'ok'; releaseId: string; text: string }

let keySeq = 0
const newKey = () => `t${++keySeq}`

function newRequestId(): string {
  return crypto.randomUUID()
}

function bodyOf(card: Pick<Card, 'rows' | 'timing' | 'scheduledOn' | 'destination'>): Omit<LabSaveBody, 'patientId' | 'encounterId' | 'expectedRevision'> {
  // 選んでいない項目は送らない（4.4。既定を置かない）。「日付を決める」で日付が空のうちは、検査の日を送らない（サーバーは日付のない date を受けない）。
  const day = parseDateInput(card.scheduledOn)
  const dateMissing = card.timing === 'date' && day === null
  return {
    ...(card.timing !== null && !dateMissing ? { timing: card.timing } : {}),
    ...(card.timing === 'date' && day !== null ? { scheduledOn: day } : {}),
    ...(card.destination !== null ? { destination: card.destination } : {}),
    items: card.rows.map((r, i) => ({ itemNo: i + 1, testReleaseId: r.releaseId, testCode: r.code })),
  }
}

/**
 * 日付の欄に、日付として読めない字がある（#777）。この間は保存を送らない：日付のない中身を送ると、前に保存した日付が消えたうえに「保存しました」と出る。
 * 空の欄は、今までどおり「日付を入れていない」として扱う。
 */
const unreadableDay = (card: Pick<Card, 'timing' | 'scheduledOn'>): boolean => card.timing === 'date' && card.scheduledOn.trim() !== '' && parseDateInput(card.scheduledOn) === null

/** 保存していない変更を見分ける鍵。読めない日付は送る中身に出ないので、打った字も数える。 */
const keyOf = (card: Pick<Card, 'rows' | 'timing' | 'scheduledOn' | 'destination'>) => JSON.stringify(unreadableDay(card) ? [bodyOf(card), card.scheduledOn] : bodyOf(card))

function cardFromDraft(d: MyLabDraft): Card {
  const rows = [...d.items].sort((a, b) => a.itemNo - b.itemNo).map((i) => ({ key: newKey(), releaseId: i.releaseId, code: i.code, name: i.name, specimen: i.specimen, availability: i.availability }))
  const base = { rows, timing: d.timing, scheduledOn: (d.scheduledOn ?? '').replaceAll('-', '/'), destination: d.destination }
  return {
    labOrderId: d.labOrderId,
    revision: d.revision,
    lastDraftedAt: d.lastDraftedAt,
    ...base,
    savedKey: keyOf(base),
    save: { kind: 'clean' },
    block: null,
    errors: {},
    setNotice: null,
  }
}

/** 確定できない理由（4.5。欄が空か・サーバーが付けた印があるかだけ。医学的な判定はしない）。 */
function blockingReasons(card: Pick<Card, 'rows' | 'timing' | 'scheduledOn' | 'destination'>): string[] {
  const reasons: string[] = []
  if (card.rows.length === 0) reasons.push('検査が1つもありません')
  if (card.timing === null) reasons.push('検査の日を選んでいません')
  else if (unreadableDay(card)) reasons.push('検査の日付は 2026/12/15 の形で入れてください')
  else if (card.timing === 'date' && card.scheduledOn.trim() === '') reasons.push('日付を入れていません')
  if (card.destination === null) reasons.push('外注か院内かを選んでいません')
  card.rows.forEach((r, i) => {
    if (r.availability === 'unavailable') reasons.push(`行 ${i + 1}：選び直しが要る（この検査は今の検査マスタで使えません）`)
    else if (r.availability === 'not-in-current-release') reasons.push(`行 ${i + 1}：選び直しが要る（検査の一覧の版が変わりました）`)
  })
  return reasons
}

/** 確定の確かめ直しでも、最初の確定がなかったと決まる答え（サーバーが、同じ requestId の確定がないことを見た後に返すもの。検査メモ 6.3）。 */
const firstNotDone: ReadonlySet<string> = new Set(['draft-discarded', 'draft-already-finalized', 'draft-revision-conflict', 'lab-order-incomplete', 'master-entry-unavailable'])

/** 取消の確かめ直しでも、最初の取消がなかったと決まる答え（サーバーが、同じ requestId の取消がないことを見た後に返すもの。検査メモ 6.4。#1508）。 */
const firstCancelNotDone: ReadonlySet<string> = new Set(['not-order-author', 'already-cancelled', 'lab-order-not-finalized', 'lab-order-version-conflict', 'lab-order-has-results'])

/** 別の画面で保存されていたときの知らせ。unsaved は、この画面に保存していない入力があるか（ないのに「まだ保存されていません」と書かない。#1464）。 */
const conflictText = (at: string | null, unsaved: boolean): string =>
  `この下書きは、別の画面で保存されています${at === null ? '' : `（${formatTime(at)}）`}。${unsaved ? 'この画面の入力は、まだ保存されていません。' : ''}［保存されている内容に切り替える］で読み直してください。`

const mismatchText = 'この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください。'

// 日付の書式は ui/format.ts に寄せる（#666。#724 の推奨4）。
const formatDate = (iso: string) => formatDateOf(iso)
const finalizedText = (author: { staffId: string; displayName: string | null }, at: string) => `${staffName(author)} 確定 ${formatDate(at)} ${formatTime(at)}`

const contentLine = (c: LabContent) => contentLineOf(c)

export function LabOrderPanel({ encounterId, patient, encounterStatus, serviceDate, encounterLine, accessReason = null, onSummary, onDirtyChange, onInputLeftChange, registerFlush, reloadToken = 0, revertable = false }: Props) {
  const statusLabels = useStatusLabels()
  const env = useContext(PatientsEnvContext)
  const [list, setList] = useState<ListView>({ phase: 'loading' })
  const [cards, setCards] = useState<Card[]>([])
  const [sets, setSets] = useState<SetsView>({ phase: 'loading' })
  const [master, setMaster] = useState<MasterView>({ phase: 'loading' })
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [discard, setDiscard] = useState<{ card: Card; index: number } | null>(null)
  const [cancel, setCancel] = useState<CancelTarget | null>(null)
  const [notice, setNotice] = useState<readonly string[] | null>(null)
  const [dueNotice, setDueNotice] = useState<readonly string[] | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  /** 確定へ進む操作を、窓を開かずに終えた下書き（HZ-191）。次に押すか、その下書きがなくなるまで知らせを出す。 */
  const [held, setHeld] = useState<string | null>(null)
  const heldRef = useRef<HTMLDivElement>(null)
  const rootRef = useRef<HTMLDivElement>(null)
  const openingRef = useRef(false)
  /** 確定へ進む準備（保存と読み直し）を待つ間。どの下書きも読むだけにする（UI-5-10 の(3)。#1460）。 */
  const [preparing, setPreparing] = useState(false)
  /** 確定できた指示。一覧を読み直してカードがなくなるまで、読むだけのままにする（書くと、読み直しで知らせなく消える）。 */
  const [settled, setSettled] = useState<readonly string[]>([])
  /** 確定できたか分からないまま窓を閉じた指示。読むだけのままにし、カードの中に確かめる操作を残す（UI-5-10 の(3)、lab-orders-ui.md 7節）。 */
  const [unsure, setUnsure] = useState<readonly Confirm[]>([])
  /** 確定を断られた（確定の準備で別の画面の保存に気づいたときを含む）回数。増えるたびに、答えの知らせまで面を送る（UI-6-9。#1460）。 */
  const [refused, setRefused] = useState<number | null>(null)
  /** 終わったか分からないまま離れた取消・作成（#1508）。読みの応答から同期で見るので ref を正とし、state は表示に使う。 */
  const unsettledRef = useRef<readonly Unsettled[]>([])
  const [unsettled, setUnsettled] = useState<readonly Unsettled[]>([])
  const changeUnsettled = useCallback((f: (now: readonly Unsettled[]) => readonly Unsettled[]) => {
    unsettledRef.current = f(unsettledRef.current)
    setUnsettled(unsettledRef.current)
  }, [])
  /** 終わったか分からない操作が増えた回数。増えるたびに、その知らせまで面を送る（UI-6-9）。 */
  const [unsettledCount, setUnsettledCount] = useState<number | null>(null)
  const unsettledAt = useRef<HTMLDivElement>(null)
  /** 取消の完了の知らせ（この受付の指示・前の受付の指示）。 */
  const doneRef = useRef<HTMLDivElement>(null)
  const dueDoneRef = useRef<HTMLDivElement>(null)
  /** 取消できた回数。増えるたびに、完了の知らせの先頭まで面を送る（看護師に伝える文を、低い画面で面の外に残さない。UI-6-9、HZ-508）。 */
  const [cancelledCount, setCancelledCount] = useState<number | null>(null)
  /** ［読み直す］を押した後、消えたボタンの代わりにフォーカスを置く（UI-7-6）。 */
  const refocus = useRef(false)
  const reloadButtonRef = useRef<HTMLButtonElement>(null)
  /** 面の上の、答えの知らせの置き場。 */
  const answerRef = useRef<HTMLDivElement>(null)
  const [panelBlock, setPanelBlock] = useState<string | null>(null)
  const [openCancelled, setOpenCancelled] = useState<readonly string[]>([])
  /** 破棄の確かめの既定のフォーカス（［やめる］。4.9）。 */
  const discardCancelRef = useRef<HTMLButtonElement>(null)
  const cardsRef = useRef(cards)
  useLayoutEffect(() => {
    cardsRef.current = cards
  })
  /** 読みの通し番号（LU-3：最後に頼んだ読みだけを当てる）。画面が閉じたら当てない。 */
  const listSeq = useRef(0)
  const setsSeq = useRef(0)
  const masterSeq = useRef(0)
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const savingChains = useRef(new Map<string, Promise<unknown>>())
  /** 作る操作の requestId。終わったか分からない間は残し、押し直しに同じものを使う（二重に作らない）。 */
  const createRequest = useRef<string | null>(null)
  /** LU-4：合わない受付と分かったら、自動の保存を止める（入力は残す）。 */
  const stopped = useRef(false)

  const failure = useCallback(
    (error: unknown, what: string): string => {
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return ''
      }
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return '検査の指示を書く権限がありません。'
      }
      if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
      return `${what}。時間をおいてもう一度試してください。`
    },
    [env],
  )

  /** 開いた受付・患者の応答か（LU-3）。 */
  const matches = useCallback((r: { encounterId: string; patientId: string }) => r.encounterId === encounterId && r.patientId === patient.patientId, [encounterId, patient.patientId])

  const loadList = useCallback(async (): Promise<EncounterLabOrders | null> => {
    const mine = ++listSeq.current
    try {
      const r = await fetchLabOrders(encounterId, accessReason)
      if (!alive.current || mine !== listSeq.current) return null
      if (!r.ok || !matches(r.value)) {
        setList({ phase: 'failed' })
        return null
      }
      changeUnsettled((now) => now.map((u) => settleBy(u, r.value)))
      // 作れていたと分かったら、次に作るものは別の下書き
      if (unsettledRef.current.some((u) => u.kind === 'create' && u.state === 'found')) createRequest.current = null
      setList({ phase: 'ok', data: r.value })
      return r.value
    } catch (error) {
      if (!alive.current || mine !== listSeq.current) return null
      setList({ phase: 'failed' })
      const text = failure(error, '検査の指示を読み込めませんでした')
      if (text !== '') setMessage(text)
      return null
    }
  }, [encounterId, accessReason, matches, failure, changeUnsettled])

  /** 一覧の自分の下書きをカードに当てる（入力中のカードは残し、なくなったカードは消す）。 */
  const takeDrafts = useCallback((data: EncounterLabOrders, replace: string[] = []) => {
    setCards((current) =>
      data.myDrafts.map((d) => {
        const existing = current.find((c) => c.labOrderId === d.labOrderId)
        return existing !== undefined && !replace.includes(d.labOrderId) ? existing : cardFromDraft(d)
      }),
    )
  }, [])

  const loadSets = useCallback(async () => {
    const mine = ++setsSeq.current
    try {
      const r = await fetchLabSets()
      if (!alive.current || mine !== setsSeq.current) return
      setSets(r.ok ? { phase: 'ok', sets: r.value } : { phase: 'failed' })
    } catch (error) {
      if (!alive.current || mine !== setsSeq.current) return
      setSets({ phase: 'failed' })
      failure(error, 'セットを読み込めませんでした')
    }
  }, [failure])

  /** 今の検査の一覧の出典と版を読む（申し送り(1)：今の版の検査を1件だけ読み、出典・版を取る。読めた検査がなければ「読み込まれていない」）。 */
  const loadMaster = useCallback(async (): Promise<MasterView> => {
    const mine = ++masterSeq.current
    try {
      const r = await searchLabTests('', 1)
      if (!alive.current || mine !== masterSeq.current) return { phase: 'loading' }
      const next: MasterView = !r.ok ? { phase: 'failed' } : r.value.length === 0 ? { phase: 'none' } : { phase: 'ok', releaseId: r.value[0].releaseId, text: `${r.value[0].source} 検査 ${r.value[0].version}` }
      setMaster(next)
      return next
    } catch {
      if (!alive.current || mine !== masterSeq.current) return { phase: 'loading' }
      setMaster({ phase: 'failed' })
      return { phase: 'failed' }
    }
  }, [])

  useEffect(() => {
    let stop = false
    void (async () => {
      void loadSets()
      void loadMaster()
      const data = await loadList()
      if (stop || data === null) return
      takeDrafts(data)
    })()
    return () => {
      stop = true
    }
  }, [loadList, takeDrafts, loadSets, loadMaster])

  // 記録の確定が下書きで止まったときの読み直し（4.8）。最初の値では読まない。
  const firstToken = useRef(reloadToken)
  useEffect(() => {
    if (reloadToken === firstToken.current) return
    void loadList().then((data) => {
      if (data !== null) takeDrafts(data)
    })
  }, [reloadToken, loadList, takeDrafts])

  // タブの名前の件数（2.1節）。自分の下書きは画面のカード、他の医師の下書き・確定・本日は一覧から。
  useEffect(() => {
    if (list.phase !== 'ok') {
      onSummary({ kind: list.phase })
      return
    }
    const byTiming: Record<LabTiming, number> = { same_day: 0, next_visit: 0, date: 0 }
    for (const f of list.data.finalized) if (f.timing !== null) byTiming[f.timing] += 1
    onSummary({
      kind: 'ok',
      drafts: cards.length + list.data.otherDrafts.length,
      others: list.data.otherDrafts.length,
      otherAuthors: list.data.otherDrafts.map((o) => staffName(o.author)),
      finalized: list.data.finalized.length,
      due: list.data.due.length,
      finalizedByTiming: byTiming,
    })
  }, [list, cards.length, onSummary])

  const dirty = cards.some((c) => c.block === null && keyOf(c) !== c.savedKey)
  useEffect(() => {
    onDirtyChange(dirty)
  }, [dirty, onDirtyChange])
  const inputLeft = cards.some((c) => keyOf(c) !== c.savedKey)
  useEffect(() => {
    onInputLeftChange?.(inputLeft)
  }, [inputLeft, onInputLeftChange])

  const updateCard = useCallback((id: string, f: (c: Card) => Card) => {
    setCards((cs) => cs.map((c) => (c.labOrderId === id ? f(c) : c)))
  }, [])

  const reloadAndTake = useCallback(
    async (replace: string[] = []) => {
      const data = await loadList()
      if (data !== null) takeDrafts(data, replace)
      return data
    },
    [loadList, takeDrafts],
  )

  const onProblem = useCallback(
    async (id: string | null, p: Problem, what: string) => {
      switch (p.type) {
        case 'lab-order-context-mismatch':
          // LU-4：カードを読むだけにし（入力は残す）、自動の保存を止める。送り直す操作は置かない。
          stopped.current = true
          setCards((cs) => cs.map((c) => ({ ...c, block: 'mismatch', save: c.labOrderId === id ? { kind: 'failed', message: '保存していません' } : c.save })))
          setPanelBlock(mismatchText)
          return
        case 'not-draft-author':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'not-author' }))
          setMessage('この下書きは別の利用者のものなので、保存・確定できません。')
          return
        case 'draft-discarded':
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'discarded' }))
          setMessage('この下書きは、別の画面で破棄されています。')
          return
        case 'draft-already-finalized':
          setMessage('この検査の指示は、既に確定されています（別の画面で確定した可能性があります）。')
          await reloadAndTake()
          return
        case 'draft-revision-conflict': {
          const card = cardsRef.current.find((c) => c.labOrderId === id)
          if (id !== null) updateCard(id, (c) => ({ ...c, block: 'conflict' }))
          setMessage(conflictText(typeof p.body.lastDraftedAt === 'string' ? p.body.lastDraftedAt : null, card !== undefined && keyOf(card) !== card.savedKey))
          return
        }
        case 'master-release-changed': {
          setMessage('検査の一覧が新しい版に変わりました。印の付いた行を消して選び直してください。')
          const m = await loadMaster()
          void loadSets()
          if (id !== null)
            updateCard(id, (c) => ({
              ...c,
              rows: c.rows.map((r) => (m.phase === 'ok' && r.releaseId === m.releaseId ? r : { ...r, availability: 'not-in-current-release' })),
              save: { kind: 'failed', message: '保存できませんでした' },
            }))
          return
        }
        case 'master-not-loaded':
          setPanelBlock('この医療機関には検査の一覧が読み込まれていません。管理者に頼んでください。')
          return
        case 'encounter-cancelled':
          setPanelBlock('この受付は取り消されています。受付一覧を読み直してください。')
          return
        case 'encounter-examination-finished':
          setMessage('記録が確定したため、この受付に検査の指示を足せません。')
          await reloadAndTake()
          return
        case 'request-id-reused':
          setMessage('同じ操作が別の内容で送られています。画面を読み直してください。')
          await reloadAndTake()
          return
        case 'scheduled-on-not-after-order-date':
          if (id !== null)
            updateCard(id, (c) => ({
              ...c,
              errors: { ...c.errors, scheduledOn: `指示の日（${serviceDate.replaceAll('-', '/')}）より後の日を入れてください。今日の検査は「当日」を選びます` },
              save: { kind: 'failed', message: '保存できませんでした（入力の誤り 1 件）' },
            }))
          return
        case 'duplicate-lab-test':
          if (id !== null)
            updateCard(id, (c) => ({ ...c, errors: { ...c.errors, search: '同じ検査が2回入っています。どちらかの行を消してください' }, save: { kind: 'failed', message: '保存できませんでした（入力の誤り 1 件）' } }))
          return
        case 'lab-test-unavailable': {
          // 応答の items は行の番号の並び（4.5）。保存の 400 の行は unavailable と扱う。
          const numbers = Array.isArray(p.body.items) ? p.body.items.filter((n): n is number => typeof n === 'number') : []
          if (id !== null)
            updateCard(id, (c) => ({
              ...c,
              rows: c.rows.map((r, i) => (numbers.includes(i + 1) ? { ...r, availability: 'unavailable' } : r)),
              save: { kind: 'failed', message: '保存できませんでした（選び直しが要る行があります）' },
            }))
          return
        }
        default:
          if (p.status === 400 && id !== null) {
            updateCard(id, (c) => ({ ...c, save: { kind: 'failed', message: '保存できませんでした（入力の誤り）' } }))
            return
          }
          setMessage(`${what}。時間をおいてもう一度試してください。`)
      }
    },
    [updateCard, reloadAndTake, loadMaster, loadSets, serviceDate],
  )

  /** カードを保存する（同じカードへの保存は1件ずつ）。保存できた（保存するものがない）ら最新のカード、だめなら null。 */
  const saveCard = useCallback(
    (id: string): Promise<Card | null> => {
      const previous = savingChains.current.get(id) ?? Promise.resolve()
      const run = previous.then(async (): Promise<Card | null> => {
        const card = cardsRef.current.find((c) => c.labOrderId === id)
        if (card === undefined || card.block !== null || stopped.current) return null
        if (unreadableDay(card)) return null // 送らず、保存していない入力のまま残す（離れるときの確かめにも数わる）
        const key = keyOf(card)
        if (key === card.savedKey) return card
        updateCard(id, (c) => ({ ...c, save: { kind: 'saving' } }))
        try {
          const r = await saveLabOrder(id, { patientId: patient.patientId, encounterId, expectedRevision: card.revision, ...bodyOf(card) })
          if (!alive.current) return null
          if (!r.ok) {
            await onProblem(id, r.problem, '保存できませんでした')
            return null
          }
          const apply = (c: Card): Card => ({
            ...c,
            // 保存の応答は送った行をすべて ok と返す（4.7：印は保存の応答で消す）。送った後に足した行はそのまま。
            rows: c.rows.map((row, i) => (i < card.rows.length && card.rows[i].key === row.key ? { ...row, availability: 'ok' } : row)),
            revision: r.value.revision,
            lastDraftedAt: r.value.lastDraftedAt,
            savedKey: key,
            errors: {},
            save: { kind: 'saved', at: r.value.lastDraftedAt },
          })
          const latest = cardsRef.current.find((c) => c.labOrderId === id)
          const result = latest === undefined ? null : apply(latest)
          if (result !== null) cardsRef.current = cardsRef.current.map((c) => (c.labOrderId === id ? result : c))
          setCards((cs) => cs.map((c) => (c.labOrderId === id ? apply(c) : c)))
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
      if (keyOf(c) === c.savedKey) continue
      if ((await saveCard(c.labOrderId)) === null) ok = false
    }
    return ok
  }, [saveCard])

  useEffect(() => {
    registerFlush(flushAll)
    return () => registerFlush(null)
  }, [registerFlush, flushAll])

  // 自動の保存：最後の入力から3秒（4.5節。処方と同じ）。確定・取消の確かめの間は止める。
  const dirtyKeys = cards.filter((c) => c.block === null && keyOf(c) !== c.savedKey).map((c) => `${c.labOrderId}:${keyOf(c)}`).join('|')
  useEffect(() => {
    if (dirtyKeys === '' || confirm !== null || stopped.current) return
    const timer = window.setTimeout(() => void flushAll(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [dirtyKeys, confirm, flushAll])

  const started = encounterStatus === 'in_examination'
  const finished = encounterStatus === 'examination_finished' || encounterStatus === 'awaiting_billing' || encounterStatus === 'settled'
  const canCreate = started && panelBlock === null && master.phase !== 'none'

  /** 終わったか分からない操作を知らせに残し、フォーカスを知らせへ移して（UI-6-9・UI-7-6）、一覧を読み直す（#1508）。 */
  const leaveUnsettled = async (u: { kind: 'cancel'; target: CancelTarget } | { kind: 'create'; known: readonly string[] }) => {
    const key = u.kind === 'create' ? createKey : u.target.order.labOrderId
    flushSync(() => {
      if (u.kind === 'cancel') setCancel(null)
      // 今の操作の知らせを先頭に置く（前の操作の知らせの下に隠れると、前の答えを今の答えと読む）
      changeUnsettled((now) => [{ ...u, key, state: 'unread', lines: [u.kind === 'create' ? cannotTellCreate : cannotTellCancel(u.target)] }, ...now.filter((x) => x.key !== key)])
      setUnsettledCount((n) => (n ?? 0) + 1)
    })
    // 作る操作を待つ間に欄を書き始めていたら、フォーカスを奪わない（UI-7-9）
    if (!dialogIsOpen() && (u.kind === 'cancel' || focusIsLost() || document.activeElement instanceof HTMLButtonElement)) unsettledAt.current?.focus({ preventScroll: true })
    await reloadAndTake()
  }
  /** 終わったと分かった知らせと、これからやり直す操作の知らせを片付ける。 */
  const clearUnsettled = (key: string | null) => changeUnsettled((now) => now.filter((u) => u.state !== 'found' && u.key !== key))

  const create = async () => {
    setMessage(null)
    setNotice(null)
    // 前の「取消しました」を残すと、面がそこへ送られ、この作成の「作れたか確かめられません」が隠れる（UI-4-7。#821）
    setDueNotice(null)
    /** 前に送った作成が、終わったか分からないままか（同じ requestId で送り直す）。 */
    const again = createRequest.current !== null && unsettledRef.current.some((u) => u.key === createKey)
    clearUnsettled(null)
    if (createRequest.current === null) createRequest.current = newRequestId()
    const known = cardsRef.current.map((c) => c.labOrderId)
    try {
      const r = await createLabOrder(encounterId, { requestId: createRequest.current, patientId: patient.patientId })
      if (!alive.current) return
      if (!r.ok) {
        // 5xx は、サーバーで終わっていないと言い切れない
        if (r.problem.status >= 500) {
          await leaveUnsettled({ kind: 'create', known })
          return
        }
        // 送り直しが断られても、前の作成がなかったとは決まらないので、requestId と知らせを残す
        if (!again || r.problem.type === 'request-id-reused') createRequest.current = null
        await onProblem(null, r.problem, again ? '検査の指示を作れたか確かめられませんでした' : '検査の指示を作れませんでした')
        return
      }
      createRequest.current = null
      clearUnsettled(createKey)
      const data = await loadList()
      if (data === null) return
      const created = data.myDrafts.find((d) => d.labOrderId === r.value.labOrderId)
      takeDrafts(data)
      if (created !== undefined && cardsRef.current.every((c) => c.labOrderId !== created.labOrderId)) {
        setCards((cs) => [...cs.filter((c) => c.labOrderId !== created.labOrderId), cardFromDraft(created)])
      }
      // 空の下書き。検査の検索の欄にフォーカス（2.2 の移り方）。id は欄と候補を囲む枠のもので、枠はフォーカスを受けない
      window.setTimeout(() => document.getElementById(`lab-search-${r.value.labOrderId}`)?.querySelector('input')?.focus(), 0)
    } catch (error) {
      if (!alive.current) return
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
        if (!again) createRequest.current = null
        const text = failure(error, '検査の指示を作れませんでした')
        if (text !== '') setMessage(text)
        return
      }
      // 応答がない・応答の形が違うときも、作れていることがある
      await leaveUnsettled({ kind: 'create', known })
    }
  }

  // ［読み直す］は、押すと読み込み中の表示に替わって消える。読み終えたら、知らせか面の先頭（また読めなければ［読み直す］）へ移す（UI-7-6）
  useLayoutEffect(() => {
    if (!refocus.current || list.phase === 'loading') return
    refocus.current = false
    if (!focusIsLost() || dialogIsOpen()) return
    const to = unsettledAt.current ?? answerRef.current ?? doneRef.current ?? dueDoneRef.current
    if (to !== null) to.focus({ preventScroll: true })
    else (document.getElementById('lab-due-title') ?? reloadButtonRef.current)?.focus()
  }, [list.phase])

  const windowGate = useWindowGate(rootRef)
  useReveal(heldRef, held)
  const openConfirm = async (id: string, index: number) => {
    if (openingRef.current) return // もう進んでいる（窓は1つだけ開く）
    openingRef.current = true
    setPreparing(true)
    try {
      await prepareConfirm(id, index, windowGate())
    } finally {
      openingRef.current = false
      if (alive.current) {
        flushSync(() => setPreparing(false))
        // 確定できない理由が見つかって、押したボタンが押せなくなった：その下書きの見出しへ（UI-7-6）
        if (focusIsLost() && !dialogIsOpen()) document.getElementById(`lab-card-title-${id}`)?.focus()
      }
    }
  }
  const prepareConfirm = async (id: string, index: number, mayOpen: () => boolean) => {
    setMessage(null)
    setNotice(null)
    clearUnsettled(null)
    setHeld(null)
    const before = cardsRef.current.find((c) => c.labOrderId === id)
    if (before === undefined) return
    // 保存していない変更があれば先に保存し、続けて一覧を読み直して、その下書きの revision と中身でダイアログを開く（5節。UI-5-2）。
    const saved = await saveCard(id)
    if (saved === null) return
    const data = await loadList()
    if (data === null) return
    const draft = data.myDrafts.find((d) => d.labOrderId === id)
    if (draft === undefined) {
      setMessage('この下書きが見つかりません。画面を読み直してください。')
      return
    }
    // 保存の後に別の画面で保存されていたら、版だけを取り込んで続けない（続けると、次の保存がその内容を知らせなく上書きする。処方と同じ。#1464）
    if (draft.revision !== saved.revision) {
      await closeRefused(id, () => {
        updateCard(id, (c) => ({ ...c, block: 'conflict', save: { kind: 'clean' } }))
        setMessage(conflictText(draft.lastDraftedAt, false)) // 待つ間は書けないので、保存していない入力はない
      })
      return
    }
    const fresh = cardFromDraft(draft)
    // 「日付を決める」で日付が空のまま（送っていない）なら、画面の選びを残して確定させない。
    if (!draft.complete || blockingReasons(fresh).length > 0) {
      updateCard(id, (c) => ({ ...c, rows: c.rows.map((r, i) => ({ ...r, availability: fresh.rows[i]?.availability ?? r.availability })) }))
      return
    }
    // 待つ間に離れようとした・ほかの窓が出た・別のタブへ移った：確定の窓を開かない（UI-5-11。#1322）
    if (!mayOpen()) {
      if (!alive.current) return
      flushSync(() => setHeld(id))
      if (focusIsLost() && !dialogIsOpen()) heldRef.current?.focus()
      return
    }
    flushSync(() => setConfirm({ labOrderId: id, index, revision: draft.revision, draft, requestId: newRequestId(), phase: 'confirm', showOthers: false }))
  }

  useReveal(answerRef, refused)
  // 一覧を読めなかった表示に替わったとき・読み直して戻ったときも、知らせまで送り直す
  useReveal(unsettledAt, unsettledCount === null ? null : `${unsettledCount}:${list.phase}`)
  const cancelledShown = cancelledCount === null ? null : `${cancelledCount}:${list.phase}`
  useReveal(doneRef, cancelledShown)
  useReveal(dueDoneRef, cancelledShown)
  /**
   * 確定を断られたとき・確定の準備で別の画面の保存に気づいたとき（窓はまだない）：窓を閉じて答えを出し、フォーカスを答えの知らせへ移す（UI-6-9・UI-7-6。読み直しを待たない）。
   * 移すのは、フォーカスが失われたか、窓を閉じて押したボタンに戻ったときだけ（UI-7-9）。答えを行や欄の近くに出したときは、そのボタンに残すか、カードの見出しへ。
   */
  const closeRefused = async (id: string, answer: () => Promise<void> | void) => {
    const rest = flushSync(() => {
      setConfirm(null)
      setRefused((n) => (n ?? 0) + 1)
      return answer()
    })
    if (!dialogIsOpen() && (focusIsLost() || document.activeElement?.id === `lab-finalize-${id}`)) {
      // 面を送るのは useReveal（ここで送ると、低い面で知らせの1行目が隠れる）
      if (answerRef.current !== null) answerRef.current.focus({ preventScroll: true })
      else if (focusIsLost()) document.getElementById(`lab-card-title-${id}`)?.focus()
    }
    await rest
  }

  const sendFinalize = async (c: Confirm) => {
    /** 結果が分からない後の確かめ直し。最初の確定がなかったと決まる答えのほかは、分からないままにする（また書けるようにしない）。 */
    const again = c.phase === 'unknown'
    const stillUnknown = () => setConfirm({ ...c, phase: 'unknown' })
    setUnsure((now) => now.filter((x) => x.labOrderId !== c.labOrderId))
    setConfirm({ ...c, phase: 'sending' })
    try {
      const r = await finalizeLabOrder(c.labOrderId, { requestId: c.requestId, patientId: patient.patientId, encounterId, expectedRevision: c.revision })
      if (!alive.current) return
      if (r.ok) {
        setSettled((now) => [...now, c.labOrderId])
        setConfirm(null)
        setMessage(null)
        setNotice([
          `検査の指示を確定しました（${formatTime(r.value.finalizedAt)}）。${shownAfterFinalizeText(c.draft.timing, serviceDate, c.draft.scheduledOn)}受付の状態は変わりません（記録を確定すると「診察終了」になります）。`,
        ])
        await reloadAndTake()
        // フォーカス：ほかに自分の下書きがあれば次の下書きのカードの見出し、なければ記録の面の S の欄（5節。#666 で［記録］のタブをなくし、記録の面を常に出すため）。
        window.setTimeout(() => {
          const next = cardsRef.current.find((x) => x.labOrderId !== c.labOrderId)
          const target = next === undefined ? document.getElementById('soap-subjective') : document.getElementById(`lab-card-title-${next.labOrderId}`)
          target?.focus()
        }, 0)
        return
      }
      // 5xx は、サーバーで終わっていないと言い切れない
      if (r.problem.status >= 500 || r.problem.type === 'commit-outcome-unknown') {
        stillUnknown()
        return
      }
      // 合わない受付（LU-4）は、確かめ直しでも送り直す操作を残さない（カードは読むだけになる）
      if (again && r.problem.type !== 'lab-order-context-mismatch' && !firstNotDone.has(r.problem.type)) {
        stillUnknown()
        if (r.problem.type === 'encounter-cancelled') await onProblem(null, r.problem, '確定できませんでした')
        return
      }
      await closeRefused(c.labOrderId, async () => {
        if (r.problem.type === 'master-entry-unavailable') {
          const items = Array.isArray(r.problem.body.items) ? r.problem.body.items : []
          const marks = new Map<number, LabAvailability>()
          for (const x of items) {
            if (typeof x === 'object' && x !== null && typeof (x as { itemNo?: unknown }).itemNo === 'number') {
              const reason = (x as { reason?: unknown }).reason
              marks.set((x as { itemNo: number }).itemNo, reason === 'not-in-current-release' ? 'not-in-current-release' : 'unavailable')
            }
          }
          updateCard(c.labOrderId, (card) => ({ ...card, rows: card.rows.map((row, i) => (marks.has(i + 1) ? { ...row, availability: marks.get(i + 1)! } : row)) }))
          setMessage('確定できない行があります。印の付いた行を消して選び直してください。')
          return
        }
        if (r.problem.type === 'lab-order-incomplete') {
          setMessage('検査・検査の日・外注か院内かが揃っていないため、確定できませんでした。「確定できない理由」を見てください。')
          await reloadAndTake([c.labOrderId])
          return
        }
        await onProblem(c.labOrderId, r.problem, '確定できませんでした')
      })
    } catch (error) {
      if (!alive.current) return
      const denied = error instanceof UnauthorizedError || error instanceof ForbiddenError
      const tell = () => {
        const text = failure(error, '確定できませんでした')
        if (text !== '') setMessage(text)
      }
      // 応答がない・応答の形が違うときも、確定できていることがある
      if (!denied || again) stillUnknown()
      if (!denied) return
      if (again) tell()
      else await closeRefused(c.labOrderId, tell)
    }
  }

  const closeConfirm = (c: Confirm) => {
    setConfirm(null)
    const unknown = c.phase === 'unknown'
    if (unknown) setUnsure((now) => [...now.filter((x) => x.labOrderId !== c.labOrderId), c])
    window.setTimeout(() => document.getElementById(`${unknown ? 'lab-unsure' : 'lab-finalize'}-${c.labOrderId}`)?.focus(), 0)
  }

  const doDiscard = async (card: Card, index: number) => {
    setDiscard(null)
    try {
      const r = await discardLabOrder(card.labOrderId, { patientId: patient.patientId, encounterId, expectedRevision: card.revision })
      if (!r.ok) {
        await onProblem(card.labOrderId, r.problem, '破棄できませんでした')
        return
      }
      setNotice([`検査の指示${index}の下書きを破棄しました（${formatTime(new Date().toISOString())}）。`])
      setCards((cs) => cs.filter((c) => c.labOrderId !== card.labOrderId))
      await reloadAndTake()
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

  /** この取消で古い表示の文を出すか（6節：今日の受付の「本日の検査あり」に出ている指示。前の受付の指示は必ず）。 */
  const isStale = (t: CancelTarget) => t.kind === 'due' || t.order.timing === 'same_day'

  /**
   * 取消を断られたとき：窓を閉じて答えを出し、答えの知らせまで面を送ってフォーカスを移す（UI-6-9・UI-7-6。読み直しを待たない）。
   * 知らせは面の先頭に出るので、送らないと、取消せなかったと思って、繰り上がった残りの指示を続けて取消しうる（#821、HZ-503）。
   */
  const closeRefusedCancel = async (t: CancelTarget, answer: () => Promise<void> | void) => {
    const rest = flushSync(() => {
      setCancel(null)
      setRefused((n) => (n ?? 0) + 1)
      return answer()
    })
    // 窓を閉じると、フォーカスは押した［取消にする］に戻る。面を送るのは useReveal
    if (!dialogIsOpen() && (focusIsLost() || document.activeElement?.getAttribute('data-cancel-order') === t.order.labOrderId)) answerRef.current?.focus({ preventScroll: true })
    await rest
  }

  /**
   * 取消の完了の知らせへフォーカスを移す（UI-7-6）。押した［取消にする］は行と一緒に消え、一覧を読み直せないときは残る（窓を閉じるとそこへ戻る）ので、どちらも移す（HZ-508。#821）。
   * 面を送るのは useReveal（ここで送ると、面より高い知らせの下の端に合い、看護師に伝える文が上に隠れる）
   */
  const focusDone = (t: CancelTarget) => {
    if (dialogIsOpen() || !(focusIsLost() || document.activeElement?.getAttribute('data-cancel-order') === t.order.labOrderId)) return
    ;(t.kind === 'due' ? dueDoneRef : doneRef).current?.focus({ preventScroll: true })
  }
  const cancelledRef = useRef<CancelTarget | null>(null)
  useEffect(() => {
    if (cancelledRef.current !== null) focusDone(cancelledRef.current)
    cancelledRef.current = null
  }, [cancelledCount])

  const sendCancel = async (t: CancelTarget) => {
    if (t.cause === null) return
    /** 結果が分からない後の確かめ直し。最初の取消がなかったと決まる答えのほかは、分からないままにする（理由を書き直した別の取消を送らせない。#1508）。 */
    const again = t.phase === 'unknown'
    const unknown = (error: string | null = null) => setCancel({ ...t, phase: 'unknown', error })
    // 前の操作の答えを、この取消の答えと並べない（UI-4-7）
    setMessage(null)
    setNotice(null)
    setDueNotice(null)
    clearUnsettled(null)
    setCancel({ ...t, phase: 'sending', error: null })
    try {
      const r = await cancelLabOrder(t.order.labOrderId, {
        requestId: t.requestId,
        patientId: patient.patientId,
        encounterId: t.orderEncounterId,
        expectedVersionId: t.order.versionId,
        cause: t.cause,
        reason: t.reason,
      })
      if (!alive.current) return
      if (r.ok) {
        setCancel(null)
        clearUnsettled(t.order.labOrderId)
        const lines = [
          t.kind === 'due'
            ? `${formatServiceDate(t.orderedOn)}の受付で出した検査の指示を取消しました（${formatTime(r.value.cancelledAt)}）。この受付の「本日の検査あり」には出なくなりました。`
            : `検査の指示を取消しました（${formatTime(r.value.cancelledAt)}）。`,
          ...(isStale(t) ? [staleDisplayText] : []),
          ...(t.cause === 'mixup' ? reissueTexts : []),
        ]
        if (t.kind === 'due') setDueNotice(lines)
        else setNotice(lines)
        cancelledRef.current = t
        setCancelledCount((n) => (n ?? 0) + 1)
        await reloadAndTake()
        // 読み直しに失敗した表示に替わって、知らせの置き場が作り直されたときも移す
        window.setTimeout(() => {
          if (alive.current) focusDone(t)
        }, 0)
        return
      }
      // 合わない受付（LU-4）は、確かめ直しでも送り直す操作を残さない
      if (again && r.problem.type === 'lab-order-context-mismatch') {
        await onProblem(null, r.problem, '取消できたか確かめられませんでした')
        await leaveUnsettled({ kind: 'cancel', target: t })
        return
      }
      // 5xx は、サーバーで終わっていないと言い切れない
      if (r.problem.status >= 500 || (again && !firstCancelNotDone.has(r.problem.type) && r.problem.type !== 'encounter-cancelled')) {
        unknown()
        return
      }
      if (r.problem.status === 400) {
        setCancel({ ...t, phase: 'input', error: '区分を選び、取消の理由を入れてください（500文字まで）。' })
        return
      }
      clearUnsettled(t.order.labOrderId)
      await closeRefusedCancel(t, async () => {
        switch (r.problem.type) {
          case 'not-order-author':
            setMessage('取消できるのは指示した医師だけです。')
            await reloadAndTake()
            return
          case 'already-cancelled':
            setMessage('この検査の指示は、既に取消されています。')
            await reloadAndTake()
            return
          case 'lab-order-version-conflict':
            setMessage('この検査の指示は、別の画面で変わっています。読み直しました。もう一度確かめてから取消してください。')
            await reloadAndTake()
            return
          case 'lab-order-not-finalized':
            setMessage('確定していない指示は取消せません。下書きの破棄を使ってください。')
            await reloadAndTake()
            return
          case 'encounter-cancelled':
            if (t.kind === 'due') {
              setMessage(`指示を出した受付（${t.orderedOn.replaceAll('-', '/')}）は取り消されているため、この画面から取消せません。管理者に知らせてください。`)
              return
            }
            await onProblem(null, r.problem, '取消できませんでした')
            return
          default:
            // request-id-reused では「取消しました」と出さない（検査メモ 6.4 の2）。
            await onProblem(null, r.problem, '取消できませんでした')
        }
      })
    } catch (error) {
      if (!alive.current) return
      // 応答がない・応答の形が違うときも、取消できていることがある
      if (!(error instanceof UnauthorizedError || error instanceof ForbiddenError)) {
        unknown()
        return
      }
      const text = failure(error, '取消できませんでした')
      if (again) {
        unknown(text === '' ? null : text)
        return
      }
      await closeRefusedCancel(t, () => {
        if (text !== '') setMessage(text)
      })
    }
  }

  /** 完了の知らせを閉じる。押した［閉じる］も消えるので、面の先頭の見出しへフォーカスを移す（UI-7-6）。 */
  const closeDone = (clear: () => void) => {
    flushSync(clear)
    if (focusIsLost()) (document.getElementById('lab-due-title') ?? reloadButtonRef.current)?.focus()
  }

  const closeCancel = (t: CancelTarget) => {
    if (t.phase === 'unknown') void leaveUnsettled({ kind: 'cancel', target: t })
    else setCancel(null)
  }

  const openCancelHere = (order: FinalizedLab) => setCancel({ kind: 'here', order, orderEncounterId: encounterId, orderedOn: serviceDate, requestId: newRequestId(), cause: null, reason: '', phase: 'input', error: null })
  const openCancelDue = (order: DueLab) => setCancel({ kind: 'due', order, orderEncounterId: order.orderEncounterId, orderedOn: order.orderedOn, requestId: newRequestId(), cause: null, reason: '', phase: 'input', error: null })

  const reloadButton = (
    <Button
      ref={reloadButtonRef}
      onClick={() => {
        refocus.current = true
        setList({ phase: 'loading' })
        void reloadAndTake()
      }}
    >
      読み直す
    </Button>
  )
  /** ［読み直す］は1つだけ出す：今の状態を見る知らせがあれば、その中に置く。 */
  const firstUnread = list.phase === 'failed' ? unsettled.find((u) => u.state === 'unread') : undefined

  /** 知らせが頼む操作のボタン。下へ離れた元のボタンを探させない（UI-6-2）。 */
  const nextStep = (u: Unsettled) => {
    if (u === firstUnread) return reloadButton
    if (u.state !== 'absent' || list.phase !== 'ok') return null
    if (u.kind === 'create')
      return (
        <Button disabled={!canCreate} onClick={() => void create()}>
          もう一度作る
        </Button>
      )
    const id = u.target.order.labOrderId
    const here = list.data.finalized.find((x) => x.labOrderId === id)
    const before = list.data.due.find((x) => x.labOrderId === id)
    const open = u.target.kind === 'due' ? before && (() => openCancelDue(before)) : here && (() => openCancelHere(here))
    return (
      open !== undefined && (
        <Button variant="heavy" disabled={panelBlock !== null} onClick={open}>
          取消にする
        </Button>
      )
    )
  }

  /** 終わったか分からない取消・作成の知らせ（#1508）。読み直しに失敗した表示に替わっても同じ置き場（同じ key）に残し、フォーカスを失わない。 */
  const unsettledNotes = unsettled.length > 0 && (
    <div key="unsettled" ref={unsettledAt} tabIndex={-1}>
      {unsettled.map((u) => (
        <Notice key={u.key} kind={u.state === 'found' ? 'info' : 'warning'}>
          {/* 低い面でもボタンまで見えるよう、見出しの文字と同じ行から書き始める */}
          {u.lines[0]}
          {u.state === 'unread' && (list.phase === 'failed' ? '［読み直す］を押してください。' : '今の状態を読み直しています…')} {nextStep(u)}
          {u.lines.slice(1).map((l) => (
            <p key={l}>{l}</p>
          ))}
        </Notice>
      ))}
    </div>
  )

  /** 取消・確定の完了の知らせ。一覧を読み直せなかった表示にも残す（看護師に口で伝える文が、読めない間に消えないように。HZ-508。#821）。 */
  const doneNoteOf = (key: string, ref: RefObject<HTMLDivElement | null>, lines: readonly string[] | null, clear: () => void) =>
    lines !== null && (
      <div key={key} ref={ref} tabIndex={-1}>
        <Notice kind="done">
          {/* 低い面でも看護師に伝える文まで見えるよう、見出しの文字と同じ行から書き始める */}
          {lines[0]}
          {lines.slice(1).map((l) => (
            <p key={l}>{l}</p>
          ))}
          <Button className={styles.small} onClick={() => closeDone(clear)}>
            閉じる
          </Button>
        </Notice>
      </div>
    )
  const doneNote = doneNoteOf('done', doneRef, notice, () => setNotice(null))
  const dueDoneNote = doneNoteOf('due-done', dueDoneRef, dueNotice, () => setDueNotice(null))

  if (list.phase === 'loading') return <p role="status">検査の指示を読み込んでいます…</p>
  if (list.phase === 'failed') {
    return (
      <div>
        {doneNote}
        {dueDoneNote}
        <Notice kind="error">検査の指示を読み込めませんでした。［読み直す］を押してください。</Notice>
        {unsettledNotes}
        {message !== null && (
          // 読み直しに失敗してこの表示に替わっても、答えの知らせに移したフォーカスを失わないように、下の面と同じ置き場（同じ key）にする
          <div key="answer" ref={answerRef} tabIndex={-1}>
            <Notice kind="error">{message}</Notice>
          </div>
        )}
        {firstUnread === undefined && reloadButton}
      </div>
    )
  }

  const data = list.data
  const due = sortDue(data.due)
  const masterText = master.phase === 'ok' ? master.text : master.phase === 'loading' ? '読み込んでいます…' : master.phase === 'none' ? '読み込まれていません（管理者に頼んでください）' : '読み込めませんでした'

  return (
    <div ref={rootRef}>
      {doneNote}
      {unsettledNotes}
      {(panelBlock !== null || message !== null) && (
        <div key="answer" ref={answerRef} tabIndex={-1}>
          {panelBlock !== null && <Notice kind="error"><ReopenText>{panelBlock}</ReopenText></Notice>}
          {message !== null && <Notice kind="error">{message}</Notice>}
        </div>
      )}

      <section aria-labelledby="lab-due-title">
        {/* 0件は1行だけ（4.1。#821）。［読み直す］の後のフォーカスの行き先なので、0件でも同じ ID を持たせる */}
        {due.length === 0 ? (
          <p id="lab-due-title" tabIndex={-1}>
            この受付に当たる、前の受付で出した検査の指示はありません
          </p>
        ) : (
          <h3 id="lab-due-title" tabIndex={-1}>
            この受付に当たる、前の受付で出した検査の指示（{due.length}件）
          </h3>
        )}
        {dueDoneNote}
        {due.length > 0 && (
          <ul className={styles.list}>
            {due.map((d) => (
              <li key={d.labOrderId} className={styles.card}>
                <div className={styles.head}>
                  <p>
                    指示の日 {formatServiceDate(d.orderedOn)}　{staffName(d.author)}　<StateLabel kind="confirmed" />　{contentLine(d)}　{progressText(d.progress)}
                  </p>
                  <CancelEntry order={d} disabled={panelBlock !== null} onOpen={() => openCancelDue(d)} />
                </div>
                <p className={styles.items}>{groupBySpecimen(d.items)}</p>
              </li>
            ))}
          </ul>
        )}
      </section>

      {finished && (
        <Notice kind="info">
          {revertable
            ? <>記録を確定した後の受付には検査の指示を足せません。足すときは、見出しの［状態を戻す］で受付を「{statusLabels.in_examination}」に戻してください。</>
            : finishedNotRevertableText('検査の指示')}
        </Notice>
      )}
      {!started && !finished && encounterStatus !== 'cancelled' && <p>まだ診察を始めていません（{statusLabels[encounterStatus]}）。記録の［診察を始める］を押すと、検査の指示を書けます。</p>}
      {data.otherDrafts.map((o) => (
        <Notice key={o.labOrderId} kind="info">
          この受付には、{staffName(o.author)} 医師の検査の指示の下書き（未確定）があります。中身は書いた医師だけが見られます。この下書きが確定か破棄されるまで、記録を確定できません。
        </Notice>
      ))}

      {cards.map((card, i) => {
        const pending = unsure.find((c) => c.labOrderId === card.labOrderId)
        return (
          <DraftCard
            key={card.labOrderId}
            index={i + 1}
            card={card}
            serviceDate={serviceDate}
            masterText={masterText}
            sets={sets}
            locked={card.block !== null || confirm !== null || pending !== undefined || !started}
            waiting={preparing || settled.includes(card.labOrderId)}
            heldRef={card.labOrderId === held ? heldRef : null}
            onChange={(f) => updateCard(card.labOrderId, f)}
            onSave={() => void saveCard(card.labOrderId)}
            onFinalize={() => void openConfirm(card.labOrderId, i + 1)}
            onDiscard={() => setDiscard({ card, index: i + 1 })}
            onReload={() => void reloadCard(card.labOrderId)}
            onReloadSets={() => {
              setSets({ phase: 'loading' })
              void loadSets()
            }}
            onCheck={pending === undefined || card.block !== null ? null : () => void sendFinalize(pending)}
          />
        )
      })}

      <section aria-labelledby="lab-finalized-title">
        <h3 id="lab-finalized-title">この受付の確定した検査の指示（{data.finalized.length}件）</h3>
        {data.finalized.length === 0 && cards.length === 0 && data.otherDrafts.length === 0 && <p>この受付の検査の指示はまだありません</p>}
        {data.finalized.map((f, i) => (
          <article key={f.versionId} className={styles.card} aria-label={`確定した検査の指示${i + 1}`}>
            <div className={styles.head}>
              <h4>
                検査の指示{i + 1}　<StateLabel kind="confirmed" /> <span className={styles.meta}>（確定：{staffName(f.author)} {formatDate(f.finalizedAt)} {formatTime(f.finalizedAt)}）</span>
              </h4>
              <CancelEntry order={f} disabled={panelBlock !== null} onOpen={() => openCancelHere(f)} />
            </div>
            <p>
              {contentLine(f)}　{progressText(f.progress)}
            </p>
            <p className={styles.items}>{groupBySpecimen(f.items)}</p>
          </article>
        ))}
      </section>

      {data.cancelled.length > 0 && (
        <section aria-labelledby="lab-cancelled-title">
          <h3 id="lab-cancelled-title">この受付で取消した検査の指示（{data.cancelled.length}件）</h3>
          {data.cancelled.map((c) => (
            <CancelledCard
              key={c.versionId}
              order={c}
              open={openCancelled.includes(c.labOrderId)}
              onToggle={() => setOpenCancelled((o) => (o.includes(c.labOrderId) ? o.filter((x) => x !== c.labOrderId) : [...o, c.labOrderId]))}
            />
          ))}
        </section>
      )}

      {!finished && encounterStatus !== 'cancelled' && (
        <p>
          <Button disabled={!canCreate} onClick={() => void create()}>
            新しい検査の指示を書く
          </Button>
          {master.phase === 'none' && <span className={textStyles.hint}>この医療機関には検査の一覧が読み込まれていません。管理者に頼んでください</span>}
        </p>
      )}

      <p className={textStyles.hint}>検査の一覧：{masterText}</p>

      {confirm !== null && (
        <ConfirmDialog
          confirm={confirm}
          patient={patient}
          encounterLine={encounterLine}
          serviceDate={serviceDate}
          finalized={data.finalized}
          otherDrafts={cards.length - 1}
          due={due}
          onToggleOthers={() => setConfirm({ ...confirm, showOthers: !confirm.showOthers })}
          onCancel={() => closeConfirm(confirm)}
          onSend={() => void sendFinalize(confirm)}
        />
      )}
      {discard !== null && (
        <Dialog title="検査の指示の下書きを破棄する" onCancel={() => setDiscard(null)} initialFocus={discardCancelRef}>
          <p>
            検査の指示{discard.index}（{discard.card.rows.length}項目）の下書きを破棄します。破棄した下書きは戻せません（破棄したことは記録に残ります）。
          </p>
          <DialogActions
            cancel={
              <Button ref={discardCancelRef} onClick={() => setDiscard(null)}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" onClick={() => void doDiscard(discard.card, discard.index)}>
                破棄する
              </Button>
            }
          />
        </Dialog>
      )}
      {cancel !== null && (
        <CancelDialog
          target={cancel}
          patient={patient}
          encounterLine={encounterLine}
          stale={isStale(cancel)}
          onChange={(f) => setCancel((c) => (c === null ? c : f(c)))}
          onCancel={() => closeCancel(cancel)}
          onSend={() => void sendCancel(cancel)}
        />
      )}
    </div>
  )
}

/** 確定した指示の［取消にする］（カードの右の端。UI-2-6）。取消できるのは指示した医師だけで、ほかの医師にはその理由を出す。 */
function CancelEntry({ order, disabled, onOpen }: { order: FinalizedLab | DueLab; disabled: boolean; onOpen: () => void }) {
  return order.authoredByMe ? (
    <Button variant="heavy" className={`${styles.small} ${styles.end}`} data-cancel-order={order.labOrderId} disabled={disabled} onClick={onOpen}>
      取消にする
    </Button>
  ) : (
    <span className={`${textStyles.hint} ${styles.end}`}>取消できるのは指示した医師（{staffName(order.author)}）だけです</span>
  )
}

function CancelledCard({ order, open, onToggle }: { order: CancelledLab; open: boolean; onToggle: () => void }) {
  return (
    <article className={`${styles.card} ${styles.voided}`}>
      <p>
        <StateLabel kind="voided" /> 取消した検査の指示です。有効な指示ではありません（取消：{staffName(order.cancelledBy)} {formatDate(order.cancelledAt)} {formatTime(order.cancelledAt)}　区分：{cancelCauseText(order.cause)}　理由：{order.reason}）
      </p>
      <p>
        <Button className={styles.small} aria-expanded={open} onClick={onToggle}>
          中身を見る
        </Button>
      </p>
      {open && (
        <div>
          <p>
            {contentLine(order)}　{finalizedText(order.author, order.finalizedAt)}
          </p>
          <p className={styles.items}>{groupBySpecimen(order.items)}</p>
        </div>
      )}
    </article>
  )
}

function DraftCard({
  index,
  card,
  serviceDate,
  masterText,
  sets,
  locked,
  waiting,
  heldRef,
  onChange,
  onSave,
  onFinalize,
  onDiscard,
  onReload,
  onReloadSets,
  onCheck,
}: {
  index: number
  card: Card
  serviceDate: string
  masterText: string
  sets: SetsView
  /** 読むだけにする（確定の窓が開いている、確定できたか分からない、診察中でない、など）。 */
  locked: boolean
  /** 応答を待つ間だけ読むだけにする（確定へ進む準備、確定の後の読み直し）。押したボタンのフォーカスは残す（UI-7-9 の(1)）。 */
  waiting: boolean
  /** この下書きの確定の窓を開かずに終わったときの、知らせの置き場（終わっていなければ null）。 */
  heldRef: RefObject<HTMLDivElement | null> | null
  onChange: (f: (c: Card) => Card) => void
  onSave: () => void
  onFinalize: () => void
  onDiscard: () => void
  onReload: () => void
  onReloadSets: () => void
  /** 確定できたか分からないまま窓を閉じた指示の、［確定されたか確かめる］（ほかの指示では null）。 */
  onCheck: (() => void) | null
}) {
  const readOnly = locked || waiting
  const checkRef = useRef<HTMLDivElement>(null)
  // 窓を閉じた後、知らせの文と［確定されたか確かめる］を一緒に見せる（UI-6-2）
  useReveal(checkRef, onCheck === null ? null : card.labOrderId)
  const dirty = keyOf(card) !== card.savedKey
  const reasons = blockingReasons(card)
  const [pickNote, setPickNote] = useState<string | null>(null)
  const [setId, setSetId] = useState('')
  /** 読めない日付のまま保存を頼んだ回数（欄の下に誤りを出して、欄へ移る）。 */
  const [dayTries, setDayTries] = useState(0)
  const radioName = useId()
  const searchId = `lab-search-${card.labOrderId}`
  const where = whereShownText(card.timing, serviceDate, parseDateInput(card.scheduledOn))

  const addTest = (t: LabTest) => {
    const existing = card.rows.findIndex((r) => r.code === t.code)
    if (existing >= 0) {
      setPickNote(`${t.name} は既に入っています（行${existing + 1}）`)
      return
    }
    setPickNote(null)
    onChange((c) => ({ ...c, rows: [...c.rows, { key: newKey(), releaseId: t.releaseId, code: t.code, name: t.name, specimen: t.specimen, availability: 'ok' }], errors: { ...c.errors, search: undefined } }))
  }

  const removeRow = (r: Row, press: React.MouseEvent) => {
    // 次の行がこの行の場所へ上がってくる。続けての押し（マウスは同じ所、キーボードはフォーカスの移った先）で、その行まで消さない（HZ-104。#821）
    if (press.detail === 0) holdRepressKey()
    else holdRepress(press)
    const next = card.rows[card.rows.indexOf(r) + 1]
    onChange((c) => ({ ...c, rows: c.rows.filter((x) => x.key !== r.key) }))
    // 消した後のフォーカスは次の行の［行を消す］、最後の行なら検索の欄（4.2）。
    window.setTimeout(() => {
      const target = next === undefined ? (document.getElementById(searchId)?.querySelector('input') ?? null) : document.querySelector<HTMLElement>(`[data-row-remove="${next.key}"]`)
      target?.focus()
    }, 0)
  }

  const addSet = () => {
    if (sets.phase !== 'ok') return
    const set = sets.sets.find((s) => s.setId === setId)
    if (set === undefined) return
    const present = new Set(card.rows.map((r) => r.code))
    const added: Row[] = []
    const unavailable: string[] = []
    const notInRelease: string[] = []
    const duplicate: string[] = []
    for (const i of set.items) {
      if (i.availability === 'unavailable') unavailable.push(i.name ?? `符号 ${i.code}`)
      else if (i.availability === 'not-in-release' || i.releaseId === null || i.name === null) notInRelease.push(`符号 ${i.code}`)
      else if (present.has(i.code)) duplicate.push(i.name)
      else {
        present.add(i.code)
        added.push({ key: newKey(), releaseId: i.releaseId, code: i.code, name: i.name, specimen: i.specimen, availability: 'ok' })
      }
    }
    // 足さなかった検査を黙って抜かない（4.3。検査メモ 14節の2つ目）。
    const lines = [`セット「${set.name}」から ${added.length}件を足しました。`]
    if (unavailable.length > 0) lines.push(`今の検査マスタで使えないため足していません：${unavailable.join('、')}`)
    if (notInRelease.length > 0) lines.push(`今の検査マスタにないため足していません：${notInRelease.join('、')}`)
    if (duplicate.length > 0) lines.push(`既に入っているため足していません：${duplicate.join('、')}`)
    onChange((c) => ({ ...c, rows: [...c.rows, ...added], setNotice: lines.join(' ') }))
  }

  return (
    <article className={`${styles.card} ${styles.draft}`} aria-labelledby={`lab-card-title-${card.labOrderId}`}>
      <h4 id={`lab-card-title-${card.labOrderId}`} tabIndex={-1}>
        検査の指示{index}　<StateLabel kind="draft" />
        {card.lastDraftedAt !== null && <span className={styles.meta}>{` （最後に保存 ${formatTime(card.lastDraftedAt)}）`}</span>}
      </h4>
      {card.block === 'mismatch' && <p>この検査の指示は読むだけにしました（保存していません）。</p>}
      {card.block === 'conflict' && (
        <p>
          <Button className={styles.small} onClick={onReload}>
            保存されている内容に切り替える
          </Button>
        </p>
      )}
      <div className={styles.add}>
        <LabTestPicker id={searchId} readOnly={readOnly} masterText={masterText} onPick={addTest} />
        <span className={styles.setArea}>
          {sets.phase === 'loading' && <span>セットを読み込んでいます…</span>}
          {sets.phase === 'failed' && (
            <span>
              セットを読み込めませんでした{' '}
              <Button className={styles.small} onClick={onReloadSets}>
                読み直す
              </Button>
            </span>
          )}
          {sets.phase === 'ok' && sets.sets.length === 0 && <span>セットはまだ作られていません（管理者が設定します）</span>}
          {sets.phase === 'ok' && sets.sets.length > 0 && (
            <span className={styles.sets}>
              <SelectField label="セットから足す" labelBeside className={styles.setSelect} value={setId} disabled={readOnly} onChange={(e) => setSetId(e.target.value)}>
                <option value="">セットを選ぶ</option>
                {sets.sets.map((s) => {
                  const bad = s.items.filter((i) => i.availability !== 'ok').length
                  return (
                    <option key={s.setId} value={s.setId}>
                      {s.name}（{s.items.length}項目{bad > 0 ? `。うち今は使えない ${bad}` : ''}）
                    </option>
                  )
                })}
              </SelectField>
              <Button className={styles.small} disabled={readOnly || setId === ''} onClick={addSet}>
                セットを足す
              </Button>
            </span>
          )}
        </span>
      </div>
      {pickNote !== null && <p className={textStyles.hint} role="status">{pickNote}</p>}
      {card.errors.search !== undefined && (
        <p className={textStyles.error} role="alert">
          {card.errors.search}
        </p>
      )}
      <div className={styles.rows}>
        <Table
          caption={`検査の指示${index}の検査`}
          captionHidden
          columns={[
            { key: 'number', header: '行', cell: (r) => card.rows.indexOf(r) + 1 },
            {
              key: 'test',
              header: '検査',
              cell: (r) => (
                <>
                  {r.name}
                  {r.availability !== 'ok' && (
                    <>
                      {' '}
                      <Mark kind="caution">{availabilityLabels[r.availability]}</Mark>
                    </>
                  )}
                </>
              ),
            },
            { key: 'specimen', header: '検体', noWrap: true, cell: (r) => specimenText(r.specimen) },
            { key: 'code', header: '符号', noWrap: true, cell: (r) => r.code },
            {
              key: 'operation',
              header: '操作',
              cell: (r) => (
                <Button variant="quiet" data-row-remove={r.key} disabled={readOnly} onClick={(e) => removeRow(r, e)}>
                  行を消す
                </Button>
              ),
            },
          ]}
          rows={card.rows}
          rowKey={(r) => r.key}
          rowLabel={(r) => `行 ${card.rows.indexOf(r) + 1}　${r.name}`}
          emptyText="検査はまだ入っていません"
        />
      </div>
      {card.setNotice !== null && (
        <Notice kind="warning">
          {card.setNotice}{' '}
          <Button className={styles.small} onClick={() => onChange((c) => ({ ...c, setNotice: null }))}>
            閉じる
          </Button>
        </Notice>
      )}
      <fieldset className={styles.radio} role="radiogroup" aria-labelledby={`${radioName}-timing`}>
        <legend id={`${radioName}-timing`}>検査の日（必須）*</legend>
        {(['same_day', 'next_visit', 'date'] as const).map((t) => (
          <label key={t}>
            <input
              type="radio"
              name={`${radioName}-timing`}
              value={t}
              checked={card.timing === t}
              disabled={readOnly}
              onChange={() => {
                onChange((c) => ({ ...c, timing: t, errors: { ...c.errors, scheduledOn: undefined } }))
                if (t === 'date') window.setTimeout(() => document.getElementById(`${radioName}-date`)?.querySelector('input')?.focus(), 0)
              }}
            />
            {timingLabels[t]}
          </label>
        ))}
        {card.timing === 'date' && (
          // 欄を離れたときと Enter で保存する（読めない日付は送らず、欄の下に直し方を出す）
          <div
            id={`${radioName}-date`}
            className={styles.date}
            onBlur={(e) => {
              if (!e.currentTarget.contains(e.relatedTarget)) onSave()
            }}
            onKeyDown={(e) => {
              if (e.key !== 'Enter') return
              e.preventDefault()
              if (unreadableDay(card)) setDayTries((n) => n + 1)
              else onSave()
            }}
          >
            <DateField
              label="検査の日付"
              required
              submitted={dayTries}
              value={card.scheduledOn}
              readOnly={readOnly}
              onChange={(scheduledOn) => onChange((c) => ({ ...c, scheduledOn, errors: { ...c.errors, scheduledOn: undefined } }))}
            />
            {parseDateInput(card.scheduledOn) !== null && <span className={styles.weekday}>{formatServiceDate(parseDateInput(card.scheduledOn) ?? '').slice(10)}</span>}
          </div>
        )}
        {card.timing === 'date' && <p className={textStyles.hint}>指示の日（{serviceDate.replaceAll('-', '/')}）より後の日を入れてください（今日は「当日」を選びます）</p>}
        {card.errors.scheduledOn !== undefined && (
          <p className={textStyles.error} role="alert">
            {card.errors.scheduledOn}
          </p>
        )}
        {where !== null && <p className={textStyles.hint}>{where}</p>}
      </fieldset>
      <fieldset className={styles.radio} role="radiogroup" aria-labelledby={`${radioName}-dest`}>
        <legend id={`${radioName}-dest`}>外注・院内（必須）*</legend>
        {(['outside', 'inside'] as const).map((d) => (
          <label key={d}>
            <input type="radio" name={`${radioName}-dest`} value={d} checked={card.destination === d} disabled={readOnly} onChange={() => onChange((c) => ({ ...c, destination: d }))} />
            {destinationLabels[d]}
          </label>
        ))}
      </fieldset>
      <p>確定できない理由：{reasons.length === 0 ? 'なし' : reasons.join('／')}</p>
      {heldRef !== null && (
        <div ref={heldRef} tabIndex={-1}>
          <Notice kind="warning">{notProceeded('内容を確かめて確定する')}</Notice>
        </div>
      )}
      {onCheck !== null && (
        <div ref={checkRef}>
          <Notice kind="warning">
            <p>この検査の指示を確定できたかどうか、まだ確かめていません。確かめるまで書けません。</p>
            <Button id={`lab-unsure-${card.labOrderId}`} disabled={waiting} onClick={onCheck}>
              確定されたか確かめる
            </Button>
          </Notice>
        </div>
      )}
      <div className={actionStyles.actions}>
        <Button className={actionStyles.button} disabled={readOnly || !dirty} onClick={() => (unreadableDay(card) ? setDayTries((n) => n + 1) : onSave())}>
          下書きを保存する
        </Button>
        <span role="status" className={`save-state ${actionStyles.state}${card.save.kind === 'failed' ? ` ${actionStyles.long}` : ''}`}>
          {card.save.kind === 'saving' && '保存しています…'}
          {card.save.kind !== 'saving' && card.save.kind !== 'failed' && dirty && '保存していない変更があります'}
          {card.save.kind === 'saved' && !dirty && `保存しました（${formatTime(card.save.at)}）`}
          {card.save.kind === 'failed' && card.save.message}
        </span>
        <span className={actionStyles.ends}>
          <Button className={actionStyles.button} disabled={readOnly} onClick={onDiscard}>
            下書きを破棄する
          </Button>
          <Button
            variant="heavy"
            id={`lab-finalize-${card.labOrderId}`}
            className={actionStyles.button}
            disabled={locked || reasons.length > 0}
            aria-disabled={waiting || undefined}
            onClick={waiting ? undefined : onFinalize}
          >
            内容を確かめて確定する
          </Button>
        </span>
      </div>
    </article>
  )
}

/**
 * 検査を探す入力つきの一覧（4.2）。1文字から探す。日本語の変換の Enter では選ばない。選んだら欄を空にし、フォーカスを残す。
 * 候補（options）は、いつも今の文字で探したもの。文字を変えたら、その場で前の候補を消す（#1484。前の文字の候補を Enter や押しで入れない）。
 */
function LabTestPicker({ id, readOnly, masterText, onPick }: { id: string; readOnly: boolean; masterText: string; onPick: (t: LabTest) => void }) {
  const [typed, setTyped] = useState('')
  const [options, setOptions] = useState<readonly LabTest[] | null>(null)
  const [failed, setFailed] = useState(false)
  const [active, setActive] = useState(0)
  /** 前の候補を消して次を待つ間、一覧の場所を同じ高さで残す（下の操作の位置を動かさない）。待っていなければ null。 */
  const [heldHeight, setHeldHeight] = useState<number | null>(null)
  const list = useRef<HTMLUListElement>(null)
  const inputRef = useRef<HTMLInputElement>(null)
  const seq = useRef(0)
  const listId = useId()
  const q = typed.trim()
  useShowPick(inputRef, options, active, false)
  const change = (value: string) => {
    setTyped(value)
    // 前後の空白だけの違いは、同じ文字とみなす
    if (value.trim() === q) return
    seq.current += 1
    setOptions(null)
    setHeldHeight(value.trim() === '' ? null : (list.current?.offsetHeight ?? null))
  }
  useEffect(() => {
    if (q === '') return
    const mine = ++seq.current
    const timer = window.setTimeout(() => {
      void searchLabTests(q)
        .then((r) => {
          // 遅れた応答は捨てる（LU-3）。
          if (mine !== seq.current) return
          setFailed(!r.ok)
          setOptions(r.ok ? r.value : [])
          setActive(0)
          setHeldHeight(null)
        })
        .catch(() => {
          if (mine !== seq.current) return
          setFailed(true)
          setOptions([])
          setHeldHeight(null)
        })
    }, 200)
    return () => window.clearTimeout(timer)
  }, [q])
  const pick = (t: LabTest) => {
    // 候補を出したまま読むだけになった（確定へ進む準備を待つ間など）。候補は消さず（下の操作の位置を動かさない）、選べなくする（#1460）
    if (readOnly) return
    onPick(t)
    seq.current += 1
    setTyped('')
    setOptions(null)
  }
  return (
    <div id={id} className={styles.picker}>
      <TextField
        label="検査を足す"
        labelBeside
        className={styles.searchField}
        ref={inputRef}
        role="combobox"
        aria-expanded={options !== null}
        aria-controls={listId}
        aria-autocomplete="list"
        placeholder="かな・名前・符号で探す"
        value={typed}
        readOnly={readOnly}
        onChange={(e) => change(e.target.value)}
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
            pick(options[Math.min(active, options.length - 1)])
          } else if (e.key === 'Escape') {
            setOptions(null)
          }
        }}
      />
      {(options !== null || heldHeight !== null) && (
        <PickOptions ref={list} id={listId} full style={options !== null || heldHeight === null ? undefined : { minHeight: heldHeight }}>
          {options === null && <li>探しています…</li>}
          {options?.length === 0 && <li>{failed ? '検査を探せませんでした。もう一度打ち直してください' : `該当する検査はありません（今の一覧：${masterText}）`}</li>}
          {options?.map((t, i) => (
            <li key={`${t.releaseId}:${t.code}`} role="option" aria-selected={i === active} aria-disabled={readOnly || undefined} onMouseDown={(e) => e.preventDefault()} onClick={() => pick(t)}>
              {t.name}　{specimenText(t.specimen)}　{t.code}
            </li>
          ))}
        </PickOptions>
      )}
    </div>
  )
}

function ConfirmDialog({
  confirm,
  patient,
  encounterLine,
  serviceDate,
  finalized,
  otherDrafts,
  due,
  onToggleOthers,
  onCancel,
  onSend,
}: {
  confirm: Confirm
  patient: PatientDetail
  encounterLine: string
  serviceDate: string
  finalized: readonly FinalizedLab[]
  otherDrafts: number
  due: readonly DueLab[]
  onToggleOthers: () => void
  onCancel: () => void
  onSend: () => void
}) {
  const d = confirm.draft
  const sending = confirm.phase === 'sending'
  const where = whereShownText(d.timing, serviceDate, d.scheduledOn)
  const releases = [...new Set(d.items.map((i) => `${i.source ?? '出典不明'} 検査 ${i.version ?? '版不明'}`))]
  return (
    <Dialog title="検査の指示を確定する" onCancel={sending ? undefined : onCancel} focusTitle>
      <WindowPatient patient={patient} />
      <DialogContext>{encounterLine}</DialogContext>
      <p>確定すると、この指示は書き換えられません（訂正はまだ使えません。誤りは取消して新しく出します）。受付の状態は変わりません。</p>
      <DialogBody label="確定する検査の指示の内容">
        <dl className={styles.confirm}>
          <dt>検査の日</dt>
          <dd>
            {timingText(d.timing, d.scheduledOn)}
            {where !== null && <span className={textStyles.hint}>　{where}</span>}
          </dd>
          <dt>外注・院内</dt>
          <dd>{d.destination === null ? '未選択' : destinationLabels[d.destination]}</dd>
          <dt>検査（{d.items.length}項目）</dt>
          <dd>
            {groupBySpecimen(d.items, true)}
            <br />
            一覧：{releases.join('、')}
          </dd>
        </dl>
        <p>
          この受付の他の検査の指示（確定 {finalized.length} 件・あなたの下書き {Math.max(otherDrafts, 0)} 件）／この受付に当たる前の指示（{due.length} 件）{' '}
          <Button className={styles.small} aria-expanded={confirm.showOthers} disabled={sending} onClick={onToggleOthers}>
            開く
          </Button>
        </p>
        {confirm.showOthers && (
          <ul>
            {finalized.map((f) => (
              <li key={f.versionId}>
                この受付・確定：{contentLine(f)}　{groupBySpecimen(f.items)}
              </li>
            ))}
            {due.map((x) => (
              <li key={x.versionId}>
                前の指示（指示の日 {formatServiceDate(x.orderedOn)}）：{contentLine(x)}　{groupBySpecimen(x.items)}
              </li>
            ))}
            {finalized.length === 0 && due.length === 0 && <li>ありません</li>}
          </ul>
        )}
      </DialogBody>
      {confirm.phase === 'unknown' && <Notice kind="warning">確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。</Notice>}
      {sending && <p role="status">確定しています…</p>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          confirm.phase === 'unknown' ? (
            <Button variant="heavy" onClick={onSend}>
              確定されたか確かめる
            </Button>
          ) : (
            <Button variant="heavy" disabled={sending} onClick={onSend}>
              確定する
            </Button>
          )
        }
      />
    </Dialog>
  )
}

function CancelDialog({
  target,
  patient,
  encounterLine,
  stale,
  onChange,
  onCancel,
  onSend,
}: {
  target: CancelTarget
  patient: PatientDetail
  encounterLine: string
  stale: boolean
  onChange: (f: (t: CancelTarget) => CancelTarget) => void
  onCancel: () => void
  onSend: () => void
}) {
  const firstRadio = useRef<HTMLInputElement>(null)
  const reissue = useRef<HTMLDivElement>(null)
  const name = useId()
  const sending = target.phase === 'sending'
  const mixup = target.cause === 'mixup'
  // 低い画面でも、「取り違え」を選んだ所で出し直しの文が見えるよう、区画をその文まで送る（正しい患者に指示を出したと思い込んだまま押さない。6節）
  useLayoutEffect(() => {
    if (mixup) reissue.current?.scrollIntoView?.({ block: 'nearest' })
  }, [mixup])
  const o = target.order
  const missing = [target.cause === null ? '区分を選んでいません' : null, target.reason.trim() === '' ? '取消の理由を入れていません' : null].filter((x) => x !== null)
  return (
    <Dialog title="検査の指示を取消にする" onCancel={sending ? undefined : onCancel} initialFocus={firstRadio}>
      <WindowPatient patient={patient} />
      <DialogContext>
        {target.kind === 'due' ? (
          <strong>指示を出した受付：{formatServiceDate(target.orderedOn)}（前の受付。今日の受付ではありません）</strong>
        ) : (
          <span>指示を出した受付：{encounterLine}</span>
        )}
      </DialogContext>
      {/* 低い画面・長い注意でも、患者・押せない理由・操作の列が窓から出ないよう、中身だけを送る（V-07） */}
      <DialogBody label="取消する検査の指示の内容">
        <div className={styles.card}>
          <p>
            {contentLine(o)}　{finalizedText(o.author, o.finalizedAt)}
          </p>
          <p className={styles.items}>{groupBySpecimen(o.items)}</p>
        </div>
        <fieldset role="radiogroup" aria-labelledby={`${name}-cause`} className={styles.radio}>
          <legend id={`${name}-cause`}>区分（必須）*</legend>
          {(['mixup', 'other'] as const).map((c, i) => (
            <label key={c}>
              <input
                ref={i === 0 ? firstRadio : undefined}
                type="radio"
                name={`${name}-cause`}
                value={c}
                checked={target.cause === c}
                disabled={sending || target.phase === 'unknown'}
                onChange={() => onChange((t) => ({ ...t, cause: c }))}
              />
              {cancelCauseLabels[c]}
            </label>
          ))}
        </fieldset>
        {mixup && (
          <div ref={reissue} className={styles.reissue}>
            {reissueTexts.map((l) => (
              <p key={l}>{l}</p>
            ))}
          </div>
        )}
        {/* 書かないことの注意は、欄を書いている間も区画の下に隠れないよう、欄の上（名前の行）に置く */}
        <TextArea
          label="取消の理由*（500文字まで）"
          labelNote="理由には、取り違えた相手の患者の氏名・患者IDを書かないでください（理由は、この患者の記録を読める看護師にも見えます）"
          fill
          rows={2}
          maxLength={500}
          value={target.reason}
          readOnly={sending || target.phase === 'unknown'}
          onChange={(e) => onChange((t) => ({ ...t, reason: e.target.value }))}
        />
        <p>取消した指示は消えません。「取消」の印と理由をつけて残り、元に戻せません。</p>
        <p>取消すと、この指示は「本日の検査あり」に出なくなります。</p>
        {stale && (
          <p>
            <strong>{staleDisplayText}</strong>
          </p>
        )}
      </DialogBody>
      {missing.length > 0 && target.phase === 'input' && <DialogCannot>［取消にする］を押せない理由：{missing.join('／')}</DialogCannot>}
      {target.error !== null && <Notice kind="error">{target.error}</Notice>}
      {target.phase === 'unknown' && <Notice kind="warning">取消できたか確かめられませんでした。［取消されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取消しません）。</Notice>}
      {sending && <p role="status">取消しています…</p>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          target.phase === 'unknown' ? (
            <Button variant="heavy" onClick={onSend}>
              取消されたか確かめる
            </Button>
          ) : (
            <Button variant="heavy" disabled={sending || missing.length > 0} onClick={onSend}>
              取消にする
            </Button>
          )
        }
      />
    </Dialog>
  )
}
