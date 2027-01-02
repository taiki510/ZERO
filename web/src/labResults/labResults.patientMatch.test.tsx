// #534（検査結果の表示と医師の確認。リスクA）の受入テストのうち、画面の側の共通の【患者の照合】の読み出し側（LS-1・LS-2）と、
// 医師が見た値で確認すること（LS-3）。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。PR #854 の実装前の確かめ、臨床安全の必須3）。
// 設計：docs/specs/lab-results-review.md の 13.5（確かめの窓 LC の「送るもの」）、13.8（LS-1〜LS-7）、10.1 の LV-23、7節の 7.1・7.2・7.5。
// 試験の名前に LS の番号を入れる。架空の患者・架空の検査だけを使う。
//
// 部品の名前は設計メモにないので推測した（実装の PR で、実装者が下の MODULES の道・名前と props・応答の形に合わせてよい。
// 合わせ込みは、このファイルの先頭の定数と fixture の関数だけで済むようにした。workflow.md の「リスクAの実装前の確かめ」）：
// G1 LX（診察画面 X.参照「検査結果」）は web/src/labResults/LabResultsExam.tsx の LabResultsExam、LR（検査結果の画面）は
//    web/src/labResults/LabResultsScreen.tsx の LabResultsScreen。どちらも props に開いている患者 patient（PatientDetail）を受け、
//    session と canConfirm（医師か）を受ける。LR は LP・時系列から開く報告を initialReportId で受ける。
//    実装がまだないので、型検査とほかの試験を壊さないよう、部品は道を変数にした動的な import で読む（実装の後は静的な import に直してよい）。
// G2 7.1 の応答は { patientId, pendingCount, series[], reports[] }、7.2 の応答は先頭に patientId、今の値は items[]（resultId・versionNumber・valueText ほか）、
//    結び付けは link{ linkNo }。名前は 10.1 の LV 試験（tests/Zero.Api.Tests/Orders/Issue534LabReviewTestBase.cs の V1〜V5）と揃えた。
// G3 LX は、未確認の報告が1つなら、その報告を開いた状態で出る（13.3）。開いた報告は 7.2 で読む（13.5 の「窓に出した報告の 7.2 の応答」）。
// G4 読めないときの文は 13.8 の LS-1 の「検査結果を読み込めませんでした」を含む。確かめの窓は role="dialog"、名前は見出しの「検査結果を確認済みにする」。
//    報告の［確認済みにする］と窓の［確認済みにする］は同じ名前なので、窓の中のボタンは within(dialog) で選ぶ。
// 値で患者を見分ける：P1 の HbA1c は 7.40 %、P1′（同じ読み・生年月日の違う別の患者）は 8.30 %（CASE-01 の場面4と同じ形）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import type { ReactElement } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type PanelProps = { patient: PatientDetail; session: Session; canConfirm: boolean; initialReportId?: string }
type Panel = (props: PanelProps) => ReactElement
type Target = { label: string; path: string; exportName: string; reportId?: string }

const LX: Target = { label: 'LX（診察画面 X.参照）', path: './LabResultsExam', exportName: 'LabResultsExam' }
const LR: Target = { label: 'LR（検査結果の画面）', path: './LabResultsScreen', exportName: 'LabResultsScreen', reportId: 'r-1' }

async function load(target: Target): Promise<Panel> {
  const mod = (await import(/* @vite-ignore */ target.path)) as Record<string, Panel | undefined>
  const panel = mod[target.exportName]
  if (!panel) throw new Error(`${target.path} に ${target.exportName} がありません`)
  return panel
}

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

const session: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'record_history.read', 'lab_result.confirm'],
  idleTimeoutSeconds: 600, environment: null,
}

const p1 = {
  patientId: 'p-1',
  patientNumber: '0000101',
  name: '試験　春子',
  nameKana: 'シケン　ハルコ',
  birthDate: '1958-03-14',
  sex: 'female',
  age: 68,
  hasSameKana: true,
  hasActiveIdentityLink: false,
} as unknown as PatientDetail

const p1b = { ...p1, patientId: 'p-2', patientNumber: '0000102', birthDate: '1958-03-15' } as unknown as PatientDetail

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

/** 報告1つ分の中身。hba1c は届いた文字のまま（HZ-529）。 */
type Report = { patientId: string | null; reportId: string; linkNo: number; hba1c: string; hba1cId: string; hba1cVersion: number; fpgId: string }

const reportOf = (over: Partial<Report> = {}): Report => ({
  patientId: 'p-1',
  reportId: 'r-1',
  linkNo: 1,
  hba1c: '7.40',
  hba1cId: 'res-a1',
  hba1cVersion: 1,
  fpgId: 'res-f1',
  ...over,
})

