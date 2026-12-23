// 画面B の「3. 中途データ」の、受入テスト（medicalDataSend.acceptance.test.tsx）の外の振る舞いの試験（実装の試験。#543、docs/specs/billing-link-m3-ui.md 14節）。
// 来院の側の状態（結び付けの前・レセコンの受付の取消）、開いた直後のフォーカス、会計済みの置き場、照会の鍵、送る窓の失敗の文。架空の患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const taro = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const detail = {
  ...taro,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}
const acceptedAt = '2026-12-18T00:31:00Z'
const serverNow = '2026-12-18T05:55:00Z'
const LAB_CODE_MISSING = { code: 'lab-claim-code-missing', lines: [{ testName: '架空血糖' }] }

type Scene = {
  encounterStatus?: string
  /** 来院の状態（state）に重ねる値。 */
  visit?: Record<string, unknown>
  /** 中途データの状態に重ねる値。 */
  md?: Record<string, unknown>
  blockers?: unknown[]
  replies?: (() => Response | 'network')[]
  permissions?: string[]
}

function scene(o: Scene = {}) {
  const sent: { url: string; body: Record<string, unknown> }[] = []
  let previews = 0
  const attempt = { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null }
  const state = {
    status: 'accepted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    sameDayVisitSubmittedElsewhere: false,
    mode: 'submission',
    linked: true,
    unknownCause: null,
    submissionId: 's-visit-1',
    lastAttempt: attempt,
    externalVisitRef: 'V-0001',
    serverNow,
    changedAfterSubmission: null,
    receiptVisitCancellation: null,
    visitCancellation: null,
    ...o.visit,
  }
  const md = {
    status: 'not_submitted',
    previousAttemptNotDelivered: false,
    needsInquiry: false,
    submissionId: null,
    lastAttempt: null,
    warningCode: null,
    partialRegistered: [],
    awaitingBillingMark: 'not_tried',
    deletion: null,
    resendRequired: null,
    cancelledDiseaseCount: 0,
    serverNow,
    ...o.md,
  }
  const status = o.encounterStatus ?? 'awaiting_billing'
  const department = { id: 'dep-1', code: '01', name: '内科' }
  const blockers = o.blockers ?? []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') === 'POST') {
        sent.push({ url, body: JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown> })
        const replies = o.replies ?? [() => json({ ...md, status: 'accepted' })]
        const r = replies[Math.min(sent.length - 1, replies.length - 1)]()
        if (r === 'network') throw new TypeError('Failed to fetch')
        return r
      }
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') {
        // 受付一覧は古いことがある（取消の受付でも、開くまでは会計待ちのまま）
        const row = { ...taro, encounterId: 'e-1', status: 'awaiting_billing', age: 46, hasSameKana: false, hasActiveIdentityLink: false, acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', billing: { ...state, medicalData: md } }
        return json({ serviceDate: '2026-12-18', serverNow, items: [row] })
      }
      if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-18', acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', status })
      if (url === '/api/encounters/e-1/billing-submissions')
        return json({
          state,
          attempts: state.submissionId === null ? [] : [attempt],
          mode: state.mode,
          visitLink: state.linked ? { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff } : null,
          medicalData: md,
          medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', status: md.deletion },
        })
      if (url.startsWith('/api/encounters/e-1/medical-data-preview')) {
        previews++
        return json({
          patientId: 'p-1',
          encounterId: 'e-1',
          externalPatientNumber: 'RS0001',
          contentsVersion: blockers.length === 0 ? `cv-${previews}` : null,
          drugs: [],
          diseases: [],
          labs: [{ versionId: 'lv-1', testName: '架空HbA1c', destination: 'outside' }],
          nutrition: [],
          labsNotSent: [],
          nutritionRequestsAwaitingRecord: 0,
          blockers,
        })
      }
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return { sent, previews: () => previews }
}

const permissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate']
const clerk: Session = { userId: 'dev-clerk', displayName: '架空 医事', roles: ['clerk'], permissions, idleTimeoutSeconds: 600 }

