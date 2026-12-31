// 診察画面を離れる前に、保存できずに残っているもの（#658。UI-3-8）と、その文。Workspace の離れる前の窓と、［状態を戻す］の知らせで使う。

/**
 * unsaved：記録・処方・検査・依頼の下書きを保存できなかった。
 * disease-input：病名の入れかけがある（下書きがないので保存できない）。disease-unknown：病名を確定できたかどうか分かっていない（diseases-ui.md 7.1）。
 * guide-input・guide-unknown：次回の目安の、保存していない入力・保存できたかどうか分かっていないもの（目安は下書きを持たない。next-visit-guide.md 3.2・14.8）。
 * addendum-input：追記の下書きに保存していない入力がある（追記の下書きは自動では保存しない。#548 の画面の確認の必須3）。
 * prescription-unpicked：処方の薬の欄に、候補から選んでいない文字が残っている（打った文字は保存しない。下書きの薬は選んでいる薬のまま。#1475）。
 * prescription-unknown：処方を作る・写す操作の結果が、まだ分かっていない（応答を待つ間を含む）。離れると、同じ操作として確かめ直せない（#1507）。
 * kept-input：別の画面で確定・破棄された下書きに保存できなかった入力が、記録の面に残っている（#1183）。
 */
export type ExamLeft = 'unsaved' | 'prescription-unpicked' | 'prescription-unknown' | 'kept-input' | 'disease-input' | 'disease-unknown' | 'addendum-input' | 'guide-input' | 'guide-unknown'

export const examLeftHeads: Record<ExamLeft, string> = {
  'disease-unknown': '病名を確定できたかどうか分かっていません。',
  'guide-unknown': '次回の目安を保存できたかどうか分かっていません。',
  'prescription-unknown': '処方を作れたかどうか分かっていません。',
  unsaved: '診察の記録の入力を、下書きとして保存できませんでした。',
  'prescription-unpicked': '処方に、候補から選んでいない薬の文字があります（保存されません。下書きの薬は、選んでいる薬のままです）。',
  'kept-input': '保存できなかった入力が、記録の面に残っています。',
  'disease-input': '入れかけの病名があります（病名は確定するまで保存されません）。',
  'guide-input': '次回の目安に、保存していない入力があります（目安は自動では保存されません）。',
  'addendum-input': '追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。',
}

/** 入力ではなく、結果が分からないもの（先に確かめる操作を案内する）。 */
export const isUnknownLeft = (x: ExamLeft): boolean => x === 'disease-unknown' || x === 'guide-unknown' || x === 'prescription-unknown'

/** 処方を作る・写す操作の結果が分からないまま、診察画面を離れる・開き直そうとしたときの案内（#1507）。 */
export const howPrescriptionUnknown = '処方のタブで、作れたかを確かめてください。'
export const notReverted = '状態を戻していません。'
export const notMovedToDocument = '文書を書く画面へは移っていません。'
const alsoUnsaved = '保存できなかった入力もあります。'
const hasUnsaved = '保存できなかった入力があります。'
const saveFirst = '保存するか破棄してから、もう一度［状態を戻す］を押してください。'
/** 保存できなかった入力だけのために、状態を戻さなかった理由。 */
export const notRevertedForUnsaved = `保存できなかった入力があるため、${notReverted}${saveFirst}`
/** 処方を作れたかが分からず、保存できなかった入力もあるために、状態を戻さなかった理由。 */
export const notRevertedForBoth = `${examLeftHeads['prescription-unknown']}${notReverted}${howPrescriptionUnknown}${alsoUnsaved}${saveFirst}`

/**
 * 処方を作れたか分かった後に、出したままの理由から「分かっていません」と確かめる案内を外す（済んだ確かめを、まだ要ると読ませない。UI-4-7）。
 * ほかの理由（保存できなかった入力など）は残す。残る理由がなければ null。
 */
export function withoutPrescriptionUnknown(text: string): string | null {
  const head = examLeftHeads['prescription-unknown']
  if (!text.includes(head)) return text
  const rest = text.replace(head, '').replace(howPrescriptionUnknown, '').replace(alsoUnsaved, hasUnsaved)
  return rest === '' || rest === notReverted || rest === notMovedToDocument ? null : rest
}

/** 記録の保存の失敗の知らせ。前の知らせが「処方を作れたかどうか分かっていません」を出していたら、失敗の文の後ろに残す（置き換えると、処方のことが記録の面から消える。#821、PR #1529 の画面の確認 R3）。 */
export function withSaveFailure(before: string | null, failure: string): string {
  return `${failure}${withoutSaveFailure(before) ?? ''}`
}

/** 記録を保存できた後に、保存の失敗の知らせから残す文。処方を作れたかどうかがまだ分からなければ、そのことだけを残す。なければ null。 */
export function withoutSaveFailure(text: string | null): string | null {
  const head = examLeftHeads['prescription-unknown']
  return text?.includes(head) === true ? `${head}${howPrescriptionUnknown}` : null
}

/**
 * 保存できなかった入力がなくなった後に、notRevertedForUnsaved を消し、notRevertedForBoth から「保存できなかった入力があります」を外す（保存できた入力を、まだだと読ませない。UI-4-7）。
 * 処方を作れたかがまだ分からなければ、その理由は残す。残る理由がなければ null。ほかの知らせは変えない。
 */
export function withoutUnsavedInput(text: string): string | null {
  if (text === notRevertedForUnsaved || text === `${notReverted}${hasUnsaved}${saveFirst}`) return null
  return text === notRevertedForBoth ? text.slice(0, -`${alsoUnsaved}${saveFirst}`.length) : text
}

/**
 * 離れる前の窓の文。残っているものを1行ずつ全部並べ、「失われます」は最後に1回だけ書く。
 * leave は「離れると」「ログアウトすると」。結果が分からないものは、先に確かめる操作の案内をその行に残す。
 */
export function leaveExamLines(left: readonly ExamLeft[], leave: string): readonly string[] {
  const lines = left.map((x) =>
    x === 'disease-unknown'
      ? `${examLeftHeads[x]}${leave}、確かめるための［確定されたか確かめる］も消えます。先に病名のタブで［確定されたか確かめる］を押してください。`
      : x === 'guide-unknown'
        ? `${examLeftHeads[x]}${leave}、確かめるための［保存されたか確かめる］も消えます。先に次回の目安のタブで［保存されたか確かめる］を押してください。`
        : x === 'prescription-unknown'
          ? `${examLeftHeads[x]}${leave}、確かめられなくなります。先に処方のタブで、作れたかを確かめてください。`
          : examLeftHeads[x],
  )
  const inputs = left.filter((x) => !isUnknownLeft(x))
  if (inputs.length === 0) return lines
  const lost = `${leave}、${inputs.every((x) => x === 'unsaved') ? '保存していない入力' : '入れた内容'}は失われます。`
  // 1つだけなら、1つの文のまま出す。
  return left.length === 1 ? [`${lines[0]}${lost}`] : [...lines, lost]
}
