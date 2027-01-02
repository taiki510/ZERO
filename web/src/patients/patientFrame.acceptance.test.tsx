// #820（段2-2 患者の基本情報・登録・検索を器に載せ替える。リスクA：患者を見分ける表示＝検索・確かめ待ちの帯の中身と置き方、どの患者を受け付ける・開くかの操作）の
// 実装前の受入テスト。テスト担当が実装より先に、実装者とは独立に書いた。
// 照らしたもの：#820 の受入条件と【画面の設計】のコメント（2・5・6・7・9・10節）、docs/specs/ui-guidelines.md（UI-3-7・3-10・5-1・5-6・6-4・6-10・6-12・7-6）、
// docs/specs/patients-ui.md、docs/specs/appointments.md 13節、PR #1288 の申し送り。
// 試験の名前の頭の【回帰】は、載せ替えの前から通る試験（振る舞いを変えない約束の確かめ）。頭に付いていないものは、実装がないと落ちる。
// 見た目（px・隠れ・本物のフォーカス・同じ座標の2度押し）は jsdom では測れないので、web/e2e/patient-frame.e2e.ts に置いた。
// 設計に名前の書かれていない領域は、既存の一覧と同じ「選んだ行の操作」（帯）と、見出しの文字「本日 …」（札）で引く。
// 続けての押しの1秒は、既存の takesPress と同じく performance.now() で測る前提（時計を差し替える）。
// API の形は変えないチケットなので、今の形のまま返す。架空の患者だけを使う。
// 「画面の側から行を選ばない」（#1409）に合わせ、行が選ばれている前提の試験には職員が行を選ぶ操作を足した。【回帰】の印は書いた時点（載せ替えの前）を基準にしたもの。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { clerk as guideClerk, encounterDetail, encounterRow, fakeApi, guideRead, haruko, json, problem, setVersion } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'
import { Button } from '../ui'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

// 取り違えやすい組：同じ読みで氏名の1字と生年月日が違う2人（太郎・太朗）と、同じ読みで生年月日が1日違いの2人（花子・華子）。
const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' }
const hanako: Patient = { patientId: 'p-3', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const hanako2: Patient = { patientId: 'p-4', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-03', age: 36, sex: 'female' }
const jiro: Patient = { patientId: 'p-5', patientNumber: '12381', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1960-07-07', age: 66, sex: 'male' }
const all = [taro, taro2, hanako, hanako2, jiro]
const hasSameKana = (p: Patient) => all.some((o) => o !== p && o.nameKana === p.nameKana)

const num7 = (p: Patient) => p.patientNumber.padStart(7, '0')
const birth = (p: Patient) => `${p.birthDate.replaceAll('-', '/')}（満${p.age}歳）`
const sexText = (p: Patient) => (p.sex === 'male' ? '男' : '女')

const staff = { staffId: 's-1', displayName: '試験 事務' }
const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const department = { id: 'dep-1', code: '01', name: '内科' }
/** サーバーの今日は 2026/12/06（日）。試験を流す端末の日付と違う日にしておく。 */
const TODAY = '2026-12-06'

const identity = (p: Patient) => ({ ...p, hasSameKana: hasSameKana(p), hasActiveIdentityLink: false })
const detailOf = (p: Patient) => ({
  ...identity(p),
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

const appt = (p: Patient, over: Json = {}): Json => ({
  ...identity(p),
  appointmentId: `a-${p.patientId}`,
  serviceDate: TODAY,
  startTime: '10:00',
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

type Call = { method: string; url: string; body: Json | null }
type Reply = Response | Promise<Response>
type Server = {
  search?: (body: Json, n: number) => Reply | undefined
  /** 患者の予約（画面C）。 */
  ofPatient?: (patientId: string, n: number) => Reply | undefined
  /** 患者の今日の受付（#1302。答えなければ0件）。 */
  todayOf?: (patientId: string) => Reply | undefined
  /** 予約一覧。 */
  list?: (n: number) => Json[]
  post?: (url: string, body: Json | null) => Reply | undefined
  get?: (url: string) => Reply | undefined
}

function fakeServer(server: Server = {}): Call[] {
  const calls: Call[] = []
  let searches = 0
  let lists = 0
  let reads = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
      calls.push({ method, url, body })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/reception/options') return json({ departments: [department], physicians: [doctor] })
      if (url === '/api/patients/search') {
        const own = server.search?.(body ?? {}, searches++)
        if (own !== undefined) return own
        const b = body ?? {}
        const found = all.filter(
          (p) => (b.patientNumber === undefined || Number(b.patientNumber) === Number(p.patientNumber)) && (b.nameKanaPrefix === undefined || p.nameKana.replaceAll('　', '').startsWith(String(b.nameKanaPrefix).replace(/\s/g, ''))),
        )
        return json({ results: found.map(identity), truncated: false })
      }
      if (method === 'POST') return server.post?.(url, body) ?? new Response('', { status: 404 })
      const own = server.get?.(url)
      if (own !== undefined) return own
      if (url.startsWith('/api/appointments')) return json({ serverToday: TODAY, serverNow: '2026-12-06T01:42:00Z', date: TODAY, overdueCount: 0, mismatchCount: 0, items: server.list?.(lists++) ?? [] })
      const today = /^\/api\/patients\/(p-\d)\/encounters\/today(\?|$)/.exec(url)?.[1]
      if (today !== undefined) return server.todayOf?.(today) ?? json({ patientId: today, serviceDate: TODAY, items: [] })
      const m = /^\/api\/patients\/(p-\d)(\/appointments)?(\?|$)/.exec(url)
      const p = all.find((x) => x.patientId === m?.[1])
      if (p === undefined || m === null) return new Response('', { status: 404 })
      if (m[2] !== undefined) return server.ofPatient?.(p.patientId, reads++) ?? json({ serverToday: TODAY, items: [] })
      return json(detailOf(p))
    }),
  )
  return calls
}

const permissions = [
  'patient.basic.read',
  'patient.register',
  'patient.register.view',
  'patient.duplicate_flag',
  'patient.duplicate_flag.view',
  'appointment.manage',
  'appointment.manage.view',
]
const session: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions, idleTimeoutSeconds: 600, environment: null }
const renderWorkspace = (p: readonly string[] = permissions) =>
  render(<Workspace session={{ ...session, permissions: [...p] }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

/** 空白を除いた文字（全角・半角の空白、改行、要素の区切り方に寄らずに照らす）。 */
const flat = (e: Element | null) => (e?.textContent ?? '').replace(/\s/g, '')
const noSpace = (s: string) => s.replace(/\s/g, '')

const nav = (name: RegExp | string) => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name }))
const main = () => screen.getByRole('main')
const queryBand = () => screen.queryByRole('region', { name: '選んだ行の操作' })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
/** 2件以上の結果で、どの行も選んでいない間に帯の場所に出る文（#1409）。 */
const notChosen = () => screen.queryByText('患者を選んでいません。一覧の行を選んでください。')
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const todayCard = () => screen.getByRole('region', { name: /^本日/ })
const bookingCard = () => screen.getByRole('region', { name: '予約' })
const row = (p: Patient) => screen.getByRole('row', { name: new RegExp(num7(p)) })
const opened = (p: Patient) => screen.findByRole('heading', { level: 1, name: new RegExp(`基本情報：${p.name}`) })
const posts = (calls: readonly Call[], url: string) => calls.filter((c) => c.method === 'POST' && c.url === url)

/** 押す（本物のブラウザと同じく、押したボタンにフォーカスを置いてから。detail 1・2 はマウスの1・2回目、0 はキーボード）。 */
function press(b: HTMLElement, detail = 1) {
  b.focus()
  fireEvent.click(b, { detail })
}

function buttonClass(variant: 'primary' | 'normal' | 'heavy' | 'quiet'): string {
  const { container, unmount } = render(<Button variant={variant}>見本</Button>)
  const c = (container.querySelector('button') as HTMLButtonElement).className
  unmount()
  return c
}

/** 患者の基本情報を読んだ（患者を開いた）要求の患者ID（読んだ順。同じ患者は1つ）。 */
function openedPatients(calls: readonly Call[]): string[] {
  const ids = calls.filter((c) => c.method === 'GET').flatMap((c) => /^\/api\/patients\/(p-\d+)(\?|$)/.exec(c.url)?.slice(1, 2) ?? [])
  return ids.filter((id, i) => ids.indexOf(id) === i)
}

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

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  let reject: (e: unknown) => void = () => undefined
  const promise = new Promise<T>((a, b) => {
    resolve = a
    reject = b
  })
  return { promise, resolve, reject }
}

/** performance.now() を止めた時計にする（続けての押しの1秒を、混んだ CI でも同じ長さで測る）。 */
function stopClock() {
  const clock = { now: 100_000 }
  vi.spyOn(performance, 'now').mockImplementation(() => clock.now)
  return clock
}

const settle = () => act(async () => {})

function askKana(kana: string) {
  fireEvent.change(screen.getByLabelText('カナ（先頭から）'), { target: { value: kana } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
}

async function searchKana(kana: string) {
  nav(/患者を探す/)
  askKana(kana)
  await screen.findByRole('table')
  await settle()
}

/** 患者を開く（患者IDで探して Enter。載せ替えの前後で変わらない道）。 */
async function openPatient(p: Patient) {
  nav(/患者を探す/)
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: p.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(num7(p)) }), { key: 'Enter' })
  await opened(p)
  await settle()
}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

