// 次回の目安の API（docs/specs/next-visit-guide.md 7.1節）を呼ぶ口。API の形の正本は同じ節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつも開いている患者 patientId を入れる（サーバーが受付の患者と照らす。6.1節。HZ-549）。
import { UnexpectedResponseError } from '../auth/session'
import { call, parseIdentityRow, type ApiResult, type IdentityRow, type PatientId, type StaffRef } from '../patients/api'

function rec(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value as Record<string, unknown>
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function int(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function intOrNull(value: unknown, what: string): number | null {
  return value === null || value === undefined ? null : int(value, what)
}

function strOrNull(value: unknown, what: string): string | null {
  return value === null || value === undefined ? null : str(value, what)
}

function bool(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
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

function oneOf<T extends string>(value: unknown, values: readonly T[], what: string): T {
  const found = values.find((v) => v === value)
  if (found === undefined) throw new UnexpectedResponseError(`${what} の形が違います`)
  return found
}

/** 目安の決め方。 */
export type Basis = 'date' | 'weeks' | 'months'
const bases: readonly Basis[] = ['date', 'weeks', 'months']

/** 取り除いた理由の種類。mixup：なかったものになる。withdrawn：前の目安も含めて出さない。 */
export type RemovalCause = 'mixup' | 'withdrawn'
const causes: readonly RemovalCause[] = ['mixup', 'withdrawn']

/** 目安の値（決め方・期間の数・目安の日）。 */
export type GuideValue = { readonly basis: Basis; readonly intervalCount: number | null; readonly targetDate: string }

function guideValue(r: Record<string, unknown>): GuideValue {
  const basis = oneOf(r.basis, bases, '目安の決め方')
  const intervalCount = intOrNull(r.intervalCount, '期間の数')
  if ((basis === 'date') !== (intervalCount === null)) throw new UnexpectedResponseError('期間の数が決め方と合いません')
  return { basis, intervalCount, targetDate: str(r.targetDate, '目安の日') }
}

type VersionHead = { readonly versionNumber: number; readonly recordedBy: StaffRef; readonly recordedAt: string }
/** 目安の1つの版。set：記録・変更。removed：取り除き。 */
export type GuideVersion =
  | (VersionHead & GuideValue & { readonly kind: 'set'; readonly memo: string | null })
  | (VersionHead & { readonly kind: 'removed'; readonly removalCause: RemovalCause })

function version(value: unknown): GuideVersion {
  const r = rec(value)
  const head: VersionHead = { versionNumber: int(r.versionNumber, '目安の版'), recordedBy: staffRef(r.recordedBy), recordedAt: str(r.recordedAt, '記録した時刻') }
  if (oneOf(r.kind, ['set', 'removed'] as const, '目安の版の種類') === 'set') return { ...head, ...guideValue(r), kind: 'set', memo: strOrNull(r.memo, 'メモ') }
  return { ...head, kind: 'removed', removalCause: oneOf(r.removalCause, causes, '取り除いた理由の種類') }
}

/** 前の目安：この受付を除いて、一覧と同じ選び方で決まる目安（7.1）。 */
export type PriorGuide =
  | (GuideValue & {
      readonly kind: 'set'
      readonly encounterId: string
      readonly baseDate: string
      readonly acceptedAt: string
      readonly departmentName: string
      readonly recordedBy: StaffRef
    })
  | { readonly kind: 'withdrawn'; readonly baseDate: string }
  | { readonly kind: 'none' }

function priorGuide(value: unknown): PriorGuide {
  const r = rec(value)
  const kind = oneOf(r.kind, ['set', 'withdrawn', 'none'] as const, '前の目安の種類')
  if (kind === 'none') return { kind }
  if (kind === 'withdrawn') return { kind, baseDate: str(r.baseDate, '前の目安の受付の日') }
  return {
    ...guideValue(r),
    kind,
    encounterId: str(r.encounterId, '前の目安の受付'),
    baseDate: str(r.baseDate, '前の目安の受付の日'),
    acceptedAt: str(r.acceptedAt, '前の目安の受付の時刻'),
    departmentName: str(r.departmentName, '前の目安の診療科'),
    recordedBy: staffRef(r.recordedBy),
  }
}

/** 受付の目安の読み（GET /api/encounters/{id}/next-visit-guide）。 */
export type EncounterGuide = {
  readonly encounterId: string
  /** 基準の日（受付の診療日）。 */
  readonly baseDate: string
  /** 今の版（まだ記録したことがなければ null）。 */
  readonly guide: GuideVersion | null
  /** 今の版を記録したのが、読んだ本人か（表示名の比べで決めない。同姓同名があるため）。 */
  readonly recordedByMe: boolean
  readonly nextVisitLabCount: number
  readonly priorGuide: PriorGuide
  /** この受付より後の受診で決まった目安があるときの、その受診の日。 */
  readonly laterGuideBaseDate: string | null
}

export function fetchGuide(encounterId: string, patientId: PatientId): Promise<ApiResult<EncounterGuide>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}/next-visit-guide?patientId=${encodeURIComponent(patientId)}`, (v) => {
    const r = rec(v)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      baseDate: str(r.baseDate, '診療日'),
      guide: r.guide === null ? null : version(r.guide),
      recordedByMe: r.guideRecordedByMe === true,
      nextVisitLabCount: int(r.nextVisitLabCount, '次回の検査の数'),
      priorGuide: priorGuide(r.priorGuide),
      laterGuideBaseDate: strOrNull(r.laterGuideBaseDate, '後の受診の日'),
    }
  })
}

/** 記録・変更の本文（6.2）。日付のときは targetDate だけ、週・月のときは intervalCount だけを送る。メモは空なら送らない。 */
export type RecordGuideBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly expectedVersionNumber: number | null
  readonly basis: Basis
  readonly targetDate?: string
  readonly intervalCount?: number
  readonly memo?: string
}

/** 取り除きの本文（6.3）。 */
export type RemoveGuideBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly expectedVersionNumber: number
  readonly cause: RemovalCause
  readonly reason?: string
}

/** 書いた版。isCurrent：返った版が今の版か（送り直しで、その後に別の職員が変えていれば偽）。 */
export type Written = { readonly version: GuideVersion; readonly isCurrent: boolean }

const written = (v: unknown): Written => {
  const r = rec(v)
  const written = version(r.version)
  return { version: written, isCurrent: int(r.currentVersionNumber, '今の版') === written.versionNumber }
}

export function putGuide(encounterId: string, body: RecordGuideBody): Promise<ApiResult<Written>> {
  return call('PUT', `/api/encounters/${encodeURIComponent(encounterId)}/next-visit-guide`, written, body)
}

export function removeGuide(encounterId: string, body: RemoveGuideBody): Promise<ApiResult<Written>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/next-visit-guide/remove`, written, body)
}

