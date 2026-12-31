// #821(2)（リスクA）の受入テスト（実装前。テスト担当）：検査の面。
// 正本：#821 のコメント【画面の設計】（2026-12-30）の3節・7節・8節、docs/specs/lab-orders-ui.md 4節・6節、ui-guidelines.md UI-2-6・UI-4-1・UI-6-10・UI-7-6、visual-design.md VD-5-1・VD-5-14。
// 操作の列（保存・確定の重さと並び、段の数、横のはみ出し）は #821(1) の受入テスト（panelLayout・prescription-panel-layout）が確かめるので、ここでは重ねない。
// 札は、状態の文字と、共通の札が持つ種類（data-state）で照らす。ボタンが共通部品かは data-variant で照らす。見た目（枠・地の色）はここでは確かめない。
// 画面の試験には Pending を外から外す仕組みがないので、実装前に落ちる試験は PR の本文に一覧にした。架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PermissionContext } from '../auth/permissions'
import type { PatientDetail } from '../patients/api'
import { ExamScreen } from '../records/ExamScreen'
import { LabOrderPanel } from './LabOrderPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー（lab-orders-and-nutrition-requests.md 7節の形。指示の状態と版を覚え、患者・受付・版が違えば本物と同じ符号で断る） ----

type Json = Record<string, unknown>
type State = 'draft' | 'finalized' | 'cancelled'
/** visit：指示を出した受付（e-1 が開いている受付、e-old が前の受付）。test：その指示だけに入っている検査の名前。 */
type Order = { readonly id: string; readonly visit: 'e-1' | 'e-old'; readonly test: string; state: State; revision: number; destination: 'outside' | 'inside'; reason: string; bad?: string }

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-04T01:30:00Z'
const letters = ['ア', 'イ', 'ウ', 'エ', 'オ', 'カ', 'キ', 'ク', 'ケ']
const tests = letters.map((l, i) => ({ releaseId: 'rel-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: `ZL000${i + 1}`, name: `架空検査${l}`, nameKana: '', specimen: 'blood' }))
const COMMON = '架空検査ケ'

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const lost = (): Response => {
  throw new TypeError('network')
}

const make = (id: string, test: string, state: State, visit: Order['visit'] = 'e-1'): Order => ({ id, test, state, visit, revision: 1, destination: 'outside', reason: state === 'cancelled' ? `架空の理由${id}` : '' })
const draft = (id: string, test: string) => make(id, test, 'draft')
const finalized = (id: string, test: string) => make(id, test, 'finalized')
const cancelled = (id: string, test: string) => make(id, test, 'cancelled')
const earlier = (id: string, test: string) => make(id, test, 'finalized', 'e-old')

function serve(orders: Order[]) {
  type Kind = 'list' | 'draft' | 'finalize' | 'cancel'
  const sent: { readonly kind: Kind; readonly id: string; readonly body: Json }[] = []
  /** 次の答えの差し替え（書き込まない）。1つの要求が1つを使う。 */
  const answers: Record<Kind, (() => Response | Promise<Response>)[]> = { list: [], draft: [], finalize: [], cancel: [] }
  const items = (o: Order) =>
    [o.test, COMMON].map((name, i) => {
      const t = tests.find((x) => x.name === name)!
      return { itemNo: i + 1, releaseId: t.releaseId, code: t.code, name, source: t.source, version: t.version, specimen: t.specimen, availability: o.bad === name ? 'unavailable' : 'ok' }
    })
  const content = (o: Order) => ({ timing: 'next_visit', scheduledOn: null, destination: o.destination, items: items(o) })
  const version = (o: Order) => ({ labOrderId: o.id, versionId: `${o.id}-v1`, versionNumber: 1, author: doctor, finalizedAt: at, progress: 'Ordered', authoredByMe: true, ...content(o) })
  const list = () => ({
    encounterId: 'e-1', patientId: 'p-1', otherDrafts: [],
    myDrafts: orders.filter((o) => o.state === 'draft').map((o) => ({ labOrderId: o.id, versionNumber: 1, revision: o.revision, lastDraftedAt: at, complete: o.bad === undefined, ...content(o) })),
    finalized: orders.filter((o) => o.state === 'finalized' && o.visit === 'e-1').map(version),
    due: orders.filter((o) => o.state === 'finalized' && o.visit === 'e-old').map((o) => ({ ...version(o), orderEncounterId: 'e-old', orderedOn: '2026-11-06' })),
    cancelled: orders.filter((o) => o.state === 'cancelled' && o.visit === 'e-1').map((o) => ({ ...version(o), cancelledBy: doctor, cancelledAt: at, cause: 'other', reason: o.reason })),
  })
  const write = (kind: Kind, o: Order, body: Json): Response => {
    if (body.patientId !== 'p-1' || body.encounterId !== o.visit) return problem(409, 'lab-order-context-mismatch')
    if (kind === 'cancel') {
      if (o.state !== 'finalized') return problem(409, o.state === 'cancelled' ? 'already-cancelled' : 'lab-order-not-finalized')
      if (body.expectedVersionId !== `${o.id}-v1`) return problem(409, 'lab-order-version-conflict')
      o.state = 'cancelled'
      o.reason = String(body.reason)
      return reply({ labOrderId: o.id, cancelledAt: at })
    }
    if (o.state !== 'draft') return problem(409, 'draft-already-finalized')
    if (body.expectedRevision !== o.revision) return problem(409, 'draft-revision-conflict', { lastDraftedAt: at })
    if (kind === 'finalize') {
      o.state = 'finalized'
      return reply({ labOrderId: o.id, versionId: `${o.id}-v1`, finalizedAt: at, encounterStatus: 'in_examination' })
    }
    o.revision++
    o.destination = body.destination as Order['destination']
    return reply({ revision: o.revision, lastDraftedAt: at, complete: true, availability: [] })
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      if (url === '/api/encounters/e-1/lab-orders') {
        sent.push({ kind: 'list', id: 'e-1', body })
        return (answers.list.shift() ?? (() => reply(list())))()
      }
      const [, id, kind] = /^\/api\/lab-orders\/([^/]+)\/(draft|finalize|cancel)$/.exec(url) ?? []
      if (kind === 'draft' || kind === 'finalize' || kind === 'cancel') {
        sent.push({ kind, id, body })
        return (answers[kind].shift() ?? (() => write(kind, orders.find((o) => o.id === id)!, body)))()
      }
      if (url === '/api/lab-sets' && server.setsFail) return problem(500, 'internal-error')
      if (url === '/api/lab-sets') return reply({ sets: [{ setId: 'set-1', name: '架空のセット', items: [{ code: 'ZL0001', releaseId: 'rel-1', name: '架空検査ア', specimen: 'blood', availability: 'ok' }] }] })
      if (url.startsWith('/api/order-masters/lab-tests?')) return reply({ items: tests })
      if (url === '/api/encounters/e-1')
        return reply({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-04', acceptedAt: at, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [] })
      if (url === '/api/encounters/e-1/records') return reply({ encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], finalizedVersions: [], myDrafts: [] })
      return new Response('', { status: 404 })
    }),
  )
  const server = { orders, answers, sent, setsFail: false, of: (kind: Kind) => sent.filter((s) => s.kind === kind) }
  return server
}

// ---- 画面の操作 ----

/** 応答と描画が落ち着くまで待つ（描画は act の終わりに進むので、短い act に分ける）。 */
const settle = async () => {
  for (let i = 0; i < 8; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 0))))
}
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const encounterLine = '本日 09:02 受付　内科　担当 架空 一郎　再診'
async function open(orders: Order[], prepare: (server: ReturnType<typeof serve>) => void = () => undefined) {
  const server = serve(orders)
  prepare(server)
  render(
    <LabOrderPanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine={encounterLine}
      onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
    />,
  )
  await settle()
  return server
}

