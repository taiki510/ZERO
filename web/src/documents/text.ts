// 文書の画面の文（docs/specs/documents.md 20.3〜20.10・20.13・26.3・26.7）。言葉をここに集め、画面ごとに書き分けない。
import { formatDate, formatDateOf, formatDateWithWeekday, formatTime } from '../ui'
import { todayIso } from '../billing/receiptFormat'
import type { Candidate, CarePlanReview, DocumentContent, DocumentField, DocumentNotice, DocumentRead, FieldSource, PlanRound, SourceValue } from './api'

export const REVIEW_UNREAD = '療養計画書の直前の交付：読み込めませんでした。'
export const REVIEW_REASON = `${REVIEW_UNREAD}文書の面を開くと、理由を選んで読めます。`
export const LIST_UNREAD = '文書を読み込めませんでした。ないとは限りません。'
export const EXAM_UNSAVED = '診察の下書きを保存できませんでした。入力は残っています。'
/** 理由の欄に添える文（理由は文書に残り、消せない。20.10）。 */
export const OTHER_PATIENT = 'ほかの患者の氏名や患者IDは書かないでください。'
export const DRAFT_UNREAD = '下書きを読み込めませんでした。'

export const SAVE_UNKNOWN = '保存されたか分かりません。入力は残っています。通信を確かめて、もう一度［下書きを保存する］を押してください。'
export const SAVE_FAILED = '保存できませんでした。入力は残っています。'
export const CONFLICT = 'この下書きは、別の画面で先に保存されています。入力は残っています。'
export const DISCARDED_ELSEWHERE = 'この下書きは、別の画面で破棄されています。入力は残っていますが、保存できません。'
export const COPY_AFTER_SAVE_FAILED = '入力を保存できなかったため、写していません。入力は残っています。'
export const CHANGED_IN_WINDOW = '確かめている間に内容が変わりました。もう一度確かめてください。'
export const FINALIZE_UNKNOWN = '確定できたか分かりません。'
export const FINALIZE_UNCONFIRMED = '確定できたか確かめられませんでした。'
export const UNREVIEWED = '次の検査結果を、医師がまだ確認していません。'
export const LATE_SAVE_FAILED = '前に開いていた文書の、最後の入力を保存できませんでした。その文書を開いて、足りない所を確かめてください。'

const at = (time: string) => formatTime(time)
export const finalizedElsewhere = (time: string, during: 'save' | 'finalize'): string =>
  `この文書は、別の画面で先に確定されています（${at(time)}）。${during === 'save' ? '入力は残っていますが、保存できません。' : '確定の窓で確かめた内容と違うことがあります。'}確定した内容を確かめてください。`
/** 自分の確定が届いたのか、別の画面で確定されたのかが分からないとき（26.7）。 */
export const finalizedSomehow = (time: string): string => `この文書は確定されています（${at(time)}）。別の画面で確定したこともあるので、確定した内容を確かめてください。`
export const finalizedText = (title: string, version: number, time: string | Date): string => `${title} 第${version}版を確定しました（${formatTime(time)}）。`

/** 患者の取り違えの 409（20.13）。 */
export const mismatchText = (code: string, finalizing: boolean): string => {
  const what = code === 'document-source-not-of-patient' ? '差し込む値' : code === 'copy-source-not-of-patient' ? '写す元' : 'この文書'
  return `開いている患者と、${what}の患者か受付が合いません。${finalizing ? '確定していません。' : '何も保存していません。'}`
}

/** 直前の交付（26.3）。計算済みの月数・日数を並べるだけで、日付は計算しない（HZ-595）。 */
export function reviewText(review: CarePlanReview | null): { readonly line: string; readonly highlight: string | null; readonly settingUnreadable: boolean } {
  if (review === null) return { line: '療養計画書の交付の記録なし', highlight: null, settingUnreadable: false }
  const { months, days } = review
  const since = months === 0 && days === 0 ? '今日' : months === 0 ? `${days}日前` : days === 0 ? `${months}か月前` : `${months}か月と${days}日前`
  return {
    line: `療養計画書の直前の交付 ${formatDate(review.handedOverOn)}（${since}）`,
    highlight: review.highlight ? `設定の月数${review.highlightAfterMonths === null ? '' : `（${review.highlightAfterMonths}か月）`}を過ぎています` : null,
    settingUnreadable: review.settingUnreadable,
  }
}

/** 受付の言葉。本日でなければ、日付と「本日の受付ではありません」を書く（HZ-006）。 */
export const visitText = (e: DocumentRead['encounter']): string =>
  e.isToday ? `本日 ${formatTime(e.acceptedAt)} 受付` : `${formatDateWithWeekday(e.acceptedAt)} ${formatTime(e.acceptedAt)} の受付（本日の受付ではありません）`

