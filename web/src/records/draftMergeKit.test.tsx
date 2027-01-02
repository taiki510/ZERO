// #1598（リスクA）の受入テストの部品（実装前。テスト担当）：下書きの保存が、別の画面の保存と重なったとき（docs/specs/visit-flow.md 14.6.1、nutrition-records.md 15.11）。
// 診察の記録の下書きを覚える偽のサーバー（MergeDesk。文書の試験の Desk に足したもの）、セッションの口（Sessions）、画面を外から探す補助を置く。架空の患者・職員・値だけを使う。
// 名前を testkit.tsx にすると CI の規則が実装のファイルと数えるので、試験のファイルにして、部品自身の試験を最後に置いた。
//
// 設計メモと見本（design/mocks/cf-*.html）が決めていないので、見本から写したか推測した点（合わせ込みは、このファイルだけで済む）：
// C1 選ぶ欄の1つは、見本の role=group、名前「A（評価）：両方で変わった欄」。
// C2 欄の中の［この文にする］は、aria-pressed を持つボタンで、左（別の画面）→ 右（この画面）の順。［同じ文も出す］は aria-pressed を持たない。
// C3 欄の印「別の画面の内容（10:35）」は、その欄を囲む要素（ほかの入力欄を含まない、いちばん外のもの）の中にある。
// C4 選ばなかった文の1件は、［選ばなかった文を消す］を含む知らせ（Notice）。
// C5 jsdom は大きさがすべて0なので、違う文は「見えている」と数える（短い文は、開いた時点で見えているのと同じ）。見るまで選べないことは通し試験が受け持つ。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { expect, describe, it, vi } from 'vitest'
import App from '../App'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { callOf, Desk, doctorSession, haruko, haruko2, json, NOW, problem, squeeze, type Call, type Json } from '../documents/documentKit.test'
import { acceptedAt, encounterDetail, encounterRow, guideRead } from '../nextVisit/testkit'
import type { PatientDetail } from '../patients/api'
import { Workspace } from '../shell/Workspace'
import { ExamScreen } from './ExamScreen'

export { json, problem, squeeze, type Call, type Json }

// ---- 下書き ----

export const names = ['subjective', 'objective', 'assessment', 'plan'] as const
export type Name = (typeof names)[number]
export type Soap = Record<Name, string>
export const labels: Record<Name, string> = { subjective: 'S（患者の訴え）', objective: 'O（診察・検査で分かったこと）', assessment: 'A（評価）', plan: 'P（計画）' }
export type Draft = { recordId: string; versionNumber: number; attemptNumber: number; revision: number; soap: Soap; clinicalAt: string; reason: string; quotations: Json[]; rewriteOf: Json | null; savedAt: string }
export const blank: Soap = { subjective: '', objective: '', assessment: '', plan: '' }
export const before: Soap = { subjective: '前の訴え', objective: '前の所見', assessment: '前の評価', plan: '前の計画' }
export const draftOf = (over: Partial<Draft> = {}): Draft => ({ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 3, soap: before, clinicalAt: acceptedAt, reason: '', quotations: [], rewriteOf: null, savedAt: NOW, ...over })
/** 訂正の下書き（第2版）。 */
export const correction = (over: Partial<Draft> = {}): Draft => draftOf({ versionNumber: 2, reason: '前の理由', ...over })
/** 別の画面が保存した時刻（1回目は 10:35、2回目は 10:38）と、この画面の保存の時刻（10:41）。 */
export const FIRST = '2026-12-12T01:35:00Z'
export const SECOND = '2026-12-12T01:38:00Z'
export const MINE = '2026-12-12T01:41:00Z'
const START = '2026-12-12T01:40:00Z'

// ---- 引用する値 ----

