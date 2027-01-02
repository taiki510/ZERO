// 文書の一覧 DO・印刷・交付・訂正・取消の画面（#550 の E2b。docs/specs/documents.md 20.6〜20.10・20.13・20.14）の受入テストの部品。E2a の部品（documentKit.test.tsx）の台帳に、
// 版・印刷・交付・取消・知らせの確かめ・患者の基本情報の版・2つ目の本日の受付・職種を足した偽のサーバー（Counter）と、画面を外から探す補助。実装より先に qa が書いた。架空の患者・職員・値だけを使う。
// 応答の項目名・符号・断る順・職種ごとに落とす項目は、本物の API（DocumentReader.cs・DocumentService.Output.cs・DocumentRules.cs・DocumentPaper.cs・PaperSheet.cs）から写した。
// 名前を testkit.tsx にすると CI の規則が実装のファイルと数えるので、試験のファイルにして、部品自身の試験を最後に置いた。
//
// 設計メモと見本（design/mocks/do-*.html）が決めていないので推測した点（合わせ込みは、このファイルだけで済む）：
// B1 一覧の行は、題の文字のいちばん内側の要素を押すと選べる（行・行の中のボタンのどちらでもよい）。行の範囲は、題から上へ、別の文書の題か見出しを含む手前まで。
// B2 組の見出しは heading。本日の受付の小見出しは heading でなくてよい（文字の順で見る）。
// B3 帯のボタンは、窓（dialog）の外にある、その名前のボタン。渡せない理由・知らせも、窓の外の文字で見る。
// B4 窓は、名前（見本の aria-label）で見分ける：「…を印刷する」「…の交付を記録する」「…の訂正を確定する」。見本のない窓（訂正の開始・取消・破棄）は、「訂正」「取消」「破棄」を含む名前。
// B5 渡し方と渡す受付は、窓の中のラジオボタン（見本 do-handover.html・do-states.html）。
// B6 窓の実行のボタンの名前：［印刷する］［交付を記録する］は見本。訂正の開始・取消・破棄の窓は、［やめる］［閉じる］でない、その言葉を含むボタン。
import { act, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import type { Session } from '../auth/session'
import { acceptedAt, detailOf, encounterDetail, encounterRow, serviceDate } from '../nextVisit/testkit'
import { callOf, Desk, doctorSession, haruko, haruko2, json, NOW, pause, plan, pressable, problem, squeeze, stop, TODAY, versionIdOf } from './documentKit.test'
import type { Call, Cell, Doc, Json, Person, Source } from './documentKit.test'

export * from './documentKit.test'

// ---- 職種（権限の表から、この画面に関わる操作だけ。documents.md 8節） ----

const base = ['patient.basic.read', 'patient.basic.read.view', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'prescription.print', 'prescription.print.view']
const printing = ['document.print', 'document.print.view']
const sessionOf = (role: string, displayName: string, permissions: string[]): Session => ({ userId: `dev-${role}`, tenantCode: 'kakuu-01', displayName, roles: [role], permissions, idleTimeoutSeconds: 600, environment: null })
export const doctor: Session = { ...doctorSession, tenantCode: 'kakuu-01', permissions: [...new Set([...doctorSession.permissions, ...base])] }
export const nurse = sessionOf('nurse', '架空 看子', [...base, 'record.history.read', 'record.history.read.view', ...printing])
export const clerk = sessionOf('clerk', '架空 事務子', [...base, 'billing.operate', ...printing])
/** 文書の権限のない職員。患者は検索から開く。 */
export const dietitian = sessionOf('dietitian', '架空 栄子', ['patient.basic.read', 'patient.basic.read.view', 'record.history.read', 'record.history.read.view'])
export const administrator = sessionOf('administrator', '架空 管理', ['patient.basic.read', 'patient.basic.read.view'])

// ---- 台帳に足すもの ----

type Visit = { encounterId: string; patient: Person; serviceDate: string; acceptedAt: string; departmentName: string; cancelled: boolean }
type Print = { version: number; printNumber: number; printedAt: string; printedByName: string }
type Handover = { version: number; handedAt: string; handedByName: string; methodLabel: string; handoverEncounterId: string | null }
type Finalized = { number: number; finalizedAt: string; reason: string | null; name: string; birthDate: string; cells: Record<string, Cell> }
type Facts = { title: string; versions: Finalized[]; prints: Print[]; handovers: Handover[]; cancelled: { reason: string; at: string; byName: string } | null; acknowledged: string[] }
export type Extra = Partial<Doc> & { title?: string; prints?: Partial<Print>[]; handovers?: Partial<Handover>[] }
export type Block =
  | 'document-cancelled' | 'version-not-latest' | 'correction-in-progress' | 'patient-birth-date-changed' | 'document-source-unreadable' | 'document-source-changed' | 'lab-result-unreviewed' | 'document-notices-unacknowledged'

export const METHODS = [{ methodId: 'm-hand', code: 'counter', label: '窓口で手渡し' }, { methodId: 'm-post', code: 'mail', label: '郵送' }, { methodId: 'm-other', code: 'other', label: 'その他' }]
/** 紙の行にある HTML の形の文字。文字のまま描かれる（DOC-V14）。 */
export const LITERAL = '<b>山田さんの</b>&amp;文'
/** 訂正の下書きにだけある文・訂正の理由・取消の理由（窓口の職員の画面に出ない）。 */
export const SECRET = { draft: '架空の訂正中の下書きの文', reason: '架空の訂正の理由の文', cancel: '架空の取消の理由の文' }
const noticeKey = (n: Json) => `${String(n.fieldKey)}/${String(n.kind)}/${String(n.observedId)}`
const later = (minutes: number) => new Date(Date.parse(NOW) + minutes * 60_000).toISOString().replace('.000', '')

export class Counter extends Desk {
  readonly session: Session
  visits: Visit[] = [
    { encounterId: 'e-1', patient: haruko, serviceDate, acceptedAt, departmentName: '糖尿病内科', cancelled: false },
    { encounterId: 'e-2', patient: haruko2, serviceDate, acceptedAt, departmentName: '糖尿病内科', cancelled: false },
    { encounterId: 'e-old', patient: haruko, serviceDate: '2026-08-27', acceptedAt: '2026-08-27T00:55:00Z', departmentName: '糖尿病内科', cancelled: false },
  ]
  facts = new Map<string, Facts>()
  /** 患者の今の基本情報。直すと版が1つ進む（ID が変わる）。 */
  people: Record<string, { name: string; nameKana: string; birthDate: string; version: number }> = Object.fromEntries([haruko, haruko2].map((p) => [p.patientId, { name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, version: 1 }]))
  methods = METHODS.map((m) => ({ ...m, active: true }))
  /** 文書の読みに、開く理由を求める。 */
  reasonNeeded = false
  /** セッションが切れた（どの口も 401）。 */
  expired = false
  /** サーバーのセッションがロック中（別のタブでロックした場合を含む）。業務の口は 403 を返す。 */
  locked = false
  /** 交付・印刷などの時刻（10:20 から1分ずつ進める）。 */
  private minute = 0

  constructor(session: Session) {
    super()
    this.session = session
  }
  protected tick = () => later(this.minute++)
  protected get physician() {
    return this.session.permissions.includes('document.write.view')
  }
  private get prints() {
    return this.session.permissions.includes('document.print.view')
  }
  /** 同じ患者の本日の2つ目の受付（14:00 内科）。 */
  secondVisit() {
    this.visits.push({ encounterId: 'e-1b', patient: haruko, serviceDate, acceptedAt: '2026-12-12T05:00:00Z', departmentName: '内科', cancelled: false })
  }
  cancelVisit(encounterId: string) {
    this.visits.find((v) => v.encounterId === encounterId)!.cancelled = true
  }
  rename(patientId: string, name: string, nameKana: string) {
    const p = this.people[patientId]!
    Object.assign(p, { name, nameKana, version: p.version + 1 })
  }
  fixBirth(patientId: string, birthDate: string) {
    const p = this.people[patientId]!
    Object.assign(p, { birthDate, version: p.version + 1 })
  }
  demographics = (patientId: string) => (this.people[patientId]!.version === 1 ? `v-${patientId}` : `v-${patientId}-${this.people[patientId]!.version}`)

  /** 文書の事実。初めて触れたときに、台帳の版から作る。 */
  fact(d: Doc): Facts {
    const found = this.facts.get(d.documentId)
    if (found !== undefined) return found
    const now = this.people[d.patient.patientId]!
    const count = d.fixed === null ? (d.status === 'draft' || d.status === 'discarded' ? 0 : d.number) : d.number - 1
    const made: Facts = {
      title: d.kind === 'care_plan' ? '療養計画書' : '診療情報提供書', prints: [], handovers: [], cancelled: null, acknowledged: [],
      versions: Array.from({ length: count }, (_, i) => ({ number: i + 1, finalizedAt: d.finalizedAt ?? d.fixed?.finalizedAt ?? NOW, reason: i === 0 ? null : SECRET.reason, name: now.name, birthDate: now.birthDate, cells: d.fixed?.cells ?? d.cells })),
    }
    this.facts.set(d.documentId, made)
    return made
  }
  titleOf = (d: Doc) => this.fact(d).title
  latest = (d: Doc) => this.fact(d).versions.at(-1)?.number ?? 0
  private handedCount = (d: Doc, n: number) => this.fact(d).handovers.filter((h) => h.version === n).length
  protected visit = (d: Doc) => this.visits.find((v) => v.encounterId === d.encounterId)!

  /** 台帳に文書を足す。 */
  put(d: Doc, more: Omit<Extra, keyof Doc> = {}) {
    this.docs.push(d)
    const f = this.fact(d)
    if (more.title !== undefined) f.title = more.title
    for (const p of more.prints ?? []) f.prints.push({ version: this.latest(d), printNumber: f.prints.length + 1, printedAt: '2026-12-12T01:10:00Z', printedByName: '架空 事務子', ...p })
    for (const h of more.handovers ?? []) f.handovers.push({ version: this.latest(d), handedAt: '2026-12-12T01:12:00Z', handedByName: '架空 事務子', methodLabel: '窓口で手渡し', handoverEncounterId: d.encounterId, ...h })
  }

  // ---- 別の画面・別の職員の操作（この画面には知らせない） ----

  /** 別の画面で医師が訂正を始めた。 */
  correcting(id: string, over: Partial<Doc> = {}) {
    const d = this.find(id)
    this.fact(d)
    Object.assign(d, { status: 'draft', number: this.latest(d) + 1, attempt: d.attempt + 1, revision: 1, fixed: { cells: d.cells, finalizedAt: d.finalizedAt }, cells: { ...d.cells, goal: { text: SECRET.draft } }, correctionReason: null, savedAt: NOW, ...over })
  }
  /** 別の画面で訂正を確定した（1つ新しい版ができる）。 */
  corrected(id: string) {
    this.correcting(id)
    this.settle(this.find(id), SECRET.reason)
  }
  cancelledElsewhere(id: string) {
    const d = this.find(id)
    this.fact(d).cancelled = { reason: SECRET.cancel, at: this.tick(), byName: '架空 三郎' }
    d.status = 'cancelled'
  }
  private settle(d: Doc, reason: string | null) {
    const now = this.people[d.patient.patientId]!
    this.fact(d).versions.push({ number: d.number, finalizedAt: NOW, reason, name: now.name, birthDate: now.birthDate, cells: d.cells })
    Object.assign(d, { status: 'finalized', finalizedAt: NOW, fixed: null, correctionReason: null })
  }

  // ---- 渡せない理由・知らせ・紙（6.7・6.8） ----

  /** 版（指定しなければ今の版）に差し込んだ値の元。 */
  protected used(d: Doc, cells: Record<string, Cell> = this.now(d).cells): Source[] {
    return Object.values(cells).flatMap((c) => this.sources.filter((s) => s.sourceId === c.source))
  }
  protected now = (d: Doc): Doc => this.fixedOf(d)
  /** その版の中身（指定しなければ今の版）の、まだ確かめていない知らせ。 */
  protected unacknowledged = (d: Doc, cells: Record<string, Cell> = this.now(d).cells) => this.notices({ ...this.now(d), cells }).filter((n) => !this.fact(d).acknowledged.includes(noticeKey(n)))
  /** その版の写しを刷った記録（医師だけに返す。この部品の台帳は写しを持たないので空）。 */
  protected copiesOf(_d: Doc, _version: number): Json[] {
    return []
  }
  protected changed = (d: Doc, n = this.latest(d)) => {
    const v = this.fact(d).versions.find((x) => x.number === n)!
    const p = this.people[d.patient.patientId]!
    return [...(v.name === p.name ? [] : ['name']), ...(v.birthDate === p.birthDate ? [] : ['birth_date'])]
  }
  block(d: Doc, n = this.latest(d)): Block | null {
    if (this.fact(d).cancelled !== null) return 'document-cancelled'
    if (n !== this.latest(d)) return 'version-not-latest'
    if (d.fixed !== null) return 'correction-in-progress'
    if (this.changed(d).includes('birth_date')) return 'patient-birth-date-changed'
    const used = this.used(d)
    if (used.some((s) => s.state === 'unknown')) return 'document-source-unreadable'
    if (used.some((s) => s.state !== 'current')) return 'document-source-changed'
    if (used.some((s) => s.linkReviewMissing)) return 'lab-result-unreviewed'
    return this.unacknowledged(d).length > 0 ? 'document-notices-unacknowledged' : null
  }
  attention(d: Doc): boolean | null {
    if (this.latest(d) === 0 || d.fixed !== null || this.fact(d).cancelled !== null) return false
    const used = this.used(d)
    if (used.some((s) => s.state === 'unknown')) return null
    const handed = this.handedCount(d, this.latest(d)) > 0
    return used.some((s) => s.state !== 'current' || s.linkReviewMissing) || this.unacknowledged(d).length > 0 || (!handed && this.changed(d).includes('birth_date'))
  }
  /** 渡す紙。文は、版の欄の文と、HTML の形の文字。確定した時点の氏名・生年月日を持つ。版を指定しなければ、今の版。 */
  paper(d: Doc, issued: { reference: string; mark: string } | null = null, number = this.latest(d)): Json {
    const v = this.fact(d).versions.find((x) => x.number === number)!
    const [y, m, day] = v.birthDate.split('-').map(Number)
    const lines = [...Object.entries(v.cells).filter(([, c]) => (c.text ?? '') !== '').map(([key, c]) => ({ label: key === 'goal' ? '達成の目標' : '記事', text: c.text!, isState: false })), { label: '指導の内容', text: LITERAL, isState: false }]
    return {
      layoutVersion: 1, pageCount: 1,
      pages: [{ title: this.titleOf(d), versionText: `第${v.number}版`, patientNameLines: [v.name], birthDateText: `${y}年${m}月${day}日`, copyText: null, registrationChangeText: null, correctionText: v.number > 1 ? '訂正版' : null, lines, referenceText: issued?.reference ?? null, issuedText: issued?.mark ?? null, pageText: '1枚中1枚目' }],
    }
  }
  /** 文書の番号。本物と同じく、ID の先頭8文字・末尾4文字・何回目の印刷か（DocumentPaper.cs の ReferenceOf）。場面の ID は短いので、先頭と末尾が重なる。 */
  reference = (d: Pick<Doc, 'documentId'>, n: number) => `${d.documentId.slice(0, 8).toUpperCase()}-${d.documentId.slice(-4).toUpperCase()}-${n}`
  /** 印刷の応答。本物と同じく、患者と文書の ID はない（PrintBody）。 */
  printBody = (d: Doc, print: { printId: string; printNumber: number; printedAt: string }, version = this.latest(d)): Json => ({
    ...print, paper: this.paper(d, { reference: this.reference(d, print.printNumber), mark: `出力 2026/12/12〔${d.documentId}-v${version}#${print.printNumber}〕` }, version),
  })

  // ---- 応答 ----

  private top(d: Doc): Json {
    const visit = this.visit(d)
    const f = this.fact(d)
    return {
      ...this.head({ ...d, encounterId: 'e-1' }), title: f.title,
      encounter: { encounterId: visit.encounterId, acceptedAt: visit.acceptedAt, serviceDate: visit.serviceDate, isToday: visit.serviceDate === TODAY, departmentName: visit.departmentName },
      status: f.cancelled !== null ? 'cancelled' : this.latest(d) === 0 ? d.status : d.fixed === null ? 'finalized' : 'correcting', cancelledAt: f.cancelled?.at ?? null, cancelledByName: f.cancelled?.byName ?? null,
      ...(this.physician ? { needsAttention: this.attention(d) } : {}),
    }
  }
  protected one(d: Doc, v: Finalized): Json {
    const f = this.fact(d)
    const last = v.number === this.latest(d)
    const handed = f.handovers.filter((h) => h.version === v.number)
    return {
      versionId: `${d.documentId}-v${v.number}`, versionNumber: v.number, title: f.title, entryDate: d.entryDate, planRound: d.planRound, finalizedAt: v.finalizedAt, finalizedByName: d.author.name, isCurrent: last && f.cancelled === null, handoutBlock: this.block(d, v.number),
      patientDemographicsChanged: this.changed(d, v.number), currentDemographicsVersionId: this.demographics(d.patient.patientId),
      handoverState: handed.length === 0 ? 'not-handed' : f.cancelled !== null ? 'cancelled-after-handover' : last ? 'handed' : 'corrected-after-handover',
      handoutPrints: f.prints.filter((p) => p.version === v.number).map(({ printNumber, printedAt, printedByName }) => ({ printNumber, printedAt, printedByName })),
      handovers: handed.map(({ handedAt, handedByName, methodLabel }) => ({ handedAt, handedByName, methodLabel })),
    }
  }
  protected marks = (d: Doc, v: Finalized): Json => ({
    correctionReason: v.reason, copies: this.copiesOf(d, v.number),
    sources: this.used(d, v.cells).map((s) => ({ fieldKey: Object.entries(v.cells).find(([, c]) => c.source === s.sourceId)?.[0] ?? 'labs', sourceId: s.sourceId, sourceState: s.state, blockedCorrection: s.blocked !== null, linkReviewMissing: s.linkReviewMissing })),
    notices: this.unacknowledged(d, v.cells),
  })
  protected rows = (d: Doc) => [...this.fact(d).versions].reverse().map((v) => ({ ...this.one(d, v), ...(this.physician ? this.marks(d, v) : {}) }))
  protected content = (d: Doc, v: Finalized): Json => ({ ...this.one(d, v), correctionReason: v.reason, copies: this.copiesOf(d, v.number), physicianName: d.author.name, fields: this.fields({ ...d, cells: v.cells }), notices: this.unacknowledged(d, v.cells), acknowledgements: this.fact(d).acknowledged.map((k) => ({ fieldKey: k.split('/')[0], kind: k.split('/')[1], observedId: k.split('/')[2], acknowledgedByName: '架空 一郎', acknowledgedAt: NOW })) })

  override document(d: Doc): Json {
    const f = this.fact(d)
    const v = f.versions.at(-1)
    const draft = super.document({ ...d, encounterId: 'e-1' }).draft as Json | null
    return {
      ...this.top(d), paper: v !== undefined && this.block(d) === null ? this.paper(d) : null,
      draft: draft === null ? null : this.physician && draft.isMine === true ? draft : this.draftHead(d),
      ...(this.physician && f.cancelled !== null ? { cancellationReason: f.cancelled.reason, cancelledVersionId: `${d.documentId}-v${this.latest(d)}` } : {}),
      version: v === undefined ? null : this.physician ? this.content(d, v) : this.one(d, v),
    }
  }
  override counts(patientId: string): Json {
    const mine = this.ofPatient(patientId).filter((d) => d.status !== 'discarded')
    const undelivered = mine.filter((d) => this.latest(d) > 0 && this.fact(d).cancelled === null && this.handedCount(d, this.latest(d)) === 0)
    const drafts = mine.filter((d) => d.status === 'draft')
    const needs = mine.map((d) => this.attention(d))
    return {
      undelivered: undelivered.length, undeliveredPreviousEncounters: undelivered.filter((d) => this.visit(d).serviceDate !== TODAY).length, inProgress: drafts.filter((d) => !undelivered.includes(d)).length,
      ...(this.physician
        ? { needsAttention: needs.includes(null) ? null : needs.filter((n) => n).length, draftsByEncounter: [...new Set(drafts.map((d) => d.encounterId))].map((encounterId) => ({ encounterId, drafts: drafts.filter((d) => d.encounterId === encounterId).length })) }
        : {}),
      ...this.countsOver,
    }
  }
  list = (patientId: string): Json => ({
    patientId, counts: this.counts(patientId), carePlanReview: this.review[patientId] ?? null,
    todayEncounters: this.visits.filter((v) => v.patient.patientId === patientId && v.serviceDate === TODAY && !v.cancelled).map(({ encounterId, acceptedAt: at, departmentName }) => ({ encounterId, acceptedAt: at, departmentName })),
    documents: this.ofPatient(patientId).filter((d) => d.status !== 'discarded').map((d) => ({ ...this.top(d), draft: d.status === 'draft' ? this.draftHead(d) : null, versions: this.rows(d) })),
  })

  // ---- 口 ----

  protected refused(call: Call): Response | null {
    const reason = call.method === 'GET' ? call.params.get('accessReason') : call.body.accessReason
    if (!this.prints) return problem(403, 'permission-denied')
    return this.reasonNeeded && (call.method === 'GET' || call.path.endsWith('/prints')) && reason == null ? problem(403, 'access-reason-required') : null
  }
  protected override read(call: Call): Response {
    if (call.path === '/api/document-handover-methods') return json({ methods: this.methods.filter((m) => m.active).map((m, i) => ({ ...m, displayOrder: i + 1 })) })
    const no = call.path === '/api/document-templates' ? null : this.refused(call)
    if (no !== null) return no
    const patient = /^\/api\/patients\/([^/]+)\/documents$/.exec(call.path)
    if (patient !== null) return json(this.list(patient[1]!))
    const versions = /^\/api\/documents\/([^/]+)\/versions(?:\/([^/]+))?$/.exec(call.path)
    const d = this.docs.find((x) => x.documentId === versions?.[1])
    if (d === undefined) return super.read(call)
    if (call.params.get('patientId') !== d.patient.patientId || call.params.get('encounterId') !== d.encounterId) return problem(409, 'document-context-mismatch')
    if (versions![2] === undefined) return json({ documentId: d.documentId, versions: this.rows(d) })
    const v = this.fact(d).versions.find((x) => `${d.documentId}-v${x.number}` === versions![2])
    return v === undefined || !this.physician ? new Response('', { status: this.physician ? 404 : 403 }) : json(this.content(d, v))
  }

  protected override write(call: Call): Response {
    const b = call.body
    const at = /^\/api\/documents\/([^/]+)\/(prints|handovers|corrections|cancellation|acknowledgements|finalize|draft)$/.exec(call.path)
    const d = this.docs.find((x) => x.documentId === at?.[1])
    if (at === null || d === undefined) return super.write(call)
    const op = at[2]!
    if (!(op === 'prints' || op === 'handovers' ? this.prints : this.physician)) return problem(403, 'permission-denied')
    if (op === 'draft') {
      const saved = super.write(call)
      if (saved.ok) d.correctionReason = (b.correctionReason as string | null) ?? null
      return saved
    }
    if (op === 'finalize') {
      const version = d.number
      const correcting = d.fixed !== null
      const { cells, correctionReason: reason } = d
      if (correcting && b.versionNumber === version && b.expectedRevision === d.revision && (reason ?? '') === '') return problem(400, 'document-incomplete', { fields: ['correctionReason'] })
      const done = super.write(call)
      const f = this.fact(d)
      if (done.ok && f.versions.at(-1)?.number !== d.number) {
        const now = this.people[d.patient.patientId]!
        f.versions.push({ number: version, finalizedAt: NOW, reason, name: now.name, birthDate: now.birthDate, cells })
      }
      return done
    }
    if (typeof b.requestId !== 'string' || typeof b.versionId !== 'string' && op !== 'corrections') return json({ status: 400, errors: {} }, 400)
    if (b.patientId !== d.patient.patientId || b.encounterId !== d.encounterId) return problem(409, 'document-context-mismatch')
    const no = op === 'prints' ? this.refused(call) : null
    if (no !== null) return no
    const f = this.fact(d)
    const key = `${call.path}#${b.requestId}`
    const before = this.done.get(key)
    // 送り直し：印刷は今も渡せるかを確かめ直し、ほかは記録ができていることだけを返す
    if (before !== undefined) return op === 'prints' && this.block(d) !== null ? this.stopped(this.block(d)!) : json(before)
    const reply = (body: Json, status = 201) => {
      this.done.set(key, body)
      return json(body, status)
    }
    const currentId = `${d.documentId}-v${this.latest(d)}`
    if (op === 'prints' || op === 'handovers') {
      if (op === 'prints' && (b.printKind !== 'handout' || b.purpose != null)) return json({ status: 400, errors: {} }, 400)
      const block = this.block(d, Number(String(b.versionId).slice(String(b.versionId).lastIndexOf('v') + 1)))
      if (block !== null) return this.stopped(block)
      if (this.changed(d).includes('name') && b.acknowledgedDemographicsVersionId !== this.demographics(d.patient.patientId)) return problem(409, 'patient-demographics-changed')
      if (op === 'prints') {
        const number = f.prints.length + 1
        const printedAt = this.tick()
        f.prints.push({ version: this.latest(d), printNumber: number, printedAt, printedByName: this.session.displayName })
        return reply(this.printBody(d, { printId: `print-${key}`, printNumber: number, printedAt }))
      }
      const today = this.visits.filter((v) => v.patient.patientId === d.patient.patientId && v.serviceDate === TODAY && !v.cancelled).map((v) => v.encounterId)
      const given = (b.handoverEncounterId as string | null | undefined) ?? null
      if (given !== null && this.visits.find((v) => v.encounterId === given)?.patient.patientId !== d.patient.patientId) return problem(409, 'document-context-mismatch')
      if (given !== null && !today.includes(given)) return problem(409, 'handover-encounter-invalid')
      if (given === null && today.length > 0) return problem(409, 'handover-encounter-required')
      const printed = f.prints.at(-1)?.version ?? null
      if (printed !== this.latest(d) && b.notPrintedAcknowledged !== true) return problem(409, 'version-not-printed', { lastPrintedVersionNumber: printed })
      const method = this.methods.find((m) => m.methodId === b.methodId && m.active)
      if (method === undefined) return problem(409, 'handover-method-unavailable')
      const handedAt = this.tick()
      f.handovers.push({ version: this.latest(d), handedAt, handedByName: this.session.displayName, methodLabel: method.label, handoverEncounterId: given })
      return reply({ handoverId: `handover-${key}`, handedAt })
    }
    if (op === 'acknowledgements') {
      const open = this.unacknowledged(d).map(noticeKey).sort()
      const sent = ((b.acknowledged ?? []) as Json[]).map(noticeKey).sort()
      if (b.versionId !== currentId || JSON.stringify(open) !== JSON.stringify(sent)) return problem(409, 'document-notices-changed')
      f.acknowledged.push(...sent)
      return reply({ versionId: currentId }, 200)
    }
    if (f.cancelled !== null) return problem(409, 'document-cancelled')
    if ((op === 'corrections' ? b.baseVersionId : b.versionId) !== currentId) return problem(409, 'version-not-latest')
    if (d.fixed !== null) return problem(409, 'open-correction-exists')
    if (op === 'corrections') {
      this.correcting(d.documentId, { cells: d.cells })
      return reply({ versionNumber: d.number, attemptNumber: d.attempt, revision: 1 })
    }
    if (typeof b.reason !== 'string' || b.reason.trim() === '' || b.reason.length > 200) return json({ status: 400, errors: { reason: ['x'] } }, 400)
    f.cancelled = { reason: b.reason, at: this.tick(), byName: this.session.displayName }
    d.status = 'cancelled'
    return reply({ documentId: d.documentId, versionId: currentId }, 200)
  }
  protected stopped = (b: Block) => problem(b === 'document-source-unreadable' ? 503 : 409, b)

  /** ログイン・受付・患者・会計連携・処方箋（文書のほかは、今の API の形のまま）。 */
  protected override exam(call: Call): Response {
    const { path, method } = call
    if (path === '/api/auth/session') return json(this.locked ? { locked: true, userId: this.session.userId, tenantCode: this.session.tenantCode } : this.session)
    if (path === '/api/auth/lock') this.locked = true
    if (path === '/api/auth/login') {
      this.locked = false
      return json(this.session)
    }
    if (path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    if (path === '/api/encounters') return json({ serviceDate, serverNow: NOW, items: this.visits.filter((v) => v.serviceDate === TODAY && !v.cancelled).map((v) => encounterRow(v.encounterId, v.patient, { ...this.shown(v.patient), acceptedAt: v.acceptedAt, department: { id: `dep-${v.departmentName}`, code: '01', name: v.departmentName }, status: 'examination_finished' })) })
    if (path === '/api/patients/search') return json({ results: [haruko, haruko2].filter((p) => Number(p.patientNumber) === Number(call.body.patientNumber)).map((p) => ({ ...p, ...this.shown(p) })), truncated: false })
    if (path === '/api/prescription-slips/attention/count') return json({ count: 0 })
    const person = [haruko, haruko2].find((p) => path === `/api/patients/${p.patientId}`)
    if (person !== undefined) {
      const detail = detailOf(person)
      const { version } = this.people[person.patientId]!
      return json({ ...detail, ...this.shown(person), demographicsVersion: { ...detail.demographicsVersion, versionId: this.demographics(person.patientId), version, changeKind: version === 1 ? 'registration' : 'correction' } })
    }
    if (/^\/api\/patients\/[^/]+\/receipt-system-link$/.test(path)) return json({ externalPatientNumber: '12345', linkedAt: '2026-12-01T00:00:00Z', linkedBy: { staffId: 'c-1', displayName: '架空 事務子' }, verification: 'not_verified' })
    const at = /^\/api\/encounters\/([^/]+)(?:\/([a-z-]+))?$/.exec(path)
    const visit = this.visits.find((v) => v.encounterId === at?.[1])
    if (at === null || visit === undefined || method !== 'GET') return super.exam(call)
    const own = { encounterId: visit.encounterId, patientId: visit.patient.patientId }
    if (at[2] === undefined) return json(encounterDetail(visit.encounterId, visit.patient, { serviceDate: visit.serviceDate, acceptedAt: visit.acceptedAt, department: { id: 'dep-1', code: '01', name: visit.departmentName }, status: 'examination_finished' }))
    if (at[2] === 'prescription-slips') return json({ ...own, serviceDate: visit.serviceDate, serviceDateIsToday: true, insurance: { state: 'ok' }, facilityProfile: 'ok', prescriptions: [] })
    if (at[2] === 'settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
    if (at[2] === 'billing-submissions') return json({ state: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null, submissionId: null, lastAttempt: null, externalVisitRef: null, serverNow: NOW }, attempts: [] })
    return super.exam(call)
  }
  private shown = (p: Person) => {
    const { name, nameKana, birthDate } = this.people[p.patientId]!
    return { name, nameKana, birthDate }
  }

  /** 失効したら、どの口も 401。ロック中は、本物と同じく本文のない 403（断った要求も数える）。 */
  readonly guarded = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    if (this.expired) return new Response('', { status: 401 })
    if (this.locked && !String(input).includes('/api/auth/')) {
      this.calls.push(callOf(input, init))
      return new Response('', { status: 403 })
    }
    return this.fetch(input, init)
  }
}

// ---- 台帳の文書 ----

/** 確定した療養計画書（本日 09:55 の受付。未交付・まだ刷っていない）。目標の文は文書ごとに違う。 */
export const fixedPlan = (id: string, over: Partial<Doc> = {}): Doc => plan(id, { status: 'finalized', finalizedAt: NOW, cells: { main_disease: { selected: ['diabetes'] }, goal: { text: `目標の文〔${id}〕` } }, ...over })
/** 差し込んだ HbA1c（採取 2026/11/20）と体重のある文書。 */
export const withValues = (id: string, over: Partial<Doc> = {}): Doc => {
  const d = fixedPlan(id, over)
  return { ...d, cells: { ...d.cells, weight: { value: '58.4', source: 'w-today' }, hba1c: { value: '7.4', source: 'a-nov' } } }
}
export const other = { id: 'd-3', name: '架空 三郎' }
export const OLD = { encounterId: 'e-old', entryDate: '2026-08-27', finalizedAt: '2026-08-27T02:00:00Z', savedAt: '2026-08-27T01:50:00Z' }
export const sourceOf = (c: Counter, id: string) => c.sources.find((s) => s.sourceId === id)!

// ---- 要求の見分け ----

const post = (op: string) => (c: Call) => c.method === 'POST' && new RegExp(`^/api/documents/[^/]+/${op}$`).test(c.path)
export const printPost = post('prints')
export const handoverPost = post('handovers')
export const correctionPost = post('corrections')
export const cancelPost = post('cancellation')
export const acknowledgePost = post('acknowledgements')
export const patientRead = (c: Call) => c.method === 'GET' && c.path === '/api/patients/p-1'
export const methodsRead = (c: Call) => c.method === 'GET' && c.path === '/api/document-handover-methods'

// ---- 画面を出す ----

/** 印刷の画面を開いた時点の、置かれていた紙（版の ID#何回目）と、処方箋・記録の版の印刷用の要素の中身。 */
export let printed: { papers: string[]; others: string }[] = []
/** いまページのどこかに置かれている、刷った紙（出力日時の入った紙）。画面に出している紙の中身（出力日時がない）は数えない。 */
export const papersOnPage = () => [...new Set([...(document.body.textContent ?? '').matchAll(/出力 [^〔]*〔([^〕]+)〕/g)].map((m) => m[1]!))]
/** 出力日時の入った紙を置いている要素。 */
export const paperElement = () => [...document.querySelectorAll<HTMLElement>('body *')].filter((e) => /出力 [^〔]*〔/.test(e.textContent ?? '')).at(-1) ?? null

export function open(docs: Doc[], session: Session, prepare: (c: Counter) => void = () => undefined, make: (s: Session) => Counter = (s) => new Counter(s)): Counter {
  configure({ asyncUtilTimeout: 5000 })
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(NOW) })
  const desk = make(session)
  for (const d of docs) desk.put(d)
  prepare(desk)
  printed = []
  vi.stubGlobal('fetch', vi.fn(desk.guarded))
  vi.stubGlobal('print', vi.fn(() => {
    printed.push({ papers: papersOnPage(), others: ['slip-print', 'record-print'].map((id) => document.getElementById(id)?.textContent ?? '').join('') })
  }))
  // index.html の、処方箋と記録の版の印刷用の要素（#root の外）。文書用の要素の名前は決めない（なければ実装が作る）
  for (const id of ['slip-print', 'record-print', 'document-print']) {
    const area = document.createElement('div')
    area.id = id
    document.body.append(area)
  }
  render(<App />)
  return desk
}
export function close(): void {
  stop()
  document.body.replaceChildren()
}
export const afterPrint = async () => {
  await act(async () => { window.dispatchEvent(new Event('afterprint')) })
  await pause()
}

