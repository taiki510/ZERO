// #545（M3-16 受付一覧の残り）の実装で足した画面の試験（受入テスト reception.issue545.test.tsx の外。実装者が書いた）。
// 照らしたもの：docs/specs/reception-list-remaining.md 14.8（診察画面の［状態を戻す］）、14.9（状態の名前の設定と、名前を共有する仕組み）。
// 偽の API で確かめる（jsdom）。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { StatusLabelsProvider } from './StatusLabelsProvider'
import { StatusLabelSettingsScreen } from './StatusLabelSettingsScreen'
import { useStatusLabels } from './statusLabelsContext'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '試験 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const defaults = {
  accepted: '受付済み',
  pre_examined: '予診済み',
  in_examination: '診察中',
  examination_finished: '診察終了',
  awaiting_billing: '会計待ち',
  settled: '会計済み',
  cancelled: '取消',
}

const custom = { ...defaults, pre_examined: '測定済み' }

type Call = { method: string; url: string; body: Record<string, unknown> | null }
type Route = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response> | null

function fakeFetch(route: Route) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ method, url, body })
      return (await route(url, method, body)) ?? new Response('', { status: 404 })
    }),
  )
  return calls
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

/** 共有の状態の名前を出すだけの部品（どの画面も同じ名前を読むことを確かめる）。 */
function SharedLabel() {
  const labels = useStatusLabels()
  return <p data-testid="shared">{labels.pre_examined}</p>
}

describe('REQ-105-4 #545 14.9：状態の名前を枠で1回読み、ほかの画面が同じ名前を使う（UW-1-3）', () => {
  it('枠を作ると /api/reception/status-labels を読み、共有の名前をその値にする', async () => {
    const calls = fakeFetch((url) => (url === '/api/reception/status-labels' ? json({ statusLabels: custom, statusLabelsSource: 'stored' }) : null))
    render(
      <StatusLabelsProvider>
        <SharedLabel />
      </StatusLabelsProvider>,
    )
    await waitFor(() => expect(screen.getByTestId('shared').textContent).toBe('測定済み'))
    expect(calls.filter((c) => c.url === '/api/reception/status-labels')).toHaveLength(1)
  })

  it('読めないときは既定の名前のまま（名前が欠けた応答も混ぜて使わない）', async () => {
    fakeFetch((url) => (url === '/api/reception/status-labels' ? json({ statusLabels: { pre_examined: '測定済み' }, statusLabelsSource: 'stored' }) : null))
    render(
      <StatusLabelsProvider>
        <SharedLabel />
      </StatusLabelsProvider>,
    )
    await act(async () => {})
    expect(screen.getByTestId('shared').textContent).toBe('予診済み')
  })
})

