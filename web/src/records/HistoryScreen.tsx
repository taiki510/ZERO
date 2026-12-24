// 画面H：過去の記録（受付をまたぐ時系列。REQ-302 の1・2・4・6。docs/specs/record-history.md）。
// 開いている患者（帯2と同じ患者）の記録だけを読む。要求には患者IDを入れ、応答の患者IDと各行の患者IDが開いている患者と違えば、何も出さない
// （取り違えを防ぐ。HZ-006・007）。患者を切り替えたら Workspace がこの画面を作り直し（key に患者と開いた回の印）、
// 遅れて届いた前の応答は、他の画面（ListScreens・ExamScreen）と同じ effect の live の印で捨て、描画のときも頼んだ条件の印で照らす。
// 開いている患者の共通の読み（useBackgroundRead）は使わない：60秒ごとの自動の読み直しと refresh の口が前提で、ここで使うと
// 読むたびに閲覧の記録（REQ-704）が増えるか、サーバーに新しい口が要る。読むだけで、記録を変えない。表示は記録の内容を変えず、目標値との比較・判断・推奨を足さない（REQ-302 の6）。
import { useCallback, useEffect, useRef, useState } from 'react'
import { staffName, type PatientDetail, type StaffRef } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatPatientNumber } from '../patients/format'
import { formatDate, Notice, StateLabel } from '../ui'
import { ReportMarks, ReviewStateLabel } from '../labResults/LabReport'
import { describeHistoryFilter, professionLabels, recordTypeLabels, formatDateTime } from './historyFormat'
import { lineSummary } from '../prescriptions/format'
import { cancelCauseText, destinationLabels, groupBySpecimen, timingText } from '../labOrders/format'
import { formatServiceDate } from '../reception/format'
import { RequestTextList } from '../nutritionRequests/RequestParts'
import { causeText } from '../nutritionRequests/text'
import { SoapView, VersionsPanel, VoidedContent } from './CorrectionParts'
import { AddendaSection } from './AddendaParts'
import { liveAddendaBadge } from './addendumFormat'
import { PreinterviewView } from './PreinterviewView'
import quoteStyles from './quotations.module.css'
import {
  fetchRecordHistory,
  noHistoryFilter,
  type HistoryFilter,
  type HistoryProfession,
  type HistoryRecordType,
  type HistoryPreinterview,
  type HistoryLabOrder,
  type HistoryLabReport,
  type HistoryNutritionRequest,
  type HistoryPrescription,
  type HistoryPrescriptionCancellation,
  type HistoryRow,
  type RecordHistory,
} from './api'

type Props = {
  /** 帯2で開いている患者。要求の患者IDはこの患者。 */
  patient: PatientDetail
  /** この患者を開いたときに選んだ理由（なければ null）。 */
  accessReason: string | null
  /** 医師の記録を書けるか（追記の入口を出す。表示の補助で、許可はサーバーが決める。#548 の AD-1）。 */
  canWriteAddendum?: boolean
  /** 追記の下書きに保存していない入力があるかを Workspace に知らせる（別の患者を開く前などの確かめ。UI-3-8。#548 の画面の確認の必須3）。 */
  onDirtyChange?: (dirty: boolean) => void
  /** 検査結果の行の［検査結果の画面で開く］（lab-results-review.md 13.10。同じ患者の検査結果の画面 LR でその報告を開く）。なければボタンを出さない。 */
  onOpenLabReport?: (reportId: string) => void
}

type Result = { kind: 'ok'; history: RecordHistory } | { kind: 'failed'; message: string }

/**
 * 読んだ結果と、それを頼んだときの条件の印（for）と、読み直しの回を除いた条件の印（cond）。いまの条件の印と違う結果は「読み込み中」として扱い、出さない。
 * ただし、追記の操作の後の読み直し（患者・理由・絞り込みが同じで、回だけが違う）の間は、前の一覧を出したままにする。一覧を作り直すと、
 * 操作の結果の知らせ・書きかけの追記の下書き・画面の位置が消えるため（#548 の画面の確認の必須2・3）。
 */
type State = { for: string; cond: string; result: Result } | null

