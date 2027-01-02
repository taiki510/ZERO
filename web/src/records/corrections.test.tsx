// 記録の訂正・取消・書き直し・版の画面（#422。docs/specs/record-corrections.md 16節）を、偽のAPIで確かめる。架空の患者だけを使う。
// 臨床安全の推奨（PR #445）：取消した記録の4欄を既定で畳む（RC-5、HZ-121）。取消は書き直しではないと知らせる（HZ-118）。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const acceptedAt = '2026-12-04T00:02:00Z'
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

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

const row = {
  encounterId: 'e-1',
  status: 'examination_finished',
  patientId: 'p-1',
  patientNumber: taro.patientNumber,
  name: taro.name,
  nameKana: taro.nameKana,
  birthDate: taro.birthDate,
  age: 46,
  sex: 'male',
  hasSameKana: false,
  hasActiveIdentityLink: false,
  acceptedAt,
  department: { id: 'dep-1', code: '01', name: '内科' },
  attendingPhysician: doctor,
  visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
}

const version = (recordId: string, versionId: string, subjective: string, extra: Record<string, unknown> = {}) => ({
  recordId,
  versionId,
  versionNumber: 1,
  author: doctor,
  finalizedAt: '2026-12-04T01:40:00Z',
  finalizedBy: doctor,
  clinicalAt: acceptedAt,
  lastDraftedAt: '2026-12-04T01:31:00Z',
  subjective,
  objective: '架空の所見',
  assessment: '架空の評価',
  plan: '架空の計画',
  voiding: null,
  rewriteOf: null,
  ...extra,
})

type Call = { method: string; url: string; body: Record<string, unknown> | null }

function fakeServer(state: { finalized: Record<string, unknown>[]; myDrafts: Record<string, unknown>[] }) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ method, url, body })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T01:42:00Z', items: [row] })
      if (url === '/api/encounters/e-1')
        return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-04', acceptedAt, department: row.department, attendingPhysician: doctor, visitKind: 'return', status: 'examination_finished' })
      if (url === '/api/encounters/e-1/records' && method === 'GET')
        return json({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: state.finalized, myDrafts: state.myDrafts, otherDrafts: [] })
      if (url === '/api/records/r-1/void') {
        state.finalized = state.finalized.map((v) => (v.recordId === 'r-1' ? { ...v, voiding: { voidedBy: doctor, voidedAt: '2026-12-04T01:50:00Z', reason: String(body?.reason) } } : v))
        return json({ recordId: 'r-1', voidedAt: '2026-12-04T01:50:00Z', encounterStatus: 'examination_finished', encounterRecordsAllVoided: true })
      }
      if (url === '/api/records/r-1/corrections') {
        state.myDrafts = [
          {
            recordId: 'r-1', versionNumber: 2, attemptNumber: 1, revision: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-04T01:45:00Z',
            subjective: '確定した訴え', objective: '架空の所見', assessment: '架空の評価', plan: '架空の計画', baseVersionId: 'v-1', correctionReason: null, rewriteOf: null,
          },
        ]
        return json({ recordId: 'r-1', versionNumber: 2, attemptNumber: 1, revision: 1 }, 201)
      }
      if (url === '/api/records/rewrite-sources?encounterId=e-1')
        return json({
          encounterId: 'e-1',
          patientId: 'p-1',
          items: [{ recordId: 'r-9', patient: { patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05' }, clinicalAt: acceptedAt, voidedAt: '2026-12-04T01:20:00Z', reason: '架空の理由：取り違え' }],
        })
      if (url === '/api/records/r-1/draft' && method === 'PUT') return json({ revision: 2, lastDraftedAt: '2026-12-04T01:46:00Z', clinicalAtOutsideServiceDate: false })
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
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openExam() {
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空　太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: /診察　対象/ })
  await act(async () => {})
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('画面X：取消した記録（REQ-323 の2、RC-5、HZ-121）', () => {
  it('HZ-121：取消した記録の4欄は既定で畳み、見出しに取消・職員・理由を出す。［取消した内容を開く］で帯と一緒に開く', async () => {
    fakeServer({
      finalized: [version('r-1', 'v-1', '別の患者の診察の訴え', { voiding: { voidedBy: doctor, voidedAt: '2026-12-04T01:50:00Z', reason: '架空の理由：取り違え' } })],
      myDrafts: [],
    })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    expect(card.textContent).toContain('取消（取消：架空 一郎')
    expect(card.textContent).toContain('理由：架空の理由：取り違え')
    expect(card.textContent).not.toContain('別の患者の診察の訴え') // 既定で畳む
    expect(within(card).queryByRole('button', { name: '訂正する' })).toBeNull()
    expect(within(card).queryByRole('button', { name: '取消にする' })).toBeNull()
    expect(screen.getByText(/記録：すべて取消（この受付に有効な記録はありません）/)).toBeTruthy()

    fireEvent.click(within(card).getByRole('button', { name: '取消した内容を開く' }))
    expect(card.textContent).toContain('別の患者の診察の訴え')
    expect(card.textContent).toContain('取消した記録です。有効な記録ではありません')
  })
})

describe('画面C1：取消（REQ-323 の1、HZ-118）', () => {
  it('HZ-118：取消は書き直しではないことを理由の欄より上に出し、理由が空の間は押せない。カードの版と開いた受付・患者で送り、取消の後に「書き直しはまだ」と知らせる', async () => {
    const calls = fakeServer({ finalized: [version('r-1', 'v-1', '確定した訴え')], myDrafts: [] })
    await openExam()
    fireEvent.click(screen.getByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を取消にする' })
    // 最初のフォーカスは見出し（16.5、UI-5-4）。理由の欄に置くと、開いた直後に下へスクロールし、対象の患者が見えなくなる。
    expect(document.activeElement).toBe(within(dialog).getByRole('heading', { name: '記録を取消にする' }))
    expect(dialog.scrollTop).toBe(0)
    expect(dialog.textContent).toContain('取消は、正しい患者への書き直しではありません。')
    expect(dialog.textContent).toContain('確定した訴え') // 取消す版の全文
    const submit = within(dialog).getByRole('button', { name: '取消にする' }) as HTMLButtonElement
    expect(submit.disabled).toBe(true)
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '　' } }) // 全角の空白だけ
    expect(submit.disabled).toBe(true)
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由：別の患者の受付に書いた' } })
    fireEvent.click(submit)

    expect(await screen.findByText(/正しい患者への書き直しはまだです/)).toBeTruthy()
    const sent = calls.find((c) => c.url === '/api/records/r-1/void')!
    expect(sent.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'v-1', reason: '架空の理由：別の患者の受付に書いた' })
    expect(typeof sent.body?.requestId).toBe('string')
    // 取消の後、カードは畳んだ形になる
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    expect(card.textContent).toContain('取消（取消：')
    expect(card.textContent).not.toContain('確定した訴え')
  })
})

