// 追記の画面の、画面の確認（PR #656 の対象 b9fcd35）の必須1〜5と推奨の直しを確かめる（#548。docs/specs/record-addenda.md 9節）。架空の患者だけを使う。
// 1：有効な追記のある元の［取消にする］の知らせを、押した元の記録のカードの中に「注意」として出し、そこへフォーカスを移す（AD-5、UI-6-2）。
// 2：［この追記を取消にする］を書き手にだけ出し、追記の操作の結果が一覧の読み直しの後もカードの中に残る（UI-6-2、UI-4-7）。
// 3：追記の下書きの書きかけを、画面X・画面H の両方から「保存していない入力」の確かめに届ける（UI-3-8、UI-6-3）。
// 4・5（形と文字の大きさ）は CSS なので、ここでは当てる class だけを見る（見た目は実際のブラウザで確かめる）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Workspace } from '../shell/Workspace'
import { HistoryScreen } from './HistoryScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const doctor2 = { staffId: 'd-2', displayName: '架空 二郎' }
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

function addendum(recordId: string, subjective: string, extra: Record<string, unknown> = {}) {
  return {
    recordId,
    status: 'finalized',
    writtenByMe: false,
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

type Call = { method: string; url: string; body: Record<string, unknown> | null }

/** 画面X（Workspace から開く）の偽のAPI。 */
function fakeExamServer(state: { finalized: Record<string, unknown>[]; myDrafts: Record<string, unknown>[]; otherDrafts?: Record<string, unknown>[] }) {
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

describe('画面X：有効な追記のある元の［取消にする］の知らせの場所（必須1。AD-5、UI-6-2、HZ-108）', () => {
  it('HZ-108：知らせは押した元の記録のカードの中に「注意」として出て、そこにフォーカスが移る。画面の上の知らせの欄には出ない', async () => {
    const calls = fakeExamServer({
      finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [addendum('a-1', '電話で聞いた追加の情報')] })],
      myDrafts: [],
    })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    fireEvent.click(within(card).getByRole('button', { name: '取消にする' }))
    const text = await within(card).findByText(/この記録には有効な追記が1件あります/)
    expect(text.closest('[data-kind]')!.getAttribute('data-kind')).toBe('warning')
    expect(text.textContent).toContain('この記録はまだ取消されていません')
    // フォーカスは知らせを出した後の effect で移る。findBy* は DOM が変わった時点で終わるので、待ってから同じことを確かめる（#714）
    await waitFor(() => expect(document.activeElement?.contains(text)).toBe(true))
    // 知らせは元の記録のカード（［取消にする］のある article）の中で、追記の節より前にある
    const section = within(card).getByRole('region', { name: '記録1の追記' })
    expect(text.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(screen.getAllByText(/この記録には有効な追記が/)).toHaveLength(1)
    expect(calls.some((c) => c.url === '/api/records/r-1/void')).toBe(false)
  })

  it('AD-3（推奨）：元の記録の見出しの行にも「追記あり（N件）」を出し、追記は1件ずつ囲む（必須5）', async () => {
    fakeExamServer({ finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [addendum('a-1', '電話で聞いた追加の情報')] })], myDrafts: [] })
    await openExam()
    expect(screen.getByRole('heading', { name: /記録1.*追記あり（1件）/ })).toBeTruthy()
    const item = screen.getByText('電話で聞いた追加の情報').closest('article')!
    expect(item.classList.contains('addendum')).toBe(true)
  })
})

