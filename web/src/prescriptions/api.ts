// 処方の API（docs/specs/prescriptions.md 7節）を呼ぶ口。API の形の正本は prescriptions.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつもこの画面が開いた受付の encounterId と、その受付の患者 patientId を入れる（サーバーが照らす。prescriptions-ui.md PU-1）。
// 量の計算（1日量・成分量）は画面でしない。サーバーの review（DoseRules の結果）をそのまま出す（prescriptions.md 4.4節）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import { parsePatientId, type PatientId } from '../patients/patientId'
import type { EncounterStatus } from '../reception/api'
import { parseVisit, type VisitValues } from '../reception/visit'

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

function staffRef(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: typeof r.displayName === 'string' ? r.displayName : null }
}

export type Timing = 'morning' | 'noon' | 'evening' | 'bedtime'
export const timingLabels: Record<Timing, string> = { morning: '朝', noon: '昼', evening: '夕', bedtime: '寝る前' }
export const timingOrder: readonly Timing[] = ['morning', 'noon', 'evening', 'bedtime']

export type Dose =
  | { readonly mode: 'uniform'; readonly amount: string; readonly unit: string; readonly per: 'once' | 'daily'; readonly substance: 'product' | 'ingredient' }
  | { readonly mode: 'per_timing'; readonly unit: string; readonly substance: 'product' | 'ingredient'; readonly doses: readonly { readonly timing: Timing; readonly amount: string }[] }

export type Availability = 'ok' | 'drug-unavailable' | 'usage-unavailable' | 'release-outdated'

/** 投与総量の単位（マスタの totalUnits の1つ。#911、prescription-slips.md 5.2）。 */
export type TotalUnit = { readonly code: string; readonly label: string; readonly decimals: number }

/** 行の投与総量（製剤の数。prescription-slips.md 3.4・7.6）。 */
export type LineTotal = { readonly amount: string; readonly unit: string; readonly unitLabel: string }

export type RxLine = {
  readonly lineNo: number
  readonly drugReleaseId: string
  readonly drugCode: string
  readonly drugName: string
  readonly drugSource: string | null
  readonly drugVersion: string | null
  readonly dose: Dose | null
  readonly unitLabel: string | null
  readonly usageReleaseId: string | null
  readonly usageCode: string | null
  readonly usageName: string | null
  readonly duration: { readonly kind: 'days' | 'times'; readonly value: string } | null
  readonly note: string
  readonly availability: Availability | null
  /** 投与総量（ないときは null）。 */
  readonly total: LineTotal | null
  /** この行の薬（行の版）が投与総量を要るか（注射・外用）。 */
  readonly totalRequired: boolean
  /** 行の版のこの薬の投与総量の単位（選べるもの）。 */
  readonly totalUnits: readonly TotalUnit[]
}

/** review の1つの量（換算できたもの・入れたもの）か、変換できない理由。 */
export type ReviewQuantity =
  | { readonly kind: 'value'; readonly amount: string; readonly unitLabel: string; readonly per: 'once' | 'daily'; readonly substance: 'product' | 'ingredient'; readonly entered: boolean }
  | { readonly kind: 'timed'; readonly doses: readonly { readonly timing: Timing; readonly amount: string }[]; readonly unitLabel: string; readonly substance: 'product' | 'ingredient'; readonly entered: boolean }
  | { readonly kind: 'none'; readonly reason: string }

export type ReviewLine = {
  readonly lineNo: number
  readonly once: ReviewQuantity
  readonly daily: ReviewQuantity
  readonly ingredient: ReviewQuantity
  readonly noteHasQuantity: boolean
  readonly blocking: readonly string[]
  /** 投与総量（確定前の確認の「投与総量」の列。比べ・計算はしない。prescription-slips.md 17.11）。 */
  readonly total: { readonly amount: string; readonly unitLabel: string } | null
  readonly totalRequired: boolean
  /** 投与総量が要るのにないときの理由（not-entered・reselect-current-drug・master-update-required）。 */
  readonly totalQuantityCause: string | null
}

