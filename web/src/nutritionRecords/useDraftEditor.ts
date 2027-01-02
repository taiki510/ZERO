// 栄養指導の下書きの保存（docs/specs/nutrition-records.md 15.2・15.5・15.11）。
// - 入力の欄を持つ書きかけは、いつも1つ。別の書きかけを開くのは、今の入力を保存できてから（画面 NutritionRecordScreen が守る）。
// - 保存は1つずつ送る。待つ間に書き足した分は、続けてもう一度送る（応答の内容と画面の入力を取り違えない）。
// - 部品が消えた後（患者・画面を移った後）に届いた応答は捨てる。
// - 別の画面の保存と重なったら、読み直して欄ごとに決め、残った入力を1回だけ保存し直す（#1598、HZ-110。visit-flow.md 14.6.1）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { unchosenInputs, withoutMark, type Side, type Stopped } from '../records/draftMerge'
import type { KeptInput } from '../records/KeptInputs'
import { usePressGuard, type PressGuard } from '../records/pressGuard'
import { useTypingSettled } from '../records/useTypingSettled'
import type { MergeWatch } from '../shell/mergeLoss'
import { fetchEncounterRecords, saveDraft, type EncounterView, type MyDraft } from './api'
import { absorb, contentToSave, inputErrors, isDirty, nothingToSend, settled, toEditing, withPicks, withStopped, withUnknown, type Editing, type Values } from './draftEdit'
import { deniedText, problemText } from './text'

/** 自動の保存：最後の入力から3秒（診察画面の記録と同じ）。 */
const autosaveDelayMs = 3000

const failedText = '保存できませんでした。入力は残っています。通信を確かめて、もう一度［下書きを保存する］を押してください。'

export type DraftEditor = {
  readonly editing: Editing | null
  readonly dirty: boolean
  /** 今の入力（描画を待たずに見る）。 */
  readonly peek: () => Editing | null
  readonly open: (draft: MyDraft, encounter: EncounterView) => void
  readonly close: () => void
  readonly change: (over: Partial<Values>) => void
  /** 保存していない入力を保存する。残さず保存できたら true。 */
  readonly save: () => Promise<boolean>
  /** 両方の画面で変わった欄の、残す文を選ぶ／選んだ内容を欄に入れて、選ばなかった文を残す（最初に選んだ欄の key。まだ選び終えていなければ null）。 */
  readonly pick: (key: string, side: Side) => void
  readonly applyPicks: () => keyof Values | null
  /** 重なったために、頼んだ操作を止めたことを知らせに書く。 */
  readonly stopFor: (stopped: Stopped) => void
  /** 取り込んだことの知らせと印を消す。 */
  readonly clearView: () => void
  /** 選ばなかった文。別の書きかけを開く前に dropKept で捨てる（別の記録の面に出さない。HZ-006）。確定・破棄の後も、消すか離れるまで残す。 */
  readonly kept: readonly KeptInput[]
  readonly peekKept: () => readonly KeptInput[]
  readonly removeKept: (id: number) => void
  readonly dropKept: () => void
  /** 重なって画面が替わった直後の、続けての押しを受けない守り。 */
  readonly guard: PressGuard
  /** 別の画面で先に保存・確定・破棄されていないかを読み直す（保存・確定が断られたとき）。 */
  readonly refresh: () => Promise<void>
}

