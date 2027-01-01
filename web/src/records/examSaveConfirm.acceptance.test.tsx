// #1138（リスクA）の受入テスト（実装前。テスト担当）：診察の記録の確定へ進む保存を待つ間に書き足した文が、知らせなく消えない。
// 直しの形は、追記の側（#658 の PR #1129。HZ-186、record-addenda.md の AD-11）と同じ：確定へ進む操作を押してから窓が開くまでと、窓を開いている間は書けない。
// 直す前の動き：保存の応答を待つ間も欄を書けて、窓と確定された版には保存した文だけが入り、書き足した文は確定の後の読み直しで消える（visit-flow.md 14.7）。
// 打つ操作は、本物のブラウザと同じく「書けない欄には入らない」ように作る（typeAs）。fireEvent だけだと readOnly の欄にも入ってしまい、消えたかどうかを確かめられない。
// 本物のキー入力とブラウザのフォーカスは、通し試験 web/e2e/exam-save-confirm.e2e.ts が受け持つ。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { choices, resumeName, sides } from './draftMergeKit.test'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー（visit-flow.md 7節・record-corrections.md 7節の形。版の番号と中身を覚える） ----

type Json = Record<string, unknown>
const names = ['subjective', 'objective', 'assessment', 'plan'] as const
type Name = (typeof names)[number]
type Soap = Record<Name, string>
const headings: Record<Name, string> = { subjective: 'S（患者の訴え）', objective: 'O（診察・検査で分かったこと）', assessment: 'A（評価）', plan: 'P（計画）' }

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const nurse = { staffId: 'n-1', displayName: '架空 看子' }
const acceptedAt = '2026-12-12T00:55:00Z' // 09:55（日本時間）
const at = '2026-12-12T01:12:00Z'
const patientOf = (id: string, number: string): PatientDetail =>
  ({ patientId: id, patientNumber: number, name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }) as unknown as PatientDetail
const pulse = { sourceKind: 'preinterview_measurement', sourceId: 'm-pulse', preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, encounterId: 'e-1', sameEncounter: true, standardKind: 'pulse_rate', itemName: '脈拍', value: '72', unit: '/min', measuredAt: at, recordedBy: nurse, quoted: false }
const quotedPulse = { ...pulse, quotationId: 'q-pulse', section: 'objective', position: 1, collectedOn: null, sourceName: null, reportId: null, linkNo: null, preinterviewVersionId: 'pv-1', preinterviewEncounterId: 'e-1', quotedAt: at, sourceState: 'current', blockedCorrection: false, currentSourceId: null }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

type Kind = '下書き' | '訂正の下書き'
type Finalized = { readonly soap: Soap; readonly reason: string; readonly clinicalAt: string; readonly quotations: readonly Json[] }

