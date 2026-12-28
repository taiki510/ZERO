// 文書を書く画面（#550 の E2a。docs/specs/documents.md 20.3〜20.7・20.13・26節）の受入テストの部品：文書の台帳を持つ偽のサーバー（Desk）と、画面を外から探す補助。実装より先に qa が書いた。架空の患者・職員・値だけを使う。
// 応答の項目名・符号・断る順は、本物の API（Zero.Modules.Documents の DocumentReader.cs・DocumentWriteEndpoints ほか）から写した。draftsByEncounter・件数の口の carePlanReview・検査結果の source の reportId は 26.2 で足すもの。
// 名前を testkit.tsx にすると CI の規則が実装のファイルと数えるので、試験のファイルにして、部品自身の試験を最後に置いた。
//
// 設計メモと見本（design/mocks/do-*.html）が決めていないので推測した点（合わせ込みは、このファイルだけで済む）：
// K1 DW の欄は、見本の区画「文書の欄」の中で、欄の名前（様式の label）のすぐ近くにある入力（row）。値の欄は行の最初の文字の入力、日付は名前に「日」を含む入力。
// K2 欄の選択は、名前が選択肢の言葉で始まるチェックかラジオ。
// K3 候補の1行は、［差し込む］か［結果を開いて確かめる］の1つと、その値の文字を含むいちばん内側の要素（candidate）。
// K4 確定の窓は、見本のとおり名前に「確定する」を含む dialog。
// K5 X の文書の行は、［続きを書く］を1つだけ含むいちばん内側の要素。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { acceptedAt, detailOf, encounterDetail, encounterRow, guideRead, haruko, haruko2, json, physician as examPhysician, problem, serviceDate } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'

export { haruko, haruko2, json, problem }
export type Json = Record<string, unknown>
export type Person = typeof haruko

/** 2026/12/12（土）10:20（日本時間）。受付は 09:55。 */
export const NOW = '2026-12-12T01:20:00Z'
export const TODAY = '2026-12-12'
const ME = { id: 'd-1', name: '架空 一郎' }

export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s/g, '')

// ---- 様式（架空） ----

type Spec = { fieldKey: string; kind: string; label: string; role: string | null; required: boolean; unitText: string | null; valueOrigin: string | null; choices?: { choiceKey: string; label: string }[] }
const spec = (fieldKey: string, kind: string, label: string, over: Partial<Spec> = {}): Spec => ({ fieldKey, kind, label, role: null, required: false, unitText: null, valueOrigin: null, ...over })
export const CARE: readonly Spec[] = [
  spec('patient', 'patient_identity', '患者'),
  spec('entry_date', 'entry_date', '記入日', { required: true }),
  spec('round', 'plan_round', '初回・継続', { required: true }),
  spec('main_disease', 'multi_choice', '主病', { role: 'primary_disease', required: true, choices: [{ choiceKey: 'diabetes', label: '糖尿病' }, { choiceKey: 'hypertension', label: '高血圧症' }] }),
  spec('goal', 'text', '達成の目標', { role: 'goal', required: true }),
  spec('behavior_goal', 'text', '行動の目標', { role: 'behavior_goal' }),
  spec('focus', 'multi_choice', '重点を置く領域', { role: 'focus_area', choices: [{ choiceKey: 'diet', label: '食事' }, { choiceKey: 'exercise', label: '運動' }] }),
  spec('guidance', 'text', '指導の内容', { role: 'guidance' }),
  spec('achievement', 'text', '前回の目標の達成の状況', { role: 'achievement' }),
  spec('weight', 'value', '体重', { unitText: 'kg', valueOrigin: 'preinterview' }),
  spec('hba1c', 'value', 'HbA1c', { unitText: '%', valueOrigin: 'lab' }),
  spec('bmi', 'value', 'BMI', { unitText: 'kg/m2', valueOrigin: 'manual' }),
  spec('understood', 'understood_check', '理解の確かめ'),
  spec('physician', 'physician', '医師'),
  spec('facility', 'facility', '医療機関'),
]
const LETTER: readonly Spec[] = [
  spec('patient', 'patient_identity', '患者'),
  spec('purpose', 'text', '紹介の目的', { role: 'general', required: true }),
  spec('course', 'text', '経過', { role: 'general' }),
]
const editable = (s: Spec) => ['text', 'multi_choice', 'single_choice', 'value', 'blood_pressure', 'understood_check'].includes(s.kind)
export const TEMPLATES = [
  { templateId: 't-care', kind: 'care_plan', name: '療養計画書（架空の様式）', title: '療養計画書', versionId: 'tv-care', fields: CARE },
  { templateId: 't-letter', kind: 'referral', name: '紹介状（架空の様式）', title: '診療情報提供書', versionId: 'tv-letter', fields: LETTER },
]

// ---- 差し込む値の出所 ----

export type Source = {
  sourceId: string
  patient: Person
  fieldKey: string
  sourceKind: 'preinterview' | 'lab_result'
  itemCode: string | null
  itemName: string
  value: string
  unit: string
  /** 測った日（予診）か採取日（検査）。 */
  date: string
  reportId: string | null
  /** 差し込めない理由。 */
  reason: 'unreviewed' | 'unit-mismatch' | null
  state: 'current' | 'superseded' | 'withdrawn' | 'unlinked' | 'unknown'
  /** 取り込めていない訂正の ID。 */
  blocked: string | null
  linkReviewMissing: boolean
}
const weight = (sourceId: string, value: string, date: string, over: Partial<Source> = {}): Source => ({
  sourceId, patient: haruko, fieldKey: 'weight', sourceKind: 'preinterview', itemCode: null, itemName: '体重', value, unit: 'kg', date, reportId: null, reason: null, state: 'current', blocked: null, linkReviewMissing: false, ...over,
})
const lab = (sourceId: string, value: string, date: string, over: Partial<Source> = {}): Source => ({
  ...weight(sourceId, value, date), fieldKey: 'hba1c', sourceKind: 'lab_result', itemCode: '3D046', itemName: 'HbA1c（NGSP）', unit: '%', reportId: `rep-${sourceId}`, ...over,
})
export const sourcesOf = (): Source[] => [
  weight('w-today', '58.4', TODAY),
  weight('w-aug', '59.6', '2026-08-27'),
  lab('a-new', '7.6', '2026-12-10', { reason: 'unreviewed' }),
  lab('a-nov', '7.4', '2026-11-20'),
  lab('a-mmol', '58', '2026-10-16', { reason: 'unit-mismatch', unit: 'mmol/mol' }),
  // 同じ読みの別の患者の値
  weight('w-other', '81.7', TODAY, { patient: haruko2 }),
  lab('a-other', '9.9', '2026-11-20', { patient: haruko2 }),
]
const measuredAt = (s: Source) => (s.sourceKind === 'preinterview' ? `${s.date}T01:03:00Z` : null)
const copyBody = (s: Source): Json => ({
  sourceKind: s.sourceKind, sourceId: s.sourceId, source2Id: null, itemCode: s.itemCode, itemName: s.itemName, value: s.value, value2: null, unit: s.unit, measuredAt: measuredAt(s), collectedOn: s.sourceKind === 'lab_result' ? s.date : null,
  recordedByName: s.sourceKind === 'preinterview' ? '架空 看子' : null, sourceVersionNumber: 1, sourceFinalizedAt: `${s.date}T02:00:00Z`, text: null, ...(s.sourceKind === 'lab_result' ? { reportId: s.reportId } : {}),
})

