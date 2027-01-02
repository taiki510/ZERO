// 画面L1・L2（レセコンの受付の一覧と照らし合わせ。#429、docs/specs/billing-link-m3-ui.md）と、受付一覧の会計連携の絞り込み（6.3）、
// 会計連携の設定の画面の案内（受入条件1）を、偽のAPIで確かめる。別の患者の受付を作る・結び付ける誤り（HZ-108）、
// 前の行の確かめの印を次の行に持ち越す誤り（4.1 の規則）、「相違」「未結び付け」を受理・不明と読み違える誤り（HZ-107）を残す。架空の患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import type { BillingView, EncounterRow } from '../reception/api'
import { attentionSummary, billingCell, matchesBillingFilter } from '../reception/format'
import { guideOf } from './format'
import type { BillingState } from './api'
import { identityCell, linkCandidates, preselectedAppointment, receiptAttentionSummary, todayIso, zeroEncounterCell } from './receiptFormat'
import { parseReceiptVisitRow, type ReceiptVisitRow } from './receiptVisitsApi'
import type { AppointmentRow } from '../appointments/api'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const doctor2 = { staffId: 'd-2', displayName: '架空 二郎' }
const today = todayIso()

type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: 'male' | 'female' }
const taro: Person = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const hanako: Person = { patientId: 'p-3', patientNumber: '3456', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', sex: 'female' }

const detail = (p: Person) => ({
  ...p,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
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

type Raw = Record<string, unknown>

const zeroPatient = (p: Person) => ({ patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, hasSameKana: false, hasActiveIdentityLink: false })

function rawRow(over: Partial<Raw> & { ref: string; number: string; time: string }, patient: Person | null, match: string = 'match'): Raw {
  return {
    externalVisitRef: over.ref,
    externalPatientNumber: over.number,
    serviceDate: today,
    receiptDepartmentCode: '01',
    receiptPhysicianCode: 'D0001',
    visitTime: over.time,
    receiptIdentity: { nameKana: patient?.nameKana ?? 'カクウ　サブロウ', birthDate: patient?.birthDate ?? '1985-03-03' },
    receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
    receiptPhysician: { code: 'D0001', staffId: 'd-1', displayName: '架空 一郎' },
    zeroPatient: patient === null ? null : zeroPatient(patient),
    zeroEncounters: patient === null ? null : [],
    identityMatch: patient === null ? 'not_comparable' : match,
    linkedEncounterId: null,
    linkedToOtherPatient: false,
    ...over,
  }
}

const rs1 = rawRow({ ref: 'dev-RS0001', number: 'RS0001', time: '09:02' }, taro)
const rs2 = rawRow({ ref: 'dev-RS0002', number: 'RS0002', time: '09:31' }, hanako, 'mismatch')
const rs9 = rawRow({ ref: 'dev-RS0009', number: 'RS0009', time: '09:40' }, null)
const rs3 = rawRow({ ref: 'dev-RS0003', number: 'RS0003', time: '09:50' }, hanako)

type Call = { method: string; url: string; body: Record<string, unknown> | null }

function fakeServer(opts: { owner?: 'zero' | 'receipt_system'; rows?: Raw[]; list?: () => Response; creates?: (() => Response)[]; links?: (() => Response)[] } = {}) {
  const calls: Call[] = []
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/billing/settings') return json({ receiptVisitOwner: opts.owner ?? 'receipt_system', receiptVisitOwnerRevision: 1 })
    if (url.startsWith('/api/billing/receipt-visits?')) return opts.list?.() ?? json({ date: today, items: opts.rows ?? [rs1, rs2, rs9, rs3] })
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [doctor, doctor2] })
    if (/^\/api\/patients\/[^/]+\/appointments$/.test(url)) return json({ serverToday: today, items: [] })
    if (url === '/api/billing/receipt-visits/encounters' && method === 'POST') {
      const next = opts.creates?.shift()
      if (next) return next()
      return json({ encounterId: 'e-new', patient: { patientId: body?.patientId, patientNumber: '1234', name: '架空　太郎' }, physicianDiffers: false, appointmentId: null }, 201)
    }
    if (/^\/api\/encounters\/[^/]+\/receipt-visit-link$/.test(url) && method === 'POST') {
      const next = opts.links?.shift()
      if (next) return next()
      return json({ encounterId: url.split('/')[3], patient: { patientId: body?.patientId, patientNumber: '3456', name: '架空　花子' }, physicianDiffers: false })
    }
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET') return json(detail(m[1] === 'p-1' ? taro : hanako))
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return { calls }
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600,
}
const nurse: Session = { ...clerk, userId: 'dev-nurse', roles: ['nurse'], permissions: ['patient.basic.read', 'appointment.manage.view', 'billing.operate.view'] }
const admin: Session = { ...clerk, userId: 'dev-admin', roles: ['admin'], permissions: ['settings.read', 'settings.update'] }

function renderAs(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const nav = () => within(screen.getByRole('navigation', { name: '業務の行き先' }))

async function openL1() {
  renderAs(clerk)
  fireEvent.click(await nav().findByRole('button', { name: 'レセコンの受付' }))
  await screen.findByRole('heading', { name: 'レセコンの受付' })
  await screen.findByText(/時点の内容（レセコンから読んだ時刻）/)
}

function rowOf(number: string) {
  const row = screen.getAllByRole('row').find((r) => (r.getAttribute('aria-label') ?? '').includes(` ${number} `))
  if (row === undefined) throw new Error(`行 ${number} がありません`)
  return row
}

async function openMatch(number: string) {
  fireEvent.click(rowOf(number))
  fireEvent.click(screen.getByRole('button', { name: '照らし合わせる' }))
  await screen.findByRole('heading', { name: 'レセコンの受付を照らし合わせる' })
}

describe('#429 画面L1：レセコンの受付の一覧（billing-link-m3-ui.md 3節）', () => {
  it('持ち主が receipt_system のときだけ、医事職員の行き先の列に出る（zero・看護師では出ない）', async () => {
    fakeServer({ owner: 'zero' })
    renderAs(clerk)
    await nav().findByRole('button', { name: '受付一覧' })
    await waitFor(() => expect(nav().queryByRole('button', { name: 'レセコンの受付' })).toBeNull())
    cleanup()
    fakeServer({ owner: 'receipt_system' })
    renderAs(nurse)
    await nav().findByRole('button', { name: '受付一覧' })
    expect(nav().queryByRole('button', { name: 'レセコンの受付' })).toBeNull()
    cleanup()
    fakeServer({ owner: 'receipt_system' })
    renderAs(clerk)
    expect(await nav().findByRole('button', { name: 'レセコンの受付' })).toBeTruthy()
  })

  it('照らし合わせの列が「合う」「要対応：合わない」「―」で、ZERO の受付の列と見出しの要対応の件数が出る', async () => {
    fakeServer()
    await openL1()
    expect(within(rowOf('RS0001')).getByText('合う')).toBeTruthy()
    expect(within(rowOf('RS0002')).getByText('要対応：合わない').closest('[data-mark="caution"]')).not.toBeNull()
    expect(within(rowOf('RS0009')).getByText('要対応：患者番号の対応づけが要る')).toBeTruthy()
    expect(within(rowOf('RS0009')).getByText('―')).toBeTruthy()
    expect(within(rowOf('RS0001')).getByText('要対応：ZERO の受付なし')).toBeTruthy()
    expect(screen.getByText('要対応：4件（対応なし 1・識別情報が合わない 1・作る・結び付ける 2）')).toBeTruthy()
  })

  it('レセコンを読めない（503）ときは、空の一覧と別の文を出す', async () => {
    fakeServer({ list: () => problem(503, 'receipt-visit-list-unavailable') })
    renderAs(clerk)
    fireEvent.click(await nav().findByRole('button', { name: 'レセコンの受付' }))
    expect(await screen.findByText(/レセコンから受付を読めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/のレセコンの受付はありません/)).toBeNull()
  })
})

describe('#429 画面L2：照らし合わせて作る・結び付ける（billing-link-m3-ui.md 4節・5節）', () => {
  it('形A：並べる段に両方の識別情報が出て、確かめの欄を入れるまで押せず、作ると応答の患者で完了の知らせが残る', async () => {
    const { calls } = fakeServer()
    await openL1()
    await openMatch('RS0001')
    const table = screen.getByRole('table', { name: /並べた表/ })
    expect(within(table).getAllByText(/^カクウ.タロウ$/).length).toBe(2)
    expect(within(table).getByText('RS0001')).toBeTruthy() // レセコンの患者番号は ZERO の患者IDの7桁の形にしない
    expect(within(table).getAllByText('―（レセコンの受付は返さない）').length).toBe(1) // 住所
    expect(within(table).getByText('―（レセコンが返していない）')).toBeTruthy() // 性別（#1636。billing-link-m3-ui.md 15.6）
    expect(within(table).getByText('架空県架空市1-2-3')).toBeTruthy()
    const create = screen.getByRole('button', { name: 'ZERO の受付を作る' }) as HTMLButtonElement
    expect(create.disabled).toBe(true)
    const physician = (await screen.findByLabelText('担当医*')) as HTMLSelectElement
    await waitFor(() => expect(physician.value).toBe('d-1'))
    expect(within(physician).getByRole('option', { name: '架空 一郎（レセコンの受付の値）' })).toBeTruthy()
    // 欄の中の Enter では作らない（UI-5-4）
    const confirm = screen.getByRole('checkbox', { name: /同じ人であることを、上の表で確かめました/ })
    fireEvent.click(confirm)
    fireEvent.keyDown(confirm, { key: 'Enter' })
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
    // 来院の種類は初めの値を入れない
    fireEvent.click(create)
    expect(screen.getByText('来院の種類を選んでください')).toBeTruthy()
    fireEvent.click(screen.getByRole('radio', { name: '再診' }))
    fireEvent.click(create)
    expect(await screen.findByText(/ZERO の受付を作り、レセコンの受付（09:02）に結び付けました：患者ID 0001234 架空.太郎/)).toBeTruthy()
    const sent = calls.find((c) => c.url === '/api/billing/receipt-visits/encounters')!.body!
    expect(sent).toMatchObject({ externalVisitRef: 'dev-RS0001', patientId: 'p-1', attendingPhysician: 'd-1', visitKind: 'return', identityConfirmed: true })
    expect(typeof sent.requestId).toBe('string')
  })

  it('確かめの印・入力・requestId は行ごとに作り直す：前の行で入れた印は次の行に持ち越さない（4.1 の規則）', async () => {
    const { calls } = fakeServer({ creates: [() => problem(503, 'receipt-visit-list-unavailable')] })
    await openL1()
    await openMatch('RS0001')
    fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
    fireEvent.click(screen.getByRole('radio', { name: '初診' }))
    await waitFor(() => expect((screen.getByLabelText('担当医*') as HTMLSelectElement).value).toBe('d-1'))
    fireEvent.click(screen.getByRole('button', { name: 'ZERO の受付を作る' }))
    expect(await screen.findByText(/レセコンから受付を読めなかったため、作っていません/)).toBeTruthy()
    const first = calls.find((c) => c.url === '/api/billing/receipt-visits/encounters')!.body!.requestId

    // 一覧に戻り、別の行を開く：印・来院の種類は空で、押せない
    fireEvent.click(screen.getAllByRole('button', { name: 'レセコンの受付に戻る' })[0]!)
    await screen.findByText(/時点の内容（レセコンから読んだ時刻）/)
    await openMatch('RS0003')
    expect((screen.getByRole('checkbox', { name: /架空　花子/ }) as HTMLInputElement).checked).toBe(false)
    expect((screen.getByRole('radio', { name: '初診' }) as HTMLInputElement).checked).toBe(false)
    expect((screen.getByRole('button', { name: 'ZERO の受付を作る' }) as HTMLButtonElement).disabled).toBe(true)

    // 同じ行を開き直しても、印は空（開き直しとして扱う）
    fireEvent.click(screen.getAllByRole('button', { name: 'レセコンの受付に戻る' })[0]!)
    await screen.findByText(/時点の内容（レセコンから読んだ時刻）/)
    await openMatch('RS0001')
    expect((screen.getByRole('checkbox', { name: /同じ人であることを/ }) as HTMLInputElement).checked).toBe(false)
    fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
    fireEvent.click(screen.getByRole('radio', { name: '初診' }))
    await waitFor(() => expect((screen.getByLabelText('担当医*') as HTMLSelectElement).value).toBe('d-1'))
    fireEvent.click(screen.getByRole('button', { name: 'ZERO の受付を作る' }))
    await screen.findByText(/結び付けました/)
    const second = calls.filter((c) => c.url === '/api/billing/receipt-visits/encounters')[1]!.body!.requestId
    expect(second).not.toBe(first)
  })

  it('識別情報が合わない行（形D）は、確かめの欄も実行のボタンも出さない', async () => {
    fakeServer()
    await openL1()
    await openMatch('RS0002')
    expect(screen.getByText(/識別情報が合いません/)).toBeTruthy()
    expect(screen.queryByRole('checkbox')).toBeNull()
    expect(screen.queryByRole('button', { name: 'ZERO の受付を作る' })).toBeNull()
  })

  it('形B：同じ診療科の結び付けのない受付が1件なら選んであり、結び付けの本文に確かめの印と開いている患者が入る', async () => {
    const withCandidate = {
      ...rs3,
      zeroEncounters: [
        { encounterId: 'e-5', acceptedAt: `${today}T00:05:00Z`, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor2, visitKind: 'return', status: 'in_examination', linked: false, submitted: false, sameDepartment: true },
        { encounterId: 'e-6', acceptedAt: `${today}T05:00:00Z`, department: { id: 'dep-2', code: '02', name: '糖尿病内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'accepted', linked: false, submitted: false, sameDepartment: false },
      ],
    }
    const { calls } = fakeServer({ rows: [withCandidate] })
    await openL1()
    expect(within(rowOf('RS0003')).getByText(/要対応：未結び付けの受付あり（09:05）/)).toBeTruthy()
    await openMatch('RS0003')
    expect(screen.queryByRole('button', { name: 'ZERO の受付を作る' })).toBeNull()
    expect((screen.getByRole('radio', { name: /09:05 受付/ }) as HTMLInputElement).checked).toBe(true)
    expect(screen.getByText(/担当医がレセコンの受付（架空 一郎）と違います/)).toBeTruthy()
    expect(screen.getByText(/14:00 糖尿病内科（別の診療科）/)).toBeTruthy()
    fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
    fireEvent.click(screen.getByRole('button', { name: 'この受付に結び付ける' }))
    expect(await screen.findByText(/ZERO の受付（09:05）を、レセコンの受付（09:50）に結び付けました：患者ID 0003456 架空.花子/)).toBeTruthy()
    const link = calls.find((c) => c.url === '/api/encounters/e-5/receipt-visit-link')!
    expect(link.body).toEqual({ patientId: 'p-3', serviceDate: today, externalVisitRef: 'dev-RS0003', identityConfirmed: true })
  })

  it('作ろうとして 409 same-day-encounter-exists（結び付けなし）なら、確かめ直させずに既にある受付へ1手で結び付ける（5.1）', async () => {
    const { calls } = fakeServer({
      creates: [() => problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-7', acceptedAt: `${today}T00:05:00Z` }, existingEncounterLinked: false })],
    })
    await openL1()
    await openMatch('RS0001')
    fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
    fireEvent.click(screen.getByRole('radio', { name: '初診' }))
    await waitFor(() => expect((screen.getByLabelText('担当医*') as HTMLSelectElement).value).toBe('d-1'))
    fireEvent.click(screen.getByRole('button', { name: 'ZERO の受付を作る' }))
    fireEvent.click(await screen.findByRole('button', { name: '09:05 の受付に結び付ける' }))
    await screen.findByText(/結び付けました/)
    expect(calls.some((c) => c.url === '/api/encounters/e-7/receipt-visit-link')).toBe(true)
  })

  it('409 same-day-encounter-exists（結び付けあり）なら、理由の欄を出さず、患者の画面で2つ目を作る案内を出す（5.2）', async () => {
    fakeServer({ creates: [() => problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-7', acceptedAt: `${today}T00:05:00Z` }, existingEncounterLinked: true })] })
    await openL1()
    await openMatch('RS0001')
    fireEvent.click(screen.getByRole('checkbox', { name: /同じ人であることを/ }))
    fireEvent.click(screen.getByRole('radio', { name: '初診' }))
    await waitFor(() => expect((screen.getByLabelText('担当医*') as HTMLSelectElement).value).toBe('d-1'))
    fireEvent.click(screen.getByRole('button', { name: 'ZERO の受付を作る' }))
    expect(await screen.findByRole('button', { name: '患者の画面で受付を作る' })).toBeTruthy()
    expect(screen.queryByLabelText(/理由/)).toBeNull()
  })

  it('対応のない行（形C）は、患者を開かずに対応づけの手順を出す', async () => {
    const { calls } = fakeServer()
    await openL1()
    await openMatch('RS0009')
    expect(screen.getByText(/は、ZERO の患者に対応づけられていません/)).toBeTruthy()
    expect(screen.getByRole('button', { name: 'ZERO の患者を探す' })).toBeTruthy()
    expect(calls.some((c) => /^\/api\/patients\/p-/.test(c.url))).toBe(false)
  })
})

describe('#429 表示の規則（受付一覧・画面B・画面L1 の文字）', () => {
  const view = (over: Partial<BillingView>): BillingView => ({
    status: 'not_submitted',
    differentItems: [],
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    sameDayVisitSubmittedElsewhere: false,
    mode: 'submission',
    linked: false,
    unknownCause: null,
    ...over,
  })
  const row = (status: EncounterRow['status'], billing: BillingView) => ({ status, billing })

  it('結び付けの形：診察終了より前は「未結び付け」、以降は要対応、結び付けがあれば「結び付け済み」（6.1）', () => {
    expect(billingCell(row('in_examination', view({ mode: 'receipt_visit_link' })))).toEqual({ text: '未結び付け', attention: false })
    expect(billingCell(row('examination_finished', view({ mode: 'receipt_visit_link' })))).toEqual({ text: '要対応：未結び付け', attention: true })
    expect(billingCell(row('examination_finished', view({ mode: 'receipt_visit_link', linked: true })))).toEqual({ text: '結び付け済み', attention: false })
  })

  it('不明（encounter_already_linked）は、結び付けがあっても「結び付け済み」に隠さず、ほかの不明と文字を分ける', () => {
    const cell = billingCell(row('examination_finished', view({ status: 'unknown', needsInquiry: true, unknownCause: 'encounter_already_linked', linked: true })))
    expect(cell).toEqual({ text: '要対応：不明（レセコンに余分な受付ができた）', attention: true })
    expect(billingCell(row('examination_finished', view({ status: 'unknown', needsInquiry: true }))).text).toBe('要対応：不明（照会が要る）')
  })

  it('会計連携の絞り込み（6.3）：「相違」は相違の行だけで、受理・不明の行は出ない。「要対応だけ」の件数は見出しの件数と同じ', () => {
    const rows = [
      row('examination_finished', view({ status: 'conflict', differentItems: ['physician'] })),
      row('awaiting_billing', view({ status: 'accepted' })),
      row('examination_finished', view({ status: 'unknown', needsInquiry: true })),
      row('examination_finished', view({ mode: 'receipt_visit_link' })),
      row('accepted', view({ mode: 'receipt_visit_link' })),
      row('examination_finished', view({ status: 'rejected', rejectionCategory: 'business_error' })),
    ]
    expect(rows.filter((r) => matchesBillingFilter(r, 'conflict')).length).toBe(1)
    expect(rows.filter((r) => matchesBillingFilter(r, 'unlinked')).length).toBe(2)
    expect(rows.filter((r) => matchesBillingFilter(r, 'unknown')).length).toBe(1)
    const attention = rows.filter((r) => matchesBillingFilter(r, 'attention')).length
    expect(attention).toBe(4)
    expect(attentionSummary(rows)).toBe('会計連携の要対応：4件（拒否 1・不明 1・相違 1・未結び付け 1）')
  })

  it('画面B：結び付けの形では送信の操作を出さない（6.2）', () => {
    const state: BillingState = { ...view({ mode: 'receipt_visit_link', linked: true }), submissionId: null, lastAttempt: null, externalVisitRef: null, serverNow: '2026-12-04T01:00:00Z' }
    const g = guideOf({ status: 'examination_finished' }, true, state, { externalVisitRef: 'dev-RS0001', owner: 'receipt_system', linkedAt: '2026-12-04T00:12:00Z', linkedBy: { staffId: 'c-1', displayName: '架空 医事' } })
    expect(g.action).toBeNull()
    expect(g.text).toContain('来院は ZERO から送りません')
    expect(g.text).toContain('架空 医事 09:12')
    const unlinked = guideOf({ status: 'examination_finished' }, true, { ...state, linked: false })
    expect(unlinked.action).toBeNull()
    expect(unlinked.text?.startsWith('要対応：')).toBe(true)
  })

  it('画面L1 の列：別の患者の受付に結び付いた行は注意の枠で、相手の患者・時刻を出さない', () => {
    const r = parseReceiptVisitRow({ ...rs1, linkedToOtherPatient: true })
    const cell = zeroEncounterCell(r, true)
    expect(cell.attention).toBe(true)
    expect(cell.text).toContain('管理者に知らせてください')
    expect(receiptAttentionSummary([r])).toBe('要対応：1件（別の患者の受付に結び付いている 1）')
  })

  it('候補は同じ診療科・結び付けなし・送信なしだけ。過去の日で候補がなければ作れない文', () => {
    const base = parseReceiptVisitRow(rs1)
    const enc = { encounterId: 'e', acceptedAt: '2026-12-04T00:00:00Z', departmentName: '内科', attendingPhysician: doctor, visitKind: 'return' as const, status: 'accepted' as const, linked: false, submitted: false, sameDepartment: true }
    const r: ReceiptVisitRow = { ...base, zeroEncounters: [enc, { ...enc, encounterId: 'l', linked: true }, { ...enc, encounterId: 's', submitted: true }, { ...enc, encounterId: 'd', sameDepartment: false }] }
    expect(linkCandidates(r).map((e) => e.encounterId)).toEqual(['e'])
    expect(zeroEncounterCell({ ...base, zeroEncounters: [] }, false)).toEqual({ text: 'ZERO の受付なし（過去の日は作れません）', attention: false })
    expect(identityCell({ identityMatch: 'not_comparable' }).attention).toBe(true)
  })

  it('予約を初めから選ぶのは、同じ診療科の予約済みがちょうど1件のときだけ（来院せずは選ばない）', () => {
    const appt = (id: string, dep: string, status: AppointmentRow['status']) => ({ appointmentId: id, department: { id: dep, code: '01', name: '内科' }, status }) as AppointmentRow
    expect(preselectedAppointment([appt('a', 'dep-1', 'booked')], 'dep-1')).toBe('a')
    expect(preselectedAppointment([appt('a', 'dep-1', 'booked'), appt('b', 'dep-1', 'booked')], 'dep-1')).toBeNull()
    expect(preselectedAppointment([appt('a', 'dep-1', 'noshow')], 'dep-1')).toBeNull()
    expect(preselectedAppointment([appt('a', 'dep-2', 'booked')], 'dep-1')).toBeNull()
  })
})

describe('#429 会計連携の設定の画面（受入条件1）', () => {
  it('zero のときは、ORCA（レセコン）の受付画面で受付を作らない運用の案内を出す', async () => {
    fakeServer({ owner: 'zero' })
    renderAs(admin)
    fireEvent.click(await nav().findByRole('button', { name: '会計連携の設定' }))
    expect(await screen.findByText(/ORCA（レセコン）の受付画面で受付を作らない運用にしてください/)).toBeTruthy()
  })
})

describe('#822 読み直しの前後で、選んだ行を取り違えない（HZ-001・HZ-108）', () => {
  const rows = () => screen.queryAllByRole('row').filter((r) => /RS\d{4}/.test(r.textContent ?? ''))
  const selected = () => rows().filter((r) => r.getAttribute('aria-selected') === 'true').map((r) => /RS\d{4}/.exec(r.textContent ?? '')?.[0])
  const reload = async () => {
    const b = screen.getByRole('button', { name: '一覧を読み直す' })
    b.focus()
    fireEvent.click(b)
  }
  async function openList(list: () => Response) {
    fakeServer({ list })
    renderAs(clerk)
    fireEvent.click(await nav().findByRole('button', { name: 'レセコンの受付' }))
    await screen.findByRole('row', { name: /RS0001/ })
  }

  it('選んだ行が読み直しで消えたら何も選ばず、もう一度読み直しても先頭の行を選ばない', async () => {
    let items = [rs1, rs2, rs3]
    await openList(() => json({ date: today, items }))
    fireEvent.click(await screen.findByRole('row', { name: /RS0002/ }))
    expect(selected()).toEqual(['RS0002'])
    items = [rs1, rs3]
    await reload()
    await waitFor(() => expect(rows()).toHaveLength(2))
    expect(selected()).toEqual([])
    expect(screen.queryByRole('region', { name: '選んだ行の操作' })).toBeNull()
    items = [rs1, rs3, rs9]
    await reload()
    await waitFor(() => expect(rows()).toHaveLength(3))
    expect(selected()).toEqual([])
  })

  it('別の日を読んでいる間は、前の日の行・件数・選んだ行の帯を1つも残さない（前の日の受付から患者を開かせない）', async () => {
    await openList(() => json({ date: today, items: [rs1, rs2] }))
    fireEvent.click(await screen.findByRole('row', { name: /RS0001/ }))
    expect(screen.getByRole('region', { name: '選んだ行の操作' })).toBeTruthy()
    let release: () => void = () => undefined
    const wait = new Promise<void>((r) => (release = r))
    vi.stubGlobal('fetch', async () => {
      await wait
      return json({ date: '2026-12-01', items: [{ ...rs3, serviceDate: '2026-12-01' }] })
    })
    fireEvent.change(screen.getByLabelText('日付'), { target: { value: '2026/12/01' } })
    fireEvent.click(screen.getByRole('button', { name: '日付を変える' }))
    expect(rows()).toHaveLength(0)
    expect(screen.queryByText(/受付 \d+件/)).toBeNull()
    expect(screen.queryByRole('region', { name: '選んだ行の操作' })).toBeNull()
    release()
    await screen.findByRole('row', { name: /RS0003/ })
  })

  it('読み直しを待つ間に別の行を選んだら、届いた後も選び直した行のままにする', async () => {
    let release: (() => void) | null = null
    let hold = false
    await openList(() => json({ date: today, items: [rs1, rs2, rs3] }))
    const base = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      if (hold && String(input).startsWith('/api/billing/receipt-visits?')) {
        await new Promise<void>((r) => (release = r))
        return json({ date: today, items: [rs3, rs2, rs1] })
      }
      return base(input, init)
    })
    fireEvent.click(await screen.findByRole('row', { name: /RS0001/ }))
    hold = true
    await reload()
    await waitFor(() => expect(release).not.toBeNull())
    fireEvent.click(screen.getByRole('row', { name: /RS0003/ }))
    release!()
    await waitFor(() => expect(/RS\d{4}/.exec(rows()[0]?.textContent ?? '')?.[0]).toBe('RS0003'))
    expect(selected()).toEqual(['RS0003'])
  })
})
