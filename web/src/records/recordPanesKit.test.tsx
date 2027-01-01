// #821 (3)（リスクA）の受入テストの部品（実装前。テスト担当が、実装より先に、実装者とは独立に書いた）：診察画面の記録の偽のサーバーと、画面の操作。
// サーバーは状態を持ち、記録の作成・保存・確定・訂正・取消・破棄・版の一覧を、RecordsEndpoints.cs の決まりの順で答える
// （確定は、同じ requestId で確定した版があれば、下書きの判定より先にその版を返す。保存は revision が違えば 409）。
// 患者・受付が開いている記録と違う書き込みは 409 record-context-mismatch にし、crossed に残す。
// 架空の患者・架空の値だけを使う。末尾の試験（偽のサーバー自身の確かめ）は、直接流すときだけ動く。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { PermissionContext } from '../auth/permissions'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { ExamScreen } from './ExamScreen'

export type Json = Record<string, unknown>
export const names = ['subjective', 'objective', 'assessment', 'plan'] as const
export type Name = (typeof names)[number]
export type Soap = Record<Name, string>
export type Enc = 'e-1' | 'e-2'
export type Draft = { versionNumber: number; attemptNumber: number; revision: number; clinicalAt: string; lastDraftedAt: string; soap: Soap; reason: string; quotations: Json[]; rewriteOf: Json | null }
export type Ver = { versionId: string; versionNumber: number; soap: Soap; reason: string | null; clinicalAt: string; quotations: Json[]; requestId: string | null }
export type Rec = { id: string; enc: Enc; versions: Ver[]; voiding: Json | null; draft: Draft | null; attempts: number }

