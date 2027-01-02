// #819（段2-1 受付一覧と受付を器に載せ替える。#775 を含む。リスクA）の実装前の受入テスト。テスト担当が実装より先に、実装者とは独立に書いた。
// 照らしたもの：#819 の受入条件と【画面の設計】のコメント（2026-12-15）、その【PMの回答】、PR #828 の申し送り（R1・R2）、#775 の受入条件、
// docs/specs/experience-design.md（3.5・4節・5.3・7節 V-05）、visual-design.md（5.3・5.4・VD-5-8・VD-5-10）、ui-writing.md 6.5節（UW-6-1〜6-6）。
// 偽のAPIで確かめる。API の形は変えないチケットなので、今の visit-flow.md 7.1節の形のまま返す。
// 見た目（px・行の数・ボタンの折り返し・横のスクロール）は jsdom では測れないので、web/e2e/reception-frame.e2e.ts に置いた。
// 架空の患者だけを使う。氏名・カナは、サーバーの保存の形（空白は全角の空白1つ）で返す。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { Button } from '../ui'
import type { BillingView } from './api'

const staff = { staffId: 's-1', displayName: '試験 事務' }
const doctor = { staffId: 'd-1', displayName: '試験 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
}

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

// 取り違えやすい組：同じ読みで生年月日だけが違う2人（太郎・太朗）、同じ読みの2人（花子・華子）。
const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' }
const hanako: Patient = { patientId: 'p-3', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const hanako2: Patient = { patientId: 'p-4', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-03', age: 36, sex: 'female' }
const jiro: Patient = { patientId: 'p-5', patientNumber: '12381', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1960-07-07', age: 66, sex: 'male' }
const all = [taro, taro2, hanako, hanako2, jiro]

const notSubmitted: BillingView = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

/** 患者IDの7桁の表示（formatPatientNumber と同じ形）。 */
const num7 = (p: Patient) => p.patientNumber.padStart(7, '0')
/** 生年月日（年齢）の表示（formatBirth の今の書式）。 */
const birth = (p: Patient) => `${p.birthDate.replaceAll('-', '/')}（満${p.age}歳）`

function row(p: Patient, over: Record<string, unknown> = {}) {
  return {
    encounterId: `e-${p.patientId}`,
    status: 'accepted',
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: p.age,
    sex: p.sex,
    hasSameKana: all.some((o) => o !== p && o.nameKana === p.nameKana),
    hasActiveIdentityLink: false,
    acceptedAt: '2026-12-15T00:02:00Z', // 09:02（Asia/Tokyo）
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: notSubmitted,
    recordsAllVoided: false,
    appointmentId: null,
    labDueCount: 0,
    eligibility: 'verified',
    insuranceSelected: true,
    ...over,
  }
}

const listBody = (items: unknown[], serverNow = '2026-12-15T01:42:00Z') => ({ serviceDate: '2026-12-15', serverNow, items })

type Call = { method: string; url: string; body: Record<string, unknown> | null }

type Server = {
  /** 受付一覧の GET の応答（呼ぶたびに先頭から使い、最後の1つを繰り返す）。 */
  lists: (() => Response | Promise<Response>)[]
  cancels?: (() => Response | Promise<Response>)[]
}

function fakeServer(server: Server) {
  const calls: Call[] = []
  let listIndex = 0
  const detail = (p: Patient) => ({
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: p.age,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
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
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/encounters' && method === 'GET') {
      const next = server.lists[Math.min(listIndex, server.lists.length - 1)]
      listIndex++
      return next()
    }
    const cancel = /^\/api\/encounters\/([^/]+)\/cancel$/.exec(url)
    if (cancel) {
      const next = server.cancels?.shift()
      return next ? next() : json({ encounterId: cancel[1], status: 'cancelled', restoredAppointmentId: null })
    }
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET' && (m[2] === '' || m[2].startsWith('?'))) {
      const p = all.find((x) => x.patientId === m[1])
      return p ? json(detail(p)) : json({}, 404)
    }
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return calls
}

const clerkPermissions = ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view']

function session(roles: string[], permissions: string[]): Session {
  return { userId: 'dev-x', displayName: '試験 職員', roles, permissions, idleTimeoutSeconds: 600, environment: null }
}

function renderWorkspace(s: Session = session(['clerk'], clerkPermissions)) {
  render(<Workspace session={s} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const bodyRows = () => within(screen.getByRole('table', { name: /本日の受付/ })).getAllByRole('row').slice(1)
const selectedRows = () => bodyRows().filter((r) => r.getAttribute('aria-selected') === 'true')
/** 行の列（見出しの順：受付・待ち（1つの列）、患者ID、氏名、カナ、生年月日・性別（1つの列）、会計連携、診療科、担当医、来院、状態。#1310）。 */
const cell = (r: HTMLElement, index: number) => within(r).getAllByRole('cell')[index] as HTMLElement
const STATUS = 9
const BILLING = 5

/** 受付一覧を開く。ログインの直後の行き先（3.5）で既に開いていても、行き先から開き直して同じ状態にする。 */
async function openReception() {
  fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
  await screen.findByText(/時点の内容/)
  await act(async () => {})
}

/** 受付一覧は、画面の側から行を選ばない（#1363 の【画面の設計】2節）。帯の操作を試す試験は、職員が先頭の行を選んだところから始める（ブラウザではクリックで行にフォーカスも移る）。 */
async function openReceptionAndPick() {
  await openReception()
  const first = bodyRows()[0] as HTMLElement
  act(() => first.focus())
  fireEvent.click(first)
}

/** 共通部品のボタンの種類ごとのクラス（CSS Modules の名前を固定で書かず、部品から取る）。 */
function buttonClass(variant: 'primary' | 'normal' | 'heavy'): string {
  const { container, unmount } = render(<Button variant={variant}>見本</Button>)
  const c = (container.querySelector('button') as HTMLButtonElement).className
  unmount()
  return c
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('#819 受入条件（器の見た目の決まり）・#775 の1：状態の列（visual-design.md 5.3・5.4・VD-5-10、ui-writing.md 6.5）', () => {
  it('#819-AC1・#775-1：受付の状態は共通部品の状態のラベル（plain）、取消の行は「取消」（voided）で出す。状態ごとに別の種類を使わない', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { status: 'accepted' }),
              row(taro2, { encounterId: 'e-2', status: 'examination_finished' }),
              row(hanako, { encounterId: 'e-3', status: 'cancelled' }),
              row(jiro, { encounterId: 'e-4', status: 'awaiting_billing' }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    const rows = bodyRows()
    const label = (r: HTMLElement) => cell(r, STATUS).querySelector('[data-state]') as HTMLElement | null
    expect(label(rows[0])?.getAttribute('data-state')).toBe('plain')
    expect(label(rows[0])?.textContent).toBe('受付済み')
    expect(label(rows[1])?.getAttribute('data-state')).toBe('plain')
    expect(label(rows[1])?.textContent).toBe('診察終了')
    expect(label(rows[3])?.getAttribute('data-state')).toBe('plain')
    expect(label(rows[2])?.getAttribute('data-state')).toBe('voided')
    expect(label(rows[2])?.textContent).toBe('取消')
  })

  it('#775-1・VD-5-10：2段目の印は共通部品の印で、要対応：記録はすべて取消 → 本日の検査あり → 資格確認 → 保険 の順に並ぶ。形は 5.4節の表のとおり', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { status: 'examination_finished', recordsAllVoided: true, labDueCount: 2, eligibility: 'not_verified', insuranceSelected: false }),
              row(taro2, { encounterId: 'e-2', labDueCount: 1, eligibility: 'none', insuranceSelected: true }),
              row(hanako, { encounterId: 'e-3', eligibility: 'incomplete', insuranceSelected: true }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    const rows = bodyRows()
    const marks = (r: HTMLElement) => Array.from(cell(r, STATUS).querySelectorAll('[data-mark]')).map((m) => [m.textContent, m.getAttribute('data-mark')])

    expect(marks(rows[0])).toEqual([
      ['要対応：記録はすべて取消', 'caution'],
      ['本日の検査あり', 'neutral'],
      ['資格確認：確認できなかった', 'caution'],
      ['保険：未選択', 'neutral'],
    ])
    expect(marks(rows[1])).toEqual([
      ['本日の検査あり', 'neutral'],
      ['資格確認：未記録', 'neutral'],
    ])
    // 一覧の行の中だけの短い言葉（ui-writing.md 6.5 の表。UW-6-1〜6-4）。形は 1px の枠のまま（neutral）。
    expect(marks(rows[2])).toEqual([['資格確認：一部未確認', 'neutral']])
    expect(cell(rows[2], STATUS).textContent).not.toContain('確認が済んでいない保険がある')
  })

  it('#775-1・5.4節：「資格確認：確認済み」は枠なしの控えめな文字（Mark に足す種類）。caution・neutral・identity・allergy の形にしない', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro, { eligibility: 'verified', insuranceSelected: true })]))] })
    renderWorkspace()
    await openReception()
    const verified = within(cell(bodyRows()[0], STATUS)).getByText('資格確認：確認済み')
    // 種類の名前は実装で決める（画面の設計の表）。共通部品の印であることと、既にある4つの形でないことだけを確かめる。
    const kind = verified.closest('[data-mark]')?.getAttribute('data-mark')
    expect(kind).toBeTruthy()
    expect(['caution', 'neutral', 'identity', 'allergy']).not.toContain(kind)
  })

  // 臨床安全の実装前の確かめ（PR #844）の必須1。取消でない行の値の分かれ目は、verified・none・not_verified・incomplete と null の5つ。
  // null になるのは、応答の eligibility が null のとき、欠けているとき、知らない値のとき（parseEligibility が null にする）。
  // null を verified として扱う（既定値に verified を置く、null を判定から外す）と、確かめていない・読めていない受付に「確認済み」が出る（HZ-146 の (ii)、UI-6-10）。
  it('#819 画面の設計の PM の回答1・UI-6-10・HZ-146：資格確認が読めていない行（eligibility が null・欠けている・知らない値）には「資格確認：」の印を出さず、「確認済み」の行と見分けられる', async () => {
    const missing: Record<string, unknown> = { ...row(hanako, { encounterId: 'e-3', insuranceSelected: true }) }
    delete missing.eligibility
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { eligibility: 'verified', insuranceSelected: true }),
              row(taro2, { encounterId: 'e-2', eligibility: null, insuranceSelected: true }),
              missing,
              row(hanako2, { encounterId: 'e-4', eligibility: 'verified_by_future_rule', insuranceSelected: true }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    const rows = bodyRows()
    expect(rows).toHaveLength(4)
    const verifiedCell = cell(rows[0] as HTMLElement, STATUS)
    expect(within(verifiedCell).getByText('資格確認：確認済み')).toBeTruthy()
    const unread: [number, string][] = [
      [1, 'eligibility が null'],
      [2, 'eligibility が欠けている'],
      [3, 'eligibility が知らない値'],
    ]
    for (const [i, why] of unread) {
      const c = cell(rows[i] as HTMLElement, STATUS)
      const text = c.textContent ?? ''
      expect(text, why).not.toContain('資格確認：')
      expect(text, why).not.toContain('確認済み')
      for (const m of Array.from(c.querySelectorAll('[data-mark]'))) expect(m.textContent ?? '', why).not.toMatch(/^資格確認：/)
      // 状態（受付済み）と保険の選択は「確認済み」の行と同じなので、状態の列の中身が同じなら見分けがついていない
      expect(text, why).not.toBe(verifiedCell.textContent)
      expect(c.innerHTML, why).not.toBe(verifiedCell.innerHTML)
    }
  })

  it('取消の行は、資格確認が verified でも null でも印を出さない（取消の行に「資格確認：確認済み」を出さない）', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { status: 'cancelled', eligibility: 'verified', insuranceSelected: true }),
              row(taro2, { encounterId: 'e-2', status: 'cancelled', eligibility: null, insuranceSelected: null }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    for (const r of bodyRows()) {
      expect(cell(r, STATUS).querySelectorAll('[data-mark]')).toHaveLength(0)
      expect(cell(r, STATUS).textContent).toBe('取消')
    }
  })

  it('VD-5-10・HZ-001：取り違えの印（同じ読みの患者あり・同一人物の疑い）がある行に、アレルギーの形（allergy）の印を置かない。画面の CSS の枠の印（attention-mark・lab-due-mark）を使わない', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { status: 'examination_finished', recordsAllVoided: true, labDueCount: 1, eligibility: 'not_verified', insuranceSelected: false }),
              row(taro2, { encounterId: 'e-2', hasActiveIdentityLink: true, labDueCount: 1, eligibility: 'incomplete', insuranceSelected: false }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    for (const r of bodyRows()) {
      expect(within(r).getByText(/同じ読みの患者あり/).getAttribute('data-mark')).toBe('identity')
      expect(r.querySelector('[data-mark="allergy"]')).toBeNull()
      // 画面ごとの枠の印を作らない（VD-5-10）。#819 の受入条件2（index.css から移す）の、受付一覧の行での確かめ。
      expect(r.querySelector('.attention-mark, .lab-due-mark, .row-marks-inline, .billing-attention')).toBeNull()
    }
    expect(within(bodyRows()[1]).getByText('同一人物の疑い').getAttribute('data-mark')).toBe('identity')
  })

  it('取消の行の状態の列には、2段目の印を出さない（今のまま。状態の判定を変えない）', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro, { status: 'cancelled', labDueCount: 3, eligibility: 'not_verified', insuranceSelected: false })]))] })
    renderWorkspace()
    await openReception()
    expect(cell(bodyRows()[0], STATUS).querySelectorAll('[data-mark]')).toHaveLength(0)
    expect(cell(bodyRows()[0], STATUS).textContent).toBe('取消')
  })

  it('#819 画面の設計④：会計連携の列の要対応の文は共通部品の注意の印（caution）、それ以外の文は印にしない', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { status: 'awaiting_billing', billing: { ...notSubmitted, status: 'unknown', needsInquiry: true } }),
              row(taro2, { encounterId: 'e-2', status: 'examination_finished' }),
              row(hanako, { encounterId: 'e-3', status: 'awaiting_billing', billing: { ...notSubmitted, status: 'accepted' } }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    const rows = bodyRows()
    expect(within(cell(rows[0], BILLING)).getByText('要対応：不明（照会が要る）').closest('[data-mark]')?.getAttribute('data-mark')).toBe('caution')
    expect(cell(rows[1], BILLING).textContent).toBe('未送信')
    expect(cell(rows[1], BILLING).querySelector('[data-mark]')).toBeNull()
    expect(cell(rows[2], BILLING).textContent).toBe('受理')
    expect(cell(rows[2], BILLING).querySelector('[data-mark]')).toBeNull()
  })

  it('#819 画面の設計④：一覧は決めた列と順（受付と待ち、生年月日と性別は1つの列。会計連携はその右。#1310）で、表の名前は読み上げで「本日の受付（受付時刻の早い順）。↑↓ で行を選び、Enter で開きます」', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro)]))] })
    renderWorkspace()
    await openReception()
    const table = screen.getByRole('table', { name: '本日の受付（受付時刻の早い順）。↑↓ で行を選び、Enter で開きます' })
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['受付・待ち', '患者ID', '氏名', 'カナ', '生年月日・性別', '会計連携', '診療科', '担当医', '来院', '状態'])
  })
})

