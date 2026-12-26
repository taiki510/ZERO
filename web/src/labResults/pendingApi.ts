// 未確認の一覧（7.3）・件数（7.4）・知らせの既読（7.6・7.8）を呼ぶ口（lab-results-review.md 7節。LP は 13.7）。API の形の正本は設計メモ 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 行と知らせの患者を見分ける組は、受付一覧と同じ読み（parseIdentityRow）で、その行の中のまま持つ（ほかの行と組み替えない。LS-7・HZ-010）。
import { UnexpectedResponseError } from '../auth/session'
import { call, parseIdentityRow, type ApiResult, type IdentityRow, type StaffRef } from '../patients/api'
import type { BlockedMark, ReviewState } from './api'
import { parseCitedVersions, parseInvolvement, type CitedVersions } from './citedVersions'
import { parseRemainingReport, type RemainingReport } from './sameSpecimen'

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function optStr(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function num(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function optNum(value: unknown): number | null {
  return typeof value === 'number' && Number.isInteger(value) ? value : null
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

/** 項目の名前の並び。7.3 はサーバーが項目の順に「・」でつないだ1つの文字（過去の記録の行と同じ。HistoryScreen）。 */
function names(value: unknown): string[] {
  return typeof value === 'string' ? value.split('・').filter((n) => n !== '') : []
}

function staff(value: unknown): StaffRef | null {
  if (!isRecord(value)) return null
  return { staffId: str(value.staffId, '職員ID'), displayName: optStr(value.displayName) }
}

/** 知らない値は「未確認」の側に倒す（確認済みと読ませない）。 */
function reviewState(value: unknown): ReviewState {
  return value === 'reviewed' || value === 'pending-corrected' ? value : 'pending'
}

function blocked(value: unknown): BlockedMark | null {
  if (!isRecord(value)) return null
  return { latestRejectedAt: str(value.latestRejectedAt, '日時'), reason: str(value.reason, '理由'), count: num(value.count, '件数') }
}

/** 7.3 の行。患者を見分ける組は行の中のまま。 */
export type PendingRow = IdentityRow & {
  readonly reportId: string
  readonly itemNames: readonly string[]
  readonly collectedOn: string
  readonly reportedOn: string
  readonly sourceName: string
  readonly hasOutOfReference: boolean
  readonly hasUrgentFlag: boolean
  readonly reviewState: ReviewState
  readonly blockedCorrection: BlockedMark | null
  /** 別の報告で結び付けの取消あり（lab-results-import.md 6.4.1）。 */
  readonly sameSpecimenUnlinked: boolean
  readonly pendingSince: string
  readonly pendingDays: number
  readonly overdue: boolean
  readonly reviewer: StaffRef | null
  /** scope=all のときだけ（mine では null）。 */
  readonly reviewerActive: boolean | null
  /** 前に自分が確認したか（訂正で戻ったことが分かる）。 */
  readonly reviewedByMe: boolean
}

/** 残っている報告の1件。下の2つは、応答になければ null（窓で「読み込めていません」と出し、記録させない。lab-result-followups.md 6.6b の8）。 */
export type RemainingAfterUnlink = RemainingReport &
  CitedVersions & {
  readonly reviewedByMe: boolean
  /** この報告を自分が確認したか、対応を指示した。自分がこの知らせを確かめたと記録すると、この報告への対応を対応済みにできるようになる。 */
  readonly concernsMe: boolean | null
  /** この報告の結果を、患者に伝えた記録がある。 */
  readonly toldPatient: boolean | null
}

/** 結び付けの取消の知らせ（6.7）。患者は前の患者。 */
export type UnlinkNotice = IdentityRow &
  CitedVersions & {
  /** なぜ自分に出ているか（reviewed-or-instructed・record-printed）。応答になければ null（basis だけで文を決める）。 */
  readonly myInvolvement: readonly string[] | null
  readonly reportId: string
  readonly linkNo: number
  readonly collectedOn: string
  readonly itemNames: readonly string[]
  readonly reviewedAt: string | null
  readonly unlinkedAt: string
  readonly unlinkedBy: StaffRef | null
  readonly unlinkReason: string | null
  /** この報告を確認・指示したから出る知らせか、同じ患者に残る別の報告を確認・指示したから出る知らせか（lab-results-import.md 6.4.1）。 */
  readonly basis: 'this-report' | 'remaining-report'
  /** 取り消した報告が、その後この患者に結び付け直されている。 */
  readonly nowLinkedToThisPatient: boolean
  /** 同じ検体かもしれないのに、この患者に結び付いたままの別の報告。並びがない応答は使わない（残りがないように見せない）。 */
  readonly remaining: readonly RemainingAfterUnlink[]
}

/** 取り込めていない訂正の知らせ（6.10 の3）。患者は今の結び付けの患者。 */
export type BlockedNotice = IdentityRow & {
  readonly reportId: string
  readonly rejectionId: string
  readonly collectedOn: string
  readonly sourceName: string
  readonly rejectedAt: string
  readonly reason: string
  readonly reviewState: ReviewState
  readonly reviewedByMe: boolean
}

/** highlightAfterDaysSource（5.6・7.3）：stored（保存した値）、default（値なし）、failSafe（保存した値が読めず目立たせない側に倒した）。 */
export type HighlightSource = 'stored' | 'default' | 'failSafe'

export type PendingList = {
  readonly totalCount: number
  readonly urgentCount: number
  readonly highlightAfterDays: number | null
  readonly highlightSource: HighlightSource
  /** scope=all のときだけ。 */
  readonly reviewerInactiveCount: number | null
  readonly items: readonly PendingRow[]
  readonly unlinkNotices: readonly UnlinkNotice[]
  readonly blockedNotices: readonly BlockedNotice[]
}

export function parsePending(v: unknown): PendingList {
  const r = rec(v)
  const items = list(r.items).map((x): PendingRow => {
    const i = rec(x)
    return {
      ...parseIdentityRow(i),
      reportId: str(i.reportId, '報告'),
      itemNames: names(i.itemNames),
      collectedOn: str(i.collectedOn, '採取日'),
      reportedOn: str(i.reportedOn, '報告日'),
      sourceName: optStr(i.sourceName) ?? '',
      hasOutOfReference: i.hasOutOfReference === true,
      hasUrgentFlag: i.hasUrgentFlag === true,
      reviewState: reviewState(i.reviewState),
      blockedCorrection: blocked(i.blockedCorrection),
      sameSpecimenUnlinked: i.sameSpecimenUnlinked === true,
      pendingSince: str(i.pendingSince, '日時'),
      pendingDays: num(i.pendingDays, '日数'),
      overdue: i.overdue === true,
      reviewer: staff(i.reviewer),
      reviewerActive: typeof i.reviewerActive === 'boolean' ? i.reviewerActive : null,
      reviewedByMe: i.reviewedByMe === true,
    }
  })
  const unlinkNotices = (Array.isArray(r.unlinkNotices) ? r.unlinkNotices : []).map((x): UnlinkNotice => {
    const n = rec(x)
    return {
      ...parseIdentityRow(n),
      reportId: str(n.reportId, '報告'),
      linkNo: num(n.linkNo, '結び付けの番号'),
      collectedOn: str(n.collectedOn, '採取日'),
      itemNames: names(n.itemNames),
      reviewedAt: optStr(n.reviewedAt),
      unlinkedAt: str(n.unlinkedAt, '日時'),
      unlinkedBy: staff(n.unlinkedBy),
      unlinkReason: optStr(n.unlinkReason),
      ...parseCitedVersions(n),
      myInvolvement: parseInvolvement(n.myInvolvement),
      basis: n.basis === 'remaining-report' ? 'remaining-report' : 'this-report',
      nowLinkedToThisPatient: n.nowLinkedToThisPatient === true,
      remaining: list(n.remaining).map((m): RemainingAfterUnlink => {
        const { reviewedByMe, concernsMe, toldPatient } = rec(m)
        return {
          ...parseRemainingReport(m),
          ...parseCitedVersions(rec(m)),
          reviewedByMe: reviewedByMe === true,
          concernsMe: typeof concernsMe === 'boolean' ? concernsMe : null,
          toldPatient: typeof toldPatient === 'boolean' ? toldPatient : null,
        }
      }),
    }
  })
  const blockedNotices = (Array.isArray(r.blockedCorrectionNotices) ? r.blockedCorrectionNotices : []).map((x): BlockedNotice => {
    const n = rec(x)
    return {
      ...parseIdentityRow(n),
      reportId: str(n.reportId, '報告'),
      rejectionId: str(n.rejectionId, '拒否'),
      collectedOn: str(n.collectedOn, '採取日'),
      sourceName: optStr(n.sourceName) ?? '',
      rejectedAt: str(n.rejectedAt, '日時'),
      reason: str(n.reason, '理由'),
      reviewState: reviewState(n.reviewState),
      reviewedByMe: n.reviewedByMe === true,
    }
  })
  const source = r.highlightAfterDaysSource
  return {
    totalCount: num(r.totalCount, '件数'),
    urgentCount: num(r.urgentCount, '件数'),
    highlightAfterDays: optNum(r.highlightAfterDays),
    // 知らない値は「読めない」の側に倒す（目立たせていないことを画面に出す）。
    highlightSource: source === 'stored' || source === 'default' ? source : 'failSafe',
    reviewerInactiveCount: optNum(r.reviewerInactiveCount),
    items,
    unlinkNotices,
    blockedNotices,
  }
}

export type PendingScope = 'mine' | 'all'

export function getPending(scope: PendingScope): Promise<ApiResult<PendingList>> {
  return call('GET', `/api/lab-reviews/pending?scope=${scope}`, parsePending)
}

/** 7.4 左の列の件数。 */
export type PendingCount = {
  readonly mine: number
  readonly all: number
  readonly reviewerInactive: number
  readonly unlinkNotices: number
  readonly blockedNotices: number
}

export function parsePendingCount(v: unknown): PendingCount {
  const r = rec(v)
  return {
    mine: num(r.mine, '件数'),
    all: num(r.all, '件数'),
    reviewerInactive: num(r.reviewerInactive, '件数'),
    unlinkNotices: num(r.unlinkNotices, '件数'),
    blockedNotices: num(r.blockedCorrectionNotices, '件数'),
  }
}

export function getPendingCount(): Promise<ApiResult<PendingCount>> {
  return call('GET', '/api/lab-reviews/pending/count', parsePendingCount)
}

export type AckBody = { readonly requestId: string; readonly patientId: string }

/** 7.6 結び付けの取消の知らせを確かめたと記録する。patientId は知らせの応答の患者（前の患者。開いている患者と照らさない。13.7）。 */
export function postUnlinkAck(reportId: string, linkNo: number, body: AckBody): Promise<ApiResult<null>> {
  return call('POST', `/api/lab-reports/${encodeURIComponent(reportId)}/links/${linkNo}/unlink-notices/ack`, () => null, body)
}

/** 7.8 取り込めていない訂正の知らせを確かめたと記録する。patientId は知らせの応答の患者（今の結び付けの患者）。 */
export function postBlockedAck(reportId: string, rejectionId: string, body: AckBody): Promise<ApiResult<null>> {
  return call('POST', `/api/lab-reports/${encodeURIComponent(reportId)}/blocked-corrections/${encodeURIComponent(rejectionId)}/ack`, () => null, body)
}
