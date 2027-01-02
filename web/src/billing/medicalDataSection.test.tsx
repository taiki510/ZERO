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
  /** 1回でも送った後に読む中途データの状態（md に重ねる）。 */
  mdAfter?: Record<string, unknown>
  /** 2回目に送った後の台帳の読み直しを、これが解けるまで返さない。 */
  holdLedger?: Promise<void>
  blockers?: unknown[]
  labsNotSent?: unknown[]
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
  const mdBefore = {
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
  const mdNow = () => (sent.length > 0 && o.mdAfter !== undefined ? { ...mdBefore, ...o.mdAfter } : mdBefore)
  const status = o.encounterStatus ?? 'awaiting_billing'
  const department = { id: 'dep-1', code: '01', name: '内科' }
  const blockers = o.blockers ?? []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const md = mdNow()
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
      if (url === '/api/encounters/e-1/billing-submissions') {
        if (o.holdLedger !== undefined && sent.length > 1) await o.holdLedger
        return json({
          state,
          attempts: state.submissionId === null ? [] : [attempt],
          mode: state.mode,
          visitLink: state.linked ? { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff } : null,
          medicalData: md,
          medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', status: md.deletion },
        })
      }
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
          labsNotSent: o.labsNotSent ?? [],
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
const clerk: Session = { userId: 'dev-clerk', displayName: '架空 医事', roles: ['clerk'], permissions, idleTimeoutSeconds: 600, environment: null }

const workspace = (session: Session) => <Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />

async function open(session: Session = clerk) {
  render(workspace(session))
  return openBilling()
}

async function openBilling() {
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

  // 開いた直後に届くほかの応答（件数など）で画面が描き直されると、フォーカスを置くタイマー（0ms）が取り消され、どこにも置かれないことがあった（#1296 の CI で K-16 の通し試験が落ちた）。
  // 時間に頼らず順序を固定する：節が出て下見を読み始めた直後（タイマーより前のマイクロタスク）に描き直す。
  it.each([
    ['来院に操作がなければ、中途データの主な操作', {}, SEND],
    ['来院の送信が先に要るときは、来院の操作', { encounterStatus: 'examination_finished', visit: { status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null } }, '送信の内容を確かめる…'],
  ])('フォーカスを置く前に画面が描き直されても、置く（%s）', async (_name, o, name) => {
    scene(o)
    const view = render(workspace(clerk))
    const base = globalThis.fetch
    const focusedBefore: (string | undefined)[] = []
    vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).startsWith('/api/encounters/e-1/medical-data-preview') && focusedBefore.length === 0) {
        focusedBefore.push(undefined)
        queueMicrotask(() => {
          focusedBefore[0] = document.activeElement?.tagName
          view.rerender(workspace(clerk))
        })
      }
      return base(input, init)
    })
    await openBilling()
    const target = await ready(name)
    // 描き直したのは、フォーカスを置く前だった（後なら、この試験は何も確かめていない）
    expect(focusedBefore).toEqual(['BODY'])
    await waitFor(() => expect(document.activeElement).toBe(target))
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

  it('#1382_HZ-107_拒否の後の送り直しが、レセコンの受付の取消の結果待ちで断られたら（409 visit-cancellation-unsettled）、窓を閉じて理由を書き、もう一度送らない', async () => {
    const s = scene({ md: { status: 'rejected', submissionId: 's-md-1' }, replies: [() => problem(409, 'visit-cancellation-unsettled')] })
    await open()
    fireEvent.click(await ready('中途データを確かめて送り直す'))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送り直す' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンの受付の状態が変わったため、1つも送っていません。状態を読み直しました。来院の状態を確かめてください。'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(s.sent.map((x) => x.url)).toEqual(['/api/billing-submissions/s-md-1/resends'])
  })

  it('14.4_止まる理由の 409 の後、読み直した下見に理由がなくても黙らず、送れなかったことを書く', async () => {
    scene({ replies: [() => problem(409, 'open-order-drafts')] })
    await open()
    fireEvent.click(await ready(SEND))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain('中途データを送れませんでした（1つも送っていません）。'))
  })
})