export const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
export const nurse = { staffId: 'n-1', displayName: '架空 看子' }
/** 同じ氏名・同じ読みで、患者IDと生年月日だけが違う2人。 */
export const people = {
  'e-1': { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail,
  'e-2': { patientId: 'p-2', patientNumber: '12357', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' } as unknown as PatientDetail,
}
export const numberOf = (e: Enc) => String(people[e].patientNumber).padStart(7, '0')
/** 日本時間の 2026/12/12 の時刻。 */
export const at = (time: string) => new Date(`2026-12-12T${time}:00+09:00`).toISOString()
export const acceptedAt = at('09:55')
export const finalizedAt = at('10:41')
export const blank: Soap = { subjective: '', objective: '', assessment: '', plan: '' }
export const soapOf = (n: string): Soap => ({ subjective: `${n}の訴え`, objective: `${n}の所見`, assessment: `${n}の評価`, plan: `${n}の計画` })
export const labels: Record<Name, RegExp> = { subjective: /^S（/, objective: /^O（/, assessment: /^A（/, plan: /^P（/ }

export const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

// ---- 予診と引用 ----

const items: Record<string, [string, string]> = { systolic_bp: ['血圧（上）', 'mm[Hg]'], diastolic_bp: ['血圧（下）', 'mm[Hg]'], body_weight: ['体重', 'kg'], pulse_rate: ['脈拍', '/min'] }
export const preinterview = (id: string, time: string, values: Record<string, string>, interview: string | null = null, over: Json = {}): Json => ({
  preinterviewId: id, versionId: `${id}-v1`, versionNumber: 1, measuredAt: at(time), recordedAt: at(time), recordedBy: nurse, profession: 'nurse', interview, withheld: false, voiding: null,
  measurements: Object.entries(values).map(([kind, value]) => ({ measurementId: `${id}-${kind}`, itemId: `i-${kind}`, itemName: items[kind]![0], value, unit: items[kind]![1], standardKind: kind, sameEncounter: true, quoted: false })),
  ...over,
})
/** 記録の下書きに残っている引用（予診の体重）。 */
export const weightQuote = (over: Json = {}): Json => ({
  quotationId: 'q-1', section: 'objective', position: 1, sourceKind: 'preinterview_measurement', sourceId: 'pi-1-body_weight', itemName: '体重', value: '64.2', unit: 'kg', standardKind: 'body_weight', measuredAt: at('09:58'),
  collectedOn: null, recordedBy: nurse, sourceName: null, reportId: null, linkNo: null, preinterviewId: 'pi-1', preinterviewVersionId: 'pi-1-v1', preinterviewEncounterId: 'e-1', sameEncounter: true, quotedAt: at('10:05'),
  sourceState: 'current', blockedCorrection: false, currentSourceId: null, ...over,
})

// ---- 偽のサーバー ----

type Special = { answer?: () => Response; wrote?: boolean; wait?: Promise<void> }
export type Kind = 'put' | 'create' | 'finalize' | 'correct' | 'void' | 'discard' | 'start'
export type Sent = { kind: Kind; recordId: string | null; enc: Enc | null; body: Json }

export const draftOf = (soap: Soap, over: Partial<Draft> = {}): Draft => ({
  versionNumber: 1, attemptNumber: 1, revision: 3, clinicalAt: acceptedAt, lastDraftedAt: at('10:12'), soap, reason: '', quotations: [], rewriteOf: null, ...over,
})
export const verOf = (id: string, n: number, soap: Soap, over: Partial<Ver> = {}): Ver => ({ versionId: `${id}-v${n}`, versionNumber: n, soap, reason: n === 1 ? null : `架空の理由${n}`, clinicalAt: acceptedAt, quotations: [], requestId: null, ...over })
export const recOf = (id: string, over: Partial<Rec> = {}): Rec => ({ id, enc: 'e-1', versions: [], voiding: null, draft: null, attempts: 1, ...over })

export function serve(init: { records?: Rec[]; status?: string; preinterviews?: Partial<Record<Enc, Json[]>>; preinterviewPatient?: string } = {}) {
  const state = { records: init.records ?? [], status: { 'e-1': init.status ?? 'in_examination', 'e-2': 'in_examination' } as Record<Enc, string>, preinterviews: init.preinterviews ?? {} }
  const sent: Sent[] = []
  /** 患者・受付の組が、書き込む先の受付と違った要求。 */
  const crossed: Sent[] = []
  const plans: Partial<Record<Kind, Special[]>> = {}
  const createdBy = new Map<string, Rec>()
  let next = 1
  const find = (id: string) => state.records.find((r) => r.id === id)
  const latest = (r: Rec) => r.versions[r.versions.length - 1]
  const draftJson = (r: Rec): Json => {
    const d = r.draft!
    return {
      recordId: r.id, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, revision: d.revision, clinicalAt: d.clinicalAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: d.lastDraftedAt, ...d.soap, quotations: d.quotations,
      baseVersionId: d.versionNumber > 1 ? latest(r)!.versionId : null, correctionReason: d.versionNumber > 1 ? d.reason : null, rewriteOf: d.rewriteOf,
    }
  }
  const verJson = (r: Rec, v: Ver): Json => ({
    recordId: r.id, versionId: v.versionId, versionNumber: v.versionNumber, author: doctor, finalizedAt, finalizedBy: doctor, clinicalAt: v.clinicalAt, lastDraftedAt: at('10:35'), ...v.soap, voiding: r.voiding, rewriteOf: null,
    quotations: v.quotations, addenda: [], correctionReason: v.reason, status: r.voiding !== null ? 'voided' : v === latest(r) ? 'current' : 'superseded', supersededByVersionId: null,
  })
  const conflict = (d: Draft) => problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: d.lastDraftedAt })
  const same = (d: Draft, body: Json) => body.versionNumber === d.versionNumber && body.attemptNumber === d.attemptNumber && body.expectedRevision === d.revision

  const work = (s: Sent): Response => {
    const { kind, body } = s
    const enc = s.enc!
    if (body.patientId !== people[enc].patientId || (body.encounterId !== undefined && body.encounterId !== enc)) {
      crossed.push(s)
      return problem(409, 'record-context-mismatch')
    }
    if (kind === 'start') {
      if (state.status[enc] === 'accepted' || state.status[enc] === 'pre_examined') state.status[enc] = 'in_examination'
      return reply({ status: state.status[enc], startedNow: true, startedBy: doctor, startedAt: at('10:01') })
    }
    if (kind === 'create') {
      const again = createdBy.get(String(body.requestId))
      if (again !== undefined) return reply({ recordId: again.id, revision: again.draft?.revision ?? 1 })
      const open = state.records.find((r) => r.enc === enc && r.draft !== null)
      if (open !== undefined) return problem(409, 'open-draft-exists', { recordId: open.id })
      const made = recOf(`r-new-${next++}`, { enc, draft: draftOf(blank, { revision: 1 }) })
      state.records.push(made)
      createdBy.set(String(body.requestId), made)
      return reply({ recordId: made.id, revision: 1 }, 201)
    }
    const r = find(s.recordId!)!
    if (kind === 'finalize') {
      const done = r.versions.find((v) => v.requestId !== null && v.requestId === body.requestId)
      const answer = (v: Ver) => reply({ recordId: r.id, versionId: v.versionId, versionNumber: v.versionNumber, finalizedAt, encounterStatus: state.status[enc] })
      if (done !== undefined) return answer(done)
      if (r.draft === null) return problem(409, 'draft-already-finalized')
      if (!same(r.draft, body)) return conflict(r.draft)
      const d = r.draft
      r.versions.push({ versionId: `${r.id}-v${d.versionNumber}`, versionNumber: d.versionNumber, soap: { ...d.soap }, reason: d.versionNumber > 1 ? d.reason : null, clinicalAt: d.clinicalAt, quotations: d.quotations, requestId: String(body.requestId) })
      r.draft = null
      state.status[enc] = 'examination_finished'
      return answer(latest(r)!)
    }
    if (kind === 'correct') {
      if (r.voiding !== null) return problem(409, 'record-voided')
      if (r.draft !== null) return problem(409, 'open-draft-exists', { recordId: r.id })
      const base = latest(r)!
      if (base.versionId !== body.baseVersionId) return problem(409, 'version-not-latest')
      r.attempts++
      r.draft = draftOf({ ...base.soap }, { versionNumber: base.versionNumber + 1, attemptNumber: r.attempts, revision: 1, quotations: base.quotations })
      return reply({ versionNumber: r.draft.versionNumber, attemptNumber: r.attempts, revision: 1 }, 201)
    }
    if (kind === 'void') {
      if (r.voiding !== null) return problem(409, 'record-already-voided')
      if (latest(r)!.versionId !== body.versionId) return problem(409, 'version-not-latest')
      r.voiding = { voidedBy: doctor, voidedAt: at('10:50'), reason: body.reason }
      return reply({ recordId: r.id, versionId: body.versionId, voidedAt: at('10:50'), encounterRecordsAllVoided: false, encounterStatus: state.status[enc] })
    }
    if (r.draft === null) return problem(409, r.versions.length > 0 ? 'draft-already-finalized' : 'draft-discarded')
    if (!same(r.draft, body)) return conflict(r.draft)
    if (kind === 'discard') {
      r.draft = null
      if (r.versions.length === 0) state.records.splice(state.records.indexOf(r), 1)
      return reply({ discardedAt: at('10:45') })
    }
    const d = r.draft
    d.revision++
    d.lastDraftedAt = at('10:35')
    d.clinicalAt = String(body.clinicalAt)
    d.soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
    if (d.versionNumber > 1) d.reason = String(body.correctionReason)
    if (body.quotations !== undefined) d.quotations = (body.quotations as { sourceId: string }[]).map((q) => d.quotations.find((x) => x.sourceId === q.sourceId) ?? quoteOf(enc, q.sourceId))
    return reply({ revision: d.revision, lastDraftedAt: d.lastDraftedAt, clinicalAtOutsideServiceDate: false, quotations: d.quotations })
  }

  /** その受付の予診の値（引用の候補）。 */
  const candidates = (enc: Enc): Json[] =>
    (state.preinterviews[enc] ?? []).flatMap((p) =>
      (p.measurements as Json[]).map((m) => ({
        sourceKind: 'preinterview_measurement', sourceId: m.measurementId, preinterviewId: p.preinterviewId, versionId: p.versionId, versionNumber: p.versionNumber, encounterId: enc, sameEncounter: true, standardKind: m.standardKind,
        itemName: m.itemName, value: m.value, unit: m.unit, measuredAt: p.measuredAt, recordedBy: p.recordedBy, quoted: false,
      })),
    )
  function quoteOf(enc: Enc, sourceId: string): Json {
    const c = candidates(enc).find((x) => x.sourceId === sourceId)
    if (c === undefined) throw new Error(`引用の候補にない値：${sourceId}`)
    return weightQuote({ quotationId: `q-${sourceId}`, sourceId, itemName: c.itemName, value: c.value, unit: c.unit, standardKind: c.standardKind, measuredAt: c.measuredAt, preinterviewId: c.preinterviewId, preinterviewVersionId: c.versionId, preinterviewEncounterId: enc })
  }

  const encounterJson = (enc: Enc): Json => ({
    encounterId: enc, patientId: people[enc].patientId, serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: state.status[enc],
    statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: null, openWork: [],
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init_?: RequestInit) => {
      const url = new URL(String(input), 'http://localhost')
      const method = init_?.method ?? 'GET'
      const body = typeof init_?.body === 'string' ? (JSON.parse(init_.body) as Json) : {}
      const send = async (kind: Kind, recordId: string | null, enc: Enc | null): Promise<Response> => {
        const s = { kind, recordId, enc, body }
        sent.push(s)
        const special = plans[kind]?.shift()
        await special?.wait
        if (special?.answer === undefined) return work(s)
        if (special.wrote === true) work(s)
        return special.answer()
      }
      const e = /^\/api\/encounters\/(e-[12])(?:\/([a-z-]+))?$/.exec(url.pathname)
      if (e !== null) {
        const enc = e[1] as Enc
        if (e[2] === undefined) return reply(encounterJson(enc))
        if (e[2] === 'start-examination') return send('start', null, enc)
        if (e[2] === 'records' && method === 'POST') return send('create', null, enc)
        const here = state.records.filter((r) => r.enc === enc)
        if (e[2] === 'records')
          return reply({ encounterId: enc, patientId: people[enc].patientId, otherDrafts: [], finalizedVersions: here.filter((r) => r.versions.length > 0).map((r) => verJson(r, latest(r)!)), myDrafts: here.filter((r) => r.draft !== null).map(draftJson) })
        if (e[2] === 'preinterviews') return reply({ patientId: init.preinterviewPatient ?? people[enc].patientId, encounterId: enc, preinterviews: state.preinterviews[enc] ?? [] })
        return new Response('', { status: 404 })
      }
      const one = /^\/api\/records\/([^/]+)\/([a-z-]+)(?:\/([^/]+))?$/.exec(url.pathname)
      const r = one === null ? undefined : find(one[1]!)
      if (one === null || r === undefined) return new Response('', { status: 404 })
      if (one[2] === 'versions') {
        const versions = [...r.versions].reverse().map((v) => verJson(r, v))
        const head = { patientId: people[r.enc].patientId, recordId: r.id }
        if (one[3] !== undefined) return reply({ ...head, ...versions.find((v) => v.versionId === one[3]) })
        return reply({ ...head, author: doctor, voiding: r.voiding, versions, encounterId: r.enc, recordType: 'physician_soap', addenda: [] })
      }
      if (one[2] === 'quotation-candidates') return reply({ patientId: people[r.enc].patientId, preinterviewMeasurements: candidates(r.enc), labValues: [], preinterviewTruncated: false, labTruncated: false })
      const kinds: Record<string, Kind> = { draft: 'put', finalize: 'finalize', corrections: 'correct', void: 'void', discard: 'discard' }
      const kind = kinds[one[2]!]
      return kind === undefined ? new Response('', { status: 404 }) : send(kind, r.id, r.enc)
    }),
  )
  return {
    state, sent, crossed,
    record: (id: string) => find(id),
    sentOf: (kind: Kind) => sent.filter((s) => s.kind === kind),
    /** 次のその書き込みの答えを替える。wrote なら、サーバーでは終わらせてから answer を返す。 */
    plan: (kind: Kind, special: Special) => (plans[kind] ??= []).push(special),
    /** 次のその書き込みを止める。返した関数で放す。 */
    hold: (kind: Kind) => {
      let release: () => void = () => undefined
      ;(plans[kind] ??= []).push({ wait: new Promise<void>((done) => (release = done)) })
      return async () => {
        release()
        await settle()
      }
    },
    /** 別の画面（同じ医師）が、この下書きを保存した。 */
    otherScreen: (id: string, over: Partial<Pick<Draft, 'soap' | 'clinicalAt' | 'reason' | 'quotations'>>) => {
      const r = find(id)!
      r.draft = { ...r.draft!, ...over, revision: r.draft!.revision + 1, lastDraftedAt: at('10:38') }
    },
  }
}
export type Server = ReturnType<typeof serve>

