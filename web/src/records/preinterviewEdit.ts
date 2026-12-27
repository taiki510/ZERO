// 予診の訂正・取消の窓（docs/specs/preinterview.md 15.3・15.4・15.6。#531）で使う、欄の中身の判定と文。画面の部品は持たない。
// 欄の入力は「職員が触って、窓に出している版と違う値にした欄」だけを持つ。触っていない欄は、いつも窓に出している版の値になる
// （409 の後に今の版へ替えたとき、触った欄だけが残り、ほかは今の値になる）。
import { clinicToday } from '../patients/insurance/text'
import type { PatientDetail } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import type { EncounterStatus } from '../reception/api'
import { formatDateOf, formatDateTime, formatTime, fromClinicInputValue, toClinicInputValue, type NoticeKind } from '../ui'
import { unitLabels, type MeasurementInput, type MeasurementItem, type MeasurementUnit, type PreinterviewRow } from './preinterview'

/** 理由の上限（preinterview.md 5.3・5.5）。 */
export const preinterviewReasonMaxLength = 200

/** 窓を開いたときの予診（札・行）が持つ値。窓は、これだけを使い、帯2・別のタブ・並びから取り直さない（15.7 の1〜3）。 */
export type EditTarget = { readonly patient: PatientDetail; readonly patientId: PatientId; readonly encounterId: string; readonly row: PreinterviewRow }

/** 開いている場所（P：予診の画面、H：過去の記録）。 */
export type EditPlace = 'P' | 'H'

/** 予診の受付の日（YYYY/MM/DD。測った日時の日付は、受付の日とサーバーが確かめている。6.2 の5）。 */
export const serviceDateOf = (row: PreinterviewRow): string => formatDateOf(row.measuredAt)

/** 受付の日が本日か（日本時間の日付で比べる。呼ぶたびに見る。15.4）。 */
export const isTodays = (row: PreinterviewRow): boolean => serviceDateOf(row).replaceAll('/', '-') === clinicToday()

// ---- 訂正の表の行 ----

export type Range = { readonly low: string; readonly high: string }

export type DiffRow =
  | { readonly kind: 'time'; readonly id: string; readonly label: string; readonly before: string }
  | { readonly kind: 'interview'; readonly id: string; readonly label: string; readonly before: string }
  | {
      readonly kind: 'value'
      readonly id: string
      readonly label: string
      readonly before: string
      readonly unit: MeasurementUnit
      readonly decimalPlaces: number
      readonly range: Range | null
      readonly active: boolean
    }

export const timeId = 'time'
export const interviewId = 'interview'

/** 身長・体重の標準の項目か（管理栄養士が扱える範囲。名前が「体重」の医療機関の項目は含めない。8節）。 */
export const isHeightOrWeight = (kind: string | null) => kind === 'body_height' || kind === 'body_weight'

/**
 * 訂正の表の行（15.3 の4）：測った時刻、測定の項目（設定の並び順）、聞き取り。使わない項目は、今の版に値があるときだけ出す。
 * limited（身長・体重だけの職員）は、測った時刻・身長・体重だけ。ranges は、422 で返った範囲（読んだ範囲より新しい）。
 */
export function diffRows(row: PreinterviewRow, items: readonly MeasurementItem[], limited: boolean, ranges: Readonly<Record<string, Range>>): DiffRow[] {
  const now = new Map(row.measurements.map((m) => [m.itemId, m]))
  const known = new Set(items.map((i) => i.itemId))
  const values = items
    .filter((i) => (i.active || now.has(i.itemId)) && (!limited || isHeightOrWeight(i.standardKind)))
    .map((i): DiffRow => ({
      kind: 'value',
      id: i.itemId,
      label: i.name,
      before: now.get(i.itemId)?.value ?? '',
      unit: i.unit,
      decimalPlaces: i.decimalPlaces,
      range: ranges[i.itemId] ?? (i.rangeLow !== null && i.rangeHigh !== null ? { low: i.rangeLow, high: i.rangeHigh } : null),
      active: i.active,
    }))
  // 項目の一覧にない値があれば、黙って落とさずに行を出す（送らないと、訂正のたびにその値が消える）
  const missing = row.measurements
    .filter((m) => !known.has(m.itemId))
    .map((m): DiffRow => ({ kind: 'value', id: m.itemId, label: m.itemName, before: m.value, unit: m.unit, decimalPlaces: (m.value.split('.')[1] ?? '').length, range: ranges[m.itemId] ?? null, active: false }))
  return [
    { kind: 'time', id: timeId, label: '測った時刻', before: formatTime(row.measuredAt) },
    ...values,
    ...missing,
    ...(limited ? [] : [{ kind: 'interview' as const, id: interviewId, label: '聞き取り', before: row.interview ?? '' }]),
  ]
}

