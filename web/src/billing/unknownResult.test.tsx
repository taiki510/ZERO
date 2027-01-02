// 画面B の中途データで、結果が分からないまま台帳も読み直せないとき・医師コードの拒否の案内の、実装の試験（#1309。docs/specs/billing-link-m3-ui.md 14.5・14.6、docs/specs/diseases-ui.md 14.16）。
// 受入テスト（unknownResult.acceptance.test.tsx）が決めていない場面：直しの操作の確かめ直しが断られて読み直しも失敗する、断られていないが結果が分からないまま読み直しに失敗する
// （#1309 の PM の記録の2件目）。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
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

const noSettlement = { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] }

type Reply = Response | 'network'
type Server = {
  /** 中途データの状態。null なら、台帳の応答に中途データの状態がない（古い応答）。 */
  md: Record<string, unknown> | null
  changed: boolean
  /** 受付の患者（帯2の患者と違う受付が返る場面に使う）。 */
  encounterPatient: string
  encounterStatus: string
  /** 台帳の読みの返し方。Promise なら、解けるまで返さない。 */
  ledger: 'ok' | 'network' | '500' | '404' | Promise<void>
  blockers: unknown[]
  /** レセコンの受付の取消の送信の状態（結果待ちは unknown・cancelling）。 */
  visitCancellation: string | null
  /** 会計の結果（既定は、まだ照会していない）。 */
  settlement: Record<string, unknown>
  requests: number
  replies: (() => Reply | Promise<Reply>)[]
  /** 下見の読み。解けるまで返さない（窓を開く前の読み直しを待たせる）。 */
  preview: Promise<void> | null
  previewReads: number
  readonly sent: { url: string; body: Record<string, unknown> }[]
  ledgerReads: number
}

function serve(init: Partial<Server> & Pick<Server, 'md'>): Server {
  const s: Server = { changed: false, encounterPatient: 'p-1', encounterStatus: 'awaiting_billing', ledger: 'ok', blockers: [], visitCancellation: null, settlement: noSettlement, requests: 0, replies: [], preview: null, previewReads: 0, sent: [], ledgerReads: 0, ...init }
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
    visitCancellation: s.visitCancellation,
  })
  const mdNow = () =>
    s.md === null
      ? null
      : {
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
        }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
      const url = String(input)
      if ((request?.method ?? 'GET') === 'POST') {
        s.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Record<string, unknown> })
        const r = (await s.replies[s.sent.length - 1]?.()) ?? 'network'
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
          correctionContentsVersion: 'ccv-1', // 職員が見た内容の印（#1327）。［レセコンで直した］の本文に入れる
          state: stateNow(),
          attempts: [visitAttempt],
          mode: 'submission',
          visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
          medicalData: md,
          medicalDataDeletion: md === null || md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: md.deletion, needsInquiry: false, lastAttempt: null },
        })
      }
      if (url.startsWith('/api/encounters/e-1/medical-data-preview')) {
        s.previewReads++
        if (s.preview !== null) await s.preview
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
      }
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: s.settlement })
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
  idleTimeoutSeconds: 600, environment: null,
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

/** ［状態を読み直す］を押す。本物のブラウザでは、読み直しの間に押せなくなったボタンからフォーカスが body に落ちる（jsdom では残るので、外して合わせる）。 */
const reloadLosingFocus = async () => {
  await reload()
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
  expect(document.activeElement).toBe(document.body)
}
const pendingLedger = (s: Server) => {
  let release = () => undefined as void
  s.ledger = new Promise<void>((resolve) => (release = resolve))
  return () => release()
}
const SEND = '中途データを確かめて送る'
const SENT = '送られたか確かめる'
const NOT_ENTER = '［状態を読み直す］で確かめるまで、レセコンに手で入れないでください（二重になります）。'
const sendFirst = async () => {
  await press(SEND)
  await confirmIn('中途データを送る')
}
/** 200 の応答（中身は、その時の中途データの状態）。 */
const sentAs = (status: string) => () => json({ status, submissionId: 's-md-1', awaitingBillingMark: 'marked', serverNow, partialRegistered: [], deletion: null })

