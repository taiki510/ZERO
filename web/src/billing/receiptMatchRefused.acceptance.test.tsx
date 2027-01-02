// #1407（リスクA。HZ-108）の実装前の受入テスト：レセコンの受付を照らし合わせる画面（L2）で、断られた直後の続けての押しを受けず、フォーカスを断りの理由に置く。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1407 の受入条件と【画面の設計】#1407 の2〜5節（5節の表の 2・3・4(a)・5・6）、billing-link-m3-ui.md 4.7・5.1・5.2、ui-guidelines.md（UI-5-6・6-9・7-6）。
// 5節の 1・4(b)・7 と、6 の1行目の本物のフォーカスは web/e2e/receipt-match-refused.e2e.ts。8・9・10 は開発担当・画面設計担当の分で、ここにはない。
// 名前の頭の【回帰】は、実装の前から通る試験（今の約束が崩れないことの確かめ）。印のないものは、実装がないと落ちる。
// 前提：続けての押しの1秒は、既にある守り（usePressGuard・takesPress）と同じく performance.now() で測る（時計を差し替える）。
// 押しは、ブラウザと同じく押したボタンへフォーカスを移してから click を送る。jsdom は、押せなくなったボタンからフォーカスが落ちることを再現しない。
// 偽のサーバーの応答の形と符号は ReceiptVisitOperations.cs・EncounterCreation.cs の今の形。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { mulberry32 } from '../questionnaires/itemsKit.test'
import { Workspace } from '../shell/Workspace'
import { todayIso } from './receiptFormat'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: 'male' | 'female' }
/** 照らし合わせる1件：レセコンの受付と、その患者に別の職員が先に作った ZERO の受付（409 の existingEncounter）。 */
type Case = { who: Person; ref: string; number: string; time: string; existing: string; existingAt: string; existingTime: string }

const today = todayIso()
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
// 取り違えやすい組：同じ読み・同じ性別の2人
const taro: Case = {
  who: { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' },
  ref: 'dev-RS0001', number: 'RS0001', time: '09:02', existing: 'e-7', existingAt: `${today}T00:05:00Z`, existingTime: '09:05',
}
const taro2: Case = {
  who: { patientId: 'p-2', patientNumber: '5679', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', sex: 'male' },
  ref: 'dev-RS0002', number: 'RS0002', time: '09:31', existing: 'e-8', existingAt: `${today}T00:33:00Z`, existingTime: '09:33',
}
const cases = [taro, taro2]
const caseOf = (patientId: unknown) => cases.find((c) => c.who.patientId === patientId) ?? taro
const no7 = (c: Case) => c.who.patientNumber.padStart(7, '0')

// ───────────────────────── 偽のサーバー ─────────────────────────

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const sameDay = (c: Case, linked: boolean) => problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: c.existing, acceptedAt: c.existingAt }, existingEncounterLinked: linked })

const detail = ({ who }: Case): Json => ({
  ...who,
  age: 46,
  hasSameKana: true,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${who.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: '架空県架空市1-2-3',
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})
const receiptRow = (c: Case, candidate: boolean): Json => ({
  externalVisitRef: c.ref,
  externalPatientNumber: c.number,
  serviceDate: today,
  receiptDepartmentCode: '01',
  receiptPhysicianCode: 'D0001',
  visitTime: c.time,
  receiptIdentity: { nameKana: c.who.nameKana, birthDate: c.who.birthDate },
  receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
  receiptPhysician: { code: 'D0001', ...doctor },
  zeroPatient: { patientId: c.who.patientId, patientNumber: c.who.patientNumber, name: c.who.name, nameKana: c.who.nameKana, birthDate: c.who.birthDate, hasSameKana: true, hasActiveIdentityLink: false },
  zeroEncounters: candidate
    ? [{ encounterId: c.existing, acceptedAt: c.existingAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'accepted', linked: false, submitted: false, sameDepartment: true }]
    : [],
  identityMatch: 'match',
  linkedEncounterId: null,
  linkedToOtherPatient: false,
})

type Reply = Response | Promise<Response>
type Call = { method: string; url: string; body: Json }
const createPath = '/api/billing/receipt-visits/encounters'

/** create・link は、その要求への答え（既定は、作る＝結び付けのない同じ日の受付があるので 409、結び付ける＝200）。 */
function fakeServer(over: { create?: (body: Json, n: number) => Reply; link?: (url: string, body: Json, n: number) => Reply; candidate?: boolean } = {}) {
  const calls: Call[] = []
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = (typeof init?.body === 'string' ? JSON.parse(init.body) : {}) as Json
    calls.push({ method, url, body })
    if (url === createPath) return over.create?.(body, creates(calls).length) ?? sameDay(caseOf(body.patientId), false)
    if (url.endsWith('/receipt-visit-link')) {
      const c = caseOf(body.patientId)
      return over.link?.(url, body, links(calls).length) ?? json({ encounterId: url.split('/')[3], patient: { patientId: c.who.patientId, patientNumber: c.who.patientNumber, name: c.who.name }, physicianDiffers: false })
    }
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
    if (url.startsWith('/api/billing/receipt-visits?')) return json({ date: today, items: cases.map((c) => receiptRow(c, over.candidate === true)) })
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [doctor] })
    if (/^\/api\/patients\/[^/]+\/appointments$/.test(url)) return json({ serverToday: today, items: [] })
    const m = /^\/api\/patients\/(p-\d)(\?.*)?$/.exec(url)
    if (m && method === 'GET') return json(detail(caseOf(m[1])))
    return new Response('', { status: 404 })
  })
  return calls
}
const creates = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url === createPath)
const links = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url.endsWith('/receipt-visit-link'))
/** 記録を書く要求のすべて（作る・結び付ける のほかに、知らない口へ送っていないかも見る）。 */
const writes = (calls: Call[]) => calls.filter((c) => c.method !== 'GET').map((c) => c.url)

