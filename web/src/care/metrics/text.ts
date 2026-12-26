// 継続管理の集計（K9）と、集計から開いた一覧（K10）の文（docs/specs/care-metrics.md 14.3〜14.6）。画面の部品を持たない。
// 0件の読み違え（探していない・読めない・確かめていないのに「漏れがない」と読む）を防ぐ文を、ここで1か所に決める。
import { kindLabel } from '../labFollowUp'
import { cancelReasonLabel, outcomeLabel, slashDate, tokyoDateTime, tokyoParts } from '../text'
import type { ConditionRow, ConditionValues, Drill, KindMetrics, Metrics } from './api'

const conditionNames: Readonly<Record<string, string>> = {
  appointment_overdue: '予定の超過',
  since_last_visit: '最終受診からの期間',
  lab_order_without_result: '検査の結果なし',
  next_visit_unbooked: '次回の目安',
}
export const conditionName = (code: string): string => (Object.hasOwn(conditionNames, code) ? (conditionNames[code] as string) : `不明な条件（${code}）`)

/** 条件の組の言葉（1つなら「…だけ」）。 */
export const conditionSetText = (codes: readonly string[]): string => (codes.length === 1 ? `${conditionName(codes[0] as string)}だけ` : codes.map(conditionName).join('と'))

type ConditionField = 'overdueDays' | 'sinceLastVisitDays' | 'labOverdueDays' | 'nextVisitOverdueDays'
export type ConditionDef = { readonly code: string; readonly field: ConditionField; readonly key: string }

const definitions: Readonly<Record<string, ConditionDef>> = {
  appointment_overdue: { code: 'appointment_overdue', field: 'overdueDays', key: 'care.extraction.overdue_days' },
  since_last_visit: { code: 'since_last_visit', field: 'sinceLastVisitDays', key: 'care.extraction.since_last_visit_days' },
  lab_order_without_result: { code: 'lab_order_without_result', field: 'labOverdueDays', key: 'care.extraction.lab_overdue_days' },
  next_visit_unbooked: { code: 'next_visit_unbooked', field: 'nextVisitOverdueDays', key: 'care.extraction.next_visit_overdue_days' },
}

export const conditionsOfKind = (kind: string): readonly ConditionDef[] =>
  (kind === 'missed_lab_follow_up' ? ['lab_order_without_result'] : ['appointment_overdue', 'since_last_visit', 'next_visit_unbooked']).map((c) => definitions[c] as ConditionDef)

export const allConditions: readonly ConditionDef[] = ['appointment_overdue', 'since_last_visit', 'next_visit_unbooked', 'lab_order_without_result'].map(
  (c) => definitions[c] as ConditionDef,
)

/** 1つの実行の、1つの条件の値。null は「設定が読めない」で使えなかった。'off' は使っていない（この2つを混ぜない）。 */
export type DaysValue = number | 'off' | 'unreadable'
export const valueOf = (v: ConditionValues, d: ConditionDef): DaysValue => v[d.field] ?? (v.failsafeSettingKeys.includes(d.key) ? 'unreadable' : 'off')
export const daysText = (v: DaysValue): string => (v === 'off' ? '使っていない' : v === 'unreadable' ? '設定が読めない' : `${v}日`)

/** 行の日付。同じ日の行が2つ以上あるときは時刻を添える（始まりと終わりが同じ日付にならないように）。 */
export function rowDate(row: ConditionRow, changes: readonly ConditionRow[]): string {
  const same = changes.filter((r) => r.asOfDate === row.asOfDate).length >= 2
  const time = same ? tokyoParts(row.runAt)?.time : undefined
  return `${slashDate(row.asOfDate)}${time === undefined ? '' : ` ${time}`}`
}

/** 設定が読めなかった間（条件ごと）。始まりは読めない行、終わりは次にその条件が読めた行の前まで。 */
function unreadableSpans(changes: readonly ConditionRow[], d: ConditionDef): string[] {
  const spans: string[] = []
  let start: ConditionRow | null = null
  for (const row of changes) {
    const unreadable = valueOf(row.values, d) === 'unreadable'
    if (unreadable && start === null) start = row
    if (!unreadable && start !== null) {
      spans.push(`${rowDate(start, changes)} の抽出から、${rowDate(row, changes)} の前まで`)
      start = null
    }
  }
  if (start !== null) spans.push(`${rowDate(start, changes)} の抽出から、期間の終わりまで`)
  return spans
}

export type ConditionLine = { readonly code: string; readonly text: string; readonly span: string | null }