// ---- 文書の台帳 ----

export type Cell = { text?: string; selected?: string[]; checked?: boolean; value?: string | null; valueDate?: string | null; source?: string | null; copiedFrom?: string }
export type Doc = {
  documentId: string
  kind: 'care_plan' | 'referral'
  patient: Person
  encounterId: string
  author: { id: string; name: string }
  status: 'draft' | 'finalized' | 'cancelled' | 'discarded'
  revision: number
  /** 今の版の番号。訂正の下書きの間は、その下書きの版の番号。 */
  number: number
  /** 下書きの試みの番号（訂正をやめて始め直すと1つ増える）。 */
  attempt: number
  /** 訂正の下書きの間だけ：確定している今の版（number - 1）の中身。 */
  fixed: { cells: Record<string, Cell>; finalizedAt: string | null } | null
  correctionReason: string | null
  entryDate: string | null
  planRound: { kind: 'initial' | 'continuation'; number: number | null } | null
  cells: Record<string, Cell>
  savedAt: string
  finalizedAt: string | null
}
const templateOf = (d: Pick<Doc, 'kind'>) => TEMPLATES.find((t) => t.kind === d.kind)!
/** 今の確定版の ID（訂正の下書きの間も、確定している方）。 */
export const versionIdOf = (d: Doc) => `${d.documentId}-v${d.fixed === null ? d.number : d.number - 1}`
/** 書きかけの療養計画書。必須の欄は埋まっている。 */
export const plan = (documentId: string, over: Partial<Doc> = {}): Doc => ({
  documentId, kind: 'care_plan', patient: haruko, encounterId: 'e-1', author: ME, status: 'draft', revision: 1, number: 1, attempt: 1, fixed: null, correctionReason: null, entryDate: TODAY, planRound: { kind: 'continuation', number: 2 },
  cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' } }, savedAt: '2026-12-12T01:14:00Z', finalizedAt: null, ...over,
})
export const letter = (documentId: string, over: Partial<Doc> = {}): Doc => plan(documentId, { kind: 'referral', entryDate: null, planRound: null, cells: { purpose: { text: '架空の紹介の目的' } }, ...over })
/** 前の受付で確定した、写す元になる療養計画書。 */
export const earlier = (documentId = 'doc-aug', over: Partial<Doc> = {}): Doc => plan(documentId, {
  encounterId: 'e-old', status: 'finalized', entryDate: '2026-08-27', planRound: { kind: 'initial', number: null }, finalizedAt: '2026-08-27T02:00:00Z', savedAt: '2026-08-27T01:50:00Z',
  cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '前回の目標の文' }, behavior_goal: { text: '前回の行動の文' }, focus: { selected: ['diet'] }, guidance: { text: '前回の指導の文' }, achievement: { text: '前回の達成の文' } }, ...over,
})

/** 別の画面で書いた目標、別の画面の訂正の書きかけ。 */
export const ELSEWHERE = '別の画面で書いた目標'
export const CORRECTING = '別の画面の訂正の書きかけ'

export type Call = { method: string; path: string; params: URLSearchParams; body: Json }
/** 送られた要求（患者・受付などの指定と本文を含む）。 */
export const callOf = (input: RequestInfo | URL, init?: RequestInit): Call => {
  const url = new URL(String(input), 'http://localhost')
  return { method: init?.method ?? 'GET', path: url.pathname, params: url.searchParams, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {} }
}
type Answer = Response | Promise<Response>
type Rule = { match: (c: Call) => boolean; act: (c: Call, run: () => Response) => Answer; keep: boolean }
/** 止めた応答。サーバーの処理は要求が届いたときに終わっている（effect が false なら終わっていない）。 */
export type Held = { arrived: () => boolean; release: () => Promise<void>; answer: (r: Response) => Promise<void>; lose: () => Promise<void> }

const ENCOUNTERS: Record<string, { patient: Person; serviceDate: string; acceptedAt: string }> = {
  'e-1': { patient: haruko, serviceDate, acceptedAt },
  'e-2': { patient: haruko2, serviceDate, acceptedAt },
  'e-old': { patient: haruko, serviceDate: '2026-08-27', acceptedAt: '2026-08-27T00:55:00Z' },
}
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b)
const sameSet = (a: readonly string[] = [], b: readonly string[] = []) => same([...a].sort(), [...b].sort())
const none = () => new Response('', { status: 404 })

export class Desk {
  readonly calls: Call[] = []
  docs: Doc[] = []
  sources = sourcesOf()
  templates = TEMPLATES.map((t) => ({ ...t }))
  /** 見直しの時期（患者ごと。なければ null）。 */
  review: Record<string, Json> = {}
  /** 渡した版の訂正中のように、文書の台帳で作らない件数。 */
  countsOver: Json = {}
  truncated = false
  recordRevision = 1
  recordFinalized = false
  /** 患者1の診察の記録の文（保存で変わる）。 */
  soap = { subjective: '架空の訴え', objective: '', assessment: '', plan: '' }
  private readonly rules: Rule[] = []
  protected readonly done = new Map<string, Json>()
  private made = 0

  find(id: string): Doc {
    const d = this.docs.find((x) => x.documentId === id)
    if (d === undefined) throw new Error(`文書 ${id} が台帳にない`)
    return d
  }

  // ---- 別の画面（別のタブ・別の医師）での操作。この画面には知らせない ----

