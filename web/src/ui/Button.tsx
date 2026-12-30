// ボタン（visual-design.md 5.1節）。種類は、主な操作（塗り。1画面に1つ）・通常・控えめ・重い操作（塗らない太い枠）の4つ。
import { useId, type ButtonHTMLAttributes, type ReactNode, type Ref } from 'react'
import styles from './Button.module.css'

export type ButtonVariant = 'normal' | 'primary' | 'quiet' | 'heavy'

type Props = Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'children'> & {
  /** 主な操作（primary）は1つの画面に1つまで（VD-2-1）。確定・取消・送信・印刷は重い操作（heavy。VD-5-1）。 */
  variant?: ButtonVariant
  /** ボタンの文字（動詞。VD-5-2）。アイコンだけのボタンは作らない。 */
  children: ReactNode
  /** 送信中（UI-5-6）：busyText に変えて押せなくする。 */
  busy?: boolean
  /** 送信中の文字（「確定しています…」）。 */
  busyText?: string
  /** 押せないときの理由（UI-5-7・VD-5-3）。押せないときだけ、ボタンの後ろに文字で出す。 */
  disabledReason?: string
  /** ボタンの要素（確かめの窓の最初のフォーカスを［やめる］に置くときなど。Dialog の initialFocus に渡す）。 */
  ref?: Ref<HTMLButtonElement>
}

/**
 * ボタン。既定の type は button（フォームの中で、押すつもりのない送信をしない）。
 * Enter の押し続け（キーの繰り返し）は受けない（UI-5-6）：ブラウザは押している間ずっと click を出すので、操作の結果で
 * フォーカスが次の操作へ移ると、見ていないものまで実行する。
 */
export function Button({ variant = 'normal', busy = false, busyText, disabledReason, disabled, className, type = 'button', children, ref, onKeyDown, ...rest }: Props) {
  const reasonId = useId()
  const off = disabled === true || busy
  const showReason = off && !busy && disabledReason !== undefined && disabledReason !== ''
  const button = (
    <button
      {...rest}
      onKeyDown={(e) => {
        if (e.repeat && e.key === 'Enter') e.preventDefault()
        onKeyDown?.(e)
      }}
      data-variant={variant}
      ref={ref}
      type={type}
      disabled={off}
      aria-busy={busy || undefined}
      aria-describedby={showReason ? reasonId : rest['aria-describedby']}
      className={[styles.button, styles[variant], className].filter(Boolean).join(' ')}
    >
      {busy && busyText !== undefined ? busyText : children}
    </button>
  )
  if (!showReason) return button
  return (
    <span className={styles.withReason}>
      {button}
      <span id={reasonId} className={styles.reason}>
        {disabledReason}
      </span>
    </span>
  )
}
