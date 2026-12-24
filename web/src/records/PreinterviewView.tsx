// 予診1件の表示。予診の面（PreinterviewPanel）・過去の記録・引用の元の予診の窓が使う。
import { staffName } from '../patients/api'
import { formatDateTime } from '../ui'
import { measurementText, type Measurement, type PreinterviewRow } from './preinterview'
import ownStyles from './PreinterviewView.module.css'
import { QuoteButton } from './QuoteButton'
import { pairBloodPressure, valueText, type QuotedValue } from './quotations'
import styles from './quotations.module.css'

function quotedValueOf(m: Measurement): QuotedValue {
  return { sourceKind: 'preinterview_measurement', sourceId: m.measurementId, itemName: m.itemName, value: m.value, unit: m.unit, standardKind: m.standardKind }
}

const professionText = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士' } as const

/**
 * 予診1件の表示（受付ごとの面と時系列で共通）。比較の印・計算値を付けない（REQ-106 の6・7）。
 * quotable（診察画面の参照の面だけ）：血圧の上と下を1行にし、値の行ごとに［O欄に引用］を出す（record-quotations.md 14.3）。
 */
export function PreinterviewView({ row, heading, quotable = false }: { row: PreinterviewRow; heading: string; quotable?: boolean }) {
  const quoting = quotable && row.voiding === null // 取消した予診の値には、引用のボタンを出さない
  const recorded = (
    <p>
      測った日時 {formatDateTime(row.measuredAt)}　記録した日時 {formatDateTime(row.recordedAt)}　記録した職員：{staffName(row.recordedBy)}（{professionText[row.profession]}）
    </p>
  )
  return (
    <article className={row.voiding !== null ? 'finalized-record voided' : 'finalized-record'} data-preinterview-id={row.preinterviewId} data-version-id={row.versionId}>
      <h3>
        {heading}
        {row.versionNumber >= 2 && <span className="history-status">　訂正あり（第{row.versionNumber}版）</span>}
        {row.voiding !== null && (
          <span className="history-status">
            　取消（{staffName(row.voiding.voidedBy)} {formatDateTime(row.voiding.voidedAt)}
            {row.voiding.reason !== null && `　理由：${row.voiding.reason}`}）
          </span>
        )}
      </h3>
      {/* 診察画面の参照の面では、狭い面で3行に折れるこの行を値の下に置く（測った日時は見出しにある）。血圧の値を最初の画面に入れるため（V-04・V-QI-11） */}
      {!quotable && recorded}
      {row.measurements.length > 0 && (
        <ul className={quoting ? styles.refValues : 'preinterview-measurements'}>
          {quoting
            ? pairBloodPressure(row.measurements.map(quotedValueOf), () => true).map((g) => (
                <li key={g[0].sourceId} className={styles.refRow}>
                  <span>{valueText(g)}</span>
                  <QuoteButton sourceIds={g.map((v) => v.sourceId)} canReread />
                </li>
              ))
            : row.measurements.map((m) => <li key={m.measurementId}>{measurementText(m)}</li>)}
        </ul>
      )}
      {quotable && recorded}
      {row.interview !== null && (
        <p className="preinterview-interview">
          聞き取り：<span className={ownStyles.interview}>{row.interview}</span>
        </p>
      )}
      {row.withheld && <p className="field-hint">この予診の一部（身長・体重のほか）は、あなたの職種では出ません。</p>}
    </article>
  )
}