const squeeze = (text: string | null | undefined) => (text ?? '').replace(/\s+/g, '')
const page = () => squeeze(document.body.textContent)
const press = async (el: HTMLElement) => {
  expect(el.matches(':disabled') || el.getAttribute('aria-disabled') === 'true', `［${el.textContent}］が押せない`).toBe(false)
  fireEvent.click(el)
  await settle()
}
const button = (scope: HTMLElement, name: string) => within(scope).getByRole<HTMLButtonElement>('button', { name })

const draftCards = () => screen.queryAllByRole('article', { name: /^検査の指示\d+\s*下書き/ })
const finalizedCards = () => screen.queryAllByRole('article', { name: /確定した検査の指示\d+/ })
const cancelledCards = () => screen.queryAllByRole('article').filter((a) => squeeze(a.textContent).includes('取消した検査の指示です'))
const earlierItems = () => screen.queryAllByRole('listitem').filter((li) => squeeze(li.textContent).startsWith('指示の日'))
const has = (test: string) => (el: HTMLElement) => squeeze(el.textContent).includes(test)
function only(cards: HTMLElement[], test: string): HTMLElement {
  const found = cards.filter(has(test))
  expect(found, `「${test}」のカードが1つでない`).toHaveLength(1)
  return found[0]
}
/** 要素の中の共通の札（種類・文字）。 */
const labels = (el: ParentNode) => [...el.querySelectorAll('[data-state]')].map((x) => [x.getAttribute('data-state'), squeeze(x.textContent)])

