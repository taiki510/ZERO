// 面D1：病名の面（docs/specs/diseases-ui.md）。診察画面（画面X）のタブの中に置き、画面X が開いた受付の encounterId と、
// その受付の患者 patientId だけを要求に入れる（DU-1）。読みの応答（一覧・版の履歴・マスタの検索）は、頼んだときの「回」と、
// 応答の先頭の encounterId・patientId を開いた受付・患者と照らし、合わなければ表示に使わず「読み込めませんでした」にする（DU-3）。
// 操作の入口は「付ける」「転帰」「主病・疑い」「訂正」の4つに分け、入口ごとに変えられる欄だけを出す（5節。入力の差から変え方を推し量らない）。
// 病名の候補・推奨は出さない（検索は文字の一致だけ。REQ-401 の7、ADR-0007）。出し分けは表示の補助で、許可の判断はサーバーが行う。
import { ReopenText } from '../records/ReopenText'
import { useCallback, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, DateField, Dialog, DialogActions, DialogBody, DialogContext, Mark, Notice, PatientNumber, PickOptions, SelectField, StateLabel, Table, TextArea, TextField, UnpickedNotice, formatTime, holdRepress, holdRepressKey, isUnpicked, parseDateInput, useShowPick } from '../ui'
import type { EncounterStatus } from '../reception/api'
import { useStatusLabels } from '../reception/statusLabelsContext'
import {
  addDisease,
  cancelDisease,
  changeDisease,
  duplicatesOf,
  fetchCancellationPreview,
  fetchDiseases,
  fetchHistory,
  outcomeOrder,
  searchDiseaseMaster,
  searchModifierMaster,
  unavailableItems,
  type CancelBody,
  type CancelResult,
  type CancelledDisease,
  type Cancellation,
  type DiseaseBody,
  type DiseaseHistory,
  type DiseaseVersion,
  type EncounterDiseases,
  type MasterDisease,
  type MasterModifier,
  type ModifierPosition,
  type Outcome,
} from './api'
import { CancelDialog, cancelUnknownText, type CancelState } from './CancelDialog'
import { cancelBlockers, clinicToday, requiredAcks } from './cancelText'
import { rereadFailedText, staleText, useRereadWhenVisible, useStale, withReadTimeout } from './fresh'
import { leftRxText, leftRxUnread } from '../prescriptions/correctionText'
import { WindowPatient } from '../records/CorrectionParts'
import styles from './DiseasePanel.module.css'
import { changeKindLabels, formatAt, formatDay, marksOf, outcomeLabels, previewDisplayName, sameDiseaseKey, sortRows, trimName, uncodedMark, versionText } from './format'

export type DiseaseSummary = { open: number; changedHere: number } | null

/** 病名の面に、離れると失われるものがあるか。病名は下書きを持たないので、入れかけは保存できない（diseases-ui.md 9節）。 */
export type DiseaseDirty = false | 'input' | 'unknown'

type Props = {
  encounterId: string
  /** 帯2で開いている患者（要求の patientId はこの患者。画面X が受付の患者と照らし済み）。 */
  patient: PatientDetail
  encounterStatus: EncounterStatus
  /** 受付の診療日（YYYY-MM-DD）。開始日・転帰日の既定と上限（5.2節）。 */
  serviceDate: string
  /** 画面D4 の受付の行（画面X の見出しと同じ文。DU-5）。 */
  encounterLine: string
  /** この患者を開いたときに選んだ理由（一覧・版の履歴にそのまま付ける）。 */
  accessReason: string | null
  /** タブの名前の件数（2.1節）。 */
  onSummary: (summary: DiseaseSummary) => void
  /** 入れかけの病名（input）・結果の分からない確定（unknown）があるか（帯2で患者を替える・画面を離れる前の確かめに使う。7節・7.1）。 */
  onDirtyChange: (dirty: DiseaseDirty) => void
  /**
   * 増えるたびに一覧を読み直す（受付の中で画面を切り替えたとき＝指示の面の［病名］のタブに戻ったとき。diseases-ui.md 14.7、REQ-407 の8、HZ-155。#941）。
   * 面はタブを離れても消さずに残すので、この契機がないと、最長3分は古い表示の印なしに前の一覧が残る。最初の値では読まない（開いたときの読みは別にある）。
   */
  reloadToken?: number
  /**
   * 区分「取り違え」の取消の後に、この受付に残る処方を知らせる（docs/specs/prescriptions-ui.md 14.13、HZ-140）。処方を読める職種だけに渡す。
   * reread は処方の一覧の読み直し、counts は今の件数（読めていなければ null）、onOpen は処方の面を開く。
   */
  leftRx?: { readonly counts: { readonly finalized: number; readonly drafts: number } | null; readonly reread: () => Promise<unknown>; readonly onOpen: () => void }
}

/** 病名が付いた受付（取消の前の読みの値）。 */
type CreatedIn = { readonly serviceDate: string; readonly here: boolean }

type Mode = 'add' | 'outcome' | 'updated' | 'corrected'

const modeTitles: Record<Mode, string> = { add: '病名を付ける', outcome: '転帰を付ける', updated: '主病・疑いを変える', corrected: '病名を訂正する' }

/** 選んだ病名。from-row は一覧の行の値のまま（5節：変えない項目は行の値のまま送る）。 */
type PickedName =
  | { kind: 'coded'; releaseId: string; code: string; name: string; claimCode: string; source: string | null; version: string | null }
  | { kind: 'uncoded'; text: string }

type PickedModifier = { releaseId: string; code: string; name: string; position: ModifierPosition; claimCode: string; source: string | null; version: string | null }

/** サーバーの答えを、どの選択への答えかと一緒に持つ（lessons「画面」#259）。 */
type KeyedText = { key: string; text: string }

type Form = {
  mode: Mode
  /** 変える操作の元（一覧の行）。付けるときは null。 */
  target: DiseaseVersion | null
  name: PickedName | null
  /** 病名の欄に打っている途中の文字（選んだ病名を出しているだけなら null）。確定の要求には入れない（#1475）。 */
  typed: string | null
  modifiers: PickedModifier[]
  startedOn: string
  suspected: boolean
  primary: boolean
  outcome: Outcome
  outcomeOn: string
  reason: string
  nameError: KeyedText | null
  modifierErrors: KeyedText[]
  /** 400 の誤り（欄ごと）。 */
  errors: Partial<Record<'name' | 'startedOn' | 'outcomeOn' | 'reason' | 'form', string>>
  /** 409 disease-version-conflict の後（7節）。 */
  conflict: { currentVersionNumber: number | null } | null
}

type Confirm = {
  form: Form
  body: DiseaseBody
  requestId: string
  /** 重なる病名の ID（5.1 の知らせと 409 disease-duplicate）。 */
  duplicates: string[]
  acks: string[]
  phase: 'confirm' | 'sending' | 'unknown'
}

type ListView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: EncounterDiseases }
type HistoryView = { diseaseId: string; title: string; view: { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; data: DiseaseHistory } }

const mismatchText = (changed: boolean) =>
  `この画面は、開いている患者・受付と合いません。病名は${changed ? '変えていません' : '付けていません'}。受付一覧から開き直してください。`

// 取消の窓・面D1 の知らせの文（diseases-ui.md 14.10）
const previewFailedText = '取消の前の確認を読み込めませんでした。取消にはしていません。［やめる］を押して、もう一度やり直してください。'
const previewMismatchText = '取消の前の確認を読み込めませんでした。［やめる］を押して、もう一度やり直してください。'
const previewNotFoundText = 'この病名か受付を読み込めませんでした。取消にはしていません。［やめる］を押して、受付一覧から開き直してください。'
const alreadyCancelledText = 'この病名は、すでに取消にされています。一覧を読み直しました。'
const cancelMismatchText = 'この画面は、開いている患者・受付と合いません。病名は取消にしていません。受付一覧から開き直してください。'
const conflictClosedText = 'この病名は、別の画面で変えられています。取消にはしていません。一覧を読み直しました。もう一度［取消にする］から確かめてください。'
const mixupText = '正しい患者の病名は、まだ付いていません。ほかの患者へは写されません。正しい患者の受付を開いて、病名を付けてください。'
const causeLabels: Record<CancelledDisease['cancellation']['cause'], string> = { mixup: '取り違え', other: 'その他' }

function newRequestId(): string {
  return crypto.randomUUID()
}

function nameFromRow(v: DiseaseVersion): PickedName {
  return v.name.coded
    ? { kind: 'coded', releaseId: v.name.releaseId, code: v.name.code, name: v.name.name, claimCode: v.name.claimCode, source: v.name.source, version: v.name.version }
    : { kind: 'uncoded', text: v.name.name }
}

function formFor(mode: Mode, target: DiseaseVersion | null, serviceDate: string): Form {
  return {
    mode,
    target,
    name: target === null ? null : nameFromRow(target),
    typed: null,
    modifiers: target === null ? [] : target.modifiers.map((m) => ({ ...m })),
    startedOn: formatDay(target?.startedOn ?? serviceDate),
    suspected: target?.suspected ?? false,
    primary: target?.primary ?? false,
    outcome: target?.outcome ?? 'none',
    outcomeOn: formatDay(target?.outcomeOn ?? serviceDate),
    reason: '',
    nameError: null,
    modifierErrors: [],
    errors: {},
    conflict: null,
  }
}

/** 開始日・転帰日の欄の文字を YYYY-MM-DD にする（比べる・送るときに使う）。読めなければ打ったまま（確定できない理由で止まる）。 */
const dayOf = (text: string): string => parseDateInput(text) ?? text

/** 選んだ病名の文字（まだ選んでいなければ空）。 */
const nameText = (n: PickedName | null) => (n === null ? '' : n.kind === 'coded' ? n.name : n.text)
/** 病名の欄に、候補から選んでいない文字が残っているか（欄に見えている病名と、確定される病名が違う。#1475）。 */
const unpickedName = (f: Form) => isUnpicked(f.typed, nameText(f.name))
const nameKey = (n: PickedName | null) => (n === null ? '' : n.kind === 'coded' ? `c:${n.releaseId}:${n.code}` : `u:${n.text}`)
const modifierKey = (m: PickedModifier, i: number) => `${i}:${m.releaseId}:${m.code}`

function bodyOf(f: Form): DiseaseBody | null {
  if (f.name === null) return null
  return {
    name: f.name.kind === 'coded' ? { coded: true, releaseId: f.name.releaseId, code: f.name.code } : { coded: false, text: trimName(f.name.text) },
    modifiers: f.modifiers.map((m) => ({ releaseId: m.releaseId, code: m.code })),
    startedOn: dayOf(f.startedOn),
    suspected: f.suspected,
    primary: f.primary,
    outcome: f.outcome === 'none' ? { kind: 'none' } : { kind: f.outcome, on: dayOf(f.outcomeOn) },
  }
}

/** 変えた項目（「変更」の印。前の版＝一覧の行と比べる）。 */
function changedFields(f: Form): Set<string> {
  const t = f.target
  const set = new Set<string>()
  if (t === null) return set
  const rowName = nameFromRow(t)
  if (nameKey(f.name) !== nameKey(rowName) && !(f.name?.kind === 'uncoded' && rowName.kind === 'uncoded' && trimName(f.name.text) === trimName(rowName.text))) set.add('name')
  if (f.modifiers.map((m, i) => modifierKey(m, i)).join('|') !== t.modifiers.map((m, i) => modifierKey({ ...m }, i)).join('|')) set.add('modifiers')
  if (dayOf(f.startedOn) !== t.startedOn) set.add('startedOn')
  if (f.suspected !== t.suspected) set.add('suspected')
  if (f.primary !== t.primary) set.add('primary')
  if (f.outcome !== t.outcome || (f.outcome !== 'none' && dayOf(f.outcomeOn) !== t.outcomeOn)) set.add('outcome')
  return set
}

