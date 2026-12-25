// 検査結果の表示と医師の確認の API（docs/specs/lab-results-review.md 7節）を呼ぶ口。API の形の正本は設計メモ 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 7.1・7.2 の応答の先頭の patientId は、ここでは照らさない（照らす相手は画面が開いている患者の ID。LS-1。画面の側で照らす）。
import { UnexpectedResponseError } from '../auth/session'
import { parseSummary, type FollowUpSummary } from '../labFollowUps/api'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import { parsePreviousUnlink, type PreviousUnlink } from './sameSpecimen'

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

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function staff(value: unknown): StaffRef | null {
  if (!isRecord(value)) return null
  return { staffId: str(value.staffId, '職員ID'), displayName: optStr(value.displayName) }
}

/** 確認の状態（7.1 の reports[]・7.2）。知らない値は「未確認」の側に倒す（確認済みと読ませない）。 */
export type ReviewState = 'pending' | 'pending-corrected' | 'reviewed'

function reviewState(value: unknown): ReviewState {
  return value === 'reviewed' || value === 'pending-corrected' ? value : 'pending'
}

/** 基準範囲との比べ（6.2）。知らない値は「比べていない」。 */
export type ReferenceComparison = 'above' | 'below' | 'within' | 'not-compared'

function comparison(value: unknown): ReferenceComparison {
  return value === 'above' || value === 'below' || value === 'within' ? value : 'not-compared'
}

/** 取り込めていない訂正の印（6.10 の1）。 */
export type BlockedMark = { readonly latestRejectedAt: string; readonly reason: string; readonly count: number }

function blocked(value: unknown): BlockedMark | null {
  if (!isRecord(value)) return null
  return { latestRejectedAt: str(value.latestRejectedAt, '日時'), reason: str(value.reason, '理由'), count: num(value.count, '件数') }
}

/** 値の1つ（7.1 の点・7.2 の今の値）。値は届いた文字のまま（HZ-529）。 */
export type LabValue = {
  readonly resultId: string
  readonly versionNumber: number
  readonly itemCode: string
  readonly itemName: string
  readonly valueText: string
  readonly valueNumeric: number | null
  readonly unit: string
  readonly referenceLow: string | null
  readonly referenceHigh: string | null
  readonly referenceText: string | null
  readonly referenceComparison: ReferenceComparison
  readonly labFlag: string
  /** none・corrected（版2以降）・added-by-correction（訂正で足された項目）。 */
  readonly correctionState: string
}

export function parseLabValue(v: unknown, fallbackItem?: { itemCode: string; itemName: string }): LabValue {
  const r = rec(v)
  return {
    resultId: str(r.resultId, '値の識別子'),
    versionNumber: num(r.versionNumber, '版'),
    itemCode: typeof r.itemCode === 'string' ? r.itemCode : (fallbackItem?.itemCode ?? ''),
    itemName: typeof r.itemName === 'string' ? r.itemName : (fallbackItem?.itemName ?? ''),
    valueText: str(r.valueText, '値'),
    valueNumeric: typeof r.valueNumeric === 'number' ? r.valueNumeric : null,
    unit: typeof r.unit === 'string' ? r.unit : '',
    referenceLow: optStr(r.referenceLow),
    referenceHigh: optStr(r.referenceHigh),
    referenceText: optStr(r.referenceText),
    referenceComparison: comparison(r.referenceComparison),
    labFlag: typeof r.labFlag === 'string' ? r.labFlag : '',
    correctionState: typeof r.correctionState === 'string' ? r.correctionState : 'none',
  }
}

export type LabPoint = LabValue & {
  readonly reportId: string
  readonly collectedOn: string
  readonly blockedCorrection: BlockedMark | null
  /** 同じ検体かもしれない別の報告の、この患者との結び付けが取り消されている（lab-results-import.md 6.4.1。HZ-528）。 */
  readonly sameSpecimenUnlinked: boolean
}

export type LabSeries = {
  readonly key: string
  /** 検査会社（6.1 の系列の鍵の1つ。検査会社をまたいで系列をつながない）。 */
  readonly sourceId: string
  readonly itemCode: string
  readonly itemName: string
  readonly unit: string
  readonly sourceName: string
  /** 同じ項目で単位の違う系列の単位（6.1。「単位が違う系列あり」）。 */
  readonly otherUnits: readonly string[]
  readonly points: readonly LabPoint[]
}

export type LabReportSummary = {
  readonly reportId: string
  readonly collectedOn: string
  readonly reportedOn: string
  readonly sourceName: string
  readonly linkNo: number
  readonly reviewState: ReviewState
  readonly corrected: boolean
  readonly blockedCorrection: BlockedMark | null
  /** 同じ検体かもしれない別の報告の、この患者との結び付けが取り消されている（lab-results-import.md 6.4.1。HZ-528）。 */
  readonly sameSpecimenUnlinked: boolean
  readonly hasUrgentFlag: boolean
  readonly hasOutOfReference: boolean
  /** この報告への対応の指示（生きている結び付けのものだけ。lab-result-followups.md 6.9）。応答になければ null（「指示なし」と読ませない。HZ-575）。 */
  readonly followUps: readonly FollowUpSummary[] | null
}

