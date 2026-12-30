// #1507（リスクA）実装前の受入テスト：処方を作る・写す操作の応答が失われても、下書きが2件にならず、「作れなかった」と言い切らない。
// 実装より先に、実装者とは別に qa が書いた。いまの画面では落ちるものがある。架空の患者・職員・薬だけを使う。
// 見せ方の正本は #821 の画面の設計のコメント（6節「別チケット（4）」の表の1行目）。UI-5-6・UI-6-2・UI-7-6（docs/specs/ui-guidelines.md）、PU-12 の考え方。
//
// 設計から読み取ったこと（違うなら、設計か試験のどちらかを直す）：
//   (a) 「分かるまで別の行の［この処方を写す］は押せなくし」とあるので、同じ操作（同じ行の［この処方を写す］、または［新しい処方を書く］）は押せて、
//       もう一度押すと同じ requestId・同じ本文で確かめ直す（訂正を始める操作と同じ形。サーバーは同じ requestId に前の処方を返す）。
//   (b) 読み直した一覧に下書きが見つからないだけでは「作られていない」と決めない（要求が一覧の読みより後に届くことがある）。
//       分かったと言えるのは、下書きが一覧にある・作成が 2xx で返った・サーバーが同じ requestId を探した後の断り（409 encounter-cancelled など）のとき。
//   (c) ［前回の処方を写す］（写す元を見るだけ）は「下書きを作る操作」に数えない。押せても押せなくてもよいが、一覧を閉じた後に開き直せなければ同じ行を押せないので、押せるものとして書いた。
//   (d) 押せない理由の文は設計にない。ボタンの説明か処方の面のどこかに、確かめるまで押せないことが読めればよい（reasonShown）。
//   (e) 下書きが見つかって開いた後に、「確かめられませんでした」の知らせを残すか消すかは設計にないので、照らさない。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  card, disabled, drugX, drugY, drugZ, focused, hold, isCreate, isRxList, isSources, json, line, lost, NOW, openRx, p1, p1b, panel, patientBand, problem, rx, screenText, seen, serve, settle, show, squeeze, textOf, ver, visit, world,
  type Call, type Rx, type World, YESTERDAY, numberOf,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const UNKNOWN = '処方を作れたか確かめられませんでした。'
/** 作れたか分からないのに、作っていないと言い切る文。 */
const NOT_DONE = ['処方を作れませんでした', '処方は作っていません', '処方を作っていません', '保存していません']
const expectNotDenied = () => {
  for (const t of NOT_DONE) expect(screenText()).not.toContain(t)
}

/** 前の受診の処方が2件（X錠とY錠の処方、Z錠の処方）ある P1 と、同じ氏名・同じ読みの別の患者 P1'。本日の受付には処方がない。 */
const scene = (over: Partial<World> = {}): World =>
  world({
    visits: [
      visit(p1), visit(p1, { encounterId: 'e-old-a', serviceDate: YESTERDAY, status: 'settled' }), visit(p1, { encounterId: 'e-old-b', serviceDate: '2026-12-01', status: 'settled' }),
      visit(p1b), visit(p1b, { encounterId: 'e-old-c', serviceDate: YESTERDAY, status: 'settled' }),
    ],
    rxs: [
      rx(p1, 'rx-a', { encounterId: 'e-old-a' }),
      rx(p1, 'rx-b', { encounterId: 'e-old-b', versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] }),
      rx(p1b, 'rx-c', { encounterId: 'e-old-c', versions: [ver('rx-c', 1, { lines: [line(1, 'ZX0014', drugY)] })] }),
    ],
    ...over,
  })

// ---------- 操作 ----------

