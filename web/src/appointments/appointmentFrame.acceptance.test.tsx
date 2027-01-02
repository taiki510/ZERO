// #823（段2-5 予約を器に載せ替える。#659 の段2。リスクA：患者を見分ける表示＝選んだ行の帯の中身と置き方、予約の状態の見せ方）の実装前の受入テスト。
// テスト担当が実装より先に、実装者とは独立に書いた。
// 照らしたもの：#823 の受入条件と【画面の設計】のコメント、docs/specs/experience-design.md（5.3・7節・9.2）、docs/specs/appointments.md 13節、
// docs/specs/ui-guidelines.md（UI-3-10・4-3・5-1・5-3・5-6・6-4・6-10・7-6）、同じ一覧の型の #819 の受入テスト（reception.issue819.test.tsx）。
// 試験の名前の頭の【回帰】は、載せ替えの前から通る試験（振る舞いを変えない約束の確かめ）。頭に付いていないものは、実装がないと落ちる。
// 見た目（px・重なり・隠れ・本物のフォーカスの落ち方・同じ座標の2度押し）は jsdom では測れないので、web/e2e/appointment-frame.e2e.ts に置いた。
// API の形は変えないチケットなので、今の appointments.md 7.1節の形（web/src/appointments/api.ts の型）のまま返す。架空の患者だけを使う。
// 「画面の側から行を選ばない」（#1409）に合わせ、行が選ばれている前提の試験には職員が行を選ぶ操作を足した。【回帰】の印は書いた時点（載せ替えの前）を基準にしたもの。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { Button } from '../ui'

const staff = { staffId: 's-1', displayName: '試験 事務' }
const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const doctor2 = { staffId: 'd-2', displayName: '試験 二郎' }
const options = { departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [doctor, doctor2] }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

// 取り違えやすい組：同じ読みで生年月日だけが違う2人（太郎・太朗）と、同じ読みの2人（花子・華子）。
const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' }
const hanako: Patient = { patientId: 'p-3', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const hanako2: Patient = { patientId: 'p-4', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-03', age: 36, sex: 'female' }
const jiro: Patient = { patientId: 'p-5', patientNumber: '12381', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1960-07-07', age: 66, sex: 'male' }
const all = [taro, taro2, hanako, hanako2, jiro]

/** 患者IDの7桁の表示。 */
const num7 = (p: Patient) => p.patientNumber.padStart(7, '0')
/** 生年月日（年齢）の表示。 */
const birth = (p: Patient) => `${p.birthDate.replaceAll('-', '/')}（満${p.age}歳）`

type Appt = Record<string, unknown>

/** 予約の行（appointments.md 7.1節の形）。サーバーの今日は 2026-12-06（日）、今は 10:42。 */
function appt(p: Patient, over: Appt = {}): Appt {
  return {
    appointmentId: `a-${p.patientId}`,
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: p.age,
    sex: p.sex,
    hasSameKana: all.some((o) => o !== p && o.nameKana === p.nameKana),
    hasActiveIdentityLink: false,
    serviceDate: '2026-12-06',
    startTime: '10:00',
    durationMinutes: 15,
    department: options.departments[0],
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
  }
}

const past = { serviceDate: '2026-12-01', overdue: true }
const day = (items: Appt[], extra: Record<string, unknown> = {}) => ({ serverToday: '2026-12-06', serverNow: '2026-12-06T01:42:00Z', date: '2026-12-06', overdueCount: 0, mismatchCount: 0, items, ...extra })

type Call = { method: string; url: string; body: Record<string, unknown> | null }
type Reply = Response | Promise<Response>
type Server = {
  /** 予約一覧の GET（日ごと・overdue）。url で分ける。 */
  list: (url: string, n: number) => Reply
  post?: (url: string, body: Record<string, unknown> | null) => Reply | undefined
  patientAppointments?: () => Reply
}

function fakeServer(server: Server) {
  const calls: Call[] = []
  let lists = 0
  const detail = (p: Patient) => ({
    ...appt(p),
    demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
    postalCode: null,
    address: null,
    phone: null,
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: staff,
    identityLinks: [],
    pendingCorrectionReview: false,
    versions: [],
    identityLinkHistory: [],
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ method, url, body })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/reception/options') return json(options)
      if (method === 'POST') {
        const reply = server.post?.(url, body)
        if (reply !== undefined) return reply
        const w = /^\/api\/appointments\/([^/]+)\/(no-show|cancel|revert-no-show)$/.exec(url)
        if (w) return json({ appointmentId: w[1], status: w[2] === 'no-show' ? 'noshow' : w[2] === 'cancel' ? 'cancelled' : 'booked', lastSequence: 2 })
        return new Response('', { status: 404 })
      }
      if (url.startsWith('/api/appointments')) return server.list(url, lists++)
      if (/^\/api\/patients\/[^/?]+\/appointments/.test(url)) return server.patientAppointments?.() ?? json({ serverToday: '2026-12-06', items: [] })
      // 患者の本日の受付（#1302）。0件
      const today = /^\/api\/patients\/([^/?]+)\/encounters\/today/.exec(url)
      if (today !== null) return json({ patientId: today[1], serviceDate: '2026-12-06', items: [] })
      if (url.startsWith('/api/encounters')) return json({ serviceDate: '2026-12-06', serverNow: '2026-12-06T01:42:00Z', items: [] })
      const m = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
      const p = all.find((x) => x.patientId === m?.[1])
      return p === undefined ? new Response('', { status: 404 }) : json(detail(p))
    }),
  )
  return calls
}

const clerkPermissions = ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view']
const clerk: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions: clerkPermissions, idleTimeoutSeconds: 600, environment: null }

