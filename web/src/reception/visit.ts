// 処方・検査の指示・栄養指導の依頼の行が持つ「どの受診のものか」（受付の値。#1397、docs/specs/record-history.md 3節）。
// 応答の項目の名前と意味は受付1件の読み（GET /api/encounters/{id}）と同じ。ここから外れた形は読み込みの失敗にし、確定の日時で代わりにしない
// （前の受診のものを後の日に訂正すると、確定の日時は今日になり、今日の受診のものと読まれるため）。
import { UnexpectedResponseError } from '../auth/session'
import { formatDate, formatTime } from '../ui/format'

export type VisitValues = {
  /** 受付の診療日（YYYY-MM-DD）。 */
  readonly serviceDate: string
  /** 受付の時刻。 */
  readonly acceptedAt: string
  readonly departmentName: string
}

export function parseVisit(row: Record<string, unknown>): VisitValues {
  const { serviceDate, acceptedAt, department } = row
  const name = typeof department === 'object' && department !== null ? (department as Record<string, unknown>).name : null
  if (typeof serviceDate !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(serviceDate)) throw new UnexpectedResponseError('受診の日の形が違います')
  if (typeof acceptedAt !== 'string' || Number.isNaN(Date.parse(acceptedAt))) throw new UnexpectedResponseError('受付の時刻の形が違います')
  if (typeof name !== 'string' || name === '') throw new UnexpectedResponseError('診療科の形が違います')
  return { serviceDate, acceptedAt, departmentName: name }
}

/** 「09:40 受付 糖尿病内科」。同じ日に受付が2つあるかは一覧だけからは分からないので、いつも出す。 */
export const visitReceptionText = (v: VisitValues): string => `${formatTime(v.acceptedAt)} 受付 ${v.departmentName}`

/** 「2026/11/14（09:40 受付 糖尿病内科）」。 */
export const visitText = (v: VisitValues): string => `${formatDate(v.serviceDate)}（${visitReceptionText(v)}）`
