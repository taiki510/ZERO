// 画面K1：継続管理の対応候補の一覧（docs/specs/care-followup.md 12.4）。
// 開くと抽出してから、条件と一覧を読む（12.4 の1・2）。［一覧に戻る］・絞り込み・K8 の後は抽出せずに一覧だけを読む。
// 一覧を読む口は read の1つだけにする。抽出の間に選んだ絞り込みと閉じた日は形だけを変え、抽出の後に1回だけ、そのときの選び方で読む。
// 当てるのは、最後に頼んだ読みの応答で、頼んだ選び方が今の選び方と同じものだけ（遅れて届いた前の絞り込みの一覧を出さない。HZ-007、#825）。
// 行には書き込みの操作を置かない（12.5）。経過日数で色を付けたり、点数・順位を出したりしない（REQ-805 の6、ADR-0007）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { parseDateInput } from '../appointments/format'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type Problem } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, Mark, Notice, SelectField, TextField, ZeroLook } from '../ui'
import {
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
import styles from './CareFrame.module.css'
import { EndEnrollmentDialog, type EndResult } from './enrollment/EndEnrollmentDialog'
import { UnreadablePatientFrame } from './enrollment/UnreadablePatientFrame'
import { kindLabel, LAB_KIND, labConditionOff, limitationLine, VISIT_KIND } from './labFollowUp'
import type { CareListCache } from './listCache'
import { TaskKind } from './parts'
import { TaskTable } from './TaskTable'
import { birthText, kanaKey, outcomeLabel, patientIdText, slashDate, staffText, tokyoDateTime, tokyoParts } from './text'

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
  /** ［患者を探す］（台帳に登録する患者を開く）。 */
  onSearch: () => void
  /** 集計から来たとき、寄せて見せる欄（care-metrics.md 14.2）。 */
  focusSection?: 'still' | 'check' | 'limits' | null
  /** 集計から来たときだけ、見出しの行に［集計に戻る］を出す。 */
  onBackToMetrics?: (() => void) | null
}

type Extraction = { kind: 'running' } | { kind: 'done' } | { kind: 'notice'; message: string } | { kind: 'skipped' }
type Loaded = { kind: 'loading' } | { kind: 'ok'; list: TaskList } | { kind: 'failed' }

const filterNames: Record<ListFilter, string> = { unassigned: '担当なし・担当が無効', mine: '自分の作業', all: 'すべて', closed: '閉じた作業' }

/** 閉じた作業の期間の既定（直近30日。【推測】12.12）。 */
function closedFromDefault(): string {
  const p = tokyoParts(new Date(Date.now() - 30 * 86400000).toISOString())
  return p === null ? '' : p.date
}

/** 一覧を読む選び方。closedFrom は、いつも最後に正しく入った日（欄に打ちかけの文字は含まない）。 */
type Choice = { readonly filter: ListFilter; readonly closedFrom: string }
type LastRun = Pick<TaskList, 'lastRunAt' | 'ranToday'>