/** 帯や札に、その患者の識別だけが出ている（ほかの患者の患者ID・生年月日がない）。 */
function onlyThisPatient(area: Element, p: Patient) {
  const text = flat(area)
  for (const value of [num7(p), p.name, p.nameKana, birth(p), sexText(p)]) expect(text).toContain(noSpace(value))
  for (const o of all.filter((x) => x !== p)) {
    expect(text).not.toContain(num7(o))
    expect(text).not.toContain(noSpace(birth(o)))
  }
}

// ───────────────────────── A：患者を探す（画面の設計5節。HZ-001） ─────────────────────────

describe('#820 A 患者を探す：選んだ行の帯と、開く患者（画面の設計5節。HZ-001・UI-3-10）', () => {
  it('HZ-001：同じ読みの2人で2行目を選ぶと、帯に2行目の患者の患者ID・氏名・カナ・生年月日（年齢）・性別・同じ読みの印だけが出て、帯の［患者を開く］は2行目の患者だけを開く', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await searchKana('シケンタロウ')
    // 探しただけでは、同じ読みのどちらも選ばれていない（#1409）
    expect(queryBand()).toBeNull()
    expect(notChosen()).toBeTruthy()
    fireEvent.click(row(taro))
    onlyThisPatient(band(), taro)
    fireEvent.click(row(taro2))
    onlyThisPatient(band(), taro2)
    expect(Array.from(band().querySelectorAll('[data-mark="identity"]')).map((m) => m.textContent)).toEqual(['同じ読みの患者あり'])
    expect(row(taro2).getAttribute('aria-selected')).toBe('true')
    expect(row(taro).getAttribute('aria-selected')).not.toBe('true')

    press(within(band()).getByRole('button', { name: '患者を開く' }))
    await opened(taro2)
    expect(openedPatients(calls)).toEqual([taro2.patientId])
    onlyThisPatient(banner(), taro2)
  })

  it('HZ-001：行ごとの［開く］を置かず、開くボタンは帯の［患者を開く］（primary）だけにする', async () => {
    fakeServer()
    renderWorkspace()
    await searchKana('シケンタロウ')
    expect(within(screen.getByRole('table')).queryAllByRole('button')).toHaveLength(0)
    expect(screen.queryAllByRole('button', { name: /開く$/ })).toHaveLength(0) // 選ぶまでは、開くボタンがどこにもない（#1409）
    fireEvent.click(row(taro))
    expect(within(screen.getByRole('table')).queryAllByRole('button')).toHaveLength(0)
    expect(screen.getAllByRole('button', { name: '患者を開く' })).toHaveLength(1)
    expect(within(band()).getByRole('button', { name: '患者を開く' }).className).toBe(buttonClass('primary'))
  })

  it('【回帰】HZ-001：↓で2行目へ移って Enter、選んでいない行のダブルクリックは、その行の患者だけを開く', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await searchKana('シケンタロウ')
    fireEvent.keyDown(row(taro), { key: 'ArrowDown' })
    fireEvent.keyDown(document.activeElement as HTMLElement, { key: 'Enter' })
    await opened(taro2)
    expect(openedPatients(calls)).toEqual([taro2.patientId])

    await searchKana('シケン')
    fireEvent.doubleClick(row(hanako2))
    await opened(hanako2)
    expect(openedPatients(calls)).toEqual([taro2.patientId, hanako2.patientId])
  })

  it('UI-6-10・HZ-001：探す前・探している間・0件・失敗では帯を出さず、前の結果の患者を開けるままにしない', async () => {
    const slow = deferred<Response>()
    fakeServer({ search: (_b, n) => (n === 1 ? slow.promise : n === 2 ? json({}, 500) : undefined) })
    renderWorkspace()
    /** 帯そのものがない（患者も、「選んでいません」の文も出ない）。 */
    const noBand = () => {
      expect(queryBand()).toBeNull()
      expect(notChosen()).toBeNull()
    }
    nav(/患者を探す/)
    noBand()
    askKana('シケンタロウ')
    fireEvent.click(await screen.findByRole('row', { name: new RegExp(num7(taro)) }))
    expect(band().textContent).toContain(num7(taro))
    askKana('シケンハナコ')
    await screen.findByText('探しています…')
    noBand()
    await act(async () => slow.resolve(json({ results: [], truncated: false })))
    expect(await screen.findByText(/条件に合う患者はいません/)).toBeTruthy()
    noBand()
    askKana('シケンジロウ')
    expect(await screen.findByText(/探せませんでした/)).toBeTruthy()
    noBand()
  })

  it('UI-6-12・HZ-001：続けて探し、先に頼んだ検索の応答が後から届いても捨てる。帯と開く患者は後に頼んだ検索のまま', async () => {
    const slow = deferred<Response>()
    const calls = fakeServer({ search: (_b, n) => (n === 0 ? slow.promise : undefined) })
    renderWorkspace()
    nav(/患者を探す/)
    askKana('シケンタロウ')
    askKana('シケンジロウ')
    await screen.findByRole('row', { name: new RegExp(num7(jiro)) })
    await act(async () => slow.resolve(json({ results: [identity(taro2)], truncated: false })))
    await settle()
    expect(screen.queryByRole('row', { name: new RegExp(num7(taro2)) })).toBeNull()
    onlyThisPatient(band(), jiro)
    press(within(band()).getByRole('button', { name: '患者を開く' }))
    await opened(jiro)
    expect(openedPatients(calls)).toEqual([jiro.patientId])
  })

  it('UI-6-4：誤りは、それぞれの欄に結び付けて出し（aria-describedby）、要求を送らない。条件が1つもないときの文も出す', async () => {
    const calls = fakeServer()
    renderWorkspace()
    nav(/患者を探す/)
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    expect(screen.getByText('条件を1つ以上入れてください')).toBeTruthy()
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: 'あ' } })
    fireEvent.change(screen.getByLabelText('生年月日'), { target: { value: '19801332' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    const described = (label: string) =>
      (screen.getByLabelText(label).getAttribute('aria-describedby') ?? '')
        .split(' ')
        .map((id) => document.getElementById(id)?.textContent ?? '')
        .join('')
    expect(described('患者ID')).toContain('患者IDは数字で入れてください')
    expect(described('患者ID')).not.toContain('生年月日は')
    expect(described('生年月日')).toContain('生年月日は 19800101 か 1980/01/01 の形で入れてください')
    expect(posts(calls, '/api/patients/search')).toHaveLength(0)
  })

  for (const seed of [820, 1288, 77]) {
    it(`HZ-001・UI-3-10（順番を変えても成り立つ。種 ${seed}）：行を選ぶ・↑↓・探し直すをどの順でしても、選んだ行と帯の患者が同じで、開くのはその患者だけ（探し直した後は、1件ならその患者、2件以上なら誰も選ばれない。#1409）`, async () => {
      const rand = mulberry32(seed)
      const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)] as T
      const calls = fakeServer()
      renderWorkspace()
      await searchKana('シケン')
      const selected = () => all.filter((p) => screen.queryAllByRole('row').some((r) => r.getAttribute('aria-selected') === 'true' && r.textContent?.includes(num7(p))))
      /** 選んだ行と帯が、選ばれているはずの患者だけのもの。誰も選ばれていないはずなら、選んだ行も帯の患者もない。 */
      const check = (expected: Patient | null, where: string) => {
        expect(selected(), where).toEqual(expected === null ? [] : [expected])
        if (expected !== null) return onlyThisPatient(band(), expected)
        expect(queryBand(), where).toBeNull()
        expect(notChosen(), where).toBeTruthy()
      }
      let expected: Patient | null = null
      check(expected, '探した直後')
      const done: Record<string, number> = { click: 0, down: 0, up: 0, search: 0, 探して1件: 0, 探して2件以上: 0 }
      const ops: string[] = []
      // 4つの操作を必ず1回は通るよう、初めの4手は決めておき、残りを乱数で選ぶ。5手目までの探し直しは、1件と2件以上の両方を通るよう決めておく。
      const names = ['click', 'down', 'up', 'search', 'search']
      for (let i = 0; i < 24; i++) {
        const op = i < 5 ? (names[i] as string) : pick(names.slice(0, 4))
        const visible = all.filter((p) => screen.queryByRole('row', { name: new RegExp(num7(p)) }) !== null)
        if (op === 'click') {
          expected = pick(visible)
          fireEvent.click(row(expected))
        } else if (op === 'search') {
          askKana(i === 3 ? 'シケンジロウ' : i === 4 ? 'シケンタロウ' : pick(['シケン', 'シケンタロウ', 'シケンハナコ', 'シケンジロウ']))
          await waitFor(() => expect(screen.queryByText('探しています…')).toBeNull())
          await settle()
          const found = all.filter((p) => screen.queryByRole('row', { name: new RegExp(num7(p)) }) !== null)
          expected = found.length === 1 ? (found[0] as Patient) : null
          const kind = found.length === 1 ? '探して1件' : '探して2件以上'
          done[kind] = (done[kind] ?? 0) + 1
        } else {
          // 誰も選ばれていない間は、フォーカスのある一覧の区画で押す（↓なら先頭の行に入り、↑では何も選ばれない）
          const at = expected === null ? -1 : visible.indexOf(expected)
          fireEvent.keyDown(expected === null ? (document.activeElement as HTMLElement) : row(expected), { key: op === 'down' ? 'ArrowDown' : 'ArrowUp' })
          if (op === 'down') expected = visible[Math.min(visible.length - 1, at + 1)] as Patient
          else if (expected !== null) expected = visible[Math.max(0, at - 1)] as Patient
        }
        ops.push(op)
        done[op] = (done[op] ?? 0) + 1
        check(expected, ops.join('→'))
        expect(openedPatients(calls), ops.join('→')).toEqual([])
      }
      expect(Object.values(done).every((n) => n > 0), JSON.stringify(done)).toBe(true)
      if (expected === null) {
        expected = all.find((p) => screen.queryByRole('row', { name: new RegExp(num7(p)) }) !== null) as Patient
        fireEvent.click(row(expected))
        check(expected, ops.join('→'))
      }
      const target = expected
      press(within(band()).getByRole('button', { name: '患者を開く' }))
      await opened(target)
      expect(openedPatients(calls), ops.join('→')).toEqual([target.patientId])
      onlyThisPatient(banner(), target)
    })
  }
})

