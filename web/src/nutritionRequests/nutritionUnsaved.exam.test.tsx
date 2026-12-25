// #752 の画面の試験（開発担当）：保存できていない依頼の入力と、診察の記録の確定（docs/specs/lab-orders-and-nutrition-requests.md 14.6 の「保存できていない入力がある確定」。HZ-511）。
// 依頼は最初の保存が終わるまでサーバーに下書きがなく、サーバーの 409 open-order-drafts では止まらない。画面が止める。
// 診察画面ごと、偽の API で確かめる。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { acceptedAt, encounterDetail, encounterRow, fakeApi, guideRead, haruko, json, physician, problem, serviceDate, type Call } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
type Answer = Response | Promise<Response> | undefined
const session: Session = { ...physician, permissions: [...physician.permissions, 'order.nutrition_request.confirm', 'order.nutrition_request.confirm.view'] }
const fail500 = () => json({ status: 500 }, 500)

/** 依頼の口は、作られた下書きを覚えて答える。create・saveRecord で、その口の答えを差し替える。 */
function serve(over: { create?: (nth: number) => Answer; saveRecord?: () => Answer; rx?: number } = {}): Call[] {
  const drafts: Json[] = []
  let creates = 0
  const own = { encounterId: 'e-1', patientId: haruko.patientId }
  const answer = async (call: Call): Promise<Response | undefined> => {
    const { url, method, body } = call
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate, serverNow: '2026-12-12T01:20:00Z', items: [encounterRow('e-1', haruko)] })
    if (url === '/api/lab-sets') return json({ sets: [] })
    if (url.startsWith('/api/order-masters/lab-tests')) return json({ items: [] })
    if (url === '/api/records/r-1/draft') return (await over.saveRecord?.()) ?? json({ recordId: 'r-1', revision: Number(body!.expectedRevision) + 1, lastDraftedAt: acceptedAt })
    if (url === '/api/nutrition-requests/N/draft') {
      Object.assign(drafts[0]!, { ...body, revision: Number(body!.expectedRevision) + 1 })
      return json({ nutritionRequestId: 'N', revision: drafts[0]!.revision, lastDraftedAt: '2026-12-12T01:20:30Z', complete: true })
    }
    if (url === '/api/nutrition-requests/N/discard') {
      drafts.length = 0
      return json({ nutritionRequestId: 'N' })
    }
    switch (url.replace(/\?.*$/, '')) {
      case '/api/encounters/e-1':
        return json(encounterDetail('e-1', haruko))
      case '/api/encounters/e-1/records':
        return json({
          ...own,
          finalizedVersions: [],
          myDrafts: [{ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '' }],
          otherDrafts: [],
        })
      case '/api/encounters/e-1/prescriptions':
        return json({ ...own, finalized: [], myDrafts: Array.from({ length: over.rx ?? 0 }, (_, i) => ({ prescriptionId: `rx-${i}`, versionNumber: 1, revision: 1, lastDraftedAt: acceptedAt, copiedFrom: null, dispensing: 'outside', complete: false, lines: [], review: [] })), otherDrafts: [] })
      case '/api/encounters/e-1/lab-orders':
        return json({ ...own, finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], due: [] })
      case '/api/encounters/e-1/next-visit-guide':
        return json(guideRead('e-1'))
      case '/api/encounters/e-1/nutrition-requests':
        if (method === 'POST') {
          const early = await over.create?.(++creates)
          if (early !== undefined) return early
          drafts.push({ nutritionRequestId: 'N', versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-12T01:20:00Z', purpose: '', requestedGuidance: '', cautions: '' })
          return json({ nutritionRequestId: 'N', revision: 1, lastDraftedAt: '2026-12-12T01:20:00Z' }, 201)
        }
        return json({ ...own, serverNow: '2026-12-12T01:25:00Z', finalized: [], cancelled: [], myDrafts: drafts, otherDrafts: [], earlierOpen: [], earlierOpenTruncated: false })
      default:
        return undefined
    }
  }
  return fakeApi((call) => answer(call) as Promise<Response>)
}

const orders = () => screen.getByRole('region', { name: '今回の指示' })
const tab = (name: RegExp) => within(orders()).getByRole('tab', { name })
const pane = () => within(orders()).getByRole('tabpanel')
const purpose = () => within(pane()).getByLabelText<HTMLTextAreaElement>(/依頼の目的/)
const recordFinalize = () => screen.getAllByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' }).find((b) => b.closest('footer') !== null)!
const footer = () => recordFinalize().closest('footer')!
const recordFinalizes = (calls: Call[]) => calls.filter((c) => c.url.startsWith('/api/records/') && c.url.endsWith('/finalize'))
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 50))
  })
const unsavedReason = '先に、依頼の保存していない入力を保存か破棄してください'

async function start() {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  fireEvent.click(await within(await screen.findByRole('region', { name: '今回の指示' })).findByRole('tab', { name: '依頼（下書き 0・確定 0）' }))
  await waitFor(() => expect(purpose()).toBeTruthy())
  await waitFor(() => expect(recordFinalize().disabled).toBe(false))
}
/** 処方の面に移っても、保存できていないことがタブと帯に出て、記録の確定を押しても窓が開かず、何も送らない。依頼の面に戻ると入力が残っている。 */
async function expectHeld(calls: Call[], kept: string) {
  fireEvent.click(tab(/^処方/))
  expect(tab(/^依頼/).textContent).toBe('依頼（保存していない入力あり）')
  expect(footer().textContent).toContain(unsavedReason)
  expect(recordFinalize().disabled).toBe(true)
  fireEvent.click(recordFinalize())
  await settle()
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(recordFinalizes(calls)).toEqual([])
  fireEvent.click(within(footer()).getByRole('button', { name: '依頼の面を開く' }))
  expect(purpose().value).toBe(kept)
}