/** 確定を押せない理由（画面で前もって止める。最後はサーバー）。 */
function blockersOf(f: Form, serviceDate: string): string[] {
  const reasons: string[] = []
  if (unpickedName(f)) reasons.push('病名を候補から選んでいません')
  else if (f.name === null) reasons.push('病名を選んでください')
  else if (f.name.kind === 'uncoded' && (trimName(f.name.text) === '' || trimName(f.name.text).length > 200)) reasons.push('マスタにない病名は1〜200文字にしてください')
  const startedOn = parseDateInput(f.startedOn)
  if (f.startedOn.trim() === '') reasons.push('開始日を入れてください')
  else if (startedOn === null) reasons.push('開始日は 2026/12/15 の形で入れてください')
  else if (startedOn > serviceDate) reasons.push(`開始日は受付の診療日（${formatDay(serviceDate)}）以前にしてください`)
  if (f.outcome !== 'none') {
    const outcomeOn = parseDateInput(f.outcomeOn)
    if (f.outcomeOn.trim() === '') reasons.push('転帰日を入れてください')
    else if (outcomeOn === null) reasons.push('転帰日は 2026/12/15 の形で入れてください')
    else if (outcomeOn > serviceDate) reasons.push(`転帰日は受付の診療日（${formatDay(serviceDate)}）以前にしてください`)
    else if (startedOn !== null && outcomeOn < startedOn) reasons.push('転帰日は開始日以降にしてください')
  }
  if (f.mode === 'corrected') {
    const r = trimName(f.reason)
    if (r === '') reasons.push('訂正の理由を書いてください（何を、なぜ直したか）')
    else if (r.length > 500) reasons.push('訂正の理由は500文字以内にしてください')
  }
  if (f.mode !== 'add' && changedFields(f).size === 0) reasons.push('変えた項目がありません')
  return reasons
}

/** 重なりの知らせ（5.1節）を見るときか。見るなら、確定した後の病名の鍵。 */
function overlapKeyOf(f: Form): string | null {
  if (f.name === null || f.outcome !== 'none') return null
  const key = f.name.kind === 'coded' ? sameDiseaseKey({ coded: true, code: f.name.code }) : sameDiseaseKey({ coded: false, name: f.name.text })
  if (f.mode === 'add') return key
  const t = f.target
  if (t === null || f.mode === 'updated') return null
  const reopened = t.outcome !== 'none'
  if (f.mode === 'outcome') return reopened ? key : null
  return reopened || changedFields(f).has('name') ? key : null
}

/** 一覧のほかの継続中の病名で、確定した後のこの病名と同じもの（直している病名自身は除く）。 */
function overlapsOf(f: Form, rows: readonly DiseaseVersion[]): DiseaseVersion[] {
  const key = overlapKeyOf(f)
  if (key === null) return []
  return rows.filter(
    (r) => r.outcome === 'none' && r.diseaseId !== f.target?.diseaseId && sameDiseaseKey(r.name.coded ? { coded: true, code: r.name.code } : { coded: false, name: r.name.name }) === key,
  )
}

function hasInput(f: Form): boolean {
  if (unpickedName(f)) return true
  if (f.mode === 'add') return f.name !== null || f.modifiers.length > 0 || f.suspected || f.primary
  return changedFields(f).size > 0 || f.reason !== ''
}

/**
 * 開いた受付・患者ごとに面を作り直す（DU-3・DU-6）。受付・患者が替わると、読み込み中の応答・開いた段・確かめの画面を前の患者のまま残さない
 * （作り直した後は「画面が閉じた」扱いで、遅れて届いた応答を当てない）。
 */
export function DiseasePanel(props: Props) {
  return <DiseasePanelBody key={`${props.encounterId}:${props.patient.patientId}`} {...props} />
}

