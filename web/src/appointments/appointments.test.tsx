// 予約の画面（#376。#306 の T-3、リスクA。docs/specs/appointments.md 13節）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 偽の API で、患者の取り違え（HZ-205）、来院せずと取り消しの取り違え（HZ-201）、予約と受付の食い違い（HZ-206）に関わる流れを、設計メモの画面の文のとおりに確かめる。
// まだ存在しない部品は import せず、Workspace を使う人の操作（行き先の列・ボタン・表）だけで確かめる。画面の文・ボタンの名前は 13節の本文のまま。
// 設計メモが決めていなくて推測した点（実装のとき食い違えば、設計メモか試験のどちらかを直す）：
//  (1) 行き先の列のボタンの名前は「予約一覧」。表は role=table、選んだ行の操作の帯は role=region name=「選んだ行の操作」（受付一覧と同じ）。
//  (2) ダイアログは role=dialog、段（受付・予約）は role=region name=「受付を作る」「予約を作る」。見出しの文は 13節のとおり。
//  (3) 一覧の API の JSON の項目名は appointments.md 7.1 と 13.11（serverToday・serverNow・overdueCount・mismatchCount・encounterMismatch・mismatchEncounterId）。
// 架空の患者だけを使う。氏名・カナは保存の形（全角の空白1つ）。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeAll, describe, expect, it as vitestIt, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from "../testing/leaveSite.test";
import { settleTestBody, trackTestBody } from '../testing/leftoverTestBody'

/** 本体を trackTestBody で包む it。時間切れになった本体が、後の試験の画面と act に残らないようにする（#707。afterEach で終わりを待つ）。 */
const it = (name: string, body: () => Promise<void> | void) => vitestIt(name, trackTestBody(body))

const staff = { staffId: 's-1', displayName: '架空 事務' }
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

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

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; sameKana?: boolean }

