// #848 の受入テスト（実装前。リスクA）：病名の取消の画面 U-5（面D1 の［取消にする］・確かめの窓D5・取消の後・取消の段・段D3 の取消の帯・古い表示）。
// 画面の設計の正本は docs/specs/diseases-ui.md 14節（DU-8〜DU-12・DC-V1〜DC-V9）、API の形の正本は docs/specs/diseases.md 15.5。
// 要求：REQ-406 の10・11・19、REQ-407 の8。危険事象：HZ-125・HZ-152・HZ-155。偽の API で確かめる（通し試験は web/e2e/disease-cancel.e2e.ts）。
// 「今日」は試験の時計で 2026-12-18 10:30（Asia/Tokyo）に固定する（DC-V2 の「今日の日付は試験の時計で固定する」）。架空の患者・架空の病名だけを使う。
// ただし「DU-10・14.3：「今日」は Asia/Tokyo で決める」の2本は、日本時間と UTC で日付が分かれる時刻（UTC 2026-12-17 15:30）と、端末の時間帯 UTC で動かす。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel, type DiseaseSummary } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

/** 2026-12-18 10:30（Asia/Tokyo）。 */
const NOW = new Date('2026-12-18T01:30:00Z')
const TODAY = '2026-12-18'

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const otherDoctor = { staffId: 'd-2', displayName: '架空 二郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 't', status, ...extra }, status)

const patientOf = (id: string, number: string, name: string, kana: string, sameKana = false) =>
  ({ patientId: id, patientNumber: number, name, nameKana: kana, birthDate: '1980-01-01', sex: 'male', age: 46, hasSameKana: sameKana }) as unknown as PatientDetail

const p1 = patientOf('p-1', '12340', '架空　太郎', 'カクウ　タロウ', true)
const p1b = patientOf('p-2', '56780', '架空　太朗', 'カクウ　タロウ', true)

type RowOpts = Partial<{ diseaseId: string; versionId: string; versionNumber: number; name: string; coded: boolean; startedOn: string; suspected: boolean; primary: boolean; outcome: string; outcomeOn: string | null }>

/** 医師の一覧（GET /api/encounters/{id}/diseases）の今の病名の行（diseases.md 6.4）。 */
function row(o: RowOpts = {}) {
  const coded = o.coded ?? true
  const name = o.name ?? '脂質異常症'
  return {
    diseaseId: o.diseaseId ?? 'dz-1',
    versionId: o.versionId ?? 'v-list',
    versionNumber: o.versionNumber ?? 1,
    changeKind: 'added',
    correctionReason: null,
    name: coded ? { coded: true, code: 'ZD9003', claimCode: '9000003', name, releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' } : { coded: false, name },
    modifiers: [],
    displayName: name,
    startedOn: o.startedOn ?? '2026-12-10',
    suspected: o.suspected ?? false,
    primary: o.primary ?? false,
    outcome: o.outcome ?? 'none',
    outcomeOn: o.outcomeOn ?? null,
    finalizedBy: doctor,
    finalizedAt: '2026-12-10T01:12:00Z',
    encounterId: 'e-0',
    availability: 'ok',
    changedInThisEncounter: false,
    lastCorrectedVersionNumber: null,
  }
}

type CancelledOpts = Partial<{ diseaseId: string; name: string; cause: 'mixup' | 'other'; reason: string; by: typeof doctor; at: string; versionNumber: number }>

/** 一覧の cancelled の1件（diseases.md 15.5.4）。 */
function cancelledItem(o: CancelledOpts = {}) {
  return {
    diseaseId: o.diseaseId ?? 'dz-c1',
    versionNumber: o.versionNumber ?? 1,
    displayName: o.name ?? '架空の取消した病名',
    startedOn: '2026-12-10',
    outcome: 'none',
    outcomeOn: null,
    cancellation: {
      cancelledAt: o.at ?? '2026-12-18T01:34:00Z',
      cancelledBy: o.by ?? doctor,
      cause: o.cause ?? 'mixup',
      reason: o.reason ?? '架空の理由：同じ読みの別の患者（患者ID 0056780）の病名を付けた。',
      cancelledVersionNumber: o.versionNumber ?? 1,
      encounterId: 'e-1',
    },
  }
}

const listOf = (current: unknown[], cancelled: unknown[] = [], encounterId = 'e-1', patientId = 'p-1') => json({ encounterId, patientId, current, cancelled })

type Ver = { versionNumber: number; changeKind: string; encounterId: string; serviceDate: string; finalizedAt?: string }
type PreviewOpts = Partial<{
  encounterId: string
  patientId: string
  serviceDate: string
  acceptedAt: string
  status: string
  diseaseId: string
  versionId: string
  versionNumber: number
  displayName: string
  coded: boolean
  startedOn: string
  suspected: boolean
  primary: boolean
  outcome: string
  outcomeOn: string | null
  created: { encounterId: string; serviceDate: string; createdInThisEncounter: boolean }
  versions: Ver[]
  addable: { encounterId: string; serviceDate: string; status: string }[]
  sent: { encounterId: string; serviceDate: string }[]
}>

/** 取消の前の読み（GET /api/diseases/{id}/cancellation-preview。diseases.md 15.5.2）の応答。既定は「今日の受付で付けた、版1つ、付け直せる受付あり、送っていない」（DC-V2 の (a)）。 */
function preview(o: PreviewOpts = {}) {
  const encounterId = o.encounterId ?? 'e-1'
  const serviceDate = o.serviceDate ?? TODAY
  return {
    encounterId,
    patientId: o.patientId ?? 'p-1',
    encounter: { serviceDate, acceptedAt: o.acceptedAt ?? '2026-12-18T00:55:00Z', status: o.status ?? 'in_examination' },
    disease: {
      diseaseId: o.diseaseId ?? 'dz-1',
      versionId: o.versionId ?? 'v-cur',
      versionNumber: o.versionNumber ?? 1,
      displayName: o.displayName ?? '脂質異常症',
      coded: o.coded ?? true,
      startedOn: o.startedOn ?? '2026-12-10',
      suspected: o.suspected ?? false,
      primary: o.primary ?? false,
      outcome: o.outcome ?? 'none',
      outcomeOn: o.outcomeOn ?? null,
    },
    createdEncounter: o.created ?? { encounterId, serviceDate, createdInThisEncounter: true },
    versions: (o.versions ?? [{ versionNumber: 1, changeKind: 'added', encounterId, serviceDate }]).map((v) => ({ finalizedAt: `${v.serviceDate}T01:12:00Z`, ...v })),
    addableEncounters: o.addable ?? [{ encounterId, serviceDate, status: 'in_examination' }],
    sentEncounters: o.sent ?? [],
  }
}

const cancelOk = (cause: 'mixup' | 'other' = 'mixup', sentEncounterCount = 0) =>
  json({ diseaseId: 'dz-1', cancelledAt: '2026-12-18T01:34:00Z', cause, encounterId: 'e-1', sentEncounterCount })

type Call = { url: string; method: string; body: Record<string, unknown> | null }
type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response | undefined> | undefined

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

const isList = (url: string, e = 'e-1') => new RegExp(`^/api/encounters/${e}/diseases(\\?|$)`).test(url)
const isPreview = (url: string, d = 'dz-1') => url.startsWith(`/api/diseases/${d}/cancellation-preview`)
const isCancel = (url: string, d = 'dz-1') => url === `/api/diseases/${d}/cancel`

type Scene = {
  rows?: ReturnType<typeof row>[]
  cancelled?: unknown[]
  preview?: (n: number) => Response | Promise<Response>
  cancel?: (body: Record<string, unknown> | null, n: number) => Response | Promise<Response>
  history?: (url: string) => Response | undefined
}

/** 一覧・取消の前の読み・取消の偽の口。取消が 200 で通ったら、一覧の読み直しは取消した病名を cancelled に移した形を返す。 */
function scene(s: Scene = {}) {
  const rows = s.rows ?? [row()]
  const cancelled = s.cancelled ?? []
  let done = false
  let previews = 0
  let cancels = 0
  const calls = serve(async (url, method, body) => {
    if (isList(url) && method === 'GET') return done ? listOf(rows.filter((r) => r.diseaseId !== 'dz-1'), [cancelledItem({ diseaseId: 'dz-1', name: '脂質異常症' }), ...cancelled]) : listOf(rows, cancelled)
    if (isPreview(url) && method === 'GET') {
      previews += 1
      return s.preview ? s.preview(previews) : json(preview())
    }
    if (isCancel(url) && method === 'POST') {
      cancels += 1
      const r = await (s.cancel ? s.cancel(body, cancels) : cancelOk())
      if (r.ok) done = true
      return r
    }
    return s.history?.(url)
  })
  return calls
}

type ShowOpts = { status?: 'accepted' | 'in_examination' | 'examination_finished' | 'awaiting_billing' | 'settled' | 'cancelled'; serviceDate?: string; encounterLine?: string; onSummary?: (s: DiseaseSummary) => void }

function show(opts: ShowOpts = {}) {
  const props = (patient: PatientDetail, encounterId: string) => ({
    encounterId,
    patient,
    encounterStatus: opts.status ?? 'in_examination',
    serviceDate: opts.serviceDate ?? TODAY,
    // 画面X の受付の見出しの文（今の ExamScreen は前の日の受付でも「本日」を付ける。窓D5 の受付の行は、この文の「本日」をそのまま使ってはいけない）
    encounterLine: opts.encounterLine ?? '本日 09:55 受付　糖尿病内科　担当 架空 一郎　再診',
    accessReason: null,
    onSummary: opts.onSummary ?? (() => undefined),
    onDirtyChange: () => undefined,
  })
  const r = render(<DiseasePanel {...props(p1, 'e-1')} />)
  return { ...r, switchTo: (patient: PatientDetail, encounterId: string) => r.rerender(<DiseasePanel {...props(patient, encounterId)} />) }
}

const wait = (ms: number) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const posts = (calls: Call[]) => calls.filter((c) => c.method === 'POST')
const previewCalls = (calls: Call[]) => calls.filter((c) => c.method === 'GET' && c.url.includes('/cancellation-preview'))

/** 一覧の、病名の名前の行。 */
async function rowOf(name: string): Promise<HTMLElement> {
  const cell = await screen.findByText(name, { selector: 'td *, td' })
  return cell.closest('tr') as HTMLElement
}

/** 行の［取消にする］を押し、窓D5 を返す（読み込みは待たない）。 */
async function pressCancel(name = '脂質異常症'): Promise<HTMLElement> {
  const r = await rowOf(name)
  const b = within(r).getByRole('button', { name: '取消にする' })
  await waitFor(() => expect(b.hasAttribute('disabled')).toBe(false))
  fireEvent.click(b)
  return screen.findByRole('dialog')
}

/** 窓D5 を開き、取消の前の読みの内容が出るまで待つ。 */
async function openCancel(name = '脂質異常症'): Promise<HTMLElement> {
  const d = await pressCancel(name)
  await within(d).findByRole('radio', { name: /取り違え/ })
  return d
}

/** 開いている窓D5 の、取消の前の読みの内容が出るまで待って返す。 */
async function openedContent(): Promise<HTMLElement> {
  const d = await screen.findByRole('dialog')
  await within(d).findByRole('radio', { name: /取り違え/ })
  return d
}

const sendButton = (d: HTMLElement) => within(d).getByRole('button', { name: '取消にする' })
const reasonBox = (d: HTMLElement) => within(d).getByLabelText(/理由（1〜500文字/)

function fill(d: HTMLElement, cause: 'mixup' | 'other' = 'mixup', reason = '架空の理由：同じ読みの別の患者に付けた') {
  fireEvent.click(within(d).getByRole('radio', { name: cause === 'mixup' ? /取り違え/ : /その他/ }))
  fireEvent.change(reasonBox(d), { target: { value: reason } })
}

function ackAll(d: HTMLElement) {
  for (const c of within(d).queryAllByRole('checkbox')) if (!(c as HTMLInputElement).checked) fireEvent.click(c)
}

/** 取消の段（「取消（N件）」の見出しの行と［表示する］／［隠す］を含む要素）。 */
function cancelledGroup(n: number): HTMLElement {
  let el: HTMLElement | null = screen.getAllByText(new RegExp(`取消（${n}件）`))[0]
  while (el !== null && within(el).queryByRole('button', { name: /^(表示する|隠す)$/ }) === null) el = el.parentElement
  if (el === null) throw new Error(`取消（${n}件）の段に［表示する］がない`)
  return el
}

/** 開いた取消の段の、取消した病名1件の枠（病名から、理由の行を含むところまで上る）。 */
function itemOf(name: string): HTMLElement {
  let el: HTMLElement = screen.getByText(name)
  while (el.parentElement !== null && !/理由：/.test(el.textContent ?? '')) el = el.parentElement
  return el
}

/** 前の受付（2026-12-10）で付き、その受付を会計連携で送った病名（DC-V2 の (b)）。 */
const fromEarlier = (o: PreviewOpts = {}) =>
  preview({
    created: { encounterId: 'e-0', serviceDate: '2026-12-10', createdInThisEncounter: false },
    versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-0', serviceDate: '2026-12-10' }],
    sent: [{ encounterId: 'e-0', serviceDate: '2026-12-10' }],
    ...o,
  })

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('14.2：取消の入口（REQ-406 の7、UI-2-6）', () => {
  it('14.2_［取消にする］は継続中・転帰済みの今の病名の行に出て、段D3（版の履歴）には出ない', async () => {
    scene({
      rows: [row(), row({ diseaseId: 'dz-2', versionId: 'v-2', name: '急性上気道炎', outcome: 'cured', outcomeOn: '2026-12-15' })],
      history: (url) => (url.startsWith('/api/diseases/dz-1/versions') ? json({ encounterId: 'e-1', patientId: 'p-1', diseaseId: 'dz-1', versions: [row()], cancellation: null }) : undefined),
    })
    show()
    expect(within(await rowOf('脂質異常症')).getByRole('button', { name: '取消にする' })).toBeTruthy()
    fireEvent.click(screen.getAllByRole('button', { name: '表示する' })[0])
    expect(within(await rowOf('急性上気道炎')).getByRole('button', { name: '取消にする' })).toBeTruthy()
    fireEvent.click(within(await rowOf('脂質異常症')).getByRole('button', { name: '履歴を見る' }))
    const history = await screen.findByRole('region', { name: '病名の版の履歴' })
    await within(history).findByText('第1版')
    expect(within(history).queryByRole('button', { name: '取消にする' })).toBeNull()
  })

  it('14.2_受付済みでは付ける・変える操作は押せないまま、［取消にする］は押せる', async () => {
    scene()
    show({ status: 'accepted' })
    const r = await rowOf('脂質異常症')
    await waitFor(() => expect(within(r).getByRole('button', { name: '取消にする' }).hasAttribute('disabled')).toBe(false))
    expect(within(r).getByRole('button', { name: '転帰を付ける' }).hasAttribute('disabled')).toBe(true)
  })

  for (const status of ['examination_finished', 'awaiting_billing', 'settled'] as const) {
    it(`14.2_REQ406_7_${status} の受付では、付ける・転帰・主病と疑い・訂正の入口を出さず、［取消にする］だけを出し、取消の入口を示す文を出す`, async () => {
      scene()
      show({ status })
      const r = await rowOf('脂質異常症')
      await waitFor(() => expect(within(r).getByRole('button', { name: '取消にする' }).hasAttribute('disabled')).toBe(false))
      for (const name of ['病名を付ける', '転帰を付ける', '主病・疑いを変える', '訂正する']) expect(screen.queryByRole('button', { name })).toBeNull()
      expect(norm(document.body)).toContain('記録を確定した後の受付では、病名を付けたり変えたりできません。取り違えて付けた病名は、［取消にする］で取り消せます。')
    })
  }

  it('14.2_取消の受付では［取消にする］を出さない', async () => {
    scene()
    show({ status: 'cancelled' })
    await rowOf('脂質異常症')
    expect(screen.queryByRole('button', { name: '取消にする' })).toBeNull()
  })
})

describe('DU-8：取消の前の読みと、誰の・どの病名を取消にするか（REQ-406 の6・19、HZ-125）', () => {
  it('DU8_［取消にする］で先に窓を開き、読み込みの間は［やめる］だけ。読みは押した行の diseaseId と開いている受付の encounterId だけで呼ぶ', async () => {
    let release: (() => void) | null = null
    const calls = scene({
      rows: [row(), row({ diseaseId: 'dz-2', versionId: 'v-2', name: '本態性高血圧症' })],
      preview: () =>
        new Promise<Response>((resolve) => {
          release = () => resolve(json(preview()))
        }),
    })
    show()
    const d = await pressCancel('脂質異常症')
    expect(within(d).getByText(/取消の前の確認を読み込んでいます…/)).toBeTruthy()
    expect(within(d).getByRole('button', { name: 'やめる' })).toBeTruthy()
    expect(within(d).queryByRole('button', { name: '取消にする' })).toBeNull()
    expect(within(d).queryByText(/脂質異常症/)).toBeNull()
    const read = previewCalls(calls)
    expect(read).toHaveLength(1)
    expect(read[0].url).toBe('/api/diseases/dz-1/cancellation-preview?encounterId=e-1')
    await act(async () => {
      release?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(await within(d).findByText('脂質異常症')).toBeTruthy()
  })

  it('DU8_取消の要求は URL が押した行の病名、本文が開いている受付の patientId・encounterId と、取消の前の読みが返した今の版（一覧の版でない）', async () => {
    const calls = scene({ preview: () => json(preview({ versionId: 'v-cur', versionNumber: 2 })) })
    show()
    const d = await openCancel()
    fill(d, 'mixup', '架空の理由：同じ読みの別の患者に付けた')
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    const post = posts(calls)[0]
    expect(post.url).toBe('/api/diseases/dz-1/cancel')
    expect(post.body).toEqual({ requestId: expect.any(String), patientId: 'p-1', encounterId: 'e-1', versionId: 'v-cur', cause: 'mixup', reason: '架空の理由：同じ読みの別の患者に付けた' })
  })

  for (const [e, p] of [
    ['e-1', 'p-2'],
    ['e-9', 'p-1'],
  ] as const) {
    it(`DU8_取消の前の読みの応答の先頭が開いている受付・患者と合わない（encounterId=${e}・patientId=${p}）と、内容を出さず［取消にする］を出さない`, async () => {
      const calls = scene({ preview: () => json(preview({ encounterId: e, patientId: p, displayName: '別人の架空病名' })) })
      show()
      const d = await pressCancel()
      expect(await within(d).findByText('取消の前の確認を読み込めませんでした。［やめる］を押して、もう一度やり直してください。')).toBeTruthy()
      expect(within(d).queryByText(/別人の架空病名/)).toBeNull()
      expect(within(d).queryByRole('button', { name: '取消にする' })).toBeNull()
      expect(posts(calls)).toHaveLength(0)
    })
  }

  it('DU8_HZ125_P1 の取消の前の読みを遅らせたまま P1′ に切り替えると窓が閉じ、後から届いた P1 の応答は P1′ の面に出ない', async () => {
    let releaseP1: (() => void) | null = null
    const calls = serve((url, method) => {
      if (isList(url, 'e-1')) return listOf([row({ name: 'P1の架空病名' })])
      if (isList(url, 'e-2')) return listOf([row({ diseaseId: 'dz-2', versionId: 'v-22', name: 'P1′の架空病名' })], [], 'e-2', 'p-2')
      if (isPreview(url, 'dz-1'))
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(json(preview({ displayName: 'P1の架空病名' })))
        })
      if (isPreview(url, 'dz-2')) return json(preview({ encounterId: 'e-2', patientId: 'p-2', diseaseId: 'dz-2', versionId: 'v-22', displayName: 'P1′の架空病名' }))
      if (method === 'POST') return json({ diseaseId: 'dz-2', cancelledAt: '2026-12-18T01:34:00Z', cause: 'mixup', encounterId: 'e-2', sentEncounterCount: 0 })
      return undefined
    })
    const view = show()
    await pressCancel('P1の架空病名')
    view.switchTo(p1b, 'e-2')
    await screen.findByText('P1′の架空病名')
    expect(screen.queryByRole('dialog')).toBeNull()
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByText(/P1の架空病名/)).toBeNull()
    // P1′ の行から開き直した窓は P1′ の病名で、要求は P1′ の受付・患者を持つ
    const d = await openCancel('P1′の架空病名')
    expect(within(d).queryByText(/P1の架空病名/)).toBeNull()
    fill(d)
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0].url).toBe('/api/diseases/dz-2/cancel')
    expect(posts(calls)[0].body).toMatchObject({ patientId: 'p-2', encounterId: 'e-2', versionId: 'v-22' })
  })

  it('DU8_DC-V9_結果の分からない取消の後に患者を切り替えると窓と［取消にできたか確かめる］が閉じ、次の取消は新しい requestId で送る', async () => {
    const calls = serve((url, method) => {
      if (isList(url, 'e-1')) return listOf([row()])
      if (isList(url, 'e-2')) return listOf([row({ diseaseId: 'dz-2', versionId: 'v-22', name: '本態性高血圧症' })], [], 'e-2', 'p-2')
      if (isPreview(url, 'dz-1')) return json(preview())
      if (isPreview(url, 'dz-2')) return json(preview({ encounterId: 'e-2', patientId: 'p-2', diseaseId: 'dz-2', versionId: 'v-22', displayName: '本態性高血圧症' }))
      if (isCancel(url, 'dz-1') && method === 'POST') return problem(503, 'commit-outcome-unknown')
      if (isCancel(url, 'dz-2') && method === 'POST') return json({ diseaseId: 'dz-2', cancelledAt: '2026-12-18T01:34:00Z', cause: 'mixup', encounterId: 'e-2', sentEncounterCount: 0 })
      return undefined
    })
    const view = show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await within(d).findByRole('button', { name: '取消にできたか確かめる' })
    view.switchTo(p1b, 'e-2')
    await screen.findByText('本態性高血圧症')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByRole('button', { name: '取消にできたか確かめる' })).toBeNull()
    const d2 = await openCancel('本態性高血圧症')
    fill(d2)
    fireEvent.click(sendButton(d2))
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    const [a, b] = posts(calls)
    expect(b.body?.requestId).not.toBe(a.body?.requestId)
    expect(b.body).toMatchObject({ patientId: 'p-2', encounterId: 'e-2' })
  })

  it('DU8_窓を開き直すたびに新しい requestId を作る', async () => {
    const calls = scene({ cancel: () => problem(400, 'cancel-reason-too-long') })
    show()
    let d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    expect(posts(calls)[1].body?.requestId).not.toBe(posts(calls)[0].body?.requestId)
  })
})