// ───────────────────────── C：「本日」の札（画面の設計2節。HZ-204） ─────────────────────────

const accept = 'この予約で受け付ける'
const revertAccept = '来院せずを戻して受け付ける'
const acceptButtons = () => screen.queryAllByRole('button', { name: /受け付ける$|^受付する$|^受付をもう1つ作る$/ })

describe('#820 C 患者の基本情報：「本日」の札（画面の設計2節。HZ-204・UI-5-7）', () => {
  /** 本日 09:00・11:00（予約済み）、取り消し、明日、過ぎた日。 */
  const today2 = [
    appt(jiro, { appointmentId: 'a-old', serviceDate: '2026-12-01', startTime: '08:10', overdue: true }),
    appt(jiro, { appointmentId: 'a-0900', startTime: '09:00' }),
    appt(jiro, { appointmentId: 'a-1100', startTime: '11:00', kind: 'test_only' }),
    appt(jiro, { appointmentId: 'a-1500', startTime: '15:00', status: 'cancelled', cancelReasonKind: 'clinic' }),
    appt(jiro, { appointmentId: 'a-next', serviceDate: '2026-12-07', startTime: '16:20' }),
  ]
  const of = (items: Json[]) => () => json({ serverToday: TODAY, items })

  it('HZ-204：札にはサーバーの今日の予約だけを時刻の順に出し（取り消しも含む）、見出しの日付もサーバーの今日にする', async () => {
    fakeServer({ ofPatient: of(today2) })
    renderWorkspace()
    await openPatient(jiro)
    await within(todayCard()).findByText(/09:00/)
    expect(flat(within(todayCard()).getByRole('heading', { name: /^本日/ }))).toContain('本日2026/12/06（日）')
    const text = flat(todayCard())
    const at = ['09:00', '11:00', '15:00'].map((t) => text.indexOf(t))
    expect(at.every((n) => n >= 0)).toBe(true)
    expect([...at].sort((a, b) => a - b)).toEqual(at)
    for (const t of ['08:10', '16:20']) expect(text).not.toContain(t)
    expect(text).toContain('取り消し')
  })

  it('HZ-204：受け付けられる予約が2件ならどちらも normal（どれも勧めない）。2件目を押すと札の中に 11:00 の受付の段だけが出て、送る患者と予約が押した行のものになる', async () => {
    const calls = fakeServer({ ofPatient: of(today2), post: (url) => (url === '/api/encounters' ? json({ encounterId: 'e-1', status: 'accepted' }, 201) : undefined) })
    renderWorkspace()
    await openPatient(jiro)
    const buttons = await within(todayCard()).findAllByRole('button', { name: accept })
    expect(buttons).toHaveLength(2)
    expect([...buttons, within(todayCard()).getByRole('button', { name: '受付する' })].map((b) => b.className)).toEqual(Array(3).fill(buttonClass('normal')))
    const line = within(todayCard()).getAllByRole('row').find((r) => r.textContent?.includes('11:00')) as HTMLElement
    press(within(line).getByRole('button', { name: accept }))

    const panel = await within(todayCard()).findByRole('region', { name: /^受付を作る（予約から）/ })
    onlyThisPatient(panel, jiro)
    expect(flat(panel)).toContain('11:00')
    // 開いている間は、表・［受付する］・行のボタンを出さない
    expect(within(todayCard()).queryAllByRole('table')).toHaveLength(0)
    expect(within(todayCard()).queryAllByRole('button', { name: accept })).toHaveLength(0)
    expect(screen.queryAllByRole('button', { name: '受付する' }).filter((b) => !panel.contains(b))).toHaveLength(0)

    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    press(within(panel).getByRole('button', { name: '受け付ける' }))
    const message = await within(todayCard()).findByText(/^受付しました：患者ID 0012381/)
    expect(posts(calls, '/api/encounters').map((c) => [c.body?.patientId, c.body?.appointmentId])).toEqual([[jiro.patientId, 'a-1100']])
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
    expect((document.activeElement as HTMLElement).contains(message)).toBe(true)
  })

  it('HZ-204：受け付けられる予約が1件ならその行だけ primary、0件なら［受付する］が primary', async () => {
    fakeServer({ ofPatient: (id) => json({ serverToday: TODAY, items: id === jiro.patientId ? [appt(jiro, { status: 'noshow' })] : [appt(hanako, { status: 'cancelled', cancelReasonKind: 'clinic' })] }) })
    renderWorkspace()
    await openPatient(jiro)
    expect((await within(todayCard()).findByRole('button', { name: revertAccept })).className).toBe(buttonClass('primary'))
    expect(within(todayCard()).getByRole('button', { name: '受付する' }).className).toBe(buttonClass('normal'))
    await openPatient(hanako)
    await within(todayCard()).findByText(/10:00/)
    expect(within(todayCard()).getByRole('button', { name: '受付する' }).className).toBe(buttonClass('primary'))
    expect(acceptButtons()).toHaveLength(1)
  })

  it('画面の設計3節：受け付けるボタンは「本日」の札だけに置き、「予約」の札で本日の予約を選んでも出さない（取り消しは残る）', async () => {
    fakeServer({ ofPatient: of([appt(jiro)]) })
    renderWorkspace()
    await openPatient(jiro)
    await within(todayCard()).findByRole('button', { name: accept })
    fireEvent.click(within(bookingCard()).getByRole('row', { name: /10:00/ }))
    expect(within(bookingCard()).getByRole('button', { name: '予約を取り消す' })).toBeTruthy()
    expect(within(bookingCard()).queryAllByRole('button', { name: /受け付ける/ })).toHaveLength(0)
  })

  it('UI-6-10：読み込み中・失敗・0件を別の文で出す。受付（#1302）も予約も読めない間は、日付を端末の日付で埋めない', async () => {
    const slow = deferred<Response>()
    const slowToday = deferred<Response>()
    fakeServer({ ofPatient: (id) => (id === jiro.patientId ? slow.promise : json({}, 500)), todayOf: (id) => (id === jiro.patientId ? slowToday.promise : json({}, 500)) })
    renderWorkspace()
    const none = '本日の予約はありません。'
    await openPatient(jiro)
    expect(within(todayCard()).queryByText(none)).toBeNull()
    expect(flat(within(todayCard()).getByRole('heading', { name: /^本日/ }))).toBe('本日')
    // 受付が決まるまで予約の部分を出さない（patient-today-encounters.md 9.3）。受付が読めて予約がまだの間は、今の読み込み中の文を出す
    await act(async () => slowToday.resolve(json({ patientId: jiro.patientId, serviceDate: TODAY, items: [] })))
    expect(within(todayCard()).getByText('本日の予約を読み込んでいます…')).toBeTruthy()
    expect(within(todayCard()).queryByText(none)).toBeNull()
    await act(async () => slow.resolve(json({ serverToday: TODAY, items: [] })))
    expect(await within(todayCard()).findByText(none)).toBeTruthy()

    await openPatient(hanako)
    await waitFor(() => expect(flat(todayCard())).toContain('この患者の本日の受付と予約を読み込めませんでした。受付が既にあるかどうかは分かっていません。受付一覧と予約一覧で確かめてから受け付けてください。'))
    expect(within(todayCard()).queryByText(none)).toBeNull()
    expect(flat(within(todayCard()).getByRole('heading', { name: /^本日/ }))).toBe('本日')
  })

  it('【回帰】権限がない：予約も受付も扱えない職員には札も受付のボタンも出さず、予約を読む要求も送らない', async () => {
    const calls = fakeServer()
    renderWorkspace(['patient.basic.read'])
    await openPatient(jiro)
    expect(screen.queryByRole('region', { name: /^本日/ })).toBeNull()
    expect(acceptButtons()).toHaveLength(0)
    expect(calls.filter((c) => c.url.includes('/appointments'))).toHaveLength(0)
  })

  const dietitian = ['patient.basic.read', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view']

  it('画面の設計2節・REQ-107：栄養指導の予約だけを見る職員（管理栄養士）には、0件のとき「本日の栄養指導の予約はありません。」と出し、「本日の予約はありません。」とは出さない。［受付する］もない', async () => {
    fakeServer()
    renderWorkspace(dietitian)
    await openPatient(jiro)
    expect(await within(todayCard()).findByText('本日の栄養指導の予約はありません。')).toBeTruthy()
    expect(flat(main())).not.toContain('本日の予約はありません。')
    expect(acceptButtons().map((b) => b.textContent)).toEqual([])
  })

  for (const [status, label] of [
    ['booked', '予約済み'],
    ['noshow', '来院せず'],
  ] as const) {
    it(`画面の設計2節・REQ-107：管理栄養士には、本日の栄養指導の予約（${label}）の行は出すが、受け付けるボタンも［受付する］も画面のどこにもない（「予約」の札でその予約を選んでも出ない）`, async () => {
      fakeServer({ ofPatient: of([appt(jiro, { kind: 'nutrition_guidance', status })]) })
      renderWorkspace(dietitian)
      await openPatient(jiro)
      const line = (await within(todayCard()).findByText(/10:00/)).closest('tr') as HTMLElement
      for (const value of ['栄養指導', label]) expect(flat(line)).toContain(value)
      expect(flat(todayCard())).not.toContain('予約はありません')
      expect(acceptButtons().map((b) => b.textContent)).toEqual([])
      fireEvent.click(within(bookingCard()).getByRole('row', { name: /10:00/ }))
      expect(acceptButtons().map((b) => b.textContent)).toEqual([])
    })
  }

  it('HZ-206：受付と食い違う予約の行は「要確認：」を出し、その行に操作を置かない', async () => {
    fakeServer({ ofPatient: of([appt(jiro, { status: 'arrived', encounterId: 'e-1', encounterMismatch: true })]) })
    renderWorkspace()
    await openPatient(jiro)
    const line = (await within(todayCard()).findByText(/要確認：/)).closest('tr') as HTMLElement
    expect(within(line).queryAllByRole('button')).toHaveLength(0)
  })

  const candidate = (p: Patient) => ({ ...identity(p), lastVisitDate: null })
  function fillRegistration() {
    fireEvent.change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), { target: { value: '試験 次郎' } })
    fireEvent.change(screen.getByLabelText('氏名（カナ）*'), { target: { value: 'シケン ジロウ' } })
    fireEvent.change(screen.getByLabelText('生年月日*'), { target: { value: '19600707' } })
    fireEvent.click(screen.getByRole('radio', { name: '男' }))
  }

  it('UI-5-7・HZ-001：登録の途中で既存の患者と比べている間は、本日の予約があっても受付のボタンがどこにもなく、先に決めるよう出す。「別の人」なら登録に戻り、「同じ人」なら受付できるようになる', async () => {
    const calls = fakeServer({
      ofPatient: of([appt(jiro)]),
      post: (url) => (url === '/api/patients' ? problem(409, 'duplicate-candidates', { candidates: [candidate(jiro)], truncated: false, visitInfoAvailable: false }) : undefined),
    })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    press(screen.getByRole('button', { name: '登録する' }))
    const check = async () => press(await screen.findByRole('button', { name: '患者ID 0012381 を開いて確かめる（まだ登録しません）' }))
    const comparing = async () => {
      await screen.findByRole('region', { name: /登録の途中です/ })
      await within(todayCard()).findByText(/10:00/)
      expect(acceptButtons().map((b) => b.textContent)).toEqual([])
      // 「予約」の札で本日の予約を選んでも、受け付けられない
      fireEvent.click(within(bookingCard()).getByRole('row', { name: /10:00/ }))
      expect(acceptButtons().map((b) => b.textContent)).toEqual([])
      expect(within(todayCard()).getByText('先に、同じ人かどうかを決めてください。')).toBeTruthy()
    }
    await check()
    await comparing()
    press(screen.getByRole('button', { name: '別の人だった：登録に戻る' }))
    await screen.findByRole('heading', { name: /まだ登録していません/ })
    expect(acceptButtons()).toHaveLength(0)

    await check()
    await comparing()
    press(screen.getByRole('button', { name: '同じ人だった：登録をやめる' }))
    expect(await within(todayCard()).findByRole('button', { name: accept })).toBeTruthy()
    expect(within(todayCard()).queryByText('先に、同じ人かどうかを決めてください。')).toBeNull()
    expect(posts(calls, '/api/encounters')).toHaveLength(0)
  })

  for (const seed of [820, 204, 31]) {
    it(`UI-6-12・HZ-001・HZ-204（順番を変えても成り立つ。種 ${seed}）：患者を次々に開き、予約の応答が順不同で届いても、見出し・開いている患者の帯・「本日」の札が同じ患者で、受け付けるのもその患者の予約`, async () => {
      const rand = mulberry32(seed)
      const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)] as T
      /** 患者ごとに違う時刻の本日の予約（どの患者の予約が出ているかを、時刻で見分ける）。 */
      const times = new Map(all.map((p, i) => [p.patientId, `1${i}:0${i}`]))
      const held: { id: string; answer: () => void }[] = []
      const late = (id: string) => {
        const p = all.find((x) => x.patientId === id) as Patient
        const d = deferred<Response>()
        held.push({ id, answer: () => d.resolve(json({ serverToday: TODAY, items: [appt(p, { appointmentId: `today-${id}`, startTime: times.get(id) })] })) })
        return d.promise
      }
      const calls = fakeServer({ ofPatient: late, post: (url) => (url === '/api/encounters' ? json({ encounterId: 'e-1', status: 'accepted' }, 201) : undefined) })
      renderWorkspace()
      const ops: string[] = []
      let now = pick(all)
      await openPatient(now)
      let answers = 0
      const check = () => {
        const text = flat(todayCard())
        for (const p of all.filter((x) => x !== now)) expect(text, ops.join('→')).not.toContain(times.get(p.patientId))
        onlyThisPatient(banner(), now)
        expect(within(main()).getByRole('heading', { level: 1 }).textContent, ops.join('→')).toContain(num7(now))
      }
      for (let i = 0; i < 14; i++) {
        if (held.length > 0 && rand() < 0.5) {
          const [h] = held.splice(Math.floor(rand() * held.length), 1)
          ops.push(`応答${h?.id}`)
          answers++
          await act(async () => h?.answer())
        } else {
          now = pick(all.filter((p) => p !== now))
          ops.push(`開く${now.patientId}`)
          await openPatient(now)
        }
        check()
      }
      expect(answers).toBeGreaterThan(0)
      await act(async () => held.splice(0).forEach((h) => h.answer()))
      check()
      press(await within(todayCard()).findByRole('button', { name: accept }))
      const panel = await screen.findByRole('region', { name: /^受付を作る（予約から）/ })
      onlyThisPatient(panel, now)
      if (hasSameKana(now)) fireEvent.change(within(panel).getByLabelText(/来院した方の生年月日/), { target: { value: now.birthDate.replaceAll('-', '') } })
      fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
      press(within(panel).getByRole('button', { name: '受け付ける' }))
      await waitFor(() => expect(posts(calls, '/api/encounters')).toHaveLength(1))
      const sent = posts(calls, '/api/encounters')[0]?.body
      expect([sent?.patientId, sent?.appointmentId], ops.join('→')).toEqual([now.patientId, `today-${now.patientId}`])
    })
  }
})

