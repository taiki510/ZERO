// 医療機関の届け出た情報（docs/specs/prescription-slips.md 3.10・17.10）。応答は境界で確かめる。
import { call, type ApiResult } from '../patients/api'

export const facilityKeys = ['name', 'address', 'phone', 'prefectureCode', 'institutionCode'] as const
export type FacilityKey = (typeof facilityKeys)[number]
export type FacilityValues = Readonly<Record<FacilityKey, string>>

export type FacilityProfile = { readonly version: number; readonly values: FacilityValues; readonly recordedAt: string; readonly recordedBy: string | null }

const rec = (v: unknown): Record<string, unknown> => {
  if (typeof v !== 'object' || v === null) throw new Error('医療機関の情報の応答の形が違います')
  return v as Record<string, unknown>
}
const text = (v: unknown): string => {
  if (typeof v !== 'string') throw new Error('医療機関の情報の応答の形が違います')
  return v
}

const profile = (v: unknown): FacilityProfile => {
  const r = rec(v)
  if (typeof r.version !== 'number') throw new Error('医療機関の情報の応答の形が違います')
  const by = rec(r.recordedBy).displayName
  return {
    version: r.version,
    values: { name: text(r.name), address: text(r.address), phone: r.phone === null || r.phone === undefined ? '' : text(r.phone), prefectureCode: text(r.prefectureCode), institutionCode: text(r.institutionCode) },
    recordedAt: text(r.recordedAt),
    recordedBy: typeof by === 'string' ? by : null,
  }
}

/** まだ登録されていないときは 404 `facility-profile-not-found`。 */
export const getFacilityProfile = (): Promise<ApiResult<FacilityProfile>> => call('GET', '/api/facility-profile', profile)

export type SaveBody = { requestId: string; expectedVersion: number } & Record<Exclude<FacilityKey, 'phone'>, string> & { phone: string | null }

export const saveFacilityProfile = (body: SaveBody): Promise<ApiResult<FacilityProfile>> => call('POST', '/api/facility-profile/versions', profile, body)
