// 継続管理の指標の集計の API（docs/specs/care-metrics.md 6節）。応答は画面が使う項目の形を確かめて型にする。
// 形の違う応答は、0件や空に倒さず例外にする（「0件」と読ませないため）。
import { UnexpectedResponseError } from '../../auth/session'
import { call, type ApiResult } from '../../patients/api'
import { parseList, type TaskList } from '../api'

export type DayStats = { readonly count: number; readonly median: number | null; readonly max: number | null }
export type DayStatsWithNone = DayStats & { readonly none: number }

export type KindMetrics = {
  readonly kind: string
  readonly search: {
    readonly completed: number
    readonly daysCompleted: number
    readonly settingUnreadable: number
    readonly notInUse: number
    readonly lastCompletedAt: string | null
  }
  readonly created: { readonly total: number; readonly byConditions: readonly { readonly conditions: readonly string[]; readonly count: number }[] }
  readonly openAtEnd: number
  readonly neverAssignedAtEnd: number
  readonly neverContactedAtEnd: number
  readonly openAgeDays: DayStats
  readonly done: { readonly total: number; readonly byOutcome: readonly { readonly outcome: string; readonly count: number }[] }
  readonly cancelled: { readonly total: number; readonly byReason: readonly { readonly reason: string; readonly count: number }[] }
  readonly daysToFirstAssignment: DayStatsWithNone
  readonly daysToFirstContact: DayStatsWithNone
  readonly daysToClose: DayStats
}

export type ConditionValues = {
  readonly overdueDays: number | null
  readonly sinceLastVisitDays: number | null
  readonly labOverdueDays: number | null
  readonly nextVisitOverdueDays: number | null
  readonly earlyWindowDays: number | null
  readonly repickAfterCloseDays: number | null
  readonly visitClasses: readonly string[]
  readonly failsafeSettingKeys: readonly string[]
}

export type ConditionRow = { readonly runAt: string; readonly asOfDate: string; readonly values: ConditionValues }

export type Metrics = {
  readonly period: { readonly from: string; readonly to: string; readonly endsToday: boolean }
  readonly computedAt: string
  readonly enrollments: {
    readonly activeAtEnd: number
    readonly started: number
    readonly ended: { readonly total: number; readonly byReason: readonly { readonly reason: string; readonly count: number }[] }
    readonly toCheckAtLastRun: { readonly count: number; readonly asOfDate: string } | null
  }
  readonly runs: {
    readonly completed: number
    readonly noCondition: number
    readonly sourceFailed: number
    readonly daysCompleted: number
    readonly lastRunAt: string | null
    readonly lastCompletedAt: string | null
  }
  readonly conditions: { readonly before: ConditionRow | null; readonly changes: readonly ConditionRow[]; readonly atEnd: ConditionRow | null }
  readonly tasks: readonly KindMetrics[]
  readonly now: {
    readonly lastRun: { readonly runAt: string; readonly result: string } | null
    readonly tasks: readonly {
      readonly kind: string
      readonly open: number
      readonly unassigned: number
      readonly stillMatchingAfterClose: number | null
      readonly lastCompletedAt: string | null
    }[]
    readonly byAssignee: readonly {
      readonly staffId: string
      readonly displayName: string | null
      readonly isCurrentUser: boolean
      readonly tasks: readonly { readonly kind: string; readonly open: number }[]
    }[]
    readonly enrollmentsToCheck: { readonly count: number; readonly lastCompletedAt: string } | null
  }
}

type Obj = Record<string, unknown>
const bad = (what: string): never => {
  throw new UnexpectedResponseError(`継続管理の集計の応答の形が違います（${what}）`)
}
const obj = (v: unknown, what: string): Obj => (typeof v === 'object' && v !== null && !Array.isArray(v) ? (v as Obj) : bad(what))
const str = (v: unknown, what: string): string => (typeof v === 'string' ? v : bad(what))
const num = (v: unknown, what: string): number => (typeof v === 'number' ? v : bad(what))
const arr = (v: unknown, what: string): readonly unknown[] => (Array.isArray(v) ? v : bad(what))
const bool = (v: unknown, what: string): boolean => (typeof v === 'boolean' ? v : bad(what))
/** null か値。項目がないのは形の違い（null と読まない）。 */
const nullable = <T>(v: unknown, what: string, read: (x: unknown) => T): T | null => (v === null ? null : v === undefined ? bad(what) : read(v))
const numN = (v: unknown, what: string) => nullable(v, what, (x) => num(x, what))
const strN = (v: unknown, what: string) => nullable(v, what, (x) => str(x, what))

function stats(v: unknown, what: string): DayStats {
  const o = obj(v, what)
  return { count: num(o.count, `${what}.count`), median: numN(o.median, `${what}.median`), max: numN(o.max, `${what}.max`) }
}
const statsWithNone = (v: unknown, what: string): DayStatsWithNone => ({ ...stats(v, what), none: num(obj(v, what).none, `${what}.none`) })

