// 受付の画面（#244。docs/specs/visit-flow.md 14.3〜14.5節）を、偽のAPIで確かめる。APIの形は visit-flow.md 7.1節。
// 患者・受付の取り違え（HZ-108）、状態の誤操作（HZ-109）、二重の受付に関わる流れを、受入条件の番号つきで残す。
// 架空の患者だけを使う。氏名・カナは、サーバーの保存の形（空白は全角の空白1つ）で返す。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import { attentionSummary, billingCell, waitingText } from './format'
import type { BillingView, EncounterRow } from './api'

const staff = { staffId: 's-1', displayName: '架空 事務' }
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; links?: { patientId: string; patientNumber: string; name: string }[] }

const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', sex: 'male' }
const hanako: Patient = {
  patientId: 'p-3',
  patientNumber: '12365',
  name: '架空　花子',
  nameKana: 'カクウ　ハナコ',
  birthDate: '1990-02-02',
  sex: 'female',
  links: [{ patientId: 'p-4', patientNumber: '12373', name: '架空　華子' }],
}
const hanako2: Patient = { patientId: 'p-4', patientNumber: '12373', name: '架空　華子', nameKana: 'カクウ　ハナコ', birthDate: '1990-02-03', sex: 'female' }

const notSubmitted: BillingView = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

function row(p: Patient, over: Partial<Record<string, unknown>> = {}) {
  return {
    encounterId: `e-${p.patientId}`,
    status: 'accepted',
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: '2026-12-04T00:02:00Z', // 09:02（Asia/Tokyo）
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: notSubmitted,
    ...over,
  }
}

const listBody = (items: unknown[], serverNow = '2026-12-04T01:42:00Z') => ({ serviceDate: '2026-12-04', serverNow, items })

const options = {
  departments: [
    { id: 'dep-1', code: '01', name: '内科' },
    { id: 'dep-3', code: '03', name: '糖尿病内科' },
  ],
  physicians: [doctor, { staffId: 'd-2', displayName: '架空 二郎' }],
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }

type Server = {
  patients?: Patient[]
  /** 受付一覧の GET の応答（呼ぶたびに先頭から使い、最後の1つを繰り返す）。 */
  lists?: (() => Response | Promise<Response>)[]
  creates?: (() => Response | Promise<Response>)[]
  cancels?: (() => Response | Promise<Response>)[]
}