export function HistoryScreen({ patient, accessReason, canWriteAddendum = false, onDirtyChange, onOpenLabReport }: Props) {
  const failure = useFailureText()
  const [draftFilter, setDraftFilter] = useState<HistoryFilter>(noHistoryFilter)
  const [filter, setFilter] = useState<HistoryFilter>(noHistoryFilter)
  const [state, setState] = useState<State>(null)
  const [rangeError, setRangeError] = useState<string | null>(null)
  const [reload, setReload] = useState(0)
  const requestKey = JSON.stringify([patient.patientId, accessReason, filter, reload])
  const condKey = JSON.stringify([patient.patientId, accessReason, filter])

  // 追記の下書きの書きかけ（元の記録ごと）。画面X と同じく、Workspace の「保存していない入力」の確かめに届ける。
  const [addendaDirty, setAddendaDirty] = useState<ReadonlySet<string>>(new Set())
  const addendaDirtyOf = useCallback(
    (recordId: string) => (d: boolean) =>
      setAddendaDirty((prev) => {
        if (prev.has(recordId) === d) return prev
        const next = new Set(prev)
        if (d) next.add(recordId)
        else next.delete(recordId)
        return next
      }),
    [],
  )
  useEffect(() => {
    onDirtyChange?.(addendaDirty.size > 0)
  }, [addendaDirty, onDirtyChange])
  // 画面を閉じたら、書きかけはなくなる（下書きの部品の後始末は、閉じかけのこの画面の状態には届かないため、ここで知らせる）。
  const dirtyChange = useRef(onDirtyChange)
  useEffect(() => {
    dirtyChange.current = onDirtyChange
  })
  useEffect(() => () => dirtyChange.current?.(false), [])

  useEffect(() => {
    // 絞り込みを変えた・やり直した・患者が変わったときは、この effect の後始末で live が false になり、前に頼んだ応答を捨てる。
    let live = true
    fetchRecordHistory(patient.patientId, accessReason, filter)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setState({ for: requestKey, cond: condKey, result: { kind: 'failed', message: r.problem.status === 404 ? 'この患者の記録を開けませんでした。患者を探し直してください。' : '過去の記録を読み込めませんでした。時間をおいてもう一度試してください。' } })
          return
        }
        // 開いている患者と違う記録が混ざっていたら、何も出さない（取り違えを防ぐ）。
        const h = r.value
        if (h.patientId !== patient.patientId || h.records.some((x) => x.patientId !== patient.patientId) || h.prescriptions.some((x) => x.patientId !== patient.patientId) || h.labOrders.some((x) => x.patientId !== patient.patientId) || h.labReports.some((x) => x.patientId !== patient.patientId) || h.nutritionRequests.some((x) => x.patientId !== patient.patientId) || h.preinterviews.some((x) => x.patientId !== patient.patientId) || h.otherDrafts.some((x) => x.patientId !== patient.patientId)) {
          setState({ for: requestKey, cond: condKey, result: { kind: 'failed', message: '開いている患者と違う記録が返ったため、表示しません。患者を開き直してください。' } })
          return
        }
        setState({ for: requestKey, cond: condKey, result: { kind: 'ok', history: h } })
      })
      .catch((error: unknown) => {
        if (!live) return
        setState({ for: requestKey, cond: condKey, result: { kind: 'failed', message: failure(error, '過去の記録を読み込めませんでした') } })
      })
    return () => {
      live = false
    }
  }, [patient.patientId, accessReason, filter, reload, failure, requestKey, condKey])

  const fresh = state !== null && state.for === requestKey
  const current = fresh ? state.result : state !== null && state.cond === condKey && state.result.kind === 'ok' ? state.result : null
  const rereading = !fresh && current !== null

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
        <label>
          <input type="checkbox" checked={draftFilter.includeVoided === true} onChange={(e) => setDraftFilter({ ...draftFilter, includeVoided: e.target.checked })} />
          取消を表示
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
      {rereading && <p role="status">過去の記録を読み直しています…</p>}
      {current?.kind === 'failed' && current.message !== '' && (
        <>
          <Notice kind="error">{current.message}</Notice>
          <button type="button" onClick={() => setReload((n) => n + 1)}>
            もう一度読み込む
          </button>
        </>
      )}
      {current?.kind === 'ok' && <HistoryList history={current.history} appliedText={appliedText} patient={patient} accessReason={accessReason} canWriteAddendum={canWriteAddendum} onChanged={() => setReload((n) => n + 1)} dirtyOf={addendaDirtyOf} onOpenLabReport={onOpenLabReport} />}
    </section>
  )
}

