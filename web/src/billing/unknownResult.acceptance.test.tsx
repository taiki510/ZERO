// #1309（リスクA）の実装前の受入テスト：画面B の中途データで、結果が分からないのに「何も変えていません」と言い切らないことと、送り直しの行き止まりから抜けられること。
// 実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 設計：docs/specs/billing-link-m3-ui.md 14.3・14.5・14.6・14.8、docs/specs/diseases-ui.md 14.8・14.16。もとの指摘：PR #1067 のコード R1・R4、動作確認 R3・R6・R7、PR #934 のコード R1。
// 設計で決まっていない文は決めつけない。言い切ってはいけない文が出ないことと、注意・次の手の要になる語だけを照らす（PR 本文の「実装で決める点」）。
// 偽のサーバーの応答は本物の形にそろえる：「送った後に変わった」の印は来院の状態（state）の側にだけ入る。502・504 は中継機の返す HTML（符号がない）。
// 「【回帰】」の付いた試験は、実装前から通る（直すときに広げすぎないための確かめ）。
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
/** 中継機（逆向きのプロキシ）の時間切れなど、ZERO の符号のない失敗。 */
const html = (status: number) => new Response(`<html><body>${status}</body></html>`, { status, headers: { 'Content-Type': 'text/html' } })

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
const department = { id: 'dep-1', code: '01', name: '内科' }

type Reply = Response | 'network'
type Sent = { url: string; body: Record<string, unknown> }

/** 偽のサーバー。md・changed・ledger は、試験の途中で書き換えると次の読みから効く。 */
type Server = {
  md: Record<string, unknown>
  changed: boolean
  /** 台帳の読みの返し方。 */
  ledger: 'ok' | 'network' | '500'
  /** POST の応答（送られた順）。尽きたら通信の失敗にする（数は sent で照らす）。 */
  replies: (() => Reply)[]
  readonly sent: Sent[]
  ledgerReads: number
}

function serve(init: { md: Record<string, unknown>; changed?: boolean; replies: (() => Reply)[] }): Server {
  const server: Server = { md: init.md, changed: init.changed ?? false, ledger: 'ok', replies: init.replies, sent: [], ledgerReads: 0 }
  const visitAttempt = { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null }
  const stateNow = () => ({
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
    changedAfterSubmission: server.changed ? { parts: ['diseases'], lastChangedAt: '2026-12-18T05:34:00Z' } : null,
    receiptVisitCancellation: null,
    visitCancellation: null,
  })
  const mdNow = () => ({
    status: 'not_submitted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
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
    ...server.md,
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
      const url = String(input)
      if ((request?.method ?? 'GET') === 'POST') {
        server.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Record<string, unknown> })
        const r = server.replies[server.sent.length - 1]?.() ?? 'network'
        if (r === 'network') throw new TypeError('Failed to fetch')
        return r
      }
      const md = mdNow()
      const state = stateNow()
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') {
        const row = { ...taro, encounterId: 'e-1', status: 'awaiting_billing', age: 46, hasSameKana: false, hasActiveIdentityLink: false, acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', billing: { ...state, medicalData: md } }
        return json({ serviceDate: '2026-12-18', serverNow, items: [row] })
      }
      if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-18', acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', status: 'awaiting_billing' })
      if (url === '/api/encounters/e-1/billing-submissions') {
        server.ledgerReads++
        if (server.ledger === 'network') throw new TypeError('Failed to fetch')
        if (server.ledger === '500') return html(500)
        return json({
          correctionContentsVersion: 'ccv-1', // 職員が見た内容の印（#1327）。［レセコンで直した］の本文に入れる
          state,
          attempts: [visitAttempt],
          mode: 'submission',
          visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
          medicalData: md,
          medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: md.deletion, needsInquiry: md.deletion === 'unknown', lastAttempt: null },
        })
      }
      if (url.startsWith('/api/encounters/e-1/medical-data-preview'))
        return json({
          patientId: 'p-1',
          encounterId: 'e-1',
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
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return server
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openBilling() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  const section = await screen.findByRole('region', { name: /^3\. 中途データ/ })
  await within(section).findByRole('table')
  return section
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const page = () => norm(document.body)
const button = (name: string) => screen.queryByRole('button', { name })
/** 押せるようになってから押す。 */
const press = async (name: string) => {
  await waitFor(() => expect(screen.getByRole('button', { name })).toHaveProperty('disabled', false))
  fireEvent.click(screen.getByRole('button', { name }))
}
/** 窓を開いて実行する。 */
const confirmIn = async (run: string) => fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: run }))
const dialogClosed = () => waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