function deferred() {
  let resolve: (r: Response) => void = () => undefined
  const promise = new Promise<Response>((r) => (resolve = r))
  return { promise, resolve }
}

// ───────────────────────── 操作 ─────────────────────────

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
const button = (name: string | RegExp) => within(main()).getByRole<HTMLButtonElement>('button', { name })
const linkName = (c: Case) => `${c.existingTime} の受付に結び付ける`
const flat = (e: Element | null) => (e?.textContent ?? '').replace(/\s/g, '')
const matchHeading = () => within(main()).queryByRole('heading', { name: 'レセコンの受付を照らし合わせる' })

/** マウスの押し（detail は続けて何回目か。0 はキーボード）。ブラウザと同じく、押せるボタンならフォーカスが移る。 */
async function press(b: HTMLButtonElement, clicks: number) {
  b.focus()
  fireEvent.click(b, { detail: clicks })
  await settle()
}

async function openList() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: 'レセコンの受付' }))
}

/** 一覧から照らし合わせる画面を開き、確かめの欄（形A では来院の種類も）を入れる。 */
async function openMatch(c: Case) {
  fireEvent.click(await within(main()).findByRole('row', { name: new RegExp(c.number) }))
  fireEvent.click(button('照らし合わせる'))
  const confirm = await within(main()).findByRole<HTMLInputElement>('checkbox', { name: /同じ人であることを、上の表で確かめました/ })
  expect(confirm.checked).toBe(false)
  fireEvent.click(confirm)
  const kind = within(main()).queryByRole('radio', { name: '再診' })
  if (kind === null) return
  fireEvent.click(kind)
  await waitFor(() => expect(within(main()).getByLabelText<HTMLSelectElement>('担当医*').value).toBe('d-1'))
}

/** ［ZERO の受付を作る］を押して、断られたところまで。 */
async function refusedCreate(c: Case) {
  await openMatch(c)
  await press(button('ZERO の受付を作る'), 1)
}

/**
 * フォーカスが、断りの理由（reason の文を全部含む知らせ）にある。body でも、ボタンでも、画面全体のような大きな入れ物でもない
 * （ボタンや欄を含む入れ物に置くと、どこを読めばよいか分からないため）。
 */
function focusIsOn(reason: RegExp, when: string) {
  const at = document.activeElement
  expect(at === null || at === document.body, `${when}：フォーカスが body に落ちている`).toBe(false)
  expect(flat(at), `${when}：フォーカスのある要素に断りの理由がない`).toMatch(reason)
  expect(at!.querySelectorAll('button, input, select, table').length, `${when}：フォーカスのある要素が、知らせより大きい`).toBe(0)
  expect(at!.tagName, `${when}：フォーカスがボタンにある`).not.toBe('BUTTON')
}

