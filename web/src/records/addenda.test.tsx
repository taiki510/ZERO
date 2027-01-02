// 確定した記録への追記の画面（#548。docs/specs/record-addenda.md 9節の AD-1〜AD-6）を、偽のAPIで確かめる。架空の患者だけを使う。
// 画面X（診察画面）の元の記録のカードの下に、追記が入れ子で出ること（REQ-322 の2）と、追記の要求が開いた受付・患者・カードの版で送られること（AD-1）を見る。
// 画面H（過去の記録）では、受付の違う記録が何件も並ぶので、［追記する］・追記の取消がその行の記録・受付・版で送られることを見る（AD-1、HZ-101）。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Workspace } from '../shell/Workspace'
import { HistoryScreen } from './HistoryScreen'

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
      if (url === '/api/records/rewrite-sources?encounterId=e-1')
        return json({
          encounterId: 'e-1',
          patientId: 'p-1',
          items: [
            { recordId: 'r-8', patient: { patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05' }, clinicalAt: acceptedAt, voidedAt: '2026-12-04T01:20:00Z', reason: '架空の理由：取り違え', voidedAddendumCount: 2 },
            { recordId: 'r-9', patient: { patientNumber: '12364', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1970-03-03' }, clinicalAt: acceptedAt, voidedAt: '2026-12-04T01:10:00Z', reason: '架空の理由：取り違え', voidedAddendumCount: 0 },
          ],
        })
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
    expect(within(dialog).getByRole('region', { name: '確定する追記の内容' }).tabIndex).toBe(0) // UI-7-1：スクロールする中身に Tab で入れる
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
    expect(card.textContent).toContain('他の医師（架空 二郎）が、この記録に追記を書いているか、訂正しています（確定前）')
    fireEvent.click(within(card).getByRole('button', { name: '取消にする' }))
    expect(await screen.findByText(/この記録には有効な追記が2件あります（架空 二郎の確定した追記、架空 二郎の追記の下書き）。/)).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '記録を取消にする' })).toBeNull()
    expect(calls.some((c) => c.url === '/api/records/r-1/void')).toBe(false)
  })

  it('HZ-108：自分の追記の下書きは「あなたの追記の下書き」と出し、確かめを開かない', async () => {
    const calls = fakeServer({
      finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [] })],
      myDrafts: [
        {
          recordId: 'a-1', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: '2026-12-05T02:00:00Z', clinicalAtOutsideServiceDate: false,
          lastDraftedAt: '2026-12-05T02:00:00Z', subjective: '電話で聞いた追加の情報', objective: '', assessment: '', plan: '', baseVersionId: null, correctionReason: null, rewriteOf: null,
          addendumOf: { recordId: 'r-1', versionNumber: 1 },
        },
      ],
    })
    await openExam()
    const card = screen.getAllByRole('heading', { name: /記録1/ })[0].closest('article')!
    fireEvent.click(within(card).getByRole('button', { name: '取消にする' }))
    expect(await screen.findByText(/この記録には有効な追記が1件あります（あなたの追記の下書き）。/)).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '記録を取消にする' })).toBeNull()
    expect(calls.some((c) => c.url === '/api/records/r-1/void')).toBe(false)
  })
})