/** 写した元の版。受診の日（serviceDate など）は、写した先でなく元の処方の受付の値（#1397）。 */
export type CopiedFrom = VisitValues & {
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly dispensing: string
  readonly lines: readonly RxLine[] | null
  /** 写した元の処方が、いま訂正中か（prescriptions-ui.md 14.12）。 */
  readonly correctionInProgress: CorrectionInProgress | null
}

/** 閉じていない訂正の下書き（書き手と版の番号だけ。中身は書き手だけが見られる。prescriptions.md 15.7）。 */
export type CorrectionInProgress = { readonly author: StaffRef; readonly versionNumber: number }

/** 取消の区分（prescriptions.md 15.6.3）。 */
export type CancelCause = 'mixup' | 'other'

/** 取消の記録。区分は知らない値なら null（取り違えとも、その他とも決めつけない）。 */
export type Cancellation = {
  readonly cancelledVersionNumber: number
  readonly cancelledAt: string
  readonly cancelledBy: StaffRef
  readonly cause: CancelCause | null
  readonly reason: string
}

export type FinalizedRx = {
  readonly prescriptionId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly dispensing: string
  readonly copiedFrom: CopiedFrom | null
  readonly lines: readonly RxLine[]
  /** 処方の書き手（訂正・取消できる職員）。応答にない古い形なら null。 */
  readonly author: StaffRef | null
  readonly correctionReason: string | null
  readonly correctionInProgress: CorrectionInProgress | null
}

/** 取消した処方（取消のときの版の中身と、取消の記録。14.8）。 */
export type CancelledRx = {
  readonly prescriptionId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly dispensing: string
  readonly lines: readonly RxLine[]
  readonly cancellation: Cancellation
}

/** 訂正の下書きの元の版（違いと確定の窓の「元」に使う。14.4・14.5）。 */
export type DraftBase = {
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly dispensing: string
  readonly lines: readonly RxLine[]
}

export type MyRxDraft = {
  readonly prescriptionId: string
  /** 版と試みの番号（保存・確定・破棄で、見ている下書きを指す。PU-8）。版1は新しい処方の下書き、版2以上は訂正の下書き。 */
  readonly versionNumber: number
  readonly attemptNumber: number
  readonly base: DraftBase | null
  readonly correctionReason: string | null
  readonly revision: number
  readonly lastDraftedAt: string
  readonly dispensing: string
  readonly complete: boolean
  readonly copiedFrom: CopiedFrom | null
  readonly lines: readonly RxLine[]
  readonly review: readonly ReviewLine[]
}

export type EncounterPrescriptions = {
  readonly encounterId: string
  readonly patientId: string
  /** 読んだ職員の ID（書き手かどうかを氏名で比べないため。14.3）。応答にない形なら null。 */
  readonly viewerStaffId: string | null
  readonly finalized: readonly FinalizedRx[]
  readonly cancelled: readonly CancelledRx[]
  readonly myDrafts: readonly MyRxDraft[]
  readonly otherDrafts: readonly { readonly prescriptionId: string; readonly author: StaffRef }[]
}

/** 写す元の1件：今の確定版と、その処方の受付（どの受診のものか。encounterId が開いている受付と同じなら「この受付」）。 */
export type RxSource = FinalizedRx & VisitValues & { readonly encounterId: string }

export type PrescriptionSources = { readonly encounterId: string; readonly patientId: string; readonly items: readonly RxSource[] }

function timing(value: unknown): Timing {
  if (value === 'morning' || value === 'noon' || value === 'evening' || value === 'bedtime') return value
  throw new UnexpectedResponseError('時点の形が違います')
}

function substance(value: unknown): 'product' | 'ingredient' {
  if (value === 'product' || value === 'ingredient') return value
  throw new UnexpectedResponseError('製剤量か成分量かの形が違います')
}

