// 予診の聞き取りでテンプレートを呼び出す画面の試験（#993。docs/specs/record-templates.md 14.12 の TV-9〜TV-12・TV-16）。偽の API と架空の文だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { parsePatientId } from '../patients/patientId'
import { PreinterviewPanel } from './PreinterviewPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const patientOf = (id: string): PatientDetail =>
  ({ patientId: id, patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }) as unknown as PatientDetail

const items = [
  { section: 'interview', kind: 'choice', body: null, label: '口渇', selection: 'single', choices: ['なし', 'あり'], unit: null, decimalPlaces: null },
  { section: 'interview', kind: 'number', body: null, label: '歩数', selection: null, choices: [], unit: '{steps}/d', decimalPlaces: 0 },
  { section: 'interview', kind: 'text', body: '足の状態を聞いた（架空）', label: null, selection: null, choices: [], unit: null, decimalPlaces: null },
]
const summary = { templateId: 't-1', scope: 'own', target: 'preinterview_interview', name: '予診の型（架空）', displayOrder: 1, active: true, revision: 1 }
const measurementItem = { itemId: 'i-pulse', standardKind: 'pulse_rate', name: '脈拍', unit: '/min', decimalPlaces: 0, rangeLow: null, rangeHigh: null }

function serve(options: { detail?: () => Promise<Response>; post?: () => Promise<Response> } = {}) {
  const posts: Json[] = []
  const calls: string[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push(`${method} ${url}`)
      if (url.startsWith('/api/measurement-items')) return reply({ items: [measurementItem] })
      if (url === '/api/record-templates?target=preinterview_interview') return reply({ templates: [summary] })
      if (url === '/api/record-templates?target=physician_soap') return reply({ templates: [{ ...summary, templateId: 't-9', target: 'physician_soap', name: '診察の型（架空）' }] })
      if (url === '/api/record-templates/t-1') return options.detail?.() ?? reply({ ...summary, items })
      if (method === 'POST') {
        posts.push(JSON.parse(String(init?.body)) as Json)
        return options.post?.() ?? reply({ preinterviewId: 'pi-1', versionId: 'v-1', encounterStatus: 'pre_examined' }, 201)
      }
      const encounter = /^\/api\/encounters\/(e-\d)\/preinterviews/.exec(url)?.[1]
      if (encounter !== undefined) return reply({ patientId: encounter === 'e-3' ? 'p-2' : 'p-1', encounterId: encounter, preinterviews: [] })
      return new Response('', { status: 404 })
    }),
  )
  return { posts, calls }
}

const panel = (encounterId: string, patientId: string, onDirty: (dirty: boolean) => void = () => undefined, withTemplate = true) => (
  <PreinterviewPanel
    key={encounterId}
    encounterId={encounterId}
    patientId={parsePatientId(patientId)!}
    accessReason={null}
    canRecord
    onDirtyChange={onDirty}
    template={withTemplate ? { patient: patientOf(patientId), destination: '入れる先：本日 09:55 の受付の予診の聞き取り' } : undefined}
  />
)

async function open(onDirty?: (dirty: boolean) => void) {
  const view = render(panel('e-1', 'p-1', onDirty))
  await screen.findByRole('textbox', { name: '聞き取り' })
  return view
}
const interview = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: '聞き取り' })
const type = (text: string) => fireEvent.change(interview(), { target: { value: text } })
const templateButton = () => screen.getByRole<HTMLButtonElement>('button', { name: 'テンプレート' })
const undoButton = () => screen.queryByRole<HTMLButtonElement>('button', { name: '入れる前に戻す' })

