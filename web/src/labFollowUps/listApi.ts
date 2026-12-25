// 対応待ちの一覧（7.3）と件数（7.3a）を読む口（docs/specs/lab-result-followups.md。LF1 は 13.3）。知らせを確かめたと記録する口は api.ts の ackUnlink。
// 応答は使う項目だけを確かめて型にする。行と知らせの患者を見分ける組は、受付一覧と同じ読み（parseIdentityRow）で、その行の中のまま持つ
// （ほかの行と組み替えない。FS-4・HZ-010）。
import { UnexpectedResponseError } from '../auth/session'
import { call, parseIdentityRow, type ApiResult, type IdentityRow, type StaffRef } from '../patients/api'
import { parseSpecimenDoubt, type SpecimenDoubt } from './specimenDoubt'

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

const optStr = (value: unknown): string | null => (typeof value === 'string' ? value : null)

function num(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

/** 並びがないことを「0件」と読まない（取り違えて「対応待ちはありません」と出さない）。 */
function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

/** 項目の名前の並び。サーバーが「・」でつないだ1つの文字（未確認の結果の一覧と同じ）。 */
const names = (value: unknown): string[] => (typeof value === 'string' ? value.split('・').filter((n) => n !== '') : [])

/** 職員と、その操作をした時点の職種（7.1。今の職種ではない）。 */
export type FollowUpStaff = StaffRef & { readonly roles: readonly string[] }

function staff(value: unknown): FollowUpStaff | null {
  if (!isRecord(value)) return null
  return {
    staffId: str(value.staffId, '職員ID'),
    displayName: optStr(value.displayName),
    roles: Array.isArray(value.roles) ? value.roles.filter((r): r is string => typeof r === 'string') : [],
  }
}

export type FollowUpBlockedMark = { readonly identitySuspect: boolean; readonly acknowledged: boolean }

/** 一覧の行（7.3 の items[]）。 */
export type FollowUpRow = IdentityRow & {
  readonly followUpId: string
  readonly kindName: string
  readonly memo: string | null
  readonly instructedBy: FollowUpStaff | null
  readonly instructedAt: string
  readonly collectedOn: string | null
  readonly itemNames: readonly string[]
  readonly state: string
  readonly attemptCount: number
  readonly lastAttempt: { readonly occurredAt: string; readonly result: string | null } | null
  readonly completion: { readonly occurredAt: string | null; readonly method: string | null } | null
  readonly unlinkedAt: string | null
  readonly corrected: boolean
  readonly awaitsReview: boolean
  readonly blockedCorrection: FollowUpBlockedMark | null
  /** 同じ検体かもしれない別の結果の取消（6.6b）。null は疑いなし。 */
  readonly specimenDoubt: SpecimenDoubt | null
}

/** 取消の時点の記録（6.7）。誤記の印は、取消の後に付いたものも並べる。 */
export type NoticeRecord = {
  readonly actionId: string
  readonly entryKind: string
  readonly occurredAt: string | null
  readonly method: string | null
  readonly result: string | null
  readonly recordedBy: FollowUpStaff | null
  readonly retraction: { readonly note: string | null; readonly recordedBy: FollowUpStaff | null; readonly recordedAt: string | null } | null
}

/** 結び付けの取消の知らせ（6.7。患者は取り消された結び付けの患者）。 */
export type FollowUpNotice = IdentityRow & {
  readonly followUpId: string
  readonly kindName: string
  readonly instructedBy: FollowUpStaff | null
  readonly instructedAt: string
  readonly collectedOn: string | null
  readonly itemNames: readonly string[]
  readonly contactedPatient: boolean
  readonly unlinkedAt: string
  readonly unlinkedBy: FollowUpStaff | null
  readonly unlinkReason: string | null
  readonly records: readonly NoticeRecord[]
}

export type FollowUpList = {
  readonly totalCount: number
  readonly correctionMarkCount: number
  readonly blockedCorrectionCount: number
  /** 医師がまだ確かめていない、同じ検体の取消のある指示の件数。 */
  readonly specimenDoubtCount: number
  readonly items: readonly FollowUpRow[]
  readonly notices: readonly FollowUpNotice[]
}

function parseRow(value: unknown): FollowUpRow {
  const i = rec(value)
  const last = isRecord(i.lastAttempt) ? i.lastAttempt : null
  const completion = isRecord(i.completion) ? i.completion : null
  const unlinked = isRecord(i.linkUnlinked) ? i.linkUnlinked : null
  const blocked = isRecord(i.blockedCorrection) ? i.blockedCorrection : null
  const doubt = parseSpecimenDoubt(i.specimenDoubt)
  return {
    ...parseIdentityRow(i),
    followUpId: str(i.followUpId, '指示の ID'),
    kindName: str(i.kindName, '種類の名前'),
    memo: optStr(i.memo),
    instructedBy: staff(i.instructedBy),
    instructedAt: str(i.instructedAt, '指示の日時'),
    collectedOn: optStr(i.collectedOn),
    itemNames: names(i.itemNames),
    state: str(i.state, '状態'),
    attemptCount: typeof i.attemptCount === 'number' ? i.attemptCount : 0,
    lastAttempt: last ? { occurredAt: str(last.occurredAt, '試みの日時'), result: optStr(last.result) } : null,
    completion: completion ? { occurredAt: optStr(completion.occurredAt), method: optStr(completion.method) } : null,
    unlinkedAt: unlinked ? str(unlinked.unlinkedAt, '取消の日時') : null,
    // 取り消された結び付けの指示では、応答が印を持っていても使わない（FS-5。6.6 の3。API も返さない）
    corrected: unlinked === null && isRecord(i.correctionMark),
    awaitsReview: unlinked === null && i.reportReviewState === 'pending-corrected',
    // 確かめ済み（acknowledged）は、真のときだけ。読めなければ確かめが要る側に倒す
    blockedCorrection: unlinked === null && blocked ? { identitySuspect: blocked.identitySuspect === true, acknowledged: blocked.acknowledged === true } : null,
    specimenDoubt: unlinked === null ? doubt : null,
  }
}

function parseRecord(value: unknown): NoticeRecord {
  const a = rec(value)
  const x = isRecord(a.retraction) ? a.retraction : null
  return {
    actionId: str(a.actionId, '記録の ID'),
    entryKind: str(a.entryKind, '記録の種類'),
    occurredAt: optStr(a.occurredAt),
    method: optStr(a.method),
    result: optStr(a.result),
    recordedBy: staff(a.recordedBy),
    retraction: x ? { note: optStr(x.note), recordedBy: staff(x.recordedBy), recordedAt: optStr(x.recordedAt) } : null,
  }
}

function parseNotice(value: unknown): FollowUpNotice {
  const n = rec(value)
  return {
    ...parseIdentityRow(n),
    followUpId: str(n.followUpId, '指示の ID'),
    kindName: str(n.kindName, '種類の名前'),
    instructedBy: staff(n.instructedBy),
    instructedAt: str(n.instructedAt, '指示の日時'),
    collectedOn: optStr(n.collectedOn),
    itemNames: names(n.itemNames),
    // 偽と書いてあるときだけ「伝えていない」。読めなければ、伝えた可能性がある側（強い注意）に倒す
    contactedPatient: n.contactedPatient !== false,
    unlinkedAt: str(n.unlinkedAt, '取消の日時'),
    unlinkedBy: staff(n.unlinkedBy),
    unlinkReason: optStr(n.unlinkReason),
    records: list(n.recordsAtUnlink).map(parseRecord),
  }
}

export function parseFollowUpList(value: unknown): FollowUpList {
  const r = rec(value)
  return {
    totalCount: num(r.totalCount, '件数'),
    correctionMarkCount: num(r.correctionMarkCount, '件数'),
    blockedCorrectionCount: num(r.blockedCorrectionCount, '件数'),
    specimenDoubtCount: num(r.specimenDoubtCount, '件数'),
    items: list(r.items).map(parseRow),
    notices: list(r.unlinkNotices).map(parseNotice),
  }
}

/** 一覧の読み方（7.3）。scope=all は画面に置かない（13.3 の2）。 */
export type FollowUpQuery = { readonly scope: 'role' | 'instructed'; readonly include: 'open' | 'closed' }

export const getFollowUpList = ({ scope, include }: FollowUpQuery): Promise<ApiResult<FollowUpList>> =>
  call('GET', `/api/lab-followups?scope=${scope}&include=${include}`, parseFollowUpList)

/** 左の列と範囲の件数（7.3a）。 */
export type FollowUpCount = { readonly role: number; readonly instructed: number; readonly unlinkNotices: number }

function parseFollowUpCount(value: unknown): FollowUpCount {
  const r = rec(value)
  return { role: num(r.role, '件数'), instructed: num(r.instructed, '件数'), unlinkNotices: num(r.unlinkNotices, '件数') }
}

export const getFollowUpCount = (): Promise<ApiResult<FollowUpCount>> => call('GET', '/api/lab-followups/count', parseFollowUpCount)
