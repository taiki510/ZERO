// #752（リスクA）の受入テスト：医師の「依頼」の面と確定の帯（docs/specs/lab-orders-and-nutrition-requests.md 14.6・14.8・14.11）。診察画面ごと、偽の API で確かめる。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。
// 推測した点（合わせ込みは下の補助の関数だけで済むようにした）：
// S5 面は region「今回の指示」の中の見えている tabpanel。S6 依頼の箱は、［取消にする］か「取消できるのは」の文と目的を含むいちばん小さい囲みで探す。
// S8 照合の 409 の文は、検査の指示の面の LU-4 と同じ文（「保存していません」の所は「確定」「取消」でもよい）。S9 取消の 500 も、応答なしと同じく「結果が分からない」として扱う（サーバーで終わっていないと言い切れないため）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { acceptedAt, doctor, encounterDetail, encounterRow, fakeApi, guideRead, haruko, haruko2, json, otherDoctor, physician, problem, serviceDate, type Call } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const dietitianRef = { staffId: 'dt-1', displayName: '架空 栄子' }
const session: Session = { ...physician, permissions: [...physician.permissions, 'order.nutrition_request.confirm', 'order.nutrition_request.confirm.view'] }
const acceptance = { acceptedBy: dietitianRef, acceptedAt: '2026-12-12T01:32:00Z' }
const noRecords = { openDraftCount: 0, finalized: [] }
const blank = '\u00A0\u200B\u3000\n'

