// #1409（リスクA）の実装前の受入テスト：受付一覧のほかの、患者を選ぶ一覧でも、画面の側から行を選ばない（HZ-015・HZ-001）。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1409 の受入条件と申し送り（PR #1406 の臨床安全 R2・動作確認 R1・セキュリティ R1 と既存の問題）、
// experience-design.md 5.3 の「画面の側から行を選ばない」、visit-flow.md 14.3、billing-link-m3-ui.md 3節、patients-ui.md 4.1。
// 受付一覧そのものは #1363 の web/src/reception/selectedRow.acceptance.test.tsx が確かめている。
// 名前の頭の【回帰】は、実装の前から通る試験（今の約束が崩れないことの確かめ）。【Pending】は、実装がないと落ちる試験（実装の PR で、この印だけを外す）。
// 選んだ行の帯は、選んでいないときに出さない形でも、文だけ・押せないボタンを出す形でもよい（置き場と見た目はこのチケットで決めない）。
// 照らすのは、選ばれた行・押せる操作・帯の患者がないことと、Enter を続けても患者が開かないこと。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

const today = '2026-12-18'
const yesterday = '2026-12-17'
const now = '2026-12-18T01:42:00Z' // 日本時間 10:42
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const department = { id: 'dep-1', code: '01', name: '内科' }

