// 検査結果の取り込み（LI1。docs/specs/lab-results-import.md 13.3・13.4。見本 design/mocks/li-import.html・li-rejected.html）。
// - 全部か無しかで、同じファイルは二重に入らないので、確かめの窓は出さない（13.3）。
// - 応答がない・5xx のときに「1件も取り込まれていない」と書かない（入り終えた後に通信が切れたことがある。HZ-522）。
// - requestId はファイルを選んだときに作る。同じファイルの送り直しは同じ requestId、選び直したら新しい requestId。
// - 取り込んでいる間に画面を移っても要求は取り消さない。結果は「これまでの取り込み」に残る。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, formatDateTime, formatTime, Notice, Panel, ZeroLook } from '../ui'
import { getImports, getUnmatchedCount, postImport, searchReports, type FoundReport, type Imported, type ImportHistoryRow, type Rejection, type UnmatchedCount } from './api'
import styles from './labMatching.module.css'
import { ReportChoices } from './parts'
import { useAlive } from './reader'
import { monthDayTime, rejectionNext, rejectionReason, staffText, urgentAdvice } from './text'

type Chosen = { readonly file: File; readonly requestId: string }

type Result =
  /** left は、取り込んだ後に数え直した一覧全体の件数（読めなければ failed）。 */
  | { readonly kind: 'imported'; readonly value: Imported; readonly fileName: string; readonly left: UnmatchedCount | 'failed' }
  | { readonly kind: 'rejected'; readonly rejection: Rejection }
  | { readonly kind: 'unknown'; readonly offline: boolean }
  | { readonly kind: 'reselect' }
  | { readonly kind: 'forbidden' }

type Props = {
  onOpenUnmatched: () => void
  /** 拒まれた訂正の報告を開く（LM3）。 */
  onOpenReport: (reportId: string) => void
  /** 取り込みが終わった（左の列の件数を読み直す）。 */
  onChanged: () => void
}

function sizeText(bytes: number): string {
  return bytes < 1024 ? `${bytes} バイト` : `${Math.ceil(bytes / 1024).toLocaleString('ja-JP')} KiB`
}

