// 知らせ（UI-6-9、visual-design.md 5.8節）。誤り・注意・完了・お知らせを、見出しの文字（HTML に置く）と枠の形で見分ける。
import type { ReactNode } from 'react'
import { useZeroLook } from './lookContext'
import styles from './Notice.module.css'

export type NoticeKind = 'error' | 'warning' | 'done' | 'info'

/** 見出しの文字（ui-writing.md 3.1節）。色や枠だけで種類を表さない。 */
const noticeLabels: Record<NoticeKind, string> = { error: 'エラー', warning: '注意', done: '完了', info: 'お知らせ' }

/**
 * 知らせ。誤りは role="alert"。注意・完了は role="status"。
 * お知らせは、見た目の決まりの形では読み上げの役割を付けない（読み込み時からあるもの。5.8節）。今の見た目では role="status"（これまでどおり）。
 */
export function Notice({ kind, children }: { kind: NoticeKind; children: ReactNode }) {
  const zero = useZeroLook()
  if (!zero) {
    // 今の画面の見た目（web/src/index.css の .notice）。載せ替えまで変えない。
    return (
      <div className={`notice notice-${kind}`} role={kind === 'error' ? 'alert' : 'status'}>
        <strong className="notice-label">{noticeLabels[kind]}：</strong>
        {children}
      </div>
    )
  }
  const role = kind === 'error' ? 'alert' : kind === 'info' ? undefined : 'status'
  return (
    <div className={`${styles.notice} ${styles[kind]}`} role={role} data-kind={kind}>
      <strong className={styles.label}>{noticeLabels[kind]}</strong>
      <div className={styles.body}>{children}</div>
    </div>
  )
}
