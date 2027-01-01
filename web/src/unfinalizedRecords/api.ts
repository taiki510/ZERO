// 確定していない記録の一覧の API（docs/specs/unfinalized-records.md 6節）を呼ぶ口。API の形の正本は設計メモ。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない（行を落とさず、別の行の患者と組み替えない）。
import { UnexpectedResponseError } from '../auth/session'
import { call, parseIdentityRow, type ApiResult, type IdentityRow } from '../patients/api'

function rec(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value as Record<string, unknown>
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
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

/** 記録の種類（ClinicalRecordType）。画面が知らない種類も、行を落とさずに出す。 */
export const PHYSICIAN_SOAP = 'physician_soap'
export const PHYSICIAN_ADDENDUM = 'physician_addendum'
export const NUTRITION_GUIDANCE = 'nutrition_guidance'

/** 自分の分・全職員の分の、どちらの行にもある項目。 */
export type DraftFacts = {
  readonly recordId: string
  readonly recordType: string
  readonly versionNumber: number
  readonly clinicalAt: string
  readonly lastDraftedAt: string
  /** 受付の日（YYYY-MM-DD）。 */
  readonly serviceDate: string
}

export type MyDraftRow = DraftFacts & { readonly encounterId: string; readonly patient: IdentityRow }

export type DraftAuthor = { readonly staffId: string; readonly displayName: string; readonly userId: string; readonly usageStatus: string }

export type AnyDraftRow = DraftFacts & {
  readonly author: DraftAuthor
  readonly authorCanFinalize: boolean
  readonly patientNumber: string
  /** 氏名を伏せたとき（patientIdentityWithheld）は null。 */
  readonly patient: IdentityRow | null
}

export type DraftList<T> = { readonly items: readonly T[]; readonly total: number; readonly truncated: boolean }
export type AllDrafts = DraftList<AnyDraftRow> & { readonly patientIdentityWithheld: boolean }

const facts = (r: Record<string, unknown>, serviceDate: unknown): DraftFacts => ({
  recordId: str(r.recordId, '記録ID'),
  recordType: str(r.recordType, '記録の種類'),
  versionNumber: num(r.versionNumber, '版'),
  clinicalAt: str(r.clinicalAt, '診療の日時'),
  lastDraftedAt: str(r.lastDraftedAt, '最後に保存した日時'),
  serviceDate: str(serviceDate, '受付の日'),
})

/** 自分の下書き（6.1。閲覧の記録が残る）。 */
export const fetchMyDrafts = (): Promise<ApiResult<DraftList<MyDraftRow>>> =>
  call('GET', '/api/unfinalized-records', (value) => {
    const r = rec(value)
    return {
      total: num(r.total, '件数'),
      truncated: bool(r.truncated, '一部だけか'),
      items: list(r.items).map((v) => {
        const i = rec(v)
        const encounter = rec(i.encounter)
        return { ...facts(i, encounter.serviceDate), encounterId: str(encounter.encounterId, '受付ID'), patient: parseIdentityRow(i.patient) }
      }),
    }
  })

/** 件数だけの口（6.2。患者の情報を返さず、閲覧の記録も残さず、無操作の時刻も進めない。左の列はこれだけを読む）。 */
export const fetchMyDraftCount = (): Promise<ApiResult<number>> => call('GET', '/api/unfinalized-records/count', (v) => num(rec(v).count, '件数'))

/** 全職員の下書き（6.3。管理者）。氏名を出してよいかは、職種から推し量らず応答の値で決める。 */
export const fetchAllDrafts = (): Promise<ApiResult<AllDrafts>> =>
  call('GET', '/api/admin/unfinalized-records', (value) => {
    const r = rec(value)
    return {
      total: num(r.total, '件数'),
      truncated: bool(r.truncated, '一部だけか'),
      patientIdentityWithheld: bool(r.patientIdentityWithheld, '氏名を伏せたか'),
      items: list(r.items).map((v) => {
        const i = rec(v)
        const a = rec(i.author)
        return {
          ...facts(i, i.serviceDate),
          author: { staffId: str(a.staffId, '職員ID'), displayName: str(a.displayName, '書いた人の氏名'), userId: str(a.userId, '利用者ID'), usageStatus: str(a.usageStatus, '利用の状態') },
          authorCanFinalize: bool(i.authorCanFinalize, '確定できるか'),
          patientNumber: str(i.patientNumber, '患者番号'),
          patient: i.patient === null ? null : parseIdentityRow(i.patient),
        }
      }),
    }
  })
