// 同じ検体かもしれない別の報告の取消を、残っている報告を読む人に知らせる囲み（lab-results-import.md 13.8、lab-results-review.md 13.4・13.5。HZ-528）。
// 診察画面（LX）・検査結果の画面（LR）・確認済みにする窓（LC）・報告の画面（LM3）で同じ部品を使う。
// - 出し分けは、職種でなく応答の項目で決める：previousUnlinks があれば取消の中身まで、なければ（管理栄養士）事実だけ。
// - 長い理由は途中で切らない。60字を超えたら一部も出さず、開いて全文を読む形にする。
import type { ReactNode } from 'react'
import { actorText } from '../labMatching/text'
import { formatDate, formatDateTime, Notice } from '../ui'
import { nextStepText, sameGroundsText, shownReasonLimit, sortPreviousUnlinks, unlinkedBeforeText, unlinkedElsewhereText, type PreviousUnlink, type RemainingReport, type UnlinksPlace } from './sameSpecimen'
import styles from './SameSpecimenNotices.module.css'

/** 開くと読める部分。キーボードでも開ける（ブラウザの details）。 */
function Fold({ summary, children }: { summary: string; children: ReactNode }) {
  return (
    <details className={styles.fold}>
      <summary>{summary}</summary>
      <div className={styles.stack}>{children}</div>
    </details>
  )
}

/** 理由は書かれたまま（改行を残す）。 */
function Reason({ text, whole }: { text: string; whole: boolean }) {
  if (whole || text.length <= shownReasonLimit)
    return (
      <span>
        理由：<span className={styles.asWritten}>{text}</span>
      </span>
    )
  return (
    <Fold summary={`理由の全文を読む（${text.length}字）`}>
      <span className={styles.asWritten}>{text}</span>
    </Fold>
  )
}

const relinkedText = (u: PreviousUnlink) => `受付番号 ${u.accessionNo} の報告は、その後、この患者に結び付け直されています。`

/** 取消の1件：どの報告を、だれが、いつ、なぜ取り消したか。 */
function UndoneFacts({ u, whole }: { u: PreviousUnlink; whole: boolean }) {
  return (
    <>
      <span>
        {!u.sameReport && `受付番号 ${u.accessionNo}　${u.sourceName}　採取 ${formatDate(u.collectedOn)}（${sameGroundsText(u)}）。`}
        {actorText(u.unlinkedBy, u.byMe)}が {formatDateTime(u.unlinkedAt)} に取り消しました。
      </span>
      <Reason text={u.reason} whole={whole} />
    </>
  )
}

/**
 * いまの結び付けの前にあった取消（6.4.1 の previousUnlinks）。並びが空なら何も出さない。
 * place が exam のときは短い形：疑いの1文だけを常に出し、残りは開いて読む（値を画面の外へ押し出さない）。
 */
export function PreviousUnlinks({ undone, place, canUndo = true, action }: { undone: readonly PreviousUnlink[]; place: UnlinksPlace; canUndo?: boolean; action?: ReactNode }) {
  const sorted = sortPreviousUnlinks(undone)
  const first = sorted.at(0)
  if (first === undefined) return null
  const rest = sorted.slice(1)
  const exam = place === 'exam'
  const relinked = (u: PreviousUnlink) => !u.sameReport && u.nowLinkedToThisPatient && <strong>{relinkedText(u)}</strong>
  const restItems = rest.map((u) => (
    <div key={u.linkId} className={styles.stack}>
      {/* 先頭が別の報告の取消のとき、同じ報告の取消は、どの報告のことかを文で添える（受付番号を書かないため） */}
      {u.sameReport && !first.sameReport && <span>{unlinkedBeforeText}</span>}
      <UndoneFacts u={u} whole={exam} />
      {relinked(u)}
    </div>
  ))
  const next = <span>{nextStepText(place, canUndo, !first.sameReport)}</span>
  return (
    <div className={styles.box} data-part="previous-unlinks">
      <Notice kind="warning">
        {/* 疑いの文は「注意：」と同じ行から始める（低い画面で、1行でも値を押し下げない） */}
        <span>
          <strong>{first.sameReport ? unlinkedBeforeText : unlinkedElsewhereText}</strong>
          {exam && 'この患者の検体かを確かめてください。'}
        </span>
        <div className={`${styles.stack} ${styles.rest}`}>
          {exam ? (
            <>
              {relinked(first)}
              <Fold summary="取消の理由と、次にすることを読む">
                <UndoneFacts u={first} whole />
                {restItems}
                {next}
              </Fold>
            </>
          ) : (
            <>
              <UndoneFacts u={first} whole={false} />
              {relinked(first)}
              {rest.length > 0 && <Fold summary={`ほか ${rest.length}件の取消を読む`}>{restItems}</Fold>}
              {next}
              {action}
            </>
          )}
        </div>
      </Notice>
    </div>
  )
}

/** 取消の中身が返らない職員（管理栄養士）に、事実だけを出す。 */
export function UnlinkedElsewhereOnly() {
  return (
    <div className={styles.box}>
      <Notice kind="warning">
        <strong>{unlinkedElsewhereText}</strong>この患者の結果として説明する前に、医師に確かめてください。
      </Notice>
    </div>
  )
}

/** 残る報告の1件（受付番号・検査会社・採取日・何が同じか）と、その後に続ける文。 */
export function RemainingLine({ r, subject, children }: { r: RemainingReport; subject?: string; children: ReactNode }) {
  return (
    <span className={styles.wrap}>
      受付番号 {r.accessionNo}　{r.sourceName}　採取 {formatDate(r.collectedOn)}（{sameGroundsText(r, subject)}）。{children}
    </span>
  )
}
