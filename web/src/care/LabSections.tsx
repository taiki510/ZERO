// 画面K2の、検査の結果なしの作業だけに出す節（docs/specs/missed-lab-follow-up.md 12.4・12.5）。
// 検査の名前・値は出さない（応答にもない。LM-4）。0件と「分からない」を見分け、「指示がない」とはどの場合にも書かない（UI-6-10）。
import type { ReactNode } from 'react'
import { Button, Mark, Notice, StateLabel } from '../ui'
import type { LabOrder, TaskDetail } from './api'
import { basisText, labUnreadText, orderStateLabel } from './labFollowUp'
import styles from './MissedLab.module.css'
import { slashDate } from './text'

/** 本体の呼び方。連携元が本体でない構成では「連携元の電子カルテ」（12.4）。 */
const mainName = (sourceKind: string | null) => (sourceKind === 'zero' ? '本体' : '連携元の電子カルテ')

/** 患者に連絡する前に確かめること（HZ-223）。開いた作業でいつも出す。件数や印で隠さない。 */
export function BeforeContact({
  detail,
  sourceKind,
  canReadLabResults,
  canReadLabOrders,
  onOpenInMain,
  onOpenUnmatched,
}: {
  detail: TaskDetail
  sourceKind: string | null
  canReadLabResults: boolean
  canReadLabOrders: boolean
  onOpenInMain: ((patientNumber: string) => void) | null
  /** 「照合できなかった結果」の一覧を開く（一覧を開ける職種だけ。lab-results-import.md 13.5）。 */
  onOpenUnmatched: (() => void) | null
}) {
  const main = mainName(sourceKind)
  const n = detail.resultsWithoutOrderCount
  const openMain =
    sourceKind === 'zero' && onOpenInMain !== null ? <Button onClick={() => onOpenInMain(detail.patient.patientKey.value)}>本体で患者を開く</Button> : null
  const items: { key: string; title: string; text: ReactNode; action: ReactNode }[] = [
    {
      key: 'unmatched',
      title: '1　照合できなかった結果',
      text:
        onOpenUnmatched !== null
          ? 'この患者の結果が「照合できなかった結果」の一覧に残っていないか、氏名・生年月日で探してください。'
          : '「照合できなかった結果」の一覧に、この患者の結果が残っていないか、医師・看護師・医事職員に確かめてもらってください。',
      action: onOpenUnmatched !== null ? <Button onClick={onOpenUnmatched}>照合できなかった結果を開く</Button> : null,
    },
    {
      key: 'without-order',
      title: '2　指示を選ばずに結び付けた結果',
      text:
        n === null ? (
          '分かりません（検査の結果を読んでいません）'
        ) : n === 0 ? (
          '0件です。まだ照合できていない結果は、この数に入りません。'
        ) : (
          <>
            <Mark kind="caution">{`${n}件あります`}</Mark>{' '}
            <span>
              この患者に結び付いているが、指示に結び付いていない結果です。
              {canReadLabResults ? `${main}の［検査結果］で確かめてください。` : '連絡の前に、医師か看護師に確かめてもらってください。'}
            </span>
          </>
        ),
      action: n !== null && n > 0 && canReadLabResults ? openMain : null,
    },
    {
      key: 'content',
      title: '3　指示の中身',
      text: canReadLabOrders
        ? `検査の名前と、この患者への指示で合っているかを、${main}の［過去の記録］で確かめてください。`
        : `検査の名前はこの画面に出ません。連絡の前に、医師か看護師に指示の中身を確かめてもらってください。作業ごと任せるときは［${detail.assignee === null ? '担当を決める' : '引き継ぐ'}］を使います。`,
      action: canReadLabOrders ? openMain : null,
    },
  ]
  return (
    <section aria-labelledby="care-before" className={styles.before}>
      <h2 id="care-before">患者に連絡する前に確かめること</h2>
      <p>検査は済んでいて、結果がまだ届いていないか、指示に結び付いていないだけのことがあります。</p>
      <ul className={styles.checks}>
        {items.map((i) => (
          <li key={i.key}>
            <strong>{i.title}</strong>
            <span>{i.text}</span>
            <span>{i.action}</span>
          </li>
        ))}
      </ul>
    </section>
  )
}

/** 抽出の後の印（抽出の基準日つき）と、条件をいま使っていないときの注意。 */
export function LabMark({ detail }: { detail: TaskDetail }) {
  const asOf = detail.matchStateAsOf === null ? null : slashDate(detail.matchStateAsOf)
  const off =
    detail.labUnreadableReason === 'condition-not-in-use'
      ? '「検査の結果なし」の条件は、いまは使っていません。'
      : detail.labUnreadableReason === 'setting-unreadable'
        ? '「検査の結果なし」の条件の設定が読めないため、いまは確かめられません。'
        : null
  return (
    <>
      {detail.matchStateText !== null && (
        <p>
          印（{asOf === null ? '抽出の日は分かりません' : `${asOf} の抽出`}）：{detail.matchStateText}
        </p>
      )}
      {off !== null && (
        <Notice kind="warning">
          {off}
          {detail.matchStateText !== null && asOf !== null && `上の印は ${asOf} の抽出のもので、その後の変化は入っていません。`}
        </Notice>
      )}
    </>
  )
}

