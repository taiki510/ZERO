// 照合できなかった結果の一覧（LM1。docs/specs/lab-results-import.md 13.5。見本 design/mocks/li-list.html・li-list-care.html）。
// 器は一覧の型（未確認の結果 LabPendingScreen と同じ）：①見出しの行 ②並び・受付番号の行 ③知らせ ④一覧 ⑤選んだ行の帯。
// - 氏名・生年月日・患者IDは、ファイルに書かれたもの（ZERO の患者の情報ではない）。まだ誰のものか決まっていないので、患者を開かない。
// - 絞り込みは置かない。氏名の書き方が違う行が隠れ、「残っていない」と読むため。並べ替えだけを置く。
// - 行は報告の ID で選んだまま持つ。読み直しで消えたら選びを外し、帯で知らせる。
// - 探している患者（継続管理の作業から開いたとき）は、上に出すだけ。URL・履歴・保存領域・要求に入れず、行を選ばず、印も付けない（LI-V7）。
import { useCallback, useContext, useEffect, useMemo, useRef, useState, type FormEvent } from 'react'
import { UnauthorizedError } from '../auth/session'
import { itemsText } from '../labResults/labText'
import { ForbiddenError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, isSex, normalizeKana, sexLabels } from '../patients/format'
import { Button, formatDate, formatTime, Mark, Notice, PatientNumber, Table, TextField, ZeroLook, type Column } from '../ui'
import { getUnmatched, searchReports, type FoundReport, type UnmatchedList, type UnmatchedRow } from './api'
import styles from './labMatching.module.css'
import { NoticeArea, ReportChoices } from './parts'
import { useAlive, useArrivalFocus } from './reader'
import { fileSexText, monthDay, monthDayTime, notWritten, unmatchedReasonText, urgentAdvice } from './text'

/** 継続管理の作業から来たときの、探している患者（画面の中の値だけで渡す）。 */
export type SearchedPatient = {
  readonly taskId: string
  readonly patientNumber: string
  readonly name: string | null
  readonly kana: string | null
  readonly birthDate: string | null
  readonly age: number | null
  readonly gender: string | null
}

/** 結び付けた後の完了の知らせ（13.7）。 */
export type LinkedNotice = { readonly reportId: string; readonly patientNumber: string; readonly name: string; readonly reviewer: string }

type Order = 'urgent' | 'kana'

type Props = {
  searched: SearchedPatient | null
  onBackToTask: () => void
  linked: LinkedNotice | null
  /** 結び付け・報告の画面から戻ったときの、開いていた報告。その行が残っていれば、行にフォーカスを戻す（UI-7-6）。 */
  returnedFrom: string | null
  /** LM2 を開く。 */
  onLink: (reportId: string) => void
  /** LM3 を開く。 */
  onOpenReport: (reportId: string) => void
  /** 取り込みの画面（使える職員だけ）。 */
  onOpenImport: (() => void) | null
  /** 一覧を読み直した（左の列の件数も読み直す）。 */
  onChanged: () => void
}

/** 並べ替えに使うカナ：半角・ひらがなをそろえ、空白を除く。 */
const kanaKey = (row: UnmatchedRow) => normalizeKana(row.subject.nameKana).value.replaceAll(' ', '')

/** カナの順。カナがない行は最後。同じカナはサーバーの順（緊急の印 → 古い順）のまま。 */
function byKana(rows: readonly UnmatchedRow[]): UnmatchedRow[] {
  return [...rows].sort((a, b) => {
    const [x, y] = [kanaKey(a), kanaKey(b)]
    if (x === '' || y === '') return Number(x === '') - Number(y === '')
    return x.localeCompare(y, 'ja')
  })
}