describe('#819 患者の識別：選んだ行の帯（HZ-001・HZ-010・UI-3-10。画面の設計⑤・7節）', () => {
  it('#819-AC1 画面の設計⑤：帯の1段目に、選んだ行の患者ID・氏名（カナ）・生年月日（年齢）・受付時刻・診療科を出す。同じ読みの2人を生年月日でも見分けられる', async () => {
    fakeServer({
      lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', acceptedAt: '2026-12-15T00:31:00Z', department: { id: 'dep-3', code: '03', name: '糖尿病内科' } })]))],
    })
    renderWorkspace()
    await openReceptionAndPick()
    const text = () => band().textContent ?? ''
    expect(text()).toContain(`患者ID ${num7(taro)}`)
    expect(text()).toContain(`${taro.name}（${taro.nameKana}）`)
    expect(text()).toContain(birth(taro))
    expect(text()).toContain('09:02 受付')
    expect(text()).not.toContain(birth(taro2))

    fireEvent.keyDown(bodyRows()[0], { key: 'ArrowDown' })
    expect(text()).toContain(`患者ID ${num7(taro2)}`)
    expect(text()).toContain(`${taro2.name}（${taro2.nameKana}）`)
    expect(text()).toContain(birth(taro2))
    expect(text()).toContain('09:31 受付')
    expect(text()).toContain('糖尿病内科')
    expect(text()).not.toContain(num7(taro))
    expect(text()).not.toContain(birth(taro))
  })

  it('#819 画面の設計2の②・4節（文は #545 の 14.3 で置き換え）：絞り込みで選んだ行が外れたら、帯は残して「選んだ受付は一覧にありません（絞り込みから外れました）。一覧の行を選んでください。」を出し、隠れた行の患者の操作ボタンを出さない', async () => {
    const rejected: BillingView = { ...notSubmitted, status: 'rejected', rejectionCategory: 'auth_failure' }
    fakeServer({ lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', status: 'awaiting_billing', billing: rejected })]))] })
    renderWorkspace(session(['clerk'], [...clerkPermissions, 'billing.operate.view']))
    await openReceptionAndPick()
    expect(band().textContent).toContain(num7(taro))

    fireEvent.change(screen.getByLabelText('会計連携で絞る'), { target: { value: 'rejected' } })
    await waitFor(() => expect(band().textContent).toContain('選んだ受付は一覧にありません（絞り込みから外れました）。一覧の行を選んでください。'))
    expect(band().textContent).not.toContain(num7(taro))
    expect(within(band()).queryAllByRole('button')).toHaveLength(0)
    expect(bodyRows()).toHaveLength(1)
    expect(bodyRows()[0].getAttribute('aria-label')).toContain(num7(taro2))
    // 絞り込み中の文と［絞り込みを外す］（②の行）
    // 何で絞っているかは欄の値で読む（#545 の 14.3。文に絞り込みの名前を入れない）
    expect(screen.getByText(/^絞り込み中\s1件／全 2件$/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '絞り込みを外す' })).toBeTruthy()
  })

  it('#819 画面の設計4節：本日の受付がないときは、空の文を出し、帯は「受付を選んでいません」の形で操作ボタンを出さない', async () => {
    fakeServer({ lists: [() => json(listBody([]))] })
    renderWorkspace()
    await openReception()
    expect(screen.getByText('本日（2026/12/15（火））の受付はまだありません。')).toBeTruthy()
    expect(band().textContent).toContain('受付を選んでいません。一覧の行を選んでください。')
    expect(within(band()).queryAllByRole('button')).toHaveLength(0)
  })

  it('#819 画面の設計4節：絞り込みで0件のときは「拒否の受付はありません（絞り込み中。全 N件）。」を出し、帯に患者を出さない', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2' })]))] })
    renderWorkspace()
    await openReception()
    fireEvent.change(screen.getByLabelText('会計連携で絞る'), { target: { value: 'rejected' } })
    expect(await screen.findByText('拒否の受付はありません（絞り込み中。全 2件）。')).toBeTruthy()
    expect(band().textContent).not.toContain(num7(taro))
    expect(band().textContent).not.toContain(num7(taro2))
    expect(within(band()).queryAllByRole('button')).toHaveLength(0)
  })

  it('HZ-010・7節：読み直しで行の並びが変わっても、選んだ受付（受付ID）の患者が帯に残り、Enter はその患者を開く（行の位置で持たない）', async () => {
    const first = [row(taro), row(taro2, { encounterId: 'e-2' }), row(hanako, { encounterId: 'e-3' })]
    // 読み直しの後：先頭に新しい受付が入り、並びがずれる（同じ位置には別の患者が来る）
    const second = [row(hanako2, { encounterId: 'e-0', acceptedAt: '2026-12-14T23:59:00Z' }), row(taro), row(hanako, { encounterId: 'e-3' }), row(taro2, { encounterId: 'e-2' })]
    const calls = fakeServer({ lists: [() => json(listBody(first)), () => json(listBody(second))] })
    renderWorkspace()
    await openReception()
    fireEvent.keyDown(bodyRows()[0], { key: 'ArrowDown' })
    expect(band().textContent).toContain(num7(taro2))

    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(bodyRows()).toHaveLength(4))
    await act(async () => {})
    expect(band().textContent).toContain(num7(taro2))
    expect(band().textContent).toContain(birth(taro2))
    expect(selectedRows()).toHaveLength(1)
    expect(selectedRows()[0].getAttribute('aria-label')).toContain(num7(taro2))
    // 2行目（読み直す前に選んでいた位置）には別の患者が来ているが、選ばれていない
    expect(bodyRows()[1].getAttribute('aria-selected')).not.toBe('true')

    fireEvent.keyDown(selectedRows()[0], { key: 'Enter' })
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${taro2.name}`) })
    expect(openedPatients(calls)).toEqual([taro2.patientId])
  })

  // 臨床安全の実装前の確かめ（PR #844）の推奨（関連する次の変更で）。行のふるまいを Table の口へ移すと外れやすい2つの経路。
  it('HZ-010・7節：ほかの行を選んでいるときにダブルクリックすると、選んでいた行ではなく、ダブルクリックした行の患者だけを開く', async () => {
    const calls = fakeServer({ lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2' }), row(hanako, { encounterId: 'e-3' })]))] })
    renderWorkspace()
    await openReceptionAndPick()
    expect(band().textContent).toContain(num7(taro))
    expect(selectedRows()[0]?.getAttribute('aria-label')).toContain(num7(taro))

    // 選んでいる行（先頭の太郎）を変えずに、3行目（花子）をダブルクリックする（先にクリックで選ばれることに頼らない）
    fireEvent.doubleClick(bodyRows()[2] as HTMLElement)
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${hanako.name}`) })
    expect(openedPatients(calls)).toEqual([hanako.patientId])
  })

  it('HZ-010・7節：読み直しで行の並びが変わった後に帯の［患者を開く］を押すと、選んだ受付（受付ID）の患者を開く（行の位置で持たない）', async () => {
    const first = [row(taro), row(taro2, { encounterId: 'e-2' }), row(hanako, { encounterId: 'e-3' })]
    const second = [row(hanako2, { encounterId: 'e-0', acceptedAt: '2026-12-14T23:59:00Z' }), row(taro), row(hanako, { encounterId: 'e-3' }), row(taro2, { encounterId: 'e-2' })]
    const calls = fakeServer({ lists: [() => json(listBody(first)), () => json(listBody(second))] })
    renderWorkspace(session(['clerk'], [...clerkPermissions, 'billing.operate.view']))
    await openReception()
    fireEvent.keyDown(bodyRows()[0] as HTMLElement, { key: 'ArrowDown' })
    expect(band().textContent).toContain(num7(taro2))

    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(bodyRows()).toHaveLength(4))
    await act(async () => {})
    expect(band().textContent).toContain(num7(taro2))

    fireEvent.click(within(band()).getByRole('button', { name: '患者を開く' }))
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${taro2.name}`) })
    expect(openedPatients(calls)).toEqual([taro2.patientId])
  })

  // 3.5節（design-and-verification.md）：患者の取り違えの防止を、操作の順番を乱数で入れ替えて確かめる。
  // 操作：↓・↑・行のクリック・［一覧を読み直す］（応答の並びを毎回入れ替える）。どの順でも、選んでいる行がちょうど1つで、
  // その行の患者と帯の患者（患者ID・氏名（カナ）・生年月日）が同じで、最後の Enter はその患者だけを開く（取消の行なら何も開かない）。
  for (const seed of [819, 7750, 20261215]) {
    it(`HZ-010・UI-3-10（順番を変えても成り立つ。種 ${seed}）：選んだ行・帯・Enter で開く患者が、どの操作の順でも同じ`, async () => {
      const rand = mulberry32(seed)
      const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)] as T
      const base = [
        row(taro),
        row(taro2, { encounterId: 'e-2', acceptedAt: '2026-12-15T00:10:00Z' }),
        row(hanako, { encounterId: 'e-3', acceptedAt: '2026-12-15T00:20:00Z', status: 'cancelled' }),
        row(hanako2, { encounterId: 'e-4', acceptedAt: '2026-12-15T00:30:00Z', hasActiveIdentityLink: true }),
        row(jiro, { encounterId: 'e-5', acceptedAt: '2026-12-15T00:40:00Z', status: 'in_examination' }),
      ]
      const shuffled = () => {
        const xs = [...base]
        for (let i = xs.length - 1; i > 0; i--) {
          const j = Math.floor(rand() * (i + 1))
          ;[xs[i], xs[j]] = [xs[j], xs[i]]
        }
        return xs
      }
      const calls = fakeServer({ lists: [() => json(listBody(base)), () => json(listBody(shuffled()))] })
      renderWorkspace()
      await openReceptionAndPick()

      const patientOf = (r: HTMLElement): Patient => {
        const label = r.getAttribute('aria-label') ?? ''
        const found = all.filter((p) => label.includes(num7(p)))
        expect(found, `行の読み上げの名前に患者IDが1人分だけある：${label}`).toHaveLength(1)
        return found[0] as Patient
      }
      const ops: string[] = []
      let expected = taro // 職員が先頭の行を選んだところから始める（#1363 で変えた。前は画面の側が選んでいた）
      for (let step = 0; step < 25; step++) {
        const op = pick(['down', 'up', 'click', 'reload'] as const)
        ops.push(op)
        const rows = bodyRows()
        const current = selectedRows()[0] as HTMLElement
        const index = rows.indexOf(current)
        if (op === 'down' || op === 'up') {
          fireEvent.keyDown(current, { key: op === 'down' ? 'ArrowDown' : 'ArrowUp' })
          expected = patientOf(rows[Math.max(0, Math.min(rows.length - 1, index + (op === 'down' ? 1 : -1)))] as HTMLElement)
        } else if (op === 'click') {
          const target = pick(rows)
          fireEvent.click(target)
          expected = patientOf(target)
        } else {
          fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
          await screen.findByText(/^\d\d:\d\d 時点の内容$/)
          await act(async () => {})
        }
        const where = `種 ${seed}、操作の列 ${ops.join(',')}`
        expect(selectedRows(), where).toHaveLength(1)
        expect(patientOf(selectedRows()[0] as HTMLElement), where).toBe(expected)
        const text = band().textContent ?? ''
        expect(text, where).toContain(`患者ID ${num7(expected)}`)
        expect(text, where).toContain(`${expected.name}（${expected.nameKana}）`)
        expect(text, where).toContain(birth(expected))
        for (const other of all.filter((p) => p !== expected)) expect(text, where).not.toContain(num7(other))
      }

      const before = calls.length
      fireEvent.keyDown(selectedRows()[0] as HTMLElement, { key: 'Enter' })
      const cancelledRow = expected === hanako
      if (!cancelledRow) await screen.findByRole('heading', { name: new RegExp(`基本情報：${expected.name}`) })
      else await act(async () => {})
      expect(openedPatients(calls.slice(before)), `種 ${seed}、操作の列 ${ops.join(',')}`).toEqual(cancelledRow ? [] : [expected.patientId])
    })
  }
})

describe('#819 選んだ行の帯のボタン（5.3「既定のものだけ形を変える」・VD-5-8・P-11。#775 の3）', () => {
  const doctorPerms = ['patient.basic.read', 'appointment.manage.view', 'record.physician.write', 'billing.operate.view']
  const nursePerms = ['patient.basic.read', 'appointment.manage.view', 'preinterview.record', 'billing.operate.view']
  const clerkPerms = [...clerkPermissions, 'billing.operate.view']
  const cases: { who: string; s: Session; order: string[] }[] = [
    { who: '医師', s: session(['physician'], doctorPerms), order: ['診察画面を開く', '会計連携を開く', '患者を開く'] },
    { who: '看護師', s: session(['nurse'], nursePerms), order: ['予診を開く', '会計連携を開く', '患者を開く'] },
    { who: '医事職員', s: session(['clerk'], clerkPerms), order: ['会計連携を開く', '患者を開く', '保険と資格確認', '次の予約を取る', '受付を取り消す'] },
  ]
  for (const c of cases) {
    it(`#819 画面の設計⑤（${c.who}）：ボタンの並びは固定の順で、先頭（Enter の既定の操作）だけが主な操作の形。主な操作の形は画面に1つ`, async () => {
      fakeServer({ lists: [() => json(listBody([row(taro)]))] })
      renderWorkspace(c.s)
      await openReceptionAndPick()
      const buttons = within(band()).getAllByRole('button')
      expect(buttons.map((b) => b.textContent)).toEqual(c.order)
      const primary = buttonClass('primary')
      expect(buttons[0]?.className).toBe(primary)
      for (const b of buttons.slice(1)) expect(b.className).not.toBe(primary)
      // 1画面に1つ（VD-2-1）：見出しの行の［受付を作る（患者を探す）］・［一覧を読み直す］は主な操作の形にしない
      const everyPrimary = screen.getAllByRole('button').filter((b) => b.className === primary)
      expect(everyPrimary).toHaveLength(1)
    })
  }

  it('#819 画面の設計⑤・VD-4-2：［受付を取り消す］は重い操作の形（共通部品 heavy）で、今の button.danger を使わない', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro)]))] })
    renderWorkspace()
    await openReceptionAndPick()
    const cancel = within(band()).getByRole('button', { name: '受付を取り消す' })
    expect(cancel.className).toBe(buttonClass('heavy'))
    expect(cancel.classList.contains('danger')).toBe(false)
  })

  it('#775-3・VD-5-8：取り消せない理由は帯の中に文字で出すが、ボタンの名前には含めない（ボタンと同じ並びで押し縮めない）', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro, { status: 'settled' })]))] })
    renderWorkspace()
    await openReceptionAndPick()
    const cancel = within(band()).getByRole('button', { name: '受付を取り消す' }) as HTMLButtonElement
    expect(cancel.disabled).toBe(true)
    const hint = within(band()).getByText('会計済みのため、ここでは取り消せません（レセコンの側で確かめてください）')
    expect(cancel.contains(hint)).toBe(false)
    // 理由の文はボタンの並びの次の行に置く（画面の設計⑤の3段目）：帯の先頭のボタンと最後のボタンをともに含むいちばん内側の要素（ボタンの並び）の中に、理由の文を入れない
    const buttons = within(band()).getAllByRole('button')
    const buttonRow = commonAncestor(buttons[0] as HTMLElement, buttons[buttons.length - 1] as HTMLElement)
    expect(buttonRow.contains(hint)).toBe(false)
    expect(band().contains(hint)).toBe(true)
  })

  it('二度押し・読み直し中：［一覧を読み直す］の間は帯のボタンと［一覧を読み直す］を押せず、行の Enter でも開かない', async () => {
    let release: (() => void) | null = null
    const calls = fakeServer({
      lists: [
        () => json(listBody([row(taro)])),
        () =>
          new Promise<Response>((resolve) => {
            release = () => resolve(json(listBody([row(taro)])))
          }),
      ],
    })
    renderWorkspace(session(['clerk'], [...clerkPermissions, 'billing.operate.view']))
    await openReceptionAndPick()
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await screen.findByText('読み込んでいます…')
    // 読み込み中の［一覧を読み直す］は disabled でなく aria-disabled で押せない形にし、フォーカスを残す（#545 の 14.5）。押しても読み直さない
    const reloadButton = screen.getByRole('button', { name: '一覧を読み直す' })
    expect(reloadButton.getAttribute('aria-disabled')).toBe('true')
    for (const b of within(band()).getAllByRole('button')) expect((b as HTMLButtonElement).disabled, b.textContent ?? '').toBe(true)
    const before = calls.length
    fireEvent.click(reloadButton)
    await act(async () => {})
    expect(calls.slice(before).filter((c) => c.url === '/api/encounters')).toEqual([])
    fireEvent.keyDown(bodyRows()[0], { key: 'Enter' })
    fireEvent.doubleClick(bodyRows()[0])
    await act(async () => {})
    expect(calls.slice(before).filter((c) => c.url.startsWith('/api/patients/p-'))).toEqual([])
    await act(async () => {
      release?.()
    })
    await screen.findByText(/^\d\d:\d\d 時点の内容$/)
  })
})

