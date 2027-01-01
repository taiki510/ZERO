// X.指示「依頼」の面（docs/specs/lab-orders-and-nutrition-requests.md 14.6・14.7・14.8。見本 design/mocks/nr-exam.html・nr-confirm.html・nr-cancel.html・nr-states.html）。
// 医師が栄養指導の依頼を書いて確定し、管理栄養士が引き受けたかを見て、誤りは取消す。
// - 欄は空で始める。候補・例文・前の依頼からの写しを出さない（REQ-412 の4、HZ-513）。
// - 画面X は患者・受付を開くたびにこの面を作り直す。面が消えた後に届いた応答は、成功でも失敗でも捨てる（HZ-007・HZ-510）。
// - 一覧の応答は、先頭の encounterId・patientId を開いた受付・患者と照らしてから使う（ほかの受付で出した依頼の行も。LU-3）。
// - 取消には、行の値（依頼を出した受付の encounterId と versionId）を送る（HZ-533）。
// - 照合の 409（nutrition-request-context-mismatch）を受けたら、入力を残して読むだけにし、自動の保存も止める（LU-4）。
import { ReopenText } from '../records/ReopenText'
import { useCallback, useContext, useEffect, useId, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { parseStaff, ForbiddenError, type PatientDetail, type Problem, type StaffRef } from '../patients/api'
import type { LinkedRecords } from '../nutritionRecords/api'
import { ReadStateLabel } from '../nutritionRecords/RecordParts'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import type { EncounterStatus } from '../reception/api'
import { formatServiceDate } from '../reception/format'
import { finishedNotRevertableText } from '../reception/revertText'
import { dialogIsOpen, focusIsLost, notProceeded, useReveal, useWindowGate } from '../shell/leaving'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDateTime, formatTime, Notice, PatientNumber, StateLabel, TextArea, ZeroLook, type NoticeKind } from '../ui'
import {
  cancelRequest,
  createRequest,
  discardRequest,
  fetchEncounterRequests,
  finalizeRequest,
  recordStateOf,
  saveRequest,
  type Acceptance,
  type CancelCause,
  type CancelledRequest,
  type EarlierRequest,
  type EncounterNutritionRequests,
  type FinalizedRequest,
  type RequestText,
} from './api'
import styles from './NutritionRequestPanel.module.css'
import { RequestStateMark, RequestTextList } from './RequestParts'
import { causeLabels, causeText, hasRecordsText, hasVisibleText, lengthOf, maxReasonLength, maxTextLength, reissueTexts, requestState, staffName, tellText } from './text'

/** タブの名前と、記録の確定の止め方に使う件数（14.6）。ほかの受付の依頼・取消は数えない。 */
export type NutritionSummary = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; drafts: number; finalized: number }

/**
 * サーバーの下書きの件数に出ない、保存できていない依頼（14.6 の「保存できていない入力がある確定」。HZ-511）。
 * input＝まだサーバーに下書きがない入力がある。stopped＝照合の 409 で面を止めた（この面の件数も「なし」も当てにできない）。
 */
export type NutritionUnsaved = 'none' | 'input' | 'stopped'

type Props = {
  encounterId: string
  patient: PatientDetail
  encounterStatus: EncounterStatus
  /** 画面X の見出しの受付の行（「本日 09:55 受付 …」）。確定・取消の窓に出す（LU-5）。 */
  encounterLine: string
  accessReason: string | null
  onSummary: (summary: NutritionSummary) => void
  onDirtyChange: (dirty: boolean) => void
  /** 保存できていない入力が欄に残っているか（断られて、もう保存を送らない下書きの入力も数える。#1507）。 */
  onInputLeftChange?: (left: boolean) => void
  /** 記録の確定を止める、件数に出ない入力の有無。受付が「診察中」のあいだだけ none 以外になる。 */
  onUnsavedChange: (unsaved: NutritionUnsaved) => void
  registerFlush: (flush: (() => Promise<boolean>) | null) => void
  /** 増えるたびに一覧を読み直す（面に移ったとき、記録の確定が下書きで止まったとき）。入力中の欄は残す。 */
  reloadToken: number
  /** 見出しの［状態を戻す］が押せる形で出ているか（検査の指示の面と同じ）。 */
  revertable: boolean
  /** ［記録を読む］：画面を移らずに、参照の「栄養指導」のタブでその記録を開く（nutrition-records.md 15.10）。 */
  onReadRecord?: (recordId: string) => void
}

const autosaveDelayMs = 3000
const emptyText: RequestText = { purpose: '', requestedGuidance: '', cautions: '' }
const fieldOrder = ['purpose', 'requestedGuidance', 'cautions'] as const
const fieldLabels: Record<keyof RequestText, string> = { purpose: '依頼の目的（必須）', requestedGuidance: '指導してほしいこと', cautions: '注意点' }

type SaveState = { kind: 'clean' } | { kind: 'saving' } | { kind: 'saved'; at: string } | { kind: 'failed'; message: string }
/** 書いている下書き。id が null のあいだは、まだサーバーに作っていない。 */
type Editor = { id: string | null; revision: number; text: RequestText; saved: RequestText; save: SaveState; lastDraftedAt: string | null; block: 'conflict' | 'not-author' | 'discarded' | null }
const newEditor: Editor = { id: null, revision: 0, text: emptyText, saved: emptyText, save: { kind: 'clean' }, lastDraftedAt: null, block: null }

type Confirm = { id: string; revision: number; text: RequestText; requestId: string; phase: 'confirm' | 'sending' | 'unknown' }
type Cancel = {
  row: FinalizedRequest
  /** ほかの受付で出した依頼なら、その行（受付の日と encounterId を持つ）。この受付の依頼なら null。 */
  earlier: EarlierRequest | null
  requestId: string
  cause: CancelCause | null
  reason: string
  phase: 'input' | 'sending' | 'unknown'
  error: string | null
}
/** 結果が分からないまま窓を閉じた操作。次に読めた一覧で、終わっていたかを確かめて知らせる。 */
type Pending = { kind: 'finalize'; id: string } | { kind: 'discard'; id: string } | { kind: 'cancel'; target: Cancel }
type What = '保存' | '確定' | '破棄' | '取消'
/** 失敗の知らせ。どの操作の失敗かを持ち、同じ操作が後で成功したら消す（UI-4-7）。 */
type Message = { text: string; about: What | null }
type Told = { id: number; kind: NoticeKind; lines: readonly string[]; /** ［閉じる］まで残す（取消の知らせ。UI-4-7）。 */ stays: boolean }

