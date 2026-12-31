// 栄養指導の画面の左の面（docs/specs/nutrition-records.md 15.2）：依頼、身長・体重と検査の値、前回の栄養指導。読むだけで、欄へ写す操作は置かない。
// 3つの段は別々に読む。値は届いた文字のまま出し、目標値との比べ・上がり下がりの印・評価は出さない（ADR-0007、REQ-603 の3）。
import { getLabTable, type LabPoint, type LabTable } from '../labResults/api'
import { correctionText } from '../labResults/labText'
import { recordStateOf } from '../nutritionRequests/api'
import { RequestStateMark, RequestTextList } from '../nutritionRequests/RequestParts'
import { requestState, voidedText } from '../nutritionRequests/text'
import type { PatientDetail } from '../patients/api'
import { formatServiceDate } from '../reception/format'
import { fetchRecordHistory, noHistoryFilter, type HistoryNutritionRecord, type HistoryPreinterview } from '../records/api'
import { unitLabels } from '../records/preinterview'
import { Button, formatDateOf, Notice, StateLabel } from '../ui'
import type { EncounterView } from './api'
import { useRereadFocus } from './focusAfter'
import styles from './nutrition.module.css'
import { SoapList } from './RecordParts'
import { dateTimeNear, dayNear, formText, minutesText, requestText, staffName } from './text'
import { failureTextOf, useRead, type Failure, type RequestReads } from './useReads'

/** 検査の項目の数（残りは［検査結果をすべて見る］）と、項目ごとの回数。 */
const labItems = 5
const pointsShown = 3

/**
 * 左の「依頼」の段に出すもの。空の並びは「依頼なし」（選んだか、出している記録がどれも依頼なし）だけに使う。依頼があるのに「依頼なし」と読ませない（HZ-532）。
 * - unpicked：書き始める前で、まだ選んでいない
 * - waiting：記録を読んでいる・読めていない
 * - none-live：取消していない記録がない（取消した記録は、どれも依頼なし）
 */
export type RequestsShown = readonly string[] | 'unpicked' | 'waiting' | 'none-live'
const instead = { unpicked: '依頼を選ぶと、ここに出ます。', waiting: '記録を読み込むと、ここに出ます。', 'none-live': '取消していない記録がないため、依頼を出していません。' } as const

type Props = {
  patient: PatientDetail
  accessReason: string | null
  requests: RequestsShown
  reads: RequestReads
  /** 今の受付（前回は、これより前の記録）。決まっていなければ null。 */
  encounter: EncounterView | null
  onOpenLabResults: () => void
  onOpenHistory: () => void
}

export function ReferencePane({ patient, accessReason, requests, reads, encounter, onOpenLabResults, onOpenHistory }: Props) {
  return (
    <section className={styles.ref} aria-label="参照">
      {typeof requests === 'string' ? (
        <>
          <h2>依頼</h2>
          <p className={styles.sub}>{instead[requests]}</p>
        </>
      ) : requests.length === 0 ? (
        <>
          <h2>依頼</h2>
          <p>依頼なし</p>
        </>
      ) : (
        requests.map((id) => <RequestSection key={id} id={id} reads={reads} />)
      )}
      <Values patient={patient} accessReason={accessReason} onOpenLabResults={onOpenLabResults} />
      <Previous patient={patient} accessReason={accessReason} encounter={encounter} onOpenHistory={onOpenHistory} />
    </section>
  )
}

function Failed({ failure, what, onReload }: { failure: Failure; what: string; onReload: () => void }) {
  return (
    <Notice kind="error">
      {failureTextOf(failure, what)} {failure.kind !== 'wrong' && failure.kind !== 'denied' && <Button onClick={onReload}>読み直す</Button>}
    </Notice>
  )
}

function RequestSection({ id, reads }: { id: string; reads: RequestReads }) {
  const [headingRef, afterReread] = useRereadFocus()
  const read = reads.of(id)
  if (read.kind !== 'ok')
    return (
      <>
        <h2 ref={headingRef} tabIndex={-1}>
          依頼
        </h2>
        {read.kind === 'loading' ? <p role="status">依頼を読み込んでいます…</p> : <Failed failure={read} what="依頼を読み込めませんでした" onReload={() => afterReread(reads.reload(id))} />}
      </>
    )
  const d = read.value
  const state = requestState({ cancelled: d.cancelled, accepted: d.acceptance !== null, acknowledged: d.acknowledgement !== null, ...recordStateOf(d.records) })
  return (
    <>
      <h2 ref={headingRef} tabIndex={-1}>
        依頼 <RequestStateMark state={state} />
        <span className={styles.sub}>
          {staffName(d.requestedBy)}　{dateTimeNear(d.finalizedAt, d.serverNow)} 確定
        </span>
      </h2>
      {/* 取消された依頼の中身は、ここでは出さない（中身で指導させない。HZ-516） */}
      {d.cancelled ? (
        <p>{voidedText}</p>
      ) : (
        <div className={styles.refText}>
          <RequestTextList text={d} />
        </div>
      )}
    </>
  )
}

