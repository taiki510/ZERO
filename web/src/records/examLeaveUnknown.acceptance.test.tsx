// #1521（リスクA）の受入テスト（実装前。テスト担当）：診察の記録を保存・確定できたか分からないまま、画面を移る・ログアウトする・状態を戻す・文書を書く画面へ移るとき（受入条件2。HZ-110）。
// 見せ方は #1521 の【画面の設計】追記の9節と11節の表。文はコメントの原文で照らす。確かめ直した後の読み直し（10節）は examOutcomeUnknown.acceptance.test.tsx に置いた。
// 画面は業務画面（Workspace）ごと開く。偽のサーバーは文書の試験の Desk に、診察の記録（revision の照らし・確定の requestId）と処方の下書きの状態を足したもの。架空の患者・職員・薬だけを使う。
// 決めずに置いたこと：窓の文を何行に分けるか（並ぶ順だけを見る）、知らせの class。
import { configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  createPost, Desk, docPane, doctorSession, haruko, json, NOW, openDocTab, openExam, orders, orderTab, pause, pressable, problem, squeeze, writing, type Call, type Json,
} from '../documents/documentKit.test'
import { encounterDetail } from '../nextVisit/testkit'
import { draft as rxDraft, line, listJson, p1 as rxPatient, rx, visit, world, type Json as RxJson } from '../prescriptions/correctionKit.test'
import { Workspace } from '../shell/Workspace'
import { choices, resumeName, sides } from './draftMergeKit.test'

vi.setConfig({ testTimeout: 30000 })

// ---- 偽のサーバー ----

type Special = { readonly wrote?: boolean; readonly answer: () => Response }
const lost = (): Response => {
  throw new TypeError('Failed to fetch')
}
const fail500 = () => problem(500, 'internal-error')
const names = ['subjective', 'objective', 'assessment', 'plan'] as const

class ExamDesk extends Desk {
  /** 自分の下書き（null は、まだ記録がない）。 */
  draft: { revision: number; soap: Record<(typeof names)[number], string> } | null = { revision: 3, soap: { subjective: '前の訴え', objective: '前の所見', assessment: '', plan: '' } }
  finalized: Json | null = null
  /** 次の書き込みへの特別な答え（届いた順に使う）。wrote なら、サーバーでは終わってから answer を返す。 */
  readonly plans: Record<'save' | 'create' | 'finalize' | 'rx' | 'guide', Special[]> = { save: [], create: [], finalize: [], rx: [], guide: [] }
  readonly rx = world({ visits: [visit(rxPatient, { encounterId: 'e-1' })], rxs: [] })
  private readonly created = new Map<string, Json>()
  private readonly answered = new Map<string, Json>()

  addPrescription() {
    this.rx.rxs = [rx(rxPatient, 'rx-1', { encounterId: 'e-1', versions: [], attempts: 1, draft: rxDraft(1, { revision: 1, lines: [line(1, 'ZX0020', '架空脂質薬Z錠 10')] }) })]
  }
  /** 別の画面（同じ医師）が、この下書きを保存した。 */
  otherScreen(subjective: string) {
    this.draft = { revision: this.draft!.revision + 1, soap: { ...this.draft!.soap, subjective } }
  }
  /** 診察の記録・処方・目安・受付への書き込み（文書は除く）。 */
  sentWrites = () => this.calls.filter((c) => c.method !== 'GET' && !/document/.test(c.path)).map((c) => `${c.method} ${c.path}`)