const CONFIRM = '内容を確かめて確定する'
const confirmDialog = () => screen.findByRole('dialog', { name: '検査の指示を確定する' })
const cancelDialog = () => screen.findByRole('dialog', { name: '検査の指示を取消にする' })
async function openConfirm(test: string) {
  await press(button(only(draftCards(), test), CONFIRM))
  return confirmDialog()
}
async function openCancel(scope: HTMLElement) {
  await press(button(scope, '取消にする'))
  return cancelDialog()
}
function fill(d: HTMLElement, reason = '架空の理由：入れ間違えた') {
  fireEvent.click(within(d).getAllByRole('radio')[1])
  fireEvent.change(within(d).getByRole('textbox', { name: /取消の理由/ }), { target: { value: reason } })
}

const [A, B, C, D, E, F, G] = tests.map((t) => t.name)

describe('#821(2) 検査のカードの状態の札（UI-4-1、VD-2-6。HZ-507・HZ-508 のうち、下書き・確定・取消の見分け）', () => {
  it('下書きは「下書き」、確定は「確定」、取消は「取消」の共通の札を、それぞれのカードだけに出す。最後に保存した時刻と、確定した人・取消した人の文も残る', async () => {
    await open([draft('lo-1', A), draft('lo-2', B), finalized('lo-3', C), cancelled('lo-4', D)])
    for (const [test, n] of [[A, 1], [B, 2]] as const) {
      const card = only(draftCards(), test)
      expect(labels(card)).toEqual([['draft', '下書き']])
      expect(squeeze(card.textContent)).toMatch(new RegExp(`^検査の指示${n}下書き（最後に保存10:30）`))
    }
    const fixed = only(finalizedCards(), C)
    expect(labels(fixed)).toEqual([['confirmed', '確定']])
    expect(squeeze(fixed.textContent)).toContain('確定：架空一郎')
    expect(cancelledCards()).toHaveLength(1)
    expect(labels(cancelledCards()[0])).toEqual([['voided', '取消']])
    expect(squeeze(cancelledCards()[0].textContent)).toContain('有効な指示ではありません（取消：架空一郎')
  })

  it('前の受付で出した指示に、下書き・取消の札を出さない。「確定」の文字と指示の日は残る', async () => {
    await open([earlier('lo-5', E)])
    const item = only(earlierItems(), E)
    expect(labels(item).filter(([kind]) => kind === 'draft' || kind === 'voided')).toEqual([])
    expect(squeeze(item.textContent)).toContain('確定')
    expect(squeeze(item.textContent)).toContain('2026/11/06')
  })

  it('確定すると、その指示だけが確定の札になる。もう1つの下書きは下書きの札のまま', async () => {
    const server = await open([draft('lo-1', A), draft('lo-2', B)])
    await press(button(await openConfirm(A), '確定する'))
    expect(server.of('finalize').map((s) => s.id)).toEqual(['lo-1'])
    expect(labels(only(finalizedCards(), A))).toEqual([['confirmed', '確定']])
    expect(labels(only(draftCards(), B))).toEqual([['draft', '下書き']])
  })

  it('取消にすると、その指示だけが取消の札になる。もう1つの確定した指示は確定の札のまま', async () => {
    const server = await open([finalized('lo-1', A), finalized('lo-2', B)])
    const d = await openCancel(only(finalizedCards(), A))
    fill(d)
    await press(button(d, '取消にする'))
    expect(server.of('cancel').map((s) => s.id)).toEqual(['lo-1'])
    expect(labels(cancelledCards()[0])).toEqual([['voided', '取消']])
    expect(finalizedCards()).toHaveLength(1)
    expect(labels(only(finalizedCards(), B))).toEqual([['confirmed', '確定']])
  })
})