// ---- 画面の操作 ----

export const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 20))
  })
/** permissions を渡すと、その権限だけを持つ職員になる（省くと、権限の一覧のない今までの形）。 */
export async function open(server: Server, enc: Enc = 'e-1', { canPrescribe = false, permissions = null as string[] | null } = {}) {
  const env = { onUnauthorized: vi.fn(), onForbidden: vi.fn() }
  const screenOf = (e: Enc) => (
    // 業務画面（Workspace.tsx）は、受付ごとに診察画面を作り直す
    <PermissionContext value={permissions === null ? null : new Set(permissions)}>
      <PatientsEnvContext value={env}>
        <ExamScreen key={e} encounterId={e} patient={people[e]} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} canReadPreinterview canPrescribe={canPrescribe} />
      </PatientsEnvContext>
    </PermissionContext>
  )
  const view = render(screenOf(enc))
  await screen.findByRole('heading', { name: /^診察\s*対象/ })
  await settle()
  return {
    server, env,
    openEncounter: async (e: Enc) => {
      view.rerender(screenOf(e))
      await waitFor(() => expect(text(screen.getByRole('heading', { name: /^診察\s*対象/ }))).toContain(numberOf(e)))
      await settle()
    },
  }
}
/** 空白を除いた文字。 */
export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
export const text = (el: Element | null = document.body) => squeeze(el?.textContent)
export const button = (name: string | RegExp, root: HTMLElement = document.body) => within(root).getByRole<HTMLButtonElement>('button', { name })
export const press = async (el: HTMLElement) => {
  fireEvent.click(el)
  await settle()
}
export const field = (name: Name) => document.getElementById(`soap-${name}`) as HTMLTextAreaElement | null
export const reasonField = () => document.getElementById('correction-reason') as HTMLTextAreaElement | null
export function type(el: HTMLTextAreaElement | null, value: string) {
  if (el === null || el.readOnly || el.disabled) throw new Error('書けない欄')
  fireEvent.change(el, { target: { value } })
}
export const toConfirm = /^内容を確かめて(訂正を)?確定する$/
export const confirmTitle = /^(記録|訂正)を確定する$/
export const confirmDialog = () => screen.queryByRole('dialog', { name: confirmTitle })
export async function openConfirm(): Promise<HTMLElement> {
  await press(button(toConfirm))
  return screen.findByRole('dialog', { name: confirmTitle })
}
/** 窓の、確定を送るボタン。 */
export const sendButton = () => button(/^(訂正を)?確定する$/, confirmDialog()!)
/** ボタンの種類（VD-5-1 の4つ）。共通部品でない素のボタンは null。 */
export const variant = (el: HTMLElement) => el.getAttribute('data-variant')
export const plainButtons = (root: Element) => [...root.querySelectorAll('button:not([role="tab"])')].filter((b) => !b.hasAttribute('data-variant')).map((b) => b.textContent)
export const recordPane = () => screen.getByRole('region', { name: '記録（SOAP）' })
export const footer = () => document.querySelector('footer')!
export const headRow = () => screen.getByRole('heading', { name: /^診察\s*対象/ }).closest('header')!
export const band = () => text(footer().querySelector('.save-state') ?? footer().querySelector('[role="status"]'))
export const card = (id: string) => document.querySelector<HTMLElement>(`article[data-record-id="${id}"]`)!
/** a が b より前にある（画面の中の順）。 */
export const isBefore = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0