export function CareListScreen({ cache, onCache, mode, focusTaskId, canManageEnrollment, onOpenTask, onSearch, focusSection = null, onBackToMetrics = null }: Props) {
  const env = useContext(PatientsEnvContext)
  const back = mode === 'list' && cache.list !== null
  const [extraction, setExtraction] = useState<Extraction>(mode === 'extract' ? { kind: 'running' } : { kind: 'skipped' })
  const [conditions, setConditions] = useState<Conditions | 'failed' | null>(back ? cache.conditions : null)
  const [loaded, setLoaded] = useState<Loaded>(back && cache.list !== null ? { kind: 'ok', list: cache.list } : { kind: 'loading' })
  /** 最後に読めた「最後の抽出」。読み直す間も出し続ける（「まだありません」と書かない）。null は、まだ一度も読めていない。 */
  const [lastRun, setLastRun] = useState<LastRun | null>(back ? cache.list : null)
  const [refreshing, setRefreshing] = useState(back)
  const [choice, setChoice] = useState<Choice>(() => ({ filter: mode === 'list' ? cache.filter : 'all', closedFrom: cache.closedFrom ?? closedFromDefault() }))
  /** 作業の種類の絞り込み。読んだ一覧を画面の中で絞る（読み直すと「同じ読みの患者がいます」の判定から、もう一方の種類の行が抜ける。12.3、HZ-001）。 */
  const [kind, setKind] = useState(mode === 'list' ? cache.kind : 'all')
  const [closedText, setClosedText] = useState(() => slashDate(choice.closedFrom))
  const [closedWrong, setClosedWrong] = useState(false)
  const [selected, setSelected] = useState<string | null>(focusTaskId)
  /** 前に開いた作業の行にフォーカスを置く（K2 を自動では開かない。12.3）。一度当てたか、ほかの操作をしたら、当て直さない。 */
  const [focusRequest, setFocusRequest] = useState<{ key: string; n: number } | null>(focusTaskId === null ? null : { key: focusTaskId, n: 1 })
  const [ending, setEnding] = useState<CheckRow | null>(null)
  const [notice, setNotice] = useState<{ kind: 'done' | 'error' | 'warning'; text: string } | null>(null)
  /** 読み込みの間、表の分の高さを空けておく（区画の送りが戻って、押しかけたボタンが動かないように）。 */
  const [heldHeight, setHeldHeight] = useState<number | null>(null)
  const alive = useRef(true)
  const readSeq = useRef(0)
  const extracting = useRef(mode === 'extract')
  const chosen = useRef(choice)
  const kindNow = useRef(kind)
  const content = useRef<HTMLDivElement>(null)
  const notices = useRef<HTMLDivElement>(null)
  const limitsHeading = useRef<HTMLHeadingElement>(null)
  const checkHeading = useRef<HTMLHeadingElement>(null)
  const stillHeading = useRef<HTMLHeadingElement>(null)
  const sectionShown = useRef(false)
  const endButtons = useRef(new Map<string, HTMLButtonElement>())
  /** 登録を終える窓の結果の知らせへ、窓が閉じた後にフォーカスを移す。 */
  const toNotice = useRef(false)
  /** 結果が分からないまま閉じた登録。読み直した後に、フォーカスの置き場を決める。 */
  const unsureEnrollment = useRef<string | null>(null)

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      else if (e instanceof ForbiddenError) env.onForbidden()
    },
    [env],
  )

  /**
   * 条件と一覧を、今の選び方で読む（抽出はしない）。一覧を読む口はここだけ。抽出の間は読まない（抽出の後に、そのときの選び方で読む）。
   * 前に描いた一覧を消すのは呼ぶ側（12.4 の状態の表。前の行に操作できないように）。
   * ［一覧に戻る］の読み直しだけは、同じ絞り込みの前の一覧を出したまま読む（行から開く作業は、K2 でサーバーから読み直して患者を照らす）。
   */
  const read = useCallback(async () => {
    if (extracting.current || !alive.current) return
    const mine = ++readSeq.current
    const want = chosen.current
    const [c, l] = await Promise.allSettled([fetchConditions(), fetchTasks(want.filter, want.closedFrom)])
    if (!alive.current || readSeq.current !== mine || chosen.current.filter !== want.filter || chosen.current.closedFrom !== want.closedFrom) return
    setRefreshing(false)
    setHeldHeight(null)
    const readConditions = c.status === 'fulfilled' && c.value.ok ? c.value.value : null
    if (readConditions !== null) setConditions(readConditions)
    else {
      if (c.status === 'rejected') fail(c.reason)
      setConditions('failed')
    }
    const readList = l.status === 'fulfilled' && l.value.ok ? l.value.value : null
    if (readList !== null) {
      setLoaded({ kind: 'ok', list: readList })
      setLastRun(readList)
    } else {
      if (l.status === 'rejected') fail(l.reason)
      setLoaded({ kind: 'failed' })
    }
    onCache({ filter: want.filter, kind: kindNow.current, closedFrom: want.closedFrom, conditions: readConditions, list: readList })
  }, [fail, onCache])

  const chooseKind = (next: string) => {
    setKind(next)
    kindNow.current = next
    setFocusRequest(null)
    const known = loaded.kind === 'ok' ? loaded.list : null
    onCache({ ...choice, kind: next, conditions: conditions === 'failed' ? null : conditions, list: known })
  }

  /** 抽出する（結果の知らせだけを決める）。抽出中の表示にするのは呼ぶ側（最初の描画は抽出中の状態で始まる）。 */
  const extractStep = useCallback(
    (): Promise<void> =>
      runExtraction()
        .then((r): Extraction => (r.ok ? { kind: 'done' } : { kind: 'notice', message: extractionFailure(r.problem) }))
        .catch((e: unknown): Extraction => {
          if (alive.current) fail(e)
          return { kind: 'notice', message: '抽出できたか分かりません（通信できませんでした）。下の一覧は前回の抽出の結果かもしれません。通信を確かめて［抽出し直す］を押してください。' }
        })
        .then((next) => {
          extracting.current = false
          setExtraction(next)
        }),
    [fail],
  )

  const first = useRef(true)
  useEffect(() => {
    if (!first.current) return
    first.current = false
    const before = mode === 'extract' ? extractStep() : Promise.resolve()
    void before.then(read)
  }, [mode, extractStep, read])

  /** 前の一覧を消して「読み込んでいます」にする。 */
  const showLoading = () => {
    setHeldHeight(content.current?.offsetHeight ?? null)
    setLoaded({ kind: 'loading' })
    setRefreshing(false)
    setFocusRequest(null)
  }

  const extractAgain = () => {
    if (extracting.current) return
    readSeq.current++ // 抽出の間に届いた前の読みを当てない
    extracting.current = true
    setExtraction({ kind: 'running' })
    showLoading()
    setNotice(null)
    void extractStep().then(read)
  }

  const readAgain = (next: Choice) => {
    chosen.current = next
    setChoice(next)
    showLoading()
    void read()
  }

  const choose = (filter: ListFilter) => {
    setNotice(null)
    // 別の絞り込みに替えたら、欄の打ちかけの文字と誤りの文は捨て、戻ったときは最後に正しく入った日にする
    if (filter !== choice.filter) {
      setClosedText(slashDate(chosen.current.closedFrom))
      setClosedWrong(false)
    }
    readAgain({ filter, closedFrom: chosen.current.closedFrom })
  }

  /** 閉じた日の欄を離れた・Enter を押した。正しい日で、読んだ日と違うときだけ読み直す。誤りのときは前の一覧を残す。 */
  const commitClosedFrom = () => {
    const day = parseDateInput(closedText)
    setClosedWrong(day === null)
    if (day === null) return
    setClosedText(slashDate(day))
    if (day !== chosen.current.closedFrom) readAgain({ filter: 'closed', closedFrom: day })
  }

  const { filter, closedFrom } = choice
  const list = loaded.kind === 'ok' ? loaded.list : null

  // 登録を終える窓が閉じた後のフォーカス。窓は閉じるときに元のボタンへ戻す（その片付けの後に動くよう useEffect に置く）が、読み直しでそのボタンは消える（UI-7-6）。
  useEffect(() => {
    if (!toNotice.current || notice === null) return
    toNotice.current = false
    notices.current?.focus()
  }, [notice])

  // 結果が分からないまま閉じた後：読み直して、行が残っていればそのボタン、消えていれば「台帳の要確認」、読めなければ知らせへ。待つ間にほかへ移っていたら動かさない。
  useEffect(() => {
    const id = unsureEnrollment.current
    if (id === null || loaded.kind === 'loading') return
    unsureEnrollment.current = null
    if (document.activeElement !== null && document.activeElement !== document.body) return
    if (loaded.kind === 'failed') notices.current?.focus()
    else (endButtons.current.get(id) ?? checkHeading.current)?.focus()
  }, [loaded])

  // 集計から来たときは、その欄の見出しを上の端に寄せてフォーカスを置く（care-metrics.md 14.2）。
  useLayoutEffect(() => {
    if (focusSection === null || sectionShown.current || list === null) return
    const heading = focusSection === 'still' ? stillHeading.current : focusSection === 'check' ? checkHeading.current : limitsHeading.current
    if (heading === null) return
    sectionShown.current = true
    heading.focus({ preventScroll: true })
    heading.scrollIntoView?.({ block: 'start' })
  }, [list, conditions, focusSection])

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

  /** 同じ区画の中の節へ移る。見出しを区画の上の端に寄せる（フォーカスだけだと見出しが下の端に出て、本文が隠れたままになる。V-15）。 */
  const jumpTo = (heading: RefObject<HTMLHeadingElement | null>) => {
    heading.current?.focus({ preventScroll: true })
    heading.current?.scrollIntoView?.({ block: 'start' })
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

  return (
    <section aria-labelledby="care-list-title" className={styles.screen}>
      <ZeroLook>
      {/* ① 見出しの行 */}
      <div className={styles.head}>
        <h1 id="care-list-title" className={styles.title}>
          継続管理 対応候補
        </h1>
        {lastRun !== null && (
          <p className={styles.lastRun}>
            最後の抽出：{lastRun.lastRunAt === null ? 'まだありません' : tokyoDateTime(lastRun.lastRunAt)}
            {lastRun.ranToday ? '（今日）' : '（今日はまだ抽出していません）'}
          </p>
        )}
        {status !== null && (
          <p role="status" className={styles.status}>
            {status}
          </p>
        )}
        <span className={styles.headActions}>
          {/* 抽出の間も、押したボタンからフォーカスを落とさない（disabled にしない。UI-7-9） */}
          <Button onClick={extractAgain} aria-disabled={extraction.kind === 'running' || undefined}>
            抽出し直す
          </Button>
          {onBackToMetrics !== null && <Button onClick={onBackToMetrics}>集計に戻る</Button>}
        </span>
      </div>

      {/* ② 知らせ */}
      {(extraction.kind === 'notice' || notice !== null || loaded.kind === 'failed') && (
        <div ref={notices} tabIndex={-1} className={styles.notices}>
          {extraction.kind === 'notice' && <Notice kind="warning">{extraction.message}</Notice>}
          {notice !== null && <Notice kind={notice.kind}>{notice.text}</Notice>}
          {loaded.kind === 'failed' && <Notice kind="error">一覧を読み込めませんでした。通信を確かめて［抽出し直す］を押してください（作業がないのではありません）。</Notice>}
        </div>
      )}

      {/* ③ スクロールする区画 */}
      <div className={`${styles.region} ${styles.padded}`}>
      <div ref={content} style={heldHeight === null ? undefined : { minHeight: heldHeight }}>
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
            <p>
              <span>{limitationLine(condList)}</span>{' '}
              <button type="button" className={styles.jump} onClick={() => jumpTo(limitsHeading)}>
                説明を見る（{condList.limitations.length}件）
              </button>
            </p>
            {!condList.sourceConfigured && <Notice kind="warning">連携元が設定されていないため、抽出できません。管理者に連携元の設定を頼んでください。</Notice>}
          </>
        )}

      <p className={styles.otherCounts}>
        {list !== null && (
          <>
            別の欄：
            <span>台帳の要確認 {toCheck.length}件</span>
            {toCheck.length > 0 && <Mark kind="neutral">確かめが要ります</Mark>}{' '}
            <button type="button" className={styles.jump} aria-label="台帳の要確認の欄を見る" onClick={() => jumpTo(checkHeading)}>
              見る
            </button>
            {'　'}
            <span>閉じた後も残っている患者 {still.length}件</span>
            {still.length > 0 && <Mark kind="neutral">確かめが要ります</Mark>}{' '}
            <button type="button" className={styles.jump} aria-label="閉じた後も残っている患者の欄を見る" onClick={() => jumpTo(stillHeading)}>
              見る
            </button>
          </>
        )}
      </p>

      <div className={styles.filters} role="group" aria-label="絞り込み">
        <span className={styles.seg}>
          {(['unassigned', 'mine', 'all'] as const).map((f) => (
            <span key={f} className={styles.choice} data-chosen={filter === f}>
              <button type="button" aria-pressed={filter === f} data-label={filterNames[f]} onClick={() => choose(f)}>
                {filterNames[f]}
              </button>
              <span className={styles.count}>{list?.counts != null && `${f === 'all' ? list.counts.all : f === 'mine' ? list.counts.mine : list.counts.unassigned}件`}</span>
            </span>
          ))}
        </span>
        <span className={styles.kindFilter}>
          <span aria-hidden="true">種類</span>
          <SelectField
            label="種類"
            labelHidden
            value={kind}
            hint={kind !== 'all' && filter !== 'closed' ? '件数は、すべての種類の数です' : undefined}
            onChange={(e) => chooseKind(e.target.value)}
          >
            <option value="all">すべて</option>
            {[VISIT_KIND, LAB_KIND].map((k) => (
              <option key={k} value={k}>
                {kindLabel(k)}
              </option>
            ))}
          </SelectField>
        </span>
        <span className={styles.closed}>
          <span className={styles.seg}>
            <span className={styles.choice} data-chosen={filter === 'closed'}>
              <button type="button" aria-pressed={filter === 'closed'} data-label={filterNames.closed} onClick={() => choose('closed')}>
                {filterNames.closed}
              </button>
            </span>
          </span>
          {filter === 'closed' && (
            <span className={styles.closedDate}>
              <TextField
                label="閉じた日"
                unit="から"
                hint="例：2026/12/15"
                error={closedWrong ? `閉じた日は 2026/12/15 の形で入れてください。一覧に使う日は ${slashDate(closedFrom)} のままです。` : null}
                value={closedText}
                onChange={(e) => setClosedText(e.target.value)}
                onBlur={commitClosedFrom}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
                    e.preventDefault()
                    commitClosedFrom()
                  }
                }}
              />
            </span>
          )}
        </span>
      </div>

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
        <TaskTable
          rows={rows}
          caption={`${filter === 'closed' ? '閉じた作業' : `開いている作業（絞り込み：${filterNames[filter]}${kindSuffix}）`}。↑↓で行を移り、Enter で作業を開きます`}
          mode={filter === 'closed' ? 'closed' : 'mark'}
          selected={selected}
          onSelect={setSelected}
          focusRequest={focusRequest}
          onFocusRequestHandled={() => setFocusRequest(null)}
          onOpen={open}
          sameKana={(row) => filter !== 'closed' && sameKana(row.patient)}
          labOff={labOff}
        />
      )}

      {condList !== null && (
        <section aria-labelledby="care-limits-title" className={styles.section}>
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
          <section aria-labelledby="care-to-check-title" className={styles.section}>
            <h2 id="care-to-check-title" ref={checkHeading} tabIndex={-1}>
              台帳の要確認
            </h2>
            <p>連携元での状態が「読める」以外になった、台帳の登録です。氏名は出せません（連携元で読めないため）。</p>
            {!canManageEnrollment && <p>台帳の登録を終えるのは医師・看護師です。終えるかは医師・看護師に頼んでください。</p>}
            {toCheck.length === 0 ? (
              <p>0件です。</p>
            ) : (
              <ul className={styles.rows}>
                {toCheck.map((c) => (
                  <li key={c.enrollmentId}>
                    <span className={styles.rowText}>
                    <span>
                      患者ID <span className={styles.number}>{patientIdText(c.patientKey)}</span>
                    </span>
                    {'　'}
                    <strong>{c.stateText}</strong>
                    {'　'}
                    {c.sinceDate === null ? 'いつからかは分かりません' : `${slashDate(c.sinceDate)} の抽出から`}
                    {'　'}主担当：{c.primaryStaff === null ? 'なし' : staffText(c.primaryStaff)}
                    {'　'}開いた作業{c.openTasks.length === 0 ? '：なし' : `（${c.openTasks.length}件）：`}
                    </span>
                    {c.openTasks.map((t) => (
                      <Button key={t.taskId} onClick={() => onOpenTask({ taskId: t.taskId, kind: t.kind, expectedKey: c.patientKey, sameKana: null, name: null })}>
                        {`${kindLabel(t.kind)}の作業を開く`}
                      </Button>
                    ))}
                    {canManageEnrollment && (
                      <span className={styles.rowEnd}>
                        <Button
                          variant="heavy"
                          ref={(el) => {
                            if (el === null) endButtons.current.delete(c.enrollmentId)
                            else endButtons.current.set(c.enrollmentId, el)
                          }}
                          onClick={() => setEnding(c)}
                        >
                          登録を終える
                        </Button>
                      </span>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </section>
          <section aria-labelledby="care-still-title" className={styles.section}>
            <h2 id="care-still-title" ref={stillHeading} tabIndex={-1}>
              閉じた後も残っている患者
            </h2>
            {still.length > 0 && (
              <p>
                担当は付いていません。閉じた作業を開いて、予約や連絡がまだ要るかを確かめてください。受診中断で予約が要るときは、本体で診察の予約を取るか、医師に新しい次回の目安を記録してもらってください。
              </p>
            )}
            {still.length === 0 ? (
              <p>0件です。</p>
            ) : (
              <ul className={styles.rows}>
                {still.map((s) => (
                  <li key={`${s.enrollmentId}:${s.kind}`}>
                    <span className={styles.rowText}>
                    <TaskKind kind={s.kind} />{' '}
                    {s.patient !== null && s.patient.readable ? (
                      <span>
                        {s.patient.name}　{s.patient.kana}　{birthText(s.patient)}　患者ID <span className={styles.number}>{patientIdText(s.patientKey)}</span>
                      </span>
                    ) : (
                      <span>
                        患者ID <span className={styles.number}>{patientIdText(s.patientKey)}</span>（連携元で患者を読めない。氏名を出せません）
                      </span>
                    )}
                    {'　'}
                    {s.closedStatus === 'cancelled' ? '取消' : `対応済み（${outcomeLabel(s.closedOutcome)}）`}
                    {s.closedAt !== null && `　閉じた日 ${tokyoDateTime(s.closedAt)}`}
                    {'　'}
                    {s.text}
                    </span>
                    <Button onClick={() => onOpenTask({ taskId: s.closedTaskId, kind: s.kind, expectedKey: s.patientKey, sameKana: null, name: s.patient?.name ?? null })}>閉じた作業を開く</Button>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}

      {canManageEnrollment && (
        <p className={styles.sub}>
          患者を台帳に登録するには、患者の「基本情報」を開いて「継続管理」から登録します。 <Button onClick={onSearch}>患者を探す</Button>
        </p>
      )}
      </div>
      </div>
      </ZeroLook>

      {ending !== null && (
        <EndEnrollmentDialog
          target={ending}
          identity={
            <UnreadablePatientFrame
              patientKey={ending.patientKey}
              state={`${ending.stateText}（${ending.sinceDate === null ? 'いつからかは分かりません' : `${slashDate(ending.sinceDate)} の抽出から`}）`}
              warning="氏名を出せない患者です。本体か連携元で患者IDを確かめてから終えてください。"
            />
          }
          facts={
            <>
              <dt>登録の開始</dt>
              <dd>{ending.startedAt === null ? '分かりません' : <span className={styles.number}>{tokyoDateTime(ending.startedAt)}</span>}</dd>
              <dt>主担当</dt>
              <dd>{ending.primaryStaff === null ? 'なし' : staffText(ending.primaryStaff)}</dd>
            </>
          }
          unknownText="終えられたか分かりません。［やめる］を押して、一覧で確かめてください。"
          onThrown={(e) => {
            fail(e)
            return e instanceof UnauthorizedError ? '' : e instanceof ForbiddenError ? 'この操作の権限がありません。必要なら管理者に頼んでください。' : null
          }}
          onCancel={(unsure) => {
            setEnding(null)
            if (!unsure) return
            unsureEnrollment.current = ending.enrollmentId
            readAgain(chosen.current)
          }}
          onDone={(result) => {
            setEnding(null)
            toNotice.current = true
            setNotice(endNotice(result, ending))
            readAgain(chosen.current)
          }}
        />
      )}
    </section>
  )
}

/** 登録を終える窓（K8）の結果の知らせ。 */
function endNotice(result: EndResult, row: CheckRow): { kind: 'done' | 'error' | 'warning'; text: string } {
  switch (result) {
    case 'ended':
      return { kind: 'done', text: `台帳の登録を終えました（患者ID ${patientIdText(row.patientKey)}）。` }
    case 'enrollment-ended':
      return { kind: 'warning', text: '台帳の登録は、すでに終わっています。何も変えていません。読み直しました。' }
    case 'version-conflict':
      return { kind: 'warning', text: '台帳の登録が、開いた後に変わりました（主担当の変更など）。何も変えていません。読み直したので、確かめてからもう一度押してください。' }
    case 'patient-mismatch':
      return { kind: 'error', text: '画面の患者と台帳の患者が一致しないため、何も変えていません。読み直しました。' }
  }
}

function extractionFailure(problem: Problem): string {
  if (problem.type === 'care-source-unavailable')
    return '連携元を読めなかったため、今回は抽出していません。下の一覧は前回の抽出の結果です。時間をおいて［抽出し直す］を押してください。'
  if (problem.type === 'extraction-in-progress') return 'ほかの職員の抽出が動いています。終わってから［抽出し直す］を押してください。'
  if (problem.type === 'care-source-not-configured') return '連携元が設定されていないため、抽出できません。管理者に連携元の設定を頼んでください（前に作った作業は扱えます）。'
  return '今回は抽出できませんでした。下の一覧は前回の抽出の結果です。時間をおいて［抽出し直す］を押してください。'
}