const button = (name: string) => within(panel()).getByRole<HTMLButtonElement>('button', { name })
const NEW = '新しい処方を書く'
const COPY = 'この処方を写す'
const newButton = () => button(NEW)
/** 写す元の一覧の、その薬の行の［この処方を写す］。 */
const copyButton = (drug: string) => {
  const row = within(panel()).getAllByRole('row').find((r) => textOf(r).includes(squeeze(drug)))
  if (row === undefined) throw new Error(`写す元に ${drug} の行がない`)
  return within(row).getByRole<HTMLButtonElement>('button', { name: COPY })
}
function press(b: HTMLElement, detail = 1) {
  b.focus()
  fireEvent.click(b, { detail })
}
async function openSources() {
  press(button('前回の処方を写す'))
  await waitFor(() => copyButton(drugX))
}

type Op = '写す' | '新しく書く'
const ops: Op[] = ['写す', '新しく書く']
const pressOp = (op: Op) => press(op === '写す' ? copyButton(drugX) : newButton())
const sameButton = (op: Op) => (op === '写す' ? copyButton(drugX) : newButton())
/** 別の下書きを作る操作（結果が分からない間は押せない）。 */
const otherButtons = (op: Op) => (op === '写す' ? [copyButton(drugZ), newButton()] : [copyButton(drugX), copyButton(drugZ)])

const drafts = (w: World) => w.rxs.filter((r) => r.draft !== null)
const creates = (calls: Call[]) => calls.filter(isCreate())
/** 面に開いている下書きのカードの数。 */
const openDrafts = () => within(panel()).queryAllByRole('button', { name: '内容を確かめて確定する' }).length

/** 画面を開き、写す元の一覧を出しておく。 */
async function start(w: World) {
  const calls = serve(w)
  show()
  await openRx()
  await openSources()
  expect(openDrafts()).toBe(0)
  expect(reasonShown(newButton()), '結果が分からなくなる前から、押せない理由が出ている').toBe(false)
  return calls
}

/** 確かめるまで押せないという理由が、ボタンの説明か処方の面で読める（「確かめられませんでした」の知らせだけでは数えない）。 */
function reasonShown(b: HTMLElement): boolean {
  const described = (b.getAttribute('aria-describedby') ?? '').split(/\s+/).map((id) => squeeze(document.getElementById(id)?.textContent)).join('')
  return /(確かめ|分か)[^。]*まで|押せません|写せません/.test(`${described}。${textOf(panel())}`.replaceAll(UNKNOWN, ''))
}

/** 結果が分からない間：別の下書きを作る操作は押せず、理由が読め、押しても要求が出ない。同じ操作は押せる。 */
async function expectLocked(op: Op, calls: Call[]) {
  const before = creates(calls).length
  for (const b of otherButtons(op)) {
    expect(disabled(b), `${b.textContent} が押せる`).toBe(true)
    expect(reasonShown(b), '押せない理由が読めない').toBe(true)
    press(b)
  }
  await settle()
  expect(creates(calls)).toHaveLength(before)
  expect(disabled(sameButton(op)), '同じ操作で確かめ直せない').toBe(false)
}

/** 下書きがサーバーに1件だけあり、面に開いている。 */
async function expectOneOpened(op: Op, w: World) {
  if (op === '写す') {
    await card(drugX)
    await card(drugY)
  }
  await waitFor(() => expect(openDrafts()).toBe(1))
  await settle()
  expect(openDrafts()).toBe(1)
  expect(drafts(w)).toHaveLength(1)
  expect(drafts(w)[0]).toMatchObject({ encounterId: 'e-p-1', copiedFrom: op === '写す' ? 'rx-a-v1' : null })
}
/** 送った作成の要求がどれも同じ requestId・同じ本文（確かめ直し）で、この受付・この患者のもの。 */
function expectSameRequest(calls: Call[], op: Op) {
  const sent = creates(calls)
  for (const c of sent) {
    expect(c.path).toBe('/api/encounters/e-p-1/prescriptions')
    expect(c.body).toEqual(sent[0].body)
  }
  expect(sent[0].body.patientId).toBe('p-1')
  expect(sent[0].body.copyFromVersionId).toBe(op === '写す' ? 'rx-a-v1' : undefined)
}