// 取り違えやすい組：同じ読み・同じ性別の2人（太郎・太朗）と、別の読みの2人。一覧の先頭はいつも太郎。
const taro: Person = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
const taro2: Person = { patientId: 'p-2', patientNumber: '5679', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' }
const hanako: Person = { patientId: 'p-3', patientNumber: '3456', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const jiro: Person = { patientId: 'p-4', patientNumber: '7890', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1966-06-06', age: 60, sex: 'male' }
const people = [taro, taro2, hanako, jiro]
const no7 = (p: Person) => p.patientNumber.padStart(7, '0')
const identity = (p: Person): Json => ({ ...p, hasSameKana: p === taro || p === taro2, hasActiveIdentityLink: false })

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

// ───────────────────────── 偽のサーバー ─────────────────────────

/** 一覧の1件。key は、その一覧の行の識別子（受付の識別子・予約・訂正の版・処方）になる。 */
type Entry = { key: string; who: Person; over?: Json }
const four: readonly Entry[] = [
  { key: 'r-1', who: taro },
  { key: 'r-2', who: taro2 },
  { key: 'r-3', who: hanako },
  { key: 'r-4', who: jiro },
]
const times: Record<string, string> = { 'r-1': '10:40', 'r-2': '10:55', 'r-3': '11:30', 'r-4': '14:00' }

const receiptRow = ({ key, who, over }: Entry): Json => ({
  externalVisitRef: key,
  externalPatientNumber: `RS${who.patientNumber}`,
  serviceDate: today,
  receiptDepartmentCode: '01',
  receiptPhysicianCode: 'D0001',
  visitTime: times[key] ?? '09:00',
  receiptIdentity: { nameKana: who.nameKana, birthDate: who.birthDate },
  receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
  receiptPhysician: { code: 'D0001', ...doctor },
  zeroPatient: identity(who),
  zeroEncounters: [],
  identityMatch: 'match',
  linkedEncounterId: null,
  linkedToOtherPatient: false,
  ...over,
})
const appointmentRow = ({ key, who, over }: Entry): Json => ({
  appointmentId: key,
  ...identity(who),
  serviceDate: today,
  startTime: times[key] ?? '09:00',
  durationMinutes: 15,
  department,
  attendingPhysician: doctor,
  kind: 'consultation',
  status: 'booked',
  overdue: false,
  encounterId: null,
  cancelReasonKind: null,
  hasMemo: false,
  lastSequence: 1,
  encounterMismatch: false,
  mismatchEncounterId: null,
  ...over,
})
const reviewRow = ({ key, who }: Entry): Json => ({
  kind: 'demographics',
  patient: identity(who),
  versionId: key,
  changedFields: ['address'],
  recordedAt: '2026-12-17T02:00:00Z',
  recordedBy: doctor,
})
const attentionRow = ({ key, who }: Entry): Json => ({
  prescriptionId: key,
  ...identity(who),
  encounterId: `e-${key}`,
  serviceDate: today,
  settlementRequired: true,
  newVersionPending: false,
  slips: [{ slipId: `s-${key}`, slipLabel: '1', issueNumber: 1, handover: 'not-recorded' }],
  outdatedAt: null,
})

type Reply = Response | Promise<Response>
type Server = {
  /** 一覧に並ぶもの。途中で替えられる。 */
  entries: readonly Entry[]
  /** 一覧の応答の差し替え（失敗・403・遅れ）。undefined なら entries を返す。 */
  instead: (url: string) => Reply | undefined
  search: (body: Json) => Reply
  readonly calls: { method: string; url: string }[]
}

function serve(): Server {
  const server: Server = {
    entries: four,
    instead: () => undefined,
    search: () => json({ results: server.entries.map((e) => identity(e.who)), truncated: false }),
    calls: [],
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      server.calls.push({ method, url })
      const list = (path: RegExp, body: () => Json): Reply | undefined => (method === 'GET' && path.test(url) ? (server.instead(url) ?? json(body())) : undefined)
      const listed =
        list(/^\/api\/billing\/receipt-visits\?/, () => ({ date: new URLSearchParams(url.split('?')[1]).get('date') ?? today, items: server.entries.map(receiptRow) })) ??
        list(/^\/api\/appointments/, () => ({
          serverToday: today,
          serverNow: now,
          date: url.includes('overdue') ? null : (new URLSearchParams(url.split('?')[1] ?? '').get('date') ?? today),
          overdueCount: 0,
          mismatchCount: 0,
          items: server.entries.map(appointmentRow),
        })) ??
        list(/^\/api\/patients\/correction-reviews$/, () => ({ items: server.entries.map(reviewRow), truncated: false })) ??
        list(/^\/api\/prescription-slips\/attention$/, () => ({ items: server.entries.map(attentionRow) }))
      if (listed !== undefined) return listed
      if (url === '/api/patients/search') return server.search(JSON.parse(String(init?.body)) as Json)
      if (/\/(correction-reviews|attention)\/count$/.test(url)) return json({ count: server.entries.length })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
      if (url === '/api/reception/options') return json({ departments: [department], physicians: [doctor] })
      const m = /^\/api\/patients\/(p-\d)(\/appointments|\/encounters\/today)?(\?|$)/.exec(url)
      const p = people.find((x) => x.patientId === m?.[1])
      if (method !== 'GET' || m === null || p === undefined) return new Response('', { status: 404 })
      if (m[2] === '/appointments') return json({ serverToday: today, items: [] })
      if (m[2] !== undefined) return json({ patientId: p.patientId, serviceDate: today, items: [] })
      return json({
        ...identity(p),
        demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
        postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor,
        identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
      })
    }),
  )
  return server
}

const clerk = {
  userId: 'dev-clerk',
  displayName: '試験 医事',
  staffId: 'c-1',
  roles: ['clerk'],
  permissions: [
    'patient.basic.read', 'patient.register', 'patient.register.view', 'appointment.manage', 'appointment.manage.view',
    'billing.operate', 'billing.operate.view', 'prescription.print', 'prescription.print.view',
  ],
  idleTimeoutSeconds: 600,
} as unknown as Session

function show(onForbidden: () => void = () => undefined) {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onForbidden={onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
}

beforeEach(() => {
  // 時計だけを止める（「今日」と、今の時刻に近い予約を決めるため）。待ち合わせの時計は本物のまま
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(now) })
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

// ───────────────────────── 見えるもの・操作 ─────────────────────────

const main = () => screen.getByRole('main')
/** 描画の後の効果（フォーカスの移し方）まで待つ。 */
const settle = () => act(async () => new Promise<void>((r) => setTimeout(r, 20)))
/** 患者の行（列の見出しの行を除く）。 */
const rows = () => within(main()).queryAllByRole('row').filter((r) => people.some((p) => (r.getAttribute('aria-label') ?? '').includes(p.patientNumber)))
const personOf = (row: Element | null | undefined) => people.find((p) => (row?.getAttribute('aria-label') ?? '').includes(p.patientNumber)) ?? null
const rowOf = (p: Person): HTMLElement => {
  const row = rows().find((r) => personOf(r) === p)
  if (row === undefined) throw new Error(`患者ID ${no7(p)} の行がない`)
  return row
}
const chosen = () => rows().filter((r) => r.getAttribute('aria-selected') === 'true').map((r) => personOf(r)?.name)
const band = () => screen.queryByRole('region', { name: '選んだ行の操作' })
const bandButtons = () => (band() === null ? [] : within(band()!).queryAllByRole<HTMLButtonElement>('button').filter((b) => !b.disabled).map((b) => b.textContent))
/** 開いている患者（帯2）。開いていなければ null。 */
const opened = () => {
  const text = screen.queryByRole('region', { name: '開いている患者' })?.textContent ?? ''
  return people.find((p) => text.includes(no7(p)))?.name ?? null
}
const patientReads = (server: Server) => server.calls.filter((c) => /^\/api\/patients\/p-\d(\/|\?|$)/.test(c.url)).map((c) => c.url)

/** 今フォーカスのある所で Enter を押す（本物のブラウザと同じく、止められなければ、ボタンは押され、欄からはその書式が送られる）。 */
async function enter(times_ = 1): Promise<void> {
  for (let i = 0; i < times_; i++) {
    const at = document.activeElement ?? document.body
    const goesOn = fireEvent.keyDown(at, { key: 'Enter' })
    if (goesOn && at instanceof HTMLButtonElement) fireEvent.click(at, { detail: 0 })
    if (goesOn && at instanceof HTMLInputElement && at.form !== null) fireEvent.submit(at.form)
    fireEvent.keyUp(at, { key: 'Enter' })
    await settle()
  }
}
/** 押す（本物のブラウザと同じく、押したボタン・行にフォーカスを置いてから）。 */
function press(button: HTMLElement): void {
  act(() => button.focus())
  fireEvent.click(button)
}

/** 職員が選んでいない：選ばれた行がなく、帯に押せる操作も患者もない。フォーカスも行の上にない。 */
function expectNothingChosen(where: string): void {
  expect(rows().length, `${where}：一覧に行が出ていない（場面の作り違い）`).toBeGreaterThan(0)
  expect(chosen(), `${where}：職員が選んでいない行が選ばれている`).toEqual([])
  expect(within(main()).queryAllByText('選択中'), `${where}：「選択中」が出ている`).toHaveLength(0)
  expect(bandButtons(), `${where}：選んでいないのに、帯に押せる操作がある`).toEqual([])
  for (const p of people) expect(band()?.textContent ?? '', `${where}：選んでいないのに、帯に患者が出ている`).not.toContain(p.patientNumber)
  expect(personOf(document.activeElement), `${where}：フォーカスが、職員の選んでいない行の上にある`).toBeNull()
}
/** 選んでいないところで Enter を続けても、患者が開かず、一覧のまま。 */
async function expectEnterOpensNothing(server: Server, heading: string, where: string): Promise<void> {
  const before = patientReads(server).length
  const openedBefore = opened()
  await enter(3)
  await waitFor(() => expect(rows().length).toBeGreaterThan(0))
  expect(patientReads(server).slice(before), `${where}：Enter だけで患者を開いた`).toEqual([])
  expect(opened(), `${where}：Enter だけで開いている患者が変わった`).toBe(openedBefore)
  expect(within(main()).getAllByRole('heading', { level: 1 })[0]?.textContent, `${where}：Enter だけで別の画面へ移った`).toContain(heading)
  expectNothingChosen(`${where}の Enter の後`)
}

type ListCase = { list: string; nav: RegExp; heading: string; reread: string; open: string }
const receipts: ListCase = { list: 'レセコンの受付', nav: /^レセコンの受付$/, heading: 'レセコンの受付', reread: '一覧を読み直す', open: '照らし合わせる' }
const appointments: ListCase = { list: '予約一覧', nav: /^予約一覧$/, heading: '予約一覧', reread: '一覧を読み直す', open: '患者を開いて受け付ける' }
const reviews: ListCase = { list: '訂正の確かめ待ち', nav: /^訂正の確かめ待ち/, heading: '訂正の確かめ待ち', reread: '読み直す', open: '患者を開く' }
const attention: ListCase = { list: '処方箋の対応待ち', nav: /^処方箋の対応待ち/, heading: '処方箋の対応待ち', reread: '一覧を読み直す', open: '処方箋の画面を開く' }

async function goTo(c: ListCase): Promise<void> {
  press(await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: c.nav }))
  await waitFor(() => expect(within(main()).getAllByRole('heading', { level: 1 })[0]?.textContent).toContain(c.heading))
}
async function openList(c: ListCase): Promise<void> {
  await goTo(c)
  await waitFor(() => expect(rows().length).toBeGreaterThan(0))
  await settle()
}
const isBusy = () => within(main()).queryByText(/読み込んでいます/) !== null
async function reread(c: ListCase): Promise<void> {
  press(within(main()).getByRole('button', { name: c.reread }))
  await settle()
  await waitFor(() => expect(isBusy()).toBe(false))
  await settle()
}

