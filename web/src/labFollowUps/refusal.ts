// 検査結果への対応の書き込みを断られたときの文（docs/specs/lab-result-followups.md 13.6・13.9）。LF2・診察画面・検査結果の画面の窓で同じ文にする。
// サーバーの type ごとに、何が起きたか・記録したか・次にすることを書く。
import { cannotCompleteText, cannotExplainNowText, cannotExplainText } from './specimenDoubt'

/** 断られた操作。文の「記録していません」「指示していません」を合わせる。explain は、受診時に説明したとの記録。 */
export type RefusedAction = 'record' | 'explain' | 'instruct'

export function refusalText(type: string, status: number, action: RefusedAction = 'record'): string {
  const not = action === 'instruct' ? '指示していません。' : '記録していません。'
  switch (type) {
    case 'lab-result-context-mismatch':
      return `画面の患者と、この${action === 'instruct' ? '検査結果' : '指示'}の患者が違います。${not}患者を開き直してください。`
    case 'lab-followup-stopped':
    case 'lab-report-not-linked':
    case 'lab-report-link-conflict':
    case 'lab-followup-link-unlinked':
      return `この結果の結び付けが変わりました。${not}読み直してください。`
    case 'lab-followup-completed':
      return 'この指示は、すでに対応済みになっています。記録していません。'
    case 'lab-followup-withdrawn':
      return 'この指示は、すでに取り下げになっています。記録していません。'
    case 'lab-followup-already-open':
      return '同じ種類の対応が、すでに指示されています。'
    case 'lab-followup-correction-unacknowledged':
      return '先に［訂正後の値を見たと記録する］を押してください。'
    case 'lab-report-not-reviewed':
      return action === 'instruct' ? 'この結果は、医師の確認がまだです。指示していません。読み直して、先に確認済みにしてください。' : '医師が訂正後の値を確認し直すまで、対応済みにできません。'
    case 'lab-followup-identity-suspect':
      return '検体の取り違えの疑いが消えるまで、対応済みにできません。'
    case 'lab-followup-specimen-doubt':
      return action === 'instruct' ? cannotExplainNowText : action === 'explain' ? cannotExplainText : cannotCompleteText
    case 'lab-followup-blocked-correction-unacknowledged':
      return action === 'instruct'
        ? '取り込めていない訂正があるため、説明したとは記録できません。「いま説明した」を外して指示だけを出し、「結果への対応」で訂正を見たと記録してください。'
        : '先に［見たと記録する］を押してください。'
    case 'cannot-read-values':
      return '訂正後の値を見たと記録できるのは、看護師か医師です。看護師か医師に頼んでください。'
    case 'lab-report-changed-since-view':
      return action === 'instruct' ? '結果が訂正されました。最新の内容で確かめ直してください。指示していません。' : '表示した後に、この結果が変わりました。記録していません。最新の内容で確かめ直してください。'
    case 'already-retracted':
      return 'この記録には、すでに誤記の印があります。記録していません。'
    case 'encounter-cancelled':
      return 'この受付では記録できません（取消された受付です）。'
    case 'encounter-not-today':
    case 'occurred-not-on-visit-day':
      return type === 'encounter-not-today' ? 'この受付では記録できません（今日の受付ではありません）。' : `日時が、この受付の日ではありません。${not}今日の日時に直してください。`
    case 'occurred-in-future':
      return `日時が、今より後になっています。${not}今までの日時に直してください。`
    case 'occurred-before-instruction':
      return `日時が、指示した日時より前になっています。${not}日時を直してください。`
    case 'followup-kind-invalid':
      return '選んだ対応の種類は、使えなくなっています。指示していません。種類を選び直してください。'
    case 'request-id-reused':
      return `${not}読み直してから、もう一度行ってください。`
    default:
      if (status === 403) return 'この操作の権限がありません。必要なら管理者に頼んでください。'
      if (status === 404) return `この${action === 'instruct' ? '検査結果' : '指示'}が見つかりません。${not}読み直してください。`
      return `${action === 'instruct' ? '指示' : '記録'}できませんでした。入力は残っています。読み直してから、もう一度押してください。`
  }
}

/** 409 のうち、画面を開いた後に指示・結果が変わったことを表すもの（読み直して確かめ直させる。13.8 の最後の項目）。 */
const staleTypes = new Set([
  'lab-followup-completed',
  'lab-followup-withdrawn',
  'lab-followup-stopped',
  'lab-followup-link-unlinked',
  'lab-report-not-linked',
  'lab-report-link-conflict',
  'lab-report-changed-since-view',
  'lab-followup-correction-unacknowledged',
  'lab-report-not-reviewed',
  'lab-followup-identity-suspect',
  'lab-followup-specimen-doubt',
  'lab-followup-blocked-correction-unacknowledged',
  'already-retracted',
])

export const isStale = (type: string) => staleTypes.has(type)
