// 丸・四角で選ぶ欄のまとまり（診療科・種類・性別など）。見出しと、誤りの文・補足を結び付ける（UI-6-4）。
import { useId, type ReactNode } from 'react'
import styles from './Choices.module.css'

export function Choices({ legend, hint, error, column = false, children }: { legend: string; hint?: string; error?: string | null; /** 1つを1行に並べる（長い文の選択肢）。 */ column?: boolean; children: ReactNode }) {
  const id = useId()
  const failed = error !== undefined && error !== null && error !== ''
  const describedBy = [failed ? `${id}-error` : null, hint !== undefined ? `${id}-hint` : null].filter((x) => x !== null).join(' ')
  return (
    <fieldset className={column ? `${styles.choices} ${styles.column}` : styles.choices} aria-describedby={describedBy === '' ? undefined : describedBy}>
      <legend>{legend}</legend>
      {children}
      {hint !== undefined && (
        <span id={`${id}-hint`} className={styles.hint}>
          {hint}
        </span>
      )}
      {failed && (
        <span id={`${id}-error`} className={styles.error}>
          {error}
        </span>
      )}
    </fieldset>
  )
}

/** 選択肢の1つ（丸か四角と、その文字）。 */
export function Choice({ children }: { children: ReactNode }) {
  return <label className={styles.choice}>{children}</label>
}
