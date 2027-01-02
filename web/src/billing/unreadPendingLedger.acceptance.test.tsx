// #1326（リスクA）の実装前の受入テスト：台帳を最後に読めたときに中途データの結果が分からなかった受付（不明・送信中）で、台帳の読み直しに失敗しても、
// 「手で入れないで」の注意が消えないこと（HZ-107）。実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 設計：docs/specs/billing-link-m3-ui.md 14.5「台帳を読み直せないとき」・14.6、docs/specs/diseases-ui.md 14.16。もとの指摘：PR #1317 の3役割の「既存の問題」。
// この画面から送った操作の結果が分からない場面（同じ鍵の確かめ直しを残す）は unknownResult.*.test.tsx（#1309）が確かめている。ここは、この画面から何も送っていない場面と、照会の後だけ。
// 注意の文は、設計にある文の要の所だけを照らす（前後の文は実装で決める）。「下の表の内容を、レセコンに…」（#822）になっても通る。
// 名前の頭が【回帰】の試験は、実装の前から通る（注意を残す場面を広げすぎないための確かめ）。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
/** 中継機の時間切れなど、ZERO の符号のない失敗。 */
const html = (status: number) => new Response(`<html><body>${status}</body></html>`, { status, headers: { 'Content-Type': 'text/html' } })
const serverNow = '2026-12-18T05:55:00Z'