/** 文書を短く名指しする（画面の外の知らせ。患者の氏名は入れない）。 */
export const documentName = (doc: { readonly title: string; readonly encounter: { readonly acceptedAt: string } }): string => `${doc.title}（${formatDateOf(doc.encounter.acceptedAt)} の受付）`

export const roundText = (r: PlanRound | null): string => (r === null ? '（空）' : r.kind === 'initial' ? '初回' : r.number === null ? '継続' : `継続（${r.number}回目）`)

/** UCUM の単位を読める形にする（紙と同じ値の言葉。様式の単位の文字はそのままでは mm[Hg]・kg/m2）。 */
export const unitLabel = (unit: string | null): string => (unit === null ? '' : unit.replace('mm[Hg]', 'mmHg').replace('kg/m2', 'kg/m²'))

const pair = (value: string | null, value2: string | null): string => (value2 === null ? (value ?? '') : `${value ?? '―'}/${value2}`)
export const amount = (value: string | null, value2: string | null, unit: string | null): string => `${pair(value, value2)} ${unitLabel(unit)}`.trim()
export const sourceAmount = (s: Pick<SourceValue, 'value' | 'value2' | 'unit' | 'text'>): string => (s.value === null ? (s.text ?? '') : amount(s.value, s.value2, s.unit))

const dayText = (iso: string): string => (iso === todayIso() ? `本日（${formatDate(iso)}）` : formatDate(iso))
const dayTime = (time: string): string => (formatDateOf(time) === formatDate(todayIso()) ? `本日（${formatDateOf(time)}）${formatTime(time)}` : `${formatDateOf(time)} ${formatTime(time)}`)

/** 値の日付（測った日時か採取日）。今日の値には「本日」と日付を両方書く（20.5）。 */
export function sourceDate(s: Pick<SourceValue, 'measuredAt' | 'collectedOn' | 'sourceKind'> & { readonly date?: string | null }): string {
  if (s.sourceKind === 'lab_result') {
    const on = s.collectedOn ?? s.date ?? null
    return on === null ? '採取日なし' : `採取 ${dayText(on)}`
  }
  if (s.measuredAt !== null) return `${dayTime(s.measuredAt)} 測定`
  return s.date === null || s.date === undefined ? '' : dayText(s.date)
}

const kindNames: Record<string, string> = { preinterview: '予診', lab_result: '検査結果', disease: '病名', prescription: '処方' }
/** 出所：種類と項目の名前。 */
export const sourceName = (s: Pick<SourceValue, 'sourceKind' | 'itemName'>): string => `${kindNames[s.sourceKind] ?? '不明な出所'}${s.itemName === null ? '' : `　${s.itemName}`}`

/** 候補の行の、出所の説明（検査は符号と検査会社も。HZ-586）。 */
export const candidateOrigin = (c: Candidate): string =>
  [sourceName(c) + (c.sourceKind === 'lab_result' && c.itemCode !== null ? `〔${c.itemCode}〕` : ''), c.sourceName, c.recordedByName === null ? null : `記録 ${c.recordedByName}`].filter((t) => t !== null).join('　')

export const refusedReason = (c: Candidate): string => (c.reason === 'unreviewed' ? '未確認のため差し込めない' : c.reason === 'unit-mismatch' ? `単位が違うため差し込めない（${c.unit ?? '単位なし'}）` : '差し込めない（理由が分かりません）')

/** 検査結果を名指しする（［…の結果を開く］）。 */
export const resultName = (label: string, s: Pick<SourceValue, 'collectedOn'>): string => `${label}（採取 ${s.collectedOn === null ? '日付なし' : formatDate(s.collectedOn)}）`

export type SourceMark = { readonly mark: string; readonly text: string; readonly strong: boolean }

/** 出所の印と、続く文（20.10・26.3）。印は、その値を読む所すべてに出す。 */
export function sourceMarks(label: string, s: FieldSource): SourceMark[] {
  const marks: SourceMark[] = []
  const kind = kindNames[s.sourceKind] ?? '元の記録'
  if (s.state === 'unlinked') marks.push({ mark: '別の患者の値だった', text: `${label} は別の患者の検査結果でした（結び付けが取り消されました）。`, strong: true })
  if (s.state === 'superseded') {
    if (s.sourceKind === 'disease' || s.sourceKind === 'prescription')
      marks.push({ mark: '新しい版に変わった', text: `${kind}「${s.itemName ?? s.text ?? label}」が${s.currentVersionNumber === null ? '新しい版' : `第${s.currentVersionNumber}版`}になりました（訂正か、転帰などの変更）。`, strong: false })
    else marks.push({ mark: '出所が訂正された', text: `${label} の${kind}が訂正されました。${s.currentValue === null ? '' : `今の値：${sourceAmount(s.currentValue)}（${sourceDate(s.currentValue)}）。`}`, strong: false })
  }
  if (s.state === 'withdrawn') marks.push({ mark: '出所が取消された', text: `${label} の${kind}が取消されました。`, strong: false })
  if (s.state === 'unknown') marks.push({ mark: '確かめられない', text: `${kind}を読めませんでした。今の値とは限りません。`, strong: false })
  if (s.blockedCorrection) marks.push({ mark: '取り込めていない訂正あり', text: 'この検査結果に、検査会社の訂正が届いていますが、取り込めていません。', strong: false })
  if (s.linkReviewMissing)
    marks.push({ mark: '結び付け直した後、未確認', text: 'この検査結果は、患者との結び付けを一度取り消した後、この患者に結び付け直されています。その後、医師がまだ確認していません。', strong: false })
  return marks
}

