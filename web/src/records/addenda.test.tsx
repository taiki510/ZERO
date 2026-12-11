// 確定した記録への追記の画面（#548。docs/specs/record-addenda.md 9節の AD-1〜AD-6）を、偽のAPIで確かめる。架空の患者だけを使う。
// 画面X（診察画面）の元の記録のカードの下に、追記が入れ子で出ること（REQ-322 の2）と、追記の要求が開いた受付・患者・カードの版で送られること（AD-1）を見る。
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

type State = { finalized: Record<string, unknown>[]; myDrafts: Record<string, unknown>[]; otherDrafts?: Record<string, unknown>[] }

function fakeServer(state: State) {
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
        return json({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: state.finalized, myDrafts: state.myDrafts, otherDrafts: state.otherDrafts ?? [] })
      if (url === '/api/records/r-1/addenda' && method === 'POST') {
        state.myDrafts = [
          {
            recordId: 'a-1', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: '2026-12-05T02:00:00Z', clinicalAtOutsideServiceDate: false,
            lastDraftedAt: '2026-12-05T02:00:00Z', subjective: '', objective: '', assessment: '', plan: '', baseVersionId: null, correctionReason: null, rewriteOf: null,
            addendumOf: { recordId: 'r-1', versionNumber: 1 },
          },
        ]
        return json({ recordId: 'a-1', revision: 1 }, 201)
      }
      if (url === '/api/records/a-1/draft' && method === 'PUT') return json({ revision: 2, lastDraftedAt: '2026-12-05T02:01:00Z', clinicalAtOutsideServiceDate: false })
      if (url === '/api/records/a-1/finalize' && method === 'POST') {
        state.myDrafts = []
        state.finalized = state.finalized.map((v) => (v.recordId === 'r-1' ? { ...v, addenda: [addendum('a-1', String(body?.requestId ?? ''), '電話で聞いた追加の情報')] } : v))
        return json({ recordId: 'a-1', versionId: 'av-1', versionNumber: 1, finalizedAt: '2026-12-05T02:02:00Z', encounterStatus: 'examination_finished' })
      }
      if (/^\/api\/patients\/p-1/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const doctor2 = { staffId: 'd-2', displayName: '架空 二郎' }

function addendum(recordId: string, _request: string, subjective: string, extra: Record<string, unknown> = {}) {
  return {
    recordId,
    status: 'finalized',
    versionId: `${recordId}-v1`,
    versionNumber: 1,
    author: doctor2,
    finalizedAt: '2026-12-05T02:02:00Z',
    finalizedBy: doctor2,
    addendumOfVersionNumber: 1,
    clinicalAt: '2026-12-05T02:00:00Z',
    subjective,
    objective: '',
    assessment: '',
    plan: '',
    voiding: null,
    ...extra,
  }
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view'],
  idleTimeoutSeconds: 600,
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

describe('画面X：元の記録の下に追記が出る（REQ-322 の2、AD-3・AD-4）', () => {
  it('REQ-322-2：追記は元の記録のカードの中に「追記あり（N件）」と書いた職員つきで出て、取消した追記は既定で畳む。元を後で訂正したら、追記が指す版を出す', async () => {
    fakeServer({
      finalized: [
        version('r-1', 'v-2', '訂正した訴え', {
          versionNumber: 2,
          addenda: [
            addendum('a-1', '', '電話で聞いた追加の情報'),
            addendum('a-2', '', '取消した追記の本文', { voiding: { voidedBy: doctor2, voidedAt: '2026-12-05T03:00:00Z', reason: '架空の理由：別の記録への追記' } }),
          ],
        }),
      ],
      myDrafts: [],
    })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    const section = within(card).getByRole('region', { name: '記録1の追記' })
    expect(section.textContent).toContain('追記あり（1件）')
    expect(section.textContent).toContain('電話で聞いた追加の情報')
    expect(section.textContent).toContain('書いた職員：架空 二郎')
    expect(section.textContent).toContain('第1版に対して書いた追記です（今は第2版）') // AD-4
    expect(section.textContent).toContain('取消した追記（1件）')
    expect(within(section).getByText('取消した追記（1件）').closest('details')!.open).toBe(false) // 既定で畳む
    // 追記は独立の記録として並ばない（記録2 がない）
    expect(screen.queryByRole('heading', { name: /記録2/ })).toBeNull()
  })
})

describe('画面X：追記を書く（REQ-322 の1、AD-1・AD-2・AD-6、HZ-101）', () => {
  it('HZ-101：［追記する］は、開いた受付・患者とカードの版で送る。下書きは元のカードの中に、元の記録・版と患者を見出しに出し、保存は日時を送らない', async () => {
    const calls = fakeServer({ finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [] })], myDrafts: [] })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    fireEvent.click(within(card).getByRole('button', { name: '追記する' }))
    const draftHeading = await within(card).findByRole('heading', { name: '追記（下書き）：記録1 第1版への追記' })
    const create = calls.find((c) => c.method === 'POST' && c.url === '/api/records/r-1/addenda')!
    expect(create.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', baseVersionId: 'v-1' })
    expect(typeof create.body?.requestId).toBe('string')

    const editor = draftHeading.closest('article')!
    expect(editor.textContent).toContain('架空　太郎') // AD-2：開いている患者
    expect(editor.textContent).toContain('会計に関わる内容（行った検査・処方など）は、追記ではなく指示で入れてください') // AD-6
    expect(within(editor).queryByLabelText(/A（評価）/)).toBeNull() // A・P は既定で畳む
    // 主の記録の欄（この受付の新しい記録）には、追記の下書きが入らない
    expect(screen.queryByRole('heading', { name: /記録（下書き）/ })).toBeNull()

    fireEvent.change(within(editor).getByLabelText(/S（患者の訴え）/), { target: { value: '電話で聞いた追加の情報' } })
    fireEvent.click(within(editor).getByRole('button', { name: '確定へ進む' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を確定する' })
    const save = calls.find((c) => c.method === 'PUT' && c.url === '/api/records/a-1/draft')!
    expect(save.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 1, subjective: '電話で聞いた追加の情報' })
    expect(save.body).not.toHaveProperty('clinicalAt') // 追記の日時は作成の時刻のまま
    expect(dialog.textContent).toContain('記録1 第1版への追記')
    expect(dialog.textContent).toContain('架空　太郎')

    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    await within(card).findByText('追記あり（1件）')
    const fin = calls.find((c) => c.method === 'POST' && c.url === '/api/records/a-1/finalize')!
    expect(fin.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 2 })
    expect(card.textContent).toContain('電話で聞いた追加の情報')
  })
})

describe('画面X：有効な追記がある記録の取消（HZ-108、AD-5）', () => {
  it('HZ-108：有効な追記（確定・他の医師の下書き）がある記録の［取消にする］は、確かめを開かずに、追記の書き手と状態を出す', async () => {
    const calls = fakeServer({
      finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [addendum('a-1', '', '電話で聞いた追加の情報')] })],
      myDrafts: [],
      otherDrafts: [{ recordId: 'a-2', author: doctor2, addendumOfRecordId: 'r-1' }],
    })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    expect(card.textContent).toContain('他の医師（架空 二郎）が、この記録に追記を書いています（確定前）')
    fireEvent.click(within(card).getByRole('button', { name: '取消にする' }))
    expect(await screen.findByText(/この記録には有効な追記が2件あります（架空 二郎（確定）、架空 二郎（下書き））/)).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '記録を取消にする' })).toBeNull()
    expect(calls.some((c) => c.url === '/api/records/r-1/void')).toBe(false)
  })
})
