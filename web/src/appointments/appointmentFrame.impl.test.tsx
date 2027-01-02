// #823（予約を器に載せ替える）の実装で足した試験。受入テスト（appointmentFrame.acceptance.test.tsx）の外の振る舞いだけを置く。
// - 別の一覧（別の日・担当医・予約日を過ぎて未処理）の読み込みに失敗したとき、残っている行と、見出し・日付・担当医が食い違わない（HZ-010・HZ-201）
// - 窓で送ったときの 403 を、終わったように見せない
// - 送信中に窓を閉じて別の患者を選んだ後に応答が届いても、選んだ患者・開いている窓・選び直した日付が変わらない（HZ-010・HZ-201）
// - #1273：［予約する］を続けて押しても、替わった［それでも予約する］を押したことにならない（HZ-205）
// API の形は appointments.md 7.1節・8.1節（web/src/appointments/api.ts の型）のまま返す。架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const doctor2 = { staffId: 'd-2', displayName: '試験 二郎' }
const options = { departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [doctor, doctor2] }

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }
const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
const hanako: Patient = { patientId: 'p-3', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }

type Json = Record<string, unknown>
const appt = (p: Patient, over: Json = {}): Json => ({
  ...p,
  appointmentId: `a-${p.patientId}`,
  hasSameKana: false,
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
})
const day = (items: Json[], extra: Json = {}) => ({ serverToday: '2026-12-06', serverNow: '2026-12-06T01:42:00Z', date: '2026-12-06', overdueCount: 2, mismatchCount: 0, items, ...extra })

type Call = { method: string; url: string; body: Json | null }

function fakeServer(server: { list: (url: string, n: number) => Response | Promise<Response>; post?: (url: string, n: number) => Response | Promise<Response>; ofPatient?: Json[] }) {
  const calls: Call[] = []
  let lists = 0
  let sent = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ method, url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/reception/options') return json(options)
      if (method === 'POST') return server.post?.(url, sent++) ?? new Response('', { status: 404 })
      if (url.startsWith('/api/appointments')) return server.list(url, lists++)
      if (/^\/api\/patients\/[^/?]+\/appointments/.test(url)) return json({ serverToday: '2026-12-06', items: server.ofPatient ?? [] })
      if (url.startsWith('/api/encounters')) return json({ serviceDate: '2026-12-06', serverNow: '2026-12-06T01:42:00Z', items: [] })
      const p = [taro, hanako].find((x) => new RegExp(`^/api/patients/${x.patientId}(\\?|$)`).test(url))
      if (p === undefined) return new Response('', { status: 404 })
      return json({
        ...p,
        hasSameKana: false,
        hasActiveIdentityLink: false,
        demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: { staffId: 's-1', displayName: '試験 事務' } },
        postalCode: null,
        address: null,
        phone: null,
        registeredAt: '2026-12-01T00:00:00Z',
        registeredBy: { staffId: 's-1', displayName: '試験 事務' },
        identityLinks: [],
        pendingCorrectionReview: false,
        versions: [],
        identityLinkHistory: [],
      })
    }),
  )
  return calls
}

const permissions = ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view']
const session: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions, idleTimeoutSeconds: 600, environment: null }

async function openList() {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '予約一覧' }))
  await screen.findByText('10:42 時点の内容')
  await act(async () => {})
}

