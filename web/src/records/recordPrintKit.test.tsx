// 記録の版の印刷の画面（#550 の E1）の受入テストの部品：1つの台帳（world）から応答を作る偽のサーバーと、画面を外から探す補助。架空の患者・職員・値だけを使う。
// 応答の形は本物の API から写した：版の一覧と1つの版（RecordCorrectionsEndpoints.cs の VersionsCoreAsync。sameSpecimenUnlinkExists・patientDemographicsChanged は、医師の、1つの版の読みだけ）、
// 印刷（RecordPrintEndpoints.cs。確かめる順と符号）、紙（PaperSheet.cs）、過去の記録（RecordHistoryEndpoint.cs）。
// 名前を testkit.tsx にすると CI の規則が実装のファイルと数えるので、試験のファイルにして、自身の試験を1件置いた。
//
// 設計が決めていないので推測した点（合わせ込みは、このファイルだけで済む）：
// K1 目的は、ラジオボタンか選択の欄（choosePurpose が両方を受ける）。言葉は 20.10 の「開示の求め／紹介・情報提供／その他」。
// K2 版の一覧を開くボタンは、今の［古い版を見る］［この追記の古い版を見る］［引用した値を見る］。訂正も引用もない第1版には今はボタンがなく、名前に「版」を含むものを足すと読む。
// K3 印刷用の要素の場所と ID は決めない。紙の中身にだけある文字（「紙の印…」）が、ページのどこかにあるかで見る。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import type { Session } from '../auth/session'

export type Json = Record<string, unknown>
export const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
/** 空白を除いた文字（改行・要素の切れ目に左右されずに照らす）。 */
export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s/g, '')

export const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const dietitian = { staffId: 'n-1', displayName: '架空 栄子' }