const unlinkedReason = /本日すでに同じ診療科のZEROの受付があります（09:05受付、結び付けなし）/
const linkedReason = /本日すでに同じ診療科のZEROの受付（09:05受付）があり、レセコンの別の受付に結び付いています/

// ───────────────────────── 続けての押し ─────────────────────────

describe('#1407・HZ-108：断られた直後の続けての押しを受けない（画面の設計2節。UI-5-6）', () => {
  it('既にある受付に結び付けがない 409 の後：答えが遅れて届いても、150ms 後のダブルクリックの2回目と、600ms おきの押しでは、結び付けが送られず、［やめる］も効かない。知らせ・確かめの欄・ボタンはそのままで、フォーカスは知らせに戻る', async () => {
    const answer = deferred()
    const calls = fakeServer({ create: () => answer.promise })
    await openList()
    await refusedCreate(taro)
    clock.now += 5_000 // 答えが届くまで。数え始めは押した時でなく、断りを出した時
    await act(async () => answer.resolve(sameDay(taro, false)))
    const link = await within(main()).findByRole('button', { name: linkName(taro) })
    await settle()
    const shown = flat(main())

    for (const [wait, name, clicks] of [
      [150, linkName(taro), 2],
      [600, linkName(taro), 1],
      [600, linkName(taro), 1],
      [600, 'やめる', 1],
      [900, 'やめる', 2],
      [900, linkName(taro), 1],
      [2_000, linkName(taro), 2], // 時間がたっていても、ダブルクリックの2回目は受けない
    ] as const) {
      clock.now += wait
      await press(button(name), clicks)
      const when = `${wait}ms 後の［${name}］（${clicks}回目）`
      expect(links(calls), `${when}：結び付けを送った`).toHaveLength(0)
      expect(writes(calls), `${when}：ほかの書き込みを送った`).toEqual([createPath])
      expect(matchHeading(), `${when}：画面が移った`).not.toBeNull()
      focusIsOn(unlinkedReason, when)
    }
    // 灰色にもせず、新しい文も出さない
    expect(flat(main())).toBe(shown)
    expect((link as HTMLButtonElement).disabled).toBe(false)
    expect(within(main()).getByRole<HTMLInputElement>('checkbox', { name: /同じ人であることを/ }).checked).toBe(true)
  })

  it('既にある受付に結び付けがある 409 の後：150ms 後の［患者の画面で受付を作る］・［やめる］では画面が移らず、最後の押しから1秒あけた1回の押しで患者の画面へ移る。何も送らない', async () => {
    const calls = fakeServer({ create: () => sameDay(taro, true) })
    await openList()
    await refusedCreate(taro)
    await within(main()).findByRole('button', { name: '患者の画面で受付を作る' })
    for (const [wait, name, clicks] of [
      [150, '患者の画面で受付を作る', 1],
      [600, '患者の画面で受付を作る', 1],
      [150, 'やめる', 1],
      [100, '患者の画面で受付を作る', 2],
    ] as const) {
      clock.now += wait
      await press(button(name), clicks)
      expect(matchHeading(), `${wait}ms 後の［${name}］：注意を読む前に画面が移った`).not.toBeNull()
      focusIsOn(linkedReason, `${wait}ms 後の［${name}］`)
    }
    clock.now += 1_100
    await press(button('患者の画面で受付を作る'), 1)
    expect(matchHeading()).toBeNull()
    const heading = within(main()).getByRole('heading', { level: 1 })
    expect(flat(heading)).toContain('基本情報')
    expect(flat(heading)).toContain(no7(taro))
    expect(writes(calls)).toEqual([createPath])
  })

  it('［やめる］も、1秒あければ1回の押しで一覧へ戻る（結び付けは送らない）', async () => {
    const calls = fakeServer()
    await openList()
    await refusedCreate(taro)
    clock.now += 150
    await press(await within(main()).findByRole('button', { name: 'やめる' }), 1)
    expect(matchHeading(), '150ms 後の［やめる］で画面が移った').not.toBeNull()
    clock.now += 1_100
    await press(button('やめる'), 1)
    expect(await within(main()).findByRole('row', { name: /RS0001/ })).toBeTruthy()
    expect(matchHeading()).toBeNull()
    expect(writes(calls)).toEqual([createPath])
  })

  it('作れなかった・分からない後（形A。503・応答なし）：続けての押しでは作る要求が増えず、1秒あけた押しで、同じ requestId・同じ内容を1回だけ送り直す', async () => {
    for (const [name, fail, again] of [
      ['503 receipt-visit-list-unavailable', () => problem(503, 'receipt-visit-list-unavailable'), 'ZERO の受付を作る'],
      ['応答なし', () => Promise.reject(new TypeError('Failed to fetch')), '作られたか確かめる'],
    ] as const) {
      const calls = fakeServer({ create: fail })
      await openList()
      await refusedCreate(taro)
      await within(main()).findByRole('button', { name: again })
      for (const [wait, clicks] of [[150, 1], [100, 2], [600, 1]] as const) {
        clock.now += wait
        await press(button(again), clicks)
        expect(creates(calls), `${name}：${wait}ms 後の続けての押しで、もう一度送った`).toHaveLength(1)
      }
      clock.now += 150
      await press(button('やめる'), 1)
      expect(matchHeading(), `${name}：続けての［やめる］で画面が移った`).not.toBeNull()
      clock.now += 1_100
      await press(button(again), 1)
      expect(creates(calls), `${name}：1秒あけた押しを受けていない`).toHaveLength(2)
      expect(creates(calls)[1]?.body, name).toEqual(creates(calls)[0]?.body)
      expect(links(calls), name).toHaveLength(0)
      cleanup()
    }
  })

  it('候補へ結び付けるのを断られた後（形B。409 encounter-cancelled）：続けての押しでは結び付けの要求が増えず、［やめる］も効かない。フォーカスは断りの知らせにあり、1秒あけた押しは受ける', async () => {
    const calls = fakeServer({ candidate: true, link: () => problem(409, 'encounter-cancelled') })
    await openList()
    await openMatch(taro)
    await press(button('この受付に結び付ける'), 1)
    await within(main()).findByText(/この ZERO の受付は取り消されています/)
    await settle()
    focusIsOn(/このZEROの受付は取り消されています.*結び付けていません/, '断られた直後')
    for (const [wait, name, clicks] of [
      [150, 'この受付に結び付ける', 1],
      [100, 'この受付に結び付ける', 2],
      [600, 'やめる', 1],
    ] as const) {
      clock.now += wait
      await press(button(name), clicks)
      expect(links(calls), `${wait}ms 後の［${name}］：もう一度送った`).toHaveLength(1)
      expect(matchHeading(), `${wait}ms 後の［${name}］：画面が移った`).not.toBeNull()
      focusIsOn(/このZEROの受付は取り消されています/, `${wait}ms 後の［${name}］`)
    }
    clock.now += 1_100
    await press(button('この受付に結び付ける'), 1)
    expect(links(calls)).toHaveLength(2)
    expect(links(calls)[1]).toEqual(links(calls)[0])
  })
})