function fakeServer(server: Server = {}) {
  const calls: Call[] = []
  const patients = server.patients ?? [taro, taro2, hanako, hanako2]
  const lists = server.lists ?? [() => json(listBody([]))]
  const detail = (p: Patient) => ({
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: (p.links ?? []).length > 0,
    demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
    postalCode: null,
    address: null,
    phone: null,
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: staff,
    identityLinks: (p.links ?? []).map((l) => ({
      linkId: `l-${l.patientId}`,
      otherPatient: { ...l, nameKana: 'カクウ　ハナコ', birthDate: '1990-02-03', sex: 'female' },
      reason: '架空の理由',
      createdAt: '2026-12-01T00:00:00Z',
      createdBy: staff,
      removal: null,
    })),
    pendingCorrectionReview: false,
    versions: [],
    identityLinkHistory: [],
  })
  let listIndex = 0
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/reception/options') return json(options)
    if (url === '/api/encounters' && method === 'GET') {
      const next = lists[Math.min(listIndex, lists.length - 1)]
      listIndex++
      return next()
    }
    if (url === '/api/encounters' && method === 'POST') {
      const next = server.creates?.shift()
      return next ? next() : json({ encounterId: 'e-new', status: 'accepted' }, 201)
    }
    if (url === '/api/encounters/e-new') {
      return json({ encounterId: 'e-new', patientId: 'p-1', serviceDate: '2026-12-04', acceptedAt: '2026-12-04T01:42:00Z', department: options.departments[0], attendingPhysician: doctor, visitKind: 'return', status: 'accepted' })
    }
    const cancel = /^\/api\/encounters\/([^/]+)\/cancel$/.exec(url)
    if (cancel) {
      const next = server.cancels?.shift()
      return next ? next() : json({ encounterId: cancel[1], status: 'cancelled' })
    }
    // 患者の本日の受付（#1302）。0件
    const today = /^\/api\/patients\/([^/?]+)\/encounters\/today/.exec(url)
    if (today) return json({ patientId: today[1], serviceDate: '2026-12-04', items: [] })
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET') {
      const p = patients.find((x) => x.patientId === m[1])
      return p ? json(detail(p)) : json({}, 404)
    }
    if (url === '/api/patients/search') {
      const n = Number((body ?? {}).patientNumber)
      return json({ results: patients.filter((p) => Number(p.patientNumber) === n).map((p) => ({ ...detail(p) })), truncated: false })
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

function renderWorkspace(permissions = clerk.permissions) {
  render(<Workspace session={{ ...clerk, permissions }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const nav = (name: RegExp | string) => fireEvent.click(within(navigation()).getByRole('button', { name }))
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })

async function openReception() {
  nav('受付一覧')
  await screen.findByText(/時点の内容/)
}

/** 受付一覧は、画面の側から行を選ばない（#1363 の【画面の設計】2節）。帯の操作を試す試験は、職員が先頭の行を選んだところから始める（ブラウザではクリックで行にフォーカスも移る）。 */
async function openReceptionAndPick() {
  await openReception()
  const first = screen.getAllByRole('row')[1] as HTMLElement
  act(() => first.focus())
  fireEvent.click(first)
}

async function openPatient(p: Patient) {
  nav(/患者を探す/)
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: p.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID 00${p.patientNumber}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name: new RegExp(`基本情報：${p.name}`) })
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('画面R1：受付一覧（REQ-105 の1・2、visit-flow.md 14.3節）', () => {
  it('REQ-105-1：各行に、その行の患者の識別情報と受付の項目を10列で出し、印は印のある行だけ文字で出す（HZ-108）', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { hasSameKana: true }),
              row(taro2, { encounterId: 'e-2', hasSameKana: true, acceptedAt: '2026-12-04T00:31:00Z', department: options.departments[1], visitKind: 'first', status: 'examination_finished' }),
              row(hanako, { encounterId: 'e-3', hasActiveIdentityLink: true, acceptedAt: '2026-12-04T00:40:00Z', status: 'cancelled' }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReceptionAndPick()

    const header = screen.getAllByRole('columnheader').map((h) => h.textContent)
    expect(header).toEqual(['受付・待ち', '患者ID', '氏名', 'カナ', '生年月日・性別', '会計連携', '診療科', '担当医', '来院', '状態'])
    const rows = screen.getAllByRole('row').slice(1)
    const cells = rows.map((r) => within(r).getAllByRole('cell').map((c) => c.textContent))
    // 選んでいる行（ここでは先頭）は、共通部品の表が患者ID の下に「選択中」を出す（visual-design.md 5.5節。先頭の列は受付と待ちの2段なので移した。#1310）
    expect(cells[0]).toEqual(['09:021時間40分', '0012340選択中', '架空　太郎同じ読みの患者あり', 'カクウ　タロウ', '1980/01/01満46歳・男', '―（診察の後）', '内科', '架空 一郎', '再診', '受付済み'])
    expect(cells[1]).toEqual(['09:311時間11分', '0012357', '架空　太朗同じ読みの患者あり', 'カクウ　タロウ', '1975/05/05満46歳・男', '未送信', '糖尿病内科', '架空 一郎', '初診', '診察終了'])
    // 取消の行：状態は「取消」、待ち時間と会計連携は「―」、灰系の行
    expect(cells[2]).toEqual(['09:40―', '0012365', '架空　花子同一人物の疑い', 'カクウ　ハナコ', '1990/02/02満46歳・女', '―', '内科', '架空 一郎', '再診', '取消'])
    // 灰系の行は共通部品の表の取消の行の形（#819 で載せ替え。今の cancelled-row の直接の色はやめた）。行の状態は「取消」のラベル（UI-4-3）
    expect(within(within(rows[2]).getAllByRole('cell')[9] as HTMLElement).getByText('取消').getAttribute('data-state')).toBe('voided')
    // 取り違えの印は共通部品の印（5.4節の形。VD-5-5）で、同じ読みの2人の両方の行と、同一人物の疑いの行に出る
    expect(within(rows[0]).getByText('同じ読みの患者あり').getAttribute('data-mark')).toBe('identity')
    expect(within(rows[1]).getByText('同じ読みの患者あり').getAttribute('data-mark')).toBe('identity')
    expect(within(rows[2]).getByText('同一人物の疑い').getAttribute('data-mark')).toBe('identity')
    expect(screen.getByText(/受付 3件（うち取消 1件）/)).toBeTruthy()
    expect(screen.getByText('2026/12/04（金）', { exact: false })).toBeTruthy()
  })

  it('REQ-105-1：待ち時間と「時点の内容」はサーバーの時刻で出し、端末の時計が違っても変わらない。読んだ後に画面の中で進めない', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2030-01-01T00:00:00Z') })
    fakeServer({ lists: [() => json(listBody([row(taro)], '2026-12-04T00:39:00Z'))] })
    renderWorkspace()
    await openReception()

    expect(screen.getByText('09:39 時点の内容')).toBeTruthy()
    // 待ち時間は「受付・待ち」のますの2段目（#1310）
    const cell = () => within(screen.getAllByRole('row')[1]).getAllByRole('cell')[0].lastElementChild?.textContent
    expect(cell()).toBe('37分')
    await act(async () => {
      vi.advanceTimersByTime(10 * 60 * 1000)
    })
    expect(cell()).toBe('37分')
  })

  it('空の日と読み込みの失敗を別の見た目にする（UI-6-10）。読み直しに失敗したら前の一覧に「読み直しに失敗」と出す', async () => {
    fakeServer({ lists: [() => json(listBody([]))] })
    renderWorkspace()
    await openReception()
    expect(screen.getByText('本日（2026/12/04（金））の受付はまだありません。')).toBeTruthy()
    expect(screen.queryByRole('alert')).toBeNull()
    cleanup()

    fakeServer({ lists: [() => json(listBody([row(taro)])), () => Promise.reject(new TypeError('offline'))] })
    renderWorkspace()
    await openReception()
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect((await screen.findByRole('alert')).textContent).toContain('受付一覧を読み込めませんでした。通信を確かめて')
    expect(screen.getByText('10:42 時点の内容（読み直しに失敗）')).toBeTruthy()
    expect(screen.queryByText(/受付はまだありません/)).toBeNull()
  })

  it('会計連携の列は5つの状態を文字で出し、「不明」と「受理」を同じ見た目にしない。要対応の件数を見出しに出す（REQ-105 の6、REQ-502 の2）', () => {
    const r = (status: EncounterRow['status'], billing: Partial<BillingView>) => ({ status, billing: { ...notSubmitted, ...billing } })
    expect(billingCell(r('awaiting_billing', { status: 'accepted' }))).toEqual({ text: '受理', attention: false })
    expect(billingCell(r('awaiting_billing', { status: 'unknown', needsInquiry: true }))).toEqual({ text: '要対応：不明（照会が要る）', attention: true })
    expect(billingCell(r('awaiting_billing', { status: 'rejected', rejectionCategory: 'other_terminal_in_use' }))).toEqual({ text: '要対応：拒否（他端末使用中）', attention: true })
    expect(billingCell(r('examination_finished', { previousAttemptNotDelivered: true }))).toEqual({ text: '要対応：未送信（前回は届かなかった）', attention: true })
    expect(billingCell(r('awaiting_billing', { status: 'sending' }))).toEqual({ text: '送信中', attention: false })
    expect(billingCell(r('in_examination', {}))).toEqual({ text: '―（診察の後）', attention: false })
    expect(billingCell(r('cancelled', { status: 'unknown' }))).toEqual({ text: '―', attention: false })
    expect(billingCell({ ...r('examination_finished', {}), recordsAllVoided: true })).toEqual({ text: '送れない（確定した記録がない）', attention: false })
    expect(attentionSummary([r('examination_finished', {})])).toBe('会計連携の要対応：0件')
    expect(attentionSummary([r('awaiting_billing', { status: 'rejected', rejectionCategory: 'auth_failure' }), r('awaiting_billing', { status: 'unknown' }), r('awaiting_billing', { status: 'accepted' })])).toBe(
      '会計連携の要対応：2件（拒否 1・不明 1）',
    )
    expect(waitingText({ status: 'awaiting_billing', acceptedAt: '2026-12-04T00:00:00Z' }, '2026-12-04T01:00:00Z')).toBe('―')
  })

  it('HZ-109：↑↓ で行を選ぶと、選んだ行の操作の帯の患者が変わる。Enter はその行の患者を開く（取消の行では何もしない）', async () => {
    const calls = fakeServer({ lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', status: 'cancelled' }), row(hanako, { encounterId: 'e-3' })]))] })
    renderWorkspace()
    await openReceptionAndPick()

    const rows = screen.getAllByRole('row').slice(1)
    expect(document.activeElement).toBe(rows[0])
    expect(band().textContent).toContain('患者ID 0012340　架空　太郎（カクウ　タロウ）')
    fireEvent.keyDown(rows[0], { key: 'ArrowDown' })
    expect(document.activeElement).toBe(rows[1])
    expect(band().textContent).toContain('0012357')
    expect(within(band()).queryByRole('button', { name: '患者を開く' })).toBeNull()
    expect(within(band()).queryByRole('button', { name: '受付を取り消す' })).toBeNull()
    fireEvent.keyDown(rows[1], { key: 'Enter' })
    expect(calls.some((c) => c.url.startsWith('/api/patients/p-2'))).toBe(false)

    fireEvent.keyDown(rows[1], { key: 'ArrowDown' })
    expect(band().textContent).toContain('0012365')
    fireEvent.keyDown(rows[2], { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    expect(calls.some((c) => c.url.startsWith('/api/patients/p-1'))).toBe(false)
  })

  it('権限：受付一覧は appointment.manage.view の職種にだけ行き先を出し、取消は appointment.manage がないと出さない（表示の補助）', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro)]))] })
    renderWorkspace(['patient.basic.read', 'patient.register'])
    expect(within(navigation()).queryByRole('button', { name: '受付一覧' })).toBeNull()
    cleanup()

    fakeServer({ lists: [() => json(listBody([row(taro)]))] })
    renderWorkspace(['patient.basic.read', 'appointment.manage.view'])
    await openReceptionAndPick()
    expect(within(band()).getByRole('button', { name: '患者を開く' })).toBeTruthy()
    expect(within(band()).queryByRole('button', { name: '受付を取り消す' })).toBeNull()
    expect(screen.queryByRole('button', { name: '受付する' })).toBeNull()
  })

  it('REQ-103-5：診察終了（記録が生きている）・会計待ちの行は取消を押せず、理由を文字で出す（会計待ちは record-corrections.md 16.9 の文）', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro, { status: 'awaiting_billing', recordsAllVoided: true })]))] })
    renderWorkspace()
    await openReceptionAndPick()
    expect((within(band()).getByRole('button', { name: '受付を取り消す' }) as HTMLButtonElement).disabled).toBe(true)
    expect(within(band()).getByText('会計連携へ送った後のため、ここでは取り消せません（レセコンの側の受付の取消が要ります）')).toBeTruthy()
    cleanup()

    fakeServer({ lists: [() => json(listBody([row(taro, { status: 'examination_finished' })]))] })
    renderWorkspace()
    await openReceptionAndPick()
    expect((within(band()).getByRole('button', { name: '受付を取り消す' }) as HTMLButtonElement).disabled).toBe(true)
    expect(within(band()).getByText('記録があるため取り消せません')).toBeTruthy()
    // 会計連携の列の文は、ますの中の span に入れた（#819：列が細くなりすぎないよう幅を取るため）
    expect(screen.getByText('未送信', { selector: 'td > span' })).toBeTruthy()
  })

  it('REQ-323・HZ-105（16.9）：記録がすべて取消された「診察終了」の行は、印・送れない会計連携・押せる［受付を取り消す］を出し、画面から取り消せる', async () => {
    const voided = row(taro, { status: 'examination_finished', recordsAllVoided: true })
    const calls = fakeServer({ lists: [() => json(listBody([voided])), () => json(listBody([{ ...voided, status: 'cancelled' }]))] })
    renderWorkspace()
    await openReceptionAndPick()
    expect(screen.getByText('要対応：記録はすべて取消')).toBeTruthy()
    expect(screen.getByText('送れない（確定した記録がない）', { selector: 'td > span' })).toBeTruthy()
    expect(screen.queryByText('未送信', { selector: 'td > span' })).toBeNull()
    expect(screen.queryByText('未送信', { selector: 'td' })).toBeNull()
    expect(band().textContent).toContain('この受付の医師の記録はすべて取消されています。処方が残っていなければ、来院していない患者の受付は取り消せます（記録の取消では処方は取消されません）')
    const cancel = within(band()).getByRole('button', { name: '受付を取り消す' }) as HTMLButtonElement
    expect(cancel.disabled).toBe(false)
    fireEvent.click(cancel)

    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    expect(dialog.textContent).toContain('状態：診察終了')
    expect(dialog.textContent).toContain('この受付の医師の記録は、すべて取消されています（取消した記録は消えずに残ります）。')
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由：患者の取り違え' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await screen.findByText(/受付を取り消しました/)
    expect(calls.filter((c) => c.url.endsWith('/cancel'))).toEqual([{ method: 'POST', url: `/api/encounters/${voided.encounterId}/cancel`, body: { patientId: 'p-1', reason: '架空の理由：患者の取り違え' } }])
  })

  it('16.9：記録がすべて取消された受付で 409 encounter-has-records なら、処方が残る可能性を先頭に出し、「下書きなら破棄」だけの文にしない', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro, { status: 'examination_finished', recordsAllVoided: true })]))], cancels: [() => problem(409, 'encounter-has-records')] })
    renderWorkspace()
    await openReceptionAndPick()
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    const notice = await within(dialog).findByText(/取り消せません/)
    expect(notice.textContent).toContain('この受付の医師の記録はすべて取消されていますが、処方が残っている可能性があります。この受付には、記録か処方（確定したもの・下書き）が残っているため、取り消せません。記録をすべて取消しても、処方は取消されません。')
    expect(notice.textContent).toContain('（下書きなら、書いた医師が破棄すると取り消せます）')
  })
})