/** 断られた・応答がない。窓が開いたままなら［やめる］で閉じてから、カードを見る。 */
const refusals: [string, () => Response][] = [
  ['応答がない', lost],
  ['503', () => problem(503, 'temporarily-unavailable')],
  ['403（権限がない）', () => problem(403, 'forbidden')],
  ['409（別の患者・受付）', () => problem(409, 'lab-order-context-mismatch')],
  ['409（受付が取り消された）', () => problem(409, 'encounter-cancelled')],
]
async function closeIfOpen() {
  const d = screen.queryByRole('dialog')
  if (d !== null) await press(button(d, 'やめる'))
}

describe('#821(2) 終わっていない確定・取消を、終わった札で見せない（HZ-507・HZ-508）', () => {
  it.each([...refusals, ['409（別の画面で保存された）', () => problem(409, 'draft-revision-conflict', { lastDraftedAt: at })] as (typeof refusals)[number]])(
    '確定の答えが%s：下書きの札のままで、確定の札はどこにも出ない',
    async (_, answer) => {
      const server = await open([draft('lo-1', A), draft('lo-2', B)])
      const d = await openConfirm(A)
      server.answers.finalize.push(answer)
      await press(button(d, '確定する'))
      expect(server.of('finalize')).toHaveLength(1)
      await closeIfOpen()
      expect(labels(only(draftCards(), A))).toEqual([['draft', '下書き']])
      expect(document.querySelectorAll('[data-state="confirmed"]')).toHaveLength(0)
      expect(page()).not.toContain('検査の指示を確定しました')
    },
  )

  it.each(refusals)('取消の答えが%s：確定の札のままで、取消の札はどこにも出ない', async (_, answer) => {
    const server = await open([finalized('lo-1', A), finalized('lo-2', B)])
    const d = await openCancel(only(finalizedCards(), A))
    fill(d)
    server.answers.cancel.push(answer)
    await press(button(d, '取消にする'))
    expect(server.of('cancel')).toHaveLength(1)
    await closeIfOpen()
    expect(labels(only(finalizedCards(), A))).toEqual([['confirmed', '確定']])
    expect(document.querySelectorAll('[data-state="voided"]')).toHaveLength(0)
    expect(page()).not.toContain('検査の指示を取消しました')
  })
})