describe('#1407・HZ-108：二重に送らない・意図した押しは1手で通る（画面の設計1節の4・2節）', () => {
  it('【回帰】作る要求の答えが返る前にもう一度押しても（1回の押し・ダブルクリック・キーボード）、作る要求は1件で、結び付けは送らない', async () => {
    const answer = deferred()
    const calls = fakeServer({ create: () => answer.promise })
    await openList()
    await openMatch(taro)
    const create = button('ZERO の受付を作る')
    // 間をあけずに届いた2回目（同じ要素に当てる）
    fireEvent.click(create, { detail: 1 })
    fireEvent.click(create, { detail: 2 })
    await settle()
    for (const clicks of [2, 1, 0]) {
      clock.now += 150
      await press(button('作っています…'), clicks)
    }
    expect(creates(calls)).toHaveLength(1)
    await act(async () => answer.resolve(sameDay(taro, false)))
    await within(main()).findByRole('button', { name: linkName(taro) })
    expect(writes(calls)).toEqual([createPath])
  })

  it('断りの後、最後の押しから1秒に足りない押しは受けず、1秒あけた1回の押しで、断りに出た受付へ、同じ患者・同じレセコンの受付の結び付けを1件だけ送り、完了の知らせが出る。確かめ直させない', async () => {
    const answer = deferred()
    const calls = fakeServer({ link: () => answer.promise })
    await openList()
    await refusedCreate(taro)
    await within(main()).findByRole('button', { name: linkName(taro) })
    clock.now += 900
    await press(button(linkName(taro)), 1)
    clock.now += 900 // 断りからは1.8秒。最後の押しからは0.9秒
    await press(button(linkName(taro)), 1)
    expect(links(calls), '1秒に足りない押しを受けた').toHaveLength(0)
    clock.now += 1_100
    await press(button(linkName(taro)), 1)
    expect(links(calls), '1秒あけた押しを受けていない').toHaveLength(1)
    // 送っている間のもう一度の押しでも増えない。ボタンの名前は形B と同じ（画面の設計4節）
    clock.now += 1_100
    await press(button('結び付けています…'), 1)
    expect(links(calls)).toHaveLength(1)
    await act(async () => answer.resolve(json({ encounterId: taro.existing, patient: { patientId: taro.who.patientId, patientNumber: taro.who.patientNumber, name: taro.who.name }, physicianDiffers: false })))
    expect(await within(main()).findByText(/ZERO の受付（09:05）を、レセコンの受付（09:02）に結び付けました：患者ID 0001234 架空.太郎/)).toBeTruthy()
    expect(links(calls)[0]).toEqual({
      method: 'POST',
      url: `/api/encounters/${taro.existing}/receipt-visit-link`,
      body: { patientId: taro.who.patientId, serviceDate: today, externalVisitRef: taro.ref, identityConfirmed: true },
    })
    expect(creates(calls)).toHaveLength(1)
  })

  it('知らせからキーボードで押す（detail が 0）ときは、断りの直後でも1手で結び付けを1件だけ送る', async () => {
    const calls = fakeServer()
    await openList()
    await refusedCreate(taro)
    const link = await within(main()).findByRole<HTMLButtonElement>('button', { name: linkName(taro) })
    await settle()
    focusIsOn(unlinkedReason, '断られた直後') // 押し続けた Enter がボタンに届かないのは、フォーカスがここにあるため
    clock.now += 150
    await press(link, 0)
    await within(main()).findByText(/結び付けました/)
    expect(links(calls).map((c) => c.url)).toEqual([`/api/encounters/${taro.existing}/receipt-visit-link`])
  })
})