export function LabUnmatchedScreen({ searched, onBackToTask, linked, returnedFrom, onLink, onOpenReport, onOpenImport, onChanged }: Props) {
  const env = useContext(PatientsEnvContext)
  const [data, setData] = useState<{ list: UnmatchedList; at: string } | null>(null)
  const [failed, setFailed] = useState<'forbidden' | 'other' | null>(null)
  const [busy, setBusy] = useState(false)
  const [order, setOrder] = useState<Order>(searched === null ? 'urgent' : 'kana')
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [gone, setGone] = useState(false)
  const [doneShown, setDoneShown] = useState(true)
  const generation = useRef(0)
  const selectedRef = useRef<string | null>(null)
  const doneRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  // 戻った行にフォーカスを移す求め。最初に読み終えたときの1回だけ（読み直しでは動かさない）。
  const returning = useRef(returnedFrom)
  const [focusRow, setFocusRow] = useState<{ key: string; n: number } | null>(null)
  useEffect(() => {
    selectedRef.current = selectedId
  }, [selectedId])
  // 結び付けた後に戻ったら、完了の知らせへフォーカスを移す（UI-7-6。次の行は選ばない）。
  useEffect(() => {
    doneRef.current?.focus()
  }, [])
  // 知らせがなければ、まず見出しに置く（読み終えて、戻る前の行が残っていれば、その行に移す）。
  useArrivalFocus(headingRef)

  const load = useCallback(async () => {
    const mine = ++generation.current
    setBusy(true)
    try {
      const result = await getUnmatched()
      if (mine !== generation.current) return
      if (!result.ok) {
        setFailed('other')
        return
      }
      setFailed(null)
      setData({ list: result.value, at: new Date().toISOString() })
      const back = returning.current
      returning.current = null
      // 読んでいる間に職員が別の場所へ移っていれば、フォーカスを取り上げない。
      if (back !== null && document.activeElement === headingRef.current && result.value.items.some((r) => r.reportId === back)) setFocusRow({ key: back, n: 1 })
      const selected = selectedRef.current
      if (selected !== null && !result.value.items.some((r) => r.reportId === selected)) {
        setSelectedId(null)
        setGone(true)
      }
    } catch (e) {
      if (mine !== generation.current) return
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      setFailed(e instanceof ForbiddenError ? 'forbidden' : 'other')
    } finally {
      if (mine === generation.current) setBusy(false)
    }
  }, [env])
  useEffect(() => {
    const gen = generation
    void (async () => {
      await load()
    })()
    return () => {
      gen.current++
    }
  }, [load])

  const reload = () => {
    if (busy) return
    setDoneShown(false)
    setGone(false)
    void load()
    onChanged()
  }

  const items = data?.list.items
  const rows = useMemo(() => (items === undefined ? [] : order === 'kana' ? byKana(items) : [...items]), [items, order])
  const selected = rows.find((r) => r.reportId === selectedId) ?? null
  const select = (r: UnmatchedRow) => {
    setSelectedId(r.reportId)
    setGone(false)
  }

  const columns: Column<UnmatchedRow>[] = [
    {
      key: 'name',
      header: '氏名・カナ',
      cell: (r) => (
        <span className={styles.cell}>
          <span>{r.subject.name !== '' ? r.subject.name : '氏名：書かれていない'}</span>
          <span className={styles.sub}>{r.subject.nameKana !== '' ? r.subject.nameKana : 'カナ：書かれていない'}</span>
        </span>
      ),
    },
    { key: 'birth', header: '生年月日', noWrap: true, numeric: true, cell: (r) => (r.subject.birthDate !== '' ? formatDate(r.subject.birthDate) : '（なし）') },
    { key: 'sex', header: '性別', noWrap: true, cell: (r) => fileSexText(r.subject.sex) },
    { key: 'number', header: '患者ID', cell: (r) => (r.subject.patientNumber !== null ? <span className={`${styles.mono} ${styles.breakAll}`}>{r.subject.patientNumber}</span> : <span className={styles.nowrap}>（なし）</span>) },
    {
      key: 'test',
      header: '検査',
      cell: (r) => (
        <span className={styles.cell}>
          <span>{itemsText(r.itemNames)}</span>
          <span className={styles.sub}>
            {r.sourceName} <span className={`${styles.mono} ${styles.breakAll}`}>{r.accessionNo}</span>
          </span>
        </span>
      ),
    },
    {
      key: 'collected',
      header: '採取日',
      noWrap: true,
      cell: (r) => (
        <span className={styles.cell}>
          <span className={styles.mono}>{monthDay(r.collectedOn)}</span>
          <span className={styles.sub}>届いた日 {monthDay(r.reportedOn)}</span>
        </span>
      ),
    },
    { key: 'reason', header: '照合できなかった理由', cell: (r) => unmatchedReasonText(r) },
    { key: 'marks', header: '印', cell: (r) => <RowMarks row={r} /> },
    { key: 'imported', header: '取り込んだ日時', noWrap: true, cell: (r) => <span className={styles.mono}>{monthDayTime(r.importedAt)}</span> },
  ]

  const cut = data !== null && data.list.items.length < data.list.totalCount
  return (
    <section aria-labelledby="lab-unmatched-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行 */}
        <div className={styles.head}>
          <h1 id="lab-unmatched-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            照合できなかった結果
          </h1>
          {data !== null && (
            <span className={styles.nowrap}>
              {data.list.totalCount}件（うち検査会社の緊急の印あり {data.list.urgentCount}件）
            </span>
          )}
          <span role="status" className={`${styles.nowrap} ${styles.sub}`}>
            {busy ? '読み込んでいます…' : data === null ? '' : `${formatTime(data.at)} 時点の内容${failed !== null ? '（古い表示）' : ''}`}
          </span>
          <Button onClick={reload}>一覧を読み直す</Button>
          <span className={styles.spacer} />
          {onOpenImport !== null && <Button onClick={onOpenImport}>検査結果の取り込みを開く</Button>}
        </div>
        {searched !== null && <Searched patient={searched} onBackToTask={onBackToTask} />}
        {/* ② 並びと、受付番号で開く欄 */}
        <div className={styles.filters}>
          <span className={styles.seg} role="group" aria-label="並び">
            <button type="button" aria-pressed={order === 'urgent'} onClick={() => setOrder('urgent')}>
              緊急の印 → 古い順
            </button>
            <button type="button" aria-pressed={order === 'kana'} onClick={() => setOrder('kana')}>
              カナの順
            </button>
          </span>
          <span className={styles.sub}>氏名・生年月日・患者IDは、ファイルに書かれたものです。</span>
          <span className={styles.spacer} />
          <OpenByNumber onOpenReport={onOpenReport} />
        </div>
        {/* ③ 知らせ */}
        {linked !== null && doneShown && (
          <NoticeArea ref={doneRef}>
            <Notice kind="done">
              <span className={styles.line}>
                <span>
                  {linked.name}（患者ID <PatientNumber value={linked.patientNumber} />）に結び付けました。確認する医師：{linked.reviewer}
                </span>
                <Button onClick={() => onOpenReport(linked.reportId)}>この結び付けを開く</Button>
              </span>
            </Notice>
          </NoticeArea>
        )}
        {(failed !== null || cut) && (
          <NoticeArea>
            {failed === 'other' && <Notice kind="error">照合できなかった結果を読み込めませんでした（結果がないのではありません）。［一覧を読み直す］を押してください。</Notice>}
            {failed === 'forbidden' && <Notice kind="error">この一覧を見る権限がありません。必要なら管理者に頼んでください。</Notice>}
            {cut && (
              <Notice kind="warning">
                {data.list.totalCount}件のうち {data.list.items.length}件だけを出しています。ここに見つからなくても、残っていないとは限りません。
              </Notice>
            )}
          </NoticeArea>
        )}
        {/* ④ 一覧（この区画だけがスクロールする） */}
        <div className={styles.list}>
          {data === null && failed === null && (
            <p role="status" className={styles.message}>
              照合できなかった結果を読み込んでいます…
            </p>
          )}
          {data !== null && rows.length === 0 && failed === null && (
            <div className={styles.message}>
              <p>照合できなかった結果はありません。</p>
              {searched !== null && <p>この患者の結果は、まだ届いていないことがあります。患者に連絡する前に、検査会社に問い合わせてください。</p>}
            </div>
          )}
          {rows.length > 0 && (
            <Table
              caption={`照合できなかった結果（${order === 'kana' ? 'カナの順' : '緊急の印・古い順'}）。↑↓ で行を選び、Enter で患者を選んで結び付けます`}
              captionHidden
              columns={columns}
              rows={rows}
              rowKey={(r) => r.reportId}
              rowLabel={(r) => `${r.subject.name !== '' ? r.subject.name : '氏名：書かれていない'}  ${r.subject.nameKana}  受付番号 ${r.accessionNo}  採取 ${formatDate(r.collectedOn)}`}
              emptyText="照合できなかった結果はありません。"
              selectedKey={selectedId}
              onSelect={select}
              onRowFocus={(r) => {
                // 戻った行にはフォーカスだけを置き、選んだ状態にしない（自分で選んでから進む。13.2 の6）
                if (r.reportId !== focusRow?.key) select(r)
              }}
              focusRequest={focusRow}
              onFocusRequestHandled={() => setFocusRow(null)}
              onOpen={(r) => onLink(r.reportId)}
            />
          )}
        </div>
        {/* ⑤ 選んだ行の帯 */}
        <section aria-label="選んだ行の操作" className={styles.band}>
          <span role="status">
            {selected !== null ? (
              <SelectedRow row={selected} />
            ) : gone ? (
              '選んでいた結果は、一覧からなくなりました（ほかの職員が結び付けたことがあります）。'
            ) : (
              '結果を選んでいません。一覧の行を選んでください。'
            )}
          </span>
          <span className={styles.bandActions}>
            <Button variant="primary" disabled={selected === null} onClick={() => selected !== null && onLink(selected.reportId)}>
              患者を選んで結び付ける
            </Button>
            <Button disabled={selected === null} onClick={() => selected !== null && onOpenReport(selected.reportId)}>
              報告を開く
            </Button>
          </span>
        </section>
      </ZeroLook>
    </section>
  )
}