const listUrls = (calls: readonly Call[]) => calls.filter((c) => c.method === 'GET' && c.url.startsWith('/api/appointments')).map((c) => c.url)
const posts = (calls: readonly Call[]) => calls.filter((c) => c.method === 'POST')
/** 行を選ぶ（開いた直後・日を変えた後は、どの行も選ばれていない。#1409） */
const choose = (number: RegExp) => fireEvent.click(screen.getByRole('row', { name: number }))
const title = () => within(screen.getByRole('main')).getByRole('heading', { level: 1 }).textContent
const dateField = () => screen.getByLabelText('予約の日') as HTMLInputElement
const physicianField = () => screen.getByLabelText('担当医') as HTMLSelectElement
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const press = (b: HTMLElement) => {
  b.focus()
  fireEvent.click(b)
}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('#823 別の一覧の読み込みに失敗したとき、残っている行と見出し・日付・担当医が食い違わない（HZ-010・HZ-201。画面の設計の状態ごとの表示）', () => {
  const kept = '予約一覧を読み込めませんでした。通信を確かめて、もう一度選んでください。出ているのは、前に読んだ一覧（2026/12/06（日））です。'

  async function failAfter(change: () => void) {
    let down = true
    const calls = fakeServer({ list: (_url, n) => (n > 0 && down ? json({}, 500) : json(day([appt(taro), appt(hanako, { startTime: '14:00' })]))) })
    await openList()
    fireEvent.click(screen.getByRole('row', { name: /0012365/ })) // 2行目を選んでおく
    await act(async () => change())
    await screen.findByText(kept)
    await screen.findByText('10:42 時点の内容（読み直しに失敗）')
    // 出ているのは 12/06 の行。見出し・日付の欄・曜日・担当医も 12/06 のもので、選んでいた患者も変わらない
    expect(title()).toBe('予約一覧')
    expect(dateField().value).toBe('2026/12/06')
    expect(document.getElementById('appointments-date-hint')?.textContent).toBe('（日）')
    expect(physicianField().value).toBe('')
    expect(screen.queryByText(/だけを表示$/)).toBeNull()
    expect(screen.queryByRole('columnheader', { name: '予約の日' })).toBeNull()
    expect(band().textContent).toContain('0012365')
    // ［一覧を読み直す］は、出ている一覧を読み直す（失敗した方ではない）
    down = false
    press(screen.getByRole('button', { name: '一覧を読み直す' }))
    await screen.findByText('10:42 時点の内容')
    const urls = listUrls(calls)
    expect(urls).toHaveLength(3)
    expect(urls[2]).toBe(urls[0])
    expect(urls[1]).not.toBe(urls[0])
    expect(screen.queryByText(kept)).toBeNull()
    expect(band().textContent).toContain('0012365')
  }

  it('［次の日］に失敗', () => failAfter(() => press(screen.getByRole('button', { name: '次の日' }))))
  it('日付を打って Enter で失敗（打った日を欄に残さない）', () =>
    failAfter(() => {
      fireEvent.change(dateField(), { target: { value: '20261211' } })
      fireEvent.keyDown(dateField(), { key: 'Enter' })
    }))
  it('担当医を選んで失敗', () => failAfter(() => fireEvent.change(physicianField(), { target: { value: 'd-2' } })))
  it('［表示する］（予約日を過ぎて未処理）に失敗', () => failAfter(() => press(screen.getByRole('button', { name: '表示する' }))))

  it('予約日を過ぎて未処理の一覧から［日ごとの一覧に戻る］に失敗したら、見出しと列は未処理の一覧のまま', async () => {
    fakeServer({ list: (_url, n) => (n < 2 ? json(day([appt(taro, n === 0 ? {} : { serviceDate: '2026-12-01', overdue: true })], n === 0 ? {} : { date: null })) : json({}, 500)) })
    await openList()
    press(screen.getByRole('button', { name: '表示する' }))
    await screen.findByRole('columnheader', { name: '予約の日' })
    press(await screen.findByRole('button', { name: '日ごとの一覧に戻る' }))
    await screen.findByText(/出ているのは、前に読んだ一覧（予約日を過ぎて未処理）です。/)
    expect(title()).toBe('予約一覧：予約日を過ぎて未処理')
    expect(screen.getByRole('columnheader', { name: '予約の日' })).toBeTruthy()
    expect(screen.getByRole('button', { name: '日ごとの一覧に戻る' })).toBeTruthy()
  })

  it('UI-6-4：日付の誤りの文は、ボタンで別の日を読めたら消える', async () => {
    fakeServer({ list: () => json(day([appt(taro)])) })
    await openList()
    fireEvent.change(dateField(), { target: { value: '12/32' } })
    fireEvent.keyDown(dateField(), { key: 'Enter' })
    expect(dateField().getAttribute('aria-invalid')).toBe('true')
    press(screen.getByRole('button', { name: '今日' }))
    await screen.findByText('10:42 時点の内容')
    expect(dateField().getAttribute('aria-invalid')).toBeNull()
    expect(screen.queryByText('日付は 2026/12/06 か 20261206 の形で入れてください')).toBeNull()
  })
})