function DiseasePanelBody({ encounterId, patient, encounterStatus, serviceDate, encounterLine, accessReason, onSummary, onDirtyChange, reloadToken = 0, leftRx }: Props) {
  const env = useContext(PatientsEnvContext)
  const [list, setList] = useState<ListView>({ phase: 'loading' })
  const [form, setForm] = useState<Form | null>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  /** 結果が分からないまま確かめの画面を閉じた確定（7.1節）。同じ requestId・同じ本文で送り直すだけにする。 */
  const [pending, setPending] = useState<Confirm | null>(null)
  const [closeAsk, setCloseAsk] = useState<(() => void) | null>(null)
  const [history, setHistory] = useState<HistoryView | null>(null)
  const [panelBlock, setPanelBlock] = useState<string | null>(null)
  const [finishedBlock, setFinishedBlock] = useState(false)
  const [cancelledBlock, setCancelledBlock] = useState(false)
  const [masterNotLoaded, setMasterNotLoaded] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [done, setDone] = useState<{ diseaseId: string; text: string } | null>(null)
  const [showClosed, setShowClosed] = useState(false)
  const statusLabels = useStatusLabels()
  /** 取消の窓D5（14.3）。開いている間は、ほかの病名の取消を開かない。 */
  const [cancel, setCancel] = useState<CancelState | null>(null)
  /** 結果が分からないまま窓D5 を閉じた取消（14.10・7.1）。同じ requestId・同じ本文で送り直すだけにする。 */
  const [pendingCancel, setPendingCancel] = useState<{ diseaseId: string; body: CancelBody; displayName: string; created: CreatedIn | null } | null>(null)
  /** 取消にした後の完了の知らせ（14.4）。 */
  const [cancelDone, setCancelDone] = useState<string | null>(null)
  /** 取り違えの取消の後の注意（14.4）。閉じる操作を置かず、患者・受付を替える（面を作り直す）まで残す。 */
  const [mixupNotice, setMixupNotice] = useState(false)
  /** 取り違えの取消の後の、残る処方の知らせ（prescriptions-ui.md 14.13）。件数は今の一覧から出し、処方を取消・破棄したら消える。 */
  const [leftRxAfter, setLeftRxAfter] = useState<{ created: CreatedIn | null } | null>(null)
  /** 取消の失敗で窓を閉じたときの知らせ（14.10）。 */
  const [cancelNotice, setCancelNotice] = useState<string | null>(null)
  const [showCancelled, setShowCancelled] = useState(false)
  /** 最後に一覧を読めた時刻（14.7）と、その後の読み直しに失敗した時刻。 */
  const [lastReadAt, setLastReadAt] = useState<number | null>(null)
  const [rereadFailedAt, setRereadFailedAt] = useState<number | null>(null)
  const stale = useStale(lastReadAt)
  /** 取消の窓の「開いた回」（窓を閉じたら増やし、遅れて届いた取消の前の読みを当てない。DU-3）。 */
  const cancelSeq = useRef(0)
  const cancelSending = useRef(false)
  const uid = useId()
  const headingId = `${uid}-heading`
  const cancelButtonId = (diseaseId: string) => `${uid}-cancel-${diseaseId}`
  // 取消の後・失敗の後のフォーカス（描いた後に置く。置き終えたら空にする）
  const focusTarget = useRef<string | null>(null)
  const [, setFocusTick] = useState(0)
  useEffect(() => {
    const id = focusTarget.current
    if (id === null) return
    const el = document.getElementById(id)
    if (el === null) return
    el.focus()
    focusTarget.current = null
  })
  const focusOn = (id: string) => {
    focusTarget.current = id
    setFocusTick((n) => n + 1)
  }
  // 確定した行にフォーカスを置く（行が描かれた後に置くため、効果で行う）。
  // 置く先は ref に持ち、置き終えたら ref を空にする（効果の中で setState しない）。focusRequest は描き直しを起こすためだけの数
  const focusRowRef = useRef<string | null>(null)
  const [focusRequest, setFocusRequest] = useState(0)
  useEffect(() => {
    const id = focusRowRef.current
    if (id === null) return
    const el = document.getElementById(`disease-row-${id}`)
    if (el === null) return
    el.focus()
    focusRowRef.current = null
  }, [focusRequest, list, showClosed])
  const formRef = useRef<HTMLElement>(null)
  const confirmButtonRef = useRef<HTMLButtonElement>(null)
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  const sendingRef = useRef(false)
  const formHeadingId = useId()
  /** 読みの通し番号（DU-3：最後に頼んだ読みだけを当てる）。画面が閉じたら当てない。 */
  const listSeq = useRef(0)
  const historySeq = useRef(0)
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const listRef = useRef(list)
  useLayoutEffect(() => {
    listRef.current = list
  })

  const failure = useCallback(
    (error: unknown, what: string): string => {
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return ''
      }
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return '病名を付ける権限がありません。'
      }
      if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
      return `${what}。時間をおいてもう一度試してください。`
    },
    [env],
  )

  /** 開いた受付・患者の応答か（DU-3）。 */
  const matches = useCallback((r: { encounterId: string; patientId: string }) => r.encounterId === encounterId && r.patientId === patient.patientId, [encounterId, patient.patientId])

  const loadList = useCallback(async (): Promise<EncounterDiseases | null> => {
    const mine = ++listSeq.current
    // 前に読めた表があれば、読み直しの失敗では表を消さず、古い表示とエラーの知らせにする（14.7）
    const had = listRef.current.phase === 'ok'
    try {
      const r = await withReadTimeout(fetchDiseases(encounterId, accessReason))
      if (!alive.current || mine !== listSeq.current) return null
      if (r.ok && !matches(r.value)) {
        setList({ phase: 'failed' })
        return null
      }
      if (!r.ok) {
        if (had) setRereadFailedAt(Date.now())
        else setList({ phase: 'failed' })
        return null
      }
      setList({ phase: 'ok', data: r.value })
      setLastReadAt(Date.now())
      setRereadFailedAt(null)
      return r.value
    } catch (error) {
      if (!alive.current || mine !== listSeq.current) return null
      const text = failure(error, '病名を読み込めませんでした')
      if (had) {
        setRereadFailedAt(Date.now())
        return null
      }
      setList({ phase: 'failed' })
      if (text !== '') setMessage(text)
      return null
    }
  }, [encounterId, accessReason, matches, failure])

  useEffect(() => {
    void (async () => {
      await loadList()
    })()
  }, [loadList])

  // タブが見えるようになったとき、前に読んでから15秒以上なら読み直す（14.7。見えている間の周期の読み直しはしない）
  const reread = useCallback(() => void loadList(), [loadList])
  useRereadWhenVisible(lastReadAt, reread)

  // ［病名］のタブに戻ったときの読み直し（14.7 の「受付の中で画面を切り替えたとき」。#941）。15秒の待ちは置かない（待ちはタブが見えるようになったときだけの決まり）。
  // 読みは開いたときと同じ loadList を通す（最後に頼んだ読みだけを当て、開いた受付・患者と照らす。DU-3。面は受付・患者ごとに作り直す）。
  const firstReloadToken = useRef(reloadToken)
  useEffect(() => {
    if (reloadToken === firstReloadToken.current) return
    reread()
  }, [reloadToken, reread])

  // タブの名前の件数（2.1節）。
  useEffect(() => {
    if (list.phase !== 'ok') {
      onSummary(null)
      return
    }
    onSummary({ open: list.data.current.filter((r) => r.outcome === 'none').length, changedHere: list.data.current.filter((r) => r.changedInThisEncounter).length })
  }, [list, onSummary])

  const dirty: DiseaseDirty =
    pending !== null || confirm?.phase === 'unknown' || pendingCancel !== null || cancel?.phase === 'unknown' || cancel?.phase === 'sending'
      ? 'unknown' : form !== null && hasInput(form) ? 'input' : false
  useEffect(() => {
    onDirtyChange(dirty)
  }, [dirty, onDirtyChange])

  const rows = list.phase === 'ok' ? list.data.current : []
  const finished = finishedBlock || encounterStatus === 'examination_finished' || encounterStatus === 'awaiting_billing' || encounterStatus === 'settled'
  const cancelled = cancelledBlock || encounterStatus === 'cancelled'
  const started = encounterStatus === 'in_examination' || encounterStatus === 'accepted'
  const locked = panelBlock !== null || pending !== null || confirm !== null || cancel !== null || pendingCancel !== null
  /** ［取消にする］を押せるか（14.2：受付済み・記録の確定の後でも押せる。取消の受付では出さない）。 */
  const canCancel = list.phase === 'ok' && !cancelled && !locked
  const canOperate = list.phase === 'ok' && started && encounterStatus !== 'accepted' && !finished && !cancelled && !locked
  const showEntries = !finished && !cancelled

  /** 段D2 を開く。入れかけの内容があれば中くらいの確かめ（2.2節）。 */
  const openForm = (mode: Mode, target: DiseaseVersion | null) => {
    const go = () => {
      setDone(null)
      setMessage(null)
      setHistory(null)
      setForm(formFor(mode, target, serviceDate))
      window.setTimeout(() => formRef.current?.focus(), 0)
    }
    if (form !== null && hasInput(form)) {
      setCloseAsk(() => go)
      return
    }
    go()
  }

  const closeForm = () => {
    if (form !== null && hasInput(form)) {
      setCloseAsk(() => () => setForm(null))
      return
    }
    setForm(null)
  }

  /** 段D3 を開く。取消した病名（14.5）も同じ読みで開く（帯は応答の cancellation で出す）。 */
  const openHistory = async (diseaseId: string, title: string) => {
    const mine = ++historySeq.current
    setHistory({ diseaseId, title, view: { phase: 'loading' } })
    try {
      const r = await fetchHistory(diseaseId, encounterId, accessReason)
      if (!alive.current || mine !== historySeq.current) return
      const ok = r.ok && matches(r.value) && r.value.diseaseId === diseaseId
      setHistory({ diseaseId, title, view: ok ? { phase: 'ok', data: r.value } : { phase: 'failed' } })
      if (!r.ok && r.problem.type === 'disease-context-mismatch') setPanelBlock(mismatchText(false))
    } catch (error) {
      if (!alive.current || mine !== historySeq.current) return
      setHistory({ diseaseId, title, view: { phase: 'failed' } })
      const text = failure(error, '版の履歴を読み込めませんでした')
      if (text !== '') setMessage(text)
    }
  }

  /** 画面D4 を開く（開くたびに新しい requestId。6節）。 */
  const openConfirm = (f: Form) => {
    if (pending !== null) return
    const body = bodyOf(f)
    if (body === null || blockersOf(f, serviceDate).length > 0) return
    // 確かめの画面と送る本文は、同じ日付にする（全角や区切りなしで打ったものも、決まった形で見せる）
    const shown: Form = { ...f, startedOn: formatDay(dayOf(f.startedOn)), outcomeOn: formatDay(dayOf(f.outcomeOn)) }
    setMessage(null)
    setConfirm({ form: shown, body, requestId: newRequestId(), duplicates: overlapsOf(shown, rows).map((r) => r.diseaseId), acks: [], phase: 'confirm' })
  }

  /** 確定の要求（送り直しは同じ requestId・同じ本文。7.1節）。 */
  const send = async (c: Confirm) => {
    if (sendingRef.current) return
    sendingRef.current = true
    setConfirm({ ...c, phase: 'sending' })
    const f = c.form
    const ack = c.acks.length > 0 ? { acknowledgedDuplicateOf: c.acks } : {}
    try {
      const r =
        f.mode === 'add' || f.target === null
          ? await addDisease(encounterId, { requestId: c.requestId, patientId: patient.patientId, disease: c.body, ...ack })
          : await changeDisease(f.target.diseaseId, {
              requestId: c.requestId,
              patientId: patient.patientId,
              encounterId,
              expectedVersionId: f.target.versionId,
              changeKind: f.mode,
              disease: c.body,
              ...(f.mode === 'corrected' ? { correctionReason: trimName(f.reason) } : {}),
              ...ack,
            })
      if (!alive.current) return
      if (r.ok) {
        setConfirm(null)
        setPending(null)
        setForm(null)
        const at = formatAt(r.value.finalizedAt).slice(-5)
        setDone({ diseaseId: r.value.diseaseId, text: `確定しました（${at}）` })
        const reloaded = await loadList()
        // 転帰済みの表は畳まれているので、確定した行が転帰済みに入るときは開いてからフォーカスを置く
        if (reloaded?.current.some((v) => v.diseaseId === r.value.diseaseId && v.outcome !== 'none') === true) setShowClosed(true)
        focusRowRef.current = r.value.diseaseId
        setFocusRequest((n) => n + 1)
        return
      }
      await onSendProblem(c, r.problem)
    } catch (error) {
      if (!alive.current) return
      if (error instanceof NetworkError) {
        setConfirm({ ...c, phase: 'unknown' })
        return
      }
      setConfirm({ ...c, phase: 'confirm' })
      const text = failure(error, '確定できませんでした')
      if (text !== '') setMessage(text)
    } finally {
      sendingRef.current = false
    }
  }

  const onSendProblem = async (c: Confirm, p: Problem) => {
    const f = c.form
    if (p.status === 503 || p.type === 'commit-outcome-unknown') {
      setConfirm({ ...c, phase: 'unknown' })
      return
    }
    // ここから先は、確定していないと分かった答え。結果が分からなかった確定の知らせは消す（7.1 の4）。
    setPending(null)
    switch (p.type) {
      case 'disease-duplicate': {
        // ダイアログを閉じずに重なりの段を出し、一覧も読み直す（6節。新しい確かめのダイアログは重ねない）。
        const ids = duplicatesOf(p.body).map((d) => d.diseaseId)
        await loadList()
        setConfirm({ ...c, duplicates: Array.from(new Set([...c.duplicates, ...ids])), phase: 'confirm' })
        return
      }
      case 'disease-context-mismatch':
        setConfirm(null)
        setPanelBlock(mismatchText(f.mode !== 'add'))
        return
      case 'disease-version-conflict': {
        setConfirm(null)
        const n = typeof p.body.currentVersionNumber === 'number' ? p.body.currentVersionNumber : null
        setForm({ ...f, conflict: { currentVersionNumber: n } })
        await loadList()
        return
      }
      case 'master-entry-unavailable': {
        setConfirm(null)
        const items = unavailableItems(p.body)
        const text = 'この病名（修飾語）は今のマスタで使えません。選び直してください'
        setForm({
          ...f,
          nameError: items.includes('name') ? { key: nameKey(f.name), text } : null,
          modifierErrors: f.modifiers.flatMap((m, i) => (items.includes(`modifiers[${i}]`) ? [{ key: modifierKey(m, i), text }] : [])),
        })
        return
      }
      case 'master-not-loaded':
        setConfirm(null)
        setMasterNotLoaded(true)
        setForm({ ...f, nameError: { key: nameKey(f.name), text: '病名のマスタが読み込まれていません。マスタにない病名として付けることはできます' } })
        return
      case 'encounter-examination-finished':
        setConfirm(null)
        setFinishedBlock(true)
        return
      case 'encounter-cancelled':
        setConfirm(null)
        setCancelledBlock(true)
        return
      case 'request-id-reused':
        setConfirm(null)
        setMessage('同じ操作が別の内容で送られています。画面を読み直してください。')
        return
      case 'disease-no-change':
      case 'disease-change-kind-mismatch':
        setConfirm(null)
        setForm({ ...f, errors: { form: '変えた項目がない（この操作では変えられない項目がある）ため、確定できませんでした。' } })
        return
      case 'date-after-service-date':
        setConfirm(null)
        setForm({ ...f, errors: { startedOn: `開始日・転帰日は受付の診療日（${formatDay(serviceDate)}）以前にしてください` } })
        window.setTimeout(() => document.getElementById(`${formHeadingId}-started`)?.querySelector('input')?.focus(), 0)
        return
      case 'outcome-before-start':
        setConfirm(null)
        setForm({ ...f, errors: { outcomeOn: '転帰日は開始日以降にしてください' } })
        window.setTimeout(() => document.getElementById(`${formHeadingId}-outcomeOn`)?.querySelector('input')?.focus(), 0)
        return
      case 'correction-reason-required':
        setConfirm(null)
        setForm({ ...f, errors: { reason: '訂正の理由を1〜500文字で書いてください' } })
        window.setTimeout(() => reasonRef.current?.focus(), 0)
        return
      default:
        setConfirm(null)
        if (p.status === 400) {
          setForm({ ...f, errors: { form: Object.values(p.errors)[0] ?? '入力に誤りがあります。' } })
          return
        }
        setMessage('確定できませんでした。時間をおいてもう一度試してください。')
    }
  }

  /** 結果が分からないまま閉じる（7.1 の3）：段D2 は読むだけのまま、面D1 の上に同じ操作を残す。一覧も読み直す。 */
  const cancelConfirm = (c: Confirm) => {
    setConfirm(null)
    if (c.phase === 'unknown') {
      setPending({ ...c, phase: 'unknown' })
      void loadList()
    }
  }

  /**
   * 409 disease-version-conflict の後：自分の入力のうち変えた項目を、読み直した今の版の上に置き直して画面D4 を開き直す（7節）。
   * 病名の欄に候補から選んでいない文字があれば、版だけを置き直し、文字と印を残して画面D4 は開かない（消すと、替えたつもりのまま元の病名で確定する。#1475）。
   */
  const redoOnCurrent = (f: Form, press: React.MouseEvent) => {
    const latest = rows.find((r) => r.diseaseId === f.target?.diseaseId)
    if (latest === undefined || f.target === null) {
      setMessage('この病名を読み込めませんでした。一覧を読み直してください。')
      return
    }
    const changed = changedFields(f)
    const base = formFor(f.mode, latest, serviceDate)
    const next: Form = {
      ...base,
      name: changed.has('name') ? f.name : base.name,
      modifiers: changed.has('modifiers') ? f.modifiers : base.modifiers,
      startedOn: changed.has('startedOn') ? f.startedOn : base.startedOn,
      suspected: changed.has('suspected') ? f.suspected : base.suspected,
      primary: changed.has('primary') ? f.primary : base.primary,
      outcome: changed.has('outcome') ? f.outcome : base.outcome,
      outcomeOn: changed.has('outcome') ? f.outcomeOn : base.outcomeOn,
      reason: f.reason,
    }
    const kept: Form = { ...next, typed: f.typed }
    if (unpickedName(kept)) {
      // 押したボタンは知らせごと消えて段が詰まる。フォーカスは病名の欄に置き、2度押しの2回目はほかの欄・ボタンに渡さない（UI-7-6）
      holdRepress(press)
      flushSync(() => setForm(kept))
      document.getElementById(`${formHeadingId}-name`)?.querySelector('input')?.focus()
      return
    }
    setForm(next)
    if (blockersOf(next, serviceDate).length === 0) openConfirm(next)
  }

  // ── 取消（14節） ──

  /** 窓D5 を、取消の前の読みが届いていない形にして読みを頼む。届いた応答は、この回の窓・押した病名・開いた受付と患者に合うときだけ使う（DU-3・DU-9）。 */
  const readPreview = async (diseaseId: string) => {
    const mine = cancelSeq.current
    const setPreview = (preview: CancelState['preview']) =>
      setCancel((c) => (c === null || c.diseaseId !== diseaseId || mine !== cancelSeq.current ? c : { ...c, preview }))
    const close = () => {
      cancelSeq.current += 1
      setCancel(null)
    }
    setPreview({ phase: 'loading' })
    try {
      const r = await fetchCancellationPreview(diseaseId, encounterId, accessReason)
      if (!alive.current || mine !== cancelSeq.current) return
      if (r.ok) {
        if (matches(r.value) && r.value.disease.diseaseId === diseaseId) setPreview({ phase: 'ok', data: r.value })
        else setPreview({ phase: 'failed', text: previewMismatchText, canReread: false })
        return
      }
      const p = r.problem
      switch (p.type) {
        case 'encounter-cancelled':
          close()
          setCancelledBlock(true)
          focusOn(headingId)
          return
        case 'disease-already-cancelled':
          close()
          setCancelNotice(alreadyCancelledText)
          await loadList()
          focusOn(`${uid}-notice`)
          return
        case 'disease-context-mismatch':
          close()
          setPanelBlock(cancelMismatchText)
          focusOn(`${uid}-block`)
          return
      }
      if (p.status === 404) setPreview({ phase: 'failed', text: previewNotFoundText, canReread: false })
      else setPreview({ phase: 'failed', text: previewFailedText, canReread: true })
    } catch (error) {
      if (!alive.current || mine !== cancelSeq.current) return
      failure(error, '取消の前の確認を読み込めませんでした')
      setPreview({ phase: 'failed', text: previewFailedText, canReread: true })
    }
  }

  /** 行の［取消にする］：先に窓を開き（読み込みの間は［やめる］だけ）、取消の前の読みを頼む（14.3）。窓を開くたびに新しい requestId。 */
  const openCancel = (row: DiseaseVersion) => {
    if (!canCancel) return
    setCancelDone(null)
    setCancelNotice(null)
    setMessage(null)
    cancelSeq.current += 1
    setCancel({
      diseaseId: row.diseaseId,
      requestId: newRequestId(),
      preview: { phase: 'loading' },
      cause: null,
      reason: '',
      acks: { older: false, noAddable: false },
      phase: 'input',
      conflict: null,
      reasonError: null,
      causeError: null,
      sentBody: null,
    })
    void readPreview(row.diseaseId)
  }

  /** 病名が付いた受付（取消の前の読みが届いていなければ null）。 */
  const createdOf = (c: CancelState): CreatedIn | null =>
    c.preview.phase === 'ok' ? { serviceDate: c.preview.data.createdEncounter.serviceDate, here: c.preview.data.createdEncounter.createdInThisEncounter } : null

  /** ［やめる］・Esc。結果が分からない取消は、面D1 の上に同じ操作を残す（7.1 の3）。 */
  const closeCancel = () => {
    const c = cancel
    if (c === null || c.phase === 'sending' || cancelSending.current) return
    cancelSeq.current += 1
    setCancel(null)
    if (c.phase === 'unknown' && c.sentBody !== null) {
      setPendingCancel({ diseaseId: c.diseaseId, body: c.sentBody, displayName: c.preview.phase === 'ok' ? c.preview.data.disease.displayName : '', created: createdOf(c) })
      void loadList()
      // 開いた行の［取消にする］は押せなくなるので、面D1 の上に残した［取消にできたか確かめる］にフォーカスを置く（UI-7-6。面がそこまでスクロールする。PR #934 の画面 M2）
      focusOn(`${uid}-cancel-retry`)
      return
    }
    focusOn(cancelButtonId(c.diseaseId))
  }

  const onCancelled = async (result: CancelResult, displayName: string, created: CreatedIn | null) => {
    cancelSeq.current += 1
    setCancel(null)
    setPendingCancel(null)
    setCancelNotice(null)
    setCancelDone(`${patient.name} さんの病名「${displayName}」を取消にしました（${formatTime(result.cancelledAt)}）。`)
    // 正しい患者への注意は、画面の入力でなくサーバーの応答の cause で決める（14.4）
    if (result.cause === 'mixup') setMixupNotice(true)
    setLeftRxAfter(null)
    if (result.cause === 'mixup' && leftRx !== undefined) {
      // 読み直してから出す（窓を開いたときの件数で数えない）。読めなければ件数は null になり、確かめられなかったことを出す
      void leftRx.reread().then(() => {
        if (alive.current) setLeftRxAfter({ created })
      })
    }
    setHistory((h) => (h?.diseaseId === result.diseaseId ? null : h))
    await loadList()
    if (!alive.current) return
    focusOn(`${uid}-done`)
  }

  /** 取消の要求。窓から送るとき（c あり）と、結果が分からないまま閉じた後に面D1 から送り直すとき（c なし）がある。 */
  const postCancel = async (diseaseId: string, body: CancelBody, displayName: string, created: CreatedIn | null, c: CancelState | null) => {
    if (cancelSending.current) return
    cancelSending.current = true
    if (c !== null) setCancel({ ...c, phase: 'sending', sentBody: body, reasonError: null, causeError: null, conflict: null })
    const unknown = () => {
      if (c !== null) setCancel({ ...c, phase: 'unknown', sentBody: body, reasonError: null, causeError: null, conflict: null })
    }
    const closeWith = () => {
      cancelSeq.current += 1
      setCancel(null)
      setPendingCancel(null)
    }
    try {
      const r = await cancelDisease(diseaseId, body)
      if (!alive.current) return
      if (r.ok) {
        await onCancelled(r.value, displayName, created)
        return
      }
      const p = r.problem
      if (p.status === 503 || p.type === 'commit-outcome-unknown') {
        unknown()
        return
      }
      switch (p.type) {
        case 'disease-version-conflict': {
          // 今の版を読み直す。区分・理由は残し、確かめのチェックは外す（新しい版の内容で確かめ直す。14.10）
          if (c === null) {
            closeWith()
            setCancelNotice(conflictClosedText)
            await loadList()
            focusOn(`${uid}-notice`)
            return
          }
          const n = typeof p.body.currentVersionNumber === 'number' ? p.body.currentVersionNumber : null
          setCancel({ ...c, phase: 'input', sentBody: null, requestId: newRequestId(), acks: { older: false, noAddable: false }, conflict: { currentVersionNumber: n }, reasonError: null, causeError: null })
          void loadList()
          await readPreview(diseaseId)
          return
        }
        case 'disease-already-cancelled':
          closeWith()
          setCancelNotice(alreadyCancelledText)
          await loadList()
          focusOn(`${uid}-notice`)
          return
        case 'encounter-cancelled':
          closeWith()
          setCancelledBlock(true)
          focusOn(headingId)
          return
        case 'disease-context-mismatch':
          closeWith()
          setPanelBlock(cancelMismatchText)
          focusOn(`${uid}-block`)
          return
        case 'request-id-reused':
          closeWith()
          setCancelNotice('同じ操作が別の内容で送られています。画面を読み直してください。')
          focusOn(`${uid}-notice`)
          return
      }
      if (p.status === 400 && c !== null) {
        const causeBad = 'cause' in p.errors || p.type === 'cancel-cause-invalid'
        setCancel({
          ...c,
          phase: 'input',
          sentBody: null,
          requestId: newRequestId(),
          causeError: causeBad ? (p.errors.cause ?? '区分を選んでください。') : null,
          reasonError: causeBad ? null : (p.errors.reason ?? '理由を1〜500文字で書いてください（空白だけは入れられません）。'),
        })
        window.setTimeout(() => {
          const sel = causeBad ? '[role="dialog"] input[type="radio"]' : '[role="dialog"] textarea'
          document.querySelector<HTMLElement>(sel)?.focus()
        }, 0)
        return
      }
      if (p.status === 404) {
        closeWith()
        setCancelNotice(previewNotFoundText)
        focusOn(`${uid}-notice`)
        return
      }
      closeWith()
      setCancelNotice('取消にできませんでした。取消にはしていません。時間をおいて、もう一度やり直してください。')
      focusOn(`${uid}-notice`)
    } catch (error) {
      if (!alive.current) return
      if (error instanceof NetworkError) {
        unknown()
        return
      }
      const text = failure(error, '取消にできませんでした')
      closeWith()
      if (text !== '') {
        setCancelNotice(`${text}（取消にはしていません）`)
        focusOn(`${uid}-notice`)
      }
    } finally {
      cancelSending.current = false
    }
  }

  /** 窓D5 の送る操作（Enter では送らない。押せない理由があれば送らない）。 */
  const sendCancel = () => {
    const c = cancel
    if (c === null || c.phase === 'sending') return
    if (c.phase === 'unknown' && c.sentBody !== null) {
      void postCancel(c.diseaseId, c.sentBody, c.preview.phase === 'ok' ? c.preview.data.disease.displayName : '', createdOf(c), c)
      return
    }
    if (c.preview.phase !== 'ok') return
    const data = c.preview.data
    const need = requiredAcks(data, clinicToday())
    const missing = (need.older && !c.acks.older ? 1 : 0) + (need.noAddable && !c.acks.noAddable ? 1 : 0)
    if (c.cause === null || cancelBlockers({ cause: c.cause, reason: c.reason, missingAcks: missing }) !== null) return
    const body: CancelBody = { requestId: c.requestId, patientId: patient.patientId, encounterId, versionId: data.disease.versionId, cause: c.cause, reason: trimName(c.reason) }
    void postCancel(c.diseaseId, body, data.disease.displayName, createdOf(c), c)
  }

  /** 画面X の受付の見出しの文から、診療科と担当医を取り出す（窓D5 の受付の行。日付と時刻は取消の前の読みの値を使う）。 */
  const lineParts = encounterLine.split('　')
  const department = lineParts[1] ?? ''
  const physician = lineParts[2] ?? ''

  const statusLine = (() => {
    if (panelBlock !== null)
      return (
        <Notice kind="error">
          <span id={`${uid}-block`} tabIndex={-1}>
            <ReopenText>{panelBlock}</ReopenText>
          </span>
        </Notice>
      )
    if (cancelled) return <Notice kind="warning"><ReopenText>この受付は取り消されています。受付一覧を読み直してください。</ReopenText></Notice>
    if (finished)
      return (
        <p>
          <span>記録を確定した後の受付では、病名を付けたり変えたりできません。</span>
          <span>取り違えて付けた病名は、［取消にする］で取り消せます。</span>
        </p>
      )
    if (encounterStatus === 'accepted') return <p>記録の面で［診察を始める］を押すと、病名を付けたり変えたりできます。</p>
    return null
  })()

  const patientHeading = (
    <>
      患者ID <PatientNumber value={patient.patientNumber} />　{patient.name} さんの病名（今の版）
    </>
  )

  const sorted = sortRows(rows)
  const unknownSentence = '病名を確定できたかどうか分かっていません。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には付きません）。'

  const leftRxNotice = leftRx === undefined || leftRxAfter === null ? null : leftRx.counts === null ? leftRxUnread : leftRxText(leftRx.counts)

  const cancelledRows = list.phase === 'ok' ? list.data.cancelled : []
  const old = stale || rereadFailedAt !== null
  const readAtText = lastReadAt === null ? '' : formatTime(lastReadAt)

  return (
    <div className={styles.panel}>
      {statusLine}
      {message !== null && <Notice kind="error"><ReopenText>{message}</ReopenText></Notice>}
      {pending !== null && (
        <Notice kind="warning">
          {unknownSentence}{' '}
          <Button variant="heavy" onClick={() => void send(pending)}>
            確定されたか確かめる
          </Button>
        </Notice>
      )}
      {pendingCancel !== null && (
        <Notice kind="warning">
          <span>{cancelUnknownText}</span>{' '}
          <Button id={`${uid}-cancel-retry`} variant="heavy" onClick={() => void postCancel(pendingCancel.diseaseId, pendingCancel.body, pendingCancel.displayName, pendingCancel.created, null)}>
            取消にできたか確かめる
          </Button>
        </Notice>
      )}
      {cancelNotice !== null && (
        <Notice kind="warning">
          <span id={`${uid}-notice`} tabIndex={-1}>
            <ReopenText>{cancelNotice}</ReopenText>
          </span>
        </Notice>
      )}
      {(cancelDone !== null || mixupNotice || leftRxNotice !== null) && (
        <div className={styles.after}>
          {/* 完了の知らせは共通部品の Notice（完了。UI-6-9）。フォーカスは知らせの文に置く（14.4。PR #934 の画面 M1） */}
          {cancelDone !== null && (
            <Notice kind="done">
              <span id={`${uid}-done`} tabIndex={-1}>
                {cancelDone}
              </span>
            </Notice>
          )}
          {mixupNotice && <Notice kind="warning">{mixupText}</Notice>}
          {leftRxNotice !== null && leftRx !== undefined && (
            <Notice kind="warning">
              <p>
                {leftRxNotice}
                {leftRxAfter?.created?.here === false && `（病名が付いた ${formatDay(leftRxAfter.created.serviceDate)} の受付の処方は、ここでは確かめていません）`}
              </p>
              <Button onClick={leftRx.onOpen}>処方の面を開く</Button>
            </Notice>
          )}
        </div>
      )}
      <section aria-label="病名の一覧" className={list.phase === 'ok' && old ? styles.stale : undefined}>
        <div className={styles.listHead}>
          <h3 id={headingId} tabIndex={-1}>
            {patientHeading}{' '}
            {showEntries && (
              <Button className={styles.small} disabled={!canOperate} onClick={() => openForm('add', null)} id="disease-add">
                病名を付ける
              </Button>
            )}
          </h3>
          {list.phase === 'ok' && lastReadAt !== null && (
            <p className={styles.fresh}>
              <span>{readAtText} 時点</span>
              {old && <Mark kind="caution">古い表示</Mark>}
              <Button className={styles.small} variant={old ? 'primary' : 'normal'} onClick={() => void loadList()}>
                読み直す
              </Button>
            </p>
          )}
        </div>
        {list.phase === 'ok' && lastReadAt !== null && rereadFailedAt !== null && <Notice kind="error">{rereadFailedText(formatTime(rereadFailedAt), readAtText)}</Notice>}
        {list.phase === 'ok' && lastReadAt !== null && rereadFailedAt === null && stale && <Notice kind="warning">{staleText(readAtText)}</Notice>}
        {list.phase === 'loading' && <p role="status">病名を読み込んでいます…</p>}
        {list.phase === 'failed' && (
          <Notice kind="error">
            病名を読み込めませんでした。［読み直す］を押してください。{' '}
            <Button className={styles.small} onClick={() => void loadList()}>
              読み直す
            </Button>
          </Notice>
        )}
        {list.phase === 'ok' && rows.length === 0 && (
          <p>
            患者ID <PatientNumber value={patient.patientNumber} /> <span>{patient.name}</span> さんの病名はまだありません。
          </p>
        )}
        {list.phase === 'ok' && rows.length > 0 && (
          <>
            <DiseaseTable
              caption={`継続中（${sorted.open.length}件）`}
              emptyText="継続中の病名はありません"
              rows={sorted.open}
              done={done}
              actions={showEntries}
              canOperate={canOperate}
              showCancel={!cancelled}
              canCancel={canCancel}
              cancelButtonId={cancelButtonId}
              onOpen={openForm}
              onCancel={openCancel}
              onHistory={(r) => void openHistory(r.diseaseId, r.displayName + (r.primary ? '（主病）' : ''))}
            />
            <p>
              転帰済み（{sorted.closed.length}件）{' '}
              {sorted.closed.length > 0 && (
                <Button variant="quiet" aria-expanded={showClosed} onClick={() => setShowClosed((s) => !s)}>
                  {showClosed ? '畳む' : '表示する'}
                </Button>
              )}
            </p>
            {showClosed && sorted.closed.length > 0 && (
              <DiseaseTable
                caption={`転帰済み（${sorted.closed.length}件）`}
                captionHidden
                emptyText="転帰済みの病名はありません"
                rows={sorted.closed}
                done={done}
                actions={showEntries}
                canOperate={canOperate}
                showCancel={!cancelled}
                canCancel={canCancel}
                cancelButtonId={cancelButtonId}
                onOpen={openForm}
                onCancel={openCancel}
                onHistory={(r) => void openHistory(r.diseaseId, r.displayName + (r.primary ? '（主病）' : ''))}
              />
            )}
            <p>病名の一覧：{masterLine(rows)}</p>
          </>
        )}
        {cancelledRows.length > 0 && (
          <CancelledGroup
            rows={cancelledRows}
            open={showCancelled}
            onToggle={() => setShowCancelled((s) => !s)}
            onHistory={(r) => void openHistory(r.diseaseId, `${r.displayName}（取消）`)}
          />
        )}
      </section>

      {history !== null && <HistorySection history={history} onClose={() => setHistory(null)} />}

      {cancel !== null && (
        <CancelDialog
          state={cancel}
          patient={patient}
          department={department}
          physician={physician}
          statusLabels={statusLabels}
          today={clinicToday()}
          onChange={(patch) => setCancel((c) => (c === null || c.phase !== 'input' ? c : { ...c, ...patch, ...('reason' in patch ? { reasonError: null } : {}), ...('cause' in patch ? { causeError: null } : {}) }))}
          onCancel={closeCancel}
          onSend={sendCancel}
          onReread={() => void readPreview(cancel.diseaseId)}
        />
      )}

      {form !== null && (
        <FormSection
          form={form}
          rows={rows}
          serviceDate={serviceDate}
          headingId={formHeadingId}
          sectionRef={formRef}
          confirmButtonRef={confirmButtonRef}
          reasonRef={reasonRef}
          readOnly={pending !== null || confirm?.phase === 'unknown' || panelBlock !== null || !canOperateForm(encounterStatus, finished, cancelled)}
          masterNotLoaded={masterNotLoaded}
          onChange={(f) => setForm(f)}
          onConfirm={() => openConfirm(form)}
          onClose={closeForm}
          onRedo={(e) => redoOnCurrent(form, e)}
          onDiscard={() => setCloseAsk(() => () => setForm(null))}
        />
      )}

      {confirm !== null && (
        <ConfirmDialog
          confirm={confirm}
          rows={rows}
          patient={patient}
          encounterLine={encounterLine}
          onAck={(id, checked) => setConfirm({ ...confirm, acks: checked ? [...confirm.acks.filter((a) => a !== id), id] : confirm.acks.filter((a) => a !== id) })}
          onCancel={() => cancelConfirm(confirm)}
          onSend={() => void send(confirm)}
          onReload={() => void loadList()}
        />
      )}

      {closeAsk !== null && (
        <CloseAskDialog
          onKeep={() => setCloseAsk(null)}
          onClose={() => {
            const go = closeAsk
            setCloseAsk(null)
            go()
          }}
        />
      )}
    </div>
  )
}