// ───────────────────────── 断られた後のフォーカスと文 ─────────────────────────

describe('#1407・UI-6-9・UI-7-6：断られた後のフォーカスは、断りの理由の知らせにある（画面の設計3節の表）', () => {
  const answers: [string, () => Reply, RegExp][] = [
    ['409 same-day-encounter-exists（結び付けなし）', () => sameDay(taro, false), unlinkedReason],
    ['409 same-day-encounter-exists（結び付けあり）', () => sameDay(taro, true), linkedReason],
    ['409 receipt-patient-identity-mismatch', () => problem(409, 'receipt-patient-identity-mismatch', { identityMatch: 'mismatch' }), /要対応：レセコンの受付の患者と、ZEROの患者の識別情報が合いません.*結び付けることもできません/],
    ['409 receipt-visit-not-found', () => problem(409, 'receipt-visit-not-found'), /このレセコンの受付が、レセコンの一覧にありません/],
    ['404', () => new Response('', { status: 404 }), /この受付か患者が見つかりません。何も登録していません/],
    ['403', () => problem(403, 'forbidden'), /この操作の権限がありません/],
    ['503 receipt-visit-list-unavailable', () => problem(503, 'receipt-visit-list-unavailable'), /レセコンから受付を読めなかったため、作っていません/],
    ['応答なし', () => Promise.reject(new TypeError('Failed to fetch')), /ZEROの受付ができたかどうか確かめられませんでした/],
  ]
  it.each(answers)('［ZERO の受付を作る］の答えが %s のとき', async (name, create, reason) => {
    const calls = fakeServer({ create })
    await openList()
    await refusedCreate(taro)
    await waitFor(() => expect(flat(main())).toMatch(reason))
    await settle()
    focusIsOn(reason, name)
    expect(links(calls)).toHaveLength(0)
  })
})

describe('#1407・HZ-108：断りの文（画面の設計4節）', () => {
  it('結び付けのない受付があるとき、知らせに、同じ来院のときの操作・後から外せないこと・違う来院のときの道の全文が出る。操作は［やめる］、［…の受付に結び付ける］の順', async () => {
    fakeServer()
    await openList()
    await refusedCreate(taro)
    const link = await within(main()).findByRole('button', { name: linkName(taro) })
    const area = within(main()).getByRole('region', { name: '同じ日・同じ診療科の受付' })
    const notice = within(area).getByText(/本日すでに同じ診療科/).closest('[data-kind="warning"]')
    for (const text of [
      '注意：この患者には、本日すでに同じ診療科の ZERO の受付があります（09:05 受付、結び付けなし）。',
      '同じ来院なら、新しく作らずに、その受付をこのレセコンの受付に結び付けてください。結び付けは、後から外せません。',
      '違う来院（同じ日の2回目）なら、結び付けないでください。［やめる］を押し、患者の画面の［受付をもう1つ作る］で2つ目の ZERO の受付を作ってから、レセコンの受付の一覧でこの受付を開き直し、作った受付に結び付けてください。',
    ])
      expect(flat(notice)).toContain(text.replace(/\s/g, ''))
    expect(within(area).getAllByRole('button')).toEqual([within(area).getByRole('button', { name: 'やめる' }), link])
  })
})

