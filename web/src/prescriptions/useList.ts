// 一覧の型の読み（docs/specs/prescription-slips.md 17.9・17.9a、prescriptions-ui.md 14.9 で共有）。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { ReasonDeclinedError, useAlive } from './slipFlow'

/** reason は、開く理由を選ばずに閉じた（この患者の処方箋だけ）。 */
export type ListFailure = 'failed' | 'denied' | 'reason'

/** 読む・読み直す。後から頼んだ読みだけを当て、読めなければ前の行を残さない（患者の行を古いまま出さない）。 */
export function useList<T>(read: () => Promise<ApiResult<T> | 'mismatch'>) {
  const env = useContext(PatientsEnvContext)
  const [data, setData] = useState<{ value: T; at: Date } | null>(null)
  const [busy, setBusy] = useState(true)
  const [failure, setFailure] = useState<ListFailure | null>(null)
  const generation = useRef(0)
  const alive = useAlive()
  const load = useCallback(async () => {
    const mine = ++generation.current
    const current = () => alive.current && mine === generation.current
    const fail = (why: ListFailure) => {
      setData(null)
      setFailure(why)
      setBusy(false)
    }
    setBusy(true)
    try {
      const r = await read()
      if (!current()) return
      if (r === 'mismatch' || !r.ok) return fail('failed')
      setData({ value: r.value, at: new Date() })
      setFailure(null)
      setBusy(false)
    } catch (e) {
      if (!current()) return
      if (e instanceof ReasonDeclinedError) return fail('reason')
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      fail(e instanceof ForbiddenError ? 'denied' : 'failed')
    }
  }, [alive, env, read])
  useEffect(() => {
    const gen = generation
    void (async () => {
      await load()
    })()
    return () => {
      gen.current++
    }
  }, [load])
  return { data, busy, failure, load }
}