type Entry =
  | { readonly kind: 'record'; readonly row: HistoryRow }
  | { readonly kind: 'prescription'; readonly row: HistoryPrescription }
  | { readonly kind: 'preinterview'; readonly row: HistoryPreinterview }
  | { readonly kind: 'lab-order'; readonly row: HistoryLabOrder }
  | { readonly kind: 'lab-report'; readonly row: HistoryLabReport }
  | { readonly kind: 'nutrition-request'; readonly row: HistoryNutritionRequest }

/** 記録と処方を、診療の日時の新しい順に並べ合わせる（サーバーの並びと同じ。同じ時刻は、並べ合わせる前の順のまま）。 */
function mergeEntries(history: RecordHistory): Entry[] {
  const all: Entry[] = [
    ...history.records.map((row): Entry => ({ kind: 'record', row })),
    ...history.prescriptions.map((row): Entry => ({ kind: 'prescription', row })),
    ...history.preinterviews.map((row): Entry => ({ kind: 'preinterview', row })),
    ...history.labOrders.map((row): Entry => ({ kind: 'lab-order', row })),
    ...history.labReports.map((row): Entry => ({ kind: 'lab-report', row })),
    ...history.nutritionRequests.map((row): Entry => ({ kind: 'nutrition-request', row })),
  ]
  return all.sort((a, b) => Date.parse(b.row.clinicalAt) - Date.parse(a.row.clinicalAt))
}

function HistoryList({
  history,
  appliedText,
  patient,
  accessReason,
  canWriteAddendum,
  onChanged,
  dirtyOf,
  onOpenLabReport,
}: {
  history: RecordHistory
  appliedText: string | null
  patient: PatientDetail
  accessReason: string | null
  canWriteAddendum: boolean
  onChanged: () => void
  dirtyOf: (recordId: string) => (dirty: boolean) => void
  onOpenLabReport?: (reportId: string) => void
}) {
  const entries = mergeEntries(history)
  const omittedText = history.omittedItemTypes.length === 0 ? null : history.omittedItemTypes.map((t) => (t === 'preinterview' ? '予診の一部（身長・体重のほか）' : t === 'lab-report' ? '検査結果' : recordTypeLabels[t])).join('、')
  return (
    <>
      {history.otherDrafts.some((d) => d.addendumOfRecordId === null) && (
        <Notice kind="info">
          他の職員の下書き（未確定）があります：{history.otherDrafts.filter((d) => d.addendumOfRecordId === null).map((d) => staffName(d.author)).join('、')}。中身は書いた職員だけが見られます。
        </Notice>
      )}
      {omittedText !== null && <Notice kind="warning">{omittedText}は、あなたの職種ではこの一覧に出ません（{omittedText}がないという意味ではありません）。</Notice>}
      {entries.length === 0 ? (
        omittedText !== null && appliedText !== null ? null : <p>{appliedText !== null ? `条件（${appliedText}）に合う記録はありません。` : 'この患者の確定した記録はまだありません。'}</p>
      ) : (
        <ol className="history-list" aria-label="記録（診療の日時の新しい順）">
          {entries.map((e) =>
            e.kind === 'preinterview' ? (
              <li key={`pi:${e.row.versionId}`}>
                <PreinterviewView row={e.row} heading={`診療の日時 ${formatDateTime(e.row.clinicalAt)}　${recordTypeLabels.preinterview}`} />
              </li>
            ) : e.kind === 'lab-order' ? (
              <li key={`lab:${e.row.versionId}`}>
                <LabOrderItem row={e.row} />
              </li>
            ) : e.kind === 'nutrition-request' ? (
              <li key={`nr:${e.row.versionId}`}>
                <NutritionRequestItem row={e.row} />
              </li>
            ) : e.kind === 'lab-report' ? (
              <li key={`labr:${e.row.reportId}`}>
                <LabReportItem row={e.row} onOpen={onOpenLabReport} />
              </li>
            ) : e.kind === 'prescription' ? (
              <li key={`rx:${e.row.versionId}`}>
                <PrescriptionItem row={e.row} />
              </li>
            ) : (
              <li key={`${e.row.recordId}:${e.row.versionId ?? 'draft'}`}>
                <HistoryItem
                  row={e.row}
                  patient={patient}
                  accessReason={accessReason}
                  otherAddendumAuthors={history.otherDrafts.filter((d) => d.addendumOfRecordId === e.row.recordId).map((d) => d.author)}
                  canWriteAddendum={canWriteAddendum}
                  onChanged={onChanged}
                  onDirtyChange={dirtyOf(e.row.recordId)}
                  onOpenLabReport={onOpenLabReport}
                />
              </li>
            ),
          )}
        </ol>
      )}
      {history.truncated && <Notice kind="warning">記録が多いため、新しいほうから一部だけを出しています。期間を絞ってください。</Notice>}
    </>
  )
}

