// #821 の (1)（リスクA）：実装者の試験。正本は #821 の【画面の設計】（2026-12-30 の8節と、実装の前の3点の決定の「実装のPRで確かめること」）。
//   - 記録の確定の窓の「この受付の処方」の行の全文（作れたか分からない・一覧を読めない・両方・窓を開いた後に下書きが現れた・結果が分からない間）
//   - 処方の確定の窓の見比べの行（読めない・分からないときに「確定 0 件」とだけ書かない）
//   - 検査の面の、診察を始める前の文、時点と量の組、［状態を戻す］の理由の置き換わり、文書の面の知らせ
// 受入テスト（panelLayout.acceptance.test.tsx）にあるものは、ここでは繰り返さない。架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, draft, drugX, drugZ, expectIn, expectNotIn, hold, isCreate, isRxList, json, line, lost, NOW, openRx, p1, panel, problem, rx, seen, serve, settle, show, squeeze, textOf, ver, visit, world, YESTERDAY,
  type Call, type Rx, type World,
} from './correctionKit.test'
import { KeepPairs } from './KeepPairs'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const CONFIRM = '内容を確かめて確定する'
const COPY = 'この処方を写す'
const press = (b: HTMLElement) => {
  b.focus()
  fireEvent.click(b)
}
function always(w: World, when: (c: Call) => boolean, reply: () => Response) {
  const hook: World['hooks'][number] = { when, reply: () => { w.hooks.push(hook); return reply() } }
  w.hooks.push(hook)
}
const finalizedZ = () => rx(p1, 'rx-fin', { versions: [ver('rx-fin', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })
/** 前の日の受診に写す元（X錠とY錠）があり、記録の下書きが1つある受付。 */
function scene(rxs: Rx[] = []): World {
  const w = world({ visits: [visit(p1, { revert: { to: 'accepted', operation: 'record.physician.write', blockedBy: null } }), visit(p1, { encounterId: 'e-old', serviceDate: YESTERDAY, status: 'settled' })], rxs: [rx(p1, 'rx-old', { encounterId: 'e-old' }), ...rxs] })
  always(w, (c) => c.method === 'GET' && c.path === '/api/encounters/e-p-1/records', () => json({
    encounterId: 'e-p-1', patientId: 'p-1', finalizedVersions: [], otherDrafts: [],
    myDrafts: [{ recordId: 'rec-1', versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: '2026-12-23T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-23T01:30:00Z', subjective: '架空の訴え', objective: '', assessment: '', plan: '', quotations: [], baseVersionId: null, correctionReason: null, rewriteOf: null }],
  }))
  return w
}
const copyButton = () => buttonIn(within(panel()).getAllByRole('row').find((r) => textOf(r).includes(squeeze(drugX)) && within(r).queryByRole('button', { name: COPY }) !== null)!, COPY)
async function open(w: World) {
  const calls = serve(w)
  show()
  await openRx()
  press(buttonIn(panel(), '前回の処方を写す'))
  await waitFor(() => copyButton())
  return calls
}
/** 写す応答が失われ、作れたか分からない所まで進める。 */
async function doubt(w: World) {
  w.hooks.push({ when: isCreate(p1), reply: lost })
  press(copyButton())
  await seen('処方を作れたか確かめられませんでした')
  await settle()
}
const fail500 = () => json({ title: 'x', status: 500 }, 500)

describe('#821(1) 記録の確定の窓の「この受付の処方」の行（全文。HZ-104・HZ-115・UI-6-10）', () => {
  const TAIL = '記録を確定すると、この受付に処方を足せなくなります。'
  const LOOK = '［やめる］を押して、処方の面を見てください。'
  const UNSURE = '前の操作で処方を作れたか確かめられていません。'
  const UNREAD = '確かめられていません（処方の一覧を読み込めていません）。'
  async function openRecord(): Promise<HTMLElement> {
    const b = screen.getAllByRole<HTMLButtonElement>('button', { name: CONFIRM }).find((x) => !panel().contains(x))!
    await waitFor(() => expect(b.disabled).toBe(false))
    press(b)
    return screen.findByRole('dialog', { name: '記録を確定する' })
  }
  const rowOf = (d: HTMLElement) => textOf(within(d).getByText(/この受付の処方：/).closest('p')!)
  const marked = (d: HTMLElement) => Array.from(within(d).getByText(/この受付の処方：/).closest('p')!.querySelectorAll<HTMLElement>('[data-mark="caution"]')).map(textOf)
  const expectRow = (d: HTMLElement, text: string, caution: string[]) => {
    expect(rowOf(d)).toBe(squeeze(`この受付の処方：${text}`))
    expect(marked(d)).toEqual(caution.map(squeeze))
    expect(within(d).getByRole<HTMLButtonElement>('button', { name: '確定する' }).disabled).toBe(false)
  }

  it.each<[string, Rx[], string]>([
    ['0件', [], 'なし。'],
    ['確定1件', [finalizedZ()], '確定 1 件。'],
  ])('読めていて分からないことがない（%s）：注意も「処方の面を見てください」も出さない', async (_, rxs, text) => {
    await open(scene(rxs))
    expectRow(await openRecord(), `${text}${TAIL}`, [])
  })

  it.each<[string, Rx[], string]>([
    ['0件でも「なし」と書かない', [], '確定 0 件。'],
    ['確定1件', [finalizedZ()], '確定 1 件。'],
  ])('作れたか分からない（%s）', async (_, rxs, text) => {
    const w = scene(rxs)
    await open(w)
    await doubt(w)
    expectRow(await openRecord(), `${text}${UNSURE}${TAIL}${LOOK}`, [UNSURE])
  })

  it('この画面では確かめられなくなった（untellable）後も、作れたか分からないと書く', async () => {
    const w = scene()
    await open(w)
    await doubt(w)
    w.hooks.push({ when: isCreate(p1), reply: () => problem(409, 'request-id-reused') })
    press(buttonIn(panel(), '作れたか確かめる'))
    await seen('この画面では確かめられません。受付一覧から開き直して')
    expectRow(await openRecord(), `確定 0 件。${UNSURE}${TAIL}${LOOK}`, [UNSURE])
  })

  it('一覧を読めない（失敗）', async () => {
    const w = scene()
    always(w, isRxList(p1), fail500)
    serve(w)
    show()
    await openRx()
    expectRow(await openRecord(), `${UNREAD}${TAIL}${LOOK}`, [UNREAD])
  })

  it('作れた（201）後、一覧で開き終えるまでは、古い一覧の「なし」でなく、一覧を読めていないと書く。開いた後は、窓の中の文が下書き1件に替わる', async () => {
    const w = scene()
    await open(w)
    const list = hold(isRxList(p1))
    w.hooks.push(list)
    press(copyButton())
    await waitFor(() => expect(w.rxs.filter((r) => r.draft !== null)).toHaveLength(1))
    await settle()
    const d = await openRecord()
    expectRow(d, `${UNREAD}${TAIL}${LOOK}`, [UNREAD])
    list.release()
    const drafts = '下書き 1 件。下書きを確定するか破棄するまで、記録は確定できません。'
    await waitFor(() => expectRow(d, `確定 0 件・${drafts}${TAIL}${LOOK}`, [drafts]))
  })

  it('作れたか分からず、一覧も読めない：両方を書く', async () => {
    const w = scene([finalizedZ()])
    await open(w)
    w.hooks.push({ when: isCreate(p1), reply: lost }, { when: isRxList(p1), reply: fail500 })
    press(copyButton())
    await seen('処方を作れたか確かめられませんでした')
    await seen('処方を読み込めませんでした')
    const both = `${UNREAD}前の操作で処方を作れたかも確かめられていません。`
    expectRow(await openRecord(), `${both}${TAIL}${LOOK}`, [both])
  })

  it('確定の結果が分からない間は、処方の行は残し、「［やめる］を押して…」だけを外す（［確定されたか確かめる］の案内と食い違わせない）', async () => {
    const w = scene()
    await open(w)
    await doubt(w)
    const d = await openRecord()
    always(w, (c) => c.method === 'POST' && c.path === '/api/records/rec-1/finalize', lost)
    fireEvent.click(within(d).getByRole('button', { name: '確定する' }))
    await waitFor(() => within(d).getByRole('button', { name: '確定されたか確かめる' }))
    expect(rowOf(d)).toBe(squeeze(`この受付の処方：確定 0 件。${UNSURE}${TAIL}`))
  })
})

describe('#821(1) 処方の確定の窓の見比べの行：読めない・分からないときに「確定 0 件」とだけ書かない（HZ-115）', () => {
  const ROW = /この受付の他の処方（見比べるため）：/
  const mine = () => rx(p1, 'rx-mine', { versions: [], draft: draft(1, { lines: [line(1, 'ZX0014', '架空降圧薬Y錠 5')] }) })
  const openWindow = async () => {
    press(within(panel()).getAllByRole('button', { name: CONFIRM })[0])
    return screen.findByRole('dialog', { name: '処方を確定する' })
  }
  const rowText = (d: HTMLElement) => textOf(within(d).getByText(ROW))

  it('読めているときは、今の件数だけを書く', async () => {
    await open(scene([finalizedZ(), mine()]))
    expect(rowText(await openWindow())).toBe(squeeze('この受付の他の処方（見比べるため）：確定 1 件・あなたの下書き 0 件'))
  })

  it('作れたか分からない間に別の下書きの窓を開く：件数の後ろに、確かめられていないことを書く', async () => {
    const w = scene([finalizedZ(), mine()])
    await open(w)
    await doubt(w)
    expect(rowText(await openWindow())).toBe(squeeze('この受付の他の処方（見比べるため）：確定 1 件・あなたの下書き 0 件。前の操作で処方を作れたか確かめられていません。'))
  })

  it('窓を開いた後に、一覧の読み直しが失敗した：件数の代わりに、一覧を読み込めていないと書く', async () => {
    const w = scene([finalizedZ(), mine()])
    await open(w)
    const made = hold(isCreate(p1))
    w.hooks.push(made)
    press(copyButton())
    await settle()
    await openWindow()
    w.hooks.push({ when: isRxList(p1), reply: fail500 })
    made.release()
    // 面が一覧の失敗の形に替わるとき、窓も描き直されるので、窓を取り直して読む
    await waitFor(() => expect(rowText(screen.getByRole('dialog', { name: '処方を確定する' }))).toBe(squeeze('この受付の他の処方（見比べるため）：確かめられていません（処方の一覧を読み込めていません）。')))
  })
})

describe('#821(1) 文言と知らせ', () => {
  it.each([['accepted', '受付済み'], ['pre_examined', '予診済み']] as const)('検査の面も、診察を始める前（%s）は、受付の状態の名前と、記録の［診察を始める］を案内する', async (status, label) => {
    const w = world({ visits: [visit(p1, { status })] })
    always(w, (c) => c.method === 'GET' && c.path === '/api/encounters/e-p-1/lab-orders', () => json({ encounterId: 'e-p-1', patientId: 'p-1', finalized: [], cancelled: [], otherDrafts: [], due: [], myDrafts: [] }))
    serve(w)
    show()
    await openRx()
    fireEvent.click(screen.getByRole('tab', { name: /^検査/ }))
    const lab = await screen.findByRole('tabpanel', { name: /^検査/ })
    await waitFor(() => expectIn(lab, `まだ診察を始めていません（${label}）。記録の［診察を始める］を押すと、検査の指示を書けます。`))
  })

  const CANNOT_TELL = '保存できたか確かめられませんでした。'
  const RX_UNKNOWN = '処方を作れたかどうか分かっていません。処方のタブで、作れたかを確かめてください。'
  const isRecordSave = (c: Call) => c.method === 'PUT' && c.path === '/api/records/rec-1/draft'
  const recordSave = () => screen.getAllByRole<HTMLButtonElement>('button', { name: '下書きを保存する' }).find((b) => !panel().contains(b))!
  /** 作れたか分からないまま［状態を戻す］を押し、続く記録の下書きの保存が 500 で失敗して、2つの知らせが並ぶ所まで進める。 */
  async function doubtThenSaveFails(w: World) {
    await open(w)
    await doubt(w)
    fireEvent.click(screen.getByRole('button', { name: '状態を戻す' }))
    await seen('処方を作れたかどうか分かっていません。状態を戻していません。')
    w.hooks.push({ when: isRecordSave, reply: fail500 })
    fireEvent.change(screen.getByLabelText('S（患者の訴え）'), { target: { value: '架空の訴えの続き' } })
    fireEvent.click(recordSave())
    await seen(CANNOT_TELL)
    await seen(RX_UNKNOWN)
  }
  /** 記録の下書きをもう一度保存し、「保存しました」が出るまで待つ。 */
  async function saveAgain(w: World) {
    w.hooks.push({ when: isRecordSave, reply: () => json({ recordId: 'rec-1', versionNumber: 1, attemptNumber: 1, revision: 2, lastDraftedAt: '2026-12-23T01:44:00Z' }) })
    fireEvent.click(recordSave())
    await seen('保存しました')
    await settle()
  }
  const checkMade = async (w: World) => {
    press(buttonIn(panel(), '作れたか確かめる'))
    await waitFor(() => expect(w.rxs.filter((r) => r.draft !== null)).toHaveLength(1))
    await settle()
  }

  it('［状態を戻す］の「処方を作れたかどうか分かっていません」は、後の記録の保存の失敗で消えず、一緒に出る。作れたと分かったら処方のことだけを外し、その後に記録を保存できたら、保存の失敗も消える（「保存しました」と並べない。UI-4-7）', async () => {
    const w = scene()
    await doubtThenSaveFails(w)
    await checkMade(w)
    expectNotIn(document.body, '処方を作れたかどうか分かっていません')
    await seen(CANNOT_TELL)
    await saveAgain(w)
    expectNotIn(document.body, CANNOT_TELL)
  })

  it('処方がまだ分からないまま記録だけを保存できたら、保存の失敗だけを外し、処方のことは記録の面に残す。その後に作れたと分かったら、それも消える', async () => {
    const w = scene()
    await doubtThenSaveFails(w)
    await saveAgain(w)
    expectNotIn(document.body, CANNOT_TELL)
    await seen(RX_UNKNOWN)
    await checkMade(w)
    expectNotIn(document.body, '処方を作れたかどうか分かっていません')
  })
})

describe('#821(1) 時点と量の組（HZ-104。折れるかは通し試験 prescription-dose-pairs）', () => {
  it.each([
    ['架空薬A錠 250 時点ごと 朝 1錠・昼 0.5錠・夕 1錠（製剤量） 1日3回 毎食後 28日分', ['朝 1錠・', '昼 0.5錠・', '夕 1錠']],
    ['時点ごと 朝 6単位・寝る前 10単位（製剤量）', ['朝 6単位・', '寝る前 10単位']],
    ['架空薬A錠 250 1回量 1錠（製剤量） 1日1回 朝食後 28日分', []],
  ])('文の字を変えずに、時点と量だけを1組にする（%s）', (text, pairs) => {
    const { container } = render(
      <p>
        <KeepPairs>{text}</KeepPairs>
      </p>,
    )
    expect(container.textContent).toBe(text)
    expect(Array.from(container.querySelectorAll('span')).map((s) => s.textContent)).toEqual(pairs)
    // 折れてよいのは組の後ろだけ
    expect(Array.from(container.querySelectorAll('wbr')).every((b) => b.previousElementSibling?.tagName === 'SPAN')).toBe(true)
  })
})

describe('#821(1) 行を消した後と、ボタンを押している間（PR #1571 の画面の確認 E1・動作確認 M1。大きさと2度押しは通し試験 prescription-panel-layout）', () => {
  const rows = (n: number) => rx(p1, 'rx-mine', { versions: [], draft: draft(1, { lines: Array.from({ length: n }, (_, i) => line(i + 1, 'ZX0014', '架空降圧薬Y錠 5')) }) })
  const removes = () => within(panel()).queryAllByRole<HTMLButtonElement>('button', { name: '行を消す' })

  it('フォーカスは、次の行の［行を消す］、最後の行を消したら［薬を足す］、1行だけを消したら空になった薬の欄に移る（body に落ちない。UI-7-6）', async () => {
    await open(scene([rows(3)]))
    const second = removes()[1]
    press(removes()[0])
    expect(removes()).toHaveLength(2)
    expect(document.activeElement).toBe(second)
    press(removes()[1])
    expect(removes()).toHaveLength(1)
    expect(document.activeElement).toBe(buttonIn(panel(), '薬を足す'))
    press(removes()[0])
    expect(removes()).toHaveLength(1)
    const drug = within(panel()).getByRole<HTMLInputElement>('combobox', { name: '薬' })
    expect(drug.value).toBe('')
    expect(document.activeElement).toBe(drug)
  })

  it('ボタンを押している間に自動の保存が済んでも、離すまでは見え方を変えない。離したら、保存した内容になる', async () => {
    const w = scene([rows(1)])
    await open(w)
    const before = w.rxs.find((r) => r.id === 'rx-mine')!.draft!.revision
    const confirm = within(panel()).getAllByRole('button', { name: CONFIRM })[0]
    const days = within(panel()).getByRole('textbox', { name: '日数' })
    fireEvent.change(days, { target: { value: '１４' } })
    fireEvent.pointerDown(confirm, { button: 0 })
    fireEvent.blur(days)
    await waitFor(() => expect(w.rxs.find((r) => r.id === 'rx-mine')!.draft!.revision).toBeGreaterThan(before))
    await settle()
    expectIn(panel(), '1日量：保存すると出ます')
    expectNotIn(panel(), '保存しました')
    fireEvent.pointerUp(confirm, { button: 0 })
    await seen('保存しました')
    expectNotIn(panel(), '1日量：保存すると出ます')
  })
})
