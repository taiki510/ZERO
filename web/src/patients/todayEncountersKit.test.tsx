// #1302（患者の基本情報に「今日の受付」を出す。リスクA）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/patient-today-encounters.md（v0.4）。応答の形は同じ文書の4節、予約の応答は今のサーバー（appointments.md 7.1）から写した。
// 業務の枠（Workspace）を描き、「患者を探す」か予約一覧から患者を開く。部品や状態の持ち方には触れない。
// 名前：CI のジョブの選び方（scripts/ci-select-jobs.sh）が web/src の *.test.* でないファイルを実装と数えるので、試験だけが使うこの部品も *.test.tsx にし、
// 末尾に偽のサーバー自身の試験を置く（web/src/questionnaires/testkit.test.tsx と同じ形）。架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'
import { Button } from '../ui'

export { json, problem }
export type Json = Record<string, unknown>
export type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

// 同じ読みで氏名の1字と生年月日が違う2人（太郎・太朗）、同一人物の疑いの印が付いた2人（花子・春子）、印のない次郎、外した印だけが残る秋子。
export const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
export const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' }
export const hanako: Patient = { patientId: 'p-3', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
export const haruko: Patient = { patientId: 'p-4', patientNumber: '12373', name: '試験　春子', nameKana: 'シケン　ハルコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
export const jiro: Patient = { patientId: 'p-5', patientNumber: '12381', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1960-07-07', age: 66, sex: 'male' }
export const akiko: Patient = { patientId: 'p-6', patientNumber: '12399', name: '試験　秋子', nameKana: 'シケン　アキコ', birthDate: '1971-09-09', age: 55, sex: 'female' }
export const all = [taro, taro2, hanako, haruko, jiro, akiko]
const linkedWith = new Map([
  [hanako, haruko],
  [haruko, hanako],
])

export const num7 = (p: Patient) => p.patientNumber.padStart(7, '0')
const clerkStaff = { staffId: 's-1', displayName: '試験 事務' }
export const ichiro = { staffId: 'd-1', displayName: '試験 一郎' }
export const niro = { staffId: 'd-2', displayName: '試験 二郎' }
export const internal = { id: 'dep-1', code: '01', name: '内科' }
export const diabetes = { id: 'dep-3', code: '03', name: '糖尿病内科' }
/** サーバーの今日は 2026/12/06（日）。試験を流す端末の日付と違う日にしておく。 */
export const TODAY = '2026-12-06'
export const TODAY_TEXT = '2026/12/06（日）'

const identity = (p: Patient) => ({ ...p, hasSameKana: all.some((o) => o !== p && o.nameKana === p.nameKana), hasActiveIdentityLink: linkedWith.has(p) })
const link = (other: Patient, removal: Json | null) => ({ linkId: `l-${other.patientId}`, otherPatient: identity(other), reason: '試験の印', createdAt: '2026-12-01T00:00:00Z', createdBy: clerkStaff, removal })
const detailOf = (p: Patient) => ({
  ...identity(p),
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerkStaff },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: clerkStaff,
  identityLinks: linkedWith.has(p) ? [link(linkedWith.get(p) as Patient, null)] : [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: p === akiko ? [link(jiro, { removedAt: '2026-12-02T00:00:00Z', removedBy: clerkStaff, reason: '別の人と分かった' })] : [],
})

// ---- 応答の形（設計メモ4節） ----

/** 今日の受付の1件。time は日本時間の HH:mm。 */
export const enc = (encounterId: string, time: string, over: Json = {}): Json => ({
  encounterId, acceptedAt: new Date(`${TODAY}T${time}:00+09:00`).toISOString(), department: diabetes, attendingPhysician: ichiro, visitKind: 'return', status: 'accepted', appointmentId: null, ...over,
})
export const todayBody = (p: Patient, items: Json[], over: Json = {}): Json => ({ patientId: p.patientId, serviceDate: TODAY, items, ...over })
export const todayOf = (p: Patient, items: Json[], over: Json = {}) => json(todayBody(p, items, over))
export const appt = (p: Patient, over: Json = {}): Json => ({
  ...identity(p), appointmentId: `a-${p.patientId}`, serviceDate: TODAY, startTime: '10:00', durationMinutes: 15, department: internal, attendingPhysician: niro, kind: 'consultation', status: 'booked',
  overdue: false, encounterId: null, cancelReasonKind: null, hasMemo: false, lastSequence: 1, encounterMismatch: false, mismatchEncounterId: null, ...over,
})
export const appointmentsOf = (items: Json[], over: Json = {}) => json({ serverToday: TODAY, items, ...over })

// ---- 偽のサーバー ----

export type Call = { readonly method: string; readonly url: string; readonly body: Json | null }
type Reply = Response | Promise<Response>
export type Server = {
  /** 今日の受付の読み。n は全体で何回目か（0から）、reason は accessReason。答えなければ0件。 */
  today?: (p: Patient, n: number, reason: string | null) => Reply | undefined
  /** 患者の予約の読み（画面C）。n は全体で何回目か。答えなければ0件。 */
  booked?: (p: Patient, n: number) => Reply | undefined
  /** 予約一覧の行。 */
  list?: Json[]
  detail?: (p: Patient) => Reply | undefined
  post?: (url: string, body: Json, n: number) => Reply | undefined
  labels?: Json
}

const TODAY_PATH = /^\/api\/patients\/(p-\d)\/encounters\/today(?:\?(.*))?$/

export function fakeServer(server: Server = {}): Call[] {
  const calls: Call[] = []
  let reads = 0
  let bookedReads = 0
  let posted = 0
  const byId = (id: string | undefined) => all.find((x) => x.patientId === id)
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
      calls.push({ method, url, body })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/reception/options') return json({ departments: [internal, diabetes], physicians: [ichiro, niro] })
      if (url === '/api/reception/status-labels' && server.labels !== undefined) return json({ statusLabels: server.labels, statusLabelsSource: 'stored' })
      if (url === '/api/patients/search') return json({ results: all.filter((p) => Number(body?.patientNumber) === Number(p.patientNumber)).map(identity), truncated: false })
      if (method === 'POST') return server.post?.(url, body ?? {}, posted++) ?? new Response('', { status: 404 })
      if (url.startsWith('/api/appointments')) return json({ serverToday: TODAY, serverNow: '2026-12-06T01:42:00Z', date: TODAY, overdueCount: 0, mismatchCount: 0, items: server.list ?? [] })
      const today = TODAY_PATH.exec(url)
      const ofToday = byId(today?.[1])
      if (ofToday !== undefined) return server.today?.(ofToday, reads++, new URLSearchParams(today?.[2] ?? '').get('accessReason')) ?? todayOf(ofToday, [])
      const m = /^\/api\/patients\/(p-\d)(\/appointments)?(\?|$)/.exec(url)
      const p = byId(m?.[1])
      if (p === undefined) return new Response('', { status: 404 })
      if (m?.[2] !== undefined) return server.booked?.(p, bookedReads++) ?? appointmentsOf([])
      return server.detail?.(p) ?? json(detailOf(p))
    }),
  )
  return calls
}
export const defaultDetail = (p: Patient) => json(detailOf(p))