describe('14.5：結果が分からない送信の確かめ直しが断られたとき（HZ-107。最初の送信は届いたかもしれない）', () => {
  const TAIL = '最初の送信がレセコンに届いたかは、読み直した中途データの状態で確かめてください。「受理」「送信中」「不明」なら、下の表の内容を、レセコンに手で入れないでください（二重になります）。'
  const accepted = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
  /** 送って、応答が届かない形にする。 */
  const sendLost = async () => {
    fireEvent.click(await ready(SEND))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain('送れたかどうか確かめられませんでした。'))
  }

  it.each([
    ['403', 403, 'forbidden', 'この操作の権限がないため、送られたかどうかを確かめられませんでした。必要なら管理者に頼んでください。'],
    ['404', 404, 'not-found', '送られたかどうかを確かめられませんでした。'],
    ['400', 400, 'validation', '送られたかどうかを確かめられませんでした。'],
    ['409 contents-changed', 409, 'contents-changed', 'ZERO の内容が変わったため、もう一度は送りませんでした。'],
    ['409 止まる理由', 409, 'lab-claim-code-missing', '送れない理由ができたため、もう一度は送りませんでした。'],
    ['409 receipt-medical-data-exists', 409, 'receipt-medical-data-exists', '（最初の送信で入ったものかもしれません）'],
    ['409 visit-link-changed', 409, 'visit-link-changed', 'レセコンの受付の状態が変わったため、もう一度は送りませんでした。'],
    ['409 already-submitted', 409, 'already-submitted', '確かめ直しは受け付けられませんでした。'],
    ['409 知らない種類', 409, 'something-new', '確かめ直しは受け付けられませんでした。'],
  ])('14.5_HZ-107_確かめ直しが %s：受理されているのに「送っていません」と書かず、読み直した状態を見るよう書いて、手で入れさせない', async (_name, status, type, text) => {
    const s = scene({ replies: [() => 'network', () => problem(status, type)], mdAfter: accepted })
    const section = await open()
    await sendLost()
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain(text))
    expect(norm(document.activeElement)).toContain(TAIL)
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(within(section).getByText('受理')).toBeTruthy())
    // 「1つも送っていません」「ここからは送っていません」「何も送っていません」「ZERO から送ったものではありません」のどれも出さない
    expect(norm(document.body)).not.toMatch(/送っていません|送ったものではありません/)
    expect(s.sent).toHaveLength(2)
    expect(s.sent[1]).toEqual(s.sent[0])
  })

  it('14.5_HZ-107_確かめ直しが断られた後、状態の読み直しが終わるまで、古い「未送信」を出さない', async () => {
    let release: () => void = () => undefined
    const holdLedger = new Promise<void>((r) => (release = r))
    scene({ replies: [() => 'network', () => problem(403, 'forbidden')], mdAfter: accepted, holdLedger })
    const section = await open()
    await sendLost()
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain(TAIL))
    expect(within(section).getByText('状態を読み直しています…')).toBeTruthy()
    expect(within(section).queryByText('未送信')).toBeNull()
    release()
    await waitFor(() => expect(within(section).getByText('受理')).toBeTruthy())
    expect(within(section).queryByText('状態を読み直しています…')).toBeNull()
  })

  it('14.5_HZ-107_窓を閉じた後の［送られたか確かめる］が 403 でも、同じ文にする', async () => {
    scene({ replies: [() => 'network', () => problem(403, 'forbidden')], mdAfter: accepted })
    const section = await open()
    await sendLost()
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
    fireEvent.click(await within(section).findByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain(TAIL))
    expect(norm(document.body)).not.toContain('送っていません')
  })

  it('14.5_HZ-107_確かめ直しでレセコンの一覧を読めなければ（503）、分からないままにして、同じ鍵の確かめ直しを残す', async () => {
    const s = scene({ replies: [() => 'network', () => problem(503, 'receipt-medical-data-list-unavailable'), () => json({ status: 'accepted' })], mdAfter: accepted })
    await open()
    await sendLost()
    for (const n of [2, 3]) {
      fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送られたか確かめる' }))
      await waitFor(() => expect(s.sent).toHaveLength(n))
      expect(s.sent[n - 1]).toEqual(s.sent[0])
      expect(norm(document.body)).not.toContain('送っていません')
      if (n === 2) await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('button', { name: '送られたか確かめる' })).toHaveProperty('disabled', false))
    }
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンが受理しました。'))
  })
})

