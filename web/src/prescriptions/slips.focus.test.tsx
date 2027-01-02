// 処方箋の画面と一覧で、押したボタンが画面から消えた後のフォーカスの行き先（docs/specs/prescription-slips.md 17.14 の表。UI-7-6）。
// 枠（Workspace）ごと動かして、操作の後に document.activeElement が body でなく、表の先にあることを確かめる（値はすべて架空）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { PrescriptionPanel } from './PrescriptionPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const clerk = { staffId: 'c-1', displayName: '試験 事務子' }
const person = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01' }
const detail = {
  ...person, age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerk },
  postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: clerk, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
}
const statusLabels = { accepted: '受付済み', pre_examined: '予診済み', in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち', settled: '会計済み', cancelled: '取消' }
const preview = {
  patient: { patientNumber: '12340', name: person.name, birthDateText: '架空の和暦', ageText: '満46歳', sex: 'male', relationship: null },
  insurance: { main: null, publicExpenses: [] },
  facility: { name: '架空内科クリニック', address: '架空県架空市1-1', phone: null, prefectureCode: '13', scoreTableCode: '1', institutionCode: '0000000' },
  prescriber: { name: doctor.displayName, signatureMode: 'seal' },
  slipDate: '2026-12-15', slipDateText: '令和8年12月15日',
  pages: [{ pageNumber: 1, pageCount: 1, lines: [{ lineNo: 1, drugName: '架空甲薬錠', quantityLabel: '1日分量', quantityText: '3錠', directionsText: '1日3回', noteText: null }] }],
  remarks: [], reissue: null,
}
const slipOf = (n: number) => ({
  slipId: `slip-${n}`, issueNumber: n, slipLabel: `3F9A21C0-${n}`, versionNumber: 1, isCurrentVersion: true, status: n === 2 ? 'current' : 'replaced', issuedAt: '2026-12-15T01:20:00Z', issuedBy: clerk,
  reissueCause: null, reissueReason: null, slipDate: '2026-12-15', handover: null, settlement: null, insuranceChangedSincePrint: false,
})
// 発行済みの紙があるので、次は第3回の再発行（6.6）
const reissue3 = { cause: null, headline: '再発行（第3回）', remark: '再発行（第3回）。同じ処方の、この紙より前に発行した処方箋は使用しないでください。' }
const rx = (over: object = {}) => ({
  prescriptionId: 'rx-1', versionId: 'v-1', versionNumber: 1, state: 'current', correctionInProgress: null, slipStatus: 'printed', printable: true, blockers: [], preview: { ...preview, reissue: reissue3 },
  previewDigest: 'a'.repeat(64), usePeriodElapsed: false, usePeriodLastDate: '2026-12-18', firstSlipAfterServiceDate: false, insuranceOutOfPeriod: false,
  finalized: { finalizedAt: '2026-12-15T00:40:00Z', finalizedBy: doctor }, outdatedBy: null, slips: [slipOf(1), slipOf(2)], settlementRequired: false, newVersionPending: false, slipWaiver: null, ...over,
})
const row = {
  ...person, encounterId: 'e-1', status: 'examination_finished', statusSequence: 4, revert: null, lastManualRevert: null, manualRevertCount: 0, age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false,
  acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null },
  recordsAllVoided: false, prescriptionsAllCancelled: false, prescriptionSlipSettlementRequired: false, prescriptionSlipReissueRequired: false, appointmentId: null, labDueCount: 0, eligibility: 'verified', insuranceSelected: true,
}
const encounter = {
  encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return',
  status: 'examination_finished', statusSequence: 4, revert: null, manualRevertCount: 0, everExaminationFinished: true, openWork: [], insuranceSelection: null, eligibilityChecks: [], eligibility: 'none',
}
const attentionItem = {
  ...person, prescriptionId: 'rx-1', encounterId: 'e-1', serviceDate: '2026-12-15', settlementRequired: true, newVersionPending: false, outdatedAt: '2026-12-15T01:05:00Z',
  slips: [{ slipId: 'slip-1', slipLabel: '3F9A21C0-1', issueNumber: 1, issuedAt: '2026-12-15T01:20:00Z', handover: 'recorded' }],
}
const historyOf = (prescriptionIds: string[]) => ({
  patientId: 'p-1',
  encounters: prescriptionIds.map((prescriptionId) => ({
    encounterId: 'e-1', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', departmentName: '内科', attendingPhysician: doctor,
    prescriptions: [{
      prescriptionId, versionNumber: 1, state: 'current', dispensing: 'outside', slipCount: 1, settlementRequired: false, newVersionPending: false,
      lastSlip: { issueNumber: 2, slipLabel: '3F9A21C0-2', issuedAt: '2026-12-15T01:20:00Z', slipDate: '2026-12-15', status: 'current', handover: 'not-recorded' },
    }],
  })),
  truncated: false,
})

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
type Reply = () => Response | Promise<Response>
type Fake = { slips: Reply; history: Reply; issue: Reply }

