// 確定・取消・破棄を送った後に、何が起きたと書くか（docs/specs/nutrition-records.md 15.11。HZ-104）。部品でない関数だけを置く。
// - 「確定しました」「取消にしました」「破棄しました」と書くのは、自分の要求に 200 が返ったときだけ。
// - 断られたとき・結果が分からないときは、断りの符号と、読み直した記録の状態の組で決める。下書きが消えていることだけで決めない
//   （別の画面で確定されても、破棄されても、下書きは消える）。
import type { Problem } from '../patients/api'
import { formatTime } from '../ui'
import type { EncounterRecords } from './api'
import type { RecordWindow } from './RecordWindows'
import { problemText } from './text'

/** 送った結果。refused は断り（理由が分かるもの）。denied は権限なし。結果が分からないときは null を渡す。 */
export type Outcome = { readonly kind: 'done'; readonly at: string } | { readonly kind: 'refused'; readonly problem: Problem } | { readonly kind: 'denied' }

export type Conclusion = {
  readonly notice: 'done' | 'warning'
  readonly text: string
  /** 対象の下書き・記録がもう操作できない（確定・破棄・取消された）。書きかけの欄を閉じ、残った記録を出す。 */
  readonly ended: boolean
  /** 記録が減った（取消・初版の下書きの破棄）。依頼がどうなったかを続けて書く（15.7）。 */
  readonly removed: boolean
  readonly voided: boolean
}

const time = (at: string | null): string => (at === null ? '' : `（${formatTime(at)}）`)

export function conclude(w: RecordWindow, outcome: Outcome | null, r: EncounterRecords | null): Conclusion {
  const recordId = w.kind === 'void' ? w.record.recordId : w.editing.recordId
  const now = r?.finalizedVersions.find((x) => x.recordId === recordId) ?? null
  const code = outcome?.kind === 'refused' ? outcome.problem.type : null
  const doneAt = outcome?.kind === 'done' ? outcome.at : null
  const of = (notice: Conclusion['notice'], text: string, over: Partial<Conclusion> = {}): Conclusion => ({ notice, text, ended: true, removed: false, voided: false, ...over })
  const still = (text: string) => of('warning', text, { ended: false })
  const refused = problemText(code ?? '') ?? (r === null ? '操作が断られました。記録を読み直せていません。今の状態を確かめてから、もう一度操作してください。' : '操作が断られました。記録を読み直しました。今の状態を確かめてください。')
  const voidedAt = now?.voiding?.voidedAt ?? null

  if (w.kind === 'void') {
    if (doneAt !== null) return of('done', `栄養指導の記録を取消にしました${time(doneAt)}。`, { removed: true, voided: true })
    if (code === 'record-already-voided' || (code !== null && voidedAt !== null)) return of('warning', `この記録は、別の画面で先に取消されています${time(voidedAt)}。取消の理由を確かめてください。`, { removed: true, voided: true })
    if (voidedAt !== null) return of('done', `この記録は取消されています${time(voidedAt)}。`, { removed: true, voided: true })
    if (code === 'open-draft-exists') return still('訂正の下書きが既にあります。取消にするには、先に訂正をやめてください。')
    if (code === 'version-not-latest') return still('この記録は、別の画面で訂正されています。今の版を読み込みました。内容を確かめてから、もう一度操作してください。')
    return still(code === null ? 'この記録は、まだ取消になっていません。もう一度［取消にする］を押してください。' : refused)
  }

  const { versionNumber, attemptNumber, nutritionRequest } = w.editing
  const correction = versionNumber > 1
  const linked = nutritionRequest !== null
  const current = now === null || now.voiding !== null ? '' : now.versionNumber < versionNumber ? `今の記録は第${now.versionNumber}版のままです。` : `今の記録は第${now.versionNumber}版です。`

  if (doneAt !== null) {
    if (w.kind === 'discard') return correction ? of('done', `訂正をやめました${time(doneAt)}。${current}`) : of('done', `下書きを破棄しました${time(doneAt)}。`, { removed: true })
    return correction
      ? of('done', `訂正を確定しました${time(doneAt)}。${linked ? '依頼した医師の画面に、未読の記録として出ます。' : ''}`)
      : of('done', `栄養指導の記録を確定しました${time(doneAt)}。${linked ? '依頼した医師の画面に「未読」と出ます。' : ''}`)
  }

  if (code === 'record-voided' || voidedAt !== null) return of('warning', `この記録は、別の画面で取消されています${time(voidedAt)}。取消の理由を確かめてください。`, { voided: true })

  // 確定されていた：自分の要求か、別の画面（内容が違うことがある）か。200 でないかぎり「確定しました」と書かない
  if (code === 'draft-already-finalized' || (code !== 'draft-discarded' && now !== null && now.versionNumber >= versionNumber)) {
    const at = time(now?.versionNumber === versionNumber ? now.finalizedAt : null)
    const which = correction ? '訂正' : '下書き'
    if (w.kind === 'discard') {
      // ［取消にする］は、この記録に訂正の書きかけがない札にだけ出る
      const canVoid = !correction && now !== null && r !== null && r.encounter.status !== 'cancelled' && !r.myDrafts.some((d) => d.recordId === recordId)
      return of('warning', `この${which}は、別の画面で先に確定されているため、破棄できません${at}。${correction ? current : ''}確定した内容を確かめてください。${canVoid ? '残さない記録なら、［取消にする］を押してください。' : ''}`)
    }
    if (code !== null) return of('warning', `この${which}は、別の画面で先に確定されています${at}。確定の窓で確かめた内容と違うことがあります。確定した内容を確かめてください。`)
    return of('warning', `この${which}は確定されています${at}。別の画面で確定したこともあるので、確定した内容を確かめてください。`)
  }

  // 下書きが残っていない（確定もされていない）＝破棄されていた
  const remains = r === null || r.myDrafts.some((d) => d.recordId === recordId && d.versionNumber === versionNumber && d.attemptNumber === attemptNumber)
  if (code === 'draft-discarded' || !remains) {
    if (w.kind === 'discard') return of('done', `${correction ? '訂正の下書き' : '下書き'}は破棄されています。${correction ? current : ''}`, { removed: !correction })
    return of('warning', correction ? `この訂正の下書きは、別の画面で破棄されています。${current}` : 'この下書きは、別の画面で破棄されています。確定した記録にはなっていません。', { removed: !correction })
  }

  if (code === null) return still('この記録は、まだ下書きです。もう一度、帯のボタンから操作してください。')
  return still(`${w.kind === 'finalize' && r !== null && problemText(code) === null ? 'この記録は、まだ下書きです。' : ''}${refused}`)
}