// ───────────────────────── B2：表示が替わった直後の続けての押し（画面の設計6節） ─────────────────────────

describe('#820 B2 登録：表示が替わった直後の続けての押しを受けない（画面の設計6節。UI-5-2・UI-5-6）', () => {
  const candidate = (p: Patient) => ({ ...identity(p), lastVisitDate: null })
  const b2 = (ps: Patient[]) => problem(409, 'duplicate-candidates', { candidates: ps.map(candidate), truncated: false, visitInfoAvailable: false })
  const heading = () => screen.getByRole('heading', { name: /まだ登録していません/ })
  const distinct = () => screen.getByRole('button', { name: '別人として登録する' })

  async function toB2(replies: (() => Response)[]) {
    const clock = stopClock()
    const calls = fakeServer({ post: (url) => (url === '/api/patients' ? replies.shift()?.() : undefined) })
    renderWorkspace()
    nav('新しい患者を登録する')
    fireEvent.change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), { target: { value: '試験 太郎' } })
    fireEvent.change(screen.getByLabelText('氏名（カナ）*'), { target: { value: 'シケン タロウ' } })
    fireEvent.change(screen.getByLabelText('生年月日*'), { target: { value: '19800101' } })
    fireEvent.click(screen.getByRole('radio', { name: '男' }))
    press(screen.getByRole('button', { name: '登録する' }))
    await screen.findByRole('heading', { name: /まだ登録していません/ })
    await settle()
    return { clock, calls, sends: () => posts(calls, '/api/patients') }
  }

  /** 替わった直後（150ms 後）に、帯の2つのボタンをマウスの1回目・2回目の押しで押しても、何も起きず、フォーカスが見出しに戻る。 */
  async function refusesBoth(clock: { now: number }, sends: () => Call[], count: number) {
    clock.now += 150
    for (const name of ['別人として登録する', '入力に戻る'])
      for (const detail of [1, 2]) {
        press(screen.getByRole('button', { name }), detail)
        await settle()
        expect(sends(), `${name}（${detail}回目の押し）`).toHaveLength(count)
        expect(document.activeElement, `${name}（${detail}回目の押し）`).toBe(heading())
      }
  }

  it('B1 の［登録する］で B2 が出た直後は、［別人として登録する］も［入力に戻る］も受けず見出しへフォーカスを戻す。1秒を超えた押しは受け、見せた候補をすべて送る', async () => {
    const { clock, sends } = await toB2([() => b2([taro, taro2]), () => json({ patientId: 'p-5', patientNumber: '12381', demographicsVersionId: 'v', demographicsVersion: 1 }, 201)])
    await refusesBoth(clock, sends, 1)
    clock.now += 1100
    press(distinct())
    await waitFor(() => expect(sends()).toHaveLength(2))
    expect(sends()[1]?.body?.duplicateDecision).toEqual({ kind: 'register_as_distinct', candidatePatientIds: ['p-1', 'p-2'] })
  })

  it('［別人として登録する］で候補が増えて B2 が出し直された直後も受けない。1秒を超えた押しでは、増えた候補も含めてすべて送る', async () => {
    const { clock, sends } = await toB2([() => b2([taro]), () => b2([taro, taro2]), () => json({ patientId: 'p-5', patientNumber: '12381', demographicsVersionId: 'v', demographicsVersion: 1 }, 201)])
    clock.now += 5000
    press(distinct())
    await screen.findByRole('button', { name: '患者ID 0012357 を開いて確かめる（まだ登録しません）' })
    await settle()
    expect(sends()).toHaveLength(2)
    await refusesBoth(clock, sends, 2)
    clock.now += 1100
    press(distinct())
    await waitFor(() => expect(sends()).toHaveLength(3))
    expect(sends()[2]?.body?.duplicateDecision).toEqual({ kind: 'register_as_distinct', candidatePatientIds: ['p-1', 'p-2'] })
  })

  it('【回帰】1秒を超えた［入力に戻る］は受け、入力を残して B1 に戻る（登録は送らない）', async () => {
    const { clock, sends } = await toB2([() => b2([taro])])
    clock.now += 1500
    press(screen.getByRole('button', { name: '入力に戻る' }))
    expect(((await screen.findByLabelText('氏名（漢字またはアルファベット）*')) as HTMLInputElement).value).toBe('試験 太郎')
    expect(sends()).toHaveLength(1)
  })
})

