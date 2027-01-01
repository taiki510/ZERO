// 面の高さの割り当てを、その面を操作している間は替えない（#1598。docs/specs/visit-flow.md 14.6.1 の3。HZ-901）。
// 下書きの保存の重なりは、記録の欄を離れて処方の面で薬を選び始めた頃に分かる。そこで指示の面を縮めると、候補の一覧が動いて、見えていない候補を Enter で選ぶ・押そうとした薬と別の薬を押す。
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'

/**
 * want に合わせて替わる値。ただし zone の中を操作している間（フォーカスがある、または最後に押した所が zone の中）は前の値のまま持ち、外へ移ってから替える。
 * マウスで外を押したときは、離した後に替える（押している間に配置が動くと、押しが空振りする）。
 */
export function useHeldWhileIn(want: boolean, zone: RefObject<HTMLElement | null>): boolean {
  const [now, setNow] = useState(want)
  const wanted = useRef(want)
  const held = useRef(false)
  const pressing = useRef(false)
  const apply = useCallback(() => {
    if (!held.current && !pressing.current) setNow(wanted.current)
  }, [])
  useLayoutEffect(() => {
    wanted.current = want
    apply()
  }, [want, apply])
  useEffect(() => {
    const at = (e: Event) => {
      // 窓（確かめ・テンプレートなど）の中の操作では決めない。閉じると、フォーカスは開く前の所へ戻る
      if (e.target instanceof Element && e.target.closest('[role="dialog"]') === null) held.current = zone.current?.contains(e.target) === true
    }
    const onFocus = (e: Event) => {
      at(e)
      apply()
    }
    const onDown = (e: Event) => {
      pressing.current = true
      at(e)
    }
    const onUp = () => {
      pressing.current = false
      window.setTimeout(apply, 0) // 続く click が終わってから
    }
    document.addEventListener('focusin', onFocus, true)
    document.addEventListener('mousedown', onDown, true)
    document.addEventListener('mouseup', onUp, true)
    return () => {
      document.removeEventListener('focusin', onFocus, true)
      document.removeEventListener('mousedown', onDown, true)
      document.removeEventListener('mouseup', onUp, true)
    }
  }, [zone, apply])
  return now
}