describe('DU-9・14.3：窓D5 に出すもの（REQ-406 の19）', () => {
  it('DU9_患者の枠は帯2と同じ値（患者ID・氏名・カナ・生年月日と年齢・性別・同じ読みの印）、受付の行は取消の前の読みの日時・状態と画面X の診療科・担当医、戻せないことを常に出す', async () => {
    scene()
    show()
    const d = await openCancel()
    const t = norm(d)
    expect(within(d).getByRole('heading', { name: '病名を取消にする' })).toBeTruthy()
    expect(t).toMatch(/患者ID\s*0*12340/)
    expect(t).toMatch(/架空\s太郎/)
    expect(t).toMatch(/カクウ\sタロウ/)
    expect(t).toContain('1980/01/01（満46歳）')
    expect(t).toContain('男')
    expect(t).toContain('同じ読みの患者あり')
    expect(t).toMatch(/操作している受付：2026\/12\/18 09:55 受付（本日）\s*糖尿病内科\s*担当 架空 一郎\s*診察中/)
    expect(t).toContain('次の病名を取消にします。取消にした病名は元に戻せません。')
    // アレルギーの行は置かない（14.3）
    expect(t).not.toContain('アレルギー')
  })

  it('DU9_取消にする病名は、疑い・主病の偽の値も省かずに書き、マスタにない病名の印を出す', async () => {
    scene({ preview: () => json(preview({ displayName: '架空の自由記述の病名', coded: false, suspected: false, primary: false, outcome: 'none' })) })
    show()
    const d = await openCancel()
    expect(norm(d)).toMatch(/疑い：なし\s*主病：いいえ\s*開始日 2026\/12\/10\s*転帰：継続/)
    expect(within(d).getByText('マスタにない病名')).toBeTruthy()
  })

  it('DU9_転帰済みの病名は転帰と転帰日、主病・疑いの真の値を書く', async () => {
    scene({ preview: () => json(preview({ suspected: true, primary: true, outcome: 'cured', outcomeOn: '2026-12-15' })) })
    show()
    const d = await openCancel()
    expect(norm(d)).toMatch(/疑い：あり\s*主病：はい\s*開始日 2026\/12\/10\s*転帰：治ゆ 2026\/12\/15/)
  })

  it('DU9_版が2つ以上なら版の履歴（新しい順）を出し、版が1つなら出さない', async () => {
    scene({
      preview: (n) =>
        json(
          n === 1
            ? preview({ versionNumber: 2, versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: TODAY }, { versionNumber: 2, changeKind: 'updated', encounterId: 'e-1', serviceDate: TODAY }] })
            : preview(),
        ),
    })
    show()
    let d = await openCancel()
    const table = within(d).getByRole('table', { name: /版の履歴/ })
    const rows = within(table).getAllByRole('row').slice(1)
    expect(norm(rows[0])).toMatch(/第2版/)
    expect(norm(rows[1])).toMatch(/第1版/)
    expect(norm(d)).toContain('第2版（版は2つ）')
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    d = await openCancel()
    expect(within(d).queryByRole('table', { name: /版の履歴/ })).toBeNull()
  })

  it('DU9_窓を開いている間に一覧を読み直して行の中身が変わっても、窓の病名は書き換えない', async () => {
    let listReads = 0
    serve((url, method) => {
      if (isList(url) && method === 'GET') {
        listReads += 1
        return listOf([row({ name: listReads === 1 ? '脂質異常症' : '架空の書き換わった病名', versionId: `v-list-${listReads}` })])
      }
      if (isPreview(url)) return json(preview())
      return undefined
    })
    show()
    const d = await openCancel()
    // タブが見えるようになった（前に読んでから15秒以上たった）ので一覧を読み直す（14.7）
    vi.setSystemTime(new Date(NOW.getTime() + 20_000))
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
    await waitFor(() => expect(listReads).toBeGreaterThanOrEqual(2))
    await wait(30)
    expect(within(d).getByText('脂質異常症')).toBeTruthy()
    expect(within(d).queryByText('架空の書き換わった病名')).toBeNull()
  })
})