export function LabImportScreen({ onOpenUnmatched, onOpenReport, onChanged }: Props) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const [chosen, setChosen] = useState<Chosen | null>(null)
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<Result | null>(null)
  const [history, setHistory] = useState<{ rows: readonly ImportHistoryRow[] | null; failed: boolean }>({ rows: null, failed: false })
  const fileRef = useRef<HTMLInputElement>(null)
  const resultRef = useRef<HTMLHeadingElement>(null)
  const sending = useRef(false)

  const loadHistory = useCallback(async () => {
    try {
      const r = await getImports()
      setHistory((h) => (r.ok ? { rows: r.value, failed: false } : { ...h, failed: true }))
    } catch (e) {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      setHistory((h) => ({ ...h, failed: true }))
    }
  }, [env])
  useEffect(() => {
    void (async () => {
      await loadHistory()
    })()
  }, [loadHistory])

  // 結果が出たら「取り込みの結果」の見出しへフォーカスを移す（UI-6-5。押したボタンは押せなくなっている）。
  useLayoutEffect(() => {
    if (result !== null) resultRef.current?.focus()
  }, [result])

  const choose = (file: File | undefined) => {
    if (file === undefined) return
    setChosen({ file, requestId: crypto.randomUUID() })
    // 前のファイルの結果を残すと、選び直したファイルの結果と読める。
    setResult(null)
  }

  const send = async () => {
    if (chosen === null || sending.current) return
    sending.current = true
    setBusy(true)
    setResult(null)
    const show = (r: Result) => {
      if (alive.current) setResult(r)
    }
    try {
      const outcome = await postImport(chosen.file, chosen.requestId)
      onChanged()
      if (outcome.kind === 'imported') {
        // 一覧の件数は、取り込んだ後に数え直す（前からのものを合わせた数）。
        const left = await getUnmatchedCount().then((r) => (r.ok ? r.value : 'failed'), () => 'failed' as const)
        show({ kind: 'imported', value: outcome.value, fileName: chosen.file.name, left })
      } else if (outcome.kind === 'rejected') show(outcome)
      else if (outcome.kind === 'reselect') show(outcome)
      else show({ kind: 'unknown', offline: false })
    } catch (e) {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      else if (e instanceof ForbiddenError) {
        env.onForbidden()
        show({ kind: 'forbidden' })
      } else {
        show({ kind: 'unknown', offline: e instanceof NetworkError })
        onChanged()
      }
    } finally {
      sending.current = false
      if (alive.current) {
        setBusy(false)
        void loadHistory()
      }
    }
  }

  return (
    <section aria-labelledby="lab-import-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="lab-import-title" className={styles.title}>
            検査結果の取り込み
          </h1>
        </div>
        <div className={styles.scroll}>
          <div className={styles.panels}>
            <Panel title="ファイルを取り込む" variant="card">
              <div className={styles.gap}>
                <div className={styles.file}>
                  <label htmlFor="lab-import-file">検査会社から届いたファイル</label>
                  <input
                    ref={fileRef}
                    id="lab-import-file"
                    type="file"
                    className="visually-hidden"
                    tabIndex={-1}
                    disabled={busy}
                    onChange={(e) => {
                      choose(e.target.files?.[0])
                      // 同じファイルを直して選び直したときも change が起きるように、欄は空に戻す（選んだファイルは状態で持つ）。
                      e.target.value = ''
                    }}
                  />
                  <Button disabled={busy} onClick={() => fileRef.current?.click()}>
                    ファイルを選ぶ
                  </Button>
                  <span className={styles.breakAll}>選んだファイル：{chosen === null ? 'なし' : `${chosen.file.name}（${sizeText(chosen.file.size)}）`}</span>
                  <Button variant="primary" disabled={chosen === null} busy={busy} busyText="取り込んでいます…" onClick={() => void send()}>
                    取り込む
                  </Button>
                </div>
                <span className={styles.sub}>1 MiB までのファイルを1つ選びます。1行でも誤りがあれば、ファイルの全部を取り込みません。</span>
              </div>
            </Panel>
            {result !== null && (
              <Panel title="取り込みの結果" variant="card" headingRef={resultRef}>
                <div className={styles.gap}>
                  <ResultNotices
                    result={result}
                    source={result.kind === 'imported' ? sourceOf(history.rows, result.value.importId) : null}
                    onRetry={() => void send()}
                    onOpenUnmatched={onOpenUnmatched}
                    onOpenReport={onOpenReport}
                  />
                </div>
              </Panel>
            )}
            <History rows={history.rows} failed={history.failed} onReload={() => void loadHistory()} />
          </div>
        </div>
      </ZeroLook>
    </section>
  )
}

/** 取り込んだ検査会社の名前。取り込みの応答（7.2）は名前を持たないので、「これまでの取り込み」の同じ取り込みの行から出す。 */
function sourceOf(rows: readonly ImportHistoryRow[] | null, importId: string): string | null {
  const row = rows?.find((r) => r.id === importId)
  return row?.kind === 'imported' ? row.sourceName : null
}

function ResultNotices({
  result,
  source,
  onRetry,
  onOpenUnmatched,
  onOpenReport,
}: {
  result: Result
  source: string | null
  onRetry: () => void
  onOpenUnmatched: () => void
  onOpenReport: (reportId: string) => void
}) {
  switch (result.kind) {
    case 'imported':
      return <ImportedNotices value={result.value} left={result.left} fileName={result.fileName} source={source} onOpenUnmatched={onOpenUnmatched} />
    case 'rejected':
      return <RejectedNotice rejection={result.rejection} onOpenReport={onOpenReport} />
    case 'unknown':
      return (
        <Notice kind="error">
          <span className={styles.stack}>
            <span>取り込みが終わったか、確かめられませんでした{result.offline ? '（通信が切れました）' : ''}。</span>
            <span>ファイルの一部だけが入ることはありません。［もう一度取り込む］を押してください。すでに入っていた場合も、二重には入りません。</span>
            <Button variant="primary" onClick={onRetry}>
              もう一度取り込む
            </Button>
          </span>
        </Notice>
      )
    case 'reselect':
      return <Notice kind="error">取り込めませんでした。ファイルを選び直してください。</Notice>
    case 'forbidden':
      return <Notice kind="error">この操作の権限がありません。必要なら管理者に頼んでください。</Notice>
  }
}