const sameText = (a: RequestText, b: RequestText) => fieldOrder.every((f) => a[f] === b[f])
const tooLong = (t: RequestText) => fieldOrder.some((f) => lengthOf(t[f]) > maxTextLength)
/** 保存していない入力があるか。まだ作っていないあいだは、見える文字が入るまで下書きを作らない（空白だけの下書きで記録の確定を止めない）。 */
const isDirty = (e: Editor) => (e.id === null ? fieldOrder.some((f) => hasVisibleText(e.text[f])) : !sameText(e.text, e.saved))
const mismatchText = (what: string) => `この画面は、開いている患者・受付と合いません。${what}していません。受付一覧から開き直してください。`
const stateOf = (r: FinalizedRequest) => requestState({ cancelled: false, accepted: r.acceptance !== null, acknowledged: false, ...recordStateOf(r.records) })
const hasRecords = (r: FinalizedRequest) => r.records.finalizedCount > 0 || r.records.openDraftCount > 0
/** 1行目に、することを先に書く（続きが画面の外でも、伝える相手が分かるように。14.6）。 */
const tellFirst = (first: string, acceptance: Acceptance | null) => (acceptance === null ? first : `${first}${staffName(acceptance.acceptedBy)}に、直接伝えてください。`)
/** 取消が終わった後の知らせの文（引き受けた人に伝える文・出し直しの文）。 */
const afterCancel = (t: Cancel, acceptance: Acceptance | null, first: string, now: string): string[] => [
  tellFirst(first, acceptance),
  ...(acceptance === null ? [] : [tellText(acceptance, now)]),
  ...(t.cause === 'mixup' ? reissueTexts : []),
]

