// 次回の目安から予約を作るときの、もとの受付と目安の読み（docs/specs/next-visit-guide.md 14.5。REQ-513）。
// 応答は、頼んだ回・受付・患者を照らしてから使う。合わなければ読めなかったことにする（別の患者の目安を候補に出さない。HZ-550）。
import { useCallback, useEffect, useRef, useState } from 'react'
import type { PatientId } from '../patients/api'
import { useFailureText } from '../patients/env'
import { fetchEncounter, type EncounterDetail } from '../reception/api'
import { fetchGuide, type EncounterGuide } from './api'

/** ［次の予約を取る］を押した行の、受付と患者の組。段を閉じるまで変えない。氏名・患者番号は押した行の値。 */
export type GuideSource = { readonly encounterId: string; readonly patientId: PatientId; readonly patientNumber: string; readonly name: string }

export type Read<T> = { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'ok'; readonly value: T; readonly at: Date }
const loading = { kind: 'loading' } as const

export type SourceReads = { readonly encounter: Read<EncounterDetail>; readonly guide: Read<EncounterGuide>; readonly reread: () => void }

/** 今の版が「記録」の目安。 */
export function setGuideOf(guide: Read<EncounterGuide>) {
  return guide.kind === 'ok' && guide.value.guide?.kind === 'set' ? guide.value.guide : null
}

/** もとの受付と目安を読む。source が null なら何も読まない。 */
export function useGuideSource(source: GuideSource | null): SourceReads {
  const [encounter, setEncounter] = useState<Read<EncounterDetail>>(loading)
  const [guide, setGuide] = useState<Read<EncounterGuide>>(loading)
  const [round, setRound] = useState(0)
  const failureText = useFailureText()
  const encounterId = source?.encounterId ?? null
  const patientId = source?.patientId ?? null
  const failure = useRef(failureText)
  useEffect(() => {
    failure.current = failureText
  })
  useEffect(() => {
    if (encounterId === null || patientId === null) return
    let live = true
    const read = async <T,>(run: () => Promise<{ ok: true; value: T } | { ok: false }>, belongs: (v: T) => boolean, set: (r: Read<T>) => void) => {
      set(loading)
      try {
        const r = await run()
        if (live) set(r.ok && belongs(r.value) ? { kind: 'ok', value: r.value, at: new Date() } : { kind: 'failed' })
      } catch (e) {
        if (!live) return
        failure.current(e, '次回の目安を読み込めませんでした') // 401・403 はここで枠に渡る
        set({ kind: 'failed' })
      }
    }
    void read(() => fetchEncounter(encounterId), (v) => v.encounterId === encounterId && v.patientId === patientId, setEncounter)
    void read(() => fetchGuide(encounterId, patientId), (v) => v.encounterId === encounterId, setGuide)
    return () => {
      live = false
    }
  }, [encounterId, patientId, round])
  const reread = useCallback(() => setRound((n) => n + 1), [])
  return { encounter, guide, reread }
}
