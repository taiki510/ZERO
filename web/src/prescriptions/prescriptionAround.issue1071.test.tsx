// #1071（リスクA）実装前の受入テスト：処方の訂正・取消のまわり（docs/specs/prescriptions-ui.md 14.9・14.11・14.13・14.15、PR #1077 の推奨 S1）。
//   書き手の閉じていない訂正の下書きの一覧、受付一覧の印、記録・病名の取消の後に残る処方の知らせ、処方の読みに付ける「開く理由」。
// 実装がまだないので、今は落ちる。
// 設計にないため決めた読み方：
//   (a) open-corrections の「同じ読みの患者あり」の印の名前は hasSameKana（受付一覧と同じ）。
//   (b) 記録の取消の後の「すべて取消」の今の文は、画面の文（「…処方が残っていると、受付はまだ取り消せません。」）と設計の引用（「処方が残るため、受付はまだ取り消せません」）で違うので、どちらでも通る形で照らす。
//   (c) 理由を求められたときの窓は、患者を開くときの今の窓（「この患者を開く理由を選んでください」）と同じものを使う（処方箋の画面 9.2 と同じ形）。
// 架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, cancelRx, card, clerk, disease, doctor2, draft, drugX, drugZ, expectIn, expectNotIn, focused, fillCancel, isCancel, isEncounter, isOpenList, isRxList, isSources, isVersions, line, nav, noDialog, NOW, numberOf, openCancel, openCorrectionConfirm, openExam, openReception,
  openRx, p1, p1b, panel, patientBand, physician, problem, reasonBox, record, rx, rxTab, screenText, seen, sendCancel, sendCorrection, serve, settle, show, squeeze, textOf, ver, visit, world, YESTERDAY,
  type Call, type World,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 3000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const NAV = '処方の訂正の下書き'
