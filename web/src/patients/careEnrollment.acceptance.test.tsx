// 台帳の登録の画面（#557 M5-03、リスクA。docs/specs/care-enrollment.md 11節）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// ここで確かめるのは、設計メモ 10.3 の順0に入る EN-19・CE-2・CE-3 だけ。CE-1・CE-4〜8、V-38・V-39、K-18 は、画面の実装の PR で足す。
// 偽の API で、App を使う人の操作（患者を探す・基本情報・札・窓・ロック）だけで確かめる。まだない部品は import しない。
// 設計メモが決めていなくて推測した点：
//  C1 構成がないときの GET /conditions は sourceConfigured=false・sourceKind=null・patientIdentifierSystem=null（6.3 と今の応答）。
//  C2 画面の文は、要素の切れ目や空白によらず、文字を空白を除いてつないだもので照らす（文の途中の要素の分け方は決まっていないため）。
//  C3 似た患者がいる・数えられないときのチェックはここでは扱わない（どの確かめも 0・0・0 で返す）。
// 架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'

type Json = Record<string, unknown>
type Call = { method: string; url: string; body: Json | null }
type Row = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; version: number }

const SYSTEM = 'https://example.invalid/sid/patient-number'
const LOOKUP = '/api/care/source-patients/lookup'
const ENROLL = '/api/care/enrollments'
const SEARCH = '/api/care/enrollments/search'

const taro = (): Row => ({ patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', version: 1 })
const hanako = (): Row => ({ patientId: 'p-2', patientNumber: '12357', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1971-11-23', sex: 'female', version: 1 })

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

const staff = { staffId: 'st-a', displayName: '試験 看護師A' }
const session = {
  userId: 'test-user-01',
  displayName: '試験 看護師A',
  tenantCode: 'kakuu-dev',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'care.task.read', 'care.task.handle', 'care.enrollment.manage'],
  idleTimeoutSeconds: 600, environment: null,
}

/** 確かめの応答（6.1）。値は、呼ばれた時点の偽のサーバーの患者。 */
function lookupBody(row: Row, lookupId: string): Json {
  return {
    lookupId, patientKey: { system: SYSTEM, value: row.patientNumber }, state: 'readable', exactlyOne: true, active: true, deceased: false, alreadyEnrolled: false,
    patient: { name: row.name, kana: row.nameKana, birthDate: row.birthDate, gender: row.sex, patientNumber: row.patientNumber, age: 45 },
    similar: { sameKana: 0, sameBirthDate: 0, sameKanaAndBirthDate: 0 }, lookupExpiresAt: '2099-01-01T00:00:00Z',
  }
}

const activeItem: Json = {
  enrollmentId: 'en-1', version: 1, program: 'diabetes', status: 'active', primaryStaffId: null, primaryStaff: null, startedAt: '2026-12-24T01:41:00Z', startedBy: staff,
  endedAt: null, endedBy: null, endReason: null, endNote: null, endNoteWithheld: false, openTasks: [], primaryStaffChanges: [],
  currentSourceState: 'readable', currentSourceStateText: null, lastSourceState: null, lastSourceStateText: null, sourceStateSince: null,
}

type Options = {
  conditions?: Json
  /** n は全体で何回目の確かめか。Promise を返すと、それが解けるまで応答しない。 */
  lookup?: (row: Row, n: number) => Response | Promise<Response>
  search?: (row: Row | undefined) => Response | Promise<Response>
}

function fakeServer(rows: Row[], options: Options = {}) {
  const calls: Call[] = []
  const enrolled = new Set<string>()
  let locked = false
  let lookups = 0
  const byKey = (body: Json | null) => rows.find((r) => Number(r.patientNumber) === Number((body?.patientKey as Json | undefined)?.value))
  const identity = (r: Row) => ({
    patientId: r.patientId, patientNumber: r.patientNumber, name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, age: 45, sex: r.sex, hasSameKana: false, hasActiveIdentityLink: false,
  })
  const demographicsVersion = (r: Row) => ({ versionId: `v-${r.patientId}-${r.version}`, version: r.version, changeKind: r.version === 1 ? 'registration' : 'identity_correction', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff })
  const detail = (r: Row) => ({
    ...identity(r), demographicsVersion: demographicsVersion(r), postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: staff, identityLinks: [],
    pendingCorrectionReview: false, visitInfoAvailable: false, lastVisitDate: null, identityLinkHistory: [],
    versions: [{
      ...demographicsVersion(r), name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, sex: r.sex, postalCode: null, address: null, phone: null, changedFields: [], reason: null,
      duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] },
    }],
  })
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = (init?.method ?? 'GET').toUpperCase()
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
    calls.push({ method, url, body })
    if (url === '/api/auth/session') return locked ? json({ locked: true, userId: session.userId, tenantCode: session.tenantCode }) : json(session)
    if (url === '/api/auth/lock') {
      locked = true
      return new Response(null, { status: 204 })
    }
    if (url === '/api/auth/login') {
      locked = false
      return json(session)
    }
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/patients/search') return json({ results: rows.filter((r) => Number(r.patientNumber) === Number(body?.patientNumber)).map(identity), truncated: false })
    if (url === '/api/care/conditions')
      return json(options.conditions ?? { sourceConfigured: true, sourceKind: 'zero', patientIdentifierSystem: SYSTEM, repickAfterCloseDays: null, conditions: [], limitations: [], enrollmentsToCheckCount: 0 })
    if (url === '/api/care/staff-candidates') return json({ items: [] })
    if (url === LOOKUP && method === 'POST') {
      const row = byKey(body)
      lookups += 1
      if (!row) return json({ status: 400 }, 400)
      return options.lookup ? options.lookup(row, lookups) : json(lookupBody(row, `lk-${lookups}`))
    }
    if (url === SEARCH && method === 'POST') {
      const row = byKey(body)
      return options.search ? options.search(row) : json({ items: row && enrolled.has(row.patientId) ? [activeItem] : [] })
    }
    if (url === ENROLL && method === 'POST') {
      const row = byKey(body)
      if (row) enrolled.add(row.patientId)
      return json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)
    }
    const row = rows.find((r) => url.split('?')[0] === `/api/patients/${r.patientId}`)
    if (row && method === 'GET') return json(detail(row))
    return new Response('', { status: 404 })
  }))
  return calls
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const squeeze = (text: string | null) => (text ?? '').replace(/\s+/g, '')
const screenText = () => squeeze(document.body.textContent)
const enrolls = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url === ENROLL)
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const flush = () => act(async () => {
  await new Promise((r) => setTimeout(r, 20))
})
const startButton = () => screen.findByRole('button', { name: '確かめて台帳に登録する' })
const enrollWindow = () => screen.findByRole('dialog', { name: /継続管理の台帳に登録する/ })
const enrollButton = (dialog: HTMLElement) => within(dialog).findByRole('button', { name: '台帳に登録する' })

