// 画面K9：継続管理の集計（docs/specs/care-metrics.md 14.3〜14.5・14.7）。施設全体の数だけを出し、患者は1人も出さない。開いても抽出を動かさない。
// 良い・悪いの色、目標の線、前の月との差、割合は置かない。注意の印は「探していない・読めない・確かめていない」にだけ使う（14.9）。
import { useContext, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError } from '../../patients/api'
import { PatientsEnvContext } from '../../patients/env'
import { Button, Mark, Notice, ScreenHead, ScreenSub, TextField } from '../../ui'
import { kindLabel, LAB_KIND, VISIT_KIND } from '../labFollowUp'
import { cancelReasonLabel, outcomeLabel, slashDate, tokyoDateTime, tokyoParts } from '../text'
import { endReasonLabel } from '../enrollment/enrollmentText'
import { fetchMetrics, type Drill, type KindMetrics, type Metrics } from './api'
import styles from './Metrics.module.css'
import { checkPeriod, monthFrom, type Errors, type Period } from './period'
import {
  allConditions,
  columnSearch,
  commonText,
  conditionLine,
  conditionName,
  conditionSetText,
  conditionsOfKind,
  createdZero,
  daysText,
  lastRunsText,
  nowNotice,
  openZero,
  rowDate,
  unreadableInPeriod,
  valueOf,
  type ColumnSearch,
} from './text'

/** K10 や対応候補へ降りて戻るまで、画面の中の値だけで持つもの（URL・保存領域に入れない）。 */
export type MetricsMemo = { readonly data: Metrics; /** 見出しに出ていた期間（読み込み中・失敗でも、選んだ期間を保つ）。 */ readonly period: Period; readonly scroll: { readonly left: number; readonly right: number }; readonly focusKey: string }

export type ListSection = 'still' | 'check' | 'limits'

type Props = {
  /** 戻ってきたときの前の内容。行き先の列から開いたときは null。 */
  memo: MetricsMemo | null
  onDrill: (drill: Drill, memo: MetricsMemo) => void
  onOpenList: (section: ListSection, memo: MetricsMemo) => void
}

type Failure = { readonly text: string }

const today = () => tokyoParts(new Date().toISOString())?.date ?? ''
const range = (p: Period) => `${slashDate(p.from)}〜${slashDate(p.to)}`
const noErrors: Errors = { from: null, to: null }