const source = { sourceId: 'src-1', code: 'LABX', name: '架空検査センター' }

const items = (r: Report) => [
  {
    itemCode: 'HBA1C',
    itemName: 'HbA1c',
    resultId: r.hba1cId,
    versionNumber: r.hba1cVersion,
    valueText: r.hba1c,
    valueNumeric: Number(r.hba1c),
    unit: '%',
    referenceLow: '4.6',
    referenceHigh: '6.2',
    referenceText: null,
    referenceComparison: 'above',
    labFlag: 'H',
    correctionState: r.hba1cVersion > 1 ? 'corrected' : 'none',
    blockedCorrection: null,
  },
  {
    itemCode: 'FPG',
    itemName: '空腹時血糖',
    resultId: r.fpgId,
    versionNumber: 1,
    valueText: '130',
    valueNumeric: 130,
    unit: 'mg/dL',
    referenceLow: '70',
    referenceHigh: '109',
    referenceText: null,
    referenceComparison: 'above',
    labFlag: '',
    correctionState: 'none',
    blockedCorrection: null,
  },
]

/** 7.1 GET /api/patients/{patientId}/lab-results の応答（G2）。 */
function table(r: Report, patientId = r.patientId) {
  const point = (it: ReturnType<typeof items>[number]) => ({
    resultId: it.resultId,
    versionNumber: it.versionNumber,
    reportId: r.reportId,
    collectedOn: '2026-12-10',
    valueText: it.valueText,
    valueNumeric: it.valueNumeric,
    referenceLow: it.referenceLow,
    referenceHigh: it.referenceHigh,
    referenceComparison: it.referenceComparison,
    labFlag: it.labFlag,
    correctionState: it.correctionState,
    blockedCorrection: null,
  })
  return {
    patientId,
    pendingCount: 1,
    series: items(r).map((it) => ({
      sourceId: source.sourceId,
      itemCode: it.itemCode,
      unit: it.unit,
      sourceName: source.name,
      itemName: it.itemName,
      valueKind: 'numeric',
      otherUnitSeries: null,
      points: [point(it)],
    })),
    reports: [
      {
        reportId: r.reportId,
        collectedOn: '2026-12-10',
        reportedOn: '2026-12-12',
        source,
        link: { linkNo: r.linkNo, method: 'auto', identityDiffer: false, differingFields: [], labOrderId: 'lo-1', reviewer: doctor },
        reviewState: r.hba1cVersion > 1 ? 'pending-corrected' : 'pending',
        correctionState: r.hba1cVersion > 1 ? 'corrected' : 'none',
        blockedCorrection: null,
        lastReview: null,
        hasUrgentFlag: false,
        hasAbnormalFlag: true,
        hasOutOfReference: true,
      },
    ],
  }
}

/** 7.2 GET /api/lab-reports/{reportId} の応答（G2）。 */
function detail(r: Report, patientId: string | null = r.patientId) {
  return {
    patientId,
    reportId: r.reportId,
    accessionNo: 'LS-0001',
    collectedOn: '2026-12-10',
    reportedOn: '2026-12-12',
    source,
    reviewState: r.hba1cVersion > 1 ? 'pending-corrected' : 'pending',
    correctionState: r.hba1cVersion > 1 ? 'corrected' : 'none',
    blockedCorrections: [],
    orderedTests: ['HbA1c', '空腹時血糖'],
    link: { linkNo: r.linkNo, patientId, method: 'auto', identityDiffer: false, differingFields: [], reviewer: doctor },
    items: items(r),
    revisions: [{ revisionNo: 1, reportedOn: '2026-12-12', importedAt: '2026-12-12T00:10:00Z' }],
    reviews: [],
    links: [{ linkNo: r.linkNo, patientId, method: 'auto', differingFields: [], linkedAt: '2026-12-12T00:10:00Z', unlinkedAt: null }],
  }
}

type Call = { url: string; method: string; body: Record<string, unknown> | null }
type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response> | undefined

function serve(handler: Handler) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ url, method, body })
      const r = await handler(url, method, body)
      if (r !== undefined) return r
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return calls
}

const isTable = (url: string, patientId: string) => url.startsWith(`/api/patients/${patientId}/lab-results`)
const isDetail = (url: string, reportId: string) => url === `/api/lab-reports/${reportId}` || url.startsWith(`/api/lab-reports/${reportId}?`)
const isReview = (url: string, method: string) => method === 'POST' && /^\/api\/lab-reports\/[^/]+\/reviews$/.test(url)

async function show(target: Target, patient: PatientDetail) {
  const Panel = await load(target)
  const view = render(<Panel patient={patient} session={session} canConfirm initialReportId={target.reportId} />)
  return {
    switchTo: (next: PatientDetail) =>
      view.rerender(<Panel patient={next} session={session} canConfirm initialReportId={target.reportId === undefined ? undefined : 'r-2'} />),
  }
}

