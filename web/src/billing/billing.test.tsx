// 会計連携（画面B・確かめ B2。#289、docs/specs/visit-flow.md 14.8節）を、偽のAPIで確かめる。APIの形は visit-flow.md 7.3節・billing-link.md 7節。
// 別の患者の会計に付く取り違え（HZ-106）、「不明」を「受理」と読み違えて二重に送ること（HZ-107、REQ-502 の2・REQ-503 の3）、
// 結果の分からない送信を新しい鍵で送り直すこと（REQ-501 の3）を残す。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import type { Attempt, AttemptOutcome, BillingState } from './api'
import { guideOf } from './format'
import { parseBillingView } from '../reception/api'
import { attentionSummary, billingCell } from '../reception/format'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

const jiro = { patientId: 'p-2', patientNumber: '789', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1990-02-02', sex: 'male' }
const taro = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }

const detail = (p: typeof jiro) => ({
  ...p,
  age: 36,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

const acceptedAt = '2026-12-04T00:31:00Z' // 09:31（Asia/Tokyo）
const serverNow = '2026-12-04T01:55:00Z'

const notSubmitted: BillingState = {
  status: 'not_submitted',
  previousAttemptNotDelivered: false,
  rejectionCategory: null,
  needsInquiry: false,
  sameDayVisitSubmittedElsewhere: false,
  mode: 'submission',
  linked: false,
  unknownCause: null,
  submissionId: null,
  lastAttempt: null,
  externalVisitRef: null,
  serverNow,
}

const attempt = (n: number, mode: 'send' | 'inquire', outcome: AttemptOutcome | null, errorCode: string | null = null): Attempt & Record<string, unknown> => ({
  submissionId: 's-1',
  attemptNumber: n,
  mode,
  startedAt: '2026-12-04T01:50:00Z',
  finishedAt: outcome === null ? null : '2026-12-04T01:51:00Z',
  outcome,
  errorCode,
  unknownCause: outcome === 'unknown' ? 'timeout' : null,
})

const unknownState: BillingState = { ...notSubmitted, status: 'unknown', needsInquiry: true, submissionId: 's-1', lastAttempt: attempt(1, 'send', 'unknown') }
const acceptedState: BillingState = { ...notSubmitted, status: 'accepted', submissionId: 's-1', lastAttempt: attempt(1, 'send', 'accepted'), externalVisitRef: 'V-0001' }

type Call = { method: string; url: string; body: Record<string, unknown> | null }

type Server = {
  encounterStatus?: string
  link?: boolean
  state?: BillingState
  attempts?: unknown[]
  /** 送信・照会・送り直し・対応づけの応答を、順に差し替える（なければ既定の応答）。 */
  submits?: (() => Response | Promise<Response>)[]
  inquiries?: (() => Response | Promise<Response>)[]
  resends?: (() => Response | Promise<Response>)[]
  links?: (() => Response)[]
  ledgerFails?: boolean
  /** 中途データの送信の状態（サーバーが返す形のまま。受付一覧の行と台帳の両方に載せる。billing-medical-data.md 6.3）。 */
  medicalData?: Record<string, unknown>
  /** 会計の結果（GET /settlement の settlement。billing-link-m3.md 14.9）。既定は照会なし。 */
  settlement?: Record<string, unknown>
  /** 会計の結果の照会・会計済みの応答を、順に差し替える。 */
  settlementInquiries?: (() => Response | Promise<Response>)[]
  settlementConfirms?: (() => Response | Promise<Response>)[]
}

const noSettlement = { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] }

function fakeServer(server: Server = {}) {
  const calls: Call[] = []
  let state: BillingState = server.state ?? notSubmitted
  let attempts: unknown[] = server.attempts ?? (state.lastAttempt === null ? [] : [state.lastAttempt])
  let link: unknown = server.link === false ? null : { externalPatientNumber: '12345', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' }
  const encStatus = server.encounterStatus ?? 'examination_finished'
  const settlement = () => server.settlement ?? noSettlement
  const row = (p: typeof jiro, encounterId: string) => ({
    encounterId,
    status: encStatus,
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 36,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'first',
    billing: server.medicalData === undefined ? state : { ...state, medicalData: server.medicalData },
  })
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow, items: [row(jiro, 'e-2'), row(taro, 'e-1')] })
    const enc = /^\/api\/encounters\/([^/]+)$/.exec(url)
    if (enc) {
      const p = enc[1] === 'e-1' ? 'p-1' : 'p-2'
      const at = enc[1] === 'e-9' ? '2026-12-04T00:02:00Z' : acceptedAt
      return json({ encounterId: enc[1], patientId: p, serviceDate: '2026-12-04', acceptedAt: at, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'first', status: encStatus })
    }
    if (/^\/api\/encounters\/[^/]+\/billing-submissions$/.test(url) && method === 'GET') {
      if (server.ledgerFails) throw new TypeError('network')
      return json(server.medicalData === undefined ? { state, attempts } : { state, attempts, medicalData: server.medicalData })
    }
    if (/^\/api\/encounters\/[^/]+\/billing-submissions$/.test(url) && method === 'POST') {
      const next = server.submits?.shift()
      if (next) return next()
      state = acceptedState
      attempts = [acceptedState.lastAttempt]
      return json(state)
    }
    if (url === '/api/billing-submissions/s-1/inquiries') {
      const next = server.inquiries?.shift()
      if (next) return next()
      state = acceptedState
      attempts = [...attempts, attempt(attempts.length + 1, 'inquire', 'found')]
      return json(state)
    }
    if (url === '/api/billing-submissions/s-1/resends') {
      const next = server.resends?.shift()
      if (next) return next()
      state = acceptedState
      return json(state)
    }
    if (/^\/api\/encounters\/[^/]+\/settlement$/.test(url)) return json({ settlement: settlement() })
    if (/^\/api\/encounters\/[^/]+\/settlement-inquiries$/.test(url)) {
      const next = server.settlementInquiries?.shift()
      if (next) return next()
      return json({ settlement: settlement() }, 201)
    }
    if (/^\/api\/encounters\/[^/]+\/settlement-confirmations$/.test(url)) {
      const next = server.settlementConfirms?.shift()
      if (next) return next()
      return json({ status: 'settled', confirmation: { confirmedAt: serverNow, confirmedBy: clerkStaff, mode: 'manual' } })
    }
    if (/^\/api\/patients\/[^/]+\/receipt-system-link$/.test(url)) {
      if (method === 'POST') {
        const next = server.links?.shift()
        if (next) return next()
        link = { externalPatientNumber: body?.externalPatientNumber, linkedAt: '2026-12-04T01:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' }
        return json(link, 201)
      }
      return json(link)
    }
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET') return json(detail(m[1] === 'p-1' ? taro : jiro))
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return { calls, setState: (s: BillingState) => (state = s) }
}

const basePermissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view']

const clerk: Session = { userId: 'dev-clerk', displayName: '架空 医事', roles: ['clerk'], permissions: [...basePermissions, 'billing.operate'], idleTimeoutSeconds: 600 }
const nurse: Session = { userId: 'dev-nurse', displayName: '架空 看護', roles: ['nurse'], permissions: basePermissions, idleTimeoutSeconds: 600 }

async function openBillingOf(name: RegExp, session: Session = clerk) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  await screen.findByRole('region', { name: /2\. 来院/ })
}

const stateRegion = () => screen.getByRole('region', { name: /2\. 来院/ })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('画面B：会計連携（REQ-501〜503、visit-flow.md 14.8節）', () => {
  it('REQ-501-5・HZ-106：対応づけは確かめの画面で ZERO の患者と番号を見比べてから送り、本文に表示していた患者番号を入れる。全角は半角に直して見せる', async () => {
    const { calls } = fakeServer({ link: false })
    await openBillingOf(/架空　次郎/)
    expect(screen.getByRole('heading', { name: /会計連携　対象：患者ID 0000789/ })).toBeTruthy()
    const input = screen.getByLabelText('レセコンの患者番号') as HTMLInputElement
    await waitFor(() => expect(document.activeElement).toBe(input)) // 次にすることの最初の操作（14.11節）
    expect(within(stateRegion()).getByText('先にレセコンの患者番号を対応づけてください（上の1）')).toBeTruthy()
    expect((within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }) as HTMLButtonElement).disabled).toBe(true)

    fireEvent.change(input, { target: { value: '12-3' } })
    fireEvent.click(screen.getByRole('button', { name: '対応づける…' }))
    expect(screen.getByText('半角の英数字（20文字まで）で入れてください')).toBeTruthy()
    expect(screen.queryByRole('dialog')).toBeNull()

    fireEvent.change(input, { target: { value: '９９００３' } })
    expect(input.value).toBe('99003')
    fireEvent.click(screen.getByRole('button', { name: '対応づける…' }))
    const dialog = screen.getByRole('dialog', { name: 'レセコンの患者番号を対応づける' })
    // 患者の枠は共通の部品の並び（氏名・カナ・患者ID・生年月日・性別。#822）
    expect(dialog.textContent).toContain('ZERO の患者：架空　次郎（カクウ　ジロウ）患者ID 0000789')
    expect(dialog.textContent).toContain('1990/02/02（満36歳）男')
    expect(dialog.textContent).toContain('レセコンの患者番号：99003')
    expect(dialog.textContent).toContain('今の版では付け替えられません')
    expect(document.activeElement).toBe(dialog) // 最初のフォーカスは見出し（確かめる内容。UI-5-4）
    fireEvent.click(within(dialog).getByRole('button', { name: '対応づける' }))
    await screen.findByText(/を対応づけました/)
    const post = calls.find((c) => c.method === 'POST' && c.url.endsWith('/receipt-system-link'))!
    expect(post.url).toBe('/api/patients/p-2/receipt-system-link')
    expect(post.body).toEqual({ externalPatientNumber: '99003', confirmedPatientNumber: '789' })
    expect(screen.getByText(/未確認：対応づけたときは、レセコンの患者と照らし終えていません。送る前に照らします/)).toBeTruthy()
    expect(screen.getByText(/対応づけ：架空 医事/)).toBeTruthy()
  })

  it('REQ-501-5：別の患者に使われている番号の 409 は相手を出さずに文で知らせ、入力を残す', async () => {
    fakeServer({ link: false, links: [() => problem(409, 'external-number-in-use')] })
    await openBillingOf(/架空　次郎/)
    const input = screen.getByLabelText('レセコンの患者番号') as HTMLInputElement
    fireEvent.change(input, { target: { value: 'ZQ1' } })
    fireEvent.click(screen.getByRole('button', { name: '対応づける…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '対応づける' }))
    await screen.findByText('この番号は、既に別の患者に対応づけられています（先頭の 0 や、大文字・小文字だけが違う番号も同じ番号とみなします）。番号を確かめてください。番号が正しいときは、管理者に知らせてください。')
    expect(input.value).toBe('ZQ1')
  })

  it('REQ-501-1：受付が診察終了より前なら、送信を押せず理由を出す', async () => {
    fakeServer({ encounterStatus: 'in_examination' })
    await openBillingOf(/架空　次郎/)
    expect(within(stateRegion()).getByText('診察が終わり、記録が確定してから送れます')).toBeTruthy()
    expect((within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('REQ-501-1：送信の確かめに送る内容の全体と患者を出し、受付と受付の患者を本文に入れて送る。応答の状態をそのまま出す', async () => {
    const { calls } = fakeServer()
    await openBillingOf(/架空　次郎/)
    const open = within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' })
    await waitFor(() => expect(document.activeElement).toBe(open))
    fireEvent.click(open)
    const dialog = screen.getByRole('dialog', { name: '会計連携に送信する' })
    expect(dialog.textContent).toContain('架空　次郎（カクウ　ジロウ）患者ID 00007891990/02/02（満36歳）男')
    expect(dialog.textContent).toContain('送る内容：レセコンの患者番号 12345（未確認）／診療日 2026/12/04／診療科 内科')
    expect(dialog.textContent).toContain('担当医 架空 一郎／来院の種類 初診／確定した記録：あり')
    expect(document.activeElement).toBe(dialog)
    fireEvent.click(within(dialog).getByRole('button', { name: '送信する' }))
    await screen.findByText('レセコンが受け付けました（レセコンの受付：V-0001）。')
    expect(screen.queryByRole('dialog')).toBeNull()
    const post = calls.find((c) => c.method === 'POST' && c.url === '/api/encounters/e-2/billing-submissions')!
    expect(post.body?.patientId).toBe('p-2')
    expect(typeof post.body?.idempotencyKey).toBe('string')
    expect(within(stateRegion()).queryByRole('button')).toBeNull() // 受理：操作なし
  })

  it('REQ-501-3：応答が届かない送信は「確かめられませんでした」と出し、同じ鍵で送り直すだけにする。閉じても新しい鍵の送信を出さない', async () => {
    const { calls } = fakeServer({ submits: [() => Promise.reject(new TypeError('network')), () => problem(503, 'commit-outcome-unknown')] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信する' }))
    await screen.findByText(/送信できたかどうか確かめられませんでした。［送信されたか確かめる］を押してください（同じ送信としてもう一度送ります。二重には送りません）/)
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信されたか確かめる' }))
    await screen.findByRole('button', { name: '送信されたか確かめる' })

    // 閉じても、画面には［送信されたか確かめる］だけが残り、新しい鍵で送る［送信の内容を確かめる…］は出ない。
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
    expect(within(stateRegion()).queryByRole('button', { name: '送信の内容を確かめる…' })).toBeNull()
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信されたか確かめる' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信されたか確かめる' }))
    await screen.findByText(/レセコンが受け付けました/)

    const keys = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/billing-submissions')).map((c) => c.body?.idempotencyKey)
    expect(keys).toHaveLength(3)
    expect(new Set(keys).size).toBe(1)
  })

  it('REQ-502-2・REQ-503-3：「不明」は注意の枠と文字で出し、照会だけを出して送り直しを出さない。照会は確かめずに送り、受理になる', async () => {
    const { calls } = fakeServer({ state: unknownState })
    await openBillingOf(/架空　次郎/)
    const label = within(stateRegion()).getByText('要対応：不明（照会が要る）')
    expect(label.closest('[data-mark="caution"]')).not.toBeNull()
    expect(within(stateRegion()).getByText('要対応：届いたかどうか分かりません（時間切れなど）。二重に登録しないよう、送り直す前に［照会する］を押してください')).toBeTruthy()
    expect(within(stateRegion()).queryByRole('button', { name: /送り直し|送信の内容/ })).toBeNull()
    const inquireButton = within(stateRegion()).getByRole('button', { name: '照会する' })
    await waitFor(() => expect(document.activeElement).toBe(inquireButton))
    fireEvent.click(inquireButton)
    expect(screen.queryByRole('dialog')).toBeNull()
    await screen.findByText(/レセコンが受け付けました/)
    const call = calls.find((c) => c.url === '/api/billing-submissions/s-1/inquiries')!
    expect(call.body).toMatchObject({ patientId: 'p-2', encounterId: 'e-2' })
  })

  it('REQ-503-3：照会の応答が届かなければ、同じ鍵でもう一度照会する', async () => {
    const { calls } = fakeServer({ state: unknownState, inquiries: [() => Promise.reject(new TypeError('network'))] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '照会する' }))
    await screen.findByText(/照会できたかどうか確かめられませんでした/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '照会する' }))
    await screen.findByText(/レセコンが受け付けました/)
    const keys = calls.filter((c) => c.url.endsWith('/inquiries')).map((c) => c.body?.attemptKey)
    expect(keys).toHaveLength(2)
    expect(keys[0]).toBe(keys[1])
  })

  it('REQ-503-3：照会が200で中身が読めなくても結果が分からない扱いにし、同じ鍵でもう一度照会する（送信と同じ）', async () => {
    const { calls } = fakeServer({ state: unknownState, inquiries: [() => json({ unexpected: true })] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '照会する' }))
    await screen.findByText(/照会できたかどうか確かめられませんでした/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '照会する' }))
    await screen.findByText(/レセコンが受け付けました/)
    const keys = calls.filter((c) => c.url.endsWith('/inquiries')).map((c) => c.body?.attemptKey)
    expect(keys).toHaveLength(2)
    expect(keys[0]).toBe(keys[1])
  })

  it('HZ-107：照会で見つからなかった中途データ（未送信・前回は届かなかった）は、画面B と受付一覧で黙らず要対応として出す', async () => {
    const medicalData = { status: 'not_submitted', previousAttemptNotDelivered: true, needsInquiry: false, warningCode: null, partialRegistered: [], awaitingBillingMark: 'not_tried' }
    fakeServer({ state: acceptedState, medicalData })
    await openBillingOf(/架空　次郎/)
    const line = within(screen.getByRole('region', { name: /^3\. 中途データ/ })).getByText('要対応：未送信（前回は届かなかった）')
    expect(line.className).toContain('caution') // 注意の印（共通部品の Mark。白黒でも見分けられる形）
    cleanup()
    fakeServer({ state: acceptedState, medicalData })
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    const row = await screen.findByRole('row', { name: /架空　次郎/ })
    expect(within(row).getByText('受理／中途データ：要対応：未送信（前回は届かなかった）')).toBeTruthy()
  })

  it('REQ-503-1：拒否（業務のエラー）は符号を文に入れ、送り直しの確かめに前回の結果を出して、同じ送信に送り直す', async () => {
    const rejected: BillingState = { ...notSubmitted, status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-1', lastAttempt: attempt(1, 'send', 'rejected', 'E99') }
    const { calls } = fakeServer({ state: rejected })
    await openBillingOf(/架空　次郎/)
    expect(within(stateRegion()).getByText('要対応：レセコンが受け付けませんでした（符号 E99）。レセコンで患者・受付の内容を確かめてから、送り直してください')).toBeTruthy()
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送り直しの内容を確かめる…' }))
    const dialog = screen.getByRole('dialog', { name: '会計連携に送り直す' })
    expect(dialog.textContent).toContain('前回の結果：拒否（業務のエラー）（符号 E99） 10:51。前回と同じ内容を送ります。')
    fireEvent.click(within(dialog).getByRole('button', { name: '送り直す' }))
    await screen.findByText(/レセコンが受け付けました/)
    expect(calls.find((c) => c.url === '/api/billing-submissions/s-1/resends')?.body).toMatchObject({ patientId: 'p-2', encounterId: 'e-2' })
  })

  it('HZ-107：同じ日・同じ診療科の別の受付で送っていたら、受付時刻を入れた文と、その受付を開く操作を出す', async () => {
    fakeServer({ submits: [() => problem(409, 'same-day-visit-already-submitted', { encounterId: 'e-9' })] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信する' }))
    await screen.findByText(/要対応：同じ日・同じ診療科の別の受付（09:02 受付）で、この患者の来院を既にレセコンへ送っています。この受付はレセコンで直接扱ってください/)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(within(stateRegion()).getByRole('button', { name: 'その受付の会計連携を開く' })).toBeTruthy()
  })

  it.each([
    ['physician-link-missing', '担当医にレセコンの医師コードが対応づけられていないため、送れません。管理者に医師の対応づけを頼んでください。'],
    ['department-link-missing', '受付の診療科にレセコンの診療科コードが対応づけられていないため、送れません。管理者に診療科の対応づけを頼んでください。'],
  ])('REQ-501-5・#427：医師・診療科の対応がない 409（%s）は、管理者に対応づけを頼む文を出す', async (type, text) => {
    fakeServer({ submits: [() => problem(409, type)] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信する' }))
    expect(await screen.findByText(text)).toBeTruthy()
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('HZ-107：409 に受付がない（別の患者の送信）ときは、受付時刻も開く操作も出さない', async () => {
    fakeServer({ submits: [() => problem(409, 'same-day-visit-already-submitted')] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信する' }))
    await screen.findByText(/要対応：同じ日・同じ診療科の別の受付で、この患者の来院を既に/)
    expect(screen.queryByRole('button', { name: 'その受付の会計連携を開く' })).toBeNull()
    await act(async () => {})
    expect(screen.queryByText(/受付）で/)).toBeNull()
  })

  it('REQ-503-6：送信の記録を番号の順に、種類・時刻・結果の分類・符号で出す。患者番号は出さない', async () => {
    const after: BillingState = { ...acceptedState, lastAttempt: attempt(3, 'send', 'accepted') }
    fakeServer({ state: after, attempts: [attempt(3, 'send', 'accepted'), attempt(1, 'send', 'unknown'), attempt(2, 'inquire', 'not_found')] })
    await openBillingOf(/架空　次郎/)
    const table = screen.getByRole('table', { name: /送信と照会の記録/ })
    const rows = within(table).getAllByRole('row').slice(1).map((r) => r.textContent)
    expect(rows).toEqual(['1送信10:5010:51不明（時間切れなど）―', '2照会10:5010:51見つからなかった―', '3送信10:5010:51受理―'])
  })

  it('REQ-503-6：記録がないときは「まだ送信していません」', async () => {
    fakeServer()
    await openBillingOf(/架空　次郎/)
    expect(screen.getByText('まだ送信していません。')).toBeTruthy()
  })

  it('REQ-701：医事職員でない職員（billing.operate なし）は、状態と記録を見られるが操作のボタンが出ない', async () => {
    fakeServer({ state: unknownState, link: false })
    await openBillingOf(/架空　次郎/, nurse)
    expect(within(stateRegion()).getByText('要対応：不明（照会が要る）')).toBeTruthy()
    expect(screen.queryByRole('button', { name: /照会する|対応づける|送信の内容|送り直し/ })).toBeNull()
    expect(screen.queryByLabelText('レセコンの患者番号')).toBeNull()
    expect(screen.getByText(/この画面は見るだけです/)).toBeTruthy()
  })

  it('UI-6-10：状態を読めなければ、前の内容を出さずに文を出す', async () => {
    fakeServer({ ledgerFails: true })
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /架空　次郎/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
    await screen.findByText('会計連携の状態を読み込めませんでした。通信を確かめて、もう一度試してください。')
    expect(screen.queryByRole('region', { name: /2\. 来院/ })).toBeNull()
  })
})

describe('画面B・B2のフォーカス（UI-7-6、visit-flow.md 14.11節）', () => {
  const active = () => document.activeElement as HTMLElement

  it('UI-7-6：送信の間と結果が分からないとき、フォーカスは確かめの画面の中にあり、Tab で外へ出ない。結果が分からなければ Esc で閉じ、［送信されたか確かめる］に置く', async () => {
    let fail: (e: Error) => void = () => undefined
    fakeServer({ submits: [() => new Promise<Response>((_, reject) => (fail = reject))] })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }))
    const dialog = screen.getByRole('dialog', { name: '会計連携に送信する' })
    const send = within(dialog).getByRole('button', { name: '送信する' })
    send.focus()
    fireEvent.click(send)
    // 送信の間：押せなくなったボタンでなく「送信しています…」に置く。押せる操作がないので Tab は止め、Esc では閉じない。
    await waitFor(() => expect(active().textContent).toContain('送信しています…'))
    expect(dialog.contains(active())).toBe(true)
    expect(fireEvent.keyDown(active(), { key: 'Tab' })).toBe(false)
    fireEvent.keyDown(active(), { key: 'Escape' })
    expect(screen.getByRole('dialog')).toBe(dialog)

    await act(async () => fail(new TypeError('network')))
    // 結果が分からない：その文に置く（慎重に読ませる）。Tab は中の操作へ移り、後ろの画面へ出ない。
    await waitFor(() => expect(active().textContent).toContain('送信できたかどうか確かめられませんでした'))
    expect(dialog.contains(active())).toBe(true)
    // 最初の止まりは、キーボードでスクロールする内容の区画（共通の DialogBody。#822）。そこから先はブラウザが窓の中の次の操作（［やめる］）へ移す
    expect(fireEvent.keyDown(active(), { key: 'Tab' })).toBe(false)
    expect(active()).toBe(within(dialog).getByRole('region', { name: '送る内容' }))
    within(dialog).getByRole('button', { name: '送信されたか確かめる' }).focus()
    expect(fireEvent.keyDown(active(), { key: 'Tab' })).toBe(false)
    expect(dialog.contains(active())).toBe(true)
    fireEvent.keyDown(active(), { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(active()).toBe(within(stateRegion()).getByRole('button', { name: '送信されたか確かめる' })))
  })

  it('UI-7-6・14.11：送信の結果が出て閉じた後は、読み直しの後に次にすることの最初の操作（なければ見出し）に置く', async () => {
    fakeServer()
    await openBillingOf(/架空　次郎/)
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送信する' }))
    await screen.findByText(/レセコンが受け付けました/)
    // 受理：操作がないので見出し。
    await waitFor(() => expect(active()).toBe(screen.getByRole('heading', { name: /会計連携　対象：患者ID 0000789/ })))
  })

  it('UI-7-6・14.11：照会で見つからなかったら、読み直しの後に［送り直しの内容を確かめる…］に置く（Enter → Tab でなく、続けて Enter で確かめへ）', async () => {
    const notFound: BillingState = { ...notSubmitted, previousAttemptNotDelivered: true, submissionId: 's-1', lastAttempt: attempt(2, 'inquire', 'not_found') }
    const server = fakeServer({ state: unknownState, inquiries: [() => json(notFound)] })
    await openBillingOf(/架空　次郎/)
    const inquireButton = within(stateRegion()).getByRole('button', { name: '照会する' })
    await waitFor(() => expect(active()).toBe(inquireButton))
    server.setState(notFound)
    fireEvent.click(inquireButton)
    const resendButton = await within(stateRegion()).findByRole('button', { name: '送り直しの内容を確かめる…' })
    await waitFor(() => expect(active()).toBe(resendButton))
    expect((resendButton as HTMLButtonElement).disabled).toBe(false)
  })

  it('UI-7-6・14.11：対応づけの後は［送信の内容を確かめる…］に置く', async () => {
    fakeServer({ link: false })
    await openBillingOf(/架空　次郎/)
    fireEvent.change(screen.getByLabelText('レセコンの患者番号'), { target: { value: '99001' } })
    fireEvent.click(screen.getByRole('button', { name: '対応づける…' }))
    const dialog = screen.getByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '対応づける' }))
    await screen.findByText(/を対応づけました/)
    await waitFor(() => expect(active()).toBe(within(stateRegion()).getByRole('button', { name: '送信の内容を確かめる…' })))
  })

  it('UI-7-6：別の患者に使われている番号の 409 の後は、入力の欄に置く', async () => {
    fakeServer({ link: false, links: [() => problem(409, 'external-number-in-use')] })
    await openBillingOf(/架空　次郎/)
    const input = screen.getByLabelText('レセコンの患者番号')
    fireEvent.change(input, { target: { value: 'ZQ1' } })
    fireEvent.click(screen.getByRole('button', { name: '対応づける…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '対応づける' }))
    await screen.findByText('この番号は、既に別の患者に対応づけられています（先頭の 0 や、大文字・小文字だけが違う番号も同じ番号とみなします）。番号を確かめてください。番号が正しいときは、管理者に知らせてください。')
    await waitFor(() => expect(active()).toBe(input))
  })

  it('送り直しの結果が分からないまま閉じたら、状態の文（「送り直してください」）を出さず、注意の文と［送り直されたか確かめる］だけにする', async () => {
    const rejected: BillingState = { ...notSubmitted, status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-1', lastAttempt: attempt(1, 'send', 'rejected', 'E99') }
    fakeServer({ state: rejected, resends: [() => Promise.reject(new TypeError('network'))] })
    await openBillingOf(/架空　次郎/)
    expect(within(stateRegion()).getByText(/要対応：レセコンが受け付けませんでした/)).toBeTruthy()
    fireEvent.click(within(stateRegion()).getByRole('button', { name: '送り直しの内容を確かめる…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送り直す' }))
    await within(screen.getByRole('dialog')).findByText(/送り直せたかどうか確かめられませんでした/)
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
    expect(within(stateRegion()).queryByText(/要対応：レセコンが受け付けませんでした/)).toBeNull()
    expect(within(stateRegion()).getByText(/送り直せたかどうか確かめられませんでした/)).toBeTruthy()
    await waitFor(() => expect(active()).toBe(within(stateRegion()).getByRole('button', { name: '送り直されたか確かめる' })))
  })
})

describe('画面R1：受付一覧から会計連携を開く（visit-flow.md 14.3節）', () => {
  it('REQ-105：医事職員は行の上の Enter で会計連携を開く。開くのは選んだ行の患者と受付', async () => {
    const { calls } = fakeServer()
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    const row = await screen.findByRole('row', { name: /架空　太郎/ })
    fireEvent.keyDown(row, { key: 'Enter' })
    await screen.findByRole('heading', { name: /会計連携　対象：患者ID 0001234　架空　太郎/ })
    // 見出しは開いた直後に出るが、台帳の読み込みはその後の effect で始まる。読み込みが終わって状態の欄が出るまで待ってから、どの受付を読んだかを確かめる（ほかの試験の openBillingOf と同じ待ち方）。
    await screen.findByRole('region', { name: /2\. 来院/ })
    expect(calls.some((c) => c.url === '/api/encounters/e-1/billing-submissions')).toBe(true)
    expect(calls.some((c) => c.url === '/api/encounters/e-2/billing-submissions')).toBe(false)
  })

  it('HZ-107：同じ日・同じ診療科の2つ目の受付は、一覧で普通の「未送信」と見分けられる（要対応には数えない）', async () => {
    fakeServer({ state: { ...notSubmitted, sameDayVisitSubmittedElsewhere: true } })
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    expect((await screen.findAllByText('未送信（同じ日・同じ診療科は別の受付で送信済み）')).length).toBe(2)
    expect(screen.getByText('会計連携の要対応：0件')).toBeTruthy()
  })
})

describe('14.8節の表：状態ごとの文と操作を一つに決める（guideOf）', () => {
  const finished = { status: 'examination_finished' as const }
  const cases: [string, BillingState, string, string | null][] = [
    ['未送信（送れる）', notSubmitted, '', 'send'],
    ['送信中', { ...notSubmitted, status: 'sending', submissionId: 's-1', lastAttempt: attempt(1, 'send', null) }, '送信しています（10:50 に開始）。少し待ってから［状態を読み直す］を押してください', 'reload'],
    ['受理', acceptedState, 'レセコンが受け付けました（レセコンの受付：V-0001）。', null],
    ['不明', unknownState, '要対応：届いたかどうか分かりません（時間切れなど）。二重に登録しないよう、送り直す前に［照会する］を押してください', 'inquire'],
    [
      '不明（照会でも分からない）',
      { ...unknownState, lastAttempt: attempt(2, 'inquire', 'unknown') },
      '要対応：照会でも分かりませんでした。少し待ってから、もう一度［照会する］を押してください。続くときは管理者に知らせてください',
      'inquire',
    ],
    [
      '未送信（つながらなかった）',
      { ...notSubmitted, previousAttemptNotDelivered: true, submissionId: 's-1', lastAttempt: attempt(1, 'send', 'not_delivered') },
      '要対応：前回の送信はレセコンに届きませんでした（つながらなかった）。送り直せます',
      'resend',
    ],
    [
      '未送信（照会で見つからなかった）',
      { ...notSubmitted, previousAttemptNotDelivered: true, submissionId: 's-1', lastAttempt: attempt(2, 'inquire', 'not_found') },
      '要対応：前回の送信はレセコンに届きませんでした（照会で見つからなかった）。送り直せます',
      'resend',
    ],
    [
      '拒否（認証の失敗）',
      { ...notSubmitted, status: 'rejected', rejectionCategory: 'auth_failure', submissionId: 's-1', lastAttempt: attempt(1, 'send', 'auth_failure') },
      '要対応：レセコンへの接続の設定（認証）に問題があります。管理者に知らせてください。直ったら送り直せます',
      'resend',
    ],
    [
      '拒否（他端末使用中）',
      { ...notSubmitted, status: 'rejected', rejectionCategory: 'other_terminal_in_use', submissionId: 's-1', lastAttempt: attempt(1, 'send', 'other_terminal_in_use', '90') },
      '要対応：レセコンでこの患者を別の端末が開いています。閉じてもらってから送り直してください',
      'resend',
    ],
  ]
  it.each(cases)('REQ-502-2・REQ-503-3：%s', (_name, state, text, action) => {
    const g = guideOf(finished, true, state)
    expect(g.text ?? '').toBe(text)
    expect(g.action).toBe(action)
    expect(g.actionDisabled).toBe(false)
  })
})

describe('#429 相違（conflict）：受理・不明と同じ見た目にしない（billing-link-m3-ui.md 6.1・6.2）', () => {
  const finished = { status: 'examination_finished' as const }
  const conflict: BillingState = {
    ...unknownState,
    status: 'conflict',
    differentItems: ['physician', 'visit_time'],
    lastAttempt: attempt(2, 'inquire', 'found_different'),
  }

  it('REQ-502-1・HZ-107：画面B は違う項目を文字で出し、［照会する］と［送り直しの内容を確かめる…］を出す', () => {
    const g = guideOf(finished, true, conflict)
    expect(g.text).toContain('内容が違います（違う項目：担当医、受付時刻）')
    expect(g.text).toContain('受理と扱っていません')
    expect(g.attention).toBe(true)
    expect(g.action).toBe('inquire')
    expect(g.secondary).toBe('resend')
  })

  it('REQ-502-4：受付一覧の列の文字は「相違」で、要対応の件数に「相違」として数える', () => {
    const row = { status: 'awaiting_billing' as const, billing: { ...conflict } }
    expect(billingCell(row)).toEqual({ text: '要対応：相違（レセコンに内容の違う受付がある）', attention: true })
    expect(billingCell(row).text).not.toBe(billingCell({ status: 'awaiting_billing', billing: { ...acceptedState } }).text)
    expect(billingCell(row).text).not.toBe(billingCell({ status: 'awaiting_billing', billing: { ...unknownState } }).text)
    expect(attentionSummary([row])).toBe('会計連携の要対応：1件（相違 1）')
  })

  it('REQ-502-1：応答の differentItems を読み、相違なのに項目がなければ形の誤りにする', () => {
    expect(parseBillingView({ status: 'conflict', differentItems: ['department'], previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false }).differentItems)
      .toEqual(['department'])
    expect(() => parseBillingView({ status: 'conflict', differentItems: [], previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false })).toThrow()
    expect(() => parseBillingView({ status: 'conflict', differentItems: ['insurance'], previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false })).toThrow()
  })
})

// ---- 4. 会計の結果（billing-link-m3.md 14.4・14.6・14.9。M3-13、#542） ----

const inquiredAt = '2026-12-04T01:50:00Z' // 10:50（Asia/Tokyo）

const found = (invoices: unknown[], extra: Record<string, unknown> = {}) => ({
  ...noSettlement,
  state: 'found',
  inquiryId: 'q-1',
  inquiredAt,
  inquiredBy: clerkStaff,
  invoices,
  allowedActions: ['inquire', 'confirm'],
  ...extra,
})

const invoice = (n: string, billed: number | null, paid: number | null, unpaid: number | null, group: string | null = null) => ({
  invoiceNumber: n,
  groupInvoiceNumber: group,
  billed: billed === null ? { obtained: false, yen: null } : { obtained: true, yen: billed },
  paid: paid === null ? { obtained: false, yen: null } : { obtained: true, yen: paid },
  unpaid: unpaid === null ? { obtained: false, yen: null } : { obtained: true, yen: unpaid },
})

const settlementRegion = () => screen.getByRole('region', { name: '4. 会計の結果' })

describe('画面B の「4. 会計の結果」（REQ-510、REQ-502 の3、billing-link-m3.md 14.9）', () => {
  it('REQ-510-1・2：伝票番号・請求額・入金額・未収と照会日時・照会した職員を出し、2伝票は2行のまま合計を出さない', async () => {
    fakeServer({ state: acceptedState, encounterStatus: 'awaiting_billing', settlement: found([invoice('INV001', 3210, 3000, 210, 'G01'), invoice('INV002', 1000, 1000, 0, 'G01')]) })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText('INV001')
    expect(region.textContent).toContain('照会：2026/12/04 10:50（架空 医事）')
    const rows = within(region).getAllByRole('row')
    expect(rows).toHaveLength(3) // 見出し＋伝票2行（足し合わせた行がない）
    expect(rows[1].textContent).toBe('INV001G013,210 円3,000 円210 円')
    expect(rows[2].textContent).toBe('INV002G011,000 円1,000 円0 円')
    expect(within(region).getByRole('table').textContent).not.toMatch(/合計/)
    expect(region.textContent).not.toContain('4,210')
  })

  it('REQ-510-3・HZ-130：取得できなかった金額は「取得できなかった」と出し、0 円と出さない', async () => {
    fakeServer({ state: acceptedState, encounterStatus: 'awaiting_billing', settlement: found([invoice('INV001', 3210, null, null)]) })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText('INV001')
    const row = within(region).getAllByRole('row')[1]
    // 入金額・未収の欄は「取得できなかった」だけで、0 円を出さない。
    expect(row.textContent).toBe('INV001―3,210 円取得できなかった取得できなかった')
  })

  it('REQ-510-3・HZ-130：照会できなかった（unavailable）は「取得できなかった」と出し、金額・0円・「伝票はまだありません」を出さない', async () => {
    fakeServer({ state: acceptedState, settlement: { ...noSettlement, state: 'unavailable', cause: 'timeout', inquiryId: 'q-1', inquiredAt, inquiredBy: clerkStaff } })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText(/取得できなかった（0円ではありません）/)
    expect(region.textContent).not.toMatch(/\d 円/)
    expect(region.textContent).not.toContain('伝票はまだありません')
    expect(within(region).queryByRole('button', { name: '会計済みにする…' })).toBeNull()
  })

  it('REQ-510-3：伝票がない（not_found）は「伝票はまだありません」と出し、取得できなかったと分ける', async () => {
    fakeServer({ state: acceptedState, settlement: { ...noSettlement, state: 'not_found', inquiryId: 'q-1', inquiredAt, inquiredBy: clerkStaff } })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText(/伝票はまだありません/)
    expect(region.textContent).not.toContain('取得できなかった')
  })

  it('HZ-106：患者が一致しない（patient_mismatch）は「患者が一致しないため表示しません」だけで、伝票・金額を出さず会計済みにできない', async () => {
    fakeServer({ state: acceptedState, settlement: { ...noSettlement, state: 'patient_mismatch', cause: 'identity_differs', inquiryId: 'q-1', inquiredAt, inquiredBy: clerkStaff } })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText(/患者が一致しないため表示しません/)
    expect(within(region).queryByRole('table')).toBeNull()
    expect(region.textContent).not.toMatch(/円/)
    expect(within(region).queryByRole('button', { name: '会計済みにする…' })).toBeNull()
  })

  it('HZ-106：応答が patient_mismatch なのに伝票を含んでいたら、形の誤りとして何も出さない', async () => {
    fakeServer({ state: acceptedState, settlement: { ...found([invoice('INV001', 3210, 3210, 0)]), state: 'patient_mismatch', cause: 'identity_differs' } })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText(/会計の結果を読み込めませんでした/)
    expect(region.textContent).not.toContain('INV001')
  })

  it('HZ-129：決められない（ambiguous）は理由と数を出し、伝票・金額を出さず会計済みにできない', async () => {
    fakeServer({ state: acceptedState, settlement: { ...noSettlement, state: 'ambiguous', cause: 'receipt_visits_not_one', candidateCount: 2, inquiryId: 'q-1', inquiredAt, inquiredBy: clerkStaff } })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText(/伝票が複数あり決められません/)
    expect(region.textContent).toContain('レセコンに、この患者・この日・この診療科の受付が2件あり')
    expect(region.textContent).not.toMatch(/円/)
    expect(within(region).queryByRole('button', { name: '会計済みにする…' })).toBeNull()
  })

  it('REQ-510-1：照会は開いている受付の患者を本文に入れて送り、応答の結果を出す', async () => {
    const { calls } = fakeServer({
      state: acceptedState,
      settlementInquiries: [() => json({ settlement: found([invoice('INV009', 500, 500, 0)]) }, 201)],
    })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await within(region).findByText(/まだ照会していません/)
    fireEvent.click(within(region).getByRole('button', { name: '会計の結果を照会する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.url === '/api/encounters/e-2/settlement-inquiries')).toBe(true))
    const post = calls.find((c) => c.method === 'POST' && c.url === '/api/encounters/e-2/settlement-inquiries')!
    expect(post.body).toEqual({ patientId: 'p-2' })
  })

  it('REQ-510-4・UI-5-1：会計済みは確かめの画面で患者・受付・伝票と金額を出してから、受付の患者・照会・鍵を本文に入れて送る', async () => {
    const { calls } = fakeServer({ state: acceptedState, encounterStatus: 'awaiting_billing', settlement: found([invoice('INV001', 3210, 3210, 0)]) })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    fireEvent.click(await within(region).findByRole('button', { name: '会計済みにする…' }))
    const dialog = screen.getByRole('dialog', { name: '受付を会計済みにする' })
    expect(dialog.textContent).toContain('架空　次郎（カクウ　ジロウ）患者ID 00007891990/02/02（満36歳）男')
    expect(dialog.textContent).toContain('診療日 2026/12/04／内科')
    expect(dialog.textContent).toContain('伝票番号 INV001：請求額 3,210 円／入金額 3,210 円／未収 0 円')
    expect(document.activeElement).not.toBe(within(dialog).getByRole('button', { name: '会計済みにする' })) // UI-5-4
    fireEvent.click(within(dialog).getByRole('button', { name: '会計済みにする' }))
    await screen.findByText('受付を「会計済み」にしました。')
    const post = calls.find((c) => c.method === 'POST' && c.url === '/api/encounters/e-2/settlement-confirmations')!
    expect(post.body).toMatchObject({ patientId: 'p-2', inquiryId: 'q-1' })
    expect(typeof post.body?.idempotencyKey).toBe('string')
  })

  it('REQ-510-4：会計済みの結果が分からないときは、同じ鍵で確かめ直す（二重にしない）', async () => {
    const { calls } = fakeServer({
      state: acceptedState,
      encounterStatus: 'awaiting_billing',
      settlement: found([invoice('INV001', 3210, 3210, 0)]),
      settlementConfirms: [() => problem(503, 'x')],
    })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(await within(settlementRegion()).findByRole('button', { name: '会計済みにする…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '会計済みにする' }))
    const retry = await within(screen.getByRole('dialog')).findByRole('button', { name: '会計済みになったか確かめる' })
    fireEvent.click(retry)
    await screen.findByText('受付を「会計済み」にしました。')
    const posts = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/settlement-confirmations'))
    expect(posts).toHaveLength(2)
    expect(posts[1].body?.idempotencyKey).toBe(posts[0].body?.idempotencyKey)
  })

  it('REQ-510-4：照会が古くなった（409 settlement-inquiry-stale）ときは会計済みにせず、読み直して知らせる', async () => {
    const { calls } = fakeServer({
      state: acceptedState,
      encounterStatus: 'awaiting_billing',
      settlement: found([invoice('INV001', 3210, 3210, 0)]),
      settlementConfirms: [() => problem(409, 'settlement-inquiry-stale')],
    })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(await within(settlementRegion()).findByRole('button', { name: '会計済みにする…' }))
    const before = calls.filter((c) => c.url.endsWith('/settlement') && c.method === 'GET').length
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '会計済みにする' }))
    await screen.findByText(/確かめの画面を開いた後に、この受付の照会か受付が変わりました/)
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(calls.filter((c) => c.url.endsWith('/settlement') && c.method === 'GET').length).toBeGreaterThan(before))
  })

  it('REQ-510（医師・看護師）：会計の結果は読めるが、照会・会計済みのボタンを出さない', async () => {
    fakeServer({ state: acceptedState, encounterStatus: 'awaiting_billing', settlement: found([invoice('INV001', 3210, 3210, 0)]) })
    await openBillingOf(/架空　次郎/, nurse)
    const region = settlementRegion()
    await within(region).findByText('INV001')
    expect(within(region).queryByRole('button', { name: '会計の結果を照会する' })).toBeNull()
    expect(within(region).queryByRole('button', { name: '会計済みにする…' })).toBeNull()
  })

  it('REQ-510-4：会計済みの受付は、会計済みにした職員・日時を出し、会計済みのボタンを出さない', async () => {
    fakeServer({
      state: acceptedState,
      encounterStatus: 'settled',
      settlement: found([invoice('INV001', 3210, 3210, 0)], { allowedActions: ['inquire'], confirmation: { confirmedAt: inquiredAt, confirmedBy: clerkStaff, mode: 'manual' } }),
    })
    await openBillingOf(/架空　次郎/)
    const region = settlementRegion()
    await waitFor(() => expect(region.textContent).toContain('会計済み：2026/12/04 10:50　架空 医事'))
    expect(within(region).queryByRole('button', { name: '会計済みにする…' })).toBeNull()
  })

  // #1012：会計の結果が先に返り、受付の読み直しで状態が変わると会計の結果をもう一度読む。2回目の読み直しが
  // フォーカスを置くタイマー（0ms）より先でも後でも、ボタンに置く。順序を固定するため、0ms のタイマーを 300ms に延ばす。
  it.each([
    ['受付の読み直しが、フォーカスを置くタイマーより先', 100],
    ['受付の読み直しが、フォーカスを置くタイマーより後', 600],
  ])('UI-7-6：会計済みにした後、「次にすること」のボタンにフォーカスを置く（%s）', async (_name, encounterDelay) => {
    fakeServer({ state: acceptedState, encounterStatus: 'awaiting_billing', settlement: found([invoice('INV001', 3210, 3210, 0)]) })
    const base = globalThis.fetch
    const realSetTimeout = window.setTimeout.bind(window)
    const wait = (ms: number) => new Promise((resolve) => realSetTimeout(resolve, ms))
    let settled = false
    let reads = 0
    let answered = 0
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const res = await base(input, init)
      if (url.endsWith('/settlement-confirmations')) settled = true
      else if (settled && url === '/api/encounters/e-2') {
        await wait(encounterDelay)
        return json({ ...((await res.json()) as object), status: 'settled' })
      } else if (settled && url === '/api/encounters/e-2/settlement') {
        await wait(reads++ === 0 ? 50 : 700)
        answered++
        return json({ settlement: found([invoice('INV001', 3210, 3210, 0)], { allowedActions: ['inquire'], confirmation: { confirmedAt: inquiredAt, confirmedBy: clerkStaff, mode: 'manual' } }) })
      }
      return res
    })
    await openBillingOf(/架空　次郎/)
    fireEvent.click(await within(settlementRegion()).findByRole('button', { name: '会計済みにする…' }))
    const spy = vi.spyOn(window, 'setTimeout').mockImplementation(((fn: () => void, ms?: number) => realSetTimeout(fn, ms === 0 ? 300 : ms)) as typeof window.setTimeout)
    try {
      fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '会計済みにする' }))
      // 2回の読み直しがどちらも返ってから確かめる（途中の、一度置いたフォーカスを合格にしない）。
      await waitFor(() => expect(answered).toBe(2))
      await waitFor(() => expect(document.activeElement).toBe(within(settlementRegion()).getByRole('button', { name: '会計の結果を照会する' })))
    } finally {
      spy.mockRestore()
    }
  })

  it('REQ-502-3：受付一覧の会計連携の列は、最新の照会が伝票を見つけたら「会計確定済み」を足し、受理の文字を消さない', () => {
    const view = parseBillingView({ ...acceptedState, settlement: { state: 'found', inquiredAt } })
    expect(billingCell({ status: 'awaiting_billing', billing: view })).toEqual({ text: '受理／会計確定済み', attention: false })
    const unavailable = parseBillingView({ ...acceptedState, settlement: { state: 'unavailable', inquiredAt } })
    expect(billingCell({ status: 'awaiting_billing', billing: unavailable }).text).toBe('受理')
    expect(billingCell({ status: 'cancelled', billing: view }).text).toBe('―')
  })
})
