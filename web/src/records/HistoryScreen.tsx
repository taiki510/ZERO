// 画面H：過去の記録（受付をまたぐ時系列。REQ-302 の1・2・4・6。docs/specs/record-history.md）。
// 開いている患者（帯2と同じ患者）の記録だけを読む。要求には患者IDを入れ、応答の患者IDと各行の患者IDが開いている患者と違えば、何も出さない
// （取り違えを防ぐ。HZ-006・007）。患者を切り替えたら Workspace がこの画面を作り直し（key に患者と開いた回の印）、
// 遅れて届いた前の応答は、他の画面（ListScreens・ExamScreen）と同じ effect の live の印で捨て、描画のときも頼んだ条件の印で照らす。
// 開いている患者の共通の読み（useBackgroundRead）は使わない：60秒ごとの自動の読み直しと refresh の口が前提で、ここで使うと
// 読むたびに閲覧の記録（REQ-704）が増えるか、サーバーに新しい口が要る。読むだけで、記録を変えない。表示は記録の内容を変えず、目標値との比較・判断・推奨を足さない（REQ-302 の6）。
import { useCallback, useEffect, useState } from 'react'
import { staffName, type PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatPatientNumber } from '../patients/format'
import { Notice } from '../patients/ui'
import { describeHistoryFilter, professionLabels, recordTypeLabels, formatDateTime } from './historyFormat'
import {
  fetchRecordHistory,
  noHistoryFilter,
  soapFields,
  soapLabels,
  type HistoryFilter,
  type HistoryProfession,
  type HistoryRecordType,
  type HistoryRow,
  type RecordHistory,
} from './api'

type Props = {
  /** 帯2で開いている患者。要求の患者IDはこの患者。 */
  patient: PatientDetail
  /** この患者を開いたときに選んだ理由（なければ null）。 */
  accessReason: string | null
}

type Result = { kind: 'ok'; history: RecordHistory } | { kind: 'failed'; message: string }

/** 読んだ結果と、それを頼んだときの条件の印。いまの条件の印と違う結果は「読み込み中」として扱い、出さない。 */
type State = { for: string; result: Result } | null