function dose(value: unknown): Dose | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  if (r.mode === 'uniform') {
    const per = r.per === 'once' || r.per === 'daily' ? r.per : null
    if (per === null) throw new UnexpectedResponseError('量の基準の形が違います')
    return { mode: 'uniform', amount: str(r.amount, '量'), unit: str(r.unit, '単位'), per, substance: substance(r.substance) }
  }
  if (r.mode === 'per_timing') {
    return {
      mode: 'per_timing',
      unit: str(r.unit, '単位'),
      substance: substance(r.substance),
      doses: list(r.doses).map((d) => ({ timing: timing(rec(d).timing), amount: str(rec(d).amount, '量') })),
    }
  }
  throw new UnexpectedResponseError('量の形が違います')
}

function totalUnits(value: unknown): TotalUnit[] {
  if (value === null || value === undefined) return []
  return list(value).map((u) => ({ code: str(rec(u).code, '投与総量の単位'), label: str(rec(u).label, '投与総量の単位'), decimals: num(rec(u).decimals, '桁') }))
}

function lineTotal(value: unknown): LineTotal | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { amount: str(r.amount, '投与総量'), unit: str(r.unit, '投与総量の単位'), unitLabel: str(r.unitLabel, '投与総量の単位') }
}

function availability(value: unknown): Availability | null {
  if (value === 'ok' || value === 'drug-unavailable' || value === 'usage-unavailable' || value === 'release-outdated') return value
  return null
}

export function parseRxLine(value: unknown): RxLine {
  const r = rec(value)
  const duration = r.duration === null || r.duration === undefined ? null : rec(r.duration)
  return {
    lineNo: num(r.lineNo, '行の番号'),
    drugReleaseId: str(r.drugReleaseId, '薬の版'),
    drugCode: str(r.drugCode, '薬の符号'),
    drugName: str(r.drugName, '薬の名前'),
    drugSource: optStr(r.drugSource),
    drugVersion: optStr(r.drugVersion),
    dose: dose(r.dose),
    unitLabel: optStr(r.unitLabel),
    usageReleaseId: optStr(r.usageReleaseId),
    usageCode: optStr(r.usageCode),
    usageName: optStr(r.usageName),
    duration: duration === null ? null : { kind: duration.kind === 'times' ? 'times' : 'days', value: str(duration.value, '日数') },
    note: str(r.note, '補足'),
    availability: availability(r.availability),
    total: lineTotal(r.total),
    totalRequired: r.totalRequired === true,
    totalUnits: totalUnits(r.totalUnits),
  }
}

function quantity(value: unknown): ReviewQuantity {
  const r = rec(value)
  if (typeof r.notConvertible === 'string') return { kind: 'none', reason: r.notConvertible }
  if (Array.isArray(r.timed)) {
    return {
      kind: 'timed',
      doses: r.timed.map((d) => ({ timing: timing(rec(d).timing), amount: str(rec(d).amount, '量') })),
      unitLabel: str(r.unitLabel, '単位'),
      substance: substance(r.substance),
      entered: r.entered === true,
    }
  }
  return { kind: 'value', amount: str(r.amount, '量'), unitLabel: str(r.unitLabel, '単位'), per: r.per === 'daily' ? 'daily' : 'once', substance: substance(r.substance), entered: r.entered === true }
}

export function parseReview(value: unknown): ReviewLine[] {
  return list(value).map((v) => {
    const r = rec(v)
    return {
      lineNo: num(r.lineNo, '行の番号'),
      once: quantity(r.once),
      daily: quantity(r.daily),
      ingredient: quantity(r.ingredient),
      noteHasQuantity: r.noteHasQuantity === true,
      blocking: list(r.blocking).map((b) => str(b, '止める理由')),
      total: r.total === null || r.total === undefined ? null : { amount: str(rec(r.total).amount, '投与総量'), unitLabel: str(rec(r.total).unitLabel, '投与総量の単位') },
      totalRequired: r.totalRequired === true,
      totalQuantityCause: optStr(r.totalQuantityCause),
    }
  })
}

