// #658（リスクA）の受入テストの部品：追記の状態を持つ偽のサーバーと、画面の中を探す補助。架空の患者・職員・値だけを使う。
// 応答の形は本物の API から写した：受付ごとの一覧（RecordsEndpoints.cs の ListAsync）、時系列（RecordHistoryEndpoint.cs の AddendaOf。引用は件数だけ）、
// 追記の1行（RecordAddendaEndpoints.cs の AddendumJson。確定した行に attemptNumber・revision・correctionReason はない）、訂正の手順（RecordCorrectionsEndpoints.cs の判定の順）。
// 1つの「台帳」（world）から両方の一覧を作り、書き込みは本文の患者・受付・版・revision を台帳と照らす。違えば本物と同じ符号で断る。
// 名前を testkit.tsx にすると CI の規則が実装のファイルと数えるので、試験のファイルにして自身の試験を1件置いた。
//
// 推測した点（合わせ込みはこのファイルだけで済む）：
// T1 確定した追記のカードは今のまま article.addendum（data-addendum-record-id つき）、下書きのカードはそれに .addendum-draft が付いた article。
// T2 追記の節は今のまま section.addenda、元の記録のカードは data-record-id の付いた article。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { ExamScreen } from './ExamScreen'
import { HistoryScreen } from './HistoryScreen'

export type Json = Record<string, unknown>
export type Soap = { subjective: string; objective: string; assessment: string; plan: string }
type Staff = { staffId: string; displayName: string }

export const me: Staff = { staffId: 'd-1', displayName: '架空 一郎' }
export const other: Staff = { staffId: 'd-2', displayName: '架空 二郎' }
export const patient = {
  patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: me },
  postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: me, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
} as unknown as PatientDetail

export const soap = (over: Partial<Soap> = {}): Soap => ({ subjective: '', objective: '', assessment: '', plan: '', ...over })

type Version = { versionId: string; versionNumber: number; soap: Soap; reason: string | null; finalizedAt: string; quotations: Json[] }
export type Draft = { versionNumber: number; attemptNumber: number; revision: number; baseVersionId: string | null; soap: Soap; reason: string | null; quotations: Json[] }
export type Addendum = {
  recordId: string
  /** 追記が指す元の版の番号。 */
  ofVersion: number
  author: Staff
  versions: Version[]
  draft: Draft | null
  voiding: { voidedBy: Staff; voidedAt: string; reason: string } | null
  /** 最後の下書きの終わり方（下書きがないときの断り方を分ける）。 */
  ended: 'discarded' | 'finalized' | null
  attempts: number
}
export type Original = { recordId: string; encounterId: string; clinicalAt: string; versionNumber: number; subjective: string; quotations: Json[]; addenda: Addendum[] }
export type World = { originals: Original[] }

export const version = (recordId: string, n: number, text: Partial<Soap>, quotations: Json[] = []): Version => ({
  versionId: `${recordId}-v${n}`, versionNumber: n, soap: soap(text), reason: n >= 2 ? `架空の理由：第${n}版` : null, finalizedAt: `2026-12-05T0${n}:02:00Z`, quotations,
})
export const addendum = (recordId: string, text: Partial<Soap>, over: Partial<Addendum> = {}): Addendum => ({
  recordId, ofVersion: 1, author: me, versions: [version(recordId, 1, text)], draft: null, voiding: null, ended: 'finalized', attempts: 1, ...over,
})
/** 自分の、確定前の新しい追記（版1の下書きだけ）。 */
export const newDraft = (recordId: string, text: Partial<Soap>, over: Partial<Draft> = {}): Addendum =>
  addendum(recordId, {}, { versions: [], ended: null, draft: { versionNumber: 1, attemptNumber: 1, revision: 1, baseVersionId: null, soap: soap(text), reason: null, quotations: [], ...over } })
/** 自分の、訂正の下書きがある追記（中身は最新の版の写し）。 */
export const correcting = (a: Addendum, over: Partial<Draft> = {}): Addendum => {
  const latest = a.versions[a.versions.length - 1]
  return { ...a, ended: null, draft: { versionNumber: latest.versionNumber + 1, attemptNumber: 1, revision: 1, baseVersionId: latest.versionId, soap: { ...latest.soap }, reason: null, quotations: latest.quotations, ...over } }
}
export const original = (recordId: string, encounterId: string, clinicalAt: string, subjective: string, over: Partial<Original> = {}): Original => ({
  recordId, encounterId, clinicalAt, versionNumber: 1, subjective, quotations: [], addenda: [], ...over,
})

