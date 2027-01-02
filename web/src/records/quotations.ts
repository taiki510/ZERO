// O欄への引用（#535。docs/specs/record-quotations.md 7節・14節）の型、応答の読み、候補の読み、並べ方と文。
// - 値はサーバーが出所から写したもの（引用の行）と、候補の応答だけを使う。画面は値を作り直さない・比べない。
// - 送る出所の ID は、開いている患者と照らした候補の応答の値だけ（QS-1・QS-3）。
// - 予診の単位は UCUM の符号を表示名に変える（preinterview.ts の1か所）。検査結果の値と単位は届いた文字のまま（HZ-529）。
import { UnexpectedResponseError } from '../auth/session'
import { call, staffName, type ApiResult, type StaffRef } from '../patients/api'
import type { PatientId } from '../patients/patientId'
import { formatDate, formatDateOf } from '../ui'
import { measurementUnits, unitLabels, type MeasurementUnit } from './preinterview'

export type SourceKind = 'preinterview_measurement' | 'lab_result'
export type SourceState = 'current' | 'superseded' | 'withdrawn' | 'unknown'
/** 送る出所（値は送らない。値はサーバーが出所から写す）。 */
export type SourceRef = { readonly sourceKind: SourceKind; readonly sourceId: string }

/** 1つの記録に引用できる件数（外したものを含む。サーバーの上限と同じ）。 */
export const maxQuotations = 100

/** 値の表示に使う項目（引用の行と候補で共通）。 */
export type QuotedValue = SourceRef & {
  readonly itemName: string
  readonly value: string
  readonly unit: string
  /** 測定の項目の標準の種類（血圧の上と下を組にするためだけに使う。検査結果は null）。 */
  readonly standardKind: string | null
}

export type Quotation = QuotedValue & {
  readonly quotationId: string
  /** 引用した順の番号（1始まり。外しても詰めない）。上限に達したかを見るために使う。 */
  readonly position: number
  readonly measuredAt: string | null
  readonly collectedOn: string | null
  readonly recordedBy: StaffRef | null
  readonly sourceName: string | null
  readonly reportId: string | null
  readonly preinterviewId: string | null
  readonly preinterviewVersionId: string | null
  /** 出所の予診の受付（元の予診を開くときに使う）。 */
  readonly preinterviewEncounterId: string | null
  /** 引用した記録と同じ受付の予診か（出所を読めないときは null）。 */
  readonly sameEncounter: boolean | null
  readonly sourceState: SourceState
  readonly blockedCorrection: boolean
  readonly currentSourceId: string | null
  /** 同じ検体かもしれない別の報告で、この患者との結び付けの取消があった（医師の、1つの版の読みだけにある項目。ほかの読みでは null）。 */
  readonly sameSpecimenUnlinkExists: boolean | null
}

export type PreinterviewCandidate = QuotedValue & {
  readonly preinterviewId: string
  readonly versionNumber: number
  readonly sameEncounter: boolean
  readonly measuredAt: string
  readonly recordedBy: StaffRef
}

export type LabCandidate = QuotedValue & { readonly reportId: string; readonly versionNumber: number; readonly collectedOn: string }

export type Candidates = {
  readonly patientId: string
  /** null は、その種類の値を引用する権限がない。 */
  readonly preinterviews: readonly PreinterviewCandidate[] | null
  readonly labs: readonly LabCandidate[] | null
  readonly preinterviewTruncated: boolean
  readonly labTruncated: boolean
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('引用の形が違います')
  return value
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function optional(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('引用の一覧の形が違います')
  return value
}

function staffRef(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: optional(r.displayName) }
}

function quotedValue(r: Record<string, unknown>): QuotedValue {
  if (r.sourceKind !== 'preinterview_measurement' && r.sourceKind !== 'lab_result') throw new UnexpectedResponseError('引用の出所の種類の形が違います')
  // 予診の単位は、表示名のある符号だけを受ける（生の符号を画面に出さない）。
  if (r.sourceKind === 'preinterview_measurement' && !(measurementUnits as string[]).includes(str(r.unit, '単位'))) throw new UnexpectedResponseError('単位の形が違います')
  return {
    sourceKind: r.sourceKind,
    sourceId: str(r.sourceId, '出所のID'),
    itemName: str(r.itemName, '項目の名前'),
    value: str(r.sourceKind === 'lab_result' && r.value === undefined ? r.valueText : r.value, '値'),
    unit: str(r.unit, '単位'),
    standardKind: optional(r.standardKind),
  }
}

