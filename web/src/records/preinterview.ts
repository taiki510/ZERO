// 予診（測定値と聞き取り）の API（docs/specs/preinterview.md 7節）を呼ぶ口と、応答の形。API の形の正本は preinterview.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつも開いた受付の患者 patientId を入れる（サーバーが照らす。REQ-204 の4）。
// 測定値に目標値との比較の印・計算値（BMI など）を付けない（REQ-106 の6・7）。範囲の外の確かめは入力の確かめで、保存した後の表示に印を付けない。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import { isEncounterStatus, type EncounterStatus } from '../reception/api'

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

/** 測定の単位（UCUM の符号。preinterview.md 4.3 の MeasurementUnit）。 */
export type MeasurementUnit = 'mm[Hg]' | '/min' | 'Cel' | 'cm' | 'kg' | '%' | 'mg/dL'

/** 単位の表示名（1か所で決める。生の UCUM の符号を画面に出さない。preinterview.md 15節）。すべての単位に表示名があることを試験で確かめる。 */
export const unitLabels: Record<MeasurementUnit, string> = {
  'mm[Hg]': 'mmHg',
  '/min': '回/分',
  Cel: '℃',
  cm: 'cm',
  kg: 'kg',
  '%': '%',
  'mg/dL': 'mg/dL',
}

export const measurementUnits = Object.keys(unitLabels) as MeasurementUnit[]

function unit(value: unknown): MeasurementUnit {
  if (typeof value === 'string' && (measurementUnits as string[]).includes(value)) return value as MeasurementUnit
  throw new UnexpectedResponseError('単位の形が違います')
}

/** 職種（時系列と同じ符号）。 */
export type Profession = 'physician' | 'nurse' | 'dietitian'

function profession(value: unknown): Profession {
  if (value === 'physician' || value === 'nurse' || value === 'dietitian') return value
  throw new UnexpectedResponseError('職種の形が違います')
}

export type MeasurementItem = {
  readonly itemId: string
  readonly standardKind: string | null
  readonly name: string
  readonly unit: MeasurementUnit
  readonly decimalPlaces: number
  /** 入力の確かめの範囲（null は使わない）。入力の画面が先に注意を出すためだけに使い、判定はサーバー。 */
  readonly rangeLow: string | null
  readonly rangeHigh: string | null
  /** 使っている項目か。使わない項目は、使わないものも読むとき（訂正の窓）にだけ返る。 */
  readonly active: boolean
}

export type Measurement = {
  readonly measurementId: string
  readonly itemId: string
  readonly itemName: string
  readonly standardKind: string | null
  readonly unit: MeasurementUnit
  /** 値（項目の小数の桁にそろえた文字）。 */
  readonly value: string
}

export type PreinterviewVoiding = { readonly voidedAt: string; readonly voidedBy: StaffRef; readonly reason: string | null }

export type PreinterviewRow = {
  readonly preinterviewId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly measuredAt: string
  readonly recordedAt: string
  readonly recordedBy: StaffRef
  readonly profession: Profession
  readonly measurements: readonly Measurement[]
  /** 聞き取り（管理栄養士の読みでは返らない。withheld）。 */
  readonly interview: string | null
  /** 職種のため一部（聞き取り・身長と体重のほかの測定値）を出していない。 */
  readonly withheld: boolean
  readonly voiding: PreinterviewVoiding | null
  /** 訂正の理由（版の読みだけで返る。第1版と、管理栄養士の読みでは null）。 */
  readonly correctionReason: string | null
}

function measurement(value: unknown): Measurement {
  const m = rec(value)
  return {
    measurementId: str(m.measurementId, '測定値ID'),
    itemId: str(m.itemId, '項目ID'),
    itemName: str(m.itemName, '項目の名前'),
    standardKind: typeof m.standardKind === 'string' ? m.standardKind : null,
    unit: unit(m.unit),
    value: str(m.value, '測定値'),
  }
}

function preinterviewVoiding(value: unknown): PreinterviewVoiding | null {
  if (value === null || value === undefined) return null
  const v = rec(value)
  return { voidedAt: str(v.voidedAt, '取消の日時'), voidedBy: staffRef(v.voidedBy), reason: typeof v.reason === 'string' ? v.reason : null }
}

