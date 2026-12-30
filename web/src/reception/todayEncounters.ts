// 患者の今日の受付の文（docs/specs/patient-today-encounters.md 9.3・9.5）。「本日」の札と、受付の段の知らせが同じ文を使う。
import type { TodayEncounter } from './api'

/** 取消でない受付か。受付があるかどうかは、これだけを数える。 */
export const isLive = (e: Pick<TodayEncounter, 'status'>) => e.status !== 'cancelled'

/** 担当医。表示名が読めなくても行を落とさず、空にもしない（受付の段の選択肢と同じ文字。9.1）。 */
export const physicianName = (e: Pick<TodayEncounter, 'attendingPhysician'>) => e.attendingPhysician.displayName ?? '（名前のない職員）'

/** 見出しの横の、受付の有無の文。来院した方と受付を結び付けて言い切らない（「この方は受付済みです」と書かない。HZ-108）。 */
export function countText(items: readonly TodayEncounter[]): string {
  const live = items.filter(isLive).length
  const cancelled = items.length - live
  if (live > 0) return `本日の受付が${live}件あります${cancelled > 0 ? `（ほかに取消 ${cancelled}件）` : ''}。`
  return cancelled > 0 ? `いま、本日の受付はありません（取消 ${cancelled}件）。` : '本日の受付はありません。'
}

/**
 * 受付を読めなかったときの文。「受付はありません」と読める文にしない（UI-6-10）。
 * bookedToo：予約も読めなかった（知らせを1つにまとめる）。next：次にすること（accept＝確かめてから受け付ける、check＝確かめるだけ、none＝書かない）。
 */
export function readFailedText({ bookedToo = false, next }: { bookedToo?: boolean; next: 'accept' | 'check' | 'none' }): string {
  const lead = `この患者の本日の受付${bookedToo ? 'と予約' : ''}を読み込めませんでした。受付が既にあるかどうかは分かっていません。`
  if (next === 'none') return lead
  return `${lead}受付一覧${bookedToo ? 'と予約一覧' : ''}で確かめて${next === 'accept' ? 'から受け付けて' : ''}ください。`
}