/** 答えが分からない返り方。 */
const unclear: [string, () => Response][] = [
  ['応答が届かない', lost],
  ['500', () => json({ title: 'x', status: 500 }, 500)],
  ['502（本文が JSON でない）', () => new Response('<html>Bad Gateway</html>', { status: 502 })],
  ['503 commit-outcome-unknown', () => problem(503, 'commit-outcome-unknown')],
  ['504', () => new Response('', { status: 504 })],
  ['読めない 200', () => new Response('<html></html>', { status: 200 })],
]
/** サーバーでは作られたが、答えが分からない。 */
const madeBut = (reply: () => Response) => ({ when: isCreate(), reply: (go: () => Response) => { go(); return reply() } })
/** サーバーには届いていない（作られていない）。 */
const notMade = (reply: () => Response = lost) => ({ when: isCreate(), reply })

describe('REQ-403・REQ-404-3・HZ-104 #1507 応答が失われた：サーバーでは作られていたとき、一覧を読み直して、その下書きを開く', () => {
  it.each(ops.flatMap((op) => unclear.map(([name, reply]): [Op, string, () => Response] => [op, name, reply])))('%s（%s）：「作れたか確かめられませんでした」と出し、読み直した一覧から下書きを1件だけ開く。「作れなかった」と言い切らない', async (op, _, reply) => {
    const w = scene()
    const calls = await start(w)
    const h = hold(isRxList(p1))
    w.hooks.push(madeBut(reply), h)
    const reads = calls.filter(isRxList(p1)).length
    pressOp(op)

    // 読み直しを待つ間に、もう知らせが読める
    await seen(UNKNOWN)
    expectNotDenied()
    await waitFor(() => expect(calls.filter(isRxList(p1)).length).toBeGreaterThan(reads))
    h.release()

    await expectOneOpened(op, w)
    expectNotDenied()
    expect(focused()).not.toBe(document.body)
    expectSameRequest(calls, op)
  })

  it.each(ops)('%s：下書きを開いた後は分かったものとして扱う。その下書きを破棄してから、もう一度同じ操作をすると、新しい requestId で作れる', async (op) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(madeBut(lost))
    pressOp(op)
    await expectOneOpened(op, w)
    fireEvent.click(button('下書きを破棄する'))
    fireEvent.click(within(await screen.findByRole('dialog', { name: '処方の下書きを破棄する' })).getByRole('button', { name: '破棄する' }))
    await seen('処方の下書きを破棄しました')
    expect(drafts(w)).toHaveLength(0)

    if (op === '写す') await openSources()
    await waitFor(() => expect(disabled(sameButton(op))).toBe(false))
    const before = creates(calls)
    pressOp(op)
    await expectOneOpened(op, w)
    expect(before.map((c) => c.body.requestId)).not.toContain(creates(calls).at(-1)!.body.requestId)
  })
})

