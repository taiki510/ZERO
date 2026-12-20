// 病名の欄の古い表示と読み直しの契機（docs/specs/diseases-ui.md 14.7、diseases.md 15.11。REQ-407 の8、HZ-155）。
// 医師の面D1 と、看護師・管理栄養士の段D6 が同じ値と同じ形を使う。値は ADR-0032 の決定4 と同じ（3分・20秒）。見えている間の周期の読み直しは置かない。
import { useEffect, useRef, useState } from 'react'
import { NetworkError } from '../patients/api'

/** 最後に読めてから、古い表示にするまで（3分）。 */
export const staleAfterMs = 180_000
/** タブが見えるようになったときに読み直す、前に読んでからの長さ（15秒）。 */
export const revisitAfterMs = 15_000
/** 読みの時間切れ（20秒）。時間切れは読み直しの失敗として扱う。 */
export const readTimeoutMs = 20_000

/** 読みに時間切れを付ける（時間切れは通信の失敗と同じ扱い）。 */
export function withReadTimeout<T>(promise: Promise<T>): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = window.setTimeout(() => reject(new NetworkError()), readTimeoutMs)
    promise.then(
      (v) => {
        window.clearTimeout(timer)
        resolve(v)
      },
      (e: unknown) => {
        window.clearTimeout(timer)
        reject(e instanceof Error ? e : new Error(String(e)))
      },
    )
  })
}

/**
 * 最後に読めた時刻から3分を超えたか。経過は画面の時計の時間切れで知り、読み直しは起こさない（表示を変えるだけ）。
 * 時計を戻しても、時間切れは実際に過ぎた長さで起きるので、古い表示になる。
 */
export function useStale(lastReadAt: number | null): boolean {
  const [staleFor, setStaleFor] = useState<number | null>(null)
  useEffect(() => {
    if (lastReadAt === null) return
    const wait = Math.max(0, lastReadAt + staleAfterMs + 1 - Date.now())
    const timer = window.setTimeout(() => setStaleFor(lastReadAt), wait)
    return () => window.clearTimeout(timer)
  }, [lastReadAt])
  return lastReadAt !== null && staleFor === lastReadAt
}

/** タブが見えるようになったとき、前に読んでから15秒以上たっていれば読み直す（14.7）。 */
export function useRereadWhenVisible(lastReadAt: number | null, reread: () => void): void {
  const latest = useRef({ lastReadAt, reread })
  useEffect(() => {
    latest.current = { lastReadAt, reread }
  }, [lastReadAt, reread])
  useEffect(() => {
    const onChange = () => {
      if (document.visibilityState !== 'visible') return
      const { lastReadAt: at, reread: go } = latest.current
      if (at === null || Date.now() - at >= revisitAfterMs) go()
    }
    document.addEventListener('visibilitychange', onChange)
    return () => document.removeEventListener('visibilitychange', onChange)
  }, [])
}

export const staleText = (readAt: string) => `この病名は ${readAt} に読んだ内容です（3分以上前）。医師が病名を取消・訂正していても、まだ反映されていません。［読み直す］を押してください。`

export const rereadFailedText = (failedAt: string, readAt: string) =>
  `病名を読み直せませんでした（${failedAt}）。表示は ${readAt} の内容です。通信を確かめて、もう一度［読み直す］を押してください。`