// ───────────────────────── 予約を作る段（画面の設計9節の1・2行目。HZ-205） ─────────────────────────

describe('#820 予約を作る段：同じ日の2件目を、知らせを読まずに入れない（画面の設計9節。PR #1288 の申し送り。HZ-205）', () => {
  const panel = () => screen.getByRole('region', { name: /^予約を作る　対象/ })
  const button = (name: string) => within(panel()).getByRole('button', { name })
  const type = (label: string, value: string) => fireEvent.change(within(panel()).getByLabelText(label), { target: { value } })
  const notice = () => within(panel()).queryByText(/にすでに予約があります/)

  /** 予約のある日ごとの、すでにある予約の時刻。印なしの送信は 409、印ありか空いた日は 201。 */
  function booking(existing: Record<string, string>) {
    return (url: string, body: Json | null) => {
      if (url !== '/api/appointments' || body === null) return undefined
      const at = existing[String(body.serviceDate)]
      if (at !== undefined && body.sameDayAcknowledged !== true) return problem(409, 'same-day-appointment-exists', { existingAppointments: [{ appointmentId: 'a-x', startTime: at, kind: 'consultation' }] })
      return json({ ...identity(jiro), appointmentId: 'a-new', status: 'booked', lastSequence: 1 }, 201)
    }
  }

  async function openPanel() {
    press(within(bookingCard()).getByRole('button', { name: '予約を作る' }))
    await within(await screen.findByRole('region', { name: /^予約を作る　対象/ })).findByLabelText('予約の日*')
    type('開始*', '10:00')
    type('長さ*（分）', '15')
    fireEvent.click(within(panel()).getByRole('radio', { name: '内科' }))
    fireEvent.click(within(panel()).getByRole('radio', { name: '診察' }))
  }

  /** 12/07 に印なしで送り、同じ日の予約があると断られたところまで。 */
  async function refused(existing: Record<string, string>, elapsed = 5000) {
    const clock = stopClock()
    const calls = fakeServer({ post: booking(existing) })
    renderWorkspace()
    await openPatient(jiro)
    await openPanel()
    type('予約の日*', '20261207')
    press(button('予約する'))
    await within(panel()).findByText(/2026\/12\/07（月）にすでに予約があります：09:00/)
    await settle()
    clock.now += elapsed
    return { clock, sent: () => posts(calls, '/api/appointments').map((c) => [c.body?.serviceDate, c.body?.sameDayAcknowledged]) }
  }

  it('替わった直後の押しを受けなかったら、フォーカスを同じ日の予約の知らせへ戻し、続く Enter では送らない。1秒を超えた押しは受ける', async () => {
    const { clock, sent } = await refused({ '2026-12-07': '09:00' }, 0)
    const before = sent().length
    for (const detail of [1, 2]) {
      clock.now += 150
      press(button('それでも予約する'), detail)
      const focused = document.activeElement as HTMLElement
      expect(focused.contains(notice()), `${detail}回目の押し`).toBe(true)
      expect(focused.tagName).not.toBe('BUTTON')
      fireEvent.keyDown(focused, { key: 'Enter' })
      await settle()
      expect(sent()).toHaveLength(before)
    }
    clock.now += 1100
    press(button('それでも予約する'))
    await waitFor(() => expect(sent().at(-1)).toEqual(['2026-12-07', true]))
    expect(sent()).toHaveLength(before + 1)
  })

  it('【回帰】ボタンまで進んでキーボードで押したもの（detail 0）は、替わった直後でも受ける', async () => {
    const { sent } = await refused({ '2026-12-07': '09:00' }, 150)
    press(button('それでも予約する'), 0)
    await waitFor(() => expect(sent()).toEqual([['2026-12-07', false], ['2026-12-07', true]]))
  })

  for (const how of ['ボタン', '日付の欄の Enter'] as const) {
    it(`HZ-205：断られた後に日を変えると、前の日の知らせが消えて［予約する］に戻り、確かめ済みの印なしで送る（${how}）。変えた先の日にも予約があれば、その日の知らせを出し、2件目を入れない`, async () => {
      const { sent } = await refused({ '2026-12-07': '09:00', '2026-12-08': '14:30' })
      type('予約の日*', '20261208')
      expect(notice()).toBeNull()
      expect(within(panel()).queryByRole('button', { name: 'それでも予約する' })).toBeNull()
      if (how === 'ボタン') press(button('予約する'))
      else fireEvent.keyDown(within(panel()).getByLabelText('予約の日*'), { key: 'Enter' })
      expect(await within(panel()).findByText(/2026\/12\/08（火）にすでに予約があります：14:30/)).toBeTruthy()
      expect(within(panel()).queryByText(/2026\/12\/07（月）にすでに/)).toBeNull()
      expect(sent()).toEqual([['2026-12-07', false], ['2026-12-08', false]])
      expect(screen.queryByText(/^予約しました：/)).toBeNull()
    })
  }

  it('HZ-205：次回の目安の［○○を入れる］で日が変わったときも、前の日の知らせを消し、確かめ済みの印なしで送る', async () => {
    const calls = fakeApi(({ url, method, body }) => {
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-12', serverNow: '2026-12-12T02:40:00Z', items: [encounterRow('e-1', haruko, { status: 'awaiting_billing', nextVisitGuide: { guideId: 'g-1', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate: '2027-01-09', hasMemo: false } })] })
      if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '糖尿病内科' }], physicians: [doctor] })
      if (url === '/api/appointments' && method === 'POST') return body?.sameDayAcknowledged === true ? json({ ...haruko, appointmentId: 'a-new', status: 'booked', lastSequence: 1 }, 201) : problem(409, 'same-day-appointment-exists', { existingAppointments: [{ appointmentId: 'a-x', startTime: body?.serviceDate === '2027-01-09' ? '15:30' : '09:00', kind: 'consultation' }] })
      if (url.startsWith('/api/patients/p-1/appointments')) return json({ serverToday: '2026-12-12', items: [] })
      if (url.startsWith('/api/encounters/e-1/next-visit-guide')) return json(guideRead('e-1', { guide: setVersion() }))
      if (url.startsWith('/api/encounters/e-1')) return json(encounterDetail('e-1', haruko, { status: 'awaiting_billing' }))
      return undefined
    })
    render(<Workspace session={guideClerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    nav('受付一覧')
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    press(within(band()).getByRole('button', { name: '次の予約を取る' }))
    await within(await screen.findByRole('region', { name: /^予約を作る　対象/ })).findByLabelText('予約の日*')
    const put = await within(panel()).findByRole('button', { name: '2027/01/09（土）を入れる' })
    fireEvent.change(within(panel()).getByLabelText(/聞いた生年月日/), { target: { value: '19580314' } })
    type('予約の日*', '20270108')
    type('開始*', '10:00')
    type('長さ*（分）', '15')
    fireEvent.click(within(panel()).getByRole('radio', { name: '糖尿病内科' }))
    fireEvent.click(within(panel()).getByRole('radio', { name: '診察' }))
    press(button('予約する'))
    await within(panel()).findByText(/2027\/01\/08（金）にすでに予約があります/)
    press(put)
    expect(notice()).toBeNull()
    press(button('予約する'))
    expect(await within(panel()).findByText(/2027\/01\/09（土）にすでに予約があります：15:30/)).toBeTruthy()
    expect(posts(calls, '/api/appointments').map((c) => [c.body?.serviceDate, c.body?.sameDayAcknowledged])).toEqual([['2027-01-08', false], ['2027-01-09', false]])
  })

  it('【回帰】時刻・種類を変えても、同じ日の知らせと［それでも予約する］は残り、押すと印ありで1回だけ送る', async () => {
    const { sent } = await refused({ '2026-12-07': '09:00' })
    type('開始*', '11:30')
    fireEvent.click(within(panel()).getByRole('radio', { name: '検査のみ' }))
    expect(notice()).toBeTruthy()
    press(button('それでも予約する'))
    await screen.findByText(/^予約しました：/)
    expect(sent()).toEqual([['2026-12-07', false], ['2026-12-07', true]])
  })

  for (const seed of [820, 1273, 1288]) {
    it(`HZ-205（順番を変えても成り立つ。種 ${seed}）：日・時刻・種類の変更と送信をどの順でしても、確かめ済みの印を付けて送るのは、押したときにその日の知らせが出ていた場合だけ`, async () => {
      const rand = mulberry32(seed)
      const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)] as T
      const clock = stopClock()
      const existing: Record<string, string> = { '2026-12-07': '09:00', '2026-12-08': '14:30' }
      const shown: Record<string, RegExp> = { '2026-12-07': /2026\/12\/07（月）にすでに/, '2026-12-08': /2026\/12\/08（火）にすでに/, '2026-12-09': /2026\/12\/09（水）にすでに/ }
      const calls = fakeServer({ post: booking(existing) })
      renderWorkspace()
      await openPatient(jiro)
      await openPanel()
      let date = '2026-12-07'
      type('予約の日*', '20261207')
      const ops: string[] = []
      const done = { date: 0, time: 0, kind: 0, first: 0, again: 0 }
      // 初めの並び（断られる → 日を変えて送る → 断られる → 確かめて送る）は決めておき、残りを乱数で選ぶ。
      const fixed = ['send', 'date', 'send', 'send']
      for (let i = 0; i < 26; i++) {
        clock.now += 5000
        const op = fixed[i] ?? pick(['date', 'date', 'time', 'kind', 'send', 'send'])
        ops.push(op)
        if (screen.queryByRole('region', { name: /^予約を作る　対象/ }) === null) {
          await openPanel()
          type('予約の日*', date.replaceAll('-', ''))
        }
        if (op === 'date') {
          date = i === 1 ? '2026-12-08' : pick(Object.keys(shown).filter((d) => d !== date))
          type('予約の日*', date.replaceAll('-', ''))
          done.date++
        } else if (op === 'time') {
          type('開始*', pick(['10:00', '11:30', '13:45']))
          done.time++
        } else if (op === 'kind') {
          fireEvent.click(within(panel()).getByRole('radio', { name: pick(['診察', '検査のみ']) }))
          done.kind++
        } else {
          const visible = within(panel()).queryByText(shown[date] as RegExp) !== null
          press(within(panel()).getByRole('button', { name: /^(予約する|それでも予約する)$/ }))
          await settle()
          await settle()
          const sent = posts(calls, '/api/appointments').at(-1)?.body
          expect([sent?.serviceDate, sent?.sameDayAcknowledged], ops.join('→')).toEqual([date, visible])
          if (visible) done.again++
          else done.first++
        }
        // 出ている知らせは、いつも欄の日のもの
        const open = screen.queryByRole('region', { name: /^予約を作る　対象/ })
        if (open !== null) for (const [d, text] of Object.entries(shown)) if (d !== date) expect(within(open).queryByText(text), ops.join('→')).toBeNull()
      }
      expect(Object.entries(done).filter(([, n]) => n === 0), ops.join('→')).toEqual([])
    })
  }
})