/** 記録の応答の引用の並び。項目がない応答（引用のない種類の記録）は空。 */
export function parseQuotations(value: unknown): Quotation[] {
  if (value === undefined || value === null) return []
  return list(value).map((x) => {
    const r = rec(x)
    const state = r.sourceState
    return {
      ...quotedValue(r),
      quotationId: str(r.quotationId, '引用のID'),
      position: typeof r.position === 'number' ? r.position : 0,
      measuredAt: optional(r.measuredAt),
      collectedOn: optional(r.collectedOn),
      recordedBy: isRecord(r.recordedBy) ? staffRef(r.recordedBy) : null,
      sourceName: optional(r.sourceName),
      reportId: optional(r.reportId),
      preinterviewId: optional(r.preinterviewId),
      preinterviewVersionId: optional(r.preinterviewVersionId),
      preinterviewEncounterId: optional(r.preinterviewEncounterId),
      sameEncounter: typeof r.sameEncounter === 'boolean' ? r.sameEncounter : null,
      // 知らない状態は「確かめられない」にする（今の値と言わない）。
      sourceState: state === 'current' || state === 'superseded' || state === 'withdrawn' ? state : 'unknown',
      blockedCorrection: r.blockedCorrection === true,
      currentSourceId: optional(r.currentSourceId),
      sameSpecimenUnlinkExists: typeof r.sameSpecimenUnlinkExists === 'boolean' ? r.sameSpecimenUnlinkExists : null,
    }
  })
}

/** 引用の候補（7.1）。応答の patientId は、呼ぶ側が開いている患者と照らす（QS-1）。 */
export function fetchCandidates(
  recordId: string,
  patientId: PatientId,
  encounterId: string,
  accessReason: string | null,
  period?: { readonly from: string; readonly before: string },
): Promise<ApiResult<Candidates>> {
  const params = new URLSearchParams({ patientId, encounterId })
  if (accessReason !== null) params.set('accessReason', accessReason)
  if (period !== undefined) {
    params.set('from', period.from)
    params.set('before', period.before)
  }
  return call('GET', `/api/records/${encodeURIComponent(recordId)}/quotation-candidates?${params.toString()}`, (v) => {
    const r = rec(v)
    return {
      patientId: str(r.patientId, '患者ID'),
      preinterviews:
        r.preinterviewMeasurements === null
          ? null
          : list(r.preinterviewMeasurements).map((x) => {
              const p = rec(x)
              return {
                ...quotedValue({ ...p, sourceKind: 'preinterview_measurement' }),
                preinterviewId: str(p.preinterviewId, '予診ID'),
                versionNumber: typeof p.versionNumber === 'number' ? p.versionNumber : 1,
                sameEncounter: p.sameEncounter === true,
                measuredAt: str(p.measuredAt, '測った日時'),
                recordedBy: staffRef(p.recordedBy),
              }
            }),
      labs:
        r.labValues === null
          ? null
          : list(r.labValues).map((x) => {
              const l = rec(x)
              return {
                ...quotedValue({ ...l, sourceKind: 'lab_result' }),
                reportId: str(l.reportId, '報告ID'),
                versionNumber: typeof l.versionNumber === 'number' ? l.versionNumber : 1,
                collectedOn: str(l.collectedOn, '採取日'),
              }
            }),
      preinterviewTruncated: r.preinterviewTruncated === true,
      labTruncated: r.labTruncated === true,
    }
  })
}

/** 「YYYY-MM-DD」の次の日（候補の before は、その日を含まない）。 */
export function nextDay(date: string): string {
  return new Date(Date.parse(`${date}T00:00:00Z`) + 86_400_000).toISOString().slice(0, 10)
}

// ---- 並べ方と文 ----

function unitText(v: QuotedValue): string {
  return v.sourceKind === 'preinterview_measurement' ? unitLabels[v.unit as MeasurementUnit] : v.unit
}

/** 項目の名前・値・単位。血圧の上と下の組は「血圧」「138/82」「mmHg」にする。 */
export function valueParts(values: readonly QuotedValue[]): { name: string; value: string; unit: string } {
  const high = values.find((v) => v.standardKind === 'systolic_bp')
  const low = values.find((v) => v.standardKind === 'diastolic_bp')
  if (values.length === 2 && high !== undefined && low !== undefined) return { name: '血圧', value: `${high.value}/${low.value}`, unit: unitText(high) }
  return { name: values[0].itemName, value: values[0].value, unit: unitText(values[0]) }
}

export function valueText(values: readonly QuotedValue[]): string {
  const p = valueParts(values)
  return `${p.name} ${p.value}${p.unit === '' ? '' : ` ${p.unit}`}`
}