// ---- 受付一覧・受付の読みに付く要約（6.5節。reception/api.ts が使う） ----

/** 受付の「記録」の目安の要約。取り除いた目安は返らない（null）。 */
export type GuideSummary = GuideValue & { readonly hasMemo: boolean }

export type NextAppointmentKind = 'consultation' | 'test_only' | 'nutrition_guidance'

/** 受付の診療日より後の、数える予約のうち最も早いもの。 */
export type NextAppointment = { readonly serviceDate: string; readonly startTime: string; readonly kind: NextAppointmentKind; readonly status: 'booked' | 'noshow' }

/** 応答に項目がないとき（undefined）は、「未記録」「なし」と読まない（UI-6-10）。 */
export type NextVisitSummary = {
  readonly nextVisitGuide?: GuideSummary | null
  readonly nextVisitLabCount?: number
  readonly nextAppointment?: NextAppointment | null
}

export function parseNextVisitSummary(r: Record<string, unknown>): NextVisitSummary {
  const result: { -readonly [K in keyof NextVisitSummary]: NextVisitSummary[K] } = {}
  if (r.nextVisitGuide === null) result.nextVisitGuide = null
  else if (r.nextVisitGuide !== undefined) {
    const g = rec(r.nextVisitGuide)
    result.nextVisitGuide = { ...guideValue(g), hasMemo: bool(g.hasMemo, 'メモの有無') }
  }
  if (r.nextVisitLabCount !== undefined) result.nextVisitLabCount = int(r.nextVisitLabCount, '次回の検査の数')
  if (r.nextAppointment === null) result.nextAppointment = null
  else if (r.nextAppointment !== undefined) {
    const a = rec(r.nextAppointment)
    result.nextAppointment = {
      serviceDate: str(a.serviceDate, '次の予約の日'),
      startTime: str(a.startTime, '次の予約の時刻'),
      kind: oneOf(a.kind, ['consultation', 'test_only', 'nutrition_guidance'] as const, '次の予約の種類'),
      status: oneOf(a.status, ['booked', 'noshow'] as const, '次の予約の状態'),
    }
  }
  return result
}