describe('#819 状態ごとの表示と失敗したときの扱い（画面の設計4節。振る舞いは変えない）', () => {
  it('初めの読み込みの間は「本日の受付を読み込んでいます…」を出し、選んだ行の帯（前の内容がない）を出さない', async () => {
    fakeServer({ lists: [() => new Promise<Response>(() => undefined)] })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
    expect(await screen.findByText('本日の受付を読み込んでいます…')).toBeTruthy()
    expect(screen.queryByRole('region', { name: '選んだ行の操作' })).toBeNull()
  })

  it('UI-6-10：初めの読み込みに失敗したら誤りの知らせを出し、「受付はまだありません」と出さない。帯に患者を出さない', async () => {
    fakeServer({ lists: [() => Promise.reject(new TypeError('offline'))] })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
    expect((await screen.findByRole('alert')).textContent).toContain('受付一覧を読み込めませんでした。通信を確かめて')
    expect(screen.queryByText(/受付はまだありません/)).toBeNull()
    expect(screen.queryByRole('row', { name: /患者ID/ })).toBeNull()
  })

  it('読み直しに失敗したら、前の一覧と選んだ行の帯（同じ患者）を残し、時点の欄に「（読み直しに失敗）」と出す', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2' })])), () => json({}, 500)] })
    renderWorkspace()
    await openReception()
    fireEvent.keyDown(bodyRows()[0], { key: 'ArrowDown' })
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect((await screen.findByRole('alert')).textContent).toContain('受付一覧を読み込めませんでした。')
    expect(screen.getByText('10:42 時点の内容（読み直しに失敗）')).toBeTruthy()
    expect(bodyRows()).toHaveLength(2)
    expect(band().textContent).toContain(num7(taro2))
    expect(band().textContent).toContain(birth(taro2))
  })

  it('権限なし：一覧の読み込みが 403 なら、権限の文を出し、一覧と帯に患者を出さない', async () => {
    fakeServer({ lists: [() => problem(403, 'forbidden')] })
    renderWorkspace()
    fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
    expect(await screen.findByText(/この画面を使う権限がありません/)).toBeTruthy()
    expect(screen.queryByRole('row', { name: /患者ID/ })).toBeNull()
  })

  it('REQ-103-5・HZ-109：取り消した後は一覧を読み直し、完了の知らせ（一覧の外）を出し、取り消した受付の行にフォーカスと帯が戻る（並びが変わっても）', async () => {
    const first = [row(taro), row(taro2, { encounterId: 'e-2' }), row(hanako, { encounterId: 'e-3' })]
    const after = [row(hanako, { encounterId: 'e-3' }), row(taro2, { encounterId: 'e-2', status: 'cancelled' }), row(taro)]
    const calls = fakeServer({ lists: [() => json(listBody(first)), () => json(listBody(after))] })
    renderWorkspace()
    await openReception()
    fireEvent.keyDown(bodyRows()[0], { key: 'ArrowDown' })
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    // 確かめの窓の中身は変えない：対象の患者の識別情報が出る
    expect(dialog.textContent).toContain(num7(taro2))
    expect(dialog.textContent).toContain(birth(taro2))
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '試験の理由：患者の取り違え' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))

    const done = await screen.findByText(/受付を取り消しました：/)
    expect(done.textContent).toContain(`患者ID ${num7(taro2)}`)
    // 知らせは一覧の区画の外（③）に出す。一覧の表の中に入れない
    expect(screen.getByRole('table', { name: /本日の受付/ }).contains(done)).toBe(false)
    await waitFor(() => expect(selectedRows()[0]?.getAttribute('aria-label')).toContain(num7(taro2)))
    expect(document.activeElement).toBe(selectedRows()[0])
    expect(band().textContent).toContain(num7(taro2))
    expect(band().textContent).toContain('取り消した受付です。この行に操作はありません。')
    expect(calls.filter((c) => c.url.endsWith('/cancel'))).toEqual([{ method: 'POST', url: '/api/encounters/e-2/cancel', body: { patientId: taro2.patientId, reason: '試験の理由：患者の取り違え' } }])
  })

  it('#1363・HZ-015：取り消した後の読み直しを待つ間に職員が別の行を選んだら、応答が届いても、取り消した受付の行へ選びもフォーカスも戻さない', async () => {
    const first = [row(taro), row(taro2, { encounterId: 'e-2' }), row(hanako, { encounterId: 'e-3' })]
    const after = [row(taro), row(taro2, { encounterId: 'e-2', status: 'cancelled' }), row(hanako, { encounterId: 'e-3' })]
    let release: (() => void) | undefined
    fakeServer({ lists: [() => json(listBody(first)), () => new Promise<Response>((resolve) => { release = () => resolve(json(listBody(after))) })] })
    renderWorkspace()
    await openReception()
    fireEvent.click(bodyRows()[1])
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '試験の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(release).toBeDefined())

    fireEvent.click(bodyRows()[2])
    bodyRows()[2].focus()
    await act(async () => release?.())
    await waitFor(() => expect(bodyRows()[1].textContent).toContain('取消'))
    expect(selectedRows().map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringContaining(num7(hanako))])
    expect(band().textContent).toContain(num7(hanako))
    expect(document.activeElement).toBe(bodyRows()[2])
  })

  it('同時に別の人が変えた：取消の 409 record-context-mismatch は窓の中に文を出し、閉じたら一覧を読み直す（窓の中身は変えない）', async () => {
    const calls = fakeServer({ lists: [() => json(listBody([row(taro)]))], cancels: [() => problem(409, 'record-context-mismatch')] })
    renderWorkspace()
    await openReceptionAndPick()
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '試験の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    expect(await within(dialog).findByText('一覧の内容が古くなっています。一覧を読み直してから、もう一度選んでください。')).toBeTruthy()
    const before = calls.filter((c) => c.url === '/api/encounters' && c.method === 'GET').length
    fireEvent.click(within(dialog).getByRole('button', { name: '閉じる' }))
    await waitFor(() => expect(calls.filter((c) => c.url === '/api/encounters' && c.method === 'GET').length).toBe(before + 1))
  })
})