/** 血圧の上と下を、same が真のときだけ1つにまとめる。順は元の並びの順（まとめたものは先の方の位置）。 */
export function pairBloodPressure<T extends QuotedValue>(values: readonly T[], same: (a: T, b: T) => boolean): readonly (readonly T[])[] {
  const groups: T[][] = []
  for (const v of values) {
    const other = v.standardKind === 'systolic_bp' ? 'diastolic_bp' : v.standardKind === 'diastolic_bp' ? 'systolic_bp' : null
    const mate = other === null ? undefined : groups.find((g) => g.length === 1 && g[0].standardKind === other && same(g[0], v))
    if (mate === undefined) groups.push([v])
    else if (v.standardKind === 'systolic_bp') mate.unshift(v)
    else mate.push(v)
  }
  return groups
}

/** 引用の並びの1行（血圧は2つの引用で1行）。 */
export type QuotationGroup = readonly Quotation[]

/** 1行にまとめる条件（14.2）：同じ予診の版の上と下で、出所の状態と「取り込めていない訂正」も同じ。 */
export function groupQuotations(quotations: readonly Quotation[]): readonly QuotationGroup[] {
  return pairBloodPressure(
    quotations,
    (a, b) =>
      a.preinterviewVersionId !== null &&
      a.preinterviewVersionId === b.preinterviewVersionId &&
      a.sourceState === b.sourceState &&
      a.blockedCorrection === b.blockedCorrection,
  )
}

export function countStates(groups: readonly QuotationGroup[]): { readonly changed: number; readonly unknown: number } {
  return {
    changed: groups.filter((g) => g[0].sourceState === 'superseded' || g[0].sourceState === 'withdrawn').length,
    unknown: groups.filter((g) => g[0].sourceState === 'unknown').length,
  }
}

/** 引用を出す場所。draft：下書きの O の欄、confirm：確定の窓、own：同じ受付の画面の確定した記録・版、other：ほかの画面（過去の記録）。 */
export type QuotationPlace = 'draft' | 'confirm' | 'own' | 'other'

/** 出所の種類の札（14.2）。strong は太い枠（この受付の値でないことを形でも示す）。 */
export function sourceTag(q: Quotation, place: QuotationPlace): { text: string; strong: boolean } {
  if (q.sourceKind === 'lab_result') return { text: `検査結果 採取 ${q.collectedOn === null ? '不明' : formatDate(q.collectedOn)}`, strong: true }
  const date = q.measuredAt === null ? '' : ` ${formatDateOf(q.measuredAt)}`
  if (q.sameEncounter === null) return { text: `予診${date}`, strong: true }
  if (!q.sameEncounter) return { text: `前の受付の予診${date}`, strong: true }
  // 日付のない「この受付」は、引用した受付と同じ受付の下書き・確定の窓だけ（ほかの画面では別の受付を指してしまう）。
  if (place === 'draft' || place === 'confirm') return { text: 'この受付の予診', strong: false }
  return { text: `この記録の受付の予診${date}`, strong: place === 'other' }
}

/** 出所の状態の印（14.7）。検査結果の withdrawn は札でなく囲みで出すので、ここでは返さない。 */
export function stateMarks(q: Quotation): readonly string[] {
  const lab = q.sourceKind === 'lab_result'
  const marks: string[] = []
  if (q.sourceState === 'superseded') marks.push(lab ? '引用の後に検査結果が訂正された' : '引用の後に予診が訂正された')
  if (q.sourceState === 'withdrawn' && !lab) marks.push('引用の後に予診が取消された')
  if (q.sourceState === 'unknown') marks.push('出所の状態を確かめられませんでした')
  if (q.blockedCorrection) marks.push('取り込めていない訂正あり')
  return marks
}

/** 引用しようとして断られた理由（14.5 の括弧の中）。 */
export function refusedReason(kind: SourceKind, state: unknown): string {
  if (state === 'withdrawn') return kind === 'lab_result' ? 'この患者の結果として取り消されていました' : '引用の前に予診が取消されていました'
  return kind === 'lab_result' ? '引用の前に検査結果が訂正されていました' : '引用の前に予診が訂正されていました'
}

/** 断られた引用と理由。 */
export type RefusedQuote = {
  readonly values: readonly QuotedValue[]
  readonly why: { readonly kind: 'not-of-patient' | 'not-current'; readonly state: unknown } | { readonly kind: 'forbidden' } | { readonly kind: 'other'; readonly type: string }
}

