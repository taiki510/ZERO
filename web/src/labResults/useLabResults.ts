// LX・LR の読み（7.1・7.2）。共通の【患者の照合】の読み出し側（lab-results-review.md 13.8 の LS-1・LS-2・LS-6）。
// - 読みは画面が開いている患者の ID で頼み、応答の先頭の patientId を、その ID（応答から取らない）と照らす。違えば・null なら表示に使わない（LS-1）。
// - 読みごとに「開いた回」の番号を持ち、患者を切り替えた後・開き直した後に届いた前の応答は捨てる（LS-2）。
// - 読み込みの間は前の患者の結果を出さない（LS-6。患者が変わったら状態を空にしてから読む）。
// - 401 は枠に渡してログインに戻し、403 は枠に渡してセッションを問い直す（UI-6-6・UI-6-8。ロック中ならロック画面に移り、患者の情報を残さない）。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { getLabReport, getLabTable, type LabReportDetail, type LabTable } from './api'

export const readFailedText = '検査結果を読み込めませんでした。［読み直す］を押してください。'
export const detailForbiddenText = 'この報告の詳細を読む権限がありません。'

export type TableState = { kind: 'loading' } | { kind: 'error'; text: string } | { kind: 'ok'; table: LabTable; at: Date }
export type DetailState = { kind: 'none' } | { kind: 'loading' } | { kind: 'error'; text: string } | { kind: 'ok'; detail: LabReportDetail }

/**
 * 読み直しの結果。kept：頼んだ報告がまだこの患者の結果にあり、開き直した。gone：頼んだ報告が、もうこの患者の結果にない（表示から外した。13.5 の
 * 結び付けが変わった場合）。other：報告を頼んでいない・表を読めなかった・前の回の読みになった。
 */
export type ReloadOutcome = 'kept' | 'gone' | 'other'

/**
 * accessReason は、患者を開いたときに選んだ開く理由（なければ null）。7.1・7.2 の読みにそのまま付ける（予約・受付のない患者で、
 * 医療機関が理由を求める設定のとき、付けないと 403 になる。過去の記録の読みと同じ）。
 */
export function useLabResults(patientId: string, from: string | undefined, choose: (table: LabTable) => string | null, accessReason: string | null = null) {
  const env = useContext(PatientsEnvContext)
  const [table, setTable] = useState<TableState>({ kind: 'loading' })
  const [detail, setDetail] = useState<DetailState>({ kind: 'none' })
  const [openReportId, setOpenReportId] = useState<string | null>(null)
  const generation = useRef(0)
  const detailGeneration = useRef(0)

  /** 401・403 を枠に渡す（受けたら true）。403 の文は呼ぶ側が決める。 */
  const passToShell = useCallback(
    (e: unknown): boolean => {
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return true
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return true
      }
      return false
    },
    [env],
  )

  const openReport = useCallback(
    async (reportId: string | null) => {
      const mine = ++detailGeneration.current
      setOpenReportId(reportId)
      if (reportId === null) {
        setDetail({ kind: 'none' })
        return
      }
      setDetail({ kind: 'loading' })
      try {
        const result = await getLabReport(reportId, accessReason)
        if (mine !== detailGeneration.current) return // 前の回の応答（LS-2）
        if (!result.ok) {
          setDetail({ kind: 'error', text: readFailedText })
          return
        }
        // 先頭の patientId が開いている患者でない・null（結び付けがない）なら、表示に使わない（LS-1）。
        if (result.value.patientId !== patientId) {
          setDetail({ kind: 'error', text: readFailedText })
          return
        }
        setDetail({ kind: 'ok', detail: result.value })
      } catch (e) {
        if (mine !== detailGeneration.current) return
        const forbidden = e instanceof ForbiddenError
        if (passToShell(e)) {
          setDetail({ kind: 'error', text: forbidden ? detailForbiddenText : readFailedText })
          return
        }
        setDetail({ kind: 'error', text: readFailedText })
      }
    },
    [patientId, accessReason, passToShell],
  )

  const load = useCallback(
    async (keepReport: string | null): Promise<ReloadOutcome> => {
      const mine = ++generation.current
      setTable({ kind: 'loading' })
      try {
        const result = await getLabTable(patientId, from, accessReason)
        if (mine !== generation.current) return 'other' // 患者を切り替えた後・開き直した後に届いた前の応答（LS-2）
        if (!result.ok || result.value.patientId !== patientId) {
          ++detailGeneration.current
          setTable({ kind: 'error', text: readFailedText })
          setDetail({ kind: 'none' })
          setOpenReportId(null)
          return 'other'
        }
        setTable({ kind: 'ok', table: result.value, at: new Date() })
        // 頼んだ報告が、読み直した表（この患者の生きている結び付けの報告）にもうなければ、開かずに表示から外す（13.5）。
        if (keepReport !== null && !result.value.reports.some((r) => r.reportId === keepReport)) {
          await openReport(null)
          return 'gone'
        }
        await openReport(keepReport ?? choose(result.value))
        return keepReport !== null ? 'kept' : 'other'
      } catch (e) {
        if (mine !== generation.current) return 'other'
        passToShell(e)
        ++detailGeneration.current
        setTable({ kind: 'error', text: readFailedText })
        setDetail({ kind: 'none' })
        return 'other'
      }
    },
    [patientId, from, accessReason, openReport, choose, passToShell],
  )

  // 患者・期間が変わったら、前の患者の結果を描く前に消す（LS-6）。
  const key = `${patientId}|${from ?? ''}`
  const [shownKey, setShownKey] = useState(key)
  if (shownKey !== key) {
    setShownKey(key)
    setTable({ kind: 'loading' })
    setDetail({ kind: 'none' })
    setOpenReportId(null)
  }

  useEffect(() => {
    const tableGen = generation
    const detailGen = detailGeneration
    ++detailGen.current
    void (async () => {
      await load(null)
    })()
    return () => {
      // 前の患者・期間の読みの応答を捨てる（LS-2）。
      ++tableGen.current
      ++detailGen.current
    }
  }, [load])

  return { table, detail, openReportId, openReport, reload: load }
}