export function NutritionRequestPanel({ encounterId, patient, encounterStatus, encounterLine, accessReason, onSummary, onDirtyChange, onInputLeftChange, onUnsavedChange, registerFlush, reloadToken, revertable, onReadRecord }: Props) {
  const env = useContext(PatientsEnvContext)
  const statusLabels = useStatusLabels()
  const headingId = useId()
  const [data, setData] = useState<EncounterNutritionRequests | null>(null)
  const [reading, setReading] = useState<'loading' | 'ok' | 'failed'>('loading')
  const [editor, setEditor] = useState<Editor>(newEditor)
  const [message, setMessage] = useState<Message | null>(null)
  const [told, setTold] = useState<readonly Told[]>([])
  /** LU-4 で止めたときの文。出したら、入力を残して読むだけにする。 */
  const [stop, setStop] = useState<string | null>(null)
  const [preparing, setPreparing] = useState(false)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  const [discarding, setDiscarding] = useState<'ask' | 'sending' | null>(null)
  const [cancel, setCancel] = useState<Cancel | null>(null)
  /** 取消の結果が分からないあいだ、取消のボタンを押させない。 */
  const [unsure, setUnsure] = useState(false)
  const [openRows, setOpenRows] = useState<readonly string[]>([])
  const [focusN, setFocusN] = useState(0)

  /** 欄と下書きの今の値。保存の処理（非同期）が最新の入力を読むため、変えるときは必ず update を通す。 */
  const ed = useRef<Editor>(newEditor)
  const update = useCallback((f: (e: Editor) => Editor) => {
    ed.current = f(ed.current)
    setEditor(ed.current)
  }, [])
  const createId = useRef<string | null>(null)
  /** 欄を空に戻す。前の下書きの作成に使った requestId も捨てる（次の依頼が、終わった依頼の続きとして扱われないように）。 */
  const startOver = useCallback(() => {
    createId.current = null
    update(() => newEditor)
  }, [update])
  const alive = useRef(true)
  const stopped = useRef(false)
  /** 読みの通し番号（LU-3：最後に頼んだ読みだけを当てる）。確定・破棄・取消を送るときにも進め、前に頼んだ読みを捨てる。 */
  const round = useRef(0)
  /** 下書きの作成・保存を送った・答えが届いた回数。読みの途中で変わったら、その読みの下書きを欄に当てない（保存した文を古い文に戻さない）。 */
  const writes = useRef(0)
  const chain = useRef<Promise<unknown>>(Promise.resolve())
  const inFlight = useRef(false)
  const pending = useRef<Pending | null>(null)
  const toldSeq = useRef(0)
  const noticesRef = useRef<HTMLDivElement>(null)
  const actsRef = useRef<HTMLDivElement>(null)
  const paneRef = useRef<HTMLDivElement>(null)
  const preparingRef = useRef(false)
  const fieldsRef = useRef<HTMLDivElement>(null)

  const patientId = patient.patientId

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  // 押したボタンは結果で消えることがある。フォーカスを知らせに移す（UI-7-6）。
  // 知らせは面より高くなりうる。ブラウザに送らせると中ほどで止まり、引き受けた人の行が切れるので、知らせのある面の先頭まで戻す（UI-6-9）。
  useEffect(() => {
    // ほかの窓が出ている間は、後ろの知らせへ移さない（Esc も Tab も窓に届かなくなる）
    if (focusN === 0 || dialogIsOpen()) return
    noticesRef.current?.focus({ preventScroll: true })
    const area = noticesRef.current?.closest('[role="tabpanel"]')
    if (area) area.scrollTop = 0
  }, [focusN])

  const tell = useCallback((kind: NoticeKind, lines: readonly string[], stays = false, focus = true): number => {
    const id = ++toldSeq.current
    setTold((all) => [...all.filter((t) => t.stays), { id, kind, lines, stays }])
    if (focus) setFocusN((n) => n + 1)
    return id
  }, [])
  const complain = useCallback((text: string, about: What | null) => {
    setMessage({ text, about })
    setFocusN((n) => n + 1)
  }, [])
  /** 終わった操作の、前の失敗の知らせを消す（UI-4-7）。ほかの操作の知らせは残す。 */
  const clearFailure = useCallback((...what: What[]) => setMessage((m) => (m !== null && m.about !== null && what.includes(m.about) ? null : m)), [])
  /** 次の操作を始めるとき、前の操作の知らせを消す（取消の知らせは［閉じる］まで残す）。 */
  const clearNotes = () => {
    setMessage(null)
    setTold((all) => all.filter((t) => t.stays))
  }

  /** 通信の失敗・権限・ログインの切れの文。ログインの切れは、枠がログインの画面を出すので文を出さない。 */
  const failure = useCallback(
    (error: unknown, what: string): string | null => {
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return null
      }
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return 'この操作の権限がありません。必要なら管理者に頼んでください。'
      }
      return `${what}。通信を確かめて、もう一度試してください。`
    },
    [env],
  )

  /** 結果が分からなかった操作を、読めた一覧で確かめる（終わっていたら、終わったときと同じことを知らせる。HZ-516）。 */
  const settle = useCallback(
    (d: EncounterNutritionRequests) => {
      const p = pending.current
      if (p === null) return
      pending.current = null
      setUnsure(false)
      setMessage(null)
      if (p.kind === 'cancel') {
        const { row, earlier } = p.target
        if ([...d.finalized, ...d.earlierOpen].some((r) => r.nutritionRequestId === row.nutritionRequestId)) {
          tell('warning', ['依頼は取消されていません。取消すときは、もう一度［取消にする］を押してください。'])
          return
        }
        const done = d.cancelled.find((c) => c.nutritionRequestId === row.nutritionRequestId)
        if (done !== undefined) {
          tell('info', afterCancel(p.target, done.acceptance, `依頼は取消されていました（${formatTime(done.cancelledAt)}）。`, d.serverNow), true)
          return
        }
        // ほかの受付の依頼は、取消された行がこの一覧に出ない。記録が作られても組から消えるので、取消されたと言い切らない
        const day = earlier === null ? '' : `${formatServiceDate(earlier.serviceDate)}の受付で出した`
        tell(
          'warning',
          [
            `${day}依頼は、記録がまだの依頼の中にありません。取消されたか、栄養指導の記録が作られています。`,
            ...(row.acceptance === null ? [] : [`引き受けた ${staffName(row.acceptance.acceptedBy)}（管理栄養士）に、直接確かめてください。`]),
            ...(p.target.cause === 'mixup' ? reissueTexts : []),
          ],
          true,
        )
        return
      }
      const isMine = ed.current.id === p.id
      if (d.myDrafts.some((x) => x.nutritionRequestId === p.id)) {
        tell('warning', [p.kind === 'finalize' ? '依頼は確定されていません。下書きのままです。確定するときは、もう一度［内容を確かめて確定する］を押してください。' : '下書きは破棄されていません。'])
        return
      }
      if (isMine) startOver()
      const done = d.finalized.find((f) => f.nutritionRequestId === p.id)
      if (done !== undefined) tell('done', [`依頼は確定されていました（${formatTime(done.finalizedAt)}）。管理栄養士の一覧に出ています。`])
      else tell('info', ['この下書きは、もうありません（破棄されています）。'])
    },
    [tell, startOver],
  )

  /** 一覧の自分の下書きを欄に当てる。入力中の欄は残す（force は、保存されている内容への切り替え）。 */
  const takeDraft = useCallback(
    (d: EncounterNutritionRequests, force: boolean) => {
      const e = ed.current
      if (!force && (isDirty(e) || e.block !== null)) return
      const next = (e.id === null ? undefined : d.myDrafts.find((x) => x.nutritionRequestId === e.id)) ?? d.myDrafts[0]
      if (next === undefined) {
        if (e.id !== null || force) startOver()
        return
      }
      if (!force && next.nutritionRequestId === e.id && next.revision === e.revision) return
      const text = { purpose: next.purpose, requestedGuidance: next.requestedGuidance, cautions: next.cautions }
      createId.current = null
      update(() => ({ id: next.nutritionRequestId, revision: next.revision, text, saved: text, save: { kind: 'clean' }, lastDraftedAt: next.lastDraftedAt, block: null }))
    },
    [update, startOver],
  )

  const load = useCallback(
    async (force = false): Promise<EncounterNutritionRequests | null> => {
      const mine = ++round.current
      const writesBefore = writes.current
      setReading('loading')
      try {
        const r = await fetchEncounterRequests(encounterId, accessReason)
        if (!alive.current || mine !== round.current) return null
        if (!r.ok) {
          setReading('failed')
          return null
        }
        if (r.value.encounterId !== encounterId || r.value.patientId !== patientId) {
          // 別の患者・受付の応答は、行も件数も使わない（前に読んだ内容も、正しいと言えないので消す）
          setData(null)
          setReading('failed')
          return null
        }
        setData(r.value)
        setReading('ok')
        settle(r.value)
        if (force || writesBefore === writes.current) takeDraft(r.value, force)
        return r.value
      } catch (error) {
        if (!alive.current || mine !== round.current) return null
        setReading('failed')
        if (error instanceof UnauthorizedError || error instanceof ForbiddenError) failure(error, '')
        return null
      }
    },
    [encounterId, patientId, accessReason, settle, takeDraft, failure],
  )

  useEffect(() => {
    const current = round
    void (async () => {
      await load()
    })()
    return () => {
      current.current++
    }
  }, [load])

  const firstToken = useRef(reloadToken)
  useEffect(() => {
    if (reloadToken === firstToken.current || stopped.current) return
    firstToken.current = reloadToken
    void (async () => {
      await load()
    })()
  }, [reloadToken, load])

  // タブの名前の件数。作ったばかりの下書きは、一覧を読み直す前でも数える（記録の確定を止める理由を隠さない）
  const listed = data !== null && reading !== 'failed'
  const draftCount = data === null ? 0 : new Set([...data.myDrafts.map((d) => d.nutritionRequestId), ...(editor.id === null ? [] : [editor.id])]).size + data.otherDrafts.length
  const finalizedCount = data?.finalized.length ?? 0
  const unread = data === null && reading === 'loading'
  useEffect(() => {
    onSummary(unread ? { kind: 'loading' } : listed ? { kind: 'ok', drafts: draftCount, finalized: finalizedCount } : { kind: 'failed' })
  }, [unread, listed, draftCount, finalizedCount, onSummary])

  const dirty = stop === null && editor.block === null && isDirty(editor)
  useEffect(() => {
    onDirtyChange(dirty)
  }, [dirty, onDirtyChange])
  const inputLeft = isDirty(editor)
  useEffect(() => {
    onInputLeftChange?.(inputLeft)
  }, [inputLeft, onInputLeftChange])

  // 記録の確定を止める入力（14.6。HZ-511）。サーバーに下書きがあれば件数で止まるので、まだないあいだだけ
  const started = encounterStatus === 'in_examination'
  const unsaved: NutritionUnsaved = !started ? 'none' : stop !== null ? 'stopped' : editor.id === null && isDirty(editor) ? 'input' : 'none'
  useEffect(() => {
    onUnsavedChange(unsaved)
  }, [unsaved, onUnsavedChange])

  /** 409 などの扱い（検査の指示の面の LU-4 と同じ形）。what は「保存」「確定」「破棄」「取消」。 */
  const onProblem = useCallback(
    (p: Problem, what: What) => {
      // 自動の保存は書いている途中に終わるので、失敗してもフォーカスを欄から動かさない（保存の状態の文でも分かる）
      const say = (text: string) => (what === '保存' ? setMessage({ text, about: what }) : complain(text, what))
      switch (p.type) {
        case 'nutrition-request-context-mismatch':
          stopped.current = true
          round.current++
          setReading((r) => (r === 'loading' ? 'ok' : r))
          setConfirm(null)
          setCancel(null)
          setDiscarding(null)
          update((e) => ({ ...e, save: { kind: 'failed', message: '保存していません' } }))
          setStop(mismatchText(what))
          if (what !== '保存') setFocusN((n) => n + 1)
          return
        case 'not-draft-author':
          update((e) => ({ ...e, block: 'not-author' }))
          say('この下書きは別の利用者のものなので、保存・確定できません。')
          return
        case 'draft-discarded':
          update((e) => ({ ...e, block: 'discarded' }))
          say('この下書きは、別の画面で破棄されています。')
          return
        case 'draft-revision-conflict':
          update((e) => ({ ...e, block: 'conflict' }))
          say(
            `この下書きは、別の画面で保存されています${typeof p.body.lastDraftedAt === 'string' ? `（${formatTime(p.body.lastDraftedAt)}）` : ''}。この画面の入力は、まだ保存されていません。［保存されている内容に切り替える］で読み直してください。`,
          )
          return
        case 'draft-already-finalized':
          startOver()
          say('この依頼は、既に確定されています（別の画面で確定した可能性があります）。')
          void load()
          return
        case 'encounter-cancelled':
          say('この受付は取り消されています。受付一覧を読み直してください。')
          return
        case 'encounter-examination-finished':
          say(`記録が確定したため、この受付に栄養指導の依頼を足せません。${what === '保存' ? '入力は残っていますが、保存していません。' : ''}`)
          void load()
          return
        case 'request-id-reused':
          say(`同じ操作が別の内容で送られています。${what}できたか確かめるため、読み直しています。`)
          void load()
          return
        case 'nutrition-request-incomplete':
          say('依頼の目的がないため、確定できませんでした。依頼の目的を書いてください。')
          void load()
          return
        default:
          say(`${what}できませんでした${p.status === 400 ? '（入力の誤り）' : ''}。${what === '保存' ? '入力は残っています。' : ''}${p.status === 400 ? '' : '時間をおいてもう一度試してください。'}`)
      }
    },
    [complain, load, update, startOver],
  )

  /** 欄の入力を保存する（1件ずつ）。まだ作っていなければ、作ってから保存する。保存できた・保存するものがないなら true。 */
  const save = useCallback((): Promise<boolean> => {
    const run = chain.current.then(async (): Promise<boolean> => {
      if (!alive.current || stopped.current || ed.current.block !== null) return false
      if (!isDirty(ed.current)) return true
      if (tooLong(ed.current.text)) {
        update((e) => ({ ...e, save: { kind: 'failed', message: `保存していません（${maxTextLength}文字を超えた欄があります）` } }))
        return false
      }
      update((e) => ({ ...e, save: { kind: 'saving' } }))
      writes.current++
      const rejected = (p: Problem) => {
        writes.current++
        update((e) => ({ ...e, save: { kind: 'failed', message: '保存できませんでした' } }))
        onProblem(p, '保存')
        return false
      }
      try {
        if (ed.current.id === null) {
          createId.current ??= crypto.randomUUID()
          const made = await createRequest(encounterId, { requestId: createId.current, patientId })
          if (!alive.current) return false
          if (!made.ok) return rejected(made.problem)
          createId.current = null
          update((e) => ({ ...e, id: made.value.nutritionRequestId, revision: made.value.revision }))
        }
        const { id, revision, text } = ed.current
        const r = await saveRequest(id!, { patientId, encounterId, expectedRevision: revision, ...text })
        if (!alive.current) return false
        if (!r.ok) return rejected(r.problem)
        writes.current++
        const at = r.value.lastDraftedAt
        update((e) => ({ ...e, revision: r.value.revision, saved: text, lastDraftedAt: at, save: { kind: 'saved', at } }))
        clearFailure('保存')
        return true
      } catch (error) {
        const text = failure(error, '保存できませんでした。入力は残っています')
        if (!alive.current) return false
        writes.current++
        update((e) => ({ ...e, save: { kind: 'failed', message: '保存できませんでした' } }))
        if (text !== null) setMessage({ text, about: '保存' })
        return false
      }
    })
    chain.current = run
    return run
  }, [encounterId, patientId, failure, onProblem, update, clearFailure])

  /** 画面を離れる前・記録の確定の前の保存。止めた・切り替えが要る下書きは、検査の指示の面と同じく数えない。 */
  const flush = useCallback(async (): Promise<boolean> => {
    if (stopped.current || ed.current.block !== null) return true
    return save()
  }, [save])
  useEffect(() => {
    registerFlush(flush)
    return () => registerFlush(null)
  }, [registerFlush, flush])

  // 自動の保存：最後の入力から3秒。確定・破棄の窓を開いているあいだは止める
  const holding = preparing || confirm !== null || discarding !== null
  const typed = started && dirty && !tooLong(editor.text) ? JSON.stringify(editor.text) : null
  useEffect(() => {
    if (typed === null || holding) return
    const timer = window.setTimeout(() => void save(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [typed, holding, save])

  const windowGate = useWindowGate(paneRef)
  const [heldNote, setHeldNote] = useState<number | null>(null)
  const heldRef = useRef<HTMLDivElement>(null)
  useReveal(heldRef, heldNote, actsRef)
  const openConfirm = async () => {
    if (preparingRef.current) return // もう進んでいる（窓は1つだけ開く）
    preparingRef.current = true
    const mayOpen = windowGate()
    clearNotes()
    setPreparing(true)
    try {
      // 先に保存し、一覧を読み直して、保存されている中身と版で窓を開く（UI-5-2。ほかの依頼の件数も最新にする）
      if (!(await save()) || !alive.current) {
        // 保存の間に押せなくなって失われたフォーカスを、保存できなかった知らせへ移す（UI-7-9）
        if (alive.current && focusIsLost()) setFocusN((n) => n + 1)
        return
      }
      const { id, revision } = ed.current
      if (id === null) return
      const d = await load()
      if (!alive.current) return
      if (d === null) {
        if (!stopped.current) complain('最新の内容を読めなかったため、確定に進めません。［読み直す］を押してから、もう一度確定してください。', '確定')
        return
      }
      const draft = d.myDrafts.find((x) => x.nutritionRequestId === id)
      if (draft === undefined) {
        complain('この下書きが見つかりません（別の画面で確定か破棄をした可能性があります）。［読み直す］を押してください。', '確定')
        return
      }
      if (draft.revision !== revision) {
        update((e) => ({ ...e, block: 'conflict' }))
        complain('この下書きは、別の画面で保存されています。［保存されている内容に切り替える］で読み直してください。', '確定')
        return
      }
      if (!hasVisibleText(draft.purpose)) return
      // 待つ間に離れようとした・ほかの窓が出た・別のタブへ移った：確定の窓を開かず、欄を書ける形に戻す（UI-5-11。#1322）
      if (!mayOpen()) {
        setHeldNote(tell('warning', [notProceeded('内容を確かめて確定する')], false, focusIsLost()))
        return
      }
      flushSync(() => setConfirm({ id, revision, text: draft, requestId: crypto.randomUUID(), phase: 'confirm' }))
    } finally {
      preparingRef.current = false
      if (alive.current) setPreparing(false)
    }
  }

  /** 書き込みを1つ送る（二度押しでも1回だけ）。これより前に頼んだ読みの応答は使わない。 */
  const once = async (work: () => Promise<void>) => {
    if (inFlight.current) return
    inFlight.current = true
    round.current++
    setReading((r) => (r === 'loading' ? 'ok' : r))
    try {
      await work()
    } finally {
      inFlight.current = false
    }
  }

  const sendFinalize = (c: Confirm) =>
    once(async () => {
      setConfirm({ ...c, phase: 'sending' })
      try {
        const r = await finalizeRequest(c.id, { requestId: c.requestId, patientId, encounterId, expectedRevision: c.revision })
        if (!alive.current) return
        if (r.ok) {
          setConfirm(null)
          startOver()
          setData((d) => (d === null ? d : { ...d, myDrafts: d.myDrafts.filter((x) => x.nutritionRequestId !== c.id) }))
          tell('done', [`依頼を確定しました（${formatTime(r.value.finalizedAt)}）。管理栄養士の一覧に出ます。`])
          void load()
          return
        }
        // 5xx は、サーバーで終わっていないと言い切れない
        if (r.problem.status >= 500) {
          setConfirm({ ...c, phase: 'unknown' })
          return
        }
        setConfirm(null)
        onProblem(r.problem, '確定')
      } catch (error) {
        if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
          const text = failure(error, '確定できませんでした')
          if (!alive.current) return
          setConfirm(null)
          if (text !== null) complain(text, '確定')
          return
        }
        if (alive.current) setConfirm({ ...c, phase: 'unknown' })
      }
    })

  /** 結果が分からないまま窓を閉じた。読めるまで「確かめられませんでした」を残す。 */
  const leaveUnknown = (p: Pending, text: string) => {
    pending.current = p
    if (p.kind === 'cancel') setUnsure(true)
    complain(text, p.kind === 'cancel' ? '取消' : p.kind === 'finalize' ? '確定' : '破棄')
    void load()
  }

  const closeConfirm = () => {
    if (confirm === null) return
    setConfirm(null)
    if (confirm.phase === 'unknown') leaveUnknown({ kind: 'finalize', id: confirm.id }, '確定できたか確かめられませんでした。［読み直す］を押して、今の状態を見てください。')
  }

  const doDiscard = () =>
    once(async () => {
      setDiscarding('sending')
      // 送っている途中の保存が終わってから、その版で破棄する
      await chain.current
      if (!alive.current) return
      const { id, revision } = ed.current
      if (id === null) {
        // まだサーバーに作っていない入力を消すだけ。作成の答えを受け取れていなければ、サーバーに空の下書きが残っていることがあるので、読み直して欄と件数に出す
        const unsureCreated = createId.current !== null
        setDiscarding(null)
        startOver()
        clearFailure('保存', '確定', '破棄')
        tell('done', ['書きかけの入力を消しました。'])
        if (unsureCreated) void load()
        return
      }
      const unknown = () => {
        setDiscarding(null)
        leaveUnknown({ kind: 'discard', id }, '破棄できたか確かめられませんでした。［読み直す］を押して、今の状態を見てください。')
      }
      try {
        const r = await discardRequest(id, { patientId, encounterId, expectedRevision: revision })
        if (!alive.current) return
        if (r.ok) {
          setDiscarding(null)
          startOver()
          clearFailure('保存', '確定', '破棄')
          setData((d) => (d === null ? d : { ...d, myDrafts: d.myDrafts.filter((x) => x.nutritionRequestId !== id) }))
          tell('done', ['依頼の下書きを破棄しました。'])
          void load()
          return
        }
        if (r.problem.status >= 500) return unknown()
        setDiscarding(null)
        onProblem(r.problem, '破棄')
      } catch (error) {
        if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
          const text = failure(error, '破棄できませんでした')
          if (!alive.current) return
          setDiscarding(null)
          if (text !== null) complain(text, '破棄')
          return
        }
        if (alive.current) unknown()
      }
    })

  const openCancel = (row: FinalizedRequest, earlier: EarlierRequest | null) => {
    clearNotes()
    setCancel({ row, earlier, requestId: crypto.randomUUID(), cause: null, reason: '', phase: 'input', error: null })
  }

  const sendCancel = (t: Cancel) =>
    once(async () => {
      const { row, earlier, cause } = t
      if (cause === null) return
      setCancel({ ...t, phase: 'sending', error: null })
      const now = data?.serverNow ?? new Date().toISOString()
      try {
        const r = await cancelRequest(row.nutritionRequestId, {
          requestId: t.requestId,
          patientId,
          encounterId: earlier?.encounterId ?? encounterId,
          expectedVersionId: row.versionId,
          cause,
          reason: t.reason,
        })
        if (!alive.current) return
        if (r.ok) {
          setCancel(null)
          const first = `${earlier === null ? '' : `${formatServiceDate(earlier.serviceDate)}の受付で出した`}依頼を取消しました（${formatTime(r.value.cancelledAt)}）。`
          const noticeId = tell('done', afterCancel(t, row.acceptance, first, now), true)
          const d = await load()
          // 窓を開いているあいだに引き受けられていたら、伝える文を足す（取消は引き受けの後でも通る。6.8）
          const late = d?.cancelled.find((c) => c.nutritionRequestId === row.nutritionRequestId)?.acceptance ?? null
          if (row.acceptance === null && late !== null) setTold((all) => all.map((x) => (x.id === noticeId ? { ...x, lines: afterCancel(t, late, first, d!.serverNow) } : x)))
          return
        }
        const { type, status } = r.problem
        if (status >= 500) {
          setCancel({ ...t, phase: 'unknown' })
          return
        }
        if (status === 400) {
          setCancel({ ...t, phase: 'input', error: `区分を選び、取消の理由を書いてください（${maxReasonLength}文字まで）。` })
          return
        }
        setCancel(null)
        switch (type) {
          case 'nutrition-request-has-records':
            complain(`取消していません。${hasRecordsText(recordAuthorsOf(r.problem))}`, '取消')
            break
          case 'not-order-author':
            complain('取消していません。取消できるのは依頼した医師だけです。', '取消')
            break
          case 'already-cancelled':
            // 別の画面で取消した。引き受けた人に伝える文は、ここでも出す（出し直しの文は、選んだ区分が残っていないので出さない）
            tell('info', [tellFirst('この依頼は、既に取消されています。', row.acceptance), ...(row.acceptance === null ? [] : [tellText(row.acceptance, now)])], true)
            break
          case 'nutrition-request-version-conflict':
          case 'nutrition-request-not-finalized':
            complain('取消していません。この依頼は、表示した後に変わりました。最新の内容を確かめてください。', '取消')
            break
          case 'encounter-cancelled':
            complain(
              earlier === null
                ? '取消していません。この受付は取り消されています。受付一覧を読み直してください。'
                : `取消していません。依頼を出した受付（${formatServiceDate(earlier.serviceDate)}）は取り消されているため、この画面から取消せません。管理者に知らせてください。`,
              '取消',
            )
            return
          default:
            onProblem(r.problem, '取消')
            return
        }
        void load()
      } catch (error) {
        if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
          const text = failure(error, '取消できませんでした')
          if (!alive.current) return
          setCancel(null)
          if (text !== null) complain(text, '取消')
          return
        }
        if (alive.current) setCancel({ ...t, phase: 'unknown' })
      }
    })

  const closeCancel = () => {
    if (cancel === null) return
    setCancel(null)
    if (cancel.phase === 'unknown') leaveUnknown({ kind: 'cancel', target: cancel }, '依頼を取消できたか確かめられませんでした。［読み直す］を押して、今の状態を見てください。')
  }

  const reload = () => {
    if (pending.current === null) clearNotes()
    void load()
  }

  const finished = encounterStatus === 'examination_finished' || encounterStatus === 'awaiting_billing' || encounterStatus === 'settled'
  /** 書いているあいだに、別の画面で記録が確定された：保存できない入力を読め、消せるようにする（消すまで［状態を戻す］も止まるため）。 */
  const leftover = !started && isDirty(editor)
  const locked = !started || stop !== null || editor.block !== null || holding
  const long = tooLong(editor.text)
  const purposeMissing = !hasVisibleText(editor.text.purpose)
  // 面が低いあいだ（戻した受付の知らせで縮んだときなど。14.6）は、操作の行を下に留めない。目的の欄の2行と操作の行が一緒に入らない高さで留めると、
  // どこまで送っても書いている文が見えない（V-26 の (d)(e)）
  const showsEditor = data !== null && (started || leftover)
  const [lowPane, setLowPane] = useState(false)
  useLayoutEffect(() => {
    const acts = actsRef.current
    const field = fieldsRef.current?.querySelector('textarea') ?? null
    const area = acts?.closest('[role="tabpanel"]') ?? null
    if (!showsEditor || acts === null || field === null || area === null || typeof ResizeObserver === 'undefined') return
    const measure = () => {
      const s = getComputedStyle(field)
      // 欄は縦に広げられるので、欄の今の高さでなく2行分の高さで決める
      const twoLines = 2 * parseFloat(s.lineHeight) + parseFloat(s.paddingTop) + parseFloat(s.paddingBottom) + parseFloat(s.borderTopWidth) + parseFloat(s.borderBottomWidth)
      setLowPane(area.clientHeight < acts.offsetHeight + twoLines)
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(area)
    observer.observe(acts)
    return () => observer.disconnect()
  }, [showsEditor])
  const written = editor.id !== null ||fieldOrder.some((f) => editor.text[f] !== '')
  const saveText =
    editor.save.kind === 'saving'
      ? '保存しています…'
      : editor.save.kind === 'failed'
        ? editor.save.message
        : dirty
          ? 'まだ保存していません'
          : editor.save.kind === 'saved'
            ? `保存しました（${formatTime(editor.save.at)}）`
            : editor.lastDraftedAt !== null
              ? `最後の保存 ${formatTime(editor.lastDraftedAt)}`
              : ''
  const moreDrafts = data === null ? 0 : data.myDrafts.filter((d) => d.nutritionRequestId !== editor.id).length
  const toggleRow = (id: string) => setOpenRows((o) => (o.includes(id) ? o.filter((x) => x !== id) : [...o, id]))

  /** ［取消にする］、または取消せない理由。 */
  const cancelAction = (r: FinalizedRequest, earlier: EarlierRequest | null) => {
    if (hasRecords(r)) return <span className={styles.sub}>{hasRecordsText([...r.records.finalized.map((x) => x.author), ...r.records.otherDraftAuthors])}</span>
    if (!r.authoredByMe) return <span className={styles.sub}>取消できるのは依頼した医師（{staffName(r.requestedBy)}）です</span>
    return (
      <Button variant="heavy" disabled={stop !== null || unsure} disabledReason={unsure ? '［読み直す］で今の状態を確かめるまで押せません' : undefined} onClick={() => openCancel(r, earlier)}>
        取消にする
      </Button>
    )
  }

  return (
    <ZeroLook>
      <div className={styles.pane} ref={paneRef}>
        <div ref={noticesRef} tabIndex={-1} className={styles.notices}>
          {told.map((t) => (
            <div key={t.id} ref={t.id === heldNote ? heldRef : undefined}>
              <Notice kind={t.kind}>
                {t.lines.map((l) => (
                  <p key={l} className={styles.line}>
                    {l}
                  </p>
                ))}
                <Button variant="quiet" onClick={() => setTold((all) => all.filter((x) => x.id !== t.id))}>
                  閉じる
                </Button>
              </Notice>
            </div>
          ))}
          {stop !== null && <Notice kind="error"><ReopenText>{stop}</ReopenText></Notice>}
          {message !== null && <Notice kind="error"><ReopenText>{message.text}</ReopenText></Notice>}
          {reading === 'failed' && (
            <Notice kind="error">
              {data === null
                ? '依頼を読み込めませんでした（依頼がないという意味ではありません）。通信を確かめて、［読み直す］を押してください。'
                : `読み直せませんでした。${formatTime(data.serverNow)} 時点の内容です。通信を確かめて、もう一度［読み直す］を押してください。`}
            </Notice>
          )}
        </div>
        {data === null ? (
          reading === 'loading' ? (
            <p role="status" className={styles.line}>
              依頼を読み込んでいます…
            </p>
          ) : (
            <div>
              <Button onClick={reload}>読み直す</Button>
            </div>
          )
        ) : (
          <>
            {finished && (
              <Notice kind="info">
                {revertable
                  ? `記録を確定した後の受付には栄養指導の依頼を足せません。足すときは、見出しの［状態を戻す］で受付を「${statusLabels.in_examination}」に戻してください。`
                  : finishedNotRevertableText('栄養指導の依頼')}
              </Notice>
            )}
            {!started && !finished && encounterStatus !== 'cancelled' && (
              <p className={styles.line}>この受付はまだ「{statusLabels[encounterStatus]}」です。栄養指導の依頼を書くには、記録の面で［診察を始める］を押してください。</p>
            )}
            {data.otherDrafts.map((o) => (
              <Notice key={o.nutritionRequestId} kind="info">
                この受付には、{staffName(o.author)} 医師の栄養指導の依頼の下書き（未確定）があります。中身は書いた医師だけが見られます。この下書きが確定か破棄されるまで、記録を確定できません。
              </Notice>
            ))}
            {leftover && (
              <Notice kind="warning">保存できていない依頼の入力が残っています。この受付にはもう保存できません。要る内容を控えてから、［下書きを破棄する］を押してください（残っているあいだは、受付の状態を戻せません）。</Notice>
            )}
            {(started || leftover) && (
              <>
                {started && moreDrafts > 0 && <Notice kind="info">この受付には、あなたの依頼の下書きがほかに {moreDrafts}件あります。今の下書きを確定か破棄すると、次の下書きを出します。</Notice>}
                <div className={styles.draft}>
                  <div ref={fieldsRef} className={styles.fields}>
                    {fieldOrder.map((f) => {
                      const n = lengthOf(editor.text[f])
                      return (
                        <TextArea
                          key={f}
                          label={fieldLabels[f]}
                          rows={2}
                          value={editor.text[f]}
                          readOnly={locked}
                          error={n > maxTextLength ? `${maxTextLength}文字までで書いてください（今 ${n}文字）` : null}
                          onChange={(e) => {
                            const value = e.target.value
                            update((x) => ({ ...x, text: { ...x.text, [f]: value }, save: x.save.kind === 'failed' ? { kind: 'clean' } : x.save }))
                            if (!isDirty(ed.current)) clearFailure('保存')
                          }}
                          onBlur={(e) => {
                            // 欄を離れたら保存する（検査の指示の面と同じ。3秒を待たない）。操作の行のボタンへ移るときは、そのボタンに任せる
                            if (!locked && dirty && !(actsRef.current?.contains(e.relatedTarget) ?? false)) void save()
                          }}
                        />
                      )
                    })}
                  </div>
                </div>
                <div ref={actsRef} className={`${styles.acts} ${purposeMissing || long || lowPane ? '' : styles.actsStuck}`}>
                  {written && (
                    <span className={styles.badge}>
                      <StateLabel kind="draft" />
                    </span>
                  )}
                  <span role="status" className={`${styles.sub} ${styles.saveState}`}>
                    {saveText}
                  </span>
                  {started && (
                    <Button disabled={locked || !dirty || editor.save.kind === 'saving'} onClick={() => void save()}>
                      下書きを保存する
                    </Button>
                  )}
                  <Button disabled={stop !== null || !written || preparing} onClick={() => setDiscarding('ask')}>
                    下書きを破棄する
                  </Button>
                  {editor.block !== null && stop === null && (
                    <Button
                      onClick={() => {
                        setMessage(null)
                        void load(true)
                      }}
                    >
                      保存されている内容に切り替える
                    </Button>
                  )}
                  {started && (
                    <Button
                      variant="heavy"
                      disabled={locked || purposeMissing || long}
                      disabledReason={locked ? undefined : purposeMissing ? '依頼の目的を書いてください' : long ? `${maxTextLength}文字を超えた欄があります` : undefined}
                      onClick={() => void openConfirm()}
                    >
                      内容を確かめて確定する
                    </Button>
                  )}
                </div>
              </>
            )}

            <section aria-labelledby={`${headingId}-here`} className={styles.group}>
              <div className={styles.head}>
                <h3 id={`${headingId}-here`} className={styles.title}>
                  この受付の確定した依頼（{data.finalized.length}件）
                </h3>
                <span role="status" className={styles.sub}>
                  {reading === 'loading' ? '読み込んでいます…' : `${formatTime(data.serverNow)} 時点の内容`}
                </span>
                <Button variant="quiet" disabled={stop !== null} onClick={reload}>
                  読み直す
                </Button>
              </div>
              {data.finalized.map((r, i) => (
                <article key={r.versionId} className={styles.card} aria-label={`確定した依頼 ${i + 1}`}>
                  <h4 className={styles.cardTitle}>
                    依頼 {i + 1} <StateLabel kind="confirmed" />
                    <RequestStateMark state={stateOf(r)} />
                  </h4>
                  <RequestMeta request={r} />
                  <RequestTextList text={r} />
                  <CardRecords finalized={r.records.finalized} voided={r.records.voided} onRead={onReadRecord} />
                  <div className={styles.head}>
                    <span className={styles.spacer} />
                    {cancelAction(r, null)}
                  </div>
                </article>
              ))}
              {data.cancelled.map((c) => (
                <CancelledCard key={c.versionId} request={c} onReadRecord={onReadRecord} open={openRows.includes(c.nutritionRequestId)} onToggle={() => toggleRow(c.nutritionRequestId)} />
              ))}
            </section>

            {data.earlierOpen.length > 0 && (
              <section aria-labelledby={`${headingId}-earlier`} className={styles.group}>
                <h3 id={`${headingId}-earlier`} className={styles.title}>
                  ほかの受付で出した、記録がまだの依頼（{data.earlierOpen.length}件{data.earlierOpenTruncated ? '以上' : ''}）
                </h3>
                {data.earlierOpen.map((r) => {
                  const open = openRows.includes(r.nutritionRequestId)
                  return (
                    <article key={r.versionId} className={styles.card} aria-label={`${formatServiceDate(r.serviceDate)}の受付で出した依頼`}>
                      <h4 className={styles.cardTitle}>
                        {formatServiceDate(r.serviceDate)}の受付 <RequestStateMark state={stateOf(r)} />
                      </h4>
                      <RequestMeta request={r} />
                      {open ? (
                        <RequestTextList text={r} />
                      ) : (
                        <p className={styles.purpose}>
                          <b>目的</b>：{r.purpose}
                        </p>
                      )}
                      <CardRecords finalized={r.records.finalized} voided={r.records.voided} onRead={onReadRecord} />
                      <div className={styles.head}>
                        <Button variant="quiet" aria-expanded={open} onClick={() => toggleRow(r.nutritionRequestId)}>
                          {open ? '内容を閉じる' : '内容を見る'}
                        </Button>
                        <span className={styles.spacer} />
                        {cancelAction(r, r)}
                      </div>
                    </article>
                  )
                })}
                {data.earlierOpenTruncated && <p className={styles.line}>ほかにもあります。確定の新しい順に50件だけ出しています。</p>}
              </section>
            )}
          </>
        )}

        {confirm !== null && data !== null && (
          <ConfirmDialog
            confirm={confirm}
            patient={patient}
            encounterLine={encounterLine}
            others={`この受付で確定 ${data.finalized.length}件・ほかの受付で出して記録がまだ ${data.earlierOpen.length}件${data.earlierOpenTruncated ? '以上' : ''}`}
            onCancel={closeConfirm}
            onSend={() => void sendFinalize(confirm)}
          />
        )}
        {discarding !== null && <DiscardDialog patient={patient} encounterLine={encounterLine} created={editor.id !== null} busy={discarding === 'sending'} onCancel={() => setDiscarding(null)} onSend={() => void doDiscard()} />}
        {cancel !== null && data !== null && (
          <CancelDialog
            target={cancel}
            patient={patient}
            encounterLine={encounterLine}
            now={data.serverNow}
            onChange={(f) => setCancel((c) => (c === null ? c : f(c)))}
            onCancel={closeCancel}
            onSend={() => void sendCancel(cancel)}
          />
        )}
      </div>
    </ZeroLook>
  )
}