const finalized = (id: string, over: Json = {}): Json => ({
  nutritionRequestId: id,
  versionId: `v-${id}`,
  versionNumber: 1,
  requestedBy: doctor,
  finalizedAt: '2026-12-12T01:21:00Z',
  purpose: `${id}の目的`,
  requestedGuidance: `${id}の指導`,
  cautions: '',
  acceptance: null,
  authoredByMe: true,
  records: noRecords,
  ...over,
})
/** ほかの受付（11/14。すでに終わっている）で出した依頼。 */
const earlier = (id: string, over: Json = {}): Json => finalized(id, { encounterId: 'e-old', serviceDate: '2026-11-14', finalizedAt: '2026-11-14T00:30:00Z', ...over })
const draftRow = (id: string, over: Json = {}): Json => ({ nutritionRequestId: id, versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-12T01:15:00Z', purpose: '', requestedGuidance: '', cautions: '', ...over })

type State = { finalized: Json[]; cancelled: Json[]; myDrafts: Json[]; otherDrafts: Json[]; earlierOpen: Json[]; earlierOpenTruncated: boolean }
const state = (over: Partial<State> = {}): State => ({ finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], earlierOpen: [], earlierOpenTruncated: false, ...over })

type Server = {
  /** 受付ごとの依頼の状態（e-1＝P1、e-2＝P1′）。 */
  nr?: Record<string, State>
  list?: (id: string, nth: number, body: Json) => Response | Promise<Response> | undefined
  write?: (op: string, call: Call) => Response | Promise<Response> | undefined
  create?: (encounterId: string, call: Call) => Response | Promise<Response> | undefined
  rx?: number
  lab?: number
  recordFinalize?: () => Response
}
/** 依頼の口は状態（nr）を書き換えて答える。送る順（作成 → 保存 → 確定）は問わない。 */
function server(s: Server = {}): Call[] {
  const nr = s.nr ?? {}
  const of = (id: string) => (nr[id] ??= state())
  let lists = 0
  let made = 0
  const answer = async (call: Call): Promise<Response | undefined> => {
    // 依頼のIDに日本語を使うので、画面が encodeURIComponent を通しても通さなくても同じに扱う
    call.url = decodeURIComponent(call.url)
    const { url, method, body } = call
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate, serverNow: '2026-12-12T01:20:00Z', items: [encounterRow('e-1', haruko), encounterRow('e-2', haruko2)] })
    const w = /^\/api\/nutrition-requests\/([^/]+)\/(draft|finalize|discard|cancel)$/.exec(url)
    if (w !== null) {
      const [id, op] = [w[1]!, w[2]!]
      const own = await s.write?.(op, call)
      if (own !== undefined) return own
      const st = Object.values(nr).find((x) => [...x.myDrafts, ...x.finalized, ...x.earlierOpen].some((d) => d.nutritionRequestId === id))
      if (st === undefined) return problem(404, 'not-found')
      const d = st.myDrafts.find((x) => x.nutritionRequestId === id)
      if (op === 'draft') {
        Object.assign(d!, { purpose: body!.purpose, requestedGuidance: body!.requestedGuidance, cautions: body!.cautions, revision: Number(d!.revision) + 1 })
        return json({ nutritionRequestId: id, revision: d!.revision, lastDraftedAt: '2026-12-12T01:20:30Z', complete: true })
      }
      if (op === 'cancel') {
        const row = [...st.finalized, ...st.earlierOpen].find((x) => x.nutritionRequestId === id)!
        st.finalized = st.finalized.filter((x) => x !== row)
        st.earlierOpen = st.earlierOpen.filter((x) => x !== row)
        if (row.encounterId === undefined) st.cancelled.push({ ...row, cause: body!.cause, reason: body!.reason, cancelledBy: doctor, cancelledAt: '2026-12-12T01:41:00Z' })
        return json({ nutritionRequestId: id, cancelledVersionId: row.versionId, cancelledAt: '2026-12-12T01:41:00Z', acceptance: row.acceptance })
      }
      st.myDrafts = st.myDrafts.filter((x) => x !== d)
      if (op === 'finalize') {
        st.finalized.push(finalized(id, { purpose: d!.purpose, requestedGuidance: d!.requestedGuidance, cautions: d!.cautions }))
        return json({ nutritionRequestId: id, versionId: `v-${id}`, versionNumber: 1, finalizedAt: '2026-12-12T01:21:00Z' })
      }
      return json({ nutritionRequestId: id })
    }
    if (url === '/api/records/r-e-1/finalize') return s.recordFinalize?.()
    if (url === '/api/lab-sets') return json({ sets: [] })
    if (url.startsWith('/api/order-masters/lab-tests')) return json({ items: [] })
    const m = /^\/api\/encounters\/(e-\d)(\/[^?]*)?/.exec(url)
    if (m === null) return undefined
    const id = m[1]!
    const p = id === 'e-1' ? haruko : haruko2
    const own = { encounterId: id, patientId: p.patientId }
    switch (m[2]) {
      case undefined:
        return json(encounterDetail(id, p))
      case '/records':
        return json({
          ...own,
          finalizedVersions: [],
          myDrafts: [{ recordId: `r-${id}`, versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '架空の計画' }],
          otherDrafts: [],
        })
      case '/prescriptions':
        return json({ ...own, finalized: [], myDrafts: Array.from({ length: s.rx ?? 0 }, (_, i) => ({ prescriptionId: `rx-${i}`, versionNumber: 1, revision: 1, lastDraftedAt: acceptedAt, copiedFrom: null, dispensing: 'outside', complete: false, lines: [], review: [] })), otherDrafts: [] })
      case '/lab-orders':
        return json({ ...own, finalized: [], cancelled: [], myDrafts: [], otherDrafts: Array.from({ length: s.lab ?? 0 }, (_, i) => ({ labOrderId: `lo-${i}`, author: otherDoctor })), due: [] })
      case '/next-visit-guide':
        return json(guideRead(id))
      case '/nutrition-requests': {
        if (method === 'POST') {
          const early = await s.create?.(id, call)
          if (early !== undefined) return early
          const d = draftRow(`new-${++made}`, { purpose: body!.purpose ?? '', requestedGuidance: body!.requestedGuidance ?? '', cautions: body!.cautions ?? '' })
          of(id).myDrafts.push(d)
          return json({ nutritionRequestId: d.nutritionRequestId, revision: 1, lastDraftedAt: d.lastDraftedAt }, 201)
        }
        const now = { ...own, serverNow: '2026-12-12T01:25:00Z', ...of(id) }
        return (await s.list?.(id, ++lists, now)) ?? json(now)
      }
      default:
        return undefined
    }
  }
  // 当てはまらない口は undefined を返し、共通の応答（患者・システムの状態）に任せる
  return fakeApi((call) => answer(call) as Promise<Response>)
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const orders = () => screen.getByRole('region', { name: '今回の指示' })
const pane = () => within(orders()).getByRole('tabpanel')
const tab = () => within(orders()).getByRole('tab', { name: /^依頼（/ })
const purpose = () => within(pane()).getByLabelText<HTMLTextAreaElement>(/依頼の目的/)
const guidance = () => within(pane()).getByLabelText<HTMLTextAreaElement>(/指導してほしいこと/)
const cautions = () => within(pane()).getByLabelText<HTMLTextAreaElement>(/注意点/)
const finalizeButton = () => within(pane()).getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
const recordFinalize = () => screen.getAllByRole('button', { name: '内容を確かめて確定する' }).find((b) => b.closest('footer') !== null)!
const footer = () => recordFinalize().closest('footer')!
const listReads = (calls: Call[]) => calls.filter((c) => c.method === 'GET' && /\/nutrition-requests$/.test(c.url))
const writes = (calls: Call[], op: string) => calls.filter((c) => c.method !== 'GET' && c.url.endsWith(`/${op}`) && c.url.includes('nutrition-requests'))
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
/** 依頼への書き込み（作成を含む全部）。 */
const allWrites = (calls: Call[]) => calls.filter((c) => c.method !== 'GET' && c.url.includes('nutrition-requests'))
const failed500 = () => json({ status: 500 }, 500)
const saveButton = () => within(pane()).queryByRole<HTMLButtonElement>('button', { name: '下書きを保存する' })
/** 受付一覧へ移る（窓が開いていても枠の側から押す）。書き込みの応答を待つ作りなら、まだ診察画面のまま（false）。 */
const inExam = () => screen.queryByRole('heading', { name: /診察　対象：患者ID/, hidden: true }) !== null
async function leave(): Promise<boolean> {
  fireEvent.click(screen.getByRole('button', { name: '受付一覧', hidden: true }))
  await settle()
  return !inExam()
}
const settle = (ms = 30) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
function deferred() {
  let done!: (r: Response) => void
  const promise = new Promise<Response>((r) => {
    done = r
  })
  return { promise, resolve: (r: Response) => act(async () => {
    done(r)
    await new Promise((x) => setTimeout(x, 30))
  }) }
}