function renderWorkspace(permissions: readonly string[] = clerkPermissions) {
  render(<Workspace session={{ ...clerk, permissions: [...permissions] }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const main = () => screen.getByRole('main')
const queryBand = () => screen.queryByRole('region', { name: '選んだ行の操作' })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const bandButton = (name: string) => within(band()).getByRole('button', { name })
const table = () => screen.getByRole('table', { name: /予約/ })
const bodyRows = () => within(table()).getAllByRole('row').slice(1)
const selectedRows = () => bodyRows().filter((r) => r.getAttribute('aria-selected') === 'true')
const listCalls = (calls: readonly Call[]) => calls.filter((c) => c.method === 'GET' && c.url.startsWith('/api/appointments'))
const posts = (calls: readonly Call[]) => calls.filter((c) => c.method === 'POST')
const title = () => within(main()).getByRole('heading', { level: 1 })

/** 列の見出しの名前から、行のますを引く。 */
function cell(r: HTMLElement, header: string): HTMLElement {
  const index = within(table()).getAllByRole('columnheader').findIndex((h) => h.textContent === header)
  expect(index, `列「${header}」がない`).toBeGreaterThanOrEqual(0)
  return within(r).getAllByRole('cell')[index] as HTMLElement
}

async function openList() {
  fireEvent.click(within(navigation()).getByRole('button', { name: '予約一覧' }))
  await screen.findByText(/^\d\d:\d\d 時点の内容$/)
  await act(async () => {})
}

/** 職員が行を選ぶ。開いた直後と、日付・担当医・表示を変えた後は、画面の側ではどの行も選ばれていない（#1409）。 */
const choose = (index = 0) => fireEvent.click(bodyRows()[index] as HTMLElement)

/** どの行も選ばれておらず、帯にはどの患者も操作も出ていない。 */
function expectNothingChosen(where = '') {
  expect(selectedRows(), where).toHaveLength(0)
  expect(band().textContent, where).toContain('予約を選んでいません。一覧の行を選んでください。')
  for (const p of all) expect(band().textContent, where).not.toContain(num7(p))
  expect(within(band()).queryAllByRole('button'), where).toHaveLength(0)
}

/** 押す（本物のブラウザと同じく、押したボタンにフォーカスを置いてから）。 */
function press(b: HTMLElement) {
  b.focus()
  fireEvent.click(b)
}

/** 共通部品のボタンの種類ごとのクラス（CSS Modules の名前を固定で書かず、部品から取る）。 */
function buttonClass(variant: 'primary' | 'normal' | 'heavy' | 'quiet'): string {
  const { container, unmount } = render(<Button variant={variant}>見本</Button>)
  const c = (container.querySelector('button') as HTMLButtonElement).className
  unmount()
  return c
}

/** a が b より前（文書の順）にあるか。 */
const isBefore = (a: Node, b: Node) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0

/** 患者の基本情報を読んだ（患者を開いた）要求の患者ID（読んだ順。重ねて読んだものは1つにまとめる）。 */
function openedPatients(calls: readonly Call[]): string[] {
  const ids = calls.filter((c) => c.method === 'GET').flatMap((c) => /^\/api\/patients\/(p-\d+)(\?|$)/.exec(c.url)?.slice(1, 2) ?? [])
  return ids.filter((id, i) => ids.indexOf(id) === i)
}

/** 種を固定した乱数（mulberry32）。同じ種で同じ列を作る。 */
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

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ───────────────────────── 予約の状態の見せ方（画面の設計④。HZ-201・HZ-206、UI-4-3） ─────────────────────────

describe('#823 予約の状態の見せ方（画面の設計④の表。HZ-201・HZ-206）', () => {
  it('HZ-201：予約済み・来院・受診済み・来院せずは同じ形のラベル（plain）、取り消しだけが灰系（voided。ラベルと行の両方）。来院せずは灰にしない。文字は今のまま', async () => {
    fakeServer({
      list: () =>
        json(
          day([
            appt(taro, { appointmentId: 'a-1', status: 'booked' }),
            appt(taro2, { appointmentId: 'a-2', status: 'arrived', encounterId: 'e-2' }),
            appt(hanako, { appointmentId: 'a-3', status: 'fulfilled', encounterId: 'e-3' }),
            appt(hanako2, { appointmentId: 'a-4', status: 'noshow' }),
            appt(jiro, { appointmentId: 'a-5', status: 'cancelled', cancelReasonKind: 'patient_request' }),
            appt(jiro, { appointmentId: 'a-6', status: 'cancelled', cancelReasonKind: null }),
          ]),
        ),
    })
    renderWorkspace()
    await openList()
    const shown = bodyRows().map((r) => {
      const c = cell(r, '状態')
      const label = c.querySelector('[data-state]')
      return { text: c.textContent, label: label?.textContent, kind: label?.getAttribute('data-state'), voidedRow: r.getAttribute('data-voided') === 'true', marks: c.querySelectorAll('[data-mark]').length }
    })
    const state = (text: string, kind: string, voidedRow: boolean) => ({ text, label: text, kind, voidedRow, marks: 0 })
    expect(shown).toEqual([
      state('予約済み', 'plain', false),
      state('来院', 'plain', false),
      state('受診済み', 'plain', false),
      state('来院せず', 'plain', false),
      state('取り消し（患者の都合）', 'voided', true),
      state('取り消し', 'voided', true),
    ])
  })

  it('REQ-101-7・HZ-206：「要対応：予約日を過ぎて未処理」と「要確認：受付と食い違い」は注意の印（caution）1つだけで、文は縮めない。取り消しの予約でも、食い違いの行は灰にしない', async () => {
    fakeServer({
      list: () =>
        json(
          day([
            appt(taro, { appointmentId: 'a-1', ...past }),
            appt(taro2, { appointmentId: 'a-2', status: 'arrived', encounterId: 'e-2', encounterMismatch: true }),
            appt(jiro, { appointmentId: 'a-3', status: 'cancelled', cancelReasonKind: 'clinic', encounterMismatch: true, mismatchEncounterId: 'e-9' }),
          ]),
        ),
    })
    renderWorkspace()
    await openList()
    const texts = ['要対応：予約日を過ぎて未処理（予約済み）', '要確認：受付と食い違い（予約は来院）', '要確認：受付と食い違い（予約は取り消し）']
    bodyRows().forEach((r, i) => {
      const c = cell(r, '状態')
      expect(c.textContent).toBe(texts[i])
      expect(Array.from(c.querySelectorAll('[data-mark]')).map((m) => [m.textContent, m.getAttribute('data-mark')]), texts[i]).toEqual([[texts[i], 'caution']])
      expect(c.querySelector('[data-state]'), texts[i]).toBeNull()
      expect(r.getAttribute('data-voided'), texts[i]).toBeNull()
    })
  })

  it('#823 受入条件2：一覧の行に、画面ごとに作った古い形（注意の線・灰の行・枠の文字のクラス）を残さない', async () => {
    fakeServer({ list: () => json(day([appt(taro, past), appt(taro2, { status: 'arrived', encounterMismatch: true }), appt(jiro, { status: 'cancelled', cancelReasonKind: 'other' })])) })
    renderWorkspace()
    await openList()
    expect(main().querySelectorAll('.attention-row, .cancelled-row, .selected-row, .billing-attention, .selected-band, .appointment-attention, .reception-head, .date-input')).toHaveLength(0)
  })

  it('HZ-010・画面の設計④：横に送るとき、左に患者ID・氏名・カナ、右の端に状態の列を留める指定がある。状態の列は患者ID〜性別の列を覆わない指定（keepClear）がある', async () => {
    fakeServer({ list: (url) => json(url.includes('view=overdue') ? day([appt(taro, past)], { date: null, overdueCount: 1 }) : day([appt(taro)], { overdueCount: 1 })) })
    renderWorkspace()
    await openList()
    const headersWith = (attribute: string) => within(table()).getAllByRole('columnheader').filter((h) => h.hasAttribute(attribute)).map((h) => h.textContent)
    const check = () => {
      expect(headersWith('data-sticky')).toEqual(['患者ID', '氏名', 'カナ'])
      expect(headersWith('data-sticky-end')).toEqual(['状態'])
      expect(headersWith('data-keep-clear')).toEqual(['患者ID', '氏名', 'カナ', '生年月日（年齢）', '性別'])
    }
    check()
    fireEvent.click(screen.getByRole('button', { name: '表示する' }))
    await screen.findByRole('table', { name: /^予約日を過ぎて未処理の予約/ })
    check()
  })

  it('【回帰】HZ-205・UI-3-10：取り違えの印（同じ読みの患者あり・同一人物の疑い）は、その患者の行の氏名のますにだけ identity の形で出る', async () => {
    fakeServer({ list: () => json(day([appt(taro, { appointmentId: 'a-1', hasActiveIdentityLink: true }), appt(jiro, { appointmentId: 'a-2' }), appt(taro2, { appointmentId: 'a-3' })])) })
    renderWorkspace()
    await openList()
    const marks = (r: HTMLElement) => Array.from(r.querySelectorAll('[data-mark="identity"]')).map((m) => [m.textContent, cell(r, '氏名').contains(m)])
    expect(bodyRows().map(marks)).toEqual([[['同じ読みの患者あり', true], ['同一人物の疑い', true]], [], [['同じ読みの患者あり', true]]])
  })

  it('【回帰】一覧の列の順と表の名前・行の読み上げの名前は変えない。予約日を過ぎて未処理の一覧は「予約の日」を先頭に足した12列', async () => {
    fakeServer({ list: (url) => (url.includes('view=overdue') ? json(day([appt(taro, past)], { date: null, overdueCount: 1 })) : json(day([appt(taro)], { overdueCount: 1 }))) })
    renderWorkspace()
    await openList()
    const columns = ['時刻', '患者ID', '氏名', 'カナ', '生年月日（年齢）', '性別', '診療科', '担当医', '種類', '状態', 'メモ']
    const headers = () => within(table()).getAllByRole('columnheader').map((h) => h.textContent)
    expect(screen.getByRole('table', { name: '予約（開始時刻の順）。↑↓ で行を選び、Enter で既定の操作をします' })).toBeTruthy()
    expect(headers()).toEqual(columns)
    expect(bodyRows()[0]?.getAttribute('aria-label')).toBe(`10:00〜10:15  患者ID ${num7(taro)}  ${taro.name}（${taro.nameKana}）  診察  予約済み`)

    fireEvent.click(screen.getByRole('button', { name: '表示する' }))
    expect(await screen.findByRole('table', { name: '予約日を過ぎて未処理の予約（予約の日の古い順）。↑↓ で行を選び、Enter で既定の操作をします' })).toBeTruthy()
    expect(headers()).toEqual(['予約の日', ...columns])
    expect(bodyRows()[0]?.getAttribute('aria-label')).toBe(`2026/12/01（火） 10:00〜10:15  患者ID ${num7(taro)}  ${taro.name}（${taro.nameKana}）  診察  要対応：予約日を過ぎて未処理（予約済み）`)
  })
})

// ───────────────────────── 患者の識別：選んだ行の帯（画面の設計⑤。HZ-010・HZ-201・HZ-205、UI-3-10） ─────────────────────────

describe('#823 患者の識別：選んだ行の帯（画面の設計⑤。HZ-010・HZ-205・UI-3-10）', () => {
  it('UI-3-10：帯の1つの文に、選んだ行の患者ID・氏名（カナ）・生年月日（年齢）・性別・予約の日時・診療科・担当医・種類・状態を、値の間を空けて出す。同じ読みの2人・男女で行を移ると、前の行の患者の値が残らない', async () => {
    fakeServer({
      list: () =>
        json(
          day([
            appt(taro, { appointmentId: 'a-1', startTime: '10:30' }),
            appt(taro2, { appointmentId: 'a-2', startTime: '13:00', attendingPhysician: doctor2, kind: 'test_only' }),
            appt(hanako, { appointmentId: 'a-3', startTime: '15:00', status: 'noshow' }),
          ]),
        ),
    })
    renderWorkspace()
    await openList()
    const sentence = (p: Patient, sex: string, rest: string) => `選んだ行：患者ID ${num7(p)}　${p.name}（${p.nameKana}）　${birth(p)}　${sex}　${rest}`
    const expected = [
      sentence(taro, '男', '本日 10:30〜10:45　内科　担当 試験 一郎　診察　予約済み'),
      sentence(taro2, '男', '本日 13:00〜13:15　内科　担当 試験 二郎　検査のみ　予約済み'),
      sentence(hanako, '女', '本日 15:00〜15:15　内科　担当 試験 一郎　診察　来院せず'),
    ]
    const patients = [taro, taro2, hanako]
    expectNothingChosen('開いた直後')
    choose()
    for (const [i, p] of patients.entries()) {
      if (i > 0) fireEvent.keyDown(selectedRows()[0] as HTMLElement, { key: 'ArrowDown' })
      expect(band().textContent).toContain(expected[i])
      for (const other of patients.filter((o) => o !== p)) {
        expect(band().textContent).not.toContain(num7(other))
        expect(band().textContent).not.toContain(birth(other))
      }
    }
  })

  it('HZ-010・画面の設計⑤：読み直しで選んでいた予約が一覧からなくなったら、帯を残して「予約を選んでいません。一覧の行を選んでください。」と出し、どの患者も操作も出さず、別の行を自動で選ばない', async () => {
    const calls = fakeServer({ list: (_url, n) => json(day(n === 0 ? [appt(taro), appt(taro2), appt(jiro)] : [appt(jiro), appt(taro)])) })
    renderWorkspace()
    await openList()
    fireEvent.click(bodyRows()[1] as HTMLElement)
    expect(band().textContent).toContain(num7(taro2))
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(bodyRows()).toHaveLength(2))
    await act(async () => {})
    expect(selectedRows()).toHaveLength(0)
    expect(band().textContent).toContain('予約を選んでいません。一覧の行を選んでください。')
    for (const p of all) expect(band().textContent).not.toContain(num7(p))
    expect(within(band()).queryAllByRole('button')).toHaveLength(0)
    expect(openedPatients(calls)).toEqual([])
  })

  it('【回帰】画面の設計⑤・UI-6-10：予約が0件の日は「…の予約はありません。」を出し、帯を出さない', async () => {
    fakeServer({ list: () => json(day([])) })
    renderWorkspace()
    await openList()
    expect(screen.getByText('2026/12/06（日）の予約はありません。')).toBeTruthy()
    expect(queryBand()).toBeNull()
  })

  it('【回帰】HZ-010：読み直しで並びが変わっても、選んだ予約（予約ID）の患者が帯に残り、帯の［患者を開く］はその患者だけを開く', async () => {
    const calls = fakeServer({ list: (_url, n) => json(day(n === 0 ? [appt(taro), appt(taro2), appt(jiro)] : [appt(hanako), appt(jiro), appt(taro), appt(taro2)])) })
    renderWorkspace()
    await openList()
    fireEvent.click(bodyRows()[1] as HTMLElement)
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(bodyRows()).toHaveLength(4))
    await act(async () => {})
    expect(selectedRows().map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringContaining(num7(taro2))])
    expect(band().textContent).toContain(num7(taro2))
    expect(band().textContent).toContain(birth(taro2))
    fireEvent.click(bandButton('患者を開く'))
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${taro2.name}`) })
    expect(openedPatients(calls)).toEqual([taro2.patientId])
  })

  it('【回帰】HZ-010：ほかの行を選んでいるときにダブルクリックすると、選んでいた行ではなく、ダブルクリックした行の患者だけを開く', async () => {
    const calls = fakeServer({ list: () => json(day([appt(taro), appt(taro2), appt(hanako)])) })
    renderWorkspace()
    await openList()
    choose()
    expect(band().textContent).toContain(num7(taro))
    fireEvent.doubleClick(bodyRows()[2] as HTMLElement)
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${hanako.name}`) })
    expect(openedPatients(calls)).toEqual([hanako.patientId])
  })

  it('【回帰】HZ-010・UI-6-1：日付を続けて変え、先に頼んだ日の応答が後から届いても捨てる。一覧・日付・帯の患者は後に頼んだ日のまま', async () => {
    const slow = deferred<Response>()
    fakeServer({
      list: (url) => {
        if (url.includes('date=2026-12-07')) return slow.promise
        if (url.includes('date=2026-12-08')) return json(day([appt(hanako, { serviceDate: '2026-12-08' })], { date: '2026-12-08' }))
        return json(day([appt(taro)]))
      },
    })
    renderWorkspace()
    await openList()
    choose()
    expect(band().textContent).toContain(num7(taro))
    const date = screen.getByLabelText('予約の日') as HTMLInputElement
    for (const v of ['20261207', '20261208']) {
      fireEvent.change(date, { target: { value: v } })
      fireEvent.keyDown(date, { key: 'Enter' })
    }
    await waitFor(() => expect(bodyRows().map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringContaining(num7(hanako))]))
    // 前の日に選んでいた患者は帯に残らず、読んだ日の患者も画面の側からは選ばない（#1409）。職員が選んだ患者は、遅れて届いた応答で替わらない
    expectNothingChosen('後に頼んだ日を読んだ後')
    choose()
    expect(band().textContent).toContain(num7(hanako))
    await act(async () => {
      slow.resolve(json(day([appt(taro2, { serviceDate: '2026-12-07' })], { date: '2026-12-07' })))
    })
    await act(async () => {})
    expect((screen.getByLabelText('予約の日') as HTMLInputElement).value).toBe('2026/12/08')
    expect(bodyRows().map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringContaining(num7(hanako))])
    expect(band().textContent).toContain(num7(hanako))
    expect(band().textContent).not.toContain(num7(taro2))
  })

  // design-and-verification.md 3.5：患者の取り違えの防止を、操作の順番を乱数（種を固定）で入れ替えて確かめる。
  // どの順でも、選んでいる行・帯の患者・確かめの窓の患者が同じで、最後の Enter はその患者だけを開く。選んでいた予約が消えたら、どの患者の操作も出ない。
  for (const seed of [823, 9570, 1273]) {
    it(`【回帰】HZ-010・HZ-201・UI-3-10（順番を変えても成り立つ。種 ${seed}）：選んだ行・帯・確かめの窓・Enter で開く患者が、どの操作の順でも同じ`, async () => {
      const rand = mulberry32(seed)
      const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)] as T
      const base = [
        appt(taro, { status: 'booked', startTime: '10:40' }),
        appt(taro2, { status: 'noshow', startTime: '11:30' }),
        appt(hanako, { status: 'arrived', startTime: '13:00', encounterId: 'e-3' }),
        appt(hanako2, { status: 'booked', startTime: '14:00' }),
        appt(jiro, { status: 'cancelled', startTime: '15:00', cancelReasonKind: 'clinic' }),
      ]
      let current = base
      /** 並びを入れ替え、ときどき1件を落とす（別の端末で日を変えた形）。 */
      const shuffled = () => {
        const xs = [...base]
        for (let i = xs.length - 1; i > 0; i--) {
          const j = Math.floor(rand() * (i + 1))
          ;[xs[i], xs[j]] = [xs[j] as Appt, xs[i] as Appt]
        }
        return rand() < 0.35 ? xs.slice(1) : xs
      }
      const calls = fakeServer({ list: () => json(day(current)) })
      renderWorkspace()
      await openList()
      expectNothingChosen(`種 ${seed}、開いた直後`)

      const patientOf = (r: HTMLElement): Patient => {
        const label = r.getAttribute('aria-label') ?? ''
        const found = all.filter((p) => label.includes(num7(p)))
        expect(found, `行の読み上げの名前に患者IDが1人分だけある：${label}`).toHaveLength(1)
        return found[0] as Patient
      }
      const ops: string[] = []
      const done = { down: 0, up: 0, click: 0, reload: 0, dialog: 0, lost: 0 }
      let expected: Patient | null = null // 開いたときは、今の時刻（10:42）に近い予約も選ばれていない（#1409）
      const names = ['down', 'up', 'click', 'reload', 'dialog'] as const
      for (let step = 0; step < 40; step++) {
        const op = pick(names)
        const rows = bodyRows()
        const row = selectedRows()[0]
        if (op === 'down' || op === 'up') {
          if (row === undefined) continue
          fireEvent.keyDown(row, { key: op === 'down' ? 'ArrowDown' : 'ArrowUp' })
          expected = patientOf(rows[Math.max(0, Math.min(rows.length - 1, rows.indexOf(row) + (op === 'down' ? 1 : -1)))] as HTMLElement)
        } else if (op === 'click') {
          const target = pick(rows)
          fireEvent.click(target)
          expected = patientOf(target)
        } else if (op === 'reload') {
          current = shuffled()
          fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
          await screen.findByText(/^\d\d:\d\d 時点の内容$/)
          await act(async () => {})
          if (expected !== null && !current.some((a) => a.patientId === expected?.patientId)) {
            expected = null
            done.lost++
          }
        } else {
          const opener = queryBand() === null ? undefined : within(band()).queryAllByRole('button').find((b) => ['来院せずにする', '来院せずを戻す'].includes(b.textContent ?? ''))
          if (opener === undefined || expected === null) continue
          press(opener)
          const dialog = screen.getByRole('dialog')
          expect(dialog.textContent, `種 ${seed}、操作の列 ${[...ops, op].join(',')}`).toContain(num7(expected))
          expect(dialog.textContent).toContain(birth(expected))
          fireEvent.keyDown(dialog, { key: 'Escape' })
          await act(async () => {})
          expect(screen.queryByRole('dialog')).toBeNull()
        }
        ops.push(op)
        done[op]++
        const where = `種 ${seed}、操作の列 ${ops.join(',')}`
        if (expected === null) {
          expectNothingChosen(where)
          continue
        }
        const text = band().textContent ?? ''
        expect(selectedRows(), where).toHaveLength(1)
        expect(patientOf(selectedRows()[0] as HTMLElement), where).toBe(expected)
        expect(text, where).toContain(`患者ID ${num7(expected)}`)
        expect(text, where).toContain(`${expected.name}（${expected.nameKana}）`)
        expect(text, where).toContain(birth(expected))
        for (const other of all.filter((p) => p !== expected)) expect(text, where).not.toContain(num7(other))
      }
      // どの操作も1回以上は成り立っている（飛ばされたまま通っていない）
      for (const [name, n] of Object.entries(done)) expect(n, `種 ${seed}：操作「${name}」が一度も成り立っていない（${JSON.stringify(done)}）`).toBeGreaterThan(0)

      if (expected === null) {
        fireEvent.click(bodyRows()[0] as HTMLElement)
        expected = patientOf(bodyRows()[0] as HTMLElement)
      }
      fireEvent.keyDown(selectedRows()[0] as HTMLElement, { key: 'Enter' })
      await screen.findByRole('heading', { name: new RegExp(`基本情報：${expected.name}`) })
      expect(openedPatients(calls), `種 ${seed}、操作の列 ${ops.join(',')}`).toEqual([expected.patientId])
      expect(posts(calls)).toEqual([])
    })
  }
})

