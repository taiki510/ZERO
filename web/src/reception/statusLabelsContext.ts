// 受付の状態の名前を画面の中で共有する仕組み（docs/specs/reception-list-remaining.md 14.9 の「状態の名前をほかの画面がどこから読むか」、7.5）。
// 業務画面の枠（Workspace）が StatusLabelsProvider（StatusLabelsProvider.tsx）で配る。名前は表示だけに使い、判定には符号を使う（6.3）。
import { createContext, useContext } from 'react'
import type { StatusLabels } from './api'
import { statusLabels as defaultStatusLabels } from './format'

export type SharedStatusLabels = { readonly labels: StatusLabels; readonly replace: (labels: StatusLabels) => void }

export const StatusLabelsContext = createContext<SharedStatusLabels>({ labels: defaultStatusLabels, replace: () => {} })

/** 今の状態の名前（7つの符号すべて）。枠の外（試験で枠を置かないとき）は既定の名前。 */
export function useStatusLabels(): StatusLabels {
  return useContext(StatusLabelsContext).labels
}

/** 受付一覧の応答の statusLabels で、共有の名前を差し替える。 */
export function useReplaceStatusLabels(): (labels: StatusLabels) => void {
  return useContext(StatusLabelsContext).replace
}

export function sameStatusLabels(a: StatusLabels, b: StatusLabels): boolean {
  return (Object.keys(a) as (keyof StatusLabels)[]).every((k) => a[k] === b[k])
}