describe('14.2・14.3：「レセコンに入れないで」と、入れる・会計を進める案内を同じ画面に並べない（HZ-106・HZ-168・HZ-170）', () => {
  const notSent = [{ orderedOn: '2026-11-19', orderedByName: '架空 一郎', testNames: ['架空HbA1c前回'] }]
  const HOLD = 'この受付で採った検査も、まだレセコンに入れないでください。採ったかどうかは、看護師に確かめてください。'

  it.each([
    ['患者番号の対応が変わった（HZ-106）', { blockers: [{ code: 'patient-link-changed', lines: null }] }, 'レセコンにも入れないで、管理者に知らせてください。'],
    ['手で入れるしかない理由と、書きかけの栄養指導（HZ-168・HZ-170）', { blockers: [LAB_CODE_MISSING, { code: 'open-nutrition-record-drafts', lines: { count: 1, authors: [{ staffId: 'n-1', displayName: '架空 栄子' }] } }] }, 'まだレセコンに入れないでください。'],
    ['レセコンの受付の取消の結果待ち', { visit: { visitCancellation: 'unknown' } }, 'レセコンにも手で入れないでください。'],
  ])('%s', async (_name, o, text) => {
    scene({ ...o, labsNotSent: notSent })
    const section = await open()
    await within(section).findByRole('table')
    expect(norm(section)).toContain(text)
    expect(norm(section)).toContain(HOLD)
    expect(norm(section)).toContain('架空HbA1c前回')
    expect(norm(document.body)).not.toMatch(/会計を進めて|レセコンで入れてください/)
  })

  // ---- 送信・削除の結果が分からない間（14.3・14.6。手で入れた検査を、後の照会が ZERO の送信と読む。HZ-107・HZ-171） ----

  const ENTER = 'この受付で採った検査だけ、レセコンで入れてください。採ったかどうかは、看護師に確かめてください。'
  // これから送る（送り直す）中途データの受理を見込める間は、順番（受理の後）を書く（billing-link-m3-ui.md 14.3。#822）
  const AFTER = 'この受付で採った検査だけ、中途データが受理された後に、レセコンで入れてください。採ったかどうかは、看護師に確かめてください。'
  const box = (el: HTMLElement) => norm(within(el).getByRole('group', { name: 'ZERO から送らない検査' }))
  const sent = { status: 'accepted', submissionId: 's-md-1' }

  it.each([
    ['送信が不明', { status: 'unknown', submissionId: 's-md-1' }, '照会で確かめるまで、レセコンで中途データを手で入れない'],
    ['送信中', { status: 'sending', submissionId: 's-md-1' }, '送信中'],
    ['削除が不明', { ...sent, deletion: 'unknown' }, '照会で確かめるまで、レセコンで中途データを手で直さないでください。'],
    ['削除を送信中', { ...sent, deletion: 'deleting' }, '削除を送っています。'],
  ])('HZ-107・HZ-171_中途データの%sの間は、送らない検査の枠も入れないよう書く', async (_name, md, text) => {
    scene({ md, labsNotSent: notSent })
    const section = await open()
    await within(section).findByRole('table')
    expect(norm(section)).toContain(text)
    expect(box(section)).toContain(HOLD)
    expect(box(section)).toContain('架空HbA1c前回')
    expect(norm(document.body)).not.toContain('レセコンで入れてください')
  })

  it.each([
    ['未送信', {}, AFTER],
    ['受理', sent, ENTER],
    ['一部だけ登録', { ...sent, status: 'partial', partialRegistered: ['drugs'] }, ENTER],
    ['拒否', { ...sent, status: 'rejected' }, ENTER],
    ['相違', { ...sent, status: 'conflict' }, ENTER],
    ['削除済み', { ...sent, deletion: 'deleted', resendRequired: true }, AFTER],
    ['削除できず残っている', { ...sent, deletion: 'still_present' }, ENTER],
    ['削除の拒否', { ...sent, deletion: 'rejected' }, ENTER],
  ])('結果が分かっている%sでは、採った検査を入れる案内のままにする（いつも「入れないで」にして検査を漏らさせない。HZ-168）', async (_name, md, text) => {
    scene({ md, labsNotSent: notSent })
    const section = await open()
    await within(section).findByRole('table')
    expect(box(section)).toContain(text)
  })

  it('HZ-107・HZ-171_送っている間と、送れたか分からない間は、窓の中の枠も、窓を閉じた後の節の枠も、確かめ直しの間も入れないよう書く。受理と分かったら入れる案内に戻す', async () => {
    const waits: ((r: Response) => void)[] = []
    const s = scene({ labsNotSent: notSent, mdAfter: { ...sent, awaitingBillingMark: 'marked' } })
    const base = globalThis.fetch
    // 送信の応答を、試験が返すまで止める。台帳は、確かめ直しが済むまで送る前のまま（届いたかを台帳からも言えない場面）
    let settledAt = false
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const r = await base(input, init)
      if (init?.method === 'POST') return new Promise<Response>((resolve) => waits.push(resolve))
      if (!settledAt && String(input) === '/api/encounters/e-1/billing-submissions') {
        const b = (await r.json()) as { medicalData: Record<string, unknown> }
        return json({ ...b, medicalData: { ...b.medicalData, status: 'not_submitted', submissionId: null } })
      }
      return r
    })
    const section = await open()
    fireEvent.click(await ready(SEND))
    const dialog = await screen.findByRole('dialog')
    expect(box(dialog)).toContain(AFTER)
    fireEvent.click(within(dialog).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(waits).toHaveLength(1))
    await waitFor(() => expect(box(dialog)).toContain(HOLD))
    waits[0](problem(503, 'attempt-result-not-recorded'))
    // 窓の中：結果が分からない間と、確かめ直しを送っている間
    await waitFor(() => expect(norm(dialog)).toContain('送れたかどうか確かめられませんでした。'))
    expect(box(dialog)).toContain(HOLD)
    fireEvent.click(within(dialog).getByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(waits).toHaveLength(2))
    expect(box(dialog)).toContain(HOLD)
    waits[1](problem(503, 'attempt-result-not-recorded'))
    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'やめる' })).toHaveProperty('disabled', false))
    // 窓を閉じた後：節の枠・見出し・表の題のどれも、送っていないと読ませない
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    const retry = await within(section).findByRole('button', { name: '送られたか確かめる' })
    const closed = () => {
      expect(box(section)).toContain(HOLD)
      expect(within(section).getByText('送れたか確かめていません')).toBeTruthy()
      expect(norm(section)).not.toMatch(/未送信|送っていません|送る内容|レセコンで入れてください/)
    }
    closed()
    // 台帳を読み直しても送る前のままなら、まだ分からない
    fireEvent.click(within(section).getByRole('button', { name: '状態を読み直す' }))
    await waitFor(() => expect(within(section).getByRole('button', { name: '状態を読み直す' }).getAttribute('aria-disabled')).toBeNull())
    closed()
    fireEvent.click(retry.isConnected ? retry : within(section).getByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(waits).toHaveLength(3))
    closed()
    settledAt = true
    waits[2](json({ status: 'accepted' }))
    await waitFor(() => expect(within(section).getByText('受理')).toBeTruthy())
    await waitFor(() => expect(box(section)).toContain(ENTER))
    expect(s.sent).toHaveLength(3)
  })

  it('HZ-107_送れたか分からないまま窓を閉じて読み直したら手で入れるしかない理由ができていても、理由だけを出し、「1つも送っていません」もすべてを入れる案内も出さない', async () => {
    const blockers: unknown[] = []
    scene({ labsNotSent: notSent, blockers, replies: [() => 'network'] })
    const section = await open()
    fireEvent.click(await ready(SEND))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain('送れたかどうか確かめられませんでした。'))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
    blockers.push(LAB_CODE_MISSING)
    fireEvent.click(await within(section).findByRole('button', { name: '状態を読み直す' }))
    await waitFor(() => expect(norm(section)).toContain('請求用コードのない検査が1件あります（架空血糖）。'))
    expect(box(section)).toContain(HOLD)
    expect(norm(section)).not.toMatch(/送っていません|レセコンで入れてください|未送信/)
    expect(within(section).getByRole('button', { name: '送られたか確かめる' })).toBeTruthy()
  })

  it('HZ-107_確かめ直しが断られた後、状態の読み直しが終わるまでは、枠も入れないよう書く', async () => {
    let release: () => void = () => undefined
    const holdLedger = new Promise<void>((r) => (release = r))
    scene({ labsNotSent: notSent, replies: [() => 'network', () => problem(403, 'forbidden')], mdAfter: sent, holdLedger })
    const section = await open()
    fireEvent.click(await ready(SEND))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toContain('送れたかどうか確かめられませんでした。'))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(within(section).getByText('状態を読み直しています…')).toBeTruthy())
    expect(box(section)).toContain(HOLD)
    release()
    await waitFor(() => expect(within(section).getByText('受理')).toBeTruthy())
    await waitFor(() => expect(box(section)).toContain(ENTER))
  })

  it('HZ-107_削除の応答が届かず、削除できたか分からない間も、枠に入れないよう書く', async () => {
    scene({ md: sent, visit: { changedAfterSubmission: { parts: ['lab_orders'], lastChangedAt: '2026-12-18T02:00:00Z' } }, labsNotSent: notSent, replies: [() => 'network'] })
    const section = await open()
    const del = await ready('中途データを削除する')
    expect(box(section)).toContain(ENTER)
    fireEvent.click(del)
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '中途データを削除する' }))
    await waitFor(() => expect(norm(section)).toContain('削除できたかどうか確かめられませんでした。'))
    await waitFor(() => expect(box(section)).toContain(HOLD))
  })

  it.each([
    ['警告つき受理', { status: 'accepted_with_warning', warningCode: 'K2' }, 'レセコンで受付の内容を確かめてください'],
    ['受理', {}, 'レセコンが受け付けました（レセコンの受付：V-0001）。'],
  ])('来院が%sで中途データが未送信なら、来院の節で会計を進めるよう促さない（HZ-171）', async (_name, visit, text) => {
    scene({ visit })
    await open()
    await ready(SEND)
    expect(norm(document.body)).toContain(text)
    expect(norm(document.body)).not.toContain('会計を進めて')
  })
})