describe('14.5・14.16：200 が返っても、台帳を読み直せるまで「手で入れないで」を残す（HZ-107。PR #1317 の必須。200 の中身は「不明」のことがある）', () => {
  const paths = ['最初の送信の 200', '窓の中の確かめ直しの 200', '台帳を読めない間の確かめ直しの 200'] as const
  it.each(paths.flatMap((path) => (['unknown', 'sending', 'accepted', 'rejected'] as const).map((status) => [path, status] as const)))('送信：%s（%s）の後に台帳を読み直せない：注意が残り、受理なら受理したことも残る。読み直せたら台帳の状態に替わる', async (path, status) => {
    const s = serve({ md: {}, replies: path === '最初の送信の 200' ? [sentAs(status)] : [() => html(504), sentAs(status)] })
    await openBilling()
    if (path === '最初の送信の 200') s.ledger = '500'
    await sendFirst()
    if (path !== '最初の送信の 200') {
      await within(await screen.findByRole('dialog')).findByRole('button', { name: SENT })
      s.ledger = '500'
      if (path === '窓の中の確かめ直しの 200') await confirmIn(SENT)
      else {
        await confirmIn('やめる')
        await dialogClosed()
        await reload()
        await readFailed()
        await press(SENT)
      }
    }
    await dialogClosed()
    await waitFor(() => expect(norm(document.activeElement)).toContain(NOT_ENTER))
    await readFailed()

    const text = norm(await section())
    expect(text).toContain(NOT_ENTER)
    if (status === 'accepted') expect(text).toContain('レセコンが受理しました。')
    else {
      expect(text).toContain('結果は分かりません')
      expect(text).not.toContain('受理')
    }
    expect(page()).not.toMatch(CLAIM)
    expect(text).not.toContain('未送信')
    expect(screen.queryByRole('table')).toBeNull()
    expect(button(SEND)).toBeNull()
    expect(button(SENT)).toBeNull()

    s.ledger = 'ok'
    s.md = { status, submissionId: 's-md-1' }
    await reloadLosingFocus()
    await within(await section()).findByRole('table')
    expect(norm(await section())).not.toContain('まだ読み直せていない')
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))

    // 台帳でも結果が分からなければ、次に読めなくなっても注意を残す。結果が分かっていれば、前の節を残さない
    s.ledger = '500'
    await reload()
    await readFailed()
    if (status === 'unknown' || status === 'sending') expect(norm(await section())).toContain(NOT_ENTER)
    else expect(screen.queryByRole('region', { name: /^3\. 中途データ/ })).toBeNull()
    expect(s.sent).toHaveLength(path === '最初の送信の 200' ? 1 : 2)
  })

  it.each((Object.keys(ops) as OpName[]).flatMap((op) => (['最初の操作の 200', '確かめ直しの後だけ読めない', '確かめ直しの前も後も読めない'] as const).map((path) => [op, path] as const)))(
    '［%s］：%s：受け付けたことと、手で直さない注意が残る。読み直せたら完了の知らせに替わる',
    async (op, path) => {
      const s = serve({ md: { ...ops[op].md, cancelledDiseaseCount: 1 }, changed: true, replies: path === '最初の操作の 200' ? [() => json({})] : [() => html(504), () => json({})] })
      await openBilling()
      if (path === '最初の操作の 200') s.ledger = '500'
      await run(op)
      if (path !== '最初の操作の 200') {
        s.ledger = '500'
        if (path === '確かめ直しの前も後も読めない') {
          await reload()
          await readFailed()
        }
        await press(ops[op].retry)
      }
      await waitFor(() => expect(norm(document.activeElement)).toMatch(ops[op].done))
      await readFailed()

      const text = norm(await section())
      expect(text).toMatch(ops[op].done)
      expect(text).toContain('まだ読み直せて')
      expect(text).toContain('［状態を読み直す］')
      if (op !== 'fixed') {
        expect(text).toContain(NOT_BY_HAND)
        expect(text).toContain('レセコンで削除されたかは分かりません')
      }
      expect(page()).not.toMatch(CLAIM)
      expect(button(ops[op].retry)).toBeNull()
      nothingStale()

      s.ledger = 'ok'
      if (op === 'fixed') s.changed = false
      else s.md = { ...s.md, deletion: 'unknown' }
      await reloadLosingFocus()
      await within(await section()).findByRole('table')
      expect(norm(await section())).toMatch(ops[op].done)
      expect(norm(await section())).not.toContain('まだ読み直せて')
      await waitFor(() => expect(document.activeElement).not.toBe(document.body))

      // 削除の結果が台帳でも不明なら、次に読めなくなっても注意を残す
      s.ledger = '500'
      await reload()
      await readFailed()
      if (op === 'fixed') expect(screen.queryByRole('region', { name: /^3\. 中途データ/ })).toBeNull()
      else expect(norm(await section())).toContain(NOT_BY_HAND)
    },
  )

  it.each(Object.keys(ops) as OpName[])('UI-7-6_［%s］：台帳を読めない間に確かめ直して 200、読み直しが遅れて成功：待つ間も節が消えず、完了の知らせが出て、フォーカスがそこにある', async (op) => {
    const s = serve({ md: { ...ops[op].md, cancelledDiseaseCount: 1 }, changed: true, replies: [() => html(504), () => json({})] })
    await openBilling()
    await run(op)
    s.ledger = '500'
    await reload()
    await readFailed()
    const release = pendingLedger(s)
    await press(ops[op].retry)
    await waitFor(() => expect(norm(document.activeElement)).toMatch(ops[op].done))
    if (op !== 'fixed') expect(norm(await section())).toContain(NOT_BY_HAND)
    nothingStale()
    if (op === 'fixed') s.changed = false
    else s.md = { ...s.md, deletion: 'deleted', resendRequired: true }
    release()
    await within(await section()).findByRole('table')
    const done = within(await section()).getByText(ops[op].done)
    expect(done.closest('[data-kind]')?.getAttribute('data-kind')).toBe('done')
    expect(norm(done)).not.toContain('まだ読み直せて')
    expect(document.activeElement).toBe(done)
    if (op !== 'fixed') expect(norm(await section())).toContain('削除済み（送り直していない）')
  })

  it('前の送信の「レセコンが受理しました」を、後の削除の知らせと並べない', async () => {
    const s = serve({ md: {}, changed: true })
    s.replies.push(
      () => {
        s.md = { ...ops.delete.md }
        return sentAs('accepted')()
      },
      () => json({}),
    )
    await openBilling()
    await sendFirst()
    await waitFor(() => expect(norm(document.activeElement)).toContain('レセコンが受理しました。'))
    await run('delete')
    await waitFor(() => expect(norm(document.activeElement)).toMatch(ops.delete.done))
    expect(page()).not.toContain('レセコンが受理しました。')
  })

  it('削除が 200 の後、読み直しが終わるまで、古い「受理」と、病名を比べてレセコンを直す指示を出さない', async () => {
    const s = serve({ md: { ...ops.delete.md, cancelledDiseaseCount: 1 }, changed: true, replies: [() => json({})] })
    await openBilling()
    const release = pendingLedger(s)
    await run('delete')
    await waitFor(() => expect(norm(document.activeElement)).toMatch(ops.delete.done))
    expect(norm(await section())).toContain('状態を読み直しています…')
    expect(norm(await section())).not.toMatch(/受理|病名が取消されました/)
    s.md = { ...s.md, deletion: 'deleted', resendRequired: true }
    release()
    await waitFor(async () => expect(norm(await section())).toContain('削除済み'))
  })

  it('送信が 200（不明）の後、読み直しが終わるまで、古い「未送信」を出さない', async () => {
    const s = serve({ md: {}, replies: [sentAs('unknown')] })
    await openBilling()
    const release = pendingLedger(s)
    await sendFirst()
    await waitFor(() => expect(norm(document.activeElement)).toContain('中途データを送りました'))
    expect(norm(await section())).toContain('状態を読み直しています…')
    expect(norm(await section())).not.toContain('未送信')
    s.md = { status: 'unknown', submissionId: 's-md-1' }
    release()
    await waitFor(() => expect(button('中途データを照会する')).not.toBeNull())
  })
})