describe('DC-V2・14.3：前からある病名・付け直せる受付・送った受付の注意（REQ-406 の19、HZ-152。#928 の臨床安全 S1）', () => {
  it('DC-V2_(a)_今日の受付で付けた版1つ・付け直せる受付あり・送っていない：前からある病名の注意とチェックを出さず、札は「この受付（2026/12/18・本日）」', async () => {
    scene()
    show()
    const d = await openCancel()
    const t = norm(d)
    expect(t).toContain('この受付（2026/12/18・本日）')
    expect(t).toContain('第1版（版は1つ）')
    expect(t).toContain('この受付（2026/12/18・本日・診察中）')
    expect(t).not.toMatch(/付いた病名です|変えた版がある病名です/)
    expect(t).not.toMatch(/病名を付けられる受付（受付済み・診察中）がありません/)
    expect(t).not.toMatch(/会計連携で送られています/)
    expect(within(d).queryAllByRole('checkbox')).toHaveLength(0)
  })

  it('DC-V2_(b)_前の受付から付いて送った病名：付いた受付の日と「操作している受付と別」、前からある病名の注意 (a) とチェック、送った受付の日の注意（送った受付にはチェックを置かない）', async () => {
    scene({ preview: () => json(fromEarlier()) })
    show()
    const d = await openCancel()
    const t = norm(d)
    expect(t).toContain('2026/12/10 の受付（操作している受付と別）')
    expect(t).toContain('2026/12/10 の受付で付いた病名です（操作している受付で付けた病名ではありません）。取消にすると、ほかの受付の版も含めて病名ごと外れます。')
    expect(t).toContain('会計連携で送られています（2026/12/10 の受付）。取消にすると、その受付に「送った後に変わった」の印が付きます。')
    const boxes = within(d).getAllByRole('checkbox')
    expect(boxes).toHaveLength(1)
    expect(within(d).getByRole('checkbox', { name: '前の日・ほかの受付の版がある病名を、その版も含めて病名ごと取消にすることを確かめた' })).toBeTruthy()
    // 注意は赤系（エラー）の形にしない（UI-8-4）。role="alert" の知らせに入れない
    for (const a of within(d).queryAllByRole('alert')) expect(norm(a)).not.toMatch(/付いた病名です|会計連携で送られています/)
  })

  it('DC-V2_(b)_送った受付が2つなら、日を「、」で並べ、数は出さない', async () => {
    scene({
      preview: () =>
        json(
          fromEarlier({
            sent: [
              { encounterId: 'e-0', serviceDate: '2026-12-10' },
              { encounterId: 'e-5', serviceDate: '2026-12-14' },
            ],
          }),
        ),
    })
    show()
    const d = await openCancel()
    expect(norm(d)).toContain('会計連携で送られています（2026/12/10 の受付、2026/12/14 の受付）')
    expect(norm(d)).not.toMatch(/2件|２件/)
  })

  it('DC-V2_(c)_付け直せる受付がない：「付け直せる受付」の行を出さず、注意とチェックを出す', async () => {
    scene({ preview: () => json(preview({ addable: [] })) })
    show()
    const d = await openCancel()
    const t = norm(d)
    expect(t).not.toContain('付け直せる受付 ')
    expect(t).toContain('この患者には、病名を付けられる受付（受付済み・診察中）がありません。誤って取消にすると、次の受付まで付け直せません。')
    expect(within(d).getAllByRole('checkbox')).toHaveLength(1)
    expect(within(d).getByRole('checkbox', { name: '付け直せる受付がなく、誤って取消にすると次の受付まで付け直せないことを確かめた' })).toBeTruthy()
  })

  it('DC-V2_(d)_S1_前の日の受付（会計済み）を開き、その受付で付けた病名（後の版なし）：前からある病名の注意 (b) とチェックが出て、「本日」がどこにも出ず、札に日付が入る', async () => {
    scene({
      preview: () =>
        json(
          preview({
            serviceDate: '2026-12-10',
            acceptedAt: '2026-12-10T05:00:00Z',
            status: 'settled',
            created: { encounterId: 'e-1', serviceDate: '2026-12-10', createdInThisEncounter: true },
            versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: '2026-12-10' }],
            addable: [],
          }),
        ),
    })
    show({ status: 'settled', serviceDate: '2026-12-10', encounterLine: '本日 14:00 受付　糖尿病内科　担当 架空 二郎　再診' })
    const d = await openCancel()
    const t = norm(d)
    expect(t).toContain('2026/12/10 の受付で付いた病名です（今日付けた病名ではありません）。取消にすると、ほかの受付の版も含めて病名ごと外れます。')
    expect(within(d).getByRole('checkbox', { name: '前の日・ほかの受付の版がある病名を、その版も含めて病名ごと取消にすることを確かめた' })).toBeTruthy()
    expect(t).toMatch(/操作している受付：2026\/12\/10 14:00 受付\s*糖尿病内科\s*担当 架空 二郎\s*会計済み/)
    expect(t).toContain('この受付（2026/12/10）')
    expect(t).not.toContain('本日')
  })

  it('DC-V2_(d)_S1_前の日の受付で付け、後の受付（2026/12/14）で変えた版がある病名：注意は最初に当たる (b) の文だけ。今日の受付が付け直せる受付なら「本日」はその札にだけ付く', async () => {
    scene({
      preview: () =>
        json(
          preview({
            serviceDate: '2026-12-10',
            acceptedAt: '2026-12-10T05:00:00Z',
            status: 'settled',
            versionNumber: 2,
            created: { encounterId: 'e-1', serviceDate: '2026-12-10', createdInThisEncounter: true },
            versions: [
              { versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: '2026-12-10' },
              { versionNumber: 2, changeKind: 'updated', encounterId: 'e-3', serviceDate: '2026-12-14' },
            ],
            addable: [{ encounterId: 'e-9', serviceDate: TODAY, status: 'in_examination' }],
          }),
        ),
    })
    show({ status: 'settled', serviceDate: '2026-12-10', encounterLine: '本日 14:00 受付　糖尿病内科　担当 架空 二郎　再診' })
    const d = await openCancel()
    const t = norm(d)
    expect(t).toContain('2026/12/10 の受付で付いた病名です（今日付けた病名ではありません）。')
    expect(t).not.toContain('ほかの受付（2026/12/14）で変えた版がある病名です')
    expect(within(d).getAllByRole('checkbox')).toHaveLength(1)
    expect(t).toContain('この受付（2026/12/10）')
    expect(t).toContain('第2版（版は2つ）')
    expect(t).toContain('2026/12/18 の受付（本日・診察中）')
    expect(t.match(/本日/g)).toHaveLength(1)
    expect(t).not.toMatch(/操作している受付：[^。]*本日/)
  })

  it('DC-V2_(e)_今日の受付で付け、同じ日の別の受付で変えた版がある：注意 (c) の文とチェックが出る', async () => {
    scene({
      preview: () =>
        json(
          preview({
            versionNumber: 2,
            versions: [
              { versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: TODAY },
              { versionNumber: 2, changeKind: 'outcome', encounterId: 'e-5', serviceDate: TODAY },
            ],
          }),
        ),
    })
    show()
    const d = await openCancel()
    const t = norm(d)
    expect(t).toContain('ほかの受付（2026/12/18）で変えた版がある病名です。取消にすると、その版も含めて病名ごと外れます。')
    expect(t).not.toContain('付いた病名です')
    expect(within(d).getAllByRole('checkbox')).toHaveLength(1)
  })

  // 「今日」は医療機関の地域の日付（Asia/Tokyo）で決める（14.3 の (b)・DU-10、HZ-152 の (b)。#930 の実装前の確かめ（臨床安全）の1）。
  // 時計は日本時間と UTC で日付が分かれる時刻（日本時間 2026-12-18 00:30＝UTC 2026-12-17 15:30）にし、UTC の時刻で与える。
  // 端末の時間帯も UTC にして、UTC の日付（toISOString）でも端末の地域の日付でも「今日」を決めると落ちる形にする（UW-4-2 と同じ。web/src/ui/format.test.ts）。
  describe('DU-10・14.3：「今日」は Asia/Tokyo で決める（時計は日本時間 2026-12-18 00:30＝UTC 2026-12-17 15:30、端末の時間帯は UTC）', () => {
    const env = (globalThis as unknown as { process: { env: { TZ?: string } } }).process.env
    let tzBefore: string | undefined
    beforeEach(() => {
      tzBefore = env.TZ
      env.TZ = 'UTC'
      vi.setSystemTime(new Date('2026-12-17T15:30:00Z'))
    })
    afterEach(() => {
      if (tzBefore === undefined) delete env.TZ
      else env.TZ = tzBefore
    })

    it('DC-V2_(d)_S1_Asia/Tokyo_日本時間 0:30（UTC では前の日）に、前の日（2026/12/17）の会計済みの受付で付けた病名を取消す：前からある病名の注意 (b) とチェックが出て、「本日」がどこにも出ない', async () => {
      scene({
        preview: () =>
          json(
            preview({
              serviceDate: '2026-12-17',
              acceptedAt: '2026-12-17T05:00:00Z',
              status: 'settled',
              created: { encounterId: 'e-1', serviceDate: '2026-12-17', createdInThisEncounter: true },
              versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: '2026-12-17' }],
              addable: [],
            }),
          ),
      })
      show({ status: 'settled', serviceDate: '2026-12-17', encounterLine: '本日 14:00 受付　糖尿病内科　担当 架空 二郎　再診' })
      const d = await openCancel()
      const t = norm(d)
      expect(t).toContain('2026/12/17 の受付で付いた病名です（今日付けた病名ではありません）。取消にすると、ほかの受付の版も含めて病名ごと外れます。')
      expect(within(d).getByRole('checkbox', { name: '前の日・ほかの受付の版がある病名を、その版も含めて病名ごと取消にすることを確かめた' })).toBeTruthy()
      expect(t).toMatch(/操作している受付：2026\/12\/17 14:00 受付\s*糖尿病内科\s*担当 架空 二郎\s*会計済み/)
      expect(t).toContain('この受付（2026/12/17）')
      expect(t).not.toContain('本日')
    })

    it('DC-V2_(a)_Asia/Tokyo_日本時間 0:30（UTC では前の日）に、今日（2026/12/18）の受付で付けた病名を取消す：前からある病名の注意 (b) とチェックを出さず、札は「この受付（2026/12/18・本日）」', async () => {
      scene({
        preview: () =>
          json(
            preview({
              serviceDate: '2026-12-18',
              acceptedAt: '2026-12-17T15:05:00Z',
              created: { encounterId: 'e-1', serviceDate: '2026-12-18', createdInThisEncounter: true },
              versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: '2026-12-18' }],
              addable: [{ encounterId: 'e-1', serviceDate: '2026-12-18', status: 'in_examination' }],
            }),
          ),
      })
      show({ serviceDate: '2026-12-18', encounterLine: '本日 00:05 受付　糖尿病内科　担当 架空 一郎　再診' })
      const d = await openCancel()
      const t = norm(d)
      expect(t).not.toMatch(/付いた病名です|変えた版がある病名です/)
      expect(within(d).queryAllByRole('checkbox')).toHaveLength(0)
      expect(t).toContain('この受付（2026/12/18・本日）')
      expect(t).toContain('この受付（2026/12/18・本日・診察中）')
      expect(t).toMatch(/操作している受付：2026\/12\/18 00:05 受付（本日）/)
    })
  })
})

