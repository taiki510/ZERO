// 照会を待つ間（docs/specs/billing-link-m3-ui.md 15.4。#1636）。レセコンが処理している間に照会して「見つからない」と読み、送り直して二重に登録するのを防ぐ（HZ-107）。
import { useEffect, useState } from 'react'
import type { InquiryWait } from '../reception/api'

/** none は待ちなし、waiting は待つ間、ready は待ちが終わった（読み直すまで「照会できるようになりました」を出す）。 */
export type InquiryPhase = 'none' | 'waiting' | 'ready'

/** 応答の残りの秒から、経過した時間で数える（端末の時計を見ない）。wait は応答ごとに新しい値になり、数え直す。 */
export function useInquiryWait(wait: InquiryWait | null): InquiryPhase {
  const [passed, setPassed] = useState<InquiryWait | null>(null)
  useEffect(() => {
    if (wait === null) return
    const timer = window.setTimeout(() => setPassed(wait), wait.seconds * 1000)
    return () => window.clearTimeout(timer)
  }, [wait])
  if (wait === null) return 'none'
  return passed === wait ? 'ready' : 'waiting'
}