describe('14.5：最後に読めた台帳で結果が片付いていなければ、台帳を読み直せない間も注意を残す（#1326。受入テストが決めていない場面。HZ-107）', () => {
  const failReading = async (s: Server) => {
    s.ledger = '500'
    await reloadLosingFocus()
    await readFailed()
  }
  const count = (text: string, part: string) => text.split(part).length - 1

  it.each([
    ['相違', { status: 'conflict', submissionId: 's-md-1', differentItems: ['registered_at'] }, '最後に読めたときは「相違」で、レセコンに内容の違う中途データがありました。', NOT_ENTER],
    ['中途データの状態がない応答', null, '前に読んだときも状態が分からず、レセコンに入っているかもしれません。', NOT_ENTER],
    ['知らない削除の状態', { ...ops.delete.md, deletion: 'some_new_value' }, '削除の状態が分かりませんでした。', NOT_BY_HAND],
  ])('%s：注意が残り、前に読んだ状態・表・操作は出さない。フォーカスは注意に置く。受理と読み直せたら消え、また失敗しても残さない', async (_name, md, last, caution) => {
    const s = serve({ md })
    await openBilling()
    await failReading(s)
    const text = norm(await section())
    expect(text).toContain('状態を読めません')
    expect(text).toContain(last)
    expect(text).toContain(caution)
    expect(page()).not.toMatch(CLAIM)
    nothingStale()
    expect(button('中途データを照会する')).toBeNull()
    expect(button('中途データを確かめて送り直す')).toBeNull()
    await waitFor(() => expect(norm(document.activeElement)).toContain(caution))

    s.ledger = 'ok'
    s.md = { ...ops.delete.md }
    await reload()
    await within(await section()).findByRole('table')
    expect(norm(await section())).not.toContain('読み直せていません')
    await failReading(s)
    expect(screen.queryByRole('region', { name: /^3\. 中途データ/ })).toBeNull()
  })

  it('送れたか分からないまま窓を閉じ、台帳でも「不明」なら、同じ注意を2つ重ねず、［送られたか確かめる］の側に1つだけ残す', async () => {
    const s = serve({ md: {}, replies: [() => 'network'] })
    await openBilling()
    await sendFirst()
    await within(await screen.findByRole('dialog')).findByRole('button', { name: SENT })
    await confirmIn('やめる')
    await dialogClosed()
    s.md = { status: 'unknown', submissionId: 's-md-1' }
    await reload()
    await waitFor(async () => expect(norm(await section())).toContain('要対応：不明'))
    await failReading(s)
    expect(count(norm(await section()), '手で入れないでください')).toBe(1)
    expect(button(SENT)).not.toBeNull()
  })

  it('削除できたか分からず、台帳でも削除が「不明」なら、同じ注意を2つ重ねず、［削除されたか確かめる］の側に1つだけ残す', async () => {
    const s = serve({ md: { ...ops.delete.md }, changed: true, replies: [() => html(504)] })
    await openBilling()
    await run('delete')
    s.md = { ...ops.delete.md, deletion: 'unknown' }
    await reload()
    await waitFor(async () => expect(norm(await section())).toContain('削除の結果が不明'))
    await failReading(s)
    expect(count(norm(await section()), NOT_BY_HAND)).toBe(1)
    expect(button(ops.delete.retry)).not.toBeNull()
  })

  it('［レセコンで直した］が記録されたか分からない間に、台帳で削除が「不明」になっていたら（別の職員が削除した）、記録の知らせに加えて「手で直したり入れたりしないで」も残す', async () => {
    const s = serve({ md: { ...ops.fixed.md }, changed: true, replies: [() => html(504)] })
    await openBilling()
    await run('fixed')
    s.md = { ...ops.fixed.md, deletion: 'unknown' }
    await reload()
    await waitFor(async () => expect(norm(await section())).toContain('削除の結果が不明'))
    await failReading(s)
    expect(norm(await section())).toContain(NOT_BY_HAND)
    expect(button(ops.fixed.retry)).not.toBeNull()
  })

  it('「不明」の受付の照会が分からないまま（504）台帳も読み直せず、読み直せた後にもう一度照会すると、同じ鍵で送る', async () => {
    const s = serve({ md: { status: 'unknown', submissionId: 's-md-1' }, replies: [() => html(504), () => json({ status: 'unknown', submissionId: 's-md-1', serverNow })] })
    await openBilling()
    await press('中途データを照会する')
    await waitFor(async () => expect(norm(await section())).toContain('照会できたかどうか確かめられませんでした'))
    await failReading(s)
    s.ledger = 'ok'
    await reload()
    await within(await section()).findByRole('table')
    await press('中途データを照会する')
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1]).toEqual(s.sent[0])
  })
})

