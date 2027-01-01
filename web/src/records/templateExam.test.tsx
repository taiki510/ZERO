// テンプレートを診察画面で呼び出して入れる画面の試験（#547。docs/specs/record-templates.md 14節と 15節の RT-09・RT-11、14.12 の TV-2・TV-4・TV-5・TV-8）。
// 偽の API の形は 7.2節と visit-flow.md 7節。架空の患者・文だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { choices, resumeName, sides } from './draftMergeKit.test'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-12T01:03:00Z'
const patientOf = (id: string, number: string): PatientDetail =>
  ({ patientId: id, patientNumber: number, name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }) as unknown as PatientDetail

const items = [
  { section: 'subjective', kind: 'choice', body: null, label: '喫煙', selection: 'single', choices: ['なし', 'あり'], unit: null, decimalPlaces: null },
  { section: 'subjective', kind: 'number', body: null, label: '歩数', selection: null, choices: [], unit: '{steps}/d', decimalPlaces: 0 },
  { section: 'objective', kind: 'text', body: '胸部：ラ音なし（架空）', label: null, selection: null, choices: [], unit: null, decimalPlaces: null },
]
const summary = { templateId: 't-1', scope: 'own', target: 'physician_soap', name: '定期受診（架空）', displayOrder: 1, active: true, revision: 1 }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
type Soap = { subjective: string; objective: string; assessment: string; plan: string }
const before: Soap = { subjective: '今の訴え', objective: '今の所見', assessment: '', plan: '' }

type Server = {
  soap?: Soap
  /** 中身の読み（なければすぐ返す）。 */
  detail?: () => Promise<Response>
  saves?: (() => Response)[]
  finalize?: () => Promise<Response>
  /** 2回目以降の記録の読み。 */
  reread?: () => Promise<Response>
}