// ───────────────────────── どの一覧でも（受入条件2・3） ─────────────────────────

describe.each([
  // 実装の前は、レセコンの受付・予約一覧・訂正の確かめ待ちが、画面の側から行を選ぶ。処方箋の対応待ちは選ばない
  { c: receipts, mark: '【Pending】', later: '【Pending】', gone: '【回帰】' },
  // 予約一覧は、読み直しではもう選ばない（開いたときと日付を変えたときだけ選ぶ）
  { c: appointments, mark: '【Pending】', later: '【回帰】', gone: '【回帰】' },
  { c: reviews, mark: '【Pending】', later: '【Pending】', gone: '【Pending】' },
  { c: attention, mark: '【回帰】', later: '【回帰】', gone: '【回帰】' },
])('#1409 受入条件2・3・HZ-015：$c.list は、画面の側から行を選ばない', ({ c, mark, later, gone }) => {
  it(`${mark}開いた直後：どの行も選ばれておらず、Enter を続けても患者が開かない`, async () => {
    const server = serve()
    show()
    await openList(c)
    expectNothingChosen('開いた直後')
    await expectEnterOpensNothing(server, c.heading, '開いた直後')
  })

  it(`${mark}何も選ばずに読み直した後：どの行も選ばれておらず、Enter を続けても患者が開かない（並びが替わり、先頭が別の患者になっても）`, async () => {
    const server = serve()
    show()
    await openList(c)
    server.entries = [four[1]!, four[0]!, four[2]!]
    await reread(c)
    expect(rows().map(personOf)).toEqual([taro2, taro, hanako])
    expectNothingChosen('読み直した後')
    await expectEnterOpensNothing(server, c.heading, '読み直した後')
  })

  it(`${later}0件の一覧を読み直して行が届いた後：どの行も選ばれておらず、Enter を続けても患者が開かない`, async () => {
    const server = serve()
    server.entries = []
    show()
    await goTo(c)
    await waitFor(() => expect(isBusy()).toBe(false))
    server.entries = four
    await reread(c)
    expectNothingChosen('行が届いた後')
    await expectEnterOpensNothing(server, c.heading, '行が届いた後')
  })

  it(`${later}最初の読みが失敗し、読み直した後：どの行も選ばれておらず、Enter を続けても患者が開かない`, async () => {
    const server = serve()
    server.instead = () => json({}, 500)
    show()
    await goTo(c)
    await within(main()).findByText(/読み込めませんでした/)
    server.instead = () => undefined
    await reread(c)
    expectNothingChosen('失敗の後の読み直し')
    await expectEnterOpensNothing(server, c.heading, '失敗の後の読み直し')
  })

  it(`${gone}選んだ行が読み直しで消えた後：代わりの行を選ばない。もう一度読み直しても選ばない`, async () => {
    const server = serve()
    show()
    await openList(c)
    press(rowOf(hanako))
    expect(chosen()).toEqual([hanako.name])
    server.entries = four.filter((e) => e.who !== hanako)
    await reread(c)
    expectNothingChosen('選んだ行が消えた後')
    await expectEnterOpensNothing(server, c.heading, '選んだ行が消えた後')
    await reread(c)
    expectNothingChosen('もう一度読み直した後')
  })

  it('【回帰】職員が選んだ行は、読み直しで並びが替わっても同じ患者のまま。先頭でないその行の Enter と帯のボタンは、その患者だけを開く', async () => {
    for (const how of ['Enter', '帯のボタン']) {
      const server = serve()
      show()
      await openList(c)
      press(rowOf(taro2))
      server.entries = [four[2]!, four[0]!, four[3]!, four[1]!]
      await reread(c)
      expect(chosen(), how).toEqual([taro2.name])
      expect(band()?.textContent, how).toContain(no7(taro2))
      if (how === 'Enter') {
        rowOf(taro2).focus()
        await enter()
      } else press(within(band()!).getByRole('button', { name: c.open }))
      await waitFor(() => expect(opened(), how).toBe(taro2.name))
      expect([...new Set(patientReads(server).map((u) => /p-\d/.exec(u)?.[0]))], how).toEqual([taro2.patientId])
      cleanup()
    }
  })

  it('【回帰】キーボードだけでも選べる：Tab で入る行は先頭の1つで、↓で2行目へ移ると、2行目の患者だけが選ばれる', async () => {
    serve()
    show()
    await openList(c)
    expect(rows().filter((r) => r.tabIndex === 0)).toEqual([rowOf(taro)])
    act(() => rowOf(taro).focus())
    expect(chosen()).toEqual([taro.name])
    fireEvent.keyDown(rowOf(taro), { key: 'ArrowDown' })
    expect(chosen()).toEqual([taro2.name])
    expect(band()?.textContent).toContain(no7(taro2))
    expect(band()?.textContent).not.toContain(no7(taro))
  })
})