async function openExam(name: RegExp) {
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await waitFor(() => expect(screen.getByRole('heading', { name: /診察　対象：患者ID/ }).textContent).toMatch(name))
}
async function openPane(name: RegExp = /架空 春子/) {
  await openExam(name)
  fireEvent.click(await within(orders()).findByRole('tab', { name: /^依頼（/ }))
  await waitFor(() => expect(purpose()).toBeTruthy())
  await settle()
}
async function start() {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await openPane()
}
/** その目的の依頼の［取消にする］（S6）。なければ null。 */
function cancelOf(id: string): HTMLButtonElement | null {
  const hit = within(pane())
    .queryAllByRole<HTMLButtonElement>('button', { name: '取消にする' })
    .filter((b) => {
      let n: HTMLElement | null = b
      while (n !== null && !/の目的/.test(n.textContent)) n = n.parentElement
      return n !== null && n.textContent.includes(`${id}の目的`)
    })
  expect(hit.length, `${id} の［取消にする］`).toBeLessThanOrEqual(1)
  return hit[0] ?? null
}
const cancelDialog = () => screen.findByRole('dialog', { name: '栄養指導の依頼を取消にする' })
async function cancelBy(id: string, cause: RegExp, reason = '架空の理由') {
  fireEvent.click(cancelOf(id)!)
  const d = await cancelDialog()
  fireEvent.click(within(d).getByRole('radio', { name: cause }))
  type(within(d).getByRole('textbox'), reason)
  return d
}
const toldText = 'この依頼は、架空 栄子（管理栄養士）が引き受けています（10:32）。管理栄養士の画面は、読み直すまで前の内容のままです。取消したことを、直接伝えてください。'
/** 出し直しの案内（検査の指示の出し直しの文と同じ形。文の細部は問わず、欠かせない3点で見る）。 */
const expectReissue = (t: string, shown: boolean) => {
  if (shown) for (const part of ['正しい患者', '診察終了', 'ZERO の外で控え']) expect(t).toContain(part)
  else for (const part of ['正しい患者', 'ZERO の外で控え']) expect(t).not.toContain(part)
}

describe('REQ-412-1・4・HZ-513 依頼を書いて確定する（14.6）', () => {
  it('HZ-513 欄は空で始まり、前の依頼・候補・例文を入れない。ほかの受付の依頼があっても欄に写さない', async () => {
    server({ nr: { 'e-1': state({ earlierOpen: [earlier('前')] }) } })
    await start()
    for (const f of [purpose(), guidance(), cautions()]) {
      expect(f.value).toBe('')
      expect(f.getAttribute('placeholder') ?? '').toBe('')
      expect(f.getAttribute('list')).toBeNull()
    }
    expect(within(pane()).queryByRole('listbox')).toBeNull()
    expect(within(pane()).queryByRole('button', { name: /写す|引用|候補|例文/ })).toBeNull()
  })

  it.each([['空', ''], ['空白・全角の空白・改行・見えない文字だけ', blank]])('目的が%sなら確定できず、理由を出す。見える文字を入れると確定できる', async (_n, value) => {
    server()
    await start()
    type(guidance(), '架空の指導')
    type(purpose(), 'あ')
    type(purpose(), value)
    expect(finalizeButton().disabled).toBe(true)
    expect(pane().textContent).toContain('依頼の目的を書いてください')
    type(purpose(), '架空の目的')
    await waitFor(() => expect(finalizeButton().disabled).toBe(false))
    expect(pane().textContent).not.toContain('依頼の目的を書いてください')
  })

  it('1000文字を超えたら、切り捨てずに今の文字数を出し、確定できない', async () => {
    const calls = server()
    await start()
    type(purpose(), 'あ'.repeat(1024))
    expect(purpose().value).toHaveLength(1024)
    await waitFor(() => expect(pane().textContent).toContain('1000文字までで書いてください（今 1024文字）'))
    expect(finalizeButton().disabled).toBe(true)
    await settle()
    expect(writes(calls, 'finalize')).toEqual([])
  })

  it('確定の窓に患者・受付・3つの欄の全文（書かない欄は「記載なし」）・ほかの依頼の件数を出し、開いている患者と受付・保存した版を送る。確定すると「引き受け待ち」', async () => {
    const calls = server({ nr: { 'e-1': state({ finalized: [finalized('先')], earlierOpen: [earlier('前')] }) } })
    await start()
    type(purpose(), '架空の目的\n2行目')
    type(cautions(), '架空の注意')
    await waitFor(() => expect(finalizeButton().disabled).toBe(false))
    fireEvent.click(finalizeButton())
    const d = await screen.findByRole('dialog', { name: '栄養指導の依頼を確定する' })
    for (const t of ['架空 春子', '0000101', '1958/03/14', '09:55', '架空の目的\n2行目', '記載なし', '架空の注意', '次の内容を確定します。確定すると管理栄養士の一覧に出ます。書き換えはできません（誤りは取消して、新しく出します）。', 'この患者のほかの依頼：この受付で確定 1件・ほかの受付で出して記録がまだ 1件'])
      expect(d.textContent).toContain(t)
    expect(writes(calls, 'finalize')).toEqual([])
    const go = within(d).getByRole<HTMLButtonElement>('button', { name: '確定する' })
    act(() => {
      go.click()
      go.click() // 二度押し
    })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const saved = writes(calls, 'draft').at(-1)!.body!
    expect(saved).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', purpose: '架空の目的\n2行目', requestedGuidance: '', cautions: '架空の注意' })
    const sent = writes(calls, 'finalize')
    expect(sent).toHaveLength(1)
    expect(sent[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: Number(saved.expectedRevision) + 1 })
    expect(typeof sent[0]!.body!.requestId).toBe('string')
    // タブの件数は、読み直しの後の効果で届く（#714）
    await waitFor(() => expect(tab().textContent).toBe('依頼（下書き 0・確定 2）'))
    // 「引き受け待ち」は確定の前からある依頼（先）にも出ているので、今確定した依頼の箱だけで見る
    const cards = within(pane()).getAllByRole('article', { name: /^確定した依頼/ }).filter((c) => c.textContent.includes('架空の目的'))
    expect(cards).toHaveLength(1)
    expect(cards[0]!.textContent).toContain('引き受け待ち')
    expect(purpose().value).toBe('')
  })

  it('ほかの依頼が50件で切れているときは、件数を「50件以上」とし、組の末尾に切ったことを書く', async () => {
    server({ nr: { 'e-1': state({ earlierOpen: Array.from({ length: 50 }, (_, i) => earlier(`前${i}`)), earlierOpenTruncated: true }) } })
    await start()
    expect(pane().textContent).toContain('ほかにもあります。確定の新しい順に50件だけ出しています。')
    type(purpose(), '架空の目的')
    await waitFor(() => expect(finalizeButton().disabled).toBe(false))
    fireEvent.click(finalizeButton())
    expect((await screen.findByRole('dialog', { name: '栄養指導の依頼を確定する' })).textContent).toContain('ほかの受付で出して記録がまだ 50件以上')
  })

  it('途中で止まった（確定の応答が届かない）：確定したと出さず、入力を残す', async () => {
    server({ write: (op) => (op === 'finalize' ? Promise.reject(new TypeError('network')) : undefined) })
    await start()
    type(purpose(), '架空の目的')
    await waitFor(() => expect(finalizeButton().disabled).toBe(false))
    fireEvent.click(finalizeButton())
    fireEvent.click(within(await screen.findByRole('dialog', { name: '栄養指導の依頼を確定する' })).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(document.body.textContent).toMatch(/確かめられませんでした/))
    expect(document.body.textContent).toContain('架空の目的')
    expect(orders().textContent).not.toContain('引き受け待ち')
  })
})

