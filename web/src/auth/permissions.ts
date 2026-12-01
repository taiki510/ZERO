// 権限による表示の出し分けの土台（#93）。使い方と注意は Can.tsx の説明を参照。
// 出し分けは表示の補助にすぎず、許可の判断はサーバー側で行う（ADR-0005）。
import { createContext, useContext } from 'react'

/** 利用者の権限名の集合。null は「権限が分からない」（Provider の外）で、何も出さない側に倒す。 */
export const PermissionContext = createContext<ReadonlySet<string> | null>(null)

/** 利用者がその権限を持つか（表示の出し分けにだけ使う。許可の判断はサーバー）。完全一致だけで比べる。 */
export function useHasPermission(permission: string): boolean {
  const permissions = useContext(PermissionContext)
  return permissions !== null && permissions.has(permission)
}