// ───────────────────────── 選んだ行の帯のボタンと、操作を出さない理由（画面の設計⑤） ─────────────────────────

const actionCases: { state: string; row: Appt; buttons: string[]; note: RegExp | null }[] = [
  { state: '予約済み（本日）', row: {}, buttons: ['患者を開いて受け付ける', '患者を開く', '来院せずにする', '予約を取り消す'], note: null },
  { state: '予約済み（予約の日の前）', row: { serviceDate: '2026-12-07' }, buttons: ['患者を開く', '予約を取り消す'], note: /^予約の日の前は、来院せず・受付はできません$/ },
  { state: '予約日を過ぎて未処理', row: past, buttons: ['来院せずにする', '患者を開く', '予約を取り消す'], note: /^予約の日が過ぎているため、この予約からは受け付けられません。/ },
  { state: '来院せず（本日）', row: { status: 'noshow' }, buttons: ['来院せずを戻して受け付ける', '患者を開く', '来院せずを戻す'], note: null },
  { state: '来院せず（前の日）', row: { status: 'noshow', serviceDate: '2026-12-01' }, buttons: ['患者を開く', '来院せずを戻す'], note: null },
  { state: '来院（本日）', row: { status: 'arrived', encounterId: 'e-1' }, buttons: ['患者を開く', '受付一覧で見る'], note: /^来院した予約は取り消せません。/ },
  { state: '受診済み', row: { status: 'fulfilled', encounterId: 'e-1' }, buttons: ['患者を開く'], note: null },
  { state: '取り消し', row: { status: 'cancelled', cancelReasonKind: 'clinic' }, buttons: ['患者を開く'], note: null },
  { state: '受付と食い違い（本日）', row: { status: 'booked', encounterMismatch: true, mismatchEncounterId: 'e-2' }, buttons: ['患者を開く', '受付一覧で見る'], note: /この予約は画面からは直せません。管理者に知らせてください。$/ },
]

