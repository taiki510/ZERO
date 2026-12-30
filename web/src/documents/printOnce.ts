// 応答で届いた紙を、印刷の画面に1回だけ渡す（docs/specs/documents.md 20.8）。渡す紙と写しの窓が使う。
import { useEffect, useRef } from 'react'
import type { IssuedPaper } from './counterApi'

export type Printing = { readonly phase: string; readonly issued: IssuedPaper | null }

/** 応答の紙を置いた描画の後で、印刷の画面を1回だけ開く。閉じたら（afterprint）onClosed を呼ぶ（紙の中身は、窓の phase が変わると消える）。 */
export function usePrintOnce(w: Printing, onClosed: () => void): void {
  const done = useRef<string | null>(null)
  const printId = w.phase === 'printing' ? (w.issued?.printId ?? null) : null
  const closed = useRef(onClosed)
  useEffect(() => {
    closed.current = onClosed
  })
  useEffect(() => {
    if (printId === null) return
    const after = () => closed.current()
    window.addEventListener('afterprint', after)
    if (done.current !== printId) {
      done.current = printId
      // 印刷用の要素は、同時に1種類だけが中身を持つ（20.8）
      for (const id of ['slip-print', 'record-print']) document.getElementById(id)?.replaceChildren()
      window.print()
    }
    return () => window.removeEventListener('afterprint', after)
  }, [printId])
}