/** 「使っていた条件」の1つの条件の行。期間の値は changes（期間の最初の抽出を必ず含む）から作り、前の値（before）は使わない。 */
export function conditionLine(changes: readonly ConditionRow[], d: ConditionDef): ConditionLine {
  const name = conditionName(d.code)
  const seen: { value: DaysValue; row: ConditionRow }[] = []
  for (const row of changes) {
    const value = valueOf(row.values, d)
    if (value !== 'unreadable' && seen[seen.length - 1]?.value !== value) seen.push({ value, row })
  }
  const spans = unreadableSpans(changes, d)
  const first = seen[0]
  const last = seen[seen.length - 1]
  const text =
    first === undefined || last === undefined
      ? `${name}：設定が読めない`
      : seen.length === 1
        ? `${name}：${daysText(first.value)}`
        : seen.length === 2
          ? `${name}：${daysText(first.value)} → ${daysText(last.value)}（${rowDate(last.row, changes)} の抽出から）`
          : `${name}：${daysText(first.value)} → … → ${daysText(last.value)}（${seen.length - 1}回変わった。下の「条件の値の移り変わり」）`
  const span = spans.length === 0 ? null : `（${spans[0] as string}${spans.length > 1 ? `。ほかに${spans.length - 1}回。下の「条件の値の移り変わり」` : ''}）`
  return { code: d.code, text, span }
}

/** その種類の条件の設定が読めない値が、期間の実行にあったか。 */
export const unreadableInPeriod = (changes: readonly ConditionRow[], kind: string): boolean =>
  conditionsOfKind(kind).some((d) => changes.some((r) => valueOf(r.values, d) === 'unreadable'))

const classNames: Readonly<Record<string, string>> = { AMB: '外来（AMB）' }

/** 4つの条件のほかの、共通の値の文。 */
export function commonText(v: ConditionValues): string {
  const note = (key: string) => (v.failsafeSettingKeys.includes(key) ? '（設定が読めない）' : '')
  const days = (x: number | null) => (x === null ? '使っていない' : `${x}日`)
  return [
    `予定より早い受診を数える日数：${days(v.earlyWindowDays)}${note('care.extraction.early_window_days')}`,
    `対応済みにした後の拾い直し：${days(v.repickAfterCloseDays)}${note('care.extraction.repick_after_close_days')}`,
    `受診に数える区分：${v.visitClasses.map((c) => classNames[c] ?? c).join('、')}${note('care.visit_classes')}`,
  ].join('、')
}

export const periodDays = (from: string, to: string): number => Math.round((Date.parse(to) - Date.parse(from)) / 86400000) + 1

export type ColumnSearch = {
  /** all：期間の抽出ですべて探した。part：一部の日だけ。none：一度も探していない。 */
  readonly state: 'all' | 'part' | 'none'
  readonly mark: string | null
  readonly lines: readonly string[]
}

const tokyoDay = (iso: string) => tokyoParts(iso)?.date ?? iso.slice(0, 10)

/** 列の見出し（14.4）。 */
export function columnSearch(k: KindMetrics, m: Metrics): ColumnSearch {
  const s = k.search
  const days = periodDays(m.period.from, m.period.to)
  if (s.completed === 0) {
    const reasons = [
      m.runs.completed === 0 && m.runs.noCondition === 0 && m.runs.sourceFailed === 0 ? '抽出をしていない' : null,
      s.notInUse > 0 ? `条件を使っていない（${s.notInUse}回）` : null,
      s.settingUnreadable > 0 ? `条件の設定が読めない（${s.settingUnreadable}回）` : null,
      m.runs.sourceFailed > 0 ? `連携元を読めなかった（${m.runs.sourceFailed}回）` : null,
    ].filter((x): x is string => x !== null)
    return { state: 'none', mark: 'この期間は探していない', lines: [reasons.join('。')] }
  }
  const last = s.lastCompletedAt === null ? '分かりません' : slashDate(tokyoDay(s.lastCompletedAt))
  if (s.notInUse === 0 && s.settingUnreadable === 0) return { state: 'all', mark: null, lines: [`${days}日のうち${s.daysCompleted}日探した（${s.completed}回、最後 ${last}）`] }
  return {
    state: 'part',
    mark: '一部の日だけ探した',
    lines: [
      `${days}日のうち${s.daysCompleted}日（${s.completed}回、最後 ${last}）`,
      ...(s.notInUse > 0 ? [`ほかの${s.notInUse}回は条件を使っていない`] : []),
      ...(s.settingUnreadable > 0 ? [`ほかの${s.settingUnreadable}回は条件の設定が読めない`] : []),
    ],
  }
}

export type ZeroText = { readonly main: string; readonly note: string | null }

/** 「拾った作業」が0件のときの文。 */
export function createdZero(k: KindMetrics, search: ColumnSearch): ZeroText {
  if (search.state === 'none') return { main: '探していない', note: '0件（漏れがないことにはなりません）' }
  return { main: '0件', note: search.state === 'part' ? `探した${k.search.daysCompleted}日の中で0件` : null }
}

/** 期間の終わりの「開いていた作業」が0件のときの文。最後に探した日より後の漏れは、この0件に入っていない。 */
export function openZero(k: KindMetrics, search: ColumnSearch, m: Metrics): ZeroText {
  if (search.state === 'none') return { main: '0件', note: 'この期間は探していない' }
  const at = k.search.lastCompletedAt
  const last = at === null ? null : tokyoDay(at)
  return { main: '0件', note: last !== null && last < m.period.to ? `${slashDate(last)} の後は探していない` : null }
}