describe('#823 選んだ行の帯のボタン（画面の設計⑤、appointments.md 13.4。HZ-201・UI-2-6）', () => {
  for (const c of actionCases) {
    it(`【回帰】13.4（${c.state}）：出す操作と並び・理由の文は変えない`, async () => {
      fakeServer({ list: () => json(day([appt(taro, c.row)])) })
      renderWorkspace()
      await openList()
      choose()
      expect(within(band()).getAllByRole('button').map((b) => b.textContent)).toEqual(c.buttons)
      if (c.note !== null) expect(within(band()).getByText(c.note)).toBeTruthy()
    })

    it(`画面の設計⑤（${c.state}）：左端（Enter の既定の操作）だけが主な操作の形で、［予約を取り消す］は重い操作の形、ほかは通常。主な操作の形は画面に1つ。理由の文はボタンの並びの上`, async () => {
      fakeServer({ list: () => json(day([appt(taro, c.row)])) })
      renderWorkspace()
      await openList()
      choose()
      const buttons = within(band()).getAllByRole('button')
      const names = new Map([['主', buttonClass('primary')], ['重い', buttonClass('heavy')], ['通常', buttonClass('normal')]])
      const kindOf = (b: HTMLElement) => [...names].find(([, k]) => k === b.className)?.[0] ?? `部品でない（${b.className}）`
      expect(buttons.map((b) => [b.textContent, kindOf(b)])).toEqual(c.buttons.map((name, i) => [name, i === 0 ? '主' : name === '予約を取り消す' ? '重い' : '通常']))
      expect(screen.getAllByRole('button').filter((b) => kindOf(b) === '主').map((b) => b.textContent)).toEqual([c.buttons[0]])
      if (c.note === null) return
      const note = within(band()).getByText(c.note)
      expect(isBefore(note, buttons[0] as HTMLElement), '理由の文がボタンの並びより後にある').toBe(true)
      for (const b of buttons) expect(b.contains(note)).toBe(false)
    })
  }
})

// ───────────────────────── 状態ごとの表示と失敗したときの扱い（画面の設計2の②③・3節） ─────────────────────────