/** 写した欄が、写したままか。サーバーが比べられなかったときに、「直した」とも「写したまま」とも言い切らない（HZ-593）。 */
export type CopiedAs = 'unchanged' | 'edited' | 'unknown'
export const copiedTag: Record<CopiedAs, string> = { unchanged: '前回から写したまま', edited: '写した後に直した', unknown: '前回から写した（直したか確かめられない）' }
/** 保存してある中身について。写していない欄は null。 */
export const copiedAs = (copied: DocumentField['copied']): CopiedAs | null => (copied === null ? null : copied.unchanged === null ? 'unknown' : copied.unchanged ? 'unchanged' : 'edited')

/** 写した元の印（20.10）。 */
export function copiedMarks(copied: NonNullable<DocumentField['copied']>): SourceMark[] {
  const from = copied.from === null ? '写した元の療養計画書' : `${formatDate(copied.from.date)} の療養計画書`
  if (copied.state === 'superseded') return [{ mark: '写した元が訂正された', text: `${from}は${copied.from === null ? '新しい版' : `第${copied.from.currentNumber}版`}になりました。`, strong: false }]
  if (copied.state === 'cancelled') return [{ mark: '写した元が取消された', text: `${from}は取消されました。別の患者の内容が含まれていないか、写した文を読み直してください。`, strong: false }]
  if (copied.state === 'unknown') return [{ mark: '写した元を確かめられない', text: '写した元の療養計画書の今の状態を読めませんでした。', strong: false }]
  return []
}

/** 確定の窓の知らせの1件（チェックの文の、事実の側と確かめたことの側）。 */
export function noticeText(n: DocumentNotice): { readonly fact: string; readonly confirm: string } {
  const from = `写した元の療養計画書${n.document === null ? '' : `（${formatDate(n.document.date)}）`}`
  if (n.kind === 'copied_superseded') return { fact: `${from}が、${n.document === null ? '新しい版' : `第${n.document.currentNumber}版`}に訂正されました。`, confirm: '今回の文のまま確定してよいと確かめた' }
  if (n.kind === 'copied_cancelled') return { fact: `${from}が取消されました。別の患者の内容が含まれていないか、写した文を読み直してください。`, confirm: '今回の文のまま確定してよいと確かめた' }
  if (n.kind === 'lab_blocked_correction') return { fact: 'この検査結果に、取り込めていない訂正があります。', confirm: '差し込んだ値のまま確定してよいと確かめた' }
  return { fact: `知らない種類の知らせがあります（${n.kind}）。`, confirm: '今の内容のまま確定してよいと確かめた' }
}

/** 値の由来。edited・manual だけが日付を付けられる（20.5）。 */
export type ValueOrigin = 'empty' | 'inserted' | 'edited' | 'manual'

/** 画面が書かせない欄（確定した時点の値を、サーバーが入れる）。下書きについての文。 */
export const fixedFieldText: Record<string, string> = {
  patient_identity: '確定した時点の氏名・生年月日を載せます',
  patient_sex: '確定した時点の性別を載せます',
  patient_address: '確定した時点の住所を載せます',
  patient_signature: '紙に手で書く欄です',
  physician: '確定した医師の氏名を載せます',
  facility: '確定した時点の医療機関の名前・所在地を載せます',
}

export const isValueKind = (kind: string) => kind === 'value' || kind === 'blood_pressure'
export const isListKind = (kind: string) => kind === 'disease_list' || kind === 'prescription_list' || kind === 'lab_list' || kind === 'measurement_list'
export const isChoiceKind = (kind: string) => kind === 'multi_choice' || kind === 'single_choice'
/** 前回の計画から写せる欄（DocumentTypes.cs の FieldRoles.IsCopyable と同じ）。 */
export const isCopyable = (f: Pick<DocumentField, 'kind' | 'role'>): boolean =>
  (f.kind === 'text' && (f.role === 'goal' || f.role === 'behavior_goal' || f.role === 'guidance')) || (isChoiceKind(f.kind) && f.role === 'focus_area')