async function open(session: Session = clerk) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  return screen.findByRole('region', { name: /^3\. 中途データ/ })
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const SEND = '中途データを確かめて送る'
const ENTER_ALL = 'すべて、レセコンで入れてください'
const ready = async (name: string) => {
  await waitFor(() => expect(screen.getByRole('button', { name })).toHaveProperty('disabled', false))
  return screen.getByRole('button', { name })
}
/** 節の操作のうち、主の形（塗り）のもの。 */
const primaryIn = (el: HTMLElement) =>
  within(el)
    .queryAllByRole('button')
    .filter((x) => /primary/.test(x.className))
    .map((x) => x.textContent)

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('14.11：画面を開いたときのフォーカス（UI-7-6）', () => {
  it('来院に操作がなければ、中途データの主な操作に置く（下見を読み終えてから）', async () => {
    scene()
    await open()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: SEND })))
  })

  it('HZ-171_送れなければ、止まる理由の知らせに置く', async () => {
    scene({ blockers: [LAB_CODE_MISSING] })
    await open()
    await waitFor(() => expect(norm(document.activeElement)).toContain('この受付の中途データは、1つも送っていません'))
  })

  it.each([
    ['相違では、重い方の［中途データを確かめて送り直す］でなく', { status: 'conflict', submissionId: 's-md-1' }, null, '中途データを照会する'],
    ['不明では', { status: 'unknown', submissionId: 's-md-1' }, null, '中途データを照会する'],
    ['送った後に変わっていれば', { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }, { parts: ['lab_orders'], lastChangedAt: '2026-12-18T02:00:00Z' }, '中途データを削除する'],
  ])('HZ-107_%s、主な操作の［照会］・直しの操作に置く', async (_name, md, changedAfterSubmission, name) => {
    scene({ md, visit: { changedAfterSubmission } })
    const section = await open()
    await waitFor(() => expect(document.activeElement).toBe(within(section).getByRole('button', { name })))
    expect(primaryIn(section)).toEqual([name])
  })

  it('来院の送信が先に要るときは、来院の操作に置き、中途データの操作は出さない（主の形は1つ）', async () => {
    scene({ encounterStatus: 'examination_finished', visit: { status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null }, blockers: [{ code: 'visit-link-missing', lines: null }] })
    const section = await open()
    await waitFor(() => expect(norm(section)).toContain('来院の送信が受理されると、中途データを送れます。'))
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '送信の内容を確かめる…' })))
    expect(within(section).queryByRole('button', { name: SEND })).toBeNull()
    expect(primaryIn(section)).toEqual([])
  })

  it('見るだけの職員では見出しのまま', async () => {
    scene()
    const section = await open({ ...clerk, permissions: permissions.filter((p) => p !== 'billing.operate') })
    await within(section).findByRole('table')
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: /^会計連携/ }))
  })
})