describe('#823 状態ごとの表示と失敗したときの扱い（画面の設計3節。UI-6-4・6-10）', () => {
  it('初めの読み込みの間は「予約を読み込んでいます…」だけを出し、日付と絞り込みの行・選んだ行の帯を出さない', async () => {
    fakeServer({ list: () => new Promise<Response>(() => undefined) })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '予約一覧' }))
    expect(await screen.findByText('予約を読み込んでいます…')).toBeTruthy()
    await act(async () => {})
    expect(queryBand()).toBeNull()
    expect(screen.queryByLabelText('予約の日')).toBeNull()
    for (const name of ['前の日', '次の日', '今日']) expect(screen.queryByRole('button', { name })).toBeNull()
  })

  for (const c of [
    { what: '500', reply: (): Reply => json({}, 500) },
    { what: '通信の失敗', reply: (): Reply => Promise.reject(new TypeError('offline')) },
  ]) {
    it(`【回帰】UI-6-10：初めの読み込みに失敗（${c.what}）したら誤りの知らせを出し、「予約はありません」とも件数0とも出さない。患者の行も帯も出さない`, async () => {
      fakeServer({ list: c.reply })
      renderWorkspace()
      fireEvent.click(within(navigation()).getByRole('button', { name: '予約一覧' }))
      expect((await screen.findByRole('alert')).textContent).toContain('予約一覧を読み込めませんでした。')
      expect(screen.queryByText(/予約はありません/)).toBeNull()
      expect(screen.queryByText(/予約 0件/)).toBeNull()
      expect(screen.queryByRole('row')).toBeNull()
      expect(queryBand()).toBeNull()
    })
  }

  it('【回帰】権限がない：一覧の読み込みが 403 なら権限の文を出し、患者の行も帯も出さない。予約を見る権限のない職員には行き先に［予約一覧］を出さない', async () => {
    fakeServer({ list: () => problem(403, 'forbidden') })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '予約一覧' }))
    expect(await screen.findByText(/この画面を使う権限がありません/)).toBeTruthy()
    expect(screen.queryByRole('row')).toBeNull()
    expect(queryBand()).toBeNull()
    cleanup()
    renderWorkspace(['patient.basic.read'])
    expect(within(navigation()).queryByRole('button', { name: '予約一覧' })).toBeNull()
  })

  it('【回帰】権限がない：予約を見る権限だけの職員には、受け付ける・来院せずにする・予約を取り消すを出さない（帯の患者は出る）', async () => {
    fakeServer({ list: () => json(day([appt(taro)])) })
    renderWorkspace(['patient.basic.read', 'appointment.manage.view'])
    await openList()
    choose()
    expect(band().textContent).toContain(num7(taro))
    expect(within(band()).getAllByRole('button').map((b) => b.textContent)).toEqual(['患者を開く'])
  })

  it('【回帰】読み直しに失敗したら、前の一覧と選んだ行の帯（同じ患者）を残し、時点を「10:42 時点の内容（読み直しに失敗）」にして誤りを出す', async () => {
    fakeServer({ list: (_url, n) => (n === 0 ? json(day([appt(taro), appt(taro2)])) : json({}, 500)) })
    renderWorkspace()
    await openList()
    fireEvent.click(bodyRows()[1] as HTMLElement)
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('予約一覧を読み込めませんでした。')
    expect(table().contains(alert)).toBe(false)
    expect(screen.getByText('10:42 時点の内容（読み直しに失敗）')).toBeTruthy()
    expect(bodyRows()).toHaveLength(2)
    expect(band().textContent).toContain(num7(taro2))
    expect(band().textContent).toContain(birth(taro2))
  })

  it('【回帰】読み直し中は、前の一覧と帯の患者を残して時点を「読み込んでいます…」にし、帯の操作・行の Enter・ダブルクリックを受けない', async () => {
    const hold = deferred<Response>()
    const calls = fakeServer({ list: (_url, n) => (n === 0 ? json(day([appt(taro), appt(taro2)])) : hold.promise) })
    renderWorkspace()
    await openList()
    choose()
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText('読み込んでいます…')).toBeTruthy()
    expect(bodyRows()).toHaveLength(2)
    expect(band().textContent).toContain(num7(taro))
    for (const b of within(band()).getAllByRole('button')) {
      expect((b as HTMLButtonElement).disabled || b.getAttribute('aria-disabled') === 'true', `［${b.textContent}］が押せる`).toBe(true)
      fireEvent.click(b)
    }
    fireEvent.keyDown(bodyRows()[0] as HTMLElement, { key: 'Enter' })
    fireEvent.doubleClick(bodyRows()[1] as HTMLElement)
    await act(async () => {})
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(openedPatients(calls)).toEqual([])
    await act(async () => hold.resolve(json(day([appt(taro), appt(taro2)]))))
    expect(await screen.findByText('10:42 時点の内容')).toBeTruthy()
  })

  it('【回帰】UI-6-10・HZ-206：要対応・要確認の件数は、0件でも読めなくても出す（読めないときに0件と出さない）', async () => {
    fakeServer({ list: (_url, n) => json(day([appt(taro)], n === 0 ? {} : { overdueCount: undefined, mismatchCount: undefined })) })
    renderWorkspace()
    await openList()
    expect(screen.getByText('要対応：予約日を過ぎて未処理の予約 0件')).toBeTruthy()
    expect(screen.getByText('要確認：受付と食い違いのある予約 0件')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText('要対応：予約日を過ぎて未処理の予約の件数を読み込めません')).toBeTruthy()
    expect(screen.getByText('要確認：受付と食い違いのある予約の件数を読み込めません')).toBeTruthy()
    expect(screen.queryByText(/の予約 0件/)).toBeNull()
  })

  it('入力が不正（UI-6-4）：日付の誤りは欄に aria-invalid を付けて誤りの文と結び、曜日の文との結び付きも残す。要求は送らず、一覧と帯の患者は変わらない。直すと消えて、その日を読む', async () => {
    const calls = fakeServer({ list: (url) => json(url.includes('date=2026-12-08') ? day([appt(jiro, { serviceDate: '2026-12-08' })], { date: '2026-12-08' }) : day([appt(taro)])) })
    renderWorkspace()
    await openList()
    choose()
    const field = () => screen.getByLabelText('予約の日') as HTMLInputElement
    const described = () => (field().getAttribute('aria-describedby') ?? '').split(/\s+/).map((id) => document.getElementById(id)?.textContent ?? '').join('｜')
    expect(field().getAttribute('aria-invalid')).not.toBe('true')
    const before = listCalls(calls).length
    fireEvent.change(field(), { target: { value: '2026/13/40' } })
    fireEvent.keyDown(field(), { key: 'Enter' })
    expect(field().getAttribute('aria-invalid')).toBe('true')
    expect(described()).toContain('日付は 2026/12/06 か 20261206 の形で入れてください')
    expect(described()).toContain('（日）')
    await act(async () => {})
    expect(listCalls(calls)).toHaveLength(before)
    expect(band().textContent).toContain(num7(taro))

    fireEvent.change(field(), { target: { value: '20261208' } })
    fireEvent.keyDown(field(), { key: 'Enter' })
    await waitFor(() => expect(bodyRows().map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringContaining(num7(jiro))]))
    expectNothingChosen('直した日を読んだ後') // 前の日の患者は残らず、画面の側から別の患者も選ばない（#1409）
    choose()
    expect(band().textContent).toContain(num7(jiro))
    expect(field().getAttribute('aria-invalid')).not.toBe('true')
    expect(described()).not.toContain('の形で入れてください')
    expect(described()).toContain('（火）')
    expect(described()).toContain('（本日ではありません）')
  })

  it('【回帰】API の呼び方は変えない：前の日・次の日・今日・担当医・表示する・日ごとの一覧に戻る が、今と同じ口を1回ずつ読む', async () => {
    const calls = fakeServer({
      list: (url) => {
        const date = /date=([\d-]+)/.exec(url)?.[1] ?? '2026-12-06'
        return json(url.includes('view=overdue') ? day([appt(jiro, past)], { date: null }) : day([appt(taro, { serviceDate: date })], { date }))
      },
    })
    renderWorkspace()
    await openList()
    const step = async (act_: () => void, url: string) => {
      const n = listCalls(calls).length
      act_()
      await screen.findByText('10:42 時点の内容')
      await act(async () => {})
      expect(listCalls(calls).slice(n).map((c) => c.url)).toEqual([url])
    }
    const click = (name: string) => () => press(screen.getByRole('button', { name }))
    expect(listCalls(calls).map((c) => c.url)).toEqual(['/api/appointments'])
    await step(click('次の日'), '/api/appointments?date=2026-12-07')
    await step(() => fireEvent.change(screen.getByLabelText('担当医'), { target: { value: 'd-2' } }), '/api/appointments?date=2026-12-07&physician=d-2')
    expect(screen.getByText(/担当 試験 二郎 だけを表示/)).toBeTruthy()
    await step(click('前の日'), '/api/appointments?date=2026-12-06&physician=d-2')
    await step(click('今日'), '/api/appointments?physician=d-2')
    await step(click('表示する'), '/api/appointments?view=overdue')
    await step(click('日ごとの一覧に戻る'), '/api/appointments')
  })

  it('【回帰】「予約日を過ぎて未処理」の一覧では、日付・担当医を選ぶ操作を出さず［日ごとの一覧に戻る］だけを出す（日付で絞っているように見せない）', async () => {
    fakeServer({ list: (url) => json(url.includes('view=overdue') ? day([appt(jiro, past)], { date: null, overdueCount: 1 }) : day([appt(taro)], { overdueCount: 1 })) })
    renderWorkspace()
    await openList()
    fireEvent.click(screen.getByRole('button', { name: '表示する' }))
    expect(await screen.findByRole('button', { name: '日ごとの一覧に戻る' })).toBeTruthy()
    expect(title().textContent).toBe('予約一覧：予約日を過ぎて未処理')
    for (const label of ['予約の日', '担当医']) expect(screen.queryByLabelText(label)).toBeNull()
    for (const name of ['前の日', '次の日', '今日', '表示する']) expect(screen.queryByRole('button', { name })).toBeNull()
  })
})