/** 「抽出」の行の、期間の最後の抽出の日時の文。 */
export function lastRunsText(runs: Metrics['runs']): string {
  const { lastRunAt, lastCompletedAt } = runs
  if (lastRunAt === null) return 'この期間は抽出をしていません。'
  if (lastCompletedAt === null) return `この期間の最後の抽出：${tokyoDateTime(lastRunAt)}。条件を使って終えた抽出はありません。`
  if (lastCompletedAt === lastRunAt) return `この期間の最後の抽出：${tokyoDateTime(lastRunAt)}。`
  return `この期間の最後の抽出：${tokyoDateTime(lastRunAt)}。条件を使って終えた最後の抽出：${tokyoDateTime(lastCompletedAt)}。`
}

const STILL = '「閉じた後も残っている患者」'
const CHECK = '「台帳の要確認」'

/** 「いまの数」の上の注意の知らせ（14.4）。出さないなら null。 */
export function nowNotice(now: Metrics['now']): string | null {
  const run = now.lastRun
  if (run === null) return 'まだ一度も抽出していません。'
  const at = Date.parse(run.runAt)
  const older = (x: string | null) => x !== null && Date.parse(x) < at
  const oldKinds = now.tasks.filter((t) => t.stillMatchingAfterClose !== null && older(t.lastCompletedAt))
  const oldCheck = now.enrollmentsToCheck !== null && older(now.enrollmentsToCheck.lastCompletedAt)
  const head = `最後の抽出（${tokyoDateTime(run.runAt)}）は`
  const reason =
    run.result === 'source_failed'
      ? '連携元を読めませんでした'
      : run.result === 'no_condition'
        ? '条件を1つも使っていません'
        : run.result === 'completed'
          ? null
          : `不明な結果（${run.result}）でした`
  if (oldKinds.length === 0 && !oldCheck) return reason === null ? null : `${head}${reason}。`
  const tail = '「開いている作業」にも入っていません。'
  if (reason === null && oldKinds.length === 1 && !oldCheck) {
    const kind = `「${kindLabel((oldKinds[0] as (typeof oldKinds)[number]).kind)}」`
    return `${head}${kind}を探していません。${kind}の${STILL}は、前の抽出の数です。その抽出の後に${kind}の条件に当たった患者は、${tail}`
  }
  const names = [oldKinds.length > 0 ? STILL : null, oldCheck ? CHECK : null].filter((x): x is string => x !== null).join('と')
  return `${head}${reason ?? '一部の条件を使っていません'}。${names}は、前の抽出の数です。その抽出の後に条件に当たった患者は、${tail}`
}

// ---- K10 ----

const metricTitles: Readonly<Record<string, string>> = {
  created: 'この期間に拾った作業',
  open_at_end: '期間の終わりに開いていた作業',
  never_assigned_at_end: '期間の終わりに、一度も担当を決めていなかった作業',
  never_contacted_at_end: '期間の終わりに、一度も連絡を試みていなかった作業',
  done: 'この期間に対応済みにした作業',
  cancelled: 'この期間に取り消した作業',
}

export const breakdownText = (metric: string, breakdown: string): string =>
  metric === 'created' ? conditionSetText(breakdown.split(',')) : metric === 'done' ? outcomeLabel(breakdown) : cancelReasonLabel(breakdown)

/** 何の数かの1行目（件数はいま読んだ行の数）。 */
export function drillTitle(d: Drill, count: number | null): string {
  const kind = kindLabel(d.kind)
  const tail = count === null ? '' : `　${count}件`
  if (d.type === 'metric') {
    const detail = d.breakdown === null ? '' : `（${breakdownText(d.metric, d.breakdown)}）`
    return `${kind}：${metricTitles[d.metric] ?? `不明な数（${d.metric}）`}${detail}${tail}`
  }
  const who = d.assignee === 'none' ? '（担当なし・担当が無効）' : d.assignee === 'staff' ? `（担当：${d.staffName ?? '不明な職員（この医療機関にいない）'}）` : ''
  return `${kind}：いま開いている作業${who}${tail}`
}

/** 2行目。today は日本時間の今日（YYYY-MM-DD）。 */
export function drillSubtitle(d: Drill, readAt: string, today: string): string {
  if (d.type === 'now') return `${tokyoDateTime(readAt)} に読んだ一覧です。選んだ期間によらない、いまの作業です。`
  const ongoing = d.to === today
  const range = `期間 ${slashDate(d.from)}〜${slashDate(d.to)}${ongoing ? '（今日までの途中）' : ''}。${tokyoDateTime(readAt)} に読んだ一覧です。`
  const end = `期間の終わり（${slashDate(d.to)}）より後に`
  const extra =
    d.metric === 'open_at_end'
      ? `${end}閉じた作業も入っています。`
      : d.metric === 'never_assigned_at_end'
        ? `${end}担当を決めた作業・閉じた作業も入っています。`
        : d.metric === 'never_contacted_at_end'
          ? `${end}連絡した作業・閉じた作業も入っています。`
          : ''
  return ongoing ? range : `${range}${extra}`
}
