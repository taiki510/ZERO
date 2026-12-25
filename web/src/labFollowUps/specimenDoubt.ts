// 同じ検体かもしれない別の結果の取消（docs/specs/lab-result-followups.md 6.6b。HZ-572）。応答の読みと、一覧・詳細・対応の欄・窓で同じ印と文（13.5・13.6）。
// 「医師が確かめた」は「この患者のものと確かめられた」ではない（別の医師が同じ取消を確かめただけのことがある）。伝えてよいと読める文にしない。
import { UnexpectedResponseError } from '../auth/session'

/** 応答の specimenDoubt。null は疑いなし。confirmedByPhysician は、この結果に関わる医師が、取消の知らせを確かめたと記録したか（偽の間は、対応済みにできない）。 */
export type SpecimenDoubt = { readonly confirmedByPhysician: boolean }

/** 項目がない・形が違う応答は「疑いなし」と読まず、読めないものとして扱う（9節・13.12）。 */
export function parseSpecimenDoubt(value: unknown): SpecimenDoubt | null {
  if (value === null) return null
  const confirmed = typeof value === 'object' ? (value as Record<string, unknown>).confirmedByPhysician : undefined
  if (typeof confirmed !== 'boolean') throw new UnexpectedResponseError('同じ検体の取消の印の形が違います')
  return { confirmedByPhysician: confirmed }
}

/** 医師がまだ確かめていない（対応済みにできない）。 */
export const awaitsPhysician = (d: SpecimenDoubt | null): boolean => d !== null && !d.confirmedByPhysician

/** 印の文字。どの画面でも同じ言葉にする（UI-4-2）。 */
export const doubtMark = (d: SpecimenDoubt): string => (d.confirmedByPhysician ? '同じ検体かもしれない結果の取消あり' : '検体の確かめ待ち（医師）')

/** 印の下に出す、次にすることの1行（対応待ちの一覧）。することが決まらない状態では出さない。 */
export function doubtNext(d: SpecimenDoubt, state: string, physician: boolean): string | null {
  const open = state === 'pending' || state === 'unreached'
  if (!open && (state !== 'completed' || d.confirmedByPhysician)) return null
  if (physician) return d.confirmedByPhysician ? '伝える前に検体を確かめる' : '取消の知らせを確かめる'
  return open ? '連絡の前に医師に確かめる' : '伝え直しが要るか医師に確かめる'
}

/** ［対応済みにする］を押せない理由と、断られたときの文。 */
export const cannotCompleteText = '医師が取消の知らせを確かめたと記録するまで、対応済みにできません。'
/** ［受診時に説明したと記録する］を押せない理由と、断られたときの文。 */
export const cannotExplainText = '医師が取消の知らせを確かめたと記録するまで、説明したと記録できません。'
/** 上の後に続ける、次の道。 */
export const explainNextText = '「未確認の結果」の［知らせ］で記録してください。出ていなければ、「結果への対応」でこの指示を開いてください。'
/** 指示の段で「いま説明した」が断られたときの文。 */
export const cannotExplainNowText =
  '同じ検体かもしれない別の結果の取消を、医師がまだ確かめていないため、説明したとは記録できません。指示していません。「いま説明した」を外して指示だけを出し、「未確認の結果」の［知らせ］で確かめたと記録してから、説明を記録してください。'
