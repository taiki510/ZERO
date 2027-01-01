// 診察画面を離れる前に、保存できずに残っているもの（#658。UI-3-8）と、その文。Workspace の離れる前の窓と、［状態を戻す］の知らせで使う。

/**
 * unsaved：記録・処方・検査・依頼の下書きを保存できなかった。
 * disease-input：病名の入れかけがある（下書きがないので保存できない）。disease-unknown：病名を確定できたかどうか分かっていない（diseases-ui.md 7.1）。
 * guide-input・guide-unknown：次回の目安の、保存していない入力・保存できたかどうか分かっていないもの（目安は下書きを持たない。next-visit-guide.md 3.2・14.8）。
 * addendum-input：追記の下書きに保存していない入力がある（追記の下書きは自動では保存しない。#548 の画面の確認の必須3）。
 * prescription-unpicked：処方の薬の欄に、候補から選んでいない文字が残っている（打った文字は保存しない。下書きの薬は選んでいる薬のまま。#1475）。
 * prescription-unknown：処方を作る・写す操作の結果が、まだ分かっていない（応答を待つ間を含む）。離れると、同じ操作として確かめ直せない（#1507）。
 * kept-input：別の画面で確定・破棄された下書きに保存できなかった入力が、記録の面に残っている（#1183）。
 * kept-choice：別の画面の保存と重なって、選ばなかった文が、記録の面に残っている（#1598）。
 * finalize-unknown：記録を確定できたかどうか分かっていない。record-unknown：記録の入力を下書きとして保存できたか分からない（前の保存が分からないままなら、
 * 後の保存が断られた・衝突したときも）。orders-unsaved：そのどちらかのときの、処方・検査・依頼の保存の失敗（unsaved は記録も含む言い方なので使わない。#1521）。
 */
export type ExamLeft = 'finalize-unknown' | 'record-unknown' | 'orders-unsaved' | 'unsaved' | 'prescription-unpicked' | 'prescription-unknown' | 'kept-input' | 'kept-choice' | 'disease-input' | 'disease-unknown' | 'addendum-input' | 'guide-input' | 'guide-unknown'

export const examLeftHeads: Record<ExamLeft, string> = {
  'finalize-unknown': '診察の記録を確定できたかどうか分かっていません。',
  'disease-unknown': '病名を確定できたかどうか分かっていません。',
  'guide-unknown': '次回の目安を保存できたかどうか分かっていません。',
  'prescription-unknown': '処方を作れたかどうか分かっていません。',
  'record-unknown': '診察の記録の入力を、下書きとして保存できたか確かめられませんでした。',
  unsaved: '診察の記録の入力を、下書きとして保存できませんでした。',
  'orders-unsaved': '今回の指示（処方・検査・依頼）に、保存できたと確かめられていない入力があります。',
  'prescription-unpicked': '処方に、候補から選んでいない薬の文字があります（保存されません。下書きの薬は、選んでいる薬のままです）。',
  'kept-input': '保存できなかった入力が、記録の面に残っています。',
  'kept-choice': '選ばなかった文が、記録の面に残っています。',
  'disease-input': '入れかけの病名があります（病名は確定するまで保存されません）。',
  'guide-input': '次回の目安に、保存していない入力があります（目安は自動では保存されません）。',
  'addendum-input': '追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。',
}

/** 入力ではなく、結果が分からないもの（先に確かめる操作を案内する）。 */
export const isUnknownLeft = (x: ExamLeft): boolean => x === 'finalize-unknown' || x === 'record-unknown' || x === 'disease-unknown' || x === 'guide-unknown' || x === 'prescription-unknown'

/** 処方を作る・写す操作の結果が分からないまま、診察画面を離れる・開き直そうとしたときの案内（#1507）。 */
export const howPrescriptionUnknown = '処方のタブで、作れたかを確かめてください。'
export const notReverted = '状態を戻していません。'
export const notMovedToDocument = '文書を書く画面へは移っていません。'

/** 記録を確定できたか分からないまま、診察画面を離れる・開き直そうとしたときの案内（#1521）。 */
export const howFinalizeUnknown = '先に記録の面で［確定されたか確かめる］を押してください。'
/** 記録を確定できたか分からない間は、先に確定を確かめるのが順番なので、ほかに残っているものがあってもこの1つだけを出す（同 9.4・14節）。 */
export const notRevertedForFinalize = `${examLeftHeads['finalize-unknown']}${notReverted}${howFinalizeUnknown}`
export const notMovedForFinalize = `${examLeftHeads['finalize-unknown']}${notMovedToDocument}${howFinalizeUnknown}`
/** 結果が分からないものごとの、先に確かめる操作の案内（記録の保存は notRevertedForRecord が作る）。 */
export const howUnknown = {
  'finalize-unknown': howFinalizeUnknown,
  'disease-unknown': '先に病名のタブで［確定されたか確かめる］を押してください。',
  'guide-unknown': '先に次回の目安のタブで［保存されたか確かめる］を押してください。',
  'prescription-unknown': howPrescriptionUnknown,
} as const

