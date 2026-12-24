// 診察画面で開いている受付（受診時に説明の記録に使う。docs/specs/lab-result-followups.md 6.4・13.7）。

export type ExamVisit = {
  readonly encounterId: string
  readonly patientId: string
  readonly serviceDate: string
  readonly acceptedAt: string
  readonly departmentName: string
  readonly status: string
}

/** 医療機関の地域の今日（受付の日と比べる）。 */
function clinicToday(): string {
  return new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
}

/** 指示に添えられる受付か（開いている患者の受付で、取消でない）。 */
export const visitOf = (visit: ExamVisit | null, patientId: string): ExamVisit | null =>
  visit !== null && visit.patientId === patientId && visit.status !== 'cancelled' ? visit : null

/** 受診時に説明したと記録できる受付か（開いている患者の、今日の、取消でない受付。13.7 の3）。 */
export const explainableVisit = (visit: ExamVisit | null, patientId: string): ExamVisit | null => {
  const v = visitOf(visit, patientId)
  return v !== null && v.serviceDate === clinicToday() ? v : null
}
