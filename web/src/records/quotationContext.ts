// 引用の候補の読み（14.3・14.4）と、参照の面のボタンに渡すもの（#535）。
// 候補は、開いている患者・受付の ID で頼み、応答の patientId を画面が持つ患者と照らす（QS-1）。頼んだ回より後に患者・記録が変わったら、前の応答は捨てる（QS-2）。
import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import type { PatientId } from '../patients/patientId'
import { fetchCandidates, nextDay, type Candidates, type QuoteAdd, type QuotedValue, type Quotation } from './quotations'

export type CandidatesState = { readonly kind: 'off' } | { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'ok'; readonly data: Candidates }

/** 参照の面（予診・検査結果）が、値の行に［O欄に引用］を出すためのもの。診察画面の外（看護師の予診・LR・H）では null で、何も出さない。 */
export type QuoteContextValue = {
  readonly candidates: CandidatesState
  /** 下書きの外していない引用（サーバーの写し）。 */
  readonly quotations: readonly Quotation[]
  readonly adds: readonly QuoteAdd[]
  /** 外している途中の出所。 */
  readonly removes: readonly string[]
  /** 上限の件数に達した。 */
  readonly full: boolean
  /** 今は受け付けない（記録の確定へ進む間。#1138）。 */
  readonly paused: boolean
  readonly quote: (values: readonly QuotedValue[]) => void
  /** 参照の面と候補を読み直す（表示している値が古いとき）。 */
  readonly reread: () => void
  /** 上限で切れた検査結果の候補に、その採取日の分を足す。 */
  readonly loadLabDay: (collectedOn: string) => void
}

export const QuoteContext = createContext<QuoteContextValue | null>(null)

type Key = { readonly recordId: string | null; readonly patientId: PatientId; readonly encounterId: string; readonly accessReason: string | null }

export function useQuotationCandidates({ recordId, patientId, encounterId, accessReason }: Key, reloadToken: number) {
  const env = useContext(PatientsEnvContext)
  const key = recordId === null ? null : `${recordId}|${patientId}|${encounterId}`
  const [loaded, setLoaded] = useState<{ readonly key: string; readonly state: CandidatesState } | null>(null)
  const generation = useRef(0)
  const askedDays = useRef(new Set<string>())

  useEffect(() => {
    if (recordId === null) return
    const mine = ++generation.current
    const forKey = `${recordId}|${patientId}|${encounterId}`
    askedDays.current = new Set()
    void (async () => {
      let state: CandidatesState = { kind: 'failed' }
      try {
        const r = await fetchCandidates(recordId, patientId, encounterId, accessReason)
        // 照らす相手は、応答でなく画面が開いている患者（QS-1）。
        if (r.ok && r.value.patientId === patientId) state = { kind: 'ok', data: r.value }
      } catch (error) {
        if (mine === generation.current) {
          if (error instanceof UnauthorizedError) env.onUnauthorized()
          else if (error instanceof ForbiddenError) env.onForbidden()
        }
      }
      if (mine === generation.current) setLoaded({ key: forKey, state })
    })()
    const gen = generation
    return () => {
      ++gen.current
    }
  }, [recordId, patientId, encounterId, accessReason, reloadToken, env])

  const loadLabDay = useCallback(
    (collectedOn: string) => {
      if (recordId === null || askedDays.current.has(collectedOn)) return
      askedDays.current.add(collectedOn)
      const mine = generation.current
      void (async () => {
        try {
          const r = await fetchCandidates(recordId, patientId, encounterId, accessReason, { from: collectedOn, before: nextDay(collectedOn) })
          if (mine !== generation.current || !r.ok || r.value.patientId !== patientId || r.value.labs === null) return
          const more = r.value.labs
          setLoaded((now) => {
            if (now === null || now.state.kind !== 'ok' || now.state.data.labs === null) return now
            const have = new Set(now.state.data.labs.map((l) => l.sourceId))
            return { ...now, state: { kind: 'ok', data: { ...now.state.data, labs: [...now.state.data.labs, ...more.filter((l) => !have.has(l.sourceId))] } } }
          })
        } catch {
          // 足りない分を読めなかったときは「候補の上限の外」のまま（引用できない側に倒す）。
        }
      })()
    },
    [recordId, patientId, encounterId, accessReason],
  )

  const state: CandidatesState = key === null ? { kind: 'off' } : loaded === null || loaded.key !== key ? { kind: 'loading' } : loaded.state
  return { state, loadLabDay }
}