/** 検査結果の引用（quotationsExam.test.tsx の lab と同じ、本物の応答の項目）。 */
export const labQuote = (id: string, itemName: string, value: string, over: Json = {}): Json => ({
  quotationId: `q-${id}`, section: 'objective', position: 1, sourceKind: 'lab_result', sourceId: `l-${id}`, itemName, value, unit: '%', measuredAt: null, collectedOn: '2026-11-14', recordedBy: null,
  sourceName: '架空検査センター', reportId: `rep-${id}`, linkNo: 1, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: '2026-11-20T01:00:00Z',
  sourceState: 'current', blockedCorrection: false, currentSourceId: null, ...over,
})

export type Call = { method: string; url: string; body: Json }
export type Reply = Response | 'lost-before' | 'lost-after' | undefined
export const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
/** 符号のない 400（偽造リクエスト対策などの、送り直しの判定より前の断り）。 */
export const bare400 = () => json({ title: 'Bad Request', status: 400 }, 400)

export class Server {
  readonly calls: Call[] = []
  /** 1つの要求に割り込む。lost-before：届かずに切れた。lost-after：サーバーでは済んでから応答だけ落ちた。undefined：ふつうに答える。 */
  intercept: ((c: Call) => Reply | Promise<Reply>) | null = null
  /** 応答に混ぜる、別の患者の行（時系列）。 */
  foreignRow = false
  private readonly done = new Map<string, Json>()
  private clock = 0
  readonly world: World