describe('14.5：窓を開いている・開こうとしている間に台帳を読み直せなくなったら、窓より注意を優先する（#1326。PR #1331 の画面の確認 U1。UI-5-11・UI-7-6）', () => {
  const conflict = { status: 'conflict', submissionId: 's-md-1', differentItems: ['registered_at'] }
  const RESEND = '中途データを確かめて送り直す'
  const INQUIRE = '会計の結果を照会する'
  const inquired = () => json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] }, autoSettleSkipped: null })
  const wait = <T,>() => {
    let release: (value: T) => void = () => undefined
    const promise = new Promise<T>((resolve) => (release = resolve))
    return { promise, release }
  }
  /** 会計の結果の照会の応答を待たせておく。fail で、応答が届き、続く台帳の読み直しが失敗する。 */
  const inquireThenFail = async (s: Server) => {
    const inquiry = wait<Reply>()
    s.replies.unshift(() => inquiry.promise)
    await press(INQUIRE)
    return async () => {
      s.ledger = '500'
      inquiry.release(inquired())
      await readFailed()
    }
  }
  const onCaution = () => {
    const active = document.activeElement
    expect(active?.hasAttribute('data-hold'), norm(active)).toBe(true)
    expect(norm(active)).toContain(NOT_ENTER)
  }
  const noWindow = () => expect(screen.queryByRole('dialog')).toBeNull()
  const readAgain = async (s: Server) => {
    s.ledger = 'ok'
    await reload()
    await within(await section()).findByRole('table')
    await waitFor(() => expect(button(RELOAD)?.getAttribute('aria-disabled')).not.toBe('true'))
  }

  it('相違：送り直す窓を開いた後に読み直せなくなったら、窓を閉じて注意にフォーカスを置く。読み直せても古い窓を開き直さず、開き直した窓で送れる', async () => {
    const s = serve({ md: conflict, replies: [sentAs('accepted')] })
    await openBilling()
    const fail = await inquireThenFail(s)
    await press(RESEND)
    await screen.findByRole('dialog')
    await fail()
    noWindow()
    await waitFor(onCaution)
    nothingStale()
    expect(s.sent).toHaveLength(1)

    await readAgain(s)
    noWindow()
    await press(RESEND)
    await confirmIn('中途データを送り直す')
    await dialogClosed()
    expect(s.sent.map((x) => x.url)).toEqual(['/api/encounters/e-1/settlement-inquiries', expect.stringContaining('s-md-1')])
  })

  it.each([
    ['止まる理由なし', []],
    ['止まる理由あり', [{ code: 'open-prescription-correction', lines: null }]],
  ])('相違：窓に出す内容を読んでいる間に読み直せなくなったら、後から届いても窓を開かず、フォーカスは注意のまま（%s）', async (_name, blockers) => {
    const s = serve({ md: conflict })
    await openBilling()
    const fail = await inquireThenFail(s)
    const preview = wait<void>()
    const reads = s.previewReads
    s.preview = preview.promise
    s.blockers = blockers
    await press(RESEND)
    await waitFor(() => expect(s.previewReads).toBe(reads + 1))
    await fail()
    await waitFor(onCaution)
    expect(page()).not.toContain('内容を読み直しています')
    await act(async () => {
      preview.release()
      await new Promise((resolve) => setTimeout(resolve, 50))
    })
    noWindow()
    onCaution()
    s.preview = null
    await readAgain(s)
    noWindow()
  })

  it('未送信：注意を残さない受付でも、読み直せたときに古い内容の窓を開き直さない', async () => {
    const s = serve({ md: {} })
    await openBilling()
    const fail = await inquireThenFail(s)
    await press(SEND)
    await screen.findByRole('dialog')
    await fail()
    noWindow()
    await readAgain(s)
    noWindow()
  })

  it.each([
    ['200', () => sentAs('accepted')(), NOT_ENTER],
    ['応答なし', () => 'network' as const, SENT],
  ])('相違：送っている間に読み直せなくなっても窓は残り、フォーカスを後ろの注意へ移さない。答え（%s）の後は、残した知らせか確かめ直しに置く', async (_name, answer, left) => {
    const sending = wait<Reply>()
    const inquiry = wait<Reply>()
    const s = serve({ md: conflict, replies: [() => inquiry.promise, () => sending.promise] })
    await openBilling()
    await press(INQUIRE)
    await press(RESEND)
    await confirmIn('中途データを送り直す')
    await waitFor(() => expect(s.sent).toHaveLength(2))
    const failLedger = pendingLedger(s)
    const reads = s.ledgerReads
    inquiry.release(inquired())
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    // 照会を終えた節が、フォーカスを窓の後ろのボタンへ移すことがある（PR #1331 の画面の確認 P1）。そのボタンも、読み直しの失敗で消える
    await waitFor(() => expect(button(INQUIRE)).toHaveProperty('disabled', false))
    button(INQUIRE)?.focus()
    s.ledger = '500'
    failLedger()
    await readFailed()
    const dialog = screen.getByRole('dialog')
    expect(norm(dialog)).toContain('送っています…')
    await waitFor(() => expect(dialog.contains(document.activeElement)).toBe(true))

    sending.release(answer())
    await dialogClosed()
    await waitFor(() => expect(document.activeElement?.hasAttribute('data-hold')).toBe(true))
    expect(norm(document.activeElement)).toContain(left)
    expect(norm(await section())).toContain('手で入れないでください')
    expect(s.sent).toHaveLength(2)
  })

  it('削除の確かめの窓も同じ：開いている間に台帳が削除「不明」に変わり、次に読み直せなくなったら、窓を閉じて注意を残す', async () => {
    const s = serve({ md: { ...ops.delete.md }, changed: true, replies: [inquired, inquired] })
    await openBilling()
    await press(ops.delete.open)
    await screen.findByRole('dialog')
    s.md = { ...ops.delete.md, deletion: 'unknown' }
    await press(INQUIRE)
    await waitFor(async () => expect(norm(await section())).toContain('削除の結果が不明'))
    s.ledger = '500'
    await press(INQUIRE)
    await readFailed()
    noWindow()
    expect(norm(await section())).toContain(NOT_BY_HAND)
    await waitFor(() => expect(document.activeElement?.hasAttribute('data-hold')).toBe(true))
    await readAgain(s)
    noWindow()
  })
})

