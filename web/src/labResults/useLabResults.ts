// LX・LR の読み（7.1・7.2）。共通の【患者の照合】の読み出し側（lab-results-review.md 13.8 の LS-1・LS-2・LS-6）。
// - 読みは画面が開いている患者の ID で頼み、応答の先頭の patientId を、その ID（応答から取らない）と照らす。違えば・null なら表示に使わない（LS-1）。
// - 読みごとに「開いた回」の番号を持ち、患者を切り替えた後・開き直した後に届いた前の応答は捨てる（LS-2）。
// - 読み込みの間は前の患者の結果を出さない（LS-6。患者が変わったら状態を空にしてから読む）。
import { useCallback, useEffect, useRef, useState } from 'react'
import { ForbiddenError } from '../patients/api'
import { getLabReport, getLabTable, type LabReportDetail, type LabTable } from './api'

export const readFailedText = '検査結果を読み込めませんでした。［読み直す］を押してください。'

export type TableState = { kind: 'loading' } | { kind: 'error'; text: string } | { kind: 'ok'; table: LabTable; at: Date }
export type DetailState = { kind: 'none' } | { kind: 'loading' } | { kind: 'error'; text: string } | { kind: 'ok'; detail: LabReportDetail }

export function useLabResults(patientId: string, from: string | undefined, choose: (table: LabTable) => string | null) {
  const [table, setTable] = useState<TableState>({ kind: 'loading' })
  const [detail, setDetail] = useState<DetailState>({ kind: 'none' })
  const [openReportId, setOpenReportId] = useState<string | null>(null)
  const generation = useRef(0)
  const detailGeneration = useRef(0)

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
        const result = await getLabReport(reportId)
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
        if (e instanceof ForbiddenError) {
          setDetail({ kind: 'error', text: 'この報告の詳細を読む権限がありません。' })
          return
        }
        setDetail({ kind: 'error', text: readFailedText })
      }
    },
    [patientId],
  )

  const load = useCallback(
    async (keepReport: string | null) => {
      const mine = ++generation.current
      setTable({ kind: 'loading' })
      try {
        const result = await getLabTable(patientId, from)
        if (mine !== generation.current) return // 患者を切り替えた後・開き直した後に届いた前の応答（LS-2）
        if (!result.ok || result.value.patientId !== patientId) {
          ++detailGeneration.current
          setTable({ kind: 'error', text: readFailedText })
          setDetail({ kind: 'none' })
          setOpenReportId(null)
          return
        }
        setTable({ kind: 'ok', table: result.value, at: new Date() })
        const next = keepReport ?? choose(result.value)
        await openReport(next)
      } catch {
        if (mine !== generation.current) return
        ++detailGeneration.current
        setTable({ kind: 'error', text: readFailedText })
        setDetail({ kind: 'none' })
      }
    },
    [patientId, from, openReport, choose],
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