  constructor(world: World) {
    this.world = world
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const c: Call = { method: init?.method ?? 'GET', url: String(input), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {} }
      this.calls.push(c)
      const reply = await this.intercept?.(c)
      if (reply === 'lost-before') throw new TypeError('Failed to fetch')
      if (reply === 'lost-after') {
        this.answer(c)
        throw new TypeError('Failed to fetch')
      }
      return reply ?? this.answer(c)
    }))
  }

  find(recordId: string): { o: Original; a: Addendum } | null {
    for (const o of this.world.originals) for (const a of o.addenda) if (a.recordId === recordId) return { o, a }
    return null
  }
  posts(path: RegExp): Call[] {
    return this.calls.filter((c) => c.method !== 'GET' && path.test(c.url))
  }
  /** 一覧（時系列・受付ごと）を読んだ回数。 */
  reads(): number {
    return this.calls.filter((c) => c.method === 'GET' && (c.url.startsWith('/api/record-history/') || /^\/api\/encounters\/[^/]+\/records$/.test(c.url))).length
  }

  private now(): string {
    this.clock++
    return new Date(Date.parse('2026-12-06T01:00:00Z') + this.clock * 60000).toISOString()
  }

  private answer(c: Call): Response {
    const { method, url, body } = c
    if (method === 'GET') {
      if (url.startsWith('/api/record-history/p-1')) return json(this.history(url.includes('includeVoided=true')))
      const enc = /^\/api\/encounters\/([^/?]+)(\/records)?$/.exec(url)
      if (enc !== null) return enc[2] === undefined ? json({ encounterId: enc[1], patientId: 'p-1', serviceDate: '2026-11-20', acceptedAt: '2026-11-20T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: me, visitKind: 'return', status: 'examination_finished' }) : json(this.encounter(enc[1]))
      const v = /^\/api\/records\/([^/]+)\/versions(?:\/([^?]+))?/.exec(url)
      const hit = v === null ? null : this.find(v[1])
      if (v !== null && hit !== null) return this.versions(hit, v[2])
      return new Response('', { status: 404 })
    }
    const w = /^\/api\/records\/([^/]+)\/(addenda|corrections|draft|finalize|discard|void)$/.exec(url)
    if (w === null) return new Response('', { status: 404 })
    if (w[2] === 'addenda') return this.create(w[1], body)
    const hit = this.find(w[1])
    if (hit === null) return new Response('', { status: 404 })
    const { o, a } = hit
    if (body.patientId !== 'p-1' || body.encounterId !== o.encounterId) return problem(409, 'record-context-mismatch')
    const requestId = typeof body.requestId === 'string' ? body.requestId : null
    const before = requestId === null ? undefined : this.done.get(requestId)
    if (before !== undefined) return before.url === url ? json(before.reply) : problem(409, 'request-id-reused')
    const finish = (reply: Json, status = 200) => {
      if (requestId !== null) this.done.set(requestId, { url, reply })
      return json(reply, status)
    }
    if (a.author.staffId !== me.staffId) return problem(403, w[2] === 'corrections' || w[2] === 'void' ? 'not-record-author' : 'not-draft-author')
    const latest = a.versions[a.versions.length - 1] as Version | undefined
    if (w[2] === 'corrections') {
      if (a.voiding !== null) return problem(409, 'record-voided')
      if (a.draft !== null) return problem(409, 'open-draft-exists', { versionNumber: a.draft.versionNumber, author: me.staffId })
      if (latest === undefined) return problem(409, 'record-not-finalized')
      if (latest.versionId !== body.baseVersionId) return problem(409, 'version-not-latest', { latestVersionId: latest.versionId })
      a.attempts = a.ended === 'discarded' ? a.attempts + 1 : 1
      a.draft = { versionNumber: latest.versionNumber + 1, attemptNumber: a.attempts, revision: 1, baseVersionId: latest.versionId, soap: { ...latest.soap }, reason: null, quotations: latest.quotations }
      return finish({ recordId: a.recordId, versionNumber: a.draft.versionNumber, revision: 1 }, 201)
    }
    if (w[2] === 'void') {
      if (typeof body.reason !== 'string' || body.reason.trim() === '') return problem(400, 'void-reason-required')
      if (a.voiding !== null) return problem(409, 'record-already-voided')
      if (a.draft !== null) return problem(409, 'open-draft-exists')
      if (latest?.versionId !== body.versionId) return problem(409, 'version-not-latest')
      a.voiding = { voidedBy: me, voidedAt: this.now(), reason: body.reason }
      return finish({ voidedAt: a.voiding.voidedAt, encounterStatus: 'examination_finished', encounterRecordsAllVoided: false })
    }
    if (a.voiding !== null) return problem(409, 'record-voided')
    if (a.draft === null) return problem(409, a.ended === 'discarded' ? 'draft-discarded' : 'draft-already-finalized')
    if (body.expectedRevision !== a.draft.revision) return problem(409, 'draft-revision-conflict', { revision: a.draft.revision })
    const d = a.draft
    if (w[2] === 'draft') {
      if ('clinicalAt' in body) return problem(400, 'addendum-clinical-at-fixed')
      d.soap = soap({ subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) })
      if (typeof body.correctionReason === 'string') d.reason = body.correctionReason
      d.revision++
      return json({ recordId: a.recordId, revision: d.revision, lastDraftedAt: this.now(), clinicalAtOutsideServiceDate: false, quotations: d.quotations })
    }
    if (w[2] === 'discard') {
      if (typeof body.reason !== 'string' || body.reason.trim() === '') return problem(400, 'discard-reason-required')
      if (body.versionNumber !== d.versionNumber || body.attemptNumber !== d.attemptNumber) return problem(409, 'draft-revision-conflict')
      a.draft = null
      a.ended = 'discarded'
      return json({ recordId: a.recordId, versionNumber: d.versionNumber, discardedAt: this.now() })
    }
    // finalize
    if (Object.values(d.soap).every((x) => x.trim() === '')) return problem(400, 'all-fields-empty')
    if (d.versionNumber >= 2 && (d.reason ?? '').trim() === '') return problem(400, 'correction-reason-required')
    const changed = d.quotations.filter((q) => q.sourceState === 'superseded' || q.sourceState === 'withdrawn')
    if (changed.length > 0) return problem(409, 'quotation-source-changed', { items: changed.map((q) => ({ quotationId: q.quotationId, state: q.sourceState, currentSourceId: null })) })
    const v: Version = { versionId: `${a.recordId}-v${d.versionNumber}`, versionNumber: d.versionNumber, soap: d.soap, reason: d.reason, finalizedAt: this.now(), quotations: d.quotations }
    a.versions = [...a.versions, v]
    a.draft = null
    a.ended = 'finalized'
    return finish({ recordId: a.recordId, versionId: v.versionId, versionNumber: v.versionNumber, finalizedAt: v.finalizedAt, encounterStatus: 'examination_finished' })
  }

  private create(originalId: string, body: Json): Response {
    const o = this.world.originals.find((x) => x.recordId === originalId)
    if (o === undefined) return new Response('', { status: 404 })
    if (body.patientId !== 'p-1' || body.encounterId !== o.encounterId) return problem(409, 'record-context-mismatch')
    const key = String(body.requestId)
    const before = this.done.get(key)
    if (before !== undefined) return json(before.reply)
    if (body.baseVersionId !== `${o.recordId}-v${o.versionNumber}`) return problem(409, 'version-not-latest')
    if (o.addenda.some((a) => a.author.staffId === me.staffId && a.draft !== null && a.versions.length === 0)) return problem(409, 'open-draft-exists')
    const a = newDraft(`a-new-${o.recordId}-${o.addenda.length + 1}`, {})
    a.ofVersion = o.versionNumber
    o.addenda.push(a)
    this.done.set(key, { url: '', reply: { recordId: a.recordId, revision: 1 } })
    return json({ recordId: a.recordId, revision: 1 }, 201)
  }

  private row(a: Addendum): Json {
    const v = a.versions[a.versions.length - 1]
    return {
      recordId: a.recordId, status: 'finalized', writtenByMe: a.author.staffId === me.staffId, versionId: v.versionId, versionNumber: v.versionNumber, author: a.author, finalizedAt: v.finalizedAt, finalizedBy: a.author,
      addendumOfVersionNumber: a.ofVersion, clinicalAt: '2026-12-05T00:50:00Z', ...v.soap, voiding: a.voiding,
    }
  }

  private encounter(encounterId: string): Json {
    const originals = this.world.originals.filter((o) => o.encounterId === encounterId)
    const drafts = originals.flatMap((o) => o.addenda.filter((a) => a.draft !== null).map((a) => ({ o, a, d: a.draft as Draft })))
    return {
      encounterId, patientId: 'p-1',
      finalizedVersions: originals.map((o) => ({
        recordId: o.recordId, versionId: `${o.recordId}-v${o.versionNumber}`, versionNumber: o.versionNumber, author: me, finalizedAt: o.clinicalAt, finalizedBy: me, clinicalAt: o.clinicalAt, lastDraftedAt: o.clinicalAt,
        ...soap({ subjective: o.subjective }), quotations: o.quotations, voiding: null, rewriteOf: null,
        addenda: o.addenda.filter((a) => a.versions.length > 0).map((a) => ({ ...this.row(a), quotations: a.versions[a.versions.length - 1].quotations })),
      })),
      myDrafts: drafts.filter((x) => x.a.author.staffId === me.staffId).map(({ o, a, d }) => ({
        recordId: a.recordId, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, revision: d.revision, clinicalAt: '2026-12-05T00:50:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-05T00:50:00Z',
        ...d.soap, quotations: d.quotations, baseVersionId: d.baseVersionId, correctionReason: d.reason, rewriteOf: null, addendumOf: { recordId: o.recordId, versionNumber: a.ofVersion },
      })),
      otherDrafts: drafts.filter((x) => x.a.author.staffId !== me.staffId).map(({ o, a }) => ({ recordId: a.recordId, author: a.author, addendumOfRecordId: o.recordId })),
    }
  }

  private history(includeVoided: boolean): Json {
    const summary = (q: Json[]) => ({ quotationCount: q.length, quotationSourceChanged: q.some((x) => x.sourceState !== 'current') })
    const records: Json[] = this.world.originals.map((o) => ({
      patientId: 'p-1', recordId: o.recordId, versionId: `${o.recordId}-v${o.versionNumber}`, versionNumber: o.versionNumber, encounterId: o.encounterId, recordType: 'physician_soap', profession: 'physician', status: 'finalized',
      author: me, clinicalAt: o.clinicalAt, finalizedAt: o.clinicalAt, finalizedBy: me, ...soap({ subjective: o.subjective }), voiding: null, rewriteOf: null, ...summary(o.quotations),
      voidedAddendumCount: includeVoided ? 0 : o.addenda.filter((a) => a.voiding !== null).length,
      addenda: [
        ...o.addenda.filter((a) => a.versions.length > 0 && (includeVoided || a.voiding === null)).map((a) => ({ ...this.row(a), ...summary(a.versions[a.versions.length - 1].quotations) })),
        ...o.addenda.filter((a) => a.draft !== null && a.author.staffId === me.staffId).map((a) => {
          const d = a.draft as Draft
          return {
            recordId: a.recordId, status: 'draft', writtenByMe: true, versionId: null, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, revision: d.revision, author: me, finalizedAt: null, finalizedBy: null,
            addendumOfVersionNumber: a.ofVersion, clinicalAt: '2026-12-05T00:50:00Z', ...d.soap, ...summary(d.quotations), correctionReason: d.reason, voiding: null,
          }
        }),
      ],
    }))
    if (this.foreignRow) records.push({ ...records[0], patientId: 'p-2', recordId: 'r-foreign', subjective: '別の患者の訴え', addenda: [] })
    return {
      patientId: 'p-1', truncated: false, otherItems: [], omittedItemTypes: [], records,
      otherDrafts: this.world.originals.flatMap((o) => o.addenda.filter((a) => a.draft !== null && a.author.staffId !== me.staffId).map((a) => ({ patientId: 'p-1', recordId: a.recordId, encounterId: o.encounterId, author: a.author, addendumOfRecordId: o.recordId }))),
    }
  }

  private versions({ a, o }: { a: Addendum; o: Original }, versionId: string | undefined): Response {
    const last = a.versions[a.versions.length - 1]
    const rows = a.versions.map((v) => ({
      versionId: v.versionId, versionNumber: v.versionNumber, status: v !== last ? 'superseded' : a.voiding !== null ? 'voided' : 'current', supersededByVersionId: a.versions[a.versions.indexOf(v) + 1]?.versionId ?? null,
      finalizedAt: v.finalizedAt, finalizedBy: a.author, correctionReason: v.reason, clinicalAt: '2026-12-05T00:50:00Z',
    }))
    if (versionId === undefined) return json({ patientId: 'p-1', recordId: a.recordId, recordType: 'physician_addendum', author: a.author, voiding: a.voiding, addendumOf: { recordId: o.recordId, versionNumber: a.ofVersion }, addenda: [], versions: rows })
    const v = a.versions.find((x) => x.versionId === versionId)
    return v === undefined ? new Response('', { status: 404 }) : json({ patientId: 'p-1', recordId: a.recordId, ...rows[a.versions.indexOf(v)], ...v.soap, quotations: v.quotations })
  }
}

