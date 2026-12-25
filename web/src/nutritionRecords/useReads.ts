// 栄養指導の画面の読み（docs/specs/nutrition-records.md 15.2・15.11・15.12）。段ごとに別々に読み、1つの失敗でほかを消さない。
// 頼んだときの対象（key）と違う応答・後の読みに追い越された応答・部品が消えた後の応答は捨てる。
// 応答の患者などが開いている対象と違えば（belongs が false）、中身を出さない。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { fetchNutritionRequest, type NutritionRequestDetail } from '../nutritionRequests/api'
import { deniedText, wrongContentText } from './text'

export type Failure = { readonly kind: 'failed' | 'wrong' | 'denied' | 'missing'; readonly status: number | null }
export type Read<T> = { readonly kind: 'loading' } | { readonly kind: 'ok'; readonly value: T; readonly at: string } | Failure

/** 読めなかったときの文。what は「依頼を読み込めませんでした」の形。 */
export function failureTextOf(f: Failure, what: string): string {
  if (f.kind === 'wrong') return wrongContentText
  if (f.kind === 'denied') return deniedText
  return `${what}。［読み直す］を押してください。`
}

type Env = { onUnauthorized: () => void; onForbidden: () => void }
export async function readOnce<T>(env: Env, work: () => Promise<ApiResult<T>>, belongs: (value: T) => boolean): Promise<Read<T>> {
  try {
    const r = await work()
    if (!r.ok) return { kind: r.problem.status === 404 ? 'missing' : 'failed', status: r.problem.status }
    return belongs(r.value) ? { kind: 'ok', value: r.value, at: new Date().toISOString() } : { kind: 'wrong', status: null }
  } catch (e) {
    if (e instanceof UnauthorizedError) env.onUnauthorized()
    if (e instanceof ForbiddenError) {
      env.onForbidden()
      return { kind: 'denied', status: 403 }
    }
    return { kind: 'failed', status: null }
  }
}

/**
 * 1つの読み。key が変わったら読み直す（key が null なら読まない）。reload は、読み終えるまで前の内容を残し、読めなければ失敗にする
 * （前に読んだ値を今の値として出さない）。work・belongs は key だけで決まるものを渡す。
 */
export function useRead<T>(key: string | null, work: () => Promise<ApiResult<T>>, belongs: (value: T) => boolean): { read: Read<T>; reload: () => Promise<Read<T> | null> } {
  const env = useContext(PatientsEnvContext)
  const [state, setState] = useState<{ key: string; read: Read<T> } | null>(null)
  const round = useRef(0)
  const latest = useRef({ work, belongs })
  useEffect(() => {
    latest.current = { work, belongs }
  })
  const load = useCallback(async (): Promise<Read<T> | null> => {
    if (key === null) return null
    const mine = ++round.current
    const read = await readOnce(env, () => latest.current.work(), (v) => latest.current.belongs(v))
    if (mine !== round.current) return null
    setState({ key, read })
    return read
  }, [key, env])
  useEffect(() => {
    const current = round
    void (async () => {
      await load()
    })()
    return () => {
      current.current++
    }
  }, [load])
  return { read: state !== null && state.key === key ? state.read : { kind: 'loading' }, reload: load }
}

export type RequestReads = {
  readonly of: (id: string) => Read<NutritionRequestDetail>
  /** 読み直して、読めた中身を返す（読めなければ null）。 */
  readonly reload: (id: string) => Promise<NutritionRequestDetail | null>
}

/** 画面に出す依頼（id の並び）を読む。一度読んだ依頼は、書き込みの後に reload するまで読み直さない（閲覧の記録が残る読みのため）。 */
export function useRequestReads(ids: readonly string[], patientId: string, accessReason: string | null): RequestReads {
  const env = useContext(PatientsEnvContext)
  const [reads, setReads] = useState<Record<string, Read<NutritionRequestDetail>>>({})
  const rounds = useRef<Record<string, number>>({})
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const reload = useCallback(
    async (id: string): Promise<NutritionRequestDetail | null> => {
      const mine = (rounds.current[id] ?? 0) + 1
      rounds.current[id] = mine
      const read = await readOnce(
        env,
        () => fetchNutritionRequest(id, accessReason),
        (v) => v.patientId === patientId && v.nutritionRequestId === id,
      )
      if (!alive.current || rounds.current[id] !== mine) return null
      setReads((all) => ({ ...all, [id]: read }))
      return read.kind === 'ok' ? read.value : null
    },
    [env, accessReason, patientId],
  )
  const wanted = ids.join('\n')
  useEffect(() => {
    for (const id of wanted === '' ? [] : wanted.split('\n')) if (rounds.current[id] === undefined) void reload(id)
  }, [wanted, reload])
  return { of: (id) => reads[id] ?? { kind: 'loading' }, reload }
}