// ───────────────────────── 日付の欄（申し送り：PR #1406 の臨床安全 R2・動作確認 R1） ─────────────────────────

const dateField = (c: ListCase) => within(main()).getByLabelText<HTMLInputElement>(c === receipts ? '日付' : '予約の日')
async function typeDate(c: ListCase, date: string): Promise<void> {
  const field = dateField(c)
  field.focus()
  fireEvent.change(field, { target: { value: date.replaceAll('-', '/') } })
  await settle()
}

describe.each([{ c: receipts }, { c: appointments }])('#1409 受入条件2・HZ-015・HZ-001：$c.list の日付の欄', ({ c }) => {
  it.each([
    ['前の日に変えた', yesterday],
    ['同じ日のまま', today],
  ])('【Pending】%s Enter を続けて押しても、読み終えた後にどの行も選ばれず、患者が開かない', async (_, date) => {
    const server = serve()
    show()
    await openList(c)
    await typeDate(c, date)
    const asked = server.calls.length
    await enter()
    await waitFor(() => expect(rows().length).toBeGreaterThan(0))
    await waitFor(() => expect(isBusy()).toBe(false))
    await settle()
    expect(server.calls.slice(asked).some((x) => x.url.includes(date)), `${date} の一覧を読んでいない（場面の作り違い）`).toBe(true)
    expectNothingChosen('日付の欄の Enter の後')
    await expectEnterOpensNothing(server, c.heading, '日付の欄の Enter の後')
  })

  it('【Pending】職員が行を選んだ後に日付を変えたら、その行も先頭の行も選ばれず、Enter を続けても患者が開かない', async () => {
    const server = serve()
    show()
    await openList(c)
    press(rowOf(taro2))
    // 前の日の一覧には、別の行の識別子で同じ患者たちが並ぶ
    server.entries = four.map((e) => ({ ...e, key: `y-${e.key}` }))
    await typeDate(c, yesterday)
    await enter()
    await waitFor(() => expect(rows().length).toBeGreaterThan(0))
    await waitFor(() => expect(isBusy()).toBe(false))
    await settle()
    expectNothingChosen('日付を変えた後')
    await expectEnterOpensNothing(server, c.heading, '日付を変えた後')
  })

  it.each(c === receipts ? ['日付を変える'] : ['前の日', '次の日', '今日', '表示する'])('【Pending】［%s］を押した後も、どの行も選ばれず、Enter を続けても患者が開かない', async (name) => {
    const server = serve()
    show()
    await openList(c)
    if (c === receipts) await typeDate(c, yesterday)
    press(within(main()).getByRole('button', { name }))
    await settle()
    await waitFor(() => expect(rows().length).toBeGreaterThan(0))
    await waitFor(() => expect(isBusy()).toBe(false))
    await settle()
    expectNothingChosen(`［${name}］の後`)
    await expectEnterOpensNothing(server, c.heading, `［${name}］の後`)
  })
})

describe('#1409 受入条件3・HZ-015・HZ-001：予約一覧の、日付のほかの選び直し', () => {
  it.each(['担当医の絞り込みを変えた', '［日ごとの一覧に戻る］を押した'])('【Pending】%s後：前に選んだ行も先頭の行も選ばれず、Enter を続けても患者が開かない', async (how) => {
    const server = serve()
    show()
    await openList(appointments)
    const settled = async () => {
      await settle()
      await waitFor(() => expect(isBusy()).toBe(false))
      await settle()
    }
    if (how.includes('担当医')) {
      press(rowOf(taro2))
      const physician = within(main()).getByLabelText<HTMLSelectElement>('担当医')
      act(() => physician.focus())
      fireEvent.change(physician, { target: { value: doctor.staffId } })
    } else {
      press(within(main()).getByRole('button', { name: '表示する' }))
      await settled()
      press(rowOf(taro2))
      press(within(main()).getByRole('button', { name: '日ごとの一覧に戻る' }))
    }
    await settled()
    if (how.includes('担当医')) expect(server.calls.at(-1)?.url, '絞った一覧を読んでいない（場面の作り違い）').toContain(doctor.staffId)
    else expect(within(main()).queryByRole('button', { name: '日ごとの一覧に戻る' })).toBeNull()
    expectNothingChosen(how)
    await expectEnterOpensNothing(server, appointments.heading, how)
  })
})

// ───────────────────────── レセコンの受付：開いたときの置き場と、行の種類（受入条件2） ─────────────────────────

