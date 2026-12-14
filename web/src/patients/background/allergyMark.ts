// アレルギーの印の状態と形（docs/specs/visual-design.md 5.4節）。帯2の印（AllergyBanner）と、診察画面の処方の面の先頭の文（ExamScreen）が
// 同じ判定と同じクラスを使い、同じ患者・同じ時点で形を食い違わせない（experience-design.md 5.2、HZ-408。#666）。
import type { Allergies } from './api'
import mark from './AllergyMark.module.css'
import type { ReadView } from './useBackgroundRead'

/** アレルギーの印の状態（形を決める。visual-design.md 5.4節）。帯2と処方の面の先頭の文で、同じ読みから同じ判定をする（HZ-408）。 */
export type AllergyLook = 'present' | 'unconfirmed' | 'none' | 'loading' | 'error'

/** 読みの状態から印の状態を決める。「なし（確認済み）」の形は、まとめが none_confirmed（見える範囲で、を含む）のときだけ。 */
export function allergyLook(view: ReadView<Allergies>): AllergyLook {
  switch (view.phase) {
    case 'ok':
      return view.data.summary.overall === 'present' ? 'present' : view.data.summary.overall === 'unconfirmed' ? 'unconfirmed' : 'none'
    case 'failed':
    case 'stale':
      return 'error'
    default:
      return 'loading'
  }
}

/** 印の形のクラス（帯2と処方の面の先頭の文で同じものを使う）。 */
export function allergyMarkClass(look: AllergyLook): string {
  return `${mark.mark} ${mark[look]}`
}
