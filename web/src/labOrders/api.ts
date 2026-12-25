// 検査の指示の API（docs/specs/lab-orders-and-nutrition-requests.md 7節）を呼ぶ口。API の形の正本は検査メモ 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文には、いつもこの画面が開いた受付の encounterId と、その受付の患者 patientId を入れる（サーバーが照らす。lab-orders-ui.md LU-1）。
// 検査の推奨・既定の日・既定の外注か院内か・重なりの判定は持たない（ADR-0007、検査メモ 4.4）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'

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

/** 検査の日の種類（検査メモ 4.2）。 */
export type LabTiming = 'same_day' | 'next_visit' | 'date'
/** 外注か院内か。 */
export type LabDestination = 'outside' | 'inside'
/** 検査の行の使えるか（一覧の items[].availability）。 */
export type LabAvailability = 'ok' | 'unavailable' | 'not-in-current-release'

function timing(value: unknown): LabTiming | null {
  if (value === null || value === undefined) return null
  if (value === 'same_day' || value === 'next_visit' || value === 'date') return value
  throw new UnexpectedResponseError('検査の日の形が違います')
}

function destination(value: unknown): LabDestination | null {
  if (value === null || value === undefined) return null
  if (value === 'outside' || value === 'inside') return value
  throw new UnexpectedResponseError('外注・院内の形が違います')
}

function availability(value: unknown): LabAvailability {
  // 知らない値は「使えない」の側に倒す（確定の前に止まる側。黙って ok と読まない）。
  if (value === 'ok' || value === 'not-in-current-release') return value
  return 'unavailable'
}

export type LabItem = {
  readonly itemNo: number
  readonly releaseId: string
  readonly code: string
  readonly name: string
  readonly source: string | null
  readonly version: string | null
  /** blood・urine・other。マスタに引けなければ null（画面は「検体：不明」）。 */
  readonly specimen: string | null
  readonly availability: LabAvailability
}

function item(value: unknown): LabItem {
  const r = rec(value)
  return {
    itemNo: num(r.itemNo, '行の番号'),
    releaseId: str(r.releaseId, '検査の版'),
    code: str(r.code, '検査の符号'),
    name: str(r.name, '検査の名前'),
    source: optStr(r.source),
    version: optStr(r.version),
    specimen: optStr(r.specimen),
    availability: availability(r.availability),
  }
}

/** 指示の中身（確定した指示・取消した指示・本日の検査に共通）。 */
export type LabContent = {
  readonly timing: LabTiming | null
  readonly scheduledOn: string | null
  readonly destination: LabDestination | null
  readonly items: readonly LabItem[]
}

function content(r: Record<string, unknown>): LabContent {
  return { timing: timing(r.timing), scheduledOn: optStr(r.scheduledOn), destination: destination(r.destination), items: list(r.items).map(item) }
}

export type FinalizedLab = LabContent & {
  readonly labOrderId: string
  readonly versionId: string
  readonly author: StaffRef
  readonly finalizedAt: string
  /** 進み具合（Ordered など）。知らない値もそのまま持つ（画面は「不明な状態（値）」と出す）。 */
  readonly progress: string
  /** 指示した医師が今の利用者か（［取消にする］を出すかの補助。許可はサーバーの 403 not-order-author）。 */
  readonly authoredByMe: boolean
}

export type CancelledLab = LabContent & {
  readonly labOrderId: string
  readonly versionId: string
  readonly author: StaffRef
  readonly finalizedAt: string
  readonly cause: string
  readonly reason: string
  readonly cancelledBy: StaffRef
  readonly cancelledAt: string
}

export type MyLabDraft = LabContent & {
  readonly labOrderId: string
  readonly revision: number
  readonly lastDraftedAt: string
  readonly complete: boolean
}

