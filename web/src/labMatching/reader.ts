// 報告の詳細（7.7）を読む、画面 LM2・LM3 で共通の手順（docs/specs/lab-results-import.md 13.2 の2・9）。
// 画面は、報告を開くたびに作り直す（枠が key を替える）ので、この部品の中の回（generation）が「開いた回」と「読み直した回」の両方を兼ねる。
// - 後から頼んだ読みがある・画面が外れたときは stale を返す。受け取った側は何も書き換えない。
// - 応答の reportId が頼んだ報告と違えば使わない（同じ患者の報告が2つあると、患者も結び付けの番号も同じで、サーバーの患者の照合では止まらない）。
// - 開く理由が要る（403 access-reason-required）ときは、理由を選ぶまで待ち、選んだら同じ報告を読み直す。選ばなければ declined。
import { useCallback, useContext, useEffect, useRef, useState, type RefObject } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type AccessReason } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { getReport, type ReportDetail } from './api'

export type ReadResult =
  | { readonly kind: 'ok'; readonly detail: ReportDetail; readonly at: string }
  | { readonly kind: 'failed'; readonly why: 'not-found' | 'forbidden' | 'other' }
  | { readonly kind: 'declined' }
  | { readonly kind: 'stale' }

/** 今の画面に当ててよい読みの結果。 */
export type FreshRead = Exclude<ReadResult, { kind: 'stale' }>

export function useReportReader(reportId: string) {
  const env = useContext(PatientsEnvContext)
  const generation = useRef(0)
  // 選んだ開く理由。同じ報告を開いている間の読み直しでは、もう一度尋ねない。
  const reason = useRef<AccessReason | null>(null)
  const [ask, setAsk] = useState<{ answer: (r: AccessReason | null) => void } | null>(null)
  useEffect(() => {
    const gen = generation
    return () => {
      gen.current++
    }
  }, [])

  const read = useCallback(async (): Promise<ReadResult> => {
    const mine = ++generation.current
    const stale = () => mine !== generation.current
    setAsk(null)
    for (;;) {
      try {
        const result = await getReport(reportId, reason.current)
        if (stale()) return { kind: 'stale' }
        if (!result.ok) return { kind: 'failed', why: result.problem.status === 404 ? 'not-found' : 'other' }
        if (result.value.reportId !== reportId) return { kind: 'failed', why: 'other' }
        return { kind: 'ok', detail: result.value, at: new Date().toISOString() }
      } catch (e) {
        if (stale()) return { kind: 'stale' }
        if (e instanceof ForbiddenError && e.reasonRequired) {
          const chosen = await new Promise<AccessReason | null>((resolve) => {
            setAsk({ answer: resolve })
          })
          if (stale()) return { kind: 'stale' }
          setAsk(null)
          if (chosen === null) return { kind: 'declined' }
          reason.current = chosen
          continue
        }
        if (e instanceof UnauthorizedError) env.onUnauthorized()
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          return { kind: 'failed', why: 'forbidden' }
        }
        return { kind: 'failed', why: 'other' }
      }
    }
  }, [env, reportId])

  return { read, ask }
}

/**
 * 画面に入ったとき、押したボタンが前の画面ごと消えてフォーカスがページの外（body）に落ちていたら、この画面の見出しに置く（UI-7-6）。
 * 左の列から開いたときは、押した項目が残ってフォーカスを持っているので、動かさない。
 */
export function useArrivalFocus(heading: RefObject<HTMLElement | null>) {
  useEffect(() => {
    if (document.activeElement === null || document.activeElement === document.body) heading.current?.focus()
  }, [heading])
}

/** 画面が今も出ているか。外れた後に届いた結び付け・取消の応答を、今の画面・知らせ・フォーカスに使わない（13.2 の2）。 */
export function useAlive() {
  const alive = useRef(false)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  return alive
}