function serve(server: Server = {}) {
  let soap = server.soap ?? before
  let revision = 3
  let recordReads = 0
  const saves: Json[] = []
  const calls: string[] = []
  const records = (patientId: string, encounterId: string, recordId: string, content: Soap) =>
    reply({ encounterId, patientId, finalizedVersions: [], otherDrafts: [], myDrafts: [{ recordId, versionNumber: 1, attemptNumber: 1, revision, clinicalAt: '2026-12-12T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...content, quotations: [] }] })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push(`${method} ${url}`)
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      const encounter = /^\/api\/encounters\/(e-\d)$/.exec(url)?.[1]
      if (encounter !== undefined)
        return reply({ encounterId: encounter, patientId: encounter === 'e-1' ? 'p-1' : 'p-2', serviceDate: '2026-12-12', acceptedAt: '2026-12-12T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      if (url === '/api/encounters/e-1/records') {
        recordReads++
        if (recordReads > 1 && server.reread !== undefined) return server.reread()
        return records('p-1', 'e-1', recordReads > 1 ? 'r-9' : 'r-1', recordReads > 1 ? { subjective: '別の下書き', objective: '', assessment: '', plan: '' } : soap)
      }
      if (url === '/api/encounters/e-2/records') return records('p-2', 'e-2', 'r-2', { subjective: '次の患者の文', objective: '', assessment: '', plan: '' })
      if (url === '/api/record-templates?target=physician_soap') return reply({ templates: [summary] })
      if (url === '/api/record-templates?target=preinterview_interview') return reply({ templates: [{ ...summary, templateId: 't-9', target: 'preinterview_interview', name: '予診の型（架空）' }] })
      if (url === '/api/record-templates/t-1') return server.detail?.() ?? reply({ ...summary, items })
      if (/^\/api\/records\/r-\d\/draft$/.test(url) && method === 'PUT') {
        saves.push(body)
        const next = server.saves?.shift()
        if (next !== undefined) return next()
        revision++
        soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
        return reply({ revision, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
      }
      if (url === '/api/records/r-1/finalize') return server.finalize?.() ?? reply({}, 500)
      return new Response('', { status: 404 })
    }),
  )
  return { saves, calls }
}

const screenOf = (encounterId: string, patient: PatientDetail) => (
  <ExamScreen key={encounterId} encounterId={encounterId} patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />
)
async function open() {
  const view = render(screenOf('e-1', patientOf('p-1', '12340')))
  await screen.findByRole('textbox', { name: /^S（患者の訴え）/ })
  return view
}
const field = (letter: 'S' | 'O' | 'A' | 'P') => screen.getByRole<HTMLTextAreaElement>('textbox', { name: new RegExp(`^${letter}（`) })
const four = () => ({ subjective: field('S').value, objective: field('O').value, assessment: field('A').value, plan: field('P').value })
const templateButton = () => screen.getByRole<HTMLButtonElement>('button', { name: 'テンプレート' })
const undoButton = () => screen.queryByRole<HTMLButtonElement>('button', { name: '入れる前に戻す' })

async function openDialog() {
  fireEvent.click(templateButton())
  const dialog = await screen.findByRole('dialog', { name: 'テンプレートを記録に入れる' })
  return within(dialog)
}
async function pick() {
  const dialog = await openDialog()
  fireEvent.click(await dialog.findByRole('option', { name: /定期受診（架空）/ }))
  await dialog.findByRole('radio', { name: 'なし' })
  return dialog
}
type Dialog = Awaited<ReturnType<typeof pick>>
const insertButton = (dialog: Dialog) => dialog.getByRole<HTMLButtonElement>('button', { name: '記録に入れる' })
const steps = (dialog: Dialog) => dialog.getByRole('textbox', { name: '歩数' })
async function answerS(dialog: Dialog) {
  fireEvent.click(dialog.getByRole('radio', { name: 'なし' }))
  fireEvent.change(steps(dialog), { target: { value: '6000' } })
}
async function insert() {
  const dialog = await pick()
  await answerS(dialog)
  fireEvent.click(insertButton(dialog))
  await act(async () => new Promise((r) => window.setTimeout(r, 0)))
}
const inserted: Soap = { ...before, subjective: '今の訴え\n喫煙：なし\n歩数：6000 歩/日' }
const notOnBody = async () => {
  await act(async () => new Promise((r) => window.setTimeout(r, 0)))
  expect(document.activeElement).not.toBe(document.body)
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-304・#547：テンプレートを記録に入れる', () => {
  it('RT-09・TV-2：呼び出しただけでは何も送らず、何も答えなければ入れられない。S だけ答えて入れると O は1文字も変わらず、保存の本文は手で打ったときと同じ項目だけ', async () => {
    const { saves, calls } = serve()
    await open()
    expect(screen.queryByRole('dialog')).toBeNull()
    const dialog = await pick()
    expect(insertButton(dialog).disabled).toBe(true)
    expect(dialog.getByText('入れられない理由：答えた項目がありません。')).toBeTruthy()
    expect(dialog.getByRole<HTMLInputElement>('checkbox', { name: 'この文を入れる' }).checked).toBe(false)
    await answerS(dialog)
    expect(dialog.getByRole('region', { name: '記録に入る文' }).textContent).toContain('入らない項目（1件）O：文「胸部：ラ音なし（架空…」')
    expect(saves).toHaveLength(0)
    fireEvent.click(insertButton(dialog))
    await waitFor(() => expect(document.activeElement).toBe(field('S')))
    expect(four()).toEqual(inserted)
    expect(screen.getByText('＋2行')).toBeTruthy()
    expect(screen.getByText('テンプレートの文を S に足しました。まだ確定していません。')).toBeTruthy()
    fireEvent.blur(field('S'))
    await waitFor(() => expect(saves).toHaveLength(1))
    expect(saves[0]).toEqual({ patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1, expectedRevision: 3, clinicalAt: '2026-12-12T00:55:00Z', ...inserted })
    expect(calls.filter((c) => c.includes('finalize'))).toEqual([])
  })

  it('#993 の TV-17：診察の窓の候補は、医師の記録のテンプレートだけ（予診用は出ない）', async () => {
    serve()
    await open()
    const dialog = await openDialog()
    await dialog.findByRole('option', { name: /定期受診（架空）/ })
    expect(dialog.queryByRole('option', { name: /予診の型（架空）/ })).toBeNull()
    expect(dialog.getAllByRole('option')).toHaveLength(1)
  })

  it('TV-2：決まった文は、チェックを入れたものだけが入る', async () => {
    serve()
    await open()
    const dialog = await pick()
    fireEvent.click(dialog.getByRole('checkbox', { name: 'この文を入れる' }))
    fireEvent.click(insertButton(dialog))
    await waitFor(() => expect(field('O').value).toBe('今の所見\n胸部：ラ音なし（架空）'))
    expect(field('S').value).toBe(before.subjective)
  })

  it('TV-8：数値の誤りがあれば、どの欄にも入らず、誤りを出して最初の誤りの欄にフォーカスを移し、答えは残る', async () => {
    serve()
    await open()
    const dialog = await pick()
    fireEvent.click(dialog.getByRole('radio', { name: 'なし' }))
    fireEvent.click(dialog.getByRole('checkbox', { name: 'この文を入れる' }))
    for (const bad of ['６０００', '1234567', '6.5', '-1', '1e3']) {
      fireEvent.change(steps(dialog), { target: { value: bad } })
      fireEvent.click(insertButton(dialog))
      expect(dialog.getByText(/^歩数は/), bad).toBeTruthy()
      expect(document.activeElement).toBe(steps(dialog))
      expect(four()).toEqual(before)
    }
    expect(dialog.getByRole<HTMLInputElement>('radio', { name: 'なし' }).checked).toBe(true)
  })

  it('TV-4(1)：戻すと4欄が直前の文になり、保存の前でも後でも、次の保存は入れる前の4欄を送る。手で打つと戻すは消える', async () => {
    const { saves } = serve()
    await open()
    await insert()
    fireEvent.click(undoButton()!)
    await notOnBody()
    expect(four()).toEqual(before)
    expect(screen.queryByText('＋2行')).toBeNull()

    await insert()
    fireEvent.blur(field('S'))
    await waitFor(() => expect(saves.at(-1)).toMatchObject(inserted))
    fireEvent.click(undoButton()!)
    await notOnBody()
    expect(four()).toEqual(before)
    fireEvent.blur(field('S'))
    await waitFor(() => expect(saves.at(-1)).toMatchObject(before))

    await insert()
    fireEvent.change(field('A'), { target: { value: '書き足し' } })
    expect(undoButton()).toBeNull()
    expect(field('S').value).toBe(inserted.subjective)
  })

  it('TV-4(2)：確定の結果が分からない間は、戻すもテンプレートも押せず、4欄は入れた後のまま（HZ-104）', async () => {
    serve({ finalize: () => Promise.reject(new TypeError('network')) })
    await open()
    await insert()
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    const confirm = within(await screen.findByRole('dialog', { name: '記録を確定する' }))
    fireEvent.click(confirm.getByRole('button', { name: '確定する' }))
    await confirm.findByRole('button', { name: '確定されたか確かめる' })
    fireEvent.click(confirm.getByRole('button', { name: 'やめる' }))
    expect(undoButton()!.disabled).toBe(true)
    expect(templateButton().disabled).toBe(true)
    fireEvent.click(undoButton()!)
    expect(four()).toEqual(inserted)
  })

  it('TV-4(3)・#1598：保存が重なって欄を選ぶ間は、［入れる前に戻す］も［テンプレート］もなく、選んだ後も、入れる前の文に戻す道は出ない', async () => {
    serve({ saves: [() => problem(409, 'draft-revision-conflict')], reread: async () => reply({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: [], otherDrafts: [], myDrafts: [{ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 9, clinicalAt: '2026-12-12T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...before, subjective: '別の画面の訴え', quotations: [] }] }) })
    await open()
    await insert()
    fireEvent.blur(field('S'))
    await screen.findByRole('button', { name: resumeName })
    expect(undoButton()).toBeNull()
    expect(screen.queryByRole('button', { name: 'テンプレート' })).toBeNull()
    expect(screen.getByText(/歩数：6000 歩\/日/)).toBeTruthy()
    // 解き終えると、戻すは消える。
    for (const label of choices()) fireEvent.click(sides(label).mine)
    fireEvent.click(screen.getByRole('button', { name: resumeName }))
    expect(undoButton()).toBeNull()
    expect(field('S').value).toBe(inserted.subjective)
  })

  it('TV-4：確定できて、読み直しの応答が遅れている間は、戻すが消え、テンプレートは押せず、4欄は確定した文のまま（HZ-104）', async () => {
    serve({
      finalize: async () => reply({ versionId: 'v-1', versionNumber: 1,finalizedAt: at, encounterStatus: 'examination_finished' }),
      reread: () => new Promise<Response>(() => undefined),
    })
    await open()
    await insert()
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    fireEvent.click(within(await screen.findByRole('dialog', { name: '記録を確定する' })).getByRole('button', { name: '確定する' }))
    await screen.findByText(/^確定しました/)
    expect(undoButton()).toBeNull()
    expect(templateButton().disabled).toBe(true)
    expect(four()).toEqual(inserted)
  })

  it('TV-5(1)・RT-11：答えの段の応答が遅れている間に画面を替えると、次の患者の画面には窓も文も出ない', async () => {
    let release: (r: Response) => void = () => undefined
    const { saves } = serve({ detail: () => new Promise<Response>((r) => { release = r }) })
    const view = await open()
    const dialog = await openDialog()
    fireEvent.click(await dialog.findByRole('option', { name: /定期受診（架空）/ }))
    view.rerender(screenOf('e-2', patientOf('p-2', '12350')))
    await waitFor(() => expect(screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S（/ }).value).toBe('次の患者の文'))
    await act(async () => release(reply({ ...summary, items })))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(field('S').value).toBe('次の患者の文')
    expect(saves).toHaveLength(0)
  })

  for (const type of ['draft-already-finalized', 'draft-discarded', 'record-voided']) {
    it(`TV-5(2)・RT-11：答えている間に下書きが替わる（${type}）と、理由を出して入れられず、替わった先の4欄は変わらない`, async () => {
      serve({ saves: [() => problem(409, type)] })
      await open()
      fireEvent.change(field('A'), { target: { value: '保存していない評価' } })
      const dialog = await pick()
      await answerS(dialog)
      fireEvent.blur(field('A'))
      await dialog.findByText(/入れる先の下書きは、別の画面で確定・破棄・取消されています。/)
      await waitFor(() => expect(field('S').value).toBe('別の下書き'))
      expect(insertButton(dialog).disabled).toBe(true)
      fireEvent.keyDown(steps(dialog), { key: 'Enter' })
      expect(four()).toEqual({ subjective: '別の下書き', objective: '', assessment: '', plan: '' })
    })
  }

  it('答えがあるまま Esc・［別のテンプレートを選ぶ］を押すと確かめる。戻ると答えが残り、捨てると残らない', async () => {
    serve()
    await open()
    const dialog = await pick()
    await answerS(dialog)
    fireEvent.keyDown(steps(dialog), { key: 'Escape' })
    expect(dialog.getByText(/答えた内容があります。記録には入っていません。捨てて閉じますか/)).toBeTruthy()
    fireEvent.click(dialog.getByRole('button', { name: '答えに戻る' }))
    expect(steps(dialog)).toHaveProperty('value', '6000')
    fireEvent.click(dialog.getByRole('button', { name: '別のテンプレートを選ぶ' }))
    fireEvent.click(dialog.getByRole('button', { name: '答えを捨てて選び直す' }))
    fireEvent.click(await dialog.findByRole('option', { name: /定期受診（架空）/ }))
    await dialog.findByRole('radio', { name: 'なし' })
    expect(steps(dialog)).toHaveProperty('value', '')
    fireEvent.click(dialog.getByRole('button', { name: 'やめる' }))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(four()).toEqual(before)
  })
})
