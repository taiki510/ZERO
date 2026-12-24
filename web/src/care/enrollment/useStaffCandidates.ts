// 主担当の候補（作業を扱える職員）を読む（docs/specs/care-enrollment.md 11.4 の5）。読めないときは 'failed'、読んでいる間は前の候補のまま。
import { useCallback, useEffect, useState } from 'react'
import { UnauthorizedError } from '../../auth/session'
import { useFailureText } from '../../patients/env'
import { fetchStaffCandidates, type StaffCandidate } from '../api'

export type Candidates = readonly StaffCandidate[] | 'failed' | null

export function useStaffCandidates(): { candidates: Candidates; reload: () => void } {
  const failureText = useFailureText()
  const [candidates, setCandidates] = useState<Candidates>(null)
  const [n, setN] = useState(0)
  useEffect(() => {
    let live = true
    fetchStaffCandidates()
      .then((r) => {
        if (live) setCandidates(r.ok ? r.value : 'failed')
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) failureText(e, '')
        setCandidates('failed')
      })
    return () => {
      live = false
    }
  }, [n, failureText])
  return { candidates, reload: useCallback(() => setN((v) => v + 1), []) }
}
