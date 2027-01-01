// 場面ごとの手数の目標（体験の設計 docs/specs/experience-design.md 6節の K の表）。#857
// 通し試験（case01.e2e.ts）の出力で、場面の数と並べて読むための写し。合否にはしない（6節の「合否ではなく」）。
// 表との一致は kTargets.test.ts が6節の表から読んで確かめる。6節を直したら、ここも直す。

export type KTarget = {
  readonly id: string
  /** 目標：入力を除く操作 */
  readonly operations: number
  /** 目標：画面の移り変わり */
  readonly screenChanges: number
}

export const K_TARGETS: readonly KTarget[] = [
  { id: 'K-01', operations: 4, screenChanges: 1 },
  { id: 'K-02', operations: 3, screenChanges: 1 },
  { id: 'K-03', operations: 3, screenChanges: 0 },
  { id: 'K-04', operations: 3, screenChanges: 0 },
  { id: 'K-05', operations: 4, screenChanges: 0 },
  { id: 'K-06', operations: 2, screenChanges: 0 },
  { id: 'K-07', operations: 3, screenChanges: 1 },
  { id: 'K-08', operations: 4, screenChanges: 1 },
  { id: 'K-16', operations: 2, screenChanges: 0 },
  { id: 'K-10', operations: 6, screenChanges: 1 },
  { id: 'K-11', operations: 5, screenChanges: 1 },
  { id: 'K-12', operations: 2, screenChanges: 0 },
  { id: 'K-13', operations: 2, screenChanges: 0 },
  { id: 'K-09', operations: 5, screenChanges: 1 },
  { id: 'K-14', operations: 2, screenChanges: 1 },
  { id: 'K-15', operations: 1, screenChanges: 1 },
  { id: 'K-17', operations: 3, screenChanges: 0 },
  { id: 'K-18', operations: 3, screenChanges: 1 },
  { id: 'K-19', operations: 4, screenChanges: 0 },
  { id: 'K-20', operations: 3, screenChanges: 1 },
  { id: 'K-21', operations: 2, screenChanges: 0 },
  { id: 'K-22', operations: 1, screenChanges: 1 },
  { id: 'K-23', operations: 7, screenChanges: 2 },
  { id: 'K-24', operations: 2, screenChanges: 0 },
  { id: 'K-25', operations: 2, screenChanges: 1 },
  { id: 'K-26', operations: 4, screenChanges: 0 },
  { id: 'K-27', operations: 4, screenChanges: 2 },
  { id: 'K-28', operations: 2, screenChanges: 2 },
  { id: 'K-29', operations: 4, screenChanges: 1 },
  { id: 'K-30', operations: 5, screenChanges: 1 },
  { id: 'K-31', operations: 0, screenChanges: 0 },
  { id: 'K-32', operations: 17, screenChanges: 2 },
  { id: 'K-33', operations: 6, screenChanges: 1 },
  { id: 'K-34', operations: 3, screenChanges: 0 },
  { id: 'K-35', operations: 2, screenChanges: 0 },
  { id: 'K-36', operations: 3, screenChanges: 0 },
  { id: 'K-37', operations: 4, screenChanges: 2 },
  { id: 'K-38', operations: 5, screenChanges: 2 },
  { id: 'K-39', operations: 2, screenChanges: 1 },
]

/** case01.e2e.ts・next-visit.e2e.ts・care-enrollment.e2e.ts・nutrition-records.e2e.ts の場面（id の最初の空白までの名前。「5の引用 …」なら「5の引用」）と K の対応。対応する K がない場面は載せない。 */
const SCENE_TO_K: Readonly<Record<string, { k: string; note?: string }>> = {
  '1': { k: 'K-01' },
  '3': { k: 'K-07', note: '目標の 3 に欄の間の移動（Tab。＋3）は入っていない。場面は欄へ移る操作も数えるため、目標より多くなる' },
  '4': { k: 'K-02', note: '場面は患者を探す手順を含むため、目標より多くなる' },
  '5の引用': { k: 'K-04' },
  '7': { k: 'K-06', note: '今は記録だけの確定（処方・指示は含まない）' },
  '9': { k: 'K-08' },
  '10': { k: 'K-10', note: '印刷の画面の［印刷］はブラウザの外の操作なので数えない（目標の 6 は含む）' },
  '11': { k: 'K-09', note: '開始から長さの欄へ移る Tab を含む（目標は開始・長さの入力を数えない）' },
  '台帳の登録': { k: 'K-20' },
  '栄養指導の記録を書き始める': { k: 'K-25' },
  '書き終えた記録を確定する': { k: 'K-26' },
  '依頼した医師が未読の記録を読む': { k: 'K-27' },
  '問診の書き写し': { k: 'K-29' },
  '問診の確認': { k: 'K-30', note: '画像が1枚の問診。画像が2枚以上なら、2枚目以降を出す操作（枚数−1）が足される' },
}

export type SceneTarget = KTarget & { readonly sceneNote?: string }

/** 場面の id（「1 受付」など）に対応する K と目標。なければ null。 */
export function targetForScene(sceneId: string): SceneTarget | null {
  const hit = SCENE_TO_K[sceneId.split(' ')[0]]
  if (hit === undefined) return null
  const t = K_TARGETS.find((k) => k.id === hit.k)
  return t === undefined ? null : { ...t, sceneNote: hit.note }
}