/** 409 nutrition-request-has-records の本文の書き手（records[].author）。形が違えば名前を出さない。 */
function recordAuthorsOf(problem: Problem): StaffRef[] {
  const records = problem.body.records
  if (!Array.isArray(records)) return []
  return records.flatMap((x: unknown) => {
    try {
      return [parseStaff((x as { author?: unknown }).author)]
    } catch {
      return []
    }
  })
}

/** 札の、栄養指導の記録の状態（依頼した医師にだけ）と［記録を読む］。取消した記録は、確かめていないものだけを出す。 */
function CardRecords({ finalized, voided, onRead }: { finalized: LinkedRecords['finalized']; voided: LinkedRecords['voided']; onRead?: (recordId: string) => void }) {
  const rows = [
    ...voided
      .filter((r) => r.readState !== null && r.readState !== 'voided')
      .map((r) => ({ recordId: r.recordId, readState: r.readState, when: `${formatDateTime(r.voidedAt)} 取消　${staffName(r.author)}` })),
    ...finalized.map((r) => ({ recordId: r.recordId, readState: r.readState === 'read' ? null : r.readState, when: `${formatDateTime(r.finalizedAt)} 確定　${staffName(r.author)}` })),
  ]
  return rows.map((r) => (
    <div key={r.recordId} className={styles.head}>
      {r.readState !== null && <ReadStateLabel state={r.readState} unreadText="栄養指導の記録あり（未読）" />}
      {rows.length > 1 && <span className={styles.sub}>{r.when}</span>}
      <span className={styles.spacer} />
      {onRead !== undefined && (
        <Button variant="quiet" aria-label={rows.length > 1 ? `記録を読む　${r.when}` : undefined} onClick={() => onRead(r.recordId)}>
          記録を読む
        </Button>
      )}
    </div>
  ))
}