// ---- 「次回の目安があり、予約がない患者」の一覧（6.7・6.8節） ----

export type UnbookedRow = IdentityRow &
  GuideValue & {
    readonly encounterId: string
    readonly baseDate: string
    readonly hasMemo: boolean
    readonly daysPastTarget: number
    readonly overdue: boolean
    readonly category: 'not_booked' | 'cancelled'
    readonly latestCancellation: { readonly appointmentDate: string; readonly cancelledAt: string; readonly cancelReasonKind: string | null } | null
    readonly latestVisitAfterGuide: string | null
    readonly nextVisitLabCount: number
  }

export type UnbookedList = {
  readonly serverToday: string
  readonly condition: { readonly overdueAfterDays: number | null; readonly settingState: 'set' | 'unset' | 'unreadable'; readonly rules: readonly string[] }
  readonly total: number
  readonly overdueCount: number
  readonly rows: readonly UnbookedRow[]
}

function unbookedRow(value: unknown): UnbookedRow {
  const r = rec(value)
  const category = oneOf(r.category, ['not_booked', 'cancelled'] as const, '一覧の区分')
  const c = r.latestCancellation === null || r.latestCancellation === undefined ? null : rec(r.latestCancellation)
  if ((category === 'cancelled') !== (c !== null)) throw new UnexpectedResponseError('取り消した予約が区分と合いません')
  return {
    ...parseIdentityRow(value),
    ...guideValue(r),
    encounterId: str(r.encounterId, '受付ID'),
    baseDate: str(r.baseDate, '受診の日'),
    hasMemo: bool(r.hasMemo, 'メモの有無'),
    daysPastTarget: int(r.daysPastTarget, '目安の日からの日数'),
    overdue: bool(r.overdue, '「過ぎた」の印'),
    category,
    latestCancellation:
      c === null
        ? null
        : { appointmentDate: str(c.appointmentDate, '取り消した予約の日'), cancelledAt: str(c.cancelledAt, '取り消した時刻'), cancelReasonKind: strOrNull(c.cancelReasonKind, '取り消した理由') },
    latestVisitAfterGuide: strOrNull(r.latestVisitAfterGuide, '目安の後の受診'),
    nextVisitLabCount: int(r.nextVisitLabCount, '次回の検査の数'),
  }
}

export function fetchUnbooked(): Promise<ApiResult<UnbookedList>> {
  return call('GET', '/api/next-visit-guides/unbooked', (v) => {
    const r = rec(v)
    const c = rec(r.condition)
    return {
      serverToday: str(r.serverToday, '今日'),
      condition: {
        overdueAfterDays: intOrNull(c.overdueAfterDays, '「過ぎた」の日数'),
        settingState: oneOf(c.settingState, ['set', 'unset', 'unreadable'] as const, '設定の状態'),
        rules: list(c.rules).map((x) => str(x, '条件')),
      },
      total: int(r.total, '人数'),
      overdueCount: int(r.overdueCount, '過ぎた人数'),
      rows: list(r.rows).map(unbookedRow),
    }
  })
}