describe('#821(2) 検査の面のボタンの作りと重さ（VD-5-1・VD-5-14、UI-2-6）', () => {
  /** 共通の Button で作っていないボタンの名前。 */
  const plain = (scope: ParentNode) => [...scope.querySelectorAll('button')].filter((b) => !b.hasAttribute('data-variant')).map((b) => b.textContent)
  const filled = (scope: ParentNode) => [...scope.querySelectorAll('button.primary, button[data-variant="primary"]')].map((b) => b.textContent)
  const variant = (scope: HTMLElement, name: string) => button(scope, name).dataset.variant

  it('下書き・確定・取消・前の受付の指示が並ぶ面：ボタンはすべて共通の部品で、塗りのボタンはない', async () => {
    await open([draft('lo-1', A), finalized('lo-3', C), cancelled('lo-4', D), earlier('lo-5', E)])
    expect(screen.getAllByRole('button').length).toBeGreaterThan(6)
    expect(plain(document)).toEqual([])
    expect(filled(document)).toEqual([])
  })

  it('取消の後の完了の知らせ・衝突・一覧とセットの読み込みの失敗で出るボタンも、共通の部品', async () => {
    const server = await open([draft('lo-1', A), finalized('lo-3', C), earlier('lo-5', E)], (s) => {
      s.setsFail = true
      s.answers.list.push(lost)
    })
    expect(plain(document)).toEqual([])
    await press(button(document.body, '読み直す'))
    button(only(draftCards(), A), '読み直す') // セットを読めなかったときの操作
    for (const scope of [only(finalizedCards(), C), only(earlierItems(), E)]) {
      const d = await openCancel(scope)
      fill(d)
      await press(button(d, '取消にする'))
      expect(plain(document)).toEqual([])
    }
    server.answers.finalize.push(() => problem(409, 'draft-revision-conflict', { lastDraftedAt: at }))
    await press(button(await openConfirm(A), '確定する'))
    button(only(draftCards(), A), '保存されている内容に切り替える')
    expect(plain(document)).toEqual([])
  })

  it('確定の窓：［確定する］は重い操作の形、［やめる］は通常の形で、塗りのボタンはない。結果が分からない後の［確定されたか確かめる］も重い操作の形', async () => {
    const server = await open([draft('lo-1', A)])
    const d = await openConfirm(A)
    expect(plain(d)).toEqual([])
    expect([variant(d, '確定する'), variant(d, 'やめる'), filled(d)]).toEqual(['heavy', 'normal', []])
    server.answers.finalize.push(lost)
    await press(button(d, '確定する'))
    expect([variant(d, '確定されたか確かめる'), plain(d), filled(d)]).toEqual(['heavy', [], []])
  })

  it('取消の窓：［取消にする］は重い操作の形、［やめる］は通常の形。結果が分からない後の［取消されたか確かめる］も重い操作の形', async () => {
    const server = await open([finalized('lo-1', A)])
    const d = await openCancel(only(finalizedCards(), A))
    expect(plain(d)).toEqual([])
    expect([variant(d, '取消にする'), variant(d, 'やめる'), filled(d)]).toEqual(['heavy', 'normal', []])
    fill(d)
    server.answers.cancel.push(lost)
    await press(button(d, '取消にする'))
    expect([variant(d, '取消されたか確かめる'), plain(d)]).toEqual(['heavy', []])
  })

  it('破棄の窓：ボタンは共通の部品で、塗りのボタンはない', async () => {
    await open([draft('lo-1', A)])
    await press(button(only(draftCards(), A), '下書きを破棄する'))
    const d = await screen.findByRole('dialog', { name: '検査の指示の下書きを破棄する' })
    expect([plain(d), filled(d)]).toEqual([[], []])
  })
})

describe('#821(2) 重い操作の確かめの窓の中身を減らさない（設計7節。HZ-503）', () => {
  const who = ['12340', '架空太郎', 'カクウタロウ', '1980/01/01', '男']

  it('確定の窓：患者・受付・検査の日・外注か院内か・検査がすべて出る。開いただけでは確定せず、2度押しでも送るのは1回', async () => {
    const server = await open([draft('lo-1', A), draft('lo-2', B)])
    const d = await openConfirm(B)
    const text = squeeze(d.textContent)
    for (const part of [...who, squeeze(encounterLine), '次回の受診時', '外注', B, COMMON]) expect(text).toContain(part)
    expect(text).not.toContain(A)
    expect(server.of('finalize')).toEqual([])
    const send = button(d, '確定する')
    fireEvent.click(send)
    fireEvent.click(send)
    await settle()
    expect(server.of('finalize').map((s) => [s.id, s.body.patientId, s.body.encounterId, s.body.expectedRevision])).toEqual([['lo-2', 'p-1', 'e-1', 1]])
  })

  it.each([
    ['この受付の指示', finalized('lo-1', A), () => finalizedCards(), squeeze(encounterLine)],
    ['前の受付の指示', earlier('lo-1', A), () => earlierItems(), '前の受付。今日の受付ではありません'],
  ] as const)('取消の窓（%s）：患者・受付・指示の中身がすべて出て、区分と理由がそろうまで押せない。2度押しでも送るのは1回', async (_, order, cards, visit) => {
    const server = await open([{ ...order }, finalized('lo-2', B)])
    const d = await openCancel(only(cards(), A))
    const text = squeeze(d.textContent)
    for (const part of [...who, visit, '次回の受診時', '外注', A, COMMON, '元に戻せません']) expect(text).toContain(part)
    expect(text).not.toContain(B)
    expect(button(d, '取消にする').disabled).toBe(true)
    fireEvent.click(within(d).getAllByRole('radio')[1])
    expect(button(d, '取消にする').disabled).toBe(true)
    fireEvent.change(within(d).getByRole('textbox', { name: /取消の理由/ }), { target: { value: '架空の理由' } })
    const send = button(d, '取消にする')
    expect(send.disabled).toBe(false)
    fireEvent.click(send)
    fireEvent.click(send)
    await settle()
    expect(server.of('cancel').map((s) => [s.id, s.body.patientId, s.body.encounterId, s.body.expectedVersionId, s.body.reason])).toEqual([['lo-1', 'p-1', order.visit, 'lo-1-v1', '架空の理由']])
  })
})

