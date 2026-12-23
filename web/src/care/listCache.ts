// 継続管理の一覧（K1）の、前に読んだ内容と絞り込み。［一覧に戻る］のとき、読み直しの応答を待つ間も前の一覧を出すために、枠（Workspace）が持つ。
import type { Conditions, ListFilter, TaskList } from './api'

export type CareListCache = { readonly filter: ListFilter; /** 作業の種類の絞り込み（'all' か種類の符号）。画面の中だけで絞る。 */ readonly kind: string; readonly closedFrom: string | null; readonly conditions: Conditions | null; readonly list: TaskList | null }

export function newCareListCache(): CareListCache {
  return { filter: 'all', kind: 'all', closedFrom: null, conditions: null, list: null }
}