describe('来院・受付の状態と、中途データの操作', () => {
  it('結び付けの形でまだ結び付いていなければ、結び付けが先であることだけを出し、表も0件も出さない', async () => {
    scene({ visit: { mode: 'receipt_visit_link', status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null }, blockers: [{ code: 'visit-link-missing', lines: null }] })
    const section = await open()
    await waitFor(() => expect(norm(section)).toContain('レセコンの受付に結び付けると、中途データを送れます。'))
    expect(within(section).queryByRole('table')).toBeNull()
  })

  it.each([
    ['取消済み', { receiptVisitCancellation: 'cancelled_at_receipt' }, 'レセコンの受付は取消済みです。この受付の中途データは送れません。'],
    ['取消の結果待ち', { visitCancellation: 'unknown' }, 'レセコンにも手で入れないでください。'],
  ])('HZ-106・HZ-107_レセコンの受付が%sなら、止まる理由があっても送る操作もレセコンで入れる案内も出さない', async (_name, visit, text) => {
    scene({ visit, blockers: [LAB_CODE_MISSING] })
    const section = await open()
    await within(section).findByRole('table')
    expect(norm(section)).toContain(text)
    expect(norm(section)).not.toContain(ENTER_ALL)
    expect(within(section).queryByRole('button', { name: SEND })).toBeNull()
  })

  it('取消の受付では、中途データの内容（患者の情報）を読まない', async () => {
    const s = scene({ encounterStatus: 'cancelled' })
    const section = await open()
    await waitFor(() => expect(norm(section)).toContain('取り消された受付です。中途データは送れません。'))
    expect(s.previews()).toBe(0)
  })

  it('MD-V14_会計済みで未送信なら、送る操作を主の形にせず、すすめない文と同じ組に置く。止まる理由があれば、会計に入っているかを先に確かめさせる', async () => {
    scene({ encounterStatus: 'settled' })
    const section = await open()
    const button = await ready(SEND)
    expect(button.className).not.toMatch(/primary/)
    expect(norm(button.parentElement)).toContain('会計済みの受付です。中途データの送信をすすめません')
    cleanup()
    scene({ encounterStatus: 'settled', blockers: [LAB_CODE_MISSING] })
    const blocked = await open()
    await waitFor(() => expect(norm(blocked)).toContain('レセコンで会計に入っているかを確かめてください。入っていないときだけ、'))
    expect(section.isConnected).toBe(false)
  })

  it.each([
    ['送信中', { status: 'sending', submissionId: 's-md-1' }],
    ['一部だけ登録（REQ-503-7：送り直さない）', { status: 'partial', submissionId: 's-md-1', partialRegistered: ['drugs'] }],
    ['受理', { status: 'accepted', submissionId: 's-md-1' }],
  ])('14.6_%sでは、送る・送り直す操作を出さない', async (_name, md) => {
    scene({ md })
    const section = await open()
    await within(section).findByRole('table')
    for (const name of [SEND, '中途データを確かめて送り直す', '新しい内容で送り直す']) expect(within(section).queryByRole('button', { name })).toBeNull()
    expect(within(section).getByRole('button', { name: '状態を読み直す' })).toBeTruthy()
  })
})

describe('照会と、送る窓の失敗（HZ-107）', () => {
  it('14.6_中途データの照会の結果が分からなければ、同じ鍵でもう一度照会する。分かったら知らせにフォーカスを置く', async () => {
    const s = scene({ md: { status: 'unknown', submissionId: 's-md-1' }, replies: [() => problem(503, 'attempt-result-not-recorded'), () => 'network', () => json({})] })
    await open()
    for (let i = 1; i <= 3; i++) {
      fireEvent.click(await ready('中途データを照会する'))
      await waitFor(() => expect(s.sent).toHaveLength(i))
      if (i < 3) await waitFor(() => expect(norm(document.activeElement)).toContain('照会できたかどうか確かめられませんでした。'))
    }
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-1/inquiries')
    expect(s.sent[1]).toEqual(s.sent[0])
    expect(s.sent[2]).toEqual(s.sent[0])
    await waitFor(() => expect(norm(document.activeElement)).toContain('照会しました（14:55）。'))
  })

  it.each([
    ['receipt-medical-data-exists', 409, 'ZERO から送ったものではありません）。二重にしないよう、1つも送っていません。'],
    ['receipt-medical-data-list-unavailable', 503, 'レセコンの中途データを読めなかったため、1つも送っていません。'],
    ['visit-cancellation-unsettled', 409, 'レセコンの受付の状態が変わったため、1つも送っていません。'],
    ['encounter-cancelled', 409, 'この受付は取り消されています。何も送っていません。'],
    ['already-submitted', 409, 'この操作は受け付けられませんでした（ここからは送っていません）。'],
  ])('14.5_%s では窓を閉じ、送っていないことを書いて知らせにフォーカスを置く', async (type, status, text) => {
    const s = scene({ replies: [() => problem(status, type)] })
    await open()
    fireEvent.click(await ready(SEND))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain(text))
    expect(screen.queryByRole('dialog')).toBeNull()
    // ほかの職員が送った分がありうるときは「1つも」と書かない
    if (type === 'already-submitted') expect(norm(document.activeElement)).not.toContain('1つも')
    expect(s.sent).toHaveLength(1)
  })

  it('14.4_止まる理由の 409 の後、読み直した下見に理由がなくても黙らず、送れなかったことを書く', async () => {
    scene({ replies: [() => problem(409, 'open-order-drafts')] })
    await open()
    fireEvent.click(await ready(SEND))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain('中途データを送れませんでした（1つも送っていません）。'))
  })
})