describe('REQ-412-1・HZ-511 保存できていない依頼の入力があるうちは、記録を確定できない（14.6）', () => {
  it('入力の直後（3秒たつ前）：止める。自動の保存が終わると下書きの件数で止まり、下書きを破棄すると確定に進める', async () => {
    const calls = serve()
    await start()
    type(purpose(), '急いで書いた依頼')
    await expectHeld(calls, '急いで書いた依頼')
    fireEvent.click(within(pane()).getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(tab(/^依頼/).textContent).toBe('依頼（下書き 1・確定 0）'))
    expect(footer().textContent).toContain('先に、依頼 1 の下書きを確定か破棄してください')
    expect(recordFinalize().disabled).toBe(true)
    fireEvent.click(within(pane()).getByRole('button', { name: '下書きを破棄する' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '破棄する' }))
    await waitFor(() => expect(recordFinalize().disabled).toBe(false))
    fireEvent.click(recordFinalize())
    expect((await screen.findByRole('dialog', { name: '記録を確定する' })).textContent).toContain('この受付の栄養指導の依頼：なし')
  })

  it.each([
    ['500', () => fail500()],
    ['通信の失敗', () => Promise.reject(new TypeError('network'))],
  ])('下書きの作成が失敗した後（%s）：止め、失敗の文に入力が残っていることを出す', async (_n, answer) => {
    const calls = serve({ create: answer })
    await start()
    type(purpose(), '架空の目的')
    fireEvent.click(within(pane()).getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(pane().textContent).toContain('保存できませんでした。入力は残っています。'))
    await expectHeld(calls, '架空の目的')
  })

  it('1001文字の入力がある：保存できないので止める', async () => {
    const calls = serve()
    await start()
    type(purpose(), 'あ'.repeat(1001))
    await expectHeld(calls, 'あ'.repeat(1001))
    expect(calls.filter((c) => c.method === 'POST' && c.url.endsWith('/nutrition-requests'))).toEqual([])
  })

  it('照合の 409 で依頼の面を止めた後：「なし」と出さずに止め、受付一覧から開き直すよう出す', async () => {
    const calls = serve({ create: () => problem(409, 'nutrition-request-context-mismatch') })
    await start()
    type(purpose(), '架空の目的')
    fireEvent.click(within(pane()).getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(footer().textContent).toContain('依頼の面が止まっているため、確定できません。受付一覧から開き直してください'))
    expect(tab(/^依頼/).textContent).toBe('依頼（止まっています）')
    fireEvent.click(recordFinalize())
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(recordFinalizes(calls)).toEqual([])
    expect(purpose().value).toBe('架空の目的')
  })

  it('記録の保存を待つあいだに依頼を書き始めた：確定の窓を開かない', async () => {
    let done!: (r: Response) => void
    const calls = serve({ saveRecord: () => new Promise<Response>((r) => (done = r)) })
    await start()
    type(screen.getByRole('textbox', { name: /^S/ }), '架空の訴えの続き')
    fireEvent.click(recordFinalize())
    await waitFor(() => expect(calls.some((c) => c.url === '/api/records/r-1/draft')).toBe(true))
    type(purpose(), '待つあいだの依頼')
    await act(async () => done(json({ recordId: 'r-1', revision: 2, lastDraftedAt: acceptedAt })))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(footer().textContent).toContain(unsavedReason)
    expect(purpose().value).toBe('待つあいだの依頼')
    expect(screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S/ }).readOnly).toBe(false) // 窓を開かなかったら、記録の欄を書けないままにしない（#1138）
  })

  it('処方の下書きもあるときは、理由を1文にまとめ、面を開くボタンは処方の1つだけ', async () => {
    serve({ rx: 1 })
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
    fireEvent.click(await within(await screen.findByRole('region', { name: '今回の指示' })).findByRole('tab', { name: '依頼（下書き 0・確定 0）' }))
    await waitFor(() => expect(footer().textContent).toContain('先に、処方 1 の下書きを確定か破棄してください'))
    type(purpose(), '架空の目的')
    expect(footer().textContent).toContain('先に、処方 1 の下書きと、依頼の保存していない入力を確定か破棄してください')
    expect(within(footer()).getAllByRole('button', { name: /の面を開く$/ }).map((b) => b.textContent)).toEqual(['処方の面を開く'])
  })

  it('作成の答えだけが届かなかった入力を破棄したら、読み直して、サーバーに残った空の下書きを件数に出す（後で覚えのない 409 にしない）', async () => {
    const drafts = { made: false }
    const calls = fakeApiWithLostCreate(drafts)
    await start()
    type(purpose(), '架空の目的')
    fireEvent.click(within(pane()).getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(pane().textContent).toContain('保存できませんでした。入力は残っています。'))
    fireEvent.click(within(pane()).getByRole('button', { name: '下書きを破棄する' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '破棄する' }))
    await waitFor(() => expect(tab(/^依頼/).textContent).toBe('依頼（下書き 1・確定 0）'))
    expect(purpose().value).toBe('')
    expect(pane().textContent).not.toContain('保存できませんでした')
    expect(recordFinalize().disabled).toBe(true)
    expect(recordFinalizes(calls)).toEqual([])
  })
})

/** 作成はサーバーで終わり、答えだけが届かない。 */
function fakeApiWithLostCreate(state: { made: boolean }): Call[] {
  const calls = serve()
  const answer = globalThis.fetch
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    const response = await answer(input, init)
    if (init?.method === 'POST' && String(input).endsWith('/nutrition-requests') && !state.made) {
      state.made = true
      throw new TypeError('network')
    }
    return response
  })
  return calls
}