describe('DC-V3・14.3：揃うまで押せない、Enter・二度押しで送らない（REQ-406 の1・5・19、UI-5-4・UI-5-7）', () => {
  it('DC-V3_区分は既定を選ばず、区分未選択・理由が空・全角の空白だけ・501文字・チェック1つだけの間は押せず、「確定できない理由」に足りないものを書く', async () => {
    const calls = scene({ preview: () => json(fromEarlier({ addable: [] })) })
    show()
    const d = await openCancel()
    for (const r of within(d).getAllByRole('radio')) expect((r as HTMLInputElement).checked).toBe(false)
    expect(sendButton(d).hasAttribute('disabled')).toBe(true)
    expect(norm(d)).toMatch(/確定できない理由：.*区分.*理由.*未入力/)
    expect(norm(d)).toMatch(/確かめのチェックが2つ入っていません/)
    fireEvent.click(within(d).getByRole('radio', { name: /取り違え/ }))
    fireEvent.change(reasonBox(d), { target: { value: '　　 ' } })
    ackAll(d)
    expect(sendButton(d).hasAttribute('disabled')).toBe(true)
    expect(norm(d)).toMatch(/確定できない理由：.*理由/)
    fireEvent.change(reasonBox(d), { target: { value: 'あ'.repeat(501) } })
    expect(sendButton(d).hasAttribute('disabled')).toBe(true)
    fireEvent.change(reasonBox(d), { target: { value: 'あ'.repeat(500) } })
    expect(sendButton(d).hasAttribute('disabled')).toBe(false)
    fireEvent.click(within(d).getAllByRole('checkbox')[1])
    expect(sendButton(d).hasAttribute('disabled')).toBe(true)
    expect(norm(d)).toMatch(/確定できない理由：.*確かめのチェック/)
    fireEvent.click(within(d).getAllByRole('checkbox')[1])
    expect(sendButton(d).hasAttribute('disabled')).toBe(false)
    expect(norm(d)).not.toContain('確定できない理由')
    expect(posts(calls)).toHaveLength(0)
  })

  it('DC-V3_UI-5-4_最初のフォーカスは見出しで、Enter を続けて3回押しても、ラジオ・チェックの上の Enter でも取消の要求が出ない。二度押しでも要求は1件', async () => {
    let resolve: (() => void) | null = null
    const calls = scene({
      preview: () => json(fromEarlier({ addable: [] })),
      cancel: () =>
        new Promise<Response>((r) => {
          resolve = () => r(cancelOk())
        }),
    })
    show()
    const d = await openCancel()
    const title = within(d).getByRole('heading', { name: '病名を取消にする' })
    expect(document.activeElement).toBe(title)
    fill(d)
    ackAll(d)
    for (let i = 0; i < 3; i++) fireEvent.keyDown(document.activeElement ?? title, { key: 'Enter' })
    for (const el of [...within(d).getAllByRole('radio'), ...within(d).getAllByRole('checkbox')]) fireEvent.keyDown(el, { key: 'Enter' })
    await wait(20)
    expect(posts(calls)).toHaveLength(0)
    const send = sendButton(d)
    fireEvent.click(send)
    fireEvent.click(send)
    await wait(20)
    expect(posts(calls)).toHaveLength(1)
    // 送信の間は［取消にしています…］で押せない（UI-5-6）
    expect(within(d).getByRole('button', { name: '取消にしています…' }).hasAttribute('disabled')).toBe(true)
    await act(async () => {
      resolve?.()
      await new Promise((r) => setTimeout(r, 30))
    })
  })

  it('14.3_UI-7-6_［やめる］・Esc で閉じると、フォーカスは窓を開いた行の［取消にする］に戻り、何も送らない', async () => {
    const calls = scene()
    show()
    let d = await openCancel()
    fireEvent.keyDown(d, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.activeElement).toBe(within(await rowOf('脂質異常症')).getByRole('button', { name: '取消にする' }))
    d = await openCancel()
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.activeElement).toBe(within(await rowOf('脂質異常症')).getByRole('button', { name: '取消にする' }))
    expect(posts(calls)).toHaveLength(0)
  })
})