export function HistoryScreen({ patient, accessReason }: Props) {
  const failure = useFailureText()
  const [draftFilter, setDraftFilter] = useState<HistoryFilter>(noHistoryFilter)
  const [filter, setFilter] = useState<HistoryFilter>(noHistoryFilter)
  const [state, setState] = useState<State>(null)
  const [rangeError, setRangeError] = useState<string | null>(null)
  const [reload, setReload] = useState(0)
  const requestKey = JSON.stringify([patient.patientId, accessReason, filter, reload])

  useEffect(() => {
    // 絞り込みを変えた・やり直した・患者が変わったときは、この effect の後始末で live が false になり、前に頼んだ応答を捨てる。
    let live = true
    fetchRecordHistory(patient.patientId, accessReason, filter)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setState({ for: requestKey, result: { kind: 'failed', message: r.problem.status === 404 ? 'この患者の記録を開けませんでした。患者を探し直してください。' : '過去の記録を読み込めませんでした。時間をおいてもう一度試してください。' } })
          return
        }
        // 開いている患者と違う記録が混ざっていたら、何も出さない（取り違えを防ぐ）。
        const h = r.value
        if (h.patientId !== patient.patientId || h.records.some((x) => x.patientId !== patient.patientId) || h.otherDrafts.some((x) => x.patientId !== patient.patientId)) {
          setState({ for: requestKey, result: { kind: 'failed', message: '開いている患者と違う記録が返ったため、表示しません。患者を開き直してください。' } })
          return
        }
        setState({ for: requestKey, result: { kind: 'ok', history: h } })
      })
      .catch((error: unknown) => {
        if (!live) return
        setState({ for: requestKey, result: { kind: 'failed', message: failure(error, '過去の記録を読み込めませんでした') } })
      })
    return () => {
      live = false
    }
  }, [patient.patientId, accessReason, filter, reload, failure, requestKey])

  const current = state !== null && state.for === requestKey ? state.result : null

  const apply = useCallback(() => {
    if (draftFilter.from !== '' && draftFilter.to !== '' && draftFilter.from > draftFilter.to) {
      setRangeError('期間の終わりは、始まりと同じかそれより後の日にしてください。')
      return
    }
    setRangeError(null)
    setFilter(draftFilter)
  }, [draftFilter])

  const appliedText = describeHistoryFilter(filter)
  const pending = JSON.stringify(draftFilter) !== JSON.stringify(filter)

  const clear = () => {
    setRangeError(null)
    setDraftFilter(noHistoryFilter)
    setFilter(noHistoryFilter)
  }

  return (
    <section aria-labelledby="history-screen-title">
      <h1 id="history-screen-title" tabIndex={-1}>
        過去の記録：{patient.name}（患者ID {formatPatientNumber(patient.patientNumber)}）
      </h1>
      <form
        className="history-filter"
        aria-label="記録の絞り込み"
        onSubmit={(e) => {
          e.preventDefault()
          apply()
        }}
      >
        <label>
          職種
          <select value={draftFilter.profession} onChange={(e) => setDraftFilter({ ...draftFilter, profession: e.target.value as HistoryProfession | '' })}>
            <option value="">すべて</option>
            {(Object.keys(professionLabels) as HistoryProfession[]).map((p) => (
              <option key={p} value={p}>
                {professionLabels[p]}
              </option>
            ))}
          </select>
        </label>
        <label>
          記録の種類
          <select value={draftFilter.recordType} onChange={(e) => setDraftFilter({ ...draftFilter, recordType: e.target.value as HistoryRecordType | '' })}>
            <option value="">すべて</option>
            {(Object.keys(recordTypeLabels) as HistoryRecordType[]).map((t) => (
              <option key={t} value={t}>
                {recordTypeLabels[t]}
              </option>
            ))}
          </select>
        </label>
        <label>
          診療の日（から）
          <input type="date" value={draftFilter.from} onChange={(e) => setDraftFilter({ ...draftFilter, from: e.target.value })} />
        </label>
        <label>
          診療の日（まで）
          <input type="date" value={draftFilter.to} onChange={(e) => setDraftFilter({ ...draftFilter, to: e.target.value })} />
        </label>
        <button type="submit" className="primary">
          絞り込む
        </button>
        <button type="button" onClick={clear}>
          絞り込みをやめる
        </button>
      </form>
      {rangeError !== null && <Notice kind="error">{rangeError}</Notice>}
      {/* 一覧に当てている条件を、欄の値とは別に文字で出す（UI-6-10）。欄を変えて［絞り込む］を押していないときは、そのことも出す。 */}
      <p className="history-applied" aria-live="polite">
        一覧の絞り込み：{appliedText ?? 'なし（すべての記録）'}
      </p>
      {pending && (
        <Notice kind="warning">
          欄の条件は、まだ一覧に当てていません。下の一覧は「{appliedText ?? '絞り込みなし'}」の条件のものです。欄の条件で見るには［絞り込む］を押してください。
        </Notice>
      )}
      {current === null && <p role="status">過去の記録を読み込んでいます…</p>}
      {current?.kind === 'failed' && current.message !== '' && (
        <>
          <Notice kind="error">{current.message}</Notice>
          <button type="button" onClick={() => setReload((n) => n + 1)}>
            もう一度読み込む
          </button>
        </>
      )}
      {current?.kind === 'ok' && <HistoryList history={current.history} appliedText={appliedText} />}
    </section>
  )
}

function HistoryList({ history, appliedText }: { history: RecordHistory; appliedText: string | null }) {
  return (
    <>
      {history.otherDrafts.length > 0 && (
        <Notice kind="info">
          他の職員の下書き（未確定）があります：{history.otherDrafts.map((d) => staffName(d.author)).join('、')}。中身は書いた職員だけが見られます。
        </Notice>
      )}
      {history.records.length === 0 ? (
        <p>{appliedText !== null ? `条件（${appliedText}）に合う記録はありません。` : 'この患者の確定した記録はまだありません。'}</p>
      ) : (
        <ol className="history-list" aria-label="記録（診療の日時の新しい順）">
          {history.records.map((row) => (
            <li key={`${row.recordId}:${row.versionId ?? 'draft'}`}>
              <HistoryItem row={row} />
            </li>
          ))}
        </ol>
      )}
      {history.truncated && <Notice kind="warning">記録が多いため、新しいほうから一部だけを出しています。期間を絞ってください。</Notice>}
    </>
  )
}

function HistoryItem({ row }: { row: HistoryRow }) {
  const draft = row.status === 'draft'
  return (
    <article className={draft ? 'finalized-record history-draft' : 'finalized-record'} data-record-id={row.recordId} data-patient-id={row.patientId} data-version-id={row.versionId ?? ''}>
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels[row.recordType]}　
        <span className="history-status">{draft ? '下書き（あなたの下書き・未確定）' : '確定'}</span>
      </h3>
      <p>
        書いた職員：{staffName(row.author)}（{professionLabels[row.profession]}）
        {row.finalizedBy !== null && row.finalizedAt !== null && <>　確定：{staffName(row.finalizedBy)} {formatDateTime(row.finalizedAt)}</>}
      </p>
      {soapFields.map((f) => (
        <div key={f}>
          <h4>{soapLabels[f]}</h4>
          <p className="soap-text">{row[f] === '' ? '（空）' : row[f]}</p>
        </div>
      ))}
    </article>
  )
}