/** 7.1 患者の結果の表。patientId は応答の先頭のまま（画面が照らす）。 */
export type LabTable = {
  readonly patientId: string | null
  readonly pendingCount: number
  readonly series: readonly LabSeries[]
  readonly reports: readonly LabReportSummary[]
}

export function parseTable(v: unknown): LabTable {
  const r = rec(v)
  const series = list(r.series).map((s) => {
    const x = rec(s)
    const itemCode = str(x.itemCode, '項目')
    const itemName = str(x.itemName, '項目の名前')
    const unit = typeof x.unit === 'string' ? x.unit : ''
    const others = Array.isArray(x.otherUnitSeries) ? x.otherUnitSeries.map((o) => (isRecord(o) && typeof o.unit === 'string' ? o.unit : '')) : []
    const sourceId = str(x.sourceId, '検査会社')
    return {
      key: `${sourceId}|${itemCode}|${unit}`,
      sourceId,
      itemCode,
      itemName,
      unit,
      sourceName: optStr(x.sourceName) ?? '',
      otherUnits: others,
      points: list(x.points).map((p) => {
        const pr = rec(p)
        return { ...parseLabValue(p, { itemCode, itemName }), unit: typeof pr.unit === 'string' ? pr.unit : unit, reportId: str(pr.reportId, '報告'), collectedOn: str(pr.collectedOn, '採取日'), blockedCorrection: blocked(pr.blockedCorrection), sameSpecimenUnlinked: pr.sameSpecimenUnlinked === true }
      }),
    }
  })
  const reports = list(r.reports).map((x) => {
    const rr = rec(x)
    const link = rec(rr.link)
    const source = isRecord(rr.source) ? rr.source : {}
    return {
      reportId: str(rr.reportId, '報告'),
      collectedOn: str(rr.collectedOn, '採取日'),
      reportedOn: str(rr.reportedOn, '報告日'),
      sourceName: optStr(source.name) ?? '',
      linkNo: num(link.linkNo, '結び付けの番号'),
      reviewState: reviewState(rr.reviewState),
      corrected: rr.correctionState === 'corrected',
      blockedCorrection: blocked(rr.blockedCorrection),
      sameSpecimenUnlinked: rr.sameSpecimenUnlinked === true,
      hasUrgentFlag: rr.hasUrgentFlag === true,
      hasOutOfReference: rr.hasOutOfReference === true,
      followUps: Array.isArray(rr.followUps) ? rr.followUps.map(parseSummary) : null,
    }
  })
  return { patientId: optStr(r.patientId), pendingCount: num(r.pendingCount, '件数'), series, reports }
}

export type ReviewRecord = {
  /** 確認の ID（後から対応を指示するときに、どの確認に対する指示かを送る）。応答になければ null。 */
  readonly reviewId: string | null
  readonly reviewedBy: StaffRef | null
  readonly reviewedAt: string
  /** 呼んだ職員の確認か（13.5 の 409 already-reviewed の文に使う）。 */
  readonly byMe: boolean
  readonly versions: readonly { itemCode: string; versionNumber: number }[]
}

export type LinkRecord = {
  readonly linkNo: number
  readonly patientId: string
  readonly method: string
  readonly differingFields: readonly string[]
  readonly reason: string | null
  readonly linkedBy: StaffRef | null
  readonly linkedAt: string | null
  readonly reviewer: StaffRef | null
  readonly unlinked: boolean
  /** 生きている結び付けだけ：別の報告で結び付けの取消あり（真偽だけは管理栄養士にも返る）。 */
  readonly sameSpecimenUnlinked: boolean
  /** 生きている結び付けだけ：いまの結び付けの前にあった取消。応答に並びがなければ null（管理栄養士。中身を推測で補わない）。 */
  readonly previousUnlinks: readonly PreviousUnlink[] | null
  readonly reviews: readonly ReviewRecord[]
}

/** 7.2 報告の詳細。patientId は今の結び付けの患者（なければ null。画面が照らす）。 */
export type LabReportDetail = {
  readonly patientId: string | null
  readonly reportId: string
  readonly accessionNo: string
  readonly collectedOn: string
  readonly reportedOn: string
  /** 検査会社（「これまで」の前の値を同じ検査会社の系列から取るため。6.1）。 */
  readonly sourceId: string
  readonly sourceName: string
  readonly reviewState: ReviewState
  readonly corrected: boolean
  readonly blockedCorrections: readonly { rejectedAt: string; reason: string }[]
  readonly orderedTests: readonly string[]
  readonly items: readonly LabValue[]
  /** 生きている結び付け（なければ null。確認の要求の linkNo はここから取る。LS-3）。 */
  readonly liveLink: LinkRecord | null
  readonly links: readonly LinkRecord[]
}