export function MetricsScreen({ memo, onDrill, onOpenList }: Props) {
  const env = useContext(PatientsEnvContext)
  const [data, setData] = useState<Metrics | null>(memo?.data ?? null)
  /** 左の区画（期間の数）を出してよいか。別の期間を頼んだら、前の期間の数は消す。 */
  /** 戻ったとき、前の数が選んでいた期間のものなら残して数え直す。違う期間なら消して読み直す。 */
  const memoShown = memo !== null && memo.data.period.from === memo.period.from && memo.data.period.to === memo.period.to
  const [leftShown, setLeftShown] = useState(memoShown)
  const [heading, setHeading] = useState<Period | null>(memo?.period ?? null)
  const [loading, setLoading] = useState<{ period: Period | null; keep: boolean } | null>({ period: memo?.period ?? null, keep: memoShown })
  const [failure, setFailure] = useState<Failure | null>(null)
  const [forbidden, setForbidden] = useState(false)
  const [form, setForm] = useState<{ from: string; to: string; errors: Errors } | null>(null)
  const readSeq = useRef(0)
  const left = useRef<HTMLElement>(null)
  const right = useRef<HTMLElement>(null)
  const root = useRef<HTMLElement>(null)
  /** 戻ったときのフォーカスの求め。1度当てたら空にする。 */
  const returned = useRef(memo)
  const previousButton = useRef<HTMLButtonElement>(null)
  const nextButton = useRef<HTMLButtonElement>(null)
  const periodButton = useRef<HTMLButtonElement>(null)
  const fromInput = useRef<HTMLInputElement>(null)
  const toInput = useRef<HTMLInputElement>(null)

  /** keep は同じ期間の数え直し（前の数を残す）。 */
  const load = (period: Period | null, keep: boolean) => {
    const mine = ++readSeq.current
    const before = data !== null && leftShown ? data : null
    setLoading({ period, keep })
    setFailure(null)
    if (period !== null) setHeading(period)
    if (!keep) setLeftShown(false)
    const failed = () => {
      setLoading(null)
      setFailure({
        text:
          keep && before !== null
            ? `数え直せませんでした。下は ${tokyoDateTime(before.computedAt)} に数えた数です。`
            : period === null
              ? '継続管理の数を集計できませんでした（0件なのではありません）。通信を確かめて、［数え直す］を押してください。'
              : `${range(period)} の数を集計できませんでした（0件なのではありません）。通信を確かめて、［数え直す］を押してください。`,
      })
    }
    fetchMetrics(period)
      .then((r) => {
        if (readSeq.current !== mine) return
        if (!r.ok) {
          if (r.problem.status === 400 && period !== null) {
            setLoading(null)
            const fromError = r.problem.errors.from ?? null
            const toError = r.problem.errors.to ?? (fromError === null ? '期間を確かめてください。' : null)
            setForm((f) => ({ from: f?.from ?? slashDate(period.from), to: f?.to ?? slashDate(period.to), errors: { from: fromError, to: toError } }))
            // 前に出していた数があれば、数と見出しの期間の両方を戻す（片方だけだと、別の期間の見出しの下に前の数が出る）。
            if (before !== null) {
              setHeading(before.period)
              setLeftShown(true)
            }
            return
          }
          failed()
          return
        }
        // 頼んだ期間と違う応答は出さない。
        if (period !== null && (r.value.period.from !== period.from || r.value.period.to !== period.to)) {
          failed()
          return
        }
        setLoading(null)
        setData(r.value)
        setLeftShown(true)
        setHeading(r.value.period)
      })
      .catch((e: unknown) => {
        if (readSeq.current !== mine) return
        if (e instanceof UnauthorizedError) env.onUnauthorized()
        else if (e instanceof ForbiddenError) {
          setLoading(null)
          setData(null)
          setForbidden(true)
          env.onForbidden()
        } else failed()
      })
  }

  const first = useRef(true)
  useEffect(() => {
    if (!first.current) return
    first.current = false
    load(returned.current?.period ?? null, memoShown)
  })

  // 戻ってきたら、スクロールの位置と、押した数のボタンへのフォーカスを戻す。
  useLayoutEffect(() => {
    const saved = returned.current
    if (saved === null) return
    if (left.current !== null) left.current.scrollTop = saved.scroll.left
    if (right.current !== null) right.current.scrollTop = saved.scroll.right
    root.current?.querySelector<HTMLElement>(`[data-key="${CSS.escape(saved.focusKey)}"]`)?.focus({ preventScroll: true })
  }, [])

  // 数え直して0件になり、ボタンがなくなったら、その行の見出しへ（ほかの所へ移っていたら動かさない。UI-7-6）。
  useLayoutEffect(() => {
    const saved = returned.current
    if (saved === null || loading !== null) return
    returned.current = null
    const active = document.activeElement
    if (active !== null && active !== document.body) return
    const row = saved.focusKey.split('|')[0] as string
    const target =
      root.current?.querySelector<HTMLElement>(`[data-key="${CSS.escape(saved.focusKey)}"]`) ?? root.current?.querySelector<HTMLElement>(`[data-row="${CSS.escape(row)}"]`)
    target?.focus({ preventScroll: true })
  }, [data, loading])

  const snapshot = (focusKey: string): MetricsMemo => ({
    data: data as Metrics,
    period: heading ?? (data as Metrics).period,
    scroll: { left: left.current?.scrollTop ?? 0, right: right.current?.scrollTop ?? 0 },
    focusKey,
  })

  const now = today()
  const previous = heading === null ? null : monthFrom(heading.from, -1, now)
  const next = heading === null ? null : monthFrom(heading.from, 1, now)
  const move = (p: Period, step: -1 | 1) => {
    returned.current = null
    setForm(null)
    load(p, false)
    // 端の月まで来ると押したボタンが押せなくなるので、反対の向きのボタンへ（UI-7-6）。
    if (monthFrom(p.from, step, now) === null) (step === 1 ? previousButton : nextButton).current?.focus()
  }
  const submit = () => {
    if (form === null) return
    const checked = checkPeriod(form.from, form.to, now)
    if ('errors' in checked) {
      setForm({ ...form, errors: checked.errors })
      ;(checked.errors.from !== null ? fromInput : toInput).current?.focus()
    } else {
      returned.current = null
      setForm({ ...form, errors: noErrors })
      load(checked.period, false)
    }
  }

  const status =
    loading === null
      ? null
      : loading.keep && data !== null
        ? `数え直しています…（下は ${tokyoDateTime(data.computedAt)} に数えた数です）`
        : loading.period === null
          ? '継続管理の数を集計しています…'
          : `${range(loading.period)} の数を集計しています…`
  const shownPeriod = data !== null && leftShown ? data.period : heading
  const endsToday = data !== null && leftShown && data.period.endsToday

  return (
    <section ref={root} className={styles.screen} aria-labelledby="care-metrics-title">
      <ScreenHead
        id="care-metrics-title"
        title="継続管理の集計"
        actions={
          <>
            {data !== null && leftShown && <ScreenSub>{tokyoDateTime(data.computedAt)} に数えた</ScreenSub>}
            <Button onClick={() => load(heading, data !== null && leftShown)}>数え直す</Button>
          </>
        }
      >
        <div className={styles.period} role="group" aria-label="集計の期間">
          <Button ref={previousButton} disabled={previous === null} onClick={() => previous !== null && move(previous, -1)}>
            前の月
          </Button>
          {shownPeriod !== null && <b>{range(shownPeriod)}</b>}
          {endsToday && <Mark kind="neutral">今日までの途中の数</Mark>}
          <Button ref={nextButton} disabled={next === null} onClick={() => next !== null && move(next, 1)}>
            次の月
          </Button>
          <Button
            ref={periodButton}
            onClick={() =>
              setForm((f) => (f === null ? { from: shownPeriod === null ? '' : slashDate(shownPeriod.from), to: shownPeriod === null ? '' : slashDate(shownPeriod.to), errors: noErrors } : null))
            }
          >
            期間を指定する
          </Button>
        </div>
      </ScreenHead>
      <div className={styles.content}>
        {form !== null && (
          <form
            className={styles.fields}
            noValidate
            onSubmit={(e) => {
              e.preventDefault()
              submit()
            }}
          >
            <TextField ref={fromInput} label="始まりの日" hint="例：2026/11/01" error={form.errors.from} value={form.from} onChange={(e) => setForm({ ...form, from: e.target.value })} />
            <TextField ref={toInput} label="終わりの日" hint="例：2026/11/30" error={form.errors.to} value={form.to} onChange={(e) => setForm({ ...form, to: e.target.value })} />
            <Button type="submit">この期間で集計する</Button>
            <Button
              variant="quiet"
              onClick={() => {
                setForm(null)
                periodButton.current?.focus()
              }}
            >
              やめる
            </Button>
          </form>
        )}
        {status !== null && <p role="status">{status}</p>}
        {failure !== null && <Notice kind="error">{failure.text}</Notice>}
        {forbidden && <Notice kind="error">この画面を使う権限がありません。必要なら管理者に頼んでください。</Notice>}
        {!forbidden && (
          <div className={styles.top}>
            <p>
              院内の手順の見直しに使う数です。個々の患者の判断や、職員の評価には使いません。どの数も<b>件数で、人数ではありません</b>（同じ患者を2回拾えば2件）。
            </p>
            <p>
              <b>抽出の条件を使っていても、拾えない患者・指示があります</b>（台帳に登録していない患者、院内の検査、別の用件の予約がある患者など）。
              {data !== null && (
                <button type="button" className={styles.link} data-key="limits" onClick={() => onOpenList('limits', snapshot('limits'))}>
                  いまの条件での説明を見る
                </button>
              )}
            </p>
          </div>
        )}
        {data !== null && (
          <div className={styles.grid}>
            <section ref={left} className={styles.pane} aria-label="選んだ期間の数" tabIndex={0}>
              {leftShown && <PeriodNumbers m={data} onDrill={(d, key) => onDrill(d, snapshot(key))} />}
            </section>
            <section ref={right} className={`${styles.pane} ${styles.now}`} aria-label="いまの数" tabIndex={0}>
              <NowNumbers m={data} onDrill={(d, key) => onDrill(d, snapshot(key))} onOpenList={(s, key) => onOpenList(s, snapshot(key))} />
            </section>
          </div>
        )}
      </div>
    </section>
  )
}