/** 記録の下書きの保存の結果が、分からないまま残っている。noResponse：最後の保存に応答がなかった（通信を確かめるよう書く）。 */
export type SaveUnknown = { readonly noResponse: boolean }
/** 分からない保存の後の、記録の今。conflict：別の画面の保存と重なって、両方で変わった欄の残す文を選ぶのを待っている。stopped：ほかの理由で書けなくなり、もう保存を送れない。 */
export type AfterSaveUnknown = SaveUnknown & { readonly now: 'open' | 'conflict' | 'stopped' }
const recordUnknownHead = '診察の記録を下書きとして保存できたか確かめられませんでした。入力は残っています。'
const pressRevertAgain = 'もう一度［状態を戻す］を押してください。'
/** 残っている入力（病名の入れかけなど）も片付けてから押し直すよう頼む文。 */
const restFirst = `残っている入力を保存・確定するか消してから、${pressRevertAgain}`
const howRecordUnknown = (record: AfterSaveUnknown, chooseFrom: string, then: string): string =>
  record.now === 'stopped'
    ? '要る文を写してから、受付一覧から開き直してください。'
    : record.now === 'conflict'
      ? `${chooseFrom}欄の残す文を選び、保存できてから、${then}`
      : `${record.noResponse ? '通信を確かめて、' : ''}［下書きを保存する］を押し、保存できてから、${then}`

/** 記録を保存できたか分からないために、状態を戻さなかった知らせ（#1521 の画面の設計 9.2）。others：ほかに残っているもの（あれば、1つの知らせに並べる）。 */
export function notRevertedForRecord(record: AfterSaveUnknown, others: readonly ExamLeft[]): string {
  const how = howRecordUnknown(record, '下に並べた', pressRevertAgain)
  const inputs = others.some((x) => !isUnknownLeft(x))
  return [
    ...others.map((x) => examLeftHeads[x]),
    record.now === 'conflict' ? '' : recordUnknownHead,
    notReverted,
    ...others.map((x) => (x in howUnknown ? howUnknown[x as keyof typeof howUnknown] : '')),
    how,
    inputs ? restFirst : '',
  ].join('')
}
/** 文書を書く画面へ移らなかった知らせのうち、記録のこと（同 9.3）。ほかに残っているものの文は、呼ぶ側が前に置く。 */
export function notMovedForRecord(record: AfterSaveUnknown): string {
  return `${record.now === 'conflict' ? '' : recordUnknownHead}${notMovedToDocument}${howRecordUnknown(record, '記録の面に並べた', 'もう一度押してください。')}`
}

/** 記録の今（出したままの理由が、まだ事実かを見る）。save：保存が分からない（open）・衝突して選ぶのを待っている（conflict）・分からないことはもうない（settled）。 */
export type RecordNow = { readonly save: 'open' | 'conflict' | 'settled'; readonly finalizeUnknown: boolean }
/**
 * 記録を保存できたか・確定できたかが分かった後（保存できた・衝突した・選び終えた・確かめ直した）に、出したままの理由から、そのことと頼む操作を外す（UI-4-7。#1521）。
 * ほかの理由は残す。残る理由がなければ null。関係のない知らせは変えない。
 */
export function withoutRecordUnknown(text: string, now: RecordNow): string | null {
  const gone: string[] = []
  const thens = [pressRevertAgain, 'もう一度押してください。']
  if (!now.finalizeUnknown && text.includes(howFinalizeUnknown)) gone.push(examLeftHeads['finalize-unknown'], howFinalizeUnknown)
  if (now.save !== 'open') gone.push(recordUnknownHead, ...[true, false].flatMap((noResponse) => thens.map((then) => howRecordUnknown({ noResponse, now: 'open' }, '', then))))
  if (now.save !== 'conflict') gone.push(...['下に並べた', '記録の面に並べた'].flatMap((from) => thens.map((then) => howRecordUnknown({ noResponse: false, now: 'conflict' }, from, then))))
  const rest = gone.reduce((left, part) => left.replace(part, ''), text)
  if (rest === text) return text
  return rest === notReverted || rest === notMovedToDocument || rest === `${notReverted}${restFirst}` ? null : rest
}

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
  const lines = left.map((x) => {
    switch (x) {
      case 'finalize-unknown':
        return `${examLeftHeads[x]}${leave}、確かめるための［確定されたか確かめる］も消えます。${howFinalizeUnknown}`
      case 'record-unknown':
        return `${examLeftHeads[x]}${leave}、確かめられないまま、入力が失われるか、下書きに残ります。残すときも、消すときも、先に［この画面に残る］を押してください。`
      case 'disease-unknown':
        return `${examLeftHeads[x]}${leave}、確かめるための［確定されたか確かめる］も消えます。${howUnknown[x]}`
      case 'guide-unknown':
        return `${examLeftHeads[x]}${leave}、確かめるための［保存されたか確かめる］も消えます。${howUnknown[x]}`
      case 'prescription-unknown':
        return `${examLeftHeads[x]}${leave}、確かめられなくなります。先に処方のタブで、作れたかを確かめてください。`
      default:
        return examLeftHeads[x]
    }
  })
  const inputs = left.filter((x) => !isUnknownLeft(x))
  if (inputs.length === 0) return lines
  // 記録を保存できたか分からないときは、記録も必ず失われると読ませない（#1521）
  const lost = `${leave}、${left.includes('record-unknown') ? 'ほかの入れた内容' : inputs.every((x) => x === 'unsaved' || x === 'orders-unsaved') ? '保存していない入力' : '入れた内容'}は失われます。`
  // 1つだけなら、1つの文のまま出す。
  return left.length === 1 ? [`${lines[0]}${lost}`] : [...lines, lost]
}