// ───────────────────────── 予約の3つの窓：閉じた後の失敗（画面の設計9節の4〜7行目） ─────────────────────────

const windows = [
  { title: '来院せずにする', run: '来院せずにする', status: 'booked', denied: '来院せずにできませんでした', unknown: '来院せずにできたかどうか確かめられませんでした' },
  { title: '予約を取り消す', run: '取り消す', status: 'booked', denied: '予約を取り消せませんでした', unknown: '予約を取り消せたかどうか確かめられませんでした' },
  { title: '来院せずを戻す', run: '来院せずを戻す', status: 'noshow', denied: '来院せずを戻せませんでした', unknown: '来院せずを戻せたかどうか確かめられませんでした' },
] as const
type Win = (typeof windows)[number]

const failures = [
  { name: '403（権限がない）', kind: 'denied', role: 'alert', answer: (d: ReturnType<typeof deferred<Response>>) => d.resolve(json({}, 403)) },
  { name: '応答なし（通信が切れた）', kind: 'unknown', role: 'status', answer: (d: ReturnType<typeof deferred<Response>>) => d.reject(new TypeError('offline')) },
  { name: '500（結果が分からない）', kind: 'unknown', role: 'status', answer: (d: ReturnType<typeof deferred<Response>>) => d.resolve(json({}, 500)) },
] as const

