// 区切りの枠（面・カード。visual-design.md 5.6節・6節の型）。見出しと、見出しの右の操作を持つ。
import { useId, type ReactNode, type Ref } from 'react'
import { StateLabel } from './StateLabel'
import styles from './Panel.module.css'

type Props = {
  /** 枠の見出し（面は 16px、カードは 18px。3.2節）。 */
  title: string
  /** 見出しを画面に出さず、読み上げだけにする（中に見出しのある節を並べる面で、面の見出しを重ねると高さを取るとき。#822 の会計連携の左の面）。 */
  titleHidden?: boolean
  /** 見出しの段（h2・h3）。画面の見出し（h1）の下に置く。 */
  level?: 2 | 3
  /**
   * pane：画面の中の面（参照・記録・指示）。card：詳細の型のカード。
   * today：今日に関わるカード（2px の枠で先頭に。6節の詳細の型）。
   */
  variant?: 'pane' | 'card' | 'today'
  /** 下書きの面（破線の枠と下書きの地）。見出しの横に「下書き」の文字を必ず出す（UI-4-1。地の色だけで表さない）。 */
  draft?: boolean
  /** 見出しのすぐ横に置く補足（どの患者のものか、何時の時点の内容か）。見出しの文字には入れず、枠の名前（読み上げ）には含める。 */
  titleNote?: ReactNode
  /** 見出しの id（帯2など、枠の外からこの見出しへ移すとき）。省けば作る。 */
  headingId?: string
  /** 見出しの右に置く、その枠の操作。 */
  actions?: ReactNode
  /** 操作の結果が出たとき、見出しへフォーカスを移す画面が渡す（UI-6-5・7-6）。渡すと、見出しにフォーカスを置けるようになる（Tab の止まりは増えない）。 */
  headingRef?: Ref<HTMLHeadingElement>
  children: ReactNode
}

/** 区切りの枠。入力欄・ボタン・表は、地（bg）の上でなくこの枠（surface）の上に置く（2.7節）。 */
export function Panel({ title, titleHidden = false, level = 2, variant = 'pane', draft = false, titleNote, headingId, actions, headingRef, children }: Props) {
  const made = useId()
  const id = headingId ?? made
  const noteId = `${made}-note`
  const Heading = level === 2 ? 'h2' : 'h3'
  return (
    <section aria-labelledby={titleNote === undefined ? id : `${id} ${noteId}`} className={[styles.panel, styles[variant], draft ? styles.draft : ''].filter(Boolean).join(' ')}>
      <div className={titleHidden ? 'visually-hidden' : styles.head}>
        <Heading id={id} ref={headingRef} tabIndex={headingRef !== undefined || headingId !== undefined ? -1 : undefined} className={styles.title}>
          {title}
        </Heading>
        {titleNote !== undefined && (
          <span id={noteId} className={styles.note}>
            {titleNote}
          </span>
        )}
        {draft && <StateLabel kind="draft" />}
        {actions !== undefined && (
          <>
            <span className={styles.spacer} />
            <span className={styles.actions}>{actions}</span>
          </>
        )}
      </div>
      <div className={styles.content}>{children}</div>
    </section>
  )
}
