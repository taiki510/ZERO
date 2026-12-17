// 画面Cの節I（保険・資格確認）の読み（docs/specs/insurance.md 13.4・13.6・13.11節）。
// 開いた回（PatientRef と開いた回の印）ごとに 5.6節を include=history で読み、書いた後・［読み直す］で読み直す。
// 応答は、頼んだときの開いた回が今の回と同じで、最後に頼んだ読みのときだけ当てる（遅れて届いた前の患者の保険を出さない。HZ-006・007）。
// 応答の patientId が頼んだ患者と違えば捨てて「読み込めなかった」にする（13.6節）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../../auth/session'
import type { PatientId } from '../api'
import { readInsurances, type InsuranceList } from './api'

export type InsuranceRound = { readonly patientId: PatientId; readonly accessReason: string | null; readonly token: number }

export type InsuranceView =
  | { readonly phase: 'off' }
  | { readonly phase: 'loading' }
  | { readonly phase: 'failed' }
  /** at：読めた時刻（見出しの「HH:MM 時点」）。rereadFailed：前の内容を出したまま、読み直しだけが失敗した。 */
  | { readonly phase: 'ok'; readonly data: InsuranceList; readonly at: number; readonly rereadFailed: boolean }

type Inner = { readonly token: number; readonly view: InsuranceView }

export function useInsuranceRead(round: InsuranceRound | null, enabled: boolean, onUnauthorized: () => void) {
  const [inner, setInner] = useState<Inner>({ token: -1, view: { phase: 'loading' } })
  const seq = useRef(0)
  const current = useRef<InsuranceRound | null>(null)
  const token = round?.token ?? null
  const patientId = round?.patientId ?? null
  const accessReason = round?.accessReason ?? null
  // 今の開いた回（応答を当てるかの判定と、読み直しの対象）。描画を確定した時点で替える（読みの effect より先）。
  useLayoutEffect(() => {
    current.current = token === null || patientId === null ? null : { token, patientId, accessReason }
  }, [token, patientId, accessReason])

  /** 読む。応答は、頼んだ回が今の回のままで、最後に頼んだ読みのときだけ当てる。 */
  const load = useCallback(
    (target: InsuranceRound): Promise<InsuranceList | null> => {
      const mine = ++seq.current
      const live = () => seq.current === mine && current.current?.token === target.token && current.current.patientId === target.patientId
      const fail = () =>
        setInner((s) => (s.token === target.token && s.view.phase === 'ok' ? { token: target.token, view: { ...s.view, rereadFailed: true } } : { token: target.token, view: { phase: 'failed' } }))
      return readInsurances(target.patientId, target.accessReason).then(
        (r) => {
          if (!live()) return null
          // 応答の患者が頼んだ患者と違えば捨てる（HZ-006。13.6節）。
          if (!r.ok || r.value.patientId !== target.patientId) {
            fail()
            return null
          }
          setInner({ token: target.token, view: { phase: 'ok', data: r.value, at: Date.now(), rereadFailed: false } })
          return r.value
        },
        (e: unknown) => {
          if (e instanceof UnauthorizedError) onUnauthorized()
          if (live()) fail()
          return null
        },
      )
    },
    [onUnauthorized],
  )

  useEffect(() => {
    // 読み込み中は、inner の回が今の回と違うことで表す（下の view）。前の患者の保険を出さない（13.11）。
    if (token === null || patientId === null || !enabled) return
    void load({ token, patientId, accessReason })
  }, [token, patientId, accessReason, enabled, load])

  /** 読み直す（前の内容と「時点」は出したまま。13.11）。読めたら新しい内容を返す。 */
  const reread = useCallback(async (): Promise<InsuranceList | null> => {
    const target = current.current
    if (target === null || !enabled) return null
    return load(target)
  }, [enabled, load])

  /** ［読み直す］（読み込めなかったとき）：読み込み中にしてから読む。 */
  const retry = useCallback(() => {
    const target = current.current
    if (target === null || !enabled) return
    setInner({ token: target.token, view: { phase: 'loading' } })
    void load(target)
  }, [enabled, load])

  const view: InsuranceView = !enabled ? { phase: 'off' } : round === null || inner.token !== round.token ? { phase: 'loading' } : inner.view
  return { view, reread, retry }
}