export const todayReads = (calls: readonly Call[], p?: Patient) => calls.filter((c) => TODAY_PATH.test(c.url) && (p === undefined || TODAY_PATH.exec(c.url)?.[1] === p.patientId))
export const bookedReads = (calls: readonly Call[]) => calls.filter((c) => /^\/api\/patients\/p-\d\/appointments/.test(c.url))
export const sends = (calls: readonly Call[]) => calls.filter((c) => c.method === 'POST' && c.url === '/api/encounters')

export function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  let reject: (e: unknown) => void = () => undefined
  const promise = new Promise<T>((a, b) => {
    resolve = a
    reject = b
  })
  return { promise, resolve, reject }
}

// ---- 職員（権限の表の既定。出し分けは権限で決まる） ----

export const clerkPermissions = ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'appointment.manage', 'appointment.manage.view']
export const dietitianPermissions = ['patient.basic.read', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view']
const session: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions: clerkPermissions, idleTimeoutSeconds: 600, environment: null }
export function renderWorkspace(permissions: readonly string[] = clerkPermissions) {
  const signals = { unauthorized: vi.fn(), forbidden: vi.fn() }
  // onForbidden は枠の口。403 を受けたらセッションを問い直す（患者の詳細の読みと同じ）。
  const props = { session: { ...session, permissions: [...permissions] }, patient: null, onUnauthorized: signals.unauthorized, onForbidden: signals.forbidden, onLock: () => undefined, onLogout: async () => undefined }
  render(<Workspace {...props} />)
  return signals
}

