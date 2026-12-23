// 画面K1：継続管理の対応候補の一覧（docs/specs/care-followup.md 12.4）。
// 開くと抽出してから、条件と一覧を読む（12.4 の1・2）。［一覧に戻る］・絞り込み・K8 の後は抽出せずに一覧だけを読む。
// 一覧の読みは「読んだ回」の印を持ち、最後に頼んだ読みの応答だけを当てる（遅れて届いた前の絞り込みの一覧を出さない。HZ-007）。
// 行には書き込みの操作を置かない（12.5）。経過日数で色を付けたり、点数・順位を出したりしない（REQ-805 の6、ADR-0007）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, Dialog, Mark, Notice, SelectField } from '../ui'
import {
  endEnrollment,
  fetchConditions,
  fetchTasks,
  runExtraction,
  type CarePatient,
  type CheckRow,
  type Conditions,
  type ListFilter,
  type PatientKey,
  type TaskList,
  type TaskRow,
} from './api'
import { kindLabel, LAB_KIND, labConditionOff, limitationLine, ownerText, resultsRemain, VISIT_KIND } from './labFollowUp'
import type { CareListCache } from './listCache'
import styles from './MissedLab.module.css'
import { TaskKind } from './parts'
import {
  appointmentStatusLabel,
  birthText,
  dateWithWeekday,
  genderLabel,
  kanaKey,
  outcomeLabel,
  resultLabel,
  slashDate,
  sourceStateText,
  staffText,
  tokyoDateTime,
  tokyoParts,
  UNKNOWN_SOURCE,
  unreadableText,
  patientIdText,
} from './text'

/** K2 を開くときに渡すもの。sameKana は一覧の中で判定した「同じ読みの患者」（null は判定していない）。 */
export type OpenTaskRequest = { taskId: string; kind: string | null; expectedKey: PatientKey | null; sameKana: boolean | null; name: string | null; /** 同じ患者のもう一方の作業へ替えたか（K2 から。替わったことを知らせる）。 */ switched?: boolean }

type Props = {
  /** 前に読んだ内容（mode が list のときだけ使う）。 */
  cache: CareListCache
  /** 読めた内容を枠に覚えさせる。 */
  onCache: (cache: CareListCache) => void
  /** extract：抽出してから読む（左の列・［抽出し直す］）。list：一覧だけを読む（［一覧に戻る］など）。 */
  mode: 'extract' | 'list'
  /** 前に開いた作業（その行にフォーカスを置く。12.3）。 */
  focusTaskId: string | null
  canManageEnrollment: boolean
  onOpenTask: (request: OpenTaskRequest) => void
}

type Extraction = { kind: 'running' } | { kind: 'done' } | { kind: 'notice'; message: string } | { kind: 'skipped' }
type Loaded = { kind: 'loading' } | { kind: 'ok'; list: TaskList } | { kind: 'failed' }

const filterNames: Record<ListFilter, string> = { unassigned: '担当なし・担当が無効', mine: '自分の作業', all: 'すべて', closed: '閉じた作業' }

/** 閉じた作業の期間の既定（直近30日。【推測】12.12）。 */
function closedFromDefault(): string {
  const p = tokyoParts(new Date(Date.now() - 30 * 86400000).toISOString())
  return p === null ? '' : p.date
}

