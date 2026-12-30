// #1476（リスクA）の実装前の受入テスト：応答を待つ間に検索の欄を打ち直したら、前の条件の結果へフォーカスを移さず、続けての Enter で前の条件の患者を開かない（HZ-015・HZ-001）。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1476 の受入条件、PR #1467 の画面の確認の E2（再現の手順）、patients-ui.md 4.1、experience-design.md 5.3。
// 応答はすべて試験が手で返す（遅らせる）。名前の頭の【Pending】は、実装がないと落ちる試験。【回帰】は、実装の前から通る試験（#1409 で決めた扱いを変えないことの確かめ）。
// 決めていないこと：打ち直した後に届いた前の条件の結果を、一覧に出すか・その1件を選ばれた形にするか。どちらでも通るように、フォーカスと Enter と開いた患者だけを照らす。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { SearchScreen } from './SearchScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female'; tel: string }

const today = '2026-12-18'
const now = '2026-12-18T01:42:00Z' // 日本時間 10:42
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const department = { id: 'dep-1', code: '01', name: '内科' }

// 太郎と太朗は、同じ読み・同じ性別（取り違えやすい組）
const taro: Person = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', tel: '0300000001' }
const taro2: Person = { patientId: 'p-2', patientNumber: '5679', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male', tel: '0300000002' }
const hanako: Person = { patientId: 'p-3', patientNumber: '3456', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female', tel: '0300000003' }
const jiro: Person = { patientId: 'p-4', patientNumber: '7890', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1966-06-06', age: 60, sex: 'male', tel: '0300000004' }
const people = [taro, taro2, hanako, jiro]
const no7 = (p: Person) => p.patientNumber.padStart(7, '0')
const identity = ({ tel: _tel, ...p }: Person): Json => ({ ...p, hasSameKana: p.nameKana === taro.nameKana, hasActiveIdentityLink: false })
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

// ───────────────────────── 偽のサーバー ─────────────────────────

/** 送られた条件（本文）に、本当に合う患者。応答を遅らせても、答えは頼んだときの条件のもの。 */
const matching = (q: Json): Person[] => {
  const bare = (s: string) => s.replace(/\s/g, '')
  return people.filter(
    (p) =>
      (q.patientNumber === undefined || p.patientNumber === String(q.patientNumber).replace(/^0+/, '')) &&
      (q.nameKanaPrefix === undefined || bare(p.nameKana).startsWith(bare(String(q.nameKanaPrefix)))) &&
      (q.birthDate === undefined || p.birthDate === q.birthDate) &&
      (q.phone === undefined || p.tel === q.phone),
  )
}

/** 応答を待っている検索。answer で応答を返す（既定は、その条件に合う患者）。 */
type Pending = { readonly query: Json; readonly answer: (r?: Response) => Promise<void> }
type Server = {
  readonly searches: Pending[]
  /** 一覧（レセコンの受付・予約）の応答を待たせる。null なら、すぐ返す。 */
  hold: Promise<void> | null
  readonly calls: string[]
}

const times = ['10:40', '10:55', '11:30', '14:00']
const receiptRow = (p: Person, i: number): Json => ({
  externalVisitRef: `r-${i}`, externalPatientNumber: `RS${p.patientNumber}`, serviceDate: today, receiptDepartmentCode: '01', receiptPhysicianCode: 'D0001', visitTime: times[i],
  receiptIdentity: { nameKana: p.nameKana, birthDate: p.birthDate }, receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' }, receiptPhysician: { code: 'D0001', ...doctor },
  zeroPatient: identity(p), zeroEncounters: [], identityMatch: 'match', linkedEncounterId: null, linkedToOtherPatient: false,
})
const appointmentRow = (p: Person, i: number): Json => ({
  appointmentId: `a-${i}`, ...identity(p), serviceDate: today, startTime: times[i], durationMinutes: 15, department, attendingPhysician: doctor, kind: 'consultation', status: 'booked', overdue: false,
  encounterId: null, cancelReasonKind: null, hasMemo: false, lastSequence: 1, encounterMismatch: false, mismatchEncounterId: null,
})

function serve(): Server {
  const server: Server = { searches: [], hold: null, calls: [] }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      server.calls.push(url)
      if (url === '/api/patients/search') {
        const query = JSON.parse(String(init?.body)) as Json
        return new Promise<Response>((resolve) => {
          server.searches.push({
            query,
            answer: async (r) => {
              await act(async () => resolve(r ?? json({ results: matching(query).map(identity), truncated: false })))
              await settle()
            },
          })
        })
      }
      const date = new URLSearchParams(url.split('?')[1] ?? '').get('date') ?? today
      if (url.startsWith('/api/billing/receipt-visits?')) {
        await server.hold
        return json({ date, items: people.map(receiptRow) })
      }
      if (/^\/api\/appointments(\?|$)/.test(url)) {
        await server.hold
        return json({ serverToday: today, serverNow: now, date, overdueCount: 0, mismatchCount: 0, items: people.map(appointmentRow) })
      }
      if (/\/(correction-reviews|attention)\/count$/.test(url)) return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
      if (url === '/api/reception/options') return json({ departments: [department], physicians: [doctor] })
      const m = /^\/api\/patients\/(p-\d)(\/appointments|\/encounters\/today)?(\?|$)/.exec(url)
      const p = people.find((x) => x.patientId === m?.[1])
      if (m === null || p === undefined) return new Response('', { status: 404 })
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
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'appointment.manage', 'appointment.manage.view', 'billing.operate', 'billing.operate.view'],
  idleTimeoutSeconds: 600,
} as unknown as Session

beforeEach(() => {
  // 時計だけを止める（「今日」を決めるため）。待ち合わせの時計は本物のまま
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
const personOf = (el: Element | null) => people.find((p) => (el?.closest('tr')?.getAttribute('aria-label') ?? '').includes(p.patientNumber)) ?? null
const rows = () => within(main()).queryAllByRole('row').filter((r) => personOf(r) !== null)
/** フォーカスのある行の患者（行の上になければ null）。 */
const focused = () => personOf(document.activeElement)
/** 開いている患者（帯2）。開いていなければ null。 */
const opened = () => people.find((p) => (screen.queryByRole('region', { name: '開いている患者' })?.textContent ?? '').includes(no7(p))) ?? null
/** 開く要求の出た患者。 */
const patientReads = (server: Server) => [...new Set(server.calls.map((u) => /^\/api\/patients\/(p-\d)(\/|\?|$)/.exec(u)?.[1]).filter((id) => id !== undefined))]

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

const fieldNames = { number: '患者ID', kana: 'カナ（先頭から）', birth: '生年月日', phone: '電話番号' } as const
type FieldKey = keyof typeof fieldNames
const field = (key: FieldKey) => within(main()).getByLabelText<HTMLInputElement>(fieldNames[key])
/** 欄へ移って打つ。 */
function type(key: FieldKey, value: string): void {
  act(() => field(key).focus())
  fireEvent.change(field(key), { target: { value } })
}
const searchButton = () => within(main()).getByRole<HTMLButtonElement>('button', { name: '探す' })

async function openSearch(): Promise<Server> {
  const server = serve()
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onForbidden={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await goSearch()
  return server
}
async function goSearch(): Promise<void> {
  const button = within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /^患者を探す/ })
  act(() => button.focus())
  fireEvent.click(button)
  await waitFor(() => expect(field('number')).toBeTruthy())
  await settle()
}

/** 1件の結果の行へ進み、Enter でその患者だけが開く（#1409 で決めた扱い）。 */
async function expectProceedsTo(server: Server, p: Person, where: string): Promise<void> {
  expect(rows().map(personOf), where).toEqual([p])
  expect(focused()?.name, `${where}：1件の結果の行へフォーカスが移っていない`).toBe(p.name)
  expect(patientReads(server), `${where}：自動で開いた`).toEqual([])
  await enter()
  await waitFor(() => expect(opened()?.name, where).toBe(p.name))
  expect(patientReads(server), where).toEqual([p.patientId])
}

// ───────────────────────── 受入条件1：打ち直した後に、前の条件の結果が届く ─────────────────────────

describe('#1476 受入条件1・HZ-015・HZ-001：患者を探すで、応答を待つ間に打ち直した', () => {
  // 1つ目の条件には、必ず1人（before）だけが合う。after は、打ち直した条件に合う1人（いなければ null）
  const cases: [string, FieldKey, string, Person, string, Person | null][] = [
    ['患者IDを別の番号に', 'number', '1234', taro, '5679', taro2],
    ['患者IDの続きを打って、誰にも合わない番号に','number', '1234', taro, '12345', null],
    ['カナを', 'kana', 'カクウ　ハ', hanako, 'カクウ　ジ', jiro],
    ['生年月日を', 'birth', '1980/01/01', taro, '1975/05/05', taro2],
    ['電話番号を', 'phone', '0300000001', taro, '0300000002', taro2],
  ]
  it.each(cases)('【Pending】%s打ち直した後に、前の条件の1件が届いた：フォーカスは打っている欄のまま。Enter は打ち直した条件で探し、前の条件の患者は開かない', async (_, key, first, before, second, after) => {
    const server = await openSearch()
    type(key, first)
    await enter()
    expect(server.searches).toHaveLength(1)
    type(key, second)
    expect(matching(server.searches[0]!.query), '場面の作り違い：前の条件が1件でない').toEqual([before])
    await server.searches[0]!.answer()
    expect(focused()?.name ?? null, '前の条件の行へフォーカスが移った').toBeNull()
    expect(document.activeElement, '打っている欄からフォーカスを奪った').toBe(field(key))
    expect(field(key).value, '打ち直した内容が消えた').toBe(second)

    await enter(3) // 応答を待つ間も、続けて押す
    expect(patientReads(server), 'Enter を続けただけで患者を開いた').toEqual([])
    expect(opened()).toBeNull()
    expect(server.searches.length, '打ち直した条件で探していない').toBeGreaterThan(1)
    const again = server.searches.at(-1)!
    expect(matching(again.query), '打ち直した条件で探していない').toEqual(after === null ? [] : [after])

    // 打ち直した条件の結果へは、今までどおり進める
    await again.answer()
    if (after !== null) await expectProceedsTo(server, after, '打ち直した条件の結果')
    else {
      await enter(3)
      expect(patientReads(server)).toEqual([])
      expect(opened()).toBeNull()
    }
  })

  it('【Pending】欄を空にした後に、前の条件の1件が届いた：行へフォーカスが移らず、Enter を続けても患者が開かない', async () => {
    const server = await openSearch()
    type('number', '1234')
    await enter()
    type('number', '')
    await server.searches[0]!.answer()
    expect(document.activeElement).toBe(field('number'))
    await enter(3)
    expect(patientReads(server)).toEqual([])
    expect(opened()).toBeNull()
  })

  // フォーカスが探したときの所（または body）に戻っていても、欄の内容が違えば移さない
  it.each<[string, () => HTMLElement, () => void]>([
    ['別の欄に条件を足して、探したときの欄へ戻った', () => field('number'), () => {
      type('birth', '1975/05/05')
      act(() => field('number').focus())
    }],
    ['［探す］で探し、欄を打ち直して、［探す］へ戻った', searchButton, () => {
      type('number', '5679')
      act(() => searchButton().focus())
    }],
  ])('【Pending】%s後に、前の条件の1件が届いた：フォーカスはその所のまま。Enter は今の欄の条件で探し、前の条件の患者は開かない', async (_, at, retype) => {
    const server = await openSearch()
    type('number', '1234')
    act(() => at().focus())
    await enter()
    expect(server.searches).toHaveLength(1)
    retype()
    await server.searches[0]!.answer()
    expect(focused()?.name ?? null, '前の条件の行へフォーカスが移った').toBeNull()
    expect(document.activeElement).toBe(at())
    await enter(3)
    expect(server.searches.length).toBeGreaterThan(1)
    expect(matching(server.searches.at(-1)!.query).map((p) => p.name), '今の欄の条件で探していない').not.toContain(taro.name)
    expect(patientReads(server)).toEqual([])
    expect(opened()).toBeNull()
  })

  it('【Pending】打ち直した後に何もない所を押して、フォーカスが body にあるとき、前の条件の1件が届いた：その行へフォーカスが移らず、Enter を続けても患者が開かない', async () => {
    const server = await openSearch()
    type('number', '1234')
    await enter()
    type('number', '5679')
    act(() => field('number').blur())
    expect(document.activeElement).toBe(document.body)
    await server.searches[0]!.answer()
    expect(focused()?.name ?? null, '前の条件の行へフォーカスが移った').toBeNull()
    await enter(3)
    expect(patientReads(server)).toEqual([])
    expect(opened()).toBeNull()
  })

  it('【Pending】打ち直した後に、前の条件の4件が届いた：一覧の区画へも移らず、続きを打てる。Enter は打ち直した条件で探す', async () => {
    const server = await openSearch()
    type('kana', 'カクウ')
    await enter()
    type('kana', 'カクウ　ハ')
    expect(matching(server.searches[0]!.query)).toHaveLength(4)
    await server.searches[0]!.answer()
    expect(document.activeElement, '打っている欄からフォーカスを奪った').toBe(field('kana'))
    await enter()
    await server.searches.at(-1)!.answer()
    await expectProceedsTo(server, hanako, '打ち直した条件の結果')
  })
})

// ───────────────────────── 受入条件2：打ち直していないとき ─────────────────────────

describe('#1476 受入条件2・#1409：患者を探すで打ち直していなければ、遅れて届いた1件の結果へ進める', () => {
  it.each<[string, FieldKey, string, Person]>([
    ['患者ID', 'number', '1234', taro],
    ['患者ID（全角の数字）', 'number', '１２３４', taro],
    ['患者ID（先頭に 0）', 'number', '0001234', taro],
    ['カナ', 'kana', 'カクウ　ハ', hanako],
    ['カナ（ひらがな。探すときに画面がカタカナへ直すのは、打ち直しに数えない）', 'kana', 'かくう　は', hanako],
    ['生年月日（区切りなし）', 'birth', '19800101', taro],
    ['電話番号', 'phone', '0300000001', taro],
  ])('【回帰】%s：その行へフォーカスが移り、次の Enter でその患者だけが開く', async (_, key, value, p) => {
    const server = await openSearch()
    type(key, value)
    await enter()
    await server.searches[0]!.answer()
    await expectProceedsTo(server, p, '打ち直していない')
  })

  it('【回帰】ひらがなで打って［探す］を押した（欄を離れたときにも画面がカタカナへ直す）：1件の行へ進める', async () => {
    const server = await openSearch()
    type('kana', 'かくう　は')
    act(() => searchButton().focus())
    await enter()
    await server.searches[0]!.answer()
    await expectProceedsTo(server, hanako, '［探す］')
  })

  it('【回帰】打ち直してから、応答の前に元の条件へ戻した：欄の内容が応答の条件と同じなので、1件の行へ進める', async () => {
    const server = await openSearch()
    type('number', '1234')
    await enter()
    type('number', '12345')
    type('number', '1234')
    await server.searches[0]!.answer()
    await expectProceedsTo(server, taro, '元に戻した')
  })

  it('【回帰】2件以上なら、一覧の区画へ移る（行の上でも body でもない。Enter では何も開かない）', async () => {
    const server = await openSearch()
    type('kana', 'カクウ　タロウ')
    await enter()
    await server.searches[0]!.answer()
    expect(rows().map(personOf)).toEqual([taro, taro2])
    expect(focused()).toBeNull()
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement!.contains(rows()[0]!), '一覧の区画にない').toBe(true)
    await enter(3)
    expect(patientReads(server)).toEqual([])
  })

  it('【回帰】ほかの画面から患者IDを渡されて開いたとき（継続管理の［本体で患者を開く］）：打たなければ1件の行へ進み、Enter でその患者だけを開く', async () => {
    const server = serve()
    const onOpen = vi.fn()
    render(<main><SearchScreen onOpen={onOpen} focusKey={0} notice={null} initialPatientNumber="0001234" /></main>)
    await waitFor(() => expect(server.searches).toHaveLength(1))
    await server.searches[0]!.answer()
    expect(focused()?.name).toBe(taro.name)
    expect(onOpen).not.toHaveBeenCalled()
    await enter()
    expect(onOpen.mock.calls.map(([row]) => (row as Person).patientId)).toEqual([taro.patientId])
  })

  it('【Pending】ほかの画面から患者IDを渡されて開いたときも、応答の前に打ち直したら、渡された患者の行へ移らず、Enter を続けても開かない', async () => {
    const server = serve()
    const onOpen = vi.fn()
    render(<main><SearchScreen onOpen={onOpen} focusKey={0} notice={null} initialPatientNumber="0001234" /></main>)
    await waitFor(() => expect(server.searches).toHaveLength(1))
    type('number', '5679')
    await server.searches[0]!.answer()
    expect(document.activeElement).toBe(field('number'))
    await enter(3)
    expect(onOpen).not.toHaveBeenCalled()
  })
})

// ───────────────────────── 受入条件3：同じ形の、日付の欄 ─────────────────────────
// 調べた範囲と結果は PR の本文に書いた。遅れて届いた結果へフォーカスを移す欄は、患者を探すのほかに、レセコンの受付と予約一覧の日付の欄（移す先は、行でなく一覧の区画）

describe.each([
  { list: 'レセコンの受付', label: '日付', path: '/api/billing/receipt-visits?' },
  { list: '予約一覧', label: '予約の日', path: '/api/appointments?' },
])('#1476 受入条件3・HZ-015：$list の日付の欄で Enter を押し、一覧を待つ', ({ list, label, path }) => {
  const dateField = () => within(main()).getByLabelText<HTMLInputElement>(label)
  const dateRead = (server: Server, date: string) => server.calls.some((u) => u.startsWith(path) && u.includes(date))
  /** 前の日の一覧を頼み、応答を待たせる。返すのは、応答を返す関数。 */
  async function ask(): Promise<{ server: Server; answer: () => Promise<void> }> {
    const server = serve()
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onForbidden={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    const go = await within(screen.getByRole('navigation', { name: '業務の行き先' })).findByRole('button', { name: list })
    act(() => go.focus())
    fireEvent.click(go)
    await waitFor(() => expect(rows()).toHaveLength(4))
    await settle()
    act(() => dateField().focus())
    fireEvent.change(dateField(), { target: { value: '2026/12/17' } })
    let release: () => void = () => undefined
    server.hold = new Promise((r) => (release = r))
    await enter()
    expect(dateRead(server, '2026-12-17'), '前の日の一覧を頼んでいない（場面の作り違い）').toBe(true)
    return {
      server,
      answer: async () => {
        server.hold = null
        await act(async () => release())
        await waitFor(() => expect(rows()).toHaveLength(4))
        await settle()
      },
    }
  }

  it.each(['2026/12/1', '2026/12/16'])('【Pending】待つ間に %s へ打ち直した：届いてもフォーカスは欄のまま。どの行も選ばれず、Enter を続けても患者が開かない', async (retyped) => {
    const { server, answer } = await ask()
    fireEvent.change(dateField(), { target: { value: retyped } })
    await answer()
    expect(document.activeElement, '打っている欄からフォーカスを奪った').toBe(dateField())
    expect(rows().filter((r) => r.getAttribute('aria-selected') === 'true')).toEqual([])
    await enter(3)
    expect(patientReads(server)).toEqual([])
    expect(opened()).toBeNull()
  })

  it('【回帰】打ち直していなければ、今までどおり一覧の区画へ移る。どの行も選ばれず、Enter を続けても患者が開かない', async () => {
    const { server, answer } = await ask()
    await answer()
    expect(focused()).toBeNull()
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement!.contains(rows()[0]!), '一覧の区画にない').toBe(true)
    await enter(3)
    expect(patientReads(server)).toEqual([])
    expect(opened()).toBeNull()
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

describe('#1476・HZ-015・HZ-001：どの順番で打つ・探す・応答が届くをしても、フォーカスが移る行と Enter で開く患者は、今の欄の条件に合うただ1人だけ（乱数の種を固定）', () => {
  it.each([1476, 1409, 20261230])('【Pending】種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)]!
    const server = await openSearch()
    const log: string[] = []
    const where = () => `種 ${seed}：${log.join(' → ')}`
    const reached = new Map<string, number>()
    const count = (name: string) => reached.set(name, (reached.get(name) ?? 0) + 1)
    /** 今の欄の内容（この試験は、正しい形の患者IDとカナだけを打つ）。 */
    const typed = () => JSON.stringify([field('number').value, field('kana').value])
    /** 頼んだ検索と、そのときの欄の内容。応答を返したものは外す。 */
    let waiting: { search: Pending; typed: string }[] = []

    const steps: Record<string, () => Promise<void>> = {
      患者IDを打つ: async () => type('number', pick(['', ...people.map((p) => p.patientNumber)])),
      カナを打つ: async () => type('kana', pick(['', 'カクウ', 'カクウ ハ', 'カクウ タ'])),
      // 前の条件の応答を待つ間に打ち直す場面を、必ず作る
      '探して、すぐ打ち直す': async () => {
        const [first, second] = [...people].sort(() => random() - 0.5)
        type('kana', '')
        type('number', first!.patientNumber)
        await steps['欄で Enter']!()
        type('number', second!.patientNumber)
      },
      '欄で Enter': async () => {
        if (!(document.activeElement instanceof HTMLInputElement)) act(() => field('number').focus())
        const asked = server.searches.length
        await enter()
        if (server.searches.length > asked) waiting.push({ search: server.searches.at(-1)!, typed: typed() })
      },
      最後に頼んだ応答が届く: async () => {
        const last = waiting.pop()
        if (last === undefined) return
        // 後から頼み直していない（入力の誤りで止まった Enter も含まない）ときだけ、進めることまで照らす
        const newest = last.search === server.searches.at(-1)
        const inField = document.activeElement instanceof HTMLInputElement
        const at = document.activeElement
        const same = last.typed === typed()
        const found = matching(last.search.query)
        await last.search.answer()
        if (!same) {
          count('打ち直した後に届いた')
          expect(document.activeElement, `${where()}：打ち直したのに、フォーカスが移った`).toBe(at)
        } else if (newest && inField && found.length === 1 && !blocked) {
          count('打ち直さずに1件が届いた')
          expect(focused()?.name, `${where()}：1件の結果へ進めない`).toBe(found[0]!.name)
        }
      },
      古い応答が届く: async () => {
        if (waiting.length < 2) return
        const [old] = waiting.splice(0, 1)
        const at = document.activeElement
        await old!.search.answer()
        count('古い応答が届いた')
        expect(document.activeElement, `${where()}：追い越された応答で、フォーカスが移った`).toBe(at)
      },
      '今の所で Enter を続ける': async () => {
        const target = focused()
        if (target === null) {
          await steps['欄で Enter']!()
          return
        }
        const reads = server.calls.length
        await enter()
        count('行の Enter で開いた')
        await waitFor(() => expect(opened()?.name, where()).toBe(target.name))
        const read = server.calls.slice(reads).map((u) => /^\/api\/patients\/(p-\d)/.exec(u)?.[1]).filter((id) => id !== undefined)
        expect([...new Set(read)], where()).toEqual([target.patientId])
        waiting = [] // 画面を離れたので、待っていた応答は使われない
        await goSearch()
      },
    }
    /** 条件が空のままの Enter（送らずに断られる）の後は、前に頼んだ応答は使われない。 */
    let blocked = false
    const names = Object.keys(steps)
    // 必ず通す順番（打ち直した後に届く・打ち直さずに届いて開く）の前後に、選んだものを並べる
    const some = (n: number) => Array.from({ length: n }, () => pick(names))
    const order = [...some(12), '探して、すぐ打ち直す', '最後に頼んだ応答が届く', '欄で Enter', '最後に頼んだ応答が届く', '今の所で Enter を続ける', ...some(12), '探して、すぐ打ち直す', '欄で Enter', '古い応答が届く', ...some(6)]
    for (const name of order) {
      log.push(name)
      const asked = server.searches.length
      const before = opened()
      await steps[name]!()
      await settle()
      if (name === '欄で Enter' || name === '今の所で Enter を続ける') blocked = server.searches.length === asked
      const on = focused()
      if (on !== null) {
        // フォーカスが行の上にあるなら、今の欄の内容で探して見つかる、ただ1人
        const [number, kana] = [field('number').value, field('kana').value]
        const fits = matching({ ...(number === '' ? {} : { patientNumber: number }), ...(kana === '' ? {} : { nameKanaPrefix: kana }) })
        expect(fits.map((p) => p.name), `${where()}：フォーカスのある行（${on.patientId}）が、今の欄の条件に合うただ1人でない`).toEqual([on.name])
      }
      if (name !== '今の所で Enter を続ける') expect(opened()?.name, `${where()}：行の Enter のほかで患者が開いた`).toBe(before?.name)
    }
    for (const must of ['打ち直した後に届いた', '打ち直さずに1件が届いた', '古い応答が届いた', '行の Enter で開いた']) expect(reached.get(must) ?? 0, `一度も通っていない：${must}（${where()}）`).toBeGreaterThan(0)
  })
})