const navText = () => squeeze(within(nav()).queryAllByRole('button').map((b) => b.textContent).join('｜'))
async function openList() {
  fireEvent.click(await within(nav()).findByRole('button', { name: new RegExp(NAV) }))
  await screen.findByRole('heading', { name: new RegExp(`^${NAV}`) })
}
/** 前の日の受付で P1 の訂正の下書きを残し、今日の受付で P1' の訂正の下書きがある。 */
function leftBehind(): World {
  const w = world({ rxs: [rx(p1, undefined, { draft: draft(2, { createdAt: '2026-12-22T02:15:00Z' }) }), rx(p1b, undefined, { draft: draft(2), versions: [ver('rx-p-2', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })], reasonRequired: ['p-1'] })
  w.visits[0] = visit(p1, { serviceDate: YESTERDAY, status: 'examination_finished' })
  return w
}
async function chooseReason() {
  const d = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  fireEvent.click(within(d).getByRole('radio', { name: /結果の確認と連絡/ }))
  fireEvent.click(buttonIn(d, '開く'))
}
/** 取消の後の知らせの［処方の面を開く］。版1の下書きがあると確定の帯にも同じ名前のボタンが前から出るので、帯のものは数えない。 */
const openRxButtons = () => screen.queryAllByRole('button', { name: '処方の面を開く' }).filter((b) => b.closest('footer') === null)
const listRow = (who: typeof p1) => screen.getAllByRole('row').filter((r) => textOf(r).includes(numberOf(who)))[0]

describe('REQ-405 #1071 書き手の閉じていない訂正の下書きの一覧（14.9。PC-V8、HZ-141）', () => {
  it('PC-V8：左の列に件数が出て、一覧に前の日と今日の下書きが古い順に出る。患者ID・氏名・生年月日で同じ読みの2人を見分けられ、前の日は「（本日ではありません）」と出る。処方の中身は出ない', async () => {
    serve(leftBehind())
    show()
    await waitFor(() => expect(navText()).toContain('処方の訂正の下書き（2件）'))
    await openList()
    await seen('確定も破棄もしていない訂正です。今の処方は訂正する前の内容のままで、会計連携の送信と処方箋の印刷は止まっています。')
    const rows = screen.getAllByRole('row').filter((r) => /000010[12]/.test(textOf(r)))
    expect(rows.map((r) => (textOf(r).includes('0000101') ? 'P1' : 'P1b'))).toEqual(['P1', 'P1b'])
    for (const t of ['2026/12/22（火）', '架空 春子', 'カクウ ハルコ', '1958/03/14', '訂正の下書き（第2版）', '11:15']) expectIn(rows[0], t)
    for (const t of ['2026/12/23（水）', '1961/07/02', '本日', '10:41']) expectIn(rows[1], t)
    expectNotIn(rows[0], '1961/07/02')
    for (const t of [drugX, drugZ, '架空の理由']) expect(screenText()).not.toContain(squeeze(t))
    fireEvent.click(rows[0])
    await seen('（本日ではありません）')
    // 中身を見ずに閉じさせない
    expect(screen.queryByRole('button', { name: /破棄|確定する/ })).toBeNull()
  })

  it('PC-V8・HZ-007：前の日の行の［診察画面を開く］で、開く理由を選んだ後、その患者・受付の処方のタブが開き、その下書きのカードにフォーカスが着く。確定すると件数が減る', async () => {
    const w = leftBehind()
    const calls = serve(w)
    show()
    await openList()
    await waitFor(() => listRow(p1))
    fireEvent.click(listRow(p1))
    fireEvent.click(await screen.findByRole('button', { name: '診察画面を開く' }))
    await chooseReason()
    await waitFor(() => expectIn(patientBand(), '0000101'))
    await waitFor(() => expect(rxTab().getAttribute('aria-selected')).toBe('true'))
    await waitFor(() => expectIn(panel(), '訂正の下書き（第2版。元：第1版）'))
    await waitFor(() => expect(focused().closest('article')).not.toBeNull())
    expectIn(focused(), '訂正の下書き（第2版')
    expectNotIn(panel(), drugZ)
    expect(calls.filter(isRxList(p1b))).toHaveLength(0)
    sendCorrection(await openCorrectionConfirm())
    await waitFor(() => expect(navText()).toContain('処方の訂正の下書き（1件）'))
  })

  it('PC-V8：開いたときに下書きがもうなければ、もうないことを面の上に出す', async () => {
    const w = leftBehind()
    serve(w)
    show()
    await openList()
    await waitFor(() => listRow(p1b))
    fireEvent.click(listRow(p1b))
    w.rxs[1].draft = null
    fireEvent.click(await screen.findByRole('button', { name: '診察画面を開く' }))
    await seen('この処方の訂正の下書きは、もうありません（別の画面で確定か破棄をしています）。')
    expectIn(patientBand(), '0000102')
  })

  it('PC-V8：0件でも件数を出す。読めないときは件数も一覧も「ない」と読ませず、［一覧を読み直す］で読める', async () => {
    serve(world())
    show()
    await waitFor(() => expect(navText()).toContain('処方の訂正の下書き（0件）'))
    await openList()
    await seen('確定も破棄もしていない処方の訂正はありません。')
    cleanup()

    const w = leftBehind()
    w.hooks.push({ when: isOpenList, reply: () => problem(500, 'x') }, { when: isOpenList, reply: () => problem(500, 'x') })
    serve(w)
    show()
    await waitFor(() => expect(navText()).toContain('処方の訂正の下書き（件数を読み込めません）'))
    await openList()
    await seen('処方の訂正の下書きを読み込めませんでした。［一覧を読み直す］を押してください（下書きがないという意味ではありません）。')
    expect(screenText()).not.toContain('確定も破棄もしていない処方の訂正はありません')
    w.hooks.length = 0
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(listRow(p1)).toBeDefined())
  })

  it('PC-V8：時間がたっても自動では読まない（患者の識別情報を返す口）。医師でない職員には出さず、口も呼ばない', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'], shouldAdvanceTime: true })
    vi.setSystemTime(NOW)
    const calls = serve(leftBehind())
    show()
    await waitFor(() => expect(navText()).toContain('処方の訂正の下書き（2件）'))
    const first = calls.filter(isOpenList).length
    await vi.advanceTimersByTimeAsync(10 * 60_000)
    expect(calls.filter(isOpenList)).toHaveLength(first)
    cleanup()
    const other = serve(leftBehind())
    show(clerk)
    await waitFor(() => expect(navText()).toContain('受付一覧'))
    await vi.advanceTimersByTimeAsync(1000)
    expect(navText()).not.toContain(NAV)
    expect(other.filter(isOpenList)).toHaveLength(0)
  })
})