async function start() {
  render(<App />)
  await screen.findByRole('region', { name: '開いている患者' })
  await flush()
}

/** 患者を探して基本情報を開く。 */
async function openPatient(row: Row) {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: row.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID 00${row.patientNumber}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name: new RegExp(`基本情報：${row.name}`) })
}

/** 窓に出ている確かめの値だけが送られたこと（5項目と lookupId）。 */
function expectSent(call: Call, row: Row, lookupId: string) {
  expect(call.body).toMatchObject({
    lookupId, patientKey: { system: SYSTEM, value: row.patientNumber }, confirmedName: row.name, confirmedKana: row.nameKana, confirmedBirthDate: row.birthDate, confirmedGender: row.sex, program: 'diabetes',
  })
}

describe('EN-19 登録の操作を出す連携元（REQ-801）', () => {
  it.each([
    ['連携元が本体でない', { sourceConfigured: true, sourceKind: 'fixture', patientIdentifierSystem: SYSTEM }],
    ['連携元の構成がない', { sourceConfigured: false, sourceKind: null, patientIdentifierSystem: null }],
  ])('EN-19：%s ときは、基本情報に札も登録の操作も出さず、台帳も患者も引かない（本体のときは出る）', async (_, over) => {
    fakeServer([taro()])
    await start()
    await openPatient(taro())
    await startButton() // 対照：本体のとき
    await waitFor(() => expect(screenText()).toContain('糖尿病の台帳：登録なし'))
    cleanup()

    const calls = fakeServer([taro()], { conditions: { repickAfterCloseDays: null, conditions: [], limitations: [], enrollmentsToCheckCount: 0, ...over } })
    await start()
    await openPatient(taro())
    await waitFor(() => expect(calls.some((c) => c.url === '/api/care/conditions')).toBe(true))
    await flush()

    expect(screen.queryByRole('button', { name: '確かめて台帳に登録する' })).toBeNull()
    expect(screenText()).not.toContain('糖尿病の台帳')
    expect(calls.some((c) => c.url === LOOKUP || c.url === SEARCH || c.url === ENROLL)).toBe(false)
  })
})

