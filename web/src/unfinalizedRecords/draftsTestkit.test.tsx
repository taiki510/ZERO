// 記録の下書きの一覧と、診察画面が出す下書きの決め方の試験（RD-1〜RD-17）が使う、偽のサーバーと画面の操作（docs/specs/unfinalized-records.md 12.10。#1599）。
// 下書きは、サーバーと同じように、保存・確定・破棄・次の訂正で変わる（別のタブでした操作も、ここを直に呼んで作る）。架空の患者・職員だけを使う。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import type { Session } from '../auth/session'

export type Json = Record<string, unknown>
export type Answer = Response | Promise<Response>

export const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

/** 画面の今日は 2026/12/12（土）。前の日の受付は 12/03（木）。 */
export const now = '2026-12-12T01:20:00Z'
export const today = '2026-12-12'
export const earlier = '2026-12-03'

export const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const otherDoctor = { staffId: 'd-2', displayName: '架空 二子' }

/** taro と taroh は同じ読みの2人。 */
export const patients = {
  taro: { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false },
  taroh: { patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false },
} as const
export type Who = keyof typeof patients

/** 受付：e-1・e-2 は太郎（前の日と今日）、e-3 は同じ読みの太朗（前の日）。 */
export const encounters: Record<string, { who: Who; serviceDate: string; acceptedAt: string }> = {
  'e-1': { who: 'taro', serviceDate: earlier, acceptedAt: '2026-12-03T01:20:00Z' },
  'e-2': { who: 'taro', serviceDate: today, acceptedAt: '2026-12-12T00:55:00Z' },
  'e-3': { who: 'taroh', serviceDate: earlier, acceptedAt: '2026-12-03T02:30:00Z' },
}

export type FakeDraft = {
  recordId: string
  encounterId: string
  recordType: string
  versionNumber: number
  attemptNumber: number
  revision: number
  subjective: string
  clinicalAt: string
}

export const draft = (over: Partial<FakeDraft> & Pick<FakeDraft, 'recordId' | 'encounterId' | 'subjective'>): FakeDraft => ({
  recordType: 'physician_soap',
  versionNumber: 1,
  attemptNumber: 1,
  revision: 1,
  clinicalAt: encounters[over.encounterId]!.acceptedAt,
  ...over,
})

/** 同じ受付の2件：先頭は新しい記録の下書き（r-new）、2件目は訂正の下書き（r-fix。第2版）。 */
export const twoDrafts = (encounterId = 'e-1') => [
  draft({ recordId: 'r-new', encounterId, subjective: '新しい記録の書きかけ' }),
  draft({ recordId: 'r-fix', encounterId, subjective: '訂正の書きかけ', versionNumber: 2 }),
]

const physicianPermissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.history.read', 'record.history.read.view', 'record.physician.write', 'record.physician.write.view']
export const session = (over: Partial<Session> = {}): Session => ({ userId: 'dev-doctor', tenantCode: 'kakuu-01', displayName: '架空 一郎', roles: ['physician'], permissions: physicianPermissions, idleTimeoutSeconds: 600, environment: null, ...over })
export const nutritionistOnly = session({ userId: 'dev-nutritionist', displayName: '架空 栄子', roles: ['dietitian'], permissions: ['patient.basic.read', 'appointment.manage.view', 'record.nutrition.write', 'record.nutrition.write.view'] })
export const adminOnly = session({ userId: 'dev-admin', displayName: '架空 管理', roles: ['administrator'], permissions: ['record.unfinalized.read_all'] })

const soap = { subjective: '', objective: '', assessment: '', plan: '' }
const withAge = (w: Who) => ({ ...patients[w] })

export class Server {
  calls: { method: string; url: string; body: Json }[] = []
  drafts: FakeDraft[] = []
  finalized: { recordId: string; encounterId: string; versionNumber: number; subjective: string }[] = []
  /** いまログインしている利用者。 */
  user: Session
  locked = false
  /** 別の利用者が別のタブでログインした後（前の画面の要求はすべて 401）。 */
  switched = false
  status = 'examination_finished'
  /** 場面ごとに差し替える答え。undefined なら、ふつうに答える。 */
  over: (method: string, url: string, body: Json) => Answer | undefined = () => undefined

  /** 読みの答えを止める（over と別に置く。操作の答えを差し替えながら、続く読み直しだけを遅らせる）。 */
  holdRead: (url: string) => Answer | undefined = () => undefined