function values(v: unknown): ConditionValues {
  const o = obj(v, 'values')
  return {
    overdueDays: numN(o.overdueDays, 'overdueDays'),
    sinceLastVisitDays: numN(o.sinceLastVisitDays, 'sinceLastVisitDays'),
    labOverdueDays: numN(o.labOverdueDays, 'labOverdueDays'),
    nextVisitOverdueDays: numN(o.nextVisitOverdueDays, 'nextVisitOverdueDays'),
    earlyWindowDays: numN(o.earlyWindowDays, 'earlyWindowDays'),
    repickAfterCloseDays: numN(o.repickAfterCloseDays, 'repickAfterCloseDays'),
    visitClasses: arr(o.visitClasses, 'visitClasses').map((x) => str(x, 'visitClass')),
    failsafeSettingKeys: arr(o.failsafeSettingKeys, 'failsafeSettingKeys').map((x) => str(x, 'failsafeSettingKey')),
  }
}

function row(v: unknown): ConditionRow {
  const o = obj(v, 'conditionRow')
  return { runAt: str(o.runAt, 'runAt'), asOfDate: str(o.asOfDate, 'asOfDate'), values: values(o.values) }
}

export function parseMetrics(v: unknown): Metrics {
  const o = obj(v, 'metrics')
  const period = obj(o.period, 'period')
  const e = obj(o.enrollments, 'enrollments')
  const ended = obj(e.ended, 'ended')
  const runs = obj(o.runs, 'runs')
  const c = obj(o.conditions, 'conditions')
  const now = obj(o.now, 'now')
  return {
    period: { from: str(period.from, 'from'), to: str(period.to, 'to'), endsToday: bool(period.endsToday, 'endsToday') },
    computedAt: str(o.computedAt, 'computedAt'),
    enrollments: {
      activeAtEnd: num(e.activeAtEnd, 'activeAtEnd'),
      started: num(e.started, 'started'),
      ended: {
        total: num(ended.total, 'ended.total'),
        byReason: arr(ended.byReason, 'byReason').map((x) => ({ reason: str(obj(x, 'r').reason, 'reason'), count: num(obj(x, 'r').count, 'count') })),
      },
      toCheckAtLastRun: nullable(e.toCheckAtLastRun, 'toCheckAtLastRun', (x) => ({ count: num(obj(x, 't').count, 'count'), asOfDate: str(obj(x, 't').asOfDate, 'asOfDate') })),
    },
    runs: {
      completed: num(runs.completed, 'runs.completed'),
      noCondition: num(runs.noCondition, 'noCondition'),
      sourceFailed: num(runs.sourceFailed, 'sourceFailed'),
      daysCompleted: num(runs.daysCompleted, 'daysCompleted'),
      lastRunAt: strN(runs.lastRunAt, 'lastRunAt'),
      lastCompletedAt: strN(runs.lastCompletedAt, 'lastCompletedAt'),
    },
    conditions: {
      before: nullable(c.before, 'before', row),
      changes: arr(c.changes, 'changes').map(row),
      atEnd: nullable(c.atEnd, 'atEnd', row),
    },
    tasks: arr(o.tasks, 'tasks').map((x) => {
      const k = obj(x, 'kindMetrics')
      const s = obj(k.search, 'search')
      const created = obj(k.created, 'created')
      const done = obj(k.done, 'done')
      const cancelled = obj(k.cancelled, 'cancelled')
      return {
        kind: str(k.kind, 'kind'),
        search: {
          completed: num(s.completed, 'search.completed'),
          daysCompleted: num(s.daysCompleted, 'search.daysCompleted'),
          settingUnreadable: num(s.settingUnreadable, 'settingUnreadable'),
          notInUse: num(s.notInUse, 'notInUse'),
          lastCompletedAt: strN(s.lastCompletedAt, 'search.lastCompletedAt'),
        },
        created: {
          total: num(created.total, 'created.total'),
          byConditions: arr(created.byConditions, 'byConditions').map((g) => ({
            conditions: arr(obj(g, 'g').conditions, 'conditions').map((z) => str(z, 'condition')),
            count: num(obj(g, 'g').count, 'count'),
          })),
        },
        openAtEnd: num(k.openAtEnd, 'openAtEnd'),
        neverAssignedAtEnd: num(k.neverAssignedAtEnd, 'neverAssignedAtEnd'),
        neverContactedAtEnd: num(k.neverContactedAtEnd, 'neverContactedAtEnd'),
        openAgeDays: stats(k.openAgeDays, 'openAgeDays'),
        done: {
          total: num(done.total, 'done.total'),
          byOutcome: arr(done.byOutcome, 'byOutcome').map((g) => ({ outcome: str(obj(g, 'g').outcome, 'outcome'), count: num(obj(g, 'g').count, 'count') })),
        },
        cancelled: {
          total: num(cancelled.total, 'cancelled.total'),
          byReason: arr(cancelled.byReason, 'byReason').map((g) => ({ reason: str(obj(g, 'g').reason, 'reason'), count: num(obj(g, 'g').count, 'count') })),
        },
        daysToFirstAssignment: statsWithNone(k.daysToFirstAssignment, 'daysToFirstAssignment'),
        daysToFirstContact: statsWithNone(k.daysToFirstContact, 'daysToFirstContact'),
        daysToClose: stats(k.daysToClose, 'daysToClose'),
      }
    }),
    now: {
      lastRun: nullable(now.lastRun, 'lastRun', (x) => ({ runAt: str(obj(x, 'l').runAt, 'runAt'), result: str(obj(x, 'l').result, 'result') })),
      tasks: arr(now.tasks, 'now.tasks').map((x) => {
        const t = obj(x, 'nowTask')
        return {
          kind: str(t.kind, 'kind'),
          open: num(t.open, 'open'),
          unassigned: num(t.unassigned, 'unassigned'),
          stillMatchingAfterClose: numN(t.stillMatchingAfterClose, 'stillMatchingAfterClose'),
          lastCompletedAt: strN(t.lastCompletedAt, 'lastCompletedAt'),
        }
      }),
      byAssignee: arr(now.byAssignee, 'byAssignee').map((x) => {
        const a = obj(x, 'assignee')
        return {
          staffId: str(a.staffId, 'staffId'),
          displayName: strN(a.displayName, 'displayName'),
          isCurrentUser: bool(a.isCurrentUser, 'isCurrentUser'),
          tasks: arr(a.tasks, 'assignee.tasks').map((t) => ({ kind: str(obj(t, 't').kind, 'kind'), open: num(obj(t, 't').open, 'open') })),
        }
      }),
      enrollmentsToCheck: nullable(now.enrollmentsToCheck, 'enrollmentsToCheck', (x) => ({
        count: num(obj(x, 'c').count, 'count'),
        lastCompletedAt: str(obj(x, 'c').lastCompletedAt, 'lastCompletedAt'),
      })),
    },
  }
}