const settle = (ms = 50) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe.each([LX, LR])('LS-1：応答の先頭の patientId が開いている患者と違えば表示に使わない（HZ-007）— $label', (target) => {
  it('LS1_7.1 の応答の patientId が開いている患者と違えば「検査結果を読み込めませんでした」にし、その値を出さない', async () => {
    const other = reportOf({ hba1c: '8.30' })
    serve((url) => {
      if (isTable(url, 'p-1')) return json(table(other, 'p-2')) // 開いているのは P1。応答は P1′ のもの
      if (isDetail(url, 'r-1')) return json(detail(other, 'p-2'))
      return undefined
    })
    await show(target, p1)
    expect(await screen.findByText(/検査結果を読み込めませんでした/)).toBeTruthy()
    await settle()
    expect(screen.queryByText(/8\.30/)).toBeNull()
  })

  it('LS1_7.2 の応答の patientId が開いている患者と違う・null なら、その報告の値を出さず、確認の要求も出さない', async () => {
    for (const head of ['p-2', null]) {
      cleanup()
      const own = reportOf()
      const moved = reportOf({ hba1c: '8.30', hba1cId: 'res-x1', fpgId: 'res-x2' }) // 表を読んだ後に結び付け直された報告
      const calls = serve((url, method) => {
        if (isTable(url, 'p-1')) return json(table(own))
        if (isDetail(url, 'r-1')) return json(detail(moved, head))
        if (isReview(url, method)) return json({ reviewId: 'rv-1', reviewedBy: 'd-1', reviewedAt: '2026-12-16T01:00:00Z' }, 201)
        return undefined
      })
      await show(target, p1)
      await waitFor(() => expect(calls.some((c) => isDetail(c.url, 'r-1'))).toBe(true))
      await settle()
      expect(screen.queryByText(/8\.30/)).toBeNull()
      // 照らせなかった 7.2 から確認を作らない：［確認済みにする］があっても、押して窓の中でも押して、要求が出ない
      const open = screen.queryAllByRole('button', { name: '確認済みにする' })
      if (open.length > 0) {
        fireEvent.click(open[0])
        const dialog = screen.queryByRole('dialog', { name: '検査結果を確認済みにする' })
        if (dialog) fireEvent.click(within(dialog).getByRole('button', { name: '確認済みにする' }))
        await settle()
      }
      expect(calls.filter((c) => isReview(c.url, c.method))).toEqual([])
    }
  })
})

describe.each([LX, LR])('LS-2：患者を切り替えた後に届いた前の患者の応答を捨てる（HZ-006）— $label', (target) => {
  it('LS2_P1 の 7.1 の応答を遅らせ、P1′ に切り替えて P1′ の結果が出た後に返しても、P1 の値が出ない', async () => {
    let releaseP1: (() => void) | null = null
    const r1 = reportOf()
    const r2 = reportOf({ patientId: 'p-2', reportId: 'r-2', hba1c: '8.30', hba1cId: 'res-b1', fpgId: 'res-b2' })
    serve((url) => {
      if (isTable(url, 'p-1'))
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(json(table(r1))) // 応答自体は P1 の正しいもの（遅れて届くだけ）
        })
      if (isDetail(url, 'r-1')) return json(detail(r1))
      if (isTable(url, 'p-2')) return json(table(r2))
      if (isDetail(url, 'r-2')) return json(detail(r2))
      return undefined
    })
    const view = await show(target, p1)
    await waitFor(() => expect(releaseP1).not.toBeNull())
    view.switchTo(p1b)
    expect((await screen.findAllByText(/8\.30/)).length).toBeGreaterThan(0)
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 50))
    })
    await settle()
    expect(screen.queryByText(/7\.40/)).toBeNull()
    expect(screen.queryAllByText(/8\.30/).length).toBeGreaterThan(0)
  })

  it('LS2_P1 の報告の 7.2 の応答を遅らせ、P1′ に切り替えた後に返しても、P1 の報告の値が出ず、P1′ の画面から P1 の報告を確認できない', async () => {
    let releaseP1: (() => void) | null = null
    const r1 = reportOf()
    const r2 = reportOf({ patientId: 'p-2', reportId: 'r-2', hba1c: '8.30', hba1cId: 'res-b1', fpgId: 'res-b2' })
    const calls = serve((url, method) => {
      if (isTable(url, 'p-1')) return json(table({ ...r1, hba1c: '7.40' }))
      if (isDetail(url, 'r-1'))
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(json(detail({ ...r1, hba1c: '6.90' }))) // 7.2 だけにある値（7.1 の 7.40 と見分ける）
        })
      if (isTable(url, 'p-2')) return json(table(r2))
      if (isDetail(url, 'r-2')) return json(detail(r2))
      if (isReview(url, method)) return json({ reviewId: 'rv-1', reviewedBy: 'd-1', reviewedAt: '2026-12-16T01:00:00Z' }, 201)
      return undefined
    })
    const view = await show(target, p1)
    await waitFor(() => expect(releaseP1).not.toBeNull())
    view.switchTo(p1b)
    expect((await screen.findAllByText(/8\.30/)).length).toBeGreaterThan(0)
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 50))
    })
    await settle()
    expect(screen.queryByText(/6\.90/)).toBeNull()
    // P1′ の画面で確認しても、送るのは P1′ の報告・P1′ の患者・P1′ の値だけ
    const open = await screen.findAllByRole('button', { name: '確認済みにする' })
    fireEvent.click(open[0])
    const dialog = await screen.findByRole('dialog', { name: '検査結果を確認済みにする' })
    expect(within(dialog).queryByText(/6\.90|7\.40/)).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: '確認済みにする' }))
    await waitFor(() => expect(calls.some((c) => isReview(c.url, c.method))).toBe(true))
    for (const c of calls.filter((x) => isReview(x.url, x.method))) {
      expect(c.url).toBe('/api/lab-reports/r-2/reviews')
      expect(c.body?.patientId).toBe('p-2')
      expect([...((c.body?.resultIds as string[]) ?? [])].sort()).toEqual(['res-b1', 'res-b2'])
    }
  })
})

