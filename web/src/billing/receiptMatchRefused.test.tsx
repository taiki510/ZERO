// #1407（HZ-108）：レセコンの受付を照らし合わせる画面（L2）の、【画面の設計】#1407 の5節の表の 8・9（開発担当の分）。
// 1〜7 は receiptMatchRefused.acceptance.test.tsx（画面の試験）と e2e/receipt-match-refused.e2e.ts（通し試験）、10 は e2e/receipt-match-reason.e2e.ts。
// 続けての押しの1秒は performance.now() で測る（時計を差し替える）。偽のサーバーの応答の形と符号は ReceiptVisitOperations.cs・EncounterCreation.cs の今の形。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { todayIso } from './receiptFormat'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Reply = Response | Promise<Response>
type Call = { method: string; url: string; body: Json }

const today = todayIso()
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const who = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01' }
const createPath = '/api/billing/receipt-visits/encounters'
/** 断りに出る、別の職員が先に作った受付。 */
const linkPath = '/api/encounters/e-7/receipt-visit-link'

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const sameDay = () => problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-7', acceptedAt: `${today}T00:05:00Z` }, existingEncounterLinked: false })
const linked = () => json({ encounterId: 'e-7', patient: { patientId: who.patientId, patientNumber: who.patientNumber, name: who.name }, physicianDiffers: false })

const detail: Json = {
  ...who,
  sex: 'male',
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}
const row: Json = {
  externalVisitRef: 'dev-RS0001',
  externalPatientNumber: 'RS0001',
  serviceDate: today,
  receiptDepartmentCode: '01',
  receiptPhysicianCode: 'D0001',
  visitTime: '09:02',
  receiptIdentity: { nameKana: who.nameKana, birthDate: who.birthDate },
  receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
  receiptPhysician: { code: 'D0001', ...doctor },
  zeroPatient: { ...who, hasSameKana: false, hasActiveIdentityLink: false },
  zeroEncounters: [],
  identityMatch: 'match',
  linkedEncounterId: null,
  linkedToOtherPatient: false,
}

function fakeServer(over: { create?: () => Reply; link?: (n: number) => Reply } = {}) {
  const calls: Call[] = []
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    calls.push({ method, url, body: (typeof init?.body === 'string' ? JSON.parse(init.body) : {}) as Json })
    if (url === createPath) return over.create?.() ?? sameDay()
    if (url.endsWith('/receipt-visit-link')) return over.link?.(links(calls).length) ?? linked()
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
    if (url.startsWith('/api/billing/receipt-visits?')) return json({ date: today, items: [row] })
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [doctor] })
    if (/^\/api\/patients\/[^/]+\/appointments$/.test(url)) return json({ serverToday: today, items: [] })
    if (/^\/api\/patients\/p-1(\?.*)?$/.test(url) && method === 'GET') return json(detail)
    return new Response('', { status: 404 })
  })
  return calls
}
const links = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url.endsWith('/receipt-visit-link'))
const writes = (calls: Call[]) => calls.filter((c) => c.method !== 'GET').map((c) => c.url)

function deferred() {
  let resolve: (r: Response) => void = () => undefined
  let reject: (e: Error) => void = () => undefined
  const promise = new Promise<Response>((ok, ng) => {
    resolve = ok
    reject = ng
  })
  return { promise, resolve, reject }
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}

const clock = { now: 0 }
beforeEach(() => {
  clock.now = 100_000
  vi.spyOn(performance, 'now').mockImplementation(() => clock.now)
})
afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

const settle = () => act(async () => {})
const main = () => screen.getByRole('main')
const button = (name: string) => within(main()).getByRole<HTMLButtonElement>('button', { name })
const heading = () => within(main()).queryByRole('heading', { name: 'レセコンの受付を照らし合わせる' })
const flat = (e: Element | null) => (e?.textContent ?? '').replace(/\s/g, '')

/** マウスの押し（detail は続けて何回目か）。ブラウザと同じく、押したボタンへフォーカスが移る。 */
async function press(b: HTMLButtonElement, clicks = 1) {
  b.focus()
  fireEvent.click(b, { detail: clicks })
  await settle()
}

/** 照らし合わせる画面を開き、確かめの欄と来院の種類を入れて、［ZERO の受付を作る］を押したところまで。 */
async function pressCreate() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: 'レセコンの受付' }))
  fireEvent.click(await within(main()).findByRole('row', { name: /RS0001/ }))
  fireEvent.click(button('照らし合わせる'))
  fireEvent.click(await within(main()).findByRole('checkbox', { name: /同じ人であることを、上の表で確かめました/ }))
  fireEvent.click(within(main()).getByRole('radio', { name: '再診' }))
  await waitFor(() => expect(within(main()).getByLabelText<HTMLSelectElement>('担当医*').value).toBe('d-1'))
  await press(button('ZERO の受付を作る'))
}

/** フォーカスが、文を含む知らせにある（ボタンや欄を含む大きな入れ物ではない）。 */
function focusIsOn(reason: RegExp, when: string) {
  const at = document.activeElement
  expect(flat(at), `${when}：フォーカスが断りの理由にない（${at?.tagName}）`).toMatch(reason)
  expect(at!.querySelectorAll('button, input, select, table').length, `${when}：フォーカスのある要素が知らせより大きい`).toBe(0)
}