function statusLabel(row: HistoryRow): string {
  if (row.status === 'draft') return row.versionNumber >= 2 ? `訂正の下書き（第${row.versionNumber}版・あなたの下書き・未確定）` : '下書き（あなたの下書き・未確定）'
  if (row.voiding !== null) return `取消（取消：${staffName(row.voiding.voidedBy)} ${formatDateTime(row.voiding.voidedAt)}　理由：${row.voiding.reason}）`
  return row.versionNumber >= 2 ? `訂正あり（第${row.versionNumber}版）` : '確定'
}

function HistoryItem({
  row,
  patient,
  accessReason,
  otherAddendumAuthors,
  canWriteAddendum,
  onChanged,
  onDirtyChange,
  onOpenLabReport,
}: {
  row: HistoryRow
  patient: PatientDetail
  accessReason: string | null
  otherAddendumAuthors: readonly StaffRef[]
  canWriteAddendum: boolean
  onChanged: () => void
  onDirtyChange: (dirty: boolean) => void
  onOpenLabReport?: (reportId: string) => void
}) {
  const draft = row.status === 'draft'
  const [versionsOpen, setVersionsOpen] = useState(false)
  return (
    <article
      className={draft ? 'finalized-record history-draft' : row.voiding !== null ? 'finalized-record voided' : 'finalized-record'}
      data-record-id={row.recordId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId ?? ''}
    >
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels[row.recordType]}　
        <span className="history-status">{statusLabel(row)}</span>
        {row.rewriteOf !== null && '　書き直し（取消した記録から写した）'}
        {liveAddendaBadge(row.addenda) !== null && `　${liveAddendaBadge(row.addenda)}`}
      </h3>
      <p>
        書いた職員：{staffName(row.author)}（{professionLabels[row.profession]}）
        {row.finalizedBy !== null && row.finalizedAt !== null && <>　確定：{staffName(row.finalizedBy)} {formatDateTime(row.finalizedAt)}</>}
      </p>
      {row.voiding !== null ? <VoidedContent voiding={row.voiding} soap={row} /> : <SoapView soap={row} />}
      {/* 引用は件数だけ（値は版の中身で見る）。確かめられないだけのものも含むので「変わった」と言い切らない（record-quotations.md 14.7） */}
      {row.quotationCount > 0 && (
        <p>
          引用 {row.quotationCount}件{row.quotationSourceChanged && <span className={quoteStyles.mark}>出所の確かめが要る引用あり</span>}
        </p>
      )}
      {!draft && (row.versionNumber >= 2 || row.voiding !== null || row.quotationCount > 0) && (
        <button type="button" aria-expanded={versionsOpen} onClick={() => setVersionsOpen((o) => !o)}>
          {row.versionNumber >= 2 || row.voiding !== null ? '古い版を見る' : '引用した値を見る'}
        </button>
      )}
      {versionsOpen && <VersionsPanel recordId={row.recordId} patient={patient} accessReason={accessReason} onClose={() => setVersionsOpen(false)} place="other" onOpenLabReport={onOpenLabReport} />}
      {!draft && row.versionId !== null && row.encounterId !== null && (
        <AddendaSection
          original={{ recordId: row.recordId, versionId: row.versionId, versionNumber: row.versionNumber, voided: row.voiding !== null, label: `診療の日時 ${formatDateTime(row.clinicalAt)} の記録` }}
          patient={patient}
          encounterId={row.encounterId}
          addenda={row.addenda}
          myDrafts={row.addenda.flatMap((a) => (a.status === 'draft' && a.revision !== null ? [{ ...a, revision: a.revision }] : []))}
          otherDraftAuthors={otherAddendumAuthors}
          hiddenVoidedCount={row.voidedAddendumCount}
          canWrite={canWriteAddendum}
          onChanged={onChanged}
          onDirtyChange={onDirtyChange}
        />
      )}
    </article>
  )
}

const prescriptionCancelCauseLabels = { mixup: '取り違え（別の患者・別の受付に確定した）', other: 'その他' } as const