function ImportedNotices({ value: v, left, fileName, source, onOpenUnmatched }: { value: Imported; left: UnmatchedCount | 'failed'; fileName: string; source: string | null; onOpenUnmatched: () => void }) {
  const unmatched = v.alreadyImported ? 0 : v.unmatchedCount
  const urgent = left !== 'failed' && left.urgentCount > 0 ? `（うち検査会社の緊急の印あり ${left.urgentCount}件）` : ''
  const advice = left !== 'failed' && left.urgentCount > 0 ? <span>{urgentAdvice}</span> : null
  return (
    <>
      {v.alreadyImported ? (
        <Notice kind="info">
          このファイルは、{formatDateTime(v.importedAt)} に{staffText(v.importedBy)}が取り込み済みです。今回は何も足していません。
        </Notice>
      ) : (
        <Notice kind="done">
          取り込みました（{formatTime(v.importedAt)}）。{source !== null && `${source}　`}
          <span className={styles.breakAll}>{fileName}</span>　報告 {v.reportCount}件：自動で結び付いた {v.linkedCount}件、照合できなかった {v.unmatchedCount}件、訂正 {v.correctedReportCount}件、取り込み済み{' '}
          {v.duplicateReportCount}件
        </Notice>
      )}
      {unmatched > 0 && (
        <Notice kind="warning">
          <span className={styles.stack}>
            <span>
              <strong>照合できなかった結果が {unmatched}件あります。</strong>どの患者にも結び付いていないので、医師には届いていません。
            </span>
            <span>
              {left === 'failed' ? '一覧の全体の件数は、読み込めませんでした。' : `一覧には、前からのものと合わせて ${left.totalCount}件あります${urgent}。`}
            </span>
            {advice}
            <Button variant="primary" onClick={onOpenUnmatched}>
              照合できなかった結果を開く
            </Button>
          </span>
        </Notice>
      )}
      {unmatched === 0 && (left === 'failed' || left.totalCount > 0) && (
        <Notice kind="info">
          <span className={styles.stack}>
            <span>{left === 'failed' ? '照合できなかった結果の件数を、読み込めませんでした。一覧で確かめてください。' : `一覧には、前からのものが ${left.totalCount}件残っています。${left.urgentCount > 0 ? `うち検査会社の緊急の印あり ${left.urgentCount}件。` : ''}`}</span>
            {advice}
            <Button onClick={onOpenUnmatched}>照合できなかった結果を開く</Button>
          </span>
        </Notice>
      )}
    </>
  )
}

/** 拒まれたとき（13.4 の5つの段）。どの符号でも、1件も入っていないことを先に書く。 */
function RejectedNotice({ rejection, onOpenReport }: { rejection: Rejection; onOpenReport: (reportId: string) => void }) {
  return (
    <Notice kind="error">
      <span className={styles.stack}>
        <strong>取り込めませんでした。このファイルの結果は、1件も取り込まれていません。</strong>
        <span>理由：{rejectionReason(rejection)}。</span>
        <span>次にすること：{rejectionNext(rejection.code)}</span>
        <span>緊急の結果は、検査会社からの連絡で別に扱ってください。</span>
        {rejection.accessionNo !== null && <OpenByAccession accessionNo={rejection.accessionNo} onOpenReport={onOpenReport} />}
      </span>
    </Notice>
  )
}

