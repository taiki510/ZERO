import type { ReactNode } from 'react'
import { LookContext } from './lookContext'

/** 中の部品を、見た目の決まり（docs/specs/visual-design.md）の形で出す（lookContext.ts）。 */
export function ZeroLook({ children }: { children: ReactNode }) {
  return <LookContext.Provider value="zero">{children}</LookContext.Provider>
}