/** 取消した処方の帯（記録の取消の帯 voidingBand と同じ形。HZ-139）。 */
function prescriptionCancelBand(c: HistoryPrescriptionCancellation): string {
  return `取消した処方です。有効な処方ではありません（取消：${staffName(c.cancelledBy)} ${formatDateTime(c.cancelledAt)}　区分：${prescriptionCancelCauseLabels[c.cause]}　理由：${c.reason}）`
}

function prescriptionStatusLabel(row: HistoryPrescription): string {
  if (row.cancellation !== null) return `取消（取消：${staffName(row.cancellation.cancelledBy)} ${formatDateTime(row.cancellation.cancelledAt)}　理由：${row.cancellation.reason}）`
  return row.versionNumber >= 2 ? `訂正あり（第${row.versionNumber}版）` : '確定'
}

function PrescriptionLines({ row }: { row: HistoryPrescription }) {
  return (
    <ul>
      {row.lines.map((l) => (
        <li key={l.lineNo}>
          {lineSummary(l)}
          {l.note !== '' && `　補足：${l.note}`}
        </li>
      ))}
    </ul>
  )
}

/** 取消した処方の中身：既定では畳み、開くと帯の下に出す（記録の VoidedContent と同じ形。今の処方と読み違えないため。HZ-139）。 */
function CancelledPrescriptionContent({ row, cancellation }: { row: HistoryPrescription; cancellation: HistoryPrescriptionCancellation }) {
  const [open, setOpen] = useState(false)
  return (
    <div className="voided-record">
      <p className="voided-band">{prescriptionCancelBand(cancellation)}</p>
      <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {open ? '取消した処方を閉じる' : '取消した処方を開く'}
      </button>
      {open && (
        <div className="voided-content">
          <PrescriptionLines row={row} />
        </div>
      )}
    </div>
  )
}

/**
 * 前回の処方（確定した今の版）。内容は処方の画面と同じ文で出し、目標値との比較・判断・推奨を足さない（REQ-302 の6）。
 * 「取消を表示」のときに返る取消した処方は、取消の帯を出して中身を畳む（HZ-139。prescriptions.md 15.7）。
 */
function PrescriptionItem({ row }: { row: HistoryPrescription }) {
  const cancelled = row.cancellation
  return (
    <article
      className={cancelled !== null ? 'finalized-record voided' : 'finalized-record'}
      data-prescription-id={row.prescriptionId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId}
      data-status={row.status}
    >
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels.prescription}{'　'}
        <span className="history-status">{prescriptionStatusLabel(row)}</span>
      </h3>
      <p>
        {row.dispensing === 'inside' ? '院内処方' : '院外処方'}　書いた職員：{staffName(row.author)}（{professionLabels[row.profession]}）　確定：{staffName(row.finalizedBy)} {formatDateTime(row.clinicalAt)}
      </p>
      {cancelled === null && row.correctionInProgress !== null && (
        <p className="history-status">訂正中（{staffName(row.correctionInProgress.author)}が第{row.correctionInProgress.versionNumber}版を下書き中。確定するまでこの版が今の処方です）</p>
      )}
      {cancelled !== null ? <CancelledPrescriptionContent row={row} cancellation={cancelled} /> : <PrescriptionLines row={row} />}
    </article>
  )
}

/** 取消した検査の指示の帯（処方の取消の帯と同じ形。lab-orders-ui.md 10節。HZ-139）。 */
function labCancelBand(c: NonNullable<HistoryLabOrder['cancellation']>): string {
  return `取消した検査の指示です。有効な指示ではありません（取消：${staffName(c.cancelledBy)} ${formatDateTime(c.cancelledAt)}　区分：${cancelCauseText(c.cause)}${c.reason === null ? '' : `　理由：${c.reason}`}）`
}

function LabOrderContent({ row }: { row: HistoryLabOrder }) {
  return (
    <>
      <p>
        指示の日 {formatServiceDate(row.orderedOn)}　{timingText(row.timing, row.scheduledOn)}　{row.destination === null ? '外注・院内：不明' : destinationLabels[row.destination]}
      </p>
      <p className="lab-items">{groupBySpecimen(row.items)}</p>
    </>
  )
}

/**
 * 確定した栄養指導の依頼（lab-orders-and-nutrition-requests.md 7.7・14.10 の5）。検査の指示の行にそろえる。閲覧の画面なので、引き受け・取消の操作を置かない。
 * 取消した依頼は帯を出して中身を畳み、日時・医師・区分だけを出す（理由は出さない。管理栄養士も読むため。HZ-535）。
 */