/** 行の印（ui-guidelines.md 4節）。緊急の印のある行に「検査会社の印あり」は重ねない（緊急も検査会社の印の1つ）。 */
function RowMarks({ row }: { row: UnmatchedRow }) {
  return (
    <span className={styles.cell}>
      {row.hasUrgentFlag && <Mark kind="caution">検査会社の緊急の印あり</Mark>}
      {!row.hasUrgentFlag && row.hasAbnormalFlag && <Mark kind="neutral">検査会社の印あり</Mark>}
      {row.blocked && <Mark kind="caution">取り込めていない訂正あり</Mark>}
    </span>
  )
}

/** 選んだ行の、ファイルに書かれた患者の情報（結び付ける相手の患者ではない）。 */
function SelectedRow({ row }: { row: UnmatchedRow }) {
  const s = row.subject
  return (
    <>
      <span>
        選んだ行：ファイルの氏名 <strong>{s.name !== '' ? s.name : notWritten}</strong>
        {s.nameKana !== '' && `（${s.nameKana}）`}　<span className={styles.mono}>{s.birthDate !== '' ? formatDate(s.birthDate) : '生年月日なし'}</span>　{fileSexText(s.sex)}　採取 {monthDay(row.collectedOn)}{'　'}
        {itemsText(row.itemNames)}　受付番号 <span className={`${styles.mono} ${styles.breakAll}`}>{row.accessionNo}</span>
      </span>
      {row.hasUrgentFlag && <span className={styles.block}>{urgentAdvice}</span>}
    </>
  )
}