describe('画面R3：受付を取り消す（REQ-103 の5、visit-flow.md 14.5節）', () => {
  it('REQ-103-5・HZ-109：対象の患者と受付を出し、最初のフォーカスは理由の欄。理由が空の間は押せず、Enter では取り消さない。送る本文の患者は行の患者', async () => {
    const calls = fakeServer({
      lists: [() => json(listBody([row(taro), row(taro2, { encounterId: 'e-2' })])), () => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', status: 'cancelled' })]))],
    })
    renderWorkspace()
    await openReception()
    fireEvent.keyDown(screen.getAllByRole('row')[1], { key: 'ArrowDown' })
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))

    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    // 共通の患者の枠（DialogPatient。VD-5-7）。順は氏名が先（#1596）
    expect(dialog.querySelector('[data-part="dialog-patient"]')?.textContent).toBe('対象の患者架空　太朗（カクウ　タロウ）患者ID 00123571975/05/05（満46歳）男')
    expect(dialog.textContent).toContain('本日 09:02 受付　内科　担当 架空 一郎　再診　状態：受付済み')
    const reason = within(dialog).getByLabelText(/取り消す理由/)
    expect(document.activeElement).toBe(reason)
    const submit = within(dialog).getByRole('button', { name: '取消にする' }) as HTMLButtonElement
    expect(submit.disabled).toBe(true)
    fireEvent.change(reason, { target: { value: '架空の理由：選び間違い' } })
    fireEvent.keyDown(reason, { key: 'Enter' })
    expect(calls.some((c) => c.url.endsWith('/cancel'))).toBe(false)
    expect(submit.disabled).toBe(false)

    fireEvent.click(submit)
    // 受付一覧は見た目の決まりの知らせ（Notice）で出す（#819）。見出しの文字「完了」は本文と別の要素なので、種類は data-kind で確かめる
    const doneText = await screen.findByText(/受付を取り消しました/)
    expect(doneText.textContent).toBe('受付を取り消しました：患者ID 0012357  架空　太朗（カクウ　タロウ）  09:02 受付')
    expect(doneText.closest('[data-kind]')?.getAttribute('data-kind')).toBe('done')
    expect(doneText.closest('[data-kind]')?.textContent).toContain('完了')
    const sent = calls.filter((c) => c.url.endsWith('/cancel'))
    expect(sent).toEqual([{ method: 'POST', url: '/api/encounters/e-2/cancel', body: { patientId: 'p-2', reason: '架空の理由：選び間違い' } }])
    // 取消の行の状態は、共通部品の状態のラベル（data-state）で出す（#819。UI-4-3）
    await screen.findByText('取消', { selector: 'td [data-state="voided"]' })
    expect(document.activeElement).toBe(screen.getAllByRole('row')[2])
    // 取消の行は、行の形も取消にする（共通部品の表が付ける印。灰系の地と補足の色の文字。UI-4-3）。取り消していない行には付けない
    expect(screen.getAllByRole('row')[2].getAttribute('data-voided')).toBe('true')
    expect(screen.getAllByRole('row')[1].hasAttribute('data-voided')).toBe(false)
  })

  it('REQ-103-5：記録がある受付の 409 は、医師に知らせる文と［閉じる］だけを出す。閉じたら一覧を読み直す', async () => {
    const calls = fakeServer({ lists: [() => json(listBody([row(taro)]))], cancels: [() => problem(409, 'encounter-has-records')] })
    renderWorkspace()
    await openReceptionAndPick()
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))

    const notice = await within(dialog).findByText(/記録か処方（確定したもの・下書き）が残っているため、取り消せません。記録をすべて取消しても、処方は取消されません。どれが残っているかを、診察した医師に確かめてもらってください/)
    expect(notice.textContent).not.toContain('処方が残っている可能性があります')
    expect(within(dialog).queryByRole('button', { name: '取消にする' })).toBeNull()
    const before = calls.filter((c) => c.url === '/api/encounters').length
    fireEvent.click(within(dialog).getByRole('button', { name: '閉じる' }))
    expect(screen.queryByRole('dialog')).toBeNull()
    await vi.waitFor(() => expect(calls.filter((c) => c.url === '/api/encounters').length).toBe(before + 1))
  })

  it.each([
    [['questionnaire'], 'この受付に問診が残っているため、取り消せません。［問診を開く］で結び付けを取り消してから、もう一度取り消してください。'],
    [
      ['questionnaire', 'prescription', 'clinical_record', 'preinterview'],
      'この受付に問診とほかの記録が残っているため、取り消せません。問診は、［問診を開く］で結び付けを取り消してください。予診は、記録した職員に取消を頼んでください。処方・医師の記録は、診察した医師に取消（下書きなら破棄）を頼んでください。どれも残っていない状態にしてから、もう一度取り消してください。',
    ],
    // 栄養指導の記録を取消・破棄できるのは、書いた管理栄養士だけ。医師に頼ませない（nutrition-records.md 15.11。HZ-519・HZ-531）
    [
      ['questionnaire', 'nutrition_record'],
      'この受付に問診とほかの記録が残っているため、取り消せません。問診は、［問診を開く］で結び付けを取り消してください。栄養指導の記録は、書いた管理栄養士に頼んでください（確定した記録は取消、書きかけは破棄）。どれも残っていない状態にしてから、もう一度取り消してください。',
    ],
    [
      ['nutrition_record', 'questionnaire', 'preinterview', 'next_visit_guide'],
      'この受付に問診とほかの記録が残っているため、取り消せません。問診は、［問診を開く］で結び付けを取り消してください。栄養指導の記録は、書いた管理栄養士に頼んでください（確定した記録は取消、書きかけは破棄）。予診は、記録した職員に取消を頼んでください。次回の目安は、診察した医師に取消（下書きなら破棄）を頼んでください。どれも残っていない状態にしてから、もう一度取り消してください。',
    ],
  ])('HZ-605（#546。questionnaire-intake.md 6.8・17.11）：問診が残っている受付（%j）の 409 は、自分で外せることを書き、問診だけなら医師に頼む文を出さない', async (remainingRecordKinds, text) => {
    fakeServer({ lists: [() => json(listBody([row(taro)]))], cancels: [() => json({ type: 'urn:zero:problem:encounter-has-records', title: 'x', status: 409, remainingRecordKinds }, 409)] })
    renderWorkspace()
    await openReceptionAndPick()
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    expect(await within(dialog).findByText(text)).toBeTruthy()
    expect(within(dialog).queryByRole('button', { name: '取消にする' })).toBeNull()
  })

  it('#1596 VD-5-17：取消の送信に失敗した知らせは、送る区画の外（操作の列のすぐ上）に留める', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro)]))], cancels: [() => problem(500, 'internal-error')] })
    renderWorkspace()
    await openReceptionAndPick()
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))

    const notice = (await within(dialog).findByText(/取り消せたかどうか確かめられませんでした/)).closest('[data-kind]')
    expect(within(dialog).getByRole('region', { name: '取り消しの内容' }).contains(notice)).toBe(false)
    // 知らせのすぐ下が操作の列
    expect(notice?.nextElementSibling?.contains(within(dialog).getByRole('button', { name: '取消にする' }))).toBe(true)
  })

  it('既に取り消された受付への取消（別の職員・別の理由）は「既に取り消されています」と出す', async () => {
    fakeServer({ lists: [() => json(listBody([row(taro)]))], cancels: [() => problem(409, 'encounter-already-cancelled')] })
    renderWorkspace()
    await openReceptionAndPick()
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    expect(await within(dialog).findByText('この受付は既に取り消されています。')).toBeTruthy()
  })
})

