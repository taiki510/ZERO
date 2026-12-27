// 測定の項目の設定（画面MS。docs/specs/preinterview.md 15.8・15.9・17節。#531）の、API の口・入力の確かめ・読み直した今の内容の見分け。画面の部品は持たない。
// 画面は「保存した」「していない」を、送った要求の成り行きでなく、読み直した今の内容だけで言う（findEdit・findAdded）。
import { UnauthorizedError, UnexpectedResponseError } from '../auth/session'
import { call, ForbiddenError, parseStaff, type ApiResult, type StaffRef } from '../patients/api'
import { hasInvisible, invisibleText } from '../questionnaires/itemSettings'
import { measurementUnits, unitLabels, type MeasurementUnit } from './preinterview'

// ---- 標準の項目 ----

export type StandardKind = 'systolic_bp' | 'diastolic_bp' | 'pulse_rate' | 'body_temperature' | 'body_height' | 'body_weight' | 'spo2'
export type Standard = { readonly kind: StandardKind; readonly name: string; readonly unit: MeasurementUnit; readonly decimalPlaces: number; readonly displayOrder: number }
/** 標準の7つ（サーバーの MeasurementCodes.Standard・AddStandardItemsAsync と同じ値と順。5.2）。違えばサーバーが 400 で断る。 */
export const standards: readonly Standard[] = (
  [
    ['systolic_bp', '血圧（上）', 'mm[Hg]', 0],
    ['diastolic_bp', '血圧（下）', 'mm[Hg]', 0],
    ['pulse_rate', '脈拍', '/min', 0],
    ['body_temperature', '体温', 'Cel', 1],
    ['body_height', '身長', 'cm', 1],
    ['body_weight', '体重', 'kg', 1],
    ['spo2', 'SpO2', '%', 0],
  ] as const
).map(([kind, name, unit, decimalPlaces], i) => ({ kind, name, unit, decimalPlaces, displayOrder: (i + 1) * 10 }))
const standardOf = (kind: StandardKind): Standard => standards.find((s) => s.kind === kind)!

// ---- API（7.1） ----

export type ItemSetting = {
  readonly itemId: string
  /** 符号。送り直しの照らしだけに使い、画面に出さない。 */
  readonly code: string
  readonly standardKind: StandardKind | null
  /** 読んだままの名前（前後の空白・見えない文字も。変えるときに、このまま送る。17.2）。 */
  readonly name: string
  readonly unit: MeasurementUnit
  readonly decimalPlaces: number
  readonly rangeLow: string | null
  readonly rangeHigh: string | null
  readonly displayOrder: number
  readonly active: boolean
  readonly revision: number
  /** 最後に変えた職員と日時（17.5）。履歴のない項目は null。 */
  readonly lastChange: { readonly changedAt: string; readonly changedBy: StaffRef } | null
}
export type NewItem = { readonly requestId: string; readonly code: string; readonly name: string; readonly standardKind?: StandardKind; readonly unit: MeasurementUnit; readonly decimalPlaces: number; readonly displayOrder: number }

/** 要求の結果。例外にせず、種類で分ける。unknown は、応答がない・5xx・読めない応答（書き込みでは「できたか分からない」）。 */
export type Outcome<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'refused'; readonly status: number; readonly type: string }
  | { readonly kind: 'forbidden' }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'unknown' }

async function outcome<T>(request: Promise<ApiResult<T>>): Promise<Outcome<T>> {
  try {
    const r = await request
    if (r.ok) return { kind: 'ok', value: r.value }
    return r.problem.status >= 500 ? { kind: 'unknown' } : { kind: 'refused', status: r.problem.status, type: r.problem.type }
  } catch (error) {
    if (error instanceof ForbiddenError) return { kind: 'forbidden' }
    return { kind: error instanceof UnauthorizedError ? 'unauthorized' : 'unknown' }
  }
}

