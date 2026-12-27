// 文書を書く画面の、左右の面が共に使う小さな決まり（どのタブに候補を出すか・欄へのフォーカス）。
import type { DocumentField } from './api'
import { isListKind, isValueKind } from './text'

export type RefTab = 'previous' | 'values' | 'lists' | 'stored' | 'finalized'

/** その欄の候補を出すタブ。 */
export const refTabOf = (f: DocumentField): RefTab => (f.kind === 'disease_list' || f.kind === 'prescription_list' ? 'lists' : 'values')

/** 差し込める欄（手で入れるだけの欄は候補を持たない）。 */
export const insertable = (f: DocumentField): boolean => (isValueKind(f.kind) && f.valueOrigin !== 'manual') || isListKind(f.kind)

/** 欄の入力へフォーカスを移す（差し込む・外すで、押したボタンが消える前に。UI-7-6）。 */
export function focusField(fieldKey: string): void {
  document.querySelector<HTMLElement>(`[data-part="document-write"] [data-focus="${CSS.escape(fieldKey)}"]`)?.focus()
}