describe('REQ-403・REQ-404-3・HZ-104 #1507 応答が失われた：読み直しても下書きが見つからない・読み直せないとき、分かるまで別の下書きを作らせない', () => {
  it.each(ops.flatMap((op) => unclear.map(([name, reply]): [Op, string, () => Response] => [op, name, reply])))('%s（%s。作られていない）：別の下書きを作る操作は押せず理由が出る。同じ操作をもう一度押すと、同じ requestId で送り、下書きは1件だけ', async (op, _, reply) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(notMade(reply))
    pressOp(op)
    await seen(UNKNOWN)
    await settle()
    expectNotDenied()
    expect(openDrafts()).toBe(0)
    expect(focused()).not.toBe(document.body)
    await expectLocked(op, calls)

    pressOp(op)
    await expectOneOpened(op, w)
    expectSameRequest(calls, op)
    // 分かった後は、別の下書きを作る操作も押せる
    await waitFor(() => expect(disabled(newButton())).toBe(false))
  })

  it.each(ops)('%s：一覧を読み直した後に、遅れてサーバーで作られた。もう一度押しても下書きは1件だけ', async (op) => {
    const w = scene()
    const calls = await start(w)
    let late = () => undefined as unknown
    w.hooks.push({ when: isCreate(), reply: (go) => { late = go; return lost() } })
    pressOp(op)
    await seen(UNKNOWN)
    await settle()
    expect(drafts(w)).toHaveLength(0)
    late()
    expect(drafts(w)).toHaveLength(1)
    await expectLocked(op, calls)
    pressOp(op)
    await expectOneOpened(op, w)
    expectSameRequest(calls, op)
  })

  it.each(ops)('%s：一覧の読み直しも失敗した。［読み直す］で読めて下書きがあれば開き、下書きは1件だけ', async (op) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(madeBut(() => problem(500, 'x')), { when: isRxList(p1), reply: () => problem(500, 'x') })
    pressOp(op)
    await seen(UNKNOWN)
    const again = await within(panel()).findByRole('button', { name: '読み直す' })
    expectNotDenied()
    press(again)
    await expectOneOpened(op, w)
    expectSameRequest(calls, op)
  })

  it.each(ops)('%s：一覧の読み直しも失敗し、［読み直す］で読めたが下書きがない。知らせが消えても、別の下書きを作る操作は止めたまま、同じ操作は同じ requestId で送る', async (op) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(notMade(), { when: isRxList(p1), reply: lost })
    pressOp(op)
    press(await within(panel()).findByRole('button', { name: '読み直す' }))
    await waitFor(() => newButton())
    if (within(panel()).queryAllByRole('button', { name: COPY }).length === 0) await openSources()
    await settle()
    expectNotDenied()
    await expectLocked(op, calls)
    pressOp(op)
    await expectOneOpened(op, w)
    expectSameRequest(calls, op)
  })

  it.each(ops)('%s：写す元の一覧を閉じて開き直しても、別の下書きを作る操作は止めたまま、同じ操作は同じ requestId で送る', async (op) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(notMade())
    pressOp(op)
    await seen(UNKNOWN)
    await settle()
    press(button('やめる'))
    expect(disabled(newButton())).toBe(op === '写す')
    await openSources()
    await expectLocked(op, calls)
    pressOp(op)
    await expectOneOpened(op, w)
    expectSameRequest(calls, op)
  })

  it('写す：読み直した一覧に、別の画面で作った別の下書き（写しでない）があっても、写した下書きができたとは扱わない。写しは1件だけになる', async () => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(notMade())
    // 同じ医師が別のタブで書き始めた空の下書き
    const other: Rx = rx(p1, 'rx-tab2', { versions: [], draft: { versionNumber: 1, attemptNumber: 1, revision: 1, reason: null, dispensing: 'outside', lines: [], requestId: 'req-tab2', createdAt: '2026-12-23T01:44:00Z' } })
    w.rxs.push(other)
    pressOp('写す')
    await seen(UNKNOWN)
    await waitFor(() => expect(openDrafts()).toBe(1))
    await expectLocked('写す', calls)
    pressOp('写す')
    await waitFor(() => expect(openDrafts()).toBe(2))
    await settle()
    expect(drafts(w).map((r) => r.copiedFrom)).toEqual([null, 'rx-a-v1'])
    expectSameRequest(calls, '写す')
  })

  it.each(ops)('%s：作られた後に、読み直せないまま別の画面で破棄されていた。もう一度押して 200 が返ったら分かったものとして止めを外し、次の操作は新しい requestId で作れる', async (op) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(madeBut(lost), { when: isRxList(p1), reply: lost })
    pressOp(op)
    const again = await within(panel()).findByRole('button', { name: '読み直す' })
    drafts(w)[0].draft = null
    press(again)
    await waitFor(() => newButton())
    if (within(panel()).queryAllByRole('button', { name: COPY }).length === 0) await openSources()
    pressOp(op) // 200（破棄された処方）
    await waitFor(() => expect(creates(calls)).toHaveLength(2))
    await settle()
    expectSameRequest(calls, op)
    expect(openDrafts()).toBe(0)
    expect(screenText()).not.toMatch(/処方を(作りました|写しました)/)
    expect(disabled(newButton())).toBe(false)

    press(newButton())
    await waitFor(() => expect(openDrafts()).toBe(1))
    expect(creates(calls)[2].body.requestId).not.toBe(creates(calls)[0].body.requestId)
    expect(drafts(w)).toHaveLength(1)
  })
})

