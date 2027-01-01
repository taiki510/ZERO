import type { CSSProperties, ReactNode, Ref } from 'react'
import styles from './PickOptions.module.css'

/**
 * 打って探して選ぶ欄（薬・病名・修飾語・検査）の候補の一覧の入れ物。欄のすぐ下、候補から選んでいない印（UnpickedNotice）の上に置く（#1475、ui-guidelines.md 4節）。
 * 薬・病名は高さに上限があり、候補が多いときは中を送る（印と戻すボタンが、はるか下へ行かないように）。
 * full は、上限を付けずに候補を全部出す（修飾語・検査の欄）。
 * どの欄も、欄と選んでいる候補が見える位置まで面を送る useShowPick と一緒に使う（外すと、低い画面で見ていない候補が Enter で入る。HZ-537）。
 * tabIndex は、送れる一覧に Tab で止まらないため（欄の次は［元の薬に戻す］）。押したときに欄からフォーカスを奪わない。
 */
export function PickOptions({ id, full = false, style, ref, children }: { id: string; full?: boolean; style?: CSSProperties; ref?: Ref<HTMLUListElement>; children: ReactNode }) {
  return (
    <ul ref={ref} role="listbox" id={id} tabIndex={-1} className={full ? styles.list : `${styles.list} ${styles.limited}`} style={style} onMouseDown={(e) => e.preventDefault()}>
      {children}
    </ul>
  )
}