describe('REQ-412-2 受け付けた管理栄養士・日時が医師の画面に出る（14.6・14.7）', () => {
  it('V-23（医師の面だけ）［読み直す］で、引き受けた人と日時・札が変わる。時点も出る', async () => {
    const row = finalized('A')
    const calls = server({ nr: { 'e-1': state({ finalized: [row] }) } })
    await start()
    expect(pane().textContent).toContain('引き受け待ち')
    expect(pane().textContent).toMatch(/\d\d:\d\d 時点の内容/)
    row.acceptance = acceptance
    const before = listReads(calls).length
    fireEvent.click(within(pane()).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(pane().textContent).toContain('引き受け済み（記録なし）'))
    expect(listReads(calls)).toHaveLength(before + 1)
    for (const t of ['架空 栄子', '10:32']) expect(pane().textContent).toContain(t)
  })

  it('取消した依頼の札はどれも「取消」で、「確かめ待ち」「確かめ済み」と出さない', async () => {
    server({ nr: { 'e-1': state({ cancelled: [{ ...finalized('A', { acceptance }), cause: 'mixup', reason: '架空の理由', cancelledBy: doctor, cancelledAt: '2026-12-12T01:41:00Z' }] }) } })
    await start()
    expect(pane().textContent).toContain('取消')
    expect(pane().textContent).not.toMatch(/確かめ待ち|確かめ済み/)
    expect(cancelOf('A')).toBeNull()
    expect(tab().textContent).toBe('依頼（下書き 0・確定 0）')
  })
})