function correctionInProgress(value: unknown): CorrectionInProgress | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return { author: staffRef(r.author), versionNumber: num(r.versionNumber, '版') }
}

function cancellationOf(value: unknown): Cancellation {
  const r = rec(value)
  return {
    cancelledVersionNumber: num(r.cancelledVersionNumber, '取消した版'),
    cancelledAt: str(r.cancelledAt, '取消の日時'),
    cancelledBy: staffRef(r.cancelledBy),
    cause: r.cause === 'mixup' || r.cause === 'other' ? r.cause : null,
    reason: str(r.reason, '取消の理由'),
  }
}

function cancelledRx(value: unknown): CancelledRx {
  const r = rec(value)
  return {
    prescriptionId: str(r.prescriptionId, '処方ID'),
    versionId: str(r.versionId, '版ID'),
    versionNumber: num(r.lastVersionNumber, '版'),
    dispensing: str(r.dispensing, '院外・院内'),
    lines: list(r.lines).map(parseRxLine),
    cancellation: cancellationOf(r.cancellation),
  }
}

function draftBase(value: unknown): DraftBase | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return {
    versionId: str(r.versionId, '元の版'),
    versionNumber: num(r.versionNumber, '元の版'),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    dispensing: str(r.dispensing, '院外・院内'),
    lines: list(r.lines).map(parseRxLine),
  }
}

function copiedFrom(value: unknown): CopiedFrom | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return {
    versionId: str(r.versionId, '写した元'),
    versionNumber: num(r.versionNumber, '版'),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    dispensing: str(r.dispensing, '院外・院内'),
    ...parseVisit(r),
    lines: Array.isArray(r.lines) ? r.lines.map(parseRxLine) : null,
    correctionInProgress: correctionInProgress(r.correctionInProgress),
  }
}

function finalized(value: unknown): FinalizedRx {
  const r = rec(value)
  return {
    prescriptionId: str(r.prescriptionId, '処方ID'),
    versionId: str(r.versionId, '版ID'),
    versionNumber: num(r.versionNumber, '版'),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    dispensing: str(r.dispensing, '院外・院内'),
    copiedFrom: copiedFrom(r.copiedFrom),
    lines: list(r.lines).map(parseRxLine),
    author: r.author === null || r.author === undefined ? null : staffRef(r.author),
    correctionReason: optStr(r.correctionReason),
    correctionInProgress: correctionInProgress(r.correctionInProgress),
  }
}

export function parseEncounterPrescriptions(value: unknown): EncounterPrescriptions {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    viewerStaffId: optStr(r.viewerStaffId),
    finalized: list(r.finalized).map(finalized),
    cancelled: r.cancelled === undefined || r.cancelled === null ? [] : list(r.cancelled).map(cancelledRx),
    // 版・試みの番号がない古い形の応答は、版1・試み1として読む。
    myDrafts: list(r.myDrafts).map((v) => {
      const d = rec(v)
      return {
        prescriptionId: str(d.prescriptionId, '処方ID'),
        versionNumber: typeof d.versionNumber === 'number' ? num(d.versionNumber, '版') : 1,
        attemptNumber: typeof d.attemptNumber === 'number' ? num(d.attemptNumber, '試み') : 1,
        base: draftBase(d.base),
        correctionReason: optStr(d.correctionReason),
        revision: num(d.revision, '下書きの版'),
        lastDraftedAt: str(d.lastDraftedAt, '保存日時'),
        dispensing: str(d.dispensing, '院外・院内'),
        complete: d.complete === true,
        copiedFrom: copiedFrom(d.copiedFrom),
        lines: list(d.lines).map(parseRxLine),
        review: parseReview(d.review),
      }
    }),
    otherDrafts: list(r.otherDrafts).map((v) => ({ prescriptionId: str(rec(v).prescriptionId, '処方ID'), author: staffRef(rec(v).author) })),
  }
}