/** 引用が断られた知らせ（14.5）。savedAt は4欄を保存した時刻（保存できなかったら null。そのときの文は今の保存の失敗の流れが出す）。 */
export function refusedText(refused: readonly RefusedQuote[], savedAt: string | null): { kind: 'warning' | 'error'; text: string } {
  const saved = savedAt === null ? '' : `ほかの入力は保存しました（${savedAt}）。`
  if (refused.some((r) => r.why.kind === 'not-of-patient'))
    return { kind: 'error', text: `引用できませんでした：開いている患者の値ではありません。${saved}帯の患者を確かめ、参照の面を読み直してください。` }
  if (refused.some((r) => r.why.kind === 'other' && r.why.type !== 'quotation-source-unreadable' && r.why.type !== 'quotation-source-not-current'))
    return { kind: 'error', text: `引用できませんでした（引用の一覧が正しくありません）。${saved}画面を開き直してください。` }
  const reason = (r: RefusedQuote): string =>
    r.why.kind === 'not-current'
      ? refusedReason(r.values[0].sourceKind, r.why.state)
      : r.why.kind === 'forbidden'
        ? `${r.values[0].sourceKind === 'lab_result' ? '検査結果' : '予診の値'}を引用する権限がありません`
        : r.why.kind === 'other' && r.why.type === 'quotation-source-unreadable'
          ? '検査結果を読めませんでした'
          : '今の値かを確かめられませんでした'
  const what = refused.map((r) => `${valueText(r.values)}（${reason(r)}）`).join('、')
  const next = refused.some((r) => r.why.kind === 'not-current')
    ? '参照の面を読み直したので、今の値を引用してください。'
    : refused.some((r) => r.why.kind === 'other')
      ? 'しばらくしてから、もう一度引用してください。'
      : ''
  return { kind: 'warning', text: `引用できませんでした：${what}。${saved}${next}` }
}

export function recorderText(who: StaffRef | null): string {
  return who === null ? '' : `記録 ${staffName(who)}`
}

// ---- まだ保存していない引用の出し入れ ----

/** これから足す引用（参照の面の1つのボタン。血圧は2つの出所）。values は候補の応答の値（画面に「引用しています…」を出すためだけに使い、送らない）。 */
export type QuoteAdd = {
  readonly values: readonly QuotedValue[]
  readonly state: 'sending' | 'unsent'
  /** 引用し直しで外す古い出所（足す側が断られたら、外すのもやめる）。 */
  readonly replaces: readonly string[]
}

export type PendingQuotes = { readonly adds: readonly QuoteAdd[]; readonly removes: readonly string[] }

export const noPending: PendingQuotes = { adds: [], removes: [] }

export function hasPending(p: PendingQuotes): boolean {
  return p.adds.length > 0 || p.removes.length > 0
}

/** 保存の本文に入れる出所の一覧（外していない引用の全部＋足す分）。 */
export function sourcesToSend(live: readonly Quotation[], adds: readonly QuoteAdd[], removes: readonly string[]): SourceRef[] {
  const gone = new Set([...removes, ...adds.flatMap((a) => a.replaces)])
  const kept = live.filter((q) => !gone.has(q.sourceId))
  const have = new Set(kept.map((q) => q.sourceId))
  const added = adds.flatMap((a) => a.values).filter((v) => !have.has(v.sourceId))
  return [...kept, ...added].map((q) => ({ sourceKind: q.sourceKind, sourceId: q.sourceId }))
}

// ---- 別の画面の保存と重なったとき（visit-flow.md 14.6.1。#1598） ----

const sourceKey = (v: SourceRef): string => `${v.sourceKind}:${v.sourceId}`

/** 保存されている引用に、この画面の未保存の足す・外すだけを当てた結果。 */
export type MergedQuotes = {
  /** 次の保存で当てる分（サーバーにもう入っている引用・もうない引用は除く。二重に送ると、サーバーが断って引用が落ちる）。 */
  readonly pending: PendingQuotes
  /** 取り込みの列に足す文（「O の引用（足した 脈拍 72 回/分、外した 体重 64.2 kg）」）。違いがなければ null。 */
  readonly changed: string | null
  /** この画面で外した値が、別の画面で今の値に引用し直されていたことの文。 */
  readonly notes: readonly string[]
}

const sameItem = (a: QuotedValue, b: QuotedValue): boolean =>
  a.sourceKind === b.sourceKind && (a.standardKind === null && b.standardKind === null ? a.itemName === b.itemName : a.standardKind === b.standardKind)