const values: Record<string, [string, string, string, string]> = {
  'm-high': ['血圧（上）', '138', 'mm[Hg]', 'systolic_bp'],
  'm-low': ['血圧（下）', '82', 'mm[Hg]', 'diastolic_bp'],
  'm-pulse': ['脈拍', '72', '/min', 'pulse_rate'],
  'm-weight': ['体重', '64.2', 'kg', 'body_weight'],
  'm-weight-2': ['体重', '63.8', 'kg', 'body_weight'],
}
const nurse = { staffId: 'n-1', displayName: '架空 看子' }
const measuredAt = '2026-12-12T01:03:00Z'
const measurement = (id: string): Json => {
  const [itemName, value, unit, standardKind] = values[id]!
  return { sourceKind: 'preinterview_measurement', sourceId: id, preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: id.endsWith('-2') ? 2 : 1, encounterId: 'e-1', sameEncounter: true, standardKind, itemName, value, unit, measuredAt, recordedBy: nurse, quoted: false }
}
/** 下書きに入っている引用。 */
export const quoted = (id: string, over: Json = {}): Json => ({
  ...measurement(id), quotationId: `q-${id}`, section: 'objective', position: 1, collectedOn: null, sourceName: null, reportId: null, linkNo: null, preinterviewVersionId: 'pv-1', preinterviewEncounterId: 'e-1',
  quotedAt: measuredAt, sourceState: 'current', blockedCorrection: false, currentSourceId: null, ...over,
})
export const quotedIn = (d: Draft | null) => (d?.quotations ?? []).map((q) => String(q.sourceId)).sort()

// ---- テンプレート ----

const template = { templateId: 't-1', scope: 'own', target: 'physician_soap', name: '計画の型（架空）', displayOrder: 1, active: true, revision: 1 }
export const TEMPLATE_TEXT = '型の計画の文（架空）'

// ---- 偽のサーバー ----

type Gate = { match: (c: Call) => boolean; instead?: () => Response; lost: boolean; arrived: boolean; wait: Promise<void> }
const me = { staffId: 'd-1', displayName: '架空 一郎' }
const patientOf: Record<string, typeof haruko> = { 'e-1': haruko, 'e-2': haruko2, 'e-3': haruko }
/** 同じ患者の、本日の別の受付（13:10）。 */
const afternoon = '2026-12-12T04:10:00Z'

export class MergeDesk extends Desk {
  /** 受付ごとの、自分の下書き。e-2 は同じ読みの別の患者、e-3 は同じ患者の別の受付。 */
  readonly drafts: Record<string, Draft | null> = {
    'e-1': draftOf(),
    'e-2': draftOf({ recordId: 'r-2', revision: 3, soap: { ...blank, subjective: '別の患者の訴え' } }),
    'e-3': draftOf({ recordId: 'r-3', revision: 3, soap: { ...blank, subjective: '午後の受付の訴え' } }),
  }
  readonly finalized: Json[] = []
  readonly discarded: string[] = []
  /** n 回目の下書きの保存（PUT）が届いた直後・照らす前に呼ぶ（別の画面が先に保存する場面を作る）。 */
  onPut: ((nth: number) => void) | null = null
  sessions: Sessions | null = null
  private readonly gates: Gate[] = []

  /** e-1 の今の下書き。 */
  get draft(): Draft {
    const d = this.drafts['e-1']
    if (d == null) throw new Error('e-1 に下書きがない')
    return d
  }
  // ---- 別の画面（同じ医師）の操作 ----
  otherSaves(over: Partial<Soap> & Partial<Pick<Draft, 'clinicalAt' | 'reason' | 'quotations'>>, savedAt = FIRST) {
    const { clinicalAt, reason, quotations, ...soap } = over
    const d = this.draft
    this.drafts['e-1'] = { ...d, soap: { ...d.soap, ...soap }, clinicalAt: clinicalAt ?? d.clinicalAt, reason: reason ?? d.reason, quotations: quotations ?? d.quotations, revision: d.revision + 1, savedAt }
  }
  otherDiscards() {
    this.discarded.push(this.draft.recordId)
    this.drafts['e-1'] = null
  }

