// 押すと消えるボタン（失敗の知らせの［読み直す］など）の後のフォーカス（docs/specs/nutrition-records.md 15.12、UI-7-6）。
import { useCallback, useEffect, useRef, useState } from 'react'

/** フォーカスが行き場を失ったか（押したボタンが消えると、ブラウザは body に落とす）。待つ間に別の欄へ移った職員のフォーカスは奪わない。 */
export const focusLost = () => document.activeElement === null || document.activeElement === document.body

/** 読み直しが終わってボタンが消えていたら、その段の見出しへ移す。まだ読めなければボタンは残り、フォーカスもそこに残る。 */
export function useRereadFocus(): [headingRef: React.RefObject<HTMLHeadingElement | null>, after: (read: Promise<unknown>) => void] {
  const headingRef = useRef<HTMLHeadingElement>(null)
  const [done, setDone] = useState(0)
  useEffect(() => {
    if (done > 0 && focusLost()) headingRef.current?.focus()
  }, [done])
  const after = useCallback((read: Promise<unknown>) => {
    void read.then(() => setDone((n) => n + 1))
  }, [])
  return [headingRef, after]
}