function canOperateForm(status: EncounterStatus, finished: boolean, cancelled: boolean): boolean {
  return status === 'in_examination' && !finished && !cancelled
}

/** 一覧の下の、使っているマスタの出典と版（REQ-401 の6）。 */
function masterLine(rows: readonly DiseaseVersion[]): string {
  const names = new Set<string>()
  for (const r of rows) {
    if (r.name.coded && r.name.source !== null) names.add(`${r.name.source} 病名 ${r.name.version ?? ''}`.trim())
    for (const m of r.modifiers) if (m.source !== null) names.add(`${m.source} 修飾語 ${m.version ?? ''}`.trim())
  }
  return names.size === 0 ? 'マスタの病名はありません' : Array.from(names).join('／')
}

function NameText({ v }: { v: DiseaseVersion }) {
  return <span className={v.name.coded ? undefined : styles.uncoded}>{v.displayName}</span>
}

/** 行の読み上げの名前。同じ名前の病名が並んでも（治ゆした後の再発、二重に付けた病名）、開始日と確定の日時で行を見分けられるようにする。 */
const rowLabelOf = (r: DiseaseVersion) =>
  [r.displayName, ...marksOf(r), `開始日 ${formatDay(r.startedOn)}`, ...(r.outcome === 'none' ? [] : [outcomeText(r)]), versionText(r), `確定 ${formatAt(r.finalizedAt)}`].join('　')