const bad = (what: string) => new UnexpectedResponseError(`測定の項目の応答の形が違います（${what}）`)
const rec = (v: unknown, what: string): Record<string, unknown> => {
  if (typeof v !== 'object' || v === null || Array.isArray(v)) throw bad(what)
  return v as Record<string, unknown>
}
const text = (v: unknown, what: string): string => {
  if (typeof v !== 'string') throw bad(what)
  return v
}
const int = (v: unknown, what: string): number => {
  if (typeof v !== 'number' || !Number.isInteger(v)) throw bad(what)
  return v
}
function oneOf<T extends string>(v: unknown, values: readonly T[], what: string): T {
  const found = values.find((x) => x === v)
  if (found === undefined) throw bad(what)
  return found
}
const kinds = standards.map((s) => s.kind)
function parseItem(value: unknown): ItemSetting {
  const r = rec(value, 'item')
  const change = r.lastChange === null || r.lastChange === undefined ? null : rec(r.lastChange, 'lastChange')
  return {
    itemId: text(r.itemId, 'itemId'),
    code: text(r.code, 'code'),
    standardKind: r.standardKind === null || r.standardKind === undefined ? null : oneOf(r.standardKind, kinds, 'standardKind'),
    name: text(r.name, 'name'),
    unit: oneOf(r.unit, measurementUnits, 'unit'),
    decimalPlaces: int(r.decimalPlaces, 'decimalPlaces'),
    rangeLow: r.rangeLow === null || r.rangeLow === undefined ? null : text(r.rangeLow, 'rangeLow'),
    rangeHigh: r.rangeHigh === null || r.rangeHigh === undefined ? null : text(r.rangeHigh, 'rangeHigh'),
    displayOrder: int(r.displayOrder, 'displayOrder'),
    active: r.active === true,
    revision: int(r.revision, 'revision'),
    lastChange: change === null ? null : { changedAt: text(change.changedAt, 'changedAt'), changedBy: parseStaff(change.changedBy) },
  }
}

const adminPath = '/api/admin/measurement-items'
const nothing = () => undefined
/** 使わない項目も含めた一覧（サーバーが、予診の画面に出る順に並べる）。 */
export const readItemSettings = () =>
  outcome(
    call('GET', '/api/measurement-items?includeInactive=true', (v) => {
      const { items } = rec(v, 'items')
      if (!Array.isArray(items)) throw bad('items')
      return items.map(parseItem) as readonly ItemSetting[]
    }),
  )
export const createItem = (body: NewItem) => outcome(call('POST', adminPath, nothing, body))
export const addStandardItems = () => outcome(call('POST', `${adminPath}/standard`, nothing, {}))
/** 範囲は、読みでは文字、書きでは数（文字で送ると 400）。 */
export const updateItem = (base: ItemSetting, sent: Values) =>
  outcome(
    call('PUT', `${adminPath}/${encodeURIComponent(base.itemId)}`, nothing, {
      name: base.name,
      displayOrder: Number(sent.order),
      active: sent.active === 'on',
      rangeLow: sent.low === '' ? null : Number(sent.low),
      rangeHigh: sent.high === '' ? null : Number(sent.high),
      expectedRevision: base.revision,
    }),
  )

// ---- 名前 ----

export const nameMax = 40
/** 空白と、画面に出ない文字（サーバーの MeasurementItemNames.Visible と同じ範囲）。 */
const unseen = /[\p{White_Space}\p{Cc}\p{Cf}\p{Zl}\p{Zp}\p{Variation_Selector}\u034f\u115f\u1160\u2800\u3164\uffa0]/gu
const visible = (name: string) => name.replace(unseen, '')
/** 同じに見える名前を見つけるための形（17.4）。決めるのはサーバーで、ここは押す前に知らせるため。 */
const lookKey = (name: string) => visible(visible(name).normalize('NFKC')).toUpperCase().normalize('NFKC')
const looksLike = (a: string, b: string) => lookKey(a) === lookKey(b)

/** 標準の項目が、決まった名前か。1文字でも違えば別の名前とみなす。 */
export const hasStandardName = (item: ItemSetting) => item.standardKind === null || item.name === standardOf(item.standardKind).name
/** 表と知らせでの行の名前：標準の項目は種類の名前（違う名前になっていても、何の値かは種類で決まる）。 */
export const rowName = (item: ItemSetting) => (item.standardKind === null ? item.name : standardOf(item.standardKind).name)