describe('DC-V4・14.4：取消にした後（REQ-406 の11、UI-7-6）', () => {
  it('DC-V4_取り違え：完了の知らせ（窓の氏名・病名と取消の時刻）と「正しい患者の病名はまだ付いていません」が出て、行が消え、取消の段に入り、フォーカスは完了の知らせ（body でない）', async () => {
    let summary: DiseaseSummary = null
    scene({ rows: [row(), row({ diseaseId: 'dz-2', versionId: 'v-2', name: '本態性高血圧症' })] })
    show({ onSummary: (s) => (summary = s) })
    await waitFor(() => expect(summary?.open).toBe(2))
    const d = await openCancel()
    fill(d, 'mixup')
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const done = await screen.findByText(/架空\s太郎 さんの病名「脂質異常症」を取消にしました（10:34）。/)
    expect(norm(document.body)).toContain('正しい患者の病名は、まだ付いていません。ほかの患者へは写されません。正しい患者の受付を開いて、病名を付けてください。')
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.contains(done) || done.contains(document.activeElement)).toBe(true)
    const current = screen.getByRole('table', { name: /継続中（1件）/ })
    expect(within(current).queryByText('脂質異常症')).toBeNull()
    expect(cancelledGroup(1)).toBeTruthy()
    await waitFor(() => expect(summary?.open).toBe(1))
  })

  it('DC-V4_その他：完了の知らせだけで、「正しい患者の病名はまだ付いていません」を出さない', async () => {
    scene({ cancel: () => cancelOk('other') })
    show()
    const d = await openCancel()
    fill(d, 'other', '架空の理由：同じ病名を二重に付けた')
    fireEvent.click(sendButton(d))
    await screen.findByText(/さんの病名「脂質異常症」を取消にしました/)
    expect(norm(document.body)).not.toContain('正しい患者の病名は、まだ付いていません')
  })

  it('14.4_取消の後の注意は、画面の入力でなくサーバーの応答の cause で決める', async () => {
    scene({ cancel: () => cancelOk('mixup') })
    show()
    const d = await openCancel()
    fill(d, 'other')
    fireEvent.click(sendButton(d))
    await screen.findByText(/を取消にしました/)
    expect(norm(document.body)).toContain('正しい患者の病名は、まだ付いていません')
  })

  it('14.4_「正しい患者の病名はまだ付いていません」には閉じる操作がなく、ほかの操作の後も残り、患者を切り替えると消える', async () => {
    serve((url, method) => {
      if (isList(url, 'e-1')) return listOf([row(), row({ diseaseId: 'dz-2', versionId: 'v-2', name: '本態性高血圧症' })])
      if (isList(url, 'e-2')) return listOf([], [], 'e-2', 'p-2')
      if (isPreview(url)) return json(preview())
      if (method === 'POST') return cancelOk('mixup')
      if (url.startsWith('/api/diseases/dz-2/versions')) return json({ encounterId: 'e-1', patientId: 'p-1', diseaseId: 'dz-2', versions: [row({ diseaseId: 'dz-2' })], cancellation: null })
      return undefined
    })
    const view = show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await screen.findByText(/を取消にしました/)
    // 注意の知らせ（完了の知らせを含まない、いちばん外側の要素）に、閉じるボタンがない
    let box: HTMLElement = screen.getByText(/正しい患者の病名は、まだ付いていません/)
    while (box.parentElement !== null && !/取消にしました/.test(box.parentElement.textContent ?? '')) box = box.parentElement
    expect(within(box).queryByRole('button')).toBeNull()
    fireEvent.click(within(await rowOf('本態性高血圧症')).getByRole('button', { name: '履歴を見る' }))
    await screen.findByRole('region', { name: '病名の版の履歴' })
    expect(screen.getByText(/正しい患者の病名は、まだ付いていません/)).toBeTruthy()
    view.switchTo(p1b, 'e-2')
    await screen.findByText(/架空\s太朗 さんの病名/)
    expect(screen.queryByText(/正しい患者の病名は、まだ付いていません/)).toBeNull()
  })

  it('14.9_取消の応答の sentEncounterCount は画面に出さない（完了の知らせに送った受付・件数を書かない）', async () => {
    scene({ preview: () => json(fromEarlier()), cancel: () => cancelOk('mixup', 7) })
    show()
    const d = await openCancel()
    fill(d)
    ackAll(d)
    fireEvent.click(sendButton(d))
    const done = await screen.findByText(/を取消にしました/)
    expect(norm(done)).not.toMatch(/7|件|送/)
    expect(norm(document.body)).not.toMatch(/7件|７件/)
  })
})