describe('#1409 受入条件2：レセコンの受付を開いた直後（HZ-015・HZ-001）', () => {
  it.each<[string, Json]>([
    ['照らし合わせる行', {}],
    ['ZERO の受付に結び付いた行（Enter が会計連携を開く）', { linkedEncounterId: 'e-9' }],
    ['患者の対応のない行（Enter が、開いている患者を閉じて対応づけの手順を出す）', { zeroPatient: null, zeroEncounters: null, identityMatch: 'not_comparable' }],
  ])('【Pending】先頭が、%sでも：選ばれておらず、Enter を続けても一覧のまま', async (_, over) => {
    const server = serve()
    server.entries = [{ ...four[0]!, over }, ...four.slice(1)]
    show()
    await openList(receipts)
    expectNothingChosen('開いた直後')
    await expectEnterOpensNothing(server, receipts.heading, '開いた直後')
  })

  it('【Pending】フォーカスは、行でも body でもなく一覧の区画（experience-design.md 5.3）。そこから↓で先頭の行に入って初めて選ばれ、Enter でその患者が開く', async () => {
    serve()
    show()
    await openList(receipts)
    const area = document.activeElement as HTMLElement
    expect(area, 'フォーカスが body に落ちている').not.toBe(document.body)
    expect(area.contains(rowOf(taro)) && area !== rowOf(taro), `フォーカスが一覧の区画にない（<${area.tagName.toLowerCase()}>）`).toBe(true)
    fireEvent.keyDown(area, { key: 'ArrowDown' })
    await settle()
    expect(chosen()).toEqual([taro.name])
    expect(document.activeElement).toBe(rowOf(taro))
    await enter()
    await waitFor(() => expect(opened()).toBe(taro.name))
  })

  it('【Pending】読み込みの間に職員がフォーカスを動かしていたら、読み終えても奪わず、行も選ばない', async () => {
    const server = serve()
    let release: (r: Response) => void = () => undefined
    server.instead = () => new Promise<Response>((r) => (release = r))
    show()
    await goTo(receipts)
    const field = dateField(receipts)
    field.focus()
    await act(async () => release(json({ date: today, items: four.map(receiptRow) })))
    await settle()
    expect(document.activeElement).toBe(field)
    expectNothingChosen('読み終えた後')
  })
})

// ───────────────────────── レセコンの受付：403 で患者の行を消す（申し送り：PR #1406 のセキュリティ R1） ─────────────────────────

describe('#1409 申し送り・HZ-001：レセコンの受付の読み直しが 403 のとき', () => {
  it('【回帰】同じ日の［一覧を読み直す］が 403 なら、出ていた患者の行と選んだ行の帯が消え、セッションを問い直し（onForbidden）、Enter を続けても患者が開かない', async () => {
    const server = serve()
    const onForbidden = vi.fn()
    show(onForbidden)
    await openList(receipts)
    press(rowOf(taro2))
    expect(band()?.textContent).toContain(no7(taro2))
    server.instead = () => problem(403, 'forbidden')
    await reread(receipts)
    expect(await within(main()).findByText(/この画面を使う権限がありません/)).toBeTruthy()
    expect(onForbidden).toHaveBeenCalled()
    expect(rows(), '403 の後に患者の行が残っている').toEqual([])
    expect(band(), '403 の後に、選んだ行の帯が残っている').toBeNull()
    for (const p of people) for (const value of [p.patientNumber, p.name, p.nameKana]) expect(main().textContent, '403 の後に患者の情報が残っている').not.toContain(value)
    const before = patientReads(server).length
    await enter(3)
    expect(patientReads(server).slice(before)).toEqual([])
  })
})

// ───────────────────────── レセコンの受付：照らし合わせる画面から戻る（申し送り：PR #1406 のセキュリティの既存の問題） ─────────────────────────

const matchHeading = 'レセコンの受付を照らし合わせる'
async function match(p: Person): Promise<void> {
  press(rowOf(p))
  press(within(band()!).getByRole('button', { name: '照らし合わせる' }))
  await screen.findByRole('heading', { name: matchHeading })
}
async function backToReceipts(): Promise<void> {
  press(screen.getAllByRole('button', { name: 'レセコンの受付に戻る' })[0]!)
  await waitFor(() => expect(screen.queryByRole('heading', { name: matchHeading })).toBeNull())
  await settle()
  await waitFor(() => expect(isBusy()).toBe(false))
  await settle()
}
const missingNotice = () => within(main()).queryByText(/前に選んでいた受付が一覧にありません/)

