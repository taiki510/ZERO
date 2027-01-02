// #1636 の A の実装の試験：画面B の照らしの知らせのうち、受入テスト（patientCheck.acceptance.test.tsx）が決めていない場面。架空の患者だけを使う。
// 設計：docs/specs/billing-link-m3-ui.md 15.2〜15.4、docs/specs/orca-adapter.md 4節・5節。偽のサーバーは受入テストと同じ形。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { arrivedAfter, itemsText, patientStopOf, type PatientStop } from './patientCheck'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
const department = { id: 'dep-1', code: '01', name: '内科' }
const serverNow = '2026-12-18T02:20:00Z' // 11:20（Asia/Tokyo）
const STRANGER = 'ベツジンメジルシ'
const ADDRESS = '架空県架空市1-2-3'

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, receiptNameKana: STRANGER, ...extra }, status)
const html = (status: number) => new Response(`<html><body>${status}</body></html>`, { status, headers: { 'Content-Type': 'text/html' } })

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; encounters: string[] }
const taro: Patient = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', encounters: ['e-1', 'e-3'] }
const jiro: Patient = { patientId: 'p-2', patientNumber: '5678', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1975-05-05', encounters: ['e-2'] }
const acceptedAtOf: Record<string, string> = { 'e-1': '2026-12-18T00:31:00Z', 'e-2': '2026-12-18T00:40:00Z', 'e-3': '2026-12-18T01:10:00Z' } // 09:31・09:40・10:10

type Wait = { inquirableAt: string | null; inquiryWaitSeconds: number | null }
const noWait: Wait = { inquirableAt: null, inquiryWaitSeconds: null }
type Status = 'not_submitted' | 'accepted' | 'unknown' | 'rejected'
type Reply = Response | 'network' | Promise<Response>
type Sent = { url: string; body: Record<string, unknown> }

/** 偽のサーバー。試験の途中で書き換えると、次の読みから効く。 */
type Server = {
  link: { number: string; verification: 'matched' | 'not_verified' } | null
  sex: string
  address: string | null
  visit: Status
  visitWait: Wait
  md: Status
  mdWait: Wait
  deletion: string | null
  deletionWait: Wait
  ledger: 'ok' | '500'
  blockers: { code: string; lines?: unknown }[]
  /** 送った順の POST の答え。尽きたら応答が届かない形にする。 */
  replies: (() => Reply)[]
  readonly sent: Sent[]
  readonly reads: string[]
}

const attempt = (id: string, outcome: string) => ({ submissionId: id, attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome, errorCode: outcome === 'rejected' ? '90' : null, unknownCause: outcome === 'unknown' ? 'timeout' : null })
const stateOf = (id: string, status: Status, wait: Wait) => ({
  status,
  previousAttemptNotDelivered: false,
  rejectionCategory: status === 'rejected' ? 'other_terminal_in_use' : null,
  needsInquiry: status === 'unknown',
  sameDayVisitSubmittedElsewhere: false,
  unknownCause: status === 'unknown' ? 'timeout' : null,
  submissionId: status === 'not_submitted' ? null : id,
  lastAttempt: status === 'not_submitted' ? null : attempt(id, status),
  serverNow,
  changedAfterSubmission: null,
  receiptVisitCancellation: null,
  visitCancellation: null,
  ...wait,
})
const visitOf = (s: Server) => ({ ...stateOf('s-visit-1', s.visit, s.visitWait), mode: 'submission', linked: s.visit === 'accepted', externalVisitRef: s.visit === 'accepted' ? 'V-0001' : null })
const mdOf = (s: Server) => ({
  ...stateOf('s-md-1', s.md, s.mdWait),
  externalVisitRef: null,
  differentItems: null,
  warningCode: null,
  partialRegistered: [],
  awaitingBillingMark: s.md === 'accepted' ? 'marked' : 'not_tried',
  deletion: s.deletion,
  automaticResend: null,
  automaticSend: null,
  resendRequired: null,
  cancelledDiseaseCount: 0,
})
const linkBody = (number: string, verification: string) => ({ externalPatientNumber: number, linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification })

function serve(init: Partial<Server> = {}): Server {
  const s: Server = {
    link: { number: '00123', verification: 'matched' }, sex: 'male', address: ADDRESS, visit: 'not_submitted', visitWait: noWait, md: 'not_submitted', mdWait: noWait,
    deletion: null, deletionWait: noWait, ledger: 'ok', blockers: [], replies: [], sent: [], reads: [], ...init,
  }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
    const url = String(input)
    if ((request?.method ?? 'GET') === 'POST') {
      s.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Record<string, unknown> })
      const r = s.replies[s.sent.length - 1]?.() ?? 'network'
      if (r === 'network') throw new TypeError('Failed to fetch')
      return r
    }
    s.reads.push(url)
    const path = url.split('?')[0]
    if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (path === '/api/encounters')
      return json({
        serviceDate: '2026-12-18', serverNow,
        items: [taro, jiro].flatMap((p) => p.encounters.map((encounterId) => ({
          encounterId, patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, age: 46, sex: s.sex, hasSameKana: false, hasActiveIdentityLink: false,
          status: 'awaiting_billing', acceptedAt: acceptedAtOf[encounterId], department, attendingPhysician: doctor, visitKind: 'first', billing: { ...visitOf(s), medicalData: mdOf(s) },
        }))),
      })
    for (const p of [taro, jiro]) {
      if (path === `/api/patients/${p.patientId}/receipt-system-link`) return json(s.link === null ? null : linkBody(s.link.number, s.link.verification))
      if (path === `/api/patients/${p.patientId}`)
        return json({
          patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, sex: s.sex, age: 46, hasSameKana: false, hasActiveIdentityLink: false,
          demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
          postalCode: null, address: s.address, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
        })
      for (const e of p.encounters) {
        if (path === `/api/encounters/${e}`) return json({ encounterId: e, patientId: p.patientId, serviceDate: '2026-12-18', acceptedAt: acceptedAtOf[e], department, attendingPhysician: doctor, visitKind: 'first', status: 'awaiting_billing' })
        if (path === `/api/encounters/${e}/settlement`) return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
        if (path === `/api/encounters/${e}/billing-submissions`) {
          if (s.ledger === '500') return html(500)
          return json({
            correctionContentsVersion: 'ccv-1', state: visitOf(s), attempts: s.visit === 'not_submitted' ? [] : [visitOf(s).lastAttempt], mode: 'submission',
            visitLink: s.visit === 'accepted' ? { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff } : null,
            medicalData: mdOf(s),
            medicalDataDeletion: s.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: s.deletion, needsInquiry: s.deletion === 'unknown', lastAttempt: null, ...s.deletionWait },
          })
        }
        if (path === `/api/encounters/${e}/medical-data-preview`)
          return json({
            patientId: p.patientId, encounterId: e, externalPatientNumber: s.link?.number ?? '00123', serviceDate: '2026-12-18', departmentCode: '01', owner: 'zero', contentsVersion: s.blockers.length === 0 ? 'v1'.padEnd(43, 'A') : null,
            drugs: [],
            diseases: [{ itemNo: 1, diseaseId: 'dz-1', versionId: 'dv-1', versionNumber: 1, changeKind: 'added', claimCode: '9000001', coded: true, name: '架空病名', modifiers: [], startedOn: '2026-12-01', suspected: false, primary: true, outcome: 'none', outcomeOn: null }],
            labs: [], nutrition: [],
            labsNotSent: [{ labOrderId: 'lo-7', orderedOn: '2026-11-19', orderedBy: 'd-1', orderedByName: '架空 一郎', testNames: ['架空HbA1c前回'] }],
            nutritionRequestsAwaitingRecord: 1,
            blockers: s.blockers,
          })
      }
    }
    return new Response('', { status: 404 })
  }))
  return s
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600,
}
const show = () => render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
async function openRow(time: string, name: string) {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  const rows = await screen.findAllByRole('row')
  const row = rows.find((r) => flat(r).includes(time) && flat(r).includes(name))
  if (row === undefined) throw new Error(`受付一覧に ${time} ${name} の行がない`)
  fireEvent.click(row)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  await section(1)
}
async function open() {
  const view = show()
  await openRow('09:31', '架空太郎')
  return view
}

