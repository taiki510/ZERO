// 受付ごとの問診の読みと、開いたままの画面の60秒ごとの読み直し（questionnaire-intake.md 6.9・17.10、ADR-0032 の決定4・5）。画面Q と診察画面で同じものを使う。
// 人の口（閲覧の記録が残り、無操作の時刻を進める）は、開いたとき・［読み直す］・自分の書き込みの後にだけ呼ぶ。自動の読み直しは /refresh だけで、失敗しても人の口に切り替えない。
// この hook は、受付と開いた回（token）を key にした部品の中で使う：患者を切り替えると部品ごと捨て、遅れて届いた応答は使わない（HZ-006・HZ-007）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { PatientsEnvContext } from '../patients/env'
import { readQuestionnaire, type QuestionnaireRead, type Target } from './api'

export const refreshIntervalMs = 60_000
/** タブが見えるようになったときに読み直すまでの最短の間（patients/background と同じ値）。 */
const resumeMinimumMs = 15_000

export type ReadView = {
  /** blocked は、開く理由が要る（403 access-reason-required）。前の中身は出さない（コメント 3-A）。 */
  readonly phase: 'off' | 'loading' | 'ok' | 'failed' | 'forbidden' | 'blocked'
  readonly data: QuestionnaireRead | null
  /** 最後に読めた時刻。 */
  readonly readAt: number | null
  /** 読み直しが失敗し始めた時刻（読めたら null）。中身は残し「古い表示」と出す（コメント 3-A'）。 */
  readonly staleAt: number | null
  /** 人の口で読めた回数（変更の履歴は、人の口で読んだときにだけ読み直す。6.9）。 */
  readonly humanReads: number
}
const loading: ReadView = { phase: 'loading', data: null, readAt: null, staleAt: null, humanReads: 0 }
const off: ReadView = { phase: 'off', data: null, readAt: null, staleAt: null, humanReads: 0 }

/** 読み直した中身を画面に当てる直前に呼ぶ（同じ更新で、書き写しの欄と送る番号を動かすため）。false を返すと、この応答を当てない。 */
export type OnAuto = (next: QuestionnaireRead, previous: QuestionnaireRead) => boolean

export type QuestionnaireReader = {
  readonly view: ReadView
  /** 人の口で読む。apply は、読めた中身を当てるのと同じ更新で呼ぶ。読めなければ null。 */
  readonly reread: (apply?: (data: QuestionnaireRead) => void, /** 一緒に当てる、ほかの読み（項目の一覧）。両方が済んでから apply を呼ぶ。問診が読めなければ待たない。 */ along?: Promise<void>) => Promise<QuestionnaireRead | null>
  /** ほかの読み（画像・履歴）が 403 access-reason-required だった：中身を消す。 */
  readonly block: () => void
}

export function useQuestionnaireRead(target: Target | null, onAuto?: OnAuto): QuestionnaireReader {
  const env = useContext(PatientsEnvContext)
  const [view, setView] = useState<ReadView>(target === null ? off : loading)
  const live = useRef(true)
  const viewRef = useRef(view)
  const sequence = useRef(0)
  const flight = useRef<{ automatic: boolean; controller: AbortController } | null>(null)
  const openToken = useRef<string | null>(null)
  const lastTriedAt = useRef(0)
  const latest = useRef({ target, onAuto, env })
  useLayoutEffect(() => {
    latest.current = { target, onAuto, env }
  })
  const show = useCallback((next: ReadView) => {
    viewRef.current = next
    setView(next)
  }, [])

  const block = useCallback(() => {
    sequence.current += 1
    flight.current?.controller.abort()
    flight.current = null
    openToken.current = null
    show({ phase: 'blocked', data: null, readAt: null, staleAt: null, humanReads: 0 })
  }, [show])

  const read = useCallback(
    async (automatic: boolean, apply?: (data: QuestionnaireRead) => void, along?: Promise<void>): Promise<QuestionnaireRead | null> => {
      const { target: t } = latest.current
      if (t === null || (automatic && (openToken.current === null || flight.current !== null))) return null
      flight.current?.controller.abort()
      const controller = new AbortController()
      const mine = ++sequence.current
      flight.current = { automatic, controller }
      lastTriedAt.current = Date.now()
      if (!automatic && viewRef.current.data === null) show(loading)
      const result = await readQuestionnaire(t, automatic ? openToken.current : null, controller.signal)
      // 項目の一覧を待つのは、問診が読めたときだけ。401・403 では待たずに、すぐ中身を消す（待つ間、読めない患者の中身が残る。PR #1238 のセキュリティ R3）
      if (result.kind === 'ok') await along
      // 画面を離れた・後から別の読みを送った後に届いた応答は捨てる
      if (!live.current || sequence.current !== mine) return null
      flight.current = null
      const before = viewRef.current
      if (result.kind === 'ok') {
        if (automatic) {
          if (before.data !== null && latest.current.onAuto?.(result.value, before.data) === false) return null
        } else {
          openToken.current = result.value.openToken
          apply?.(result.value)
        }
        show({ phase: 'ok', data: result.value, readAt: Date.now(), staleAt: null, humanReads: before.humanReads + (automatic ? 0 : 1) })
        return result.value
      }
      if (result.kind === 'unauthorized') {
        latest.current.env.onUnauthorized()
        return null
      }
      if (result.kind === 'problem' && result.code === 'access-reason-required') {
        block()
        return null
      }
      if (result.kind === 'problem' && result.status === 403 && result.code !== 'refresh-not-opened') {
        latest.current.env.onForbidden()
        if (before.data === null) {
          show({ phase: 'forbidden', data: null, readAt: null, staleAt: null, humanReads: 0 })
          return null
        }
      }
      if (before.data === null) show({ phase: 'failed', data: null, readAt: null, staleAt: null, humanReads: 0 })
      else show({ ...before, staleAt: before.staleAt ?? Date.now() })
      return null
    },
    [block, show],
  )

  const enabled = target !== null
  // 画面を出すのと同じ確定の中で読み始める（読み込み中の表示を短くする）
  useLayoutEffect(() => {
    live.current = true
    if (!enabled) return
    void read(false)
    const automatic = () => {
      if (document.visibilityState === 'visible') void read(true)
    }
    const resume = () => {
      if (Date.now() - lastTriedAt.current >= resumeMinimumMs) automatic()
    }
    const timer = window.setInterval(automatic, refreshIntervalMs)
    document.addEventListener('visibilitychange', resume)
    window.addEventListener('focus', resume)
    return () => {
      live.current = false
      sequence.current += 1
      flight.current?.controller.abort()
      flight.current = null
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', resume)
      window.removeEventListener('focus', resume)
    }
  }, [enabled, read])

  // 開く理由が要ると断られた後に、同じ画面のまま理由が選ばれたら（診察画面の理由の窓）、読み直す。もう一度患者を開き直させない（PR #1214）
  const accessReason = target?.accessReason ?? null
  useEffect(() => {
    if (accessReason !== null && viewRef.current.phase === 'blocked') void read(false)
  }, [accessReason, read])

  const reread = useCallback((apply?: (data: QuestionnaireRead) => void, along?: Promise<void>) => read(false, apply, along), [read])
  return { view, reread, block }
}