function Searched({ patient: p, onBackToTask }: { patient: SearchedPatient; onBackToTask: () => void }) {
  return (
    <section aria-label="探している患者" className={styles.target}>
      <span>探している患者（継続管理の作業「検査の結果なし」から）</span>
      <span className={styles.line}>
        <span className={styles.targetWho}>
          {p.name ?? '氏名は分かりません'}
          {p.kana !== null && `（${p.kana}）`}　{p.birthDate !== null ? formatBirth(p.birthDate, p.age ?? undefined) : '生年月日は分かりません'}　{isSex(p.gender) ? sexLabels[p.gender] : '性別不明'}　患者ID{' '}
          <PatientNumber value={p.patientNumber} />
        </span>
        <span className={styles.spacer} />
        <Button onClick={onBackToTask}>作業に戻る</Button>
      </span>
      <span className={styles.sub}>
        下の一覧は、この患者に絞っていません。氏名の書き方や患者IDが違うことがあるので、生年月日でも探してください。見つからなければ、検査会社に問い合わせてください。
      </span>
    </section>
  )
}

/** 受付番号で報告を開く（自動で結び付いた報告も開ける。検査会社からの電話の受付番号で探すため）。 */
function OpenByNumber({ onOpenReport }: { onOpenReport: (reportId: string) => void }) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const round = useRef(0)
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [answer, setAnswer] = useState<{ kind: 'none' | 'empty' | 'failed' | 'invalid' } | { kind: 'many'; found: readonly FoundReport[] } | null>(null)
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (busy) return
    const accessionNo = text.normalize('NFKC').trim()
    if (accessionNo === '') {
      setAnswer({ kind: 'empty' })
      return
    }
    const mine = ++round.current
    // 待っている間に番号を書き直したら、前の番号の答えを使わない。
    const current = () => alive.current && mine === round.current
    setBusy(true)
    setAnswer(null)
    try {
      const r = await searchReports(accessionNo)
      if (!current()) return
      if (!r.ok) setAnswer({ kind: r.problem.status === 400 ? 'invalid' : 'failed' })
      else if (r.value.length === 0) setAnswer({ kind: 'none' })
      else if (r.value.length === 1) onOpenReport(r.value[0].reportId)
      else setAnswer({ kind: 'many', found: r.value })
    } catch (error) {
      if (error instanceof UnauthorizedError) env.onUnauthorized()
      if (error instanceof ForbiddenError) env.onForbidden()
      if (current()) setAnswer({ kind: 'failed' })
    } finally {
      if (alive.current) setBusy(false)
    }
  }
  return (
    <form className={styles.stack} onSubmit={(e) => void submit(e)} noValidate>
      <span className={styles.accession}>
        <span aria-hidden="true" className={styles.nowrap}>
          受付番号で報告を開く
        </span>
        <TextField
          label="受付番号で報告を開く"
          labelHidden
          numeric
          size={18}
          autoComplete="off"
          value={text}
          onChange={(e) => {
            round.current++
            setText(e.target.value)
            setAnswer(null)
          }}
        />
        <Button type="submit" aria-disabled={busy || undefined}>
          開く
        </Button>
      </span>
      {answer !== null && answer.kind !== 'many' && (
        <span role="status">
          {answer.kind === 'none'
            ? 'この受付番号の報告はありません。'
            : answer.kind === 'empty'
              ? '受付番号を入れてください。'
              : answer.kind === 'invalid'
                ? '受付番号の形が正しくありません。'
                : '報告を読み込めませんでした。もう一度［開く］を押してください。'}
        </span>
      )}
      {answer !== null && answer.kind === 'many' && <ReportChoices found={answer.found} onOpenReport={onOpenReport} />}
    </form>
  )
}