describe('REQ-412-3・HZ-007・HZ-010 V-31 別の患者の依頼を出さず、取消を正しい受付に送る（14.6 の応答の照合）', () => {
  it('V-31(a) P1 の一覧の応答が、P1′（同じ読み）を開いた後に届いても、P1 の依頼を出さない', async () => {
    const slow = deferred()
    let late: Json = {}
    server({
      nr: { 'e-1': state({ finalized: [finalized('甲')], earlierOpen: [earlier('甲前')] }), 'e-2': state({ finalized: [finalized('乙')] }) },
      list: (id, _n, body) => {
        if (id !== 'e-1') return undefined
        late = body
        return slow.promise
      },
    })
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openExam(/架空 春子/)
    await openPane(/架空 晴子/)
    await waitFor(() => expect(pane().textContent).toContain('乙の目的'))
    await slow.resolve(json(late))
    expect(pane().textContent).toContain('乙の目的')
    expect(document.body.textContent).not.toContain('甲')
    expect(tab().textContent).toBe('依頼（下書き 0・確定 1）')
  })

  it.each([
    ['patientId', { patientId: 'p-2' }],
    ['encounterId', { encounterId: 'e-2' }],
  ])('V-31(b) 応答の先頭の %s が開いている患者・受付と違えば、ほかの受付の依頼（earlierOpen）の行も含めて出さず、0件とも出さない', async (_n, wrong) => {
    server({ nr: { 'e-1': state({ finalized: [finalized('甲')], earlierOpen: [earlier('甲前')] }) }, list: (_id, _nth, body) => json({ ...body, ...wrong }) })
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openExam(/架空 春子/)
    expect(await within(orders()).findByRole('tab', { name: '依頼（読めません）' })).toBeTruthy()
    fireEvent.click(tab())
    await settle()
    expect(document.body.textContent).not.toContain('甲')
    expect(within(pane()).queryByRole('button', { name: '取消にする' })).toBeNull()
  })

  it('V-31(c) ほかの受付で出した依頼は、受付の日・医師・確定の日時・札つきで別の組に出て、取消は行の encounterId・versionId で送る（開いている受付のものでない）', async () => {
    const calls = server({ nr: { 'e-1': state({ finalized: [finalized('今')], earlierOpen: [earlier('前', { acceptance: { ...acceptance, acceptedAt: '2026-11-14T01:32:00Z' } })] }) } })
    await start()
    const t = pane().textContent
    for (const s of ['ほかの受付で出した、記録がまだの依頼（1件）', '2026/11/14', '前の目的', '引き受け済み（記録なし）', '架空 栄子']) expect(t).toContain(s)
    expect(tab().textContent).toBe('依頼（下書き 0・確定 1）')
    const d = await cancelBy('前', /取り違え/)
    // 別の日の依頼なので、受付の日と、引き受けの日付も出す（時刻だけだと今日の 10:32 と読む。設計メモのレビューのコード R2）
    expect(d.textContent).toContain('2026/11/14')
    expect(d.textContent).toMatch(/11\/14[^）]*10:32/)
    fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(writes(calls, 'cancel')).toHaveLength(1))
    const sent = writes(calls, 'cancel')[0]!
    expect(sent.url).toBe('/api/nutrition-requests/前/cancel')
    const { requestId, ...rest } = sent.body!
    expect(typeof requestId).toBe('string')
    expect(rest).toEqual({ patientId: 'p-1', encounterId: 'e-old', expectedVersionId: 'v-前', cause: 'mixup', reason: '架空の理由' })
  })

  it('V-31(d) P1 の取消の応答が、P1′ を開いた後に届いても、P1′ の面・知らせ・フォーカスが変わらない', async () => {
    const slow = deferred()
    const calls = server({ nr: { 'e-1': state({ finalized: [finalized('甲', { acceptance })] }), 'e-2': state({ finalized: [finalized('乙')] }) }, write: (op) => (op === 'cancel' ? slow.promise : undefined) })
    await start()
    const d = await cancelBy('甲', /取り違え/)
    fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(writes(calls, 'cancel')).toHaveLength(1))
    // 窓が開いている間は職員の操作では移れない。枠の側から開いた患者を替えて起こす
    fireEvent.click(screen.getByRole('button', { name: '受付一覧', hidden: true }))
    if (screen.queryByRole('heading', { name: /診察　対象：患者ID/, hidden: true }) !== null) return // 移れない作りなら、応答が別の患者に当たる道はない
    await openPane(/架空 晴子/)
    const before = { html: orders().innerHTML, focus: document.activeElement }
    await slow.resolve(json({ nutritionRequestId: '甲', cancelledVersionId: 'v-甲', cancelledAt: '2026-12-12T01:41:00Z', acceptance }))
    expect(orders().innerHTML).toBe(before.html)
    expect(document.activeElement).toBe(before.focus)
    expect(document.body.textContent).not.toContain('甲')
    expect(document.body.textContent).not.toContain('直接伝えてください')
  })

  it.each([
    ['作成', '成功'],
    ['作成', '失敗'],
    ['保存', '成功'],
    ['保存', '失敗'],
  ])('HZ-007・HZ-510 P1 の欄に書き、下書きの%sの応答（%s）が届く前に P1′ へ移っても、P1′ の欄・件数・保存の状態に P1 のものが出ず、続けて P1′ に書くと P1′ の下書きになる', async (op, result) => {
    const slow = deferred()
    const nr = { 'e-1': state({ myDrafts: op === '保存' ? [draftRow('甲')] : [] }), 'e-2': state({ finalized: [finalized('乙')] }) }
    let held: Call | null = null
    // 1回目だけ止める。失敗の場合は、その後の送り直しも失敗にする
    const hold = (call: Call) => {
      if (held !== null) return result === '失敗' ? failed500() : undefined
      held = call
      return slow.promise
    }
    const calls = server({
      nr,
      create: (id, call) => (op === '作成' && id === 'e-1' ? hold(call) : undefined),
      write: (o, call) => (op === '保存' && o === 'draft' && call.url.includes('/甲/') ? hold(call) : undefined),
    })
    const release = () => {
      if (result === '失敗') return slow.resolve(failed500())
      const { purpose: p = '', requestedGuidance: g = '', cautions: c = '' } = held!.body!
      const lastDraftedAt = '2026-12-12T01:20:30Z'
      const revision = op === '作成' ? 1 : 2
      nr['e-1'].myDrafts = [draftRow('甲', { purpose: p, requestedGuidance: g, cautions: c, revision, lastDraftedAt })]
      return slow.resolve(json({ nutritionRequestId: '甲', revision, lastDraftedAt, complete: true }, op === '作成' ? 201 : 200))
    }
    await start()
    type(purpose(), '甲の目的')
    type(guidance(), '甲の指導')
    type(cautions(), '甲の注意')
    fireEvent.click(saveButton()!)
    await waitFor(() => expect(held).not.toBeNull())
    type(purpose(), '甲の目的の続き') // 応答を待つ間の書きかけ

    const early = await leave()
    if (!early) {
      // 移る前に保存を待つ作り：応答が届いてから移る。保存できなければ、確かめの窓で入力を捨てて移る
      await release()
      await waitFor(() => {
        const discard = screen.queryByRole('button', { name: '入力を捨てて移る' })
        if (discard !== null) fireEvent.click(discard)
        expect(inExam()).toBe(false)
      })
    }
    await openPane(/架空 晴子/)
    await waitFor(() => expect(pane().textContent).toContain('乙の目的'))
    const expectClean = () => {
      expect([purpose().value, guidance().value, cautions().value]).toEqual(['', '', ''])
      expect(tab().textContent).toBe('依頼（下書き 0・確定 1）')
      expect(pane().textContent).not.toMatch(/保存しました|保存しています|保存できません|保存されていません/)
      expect(document.body.textContent).not.toContain('甲')
    }
    expectClean()
    if (early) {
      const before = { html: orders().innerHTML, footer: footer().textContent, focus: document.activeElement }
      await release()
      expectClean()
      expect(orders().innerHTML).toBe(before.html)
      expect(footer().textContent).toBe(before.footer)
      expect(document.activeElement).toBe(before.focus)
    }

    const mark = calls.length
    type(purpose(), '丙の目的')
    fireEvent.click(saveButton()!)
    await waitFor(() => expect(nr['e-2'].myDrafts.map((d) => d.purpose)).toEqual(['丙の目的']))
    expect(nr['e-2'].myDrafts[0]).toMatchObject({ requestedGuidance: '', cautions: '' })
    expect(JSON.stringify(nr['e-1'])).not.toContain('丙')
    for (const c of allWrites(calls.slice(mark))) {
      expect(c.body).toMatchObject({ patientId: 'p-2' })
      expect(c.url.startsWith('/api/encounters/') ? c.url : c.body!.encounterId).toBe(c.url.startsWith('/api/encounters/') ? '/api/encounters/e-2/nutrition-requests' : 'e-2')
      expect(c.url + JSON.stringify(c.body)).not.toContain('甲')
    }
  })

  it.each(['成功', '失敗'])('HZ-007・HZ-510 P1 の確定の応答（%s）が、P1′ を開いた後に届いても、P1′ の面・帯・知らせ・フォーカスが変わらない', async (result) => {
    const slow = deferred()
    const nr = { 'e-1': state({ myDrafts: [draftRow('甲', { purpose: '甲の目的' })] }), 'e-2': state({ finalized: [finalized('乙')] }) }
    const calls = server({ nr, write: (op) => (op === 'finalize' ? slow.promise : undefined) })
    await start()
    await waitFor(() => expect(finalizeButton().disabled).toBe(false))
    fireEvent.click(finalizeButton())
    fireEvent.click(within(await screen.findByRole('dialog', { name: '栄養指導の依頼を確定する' })).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(writes(calls, 'finalize')).toHaveLength(1))
    if (!(await leave())) return // 移れない作りなら、応答が別の患者に当たる道はない（V-31(d) と同じ）
    await openPane(/架空 晴子/)
    await waitFor(() => expect(pane().textContent).toContain('乙の目的'))
    const before = { html: orders().innerHTML, footer: footer().textContent, focus: document.activeElement }
    if (result === '成功') nr['e-1'] = state({ finalized: [finalized('甲')] })
    await slow.resolve(result === '成功' ? json({ nutritionRequestId: '甲', versionId: 'v-甲', versionNumber: 1, finalizedAt: '2026-12-12T01:21:00Z' }) : failed500())
    expect(orders().innerHTML).toBe(before.html)
    expect(footer().textContent).toBe(before.footer)
    expect(document.activeElement).toBe(before.focus)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(document.body.textContent).not.toContain('甲')
    expect(document.body.textContent).not.toMatch(/確定しました|確定できません|確かめられませんでした/)
  })
})