function serve(kind: Kind) {
  const correction = kind === '訂正の下書き'
  const state = {
    revision: 3,
    soap: { subjective: '前の訴え', objective: '前の所見', assessment: '', plan: '' } as Soap,
    reason: correction ? '前の理由' : '',
    clinicalAt: acceptedAt,
    quotations: [] as Json[],
    finalized: null as Finalized | null,
  }
  const puts: { readonly url: string; readonly body: Json }[] = []
  const finalizes: Json[] = []
  /** 次の要求を止める門。1つの要求が1つを使う。 */
  const gates: Record<'draft' | 'records', Promise<void>[]> = { draft: [], records: [] }
  /** 次の保存の答えを差し替える（書き込まない）。 */
  const answers: (() => Response)[] = []
  const version = (versionNumber: number, content: Soap, extra: Json = {}): Json => ({
    recordId: 'r-1', versionId: `v-${versionNumber}`, versionNumber, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at, ...content, voiding: null, rewriteOf: null, quotations: [], ...extra,
  })
  const firstVersion = version(1, { subjective: '前の訴え', objective: '前の所見', assessment: '', plan: '' })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      const encounter = /^\/api\/encounters\/(e-\d)$/.exec(url)?.[1]
      if (encounter !== undefined)
        return reply({ encounterId: encounter, patientId: encounter === 'e-1' ? 'p-1' : 'p-2', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      if (url === '/api/encounters/e-2/records')
        return reply({ encounterId: 'e-2', patientId: 'p-2', finalizedVersions: [], otherDrafts: [], myDrafts: [{ recordId: 'r-2', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, subjective: '次の患者の文', objective: '', assessment: '', plan: '', quotations: [] }] })
      if (url === '/api/encounters/e-1/records') {
        await gates.records.shift()
        const done = state.finalized
        return reply({
          encounterId: 'e-1',
          patientId: 'p-1',
          otherDrafts: [],
          finalizedVersions: done !== null ? [version(correction ? 2 : 1, done.soap, { clinicalAt: done.clinicalAt, quotations: done.quotations })] : correction ? [firstVersion] : [],
          myDrafts: done !== null ? [] : [{ recordId: 'r-1', versionNumber: correction ? 2 : 1, attemptNumber: 1, revision: state.revision, clinicalAt: state.clinicalAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...state.soap, quotations: state.quotations, baseVersionId: correction ? 'v-1' : null, correctionReason: correction ? state.reason : null, rewriteOf: null }],
        })
      }
      if (url.startsWith('/api/encounters/e-1/preinterviews'))
        return reply({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [{ preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, measuredAt: at, recordedAt: at, recordedBy: nurse, profession: 'nurse', interview: null, withheld: false, voiding: null, measurements: [{ ...pulse, measurementId: 'm-pulse', itemId: 'i-pulse' }] }] })
      if (url.startsWith('/api/records/r-1/quotation-candidates')) return reply({ patientId: 'p-1', preinterviewMeasurements: [pulse], labValues: [], preinterviewTruncated: false, labTruncated: false })
      if (/^\/api\/records\/[^/]+\/draft$/.test(url) && method === 'PUT') {
        puts.push({ url, body })
        await gates.draft.shift()
        const other = answers.shift()
        if (other !== undefined) return other()
        if (state.finalized !== null) return problem(409, 'draft-already-finalized')
        if (body.expectedRevision !== state.revision) return problem(409, 'draft-revision-conflict', { currentRevision: state.revision })
        state.revision++
        state.soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
        state.clinicalAt = String(body.clinicalAt)
        if (correction) state.reason = String(body.correctionReason)
        if (Array.isArray(body.quotations)) state.quotations = body.quotations.length === 0 ? [] : [quotedPulse]
        return reply({ revision: state.revision, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: state.quotations })
      }
      if (url === '/api/records/r-1/finalize') {
        finalizes.push(body)
        if (state.finalized !== null) return problem(409, 'draft-already-finalized')
        if (body.expectedRevision !== state.revision) return problem(409, 'draft-revision-conflict', { currentRevision: state.revision })
        state.finalized = { soap: state.soap, reason: state.reason, clinicalAt: state.clinicalAt, quotations: state.quotations }
        return reply({ recordId: 'r-1', versionId: correction ? 'v-2' : 'v-1', versionNumber: correction ? 2 : 1, finalizedAt: at, encounterStatus: 'examination_finished' })
      }
      return new Response('', { status: 404 })
    }),
  )
  /** 次の要求（draft：下書きの保存、records：受付の記録の読み）を止める。返した関数で放す。 */
  const hold = (what: 'draft' | 'records') => {
    let open: () => void = () => undefined
    gates[what].push(new Promise<void>((resolve) => (open = resolve)))
    return async () => {
      open()
      await settle()
    }
  }
  return { state, puts, finalizes, answers, hold }
}

// ---- 画面の操作 ----

const settle = () =>
  act(async () => {
    for (let i = 0; i < 3; i++) await new Promise((r) => setTimeout(r, 0))
  })