type Cell = { readonly key: string; readonly value: string; readonly day: string; readonly marks: readonly string[] }
type ValueRow = { readonly key: string; readonly name: string; readonly source: string; readonly cells: readonly Cell[] }

function bodyRows(rows: readonly HistoryPreinterview[], now: string): ValueRow[] {
  const live = rows.filter((r) => r.voiding === null).sort((a, b) => Date.parse(b.measuredAt) - Date.parse(a.measuredAt))
  return ['body_height', 'body_weight'].flatMap((kind) => {
    // 単位が違うものを1つの行に並べない（単位ごとに行を分ける）
    const units = [...new Set(live.flatMap((r) => r.measurements.filter((m) => m.standardKind === kind).map((m) => m.unit)))]
    return units.map((unit): ValueRow => {
      const points = live.flatMap((r) => r.measurements.filter((m) => m.standardKind === kind && m.unit === unit).map((m) => ({ row: r, m })))
      return {
        key: `${kind}:${unit}`,
        name: `${points[0]?.m.itemName ?? ''}（${unitLabels[unit]}）`,
        source: '予診',
        cells: points.slice(0, pointsShown).map(({ row, m }) => ({
          key: m.measurementId,
          value: m.value,
          day: dayNear(formatDateOf(row.measuredAt).replaceAll('/', '-'), now),
          marks: row.versionNumber >= 2 ? [`訂正あり（第${row.versionNumber}版）`] : [],
        })),
      }
    })
  })
}

/** 値を読むその場所に出す印（ui-guidelines.md 4節。HZ-529）。報告が見つからなければ、確認済みと読ませない。 */
function labMarks(p: LabPoint, table: LabTable): string[] {
  const report = table.reports.find((r) => r.reportId === p.reportId)
  const corrected = correctionText(p)
  return [
    ...(report === undefined ? ['確認の状態は不明'] : report.reviewState === 'reviewed' ? [] : ['未確認']),
    ...(corrected === null ? [] : [corrected]),
    ...(p.blockedCorrection !== null || (report !== undefined && report.blockedCorrection !== null) ? ['取り込めていない訂正あり'] : []),
  ]
}

const labRows = (table: LabTable, now: string): ValueRow[] =>
  table.series.slice(0, labItems).map((s) => ({
    key: s.key,
    name: s.unit === '' ? s.itemName : `${s.itemName}（${s.unit}）`,
    // 検査会社の名前は、2社以上の値が並ぶときだけ行に出す（1社なら見分けに要らず、行が2段になって「前回の栄養指導」が隠れる。V-40）
    source: new Set(table.series.map((x) => x.sourceName)).size > 1 ? s.sourceName : '',
    cells: [...s.points]
      .sort((a, b) => b.collectedOn.localeCompare(a.collectedOn))
      .slice(0, pointsShown)
      .map((p) => ({ key: p.resultId, value: p.valueText, day: dayNear(p.collectedOn, now), marks: labMarks(p, table) })),
  }))

