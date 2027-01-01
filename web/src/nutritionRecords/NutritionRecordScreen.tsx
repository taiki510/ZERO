// 栄養指導（N。docs/specs/nutrition-records.md 15.2〜15.7。見本 design/mocks/ng-start.html・ng-resume.html・ng-draft.html・ng-record.html ほか）。
// 管理栄養士が、開いている患者の受付に、栄養指導の記録を書き始める・書く・確定する・訂正する・取消す・破棄する。
// - 「開いた回」：開くたびに、枠がこの部品を作り直す（key に患者と開いた番号）。部品が消えた後に届いた応答は捨てる（HZ-007）。
// - 応答の patientId・encounterId を、開いている患者・頼んだ受付と照らし、違えば出さない。
// - 入力の欄を持つ書きかけは、いつも1つ。別の書きかけ・訂正を開くのは、今の入力を保存できてから（HZ-110・HZ-532）。
// - 送る患者・受付・記録は、画面に出している下書き・札のもの（ID は、読んだ応答のものをそのまま使う）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type PatientDetail, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { keptCautions } from '../records/keptCautions'
import { KeptInputs } from '../records/KeptInputs'
import { isEncounterStatus } from '../reception/api'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { useWindowGate } from '../shell/leaving'
import type { MergeWatch } from '../shell/mergeLoss'
import { Button, Dialog, DialogActions, formatTime, holdRepress, holdRepressKey, Notice, PatientNumber, StateLabel, Tabs, ZeroLook, type NoticeKind } from '../ui'
import { createRecord, fetchEncounterRecords, fetchLinkable, startCorrection, type EncounterRecords, type EncounterView, type FinalizedRecord, type Linkable, type MyDraft, type RequestLink } from './api'
import { conclude, type Conclusion, type Outcome } from './conclusion'
import { cannotFinalize, letterNames, type Letter } from './draftEdit'
import { DraftPane } from './DraftPane'
import styles from './nutrition.module.css'
import { RecordCards } from './RecordCards'
import { RecordWindowDialog, type RecordWindow } from './RecordWindows'
import { ReferencePane, type RequestsShown } from './ReferencePane'
import { DraftRows, DraftsPane, StartPane } from './StartPane'
import { afterRemovalText, deniedText, encounterText, isAfter, isToday, isUnclear, problemText, staffName, withoutRequestText } from './text'
import { useDraftEditor } from './useDraftEditor'
import { failureTextOf, readOnce, useRequestReads, type Failure } from './useReads'

/** どこから来たか（15.2 の「開いたときに出す面」）。 */
export type NutritionEntry =
  | { readonly kind: 'nav' }
  /** 依頼の画面（NQ1）で選んだ依頼。 */
  | { readonly kind: 'request'; readonly nutritionRequestId: string }
  /** 過去の記録（H）で選んだ自分の記録か下書き。 */
  | { readonly kind: 'record'; readonly encounterId: string; readonly recordId: string; readonly draft: boolean }

type Props = {
  patient: PatientDetail
  entry: NutritionEntry
  accessReason: string | null
  myName: string
  onBack: () => void
  /** 見出しの行の戻るボタンを、ほかの一覧へ戻る形に替える（［記録の下書き］の一覧から開いたとき。unfinalized-records.md 12.6）。 */
  back?: { readonly label: string; readonly run: () => void } | null
  /** 受付の記録を読み直した（作成・確定・破棄の後。左の列の下書きの件数を読み直す）。 */
  onDraftsChanged?: () => void
  onOpenLabResults: () => void
  /** ［過去の栄養指導をすべて見る］。 */
  onOpenHistory: () => void
  /** 画面を離れる前の保存（枠が呼ぶ）と、離れると失われるもの（保存していない入力・選ばなかった文）があるか。 */
  registerFlush: (flush: (() => Promise<NutritionFlushResult>) | null) => void
  onDirtyChange: (dirty: boolean) => void
  /** 画面のロックで消えるもの（まだ選んでいない欄・選ばなかった文）があるか。ロックを解いた後に枠が知らせる（#1598）。 */
  mergeWatch?: MergeWatch
}

/** 離れる前の保存の結果。saved：残さず保存できた。kept：選ばなかった文が残っている。 */
export type NutritionFlushResult = { readonly saved: boolean; readonly kept: boolean }

type View = { readonly kind: 'wait' } | { readonly kind: 'drafts' } | { readonly kind: 'start' } | { readonly kind: 'encounter'; readonly encounterId: string }
type Message = { readonly kind: NoticeKind; readonly text: string; readonly open?: { readonly encounterId: string; readonly recordId: string } }

const notSavedText = '今の書きかけを保存できていないため、開いていません。［書きかけ］のタブで直してください。'

