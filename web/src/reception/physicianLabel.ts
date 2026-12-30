// 担当医の候補に同じ氏名の医師が2人以上いるとき、利用者ID で見分ける（#1451。docs/specs/staff-administration.md 21.8、危険事象の一覧 HZ-805）。
// 同じ氏名の人がいなければ、氏名だけを出す（応答に利用者ID があっても出さない）。
import type { StaffRef } from '../patients/api'
import { comparableName } from '../staff/rules'
import type { PhysicianCandidate } from './api'

const nameOf = (p: StaffRef) => p.displayName ?? '（名前のない職員）'

/** 候補に同じ氏名の別の人がいる医師の、利用者ID。見分ける必要がない医師と、候補にいない人は null。 */
export function namesakeUserId(candidates: readonly PhysicianCandidate[], staffId: string): string | null {
  const self = candidates.find((c) => c.staffId === staffId)
  if (self === undefined) return null
  const name = comparableName(nameOf(self))
  if (!candidates.some((c) => c.staffId !== staffId && comparableName(nameOf(c)) === name)) return null
  return self.userId ?? '読めません'
}

/** 医師の氏名。候補に同じ氏名の別の人がいるときだけ「架空 一郎（利用者ID dr-ichiro）」の形にする。 */
export function physicianLabel(candidates: readonly PhysicianCandidate[], physician: StaffRef): string {
  const userId = namesakeUserId(candidates, physician.staffId)
  return userId === null ? nameOf(physician) : `${nameOf(physician)}（利用者ID ${userId}）`
}