describe('#1409 申し送り・HZ-015・HZ-001：照らし合わせる画面から、レセコンの受付へ戻る', () => {
  it('【回帰】戻ったときの読みが成功すれば、照らし合わせていた受付だけが選ばれ、フォーカスもその行', async () => {
    serve()
    show()
    await openList(receipts)
    await match(hanako)
    await backToReceipts()
    expect(chosen()).toEqual([hanako.name])
    expect(document.activeElement).toBe(rowOf(hanako))
  })

  const failures: [string, () => Reply][] = [
    ['レセコンを読めない（503）', () => problem(503, 'receipt-visit-list-unavailable')],
    ['サーバーの失敗（500）', () => json({}, 500)],
    ['通信の失敗', () => Promise.reject(new TypeError('Failed to fetch'))],
  ]
  it.each(failures)('【Pending】戻ったときの読みが失敗し（%s）、読み直しても失敗した後に、読み直せた：照らし合わせていた受付だけが選ばれ、先頭の患者は選ばれない', async (_, fail) => {
    const server = serve()
    show()
    await openList(receipts)
    await match(hanako)
    server.instead = fail
    await backToReceipts()
    expect(rows()).toEqual([])
    await reread(receipts)
    expect(rows()).toEqual([])
    server.instead = () => undefined
    await reread(receipts)
    expect(chosen()).toEqual([hanako.name])
    expect(band()?.textContent).toContain(no7(hanako))
    expect(missingNotice()).toBeNull()
  })

  it('【Pending】戻ったときの読みが失敗し、読み直したらその受付が消えていた：どの行も選ばれず、「前に選んでいた受付が一覧にありません」と出て、Enter を続けても患者が開かない', async () => {
    const server = serve()
    show()
    await openList(receipts)
    await match(hanako)
    server.instead = () => problem(503, 'receipt-visit-list-unavailable')
    await backToReceipts()
    server.instead = () => undefined
    server.entries = four.filter((e) => e.who !== hanako)
    await reread(receipts)
    expectNothingChosen('その受付が消えていた')
    expect(missingNotice(), '選んでいた受付がないことを知らせていない').not.toBeNull()
    // 読み直した一覧で照らす。開いている患者（帯2の花子）も変わらない
    await expectEnterOpensNothing(server, receipts.heading, 'その受付が消えていた')
    expect(opened()).toBe(hanako.name)
  })

  it('【Pending】戻ったときの読みが失敗し、別の日に変えた：前の日の受付を引き継がず、どの行も選ばれず、消えたという知らせも出さない', async () => {
    const server = serve()
    show()
    await openList(receipts)
    await match(hanako)
    server.instead = () => problem(503, 'receipt-visit-list-unavailable')
    await backToReceipts()
    server.instead = () => undefined
    server.entries = four.map((e) => ({ ...e, key: `y-${e.key}` }))
    await typeDate(receipts, yesterday)
    await enter()
    await waitFor(() => expect(rows().length).toBeGreaterThan(0))
    await settle()
    expectNothingChosen('別の日に変えた後')
    expect(missingNotice()).toBeNull()
    await expectEnterOpensNothing(server, receipts.heading, '別の日に変えた後')
  })

  it('【回帰】選んだ後の読み直しが失敗し、もう一度読み直した：職員が選んでいた受付のまま', async () => {
    const server = serve()
    show()
    await openList(receipts)
    press(rowOf(hanako))
    server.instead = () => problem(503, 'receipt-visit-list-unavailable')
    await reread(receipts)
    expect(rows()).toEqual([])
    server.instead = () => undefined
    await reread(receipts)
    expect(chosen()).toEqual([hanako.name])
  })

  it('【Pending】左の列から開き直したとき・結び付いた受付の会計連携から戻ったとき：先頭の患者は選ばれない（選ばれてよいのは、職員が開いた受付だけ）', async () => {
    const server = serve()
    server.entries = [four[0]!, { ...four[1]!, over: { linkedEncounterId: 'e-9' } }, four[2]!]
    show()
    await openList(receipts)
    press(rowOf(taro2))
    press(within(band()!).getByRole('button', { name: '結び付いた受付の会計連携を開く' }))
    await waitFor(() => expect(opened()).toBe(taro2.name))
    await openList(receipts)
    expect(chosen().filter((name) => name !== taro2.name), '職員が開いていない行が選ばれている').toEqual([])
    if (chosen().length === 0) await expectEnterOpensNothing(server, receipts.heading, '会計連携から戻った後')
    else expect(band()?.textContent).toContain(no7(taro2))
  })
})

// ───────────────────────── 患者を探す（受入条件3。patients-ui.md 4.1） ─────────────────────────
// PM の決定（2026-12-30、#1409）：結果が2件以上のときは、画面の側から行を選ばない。1件だけのときは、職員が入れた条件に合うただ1人なので、今の動き（その行を選び、フォーカスを移す。自動では開かない）を残す。
// 2件以上のときのフォーカスの置き場は決まっていないので、行の上にないことだけを照らす。この画面に、続きを読み足す操作はない（50件で打ち切り、条件を足すよう知らせる）。