export function NutritionRecordScreen({ patient, entry, accessReason, myName, onBack, back = null, onDraftsChanged, onOpenLabResults, onOpenHistory, registerFlush, onDirtyChange, mergeWatch }: Props) {
  const env = useContext(PatientsEnvContext)
  const statusLabels = useStatusLabels()
  const patientId = patient.patientId
  const [link, setLink] = useState<Linkable | null>(null)
  const [linkFailure, setLinkFailure] = useState<Failure | null>(null)
  const [records, setRecords] = useState<EncounterRecords | null>(null)
  /** 読んでいる・読めなかった受付（受付の記録）。 */
  const [recordsFailure, setRecordsFailure] = useState<{ readonly encounterId: string; readonly failure: Failure } | null>(null)
  const [view, setView] = useState<View>({ kind: 'wait' })
  const [tab, setTab] = useState<'draft' | 'done'>('draft')
  /** 書きかけのタブで、並びを出しているか（この受付の書きかけが2件以上のとき）。 */
  const [listing, setListing] = useState(false)
  const [picked, setPicked] = useState<string | null>(null)
  const [others, setOthers] = useState(false)
  const [request, setRequest] = useState<string | null | undefined>(entry.kind === 'request' ? entry.nutritionRequestId : undefined)
  /** 依頼の画面で選んで来た依頼（並びの注意に使う。［別の指導の記録を新しく書く］の後は使わない）。 */
  const [message, setMessage] = useState<Message | null>(null)
  const [busy, setBusy] = useState(false)
  /** 書きかけを開く前の読み直しを待っている。前の書きかけの欄を出さない（待つ間に打った文が、別の記録に入るか消える。HZ-110）。 */
  const [opening, setOpening] = useState(false)
  const [win, setWin] = useState<RecordWindow | null>(null)
  const [showsVoided, setShowsVoided] = useState(false)
  /** ［下書きを保存する］を押した回数（［入れる前に戻す］を消す合図。15.5）。 */
  const [saves, setSaves] = useState(0)
  const [focus, setFocus] = useState<{ readonly what: string; readonly n: number; readonly from: Element | null | 'anywhere' }>({ what: 'heading', n: 0, from: 'anywhere' })
  const editor = useDraftEditor(patientId, accessReason, win !== null, mergeWatch)
  /** 選ばなかった文が残っているまま、別の書きかけを開こうとした：確かめてから続ける。 */
  const [leavingKept, setLeavingKept] = useState<{ readonly go: () => void } | null>(null)
  const keptBoxRef = useRef<HTMLDivElement>(null)
  const alive = useRef(true)
  const linkRound = useRef(0)
  const recordsRound = useRef(0)
  const inFlight = useRef(false)
  /** 作成・訂正の開始の requestId（同じ選びの送り直しには同じものを使い、2つ作らない）。 */
  const createId = useRef<{ key: string; id: string; unclear: boolean } | null>(null)
  const screenRef = useRef<HTMLElement>(null)
  /** サーバーの時刻を読むまでの「本日」の基準。 */
  const [openedAt] = useState(() => new Date().toISOString())

  const editing = editor.editing
  const encounterId = view.kind === 'encounter' ? view.encounterId : null
  const shown = records !== null && records.encounterId === encounterId ? records : null
  const now = shown?.serverNow ?? link?.serverNow ?? openedAt

  const focusOn = useCallback((what: string) => setFocus((f) => ({ what, n: f.n + 1, from: 'anywhere' })), [])
  /**
   * 応答を待った後に移すとき：フォーカスが、押した所（from。消えるボタンなら渡さない）か body に残っているときだけ移す。
   * 待つ間に別の欄・タブへ移った職員のフォーカスは奪わない（続けて打った文字が欄に入らなくなる）。
   */
  const focusIfStill = useCallback((what: string, from: Element | null = null) => setFocus((f) => ({ what, n: f.n + 1, from })), [])
  const say = useCallback(
    (kind: NoticeKind, text: string, open?: Message['open']) => {
      setMessage({ kind, text, open })
      focusOn('message')
    },
    [focusOn],
  )
  // 操作の後のフォーカス（押したボタンは消える。UI-7-6）。印を付けた要素が出た描画で移す。
  useEffect(() => {
    // 窓が開いている間は、後ろの画面へ移さない（Esc も Tab も窓に届かなくなる）。閉じたときの行き先は窓が決める
    if (document.querySelector('[role="dialog"]') !== null) return
    const active = document.activeElement
    if (focus.from !== 'anywhere' && active !== null && active !== document.body && active !== focus.from) return
    const target = screenRef.current?.querySelector<HTMLElement>(`[data-focus="${CSS.escape(focus.what)}"]`) ?? screenRef.current?.querySelector<HTMLElement>('[data-focus="heading"]')
    target?.focus()
    if (focus.what.startsWith('card:')) target?.scrollIntoView?.({ block: 'start' })
  }, [focus])

  // ---- 読み ----

  const loadLink = useCallback(async (): Promise<Linkable | null> => {
    const mine = ++linkRound.current
    const read = await readOnce(
      env,
      () => fetchLinkable(patientId, accessReason),
      (v) => v.patientId === patientId,
    )
    if (!alive.current || mine !== linkRound.current) return null
    if (read.kind === 'loading') return null
    setLink(read.kind === 'ok' ? read.value : null)
    setLinkFailure(read.kind === 'ok' ? null : read)
    return read.kind === 'ok' ? read.value : null
  }, [env, patientId, accessReason])

  const loadRecords = useCallback(
    async (id: string): Promise<EncounterRecords | null> => {
      const mine = ++recordsRound.current
      const read = await readOnce(
        env,
        () => fetchEncounterRecords(id, accessReason),
        (v) => v.patientId === patientId && v.encounterId === id && v.encounter.encounterId === id,
      )
      if (!alive.current || mine !== recordsRound.current) return null
      if (read.kind === 'loading') return null
      setRecords(read.kind === 'ok' ? read.value : null)
      setRecordsFailure(read.kind === 'ok' ? null : { encounterId: id, failure: read })
      return read.kind === 'ok' ? read.value : null
    },
    [env, patientId, accessReason],
  )

  const onFailure = useCallback(
    (e: unknown) => {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
    },
    [env],
  )

  // ---- 面を開く ----

  const { open: openInEditor, close: closeEditor, save: saveDraftNow, peek, peekKept, dropKept } = editor
  const openDraftAgain = useRef<typeof openDraft>(null)
  /** 選ばなかった文が残っていれば、続ける前に確かめる（別の記録の面に出さない。HZ-006）。確かめを出したら true。 */
  const askKept = useCallback(
    (go: () => void): boolean => {
      if (peekKept().length === 0) return false
      setLeavingKept({
        go: () => {
          dropKept()
          go()
        },
      })
      return true
    },
    [peekKept, dropKept],
  )
  /**
   * 書きかけを開く。別の書きかけの入力が残っていれば、先に保存する（できなければ開かない）。
   * 保存した後は、読み直しを待つ前に前の欄を閉じる。
   * known は、今読んだばかりの記録だけを渡す。画面に残っている記録（shown）は、その後の保存より古いことがあり、前の内容と古い版で開いてしまう。
   */
  const openDraft = useCallback(
    async (inEncounter: string, recordId: string, known: EncounterRecords | null, focusTo: string): Promise<boolean> => {
      const before = peek()
      if (before !== null && before.recordId !== recordId && !(await saveDraftNow())) {
        if (alive.current) say('warning', notSavedText)
        return false
      }
      if (!alive.current) return false
      if (before?.recordId !== recordId && askKept(() => void openDraftAgain.current?.(inEncounter, recordId, null, focusTo))) return false
      setMessage(null)
      setTab('draft')
      setListing(false)
      setView({ kind: 'encounter', encounterId: inEncounter })
      // 同じ下書きを並びから開き直したときは、画面の入力をそのまま出す
      if (before?.recordId === recordId) {
        focusOn(focusTo)
        return true
      }
      closeEditor()
      setOpening(true)
      const r = known ?? (await loadRecords(inEncounter))
      if (!alive.current) return false
      setOpening(false)
      if (r === null) {
        focusOn('heading')
        return false
      }
      const draft = r.myDrafts.find((d) => d.recordId === recordId)
      if (draft === undefined) {
        say('warning', 'この書きかけは、もう残っていません（別の画面で確定または破棄されています）。')
        return false
      }
      openInEditor(draft, r.encounter)
      focusOn(focusTo)
      return true
    },
    [peek, saveDraftNow, askKept, closeEditor, loadRecords, openInEditor, say, focusOn],
  )
  useEffect(() => {
    openDraftAgain.current = openDraft
  }, [openDraft])

  const showStart = useCallback(
    (keep: { encounterId: string; today: boolean } | null) => {
      setView({ kind: 'start' })
      setMessage(null)
      if (keep !== null && !keep.today) {
        setOthers(true)
        setPicked(keep.encounterId)
      }
      focusOn('start')
    },
    [focusOn],
  )

  /** 開いたときに出す面を決める（15.2 の表。上から先に当たるもの）。 */
  const decide = useCallback(
    async (l: Linkable) => {
      const drafts = l.myOpenDrafts
      const today = l.encounters.filter((e) => isToday(e, l.serverNow) && e.status !== 'cancelled')
      const ofRequest = entry.kind === 'request' ? drafts.filter((d) => d.nutritionRequest?.nutritionRequestId === entry.nutritionRequestId) : []
      if (ofRequest.length === 1) return void (await openDraft(ofRequest[0].encounter.encounterId, ofRequest[0].recordId, null, 'heading'))
      if (entry.kind === 'nav' && drafts.length === 1 && today.length === 1 && drafts[0].encounter.encounterId === today[0].encounterId) {
        return void (await openDraft(today[0].encounterId, drafts[0].recordId, null, 'heading'))
      }
      if (drafts.length > 0) return setView({ kind: 'drafts' })
      if (entry.kind === 'nav' && today.length === 1) {
        const r = await loadRecords(today[0].encounterId)
        if (!alive.current) return
        if (r !== null && r.finalizedVersions.length > 0) {
          setTab('done')
          return setView({ kind: 'encounter', encounterId: today[0].encounterId })
        }
      }
      setView({ kind: 'start' })
    },
    [entry, openDraft, loadRecords],
  )

  const begin = useCallback(async () => {
    if (entry.kind === 'record') {
      setView({ kind: 'encounter', encounterId: entry.encounterId })
      const r = await loadRecords(entry.encounterId)
      if (r === null || !alive.current) return
      if (entry.draft) return void (await openDraft(entry.encounterId, entry.recordId, r, 'heading'))
      setTab('done')
      setShowsVoided(r.finalizedVersions.some((v) => v.recordId === entry.recordId && v.voiding !== null))
      focusOn(`card:${entry.recordId}`)
      return
    }
    const l = await loadLink()
    if (l !== null && alive.current) await decide(l)
  }, [entry, loadRecords, openDraft, loadLink, decide, focusOn])

  useEffect(() => {
    alive.current = true
    const rounds = [linkRound, recordsRound]
    void (async () => {
      await begin()
    })()
    return () => {
      alive.current = false
      for (const r of rounds) r.current++
    }
  }, [begin])

  // ---- 受付・依頼の選び ----

  const all = (link?.encounters ?? []).filter((e) => e.status !== 'cancelled')
  const today = all.filter((e) => isToday(e, now))
  const elsewhere = all.filter((e) => !isToday(e, now))
  const hasMyDraft = (id: string) => link?.myOpenDrafts.some((d) => d.encounter.encounterId === id) === true
  const autoEncounter = !others && today.length === 1 && !hasMyDraft(today[0].encounterId) ? today[0] : null
  const choices = others || today.length === 0 ? all : today
  const chosenEncounter: EncounterView | null = autoEncounter ?? choices.find((e) => e.encounterId === picked && !hasMyDraft(e.encounterId)) ?? null
  const startEncounterId = view.kind === 'start' ? (chosenEncounter?.encounterId ?? null) : null
  const startRecords = records !== null && records.encounterId === startEncounterId ? records : null
  const item = link?.items.find((i) => i.nutritionRequestId === request)
  /** 選べる依頼だけを「選んだ」と数える（一覧から消えた・受付の後に出された依頼を、選んだままにしない）。 */
  const chosenRequest = request === null ? null : item !== undefined && !isAfter(item, chosenEncounter) ? item.nutritionRequestId : undefined

  // 受付が決まったら、その受付の記録を読む（既にある記録に気づかずに書き始めさせない）。
  useEffect(() => {
    if (startEncounterId === null) return
    void (async () => {
      await loadRecords(startEncounterId)
    })()
  }, [startEncounterId, loadRecords])

  const cannotStart =
    chosenEncounter === null
      ? '受付を選んでください'
      : chosenRequest === undefined
        ? '依頼か「依頼なし」を選んでください'
        : startRecords === null
          ? recordsFailure?.encounterId === startEncounterId
            ? '受付の記録を確かめられていないため、書き始められません'
            : '受付の記録を確かめています'
          : startRecords.myDrafts.length > 0
            ? 'この受付には、あなたの書きかけがあります'
            : null

  /** 二重に送らない。 */
  const once = async (work: () => Promise<void>) => {
    if (inFlight.current) return
    inFlight.current = true
    setBusy(true)
    try {
      await work()
    } finally {
      inFlight.current = false
      if (alive.current) setBusy(false)
    }
  }
  const idFor = (key: string) => {
    if (createId.current?.key !== key) createId.current = { key, id: crypto.randomUUID(), unclear: false }
    return createId.current
  }

  const start = (): Promise<void> =>
    once(async () => {
      if (chosenEncounter === null || chosenRequest === undefined || askKept(() => void start())) return
      const target = chosenEncounter.encounterId
      const id = idFor(`create:${target}:${chosenRequest ?? ''}`)
      const unclearText = '書き始められたか確かめられませんでした。もう一度［栄養指導の記録を書き始める］を押してください。'
      setMessage(null)
      let problem: Problem | null = null
      try {
        const r = await createRecord(target, { requestId: id.id, patientId, nutritionRequestId: chosenRequest })
        if (!alive.current) return
        if (r.ok) {
          createId.current = null
          await openDraft(target, r.value.recordId, null, 'S')
          if (chosenRequest !== null) void reads.reload(chosenRequest)
          return
        }
        problem = r.problem
      } catch (e) {
        if (!alive.current) return
        onFailure(e)
        const denied = e instanceof ForbiddenError && !id.unclear
        if (!denied) id.unclear = true
        return say('error', denied ? deniedText : unclearText)
      }
      if (problem.type === 'open-draft-exists') {
        const existing = typeof problem.body.recordId === 'string' ? problem.body.recordId : null
        return say('warning', 'この受付には、あなたの書きかけの記録があります。新しい記録は作っていません。', existing === null ? undefined : { encounterId: target, recordId: existing })
      }
      const text = problemText(problem.type)
      if (isUnclear(problem) || text === null) {
        id.unclear = true
        return say('error', unclearText)
      }
      if (problem.type === 'nutrition-request-cancelled') {
        setRequest(undefined)
        void loadLink()
      }
      say('error', text)
    })

  // ---- 開いている受付 ----

  const encounter = shown?.encounter ?? (editing?.encounter.encounterId === encounterId ? editing.encounter : null)
  const myDrafts = shown?.myDrafts ?? []
  const done = shown?.finalizedVersions ?? []
  const here = editing !== null && editing.encounter.encounterId === encounterId ? editing : null
  const draftCount = Math.max(myDrafts.length, here === null ? 0 : 1)
  const hasTabs = draftCount > 0 && done.length > 0
  const side: 'draft' | 'done' = hasTabs ? tab : draftCount > 0 ? 'draft' : 'done'
  const liveCount = done.filter((r) => r.voiding === null).length
  const voidedCount = done.length - liveCount
  const writable = encounter !== null && encounter.status !== 'cancelled'

  /** 今出している下書き・札の依頼。空の並び（「依頼なし」）は、出している記録がどれも「依頼なし」のときだけにする（HZ-532）。 */
  const requestsShown = (): RequestsShown => {
    const idsOf = (rows: readonly { readonly nutritionRequest: RequestLink | null }[]) => [...new Set(rows.flatMap((r) => (r.nutritionRequest === null ? [] : [r.nutritionRequest.nutritionRequestId])))]
    if (opening) return 'waiting'
    if (side === 'draft' && here !== null) return idsOf([here])
    if (shown === null) return 'waiting'
    if (side === 'draft') return idsOf(myDrafts)
    const live = done.filter((r) => r.voiding === null)
    if (live.length > 0) return idsOf(live)
    // 取消した記録だけのとき：書き直すときに選ぶ依頼が分かるよう、取消した記録の依頼を出す
    const voided = idsOf(done)
    return voided.length > 0 ? voided : 'none-live'
  }
  const requestIds: RequestsShown =
    view.kind === 'encounter'
      ? requestsShown()
      : chosenRequest === undefined
        ? 'unpicked'
        : chosenRequest === null
          ? []
          : [chosenRequest]
  const reads = useRequestReads(typeof requestIds === 'string' ? [] : requestIds, patientId, accessReason)

  const selectTab = (id: string) => {
    const held = peek()
    if (id === 'done' && (held === null || held.held !== held.values)) void saveDraftNow() // 画面を離れるときと同じ保存（続けて重なったときは、職員が押すまで送らない。#1598）。保存できなくても、訂正・取消に着けるように切り替えは止めない（15.2）
    // 過去の記録から札で来たときは、まだ書きかけを開いていない。1件だけなら並びを挟まずに開く（フォーカスはタブに残す。15.12）
    const only = myDrafts.length === 1 ? myDrafts[0] : undefined
    if (id !== 'done' && only !== undefined && shown !== null && peek() === null) {
      const openOnly = () => {
        setTab('draft')
        setListing(false)
        openInEditor(only, shown.encounter)
      }
      if (!askKept(openOnly)) openOnly()
      return
    }
    setTab(id === 'done' ? 'done' : 'draft')
  }

  /** 手で保存した後：保存できなかったら、その理由（欄の上の知らせか、誤りのある欄）へフォーカスを移す（15.11・15.12）。from は、押した後にフォーカスがあった所。 */
  const showWhyNotSaved = (saved: boolean, from: Element | null) => {
    const e = peek()
    if (saved || !alive.current || e === null) return
    if (e.ended !== null) focusIfStill('ended', from)
    else if (e.unread !== null || e.choosing !== null) focusIfStill('conflict', from)
    else if (e.timeError !== null) focusIfStill('time', from)
    else if (e.minutesError !== null) focusIfStill('minutes', from)
  }
  const manualSave = async () => {
    setMessage(null)
    setSaves((n) => n + 1)
    const pressed = document.activeElement
    const merges = peek()?.merges
    const saved = await saveDraftNow()
    // 取り込みの知らせは、その後に改めて押して保存できたら消す（きっかけになった押しと、その保存し直しでは消さない）
    if (saved && alive.current && peek()?.merges === merges) editor.clearView()
    showWhyNotSaved(saved, pressed)
  }
  /** ［選んだ内容で書き続ける］：選んだ文を欄に入れ、選ばなかった文を残して、すぐ保存する（visit-flow.md 14.6.1 の3・4）。 */
  const resumeWriting = async (click: { readonly detail: number; readonly clientX: number; readonly clientY: number }) => {
    const first = editor.applyPicks()
    if (first === null) return
    setMessage(null)
    const to = first in letterNames ? letterNames[first as Letter] : first
    focusOn(to)
    // 同じ場所に［テンプレート］が戻る。続けての押しを当てない（UI-5-6）
    if (click.detail === 0) holdRepressKey()
    else holdRepress(click)
    const written = peek()?.values
    const saved = await saveDraftNow()
    // 移した先の欄に残っていても、待つ間に書き足していれば、書いている途中なので移さない
    showWhyNotSaved(saved, peek()?.values === written ? (screenRef.current?.querySelector(`[data-focus="${to}"]`) ?? null) : null)
  }
  // 選ぶ欄が出ると、書いていた欄が消える。フォーカスが body に落ちたら、知らせへ移す（UI-7-6）
  const choosingSet = editor.editing?.choosing?.set
  useEffect(() => {
    const active = document.activeElement
    if (choosingSet === undefined || document.querySelector('[role="dialog"]') !== null || (active !== null && active !== document.body)) return
    screenRef.current?.querySelector<HTMLElement>('[data-focus="conflict"]')?.focus()
  }, [choosingSet])
  // 重なった知らせが欄の上に出ると、その分だけ欄が下がる。打っている欄が面の外へ出たら、見える所まで送る（U4。visit-flow.md 14.6.1 の2。フォーカスは動かさない）
  const mergeCount = editor.editing?.merges
  const notRead = (editor.editing?.unread ?? null) !== null
  useLayoutEffect(() => {
    const active = document.activeElement
    if (active instanceof HTMLElement && active.matches('input, textarea') && screenRef.current?.contains(active) === true) active.scrollIntoView?.({ block: 'nearest' })
  }, [mergeCount, notRead])
  const reread = async () => {
    await editor.refresh()
    const e = peek()
    if (!alive.current || e === null) return
    if (e.ended !== null) focusIfStill('ended')
    else if (e.unread !== null || e.choosing !== null) focusIfStill('conflict')
    else {
      focusIfStill('merge')
      showWhyNotSaved(await saveDraftNow(), null)
    }
  }
  /** 重なったために、頼んだ操作を止めた：知らせに書き、そこへ移す（読む前に、続けての Enter で次の操作を始めない）。 */
  const tellStopped = (stopped: 'finalize' | 'discard') => {
    editor.stopFor(stopped)
    const e = peek()
    focusOn(e !== null && (e.unread !== null || e.choosing !== null) ? 'conflict' : 'merge')
    holdRepressKey()
  }

  const askFinalize = (clicks: number) => {
    const e = peek()
    if (e === null || !editor.guard.takes(clicks) || cannotFinalize(e) !== null) return
    setMessage(null)
    setWin({ kind: 'finalize', editing: e, current: e.versionNumber > 1 ? (done.find((r) => r.recordId === e.recordId) ?? null) : null, cautions: keptCautions(editor.kept) })
  }
  const windowGate = useWindowGate()
  const askDiscard = (clicks: number) =>
    once(async () => {
      if (!editor.guard.takes(clicks)) return
      const before = peek()
      const mayOpen = windowGate()
      const pressed = document.activeElement
      await saveDraftNow() // 送っている途中の保存を終わらせ、版をそろえる。保存できなくても破棄は止めない
      const e = peek()
      if (!alive.current || e === null) return
      // 保存を送って、別の画面で確定・破棄されていたと分かった：破棄の窓を出さず、欄の知らせを読ませる
      if (e.ended !== null) return focusIfStill('ended', pressed)
      // 保存を待つ間に、別の画面の保存と重なった：読んでいない内容を破棄させない（選ぶ欄があるときも、読み直せなかったときも）
      if (e.merges !== before?.merges || (e.unread !== null && before.unread === null)) return tellStopped('discard')
      // 待つ間に離れようとした・ほかの窓が出た：破棄の窓を開かない（UI-5-11。#1322）
      if (!mayOpen()) return focusIfStill('discard', pressed)
      setMessage(null)
      flushSync(() => setWin({ kind: 'discard', editing: e }))
    })

  const correct = (r: FinalizedRecord): Promise<void> =>
    once(async () => {
      if (encounterId === null) return
      if (peek() !== null && !(await saveDraftNow())) {
        if (alive.current) say('warning', notSavedText)
        return
      }
      if (!alive.current || askKept(() => void correct(r))) return
      setMessage(null)
      const id = idFor(`correct:${r.recordId}:${r.versionId}`)
      try {
        const made = await startCorrection(r.recordId, { requestId: id.id, patientId, encounterId, baseVersionId: r.versionId })
        if (!alive.current) return
        if (made.ok) {
          createId.current = null
          await openDraft(encounterId, made.value.recordId, null, 'reason')
          return
        }
        const p = made.problem
        if (isUnclear(p)) say('error', '訂正を始められたか確かめられませんでした。もう一度［訂正する］を押してください。')
        else if (p.type === 'open-draft-exists') say('warning', '訂正の下書きが既にあります。［書きかけの訂正を開く］を押してください。')
        else if (p.type === 'version-not-latest') say('warning', 'この記録は、別の画面で訂正されています。今の版を読み込みました。内容を確かめてください。')
        else if (p.type === 'record-voided') say('warning', 'この記録は、別の画面で取消されています。')
        else say('error', problemText(p.type) ?? '訂正を始められませんでした。記録を読み直しました。今の状態を確かめてください。')
        if (!isUnclear(p)) await loadRecords(encounterId)
      } catch (e) {
        if (!alive.current) return
        onFailure(e)
        say('error', e instanceof ForbiddenError ? deniedText : '訂正を始められたか確かめられませんでした。もう一度［訂正する］を押してください。')
      }
    })

  // ---- 窓の結果 ----

  /** 何が起きたかを書き、残った記録の面を出す。r が null なら読み直せていない（状態は出さず、読み直しを頼む）。 */
  const settle = async (w: RecordWindow, c: Conclusion, r: EncounterRecords | null) => {
    setWin(null)
    if (!c.ended) return say(c.notice, c.text)
    if (w.kind !== 'void') editor.close()
    setListing(false)
    setTab(w.kind !== 'void' && r !== null && r.finalizedVersions.length === 0 ? 'draft' : 'done')
    if (c.voided) setShowsVoided(true)
    const link_ = w.kind === 'void' ? w.record.nutritionRequest : w.editing.nutritionRequest
    let text = c.text
    say(c.notice, text)
    if (r !== null && r.finalizedVersions.length === 0 && r.myDrafts.length === 0) {
      // 破棄して何も残らなければ、書き始める前に戻る（15.7 の「操作の後に出す面」）
      setRequest(undefined)
      setView({ kind: 'start' })
      setOthers(!isToday(r.encounter, r.serverNow))
      setPicked(r.encounterId)
      await loadLink()
    }
    if (!alive.current) return
    if (link_ === null) return
    const detail = await reads.reload(link_.nutritionRequestId)
    if (!alive.current) return
    if (c.removed && detail !== null) {
      text += afterRemovalText(detail.records, (r?.myDrafts.length ?? 0) > 0)
      setMessage((m) => (m === null ? m : { ...m, text }))
    }
  }

  /** 別の画面で先に保存されていた（409 draft-revision-conflict）：窓を閉じ、取り込んで、確定・破棄を止めたことを知らせる。 */
  const showConflict = async (w: RecordWindow) => {
    setWin(null)
    await editor.refresh()
    if (!alive.current) return
    // 読み直したら、もう確定・破棄されていた：欄の知らせ（もう保存できない）に任せ、「先に保存しています」と食い違わせない
    if (peek()?.ended != null) focusOn('ended')
    else tellStopped(w.kind === 'discard' ? 'discard' : 'finalize')
  }
  const conflicted = (w: RecordWindow, o: Outcome | null) => w.kind !== 'void' && o?.kind === 'refused' && o.problem.type === 'draft-revision-conflict'

  const onOutcome = async (w: RecordWindow, o: Outcome) => {
    if (encounterId === null) return
    if (o.kind === 'denied') {
      setWin(null)
      return say('error', deniedText)
    }
    if (conflicted(w, o)) return showConflict(w)
    const r = await loadRecords(encounterId)
    if (alive.current) await settle(w, conclude(w, o, r), r)
  }

  /** 結果が分からない後：送り直しの結果と、読み直した状態で決める。 */
  const onCheck = async (w: RecordWindow, o: Outcome | null): Promise<boolean> => {
    if (encounterId === null) return false
    if (conflicted(w, o)) {
      await showConflict(w)
      return true
    }
    const r = await loadRecords(encounterId)
    if (!alive.current) return true
    if (r === null && o?.kind !== 'done') return false
    await settle(w, conclude(w, o, r), r)
    return true
  }

  // ---- 枠への知らせ ----

  useEffect(() => {
    registerFlush(async () => {
      const saved = await saveDraftNow()
      return { saved, kept: peekKept().length > 0 }
    })
    return () => registerFlush(null)
  }, [registerFlush, saveDraftNow, peekKept])
  const dirty = editor.dirty
  const keepsText = editor.kept.length > 0
  useEffect(() => {
    onDirtyChange(dirty || keepsText)
  }, [dirty, keepsText, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])
  useEffect(() => {
    if (records !== null) onDraftsChanged?.()
  }, [records, onDraftsChanged])
  // この受付の記録を開けた：前のロックで失われた文の知らせ（枠の上）は、役目を終える
  const openedIn = shown?.encounterId ?? null
  const onShown = mergeWatch?.shown
  useEffect(() => {
    if (openedIn !== null) onShown?.(openedIn)
  }, [openedIn, onShown])

  // ---- 描画 ----

  const headEncounter = view.kind === 'encounter' ? encounter : view.kind === 'start' ? chosenEncounter : null
  const failure = view.kind === 'encounter' ? (shown === null && recordsFailure?.encounterId === encounterId ? recordsFailure.failure : null) : linkFailure
  const startFailure = view.kind === 'start' && startRecords === null && recordsFailure?.encounterId === startEncounterId ? recordsFailure.failure : null

  const rereadAll = async () => {
    setMessage(null)
    if (view.kind === 'encounter') await loadRecords(view.encounterId)
    else {
      const l = await loadLink()
      if (l === null || !alive.current) return
      if (view.kind === 'start') {
        if (startEncounterId !== null) await loadRecords(startEncounterId)
      } else await decide(l)
    }
  }

  /** 読み直せたら［読み直す］は消える。 */
  const rereadThenFocus = async (read: () => Promise<unknown>) => {
    await read()
    if (alive.current) focusIfStill('heading')
  }

  const keptInputs = (
    <KeptInputs
      inputs={editor.kept}
      boxRef={keptBoxRef}
      onRemove={(id) => {
        editor.removeKept(id)
        // 押したボタンは窓ごと消える。フォーカスが body に落ちていたら、残りの文、なければ S の欄（なければ画面の見出し）へ移す（UI-7-6）
        window.setTimeout(() => {
          if (document.activeElement !== null && document.activeElement !== document.body) return
          if (keptBoxRef.current !== null) keptBoxRef.current.focus()
          else focusOn('S')
        }, 0)
      }}
    />
  )
  const draftPanel =
    here !== null && !listing ? (
      <DraftPane
        key={`${here.recordId}:${here.versionNumber}:${here.attemptNumber}`}
        editor={editor}
        editing={here}
        now={now}
        patient={patient}
        paused={win !== null || busy || !writable}
        saves={saves}
        kept={keptInputs}
        onResume={(click) => void resumeWriting(click)}
        onReread={() => void reread()}
        onDrop={() => {
          editor.close()
          setListing(false)
          focusOn('heading')
          void rereadAll()
        }}
      />
    ) : (
      <div className={styles.pad}>
        <h2 tabIndex={-1} data-focus="list" className={styles.listTitle}>
          この受付の書きかけ
        </h2>
        <DraftRows rows={myDrafts} encounterOf={() => shown?.encounter ?? null} chosen={null} now={now} onOpen={(row) => void openDraft(encounterId ?? '', row.recordId, null, 'S')} />
      </div>
    )
  const donePanel = (
    <RecordCards
      patient={patient}
      accessReason={accessReason}
      records={done}
      myDrafts={myDrafts}
      myName={myName}
      now={now}
      writable={writable}
      busy={busy}
      showsVoided={showsVoided}
      onCorrect={(r) => void correct(r)}
      onVoid={(r) => {
        setMessage(null)
        setWin({ kind: 'void', record: r })
      }}
      onOpenCorrection={(r) => void openDraft(encounterId ?? '', r.recordId, null, 'reason')}
    />
  )
  const draftLabel = `書きかけ（${draftCount}件${dirty ? '・保存していない入力あり' : ''}）`
  const doneLabel = `確定した記録（${liveCount}件${voidedCount > 0 ? `・取消 ${voidedCount}件` : ''}）`
  const windowRequest = win === null ? null : win.kind === 'void' ? win.record.nutritionRequest : win.editing.nutritionRequest
  const reason = here === null ? null : cannotFinalize(here)

  return (
    <ZeroLook>
      <section className={styles.screen} aria-labelledby="nutrition-record-title" ref={screenRef}>
        <div className={styles.head}>
          <h1 id="nutrition-record-title" tabIndex={-1} data-focus="heading" className={styles.title}>
            栄養指導　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
          </h1>
          {headEncounter !== null && (
            <>
              <span>{encounterText(headEncounter, now)}</span>
              <span>
                受付の状態 <StateLabel kind="plain">{isEncounterStatus(headEncounter.status) ? statusLabels[headEncounter.status] : `不明な状態（${headEncounter.status}）`}</StateLabel>
              </span>
            </>
          )}
          <span className={styles.spacer} />
          <Button onClick={back?.run ?? onBack}>{back?.label ?? '栄養指導の一覧に戻る'}</Button>
        </div>
        <div className={styles.grid}>
          <ReferencePane patient={patient} accessReason={accessReason} requests={requestIds} reads={reads} encounter={headEncounter} onOpenLabResults={onOpenLabResults} onOpenHistory={onOpenHistory} />
          <div className={styles.pane} role="region" aria-label="栄養指導の記録">
            {message !== null && (
              <div tabIndex={-1} data-focus="message">
                <Notice kind={message.kind}>
                  {message.text}
                  {message.open !== undefined && (
                    <>
                      {' '}
                      <Button onClick={() => void openDraft(message.open?.encounterId ?? '', message.open?.recordId ?? '', null, 'S')}>書きかけの記録を開く</Button>
                    </>
                  )}
                </Notice>
              </div>
            )}
            {/* 確定・破棄して欄がなくなった後も、選ばなかった文は、消すか離れるまで残す */}
            {editing === null && keptInputs}
            <div className={styles.paneBody}>
              {failure !== null && !opening ? (
                <div className={styles.pad}>
                  <Notice kind="error">
                    {failure.kind === 'wrong' || failure.kind === 'denied' || view.kind === 'encounter'
                      ? failureTextOf(failure, '栄養指導の記録を読み込めませんでした')
                      : '書きかけの記録があるか確かめられませんでした。'}{' '}
                    {failure.kind !== 'wrong' && <Button onClick={() => void rereadThenFocus(rereadAll)}>読み直す</Button>}
                  </Notice>
                </div>
              ) : opening || view.kind === 'wait' || (view.kind === 'encounter' && shown === null && here === null) || (view.kind !== 'encounter' && link === null) ? (
                <p role="status">栄養指導の記録を読み込んでいます…</p>
              ) : view.kind === 'drafts' && link !== null ? (
                <DraftsPane
                  link={link}
                  chosen={entry.kind === 'request' && !link.myOpenDrafts.some((d) => d.nutritionRequest?.nutritionRequestId === entry.nutritionRequestId) ? (link.items.find((i) => i.nutritionRequestId === entry.nutritionRequestId) ?? null) : null}
                  today={today}
                  onOpen={(d) => void openDraft(d.encounter.encounterId, d.recordId, null, 'S')}
                  onNew={() => showStart(null)}
                />
              ) : view.kind === 'start' && link !== null ? (
                <div className={styles.pad}>
                  {startFailure !== null && (
                    <Notice kind="error">
                      {failureTextOf(startFailure, '受付の記録を読み込めませんでした')}{' '}
                      {startFailure.kind !== 'wrong' && startEncounterId !== null && <Button onClick={() => void rereadThenFocus(() => loadRecords(startEncounterId))}>読み直す</Button>}
                    </Notice>
                  )}
                  <StartPane
                    link={link}
                    autoEncounter={autoEncounter}
                    choices={choices}
                    picked={picked}
                    onPick={setPicked}
                    canShowOthers={!others && today.length > 0 && elsewhere.length > 0}
                    onShowOthers={() => {
                      setOthers(true)
                      setPicked(null)
                      focusOn('start')
                    }}
                    request={chosenRequest === undefined ? undefined : request}
                    onRequest={setRequest}
                    encounter={chosenEncounter}
                    summary={startRecords === null ? null : { finalizedCount: startRecords.finalizedVersions.filter((r) => r.voiding === null).length, otherAuthors: startRecords.otherDrafts.map((d) => staffName(d.author)) }}
                    onOpenDraft={(e, r) => void openDraft(e, r, null, 'S')}
                    onShowRecords={() => {
                      if (startEncounterId === null) return
                      setMessage(null)
                      setTab('done')
                      setView({ kind: 'encounter', encounterId: startEncounterId })
                      focusOn('heading')
                    }}
                    onOpenWorklist={onBack}
                  />
                </div>
              ) : hasTabs ? (
                <>
                  <Tabs
                    label="栄養指導の記録"
                    fill
                    selectedId={side}
                    onSelect={selectTab}
                    tabs={[
                      { id: 'draft', label: draftLabel, panel: draftPanel },
                      { id: 'done', label: doneLabel, panel: donePanel },
                    ]}
                  />
                </>
              ) : side === 'draft' ? (
                draftPanel
              ) : (
                donePanel
              )}
            </div>
            {view.kind === 'encounter' && side === 'draft' && here !== null && !listing && myDrafts.length > 1 && (
              <div className={styles.toList}>
                <Button
                  variant="quiet"
                  onClick={() => {
                    setMessage(null)
                    setListing(true)
                    focusOn('list')
                  }}
                >
                  書きかけの並びに戻る
                </Button>
              </div>
            )}
          </div>
        </div>
        <div className={view.kind === 'start' ? `${styles.foot} ${styles.footStart}` : styles.foot}>
          {view.kind === 'start' && failure === null && link !== null && link.encounters.length > 0 && (
            <>
              <span className={styles.chosen}>{chosenRequest === null ? withoutRequestText(link) : item !== undefined && chosenRequest !== undefined ? `依頼：${staffName(item.requestedBy)}　${item.purpose}` : ''}</span>
              {cannotStart !== null && <span>{cannotStart}</span>}
              <Button variant="primary" busy={busy} disabled={cannotStart !== null} onClick={() => void start()}>
                栄養指導の記録を書き始める
              </Button>
            </>
          )}
          {view.kind === 'start' && link !== null && link.encounters.length === 0 && <Button onClick={() => void rereadThenFocus(rereadAll)}>読み直す</Button>}
          {view.kind === 'encounter' && side === 'draft' && here !== null && !listing && writable && (
            <>
              <Button variant="primary" disabled={here.ended !== null || here.choosing !== null} onClick={() => void manualSave()}>
                下書きを保存する
              </Button>
              <span role="status" className={`${styles.sub} ${styles.saveState}`}>
                {here.choosing !== null ? 'まだ保存していません' : here.saving ? '保存しています…' : dirty ? '保存していない入力があります' : here.savedHere ? `保存しました（${formatTime(here.lastDraftedAt)}）` : `最後に保存 ${formatTime(here.lastDraftedAt)}`}
              </span>
              <Button data-focus="discard" disabled={busy || here.ended !== null || here.choosing !== null} onClick={(x) => void askDiscard(x.detail)}>
                {here.versionNumber > 1 ? '訂正をやめる（下書きを破棄）' : '下書きを破棄する'}
              </Button>
              <span className={styles.finalize}>
                {reason !== null && <span className={styles.sub}>{reason}</span>}
                <Button variant="heavy" disabled={reason !== null || here.saving} onClick={(x) => askFinalize(x.detail)}>
                  {here.versionNumber > 1 ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する'}
                </Button>
              </span>
            </>
          )}
          {view.kind === 'encounter' && side === 'done' && shown !== null && !opening && (
            <>
              {voidedCount > 0 && (
                <>
                  <span>取消 {voidedCount}件</span>
                  <Button aria-expanded={showsVoided} onClick={() => setShowsVoided((v) => !v)}>
                    {showsVoided ? '取消した記録を閉じる' : '取消した記録を見る'}
                  </Button>
                </>
              )}
              {shown.otherDrafts.length > 0 && <span>下書きあり（{shown.otherDrafts.map((d) => staffName(d.author)).join('、')}）</span>}
              <Button onClick={() => void rereadAll()}>読み直す</Button>
              <span className={styles.spacer} />
              {writable &&
                (draftCount > 0 ? (
                  <span>新しい記録は、書きかけを確定するか破棄した後に書き始められます。</span>
                ) : (
                  <Button
                    onClick={() => {
                      setRequest(undefined)
                      showStart({ encounterId: shown.encounterId, today: isToday(shown.encounter, shown.serverNow) })
                      void loadLink()
                    }}
                  >
                    別の栄養指導の記録を書く
                  </Button>
                ))}
            </>
          )}
        </div>
        {win !== null && encounter !== null && (
          <RecordWindowDialog
            key={`${win.kind}:${win.kind === 'void' ? win.record.versionId : `${win.editing.recordId}:${win.editing.revision}`}`}
            window={win}
            patient={patient}
            encounter={encounter}
            request={windowRequest === null ? null : reads.of(windowRequest.nutritionRequestId)}
            now={now}
            onCancel={() => {
              setWin(null)
              // 保存の応答を待ってから開いた破棄の窓は、待つ間に押せなくなったボタンからフォーカスが body に落ちていて、窓だけでは戻せない
              if (win.kind === 'discard') focusIfStill('discard')
            }}
            onOutcome={(o) => void onOutcome(win, o)}
            onCheck={(o) => onCheck(win, o)}
            onFailure={onFailure}
          />
        )}
        {leavingKept !== null && (
          <Dialog title="別の書きかけを開く前に確かめてください" onCancel={() => setLeavingKept(null)}>
            <p>選ばなかった文が、記録の面に残っています。別の書きかけを開くと消えます。要る文は、先に写してください。</p>
            <DialogActions
              cancel={<Button onClick={() => setLeavingKept(null)}>この記録に残る</Button>}
              action={
                <Button
                  variant="heavy"
                  onClick={() => {
                    setLeavingKept(null)
                    leavingKept.go()
                  }}
                >
                  文を消して開く
                </Button>
              }
            />
          </Dialog>
        )}
      </section>
    </ZeroLook>
  )
}

export type { MyDraft }