/** 種を固定した乱数（mulberry32）。 */
export function randomOf(seed: number): (n: number) => number {
  let a = seed
  return (n) => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return Math.floor((((t ^ (t >>> 14)) >>> 0) / 4294967296) * n)
  }
}

if (expect.getState().testPath?.includes('recordPanesKit')) {
  describe('#821 (3) の偽のサーバー自身の確かめ', () => {
    it('別の患者・受付の書き込みを断って残し、保存は revision、確定は requestId で照らす', async () => {
      const server = serve({ records: [recOf('r-1', { draft: draftOf(soapOf('前')) })] })
      const send = (path: string, method: string, body: Json) => fetch(path, { method, body: JSON.stringify(body) })
      const own = { patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1 }
      expect((await send('/api/records/r-1/draft', 'PUT', { ...own, patientId: 'p-2', expectedRevision: 3 })).status).toBe(409)
      expect(server.crossed).toHaveLength(1)
      expect((await send('/api/records/r-1/draft', 'PUT', { ...own, expectedRevision: 2 })).status).toBe(409)
      const first = await send('/api/records/r-1/finalize', 'POST', { ...own, requestId: 'q', expectedRevision: 3 })
      const again = await send('/api/records/r-1/finalize', 'POST', { ...own, requestId: 'q', expectedRevision: 3 })
      expect([first.status, again.status]).toEqual([200, 200])
      expect(server.record('r-1')!.versions).toHaveLength(1)
      expect((await send('/api/records/r-1/finalize', 'POST', { ...own, requestId: 'z', expectedRevision: 3 })).status).toBe(409)
    })
  })
}