/** 患者の基本情報を読んだ（患者を開いた）要求の患者ID（読んだ順。重ねて読んだものは1つにまとめる）。 */
function openedPatients(calls: readonly Call[]): string[] {
  const ids = calls.filter((c) => c.method === 'GET').flatMap((c) => /^\/api\/patients\/(p-\d+)(\?|$)/.exec(c.url)?.slice(1, 2) ?? [])
  return ids.filter((id, i) => ids.indexOf(id) === i)
}

/** a と b をともに含む、いちばん内側の要素。 */
function commonAncestor(a: HTMLElement, b: HTMLElement): HTMLElement {
  let n: HTMLElement | null = a
  while (n !== null && !n.contains(b)) n = n.parentElement
  if (n === null) throw new Error('共通の祖先がありません')
  return n
}

describe('#545 14.3・14.4（PR #924 の画面の確認の M5・M6・M8）：選んだ行の帯の性別、選んだ行が絞り込みで隠れたとき、［絞り込みを外す］の後のフォーカス', () => {
  const twoRows = () => [row(taro), row(hanako, { encounterId: 'e-3', status: 'examination_finished', acceptedAt: '2026-12-15T00:31:00Z' })]

  it('M6・HZ-001：選んだ行の帯の識別の文に、生年月日（年齢）の後へ性別を入れる（性別の列が状態の列に覆われても帯で読める）', async () => {
    fakeServer({ lists: [() => json(listBody(twoRows()))] })
    renderWorkspace()
    await openReceptionAndPick()
    await waitFor(() => expect(band().textContent).toContain(num7(taro)))
    expect(band().textContent).toContain(`${birth(taro)}　男　09:02 受付`)
    fireEvent.click(bodyRows()[1])
    await waitFor(() => expect(band().textContent).toContain(num7(hanako)))
    expect(band().textContent).toContain(`${birth(hanako)}　女　09:31 受付`)
  })

  it('M8・HZ-010：選んだ受付が状態の絞り込みで隠れたら、帯に「選んだ受付は一覧にありません（絞り込みから外れました）。…」を出して操作を出さず、見えている別の行を自動で選ばない', async () => {
    fakeServer({ lists: [() => json(listBody(twoRows()))] })
    renderWorkspace()
    await openReceptionAndPick()
    await waitFor(() => expect(band().textContent).toContain(num7(taro)))
    fireEvent.click(within(screen.getByRole('group', { name: '状態で絞る' })).getByRole('button', { name: '診察終了' }))
    await waitFor(() => expect(band().textContent).toContain('選んだ受付は一覧にありません（絞り込みから外れました）。一覧の行を選んでください。'))
    expect(band().textContent).not.toContain(num7(taro))
    expect(band().textContent).not.toContain(num7(hanako))
    expect(bodyRows()).toHaveLength(1)
    expect(selectedRows()).toHaveLength(0)
    expect(within(band()).queryAllByRole('button')).toHaveLength(0)
  })

  it('M5・UI-7-6：［絞り込みを外す］を押すと、押したボタンは消え、フォーカスは body でなく状態の［すべて］に移る。帯は隠れたことの文を出し続けない', async () => {
    fakeServer({ lists: [() => json(listBody(twoRows()))] })
    renderWorkspace()
    await openReceptionAndPick()
    await waitFor(() => expect(band().textContent).toContain(num7(taro)))
    const statusGroup = screen.getByRole('group', { name: '状態で絞る' })
    fireEvent.click(within(statusGroup).getByRole('button', { name: '診察終了' }))
    const clear = await screen.findByRole('button', { name: '絞り込みを外す' })
    clear.focus()
    fireEvent.click(clear)
    await waitFor(() => expect(screen.queryByRole('button', { name: '絞り込みを外す' })).toBeNull())
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement).toBe(within(statusGroup).getByRole('button', { name: 'すべて' }))
    expect(within(statusGroup).getByRole('button', { name: 'すべて' }).getAttribute('aria-pressed')).toBe('true')
    expect(band().textContent).not.toContain('絞り込みから外れました')
    expect(bodyRows()).toHaveLength(2)
    // 絞り込みを外すと、職員が選んだ同じ受付が帯に戻る（別の受付を選ばない）
    expect(band().textContent).toContain(num7(taro))
  })
})

/** 種を固定した乱数（mulberry32）。依存部品を足さずに、同じ種で同じ列を作る。 */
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
