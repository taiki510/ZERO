// 診察画面の記録の面に出す下書きの選び方（docs/specs/unfinalized-records.md 12.6「出す下書きの決め方」。#1599、HZ-104・HZ-187）。
// この画面は別の画面へ移ると消え、［診察］で戻ると作り直される。「先頭の下書き」に戻すと、別の記録の下書きに書き足す・確定するので、
// 最後に出していた下書きの印を枠（Workspace）が覚え、選び直すすべての所がここの選び方を通す。
import { createContext, useContext } from 'react'

/** 出していた下書き。一覧から開いたときの最初の印は、試みの番号がない（一覧の応答にない。画面が出した時点で足す）。 */
export type DraftMark = { readonly recordId: string; readonly versionNumber: number; readonly attemptNumber: number | null }

export type DraftMemo = {
  readonly mark: DraftMark | null
  /** 印が、［記録の下書き］の一覧で選んだ行のまま（この画面がまだ出していない）。 */
  readonly fromList: boolean
  /** 自分で確定・破棄した下書きの版。残った下書きが出たことを、まだ知らせていない（読み直せないまま離れたとき）。 */
  readonly finished: number | null
  /** 一覧で選んだ追記。最初の1回だけ、その下書きの見出しまで送る。 */
  readonly addendum: { readonly recordId: string; readonly versionNumber: number } | null
}

export const emptyMemo: DraftMemo = { mark: null, fromList: false, finished: null, addendum: null }

/** 枠が持つ覚え。患者を開いた回と受付が違えば、読むと空で、書いても何も起きない。 */
export type DraftMemory = { readonly get: () => DraftMemo; readonly set: (next: DraftMemo) => void }

type Numbered = { readonly recordId: string; readonly versionNumber: number; readonly attemptNumber: number }

/** 印と同じ下書き（同じ記録・版・試み）か。版か試みが違えば、同じ記録でも別の下書き（確定の後に始めた次の訂正など）。 */
const isMarked = (mark: DraftMark, d: Numbered): boolean => mark.recordId === d.recordId && mark.versionNumber === d.versionNumber && (mark.attemptNumber === null || mark.attemptNumber === d.attemptNumber)

/** 出す下書き：印と合うもの、なければ先頭。先頭を直に取らず、いつもここを通す。 */
export const chooseDraft = <T extends Numbered>(mine: readonly T[], mark: DraftMark | null): T | undefined => (mark === null ? undefined : mine.find((d) => isMarked(mark, d))) ?? mine[0]

export const markOf = (d: { readonly recordId: string | null; readonly versionNumber: number; readonly attemptNumber: number } | undefined): DraftMark | null =>
  d === undefined || d.recordId === null ? null : { recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber }

export const pickedGone = '一覧で選んだ下書きは、もう残っていません（別の画面で確定または破棄されています）。'
export const shownGone = '前に出していた下書きは、もう残っていません（確定または破棄されています）。'

/** 開いた・戻ったときに、出すはずの下書きがなかったことの知らせ（あれば null）。 */
export function goneText(memo: DraftMemo, chosen: Numbered | undefined): string | null {
  if (memo.mark === null || (chosen !== undefined && isMarked(memo.mark, chosen))) return null
  return memo.fromList ? pickedGone : shownGone
}

export const draftName = (versionNumber: number): string => (versionNumber === 1 ? '下書き' : `訂正の下書き（第${versionNumber}版）`)

/**
 * 「受付一覧から開き直してください」の行き先（12.6「開き直しを頼む文」）。受付一覧は今日の受付だけなので、［記録の下書き］の一覧から開いた前の日の受付では
 * 行き止まりになる。drafts：自分の下書きが残っていて、［記録の下書き］の一覧から開ける。history：残っていないので、［過去の記録］で見る。
 */
export type ReopenPlace = 'reception' | 'drafts' | 'history'

const inHistory = '左の列の［過去の記録］で確かめてください'

export function reopenText(text: string, place: ReopenPlace): string {
  if (place === 'reception') return text
  // 確定は終わっていて、その後が分からない：確定した行は［記録の下書き］の一覧にない
  const landed = text.replaceAll('［受付一覧に戻る］を押し、この受付を開き直して確かめてください', inHistory)
  return place === 'drafts'
    ? landed.replaceAll('受付一覧から開き直して', '記録の下書きの一覧から開き直して').replaceAll('受付一覧を読み直して', '記録の下書きの一覧を読み直して')
    : landed
        // ［過去の記録］に出る処方は確定したものだけで、作りかけの下書きは出ない（「下書きはない」と読んで、もう一度作らせない）
        .replaceAll('受付一覧から開き直して、処方の下書きが', 'ほかの画面へ移ってから左の列の［診察］で戻り、処方の下書きが')
        .replaceAll(/受付一覧(から開き直して|を読み直して)(ください|、もう一度試してください)/g, inHistory)
        .replaceAll('受付一覧から開き直して、', '左の列の［過去の記録］で、')
}

/** 面と窓の文は、行き先の言葉をここから受け取る（面ごとに書き分けない）。 */
export const ReopenPlaceContext = createContext<ReopenPlace>('reception')

/** 開き直しを頼む文を、今の受付の開き方に合わせる。 */
export function useReopenText(): (text: string) => string {
  const place = useContext(ReopenPlaceContext)
  return (text) => reopenText(text, place)
}