export function CareListScreen({ cache, onCache, mode, focusTaskId, canManageEnrollment, onOpenTask }: Props) {
  const env = useContext(PatientsEnvContext)
  const back = mode === 'list' && cache.list !== null
  const [extraction, setExtraction] = useState<Extraction>(mode === 'extract' ? { kind: 'running' } : { kind: 'skipped' })
  const [conditions, setConditions] = useState<Conditions | 'failed' | null>(back ? cache.conditions : null)
  const [loaded, setLoaded] = useState<Loaded>(back && cache.list !== null ? { kind: 'ok', list: cache.list } : { kind: 'loading' })
  const [refreshing, setRefreshing] = useState(back)
  const [filter, setFilter] = useState<ListFilter>(mode === 'list' ? cache.filter : 'all')
  /** 作業の種類の絞り込み。読んだ一覧を画面の中で絞る（読み直すと「同じ読みの患者がいます」の判定から、もう一方の種類の行が抜ける。12.3、HZ-001）。 */
  const [kind, setKind] = useState(mode === 'list' ? cache.kind : 'all')
  const [closedFrom, setClosedFrom] = useState(() => cache.closedFrom ?? closedFromDefault())
  const [selected, setSelected] = useState<string | null>(focusTaskId)
  const [ending, setEnding] = useState<CheckRow | null>(null)
  const [notice, setNotice] = useState<{ kind: 'done' | 'error' | 'warning'; text: string } | null>(null)
  const readSeq = useRef(0)
  const limitsHeading = useRef<HTMLHeadingElement>(null)
  const rowRefs = useRef(new Map<string, HTMLTableRowElement>())
  const focusedOnce = useRef(false)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      else if (e instanceof ForbiddenError) env.onForbidden()
    },
    [env],
  )

  const kindNow = useRef(kind)
  /**
   * 条件と一覧を読む（抽出はしない）。前に描いた一覧を消すのは呼ぶ側（12.4 の状態の表。前の行に操作できないように）。
   * ［一覧に戻る］の読み直しだけは、同じ絞り込みの前の一覧を出したまま読む（行から開く作業は、K2 でサーバーから読み直して患者を照らす）。
   */
  const read = useCallback(
    async (nextFilter: ListFilter, from: string) => {
      const mine = ++readSeq.current
      const [c, l] = await Promise.allSettled([fetchConditions(), fetchTasks(nextFilter, from)])
      if (readSeq.current !== mine) return
      setRefreshing(false)
      const readConditions = c.status === 'fulfilled' && c.value.ok ? c.value.value : null
      if (readConditions !== null) setConditions(readConditions)
      else {
        if (c.status === 'rejected') fail(c.reason)
        setConditions('failed')
      }
      const readList = l.status === 'fulfilled' && l.value.ok ? l.value.value : null
      if (readList !== null) setLoaded({ kind: 'ok', list: readList })
      else {
        if (l.status === 'rejected') fail(l.reason)
        setLoaded({ kind: 'failed' })
      }
      onCache({ filter: nextFilter, kind: kindNow.current, closedFrom: from, conditions: readConditions, list: readList })
    },
    [fail, onCache],
  )

  const chooseKind = (next: string) => {
    setKind(next)
    kindNow.current = next
    const known = loaded.kind === 'ok' ? loaded.list : null
    onCache({ filter, kind: next, closedFrom, conditions: conditions === 'failed' ? null : conditions, list: known })
  }

  /** 抽出する（結果の知らせだけを決める）。抽出中の表示にするのは呼ぶ側（最初の描画は抽出中の状態で始まる）。 */
  const extractStep = useCallback(
    (): Promise<void> =>
      runExtraction()
        .then((r): Extraction => (r.ok ? { kind: 'done' } : { kind: 'notice', message: extractionFailure(r.problem) }))
        .catch((e: unknown): Extraction => {
          fail(e)
          return { kind: 'notice', message: '抽出できたか分かりません（通信できませんでした）。下の一覧は前回の抽出の結果かもしれません。通信を確かめて［抽出し直す］を押してください。' }
        })
        .then((next) => setExtraction(next)),
    [fail],
  )

  const first = useRef(true)
  useEffect(() => {
    if (!first.current) return
    first.current = false
    const before = mode === 'extract' ? extractStep() : Promise.resolve()
    void before.then(() => read(filter, closedFrom))
  }, [mode, extractStep, read, filter, closedFrom])

  const extractAgain = () => {
    readSeq.current++ // 抽出の間に届いた前の読みを当てない
    setExtraction({ kind: 'running' })
    setLoaded({ kind: 'loading' })
    setRefreshing(false)
    setNotice(null)
    void extractStep().then(() => read(filter, closedFrom))
  }

  const readAgain = (nextFilter: ListFilter, from: string) => {
    setLoaded({ kind: 'loading' })
    setRefreshing(false)
    void read(nextFilter, from)
  }

  const choose = (next: ListFilter) => {
    setFilter(next)
    setNotice(null)
    readAgain(next, closedFrom)
  }

  const list = loaded.kind === 'ok' ? loaded.list : null

  // 前に開いた作業の行にフォーカスを置く（K2 を自動では開かない。12.3）。
  useLayoutEffect(() => {
    if (focusedOnce.current || list === null || focusTaskId === null) return
    const row = rowRefs.current.get(focusTaskId)
    if (row !== undefined) {
      focusedOnce.current = true
      row.focus()
    }
  }, [list, focusTaskId])

  // 同じ読みの患者（読んだ一覧の中だけで判定。台帳の外・閉じた作業の患者は見ない。12.4・12.12）
  const kanaCount = new Map<string, Set<string>>()
  for (const row of list?.items ?? []) {
    const k = row.patient.readable ? kanaKey(row.patient.kana) : null
    if (k === null || k === '') continue
    const set = kanaCount.get(k) ?? new Set<string>()
    set.add(row.patient.patientKey.value)
    kanaCount.set(k, set)
  }
  const sameKana = (p: CarePatient) => {
    const k = p.readable ? kanaKey(p.kana) : null
    return k !== null && (kanaCount.get(k)?.size ?? 0) > 1
  }

  const open = (row: TaskRow) =>
    onOpenTask({ taskId: row.taskId, kind: row.kind, expectedKey: row.patient.patientKey, sameKana: filter === 'closed' ? null : sameKana(row.patient), name: row.patient.name })

  /** 説明の全文へ移る。見出しを区画の上の端に寄せる（フォーカスだけだと見出しが下の端に出て、本文が隠れたままになる。V-15）。 */
  const showLimits = () => {
    limitsHeading.current?.focus({ preventScroll: true })
    limitsHeading.current?.scrollIntoView?.({ block: 'start' })
  }

  const status =
    extraction.kind === 'running'
      ? '抽出しています…（台帳の患者の記録を連携元から読んでいます）'
      : loaded.kind === 'loading'
        ? '一覧を読み込んでいます…'
        : refreshing
          ? '一覧を読み直しています…（下は前に読んだ一覧です）'
          : null
  const condList = conditions !== null && conditions !== 'failed' ? conditions : null
  const noneInUse = condList !== null && condList.conditions.length > 0 && condList.conditions.every((c) => !c.inUse)
  const failsafe = condList !== null && condList.conditions.some((c) => c.source === 'failsafe' && !c.inUse)
  const rows = (list?.items ?? []).filter((r) => kind === 'all' || r.kind === kind)
  const labOff = labConditionOff(condList)
  const kindSuffix = kind === 'all' ? '' : `、種類：${kindLabel(kind)}`
  const toCheck = list?.toCheck ?? []
  const still = list?.stillMatching ?? []
  const moveFocus = (index: number) => {
    const row = rows[Math.max(0, Math.min(rows.length - 1, index))]
    if (row !== undefined) rowRefs.current.get(row.taskId)?.focus()
  }

  return (
    <section aria-labelledby="care-list-title" className="care-list">
      <div className="care-head">
        <h1 id="care-list-title">継続管理 対応候補</h1>
        <p className="care-last-run">
          最後の抽出：{list?.lastRunAt == null ? 'まだありません' : tokyoDateTime(list.lastRunAt)}
          {list !== null && !list.ranToday && '（今日はまだ抽出していません）'}
          {list !== null && list.ranToday && '（今日）'}
        </p>
        <button type="button" onClick={extractAgain} disabled={extraction.kind === 'running'}>
          抽出し直す
        </button>
      </div>
      {status !== null && <p role="status">{status}</p>}
      {extraction.kind === 'notice' && <Notice kind="warning">{extraction.message}</Notice>}
      {notice !== null && <Notice kind={notice.kind}>{notice.text}</Notice>}

      <div className="care-conditions">
        {conditions === 'failed' && <Notice kind="error">抽出の条件を読み込めませんでした。［抽出し直す］を押してください（条件がないのではありません）。</Notice>}
        {condList === null && <h2>抽出の条件</h2>}
        {condList !== null && (
          <>
            <div className={styles.conditions}>
            <h2>抽出の条件</h2>
            <ul>
              {condList.conditions.map((c, i) => {
                const text = c.name !== null && !c.text.startsWith(c.name) ? `${c.name}：${c.text}` : c.text
                return c.source === 'failsafe' && !c.inUse ? (
                  <li key={i}>
                    <Notice kind="warning">{text}</Notice>
                  </li>
                ) : (
                  <li key={i}>{text}</li>
                )
              })}
            </ul>
            </div>
            <p className={styles.line}>
              <span>{limitationLine(condList)}</span>{' '}
              <button type="button" className="link-button" onClick={showLimits}>
                説明を見る（{condList.limitations.length}件）
              </button>
            </p>
            {!condList.sourceConfigured && <Notice kind="warning">連携元が設定されていないため、抽出できません。管理者に連携元の設定を頼んでください。</Notice>}
          </>
        )}
      </div>

      {list !== null && (
        <p className="care-other-counts">
          別の欄：
          <span>台帳の要確認 {toCheck.length}件</span>
          {toCheck.length > 0 && <span className="tag">確かめが要ります</span>}{' '}
          <a href="#care-to-check">見る</a>
          {'　'}
          <span>閉じた後も条件に当たり続けている患者 {still.length}件</span>
          {still.length > 0 && <span className="tag">確かめが要ります</span>}{' '}
          <a href="#care-still-matching">見る</a>
        </p>
      )}

      <div className="care-filters" role="group" aria-label="絞り込み">
        {(['unassigned', 'mine', 'all'] as const).map((f) => (
          <span key={f} className="care-filter">
            <button type="button" aria-pressed={filter === f} onClick={() => choose(f)}>
              {filterNames[f]}
            </button>
            {list?.counts != null && <span className="care-filter-count">{f === 'all' ? list.counts.all : f === 'mine' ? list.counts.mine : list.counts.unassigned}件</span>}
          </span>
        ))}
        <span className={styles.kindFilter}>
          <span aria-hidden="true">種類</span>
          <SelectField label="種類" labelHidden value={kind} onChange={(e) => chooseKind(e.target.value)}>
            <option value="all">すべて</option>
            {[VISIT_KIND, LAB_KIND].map((k) => (
              <option key={k} value={k}>
                {kindLabel(k)}
              </option>
            ))}
          </SelectField>
          {kind !== 'all' && filter !== 'closed' && <span className={styles.sub}>件数は、すべての種類の数です</span>}
        </span>
        <span className="spacer" />
        <span className="care-filter">
          <button type="button" aria-pressed={filter === 'closed'} onClick={() => choose('closed')}>
            {filterNames.closed}
          </button>
          {filter === 'closed' && (
            <label>
              閉じた日：
              <input
                type="date"
                value={closedFrom}
                onChange={(e) => {
                  setClosedFrom(e.target.value)
                  readAgain('closed', e.target.value)
                }}
              />
              から
            </label>
          )}
        </span>
      </div>

      {loaded.kind === 'failed' && <Notice kind="error">一覧を読み込めませんでした。通信を確かめて［抽出し直す］を押してください（作業がないのではありません）。</Notice>}
      {list !== null &&
        filter !== 'closed' &&
        rows.length === 0 &&
        (noneInUse ? (
          <Notice kind="warning">
            {failsafe ? '設定が読めないため、何も拾っていません。設定を確かめてください。' : '抽出の条件が設定されていないので、何も拾っていません。条件は医療機関の設定で決めます。'}
          </Notice>
        ) : (
          <p>開いている作業はありません（絞り込み：{filterNames[filter]}{kindSuffix}）。</p>
        ))}
      {list !== null && filter === 'closed' && rows.length === 0 && <p>閉じた作業はありません（{slashDate(closedFrom)} から{kindSuffix}）。</p>}
      {list !== null && rows.length > 0 && (
        <div className="table-scroll">
          <table className={`care-table ${styles.table}`}>
            <caption className="visually-hidden">
              {filter === 'closed' ? '閉じた作業' : `開いている作業（絞り込み：${filterNames[filter]}${kindSuffix}）`}。↑↓で行を移り、Enter で作業を開きます
            </caption>
            <thead>
              <tr>
                <th scope="col" className={styles.colPatient}>患者</th>
                <th scope="col" className={styles.colReason}>種類と拾った理由</th>
                <th scope="col" className={styles.colDate}>最終受診日</th>
                <th scope="col" className={styles.colDate}>最後の予定</th>
                <th scope="col" className={styles.colWho}>担当</th>
                <th scope="col" className={styles.colContact}>連絡</th>
                <th scope="col">{filter === 'closed' ? '閉じた内容' : '抽出の後の印'}</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((row, index) => (
                <tr
                  key={row.taskId}
                  ref={(el) => {
                    if (el === null) rowRefs.current.delete(row.taskId)
                    else rowRefs.current.set(row.taskId, el)
                  }}
                  tabIndex={0}
                  className={selected === row.taskId ? 'selectable-row selected-row' : 'selectable-row'}
                  aria-selected={selected === row.taskId}
                  onFocus={() => setSelected(row.taskId)}
                  onClick={() => setSelected(row.taskId)}
                  onKeyDown={(e) => {
                    if (e.target !== e.currentTarget) return
                    if (e.key === 'Enter') {
                      e.preventDefault()
                      open(row)
                    } else if (e.key === 'ArrowDown') {
                      e.preventDefault()
                      moveFocus(index + 1)
                    } else if (e.key === 'ArrowUp') {
                      e.preventDefault()
                      moveFocus(index - 1)
                    }
                  }}
                >
                  <td className="care-col-patient">
                    <PatientCell patient={row.patient} sameKana={filter !== 'closed' && sameKana(row.patient)} onOpen={() => open(row)} />
                    {row.otherOpenTasks.length > 0 && (
                      <div className={styles.sub}>
                        ほかに開いている作業：
                        {row.otherOpenTasks.map((t) => (
                          <span key={t.taskId}>
                            <strong>{kindLabel(t.kind)}</strong>（{ownerText(t)}）
                          </span>
                        ))}
                      </div>
                    )}
                  </td>
                  <td className="care-col-reason">
                    <TaskKind kind={row.kind} />
                    {row.triggers.map((t, i) => (
                      <div key={i} className={styles.sub}>
                        <BreakBeforeParen text={t} />
                      </div>
                    ))}
                  </td>
                  <td>
                    {!row.patient.readable ? (
                      UNKNOWN_SOURCE
                    ) : row.lastVisitDate === null ? (
                      <NoneWithinLookback text="受診なし" />
                    ) : (
                      <span className="care-nowrap">{slashDate(row.lastVisitDate)}</span>
                    )}
                  </td>
                  <td>
                    {!row.patient.readable ? (
                      UNKNOWN_SOURCE
                    ) : row.lastAppointment === null ? (
                      <NoneWithinLookback text="予定なし" />
                    ) : (
                      <>
                        <DateThenWeekday iso={row.lastAppointment.date} />{' '}
                        <span className={styles.whole}>{appointmentStatusLabel(row.lastAppointment.status)}</span>
                        {row.lastAppointment.fulfilledWithoutVisit && <div>受診済みの予定だが、受診の記録がない</div>}
                      </>
                    )}
                  </td>
                  <td>{row.assignee === null ? '担当なし' : row.assignee.valid ? staffText(row.assignee) : `${staffText(row.assignee)}（無効：作業を扱えない職員）`}</td>
                  <td>{row.contactCount === 0 ? 'なし' : `${row.contactCount}回・最後：${resultLabel(row.lastContactResult)}`}</td>
                  <td className="care-col-mark">
                    {filter === 'closed'
                      ? row.status === 'cancelled'
                        ? `取消（${row.closedAt === null ? '' : slashDate(tokyoParts(row.closedAt)?.date ?? row.closedAt)}）`
                        : `対応済み（${outcomeLabel(row.outcome)}）`
                      : (row.matchStateText !== null || resultsRemain(row)) && (
                          <div className={styles.marks}>
                            {resultsRemain(row) && <Mark kind="caution">結果のない指示が残っている</Mark>}
                            {row.matchStateText !== null && (
                              <div className={styles.sub}>
                                {row.kind === LAB_KIND && labOff && row.matchStateAsOf !== null && `${slashDate(row.matchStateAsOf)} の抽出：`}
                                <BreakBeforeParen text={row.matchStateText} />
                              </div>
                            )}
                          </div>
                        )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {condList !== null && (
        <section aria-labelledby="care-limits-title" className="care-other">
          <h2 id="care-limits-title" ref={limitsHeading} tabIndex={-1}>
            拾えない患者・指示と、「結果なし」の読み方（いつも出しています）
          </h2>
          <ul className={styles.limits}>
            {condList.limitations.map((l, i) => (
              <li key={i}>{l}</li>
            ))}
          </ul>
        </section>
      )}

      {list !== null && (
        <>
          <section id="care-to-check" aria-labelledby="care-to-check-title" className="care-other">
            <h2 id="care-to-check-title">台帳の要確認</h2>
            <p>連携元での状態が「読める」以外になった、台帳の登録です。氏名は出せません（連携元で読めないため）。</p>
            {!canManageEnrollment && <p>台帳の登録を終えるのは医師・看護師です。終えるかは医師・看護師に頼んでください。</p>}
            {toCheck.length === 0 ? (
              <p>0件です。</p>
            ) : (
              <ul className="care-other-rows">
                {toCheck.map((c) => (
                  <li key={c.enrollmentId}>
                    <span>
                      患者ID <span className="patient-number">{patientIdText(c.patientKey)}</span>
                    </span>
                    {'　'}
                    <strong>{c.stateText}</strong>
                    {'　'}
                    {c.sinceDate === null ? 'いつからかは分かりません' : `${slashDate(c.sinceDate)} の抽出から`}
                    {'　'}主担当：{c.primaryStaff === null ? 'なし' : staffText(c.primaryStaff)}
                    {'　'}開いた作業{c.openTasks.length === 0 ? '：なし' : `（${c.openTasks.length}件）：`}{' '}
                    {c.openTasks.map((t) => (
                      <Button key={t.taskId} onClick={() => onOpenTask({ taskId: t.taskId, kind: t.kind, expectedKey: c.patientKey, sameKana: null, name: null })}>
                        {`${kindLabel(t.kind)}の作業を開く`}
                      </Button>
                    ))}{' '}
                    {canManageEnrollment && (
                      <button type="button" onClick={() => setEnding(c)}>
                        登録を終える
                      </button>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>
          <section id="care-still-matching" aria-labelledby="care-still-title" className="care-other">
            <h2 id="care-still-title">閉じた後も条件に当たり続けている患者</h2>
            {still.length === 0 ? (
              <p>0件です。</p>
            ) : (
              <ul className="care-other-rows">
                {still.map((s) => (
                  <li key={`${s.enrollmentId}:${s.kind}`}>
                    <TaskKind kind={s.kind} />{' '}
                    {s.patient !== null && s.patient.readable ? (
                      <span>
                        {s.patient.name}　{s.patient.kana}　{birthText(s.patient)}　患者ID <span className="patient-number">{patientIdText(s.patientKey)}</span>
                      </span>
                    ) : (
                      <span>
                        患者ID <span className="patient-number">{patientIdText(s.patientKey)}</span>（連携元で患者を読めない。氏名を出せません）
                      </span>
                    )}
                    {'　'}
                    {s.closedStatus === 'cancelled' ? '取消' : `対応済み（${outcomeLabel(s.closedOutcome)}）`}
                    {s.closedAt !== null && `　閉じた日 ${tokyoDateTime(s.closedAt)}`}
                    {'　'}
                    {s.text}{' '}
                    <button type="button" onClick={() => onOpenTask({ taskId: s.closedTaskId, kind: s.kind, expectedKey: s.patientKey, sameKana: null, name: s.patient?.name ?? null })}>
                      閉じた作業を開く
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}

      {ending !== null && (
        <EndEnrollmentDialog
          row={ending}
          onCancel={() => setEnding(null)}
          onDone={(text, kind) => {
            setEnding(null)
            setNotice({ kind, text })
            readAgain(filter, closedFrom)
          }}
          onFailure={fail}
        />
      )}
    </section>
  )
}

function extractionFailure(problem: Problem): string {
  if (problem.type === 'care-source-unavailable')
    return '連携元を読めなかったため、今回は抽出していません。下の一覧は前回の抽出の結果です。時間をおいて［抽出し直す］を押してください。'
  if (problem.type === 'extraction-in-progress') return 'ほかの職員の抽出が動いています。終わってから［抽出し直す］を押してください。'
  if (problem.type === 'care-source-not-configured') return '連携元が設定されていないため、抽出できません。管理者に連携元の設定を頼んでください（前に作った作業は扱えます）。'
  return '今回は抽出できませんでした。下の一覧は前回の抽出の結果です。時間をおいて［抽出し直す］を押してください。'
}

/**
 * 括弧書き（「（42日以上の条件）」「（400日以内）」）の前では折れてよく、括弧の中では折れないようにする。
 * 「42日以／上の条件」のように数字と単位の途中で折れて読み違えないため（12.4。1366×768 で表を3行以上見せる。UI-2-7）。
 */
function BreakBeforeParen({ text }: { text: string }) {
  return (
    <>
      {text
        .split(/(（[^（）]*）)/)
        .filter((part) => part !== '')
        .map((part, i) =>
          part.startsWith('（') ? (
            <span key={i} className="care-nowrap">
              {part}
            </span>
          ) : (
            <span key={i}>{part}</span>
          ),
        )}
    </>
  )
}

/** 「2026/12/31（木）」。列の幅が足りないときは、日付と曜日の間でだけ折れる（折れないと、曜日が隣の「担当」に重なる。V-15）。 */
function DateThenWeekday({ iso }: { iso: string }) {
  const text = dateWithWeekday(iso)
  const at = text.indexOf('（')
  return (
    <>
      <span className="care-nowrap">{at < 0 ? text : text.slice(0, at)}</span>
      {at >= 0 && <span className="care-nowrap">{text.slice(at)}</span>}
    </>
  )
}

/** 「受診なし（400日以内）」「予定なし（400日以内）」。括弧の中で折らずに列に収めるため、括弧書きは補足の大きさにする（V-15）。 */
function NoneWithinLookback({ text }: { text: string }) {
  return (
    <>
      {text}
      <span className={`care-nowrap ${styles.sub}`}>（400日以内）</span>
    </>
  )
}

function PatientCell({ patient, sameKana, onOpen }: { patient: CarePatient; sameKana: boolean; onOpen: () => void }) {
  if (!patient.readable) {
    return (
      <>
        <div>
          <button type="button" className="link-button" tabIndex={-1} onClick={onOpen}>
            連携元で患者を読めない（氏名を出せません）
          </button>
        </div>
        <div>
          <span className="care-nowrap">
            患者ID <span className="patient-number">{patientIdText(patient.patientKey)}</span>
          </span>
          （{unreadableText(patient.unreadableReason)}）
        </div>
      </>
    )
  }
  const state = sourceStateText(patient)
  return (
    <>
      <div>
        <button type="button" className="link-button care-row-name" tabIndex={-1} onClick={onOpen}>
          {patient.name ?? '氏名なし'}
        </button>
        {state !== null && <strong className="tag care-attention">{state}</strong>}
      </div>
      <div className={styles.sub}>
        <span className="care-nowrap">{patient.kana ?? 'カナなし'}</span>
        {'　'}
        <span className="care-nowrap">{birthText(patient)}</span>
        {'　'}
        <span className="care-nowrap">{genderLabel(patient.gender)}</span>
        {'　'}
        <span className="care-nowrap">
          患者ID <span className="patient-number">{patientIdText(patient.patientKey)}</span>
        </span>
        {sameKana && <span className="tag care-nowrap">同じ読みの患者がいます</span>}
      </div>
    </>
  )
}

const endReasons = [
  { code: 'transferred', label: '他院へ移った' },
  { code: 'deceased', label: '死亡' },
  { code: 'other', label: 'その他' },
] as const

/** K8：台帳の登録を終える（12.7）。氏名のない行なので、患者IDを確かめさせる文を出す。理由は既定なし、その他はメモ必須（REQ-802 の1）。 */
function EndEnrollmentDialog({
  row,
  onCancel,
  onDone,
  onFailure,
}: {
  row: CheckRow
  onCancel: () => void
  onDone: (text: string, kind: 'done' | 'error' | 'warning') => void
  onFailure: (e: unknown) => void
}) {
  const [reason, setReason] = useState<string | null>(null)
  const [note, setNote] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const firstRef = useRef<HTMLInputElement>(null)
  const inFlight = useRef(false)
  const noteMissing = reason === 'other' && note.trim() === ''
  const ready = reason !== null && !noteMissing && !sending

  const submit = async () => {
    if (!ready || inFlight.current || reason === null) return
    inFlight.current = true
    setSending(true)
    setError(null)
    try {
      const r = await endEnrollment(row.enrollmentId, {
        patientKey: row.patientKey,
        expectedVersion: row.version,
        reason,
        ...(note.trim() === '' ? {} : { note: note.trim() }),
      })
      if (r.ok) onDone(`台帳の登録を終えました（患者ID ${patientIdText(row.patientKey)}）。`, 'done')
      else if (r.problem.type === 'enrollment-ended') onDone('台帳の登録は、すでに終わっています。何も変えていません。読み直しました。', 'warning')
      else if (r.problem.type === 'version-conflict')
        onDone('台帳の登録が、開いた後に変わりました（主担当の変更など）。何も変えていません。読み直したので、確かめてからもう一度押してください。', 'warning')
      else if (r.problem.type === 'patient-mismatch') onDone('画面の患者と台帳の患者が一致しないため、何も変えていません。読み直しました。', 'error')
      else setError(`終えられませんでした（理由：${typeof r.problem.body.title === 'string' ? r.problem.body.title : '不明'}）。何も変えていません。`)
    } catch (e) {
      onFailure(e)
      if (!(e instanceof UnauthorizedError) && !(e instanceof ForbiddenError))
        setError('終えられたか分かりません（通信できませんでした）。通信を確かめて、一覧を読み直してから確かめてください。')
    } finally {
      inFlight.current = false
      setSending(false)
    }
  }

  return (
    <Dialog title="台帳の登録を終える" onCancel={sending ? undefined : onCancel} initialFocus={firstRef}>
      <Notice kind="warning">氏名を出せない患者です。本体か連携元で患者IDを確かめてから終えてください。</Notice>
      <dl className="dialog-identity">
        <dt>患者ID</dt>
        <dd className="patient-number">{patientIdText(row.patientKey)}</dd>
        <dt>連携元での状態</dt>
        <dd>
          {row.stateText}（{row.sinceDate === null ? 'いつからかは分かりません' : `${slashDate(row.sinceDate)} の抽出から`}）
        </dd>
        <dt>登録の開始</dt>
        <dd>{row.startedAt === null ? '分かりません' : tokyoDateTime(row.startedAt)}</dd>
        <dt>主担当</dt>
        <dd>{row.primaryStaff === null ? 'なし' : staffText(row.primaryStaff)}</dd>
        <dt>開いた作業</dt>
        <dd>{row.openTasks.length === 0 ? 'なし' : `${row.openTasks.map((t) => kindLabel(t.kind)).join('・')}（${row.openTasks.length}件）`}</dd>
      </dl>
      {row.openTasks.length > 0 && <p>登録を終えても、作業は開いたままです。それぞれ閉じるか取り消してください。</p>}
      <p>登録を終えると、この患者の受診の途切れも、結果のない検査の指示も拾いません。</p>
      <fieldset>
        <legend>終える理由（既定はありません）</legend>
        {endReasons.map((r, i) => (
          <label key={r.code} className="choice">
            <input ref={i === 0 ? firstRef : undefined} type="radio" name="end-reason" checked={reason === r.code} onChange={() => setReason(r.code)} />
            {r.label}
          </label>
        ))}
      </fieldset>
      <label className="field">
        メモ（理由が「その他」のときは入れてください）
        <textarea value={note} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={2000} />
      </label>
      {reason === null && <p className="field-hint">終える理由を選んでください。</p>}
      {noteMissing && <p className="field-error">理由が「その他」なので、メモを入れてください。</p>}
      {error !== null && <Notice kind="error">{error}</Notice>}
      {sending && <p role="status">送っています…</p>}
      <div className="dialog-actions">
        <button type="button" onClick={onCancel} disabled={sending}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="danger" disabled={!ready} onClick={() => void submit()}>
          登録を終える
        </button>
      </div>
    </Dialog>
  )
}