/** 足す名前の誤り。同じ名前は、使っている項目と標準の7つだけを断る（使わない項目の作り直しは通す。15.8）。 */
export function nameError(raw: string, items: readonly ItemSetting[]): string | null {
  const name = raw.trim()
  if (hasInvisible(name)) return invisibleText
  if (lookKey(name) === '') return '名前を入れてください。'
  if (name.length > nameMax) return `名前は ${nameMax}文字までで入れてください（今 ${name.length}文字）。`
  const standard = standards.find((s) => looksLike(s.name, name))
  if (standard !== undefined) return `${sameNameText}「${standard.name}」は、上の表の標準の項目を使ってください。`
  return items.some((i) => i.active && looksLike(i.name, name)) ? sameNameText : null
}
export const sameNameText = '同じ名前の項目があります。別の名前を入れてください。'
export const kindInUseText = 'この種類の標準の項目は、すでに使っています。'

/**
 * 「使う」に戻せない理由（なければ null。17.4）。「先に、そちらを『使わない』に」と案内するのは、相手が医療機関の項目のときだけ：
 * 標準の名前は、標準の項目を使っていなくても断られるので、従っても戻せず、標準の欄だけがなくなる。409 の itemId では見分けられない（独自の項目を指すことがある）ので、名前で決める。
 */
export function turnOnError(item: ItemSetting, items: readonly ItemSetting[]): string | null {
  if (item.active) return null
  const others = items.filter((i) => i.active && i.itemId !== item.itemId)
  if (item.standardKind !== null) {
    if (others.some((i) => i.standardKind === item.standardKind)) return kindInUseText
    if (looksLike(item.name, rowName(item))) return null
  }
  const standard = standards.find((s) => looksLike(s.name, item.name))
  if (standard !== undefined) return `標準の項目「${standard.name}」と同じ名前なので、「使う」に戻せません。「${standard.name}」は、標準の項目を使ってください。`
  const same = others.filter((i) => looksLike(i.name, item.name))
  const renamed = same.find((i) => i.standardKind !== null)
  if (renamed !== undefined) return `標準の項目「${rowName(renamed)}」が、予診の画面で「${renamed.name}」という名前になっているので、「使う」に戻せません。先に、標準の項目「${rowName(renamed)}」を「使わない」にして、［足す］で正しい名前の「${rowName(renamed)}」を足してください。`
  return same.length > 0 ? '同じ名前の項目を使っています。先に、そちらを「使わない」にしてください。' : null
}

// ---- 数 ----

const orderMax = 100_000
const digits = (raw: string) => raw.normalize('NFKC').trim()
/** 並び順（0〜100000）。読めなければ null。 */
export function parseOrder(raw: string): number | null {
  const t = digits(raw)
  return /^\d{1,6}$/.test(t) && Number(t) <= orderMax ? Number(t) : null
}
export const orderError = '並び順は 0〜100000 の数字で入れてください（例：20）。'
export const placesText = (decimalPlaces: number) => (decimalPlaces === 0 ? '整数' : `小数${decimalPlaces}桁`)
/** 範囲の値の書き方の誤り（空は誤りにしない）。 */
export function rangeValueError(raw: string, decimalPlaces: number): string | null {
  const m = /^\d{1,6}(?:\.(\d+))?$/.exec(digits(raw))
  if (digits(raw) === '') return null
  if (m === null) return '0以上の数字で入れてください（整数の部分は6桁まで）。'
  if ((m[1]?.length ?? 0) <= decimalPlaces) return null
  return decimalPlaces === 0 ? '整数で入れてください。' : `${placesText(decimalPlaces)}までで入れてください。`
}
/** 範囲の値の表示（「40.0」は「40」）。 */
export const shownValue = (value: string) => (digits(value) !== '' && Number.isFinite(Number(digits(value))) ? String(Number(digits(value))) : value)
export const rangeText = (low: string, high: string, unit: MeasurementUnit) => `${shownValue(low)}〜${shownValue(high)} ${unitLabels[unit]}`

/** 足す項目の並び順の始めの値：使わないものも含めた最大＋10。 */
export const nextOrder = (items: readonly ItemSetting[]) => Math.min(orderMax, items.reduce((n, i) => Math.max(n, i.displayOrder), 0) + 10)
/** 標準の1つを足すときの符号：標準の種類の文字。使われていれば `_2` から番号を付ける（サーバーの AddStandardItemsAsync と同じ）。 */
export function standardCode(kind: StandardKind, items: readonly ItemSetting[]): string {
  let code: string = kind
  for (let n = 2; items.some((i) => i.code === code); n++) code = `${kind}_${n}`
  return code
}