export function parseDetail(v: unknown): LabReportDetail {
  const r = rec(v)
  const source = isRecord(r.source) ? r.source : {}
  const links = list(r.links).map((x): LinkRecord => {
    const l = rec(x)
    return {
      linkNo: num(l.linkNo, '結び付けの番号'),
      patientId: str(l.patientId, '患者'),
      method: typeof l.method === 'string' ? l.method : '',
      differingFields: Array.isArray(l.differingFields) ? l.differingFields.filter((f): f is string => typeof f === 'string') : [],
      reason: optStr(l.reason),
      linkedBy: staff(l.linkedBy),
      linkedAt: optStr(l.linkedAt),
      reviewer: staff(l.reviewer),
      unlinked: isRecord(l.unlink) || typeof l.unlinkedAt === 'string',
      sameSpecimenUnlinked: l.sameSpecimenUnlinked === true,
      previousUnlinks: Array.isArray(l.previousUnlinks) ? l.previousUnlinks.map(parsePreviousUnlink) : null,
      reviews: (Array.isArray(l.reviews) ? l.reviews : []).map((w) => {
        const wr = rec(w)
        return {
          reviewId: optStr(wr.reviewId),
          reviewedBy: staff(wr.reviewedBy),
          reviewedAt: str(wr.reviewedAt, '日時'),
          byMe: wr.byMe === true,
          versions: (Array.isArray(wr.items) ? wr.items : []).map((i) => {
            const ir = rec(i)
            return { itemCode: str(ir.itemCode, '項目'), versionNumber: num(ir.versionNumber, '版') }
          }),
        }
      }),
    }
  })
  return {
    patientId: optStr(r.patientId),
    reportId: str(r.reportId, '報告'),
    accessionNo: typeof r.accessionNo === 'string' ? r.accessionNo : '',
    collectedOn: str(r.collectedOn, '採取日'),
    reportedOn: str(r.reportedOn, '報告日'),
    sourceId: str(source.sourceId, '検査会社'),
    sourceName: optStr(source.name) ?? '',
    reviewState: reviewState(r.reviewState),
    corrected: r.correctionState === 'corrected',
    blockedCorrections: (Array.isArray(r.blockedCorrections) ? r.blockedCorrections : []).map((b) => {
      const br = rec(b)
      return { rejectedAt: str(br.rejectedAt, '日時'), reason: str(br.reason, '理由') }
    }),
    orderedTests: (Array.isArray(r.orderedTests) ? r.orderedTests : []).filter((t): t is string => typeof t === 'string'),
    items: list(r.items).map((i) => parseLabValue(i)),
    liveLink: links.filter((l) => !l.unlinked).at(-1) ?? null,
    links,
  }
}

/**
 * 7.1 の読み。accessReason は、患者を開いたときに選んだ開く理由（予約・受付のない患者で、医療機関が理由を求める設定のときに要る。
 * 付けないと 403 access-reason-required になる）。過去の記録の読み（records/api.ts）と同じ形で付ける。
 */
export function getLabTable(patientId: string, from?: string, accessReason: string | null = null): Promise<ApiResult<LabTable>> {
  const params = new URLSearchParams()
  if (from !== undefined) params.set('from', from)
  if (accessReason !== null) params.set('accessReason', accessReason)
  const text = params.toString()
  const query = text === '' ? '' : `?${text}`
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}/lab-results${query}`, parseTable)
}

/** 7.2 の読み。accessReason は 7.1 と同じ（開いた患者の閲覧の記録に使う）。 */
export function getLabReport(reportId: string, accessReason: string | null = null): Promise<ApiResult<LabReportDetail>> {
  const query = accessReason === null ? '' : `?accessReason=${encodeURIComponent(accessReason)}`
  return call('GET', `/api/lab-reports/${encodeURIComponent(reportId)}${query}`, parseDetail)
}

export type ReviewBody = { readonly requestId: string; readonly patientId: string; readonly linkNo: number; readonly resultIds: readonly string[] }

/** 7.5 確認する。patientId は画面が開いている患者、linkNo・resultIds は窓に出した 7.2 の応答から（LS-3）。 */
export function postReview(reportId: string, body: ReviewBody): Promise<ApiResult<{ reviewId: string | null; reviewedAt: string | null }>> {
  return call(
    'POST',
    `/api/lab-reports/${encodeURIComponent(reportId)}/reviews`,
    (v) => ({ reviewId: isRecord(v) ? optStr(v.reviewId) : null, reviewedAt: isRecord(v) ? optStr(v.reviewedAt) : null }),
    body,
  )
}
