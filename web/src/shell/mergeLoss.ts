// 画面のロックで消えた、まだ選んでいない欄・選ばなかった文（#1598。docs/specs/visit-flow.md 14.6.1 の5、nutrition-records.md 15.11）。
// ロックは止めず、解いた後に「あったこと」だけを知らせる。持つのは、どの記録の・どの受付かだけ（氏名・患者ID・文の中身は持たない）。メモリの中だけに置く。

export type MergeLoss = { readonly which: 'exam' | 'nutrition'; readonly encounterId: string }

const same = (a: MergeLoss, b: MergeLoss) => a.which === b.which && a.encounterId === b.encounterId

/** 足す（同じものは1つにする）。まだ読んでいない前の知らせは、次のロックへ引き継ぐ。 */
export const addLosses = (now: readonly MergeLoss[] | undefined, more: readonly MergeLoss[]): readonly MergeLoss[] => [...(now ?? []), ...more.filter((m) => !(now ?? []).some((n) => same(n, m)))]
export const dropLoss = (now: readonly MergeLoss[], gone: MergeLoss): readonly MergeLoss[] => now.filter((n) => !same(n, gone))

const recordName = { exam: '診察の記録', nutrition: '栄養指導の記録' } as const
/** 解いた後の知らせ。今開いている患者のことと読ませないよう、ロックの前の患者のことだと書く（PR #1605 の臨床安全 R1）。 */
export const mergeLostText = (which: MergeLoss['which']): string =>
  `ロックの前に開いていた患者の${recordName[which]}に、まだ選んでいない欄か、選ばなかった文がありました。画面のロックで消えています。記録を開き直して、要る文が入っているか確かめてください。`

/**
 * 記録の画面が、ロックで消えるものの今を知らせる口。
 * set：今あるか（変わるたびに、描き直しを待たずに呼ぶ）。late：画面が消えた後に、前に送った保存が重なっていたと分かった。shown：その受付の記録を開いた。
 */
export type MergeWatch = {
  readonly set: (encounterId: string, left: boolean) => void
  readonly late: (encounterId: string) => void
  readonly shown: (encounterId: string) => void
}