const outcomeText = (r: DiseaseVersion) => `${outcomeLabels[r.outcome]} ${formatDay(r.outcomeOn)}`

/**
 * 病名の表（4.1節）。指示の面は狭い（1920 の3列の器で約500px、1366 で約690px）ので、列は「病名」と「開始日」の2つにし、
 * 病名の列に、印と病名・転帰と版と確定・操作を上から並べる（#821。列を分けると、長い病名が1字ずつの縦書きに折れる）。
 */
function DiseaseTable({
  caption,
  captionHidden = false,
  emptyText,
  rows,
  done,
  actions,
  canOperate,
  showCancel,
  canCancel,
  cancelButtonId,
  onOpen,
  onCancel,
  onHistory,
}: {
  caption: string
  /** すぐ上に同じ見出しの文があるとき、表の名前を読み上げだけにする。 */
  captionHidden?: boolean
  emptyText: string
  rows: readonly DiseaseVersion[]
  done: { diseaseId: string; text: string } | null
  /** 付ける・変える操作（転帰・主病と疑い・訂正）を出すか。 */
  actions: boolean
  canOperate: boolean
  /** ［取消にする］を出すか（取消の受付では出さない。14.2）。 */
  showCancel: boolean
  canCancel: boolean
  cancelButtonId: (diseaseId: string) => string
  onOpen: (mode: Mode, row: DiseaseVersion) => void
  onCancel: (row: DiseaseVersion) => void
  onHistory: (row: DiseaseVersion) => void
}) {
  const nameCell = (r: DiseaseVersion) => (
    <div className={styles.row}>
      <div id={`disease-row-${r.diseaseId}`} tabIndex={-1} className={styles.nameLine}>
        {marksOf(r).length > 0 && (
          <>
            <Mark kind="neutral">{marksOf(r).join('・')}</Mark>{' '}
          </>
        )}
        <span className={styles.name}>
          <NameText v={r} />
        </span>
        {done?.diseaseId === r.diseaseId && (
          <>
            {' '}
            <strong role="status">{done.text}</strong>
          </>
        )}
      </div>
      <p className={styles.meta}>
        {/* 継続中の行は転帰を出さない（4.1節） */}
        {r.outcome !== 'none' && <strong>{outcomeText(r)}</strong>}
        <span>{versionText(r)}</span>
        <span>{`確定 ${staffName(r.finalizedBy)} ${formatAt(r.finalizedAt)}`}</span>
      </p>
      <div className={styles.rowActions}>
        {actions && (
          <>
            <Button className={styles.rowButton} disabled={!canOperate} onClick={() => onOpen('outcome', r)}>
              転帰を付ける
            </Button>
            {r.outcome === 'none' && (
              <Button className={styles.rowButton} disabled={!canOperate} onClick={() => onOpen('updated', r)}>
                主病・疑いを変える
              </Button>
            )}
            <Button variant="heavy" className={styles.rowButton} disabled={!canOperate} onClick={() => onOpen('corrected', r)}>
              訂正する
            </Button>
          </>
        )}
        {/* 版の履歴は第1版の行からも開ける（取消の前に、付けた受付と版を確かめられるように。#930 の受入テスト 14.2・DC-V4） */}
        <Button className={styles.rowButton} onClick={() => onHistory(r)}>
          履歴を見る
        </Button>
        {/* 取消は、ほかの操作と離して行の終わり（右の端）に置く（14.2、UI-2-6） */}
        {showCancel && (
          <>
            <span className={styles.rowGap} />
            <Button variant="heavy" id={cancelButtonId(r.diseaseId)} className={`${styles.rowButton} ${styles.cancelEntry}`} disabled={!canCancel} onClick={() => onCancel(r)}>
              取消にする
            </Button>
          </>
        )}
      </div>
    </div>
  )
  return (
    <div className={styles.tableArea}>
      <Table
        caption={caption}
        captionHidden={captionHidden}
        columns={[
          { key: 'name', header: '病名', cell: nameCell },
          { key: 'startedOn', header: '開始日', noWrap: true, cell: (r) => formatDay(r.startedOn) },
        ]}
        rows={rows}
        rowKey={(r) => r.diseaseId}
        rowLabel={rowLabelOf}
        emptyText={emptyText}
      />
    </div>
  )
}