export function parseSources(value: unknown): PrescriptionSources {
  const r = rec(value)
  return { encounterId: str(r.encounterId, '受付ID'), patientId: str(r.patientId, '患者ID'), items: list(r.items).map((v) => ({ ...finalized(v), ...parseVisit(rec(v)), encounterId: str(rec(v).encounterId, '受付ID') })) }
}

export type DrugUnit = { readonly code: string; readonly label: string; readonly substance: 'product' | 'ingredient'; readonly decimals: number }
export type Drug = {
  readonly releaseId: string
  readonly source: string
  readonly version: string
  readonly code: string
  readonly name: string
  readonly productUnit: string
  readonly strength: { readonly amount: string; readonly unit: string } | null
  readonly route: string
  readonly units: readonly DrugUnit[]
  /** 投与総量が要る薬か（注射・外用）と、その単位（#911）。 */
  readonly totalRequired: boolean
  readonly totalUnits: readonly TotalUnit[]
}
export type Usage = {
  readonly releaseId: string
  readonly source: string
  readonly version: string
  readonly code: string
  readonly name: string
  readonly timings: readonly Timing[]
  readonly timesPerDay: number | null
  readonly durationKind: 'days' | 'times'
}

function parseDrugs(value: unknown): Drug[] {
  return list(rec(value).items).map((v) => {
    const r = rec(v)
    const strength = r.strength === null || r.strength === undefined ? null : rec(r.strength)
    return {
      releaseId: str(r.releaseId, '版'),
      source: str(r.source, '出典'),
      version: str(r.version, '版'),
      code: str(r.code, '符号'),
      name: str(r.name, '名前'),
      productUnit: str(r.productUnit, '製剤の単位'),
      strength: strength === null ? null : { amount: str(strength.amount, '含量'), unit: str(strength.unit, '含量の単位') },
      route: str(r.route, '経路'),
      units: list(r.units).map((u) => ({ code: str(rec(u).code, '単位'), label: str(rec(u).label, '単位'), substance: substance(rec(u).substance), decimals: num(rec(u).decimals, '桁') })),
      totalRequired: r.totalRequired === true,
      totalUnits: totalUnits(r.totalUnits),
    }
  })
}

function parseUsages(value: unknown): Usage[] {
  return list(rec(value).items).map((v) => {
    const r = rec(v)
    return {
      releaseId: str(r.releaseId, '版'),
      source: str(r.source, '出典'),
      version: str(r.version, '版'),
      code: str(r.code, '符号'),
      name: str(r.name, '名前'),
      timings: list(r.timings).map(timing),
      timesPerDay: typeof r.timesPerDay === 'number' ? r.timesPerDay : null,
      durationKind: r.durationKind === 'times' ? 'times' : 'days',
    }
  })
}

export type SaveLine = {
  lineNo: number
  drugReleaseId: string
  drugCode: string
  dose?: Dose
  usageReleaseId?: string
  usageCode?: string
  duration?: { kind: 'days' | 'times'; value: string }
  note: string
  /** 投与総量（注射・外用の行だけ。入れていなければ送らない）。 */
  total?: { amount: string; unit: string }
}

export type SaveResult = {
  readonly revision: number
  readonly lastDraftedAt: string
  readonly normalized: readonly { readonly lineNo: number; readonly amount: string | null; readonly duration: string | null; readonly total: string | null }[]
  readonly review: readonly ReviewLine[]
  readonly availability: readonly { readonly lineNo: number; readonly availability: Availability | null }[]
}

export type LineError = { readonly lineNo: number | null; readonly field: string; readonly code: string; readonly allowedDecimals: number | null }

export function lineErrors(body: Record<string, unknown>): LineError[] {
  if (!Array.isArray(body.errors)) return []
  return body.errors.filter(isRecord).map((e) => ({
    lineNo: typeof e.lineNo === 'number' ? e.lineNo : null,
    field: typeof e.field === 'string' ? e.field : '',
    code: typeof e.code === 'string' ? e.code : '',
    allowedDecimals: typeof e.allowedDecimals === 'number' ? e.allowedDecimals : null,
  }))
}

const enc = encodeURIComponent