describe('画面X：下書きの後に元が訂正されたとき（AD-2・AD-4、HZ-149）', () => {
  it('HZ-149：下書きの見出しと確定の確かめは、元の今の版ではなく追記が指す版を出し、版のずれの注意を下書きの段にも出す', async () => {
    fakeServer({
      finalized: [version('r-1', 'v-2', '訂正した訴え', { versionNumber: 2, addenda: [] })],
      myDrafts: [
        {
          recordId: 'a-1', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: '2026-12-05T02:00:00Z', clinicalAtOutsideServiceDate: false,
          lastDraftedAt: '2026-12-05T02:00:00Z', subjective: '電話で聞いた追加の情報', objective: '', assessment: '', plan: '', baseVersionId: null, correctionReason: null, rewriteOf: null,
          addendumOf: { recordId: 'r-1', versionNumber: 1 },
        },
      ],
    })
    await openExam()
    const card = screen.getAllByRole('heading', { name: /記録1/ })[0].closest('article')!
    const heading = within(card).getByRole('heading', { name: '追記（下書き）：記録1 第1版への追記' })
    expect(within(card).queryByRole('heading', { name: /第2版への追記/ })).toBeNull()
    const editor = heading.closest('article')!
    expect(editor.textContent).toContain('第1版に対して書いた追記です（今は第2版）')

    fireEvent.click(within(editor).getByRole('button', { name: '確定へ進む' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を確定する' })
    expect(dialog.textContent).toContain('記録1 第1版への追記')
    expect(dialog.textContent).not.toContain('第2版への追記')
    expect(dialog.textContent).toContain('第1版に対して書いた追記です（今は第2版）')
  })
})

// ---- 画面H（過去の記録） ----

const historyRow = (recordId: string, encounterId: string, clinicalAt: string, subjective: string, extra: Record<string, unknown> = {}) => ({
  patientId: 'p-1',
  recordId,
  versionId: `ver-${recordId}`,
  versionNumber: 1,
  encounterId,
  recordType: 'physician_soap',
  profession: 'physician',
  status: 'finalized',
  author: doctor,
  clinicalAt,
  finalizedAt: clinicalAt,
  finalizedBy: doctor,
  subjective,
  objective: '',
  assessment: '',
  plan: '',
  voiding: null,
  rewriteOf: null,
  addenda: [],
  voidedAddendumCount: 0,
  ...extra,
})

type HistoryState = { rows: Record<string, unknown>[] }

function fakeHistoryServer(state: HistoryState, handlers: { void?: (recordId: string) => Response } = {}) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ method, url, body })
      if (/^\/api\/record-history\/p-1/.test(url)) return json({ patientId: 'p-1', truncated: false, otherDrafts: [], otherItems: [], records: state.rows })
      const create = /^\/api\/records\/([^/]+)\/addenda$/.exec(url)
      if (create && method === 'POST') {
        const originalId = create[1]
        state.rows = state.rows.map((r) =>
          r.recordId === originalId
            ? {
                ...r,
                addenda: [
                  {
                    recordId: `a-${originalId}`, status: 'draft', versionId: null, versionNumber: 1, attemptNumber: 1, revision: 1, correctionReason: null,
                    author: doctor, finalizedAt: null, finalizedBy: null, addendumOfVersionNumber: 1, clinicalAt: '2026-12-05T02:00:00Z',
                    subjective: '', objective: '', assessment: '', plan: '', voiding: null,
                  },
                ],
              }
            : r,
        )
        return json({ recordId: `a-${originalId}`, revision: 1 }, 201)
      }
      const v = /^\/api\/records\/([^/]+)\/void$/.exec(url)
      if (v && method === 'POST') {
        if (handlers.void !== undefined) return handlers.void(v[1])
        state.rows = state.rows.map((r) => {
          const addenda = r.addenda as Record<string, unknown>[]
          return addenda.some((a) => a.recordId === v[1]) ? { ...r, addenda: addenda.filter((a) => a.recordId !== v[1]), voidedAddendumCount: 1 } : r
        })
        return json({ voidedAt: '2026-12-05T03:00:00Z', encounterStatus: 'examination_finished', encounterRecordsAllVoided: false })
      }
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const patientDetail = detail as unknown as PatientDetail

describe('画面H：過去の記録の［追記する］（REQ-322 の1、AD-1、HZ-101）', () => {
  it('HZ-101：受付の違う記録が2行あるとき、2行目の［追記する］は2行目の記録・受付・版で送り、下書きは2行目の下に出る', async () => {
    const calls = fakeHistoryServer({
      rows: [
        historyRow('r-2', 'e-2', '2026-12-04T01:00:00Z', '新しい受付の訴え'),
        historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え'),
      ],
    })
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const second = within(list).getByText('古い受付の訴え').closest('article')!
    const first = within(list).getByText('新しい受付の訴え').closest('article')!
    expect(second.getAttribute('data-record-id')).toBe('r-1')

    fireEvent.click(within(second).getByRole('button', { name: '追記する' }))
    // 一覧は読み直されるので、出た下書きから行をたどる
    const draftHeading = await screen.findByRole('heading', { name: /^追記（下書き）：診療の日時 2026\/11\/20 10:00 の記録 第1版への追記$/ })
    expect(screen.getAllByRole('heading', { name: /追記（下書き）/ })).toHaveLength(1)
    expect(draftHeading.closest('section.addenda')!.getAttribute('data-original-record-id')).toBe('r-1')
    expect(draftHeading.closest('article[data-record-id]')!.getAttribute('data-record-id')).toBe('r-1')
    const creates = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/addenda'))
    expect(creates).toHaveLength(1)
    expect(creates[0].url).toBe('/api/records/r-1/addenda')
    expect(creates[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', baseVersionId: 'ver-r-1' })
    // 1行目（別の受付の記録）には下書きが出ず、［追記する］のまま
    const firstNow = within(await screen.findByRole('list', { name: /診療の日時の新しい順/ })).getByText('新しい受付の訴え').closest('article')!
    expect(within(firstNow).queryByRole('heading', { name: /追記（下書き）/ })).toBeNull()
    expect(within(firstNow).getByRole('button', { name: '追記する' })).toBeTruthy()
    expect(first.getAttribute('data-record-id')).toBe('r-2')
  })
})

describe('画面H：追記の取消（6.3、AD-5 の「先に追記を取消」）', () => {
  const finalizedAddendum = (recordId: string, subjective: string) =>
    addendum(recordId, '', subjective, { author: doctor, finalizedBy: doctor, versionId: `${recordId}-v2`, versionNumber: 2, attemptNumber: 1, revision: null, correctionReason: null })

  it('HZ-101：［この追記を取消にする］は、その追記の記録と最新の版、その行の受付で送り、取消した追記は一覧から畳まれて件数だけが出る', async () => {
    const calls = fakeHistoryServer({
      rows: [
        historyRow('r-2', 'e-2', '2026-12-04T01:00:00Z', '新しい受付の訴え', { addenda: [finalizedAddendum('a-2', '新しい記録への追記')] }),
        historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [finalizedAddendum('a-1', '古い記録への追記')] }),
      ],
    })
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const second = within(list).getByText('古い受付の訴え').closest('article')!
    expect(second.textContent).toContain('追記あり（1件）')
    fireEvent.click(within(second).getByRole('button', { name: 'この追記を取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を取消にする' })
    expect(dialog.textContent).toContain('古い記録への追記')
    expect(dialog.textContent).toContain('架空　太郎')
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由：別の記録への追記' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await screen.findByText((_, el) => el?.tagName === 'P' && el.textContent === '取消した追記が1件あります（［取消を表示］に印を付けて絞り込むと見られます）。')
    const secondNow = within(screen.getByRole('list', { name: /診療の日時の新しい順/ })).getByText('古い受付の訴え').closest('article')!
    expect(secondNow.textContent).toContain('取消した追記が1件あります（［取消を表示］に印を付けて絞り込むと見られます）。')
    expect(secondNow.textContent).not.toContain('追記あり（1件）')
    // 案内に書いた欄の名前が、実際の絞り込みの欄の名前と合っている
    expect(screen.getByRole('checkbox', { name: '取消を表示' })).toBeTruthy()
    const voids = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/void'))
    expect(voids).toHaveLength(1)
    expect(voids[0].url).toBe('/api/records/a-1/void')
    expect(voids[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'a-1-v2', reason: '架空の理由：別の記録への追記' })
    expect(screen.queryByText('古い記録への追記')).toBeNull()
    expect(screen.getByText('新しい記録への追記')).toBeTruthy() // 別の記録の追記は残る
  })

  // 過去の記録の応答は、引用を件数だけで返す（quotations は null。RecordHistoryEndpoint）
  it.each([
    ['引用がある', 1, '（文はありません。引用した値だけです）', '（空）O'],
    ['引用もない', 0, '（空）', '（文はありません。引用した値だけです）'],
  ] as const)('#1508 受入条件9：過去の記録で、取消した追記の O に文がなく、%s（件数 %d）：「%s」と出る', async (_, quotationCount, shown, not) => {
    const voided = { ...finalizedAddendum('a-1', '取消した追記の訴え'), quotations: null, quotationCount, quotationSourceChanged: false, voiding: { voidedBy: doctor, voidedAt: '2026-12-05T03:00:00Z', reason: '架空の理由' } }
    fakeHistoryServer({ rows: [historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [voided] })] })
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const card = document.querySelector<HTMLElement>('[data-addendum-record-id="a-1"]')!
    fireEvent.click(within(card).getByRole('button', { name: '取消した内容を開く', hidden: true }))
    const objective = [...card.querySelectorAll('.soap-text')][1]
    expect(objective.textContent).toBe(shown)
    expect(objective.textContent).not.toContain(not)
  })

  it('ADR-0005：書き手でない医師が追記を取消そうとすると、サーバーの 403 を受けて、書いた医師だけが取消せる旨を出し、追記は残る', async () => {
    fakeHistoryServer(
      { rows: [historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [{ ...finalizedAddendum('a-1', '古い記録への追記'), author: doctor2 }] })] },
      { void: () => json({ type: 'not-record-author', title: '書き手ではありません', status: 403 }, 403) },
    )
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    fireEvent.click(within(list).getByRole('button', { name: 'この追記を取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を取消にする' })
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await screen.findByText('追記を取消できるのは、その追記を書いた医師だけです。')
    expect(screen.getByText('古い記録への追記')).toBeTruthy()
  })
})

describe('段W1：追記のあった記録の書き直し（record-addenda.md 12節の2、HZ-150）', () => {
  it('HZ-150：写す元に取消した追記があったときは、件数と「追記は写されません」を出す。追記のなかった記録では出さない', async () => {
    fakeServer({ finalized: [], myDrafts: [] })
    await openExam()
    fireEvent.click(screen.getByRole('button', { name: '取消した記録を写して書き直す' }))
    const panel = await screen.findByRole('region', { name: /取消した記録から書き直す/ })
    await within(panel).findByRole('radio', { name: /患者ID 0012357/ })
    expect(panel.textContent).toContain('この記録には取消した追記が2件ありました。追記は写されません。')
    fireEvent.click(within(panel).getByRole('radio', { name: /患者ID 0012364/ }))
    expect(panel.textContent).not.toContain('取消した追記が')
  })
})