describe('REQ-412-3・HZ-510 照合の 409（nutrition-request-context-mismatch）を受けたら止まる（14.6。LU-4 と同じ形）', () => {
  const mismatch = () => problem(409, 'nutrition-request-context-mismatch')
  /** 決めた文が出て、入力が残り、面は読むだけになり、時間を進めても書き込みが増えない。 */
  async function expectStopped(calls: Call[], kept: string) {
    await waitFor(() => expect(document.body.textContent).toMatch(/この画面は、開いている患者・受付と合いません。[^。]*していません。受付一覧から開き直してください/))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const before = allWrites(calls).length
    expect(purpose().value).toBe(kept)
    for (const f of [purpose(), guidance(), cautions()]) expect(f.matches(':disabled') || f.readOnly).toBe(true)
    expect(saveButton()?.matches(':disabled') ?? true).toBe(true)
    expect(within(pane()).queryByRole('button', { name: '内容を確かめて確定する' })?.matches(':disabled') ?? true).toBe(true)
    await settle(3500) // 自動の保存は最後の入力から3秒
    expect(allWrites(calls)).toHaveLength(before)
    expect(purpose().value).toBe(kept)
  }

  it.each(['作成', '保存'])('下書きの%sで 409：保存したと出さず、文を出し、入力を残して、自動の保存も止める', async (op) => {
    const calls = server({
      nr: { 'e-1': state({ myDrafts: op === '保存' ? [draftRow('D')] : [] }) },
      create: () => (op === '作成' ? mismatch() : undefined),
      write: (o) => (op === '保存' && o === 'draft' ? mismatch() : undefined),
    })
    await start()
    type(purpose(), '架空の目的')
    fireEvent.click(saveButton()!)
    await expectStopped(calls, '架空の目的')
    expect(allWrites(calls)).toHaveLength(1)
    expect(pane().textContent).not.toContain('保存しました')
  })

  it('確定で 409：確定したと出さず、文を出し、入力を残して、自動の保存も止める', async () => {
    const calls = server({ nr: { 'e-1': state({ myDrafts: [draftRow('D')] }) }, write: (op) => (op === 'finalize' ? mismatch() : undefined) })
    await start()
    type(purpose(), '架空の目的')
    await waitFor(() => expect(finalizeButton().disabled).toBe(false))
    fireEvent.click(finalizeButton())
    fireEvent.click(within(await screen.findByRole('dialog', { name: '栄養指導の依頼を確定する' })).getByRole('button', { name: '確定する' }))
    await expectStopped(calls, '架空の目的')
    expect(writes(calls, 'finalize')).toHaveLength(1)
    expect(document.body.textContent).not.toContain('確定しました')
    expect(pane().textContent).not.toContain('引き受け待ち')
  })

  it('取消で 409：取消したと出さず、文を出し、書きかけの欄の入力を残して、自動の保存も止める', async () => {
    const calls = server({ nr: { 'e-1': state({ finalized: [finalized('甲')], myDrafts: [draftRow('D')] }) }, write: (op) => (op === 'cancel' ? mismatch() : undefined) })
    await start()
    type(purpose(), '架空の書きかけ')
    const d = await cancelBy('甲', /取り違え/)
    fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
    await expectStopped(calls, '架空の書きかけ')
    expect(writes(calls, 'cancel')).toHaveLength(1)
    expect(document.body.textContent).not.toMatch(/取消しました|取消にしました/)
    expect(pane().textContent).toContain('甲の目的')
    expect(pane().textContent).toContain('引き受け待ち')
  })
})