describe('REQ-404-3・HZ-104・UI-5-6 #1507 二度押し', () => {
  it.each(ops)('%s：作成の応答を待つ間に、同じ操作と別の下書きを作る操作を押しても、違う作成の要求は出ず（送り直すとしても同じ requestId・同じ本文だけ）、下書きは1件だけ', async (op) => {
    const w = scene()
    const calls = await start(w)
    const h = hold(isCreate())
    w.hooks.push(h)
    const buttons = [sameButton(op), ...otherButtons(op)]
    pressOp(op)
    await waitFor(() => expect(creates(calls)).toHaveLength(1))
    for (const b of buttons) press(b)
    await settle()
    const [first, ...rest] = creates(calls)
    for (const c of rest) expect(c.body).toEqual(first.body) // 送るとしても、同じ要求だけ
    h.release()
    await expectOneOpened(op, w)
  })

  it('新しく書く：応答が失われた後、続けて2回押した。1回目で下書きが開いた直後（100ミリ秒）に2回目が届いても、下書きは1件だけ', async () => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(notMade())
    pressOp('新しく書く')
    await seen(UNKNOWN)
    await settle()
    press(newButton())
    await waitFor(() => expect(openDrafts()).toBe(1))
    await settle(100)
    press(newButton(), 2)
    await settle(100)
    await expectOneOpened('新しく書く', w)
    expectSameRequest(calls, '新しく書く')
  })
})