const flat = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, '')
const page = () => flat(document.body)
const section = (n: number) => screen.findByRole('region', { name: new RegExp(`^${n}\\. `) })
const has = async (n: number, ...texts: string[]) => {
  for (const t of texts) await waitFor(async () => expect(flat(await section(n))).toContain(t.replace(/\s+/g, '')))
}
const hasNot = async (n: number, ...texts: string[]) => {
  for (const t of texts) expect(flat(await section(n)), t).not.toContain(t.replace(/\s+/g, ''))
}
const off = (b: HTMLElement) => (b as HTMLButtonElement).disabled || b.getAttribute('aria-disabled') === 'true'
const buttons = (name: string) => screen.queryAllByRole('button', { name })
const press = async (name: string) => {
  await waitFor(() => expect(buttons(name).filter((b) => !off(b)), `［${name}］が押せない`).toHaveLength(1))
  fireEvent.click(buttons(name).filter((b) => !off(b))[0])
}
const inDialog = async (name: string) => {
  const b = within(await screen.findByRole('dialog')).getByRole('button', { name })
  await waitFor(() => expect(off(b)).toBe(false))
  fireEvent.click(b)
}
const dialogClosed = () => waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

// ---- 設計の文（15.2・15.3・15.4） ----
const DO_NOT_ENTER = '確かめが済むまで、レセコンにも入れないでください。'
const LOOK = '氏名（漢字）と住所も見て'
const ZERO_ADDRESS = `この患者の住所（ZERO）：${ADDRESS}`
const LABS_HOLD = 'この受付で採った検査も、まだレセコンに入れないでください。'
const ENTER_ALL = 'すべて、レセコンで入れてください'
const ACCEPT_DIRECTLY = 'レセコンで直接受け付けてください'