describe('REQ-105-4 #545 14.9：受付の状態の名前の設定（HZ-164）', () => {
  function settingsServer(options: { revision?: number; put?: () => Response } = {}) {
    let revision = options.revision ?? 2
    let value: Record<string, string> | null = revision > 0 ? defaults : null
    const calls = fakeFetch((url, method, body) => {
      if (url === '/api/reception/status-labels') return json({ statusLabels: defaults, statusLabelsSource: 'default' })
      if (url === '/api/settings' && method === 'GET')
        return json([{ key: 'reception.status_labels', category: 'operation', valueType: 'status_labels', min: null, max: 10, unit: null, defaultValue: {}, value, source: value === null ? 'default' : 'stored', revision }])
      if (url === '/api/settings/reception.status_labels' && method === 'PUT') {
        if (options.put) return options.put()
        revision++
        value = { ...defaults, ...((body?.value as Record<string, string>) ?? {}) }
        return json({ key: 'reception.status_labels', value: body?.value, revision })
      }
      return null
    })
    render(
      <StatusLabelsProvider>
        <SharedLabel />
        <StatusLabelSettingsScreen canUpdate />
      </StatusLabelsProvider>,
    )
    return calls
  }

  const field = (defaultName: string) => screen.getByLabelText(`${defaultName}の新しい名前`) as HTMLInputElement
  const saveButton = () => screen.getByRole('button', { name: '内容を確かめて保存する' }) as HTMLButtonElement

  it('7つの状態を、既定の名前・今の名前・新しい名前の欄で並べる', async () => {
    settingsServer()
    await screen.findByRole('heading', { name: '受付の状態の名前の設定' })
    await screen.findByLabelText('受付済みの新しい名前')
    for (const name of Object.values(defaults)) expect(field(name).value).toBe(name)
    expect(screen.getByText('今の値：第2版')).toBeTruthy()
  })

  it('ほかの状態の名前に含まれる名前（「会計待ち」を「会計済」）は欄の下に誤りを出し、保存を押せない', async () => {
    settingsServer()
    await screen.findByLabelText('会計待ちの新しい名前')
    fireEvent.change(field('会計待ち'), { target: { value: '会計済' } })
    expect(screen.getByText('「会計済み」（ほかの状態の名前）に含まれるため使えません。別の名前を入れてください。')).toBeTruthy()
    fireEvent.change(screen.getByLabelText(/変える理由/), { target: { value: '院内の呼び方に合わせる' } })
    expect(saveButton().disabled).toBe(true)
    expect(screen.getByText('保存できない理由：「会計待ち」の新しい名前に誤りがあります')).toBeTruthy()
  })

  it('絞り込みの組の名前（「診察待ち」）と、ほかの状態の名前と同じ名前は使えない', async () => {
    settingsServer()
    await screen.findByLabelText('受付済みの新しい名前')
    /** その欄の下の誤りの文（aria-describedby で結んだもの）。 */
    const errorOf = (defaultName: string) =>
      (field(defaultName).getAttribute('aria-describedby') ?? '')
        .split(' ')
        .map((id) => document.getElementById(id)?.textContent ?? '')
        .join('')
    fireEvent.change(field('受付済み'), { target: { value: '診察待ち' } })
    expect(errorOf('受付済み')).toBe('「診察待ち」は絞り込みの名前なので使えません。')
    fireEvent.change(field('受付済み'), { target: { value: '取消' } })
    expect(errorOf('受付済み')).toBe('「取消」（ほかの状態の名前）と同じため使えません。別の名前を入れてください。')
    fireEvent.change(field('受付済み'), { target: { value: '受付済み' } })
    expect(screen.queryByText(/ため使えません/)).toBeNull()
  })

  it('確かめの窓で7つの前後を並べ、［やめる］に最初のフォーカスを置き、［保存する］で変えた名前だけを送り、共有の名前も変える', async () => {
    const calls = settingsServer()
    await screen.findByLabelText('予診済みの新しい名前')
    fireEvent.change(field('予診済み'), { target: { value: ' 測定済み ' } })
    fireEvent.change(screen.getByLabelText(/変える理由/), { target: { value: '院内の呼び方に合わせる' } })
    fireEvent.click(saveButton())
    const dialog = await screen.findByRole('dialog', { name: '受付の状態の名前を保存する' })
    await waitFor(() => expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' })))
    const rows = within(dialog).getAllByRole('row').slice(1)
    expect(rows).toHaveLength(7)
    expect(rows[1].textContent).toBe('予診済み予診済み測定済み変更する')
    expect(rows[0].textContent).toBe('受付済み受付済み受付済み')
    expect(dialog.textContent).toContain('保存すると、すべての職員の画面の名前が変わります（開いている受付一覧は15秒ほどで変わります）。')

    fireEvent.click(within(dialog).getByRole('button', { name: '保存する' }))
    await screen.findByText(/^受付の状態の名前を保存しました（\d\d:\d\d）。$/)
    const put = calls.filter((c) => c.method === 'PUT')
    expect(put).toHaveLength(1)
    expect(put[0].body).toEqual({ value: { pre_examined: '測定済み' }, useDefault: false, expectedRevision: 2, reason: '院内の呼び方に合わせる' })
    expect(screen.getByTestId('shared').textContent).toBe('測定済み')
    await screen.findByText('今の値：第3版')
  })

  it('既定の名前に戻して保存すると useDefault で送る', async () => {
    const calls = settingsServer()
    await screen.findByLabelText('予診済みの新しい名前')
    fireEvent.change(field('予診済み'), { target: { value: '測定済み' } })
    fireEvent.click(screen.getByRole('button', { name: '既定の名前に戻す' }))
    expect(field('予診済み').value).toBe('予診済み')
    expect(screen.getByText('保存できない理由：名前を1つ以上変えると保存できます')).toBeTruthy()
    expect(calls.filter((c) => c.method === 'PUT')).toHaveLength(0)
  })

  it('#1596 U3・R2・VD-5-17：名前の保存に失敗した知らせは、送る区画の外（操作の列のすぐ上）に留める', async () => {
    settingsServer({ put: () => json({ title: 'x', status: 500 }, 500) })
    await screen.findByLabelText('予診済みの新しい名前')
    fireEvent.change(field('予診済み'), { target: { value: '測定済み' } })
    fireEvent.change(screen.getByLabelText(/変える理由/), { target: { value: '院内の呼び方に合わせる' } })
    fireEvent.click(saveButton())
    const dialog = await screen.findByRole('dialog', { name: '受付の状態の名前を保存する' })
    fireEvent.click(within(dialog).getByRole('button', { name: '保存する' }))

    const notice = (await within(dialog).findByText(/保存できたかどうか確かめられませんでした/)).closest('[data-kind]')
    expect(within(dialog).getByRole('region', { name: '保存する内容' }).contains(notice)).toBe(false)
    expect(notice?.nextElementSibling?.contains(within(dialog).getByRole('button', { name: '保存する' }))).toBe(true)
  })

  it('別の管理者が先に変えた（409）：入力を残して注意を出し、今の名前を読み直す', async () => {
    const calls = settingsServer({ put: () => json({ title: 'x', status: 409, revision: 3 }, 409) })
    await screen.findByLabelText('予診済みの新しい名前')
    fireEvent.change(field('予診済み'), { target: { value: '測定済み' } })
    fireEvent.change(screen.getByLabelText(/変える理由/), { target: { value: '院内の呼び方に合わせる' } })
    fireEvent.click(saveButton())
    const dialog = await screen.findByRole('dialog', { name: '受付の状態の名前を保存する' })
    const reads = calls.filter((c) => c.url === '/api/settings').length
    fireEvent.click(within(dialog).getByRole('button', { name: '保存する' }))
    await screen.findByText('別の職員が先に変更しました。あなたの入力は残っています。今の名前と見比べてから、もう一度保存してください。')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(field('予診済み').value).toBe('測定済み')
    await waitFor(() => expect(calls.filter((c) => c.url === '/api/settings').length).toBe(reads + 1))
    expect(screen.getByTestId('shared').textContent).toBe('予診済み')
  })
})

describe('REQ-105-2 #545 14.8：診察画面の見出しの［状態を戻す］（出し分けは 14.6 の表）', () => {
  const taro = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' as const }

  const listRow = (over: Record<string, unknown>) => ({
    encounterId: 'e-1',
    status: 'examination_finished',
    statusSequence: 4,
    revert: null,
    lastManualRevert: null,
    manualRevertCount: 0,
    ...taro,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: '2026-12-15T00:02:00Z',
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null },
    recordsAllVoided: false,
    prescriptionsAllCancelled: false,
    appointmentId: null,
    labDueCount: 0,
    eligibility: 'verified',
    insuranceSelected: true,
    ...over,
  })

  const detailOf = (over: Record<string, unknown>) => ({
    encounterId: 'e-1',
    patientId: taro.patientId,
    serviceDate: '2026-12-15',
    acceptedAt: '2026-12-15T00:02:00Z',
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    status: 'examination_finished',
    statusSequence: 4,
    revert: { to: 'in_examination', operation: 'record.physician.write', blockedBy: null },
    manualRevertCount: 0,
    everExaminationFinished: true,
    openWork: [{ kind: 'clinical_record', state: 'finalized', count: 1 }],
    ...over,
  })

  function server(details: (() => Response)[], revertReply?: () => Response, extra?: Route) {
    let detailIndex = 0
    return fakeFetch((url, method, body) => {
      const handled = extra === undefined ? null : extra(url, method, body)
      if (handled !== null) return handled
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/reception/status-labels') return json({ statusLabels: defaults, statusLabelsSource: 'default' })
      if (url === '/api/encounters' && method === 'GET')
        return json({ serviceDate: '2026-12-15', serverNow: '2026-12-15T01:42:00Z', listVersion: 'v1', statusLabels: defaults, statusLabelsSource: 'default', viewerStaffId: doctor.staffId, items: [listRow({})] })
      if (url.startsWith('/api/encounters/refresh')) return json({ changed: false, listVersion: 'v1', serverNow: '2026-12-15T01:43:00Z' })
      if (url === '/api/encounters/e-1/status-reverts' && method === 'POST') return revertReply ? revertReply() : json({}, 500)
      if (url === '/api/encounters/e-1/records') return json({ encounterId: 'e-1', patientId: taro.patientId, finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      if (url === '/api/encounters/e-1' && method === 'GET') {
        const reply = details[Math.min(detailIndex, details.length - 1)]
        detailIndex++
        return reply()
      }
      if (url.startsWith(`/api/patients/${taro.patientId}`) && method === 'GET' && !url.includes('/', `/api/patients/${taro.patientId}`.length))
        return json({
          ...taro,
          hasSameKana: false,
          hasActiveIdentityLink: false,
          demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
          postalCode: null,
          address: null,
          phone: null,
          registeredAt: '2026-12-01T00:00:00Z',
          registeredBy: doctor,
          identityLinks: [],
          pendingCorrectionReview: false,
          versions: [],
          identityLinkHistory: [],
        })
      return null
    })
  }

  function session(permissions: string[]): Session {
    return { userId: 'dev-x', displayName: '試験 職員', roles: ['physician'], permissions, idleTimeoutSeconds: 600, environment: null }
  }

  const physicianPermissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view']

  async function openExam(permissions = physicianPermissions) {
    render(<Workspace session={session(permissions)} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    await screen.findByText(/時点の内容/)
    const band = screen.getByRole('region', { name: '選んだ行の操作' })
    const rows = within(screen.getByRole('table', { name: /本日の受付/ })).getAllByRole('row').slice(1)
    fireEvent.click(rows[0])
    await waitFor(() => expect(band.textContent).toContain('0012340'))
    fireEvent.click(within(band).getByRole('button', { name: '診察画面を開く' }))
    const header = await screen.findByText(/受付の状態：/)
    await act(async () => {})
    return header.closest('header') as HTMLElement
  }

  it('戻せる受付で、要る操作（record.physician.write）を持つ医師には、見出しの行に押せる［状態を戻す］を出す', async () => {
    server([() => json(detailOf({}))])
    const header = await openExam()
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    expect((button as HTMLButtonElement).disabled).toBe(false)
  })

  it('要る操作を持たない職員（戻しに appointment.manage が要る受付で、それを持たない）には出さない', async () => {
    server([() => json(detailOf({ status: 'in_examination', revert: { to: 'pre_examined', operation: 'appointment.manage', blockedBy: null } }))])
    const header = await openExam(['patient.basic.read', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view'])
    expect(within(header).queryByRole('button', { name: '状態を戻す' })).toBeNull()
  })

  it('戻せない受付（revert が null）には出さない', async () => {
    server([() => json(detailOf({ revert: null, openWork: null }))])
    const header = await openExam()
    expect(within(header).queryByRole('button', { name: '状態を戻す' })).toBeNull()
  })

  it('会計連携の止めがある受付では押せない形にし、理由を文字で出す', async () => {
    server([() => json(detailOf({ revert: { to: 'in_examination', operation: 'record.physician.write', blockedBy: 'billingActivity' } }))])
    const header = await openExam()
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    expect((button as HTMLButtonElement).disabled).toBe(true)
    expect(header.textContent).toContain('会計連携で送信などが始まったため、状態を戻せません')
  })

  const inExamination = () =>
    json(detailOf({ status: 'in_examination', statusSequence: 3, everExaminationFinished: false, revert: { to: 'pre_examined', operation: 'appointment.manage', blockedBy: null }, openWork: [] }))

  it('SOAP に書いて保存していない間も［状態を戻す］は押せる形のまま、見出しの行に理由の文を出さない（見出しを2行に折らない。V-02）。押すと下書きを保存してから窓を開く', async () => {
    const calls = server([inExamination], undefined, (url, method) => {
      if (url === '/api/encounters/e-1/records' && method === 'POST') return json({ recordId: 'r-1', revision: 1 })
      if (url === '/api/records/r-1/draft' && method === 'PUT') return json({ revision: 2, lastDraftedAt: '2026-12-15T01:44:00Z', clinicalAtOutsideServiceDate: false })
      return null
    })
    const header = await openExam()
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    fireEvent.change(screen.getByLabelText(/^S（/), { target: { value: '試験の訴え：書きかけ' } })
    await waitFor(() => expect((screen.getByRole('button', { name: '下書きを保存する' }) as HTMLButtonElement).disabled).toBe(false))
    expect((button as HTMLButtonElement).disabled).toBe(false)
    expect(header.textContent).not.toContain('戻せません')
    const readsBefore = calls.filter((c) => c.method === 'GET' && c.url === '/api/encounters/e-1').length
    fireEvent.click(button)
    await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    const firstSave = calls.findIndex((c) => c.method === 'PUT' && c.url === '/api/records/r-1/draft')
    expect(firstSave).toBeGreaterThanOrEqual(0)
    expect(calls[firstSave].body).toMatchObject({ subjective: '試験の訴え：書きかけ', patientId: taro.patientId, encounterId: 'e-1' })
    // 窓の読み（残るもの）は、保存が済んでから頼む
    await waitFor(() => expect(calls.filter((c) => c.method === 'GET' && c.url === '/api/encounters/e-1').length).toBeGreaterThan(readsBefore))
    const lastRead = calls.map((c, i) => (c.method === 'GET' && c.url === '/api/encounters/e-1' ? i : -1)).reduce((a, b) => Math.max(a, b), -1)
    expect(lastRead).toBeGreaterThan(firstSave)
  })

  it('保存できないとき（下書きの保存が 500）は窓を開かず、記録の面に誤りを出し、［状態を戻す］はまた押せる', async () => {
    server([inExamination], undefined, (url, method) => {
      if (url === '/api/encounters/e-1/records' && method === 'POST') return json({ recordId: 'r-1', revision: 1 })
      if (url === '/api/records/r-1/draft' && method === 'PUT') return json({}, 500)
      return null
    })
    const header = await openExam()
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    fireEvent.change(screen.getByLabelText(/^S（/), { target: { value: '試験の訴え：書きかけ' } })
    fireEvent.click(button)
    const record = screen.getByRole('region', { name: '記録（SOAP）' })
    await waitFor(() => expect(within(record).getAllByRole('alert').length).toBeGreaterThan(0))
    await waitFor(() => expect((within(header).getByRole('button', { name: '状態を戻す' }) as HTMLButtonElement).disabled).toBe(false))
    expect(screen.queryByRole('dialog', { name: '受付の状態を戻す' })).toBeNull()
  })

  it('窓で戻すと、送った本文が窓の対象の受付・患者・状態で、診察画面を開き直して（受付を読み直して）完了と残るものを出す', async () => {
    const calls = server(
      [() => json(detailOf({})), () => json(detailOf({})), () => json(detailOf({})), () => json(detailOf({ status: 'in_examination', statusSequence: 5, manualRevertCount: 1, revert: { to: 'pre_examined', operation: 'appointment.manage', blockedBy: null } }))],
      () => json({ encounterId: 'e-1', status: 'in_examination', revertedAt: '2026-12-15T01:45:00Z', openWork: [{ kind: 'clinical_record', state: 'finalized', count: 1 }] }),
    )
    const header = await openExam()
    fireEvent.click(await within(header).findByRole('button', { name: '状態を戻す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    expect(dialog.textContent).toContain('対象の患者：')
    expect(dialog.textContent).toContain('0012340')
    expect(dialog.textContent).toContain('試験　太郎')
    await within(dialog).findByRole('table')
    fireEvent.change(within(dialog).getByLabelText(/戻す理由/), { target: { value: '確定の後にもう一度診る' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '状態を戻す' }))
    await waitFor(() => expect(document.body.textContent).toMatch(/受付の状態を戻しました（\d\d:\d\d）：患者ID 0012340 試験　太郎 「診察終了」→「診察中」。この受付に残っているもの：医師の記録（確定）1件。/))
    expect(screen.queryByRole('dialog')).toBeNull()
    const posted = calls.filter((c) => c.method === 'POST')
    expect(posted).toHaveLength(1)
    expect(posted[0].body).toMatchObject({ patientId: taro.patientId, fromStatus: 'examination_finished', toStatus: 'in_examination', expectedSequence: 4, reason: '確定の後にもう一度診る' })
    await waitFor(() => expect(screen.getByText(/受付の状態：/).textContent).toBe('受付の状態：診察中'))
  })

  it.each([
    ['500', 500, {}, /戻せたかどうか確かめられませんでした/, '状態を戻す'],
    ['409', 409, { type: 'urn:zero:problem:revert-not-today' }, /前の日の受付は戻せません/, '閉じる'],
  ])('#1596 U3・VD-5-17：戻す送信に %s が返った知らせは、送る区画の外（操作の列のすぐ上）に留める', async (_, status, extra, text, action) => {
    server([() => json(detailOf({}))], () => json({ title: 'x', status, ...extra }, status))
    const header = await openExam()
    fireEvent.click(await within(header).findByRole('button', { name: '状態を戻す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    await within(dialog).findByRole('table')
    fireEvent.change(within(dialog).getByLabelText(/戻す理由/), { target: { value: '確定の後にもう一度診る' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '状態を戻す' }))

    const notice = (await within(dialog).findByText(text)).closest('[data-kind]')
    expect(within(dialog).getByRole('region', { name: '戻す内容' }).contains(notice)).toBe(false)
    expect(notice?.nextElementSibling?.contains(within(dialog).getByRole('button', { name: action }))).toBe(true)
  })

  // ---- PR #924 の最初のレビューの直し ----

  /** ［診察を始める］の前後で1件の受付の読みの答えを変える偽のサーバー（M1）。 */
  function startServer(before: Record<string, unknown>, after: Record<string, unknown>) {
    let started = false
    const to = (after.revert as { to: string }).to
    return server([], () => json({ encounterId: 'e-1', status: to, revertedAt: '2026-12-15T01:45:00Z', openWork: [] }), (url, method) => {
      if (url === '/api/encounters/e-1/start-examination' && method === 'POST') {
        started = true
        return json({ status: 'in_examination', startedNow: true, startedBy: doctor, startedAt: '2026-12-15T01:44:00Z' })
      }
      if (url === '/api/encounters/e-1' && method === 'GET') return json(detailOf(started ? after : before))
      return null
    })
  }

  it('PR #924 の M1：「受付済み」の受付で［診察を始める］を押すと、1件の受付を読み直して見出しに［状態を戻す］を出し、窓は読み直した戻す先（受付済み）と番号で開いて送る', async () => {
    const calls = startServer(
      { status: 'accepted', statusSequence: 1, everExaminationFinished: false, revert: null, openWork: null },
      { status: 'in_examination', statusSequence: 2, everExaminationFinished: false, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [] },
    )
    const header = await openExam()
    expect(within(header).queryByRole('button', { name: '状態を戻す' })).toBeNull()
    fireEvent.click(await screen.findByRole('button', { name: '診察を始める' }))
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    expect(header.textContent).toContain('受付の状態：診察中')
    fireEvent.click(button)
    const dialog = await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    await waitFor(() => expect(dialog.textContent).toContain('「診察中」から「受付済み」に戻します'))
    fireEvent.change(within(dialog).getByLabelText(/戻す理由/), { target: { value: '別の患者の受付で始めた' } })
    await waitFor(() => expect((within(dialog).getByRole('button', { name: '状態を戻す' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(within(dialog).getByRole('button', { name: '状態を戻す' }))
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST' && c.url === '/api/encounters/e-1/status-reverts')).toHaveLength(1))
    const posted = calls.find((c) => c.method === 'POST' && c.url === '/api/encounters/e-1/status-reverts')
    expect(posted?.body).toMatchObject({ patientId: taro.patientId, fromStatus: 'in_examination', toStatus: 'accepted', expectedSequence: 2 })
    expect(document.body.textContent).not.toContain('別の職員が先に')
  })

  it('PR #924 の M1：「予診済み」の受付で［診察を始める］を押すと、窓は前の読みの戻す先（受付済み）でなく、読み直した戻す先（予診済み）で開き、「別の職員が先に変えました」と出さない', async () => {
    const calls = startServer(
      { status: 'pre_examined', statusSequence: 2, everExaminationFinished: false, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [] },
      { status: 'in_examination', statusSequence: 3, everExaminationFinished: false, revert: { to: 'pre_examined', operation: 'appointment.manage', blockedBy: null }, openWork: [] },
    )
    const header = await openExam()
    fireEvent.click(await screen.findByRole('button', { name: '診察を始める' }))
    await waitFor(() => expect(header.textContent).toContain('受付の状態：診察中'))
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    fireEvent.click(button)
    const dialog = await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    expect(dialog.textContent).toContain('「診察中」から「予診済み」に戻します')
    expect(dialog.textContent).not.toContain('「診察中」から「受付済み」に戻します')
    fireEvent.change(within(dialog).getByLabelText(/戻す理由/), { target: { value: '別の患者の受付で始めた' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '状態を戻す' }))
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST' && c.url === '/api/encounters/e-1/status-reverts')).toHaveLength(1))
    expect(calls.find((c) => c.method === 'POST' && c.url === '/api/encounters/e-1/status-reverts')?.body).toMatchObject({ fromStatus: 'in_examination', toStatus: 'pre_examined', expectedSequence: 3 })
    expect(document.body.textContent).not.toContain('別の職員が先に')
  })

  const v1 = { subjective: '試験の訴え', objective: '', assessment: '', plan: '', addenda: [], voiding: null, rewriteOf: null, recordId: 'r-1', versionId: 'v-1', versionNumber: 1, author: doctor, finalizedAt: '2026-12-15T01:00:00Z', finalizedBy: doctor, clinicalAt: '2026-12-15T00:30:00Z', lastDraftedAt: '2026-12-15T01:00:00Z' }
  const correctionDraft = { subjective: '試験の訴え（書き足し）', objective: '', assessment: '', plan: '', recordId: 'r-1', versionNumber: 2, attemptNumber: 1, baseVersionId: 'v-1', correctionReason: '書き足す', rewriteOf: null, revision: 3, clinicalAt: '2026-12-15T00:30:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-15T01:50:00Z' }
  const withCorrection = (url: string, method: string) =>
    url === '/api/encounters/e-1/records' && method === 'GET' ? json({ encounterId: 'e-1', patientId: taro.patientId, finalizedVersions: [v1], myDrafts: [correctionDraft], otherDrafts: [] }) : null

  it('PR #924 の M2：「診察終了」から戻した「診察中」の受付で訂正を確定するとき、確かめの窓は受付の状態が「診察終了」になると出す（「変わりません」と出さない）', async () => {
    server([() => json(detailOf({ status: 'in_examination', statusSequence: 4, manualRevertCount: 1, everExaminationFinished: true, revert: null, openWork: null }))], undefined, withCorrection)
    await openExam()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて訂正を確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '訂正を確定する' })
    expect(dialog.textContent).toContain('受付の状態は「診察終了」になります。')
    expect(dialog.textContent).not.toContain('受付の状態は変わりません')
  })

  it('PR #924 の M2：「診察終了」のままの受付で訂正を確定するときは、今までどおり「受付の状態は変わりません」と出す', async () => {
    server([() => json(detailOf({ revert: null, openWork: null }))], undefined, withCorrection)
    await openExam()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて訂正を確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '訂正を確定する' })
    expect(dialog.textContent).toContain('受付の状態は変わりません。')
    expect(dialog.textContent).not.toContain('になります')
  })

  it('PR #924 の動作確認の Q3：保存していない入力があるときに［状態を戻す］で開いた窓を Esc で閉じると、フォーカスは body でなく［状態を戻す］に戻る（UI-7-6）', async () => {
    server([inExamination], undefined, (url, method) => {
      if (url === '/api/encounters/e-1/records' && method === 'POST') return json({ recordId: 'r-1', revision: 1 })
      if (url === '/api/records/r-1/draft' && method === 'PUT') return json({ revision: 2, lastDraftedAt: '2026-12-15T01:44:00Z', clinicalAtOutsideServiceDate: false })
      return null
    })
    const header = await openExam()
    const button = await within(header).findByRole('button', { name: '状態を戻す' })
    fireEvent.change(screen.getByLabelText(/^S（/), { target: { value: '試験の訴え：書きかけ' } })
    fireEvent.click(button)
    const dialog = await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    fireEvent.keyDown(dialog, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog', { name: '受付の状態を戻す' })).toBeNull())
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement).toBe(within(header).getByRole('button', { name: '状態を戻す' }))
  })

  it('PR #924 の画面の確認の M4：「診察中」から「受付済み」に戻して開き直すと、完了の知らせ（残るものを含む）へ記録の面を動かしてフォーカスを置き、［診察を始める］には置かない', async () => {
    const back = () => json(detailOf({ status: 'accepted', statusSequence: 4, everExaminationFinished: false, manualRevertCount: 1, revert: null, openWork: null }))
    server(
      [inExamination, inExamination, inExamination, back],
      () => json({ encounterId: 'e-1', status: 'accepted', revertedAt: '2026-12-15T01:45:00Z', openWork: [{ kind: 'clinical_record', state: 'draft', count: 1 }] }),
    )
    const header = await openExam()
    fireEvent.click(await within(header).findByRole('button', { name: '状態を戻す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付の状態を戻す' })
    await within(dialog).findByText(/戻します/)
    fireEvent.change(within(dialog).getByLabelText(/戻す理由/), { target: { value: '別の患者の受付で始めた' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '状態を戻す' }))
    await waitFor(() => expect(document.activeElement?.textContent ?? '').toMatch(/受付の状態を戻しました（\d\d:\d\d）.*この受付に残っているもの：医師の記録（下書き）1件。/))
    expect(screen.getByRole('button', { name: '診察を始める' })).not.toBe(document.activeElement)
  })
})