// ───────────────────────── 順番を変えても成り立つ ─────────────────────────

describe('#1407・HZ-108：どの順番・間隔で押しても、結び付けは、1秒あけた押しかキーボードの押しでだけ、開いている患者の受付へ1件ずつ送られる（乱数の種を固定）', () => {
  it.each([1407, 1408, 1409])('乱数の種 %i：同じ読みの2人の受付を行き来し、断られた後に、続けての押し・ダブルクリック・［やめる］・見出しの［レセコンの受付に戻る］を混ぜる', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(from: readonly T[]) => from[Math.floor(random() * from.length)]!
    const calls = fakeServer()
    await openList()
    const log: string[] = []
    const expected: Json[] = []
    let tried = 0
    const done = { rapid: 0, double: 0, spaced: 0, keyboard: 0, left: 0 }
    // 終わり方は、どの種でも3通りすべてを通す
    const ends = (['spaced', 'keyboard', 'left', 'spaced', 'left', 'keyboard'] as const).map((e) => ({ e, r: random() })).sort((a, b) => a.r - b.r)
    for (const { e: end } of ends) {
      const c = pick(cases)
      log.push(`開く${c.number}`)
      await refusedCreate(c)
      tried++
      await within(main()).findByRole('button', { name: linkName(c) })
      const count = 2 + Math.floor(random() * 4)
      for (let i = 0; i < count; i++) {
        const kind = i === 0 ? 'rapid' : i === 1 ? 'double' : pick(['rapid', 'double'] as const)
        const name = pick([linkName(c), linkName(c), 'やめる'])
        const wait = kind === 'rapid' ? 50 + Math.floor(random() * 900) : 50 + Math.floor(random() * 3_000)
        clock.now += wait
        log.push(`${kind}:${wait}:${name === 'やめる' ? 'やめる' : '結び付ける'}`)
        await press(button(name), kind === 'rapid' ? 1 : 2)
        done[kind]++
        expect(links(calls).length, `種${seed} ${log.join(' ')}：受けてはいけない押しで送った`).toBe(expected.length)
        expect(matchHeading(), `種${seed} ${log.join(' ')}：画面が移った`).not.toBeNull()
      }
      log.push(end)
      done[end]++
      if (end !== 'left') {
        clock.now += end === 'spaced' ? 1_001 + Math.floor(random() * 2_000) : 50
        await press(button(linkName(c)), end === 'spaced' ? 1 : 0)
        expected.push({ url: `/api/encounters/${c.existing}/receipt-visit-link`, patientId: c.who.patientId, externalVisitRef: c.ref })
        const text = await within(main()).findByText(/結び付けました/)
        expect(flat(text), `種${seed} ${log.join(' ')}`).toContain(`（${c.existingTime}）を、レセコンの受付（${c.time}）に結び付けました：患者ID${no7(c)}`)
      }
      // 見出しの［レセコンの受付に戻る］は、断りの直後でも効く（場所も働きも変わらないので、守りの外）
      await press(within(main()).getAllByRole<HTMLButtonElement>('button', { name: 'レセコンの受付に戻る' })[0]!, 1) // 完了の知らせの下にも同じボタンがある
      await within(main()).findByRole('row', { name: new RegExp(c.number) })
      const sent = links(calls).map((x) => ({ url: x.url, patientId: x.body.patientId, externalVisitRef: x.body.externalVisitRef }))
      expect(sent, `種${seed} ${log.join(' ')}`).toEqual(expected)
      expect(creates(calls), `種${seed} ${log.join(' ')}`).toHaveLength(tried)
    }
    for (const [kind, n] of Object.entries(done)) expect(n, `種${seed}：${kind} を1回も試していない`).toBeGreaterThan(0)
  })
})