  private special(what: keyof ExamDesk['plans'], work: () => Response): Response {
    const s = this.plans[what].shift()
    if (s === undefined) return work()
    if (s.wrote === true) work()
    return s.answer()
  }
  private saveRecord(b: Json): Response {
    const d = this.draft
    if (d === null) return problem(409, 'draft-already-finalized')
    if (b.patientId !== 'p-1' || b.encounterId !== 'e-1') return problem(409, 'record-context-mismatch')
    if (b.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: NOW })
    this.draft = { revision: d.revision + 1, soap: { subjective: String(b.subjective), objective: String(b.objective), assessment: String(b.assessment), plan: String(b.plan) } }
    return json({ revision: d.revision + 1, lastDraftedAt: NOW, clinicalAtOutsideServiceDate: false, quotations: [] })
  }
  private createRecord(b: Json): Response {
    const again = this.created.get(String(b.requestId))
    if (again !== undefined) return json(again)
    if (this.draft !== null) return problem(409, 'open-draft-exists', { recordId: 'r-1' })
    this.draft = { revision: 1, soap: { subjective: '', objective: '', assessment: '', plan: '' } }
    this.created.set(String(b.requestId), { recordId: 'r-1', revision: 1 })
    return json({ recordId: 'r-1', revision: 1 }, 201)
  }
  private finalizeRecord(b: Json): Response {
    const again = this.answered.get(String(b.requestId))
    if (again !== undefined) return json(again)
    if (this.draft === null) return problem(409, 'draft-already-finalized')
    if (b.expectedRevision !== this.draft.revision) return problem(409, 'draft-revision-conflict', { currentRevision: this.draft.revision, lastDraftedAt: NOW })
    const me = { staffId: 'd-1', displayName: '架空 一郎' }
    this.finalized = { recordId: 'r-1', versionId: 'r-1-v1', versionNumber: 1, author: me, finalizedAt: NOW, finalizedBy: me, clinicalAt: NOW, lastDraftedAt: NOW, ...this.draft.soap, voiding: null, rewriteOf: null, quotations: [], addenda: [] }
    this.draft = null
    const reply = { recordId: 'r-1', versionId: 'r-1-v1', versionNumber: 1, finalizedAt: NOW, encounterStatus: 'examination_finished' }
    this.answered.set(String(b.requestId), reply)
    return json(reply)
  }

  protected override exam(call: Call): Response {
    const { method, path, body } = call
    const at = `${method} ${path}`
    if (at === 'GET /api/encounters/e-1')
      return json(encounterDetail('e-1', haruko, {
        status: this.finalized === null ? 'in_examination' : 'examination_finished', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, openWork: [],
        revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null },
      }))
    if (at === 'GET /api/encounters/e-1/records')
      return json({
        encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], finalizedVersions: this.finalized === null ? [] : [this.finalized],
        myDrafts: this.draft === null ? [] : [{ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: this.draft.revision, clinicalAt: '2026-12-12T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: NOW, ...this.draft.soap, quotations: [], baseVersionId: null, correctionReason: null, rewriteOf: null }],
      })
    if (at === 'POST /api/encounters/e-1/records') return this.special('create', () => this.createRecord(body))
    if (at === 'PUT /api/records/r-1/draft') return this.special('save', () => this.saveRecord(body))
    if (at === 'POST /api/records/r-1/finalize') return this.special('finalize', () => this.finalizeRecord(body))
    if (at === 'GET /api/encounters/e-1/diseases') return json({ encounterId: 'e-1', patientId: 'p-1', current: [], cancelled: [] })
    if (at === 'GET /api/encounters/e-1/prescriptions') return json(listJson(this.rx, 'e-1'))
    if (at === 'POST /api/encounters/e-1/prescriptions') {
      this.addPrescription()
      return json({ prescriptionId: 'rx-1', revision: 1 }, 201)
    }
    if (at === 'PUT /api/prescriptions/rx-1/draft')
      return this.special('rx', () => {
        const d = this.rx.rxs[0]!.draft!
        if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { lastDraftedAt: NOW })
        Object.assign(d, { revision: d.revision + 1, dispensing: body.dispensing })
        return json({ revision: d.revision, lastDraftedAt: NOW, normalized: [], review: (listJson(this.rx, 'e-1').myDrafts as RxJson[])[0]!.review, availability: [{ lineNo: 1, availability: 'ok' }] })
      })
    if (at === 'GET /api/order-masters/usages')
      return json({ items: [{ releaseId: 'u-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZU0102', name: '1日2回 朝夕食後', timings: ['morning', 'evening'], timesPerDay: 2, durationKind: 'days' }] })
    if (method !== 'GET' && path.startsWith('/api/encounters/e-1/next-visit-guide')) return this.special('guide', fail500)
    return super.exam(call)
  }
}

// ---- 画面の操作 ----

