// 栄養指導の下書きの保存（docs/specs/nutrition-records.md 15.2・15.5・15.11）。
// - 入力の欄を持つ書きかけは、いつも1つ。別の書きかけを開くのは、今の入力を保存できてから（画面 NutritionRecordScreen が守る）。
// - 保存は1つずつ送る。待つ間に書き足した分は、続けてもう一度送る（応答の内容と画面の入力を取り違えない）。
// - 部品が消えた後（患者・画面を移った後）に届いた応答は捨てる。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { fetchEncounterRecords, saveDraft, type EncounterView, type MyDraft } from './api'
import { contentToSave, inputErrors, isDirty, nothingToSend, toEditing, type Editing, type Values } from './draftEdit'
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
  /** 409 の後：今の内容（別の画面で保存したもの）に切り替える／自分の入力で上書きする。 */
  readonly takeLatest: () => void
  readonly keepMine: () => Promise<boolean>
  /** 別の画面で先に保存・確定・破棄されていないかを読み直す（保存・確定が断られたとき）。 */
  readonly refresh: () => Promise<void>
}

export function useDraftEditor(patientId: string, accessReason: string | null, paused: boolean): DraftEditor {
  const env = useContext(PatientsEnvContext)
  const [editing, setEditing] = useState<Editing | null>(null)
  const now = useRef<Editing | null>(null)
  const alive = useRef(true)
  const running = useRef<Promise<boolean> | null>(null)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  const put = useCallback((next: Editing | null) => {
    now.current = next
    setEditing(next)
  }, [])
  const patch = useCallback(
    (over: Partial<Editing>) => {
      if (now.current !== null) put({ ...now.current, ...over })
    },
    [put],
  )

  /** 別の画面で保存・確定・破棄されていた：今の内容を読む。自分の入力は残す。 */
  const lookAgain = useCallback(
    async (e: Editing, at: string | null) => {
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
      if (!alive.current || now.current?.recordId !== e.recordId) return
      if (gone) patch({ ended: 'この下書きは、別の画面で確定または破棄されています。この入力は、もう保存できません。要る文を写してから、［入力を捨てて読み直す］を押してください。', conflict: null })
      else patch({ conflict: { at: latest?.lastDraftedAt ?? at, latest } })
    },
    [accessReason, patientId, env, patch],
  )

  const loop = useCallback(async (): Promise<boolean> => {
    for (;;) {
      const e = now.current
      if (e === null) return true
      if (!isDirty(e)) return true
      if (e.ended !== null || e.conflict !== null) return false
      const errors = inputErrors(e)
      if (nothingToSend(e)) {
        patch(errors)
        return false
      }
      const { reason, ...content } = contentToSave(e)
      patch({ saving: true, failure: null, ...errors })
      try {
        const r = await saveDraft(e.recordId, { patientId, encounterId: e.encounter.encounterId, versionNumber: e.versionNumber, attemptNumber: e.attemptNumber, expectedRevision: e.revision, ...content, ...(e.versionNumber > 1 ? { correctionReason: reason } : {}) })
        if (!alive.current || now.current?.recordId !== e.recordId) return false
        if (r.ok) {
          patch({ saved: { ...content, reason }, revision: r.value.revision, lastDraftedAt: r.value.lastDraftedAt, outside: r.value.clinicalAtOutsideServiceDate, savedHere: true })
          continue
        }
        const p = r.problem
        if (p.type === 'draft-revision-conflict') {
          await lookAgain(e, typeof p.body.lastDraftedAt === 'string' ? p.body.lastDraftedAt : null)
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
          patch({ failure: problemText(p.type) ?? failedText })
        }
        return false
      } catch (error) {
        if (!alive.current || now.current?.recordId !== e.recordId) return false
        if (error instanceof UnauthorizedError) env.onUnauthorized()
        if (error instanceof ForbiddenError) env.onForbidden()
        patch({ failure: error instanceof ForbiddenError ? `${deniedText}入力は残っています。` : failedText })
        return false
      }
    }
  }, [patientId, env, patch, lookAgain])

  const save = useCallback((): Promise<boolean> => {
    if (running.current !== null) return running.current
    const run = loop().finally(() => {
      running.current = null
      if (alive.current) patch({ saving: false })
    })
    running.current = run
    return run
  }, [loop, patch])

  const values = editing?.values
  const stopped = paused || editing === null || editing.ended !== null || editing.conflict !== null
  // 入力を変えるたびに待ち直す。保存できなかった後は、次に入力を変えるまで自動では送り直さない（［下書きを保存する］で送る）。
  useEffect(() => {
    if (stopped || values === undefined || !isDirty(now.current)) return
    const timer = window.setTimeout(() => void save(), autosaveDelayMs)
    return () => window.clearTimeout(timer)
  }, [values, stopped, save])

  const change = useCallback(
    (over: Partial<Values>) => {
      const e = now.current
      if (e === null) return
      put({ ...e, values: { ...e.values, ...over }, ...('time' in over ? { timeError: null } : {}), ...('minutes' in over ? { minutesError: null } : {}) })
    },
    [put],
  )
  const open = useCallback((draft: MyDraft, encounter: EncounterView) => put(toEditing(draft, encounter)), [put])
  const close = useCallback(() => put(null), [put])
  const peek = useCallback(() => now.current, [])
  const takeLatest = useCallback(() => {
    const e = now.current
    if (e?.conflict?.latest != null) put(toEditing(e.conflict.latest, e.encounter))
  }, [put])
  const keepMine = useCallback((): Promise<boolean> => {
    const e = now.current
    const latest = e?.conflict?.latest
    if (e === null || latest == null) return Promise.resolve(false)
    // サーバーの今の内容を土台にし、入力はそのまま（窓に出す・確定されるのは、保存し直した後の自分の入力）
    const base = toEditing(latest, e.encounter)
    put({ ...base, values: e.values })
    return save()
  }, [put, save])

  const refresh = useCallback(async () => {
    if (now.current !== null) await lookAgain(now.current, now.current.conflict?.at ?? null)
  }, [lookAgain])

  return { editing, dirty: isDirty(editing), peek, open, close, change, save, takeLatest, keepMine, refresh }
}
