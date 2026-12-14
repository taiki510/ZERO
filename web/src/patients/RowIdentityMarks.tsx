// 一覧の行の取り違えの印（visual-design.md 5.4節・VD-5-5）：「同じ読みの患者あり」「同一人物の疑い」を、共通部品の印（identity）で氏名の下に出す。
// 印のある行だけ出す。どの行に出すかの判定は rowMarks と同じ（hasSameKana・hasActiveIdentityLink）。
import { Mark } from '../ui'
import styles from './RowIdentityMarks.module.css'
import type { IdentityRow } from './api'

export function RowIdentityMarks({ row }: { row: Pick<IdentityRow, 'hasSameKana' | 'hasActiveIdentityLink'> }) {
  if (!row.hasSameKana && !row.hasActiveIdentityLink) return null
  return (
    <span className={styles.marks}>
      {row.hasSameKana && <Mark kind="identity">同じ読みの患者あり</Mark>}
      {row.hasActiveIdentityLink && <Mark kind="identity">同一人物の疑い</Mark>}
    </span>
  )
}