type Options = { readonly noRecord?: boolean; readonly prescription?: boolean }
async function open({ noRecord = false, prescription = false }: Options = {}) {
  configure({ asyncUtilTimeout: 5000 })
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(NOW) }) // 片付けは documentKit の stop
  const desk = new ExamDesk()
  if (noRecord) desk.draft = null
  if (prescription) desk.addPrescription()
  vi.stubGlobal('fetch', vi.fn(desk.fetch))
  const onLogout = vi.fn(async () => undefined)
  render(<Workspace session={doctorSession} patient={null} onUnauthorized={() => undefined} onForbidden={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  await openExam()
  await waitFor(() => expect(s().readOnly).toBe(false))
  if (prescription) await waitFor(() => expect(orderTab(/^処方（下書き 1/)).toBeTruthy())
  await pause()
  return { desk, onLogout }
}
const s = () => {
  const el = document.getElementById('soap-subjective')
  if (!(el instanceof HTMLTextAreaElement)) throw new Error('S の欄がない')
  return el
}
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
const press = async (name: string | RegExp, scope: HTMLElement = document.body) => {
  const b = within(scope).getByRole('button', { name })
  expect(pressable(b), `［${String(name)}］を押せない`).toBe(true)
  fireEvent.click(b)
  await pause()
}
const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const pressSave = () => press('下書きを保存する')
const dialogs = () => screen.queryAllByRole('dialog')
const text = (el: Element = document.body) => squeeze(el.textContent)
const has = (part: string) => text().includes(squeeze(part))
/** 目に見える知らせ（枠の作りは、どちらでもよい）のうち、その文を含むもの。 */
const noticesWith = (part: string) => [...document.querySelectorAll<HTMLElement>('.notice, [data-kind]')].filter((n) => text(n).includes(squeeze(part)))
const pane = () => within(orders()).getByRole('tabpanel')
const openTab = async (name: RegExp) => {
  fireEvent.click(orderTab(name))
  await pause()
}
/** 処方の下書きを書き換える（保存は画面を離れる操作に任せる）。 */
async function writePrescription() {
  await openTab(/^処方/)
  type(within(pane()).getByRole('combobox', { name: '院外・院内' }), 'inside')
}
/** 病名を入れかけたままにする。 */
async function writeDisease() {
  await openTab(/^病名/)
  await waitFor(() => expect(pressable(within(pane()).getByRole('button', { name: '病名を付ける' }))).toBe(true))
  await press('病名を付ける', pane())
  type(within(pane()).getByRole('combobox', { name: '病名' }), '打っただけの病名')
  await pause()
}
/** 次回の目安の保存が、結果の分からないまま終わっている。 */
async function unknownGuide(desk: ExamDesk) {
  await openTab(/^次回の目安/)
  desk.plans.guide.push({ answer: lost })
  fireEvent.click(within(pane()).getByRole('radio', { name: '何週間後' }))
  type(within(pane()).getByLabelText('週の数*'), '4')
  await press('目安を保存する', pane())
  expect(within(pane()).getByRole('button', { name: '保存されたか確かめる' })).toBeTruthy()
}

type Way = { readonly name: string; readonly leave: string; readonly title: string; readonly go: () => Promise<void>; readonly on: string; readonly discard: string }
const move: Way = { name: '画面を移る', leave: '離れると', title: '画面を移る前に確かめてください', go: () => press('受付一覧', nav()), on: 'このまま移る', discard: '入力を捨てて移る' }
const logout: Way = { name: 'ログアウト', leave: 'ログアウトすると', title: 'ログアウトする前に確かめてください', go: () => press('ログアウト'), on: 'このままログアウトする', discard: '入力を捨ててログアウトする' }
const ways = [move, logout]
const askedOf = (w: Way) => screen.findByRole('dialog', { name: w.title })
const buttonsOf = (d: HTMLElement) => within(d).getAllByRole('button').map((b) => b.textContent)
/** 移り終えた・ログアウトを頼んだ。 */
async function expectLeft(w: Way, onLogout: ReturnType<typeof vi.fn>) {
  await waitFor(() => expect(dialogs()).toHaveLength(0))
  if (w === logout) await waitFor(() => expect(onLogout).toHaveBeenCalledTimes(1))
  else await waitFor(() => expect(document.getElementById('soap-subjective')).toBeNull())
}
const expectStayed = (onLogout: ReturnType<typeof vi.fn>) => {
  expect(dialogs()).toHaveLength(0)
  expect(onLogout).not.toHaveBeenCalled()
}

// ---- 文（画面の設計の追記 9節の原文） ----

const stayName = 'この画面に残る'
const notSaved = '保存できませんでした'
const unknownLine = (leave: string) => `診察の記録の入力を、下書きとして保存できたか確かめられませんでした。${leave}、確かめられないまま、入力が失われるか、下書きに残ります。残すときも、消すときも、先に［この画面に残る］を押してください。`
const failedLine = (leave: string) => `診察の記録の入力を、下書きとして保存できませんでした。${leave}、保存していない入力は失われます。`
const orderLine = '今回の指示（処方・検査・依頼）に、保存できたと確かめられていない入力があります。'
const diseaseLine = '入れかけの病名があります（病名は確定するまで保存されません）。'
const paneNotice = (how: string) => `保存できたか確かめられませんでした。入力は残っています。${how === '応答がない' ? '通信を確かめて、' : ''}もう一度［下書きを保存する］を押してください。`
const checkNetwork = (how: string) => (how === '応答がない' ? '通信を確かめて、' : '')
const revertUnknown = (how: string) => `診察の記録を下書きとして保存できたか確かめられませんでした。入力は残っています。状態を戻していません。${checkNetwork(how)}［下書きを保存する］を押し、保存できてから、もう一度［状態を戻す］を押してください。`
// #1598 で、丸ごと選ぶ形から、両方で変わった欄の残す文を選ぶ形に替わった（visit-flow.md 14.6.1）
const revertConflict = '状態を戻していません。この下書きは、あなたが'
const documentUnknown = (how: string) => `診察の記録を下書きとして保存できたか確かめられませんでした。入力は残っています。文書を書く画面へは移っていません。${checkNetwork(how)}［下書きを保存する］を押し、保存できてから、もう一度押してください。`
const documentConflict = '文書を書く画面へは移っていません。記録の面に並べた欄の残す文を選び、保存できてから、もう一度押してください。'
const finalizeHead = '診察の記録を確定できたかどうか分かっていません。'
const recordCheck = '先に記録の面で［確定されたか確かめる］を押してください。'

const hows = [
  ['500', fail500],
  ['応答がない', lost],
] as const
const landings = [
  ['サーバーでは終わっていた', true],
  ['サーバーでは終わっていなかった', false],
] as const
const typed = '離れる前に書いた訴え'

/** 窓が、保存できたか分からないことを書き、「できませんでした」「入力を捨てて」と言い切らない。 */
function expectUnknownWindow(d: HTMLElement, w: Way) {
  expect(text(d)).toContain(squeeze(unknownLine(w.leave)))
  expect(text(d)).not.toContain(notSaved)
  expect(text(d)).not.toContain('入力を捨てて')
  expect(buttonsOf(d)).toEqual([stayName, w.on])
}
/** 分からない保存を1回する（［下書きを保存する］）。 */
async function unknownSave(desk: ExamDesk, value: string, special: Special) {
  type(s(), value)
  desk.plans.save.push(special)
  await pressSave()
  expect(has('保存できたか確かめられませんでした')).toBe(true)
}

/** 両方で変わった欄を全部同じ側で選び、続きを書く。 */
async function choose(side: 'other' | 'mine') {
  expect(choices()).toEqual(['S（患者の訴え）'])
  for (const label of choices()) {
    fireEvent.click(sides(label)[side])
    await pause()
  }
  await press(resumeName)
}

describe('#1521 受入条件2・HZ-110：離れる前の記録の保存が、結果の分からない失敗で終わった（窓の文とボタン。見える大きさは画面の確認）', () => {
  it.each(ways.flatMap((w) => hows.flatMap(([how, answer]) => landings.map(([landing, wrote]) => [w.name, how, landing, w, answer, wrote] as const))))(
    '%s前の保存が %s（%s）：窓は「保存できませんでした」と言い切らず、［この画面に残る］で入力と記録の面の知らせが残り、要求は増えない。もう一度離れると、今の状態のとおりに進む',
    async (_, how, __, w, answer, wrote) => {
      const { desk, onLogout } = await open()
      type(s(), typed)
      desk.plans.save.push({ wrote, answer })
      await w.go()
      const d = await askedOf(w)
      expectUnknownWindow(d, w)
      expect(text(d), 'ほかに残っているものがなければ、最後の行は出さない').not.toContain('入れた内容は')
      expect(document.activeElement?.textContent).toBe(stayName)
      const sent = desk.sentWrites()
      expect(sent).toEqual(['PUT /api/records/r-1/draft'])

      await press(stayName, d)
      expectStayed(onLogout)
      expect(s().value).toBe(typed)
      expect(s().readOnly).toBe(false)
      expect(noticesWith(paneNotice(how))).toHaveLength(1)
      expect(has(notSaved), '記録の面・確定の帯も言い切らない').toBe(false)
      expect(desk.sentWrites(), '残るだけでは、保存を送らない').toEqual(sent)

      // 届いていたときは、前の revision のままの保存が重なるが、自分が送った文なので選ばせずに保存し直して進む（#1598）
      await w.go()
      await expectLeft(w, onLogout)
      expect(desk.draft!.soap.subjective).toBe(typed)
    },
  )

  it.each(ways)('最初の保存の「記録を作る」の応答がない（サーバーでは作れていた）ままの$name：同じ窓で、残って離れ直すと記録は1件のまま保存される', async (w) => {
    const { desk, onLogout } = await open({ noRecord: true })
    type(s(), typed)
    desk.plans.create.push({ wrote: true, answer: lost })
    await w.go()
    const d = await askedOf(w)
    expectUnknownWindow(d, w)
    await press(stayName, d)
    expect(s().value).toBe(typed)
    await w.go()
    await expectLeft(w, onLogout)
    const creates = desk.calls.filter((c) => c.method === 'POST' && c.path === '/api/encounters/e-1/records')
    expect(new Set(creates.map((c) => c.body.requestId)).size).toBe(1)
    expect(desk.draft!.soap.subjective).toBe(typed)
  })

  it.each(ways.flatMap((w) => landings.map(([landing, wrote]) => [w.on, landing, w, wrote] as const)))('［%s］（%s）：進む。下書きの破棄を送らず、保存もやり直さず、サーバーの下書きに触らない', async (_, __, w, wrote) => {
    const { desk, onLogout } = await open()
    type(s(), typed)
    desk.plans.save.push({ wrote, answer: fail500 })
    await w.go()
    const before = structuredClone(desk.draft)
    await press(w.on, await askedOf(w))
    await expectLeft(w, onLogout)
    await pause()
    expect(desk.sentWrites()).toEqual(['PUT /api/records/r-1/draft'])
    expect(desk.draft).toEqual(before)
    expect(desk.draft!.soap.subjective).toBe(wrote ? typed : '前の訴え')
  })
})

const refusals = [
  ['400', () => problem(400, 'validation')],
  ['403', () => problem(403, 'forbidden')],
  ['429', () => problem(429, 'too-many-requests')],
] as const

describe('#1521 受入条件2：断られたと決まる失敗だけなら、窓は今の文のまま（今も通る。分からないものと混ぜないことの確かめ）', () => {
  const expectFailedWindow = (d: HTMLElement, w: Way) => {
    expect(text(d)).toContain(squeeze(failedLine(w.leave)))
    expect(text(d)).not.toContain('保存できたか')
    expect(buttonsOf(d)).toEqual([stayName, w.discard])
  }
  it.each(ways.flatMap((w) => refusals.map(([how, answer]) => [w.name, how, w, answer] as const)))('%s前の保存が %s', async (_, __, w, answer) => {
    const { desk, onLogout } = await open()
    type(s(), typed)
    desk.plans.save.push({ answer })
    await w.go()
    const d = await askedOf(w)
    expectFailedWindow(d, w)
    await press(stayName, d)
    expectStayed(onLogout)
    expect(s().value).toBe(typed)
  })

  it('診療の日時が読めず、画面が送らずに止めた', async () => {
    const { desk } = await open()
    type(s(), typed) // 読めない日時だけでは、今も離れる前の窓は出ない
    await press('直す')
    type(screen.getByLabelText('時刻'), '99:99')
    await move.go()
    expectFailedWindow(await askedOf(move), move)
    expect(desk.sentWrites()).toEqual([])
  })

  it.each<[string, (desk: ExamDesk) => Promise<void>]>([
    ['分からない保存の後に、一度保存できていた', async (desk) => {
      await unknownSave(desk, typed, { answer: lost })
      await pressSave()
      expect(desk.draft!.soap.subjective).toBe(typed)
    }],
    ['分からない保存の後に別の画面の保存と重なり、残す文を選び終えていた', async (desk) => {
      await unknownSave(desk, typed, { answer: fail500 })
      desk.otherScreen('別の画面の訴え')
      await pressSave()
      await choose('mine')
      await press('選ばなかった文を消す')
      await press('文を消す', screen.getByRole('dialog', { name: '選ばなかった文を消す' }))
    }],
  ])('%s：その後の保存が 400 なら、前の「分からない」を持ち越さない', async (_, prepare) => {
    const { desk } = await open()
    await prepare(desk)
    type(s(), `${typed}と続きの直し`)
    desk.plans.save.push({ answer: () => problem(400, 'validation') })
    await move.go()
    expectFailedWindow(await askedOf(move), move)
  })
})

describe('#1521 受入条件2・HZ-110：前の保存が分からないまま、離れる前の保存が断られた・別の画面の保存と重なった（前の保存は届いていたことがある）', () => {
  it.each(ways.flatMap((w) => refusals.flatMap(([how, answer]) => landings.map(([landing, wrote]) => [w.name, how, landing, w, answer, wrote] as const))))('%s前の保存が %s（前の保存は、%s）：「保存できませんでした」に戻らない', async (_, __, ___, w, answer, wrote) => {
    const { desk, onLogout } = await open()
    await unknownSave(desk, typed, { wrote, answer: fail500 })
    type(s(), `${typed}と続き`)
    desk.plans.save.push({ answer })
    await w.go()
    const d = await askedOf(w)
    expectUnknownWindow(d, w)
    await press(stayName, d)
    expectStayed(onLogout)
    expect(s().value).toBe(`${typed}と続き`)
  })

  it.each(ways)('$name 前の保存が別の画面の保存と重なった：窓の文は同じで、残ると選ぶ欄が出ている。選ばずにもう一度離れても同じ文。選んだ後は、保存して離れられる', async (w) => {
    const { desk, onLogout } = await open()
    await unknownSave(desk, typed, { answer: lost })
    desk.otherScreen('別の画面の訴え')
    type(s(), `${typed}と続き`)
    for (const time of ['1回目', '選ばないままの2回目']) {
      await w.go()
      const d = await askedOf(w)
      expectUnknownWindow(d, w)
      await press(stayName, d)
      expectStayed(onLogout)
      expect(choices(), time).toEqual(['S（患者の訴え）'])
    }
    await choose('mine')
    // 選ばなかった文が残っている間は離れる前に確かめる（draftMergeLeave.acceptance）ので、読んだものとして消してから離れる
    await press('選ばなかった文を消す')
    await press('文を消す', screen.getByRole('dialog', { name: '選ばなかった文を消す' }))
    await w.go()
    await expectLeft(w, onLogout)
    expect(desk.draft!.soap.subjective).toBe(`${typed}と続き`)
  })
})

describe('#1521 受入条件2：記録のほかにも残っているものがあるときの、窓の行', () => {
  /** 並ぶ順に、全部ある。 */
  const expectInOrder = (d: HTMLElement, lines: readonly string[]) => {
    const at = lines.map((x) => text(d).indexOf(squeeze(x)))
    for (const [i, x] of lines.entries()) expect(at[i], x).toBeGreaterThanOrEqual(0)
    expect(at, '並ぶ順').toEqual([...at].sort((a, b) => a - b))
  }

  it.each(ways)('$name：記録が分からず、処方の保存も失敗し、入れかけの病名がある：「診察の記録」の行は1つで食い違わず、最後の行は「ほかの入れた内容は」', async (w) => {
    const { desk, onLogout } = await open({ prescription: true })
    await writePrescription()
    await writeDisease()
    type(s(), typed)
    desk.plans.save.push({ wrote: true, answer: fail500 })
    desk.plans.rx.push({ answer: fail500 })
    await w.go()
    const d = await askedOf(w)
    expectUnknownWindow(d, w)
    expectInOrder(d, [unknownLine(w.leave), orderLine, diseaseLine, `${w.leave}、ほかの入れた内容は失われます。`])
    expect(text(d).split('診察の記録').length - 1, '「診察の記録」の行は1つ').toBe(1)
    await press(stayName, d)
    expectStayed(onLogout)
    expect(s().value).toBe(typed)
  })

  it('記録と次回の目安が分からず、ほかに入力がない：目安の行を先に出し、「失われます」の最後の行は出さない', async () => {
    const { desk } = await open()
    await unknownGuide(desk)
    type(s(), typed)
    desk.plans.save.push({ answer: lost })
    await move.go()
    const d = await askedOf(move)
    expectUnknownWindow(d, move)
    expectInOrder(d, ['次回の目安を保存できたかどうか分かっていません。', unknownLine('離れると')])
    expect(text(d)).not.toContain('入れた内容は')
    expect(text(d)).not.toContain('失われます')
  })
})

describe('#1521 受入条件2：［状態を戻す］の前の保存の結果が分からない', () => {
  it.each(hows)('%s：窓を開かず、保存の失敗の知らせを置き換えた1つの知らせで、状態を戻していないことまで書く。保存できたら消え、もう一度押すと窓が開く', async (how, answer) => {
    const { desk } = await open()
    type(s(), typed)
    desk.plans.save.push({ answer })
    await press('状態を戻す')
    expect(dialogs()).toHaveLength(0)
    expect(noticesWith(revertUnknown(how))).toHaveLength(1)
    expect(noticesWith('確かめられませんでした'), '同じ失敗の知らせを2つ並べない').toHaveLength(1)
    expect(has(notSaved)).toBe(false)
    expect(has('保存できなかった入力')).toBe(false)
    expect(s().value).toBe(typed)
    expect(desk.sentWrites()).toEqual(['PUT /api/records/r-1/draft'])

    await pressSave()
    expect(desk.draft!.soap.subjective).toBe(typed)
    expect(has('状態を戻していません')).toBe(false)
    await press('状態を戻す')
    expect(screen.getByRole('dialog', { name: '受付の状態を戻す' })).toBeTruthy()
  })

  it('前の分からない保存の知らせが出ているときに押した：前の知らせを残さず、状態を戻していないことを書いた1つに置き換える', async () => {
    const { desk } = await open()
    await unknownSave(desk, typed, { answer: fail500 })
    desk.plans.save.push({ answer: fail500 })
    await press('状態を戻す')
    expect(dialogs()).toHaveLength(0)
    expect(noticesWith(revertUnknown('500'))).toHaveLength(1)
    expect(noticesWith('確かめられませんでした')).toHaveLength(1)
  })

  it('前の保存が分からない（500）まま、今度の保存が 400：窓を開かず、「保存できませんでした」に戻らない', async () => {
    const { desk } = await open()
    await unknownSave(desk, typed, { wrote: true, answer: fail500 })
    type(s(), `${typed}と続き`)
    desk.plans.save.push({ answer: () => problem(400, 'validation') })
    await press('状態を戻す')
    expect(dialogs()).toHaveLength(0)
    expect(noticesWith(revertUnknown('500'))).toHaveLength(1)
    expect(noticesWith(notSaved), '確定の帯も、前の保存が分からないままなら、断られた答えで「保存できませんでした」に戻らない（画面の設計の13節）').toHaveLength(0)
    expect(s().value).toBe(`${typed}と続き`)
  })

  it('分からない保存の後に別の画面の保存と重なった：窓を開かず、残す文を選ぶよう書き、選ぶ欄が出ている', async () => {
    const { desk } = await open()
    await unknownSave(desk, typed, { answer: fail500 })
    desk.otherScreen('別の画面の訴え')
    type(s(), `${typed}と続き`)
    await press('状態を戻す')
    expect(dialogs()).toHaveLength(0)
    expect(noticesWith(revertConflict)).toHaveLength(1)
    expect(noticesWith(notSaved), '確定の帯は、衝突では今の文のまま（画面の設計の2節）').toHaveLength(0)
    expect(has('もう一度［下書きを保存する］を押してください'), '押せないボタンを頼まない').toBe(false)
    expect(noticesWith('両方で変わった欄は、残す文を選んでください。')).toHaveLength(1)
    expect(choices()).toEqual(['S（患者の訴え）'])
    expect(desk.sentWrites().every((c) => c === 'PUT /api/records/r-1/draft')).toBe(true)
  })

  it('断られたと決まる 429 だけなら、今の文のまま（今も通る）', async () => {
    const { desk } = await open()
    type(s(), typed)
    desk.plans.save.push({ answer: () => problem(429, 'too-many-requests') })
    await press('状態を戻す')
    expect(dialogs()).toHaveLength(0)
    expect(noticesWith(notSaved).length).toBeGreaterThan(0)
    expect(has('保存できたか')).toBe(false)
  })
})

describe('#1521 受入条件2：文書を書く画面へ移る前の保存の結果が分からない', () => {
  const makeDocument = () => press('療養計画書を作る', docPane())

  it.each(hows)('%s：移らず、文書も作らず、「文書」の面に移っていないことまで書く。記録の面の知らせも残る。保存できた後に押すと移る', async (how, answer) => {
    const { desk } = await open()
    await openDocTab()
    type(s(), typed)
    desk.plans.save.push({ answer })
    await makeDocument()
    await pause()
    expect(text(docPane())).toContain(squeeze(documentUnknown(how)))
    expect(noticesWith(paneNotice(how))).toHaveLength(1)
    expect(has(notSaved)).toBe(false)
    expect(writing()).toBe(false)
    expect(dialogs()).toHaveLength(0)
    expect(desk.of(createPost)).toEqual([])
    expect(s().value).toBe(typed)

    await pressSave()
    await makeDocument()
    await waitFor(() => expect(writing()).toBe(true))
    expect(desk.draft!.soap.subjective).toBe(typed)
  })

  it('前の保存が分からない（500）まま、今度の保存が 400：移らず、文書も作らず、「文書」の面は「保存できませんでした」に戻らない', async () => {
    const { desk } = await open()
    await openDocTab()
    await unknownSave(desk, typed, { wrote: true, answer: fail500 })
    type(s(), `${typed}と続き`)
    desk.plans.save.push({ answer: () => problem(400, 'validation') })
    await makeDocument()
    await pause()
    expect(text(docPane())).toContain(squeeze(documentUnknown('500')))
    expect(text(docPane())).not.toContain(notSaved)
    expect(writing()).toBe(false)
    expect(desk.of(createPost)).toEqual([])
    expect(s().value).toBe(`${typed}と続き`)
  })

  it('分からない保存の後に別の画面の保存と重なった：移らず、文書も作らず、記録の面で残す文を選ぶよう書く', async () => {
    const { desk } = await open()
    await openDocTab()
    await unknownSave(desk, typed, { answer: lost })
    desk.otherScreen('別の画面の訴え')
    type(s(), `${typed}と続き`)
    await makeDocument()
    await pause()
    expect(text(docPane())).toContain(squeeze(documentConflict))
    expect(noticesWith(notSaved), '確定の帯は、衝突では今の文のまま（画面の設計の2節）').toHaveLength(0)
    expect(writing()).toBe(false)
    expect(desk.of(createPost)).toEqual([])
    expect(choices()).toEqual(['S（患者の訴え）'])
  })

  it('断られたと決まる 429 だけなら、今の文のまま（今も通る）', async () => {
    const { desk } = await open()
    await openDocTab()
    type(s(), typed)
    desk.plans.save.push({ answer: () => problem(429, 'too-many-requests') })
    await makeDocument()
    expect(text(docPane())).toContain(squeeze('診察の下書きを保存できませんでした。入力は残っています。'))
    expect(has('保存できたか')).toBe(false)
    expect(desk.of(createPost)).toEqual([])
  })
})

describe('#1521 受入条件1・2：確定の結果が分からない間に、離れる・戻す・文書へ移る（記録を「保存できなかった」に数えない。画面の設計の追記 9.4）', () => {
  /** 確定が分からないまま、窓を［やめる］で閉じた。 */
  async function unknownFinalize(answer: () => Response) {
    const opened = await open()
    await press('内容を確かめて確定する')
    opened.desk.plans.finalize.push({ wrote: true, answer })
    const d = screen.getByRole('dialog', { name: '記録を確定する' })
    await press('確定する', d)
    await press('やめる', d)
    expect(has('確定できたかどうか分かっていません')).toBe(true)
    return opened
  }
  /** 確定が分からない間に、処方を書き始める（処方の保存はできる）。 */
  async function startPrescription() {
    await openTab(/^処方/)
    await press('新しい処方を書く', pane())
    await waitFor(() => expect(within(pane()).queryByRole('combobox', { name: '院外・院内' })).not.toBeNull())
    await writePrescription()
  }

  it.each(ways.flatMap((w) => hows.flatMap(([how, answer]) => ([['処方の書きかけ', startPrescription], ['入れかけの病名', writeDisease]] as const).map(([what, write]) => [w.name, how, what, w, answer, write] as const))))(
    '%s（確定が %s、%sがある）：確定できたか分かっていないことと、確かめるボタンも消えることを、並びの先頭に書く。「保存できませんでした」と書かない',
    async (_, __, what, w, answer, write) => {
      const { onLogout } = await unknownFinalize(answer)
      await write()
      await w.go()
      const d = await askedOf(w)
      const line = `${finalizeHead}${w.leave}、確かめるための［確定されたか確かめる］も消えます。${recordCheck}`
      expect(text(d)).toContain(squeeze(line))
      expect(text(d)).not.toContain(notSaved)
      expect(text(d)).not.toContain('保存できたか')
      if (what === '入れかけの病名') expect(text(d).indexOf(squeeze(diseaseLine)), '確定の行の後').toBeGreaterThan(text(d).indexOf(squeeze(line)))
      expect(buttonsOf(d), 'ボタンは今のまま').toEqual([stayName, w.discard])
      await press(stayName, d)
      expectStayed(onLogout)
      expect(screen.getByRole('button', { name: '確定されたか確かめる' })).toBeTruthy()
      expect(s().readOnly).toBe(true)
    },
  )

  it.each(ways)('$name：ほかに書きかけがなければ、今と同じく窓を出さずに進む（今も通る）', async (w) => {
    const { desk, onLogout } = await unknownFinalize(lost)
    const sent = desk.sentWrites()
    await w.go()
    await expectLeft(w, onLogout)
    expect(desk.sentWrites()).toEqual(sent)
  })

  it.each(hows)('［状態を戻す］（確定が %s、処方の書きかけがある）：窓を開かず、確定できたか分かっていないことと、戻していないことを書く', async (_, answer) => {
    await unknownFinalize(answer)
    await startPrescription()
    await press('状態を戻す')
    expect(dialogs()).toHaveLength(0)
    expect(noticesWith(`${finalizeHead}状態を戻していません。${recordCheck}`)).toHaveLength(1)
    expect(has(notSaved)).toBe(false)
    expect(has('保存できなかった入力')).toBe(false)
    expect(screen.getByRole('button', { name: '確定されたか確かめる' })).toBeTruthy()
  })

  it.each(hows.flatMap(([how, answer]) => [[how, '処方の書きかけがある', answer, true], [how, 'ほかに書きかけがない', answer, false]] as const))('文書へ移る（確定が %s、%s）：移らず、文書も作らず、確定できたか分かっていないことを書く', async (_, __, answer, write) => {
    const { desk } = await unknownFinalize(answer)
    if (write) await startPrescription()
    await openDocTab()
    await press('療養計画書を作る', docPane())
    await pause()
    expect(text(docPane())).toContain(squeeze(`${finalizeHead}文書を書く画面へは移っていません。${recordCheck}`))
    expect(has(notSaved)).toBe(false)
    expect(writing()).toBe(false)
    expect(desk.of(createPost)).toEqual([])
  })
})