// ---- 画面を開く・探す ----

export type View = { server: Server; dirty: boolean[] }

/** 画面H（過去の記録）を開く。dirty は onDirtyChange に届いた値の並び。 */
export async function openHistory(world: World, options: { canWrite?: boolean } = {}): Promise<View> {
  const server = new Server(world)
  const dirty: boolean[] = []
  render(<HistoryScreen patient={patient} accessReason={null} canWriteAddendum={options.canWrite ?? true} onDirtyChange={(d) => dirty.push(d)} />)
  await screen.findByRole('list', { name: /診療の日時の新しい順/ })
  await settle()
  return { server, dirty }
}

/** 画面X（診察画面）を、受付 e-1 で開く。 */
export async function openExam(world: World): Promise<View> {
  const server = new Server(world)
  const dirty: boolean[] = []
  render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={(d) => dirty.push(d)} registerFlush={() => undefined} />)
  await waitFor(() => expect(document.querySelector('article[data-record-id]')).not.toBeNull())
  await settle()
  return { server, dirty }
}

/** 描き直し・読み直し・その後の効果が落ち着くまで待つ。 */
export async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) await act(async () => { await new Promise((r) => setTimeout(r, 0)) })
}

/** 元の記録のカード（T2）。 */
export const originalCard = (recordId: string): HTMLElement => must(document.querySelector<HTMLElement>(`article[data-record-id="${recordId}"]`), `元の記録 ${recordId} のカード`)
/** 確定した追記のカード（T1）。なければ null。 */
export const finalizedCard = (id: string): HTMLElement | null => document.querySelector<HTMLElement>(`article.addendum:not(.addendum-draft)[data-addendum-record-id="${id}"]`)
/** 追記の下書きのカード（T1）。なければ null。 */
export const draftCard = (id: string): HTMLElement | null => document.querySelector<HTMLElement>(`article.addendum-draft[data-addendum-record-id="${id}"]`)
export function must<T>(value: T | null | undefined, what: string): T {
  if (value === null || value === undefined) throw new Error(`${what}が画面にない`)
  return value
}
export const button = (within_: HTMLElement, name: string | RegExp) => within(within_).getByRole<HTMLButtonElement>('button', { name })
export const noButton = (within_: HTMLElement, name: string | RegExp) => expect(within(within_).queryByRole('button', { name })).toBeNull()
export type Field = 'S' | 'O' | 'A' | 'P'
const fieldNames: Record<Field, RegExp> = { S: /^S（患者の訴え）/, O: /^O（診察・検査で分かったこと）/, A: /^A（評価）/, P: /^P（計画）/ }
export const field = (id: string, f: Field) => within(must(draftCard(id), `追記 ${id} の下書き`)).getByRole<HTMLTextAreaElement>('textbox', { name: fieldNames[f] })
export const reasonOf = (id: string) => within(must(draftCard(id), `追記 ${id} の下書き`)).getByRole<HTMLTextAreaElement>('textbox', { name: /^訂正の理由/ })
export const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
/** ボタンを押し、応答と描き直しが済むまで待つ。押せないボタンは誤りにする（fireEvent は黙って何もしないため）。 */
export async function press(el: HTMLButtonElement): Promise<void> {
  expect(el.disabled || el.getAttribute('aria-disabled') === 'true', `［${el.textContent}］が押せない`).toBe(false)
  el.focus()
  fireEvent.click(el)
  await settle()
}
export const dialog = (name: string | RegExp) => screen.findByRole('dialog', { name })
export const noDialog = () => expect(screen.queryByRole('dialog')).toBeNull()