describe('REQ-403・REQ-404-3・HZ-104・UI-6-2 #1507 断られたときの知らせ', () => {
  type Refusal = [string, (w: World) => void, string, boolean]
  const refuse = (status: number, type: string) => (w: World) => void w.hooks.push({ when: isCreate(), reply: () => problem(status, type) })
  /** 最初の送信が断られた（作られていないと分かる）。最後の値は、断られた後も別の操作を続けられるか。文は今の画面のまま（prescriptions-ui.md 6節）。 */
  const refusals: Refusal[] = [
    ['409 copy-source-not-current', refuse(409, 'copy-source-not-current'), '選んだ処方は、選んでから写すまでの間に訂正・取消されました。一覧を読み直しました。', true],
    ['409 encounter-cancelled', (w) => void (w.visits[0].status = 'cancelled'), '処方は作っていません。この受付は取り消されています', false],
    ['409 encounter-examination-finished', (w) => void (w.visits[0].status = 'examination_finished'), '記録が確定したため、この受付に処方を足せません。', false],
    ['409 copy-source-mismatch', refuse(409, 'copy-source-mismatch'), 'この画面は、開いている患者・受付と合いません。処方は作っていません。受付一覧から開き直してください。', false],
    ['409 prescription-context-mismatch', refuse(409, 'prescription-context-mismatch'), 'この画面は、開いている患者・受付と合いません。', false],
    ['403', (w) => void w.hooks.push({ when: isCreate(), reply: () => problem(403, 'forbidden') }), '処方を書く権限がありません。', true],
    ['符号のない 400', (w) => void w.hooks.push({ when: isCreate(), reply: () => json({ status: 400 }, 400) }), '処方を作れませんでした。', true],
    ['429', (w) => void w.hooks.push({ when: isCreate(), reply: () => new Response('', { status: 429 }) }), '処方を作れませんでした。', true],
  ]
  it.each(refusals)('最初の送信が断られた（%s）：今までどおり理由を出し、「確かめられませんでした」と書かない。下書きはできず、送り直さず、止まるもののほかは別の操作を続けられる', async (_, change, text, goesOn) => {
    const w = scene()
    const calls = await start(w)
    change(w)
    pressOp('写す')
    await seen(text)
    await settle()
    expect(screenText()).not.toContain('確かめられませんでした')
    expect(creates(calls)).toHaveLength(1)
    expect(drafts(w)).toHaveLength(0)
    if (!goesOn) return
    await waitFor(() => expect(disabled(copyButton(drugZ))).toBe(false))
    press(copyButton(drugZ))
    await card(drugZ)
    expect(drafts(w).map((r) => r.copiedFrom)).toEqual(['rx-b-v1'])
  })

  // サーバーは、同じ requestId の処方を探した後にこの4つを返す（Issue1507CreateReplayTests）。確かめ直しで返ったなら、最初の送信では作られていない
  const decided: [string, (w: World) => void, string][] = [
    ['409 copy-source-not-current', (w) => void w.rxs[0].versions.push(ver('rx-a', 2)), '選んだ処方は、選んでから写すまでの間に訂正・取消されました。'],
    ['404 copy-source-not-found', refuse(404, 'copy-source-not-found'), '処方を作れませんでした。'],
    ['409 encounter-cancelled', (w) => void (w.visits[0].status = 'cancelled'), '処方は作っていません。この受付は取り消されています'],
    ['409 encounter-examination-finished', (w) => void (w.visits[0].status = 'examination_finished'), '記録が確定したため、この受付に処方を足せません。'],
  ]
  it.each(decided)('応答が失われた後の確かめ直しが断られ、作られていないと分かった（%s）：今までどおり理由を出し、下書きはない', async (code, change, text) => {
    const w = scene()
    const calls = await start(w)
    w.hooks.push(notMade())
    pressOp('写す')
    await seen(UNKNOWN)
    await settle()
    change(w)
    pressOp('写す')
    await seen(text)
    await settle()
    expectSameRequest(calls, '写す')
    expect(screenText()).not.toContain(UNKNOWN)
    expect(drafts(w)).toHaveLength(0)
    if (!code.includes('copy-source')) return
    // 止めが外れ、別の行を写せる（元の行が一覧から消えても、手が止まったままにならない）
    await waitFor(() => expect(disabled(copyButton(drugZ))).toBe(false))
    press(copyButton(drugZ))
    await card(drugZ)
    expect(drafts(w).map((r) => r.copiedFrom)).toEqual(['rx-b-v1'])
  })

  // サーバーか手前の仕組みが、同じ requestId の処方を探す前に返す断り。最初の送信で作られたかは、まだ分からない。最後の値は、もう一度同じ操作を押せるか
  const undecided: [string, () => Response, boolean][] = [
    ['応答が届かない', lost, true],
    ['500', () => problem(500, 'x'), true],
    ['符号のない 400（偽造リクエスト対策など）', () => json({ status: 400 }, 400), true],
    ['429', () => new Response('', { status: 429 }), true],
    ['403', () => problem(403, 'forbidden'), false],
    ['404 not-found', () => problem(404, 'not-found'), false],
    ['409 prescription-context-mismatch', () => problem(409, 'prescription-context-mismatch'), false],
  ]
  it.each(undecided)('応答が失われた後の確かめ直しの答えが %s：「作っていない」と言い切らず、別の下書きを作る操作は止めたまま。下書きは1件より増えない', async (_, reply, retry) => {
    const w = scene()
    const calls = await start(w)
    // 最初の送信は、一覧を読み直した後にサーバーで作られた
    let late = () => undefined as unknown
    w.hooks.push({ when: isCreate(), reply: (go) => { late = go; return lost() } })
    pressOp('写す')
    await seen(UNKNOWN)
    await settle()
    // 確かめ直しの後の読み直しでは、まだ見つからない（見つかれば下書きが開くだけになり、言い切らないことを確かめられない）
    w.hooks.push({ when: isCreate(), reply })
    pressOp('写す')
    await waitFor(() => expect(creates(calls)).toHaveLength(2))
    await settle(60)
    expectNotDenied()
    for (const b of within(panel()).queryAllByRole('button', { name: COPY }).filter((x) => x !== copyButton(drugX))) {
      expect(disabled(b)).toBe(true)
      press(b)
    }
    expect(disabled(newButton())).toBe(true)
    press(newButton())
    await settle()
    expect(creates(calls)).toHaveLength(2)
    late()
    if (!retry) return
    pressOp('写す')
    await expectOneOpened('写す', w)
    expectSameRequest(calls, '写す')
  })
})