describe('REQ-412-2・HZ-516・HZ-534 取消（14.6）', () => {
  it('取消は依頼した医師本人だけ。ほかの医師には、取消できる医師の名前を出す', async () => {
    server({ nr: { 'e-1': state({ finalized: [finalized('自'), finalized('他', { requestedBy: otherDoctor, authoredByMe: false })] }) } })
    await start()
    expect(cancelOf('自')!.disabled).toBe(false)
    expect(cancelOf('他')).toBeNull()
    expect(pane().textContent).toContain('取消できるのは依頼した医師（架空 三郎）です')
  })

  it.each([
    ['管理栄養士の下書きだけ', { openDraftCount: 1, finalized: [] }, '引き受け済み（記録中）'],
    ['確定した記録', { openDraftCount: 0, finalized: [{ recordId: 'n-1', versionNumber: 1, author: dietitianRef, finalizedAt: '2026-12-12T01:35:00Z', clinicalAt: '2026-12-12T01:30:00Z', readStateForViewer: 'unread' }] }, '記録あり（1件）'],
  ])('記録がある依頼（%s）は取消できず、理由を出す', async (_n, records, label) => {
    server({ nr: { 'e-1': state({ finalized: [finalized('A', { acceptance, records })] }) } })
    await start()
    expect(pane().textContent).toContain(label)
    expect(pane().textContent).toContain('栄養指導の記録があるため、取消できません')
    expect(cancelOf('A')?.disabled ?? true).toBe(true)
  })

  it.each([
    ['取り違え', /取り違え（別の患者・別の受付に確定した）/, true],
    ['その他', /その他/, false],
  ])('引き受け済みの依頼を取消す（%s）：引き受けた管理栄養士に直接伝える文を窓と取消の後の知らせの両方に出し、出し直しの文は取り違えのときだけ両方に出す', async (_n, cause, reissue) => {
    const calls = server({ nr: { 'e-1': state({ finalized: [finalized('A', { acceptance })] }) } })
    await start()
    fireEvent.click(cancelOf('A')!)
    const d = await cancelDialog()
    const go = () => within(d).getByRole<HTMLButtonElement>('button', { name: '取消にする' })
    for (const t of ['架空 春子', '0000101', 'Aの目的', 'Aの指導', '記載なし', toldText, '取り違えた相手の患者の氏名・患者IDを書かないでください。500文字まで。']) expect(d.textContent).toContain(t)
    expectReissue(d.textContent, false) // 区分を選ぶ前は出さない
    expect(go().disabled).toBe(true)
    fireEvent.click(within(d).getByRole('radio', { name: cause }))
    expect(go().disabled).toBe(true)
    type(within(d).getByRole('textbox'), blank)
    expect(go().disabled).toBe(true)
    type(within(d).getByRole('textbox'), '架空の理由')
    await waitFor(() => expect(go().disabled).toBe(false))
    expectReissue(d.textContent, reissue)
    fireEvent.click(go())
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(writes(calls, 'cancel')).toHaveLength(1)
    expect(writes(calls, 'cancel')[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedVersionId: 'v-A', cause: reissue ? 'mixup' : 'other', reason: '架空の理由' })
    await waitFor(() => expect(pane().textContent).toContain('取消したことを、直接伝えてください。'))
    expect(pane().textContent).toContain('架空 栄子')
    expectReissue(pane().textContent, reissue)
    // 知らせは［閉じる］まで残る（読み直しでは消えない）
    fireEvent.click(within(pane()).getByRole('button', { name: '読み直す' }))
    await settle()
    expect(pane().textContent).toContain('取消したことを、直接伝えてください。')
    fireEvent.click(within(pane()).getByRole('button', { name: '閉じる' }))
    await waitFor(() => expect(pane().textContent).not.toContain('取消したことを、直接伝えてください。'))
  })

  it('引き受け待ちの依頼の取消では、伝える文を出さない。［やめる］では何も送らない', async () => {
    const calls = server({ nr: { 'e-1': state({ finalized: [finalized('A')] }) } })
    await start()
    const d = await cancelBy('A', /その他/)
    expect(d.textContent).not.toContain('直接伝えてください')
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(writes(calls, 'cancel')).toEqual([])
    expect(cancelOf('A')).not.toBeNull()
  })

  it('途中で記録が作られた（409 nutrition-request-has-records）：取消したと出さず、理由が分かる', async () => {
    server({ nr: { 'e-1': state({ finalized: [finalized('A', { acceptance })] }) }, write: (op) => (op === 'cancel' ? problem(409, 'nutrition-request-has-records') : undefined) })
    await start()
    const d = await cancelBy('A', /その他/)
    fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(document.body.textContent).toContain('栄養指導の記録があるため、取消できません'))
    expect(document.body.textContent).not.toMatch(/取消しました|取消にしました/)
  })

  it.each([
    ['通信が切れた', '取消されていなかった', false],
    ['通信が切れた', 'サーバーでは取消が終わっていた', true],
    ['500', '取消されていなかった', false],
    ['500', 'サーバーでは取消が終わっていた', true],
  ])('取消が途中で止まった（%s。%s）：取消したと出さず、確かめられなかったことを出し、［読み直す］で今の状態が分かる', async (how, _n, done) => {
    const st = state({ finalized: [finalized('A', { acceptance })] })
    server({
      nr: { 'e-1': st },
      write: (op) => {
        if (op !== 'cancel') return undefined
        if (done) {
          st.cancelled = st.finalized.map((r) => ({ ...r, cause: 'other', reason: '架空の理由', cancelledBy: doctor, cancelledAt: '2026-12-12T01:41:00Z' }))
          st.finalized = []
        }
        return how === '500' ? failed500() : Promise.reject(new TypeError('network'))
      },
    })
    await start()
    const d = await cancelBy('A', /その他/)
    fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(document.body.textContent).toMatch(/確かめられませんでした/))
    expect(document.body.textContent).not.toMatch(/取消しました|取消にしました/)
    // 窓が開いたままの作り（［取消されたか確かめる］と［やめる］）なら、閉じてから読み直す
    const still = screen.queryByRole('dialog')
    if (still !== null) fireEvent.click(within(still).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.body.textContent).not.toMatch(/取消しました|取消にしました/)
    fireEvent.click(within(pane()).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(tab().textContent).toBe(`依頼（下書き 0・確定 ${done ? 0 : 1}）`))
    await settle()
    if (done) {
      expect(cancelOf('A')).toBeNull()
      expect(pane().textContent).not.toContain('引き受け済み')
      expect(pane().textContent).toContain('取消')
    } else {
      expect(cancelOf('A')!.disabled).toBe(false)
      expect(pane().textContent).toContain('引き受け済み（記録なし）')
      expect(document.body.textContent).not.toMatch(/取消しました|取消にしました/)
    }
  })
})