describe('#1409 受入条件3・HZ-001・HZ-015：患者を探す', () => {
  const askKana = (value = 'カクウ', how: '欄の Enter' | '［探す］' = '欄の Enter') => {
    const kana = within(main()).getByLabelText<HTMLInputElement>('カナ（先頭から）')
    act(() => kana.focus())
    fireEvent.change(kana, { target: { value } })
    if (how === '欄の Enter') fireEvent.submit(kana.form!)
    else press(within(main()).getByRole('button', { name: '探す' }))
  }
  const found = (entries: readonly Entry[], truncated = false) => json({ results: entries.map((e) => identity(e.who)), truncated })
  /** 結果が1件のとき：その1人だけが選ばれ、フォーカスもその行。前の結果の患者は帯に残らない。 */
  const expectOnly = (p: Person, where: string) => {
    expect(rows().map(personOf), where).toEqual([p])
    expect(chosen(), where).toEqual([p.name])
    expect(document.activeElement, where).toBe(rowOf(p))
    expect(band()?.textContent, where).toContain(no7(p))
    for (const other of people) if (other !== p) expect(band()?.textContent, `${where}：前に選んだ患者が帯に残っている`).not.toContain(no7(other))
  }
  const expectEnterOpensOnly = async (server: Server, p: Person) => {
    expect(patientReads(server), '開く前に患者を読んだ').toEqual([])
    await enter()
    await waitFor(() => expect(opened()).toBe(p.name))
    expect([...new Set(patientReads(server).map((u) => /p-\d/.exec(u)?.[0]))]).toEqual([p.patientId])
  }
  const goSearch = () => press(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /^患者を探す/ }))

  it('【回帰】探しただけでは、1件でも、2件以上でも、患者が開かない', async () => {
    for (const n of [1, 4]) {
      const server = serve()
      server.entries = four.slice(0, n)
      show()
      goSearch()
      askKana()
      await waitFor(() => expect(rows()).toHaveLength(n))
      await settle()
      expect(patientReads(server), `${n}件`).toEqual([])
      expect(opened()).toBeNull()
      cleanup()
    }
  })

  it('【Pending】結果を待つ間に職員が別の条件の欄へ移っていたら、フォーカスを結果の行へ奪わず、その欄の Enter で先頭の患者が開かない', async () => {
    const server = serve()
    let release: (r: Response) => void = () => undefined
    server.search = () => new Promise<Response>((r) => (release = r))
    show()
    goSearch()
    askKana()
    await settle()
    const birth = within(main()).getByLabelText('生年月日')
    birth.focus()
    await act(async () => release(json({ results: four.map((e) => identity(e.who)), truncated: false })))
    await waitFor(() => expect(rows()).toHaveLength(4))
    await settle()
    expect(document.activeElement, '書いている欄からフォーカスを奪った').toBe(birth)
    await enter()
    expect(patientReads(server)).toEqual([])
    expect(opened()).toBeNull()
  })

  it.each([
    ['同じ読みの2件', '欄の Enter', 2, false],
    ['同じ読みの2件', '［探す］', 2, false],
    ['4件', '欄の Enter', 4, false],
    ['打ち切られた結果（51件以上の知らせつき）', '欄の Enter', 4, true],
  ] as const)('【Pending】%sを、%sで出した後：どの行も選ばれず、Enter を続けても患者が開かない', async (_, how, n, truncated) => {
    const server = serve()
    server.search = () => found(four.slice(0, n), truncated)
    show()
    goSearch()
    askKana('カクウ', how)
    await waitFor(() => expect(rows()).toHaveLength(n))
    await settle()
    expect(within(main()).queryAllByText(/51件以上あります/)).toHaveLength(truncated ? 1 : 0)
    expectNothingChosen('探した後')
    await expectEnterOpensNothing(server, '患者を探す', '探した後')
  })

  it('【回帰】2件以上の結果からは、職員がキーボードで選べる：Tab で入る行は先頭の1つで、↓で2行目へ移って Enter を押すと、2行目の患者だけが開く', async () => {
    const server = serve()
    show()
    goSearch()
    askKana()
    await waitFor(() => expect(rows()).toHaveLength(4))
    await settle()
    expect(rows().filter((r) => r.tabIndex === 0)).toEqual([rowOf(taro)])
    act(() => rowOf(taro).focus())
    expect(chosen()).toEqual([taro.name])
    fireEvent.keyDown(rowOf(taro), { key: 'ArrowDown' })
    await settle()
    expect(chosen()).toEqual([taro2.name])
    expect(band()?.textContent).toContain(no7(taro2))
    await expectEnterOpensOnly(server, taro2)
  })

  it('【回帰】結果が1件だけのときは、今の動きのまま：その行が選ばれてフォーカスも移るが、自動では開かず、Enter でその患者だけが開く', async () => {
    const server = serve()
    server.search = () => found([four[2]!])
    show()
    goSearch()
    askKana('カクウ　ハナコ')
    await waitFor(() => expect(rows()).toHaveLength(1))
    await settle()
    expectOnly(hanako, '1件の結果')
    await expectEnterOpensOnly(server, hanako)
  })

  // 条件を変えて探し直す。each の1つずつが、出る結果（失敗は null）と、職員が押す行
  type Ask = { result: readonly Entry[] | null; press?: Person }
  const one = (p: Person): Ask => ({ result: four.filter((e) => e.who === p) })
  const sameKana: Ask = { result: four.slice(0, 2) }
  it.each<[string, string, Ask[]]>([
    ['【Pending】', '1件（太郎）→ 太郎を含む4件', [one(taro), { result: four }]],
    ['【Pending】', '1件（花子）→ 花子を含まない2件', [one(hanako), sameKana]],
    ['【Pending】', '2件で太朗を押す → 太朗を含む4件', [{ ...sameKana, press: taro2 }, { result: four }]],
    ['【Pending】', '1件（花子）→ 0件 → 4件', [one(hanako), { result: [] }, { result: four }]],
    ['【Pending】', '1件（花子）→ 失敗 → 4件', [one(hanako), { result: null }, { result: four }]],
    ['【Pending】', '2件で太朗を押す → 1件（花子）→ 2件', [{ ...sameKana, press: taro2 }, one(hanako), sameKana]],
    ['【回帰】', '4件で太朗を押す → 1件（花子）', [{ result: four, press: taro2 }, one(hanako)]],
    ['【回帰】', '1件（花子）→ 1件（太郎）', [one(hanako), one(taro)]],
  ])('%s条件を変えて探し直す（%s）：前の選びが残らず、選ばれるのは1件だけの結果のその患者だけ。Enter を続けても、ほかの患者は開かない', async (_, name, asks) => {
    const server = serve()
    show()
    goSearch()
    for (const [i, ask] of asks.entries()) {
      const where = `${name} の${i + 1}回目`
      server.search = () => (ask.result === null ? json({}, 500) : found(ask.result))
      askKana(`カクウ${'　タロウ'.slice(0, i)}`)
      const n = ask.result?.length ?? 0
      if (ask.result === null) await within(main()).findByText(/探せませんでした/)
      else if (n === 0) await within(main()).findByText(/条件に合う患者はいません/)
      else await waitFor(() => expect(rows().map(personOf), where).toEqual(ask.result!.map((e) => e.who)))
      await settle()
      if (n === 1) expectOnly(ask.result![0]!.who, where)
      else if (n === 0) {
        expect(rows(), where).toEqual([])
        expect(bandButtons(), `${where}：結果がないのに、帯に押せる操作がある`).toEqual([])
      } else if (i > 0) expectNothingChosen(where) // 1回目の2件以上は、上の試験で確かめている
      if (ask.press !== undefined) {
        press(rowOf(ask.press))
        expect(chosen(), where).toEqual([ask.press.name])
      }
    }
    const last = asks.at(-1)!.result!
    if (last.length === 1) await expectEnterOpensOnly(server, last[0]!.who)
    else await expectEnterOpensNothing(server, '患者を探す', name)
  })

  it.each([
    ['【Pending】', '1件（花子）の応答が、後に頼んだ4件より遅れて届いた：4件のまま、どの行も選ばれない', [four[2]!], four],
    ['【回帰】', '4件の応答が、後に頼んだ1件（花子）より遅れて届いた：花子だけが選ばれたまま', four, [four[2]!]],
  ])('%s%s', async (_, __, late, latest) => {
    const server = serve()
    let release: (r: Response) => void = () => undefined
    server.search = () => new Promise<Response>((r) => (release = r))
    show()
    goSearch()
    askKana('カクウ')
    await settle()
    server.search = () => found(latest)
    askKana('カクウ　タ')
    await waitFor(() => expect(rows()).toHaveLength(latest.length))
    await act(async () => release(found(late)))
    await settle()
    expect(rows().map(personOf)).toEqual(latest.map((e) => e.who))
    if (latest.length === 1) {
      expectOnly(hanako, '遅れた応答の後')
      await expectEnterOpensOnly(server, hanako)
    } else {
      expectNothingChosen('遅れた応答の後')
      await expectEnterOpensNothing(server, '患者を探す', '遅れた応答の後')
    }
  })
})