describe('UI-7-6：台帳の読み直しが続けて失敗しても、フォーカスを body に落とさない（14.5）', () => {
  it.each([
    ['送信の結果が分からない', 'network', '404'],
    ['送信の結果が分からない', '500', '500'],
    ['削除の結果が分からない', '500', 'network'],
    ['削除の確かめ直しが断られた', '500', '500'],
    ['削除が 200', '500', '500'],
  ] as const)('%s（%s → %s）：2回目の失敗の後も、残した確かめ直しか知らせに置く', async (scene, first, second) => {
    const replies: (() => Reply)[] = scene === '削除が 200' ? [() => json({})] : [() => html(504), () => problem(409, 'nothing-to-delete')]
    const s = serve({ md: scene.startsWith('送信') ? {} : { ...ops.delete.md }, changed: !scene.startsWith('送信'), replies })
    await openBilling()
    if (scene.startsWith('送信')) {
      await sendFirst()
      await within(await screen.findByRole('dialog')).findByRole('button', { name: SENT })
      await confirmIn('やめる')
      await dialogClosed()
      s.ledger = first
    } else if (scene === '削除が 200') {
      s.ledger = first
      await run('delete')
      await readFailed()
    } else {
      await run('delete')
      s.ledger = first
      if (scene === '削除の確かめ直しが断られた') {
        await press(ops.delete.retry)
        await readFailed()
      }
    }
    const held = () => {
      const active = document.activeElement
      expect(active?.hasAttribute('data-hold'), norm(active)).toBe(true)
    }
    for (const ledger of [first, second, second]) {
      s.ledger = ledger
      const reads = s.ledgerReads
      await reloadLosingFocus()
      await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
      await waitFor(held)
    }
    expect(page()).toMatch(READ_FAILED)
  })

  it('【広げすぎの防止】待つ間に職員が別のところへ移したフォーカスは奪わない', async () => {
    const s = serve({ md: { ...ops.delete.md }, changed: true, replies: [() => html(504)] })
    await openBilling()
    await run('delete')
    s.ledger = '500'
    await reload()
    await readFailed()
    await reload()
    const elsewhere = within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' })
    elsewhere.focus()
    await waitFor(() => expect(screen.getByRole('button', { name: RELOAD })).toHaveProperty('disabled', false))
    expect(document.activeElement).toBe(elsewhere)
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
    // 拒否ではレセコンに比べる病名がない。「直ってから送り直して」の横に、逆の手（病名を比べてレセコンを直す）を並べない（14.8）
    expect(text).not.toContain('病名が取消されました')
    expect(text).not.toContain('ZERO の内容に直してください')
  })

  it.each([
    ['拒否（符号14 以外）', { ...rejected, lastAttempt: { ...rejected.lastAttempt, errorCode: 'E02' } }, false],
    ['前回は届かなかった', { status: 'not_submitted', submissionId: 's-md-1', previousAttemptNotDelivered: true }, false],
    ['一部だけ登録', { status: 'partial', submissionId: 's-md-1', partialRegistered: ['diseases'] }, true],
    ['削除をレセコンが受け付けなかった', { status: 'accepted', submissionId: 's-md-1', deletion: 'rejected' }, true],
  ])('14.8_病名の取消の注意は、レセコンに中途データがある・ありうるときだけ出す（%s：%#）', async (_name, md, shown) => {
    serve({ md: { ...md, cancelledDiseaseCount: 1 } })
    await openBilling()
    expect(norm(await section()).includes('病名が取消されました')).toBe(shown)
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

// ---- #1330 ----

const LINK_CHANGED = { code: 'patient-link-changed', lines: null }
const rejected = { status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1' }
const deleted = { status: 'accepted', submissionId: 's-md-1', deletion: 'deleted', resendRequired: true }
/** 送る操作：最初の状態と、窓を開くボタン・窓の中のボタン。 */
const sends = {
  first: { md: {}, open: SEND, run: '中途データを送る' },
  retry: { md: rejected, open: '中途データを確かめて送り直す', run: '中途データを送り直す' },
  replace: { md: deleted, open: '新しい内容で送り直す', run: '新しい内容で送り直す' },
} as const
const sectionNow = () => screen.queryByRole('region', { name: /中途データ/ })
const failReload = async (s: Server, how: 'network' | '500' = '500') => {
  const reads = s.ledgerReads
  s.ledger = how
  await reloadLosingFocus()
  await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
  await readFailed()
  await waitFor(() => expect(screen.getByRole('button', { name: RELOAD })).toHaveProperty('disabled', false))
}
/** 台帳も下見も読み直せるまで待つ（下見の失敗も、読み終えたうちに入る）。 */
const okReload = async (s: Server) => {
  s.ledger = 'ok'
  await reload()
  await waitFor(() => expect(page()).not.toMatch(READ_FAILED))
  await waitFor(() => expect(screen.getByRole('button', { name: RELOAD }).getAttribute('aria-disabled')).not.toBe('true'))
}
/** 送信が 409 で断られ、続く読み直しも失敗する。 */
const refused = async (op: keyof typeof sends, type: string, init: Partial<Server> = {}) => {
  const s = serve({ md: sends[op].md, ...init })
  s.replies.push(() => {
    s.ledger = '500'
    return problem(409, type)
  })
  await openBilling()
  await press(sends[op].open)
  await confirmIn(sends[op].run)
  await dialogClosed()
  await readFailed()
  return s
}
const failedPreview = () => {
  const p = Promise.reject(new TypeError('Failed to fetch'))
  p.catch(() => undefined)
  return p
}
const EXISTS = 'レセコンで中身を確かめるまで、レセコンに手で入れないでください（二重になります）。'
const MIXUP = 'レセコンにも入れないで、管理者に知らせてください。患者番号が、別の患者のものになっているおそれがあります。'

describe('14.5：送信が 409 receipt-medical-data-exists で断られた後の注意は、台帳を一度読み直せても残す（#1330。HZ-107。台帳は、ZERO から送っていない中途データのことを知らない）', () => {
  it.each([
    ['first', 'この患者・この日・この診療科の中途データが既にあります'],
    ['retry', 'この患者・この日・この診療科の中途データが既にあります'],
    ['replace', '削除したはずの中途データが残っています'],
  ] as const)('%s：読めて状態が前のまま → また失敗 → 注意が残る。もう一度読めて、また失敗しても残る。読み直しても、自分から送らない', async (op, lead) => {
    const s = await refused(op, 'receipt-medical-data-exists')
    expect(norm(sectionNow())).toContain(EXISTS)
    for (const how of ['500', 'network'] as const) {
      await okReload(s)
      expect(norm(sectionNow())).toContain(lead)
      await failReload(s, how)
      expect(norm(sectionNow())).toContain(lead)
      expect(norm(sectionNow())).toContain(EXISTS)
      expect(page()).not.toMatch(/1つも送っていません|未送信|を読み直しました/)
      await waitFor(() => expect(norm(document.activeElement)).toContain(EXISTS))
    }
    expect(s.sent).toHaveLength(1)
  })

  it.each(['accepted', 'accepted_with_warning', 'partial'])('読めて「%s」に進んでいた → また失敗 → 残らない', async (status) => {
    const s = await refused('first', 'receipt-medical-data-exists')
    s.md = { status, submissionId: 's-md-1' }
    await okReload(s)
    await failReload(s)
    expect(sectionNow()).toBeNull()
    expect(page()).not.toContain('入れないで')
  })

  it('読めて「不明」だった → また失敗 → 台帳の側の注意だけを出し、重ねない', async () => {
    const s = await refused('first', 'receipt-medical-data-exists')
    s.md = { status: 'unknown', submissionId: 's-md-1' }
    await okReload(s)
    await failReload(s)
    expect(norm(sectionNow())).toContain('最後に読めたときは「不明」で')
    expect(norm(sectionNow())).not.toContain(EXISTS)
    expect(norm(sectionNow()).match(/入れないで/g)).toHaveLength(1)
  })

  it.each([
    ['レセコンの受付の取消が結果待ち', { visitCancellation: 'unknown' }, '取り消す受付に入るおそれがあります'],
    ['患者番号の対応が変わった', { blockers: [LINK_CHANGED] }, MIXUP],
  ])('断られた後に読めた台帳で「%s」と分かっていれば、その注意も並べて残す（断られたときより新しい。害が違う）', async (_name, next, caution) => {
    const s = await refused('first', 'receipt-medical-data-exists')
    Object.assign(s, next)
    await okReload(s)
    await failReload(s)
    expect(norm(sectionNow())).toContain(EXISTS)
    expect(norm(sectionNow())).toContain(caution)
  })

  it('次の送る操作を始めたら、前に断られた理由は残さない', async () => {
    const s = await refused('first', 'receipt-medical-data-exists')
    s.replies.push(sentAs('accepted'))
    await okReload(s)
    await press(SEND)
    s.md = { status: 'accepted', submissionId: 's-md-1' }
    await confirmIn('中途データを送る')
    await dialogClosed()
    await waitFor(() => expect(norm(sectionNow())).toContain('レセコンが受理しました。'))
    await failReload(s)
    expect(sectionNow()).toBeNull()
  })
})

describe('14.5：送信が 409 で断られた後の表示（#1330）', () => {
  it.each([
    ['first', 'visit-cancellation-unsettled'],
    ['first', 'patient-link-changed'],
    ['first', 'already-submitted'],
    ['first', 'receipt-medical-data-exists'],
    ['retry', 'submission-in-progress'],
    ['retry', 'already-accepted'],
    ['retry', 'inquiry-required'],
    ['retry', 'not-latest-generation'],
    ['retry', 'partial-needs-manual-fix'],
    ['replace', 'replace-not-allowed'],
  ] as const)('%s が %s で断られた後の読み直しが終わるまで、「状態を読み直しています…」にし、前に読んだ状態を出さない。読めたら台帳の状態に替わる', async (op, type) => {
    const s = serve({ md: sends[op].md })
    let release = () => undefined as void
    s.replies.push(() => {
      release = pendingLedger(s)
      return problem(409, type)
    })
    await openBilling()
    const before = { first: '未送信', retry: '拒否', replace: '削除済み' }[op]
    /** 見出しの行（状態の文字）。 */
    const head = () => norm(within(sectionNow()!).getByRole('heading', { level: 3 }).parentElement)
    expect(head()).toContain(before)
    await press(sends[op].open)
    await confirmIn(sends[op].run)
    await dialogClosed()
    await waitFor(() => expect(head()).toContain('状態を読み直しています…'))
    expect(head()).not.toContain(before)
    s.md = { status: 'accepted', submissionId: 's-md-2' }
    release()
    await waitFor(() => expect(head()).toContain('受理'))
    expect(head()).not.toContain('状態を読み直しています…')
  })

  it('partial-needs-manual-fix（ほかの職員の送り直しが一部だけ登録）では、読めたときも「1つも送っていません」と書かない（レセコンに一部が入っている）', async () => {
    const s = serve({ md: rejected })
    s.replies.push(() => {
      s.md = { status: 'partial', submissionId: 's-md-1', partialRegistered: ['prescriptions'] }
      return problem(409, 'partial-needs-manual-fix')
    })
    await openBilling()
    await press(sends.retry.open)
    await confirmIn(sends.retry.run)
    await waitFor(() => expect(norm(sectionNow())).toContain('この操作は受け付けられませんでした（ここからは送っていません）。状態を読み直しました。'))
    expect(page()).not.toContain('1つも送っていません')
  })

  it('［削除］を送っている間に台帳を読めなくなり、403 で断られた：節が消えても、フォーカスは body に落ちない', async () => {
    const s = serve({ md: ops.delete.md, changed: true })
    let settlement: (r: Response) => void = () => undefined
    let answer: (r: Response) => void = () => undefined
    s.replies.push(
      () => new Promise<Response>((resolve) => (settlement = resolve)),
      () => new Promise<Response>((resolve) => (answer = resolve)),
    )
    await openBilling()
    await press('会計の結果を照会する')
    await press(ops.delete.open)
    await confirmIn(ops.delete.run)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    s.ledger = '500'
    await act(async () => settlement(json({ settlement: noSettlement, autoSettleSkipped: null }, 201)))
    await readFailed()
    expect(screen.queryByRole('dialog')).not.toBeNull()
    await act(async () => answer(problem(403, 'forbidden')))
    await dialogClosed()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: RELOAD })))
    expect(sectionNow()).toBeNull()
  })
})

describe('14.5：患者番号の対応が変わったときの注意（#1330。HZ-106）', () => {
  it('相違の受付で対応も変わっていたら、相違の注意に続けて「管理者に知らせて」まで、1つの知らせで残す', async () => {
    const s = serve({ md: { status: 'conflict', submissionId: 's-md-1', differentItems: [] }, blockers: [LINK_CHANGED] })
    await openBilling()
    await failReload(s)
    expect(norm(sectionNow())).toContain(
      `最後に読めたときは「相違」で、レセコンに内容の違う中途データがありました。${NOT_ENTER}レセコンの患者番号の対応も変わっていました。管理者に知らせてください。患者番号が、別の患者のものになっているおそれがあります。`,
    )
    expect(norm(sectionNow()).match(/中途データの状態を読み直せていません/g)).toHaveLength(1)
  })

  it('台帳は読めたが下見だけ読めず、その後に台帳も読めなくなった：前に読めた下見の理由を残す。理由のない下見を読めたら残さない', async () => {
    const s = serve({ md: {}, blockers: [LINK_CHANGED] })
    await openBilling()
    s.preview = failedPreview()
    await okReload(s)
    expect(norm(sectionNow())).toContain('中途データの内容を読めませんでした')
    await failReload(s)
    expect(norm(sectionNow())).toContain(MIXUP)
    s.preview = null
    s.blockers = []
    await okReload(s)
    await failReload(s)
    expect(sectionNow()).toBeNull()
  })

  it('下見だけ読めない間に、台帳が送る番でなくなった（受理）：捨てる。その後に未送信へ戻っても戻さない', async () => {
    const s = serve({ md: {}, blockers: [LINK_CHANGED] })
    await openBilling()
    s.preview = failedPreview()
    for (const md of [{ status: 'accepted', submissionId: 's-md-1' }, {}]) {
      s.md = md
      await okReload(s)
      await failReload(s)
      expect(sectionNow()).toBeNull()
    }
  })

  it('送信が patient-link-changed で断られた後、台帳だけ読めて下見を読めないまま、また台帳を読めなくなっても残す（下見では1度も読めていない）', async () => {
    const s = await refused('first', 'patient-link-changed')
    s.preview = failedPreview()
    await okReload(s)
    await failReload(s)
    expect(norm(sectionNow())).toContain(MIXUP)
  })

  it('取消の受付では、読めている間も2つの知らせを出していないので、残さない', async () => {
    const s = serve({ md: {}, encounterStatus: 'cancelled', visitCancellation: 'unknown', blockers: [LINK_CHANGED] })
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
    await waitFor(() => expect(norm(sectionNow())).toContain('取り消された受付です。'))
    // 取消の受付の節には［状態を読み直す］がないので、会計の結果の照会の後の読み直しで失敗させる
    s.replies.push(() => {
      s.ledger = '500'
      return json({ settlement: noSettlement, autoSettleSkipped: null }, 201)
    })
    await press('会計の結果を照会する')
    await readFailed()
    expect(sectionNow()).toBeNull()
  })
})

describe('UI-7-6：ほかの窓を開いている間に届いた照会の結果で、フォーカスを窓の後ろへ移さない（#1330）', () => {
  it('［中途データを照会する］の答えを待つ間に［会計済みにする…］の窓を開いた：フォーカスは窓の中に残り、［やめる］で開いたボタンに戻る', async () => {
    const found = {
      ...noSettlement,
      state: 'found',
      inquiryId: 'q-1',
      inquiredAt: serverNow,
      inquiredBy: clerkStaff,
      invoices: [{ invoiceNumber: 'I-1', groupInvoiceNumber: null, billed: { obtained: true, yen: 1000 }, paid: { obtained: true, yen: 1000 }, unpaid: { obtained: true, yen: 0 } }],
      allowedActions: ['inquire', 'confirm'],
    }
    let answer: (r: Response) => void = () => undefined
    const s = serve({ md: { status: 'unknown', submissionId: 's-md-1' }, settlement: found, replies: [() => new Promise<Response>((resolve) => (answer = resolve))] })
    await openBilling()
    await press('中途データを照会する')
    await waitFor(() => expect(s.sent).toHaveLength(1))
    await waitFor(() => expect(button('会計済みにする…')).toHaveProperty('disabled', false))
    button('会計済みにする…')!.focus()
    fireEvent.click(button('会計済みにする…')!)
    const dialog = await screen.findByRole('dialog')
    within(dialog).getByRole('button', { name: 'やめる' }).focus()
    await act(async () => answer(json({ status: 'accepted', submissionId: 's-md-1', serverNow })))
    await waitFor(() => expect(norm(sectionNow())).toContain('照会しました'))
    await act(async () => void (await new Promise((resolve) => setTimeout(resolve, 50))))
    expect(dialog.contains(document.activeElement), norm(document.activeElement)).toBe(true)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await dialogClosed()
    await waitFor(() => expect(document.activeElement).toBe(button('会計済みにする…')))
    expect(s.sent).toHaveLength(1)
  })
})

describe('#822 画面を消した後・内容を読めないとき・待つ理由（#1342・#1330 の申し送り）', () => {
  it.each(['delete', 'fixed', 'redelete'] as const)('HZ-106_%s の応答を待つ間に画面が消えたら、応答が届いても読み直し・送信を続けない（次の職員のセッションで動かさない）', async (op) => {
    let release: (r: Reply) => void = () => undefined
    const answer = new Promise<Reply>((r) => (release = r))
    const s = serve({ md: ops[op].md, changed: true, replies: [() => answer] })
    await openBilling()
    await press(ops[op].open)
    await confirmIn(ops[op].run)
    await waitFor(() => expect(s.sent).toHaveLength(1))
    cleanup()
    const before = vi.mocked(fetch).mock.calls.length
    release(json({}))
    await new Promise((r) => setTimeout(r, 30))
    expect(vi.mocked(fetch).mock.calls.length).toBe(before)
  })

  /** 下見だけが読めない（台帳は読める）。 */
  const previewFails = () => {
    const base = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => (String(input).includes('/medical-data-preview') ? html(500) : base(input, init)))
  }
  const openUnreadable = async () => {
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
    return section()
  }

  it('中途データの内容を読めないときは、［中途データを削除する］を主の形にせず、開いた直後のフォーカスは節の見出しに置く（Enter で削除の窓を開かせない）', async () => {
    serve({ md: ops.delete.md, changed: true })
    previewFails()
    const el = await openUnreadable()
    const remove = await within(el).findByRole('button', { name: ops.delete.open })
    await waitFor(() => expect(document.activeElement).toBe(within(el).getByRole('heading', { name: /中途データ/ })))
    expect(remove.getAttribute('data-variant')).not.toBe('primary')
    expect(remove.hasAttribute('data-main')).toBe(false)
  })

  it('内容を読めれば、送った後に変わった受付の［中途データを削除する］は主の形になる（上の場合だけ外す）', async () => {
    serve({ md: ops.delete.md, changed: true })
    await openBilling()
    await waitFor(() => expect(button(ops.delete.open)?.getAttribute('data-variant')).toBe('primary'))
  })

  const waiting = [{ code: 'lab-claim-code-missing', lines: [{ testName: '架空血糖' }] }, { code: 'open-nutrition-record-drafts', lines: { count: 1, authors: [{ staffId: 'n-1', displayName: '架空 栄子' }] } }]
  const problem409 = () => json({ type: 'urn:zero:problem:receipt-visit-not-linked', title: 'x', status: 409 }, 409)
  const WAITING = '先に片付ける理由が残っていて、中途データを送れませんでした'

  it('HZ-168・HZ-170_手で入れる前に片付くのを待つ受付で台帳を読み直せなくなっても、「まだレセコンに入れないで」を残す。読み直せたら消す', async () => {
    const s = serve({ md: {}, blockers: waiting, replies: [() => problem409()] })
    await openBilling()
    await waitFor(() => expect(page()).toContain('まだレセコンに入れないでください'))
    expect(page()).not.toContain(WAITING)
    s.ledger = '500'
    fireEvent.click(await screen.findByRole('button', { name: '会計の結果を照会する' }))
    await readFailedOrReload(s)
    expect(page()).toContain(WAITING)
    expect(page()).toContain('まだレセコンに入れないでください')
    s.ledger = 'ok'
    await reload()
    await waitFor(() => expect(page()).not.toMatch(READ_FAILED))
    expect(page()).not.toContain(WAITING)
  })

  it('片付くのを待つ理由のない受付では、台帳を読み直せなくなってもその注意を出さない', async () => {
    const s = serve({ md: {}, blockers: [waiting[0]], replies: [() => problem409()] })
    await openBilling()
    s.ledger = '500'
    fireEvent.click(await screen.findByRole('button', { name: '会計の結果を照会する' }))
    await readFailedOrReload(s)
    expect(page()).not.toContain(WAITING)
  })

  /** 会計の結果の照会は 409（受付の状態が変わった）で受付を読み直させる。 */
  async function readFailedOrReload(s: Server) {
    await waitFor(() => expect(s.sent.length).toBeGreaterThan(0))
    await readFailed()
  }
})