/** 確定した医師・日時と、引き受けた管理栄養士・日時（REQ-412 の2）。 */
function RequestMeta({ request: r }: { request: FinalizedRequest }) {
  return (
    <p className={styles.meta}>
      <span>
        <span className={styles.key}>確定</span>
        {staffName(r.requestedBy)} {formatDateTime(r.finalizedAt)}
      </span>
      <span>
        <span className={styles.key}>引き受け</span>
        {r.acceptance === null ? 'まだいません' : `${staffName(r.acceptance.acceptedBy)} ${formatDateTime(r.acceptance.acceptedAt)}`}
      </span>
    </p>
  )
}

function CancelledCard({ request: c, open, onToggle, onReadRecord }: { request: CancelledRequest; open: boolean; onToggle: () => void; onReadRecord?: (recordId: string) => void }) {
  return (
    <article className={`${styles.card} ${styles.voided}`} aria-label="取消した依頼">
      <h4 className={styles.cardTitle}>
        依頼 <StateLabel kind="voided" />
      </h4>
      <p className={styles.line}>
        取消した依頼です。有効な依頼ではありません（取消：{staffName(c.cancelledBy)} {formatDateTime(c.cancelledAt)}　区分：{causeText(c.cause)}　理由：{c.reason}）
      </p>
      <CardRecords finalized={[]} voided={c.voidedRecords} onRead={onReadRecord} />
      <div>
        <Button variant="quiet" aria-expanded={open} onClick={onToggle}>
          {open ? '中身を閉じる' : '中身を見る'}
        </Button>
      </div>
      {open && (
        <>
          <p className={styles.meta}>
            <span>
              <span className={styles.key}>確定</span>
              {staffName(c.requestedBy)} {formatDateTime(c.finalizedAt)}
            </span>
          </p>
          <RequestTextList text={c} />
        </>
      )}
    </article>
  )
}