describe('画面R2：受付を作る（REQ-103 の2〜4・6・7、visit-flow.md 14.4節）', () => {
  it('REQ-103-3：3つの欄は最初どれも選ばれていない。選ばずに Enter なら送らず、欄の近くに文を出して最初の欄にフォーカス', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    const inner = await within(panel).findByRole('radio', { name: '内科' })
    expect(panel.textContent).toContain('対象：患者ID 0012340　架空　太郎（カクウ　タロウ）1980/01/01（満46歳）')
    expect(within(panel).getAllByRole('radio').every((r) => !(r as HTMLInputElement).checked)).toBe(true)
    expect((within(panel).getByLabelText('担当医*') as HTMLSelectElement).value).toBe('')
    expect(document.activeElement).toBe(inner)

    fireEvent.keyDown(inner, { key: 'Enter' })
    expect(within(panel).getByText('診療科を選んでください')).toBeTruthy()
    expect(within(panel).getByText('担当医を選んでください')).toBeTruthy()
    expect(within(panel).getByText('来院の種類を選んでください')).toBeTruthy()
    expect(document.activeElement).toBe(inner)
    expect(calls.some((c) => c.url === '/api/encounters' && c.method === 'POST')).toBe(false)
  })

  it('REQ-103-2・3・6：選んだ4項目と開いている患者を送り、受け付けた後は患者・診療科・担当医・来院の種類・受付時刻を残る知らせに出す', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))

    const done = await screen.findByText(/受付しました/)
    expect(done.textContent).toBe('受付しました：患者ID 0012340 架空　太郎　内科　担当 架空 一郎　再診　10:42')
    expect(done.closest('[role="status"]')?.textContent).toMatch(/^完了受付しました/)
    expect(screen.queryByRole('region', { name: /受付を作る/ })).toBeNull()
    const sent = calls.filter((c) => c.url === '/api/encounters' && c.method === 'POST')
    expect(sent.length).toBe(1)
    expect(sent[0].body).toMatchObject({ patientId: 'p-1', departmentId: 'dep-1', attendingPhysician: 'd-1', visitKind: 'return', identityLinkAcknowledged: false })
    expect(sent[0].body).not.toHaveProperty('sameDayReason')
    expect(typeof sent[0].body?.requestId).toBe('string')
  })

  it('REQ-103-4：同じ日・同じ診療科の 409 は、既にある受付の時刻と理由の欄を出し、理由が空の間は押せない。理由を付けた送信は新しい requestId で送る', async () => {
    const calls = fakeServer({ creates: [() => problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-old', acceptedAt: '2026-12-04T00:12:00Z' } })] })
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))

    expect(await within(panel).findByText(/本日すでに同じ診療科（内科）の受付があります（09:12 受付）/)).toBeTruthy()
    const reason = within(panel).getByLabelText(/二つ目の受付を作るときは/)
    await vi.waitFor(() => expect(document.activeElement).toBe(reason))
    const button = within(panel).getByRole('button', { name: '理由を付けて受付する' }) as HTMLButtonElement
    expect(button.disabled).toBe(true)
    expect((within(panel).getByRole('radio', { name: '内科' }) as HTMLInputElement).checked).toBe(true)
    fireEvent.change(reason, { target: { value: '架空の理由：別の症状' } })
    fireEvent.click(button)

    await screen.findByText(/受付しました/)
    const sent = calls.filter((c) => c.url === '/api/encounters' && c.method === 'POST')
    expect(sent.length).toBe(2)
    expect(sent[1].body?.sameDayReason).toBe('架空の理由：別の症状')
    expect(sent[1].body?.requestId).not.toBe(sent[0].body?.requestId)
  })

  it('REQ-103-4：同じ日・同じ診療科の 409 の後に診療科を選び直すと、注意と理由の欄を消し、理由を付けずに［受付する］で送る。元の診療科に戻すと注意を出し直す', async () => {
    const calls = fakeServer({ creates: [() => problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-old', acceptedAt: '2026-12-04T00:12:00Z' } })] })
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))
    expect(await within(panel).findByText(/本日すでに同じ診療科（内科）の受付があります/)).toBeTruthy()
    fireEvent.change(within(panel).getByLabelText(/二つ目の受付を作るときは/), { target: { value: '架空の理由：入れかけ' } })

    // 診療科の選び間違いに気づいて、糖尿病内科に選び直す。
    fireEvent.click(within(panel).getByRole('radio', { name: '糖尿病内科' }))
    expect(within(panel).queryByText(/本日すでに同じ診療科/)).toBeNull()
    expect(within(panel).queryByLabelText(/二つ目の受付を作るときは/)).toBeNull()
    expect(within(panel).queryByRole('button', { name: '理由を付けて受付する' })).toBeNull()

    // 元の診療科に戻すと、409 の答えはまだ当てはまるので注意を出し直す。
    fireEvent.click(within(panel).getByRole('radio', { name: '内科' }))
    expect(within(panel).getByText(/本日すでに同じ診療科（内科）の受付があります（09:12 受付）/)).toBeTruthy()
    expect(within(panel).getByRole('button', { name: '理由を付けて受付する' })).toBeTruthy()

    fireEvent.click(within(panel).getByRole('radio', { name: '糖尿病内科' }))
    const button = within(panel).getByRole('button', { name: '受付する' }) as HTMLButtonElement
    expect(button.disabled).toBe(false)
    fireEvent.click(button)

    await screen.findByText(/受付しました/)
    const sent = calls.filter((c) => c.url === '/api/encounters' && c.method === 'POST')
    expect(sent.length).toBe(2)
    expect(sent[1].body).toMatchObject({ departmentId: 'dep-3' })
    expect(sent[1].body).not.toHaveProperty('sameDayReason')
    expect(sent[1].body?.requestId).not.toBe(sent[0].body?.requestId)
  })

  it('REQ-103-7：同一人物の疑いの印がある患者は、段を開いた時点から選択を出し、選ぶまで受け付けない。選んだら identityLinkAcknowledged を送る', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await openPatient(hanako)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    const ack = await within(panel).findByRole('checkbox', { name: 'この患者（患者ID 0012365）で受け付ける' })
    expect(document.activeElement).toBe(ack)
    fireEvent.click(within(panel).getByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '初診' }))
    const submit = within(panel).getByRole('button', { name: '受付する' }) as HTMLButtonElement
    expect(submit.disabled).toBe(true)
    expect(within(panel).getByText('先に、この患者で受け付けるかを選んでください')).toBeTruthy()

    fireEvent.click(ack)
    fireEvent.click(submit)
    await screen.findByText(/受付しました/)
    expect(calls.find((c) => c.url === '/api/encounters' && c.method === 'POST')?.body).toMatchObject({ patientId: 'p-3', identityLinkAcknowledged: true })
  })

  it('REQ-103-7・REQ-204-3：［相手の患者を開く］で相手の患者に切り替わり、入力した診療科などを引き継がない', async () => {
    const calls = fakeServer()
    renderWorkspace()
    await openPatient(hanako)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    fireEvent.click(within(panel).getByRole('button', { name: '相手の患者（患者ID 0012373）を開く' }))
    // 入力があるので、切り替える前に知らせる（UI-3-8）
    const confirm = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    fireEvent.click(within(confirm).getByRole('button', { name: '入力を捨てて移る' }))

    await screen.findByRole('heading', { name: /基本情報：架空　華子/ })
    expect(screen.queryByRole('region', { name: /受付を作る/ })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const next = await screen.findByRole('region', { name: /受付を作る/ })
    await within(next).findByRole('radio', { name: '内科' })
    expect(within(next).getAllByRole('radio').every((r) => !(r as HTMLInputElement).checked)).toBe(true)
    expect(calls.some((c) => c.url === '/api/encounters' && c.method === 'POST')).toBe(false)
  })

  it('REQ-103-7：段を開いた後にサーバーで印が付いていた（409）ときは、応答の相手で同じ選択を出す', async () => {
    fakeServer({ creates: [() => problem(409, 'identity-link-acknowledgement-required', { linkedPatients: [{ patientId: 'p-2', patientNumber: '12357' }] })] })
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))

    expect(await within(panel).findByRole('button', { name: '相手の患者（患者ID 0012357）を開く' })).toBeTruthy()
    expect((within(panel).getByRole('checkbox', { name: /この患者（患者ID 0012340）で受け付ける/ }) as HTMLInputElement).checked).toBe(false)
  })

  it('二重送信：受付できたかどうか分からないときは入力を変えさせず、［受付されたか確かめる］で同じ requestId・同じ内容を送り直す', async () => {
    const calls = fakeServer({ creates: [() => Promise.reject(new TypeError('offline')), () => json({ encounterId: 'e-new', status: 'accepted' }, 200)] })
    renderWorkspace()
    await openPatient(taro)
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))

    expect(await within(panel).findByText(/受付できたかどうか確かめられませんでした/)).toBeTruthy()
    expect((within(panel).getByRole('radio', { name: '糖尿病内科' }) as HTMLInputElement).disabled).toBe(true)
    expect((within(panel).getByRole('button', { name: 'やめる' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(within(panel).getByRole('button', { name: '受付されたか確かめる' }))
    await screen.findByText(/受付しました/)
    const sent = calls.filter((c) => c.url === '/api/encounters' && c.method === 'POST')
    expect(sent.length).toBe(2)
    expect(sent[1].body).toEqual(sent[0].body)
  })

  it('受付の権限がない職種には［受付する］を出さない（表示の補助）', async () => {
    fakeServer()
    renderWorkspace(['patient.basic.read'])
    await openPatient(taro)
    expect(screen.queryByRole('button', { name: '受付する' })).toBeNull()
  })
})