// ---- 画面へ行く ----

export const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const documentsItem = () => within(nav()).queryAllByRole('button').find((b) => squeeze(b.textContent).startsWith('文書')) ?? null
export const documentsLabel = () => squeeze(documentsItem()?.textContent)
/** 受付一覧の、その時刻の行を選んで開く。氏名は場面の中で変わる（改姓）ので、患者IDで探す。 */
async function openRow(p: Person, time: string, button: string): Promise<void> {
  fireEvent.click(within(await screen.findByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  const row = await waitFor(() => {
    const found = screen.getAllByRole('row').find((r) => r.textContent!.includes(p.patientNumber.padStart(7, '0')) && r.textContent!.includes(time))
    expect(found, `受付一覧に ${time} の行がない`).toBeDefined()
    return found!
  })
  fireEvent.click(row)
  fireEvent.click(await within(screen.getByRole('region', { name: '選んだ行の操作' })).findByRole('button', { name: button }))
}
export async function openBilling(p: Person = haruko, time = '09:55'): Promise<void> {
  await openRow(p, time, '会計連携を開く')
  await screen.findByRole('region', { name: /2\. 来院/ })
}
/** 会計連携から、左の列の「文書」を開く。 */
export async function openDocuments(p: Person = haruko, time = '09:55'): Promise<void> {
  await openBilling(p, time)
  await enterDocuments()
}
export async function enterDocuments(): Promise<void> {
  await waitFor(() => expect(documentsItem(), '左の列に「文書」がない').not.toBeNull())
  fireEvent.click(documentsItem()!)
  await waitFor(() => expect(screen.queryByRole('region', { name: 'この患者の文書' }), '文書の一覧（DO）が開かない').not.toBeNull())
}
export async function openBySearch(p: Person): Promise<void> {
  fireEvent.click(within(await screen.findByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: p.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${p.patientNumber.padStart(7, '0')}`) }), { key: 'Enter' })
  await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(p.patientNumber))
}

// ---- 一覧と選んだ文書 ----

export const listPane = () => screen.getByRole('region', { name: 'この患者の文書' })
export const detailPane = () => screen.getByRole('region', { name: '選んだ文書' })
export const listText = () => squeeze(listPane().textContent)
export const detailText = () => squeeze(detailPane().textContent)
/** 窓の外の、本体の文字（帯・知らせを含む）。 */
export const mainText = () => squeeze(screen.getByRole('main').textContent)
let titles: string[] = []
/** 行の範囲を見分けるための、場面の文書の題（B1）。 */
export const know = (c: Counter) => { titles = c.docs.map((d) => squeeze(c.titleOf(d))) }
const leafOf = (title: string) => {
  const t = squeeze(title)
  // 文書の行の中だけを見る。一覧の先頭の「療養計画書の直前の交付」は、行の題と同じ文字を含む
  const found = [...listPane().querySelectorAll<HTMLElement>('[data-document] *')].filter((e) => squeeze(e.textContent).includes(t))
  return found.find((e) => ![...e.children].some((c) => squeeze(c.textContent).includes(t))) ?? null
}
export function itemOf(title: string): HTMLElement {
  let at = leafOf(title)
  if (at === null) throw new Error(`一覧に「${title}」がない`)
  const mixed = (e: HTMLElement) => e.querySelector('h1, h2, h3, h4, [role="heading"]') !== null || titles.some((t) => t !== squeeze(title) && squeeze(e.textContent).includes(t))
  while (at.parentElement !== null && at.parentElement !== listPane() && !mixed(at.parentElement)) at = at.parentElement
  return at
}
export const itemText = (title: string) => squeeze(itemOf(title).textContent)
/** その文書が入っている組の見出し。 */
export function groupOf(title: string): string {
  const leaf = leafOf(title)
  if (leaf === null) throw new Error(`一覧に「${title}」がない`)
  const before = within(listPane()).getAllByRole('heading').filter((h) => (h.compareDocumentPosition(leaf) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0 && !titles.some((t) => squeeze(h.textContent).includes(t)))
  return squeeze(before.at(-1)?.textContent)
}
/** 一覧の文字のうち、from から to の手前まで。 */
export const between = (from: string, to?: string) => {
  const t = listText()
  const start = t.indexOf(squeeze(from))
  if (start < 0) throw new Error(`一覧に「${from}」がない`)
  const end = to === undefined ? -1 : t.indexOf(squeeze(to), start + 1)
  return t.slice(start, end < 0 ? undefined : end)
}
export async function select(title: string): Promise<void> {
  await waitFor(() => expect(leafOf(title), `一覧に「${title}」がない`).not.toBeNull())
  fireEvent.click(leafOf(title)!)
  await waitFor(() => expect(detailText(), `「${title}」を選んでも右に出ない`).toContain(squeeze(title)))
  await pause()
}
/** DO を開き、その文書を選ぶ。 */
export async function openSelected(c: Counter, title: string, p: Person = haruko): Promise<void> {
  know(c)
  await openDocuments(p)
  await select(title)
}
export const PRINT = '内容を確かめて印刷する'
export const HANDOVER = '交付を記録する'
/** 窓の外のボタン（帯・知らせ・行）。 */
export const button = (name: string | RegExp) => screen.queryAllByRole('button', { name }).find((b) => b.closest('[role="dialog"]') === null) ?? null
export const pushBar = async (name: string | RegExp) => {
  await waitFor(() => expect(pressable(button(name)), `［${String(name)}］を押せない`).toBe(true))
  fireEvent.click(button(name)!)
}
/** 渡せない：2つのボタンが押せず、窓の外に理由が出ている。 */
export async function expectStopped(...reasons: string[]): Promise<void> {
  for (const r of reasons) await waitFor(() => expect(mainText()).toContain(squeeze(r)))
  for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), `渡せないのに［${name}］を押せる`).toBe(false)
}

// ---- 窓 ----

const nameOf = (d: HTMLElement) => squeeze(`${d.getAttribute('aria-label') ?? ''}${(d.getAttribute('aria-labelledby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent ?? '').join('')}${d.querySelector('h1, h2, h3')?.textContent ?? ''}`)
export const win = (name: RegExp) => screen.queryAllByRole('dialog').find((d) => name.test(nameOf(d))) ?? null
export const printWin = () => win(/を印刷する/)
export const handoverWin = () => win(/の交付を記録する/)
export const textOf = (d: HTMLElement | null) => squeeze(d?.textContent)
export const checks = (d: HTMLElement | null) => (d === null ? [] : within(d).queryAllByRole<HTMLInputElement>('checkbox'))
export const inWin = (d: HTMLElement | null, name: string | RegExp) => (d === null ? null : within(d).queryByRole('button', { name }))
export async function openWin(name: string | RegExp, find: () => HTMLElement | null): Promise<HTMLElement> {
  await pushBar(name)
  await waitFor(() => expect(find(), `［${String(name)}］で窓が開かない`).not.toBeNull())
  await pause()
  return find()!
}
export const openPrint = () => openWin(PRINT, printWin)
export const openHandover = () => openWin(HANDOVER, handoverWin)
export const runPrint = () => inWin(printWin(), '印刷する')
export const runHandover = () => inWin(handoverWin(), HANDOVER)
export async function tap(b: HTMLElement | null, what = '実行のボタン'): Promise<void> {
  expect(pressable(b), `${what}を押せない`).toBe(true)
  fireEvent.click(b!)
  await pause()
}
/** 印刷の窓で刷り、印刷の画面を閉じて、交付の窓に替わるまで。 */
export async function printThrough(): Promise<HTMLElement> {
  await openPrint()
  await tap(runPrint(), '［印刷する］')
  await waitFor(() => expect(printed.length, '印刷の画面が開かない').toBeGreaterThan(0))
  await afterPrint()
  await waitFor(() => expect(handoverWin(), '印刷の後、交付の窓に替わらない').not.toBeNull())
  // 窓の中身を作る前の読み直しと、渡し方の読みが終わるまで待つ（この後に場面を変える試験が、読みの途中に割り込まないように）
  await waitFor(() => expect(within(handoverWin()!).queryAllByRole('radio').length, '渡し方が出ない').toBeGreaterThan(0))
  await pause()
  return handoverWin()!
}
export const choose = (d: HTMLElement | null, label: string | RegExp) => fireEvent.click(within(d!).getByRole('radio', { name: typeof label === 'string' ? new RegExp(`^\\s*${label}`) : label }))
export const chosen = (d: HTMLElement | null) => within(d!).queryAllByRole<HTMLInputElement>('radio').filter((r) => r.checked)
export async function record(method = '窓口で手渡し'): Promise<void> {
  choose(handoverWin(), method)
  await tap(runHandover(), '［交付を記録する］')
}
/** 窓を閉じる（［やめる］［閉じる］［まだ渡さない（閉じる）］）。 */
export async function shut(d: HTMLElement | null): Promise<void> {
  fireEvent.click(within(d!).getAllByRole('button', { name: /^(やめる|閉じる|まだ渡さない（閉じる）)$/ })[0]!)
  await pause()
}
/** その文の近くの、その名前のボタン（文とボタンを両方含む、いちばん内側の要素から探す）。 */
export function near(text: string, name: string | RegExp): HTMLElement | null {
  const t = squeeze(text)
  let at = [...document.body.querySelectorAll<HTMLElement>('*')].filter((e) => squeeze(e.textContent).includes(t)).findLast((e) => ![...e.children].some((c) => squeeze(c.textContent).includes(t))) ?? null
  while (at !== null && at !== document.body) {
    const found = within(at).queryAllByRole('button', { name })
    if (found.length > 0) return found[0]!
    at = at.parentElement
  }
  return null
}
export const reasonDialog = () => win(/この患者を開く理由/)
export async function giveReason(): Promise<void> {
  await waitFor(() => expect(reasonDialog(), '開く理由の窓が出ない').not.toBeNull())
  fireEvent.click(within(reasonDialog()!).getByRole('radio', { name: '文書の作成' }))
  fireEvent.click(within(reasonDialog()!).getByRole('button', { name: '開く' }))
}
export const REASON = 'document_preparation'
export const sessionAsked = (c: Counter) => c.of((x) => x.path === '/api/auth/session').length
export const lastSent = (c: Counter, match: (x: Call) => boolean) => c.of(match).at(-1)!.body
export const NO_HAND = '紙が手元にあれば、渡さないでください。'
export const HANDED = '交付を記録しました'
export const ALREADY = '交付は記録されています'

// ---- 部品自身の試験 ----

afterEach(close)

describe('#550 E2b 受入テストの部品（偽のサーバー）', () => {
  const ask = async (c: Counter, method: string, path: string, body?: Json) => {
    const r = await c.fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
    return { status: r.status, body: (await r.json()) as Json }
  }
  const code = (r: { status: number; body: Json }) => [r.status, String(r.body.type).replace('urn:zero:problem:', '')]

  it('印刷・交付・訂正・取消は本物と同じ順に断り、件数・交付の状態・渡せない理由が台帳から決まる', async () => {
    const c = new Counter(doctor)
    c.put(withValues('doc-1'))
    c.secondVisit()
    const own = { patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1' }
    const send = (op: string, requestId: string, over: Json = {}) => ask(c, 'POST', `/api/documents/doc-1/${op}`, { ...own, requestId, ...(op === 'prints' ? { printKind: 'handout' } : {}), ...over })
    expect(c.counts('p-1')).toMatchObject({ undelivered: 1, undeliveredPreviousEncounters: 0, inProgress: 0, needsAttention: 0 })
    expect(code(await send('prints', 'a', { patientId: 'p-2' }))).toEqual([409, 'document-context-mismatch'])
    c.rename('p-1', '仮名 春子', 'カメイ ハルコ')
    expect(code(await send('prints', 'a'))).toEqual([409, 'patient-demographics-changed'])
    const ok = await send('prints', 'a', { acknowledgedDemographicsVersionId: 'v-p-1-2' })
    expect([ok.status, ok.body.printNumber]).toEqual([201, 1])
    expect(JSON.stringify(ok.body.paper)).toContain('架空 春子')
    const hand = { methodId: 'm-hand', acknowledgedDemographicsVersionId: 'v-p-1-2' }
    expect(code(await send('handovers', 'b', { ...hand, handoverEncounterId: 'e-2' }))).toEqual([409, 'document-context-mismatch'])
    expect(code(await send('handovers', 'b', { ...hand, handoverEncounterId: 'e-old' }))).toEqual([409, 'handover-encounter-invalid'])
    expect(code(await send('handovers', 'b', { ...hand, handoverEncounterId: null }))).toEqual([409, 'handover-encounter-required'])
    expect(code(await send('handovers', 'b', { ...hand, methodId: 'm-9', handoverEncounterId: 'e-1b' }))).toEqual([409, 'handover-method-unavailable'])
    const handed = await send('handovers', 'c', { ...hand, handoverEncounterId: 'e-1b' })
    sourceOf(c, 'a-nov').state = 'unlinked'
    expect(await send('handovers', 'c', { ...hand, handoverEncounterId: 'e-1b' })).toEqual({ ...handed, status: 200 })
    expect(code(await send('prints', 'a', { acknowledgedDemographicsVersionId: 'v-p-1-2' }))).toEqual([409, 'document-source-changed'])
    expect(c.counts('p-1')).toMatchObject({ undelivered: 0, needsAttention: 1 })
    expect((await send('corrections', 'd', { baseVersionId: 'doc-1-v1' })).body).toEqual({ versionNumber: 2, attemptNumber: 2, revision: 1 })
    expect(code(await send('cancellation', 'e', { reason: '架空の理由' }))).toEqual([409, 'open-correction-exists'])
    expect(c.counts('p-1')).toMatchObject({ undelivered: 0, inProgress: 1, needsAttention: 0 })
    expect(c.document(c.find('doc-1'))).toMatchObject({ status: 'correcting', paper: null, version: { handoutBlock: 'correction-in-progress', handoverState: 'handed' } })
  })

  it('医師でない職員の応答には、下書きの中身・欄の名前と値・理由・印・渡せない版の紙が入らない', () => {
    const c = new Counter(clerk)
    c.put(withValues('doc-1'))
    c.put(withValues('doc-2'))
    c.correcting('doc-1')
    c.cancelledElsewhere('doc-2')
    sourceOf(c, 'a-nov').state = 'unlinked'
    const all = JSON.stringify([c.list('p-1'), ...c.docs.map((d) => c.document(d))])
    for (const hidden of [SECRET.draft, SECRET.reason, SECRET.cancel, 'HbA1c', 'unlinked', 'needsAttention', '目標の文']) expect(all, hidden).not.toContain(hidden)
    expect(versionIdOf(c.find('doc-1'))).toBe('doc-1-v1')
  })

  it('印刷の応答は、本物と同じく患者と文書の ID を持たず、文書の番号は ID の先頭8文字・末尾4文字・印刷の番号', async () => {
    const c = new Counter(clerk)
    expect(c.reference({ documentId: '7c21a0d4-1111-7222-8333-444455555e0b' }, 1)).toBe('7C21A0D4-5E0B-1')
    c.put(withValues('doc-1'))
    c.corrected('doc-1')
    const made = await ask(c, 'POST', '/api/documents/doc-1/prints', { patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v2', requestId: 'a', printKind: 'handout' })
    expect(Object.keys(made.body).sort()).toEqual(['paper', 'printId', 'printNumber', 'printedAt'])
    const page = (body: Json) => (body.paper as { pages: Json[] }).pages[0]!
    expect(page(made.body)).toMatchObject({ versionText: '第2版', correctionText: '訂正版', referenceText: 'DOC-1-OC-1-1' })
    expect(page(c.printBody(c.find('doc-1'), { printId: 'x', printNumber: 1, printedAt: NOW }, 1))).toMatchObject({ versionText: '第1版', correctionText: null })
  })

  it('改姓した患者も、受付一覧から患者IDで見つけて開ける', async () => {
    open([], clerk, (c) => c.rename('p-1', '仮名 春子', 'カメイ ハルコ'))
    await openBilling()
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('仮名 春子')
  })

  it('医師・看護師・医事職員は受付一覧から会計連携を、管理栄養士・管理者は検索から患者を開ける', async () => {
    for (const session of [doctor, nurse, clerk, dietitian, administrator]) {
      open([], session, (c) => c.secondVisit())
      if (session === dietitian || session === administrator) await openBySearch(haruko)
      else await openBilling(haruko, '14:00')
      expect(screen.getByRole('region', { name: '開いている患者' }).textContent, session.roles[0]).toContain('架空 春子')
      close()
    }
  })
})