/**
 * まだ足していない標準の種類（表に［足す］を出す）。標準の名前の項目が「使わない」であるなら［変える］から戻す（足すと、同じ種類の値が2つの項目に分かれる。15.9）。
 * 「使わない」項目が標準と違う名前だけのときは出す（違う名前の項目を「使う」に戻すしかない状態にしない。PR #1250 の臨床安全 R4）。
 */
export const missingStandards = (items: readonly ItemSetting[]) => standards.filter((s) => !items.some((i) => i.standardKind === s.kind && (i.active || hasStandardName(i))))

// ---- 直している欄 ----

export type EditField = 'low' | 'high' | 'order' | 'active'
const editFields: readonly EditField[] = ['low', 'high', 'order', 'active']
/** 欄の中身（書き方の違いをそろえた文字。比べるためと、送るため）。読めない値は、どの値とも違う文字にする。 */
export type Values = Readonly<Record<EditField, string>>
export type Edit = {
  /** 直し始めたとき（409 の後は読み直したとき）の内容。送る revision と名前のもと。一覧を読み直しても、欄と一緒にしか替えない（HZ-132）。 */
  readonly base: ItemSetting
  readonly low: string
  readonly high: string
  readonly order: string
  readonly active: boolean
  /** 「今保存されている内容」を添える欄（先に変えられていて、読み直しをまたいだ欄）。 */
  readonly compare: readonly EditField[]
}
const inputsOf = (i: ItemSetting) => ({ low: shownValue(i.rangeLow ?? ''), high: shownValue(i.rangeHigh ?? ''), order: String(i.displayOrder), active: i.active })
export const startEdit = (item: ItemSetting): Edit => ({ base: item, ...inputsOf(item), compare: [] })
const rangeValue = (raw: string, places: number) => (digits(raw) === '' ? '' : rangeValueError(raw, places) === null ? String(Number(digits(raw))) : `? ${raw}`)
export function valuesOf(e: Pick<Edit, 'low' | 'high' | 'order' | 'active' | 'base'>): Values {
  const places = e.base.decimalPlaces
  return { low: rangeValue(e.low, places), high: rangeValue(e.high, places), order: String(parseOrder(e.order) ?? `? ${e.order}`), active: e.active ? 'on' : 'off' }
}
const savedValues = (i: ItemSetting) => valuesOf({ base: i, ...inputsOf(i) })
const differs = (a: Values, b: Values) => editFields.filter((f) => a[f] !== b[f])
/** 触った欄（今の内容と違うもの）。「30」と「30.0」のような書き方だけの違いは数えない。 */
export const touchedFields = (e: Edit) => differs(valuesOf(e), savedValues(e.base))

export type EditErrors = { readonly low: string | null; readonly high: string | null; readonly order: string | null }
/** 触った欄の誤り。触っていない欄は確かめない（前からの値で、ほかの欄の変更を止めない）。 */
export function editErrors(e: Edit): EditErrors {
  const touched = touchedFields(e)
  const order = touched.includes('order') && parseOrder(e.order) === null ? orderError : null
  if (!touched.includes('low') && !touched.includes('high')) return { low: null, high: null, order }
  const [low, high] = [rangeValueError(e.low, e.base.decimalPlaces), rangeValueError(e.high, e.base.decimalPlaces)]
  if (low !== null || high !== null) return { low, high, order }
  const v = valuesOf(e)
  const both = '範囲は下限と上限の両方を入れてください。使わないときは、両方を空にしてください。'
  if ((v.low === '') !== (v.high === '')) return { low: v.low === '' ? both : null, high: v.high === '' ? both : null, order }
  return { low: v.low !== '' && Number(v.low) > Number(v.high) ? `範囲の下限は、上限（${v.high}）以下で入れてください。` : null, high: null, order }
}