/** 予診の行（受付ごとの読み・時系列の行で共通の項目）。 */
export function parsePreinterviewRow(value: unknown): PreinterviewRow {
  const r = rec(value)
  return {
    preinterviewId: str(r.preinterviewId, '予診ID'),
    versionId: str(r.versionId, '版ID'),
    versionNumber: num(r.versionNumber, '版の番号'),
    measuredAt: str(r.measuredAt, '測った日時'),
    recordedAt: str(r.recordedAt, '記録した日時'),
    recordedBy: staffRef(r.recordedBy),
    profession: profession(r.profession),
    measurements: list(r.measurements).map(measurement),
    interview: typeof r.interview === 'string' ? r.interview : null,
    withheld: r.withheld === true,
    voiding: preinterviewVoiding(r.voiding),
    correctionReason: typeof r.correctionReason === 'string' ? r.correctionReason : null,
  }
}

export type EncounterPreinterviews = { readonly patientId: string; readonly encounterId: string; readonly preinterviews: readonly PreinterviewRow[] }

/** 受付の予診（測った日時の順）。応答の患者・受付は、呼んだ側が開いている患者・受付と照らす。 */
export function fetchPreinterviews(encounterId: string, patientId: PatientId, accessReason: string | null): Promise<ApiResult<EncounterPreinterviews>> {
  const params = new URLSearchParams({ patientId })
  if (accessReason !== null) params.set('accessReason', accessReason)
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/preinterviews?${params.toString()}`, (v) => {
    const r = rec(v)
    return { patientId: str(r.patientId, '患者ID'), encounterId: str(r.encounterId, '受付ID'), preinterviews: list(r.preinterviews).map(parsePreinterviewRow) }
  })
}

/** 1つの予診のすべての版（版の番号の順。取消した予診は、すべての版に取消の印を付ける）。引用の［元の記録を開く］で読む（record-quotations.md 14.7）。 */
export function fetchPreinterviewVersions(
  preinterviewId: string,
  encounterId: string,
  patientId: PatientId,
  accessReason: string | null,
): Promise<ApiResult<{ readonly patientId: string; readonly preinterviewId: string; readonly versions: readonly PreinterviewRow[] }>> {
  const params = new URLSearchParams({ patientId, encounterId })
  if (accessReason !== null) params.set('accessReason', accessReason)
  return call('GET', `/api/preinterviews/${encodeURIComponent(preinterviewId)}/versions?${params.toString()}`, (v) => {
    const r = rec(v)
    const id = str(r.preinterviewId, '予診ID')
    return {
      patientId: str(r.patientId, '患者ID'),
      preinterviewId: id,
      versions: list(r.versions).map((x) => parsePreinterviewRow({ ...rec(x), preinterviewId: id, voiding: r.voiding })),
    }
  })
}

/** 測定の項目（表示の順。サーバーが並べる）。includeInactive は、使わない項目も読む（訂正の窓。今の版に値が残っていることがある）。 */
export function fetchMeasurementItems(includeInactive = false): Promise<ApiResult<readonly MeasurementItem[]>> {
  return call('GET', includeInactive ? '/api/measurement-items?includeInactive=true' : '/api/measurement-items', (v) =>
    list(rec(v).items).map((x): MeasurementItem => {
      const i = rec(x)
      return {
        itemId: str(i.itemId, '項目ID'),
        standardKind: typeof i.standardKind === 'string' ? i.standardKind : null,
        name: str(i.name, '項目の名前'),
        unit: unit(i.unit),
        decimalPlaces: num(i.decimalPlaces, '小数の桁'),
        rangeLow: typeof i.rangeLow === 'string' ? i.rangeLow : null,
        rangeHigh: typeof i.rangeHigh === 'string' ? i.rangeHigh : null,
        active: i.active !== false,
      }
    }),
  )
}

export type MeasurementInput = { readonly itemId: string; readonly unit: MeasurementUnit; readonly value: number; readonly confirmOutOfRange: boolean }

export type RecordPreinterviewBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly measuredAt: string
  readonly interview: string | null
  readonly measurements: readonly MeasurementInput[]
}

export type Recorded = { readonly preinterviewId: string; readonly versionId: string; readonly encounterStatus: EncounterStatus }

/** 予診を記録する（保存したときから記録。下書きはない）。422 out-of-range-unconfirmed は呼ぶ側が「範囲の外。値を確かめてから保存」に出す。 */
export function recordPreinterview(encounterId: string, body: RecordPreinterviewBody): Promise<ApiResult<Recorded>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/preinterviews`, (v) => {
    const r = rec(v)
    if (!isEncounterStatus(r.encounterStatus)) throw new UnexpectedResponseError('受付の状態の形が違います')
    return { preinterviewId: str(r.preinterviewId, '予診ID'), versionId: str(r.versionId, '版ID'), encounterStatus: r.encounterStatus }
  }, { ...body, interview: body.interview ?? undefined })
}

