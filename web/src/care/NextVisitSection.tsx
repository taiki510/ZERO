// 画面K2の、受診中断の作業だけに出す「次回の目安」の節と、管理栄養士への案内（docs/specs/next-visit-follow-up.md 12.2。#561）。
// 場合分けと文は nextVisitGuide.ts。ここでは並べるだけにする。目安のメモは出さない（本体の「次回の目安・予約なし」の一覧で見る）。
import type { Ref } from 'react'
import { Button, Mark, Notice } from '../ui'
import type { TaskDetail } from './api'
import { VISIT_KIND } from './labFollowUp'
import { guideView, type GuideRow } from './nextVisitGuide'

function Rows({ rows }: { rows: readonly GuideRow[] }) {
  if (rows.length === 0) return null
  return (
    <dl className="care-facts">
      {rows.flatMap((r) => [
        <dt key={`${r.term}-t`}>{r.term}</dt>,
        <dd key={r.term}>
          {r.text}
          {r.visited === true && (
            <>
              {' '}
              <Mark kind="caution">目安の後に受診があります</Mark> 来たばかりのことがあります。連絡の前に、この受診のことを確かめてください。
            </>
          )}
        </dd>,
      ])}
    </dl>
  )
}

export function NextVisitSection({
  detail,
  canOpenMainList,
  headingRef,
  onReload,
}: {
  detail: TaskDetail
  /** 本体の「次回の目安・予約なし」の一覧を見られるか（連携元が本体で、診察の予約を見られる職種）。 */
  canOpenMainList: boolean
  /** ［読み直す］が消えたときのフォーカスの置き場（UI-7-6）。 */
  headingRef: Ref<HTMLHeadingElement>
  onReload: (button: HTMLElement) => void
}) {
  const v = guideView(detail)
  if (v.kind === 'hidden') return null
  return (
    <section aria-labelledby="care-guide" className="care-section">
      <h2 id="care-guide" ref={headingRef} tabIndex={-1}>
        次回の目安（この画面を開いたときの内容）
      </h2>
      {v.kind === 'text' && <p>{v.text}</p>}
      {v.kind === 'error' && <Notice kind="error">{v.text}</Notice>}
      {(v.kind === 'text' || v.kind === 'error') && v.retry && <Button onClick={(e) => onReload(e.currentTarget)}>読み直す</Button>}
      {v.kind === 'withdrawn' && (
        <p>
          <Mark kind="caution">次回の目安は「出さない」</Mark> {v.text}
        </p>
      )}
      {(v.kind === 'withdrawn' || v.kind === 'rows') && <Rows rows={v.rows} />}
      {v.kind === 'rows' && v.unbooked && canOpenMainList && (
        <p>予約は、本体の「次回の目安・予約なし」の一覧でこの患者の行を選び、［次の予約を取る］から取れます。目安のメモもそこで見られます。</p>
      )}
    </section>
  )
}

/**
 * 栄養指導の予約だけを取れる職種（管理栄養士）への案内。栄養指導の予約が入ると、診察の予約がないままでも拾わなくなる（HZ-245）。
 * 次回の目安を読めたかによらず、開いた受診中断の作業で出す。
 */
export function NutritionHandoff({ detail, nutritionOnly }: { detail: TaskDetail; nutritionOnly: boolean }) {
  if (!nutritionOnly || detail.kind !== VISIT_KIND || detail.status !== 'open') return null
  return (
    <p>
      あなたの権限で取れるのは、栄養指導の予約だけです。栄養指導の予約があるあいだは、診察の予約がなくても、この患者を拾いません。診察の予約は、医事職員か看護師に頼んでください。作業ごと任せるときは［
      {detail.assignee === null ? '担当を決める' : '引き継ぐ'}］を使います。
    </p>
  )
}