// ───────────────────────── 順番を変えても成り立つ（design-and-verification.md 3.5） ─────────────────────────

/** 種を固定した乱数（mulberry32）。 */
function mulberry32(seed: number): () => number {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6d2b79f5) >>> 0
    let t = a
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

describe('#1409・HZ-015・HZ-001：どの順番で操作しても、レセコンの受付で選ばれているのは職員が選んだ受付だけで、Enter が開くのもその患者だけ（乱数の種を固定）', () => {
  it.each([1409, 822, 20261230])('【Pending】種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)]!
    const server = serve()
    const unavailable = () => problem(503, 'receipt-visit-list-unavailable')
    show()
    await openList(receipts)
    let expected: Person | null = null
    const log: string[] = []
    const done = new Map<string, number>()
    const count = (name: string) => done.set(name, (done.get(name) ?? 0) + 1)

    /** 一覧の中身を入れ替え、ときどき1件を落とす。選んでいた受付が落ちたら、期待は「何も選ばない」。 */
    const shuffle = (): void => {
      const xs = [...four].sort(() => random() - 0.5)
      server.entries = random() < 0.4 ? xs.slice(1) : xs
    }
    const afterRead = (): void => {
      if (expected !== null && !server.entries.some((e) => e.who === expected)) {
        expected = null
        count('選んでいた受付が消えた')
      }
    }
    const failThenReread = async (): Promise<void> => {
      server.instead = () => undefined
      shuffle()
      await reread(receipts)
      afterRead()
    }
    const steps: Record<string, () => Promise<void>> = {
      行を押す: async () => {
        expected = personOf(pick(rows()))
        press(rowOf(expected!))
      },
      '↓で次の行へ': async () => {
        // 選んでいなければ、Tab で先頭の行に入る
        const list = rows()
        const at: number = expected === null ? -1 : list.indexOf(rowOf(expected))
        const entry = list[Math.max(at, 0)]!
        act(() => entry.focus())
        if (at >= 0) fireEvent.keyDown(entry, { key: 'ArrowDown' })
        expected = personOf(list[Math.min(at + 1, list.length - 1)])
      },
      読み直す: async () => {
        shuffle()
        await reread(receipts)
        afterRead()
      },
      '読み直しが失敗して、もう一度': async () => {
        server.instead = unavailable
        await reread(receipts)
        await failThenReread()
      },
      '日付の欄で Enter を続ける': async () => {
        shuffle()
        await typeDate(receipts, pick([today, yesterday]))
        await enter(3)
        await waitFor(() => expect(rows().length).toBeGreaterThan(0))
        expected = null
      },
      照らし合わせて戻る: async () => {
        expected = personOf(pick(rows()))
        await match(expected!)
        expect(opened(), log.join(' → ')).toBe(expected!.name)
        shuffle()
        await backToReceipts()
        afterRead()
      },
      '照らし合わせて戻る読みが失敗して、読み直す': async () => {
        expected = personOf(pick(rows()))
        await match(expected!)
        server.instead = unavailable
        await backToReceipts()
        await failThenReread()
      },
      左の列から開き直す: async () => {
        await openList(receipts)
        expected = null
      },
    }
    const names = Object.keys(steps)
    // どの操作も1回は通るように、全部を並べ替えたものの後に、選んだものを足す
    const order = [...names].sort(() => random() - 0.5).concat(Array.from({ length: 10 }, () => pick(names)))
    for (const name of order) {
      log.push(name)
      const where = `種 ${seed}：${log.join(' → ')}`
      await steps[name]!()
      await settle()
      count(name)
      const want = expected as Person | null
      expect(chosen(), where).toEqual(want === null ? [] : [want.name])
      for (const p of people) if (p !== want) expect(band()?.textContent ?? '', where).not.toContain(no7(p))
      if (want !== null) expect(band()?.textContent, where).toContain(no7(want))
      const on = personOf(document.activeElement)
      if (on !== null) expect(on.name, `${where}：フォーカスが、選んでいない行の上にある`).toBe(want?.name)
    }
    // 最後の Enter：選んだ行の上ならその患者、選んでいなければ誰も開かない
    const last = expected as Person | null
    const before = opened()
    if (last !== null) act(() => rowOf(last).focus())
    await enter()
    await waitFor(() => expect(opened(), `種 ${seed}：${log.join(' → ')} → Enter`).toBe(last?.name ?? before))
    expect(names.filter((n) => !done.has(n)), '一度も通っていない操作').toEqual([])
  })
})