function Values({ patient, accessReason, onOpenLabResults }: { patient: PatientDetail; accessReason: string | null; onOpenLabResults: () => void }) {
  const id = patient.patientId
  const [headingRef, afterReread] = useRereadFocus()
  const body = useRead(
    `body:${id}`,
    () => fetchRecordHistory(id, accessReason, { ...noHistoryFilter, recordType: 'preinterview' }),
    (h) => h.patientId === id && h.preinterviews.every((r) => r.patientId === id),
  )
  const lab = useRead(`lab:${id}`, () => getLabTable(id, undefined, accessReason), (t) => t.patientId === id)
  const rows = [...(body.read.kind === 'ok' ? bodyRows(body.read.value.preinterviews, body.read.at) : []), ...(lab.read.kind === 'ok' ? labRows(lab.read.value, lab.read.at) : [])]
  const rest = lab.read.kind === 'ok' ? lab.read.value.series.length - labItems : 0
  return (
    <>
      <h2 ref={headingRef} tabIndex={-1}>
        身長・体重と検査の値 <span className={styles.sub}>項目ごとに新しい順に3回</span>
      </h2>
      <p className={styles.sub}>基準範囲・検査会社の印は、この表に出していません。</p>
      {body.read.kind === 'loading' && <p role="status">身長・体重を読み込んでいます…</p>}
      {body.read.kind !== 'loading' && body.read.kind !== 'ok' && <Failed failure={body.read} what="身長・体重を読み込めませんでした" onReload={() => afterReread(body.reload())} />}
      {lab.read.kind === 'loading' && <p role="status">検査の値を読み込んでいます…</p>}
      {lab.read.kind !== 'loading' && lab.read.kind !== 'ok' && <Failed failure={lab.read} what="検査の値を読み込めませんでした" onReload={() => afterReread(lab.reload())} />}
      {rows.length > 0 && (
        <table className={styles.values} aria-label="身長・体重と検査の値">
          <tbody>
            {rows.map((r) => (
              <tr key={r.key}>
                <th scope="row">
                  {r.name} <span className={styles.sub}>{r.source}</span>
                </th>
                {Array.from({ length: pointsShown }, (_, i) => r.cells[i]).map((c, i) => (
                  <td key={c?.key ?? `none-${i}`} className={r.cells.length === 1 && c?.marks.join() === '未確認' ? styles.oneLine : undefined}>
                    {c === undefined ? (
                      '―'
                    ) : (
                      <>
                        <span className={styles.valueDay}>
                          <span className={styles.number}>{c.value}</span> <span className={styles.sub}>{c.day}</span>
                        </span>
                        {c.marks.map((m) => (
                          <span key={m} className={styles.valueMark}>
                            {m}
                          </span>
                        ))}
                      </>
                    )}
                  </td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {body.read.kind === 'ok' && lab.read.kind === 'ok' && rows.length === 0 && <p>身長・体重と検査の値は、まだありません。</p>}
      <p>
        <Button variant="quiet" onClick={onOpenLabResults}>
          {rest > 0 ? `検査結果をすべて見る（ほか ${rest}項目）` : '検査結果をすべて見る'}
        </Button>
      </p>
    </>
  )
}

/** 今の受付より前の、取消していない確定した記録のうち、最も新しいもの。 */
function previousOf(rows: readonly HistoryNutritionRecord[], encounter: EncounterView | null): HistoryNutritionRecord | null {
  const until = encounter === null ? Date.now() : Date.parse(encounter.acceptedAt)
  const before = rows.filter((r) => r.status === 'finalized' && r.voiding === null && r.encounterId !== encounter?.encounterId && Date.parse(r.clinicalAt) < until)
  return before.sort((a, b) => Date.parse(b.clinicalAt) - Date.parse(a.clinicalAt))[0] ?? null
}

function Previous({ patient, accessReason, encounter, onOpenHistory }: { patient: PatientDetail; accessReason: string | null; encounter: EncounterView | null; onOpenHistory: () => void }) {
  const id = patient.patientId
  const [headingRef, afterReread] = useRereadFocus()
  const { read, reload } = useRead(
    `previous:${id}`,
    () => fetchRecordHistory(id, accessReason, { ...noHistoryFilter, recordType: 'nutrition_guidance' }),
    (h) => h.patientId === id && h.nutritionRecords.every((r) => r.patientId === id),
  )
  const now = read.kind === 'ok' ? read.at : ''
  const last = read.kind === 'ok' ? previousOf(read.value.nutritionRecords, encounter) : null
  return (
    <>
      <h2 ref={headingRef} tabIndex={-1}>
        前回の栄養指導{' '}
        {last !== null && (
          <>
            <span className={styles.sub}>{formatServiceDate(formatDateOf(last.clinicalAt).replaceAll('/', '-'))}</span>{' '}
            {last.versionNumber >= 2 ? <StateLabel kind="corrected">{`訂正あり（第${last.versionNumber}版）`}</StateLabel> : <StateLabel kind="confirmed" />}
          </>
        )}
      </h2>
      {read.kind === 'loading' && <p role="status">前回の栄養指導を読み込んでいます…</p>}
      {read.kind !== 'loading' && read.kind !== 'ok' && <Failed failure={read} what="前回の栄養指導を読み込めませんでした" onReload={() => afterReread(reload())} />}
      {read.kind === 'ok' && last === null && <p>この受付より前の栄養指導の記録はありません。{read.value.truncated && '記録が多いため、古い記録は確かめていません。'}</p>}
      {last !== null && (
        <>
          <p className={styles.sub}>
            {staffName(last.author)}　{formText(last.guidanceForm)}　{minutesText(last.guidanceMinutes)}　{last.request === null ? '依頼なし' : `依頼：${requestText(last.request, now)}`}
          </p>
          <SoapList soap={last} />
        </>
      )}
      <p>
        <Button variant="quiet" onClick={onOpenHistory}>
          過去の栄養指導をすべて見る
        </Button>
      </p>
    </>
  )
}