const screenOf = (encounterId: string, patient: PatientDetail) => (
  <ExamScreen key={encounterId} encounterId={encounterId} patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} canReadPreinterview />
)
async function open() {
  const view = render(screenOf('e-1', patientOf('p-1', '12340')))
  await waitFor(() => expect(document.getElementById('soap-objective')).not.toBeNull())
  await settle()
  return view
}
const maybeField = (name: Name) => document.getElementById(`soap-${name}`) as HTMLTextAreaElement | null
function field(name: Name): HTMLTextAreaElement {
  const el = maybeField(name)
  if (el === null) throw new Error(`${headings[name]} の欄がない`)
  return el
}
const reasonField = () => document.getElementById('correction-reason') as HTMLTextAreaElement
/** 4欄と、訂正なら理由の欄。 */
const boxes = (kind: Kind) => [...names.map(field), ...(kind === '訂正の下書き' ? [reasonField()] : [])]
const four = (): Soap => ({ subjective: field('subjective').value, objective: field('objective').value, assessment: field('assessment').value, plan: field('plan').value })

/** 職員が打つ。本物のブラウザと同じく、書けない欄には入らない。入ったかを返す。 */
function typeAs(el: HTMLTextAreaElement | HTMLInputElement | null, value: string): boolean {
  if (el === null || el.readOnly || el.disabled) return false
  fireEvent.change(el, { target: { value } })
  return true
}
const clinicalDay = () => screen.getByLabelText<HTMLInputElement>('診療の日')
const clinicalTime = () => screen.getByLabelText<HTMLInputElement>('時刻')
/** 診療の日時を、日付の欄と時刻の欄に入れる（'2026-12-12T09:50' の形で渡す。空は両方を空にする）。 */
function typeClinical(value: string) {
  const [day = '', time = ''] = value.split('T')
  typeAs(clinicalDay(), day)
  typeAs(clinicalTime(), time)
}
const confirmButton = (kind: Kind) => screen.getByRole<HTMLButtonElement>('button', { name: kind === '下書き' ? '内容を確かめて確定する' : '内容を確かめて訂正を確定する' })
const dialogName = (kind: Kind) => (kind === '下書き' ? '記録を確定する' : '訂正を確定する')
const sendName = (kind: Kind) => (kind === '下書き' ? '確定する' : '訂正を確定する')
const noDialog = () => expect(screen.queryByRole('dialog')).toBeNull()
const press = async (el: HTMLElement) => {
  fireEvent.click(el)
  await settle()
}
/** 確定の窓に出ている4欄と理由（空の欄は「（空）」と出る）。 */
function shownIn(dialog: HTMLElement): { soap: Soap; reason: string | null } {
  const region = within(dialog).getByRole('region', { name: '確定する記録の内容' })
  const text = (name: Name) => {
    const shown = within(region).getByRole('heading', { name: headings[name] }).nextElementSibling?.textContent ?? ''
    return shown === '（空）' ? '' : shown
  }
  const reason = [...region.children].map((child) => /^訂正の理由：(.*)/.exec(child.textContent ?? '')?.[1]).find((found) => found !== undefined) ?? null
  return { soap: { subjective: text('subjective'), objective: text('objective'), assessment: text('assessment'), plan: text('plan') }, reason }
}

const kinds: Kind[] = ['下書き', '訂正の下書き']