describe('LS-3：確認の要求は、開いている患者と、確かめの窓に出した 7.2 の応答の linkNo・resultIds で送る（REQ-604 の6。13.5）', () => {
  const before = reportOf() // 窓に出す値：HbA1c 7.40（版1）
  const after = reportOf({ hba1c: '7.70', hba1cId: 'res-a2', hba1cVersion: 2, linkNo: 1 }) // 窓を開いた後に届いた訂正（版2）

  function server() {
    let current = before
    const calls = serve((url, method) => {
      if (isTable(url, 'p-1')) return json(table(current))
      if (isDetail(url, 'r-1')) return json(detail(current))
      if (isReview(url, method)) return json({ reviewId: 'rv-1', reviewedBy: 'd-1', reviewedAt: '2026-12-16T01:00:00Z' }, 201)
      return undefined
    })
    return { calls, correct: () => (current = after) }
  }

  async function openDialog() {
    const open = await screen.findByRole('button', { name: '確認済みにする' })
    fireEvent.click(open)
    return await screen.findByRole('dialog', { name: '検査結果を確認済みにする' })
  }

  async function sentReview(calls: Call[]) {
    await waitFor(() => expect(calls.some((c) => isReview(c.url, c.method))).toBe(true))
    const reviews = calls.filter((c) => isReview(c.url, c.method))
    expect(reviews).toHaveLength(1)
    return reviews[0]
  }

  it('LS3_窓を開いた後に、別の resultIds（訂正の版2）を返す 7.2 にしても、送る patientId・linkNo・resultIds は窓に出した応答の値のまま', async () => {
    const { calls, correct } = server()
    await show(LX, p1)
    const dialog = await openDialog()
    expect(within(dialog).getAllByText(/7\.40/).length).toBeGreaterThan(0)
    correct() // ここから後の 7.1・7.2 の読みは版2（7.70）を返す
    fireEvent.click(within(dialog).getByRole('button', { name: '確認済みにする' }))
    const review = await sentReview(calls)
    expect(review.url).toBe('/api/lab-reports/r-1/reviews')
    expect(review.body?.patientId).toBe('p-1') // 画面が開いている患者
    expect(review.body?.linkNo).toBe(1)
    expect([...((review.body?.resultIds as string[]) ?? [])].sort()).toEqual(['res-a1', 'res-f1']) // 窓に出した版1の値。版2の res-a2 ではない
    expect(typeof review.body?.requestId).toBe('string')
  })

  it('LS3_報告を出した後・窓を開く前に訂正が届いても、窓は読み直さず出した値（7.40）を並べ、その値の ID で送る', async () => {
    const { calls, correct } = server()
    await show(LX, p1)
    expect((await screen.findAllByText(/7\.40/)).length).toBeGreaterThan(0)
    correct()
    const dialog = await openDialog()
    expect(within(dialog).getAllByText(/7\.40/).length).toBeGreaterThan(0)
    expect(within(dialog).queryByText(/7\.70/)).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: '確認済みにする' }))
    const review = await sentReview(calls)
    expect(review.body?.patientId).toBe('p-1')
    expect(review.body?.linkNo).toBe(1)
    expect([...((review.body?.resultIds as string[]) ?? [])].sort()).toEqual(['res-a1', 'res-f1'])
  })
})