describe('14.6・14.8：中途データを削除した後の状態（HZ-171・HZ-168）', () => {
  const sentMd = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked', cancelledDiseaseCount: 1 }
  const mark = (section: HTMLElement) => norm(within(section).getByRole('heading', { name: /^3\. 中途データ/ }).parentElement)

  it.each([
    ['止まる理由なし', []],
    ['止まる理由あり', [LAB_CODE_MISSING]],
  ])('削除して送り直していなければ、見出しを「受理」のままにせず、病名を比べて直す注意も出さない（%s）', async (_name, blockers) => {
    scene({ md: { ...sentMd, deletion: 'deleted', resendRequired: true }, blockers })
    const section = await open()
    await within(section).findByRole('table')
    expect(mark(section)).toContain('要対応：削除済み（送り直していない）')
    expect(mark(section)).not.toContain('受理')
    expect(norm(section)).not.toContain('病名が取消されました')
    expect(within(section).getByRole('button', { name: '新しい内容で送り直す' })).toHaveProperty('disabled', blockers.length > 0)
  })

  it('送り直すものがなければ「削除済み」だけにし、要対応にしない', async () => {
    scene({ md: { ...sentMd, deletion: 'deleted', resendRequired: false }, blockers: [{ code: 'medical-data-empty', lines: null }] })
    const section = await open()
    await within(section).findByRole('table')
    expect(mark(section)).toContain('削除済み')
    expect(mark(section)).not.toMatch(/要対応|受理/)
    expect(norm(section)).toContain('送り直すものはありません')
    expect(norm(section)).not.toContain('病名が取消されました')
  })

  it.each([
    ['still_present', '受理・要対応：削除できず、レセコンに残っている', true],
    ['rejected', '受理・レセコンが削除を受け付けなかった', true],
    // 「手で直さないで」と「比べて直して」を並べない（HZ-107）
    ['unknown', '受理・要対応：削除の結果が不明（照会が要る）', false],
    ['deleting', '受理・削除を送信中', false],
  ])('削除の状態 %s を見出しに出す。病名を比べて直す注意は、レセコンに中身が残っていると分かるときだけ出す', async (deletion, text, notice) => {
    scene({ md: { ...sentMd, deletion } })
    const section = await open()
    await within(section).findByRole('table')
    expect(mark(section)).toContain(text)
    expect(norm(section).includes('病名が取消されました')).toBe(notice)
  })
})