/** 取消の段（14.5）。既定で畳み、件数と「今の病名ではない」ことは畳んだままでも見せる。取消した病名は打ち消し線を使わず、取消の印と地の色で見分ける（HZ-121）。 */
function CancelledGroup({ rows, open, onToggle, onHistory }: { rows: readonly CancelledDisease[]; open: boolean; onToggle: () => void; onHistory: (row: CancelledDisease) => void }) {
  return (
    <div className={styles.cancelled}>
      <p className={styles.cancelledHead}>
        <span>取消（{rows.length}件）</span>
        <Button variant="quiet" aria-expanded={open} onClick={onToggle}>
          {open ? '隠す' : '表示する'}
        </Button>
        <span>取消した病名は今の病名ではありません。</span>
      </p>
      {open && (
        <ul className={styles.cancelledList}>
          {rows.map((r) => (
            <li key={r.diseaseId} className={styles.cancelledItem}>
              <div className={styles.cancelledLine}>
                <StateLabel kind="voided">取消</StateLabel>
                <span className={styles.cancelledName}>{r.displayName}</span>
                <span>{`開始日 ${formatDay(r.startedOn)}　最後の版：第${r.versionNumber}版`}</span>
                <Button variant="quiet" onClick={() => onHistory(r)}>
                  履歴を見る
                </Button>
              </div>
              <CancellationLines c={r.cancellation} />
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

/** 取消した医師・日時・区分と理由の全文（取消の段と、段D3 の取消の帯）。 */
function CancellationLines({ c, withVersion = false }: { c: Cancellation; withVersion?: boolean }) {
  return (
    <>
      <p className={styles.cancelledMeta}>
        {`取消：${staffName(c.cancelledBy)}　${formatAt(c.cancelledAt)}　区分：${causeLabels[c.cause]}${withVersion ? `　取り消したときの版：第${c.cancelledVersionNumber}版` : ''}`}
      </p>
      <p className={styles.cancelledReason}>{`理由：${c.reason}`}</p>
    </>
  )
}

function versionStateText(versions: readonly DiseaseHistory['versions'][number][], index: number, cancellation: Cancellation | null): string {
  const next = versions.find((v) => v.versionNumber === versions[index].versionNumber + 1)
  if (next === undefined) return cancellation !== null && cancellation.cancelledVersionNumber === versions[index].versionNumber ? '取消' : '今の版'
  return next.changeKind === 'corrected' ? `訂正済み（第${next.versionNumber}版に置き換え）` : `置き換え済み（第${next.versionNumber}版）`
}

function contentText(v: DiseaseVersion, prev: DiseaseVersion | undefined): ReactNode {
  const mark = (changed: boolean) => (changed ? '【変更】' : '')
  const nameChanged = prev !== undefined && prev.displayName !== v.displayName
  const parts: ReactNode[] = [
    <span key="n">
      <NameText v={v} />
      {!v.name.coded && `（${uncodedMark}）`}
      {v.name.coded && `（${v.name.claimCode}　${v.name.source ?? ''} 病名 ${v.name.version ?? ''}）`}
      {mark(nameChanged)}
    </span>,
  ]
  const flags = [v.primary ? '主病' : '', v.suspected ? '疑い' : ''].filter((x) => x !== '').join('・')
  const flagsChanged = prev !== undefined && (prev.primary !== v.primary || prev.suspected !== v.suspected)
  parts.push(<span key="f">　{flags === '' ? '主病・疑いなし' : flags}{mark(flagsChanged)}</span>)
  parts.push(<span key="s">　開始日 {formatDay(v.startedOn)}{mark(prev !== undefined && prev.startedOn !== v.startedOn)}</span>)
  const outcomeChanged = prev !== undefined && (prev.outcome !== v.outcome || prev.outcomeOn !== v.outcomeOn)
  parts.push(<span key="o">　転帰：{outcomeLabels[v.outcome]}{v.outcome === 'none' ? '' : ` ${formatDay(v.outcomeOn)}`}{mark(outcomeChanged)}</span>)
  return parts
}

/** 段D3：版の履歴（4.2節）。行からは操作の入口を出さない（DU-1）。 */
function HistorySection({ history, onClose }: { history: HistoryView; onClose: () => void }) {
  const view = history.view
  return (
    <section aria-label="病名の版の履歴">
      <h3>
        {history.title}の版（新しい順）{' '}
        <Button className={styles.small} onClick={onClose}>
          閉じる
        </Button>
      </h3>
      {view.phase === 'loading' && <p role="status">版の履歴を読み込んでいます…</p>}
      {view.phase === 'failed' && <Notice kind="error">版の履歴を読み込めませんでした。</Notice>}
      {view.phase === 'ok' && view.data.cancellation !== null && (
        <div className={styles.cancelBand}>
          <p>
            <StateLabel kind="voided">取消</StateLabel> <strong>この病名は取消にされています。今の病名ではありません。</strong>
          </p>
          <CancellationLines c={view.data.cancellation} withVersion />
        </div>
      )}
      {view.phase === 'ok' && (
        <div className={styles.historyTable}>
          <Table
            caption="病名の版"
            captionHidden
            columns={[
              { key: 'number', header: '版', noWrap: true, cell: ({ v }) => `第${v.versionNumber}版` },
              { key: 'state', header: '状態', cell: ({ i }) => <span className={styles.shortCell}>{versionStateText(view.data.versions, i, view.data.cancellation)}</span> },
              { key: 'change', header: '変わり方', cell: ({ v }) => <span className={styles.shortCell}>{`${changeKindLabels[v.changeKind]}${v.changeKind === 'corrected' ? ` 理由：「${v.correctionReason ?? ''}」` : ''}`}</span> },
              { key: 'content', header: '内容（変わった項目に「変更」）', cell: ({ v, i }) => contentText(v, view.data.versions[i - 1]) },
              { key: 'finalized', header: '確定', cell: ({ v }) => <span className={styles.dateCell}>{`${staffName(v.finalizedBy)} ${formatAt(v.finalizedAt)}`}</span> },
            ]}
            rows={view.data.versions.map((v, i) => ({ v, i })).reverse()}
            rowKey={({ v }) => v.versionId}
            rowLabel={({ v }) => `第${v.versionNumber}版　${changeKindLabels[v.changeKind]}　確定 ${formatAt(v.finalizedAt)}`}
            emptyText="版がありません"
          />
        </div>
      )}
    </section>
  )
}

const ruleSentence = '病名・開始日を変えるのは、誤りを直すとき（訂正）だけです。病名が変わった（疑いから別の病名になった、など）ときは、前の病名に転帰「中止」を付けて、新しい病名を付けてください。'

/** 段D2：入力の段（5節）。入口ごとに変えられる欄だけを出す。 */
function FormSection({
  form,
  rows,
  serviceDate,
  headingId,
  sectionRef,
  confirmButtonRef,
  reasonRef,
  readOnly,
  masterNotLoaded,
  onChange,
  onConfirm,
  onClose,
  onRedo,
  onDiscard,
}: {
  form: Form
  rows: readonly DiseaseVersion[]
  serviceDate: string
  headingId: string
  sectionRef: React.RefObject<HTMLElement | null>
  confirmButtonRef: React.RefObject<HTMLButtonElement | null>
  reasonRef: React.RefObject<HTMLTextAreaElement | null>
  readOnly: boolean
  masterNotLoaded: boolean
  onChange: (f: Form) => void
  onConfirm: () => void
  onClose: () => void
  onRedo: (e: React.MouseEvent) => void
  onDiscard: () => void
}) {
  const f = form
  const t = f.target
  const changed = changedFields(f)
  const editName = f.mode === 'add' || f.mode === 'corrected'
  const editFlags = f.mode !== 'outcome'
  const editOutcome = f.mode === 'outcome' || f.mode === 'corrected'
  const blockers = blockersOf(f, serviceDate)
  const overlaps = overlapsOf(f, rows)
  const changeMark = (field: string) => (f.mode !== 'add' && changed.has(field) ? <strong>　変更</strong> : null)
  const set = (patch: Partial<Form>) => onChange({ ...f, ...patch, errors: {} })
  const nameErr = f.nameError !== null && f.nameError.key === nameKey(f.name) ? f.nameError.text : null
  const preview = f.name === null ? null : previewDisplayName(f.name.kind === 'coded' ? { coded: true, name: f.name.name } : { coded: false, name: f.name.text }, f.modifiers)
  const overlapNotice =
    overlaps.length > 0 ? (
      <Notice kind="warning">
        継続中の同じ病名があります：{overlaps.map((o) => `${o.displayName}（開始日 ${formatDay(o.startedOn)}）`).join('、')}
      </Notice>
    ) : null
  const reopening = t !== null && t.outcome !== 'none' && f.outcome === 'none'
  return (
    <section ref={sectionRef} tabIndex={-1} aria-labelledby={headingId} className={styles.form}>
      <h3 id={headingId}>
        {modeTitles[f.mode]}
        {t !== null && `：${t.displayName}（第${t.versionNumber}版）`}
      </h3>
      <p>確定するまで保存されません。</p>
      {f.mode !== 'add' && <p>{ruleSentence}</p>}
      {readOnly && <p>この入力は読むだけです（選択・コピーはできます）。</p>}
      {f.conflict !== null && (
        <Notice kind="warning">
          この病名は、別の画面で変えられています（今は第{f.conflict.currentVersionNumber ?? '?'}版）。入力は残っています。{' '}
          <Button disabled={readOnly} onClick={onRedo}>
            今の版をもとにやり直す
          </Button>{' '}
          <Button onClick={onDiscard}>入力を捨てる</Button>
        </Notice>
      )}
      {f.errors.form !== undefined && <Notice kind="error">{f.errors.form}</Notice>}

      {editName ? (
        <div>
          <NamePicker
            areaId={`${headingId}-name`}
            value={f.name}
            typed={f.typed}
            readOnly={readOnly}
            masterNotLoaded={masterNotLoaded}
            onType={(typed) => onChange({ ...f, typed })}
            onPick={(n) => onChange({ ...f, name: n, typed: null, errors: {} })}
          />
          {changeMark('name')}
          {f.name?.kind === 'uncoded' && (
            <>
              {' '}
              <strong className={styles.markText}>{uncodedMark}</strong>{' '}
              <Button className={styles.small} disabled={readOnly} onClick={() => set({ name: null, typed: null })}>
                マスタから選び直す
              </Button>
            </>
          )}
          {f.name?.kind === 'coded' && (
            <small>
              　傷病名コード {f.name.claimCode}　{f.name.source ?? ''} {f.name.version ?? ''}
            </small>
          )}
          {masterNotLoaded && <p>病名のマスタが読み込まれていません。マスタにない病名として付けることはできます。</p>}
          {nameErr !== null && <Notice kind="error">{nameErr}</Notice>}
          {(f.mode === 'add' || changed.has('name')) && overlapNotice}
          <ModifierEditor form={f} readOnly={readOnly} onChange={(modifiers) => set({ modifiers })} />
          {changeMark('modifiers')}
          {preview !== null && <p>表示名の見込み：{preview}</p>}
        </div>
      ) : (
        <p>
          病名：{t?.displayName}
          {t !== null && !t.name.coded && <strong className={styles.markText}>　{uncodedMark}</strong>}
        </p>
      )}

      {editName ? (
        <div className={styles.dateRow}>
          <div id={`${headingId}-started`}>
            <DateField label="開始日" required value={f.startedOn} readOnly={readOnly} onChange={(startedOn) => set({ startedOn })} />
          </div>
          <div className={styles.dateNote}>
            {f.mode === 'add' && parseDateInput(f.startedOn) === serviceDate && '（受付の診療日を入れてあります）'}
            {changeMark('startedOn')}
            {f.errors.startedOn !== undefined && <Notice kind="error">{f.errors.startedOn}</Notice>}
          </div>
        </div>
      ) : (
        <p>開始日：{formatDay(t?.startedOn ?? null)}</p>
      )}

      {editFlags ? (
        <p>
          <label>
            <input type="checkbox" checked={f.suspected} disabled={readOnly} onChange={(e) => set({ suspected: e.target.checked })} />
            疑い
          </label>
          {changeMark('suspected')}{' '}
          <label>
            <input type="checkbox" checked={f.primary} disabled={readOnly} onChange={(e) => set({ primary: e.target.checked })} />
            主病
          </label>
          {changeMark('primary')}
        </p>
      ) : (
        <p>
          疑い：{t?.suspected === true ? 'あり' : 'なし'}　主病：{t?.primary === true ? 'はい' : 'いいえ'}
        </p>
      )}

      {editOutcome && (
        <div className={styles.dateRow}>
          <SelectField label="転帰" value={f.outcome} disabled={readOnly} onChange={(e) => set({ outcome: e.target.value as Outcome })}>
            {outcomeOrder.map((o) => (
              <option key={o} value={o}>
                {outcomeLabels[o]}
              </option>
            ))}
          </SelectField>
          {f.outcome !== 'none' && (
            <div id={`${headingId}-outcomeOn`}>
              <DateField label="転帰日" required value={f.outcomeOn} readOnly={readOnly} onChange={(outcomeOn) => set({ outcomeOn })} />
            </div>
          )}
          <div className={styles.dateNote}>
            {changeMark('outcome')}
            {f.errors.outcomeOn !== undefined && <Notice kind="error">{f.errors.outcomeOn}</Notice>}
            {reopening && overlapNotice}
          </div>
        </div>
      )}
      <p>
        <small>開始日・転帰日は受付の診療日（{formatDay(serviceDate)}）以前。転帰日は開始日以降。</small>
      </p>

      {f.mode === 'corrected' && (
        <TextArea
          ref={reasonRef}
          label="訂正の理由"
          hint="訂正を確定するには理由が要ります（何を、なぜ直したか）。500文字まで。"
          fill
          rows={2}
          maxLength={500}
          value={f.reason}
          error={f.errors.reason}
          readOnly={readOnly}
          onChange={(e) => set({ reason: e.target.value })}
        />
      )}

      <p>確定できない理由：{blockers.length === 0 ? 'なし' : blockers.join('／')}</p>
      <DialogActions
        cancel={
          <Button disabled={readOnly && f.conflict === null} onClick={onClose}>
            閉じる
          </Button>
        }
        action={
          <Button variant="heavy" ref={confirmButtonRef} disabled={readOnly || blockers.length > 0} onClick={onConfirm}>
            内容を確かめて確定する
          </Button>
        }
      />
    </section>
  )
}

/** 病名の検索の答え。q は探した文字（今の欄の文字と違えば出さない）。failed は探せなかった（「該当なし」と書かない）。 */
type NameSearch = { readonly q: string; readonly items: readonly MasterDisease[]; readonly failed: boolean }

/**
 * 病名を探す入力つきの一覧（5.1節）。マスタにない病名は、候補の最後の明示の行を選んだときだけ付ける（HZ-128）。
 * 打った文字（typed）は段D2 の入力が持つ：候補から選んでいない文字が残る間、確定へ進む操作を止めるため（#1475）。
 */
function NamePicker({
  areaId,
  value,
  typed,
  readOnly,
  masterNotLoaded,
  onType,
  onPick,
}: {
  /** 欄と候補を囲む枠の id（段を開いたときに、中の欄へフォーカスを置くため）。 */
  areaId: string
  value: PickedName | null
  typed: string | null
  readOnly: boolean
  masterNotLoaded: boolean
  onType: (typed: string | null) => void
  onPick: (n: PickedName) => void
}) {
  const [options, setOptions] = useState<NameSearch | null>(null)
  /** 選んでいる候補（-1 は選んでいない。候補が0件のまま Enter を押しても何も付かない）。 */
  const [active, setActive] = useState(-1)
  const seq = useRef(0)
  const inputRef = useRef<HTMLInputElement>(null)
  const listId = useId()
  const noticeId = useId()
  const text = typed ?? nameText(value)
  const q = typed === null ? '' : trimName(typed)
  useEffect(() => {
    // 前の文字の検索の答えは、欄の文字が替わった時点で使わない
    const mine = ++seq.current
    if (q === '') return
    const timer = window.setTimeout(() => {
      if (masterNotLoaded) {
        setOptions({ q, items: [], failed: false })
        setActive(-1)
        return
      }
      const answer = (items: readonly MasterDisease[] | null) => {
        if (mine !== seq.current) return
        setOptions({ q, items: items ?? [], failed: items === null })
        setActive(items !== null && items.length > 0 ? 0 : -1)
      }
      void searchDiseaseMaster(q)
        .then((r) => answer(r.ok ? r.value : null))
        .catch(() => answer(null))
    }, 200)
    return () => window.clearTimeout(timer)
  }, [q, masterNotLoaded])
  // 今の入力に対する候補だけを出す（遅れて届いた別の入力の候補を出さない）。
  const shown = q !== '' && options !== null && options.q === q ? options : null
  const count = shown === null ? 0 : shown.items.length + 1
  const open = shown !== null
  const unpicked = isUnpicked(typed, nameText(value))
  useShowPick(inputRef, shown, active, unpicked)
  const pick = (index: number) => {
    // 候補を出したまま読むだけになったら選べない（確定の結果が分からない間など。処方の薬の欄の #1460 と同じ）
    if (shown === null || readOnly) return
    if (index === shown.items.length) {
      onPick({ kind: 'uncoded', text: q })
    } else {
      const d = shown.items[index]
      if (d === undefined) return
      onPick({ kind: 'coded', releaseId: d.releaseId, code: d.code, name: d.name, claimCode: d.claimCode, source: d.source, version: d.version })
    }
    setOptions(null)
    setActive(-1)
  }
  /** 打った文字を捨てて、選んでいる病名（なければ空）に戻す。続けて打てるよう、フォーカスは病名の欄に置く。 */
  const restore = () => {
    if (readOnly) return
    onType(null)
    setOptions(null)
    setActive(-1)
    inputRef.current?.focus()
  }
  return (
    <div id={areaId} className={styles.picker}>
      <TextField
        label="病名"
        fill
        ref={inputRef}
        role="combobox"
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={open && active >= 0 ? `${listId}-opt-${active}` : undefined}
        describedBy={unpicked ? noticeId : undefined}
        value={text}
        readOnly={readOnly}
        className={value?.kind === 'uncoded' && typed === null ? `${styles.pickField} ${styles.uncoded}` : styles.pickField}
        onChange={(e) => {
          onType(e.target.value)
          setActive(-1)
        }}
        onKeyDown={(e) => {
          if (e.nativeEvent.isComposing) return
          if (e.key === 'Escape' && typed !== null) {
            e.stopPropagation()
            restore()
            return
          }
          if (!open) return
          if (e.key === 'ArrowDown') {
            e.preventDefault()
            setActive((a) => Math.min(a + 1, count - 1))
          } else if (e.key === 'ArrowUp') {
            e.preventDefault()
            setActive((a) => Math.max(a - 1, 0))
          } else if (e.key === 'Enter') {
            e.preventDefault()
            if (active >= 0) pick(active)
          }
        }}
      />
      {shown !== null && (
        <PickOptions id={listId}>
          {shown.items.length === 0 && <li>{shown.failed ? '病名を探せませんでした。もう一度打ち直してください' : '該当する病名はありません'}</li>}
          {shown.items.map((d, i) => (
            <li key={`${d.releaseId}:${d.code}`} id={`${listId}-opt-${i}`} role="option" aria-selected={i === active} aria-disabled={readOnly || undefined} onMouseDown={(e) => e.preventDefault()} onClick={() => pick(i)}>
              {d.name}　{d.claimCode}　{d.source} {d.version}
            </li>
          ))}
          <li id={`${listId}-opt-${shown.items.length}`} role="option" aria-selected={active === shown.items.length} aria-disabled={readOnly || undefined} onMouseDown={(e) => e.preventDefault()} onClick={() => pick(shown.items.length)}>
            「{q}」をマスタにない病名として付ける
          </li>
        </PickOptions>
      )}
      {unpicked && (
        <UnpickedNotice
          id={noticeId}
          text={
            value === null
              ? '候補から選んでいません。病名はまだ空です。'
              : `${q === '' ? '病名の欄が空です。' : '候補から選んでいません。'}今の病名は「${nameText(value)}」のままです。`
          }
          action={value === null ? '打った文字を消す' : '元の病名に戻す'}
          disabled={readOnly}
          onAction={restore}
        />
      )}
    </div>
  )
}

/** 修飾語の欄（5.1節）：探して足す。並びは足した順、↑↓ のボタンで並べ替える。 */
function ModifierEditor({ form, readOnly, onChange }: { form: Form; readOnly: boolean; onChange: (m: PickedModifier[]) => void }) {
  const [typed, setTyped] = useState('')
  const [options, setOptions] = useState<{ q: string; items: readonly MasterModifier[] } | null>(null)
  const [active, setActive] = useState(-1)
  const seq = useRef(0)
  const listId = useId()
  const q = trimName(typed)
  useEffect(() => {
    if (q === '') return
    const mine = ++seq.current
    const timer = window.setTimeout(() => {
      void searchModifierMaster(q)
        .then((r) => {
          if (mine !== seq.current) return
          setOptions({ q, items: r.ok ? r.value : [] })
          setActive(r.ok && r.value.length > 0 ? 0 : -1)
        })
        .catch(() => {
          if (mine === seq.current) setOptions({ q, items: [] })
        })
    }, 200)
    return () => window.clearTimeout(timer)
  }, [q])
  const shown = options !== null && options.q === q && q !== '' ? options : null
  const mods = form.modifiers
  const add = (m: MasterModifier) => {
    if (!mods.some((x) => x.code === m.code)) onChange([...mods, { releaseId: m.releaseId, code: m.code, name: m.name, position: m.position, claimCode: m.claimCode, source: m.source, version: m.version }])
    setTyped('')
    setOptions(null)
  }
  const listRef = useRef<HTMLOListElement>(null)
  const inputRef = useRef<HTMLInputElement>(null)
  useShowPick(inputRef, shown, active, false)
  const remove = (i: number, press: React.MouseEvent) => {
    // 次の修飾語がこの行の場所へ上がってくる。続けての押しで、その修飾語まで外さない（検査の［行を消す］と同じ。HZ-104。#821）
    if (press.detail === 0) holdRepressKey()
    else holdRepress(press)
    flushSync(() => onChange(mods.filter((_, j) => j !== i)))
    // 押した［外す］は行と一緒に消える：次の行の［外す］、なければ修飾語の検索の欄へ（UI-7-6）
    const next = listRef.current?.children[i]?.querySelector<HTMLElement>('[data-modifier-remove]') ?? inputRef.current
    next?.focus()
  }
  const move = (i: number, d: -1 | 1) => {
    const next = [...mods]
    const [x] = next.splice(i, 1)
    next.splice(i + d, 0, x)
    onChange(next)
  }
  return (
    <div>
      <span>修飾語：{mods.length === 0 && 'なし'}</span>
      <ol ref={listRef} className={styles.modifiers}>
        {mods.map((m, i) => {
          const err = form.modifierErrors.find((e) => e.key === modifierKey(m, i))
          return (
            <li key={`${m.releaseId}:${m.code}`}>
              {m.name}（{m.position === 'prefix' ? '接頭語' : '接尾語'}）{' '}
              <Button className={styles.small} aria-label={`${m.name}を上へ`} disabled={readOnly || i === 0} onClick={() => move(i, -1)}>
                ↑
              </Button>{' '}
              <Button className={styles.small} aria-label={`${m.name}を下へ`} disabled={readOnly || i === mods.length - 1} onClick={() => move(i, 1)}>
                ↓
              </Button>{' '}
              <Button className={styles.small} data-modifier-remove="" disabled={readOnly} onClick={(e) => remove(i, e)}>
                外す
              </Button>
              {err !== undefined && <Notice kind="error">{err.text}</Notice>}
            </li>
          )
        })}
      </ol>
      <div className={styles.picker}>
        <TextField
          label="修飾語を探す"
          labelBeside
          className={styles.searchField}
          ref={inputRef}
          role="combobox"
          aria-expanded={shown !== null}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={shown !== null && active >= 0 && active < shown.items.length ? `${listId}-opt-${active}` : undefined}
          value={typed}
          readOnly={readOnly}
          onChange={(e) => setTyped(e.target.value)}
          onKeyDown={(e) => {
            if (shown === null || shown.items.length === 0) return
            if (e.key === 'ArrowDown') {
              e.preventDefault()
              setActive((a) => Math.min(a + 1, shown.items.length - 1))
            } else if (e.key === 'ArrowUp') {
              e.preventDefault()
              setActive((a) => Math.max(a - 1, 0))
            } else if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
              e.preventDefault()
              const m = shown.items[active]
              if (m !== undefined) add(m)
            }
          }}
        />
        {shown !== null && (
          <PickOptions id={listId} full>
            {shown.items.length === 0 && <li>該当する修飾語はありません</li>}
            {shown.items.map((m, i) => (
              <li key={`${m.releaseId}:${m.code}`} id={`${listId}-opt-${i}`} role="option" aria-selected={i === active} onMouseDown={(e) => e.preventDefault()} onClick={() => add(m)}>
                {m.name}（{m.position === 'prefix' ? '接頭語' : '接尾語'}）　{m.claimCode}
              </li>
            ))}
          </PickOptions>
        )}
      </div>
    </div>
  )
}

function CloseAskDialog({ onKeep, onClose }: { onKeep: () => void; onClose: () => void }) {
  const keepRef = useRef<HTMLButtonElement>(null)
  return (
    <Dialog title="入れかけの病名を閉じますか" onCancel={onKeep} initialFocus={keepRef}>
      <p>入れかけの病名を閉じますか。入れた内容は消えます。</p>
      <DialogActions
        cancel={
          <Button variant="primary" ref={keepRef} onClick={onKeep}>
            閉じない
          </Button>
        }
        action={<Button onClick={onClose}>閉じる</Button>}
      />
    </Dialog>
  )
}

const yesNo = (v: boolean, yes: string, no: string) => (v ? yes : no)

/** 画面D4：確定の確かめ（6節）。4つの操作で同じ形。変えていない項目・偽の値も省かない。 */
function ConfirmDialog({
  confirm,
  rows,
  patient,
  encounterLine,
  onAck,
  onCancel,
  onSend,
  onReload,
}: {
  confirm: Confirm
  rows: readonly DiseaseVersion[]
  patient: PatientDetail
  encounterLine: string
  onAck: (id: string, checked: boolean) => void
  onCancel: () => void
  onSend: () => void
  onReload: () => void
}) {
  const f = confirm.form
  const t = f.target
  const sending = confirm.phase === 'sending'
  const unknown = confirm.phase === 'unknown'
  const changed = changedFields(f)
  const mark = (field: string) => (t !== null && changed.has(field) ? <strong>【変更】</strong> : null)
  const dupRows = confirm.duplicates.map((id) => ({ id, row: rows.find((r) => r.diseaseId === id) }))
  const missingRows = dupRows.some((d) => d.row === undefined)
  const unacked = dupRows.filter((d) => !confirm.acks.includes(d.id))
  const reasons = [...(missingRows ? ['重なる病名を読み込めませんでした。一覧を読み直してから確定してください'] : []), ...(unacked.length > 0 ? ['重なる病名を確かめていません'] : [])]
  const preview =
    f.name === null ? '' : previewDisplayName(f.name.kind === 'coded' ? { coded: true, name: f.name.name } : { coded: false, name: f.name.text }, f.modifiers)
  const nameDetail =
    f.name === null ? null : f.name.kind === 'coded' ? (
      <small>
        （傷病名コード {f.name.claimCode}　{f.name.source ?? ''} 病名 {f.name.version ?? ''}）
      </small>
    ) : (
      <>
        {' '}
        <strong className={styles.markText}>{uncodedMark}</strong>
        <br />
        <small>傷病名コードのない病名として送られます。</small>
      </>
    )
  const outcomeText = (o: Outcome, on: string | null) => (o === 'none' ? '継続' : `${outcomeLabels[o]} ${formatDay(on)}`)
  const modText = (mods: readonly { name: string; position: ModifierPosition }[]) =>
    mods.length === 0 ? 'なし' : mods.map((m) => `${m.name}（${m.position === 'prefix' ? '接頭語' : '接尾語'}）`).join('、')
  const nextNumber = t === null ? 1 : t.versionNumber + 1
  return (
    <Dialog title={modeTitles[f.mode]} onCancel={sending ? undefined : onCancel} focusTitle>
      <WindowPatient patient={patient} />
      <DialogContext>{encounterLine}</DialogContext>
      <p>確定すると書き換えられません。直すときは訂正（理由が要る）になります。この受付の会計連携で送られます。</p>
      <DialogBody label="確定する病名の内容">
        <table className={styles.confirmTable}>
          <thead>
            <tr>
              <th scope="col">項目</th>
              {t !== null && <th scope="col">今の版（第{t.versionNumber}版）</th>}
              <th scope="col">確定する内容（第{nextNumber}版）</th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <th scope="row">病名</th>
              {t !== null && (
                <td>
                  <NameText v={t} />
                  {!t.name.coded && <strong className={styles.markText}>　{uncodedMark}</strong>}
                  {t.name.coded && <small>（{t.name.source ?? ''} 病名 {t.name.version ?? ''}）</small>}
                </td>
              )}
              <td>
                <span className={f.name?.kind === 'uncoded' ? styles.uncoded : undefined}>{preview}</span>
                {mark('name')}
                {nameDetail}
              </td>
            </tr>
            <tr>
              <th scope="row">修飾語</th>
              {t !== null && <td>{modText(t.modifiers)}</td>}
              <td>
                {modText(f.modifiers)}
                {mark('modifiers')}
              </td>
            </tr>
            <tr>
              <th scope="row">開始日</th>
              {t !== null && <td>{formatDay(t.startedOn)}</td>}
              <td>
                {formatDay(f.startedOn)}
                {mark('startedOn')}
              </td>
            </tr>
            <tr>
              <th scope="row">疑い</th>
              {t !== null && <td>{yesNo(t.suspected, 'あり', 'なし')}</td>}
              <td>
                {yesNo(f.suspected, 'あり', 'なし')}
                {mark('suspected')}
              </td>
            </tr>
            <tr>
              <th scope="row">主病</th>
              {t !== null && <td>{yesNo(t.primary, 'はい', 'いいえ')}</td>}
              <td>
                {yesNo(f.primary, 'はい', 'いいえ')}
                {mark('primary')}
              </td>
            </tr>
            <tr>
              <th scope="row">転帰</th>
              {t !== null && <td>{outcomeText(t.outcome, t.outcomeOn)}</td>}
              <td>
                {outcomeText(f.outcome, f.outcome === 'none' ? null : f.outcomeOn)}
                {mark('outcome')}
              </td>
            </tr>
            {f.mode === 'corrected' && (
              <tr>
                <th scope="row">訂正の理由</th>
                {t !== null && <td />}
                <td>「{trimName(f.reason)}」</td>
              </tr>
            )}
          </tbody>
        </table>
        {dupRows.length > 0 && (
          <section aria-label="継続中の同じ病名">
            <h4 className={styles.dupTitle}>継続中の同じ病名があります</h4>
            {missingRows && (
              <p>
                重なる病名を読み込めませんでした。一覧を読み直してから確定してください。{' '}
                <Button className={styles.small} onClick={onReload}>
                  一覧を読み直す
                </Button>
              </p>
            )}
            <ul>
              {dupRows.flatMap(({ id, row }) =>
                row === undefined
                  ? []
                  : [
                      <li key={id}>
                        {[...marksOf(row)].join('・')} <NameText v={row} />　開始日 {formatDay(row.startedOn)}　第{row.versionNumber}版　確定 {staffName(row.finalizedBy)}{' '}
                        {formatAt(row.finalizedAt)}
                        {row.changedInThisEncounter && <strong>　この受付で確定</strong>}{' '}
                        <label>
                          <input type="checkbox" checked={confirm.acks.includes(id)} disabled={sending || unknown} onChange={(e) => onAck(id, e.target.checked)} />
                          この病名と重なることを確かめた
                        </label>
                      </li>,
                    ],
              )}
            </ul>
          </section>
        )}
      </DialogBody>
      <p>確定できない理由：{reasons.length === 0 ? 'なし' : reasons.join('／')}</p>
      {unknown && <Notice kind="warning">確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には付きません）。</Notice>}
      {sending && <p role="status">確定しています…</p>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          unknown ? (
            <Button variant="heavy" onClick={onSend}>
              確定されたか確かめる
            </Button>
          ) : (
            <Button variant="heavy" disabled={sending || reasons.length > 0} onClick={onSend}>
              確定する
            </Button>
          )
        }
      />
    </Dialog>
  )
}