describe('#1138 確定へ進む保存を待つ間（HZ-186 の元の記録の側、REQ-320、NFR-022、visit-flow.md 14.7）', () => {
  it.each(kinds)('%s：応答を待つ間は4欄（訂正は理由も）を書けず、打っても入らない。窓に出た文・確定された版・欄の文が同じ', async (kind) => {
    const server = serve(kind)
    await open()
    typeAs(field('objective'), '架空薬 14単位')
    if (kind === '訂正の下書き') typeAs(reasonField(), '架空の理由')
    const release = server.hold('draft')
    await press(confirmButton(kind))
    expect(server.puts).toHaveLength(1)
    noDialog()
    expect(screen.getByText('保存しています…')).toBeTruthy()
    for (const box of boxes(kind)) expect(box.readOnly, box.id).toBe(true)
    for (const box of boxes(kind)) typeAs(box, `${box.value} 24単位に直す`)
    await release()
    const dialog = await screen.findByRole('dialog', { name: dialogName(kind) })
    const expected: Soap = { subjective: '前の訴え', objective: '架空薬 14単位', assessment: '', plan: '' }
    expect(shownIn(dialog)).toEqual({ soap: expected, reason: kind === '下書き' ? null : '架空の理由' })
    expect(four()).toEqual(expected) // 窓に出ていない文が、後ろの欄に残っていない
    for (const box of boxes(kind)) expect(box.readOnly, box.id).toBe(true) // 窓を開いている間も
    await press(within(dialog).getByRole('button', { name: sendName(kind) }))
    expect(server.state.finalized).toMatchObject({ soap: expected, reason: kind === '下書き' ? '' : '架空の理由' })
    expect(server.finalizes.map((f) => [f.patientId, f.encounterId, f.expectedRevision])).toEqual([['p-1', 'e-1', 4]])
  })

  it('自動の保存の途中で続きを書いてから確定へ進む：先の保存と後の保存の両方が終わるまで書けないままで、続きは窓と確定された版に入る', async () => {
    const server = serve('下書き')
    await open()
    typeAs(field('objective'), '架空薬 14単位')
    const releaseFirst = server.hold('draft')
    fireEvent.blur(field('objective')) // 欄を離れたときの自動の保存
    await settle()
    expect(typeAs(field('objective'), '架空薬 14単位。続き')).toBe(true) // 確定へ進む前は書ける
    const releaseSecond = server.hold('draft')
    await press(confirmButton('下書き'))
    expect(typeAs(field('plan'), '待つ間の計画')).toBe(false)
    await releaseFirst()
    expect(server.puts).toHaveLength(2)
    noDialog()
    expect(typeAs(field('plan'), '待つ間の計画')).toBe(false)
    await releaseSecond()
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(shownIn(dialog).soap).toEqual({ subjective: '前の訴え', objective: '架空薬 14単位。続き', assessment: '', plan: '' })
    await press(within(dialog).getByRole('button', { name: '確定する' }))
    expect(server.state.finalized?.soap.objective).toBe('架空薬 14単位。続き')
  })

  it('待つ間は、欄の外から4欄に文を入れる操作（［テンプレート］）と、診療の日時を直す操作もできない', async () => {
    const server = serve('下書き')
    await open()
    typeAs(field('objective'), '架空の所見')
    const release = server.hold('draft')
    await press(confirmButton('下書き'))
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'テンプレート' }).disabled).toBe(true)
    expect(screen.getByRole<HTMLButtonElement>('button', { name: '直す' }).disabled).toBe(true)
    await release()
    await screen.findByRole('dialog', { name: '記録を確定する' })
  })

  it('診療の日時を直した保存を待つ間に、もう一度直そうとしても入らない。窓に出た診療の日時と確定された版が同じ', async () => {
    const server = serve('下書き')
    await open()
    await press(screen.getByRole('button', { name: '直す' }))
    typeClinical('2026-12-12T09:50')
    const release = server.hold('draft')
    await press(confirmButton('下書き'))
    typeClinical('2026-12-12T09:40')
    await release()
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(dialog.textContent).toMatch(/診療の日時 2026\/12\/12 09:50/)
    expect(screen.queryByLabelText('診療の日')).toBeNull() // 保存していない日時が、後ろの欄に残っていない
    await press(within(dialog).getByRole('button', { name: '確定する' }))
    expect(new Date(server.state.finalized!.clinicalAt).getTime()).toBe(new Date('2026-12-12T00:50:00Z').getTime())
  })

  it('待つ間に O欄への引用を足そうとしても、知らせなく消えない（受け付けない・確定された版に入る・確定せずに知らせる、のどれか）', async () => {
    const server = serve('下書き')
    await open()
    await screen.findByRole('button', { name: /^O欄に引用　脈拍/ })
    typeAs(field('objective'), '架空の所見')
    const release = server.hold('draft')
    await press(confirmButton('下書き'))
    const quote = screen.queryByRole('button', { name: /^O欄に引用　脈拍/ })
    if (quote !== null) await press(quote)
    await release()
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    await press(within(dialog).getByRole('button', { name: '確定する' }))
    await settle()
    const asked = server.puts.some((p) => Array.isArray(p.body.quotations) && p.body.quotations.length > 0)
    const outcome = !asked
      ? '受け付けない'
      : server.state.finalized === null
        ? screen.queryAllByText(/この下書きは、別の画面であなたが|確かめている間に/).length > 0 ? '確定せずに知らせた' : '知らせなく止まった'
        : server.state.finalized.quotations.length > 0 ? '確定された版に入った' : '知らせなく消えた'
    expect(['受け付けない', '確定された版に入った', '確定せずに知らせた']).toContain(outcome)
  })

  it('待つ間に［内容を確かめて確定する］を続けて押しても、保存も窓も1つ。［確定する］の二度押しでも確定は1回だけ送る', async () => {
    const server = serve('下書き')
    await open()
    typeAs(field('objective'), '架空の所見')
    const release = server.hold('draft')
    fireEvent.click(confirmButton('下書き'))
    fireEvent.click(confirmButton('下書き'))
    await settle()
    fireEvent.click(confirmButton('下書き'))
    await release()
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    expect(server.puts).toHaveLength(1)
    const send = within(dialog).getByRole('button', { name: '確定する' })
    fireEvent.click(send)
    fireEvent.click(send)
    await settle()
    expect(server.finalizes).toHaveLength(1)
    expect(server.state.finalized?.soap.objective).toBe('架空の所見')
  })

  it('待つ間に別の患者の受付に移ったら、前の患者の確定の窓を開かない。移った先の欄は書ける', async () => {
    const server = serve('下書き')
    const view = await open()
    typeAs(field('objective'), '前の患者の所見')
    const release = server.hold('draft')
    await press(confirmButton('下書き'))
    view.rerender(screenOf('e-2', patientOf('p-2', '12357')))
    await waitFor(() => expect(maybeField('subjective')?.value).toBe('次の患者の文'))
    await release()
    noDialog()
    expect(four()).toEqual({ subjective: '次の患者の文', objective: '', assessment: '', plan: '' })
    for (const box of boxes('下書き')) expect(box.readOnly, box.id).toBe(false)
    expect(server.puts.map((p) => [p.url, p.body.patientId, p.body.encounterId])).toEqual([['/api/records/r-1/draft', 'p-1', 'e-1']])
    expect(server.finalizes).toEqual([])
  })
})