  // ---- 応答を止める・失う ----
  /** 当てはまる次の要求の答えを止める。サーバーの処理は、届いたときに終わっている。返したものの release で届ける。 */
  stop(match: Gate['match']) {
    let open: () => void = () => undefined
    const gate: Gate = { match, lost: false, arrived: false, wait: new Promise<void>((resolve) => (open = resolve)) }
    this.gates.push(gate)
    return {
      arrived: () => gate.arrived,
      release: async () => {
        expect(gate.arrived, '場面：止めた要求が届いている').toBe(true)
        open()
        await settle()
      },
    }
  }
  /** 当てはまる次の要求は、サーバーでは終わるが、答えが instead（なければ、届かない）になる。 */
  unclear(match: Gate['match'], instead?: () => Response) {
    this.gates.push({ match, instead, lost: instead === undefined, arrived: false, wait: Promise.resolve() })
  }
  readonly send = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const call = callOf(input, init)
    const own = this.sessions?.answer(call)
    if (own !== undefined) {
      this.calls.push(call)
      return own
    }
    const at = this.gates.findIndex((g) => g.match(call))
    if (at < 0) return this.fetch(input, init)
    const [gate] = this.gates.splice(at, 1)
    const answered = await this.fetch(input, init)
    gate!.arrived = true
    await gate!.wait
    if (gate!.lost) throw new TypeError('Failed to fetch')
    return gate!.instead?.() ?? answered
  }

  // ---- 送られたもの ----
  puts = () => this.calls.filter(isPut).map((c) => c.body)
  /** 送られた4欄（古い順）。 */
  sentSoap = () => this.puts().map((b) => ({ subjective: b.subjective, objective: b.objective, assessment: b.assessment, plan: b.plan }))
  reads = () => this.calls.filter(isRead)
  finalizes = () => this.calls.filter((c) => c.method === 'POST' && /\/finalize$/.test(c.path))

  // ---- 答え ----
  private check(b: Json, path: string): { encounterId: string; draft: Draft } | Response {
    const encounterId = String(b.encounterId)
    const recordId = path.split('/')[3]!
    const draft = this.drafts[encounterId]
    if (patientOf[encounterId]?.patientId !== b.patientId) return problem(409, 'record-context-mismatch')
    if (draft == null || draft.recordId !== recordId || draft.versionNumber !== b.versionNumber || draft.attemptNumber !== b.attemptNumber)
      return problem(409, this.discarded.includes(recordId) ? 'draft-discarded' : this.finalized.length > 0 ? 'draft-already-finalized' : 'draft-not-found')
    return b.expectedRevision === draft.revision ? { encounterId, draft } : problem(409, 'draft-revision-conflict', { currentRevision: draft.revision, lastDraftedAt: draft.savedAt })
  }
  private saveDraft({ path, body: b }: Call): Response {
    this.onPut?.(this.puts().length)
    const found = this.check(b, path)
    if (found instanceof Response) return found
    const { encounterId, draft: d } = found
    const quotations = b.quotations === undefined ? d.quotations : (b.quotations as Json[]).map((s, i) => d.quotations.find((q) => q.sourceId === s.sourceId) ?? quoted(String(s.sourceId), { position: i + 1 }))
    const soap: Soap = { subjective: String(b.subjective), objective: String(b.objective), assessment: String(b.assessment), plan: String(b.plan) }
    const next: Draft = { ...d, revision: d.revision + 1, soap, clinicalAt: new Date(String(b.clinicalAt)).toISOString(), reason: d.versionNumber > 1 ? String(b.correctionReason) : '', quotations, savedAt: MINE }
    this.drafts[encounterId] = next
    return json({ revision: next.revision, lastDraftedAt: MINE, clinicalAtOutsideServiceDate: false, quotations })
  }
  private records(encounterId: string): Response {
    const d = this.drafts[encounterId]
    const first = { recordId: 'r-1', versionId: 'v-1', versionNumber: 1, author: me, finalizedAt: NOW, finalizedBy: me, clinicalAt: acceptedAt, lastDraftedAt: NOW, ...before, voiding: null, rewriteOf: null, quotations: [], addenda: [] }
    return json({
      encounterId, patientId: patientOf[encounterId]!.patientId, otherDrafts: [],
      finalizedVersions: encounterId !== 'e-1' ? [] : this.finalized.length > 0 ? this.finalized : d != null && d.versionNumber > 1 ? [first] : [],
      myDrafts: d == null ? [] : [{
        recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, revision: d.revision, clinicalAt: d.clinicalAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: d.savedAt, ...d.soap, quotations: d.quotations,
        baseVersionId: d.versionNumber > 1 ? 'v-1' : null, correctionReason: d.versionNumber > 1 ? d.reason : null, rewriteOf: d.rewriteOf,
      }],
    })
  }
  protected override exam(call: Call): Response {
    const { method, path, body } = call
    if (path === '/api/encounters') return json({ serviceDate: '2026-12-12', serverNow: NOW, items: [encounterRow('e-1', haruko), encounterRow('e-3', haruko, { acceptedAt: afternoon }), encounterRow('e-2', haruko2)] })
    if (path === '/api/record-templates') return json({ templates: [template] })
    if (path === '/api/record-templates/t-1') return json({ ...template, items: [{ section: 'plan', kind: 'text', body: TEMPLATE_TEXT, label: null, selection: null, choices: [], unit: null, decimalPlaces: null }] })
    if (/\/quotation-candidates$/.test(path)) return json({ patientId: 'p-1', preinterviewMeasurements: ['m-high', 'm-low', 'm-pulse', 'm-weight'].map(measurement), labValues: [], preinterviewTruncated: false, labTruncated: false })
    if (isPut(call)) return this.saveDraft(call)
    if (method === 'POST' && /\/(finalize|discard)$/.test(path)) {
      const found = this.check(body, path)
      if (found instanceof Response) return found
      const { encounterId, draft: d } = found
      this.drafts[encounterId] = null
      if (path.endsWith('discard')) {
        this.discarded.push(d.recordId)
        return json({ recordId: d.recordId, versionNumber: d.versionNumber, discardedAt: MINE })
      }
      this.finalized.push({ recordId: d.recordId, versionId: `v-${d.versionNumber}`, versionNumber: d.versionNumber, author: me, finalizedAt: MINE, finalizedBy: me, clinicalAt: d.clinicalAt, lastDraftedAt: d.savedAt, ...d.soap, voiding: null, rewriteOf: null, quotations: d.quotations, addenda: [] })
      return json({ recordId: d.recordId, versionId: `v-${d.versionNumber}`, versionNumber: d.versionNumber, finalizedAt: MINE, encounterStatus: 'examination_finished' })
    }
    const at = /^\/api\/encounters\/(e-[123])(?:\/([a-z-]+))?$/.exec(path)
    if (at === null) return super.exam(call)
    const encounterId = at[1]!
    const own = { encounterId, patientId: patientOf[encounterId]!.patientId }
    switch (at[2]) {
      case undefined:
        return json(encounterDetail(encounterId, patientOf[encounterId]!, {
          acceptedAt: encounterId === 'e-3' ? afternoon : acceptedAt, statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, openWork: [], revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null },
        }))
      case 'records': {
        if (method === 'GET') return this.records(encounterId)
        const open = this.drafts[encounterId]
        if (open != null) return problem(409, 'open-draft-exists', { recordId: open.recordId })
        this.drafts[encounterId] = draftOf({ recordId: 'r-1', revision: 1, soap: blank, savedAt: MINE })
        return json({ recordId: 'r-1', revision: 1 }, 201)
      }
      case 'preinterviews':
        return json({ ...own, preinterviews: [{ preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, measuredAt, recordedAt: measuredAt, recordedBy: nurse, profession: 'nurse', interview: null, withheld: false, voiding: null, measurements: ['m-high', 'm-low', 'm-pulse', 'm-weight'].map((id) => ({ ...measurement(id), measurementId: id, itemId: `i-${id}` })) }] })
      case 'prescriptions':
        return json({ ...own, finalized: [], myDrafts: [], otherDrafts: [] })
      case 'lab-orders':
        return json({ ...own, finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], due: [] })
      case 'diseases':
        return json({ ...own, current: [], cancelled: [] })
      case 'next-visit-guide':
        return json(guideRead(encounterId))
      case 'previous-visits': {
        const none = { serviceDate: null, encounterIds: [], skippedEncounterCount: 0 }
        return json({ ...own, serviceDate: '2026-12-12', serviceDateIsToday: true, readAt: NOW, hasLaterVisits: false, omittedItemTypes: [], previous: { visit: none, records: none, prescriptions: none }, visits: [], referencedVisits: [], nextBefore: null })
      }
      default:
        return super.exam(call)
    }
  }
}
export const isPut = (c: Call) => c.method === 'PUT' && /^\/api\/records\/[^/]+\/draft$/.test(c.path)
export const isRead = (c: Call) => c.method === 'GET' && c.path === '/api/encounters/e-1/records'