// ───────────────────────── フォーカス（画面の設計4節。UI-7-6） ─────────────────────────

describe('#823 押したボタンからフォーカスを body に落とさない（画面の設計4節。UI-7-6）', () => {
  const stay = ['一覧を読み直す', '前の日', '次の日', '今日'] as const
  for (const name of stay) {
    it(`［${name}］：読み込み中は disabled にせず aria-disabled にしてフォーカスを残し、押しても2つ目の要求を送らない。読んだ後・0件・失敗のどれでもフォーカスは body でない`, async () => {
      for (const result of ['行がある', '0件', '失敗'] as const) {
        const hold = deferred<Response>()
        const calls = fakeServer({ list: (_url, n) => (n === 0 ? json(day([appt(taro)])) : hold.promise) })
        renderWorkspace()
        await openList()
        const button = screen.getByRole('button', { name }) as HTMLButtonElement
        press(button)
        await screen.findByText('読み込んでいます…')
        const during = screen.getByRole('button', { name }) as HTMLButtonElement
        expect(during.disabled, `${result}：読み込み中に disabled になっている`).toBe(false)
        expect(during.getAttribute('aria-disabled'), result).toBe('true')
        expect(document.activeElement, result).toBe(during)
        const n = listCalls(calls).length
        for (const other of stay) fireEvent.click(screen.getByRole('button', { name: other }))
        await act(async () => {})
        expect(listCalls(calls), `${result}：読み込み中の2度押しで要求が増えた`).toHaveLength(n)
        await act(async () => hold.resolve(result === '失敗' ? json({}, 500) : json(day(result === '0件' ? [] : [appt(jiro)]))))
        await screen.findByText(result === '失敗' ? '10:42 時点の内容（読み直しに失敗）' : '10:42 時点の内容')
        await act(async () => {})
        expect(document.activeElement, result).not.toBe(document.body)
        expect(main().contains(document.activeElement), result).toBe(true)
        expect(screen.getByRole('button', { name }).getAttribute('aria-disabled'), result).not.toBe('true')
        cleanup()
        vi.unstubAllGlobals()
      }
    })
  }

  /** ［表示する］・［日ごとの一覧に戻る］を押す直前まで進める。どちらも押すと消えるボタン。 */
  async function readyFor(name: '表示する' | '日ごとの一覧に戻る', reply: () => Reply) {
    const overdueFirst = name === '日ごとの一覧に戻る'
    let armed = false
    fakeServer({
      list: (url) => {
        if (armed) return reply()
        return json(url.includes('view=overdue') ? day([appt(jiro, past)], { date: null, overdueCount: 1 }) : day([appt(taro)], { overdueCount: 1 }))
      },
    })
    renderWorkspace()
    await openList()
    if (overdueFirst) {
      press(screen.getByRole('button', { name: '表示する' }))
      await screen.findByRole('row', { name: new RegExp(num7(jiro)) })
      await act(async () => {})
    }
    choose() // 前の一覧で行を選んでいる状態から押す
    armed = true
    return screen.getByRole('button', { name })
  }

  for (const name of ['表示する', '日ごとの一覧に戻る'] as const) {
    it(`［${name}］は押すと消える：読んだ後は一覧の区画へ（どの行も選ばず、↓で先頭の行に入って初めて選ばれる。#1409）、0件なら画面の見出しへフォーカスを移し、失敗でも body に落とさない`, async () => {
      press(await readyFor(name, () => json(day([appt(hanako, past)], { date: name === '表示する' ? null : '2026-12-06' }))))
      await screen.findByRole('row', { name: new RegExp(num7(hanako)) })
      await waitFor(() => expect(document.activeElement?.contains(table())).toBe(true))
      const area = document.activeElement as HTMLElement
      expect(area).not.toBe(document.body)
      expect(main().contains(area) && area !== main(), '一覧の区画でなく、画面全体にフォーカスがある').toBe(true)
      expect(area.contains(title()), 'フォーカスのある区画が、一覧より広い').toBe(false)
      expectNothingChosen('読んだ後')
      fireEvent.keyDown(area, { key: 'ArrowDown' })
      expect(document.activeElement).toBe(bodyRows()[0])
      expect(selectedRows()).toEqual([bodyRows()[0]])
      expect(band().textContent).toContain(num7(hanako))
      cleanup()

      press(await readyFor(name, () => json(day([], { date: name === '表示する' ? null : '2026-12-06' }))))
      await screen.findByText(/予約はありません。$/)
      await waitFor(() => expect(document.activeElement).toBe(title()))
      cleanup()

      press(await readyFor(name, () => json({}, 500)))
      await screen.findByRole('alert')
      await act(async () => {})
      expect(document.activeElement).not.toBe(document.body)
    })

    it(`［${name}］：読み込みを待つ間に職員が別の欄へ移っていたら、行がある・0件のどちらでもフォーカスを奪わない`, async () => {
      for (const items of [[appt(hanako, past)], []]) {
        const hold = deferred<Response>()
        press(await readyFor(name, () => hold.promise))
        await screen.findByText('読み込んでいます…')
        const elsewhere = within(navigation()).getByRole('button', { name: '受付一覧' })
        elsewhere.focus()
        await act(async () => hold.resolve(json(day(items, { date: name === '表示する' ? null : '2026-12-06' }))))
        await screen.findByText('10:42 時点の内容')
        await act(async () => {})
        expect(document.activeElement, items.length === 0 ? '0件' : '行がある').toBe(elsewhere)
        cleanup()
        vi.unstubAllGlobals()
      }
    })
  }

  it('UI-7-6：「予約日を過ぎて未処理」の一覧で来院せずにして、その行が一覧から消えても、完了の知らせが残り、フォーカスは body に落ちず、残った別の患者を自動で選ばない', async () => {
    let written = false
    const calls = fakeServer({
      list: (url) => json(url.includes('view=overdue') ? day(written ? [appt(jiro, past)] : [appt(taro, past), appt(jiro, past)], { date: null, overdueCount: 2 }) : day([appt(taro)], { overdueCount: 2 })),
      post: () => {
        written = true
        return undefined
      },
    })
    renderWorkspace()
    await openList()
    press(screen.getByRole('button', { name: '表示する' }))
    fireEvent.click(await screen.findByRole('row', { name: new RegExp(`2026/12/01.*${num7(taro)}`) }))
    press(bandButton('来院せずにする'))
    press(within(await screen.findByRole('dialog', { name: '来院せずにする' })).getByRole('button', { name: '来院せずにする' }))
    const done = await screen.findByText(/^来院せずにしました：/)
    expect(done.textContent).toContain(`患者ID ${num7(taro)} ${taro.name}`)
    await waitFor(() => expect(bodyRows()).toHaveLength(1))
    await act(async () => {})
    expect(posts(calls).map((c) => [c.url, c.body?.patientId])).toEqual([['/api/appointments/a-p-1/no-show', taro.patientId]])
    expect(document.activeElement).not.toBe(document.body)
    expect(queryBand()?.textContent ?? '').not.toContain(num7(jiro))
    expect(selectedRows()).toHaveLength(0)
  })
})

// ───────────────────────── 予約の窓（AP4・AP5・AP6。画面の設計5節） ─────────────────────────

type DialogCase = { ap: string; title: string; row: Appt; opener: string; run: string; busy: string; retry: string; retryKind: string; op: string; heavy: boolean; done: RegExp; body: Record<string, unknown> }

const dialogCases: DialogCase[] = [
  { ap: 'AP4', title: '来院せずにする', row: {}, opener: '来院せずにする', run: '来院せずにする', busy: '送っています…', retry: '来院せずにしたか確かめる', retryKind: '来院せずにできたかどうか確かめられませんでした', op: 'no-show', heavy: false, done: /^来院せずにしました：/, body: {} },
  { ap: 'AP5', title: '予約を取り消す', row: {}, opener: '予約を取り消す', run: '取り消す', busy: '取り消しています…', retry: '取り消したか確かめる', retryKind: '取り消せたかどうか確かめられませんでした', op: 'cancel', heavy: true, done: /^予約を取り消しました（登録の誤り）：/, body: { cancelReasonKind: 'entered_in_error' } },
  { ap: 'AP6', title: '来院せずを戻す', row: { status: 'noshow' }, opener: '来院せずを戻す', run: '来院せずを戻す', busy: '送っています…', retry: '戻したか確かめる', retryKind: '戻せたかどうか確かめられませんでした', op: 'revert-no-show', heavy: false, done: /^来院せずを戻しました：/, body: {} },
]

