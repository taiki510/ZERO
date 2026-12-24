// 検査結果への対応の書き込みの送り方（docs/specs/lab-result-followups.md 6節の冪等キー・13.8・13.9）。画面の窓と書式で同じにする。
// - 二度押しでも1回だけ送る（UI-5-6）。
// - 記録できたか分からない（通信が切れた・5xx・応答の形が違う）間は、最初に送った中身と requestId を固定し、送り直しでは同じものを送る
//   （サーバーに残っていれば、同じ操作として扱われ、二重には記録されない）。固定している間、画面は欄を変えられない形にする。
// - 断られた（4xx）ときは固定を外す。次に押したときは、直した中身の新しい操作として送る。
//   ただし、分からないままの送り直しが 403 になっただけでは外さない（最初の送信が残っているかは、まだ分からない）。
import { useContext, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext, type PatientsEnv } from '../patients/env'

export type SendResult<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'refused'; readonly type: string; readonly status: number }
  | { readonly kind: 'unknown' }

/** 送った操作（送り直しで同じものを使う）。 */
export type Fixed<I> = { readonly requestId: string; readonly input: I }

async function post<T>(env: PatientsEnv, run: () => Promise<ApiResult<T>>): Promise<SendResult<T>> {
  try {
    const r = await run()
    if (r.ok) return { kind: 'ok', value: r.value }
    return r.problem.status >= 500 ? { kind: 'unknown' } : { kind: 'refused', type: r.problem.type, status: r.problem.status }
  } catch (e) {
    if (e instanceof ForbiddenError) {
      // セッションを問い直す（ロック中ならロック画面に移る。UI-6-6）。権限がないときの文は、呼ぶ側が窓・書式の近くに出す
      env.onForbidden()
      return { kind: 'refused', type: 'forbidden', status: 403 }
    }
    if (e instanceof UnauthorizedError) env.onUnauthorized()
    return { kind: 'unknown' }
  }
}

export type Sender<I, T> = {
  /** 送信中。 */
  readonly busy: boolean
  /** 記録できたか分からない（送り直しで同じものを送る。欄を変えさせない）。 */
  readonly unknown: boolean
  /** 送る。送信中に押されたら null（何も送らない）。 */
  readonly send: (input: I) => Promise<SendResult<T> | null>
}

/**
 * held：前に送って、記録できたか分からない操作（画面を離れて戻ったとき）。onHeld：固定した・外したことを、画面の外で持つ側に知らせる。
 */
export function useSender<I, T>(run: (requestId: string, input: I) => Promise<ApiResult<T>>, held: Fixed<I> | null = null, onHeld?: (f: Fixed<I> | null) => void): Sender<I, T> {
  const env = useContext(PatientsEnvContext)
  const flying = useRef(false)
  const fixed = useRef<Fixed<I> | null>(held)
  const [busy, setBusy] = useState(false)
  const [unknown, setUnknown] = useState(held !== null)
  const send = async (input: I): Promise<SendResult<T> | null> => {
    if (flying.current) return null
    flying.current = true
    const op = fixed.current ?? { requestId: crypto.randomUUID(), input }
    fixed.current = op
    onHeld?.(op)
    setBusy(true)
    const r = await post(env, () => run(op.requestId, op.input))
    flying.current = false
    setBusy(false)
    const still = r.kind === 'unknown' || (unknown && r.kind === 'refused' && r.status === 403)
    setUnknown(still)
    if (!still) {
      fixed.current = null
      onHeld?.(null)
    }
    return r
  }
  return { busy, unknown, send }
}

/** 固定している間の欄の説明（なぜ変えられないか。PR #1047 の画面の R6）。 */
export const heldHint = '記録できたか分からないため、同じ内容で送り直します。送り直すまで変えられません。'

/** 記録できたか分からないときの文。button は、もう一度押すボタンの名前。 */
export const unknownText = (button: string) => `記録できたか分かりません（通信が切れました）。入力は残っています。もう一度［${button}］を押してください。同じ操作として送るので、二重には記録されません。`