/** 期間を省くと、サーバーが前の月にする。 */
export function fetchMetrics(period: { from: string; to: string } | null): Promise<ApiResult<Metrics>> {
  const query = period === null ? '' : `?from=${encodeURIComponent(period.from)}&to=${encodeURIComponent(period.to)}`
  return call('GET', `/api/care/metrics${query}`, parseMetrics)
}

/** 数から降りる先の指定。期間の数（metric）か、いまの数（now）。 */
export type Drill =
  | { readonly type: 'metric'; readonly metric: string; readonly kind: string; readonly from: string; readonly to: string; readonly breakdown: string | null; /** 集計に出ていた件数。 */ readonly count: number }
  | { readonly type: 'now'; readonly kind: string; readonly assignee: 'all' | 'none' | 'staff'; readonly staffId: string | null; readonly staffName: string | null; readonly count: number }

export type ListMetric = { readonly code: string; readonly kind: string; readonly breakdown: string | null; readonly from: string; readonly to: string }
export type DrillList = { readonly list: TaskList; readonly metric: ListMetric | null }

function parseDrillList(v: unknown): DrillList {
  const m = obj(v, 'list').metric
  return {
    list: parseList(v),
    metric: nullable(m, 'metric', (x) => {
      const o = obj(x, 'metric')
      return { code: str(o.code, 'metric.code'), kind: str(o.kind, 'metric.kind'), breakdown: strN(o.breakdown, 'metric.breakdown'), from: str(o.from, 'metric.from'), to: str(o.to, 'metric.to') }
    }),
  }
}

export function fetchDrill(d: Drill): Promise<ApiResult<DrillList>> {
  const q = new URLSearchParams()
  if (d.type === 'metric') {
    q.set('metric', d.metric)
    q.set('kind', d.kind)
    q.set('from', d.from)
    q.set('to', d.to)
    if (d.breakdown !== null) q.set('breakdown', d.breakdown)
  } else {
    q.set('state', 'open')
    q.set('kind', d.kind)
    if (d.assignee === 'none') q.set('assignee', 'none')
    if (d.assignee === 'staff' && d.staffId !== null) q.set('assignee', d.staffId)
  }
  return call('GET', `/api/care/tasks?${q.toString()}`, parseDrillList)
}

/** 応答が頼んだ絞り込みのものか。1つでも違えば、行を出さない（別の集合を「その数の一覧」として見せないため）。 */
export function matchesDrill(d: Drill, r: DrillList): boolean {
  if (d.type === 'metric') {
    const m = r.metric
    return m !== null && m.code === d.metric && m.kind === d.kind && m.breakdown === d.breakdown && m.from === d.from && m.to === d.to
  }
  return r.metric === null && r.list.items.every((row) => row.kind === d.kind && row.status === 'open')
}