  /** 別の画面が保存した（目標を書き換え、revision が1つ進む）。 */
  savedElsewhere(id: string, goal = ELSEWHERE) {
    const d = this.find(id)
    Object.assign(d, { cells: { ...d.cells, goal: { text: goal } }, revision: d.revision + 1 })
  }
  /** 別の画面が、違う内容で保存して確定した（10:18）。 */
  finalizedElsewhere(id: string, goal = ELSEWHERE) {
    this.savedElsewhere(id, goal)
    Object.assign(this.find(id), { status: 'finalized', finalizedAt: '2026-12-12T01:18:00Z' })
  }
  /** 別の画面が破棄した（別の医師も破棄できる）。 */
  discardedElsewhere(id: string) {
    this.find(id).status = 'discarded'
  }
  /** 別の画面が確定し、続けて訂正を書きかけた。revision は、この画面が見ているものと同じにできる（#1306）。 */
  correctedElsewhere(id: string, revision: number, goal = CORRECTING) {
    this.finalizedElsewhere(id)
    const d = this.find(id)
    Object.assign(d, { status: 'draft', number: 2, attempt: 1, revision, fixed: { cells: d.cells, finalizedAt: d.finalizedAt }, cells: { ...d.cells, goal: { text: goal } }, correctionReason: '架空の訂正の理由', finalizedAt: null })
  }

  // ---- 応答を差し替える・止める（既定では1回だけ） ----

  answer(match: Rule['match'], reply: (c: Call) => Response, keep = false) {
    this.rules.push({ match, act: (c) => reply(c), keep })
  }
  /** サーバーでは終わり（effect が false なら終わらず）、応答だけが届かない。 */
  lose(match: Rule['match'], effect = true) {
    this.rules.push({ match, keep: false, act: (_c, run) => { if (effect) run(); return Promise.reject(new TypeError('Failed to fetch')) } })
  }
  hold(match: Rule['match'], effect = true): Held {
    let settle: { ok: (r: Response) => void; cut: (e: unknown) => void } | null = null
    let ready: Response | null = null
    this.rules.push({
      match, keep: false,
      act: (_c, run) => {
        ready = effect ? run() : json({ status: 500 }, 500)
        return new Promise<Response>((ok, cut) => { settle = { ok, cut } })
      },
    })
    const end = async (f: () => void) => {
      if (settle === null) throw new Error('止めている応答がない')
      await act(async () => { f(); await new Promise((r) => setTimeout(r, 0)) })
      await pause()
    }
    return { arrived: () => settle !== null, release: () => end(() => settle!.ok(ready!)), answer: (r) => end(() => settle!.ok(r)), lose: () => end(() => settle!.cut(new TypeError('Failed to fetch'))) }
  }

  // ---- 要求の数え方 ----

  of(match: Rule['match']) {
    return this.calls.filter(match)
  }
  /** 文書への書き込みのすべて。 */
  writes() {
    return this.calls.filter((c) => c.method !== 'GET' && /documents/.test(c.path))
  }

  // ---- 応答を組み立てる ----

  notices(d: Doc): Json[] {
    const found: Json[] = []
    for (const s of templateOf(d).fields) {
      const cell = d.cells[s.fieldKey]
      const from = cell?.copiedFrom === undefined ? undefined : this.copied(cell.copiedFrom)
      if (from !== undefined && from.state !== 'current')
        found.push({ fieldKey: s.fieldKey, kind: `copied_${from.state}`, observedId: versionIdOf(from.doc), document: { id: from.doc.documentId, number: from.number, currentNumber: from.doc.number, date: from.doc.entryDate } })
      const source = this.sources.find((x) => x.sourceId === cell?.source)
      if (source?.blocked != null) found.push({ fieldKey: s.fieldKey, kind: 'lab_blocked_correction', observedId: source.blocked, document: null })
    }
    return found
  }
  protected copied(versionId: string): { doc: Doc; number: number; state: 'current' | 'superseded' | 'cancelled' } | undefined {
    const doc = this.docs.find((x) => versionId.startsWith(`${x.documentId}-v`))
    if (doc === undefined) return undefined
    const number = Number(versionId.slice(versionId.lastIndexOf('v') + 1))
    return { doc, number, state: doc.status === 'cancelled' ? 'cancelled' : versionIdOf(doc) !== versionId ? 'superseded' : 'current' }
  }
  protected sourceBody(s: Source): Json {
    const current = s.state === 'superseded' ? { ...copyBody(s), sourceId: `${s.sourceId}-next`, value: '99.9' } : null
    return { ...copyBody(s), sourceRowId: `row-${s.sourceId}`, linkReviewMissing: s.linkReviewMissing, sourceState: s.state, blockedCorrection: s.blocked !== null, unlinkedAt: s.state === 'unlinked' ? '2026-12-12T01:00:00Z' : null, currentValue: current, currentVersionNumber: current === null ? 1 : 2 }
  }
  fields(d: Doc): Json[] {
    return templateOf(d).fields.map((s) => {
      const cell = d.cells[s.fieldKey] ?? {}
      const { choices, ...head } = s
      const body: Json = { ...head }
      if (s.kind === 'text') body.text = cell.text ?? null
      if (s.kind === 'understood_check') body.checked = cell.checked ?? false
      if (choices !== undefined) Object.assign(body, { choices, selected: cell.selected ?? [] })
      if (s.kind === 'value') {
        const source = this.sources.find((x) => x.sourceId === cell.source)
        Object.assign(body, {
          value: cell.value ?? null, value2: null, valueDate: cell.valueDate ?? null, origin: cell.value == null ? null : source === undefined ? 'manual' : source.value === cell.value ? 'inserted' : 'edited', source: source === undefined ? null : this.sourceBody(source),
        })
      }
      const from = cell.copiedFrom === undefined ? undefined : this.copied(cell.copiedFrom)
      if (from !== undefined)
        Object.assign(body, {
          copiedSourceState: from.state, copiedFrom: { id: from.doc.documentId, number: from.number, currentNumber: from.doc.number, date: from.doc.entryDate },
          copiedUnchanged: s.kind === 'text' ? from.doc.cells[s.fieldKey]?.text === cell.text : choices !== undefined ? sameSet(from.doc.cells[s.fieldKey]?.selected, cell.selected) : null,
        })
      return body
    })
  }
  protected head(d: Doc): Json {
    const e = ENCOUNTERS[d.encounterId]!
    return {
      documentId: d.documentId, patientId: d.patient.patientId, kind: d.kind, title: templateOf(d).title, createdAt: d.savedAt, createdByName: d.author.name,
      encounter: { encounterId: d.encounterId, acceptedAt: e.acceptedAt, serviceDate: e.serviceDate, isToday: e.serviceDate === TODAY, departmentName: '糖尿病内科' },
      status: d.fixed === null ? d.status : 'correcting', cancelledAt: null, cancelledByName: null,
    }
  }
  protected draftHead = (d: Doc): Json => ({ kind: d.fixed === null ? 'new' : 'correction', authorName: d.author.name, lastSavedAt: d.savedAt, isMine: d.author.id === ME.id, versionNumber: d.number, attemptNumber: d.attempt })
  protected version = (d: Doc): Json => ({
    versionId: versionIdOf(d), versionNumber: d.number, title: templateOf(d).title, entryDate: d.entryDate, planRound: d.planRound, finalizedAt: d.finalizedAt, finalizedByName: d.author.name, isCurrent: d.status === 'finalized', handoutBlock: null,
    patientDemographicsChanged: [], currentDemographicsVersionId: `v-${d.patient.patientId}`, handoverState: 'not-handed', handoutPrints: [], handovers: [], correctionReason: null, copies: [], notices: [],
  })
  protected hasVersion = (d: Doc) => d.status === 'finalized' || d.status === 'cancelled' || d.fixed !== null
  /** 今の確定版の見え方（訂正の下書きの間は、確定している方の中身）。 */
  protected fixedOf = (d: Doc): Doc => (d.fixed === null ? d : { ...d, status: 'finalized', number: d.number - 1, cells: d.fixed.cells, finalizedAt: d.fixed.finalizedAt, fixed: null })
  document(d: Doc): Json {
    return {
      ...this.head(d), paper: null, needsAttention: false,
      draft: d.status !== 'draft' ? null : { ...this.draftHead(d), revision: d.revision, entryDate: d.entryDate, planRound: d.planRound, correctionReason: d.correctionReason, templateVersionId: templateOf(d).versionId, fields: this.fields(d), notices: this.notices(d) },
      version: this.hasVersion(d) ? { ...this.version(this.fixedOf(d)), physicianName: d.author.name, fields: this.fields(this.fixedOf(d)), acknowledgements: [] } : null,
    }
  }
  protected ofPatient = (id: string) => this.docs.filter((d) => d.patient.patientId === id)
  counts(patientId: string): Json {
    const mine = this.ofPatient(patientId)
    const drafts = mine.filter((d) => d.status === 'draft')
    const undelivered = mine.filter((d) => d.status === 'finalized' || d.fixed !== null)
    return {
      undelivered: undelivered.length, undeliveredPreviousEncounters: undelivered.filter((d) => ENCOUNTERS[d.encounterId]!.serviceDate !== TODAY).length, inProgress: drafts.filter((d) => d.fixed === null).length, needsAttention: 0,
      draftsByEncounter: [...new Set(drafts.map((d) => d.encounterId))].map((encounterId) => ({ encounterId, drafts: drafts.filter((d) => d.encounterId === encounterId).length })), ...this.countsOver,
    }
  }
  countsBody = (patientId: string): Json => ({ patientId, counts: this.counts(patientId), carePlanReview: this.review[patientId] ?? null })
  listBody = (patientId: string): Json => ({
    ...this.countsBody(patientId), todayEncounters: Object.entries(ENCOUNTERS).filter(([, e]) => e.patient.patientId === patientId && e.serviceDate === TODAY).map(([encounterId, e]) => ({ encounterId, acceptedAt: e.acceptedAt, departmentName: '糖尿病内科' })),
    documents: this.ofPatient(patientId).map((d) => ({ ...this.head(d), needsAttention: false, draft: d.status === 'draft' ? this.draftHead(d) : null, versions: this.hasVersion(d) ? [{ ...this.version(this.fixedOf(d)), sources: [] }] : [] })),
  })
  private candidates(d: Doc, before: string | null): Json {
    return {
      fields: templateOf(d).fields.filter((f) => f.kind === 'value' && f.valueOrigin !== 'manual').map((f) => {
        const all = this.sources.filter((s) => s.fieldKey === f.fieldKey && s.patient.patientId === d.patient.patientId && s.state === 'current' && (before === null || s.date < before))
        const cut = this.truncated && f.fieldKey === 'hba1c' && before === null
        return {
          fieldKey: f.fieldKey, truncated: cut, nextBefore: cut ? '2026-11-20' : null,
          candidates: (cut ? all.filter((s) => s.date >= '2026-11-20') : all).map((s) => ({
            sourceKind: s.sourceKind, sourceId: s.sourceId, source2Id: null, itemCode: s.itemCode, itemName: s.itemName, value: s.value, value2: null, unit: s.unit, date: s.date, measuredAt: measuredAt(s), sourceName: s.sourceKind === 'lab_result' ? '架空検査センター' : null,
            sourceVersionNumber: 1, text: null, insertable: s.reason === null, reason: s.reason, reportId: s.reason === 'unreviewed' ? s.reportId : null,
          })),
        }
      }),
    }
  }

