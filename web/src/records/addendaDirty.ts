// 追記の下書きの書きかけ（保存していない入力）の数え方（#548・#658。UI-3-8）。画面X（ExamScreen）と画面H（HistoryScreen）で同じものを使う。
// 下書きごと（draftKey）に数える。元の記録ごとに数えると、1つの元に下書きが2つあるとき、片方の「変更なし」がもう片方の書きかけを打ち消す。
import { useCallback, useEffect, useRef, useState, type RefObject } from 'react'

/**
 * 書きかけの有無を知らせる。saved は、保存の成功の応答で書きかけでなくなったときだけ真。
 * 書きかけは、欄が画面から消えたとき（読み直しの失敗など）や入力を捨てたときにもなくなる。それを「保存できた」と読まない（HZ-185。#1322）。
 */
export type ReportAddendum = (key: string, dirty: boolean, saved?: boolean) => void

/** 書きかけの鍵が変わったことを、離れる前の確かめ（Workspace）に知らせる。saved は、保存の成功で外れた鍵（ほかの理由で外れた・増えたなら null）。 */
export type AddendaChanged = (keys: ReadonlySet<string>, saved: string | null) => void

export type AddendaDirty = {
  /** 書きかけのある下書きの鍵。 */
  readonly keys: ReadonlySet<string>
  /** 今の鍵（描画を待たない）。離れる前の確かめ・読み直しの差し替えの判定に使う。 */
  readonly current: RefObject<ReadonlySet<string>>
  readonly report: ReportAddendum
}

export function useAddendaDirty(onChanged?: AddendaChanged): AddendaDirty {
  const [keys, setKeys] = useState<ReadonlySet<string>>(new Set())
  const current = useRef<ReadonlySet<string>>(keys)
  const changed = useRef(onChanged)
  useEffect(() => {
    changed.current = onChanged
  })
  const report = useCallback<ReportAddendum>((key, dirty, saved = false) => {
    if (current.current.has(key) === dirty) return
    const next = new Set(current.current)
    if (dirty) next.add(key)
    else next.delete(key)
    current.current = next
    setKeys(next)
    changed.current?.(next, !dirty && saved ? key : null)
  }, [])
  return { keys, current, report }
}

/** 離れる前の確かめを出している間の、追記の書きかけ。unsaved：保存できたと分かっていない下書き。allSaved：すべて、保存の成功の応答を受け取った。 */
export type LeftAddenda = { readonly unsaved: ReadonlySet<string>; readonly allSaved: boolean }

/** 確かめを出している間に書きかけの鍵が変わった。保存の成功で外れた鍵だけを外し、欄が消えただけの鍵は残す。 */
export function afterAddendaChange(left: LeftAddenda, keys: ReadonlySet<string>, saved: string | null): LeftAddenda {
  const unsaved = new Set([...left.unsaved, ...keys])
  if (saved !== null) unsaved.delete(saved)
  return { unsaved, allSaved: unsaved.size === 0 && (saved !== null || left.allSaved) }
}