export type Inputs = Readonly<Record<string, string>>

/** 欄の今の文字（触っていなければ、窓に出している版の値）。 */
export const inputOf = (r: DiffRow, inputs: Inputs): string => inputs[r.id] ?? r.before

const lines = (text: string) => text.replace(/\r\n?/g, '\n')
const isNumber = (text: string) => /^\d+(\.\d+)?$/.test(text)

/** 窓に出している版と同じ中身か（「584」と「584.0」は同じ値。書き方だけの違いを訂正にしない）。 */
function sameAs(r: DiffRow, text: string): boolean {
  if (r.kind === 'interview') return lines(text) === lines(r.before) || (text.trim() === '' && r.before.trim() === '')
  const t = text.trim()
  if (r.kind === 'time') return normalTime(t) === r.before
  return t === r.before || (isNumber(t) && isNumber(r.before) && Number(t) === Number(r.before))
}

export const isChanged = (r: DiffRow, inputs: Inputs): boolean => !sameAs(r, inputOf(r, inputs))

/** 触った欄だけを残す（元の値に戻した欄は、触っていない欄にする）。 */
export function touchedOnly(rows: readonly DiffRow[], inputs: Inputs): Inputs {
  return Object.fromEntries(rows.filter((r) => isChanged(r, inputs)).map((r) => [r.id, inputOf(r, inputs)]))
}

/**
 * 触っていた欄のうち、読み直した表にないもの：管理者が「使わない」にした項目（今の版に値がないので、行がなくなる）。
 * 記録できない入力なので、黙って消さず、名前と入れた値を知らせる（PR #1259 の臨床安全 R2。HZ-133）。なければ空文字。
 */
export function lostInputText(rows: readonly DiffRow[], kept: Inputs, after: readonly DiffRow[]): string {
  const lost = rows.filter((r) => kept[r.id] !== undefined && !after.some((a) => a.id === r.id))
  if (lost.length === 0) return ''
  const values = lost.map((r) => `「${r.label}」（入れた値：${inputOf(r, kept).trim()}${r.kind === 'value' ? ` ${unitLabels[r.unit]}` : ''}）`)
  return `${values.join('、')}は、使わない項目に変わったので記録できません。`
}

/** 「8:05」「08:05」を「08:05」にする。時刻でなければ null。 */
function normalTime(text: string): string | null {
  const m = /^(\d{1,2}):(\d{2})$/.exec(text)
  if (m === null || Number(m[1]) > 23 || Number(m[2]) > 59) return null
  return `${m[1]!.padStart(2, '0')}:${m[2]}`
}

/** 欄の書き方の誤り（なければ null）。 */
export function inputError(r: DiffRow, text: string): string | null {
  if (r.kind === 'interview') return null
  if (r.kind === 'time') return normalTime(text.trim()) === null ? '測った時刻が正しくありません（24時間制。例：09:05）。' : null
  const t = text.trim()
  if (t === '') return null
  const m = /^\d{1,6}(?:\.(\d+))?$/.exec(t)
  return m !== null && (m[1]?.length ?? 0) <= r.decimalPlaces ? null : valueErrorText(r.label, r.decimalPlaces)
}

export const valueErrorText = (label: string, decimalPlaces: number): string =>
  `${label}の値が正しくありません（0以上の${decimalPlaces === 0 ? '整数' : `数字。小数は${decimalPlaces}桁まで`}）。`

/** 範囲の外の値の、入力の確かめの文（なければ null）。「異常」「高値」と書かない（10節）。 */
export function rangeText(r: DiffRow, text: string): string | null {
  if (r.kind !== 'value' || r.range === null || text.trim() === '' || inputError(r, text) !== null) return null
  const v = Number(text.trim())
  const unit = unitLabels[r.unit]
  return v < Number(r.range.low) || v > Number(r.range.high) ? `${text.trim()} ${unit}は、範囲（${r.range.low}〜${r.range.high} ${unit}）の外です。` : null
}

/** 「この値を確かめた」の相手（値と範囲）。どちらかが変われば、確かめは外れる。 */
export type Confirmed = Readonly<Record<string, string>>
export const confirmKey = (r: DiffRow, text: string): string => `${text.trim()}|${r.kind === 'value' && r.range !== null ? `${r.range.low}|${r.range.high}` : ''}`
export const isConfirmed = (r: DiffRow, inputs: Inputs, confirmed: Confirmed): boolean => confirmed[r.id] === confirmKey(r, inputOf(r, inputs))

// ---- 押せない理由と、変更の一覧 ----

/** 字の幅の見積もり（全角を1とする）。 */
const widthOf = (text: string) => [...text].reduce((n, c) => n + (c.charCodeAt(0) < 0x7f ? 0.6 : 1), 0)