const groups = [
  { coverage: 'in_task', title: 'この作業の理由の指示' },
  { coverage: 'uncovered', title: 'ほかの、結果のない指示' },
  { coverage: 'settled', title: '前の作業で対応済みにした指示' },
] as const

function groupNote(coverage: string, detail: TaskDetail): string | null {
  if (coverage === 'settled') return '新しく当たった指示ではありません。'
  if (coverage !== 'uncovered') return null
  return detail.enrollment?.status === 'active'
    ? 'この作業の理由には入っていません。作業を閉じた後、次の抽出でも条件に当たれば、新しい作業になります。'
    : 'この作業の理由には入っていません。台帳の登録を終えているので、新しい作業になりません。'
}

function OrderState({ state }: { state: string }) {
  const text = orderStateLabel(state)
  if (state === 'no_result') return <StateLabel kind="plain">{text}</StateLabel>
  if (state === 'result_linked') return <StateLabel kind="confirmed">{text}</StateLabel>
  if (state === 'order_ended') return <StateLabel kind="voided">{text}</StateLabel>
  return <Mark kind="caution">{text}</Mark>
}

function OrderRow({ order }: { order: LabOrder }) {
  const unknown = order.state === 'unknown'
  return (
    <tr>
      <td>{order.orderedOn === null ? '分かりません' : slashDate(order.orderedOn)}</td>
      <td>{basisText(order)}</td>
      <td className={styles.number}>{order.elapsedDays === null ? '―' : `${order.elapsedDays}日`}</td>
      <td>
        <OrderState state={order.state} />
      </td>
      <td>{order.linkedCollectedOn !== null ? slashDate(order.linkedCollectedOn) : unknown || order.state === 'result_linked' ? '分かりません' : '―'}</td>
    </tr>
  )
}

/** 検査の指示（この画面を開いたときの内容）。読めないときは、そのわけ（12.5）。 */
export function LabOrders({ detail, sourceKind, onReload }: { detail: TaskDetail; sourceKind: string | null; onReload: () => void }) {
  const main = mainName(sourceKind)
  const orders = detail.labReadable === true ? detail.labOrders : null
  const unread = orders === null ? labUnreadText(detail, main) : null
  // 知らないまとまりの指示も、黙って落とさずに出す。
  const known = new Set<string>(groups.map((g) => g.coverage))
  const others = [...new Set((orders ?? []).map((o) => o.coverage).filter((c) => !known.has(c)))]
  const shown = [...groups, ...others.map((c) => ({ coverage: c, title: `不明なまとまり（${c}）の指示` }))]
    .map((g) => ({ ...g, rows: (orders ?? []).filter((o) => o.coverage === g.coverage) }))
    .filter((g) => g.rows.length > 0)
  return (
    <section aria-labelledby="care-lab-orders" className="care-section">
      <h2 id="care-lab-orders">検査の指示（この画面を開いたときの内容）</h2>
      {unread !== null && (
        <>
          {unread.kind === 'error' ? <Notice kind="error">{unread.text}</Notice> : <p>{unread.text}</p>}
          {unread.retry && <Button onClick={onReload}>読み直す</Button>}
        </>
      )}
      {orders !== null && (
        <>
          <table className={styles.orders}>
            <thead>
              <tr>
                <th scope="col">指示の日</th>
                <th scope="col">検査の日</th>
                <th scope="col">検査の日から</th>
                <th scope="col">結果</th>
                <th scope="col">採取日</th>
              </tr>
            </thead>
            {shown.map((g) => {
              const note = groupNote(g.coverage, detail)
              return (
                <tbody key={g.coverage}>
                  <tr className={styles.group}>
                    <th colSpan={5} scope="colgroup">
                      {g.title}（{g.rows.length}件）{note !== null && <span className={styles.groupNote}>{note}</span>}
                    </th>
                  </tr>
                  {g.rows.map((o, i) => (
                    <OrderRow key={i} order={o} />
                  ))}
                </tbody>
              )
            })}
          </table>
          {orders.some((o) => o.state === 'result_linked') && <p>「結果あり」は、結果が1つでも結び付いていることです。指示した検査の全部とは限りません。</p>}
          {orders.some((o) => o.state === 'unknown') && <p>確かめられない指示の結果は、{main}の患者の画面で確かめてください。</p>}
        </>
      )}
    </section>
  )
}