/** 結果が分からないのに言い切ってはいけない文（信じてレセコンに手で入れると二重になる。HZ-107）。 */
const CLAIM = /何も変えていません|送っていません|送り直していません|削除していません|記録していません|中途データを削除できませんでした|記録できませんでした|送り直せませんでした/

/** 直しの操作（MedicalDataCorrection。diseases-ui.md 14.16・billing-link-m3-ui.md 14.6）。 */
const ops = {
  delete: {
    md: { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' },
    open: '中途データを削除する',
    run: '中途データを削除する',
    retry: '削除されたか確かめる',
    url: '/api/billing-submissions/s-md-1/deletions',
    body: { patientId: 'p-1', encounterId: 'e-1' },
    done: /中途データの削除を送りました（\d\d:\d\d）。/,
  },
  fixed: {
    md: { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' },
    open: 'レセコンで直した',
    run: 'レセコンで直したと記録する',
    retry: '記録されたか確かめる',
    url: '/api/encounters/e-1/billing-manual-resolutions',
    body: { patientId: 'p-1', submissionId: 's-md-1', kind: 'fixed_at_receipt' },
    done: /レセコンで直したと記録しました（\d\d:\d\d）。/,
  },
  redelete: {
    md: { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked', deletion: 'not_delivered' },
    open: '削除を送り直す',
    run: '中途データの削除を送り直す',
    retry: '送り直されたか確かめる',
    url: '/api/billing-submissions/s-del-1/resends',
    body: { patientId: 'p-1', encounterId: 'e-1' },
    done: /中途データの削除を送り直しました（\d\d:\d\d）。/,
  },
} as const
type OpName = keyof typeof ops
const openers = Object.values(ops).map((o) => o.open)

/** 窓を開いて実行し、窓が閉じるまで待つ。 */
async function run(op: OpName) {
  await press(ops[op].open)
  await confirmIn(ops[op].run)
  await dialogClosed()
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

describe('#1309 受入条件1：直しの操作の 500 系は、結果が分からないものとして扱う（HZ-107）', () => {
  const failures: [string, () => Reply][] = [
    ['500', () => html(500)],
    ['502', () => html(502)],
    ['504', () => html(504)],
    ['500（ZERO の符号つき）', () => problem(500, 'unexpected')],
  ]
  const cases = (Object.keys(ops) as OpName[]).flatMap((op) => failures.map(([name, reply]) => [ops[op].run, name, op, reply] as const))

  it.each(cases)('［%s］が %s：「何も変えていません」「できませんでした」と書かず、同じ鍵・同じ患者・同じ本文で確かめ直せる。確かめ直しの二度押しでも要求は1件', async (_title, _failure, op, reply) => {
    const s = serve({ md: { ...ops[op].md }, changed: true, replies: [reply, () => json({})] })
    const section = await openBilling()
    await run(op)

    expect(page()).not.toMatch(CLAIM)
    const retry = within(section).getByRole('button', { name: ops[op].retry })
    expect(norm(section)).toMatch(/確かめられませんでした/)
    await waitFor(() => expect(document.activeElement).toBe(retry))
    // 結果が分かるまで、新しい鍵で送る操作を出さない
    for (const name of openers) expect(button(name), `［${name}］が残っている`).toBeNull()

    fireEvent.click(retry)
    fireEvent.click(retry)
    const done = await screen.findByText(ops[op].done)
    await waitFor(() => expect(document.activeElement).toBe(done))
    expect(s.sent).toHaveLength(2)
    expect(s.sent[0].url).toBe(ops[op].url)
    expect(s.sent[0].body).toMatchObject(ops[op].body)
    expect(typeof s.sent[0].body.idempotencyKey === 'string' || typeof s.sent[0].body.attemptKey === 'string').toBe(true)
    expect(s.sent[1]).toEqual(s.sent[0])
    expect(button(ops[op].retry)).toBeNull()
  })

  it.each([
    ['中途データを削除する', 'delete'],
    ['レセコンで直したと記録する', 'fixed'],
    ['中途データの削除を送り直す', 'redelete'],
  ] as const)('【回帰】［%s］が最初の送信で 409 なら、結果は分かっているので、確かめ直しにせず「何も変えていません」と書き、状態を読み直す', async (_title, op) => {
    const s = serve({ md: { ...ops[op].md }, changed: true, replies: [() => problem(409, 'not-latest-generation')] })
    await openBilling()
    const reads = s.ledgerReads
    await run(op)
    await waitFor(() => expect(norm(document.activeElement)).toContain('（何も変えていません）'))
    expect(button(ops[op].retry)).toBeNull()
    await waitFor(() => expect(s.ledgerReads).toBeGreaterThan(reads))
    expect(s.sent).toHaveLength(1)
  })

  // 応答だけが失われた最初の操作は、サーバーで済んでいることがある。確かめ直しが断られても、それだけでは「していない」と分からない
  it.each([
    ['delete', 504, 403, 'forbidden'],
    ['delete', 504, 400, ''],
    ['delete', 504, 404, 'not-found'],
    ['delete', 504, 409, 'nothing-to-delete'],
    ['delete', 504, 409, 'already-deleting'],
    ['delete', 504, 409, 'inquiry-required'],
    ['delete', 504, 409, 'no-prescriptions-to-resend'],
    ['delete', 504, 409, 'encounter-cancelled'],
    ['delete', 504, 409, 'record-context-mismatch'],
    ['fixed', 504, 403, 'forbidden'],
    ['fixed', 504, 409, 'nothing-to-resolve'],
    ['fixed', 504, 409, 'resend-required'],
    ['redelete', 504, 403, 'forbidden'],
    ['redelete', 504, 409, 'already-completed'],
    ['redelete', 504, 409, 'not-latest-generation'],
    ['delete', 503, 409, 'nothing-to-delete'],
  ] as const)('［%s］が %i の後、確かめ直しが %i %s で断られても、「していない」と言い切らず、確かめるよう書く', async (op, first, status, type) => {
    const s = serve({ md: { ...ops[op].md }, changed: true, replies: [() => html(first), () => (type === '' ? html(status) : problem(status, type))] })
    await openBilling()
    await run(op)
    // 最初の操作は、サーバーでは済んでいた
    if (op === 'fixed') s.changed = false
    else s.md = { ...s.md, deletion: 'deleted', resendRequired: true }
    await press(ops[op].retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1]).toEqual(s.sent[0])
    await waitFor(() => expect(button('確かめています…')).toBeNull())
    await waitFor(() => expect(norm(document.activeElement)).toMatch(/確かめ/))
    expect(document.activeElement).not.toBe(document.body)
    expect(page()).not.toMatch(CLAIM)
  })

  it.each([
    ['504', () => html(504)],
    ['応答が届かない', () => 'network' as const],
  ] as [string, () => Reply][])('PR #1067 動作確認 R7_削除できたか分からない間（%s）は、病名を比べてレセコンを直す注意を出さない（14.3・14.8：台帳で削除が不明のときと同じ）', async (_name, reply) => {
    serve({ md: { ...ops.delete.md, cancelledDiseaseCount: 1 }, changed: true, replies: [reply] })
    const section = await openBilling()
    // 結果が分かっている間は出ている
    expect(norm(section)).toContain('病名が取消されました')
    await run('delete')
    expect(within(section).getByRole('button', { name: '削除されたか確かめる' })).toBeTruthy()
    expect(norm(section)).not.toContain('病名が取消されました')
    expect(norm(section)).not.toContain('ZERO の内容に直してください')
  })

  describe('失敗の順番と読み直しを入れ替えても、結果が分かるまで同じ鍵・同じ本文で、「していない」と言い切らない', () => {
    it.each([
      [1309, 'delete'],
      [13090, 'fixed'],
      [130900, 'redelete'],
      [1310, 'delete'],
    ] as const)('種 %i（%s）', async (seed, op) => {
      const random = mulberry32(seed)
      const replies: Record<string, () => Reply> = { '500': () => html(500), '502': () => html(502), '503': () => problem(503, 'commit-outcome-unknown'), '504': () => html(504), 応答なし: () => 'network' }
      // どの失敗も1回以上、読み直しは2回
      const steps = shuffle([...Object.keys(replies), ...Object.keys(replies).slice(0, 2)], random)
      const order = [steps[0], ...shuffle([...steps.slice(1), '読み直す', '読み直す'], random)]
      const sends = order.filter((x) => x !== '読み直す')
      const s = serve({ md: { ...ops[op].md }, changed: true, replies: [...sends.map((x) => replies[x]), () => json({})] })
      const section = await openBilling()
      const done: string[] = []
      const at = () => `種 ${seed}：${done.join(' → ')}`
      let n = 0
      for (const step of order) {
        done.push(step)
        if (step === '読み直す') {
          const reads = s.ledgerReads
          await waitFor(() => expect(within(section).getByRole('button', { name: '状態を読み直す' }).getAttribute('aria-disabled')).not.toBe('true'))
          fireEvent.click(within(section).getByRole('button', { name: '状態を読み直す' }))
          await waitFor(() => expect(s.ledgerReads, at()).toBeGreaterThan(reads))
          await waitFor(() => expect(within(section).getByRole('button', { name: '状態を読み直す' }).getAttribute('aria-disabled')).not.toBe('true'))
        } else {
          if (n === 0) await run(op)
          else await press(ops[op].retry)
          n++
          await waitFor(() => expect(s.sent, at()).toHaveLength(n))
          await waitFor(() => expect(button('確かめています…')).toBeNull())
        }
        expect(button(ops[op].retry), `${at()}：確かめ直しの操作がない`).not.toBeNull()
        expect(page(), at()).not.toMatch(CLAIM)
        for (const name of openers) expect(button(name), `${at()}：［${name}］が出た`).toBeNull()
        for (const x of s.sent) expect(x, `${at()}：確かめ直しの鍵か本文が違う`).toEqual(s.sent[0])
      }
      await press(ops[op].retry)
      await screen.findByText(ops[op].done)
      expect(s.sent, at()).toHaveLength(sends.length + 1)
      expect(s.sent[sends.length], at()).toEqual(s.sent[0])
    })
  })
})

describe('#1309 受入条件2：送り直しが replace-not-allowed で断られたら、画面を開き直さなくても抜けられる（PR #1067 のコード R1）', () => {
  const RESEND = '中途データを確かめて送り直す'
  const RUN = '中途データを送り直す'
  const rejected = { status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1', lastAttempt: { submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome: 'rejected', errorCode: 'E02', unknownCause: null } }
  const NEW_GENERATION = '前に送った後で内容が変わったため、今の内容を新しい中途データとして送ります。'
  const same = '/api/billing-submissions/s-md-1/resends'
  const renew = '/api/encounters/e-1/medical-data-submissions'
  const accepted = (s: { md: Record<string, unknown> }) => () => {
    s.md = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
    return json({ ...s.md, serverNow, partialRegistered: [], deletion: null })
  }
  const resend = async () => {
    await press(RESEND)
    const dialog = await screen.findByRole('dialog')
    const text = norm(dialog)
    fireEvent.click(within(dialog).getByRole('button', { name: RUN }))
    return text
  }

  it('内容が変わって新しい世代で送り直し → 内容が元に戻っていて 409 replace-not-allowed → 次は同じ世代の送り直しになり、受理される。自動では送らない', async () => {
    const s = serve({ md: rejected, replies: [() => problem(409, 'source-changed-since-submission'), () => problem(409, 'replace-not-allowed')] })
    s.replies.push(accepted(s))
    await openBilling()
    await resend()
    await waitFor(() => expect(norm(document.activeElement)).toContain('ZERO の内容が変わりました'))
    expect(await resend()).toContain(NEW_GENERATION)
    await dialogClosed()
    await waitFor(() => expect(button(RESEND)).toHaveProperty('disabled', false))
    // 断られた後、職員が確かめて押すまで送らない
    expect(s.sent.map((x) => x.url)).toEqual([same, renew])
    expect(s.sent[1].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-1' })

    expect(await resend()).not.toContain(NEW_GENERATION)
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンが受理しました。'))
    expect(s.sent.map((x) => x.url)).toEqual([same, renew, same])
    expect(s.sent[2].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
    expect(s.sent[2].body).not.toHaveProperty('replacesSubmissionId')
    // 前の操作の鍵を使い回さない（HZ-111）
    expect(s.sent[2].body.attemptKey).not.toBe(s.sent[0].body.attemptKey)
    expect(s.sent[2].body.attemptKey).not.toBe(s.sent[1].body.idempotencyKey)
  })

  it('新しい世代の送り直しの応答が届かず、確かめ直しが 409 replace-not-allowed でも、次は同じ世代の送り直しになる', async () => {
    const s = serve({ md: rejected, replies: [() => problem(409, 'source-changed-since-submission'), () => 'network', () => problem(409, 'replace-not-allowed')] })
    s.replies.push(accepted(s))
    await openBilling()
    await resend()
    await waitFor(() => expect(norm(document.activeElement)).toContain('ZERO の内容が変わりました'))
    await resend()
    fireEvent.click(await within(screen.getByRole('dialog')).findByRole('button', { name: '送られたか確かめる' }))
    await dialogClosed()
    expect(page()).not.toMatch(CLAIM)
    await resend()
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンが受理しました。'))
    expect(s.sent.map((x) => x.url)).toEqual([same, renew, renew, same])
    expect(s.sent[2]).toEqual(s.sent[1])
    expect(s.sent[3].body).not.toHaveProperty('replacesSubmissionId')
  })

  it('抜けた後にもう一度内容が変われば、また新しい世代で送り直せる（抜け方で、新しい世代の道を塞がない。HZ-111）', async () => {
    const s = serve({
      md: rejected,
      replies: [() => problem(409, 'source-changed-since-submission'), () => problem(409, 'replace-not-allowed'), () => problem(409, 'source-changed-since-submission')],
    })
    s.replies.push(accepted(s))
    await openBilling()
    for (let i = 1; i <= 4; i++) {
      await resend()
      await waitFor(() => expect(s.sent).toHaveLength(i))
      await dialogClosed()
    }
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンが受理しました。'))
    expect(s.sent.map((x) => x.url)).toEqual([same, renew, same, renew])
    expect(s.sent[3].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-1', expectedContentsVersion: 'cv-1' })
  })
})

describe('#1309 受入条件3：医師コードの誤り（符号14）で拒否された後の次の手が、画面に分かる（PR #1067 の動作確認 R3）', () => {
  // 次の手の中身（管理者に対応表を直してもらう、直した後にどう送るか）と文は実装で決める。医師コード（医師の対応づけ）のことだと分かり、何をするかを頼む文があることだけを照らす
  const GUIDE = /医師(コード|の対応)[^]*?ください/
  const rejectedWith = (errorCode: string) => ({
    status: 'rejected',
    rejectionCategory: 'business_error',
    submissionId: 's-md-1',
    lastAttempt: { submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome: 'rejected', errorCode, unknownCause: null },
  })

  it('符号14 の拒否の節に、医師コードのことと次にすることが出る', async () => {
    serve({ md: rejectedWith('14'), replies: [] })
    const section = await openBilling()
    expect(norm(section)).toMatch(/要対応：拒否/)
    expect(norm(section)).toMatch(GUIDE)
  })

  it('送り直してまた符号14 で拒否された後も、次にすることが出たままになる（黙って同じ拒否を繰り返させない）', async () => {
    const s = serve({ md: rejectedWith('14'), replies: [() => json({ ...rejectedWith('14'), serverNow, partialRegistered: [], deletion: null })] })
    const section = await openBilling()
    await press('中途データを確かめて送り直す')
    await confirmIn('中途データを送り直す')
    await dialogClosed()
    await waitFor(() => expect(button('中途データを確かめて送り直す')).toHaveProperty('disabled', false))
    expect(s.sent).toHaveLength(1)
    expect(norm(section)).toMatch(GUIDE)
  })

  it('【回帰】ほかの符号の拒否では、医師コードの案内を出さない（違う原因を直させない）', async () => {
    serve({ md: rejectedWith('E02'), replies: [] })
    const section = await openBilling()
    expect(norm(section)).toMatch(/要対応：拒否/)
    expect(norm(section)).not.toMatch(/医師(コード|の対応)/)
  })
})

describe('#1309 受入条件4：確かめ直しが断られ、続く台帳の読み直しも失敗しても、「手で入れないで」の注意が消えない（PR #1067 の動作確認 R6。HZ-107）', () => {
  const NOT_BY_HAND = /レセコンに(も)?(まだ)?(手で)?入れないで/
  const accepted = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
  /** 送って応答が届かず（サーバーでは受理）、確かめ直しが断られ、台帳の読み直しも失敗する。 */
  const lose = async (status: number, type: string, ledger: 'network' | '500') => {
    const s = serve({ md: {}, replies: [() => 'network', () => problem(status, type)] })
    await openBilling()
    await press('中途データを確かめて送る')
    await confirmIn('中途データを送る')
    const recheck = await within(await screen.findByRole('dialog')).findByRole('button', { name: '送られたか確かめる' })
    s.md = accepted
    s.ledger = ledger
    const reads = s.ledgerReads
    fireEvent.click(recheck)
    await dialogClosed()
    await waitFor(() => expect(s.ledgerReads).toBeGreaterThan(reads))
    // 読み直しの失敗が画面に出るまで待つ
    await waitFor(() => expect(page()).toMatch(/読み込めませんでした|開けませんでした|読み直せませんでした|読めませんでした/))
    return s
  }

  it.each([
    [403, 'forbidden', 'network'],
    [403, 'forbidden', '500'],
    [409, 'contents-changed', 'network'],
    [409, 'receipt-medical-data-exists', '500'],
    [404, 'not-found', 'network'],
  ] as const)('確かめ直しが %i %s、台帳の読み直しが %s：注意が残り、「送っていません」「未送信」と出さない。読み直せたら、台帳の「受理」が出る', async (status, type, ledger) => {
    const s = await lose(status, type, ledger)
    expect(page()).toMatch(NOT_BY_HAND)
    expect(page()).not.toMatch(CLAIM)
    expect(page()).not.toContain('未送信')

    s.ledger = 'ok'
    await press('状態を読み直す')
    const section = await screen.findByRole('region', { name: /^3\. 中途データ/ })
    await waitFor(() => expect(within(section).getByText('受理')).toBeTruthy())
    expect(page()).not.toMatch(CLAIM)
    expect(s.sent).toHaveLength(2)
    expect(s.sent[1]).toEqual(s.sent[0])
  })

  it('UI-7-6_読み直しが失敗した後のフォーカスが body に落ちない', async () => {
    await lose(403, 'forbidden', 'network')
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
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

function shuffle<T>(items: readonly T[], random: () => number): T[] {
  const out = [...items]
  for (let i = out.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1))
    ;[out[i], out[j]] = [out[j], out[i]]
  }
  return out
}