/** この受付に当たる、ほかの受付で出した指示（一覧の due）と、本日の検査（7.4）の1件。 */
export type DueLab = LabContent & {
  readonly labOrderId: string
  readonly versionId: string
  readonly orderEncounterId: string
  readonly author: StaffRef
  readonly orderedOn: string
  readonly finalizedAt: string
  readonly progress: string
  readonly authoredByMe: boolean
}

export type EncounterLabOrders = {
  readonly encounterId: string
  readonly patientId: string
  readonly finalized: readonly FinalizedLab[]
  readonly cancelled: readonly CancelledLab[]
  readonly myDrafts: readonly MyLabDraft[]
  readonly otherDrafts: readonly { readonly labOrderId: string; readonly author: StaffRef }[]
  readonly due: readonly DueLab[]
}

function due(value: unknown): DueLab {
  const r = rec(value)
  return {
    ...content(r),
    labOrderId: str(r.labOrderId, '指示ID'),
    versionId: str(r.versionId, '版ID'),
    orderEncounterId: str(r.orderEncounterId, '指示を出した受付'),
    author: staffRef(r.author),
    orderedOn: str(r.orderedOn, '指示の日'),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    progress: str(r.progress, '進み具合'),
    authoredByMe: r.authoredByMe === true,
  }
}

export function parseEncounterLabOrders(value: unknown): EncounterLabOrders {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    finalized: list(r.finalized).map((v) => {
      const f = rec(v)
      return {
        ...content(f),
        labOrderId: str(f.labOrderId, '指示ID'),
        versionId: str(f.versionId, '版ID'),
        author: staffRef(f.author),
        finalizedAt: str(f.finalizedAt, '確定日時'),
        progress: str(f.progress, '進み具合'),
        authoredByMe: f.authoredByMe === true,
      }
    }),
    cancelled: list(r.cancelled).map((v) => {
      const c = rec(v)
      return {
        ...content(c),
        labOrderId: str(c.labOrderId, '指示ID'),
        versionId: str(c.versionId, '版ID'),
        author: staffRef(c.author),
        finalizedAt: str(c.finalizedAt, '確定日時'),
        cause: str(c.cause, '取消の区分'),
        reason: str(c.reason, '取消の理由'),
        cancelledBy: staffRef(c.cancelledBy),
        cancelledAt: str(c.cancelledAt, '取消日時'),
      }
    }),
    myDrafts: list(r.myDrafts).map((v) => {
      const d = rec(v)
      return {
        ...content(d),
        labOrderId: str(d.labOrderId, '指示ID'),
        revision: num(d.revision, '下書きの版'),
        lastDraftedAt: str(d.lastDraftedAt, '保存日時'),
        complete: d.complete === true,
      }
    }),
    otherDrafts: list(r.otherDrafts).map((v) => ({ labOrderId: str(rec(v).labOrderId, '指示ID'), author: staffRef(rec(v).author) })),
    due: list(r.due).map(due),
  }
}

export type DueLabOrders = { readonly encounterId: string; readonly patientId: string; readonly items: readonly DueLab[] }

export function parseDue(value: unknown): DueLabOrders {
  const r = rec(value)
  return { encounterId: str(r.encounterId, '受付ID'), patientId: str(r.patientId, '患者ID'), items: list(r.items).map(due) }
}

/** 検査マスタの1件（検索の候補）。 */
export type LabTest = {
  readonly releaseId: string
  readonly source: string
  readonly version: string
  readonly code: string
  readonly name: string
  readonly specimen: string | null
}

function parseTests(value: unknown): LabTest[] {
  return list(rec(value).items).map((v) => {
    const r = rec(v)
    return {
      releaseId: str(r.releaseId, '版'),
      source: str(r.source, '出典'),
      version: str(r.version, '版'),
      code: str(r.code, '符号'),
      name: str(r.name, '名前'),
      specimen: optStr(r.specimen),
    }
  })
}

