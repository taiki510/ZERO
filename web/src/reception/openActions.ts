// 受付から開ける画面と、その職種の既定（docs/specs/visit-flow.md 14.3節、patient-today-encounters.md 7.4）。
// 受付一覧の帯・Enter と、患者の基本情報の「本日」の札が、同じ規則を使う。開く処理は呼ぶ側が持つ（札は患者を開き直さない）。
import type { EncounterStatus } from './api'

/** 開ける画面。並びは職種によらず固定（先頭が既定になる）。 */
export type EncounterScreen = 'exam' | 'preinterview' | 'billing'

export const encounterScreenLabels: Record<EncounterScreen, string> = { exam: '診察画面を開く', preinterview: '予診を開く', billing: '会計連携を開く' }

/** 出し分けに使う権限の名前（表示の補助。許可の判断はサーバー。ADR-0005）。職種の名前では決めない。 */
export const ENCOUNTER_SCREEN_PERM = {
  /** 患者を開く。 */
  read: 'patient.basic.read',
  exam: 'record.physician.write',
  /** 予診を記録する（看護師。#531。医師は診察画面で読む） */
  preinterview: 'preinterview.record',
  billing: 'billing.operate.view',
} as const

/** 権限と受付の状態から、開ける画面を決める。先頭が既定：医師は診察画面、看護師は予診（#531）、医事職員は会計連携。取消した受付は開かない。 */
export function encounterScreens(status: EncounterStatus, can: { readonly open: boolean } & Readonly<Record<EncounterScreen, boolean>>): readonly EncounterScreen[] {
  if (status === 'cancelled' || !can.open) return []
  return (['exam', 'preinterview', 'billing'] as const).filter((s) => can[s])
}