describe('#821(2) 前の受付で出した検査の指示の0件を1行にする（lab-orders-ui.md 4.1、UI-6-10）', () => {
  const LINE = 'この受付に当たる、前の受付で出した検査の指示'
  const NONE = `${LINE}はありません`
  const times = (text: string) => page().split(text).length - 1

  it('0件：「…はありません」の1行だけで、件数（0件）の見出しを重ねない', async () => {
    await open([draft('lo-1', A)])
    expect([times(NONE), times(LINE)]).toEqual([1, 1])
  })

  it('1件以上：件数の入った見出しがあり、「ありません」は出ない', async () => {
    await open([earlier('lo-1', A), earlier('lo-2', B)])
    expect(screen.getByRole('heading', { name: `${LINE}（2件）` })).toBeTruthy()
    expect(times(NONE)).toBe(0)
    expect(earlierItems()).toHaveLength(2)
  })

  it.each<[string, () => Response]>([
    ['応答がない', lost],
    ['500', () => problem(500, 'internal-error')],
    ['別の患者の一覧が返った', () => reply({ encounterId: 'e-1', patientId: 'p-2', myDrafts: [], otherDrafts: [], finalized: [], cancelled: [], due: [] })],
  ])('一覧を読めない（%s）：「ありません」と書かず、読み込めなかったことと［読み直す］を出す。読み直して0件なら1行になり、フォーカスを失わない', async (_, answer) => {
    await open([draft('lo-1', A)], (s) => s.answers.list.push(answer))
    expect(page()).toContain('検査の指示を読み込めませんでした')
    expect(page()).not.toContain('ありません')
    const again = button(document.body, '読み直す')
    act(() => again.focus())
    await press(again)
    expect([times(NONE), times(LINE)]).toEqual([1, 1])
    expect(document.activeElement, 'フォーカスが失われた').not.toBe(document.body)
  })

  it('最後の1件を取消した後：0件の1行になり、取消の完了の知らせは残ってフォーカスを受ける', async () => {
    await open([earlier('lo-1', A)])
    const d = await openCancel(only(earlierItems(), A))
    act(() => button(d, 'やめる').focus())
    fill(d)
    await press(button(d, '取消にする'))
    expect(times(NONE)).toBe(1)
    expect(page()).not.toContain(`${LINE}（0件）`)
    expect(page()).toContain('の受付で出した検査の指示を取消しました')
    expect(document.activeElement).not.toBe(document.body)
    expect(squeeze(document.activeElement?.textContent)).toContain('取消しました')
  })
})