const people: Record<string, Json> = {
  'p-1': { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' },
  'p-2': { patientId: 'p-2', patientNumber: '5678', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1975-05-05', sex: 'female' },
}
const detailOf = (id: string) => ({
  ...people[id],
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${id}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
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

/** 読み直しの失敗の仕方。受付・対応の読みだけが失敗しても、画面B は台帳を読めなかったものとして扱う（3つを一緒に読む）。 */
const failures = ['通信の失敗', '500', '404', '403', '受付だけ500', '対応だけ通信の失敗'] as const
type Failure = (typeof failures)[number]

type Visit = {
  readonly encounterId: string
  /** 受付の患者（試験の途中で替えると、読み直した受付が別の患者のものになる）。 */
  patientId: string
  readonly acceptedAt: string
  readonly department: { id: string; code: string; name: string }
  status: string
  /** 中途データの状態（次の読みから効く）。 */
  md: Json
}
type Server = {
  readonly visits: Record<string, Visit>
  fail: Failure | null
  /** 台帳の読みを待たせる（始まった読みは、始まったときの gate を待つ）。 */
  gate: Promise<void> | null
  replies: (() => Response | '通信の失敗')[]
  readonly sent: { url: string; body: Json }[]
  ledgerReads: number
}

const internal = { id: 'dep-1', code: '01', name: '内科' }
const skin = { id: 'dep-2', code: '11', name: '皮膚科' }

function serve(md: Json, init: { settled?: boolean; others?: Record<'e-2' | 'e-3', Json>; replies?: Server['replies'] } = {}): Server {
  const visit = (encounterId: string, patientId: string, acceptedAt: string, department: Visit['department'], m: Json): Visit => ({
    encounterId,
    patientId,
    acceptedAt,
    department,
    status: init.settled === true ? 'settled' : 'awaiting_billing',
    md: m,
  })
  const s: Server = { visits: { 'e-1': visit('e-1', 'p-1', '2026-12-18T00:31:00Z', internal, md) }, fail: null, gate: null, replies: init.replies ?? [], sent: [], ledgerReads: 0 }
  if (init.others !== undefined) {
    // e-2：同じ患者の、同じ日の別の受付。e-3：別の患者の受付
    s.visits['e-2'] = visit('e-2', 'p-1', '2026-12-18T01:12:00Z', skin, init.others['e-2'])
    s.visits['e-3'] = visit('e-3', 'p-2', '2026-12-18T01:40:00Z', internal, init.others['e-3'])
  }
  const visitAttempt = { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null }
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
    lastAttempt: visitAttempt,
    externalVisitRef: 'V-0001',
    serverNow,
    changedAfterSubmission: null,
    receiptVisitCancellation: null,
    visitCancellation: null,
  }
  const mdOf = (v: Visit): Json => ({
    status: 'not_submitted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: v.md.status === 'unknown',
    submissionId: null,
    lastAttempt: null,
    warningCode: null,
    partialRegistered: [],
    awaitingBillingMark: 'not_tried',
    changedAfterSubmission: null,
    deletion: null,
    resendRequired: null,
    cancelledDiseaseCount: 0,
    serverNow,
    ...v.md,
  })
  const encounterOf = (v: Visit) => ({ encounterId: v.encounterId, patientId: v.patientId, serviceDate: '2026-12-18', acceptedAt: v.acceptedAt, department: v.department, attendingPhysician: doctor, visitKind: 'first', status: v.status })
  const failed = (f: Failure): Response => {
    if (f === '500' || f === '受付だけ500') return html(500)
    if (f === '404') return problem(404, 'not-found')
    if (f === '403') return problem(403, 'forbidden')
    throw new TypeError('Failed to fetch')
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
      const url = String(input)
      if ((request?.method ?? 'GET') === 'POST') {
        s.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Json })
        const r = s.replies[s.sent.length - 1]?.() ?? '通信の失敗'
        if (r === '通信の失敗') throw new TypeError('Failed to fetch')
        return r
      }
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters')
        return json({
          serviceDate: '2026-12-18',
          serverNow,
          items: Object.values(s.visits).map((v) => ({ ...encounterOf(v), ...people[v.patientId], age: 46, hasSameKana: false, hasActiveIdentityLink: false, billing: { ...state, medicalData: mdOf(v) } })),
        })
      const link = /^\/api\/patients\/(p-\d)\/receipt-system-link$/.exec(url)
      if (link !== null) {
        if (s.fail === '対応だけ通信の失敗') return failed(s.fail)
        return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      }
      const person = /^\/api\/patients\/(p-\d)(\?.*)?$/.exec(url)
      if (person !== null) return json(detailOf(person[1]))
      const encounter = /^\/api\/encounters\/(e-\d)(\/[a-z-]+)?(\?.*)?$/.exec(url)
      const v = encounter === null ? undefined : s.visits[encounter[1]]
      if (encounter === null || v === undefined) return new Response('', { status: 404 })
      switch (encounter[2] ?? '') {
        case '':
          return s.fail === '受付だけ500' ? failed(s.fail) : json(encounterOf(v))
        case '/billing-submissions': {
          s.ledgerReads++
          const { gate, fail } = s
          if (gate !== null) await gate
          if (fail !== null && fail !== '受付だけ500' && fail !== '対応だけ通信の失敗') return failed(fail)
          const md = mdOf(v)
          return json({
            correctionContentsVersion: 'ccv-1', // ［レセコンで直した］の前に見た内容の印（#1327）。null なら押せない形になる
            state,
            attempts: [visitAttempt],
            mode: 'submission',
            visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
            medicalData: md,
            medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: md.deletion, needsInquiry: md.deletion === 'unknown', lastAttempt: null },
          })
        }
        case '/medical-data-preview':
          return json({
            patientId: v.patientId,
            encounterId: v.encounterId,
            externalPatientNumber: 'RS0001',
            contentsVersion: 'cv-1',
            drugs: [],
            diseases: [{ versionId: 'dv-1', name: '架空病名', coded: true, modifiers: [], changeKind: 'registration', primary: true, suspected: false, startedOn: '2026-12-01', outcome: 'none', outcomeOn: null }],
            labs: [],
            nutrition: [],
            labsNotSent: [],
            nutritionRequestsAwaitingRecord: 0,
            blockers: [],
          })
        case '/settlement':
          return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
        default:
          return new Response('', { status: 404 })
      }
    }),
  )
  return s
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}
/** 会計連携を見るだけの職員（billing.operate がない）。 */
const viewer: Session = { ...clerk, userId: 'dev-nurse', displayName: '架空 看護', roles: ['nurse'], permissions: ['patient.basic.read', 'appointment.manage.view', 'billing.operate.view'] }

// ---- 画面の操作 ----

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const page = () => norm(document.body)
const button = (name: string) => screen.queryByRole('button', { name })
const section = () => screen.queryByRole('region', { name: /^3\. 中途データ/ })
const RELOAD = '状態を読み直す'
const INQUIRE = '中途データを照会する'