// ---- セッションの口（ログイン・ロック・ログアウト）。ロック中は、業務の口が 403 を返す ----

export class Sessions {
  who: Session | null
  locked = false
  /** 次の再認証で入る利用者。 */
  loginAs: Session
  constructor(who: Session) {
    this.who = who
    this.loginAs = who
  }
  answer(c: { readonly path: string }): Response | undefined {
    const done = () => new Response(null, { status: 204 })
    const who = this.who
    switch (c.path) {
      case '/api/auth/session':
        return who === null ? json({}, 401) : json(this.locked ? { locked: true, userId: who.userId, tenantCode: who.tenantCode } : who)
      case '/api/auth/lock':
        this.locked = true
        return done()
      case '/api/auth/logout':
        this.who = null
        this.locked = false
        return done()
      case '/api/auth/login':
        this.who = this.loginAs
        this.locked = false
        return json(this.who)
      case '/api/auth/activity':
        return done()
    }
    if (who === null) return problem(401, 'unauthorized')
    return this.locked ? problem(403, 'session-locked') : undefined
  }
}
export const idleSeconds = 600
export const doctorHere: Session = { ...doctorSession, staffId: 'd-1', tenantCode: 'kakuu-01', idleTimeoutSeconds: idleSeconds, environment: null }
export const otherDoctor: Session = { ...doctorHere, userId: 'dev-doctor-2', staffId: 'd-2', displayName: '架空 二郎' }