/** 受付番号の報告を開くボタン。拒否の応答は報告の ID を持たないので、受付番号で引く（番号は本文で送る）。 */
function OpenByAccession({ accessionNo, onOpenReport }: { accessionNo: string; onOpenReport: (reportId: string) => void }) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const [state, setState] = useState<'idle' | 'busy' | 'failed' | 'none' | readonly FoundReport[]>('idle')
  const open = async () => {
    setState('busy')
    try {
      const r = await searchReports(accessionNo)
      if (!alive.current) return
      if (!r.ok) setState('failed')
      else if (r.value.length === 0) setState('none')
      else if (r.value.length === 1) onOpenReport(r.value[0].reportId)
      else setState(r.value)
    } catch (e) {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      if (alive.current) setState('failed')
    }
  }
  return (
    <>
      <Button busy={state === 'busy'} busyText="報告を探しています…" onClick={() => void open()}>
        受付番号 {accessionNo} の報告を開く
      </Button>
      {state === 'failed' && <span role="status">報告を読み込めませんでした。もう一度押してください。</span>}
      {state === 'none' && <span role="status">この受付番号の報告はありません。</span>}
      {typeof state === 'object' && <ReportChoices found={state} onOpenReport={onOpenReport} />}
    </>
  )
}

/** これまでの取り込み（7.1）。取り込めなかった行も同じ並びに出し、次の職員がまだ入っていないファイルに気づけるようにする。 */
function History({ rows, failed, onReload }: { rows: readonly ImportHistoryRow[] | null; failed: boolean; onReload: () => void }) {
  return (
    <Panel
      title="これまでの取り込み"
      variant="card"
      // 並びの注は、並びがあるときだけ出す（読めないときに件数と読める数字を残さない）
      actions={rows !== null && rows.length > 0 ? <span className={styles.sub}>新しい順に20件まで。件数は、取り込んだときの数です</span> : undefined}
    >
      <div className={styles.gap}>
        {failed && (
          <Notice kind="error">
            <span className={styles.line}>
              <span>これまでの取り込みを読み込めませんでした（取り込みがないのではありません）。{rows !== null && '下は前に読んだ内容です。'}</span>
              <Button onClick={onReload}>もう一度読み込む</Button>
            </span>
          </Notice>
        )}
        {rows === null && !failed && <p role="status">これまでの取り込みを読み込んでいます…</p>}
        {rows !== null && rows.length === 0 && !failed && <p>取り込みはまだありません。</p>}
        {rows !== null && rows.length > 0 && (
          <div className={styles.tableScroll}>
            <table className={styles.table} aria-label="これまでの取り込み">
              <thead>
                <tr>
                  <th scope="col">日時</th>
                  <th scope="col">職員</th>
                  <th scope="col">結果</th>
                  <th scope="col">検査会社・ファイル</th>
                  <th scope="col" className={styles.num}>
                    報告
                  </th>
                  <th scope="col" className={styles.num}>
                    自動で結び付いた
                  </th>
                  <th scope="col" className={styles.num}>
                    照合できなかった
                  </th>
                  <th scope="col" className={styles.num}>
                    訂正
                  </th>
                  <th scope="col" className={styles.num}>
                    取り込み済み
                  </th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.id}>
                    <td className={`${styles.mono} ${styles.nowrap}`}>{monthDayTime(r.at)}</td>
                    <td className={styles.nowrap}>{staffText(r.by)}</td>
                    {r.kind === 'rejected' ? (
                      <>
                        <td className={styles.nowrap}>
                          <strong>取り込めなかった</strong>
                        </td>
                        <td colSpan={6} className={styles.breakAll}>
                          {rejectionReason(r)}
                        </td>
                      </>
                    ) : (
                      <>
                        <td className={styles.nowrap}>取り込んだ</td>
                        <td className={styles.breakAll}>
                          {r.sourceName}
                          <span className={`${styles.block} ${styles.sub}`}>{r.fileName}</span>
                        </td>
                        <td className={styles.num}>{r.reportCount}件</td>
                        <td className={styles.num}>{r.linkedCount}件</td>
                        <td className={styles.num}>{r.unmatchedCount}件</td>
                        <td className={styles.num}>{r.correctedReportCount}件</td>
                        <td className={styles.num}>{r.duplicateReportCount}件</td>
                      </>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </Panel>
  )
}