describe('HZ-006・HZ-007・PU-3 #1507 結果が分からない作成を、別の患者に当てない', () => {
  it.each([['応答が失われた', lost], ['作れた', null]] as const)("作成の応答を待つ間に、同じ読みの別の患者 P1' を開いた。%s応答が届いても、P1' の面に知らせも下書きも出ず、P1 の読み直しも送らず、P1' の処方は新しい requestId・P1' の患者IDで作れる", async (_, reply) => {
    const w = scene()
    const calls = await start(w)
    let release!: () => void
    const gate = new Promise<void>((r) => (release = r))
    w.hooks.push({ when: isCreate(p1), reply: async (go) => { const made = go(); await gate; return reply === null ? made : reply() } })
    pressOp('写す')
    await waitFor(() => expect(creates(calls)).toHaveLength(1))
    await openRx(p1b)
    const before = calls.length
    release()
    await settle(100)
    expect(calls.slice(before).filter((c) => c.path.includes('/e-p-1/'))).toEqual([])
    expect(patientBand().textContent).toContain(numberOf(p1b))
    expect(screenText()).not.toContain('確かめられませんでした')
    expect(openDrafts()).toBe(0)
    expect(textOf(panel())).not.toContain(squeeze(drugX))

    expect(disabled(newButton())).toBe(false)
    press(newButton())
    await waitFor(() => expect(openDrafts()).toBe(1))
    const [first, second] = creates(calls)
    expect(second.path).toBe('/api/encounters/e-p-2/prescriptions')
    expect(second.body.patientId).toBe('p-2')
    expect(second.body.requestId).not.toBe(first.body.requestId)
    expect(drafts(w).map((r) => r.encounterId)).toEqual(['e-p-1', 'e-p-2'])
  })

  it("P1 の作成の結果が分からないまま P1' を開くと、P1' の写す操作は止まっていない。P1 を開き直すと、できていた下書きが1件だけ出る", async () => {
    const w = scene()
    const calls = await start(w)
    let late = () => undefined as unknown
    w.hooks.push({ when: isCreate(p1), reply: (go) => { late = go; return lost() } })
    pressOp('写す')
    await seen(UNKNOWN)
    await settle()
    late()
    await openRx(p1b)
    expect(screenText()).not.toContain(UNKNOWN)
    press(button('前回の処方を写す'))
    await waitFor(() => copyButton(drugY))
    expect(disabled(copyButton(drugY))).toBe(false)
    expect(disabled(newButton())).toBe(false)
    await openRx(p1)
    await expectOneOpened('写す', w)
    expect(creates(calls)).toHaveLength(1)
  })
})