// ───────────────────────── 表の 8 ─────────────────────────

describe('#1407・UI-7-9・UI-6-12：答えを待つ間に職員が移った所からフォーカスを奪わず、消えた画面に答えを当てない（画面の設計3節）', () => {
  const answers: [string, (a: ReturnType<typeof deferred>) => void, RegExp][] = [
    ['409 same-day-encounter-exists', (a) => a.resolve(sameDay()), /本日すでに同じ診療科のZEROの受付があります/],
    ['応答なし', (a) => a.reject(new TypeError('Failed to fetch')), /ZEROの受付ができたかどうか確かめられませんでした/],
  ]
  it.each(answers)('%s を待つ間に［レセコンの受付に戻る］へフォーカスを移したら、断りが出てもフォーカスはそのまま。続けての押しは受けない', async (_, reply, reason) => {
    const answer = deferred()
    const calls = fakeServer({ create: () => answer.promise })
    await pressCreate()
    const back = button('レセコンの受付に戻る')
    back.focus()
    await act(async () => reply(answer))
    await waitFor(() => expect(flat(main())).toMatch(reason))
    await settle()
    expect(document.activeElement).toBe(back)
    // フォーカスを移さなかったときも、守りは働く
    clock.now += 150
    await press(within(main()).getByRole<HTMLButtonElement>('button', { name: /の受付に結び付ける$|^作られたか確かめる$/ }))
    expect(writes(calls)).toEqual([createPath])
    focusIsOn(reason, '受けなかった押しの後')
  })

  it.each(answers)('%s を待つ間に［レセコンの受付に戻る］を押して一覧へ戻ったら、一覧に断りが出ず、フォーカスも動かず、何も送らない', async (_, reply, reason) => {
    const answer = deferred()
    const calls = fakeServer({ create: () => answer.promise })
    await pressCreate()
    await press(button('レセコンの受付に戻る'))
    await within(main()).findByRole('row', { name: /RS0001/ })
    expect(heading()).toBeNull()
    await settle()
    const before = document.activeElement
    await act(async () => reply(answer))
    await settle()
    expect(heading()).toBeNull()
    expect(flat(document.body)).not.toMatch(reason)
    expect(document.activeElement).toBe(before)
    expect(writes(calls)).toEqual([createPath])
  })
})

// ───────────────────────── 表の 9 ─────────────────────────

describe('#1407・HZ-108・UI-5-6：「同じ日の受付がある」の段（5.1）から結び付けて、断られた・分からない後も、続けての押しを受けない', () => {
  const link = { method: 'POST', url: linkPath, body: { patientId: who.patientId, serviceDate: today, externalVisitRef: 'dev-RS0001', identityConfirmed: true } }
  it.each<[string, () => Reply, RegExp, string]>([
    ['409 encounter-cancelled', () => problem(409, 'encounter-cancelled'), /このZEROの受付は取り消されています.*結び付けていません/, '09:05 の受付に結び付ける'],
    ['応答なし', () => Promise.reject(new TypeError('Failed to fetch')), /結び付けられたかどうか確かめられませんでした/, '結び付けられたか確かめる'],
    ['503 commit-outcome-unknown', () => problem(503, 'commit-outcome-unknown'), /結び付けられたかどうか確かめられませんでした/, '結び付けられたか確かめる'],
  ])('%s の後：続けての押しでは要求が増えず、［やめる］も効かず、フォーカスは断りの知らせにある。1秒あけた1回の押しで、断りに出たのと同じ受付へ、同じ内容を1件だけ送る', async (name, fail, reason, again) => {
    const calls = fakeServer({ link: (n) => (n === 1 ? fail() : linked()) })
    await pressCreate()
    await within(main()).findByRole('button', { name: '09:05 の受付に結び付ける' })
    clock.now += 1_100
    await press(button('09:05 の受付に結び付ける'))
    await waitFor(() => expect(flat(main())).toMatch(reason))
    await settle()
    expect(links(calls), name).toEqual([link])
    focusIsOn(reason, '断られた直後')
    // どの受付のことかを書いた注意（5.1）も残っている
    expect(flat(main())).toContain('本日すでに同じ診療科のZEROの受付があります（09:05受付、結び付けなし）')

    for (const [wait, label, clicks] of [
      [150, again, 1],
      [100, again, 2],
      [600, again, 1],
      [600, 'やめる', 1],
    ] as const) {
      clock.now += wait
      await press(button(label), clicks)
      const when = `${wait}ms 後の［${label}］（${clicks}回目）`
      expect(links(calls), `${when}：もう一度送った`).toHaveLength(1)
      expect(heading(), `${when}：画面が移った`).not.toBeNull()
      focusIsOn(reason, when)
    }

    clock.now += 1_100
    await press(button(again))
    expect(await within(main()).findByText(/ZERO の受付（09:05）を、レセコンの受付（09:02）に結び付けました：患者ID 0001234/)).toBeTruthy()
    expect(links(calls), name).toEqual([link, link])
    expect(writes(calls)).toEqual([createPath, linkPath, linkPath])
  })
})
