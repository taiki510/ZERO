import type { ReactNode } from 'react'
import styles from './PickOptions.module.css'

/**
 * 打って探して選ぶ欄（薬・病名）の候補の一覧の入れ物。欄のすぐ下、候補から選んでいない印（UnpickedNotice）の上に置く（#1475、ui-guidelines.md 4節）。
 * 高さに上限があり、候補が多いときは中を送る（印と戻すボタンが、はるか下へ行かないように）。見える位置まで送るのは useShowPick。
 * tabIndex は、送れる一覧に Tab で止まらないため（欄の次は［元の薬に戻す］）。押したときに欄からフォーカスを奪わない。
 */
export function PickOptions({ id, className, children }: { id: string; className?: string; children: ReactNode }) {
  return (
    <ul role="listbox" id={id} tabIndex={-1} className={className === undefined ? styles.list : `${styles.list} ${className}`} onMouseDown={(e) => e.preventDefault()}>
      {children}
    </ul>
  )
}
