// 報告の「対応」の欄（docs/specs/lab-result-followups.md 13.7 の3・4。見本 design/mocks/lf-exam.html）。診察画面の検査結果（X.参照）と検査結果の画面（LR）で同じもの。
// 確認済みの報告にだけ出す。指示がなければ「対応の指示なし」と言い切り、読めていないときは言い切らない（HZ-575）。
import type { Ref } from 'react'
import { Button, formatDateTime, Mark, StateLabel } from '../ui'
import type { FollowUpSummary } from './api'
import { awaitsPhysician, cannotExplainText, doubtMark, explainNextText } from './specimenDoubt'
import { followUpStateKind, followUpStateText } from './state'
import styles from './steps.module.css'

export type FollowUpActions = {
  /** この報告の指示。null は読めていない。 */
  readonly items: readonly FollowUpSummary[] | null
  /** 開いている患者の今日の受付から開いているか（［受診時に説明したと記録する］を出す条件）。 */
  readonly explainHere: boolean
  /** ［対応を指示する］（医師だけ。ほかの職種は undefined）。 */
  readonly onInstruct?: () => void
  /** ［受診時に説明したと記録する］（医師だけ）。 */
  readonly onExplain?: (f: FollowUpSummary) => void
  /** 欄の要素（操作の後のフォーカスを置く。UI-7-6・FS-7）。 */
  readonly ref?: Ref<HTMLDivElement>
}

const shownMax = 3
const isOpen = (f: FollowUpSummary) => f.state === 'pending' || f.state === 'unreached'

export function FollowUpLines({ items, explainHere, onInstruct, onExplain, ref }: FollowUpActions) {
  if (items === null)
    return (
      <div ref={ref} tabIndex={-1} className={styles.lines}>
        <p className={styles.line}>
          <b>対応：</b>読み込めていません。指示の有無は、［読み直す］で確かめてください。
        </p>
      </div>
    )
  const canExplain = (f: FollowUpSummary) => onExplain !== undefined && explainHere && isOpen(f) && f.handling === 'explain_at_visit'
  // この場で説明を記録できる指示、開いている指示の順に先に（3件までに切っても、ほかの指示のメモが長くても、これから対応する指示とボタンが隠れないように。V-12）
  const order = (f: FollowUpSummary) => (canExplain(f) ? 0 : isOpen(f) ? 1 : 2)
  const sorted = [...items].sort((a, b) => order(a) - order(b))
  const needsVisit = onExplain !== undefined && !explainHere && items.some((f) => isOpen(f) && f.handling === 'explain_at_visit')
  return (
    <div ref={ref} tabIndex={-1} className={styles.lines}>
      {items.length === 0 && (
        <p className={styles.line}>
          <b>対応：</b>対応の指示なし
        </p>
      )}
      {sorted.slice(0, shownMax).map((f) => (
        <p key={f.followUpId} className={styles.line}>
          {/* 種類の前に間を空けない：診察画面の参照の幅で、状態の印まで1行に入れる（V-12。#1169） */}
          <span>
            <b>対応：</b>
            <span>{f.name}</span>
          </span>
          <StateLabel kind={followUpStateKind(f.state)}>{followUpStateText(f.state, f.linkUnlinked)}</StateLabel>
          {f.specimenDoubt !== null && <Mark kind="caution">{doubtMark(f.specimenDoubt)}</Mark>}
          {/* メモは500字まで入る。長いメモがボタンを画面の外へ押し出さないよう、ボタンはメモの前に置く（V-12） */}
          {canExplain(f) && (
            <Button variant="heavy" disabled={awaitsPhysician(f.specimenDoubt)} aria-describedby={awaitsPhysician(f.specimenDoubt) ? `explain-reason-${f.followUpId}` : undefined} onClick={() => onExplain?.(f)}>
              受診時に説明したと記録する
            </Button>
          )}
          {canExplain(f) && awaitsPhysician(f.specimenDoubt) && (
            <span id={`explain-reason-${f.followUpId}`}>
              <b>{cannotExplainText}</b>
              {explainNextText}
            </span>
          )}
          <span className={styles.muted}>
            指示 {f.instructedBy?.displayName ?? '不明な職員'} {formatDateTime(f.instructedAt).slice(5)}　メモ：{f.memo ?? '（メモなし）'}
          </span>
        </p>
      ))}
      {items.length > shownMax && <p className={styles.line}>ほか {items.length - shownMax}件</p>}
      {needsVisit && <p className={styles.line}>受診時に説明したと記録するのは、診察画面の今日の受付からです。</p>}
      {onInstruct !== undefined && (
        <div>
          <Button onClick={onInstruct}>対応を指示する</Button>
        </div>
      )}
    </div>
  )
}
