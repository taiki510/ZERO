// #1508（リスクA）の受入テスト（実装前。テスト担当）：診察の記録の、保存・確定の失敗の文、引用の断り、衝突の見比べ（受入条件2〜9）。
// 見せ方は #821 の画面の設計のコメントの6節の表。文は表の原文で照らし、置き場・部品・class は決めない。
// 「診療の日時」の欄の形とラベルは #777 が同時に変えているので、欄は操作しない。日時の違いは、別の画面の保存（サーバー側の下書き）で作る。
// 検査の取消・作成（受入条件1）は labOrders/labOutcomeUnknown.acceptance.test.tsx。架空の患者・架空の値だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー（visit-flow.md 7節・record-corrections.md 7節・record-quotations.md 7節の形。下書きの番号と中身を覚える） ----

type Json = Record<string, unknown>
const names = ['subjective', 'objective', 'assessment', 'plan'] as const
type Name = (typeof names)[number]
type Soap = Record<Name, string>
type Draft = { recordId: string; versionNumber: number; revision: number; clinicalAt: string; soap: Soap; reason: string; quotations: Json[] }

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const nurse = { staffId: 'n-1', displayName: '架空 看子' }
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail
const acceptedAt = '2026-12-12T00:55:00Z' // 09:55（日本時間）
const at = '2026-12-12T01:12:00Z' // 10:12
const blank: Soap = { subjective: '', objective: '', assessment: '', plan: '' }
const before: Soap = { ...blank, subjective: '前の訴え', assessment: '前の評価' }

