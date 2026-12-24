// 問診の画像を1枚だけ取る（questionnaire-intake.md 17.10）。fetch で取り、blob: の URL で出す。
// 画像を替える・画面を離れると、取得を取り消し URL を解放する。取り消しに頼らず、遅れて届いた応答も捨てる（HZ-006・HZ-007）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { PatientsEnvContext } from '../patients/env'
import { fetchImage } from './api'

export type LoadedImage = { readonly status: 'loading' | 'ok' | 'failed'; readonly src: string | null; readonly retry: () => void; /** 取れたが、画像として描けなかった。自動では取り直さない。 */ readonly broken: () => void }

/** 画像を1枚だけ取る。url を変えると前のものはその場で出なくなる。onReasonRequired は 403 access-reason-required のとき。 */
export function useImage(url: string | null, onReasonRequired?: () => void): LoadedImage {
  const env = useContext(PatientsEnvContext)
  const [attempt, setAttempt] = useState(0)
  const [state, setState] = useState<{ key: string; src: string | null } | null>(null)
  const callbacks = useRef({ env, onReasonRequired })
  useLayoutEffect(() => {
    callbacks.current = { env, onReasonRequired }
  })
  const key = `${attempt}:${url ?? ''}`
  useEffect(() => {
    if (url === null) return
    let live = true
    let made: string | null = null
    const controller = new AbortController()
    void fetchImage(url, controller.signal).then((result) => {
      if (!live) return
      if (result.kind === 'ok') made = URL.createObjectURL(result.value)
      else if (result.kind === 'unauthorized') callbacks.current.env.onUnauthorized()
      else if (result.kind === 'problem' && result.code === 'access-reason-required') callbacks.current.onReasonRequired?.()
      setState({ key, src: made })
    })
    return () => {
      live = false
      controller.abort()
      if (made !== null) URL.revokeObjectURL(made)
    }
  }, [url, key])
  const retry = useCallback(() => setAttempt((n) => n + 1), [])
  const broken = useCallback(() => setState((s) => (s === null ? s : { ...s, src: null })), [])
  const current = state !== null && state.key === key ? state : null
  return { status: current === null ? 'loading' : current.src === null ? 'failed' : 'ok', src: current?.src ?? null, retry, broken }
}