describe('DC-V5・14.5：取消した病名の見え方（REQ-406 の10、HZ-121）', () => {
  const two = [
    cancelledItem({ diseaseId: 'dz-c1', name: '架空の取消した病名A', cause: 'mixup', reason: '架空の理由：同じ読みの別の患者（患者ID 0056780）の病名を付けた。'.repeat(3), at: '2026-12-18T01:34:00Z', by: doctor }),
    cancelledItem({ diseaseId: 'dz-c2', name: '架空の取消した病名B', cause: 'other', reason: '架空の理由：同じ病名を二重に付けたため。', at: '2026-12-12T06:10:00Z', by: otherDoctor }),
  ]

  it('DC-V5_取消の段は既定で畳み、件数と「取消した病名は今の病名ではありません。」は見え、取消した病名は今の病名の件数・表に数えない', async () => {
    let summary: DiseaseSummary = null
    scene({ rows: [row()], cancelled: two })
    show({ onSummary: (s) => (summary = s) })
    await screen.findByRole('table', { name: /継続中（1件）/ })
    const g = cancelledGroup(2)
    expect(norm(document.body)).toContain('取消した病名は今の病名ではありません。')
    expect(within(g).getByRole('button', { name: '表示する' }).getAttribute('aria-expanded')).toBe('false')
    expect(screen.queryByText('架空の取消した病名A')).toBeNull()
    expect(screen.queryByText('架空の取消した病名B')).toBeNull()
    await waitFor(() => expect(summary?.open).toBe(1))
  })

  it('DC-V5_開くと取消の印・病名・開始日・最後の版、取消した医師・日時・区分、理由の全文を新しい取消の順に出し、行の操作は［履歴を見る］だけ。印（主病・疑い）と打ち消し線は出さない', async () => {
    scene({ rows: [row()], cancelled: two })
    show()
    await screen.findByRole('table', { name: /継続中（1件）/ })
    fireEvent.click(within(cancelledGroup(2)).getByRole('button', { name: '表示する' }))
    const a = await screen.findByText('架空の取消した病名A')
    const b = screen.getByText('架空の取消した病名B')
    expect(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(within(cancelledGroup(2)).getByRole('button', { name: '隠す' }).getAttribute('aria-expanded')).toBe('true')
    const ia = itemOf('架空の取消した病名A')
    const ib = itemOf('架空の取消した病名B')
    const ta = norm(ia)
    expect(ta).toMatch(/取消\s*架空の取消した病名A\s*開始日 2026\/12\/10\s*最後の版：第1版/)
    expect(ta).toMatch(/取消：架空 一郎\s*2026\/12\/18 10:34\s*区分：取り違え/)
    expect(ta).toContain(`理由：${'架空の理由：同じ読みの別の患者（患者ID 0056780）の病名を付けた。'.repeat(3)}`)
    const tb = norm(ib)
    expect(tb).toMatch(/取消：架空 二郎\s*2026\/12\/12 15:10\s*区分：その他/)
    expect(tb).toContain('理由：架空の理由：同じ病名を二重に付けたため。')
    for (const item of [ia, ib]) {
      expect(within(item).queryByText(/主病|疑い/)).toBeNull()
      expect(within(item).getAllByRole('button').map((x) => x.textContent)).toEqual(['履歴を見る'])
      expect(item.querySelector('s, del, strike')).toBeNull()
      for (const el of [item, ...Array.from(item.querySelectorAll<HTMLElement>('*'))]) expect(el.style.textDecoration).not.toContain('line-through')
    }
  })

  it('DC-V5_取消が0件なら取消の段を出さない', async () => {
    scene({ rows: [row()], cancelled: [] })
    show()
    await screen.findByRole('table', { name: /継続中（1件）/ })
    expect(screen.queryByText(/取消（\d+件）/)).toBeNull()
  })

  it('DC-V5_取消した病名の段D3 の上に取消の帯（取消した医師・日時・区分・取り消したときの版・理由）、最後の版の状態は「取消」で、操作の入口を出さない', async () => {
    const calls = scene({
      rows: [row()],
      cancelled: [two[0]],
      history: (url) =>
        url.startsWith('/api/diseases/dz-c1/versions')
          ? json({ encounterId: 'e-1', patientId: 'p-1', diseaseId: 'dz-c1', versions: [row({ diseaseId: 'dz-c1', name: '架空の取消した病名A' })], cancellation: two[0].cancellation })
          : undefined,
    })
    show()
    await screen.findByRole('table', { name: /継続中（1件）/ })
    fireEvent.click(within(cancelledGroup(1)).getByRole('button', { name: '表示する' }))
    fireEvent.click(within(itemOf('架空の取消した病名A')).getByRole('button', { name: '履歴を見る' }))
    const history = await screen.findByRole('region', { name: '病名の版の履歴' })
    await within(history).findByText(/この病名は取消にされています。今の病名ではありません。/)
    const t = norm(history)
    expect(t).toMatch(/取消：架空 一郎\s*2026\/12\/18 10:34\s*区分：取り違え\s*取り消したときの版：第1版/)
    expect(t).toContain(`理由：${'架空の理由：同じ読みの別の患者（患者ID 0056780）の病名を付けた。'.repeat(3)}`)
    const versionRows = within(within(history).getByRole('table')).getAllByRole('row')
    expect(norm(versionRows[versionRows.length - 1])).toContain('取消')
    expect(within(history).queryByRole('button', { name: /転帰|訂正|主病|取消にする/ })).toBeNull()
    expect(calls.filter((c) => c.url.startsWith('/api/diseases/dz-c1/versions')).map((c) => c.url)).toEqual(['/api/diseases/dz-c1/versions?encounterId=e-1'])
  })
})

describe('14.10：取消の前の読み・取消の失敗の表示（REQ-406 の3〜6、UI-6、UI-7-6）', () => {
  it('14.10_取消の前の読みが失敗（500）なら、取消していないことを書き、［取消にする］を出さず、［読み直す］で読み直せる', async () => {
    scene({ preview: (n) => (n === 1 ? problem(500, 'internal') : json(preview())) })
    show()
    const d = await pressCancel()
    expect(await within(d).findByText(/取消の前の確認を読み込めませんでした。取消にはしていません。［やめる］を押して、もう一度やり直してください。/)).toBeTruthy()
    expect(within(d).queryByRole('button', { name: '取消にする' })).toBeNull()
    fireEvent.click(within(d).getByRole('button', { name: '読み直す' }))
    expect(await within(d).findByRole('radio', { name: /取り違え/ })).toBeTruthy()
  })

  it('14.10_取消の前の読みが通信の失敗でも、［取消にする］を出さない', async () => {
    serve((url) => {
      if (isList(url)) return listOf([row()])
      if (isPreview(url)) throw new TypeError('network')
      return undefined
    })
    show()
    const d = await pressCancel()
    await within(d).findByText(/取消の前の確認を読み込めませんでした。取消にはしていません/)
    expect(within(d).queryByRole('button', { name: '取消にする' })).toBeNull()
  })

  it('14.10_取消の前の読みが 404 なら、受付一覧から開き直すよう書いて［やめる］だけ。閉じたらフォーカスは行の［取消にする］', async () => {
    scene({ preview: () => problem(404, 'not-found') })
    show()
    const d = await pressCancel()
    await within(d).findByText('この病名か受付を読み込めませんでした。取消にはしていません。［やめる］を押して、受付一覧から開き直してください。')
    expect(within(d).queryByRole('button', { name: '取消にする' })).toBeNull()
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.activeElement).toBe(within(await rowOf('脂質異常症')).getByRole('button', { name: '取消にする' }))
  })

  it('14.10_取消の前の読みが 409 encounter-cancelled なら、窓を閉じて取消の受付の表示にし、フォーカスは面D1 の見出し', async () => {
    scene({ preview: () => problem(409, 'encounter-cancelled') })
    show()
    await pressCancel()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(await screen.findByText(/この受付は取り消されています/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '取消にする' })).toBeNull()
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.textContent ?? '').toMatch(/さんの病名/)
  })

  it('14.10_取消の前の読みが 409 disease-already-cancelled なら、窓を閉じて一覧を読み直し、注意の知らせにフォーカスを置く', async () => {
    let reads = 0
    serve((url) => {
      if (isList(url)) {
        reads += 1
        return reads === 1 ? listOf([row()]) : listOf([], [cancelledItem({ diseaseId: 'dz-1', name: '脂質異常症' })])
      }
      if (isPreview(url)) return problem(409, 'disease-already-cancelled')
      return undefined
    })
    show()
    await pressCancel()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await screen.findByText('この病名は、すでに取消にされています。一覧を読み直しました。')
    expect(reads).toBeGreaterThanOrEqual(2)
    expect(document.activeElement?.textContent ?? '').toContain('この病名は、すでに取消にされています。')
    expect(cancelledGroup(1)).toBeTruthy()
  })

  it('14.10_DU-4_取消の前の読みが 409 disease-context-mismatch なら、窓を閉じ、面D1 の操作を押せなくし、知らせにフォーカスを置く', async () => {
    const calls = scene({ rows: [row(), row({ diseaseId: 'dz-2', versionId: 'v-2', name: '本態性高血圧症' })], preview: () => problem(409, 'disease-context-mismatch') })
    show()
    await pressCancel()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await screen.findByText('この画面は、開いている患者・受付と合いません。病名は取消にしていません。受付一覧から開き直してください。')
    for (const b of screen.queryAllByRole('button', { name: /取消にする|転帰を付ける|訂正する|病名を付ける|主病・疑いを変える/ })) expect(b.hasAttribute('disabled')).toBe(true)
    expect(document.activeElement?.textContent ?? '').toContain('病名は取消にしていません')
    expect(posts(calls)).toHaveLength(0)
  })

  it('14.10_取消が 409 disease-context-mismatch なら、窓を閉じて操作を押せなくし、送り直さない', async () => {
    const calls = scene({ cancel: () => problem(409, 'disease-context-mismatch') })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await screen.findByText('この画面は、開いている患者・受付と合いません。病名は取消にしていません。受付一覧から開き直してください。')
    expect(screen.queryByRole('dialog')).toBeNull()
    for (const b of screen.queryAllByRole('button', { name: '取消にする' })) expect(b.hasAttribute('disabled')).toBe(true)
    await wait(30)
    expect(posts(calls)).toHaveLength(1)
  })

  it('14.10_DU-10_取消が 409 disease-version-conflict なら、窓の中で知らせ、取消の前の読みを読み直し、区分・理由を残してチェックを外し、次の要求は読み直した版', async () => {
    const calls = scene({
      preview: (n) => json(fromEarlier(n === 1 ? { versionId: 'v-2', versionNumber: 2 } : { versionId: 'v-3', versionNumber: 3 })),
      cancel: (_b, n) => (n === 1 ? problem(409, 'disease-version-conflict', { currentVersionId: 'v-3', currentVersionNumber: 3 }) : cancelOk()),
    })
    show()
    const d = await openCancel()
    fill(d, 'mixup', '架空の理由：残す理由')
    ackAll(d)
    fireEvent.click(sendButton(d))
    await within(d).findByText(/この病名は、別の画面で変えられています（今は第3版）。取消にはしていません。/)
    await waitFor(() => expect(previewCalls(calls)).toHaveLength(2))
    await waitFor(() => expect(norm(d)).toContain('第3版'))
    expect((within(d).getByRole('radio', { name: /取り違え/ }) as HTMLInputElement).checked).toBe(true)
    expect((reasonBox(d) as HTMLTextAreaElement).value).toBe('架空の理由：残す理由')
    for (const c of within(d).getAllByRole('checkbox')) expect((c as HTMLInputElement).checked).toBe(false)
    expect(sendButton(d).hasAttribute('disabled')).toBe(true)
    ackAll(d)
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    expect(posts(calls)[1].body?.versionId).toBe('v-3')
  })

  it('14.10_取消が 409 disease-already-cancelled なら、窓を閉じ、一覧を読み直し、注意の知らせにフォーカスを置く', async () => {
    scene({ cancel: () => problem(409, 'disease-already-cancelled') })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await screen.findByText('この病名は、すでに取消にされています。一覧を読み直しました。')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(document.activeElement?.textContent ?? '').toContain('この病名は、すでに取消にされています。')
  })

  // 取消の前の読みは通り、取消（POST）までの間に受付が取消された場合（#930 の実装前の確かめ（臨床安全）の2。DC-V4 の「加えて」）。
  it('14.10_DC-V4_取消が 409 encounter-cancelled なら、窓を閉じて取消の受付の表示にし、フォーカスは面D1 の見出し（body でない）。取消にしたと出さず、送り直さない', async () => {
    const calls = scene({ cancel: () => problem(409, 'encounter-cancelled') })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(await screen.findByText(/この受付は取り消されています/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '取消にする' })).toBeNull()
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
    expect(document.activeElement?.textContent ?? '').toMatch(/さんの病名/)
    expect(screen.queryByText(/を取消にしました/)).toBeNull()
    expect(screen.queryByText(/正しい患者の病名はまだ付いていません/)).toBeNull()
    await wait(30)
    expect(posts(calls)).toHaveLength(1)
  })

  it('14.10_取消が 409 request-id-reused なら、窓を閉じて知らせ、フォーカスは知らせ', async () => {
    scene({ cancel: () => problem(409, 'request-id-reused') })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await screen.findByText('同じ操作が別の内容で送られています。画面を読み直してください。')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(document.activeElement?.textContent ?? '').toContain('同じ操作が別の内容で送られています。')
  })

  it('14.10_取消が 400（理由）なら、窓を閉じずに理由の欄にフォーカスを置き、取消にしたと出さない', async () => {
    scene({ cancel: () => problem(400, 'cancel-reason-required') })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await waitFor(() => expect(document.activeElement).toBe(reasonBox(d)))
    expect(screen.getByRole('dialog')).toBe(d)
    expect(screen.queryByText(/を取消にしました/)).toBeNull()
  })

  it('14.10_7.1_取消の結果が分からない（503）なら、窓を閉じず［取消にできたか確かめる］と［やめる］だけ。Esc の後も面D1 に同じ操作が残り、行の操作は押せず、同じ requestId・同じ本文で送り直す', async () => {
    const calls = scene({ cancel: (_b, n) => (n === 1 ? problem(503, 'commit-outcome-unknown') : cancelOk()) })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    await within(d).findByText('取消にできたかどうか確かめられませんでした。［取消にできたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取消になりません）。')
    expect(within(d).getAllByRole('button').map((b) => b.textContent).sort()).toEqual(['やめる', '取消にできたか確かめる'].sort())
    fireEvent.keyDown(d, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(norm(document.body)).toContain('取消にできたかどうか確かめられませんでした')
    expect(within(await rowOf('脂質異常症')).getByRole('button', { name: '取消にする' }).hasAttribute('disabled')).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: '取消にできたか確かめる' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    const [a, b] = posts(calls)
    expect(b.body).toEqual(a.body)
    await screen.findByText(/を取消にしました/)
    expect(norm(document.body)).not.toContain('取消にできたかどうか確かめられませんでした')
  })

  it('14.10_7.1_取消の応答がない（通信の失敗）ときも結果が分からない扱いにし、同じ requestId で送り直す', async () => {
    let n = 0
    const calls = serve((url, method) => {
      if (isList(url)) return listOf([row()])
      if (isPreview(url)) return json(preview())
      if (isCancel(url) && method === 'POST') {
        n += 1
        if (n === 1) throw new TypeError('network')
        return cancelOk()
      }
      return undefined
    })
    show()
    const d = await openCancel()
    fill(d)
    fireEvent.click(sendButton(d))
    fireEvent.click(await within(d).findByRole('button', { name: '取消にできたか確かめる' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    expect(posts(calls)[1].body?.requestId).toBe(posts(calls)[0].body?.requestId)
  })
})

describe('DC-V7・14.7：面D1 の古い表示と読み直し（REQ-407 の8、HZ-155）', () => {
  beforeEach(() => {
    vi.useRealTimers()
    vi.useFakeTimers({ shouldAdvanceTime: true, now: NOW })
  })

  const listReads = (calls: Call[]) => calls.filter((c) => isList(c.url) && c.method === 'GET')

  it('DC-V7（医師の面D1。破線の枠は画面の確認）_最後に読めた時刻を出し、3分を超えると「古い表示」の印と注意の知らせが出て、［読み直す］で消える（3分以内は出ない）', async () => {
    const calls = scene()
    show()
    await rowOf('脂質異常症')
    expect(norm(document.body)).toContain('10:30 時点')
    await act(async () => {
      vi.advanceTimersByTime(170_000)
    })
    expect(screen.queryByText('古い表示')).toBeNull()
    await act(async () => {
      vi.advanceTimersByTime(15_000)
    })
    expect(await screen.findByText('古い表示')).toBeTruthy()
    expect(norm(document.body)).toContain('この病名は 10:30 に読んだ内容です（3分以上前）。医師が病名を取消・訂正していても、まだ反映されていません。［読み直す］を押してください。')
    // 古い表示でも表の中身は消さない
    expect(screen.getByText('脂質異常症')).toBeTruthy()
    const before = listReads(calls).length
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(listReads(calls).length).toBe(before + 1))
    await waitFor(() => expect(screen.queryByText('古い表示')).toBeNull())
    expect(norm(document.body)).toContain('10:33 時点')
  })

  it('DC-V7（医師の面D1。破線の枠は画面の確認）_読み直しに失敗したら、エラーの知らせ（失敗の時刻と表示の時刻）と古い表示の印を出し、表の中身は残す', async () => {
    let reads = 0
    serve((url) => {
      if (isList(url)) {
        reads += 1
        if (reads >= 2) throw new TypeError('network')
        return listOf([row()])
      }
      return undefined
    })
    show()
    await rowOf('脂質異常症')
    await act(async () => {
      vi.advanceTimersByTime(60_000)
    })
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    expect(await screen.findByText(/病名を読み直せませんでした（10:31）。表示は 10:30 の内容です。通信を確かめて、もう一度［読み直す］を押してください。/)).toBeTruthy()
    expect(screen.getByText('古い表示')).toBeTruthy()
    expect(screen.getByText('脂質異常症')).toBeTruthy()
  })

  it('DC-V7（医師の面D1。破線の枠は画面の確認）_タブが見えるようになったとき、前に読んでから15秒以上なら読み直し、15秒未満なら読み直さない。見えている間の周期の読み直しはしない', async () => {
    const calls = scene()
    show()
    await rowOf('脂質異常症')
    const flip = () => {
      Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
      document.dispatchEvent(new Event('visibilitychange'))
      Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
      document.dispatchEvent(new Event('visibilitychange'))
    }
    const first = listReads(calls).length
    await act(async () => {
      vi.advanceTimersByTime(10_000)
    })
    flip()
    await wait(30)
    expect(listReads(calls).length).toBe(first)
    await act(async () => {
      vi.advanceTimersByTime(6_000)
    })
    flip()
    await waitFor(() => expect(listReads(calls).length).toBe(first + 1))
    await act(async () => {
      vi.advanceTimersByTime(600_000)
    })
    await wait(30)
    expect(listReads(calls).length).toBe(first + 1)
  })
})

describe('3.5：取消の窓の取り違えの防御を、操作の順番を乱数で入れ替えて確かめる（REQ-406 の6・19、HZ-125。DU-8 と、DU-9 のうち窓の病名だけ）', () => {
  // 操作：開く（今の患者の行の［取消にする］）、患者を切り替える、遅らせた取消の前の読みを古い順・新しい順に届ける、入れて送る、やめる。
  // どの順番でも成り立つべきこと：(1) 窓に出る病名は、今開いている患者の病名だけ。(2) 取消の要求の URL・本文の patientId・encounterId・versionId は、
  // 送った時点で開いている患者・受付と、その患者の取消の前の読みの版。失敗したら種と操作の列を出す（氏名などの値は出さない）。
  type Op = 'open' | 'switch' | 'releaseOld' | 'releaseNew' | 'send' | 'close'
  const ops: Op[] = ['open', 'switch', 'releaseOld', 'releaseNew', 'send', 'close']
  const who = {
    a: { patient: p1, encounterId: 'e-1', diseaseId: 'dz-a', versionId: 'v-a', name: '架空の病名甲' },
    b: { patient: p1b, encounterId: 'e-2', diseaseId: 'dz-b', versionId: 'v-b', name: '架空の病名乙' },
  }

  for (const seed of [848, 9281, 31337]) {
    it(`3.5_種 ${seed}：開く・切り替え・遅れた応答・送る・やめるをどの順に並べても、窓の病名と取消の要求は開いている患者のもの`, async () => {
      let state = seed
      const rand = () => {
        state = (state * 1103515245 + 12345) % 2147483648
        return state / 2147483648
      }
      const pending: { resolve: () => void }[] = []
      const calls = serve((url, method) => {
        for (const k of ['a', 'b'] as const) {
          const w = who[k]
          if (isList(url, w.encounterId)) return listOf([row({ diseaseId: w.diseaseId, versionId: 'v-list', name: w.name })], [], w.encounterId, w.patient.patientId)
          if (isPreview(url, w.diseaseId))
            return new Promise<Response>((resolve) => {
              pending.push({ resolve: () => resolve(json(preview({ encounterId: w.encounterId, patientId: w.patient.patientId, diseaseId: w.diseaseId, versionId: w.versionId, displayName: w.name }))) })
            })
          if (isCancel(url, w.diseaseId) && method === 'POST') return problem(400, 'cancel-reason-required')
        }
        return undefined
      })
      const view = show()
      let current: 'a' | 'b' = 'a'
      const sentAt: { post: Call; open: 'a' | 'b' }[] = []
      const done: Op[] = []
      await screen.findByText(who.a.name)
      for (let i = 0; i < 30; i++) {
        const op = ops[Math.floor(rand() * ops.length)]
        done.push(op)
        const d = screen.queryByRole('dialog')
        if (op === 'open' && d === null) {
          const r = screen.queryByText(who[current].name, { selector: 'td *, td' })?.closest('tr')
          const b = r ? within(r as HTMLElement).queryByRole('button', { name: '取消にする' }) : null
          if (b !== null && !b.hasAttribute('disabled')) fireEvent.click(b)
        } else if (op === 'switch') {
          current = current === 'a' ? 'b' : 'a'
          view.switchTo(who[current].patient, who[current].encounterId)
        } else if (op === 'releaseOld' || op === 'releaseNew') {
          const p = op === 'releaseOld' ? pending.shift() : pending.pop()
          p?.resolve()
        } else if (op === 'send' && d !== null) {
          const radio = within(d).queryByRole('radio', { name: /取り違え/ })
          if (radio !== null) {
            const before = posts(calls).length
            fill(d)
            ackAll(d)
            const s = within(d).queryByRole('button', { name: '取消にする' })
            if (s !== null && !s.hasAttribute('disabled')) fireEvent.click(s)
            await wait(10)
            for (const post of posts(calls).slice(before)) sentAt.push({ post, open: current })
          }
        } else if (op === 'close' && d !== null) {
          const c = within(d).queryByRole('button', { name: 'やめる' })
          if (c !== null) fireEvent.click(c)
        }
        await wait(10)
        const other = current === 'a' ? 'b' : 'a'
        const dialog = screen.queryByRole('dialog')
        expect(dialog === null ? '' : norm(dialog), `種 ${seed}、操作 ${done.join('→')}：窓に別の患者の病名が出た`).not.toContain(who[other].name)
      }
      // 乱数の列で一度も送らなかった場合でも空振りにしない：最後に、窓を閉じて今の患者の行から開き、遅らせた応答を全部届け、送る
      const left = screen.queryByRole('dialog')
      if (left !== null) {
        const c = within(left).queryByRole('button', { name: 'やめる' })
        if (c !== null) fireEvent.click(c)
        await wait(10)
      }
      done.push('open')
      fireEvent.click(within(await rowOf(who[current].name)).getByRole('button', { name: '取消にする' }))
      await wait(10)
      done.push('releaseOld')
      for (const p of pending.splice(0)) p.resolve()
      const last = await openedContent()
      expect(norm(last), `種 ${seed}、操作 ${done.join('→')}：窓に別の患者の病名が出た`).not.toContain(who[current === 'a' ? 'b' : 'a'].name)
      done.push('send')
      const before = posts(calls).length
      fill(last)
      ackAll(last)
      fireEvent.click(sendButton(last))
      await waitFor(() => expect(posts(calls).length).toBe(before + 1))
      sentAt.push({ post: posts(calls)[before], open: current })
      expect(sentAt.length).toBeGreaterThan(0)
      for (const { post, open } of sentAt) {
        const w = who[open]
        expect(post.url, `種 ${seed}、操作 ${done.join('→')}：取消の URL が開いている患者の病名でない`).toBe(`/api/diseases/${w.diseaseId}/cancel`)
        expect(post.body, `種 ${seed}、操作 ${done.join('→')}：取消の本文が開いている患者・受付・版でない`).toMatchObject({ patientId: w.patient.patientId, encounterId: w.encounterId, versionId: w.versionId })
      }
      for (const p of pending.splice(0)) p.resolve()
      await wait(10)
    })
  }
})