function NutritionRequestItem({ row }: { row: HistoryNutritionRequest }) {
  const cancelled = row.cancellation
  const [open, setOpen] = useState(false)
  return (
    <article
      className={cancelled !== null ? 'finalized-record voided' : 'finalized-record'}
      data-nutrition-request-id={row.nutritionRequestId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId}
      data-status={row.status}
    >
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels['nutrition-request']}{'　'}
        <span className="history-status">{cancelled === null ? `確定（${staffName(row.author)} ${formatDateTime(row.clinicalAt)}）` : '取消'}</span>
      </h3>
      {cancelled === null ? (
        <RequestTextList text={row} />
      ) : (
        <div className="voided-record">
          <p className="voided-band">
            取消した依頼です。有効な依頼ではありません（取消：{staffName(cancelled.cancelledBy)} {formatDateTime(cancelled.cancelledAt)}　区分：{causeText(cancelled.cause)}）
          </p>
          <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            {open ? '取り消された内容を閉じる' : '取り消された内容を見る'}
          </button>
          {open && (
            <div className="voided-content">
              <p>
                依頼した医師 {staffName(row.author)}　確定 {formatDateTime(row.clinicalAt)}
              </p>
              <RequestTextList text={row} />
            </div>
          )}
        </div>
      )}
    </article>
  )
}

/**
 * 検査結果の報告の行（lab-results-review.md 6.8・13.10）。値は出さず、採取日・届いた日・検査会社・項目の名前と、状態・訂正・印を文字で出す。
 * 日付は採取日。［検査結果の画面で開く］で、同じ患者の検査結果の画面（LR）にその報告を開く（患者は開き直さない）。
 */
function LabReportItem({ row, onOpen }: { row: HistoryLabReport; onOpen?: (reportId: string) => void }) {
  const names = row.itemNames.split('・').filter((n) => n !== '')
  const items = names.length === 0 ? '' : names.length === 1 ? names[0] : `${names[0]} ほか${names.length - 1}項目`
  return (
    <article className="finalized-record" data-lab-report-id={row.reportId} data-patient-id={row.patientId}>
      <h3>
        検査結果　採取 {formatDate(row.collectedOn)}（届いた日 {formatDate(row.reportedOn).slice(5)}）{'　'}
        <ReviewStateLabel state={row.reviewState} />
        {row.corrected && (
          <>
            {' '}
            <StateLabel kind="corrected">訂正あり</StateLabel>
          </>
        )}
      </h3>
      <p>
        {row.sourceName}　{items}
      </p>
      <p>
        <ReportMarks urgent={row.hasUrgentFlag} outside={row.hasOutOfReference} blocked={row.blockedCorrection} />
      </p>
      {onOpen !== undefined && (
        <p>
          <button type="button" onClick={() => onOpen(row.reportId)}>
            検査結果の画面で開く
          </button>
        </p>
      )}
    </article>
  )
}

/**
 * 確定した検査の指示（lab-orders-ui.md 10節）。処方の行にそろえる。時系列には［取消にする］を置かない（閲覧の画面。6.1）。
 * 「取消を表示」のときに返る取消した指示は、取消の帯を出して中身を畳む（取消した別の患者の指示を、この患者の指示と読ませない）。
 */
function LabOrderItem({ row }: { row: HistoryLabOrder }) {
  const cancelled = row.cancellation
  const [open, setOpen] = useState(false)
  return (
    <article
      className={cancelled !== null ? 'finalized-record voided' : 'finalized-record'}
      data-lab-order-id={row.labOrderId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId}
      data-status={row.status}
    >
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels['lab-order']}{'　'}
        <span className="history-status">{cancelled === null ? `確定（${staffName(row.author)} ${formatDateTime(row.clinicalAt)}）` : '取消'}</span>
      </h3>
      {cancelled === null ? (
        <LabOrderContent row={row} />
      ) : (
        <div className="voided-record">
          <p className="voided-band">{labCancelBand(cancelled)}</p>
          <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            {open ? '取消した検査の指示を閉じる' : '取消した検査の指示を開く'}
          </button>
          {open && (
            <div className="voided-content">
              <LabOrderContent row={row} />
            </div>
          )}
        </div>
      )}
    </article>
  )
}
