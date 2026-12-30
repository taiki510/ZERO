// 状態を戻す窓と受付一覧の、戻しの言葉（docs/specs/reception-list-remaining.md 14.7）。
import { formatPatientNumber } from '../patients/format'
import type { EncounterRow, EncounterStatus, OpenWorkItem, StatusLabels } from './api'
import { formatTime } from './format'

const kindNames: Record<string, string> = {
  clinical_record: '医師の記録',
  preinterview: '予診',
  prescription: '処方',
  lab_order: '検査の指示',
  disease: '病名',
  nutrition_request: '栄養指導の依頼',
  document: '文書',
}

const kindPanes: Record<string, string> = {
  clinical_record: '診察画面の記録の面',
  preinterview: '予診の面',
  prescription: '診察画面の処方の面',
  lab_order: '診察画面の検査の面',
  disease: '診察画面の病名の面',
  nutrition_request: '診察画面の栄養指導の依頼',
  document: '診察画面の文書の面',
}

export const openWorkStateNames = { draft: '下書き', finalized: '確定' } as const

/** 残るものの種類の言葉。知らない種類は「その他（符号）」と出して隠さない（14.7。数を隠さないことを優先する）。 */
export function openWorkKindName(kind: string): string {
  return kindNames[kind] ?? `その他（${kind}）`
}

/** 片付けるときの画面（下書きは「破棄」、確定は「取消」、医師の記録の確定は「取消・訂正」）。 */
export function openWorkCleanup(item: OpenWorkItem): string {
  // 確定した文書の取消は、文書の一覧（左の列の「文書」）で行う（documents.md 20.8）
  const pane = item.kind === 'document' && item.state === 'finalized' ? '左の列の「文書」' : (kindPanes[item.kind] ?? 'その種類の画面')
  const how = item.state === 'draft' ? '破棄' : item.kind === 'clinical_record' ? '取消・訂正' : '取消'
  return `${pane}（${how}）`
}

/** 残るものの短い並び（完了の後の注意。「医師の記録（確定）1件・処方（確定）1件」）。 */
export function openWorkSummary(items: readonly OpenWorkItem[]): string {
  return items.map((i) => `${openWorkKindName(i.kind)}（${openWorkStateNames[i.state]}）${i.count}件`).join('・')
}

/** 完了の知らせ（14.7 の 200 の行）。 */
export function revertDoneText(row: Pick<EncounterRow, 'patientNumber' | 'name'>, labels: StatusLabels, at: string, from: EncounterStatus, to: EncounterStatus): string {
  return `受付の状態を戻しました（${formatTime(at)}）：患者ID ${formatPatientNumber(row.patientNumber)} ${row.name} 「${labels[from]}」→「${labels[to]}」。`
}

/**
 * 記録を確定した後の受付で、見出しの［状態を戻す］が押せる形で出ていないとき（会計待ち以後・会計連携の止めがある・前の日・要る操作がない）の、
 * 処方・検査の指示の面の案内（PR #924 の臨床安全の S1）。戻せない受付で［状態を戻す］へ案内せず、14.7 の 409 `revert-blocked-by-billing` の文と同じ訂正の道を示す。
 */
export function finishedNotRevertableText(what: '処方' | '検査の指示' | '栄養指導の依頼'): string {
  return `記録を確定した後の受付には${what}を足せません。この受付は状態を戻せないため、直すときは、記録・処方の訂正と、会計連携の訂正の送信で行います。`
}
