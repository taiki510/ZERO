// 日本語の変換の途中なら、終わるのを待つ（#1598。docs/specs/visit-flow.md 14.6.1 の1）。
// 下書きの保存が別の画面と重なった後、変換の途中の欄を読むと、確定していない文字で比べたり、欄を替えて変換を壊したりする。
import { useCallback, useEffect, useRef } from 'react'

export function useTypingSettled(): () => Promise<void> {
  const composing = useRef(false)
  useEffect(() => {
    const start = () => {
      composing.current = true
    }
    const end = () => {
      composing.current = false
    }
    document.addEventListener('compositionstart', start, true)
    // 欄を離れたときも、変換は終わっている（compositionend が届かないことがある）
    for (const kind of ['compositionend', 'focusout'] as const) document.addEventListener(kind, end, true)
    return () => {
      document.removeEventListener('compositionstart', start, true)
      for (const kind of ['compositionend', 'focusout'] as const) document.removeEventListener(kind, end, true)
    }
  }, [])
  return useCallback(async () => {
    while (composing.current) {
      await new Promise<void>((resolve) => {
        const done = () => {
          for (const kind of ['compositionend', 'focusout'] as const) document.removeEventListener(kind, done, true)
          // 変換が終わった文が欄の値に入ってから比べる
          window.setTimeout(resolve, 0)
        }
        for (const kind of ['compositionend', 'focusout'] as const) document.addEventListener(kind, done, true)
      })
    }
  }, [])
}