/** 訂正・取消の本文に共通の項目。患者・受付・版の番号は、窓に出している予診の値（15.7 の1・2）。 */
type EditKey = { readonly requestId: string; readonly patientId: PatientId; readonly encounterId: string; readonly expectedVersionNumber: number; readonly reason: string }

export type CorrectPreinterviewBody = EditKey & { readonly measuredAt: string; readonly interview: string | null; readonly measurements: readonly MeasurementInput[] }
export type VoidPreinterviewBody = EditKey

/** 予診を訂正する（新しい版を足す。前の版は残る。6.3）。測定値と聞き取りは、訂正後の全部を送る。 */
export function correctPreinterview(preinterviewId: string, body: CorrectPreinterviewBody): Promise<ApiResult<{ readonly versionNumber: number }>> {
  return call('POST', `/api/preinterviews/${encodeURIComponent(preinterviewId)}/corrections`, (v) => ({ versionNumber: num(rec(v).versionNumber, '版の番号') }), { ...body, interview: body.interview ?? undefined })
}

/** 予診を取消にする（6.4）。 */
export function voidPreinterview(preinterviewId: string, body: VoidPreinterviewBody): Promise<ApiResult<{ readonly voidedAt: string }>> {
  return call('POST', `/api/preinterviews/${encodeURIComponent(preinterviewId)}/void`, (v) => ({ voidedAt: str(rec(v).voidedAt, '取消の日時') }), body)
}

/** 422 の本文から、範囲の外だった項目（項目ID・値・そのときの範囲）を読む。形が違えば空。 */
export function outOfRangeItems(body: Record<string, unknown>): { itemId: string; value: string; rangeLow: string; rangeHigh: string }[] {
  if (!Array.isArray(body.outOfRange)) return []
  return body.outOfRange.flatMap((x) => {
    if (!isRecord(x) || typeof x.itemId !== 'string' || typeof x.value !== 'string' || typeof x.rangeLow !== 'string' || typeof x.rangeHigh !== 'string') return []
    return [{ itemId: x.itemId, value: x.value, rangeLow: x.rangeLow, rangeHigh: x.rangeHigh }]
  })
}

/** 422 で範囲の外と示された項目への答え。input は、そのとき送った入力の文字（今の入力と同じときだけ、確かめの印を付けてよい）。 */
export type OutOfRangeAnswer = { readonly itemId: string; readonly value: string; readonly rangeLow: string; readonly rangeHigh: string; readonly input: string }

/**
 * 送る測定値を組み立てる（入力のある項目だけ。#593 のコードのレビュー必須3）。確かめの印（confirmOutOfRange）は、確かめて保存するとき（confirm）に、
 * 直前の 422 で範囲の外と示され、今の入力がそのときと同じ項目にだけ付ける。ほかの項目は false で送り、新しく範囲の外になった値は改めて 422 で確かめを求めさせる
 * （示していない値に「確かめた」の記録を残さない。REQ-106 の3(b)）。
 */
export function measurementInputs(
  items: readonly Pick<MeasurementItem, 'itemId' | 'unit'>[],
  values: Readonly<Record<string, string>>,
  answers: readonly OutOfRangeAnswer[],
  confirm: boolean,
): MeasurementInput[] {
  return items.flatMap((i) => {
    const text = (values[i.itemId] ?? '').trim()
    if (text === '') return []
    const confirmed = confirm && answers.some((a) => a.itemId === i.itemId && a.input === text)
    return [{ itemId: i.itemId, unit: i.unit, value: Number(text), confirmOutOfRange: confirmed }]
  })
}

/** 測定値の表示（例：「血圧（上） 138 mmHg」）。比較の印・計算値を付けない。 */
export function measurementText(m: Pick<Measurement, 'itemName' | 'value' | 'unit'>): string {
  return `${m.itemName} ${m.value} ${unitLabels[m.unit]}`
}