describe('CE-2 前の患者の確かめを出さない・使わない（EN-19、HZ-001）', () => {
  it('CE-2：患者Aの確かめが、Bの窓を開いた後に届いても、Aを出さず、登録ではBの確かめだけを送る', async () => {
    const [a, b] = [taro(), hanako()]
    const [heldA, heldB] = [deferred<Response>(), deferred<Response>()]
    const calls = fakeServer([a, b], { lookup: (row) => (row === a ? heldA.promise : heldB.promise) })
    await start()
    await openPatient(a)
    fireEvent.click(await startButton())
    fireEvent.click(within(await enrollWindow()).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await openPatient(b)
    fireEvent.click(await startButton())
    const dialog = await enrollWindow()

    await act(async () => heldA.resolve(json(lookupBody(a, 'lk-of-a'))))
    await flush()
    expect(squeeze(dialog.textContent)).not.toContain(squeeze(a.name))
    expect(squeeze(dialog.textContent)).not.toContain('0012340')
    const early = within(dialog).queryByRole('button', { name: '台帳に登録する' }) as HTMLButtonElement | null
    expect(early === null || early.disabled).toBe(true) // Bの確かめを読む前に登録できない
    if (early) fireEvent.click(early)
    expect(enrolls(calls)).toHaveLength(0)

    await act(async () => heldB.resolve(json(lookupBody(b, 'lk-of-b'))))
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain(squeeze(b.name)))
    await waitFor(async () => expect(((await enrollButton(dialog)) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(await enrollButton(dialog))
    await waitFor(() => expect(enrolls(calls)).toHaveLength(1))
    expectSent(enrolls(calls)[0], b, 'lk-of-b')
  })

  it('CE-2：窓を開いたまま患者を切り替えると、窓は閉じ、後から届いた確かめで窓も登録も出ない', async () => {
    const [a, b] = [taro(), hanako()]
    const held = deferred<Response>()
    const calls = fakeServer([a, b], { lookup: () => held.promise })
    await start()
    await openPatient(a)
    fireEvent.click(await startButton())
    await enrollWindow()
    await openPatient(b)
    await act(async () => held.resolve(json(lookupBody(a, 'lk-of-a'))))
    await flush()

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(banner().textContent).toContain('0012357')
    expect(enrolls(calls)).toHaveLength(0)
  })

  it('CE-2：同じ患者の窓を開き直した後に、前の窓の確かめが届いても、新しい確かめで登録する', async () => {
    const a = taro()
    const first = deferred<Response>()
    const calls = fakeServer([a], { lookup: (row, n) => (n === 1 ? first.promise : json(lookupBody(row, 'lk-second'))) })
    await start()
    await openPatient(a)
    fireEvent.click(await startButton())
    fireEvent.click(within(await enrollWindow()).getByRole('button', { name: 'やめる' }))
    fireEvent.click(await startButton())
    const dialog = await enrollWindow()
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('0012340'))
    await act(async () => first.resolve(json(lookupBody({ ...a, name: '架空　旧姓' }, 'lk-first'))))
    await flush()

    expect(squeeze(dialog.textContent)).not.toContain('架空旧姓')
    fireEvent.click(await enrollButton(dialog))
    await waitFor(() => expect(enrolls(calls)).toHaveLength(1))
    expectSent(enrolls(calls)[0], a, 'lk-second')
  })

  it('CE-2：ロックの後に届いた確かめは、ロック画面にもロックを解いた後の画面にも出ず、登録も送らない', async () => {
    const a = taro()
    const held = deferred<Response>()
    const calls = fakeServer([a], { lookup: (row, n) => (n === 1 ? held.promise : json(lookupBody(row, `lk-${n}`))) })
    await start()
    await openPatient(a)
    fireEvent.click(await startButton())
    await enrollWindow()
    fireEvent.click(within(screen.getByRole('banner', { hidden: true })).getByRole('button', { name: 'ロック', hidden: true }))
    await screen.findByRole('dialog', { name: '画面ロック' })
    await act(async () => held.resolve(json(lookupBody(a, 'lk-before-lock'))))
    await flush()
    expect(screenText()).not.toContain(squeeze(a.name))
    expect(screen.queryByRole('dialog', { name: /台帳に登録する/ })).toBeNull()

    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'kakuu-password' } })
    const code = screen.queryByLabelText(/コード/)
    if (code) fireEvent.change(code, { target: { value: '000000' } })
    fireEvent.submit(screen.getByLabelText('パスワード').closest('form')!)
    await screen.findByRole('region', { name: '開いている患者' })
    await flush()

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(enrolls(calls)).toHaveLength(0)
  })

  it('CE-2：患者Aの台帳の読みが、Bを開いた後に届いても、Bの札に「登録あり」と出さない', async () => {
    const [a, b] = [taro(), hanako()]
    const held = deferred<Response>()
    fakeServer([a, b], { search: (row) => (row === a ? held.promise : json({ items: [] })) })
    await start()
    await openPatient(a)
    await openPatient(b)
    await waitFor(() => expect(screenText()).toContain('糖尿病の台帳：登録なし'))
    await act(async () => held.resolve(json({ items: [activeItem] })))
    await flush()

    expect(screenText()).toContain('糖尿病の台帳：登録なし')
    expect(screenText()).not.toContain('登録あり')
    expect(screen.queryByRole('button', { name: '登録を終える' })).toBeNull()
  })

  it('11.7 の2：確かめの応答の患者番号が開いている患者と違えば、その人を出さず「患者を確かめられませんでした」とし、登録できない', async () => {
    const [a, b] = [taro(), hanako()]
    const calls = fakeServer([a, b], { lookup: () => json(lookupBody(b, 'lk-wrong')) })
    await start()
    await openPatient(a)
    fireEvent.click(await startButton())
    const dialog = await enrollWindow()

    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('患者を確かめられませんでした。登録はしていません。'))
    expect(squeeze(dialog.textContent)).not.toContain(squeeze(b.name))
    const button = within(dialog).queryByRole('button', { name: '台帳に登録する' }) as HTMLButtonElement | null
    expect(button === null || button.disabled).toBe(true)
    expect(enrolls(calls)).toHaveLength(0)
  })
})

