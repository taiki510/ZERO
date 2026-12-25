// 別の画面で下書きが替わったときの、画面の細かい分かれ（#1183、HZ-104）。受入テスト draftNumbers.acceptance.test.tsx が見ていない場面を確かめる：
// 残した入力の中身・消すまでの確かめ・画面を離れる前の知らせ／読み直しも失敗したとき／確定の結果が分からない後の送り直しの番号／
// 別の画面の訂正の下書きが見つかったとき／破棄の後に前の食い違いの文が残らないこと／追記の、確定できたか分からない後の読み直し。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { addendum, button as buttonIn, correcting, dialog as addendumDialog, draftCard, must, newDraft, openHistory, original, press as pressAddendum } from './addendumTestkit.test'
import { ExamScreen, type ExamFlushResult } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-12T01:03:00Z'
const acceptedAt = '2026-12-12T00:55:00Z'
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (type: string, extra: Json = {}, status = 409) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const soap = { subjective: '', objective: '', assessment: '', plan: '' }
const draftRow = (over: Json = {}) => ({
  recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 2, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...soap, subjective: '前に保存した訴え',
  baseVersionId: null, correctionReason: null, rewriteOf: null, quotations: [], ...over,
})
const finalizedRow = (n: number) => ({
  recordId: 'r-1', versionId: `v-${n}`, versionNumber: n, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at, ...soap, subjective: `第${n}版の文`, voiding: null, rewriteOf: null, addenda: [], quotations: [],
})
const correctionRow = (over: Json = {}) => draftRow({ versionNumber: 2, subjective: '訂正の書きかけ', baseVersionId: 'v-1', correctionReason: '前に保存した理由', ...over })

/** 答えを場面ごとに差し替える偽のサーバー。 */
class Fake {
  drafts: Json[]
  finalized: Json[]
  readonly calls: { method: string; url: string; body: Json }[] = []
  save: (body: Json) => Response | Promise<Response> = () => problem('draft-already-finalized')
  finalize: (body: Json) => Response | Promise<Response> = () => problem('draft-already-finalized')
  create: () => Response = () => json({ recordId: 'r-9', revision: 1 }, 201)
  discard: () => Response | Promise<Response> = () => json({ recordId: 'r-1', versionNumber: 1, discardedAt: at })
  listFails = false
  /** 置いてあれば、受付の記録の読み直しはこれを待ってから答える（遅れて届く読み直し）。 */
  listWaits: Promise<void> | null = null

  constructor(drafts: Json[], finalized: Json[] = []) {
    this.drafts = drafts
    this.finalized = finalized
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => this.answer(String(input), init?.method ?? 'GET', typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {})))
  }

  bodies(url: RegExp): Json[] {
    return this.calls.filter((c) => url.test(c.url) && c.method !== 'GET').map((c) => c.body)
  }

  private async answer(url: string, method: string, body: Json): Promise<Response> {
    this.calls.push({ method, url, body })
    if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
    if (url === '/api/encounters/e-1/records' && method === 'GET') await this.listWaits
    if (url === '/api/encounters/e-1/records' && method === 'GET')
      return this.listFails ? problem('internal-error', {}, 500) : json({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: this.finalized, myDrafts: this.drafts, otherDrafts: [] })
    if (url === '/api/encounters/e-1/records') return this.create()
    if (/^\/api\/records\/[^/]+\/draft$/.test(url)) return this.save(body)
    if (/^\/api\/records\/[^/]+\/finalize$/.test(url)) return this.finalize(body)
    if (/^\/api\/records\/[^/]+\/discard$/.test(url)) return this.discard()
    if (/^\/api\/records\/[^/]+\/corrections$/.test(url)) return problem('open-draft-exists', { recordId: 'r-1' })
    return new Response('', { status: 404 })
  }
}

const settle = (ms = 40) => act(async () => new Promise<void>((resolve) => setTimeout(resolve, ms)))
const S = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S（患者の訴え）/ })
const reason = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^訂正の理由/ })
const kept = () => screen.queryByRole('group', { name: '保存できなかった入力' })
const change = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
const press = async (name: string) => {
  fireEvent.click(await screen.findByRole('button', { name }))
  await settle()
}
type View = { dirty: () => boolean | undefined; flush: () => Promise<ExamFlushResult> }
async function open(ready = '下書きを保存する'): Promise<View> {
  const dirty: boolean[] = []
  let flush: (() => Promise<ExamFlushResult>) | null = null
  render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={(d) => dirty.push(d)} registerFlush={(f) => (flush = f ?? flush)} />)
  await screen.findByRole('button', { name: ready })
  await settle()
  return { dirty: () => dirty.at(-1), flush: () => act(async () => must(flush, '離れる前の保存')()) }
}

