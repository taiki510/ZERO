// 追記の下書きの書きかけ（保存していない入力）の数え方（#548・#658。UI-3-8）。画面X（ExamScreen）と画面H（HistoryScreen）で同じものを使う。
// 下書きごと（draftKey）に数える。元の記録ごとに数えると、1つの元に下書きが2つあるとき、片方の「変更なし」がもう片方の書きかけを打ち消す。
import { useCallback, useRef, useState, type RefObject } from 'react'

export type AddendaDirty = {
  /** 書きかけのある下書きの鍵。 */
  readonly keys: ReadonlySet<string>
  /** 今の鍵（描画を待たない）。離れる前の確かめ・読み直しの差し替えの判定に使う。 */
  readonly current: RefObject<ReadonlySet<string>>
  readonly report: (key: string, dirty: boolean) => void
}

export function useAddendaDirty(): AddendaDirty {
  const [keys, setKeys] = useState<ReadonlySet<string>>(new Set())
  const current = useRef<ReadonlySet<string>>(keys)
  const report = useCallback((key: string, dirty: boolean) => {
    if (current.current.has(key) === dirty) return
    const next = new Set(current.current)
    if (dirty) next.add(key)
    else next.delete(key)
    current.current = next
    setKeys(next)
  }, [])
  return { keys, current, report }
}
