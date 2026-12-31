// 継続管理の日数の設定を読み書きする口（docs/specs/tenant-settings.md 8節の形。missed-lab-follow-up.md 12.8 の4）。
// 読みは設定の一覧（GET /api/settings。settings.read）の3行、書きはキーごと（PUT /api/settings/{key}。settings.update）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult } from '../patients/api'

export const nextVisitOverdueKey = 'care.extraction.next_visit_overdue_days'
export const labOverdueKey = 'care.extraction.lab_overdue_days'
export const repickKey = 'care.extraction.repick_after_close_days'
export type CareDayKey = typeof nextVisitOverdueKey | typeof labOverdueKey | typeof repickKey

/** 設定の名前。継続管理の設定の画面のカードと、安全設定の確かめ（staff/reviewSettings.ts）で同じものを使う。 */
export const careDayTitles: Readonly<Record<CareDayKey, string>> = {
  [nextVisitOverdueKey]: '次回の目安を過ぎた患者を拾う日数',
  [labOverdueKey]: '検査の結果がない指示を拾う日数',
  [repickKey]: '対応済みにした後の拾い直しの日数',
}

/** days が null なら「使わない」。source が failSafe なら、保存した値が読めず、いまは使っていない。 */
export type CareDaySetting = {
  readonly days: number | null
  readonly source: 'stored' | 'default' | 'failSafe'
  readonly revision: number
  readonly min: number
  readonly max: number
}

export type CareDaySettings = Readonly<Record<CareDayKey, CareDaySetting>>

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function integer(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function parseRow(rows: unknown[], key: CareDayKey): CareDaySetting {
  const row = rows.filter(isRecord).find((r) => r.key === key)
  if (row === undefined) throw new UnexpectedResponseError('継続管理の設定がありません')
  const source = row.source
  if (source !== 'stored' && source !== 'default' && source !== 'failSafe') throw new UnexpectedResponseError('設定の出どころの形が違います')
  return {
    days: row.value === null ? null : integer(row.value, '日数'),
    source,
    revision: integer(row.revision, '版'),
    min: integer(row.min, '下限'),
    max: integer(row.max, '上限'),
  }
}

export function fetchCareDaySettings(): Promise<ApiResult<CareDaySettings>> {
  return call('GET', '/api/settings', (v): CareDaySettings => {
    if (!Array.isArray(v)) throw new UnexpectedResponseError('設定の一覧の形が違います')
    return { [nextVisitOverdueKey]: parseRow(v, nextVisitOverdueKey), [labOverdueKey]: parseRow(v, labOverdueKey), [repickKey]: parseRow(v, repickKey) }
  })
}

/** 保存する。days が null なら「使わない」。応答は保存した版。 */
export function putCareDaySetting(key: CareDayKey, days: number | null, expectedRevision: number, reason: string): Promise<ApiResult<{ revision: number }>> {
  const value = days === null ? { off: true } : { days }
  return call('PUT', `/api/settings/${key}`, (v) => ({ revision: integer(isRecord(v) ? v.revision : undefined, '版') }), { value, expectedRevision, reason })
}