/**
 * base は重なる前に読んだ引用、server は読み直した引用、sent は結果の分からない保存で送った引用の並び（保存1回ごとに1つ。引用を送らなかった保存は入れない。なければ空）。
 * この画面の丸ごとの並びは残さない：残すと、別の画面で足した引用が消え、外した引用（取り消された検査結果など）が戻る（HZ-182）。
 */
export function mergeQuotes(base: readonly Quotation[], server: readonly Quotation[], pending: PendingQuotes, sent: readonly (readonly SourceRef[])[]): MergedQuotes {
  const stored = new Set(server.map(sourceKey))
  const before = new Set(base.map(sourceKey))
  const addedHere = new Set([...pending.adds.flatMap((a) => a.values), ...sent.flat()].map(sourceKey))
  // 送った並びにない元の引用は、この画面で外した（その保存が届いていたとき、「別の画面で外した」と書かない。4欄の「送った文」と同じ。#1521）
  const leftOut = sent.flatMap((one) => base.filter((q) => !one.some((v) => sourceKey(v) === sourceKey(q)))).map((q) => q.sourceId)
  const removedHere = new Set([...pending.removes, ...pending.adds.flatMap((a) => a.replaces), ...leftOut])
  const there = new Set(server.map((q) => q.sourceId))

  const adds = pending.adds.filter((a) => a.values.some((v) => !stored.has(sourceKey(v)))).map((a): QuoteAdd => ({ ...a, state: 'unsent' }))
  const done = pending.adds.filter((a) => a.values.every((v) => stored.has(sourceKey(v))))
  const removes = [...new Set([...pending.removes, ...done.flatMap((a) => a.replaces)])].filter((id) => there.has(id))

  const gone = base.filter((q) => !stored.has(sourceKey(q)))
  const erasedHere = base.filter((q) => pending.removes.includes(q.sourceId))
  const fresh = server.filter((q) => !before.has(sourceKey(q)) && !addedHere.has(sourceKey(q)))
  const requoted = groupQuotations(erasedHere).filter((g) => g.every((old) => !stored.has(sourceKey(old)) && fresh.some((q) => sameItem(old, q))))
  const again = new Set(fresh.filter((q) => requoted.some((g) => g.some((old) => sameItem(old, q)))).map(sourceKey))
  const list = (verb: string, qs: readonly Quotation[]) => (qs.length === 0 ? [] : [`${verb} ${groupQuotations(qs).map(valueText).join('・')}`])
  const parts = [...list('足した', fresh.filter((q) => !again.has(sourceKey(q)))), ...list('外した', gone.filter((q) => !removedHere.has(q.sourceId)))]
  return {
    pending: { adds, removes },
    changed: parts.length === 0 ? null : `O の引用（${parts.join('、')}）`,
    notes: requoted.map((g) => `この画面で外した ${valueText(g)} は、別の画面で引用し直されているので、残っています。`),
  }
}

/** 保存の断りから、引用が原因かどうかと、当たった位置（1始まり）→ 状態を読む。引用が原因でなければ null。 */
export function quotationRefusal(type: string, body: Record<string, unknown>): { readonly kind: 'not-of-patient' | 'not-current' | 'other'; readonly hit: ReadonlyMap<number, unknown> } | null {
  if (type === 'quotation-source-not-of-patient') {
    const positions = Array.isArray(body.positions) ? body.positions.filter((p): p is number => typeof p === 'number') : []
    return { kind: 'not-of-patient', hit: new Map(positions.map((p) => [p, null])) }
  }
  if (type === 'quotation-source-not-current') {
    const items = Array.isArray(body.items) ? body.items.filter(isRecord) : []
    return { kind: 'not-current', hit: new Map(items.flatMap((i) => (typeof i.position === 'number' ? [[i.position, i.state] as const] : []))) }
  }
  if (type === 'quotation-duplicated' || type === 'quotation-too-many' || type === 'quotation-source-unreadable') return { kind: 'other', hit: new Map() }
  return null
}

/** 確定の 409 quotation-source-changed の状態を、下書きの引用に映す。 */
export function applyChangedStates(quotations: readonly Quotation[], body: Record<string, unknown>): Quotation[] {
  const items = Array.isArray(body.items) ? body.items.filter(isRecord) : []
  return quotations.map((q) => {
    const hit = items.find((i) => i.quotationId === q.quotationId)
    if (hit === undefined) return q
    return { ...q, sourceState: hit.state === 'withdrawn' ? 'withdrawn' : 'superseded', currentSourceId: optional(hit.currentSourceId) }
  })
}