function show(over: Partial<Fake> = {}) {
  const server: Fake = {
    slips: () => json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-15', serviceDateIsToday: true, insurance: { state: 'ok' }, facilityProfile: 'ok', prescriptions: [rx()] }),
    history: () => json(historyOf(['rx-1', 'rx-2'])),
    issue: () => json({}, 500),
    ...over,
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = new URL(String(input), 'http://localhost').pathname
      if (init?.method === 'POST') return path === '/api/prescriptions/rx-1/slips' ? server.issue() : new Response('', { status: 404 })
      const copy = /^\/api\/prescription-slips\/(slip-\d)$/.exec(path)
      if (copy !== null) return json({ slipId: copy[1], prescriptionId: 'rx-1', patientId: 'p-1', encounterId: 'e-1', document: { schema: 1, formEdition: '2026-06-01', slipLabel: `3F9A21C0-${copy[1].slice(-1)}`, issueNumber: 1, ...preview } })
      switch (path) {
        case '/api/patients/correction-reviews/count':
          return json({ count: 0 })
        case '/api/reception/status-labels':
          return json({ statusLabels, statusLabelsSource: 'default' })
        case '/api/encounters':
          return json({ serviceDate: '2026-12-15', serverNow: '2026-12-15T01:42:00Z', listVersion: 'v1', statusLabels, statusLabelsSource: 'default', viewerStaffId: 'c-1', items: [row] })
        case '/api/encounters/refresh':
          return json({ changed: false, listVersion: 'v1', serverNow: '2026-12-15T01:43:00Z' })
        case '/api/prescription-slips/attention/count':
          return json({ count: 1 })
        case '/api/prescription-slips/attention':
          return json({ items: [attentionItem] })
        case '/api/encounters/e-1/prescription-slips':
          return server.slips()
        case '/api/encounters/e-1':
          return json(encounter)
        case '/api/patients/p-1/prescription-slips':
          return server.history()
        case '/api/patients/p-1':
          return json(detail)
        default:
          return new Response('', { status: 404 })
      }
    }),
  )
  const session: Session = {
    userId: 'dev-x', displayName: clerk.displayName, roles: ['clerk'], idleTimeoutSeconds: 300, environment: null,
    permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'insurance.record.view', 'prescription.print', 'prescription.print.view'],
  }
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const main = () => screen.getByRole('main')
/** キーボードで押したときと同じく、押すボタンにフォーカスを置いてから押す。 */
function press(button: HTMLElement) {
  button.focus()
  expect(document.activeElement).toBe(button)
  fireEvent.click(button)
}
const heading = (name: string) => within(main()).findByRole('heading', { name })
const focused = (el: () => HTMLElement) => waitFor(() => expect(document.activeElement).toBe(el()))

async function openFromReception() {
  press(await within(nav()).findByRole('button', { name: '受付一覧' }))
  const target = (await within(main()).findAllByRole('row')).find((r) => r.textContent?.includes('0012340'))
  if (target === undefined) throw new Error('受付の行がない')
  fireEvent.click(target)
  press(await within(main()).findByRole('button', { name: '処方箋を印刷する' }))
  await heading('処方箋')
  await waitFor(() => expect(document.activeElement?.textContent).toBe('再発行する'))
}

/** 対応待ちの一覧（左の列から）を開き、行の処方箋の画面へ進む。 */
async function openFromAttention() {
  press(await within(nav()).findByRole('button', { name: /処方箋の対応待ち/ }))
  const target = (await within(main()).findAllByRole('row')).find((r) => r.textContent?.includes('0012340'))
  if (target === undefined) throw new Error('対応待ちの行がない')
  fireEvent.click(target)
  press(within(main()).getByRole('button', { name: '処方箋の画面を開く' }))
  await heading('処方箋')
  await waitFor(() => expect(document.activeElement?.textContent).toBe('再発行する'))
}