export type LabSetItem = {
  readonly code: string
  readonly releaseId: string | null
  readonly name: string | null
  readonly specimen: string | null
  readonly availability: 'ok' | 'unavailable' | 'not-in-release'
}

export type LabSet = { readonly setId: string; readonly name: string; readonly items: readonly LabSetItem[] }

function parseSets(value: unknown): LabSet[] {
  return list(rec(value).sets).map((v) => {
    const r = rec(v)
    return {
      setId: str(r.setId, 'セットID'),
      name: str(r.name, 'セットの名前'),
      items: list(r.items).map((i) => {
        const x = rec(i)
        const a = x.availability === 'ok' ? 'ok' : x.availability === 'not-in-release' ? 'not-in-release' : 'unavailable'
        return { code: str(x.code, '符号'), releaseId: optStr(x.releaseId), name: optStr(x.name), specimen: optStr(x.specimen), availability: a }
      }),
    }
  })
}

const enc = encodeURIComponent

/** 受付の検査の指示（過去の受付では、患者を開いたときに選んだ理由を付ける）。 */
export const fetchLabOrders = (encounterId: string, accessReason: string | null = null): Promise<ApiResult<EncounterLabOrders>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/lab-orders${accessReason === null ? '' : `?accessReason=${enc(accessReason)}`}`, parseEncounterLabOrders)

export const fetchLabDue = (encounterId: string): Promise<ApiResult<DueLabOrders>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/lab-orders/due`, parseDue)

export const searchLabTests = (q: string, limit = 20): Promise<ApiResult<LabTest[]>> =>
  call('GET', `/api/order-masters/lab-tests?q=${enc(q)}&limit=${limit}`, parseTests)

export const fetchLabSets = (): Promise<ApiResult<LabSet[]>> => call('GET', '/api/lab-sets', parseSets)

export const createLabOrder = (encounterId: string, body: { requestId: string; patientId: string }) =>
  call('POST', `/api/encounters/${enc(encounterId)}/lab-orders`, (v) => ({ labOrderId: str(rec(v).labOrderId, '指示ID'), revision: num(rec(v).revision, '下書きの版') }), body)

export type LabSaveBody = {
  patientId: string
  encounterId: string
  expectedRevision: number
  timing?: LabTiming
  scheduledOn?: string
  destination?: LabDestination
  items: { itemNo: number; testReleaseId: string; testCode: string }[]
}

export type LabSaveResult = { readonly revision: number; readonly lastDraftedAt: string; readonly complete: boolean }

export const saveLabOrder = (labOrderId: string, body: LabSaveBody): Promise<ApiResult<LabSaveResult>> =>
  call('PUT', `/api/lab-orders/${enc(labOrderId)}/draft`, (v) => {
    const r = rec(v)
    return { revision: num(r.revision, '下書きの版'), lastDraftedAt: str(r.lastDraftedAt, '保存日時'), complete: r.complete === true }
  }, body)

export const finalizeLabOrder = (labOrderId: string, body: { requestId: string; patientId: string; encounterId: string; expectedRevision: number }) =>
  call('POST', `/api/lab-orders/${enc(labOrderId)}/finalize`, (v) => ({ versionId: str(rec(v).versionId, '版ID'), finalizedAt: str(rec(v).finalizedAt, '確定日時') }), body)

export const discardLabOrder = (labOrderId: string, body: { patientId: string; encounterId: string; expectedRevision: number }) =>
  call('POST', `/api/lab-orders/${enc(labOrderId)}/discard`, () => null, body)

export type LabCancelCause = 'mixup' | 'other'

export const cancelLabOrder = (
  labOrderId: string,
  body: { requestId: string; patientId: string; encounterId: string; expectedVersionId: string; cause: LabCancelCause; reason: string },
) => call('POST', `/api/lab-orders/${enc(labOrderId)}/cancel`, (v) => ({ cancelledAt: str(rec(v).cancelledAt, '取消日時') }), body)
