// 文書の設定の画面（#550 の E2c）の3つの区画と様式を直す画面が分け合う、知らせの部品（docs/specs/documents.md 29節）。
import type { Ref } from 'react'
import { Button, Notice, type NoticeKind } from '../ui'
import styles from './documentSettings.module.css'

export type Message = { readonly kind: NoticeKind; readonly lines: readonly string[] }
export type ReadFailure = 'forbidden' | 'other'

/** 操作の結果の知らせと、読めなかったことの知らせ。区画の先頭に置き、フォーカスを受ける。 */
export function Messages({ message, failure, what, reading, onRead, ref }: {
  message: Message | null
  failure: ReadFailure | null
  /** 読めなかったもの（「文書の様式」）。 */
  what: string
  reading: boolean
  onRead: () => void
  ref: Ref<HTMLDivElement>
}) {
  if (message === null && failure === null) return null
  return (
    <div ref={ref} tabIndex={-1} className={styles.notices}>
      {message !== null && (
        <Notice kind={message.kind}>
          {message.lines.map((line, i) => (
            <span key={i} className={styles.block}>
              {line}
            </span>
          ))}
        </Notice>
      )}
      {failure !== null && (
        <Notice kind="error">
          <span className={styles.line}>
            <span>{failure === 'forbidden' ? `${what}を読む権限がありません。必要なら管理者に頼んでください。` : `${what}を読み込めませんでした（ないとは限りません）。読み直せるまで、変えられません。`}</span>
            <Button busy={reading} busyText="読み込んでいます…" onClick={onRead}>
              読み直す
            </Button>
          </span>
        </Notice>
      )}
    </div>
  )
}
