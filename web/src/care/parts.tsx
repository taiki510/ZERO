// 継続管理の画面で、作業の種類と検査の指示を出す小さな部品（docs/specs/missed-lab-follow-up.md 12.2・12.6）。
import { kindLabel } from './labFollowUp'
import styles from './MissedLab.module.css'

/** 作業の種類の印。どの種類も同じ形（12.2）。 */
export function TaskKind({ kind }: { kind: string }) {
  return <span className={styles.kind}>{kindLabel(kind)}</span>
}