const start = (session: Session) => render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
/** 受付一覧から、患者の氏名と診療科で選んだ受付の会計連携を開く。 */
async function openFromList(name: RegExp, department: string) {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  const row = await waitFor(() => {
    const found = screen.getAllByRole('row', { name }).find((r) => norm(r).includes(department))
    expect(found).toBeDefined()
    return found!
  })
  fireEvent.click(row)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
}
const contentsRead = () => waitFor(() => expect(within(section()!).getByRole('table')).toBeTruthy())
async function openBilling(session: Session = clerk) {
  start(session)
  await openFromList(/架空\s太郎/, '内科')
  await contentsRead()
}
/** ［状態を読み直す］を押す。本物のブラウザと同じに、押せなくなったボタンからフォーカスを body に落とす（jsdom では残る）。 */
async function reload() {
  await waitFor(() => {
    const b = screen.getByRole('button', { name: RELOAD })
    expect(b).toHaveProperty('disabled', false)
    expect(b.getAttribute('aria-disabled')).not.toBe('true')
  })
  const b = screen.getByRole('button', { name: RELOAD })
  b.focus()
  fireEvent.click(b)
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
}
const READ_FAILED = /会計連携の状態を読み込めませんでした|この受付の会計連携を開けませんでした|この操作の権限がありません/
/** 読み直しが失敗して終わり、もう一度読み直せるようになるまで待つ。 */
const readFailed = () =>
  waitFor(() => {
    expect(page()).toMatch(READ_FAILED)
    expect(screen.getByRole('button', { name: RELOAD })).toHaveProperty('disabled', false)
  })
async function reloadFailing(s: Server, how: Failure = '500') {
  s.fail = how
  await reload()
  await readFailed()
}
async function reloadOk(s: Server, md?: Json) {
  s.fail = null
  if (md !== undefined) s.visits['e-1'].md = md
  await reload()
  await waitFor(() => expect(page()).not.toMatch(READ_FAILED))
  await contentsRead()
  // 節の［状態を読み直す］は、下見も読み終えると押せるようになる
  await waitFor(() => expect(screen.getByRole('button', { name: RELOAD }).getAttribute('aria-disabled')).not.toBe('true'))
}

// ---- 期待 ----

/** 送信の結果が分からない間の注意と、削除の結果が分からない間の注意（設計にある文の要の所）。 */
const NOT_ENTER = /レセコンに手で入れないでください/
const NOT_FIX = /レセコンの中途データを手で直したり入れたりしないでください/
const ANY_CAUTION = /手で(入れない|直したり入れたりしない|直さない)で/
/** 台帳を読めていないのに書いてはいけない文（信じて手で入れると二重になる）。 */
const CLAIM = /何も変えていません|送っていません|送り直していません|削除していません|送れませんでした|状態を読み直しました|結果が分かっている|未送信|受理/

/** 台帳を読み直せない間の画面：節3 に注意が残り、前に読んだ状態・表・ほかの操作は出さない（14.5）。 */
function expectHeld(caution: RegExp, at = '') {
  const el = section()
  expect(el, `${at}：節3 がない（注意が節ごと消えた）`).not.toBeNull()
  expect(norm(el), `${at}：注意がない`).toMatch(caution)
  expect(norm(el), `${at}：状態の文字`).toContain('状態を読めません')
  expect(page(), at).not.toMatch(CLAIM)
  expect(screen.queryByRole('table'), `${at}：前に読んだ表が残っている`).toBeNull()
  for (const name of [INQUIRE, '削除を照会する', '中途データを確かめて送る', '中途データを確かめて送り直す', '中途データを削除する', 'レセコンで直した', '削除を送り直す', '送られたか確かめる'])
    expect(button(name), `${at}：［${name}］が出ている`).toBeNull()
  expect(screen.getAllByRole('button', { name: RELOAD }), `${at}：［状態を読み直す］は1つだけ`).toHaveLength(1)
}
/** 今の表示のまま：読み込みの失敗だけで、節3 も注意も残さない。 */
function expectNothingHeld(at = '') {
  expect(section(), `${at}：節3 が残っている`).toBeNull()
  expect(page(), at).not.toMatch(ANY_CAUTION)
}

