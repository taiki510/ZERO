// 画面B の中途データで、結果が分からないまま台帳も読み直せないとき・医師コードの拒否の案内の、実装の試験（#1309。docs/specs/billing-link-m3-ui.md 14.5・14.6、docs/specs/diseases-ui.md 14.16）。
// 受入テスト（unknownResult.acceptance.test.tsx）が決めていない場面：直しの操作の確かめ直しが断られて読み直しも失敗する、断られていないが結果が分からないまま読み直しに失敗する
// （#1309 の PM の記録の2件目）。架空の患者だけを使う。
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
type Server = {
  md: Record<string, unknown>
  changed: boolean
  /** 受付の患者（帯2の患者と違う受付が返る場面に使う）。 */
  encounterPatient: string
  encounterStatus: string
  /** 台帳の読みの返し方。Promise なら、解けるまで返さない。 */
  ledger: 'ok' | 'network' | '500' | '404' | Promise<void>
  blockers: unknown[]
  requests: number
  replies: (() => Reply)[]
  readonly sent: { url: string; body: Record<string, unknown> }[]
  ledgerReads: number
}

function serve(init: Partial<Server> & { md: Record<string, unknown> }): Server {
  const s: Server = { changed: false, encounterPatient: 'p-1', encounterStatus: 'awaiting_billing', ledger: 'ok', blockers: [], requests: 0, replies: [], sent: [], ledgerReads: 0, ...init }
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
    changedAfterSubmission: s.changed ? { parts: ['records'], lastChangedAt: '2026-12-18T05:34:00Z' } : null,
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
    ...s.md,
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
      const url = String(input)
      if ((request?.method ?? 'GET') === 'POST') {
        s.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Record<string, unknown> })
        const r = s.replies[s.sent.length - 1]?.() ?? 'network'
        if (r === 'network') throw new TypeError('Failed to fetch')
        return r
      }
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') {
        const row = { ...taro, encounterId: 'e-1', status: 'awaiting_billing', age: 46, hasSameKana: false, hasActiveIdentityLink: false, acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', billing: { ...stateNow(), medicalData: mdNow() } }
        return json({ serviceDate: '2026-12-18', serverNow, items: [row] })
      }
      if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: s.encounterPatient, serviceDate: '2026-12-18', acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', status: s.encounterStatus })
      if (url === '/api/encounters/e-1/billing-submissions') {
        s.ledgerReads++
        if (typeof s.ledger !== 'string') await s.ledger
        if (s.ledger === 'network') throw new TypeError('Failed to fetch')
        if (s.ledger === '500') return html(500)
        if (s.ledger === '404') return html(404)
        const md = mdNow()
        return json({
          state: stateNow(),
          attempts: [visitAttempt],
          mode: 'submission',
          visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
          medicalData: md,
          medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: md.deletion, needsInquiry: false, lastAttempt: null },
        })
      }
      if (url.startsWith('/api/encounters/e-1/medical-data-preview'))
        return json({
          patientId: 'p-1',
          encounterId: 'e-1',
          externalPatientNumber: 'RS0001',
          contentsVersion: s.blockers.length === 0 ? 'cv-1' : null,
          drugs: [],
          diseases: [{ versionId: 'dv-1', name: '架空病名', coded: true, modifiers: [], changeKind: 'registration', primary: true, suspected: false, startedOn: '2026-12-01', outcome: 'none', outcomeOn: null }],
          labs: [],
          nutrition: [],
          labsNotSent: [],
          nutritionRequestsAwaitingRecord: s.requests,
          blockers: s.blockers,
        })
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return s
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600,
}

const section = () => screen.findByRole('region', { name: /^3\. 中途データ/ })
async function openBilling() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  await within(await section()).findByRole('table')
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const page = () => norm(document.body)
const button = (name: string) => screen.queryByRole('button', { name })
const press = async (name: string) => {
  await waitFor(() => expect(screen.getByRole('button', { name })).toHaveProperty('disabled', false))
  fireEvent.click(screen.getByRole('button', { name }))
}
const confirmIn = async (name: string) => fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name }))
const dialogClosed = () => waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
const RELOAD = '状態を読み直す'
/** 本物のブラウザと同じに、フォーカスを置いてから押す。 */
const reload = async () => {
  await waitFor(() => expect(screen.getByRole('button', { name: RELOAD }).getAttribute('aria-disabled')).not.toBe('true'))
  await waitFor(() => expect(screen.getByRole('button', { name: RELOAD })).toHaveProperty('disabled', false))
  screen.getByRole('button', { name: RELOAD }).focus()
  fireEvent.click(screen.getByRole('button', { name: RELOAD }))
}
const READ_FAILED = /会計連携の状態を読み込めませんでした|この受付の会計連携を開けませんでした/
const readFailed = () => waitFor(() => expect(page()).toMatch(READ_FAILED))