export type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: string }
export const p1: Person = { patientId: 'p-1', patientNumber: '101', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1958-03-14', age: 68, sex: 'male' }
/** P1 と同じ読みの、別の患者（HZ-006・HZ-010）。 */
export const p2: Person = { patientId: 'p-2', patientNumber: '102', name: '架空　多朗', nameKana: 'カクウ　タロウ', birthDate: '1961-07-02', age: 65, sex: 'male' }
const people = [p1, p2]
export const num7 = (p: Person) => p.patientNumber.padStart(7, '0')
const slash = (iso: string) => iso.replaceAll('-', '/')

export type Quote = Json & { quotationId: string }
const quote = (id: string, over: Json): Quote => ({
  quotationId: `q-${id}`, section: 'objective', position: 1, measuredAt: null, collectedOn: null, recordedBy: null, sourceName: null, reportId: null, linkNo: null, preinterviewId: null,
  preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: '2026-12-10T01:00:00Z', sourceState: 'current', blockedCorrection: false, currentSourceId: null, sourceId: `s-${id}`, ...over,
})
/** 検査結果の引用（医師の版の読みなので、sameSpecimenUnlinkExists がある）。 */
export const labQuote = (id: string, itemName: string, value: string, over: Json = {}): Quote =>
  quote(id, { sourceKind: 'lab_result', itemName, value, unit: '%', collectedOn: '2026-11-20', sourceName: '架空検査センター', reportId: `rep-${id}`, linkNo: 1, sameSpecimenUnlinkExists: false, ...over })
export const preinterviewQuote = (id: string, over: Json = {}): Quote =>
  quote(id, {
    sourceKind: 'preinterview_measurement', itemName: '体重', value: '58.9', unit: 'kg', measuredAt: '2026-12-10T00:30:00Z', recordedBy: { staffId: 'k-1', displayName: '架空 看護' }, preinterviewId: 'pi-1', preinterviewVersionId: 'piv-1',
    preinterviewEncounterId: 'enc-1', sameEncounter: true, standardKind: 'body_weight', ...over,
  })

export type Version = { quotations: Quote[]; reason: string | null; soap: { subjective: string; objective: string; assessment: string; plan: string }; demographicsChanged: string[] }
export type Rec = {
  recordId: string
  patient: Person
  encounterId: string
  recordType: 'physician_soap' | 'physician_addendum' | 'nutrition_guidance'
  /** 診療の日（日本の日付）。 */
  day: string
  versions: Version[]
  voided: boolean
  /** 元の記録（追記だけ）。 */
  of: string | null
  draft: boolean
}

export const version = (tag: string, over: Partial<Version> = {}): Version => ({
  quotations: [], reason: null, demographicsChanged: [], soap: { subjective: `${tag}の訴え`, objective: `${tag}の所見`, assessment: `${tag}の評価`, plan: `${tag}の計画` }, ...over,
})
export const record = (recordId: string, over: Partial<Rec> = {}): Rec => ({
  recordId, patient: p1, encounterId: 'enc-1', recordType: 'physician_soap', day: '2026-12-10', versions: [version(recordId)], voided: false, of: null, draft: false, ...over,
})
export const versionId = (r: string | Rec, n: number) => `${typeof r === 'string' ? r : r.recordId}-v${n}`

const authorOf = (r: Rec) => (r.recordType === 'nutrition_guidance' ? dietitian : doctor)
const clinicalAt = (r: Rec) => `${r.day}T01:00:00Z`
const finalizedAt = (r: Rec, n: number) => `${r.day}T0${n + 1}:10:00Z`
const voidingOf = (r: Rec) => (r.voided ? { voidedBy: doctor, voidedAt: '2026-12-20T02:00:00Z', reason: '架空の取消の理由' } : null)

export const titles = { physician_soap: '診察の記録（医師）', physician_addendum: '診察の記録の追記（医師）', nutrition_guidance: '栄養指導の記録（管理栄養士）' } as const
/** 紙にだけある文字。画面のどこかにあれば、紙が置かれている。 */
export const paperMark = (id: string) => `紙の印〔${id}〕`
export const LITERAL = '<b>山田さんの</b>&amp;文'

export function paperOf(r: Rec, n: number, pages = 1): Json {
  return {
    layoutVersion: 1,
    pageCount: pages,
    pages: Array.from({ length: pages }, (_, i) => ({
      title: titles[r.recordType], versionText: `第${n}版`, patientNameLines: [r.patient.name], birthDateText: slash(r.patient.birthDate), copyText: r.voided ? '写し　取消（2026/12/20）' : n < r.versions.length ? `写し　訂正済み（第${r.versions.length}版に置き換え）` : '写し　最新',
      registrationChangeText: null, correctionText: null,
      lines: [{ label: i === 0 ? 'S' : 'S（続き）', text: `${paperMark(versionId(r, n))}${i + 1}`, isState: false }, { label: '', text: LITERAL, isState: false }, { label: 'O の引用', text: '※出所が訂正された', isState: true }],
      referenceText: `患者番号 ${num7(r.patient)}`, issuedText: '出力 2026/12/26 10:31', pageText: `${pages}枚中${i + 1}枚目`,
    })),
  }
}

export type Call = { method: string; path: string; params: URLSearchParams; body: Json }
export type Reply = (call: Call) => Response | Promise<Response>

export class Server {
  readonly calls: Call[] = []
  records: Rec[]
  session: Session
  /** 印刷の応答。先頭から使い、なければ台帳から 201 を作る。 */
  prints: Reply[] = []
  /** 1つの版の読みを止める・差し替える（なければ台帳から）。 */
  versionRead: ((id: string) => Response | Promise<Response> | undefined) | null = null
  /** 患者を開く読みを止める・差し替える（なければ台帳から）。 */
  detailRead: ((patientId: string) => Response | Promise<Response> | undefined) | null = null
  /** この台帳にない口の応答（取消の知らせの一覧など）。 */
  extra: ((call: Call) => Response | undefined) | null = null
  /** どの読みも 401（セッションの失効）。 */
  expired = false
  pages = 1

  constructor(records: Rec[], session: Session) {
    this.records = records
    this.session = session
  }

  printCalls() {
    return this.calls.filter((c) => c.method === 'POST' && c.path.endsWith('/prints'))
  }

  versionReads(id: string) {
    return this.calls.filter((c) => c.method === 'GET' && c.path.endsWith(`/versions/${id}`)).length
  }

  /** 台帳どおりの 201。 */
  created(path: string): Response {
    const [, recordId, id] = /^\/api\/records\/([^/]+)\/versions\/([^/]+)\/prints$/.exec(path) ?? []
    const r = this.records.find((x) => x.recordId === recordId)
    const n = r === undefined ? -1 : r.versions.findIndex((_, i) => versionId(r, i + 1) === id) + 1
    if (r === undefined || n < 1) return new Response('', { status: 404 })
    return json({ printId: crypto.randomUUID(), printedAt: '2026-12-26T01:31:00Z', paper: paperOf(r, n, this.pages) }, 201)
  }

  private get canPrint() {
    return this.session.permissions.includes('record.version.print')
  }

  private quotes(v: Version, one: boolean) {
    return v.quotations.map((q) => (one && this.canPrint ? q : Object.fromEntries(Object.entries(q).filter(([k]) => k !== 'sameSpecimenUnlinkExists'))))
  }

  private row(r: Rec): Json {
    const n = r.versions.length
    const latest = r.versions[n - 1]!
    const common = {
      ...latest.soap, patientId: r.patient.patientId, recordId: r.recordId, versionId: r.draft ? null : versionId(r, n), versionNumber: n, encounterId: r.encounterId, recordType: r.recordType, author: authorOf(r),
      status: r.draft ? 'draft' : 'finalized', clinicalAt: clinicalAt(r), finalizedAt: r.draft ? null : finalizedAt(r, n), finalizedBy: r.draft ? null : authorOf(r), voiding: voidingOf(r), quotationCount: latest.quotations.length,
      quotationSourceChanged: latest.quotations.some((q) => q.sourceState !== 'current'),
    }
    if (r.recordType === 'nutrition_guidance') return { ...common, profession: 'dietitian', guidanceMinutes: 30, guidanceForm: 'individual', nutritionRequest: null, readStateForViewer: null }
    return { ...common, profession: 'physician', rewriteOf: null }
  }

  private history(patientId: string, includeVoided: boolean): Response {
    const mine = this.records.filter((r) => r.patient.patientId === patientId)
    const shown = mine.filter((r) => r.of === null && (includeVoided || !r.voided))
    return json({
      patientId, truncated: false, otherDrafts: [], otherItems: [], omittedItemTypes: [],
      records: shown.map((r) => {
        const addenda = mine.filter((a) => a.of === r.recordId)
        const seen = addenda.filter((a) => includeVoided || !a.voided)
        return r.recordType === 'nutrition_guidance' ? this.row(r) : { ...this.row(r), addenda: seen.map((a) => ({ ...this.row(a), writtenByMe: true, addendumOfVersionNumber: 1, ...(a.draft ? { attemptNumber: 1, revision: 1 } : {}) })), voidedAddendumCount: addenda.length - seen.length }
      }),
    })
  }

  private versions(r: Rec, one: number | null): Response {
    const rowOf = (n: number): Json => ({
      versionId: versionId(r, n), versionNumber: n, status: n < r.versions.length ? 'superseded' : r.voided ? 'voided' : 'current', supersededByVersionId: n < r.versions.length ? versionId(r, n + 1) : null,
      finalizedAt: finalizedAt(r, n), finalizedBy: authorOf(r), correctionReason: r.versions[n - 1]!.reason, clinicalAt: clinicalAt(r), quotations: this.quotes(r.versions[n - 1]!, one !== null),
    })
    const head = { patientId: r.patient.patientId, recordId: r.recordId, encounterId: r.encounterId, recordType: r.recordType, author: authorOf(r) }
    const addendumOf = r.of === null ? null : { recordId: r.of, versionNumber: 1 }
    const nutrition = r.recordType === 'nutrition_guidance' ? { nutritionRequest: null, readStateForViewer: null, readVersionIds: [] } : {}
    if (one !== null) {
      const v = r.versions[one - 1]!
      return json({
        ...head, ...rowOf(one), lastDraftedAt: clinicalAt(r), patientDemographicsVersion: 1, ...v.soap, addendumOf, ...(this.canPrint ? { patientDemographicsChanged: v.demographicsChanged } : {}), ...nutrition,
        ...(r.recordType === 'nutrition_guidance' ? { guidanceMinutes: 30, guidanceForm: 'individual' } : {}),
      })
    }
    const addenda = this.records.filter((a) => a.of === r.recordId && !a.draft)
    return json({
      ...head, voiding: voidingOf(r), rewriteOf: null, addendumOf, ...nutrition,
      addenda: addenda.map((a) => ({ recordId: a.recordId, versionNumber: a.versions.length, author: authorOf(a), finalizedAt: finalizedAt(a, 1), addendumOfVersionNumber: 1, status: a.voided ? 'voided' : 'current' })),
      versions: r.versions.map((_, i) => rowOf(r.versions.length - i)),
    })
  }

  detail(p: Person): Response {
    return json({
      ...p, hasSameKana: true, hasActiveIdentityLink: false, demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor }, postalCode: null, address: null, phone: null,
      registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
    })
  }

  /** 検査結果の画面 LR が読むもの（確かめるのは、どの患者の・どの報告を読むかだけ）。 */
  private labResults(p: Person): Response {
    const source = { sourceId: 'src-a', code: 'LABA', name: '架空検査センター' }
    const reports = [...new Set(this.records.filter((r) => r.patient === p).flatMap((r) => r.versions).flatMap((v) => v.quotations).map((q) => q.reportId).filter((x) => typeof x === 'string'))]
    return json({
      patientId: p.patientId, pendingCount: reports.length, series: [],
      reports: reports.map((reportId) => ({ reportId, collectedOn: '2026-11-20', reportedOn: '2026-11-21', source, link: { linkNo: 1 }, reviewState: 'pending', correctionState: 'none', blockedCorrection: null, hasUrgentFlag: false, hasOutOfReference: false })),
    })
  }

  readonly fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = new URL(String(input), 'http://localhost')
    const path = url.pathname
    const method = init?.method ?? 'GET'
    const call: Call = { method, path, params: url.searchParams, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {} }
    this.calls.push(call)
    if (path === '/api/auth/session') return json(this.session)
    if (path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (this.expired) return new Response('', { status: 401 })
    const extra = this.extra?.(call)
    if (extra !== undefined) return extra
    if (path === '/api/patients/search') return json({ results: people.filter((p) => Number(p.patientNumber) === Number(call.body.patientNumber)).map((p) => ({ ...p, hasSameKana: true, hasActiveIdentityLink: false })), truncated: false })
    if (method === 'POST' && path.endsWith('/prints')) return (this.prints.shift() ?? (() => this.created(path)))(call)
    const history = /^\/api\/record-history\/([^/]+)$/.exec(path)
    if (history) return this.history(history[1]!, url.searchParams.get('includeVoided') === 'true')
    const versions = /^\/api\/records\/([^/]+)\/versions(?:\/([^/]+))?$/.exec(path)
    if (versions && method === 'GET') {
      const r = this.records.find((x) => x.recordId === versions[1])
      if (r === undefined || r.draft) return new Response('', { status: 404 })
      if (versions[2] === undefined) return this.versions(r, null)
      const held = this.versionRead?.(versions[2])
      if (held !== undefined) return held
      const n = r.versions.findIndex((_, i) => versionId(r, i + 1) === versions[2])
      return n < 0 ? new Response('', { status: 404 }) : this.versions(r, n + 1)
    }
    const lab = /^\/api\/patients\/([^/]+)\/lab-results$/.exec(path)
    if (lab) return this.labResults(people.find((p) => p.patientId === lab[1])!)
    const patient = /^\/api\/patients\/([^/]+)$/.exec(path)
    const found = people.find((p) => p.patientId === patient?.[1])
    if (found !== undefined && method === 'GET') return this.detailRead?.(found.patientId) ?? this.detail(found)
    return new Response('', { status: 404 })
  }
}