describe('CE-3 窓に出した値だけを送り、閉じた後に古い値を残さない（HZ-001・HZ-213）', () => {
  /** 基本情報を開いた後に、別の職員が生年月日を訂正した場面で、窓を開くまで。 */
  async function openAfterCorrection() {
    const a = taro()
    const calls = fakeServer([a])
    await start()
    await openPatient(a)
    await startButton()
    expect(banner().textContent).toContain('1980/01/01')
    a.birthDate = '1981-02-03'
    a.version = 2
    fireEvent.click(await startButton())
    const dialog = await enrollWindow()
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('1981/02/03'))
    return { a, calls, dialog }
  }

  /** 基本情報と帯2が新しい値になり、札に誤った注意が出ない。 */
  async function expectRefreshed() {
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(banner().textContent).toContain('1981/02/03'))
    await waitFor(() => expect(screenText()).not.toContain('1980/01/01'))
    await flush()
    expect(screenText()).not.toContain('台帳の要確認')
    expect(screenText()).not.toContain('登録し直してください')
  }

  it('CE-3：窓に今の値と「変わった」を出し、その値だけを送り、登録の後は基本情報と帯2を読み直して「台帳の要確認」を出さない', async () => {
    const { a, calls, dialog } = await openAfterCorrection()
    expect(squeeze(dialog.textContent)).toContain('変わった')
    expect(squeeze(dialog.textContent)).toContain('この画面を開いた後に、患者の情報が変わりました。')
    for (const value of [a.name, a.nameKana, '0012340']) expect(squeeze(dialog.textContent)).toContain(squeeze(value))

    fireEvent.click(await enrollButton(dialog))

    await waitFor(() => expect(enrolls(calls)).toHaveLength(1))
    expectSent(enrolls(calls)[0], a, 'lk-1')
    await expectRefreshed()
    await waitFor(() => expect(screenText()).toContain('登録あり'))
  })

  it('CE-3：登録せずに［やめる］でも、基本情報と帯2を読み直し、「登録し直してください」を出さず、何も送らない', async () => {
    const { calls, dialog } = await openAfterCorrection()
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))

    await expectRefreshed()
    expect(enrolls(calls)).toHaveLength(0)
    expect(screenText()).toContain('糖尿病の台帳：登録なし')
  })

  it('CE-3（対照）：値が変わっていなければ「変わった」を出さない', async () => {
    fakeServer([taro()])
    await start()
    await openPatient(taro())
    fireEvent.click(await startButton())
    const dialog = await enrollWindow()
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('1980/01/01'))
    expect(squeeze(dialog.textContent)).not.toContain('変わった')
    expect(squeeze(dialog.textContent)).not.toContain('患者の情報が変わりました')
  })
})