describe('#1138 確定へ進めなかったときと、窓を閉じた後は、また書ける（書けないままにしない）', () => {
  it.each(kinds)('%s：窓を Esc で閉じると、押したボタンにフォーカスが戻り、4欄（訂正は理由も）を書ける。直した文が次の窓と確定された版に入る', async (kind) => {
    const server = serve(kind)
    await open()
    typeAs(field('objective'), '架空薬 14単位')
    const release = server.hold('draft')
    confirmButton(kind).focus()
    await press(confirmButton(kind))
    // 本物のブラウザは、押せなくなったボタンからフォーカスを外す（body に落ちる）。jsdom は外さないので、同じ状態を作る
    if (confirmButton(kind).disabled) act(() => (document.activeElement as HTMLElement).blur())
    await release()
    const first = await screen.findByRole('dialog', { name: dialogName(kind) })
    fireEvent.keyDown(document.activeElement ?? first, { key: 'Escape' })
    await settle()
    noDialog()
    expect(document.activeElement).toBe(confirmButton(kind))
    for (const box of boxes(kind)) expect(box.readOnly, box.id).toBe(false)
    typeAs(field('objective'), '架空薬 24単位')
    await press(confirmButton(kind))
    const second = await screen.findByRole('dialog', { name: dialogName(kind) })
    expect(shownIn(second).soap.objective).toBe('架空薬 24単位')
    await press(within(second).getByRole('button', { name: sendName(kind) }))
    expect(server.state.finalized?.soap.objective).toBe('架空薬 24単位')
  })

  const lost = (): Response => {
    throw new TypeError('network')
  }
  it.each([
    // サーバーが保存し終わっていることがあるものは「できませんでした」と言い切らない（#1521）
    ['500', () => problem(500, 'internal-error'), '保存できたか不明（上の知らせを見てください）'],
    ['応答がない', lost, '保存できたか不明（上の知らせを見てください）'],
    ['403（権限がない）', () => problem(403, 'forbidden'), '保存できませんでした（上の知らせを見てください）'],
    ['400（入力が不正）', () => problem(400, 'validation'), '保存できませんでした（上の知らせを見てください）'],
  ])('保存の失敗（%s）：窓を開かず、入力を残して知らせる。欄はまた書けて、書き足した文は次の窓と確定された版に入る', async (_, answer, band) => {
    const server = serve('下書き')
    await open()
    typeAs(field('objective'), '架空薬 14単位')
    server.answers.push(answer)
    await press(confirmButton('下書き'))
    noDialog()
    expect(screen.getByText(band)).toBeTruthy()
    expect(field('objective').value).toBe('架空薬 14単位')
    for (const box of boxes('下書き')) expect(box.readOnly, box.id).toBe(false)
    typeAs(field('objective'), '架空薬 14単位。続き')
    await press(confirmButton('下書き'))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(shownIn(dialog).soap.objective).toBe('架空薬 14単位。続き')
    await press(within(dialog).getByRole('button', { name: '確定する' }))
    expect(server.state.finalized?.soap.objective).toBe('架空薬 14単位。続き')
  })

  it.each([
    ['今より後', '2099-01-01T09:00', '今より後の日時は入れられません'],
    ['空', '', '診療の日時を正しく入れてください'],
  ])('診療の日時が不正（%s）で保存を送らなかった：窓を開かず、4欄も診療の日時もまた書ける', async (_, value, text) => {
    const server = serve('下書き')
    await open()
    await press(screen.getByRole('button', { name: '直す' }))
    typeClinical(value)
    typeAs(field('objective'), '架空の所見')
    await press(confirmButton('下書き'))
    expect(screen.getByText(text)).toBeTruthy()
    noDialog()
    expect(server.puts).toEqual([])
    for (const box of boxes('下書き')) expect(box.readOnly, box.id).toBe(false)
    expect([clinicalDay().disabled, clinicalTime().disabled]).toEqual([false, false])
    expect(field('objective').value).toBe('架空の所見')
  })

  it('別の画面での保存と衝突した（409）：この画面の文を選ぶと、また書けて、この画面の文が窓と確定された版に入る', async () => {
    const server = serve('下書き')
    await open()
    typeAs(field('objective'), 'この画面の所見')
    server.state.revision = 9
    server.state.soap = { ...server.state.soap, objective: '別の画面の所見' }
    await press(confirmButton('下書き'))
    noDialog()
    await screen.findByRole('button', { name: resumeName })
    await press(sides(choices()[0]!).mine)
    await press(screen.getByRole('button', { name: resumeName }))
    expect(four().objective).toBe('この画面の所見')
    for (const box of boxes('下書き')) expect(box.readOnly, box.id).toBe(false)
    await press(confirmButton('下書き'))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(shownIn(dialog).soap.objective).toBe('この画面の所見')
    await press(within(dialog).getByRole('button', { name: '確定する' }))
    expect(server.state.finalized?.soap.objective).toBe('この画面の所見')
  })

  it('確定へ進まない保存（［下書きを保存する］）を待つ間は今までどおり書けて、続きは「保存していない変更」として残る', async () => {
    const server = serve('下書き')
    await open()
    typeAs(field('objective'), '保存する文')
    const release = server.hold('draft')
    await press(screen.getByRole('button', { name: '下書きを保存する' }))
    expect(typeAs(field('objective'), '保存する文と続き')).toBe(true)
    await release()
    expect(field('objective').value).toBe('保存する文と続き')
    expect(screen.getByText('保存していない変更があります')).toBeTruthy()
  })
})

