// 対応の状態の文字（docs/specs/lab-result-followups.md 13.5）。一覧・詳細・指示の並びで同じ言葉にする（UI-4-2）。
const STATE_TEXT: Record<string, string> = {
  pending: '対応待ち',
  unreached: '連絡がつかず残す',
  completed: '対応済み',
  withdrawn: '取り下げ',
  stopped_by_unlink: '結び付けの取消により中止',
}

/** 状態の文字。知らない値は「不明な状態（値）」。対応済みの後に結び付けが取り消されたものは、そうと分かる言葉にする。 */
export function followUpStateText(state: string, linkUnlinked: boolean): string {
  if (state === 'completed' && linkUnlinked) return '対応済み（後で結び付けが取り消された）'
  return STATE_TEXT[state] ?? `不明な状態（${state}）`
}