describe('REQ-404-3・HZ-104 #1507 操作と失敗の順番を入れ替えても、結果の分からない作成が残る間は、新しい作成を送らない', () => {
  // 種 1507・2028。作成の答え（作れた／作られたが分からない／作られていなくて分からない）と、一覧の読み（読める／読めない）を乱数で選ぶ
  it.each([1507, 2028])('種 %i：45回の操作のどの順番でも成り立つ（写す2件・新しく書く・読み直す）', async (seed) => {
    let state = seed
    const next = (n: number) => {
      state = (state + 0x6d2b79f5) | 0
      let t = Math.imul(state ^ (state >>> 15), 1 | state)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return ((t ^ (t >>> 14)) >>> 0) % n
    }
    const w = scene()
    serve(w)
    /** 作成の要求ごとの、本文と、画面が結果を知ったか。 */
    const sent = new Map<string, { copyFrom: unknown; known: boolean }>()
    const log: string[] = []
    const broken: string[] = []
    const count: Record<string, number> = {}
    const add = (k: string) => (count[k] = (count[k] ?? 0) + 1)
    const inner = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = new URL(String(input), 'http://localhost').pathname
      if (path !== '/api/encounters/e-p-1/prescriptions') return inner(input, init)
      if (init?.method !== 'POST') {
        const r = await inner(input, init)
        if (r.ok) {
          const text = await r.clone().text()
          for (const made of w.rxs) if (made.made !== undefined && text.includes(`"${made.id}"`)) sent.get(made.made.requestId)!.known = true
        }
        return r
      }
      const body = JSON.parse(init.body as string) as { requestId: string; copyFromVersionId?: string }
      for (const [id, s] of sent) if (id !== body.requestId && !s.known) broken.push(`結果の分からない作成があるのに、新しい作成を送った：${log.join('、')}`)
      const before = sent.get(body.requestId)
      if (before !== undefined && before.copyFrom !== body.copyFromVersionId) broken.push(`同じ requestId で違う内容を送った：${log.join('、')}`)
      if (before === undefined) sent.set(body.requestId, { copyFrom: body.copyFromVersionId, known: false })
      const fate = next(5)
      const name = ['作れた', '作れた', '作れたが応答なし', '作れたが500', '届かない'][fate]
      log.push(name)
      add(name)
      if (fate === 4) return lost()
      const r = await inner(input, init)
      if (fate === 2) return lost()
      if (fate === 3) return json({ status: 500 }, 500)
      if (r.ok) sent.get(body.requestId)!.known = true
      return r
    })
    show()
    await openRx()

    const unresolved = () => [...sent.values()].some((s) => !s.known)
    for (let i = 0; i < 45; i++) {
      const again = within(panel()).queryByRole('button', { name: '読み直す' })
      const copies = within(panel()).queryAllByRole('button', { name: COPY })
      // 次の一覧の読みを、ときどき失敗させる
      w.hooks = next(4) === 0 ? [{ when: isRxList(p1), reply: lost }] : []
      const wasUnresolved = unresolved()
      const posts = sent.size
      let did: string
      if (again !== null) {
        did = '読み直す'
        press(again)
      } else if (copies.length === 0) {
        did = next(3) === 0 ? NEW : '写す元を開く'
        press(did === NEW ? newButton() : button('前回の処方を写す'))
      } else {
        const which = next(3)
        did = which === 2 ? NEW : which === 0 ? 'Xを写す' : 'Zを写す'
        press(which === 2 ? newButton() : copyButton(which === 0 ? drugX : drugZ))
      }
      log.push(did)
      await settle(15)
      await waitFor(() => expect(textOf(panel())).not.toMatch(/読み込んでいます/))
      expect(broken, `種 ${seed}`).toEqual([])
      if (did !== '読み直す' && did !== '写す元を開く') {
        add(did)
        if (wasUnresolved && sent.size === posts && unresolved()) add('分からないまま')
      }
      // 作った下書きの数だけ、処方がある（1つの要求で2件にならない）
      expect(w.rxs.filter((r) => r.made !== undefined).length, `種 ${seed}：${log.join('、')}`).toBeLessThanOrEqual(sent.size)
      // 結果が分かった下書きは、別の画面で破棄したことにする（面が下書きで埋まらないように）
      if (!unresolved()) for (const r of drafts(w)) r.draft = null
    }
    for (const k of ['作れた', '作れたが応答なし', '作れたが500', '届かない', 'Xを写す', 'Zを写す', NEW, '分からないまま']) expect(count[k] ?? 0, `種 ${seed}：「${k}」が一度も起きていない（${JSON.stringify(count)}）`).toBeGreaterThan(0)
  }, 60000)
})

describe('#1507 写す元の一覧の読みは、作成の結果と混ぜない', () => {
  it('写す元の一覧が読めないときは、今までどおりの文を出し、「作れたか確かめられませんでした」と書かない', async () => {
    const w = scene()
    serve(w)
    show()
    await openRx()
    w.hooks.push({ when: isSources, reply: lost })
    press(button('前回の処方を写す'))
    await seen('写す元を読み込めませんでした。')
    expect(screenText()).not.toContain('処方を作れたか')
    expect(disabled(newButton())).toBe(false)
  })
})