/** 患者を開いたときに選んだ理由（なければ付けない。空の理由や決め打ちの理由を送らない。14.15）。 */
const withReason = (url: string, accessReason: string | null | undefined): string => (accessReason === null || accessReason === undefined || accessReason === '' ? url : `${url}?accessReason=${enc(accessReason)}`)

export const fetchPrescriptions = (encounterId: string, accessReason?: string | null): Promise<ApiResult<EncounterPrescriptions>> =>
  call('GET', withReason(`/api/encounters/${enc(encounterId)}/prescriptions`, accessReason), parseEncounterPrescriptions)

export const fetchSources = (encounterId: string, accessReason?: string | null): Promise<ApiResult<PrescriptionSources>> =>
  call('GET', withReason(`/api/encounters/${enc(encounterId)}/prescription-sources`, accessReason), parseSources)

/** 処方の版の1つ（14.8 の版の一覧）。 */
export type RxVersion = DraftBase & { readonly correctionReason: string | null }
export type RxVersions = { readonly prescriptionId: string; readonly patientId: string; readonly encounterId: string; readonly versions: readonly RxVersion[]; readonly cancellation: Cancellation | null }

function parseVersions(value: unknown): RxVersions {
  const r = rec(value)
  return {
    prescriptionId: str(r.prescriptionId, '処方ID'),
    patientId: str(r.patientId, '患者ID'),
    encounterId: str(r.encounterId, '受付ID'),
    versions: list(r.versions).map((v) => {
      const base = draftBase(v)
      if (base === null) throw new UnexpectedResponseError('版の形が違います')
      return { ...base, correctionReason: optStr(rec(v).correctionReason) }
    }),
    cancellation: r.cancellation === null || r.cancellation === undefined ? null : cancellationOf(r.cancellation),
  }
}

export const fetchVersions = (prescriptionId: string, accessReason?: string | null): Promise<ApiResult<RxVersions>> =>
  call('GET', withReason(`/api/prescriptions/${enc(prescriptionId)}/versions`, accessReason), parseVersions)

/** 書き手（自分）の閉じていない訂正の下書きの1件（14.9。処方の中身は持たない）。 */
export type OpenCorrection = {
  readonly prescriptionId: string
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  /** サーバーが数えた年齢（画面では数えない）。応答になければ undefined で、生年月日だけを出す。 */
  readonly age?: number
  readonly hasSameKana: boolean
  readonly encounterId: string
  readonly serviceDate: string
  readonly versionNumber: number
  readonly attemptNumber: number
  readonly createdAt: string
}

export const fetchOpenCorrections = (): Promise<ApiResult<OpenCorrection[]>> =>
  call('GET', '/api/prescriptions/open-corrections', (value) =>
    list(rec(value).items).map((v) => {
      const r = rec(v)
      const patientId = parsePatientId(r.patientId)
      if (patientId === null) throw new UnexpectedResponseError('患者IDの形が違います')
      return {
        prescriptionId: str(r.prescriptionId, '処方ID'),
        patientId,
        patientNumber: str(r.patientNumber, '患者番号'),
        name: str(r.name, '氏名'),
        nameKana: str(r.nameKana, '氏名カナ'),
        birthDate: str(r.birthDate, '生年月日'),
        ...(typeof r.age === 'number' ? { age: r.age } : {}),
        hasSameKana: r.hasSameKana === true,
        encounterId: str(r.encounterId, '受付ID'),
        serviceDate: str(r.serviceDate, '診療日'),
        versionNumber: num(r.versionNumber, '版'),
        attemptNumber: num(r.attemptNumber, '試み'),
        createdAt: str(r.createdAt, '書き始めた日時'),
      }
    }),
  )

export const searchDrugs = (q: string): Promise<ApiResult<Drug[]>> =>
  call('GET', `/api/order-masters/drugs?q=${enc(q)}&limit=20`, parseDrugs)

export const fetchUsages = (): Promise<ApiResult<Usage[]>> => call('GET', '/api/order-masters/usages', parseUsages)