async function pick() {
  fireEvent.click(templateButton())
  const dialog = within(await screen.findByRole('dialog', { name: 'テンプレートを聞き取りに入れる' }))
  fireEvent.click(await dialog.findByRole('option', { name: /予診の型（架空）/ }))
  await dialog.findByRole('radio', { name: 'なし' })
  return dialog
}
const tick = () => act(async () => new Promise((r) => window.setTimeout(r, 0)))
async function insert() {
  const dialog = await pick()
  fireEvent.click(dialog.getByRole('radio', { name: 'なし' }))
  fireEvent.click(dialog.getByRole('button', { name: '聞き取りに入れる' }))
  await tick()
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-304・#993：予診の聞き取りにテンプレートを入れる', () => {
  it('TV-9：呼び出しただけでは何も送らず、何も答えなければ入れられない。選んだ項目だけが今の文の後ろに入り、記録で送る本文は手で打ったときと同じ項目だけ', async () => {
    const { posts, calls } = serve()
    await open()
    type('今の聞き取り（架空）')
    fireEvent.change(screen.getByRole('textbox', { name: /脈拍/ }), { target: { value: '72' } })
    const dialog = await pick()
    expect(dialog.getByText('対象の患者：')).toBeTruthy()
    expect(dialog.getByText('入れる先：本日 09:55 の受付の予診の聞き取り')).toBeTruthy()
    expect(dialog.queryByText('下書き')).toBeNull()
    expect(dialog.getByRole<HTMLButtonElement>('button', { name: '聞き取りに入れる' }).disabled).toBe(true)
    fireEvent.click(dialog.getByRole('radio', { name: 'なし' }))
    expect(dialog.getByRole('heading', { name: '今の文の後ろ' })).toBeTruthy()
    expect(dialog.getByRole('region', { name: '聞き取りに入る文' }).textContent).toContain('入らない項目（2件）歩数文「足の状態を聞いた（架…」')
    fireEvent.click(dialog.getByRole('button', { name: '聞き取りに入れる' }))
    await waitFor(() => expect(document.activeElement).toBe(interview()))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(interview().value).toBe('今の聞き取り（架空）\n口渇：なし')
    expect(screen.getByText('＋1行')).toBeTruthy()
    expect(screen.getByText('テンプレートの文を聞き取りに足しました。まだ記録していません。')).toBeTruthy()
    expect(calls.filter((c) => c.startsWith('POST'))).toEqual([])

    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    await waitFor(() => expect(posts).toHaveLength(1))
    expect(Object.keys(posts[0]).sort()).toEqual(['interview', 'measuredAt', 'measurements', 'patientId', 'requestId'])
    expect(posts[0].interview).toBe('今の聞き取り（架空）\n口渇：なし')
  })

  it('TV-9(3)：数値の欄の Enter は聞き取りに入れるだけで、予診は送らない', async () => {
    const { posts } = serve()
    await open()
    const dialog = await pick()
    const steps = dialog.getByRole('textbox', { name: '歩数' })
    fireEvent.change(steps, { target: { value: '6000' } })
    fireEvent.keyDown(steps, { key: 'Enter' })
    await tick()
    expect(interview().value).toBe('歩数：6000 歩/日')
    expect(posts).toEqual([])
  })

  it('TV-10：テンプレートの中身の応答が遅れている間に画面が替わると、次の患者・別の受付の予診には窓も文も出ない', async () => {
    for (const [encounterId, patientId] of [['e-3', 'p-2'], ['e-2', 'p-1']] as const) {
      let release: (r: Response) => void = () => undefined
      serve({ detail: () => new Promise<Response>((r) => { release = r }) })
      const view = await open()
      fireEvent.click(templateButton())
      const dialog = within(await screen.findByRole('dialog'))
      fireEvent.click(await dialog.findByRole('option', { name: /予診の型（架空）/ }))
      view.rerender(panel(encounterId, patientId))
      await screen.findByRole('textbox', { name: '聞き取り' })
      await act(async () => release(reply({ ...summary, items })))
      expect(screen.queryByRole('dialog'), encounterId).toBeNull()
      expect(interview().value, encounterId).toBe('')
      cleanup()
    }
  })

  it('TV-11：聞き取りが 2,000文字ちょうどになる答えは入り、1文字超えると1文字も変わらず、答えが残る', async () => {
    serve()
    await open()
    // 「\n口渇：なし」は6文字。
    type('あ'.repeat(1995))
    let dialog = await pick()
    fireEvent.click(dialog.getByRole('radio', { name: 'なし' }))
    fireEvent.click(dialog.getByRole('button', { name: '聞き取りに入れる' }))
    expect(dialog.getByText(/^聞き取りに入れませんでした。聞き取りが 2,000文字を超えます（いま入れると 2,001文字）。/)).toBeTruthy()
    expect(interview().value).toBe('あ'.repeat(1995))
    expect(dialog.getByRole<HTMLInputElement>('radio', { name: 'なし' }).checked).toBe(true)
    fireEvent.click(dialog.getByRole('button', { name: 'やめる' }))
    expect(dialog.getByText(/聞き取りには入っていません。捨てて閉じますか/)).toBeTruthy()
    fireEvent.click(dialog.getByRole('button', { name: '答えを捨てて閉じる' }))

    type('あ'.repeat(1994))
    dialog = await pick()
    fireEvent.click(dialog.getByRole('radio', { name: 'なし' }))
    fireEvent.click(dialog.getByRole('button', { name: '聞き取りに入れる' }))
    await tick()
    expect(interview().value).toHaveLength(2000)
  })

  it('TV-12：［入れる前に戻す］は直前の文に戻してフォーカスを欄に置く。測定値を変えても出たままで、書き足すと消える', async () => {
    serve()
    await open()
    type('今の聞き取り')
    await insert()
    fireEvent.change(screen.getByRole('textbox', { name: /脈拍/ }), { target: { value: '70' } })
    fireEvent.click(undoButton()!)
    await tick()
    expect(interview().value).toBe('今の聞き取り')
    expect(document.activeElement).toBe(interview())
    expect(screen.getByText('入れる前に戻しました。')).toBeTruthy()
    expect(undoButton()).toBeNull()
    expect(screen.queryByText('＋1行')).toBeNull()

    await insert()
    type(`${interview().value}あ`)
    expect(undoButton()).toBeNull()
  })

  it('TV-12(4)：予診を送ると、応答が届かなくても［入れる前に戻す］は出ず、送っている間と、結果が分からない間はテンプレートも押せない（HZ-104 の型。#1362：分からない間は聞き取りを書き換えない）', async () => {
    let fail: () => void = () => undefined
    serve({ post: () => new Promise<Response>((_, reject) => { fail = () => reject(new TypeError('network')) }) })
    await open()
    await insert()
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    await waitFor(() => expect(templateButton().disabled).toBe(true))
    expect(undoButton()).toBeNull()
    await act(async () => fail())
    await screen.findByRole('button', { name: 'もう一度送って確かめる' })
    expect(templateButton().disabled).toBe(true)
    expect(interview().readOnly || interview().disabled).toBe(true)
    expect(undoButton()).toBeNull()
    expect(interview().value).toBe('口渇：なし')
  })

  it('#1362（PR #1410 の画面の確認 U1）：記録した後にテンプレートで聞き取りに入れたときも、完了の知らせに「今入れている内容は、まだ記録していません。」を足し、［入れる前に戻す］で外す', async () => {
    serve()
    await open()
    type('聞いた')
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    await screen.findByText(/^予診を記録しました。/)
    expect(screen.queryByText('今入れている内容は、まだ記録していません。')).toBeNull()
    await insert()
    expect(screen.getByText('今入れている内容は、まだ記録していません。')).toBeTruthy()
    expect(screen.getByText(/^予診を記録しました。/)).toBeTruthy()
    fireEvent.click(undoButton()!)
    await tick()
    expect(screen.queryByText('今入れている内容は、まだ記録していません。')).toBeNull()
  })

  it('TV-15（面の知らせ）：測定値だけ・聞き取りだけで書きかけになり、測った日時だけではならず、記録できると解ける', async () => {
    serve()
    const onDirty = vi.fn()
    await open(onDirty)
    const measured = screen.getByLabelText('測った日時')
    fireEvent.change(measured, { target: { value: '2026-12-12T09:00' } })
    expect(onDirty).toHaveBeenLastCalledWith(false)
    fireEvent.change(screen.getByRole('textbox', { name: /脈拍/ }), { target: { value: '70' } })
    expect(onDirty).toHaveBeenLastCalledWith(true)
    fireEvent.change(screen.getByRole('textbox', { name: /脈拍/ }), { target: { value: '' } })
    expect(onDirty).toHaveBeenLastCalledWith(false)
    type('聞いた')
    expect(onDirty).toHaveBeenLastCalledWith(true)
    fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
    await screen.findByText(/^予診を記録しました。/)
    // 「書きかけなし」は、知らせの描画の後の effect で届く（混んだときは findBy* の後になる。lessons.md の #657・#715）。
    await waitFor(() => expect(onDirty).toHaveBeenLastCalledWith(false))
  })

  it('TV-17：予診の窓の候補は、予診の聞き取りのテンプレートだけ（診察の記録のものは出ない）', async () => {
    serve()
    await open()
    fireEvent.click(templateButton())
    const dialog = within(await screen.findByRole('dialog', { name: 'テンプレートを聞き取りに入れる' }))
    await dialog.findByRole('option', { name: /予診の型（架空）/ })
    expect(dialog.queryByRole('option', { name: /診察の型（架空）/ })).toBeNull()
    expect(dialog.getAllByRole('option')).toHaveLength(1)
  })

  it('TV-16：呼び出せない職員（管理栄養士）の面には、［テンプレート］を出さない', async () => {
    serve()
    render(panel('e-1', 'p-1', undefined, false))
    await screen.findByRole('textbox', { name: '聞き取り' })
    expect(screen.queryByRole('button', { name: 'テンプレート' })).toBeNull()
  })
})