  constructor(drafts: FakeDraft[] = [], user: Session = session()) {
    this.drafts = drafts
    this.user = user
    for (const d of drafts) if (d.versionNumber > 1) this.finalized.push({ recordId: d.recordId, encounterId: d.encounterId, versionNumber: d.versionNumber - 1, subjective: `確定した第${d.versionNumber - 1}版の文` })
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      this.calls.push({ method, url, body })
      return (await (method === 'GET' ? this.holdRead(url) : undefined)) ?? (await this.over(method, url, body)) ?? this.answer(method, url, body)
    }))
  }

  countOf = (url: string, method = 'GET') => this.calls.filter((c) => c.url === url && c.method === method).length
  saves = () => this.calls.filter((c) => c.method === 'PUT' && /\/draft$/.test(c.url))
  find = (recordId: string) => this.drafts.find((d) => d.recordId === recordId)
  /** 別の画面での確定・破棄（この画面からの確定・破棄も、ここを通る）。 */
  finalize(recordId: string) {
    const d = this.find(recordId)!
    this.drafts = this.drafts.filter((x) => x !== d)
    this.finalized.push({ recordId, encounterId: d.encounterId, versionNumber: d.versionNumber, subjective: d.subjective })
  }
  discard(recordId: string) {
    this.drafts = this.drafts.filter((d) => d.recordId !== recordId)
  }

  private myRow(d: FakeDraft): Json {
    const e = encounters[d.encounterId]!
    return { recordId: d.recordId, recordType: d.recordType, versionNumber: d.versionNumber, clinicalAt: d.clinicalAt, lastDraftedAt: d.clinicalAt, encounter: { encounterId: d.encounterId, serviceDate: e.serviceDate }, patient: withAge(e.who) }
  }

  private records(encounterId: string): Json {
    const here = this.drafts.filter((d) => d.encounterId === encounterId)
    return {
      encounterId,
      patientId: patients[encounters[encounterId]!.who].patientId,
      finalizedVersions: this.finalized
        .filter((f) => f.encounterId === encounterId)
        .map((f) => ({
          recordId: f.recordId, versionId: `${f.recordId}-v${f.versionNumber}`, versionNumber: f.versionNumber, author: doctor, finalizedAt: now, finalizedBy: doctor, clinicalAt: encounters[encounterId]!.acceptedAt, lastDraftedAt: now,
          ...soap, subjective: f.subjective, voiding: null, rewriteOf: null, quotations: [], addenda: [],
        })),
      myDrafts: here.map((d) => ({
        recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, revision: d.revision, clinicalAt: d.clinicalAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: d.clinicalAt,
        ...soap, subjective: d.subjective, baseVersionId: d.versionNumber > 1 ? `${d.recordId}-v${d.versionNumber - 1}` : null, correctionReason: d.versionNumber > 1 ? '架空の訂正の理由' : null, rewriteOf: null, quotations: [],
        ...(d.recordType === 'physician_addendum' ? { addendumOf: { recordId: 'r-origin', versionNumber: 1 } } : {}),
      })),
      otherDrafts: [],
    }
  }

  private answer(method: string, url: string, body: Json): Response {
    if (url === '/api/auth/session') {
      if (this.switched) return problem(401, 'session-user-mismatch')
      return json(this.locked ? { locked: true, userId: this.user.userId, tenantCode: this.user.tenantCode } : this.user)
    }
    if (url === '/api/auth/lock') this.locked = true
    if (url === '/api/auth/login') {
      this.locked = false
      return json(this.user)
    }
    if (url.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    if (this.switched) return problem(401, 'session-user-mismatch')
    if (this.locked) return problem(403, 'session-locked')
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-01-01T00:00:00Z', applicationVersion: '0' })

    if (url === '/api/unfinalized-records/count') return json({ count: this.drafts.length })
    if (url === '/api/unfinalized-records') return json({ items: this.drafts.map((d) => this.myRow(d)), total: this.drafts.length, truncated: false })

    const patient = /^\/api\/patients\/(p-\d)(\?.*)?$/.exec(url)
    if (patient !== null && method === 'GET') {
      const p = Object.values(patients).find((x) => x.patientId === patient[1])!
      return json({
        ...p, demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-01-01T00:00:00Z', recordedBy: doctor }, postalCode: null, address: null, phone: null,
        registeredAt: '2026-01-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
      })
    }
    if (url === '/api/encounters' && method === 'GET')
      return json({
        serviceDate: today, serverNow: now,
        items: [{
          encounterId: 'e-2', status: this.status, ...patients.taro, acceptedAt: encounters['e-2']!.acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return',
          billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false }, labDueCount: 0, nextVisitGuide: null, nextVisitLabCount: 0, nextAppointment: null,
        }],
      })
    const encounter = /^\/api\/encounters\/(e-\d)(\/records)?(\?.*)?$/.exec(url)
    if (encounter !== null && method === 'GET') {
      const e = encounters[encounter[1]!]!
      if (encounter[2] !== undefined) return json(this.records(encounter[1]!))
      return json({ encounterId: encounter[1], patientId: patients[e.who].patientId, serviceDate: e.serviceDate, acceptedAt: e.acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: otherDoctor, visitKind: 'return', status: this.status })
    }
    const record = /^\/api\/records\/([^/]+)\/(draft|finalize|discard)$/.exec(url)
    if (record !== null) {
      const d = this.find(record[1]!)
      if (d === undefined) return problem(409, 'draft-already-finalized')
      if (record[2] === 'draft') {
        d.subjective = String(body.subjective)
        d.revision++
        return json({ recordId: d.recordId, revision: d.revision, lastDraftedAt: now, clinicalAtOutsideServiceDate: false, quotations: [] })
      }
      if (record[2] === 'discard') {
        this.discard(d.recordId)
        return json({ discardedAt: now })
      }
      this.finalize(d.recordId)
      return json({ versionId: `${d.recordId}-v${d.versionNumber}`, versionNumber: d.versionNumber, finalizedAt: now, encounterStatus: 'examination_finished' })
    }
    return json({}, 404)
  }
}