describe('画面R1：本日の検査あり（#532、lab-orders-ui.md 8節。REQ-410 の5）', () => {
  it('REQ-410-5：labDueCount が1以上の行の状態の列に「本日の検査あり」を出し、0 の行・取消の行には出さない。見出しの件数が合い、0件でも「0件」と出る', async () => {
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              row(taro, { labDueCount: 2 }),
              row(taro2, { encounterId: 'e-2', labDueCount: 0 }),
              row(hanako, { encounterId: 'e-3', status: 'cancelled', labDueCount: 1 }),
            ]),
          ),
      ],
    })
    renderWorkspace()
    await openReception()
    const rows = screen.getAllByRole('row').slice(1)
    const status = (r: HTMLElement) => within(r).getAllByRole('cell')[9].textContent
    expect(status(rows[0])).toBe('受付済み本日の検査あり')
    expect(status(rows[1])).toBe('受付済み')
    expect(status(rows[2])).toBe('取消')
    // 行に指示の数を出さない（項目の数と読み違えないため）
    expect(rows[0].textContent).not.toContain('2件')
    expect(screen.getByTestId('lab-due-total').textContent).toBe('本日の検査あり：1件')
    cleanup()

    fakeServer({ lists: [() => json(listBody([row(taro, { labDueCount: 0 })]))] })
    renderWorkspace()
    await openReception()
    expect(screen.getByTestId('lab-due-total').textContent).toBe('本日の検査あり：0件')
  })
})