/** 1件以上の数は一覧へ降りるボタン。0件はただの文字。 */
function Count({ n, dataKey, label, onPress }: { n: number; dataKey: string; label: string; onPress: () => void }) {
  if (n === 0) return <span>0件</span>
  return (
    <button type="button" className={styles.link} data-key={dataKey} aria-label={`${label}${n}件の一覧を開く`} onClick={onPress}>
      {n}件
    </button>
  )
}

const RowHead = ({ id, children }: { id: string; children: ReactNode }) => (
  <th scope="row" data-row={id} tabIndex={-1}>
    {children}
  </th>
)

const Note = ({ children }: { children: ReactNode }) => <span className={styles.note}>{children}</span>

const median = (s: { median: number | null; max: number | null }) => (s.median === null || s.max === null ? '日数がない' : `中央値 ${s.median}日・最長 ${s.max}日`)

function PeriodNumbers({ m, onDrill }: { m: Metrics; onDrill: (d: Drill, key: string) => void }) {
  const searches = new Map<string, ColumnSearch>(m.tasks.map((k) => [k.kind, columnSearch(k, m)]))
  const span = `${slashDate(m.period.from)}〜${slashDate(m.period.to)}`
  const columns = m.tasks.length + 1

  const drill = (k: KindMetrics, metric: string, breakdown: string | null, count: number, row: string, what: string) => {
    const key = `${row}|${k.kind}|${breakdown ?? ''}`
    return (
      <Count
        n={count}
        dataKey={key}
        label={`${kindLabel(k.kind)}、${what}`}
        onPress={() => onDrill({ type: 'metric', metric, kind: k.kind, from: m.period.from, to: m.period.to, breakdown, count }, key)}
      />
    )
  }

  const byKind = (row: string, label: ReactNode, cell: (k: KindMetrics) => ReactNode) => (
    <tr>
      <RowHead id={row}>{label}</RowHead>
      {m.tasks.map((k) => (
        <td key={k.kind}>{cell(k)}</td>
      ))}
    </tr>
  )

  const group = (title: string, sub: string) => (
    <tr className={styles.group}>
      <th colSpan={columns} scope="colgroup">
        {title} <span className={styles.sub}>{sub}</span>
      </th>
    </tr>
  )

  /** 内訳（0件のものは1行にまとめる）。合計が0なら「0件」だけ。 */
  const breakdown = (k: KindMetrics, metric: 'done' | 'cancelled', row: string, total: number, rows: readonly { code: string; count: number }[], text: (c: string) => string, others: string) => {
    if (total === 0) return '0件'
    const zeros = rows.filter((r) => r.count === 0).length
    const title = metric === 'done' ? '対応済み' : '取り消した作業'
    return (
      <ul className={styles.break}>
        {rows
          .filter((r) => r.count > 0)
          .map((r) => (
            <li key={r.code}>
              <span>{text(r.code)}</span>
              {drill(k, metric, r.code, r.count, row, `${title}（${text(r.code)}）`)}
            </li>
          ))}
        {zeros > 0 && (
          <li>
            <span>
              {others}（{zeros}つ）
            </span>
            <span>0件</span>
          </li>
        )}
        <li>
          <b>合計</b>
          {drill(k, metric, null, total, row, title)}
        </li>
      </ul>
    )
  }

  const days = (s: KindMetrics['daysToFirstContact'], missing: string) => {
    if (s.count === 0) return s.none === 0 ? '対応済みの作業がない' : `日数がない。${missing}：${s.none}件`
    return (
      <>
        {median(s)}
        <Note>
          {s.count}件の日数。{missing}：{s.none}件
        </Note>
      </>
    )
  }

  const toCheck = m.enrollments.toCheckAtLastRun
  const ended = m.enrollments.ended
  const changes = m.conditions.changes
  const moves = [...(m.conditions.before === null ? [] : [m.conditions.before]), ...changes]

  return (
    <>
      <table className={styles.table}>
        <caption className="visually-hidden">選んだ期間（{span}）の作業の数</caption>
        <thead>
          <tr>
            <th className={styles.labelColumn} scope="col">
              <b>選んだ期間の数</b>
            </th>
            {m.tasks.map((k) => {
              const s = searches.get(k.kind) as ColumnSearch
              return (
                <th key={k.kind} scope="col" className={k.kind === VISIT_KIND ? styles.visitColumn : undefined}>
                  <span className={styles.kindName}>{kindLabel(k.kind)}</span>
                  {s.mark !== null && <Mark kind="caution">{s.mark}</Mark>}
                  {s.lines.map((line) => (
                    <Note key={line}>{line}</Note>
                  ))}
                </th>
              )
            })}
          </tr>
        </thead>
        <tbody>
          {byKind('conditions', '使っていた条件', (k) => (
            <div className={styles.lines}>
              {changes.length === 0 ? (
                <span>この期間に抽出を終えていないので、分かりません</span>
              ) : (
                conditionsOfKind(k.kind).map((d) => {
                  const line = conditionLine(changes, d)
                  return (
                    <div key={line.code}>
                      <span>{line.text}</span>
                      {line.span !== null && (
                        <>
                          {' '}
                          <Mark kind="caution">設定が読めない間があった</Mark>
                          <div>{line.span}</div>
                        </>
                      )}
                    </div>
                  )
                })
              )}
            </div>
          ))}
          {group('この期間にしたこと', span)}
          {byKind('created', '拾った作業', (k) => {
            const search = searches.get(k.kind) as ColumnSearch
            const zero = createdZero(k, search)
            return (
              <>
                {k.created.total === 0 ? zero.main : drill(k, 'created', null, k.created.total, 'created', '拾った作業')}
                {unreadableInPeriod(changes, k.kind) && (
                  <>
                    {' '}
                    <Mark kind="caution">設定が読めない間があった</Mark>
                  </>
                )}
                {k.created.total === 0 && zero.note !== null && <Note>{zero.note}</Note>}
                {k.kind !== LAB_KIND && k.created.byConditions.length > 0 && (
                  <ul className={styles.break}>
                    {k.created.byConditions.map((g) => {
                      const code = g.conditions.join(',')
                      return (
                        <li key={code}>
                          <span>{conditionSetText(g.conditions)}</span>
                          {drill(k, 'created', code, g.count, 'created', `拾った作業（${conditionSetText(g.conditions)}）`)}
                        </li>
                      )
                    })}
                  </ul>
                )}
              </>
            )
          })}
          {byKind(
            'done',
            <>
              対応済みにした作業<Note>受診した人数ではありません</Note>
            </>,
            (k) => breakdown(k, 'done', 'done', k.done.total, k.done.byOutcome.map((o) => ({ code: o.outcome, count: o.count })), outcomeLabel, 'ほかの閉じ方'),
          )}
          {group('期間の終わりに残っていた作業', m.period.endsToday ? `${tokyoDateTime(m.computedAt)} の時点（期間はまだ終わっていません）` : `${slashDate(m.period.to)} が終わった時点（いまの数ではありません）`)}
          {byKind('open', '開いていた作業', (k) => {
            const zero = openZero(k, searches.get(k.kind) as ColumnSearch, m)
            return k.openAtEnd === 0 ? (
              <>
                {zero.main}
                {zero.note !== null && <Note>{zero.note}</Note>}
              </>
            ) : (
              <>
                {drill(k, 'open_at_end', null, k.openAtEnd, 'open', '期間の終わりに開いていた作業')}
                <Note>
                  作ってから：{median(k.openAgeDays)}
                </Note>
              </>
            )
          })}
          {byKind('unassigned', 'うち、一度も担当を決めていない', (k) => drill(k, 'never_assigned_at_end', null, k.neverAssignedAtEnd, 'unassigned', '期間の終わりに一度も担当を決めていない作業'))}
          {byKind('uncontacted', 'うち、一度も連絡を試みていない', (k) => drill(k, 'never_contacted_at_end', null, k.neverContactedAtEnd, 'uncontacted', '期間の終わりに一度も連絡を試みていない作業'))}
          {group('対応済みにするまでの日数', 'この期間に対応済みにした作業だけ。開いたままの作業は入っていません')}
          {byKind('toAssign', '担当を決めるまで', (k) => days(k.daysToFirstAssignment, '決めないまま閉じた作業'))}
          {byKind(
            'toContact',
            <>
              最初に連絡を試みるまで<Note>つながったとは限りません</Note>
            </>,
            (k) => days(k.daysToFirstContact, '連絡の記録がないまま閉じた作業'),
          )}
          {byKind('toClose', '閉じるまで', (k) =>
            k.daysToClose.count === 0 ? (
              '対応済みの作業がない'
            ) : (
              <>
                {median(k.daysToClose)}
                <Note>{k.daysToClose.count}件の日数</Note>
              </>
            ),
          )}
          {group('取り消した作業', `${span}。日数には入れていません`)}
          {byKind('cancelled', '取り消した作業', (k) =>
            breakdown(k, 'cancelled', 'cancelled', k.cancelled.total, k.cancelled.byReason.map((r) => ({ code: r.reason, count: r.count })), cancelReasonLabel, 'ほかの理由'),
          )}
        </tbody>
      </table>
      <div className={styles.ledger}>
        <h3>台帳（登録の件数。種類によらない）</h3>
        <ul>
          <li>期間の終わりに有効な登録：{m.enrollments.activeAtEnd}件</li>
          <li>この期間に登録した：{m.enrollments.started}件</li>
          <li>
            この期間に終えた：{ended.total}件（{ended.byReason.map((r) => `${endReasonLabel(r.reason)} ${r.count}件`).join('、')}）
          </li>
          <li>要確認：{toCheck === null ? 'まだ確かめていない' : `${toCheck.count}件（${slashDate(toCheck.asOfDate)} の抽出で確かめた数。いまの数は右）`}</li>
        </ul>
        {m.enrollments.activeAtEnd === 0 && m.enrollments.started === 0 && ended.total === 0 && <p>台帳に登録した患者がいないので、何も拾いません。</p>}
        <h3>抽出</h3>
        <p>
          条件を使って終えた抽出：{m.runs.completed}回・{m.runs.daysCompleted}日。条件を1つも使っていない抽出：{m.runs.noCondition}回。連携元を読めなかった抽出：{m.runs.sourceFailed}回。
        </p>
        <p>{lastRunsText(m.runs)}</p>
        <h3>条件の値の移り変わり（設定を変えた日ではなく、その値で最初に抽出した日）</h3>
        {moves.length === 0 ? (
          <p>この期間に抽出を終えていないので、分かりません。</p>
        ) : (
          <table className={styles.table}>
            <thead>
              <tr>
                <th scope="col">いつの抽出から</th>
                {allConditions.map((d) => (
                  <th key={d.code} scope="col">
                    {conditionName(d.code)}
                  </th>
                ))}
                <th scope="col">共通の値</th>
              </tr>
            </thead>
            <tbody>
              {moves.map((row, i) => {
                const prior = i === 0 ? null : (moves[i - 1] as (typeof moves)[number])
                const isBefore = m.conditions.before !== null && i === 0
                const isFirst = changes[0] === row
                const common = commonText(row.values)
                return (
                  <tr key={`${row.runAt}:${i}`}>
                    <td>
                      {isBefore ? `期間の前の最後（${slashDate(row.asOfDate)}）` : `${rowDate(row, changes)}${isFirst ? '（期間の最初の抽出）' : ''}`}
                    </td>
                    {allConditions.map((d) => {
                      const value = valueOf(row.values, d)
                      const changed = prior !== null && valueOf(prior.values, d) !== value
                      return <td key={d.code}>{changed ? <b>{daysText(value)}</b> : daysText(value)}</td>
                    })}
                    <td>{prior !== null && commonText(prior.values) === common ? '同じ' : common}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        )}
      </div>
    </>
  )
}

function NowNumbers({ m, onDrill, onOpenList }: { m: Metrics; onDrill: (d: Drill, key: string) => void; onOpenList: (s: ListSection, key: string) => void }) {
  const notice = nowNotice(m.now)
  const check = m.now.enrollmentsToCheck

  const nowDrill = (kind: string, assignee: 'all' | 'none' | 'staff', staffId: string | null, staffName: string | null, count: number, row: string, what: string) => {
    const key = `${row}|${kind}|${staffId ?? ''}`
    return (
      <Count n={count} dataKey={key} label={`${kindLabel(kind)}、${what}`} onPress={() => onDrill({ type: 'now', kind, assignee, staffId, staffName, count }, key)} />
    )
  }

  const openRow = (row: string, label: string, spoken: string, assignee: 'all' | 'none', pick: (t: Metrics['now']['tasks'][number]) => number) => (
    <tr>
      <RowHead id={row}>{label}</RowHead>
      {m.now.tasks.map((t) => (
        <td key={t.kind}>
          {nowDrill(t.kind, assignee, null, null, pick(t), row, spoken)}
          {pick(t) === 0 && t.lastCompletedAt === null && <Note>一度も探していない</Note>}
        </td>
      ))}
    </tr>
  )

  const unchecked = <Mark kind="caution">まだ確かめていない</Mark>

  return (
    <>
      <h2>
        いまの数 <span className={styles.sub}>{tokyoDateTime(m.computedAt)}。選んだ期間によらない</span>
      </h2>
      {notice !== null && (
        <div className={styles.nowNotice}>
          <Notice kind="warning">{notice}</Notice>
        </div>
      )}
      <table className={styles.table}>
        <thead>
          <tr>
            <th className={styles.nowColumn} />
            {m.now.tasks.map((t) => (
              <th key={t.kind} scope="col">
                <b>{kindLabel(t.kind)}</b>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {openRow('now-open', '開いている作業', 'いま開いている作業', 'all', (t) => t.open)}
          {openRow('now-unassigned', 'うち、担当なし・担当が無効', 'いま開いている作業のうち、担当なし・担当が無効', 'none', (t) => t.unassigned)}
          <tr>
            <RowHead id="now-still">閉じた後も残っている患者</RowHead>
            {m.now.tasks.map((t) => (
              <td key={t.kind}>
                {t.stillMatchingAfterClose === null ? (
                  unchecked
                ) : (
                  <>
                    <Count
                      n={t.stillMatchingAfterClose}
                      dataKey={`now-still|${t.kind}|`}
                      label={`${kindLabel(t.kind)}、閉じた後も残っている患者`}
                      onPress={() => onOpenList('still', `now-still|${t.kind}|`)}
                    />
                    {t.lastCompletedAt !== null && <Note>{tokyoDateTime(t.lastCompletedAt)} の抽出</Note>}
                  </>
                )}
              </td>
            ))}
          </tr>
          <tr>
            <RowHead id="now-check">台帳の要確認</RowHead>
            <td colSpan={m.now.tasks.length}>
              {check === null ? (
                unchecked
              ) : (
                <>
                  <Count n={check.count} dataKey="now-check||" label="台帳の要確認" onPress={() => onOpenList('check', 'now-check||')} />
                  <Note>{tokyoDateTime(check.lastCompletedAt)} の抽出</Note>
                </>
              )}
            </td>
          </tr>
        </tbody>
      </table>
      <h3>担当ごとの開いている作業（氏名の順）</h3>
      {m.now.byAssignee.length === 0 ? (
        <p>担当が決まっている作業はありません。</p>
      ) : (
        <table className={`${styles.table} ${styles.counts}`}>
          <thead>
            <tr>
              <th scope="col" className={styles.nowColumn}>
                担当
              </th>
              {m.now.tasks.map((t) => (
                <th key={t.kind} scope="col">
                  {kindLabel(t.kind)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {m.now.byAssignee.map((a) => {
              const name = a.displayName ?? '不明な職員（この医療機関にいない）'
              const row = `staff-${a.staffId}`
              return (
                <tr key={a.staffId}>
                  <RowHead id={row}>{name}</RowHead>
                  {m.now.tasks.map((t) => (
                    <td key={t.kind}>{nowDrill(t.kind, 'staff', a.staffId, a.displayName, a.tasks.find((x) => x.kind === t.kind)?.open ?? 0, row, `担当 ${name} のいま開いている作業`)}</td>
                  ))}
                </tr>
              )
            })}
          </tbody>
        </table>
      )}
    </>
  )
}