describe('REQ-321・HZ-104：保存できなかった入力を画面に残す（#1183）', () => {
  it('訂正の下書きが別の画面で破棄されていた：変えた欄と訂正の理由を残し、欄は次の下書きになり、消すまで画面を離れる前に知らせる', async () => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    const view = await open()
    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ attemptNumber: 2, subjective: '別の画面の書きかけ' })]
    S().focus()
    change(S(), 'この画面で直した訴え')
    change(reason(), 'この画面で書いた理由')
    await press('下書きを保存する')
    const box = must(kept(), '残した入力')
    expect(box.textContent).toContain('訂正の下書き（第2版）に書いたもの')
    expect(box.textContent).toContain('S（患者の訴え）：この画面で直した訴え')
    expect(box.textContent).toContain('訂正の理由：この画面で書いた理由')
    expect(box.textContent).not.toContain('O（') // 変えていない欄は出さない
    expect(S().value).toBe('別の画面の書きかけ')
    expect(screen.getByText(/別の画面で破棄した可能性があります）。今は訂正の下書き（第2版）を開いています。/)).toBeTruthy()

    // 保存するものはもうないが、残した入力がある間は「離れると失われる」を知らせる
    expect(view.dirty()).toBe(true)
    expect(await view.flush()).toEqual(['kept-input'])

    // 消すのは、確かめてから
    await press('保存できなかった入力を消す')
    fireEvent.click(within(await screen.findByRole('dialog', { name: '保存できなかった入力を消します' })).getByRole('button', { name: 'やめる' }))
    expect(kept()).not.toBeNull()
    await press('保存できなかった入力を消す')
    await press('入力を消す')
    expect(kept()).toBeNull()
    expect(view.dirty()).toBe(false)
    expect(await view.flush()).toEqual([])
  })

  it('書いていた S の欄が次の下書きに替わったら、続けて打った文がそこへ入らないよう、残した入力へフォーカスを移す。ほかの所にいれば動かさない', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    S().focus()
    change(S(), '書いている途中の文')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(kept()).not.toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(kept()))

    const back = screen.getByRole('button', { name: '受付一覧に戻る' })
    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ attemptNumber: 2 })]
    change(S(), 'もう1つの書きかけ')
    back.focus()
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(must(kept(), '残した入力').textContent).toContain('もう1つの書きかけ'))
    expect(must(kept(), '残した入力').textContent, '前に残した入力も消えない').toContain('書いている途中の文')
    expect(document.activeElement).toBe(back)
  })

  it('読み直しも失敗して診察画面を開けないときも、書いた文は画面で読める', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.listFails = true
    change(S(), 'どこにも残っていない文')
    await press('下書きを保存する')
    await screen.findByText(/この受付の診察画面を開けませんでした/)
    expect(must(kept(), '残した入力').textContent).toContain('どこにも残っていない文')
    expect(screen.getByText(/別の画面で確定した可能性があります/)).toBeTruthy()
  })

  it.each(['draft-not-found', 'draft-revision-conflict'])('409 %s で、読み直すとその下書きがもうない：入力を残し、上書きを選ばせない', async (type) => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem(type, { lastDraftedAt: at, currentRevision: 3 })
    server.drafts = []
    change(S(), 'この画面だけにある文')
    await press('下書きを保存する')
    expect(must(kept(), '残した入力').textContent).toContain('この画面だけにある文')
    expect(screen.queryByRole('button', { name: /この画面の入力で保存する/ })).toBeNull()
    expect(screen.getByText(type === 'draft-not-found' ? /この下書きは見つかりません（別の画面で片付けた可能性があります）。/ : /別の画面で破棄した可能性があります/)).toBeTruthy()
    expect(S().value).toBe('')
  })

  it('新しい記録の最初の保存で、別の画面の訂正の下書きが見つかった（409 open-draft-exists）：訂正の下書きを上書きさせず、書いた文を残す', async () => {
    const server = new Fake([])
    await open()
    server.create = () => problem('open-draft-exists', { recordId: 'r-1' })
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    change(S(), '新しい記録に書いた文')
    await press('下書きを保存する')
    await screen.findByText(/別の画面で始めた訂正の下書きがあります。/)
    expect(screen.queryByRole('button', { name: /この画面の入力で保存する/ })).toBeNull()
    expect(must(kept(), '残した入力').textContent).toContain('新しい記録に書いた文')
    expect(server.bodies(/\/draft$/)).toEqual([])
  })
})