const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', sex: 'male', sameKana: true }
const taro1Same: Patient = { ...taro, sameKana: true }
const jiro: Patient = { patientId: 'p-5', patientNumber: '12381', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1990-02-02', sex: 'male' }

const options = {
  departments: [
    { id: 'dep-1', code: '01', name: '内科' },
    { id: 'dep-3', code: '03', name: '糖尿病内科' },
  ],
  physicians: [doctor],
}

type Appt = Record<string, unknown>

function apptRow(p: Patient, over: Appt = {}): Appt {
  return {
    appointmentId: `a-${p.patientId}`,
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: p.sameKana === true,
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

function listBody(items: Appt[], extra: Record<string, unknown> = {}) {
  return { serverToday: '2026-12-06', serverNow: '2026-12-06T01:42:00Z', date: '2026-12-06', overdueCount: 0, mismatchCount: 0, items, ...extra }
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }

type Server = {
  patients?: Patient[]
  /** 日ごとの一覧（GET /api/appointments。view なし）。 */
  daily?: () => Response | Promise<Response>
  /** 日をまたいだ一覧（view=overdue）。 */
  overdue?: () => Response | Promise<Response>
  /** 患者ごとの予約。患者IDごとに差し替える（Promise を返すと解けるまで応答しない）。 */
  patientAppointments?: (patientId: string) => Response | Promise<Response>
  /** 書き込み（POST）の応答。url の末尾（例 '/cancel'）で差し替える。 */
  post?: (url: string, body: Record<string, unknown> | null) => Response | Promise<Response> | undefined
  encounters?: Appt[]
}

function fakeServer(server: Server = {}) {
  const calls: Call[] = []
  const patients = server.patients ?? [taro, taro2, jiro]
  const detail = (p: Patient) => ({
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: p.sameKana === true,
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
    if (url === '/api/reception/options') return json(options)
    if (method === 'POST') {
      const custom = server.post?.(url, body)
      if (custom) return custom
      if (url === '/api/encounters') return json({ encounterId: 'e-new', status: 'accepted' }, 201)
      if (/^\/api\/appointments\/[^/]+\/(no-show|cancel|revert-no-show)$/.test(url)) return json({ appointmentId: 'x', status: 'ok', lastSequence: 2 })
      if (url === '/api/patients/search') {
        const n = Number((body ?? {}).patientNumber)
        return json({ results: patients.filter((p) => Number(p.patientNumber) === n).map(detail), truncated: false })
      }
      return new Response('', { status: 404 })
    }
    if (url.startsWith('/api/appointments?view=overdue')) return (server.overdue ?? (() => json(listBody([]))))()
    if (url.startsWith('/api/appointments')) return (server.daily ?? (() => json(listBody([]))))()
    const pa = /^\/api\/patients\/([^/?]+)\/appointments/.exec(url)
    if (pa) return (server.patientAppointments ?? (() => json({ serverToday: '2026-12-06', items: [] })))(pa[1])
    // 患者の本日の受付（#1302）。0件
    const today = /^\/api\/patients\/([^/?]+)\/encounters\/today/.exec(url)
    if (today) return json({ patientId: today[1], serviceDate: '2026-12-06', items: [] })
    if (url.startsWith('/api/encounters')) return json({ serviceDate: '2026-12-06', serverNow: '2026-12-06T01:42:00Z', items: server.encounters ?? [] })
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m) {
      const p = patients.find((x) => x.patientId === m[1])
      return p ? json(detail(p)) : json({}, 404)
    }
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return calls
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view'],
  idleTimeoutSeconds: 600, environment: null,
}

function renderWorkspace(permissions: readonly string[] = clerk.permissions) {
  render(<Workspace session={{ ...clerk, permissions: [...permissions] }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const nav = (name: RegExp | string) => fireEvent.click(within(navigation()).getByRole('button', { name }))
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const click = (name: RegExp | string, within_: HTMLElement | undefined = undefined) => fireEvent.click((within_ ? within(within_) : screen).getByRole('button', { name }))

async function openAppointments() {
  nav('予約一覧')
  await screen.findByText(/時点の内容/)
}

function selectRow(name: RegExp) {
  fireEvent.click(screen.getByRole('row', { name }))
}

function posts(calls: Call[]) {
  return calls.filter((c) => c.method === 'POST')
}

// ファイルごとの作業者で最初に Workspace を描き、役割で要素を探すときにだけかかる準備（React と画面の部品の最初の実行、
// 役割の表の読み込み）を、1件目の試験の持ち時間から外す（#707）。手元では1件目だけが他の試験の5倍ほど（0.17秒対0.03秒）
// かかり、その差の3分の2ほどがこの準備だった。混んだ CI ではこの差が何十倍にも延び、1件目だけが時間切れになっていた。
// 何も確かめない。持ち時間は試験と同じ 15 秒（vite.config.ts の testTimeout。既定の hookTimeout 10 秒では、1件目が受けていた混み方に足りない）。
beforeAll(() => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response('', { status: 404 })))
  renderWorkspace()
  navigation()
  cleanup()
  vi.unstubAllGlobals()
}, 15000)

afterEach(async () => {
  cleanup()
  await settleTestBody() // 時間切れの本体が残っていれば、空の画面で失敗して終わるのを待ってから次へ（#707）
  vi.unstubAllGlobals()
})

describe('画面AP1：予約一覧（13.3。REQ-101 の3・4・7、HZ-201）', () => {
  it('REQ-101-3：行き先の列に［予約一覧］があり、11列で出し、状態の文字で5つの状態と「要対応」を見分けられる（来院せずは灰にせず、取り消しは理由の種類つきで灰系）', async () => {
    fakeServer({
      daily: () =>
        json(
          listBody(
            [
              apptRow(taro, { appointmentId: 'a-1', startTime: '09:00', status: 'fulfilled', encounterId: 'e-1' }),
              apptRow(taro2, { appointmentId: 'a-2', startTime: '09:30', status: 'arrived', encounterId: 'e-2' }),
              apptRow(jiro, { appointmentId: 'a-3', startTime: '10:00', status: 'booked' }),
              apptRow(taro, { appointmentId: 'a-4', startTime: '10:30', status: 'cancelled', cancelReasonKind: 'patient_request' }),
              apptRow(taro, { appointmentId: 'a-5', startTime: '11:00', status: 'noshow' }),
            ],
            {},
          ),
        ),
    })
    renderWorkspace()
    await openAppointments()

    const header = screen.getAllByRole('columnheader').map((h) => h.textContent)
    expect(header).toEqual(['時刻', '患者ID', '氏名', 'カナ', '生年月日（年齢）', '性別', '診療科', '担当医', '種類', '状態', 'メモ'])
    const rows = screen.getAllByRole('row').slice(1)
    const state = (i: number) => within(rows[i]).getAllByRole('cell')[9].textContent
    expect(state(0)).toBe('受診済み')
    expect(state(1)).toBe('来院')
    expect(state(2)).toBe('予約済み')
    expect(state(3)).toBe('取り消し（患者の都合）')
    expect(state(4)).toBe('来院せず')
    expect(rows[3].getAttribute('data-voided')).toBe('true') // 取り消しは灰系の背景（共通の一覧の印。#823 の画面の設計 8節）
    expect(rows[4].getAttribute('data-voided')).toBeNull() // 来院せずは灰にしない（HZ-201）
    expect(within(rows[0]).getAllByRole('cell')[0].textContent).toBe('09:00〜09:15') // 終了は開始＋長さ
    expect(screen.getByText('10:42 時点の内容')).toBeTruthy() // サーバーの時刻（端末の時計ではない）
  })

  it('REQ-101-3：予約を見る権限がない職種には、行き先の列に［予約一覧］を出さない', () => {
    fakeServer()
    renderWorkspace(['patient.basic.read'])
    expect(within(navigation()).queryByRole('button', { name: '予約一覧' })).toBeNull()
    cleanup()
    renderWorkspace()
    expect(within(navigation()).getByRole('button', { name: '予約一覧' })).toBeTruthy() // 権限があれば出る（出ないだけでは何も確かめない）
  })

  it('HZ-205：同じ読みの患者の行は、氏名の下に「同じ読みの患者あり」を文字で出す。印のない行には出さない', async () => {
    fakeServer({ daily: () => json(listBody([apptRow(taro2), apptRow(jiro, { appointmentId: 'a-3', startTime: '11:00' })])) })
    renderWorkspace()
    await openAppointments()

    const rows = screen.getAllByRole('row').slice(1)
    expect(within(rows[0]).getByText('同じ読みの患者あり').getAttribute('data-mark')).toBe('identity') // 5.4節の印の形（VD-5-5）
    expect(within(rows[1]).queryByText('同じ読みの患者あり')).toBeNull()
  })

  it('VD-5-5：同じ読みの患者が2人いる日の一覧では、両方の行に5.4節の形の印が出る', async () => {
    fakeServer({ daily: () => json(listBody([apptRow(taro1Same, { appointmentId: 'a-1' }), apptRow(taro2, { appointmentId: 'a-2', startTime: '09:30' })])) })
    renderWorkspace()
    await openAppointments()

    const rows = screen.getAllByRole('row').slice(1)
    expect(within(rows[0]).getByText('同じ読みの患者あり').getAttribute('data-mark')).toBe('identity')
    expect(within(rows[1]).getByText('同じ読みの患者あり').getAttribute('data-mark')).toBe('identity')
  })

  it('REQ-101-4：今日でない日の一覧は「（本日ではありません）」を出し、その行には受付の操作を出さない', async () => {
    fakeServer({ daily: () => json(listBody([apptRow(jiro, { serviceDate: '2026-12-07' })], { date: '2026-12-07' })) })
    renderWorkspace()
    await openAppointments()
    expect(screen.getByText(/（本日ではありません）/)).toBeTruthy()
    selectRow(/12381/)
    expect(within(band()).queryByRole('button', { name: /受け付ける/ })).toBeNull()
    expect(within(band()).getByText('予約の日の前は、来院せず・受付はできません')).toBeTruthy()
  })

  it('UI-6-10：空の日と読み込みの失敗を別の見た目にし、失敗では件数を0件と同じ見た目にしない', async () => {
    fakeServer({ daily: () => json(listBody([])) })
    renderWorkspace()
    await openAppointments()
    expect(screen.getByText(/の予約はありません/)).toBeTruthy()
    cleanup()
    fakeServer({ daily: () => new Response('', { status: 500 }) })
    renderWorkspace()
    nav('予約一覧')
    expect(await screen.findByText(/予約一覧を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/の予約はありません/)).toBeNull()
  })
})

describe('予約日を過ぎて未処理（overdue。13.3・13.4、HZ-201）', () => {
  const overdueRow = apptRow(jiro, { appointmentId: 'a-od', serviceDate: '2026-12-01', overdue: true })

  it('REQ-101-7：状態は「要対応：予約日を過ぎて未処理（予約済み）」で注意の枠、操作の先頭は［来院せずにする］、受付の操作は出さない。件数を見出しに出す', async () => {
    fakeServer({ daily: () => json(listBody([overdueRow], { overdueCount: 3 })) })
    renderWorkspace()
    await openAppointments()

    expect(screen.getByText(/予約日を過ぎて未処理の予約 3件/)).toBeTruthy()
    const row = screen.getAllByRole('row')[1]
    expect(within(row).getByText('要対応：予約日を過ぎて未処理（予約済み）')).toBeTruthy()
    expect(within(row).getByText('要対応：予約日を過ぎて未処理（予約済み）').closest('[data-mark]')?.getAttribute('data-mark')).toBe('caution') // 注意の枠（#823 の画面の設計 8節）
    selectRow(/12381/)
    const buttons = within(band()).getAllByRole('button').map((b) => b.textContent)
    expect(buttons[0]).toBe('来院せずにする')
    expect(buttons.some((t) => /受け付ける/.test(t ?? ''))).toBe(false)
    expect(within(band()).getByText(/来院したときは、来院せずにしてから予約なしで受け付けます/)).toBeTruthy()
  })

  it('REQ-101-7：［表示する］で日をまたいだ一覧（view=overdue）に切り替え、「予約の日」の列を足して古い順に出す。［日ごとの一覧に戻る］がある', async () => {
    const calls = fakeServer({
      daily: () => json(listBody([], { overdueCount: 2 })),
      overdue: () => json(listBody([overdueRow, apptRow(taro, { appointmentId: 'a-od2', serviceDate: '2026-12-03', overdue: true })], { overdueCount: 2 })),
    })
    renderWorkspace()
    await openAppointments()
    click('表示する')

    await screen.findByText(/予約一覧：予約日を過ぎて未処理/)
    expect(calls.some((c) => c.url.startsWith('/api/appointments?view=overdue'))).toBe(true)
    expect(screen.getAllByRole('columnheader')[0].textContent).toContain('予約の日')
    expect(screen.getByRole('button', { name: '日ごとの一覧に戻る' })).toBeTruthy()
  })

  it('UI-6-10：件数を読めなかったときは「件数を読み込めません」と出し、0件と同じ見た目にしない', async () => {
    fakeServer({ daily: () => json({ ...listBody([]), overdueCount: undefined, mismatchCount: undefined }) })
    renderWorkspace()
    await openAppointments()
    expect(screen.getAllByText(/件数を読み込めません/).length).toBeGreaterThan(0)
  })
})

describe('予約から受付：患者を先に開き、識別情報で照らす（13.6。HZ-205、REQ-103 の1）', () => {
  const todays = apptRow(taro, { appointmentId: 'a-1' })

  it('REQ-103-1：［患者を開いて受け付ける］は先に予約の患者を開き（帯2が予約の患者になる）、段に対象の患者の識別情報・本人の確かめの文・結び付ける予約を出す。患者を開く前に受付を送らない', async () => {
    const calls = fakeServer({ daily: () => json(listBody([todays])) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12340/)
    click('患者を開いて受け付ける', band())

    const step = await screen.findByRole('region', { name: /受付を作る/ })
    expect(within(step).getByText(/本人の確かめ：/)).toBeTruthy()
    expect(within(step).getByText(/0012340/)).toBeTruthy()
    expect(within(step).getByText(/架空\s太郎/)).toBeTruthy()
    expect(within(step).getByText(/1980\/01\/01（満46歳）/)).toBeTruthy()
    expect(within(step).getByText(/結び付ける予約：本日 10:00〜10:15/)).toBeTruthy()
    expect(screen.getByRole('heading', { name: /基本情報：架空　太郎/ })).toBeTruthy()
    expect(posts(calls).filter((c) => c.url === '/api/encounters')).toHaveLength(0)
    const open = calls.findIndex((c) => /^\/api\/patients\/p-1(\?|$)/.test(c.url))
    expect(open).toBeGreaterThanOrEqual(0)
  })

  it('HZ-205：同じ読みの患者がいる患者では、来院した方の生年月日を入れるまで［受け付ける］を押せず、違う生年月日では押せない（理由の文を出す）。合えば appointmentId と patientId を送る', async () => {
    const calls = fakeServer({ patients: [taro1Same, taro2], daily: () => json(listBody([apptRow(taro1Same, { appointmentId: 'a-1', hasSameKana: true })])) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12340/)
    click('患者を開いて受け付ける', band())
    const step = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(within(step).getByLabelText('再診'))
    const submit = () => within(step).getByRole('button', { name: /^受け付ける$/ }) as HTMLButtonElement

    expect(submit().disabled).toBe(true) // 欄が空のあいだ
    const birth = within(step).getByLabelText(/来院した方の生年月日/)
    fireEvent.change(birth, { target: { value: '19750505' } }) // 同じ読みの別の患者（太朗）の生年月日
    expect(submit().disabled).toBe(true)
    expect(within(step).getByText(/対象の患者の生年月日（1980\/01\/01）と合いません。予約の患者が来院した方と違うかもしれません。受け付けずに、予約の患者を確かめてください/)).toBeTruthy()
    fireEvent.change(birth, { target: { value: '19800101' } })
    expect(within(step).getByText(/この患者と合っています/)).toBeTruthy()
    expect(submit().disabled).toBe(false)
    fireEvent.click(submit())

    await waitFor(() => expect(posts(calls).some((c) => c.url === '/api/encounters')).toBe(true))
    const body = posts(calls).find((c) => c.url === '/api/encounters')?.body
    expect(body?.appointmentId).toBe('a-1')
    expect(body?.patientId).toBe('p-1')
    expect(body?.revertNoShow).toBe(false)
  })

  it('HZ-205：印のない患者には生年月日の欄を出さず、「本人の確かめ」の一文だけにする', async () => {
    fakeServer({ daily: () => json(listBody([todays])) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12340/)
    click('患者を開いて受け付ける', band())
    const step = await screen.findByRole('region', { name: /受付を作る/ })
    expect(within(step).queryByLabelText(/来院した方の生年月日/)).toBeNull()
    expect(within(step).getByText(/本人の確かめ：/)).toBeTruthy()
  })

  it('HZ-205：409 appointment-patient-mismatch は文を出して段を閉じ、別の患者に黙って切り替えない（帯2は開いている患者のまま）', async () => {
    fakeServer({
      daily: () => json(listBody([todays])),
      post: (url) => (url === '/api/encounters' ? problem(409, 'appointment-patient-mismatch') : undefined),
    })
    renderWorkspace()
    await openAppointments()
    selectRow(/12340/)
    click('患者を開いて受け付ける', band())
    const step = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(within(step).getByLabelText('再診'))
    fireEvent.click(within(step).getByRole('button', { name: /^受け付ける$/ }))

    expect(await screen.findByText(/開いている患者と、予約の患者が違います。受け付けていません。予約一覧から、予約の患者を開き直してください/)).toBeTruthy()
    expect(screen.queryByRole('region', { name: /受付を作る/ })).toBeNull()
    expect(screen.getByRole('heading', { name: /基本情報：架空　太郎/ })).toBeTruthy()
  })

  it('HZ-201：来院せずの予約から受け付けるときは、段に「来院せずを戻して受け付けます」を出し、ボタンを［来院せずを戻して受け付ける］にして revertNoShow = true で送る（ダイアログを重ねない）', async () => {
    const calls = fakeServer({ daily: () => json(listBody([apptRow(taro, { appointmentId: 'a-1', status: 'noshow', lastSequence: 3 })])) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12340/)
    click('来院せずを戻して受け付ける', band())
    const step = await screen.findByRole('region', { name: /受付を作る/ })
    expect(within(step).getByText(/この予約は「来院せず」になっています/)).toBeTruthy()
    fireEvent.click(within(step).getByLabelText('再診'))
    expect(screen.queryByRole('dialog')).toBeNull()
    fireEvent.click(within(step).getByRole('button', { name: '来院せずを戻して受け付ける' }))

    await waitFor(() => expect(posts(calls).some((c) => c.url === '/api/encounters')).toBe(true))
    expect(posts(calls).find((c) => c.url === '/api/encounters')?.body?.revertNoShow).toBe(true)
  })

  it('HZ-204：画面C の［受付する］から開いたとき、本日の予約があれば「どれで受け付けますか」を選ぶまで受け付けられない（予約なしで受け付けるも選択肢）', async () => {
    const calls = fakeServer({
      patientAppointments: () => json({ serverToday: '2026-12-06', items: [apptRow(taro, { appointmentId: 'a-1' }), apptRow(taro, { appointmentId: 'a-2', startTime: '14:00', kind: 'nutrition_guidance' })] }),
    })
    renderWorkspace()
    nav(/患者を探す/)
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12340' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    click('受付する')

    const step = await screen.findByRole('region', { name: /受付を作る/ })
    expect(within(step).getByText(/この患者には本日の予約があります。どれで受け付けますか/)).toBeTruthy()
    const choices = within(step).getAllByRole('radio', { name: /予約で受け付ける|予約なしで受け付ける/ }) as HTMLInputElement[]
    expect(choices).toHaveLength(3)
    expect(choices.every((c) => !c.checked)).toBe(true) // 最初はどれも選んでいない
    fireEvent.click(within(step).getByLabelText('再診'))
    expect((within(step).getByRole('button', { name: /^受け付ける$/ }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(choices[0])
    expect((within(step).getByRole('button', { name: /^受け付ける$/ }) as HTMLButtonElement).disabled).toBe(false)
    expect(posts(calls).filter((c) => c.url === '/api/encounters')).toHaveLength(0)
  })

  it('13.2：患者Aの予約の読み出しが遅れて届いても、患者Bを開いた後のBの画面にAの予約や選択肢を出さない', async () => {
    const slow = deferred<Response>()
    const calls = fakeServer({
      patientAppointments: (id) => (id === 'p-1' ? slow.promise : json({ serverToday: '2026-12-06', items: [] })),
    })
    renderWorkspace()
    for (const [number, id] of [['12340', '0012340'], ['12381', '0012381']] as const) {
      nav(/患者を探す/)
      fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: number } })
      fireEvent.click(screen.getByRole('button', { name: '探す' }))
      fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${id}`) }), { key: 'Enter' })
      await screen.findByRole('heading', { name: /基本情報：架空　(太郎|次郎)/ })
    }
    expect(screen.getByRole('heading', { name: /基本情報：架空　次郎/ })).toBeTruthy()
    expect(calls.some((c) => c.url.startsWith('/api/patients/p-1/appointments'))).toBe(true) // Aの予約を実際に頼んでいた（頼んでいなければ、この試験は何も確かめない）

    await act(async () => {
      slow.resolve(json({ serverToday: '2026-12-06', items: [apptRow(taro, { appointmentId: 'a-late', startTime: '15:45' })] }))
    })

    expect(screen.queryByText(/15:45/)).toBeNull() // Aの予約が、Bの帯2の下に出ていない
  })
})

describe('来院せずと取り消しの区別（13.7・13.8。HZ-201、REQ-101 の7）', () => {
  const booked = apptRow(jiro, { appointmentId: 'a-od', serviceDate: '2026-12-01', overdue: true, lastSequence: 4 })

  it('HZ-201：来院せずにするのダイアログは別の見出し・本文・実行ボタンで、取り消しとの使い分けを書く。Enter 1回では実行せず、本文に patientId と expectedSequence を送る', async () => {
    const calls = fakeServer({ daily: () => json(listBody([booked])) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12381/)
    click('来院せずにする', band())

    const dialog = await screen.findByRole('dialog', { name: /来院せずにする/ })
    expect(within(dialog).getByText(/予約の日に来院しなかったことを記録します/)).toBeTruthy()
    expect(within(dialog).getByText(/予約を取り消す/)).toBeTruthy() // 使い分けの文
    expect(within(dialog).getByText(/0012381/)).toBeTruthy() // 対象の患者
    fireEvent.keyDown(dialog, { key: 'Enter' })
    expect(posts(calls)).toHaveLength(0)
    fireEvent.click(within(dialog).getByRole('button', { name: '来院せずにする' }))

    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0].url).toBe('/api/appointments/a-od/no-show')
    expect(posts(calls)[0].body).toMatchObject({ patientId: 'p-5', expectedSequence: 4 })
  })

  it('HZ-201：予約日を過ぎた予約の取り消しでは、注意の枠で「来院しなかったのなら来院せず」と知らせ、［来院せずにするに切り替える］で来院せずのダイアログに移る。明日以降の予約には枠を出さない', async () => {
    fakeServer({ daily: () => json(listBody([booked])) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12381/)
    click('予約を取り消す', band())

    const dialog = await screen.findByRole('dialog', { name: /予約を取り消す/ })
    expect(within(dialog).getByText(/予約の日に来院しなかったのなら、取り消しでなく「来院せず」にします/)).toBeTruthy()
    click('来院せずにするに切り替える', dialog)
    expect(await screen.findByRole('dialog', { name: /来院せずにする/ })).toBeTruthy()
    cleanup()

    fakeServer({ daily: () => json(listBody([apptRow(jiro, { serviceDate: '2026-12-11' })], { date: '2026-12-11' })) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12381/)
    click('予約を取り消す', band())
    const later = await screen.findByRole('dialog', { name: /予約を取り消す/ })
    expect(within(later).queryByText(/来院せず」にします/)).toBeNull()
  })

  it('HZ-201：取り消しは理由の種類（4つ。既定なし）を選ぶまで押せず、「その他」は理由の文も要る。送る本文に cancelReasonKind を入れる', async () => {
    const calls = fakeServer({ daily: () => json(listBody([apptRow(jiro, { serviceDate: '2026-12-11' })], { date: '2026-12-11' })) })
    renderWorkspace()
    await openAppointments()
    selectRow(/12381/)
    click('予約を取り消す', band())
    const dialog = await screen.findByRole('dialog', { name: /予約を取り消す/ })
    const submit = () => within(dialog).getByRole('button', { name: '取り消す' }) as HTMLButtonElement
    const radios = within(dialog).getAllByRole('radio') as HTMLInputElement[]

    expect(radios.map((r) => r.labels?.[0]?.textContent)).toEqual(['患者の都合', '医療機関の都合', '登録の誤り', 'その他'])
    expect(radios.every((r) => !r.checked)).toBe(true)
    expect(submit().disabled).toBe(true)
    expect(within(dialog).getByText(/理由の種類を選ぶと［?取り消す］?を押せます/)).toBeTruthy()
    fireEvent.click(radios[3]) // その他
    expect(submit().disabled).toBe(true) // 理由の文が空
    fireEvent.change(within(dialog).getByLabelText(/理由/), { target: { value: '架空の理由' } })
    expect(submit().disabled).toBe(false)
    fireEvent.click(radios[2]) // 登録の誤り
    expect(within(dialog).getByText(/別の患者で予約していたときは、正しい患者を開いて予約を作り直してください/)).toBeTruthy()
    fireEvent.click(submit())

    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0].url).toBe('/api/appointments/a-p-5/cancel')
    expect(posts(calls)[0].body).toMatchObject({ patientId: 'p-5', cancelReasonKind: 'entered_in_error' })
  })

  it('HZ-201：409 appointment-arrived は取り消せない理由と受付の取消の道を文で出す。409 appointment-changed は今の状態を出して一覧を読み直す', async () => {
    const calls = fakeServer({
      daily: () => json(listBody([apptRow(jiro, { serviceDate: '2026-12-11' })], { date: '2026-12-11' })),
      post: (url) => (url.endsWith('/cancel') ? problem(409, 'appointment-arrived', { encounterId: 'e-9' }) : undefined),
    })
    renderWorkspace()
    await openAppointments()
    selectRow(/12381/)
    click('予約を取り消す', band())
    const dialog = await screen.findByRole('dialog', { name: /予約を取り消す/ })
    fireEvent.click(within(dialog).getAllByRole('radio')[0])
    fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))

    expect(await screen.findByText(/この予約は来院済みのため取り消せません。受付が誤りなら、受付一覧で受付を取り消してください/)).toBeTruthy()
    expect(calls.filter((c) => c.url.startsWith('/api/appointments') && c.method === 'GET').length).toBeGreaterThanOrEqual(1)
  })

  it('REQ-101-7：二度押しで同じ操作を2回送らない（送信の間はボタンを押せない）', async () => {
    const hold = deferred<Response>()
    const calls = fakeServer({
      daily: () => json(listBody([apptRow(jiro, { appointmentId: 'a-od', serviceDate: '2026-12-01', overdue: true })])),
      post: (url) => (url.endsWith('/no-show') ? hold.promise : undefined),
    })
    renderWorkspace()
    await openAppointments()
    selectRow(/12381/)
    click('来院せずにする', band())
    const dialog = await screen.findByRole('dialog', { name: /来院せずにする/ })
    const button = within(dialog).getByRole('button', { name: '来院せずにする' })
    fireEvent.click(button)
    fireEvent.click(button)

    expect(posts(calls).filter((c) => c.url.endsWith('/no-show'))).toHaveLength(1)
    await act(async () => {
      hold.resolve(json({ appointmentId: 'a-od', status: 'noshow', lastSequence: 2 }))
    })
  })
})

describe('予約を作る：電話の本人の確かめ（13.5。HZ-205）', () => {
  async function openPatientForAppointment(p: Patient) {
    nav(/患者を探す/)
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: p.patientNumber } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID 00${p.patientNumber}`) }), { key: 'Enter' })
    await screen.findByRole('heading', { name: new RegExp(`基本情報：${p.name}`) })
    click('予約を作る')
    return screen.findByRole('region', { name: /予約を作る/ })
  }

  it('HZ-205：同じ読みの患者がいる患者では、聞いた生年月日を入れるまで［予約する］を押せず、合わなければ［患者を探し直す］つきの文を出す', async () => {
    fakeServer({ patients: [taro1Same, taro2] })
    renderWorkspace()
    const step = await openPatientForAppointment(taro1Same)

    const submit = () => within(step).getByRole('button', { name: '予約する' }) as HTMLButtonElement
    const heard = within(step).getByLabelText(/聞いた生年月日/)
    fireEvent.change(heard, { target: { value: '19750505' } })
    expect(within(step).getByText(/開いている患者の生年月日（1980\/01\/01）と合いません。別の患者かもしれません/)).toBeTruthy()
    expect(within(step).getByRole('button', { name: '患者を探し直す' })).toBeTruthy()
    expect(submit().disabled).toBe(true)
    fireEvent.change(heard, { target: { value: '19800101' } })
    expect(within(step).getByText(/この患者と合っています/)).toBeTruthy()
  })

  it('HZ-205：印のない患者には「聞いた生年月日」の欄を出さない。予約の日は今日より前を送る前に止める', async () => {
    const calls = fakeServer()
    renderWorkspace()
    const step = await openPatientForAppointment(jiro)

    expect(within(step).queryByLabelText(/聞いた生年月日/)).toBeNull()
    fireEvent.change(within(step).getByLabelText(/予約の日/), { target: { value: '20261201' } })
    fireEvent.click(within(step).getByRole('button', { name: '予約する' }))
    expect(within(step).getByText(/今日より前の日には予約できません/)).toBeTruthy()
    expect(posts(calls).filter((c) => c.url === '/api/appointments')).toHaveLength(0)
  })

  it('HZ-205：作った後の知らせの識別情報と印は、201 の応答の値で出す。応答の患者が開いている患者と違えば誤りの形で知らせる', async () => {
    fakeServer({
      post: (url) =>
        url === '/api/appointments'
          ? json({ appointmentId: 'a-new', status: 'booked', lastSequence: 1, patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false }, 201)
          : undefined,
    })
    renderWorkspace()
    const step = await openPatientForAppointment(jiro)
    fireEvent.change(within(step).getByLabelText(/予約の日/), { target: { value: '20261211' } })
    fireEvent.change(within(step).getByLabelText(/開始/), { target: { value: '10:00' } })
    fireEvent.change(within(step).getByLabelText(/長さ/), { target: { value: '15' } })
    fireEvent.click(within(step).getByLabelText('内科'))
    fireEvent.click(within(step).getByLabelText('診察'))
    fireEvent.click(within(step).getByRole('button', { name: '予約する' }))

    expect(await screen.findByText(/予約した患者が、開いている患者と違います。予約を確かめてください/)).toBeTruthy()
  })

  // #387 の画面のレビュー（M2）で足した：API は既にある予約を配列 existingAppointments で返す（AppointmentEndpoints の SameDayConflictAsync）。
  it('REQ-101-5（#387 で足した）：409 same-day-appointment-exists の知らせに、既にある予約の時刻と種類を全件出し、「注意：」を重ねず、フォーカスを知らせに移す。［それでも予約する］は同じ requestId と sameDayAcknowledged=true で送る', async () => {
    let n = 0
    const calls = fakeServer({
      post: (url) => {
        if (url !== '/api/appointments') return undefined
        n += 1
        return n === 1
          ? problem(409, 'same-day-appointment-exists', {
              existingAppointments: [
                { appointmentId: 'a-x', startTime: '10:00', kind: 'consultation' },
                { appointmentId: 'a-y', startTime: '14:00', kind: 'nutrition_guidance' },
              ],
            })
          : json({ appointmentId: 'a-new', status: 'booked', lastSequence: 1, patientId: 'p-5', patientNumber: '12381', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1990-02-02', age: 36, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false }, 201)
      },
    })
    renderWorkspace()
    const step = await openPatientForAppointment(jiro)
    fireEvent.change(within(step).getByLabelText(/予約の日/), { target: { value: '20261211' } })
    fireEvent.change(within(step).getByLabelText(/開始/), { target: { value: '16:00' } })
    fireEvent.change(within(step).getByLabelText(/長さ/), { target: { value: '15' } })
    fireEvent.click(within(step).getByLabelText('内科'))
    fireEvent.click(within(step).getByLabelText('検査のみ'))
    fireEvent.click(within(step).getByRole('button', { name: '予約する' }))

    const notice = await within(step).findByText(/すでに予約があります/)
    expect(notice.textContent).toContain('この患者には、2026/12/11（金）にすでに予約があります：10:00 診察、14:00 栄養指導。')
    const box = notice.closest('[tabindex="-1"]')
    expect(box).not.toBeNull()
    expect(box?.textContent).not.toContain('注意：注意：')
    // フォーカスは知らせを描いた後の effect で移る。findByText は描いた時点（effect の前）で解けることがあるので、
    // 移った状態を条件として待つ（#451。並行負荷で effect が遅れると、患者の見出しにフォーカスが残ったまま見ていた）。
    await waitFor(() => expect(document.activeElement).toBe(box))
    // 知らせにフォーカスがあるまま Enter を押しても送らない（読まずに［それでも予約する］にしない）
    fireEvent.keyDown(box as Element, { key: 'Enter' })
    expect(posts(calls).filter((c) => c.url === '/api/appointments')).toHaveLength(1)

    fireEvent.click(within(step).getByRole('button', { name: 'それでも予約する' }))
    await waitFor(() => expect(posts(calls).filter((c) => c.url === '/api/appointments')).toHaveLength(2))
    const [first, second] = posts(calls).filter((c) => c.url === '/api/appointments')
    expect(first.body).toMatchObject({ sameDayAcknowledged: false })
    expect(second.body).toMatchObject({ sameDayAcknowledged: true, requestId: first.body?.requestId })
    expect(await screen.findByText(/予約しました：2026\/12\/11（金） 16:00/)).toBeTruthy()
  })
})

describe('予約と受付の食い違い・受付の取消（13.10・13.12。HZ-206）', () => {
  it('HZ-206：食い違いの行は「要確認：受付と食い違い（予約は来院）」の注意の枠で、予約の操作を出さず、管理者に知らせる文を出す。件数を0件でも出す', async () => {
    fakeServer({ daily: () => json(listBody([apptRow(taro, { status: 'arrived', encounterMismatch: true, encounterId: 'e-1' })], { mismatchCount: 1 })) })
    renderWorkspace()
    await openAppointments()

    expect(screen.getByText(/受付と食い違いのある予約 1件/)).toBeTruthy()
    const row = screen.getAllByRole('row')[1]
    expect(within(row).getByText('要確認：受付と食い違い（予約は来院）')).toBeTruthy()
    expect(within(row).getByText('要確認：受付と食い違い（予約は来院）').closest('[data-mark]')?.getAttribute('data-mark')).toBe('caution') // 注意の枠（#823 の画面の設計 8節）
    selectRow(/12340/)
    const names = within(band()).getAllByRole('button').map((b) => b.textContent)
    expect(names).not.toContain('来院せずにする')
    expect(names).not.toContain('予約を取り消す')
    expect(names).toContain('患者を開く')
    expect(within(band()).getByText(/この予約は画面からは直せません。管理者に知らせてください/)).toBeTruthy()
  })

  const fromAppointment = (restored: string | null): Server & { encounters: Appt[] } => ({
    encounters: [
      {
        encounterId: 'e-1',
        status: 'accepted',
        patientId: 'p-1',
        patientNumber: '12340',
        name: '架空　太郎',
        nameKana: 'カクウ　タロウ',
        birthDate: '1980-01-01',
        age: 46,
        sex: 'male',
        hasSameKana: false,
        hasActiveIdentityLink: false,
        acceptedAt: '2026-12-06T00:02:00Z',
        department: options.departments[0],
        attendingPhysician: doctor,
        visitKind: 'return',
        appointmentId: 'a-1',
        billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false },
      },
    ],
    post: (url: string) => (url === '/api/encounters/e-1/cancel' ? json({ encounterId: 'e-1', status: 'cancelled', restoredAppointmentId: restored }) : undefined),
  })

  it('HZ-206：予約から作った受付の取消では、取り消す前に「予約は予約済みに戻ります」を出し、取り消した後に「結び付いていた予約を予約済みに戻しました」を残す', async () => {
    fakeServer(fromAppointment('a-1'))
    renderWorkspace()
    nav('受付一覧')
    await screen.findByText(/時点の内容/)
    fireEvent.click(screen.getByRole('row', { name: /12340/ }))
    click('受付を取り消す', band())
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/予約は『?予約済み』?に戻ります（予約は取り消されません）/)).toBeTruthy()
    fireEvent.change(within(dialog).getByLabelText(/理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: /^取消にする$/ }))

    expect(await screen.findByText(/結び付いていた予約を予約済みに戻しました/)).toBeTruthy()
  })

  it('HZ-206：予約から作った受付なのに restoredAppointmentId が null のときは、受付の取消は成功として出し、注意の枠で「要確認」を出す（予約が戻ったと言わない）', async () => {
    fakeServer(fromAppointment(null))
    renderWorkspace()
    nav('受付一覧')
    await screen.findByText(/時点の内容/)
    fireEvent.click(screen.getByRole('row', { name: /12340/ }))
    click('受付を取り消す', band())
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText(/理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: /^取消にする$/ }))

    expect(await screen.findByText(/要確認：受付は取り消しましたが、結び付いていた予約を予約済みに戻せませんでした/)).toBeTruthy()
    expect(screen.queryByText(/結び付いていた予約を予約済みに戻しました/)).toBeNull()
  })

  it('HZ-206：予約なしの受付の取消には、予約が戻る文も「要確認」も出さない', async () => {
    const server = fromAppointment(null)
    server.encounters[0] = { ...server.encounters[0], appointmentId: null }
    fakeServer(server)
    renderWorkspace()
    nav('受付一覧')
    await screen.findByText(/時点の内容/)
    fireEvent.click(screen.getByRole('row', { name: /12340/ }))
    click('受付を取り消す', band())
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).queryByText(/予約は『?予約済み』?に戻ります/)).toBeNull()
    fireEvent.change(within(dialog).getByLabelText(/理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: /^取消にする$/ }))
    await screen.findByText(/取り消しました|取消しました/)
    expect(screen.queryByText(/要確認：受付は取り消しましたが/)).toBeNull()
  })
})

