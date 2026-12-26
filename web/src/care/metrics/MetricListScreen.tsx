// 画面K10：集計から開いた作業（docs/specs/care-metrics.md 14.6・14.7）。表は K1 と同じ部品。抽出を動かさず、書き込みの操作を置かない。
// 見出しは、応答の metric が頼んだものと一致することを確かめてから出す（違う集合を「その数の一覧」として見せないため）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError } from '../../patients/api'
import { PatientsEnvContext } from '../../patients/env'
import { Button, Notice } from '../../ui'
import type { TaskRow } from '../api'
import type { OpenTaskRequest } from '../CareListScreen'
import { TaskTable } from '../TaskTable'
import { tokyoParts } from '../text'
import { fetchDrill, matchesDrill, type Drill } from './api'
import styles from './Metrics.module.css'
import { drillSubtitle, drillTitle } from './text'

type Props = {
  drill: Drill
  /** K2 から戻ったとき、開いた行にフォーカスを置く。 */
  focusTaskId: string | null
  onOpenTask: (request: OpenTaskRequest) => void
  onBack: () => void
}

type State = { kind: 'loading' } | { kind: 'ok'; rows: readonly TaskRow[]; readAt: string } | { kind: 'failed' }

export function MetricListScreen({ drill, focusTaskId, onOpenTask, onBack }: Props) {
  const env = useContext(PatientsEnvContext)
  const [state, setState] = useState<State>({ kind: 'loading' })
  const [selected, setSelected] = useState<string | null>(focusTaskId)
  const rowRefs = useRef(new Map<string, HTMLTableRowElement>())
  const title = useRef<HTMLParagraphElement>(null)
  const focused = useRef(false)
  // 開いた直後は、押した元のボタンが消えているので、何の数かの1行目に置く（UI-7-6）。作業から戻ったときも、行を当てるまでここに置く。
  useLayoutEffect(() => {
    title.current?.focus()
  }, [])
  const readSeq = useRef(0)

  const read = useCallback(() => {
    const mine = ++readSeq.current
    fetchDrill(drill)
      .then((r) => {
        if (readSeq.current !== mine) return
        setState(r.ok && matchesDrill(drill, r.value) ? { kind: 'ok', rows: r.value.list.items, readAt: new Date().toISOString() } : { kind: 'failed' })
      })
      .catch((e: unknown) => {
        if (readSeq.current !== mine) return
        setState({ kind: 'failed' })
        if (e instanceof UnauthorizedError) env.onUnauthorized()
        else if (e instanceof ForbiddenError) env.onForbidden()
      })
  }, [drill, env])

  useEffect(() => {
    read()
  }, [read])

  useLayoutEffect(() => {
    if (focusTaskId === null || focused.current || state.kind !== 'ok') return
    focused.current = true
    // 読み込みを待つ間に別の所へ移っていたら、動かさない。
    if (document.activeElement !== title.current && document.activeElement !== document.body) return
    const row = rowRefs.current.get(focusTaskId)
    if (row !== undefined) row.focus()
    else title.current?.focus()
  }, [state, focusTaskId])

  const rows = state.kind === 'ok' ? state.rows : []
  // 読み出した時刻の日付（描画の中で今の時刻を読まない）。
  const today = state.kind === 'ok' ? (tokyoParts(state.readAt)?.date ?? '') : ''
  const open = (row: TaskRow) => onOpenTask({ taskId: row.taskId, kind: row.kind, expectedKey: row.patient.patientKey, sameKana: null, name: row.patient.name })

  return (
    <section aria-labelledby="care-metric-list-title" className="care-list">
      <div className="care-head">
        <h1 id="care-metric-list-title">集計から開いた作業</h1>
        <Button onClick={onBack}>集計に戻る</Button>
      </div>
      <div className={styles.what}>
        <p ref={title} tabIndex={-1} className={styles.whatTitle}>
          {drillTitle(drill, state.kind === 'ok' ? rows.length : null)}
        </p>
        {state.kind === 'ok' && (
          <>
            <p>{drillSubtitle(drill, state.readAt, today)}</p>
            {rows.length !== drill.count && rows.length > 0 && <p>集計では{drill.count}件でした（その後に変わっています）。</p>}
          </>
        )}
      </div>
      {state.kind === 'loading' && <p role="status">一覧を読み込んでいます…</p>}
      {state.kind === 'failed' && (
        <Notice kind="error">
          一覧を読み込めませんでした（作業がないのではありません）。通信を確かめて、もう一度読み込んでください。{' '}
          <Button
            onClick={() => {
              title.current?.focus()
              setState({ kind: 'loading' })
              read()
            }}
          >
            一覧を読み直す
          </Button>
        </Notice>
      )}
      {state.kind === 'ok' && rows.length === 0 && <p>この数に入る作業は、いまはありません（集計では{drill.count}件でした）。</p>}
      {rows.length > 0 && (
        <>
          <p className={styles.sub}>同じ読みの患者がいるかは、この一覧では確かめていません。氏名・生年月日・患者IDで見分けてください。</p>
          <TaskTable
            rows={rows}
            caption="集計から開いた作業。↑↓で行を移り、Enter で作業を開きます"
            mode="status"
            selected={selected}
            onSelect={setSelected}
            rowRefs={rowRefs}
            onOpen={open}
            sameKana={() => false}
            labOff={false}
          />
        </>
      )}
    </section>
  )
}
