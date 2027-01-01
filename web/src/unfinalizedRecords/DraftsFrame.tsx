// 記録の下書きの一覧（RD1・RD2）の器（docs/specs/unfinalized-records.md 12.3〜12.5）。
import { useEffect, type ReactNode, type RefObject } from 'react'
import type { ListFailure } from '../prescriptions/useList'
import { Button, formatTime, Notice, ZeroLook } from '../ui'
import type { DraftFacts, DraftList } from './api'
import styles from './drafts.module.css'
import { headText, notListedText, truncatedText } from './text'

type Props = {
  title: string
  titleId: string
  titleRef: RefObject<HTMLHeadingElement | null>
  data: { readonly value: DraftList<DraftFacts>; readonly at: Date } | null
  busy: boolean
  failure: ListFailure | null
  onReread: () => void
  /** 見出しに添える、今の職種では開けない行の数（自分の分だけ）。 */
  cannotOpen?: number
  /** 「ここに出ないもの」の前の文（0件では出さない）と、後に続ける文。 */
  lead: string
  after?: string
  /** 一部だけのときに続ける文。 */
  moreText: string
  children: (body: ReactNode) => ReactNode
}

/** 見出しの行と、一覧の上の文・知らせ。一覧の区画は、置いた画面が作る（children に文と知らせを渡す）。 */
export function DraftsFrame({ title, titleId, titleRef, data, busy, failure, onReread, cannotOpen = 0, lead, after = '', moreText, children }: Props) {
  // 前の画面の［記録の下書きに戻る］などは画面と一緒に消えている。左の列から開いたときは、押した項目が残るので動かさない（UI-7-6）
  useEffect(() => {
    if (document.activeElement === null || document.activeElement === document.body) titleRef.current?.focus()
  }, [titleRef])
  const rereading = busy && data !== null
  return (
    <ZeroLook>
      <section className={styles.screen} aria-labelledby={titleId}>
        <div className={styles.head}>
          <h1 id={titleId} ref={titleRef} tabIndex={-1} className={styles.title}>
            {title}
          </h1>
          {data !== null && <span>{headText(data.value, cannotOpen)}</span>}
          <span role="status" className={`${styles.sub} ${styles.nowrap}`}>
            {busy ? '読み込んでいます…' : data === null ? '' : `${formatTime(data.at)} 時点の内容`}
          </span>
          {/* 待つ間もフォーカスを残す（VD-5-15） */}
          <Button aria-disabled={busy || undefined} onClick={() => !busy && onReread()}>
            {rereading ? '読み直しています…' : '一覧を読み直す'}
          </Button>
        </div>
        {children(
          <>
            {data === null && busy && <p role="status">{title}を読み込んでいます…</p>}
            {failure !== null && !busy && (
              <Notice kind="error">
                {failure === 'denied'
                  ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。'
                  : `${title}を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください（下書きがないという意味ではありません）。`}
              </Notice>
            )}
            {data !== null && (
              <>
                {data.value.total > 0 && <p>{lead}</p>}
                <p className={styles.sub}>
                  {notListedText}
                  {after}
                </p>
                {data.value.truncated && (
                  <Notice kind="warning">
                    {truncatedText(data.value)}
                    {moreText}
                  </Notice>
                )}
              </>
            )}
          </>,
        )}
      </section>
    </ZeroLook>
  )
}