/** 保存すると何が起きるか（保存の前に、欄の下に出す。15.8）。 */
export type Effect = { readonly head: string; readonly notes: readonly string[] }
export function effectsOf(e: Edit): Effect[] {
  const { base } = e
  const touched = touchedFields(e)
  const errors = editErrors(e)
  const effects: Effect[] = []
  if (touched.includes('active') && !e.active)
    effects.push({
      head: `これから記録する予診に、「${base.name}」の欄が出なくなります。`,
      notes: [
        ...(base.standardKind === 'body_height' || base.standardKind === 'body_weight' ? [`管理栄養士も「${base.name}」を記録できなくなります。`] : []),
        'この項目を使っている文書の様式は、欄の結び直しが要ります（結び直すまで、前の値だけが候補に出ます）。',
        '記録した値は消えません。「使う」に戻せます。',
      ],
    })
  if ((touched.includes('low') || touched.includes('high')) && errors.low === null && errors.high === null) {
    const before = base.rangeLow !== null && base.rangeHigh !== null ? rangeText(base.rangeLow, base.rangeHigh, base.unit) : null
    const v = valuesOf(e)
    if (v.low === '') effects.push({ head: `入力の確かめの範囲（${before ?? ''}）を使わないようにします。`, notes: ['桁の打ち間違いがあっても、値の確かめを求めなくなります。', '保存した後に記録・訂正する予診から変わります。記録した予診は変わりません。'] })
    else {
      const after = rangeText(v.low, v.high, base.unit)
      effects.push({ head: before === null ? `入力の確かめの範囲「${after}」を使うようにします。` : `入力の確かめの範囲を「${before}」から「${after}」に変えます。`, notes: ['保存した後に記録・訂正する予診から使います。記録した予診は変わりません。'] })
    }
  }
  return effects
}

/** 読み直した今の内容に、触った欄だけを載せ替える（送った後に直した欄も、触った欄）。同じになった欄は、触っていない扱いに戻す。 */
function rebaseEdit(e: Edit, sent: Values, now: ItemSetting): Edit {
  const kept = new Set([...touchedFields(e), ...differs(valuesOf(e), sent)])
  const saved = inputsOf(now)
  const next: Edit = {
    base: now,
    low: kept.has('low') ? e.low : saved.low,
    high: kept.has('high') ? e.high : saved.high,
    order: kept.has('order') ? e.order : saved.order,
    active: kept.has('active') ? e.active : saved.active,
    compare: [],
  }
  return { ...next, compare: touchedFields(next) }
}

/**
 * 保存が断られた・結果が分からないときに、読み直した今の内容から分かること。
 * unknown は、送った要求が届いたか分からないこと（届いて済んでいれば saved。送った後に入力を直していれば sentOnly：保存されたのは前の内容だけ）。
 * e は、読み直しを待った後の、今の入力。
 */
export type EditFinding = { readonly kind: 'saved' } | { readonly kind: 'unchanged' } | { readonly kind: 'already' } | { readonly kind: 'changed' | 'sentOnly'; readonly edit: Edit }
export function findEdit(e: Edit, sent: Values, now: ItemSetting, unknown: boolean): EditFinding {
  const arrived = unknown && now.revision !== e.base.revision && differs(savedValues(now), sent).length === 0
  if (arrived && differs(valuesOf(e), sent).length === 0) return { kind: 'saved' }
  if (now.revision === e.base.revision) return { kind: 'unchanged' }
  const edit = rebaseEdit(e, sent, now)
  return edit.compare.length === 0 ? { kind: 'already' } : { kind: arrived ? 'sentOnly' : 'changed', edit }
}

/** 足す送信が届いていたか：同じ符号の項目の、名前・単位・桁が送ったものと同じか（15.9）。 */
export function findAdded(body: NewItem, items: readonly ItemSetting[]): { readonly kind: 'none' } | { readonly kind: 'same' | 'other'; readonly item: ItemSetting } {
  const item = items.find((i) => i.code === body.code)
  if (item === undefined) return { kind: 'none' }
  return { kind: item.name === body.name && item.unit === body.unit && item.decimalPlaces === body.decimalPlaces ? 'same' : 'other', item }
}
/** 前にも同じ名前か、同じ標準の種類（違う名前になっていたもの）の項目があったか（足し直し。範囲も、文書の様式の結び付きも引き継がれない。HZ-132・HZ-190）。 */
export const replaces = (made: ItemSetting, items: readonly ItemSetting[]) =>
  items.some((i) => i.itemId !== made.itemId && !i.active && (looksLike(i.name, made.name) || (made.standardKind !== null && i.standardKind === made.standardKind)))