/** 知らせの文が、この囲みの中に出て、そこにフォーカスがある（UI-6-2・UI-7-6）。 */
export async function noticeWithFocus(getScope: () => HTMLElement, text: string): Promise<void> {
  await waitFor(() => expect(getScope().textContent).toContain(text))
  await waitFor(() => {
    const active = document.activeElement
    expect(active, 'フォーカスが body に落ちた').not.toBe(document.body)
    expect(active !== null && active.tagName !== 'BODY' && getScope().contains(active), 'フォーカスが、押したカードの外にある').toBe(true)
    expect(active?.textContent, 'フォーカスが知らせに移っていない').toContain(text)
  })
}
export async function focusNotOnBody(): Promise<void> {
  await settle()
  expect(document.activeElement).not.toBe(document.body)
}

/** 書き込みの要求が全部、その記録の本当の受付・患者を名指ししていること（HZ-147）。 */
export function expectAllWritesNameTheirOwnRecord(server: Server): void {
  for (const c of server.calls.filter((x) => x.method !== 'GET')) {
    const id = /^\/api\/records\/([^/]+)\//.exec(c.url)?.[1] ?? ''
    const encounterId = server.find(id)?.o.encounterId ?? server.world.originals.find((o) => o.recordId === id)?.encounterId
    expect({ url: c.url, patientId: c.body.patientId, encounterId: c.body.encounterId }).toEqual({ url: c.url, patientId: 'p-1', encounterId })
  }
}