describe('画面X：追記の下書き（必須3・4、推奨1）', () => {
  it('UI-7-4・UI-4-2：［追記する］で作った下書きは下書きの形で出て、S の欄にフォーカスが移る。A・P を開くと A の欄に移る', async () => {
    fakeExamServer({ finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [] })], myDrafts: [] })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    fireEvent.click(within(card).getByRole('button', { name: '追記する' }))
    const editor = (await within(card).findByRole('heading', { name: '追記（下書き）：記録1 第1版への追記' })).closest('article')!
    expect(editor.className).toContain('addendum-draft')
    const s = within(editor).getByLabelText(/S（患者の訴え）/)
    expect(s.closest('.soap-box')).not.toBeNull() // 記録の下書きと同じ並び（ラベルの下に幅いっぱいの欄）
    // フォーカスは下書きを出した後の effect で移る。findBy* は DOM が変わった時点で終わるので、待ってから同じことを確かめる（#714）
    await waitFor(() => expect(document.activeElement).toBe(s))
    fireEvent.click(within(editor).getByRole('button', { name: 'A（評価）・P（計画）の欄も開く' }))
    await waitFor(() => expect(document.activeElement).toBe(within(editor).getByLabelText(/A（評価）/)))
  })

  it('UI-3-8：追記の下書きに保存していない入力があるまま受付一覧へ移ろうとすると、確かめを出し、［この画面に残る］で入力が残る', async () => {
    const calls = fakeExamServer({ finalized: [version('r-1', 'v-1', '確定した訴え', { addenda: [] })], myDrafts: [] })
    await openExam()
    const card = screen.getByRole('heading', { name: /記録1/ }).closest('article')!
    fireEvent.click(within(card).getByRole('button', { name: '追記する' }))
    const editor = (await within(card).findByRole('heading', { name: '追記（下書き）：記録1 第1版への追記' })).closest('article')!
    fireEvent.change(within(editor).getByLabelText(/S（患者の訴え）/), { target: { value: '電話で聞いた追加の情報' } })
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    const prompt = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(prompt.textContent).toContain('追記の下書きに、保存していない入力があります')
    fireEvent.click(within(prompt).getByRole('button', { name: 'この画面に残る' }))
    expect((within(editor).getByLabelText(/S（患者の訴え）/) as HTMLTextAreaElement).value).toBe('電話で聞いた追加の情報')
    expect(calls.some((c) => c.method === 'PUT' && c.url === '/api/records/a-1/draft')).toBe(false) // 黙って保存しない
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

function fakeHistoryServer(state: { rows: Record<string, unknown>[] }, handlers: { void?: () => Response } = {}) {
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
        state.rows = state.rows.map((r) =>
          r.recordId === create[1]
            ? {
                ...r,
                addenda: [
                  {
                    recordId: `a-${create[1]}`, status: 'draft', writtenByMe: true, versionId: null, versionNumber: 1, attemptNumber: 1, revision: 1, correctionReason: null,
                    author: doctor, finalizedAt: null, finalizedBy: null, addendumOfVersionNumber: 1, clinicalAt: '2026-12-05T02:00:00Z',
                    subjective: '', objective: '', assessment: '', plan: '', voiding: null,
                  },
                ],
              }
            : r,
        )
        return json({ recordId: `a-${create[1]}`, revision: 1 }, 201)
      }
      const v = /^\/api\/records\/([^/]+)\/void$/.exec(url)
      if (v && method === 'POST') {
        if (handlers.void !== undefined) return handlers.void()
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
const historyReads = (calls: Call[]) => calls.filter((c) => c.url.startsWith('/api/record-history/')).length
const mine = (recordId: string, subjective: string) => addendum(recordId, subjective, { author: doctor, finalizedBy: doctor, writtenByMe: true })

async function rereadDone(calls: Call[], count: number) {
  await vi.waitFor(() => expect(historyReads(calls)).toBe(count))
  await act(async () => {})
  expect(screen.queryByText('過去の記録を読み直しています…')).toBeNull()
}

describe('画面H：追記の取消の入口と結果（必須2。UI-6-2、UI-4-7、ADR-0005）', () => {
  it('ADR-0005：［この追記を取消にする］は、追記を書いた職員にだけ出す（書き手でない医師の追記には出さない）', async () => {
    fakeHistoryServer({
      rows: [historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [addendum('a-1', '別の医師の追記'), mine('a-2', '自分の追記')] })],
    })
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const other = within(list).getByText('別の医師の追記').closest('article')!
    const own = within(list).getByText('自分の追記').closest('article')!
    expect(within(other).queryByRole('button', { name: 'この追記を取消にする' })).toBeNull()
    expect(within(own).getByRole('button', { name: 'この追記を取消にする' })).toBeTruthy()
  })

  it('UI-6-2：取消の 403 の知らせは、操作した元の記録のカードの中に残り、そこにフォーカスがある', async () => {
    const calls = fakeHistoryServer(
      { rows: [historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [mine('a-1', '古い記録への追記')] })] },
      { void: () => json({ type: 'not-record-author', title: '書き手ではありません', status: 403 }, 403) },
    )
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    fireEvent.click(within(list).getByRole('button', { name: 'この追記を取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を取消にする' })
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await screen.findByText('追記を取消できるのは、その追記を書いた医師だけです。')
    // 403 は読み直さずに知らせる（読み直すときも一覧を作り直さないことは、下の「取消しました」の試験で見る）
    await act(async () => {})
    expect(historyReads(calls)).toBeLessThanOrEqual(2)
    expect(screen.queryByText('過去の記録を読み直しています…')).toBeNull()
    const card = within(screen.getByRole('list', { name: /診療の日時の新しい順/ })).getByText('古い受付の訴え').closest('article')!
    const text = within(card).getByText('追記を取消できるのは、その追記を書いた医師だけです。')
    expect(text.closest('[data-kind]')!.getAttribute('data-kind')).toBe('error')
    await waitFor(() => expect(document.activeElement?.contains(text)).toBe(true))
    expect(within(card).getByText('古い記録への追記')).toBeTruthy()
  })

  it('UI-6-2：書き手が自分の追記を取消したときの「取消しました」も、読み直しの後に元の記録のカードの中に残る', async () => {
    const calls = fakeHistoryServer({ rows: [historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [mine('a-1', '古い記録への追記')] })] })
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    fireEvent.click(within(list).getByRole('button', { name: 'この追記を取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を取消にする' })
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由：別の記録への追記' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await rereadDone(calls, 2)
    const card = within(screen.getByRole('list', { name: /診療の日時の新しい順/ })).getByText('古い受付の訴え').closest('article')!
    expect(within(card).getByText(/への追記（書いた職員：架空 一郎）を取消しました。元の記録は変わりません。/)).toBeTruthy()
    expect(within(card).queryByText('古い記録への追記')).toBeNull()
  })
})

