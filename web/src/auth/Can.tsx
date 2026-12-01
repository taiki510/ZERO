// 利用者の権限に応じて、画面の要素を出し分ける枠組み（#93）。
//
// 【大事】この出し分けは表示の補助にすぎない。許可するかどうかの判断は、すべてサーバー側で、
// リクエストごとに患者単位・操作単位で行う（ADR-0005）。ボタンを隠しても、APIを直接呼べば
// サーバーが拒否しなければならない。画面でボタンが出ていることを、許可の根拠にしない。
// 権限の名前と、サーバーの認可との結び付けは #85（T-13）で決める。
//
// 権限が分からないとき（Provider の外）は出さない側に倒す。名前は完全一致だけで比べ、
// 前方一致・部分一致・ワイルドカードは扱わない（似た名前の権限で通さないため）。
import { useMemo, type ReactNode } from 'react'
import { PermissionContext, useHasPermission } from './permissions'

type PermissionProviderProps = {
  /** サーバーがセッションで返した、利用者の権限名の一覧。 */
  permissions: readonly string[]
  children?: ReactNode
}

export function PermissionProvider({ permissions, children }: PermissionProviderProps) {
  const value = useMemo(() => new Set(permissions), [permissions])
  return <PermissionContext.Provider value={value}>{children}</PermissionContext.Provider>
}

type CanProps = {
  permission: string
  /** 権限がないときに代わりに出すもの。省略すると何も出さない。 */
  fallback?: ReactNode
  children?: ReactNode
}

/** 権限があるときだけ子を出す（表示の補助。許可の判断はサーバー側で行う。ADR-0005）。 */
export function Can({ permission, fallback = null, children }: CanProps) {
  return useHasPermission(permission) ? children : fallback
}