// ---- 画面を出す ----

/** 応答の扱い（読み取り・照らし・描画・効果）が終わるまで待つ。自動の保存の3秒には届かない。 */
export const settle = async () => {
  for (let i = 0; i < 8; i++) await act(async () => void (await vi.advanceTimersByTimeAsync(10)))
}
/** 時間を進める（長い待ちを1つの act に入れると、描き直しが止まるので分ける）。 */
export const pass = async (ms: number) => {
  for (let left = ms; left > 0; left -= 250) await act(async () => void (await vi.advanceTimersByTimeAsync(Math.min(250, left))))
  await settle()
}
/** 最後の入力から3秒の自動の保存と、その続き。 */
export const autosave = () => pass(3300)

export function startClock() {
  vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(START) })
}
export function serveDesk(desk: MergeDesk): MergeDesk {
  startClock()
  vi.stubGlobal('fetch', vi.fn(desk.send))
  return desk
}
let flush: (() => Promise<unknown>) | null = null
/** 画面を離れる前の保存（Workspace が呼ぶもの）。 */
export const leaveSave = async () => {
  await act(async () => void (await flush!()))
  await settle()
}
/** 診察画面だけを出す。 */
export async function openExam(desk: MergeDesk, { quotes = false }: { quotes?: boolean } = {}) {
  serveDesk(desk)
  const view = render(<ExamScreen encounterId="e-1" patient={haruko as unknown as PatientDetail} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={(f) => (flush = f)} canReadPreinterview={quotes} />)
  await waitFor(() => expect(field('subjective').readOnly).toBe(false))
  if (quotes) await screen.findByRole('button', { name: /^O欄に引用　血圧/ })
  await settle()
  return view
}
const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const goReception = () => fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
/** 受付一覧にいるところから、その受付の診察画面を開く。 */
export async function openVisit(...marks: string[]) {
  const row = await waitFor(() => {
    const hit = screen.getAllByRole('row').filter((r) => marks.every((m) => squeeze(r.textContent).includes(squeeze(m))))
    expect(hit, `受付一覧の「${marks.join('・')}」の行`).toHaveLength(1)
    return hit[0]!
  })
  fireEvent.click(row)
  fireEvent.click(await within(screen.getByRole('region', { name: '選んだ行の操作' })).findByRole('button', { name: '診察画面を開く' }))
  await waitFor(() => expect(field('subjective').readOnly).toBe(false))
  await settle()
}
/** 業務の枠ごと出し、患者1（09:55 の受付）の診察画面を開く。 */
export async function openDesk(desk: MergeDesk) {
  serveDesk(desk)
  const onLogout = vi.fn(async () => undefined)
  render(<Workspace session={doctorSession} patient={null} onUnauthorized={() => undefined} onForbidden={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  goReception()
  await openVisit('09:55', haruko.name)
  expect(field('subjective').value).toBe(before.subjective)
  return { onLogout }
}
/** ログインした状態のアプリ全体を出す。 */
export async function openApp(desk: MergeDesk) {
  resetBoundUser()
  desk.sessions = new Sessions(doctorHere)
  serveDesk(desk)
  const reloadPage = vi.fn()
  render(<App reloadPage={reloadPage} />)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  goReception()
  await openVisit('09:55', haruko.name)
  return { sessions: desk.sessions, reloadPage }
}

// ---- 欄・ボタン・知らせ ----

export function field(name: Name): HTMLTextAreaElement {
  const el = document.getElementById(`soap-${name}`)
  if (!(el instanceof HTMLTextAreaElement)) throw new Error(`${labels[name]} の欄がない`)
  return el
}
export const four = (): Soap => ({ subjective: field('subjective').value, objective: field('objective').value, assessment: field('assessment').value, plan: field('plan').value })
export const reasonField = () => document.getElementById('correction-reason') as HTMLTextAreaElement
/** 打つ。複数の欄を続けて書くときは、欄を離れたときの保存が間に入らないよう、最後の欄に先にフォーカスを置く。 */
export function write(over: Partial<Soap>) {
  const at = names.filter((n) => over[n] !== undefined)
  for (const n of at) expect(field(n).readOnly, `${labels[n]} の欄に書ける`).toBe(false)
  act(() => field(at.at(-1)!).focus())
  for (const n of at) fireEvent.change(field(n), { target: { value: over[n] } })
}
/** 診療の日時の時刻を直す（欄を開く）。 */
export async function writeClock(time: string) {
  if (screen.queryByLabelText('時刻') === null) await press('直す')
  fireEvent.change(screen.getByLabelText('時刻'), { target: { value: time } })
  await settle()
}
export const button = (name: string | RegExp) => screen.queryByRole<HTMLButtonElement>('button', { name })
export const cannotPress = (b: HTMLButtonElement | null) => b === null || b.disabled || b.getAttribute('aria-disabled') === 'true'
export async function press(name: string | RegExp, scope: HTMLElement = document.body) {
  const b = within(scope).getByRole<HTMLButtonElement>('button', { name })
  expect(cannotPress(b), `［${String(name)}］を押せる`).toBe(false)
  fireEvent.click(b)
  await settle()
}
export const pressSave = () => press('下書きを保存する')
export const text = (el: Element = document.body) => squeeze(el.textContent)
export const has = (part: string) => text().includes(squeeze(part))
export const dialogs = () => screen.queryAllByRole('dialog')
export const notBody = () => expect(document.activeElement === null || document.activeElement === document.body, 'フォーカスが body に落ちた').toBe(false)

/** 知らせの文（頭の「注意」などを除く。知らせの中の知らせは数えない）。 */
export const noticeTexts = (kind?: '注意') =>
  [...document.querySelectorAll<HTMLElement>('.notice, [data-kind]')]
    .filter((n) => n.querySelector('.notice, [data-kind]') === null)
    .map((n) => text(n))
    .filter((t) => kind === undefined || t.startsWith(kind))
    .map((t) => t.replace(/^(注意|エラー|完了|お知らせ)：?/, ''))
/** その文だけの注意が1つ出ている。 */
export const expectNotice = (words: string) => expect(noticeTexts('注意').filter((t) => t === squeeze(words)), `注意「${words}」だけの知らせ。今の知らせ：${noticeTexts().join(' / ')}`).toHaveLength(1)
export const noticeWith = (part: string) => noticeTexts().filter((t) => t.includes(squeeze(part)))

/** 欄の印「別の画面の内容（10:35）」が付いている、4欄と訂正の理由（C3）。 */
export const markedFields = (clock = '10:35'): string[] => {
  const boxes = [...names.map((n) => [labels[n], document.getElementById(`soap-${n}`)] as const), ['訂正の理由', document.getElementById('correction-reason')] as const]
  return boxes.flatMap(([label, el]) => {
    if (el === null) return []
    let around: Element = el
    while (around.parentElement !== null && around.parentElement.querySelectorAll('textarea, input').length === 1) around = around.parentElement
    return text(around).includes(`別の画面の内容（${clock}）`) ? [label] : []
  })
}

// ---- 両方で変わった欄を選ぶ（C1・C2） ----

const suffix = '：両方で変わった欄'
/** 並んでいる、選ぶ欄の名前（上から）。 */
export const choices = () => screen.queryAllByRole('group').map((g) => g.getAttribute('aria-label') ?? '').filter((n) => n.endsWith(suffix)).map((n) => n.slice(0, -suffix.length))
export const choice = (label: string) => screen.getByRole('group', { name: `${label}${suffix}` })
export const sides = (label: string) => {
  const both = within(choice(label)).getAllByRole<HTMLButtonElement>('button').filter((b) => b.hasAttribute('aria-pressed'))
  expect(both, `${label} の、左右の選ぶボタン`).toHaveLength(2)
  return { other: both[0]!, mine: both[1]! }
}
export async function pick(label: string, side: 'other' | 'mine') {
  fireEvent.click(sides(label)[side])
  await settle()
  expect([sides(label).other, sides(label).mine].map((b) => b.getAttribute('aria-pressed'))).toEqual(side === 'other' ? ['true', 'false'] : ['false', 'true'])
}
export const resumeName = '選んだ内容で書き続ける'
export const resume = () => press(resumeName)

// ---- 選ばなかった文（C4） ----

/** 残っている、選ばなかった文の知らせ（上から）。 */
export const keptTexts = () =>
  screen.queryAllByRole('button', { name: /^選ばなかった文を消す/ }).map((b) => text(b.closest('.notice, [data-kind]')!).replace(/^注意：?/, ''))
export const keptLead = (from: string) => squeeze(`選ばなかった文（${from}）です。記録には入っていません。ロックで消えるので、要る文は先に写してください。`)
export const fromOther = (clock = '10:35') => `別の画面で ${clock} に保存したもの`
export const fromMine = 'この画面で書いたもの'

/** 残した文を1件消す（上から index 番目）。 */
export async function eraseKept(index = 0) {
  fireEvent.click(screen.getAllByRole('button', { name: /^選ばなかった文を消す/ })[index]!)
  const dialog = await screen.findByRole('dialog', { name: '選ばなかった文を消す' })
  fireEvent.click(within(dialog).getByRole('button', { name: /消す$/ }))
  await settle()
}

// ---- 確定・破棄・テンプレート ----

export const toFinalize = '内容を確かめて確定する'
/** 確定の窓の［確定する］（訂正では［訂正を確定する］）。 */
export async function finalizeInDialog() {
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /確定する$/ }))
  await settle()
}
export async function discardNow() {
  await press('下書きを破棄する')
  const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
  fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
  await settle()
}
export const undoName = '入れる前に戻す'
/** P にテンプレートの文を足す。 */
export async function insertTemplate() {
  await press('テンプレート')
  const dialog = await screen.findByRole('dialog', { name: 'テンプレートを記録に入れる' })
  await settle()
  fireEvent.click(within(dialog).getByRole('option', { name: /計画の型（架空）/ }))
  await settle()
  fireEvent.click(within(dialog).getByRole('checkbox', { name: 'この文を入れる' }))
  await press('記録に入れる', dialog)
  expect(field('plan').value).toBe(`${before.plan}\n${TEMPLATE_TEXT}`)
  expect(button(undoName)).not.toBeNull()
  expect(text()).toMatch(/＋\d+行/)
}