/**
 * 管理者が様式を直したために、前回の欄を今回の欄へ写せない理由（サーバーの CopyAsync の照らしと同じ。HZ-584）。写せるなら null。
 * 符号が同じでも、名前・役割・選んだ言葉が違えば、前回の文は意味の違う欄に入る。
 */
export function copyRefusal(from: DocumentField, to: DocumentField): string | null {
  if (from.label !== to.label) return `今回の様式では、この欄の名前が「${to.label}」に変わっています。`
  if (from.kind !== to.kind || from.role !== to.role) return '今回の様式では、この欄の役割（目標・行動・指導など）が変わっています。'
  const gone = from.choices.filter((c) => from.selected.includes(c.choiceKey) && !to.choices.some((x) => x.choiceKey === c.choiceKey && x.label === c.label))
  return gone.length === 0 ? null : `前回選んだ「${gone.map((c) => c.label).join('」「')}」が、今回の選択肢にありません。`
}
/** 選んだのに写らなかった欄の知らせ。 */
export function notCopiedText(from: readonly DocumentField[], to: readonly DocumentField[], keys: readonly string[]): string {
  const lines = keys.map((key) => {
    const [a, b] = [from.find((f) => f.fieldKey === key), to.find((f) => f.fieldKey === key)]
    const why = a === undefined || b === undefined ? null : (a.text ?? '') === '' && a.selected.length === 0 ? '前回の欄が空です。' : copyRefusal(a, b)
    return `「${a?.label ?? b?.label ?? '名前の分からない欄'}」は写していません。${why ?? '前回と今回で、欄の内容が合いません。'}`
  })
  return `${lines.join('')}今回の内容を確かめて入れてください。`
}

/** 読むだけで見せる中身の1つの欄（前回の計画・確定した内容・確定の窓で共通）。 */
export function contentText(content: DocumentContent, f: DocumentField): string {
  if (f.kind === 'entry_date') return content.entryDate === null ? '（空）' : formatDate(content.entryDate)
  if (f.kind === 'plan_round') return roundText(content.planRound)
  if (f.kind === 'text') return f.text === null || f.text === '' ? '（空）' : f.text
  if (f.kind === 'understood_check') return f.checked ? 'はい' : '（チェックなし）'
  if (isChoiceKind(f.kind)) return f.selected.length === 0 ? '（空）' : f.choices.filter((c) => f.selected.includes(c.choiceKey)).map((c) => c.label).join('、')
  if (isValueKind(f.kind)) return f.value === null ? '（空）' : amount(f.value, f.value2, f.unitText)
  if (isListKind(f.kind)) return f.sources.length === 0 ? '（空）' : ''
  const text = fixedFieldText[f.kind] ?? '確定した時点の値を載せます'
  // 確定した版では、もう載っている（値そのものは応答にない）
  return 'versionId' in content ? text.replace(/載せます$/, '載せています') : text
}

export const originOf = (f: Pick<DocumentField, 'value' | 'value2' | 'source'>): ValueOrigin =>
  f.source === null ? (f.value === null ? 'empty' : 'manual') : f.value === f.source.value && f.value2 === f.source.value2 ? 'inserted' : 'edited'

const originNames: Record<Exclude<ValueOrigin, 'empty'>, string> = { inserted: '差し込み', edited: '手で直した', manual: '手で入れた' }
/** 候補の見出しの「今の値」（20.5）。差し込んだままの値には、入れ替わることを書かない（見本 do-values.html）。 */
export const currentValueText = (value: string, origin: Exclude<ValueOrigin, 'empty'>): string => `今の値：${value}（${originNames[origin]}）${origin === 'inserted' ? '' : '。差し込むと入れ替わります'}`

/** 値の由来の1行（20.5）。文字で区別し、色を付けない。 */
export function originText(origin: ValueOrigin, source: FieldSource | null): string {
  if (origin === 'empty') return 'まだ入れていません'
  if (origin === 'manual' || source === null) return '手で入れた'
  const from = `${sourceName(source)}　${sourceDate(source)}`
  return origin === 'inserted' ? `差し込み：${from}` : `手で直した　直す前の値：${sourceAmount(source)}（${from}）`
}

/** 並べる欄（病名・処方・検査の並び）の1行。 */
export const listItemText = (s: SourceValue): string =>
  s.sourceKind === 'lab_result' || s.sourceKind === 'preinterview' ? `${s.itemName ?? ''} ${sourceAmount(s)}　${sourceDate(s)}`.trim() : [s.text ?? s.itemName ?? '（名前なし）', sourceDate(s)].filter((t) => t !== '').join('　')