describe('REQ-405 #1071 受付一覧の印（14.11。PC-V9 の印と件数だけ。列の右端と V-05 の行の数は通し試験の側。HZ-141）', () => {
  it.each([
    ['医事職員', clerk],
    ['医師', physician],
  ])('PC-V9（%s）：「処方の訂正中」は注意の件数に入り、「処方はすべて取消」は出るが件数に入らない。どちらでもない行には出ない', async (_, session) => {
    const third = { ...p1, patientId: 'p-3', patientNumber: '103', name: '架空 夏男', nameKana: 'カクウ ナツオ', hasSameKana: false }
    const w = world({ rxs: [rx(p1, undefined, { author: doctor2, draft: draft(2) })] })
    w.visits = [visit(p1, { status: 'examination_finished' }), visit(p1b, { status: 'examination_finished', row: { prescriptionsAllCancelled: true } }), visit(third, { status: 'examination_finished' })]
    serve(w)
    show(session)
    await openReception()
    await waitFor(() => expectIn(listRow(p1), '処方の訂正中'))
    expectNotIn(listRow(p1), '処方はすべて取消')
    expectIn(listRow(p1b), '処方はすべて取消')
    expectNotIn(listRow(p1b), '処方の訂正中')
    expectNotIn(listRow(p1b), '要対応')
    expectNotIn(listRow(third), '処方の訂正中')
    expectNotIn(listRow(third), '処方はすべて取消')
    await seen('状態の列の注意：1件')
    fireEvent.click(listRow(p1))
    await waitFor(() => expectIn(screen.getByRole('region', { name: '選んだ行の操作' }), '処方の訂正が確定していません。会計連携の送信と処方箋の印刷は止まっています。医師に、訂正の確定か破棄を頼んでください。'))
    fireEvent.click(listRow(third))
    await waitFor(() => expectIn(screen.getByRole('region', { name: '選んだ行の操作' }), '0000103'))
    expectNotIn(screen.getByRole('region', { name: '選んだ行の操作' }), '処方の訂正が確定していません')
  })
})