// ---- 画面の部品 ----

export const flat = (e: Element | null | undefined) => (e?.textContent ?? '').replace(/\s/g, '')
export const settle = () => act(async () => {})
export const main = () => screen.getByRole('main')
export const card = () => screen.getByRole('region', { name: /^本日/ })
export const heading = () => flat(within(card()).getAllByRole('heading')[0])
export const banner = () => screen.getByRole('region', { name: '開いている患者' })
export const findPanel = () => within(card()).findByRole('region', { name: /^受付を作る/ })
export const queryPanel = () => screen.queryByRole('region', { name: /^受付を作る/ })
export const encounterTable = () => within(card()).queryByRole('table', { name: '本日の受付（受付時刻の順）' })
export const appointmentTable = () => within(card()).queryByRole('table', { name: '本日の予約（時刻の順）' })
export const lineOf = (table: HTMLElement | null, time: string) => {
  if (table === null) throw new Error('表がない')
  const rows = within(table).getAllByRole('row').filter((r) => flat(within(r).queryAllByRole('cell')[0] ?? r.firstElementChild).startsWith(time))
  if (rows.length !== 1) throw new Error(`${time} で始まる行が ${rows.length} 件`)
  return rows[0] as HTMLElement
}
/** 札の右の端の、受付の段を開くボタン（名前は、今日の受付があると読めたときだけ変わる）。 */
export const opener = () => within(card()).getByRole('button', { name: /^(受付する|受付をもう1つ作る)$/ })
/** 受け付けるためのボタン（画面のどこにあっても）。 */
export const acceptButtons = () => screen.queryAllByRole('button', { name: /受け付ける$|^受付する$|^受付をもう1つ作る$/ })

export function buttonClass(variant: 'primary' | 'normal'): string {
  const { container, unmount } = render(<Button variant={variant}>見本</Button>)
  const c = (container.querySelector('button') as HTMLButtonElement).className
  unmount()
  return c
}
/** 本物のブラウザと同じく、押したボタンにフォーカスを置いてから押す（detail 1・2 はマウスの1・2回目、0 はキーボード）。 */
export function press(b: HTMLElement, detail = 1) {
  b.focus()
  fireEvent.click(b, { detail })
}
export const nav = (name: RegExp | string) => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先', hidden: true })).getByRole('button', { name, hidden: true }))

/** 患者を探して Enter で開く。開き終わるのを待たない。 */
export async function startOpening(p: Patient) {
  nav(/患者を探す/)
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: p.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す', hidden: true }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(num7(p)), hidden: true }), { key: 'Enter' })
}
export const opened = (p: Patient) => screen.findByRole('heading', { level: 1, name: new RegExp(`基本情報：${p.name}`) })
export async function openPatient(p: Patient) {
  await startOpening(p)
  await opened(p)
  await settle()
}
/** 予約一覧で行を選び、［患者を開いて受け付ける］で開く（段が開いた状態で始まる）。 */
export async function openFromList(p: Patient) {
  nav('予約一覧')
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(num7(p)) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開いて受け付ける' }))
  await opened(p)
  await findPanel()
  await settle()
}
export async function openPanel(): Promise<HTMLElement> {
  press(opener())
  const panel = await findPanel()
  await settle()
  return panel
}

// ---- 受付の段 ----

/** 段の送信のボタン（［やめる］・［読み直す］・相手の患者を開くボタンを除く）。 */
export const submit = (panel: HTMLElement) => within(panel).getByRole<HTMLButtonElement>('button', { name: /^(受付する|受け付ける|理由を付けて受付する|来院せずを戻して受け付ける|受け付けています…)$/ })
export function fill(panel: HTMLElement, department: { name: string } = internal) {
  fireEvent.click(within(panel).getByRole('radio', { name: department.name }))
  fireEvent.change(within(panel).getByLabelText(/^担当医/), { target: { value: niro.staffId } })
  fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
}
export const enterOn = (e: HTMLElement) => fireEvent.keyDown(e, { key: 'Enter' })