describe('#821(2) #1500 の知らせとボタンの置き場を変えない（HZ-186 のうち、書いた内容を知らせなく消さない分）', () => {
  const SWITCH = '保存されている内容に切り替える'
  const before = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
  const inside = (card: HTMLElement) => within(card).getByRole<HTMLInputElement>('radio', { name: '院内' })

  it('下書き2件の一方の保存が、別の画面の保存と衝突した：切り替えのボタンはその下書きだけに、見出しと入力の間に出る。どちらの入力も残り、切り替えると、その下書きだけが保存された内容になる', async () => {
    const server = await open([draft('lo-1', A), draft('lo-2', B)])
    for (const test of [A, B]) fireEvent.click(inside(only(draftCards(), test)))
    server.answers.draft.push(() => problem(409, 'draft-revision-conflict', { lastDraftedAt: at }))
    await press(button(only(draftCards(), A), '下書きを保存する'))
    const [hit, other] = [only(draftCards(), A), only(draftCards(), B)]
    expect(within(other).queryByRole('button', { name: SWITCH })).toBeNull()
    const change = button(hit, SWITCH)
    expect(before(within(hit).getByRole('heading'), change)).toBe(true)
    expect(before(change, within(hit).getByRole('combobox', { name: '検査を足す' }))).toBe(true)
    expect([inside(hit).checked, inside(other).checked]).toEqual([true, true])
    await press(change)
    expect([inside(only(draftCards(), A)).checked, inside(only(draftCards(), B)).checked]).toEqual([false, true])
    expect(screen.queryByRole('button', { name: SWITCH })).toBeNull()
  })

  it('確定できたか分からないまま窓を閉じた：確かめるボタンはその下書きだけに、操作の列より前に出る。確かめるまで、その下書きは書けない', async () => {
    const server = await open([draft('lo-1', A), draft('lo-2', B)])
    const d = await openConfirm(A)
    server.answers.finalize.push(lost)
    await press(button(d, '確定する'))
    await closeIfOpen()
    const [hit, other] = [only(draftCards(), A), only(draftCards(), B)]
    expect(squeeze(hit.textContent)).toContain('確定できたかどうか、まだ確かめていません')
    expect(before(button(hit, '確定されたか確かめる'), button(hit, CONFIRM))).toBe(true)
    expect(within(other).queryByRole('button', { name: '確定されたか確かめる' })).toBeNull()
    expect([inside(hit).disabled, button(hit, CONFIRM).disabled, inside(other).disabled]).toEqual([true, true, false])
  })
})

describe('#821(2) 検査の行の印（UI-4-1）', () => {
  it('選び直しが要る検査の印は、その行だけに文字で出る。［行を消す］はその行だけを消す', async () => {
    await open([{ ...draft('lo-1', A), bad: COMMON }])
    const rowOf = (test: string) => only(within(only(draftCards(), A)).getAllByRole('row'), test)
    expect(squeeze(rowOf(COMMON).textContent)).toContain('選び直しが要る')
    expect(squeeze(rowOf(A).textContent)).not.toContain('選び直しが要る')
    await press(button(rowOf(COMMON), '行を消す'))
    const rest = within(only(draftCards(), A)).getAllByRole('row')
    expect([rest.filter(has(COMMON)).length, rest.filter(has(A)).length]).toEqual([0, 1])
  })
})

describe('#821(2) PR #1529 の申し送り：検査の下書きを保存できた後に、前の失敗の理由を残さない（UI-4-7）', () => {
  const LEFT = '保存できなかった入力があるため、状態を戻していません。'
  async function failRevert() {
    const server = serve([draft('lo-1', A)])
    render(
      <PermissionContext value={new Set(['appointment.manage'])}>
        <ExamScreen encounterId="e-1" patient={taro} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} onReopen={() => undefined} canPrescribe />
      </PermissionContext>,
    )
    await screen.findByRole('heading', { name: /診察　対象/ })
    await settle()
    await press(await screen.findByRole('tab', { name: /^検査/ }))
    server.answers.draft.push(() => problem(500, 'internal-error'), () => problem(500, 'internal-error'))
    fireEvent.click(within(only(draftCards(), A)).getByRole('radio', { name: '院内' }))
    await press(screen.getByRole('button', { name: '状態を戻す' }))
    expect(page()).toContain(LEFT)
    return server
  }

  it('検査の保存だけが失敗して［状態を戻す］が止まった：検査を保存できたら、その理由が消える', async () => {
    const server = await failRevert()
    server.answers.draft.length = 0
    await press(button(only(draftCards(), A), '下書きを保存する'))
    expect(server.orders[0].destination).toBe('inside')
    expect(page()).not.toContain('状態を戻していません')
  })

  it('もう一度保存しても失敗したら、その理由と入力は残る', async () => {
    const server = await failRevert()
    const saves = server.of('draft').length
    server.answers.draft = [() => problem(500, 'internal-error')]
    await press(button(only(draftCards(), A), '下書きを保存する'))
    expect(server.of('draft')).toHaveLength(saves + 1)
    expect(page()).toContain(LEFT)
    expect(within(only(draftCards(), A)).getByRole<HTMLInputElement>('radio', { name: '院内' }).checked).toBe(true)
  })
})