function WindowPatient({ patient }: { patient: PatientDetail }) {
  return (
    <DialogPatient
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
    />
  )
}

/** 確定の窓（nr-confirm.html）。中身を読んでから押せるよう、最初のフォーカスは見出しに置く。 */
function ConfirmDialog({ confirm, patient, encounterLine, others, onCancel, onSend }: { confirm: Confirm; patient: PatientDetail; encounterLine: string; others: string; onCancel: () => void; onSend: () => void }) {
  const sending = confirm.phase === 'sending'
  const unknown = confirm.phase === 'unknown'
  return (
    <Dialog title="栄養指導の依頼を確定する" onCancel={sending ? undefined : onCancel} focusTitle>
      <WindowPatient patient={patient} />
      <DialogContext>{encounterLine}</DialogContext>
      <p>次の内容を確定します。確定すると管理栄養士の一覧に出ます。書き換えはできません（誤りは取消して、新しく出します）。</p>
      <DialogBody label="確定する依頼の内容">
        <div className={styles.dialogStack}>
          <RequestTextList text={confirm.text} />
          <p className={styles.line}>この患者のほかの依頼：{others}</p>
        </div>
      </DialogBody>
      {unknown && <Notice kind="warning">確定できたか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。</Notice>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={sending} busyText="確定しています…" onClick={onSend}>
            {unknown ? '確定されたか確かめる' : '確定する'}
          </Button>
        }
      />
    </Dialog>
  )
}

