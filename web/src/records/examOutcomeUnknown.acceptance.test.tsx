// #1521（リスクA）の受入テスト（実装前。テスト担当）：診察の記録の保存・確定が、結果の分からない失敗（応答なし・5xx・読めない 200）で終わったとき。
// 見せ方は #1521 の画面の設計のコメント（1〜4節と、追記の10節。追記の9節＝離れる・戻す・文書へ移るときは examLeaveUnknown.acceptance.test.tsx）。文はコメントの原文で照らし、class・部品の作りは決めない（知らせの強さだけは、注意の形かを見る）。
// サーバーの答えは、RecordsEndpoints.cs の順を写す：確定は、同じ requestId で確定した版があれば、下書きの判定より先にその版を 200 で返す（取消・訂正の後でも同じ）。
// 記録の作成は、同じ requestId なら1回目の記録を 200 で返す。保存は requestId を持たず、revision が違えば 409。
// 画面の大きさごとの見え方と本物のフォーカスは、通し試験 web/e2e/exam-outcome-unknown.e2e.ts が受け持つ。架空の患者・架空の値だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })
afterEach(() => {
  vi.useRealTimers()
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー ----

type Json = Record<string, unknown>
const names = ['subjective', 'objective', 'assessment', 'plan'] as const
type Name = (typeof names)[number]
type Soap = Record<Name, string>
type Draft = { recordId: string; versionNumber: number; revision: number; clinicalAt: string; lastDraftedAt: string; soap: Soap; reason: string; quotations: Json[] }
type Version = Json & Soap & { versionNumber: number; voiding: Json | null }

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const nurse = { staffId: 'n-1', displayName: '架空 看子' }
const patients = {
  'e-1': { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail,
  'e-2': { patientId: 'p-2', patientNumber: '12357', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', age: 51, sex: 'female' } as unknown as PatientDetail,
}
const acceptedAt = '2026-12-12T00:55:00Z' // 09:55（日本時間）
const openedAt = '2026-12-12T01:12:00Z' // 10:12：画面を開く前の保存
const savedAt = '2026-12-12T01:35:00Z' // 10:35：この画面の保存
const otherAt = '2026-12-12T01:38:00Z' // 10:38：別の画面の保存
const finalizedAt = '2026-12-12T01:41:00Z' // 10:41
const blank: Soap = { subjective: '', objective: '', assessment: '', plan: '' }
const before: Soap = { ...blank, subjective: '前の訴え', objective: '前の所見' }

const kinds: Record<string, [string, string, string, string]> = {
  'm-pulse': ['脈拍', '72', '/min', 'pulse_rate'],
  'm-weight': ['体重', '64.2', 'kg', 'body_weight'],
  'm-height': ['身長', '158.2', 'cm', 'body_height'],
  'm-high': ['血圧（上）', '138', 'mm[Hg]', 'systolic_bp'],
  'm-low': ['血圧（下）', '82', 'mm[Hg]', 'diastolic_bp'],
}
const measurement = (id: string): Json => {
  const [itemName, value, unit, standardKind] = kinds[id]
  return { sourceKind: 'preinterview_measurement', sourceId: id, preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, encounterId: 'e-1', sameEncounter: true, standardKind, itemName, value, unit, measuredAt: openedAt, recordedBy: nurse, quoted: false }
}
const quotation = (id: string, over: Json = {}): Json =>
  id === 'l-1'
    ? {
        quotationId: 'q-lab', section: 'objective', position: 1, sourceKind: 'lab_result', sourceId: 'l-1', itemName: 'HbA1c（NGSP）', value: '7.40', unit: '%', measuredAt: null, collectedOn: '2026-11-14', recordedBy: null,
        sourceName: '架空検査センター', reportId: 'rep-1', linkNo: 1, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: openedAt, sourceState: 'current',
        blockedCorrection: false, currentSourceId: null, ...over,
      }
    : {
        ...measurement(id), quotationId: `q-${id}`, section: 'objective', position: 1, collectedOn: null, sourceName: null, reportId: null, linkNo: null, preinterviewVersionId: 'pv-1', preinterviewEncounterId: 'e-1',
        quotedAt: openedAt, sourceState: 'current', blockedCorrection: false, currentSourceId: null, ...over,
      }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string | null, extra: Json = {}) => reply({ type: type === null ? 'about:blank' : `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const html = (status: number) => new Response('<html><body>架空の中継機の画面</body></html>', { status, headers: { 'Content-Type': 'text/html' } })
const lost = (): Response => {
  throw new TypeError('network')
}
const fail500 = () => problem(500, 'internal-error')
/** 結果の分からない答え。サーバーで終わっていることも、いないこともある。 */
const unknownAnswers = [
  ['応答がない', lost],
  ['500', fail500],
  ['502（中継機の画面）', () => html(502)],
  ['503（commit-outcome-unknown）', () => problem(503, 'commit-outcome-unknown')],
  ['504', () => problem(504, null)],
  ['200 だが JSON でない', () => html(200)],
  ['200 だが項目が足りない', () => reply({})],
] as const

/** 1つの書き込みへの特別な答え（届いた順に使う。undefined はふつうの答え）。wrote なら、サーバーでは終わってから answer を返す。wait は、答えを止める。 */
type Special = { readonly wrote?: boolean; readonly answer?: () => Response; readonly wait?: Promise<void> }
type Options = { draft?: null; correction?: boolean; quotations?: Json[]; candidates?: string[] }

function versionOf(versionNumber: number, soap: Soap, quotations: Json[] = []): Version {
  return { recordId: 'r-1', versionId: `v-${versionNumber}`, versionNumber, author: doctor, finalizedAt, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: savedAt, ...soap, voiding: null, rewriteOf: null, quotations, addenda: [] }
}

function serve({ draft, correction = false, quotations = [], candidates = ['m-weight'] }: Options = {}) {
  const state: { draft: Draft | null; versions: Version[]; records: Set<string> } = {
    draft: draft === null ? null : { recordId: 'r-1', versionNumber: correction ? 2 : 1, revision: 3, clinicalAt: acceptedAt, lastDraftedAt: openedAt, soap: before, reason: correction ? '前の理由' : '', quotations },
    /** 確定した版を、できた順に全部残す（二重の確定・書き換えを見つけるため）。 */
    versions: correction ? [versionOf(1, before)] : [],
    records: new Set(draft === null ? [] : ['r-1']),
  }
  const puts: Json[] = []
  const creates: Json[] = []
  const finalizes: Json[] = []
  let calls = 0
  let reads = 0
  /** read は、受付の記録の読み（書き込みと同じ形で、答えを差し替える・止める）。 */
  const plans: { put: Special[]; create: Special[]; finalize: Special[]; read: Special[] } = { put: [], create: [], finalize: [], read: [] }
  const created = new Map<string, string>()
  const finalizedBy = new Map<string, Version>()

  const put = (body: Json): Response => {
    const d = state.draft
    if (d === null) return problem(409, state.versions.length > 0 ? 'draft-already-finalized' : 'draft-discarded')
    if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: d.lastDraftedAt })
    d.revision++
    d.lastDraftedAt = savedAt
    d.clinicalAt = String(body.clinicalAt)
    d.soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
    if (d.versionNumber > 1) d.reason = String(body.correctionReason)
    if (body.quotations !== undefined) d.quotations = (body.quotations as { sourceId: string }[]).map((s, i) => ({ ...(d.quotations.find((q) => q.sourceId === s.sourceId) ?? quotation(s.sourceId)), position: i + 1 }))
    return reply({ revision: d.revision, lastDraftedAt: d.lastDraftedAt, clinicalAtOutsideServiceDate: false, quotations: d.quotations })
  }
  const create = (body: Json): Response => {
    const again = created.get(String(body.requestId))
    if (again === undefined && state.draft !== null) return problem(409, 'open-draft-exists', { recordId: state.draft.recordId })
    const recordId = again ?? `r-${state.records.size + 1}`
    if (again === undefined) {
      created.set(String(body.requestId), recordId)
      state.records.add(recordId)
      state.draft = { recordId, versionNumber: 1, revision: 1, clinicalAt: acceptedAt, lastDraftedAt: savedAt, soap: blank, reason: '', quotations: [] }
    }
    return reply({ recordId, revision: state.draft?.revision ?? 1 }, again === undefined ? 201 : 200)
  }
  const finalize = (body: Json): Response => {
    const done = finalizedBy.get(String(body.requestId))
    const answer = (v: Version) => reply({ recordId: v.recordId, versionId: v.versionId, versionNumber: v.versionNumber, finalizedAt, encounterStatus: 'examination_finished' })
    if (done !== undefined) return answer(done)
    const d = state.draft
    if (d === null) return problem(409, 'draft-already-finalized')
    if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: d.lastDraftedAt })
    const v = versionOf(d.versionNumber, d.soap, d.quotations)
    state.versions.push(v)
    state.draft = null
    finalizedBy.set(String(body.requestId), v)
    return answer(v)
  }
  const write = async (what: keyof typeof plans, work: () => Response): Promise<Response> => {
    const special = plans[what].shift()
    await special?.wait
    if (special?.answer === undefined) return work()
    if (special.wrote === true) work()
    return special.answer()
  }
  const encounter = (id: 'e-1' | 'e-2') => ({
    encounterId: id, patientId: patients[id].patientId, serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return',
    status: id === 'e-1' && state.draft === null && state.versions.length > 0 ? 'examination_finished' : 'in_examination',
  })
  const draftRow = (d: Draft) => ({
    recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: 1, revision: d.revision, clinicalAt: d.clinicalAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: d.lastDraftedAt, ...d.soap, quotations: d.quotations,
    baseVersionId: d.versionNumber > 1 ? 'v-1' : null, correctionReason: d.versionNumber > 1 ? d.reason : null, rewriteOf: null,
  })
  const nextPatient: Draft = { recordId: 'r-9', versionNumber: 1, revision: 1, clinicalAt: acceptedAt, lastDraftedAt: openedAt, soap: { ...blank, subjective: '次の患者の訴え' }, reason: '', quotations: [] }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      calls++
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      if (url === '/api/encounters/e-1' || url === '/api/encounters/e-2') return reply(encounter(url.endsWith('1') ? 'e-1' : 'e-2'))
      if (url === '/api/encounters/e-2/records') return reply({ encounterId: 'e-2', patientId: 'p-2', otherDrafts: [], finalizedVersions: [], myDrafts: [draftRow(nextPatient)] })
      if (url === '/api/encounters/e-1/records' && method === 'POST') {
        creates.push(body)
        return write('create', () => create(body))
      }
      if (url === '/api/encounters/e-1/records') {
        reads++
        // 一覧に出るのは、記録ごとに最新の確定した版だけ（取消した記録も含む。record-corrections.md 7.2）
        return write('read', () => reply({ encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], finalizedVersions: state.versions.slice(-1), myDrafts: state.draft === null ? [] : [draftRow(state.draft)] }))
      }
      if (url.startsWith('/api/encounters/e-1/preinterviews'))
        return reply({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [{ preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, measuredAt: openedAt, recordedAt: openedAt, recordedBy: nurse, profession: 'nurse', interview: null, withheld: false, voiding: null, measurements: candidates.map((id) => ({ ...measurement(id), measurementId: id, itemId: `i-${id}` })) }] })
      if (/^\/api\/records\/r-\d\/quotation-candidates/.test(url)) return reply({ patientId: 'p-1', preinterviewMeasurements: candidates.map((id) => measurement(id)), labValues: [], preinterviewTruncated: false, labTruncated: false })
      if (/^\/api\/records\/r-\d\/draft$/.test(url) && method === 'PUT') {
        puts.push(body)
        return write('put', () => put(body))
      }
      if (/^\/api\/records\/r-\d\/finalize$/.test(url)) {
        finalizes.push(body)
        return write('finalize', () => finalize(body))
      }
      return new Response('', { status: 404 })
    }),
  )
  return {
    state, puts, creates, finalizes, plans,
    calls: () => calls,
    /** 受付の記録を読んだ回数。 */
    reads: () => reads,
    /** 別の画面（同じ医師）が、この下書きを保存した。 */
    otherScreen: (over: Partial<Pick<Draft, 'clinicalAt' | 'soap' | 'reason' | 'quotations'>>) => {
      state.draft = { ...state.draft!, ...over, revision: state.draft!.revision + 1, lastDraftedAt: otherAt }
    },
    /** 別の画面が、この下書きを別の要求で確定した。 */
    finalizeElsewhere: () => {
      state.versions.push(versionOf(state.draft!.versionNumber, { ...state.draft!.soap, plan: '別の画面で足した計画' }))
      state.draft = null
    },
    /** 確定した記録を、別の画面が取消した。 */
    voidRecord: () => {
      state.versions = state.versions.map((v, i) => (i === state.versions.length - 1 ? { ...v, voiding: { voidedBy: doctor, voidedAt: '2026-12-12T01:43:00Z', reason: '架空の取り違え' } } : v))
    },
    /** 確定した記録を、別の画面がさらに訂正して確定した。 */
    correctFurther: () => {
      state.versions = [...state.versions, versionOf(state.versions.length + 1, { ...before, plan: '別の画面で訂正した計画' })]
    },
    /** 次の書き込みを止める。返した関数で放す。 */
    hold: (what: keyof typeof plans, special: Special = {}) => {
      let release: () => void = () => undefined
      plans[what].push({ ...special, wait: new Promise<void>((r) => (release = r)) })
      return async () => {
        release()
        await settle()
      }
    },
  }
}
type Server = ReturnType<typeof serve>

// ---- 画面の操作 ----

const settle = () =>
  act(async () => {
    if (vi.isFakeTimers()) await vi.advanceTimersByTimeAsync(20)
    else await new Promise((r) => setTimeout(r, 20))
  })
let flush: (() => Promise<readonly unknown[]>) | null = null
async function open(options: Options = {}) {
  const server = serve(options)
  const onForbidden = vi.fn()
  const onUnauthorized = vi.fn()
  const onDirtyChange = vi.fn()
  const env = { onUnauthorized, onForbidden }
  const screenOf = (encounterId: 'e-1' | 'e-2') => (
    // 業務画面（Workspace.tsx）は、受付ごとに診察画面を作り直す
    <PatientsEnvContext value={env}>
      <ExamScreen key={encounterId} encounterId={encounterId} patient={patients[encounterId]} onBack={() => undefined} onDirtyChange={onDirtyChange} registerFlush={(f) => (flush = f)} canReadPreinterview />
    </PatientsEnvContext>
  )
  const view = render(screenOf('e-1'))
  await waitFor(() => expect(document.getElementById('soap-objective')).not.toBeNull())
  await settle()
  return { server, onForbidden, onUnauthorized, onDirtyChange, view, toNextPatient: () => view.rerender(screenOf('e-2')) }
}
function field(name: Name): HTMLTextAreaElement {
  const el = document.getElementById(`soap-${name}`)
  if (!(el instanceof HTMLTextAreaElement)) throw new Error(`${name} の欄がない`)
  return el
}
const reasonField = () => document.getElementById('correction-reason') as HTMLTextAreaElement | null
const four = (): Soap => ({ subjective: field('subjective').value, objective: field('objective').value, assessment: field('assessment').value, plan: field('plan').value })
/** 職員が打つ。本物のブラウザと同じく、書けない欄には入らない。入ったかを返す。 */
function tryType(name: Name, value: string): boolean {
  const el = field(name)
  if (el.readOnly || el.disabled) return false
  fireEvent.change(el, { target: { value } })
  return true
}
function type(name: Name, value: string) {
  if (!tryType(name, value)) throw new Error(`${name} の欄に書けない`)
}
const press = async (el: HTMLElement) => {
  fireEvent.click(el)
  await settle()
}
const button = (name: string | RegExp) => screen.getByRole<HTMLButtonElement>('button', { name })
const saveButton = () => button('下書きを保存する')
const pressSave = () => press(saveButton())
const toConfirm = /^内容を確かめて(訂正を)?確定する$/
const dialog = () => screen.queryByRole('dialog', { name: /^(記録|訂正)を確定する$/ })
async function openConfirm(): Promise<HTMLElement> {
  await press(button(toConfirm))
  return screen.findByRole('dialog', { name: /^(記録|訂正)を確定する$/ })
}
const sendButton = () => within(dialog()!).getByRole<HTMLButtonElement>('button', { name: /^(訂正を)?確定する$/ })
const check = '確定されたか確かめる'
const checkButtons = () => screen.queryAllByRole<HTMLButtonElement>('button', { name: check })
/** ［確定されたか確かめる］で、もう一度送る（窓が閉じていれば、面の同じ名前のボタンが窓を開き、窓の中のボタンが送る。どちらの作りでもよい）。 */
async function recheck(server: Server) {
  const sent = server.finalizes.length
  for (let i = 0; i < 2 && server.finalizes.length === sent; i++) await press(within(dialog() ?? document.body).getByRole('button', { name: check }))
  expect(server.finalizes, '確かめ直しの要求').toHaveLength(sent + 1)
}
const text = (el: Element = document.body) => (el.textContent ?? '').replace(/\s+/g, ' ')
const count = (whole: string, part: string) => whole.split(part).length - 1
/** その文を含む知らせ（目に見えない読み上げだけの文は数えない）。 */
const noticesWith = (part: string) => [...document.querySelectorAll<HTMLElement>('.notice, [data-kind]')].filter((n) => text(n).includes(part))
const shows = (part: string) => noticesWith(part).length > 0
/** 確定の帯の、保存の状態の文。 */
const band = () => text(document.querySelector('footer .save-state')!)
const has = (part: string) => text().includes(part)

const failedText = '確定できませんでした'
const inWindow = '確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。'
const inPane = '確定できたかどうか分かっていません。［確定されたか確かめる］を押してください。'
const doneText = (correction: boolean) => (correction ? '訂正を確定しました（10:41）。' : '確定しました（10:41）。受付の状態：診察終了')

/** 4欄・訂正の理由・診療の日時が、読むだけになっている。 */
function expectReadOnly(correction = false) {
  for (const name of names) expect(field(name).readOnly, name).toBe(true)
  if (correction) expect(reasonField()?.readOnly, '訂正の理由').toBe(true)
  const edit = screen.queryByRole<HTMLButtonElement>('button', { name: '直す' })
  expect(edit === null || edit.disabled, '診療の日時の［直す］').toBe(true)
}
/** 書いて、保存し、確定の窓を開き、最初の確定を送る。窓に出ていた4欄を返す。 */
const written: Soap = { ...before, subjective: '架空の訴え', plan: '架空の方針' }
async function sendFirst(server: Server, first: Special) {
  type('subjective', written.subjective)
  type('plan', written.plan)
  const window = await openConfirm()
  for (const value of Object.values(written)) if (value !== '') expect(text(window)).toContain(value)
  server.plans.finalize.push(first)
  await press(sendButton())
  expect(server.finalizes).toHaveLength(1)
}
const versionsAdded = (server: Server, correction = false) => server.state.versions.slice(correction ? 1 : 0)
/** 確定した版は1つだけで、窓で見た内容と同じ。訂正の前の版は変わっていない。 */
function expectOneVersion(server: Server, correction = false) {
  expect(versionsAdded(server, correction)).toHaveLength(1)
  expect(versionsAdded(server, correction)[0]).toMatchObject(written)
  if (correction) expect(server.state.versions[0]).toMatchObject({ versionNumber: 1, ...before })
  for (const body of server.finalizes) expect(body, '同じ requestId・版・試み・revision で送る').toEqual(server.finalizes[0])
}

// ---- 受入条件1・3（確定） ----

const landings = [
  ['サーバーでは終わっていた', true],
  ['サーバーでは終わっていなかった', false],
] as const
const records = [
  ['記録', false],
  ['訂正', true],
] as const

describe('#1521 受入条件1・3：記録の確定が、結果の分からない失敗で終わった', () => {
  it.each(records.flatMap(([kind, correction]) => unknownAnswers.flatMap(([how, answer]) => landings.map(([landing, wrote]) => [kind, how, landing, correction, answer, wrote] as const))))(
    '%sの確定が %s（%s）：「確定できませんでした」と言い切らず、欄は書けない。［確定されたか確かめる］で確定した版と完了の知らせが出て、版は1つ、中身は窓で見た文と同じ',
    async (_, __, ___, correction, answer, wrote) => {
      const { server } = await open({ correction })
      const readsBefore = server.reads()
      await sendFirst(server, { wrote, answer })
      expect(has(failedText)).toBe(false)
      expect(has('確定していません')).toBe(false)
      expect(dialog(), '窓は閉じない').not.toBeNull()
      expect(text(dialog()!)).toContain(inWindow)
      expect(within(dialog()!).getAllByRole('button').map((b) => b.textContent)).toEqual(['やめる', check])
      expectReadOnly(correction)
      expect(server.reads(), '処理の途中の「下書き」を今の状態と読ませないよう、自動では読み直さない').toBe(readsBefore)
      expect(versionsAdded(server, correction)).toHaveLength(wrote ? 1 : 0)

      await recheck(server)
      expect(dialog()).toBeNull()
      expect(shows(doneText(correction))).toBe(true)
      expect(has(failedText)).toBe(false)
      expect(checkButtons()).toHaveLength(0)
      expect(server.reads(), '答えの後に、記録を読み直す').toBeGreaterThan(readsBefore)
      const list = screen.getByRole('heading', { name: 'この受付の確定した記録' }).parentElement!
      expect(text(list)).toContain(written.subjective)
      expect(text(list)).toContain(correction ? '第2版' : '第1版')
      expectOneVersion(server, correction)
    },
  )

  it.each(records.flatMap(([kind, correction]) => (['［やめる］', 'Esc'] as const).flatMap((close) => ([['500', fail500], ['応答がない', lost]] as const).map(([how, answer]) => [kind, how, close, correction, answer] as const))))(
    '%sの確定が %s のあと、窓を %s で閉じた：欄は読むだけのまま、4欄より上に、ボタンの入った注意の知らせが1つだけ出て、フォーカスがそのボタンにある。押せば確かめ直せて、二重に確定しない',
    async (_, __, close, correction, answer) => {
      const { server } = await open({ correction })
      await sendFirst(server, { wrote: true, answer })
      if (close === 'Esc') {
        fireEvent.keyDown(document.activeElement ?? dialog()!, { key: 'Escape' })
        await settle()
      } else await press(within(dialog()!).getByRole('button', { name: 'やめる' }))
      expect(dialog()).toBeNull()
      const notices = noticesWith(inPane)
      expect(notices).toHaveLength(1)
      expect(notices[0].getAttribute('data-kind') === 'warning', '注意の形').toBe(true)
      expect(checkButtons()).toHaveLength(1)
      expect(notices[0].contains(checkButtons()[0]), 'ボタンは知らせの中').toBe(true)
      expect(notices[0].compareDocumentPosition(field('subjective')) & Node.DOCUMENT_POSITION_FOLLOWING, '知らせは4欄より上').toBeTruthy()
      expect(document.activeElement).toBe(checkButtons()[0])
      expectReadOnly(correction)
      expect(has(failedText)).toBe(false)
      expect(server.finalizes, '閉じただけでは送らない').toHaveLength(1)
      await recheck(server)
      expect(shows(doneText(correction))).toBe(true)
      expect(has(inPane)).toBe(false)
      expectOneVersion(server, correction)
    },
  )

  it.each([
    ['500', fail500],
    ['応答がない', lost],
    ['読めない 200', () => html(200)],
    ['401', () => problem(401, null)],
    ['403（権限がない）', () => problem(403, 'forbidden')],
    ['404', () => new Response('', { status: 404 })],
    ['429', () => problem(429, 'too-many-requests')],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
    ['符号のない 400（偽造リクエスト対策など）', () => problem(400, null)],
    ['知らない符号の 409', () => problem(409, 'zz-unknown-code')],
  ] as const)('確かめ直しの答えが %s：前の確定は終わっていることがあるので、分からないまま。窓の知らせとボタンが残り、欄は書けるようにならない。もう一度確かめると、版は1つのまま完了が出る', async (how, answer) => {
    const { server, onForbidden, onUnauthorized } = await open()
    await sendFirst(server, { wrote: true, answer: fail500 })
    server.plans.finalize.push({ answer })
    await recheck(server)
    expect(has(failedText)).toBe(false)
    expect(has('確定していません')).toBe(false)
    expect(has('入力を確かめて'), '入力の誤りと書かない').toBe(false)
    expect(dialog()).not.toBeNull()
    expect(text(dialog()!)).toContain(inWindow)
    expect(within(dialog()!).getByRole('button', { name: check })).toBeTruthy()
    expectReadOnly()
    // 401・403 は、セッションの問い直しも今のまま行う
    expect(onForbidden).toHaveBeenCalledTimes(how.startsWith('403') ? 1 : 0)
    expect(onUnauthorized).toHaveBeenCalledTimes(how === '401' ? 1 : 0)
    await press(within(dialog()!).getByRole('button', { name: 'やめる' }))
    expect(shows(inPane), '閉じた後も分からないまま').toBe(true)
    expectReadOnly()
    await recheck(server)
    expect(shows(doneText(false))).toBe(true)
    expectOneVersion(server)
  })

  it.each([
    ['記録', '取消され', false, (s: Server) => s.voidRecord(), '取消されています'],
    ['記録', 'さらに訂正され', false, (s: Server) => s.correctFurther(), '訂正されています'],
    ['訂正', '取消され', true, (s: Server) => s.voidRecord(), '取消されています'],
    ['訂正', 'さらに訂正され', true, (s: Server) => s.correctFurther(), '訂正されています'],
  ] as const)('%sの確定は終わっていて、確かめ直す前に別の画面で%sていた：完了の形にせず、今の状態を注意の形で書き、受付の状態は書かない', async (_, __, correction, meanwhile, now) => {
    const { server } = await open({ correction })
    await sendFirst(server, { wrote: true, answer: fail500 })
    const mine = { ...versionsAdded(server, correction)[0] }
    meanwhile(server)
    await recheck(server)
    expect(dialog()).toBeNull()
    const told = `確定は終わっていました（10:41）。その後、この記録は${now}。下で確かめてください。`
    expect(noticesWith(told)).toHaveLength(1)
    expect(noticesWith(told)[0].getAttribute('data-kind') === 'warning', '注意の形').toBe(true)
    expect(text(noticesWith(told)[0])).not.toContain('受付の状態')
    expect(has('確定しました（')).toBe(false)
    expect(has(failedText)).toBe(false)
    expect(checkButtons()).toHaveLength(0)
    const list = text(screen.getByRole('heading', { name: 'この受付の確定した記録' }).parentElement!)
    expect(list).toContain(now === '取消されています' ? '取消' : '別の画面で訂正した計画')
    // 確かめ直しで版は増えず、確定した中身は変わらない
    expect(versionsAdded(server, correction)).toHaveLength(now === '取消されています' ? 1 : 2)
    expect(versionsAdded(server, correction)[0]).toMatchObject({ ...written, versionId: mine.versionId })
  })

  it.each([
    ['応答が返る前に2回押し、分からなくなった後も同じ所を2回押した', true],
    ['応答が返った後に、同じ所の［確定されたか確かめる］を続けて押した', false],
  ] as const)('続けて押しても版は1つ：%s。送る要求はどれも同じ', async (_, held) => {
    const { server } = await open()
    type('subjective', written.subjective)
    type('plan', written.plan)
    await openConfirm()
    const release = held ? server.hold('finalize', { wrote: true, answer: fail500 }) : null
    if (!held) server.plans.finalize.push({ wrote: true, answer: fail500 })
    fireEvent.click(sendButton(), { detail: 1 })
    const same = within(dialog()!).queryByRole('button', { name: /^確定する$/ })
    if (held && same !== null) fireEvent.click(same, { detail: 2 })
    await settle()
    await release?.()
    expect(server.finalizes, '送信中は、もう1つ送らない').toHaveLength(1)
    const again = within(dialog()!).getByRole('button', { name: check })
    fireEvent.click(again, { detail: 1 })
    fireEvent.click(again, { detail: 2 })
    await settle()
    expect(shows(doneText(false))).toBe(true)
    expectOneVersion(server)
  })

  it('確かめ直しの答えを待つ間に画面が消えた（ロックなど）：答えが届いても、続きの要求を1つも送らない', async () => {
    const { server, view } = await open()
    await sendFirst(server, { wrote: true, answer: fail500 })
    const release = server.hold('finalize')
    await recheck(server)
    view.unmount()
    const sent = server.calls()
    await release()
    await settle()
    expect(server.calls()).toBe(sent)
  })

  it('分からないまま別の患者の受付へ移った：移った先に知らせ・ボタンが出ず、欄は書ける。前の患者の答えが後から届いても変わらない', async () => {
    const { server, toNextPatient } = await open()
    await sendFirst(server, { wrote: true, answer: fail500 })
    const release = server.hold('finalize')
    await recheck(server)
    toNextPatient()
    await waitFor(() => expect(field('subjective').value).toBe('次の患者の訴え'))
    await settle()
    await release()
    expect(dialog()).toBeNull()
    expect(has('確定できたかどうか')).toBe(false)
    expect(has('確定しました（')).toBe(false)
    expect(checkButtons()).toHaveLength(0)
    expect(four()).toEqual({ ...blank, subjective: '次の患者の訴え' })
    for (const name of names) expect(field(name).readOnly, name).toBe(false)
    for (const body of server.finalizes) expect(body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
  })
})

describe('#1521 受入条件1：確かめ直して、確定していないと決まったとき（分からないままにしない）', () => {
  /** 最初の確定は 500 で、サーバーでは終わっていなかった。確かめ直しが answer を返す。 */
  async function decided(options: Options, prepare: (s: Server) => void, answer?: (() => Response) | undefined) {
    const opened = await open(options)
    await sendFirst(opened.server, { answer: fail500 })
    expect(has(failedText), '最初の 500 では言い切らない').toBe(false)
    prepare(opened.server)
    if (answer !== undefined) opened.server.plans.finalize.push({ answer })
    await recheck(opened.server)
    return opened.server
  }
  function expectSettled() {
    expect(has(inPane)).toBe(false)
    expect(has(inWindow)).toBe(false)
    expect(checkButtons()).toHaveLength(0)
  }

  it.each([
    ['all-fields-empty', false, () => problem(400, 'all-fields-empty'), '4つの欄がすべて空のため、確定できませんでした。'],
    ['correction-reason-required', true, () => problem(400, 'correction-reason-required'), '訂正の理由が空のため、確定できませんでした。'],
    ['clinical-at-outside-service-date', false, () => problem(400, 'clinical-at-outside-service-date'), '診療の日時が受付の日と違うため、確定できませんでした。'],
    ['open-prescription-drafts', false, () => problem(409, 'open-prescription-drafts', { count: 1, kinds: ['prescription'] }), '処方の下書きが 1 件あります。'],
    ['open-order-drafts', false, () => problem(409, 'open-order-drafts', { kinds: ['lab_order'] }), '検査の指示の下書きがあります'],
  ] as const)('%s：今の理由の文が出て、また書ける。直した文は、新しい確定（別の requestId）で1つの版になる', async (_, correction, answer, reason) => {
    const server = await decided({ correction }, () => undefined, answer)
    expect(dialog()).toBeNull()
    expect(shows(reason)).toBe(true)
    expectSettled()
    expect(four()).toEqual(written)
    type('plan', '直した方針')
    await openConfirm()
    await press(sendButton())
    expect(server.finalizes).toHaveLength(3)
    expect(server.finalizes[2].requestId).not.toBe(server.finalizes[0].requestId)
    expect(versionsAdded(server, correction)).toHaveLength(1)
    expect(versionsAdded(server, correction)[0]).toMatchObject({ ...written, plan: '直した方針' })
  })

  it.each([
    ['quotation-source-unreadable', () => problem(503, 'quotation-source-unreadable'), '検査結果を読めないため'],
    ['quotation-source-not-of-patient', () => problem(409, 'quotation-source-not-of-patient'), '開いている患者の値でないものがあります'],
    ['quotation-source-changed', () => problem(409, 'quotation-source-changed', { items: [{ quotationId: 'q-m-weight', state: 'superseded', currentSourceId: null }] }), '引用した値のうち 1件の出所が、引用の後に変わりました'],
  ] as const)('%s：窓に今の理由が出て、［やめる］で閉じると、また書ける', async (_, answer, reason) => {
    const server = await decided({ quotations: [quotation('m-weight')] }, () => undefined, answer)
    expect(dialog()).not.toBeNull()
    expect(text(dialog()!)).toContain(reason)
    expectSettled()
    await press(within(dialog()!).getByRole('button', { name: 'やめる' }))
    expectSettled()
    expect(four()).toEqual(written)
    for (const name of names) expect(field(name).readOnly, name).toBe(false)
    expect(server.state.versions).toHaveLength(0)
  })

  it('draft-revision-conflict（別の画面が保存していた）：見比べが出て、この画面の入力を選べばまた書ける', async () => {
    const server = await decided({}, (s) => s.otherScreen({ soap: { ...written, plan: '別の画面の方針' } }))
    expect(dialog()).toBeNull()
    expectSettled()
    await press(button('この画面の入力で保存する'))
    expect(four()).toEqual(written)
    for (const name of names) expect(field(name).readOnly, name).toBe(false)
    expect(server.state.versions).toHaveLength(0)
  })

  it('draft-already-finalized（別の画面の、別の要求で確定済み）：既に確定されていることと、確定した版が出る。自分の確定が済んだとは書かない', async () => {
    const server = await decided({}, (s) => s.finalizeElsewhere())
    expect(dialog()).toBeNull()
    expectSettled()
    expect(shows('この記録は、既に確定されています（別の画面で確定した可能性があります）。')).toBe(true)
    expect(has('確定しました（')).toBe(false)
    expect(text(screen.getByRole('heading', { name: 'この受付の確定した記録' }).parentElement!)).toContain('別の画面で足した計画')
    expect(server.state.versions).toHaveLength(1)
  })

  it.each([
    ['draft-discarded', 'この下書きは破棄されています'],
    ['draft-not-found', 'この下書きは見つかりません'],
    ['record-voided', 'この記録は取消されています'],
  ] as const)('%s：今の理由の文が出て、分からない知らせとボタンは残らない', async (type_, reason) => {
    await decided({}, (s) => void (s.state.draft = null), () => problem(409, type_))
    expect(dialog()).toBeNull()
    expect(shows(reason)).toBe(true)
    expectSettled()
  })

  it('record-context-mismatch（患者・受付と合わない）：今の知らせが出て、送り直すボタンは残らず、欄は書けない', async () => {
    await decided({}, () => undefined, () => problem(409, 'record-context-mismatch'))
    expect(dialog()).toBeNull()
    expect(shows('この画面は、開いている患者・受付と合いません。')).toBe(true)
    expectSettled()
    expectReadOnly()
  })
})

describe('#1521 受入条件1：確かめ直しが 200 で、その後に記録を読み直す間・読み直せなかったとき（200 は「前の確定が終わっていた」ことの答えで、今の状態ではない。画面の設計の追記 10節）', () => {
  const landed = (correction: boolean) => `${correction ? '訂正の' : ''}確定は終わっていました（10:41）。`
  const readingText = (correction: boolean) => `${landed(correction)}今の状態を読み込んでいます…`
  const unreadText = (correction: boolean) => `${landed(correction)}その後に取消・訂正されていないかは、確かめられていません。［受付一覧に戻る］を押し、この受付を開き直して確かめてください。`
  /** 「確定しました」「受付の状態」を、読み直す前・読み直せないうちに出さない。 */
  function expectNotDone() {
    expect(has('確定しました（')).toBe(false)
    expect(noticesWith('受付の状態'), '知らせに受付の状態を書かない（見出しの行の状態は別）').toHaveLength(0)
    expect(has(failedText)).toBe(false)
    expect(dialog()).toBeNull()
    expect(checkButtons()).toHaveLength(0)
    expect(document.activeElement, 'フォーカスが body に落ちた').not.toBe(document.body)
  }
  function expectUnread(correction: boolean, reason: string | null) {
    expectNotDone()
    const notices = noticesWith(landed(correction))
    expect(notices, '知らせは1つ').toHaveLength(1)
    expect(text(notices[0])).toContain(unreadText(correction))
    expect(notices[0].getAttribute('data-kind') === 'warning', '注意の形').toBe(true)
    if (reason !== null) expect(shows(reason), '読めなかった理由は今のまま').toBe(true)
    expect(screen.getByRole('heading', { name: '診察' })).toBeTruthy()
    expect(screen.getByRole('button', { name: '受付一覧に戻る' })).toBeTruthy()
    // 前に読んだ記録・下書きを、今の状態として出さない
    expect(document.getElementById('soap-subjective')).toBeNull()
    expect(has(written.subjective)).toBe(false)
  }
  const unreadable = [
    ['500', fail500, '診察画面を開けませんでした。'],
    ['応答がない', lost, '診察画面を開けませんでした。通信を確かめて、もう一度試してください。'],
    ['403（権限がない）', () => problem(403, 'forbidden'), 'この操作の権限がありません。'],
    ['403（開く理由を選ばない）', () => problem(403, 'access-reason-required'), 'この患者を開く理由を選んでいないため、診察画面を開いていません。'],
    ['200 だが別の患者の記録', () => reply({ encounterId: 'e-1', patientId: 'p-2', otherDrafts: [], finalizedVersions: [], myDrafts: [] }), 'この受付は、開いている患者のものではありません。'],
  ] as const

  it.each(records.flatMap(([kind, correction]) => unreadable.map(([how, answer, reason]) => [kind, how, correction, answer, reason] as const)))(
    '%sの確定を確かめ直した後の読み直しが %s：完了の形にせず、受付の状態も書かず、その後の取消・訂正を確かめられていないことを注意の形で書く。理由の知らせは今のまま。版は1つ',
    async (_, __, correction, answer, reason) => {
      const { server } = await open({ correction })
      await sendFirst(server, { wrote: true, answer: lost })
      server.plans.read.push({ answer })
      await recheck(server)
      await waitFor(() => expect(document.getElementById('soap-subjective')).toBeNull())
      expectUnread(correction, reason)
      expectOneVersion(server, correction)
    },
  )

  it('読み直しが 401：ログインへ移すよう知らせ、完了とは書かない', async () => {
    const { server, onUnauthorized } = await open()
    await sendFirst(server, { wrote: true, answer: lost })
    server.plans.read.push({ answer: () => problem(401, null) })
    await recheck(server)
    expect(onUnauthorized).toHaveBeenCalled()
    expect(has('確定しました（')).toBe(false)
    expect(noticesWith('受付の状態'), '知らせに受付の状態を書かない（見出しの行の状態は別）').toHaveLength(0)
  })

  it.each(
    records.flatMap(([kind, correction]) =>
      ([
        ['読み直せた', () => undefined, undefined, 'done'],
        ['読み直すと取消されていた', (s: Server) => s.voidRecord(), undefined, 'voided'],
        ['読み直せなかった', () => undefined, fail500, 'unread'],
      ] as const).map(([then, meanwhile, answer, end]) => [kind, then, correction, meanwhile, answer, end] as const),
    ),
  )('%sの確定を確かめ直し、読み直しの応答が遅れ、%s：待つ間は「終わっていました」「読み込んでいます」だけを情報の形で書き、完了の形と受付の状態を出さず、欄は書けない。届いた後の文に替わる', async (_, __, correction, meanwhile, answer, end) => {
    const { server } = await open({ correction })
    await sendFirst(server, { wrote: true, answer: lost })
    meanwhile(server)
    const release = server.hold('read', answer === undefined ? {} : { answer })
    await recheck(server)
    await waitFor(() => expect(document.activeElement, 'フォーカスが body に落ちた').not.toBe(document.body))
    expectNotDone()
    const waiting = noticesWith(readingText(correction))
    expect(waiting).toHaveLength(1)
    expect(waiting[0].getAttribute('data-kind') === 'info', '情報の形').toBe(true)
    if (document.getElementById('soap-subjective') !== null) {
      expectReadOnly(correction)
      for (const name of names) expect(tryType(name, '待つ間の文'), name).toBe(false)
    }

    await release()
    expect(has('今の状態を読み込んでいます')).toBe(false)
    if (end === 'done') expect(shows(doneText(correction))).toBe(true)
    if (end === 'voided') {
      expect(noticesWith('その後、この記録は取消されています。下で確かめてください。')).toHaveLength(1)
      expectNotDone()
    }
    if (end === 'unread') expectUnread(correction, '診察画面を開けませんでした。')
    expect(checkButtons()).toHaveLength(0)
    expect(document.activeElement).not.toBe(document.body)
    expectOneVersion(server, correction)
  })

  it.each(records)('最初の%sの確定がそのまま 200 で、読み直しに失敗した：今終わった確定の答えなので、今の完了の知らせと理由のまま（今も通る）', async (_, correction) => {
    const { server } = await open({ correction })
    type('subjective', written.subjective)
    type('plan', written.plan)
    await openConfirm()
    server.plans.read.push({ answer: fail500 })
    await press(sendButton())
    await waitFor(() => expect(document.getElementById('soap-subjective')).toBeNull())
    expect(shows(doneText(correction))).toBe(true)
    expect(shows('診察画面を開けませんでした。')).toBe(true)
    expect(has('確定は終わっていました')).toBe(false)
    expectOneVersion(server, correction)
  })
})

// ---- 受入条件2・3（保存） ----

const pressAgain = 'もう一度［下書きを保存する］を押してください。'
const saveUnknown = '保存できたか確かめられませんでした。入力は残っています。'
const saveUnknownText = (how: string) => (how === '応答がない' ? `${saveUnknown}通信を確かめて、${pressAgain}` : `${saveUnknown}${pressAgain}`)
const bandUnknown = '保存できたか不明（上の知らせを見てください）'
const bandFailed = '保存できませんでした（上の知らせを見てください）'

function expectSaveUnknown(how: string, onDirtyChange: ReturnType<typeof vi.fn>, kept: Soap) {
  expect(shows(saveUnknownText(how))).toBe(true)
  expect(band()).toBe(bandUnknown)
  expect(has('保存できませんでした'), '知らせも帯も言い切らない').toBe(false)
  expect(has('保存しました（')).toBe(false)
  expect(four()).toEqual(kept)
  for (const name of names) expect(field(name).readOnly, name).toBe(false)
  expect(onDirtyChange).toHaveBeenLastCalledWith(true)
  expect(saveButton().disabled).toBe(false)
}
function expectSaved(onDirtyChange: ReturnType<typeof vi.fn>) {
  expect(band()).toBe('保存しました（10:35）')
  expect(has('確かめられませんでした')).toBe(false)
  expect(has('保存できたか不明')).toBe(false)
  expect(onDirtyChange).toHaveBeenLastCalledWith(false)
  expect(saveButton().disabled).toBe(true)
}

describe('#1521 受入条件2・3：記録の保存が、結果の分からない失敗で終わった', () => {
  it.each(unknownAnswers)('下書きの保存が %s（サーバーでは終わっていなかった）：知らせも帯も「保存できませんでした」と言い切らず、入力は残って書ける。押し直すと保存できて、知らせが消える', async (how, answer) => {
    const { server, onDirtyChange } = await open()
    type('subjective', written.subjective)
    server.plans.put.push({ answer })
    await pressSave()
    expectSaveUnknown(how, onDirtyChange, { ...before, subjective: written.subjective })
    await pressSave()
    expect(server.state.draft!.soap).toEqual({ ...before, subjective: written.subjective })
    expectSaved(onDirtyChange)
  })

  it.each(unknownAnswers.flatMap(([how, answer]) => landings.map(([landing, wrote]) => [how, landing, answer, wrote] as const)))('最初の保存の「記録を作る」が %s（%s）：同じ見せ方で、入力は残る。押し直しても同じ requestId で、記録は1件', async (how, _, answer, wrote) => {
    const { server, onDirtyChange } = await open({ draft: null })
    type('subjective', '初めての訴え')
    server.plans.create.push({ wrote, answer })
    await pressSave()
    expectSaveUnknown(how, onDirtyChange, { ...blank, subjective: '初めての訴え' })
    expect(server.puts).toHaveLength(0)
    await pressSave()
    expect(server.creates).toHaveLength(2)
    expect(server.creates[1]).toEqual(server.creates[0])
    expect([...server.state.records]).toEqual(['r-1'])
    expect(server.state.draft!.soap.subjective).toBe('初めての訴え')
    expectSaved(onDirtyChange)
  })

  it.each(landings)('最初の保存で、記録は作れたが「下書きを書く」の応答がない（%s）：同じ見せ方で、押し直しても記録は1件。書いた文は失われない', async (_, wrote) => {
    const { server, onDirtyChange } = await open({ draft: null })
    type('subjective', '初めての訴え')
    server.plans.put.push({ wrote, answer: lost })
    await pressSave()
    expectSaveUnknown('応答がない', onDirtyChange, { ...blank, subjective: '初めての訴え' })
    await pressSave()
    // 届いていれば、前の revision のままの送り直しは衝突になる。どちらを選んでも、書いた文は同じ
    if (wrote) await press(button('この画面の入力で保存する'))
    expect(server.creates).toHaveLength(1)
    expect([...server.state.records]).toEqual(['r-1'])
    expect(server.state.draft!.soap.subjective).toBe('初めての訴え')
    expect(field('subjective').value).toBe('初めての訴え')
  })

  it('最初の保存を続けて2回押し、1回目の「記録を作る」は届いて応答だけ失われた：記録は1件で、2回目の分で保存できる', async () => {
    const { server, onDirtyChange } = await open({ draft: null })
    type('subjective', '初めての訴え')
    const release = server.hold('create', { wrote: true, answer: lost })
    fireEvent.click(saveButton(), { detail: 1 })
    fireEvent.click(saveButton(), { detail: 2 })
    await settle()
    await release()
    if (band() === bandUnknown) await pressSave() // 2回目の押しを受けない作りでもよい
    expect(new Set(server.creates.map((c) => c.requestId)).size).toBe(1)
    expect([...server.state.records]).toEqual(['r-1'])
    expect(server.state.draft!.soap.subjective).toBe('初めての訴え')
    expectSaved(onDirtyChange)
  })

  it('訂正の下書きの保存の応答がない：同じ見せ方で、訂正の理由の入力も残る', async () => {
    const { server, onDirtyChange } = await open({ correction: true })
    type('plan', written.plan)
    fireEvent.change(reasonField()!, { target: { value: '書き換えた理由' } })
    server.plans.put.push({ answer: lost })
    await pressSave()
    expectSaveUnknown('応答がない', onDirtyChange, { ...before, plan: written.plan })
    expect(reasonField()!.value).toBe('書き換えた理由')
    await pressSave()
    expect(server.state.draft).toMatchObject({ reason: '書き換えた理由', soap: { plan: written.plan } })
  })

  it.each([
    ['429', () => problem(429, 'too-many-requests')],
    ['400', () => problem(400, 'validation')],
    ['403', () => problem(403, 'forbidden')],
    ['409（患者・受付と合わない）', () => problem(409, 'record-context-mismatch')],
  ] as const)('断られたと決まる %s では、帯は今までどおり「保存できませんでした」（今も通る。分からないものと混ぜないことの確かめ）', async (_, answer) => {
    const { server } = await open()
    type('subjective', written.subjective)
    server.plans.put.push({ answer })
    await pressSave()
    expect(band()).toBe(bandFailed)
    expect(has('保存できたか')).toBe(false)
  })
})

/** 見比べの1つの列（見出しから上へたどり、もう一方の見出しを含まない最も外側の要素）。 */
const columns = ['保存されている内容', 'この画面の入力'] as const
type Column = (typeof columns)[number]
function column(title: Column): string {
  const [mine, other] = [title, columns.find((c) => c !== title)!].map((name) => screen.getByRole('heading', { name }))
  let el: HTMLElement = mine
  while (el.parentElement !== null && !el.parentElement.contains(other)) el = el.parentElement
  return text(el)
}
const mineS = 'この画面の訴え'
const theirS = '別の画面の訴え'

describe('#1521 受入条件2：分からない間は「保存していない変更がある」と扱う（欄が前に保存した内容と同じでも、押したら必ず送る）', () => {
  /** S を書いた保存は届いたが、応答が失われた。その後、S を元の文に戻した。 */
  async function putBack(wrote: boolean) {
    const opened = await open()
    type('subjective', mineS)
    opened.server.plans.put.push({ wrote, answer: lost })
    await pressSave()
    expect(opened.server.state.draft!.soap.subjective).toBe(wrote ? mineS : before.subjective)
    type('subjective', before.subjective)
    await settle()
    expect(saveButton().disabled).toBe(false)
    expect(opened.onDirtyChange).toHaveBeenLastCalledWith(true)
    expect(has('保存しました（')).toBe(false)
    expect(opened.server.puts).toHaveLength(1)
    return opened
  }
  const ways: Record<string, () => Promise<unknown>> = {
    '［下書きを保存する］': pressSave,
    '最後の入力から3秒の自動の保存': async () => {
      await act(async () => void (await vi.advanceTimersByTimeAsync(3100)))
      await settle()
    },
    '画面を離れる前の保存': async () => {
      let left: readonly unknown[] = []
      await act(async () => void (left = await flush!()))
      await settle()
      expect(left, '保存できていないので、離れる前の確かめを出す').not.toEqual([])
    },
    '確定へ進む前の保存': () => press(button(toConfirm)),
  }

  it.each(Object.keys(ways))('届いていた保存の後に文を元へ戻し、%s：要求が出て、サーバーに残っている「消したはずの文」が見比べに出る。確定の窓は開かず、この画面の入力を選べば元の文が残る', async (way) => {
    if (way.includes('自動')) vi.useFakeTimers({ shouldAdvanceTime: true })
    const { server } = await putBack(true)
    await ways[way]()
    expect(server.puts).toHaveLength(2)
    expect(server.puts[1].subjective).toBe(before.subjective)
    expect(dialog()).toBeNull()
    expect(column('保存されている内容')).toContain(mineS)
    expect(column('この画面の入力')).toContain(before.subjective)
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap.subjective).toBe(before.subjective)
  })

  it('届いていなかった保存の後に文を元へ戻して押し直した：要求が出て、保存できたら「変更がある」の扱いを終える', async () => {
    const { server, onDirtyChange } = await putBack(false)
    await pressSave()
    expect(server.puts).toHaveLength(2)
    expect(server.state.draft!.soap).toEqual(before)
    expectSaved(onDirtyChange)
  })

  it('引用だけを足す保存で、引用が断られ、除いた送り直しが 500：4欄は変えていなくても［下書きを保存する］が押せて、要求が出て、保存できたら終わる', async () => {
    const { server, onDirtyChange } = await open()
    server.plans.put.push({ answer: () => problem(409, 'quotation-source-not-current', { items: [{ position: 1, state: 'superseded' }] }) }, { answer: fail500 })
    await press(await screen.findByRole('button', { name: /^O欄に引用　体重/ }))
    expect(server.puts).toHaveLength(2)
    expect(shows(saveUnknownText('500'))).toBe(true)
    expect(band()).toBe(bandUnknown)
    expect(saveButton().disabled).toBe(false)
    await pressSave()
    expect(server.puts).toHaveLength(3)
    expect(server.state.draft!.soap).toEqual(before)
    expect(band()).toBe('保存しました（10:35）')
    expect(has(saveUnknown)).toBe(false)
    expect(saveButton().disabled).toBe(true)
    expect(onDirtyChange).toHaveBeenLastCalledWith(false)
  })

  it('下書きが別のものに替わったら、この扱いを終える：替わった後の欄は「変更がある」と数えず、前の知らせも残らない', async () => {
    const { server } = await putBack(false)
    server.state.draft = null
    await pressSave()
    expect(shows('この下書きは破棄されています')).toBe(true)
    expect(has(saveUnknown)).toBe(false)
    expect(has('保存できたか不明')).toBe(false)
    expect(saveButton().disabled).toBe(true)
  })
})

// ---- 衝突の見比べ ----

const maybeMine = (time: string) => `この下書きは、あなたが ${time} に保存しています（結果を確かめられなかった、この画面の保存かもしれません）。2つを見比べて、残すほうを選んでください。`
const elsewhere = (time: string) => `この下書きは、別の画面であなたが ${time} に保存しています。この画面の入力は、まだ保存されていません。`

describe('#1521 受入条件2：分からない保存の後の衝突で、「別の画面で」「まだ保存されていません」と言い切らない', () => {
  it.each(unknownAnswers)('届いていた保存（%s）の後に続きを書いて衝突した：前の失敗の知らせは残らず、2つを見比べて選べる。この画面の入力を選ぶと、続きまで保存される', async (_, answer) => {
    const { server } = await open()
    type('subjective', mineS)
    server.plans.put.push({ wrote: true, answer })
    await pressSave()
    type('subjective', `${mineS}と続き`)
    await pressSave()
    expect(shows(maybeMine('10:35'))).toBe(true)
    expect(has('別の画面で')).toBe(false)
    expect(has('まだ保存されていません')).toBe(false)
    expect(has(saveUnknown)).toBe(false)
    expect(has('［下書きを保存する］を押してください'), '押せないボタンを頼まない').toBe(false)
    expect(has('保存できたか不明'), '衝突は、断られたと決まる').toBe(false)
    expect(column('保存されている内容')).toContain(`S（患者の訴え）：${mineS}`)
    expect(column('保存されている内容')).not.toContain('と続き')
    expect(column('この画面の入力')).toContain(`${mineS}と続き`)
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap.subjective).toBe(`${mineS}と続き`)
    expect([...server.state.records]).toHaveLength(1)
  })

  it('［保存されている内容に切り替える］も今までどおり選べて、届いていた文に替わる', async () => {
    const { server } = await open()
    type('subjective', mineS)
    server.plans.put.push({ wrote: true, answer: fail500 })
    await pressSave()
    type('subjective', `${mineS}と続き`)
    await pressSave()
    await press(button('保存されている内容に切り替える'))
    await press(button('入力を捨てて切り替える'))
    expect(field('subjective').value).toBe(mineS)
    expect(server.state.draft!.soap.subjective).toBe(mineS)
  })

  it('分からない保存は届いておらず、別の画面が保存していた：画面には区別できないので、同じ文を出す', async () => {
    const { server } = await open()
    type('subjective', mineS)
    server.plans.put.push({ answer: lost })
    await pressSave()
    server.otherScreen({ soap: { ...before, subjective: theirS } })
    await pressSave()
    expect(shows(maybeMine('10:38'))).toBe(true)
    expect(has('まだ保存されていません')).toBe(false)
  })

  it.each([
    ['前に失敗した保存がない', async () => undefined],
    ['分からない保存の後に、一度保存できていた', async (server: Server) => {
      server.plans.put.push({ answer: lost })
      await pressSave()
      await pressSave()
      type('subjective', `${mineS}と続き`)
    }],
    ['前の保存は 429 で断られていた', async (server: Server) => {
      server.plans.put.push({ answer: () => problem(429, 'too-many-requests') })
      await pressSave()
    }],
  ] as const)('%s：衝突の文は今のまま。前の失敗の知らせは残らない', async (_, prepare) => {
    const { server } = await open()
    type('subjective', mineS)
    await prepare(server)
    server.otherScreen({ soap: { ...before, subjective: theirS } })
    await pressSave()
    expect(shows(elsewhere('10:38'))).toBe(true)
    expect(has('かもしれません')).toBe(false)
    expect(has('入力は残っています')).toBe(false)
  })

  it('分からない保存の後の衝突で選び終えたら、その次の衝突の文は今のまま（前の分からない保存を持ち越さない）', async () => {
    const { server } = await open()
    type('subjective', mineS)
    server.plans.put.push({ wrote: true, answer: lost })
    await pressSave()
    type('subjective', `${mineS}と続き`)
    await pressSave()
    expect(shows(maybeMine('10:35'))).toBe(true)
    await press(button('この画面の入力で保存する'))
    server.otherScreen({ soap: { ...before, subjective: theirS } })
    await pressSave()
    expect(shows(elsewhere('10:38'))).toBe(true)
    expect(has('かもしれません')).toBe(false)
  })
})

describe('#1521 衝突が続けて2回起きたとき、2回目の知らせへフォーカスが移る（見えることは通し試験）', () => {
  async function second(focusOn: () => HTMLElement) {
    const { server } = await open()
    type('subjective', mineS)
    server.otherScreen({ soap: { ...before, subjective: theirS } })
    await pressSave()
    await press(button('この画面の入力で保存する'))
    server.otherScreen({ soap: { ...before, subjective: `${theirS}2` } })
    const el = focusOn()
    act(() => el.focus())
    expect(document.activeElement).toBe(el)
    await pressSave()
    expect(column('保存されている内容')).toContain(`${theirS}2`)
    return el
  }
  it.each([
    ['保存の状態の文', () => document.querySelector<HTMLElement>('footer .save-state')!],
    ['［下書きを保存する］', saveButton],
    ['［下書きを破棄する］', () => button('下書きを破棄する')],
    ['［内容を確かめて確定する］', () => button(toConfirm)],
  ] as const)('フォーカスが下の帯の%sにあるとき', async (_, focusOn) => {
    await second(focusOn)
    expect(document.activeElement).not.toBe(document.body)
    expect(text(document.activeElement!)).toContain(elsewhere('10:38'))
  })
  it('ほかの所（［受付一覧に戻る］）にあるときは、動かさない', async () => {
    const back = await second(() => button('受付一覧に戻る'))
    expect(document.activeElement).toBe(back)
  })
})

describe('#1521 衝突の見比べの左右（PR #1528 の動作確認 R4。左右を入れ替えると落ちる）', () => {
  it('日時・訂正の理由・引用・4欄が全部違う：「保存されている内容」の列に別の画面の値、「この画面の入力」の列にこの画面の値が出て、もう一方の値は混ざらない（今も通る）', async () => {
    const { server } = await open({ correction: true, quotations: [quotation('m-weight')] })
    server.otherScreen({ soap: { ...before, subjective: theirS }, clinicalAt: '2026-12-12T01:20:00Z', reason: '別の画面で直した理由', quotations: [quotation('m-pulse')] })
    type('subjective', mineS)
    fireEvent.change(reasonField()!, { target: { value: 'この画面で書き換えた理由' } })
    await press(button('直す'))
    fireEvent.change(screen.getByLabelText('時刻'), { target: { value: '10:05' } })
    await pressSave()
    const theirs = ['2026/12/12 10:20', '別の画面で直した理由', '脈拍 72', theirS]
    const mine = ['2026/12/12 10:05', 'この画面で書き換えた理由', '体重 64.2 kg', mineS]
    for (const value of theirs) expect([column('保存されている内容').includes(value), column('この画面の入力').includes(value)], value).toEqual([true, false])
    for (const value of mine) expect([column('保存されている内容').includes(value), column('この画面の入力').includes(value)], value).toEqual([false, true])
    for (const name of columns) for (const row of ['診療の日時', '訂正の理由', '引用した値']) expect(column(name), name).toContain(row)
  })
})

// ---- 受入条件4 ----

const withdrawnLab = 'この患者の結果として取り消された検査結果です。別の患者の結果だった可能性があります。選んだ後に、この引用を外してください。'
const weightText = '体重 64.2 kg'
const labText = 'HbA1c（NGSP） 7.40 %（検査結果 採取 2026/11/14）'
const marks = [
  ['予診の訂正', 'm-weight', `${weightText}（この受付の予診）`, { sourceState: 'superseded' }, '引用の後に予診が訂正された', '下'],
  ['予診の取消', 'm-weight', `${weightText}（この受付の予診）`, { sourceState: 'withdrawn' }, '引用の後に予診が取消された', '下'],
  ['検査結果の訂正', 'l-1', labText, { sourceState: 'superseded' }, '引用の後に検査結果が訂正された', '下'],
  ['検査結果の取消', 'l-1', labText, { sourceState: 'withdrawn' }, withdrawnLab, '上'],
  ['出所の状態を確かめられない', 'm-weight', `${weightText}（この受付の予診）`, { sourceState: 'unknown' }, '出所の状態を確かめられませんでした', '下'],
  ['取り込めていない訂正', 'l-1', labText, { blockedCorrection: true }, '取り込めていない訂正あり', '下'],
] as const
const allMarks = [...new Set(marks.map((m) => m[4]))]
/** O に文を入れておく（引用だけの O の書き方「（文はありません。引用した値だけです）」が、引用の行の照らしに混ざらないように）。 */
const theirs: Soap = { ...before, subjective: theirS }

describe('#1521 受入条件4：衝突の見比べの「引用した値」で、訂正・取消などのあった値に印が出る', () => {
  it.each(marks)('%s：この画面は変わる前に読んでいても、左右のどちらにも同じ印が、その値の所にだけ出る', async (_, id, value, over, mark, place) => {
    const { server } = await open({ quotations: [quotation('m-pulse'), quotation(id)] })
    server.otherScreen({ soap: theirs, quotations: [quotation('m-pulse'), quotation(id, over), quotation('m-height')] })
    type('subjective', mineS)
    await pressSave()
    for (const name of columns) {
      const shown = column(name)
      expect(count(shown, mark), `${name}：印は1つ`).toBe(1)
      for (const other of allMarks) if (other !== mark) expect(shown, `${name}：ほかの印`).not.toContain(other)
      const at = [shown.indexOf('脈拍 72'), ...(place === '上' ? [shown.indexOf(mark), shown.indexOf(value)] : [shown.indexOf(value), shown.indexOf(mark)]), ...(name === '保存されている内容' ? [shown.indexOf('身長 158.2 cm')] : [])]
      expect(at.every((i) => i >= 0), `${name}：値と印がある`).toBe(true)
      expect(at, `${name}：印は、その値のすぐ${place}`).toEqual([...at].sort((a, b) => a - b))
    }
  })

  it('血圧の組：上も下も訂正されていれば1つの行に印が1つ。上だけなら行を分け、印は上の値の所にだけ出る（左右とも同じ）', async () => {
    const pair = (high: Json, low: Json) => [quotation('m-high', high), quotation('m-low', low), quotation('m-pulse')]
    const superseded = { sourceState: 'superseded' }
    const mark = '引用の後に予診が訂正された'
    const { server } = await open({ quotations: [quotation('m-high'), quotation('m-low')] })
    server.otherScreen({ soap: theirs, quotations: pair(superseded, superseded) })
    type('subjective', mineS)
    await pressSave()
    for (const name of columns) {
      expect(column(name), name).toContain('血圧 138/82')
      expect(count(column(name), mark), name).toBe(1)
    }
    await press(button('保存されている内容に切り替える'))
    await press(button('入力を捨てて切り替える'))
    server.otherScreen({ soap: { ...theirs, plan: '別の画面の計画' }, quotations: pair(superseded, {}).slice(0, 2) })
    type('subjective', mineS)
    await pressSave()
    for (const name of columns) {
      const shown = column(name)
      expect(count(shown, mark), name).toBe(1)
      const at = ['血圧（上） 138', mark, '血圧（下） 82'].map((part) => shown.indexOf(part))
      expect(at.every((i) => i >= 0), name).toBe(true)
      expect(at, name).toEqual([...at].sort((a, b) => a - b))
    }
  })

  it('この画面でこれから足す引用（まだ保存していない）も、別の画面が同じ出所を引用していて訂正されていれば、左右に同じ印が出る', async () => {
    const { server } = await open()
    server.otherScreen({ soap: theirs, quotations: [quotation('m-weight', { sourceState: 'superseded' }), quotation('m-pulse')] })
    type('subjective', mineS)
    await press(await screen.findByRole('button', { name: /^O欄に引用　体重/ }))
    for (const name of columns) {
      expect(column(name), name).toContain(weightText)
      expect(count(column(name), '引用の後に予診が訂正された'), name).toBe(1)
    }
    expect(column('この画面の入力')).toContain('まだ保存していない引用')
  })

  it('「この画面の入力」だけにある引用は、画面が前に読んだ状態の印を出す。保存されている側には出ない', async () => {
    const { server } = await open({ quotations: [quotation('m-weight', { sourceState: 'superseded' })] })
    server.otherScreen({ soap: theirs, quotations: [quotation('m-pulse')] })
    type('subjective', mineS)
    await pressSave()
    expect(column('この画面の入力')).toContain('引用の後に予診が訂正された')
    expect(column('保存されている内容')).not.toContain('引用の後に予診が訂正された')
  })

  it('状態は読み直した応答のものを使う：この画面では「確かめられない」だった出所が、読み直すと今の値だった → 左右とも印を出さない', async () => {
    const { server } = await open({ quotations: [quotation('m-weight', { sourceState: 'unknown' })] })
    server.otherScreen({ soap: theirs, quotations: [quotation('m-weight'), quotation('m-pulse')] })
    type('subjective', mineS)
    await pressSave()
    for (const name of columns) {
      expect(column(name), name).toContain(weightText)
      for (const mark of allMarks) expect(column(name), name).not.toContain(mark)
    }
  })

  it.each(['この画面の入力で保存する', '保存されている内容に切り替える'])('引用が左右で同じなら「引用した値」の行は出さず、［%s］の後の O の欄に、読み直した状態の印が出る（今も通る）', async (choice) => {
    const { server } = await open({ quotations: [quotation('m-weight')] })
    server.otherScreen({ soap: theirs, quotations: [quotation('m-weight', { sourceState: 'superseded' })] })
    type('subjective', mineS)
    await pressSave()
    for (const name of columns) expect(column(name), name).not.toContain('引用した値')
    await press(button(choice))
    if (choice.startsWith('保存されている')) await press(button('入力を捨てて切り替える'))
    expect(text(screen.getByRole('group', { name: 'O欄に引用した値' }))).toContain('引用の後に予診が訂正された')
  })
})

// ---- 操作の順番を変えても成り立つこと（design-and-verification.md 3.5） ----

describe('#1521 受入条件1・3：操作の順番を変えても成り立つこと', () => {
  /** 種を固定した乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  it.each([
    ['記録', 1521, false],
    ['記録', 15210, false],
    ['訂正', 15211, true],
  ] as const)('%sの確定（種 %i）：確定・確かめ直し・応答の失敗（届いた・届かない）・窓を閉じる・欄に打つを並べても、版は1つで、中身は最初に送ったときの窓の文と同じ。分からない間は欄に入らず、「できませんでした」と言わない', async (_, seed, correction) => {
    const next = random(seed)
    const did = { landedUnknown: 0, unknownAgain: 0, closed: 0, typedInVain: 0, doubled: 0 }
    for (let round = 0; round < 12; round++) {
      const { server } = await open({ correction })
      const steps: string[] = []
      const where = () => `種 ${seed}、${round + 1}回目、操作：${steps.join(' → ')}`
      const plan = (first: boolean) => {
        const dice = next()
        if (dice < 0.2) return steps.push('ふつうの答え')
        const refusals = [() => problem(403, 'forbidden'), () => problem(429, 'too-many-requests'), () => new Response('', { status: 404 })]
        const [how, answer] = first || dice < 0.8 ? unknownAnswers[Math.floor(next() * unknownAnswers.length)] : (['403・429・404', refusals[Math.floor(next() * refusals.length)]] as const)
        const wrote = next() < 0.5
        steps.push(`${how}（${wrote ? '届いた' : '届かない'}）`)
        if (wrote) did.landedUnknown++
        if (!first) did.unknownAgain++
        server.plans.finalize.push({ wrote, answer })
        return undefined
      }
      const content: Soap = { ...before, subjective: `訴え${round}`, plan: `方針${round}` }
      type('subjective', content.subjective)
      type('plan', content.plan)
      const window = await openConfirm()
      for (const value of [content.subjective, content.plan]) expect(text(window), where()).toContain(value)
      steps.push('確定する')
      plan(true)
      await press(sendButton())
      for (let step = 0; step < 14 && !shows(doneText(correction)); step++) {
        // 分からない間は、いつも成り立つ
        expect(has(failedText), where()).toBe(false)
        expect(has('確定していません'), where()).toBe(false)
        expect(checkButtons().length, where()).toBeGreaterThan(0)
        expect(versionsAdded(server, correction).length, where()).toBeLessThanOrEqual(1)
        const dice = next()
        if (dice < 0.3) {
          steps.push('打つ')
          did.typedInVain++
          for (const name of names) expect(tryType(name, '分からない間の文'), where()).toBe(false)
        } else if (dice < 0.5 && dialog() !== null) {
          steps.push('やめる')
          did.closed++
          await press(within(dialog()!).getByRole('button', { name: 'やめる' }))
        } else {
          if (dialog() === null) {
            steps.push('面の［確定されたか確かめる］')
            const sent = server.finalizes.length
            await press(checkButtons()[0])
            if (server.finalizes.length > sent) continue
          }
          steps.push('確かめる')
          plan(false)
          const again = within(dialog()!).getByRole('button', { name: check })
          fireEvent.click(again, { detail: 1 })
          if (next() < 0.4) {
            steps.push('続けて押す')
            did.doubled++
            fireEvent.click(again, { detail: 2 })
          }
          await settle()
        }
      }
      server.plans.finalize.length = 0
      if (!shows(doneText(correction))) await recheck(server)
      expect(shows(doneText(correction)), where()).toBe(true)
      expect(versionsAdded(server, correction), where()).toHaveLength(1)
      expect(versionsAdded(server, correction)[0], where()).toMatchObject(content)
      if (correction) expect(server.state.versions[0], where()).toMatchObject({ versionNumber: 1, ...before })
      for (const body of server.finalizes) expect(body, where()).toEqual(server.finalizes[0])
      cleanup()
    }
    // 空振りでないこと：守りたい場面が、どれも1回以上あった
    for (const [what, times] of Object.entries(did)) expect(times, what).toBeGreaterThan(0)
  })
})