describe('#819 3.5・UI-7-1：ログインの直後に受付一覧を開いたときのフォーカス', () => {
  const twoRows = () => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', acceptedAt: '2026-12-04T00:31:00Z' })]))

  it('読み込みの間に帯1の［ログアウト］へフォーカスを移したら、読み終えても行へ奪わない（Enter がログアウトのまま）', async () => {
    let release: () => void = () => undefined
    const slow = new Promise<Response>((resolve) => {
      release = () => resolve(twoRows())
    })
    fakeServer({ lists: [() => slow] })
    // 医事職員のログインの直後の行き先は受付一覧（3.5）。読み込みの間に、利用者が［ログアウト］へフォーカスを移す
    renderWorkspace()
    await screen.findByText('本日の受付を読み込んでいます…')
    const logout = within(screen.getByRole('banner')).getByRole('button', { name: 'ログアウト' })
    logout.focus()
    await act(async () => {
      release()
      await slow
    })
    await screen.findByText(/時点の内容/)
    expect(document.activeElement).toBe(logout)
  })

  it('読み込みの間にフォーカスを動かさなければ、一覧の区画（tabindex="-1"）へ移す。行へは移さず、行を選ばない（#1363 で変えた。前は先頭の行）', async () => {
    fakeServer({ lists: [twoRows] })
    renderWorkspace()
    await screen.findByText(/時点の内容/)
    const rows = screen.getAllByRole('row').slice(1)
    await vi.waitFor(() => expect(document.activeElement).not.toBe(document.body))
    expect(rows).not.toContain(document.activeElement)
    expect(document.activeElement?.contains(rows[0] as HTMLElement)).toBe(true)
    expect(document.activeElement?.getAttribute('tabindex')).toBe('-1')
    expect(rows.filter((r) => r.getAttribute('aria-selected') === 'true')).toEqual([])
  })
})