  // ---- 書き込み（断る順は本物と同じ） ----

  protected save(d: Doc, b: Json): Response {
    if (b.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict')
    const sent = (b.fields ?? []) as Json[]
    const specs = templateOf(d).fields.filter(editable)
    if (!same(sent.map((f) => f.fieldKey).sort(), specs.map((s) => s.fieldKey).sort())) return problem(400, 'field-invalid')
    const next: Record<string, Cell> = {}
    const inserted: Json[] = []
    for (const s of specs) {
      const f = sent.find((x) => x.fieldKey === s.fieldKey)!
      const old = d.cells[s.fieldKey] ?? {}
      const keep = old.copiedFrom === undefined ? {} : { copiedFrom: old.copiedFrom }
      if (s.kind === 'text') next[s.fieldKey] = { ...keep, text: (f.text as string | null) ?? '' }
      else if (s.kind === 'understood_check') next[s.fieldKey] = { checked: f.checked === true }
      else if (s.kind !== 'value') next[s.fieldKey] = { ...keep, selected: f.selected as string[] }
      else {
        const id = ((f.source as Json | null | undefined)?.sourceId as string | undefined) ?? null
        const given = f.value != null || f.value2 != null || f.valueDate != null
        if (id !== (old.source ?? null)) {
          const source = this.sources.find((x) => x.sourceId === id)
          if (id !== null && source?.patient.patientId !== d.patient.patientId) return problem(409, 'document-source-not-of-patient')
          if (source !== undefined && source.state !== 'current') return problem(409, 'document-source-not-current')
          if (source?.reason === 'unreviewed') return problem(409, 'lab-result-unreviewed')
          if (given) return problem(400, 'value-with-source-change')
          next[s.fieldKey] = source === undefined ? { value: null, valueDate: null, source: null } : { value: source.value, valueDate: null, source: id }
          if (source !== undefined) inserted.push({ fieldKey: s.fieldKey, id: `row-${id}`, sourceId: id })
        } else {
          const source = this.sources.find((x) => x.sourceId === id)
          // 差し込んだ値は文字のまま比べ、違えば「手で入れる値」の決まりを当てる（CheckValue）
          if (f.value != null && source?.value !== f.value && !/^[<>]?\d+(\.\d+)?$/.test(String(f.value))) return problem(400, 'value-invalid', { fieldKey: s.fieldKey })
          if (typeof f.valueDate === 'string' && f.valueDate > TODAY) return problem(400, 'value-date-in-future')
          if (f.valueDate != null && source?.value === f.value) return problem(400, 'value-date-not-allowed')
          next[s.fieldKey] = { value: (f.value as string | null | undefined) || null, valueDate: (f.valueDate as string | null | undefined) ?? null, source: id }
        }
      }
    }
    Object.assign(d, { cells: next, entryDate: b.entryDate ?? null, planRound: b.planRound ?? null, revision: d.revision + 1, savedAt: NOW })
    return json({ revision: d.revision, inserted })
  }
  private copy(d: Doc, b: Json): Response {
    if (b.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict')
    const from = this.docs.find((x) => versionIdOf(x) === b.sourceVersionId && this.hasVersion(x))
    if (from === undefined || from.patient.patientId !== d.patient.patientId) return problem(409, 'copy-source-not-of-patient')
    if (from.status !== 'finalized') return problem(409, 'copy-source-not-current')
    for (const key of b.fieldKeys as string[]) {
      if ((d.cells[key]?.text ?? '') !== '' && !((b.overwrite ?? []) as string[]).includes(key)) return problem(400, 'field-invalid')
      d.cells[key] = { ...from.cells[key], copiedFrom: versionIdOf(from) }
    }
    d.revision += 1
    return json({ revision: d.revision, notCopied: [] })
  }
  protected finalize(d: Doc, b: Json): Response {
    if (b.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict')
    const empty = templateOf(d).fields.filter((s) => s.required && (s.kind === 'text' ? !d.cells[s.fieldKey]?.text : s.kind === 'multi_choice' ? !d.cells[s.fieldKey]?.selected?.length : s.kind === 'entry_date' ? d.entryDate === null : d.planRound === null))
    if (empty.length > 0) return problem(400, 'document-incomplete', { fields: empty.map((s) => s.fieldKey) })
    const used = templateOf(d).fields.flatMap((s) => this.sources.filter((x) => x.sourceId === d.cells[s.fieldKey]?.source))
    const row = (s: Source) => ({ fieldKey: s.fieldKey, sourceId: s.sourceId, state: s.state, currentSourceId: null })
    const changed = used.filter((s) => s.state !== 'current')
    if (changed.length > 0) return problem(409, 'document-source-changed', { sources: changed.map(row) })
    const unreviewed = used.filter((s) => s.reason === 'unreviewed' || s.linkReviewMissing)
    if (unreviewed.length > 0) return problem(409, 'lab-result-unreviewed', { sources: unreviewed.map(row) })
    const key = (n: Json) => `${String(n.fieldKey)}/${String(n.kind)}/${String(n.observedId)}`
    if (!same(this.notices(d).map(key).sort(), ((b.acknowledged ?? []) as Json[]).map(key).sort())) return problem(409, 'document-notices-unacknowledged', { notices: this.notices(d) })
    Object.assign(d, { status: 'finalized', finalizedAt: NOW, fixed: null })
    return json({ versionId: versionIdOf(d), versionNumber: d.number })
  }

  protected write(call: Call): Response {
    const b = call.body
    const made = /^\/api\/encounters\/([^/]+)\/documents$/.exec(call.path)
    const key = typeof b.requestId === 'string' ? `${call.path}#${b.requestId}` : null
    if (key !== null && this.done.has(key)) return json(this.done.get(key))
    const reply = (body: Json, status = 200) => {
      if (key !== null) this.done.set(key, body)
      return json(body, status)
    }
    if (made !== null) {
      const encounterId = made[1]!
      const patient = ENCOUNTERS[encounterId]!.patient
      if (b.patientId !== patient.patientId) return problem(409, 'document-context-mismatch')
      const kind = this.templates.find((t) => t.templateId === b.templateId)!.kind as Doc['kind']
      const open = this.docs.find((x) => x.encounterId === encounterId && x.kind === kind && x.status === 'draft' && x.author.id === ME.id)
      if (open !== undefined) return problem(409, 'open-draft-exists', { documentId: open.documentId })
      const d = plan(`doc-made-${++this.made}`, { kind, patient, encounterId, cells: {}, entryDate: null, planRound: null, savedAt: NOW })
      this.docs.push(d)
      return reply({ documentId: d.documentId, revision: 1 }, 201)
    }
    const op = /^\/api\/documents\/([^/]+)\/(draft|draft\/copies|draft\/discard|finalize)$/.exec(call.path)
    const d = this.docs.find((x) => x.documentId === op?.[1])
    if (op === null || d === undefined) return none()
    if (b.patientId !== d.patient.patientId || b.encounterId !== d.encounterId) return problem(409, 'document-context-mismatch')
    // 版・試みの番号は、どの口でも必ず要り、生きている下書きのものでなければ断る（#1306。6.4・6.5）
    for (const name of ['versionNumber', 'attemptNumber']) if (!Number.isInteger(b[name])) return json({ status: 400, errors: { [name]: ['整数で指定してください'] } }, 400)
    if (d.status !== 'draft' || b.versionNumber !== d.number || b.attemptNumber !== d.attempt) return problem(409, 'no-open-draft')
    if (op[2] === 'draft/discard') {
      if (d.fixed === null) d.status = 'discarded'
      else Object.assign(d, { status: 'finalized', number: d.number - 1, ...d.fixed, fixed: null })
      return reply({ documentId: d.documentId })
    }
    if (d.author.id !== ME.id) return problem(403, 'not-draft-author')
    if (op[2] === 'draft') return this.save(d, b)
    if (op[2] === 'draft/copies') return this.copy(d, b)
    const result = this.finalize(d, b)
    if (result.ok && key !== null) this.done.set(key, { versionId: versionIdOf(d), versionNumber: d.number })
    return result
  }

  protected read(call: Call): Response {
    const { path, params } = call
    if (path === '/api/document-templates')
      return json({ templates: this.templates.map((t, i) => ({ ...t, active: true, displayOrder: i + 1, revision: 1, versionNumber: 1, fields: t.fields.map((f) => ({ ...f, choices: f.choices ?? [], measurementItemId: null, labItems: [] })) })) })
    const patient = /^\/api\/patients\/([^/]+)\/(documents|document-counts)$/.exec(path)
    if (patient !== null) return json(patient[2] === 'documents' ? this.listBody(patient[1]!) : this.countsBody(patient[1]!))
    const one = /^\/api\/documents\/([^/]+)(\/source-candidates|\/copy-sources|\/versions)?$/.exec(path)
    const d = this.docs.find((x) => x.documentId === one?.[1])
    if (one === null || d === undefined) return none()
    if (params.get('patientId') !== d.patient.patientId || params.get('encounterId') !== d.encounterId) return problem(409, 'document-context-mismatch')
    if (one[2] === '/source-candidates') return json(this.candidates(d, params.get('before')))
    if (one[2] === '/copy-sources')
      return json({ sources: this.ofPatient(d.patient.patientId).filter((x) => x !== d && x.kind === 'care_plan' && x.status === 'finalized').map((x) => ({ ...this.version(x), documentId: x.documentId, fields: this.fields(x) })) })
    if (one[2] === '/versions') return json({ versions: this.hasVersion(d) ? [this.version(this.fixedOf(d))] : [] })
    return json(this.document(d))
  }

  /** 診察画面のほかの口（文書のほかは、今の API の形のまま）。 */
  protected exam(call: Call): Response {
    const { path, method, body } = call
    if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-01-01T00:00:00Z', applicationVersion: '0' })
    if (path === '/api/encounters') return json({ serviceDate, serverNow: NOW, items: [encounterRow('e-1', haruko), encounterRow('e-2', haruko2)] })
    if (path === '/api/lab-sets') return json({ sets: [] })
    if (path === '/api/order-masters/lab-tests') return json({ items: [] })
    const person = [haruko, haruko2].find((p) => path === `/api/patients/${p.patientId}`)
    if (person !== undefined) return json(detailOf(person))
    if (/^\/api\/records\/r-\d\/draft$/.test(path)) {
      if (path.includes('r-1')) this.soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
      return json({ revision: ++this.recordRevision, lastDraftedAt: NOW, clinicalAtOutsideServiceDate: false, quotations: [] })
    }
    if (/^\/api\/records\/r-\d\/finalize$/.test(path) && method === 'POST') {
      this.recordFinalized = true
      return json({ recordId: path.split('/')[3], versionId: 'r-1-v1', versionNumber: 1, finalizedAt: NOW, encounterStatus: 'examination_finished' })
    }
    const at = /^\/api\/encounters\/(e-[12])(?:\/([a-z-]+))?$/.exec(path)
    if (at === null) return none()
    const encounterId = at[1]!
    const { patient } = ENCOUNTERS[encounterId]!
    const own = { encounterId, patientId: patient.patientId }
    const recordId = encounterId === 'e-1' ? 'r-1' : 'r-2'
    const soap = encounterId === 'e-1' ? this.soap : { subjective: '次の患者の訴え', objective: '', assessment: '', plan: '' }
    const me = { staffId: ME.id, displayName: ME.name }
    switch (at[2]) {
      case undefined:
        return json(encounterDetail(encounterId, patient))
      case 'records':
        return json({
          ...own, otherDrafts: [],
          finalizedVersions: this.recordFinalized && encounterId === 'e-1' ? [{ recordId, versionId: 'r-1-v1', versionNumber: 1, author: me, finalizedAt: NOW, finalizedBy: me, clinicalAt: acceptedAt, lastDraftedAt: NOW, ...soap, voiding: null, rewriteOf: null, quotations: [] }] : [],
          myDrafts: this.recordFinalized && encounterId === 'e-1' ? [] : [{ recordId, versionNumber: 1, attemptNumber: 1, revision: this.recordRevision, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: acceptedAt, ...soap, quotations: [], baseVersionId: null, correctionReason: null, rewriteOf: null }],
        })
      case 'prescriptions':
        return json({ ...own, finalized: [], myDrafts: [], otherDrafts: [] })
      case 'lab-orders':
        return json({ ...own, finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], due: [] })
      case 'next-visit-guide':
        return json(guideRead(encounterId))
      default:
        return none()
    }
  }

  readonly fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const call = callOf(input, init)
    this.calls.push(call)
    const run = () => (!/document/.test(call.path) ? this.exam(call) : call.method === 'GET' ? this.read(call) : this.write(call))
    const at = this.rules.findIndex((r) => r.match(call))
    if (at < 0) return run()
    const rule = this.rules[at]!
    if (!rule.keep) this.rules.splice(at, 1)
    return rule.act(call, run)
  }
}

// ---- 要求の見分け ----

const is = (method: string, path: RegExp) => (c: Call) => c.method === method && path.test(c.path)
export const countsRead = is('GET', /^\/api\/patients\/p-1\/document-counts$/)
export const listRead = is('GET', /^\/api\/patients\/p-1\/documents$/)
export const anyCounts = is('GET', /\/document-counts$/)
export const documentRead = is('GET', /^\/api\/documents\/[^/]+$/)
export const candidatesRead = is('GET', /\/source-candidates$/)
export const copySourcesRead = is('GET', /\/copy-sources$/)
export const createPost = is('POST', /^\/api\/encounters\/[^/]+\/documents$/)
export const savePut = is('PUT', /^\/api\/documents\/[^/]+\/draft$/)
export const copyPost = is('POST', /\/draft\/copies$/)
export const discardPost = is('POST', /\/draft\/discard$/)
export const finalizePost = is('POST', /^\/api\/documents\/[^/]+\/finalize$/)
export const recordSave = is('PUT', /^\/api\/records\/r-1\/draft$/)
export const recordFinalize = is('POST', /^\/api\/records\/r-1\/finalize$/)
export const server500 = () => json({ status: 500 }, 500)
/** 送った本文の1つの欄。 */
export const sentField = (c: Call | undefined, key: string): Json => {
  const found = ((c?.body.fields ?? []) as Json[]).find((f) => f.fieldKey === key)
  if (found === undefined) throw new Error(`送った本文に欄 ${key} がない`)
  return found
}

// ---- 画面 ----

const documents = ['document.write', 'document.write.view', 'document.print', 'document.print.view']
export const doctorSession: Session = { ...examPhysician, permissions: [...examPhysician.permissions, ...documents] }
export const withoutDocuments: Session = examPhysician

/** 時計（Date だけ）を 10:20 に止めて、台帳のある画面を出す。asked は、枠に知らせた 401・403 を見る試験だけが渡す。 */
export function start(docs: Doc[] = [], prepare: (d: Desk) => void = () => undefined, session: Session = doctorSession, asked: { onUnauthorized?: () => void; onForbidden?: () => void } = {}): Desk {
  configure({ asyncUtilTimeout: 5000 })
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(NOW) })
  const desk = new Desk()
  desk.docs = docs
  prepare(desk)
  vi.stubGlobal('fetch', vi.fn(desk.fetch))
  const view = render(<Workspace session={session} patient={null} onUnauthorized={asked.onUnauthorized ?? (() => undefined)} onForbidden={asked.onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
  unmount = view.unmount
  return desk
}
/** 画面を消す（ロック・ログアウトで画面が外れたとき）。 */
export let unmount: () => void = () => undefined
export function stop(): void {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
}
/** 届いた応答の扱い（読み取り・照らし・描画・効果）が終わるまで待つ。「出ない」を確かめる前に使う。 */
export const pause = (ms = 40) => act(async () => { await new Promise((r) => setTimeout(r, ms)) })
export const page = () => squeeze(document.body.textContent)
export const waitPage = (t: string) => waitFor(() => expect(page()).toContain(squeeze(t)))
export const pressable = (b: HTMLElement | null) => b !== null && !(b as HTMLButtonElement).disabled && b.getAttribute('aria-disabled') !== 'true'
export const press = (name: string | RegExp, within_: HTMLElement = document.body) => {
  const b = within(within_).getByRole('button', { name })
  expect(pressable(b), `［${String(name)}］を押せない`).toBe(true)
  fireEvent.click(b)
}

/** 受付一覧からその患者の診察画面を開く。待つ間に確かめの窓が出れば、呼んだ試験が扱う。 */
export async function openExam(p: Person = haruko): Promise<void> {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(p.name) }))
  fireEvent.click(await within(screen.getByRole('region', { name: '選んだ行の操作' })).findByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('region', { name: '今回の指示' })
  await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(p.name))
  await waitFor(() => expect(orderTab(/^処方/)).toBeTruthy())
}
export const orders = () => screen.getByRole('region', { name: '今回の指示' })
export const orderTab = (name: RegExp) => within(orders()).getByRole('tab', { name })
/** X.指示「文書」のタブ。 */
export const docTab = () => within(orders()).queryByRole('tab', { name: /^文書/ })
export const tabText = () => squeeze(docTab()?.textContent)
export const docPane = () => {
  const id = docTab()?.getAttribute('aria-controls')
  const pane = id == null ? within(orders()).getAllByRole('tabpanel').at(-1) : document.getElementById(id)
  if (pane == null) throw new Error('文書の面がない')
  return pane
}
export async function openDocTab(): Promise<void> {
  await waitFor(() => expect(docTab(), 'X.指示に「文書」のタブがない').not.toBeNull())
  fireEvent.click(docTab()!)
  await waitFor(() => expect(within(docPane()).queryByRole('button', { name: '療養計画書を作る' }), '［療養計画書を作る］がない').not.toBeNull())
}
/** 診察画面の確定の帯。 */
export const examBar = () => {
  const b = screen.getAllByRole('button', { name: '内容を確かめて確定する' }).find((x) => x.closest('footer') !== null)
  if (b === undefined) throw new Error('確定の帯がない')
  return b.closest('footer')!
}