describe('REQ-412-2・HZ-511・HZ-512 記録の確定との関係と、読めないとき（14.6・14.8）', () => {
  it('帯は止まる理由を1文にまとめ、面を開くボタンは最初に下書きのある面の1つだけ', async () => {
    server({ rx: 1, lab: 2, nr: { 'e-1': state({ myDrafts: [draftRow('D', { purpose: '下書きの目的' })] }) } })
    await start()
    expect(tab().textContent).toBe('依頼（下書き 1・確定 0）')
    await waitFor(() => expect(footer().textContent).toContain('先に、処方 1・検査 2・依頼 1 の下書きを確定か破棄してください'))
    expect(footer().textContent).toContain('依頼 1件（下書き）')
    expect(recordFinalize().hasAttribute('disabled')).toBe(true)
    const openers = within(footer()).getAllByRole('button', { name: /の面を開く$/ })
    expect(openers.map((b) => b.textContent)).toEqual(['処方の面を開く'])
  })

  it('依頼だけに下書きがあるときは、0の種類を書かず、［依頼の面を開く］で依頼の面が開く', async () => {
    server({ nr: { 'e-1': state({ otherDrafts: [{ nutritionRequestId: 'D', author: otherDoctor }] }) } })
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openExam(/架空 春子/)
    await waitFor(() => expect(footer().textContent).toContain('先に、依頼 1 の下書きを確定か破棄してください'))
    fireEvent.click(within(footer()).getByRole('button', { name: '依頼の面を開く' }))
    expect(tab().getAttribute('aria-selected')).toBe('true')
    // ほかの医師の下書きは、誰のものかを出す
    expect(orders().textContent).toContain('架空 三郎')
  })

  it.each([
    [['nutrition_request'], '依頼', /検査の指示の下書き/],
    [['lab_order'], '検査', /依頼 \d|依頼の下書き/],
    [['lab_order', 'nutrition_request'], '依頼', /ほかの指示の下書き/],
    [['unknown_kind'], 'ほかの指示の下書き', /検査の指示の下書き|依頼の下書き/],
  ])('記録の確定の 409 open-order-drafts は、kinds（%s）で文を分け、原因でない種類を案内しない', async (kinds, shown, wrong) => {
    const nr = { 'e-1': state() }
    const s: Server = { nr, lab: 0 }
    s.recordFinalize = () => {
      // 確定の間に、別の医師が下書きを作った
      if (kinds.includes('nutrition_request')) nr['e-1'].otherDrafts = [{ nutritionRequestId: 'D', author: otherDoctor }]
      if (kinds.includes('lab_order')) s.lab = 1
      return problem(409, 'open-order-drafts', { count: kinds.length, authors: [otherDoctor], kinds })
    }
    server(s)
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openExam(/架空 春子/)
    await within(orders()).findByRole('tab', { name: '依頼（下書き 0・確定 0）' })
    fireEvent.click(recordFinalize())
    const d = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(d.textContent).toMatch(/依頼/) // X2 に依頼の件数の行がある
    fireEvent.click(within(d).getByRole('button', { name: '確定する' }))
    const said = () => [...document.querySelectorAll('[role="alert"], [role="status"], footer, [role="dialog"]')].map((e) => e.textContent).join('／')
    await waitFor(() => expect(said()).toMatch(/下書き/))
    await waitFor(() => expect(said()).toContain(shown))
    expect(said()).not.toMatch(wrong)
  })

  it('依頼の一覧を読めないときは「依頼（読めません）」とし、0件と出さない', async () => {
    server({ list: () => json({ status: 500 }, 500) })
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openExam(/架空 春子/)
    expect(await within(orders()).findByRole('tab', { name: '依頼（読めません）' })).toBeTruthy()
    expect(footer().textContent).not.toMatch(/依頼 0/)
  })

  it('タブは 処方 → 検査 → 病名 → 依頼 → 次回の目安 の順。依頼の権限がなければタブを出さず、読みも送らない', async () => {
    const calls = server()
    await start()
    expect(within(orders()).getAllByRole('tab').map((t) => t.textContent.replace(/（.*$/, ''))).toEqual(['処方', '検査', '病名', '依頼', '次回の目安'])
    cleanup()
    calls.length = 0
    render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openExam(/架空 春子/)
    await within(orders()).findByRole('tab', { name: /^次回の目安/ })
    await settle()
    expect(within(orders()).queryByRole('tab', { name: /^依頼/ })).toBeNull()
    expect(listReads(calls)).toEqual([])
  })
})