export const createPrescription = (encounterId: string, body: { requestId: string; patientId: string; copyFromVersionId?: string }) =>
  call('POST', `/api/encounters/${enc(encounterId)}/prescriptions`, (v) => ({ prescriptionId: str(rec(v).prescriptionId, '処方ID'), revision: num(rec(v).revision, '下書きの版') }), body)

export const savePrescription = (
  prescriptionId: string,
  /** correctionReason は訂正の下書き（版2以上）だけに入れる。 */
  body: { patientId: string; encounterId: string; versionNumber: number; attemptNumber: number; expectedRevision: number; dispensing: string; lines: SaveLine[]; correctionReason?: string },
): Promise<ApiResult<SaveResult>> =>
  call('PUT', `/api/prescriptions/${enc(prescriptionId)}/draft`, (v) => {
    const r = rec(v)
    return {
      revision: num(r.revision, '下書きの版'),
      lastDraftedAt: str(r.lastDraftedAt, '保存日時'),
      normalized: list(r.normalized).map((n) => ({ lineNo: num(rec(n).lineNo, '行の番号'), amount: optStr(rec(n).amount), duration: optStr(rec(n).duration), total: optStr(rec(n).total) })),
      review: parseReview(r.review),
      availability: list(r.availability).map((a) => ({ lineNo: num(rec(a).lineNo, '行の番号'), availability: availability(rec(a).availability) })),
    }
  }, body)

export type FinalizeBody = { requestId: string; patientId: string; encounterId: string; versionNumber: number; attemptNumber: number; expectedRevision: number; acknowledgedNoteLines: number[] }

export const finalizePrescription = (prescriptionId: string, body: FinalizeBody) =>
  call('POST', `/api/prescriptions/${enc(prescriptionId)}/finalize`, (v) => {
    const r = rec(v)
    return {
      versionId: str(r.versionId, '版ID'),
      finalizedAt: str(r.finalizedAt, '確定日時'),
      encounterStatus: str(r.encounterStatus, '受付の状態') as EncounterStatus,
      /** 前の版で刷った紙が古くなったか（prescription-slips.md 17.5）。 */
      printedSlipAffected: r.printedSlipAffected === true,
    }
  }, body)

// 破棄する下書きは版・試みの番号で指す（prescriptions.md 15.6.4。#540）。
export const discardPrescription = (prescriptionId: string, body: { patientId: string; encounterId: string; versionNumber: number; attemptNumber: number; expectedRevision: number }) =>
  call('POST', `/api/prescriptions/${enc(prescriptionId)}/discard`, () => null, body)

export type StartCorrectionBody = { requestId: string; patientId: string; encounterId: string; baseVersionId: string }

/** 訂正を始める（prescriptions.md 15.6.1）。baseVersionId は、押したカードに出ている版（PU-8）。 */
export const startRxCorrection = (prescriptionId: string, body: StartCorrectionBody) =>
  call('POST', `/api/prescriptions/${enc(prescriptionId)}/corrections`, (v) => ({ prescriptionId: str(rec(v).prescriptionId, '処方ID'), versionNumber: num(rec(v).versionNumber, '版') }), body)

export type CancelRxBody = { requestId: string; patientId: string; encounterId: string; versionId: string; cause: CancelCause; reason: string }

/** 処方を取消にする（prescriptions.md 15.6.3）。versionId は、窓に出ている版（PU-8・PU-9）。 */
export const cancelPrescription = (prescriptionId: string, body: CancelRxBody) =>
  call('POST', `/api/prescriptions/${enc(prescriptionId)}/cancel`, (v) => {
    const r = rec(v)
    return {
      cancelledAt: str(r.cancelledAt, '取消の日時'),
      encounterStatus: str(r.encounterStatus, '受付の状態') as EncounterStatus,
      encounterPrescriptionsAllCancelled: r.encounterPrescriptionsAllCancelled === true,
      printedSlipAffected: r.printedSlipAffected === true,
    }
  }, body)
