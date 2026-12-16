// 状態の印（ui-guidelines.md 4節、visual-design.md 2.6節・5.3節・5.4節）。状態と印は、必ず文字で出す（UI-4-1・UI-3-4）。
// 色と形（枠の線の種類・太さ・地）は文字に添える補助で、文字を CSS の生成内容（::before）にしない。
import styles from './StateLabel.module.css'

/**
 * 状態の種類（ui-guidelines.md 4節の表の行）。形は表の「形の補助」のとおり：
 * - draft（下書き）・proxy（代行入力・未確定）・verbal（口頭指示・未追認）：破線の枠と黄系の淡い地
 * - confirmed（確定）・corrected（訂正あり）・acknowledged（確認済み）：実線の枠、地の色なし
 * - superseded（訂正済み・置き換え済みの古い版）・voided（取消）：灰系の地。打ち消し線は使わない
 * - unconfirmed（未確認の取り込んだ結果）：2px の枠と太字
 * - plain（受付の状態・指示の進み具合）：細い実線の枠だけ。状態ごとに色を変えない（VD-2-7）
 */
export type StateKind = 'draft' | 'proxy' | 'verbal' | 'confirmed' | 'corrected' | 'acknowledged' | 'superseded' | 'voided' | 'unconfirmed' | 'plain'

/** 文字を省いたときに出す文字（ui-guidelines.md 4節の「ラベルの文字」）。版や職員を添える種類は、呼ぶ側が文字を渡す。 */
const defaultText: Partial<Record<StateKind, string>> = {
  draft: '下書き',
  confirmed: '確定',
  acknowledged: '確認済み',
  voided: '取消',
  unconfirmed: '未確認',
}

type StateLabelProps =
  | { kind: 'draft' | 'confirmed' | 'acknowledged' | 'voided' | 'unconfirmed'; children?: string }
  | { kind: 'proxy' | 'verbal' | 'corrected' | 'superseded' | 'plain'; children: string }

const shape: Record<StateKind, string> = {
  draft: 'draftLike',
  proxy: 'draftLike',
  verbal: 'draftLike',
  confirmed: 'solid',
  corrected: 'solid',
  acknowledged: 'solid',
  superseded: 'voidedLike',
  voided: 'voidedLike',
  unconfirmed: 'unconfirmed',
  plain: 'plain',
}

/** 状態のラベル。文字が空でも、色・形だけの状態にせず「不明な状態」と文字で出す（UI-4-1。ui-guidelines.md 4節の「知らない値」と同じ考え）。 */
export function StateLabel(props: StateLabelProps) {
  const text = (props.children ?? defaultText[props.kind] ?? '').trim() || '不明な状態'
  return (
    <span className={`${styles.label} ${styles[shape[props.kind]]}`} data-state={props.kind}>
      {text}
    </span>
  )
}

/**
 * 印の種類（visual-design.md 5.4節）：
 * - allergy（アレルギー：あり）：安全の印。赤の 2px の実線の枠・太字・淡い赤の地
 * - caution（アレルギー：未確認・選び直しが要る・会計連携の要対応）：注意の色の 2px の破線の枠・太字
 * - identity（同じ読みの患者あり・同一人物の疑い）：濃い灰の 2px の実線の枠・太字。いちばん弱い形より、色でなく形で1段強める（#664。HZ-001・HZ-005）
 * - neutral（アレルギー：なし（確認済み）・本日の検査あり・資格確認：未記録 など）：灰の 1px の枠
 * - muted（資格確認：確認済み）：枠なし・補足の色の 14px の文字。済んでいることを知らせるだけで、目を引かせない（5.4節の表、VD-1-1。#819）
 */
export type MarkKind = 'allergy' | 'caution' | 'identity' | 'neutral' | 'muted'

/** 帯2・一覧の行・確かめのダイアログの印。文字が空でも、色・形だけの印にせず「不明な印」と文字で出す（UI-3-4）。 */
export function Mark({ kind, children }: { kind: MarkKind; children: string }) {
  const text = children.trim() || '不明な印'
  return (
    <span className={`${styles.mark} ${styles[kind]}`} data-mark={kind}>
      {text}
    </span>
  )
}