// ---- ロック ----

export const idle = () => act(async () => void (await vi.advanceTimersByTimeAsync(idleSeconds * 1000 + 1000)))
export const lockScreen = () => screen.findByRole('dialog', { name: '画面ロック' })
export async function reauthenticate() {
  const dialog = await lockScreen()
  await settle()
  fireEvent.change(within(dialog).getByLabelText('パスワード'), { target: { value: '架空の値' } })
  fireEvent.change(within(dialog).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '再認証' }))
  await settle()
}
export async function unlock() {
  await reauthenticate()
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
}
export const lostText = (which: '診察' | '栄養指導') => `${which}の記録に、まだ選んでいない欄か、選ばなかった文がありました。画面のロックで消えています。記録を開き直して、要る文が入っているか確かめてください。`
/** ロックで消えたことの知らせ（文の前半で探す。後ろの言い回しは expectLost が照らす）。 */
export const lostNotices = (which: '診察' | '栄養指導') => screen.queryAllByRole('status').filter((n) => text(n).includes(squeeze(`${which}の記録に、まだ選んでいない欄か、選ばなかった文がありました。`)))

if (expect.getState().testPath?.endsWith('draftMergeKit.test.tsx') === true)
  describe('#1598 の試験の部品（偽のサーバー）', () => {
    it('患者・受付・版・試み・revision の違う保存・確定・破棄を、本物と同じ符号で断り、断ったときは何も変えない。止めた答えは、届いたときの状態で返る', async () => {
      const desk = serveDesk(new MergeDesk())
      const send = async (method: string, path: string, body: Json) => {
        const r = await desk.send(path, { method, body: JSON.stringify(body) })
        return [r.status, String(((await r.json()) as Json).type ?? '').replace('urn:zero:problem:', '')]
      }
      const own = { patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1, expectedRevision: 3, clinicalAt: acceptedAt, ...before }
      for (const what of ['draft', 'finalize', 'discard']) {
        const go = (over: Json) => send(what === 'draft' ? 'PUT' : 'POST', `/api/records/r-1/${what}`, { ...own, ...over })
        expect(await go({ patientId: 'p-2' })).toEqual([409, 'record-context-mismatch'])
        expect(await go({ encounterId: 'e-2' })).toEqual([409, 'record-context-mismatch'])
        expect(await go({ encounterId: 'e-3' })).toEqual([409, 'draft-not-found'])
        expect(await go({ attemptNumber: 2 })).toEqual([409, 'draft-not-found'])
        expect(await go({ expectedRevision: 2 })).toEqual([409, 'draft-revision-conflict'])
      }
      expect(desk.draft).toEqual(draftOf())
      desk.otherSaves({ assessment: '別の画面の評価' })
      expect(desk.draft).toMatchObject({ revision: 4, soap: { ...before, assessment: '別の画面の評価' }, savedAt: FIRST })
      const held = desk.stop(isPut)
      const answer = send('PUT', '/api/records/r-1/draft', { ...own, plan: '遅れて届く答え' })
      await settle()
      await held.release()
      expect(await answer).toEqual([409, 'draft-revision-conflict'])
      expect(await send('PUT', '/api/records/r-1/draft', { ...own, expectedRevision: 4 })).toEqual([200, ''])
      desk.otherDiscards()
      expect(await send('PUT', '/api/records/r-1/draft', { ...own, expectedRevision: 5 })).toEqual([409, 'draft-discarded'])
      expect(await send('POST', '/api/encounters/e-2/records', { patientId: 'p-2' })).toEqual([409, 'open-draft-exists'])
    })
  })
