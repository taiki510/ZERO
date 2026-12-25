// 同じ検体かもしれない別の報告（docs/specs/lab-results-import.md 6.2.1・6.4.1。HZ-528）。API の形と、画面で共通の文・並び。
// - 取り消した結び付け：7.4 の sameSpecimenUnlinks[] と、7.2（＝7.7）の生きている結び付けの previousUnlinks[]。
// - 取り消した後に同じ患者に残る報告：7.7 の sameSpecimenLinks[] と、取消の知らせ（7.3）の remaining[]。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
import { UnexpectedResponseError } from '../auth/session'
import { parseStaff, type StaffRef } from '../patients/api'
import type { ReviewState } from './api'

function rec(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value as Record<string, unknown>
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function bool(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

/** 何が同じか（6.2.1）。偽のほうを「違う」とは書かない。 */
export type SameGrounds = { readonly sameCollectedOn: boolean; readonly sameOrder: boolean }

/** 別の報告で取り消した、同じ検体と見なせる結び付け（6.2.1）。取り消した報告が別の患者に結び付いているかは返らない。 */
export type SameSpecimenUnlink = SameGrounds & {
  /** 取り消した結び付けの ID。窓に出したものを、結び付けるときに送る（7.5）。 */
  readonly linkId: string
  readonly sourceName: string
  readonly accessionNo: string
  readonly collectedOn: string
  readonly unlinkedAt: string
  readonly unlinkedBy: StaffRef | null
  readonly byMe: boolean
  readonly reason: string
  readonly nowLinkedToThisPatient: boolean
}

export function parseSameSpecimenUnlink(value: unknown): SameSpecimenUnlink {
  const r = rec(value)
  return {
    linkId: str(r.linkId, '取り消した結び付け'),
    sourceName: str(r.sourceName, '検査会社'),
    accessionNo: str(r.accessionNo, '受付番号'),
    collectedOn: str(r.collectedOn, '採取日'),
    sameCollectedOn: bool(r.sameCollectedOn, '採取日が同じ印'),
    sameOrder: bool(r.sameOrder, '指示が同じ印'),
    unlinkedAt: str(r.unlinkedAt, '取り消した日時'),
    unlinkedBy: r.unlinkedBy === null || r.unlinkedBy === undefined ? null : parseStaff(r.unlinkedBy),
    byMe: r.byMe === true,
    reason: str(r.reason, '取消の理由'),
    nowLinkedToThisPatient: bool(r.nowLinkedToThisPatient, '結び付け直した印'),
  }
}

/** いまの結び付けの前にあった取消（6.4.1）。sameReport は、同じ報告そのものを同じ患者に結び付け直したもの。 */
export type PreviousUnlink = SameSpecimenUnlink & { readonly sameReport: boolean }

export function parsePreviousUnlink(value: unknown): PreviousUnlink {
  return { ...parseSameSpecimenUnlink(value), sameReport: bool(rec(value).sameReport, '同じ報告の印') }
}

/** 取り消した（取り消す）結び付けの後に、同じ患者に残る報告（6.4.1）。 */
export type RemainingReport = SameGrounds & {
  readonly reportId: string
  readonly sourceName: string
  readonly accessionNo: string
  readonly collectedOn: string
  readonly method: string
  readonly reviewState: ReviewState
}

export function parseRemainingReport(value: unknown): RemainingReport {
  const r = rec(value)
  return {
    reportId: str(r.reportId, '報告'),
    sourceName: str(r.sourceName, '検査会社'),
    accessionNo: str(r.accessionNo, '受付番号'),
    collectedOn: str(r.collectedOn, '採取日'),
    sameCollectedOn: bool(r.sameCollectedOn, '採取日が同じ印'),
    sameOrder: bool(r.sameOrder, '指示が同じ印'),
    method: str(r.method, '方法'),
    // 知らない値は「未確認」の側に倒す（確認済みと読ませない）
    reviewState: r.reviewState === 'reviewed' || r.reviewState === 'pending-corrected' ? r.reviewState : 'pending',
  }
}

/** 「この結果と採取日・検査の指示が同じ」。 */
export function sameGroundsText(g: SameGrounds, subject = 'この結果'): string {
  return `${subject}と${[...(g.sameCollectedOn ? ['採取日'] : []), ...(g.sameOrder ? ['検査の指示'] : [])].join('・')}が同じ`
}

/** 並び：別の報告で結び付け直されていないもの → 別の報告で結び付け直されているもの → 同じ報告。それぞれ取消の新しい順。 */
export function sortPreviousUnlinks(undone: readonly PreviousUnlink[]): PreviousUnlink[] {
  const group = (u: PreviousUnlink) => (u.sameReport ? 2 : u.nowLinkedToThisPatient ? 1 : 0)
  return [...undone].sort((a, b) => group(a) - group(b) || Date.parse(b.unlinkedAt) - Date.parse(a.unlinkedAt))
}

/** 残る報告の並び：採取日の新しい順。 */
export function sortRemaining<T extends RemainingReport>(remaining: readonly T[]): T[] {
  return [...remaining].sort((a, b) => b.collectedOn.localeCompare(a.collectedOn) || a.accessionNo.localeCompare(b.accessionNo))
}

export const unlinkedElsewhereText = '同じ検体かもしれない別の報告の結び付けが、この患者から取り消されています。'
export const unlinkedBeforeText = 'この報告は、前にこの患者との結び付けが取り消され、結び付け直されています。'

/** この長さ（字）を超える理由は、途中で切らず、開いて全文を読む形にする（「…ではなかった」が切れると逆に読める）。 */
export const shownReasonLimit = 60

/** 囲みを出す場所。文の「次にすること」が変わる。 */
export type UnlinksPlace = 'exam' | 'results' | 'confirm' | 'report'

/** 次にすること。canUndo は、その画面に取消への入口がある職員か。retaken は、別の報告の取消がある（採り直した検体のことがある）。 */
export function nextStepText(place: UnlinksPlace, canUndo: boolean, retaken: boolean): string {
  const lead = retaken ? '採り直した正しい検体のこともあります。' : ''
  const ask = '分からないときは検査会社に問い合わせてください。'
  if (place === 'confirm') return `${lead}この患者の検体か分からないときは、［やめる］で閉じて、検査会社に問い合わせてください。`
  const notThisPatient = `${lead}この患者の検体でないと確かめられたら、`
  if (!canUndo) return `${notThisPatient}取り消せる職員に頼んでください。${ask}`
  if (place === 'exam') return `${notThisPatient}左の列の［検査結果］でこの報告を開き、［結び付けを確かめる］から取り消してください。${ask}`
  if (place === 'results') return `${notThisPatient}［結び付けを確かめる］を開いて、この報告の結び付けを取り消してください。${ask}`
  return `${notThisPatient}下の［結び付けを取り消す］で取り消してください。${ask}`
}