describe('#1138 確定できた後、記録を読み直す間', () => {
  it.each(kinds)('%s：読み直しの応答が遅れている間に欄へ打っても入らない（入ると、読み直しで知らせなく消える）', async (kind) => {
    const server = serve(kind)
    await open()
    typeAs(field('objective'), '確定する所見')
    await press(confirmButton(kind))
    const release = server.hold('records')
    await press(within(await screen.findByRole('dialog', { name: dialogName(kind) })).getByRole('button', { name: sendName(kind) }))
    expect(server.state.finalized?.soap.objective).toBe('確定する所見')
    noDialog()
    // 欄を出したままなら書けない形、出さないなら欄がない、のどちらでもよい
    const accepted = names.filter((name) => typeAs(maybeField(name), '確定の後に書き足した文'))
    expect(accepted).toEqual([])
    await release()
    expect(screen.getByRole('heading', { name: /^記録1/ }).textContent).toContain(kind === '下書き' ? '第1版' : '第2版')
  })
})

describe('#1138 操作の順番を変えても成り立つこと（design-and-verification.md 3.5）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }

  it.each([
    ['下書き', 1138],
    ['下書き', 11380],
    ['訂正の下書き', 11381],
  ] as const)('%s（種 %i）：打つ・保存・確定へ進む・応答の遅れと失敗・窓を閉じる・確定を並べても、欄に入った文は消えず、窓に出た文・確定された版と同じ', async (kind, seed) => {
    const next = random(seed)
    let finalizedRounds = 0
    let typedWhileWaiting = 0
    for (let round = 0; round < 10; round++) {
      const server = serve(kind)
      await open()
      const steps: string[] = []
      const releases: (() => Promise<void>)[] = []
      /** 欄が受け付けた文（職員が「書けた」と思っている文）。 */
      const written: Soap = four()
      let waiting = false
      let count = 0
      const where = () => `種 ${seed}、${round + 1}回目、操作：${steps.join(' → ')}`
      const type = () => {
        const name = names[Math.floor(next() * names.length)]
        const value = `架空の文${++count}`
        const accepted = typeAs(maybeField(name), value)
        if (accepted) written[name] = value
        if (waiting) typedWhileWaiting++
        steps.push(`打つ(${name}${accepted ? '' : '：入らない'})`)
      }
      if (kind === '訂正の下書き') typeAs(reasonField(), '架空の理由')
      for (let step = 0; step < 24 && server.state.finalized === null; step++) {
        const dialog = screen.queryByRole('dialog')
        const dice = next()
        if (dialog !== null && dice < 0.35) {
          steps.push('確定する（読み直しを待つ間に打つ）')
          const release = server.hold('records')
          await press(within(dialog).getByRole('button', { name: sendName(kind) }))
          type()
          await release()
          break
        }
        if (dialog !== null && dice < 0.7) {
          steps.push('窓を閉じる')
          await press(within(dialog).getByRole('button', { name: 'やめる' }))
        } else if (dice < 0.4) type()
        else if (dice < 0.5) {
          steps.push('欄を離れる')
          fireEvent.blur(field('objective'))
        } else if (dice < 0.62) {
          steps.push('次の保存を遅らせる')
          releases.push(server.hold('draft'))
        } else if (dice < 0.66) {
          steps.push('次の保存を失敗させる')
          server.answers.push(() => problem(500, 'internal-error'))
        } else if (dice < 0.85) {
          steps.push('確定へ進む')
          if (!confirmButton(kind).disabled) {
            waiting = true
            fireEvent.click(confirmButton(kind))
          }
        } else {
          steps.push('応答を放す')
          await releases.shift()?.()
        }
        await settle()
        const opened = screen.queryByRole('dialog')
        if (opened !== null || screen.queryByText('保存しています…') === null) waiting = false
        expect(four(), where()).toEqual(written)
        if (opened !== null) {
          expect(shownIn(opened).soap, where()).toEqual(written)
          expect(server.state.soap, where()).toEqual(written)
        }
      }
      if (server.state.finalized !== null) {
        finalizedRounds++
        expect(server.state.finalized.soap, where()).toEqual(written)
        expect(server.finalizes, where()).toHaveLength(1)
      }
      for (const release of releases) await release()
      cleanup()
    }
    // 空振りでないこと：確定まで進んだ回と、確定へ進む保存を待つ間に打った操作がある
    expect(finalizedRounds).toBeGreaterThan(0)
    expect(typedWhileWaiting).toBeGreaterThan(0)
  })
})