/** 名前を「、」でつなぐ。幅に入らない分は「ほか N件」（1つめは必ず出す）。 */
function joinNames(names: readonly string[], width: number): string {
  let shown = names.length
  const text = () => names.slice(0, shown).join('、') + (shown < names.length ? `、ほか ${names.length - shown}件` : '')
  while (shown > 1 && widthOf(text()) > width) shown--
  return text()
}

/** 窓の1行に入る字の数の見積もり（幅 720px の窓。16px の文字）。 */
const lineWidth = 40

/** 押す前に見せる「変更 2件：脈拍（値をなくす）、体重」（表の順。15.3）。rowsShown は使ってよい行の数。 */
export function changesText(rows: readonly DiffRow[], inputs: Inputs, rowsShown: 1 | 2): string {
  const names = rows.filter((r) => isChanged(r, inputs)).map((r) => (isCleared(r, inputs) ? `${r.label}（値をなくす）` : r.label))
  const head = `変更 ${names.length}件：`
  return head + joinNames(names, lineWidth * rowsShown - widthOf(head) - (rowsShown === 2 ? 4 : 0))
}

/** 今の版にある値を空にした。 */
export const isCleared = (r: DiffRow, inputs: Inputs): boolean => r.kind !== 'time' && r.before.trim() !== '' && inputOf(r, inputs).trim() === ''

/** ［訂正を記録する］を押せない理由（押せるなら null。15.3・15.13 の V-PI-10）。 */
export function cannotCorrect(rows: readonly DiffRow[], inputs: Inputs, confirmed: Confirmed, reason: string): string | null {
  const wrong = rows.find((r) => inputError(r, inputOf(r, inputs)) !== null)
  if (wrong !== undefined) return wrong.kind === 'time' ? '測った時刻が正しくありません。' : `${wrong.label}の値が正しくありません。`
  if (rows.every((r) => r.kind === 'time' || inputOf(r, inputs).trim() === '')) return '内容がすべてなくなります。予診をなくすときは、［やめる］で閉じて［取消にする］を使ってください。'
  if (!rows.some((r) => isChanged(r, inputs))) return '訂正するところがありません。'
  const unconfirmed = rows.filter((r) => rangeText(r, inputOf(r, inputs)) !== null && !isConfirmed(r, inputs, confirmed))
  if (unconfirmed.length > 0) return `${joinNames(unconfirmed.map((r) => r.label), lineWidth - 14)}の値を確かめていません。`
  if (reason.trim() === '') return '訂正の理由を入れると［訂正を記録する］を押せます。'
  return null
}

// ---- 送る本文 ----

/** 測った日時：時刻を触っていなければ元のまま（秒を消さない）。触れば、受付の日のその時刻（日本時間）。 */
export function measuredAtOf(row: PreinterviewRow, rows: readonly DiffRow[], inputs: Inputs): string {
  const r = rows.find((x) => x.kind === 'time')
  if (r === undefined || !isChanged(r, inputs)) return row.measuredAt
  const date = (toClinicInputValue(row.measuredAt) ?? '').slice(0, 10)
  return fromClinicInputValue(`${date}T${normalTime(inputOf(r, inputs).trim()) ?? ''}`) ?? row.measuredAt
}

/** 訂正後の測定値の全部。confirmOutOfRange は、範囲の外で「この値を確かめた」項目にだけ付ける（15.3。HZ-132）。 */
export function measurementsOf(rows: readonly DiffRow[], inputs: Inputs, confirmed: Confirmed): MeasurementInput[] {
  return rows.flatMap((r) => {
    const text = inputOf(r, inputs).trim()
    if (r.kind !== 'value' || text === '') return []
    return [{ itemId: r.id, unit: r.unit, value: Number(text), confirmOutOfRange: rangeText(r, text) !== null && isConfirmed(r, inputs, confirmed) }]
  })
}

export function interviewOf(rows: readonly DiffRow[], inputs: Inputs): string | null {
  const r = rows.find((x) => x.kind === 'interview')
  if (r === undefined) return null
  const text = inputOf(r, inputs)
  return text.trim() === '' ? null : text
}

// ---- 窓を閉じた後の知らせ（15.6） ----

/** 窓の終わり方。close は、何も送っていない・知らせの要らない閉じ方（並びも読み直さない）。 */
export type Outcome =
  | { readonly kind: 'close' }
  /** 新しい版があると窓で分かった後に、何も記録せずに閉じた（並びに古い値を残さないよう読み直す。完了の知らせは出さない）。 */
  | { readonly kind: 'outdated' }
  | { readonly kind: 'corrected'; readonly versionNumber: number; readonly at: string }
  | { readonly kind: 'voided'; readonly at: string }
  /** 記録できたか分からないまま閉じた。 */
  | { readonly kind: 'unresolved'; readonly what: 'correct' | 'void' }
  | { readonly kind: 'already-voided' }
  /** 今の版と同じで、記録するものがない。lost は、使わない項目になって記録できなかった入力がある。 */
  | { readonly kind: 'same'; readonly text: string; readonly lost?: boolean }