describe('#821(2) 押したカードの指示だけが確定・取消になる（操作の順番を乱数で入れ替える。HZ-503・HZ-507）', () => {
  /** 決まった種の乱数（0 以上 1 未満）。 */
  const randomOf = (seed: number) => () => (seed = (seed * 1664525 + 1013904223) % 4294967296) / 4294967296

  async function run(seed: number, withLabels: boolean) {
    const random = randomOf(seed)
    const server = await open([draft('lo-1', A), draft('lo-2', B), finalized('lo-3', C), finalized('lo-4', D), earlier('lo-5', E), earlier('lo-6', F), draft('lo-7', G)])
    const { orders } = server
    const done = { confirm: 0, cancelHere: 0, cancelEarlier: 0, giveUp: 0 }
    const log: string[] = []
    const cardOf = (o: Order) => only(o.state === 'draft' ? draftCards() : o.visit === 'e-1' ? finalizedCards() : earlierItems(), o.test)
    for (let step = 0; step < 40; step++) {
      const targets = orders.filter((o) => o.state !== 'cancelled')
      if (targets.length === 0) break
      const o = targets[Math.floor(random() * targets.length)]
      const giveUp = random() < 0.3
      const confirm = o.state === 'draft'
      log.push(`${giveUp ? 'やめる' : ''}${confirm ? '確定' : '取消'}:${o.id}`)
      const story = `種 ${seed}：${log.join(' → ')}`
      const d = confirm ? await openConfirm(o.test) : await openCancel(cardOf(o))
      const shown = squeeze(d.textContent)
      expect(orders.filter((x) => shown.includes(x.test)).map((x) => x.id), `窓の中身が違う。${story}`).toEqual([o.id])
      const count = server.sent.filter((s) => s.kind === 'finalize' || s.kind === 'cancel').length
      if (giveUp) {
        await press(button(d, 'やめる'))
        done.giveUp++
      } else {
        const reason = `架空の理由${o.id}`
        if (!confirm) fill(d, reason)
        await press(button(d, confirm ? '確定する' : '取消にする'))
        done[confirm ? 'confirm' : o.visit === 'e-1' ? 'cancelHere' : 'cancelEarlier']++
      }
      const writes = server.sent.filter((s) => s.kind === 'finalize' || s.kind === 'cancel')
      expect(writes, `送った数が違う。${story}`).toHaveLength(count + (giveUp ? 0 : 1))
      if (!giveUp) {
        const { id, kind, body } = writes[writes.length - 1]
        expect([id, kind, body.patientId, body.encounterId], `送った先が違う。${story}`).toEqual([o.id, confirm ? 'finalize' : 'cancel', 'p-1', o.visit])
        expect(o.state, `終わっていない。${story}`).toBe(confirm ? 'finalized' : 'cancelled')
      }
      // どの順番でも、画面のカードの状態は、サーバーの指示の状態と同じ
      for (const x of orders) {
        const places = {
          draft: draftCards().filter(has(x.test)),
          finalized: [...finalizedCards(), ...earlierItems()].filter(has(x.test)),
          cancelled: cancelledCards().filter(has(`架空の理由${x.id}`)),
        }
        const expected = { draft: 0, finalized: 0, cancelled: 0, [x.state]: x.state === 'cancelled' && x.visit === 'e-old' ? 0 : 1 }
        expect({ draft: places.draft.length, finalized: places.finalized.length, cancelled: places.cancelled.length }, `${x.id} の出る所が違う。${story}`).toEqual(expected)
        if (!withLabels || x.visit === 'e-old') continue
        const kind = { draft: 'draft', finalized: 'confirmed', cancelled: 'voided' }[x.state]
        expect(labels(places[x.state][0]).map(([k]) => k), `${x.id} の札が違う。${story}`).toEqual([kind])
      }
    }
    expect(Object.values(done).every((n) => n > 0), `起きていない操作がある：${JSON.stringify(done)}`).toBe(true)
    expect(orders.every((o) => o.state === 'cancelled')).toBe(true)
  }

  it.each([821, 1500])('種 %i：どのカードのボタンを押しても、窓・送った先・状態の変わる指示が、そのカードの指示と同じ', (seed) => run(seed, false))
  it.each([821, 1500])('種 %i：どの順番でも、札の種類が指示の状態と同じ', (seed) => run(seed, true))
})
