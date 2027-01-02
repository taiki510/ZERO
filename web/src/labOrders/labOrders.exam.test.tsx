// 診察画面（画面X）と検査の面の関係（#532、docs/specs/lab-orders-ui.md 2.1・4.8節）を、偽のAPIで確かめる。架空の患者だけを使う。
// 検査の下書きの行は記録の確定の応答に頼らず検査の一覧から出す。処方と検査の両方の下書きがあっても、検査の下書きの残りに気づける。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const other = { staffId: 'd-2', displayName: '架空 二郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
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
const acceptedAt = '2026-12-04T00:02:00Z'
const row = {
  encounterId: 'e-1',
  status: 'in_examination',
  ...taro,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  acceptedAt,
  department: { id: 'dep-1', code: '01', name: '内科' },
  attendingPhysician: doctor,
  visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  labDueCount: 1,
}

const labList = (over: Record<string, unknown> = {}) => ({ encounterId: 'e-1', patientId: 'p-1', finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], due: [], ...over })
const labFinalized = {
  labOrderId: 'lo-9',
  versionId: 'lv-9',
  versionNumber: 1,
  author: doctor,
  finalizedAt: '2026-12-04T01:40:00Z',
  timing: 'next_visit',
  scheduledOn: null,
  destination: 'outside',
  items: [{ itemNo: 1, releaseId: 'rel-1', code: 'ZL0001', name: 'HbA1c', source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' }],
  progress: 'Ordered',
  authoredByMe: true,
}

type Server = { labLists: (() => unknown)[]; rxDrafts?: number; recordFinalize?: () => Response }

function fakeServer(server: Server) {
  const calls: { method: string; url: string }[] = []
  let labIndex = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ method, url })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T01:42:00Z', items: [row] })
      if (url === '/api/encounters/e-1')
        return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-04', acceptedAt, department: row.department, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      if (url === '/api/encounters/e-1/records' && method === 'GET')
        return json({
          encounterId: 'e-1',
          patientId: 'p-1',
          finalizedVersions: [],
          myDrafts: [{ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 2, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-04T01:30:00Z', subjective: '咳', objective: '', assessment: '', plan: '' }],
          otherDrafts: [],
        })
      if (url === '/api/records/r-1/finalize') return server.recordFinalize?.() ?? problem(500, 'x')
      if (url === '/api/encounters/e-1/prescriptions')
        return json({
          encounterId: 'e-1',
          patientId: 'p-1',
          finalized: [],
          myDrafts: Array.from({ length: server.rxDrafts ?? 0 }, (_, i) => ({ prescriptionId: `rx-${i}`, versionNumber: 1, revision: 1, lastDraftedAt: acceptedAt, copiedFrom: null, dispensing: 'outside', complete: false, lines: [], review: [] })),
          otherDrafts: [],
        })
      if (url === '/api/encounters/e-1/lab-orders') {
        const next = server.labLists[Math.min(labIndex, server.labLists.length - 1)]
        labIndex += 1
        return json(next())
      }
      if (url === '/api/lab-sets') return json({ sets: [] })
      if (url.startsWith('/api/order-masters/lab-tests')) return json({ items: [] })
      if (/^\/api\/patients\/p-1/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openExam() {
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空　太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
}

// 今日の受付の画面を確かめるので、時計を受付の日に合わせる（前の日の受付には「本日」と書かない。#1071）。待ちは実時間のまま
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-04T01:42:00Z') })
})
afterEach(() => {
  vi.useRealTimers()
  cleanup()
  vi.unstubAllGlobals()
})

/**
 * 記録の確定の操作（確定の帯の［内容を確かめて確定する］）。#666 で記録の面と指示の面を同時に出すようにしたので、
 * 指示の面（処方・検査）の下書きのカードにある同じ名前のボタンと分ける。
 */
const recordFinalizeButton = () => {
  const found = screen.getAllByRole('button', { name: '内容を確かめて確定する' }).filter((b) => b.closest('[aria-label="今回の指示"]') === null)
  expect(found).toHaveLength(1)
  return found[0]!
}

describe('画面X の検査のタブと記録の確定（lab-orders-ui.md 2.1・4.8節。REQ-410）', () => {
  it('2.1・4.8：タブの名前に下書き・確定・本日の数を出し、処方と検査の両方の下書きがあると、記録の確定を押せず、両方の数を1つの文にまとめた理由と、最初に下書きのある面を開くボタンを1つ出す（PR #779 の画面の再確認の必須1：帯の高さを変えない。文とボタンは lab-orders-and-nutrition-requests.md 14.6。#752）', async () => {
    fakeServer({ rxDrafts: 1, labLists: [() => labList({ otherDrafts: [{ labOrderId: 'lo-3', author: other }], due: [{ ...labFinalized, labOrderId: 'lo-1', versionId: 'lv-1', orderEncounterId: 'e-old', orderedOn: '2026-11-06' }] })] })
    await openExam()
    // 他の医師の下書きがあることは、検査のタブの名前で出す（帯の理由の文には書き手を入れない）
    expect(await screen.findByRole('tab', { name: '検査（下書き 1（うち他の医師 1）・確定 0・本日 1）' })).toBeTruthy()
    expect(recordFinalizeButton().hasAttribute('disabled')).toBe(true)
    // 確定の帯は、記録の確定のボタンから辿る。処方のタブが開いていて、処方の下書きの札にも［下書きを保存する］があるので、その文字では帯を1つに選べない
    const bar = recordFinalizeButton().closest('footer')!
    expect(bar).not.toBeNull()
    expect(within(bar).getByText('先に、処方 1・検査 1 の下書きを確定か破棄してください')).toBeTruthy()
    // 理由の文は1つだけ（処方・検査で2行に分けない）
    expect(within(bar).getAllByText(/下書き.*を確定か破棄してください/)).toHaveLength(1)
    // 面を開くボタンは1つだけ。処方 → 検査 → 依頼の順で、最初に下書きのある面を開く
    expect(within(bar).getAllByRole('button', { name: /の面を開く$/ }).map((b) => b.textContent)).toEqual(['処方の面を開く'])
    fireEvent.click(screen.getByRole('tab', { name: /^検査(（|$)/ }))
    fireEvent.click(within(bar).getByRole('button', { name: '処方の面を開く' }))
    expect(screen.getByRole('tab', { name: /^処方(（|$)/ }).getAttribute('aria-selected')).toBe('true')
  })

  it('検査だけに下書きがあるときは、［検査の面を開く］で検査の面が開く（lab-orders-and-nutrition-requests.md 14.6。#752）', async () => {
    fakeServer({ labLists: [() => labList({ otherDrafts: [{ labOrderId: 'lo-3', author: other }] })] })
    await openExam()
    expect(await screen.findByText('先に、検査 1 の下書きを確定か破棄してください')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '検査の面を開く' }))
    expect(screen.getByRole('tab', { name: /^検査(（|$)/ }).getAttribute('aria-selected')).toBe('true')
  })

  it('4.8：記録の確定で 409 open-order-drafts を受けたら検査の一覧を読み直し、残っている検査の下書きの行を出す', async () => {
    fakeServer({
      labLists: [() => labList(), () => labList({ otherDrafts: [{ labOrderId: 'lo-3', author: other }] })],
      recordFinalize: () => problem(409, 'open-order-drafts', { count: 1 }),
    })
    await openExam()
    await screen.findByRole('tab', { name: '検査（下書き 0・確定 0）' })
    fireEvent.click(recordFinalizeButton())
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(dialog.textContent).toContain('この受付の検査の指示：なし。記録を確定すると、この受付に検査の指示を足せなくなります。')
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    expect(await screen.findByText('先に、検査 1 の下書きを確定か破棄してください')).toBeTruthy()
    expect(screen.getByRole('tab', { name: '検査（下書き 1（うち他の医師 1）・確定 0）' })).toBeTruthy()
    expect(recordFinalizeButton().hasAttribute('disabled')).toBe(true)
  })

  it('4.8：画面X2 に、この受付の確定した検査の指示の数と検査の日の種類を出す', async () => {
    fakeServer({ labLists: [() => labList({ finalized: [labFinalized] })] })
    await openExam()
    await screen.findByRole('tab', { name: '検査（下書き 0・確定 1）' })
    fireEvent.click(recordFinalizeButton())
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    await act(async () => undefined)
    expect(dialog.textContent).toContain('この受付の検査の指示：確定 1 件（次回の受診時 1）。記録を確定すると、この受付に検査の指示を足せなくなります。')
  })
})