/** 失敗の知らせに、送った予約の患者と予約が出ている（ほかの患者が出ていない）。 */
function failureText(e: Element, w: Win, kind: 'denied' | 'unknown') {
  const text = flat(e)
  expect(text).toContain(`${w[kind]}：患者ID0012340試験太郎2026/12/06（日）10:00〜10:15`)
  expect(text).toContain('内科')
  expect(text).toContain(kind === 'denied' ? '権限がありません' : '予約の今の状態を見て、変わっていなければ、もう一度操作してください。')
  expect(text).not.toContain(num7(jiro))
}
const failureNotice = async (w: Win, kind: 'denied' | 'unknown', role: string) =>
  await waitFor(() => {
    const found = screen.getAllByRole(role).filter((e) => flat(e).includes(`${w[kind]}：`))
    expect(found).toHaveLength(1)
    return found[0] as HTMLElement
  })

const inDialog = () => within(screen.getByRole('dialog'))
function submitWindow(w: Win) {
  if (w.title === '予約を取り消す') fireEvent.click(inDialog().getByLabelText('登録の誤り'))
  press(inDialog().getByRole('button', { name: w.run }))
}

describe('#820 予約一覧の3つの窓：閉じた後の失敗と、結果が分からないとき（画面の設計9節。HZ-201・HZ-205・UI-7-6）', () => {
  async function openWindow(w: Win) {
    const answer = deferred<Response>()
    let lists = 0
    const calls = fakeServer({
      list: () => {
        lists++
        return [appt(taro, { status: w.status }), appt(jiro, { startTime: '14:00', status: w.status })]
      },
      post: () => answer.promise,
    })
    renderWorkspace()
    nav('予約一覧')
    await screen.findByText(/^\d\d:\d\d 時点の内容$/)
    await settle()
    fireEvent.click(row(taro))
    press(within(band()).getByRole('button', { name: w.title }))
    await screen.findByRole('dialog', { name: w.title })
    return { calls, answer, lists: () => lists }
  }

  for (const w of windows) {
    for (const f of failures) {
      it(`${w.title}：送信中に閉じて別の患者の行を選び、その患者の窓を開いた後に ${f.name} で終わったら、送った予約の患者を入れて知らせる。選んだ行・帯・開いている窓は変わらない`, async () => {
        const { calls, answer } = await openWindow(w)
        submitWindow(w)
        await waitFor(() => expect(calls.filter((c) => c.method === 'POST')).toHaveLength(1))
        fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
        expect(screen.queryByRole('dialog')).toBeNull()
        expect(document.activeElement, '閉じた後のフォーカス').not.toBe(document.body)
        fireEvent.click(row(jiro))
        press(within(band()).getByRole('button', { name: w.title }))
        const other = await screen.findByRole('dialog', { name: w.title })
        await act(async () => f.answer(answer))
        failureText(await failureNotice(w, f.kind, f.role), w, f.kind)
        expect(screen.getByRole('dialog')).toBe(other)
        expect(flat(other)).toContain(num7(jiro))
        expect(flat(other)).not.toContain('できませんでした')
        expect(flat(band())).toContain(num7(jiro))
        expect(row(jiro).getAttribute('aria-selected')).toBe('true')
        expect(document.activeElement).not.toBe(document.body)
      })
    }

    for (const how of ['［やめる］', 'Esc'] as const) {
      it(`${w.title}：結果が分からないまま${how}で閉じたら、一覧を読み直し、「分からない」と患者・予約を知らせ、フォーカスを body に落とさない`, async () => {
        const { answer, lists } = await openWindow(w)
        submitWindow(w)
        await act(async () => answer.reject(new TypeError('offline')))
        await inDialog().findByText(/確かめられませんでした/)
        const before = lists()
        if (how === 'Esc') fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
        else press(inDialog().getByRole('button', { name: 'やめる' }))
        expect(screen.queryByRole('dialog')).toBeNull()
        failureText(await failureNotice(w, 'unknown', 'status'), w, 'unknown')
        await waitFor(() => expect(lists()).toBe(before + 1))
        await settle()
        expect(document.activeElement).not.toBe(document.body)
        expect(flat(band())).toContain(num7(taro))
      })
    }
  }

  for (const [name, reply] of [
    ['409（来院済み）', () => problem(409, 'appointment-arrived', { encounterId: 'e-1' })],
    ['409（状態が変わった）', () => problem(409, 'appointment-changed', { status: 'arrived' })],
    ['404', () => json({}, 404)],
    ['422', () => problem(422, 'appointment-not-yet-due')],
  ] as const) {
    it(`予約を取り消す：${name} で断られた後は、「来院しなかったのなら」の注意と［来院せずにするに切り替える］を出さない`, async () => {
      const w = windows[1]
      const { answer } = await openWindow(w)
      expect(inDialog().getByRole('button', { name: '来院せずにするに切り替える' })).toBeTruthy()
      submitWindow(w)
      await act(async () => answer.resolve(reply()))
      await inDialog().findByRole('button', { name: '閉じる' })
      expect(inDialog().queryByRole('button', { name: '来院せずにするに切り替える' })).toBeNull()
      expect(flat(screen.getByRole('dialog'))).not.toContain('来院しなかったのなら')
    })
  }

  it('予約を取り消す：結果が分からない間は［来院せずにするに切り替える］を押せない', async () => {
    const { answer } = await openWindow(windows[1])
    submitWindow(windows[1])
    await act(async () => answer.resolve(json({}, 500)))
    await inDialog().findByText(/取り消せたかどうか確かめられませんでした/)
    const b = inDialog().queryByRole('button', { name: '来院せずにするに切り替える' }) as HTMLButtonElement | null
    expect(b?.disabled).toBe(true)
  })
})

