import type { ReactNode } from 'react'

/**
 * 中の部品をそのまま出す。古い見た目との切り替え（#664）は #1596 でなくなり、共通部品はいつも見た目の決まり
 * （docs/specs/visual-design.md）の形で出る。呼んでいる画面から外すのは、別の整理で行う。
 */
export function ZeroLook({ children }: { children: ReactNode }) {
  return <>{children}</>
}
