// 予診1件の札（docs/specs/preinterview.md 15.2・15.5）。予診の面（PreinterviewPanel）・過去の記録・引用の元の予診の窓が使う。
import { useState, type ReactNode } from 'react'
import { staffName } from '../patients/api'
import { Button, formatDateTime, StateLabel } from '../ui'
import { measurementText, type Measurement, type PreinterviewRow } from './preinterview'
import styles from './PreinterviewView.module.css'
import { QuoteButton } from './QuoteButton'
import { pairBloodPressure, valueParts, type QuotedValue } from './quotations'
import quoteStyles from './quotations.module.css'

function quotedValueOf(m: Measurement): QuotedValue {
  return { sourceKind: 'preinterview_measurement', sourceId: m.measurementId, itemName: m.itemName, value: m.value, unit: m.unit, standardKind: m.standardKind }
}

const professionText = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士' } as const

/** 札に置く操作（渡したものだけを出す。出す条件は usePreinterviewEditing が決める。表示の補助で、許可はサーバー）。 */
export type PreinterviewActions = {
  readonly onCorrect?: () => void
  readonly onVoid?: () => void
  readonly onVersions?: () => void
  /** ほかの職員の予診で、訂正・取消のボタンがない理由を出す。 */
  readonly authorOnly?: boolean
}

/** 参照の面の値の1行。項目名は折ってよいが、値と単位は折らない（別の行に分かれると、値を読み違える。UI-8-5）。 */
function ValueText({ values }: { values: readonly QuotedValue[] }) {
  const p = valueParts(values)
  return (
    <span className={quoteStyles.refValue}>
      {p.name}{' '}
      <span className={quoteStyles.amount}>
        {p.value}
        {p.unit !== '' && ` ${p.unit}`}
      </span>
    </span>
  )
}

/** 値と聞き取り（比較の印・計算値を付けない。REQ-106 の6・7）。quoting は、値の行ごとに［O欄に引用］を出す（record-quotations.md 14.3）。 */
export function PreinterviewContent({ row, quoting = false, recorded }: { row: PreinterviewRow; quoting?: boolean; /** 値と聞き取りの間に置く行（診察画面の参照の面）。 */ recorded?: ReactNode }) {
  return (
    <>
      {row.measurements.length > 0 && (
        <ul className={quoting ? quoteStyles.refValues : styles.values}>
          {quoting
            ? pairBloodPressure(row.measurements.map(quotedValueOf), () => true).map((g) => (
                <li key={g[0].sourceId} className={quoteStyles.refRow}>
                  <ValueText values={g} />
                  <QuoteButton sourceIds={g.map((v) => v.sourceId)} canReread />
                </li>
              ))
            : row.measurements.map((m) => <li key={m.measurementId}>{measurementText(m)}</li>)}
        </ul>
      )}
      {recorded}
      {row.interview !== null && (
        <p>
          聞き取り：<span className={styles.interview}>{row.interview}</span>
        </p>
      )}
    </>
  )
}

/** 日時（等幅の数字。VD-3-1）。 */
export const At = ({ children }: { children: string }) => <span className={styles.at}>{children}</span>

/** 記録した日時と職員。measured は、見出しに測った日時がないときに、測った日時も出す（REQ-106 の4）。 */
export function RecordedLine({ row, measured = false }: { row: PreinterviewRow; measured?: boolean }) {
  return (
    <span className={styles.sub}>
      {measured && (
        <>
          測った日時 <At>{formatDateTime(row.measuredAt)}</At>
          {'　'}
        </>
      )}
      記録した日時 <At>{formatDateTime(row.recordedAt)}</At>　記録した職員：{staffName(row.recordedBy)}（{professionText[row.profession]}）
    </span>
  )
}

/**
 * 予診1件の表示（受付ごとの面と時系列で共通）。1行目に見出し・状態・操作、最後の行に記録した日時と職員。操作のための行を足さない（15.2）。
 * quotable（診察画面の参照の面だけ）：血圧の上と下を1行にし、値の行ごとに［O欄に引用］を出す。
 * 取消した予診は、どこでも既定で畳む（別の患者の値を今日の値と読ませない。15.5、HZ-133）。開いた状態は覚えない。
 */
export function PreinterviewView({ row, heading, quotable = false, measuredInHeading = false, actions = {} }: { row: PreinterviewRow; heading: ReactNode; quotable?: boolean; measuredInHeading?: boolean; actions?: PreinterviewActions }) {
  const [open, setOpen] = useState(false)
  const { voiding } = row
  const versions = actions.onVersions !== undefined && (
    <Button variant="quiet" onClick={actions.onVersions}>
      古い版を見る
    </Button>
  )
  const recorded = (
    <div className={styles.line}>
      <RecordedLine row={row} measured={!measuredInHeading} />
      {actions.authorOnly === true && <span className={styles.sub}>訂正・取消は、記録した職員だけができます。</span>}
      {voiding === null && versions}
    </div>
  )
  const content = (
    <>
      {/* 診察画面の参照の面では、記録した日時の行を値のすぐ下に置く。血圧の値を最初の画面に入れるため（V-04・V-QI-11） */}
      <PreinterviewContent row={row} quoting={quotable && voiding === null} recorded={quotable ? recorded : undefined} />
      {row.withheld && <p className={styles.sub}>この予診の一部（身長・体重のほか）は、あなたの職種では出ません。</p>}
      {!quotable && recorded}
    </>
  )
  return (
    <article className={voiding !== null ? `${styles.card} ${styles.voided}` : styles.card} data-preinterview-id={row.preinterviewId} data-version-id={row.versionId}>
      <div className={styles.line}>
        <h3>{heading}</h3>
        {row.versionNumber >= 2 && <StateLabel kind="corrected">{`訂正あり（第${row.versionNumber}版）`}</StateLabel>}
        {voiding !== null && <StateLabel kind="voided">取消</StateLabel>}
        <span className={styles.actions}>
          {actions.onCorrect !== undefined && (
            <Button variant="quiet" onClick={actions.onCorrect}>
              訂正する
            </Button>
          )}
          {actions.onVoid !== undefined && (
            <Button variant="heavy" onClick={actions.onVoid}>
              取消にする
            </Button>
          )}
          {voiding !== null && (
            <Button variant="quiet" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
              {open ? '取消した内容を閉じる' : '取消した内容を開く'}
            </Button>
          )}
        </span>
      </div>
      {voiding === null ? (
        content
      ) : (
        <>
          <div className={styles.line}>
            <span className={styles.sub}>
              取消：{staffName(voiding.voidedBy)} <At>{formatDateTime(voiding.voidedAt)}</At>
              {voiding.reason !== null && `　理由：${voiding.reason}`}
            </span>
            {versions}
          </div>
          {open && (
            <>
              <p className={styles.band}>取消した予診です。有効な予診ではありません。</p>
              {content}
            </>
          )}
        </>
      )}
    </article>
  )
}