export type NoticePart = { readonly text: string; readonly strong?: boolean }
export type EditNoticeText = { readonly kind: NoticeKind; readonly parts: readonly NoticePart[] }

/** 読み直した今の状態。row は読み直した予診（見つからない・読めないは null）。encounterStatus は受付の状態（読めないは null）。 */
export type AfterEdit = { readonly row: PreinterviewRow | null; readonly encounterStatus: EncounterStatus | null; readonly place: EditPlace; readonly limited: boolean }

const seeVoided = '取消した予診は、［取消を表示］に印を付けると見られます。'
const tellDoctor = (todays: boolean) => `医師には自動で知らせません。${todays ? '診察が始まっているとき' : 'この予診を引用した記録があるとき'}は、医師に伝えてください。`

/** 取消の後の、受付の「予診待ち」の案内。受付の状態を読めないときは、言い切らずに確かめてもらう。 */
function waitingText({ encounterStatus, place }: AfterEdit): string {
  const record = `この患者の予診がまだなら、${place === 'P' ? '下の欄で' : '受付一覧から予診を開いて'}記録してください。`
  if (encounterStatus === 'accepted') return record
  if (encounterStatus === null) return `この受付が「予診待ち」に残っているかは、受付一覧で確かめてください。${record}`
  return `この受付は「予診待ち」に戻りません。${record}`
}

function voidedParts(target: EditTarget, at: string, after: AfterEdit): NoticePart[] {
  const todays = isTodays(target.row) // 知らせを出すときの日付で分ける（窓を開いた後に日付が変わることがある。15.4）
  const head = { text: `予診を取消しました（${formatTime(at)}）。` }
  const tail = { text: tellDoctor(todays) + (after.place === 'H' ? seeVoided : '') } // 画面P には［取消を表示］がない
  if (!todays) return [head, { text: '別の患者の予診だったときも、値を正しい患者の本日の受付に入れないでください。残す必要があれば、医師に伝えてください。', strong: true }, tail]
  if (after.limited)
    return [head, { text: '別の患者の予診だったときは、正しい患者の身長・体重の記録を、看護師か医師に頼んでください。' }, { text: after.place === 'P' ? 'この患者の身長・体重がまだなら、下の欄で記録してください。' : 'この患者の身長・体重がまだなら、その記録も頼んでください。', strong: true }, tail]
  return [head, { text: '別の患者の予診だったときは、正しい患者の本日の受付を開いて、新しく記録してください。' }, { text: waitingText(after), strong: true }, tail]
}

/** 窓を閉じて並びを読み直した後の知らせ。 */
export function noticeOf(target: EditTarget, outcome: Exclude<Outcome, { kind: 'close' | 'outdated' }>, after: AfterEdit): EditNoticeText {
  const { row } = after
  switch (outcome.kind) {
    case 'corrected': {
      const n = outcome.versionNumber
      if (row !== null && row.voiding !== null) return { kind: 'warning', parts: [{ text: `訂正は第${n}版として記録されていますが、この予診は取消されています。` }] }
      if (row !== null && row.versionNumber > n) return { kind: 'warning', parts: [{ text: `訂正は第${n}版として記録されています。今は第${row.versionNumber}版です。` }] }
      const at = row !== null && row.versionNumber === n ? row.recordedAt : outcome.at
      return { kind: 'done', parts: [{ text: `予診を訂正しました（${formatTime(at)}）。前の版は［古い版を見る］で読めます。${tellDoctor(isTodays(target.row))}` }] }
    }
    case 'voided':
      return { kind: 'done', parts: voidedParts(target, outcome.at, after) }
    case 'unresolved': {
      const which = `対象は、測った日時が ${formatDateTime(target.row.measuredAt)} の予診です。`
      if (outcome.what === 'correct') return { kind: 'warning', parts: [{ text: `前の訂正が記録されたかは、下の予診の版と内容で確かめてください。${which.replace('測った日時が', '訂正の前に測った日時が')}` }] }
      return { kind: 'warning', parts: [{ text: `${after.place === 'H' ? '［取消を表示］に印を付けて、' : ''}前の取消が記録されたかは、この予診に「取消」の印が付いているかで確かめてください。${which}` }] }
    }
    case 'already-voided':
      return { kind: 'info', parts: [{ text: `この予診は、すでに取消されています。${after.place === 'H' ? seeVoided : ''}` }] }
    case 'same':
      return { kind: outcome.lost === true ? 'warning' : 'info', parts: [{ text: outcome.text }] }
  }
}