/** 同じ読みの2人の2行目（太朗）を選んで窓を開く。AP5 は理由の種類「登録の誤り」まで選ぶ。 */
async function openDialog(c: DialogCase, ready = true): Promise<HTMLElement> {
  renderWorkspace()
  await openList()
  fireEvent.click(bodyRows()[1] as HTMLElement)
  press(bandButton(c.opener))
  const dialog = await screen.findByRole('dialog', { name: c.title })
  if (ready && c.ap === 'AP5') fireEvent.click(within(dialog).getByLabelText('登録の誤り'))
  return dialog
}

const dialogRows = (c: DialogCase) => [appt(taro, { ...c.row, lastSequence: 3 }), appt(taro2, { ...c.row, startTime: '11:00', lastSequence: 7 }), appt(jiro, { ...c.row, lastSequence: 9 })]

describe('#823 予約の窓（画面の設計5節。appointments.md 13.7〜13.9。HZ-201、UI-5-1・5-3・5-6）', () => {
  for (const c of dialogCases) {
    it(`${c.ap}・UI-5-1：窓の患者の枠に、選んだ行の患者の氏名・カナ・患者ID・生年月日と年齢・性別、その下に対象の予約と状態を出す（同じ読みの別の患者の値を出さない）。［やめる］は通常、［${c.run}］は${c.heavy ? '重い操作' : '主な操作'}の形で、窓は載せ替え後の見た目`, async () => {
      fakeServer({ list: () => json(day(dialogRows(c))) })
      const dialog = await openDialog(c)
      const patient = dialog.querySelector('[data-part="dialog-patient"]')
      expect(patient, '共通部品の患者の枠（DialogPatient）がない').not.toBeNull()
      for (const value of [taro2.name, taro2.nameKana, num7(taro2), birth(taro2), '男']) expect(patient?.textContent).toContain(value)
      for (const other of [taro, jiro]) for (const value of [other.name, num7(other), birth(other)]) expect(dialog.textContent).not.toContain(value)
      const target = within(dialog).getByText(/^予約：2026\/12\/06（日） 11:00〜11:15/)
      expect(target.textContent).toContain(`状態：${c.row.status === 'noshow' ? '来院せず' : '予約済み'}`)
      expect(isBefore(patient as Element, target)).toBe(true)
      expect(within(dialog).getByRole('button', { name: 'やめる' }).className).toBe(buttonClass('normal'))
      expect(within(dialog).getByRole('button', { name: c.run }).className).toBe(buttonClass(c.heavy ? 'heavy' : 'primary'))
      expect(dialog.classList.contains('dialog'), '載せ替え前の窓の見た目（ZeroLook の外）のまま').toBe(false)
    })

    it(`【回帰】${c.ap}・二重に送った：送信の間に実行のボタンを続けて押しても POST は1件。押せない形にして「${c.busy}」と出し、［やめる］も押せない。成功したら窓を閉じ、完了の知らせとその患者の行に戻る`, async () => {
      const hold = deferred<Response>()
      const calls = fakeServer({ list: (_url, n) => json(day(n === 0 ? dialogRows(c) : [...dialogRows(c)].reverse())), post: (url) => (url.endsWith(`/${c.op}`) ? hold.promise : undefined) })
      const dialog = await openDialog(c)
      const run = within(dialog).getByRole('button', { name: c.run })
      press(run)
      const busy = (await within(dialog).findByRole('button', { name: c.busy })) as HTMLButtonElement
      expect(busy.disabled).toBe(true)
      expect((within(dialog).getByRole('button', { name: 'やめる' }) as HTMLButtonElement).disabled).toBe(true)
      fireEvent.click(busy)
      fireEvent.click(run)
      await act(async () => {})
      const body = { patientId: taro2.patientId, expectedSequence: 7, ...c.body }
      expect(posts(calls)).toEqual([{ method: 'POST', url: `/api/appointments/a-p-2/${c.op}`, body }])
      await act(async () => hold.resolve(json({ appointmentId: 'a-p-2', status: 'booked', lastSequence: 8 })))
      const done = await screen.findByText(c.done)
      expect(done.textContent).toContain(`患者ID ${num7(taro2)} ${taro2.name}`)
      expect(table().contains(done)).toBe(false)
      expect(screen.queryByRole('dialog')).toBeNull()
      await waitFor(() => expect(document.activeElement).toBe(selectedRows()[0]))
      expect(band().textContent).toContain(num7(taro2))
    })

    it(`【回帰】${c.ap}・途中で止まった：結果が分からないとき（500）は「できていない」と言い切らず、同じ患者・同じ番号で［${c.retry}］から送り直せる。窓は閉じず、患者も入力も残る`, async () => {
      let n = 0
      const calls = fakeServer({ list: () => json(day(dialogRows(c))), post: (url) => (url.endsWith(`/${c.op}`) && n++ === 0 ? json({}, 500) : undefined) })
      const dialog = await openDialog(c)
      press(within(dialog).getByRole('button', { name: c.run }))
      expect(await within(dialog).findByText(new RegExp(c.retryKind))).toBeTruthy()
      expect(dialog.textContent).toContain(num7(taro2))
      expect(within(dialog).queryByRole('button', { name: c.run })).toBeNull()
      press(within(dialog).getByRole('button', { name: c.retry }))
      expect(await screen.findByText(c.done)).toBeTruthy()
      const body = { patientId: taro2.patientId, expectedSequence: 7, ...c.body }
      const sent = { method: 'POST', url: `/api/appointments/a-p-2/${c.op}`, body }
      expect(posts(calls)).toEqual([sent, sent])
    })

    for (const refusal of [
      { what: '409 appointment-changed', reply: () => problem(409, 'appointment-changed', { appointmentStatus: 'arrived' }), text: 'この予約は、一覧を読んだ後に変更されています（今の状態：来院）。一覧を読み直しました。' },
      { what: '409 appointment-patient-mismatch（別の患者）', reply: () => problem(409, 'appointment-patient-mismatch'), text: '予約の患者が一覧と違います。一覧を読み直しました。' },
      { what: '404（別の医療機関・ない予約）', reply: () => problem(404, 'not-found'), text: 'この予約が見つかりませんでした。一覧を読み直しました。' },
      ...(c.op === 'no-show' ? [{ what: '422 appointment-not-yet-due', reply: () => problem(422, 'appointment-not-yet-due'), text: '予約の日の前は、来院せずにできません。' }] : []),
    ]) {
      it(`${c.ap}・UI-5-6・${refusal.what}：断られたら理由を窓の中に残して後ろの一覧を読み直し、実行のボタンをなくして［閉じる］（通常の形）を左（［やめる］の場所）に出す。並びが変わっても窓と帯は同じ予約の患者のまま`, async () => {
        const calls = fakeServer({ list: (_url, n) => json(day(n === 0 ? dialogRows(c) : [...dialogRows(c)].reverse())), post: (url) => (url.endsWith(`/${c.op}`) ? refusal.reply() : undefined) })
        const dialog = await openDialog(c)
        const run = within(dialog).getByRole('button', { name: c.run })
        press(run)
        const reason = await within(dialog).findByText(refusal.text)
        await waitFor(() => expect(listCalls(calls)).toHaveLength(2))
        await act(async () => {})
        expect(posts(calls)).toHaveLength(1)
        // 窓には、断られた理由と、開いたときの患者が残る
        expect(dialog.contains(reason)).toBe(true)
        for (const value of [taro2.name, num7(taro2), birth(taro2)]) expect(dialog.textContent).toContain(value)
        // 押したボタンと同じ要素が、文字だけ替わって［閉じる］として残っていない（2回目の押しが閉じることにならない）
        const close = within(dialog).getByRole('button', { name: '閉じる' })
        expect(close).not.toBe(run)
        expect(within(dialog).queryByRole('button', { name: c.run })).toBeNull()
        expect(within(dialog).queryByRole('button', { name: 'やめる' })).toBeNull()
        expect(close.previousElementSibling, '［閉じる］の左に空きか別のボタンがある（右へ寄せている）').toBeNull()
        expect(close.className).toBe(buttonClass('normal'))
        fireEvent.click(run)
        await act(async () => {})
        expect(posts(calls)).toHaveLength(1)
        expect(screen.getByRole('dialog', { name: c.title })).toBe(dialog)

        press(close)
        await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
        await screen.findByText('10:42 時点の内容')
        await waitFor(() => expect(selectedRows().map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringContaining(num7(taro2))]))
        expect(band().textContent).toContain(num7(taro2))
        expect(document.activeElement).not.toBe(document.body)
      })
    }
  }

  it('AP5・HZ-201・409 appointment-arrived：来院済みで取り消せない理由を出し、［閉じる］の隣に［受付一覧で見る］を出す（どちらも通常の形）。押すと受付一覧へ移る', async () => {
    const c = dialogCases[1] as DialogCase
    const calls = fakeServer({ list: () => json(day(dialogRows(c))), post: () => problem(409, 'appointment-arrived', { encounterId: 'e-9' }) })
    const dialog = await openDialog(c)
    press(within(dialog).getByRole('button', { name: c.run }))
    expect(await within(dialog).findByText('この予約は来院済みのため取り消せません。受付が誤りなら、受付一覧で受付を取り消してください（予約は予約済みに戻ります）。')).toBeTruthy()
    const buttons = within(dialog).getAllByRole('button')
    expect(buttons.map((b) => b.textContent).slice(-2)).toEqual(['閉じる', '受付一覧で見る'])
    const [close, show] = buttons.slice(-2) as [HTMLElement, HTMLElement]
    for (const b of [close, show]) expect(b.className).toBe(buttonClass('normal'))
    expect(close.previousElementSibling).toBeNull()
    press(show)
    expect(await screen.findByRole('heading', { name: '受付一覧' })).toBeTruthy()
    expect(posts(calls)).toHaveLength(1)
  })

  it('AP5・HZ-201・UI-5-1：「元に戻せません」の文は理由の種類より前に、スクロールする区画の外に出す。区画の中は注意・理由の種類・理由の欄だけで、患者・押せない理由・失敗の知らせ・操作の列は外（いつも見える）', async () => {
    const c = dialogCases[1] as DialogCase
    fakeServer({ list: () => json(day(dialogRows(c))), post: () => json({}, 500) })
    const dialog = await openDialog(c, false)
    const radio = within(dialog).getByLabelText('登録の誤り')
    const scroll = radio.closest('section[tabindex="0"]')
    expect(scroll, '理由の種類が、スクロールする区画（DialogBody）の中にない').not.toBeNull()
    const permanent = within(dialog).getByText(/^取り消した予約は元に戻せません。/)
    expect(isBefore(permanent, radio)).toBe(true)
    for (const inside of [within(dialog).getByText(/取り消しでなく「来院せず」にします/), within(dialog).getByRole('button', { name: '来院せずにするに切り替える' }), within(dialog).getByLabelText(/^理由（/)]) {
      expect(scroll?.contains(inside)).toBe(true)
    }
    const outside: Element[] = [permanent, dialog.querySelector('[data-part="dialog-patient"]') as Element, within(dialog).getByText(/^予約：/), within(dialog).getByText('理由の種類を選ぶと［取り消す］を押せます'), within(dialog).getByRole('button', { name: 'やめる' }), within(dialog).getByRole('button', { name: '取り消す' })]
    for (const el of outside) expect(scroll?.contains(el), el.textContent ?? '').toBe(false)
    expect((within(dialog).getByRole('button', { name: '取り消す' }) as HTMLButtonElement).disabled).toBe(true)
    expect(within(dialog).getByRole('button', { name: '来院せずにするに切り替える' }).className).toBe(buttonClass('normal'))

    fireEvent.click(radio)
    press(within(dialog).getByRole('button', { name: '取り消す' }))
    const failure = await within(dialog).findByText(/取り消せたかどうか確かめられませんでした/)
    expect(scroll?.contains(failure)).toBe(false)
    expect(isBefore(scroll as Element, failure)).toBe(true)
    expect(isBefore(failure, within(dialog).getByRole('button', { name: 'やめる' }))).toBe(true)
  })

  it('【回帰】AP5 → AP4・HZ-201：［来院せずにするに切り替える］は、同じ予約・同じ患者の来院せずの窓を開き、来院せずの口だけに送る', async () => {
    const c = dialogCases[1] as DialogCase
    const calls = fakeServer({ list: () => json(day(dialogRows(c))) })
    const dialog = await openDialog(c)
    press(within(dialog).getByRole('button', { name: '来院せずにするに切り替える' }))
    const next = await screen.findByRole('dialog', { name: '来院せずにする' })
    for (const value of [taro2.name, num7(taro2), birth(taro2)]) expect(next.textContent).toContain(value)
    expect(posts(calls)).toEqual([])
    press(within(next).getByRole('button', { name: '来院せずにする' }))
    await screen.findByText(/^来院せずにしました：/)
    expect(posts(calls)).toEqual([{ method: 'POST', url: '/api/appointments/a-p-2/no-show', body: { patientId: taro2.patientId, expectedSequence: 7 } }])
  })

  it('【回帰】AP5・AP6・UI-5-4・5-7：開いた直後の Enter と理由の欄の Enter では送らない。理由が200文字を超えると実行を押せない', async () => {
    for (const c of dialogCases.slice(1)) {
      const calls = fakeServer({ list: () => json(day(dialogRows(c))) })
      const dialog = await openDialog(c)
      fireEvent.keyDown(dialog, { key: 'Enter' })
      const reason = within(dialog).getByLabelText(c.ap === 'AP5' ? /^理由（/ : /^戻す理由/)
      fireEvent.change(reason, { target: { value: 'あ'.repeat(200) } })
      fireEvent.keyDown(reason, { key: 'Enter' })
      const run = within(dialog).getByRole('button', { name: c.run }) as HTMLButtonElement
      expect(run.disabled, `${c.ap}：200文字ちょうど`).toBe(false)
      fireEvent.change(reason, { target: { value: 'あ'.repeat(201) } })
      expect(run.disabled, `${c.ap}：201文字`).toBe(true)
      expect(within(dialog).getByText('理由は200文字以内で入れてください（いま 201文字）')).toBeTruthy()
      fireEvent.click(run)
      await act(async () => {})
      expect(posts(calls), c.ap).toEqual([])
      cleanup()
      vi.unstubAllGlobals()
    }
  })
})

