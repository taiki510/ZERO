// 業務画面の見出しの行（docs/specs/visual-design.md 6節の VD-6-3。#1601）。
// 左から画面の名前（h1）→ 対象や期間・補足（children）、右の端に操作（actions）。画面は、この行をスクロールする区画の外に置く。
// 入りきらないときは折り返す。children がないときは、名前（患者ID・氏名を含むことがある）が行の中で折り返し、操作は右の端から動かない。
import type { ReactNode, Ref } from 'react'
import styles from './ScreenHead.module.css'

type Props = {
  /** h1 の id（画面の区画の aria-labelledby が指す）。 */
  readonly id: string
  readonly title: ReactNode
  /** 名前へフォーカスを移す画面だけ渡す（tabIndex={-1} を付ける）。 */
  readonly titleRef?: Ref<HTMLHeadingElement>
  /** 対象・期間・補足。 */
  readonly children?: ReactNode
  /** 右の端の操作。折り返すときは、まとまりのまま次の段の右へ送る。 */
  readonly actions?: ReactNode
}

export function ScreenHead({ id, title, titleRef, children, actions }: Props) {
  const alone = children === undefined
  return (
    <div className={styles.head}>
      <h1 id={id} ref={titleRef} tabIndex={titleRef === undefined ? undefined : -1} className={alone ? `${styles.title} ${styles.fill}` : styles.title}>
        {title}
      </h1>
      {children}
      {actions !== undefined && <div className={styles.actions}>{actions}</div>}
    </div>
  )
}

/** 見出しの行の補足（14px・淡い文字）。 */
export function ScreenSub({ children }: { children: ReactNode }) {
  return <span className={styles.sub}>{children}</span>
}