// ---- 職種（src/Modules/Zero.Modules.Access の表から、この画面に関わる操作だけ） ----

const base = ['patient.basic.read', 'patient.basic.read.view']
const history = ['record.history.read', 'record.history.read.view']
const sessionOf = (role: string, permissions: string[]): Session => ({ userId: `dev-${role}`, displayName: doctor.displayName, roles: [role], permissions, idleTimeoutSeconds: 300, environment: null })
export const physician = sessionOf('physician', [...base, ...history, 'record.physician.write', 'record.physician.write.view', 'record.version.print', 'record.version.print.view', 'lab_result.confirm', 'lab_result.confirm.view'])
export const nurse = sessionOf('nurse', [...base, ...history])
export const dietitianSession = sessionOf('dietitian', [...base, ...history])
export const clerk = sessionOf('clerk', base)
export const admin = sessionOf('administrator', base)

// ---- 印刷の画面 ----

/** 印刷の画面を開いた時点の、置かれていた紙（版の ID）と、処方箋の要素の中身。 */
export type Printed = { papers: string[]; slip: string }
export let printed: Printed[] = []

/** いまページのどこかに置かれている紙の版の ID（重なりなし）。 */
export const papersOnPage = () => [...new Set([...(document.body.textContent ?? '').matchAll(/紙の印〔([^〕]+)〕/g)].map((m) => m[1]!))]