describe('#819 7節・HZ-010：表の描き直しで、前のフォーカスの求めを当て直さない（選んだ受付が操作なしに変わらない）', () => {
  // 「不明」の行はない。「不明」で絞ると0件になり、表が消える
  const threeRows = () => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', acceptedAt: '2026-12-04T00:31:00Z' }), row(hanako, { encounterId: 'e-3', acceptedAt: '2026-12-04T00:45:00Z' })]))
  const bodyRows = () => screen.getAllByRole('row').slice(1)
  const filterSelect = () => screen.getByLabelText('会計連携で絞る') as HTMLSelectElement
  const selectedRows = () => bodyRows().filter((r) => r.getAttribute('aria-selected') === 'true')
  const emptyByFilter = '不明の受付はありません（絞り込み中。全 3件）。'
  /** 行をクリックして選ぶ（ブラウザではクリックで行にフォーカスも移る。jsdom はクリックでフォーカスを移さないので、移してから押す）。 */
  const pick = (tr: HTMLElement) => {
    tr.focus()
    fireEvent.click(tr)
  }

  it('行を選ぶ → 0件になる絞り込み → ［絞り込みを外す］の後も、選んだ受付と帯の患者は選んだままで、フォーカスは行へ移らない', async () => {
    fakeServer({ lists: [threeRows] })
    renderWorkspace()
    await openReception()
    // 初めの読み込みでは、画面の側から行を選ばない（#1363 で変えた。前は先頭の行へフォーカスの求めが当たっていた）
    expect(selectedRows()).toEqual([])
    expect(bodyRows()).not.toContain(document.activeElement)
    // 3行目の患者を選ぶ（ブラウザではクリックで行にフォーカスが移る）
    pick(bodyRows()[2])
    expect(band().textContent).toContain('0012365')

    fireEvent.change(filterSelect(), { target: { value: 'unknown' } })
    expect(await screen.findByText(emptyByFilter)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '絞り込みを外す' }))

    expect(bodyRows()).toHaveLength(3)
    expect(band().textContent).toContain('患者ID 0012365　架空　花子（カクウ　ハナコ）')
    expect(selectedRows()).toEqual([bodyRows()[2]])
    expect(bodyRows()).not.toContain(document.activeElement)
  })

  it('選ぶ欄で値を変えている途中（0件の値を通り過ぎる）に、フォーカスを選ぶ欄から行へ奪わない', async () => {
    fakeServer({ lists: [threeRows] })
    renderWorkspace()
    await openReception()
    pick(bodyRows()[1])
    expect(band().textContent).toContain('0012357')

    // 閉じた選ぶ欄で ↓ を押すと値が順に変わる（Windows の Chrome）。ここでは値の変わりを順に送る
    const select = filterSelect()
    select.focus()
    fireEvent.change(select, { target: { value: 'unknown' } })
    expect(await screen.findByText(emptyByFilter)).toBeTruthy()
    fireEvent.change(select, { target: { value: 'all' } })

    expect(bodyRows()).toHaveLength(3)
    expect(document.activeElement).toBe(select)
    expect(band().textContent).toContain('0012357')
    expect(selectedRows()).toEqual([bodyRows()[1]])
  })

  it('取消の後のフォーカスの求めも、別の行を選んだ後の0件の絞り込みと戻しで、取り消した行へ当て直さない', async () => {
    fakeServer({
      lists: [threeRows, () => json(listBody([row(taro), row(taro2, { encounterId: 'e-2', acceptedAt: '2026-12-04T00:31:00Z', status: 'cancelled' }), row(hanako, { encounterId: 'e-3', acceptedAt: '2026-12-04T00:45:00Z' })]))],
    })
    renderWorkspace()
    await openReception()
    pick(bodyRows()[1])
    fireEvent.click(within(band()).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由：選び間違い' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await screen.findByText('取消', { selector: 'td [data-state="voided"]' })
    // 取消の後は、取り消した行へフォーカスが移る（今までどおり）
    expect(document.activeElement).toBe(bodyRows()[1])

    pick(bodyRows()[2])
    expect(band().textContent).toContain('0012365')
    fireEvent.change(filterSelect(), { target: { value: 'unknown' } })
    expect(await screen.findByText(emptyByFilter)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '絞り込みを外す' }))

    expect(band().textContent).toContain('0012365')
    expect(selectedRows()).toEqual([bodyRows()[2]])
    expect(bodyRows()).not.toContain(document.activeElement)
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：受付を作る段の入力があるあいだだけ、ブラウザの確かめが出る', () => {
  it('段を開いただけでは出ない。診療科を選ぶと出る。受け付け終えたら出ない', async () => {
    fakeServer()
    renderWorkspace()
    await openPatient(taro)
    await expectNoAsk('患者を開いただけ')
    fireEvent.click(screen.getByRole('button', { name: '受付する' }))
    const panel = await screen.findByRole('region', { name: /受付を作る/ })
    fireEvent.click(await within(panel).findByRole('radio', { name: '内科' }))
    await expectAsks('受付を作る段の入力')
    fireEvent.change(within(panel).getByLabelText('担当医*'), { target: { value: 'd-1' } })
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    fireEvent.click(within(panel).getByRole('button', { name: '受付する' }))
    await screen.findByText(/受付しました/)
    await expectNoAsk('受け付け終えた後')
  })
})