function DiscardDialog({ patient, encounterLine, created, busy, onCancel, onSend }: { patient: PatientDetail; encounterLine: string; created: boolean; busy: boolean; onCancel: () => void; onSend: () => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  return (
    <Dialog title="栄養指導の依頼の下書きを破棄する" onCancel={busy ? undefined : onCancel} initialFocus={cancelRef}>
      <WindowPatient patient={patient} />
      <DialogContext>{encounterLine}</DialogContext>
      <p>{created ? '依頼の下書きを破棄します。破棄した下書きは戻せません（破棄したことは記録に残ります）。' : '書きかけの入力を消します。消した入力は戻せません。'}</p>
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={busy} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={busy} busyText="破棄しています…" onClick={onSend}>
            破棄する
          </Button>
        }
      />
    </Dialog>
  )
}

/** 取消の窓（nr-cancel.html）。 */
function CancelDialog({
  target: t,
  patient,
  encounterLine,
  now,
  onChange,
  onCancel,
  onSend,
}: {
  target: Cancel
  patient: PatientDetail
  encounterLine: string
  now: string
  onChange: (f: (c: Cancel) => Cancel) => void
  onCancel: () => void
  onSend: () => void
}) {
  const cancelRef: RefObject<HTMLButtonElement | null> = useRef(null)
  const radioName = useId()
  const sending = t.phase === 'sending'
  const unknown = t.phase === 'unknown'
  const fixed = t.phase !== 'input'
  const n = lengthOf(t.reason)
  const missing = t.cause === null || !hasVisibleText(t.reason)
  return (
    <Dialog title="栄養指導の依頼を取消にする" onCancel={sending ? undefined : onCancel} initialFocus={cancelRef}>
      <WindowPatient patient={patient} />
      <DialogContext>
        依頼を出した受付：{t.earlier === null ? encounterLine : `${formatServiceDate(t.earlier.serviceDate)}（ほかの受付。今開いている受付ではありません）`}　確定：{staffName(t.row.requestedBy)} {formatDateTime(t.row.finalizedAt)}
      </DialogContext>
      <p>この依頼を取消にします。取消にした依頼は元に戻せません。取消の印と理由が残ります。</p>
      {t.row.acceptance !== null && <Notice kind="warning">{tellText(t.row.acceptance, now)}</Notice>}
      <DialogBody label="取消にする依頼の内容と、取消の理由">
        <div className={styles.dialogStack}>
          <RequestTextList text={t.row} />
          <fieldset className={styles.causes} role="radiogroup" aria-labelledby={`${radioName}-legend`}>
            <legend id={`${radioName}-legend`}>取消の区分（必須）</legend>
            {(['mixup', 'other'] as const).map((c) => (
              <label key={c} className={styles.choice}>
                <input type="radio" name={radioName} checked={t.cause === c} disabled={fixed} onChange={() => onChange((x) => ({ ...x, cause: c }))} />
                {causeLabels[c]}
              </label>
            ))}
          </fieldset>
          {t.cause === 'mixup' && (
            <div>
              {reissueTexts.map((l) => (
                <p key={l} className={styles.line}>
                  {l}
                </p>
              ))}
            </div>
          )}
          <div className={styles.reason}>
            <TextArea
              label="取消の理由（必須）"
              hint={`取り違えた相手の患者の氏名・患者IDを書かないでください。${maxReasonLength}文字まで。`}
              error={n > maxReasonLength ? `${maxReasonLength}文字までで書いてください（今 ${n}文字）` : null}
              rows={2}
              value={t.reason}
              readOnly={fixed}
              onChange={(e) => {
                const reason = e.target.value
                onChange((x) => ({ ...x, reason }))
              }}
            />
          </div>
        </div>
      </DialogBody>
      {t.error !== null && <Notice kind="error"><ReopenText>{t.error}</ReopenText></Notice>}
      {unknown && <Notice kind="warning">取消できたか確かめられませんでした。［取消されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取消しません）。</Notice>}
      {t.phase === 'input' && missing && <DialogCannot>区分を選び、理由を入れると［取消にする］を押せます。</DialogCannot>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={sending} busyText="取消しています…" disabled={missing || n > maxReasonLength} onClick={onSend}>
            {unknown ? '取消されたか確かめる' : '取消にする'}
          </Button>
        }
      />
    </Dialog>
  )
}