describe('#823 予約の窓で送ったときの 403（権限がない。画面の設計5節）', () => {
  it('来院せずにする：理由を窓の中に出し、窓を閉じず、「来院せずにしました」と出さない', async () => {
    const calls = fakeServer({ list: () => json(day([appt(taro)])), post: () => json({}, 403) })
    await openList()
    choose(/0012340/)
    press(within(band()).getByRole('button', { name: '来院せずにする' }))
    const dialog = await screen.findByRole('dialog', { name: '来院せずにする' })
    press(within(dialog).getByRole('button', { name: '来院せずにする' }))
    expect(await within(dialog).findByText(/権限がありません/)).toBeTruthy()
    expect(posts(calls)).toHaveLength(1)
    expect(screen.getByRole('dialog', { name: '来院せずにする' })).toBe(dialog)
    expect(screen.queryByText(/来院せずにしました/)).toBeNull()
  })
})

describe('#823 送信中に窓を閉じ、応答が後から届いても、選んだ患者・開いている窓・選び直した日付は変わらない（HZ-010・HZ-201）', () => {
  const windows = [
    { title: '来院せずにする', run: '来院せずにする', status: 'booked', result: 'noshow', done: /^来院せずにしました：患者ID 0012340 / },
    { title: '予約を取り消す', run: '取り消す', status: 'booked', result: 'cancelled', done: /^予約を取り消しました（登録の誤り）：患者ID 0012340 / },
    { title: '来院せずを戻す', run: '来院せずを戻す', status: 'noshow', result: 'booked', done: /^来院せずを戻しました：患者ID 0012340 / },
  ]
  type Window = (typeof windows)[number]

  const row = (number: RegExp) => screen.getByRole('row', { name: number })
  const openWindow = async (w: Window) => {
    press(within(band()).getByRole('button', { name: w.title }))
    return await screen.findByRole('dialog', { name: w.title })
  }

  /** 太郎の窓で実行を押し、応答を待つ間に Esc で窓を閉じたところまで。answer で応答を届ける。 */
  async function sentAndClosed(w: Window) {
    let answer: (r: Response) => void = () => undefined
    let lists = 0
    const calls = fakeServer({
      list: (url) => {
        lists++
        // 読み直しでは並びも入れ替える（花子が先）
        const items = [appt(taro, { status: lists === 1 ? w.status : w.result }), appt(hanako, { startTime: '14:00', status: w.status })]
        const asked = /date=(\d{4}-\d{2}-\d{2})/.exec(url)?.[1] ?? '2026-12-06'
        return json(day(lists === 1 ? items : items.reverse(), { date: asked }))
      },
      post: () => new Promise<Response>((resolve) => (answer = resolve)),
    })
    await openList()
    fireEvent.click(row(/0012340/))
    const dialog = await openWindow(w)
    if (w.title === '予約を取り消す') fireEvent.click(within(dialog).getByLabelText('登録の誤り'))
    press(within(dialog).getByRole('button', { name: w.run }))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0]?.body?.patientId).toBe('p-1')
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull()
    return { calls, answer: (r: Response) => act(async () => answer(r)) }
  }
  const ok = (w: Window) => json({ appointmentId: 'a-p-1', status: w.result, lastSequence: 2 })
  const settled = () => screen.findByText('10:42 時点の内容')

  const bandIsHanako = () => {
    expect(band().textContent).toContain('0012365')
    expect(band().textContent).toContain('試験　花子')
    expect(band().textContent).not.toContain('0012340')
    expect(row(/0012365/).getAttribute('aria-selected')).toBe('true')
  }

  for (const w of windows) {
    for (const how of ['クリック', '↓'] as const) {
      it(`${w.title}：${how}で別の患者を選んだ後に終わったと届いても、帯・［患者を開く］はその患者のまま`, async () => {
        const { calls, answer } = await sentAndClosed(w)
        if (how === 'クリック') fireEvent.click(row(/0012365/))
        else fireEvent.keyDown(row(/0012340/), { key: 'ArrowDown' })
        bandIsHanako()
        await answer(ok(w))
        expect(await screen.findByText(w.done)).toBeTruthy()
        await settled()
        expect(listUrls(calls)).toHaveLength(2)
        bandIsHanako()
        expect(document.activeElement).toBe(row(/0012365/))
        press(within(band()).getByRole('button', { name: '患者を開く' }))
        await waitFor(() => expect(calls.some((c) => c.url.startsWith('/api/patients/p-3'))).toBe(true))
        expect(calls.filter((c) => c.url.startsWith('/api/patients/p-1'))).toHaveLength(0)
      })
    }

    it(`${w.title}：別の患者の同じ窓を開いた後に届いても、その窓を閉じず、フォーカスも奪わない。その窓の実行は、その患者に送る`, async () => {
      const { calls, answer } = await sentAndClosed(w)
      fireEvent.click(row(/0012365/))
      const second = await openWindow(w)
      await answer(ok(w))
      expect(await screen.findByText(w.done)).toBeTruthy()
      await settled()
      expect(screen.getByRole('dialog', { name: w.title })).toBe(second)
      expect(second.textContent).toContain('0012365')
      expect(second.contains(document.activeElement)).toBe(true)
      bandIsHanako()
      if (w.title === '予約を取り消す') fireEvent.click(within(second).getByLabelText('登録の誤り'))
      press(within(second).getByRole('button', { name: w.run }))
      await waitFor(() => expect(posts(calls)).toHaveLength(2))
      expect(posts(calls)[1]?.url).toContain('/api/appointments/a-p-3/')
      expect(posts(calls)[1]?.body?.patientId).toBe('p-3')
    })
  }

  it('別の患者を選んだ後に断られたと届いても（409）、一覧を読み直し、選びはその患者のまま', async () => {
    const { calls, answer } = await sentAndClosed(windows[0])
    fireEvent.click(row(/0012365/))
    await answer(problem(409, 'appointment-changed', { appointmentStatus: 'arrived' }))
    await waitFor(() => expect(listUrls(calls)).toHaveLength(2))
    await settled()
    bandIsHanako()
    expect(screen.queryByText(/来院せずにしました/)).toBeNull()
  })

  it('日付の欄へ移っていたら、フォーカスを行へ移さない（打ちかけの日付が消えない）', async () => {
    const { answer } = await sentAndClosed(windows[0])
    fireEvent.click(row(/0012365/))
    act(() => dateField().focus())
    await answer(ok(windows[0]))
    await screen.findByText(windows[0].done)
    await settled()
    expect(document.activeElement).toBe(dateField())
    bandIsHanako()
  })

  it('［次の日］を読んでいる間に届いても、選び直した日を取り消さない', async () => {
    let answer: (r: Response) => void = () => undefined
    const calls = fakeServer({
      list: (url, n) => (n === 1 ? new Promise<Response>(() => undefined) : json(day([appt(n === 0 ? taro : hanako)], { date: /date=(\d{4}-\d{2}-\d{2})/.exec(url)?.[1] ?? '2026-12-06' }))),
      post: () => new Promise<Response>((resolve) => (answer = resolve)),
    })
    await openList()
    choose(/0012340/)
    const dialog = await openWindow(windows[0])
    press(within(dialog).getByRole('button', { name: '来院せずにする' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    fireEvent.keyDown(dialog, { key: 'Escape' })
    press(screen.getByRole('button', { name: '次の日' }))
    await waitFor(() => expect(listUrls(calls)).toHaveLength(2))
    await act(async () => answer(ok(windows[0])))
    await settled()
    const urls = listUrls(calls)
    expect(urls).toHaveLength(3)
    expect(urls[1]).toContain('date=2026-12-07')
    expect(urls[2]).toBe(urls[1])
    expect(dateField().value).toBe('2026/12/07')
    // 選び直した日の行が出て、前の日に選んでいた患者は帯に残らず、画面の側から別の患者も選ばない（#1409）
    expect(row(/0012365/).getAttribute('aria-selected')).toBe('false')
    expect(band().textContent).toBe('予約を選んでいません。一覧の行を選んでください。')
    expect(screen.getByText(windows[0].done)).toBeTruthy()
  })

  it('患者の基本情報の中の予約：別の予約の窓を開いた後に届いても、その窓を閉じない', async () => {
    let answer: (r: Response) => void = () => undefined
    const calls = fakeServer({
      list: () => json(day([appt(taro)])),
      post: () => new Promise<Response>((resolve) => (answer = resolve)),
      ofPatient: [appt(taro), appt(taro, { appointmentId: 'a-late', startTime: '15:00' })],
    })
    await openList()
    choose(/0012340/)
    press(within(band()).getByRole('button', { name: '患者を開く' }))
    await screen.findByRole('table', { name: 'これからの予約（日時の早い順）' })
    fireEvent.click(within(screen.getByRole('region', { name: '予約' })).getByRole('row', { name: /10:00/ }))
    const group = () => screen.getByRole('group', { name: '選んだ予約の操作' })
    press(within(group()).getByRole('button', { name: '来院せずにする' }))
    const first = await screen.findByRole('dialog', { name: '来院せずにする' })
    press(within(first).getByRole('button', { name: '来院せずにする' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    fireEvent.keyDown(first, { key: 'Escape' })
    fireEvent.click(within(screen.getByRole('region', { name: '予約' })).getByRole('row', { name: /15:00/ }))
    press(within(group()).getByRole('button', { name: '来院せずにする' }))
    const second = await screen.findByRole('dialog', { name: '来院せずにする' })
    await act(async () => answer(ok(windows[0])))
    expect(await screen.findByText(windows[0].done)).toBeTruthy()
    expect(screen.getByRole('dialog', { name: '来院せずにする' })).toBe(second)
    expect(second.textContent).toContain('15:00')
  })
})

describe('#1273 予約を作る：同じ日の予約があると断られた後の続けての押し（REQ-101-5・HZ-205）', () => {
  /** ［予約する］を1回押して、［それでも予約する］に替わったところまで。clock は performance.now() の差し替え。 */
  async function refused() {
    const clock = { now: 50_000 }
    vi.spyOn(performance, 'now').mockImplementation(() => clock.now)
    const calls = fakeServer({
      list: () => json(day([appt(taro)])),
      post: (_url, n) =>
        n === 0
          ? problem(409, 'same-day-appointment-exists', { existingAppointments: [{ appointmentId: 'a-x', startTime: '10:00', kind: 'consultation' }] })
          : json({ appointmentId: 'a-new', status: 'booked', lastSequence: 1, ...taro, hasSameKana: false, hasActiveIdentityLink: false }, 201),
    })
    await openList()
    choose(/0012340/)
    press(within(band()).getByRole('button', { name: '患者を開く' }))
    fireEvent.click(await screen.findByRole('button', { name: '予約を作る' }))
    const step = await screen.findByRole('region', { name: /予約を作る/ })
    await within(step).findByLabelText('内科')
    fireEvent.change(within(step).getByLabelText(/予約の日/), { target: { value: '20261211' } })
    fireEvent.change(within(step).getByLabelText(/開始/), { target: { value: '16:00' } })
    fireEvent.change(within(step).getByLabelText(/長さ/), { target: { value: '15' } })
    fireEvent.click(within(step).getByLabelText('内科'))
    fireEvent.click(within(step).getByLabelText('診察'))
    fireEvent.click(within(step).getByRole('button', { name: '予約する' }), { detail: 1 })
    const again = await within(step).findByRole('button', { name: 'それでも予約する' })
    return { calls, clock, step, again }
  }

  it('ダブルクリックの2回目（押した回数が2）も、少しおいた2回目・3回目も受けない。読んでから（1秒あけて）押すと、今までどおり1件送る', async () => {
    const { calls, clock, step, again } = await refused()
    clock.now += 150
    fireEvent.click(again, { detail: 2 })
    clock.now += 600
    fireEvent.click(again, { detail: 1 })
    clock.now += 600 // 替わってからは1秒を過ぎたが、受けなかった押しから続いている
    fireEvent.click(again, { detail: 1 })
    clock.now += 5000
    fireEvent.click(again, { detail: 2 }) // 時間がたっていても、ダブルクリックの2回目は受けない
    await act(async () => {})
    expect(posts(calls)).toHaveLength(1)
    expect(within(step).getByText(/すでに予約があります：10:00 診察/)).toBeTruthy()

    clock.now += 1000
    fireEvent.click(again, { detail: 1 })
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    expect(posts(calls)[1]?.body).toMatchObject({ sameDayAcknowledged: true, requestId: posts(calls)[0]?.body?.requestId })
    expect(await screen.findByText(/^予約しました：2026\/12\/11（金） 16:00/)).toBeTruthy()
  })

  it('キーボード：替わったとき、フォーカスは同じ描き直しの中で知らせへ移り、続けての Enter では送らない。ボタンまで進んで押すと、待たずに送れる', async () => {
    const { calls, step, again } = await refused()
    const box = within(step).getByText(/すでに予約があります/).closest('[tabindex="-1"]')
    expect(document.activeElement).toBe(box)
    fireEvent.keyDown(box as Element, { key: 'Enter' })
    await act(async () => {})
    expect(posts(calls)).toHaveLength(1)
    fireEvent.click(again, { detail: 0 })
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
  })
})