describe('#820 C の予約の札の3つの窓：閉じた後の失敗と、結果が分からないとき（画面の設計9節。HZ-201・UI-6-12・UI-7-6）', () => {
  /** saved は、送った操作がサーバーに届いていたときの、送った後の予約（省けば届いていない＝元のまま）。 */
  async function sendWindow(w: Win, saved: Json = {}) {
    const answer = deferred<Response>()
    let now: Json = { status: w.status }
    const calls = fakeServer({
      ofPatient: (id) => json({ serverToday: TODAY, items: id === 'p-1' ? [appt(taro, now)] : [] }),
      post: () => {
        now = { ...now, ...saved }
        return answer.promise
      },
    })
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(await within(bookingCard()).findByRole('row', { name: /10:00/ }))
    press(within(bookingCard()).getByRole('button', { name: w.title }))
    await screen.findByRole('dialog', { name: w.title })
    submitWindow(w)
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST' && c.url.startsWith('/api/appointments/'))).toHaveLength(1))
    return { answer, reads: () => calls.filter((c) => c.method === 'GET' && c.url.startsWith('/api/patients/p-1/appointments')).length }
  }

  async function sentAndClosed(w: Win) {
    const { answer } = await sendWindow(w)
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull()
    return { answer }
  }

  /** 札の中の 10:00 の予約の行の文字（ボタンの文字を除く。［来院せずを戻して…］を状態と読み違えないため）。 */
  const lineText = (card: HTMLElement) => {
    const line = within(card).getAllByRole('row').find((r) => r.textContent?.includes('10:00'))?.cloneNode(true) as HTMLElement
    line.querySelectorAll('button').forEach((b) => b.remove())
    return flat(line)
  }
  /** 送った操作がサーバーに届いていたとき、読み直した後の状態の文字と、「本日」の札で受け付けるボタン。 */
  const saved = {
    来院せずにする: { over: { status: 'noshow' }, before: '予約済み', after: '来院せず', accepts: [revertAccept] },
    予約を取り消す: { over: { status: 'cancelled', cancelReasonKind: 'entered_in_error' }, before: '予約済み', after: '取り消し', accepts: [] },
    来院せずを戻す: { over: { status: 'booked' }, before: '来院せず', after: '予約済み', accepts: [accept] },
  } satisfies Record<Win['title'], { over: Json; before: string; after: string; accepts: string[] }>

  for (const w of windows)
    for (const how of ['［やめる］', 'Esc'] as const) {
      it(`HZ-201：${w.title}：結果が分からないまま${how}で閉じたら、患者の予約を1回読み直し、予約の札の先頭に「分からない」と患者・予約を知らせる。サーバーで済んでいた変更は「本日」と「予約」の両方の札に出る。フォーカスを body に落とさない`, async () => {
        const expected = saved[w.title]
        const { answer, reads } = await sendWindow(w, expected.over)
        await act(async () => answer.reject(new TypeError('offline')))
        await inDialog().findByText(/確かめられませんでした/)
        await settle()
        const before = reads()
        for (const card of [todayCard(), bookingCard()]) expect(lineText(card)).toContain(expected.before)
        if (how === 'Esc') fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
        else press(inDialog().getByRole('button', { name: 'やめる' }))
        expect(screen.queryByRole('dialog')).toBeNull()

        await waitFor(() => {
          for (const card of [todayCard(), bookingCard()]) {
            expect(lineText(card)).toContain(expected.after)
            expect(lineText(card)).not.toContain(expected.before)
          }
        })
        await settle()
        expect(reads()).toBe(before + 1)
        expect(acceptButtons().map((b) => b.textContent).filter((t) => t !== '受付する')).toEqual(expected.accepts)
        // 知らせは、読み直した後も予約の札の先頭（予約の行より前）に残る
        const notice = await failureNotice(w, 'unknown', 'status')
        failureText(notice, w, 'unknown')
        expect(bookingCard().contains(notice)).toBe(true)
        expect(notice.compareDocumentPosition(within(bookingCard()).getByRole('row', { name: /10:00/ })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
        expect(document.activeElement).not.toBe(document.body)
      })
    }

  for (const w of windows) {
    for (const f of failures.slice(0, 2)) {
      it(`${w.title}：送信中に閉じた後に ${f.name} で終わったら、予約の札の中に、送った予約の患者を入れて知らせる。フォーカスを body に落とさない`, async () => {
        const { answer } = await sentAndClosed(w)
        expect(document.activeElement, '閉じた後のフォーカス').not.toBe(document.body)
        await act(async () => f.answer(answer))
        const notice = await failureNotice(w, f.kind, f.role)
        failureText(notice, w, f.kind)
        expect(bookingCard().contains(notice)).toBe(true)
        expect(document.activeElement).not.toBe(document.body)
      })

      it(`【回帰】${w.title}：送信中に閉じて別の患者を開いた後は、${f.name} の知らせも前の患者も出さない`, async () => {
        const { answer } = await sentAndClosed(w)
        await openPatient(jiro)
        await act(async () => f.answer(answer))
        await settle()
        expect(flat(main())).not.toContain(w[f.kind])
        expect(flat(main())).not.toContain(num7(taro))
        onlyThisPatient(banner(), jiro)
      })
    }
  }
})

// ───────────────────────── G・H（画面の設計7節） ─────────────────────────

describe('#820 G 訂正の確かめ待ち・H 同一人物の疑いの一覧：選ぶ行と開く患者（画面の設計7節。HZ-001・UI-3-10）', () => {
  const review = (p: Patient, over: Json) => ({ kind: 'demographics', patient: identity(p), versionId: `v-${p.patientId}`, changedFields: ['birthDate'], recordedAt: '2026-12-05T01:00:00Z', recordedBy: staff, ...over })
  const reviews = (url: string) => (url === '/api/patients/correction-reviews' ? json({ items: [review(taro, { changedFields: ['phone'] }), review(taro2, {})], truncated: false }) : undefined)

  it('G：同じ読みの2人で2行目を選ぶと、帯にその患者の識別・対象・訂正した項目だけが出て、［患者を開く］はその患者だけを開く。患者IDのボタンと「確かめた」にする操作は置かない', async () => {
    const calls = fakeServer({ get: reviews })
    renderWorkspace()
    nav(/^訂正の確かめ待ち/)
    fireEvent.click(await screen.findByRole('row', { name: new RegExp(num7(taro2)) }))
    const text = flat(band())
    for (const value of [num7(taro2), taro2.name, birth(taro2), '基本情報', '生年月日']) expect(text).toContain(noSpace(value))
    expect(text).not.toContain(num7(taro))
    expect(text).not.toContain('電話番号')
    expect(within(screen.getByRole('table')).queryAllByRole('button')).toHaveLength(0)
    expect(within(main()).queryAllByRole('button', { name: /確かめた|記録/ })).toHaveLength(0)
    press(within(band()).getByRole('button', { name: '患者を開く' }))
    await opened(taro2)
    expect(openedPatients(calls)).toEqual([taro2.patientId])
  })

  it('G：選んだ行の Enter は、その行の患者だけを開く', async () => {
    const calls = fakeServer({ get: reviews })
    renderWorkspace()
    nav(/^訂正の確かめ待ち/)
    const second = await screen.findByRole('row', { name: new RegExp(num7(taro2)) })
    fireEvent.click(second)
    fireEvent.keyDown(second, { key: 'Enter' })
    await opened(taro2)
    expect(openedPatients(calls)).toEqual([taro2.patientId])
  })

  it('H：患者IDのボタンのある行には、その患者の氏名・生年月日・性別だけが並び（1組を上下2段）、2組目の2人目のボタンはその患者だけを開く', async () => {
    const link = (id: string, a: Patient, b: Patient) => ({ linkId: id, createdAt: '2026-12-05T01:00:00Z', createdBy: staff, patients: [identity(a), identity(b)] })
    const calls = fakeServer({ get: (url) => (url.startsWith('/api/patients/identity-links') ? json({ items: [link('l-1', taro, taro2), link('l-2', hanako, hanako2)], total: 2 }) : undefined) })
    renderWorkspace()
    nav('同一人物の疑いの一覧')
    await screen.findByRole('table')
    const buttonOf = (p: Patient) => within(screen.getByRole('table')).getByRole('button', { name: new RegExp(num7(p)) })
    for (const p of [taro, taro2, hanako, hanako2]) onlyThisPatient(buttonOf(p).closest('tr') as HTMLElement, p)
    expect(queryBand()).toBeNull()
    press(buttonOf(hanako2))
    await opened(hanako2)
    expect(openedPatients(calls)).toEqual([hanako2.patientId])
  })
})