describe('#822 塗りの操作は画面に1つ・送らない検査の枠・開いた直後のフォーカス', () => {
  const attempt = (outcome: string, errorCode: string | null) => ({ submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome, errorCode, unknownCause: null })
  const filled = () => [...document.querySelectorAll('main [data-variant="primary"], section [data-variant="primary"]')].filter((b) => b.closest('[role="dialog"]') === null)
  const visitNotSent = { status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null }

  it.each<[string, Scene, number]>([
    ['来院が未送信', { encounterStatus: 'examination_finished', visit: visitNotSent }, 1],
    ['受理で、中途データが未送信', {}, 1],
    ['中途データが不明', { md: { status: 'unknown', submissionId: 's-md-1' } }, 1],
    ['中途データが相違', { md: { status: 'conflict', submissionId: 's-md-1' } }, 1],
    ['中途データが一部だけ登録（削除は主にしない）', { md: { status: 'partial', submissionId: 's-md-1', partialRegistered: ['drugs'] } }, 0],
    ['会計済みで、中途データが未送信', { encounterStatus: 'settled' }, 0],
  ])('VD-2-1_%s：塗りの操作は決めた数（1か0）だけ', async (_name, o, count) => {
    scene(o)
    await open()
    await within(await screen.findByRole('region', { name: /^3\. 中途データ/ })).findByRole('table')
    await screen.findByRole('button', { name: '会計の結果を照会する' })
    await waitFor(() => expect(filled().map((b) => b.textContent)).toHaveLength(count))
  })

  it.each<[string, Scene]>([
    ['一部だけ登録', { md: { status: 'partial', submissionId: 's-md-1', partialRegistered: ['drugs'] } }],
    ['会計済みで未送信', { encounterStatus: 'settled' }],
  ])('14.11_%s：開いた直後のフォーカスは「3. 中途データ」の見出しで、すすめない操作のボタンには置かない', async (_name, o) => {
    scene(o)
    const el = await open()
    await within(el).findByRole('table')
    await waitFor(() => expect(document.activeElement).toBe(within(el).getByRole('heading', { name: /^3\. 中途データ/ })))
  })

  const box = async (el: HTMLElement) => {
    await within(el).findByRole('table')
    return norm(within(el).getByRole('group', { name: 'ZERO から送らない検査' }))
  }
  const labsNotSent = [{ labOrderId: 'lo-7', orderedOn: '2026-11-19', orderedBy: 'd-1', orderedByName: '架空 一郎', testNames: ['架空HbA1c前回'] }]

  it('HZ-168_中身でない原因の拒否（認証の失敗）でも、手で入れるしかない理由があれば「受理された後に」と書かない（来ない受理を待たせない）', async () => {
    scene({ md: { status: 'rejected', rejectionCategory: 'auth_failure', submissionId: 's-md-1', lastAttempt: attempt('auth_failure', null) }, blockers: [LAB_CODE_MISSING], labsNotSent })
    expect(await box(await open())).not.toContain('受理された後に')
  })

  it('HZ-168_会計済みの受付では、符号13・14 でない拒否で送った後に内容が変わっていても「受理された後に」と書かない', async () => {
    scene({
      encounterStatus: 'settled',
      md: { status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1', lastAttempt: attempt('rejected', '10') },
      visit: { changedAfterSubmission: { parts: ['records'], lastChangedAt: '2026-12-18T05:34:00Z' } },
      labsNotSent,
    })
    expect(await box(await open())).not.toContain('受理された後に')
  })
})