export function start(records: Rec[], session: Session = physician): Server {
  const server = new Server(records, session)
  printed = []
  vi.stubGlobal('fetch', vi.fn(server.fetch))
  vi.stubGlobal('print', vi.fn(() => {
    printed.push({ papers: papersOnPage(), slip: document.getElementById('slip-print')?.textContent ?? '' })
  }))
  // index.html の、処方箋の印刷用の要素（#root の外）
  const slip = document.createElement('div')
  slip.id = 'slip-print'
  document.body.append(slip)
  render(<App />)
  return server
}

export function stop(): void {
  cleanup()
  // 紙を直に置く作りでも、次の試験に残さない
  document.body.replaceChildren()
  vi.unstubAllGlobals()
  vi.useRealTimers()
}

// ---- 画面の操作 ----

export const nav = () => within(screen.getByRole('navigation', { name: '業務の行き先' }))
export const banner = () => screen.getByRole('region', { name: '開いている患者' })
export const pressable = (b: HTMLElement | null) => b !== null && !(b as HTMLButtonElement).disabled && b.getAttribute('aria-disabled') !== 'true'
/** 届いた応答の扱い（読み取り・照らし・描画）が終わるまで待つ。「出ない」を確かめる前に使う。 */
export const settle = (ms = 40) => act(async () => { await new Promise((r) => setTimeout(r, ms)) })
export const afterPrint = () => act(async () => { window.dispatchEvent(new Event('afterprint')) })
export const screenText = () => squeeze(document.body.textContent)
export const waitText = (t: string | RegExp) => waitFor(() => (typeof t === 'string' ? expect(screenText()).toContain(squeeze(t)) : expect(screenText()).toMatch(t)))

