// 今の画面（web/src/index.css の見た目）と、見た目の決まり（docs/specs/visual-design.md）の見た目のどちらで出すか（#664）。
//
// Notice・Dialog・PatientNumber は、今の画面がたくさん使っている。#664 では置き場を web/src/ui/ に移すだけで、
// それを使っている画面の見た目と振る舞いは変えない（今の画面は T6a・段2 で載せ替える）。そのため、既定は今の見た目（'legacy'）にし、
// ZeroLook で囲んだところ（部品の見本帳、載せ替えの済んだ画面）だけを見た目の決まりの形（'zero'）で出す。
// 載せ替えが済んだら、この切り替えと今の見た目の分岐を消す。
import { createContext, useContext } from 'react'

export type Look = 'legacy' | 'zero'

export const LookContext = createContext<Look>('legacy')

/** 見た目の決まりの形で出すところか。 */
export function useZeroLook(): boolean {
  return useContext(LookContext) === 'zero'
}