describe('管理栄養士（13.11 の11、REQ-107）', () => {
  it('REQ-107：管理栄養士には「栄養指導の予約だけを表示しています」を出し、受付の操作を出さない', async () => {
    fakeServer({ daily: () => json(listBody([apptRow(jiro, { kind: 'nutrition_guidance' })])) })
    renderWorkspace(['patient.basic.read', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view'])
    await openAppointments()

    expect(screen.getByText(/栄養指導の予約だけを表示しています/)).toBeTruthy()
    selectRow(/12381/)
    expect(within(band()).queryByRole('button', { name: /受け付ける/ })).toBeNull()
  })
})

// ---- 臨床安全レビューの必須指摘への足し分（PR #381。テスト担当による試験の直し） ----

describe("選んだ行に操作が向かう（13.14・UI-3-10。HZ-201・HZ-205。複数行・同じ読みの行）", () => {
  // 同じ読みの2人（taro1Same・taro2）と別の1人（jiro）。2行目（taro2）を選ぶ。先頭行や添字の取り違えを落とすため、行は3つ。
  const overdue = (p: Patient, id: string, time: string) =>
    apptRow(p, {
      appointmentId: id,
      serviceDate: "2026-12-01",
      startTime: time,
      overdue: true,
      lastSequence: 4,
    });
  const todayRows = () => [
    apptRow(taro1Same, {
      appointmentId: "a-first",
      startTime: "09:00",
      hasSameKana: true,
    }),
    apptRow(taro2, { appointmentId: "a-second", startTime: "10:00" }),
    apptRow(jiro, { appointmentId: "a-third", startTime: "11:00" }),
  ];

  it("UI-3-10：2行目（同じ読みの別の患者）を選ぶと、操作の帯に2行目の患者ID・氏名・時刻が出て、1行目・3行目の患者は出ない", async () => {
    fakeServer({
      patients: [taro1Same, taro2, jiro],
      daily: () => json(listBody(todayRows())),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12357/);

    const text = band().textContent ?? "";
    expect(text).toContain("0012357");
    expect(text).toContain("架空　太朗");
    expect(text).toContain("10:00");
    expect(text).not.toContain("0012340");
    expect(text).not.toContain("0012381");
  });

  it("HZ-201：2行目を選んで［来院せずにする］を押すと、ダイアログに2行目の患者が出て、POST の URL の appointmentId と本文の patientId が2行目のもの", async () => {
    const calls = fakeServer({
      patients: [taro1Same, taro2, jiro],
      daily: () =>
        json(
          listBody([
            overdue(taro1Same, "a-first", "09:00"),
            overdue(taro2, "a-second", "10:00"),
            overdue(jiro, "a-third", "11:00"),
          ]),
        ),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12357/);
    click("来院せずにする", band());
    const dialog = await screen.findByRole("dialog", {
      name: /来院せずにする/,
    });
    expect(within(dialog).getByText(/0012357/)).toBeTruthy();
    expect(within(dialog).queryByText(/0012340/)).toBeNull();
    expect(within(dialog).queryByText(/0012381/)).toBeNull();
    fireEvent.click(
      within(dialog).getByRole("button", { name: "来院せずにする" }),
    );

    await waitFor(() => expect(posts(calls)).toHaveLength(1));
    expect(posts(calls)[0].url).toBe("/api/appointments/a-second/no-show");
    expect(posts(calls)[0].body).toMatchObject({
      patientId: "p-2",
      expectedSequence: 4,
    });
  });

  it("HZ-201：最後の行を選んで［予約を取り消す］を押すと、ダイアログに最後の行の患者（患者ID・氏名）が出て、POST の先と本文の patientId が最後の行のもの", async () => {
    const calls = fakeServer({
      patients: [taro1Same, taro2, jiro],
      daily: () =>
        json(
          listBody(
            todayRows().map((r) => ({ ...r, serviceDate: "2026-12-11" })),
            { date: "2026-12-11" },
          ),
        ),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12381/);
    click("予約を取り消す", band());
    const dialog = await screen.findByRole("dialog", {
      name: /予約を取り消す/,
    });
    expect(within(dialog).getByText(/0012381/)).toBeTruthy(); // 取り消しのダイアログにも対象の患者を出す
    expect(within(dialog).getByText(/架空\s次郎/)).toBeTruthy();
    expect(within(dialog).queryByText(/0012357/)).toBeNull();
    fireEvent.click(within(dialog).getAllByRole("radio")[0]);
    fireEvent.click(within(dialog).getByRole("button", { name: "取り消す" }));

    await waitFor(() => expect(posts(calls)).toHaveLength(1));
    expect(posts(calls)[0].url).toBe("/api/appointments/a-third/cancel");
    expect(posts(calls)[0].body).toMatchObject({ patientId: "p-5" });
  });

  it("HZ-205：2行目を選んで［患者を開いて受け付ける］を押すと、開く患者（帯2・見出し）と /api/encounters の appointmentId・patientId が2行目のもの", async () => {
    const calls = fakeServer({
      patients: [taro1Same, taro2, jiro],
      daily: () => json(listBody(todayRows())),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12357/);
    click("患者を開いて受け付ける", band());
    const step = await screen.findByRole("region", { name: /受付を作る/ });

    expect(
      screen.getByRole("heading", { name: /基本情報：架空　太朗/ }),
    ).toBeTruthy();
    expect(within(step).getByText(/0012357/)).toBeTruthy();
    expect(
      within(step).getByText(/結び付ける予約：本日 10:00〜10:15/),
    ).toBeTruthy();
    expect(calls.some((c) => /^\/api\/patients\/p-1(\?|$)/.test(c.url))).toBe(false); // 1行目の患者は開かない
    fireEvent.click(within(step).getByLabelText("再診"));
    fireEvent.change(within(step).getByLabelText(/来院した方の生年月日/), {
      target: { value: "19750505" },
    });
    fireEvent.click(within(step).getByRole("button", { name: /^受け付ける$/ }));

    await waitFor(() =>
      expect(posts(calls).some((c) => c.url === "/api/encounters")).toBe(true),
    );
    const body = posts(calls).find((c) => c.url === "/api/encounters")?.body;
    expect(body?.appointmentId).toBe("a-second");
    expect(body?.patientId).toBe("p-2");
  });

  it("UI-3-10：操作の後の読み直しで行の並びが変わり、選んでいた行が無くなっても、選んだ位置（添字）が残って別の予約の操作の帯が出ない", async () => {
    let reloaded = false;
    fakeServer({
      patients: [taro, taro2, jiro],
      daily: () =>
        json(
          listBody(
            reloaded
              ? [
                  overdue(jiro, "a-third", "11:00"),
                  overdue(taro, "a-first", "09:00"),
                ]
              : [
                  overdue(taro, "a-first", "09:00"),
                  overdue(taro2, "a-second", "10:00"),
                  overdue(jiro, "a-third", "11:00"),
                ],
          ),
        ),
      post: (url) => {
        if (url.endsWith("/no-show")) {
          reloaded = true;
          return json({
            appointmentId: "a-second",
            status: "noshow",
            lastSequence: 5,
          });
        }
        return undefined;
      },
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12357/);
    click("来院せずにする", band());
    const dialog = await screen.findByRole("dialog", {
      name: /来院せずにする/,
    });
    fireEvent.click(
      within(dialog).getByRole("button", { name: "来院せずにする" }),
    );

    await waitFor(() =>
      expect(screen.getAllByRole("row").slice(1)).toHaveLength(2),
    ); // 読み直した後の一覧
    const region = screen.queryByRole("region", { name: "選んだ行の操作" });
    if (region) {
      // 帯が残るなら、選んでいた予約（太朗）の結果だけを指す。読み直し後の1つ目・2つ目の行（次郎・太郎）の操作にはならない
      expect(region.textContent).not.toContain("0012381");
      expect(region.textContent).not.toContain("0012340");
    }
  });
});

describe("別の患者を開いたら、入力中の段を閉じる（13.2・13.6。REQ-204 の3、HZ-205）", () => {
  async function openByNumber(p: Patient) {
    nav(/患者を探す/);
    fireEvent.change(screen.getByLabelText("患者ID"), {
      target: { value: p.patientNumber },
    });
    fireEvent.click(screen.getByRole("button", { name: "探す" }));
    fireEvent.keyDown(
      await screen.findByRole("row", {
        name: new RegExp(`患者ID 00${p.patientNumber}`),
      }),
      { key: "Enter" },
    );
    await screen.findByRole("heading", {
      name: new RegExp(`基本情報：${p.name}`),
    });
  }

  // #387 の画面のレビュー（M1）で直した：もとは知らせなしに切り替わる形で書いていたが、UI-3-8（保存していない入力があれば、切り替える前に知らせる）と
  // 13.2 に合わせ、知らせが出て答えるまで切り替わらないことを確かめたうえで、［入力を捨てて移る］を選んでから、段が閉じる・入力を引き継がない・POST が0件を確かめる。
  // 確かめる中身は減らしていない（知らせの確かめが増えた）。
  it("13.2・UI-3-8：患者Aで［予約を作る］の段に入力している途中に患者Bを開こうとすると、切り替える前に知らせ、捨てて移ると予約を作る段が閉じ、Bで開き直した段にAの入力が残らず、予約の POST は0件", async () => {
    const calls = fakeServer();
    renderWorkspace();
    await openByNumber(taro);
    click("予約を作る");
    const stepA = await screen.findByRole("region", { name: /予約を作る/ });
    fireEvent.change(within(stepA).getByLabelText(/開始/), {
      target: { value: "10:00" },
    });
    fireEvent.change(within(stepA).getByLabelText(/予約の日/), {
      target: { value: "20261211" },
    });

    nav(/患者を探す/);
    const prompt = await screen.findByRole("dialog");
    expect(prompt.textContent).toContain("保存していない入力があります");
    expect(prompt.textContent).toContain(taro.name);
    // 答えるまでは切り替わらず、入力も残っている
    expect(screen.getByRole("region", { name: /予約を作る/ })).toBeTruthy();
    expect(
      (within(stepA).getByLabelText(/開始/) as HTMLInputElement).value,
    ).toBe("10:00");
    fireEvent.click(
      within(prompt).getByRole("button", { name: "入力を捨てて移る" }),
    );
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    await openByNumber(jiro);
    expect(screen.queryByRole("region", { name: /予約を作る/ })).toBeNull(); // 段が閉じている
    click("予約を作る");
    const stepB = await screen.findByRole("region", { name: /予約を作る/ });
    expect(
      (within(stepB).getByLabelText(/開始/) as HTMLInputElement).value,
    ).not.toBe("10:00"); // Aの入力を引き継がない
    expect(
      (within(stepB).getByLabelText(/予約の日/) as HTMLInputElement).value,
    ).not.toMatch(/20261211|2026-12-11/);
    expect(
      posts(calls).filter((c) => c.url === "/api/appointments"),
    ).toHaveLength(0);
  });

  it("#1363 受入条件1・2・HZ-110：［予約を作る］の段に入力があるあいだだけ、再読み込み・閉じる・戻るでブラウザの確かめが出る（段を開いただけ・捨てて移った後は出ない）", async () => {
    fakeServer();
    renderWorkspace();
    await openByNumber(taro);
    click("予約を作る");
    const step = await screen.findByRole("region", { name: /予約を作る/ });
    await expectNoAsk("予約を作る段を開いただけ");
    fireEvent.change(within(step).getByLabelText(/開始/), {
      target: { value: "10:00" },
    });
    await expectAsks("予約を作る段の入力");
    nav(/患者を探す/);
    fireEvent.click(
      within(await screen.findByRole("dialog")).getByRole("button", {
        name: "入力を捨てて移る",
      }),
    );
    await expectNoAsk("捨てて移った後");
  });

  it("13.2・UI-3-8（#387 で足した）：［予約を作る］の段を開いただけで何も入れていなければ、知らせを出さずに別の患者に切り替わり、段は閉じる", async () => {
    fakeServer();
    renderWorkspace();
    await openByNumber(taro);
    click("予約を作る");
    await screen.findByRole("region", { name: /予約を作る/ });
    await openByNumber(jiro);
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(screen.queryByRole("region", { name: /予約を作る/ })).toBeNull();
  });

  it("13.6：予約一覧から［患者を開いて受け付ける］で出した「予約から」の段は、別の患者を開くと閉じ、Bで［受付する］を押して出る段に Aの予約が「結び付ける予約」として残らない", async () => {
    fakeServer({
      daily: () => json(listBody([apptRow(taro, { appointmentId: "a-1" })])),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12340/);
    click("患者を開いて受け付ける", band());
    await screen.findByRole("region", { name: /受付を作る/ });

    await openByNumber(jiro);
    expect(screen.queryByRole("region", { name: /受付を作る/ })).toBeNull();
    click("受付する");
    const stepB = await screen.findByRole("region", { name: /受付を作る/ });
    expect(within(stepB).queryByText(/結び付ける予約/)).toBeNull();
    expect(within(stepB).queryByText(/0012340/)).toBeNull();
  });
});

describe("操作の帯：状態に合わない操作を出さない（13.4・13.10。推奨の指摘3・10）", () => {
  const names = () =>
    within(band())
      .getAllByRole("button")
      .map((b) => b.textContent);

  it("13.4：状態が来院の行（食い違いなし）の帯に［予約を取り消す］［来院せずにする］を出さない", async () => {
    fakeServer({
      daily: () =>
        json(
          listBody([apptRow(taro, { status: "arrived", encounterId: "e-1" })]),
        ),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12340/);
    expect(names()).not.toContain("予約を取り消す");
    expect(names()).not.toContain("来院せずにする");
  });

  it("HZ-206：食い違いの行が「予約済み・本日」（受付が取り消されて予約が戻ったのに別の受付がある形）でも、帯に受付・来院せず・取り消しの操作を出さない（同じ予約に2つ目の受付を作らせない）", async () => {
    fakeServer({
      daily: () =>
        json(
          listBody(
            [
              apptRow(taro, {
                status: "booked",
                encounterMismatch: true,
                mismatchEncounterId: "e-2",
              }),
            ],
            { mismatchCount: 1 },
          ),
        ),
    });
    renderWorkspace();
    await openAppointments();
    selectRow(/12340/);
    const labels = names().join("|");
    expect(labels).not.toMatch(/受け付ける/);
    expect(labels).not.toContain("来院せずにする");
    expect(labels).not.toContain("予約を取り消す");
  });
});

// ---- 実装のPR（#376）で足した試験：#381 のレビューの推奨と、実装で見つけた誤りの回帰（developer） ----

describe('実装で足した：同じ患者の2行・ダイアログを閉じた後の選び（13.14・UI-3-10。HZ-201）', () => {
  it('HZ-201：同じ患者に2行あるとき、2行目を選んで［来院せずにする］を押すと、ダイアログと POST が2行目の予約を指す（患者IDで照らしても、1行目と取り違えない）', async () => {
    const calls = fakeServer({
      daily: () =>
        json(
          listBody([
            apptRow(taro, { appointmentId: 'a-morning', serviceDate: '2026-12-01', startTime: '09:00', overdue: true, lastSequence: 2 }),
            apptRow(taro, { appointmentId: 'a-noon', serviceDate: '2026-12-01', startTime: '12:00', overdue: true, lastSequence: 7 }),
            apptRow(jiro, { appointmentId: 'a-other', serviceDate: '2026-12-01', startTime: '13:00', overdue: true }),
          ]),
        ),
    })
    renderWorkspace()
    await openAppointments()
    selectRow(/12:00〜12:15.*12340/)
    expect(band().textContent).toContain('12:00〜12:15')
    expect(band().textContent).not.toContain('09:00〜09:15')
    click('来院せずにする', band())
    const dialog = await screen.findByRole('dialog', { name: /来院せずにする/ })
    expect(within(dialog).getByText(/12:00〜12:15/)).toBeTruthy()
    expect(within(dialog).queryByText(/09:00〜09:15/)).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: '来院せずにする' }))

    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0].url).toBe('/api/appointments/a-noon/no-show')
    expect(posts(calls)[0].body).toMatchObject({ patientId: 'p-1', expectedSequence: 7 })
  })

  it('UI-3-10：初めに選んだ行（今の時刻に近い行）と別の行をクリックで選び、ダイアログを Esc で閉じても、選びが初めの行に戻らない（閉じた後のフォーカスの戻り先で選びが替わらない）', async () => {
    fakeServer({
      daily: () =>
        json(
          listBody([
            apptRow(taro, { appointmentId: 'a-first', startTime: '09:00' }),
            apptRow(jiro, { appointmentId: 'a-near', startTime: '10:45' }), // serverNow 10:42 に一番近い
          ]),
        ),
    })
    renderWorkspace()
    await openAppointments()
    selectRow(/10:45〜/) // 開いた直後はどの行も選ばれていないので、先に近い行を選ぶ（#1409）
    expect(band().textContent).toContain('0012381')
    selectRow(/09:00〜09:15/)
    click('来院せずにする', band())
    const dialog = await screen.findByRole('dialog', { name: /来院せずにする/ })
    fireEvent.keyDown(dialog, { key: 'Escape' })

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(band().textContent).toContain('0012340')
    expect(band().textContent).not.toContain('0012381')
  })
})

describe('実装で足した：画面Cの予約の節（13.5・13.12。HZ-206）', () => {
  it('HZ-206：患者の予約の節でも、食い違いの行は「要確認」の文字で出し、選んでも予約の操作を出さず、管理者に知らせる文を出す', async () => {
    fakeServer({
      patientAppointments: () =>
        json({ serverToday: '2026-12-06', items: [apptRow(taro, { appointmentId: 'a-1', status: 'arrived', encounterId: 'e-1', encounterMismatch: true })] }),
    })
    renderWorkspace()
    nav(/患者を探す/)
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12340' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })

    const row = await within(screen.getByRole('region', { name: '予約' })).findByRole('row', { name: /要確認：受付と食い違い（予約は来院）/ })
    fireEvent.click(row)
    const group = screen.getByRole('group', { name: '選んだ予約の操作' })
    expect(within(group).queryByRole('button')).toBeNull()
    expect(within(group).getByText(/この予約は画面からは直せません。管理者に知らせてください/)).toBeTruthy()
  })
})
