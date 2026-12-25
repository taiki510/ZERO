// 検査結果の取り込みと照合の API（docs/specs/lab-results-import.md 7節）を呼ぶ口。API の形の正本は設計メモ 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 7.4・7.7 の応答の reportId・patientId は、ここでは照らさない（照らす相手は画面が開いている報告・選んだ患者。13.2 の2。画面の側で照らす）。
import { requestToken, UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { parseLabValue, type LabValue, type ReviewState } from '../labResults/api'
import { parsePreviousUnlink, parseRemainingReport, parseSameSpecimenUnlink, sortRemaining, type PreviousUnlink, type RemainingReport, type SameSpecimenUnlink } from '../labResults/sameSpecimen'
import { call, ForbiddenError, NetworkError, parseStaff, problemPrefix, type AccessReason, type ApiResult, type StaffRef } from '../patients/api'
import { isSex, type Sex } from '../patients/format'
import { parsePatientId, type PatientId } from '../patients/patientId'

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

function bool(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function optStaff(value: unknown): StaffRef | null {
  return isRecord(value) ? parseStaff(value) : null
}

function patientId(value: unknown): PatientId {
  const id = parsePatientId(value)
  if (id === null) throw new UnexpectedResponseError('患者の識別子の形が違います')
  return id
}

function sex(value: unknown): Sex {
  if (!isSex(value)) throw new UnexpectedResponseError('性別の形が違います')
  return value
}

/** サーバーが「・」でつないだ項目・検査の名前（7.3・7.4）。 */
function joined(value: unknown): string[] {
  return typeof value === 'string' ? value.split('・').filter((n) => n !== '') : []
}

function strings(value: unknown): string[] {
  return list(value).map((v) => str(v, '名前'))
}

// ---- ファイルに書かれたこと（7.3・7.4・7.7 の subject） ----

/** ファイルに書かれた文字のまま（ZERO の患者の情報ではない）。性別はファイルの符号（M・F・U）。 */
export type Subject = {
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly sex: string
  readonly patientNumber: string | null
  readonly orderRef: string | null
}

function subject(value: unknown): Subject {
  const r = rec(value)
  return {
    name: optStr(r.name) ?? '',
    nameKana: optStr(r.nameKana) ?? '',
    birthDate: optStr(r.birthDate) ?? '',
    sex: optStr(r.sex) ?? '',
    patientNumber: optStr(r.patientNumber),
    orderRef: optStr(r.orderRef),
  }
}

// ---- 件数・一覧（7.3・7.9） ----

export type UnmatchedCount = { readonly totalCount: number; readonly urgentCount: number }

function unmatchedCount(value: unknown): UnmatchedCount {
  const r = rec(value)
  return { totalCount: num(r.totalCount, '件数'), urgentCount: num(r.urgentCount, '緊急の件数') }
}

/** 件数だけの口。一覧を見た監査を残さず、無操作の時刻を進めない（13.13 の A1）。自動の読み直しはこの口だけを使う。 */
export function getUnmatchedCount(): Promise<ApiResult<UnmatchedCount>> {
  return call('GET', '/api/lab-reports/unmatched/count', unmatchedCount)
}

export type UnmatchedRow = {
  readonly reportId: string
  readonly sourceName: string
  readonly accessionNo: string
  readonly subject: Subject
  readonly collectedOn: string
  readonly reportedOn: string
  readonly itemNames: readonly string[]
  readonly hasUrgentFlag: boolean
  readonly hasAbnormalFlag: boolean
  readonly reason: string
  readonly unlinkedAt: string | null
  readonly importedAt: string
  readonly blocked: boolean
}

export type UnmatchedList = UnmatchedCount & { readonly items: readonly UnmatchedRow[] }

/** 一覧で一度に読む上限（7.3 の limit の上限）。 */
export const unmatchedLimit = 500

export function getUnmatched(): Promise<ApiResult<UnmatchedList>> {
  return call('GET', `/api/lab-reports/unmatched?limit=${unmatchedLimit}`, (v) => ({
    ...unmatchedCount(v),
    items: list(rec(v).items).map((x): UnmatchedRow => {
      const r = rec(x)
      return {
        reportId: str(r.reportId, '報告'),
        sourceName: str(r.sourceName, '検査会社'),
        accessionNo: str(r.accessionNo, '受付番号'),
        subject: subject(r.subject),
        collectedOn: str(r.collectedOn, '採取日'),
        reportedOn: str(r.reportedOn, '届いた日'),
        itemNames: joined(r.itemNames),
        hasUrgentFlag: bool(r.hasUrgentFlag, '緊急の印'),
        hasAbnormalFlag: bool(r.hasAbnormalFlag, '検査会社の印'),
        reason: str(r.reason, '理由'),
        unlinkedAt: optStr(r.unlinkedAt),
        importedAt: str(r.importedAt, '取り込んだ日時'),
        blocked: isRecord(r.blockedCorrection),
      }
    }),
  }))
}

export type FoundReport = { readonly reportId: string; readonly sourceName: string; readonly collectedOn: string }

/** 受付番号から報告を引く（7.10）。受付番号は本文で送り、URL に入れない。 */
export function searchReports(accessionNo: string): Promise<ApiResult<FoundReport[]>> {
  return call(
    'POST',
    '/api/lab-reports/search',
    (v) =>
      list(rec(v).items).map((x) => {
        const r = rec(x)
        return { reportId: str(r.reportId, '報告'), sourceName: str(r.sourceName, '検査会社'), collectedOn: str(r.collectedOn, '採取日') }
      }),
    { accessionNo },
  )
}

// ---- 報告の詳細（7.7） ----

export type LinkedPatient = {
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly age: number
  readonly sex: Sex
}

export type LinkedOrder = { readonly serviceDate: string; readonly author: StaffRef | null; readonly testNames: readonly string[] }

export type LinkReview = { readonly reviewedBy: StaffRef | null; readonly reviewedAt: string }

export type Unlinked = { readonly reason: string; readonly unlinkedBy: StaffRef | null; readonly unlinkedAt: string; readonly byMe: boolean }

export type ReportLink = {
  readonly linkNo: number
  readonly patient: LinkedPatient
  readonly order: LinkedOrder | null
  readonly method: string
  readonly differingFields: readonly string[]
  readonly reason: string | null
  readonly reviewer: StaffRef | null
  readonly linkedBy: StaffRef | null
  readonly linkedAt: string
  readonly byMe: boolean
  readonly unlink: Unlinked | null
  readonly reviews: readonly LinkReview[]
  /** 取り消した（取り消す）と、同じ患者に残る、同じ検体かもしれない別の報告（6.4.1）。並びがない応答は使わない（残りがないように見せない）。 */
  readonly sameSpecimenLinks: readonly RemainingLink[]
  /** 生きている結び付けだけ：その前にあった取消（6.4.1）。取り消した結び付けでは空。 */
  readonly previousUnlinks: readonly PreviousUnlink[]
}

export type RemainingLink = RemainingReport & { readonly linkedBy: StaffRef | null; readonly byMe: boolean }

function remainingLink(value: unknown): RemainingLink {
  const r = rec(value)
  return { ...parseRemainingReport(value), linkedBy: optStaff(r.linkedBy), byMe: r.byMe === true }
}

export type ReportDetail = {
  readonly reportId: string
  readonly accessionNo: string
  readonly sourceName: string
  readonly subject: Subject
  readonly collectedOn: string
  readonly reportedOn: string
  /** 生きている結び付けの確認の状態（結び付いていなければ null）。知らない値は「未確認」の側に倒す。 */
  readonly reviewState: ReviewState | null
  readonly blockedReasons: readonly string[]
  readonly itemNames: readonly string[]
  /** 値の並べ。null は、この職員に値を返さない応答（valuesWithheld。13.13 の A5）。 */
  readonly values: readonly LabValue[] | null
  readonly links: readonly ReportLink[]
}

function linkedPatient(value: unknown): LinkedPatient {
  const r = rec(value)
  return {
    patientId: patientId(r.patientId),
    patientNumber: str(r.patientNumber, '患者ID'),
    name: str(r.name, '氏名'),
    nameKana: str(r.nameKana, 'カナ'),
    birthDate: str(r.birthDate, '生年月日'),
    age: num(r.age, '年齢'),
    sex: sex(r.sex),
  }
}

function reportLink(value: unknown): ReportLink {
  const r = rec(value)
  const patient = linkedPatient(r.patient)
  // 結び付けの患者の ID と、並べて出す患者の情報の ID が食い違う応答は使わない（別の患者の氏名を出さない）。
  if (patient.patientId !== r.patientId) throw new UnexpectedResponseError('結び付けの患者が食い違います')
  const order = isRecord(r.order) ? r.order : null
  const undo = isRecord(r.unlink) ? r.unlink : null
  return {
    linkNo: num(r.linkNo, '結び付けの番号'),
    patient,
    order: order === null ? null : { serviceDate: str(order.serviceDate, '指示の日'), author: optStaff(order.author), testNames: strings(order.testNames) },
    method: str(r.method, '方法'),
    differingFields: strings(r.differingFields),
    reason: optStr(r.reason),
    reviewer: optStaff(r.reviewer),
    linkedBy: optStaff(r.linkedBy),
    linkedAt: str(r.linkedAt, '結び付けた日時'),
    byMe: r.byMe === true,
    unlink: undo === null ? null : { reason: str(undo.reason, '取消の理由'), unlinkedBy: optStaff(undo.unlinkedBy), unlinkedAt: str(undo.unlinkedAt, '取り消した日時'), byMe: undo.byMe === true },
    reviews: list(r.reviews).map((x) => {
      const v = rec(x)
      return { reviewedBy: optStaff(v.reviewedBy), reviewedAt: str(v.reviewedAt, '確認の日時') }
    }),
    sameSpecimenLinks: list(r.sameSpecimenLinks).map(remainingLink),
    previousUnlinks: undo === null ? list(r.previousUnlinks).map(parsePreviousUnlink) : [],
  }
}

function reviewState(value: unknown): ReviewState | null {
  if (value === null || value === undefined) return null
  return value === 'reviewed' || value === 'pending-corrected' ? value : 'pending'
}

export function parseReport(v: unknown): ReportDetail {
  const r = rec(v)
  // 値を出すかは、職種から推し量らず、応答の valuesWithheld で決める（13.8）。
  const values = bool(r.valuesWithheld, '値を返さない印') ? null : list(r.items).map((x) => parseLabValue(x))
  return {
    reportId: str(r.reportId, '報告'),
    accessionNo: str(r.accessionNo, '受付番号'),
    sourceName: str(rec(r.source).name, '検査会社'),
    subject: subject(r.subject),
    collectedOn: str(r.collectedOn, '採取日'),
    reportedOn: str(r.reportedOn, '届いた日'),
    reviewState: reviewState(r.reviewState),
    blockedReasons: list(r.blockedCorrections).map((b) => str(rec(b).reason, '理由')),
    itemNames: values === null ? strings(r.itemNames) : values.map((x) => x.itemName),
    values,
    links: list(r.links).map(reportLink),
  }
}

/** 生きている結び付け（取り消していないもの。1つだけ）。 */
export function liveLink(detail: ReportDetail): ReportLink | null {
  return detail.links.find((l) => l.unlink === null) ?? null
}

/** 取り消した後も前の患者に残っている、同じ検体かもしれない別の報告（6.4.1・13.9）。患者ごとに分け、同じ患者と報告の組は1つにする。 */
export type RemainingAtPatient = { readonly patient: LinkedPatient; readonly reports: readonly RemainingLink[] }

export function remainingAfterUnlinks(detail: ReportDetail): RemainingAtPatient[] {
  const groups = new Map<PatientId, { patient: LinkedPatient; reports: Map<string, RemainingLink> }>()
  for (const l of unlinked(detail.links)) {
    for (const x of l.sameSpecimenLinks) {
      const group = groups.get(l.patient.patientId) ?? { patient: l.patient, reports: new Map<string, RemainingLink>() }
      groups.set(l.patient.patientId, group)
      const seen = group.reports.get(x.reportId)
      group.reports.set(x.reportId, seen === undefined ? x : { ...seen, sameCollectedOn: seen.sameCollectedOn || x.sameCollectedOn, sameOrder: seen.sameOrder || x.sameOrder })
    }
  }
  return [...groups.values()].map((g) => ({ patient: g.patient, reports: sortRemaining([...g.reports.values()]) }))
}

/** 取り消した結び付け（番号の新しい順）。patientId を渡すと、その患者のものだけ。 */
export function unlinked(links: readonly ReportLink[], patientId?: PatientId): ReportLink[] {
  return links.filter((l) => l.unlink !== null && (patientId === undefined || l.patient.patientId === patientId)).sort((a, b) => b.linkNo - a.linkNo)
}

const reasonQuery = (accessReason: AccessReason | null) => (accessReason === null ? '' : `accessReason=${encodeURIComponent(accessReason)}`)

export function getReport(reportId: string, accessReason: AccessReason | null): Promise<ApiResult<ReportDetail>> {
  const query = reasonQuery(accessReason)
  return call('GET', `/api/lab-reports/${encodeURIComponent(reportId)}${query === '' ? '' : `?${query}`}`, parseReport)
}

// ---- 並べ（7.4）・結び付け（7.5）・取消（7.6） ----

export type PreviewOrder = {
  readonly labOrderId: string
  readonly serviceDate: string
  readonly author: StaffRef | null
  readonly testNames: readonly string[]
  readonly matchesFileOrderRef: boolean
  readonly orderRefDiffers: boolean
  readonly collectedBeforeOrder: boolean
  readonly identityDiffers: boolean
}

/** 結果の側と選んだ患者を並べたもの。違いの印はサーバーの判定のまま（画面で比べ直さない。13.2 の5）。 */
export type LinkPreview = {
  readonly patientId: PatientId
  readonly demographicsVersionId: string
  readonly reportId: string
  readonly patient: {
    readonly patientNumber: string
    readonly name: string
    readonly nameKana: string
    readonly birthDate: string
    readonly sex: Sex
    readonly age: number
    readonly hasSameKana: boolean
    readonly hasActiveIdentityLink: boolean
  }
  readonly subject: Subject
  readonly differences: { readonly patientNumber: boolean; readonly birthDate: boolean; readonly sex: boolean; readonly kana: boolean }
  readonly fileOrderRef: string | null
  readonly orderRefDiffersWithoutOrder: boolean
  readonly orders: readonly PreviewOrder[]
  /** 取消の新しい順。並びがない応答は使わない（取消を知らせずに結び付けさせない）。 */
  readonly sameSpecimenUnlinks: readonly SameSpecimenUnlink[]
}

export function getLinkPreview(reportId: string, patient: PatientId, accessReason: AccessReason | null): Promise<ApiResult<LinkPreview>> {
  const extra = reasonQuery(accessReason)
  const url = `/api/lab-reports/${encodeURIComponent(reportId)}/link-preview?patientId=${encodeURIComponent(patient)}${extra === '' ? '' : `&${extra}`}`
  return call('GET', url, (v): LinkPreview => {
    const r = rec(v)
    const p = rec(r.patient)
    const d = rec(r.differences)
    return {
      patientId: patientId(r.patientId),
      demographicsVersionId: str(r.demographicsVersionId, '患者の版'),
      reportId: str(r.reportId, '報告'),
      patient: {
        patientNumber: str(p.patientNumber, '患者ID'),
        name: str(p.name, '氏名'),
        nameKana: str(p.nameKana, 'カナ'),
        birthDate: str(p.birthDate, '生年月日'),
        sex: sex(p.sex),
        age: num(p.age, '年齢'),
        hasSameKana: bool(p.hasSameKana, '同じ読みの印'),
        hasActiveIdentityLink: bool(p.hasActiveIdentityLink, '同一人物の疑いの印'),
      },
      subject: subject(r.subject),
      differences: { patientNumber: bool(d.patientNumber, '違いの印'), birthDate: bool(d.birthDate, '違いの印'), sex: bool(d.sex, '違いの印'), kana: bool(d.kana, '違いの印') },
      fileOrderRef: optStr(r.fileOrderRef),
      orderRefDiffersWithoutOrder: bool(r.orderRefDiffersWithoutOrder, '違いの印'),
      orders: list(r.orders).map((x): PreviewOrder => {
        const o = rec(x)
        return {
          labOrderId: str(o.labOrderId, '検査の指示'),
          serviceDate: str(o.serviceDate, '指示の日'),
          author: optStaff(o.author),
          testNames: joined(o.testNames),
          matchesFileOrderRef: bool(o.matchesFileOrderRef, '違いの印'),
          orderRefDiffers: bool(o.orderRefDiffers, '違いの印'),
          collectedBeforeOrder: bool(o.collectedBeforeOrder, '違いの印'),
          identityDiffers: bool(o.identityDiffers, '違いの印'),
        }
      }),
      sameSpecimenUnlinks: list(r.sameSpecimenUnlinks).map(parseSameSpecimenUnlink),
    }
  })
}

/** 確認する医師の候補（受付の選び肢と同じ口。医師だけを使う）。 */
export function getPhysicians(): Promise<ApiResult<StaffRef[]>> {
  return call('GET', '/api/reception/options', (v) => list(rec(v).physicians).map(parseStaff))
}

export type LinkBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly expectedDemographicsVersionId: string
  readonly labOrderId: string | null
  readonly reviewerStaffId: string | null
  readonly expectedLinkNo: number
  readonly reason: string | null
  /** 窓に出した、別の報告の取消（sameSpecimenUnlinks）の linkId。サーバーが今の取消と照らす（6.3 の6）。 */
  readonly sameSpecimenUnlinkIds: readonly string[]
}

export function postLink(reportId: string, body: LinkBody): Promise<ApiResult<{ linkNo: number }>> {
  return call('POST', `/api/lab-reports/${encodeURIComponent(reportId)}/links`, (v) => ({ linkNo: num(rec(v).linkNo, '結び付けの番号') }), body)
}

export function postUnlink(reportId: string, linkNo: number, body: { readonly requestId: string; readonly patientId: PatientId; readonly reason: string }): Promise<ApiResult<null>> {
  return call('POST', `/api/lab-reports/${encodeURIComponent(reportId)}/links/${linkNo}/unlink`, () => null, body)
}

// ---- 取り込み（7.1・7.2） ----

export type ImportCounts = {
  readonly reportCount: number
  readonly linkedCount: number
  readonly unmatchedCount: number
  readonly duplicateReportCount: number
  readonly correctedReportCount: number
}

function importCounts(r: Record<string, unknown>): ImportCounts {
  return {
    reportCount: num(r.reportCount, '報告の件数'),
    linkedCount: num(r.linkedCount, '結び付いた件数'),
    unmatchedCount: num(r.unmatchedCount, '照合できなかった件数'),
    duplicateReportCount: num(r.duplicateReportCount, '取り込み済みの件数'),
    correctedReportCount: num(r.correctedReportCount, '訂正の件数'),
  }
}

export type Imported = ImportCounts & { readonly importId: string; readonly alreadyImported: boolean; readonly importedBy: StaffRef | null; readonly importedAt: string }

/** 拒否の応答・拒否の行の、符号・行・欄・受付番号（7.1・7.2）。値は返らない。 */
export type Rejection = { readonly code: string; readonly line: number | null; readonly field: string | null; readonly accessionNo: string | null }

function rejection(r: Record<string, unknown>, code: string): Rejection {
  return { code, line: typeof r.line === 'number' ? r.line : null, field: optStr(r.field), accessionNo: optStr(r.accessionNo) }
}

export type ImportOutcome =
  | { readonly kind: 'imported'; readonly value: Imported }
  | { readonly kind: 'rejected'; readonly rejection: Rejection }
  /** 409 request-id-reused・要求の識別子の誤り：ファイルを選び直す。 */
  | { readonly kind: 'reselect' }
  /** 5xx・読めない応答：入ったかどうか分からない。 */
  | { readonly kind: 'unknown' }

/**
 * ファイルを取り込む（7.2）。multipart の部分は file と requestId の2つだけ（ほかを足すと拒まれる）。
 * 画面を移っても要求は取り消さない（取り込みはサーバーで終わり、結果は「これまでの取り込み」に残る。13.3）ので、signal を渡さない。
 * 応答が届かなければ NetworkError、401・403 は投げる（ほかの口と同じ）。
 */
export async function postImport(file: File, requestId: string): Promise<ImportOutcome> {
  const form = new FormData()
  form.append('requestId', requestId)
  form.append('file', file, file.name)
  let response: Response
  try {
    // Content-Type は付けない（ブラウザが区切りつきで付ける）。
    response = await fetch('/api/lab-result-imports', { method: 'POST', credentials: 'same-origin', headers: { 'X-XSRF-TOKEN': requestToken() }, body: form })
  } catch {
    throw new NetworkError()
  }
  if (response.status === 401) throw new UnauthorizedError()
  if (response.status === 403) throw new ForbiddenError(false)
  const json: unknown = await response.json().catch(() => null)
  const r = isRecord(json) ? json : {}
  if (response.ok) {
    try {
      return {
        kind: 'imported',
        value: { ...importCounts(r), importId: str(r.importId, '取り込み'), alreadyImported: bool(r.alreadyImported, '取り込み済みの印'), importedBy: optStaff(r.importedBy), importedAt: str(r.importedAt, '取り込んだ日時') },
      }
    } catch {
      return { kind: 'unknown' }
    }
  }
  if (response.status === 409) return { kind: 'reselect' }
  // 拒否だと分かるのは、符号のある 400・413 だけ。途中の機器が返した 413 などは符号がないので、413 は大きさの拒否として扱う（本文を読む前に断られている）。
  if (response.status === 400 || response.status === 413) {
    const type = typeof r.type === 'string' && r.type.startsWith(problemPrefix) ? r.type.slice(problemPrefix.length) : ''
    const code = optStr(r.code) ?? type
    if (code !== '') return { kind: 'rejected', rejection: rejection(r, code) }
    return response.status === 413 ? { kind: 'rejected', rejection: rejection({}, 'file-too-large') } : { kind: 'reselect' }
  }
  return { kind: 'unknown' }
}

export type ImportHistoryRow =
  | (ImportCounts & { readonly kind: 'imported'; readonly id: string; readonly at: string; readonly by: StaffRef | null; readonly sourceName: string; readonly fileName: string })
  | (Rejection & { readonly kind: 'rejected'; readonly id: string; readonly at: string; readonly by: StaffRef | null })

/** これまでの取り込み（7.1。取り込めなかった行を含む、新しい順の20件）。 */
export function getImports(): Promise<ApiResult<ImportHistoryRow[]>> {
  return call('GET', '/api/lab-result-imports?limit=20', (v) =>
    list(rec(v).items).map((x): ImportHistoryRow => {
      const r = rec(x)
      if (typeof r.rejectionId === 'string') return { kind: 'rejected', id: r.rejectionId, at: str(r.rejectedAt, '日時'), by: optStaff(r.rejectedBy), ...rejection(r, str(r.code, '理由')) }
      return {
        kind: 'imported',
        id: str(r.importId, '取り込み'),
        at: str(r.importedAt, '日時'),
        by: optStaff(r.importedBy),
        sourceName: str(r.sourceName, '検査会社'),
        fileName: str(r.fileName, 'ファイルの名前'),
        ...importCounts(r),
      }
    }),
  )
}

// ---- 検査会社（7.8） ----

export type LabSource = { readonly sourceId: string; readonly code: string; readonly name: string; readonly format: string; readonly active: boolean; readonly updatedAt: string }

/** 形式はいまは1つ（4節の架空の形式）。 */
export const sourceFormat = 'zero-fictional-v1'

export function getSources(): Promise<ApiResult<LabSource[]>> {
  return call('GET', '/api/admin/lab-result-sources', (v) =>
    list(rec(v).items).map((x) => {
      const r = rec(x)
      return { sourceId: str(r.sourceId, '検査会社'), code: str(r.code, '符号'), name: str(r.name, '名前'), format: str(r.format, '形式'), active: bool(r.active, '使うかどうか'), updatedAt: str(r.updatedAt, '変えた日時') }
    }),
  )
}

export function createSource(code: string, name: string): Promise<ApiResult<null>> {
  return call('POST', '/api/admin/lab-result-sources', () => null, { code, name, format: sourceFormat, active: true })
}

export function updateSource(sourceId: string, name: string, active: boolean): Promise<ApiResult<null>> {
  return call('PUT', `/api/admin/lab-result-sources/${encodeURIComponent(sourceId)}`, () => null, { name, active })
}