describe('#822 VD-2-1 塗りの操作は画面に1つ（伝票があるとき・結果が分からない後）', () => {
  const filled = () => [...document.querySelectorAll('[data-variant="primary"]')].filter((b) => b.closest('[role="dialog"]') === null).map((b) => b.textContent)
  const found = {
    ...noSettlement,
    state: 'found',
    inquiryId: 'i-1',
    inquiredAt: '2026-12-18T05:40:00Z',
    inquiredBy: clerkStaff,
    invoices: [{ invoiceNumber: '0012345', groupInvoiceNumber: null, billed: { obtained: true, yen: 1250 }, paid: { obtained: true, yen: 0 }, unpaid: { obtained: false, yen: null } }],
    allowedActions: ['inquire', 'confirm'],
  }

  it('伝票があり中途データが未送信：塗りは中途データの送る操作だけで、［会計済みにする…］は重い操作の形', async () => {
    serve({ md: {}, settlement: found })
    await openBilling()
    const settle = await screen.findByRole('button', { name: '会計済みにする…' })
    expect(settle.getAttribute('data-variant')).toBe('heavy')
    await waitFor(() => expect(filled()).toEqual(['中途データを確かめて送る']))
  })

  it('中途データの結果が分からない後：塗りは［送られたか確かめる］だけ', async () => {
    serve({ md: {}, settlement: found, replies: [() => 'network'] })
    await openBilling()
    await press('中途データを確かめて送る')
    await confirmIn('中途データを送る')
    await waitFor(() => expect(norm(screen.getByRole('dialog'))).toContain('確かめられませんでした'))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
    await dialogClosed()
    await waitFor(() => expect(filled()).toEqual(['送られたか確かめる']))
  })

  it('会計済みの結果が分からない後：中途データに塗りの操作があれば［会計済みになったか確かめる］は塗らず、なければ塗る', async () => {
    for (const [md, expected] of [
      [{}, ['中途データを確かめて送る']],
      [{ status: 'accepted', submissionId: 's-md-1' }, ['会計済みになったか確かめる']],
    ] as const) {
      serve({ md, settlement: found, replies: [() => 'network'] })
      await openBilling()
      await press('会計済みにする…')
      await confirmIn('会計済みにする')
      await waitFor(() => expect(norm(screen.getByRole('dialog'))).toContain('確かめられませんでした'))
      fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
      await dialogClosed()
      await screen.findByRole('button', { name: '会計済みになったか確かめる' })
      await waitFor(() => expect(filled()).toEqual(expected))
      cleanup()
    }
  })
})