const sent = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
const attempt = (outcome: string, errorCode: string | null = null) => ({ submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome, errorCode, unknownCause: outcome === 'unknown' ? 'timeout' : null })
const unknown = { status: 'unknown', submissionId: 's-md-1', lastAttempt: attempt('unknown') }
/** 台帳を最後に読めたときに、結果が分からなかった状態。 */
const pending: Record<string, { md: Json; caution: RegExp }> = {
  不明: { md: unknown, caution: NOT_ENTER },
  送信中: { md: { status: 'sending', submissionId: 's-md-1' }, caution: NOT_ENTER },
  削除の結果が不明: { md: { ...sent, deletion: 'unknown' }, caution: NOT_FIX },
  削除を送信中: { md: { ...sent, deletion: 'deleting' }, caution: NOT_FIX },
}
/** 台帳を最後に読めたときに、結果が分かっていた状態。 */
const known: Record<string, Json> = {
  未送信: {},
  '未送信（前回は届かなかった）': { status: 'not_submitted', submissionId: 's-md-1', previousAttemptNotDelivered: true },
  受理: sent,
  警告つき受理: { ...sent, status: 'accepted_with_warning', warningCode: 'K1' },
  一部だけ登録: { status: 'partial', submissionId: 's-md-1', partialRegistered: ['diseases'] },
  拒否: { status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1', lastAttempt: attempt('rejected', 'E02') },
  削除済み: { ...sent, deletion: 'deleted', resendRequired: true },
  '削除済み（送り直すものなし）': { ...sent, deletion: 'deleted', resendRequired: false },
  削除できず残っている: { ...sent, deletion: 'still_present' },
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('#1326 受入条件1：「不明」の中途データを照会した後、続く読み直しが失敗しても、手で入れないことを伝える注意が残る（HZ-107）', () => {
  it.each([
    ['200（サーバーでは受理に変わった）', () => json({ ...sent, serverNow }), sent, '500'],
    ['200（照会しても不明のまま）', () => json({ ...unknown, serverNow }), unknown, '通信の失敗'],
    ['409 inquiry-not-needed（別の職員が先に照会した）', () => problem(409, 'inquiry-not-needed'), sent, '500'],
    ['409 submission-in-progress', () => problem(409, 'submission-in-progress'), pending['送信中'].md, '通信の失敗'],
    ['404', () => problem(404, 'not-found'), unknown, '403'],
  ] as const)('照会が %s：二度押しでも照会は1件。注意が残り、「読み直しました」「結果が分かっている」「受理」と書かない。読み直せたら台帳の状態に替わる', async (_name, reply, next, how) => {
    const s = serve(unknown, { replies: [reply] })
    await openBilling()
    s.fail = how
    s.visits['e-1'].md = next
    await waitFor(() => expect(button(INQUIRE)).toHaveProperty('disabled', false))
    fireEvent.click(button(INQUIRE)!)
    fireEvent.click(button(INQUIRE)!)
    await readFailed()

    expectHeld(NOT_ENTER)
    expect(s.sent).toHaveLength(1)
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-1/inquiries')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
    // 照会のボタンも照会の知らせも消えるが、フォーカスは body に落ちず、節3 の中（残した注意か、節の見出し）にある（UI-7-6）
    await waitFor(() => expect(section()!.contains(document.activeElement)).toBe(true))

    await reloadOk(s)
    expect(norm(section())).not.toContain('状態を読めません')
    if (next === sent) {
      expect(within(section()!).getByText('受理')).toBeTruthy()
      expect(page()).not.toMatch(ANY_CAUTION)
    } else expect(norm(section())).toMatch(next === unknown ? /要対応：不明/ : /送信中/)
    expect(s.sent).toHaveLength(1)
  })

  it.each([
    ['応答が届かない', () => '通信の失敗'],
    ['504', () => html(504)],
    ['403（権限がない）', () => problem(403, 'forbidden')],
  ] as [string, Server['replies'][number]][])('照会が %s（自動では読み直さない）。その後に押した［状態を読み直す］が失敗しても、注意が残る', async (_name, reply) => {
    const s = serve(unknown, { replies: [reply] })
    await openBilling()
    await waitFor(() => expect(button(INQUIRE)).toHaveProperty('disabled', false))
    fireEvent.click(button(INQUIRE)!)
    await waitFor(() => expect(norm(section())).toMatch(/照会できたかどうか確かめられませんでした|この操作の権限がありません/))
    s.fail = '500'
    await reload()
    await waitFor(() => expect(page()).toMatch(/会計連携の状態を読み込めませんでした/))
    await readFailed()
    expectHeld(NOT_ENTER)
  })
})

describe('#1326 受入条件2：開いた時から結果が分からなかった受付で読み直しが失敗しても、同じ注意が残る（HZ-107）', () => {
  it.each(Object.keys(pending).flatMap((state) => (state === '不明' ? failures : (['500', '通信の失敗'] as const)).map((how) => [state, how] as const)))('%s（読み直しの失敗：%s）：注意が残り、前に読んだ状態・表・操作は出さない。何も送らない', async (state, how) => {
    const s = serve(pending[state].md)
    await openBilling()
    await reloadFailing(s, how)
    expectHeld(pending[state].caution)
    expect(s.sent).toEqual([])
  })

  it.each([
    ['会計済みの受付', clerk, true],
    ['見るだけの職員（権限がない。操作は出さない）', viewer, false],
  ] as const)('%s でも、注意が残る', async (_name, session, settled) => {
    const s = serve(unknown, { settled })
    await openBilling(session)
    await reloadFailing(s)
    expectHeld(NOT_ENTER)
  })

  it('読み直しが続けて失敗しても、待つ間も、注意が残る。フォーカスは body に落とさず知らせに置く（UI-7-6）', async () => {
    const s = serve(unknown)
    await openBilling()
    for (const how of ['500', '通信の失敗', '404'] as const) {
      await reloadFailing(s, how)
      expectHeld(NOT_ENTER, how)
      await waitFor(() => expect(norm(document.activeElement), how).toMatch(NOT_ENTER))
      expect(document.activeElement).not.toBe(document.body)
    }
    let release = () => undefined as void
    s.gate = new Promise<void>((resolve) => (release = resolve))
    const reads = s.ledgerReads
    await reload()
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    expect(norm(section()), '読み直しを待つ間').toMatch(NOT_ENTER)
    expect(page()).not.toMatch(CLAIM)
    release()
    await readFailed()
    expectHeld(NOT_ENTER)
  })

  it('開いた時は受理でも、最後に読めたときに削除の結果が不明へ変わっていれば（別の職員が削除した）、注意が残る', async () => {
    const s = serve(sent)
    await openBilling()
    await reloadOk(s, pending['削除の結果が不明'].md)
    await reloadFailing(s)
    expectHeld(NOT_FIX)
  })

  it('読み直せて「不明」のままなら［中途データを照会する］が戻り、また失敗すれば注意が残る', async () => {
    const s = serve(unknown)
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER)
    await reloadOk(s)
    expect(norm(section())).not.toContain('状態を読めません')
    expect(button(INQUIRE)).not.toBeNull()
    await reloadFailing(s, '通信の失敗')
    expectHeld(NOT_ENTER)
  })
})

describe('#1326 受入条件3：注意を残すのは、この患者のこの受付の結果が分からなかったときだけ（広げすぎない。HZ-106）', () => {
  it.each(Object.keys(known))('【回帰】最後に読めたときに結果が分かっていた（%s）：読み込みの失敗だけを出し、節も注意も残さない', async (state) => {
    const s = serve(known[state])
    await openBilling()
    await reloadFailing(s)
    expectNothingHeld()
    await reloadFailing(s, '通信の失敗')
    expectNothingHeld()
  })

  it.each(['受理', '拒否', '未送信（前回は届かなかった）'])('不明 → 読み直しの失敗 → 読み直せて %s と分かった：注意が消える。その後に失敗しても、もう残さない', async (state) => {
    const s = serve(unknown)
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER)
    await reloadOk(s, known[state])
    expect(page()).not.toMatch(ANY_CAUTION)
    await reloadFailing(s)
    expectNothingHeld()
  })

  it('不明の注意が残っている間に、読み直した受付が別の患者のものだったら、何も残さない。続けて失敗しても戻さない', async () => {
    const s = serve(unknown)
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER)
    s.fail = null
    s.visits['e-1'].patientId = 'p-2'
    await reload()
    await waitFor(() => expect(page()).toContain('この受付は、開いている患者のものではありません。'))
    expectNothingHeld()
    await reloadFailing(s)
    expectNothingHeld()
  })

  it.each([
    ['同じ患者の、同じ日の別の受付', /架空\s太郎/, '皮膚科'],
    ['別の患者の受付', /試験\s花子/, '内科'],
  ] as const)('不明の受付の注意が残っている間に%sを開いたら、前の受付の注意を持ち越さない（最初の読みが失敗しても、受理と読めた後でも）', async (_name, name, department) => {
    const s = serve(unknown, { others: { 'e-2': sent, 'e-3': sent } })
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER)

    // 受付一覧へ戻って、別の受付を開く。その受付の台帳は、まだ1度も読めていない
    await openFromList(name, department)
    await waitFor(() => expect(screen.getByRole('heading', { name: /^会計連携/ })).toBeTruthy())
    await readFailed()
    expectNothingHeld('最初の読みの失敗')
    s.fail = null
    await reload()
    await waitFor(() => expect(section()).not.toBeNull())
    await contentsRead()
    expect(within(section()!).getByText('受理')).toBeTruthy()
    expect(page()).not.toMatch(ANY_CAUTION)
    await reloadFailing(s)
    expectNothingHeld('受理と読めた後の失敗')
  })

  it('不明の受付の読み直しが、別の患者の受付（受理）を開いた後に遅れて失敗しても、その画面に注意も失敗も出さない', async () => {
    const s = serve(unknown, { others: { 'e-2': sent, 'e-3': sent } })
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER)
    let release = () => undefined as void
    s.gate = new Promise<void>((resolve) => (release = resolve))
    const reads = s.ledgerReads
    await reload()
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    s.gate = null
    s.fail = null
    await openFromList(/試験\s花子/, '内科')
    await waitFor(() => expect(norm(section())).toContain('受理'))
    await contentsRead()
    release()
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(norm(section())).toContain('受理')
    expect(page()).not.toMatch(ANY_CAUTION)
    expect(page()).not.toMatch(READ_FAILED)
  })
})