describe('REQ-323-5 #1071 記録を取消した後に残る処方（14.13。PC-V13 の記録の側、HZ-140）', () => {
  const ASK = '別の患者のものなら、確定した処方は取消に、下書きは破棄してください。'
  const LEFT = /処方が残(っていると|るため)、受付はまだ取り消せません/
  async function voidRecord() {
    const record1 = (await screen.findByRole('heading', { name: /記録1/ })).closest('article')!
    fireEvent.click(buttonIn(record1, '取消にする'))
    const d = await screen.findByRole('dialog', { name: '記録を取消にする' })
    fireEvent.change(within(d).getByLabelText(/取消の理由/), { target: { value: '架空の理由：別の患者の受付に書いた' } })
    fireEvent.click(buttonIn(d, '取消にする'))
    await seen('正しい患者への書き直しはまだです')
  }
  const draftOnly = () => rx(p1, 'rx-new', { versions: [], draft: draft(1, { lines: [line(1, 'ZX0020', drugZ)] }) })
  const scenes: [string, World['rxs'], string, string][] = [
    ['確定1件', [rx(p1)], '確定1件・下書き0件', drugX],
    ['下書きだけ1件', [draftOnly()], '確定0件・下書き1件', drugZ],
    ['確定1件と下書き1件', [rx(p1), draftOnly()], '確定1件・下書き1件', drugX],
    // 訂正の下書きは、元の確定した処方で数えるので下書きに足さない
    ['確定1件に訂正の下書き', [rx(p1, undefined, { draft: draft(2) })], '確定1件・下書き0件', drugX],
  ]
  it.each(scenes)('PC-V13：残る処方が %s なら、今の知らせを残したまま、することと［処方の面を開く］を足し、押すとその処方のカードにフォーカスが着く', async (_, rxs, count, drug) => {
    const w = world({ rxs, records: { 'e-p-1': [record(p1)] } })
    w.visits[0].status = 'examination_finished'
    serve(w)
    show()
    await openRx()
    await voidRecord()
    await waitFor(() => expect(screenText()).toContain(`この受付の処方（${count}）は取消されていません`))
    expect(screenText()).toMatch(LEFT)
    await seen(ASK)
    expect(openRxButtons()).toHaveLength(1)
    fireEvent.click(openRxButtons()[0])
    await waitFor(() => expect(rxTab().getAttribute('aria-selected')).toBe('true'))
    const target = await card(drug)
    await waitFor(() => expect(target.contains(focused())).toBe(true))
  })

  it('PC-V13：件数は、窓を開いたときの値でなく、取消の後に読み直した一覧で数える', async () => {
    const w = world({ records: { 'e-p-1': [record(p1)] } })
    w.visits[0].status = 'examination_finished'
    w.hooks.push({ when: (c) => c.path.endsWith('/void'), reply: (go) => { w.rxs.push(rx(p1, 'rx-late', { versions: [ver('rx-late', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })); return go() } })
    serve(w)
    show()
    await openRx()
    await voidRecord()
    await waitFor(() => expect(screenText()).toContain('この受付の処方（確定2件・下書き0件）は取消されていません'))
  })

  it('PC-V13：処方が残っていなければ処方の文は出ず、読み直せなければ「残っていない」と読ませない', async () => {
    const w = world({ rxs: [], records: { 'e-p-1': [record(p1)] } })
    w.visits[0].status = 'examination_finished'
    serve(w)
    show()
    await openRx()
    await voidRecord()
    await settle()
    expect(screenText()).not.toContain('は取消されていません')
    expect(screenText()).not.toContain(squeeze(ASK))
    expect(openRxButtons()).toHaveLength(0)
    cleanup()

    const failing = world({ records: { 'e-p-1': [record(p1)] } })
    failing.visits[0].status = 'examination_finished'
    failing.hooks.push({
      when: (c) => c.path.endsWith('/void'),
      reply: (go) => {
        for (let i = 0; i < 3; i++) failing.hooks.push({ when: isRxList(p1), reply: () => problem(500, 'x') })
        return go()
      },
    })
    serve(failing)
    show()
    await openRx()
    await voidRecord()
    await seen('この受付に処方が残っているか、確かめられませんでした。［処方の面を開く］で確かめてください。')
    expect(openRxButtons()).toHaveLength(1)
  })
})

describe('REQ-323-5 #1071 病名を取消した後に残る処方（14.13。PC-V13 の病名の側、HZ-140）', () => {
  async function cancelDisease(cause: 'mixup' | 'other') {
    fireEvent.click(await within(await screen.findByRole('tablist', { name: '指示の面' })).findByRole('tab', { name: /^病名/ }))
    const cell = await screen.findByText('架空の脂質の病名', { selector: 'td *, td' })
    const b = buttonIn(cell.closest('tr')!, '取消にする')
    await waitFor(() => expect(b.disabled).toBe(false))
    fireEvent.click(b)
    const d = await screen.findByRole('dialog')
    await within(d).findByRole('radio', { name: /取り違え/ })
    // 区分の名前は病名の窓のもの（「取り違え（別の患者・別の受付に付けた）」）で、処方の窓と違う
    fireEvent.click(within(d).getByRole('radio', { name: cause === 'mixup' ? /^取り違え/ : /^その他/ }))
    fireEvent.change(reasonBox(d), { target: { value: '架空の理由：別の患者に付けた' } })
    for (const c of within(d).queryAllByRole<HTMLInputElement>('checkbox')) if (!c.checked) fireEvent.click(c)
    sendCancel(d)
    await waitFor(noDialog)
  }
  const both = () => [rx(p1), rx(p1, 'rx-new', { versions: [], draft: draft(1, { lines: [line(1, 'ZX0020', drugZ)] }) })]
  it.each<[string, () => World['rxs'], string]>([
    ['確定と下書き', both, '確定 1件・下書き 1件'],
    ['確定だけ', () => [rx(p1)], '確定 1件'],
    ['下書きだけ', () => both().slice(1), '下書き 1件'],
  ])('PC-V13：区分「取り違え」で病名を取消した後、残る処方（%s）があれば、0件の種類を書かずに件数とすることを出し、［処方の面を開く］で処方のタブに移る', async (_, rxs, count) => {
    serve(world({ rxs: rxs(), diseases: { 'e-p-1': [disease(p1)] } }))
    show()
    await openRx()
    await cancelDisease('mixup')
    await seen(`この受付に処方（${count}）が残っています。別の患者のものなら、確定した処方は取消に、下書きは破棄してください。`)
    expect(screenText()).not.toContain('の受付の処方は、ここでは確かめていません')
    expect(openRxButtons()).toHaveLength(1)
    fireEvent.click(openRxButtons()[0])
    await waitFor(() => expect(rxTab().getAttribute('aria-selected')).toBe('true'))
  })

  it('PC-V13：区分「その他」では出さない。別の受付で付いた病名なら、その受付の処方は確かめていないことを添える', async () => {
    const w = world({ rxs: both(), diseases: { 'e-p-1': [disease(p1)] } })
    serve(w)
    show()
    await openRx()
    await cancelDisease('other')
    await settle()
    expect(screenText()).not.toContain('が残っています')
    expect(openRxButtons()).toHaveLength(0)
    cleanup()

    const old = world({ rxs: both(), diseases: { 'e-p-1': [disease(p1, 'e-old')] } })
    serve(old)
    show()
    await openRx()
    await cancelDisease('mixup')
    await seen('この受付に処方（確定 1件・下書き 1件）が残っています。')
    await seen('（病名が付いた 2026/12/10 の受付の処方は、ここでは確かめていません）')
  })
})

describe('REQ-405 #1071 処方の読みに、患者を開いたときの理由を付ける（14.15、PR #1077 の S1）', () => {
  const reads = (calls: Call[]) => calls.filter((c) => isRxList(p1)(c) || isEncounter(p1)(c) || isSources(c) || isVersions(c))

  /** 前の日の P1 の受付（確定した第2版）を、訂正の下書きの一覧から、理由を選んで開く。 */
  async function openPast(over: Partial<World> = {}) {
    const w = world({ rxs: [rx(p1, undefined, { versions: [ver('rx-p-1', 1), ver('rx-p-1', 2)] }), rx(p1, 'rx-c', { versions: [ver('rx-c', 1, { lines: [line(1, 'ZX0020', drugZ)] })], draft: draft(2, { lines: [line(1, 'ZX0020', drugZ)] }) })], reasonRequired: ['p-1'], ...over })
    // 前の日の「診察中」のまま残った受付（写す元も読める）
    w.visits[0] = visit(p1, { serviceDate: YESTERDAY })
    const calls = serve(w)
    show()
    await openList()
    await waitFor(() => listRow(p1))
    fireEvent.click(listRow(p1))
    fireEvent.click(await screen.findByRole('button', { name: '診察画面を開く' }))
    await chooseReason()
    await waitFor(() => expectIn(panel(), '訂正の下書き（第2版。元：第1版）'))
    return { w, calls }
  }

  it('前の日の受付では、受付の処方の一覧・写す元・版の一覧・取消の前と 409 の後の読み（一覧と受付1件）のすべてに、選んだ理由が付く', async () => {
    const { w, calls } = await openPast()
    const c = await card(drugX)
    fireEvent.click(buttonIn(c, '古い版を見る'))
    await waitFor(() => expectIn(c, '訂正済み（第2版に置き換え）'))
    fireEvent.click(await within(panel()).findByRole('button', { name: '前回の処方を写す' }))
    await waitFor(() => expect(calls.filter(isSources).length).toBeGreaterThan(0))
    const d = await openCancel(drugX)
    fillCancel(d)
    w.rxs[0].versions.push(ver('rx-p-1', 3))
    const before = calls.length
    sendCancel(d)
    await seen('上の内容を第3版に替えました。')
    const after = reads(calls.slice(before))
    expect(after.filter(isRxList(p1)).length).toBeGreaterThan(0)
    expect(after.filter(isEncounter(p1)).length).toBeGreaterThan(0)
    for (const r of reads(calls)) expect(`${r.path} ${r.query.get('accessReason')}`).toBe(`${r.path} result_followup`)
    expect(calls.filter(isVersions).length).toBeGreaterThan(0)
  })

  it('記録の取消の後に処方の一覧を読み直すときも、理由が付く', async () => {
    const { calls } = await openPast({ records: { 'e-p-1': [record(p1)] } })
    const record1 = (await screen.findByRole('heading', { name: /記録1/ })).closest('article')!
    fireEvent.click(buttonIn(record1, '取消にする'))
    const d = await screen.findByRole('dialog', { name: '記録を取消にする' })
    fireEvent.change(within(d).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    const before = calls.length
    fireEvent.click(buttonIn(d, '取消にする'))
    await waitFor(() => expect(calls.slice(before).filter(isRxList(p1)).length).toBeGreaterThan(0))
    for (const r of reads(calls.slice(before))) expect(r.query.get('accessReason')).toBe('result_followup')
  })

  it.each<[string, (c: Call) => boolean]>([
    ['受付の処方の一覧', isRxList(p1)],
    ['写す元', isSources],
    ['版の一覧', isVersions],
  ])('%s の読みが 403 access-reason-required なら、権限がないと読ませず理由の窓を出し、選んだ理由を付けて送り直す', async (which, when) => {
    const w = world({ rxs: [rx(p1, undefined, { versions: [ver('rx-p-1', 1), ver('rx-p-1', 2)] })] })
    const calls = serve(w)
    show()
    if (which !== '受付の処方の一覧') await openRx()
    w.rxReasonRequired = ['p-1'] // 開いた後に、今日の受付が取り消された・日付が変わったなどで理由が要るようになった
    if (which === '受付の処方の一覧') await openExam(p1)
    else if (which === '写す元') fireEvent.click(await within(panel()).findByRole('button', { name: '前回の処方を写す' }))
    else fireEvent.click(buttonIn(await card(), '古い版を見る'))
    await chooseReason()
    await waitFor(() => expect(calls.filter(when).at(-1)?.query.get('accessReason')).toBe('result_followup'))
    await waitFor(() => expectIn(panel(), which === '写す元' ? 'この処方を写す' : which === '版の一覧' ? '訂正済み（第2版に置き換え）' : drugX))
    expect(screenText()).not.toContain('権限がありません')
  })

  it('取消の前の読みが 403 access-reason-required なら、理由を選んだ後に窓が開き、選ぶ前は取消の要求が出ない', async () => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    w.rxReasonRequired = ['p-1']
    fireEvent.click(buttonIn(await card(), '取消にする'))
    await chooseReason()
    await screen.findByRole('dialog', { name: '処方を取消にする' })
    expect(calls.filter(isCancel)).toHaveLength(0)
    expect(calls.filter(isRxList(p1)).at(-1)?.query.get('accessReason')).toBe('result_followup')
    expect(screenText()).not.toContain('権限がありません')
  })

  it('今日の受付で理由を選んでいないときは、理由を付けずに読む（空の理由や決め打ちの理由を送らない）', async () => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    await cancelRx()
    await seen('を取消にしました')
    expect(reads(calls).length).toBeGreaterThan(1)
    for (const r of reads(calls)) expect(r.query.has('accessReason')).toBe(false)
  })
})
