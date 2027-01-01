// 知らせ（UI-6-9、visual-design.md 5.8節）。誤り・注意・完了・お知らせを、見出しの文字（HTML に置く）と枠の形で見分ける。
import type { ReactNode } from 'react'
import styles from './Notice.module.css'

export type NoticeKind = 'error' | 'warning' | 'done' | 'info'

/** 見出しの文字（ui-writing.md 3.1節）。色や枠だけで種類を表さない。 */
const noticeLabels: Record<NoticeKind, string> = { error: 'エラー', warning: '注意', done: '完了', info: 'お知らせ' }

/**
 * 知らせ。誤りは role="alert"。注意・完了は role="status"。お知らせは読み上げの役割を付けない（読み込み時からあるもの。5.8節）。
 * 後から出るお知らせを読み上げに届けるときは live を渡す（role="status" になる）。
 */
export function Notice({ kind, live = false, children }: { kind: NoticeKind; live?: boolean; children: ReactNode }) {
  const role = kind === 'error' ? 'alert' : kind === 'info' && !live ? undefined : 'status'
  return (
    <div className={`${styles.notice} ${styles[kind]}`} role={role} data-kind={kind}>
      <strong className={styles.label}>{noticeLabels[kind]}</strong>
      <div className={styles.body}>{children}</div>
    </div>
  )
}