describe('#1326 順番を入れ替えても：台帳を読めない間、注意は「最後に読めたときに結果が分からなかった」ときだけ、必ず残る（HZ-107・HZ-106）', () => {
  it.each([1326, 13260, 107, 1309])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(items: readonly T[]): T => items[Math.floor(random() * items.length)]
    const s = serve(unknown)
    const steps: string[] = []
    /** 最後に読めた中途データの状態で残すはずの注意。結果が分かっていれば null、別の患者の受付が返った後も null。 */
    let caution: RegExp | null = NOT_ENTER
    let shown = true
    let inquirable = true
    const done = new Set<string>()
    await openBilling()
    const at = () => `種 ${seed}：${steps.join(' → ')}`
    // どの操作も選ばれるまで続ける（選ばれない操作があるまま通らないように、最後にも数える）
    const kinds = ['読めて結果が分からない', '読めて結果が分かる', '読み直しの失敗', '照会の後の読み直しの失敗', '別の患者の受付が返る'] as const
    for (let i = 0; i < 40 && (i < 14 || done.size < kinds.length); i++) {
      // 照会は「不明」を読めた直後にしか押せないので、押せるときは半分の割合で選ぶ
      const kind: (typeof kinds)[number] = inquirable && random() < 0.5 ? '照会の後の読み直しの失敗' : pick(kinds.filter((k) => k !== '照会の後の読み直しの失敗'))
      const how = pick(failures)
      s.visits['e-1'].patientId = 'p-1'
      if (kind === '読めて結果が分からない' || kind === '読めて結果が分かる') {
        const state: string = pick(Object.keys(kind === '読めて結果が分かる' ? known : pending))
        steps.push(`読めて ${state}`)
        await reloadOk(s, kind === '読めて結果が分かる' ? known[state] : pending[state].md)
        caution = kind === '読めて結果が分かる' ? null : pending[state].caution
        inquirable = state === '不明'
        shown = true
      } else if (kind === '別の患者の受付が返る') {
        steps.push(kind)
        s.fail = null
        s.visits['e-1'].patientId = 'p-2'
        await reload()
        await waitFor(() => expect(page(), at()).toContain('この受付は、開いている患者のものではありません。'))
        caution = null
        inquirable = false
        shown = false
      } else {
        steps.push(`${kind}（${how}）`)
        if (kind === '読み直しの失敗') await reloadFailing(s, how)
        else {
          s.replies.push(() => json({ ...sent, serverNow }))
          s.fail = how
          await waitFor(() => expect(button(INQUIRE), at()).toHaveProperty('disabled', false))
          fireEvent.click(button(INQUIRE)!)
          await readFailed()
        }
        inquirable = false
        shown = false
      }
      done.add(kind)
      if (shown) expect(norm(section()), at()).not.toContain('状態を読めません')
      else if (caution === null) expectNothingHeld(at())
      else expectHeld(caution, at())
    }
    expect([...done].sort(), at()).toEqual([...kinds].sort())
  })
})

/** 種を固定した乱数（依存部品を足さない）。 */
function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}