/** その文字と、名前の合うボタンを1つだけ含む、いちばん内側の要素。 */
function around(root: HTMLElement, button: RegExp, text: string): HTMLElement | null {
  for (const b of within(root).queryAllByRole('button', { name: button })) {
    let at: HTMLElement | null = b.parentElement
    while (at !== null && root.contains(at) && within(at).queryAllByRole('button', { name: button }).length === 1) {
      if (squeeze(at.textContent).includes(squeeze(text))) return at
      at = at.parentElement
    }
  }
  return null
}

// ---- 文書を書く画面 DW ----

export const sheet = () => screen.getByRole('region', { name: '文書の欄' })
export const writing = () => screen.queryByRole('region', { name: '文書の欄' }) !== null
/** 欄の行（K1）。 */
export function row(label: string): HTMLElement {
  const names = [...sheet().querySelectorAll<HTMLElement>('*')].filter((e) => squeeze(e.textContent).startsWith(squeeze(label)) && e.querySelector('input, textarea, select, button') === null)
  const name = names.at(0)
  if (name === undefined) throw new Error(`文書の欄に「${label}」がない`)
  let at: HTMLElement | null = name
  while (at !== null && at !== sheet() && at.querySelector('input, textarea, select') === null) at = at.parentElement
  if (at === null || at === sheet()) throw new Error(`「${label}」の入力がない`)
  return at
}
/** 欄の最初の文字の入力。 */
export const box = (label: string) => {
  const found = row(label).querySelector<HTMLInputElement | HTMLTextAreaElement>('textarea, input:not([type="checkbox"]):not([type="radio"])')
  if (found === null) throw new Error(`「${label}」に文字の入力がない`)
  return found
}
/** 値の日付の入力（手で直した・手で入れた値にだけある）。 */
export const dateBox = (label: string) => within(row(label)).queryAllByRole<HTMLInputElement>('textbox').concat([...row(label).querySelectorAll<HTMLInputElement>('input[type="date"]')]).find((e) => /日/.test(`${e.getAttribute('aria-label') ?? ''}${e.labels?.[0]?.textContent ?? ''}`)) ?? null
export const type = (el: HTMLElement, value: string) => {
  fireEvent.focus(el)
  fireEvent.change(el, { target: { value } })
}
/** 値の日付を打つ（日付の入力なら yyyy-mm-dd、文字の入力なら yyyy/mm/dd）。 */
export const typeDate = (label: string, iso: string) => {
  const at = dateBox(label)
  if (at === null) throw new Error(`「${label}」に値の日付の入力がない`)
  type(at, at.type === 'date' ? iso : iso.replaceAll('-', '/'))
}
/** 入力を受けないか（読むだけか、止まっている）。 */
export const locked = (el: HTMLInputElement | HTMLTextAreaElement) => el.readOnly || el.disabled
/** 参照の面のタブを開く。 */
export async function openRef(name: RegExp): Promise<HTMLElement> {
  const ref = screen.getByRole('region', { name: '参照' })
  fireEvent.click(await within(ref).findByRole('tab', { name }))
  return ref
}
/** 差し込む値の1行（K3）。 */
export const candidate = (text: string) => around(screen.getByRole('region', { name: '参照' }), /^(差し込む|結果を開いて確かめる)/, text)
export async function insert(text: string): Promise<void> {
  await openRef(/^差し込む値/)
  await waitFor(() => expect(candidate(text), `候補「${text}」がない`).not.toBeNull())
  press(/^差し込む/, candidate(text)!)
}
/** X から、その文書の［続きを書く］で DW を開く。 */
export async function openWriting(goal = '架空の今回の目標', p: Person = haruko, title = '療養計画書'): Promise<void> {
  await openExam(p)
  await openDocTab()
  await continueWriting(title)
  if (title === '療養計画書') await waitFor(() => expect(box('達成の目標').value).toBe(goal))
}
/** X の文書の面で、その題の文書の［続きを書く］を押す。 */
export async function continueWriting(title: string): Promise<void> {
  await waitFor(() => expect(around(docPane(), /^続きを書く/, title), `「${title}」の［続きを書く］がない`).not.toBeNull())
  press(/^続きを書く/, around(docPane(), /^続きを書く/, title)!)
  await waitFor(() => expect(sheet().querySelector('textarea')).not.toBeNull())
}
/** 紹介状（開き終わったことは、紹介の目的の欄で見る）。 */
export const LETTER_TITLE = '診療情報提供書'
export const refPane = () => screen.getByRole('region', { name: '参照' })
/** 前回の計画の、写す欄のチェック（見本では「行動の目標を写す」）。 */
export const copyCheck = (label: string) => within(refPane()).queryByRole<HTMLInputElement>('checkbox', { name: new RegExp(`^${label}`) })
/**
 * 今の文書を離れて同じ読みの別の患者の文書を開き、止めていた応答を end で届ける。応答を待たずに移る作りなら、別の患者の文書が出た後に届ける。
 * 書きかけの保存を待ってから移る作りなら、届くまで受付一覧が出ないので、先に届ける。
 */