describe('画面H：追記の下書きの書きかけ（必須3。UI-3-8）', () => {
  it('UI-3-8：画面H の追記の下書きに入力すると、保存していない入力があることを呼ぶ側（Workspace）に知らせ、一覧の読み直しでも入力は消えない', async () => {
    const onDirtyChange = vi.fn()
    const calls = fakeHistoryServer({
      rows: [
        historyRow('r-2', 'e-2', '2026-12-04T01:00:00Z', '新しい受付の訴え', { addenda: [mine('a-9', '新しい記録への追記')] }),
        historyRow('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え'),
      ],
    })
    render(<HistoryScreen patient={patientDetail} accessReason={null} canWriteAddendum onDirtyChange={onDirtyChange} />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    fireEvent.click(within(within(list).getByText('古い受付の訴え').closest('article')!).getByRole('button', { name: '追記する' }))
    const editor = (await screen.findByRole('heading', { name: /^追記（下書き）：診療の日時 2026\/11\/20 10:00 の記録/ })).closest('article')!
    await rereadDone(calls, 2)
    expect(editor.className).toContain('addendum-draft')
    fireEvent.change(within(editor).getByLabelText(/S（患者の訴え）/), { target: { value: '電話で聞いた追加の情報' } })
    expect(onDirtyChange).toHaveBeenLastCalledWith(true)

    // 別の記録の追記を取消しても（一覧の読み直し）、書きかけの下書きは作り直されず、入力が残る
    fireEvent.click(within(screen.getByText('新しい記録への追記').closest('article')!).getByRole('button', { name: 'この追記を取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '追記を取消にする' })
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await rereadDone(calls, 3)
    const editorNow = screen.getByRole('heading', { name: /^追記（下書き）：診療の日時 2026\/11\/20 10:00 の記録/ }).closest('article')!
    expect((within(editorNow).getByLabelText(/S（患者の訴え）/) as HTMLTextAreaElement).value).toBe('電話で聞いた追加の情報')
    expect(onDirtyChange).toHaveBeenLastCalledWith(true)
  })
})