describe('段W1：書き直し（REQ-323 の4、16.7）', () => {
  it('REQ-323-4：記録がない受付では入口を確定の帯に出し（開いた直後に見える。4欄を押し下げない。V-02）、開いた段は4欄の上に出して一覧の1行目にフォーカスを置く（キーボードで選べる）。やめるとフォーカスは入口に戻る', async () => {
    fakeServer({ finalized: [], myDrafts: [] })
    await openExam()
    const entry = screen.getByRole('button', { name: '取消した記録を写して書き直す' })
    const s = screen.getByLabelText(/S（患者の訴え）/)
    // 入口は確定の帯（記録の面の外。面の中で4欄を押し下げない。PR #779 の動作確認の必須1）
    expect(entry.closest('footer')).not.toBeNull()
    expect(entry.closest('[aria-label="記録（SOAP）"]')).toBeNull()
    fireEvent.click(entry)
    const panel = await screen.findByRole('region', { name: /取消した記録から書き直す/ })
    expect(panel.compareDocumentPosition(s) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy() // 開いた段は4欄より前
    const first = await within(panel).findByRole('radio', { name: /患者ID 0012357/ })
    await vi.waitFor(() => expect(document.activeElement).toBe(first))
    fireEvent.click(within(panel).getByRole('button', { name: 'やめる' }))
    await vi.waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '取消した記録を写して書き直す' })))
  })
})

describe('画面X：訂正（REQ-321、16.4）', () => {
  it('REQ-321-3：［訂正する］はカードの版を元に訂正の下書きを作り、訂正の理由が空の間は確定できない。理由は下書きとして保存する', async () => {
    const calls = fakeServer({ finalized: [version('r-1', 'v-1', '確定した訴え')], myDrafts: [] })
    await openExam()
    fireEvent.click(screen.getByRole('button', { name: '訂正する' }))
    await screen.findByLabelText(/訂正の理由/)
    expect(calls.find((c) => c.url === '/api/records/r-1/corrections')?.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', baseVersionId: 'v-1' })
    expect(screen.getByText(/訂正の下書き（第2版。元：第1版）/)).toBeTruthy()
    const finalize = screen.getByRole('button', { name: '内容を確かめて訂正を確定する' }) as HTMLButtonElement
    expect(finalize.disabled).toBe(true)
    expect(screen.getByText('訂正の理由が空のため、確定できません')).toBeTruthy()

    fireEvent.change(screen.getByLabelText(/S（患者の訴え）/), { target: { value: '訂正した訴え' } })
    expect(screen.getByText(/S（患者の訴え）（変更あり）/)).toBeTruthy()
    fireEvent.change(screen.getByLabelText(/訂正の理由/), { target: { value: '架空の理由：数値の誤記' } })
    expect(finalize.disabled).toBe(false)
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/保存しました/)
    expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ correctionReason: '架空の理由：数値の誤記', subjective: '訂正した訴え', expectedRevision: 1 })
  })
})
