// 処方の API（docs/specs/prescriptions.md 7節）を呼ぶ口。API の形の正本は prescriptions.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつもこの画面が開いた受付の encounterId と、その受付の患者 patientId を入れる（サーバーが照らす。prescriptions-ui.md PU-1）。
// 量の計算（1日量・成分量）は画面でしない。サーバーの review（DoseRules の結果）をそのまま出す（prescriptions.md 4.4節）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import type { EncounterStatus } from '../reception/api'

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

export type CopiedFrom = {
  readonly versionId: string
  readonly versionNumber: number
  readonly finalizedAt: string
  readonly finalizedBy: StaffRef
  readonly dispensing: string
  readonly lines: readonly RxLine[] | null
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
}

export type MyRxDraft = {
  readonly prescriptionId: string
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
  readonly finalized: readonly FinalizedRx[]
  readonly myDrafts: readonly MyRxDraft[]
  readonly otherDrafts: readonly { readonly prescriptionId: string; readonly author: StaffRef }[]
}

export type PrescriptionSources = { readonly encounterId: string; readonly patientId: string; readonly items: readonly FinalizedRx[] }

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

function copiedFrom(value: unknown): CopiedFrom | null {
  if (value === null || value === undefined) return null
  const r = rec(value)
  return {
    versionId: str(r.versionId, '写した元'),
    versionNumber: num(r.versionNumber, '版'),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    finalizedBy: staffRef(r.finalizedBy),
    dispensing: str(r.dispensing, '院外・院内'),
    lines: Array.isArray(r.lines) ? r.lines.map(parseRxLine) : null,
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
  }
}

export function parseEncounterPrescriptions(value: unknown): EncounterPrescriptions {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    finalized: list(r.finalized).map(finalized),
    // 訂正の下書き（版2以降。#540）は、訂正の画面（prescriptions-ui.md の U-4）ができるまで、新しい処方の下書きの欄に出さない
    // （理由なしの保存・版1としての破棄の対象にしない）。版の番号がない古い応答は版1として読む。
    myDrafts: list(r.myDrafts).filter((v) => (rec(v).versionNumber ?? 1) === 1).map((v) => {
      const d = rec(v)
      return {
        prescriptionId: str(d.prescriptionId, '処方ID'),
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
  return { encounterId: str(r.encounterId, '受付ID'), patientId: str(r.patientId, '患者ID'), items: list(r.items).map(finalized) }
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

export const fetchPrescriptions = (encounterId: string): Promise<ApiResult<EncounterPrescriptions>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/prescriptions`, parseEncounterPrescriptions)

export const fetchSources = (encounterId: string): Promise<ApiResult<PrescriptionSources>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/prescription-sources`, parseSources)

export const searchDrugs = (q: string): Promise<ApiResult<Drug[]>> =>
  call('GET', `/api/order-masters/drugs?q=${enc(q)}&limit=20`, parseDrugs)

export const fetchUsages = (): Promise<ApiResult<Usage[]>> => call('GET', '/api/order-masters/usages', parseUsages)

export const createPrescription = (encounterId: string, body: { requestId: string; patientId: string; copyFromVersionId?: string }) =>
  call('POST', `/api/encounters/${enc(encounterId)}/prescriptions`, (v) => ({ prescriptionId: str(rec(v).prescriptionId, '処方ID'), revision: num(rec(v).revision, '下書きの版') }), body)

export const savePrescription = (
  prescriptionId: string,
  body: { patientId: string; encounterId: string; expectedRevision: number; dispensing: string; lines: SaveLine[] },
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

export const finalizePrescription = (
  prescriptionId: string,
  body: { requestId: string; patientId: string; encounterId: string; expectedRevision: number; acknowledgedNoteLines: number[] },
) =>
  call('POST', `/api/prescriptions/${enc(prescriptionId)}/finalize`, (v) => {
    const r = rec(v)
    return { versionId: str(r.versionId, '版ID'), finalizedAt: str(r.finalizedAt, '確定日時'), encounterStatus: str(r.encounterStatus, '受付の状態') as EncounterStatus }
  }, body)

// 破棄する下書きは版・試みの番号で指す（prescriptions.md 15.6.4。#540）。この画面が扱うのは新しい処方の下書き（版1・試み1）だけ。
export const discardPrescription = (prescriptionId: string, body: { patientId: string; encounterId: string; expectedRevision: number }) =>
  call('POST', `/api/prescriptions/${enc(prescriptionId)}/discard`, () => null, { ...body, versionNumber: 1, attemptNumber: 1 })