export const NONE_TEXTS = ['受付はありません', '受付はない', '受付がありません']
/** 「今日の受付はない」と読める文が、画面のどこにもない。 */
export function expectNoNone(where: string) {
  for (const t of NONE_TEXTS) expect(flat(main()), `${where}：「${t}」と出ている`).not.toContain(t)
}
export const FAILED = 'この患者の本日の受付を読み込めませんでした。受付が既にあるかどうかは分かっていません。'
export const FAILED_NEXT = '受付一覧で確かめてから受け付けてください。'
export const FAILED_BOTH = 'この患者の本日の受付と予約を読み込めませんでした。受付が既にあるかどうかは分かっていません。受付一覧と予約一覧で確かめてから受け付けてください。'
export const AGAIN = '受け付けると別の受付がもう1つでき、予診・記録・会計が分かれます。続きの診療なら［やめる］を押し、上の受付を開いてください。'
export const CHECKING = '本日の受付を確かめています…'

/** 今日の受付を見せる3つの場所。under は、そこで見る読みが全体の何回目か（0から。段は開いたときに読み直す）。 */
export type Entry = '「本日」の札' | '［受付する］で開いた段' | '予約一覧から開いた段'
export const entries: readonly [Entry, number][] = [
  ['「本日」の札', 0],
  ['［受付する］で開いた段', 1],
  ['予約一覧から開いた段', 0],
]
/** その場所まで進む。戻り値は、今日の受付を見る区画。 */
export async function enter(entry: Entry, p: Patient): Promise<() => HTMLElement> {
  if (entry === '予約一覧から開いた段') {
    await openFromList(p)
    return () => queryPanel() as HTMLElement
  }
  await openPatient(p)
  if (entry === '「本日」の札') return card
  await waitFor(() => expect(flat(card())).toContain('本日の受付はありません。'))
  await openPanel()
  return () => queryPanel() as HTMLElement
}

/** performance.now() を止めた時計にする（知らせが替わった直後の1秒を、混んだ CI でも同じ長さで測る）。 */
export function stopClock() {
  const clock = { now: 100_000 }
  vi.spyOn(performance, 'now').mockImplementation(() => clock.now)
  return clock
}
/** setTimeout だけを偽の時計にする（10秒の時間切れ）。段を開く前に呼ぶ。実際の時間でも進むので、findBy* はそのまま使える。 */
export const fakeTimeouts = () => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true })
export const pass = (ms: number) => act(async () => void (await vi.advanceTimersByTimeAsync(ms)))

export function mulberry32(seed: number): () => number {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6d2b79f5) >>> 0
    let t = a
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('todayEncountersKit.test.tsx') === true)
  describe('#1302 試験の部品：偽のサーバーの今日の受付は、設計メモ4節の項目だけを、頼んだ患者で返す', () => {
    it('既定は0件。患者ごとに答え、accessReason と何回目かを渡す', async () => {
      const seen: [string, number, string | null][] = []
      const calls = fakeServer({ today: (p, n, reason) => (seen.push([p.patientId, n, reason]), p === taro ? todayOf(p, [enc('e-1', '10:05')]) : undefined) })
      const read = async (path: string) => (await (await fetch(path)).json()) as Json
      expect(await read('/api/patients/p-5/encounters/today')).toEqual({ patientId: 'p-5', serviceDate: TODAY, items: [] })
      const one = await read('/api/patients/p-1/encounters/today?accessReason=other')
      expect(Object.keys((one.items as Json[])[0] as Json).sort()).toEqual(['acceptedAt', 'appointmentId', 'attendingPhysician', 'department', 'encounterId', 'status', 'visitKind'])
      expect(seen).toEqual([['p-5', 0, null], ['p-1', 1, 'other']])
      expect(todayReads(calls, taro)).toHaveLength(1)
      expect(todayReads(calls)).toHaveLength(2)
    })
  })