async function openFromHistory() {
  await openFromReception()
  press(within(nav()).getByRole('button', { name: 'この患者の処方箋' }))
  await within(main()).findAllByRole('row')
  press(within(main()).getByRole('button', { name: '処方箋の画面を開く' }))
  await heading('処方箋')
  await waitFor(() => expect(document.activeElement?.textContent).toBe('再発行する'))
}

beforeEach(() => {
  const area = document.createElement('div')
  area.id = 'slip-print'
  document.body.append(area)
  vi.stubGlobal('print', vi.fn())
})
afterEach(() => {
  cleanup()
  document.getElementById('slip-print')?.remove()
  vi.unstubAllGlobals()
})

describe('REQ-511 #996 UI-7-6：押したボタンが消えた後のフォーカス（17.14 の表。PR #1082 の画面の確認の M1）', () => {
  it.each([
    ['印刷の前の見本に戻る', {}],
    ['控えを閉じる', { state: 'cancelled', printable: false, previewDigest: null, blockers: [{ code: 'prescription-cancelled', lineNo: null }] }],
  ])('控えの［%s］：開いた紙（2枚のうち第1回）の行の［控えを見る］に戻る', async (name, over) => {
    show({ slips: () => json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-15', serviceDateIsToday: true, insurance: { state: 'ok' }, facilityProfile: 'ok', prescriptions: [rx(over)] }) })
    press(await within(nav()).findByRole('button', { name: '受付一覧' }))
    const target = (await within(main()).findAllByRole('row')).find((r) => r.textContent?.includes('0012340'))
    if (target === undefined) throw new Error('受付の行がない')
    fireEvent.click(target)
    press(await within(main()).findByRole('button', { name: '処方箋を印刷する' }))
    const opener = () => {
      const li = document.querySelector<HTMLElement>('[data-slip-id="slip-1"]')
      if (li === null) throw new Error('第1回の紙の行がない')
      return within(li).getByRole('button', { name: '控えを見る' })
    }
    await waitFor(opener)
    press(opener())
    await within(main()).findByText(/控え（印刷用ではありません）/)
    press(within(main()).getByRole('button', { name }))
    await focused(opener)
    expect(screen.queryByText(/控え（印刷用ではありません）/)).toBeNull()
  })

  it.each([
    ['別の画面（患者の基本情報）', '基本情報'],
    ['受付一覧', '受付一覧'],
  ])('遅れて届いた発行の知らせの［この知らせを閉じる］：今出ている画面（%s）の見出しに移る', async (_, item) => {
    let release: (r: Response) => void = () => undefined
    show({ issue: () => new Promise<Response>((resolve) => (release = resolve)) })
    await openFromReception()
    // 再発行の窓を開いて送り、応答を待つ間に窓を閉じて別の画面へ移る
    press(within(main()).getByRole('button', { name: '再発行する' }))
    const dialog = await screen.findByRole('dialog', { name: '処方箋を再発行する' })
    await within(dialog).findAllByText(/令和8年12月15日/)
    fireEvent.click(within(dialog).getAllByRole('radio')[0])
    fireEvent.click(within(dialog).getByRole('button', { name: '再発行する' }))
    await within(dialog).findByText(/発行しています…/)
    fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    press(within(nav()).getByRole('button', { name: item }))
    await waitFor(() => expect(within(main()).queryByRole('heading', { name: '処方箋' })).toBeNull())
    await act(async () => release(json({ type: 'urn:zero:problem:commit-outcome-unknown', title: 'x', status: 503 }, 503)))

    press(await within(main()).findByRole('button', { name: 'この知らせを閉じる' }))
    await focused(() => within(main()).getAllByRole('heading')[0])
    expect(screen.queryByRole('button', { name: 'この知らせを閉じる' })).toBeNull()
  })

  it('受付一覧の見出しの［処方箋の対応：N件］：対応待ちの見出しに移る。行が届いても、患者の行は選ばない', async () => {
    show()
    press(await within(nav()).findByRole('button', { name: '受付一覧' }))
    press(await within(main()).findByRole('button', { name: '処方箋の対応：1件（前の日を含む）' }))
    await within(main()).findByText(/行を選んでいません。/)
    expect(document.activeElement).toBe(await heading('処方箋の対応待ち'))
  })

  it('［処方箋の対応待ちに戻る］：対応待ちの見出しに移る。行が届いても、患者の行は選ばない', async () => {
    show()
    await openFromAttention()
    press(within(main()).getByRole('button', { name: '処方箋の対応待ちに戻る' }))
    await within(main()).findByText(/行を選んでいません。/)
    expect(document.activeElement).toBe(await heading('処方箋の対応待ち'))
  })

  it('［この患者の処方箋に戻る］：読み込みの間は見出し、行が届いたら選んである先頭の行に移り、↑↓ で選べる', async () => {
    let history: Reply = () => json(historyOf(['rx-1', 'rx-2']))
    show({ history: () => history() })
    await openFromHistory()
    let release: (r: Response) => void = () => undefined
    history = () => new Promise<Response>((resolve) => (release = resolve))
    press(within(main()).getByRole('button', { name: 'この患者の処方箋に戻る' }))
    const title = await heading('この患者の処方箋')
    expect(document.activeElement).toBe(title)
    await act(async () => release(json(historyOf(['rx-1', 'rx-2']))))
    const rows = () => within(main()).getAllByRole('row').filter((r) => r.dataset.rowKey !== undefined)
    await focused(() => rows()[0])
    expect(rows()[0].textContent).toContain('選択中')
    fireEvent.keyDown(rows()[0], { key: 'ArrowDown' })
    expect(document.activeElement).toBe(rows()[1])
  })

  it('［この患者の処方箋に戻る］：行がなければ見出しのまま', async () => {
    let ids = ['rx-1']
    show({ history: () => json(historyOf(ids)) })
    await openFromHistory()
    ids = []
    press(within(main()).getByRole('button', { name: 'この患者の処方箋に戻る' }))
    await within(main()).findByText('この患者に、処方箋を刷る処方はありません。')
    expect(document.activeElement).toBe(await heading('この患者の処方箋'))
  })

  it('［この患者の処方箋に戻る］：行を待つ間に職員がほかのボタンへ移っていたら、行が届いてもフォーカスを奪わない', async () => {
    let history: Reply = () => json(historyOf(['rx-1']))
    show({ history: () => history() })
    await openFromHistory()
    let release: (r: Response) => void = () => undefined
    history = () => new Promise<Response>((resolve) => (release = resolve))
    press(within(main()).getByRole('button', { name: 'この患者の処方箋に戻る' }))
    await heading('この患者の処方箋')
    const elsewhere = within(nav()).getByRole('button', { name: '受付一覧' })
    elsewhere.focus()
    await act(async () => release(json(historyOf(['rx-1']))))
    await within(main()).findByRole('button', { name: '処方箋の画面を開く' })
    expect(document.activeElement).toBe(elsewhere)
  })

  it.each([
    ['処方箋の対応待ち', /処方箋の対応待ち/],
    ['この患者の処方箋', 'この患者の処方箋'],
  ])('左の列の［%s］から開いたときは、押した項目に残る', async (title, name) => {
    show()
    await openFromReception()
    const item = within(nav()).getByRole('button', { name })
    press(item)
    await heading(title)
    await within(main()).findByRole('button', { name: '処方箋の画面を開く' })
    expect(document.activeElement).toBe(item)
  })
})

describe('REQ-511 #996 VD-5-14：診察画面の［処方箋を印刷する］（PR #1082 の画面の確認の M2）', () => {
  it('確定した院外処方の［処方箋を印刷する］は共通部品の Button（通常）で、押すとその処方の処方箋の画面を開く', async () => {
    const finalized = { prescriptionId: 'rx-1', versionId: 'v-1', versionNumber: 1, finalizedBy: doctor, finalizedAt: '2026-12-15T00:40:00Z', author: doctor, copiedFrom: null, dispensing: 'outside', lines: [], acknowledgedNoteLines: [] }
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) =>
      String(input).includes('/api/encounters/e-1/prescriptions') ? json({ encounterId: 'e-1', patientId: 'p-1', finalized: [finalized], myDrafts: [], otherDrafts: [] }) : new Response('', { status: 404 })))
    const open = vi.fn()
    render(
      <PrescriptionPanel
        encounterId="e-1" patient={detail as never} encounter={{ encounterId: 'e-1', patientId: 'p-1', status: 'examination_finished', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: { staffId: 's-1', displayName: '架空 一郎' } } as never} allergyText="" onRereadAllergy={() => undefined}
        onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} onOpenSlips={open}
      />,
    )
    const button = await screen.findByRole('button', { name: '処方箋を印刷する' })
    expect(button.className).toMatch(/button/)
    expect(button.className).toMatch(/normal/)
    fireEvent.click(button)
    expect(open).toHaveBeenCalledWith('rx-1')
  })
})