const mismatch = (differentItems: string[], notComparableItems: string[] = []) => () => problem(409, 'receipt-patient-identity-mismatch', { differentItems, notComparableItems })
const notFound = () => problem(409, 'receipt-patient-not-found')
const notCanonical = () => problem(409, 'receipt-patient-number-not-canonical')
const linkChanged = () => problem(409, 'patient-link-changed')

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

type Op = 'send' | 'resend' | 'md'
const begin: Record<Op, Partial<Server>> = { send: {}, resend: { visit: 'rejected' }, md: { visit: 'accepted' } }
const labels: Record<Op, { open: string; run: string; retry: string; section: number; path: string }> = {
  send: { open: '送信の内容を確かめる…', run: '送信する', retry: '送信されたか確かめる', section: 2, path: '/api/encounters/e-1/billing-submissions' },
  resend: { open: '送り直しの内容を確かめる…', run: '送り直す', retry: '送り直されたか確かめる', section: 2, path: '/api/billing-submissions/s-visit-1/resends' },
  md: { open: '中途データを確かめて送る', run: '中途データを送る', retry: '送られたか確かめる', section: 3, path: '/api/encounters/e-1/medical-data-submissions' },
}
async function send(op: Op) {
  await press(labels[op].open)
  await inDialog(labels[op].run)
}


const visitAccepted = (s: Server) => () => { s.visit = 'accepted'; return json({ ...visitOf(s), submissionId: 's-visit-1' }) }
const mdAccepted = (s: Server) => () => { s.md = 'accepted'; return json({ ...mdOf(s), submissionId: 's-md-1' }) }

describe('OA-V9：覚えた理由を捨てる時（HZ-106・HZ-107）', () => {
  it('OA-V9_中途データ：合わない → 応答なし → ［送られたか確かめる］（窓なし）で受理されると、理由と「レセコンにも入れないで」が消える', async () => {
    const s = serve({ ...begin.md })
    s.replies = [mismatch(['birthDate']), () => 'network', mdAccepted(s)]
    await open()
    await send('md')
    await has(3, '違う項目：生年月日', DO_NOT_ENTER)
    await send('md')
    await waitFor(() => expect(s.sent).toHaveLength(2))
    await inDialog('やめる')
    await dialogClosed()
    await has(3, '違う項目：生年月日', DO_NOT_ENTER)
    await hasNot(3, '1つも送っていません')
    await press(labels.md.retry)
    await waitFor(() => expect(s.sent).toHaveLength(3))
    expect(s.sent[2].body.requestId).toBe(s.sent[1].body.requestId)
    await waitFor(async () => expect(flat(await section(3))).not.toContain('違う項目：生年月日'))
    await hasNot(3, DO_NOT_ENTER, LABS_HOLD)
  })

  it('OA-V9_来院：合わない → 直して送って受理されると、理由が消え、送らない検査の案内も戻る', async () => {
    const s = serve()
    s.replies = [mismatch(['sex']), visitAccepted(s)]
    await open()
    await send('send')
    await has(2, '違う項目：性別', DO_NOT_ENTER)
    await has(3, LABS_HOLD)
    await send('send')
    await waitFor(() => expect(s.sent).toHaveLength(2))
    await waitFor(async () => expect(flat(await section(2))).not.toContain('違う項目：性別'))
    await hasNot(2, DO_NOT_ENTER)
    await hasNot(3, LABS_HOLD)
  })
})