/** 届けるまで止めておく応答（頼まれた順に届ける）。 */
export const held = () => {
  const waiting: ((r: Answer) => void)[] = []
  return {
    reply: () => new Promise<Response>((r) => void waiting.push(r)),
    asked: (n = 1) => waitFor(() => expect(waiting.length, '止める要求が、まだ送られていない').toBe(n)),
    deliver: async (answer: Answer) => {
      await act(async () => waiting.shift()!(answer))
      await settle()
    },
  }
}

// ───────── 画面の操作と照らし ─────────

export const settle = (ms = 30) => act(async () => new Promise((r) => setTimeout(r, ms)))
export const main = () => screen.getByRole('main')
export const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const press = async (name: string | RegExp, scope: HTMLElement = document.body) => {
  const b = within(scope).getByRole('button', { name })
  b.focus()
  fireEvent.click(b, { detail: 1 })
  await settle()
}
export const go = (name: string | RegExp) => press(name, nav())
export const draftsNav = () => within(nav()).queryByRole('button', { name: /^記録の下書き/ })
export const openDrafts = async () => {
  await go(/^記録の下書き/)
  await screen.findByRole('heading', { name: '記録の下書き' })
  await settle()
}
export const rows = () => within(main()).queryAllByRole('row').slice(1)
export const selectedRows = () => rows().filter((r) => r.getAttribute('aria-selected') === 'true')
export const openButton = () => within(main()).getByRole<HTMLButtonElement>('button', { name: '患者を開いて続きを書く' })
/** 一覧の行を名前（患者ID・種類・状態を含む）で選んで開く。 */
export const openRow = async (name: RegExp) => {
  fireEvent.click(within(main()).getByRole('row', { name }))
  await press('患者を開いて続きを書く')
  await S()
}
export const S = () => screen.findByRole<HTMLTextAreaElement>('textbox', { name: /^S（患者の訴え）/ })
export const text = () => document.body.textContent
/** 知らせ（種類を問わない）の文。 */
export const notices = () => [...main().querySelectorAll<HTMLElement>('.notice, [data-kind]')].map((n) => n.textContent)
export const moreDraftsNotice = () => notices().filter((t) => t.includes('あなたの記録の下書きがほかに'))

export const NEW_ROW = /下書き$/
export const FIX_ROW = /訂正の下書き（第2版）$/

export async function start(server: Server, props: { reloadPage?: () => void } = {}) {
  render(<App {...props} />)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
  return server
}

export const reauthenticate = async (server: Server, as: Session = server.user) => {
  const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
  await settle()
  server.user = as
  fireEvent.change(within(dialog).getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
  fireEvent.change(within(dialog).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
  await press('再認証', dialog)
}

describe('記録の下書きの試験の部品（#1599）', () => {
  afterEach(() => vi.unstubAllGlobals())
  it('偽のサーバーは、保存・確定・破棄で一覧・件数・受付の記録をそろえて変え、片付いた下書きへの保存を断る', async () => {
    const server = new Server(twoDrafts())
    const read = async (url: string) => (await (await fetch(url)).json()) as Json
    const ids = async () => [((await read('/api/unfinalized-records')).items as Json[]).map((i) => i.recordId), ((await read('/api/encounters/e-1/records')).myDrafts as Json[]).map((d) => d.recordId), (await read('/api/unfinalized-records/count')).count]
    expect(await ids()).toEqual([['r-new', 'r-fix'], ['r-new', 'r-fix'], 2])
    const save = (id: string) => fetch(`/api/records/${id}/draft`, { method: 'PUT', body: JSON.stringify({ subjective: '書き足し' }) })
    expect((await save('r-new')).status).toBe(200)
    expect(server.find('r-new')!.subjective).toBe('書き足し')
    server.finalize('r-fix')
    expect(await ids()).toEqual([['r-new'], ['r-new'], 1])
    expect((await save('r-fix')).status).toBe(409)
    server.discard('r-new')
    expect(await ids()).toEqual([[], [], 0])
    server.switched = true
    expect((await fetch('/api/unfinalized-records')).status).toBe(401)
  })
})