export async function leaveAndEnd(end: () => Promise<void>, goal: string): Promise<void> {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  await pause(200)
  const moved = screen.queryByRole('row', { name: new RegExp(haruko2.name) }) !== null
  if (!moved) await end()
  await openWriting(goal, haruko2)
  if (moved) await end()
  await pause()
}
export const saveButton = () => screen.getByRole('button', { name: '下書きを保存する' })
export const checkButton = () => screen.getByRole('button', { name: '内容を確かめて確定する' })
export const finalizeDialog = () => screen.queryAllByRole('dialog').find((d) => /確定する/.test(`${d.getAttribute('aria-label') ?? ''}${d.querySelector('h1, h2, h3')?.textContent ?? ''}`)) ?? null
export async function openFinalize(): Promise<HTMLElement> {
  expect(pressable(checkButton()), '［内容を確かめて確定する］を押せない').toBe(true)
  fireEvent.click(checkButton())
  await waitFor(() => expect(finalizeDialog(), '確定の窓が開かない').not.toBeNull())
  return finalizeDialog()!
}
export const confirmButton = () => within(finalizeDialog()!).getByRole('button', { name: '確定する' })
export const noticeChecks = () => within(finalizeDialog()!).queryAllByRole<HTMLInputElement>('checkbox')
/** フォーカスが、消えた要素の後の body に落ちていない（UI-7-6）。 */
export const focusKept = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))
/** 今フォーカスのある要素の文字。 */
export const focusText = () => squeeze(document.activeElement?.textContent)