describe('REQ-320・HZ-104：名指しの番号と知らせ（#1183）', () => {
  it('確定の結果が分からない後の［確定されたか確かめる］は、窓を開いたときと同じ requestId・版・試み・revision で送る', async () => {
    const server = new Fake([correctionRow({ attemptNumber: 3, revision: 5 })], [finalizedRow(1)])
    await open()
    server.finalize = () => Promise.reject(new TypeError('network'))
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    server.drafts = [correctionRow({ versionNumber: 3, attemptNumber: 1, revision: 5 })] // 別の画面で先に進んでいても、窓の対象は変わらない
    await press('やめる')
    await press('確定されたか確かめる')
    await press('確定されたか確かめる')
    const sent = server.bodies(/\/finalize$/)
    expect(sent).toHaveLength(2)
    expect(sent[0]).toMatchObject({ versionNumber: 2, attemptNumber: 3, expectedRevision: 5 })
    expect(sent[1]).toEqual(sent[0])
  })

  it('確定の窓を開いた後に、前の操作の読み直しが遅れて届いて下書きが替わっても、確定で送る記録・版・試み・revision は窓を開いたときのもの', async () => {
    const server = new Fake([], [finalizedRow(1)])
    await open('訂正する')
    // 別の画面で訂正が始まっていて、この画面の［訂正する］は断られた。その読み直しが返る前に、新しい記録を書いて確定の窓を開く
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    server.drafts = [correctionRow({ attemptNumber: 3, revision: 7 })]
    await press('訂正する')
    await press('この受付に新しい記録を書く')
    server.save = () => json({ recordId: 'r-9', revision: 2, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    change(S(), '新しい記録の文')
    await press('内容を確かめて確定する')
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    await act(async () => arrive())
    await settle()
    expect(S().value, '読み直しで下書きが替わっている（この試験の前提）').toBe('訂正の書きかけ')
    expect(dialog.textContent).toContain('新しい記録の文')
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    await settle()
    expect(server.calls.filter((c) => c.url.endsWith('/finalize')).map((c) => c.url)).toEqual(['/api/records/r-9/finalize'])
    expect(server.bodies(/\/finalize$/)[0]).toMatchObject({ versionNumber: 1, attemptNumber: 1, expectedRevision: 2 })
  })

  it('同じ下書きが別の画面で保存されていた（食い違いの表示の間）に［破棄する］が済んだ：「破棄しました」の後に「まだ保存されていません」を残さない', async () => {
    const server = new Fake([draftRow()])
    await open()
    let answer: (r: Response) => void = () => undefined
    server.save = () => new Promise<Response>((resolve) => (answer = resolve))
    change(S(), 'この画面の文')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    server.drafts = [draftRow({ revision: 3, subjective: '別の画面で保存した文' })]
    answer(problem('draft-revision-conflict', { lastDraftedAt: at, currentRevision: 3 }))
    await screen.findByText(/まだ保存されていません/)
    server.drafts = []
    change(within(dialog).getByLabelText(/破棄の理由/), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    await screen.findByText(/下書きを破棄しました/)
    await settle()
    expect(screen.queryByText(/まだ保存されていません/)).toBeNull()
  })
})

describe('REQ-324・HZ-104：追記の下書き（#1183）', () => {
  it('確定できたか分からないまま［やめる］と、別の画面で確定して訂正が始まっていた：「まだ確定されていません」と書かない', async () => {
    const { server } = await openHistory({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda: [newDraft('a-1', { subjective: '追記の文' })] })] })
    await pressAddendum(buttonIn(must(draftCard('a-1'), '追記の下書き'), '確定へ進む'))
    server.intercept = (c) => (c.url.endsWith('/finalize') ? 'lost-before' : undefined)
    await pressAddendum(buttonIn(await addendumDialog('追記を確定する'), '確定する'))
    Object.assign(must(server.find('a-1'), 'a-1').a, correcting(addendum('a-1', { subjective: '追記の文' }), { reason: '別の画面の理由' }))
    await pressAddendum(buttonIn(await addendumDialog('追記を確定する'), 'やめる'))
    await screen.findByText(/への追記の下書きは、確定されたか破棄されています。/)
    expect(document.body.textContent).not.toContain('まだ確定されていません')
  })
})