/** 結果が分からないのに言い切ってはいけない文（受入テストと同じ）。 */
const CLAIM = /何も変えていません|送っていません|送り直していません|削除していません|記録していません|中途データを削除できませんでした|記録できませんでした|送り直せませんでした/
const ops = {
  delete: { md: { status: 'accepted', submissionId: 's-md-1' }, open: '中途データを削除する', run: '中途データを削除する', retry: '削除されたか確かめる', done: /中途データの削除を送りました/ },
  fixed: { md: { status: 'accepted', submissionId: 's-md-1' }, open: 'レセコンで直した', run: 'レセコンで直したと記録する', retry: '記録されたか確かめる', done: /レセコンで直したと記録しました/ },
  redelete: { md: { status: 'accepted', submissionId: 's-md-1', deletion: 'not_delivered' }, open: '削除を送り直す', run: '中途データの削除を送り直す', retry: '送り直されたか確かめる', done: /中途データの削除を送り直しました/ },
} as const
type OpName = keyof typeof ops
const run = async (op: OpName) => {
  await press(ops[op].open)
  await confirmIn(ops[op].run)
  await dialogClosed()
}
const NOT_BY_HAND = 'レセコンの中途データを手で直したり入れたりしないでください'
/** 台帳を読み直せない間に、読み直す前の状態・表・ほかの操作を残していない。 */
const nothingStale = () => {
  expect(page()).not.toMatch(/受理|未送信|病名が取消されました|削除が届きませんでした/)
  expect(screen.queryByRole('table')).toBeNull()
  for (const o of Object.values(ops)) expect(button(o.open)).toBeNull()
  // ［状態を読み直す］は1つだけ（画面B の失敗の知らせの横）
  expect(screen.getAllByRole('button', { name: RELOAD })).toHaveLength(1)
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

describe('14.5・14.16：結果が分からない間に台帳を読み直せなくても、注意と確かめ直しが消えない（HZ-107。#1309 の PM の記録）', () => {
  it.each([
    ['delete', 403, 'forbidden', 'network', '削除されたかどうかを確かめられませんでした'],
    ['delete', 409, 'nothing-to-delete', '500', '確かめ直しは受け付けられませんでした'],
    ['redelete', 409, 'already-completed', 'network', '確かめ直しは受け付けられませんでした'],
    ['fixed', 403, 'forbidden', '500', '記録されたかどうかを確かめられませんでした'],
    ['fixed', 409, 'nothing-to-resolve', 'network', '確かめ直しは受け付けられませんでした'],
  ] as const)('［%s］の確かめ直しが %i %s で断られ、読み直しも失敗（%s）：分からないことと次の手が残る。読み直せたら、読み直した状態で確かめるよう書く', async (op, status, type, ledger, reason) => {
    const s = serve({ md: { ...ops[op].md, cancelledDiseaseCount: 1 }, changed: true, replies: [() => html(504), () => problem(status, type)] })
    await openBilling()
    await run(op)
    s.ledger = ledger
    await press(ops[op].retry)
    await readFailed()

    const text = norm(await section())
    expect(text).toContain(reason)
    expect(text).toContain('まだ分かりません')
    expect(text).toContain('［状態を読み直す］')
    if (op !== 'fixed') expect(text).toContain(NOT_BY_HAND)
    expect(page()).not.toMatch(CLAIM)
    nothingStale()
    // 知らせにフォーカスが残る（UI-7-6）
    expect(norm(document.activeElement)).toContain('まだ分かりません')

    s.ledger = 'ok'
    if (op === 'fixed') s.changed = false
    else s.md = { ...s.md, deletion: 'deleted', resendRequired: true }
    await reload()
    await within(await section()).findByRole('table')
    expect(norm(await section())).toContain('読み直した')
    expect(norm(await section())).not.toContain('まだ分かりません')
    if (op !== 'fixed') expect(norm(await section())).toContain('削除済み')
    expect(page()).not.toMatch(CLAIM)
    expect(document.activeElement).not.toBe(document.body)
    expect(s.sent).toHaveLength(2)
    expect(s.sent[1]).toEqual(s.sent[0])
  })

  it.each([
    ['delete', 'network'],
    ['fixed', '500'],
    ['redelete', '500'],
  ] as const)('［%s］の結果が分からないまま［状態を読み直す］も失敗（%s）：同じ鍵の確かめ直しが残り、読み直せないままでも確かめ直せる', async (op, ledger) => {
    const s = serve({ md: { ...ops[op].md, cancelledDiseaseCount: 1 }, changed: true, replies: [() => html(502), () => 'network', () => json({})] })
    await openBilling()
    await run(op)
    s.ledger = ledger
    await reload()
    await readFailed()
    await waitFor(() => expect(document.activeElement).toBe(button(ops[op].retry)))
    expect(norm(await section())).toMatch(/確かめられませんでした/)
    if (op !== 'fixed') expect(norm(await section())).toContain(NOT_BY_HAND)
    nothingStale()
    expect(page()).not.toMatch(CLAIM)

    // もう一度読み直しても失敗し、確かめ直しも届かない
    await reload()
    await waitFor(() => expect(s.ledgerReads).toBe(3))
    await press(ops[op].retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    await press(ops[op].retry)
    await waitFor(() => expect(s.sent).toHaveLength(3))
    expect(s.sent[1]).toEqual(s.sent[0])
    expect(s.sent[2]).toEqual(s.sent[0])
  })

  it.each(['network', '500'] as const)('送信の結果が分からないまま窓を閉じ、［状態を読み直す］も失敗（%s）：「手で入れないで」と［送られたか確かめる］が残り、同じ鍵・同じ本文で確かめ直せる', async (ledger) => {
    const s = serve({ md: {} })
    const accepted = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
    s.replies.push(
      () => 'network',
      () => {
        s.ledger = 'ok'
        s.md = accepted
        return json({ ...accepted, serverNow, partialRegistered: [], deletion: null })
      },
    )
    await openBilling()
    await press('中途データを確かめて送る')
    await confirmIn('中途データを送る')
    await within(await screen.findByRole('dialog')).findByRole('button', { name: '送られたか確かめる' })
    await confirmIn('やめる')
    await dialogClosed()
    s.ledger = ledger
    await reload()
    await readFailed()

    const text = norm(await section())
    expect(text).toContain('送れたかどうか確かめられませんでした')
    expect(text).toContain('結果が分かるまで、レセコンに手で入れないでください（二重になります）。')
    expect(page()).not.toMatch(CLAIM)
    // 開き直すと同じ鍵が失われるので、そう案内しない
    expect(page()).not.toContain('開き直してください')
    nothingStale()
    await waitFor(() => expect(document.activeElement).toBe(button('送られたか確かめる')))

    await press('送られたか確かめる')
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンが受理しました。'))
    expect(s.sent).toHaveLength(2)
    expect(s.sent[1]).toEqual(s.sent[0])
    await within(await section()).findByRole('table')
    expect(button('送られたか確かめる')).toBeNull()
  })

  it('HZ-106_読み直した受付が別の患者のものなら、結果が分からない操作があっても、節も確かめ直しも出さない', async () => {
    const s = serve({ md: { ...ops.delete.md }, changed: true, replies: [() => html(504)] })
    await openBilling()
    await run('delete')
    s.encounterPatient = 'p-2'
    await reload()
    await waitFor(() => expect(page()).toContain('この受付は、開いている患者のものではありません。'))
    expect(button(ops.delete.retry)).toBeNull()
    expect(screen.queryByRole('region', { name: /^3\. 中途データ/ })).toBeNull()
  })

  it.each(['network', '404'] as const)('【広げすぎの防止】結果が分からない操作がなければ、読み直しの失敗（%s）だけを出し、前の節を残さない', async (ledger) => {
    const s = serve({ md: { ...ops.delete.md }, changed: true, replies: [() => problem(409, 'nothing-to-delete')] })
    await openBilling()
    s.ledger = ledger
    await run('delete')
    await readFailed()
    expect(screen.queryByRole('region', { name: /^3\. 中途データ/ })).toBeNull()
    s.ledger = 'ok'
    await reload()
    await within(await section()).findByRole('table')
    expect(button(ops.delete.open)).not.toBeNull()
  })

  it('確かめ直しが断られた後、読み直しが終わるまで、古い状態（「受理」）とレセコンを直す指示を出さない', async () => {
    const s = serve({ md: { ...ops.delete.md, cancelledDiseaseCount: 1 }, changed: true, replies: [() => html(504), () => problem(409, 'already-deleting')] })
    await openBilling()
    await run('delete')
    let release = () => undefined as void
    s.ledger = new Promise<void>((resolve) => (release = resolve))
    await press(ops.delete.retry)
    await waitFor(() => expect(norm(document.activeElement)).toContain('読み直した中途データの状態で確かめてください'))
    const reading = norm(await section())
    expect(reading).toContain('状態を読み直しています…')
    expect(reading).not.toContain('受理')
    expect(reading).not.toContain('病名が取消されました')
    s.md = { ...s.md, deletion: 'deleted', resendRequired: true }
    release()
    await waitFor(async () => expect(norm(await section())).toContain('削除済み'))
  })

  it('削除を送り直した結果が分からない間は、前の削除の結果の指示（レセコンで直したら［レセコンで直した］）を並べない', async () => {
    serve({ md: { ...ops.redelete.md, deletion: 'rejected' }, changed: true, replies: [() => html(504)] })
    await openBilling()
    expect(norm(await section())).toContain('レセコンで直したら［レセコンで直した］を押してください。')
    await run('redelete')
    expect(button(ops.redelete.retry)).not.toBeNull()
    expect(norm(await section())).not.toContain('レセコンで直したら')
  })
})

describe('14.6：医師コードの誤り（符号14）で拒否された後の次の手（#1309）', () => {
  const rejected = { status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1', lastAttempt: { submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome: 'rejected', errorCode: '14', unknownCause: null } }
  const RESEND = '中途データを確かめて送り直す'
  const ASK_ADMIN = '管理者に、担当医の医師コードの対応づけを確かめてもらってください。'
  const AGAIN = 'この中途データの送り直しは前と同じ医師コードで送るため、また拒否されます。'
  const ENTER_ALL = '下の表「この受付の内容」をすべて、レセコンで入れてください。'

  it('同じ世代の送り直しでは直らないので、すべてをレセコンで入れるよう案内し、名指しした表があり、送り直しを主の形にしない', async () => {
    serve({ md: rejected, requests: 1 })
    await openBilling()
    const text = norm(await section())
    expect(text).toContain(ASK_ADMIN)
    expect(text).toContain(AGAIN)
    expect(text).toContain(`レセコンに、この受付の分がまだ入っていないことを確かめてから、${ENTER_ALL}`)
    expect(within(await section()).getByRole('table', { name: /^この受付の内容/ })).toBeTruthy()
    expect(button(RESEND)?.className).not.toMatch(/primary/)
    // 依頼の知らせも「このまま送れます」と書かない
    expect(text).not.toContain('このまま送れます')
    expect(text).toContain('今日の栄養指導がこれからなら、その記録の確定を待ってください。')
  })

  it('HZ-107_会計済みなら、レセコンで会計に入っているかを先に確かめさせる', async () => {
    serve({ md: rejected, encounterStatus: 'settled' })
    await openBilling()
    expect(norm(await section())).toContain(`レセコンで会計に入っているかを確かめてください。入っていないときだけ、${ENTER_ALL}`)
  })

  it.each([
    ['「送った後に変わった」の印がある', { md: rejected, changed: true }],
    ['印はないが、送った病名が取消されている', { md: { ...rejected, cancelledDiseaseCount: 1 } }],
  ])('送った後に内容が変わっていれば（%s）、送り直しは新しい世代（対応表を読み直す）になるので、手で入れさせず、直ってから送り直すよう書く', async (_name, init) => {
    serve(init)
    await openBilling()
    const text = norm(await section())
    expect(text).toContain(`${ASK_ADMIN}対応づけが直ってから送り直してください`)
    expect(text).not.toContain(AGAIN)
    expect(text).not.toContain('レセコンで入れてください')
  })

  it.each([
    ['患者番号の対応が変わった', { code: 'patient-link-changed', lines: null }, 'レセコンにも入れないで、管理者に知らせてください。'],
    ['処方の訂正の途中', { code: 'open-prescription-correction', lines: null }, '処方の訂正が確定していません。'],
  ])('HZ-106・HZ-168_ほかに止まる理由（%s）があれば、手で入れる案内を重ねない', async (_name, blocker, reason) => {
    serve({ md: rejected, blockers: [blocker] })
    await openBilling()
    const text = norm(await section())
    expect(text).toContain(ASK_ADMIN)
    expect(text).toContain(reason)
    expect(text).not.toContain(ENTER_ALL)
  })

  it('HZ-107_送り直した結果が分からない間は、すべてをレセコンで入れる案内を消す', async () => {
    serve({ md: rejected, replies: [() => html(504)] })
    await openBilling()
    await press(RESEND)
    await confirmIn('中途データを送り直す')
    await within(await screen.findByRole('dialog')).findByRole('button', { name: '送られたか確かめる' })
    await confirmIn('やめる')
    await dialogClosed()
    const text = norm(await section())
    expect(text).toContain('送れたかどうか確かめられませんでした')
    expect(text).not.toContain(ENTER_ALL)
    expect(text).not.toContain(ASK_ADMIN)
  })
})