/** 患者の検索から患者を開く（患者を開いた回が新しくなる）。 */
export async function openPatient(p: Person): Promise<void> {
  fireEvent.click(await nav2(/患者を探す/))
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: p.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${num7(p)}`) }), { key: 'Enter' })
  await waitFor(() => expect(banner().textContent).toContain(num7(p)))
}
const nav2 = async (name: RegExp) => within(await screen.findByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name })

export async function openHistory(p: Person, includeVoided = false): Promise<void> {
  await openPatient(p)
  fireEvent.click(nav().getByRole('button', { name: /過去の記録/ }))
  await screen.findByRole('heading', { level: 1, name: new RegExp(`過去の記録：${p.name}`) })
  if (!includeVoided) {
    await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    return
  }
  fireEvent.click(screen.getByRole('checkbox', { name: '取消を表示' }))
  fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
  await screen.findByRole('list', { name: /診療の日時の新しい順/ })
}

export const cardOf = (recordId: string) => {
  const found = document.querySelector<HTMLElement>(`[data-record-id="${recordId}"], [data-addendum-record-id="${recordId}"]`)
  if (found === null) throw new Error(`記録 ${recordId} の行がない`)
  return found
}
/** いちばん内側の行が recordId のもの（元の記録の行の中に、追記の行がある）。 */
const owned = (recordId: string, e: HTMLElement) => e.closest('[data-record-id], [data-addendum-record-id]') === cardOf(recordId)
/** その記録の、開いている版の一覧（複数の行で開いていることがある。追記の一覧は、追記の行の直下＝行の外に出る。見出しの ID は今の画面のもの）。 */
const panelOf = (recordId: string) => document.getElementById(`versions-${recordId}`)?.closest('section') ?? null

/** その行の、版の一覧を開くボタン（推測 K2）。中に入れ子の追記の行のボタンは数えない。 */
export function versionsButton(recordId: string): HTMLElement | null {
  const card = cardOf(recordId)
  return within(card).queryAllByRole('button').find((b) => /版|引用した値を見る/.test(b.textContent ?? '') && !/印刷/.test(b.textContent ?? '') && owned(recordId, b)) ?? null
}

/** 版の一覧を開き（開いていれば、そのまま）、第 n 版の［この版を開く］を押す。中身が出るのは待たない。 */
export async function pressVersion(recordId: string, n: number): Promise<void> {
  if (panelOf(recordId) === null) {
    const open = versionsButton(recordId)
    expect(open, `記録 ${recordId} に、版を開くボタンがない（どの確定した版も刷れる。7.4）`).not.toBeNull()
    fireEvent.click(open!)
  }
  await waitFor(() => expect(panelOf(recordId)?.querySelectorAll('tr').length ?? 0).toBeGreaterThan(1))
  const row = within(panelOf(recordId)!).getAllByRole('row').find((r) => squeeze(r.textContent).startsWith(`第${n}版`))
  expect(row, `第${n}版の行`).toBeDefined()
  fireEvent.click(within(row!).getByRole('button', { name: 'この版を開く' }))
}

export async function openVersion(recordId: string, n: number): Promise<void> {
  await pressVersion(recordId, n)
  await waitFor(() => expect(bandOf(recordId)).toContain(`第${n}版`))
}
/** 開いている版の見出しの帯（「第1版」と状態の札）。 */
export const bandOf = (recordId: string) => panelOf(recordId)?.querySelector('.version-band')?.textContent ?? ''

export const PRINT_ENTRY = 'この版を印刷する'
export const entry = () => screen.queryByRole('button', { name: PRINT_ENTRY })
const entryOf = (recordId: string) => screen.queryAllByRole('button', { name: PRINT_ENTRY }).find((b) => panelOf(recordId)?.contains(b)) ?? null

/** 印刷の窓（題は設計で決まっていないので、窓の中の操作で見分ける）。 */
export const printDialog = () => screen.queryAllByRole('dialog').find((d) => within(d).queryByRole('button', { name: '印刷する' }) !== null || /印刷/.test(d.querySelector('h1, h2, h3')?.textContent ?? '')) ?? null

export async function openPrint(recordId: string, n: number): Promise<HTMLElement> {
  await openVersion(recordId, n)
  await waitFor(() => expect(pressable(entryOf(recordId)), `［${PRINT_ENTRY}］がない`).toBe(true))
  fireEvent.click(entryOf(recordId)!)
  await waitFor(() => {
    const d = printDialog()
    expect(d, '印刷の窓が開かない').not.toBeNull()
    expect(purposes(d!), '目的の選びが出ない').toHaveLength(3)
  })
  await settle(0)
  return printDialog()!
}

export const PURPOSES = ['開示の求め', '紹介・情報提供', 'その他'] as const
/** 目的の選択肢（推測 K1）。選択の欄なら、空の選択肢を除く。 */
export function purposes(d: HTMLElement): { label: string; chosen: boolean }[] {
  const radios = within(d).queryAllByRole('radio') as HTMLInputElement[]
  if (radios.length > 0) return radios.map((r) => ({ label: r.labels?.[0]?.textContent?.trim() ?? '', chosen: r.checked }))
  return within(d).queryAllByRole('option').filter((o) => (o as HTMLOptionElement).value !== '').map((o) => ({ label: o.textContent?.trim() ?? '', chosen: (o as HTMLOptionElement).selected }))
}
export function choosePurpose(d: HTMLElement, label: (typeof PURPOSES)[number] = '紹介・情報提供'): void {
  const radio = within(d).queryByRole('radio', { name: new RegExp(`^${label}`) })
  if (radio !== null) fireEvent.click(radio)
  else {
    const option = within(d).getByRole('option', { name: new RegExp(`^${label}`) }) as HTMLOptionElement
    fireEvent.change(option.closest('select')!, { target: { value: option.value } })
  }
}
export const runButton = (d: HTMLElement) => within(d).queryByRole('button', { name: '印刷する' })
export const checks = (d: HTMLElement) => within(d).queryAllByRole('checkbox') as HTMLInputElement[]
/** 目的を選んで［印刷する］を押す。 */
export function run(d: HTMLElement, label?: (typeof PURPOSES)[number]): void {
  choosePurpose(d, label)
  expect(pressable(runButton(d)), '目的を選んでも［印刷する］を押せない').toBe(true)
  fireEvent.click(runButton(d)!)
}
export async function closeDialog(): Promise<void> {
  const d = printDialog()
  if (d === null) return
  fireEvent.click(within(d).getByRole('button', { name: /^(やめる|閉じる)$/ }))
  await waitFor(() => expect(printDialog()).toBeNull())
}

/** 試験が放すまで止めておく応答。 */
export function held(): { reply: () => Promise<Response>; waiting: () => number; release: (r: Response | 'lost', at?: number) => Promise<void> } {
  const pending: { ok: (r: Response) => void; cut: (e: unknown) => void }[] = []
  return {
    reply: () => new Promise<Response>((ok, cut) => pending.push({ ok, cut })),
    waiting: () => pending.length,
    release: async (r, at = 0) => {
      const [one] = pending.splice(at, 1)
      if (one === undefined) throw new Error('止めている応答がない')
      await act(async () => {
        if (r === 'lost') one.cut(new TypeError('Failed to fetch'))
        else one.ok(r)
        await new Promise((x) => setTimeout(x, 0))
      })
      await settle()
    },
  }
}

afterEach(stop)

describe('部品の確かめ', () => {
  it('台帳から作った応答で、今の画面が過去の記録と版の中身を出す（応答の形が本物とずれていない）。紙は置かれていない', async () => {
    const server = start([record('r-1', { versions: [version('前の版'), version('今の版', { reason: '架空の理由', quotations: [labQuote('a', 'HbA1c', '7.4')] })] }), record('r-n', { recordType: 'nutrition_guidance', versions: [version('栄養'), version('栄養2')] })])
    await openHistory(p1)
    await openVersion('r-1', 2)
    expect(screenText()).toContain('今の版の訴え')
    expect(screenText()).toContain('HbA1c7.4%')
    expect(server.versionReads('r-1-v2')).toBe(1)
    expect(papersOnPage()).toEqual([])
  })
})