describe('OA-V7・V10：止まった理由ごとの次の一手（HZ-106・HZ-107）', () => {
  it('見つからない：今の番号を確かめて管理者に知らせるよう書き、氏名の照らしを頼まない（PR #1666 の臨床安全 R4）', async () => {
    serve({ replies: [notFound] })
    await open()
    await send('send')
    await has(2, '患者番号 00123 の患者が見つからない', '今の番号を確かめて、管理者に知らせてください', DO_NOT_ENTER)
    await hasNot(2, LOOK, ZERO_ADDRESS)
  })

  it('確かめ直しが「番号の対応の変更」で返り、来院の状態を読み直せない：届いたかは分からないと書き、レセコンにも入れないよう書く', async () => {
    const s = serve({ replies: [() => 'network', linkChanged] })
    await open()
    await send('send')
    await waitFor(() => expect(s.sent).toHaveLength(1))
    s.ledger = '500'
    await inDialog(labels.send.retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    await has(2, '番号の対応が変わったため、もう一度は送りませんでした', '最初の送信がレセコンに届いたかは、まだ分かりません', 'レセコンにも入れないで、管理者に知らせてください。')
    await hasNot(2, '来院を送っていません')
  })

  it('確かめ直しが「番号の形が違う」で返り、来院の状態を読み直せない：直接受け付ける案内を出さず、結果が分かるまで止める', async () => {
    const s = serve({ replies: [() => 'network', notCanonical] })
    await open()
    await send('send')
    await waitFor(() => expect(s.sent).toHaveLength(1))
    s.ledger = '500'
    await inDialog(labels.send.retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    await has(2, '結果が分かるまで、レセコンで受け付けないでください（二重になります）。')
    expect(page()).not.toContain(ACCEPT_DIRECTLY)
    expect(page()).not.toContain(ENTER_ALL)
  })
})

describe('覚える理由の作り方（patientCheck.ts）', () => {
  const stop = (o: Partial<PatientStop> = {}): PatientStop => ({ code: 'mismatch', number: '00123', different: ['sex'], notComparable: [], recheck: false, sentAfter: false, ...o })

  it('照らしの符号だけを覚え、項目の名前のほかは本文から取らない', () => {
    expect(patientStopOf('receipt-patient-identity-mismatch', { differentItems: ['sex', 3], receiptNameKana: STRANGER }, '00123', false)).toEqual(stop())
    expect(patientStopOf('encounter-not-billable', { differentItems: ['sex'] }, '00123', false)).toBeNull()
  })

  it.each([
    ['accepted', false, false, true],
    ['accepted', true, false, false],
    ['accepted', true, true, true],
    ['partial', false, false, true],
    ['unknown', false, false, false],
    ['rejected', false, true, false],
    ['not_submitted', false, false, false],
  ] as const)('台帳が %s（確かめ直し %s・その後に送った %s）なら、理由を捨てるのは %s', (status, recheck, sentAfter, dropped) => {
    expect(arrivedAfter(stop({ recheck, sentAfter }), status)).toBe(dropped)
  })

  it('知らない項目は、別の項目の名前にせず「不明な項目」と出す', () => {
    expect(itemsText(stop({ different: ['birthDate', 'kanjiName'], notComparable: ['nameKana'] }))).toBe('違う項目：生年月日、不明な項目（kanjiName）。比べられない項目：氏名カナ')
  })
})