const kinds: Record<string, [string, string, string, string]> = {
  'm-pulse': ['脈拍', '72', '/min', 'pulse_rate'],
  'm-pulse-2': ['脈拍', '76', '/min', 'pulse_rate'],
  'm-weight': ['体重', '64.2', 'kg', 'body_weight'],
  'm-weight-2': ['体重', '63.8', 'kg', 'body_weight'],
  'm-high': ['血圧（上）', '138', 'mm[Hg]', 'systolic_bp'],
  'm-low': ['血圧（下）', '82', 'mm[Hg]', 'diastolic_bp'],
}
const measurement = (id: string, over: Json = {}): Json => {
  const [itemName, value, unit, standardKind] = kinds[id]
  return { sourceKind: 'preinterview_measurement', sourceId: id, preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: id.endsWith('-2') ? 2 : 1, encounterId: 'e-1', sameEncounter: true, standardKind, itemName, value, unit, measuredAt: at, recordedBy: nurse, quoted: false, ...over }
}
const quotation = (id: string, over: Json = {}): Json => ({
  ...measurement(id), quotationId: `q-${id}`, section: 'objective', position: 1, collectedOn: null, sourceName: null, reportId: null, linkNo: null, preinterviewVersionId: 'pv-1', preinterviewEncounterId: 'e-1',
  quotedAt: at, sourceState: 'current', blockedCorrection: false, currentSourceId: null, ...over,
})
const lab: Json = {
  quotationId: 'q-lab', section: 'objective', position: 1, sourceKind: 'lab_result', sourceId: 'l-1', itemName: 'HbA1c（NGSP）', value: '7.40', unit: '%', measuredAt: null, collectedOn: '2026-11-14', recordedBy: null,
  sourceName: '架空検査センター', reportId: 'rep-1', linkNo: 1, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: at, sourceState: 'current',
  blockedCorrection: false, currentSourceId: null,
}

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string | null, extra: Json = {}) => reply({ type: type === null ? 'about:blank' : `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const fail500 = () => problem(500, 'internal-error')
const fail429 = () => problem(429, 'too-many-requests')
const forbidden = () => problem(403, 'forbidden')
const lost = (): Response => {
  throw new TypeError('network')
}
const notCurrent = () => problem(409, 'quotation-source-not-current', { items: [{ position: 1, state: 'superseded' }] })

/** 1つの書き込みへの特別な答え（届いた順に使う。undefined はふつうの答え）。wrote なら、サーバーでは終わってから answer を返す。wait は、答えを止める。 */
type Special = { readonly wrote?: boolean; readonly answer?: () => Response; readonly wait?: Promise<void> }
type Options = { draft?: Partial<Draft> | null; correction?: boolean; quotations?: Json[]; candidates?: string[] }

function serve({ draft, correction = false, quotations = [], candidates = ['m-weight'] }: Options = {}) {
  const state: { draft: Draft | null; finalized: Json[] } = {
    draft: draft === null ? null : { recordId: 'r-1', versionNumber: correction ? 2 : 1, revision: 3, clinicalAt: acceptedAt, soap: before, reason: correction ? '前の理由' : '', quotations, ...draft },
    finalized: correction ? [version('v-1', 1, { ...before }, [])] : [],
  }
  const puts: Json[] = []
  const creates: Json[] = []
  const finalizes: Json[] = []
  /** 予診の取消などで、今の値でなくなった出所。 */
  const withdrawn = new Set<string>()
  const plans: { put: (Special | undefined)[]; create: (Special | undefined)[]; finalize: (Special | undefined)[] } = { put: [], create: [], finalize: [] }

  const put = (body: Json): Response => {
    const d = state.draft
    if (d === null) return problem(409, 'draft-not-found')
    if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision })
    // 今の値でない出所は、足すときだけ断る（既に引用してあるものは見ない）。何も書かず、当たった一覧の位置と状態を返す（record-quotations.md 6.2）
    const items = ((body.quotations ?? []) as { sourceId: string }[]).flatMap((s, i) => (withdrawn.has(s.sourceId) && !d.quotations.some((q) => q.sourceId === s.sourceId) ? [{ position: i + 1, state: 'withdrawn' }] : []))
    if (items.length > 0) return problem(409, 'quotation-source-not-current', { items })
    d.revision++
    d.clinicalAt = String(body.clinicalAt)
    d.soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
    if (d.versionNumber > 1) d.reason = String(body.correctionReason)
    if (body.quotations !== undefined)
      d.quotations = (body.quotations as { sourceId: string }[]).map((s, i) => ({ ...(d.quotations.find((q) => q.sourceId === s.sourceId) ?? (s.sourceId === 'l-1' ? lab : quotation(s.sourceId))), position: i + 1 }))
    return reply({ revision: d.revision, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: d.quotations })
  }
  const create = (): Response => {
    state.draft ??= { recordId: 'r-new', versionNumber: 1, revision: 1, clinicalAt: acceptedAt, soap: blank, reason: '', quotations: [] }
    return reply({ recordId: state.draft.recordId, revision: state.draft.revision }, 201)
  }
  const finalize = (body: Json): Response => {
    const d = state.draft
    if (d !== null) {
      if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision })
      state.finalized = [version(`v-${d.versionNumber}`, d.versionNumber, d.soap, d.quotations)]
      state.draft = null
    }
    return reply({ versionId: state.finalized[0].versionId, versionNumber: state.finalized[0].versionNumber, finalizedAt: at, encounterStatus: 'examination_finished' })
  }
  const write = async (what: keyof typeof plans, work: () => Response): Promise<Response> => {
    const special = plans[what].shift()
    await special?.wait
    if (special?.answer === undefined) return work()
    if (special.wrote === true) work()
    return special.answer()
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      if (url === '/api/encounters/e-1') return reply({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: state.draft === null && state.finalized.length > 0 ? 'examination_finished' : 'in_examination' })
      if (url === '/api/encounters/e-1/records' && method === 'POST') {
        creates.push(body)
        return write('create', create)
      }
      if (url === '/api/encounters/e-1/records') {
        const d = state.draft
        return reply({
          encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], finalizedVersions: state.finalized,
          myDrafts: d === null ? [] : [{ recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: 1, revision: d.revision, clinicalAt: d.clinicalAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...d.soap, quotations: d.quotations, baseVersionId: d.versionNumber > 1 ? 'v-1' : null, correctionReason: d.versionNumber > 1 ? d.reason : null, rewriteOf: null }],
        })
      }
      if (url.startsWith('/api/encounters/e-1/preinterviews'))
        return reply({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [{ preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, measuredAt: at, recordedAt: at, recordedBy: nurse, profession: 'nurse', interview: null, withheld: false, voiding: null, measurements: candidates.map((id) => ({ ...measurement(id), measurementId: id, itemId: `i-${id}` })) }] })
      if (/^\/api\/records\/[^/]+\/quotation-candidates/.test(url)) return reply({ patientId: 'p-1', preinterviewMeasurements: candidates.map((id) => measurement(id)), labValues: [], preinterviewTruncated: false, labTruncated: false })
      if (/^\/api\/records\/[^/]+\/draft$/.test(url) && method === 'PUT') {
        puts.push(body)
        return write('put', () => put(body))
      }
      if (/^\/api\/records\/[^/]+\/finalize$/.test(url)) {
        finalizes.push(body)
        return write('finalize', () => finalize(body))
      }
      return new Response('', { status: 404 })
    }),
  )
  /** 別の画面（同じ医師）が、この下書きを保存した。 */
  const otherScreen = (over: Partial<Pick<Draft, 'clinicalAt' | 'soap' | 'reason' | 'quotations'>>) => {
    state.draft = { ...state.draft!, ...over, revision: state.draft!.revision + 1 }
  }
  /** 次の保存を止める。返した関数で放す。 */
  const hold = (what: keyof typeof plans, answer?: () => Response) => {
    let release: () => void = () => undefined
    plans[what].push({ answer, wait: new Promise<void>((r) => (release = r)) })
    return async () => {
      release()
      await settle()
    }
  }
  return { state, puts, creates, finalizes, withdrawn, plans, otherScreen, hold }
}
function version(versionId: string, versionNumber: number, soap: Soap, quotations: Json[]): Json {
  return { recordId: 'r-1', versionId, versionNumber, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at, ...soap, voiding: null, rewriteOf: null, quotations, addenda: [] }
}

// ---- 画面の操作 ----

const settle = () => act(async () => void (await new Promise((r) => setTimeout(r, 20))))
async function open(options: Options = {}) {
  const server = serve(options)
  const onForbidden = vi.fn()
  const onDirtyChange = vi.fn()
  const view = render(
    <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden }}>
      <ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={onDirtyChange} registerFlush={() => undefined} canReadPreinterview />
    </PatientsEnvContext>,
  )
  await waitFor(() => expect(document.getElementById('soap-objective')).not.toBeNull())
  await settle()
  return { server, onForbidden, onDirtyChange, view }
}
function field(name: Name): HTMLTextAreaElement {
  const el = document.getElementById(`soap-${name}`)
  if (!(el instanceof HTMLTextAreaElement)) throw new Error(`${name} の欄がない`)
  return el
}
const four = (): Soap => ({ subjective: field('subjective').value, objective: field('objective').value, assessment: field('assessment').value, plan: field('plan').value })
function type(name: Name, value: string) {
  if (field(name).readOnly) throw new Error(`${name} の欄に書けない`)
  fireEvent.change(field(name), { target: { value } })
}
const press = async (el: HTMLElement) => {
  fireEvent.click(el)
  await settle()
}
const button = (name: string | RegExp) => screen.getByRole<HTMLButtonElement>('button', { name })
const pressSave = () => press(button('下書きを保存する'))
const toConfirm = /^内容を確かめて(訂正を)?確定する$/
const dialog = () => screen.queryByRole('dialog', { name: /^(記録|訂正)を確定する$/ })
async function openConfirm(): Promise<HTMLElement> {
  await press(button(toConfirm))
  return screen.findByRole('dialog', { name: /^(記録|訂正)を確定する$/ })
}
const sendFinalize = async () => press(within(dialog()!).getByRole('button', { name: /^(訂正を)?確定する$/ }))
const text = (el: Element = document.body) => (el.textContent ?? '').replace(/\s+/g, ' ')
/** 知らせの文が画面の中に1つ以上あるか（窓の中を含む。目に見えない読み上げだけの文は数えない）。 */
const shows = (part: string | RegExp) => [...document.querySelectorAll('.notice, [data-kind]')].some((n) => (typeof part === 'string' ? text(n).includes(part) : part.test(text(n))))
const notOnBody = () => expect(document.activeElement === null || document.activeElement === document.body, 'フォーカスが body に落ちた').toBe(false)

// ---- 受入条件2 ----

const cannotTellSaved = '保存できたか確かめられませんでした。入力は残っています。もう一度［下書きを保存する］を押してください。'
const tooMany = '保存できませんでした。入力は残っています。少し待ってから、もう一度［下書きを保存する］を押してください。'
const saveFailures = [
  ['500（internal-error）', fail500, cannotTellSaved],
  ['502', () => problem(502, null), cannotTellSaved],
  ['503（commit-outcome-unknown）', () => problem(503, 'commit-outcome-unknown'), cannotTellSaved],
  ['504', () => problem(504, null), cannotTellSaved],
  ['429（too-many-requests）', fail429, tooMany],
] as const
const written: Soap = { ...before, subjective: '架空の訴え', plan: '架空の方針' }

describe('#1508 受入条件2：記録の保存が 5xx・429 のとき、入力が残ることと次の操作が分かる', () => {
  it.each(saveFailures)('下書きの保存が %s：決めた文が出て、4欄は残って書け、保存していない入力として数える。文のとおり押し直すと保存でき、知らせが消える', async (_, answer, notice) => {
    const { server, onDirtyChange } = await open()
    type('subjective', written.subjective)
    type('plan', written.plan)
    server.plans.put.push({ answer })
    await pressSave()
    expect(shows(notice)).toBe(true)
    expect(text(), '入力の誤りではないので、入力を直すように言わない').not.toContain('入力を確かめて')
    expect(four()).toEqual(written)
    for (const name of names) expect(field(name).readOnly).toBe(false)
    expect(onDirtyChange).toHaveBeenLastCalledWith(true)
    await pressSave()
    expect(server.state.draft!.soap).toEqual(written)
    expect(server.state.draft!.revision).toBe(4)
    expect(shows(notice)).toBe(false)
  })

  it.each([saveFailures[0], saveFailures[4]])('最初の保存（記録を作る）が %s：同じ文が出て、入力は残る。押し直しは同じ requestId で作る（二重に作らない）', async (_, answer, notice) => {
    const { server } = await open({ draft: null })
    type('subjective', '初めての訴え')
    server.plans.create.push({ answer })
    await pressSave()
    expect(shows(notice)).toBe(true)
    expect(field('subjective').value).toBe('初めての訴え')
    expect(server.puts).toHaveLength(0)
    await pressSave()
    expect(server.creates).toHaveLength(2)
    expect(server.creates[1]).toEqual(server.creates[0])
    expect(server.state.draft!.soap.subjective).toBe('初めての訴え')
    expect(shows(notice)).toBe(false)
  })

  it.each([saveFailures[0], saveFailures[4]])('訂正の下書きの保存が %s：同じ文が出て、4欄が残る', async (_, answer, notice) => {
    const { server } = await open({ correction: true })
    type('subjective', '直した訴え')
    server.plans.put.push({ answer })
    await pressSave()
    expect(shows(notice)).toBe(true)
    expect(four()).toEqual({ ...before, subjective: '直した訴え' })
    expect(server.state.draft!.reason).toBe('前の理由')
  })

  it.each([saveFailures[0], saveFailures[4]])('確定へ進む前の保存が %s：確定の窓を開かず、確定も送らず、同じ文を出す', async (_, answer, notice) => {
    const { server } = await open()
    type('subjective', written.subjective)
    server.plans.put.push({ answer })
    await press(button(toConfirm))
    expect(dialog()).toBeNull()
    expect(shows(notice)).toBe(true)
    expect(server.finalizes).toHaveLength(0)
    expect(field('subjective').readOnly).toBe(false)
  })

  it('サーバーでは保存が終わってから 500 を返した：「保存できませんでした」と言い切らず、文のとおり押し直しても入力を失わない', async () => {
    const { server } = await open()
    type('subjective', written.subjective)
    server.plans.put.push({ wrote: true, answer: fail500 })
    await pressSave()
    expect(shows(cannotTellSaved)).toBe(true)
    expect(shows('保存できませんでした。')).toBe(false)
    expect(server.state.draft!.soap.subjective).toBe(written.subjective)
    await pressSave()
    expect(server.state.draft!.soap.subjective).toBe(written.subjective)
    expect([text(), ...[...document.querySelectorAll('textarea')].map((t) => t.value)].join('\n')).toContain(written.subjective)
  })

  it('保存が 403（権限がない）：「保存できたか確かめられませんでした」とも「少し待ってから」とも書かず、セッションを問い直し、入力は残る（今も通る。5xx・429 と混ぜないことの確かめ）', async () => {
    const { server, onForbidden } = await open()
    type('subjective', written.subjective)
    server.plans.put.push({ answer: forbidden })
    await pressSave()
    expect(text()).not.toContain('確かめられませんでした')
    expect(text()).not.toContain('少し待ってから')
    expect(onForbidden).toHaveBeenCalledTimes(1)
    expect(field('subjective').value).toBe(written.subjective)
  })
})

// ---- 受入条件3 ----

const finalizeForbidden = '記録は確定していません。この操作をする権限がありません。'

describe('#1508 受入条件3：記録の確定が 403', () => {
  /** ［確定されたか確かめる］で、もう一度送る（窓が閉じていれば、面の同じ名前のボタンが窓を開き、窓の中のボタンが送る。どちらの作りでもよい）。 */
  async function recheck(sent: readonly Json[]) {
    const before = sent.length
    for (let i = 0; i < 2 && sent.length === before; i++) await press(within(dialog() ?? document.body).getByRole('button', { name: '確定されたか確かめる' }))
    expect(sent).toHaveLength(before + 1)
  }

  it.each([['記録', false], ['訂正', true]] as const)('%sの確定が 403：セッションを問い直し（ロックならロック画面へ。UI-6-6）、確定していないことと権限がないことを出す。窓は閉じ、入力は残って書ける', async (_, correction) => {
    const { server, onForbidden } = await open({ correction })
    type('subjective', written.subjective)
    await openConfirm()
    server.plans.finalize.push({ answer: forbidden })
    await sendFinalize()
    expect(onForbidden).toHaveBeenCalledTimes(1)
    expect(shows(finalizeForbidden)).toBe(true)
    expect(dialog()).toBeNull()
    expect(field('subjective').value).toBe(written.subjective)
    expect(field('subjective').readOnly).toBe(false)
    expect(server.finalizes).toHaveLength(1)
    expect(server.state.draft).not.toBeNull()
    expect(text()).not.toContain('確定できたかどうか')
  })

  it.each([['応答がない', lost], ['503（commit-outcome-unknown）', () => problem(503, 'commit-outcome-unknown')]] as const)('確定の結果が %s で分からないあとの［確定されたか確かめる］が 403：最初の確定は終わっていることがあるので、「確定していません」と言い切らず、4欄は読むだけのまま、確かめる操作を残す（今も通る。上の文を出しすぎないことの確かめ）', async (_, first) => {
    const { server, onForbidden } = await open()
    await openConfirm()
    server.plans.finalize.push({ wrote: true, answer: first }, { answer: forbidden })
    await sendFinalize()
    await recheck(server.finalizes)
    expect(onForbidden).toHaveBeenCalledTimes(1)
    expect(text()).not.toContain('確定していません')
    expect(text()).not.toContain('確定できませんでした')
    for (const name of names) expect(field(name).readOnly).toBe(true)
    // 権限が戻った後に確かめ直すと、同じ requestId で送り、確定の結果が出る（二重に確定しない）
    await recheck(server.finalizes)
    expect(new Set(server.finalizes.map((f) => f.requestId)).size).toBe(1)
    expect(await screen.findAllByText(/確定しました（10:12）/)).not.toHaveLength(0)
  })
})

// ---- 受入条件4 ----

describe('#1508 受入条件4：引用元を読めず確定できない（503）', () => {
  it('窓の文に「検査結果の引用を外せば確定できます。」が出て、そのとおり［やめる］→［外す］→ 確定できる。4欄は残る', async () => {
    const { server } = await open({ quotations: [lab] })
    type('objective', '架空の所見')
    const window = await openConfirm()
    server.plans.finalize.push({ answer: () => problem(503, 'quotation-source-unreadable') })
    await sendFinalize()
    expect(text(window)).toContain('検査結果を読めないため、引用した値が今の値かを確かめられませんでした')
    expect(text(window)).toContain('検査結果の引用を外せば確定できます。')
    expect(server.state.draft).not.toBeNull()
    await press(within(window).getByRole('button', { name: 'やめる' }))
    await press(button(/^外す　HbA1c/))
    expect(server.state.draft!.quotations).toEqual([])
    expect(field('objective').value).toBe('架空の所見')
    await openConfirm()
    await sendFinalize()
    expect(server.state.finalized[0]).toMatchObject({ objective: '架空の所見', quotations: [] })
  })
})

// ---- 受入条件5 ----

const quoteWeight = /^O欄に引用　体重/
const notQuoted = '引用できませんでした：体重 64.2 kg'
const refusals = [
  ['409（引用の前に予診が訂正された）', notCurrent],
  ['409（開いている患者の値でない）', () => problem(409, 'quotation-source-not-of-patient', { positions: [1] })],
  ['403（その種類を引用する権限がない）', forbidden],
  ['503（検査結果を読めない）', () => problem(503, 'quotation-source-unreadable')],
  ['400（引用の一覧が正しくない）', () => problem(400, 'quotation-too-many')],
] as const
/** 前の保存の失敗で「保存していない引用」に残った体重の引用がある状態にする。 */
async function withUnsentQuote() {
  const opened = await open()
  opened.server.plans.put.push({ answer: fail500 })
  await press(await screen.findByRole('button', { name: quoteWeight }))
  expect(text()).toContain('保存していない引用')
  opened.server.puts.length = 0
  return opened
}

describe('#1508 受入条件5：引用が断られた回は、確定の窓を開かない', () => {
  it.each(refusals)('確定へ進む保存で、残っていた引用が %s で断られた：4欄は保存されるが窓は開かず、引用が入っていないことを出す。読んでもう一度押すと、引用のない内容で窓が開く', async (_, refuse) => {
    const { server } = await withUnsentQuote()
    type('objective', '架空の所見')
    server.plans.put.push({ answer: refuse })
    await press(button(toConfirm))
    expect(dialog()).toBeNull()
    expect(server.finalizes).toHaveLength(0)
    expect(shows('引用できませんでした')).toBe(true)
    expect(server.state.draft).toMatchObject({ quotations: [], soap: { objective: '架空の所見' } })
    expect(field('objective').readOnly).toBe(false)
    notOnBody()
    const window = await openConfirm()
    expect(text(window)).toContain('架空の所見')
    expect(text(window)).not.toContain('体重 64.2')
  })

  it('引用の保存を待つ間に［内容を確かめて確定する］を押し、その引用が断られた：窓を開かず、引用が入っていないことを出す', async () => {
    const { server } = await open()
    const release = server.hold('put', notCurrent)
    await press(await screen.findByRole('button', { name: quoteWeight }))
    await press(button(toConfirm))
    await release()
    await settle()
    expect(dialog()).toBeNull()
    expect(shows(notQuoted)).toBe(true)
    expect(server.finalizes).toHaveLength(0)
  })

  it('引用が断られなければ、確定へ進む保存で引用も保存し、引用の入った窓が開く（今も通る。止めすぎないことの確かめ）', async () => {
    const { server } = await withUnsentQuote()
    const window = await openConfirm()
    expect(server.state.draft!.quotations).toHaveLength(1)
    expect(text(window)).toContain('体重 64.2 kg')
  })
})

describe('#1508 受入条件5：引用が入っていない知らせは、送り直しが失敗しても消えない', () => {
  const resendFails = async (answer: () => Response) => {
    const { server } = await open()
    type('objective', '架空の所見')
    server.plans.put.push({ answer: notCurrent }, { answer })
    await press(await screen.findByRole('button', { name: quoteWeight }))
    expect(server.puts).toHaveLength(2)
    expect(shows(notQuoted)).toBe(true)
    expect(text()).not.toContain('ほかの入力は保存しました')
    expect(text()).not.toContain('保存していない引用')
    expect(field('objective').value).toBe('架空の所見')
    await pressSave()
    expect(server.puts).toHaveLength(3)
    expect(server.puts[2].quotations ?? []).toEqual([])
    expect(server.state.draft).toMatchObject({ quotations: [], soap: { objective: '架空の所見' } })
  }
  const kept = '引用が入っていないことが残り、「ほかの入力は保存しました」とは書かない。引用は待ちに戻らず、次の保存でも送らない。4欄は残る'
  it.each([
    ['応答がない', lost],
    ['403', forbidden],
  ] as const)(`引用が断られ、引用を除いた送り直しが %s：${kept}`, (_, answer) => resendFails(answer))
  it.each([
    ['500', fail500],
    ['429', fail429],
  ] as const)(`引用が断られ、引用を除いた送り直しが %s：${kept}（今も通る）`, (_, answer) => resendFails(answer))

  it('確定へ進む保存で引用が断られ、送り直しも失敗した：窓を開かず、引用が入っていないことと保存の失敗の両方が残る', async () => {
    const { server } = await withUnsentQuote()
    server.plans.put.push({ answer: notCurrent }, { answer: fail500 })
    await press(button(toConfirm))
    expect(dialog()).toBeNull()
    expect(shows(notQuoted)).toBe(true)
    expect(shows(cannotTellSaved)).toBe(true)
  })

  it('引用が断られ、送り直しが衝突した（別の画面が保存していた）：衝突を見比べている間も、［この画面の入力で保存する］の後も、引用が入っていないことが残る', async () => {
    const { server } = await open()
    type('objective', '架空の所見')
    const release = server.hold('put', notCurrent)
    await press(await screen.findByRole('button', { name: quoteWeight }))
    server.otherScreen({ soap: { ...before, subjective: '別の画面の訴え' } })
    await release()
    expect(button('この画面の入力で保存する')).toBeTruthy()
    expect(shows(notQuoted)).toBe(true)
    await press(button('この画面の入力で保存する'))
    expect(shows(notQuoted)).toBe(true)
    expect(field('objective').value).toBe('架空の所見')
  })
})

// ---- 受入条件6 ----

describe('#1508 受入条件6：続けて引用し直したとき、O の文を確かめる知らせが件ごとに残る', () => {
  const two = [quotation('m-weight', { sourceState: 'superseded', currentSourceId: 'm-weight-2' }), quotation('m-pulse', { position: 2, sourceState: 'superseded', currentSourceId: 'm-pulse-2' })]
  const requote = (what: string) => press(button(new RegExp(`^今の値で引用し直す　${what}`)))
  const check = 'O欄の文に前の値を書いていないか確かめてください'

  it('2件を続けて引用し直した：1件目（体重 63.8）と2件目（脈拍 76）の両方が、O の文を確かめる知らせに残る', async () => {
    const { server } = await open({ quotations: two, candidates: ['m-weight-2', 'm-pulse-2'] })
    type('objective', '体重 64.2 kg、脈拍 72')
    await requote('体重')
    expect(shows(/体重 63\.8/)).toBe(true)
    await requote('脈拍')
    expect(server.state.draft!.quotations.map((q) => q.sourceId).sort()).toEqual(['m-pulse-2', 'm-weight-2'])
    expect(shows(/体重 63\.8/)).toBe(true)
    expect(shows(/脈拍 76/)).toBe(true)
    expect(shows(check)).toBe(true)
  })

  it('1件目は引用し直せ、2件目は断られた：1件目の O の文を確かめる知らせも、2件目が入っていない知らせも出ている', async () => {
    const { server } = await open({ quotations: two, candidates: ['m-weight-2', 'm-pulse-2'] })
    await requote('体重')
    server.plans.put.push({ answer: () => problem(409, 'quotation-source-not-current', { items: [{ position: 2, state: 'superseded' }] }) })
    await requote('脈拍')
    expect(shows(/引用できませんでした：脈拍 76/)).toBe(true)
    expect(shows(/体重 63\.8/)).toBe(true)
    expect(shows(check)).toBe(true)
  })
})

// ---- 受入条件7 ----

/** 別の画面が保存した中身と、この画面の中身の違うところ。 */
type Differ = { clinicalAt?: string; reason?: string; quotations?: Json[] }
const mineS = 'この画面の訴え'
const theirS = '別の画面の訴え'
async function conflict(options: Options, differ: Differ) {
  const opened = await open(options)
  opened.server.otherScreen({ soap: { ...before, subjective: theirS }, ...differ })
  type('subjective', mineS)
  await pressSave()
  expect(opened.server.puts).toHaveLength(1)
  return { ...opened, view: conflictView() }
}
/** 見比べの範囲：［この画面の入力で保存する］から上へたどり、両方の画面の S を含む最も内側の要素（置き場や class は決めない）。 */
function conflictView(): HTMLElement {
  let el: HTMLElement | null = button('この画面の入力で保存する')
  while (el !== null && !(text(el).includes(mineS) && text(el).includes(theirS))) el = el.parentElement
  if (el === null) throw new Error('見比べに両方の画面の内容が出ていない')
  return el
}
const onlyQuotes = '（文はありません。引用した値だけです）'
const rowWords = ['診療の日時', '訂正の理由', '引用'] as const

describe('#1508 受入条件7：記録の衝突の見比べに、診療の日時・訂正の理由・引用のうち違うものの行が出る', () => {
  const later = '2026-12-12T01:20:00Z' // 10:20（日本時間）

  it('診療の日時だけが違う：両方の日時が出て、訂正の理由・引用の行は出ない。［この画面の入力で保存する］の後に保存されるのは、この画面の入力として見せた日時', async () => {
    const { server, view } = await conflict({}, { clinicalAt: later })
    expect(text(view)).toContain('診療の日時')
    expect(text(view)).toContain('09:55')
    expect(text(view)).toContain('10:20')
    expect(text(view)).not.toContain('訂正の理由')
    expect(text(view)).not.toContain('引用')
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap.subjective).toBe(mineS)
    expect(Date.parse(server.state.draft!.clinicalAt)).toBe(Date.parse(acceptedAt))
  })

  it('訂正の理由だけが違う：両方の理由が出て、ほかの行は出ない。［この画面の入力で保存する］の後に保存されるのは、この画面の理由', async () => {
    const { server, view } = await conflict({ correction: true }, { reason: '別の画面で直した理由' })
    expect(text(view)).toContain('訂正の理由')
    expect(text(view)).toContain('前の理由')
    expect(text(view)).toContain('別の画面で直した理由')
    expect(text(view)).not.toContain('診療の日時')
    expect(text(view)).not.toContain('引用')
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.reason).toBe('前の理由')
  })

  it('引用だけが違う：両方の引用の値が出て、ほかの行は出ない。［この画面の入力で保存する］の後に保存されるのは、この画面の引用', async () => {
    const { server, view } = await conflict({ quotations: [quotation('m-weight')] }, { quotations: [quotation('m-pulse')] })
    expect(text(view)).toContain('体重 64.2')
    expect(text(view)).toContain('脈拍 72')
    expect(text(view)).not.toContain('診療の日時')
    expect(text(view)).not.toContain('訂正の理由')
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.quotations.map((q) => q.sourceId)).toEqual(['m-weight'])
  })

  it('別の画面で引用を外していた：引用の行が出て、この画面にだけ引用があることが分かる', async () => {
    const { view } = await conflict({ quotations: [quotation('m-weight')] }, { quotations: [] })
    expect(text(view)).toContain('引用')
    expect(text(view)).toContain('体重 64.2')
  })

  it('3つとも違う：3つの行が全部出る。［保存されている内容に切り替える］と、別の画面の内容（日時・理由・引用を含む）がそのまま残る', async () => {
    const { server, view } = await conflict({ correction: true, quotations: [quotation('m-weight')] }, { clinicalAt: later, reason: '別の画面で直した理由', quotations: [quotation('m-pulse')] })
    for (const word of rowWords) expect(text(view)).toContain(word)
    for (const value of ['09:55', '10:20', '前の理由', '別の画面で直した理由', '体重 64.2', '脈拍 72']) expect(text(view)).toContain(value)
    await press(button('保存されている内容に切り替える'))
    await press(button('入力を捨てて切り替える'))
    expect(field('subjective').value).toBe(theirS)
    await pressSave()
    expect(server.state.draft).toMatchObject({ soap: { subjective: theirS }, clinicalAt: later, reason: '別の画面で直した理由', quotations: [{ sourceId: 'm-pulse' }] })
  })

  it('どれも同じ（4欄だけ違う）：3つの行は出ない（今も通る）', async () => {
    const { view } = await conflict({ correction: true, quotations: [quotation('m-weight')] }, {})
    // 引用だけで文のない O の「（文はありません。引用した値だけです）」（受入条件9）は、引用の行ではないので除いて見る
    for (const word of rowWords) expect(text(view).replaceAll(onlyQuotes, '')).not.toContain(word)
  })
})

describe('#1508 受入条件7：この画面で入れて、まだ保存していない理由・引用も、衝突の見比べに「この画面の入力」として出て、見せたとおりに保存される', () => {
  /** O に文を入れておく（引用だけの O の書き方（受入条件9）が、引用の行の照らしに混ざらないように）。 */
  const withText = { soap: { ...before, objective: '架空の所見' } }
  const theirs: Soap = { ...withText.soap, subjective: theirS }
  const sourcesOf = (quotations: readonly Json[]) => quotations.map((q) => q.sourceId).sort()
  async function saveMine(server: ReturnType<typeof serve>) {
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap).toEqual({ ...theirs, subjective: mineS })
  }

  it.each([
    ['別の画面は理由を変えていない', undefined, '前の理由'],
    ['別の画面も理由を変えていた', '別の画面で直した理由', '別の画面で直した理由'],
  ] as const)('訂正の理由を書き換えて衝突した（%s）：書き換えた理由と、保存されている理由の両方が出て、書き換えた理由が保存される', async (_, reason, stored) => {
    const { server } = await open({ correction: true, draft: withText })
    server.otherScreen({ soap: theirs, ...(reason === undefined ? {} : { reason }) })
    type('subjective', mineS)
    fireEvent.change(document.getElementById('correction-reason')!, { target: { value: 'この画面で書き換えた理由' } })
    await pressSave()
    const view = conflictView()
    expect(text(view)).toContain('訂正の理由')
    expect(text(view)).toContain('この画面で書き換えた理由')
    expect(text(view)).toContain(stored)
    await saveMine(server)
    expect(server.state.draft!.reason).toBe('この画面で書き換えた理由')
  })

  it.each([
    ['ほかに引用はない', [], [], ['m-weight']],
    ['前からの引用を、別の画面が外していた', ['m-pulse'], [], ['m-pulse', 'm-weight']],
    ['別の画面が、別の引用を足していた', [], ['m-pulse'], ['m-weight']],
  ] as const)('引用を足す保存が衝突した（%s）：足した引用が見比べに出て、この画面の引用がそのまま保存される', async (_, base, stored, mine) => {
    const { server } = await open({ draft: withText, quotations: base.map((id) => quotation(id)) })
    server.otherScreen({ soap: theirs, quotations: stored.map((id) => quotation(id)) })
    type('subjective', mineS)
    await press(await screen.findByRole('button', { name: quoteWeight }))
    expect(server.puts).toHaveLength(1)
    const view = conflictView()
    expect(text(view)).toContain('引用')
    expect(text(view)).toContain('体重 64.2')
    // 脈拍は、どの場合も片方の画面にだけある。あれば、それも出る
    if (base.length + stored.length > 0) expect(text(view)).toContain('脈拍 72')
    await saveMine(server)
    expect(sourcesOf(server.state.draft!.quotations)).toEqual(mine)
    expect(text()).not.toContain('保存していない引用')
  })

  it.each([
    ['別の画面は引用を変えていない', ['m-weight']],
    ['別の画面が、別の引用を足していた', ['m-weight', 'm-pulse']],
  ] as const)('引用を［外す］保存が衝突した（%s）：引用の行が出て、外した引用は保存されている側にだけ出る。この画面の入力で保存すると、外れている', async (_, stored) => {
    const { server } = await open({ draft: withText, quotations: [quotation('m-weight')] })
    server.otherScreen({ soap: theirs, quotations: stored.map((id) => quotation(id)) })
    type('subjective', mineS)
    await press(button(/^外す　体重/))
    expect(server.puts).toHaveLength(1)
    const view = conflictView()
    expect(text(view)).toContain('引用')
    expect(count(text(view), '体重 64.2'), '外した引用が、この画面の入力にも出ている').toBe(1)
    await saveMine(server)
    expect(server.state.draft!.quotations).toEqual([])
  })
})

describe('#1508 受入条件7・5：［この画面の入力で保存する］の後、この画面の引用がサーバーに断られた（別の画面が外した引用の出所が、取消されていた）', () => {
  /** 体重の出所が取消され、別の画面はその引用を外して保存した。この画面には、まだ体重の引用がある。 */
  async function withdrawnElsewhere(base: readonly string[], stored: readonly string[]) {
    const { server } = await open({ quotations: base.map((id) => quotation(id)) })
    server.withdrawn.add('m-weight')
    server.otherScreen({ soap: { ...before, subjective: theirS }, quotations: stored.map((id) => quotation(id)) })
    type('subjective', mineS)
    type('objective', '架空の所見')
    await pressSave()
    expect(text(conflictView())).toContain('体重 64.2')
    return server
  }
  const saved: Soap = { ...before, subjective: mineS, objective: '架空の所見' }

  it.each([
    ['引用はそれだけ', ['m-weight'], [], []],
    ['断られない引用もある', ['m-weight', 'm-pulse'], ['m-pulse'], ['m-pulse']],
    ['断られない引用もあり、別の画面は両方を外していた', ['m-weight', 'm-pulse'], [], ['m-pulse']],
  ] as const)('%s：4欄は保存され、断られた引用だけが入らず、「引用できませんでした：…」が出る。次の保存は、断られた引用を送らずに通る', async (_, base, stored, left) => {
    const server = await withdrawnElsewhere(base, stored)
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap).toEqual(saved)
    expect(server.state.draft!.quotations.map((q) => q.sourceId)).toEqual(left)
    expect(shows(notQuoted)).toBe(true)
    expect(shows(/引用できませんでした：[^。]*脈拍/), '断られていない引用を、入っていないと書かない').toBe(false)
    expect(text()).not.toContain('保存していない引用')
    const sent = server.puts.length
    type('plan', '架空の方針')
    await pressSave()
    expect(server.puts).toHaveLength(sent + 1)
    expect(JSON.stringify(server.puts[sent])).not.toContain('m-weight')
    expect(server.state.draft!.soap).toEqual({ ...saved, plan: '架空の方針' })
  })

  it('［この画面の入力で保存する］の後、応答を待たずに［内容を確かめて確定する］を押した：4欄は保存されるが窓は開かず、引用が入っていないことを出す', async () => {
    const server = await withdrawnElsewhere(['m-weight'], [])
    fireEvent.click(button('この画面の入力で保存する'))
    await press(button(toConfirm))
    await settle()
    expect(dialog()).toBeNull()
    expect(server.finalizes).toHaveLength(0)
    expect(shows(notQuoted)).toBe(true)
    expect(server.state.draft).toMatchObject({ quotations: [], soap: saved })
  })
})

// ---- 受入条件7（PR #1528 のレビューで足した試験。上の試験は変えていない） ----

describe('#1508 受入条件7：この画面で診療の日時を書き換えて衝突した（欄は #777 の「診療の日」と「時刻」）', () => {
  it.each([
    ['別の画面は日時を変えていない', undefined, '09:55'],
    ['別の画面も日時を変えていた', '2026-12-12T01:20:00Z', '10:20'],
  ] as const)('%s：書き換えた日時と、保存されている日時の両方が見比べに出て、［この画面の入力で保存する］で書き換えた日時が保存される', async (_, clinicalAt, stored) => {
    const { server } = await open()
    server.otherScreen({ soap: { ...before, subjective: theirS }, ...(clinicalAt === undefined ? {} : { clinicalAt }) })
    type('subjective', mineS)
    await press(button('直す'))
    fireEvent.change(screen.getByLabelText('診療の日'), { target: { value: '2026/12/11' } })
    fireEvent.change(screen.getByLabelText('時刻'), { target: { value: '10:05' } })
    await pressSave()
    const view = conflictView()
    expect(text(view)).toContain('診療の日時')
    expect(text(view)).toMatch(/2026\/12\/11[^/]*10:05/)
    expect(text(view)).toMatch(new RegExp(`2026/12/12[^/]*${stored}`))
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap.subjective).toBe(mineS)
    expect(Date.parse(server.state.draft!.clinicalAt)).toBe(Date.parse('2026-12-11T01:05:00Z'))
  })
})

describe('#1508 受入条件7：日時・訂正の理由・引用の3つを、この画面で変えて衝突した', () => {
  it('3つとも見比べに出て、［この画面の入力で保存する］で、3つとも見せたとおりに保存される', async () => {
    const { server } = await open({ correction: true, quotations: [quotation('m-pulse')], candidates: ['m-weight', 'm-pulse'] })
    server.otherScreen({ soap: { ...before, subjective: theirS }, clinicalAt: '2026-12-12T01:20:00Z', reason: '別の画面で直した理由', quotations: [] })
    type('subjective', mineS)
    fireEvent.change(document.getElementById('correction-reason')!, { target: { value: 'この画面で書き換えた理由' } })
    await press(button('直す'))
    fireEvent.change(screen.getByLabelText('時刻'), { target: { value: '10:05' } })
    await press(await screen.findByRole('button', { name: quoteWeight }))
    const view = conflictView()
    for (const value of ['10:05', '10:20', 'この画面で書き換えた理由', '別の画面で直した理由', '脈拍 72', '体重 64.2']) expect(text(view)).toContain(value)
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft).toMatchObject({ reason: 'この画面で書き換えた理由', soap: { subjective: mineS } })
    expect(Date.parse(server.state.draft!.clinicalAt)).toBe(Date.parse('2026-12-12T01:05:00Z'))
    expect(server.state.draft!.quotations.map((q) => q.sourceId).sort()).toEqual(['m-pulse', 'm-weight'])
  })
})

describe('#1508 受入条件7：衝突が続けて2回起きても、見比べに「この画面の入力」として出した引用が、そのまま保存される', () => {
  const sent = (put: Json) => ((put.quotations ?? []) as { sourceId: string }[]).map((q) => q.sourceId)
  /** 1回目の見比べで［この画面の入力で保存する］を選んだ後、その保存が届く前に、別の画面がもう一度保存していた。 */
  async function chooseMineTwice(server: ReturnType<typeof serve>, shown: string) {
    expect(text(conflictView())).toContain(shown)
    server.otherScreen({ soap: { ...before, subjective: theirS, plan: '別の画面の計画' } })
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(text(conflictView()), '2回目の見比べにも、この画面の引用が出る').toContain(shown)
    await press(button('この画面の入力で保存する'))
    await pressSave()
    expect(server.state.draft!.soap.subjective).toBe(mineS)
    for (const put of server.puts) expect(new Set(sent(put)).size, '同じ引用を2つ送らない').toBe(sent(put).length)
    expect(text()).not.toContain('引用できませんでした')
    expect(text()).not.toContain('保存していない引用')
    return server.state.draft!.quotations.map((q) => q.sourceId).sort()
  }

  it.each([
    ['体重', ['m-weight'], [], '体重 64.2'],
    ['血圧（上と下の1組）', ['m-high', 'm-low'], [], '血圧 138/82'],
    ['体重。別の画面は、代わりに脈拍を引用していた', ['m-weight'], ['m-pulse'], '体重 64.2'],
  ] as const)('保存してあった引用（%s）を、別の画面が外していた', async (_, base, stored, shown) => {
    const { server } = await open({ quotations: base.map((id) => quotation(id)) })
    server.otherScreen({ soap: { ...before, subjective: theirS }, quotations: stored.map((id) => quotation(id)) })
    type('subjective', mineS)
    await pressSave()
    expect(await chooseMineTwice(server, shown)).toEqual([...base])
  })

  it('まだ保存していない引用（体重）を足す保存が衝突した', async () => {
    const { server } = await open()
    server.otherScreen({ soap: { ...before, subjective: theirS } })
    type('subjective', mineS)
    await press(await screen.findByRole('button', { name: quoteWeight }))
    expect(await chooseMineTwice(server, '体重 64.2')).toEqual(['m-weight'])
  })
})

// ---- 受入条件8 ----

describe('#1508 受入条件8：［入力を捨てて切り替える］の後の続けての押しを受けない（UI-5-6）', () => {
  /** 本物のブラウザの Enter：フォーカスのある要素が、ボタンなら押し、書ける複数行の欄なら改行を入れる（keydown を止められたら何もしない）。 */
  async function pressEnter() {
    const el = document.activeElement
    if (!(el instanceof HTMLElement)) return
    if (fireEvent.keyDown(el, { key: 'Enter', code: 'Enter' })) {
      if (el instanceof HTMLButtonElement && !el.disabled) fireEvent.click(el)
      if (el instanceof HTMLTextAreaElement && !el.readOnly) fireEvent.change(el, { target: { value: `${el.value.slice(0, el.selectionStart)}\n${el.value.slice(el.selectionStart)}` } })
    }
    fireEvent.keyUp(el, { key: 'Enter', code: 'Enter' })
    await settle()
  }
  const wait = (ms: number) => act(async () => void (await new Promise((r) => setTimeout(r, ms))))
  async function switched() {
    const opened = await conflict({}, {})
    await press(button('保存されている内容に切り替える'))
    act(() => button('入力を捨てて切り替える').focus())
    await pressEnter()
    expect(field('subjective').value).toBe(theirS)
    return opened
  }

  it.each([0, 150, 400])('Enter で切り替え、%d ミリ秒後にもう一度 Enter：S にも、ほかの欄にも空の行が入らず、改行の入った保存も送らない。フォーカスは body に落ちない', async (ms) => {
    const { server } = await switched()
    await wait(ms)
    await pressEnter()
    expect(four()).toEqual({ ...before, subjective: theirS })
    notOnBody()
    await wait(1100)
    for (const body of server.puts) expect(names.some((n) => String(body[n]).includes('\n'))).toBe(false)
    expect(server.state.draft!.soap).toEqual({ ...before, subjective: theirS })
  })

  it('間を置いた後（1.5秒）の Enter は、S に普通に改行が入る（今も通る。止めすぎないことの確かめ）', async () => {
    await switched()
    await wait(1500)
    act(() => field('subjective').focus())
    await pressEnter()
    expect(field('subjective').value.replace('\n', '')).toBe(theirS)
    expect(field('subjective').value).toContain('\n')
  })
})

// ---- 受入条件9 ----

const empty = '（空）'
const count = (whole: string, part: string) => whole.split(part).length - 1

describe('#1508 受入条件9：引用だけで文のない O の書き方', () => {
  it.each([['文なし', ''], ['空白と改行だけ', ' \n ']])('確定の窓：O が%sで引用がある → 「（文はありません。引用した値だけです）」。「（空）」は、引用もない P だけに出る', async (_, objective) => {
    await open({ draft: { soap: { ...before, objective } }, quotations: [quotation('m-weight')] })
    const window = await openConfirm()
    expect(count(text(window), onlyQuotes)).toBe(1)
    expect(text(window)).toContain('体重 64.2 kg')
    expect(count(text(window), empty)).toBe(1)
  })

  it('確定した記録：O に文がなく引用がある → 「（文はありません。引用した値だけです）」。「（空）」は、引用もない P だけに出る', async () => {
    await open({ quotations: [quotation('m-weight')] })
    await openConfirm()
    await sendFinalize()
    await screen.findAllByText(/確定しました（10:12）/)
    await waitFor(() => expect(text()).toContain('体重 64.2 kg'))
    expect(text()).toContain(onlyQuotes)
    expect(count(text(), empty)).toBe(1)
  })

  it('確定した記録：O に文も引用もない → 「（空）」のまま（今も通る。引用がないのに「引用した値だけです」と出さないことの確かめ）', async () => {
    await open()
    await openConfirm()
    await sendFinalize()
    await screen.findAllByText(/確定しました（10:12）/)
    expect(text()).not.toContain(onlyQuotes)
    expect(count(text(), empty)).toBe(2) // O と P
  })

  it('衝突の見比べ：引用のある側の O だけに「（文はありません。引用した値だけです）」が出て、引用のない側の O は「（空）」', async () => {
    const { view } = await conflict({ quotations: [quotation('m-weight')] }, { quotations: [] })
    expect(count(text(view), onlyQuotes)).toBe(1)
    expect(count(text(view), empty)).toBe(3) // 引用のない側の O と、両方の P
  })

  it('確定の窓：O に文も引用もない → 「（空）」のまま。O に文があれば、どちらも出ない（今も通る）', async () => {
    const first = await open()
    const window = await openConfirm()
    expect(text(window)).not.toContain(onlyQuotes)
    expect(count(text(window), empty)).toBe(2) // O と P
    first.view.unmount()
    await open({ draft: { soap: { ...before, objective: '架空の所見' } }, quotations: [quotation('m-weight')] })
    const second = await openConfirm()
    expect(text(second)).not.toContain(onlyQuotes)
    expect(count(text(second), empty)).toBe(1)
  })
})