// ---- 部品自身の試験 ----

afterEach(stop)

describe('#550 E2a 受入テストの部品（偽のサーバー）', () => {
  it('台帳は、本物と同じ順に断り、差し込みの値を自分で入れ、同じ requestId の送り直しに同じ答えを返す', async () => {
    const desk = new Desk()
    desk.docs = [plan('doc-1'), earlier()]
    const send = async (method: string, path: string, body: Json) => {
      const r = await desk.fetch(path, { method, body: JSON.stringify(body) })
      return { status: r.status, body: (await r.json()) as Json }
    }
    const own = { patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1 }
    const cells = (over: Record<string, Json> = {}) =>
      CARE.filter(editable).map((s) => ({ fieldKey: s.fieldKey, ...(s.kind === 'text' ? { text: s.fieldKey === 'goal' ? '架空の目標' : '' } : s.kind === 'multi_choice' ? { selected: s.fieldKey === 'main_disease' ? ['diabetes'] : [] } : s.kind === 'value' ? { value: null, value2: null, valueDate: null, source: null } : { checked: false }), ...over[s.fieldKey] }))
    const save = (revision: number, over: Record<string, Json> = {}, more: Json = {}) => send('PUT', '/api/documents/doc-1/draft', { ...own, expectedRevision: revision, entryDate: TODAY, planRound: { kind: 'initial', number: null }, correctionReason: null, fields: cells(over), ...more })
    const from = (sourceId: string) => ({ source: { sourceKind: 'preinterview', sourceId, source2Id: null } })
    const refused = async (r: Promise<{ status: number; body: Json }>, status: number, code: string) => expect([(await r).status, String((await r).body.type)]).toEqual([status, `urn:zero:problem:${code}`])

    await refused(save(1, {}, { patientId: 'p-2' }), 409, 'document-context-mismatch')
    await refused(save(9), 409, 'draft-revision-conflict')
    for (const other of [{ versionNumber: 2 }, { attemptNumber: 2 }]) await refused(save(1, {}, other), 409, 'no-open-draft')
    expect((await save(1, {}, { versionNumber: undefined })).status).toBe(400)
    await refused(save(1, { weight: from('w-other') }), 409, 'document-source-not-of-patient')
    await refused(save(1, { hba1c: from('a-new') }), 409, 'lab-result-unreviewed')
    await refused(save(1, { weight: { ...from('w-today'), value: '58.4' } }), 400, 'value-with-source-change')
    expect((await save(1, { weight: from('w-today'), hba1c: from('a-nov') })).body.revision).toBe(2)
    expect(desk.find('doc-1').cells.weight).toEqual({ value: '58.4', valueDate: null, source: 'w-today' })
    expect((await send('POST', '/api/documents/doc-1/draft/copies', { ...own, expectedRevision: 2, sourceVersionId: 'doc-aug-v1', fieldKeys: ['guidance'], overwrite: [] })).body).toEqual({ revision: 3, notCopied: [] })

    Object.assign(desk.find('doc-aug'), { number: 2 })
    desk.sources.find((s) => s.sourceId === 'a-nov')!.blocked = 'rj-1'
    const finalize = (acknowledged: Json[], requestId: string) => send('POST', '/api/documents/doc-1/finalize', { ...own, requestId, expectedRevision: 3, acknowledged })
    const notices = (await finalize([], 'q-1')).body.notices as Json[]
    expect(notices.map((n) => n.kind)).toEqual(['copied_superseded', 'lab_blocked_correction'])
    const passed = await finalize(notices, 'q-2')
    expect(passed.body).toEqual({ versionId: 'doc-1-v1', versionNumber: 1 })
    expect(await finalize(notices, 'q-2')).toEqual(passed)
    await refused(finalize(notices, 'q-3'), 409, 'no-open-draft')
    expect(desk.countsBody('p-1').counts).toMatchObject({ inProgress: 0, draftsByEncounter: [] })

    // 別の画面で確定して訂正を書きかけた：revision が同じでも、第1版を名指しした書き込みは届かない
    desk.docs.push(plan('doc-3'))
    desk.correctedElsewhere('doc-3', 1)
    await refused(send('PUT', '/api/documents/doc-3/draft', { ...own, expectedRevision: 1, fields: cells() }), 409, 'no-open-draft')
    expect(desk.find('doc-3').cells.goal).toEqual({ text: CORRECTING })
    expect(desk.document(desk.find('doc-3'))).toMatchObject({ status: 'correcting', draft: { kind: 'correction', versionNumber: 2, attemptNumber: 1, revision: 1 }, version: { versionId: 'doc-3-v1', versionNumber: 1 } })
    expect(JSON.stringify(desk.document(desk.find('doc-3')).version)).toContain(ELSEWHERE)
  })
})