describe('#658 の試験の部品', () => {
  it('偽のサーバーは、別の受付・最新でない版・書き手でない訂正を断り、同じ requestId の送り直しで訂正の下書きを2つ作らない', async () => {
    const server = new Server({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda: [addendum('a-1', { objective: '架空の所見' }), addendum('a-2', { objective: 'x' }, { author: other })] })] })
    const start = async (id: string, over: Json = {}) => {
      const r = await fetch(`/api/records/${id}/corrections`, { method: 'POST', body: JSON.stringify({ requestId: 'q-1', patientId: 'p-1', encounterId: 'e-1', baseVersionId: `${id}-v1`, ...over }) })
      return { status: r.status, type: ((await r.json()) as Json).type }
    }
    expect(await start('a-1', { encounterId: 'e-2' })).toEqual({ status: 409, type: 'urn:zero:problem:record-context-mismatch' })
    expect(await start('a-1', { patientId: 'p-2' })).toEqual({ status: 409, type: 'urn:zero:problem:record-context-mismatch' })
    expect(await start('a-1', { baseVersionId: 'r-1-v1' })).toEqual({ status: 409, type: 'urn:zero:problem:version-not-latest' })
    expect((await start('a-2')).status).toBe(403)
    expect((await start('a-1')).status).toBe(201)
    expect((await start('a-1')).status).toBe(200)
    expect((await start('a-1', { requestId: 'q-2' })).type).toBe('urn:zero:problem:open-draft-exists')
    expect(server.posts(/corrections$/)).toHaveLength(7)
    vi.unstubAllGlobals()
  })
})
