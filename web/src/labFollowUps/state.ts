import type { UnlinkAckedBy } from './api'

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

/** 状態のラベルの形（13.5 の表）。 */
export function followUpStateKind(state: string): 'confirmed' | 'voided' | 'plain' {
  if (state === 'completed') return 'confirmed'
  return state === 'withdrawn' || state === 'stopped_by_unlink' ? 'voided' : 'plain'
}

/** 連絡の結果と方法の言葉（13.13）。書式の選び肢・一覧の2段目・記録の並びで同じ言葉にする。 */
export const RESULT_TEXT: Record<string, string> = { reached: 'つながった', not_reached: 'つながらなかった', message_left: '留守電に残した', wrong_number: '番号が違った', other: 'その他' }
export const METHOD_TEXT: Record<string, string> = { phone: '電話', letter: '手紙', in_person: '来院時に直接', other: 'その他', explained_at_visit: '受診時に説明' }

/** 伝え終えた方法の文（13.5 の「電話で伝えた」）。知らない方法は、そうと分かる言葉にする。 */
export function toldText(method: string | null): string {
  switch (method) {
    case 'phone':
    case 'letter':
      return `${METHOD_TEXT[method]}で伝えた`
    case 'in_person':
      return '来院時に直接伝えた'
    case 'explained_at_visit':
      return '受診時に説明した'
    case 'other':
      return 'その他の方法で伝えた'
    default:
      return '伝えた（方法は不明）'
  }
}

/** 取消の知らせに、先に確かめた記録があったときの言い方（13.9）。自分のときに「別の職員」と書かない。一覧（LF1）と詳細（LF2）で同じ文にする。 */
export const alreadyAckedText: Record<Exclude<UnlinkAckedBy, 'this-request'>, string> = {
  'other-staff': 'この知らせは、先に別の職員が確かめたと記録していました',
  'self-earlier': 'この知らせは、あなたが先に確かめたと記録しています',
  unknown: 'この知らせは、確かめたと記録されています',
}

/** 続けて添える文：今回のメモが残っていないこと。 */
export const lostNoteText = (by: Exclude<UnlinkAckedBy, 'this-request'>) => `${by === 'unknown' ? '先に別の職員が記録していた場合は、' : ''}今回のメモは残っていません。`