export function useDraftEditor(patientId: string, accessReason: string | null, paused: boolean, mergeWatch: MergeWatch | undefined): DraftEditor {
  const env = useContext(PatientsEnvContext)
  const [editing, setEditing] = useState<Editing | null>(null)
  const now = useRef<Editing | null>(null)
  const alive = useRef(true)
  const running = useRef<Promise<boolean> | null>(null)
  const guard = usePressGuard()
  const typingSettled = useTypingSettled()
  const [kept, setKept] = useState<readonly KeptInput[]>([])
  const keptNow = useRef<readonly KeptInput[]>([])
  const keptId = useRef(0)
  const watch = useRef(mergeWatch)
  useLayoutEffect(() => {
    watch.current = mergeWatch
  })
  /** 画面のロックで消えるもの（選んでいない欄・選ばなかった文・まだ片付いていない重なり）があるかを、描き直しを待たずに枠へ知らせる。 */
  const told = useRef<string | null>(null)
  const tell = useCallback(() => {
    const e = now.current
    const id = e?.encounter.encounterId ?? told.current
    if (told.current !== null && told.current !== id) watch.current?.set(told.current, false)
    told.current = id
    if (id !== null) watch.current?.set(id, e?.unsettled === true || keptNow.current.length > 0)
  }, [])
  useEffect(
    () => () => {
      if (told.current !== null) watch.current?.set(told.current, false)
    },
    [],
  )
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  const put = useCallback((next: Editing | null) => {
    now.current = next
    setEditing(next)
    tell()
  }, [tell])
  const changeKept = useCallback(
    (next: readonly KeptInput[]) => {
      keptNow.current = next
      setKept(next)
      tell()
    },
    [tell],
  )
  const patch = useCallback(
    (over: Partial<Editing>) => {
      if (now.current !== null) put({ ...now.current, ...over })
    },
    [put],
  )

  /** 別の画面で保存・確定・破棄されていた：今の内容を読み、欄ごとに決めて当てる。読めなければ、自分の入力のまま残す。 */
  const lookAgain = useCallback(
    async (e: Editing, at: string | null) => {
      patch({ unsettled: true })
      let latest: MyDraft | null = null
      let gone = false
      try {
        const r = await fetchEncounterRecords(e.encounter.encounterId, accessReason)
        if (r.ok && r.value.patientId === patientId && r.value.encounterId === e.encounter.encounterId) {
          latest = r.value.myDrafts.find((d) => d.recordId === e.recordId && d.versionNumber === e.versionNumber && d.attemptNumber === e.attemptNumber) ?? null
          gone = latest === null
        }
      } catch (error) {
        if (error instanceof UnauthorizedError) env.onUnauthorized()
      }
      // 日本語の変換の途中の文字で比べない・欄を替えて変換を壊さない
      if (latest !== null) await typingSettled()
      if (!alive.current || now.current?.opened !== e.opened) return
      if (gone) patch({ ended: 'この下書きは、別の画面で確定または破棄されています。この入力は、もう保存できません。要る文を写してから、［入力を捨てて読み直す］を押してください。', unread: null, unsettled: false })
      else if (latest === null) patch({ unread: { at, stopped: now.current.unread?.stopped ?? null } })
      else {
        // 待つ間に書いた文も入れるため、この時点の入力で決める
        put(absorb(now.current, latest))
        guard.arm()
      }
    },
    [accessReason, patientId, env, patch, put, typingSettled, guard],
  )

  const loop = useCallback(async (): Promise<boolean> => {
    /** この保存の中で、もう保存し直したか（1回だけ。別の画面と保存し合い続けない）。 */
    let retried = false
    for (;;) {
      const e = now.current
      if (e === null) return true
      if (!isDirty(e)) {
        put(settled(e))
        return true
      }
      if (e.ended !== null || e.unread !== null || e.choosing !== null) return false
      const errors = inputErrors(e)
      if (nothingToSend(e)) {
        patch(errors)
        return false
      }
      const { reason, ...content } = contentToSave(e)
      patch({ saving: true, failure: null, held: null, ...errors })
      try {
        const r = await saveDraft(e.recordId, { patientId, encounterId: e.encounter.encounterId, versionNumber: e.versionNumber, attemptNumber: e.attemptNumber, expectedRevision: e.revision, ...content, ...(e.versionNumber > 1 ? { correctionReason: reason } : {}) })
        // ロックの後に届いた：読み直しも保存もせず、重なっていたことだけを枠に知らせる
        if (!alive.current && !r.ok && r.problem.type === 'draft-revision-conflict') watch.current?.late(e.encounter.encounterId)
        if (!alive.current || now.current?.opened !== e.opened) return false
        if (r.ok) {
          patch({ unsettled: false, unknown: [], saved: { ...content, reason }, revision: r.value.revision, lastDraftedAt: r.value.lastDraftedAt, outside: r.value.clinicalAtOutsideServiceDate, savedHere: true })
          continue
        }
        const p = r.problem
        if (p.type === 'draft-revision-conflict') {
          await lookAgain(e, typeof p.body.lastDraftedAt === 'string' ? p.body.lastDraftedAt : null)
          if (!alive.current || now.current?.opened !== e.opened) return false
          if (now.current.merges === e.merges || now.current.choosing !== null) return false
          if (!retried) {
            retried = true
            continue
          }
          if (!isDirty(now.current)) return true
          patch({ held: now.current.values })
        } else if (p.type === 'draft-already-finalized' || p.type === 'draft-discarded' || p.type === 'draft-not-found' || p.type === 'record-voided') {
          await lookAgain(e, null)
        } else if (p.type === 'guidance-minutes-out-of-range') {
          patch({ minutesError: '1〜600 の整数で入れてください。' })
        } else if (p.status === 400 && p.errors.clinicalAt !== undefined) {
          patch({ timeError: '今より後の時刻は入れられません。指導を始めた時刻を入れてください（例：10:40）。' })
        } else if (p.type === 'encounter-cancelled') {
          patch({ ended: 'この受付は取消されています。記録を書けません。この入力は保存できないので、要る文は写してください。' })
        } else if (p.type === 'not-draft-author') {
          patch({ failure: `${deniedText}入力は残っています。` })
        } else {
          if (p.status >= 500) put(withUnknown(now.current, { ...content, reason }))
          patch({ failure: problemText(p.type) ?? failedText })
        }
        return false
      } catch (error) {
        if (!alive.current || now.current?.opened !== e.opened) return false
        if (error instanceof UnauthorizedError) env.onUnauthorized()
        else if (error instanceof ForbiddenError) env.onForbidden()
        else put(withUnknown(now.current, { ...content, reason }))
        patch({ failure: error instanceof ForbiddenError ? `${deniedText}入力は残っています。` : failedText })
        return false
      }
    }
  }, [patientId, env, put, patch, lookAgain])

  const save = useCallback((): Promise<boolean> => {
    if (running.current !== null) return running.current
    const run = loop().finally(() => {
      running.current = null
      if (alive.current && now.current !== null) put(settled({ ...now.current, saving: false }))
    })
    running.current = run
    return run
  }, [loop, put])

  const values = editing?.values
  const stopped = paused || editing === null || editing.ended !== null || editing.unread !== null || editing.choosing !== null
  // 入力を変えるたびに待ち直す。保存できなかった後は、次に入力を変えるまで自動では送り直さない（［下書きを保存する］で送る）。
  useEffect(() => {
    if (stopped || values === undefined || !isDirty(now.current) || now.current?.held === values) return
    const timer = window.setTimeout(() => void save(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [values, stopped, save])

  const change = useCallback(
    (over: Partial<Values>) => {
      const e = now.current
      if (e === null || e.choosing !== null) return
      // 書き始めた欄の「別の画面の内容」の印は外す
      const view = (Object.keys(over) as (keyof Values)[]).filter((k) => over[k] !== e.values[k]).reduce(withoutMark, e.view)
      const next = { ...e, view, values: { ...e.values, ...over }, ...('time' in over ? { timeError: null } : {}), ...('minutes' in over ? { minutesError: null } : {}) }
      put(e.saving ? next : settled(next))
    },
    [put],
  )
  const open = useCallback((draft: MyDraft, encounter: EncounterView) => put(toEditing(draft, encounter)), [put])
  const close = useCallback(() => put(null), [put])
  const peek = useCallback(() => now.current, [])
  const pick = useCallback((key: string, side: Side) => patch({ picks: { ...now.current?.picks, [key]: side } }), [patch])
  const applyPicks = useCallback((): keyof Values | null => {
    const e = now.current
    const next = e === null ? null : withPicks(e)
    if (e === null || e.choosing === null || next === null) return null
    const unchosen = unchosenInputs(e.choosing, e.picks)
    if (unchosen.length > 0) changeKept([...unchosen.map((k): KeptInput => ({ ...k, kind: 'choice', id: ++keptId.current, opened: e.opened })), ...keptNow.current])
    put(next)
    guard.arm()
    return e.choosing.choices[0].key as keyof Values
  }, [changeKept, put, guard])
  const stopFor = useCallback(
    (stopped: Stopped) => {
      if (now.current !== null) put(withStopped(now.current, stopped))
    },
    [put],
  )
  const clearView = useCallback(() => patch({ view: null }), [patch])
  const peekKept = useCallback(() => keptNow.current, [])
  const removeKept = useCallback((id: number) => changeKept(keptNow.current.filter((k) => k.id !== id)), [changeKept])
  const dropKept = useCallback(() => changeKept([]), [changeKept])

  const refresh = useCallback(async () => {
    // 送っている保存が終わってから読み、読む間に［下書きを保存する］を押しても、古い版で送らない
    await running.current
    const e = now.current
    if (e === null || !alive.current) return
    const run = lookAgain(e, e.unread?.at ?? null)
      .then(() => !isDirty(now.current))
      .finally(() => {
        running.current = null
      })
    running.current = run
    await run
  }, [lookAgain])

  return { editing, dirty: isDirty(editing), peek, open, close, change, save, pick, applyPicks, stopFor, clearView, kept, peekKept, removeKept, dropKept, guard, refresh }
}