// ───────────────────────── 患者の基本情報の中の予約（AP2・AP3。画面の設計6節） ─────────────────────────

describe('#823 患者の基本情報の中の予約：共通部品のボタンに置き換えるだけのところ（画面の設計6節。VD-5-14・VD-2-1）', () => {
  async function openPatient(items: Appt[]) {
    const calls = fakeServer({ list: () => json(day([appt(taro)])), patientAppointments: () => json({ serverToday: '2026-12-06', items }) })
    renderWorkspace()
    await openList()
    choose()
    press(bandButton('患者を開く'))
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${taro.name}`) })
    fireEvent.click(await screen.findByRole('row', { name: /2026\/12\/06/ }))
    return calls
  }
  const chosen = () => screen.getByRole('group', { name: '選んだ予約の操作' })

  it('受け付けるボタンは「本日」の札に主な操作の形で置き、選んだ予約の帯は通常と右端の重い操作だけにする（#820 で受付の操作を「本日」の札へ移した）。予約を作る段が開いている間は受け付けるボタンも通常にし、［予約する］だけを主な操作の形にする', async () => {
    await openPatient([appt(taro)])
    const shape = () => within(chosen()).getAllByRole('button').map((b) => [b.textContent, b.className])
    const accept = () => within(screen.getByRole('region', { name: /^本日/ })).getByRole('button', { name: 'この予約で受け付ける' }).className
    expect(accept()).toBe(buttonClass('primary'))
    expect(shape()).toEqual([['来院せずにする', buttonClass('normal')], ['予約を取り消す', buttonClass('heavy')]])
    const create = screen.getByRole('button', { name: '予約を作る' })
    expect(create.className).toBe(buttonClass('normal'))
    press(create)
    const panel = await screen.findByRole('region', { name: /予約を作る/ })
    expect(within(panel).getByRole('button', { name: '予約する' }).className).toBe(buttonClass('primary'))
    expect(within(panel).getByRole('button', { name: 'やめる' }).className).toBe(buttonClass('normal'))
    expect(accept()).toBe(buttonClass('normal'))
  })

  it('UI-5-1：患者の基本情報から開いた［来院せずにする］の窓も、一覧から開いた窓と同じ形（患者の枠・載せ替え後の見た目）で、開いている患者を出す', async () => {
    await openPatient([appt(taro)])
    press(within(chosen()).getByRole('button', { name: '来院せずにする' }))
    const dialog = await screen.findByRole('dialog', { name: '来院せずにする' })
    expect(dialog.classList.contains('dialog')).toBe(false)
    const patient = dialog.querySelector('[data-part="dialog-patient"]')
    for (const value of [taro.name, num7(taro), birth(taro), '男']) expect(patient?.textContent).toContain(value)
  })
})
