// #1362（予診の画面P の記録の操作。リスクA。UI-6-2・UI-7-4・UI-7-5・UI-7-6・UI-7-9）の受入テスト。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は、チケットの【画面の設計】のコメント（2.1〜2.6節と3節の表）。約束は「誰がいつ記録を確定したか」：押していないのに記録しない、同じ測定を2件にしない、別の患者・受付の画面に当てない。
// 確かめないもの：面を送らずに見えるか・実際の Enter・押す点の位置（jsdom は配置を計算しない。web/e2e/preinterview-record.e2e.ts で確かめる）。
// 業務の枠と、予診の訂正・取消の偽のサーバーは preinterviewEditKit.test.tsx のもの。作成の口だけをここに足す（判定の順は PreinterviewEndpoints.cs の CreatePreinterviewAsync と同じ）。架空の患者だけを使う。
// ボタンと知らせは入力の欄（form）の外の帯に移るので、画面全体から探す。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { visits, type Call, type EncounterKey, type Json } from '../questionnaires/testkit.test'
import { Workspace } from '../shell/Workspace'
import {
  callsTo, clockAt, expectSays, findCard, holder, locked, nav, nurseA, nurseB, openP, preinterview, problem, reply, resendName, screenSays, servePreinterviews, settle, show, textOf, wholeText, type Field, type ItemId, type Kit, type Values,
} from './preinterviewEditKit.test'

// ---- 作成の口（6.2） ----

type Sent = { itemId: ItemId; unit: string; value: number; confirmOutOfRange: boolean }
type Create = {
  /** 本物と同じ判定をして記録する。 */
  readonly respond: (c: Call) => Response
  /** 次の作成の要求への答え（1つずつ使う。空なら本物と同じ）。 */
  readonly next: ((c: Call) => Response | Promise<Response>)[]
  /** 受付が取り消された。 */
  cancelled: boolean
}
const createPath = /^\/api\/encounters\/(e-[1-4])\/preinterviews$/
const offline = () => Promise.reject(new TypeError('offline'))

function serveCreate(kit: Kit): Create {
  const done = new Map<string, { content: string; id: string; encounterId: string }>()
  const tokyoDay = (iso: string) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(iso))
  const create: Create = {
    next: [],
    cancelled: false,
    respond: (c) => {
      const encounterId = createPath.exec(c.path)![1] as EncounterKey
      const b = c.body
      if (b.patientId !== visits[encounterId].patientId) return problem(409, 'preinterview-context-mismatch')
      const sent = b.measurements as Sent[]
      const measuredAt = String(b.measuredAt)
      const content = JSON.stringify([Date.parse(measuredAt), b.interview ?? null, sent.map((m) => [m.itemId, m.unit, m.value])])
      const before = done.get(String(b.requestId))
      const answer = (id: string) => ({ preinterviewId: id, versionId: `${id}-v1`, versionNumber: 1, encounterStatus: 'pre_examined' })
      if (before !== undefined) return before.content === content && before.encounterId === encounterId ? reply(answer(before.id)) : problem(409, 'request-id-reused')
      if (create.cancelled) return problem(409, 'encounter-cancelled')
      const of = (m: Sent) => kit.items.find((i) => i.itemId === m.itemId)
      if (sent.some((m) => of(m) === undefined)) return problem(400, 'measurement-item-unknown')
      if (Date.parse(measuredAt) > Date.now() + 5 * 60_000) return problem(400, 'measured-at-in-future')
      if (tokyoDay(measuredAt) !== '2026-12-17') return problem(400, 'measured-at-outside-service-date')
      if (sent.length === 0 && typeof b.interview !== 'string') return problem(400, 'preinterview-empty')
      const outside: Json[] = []
      const values: Values = {}
      for (const m of sent) {
        const i = of(m)!
        if (Number(m.value.toFixed(i.decimalPlaces)) !== m.value) return problem(400, 'measurement-value-invalid', { itemId: m.itemId })
        values[m.itemId] = m.value.toFixed(i.decimalPlaces)
        if (i.rangeLow !== null && i.rangeHigh !== null && (m.value < Number(i.rangeLow) || m.value > Number(i.rangeHigh)) && !m.confirmOutOfRange) outside.push({ itemId: m.itemId, value: values[m.itemId], rangeLow: i.rangeLow, rangeHigh: i.rangeHigh })
      }
      if (outside.length > 0) return problem(422, 'out-of-range-unconfirmed', { outOfRange: outside })
      const id = `pi-new-${done.size + 1}`
      const local = new Date(Date.parse(measuredAt) + 9 * 3600_000).toISOString().slice(0, 19)
      kit.pis.push(preinterview(id, encounterId, local, values, { by: kit.me, interview: (b.interview as string | undefined) ?? null }))
      done.set(String(b.requestId), { content, id, encounterId })
      return reply(answer(id), 201)
    },
  }
  const usual = kit.server.first
  kit.server.first = (c) => (c.method === 'POST' && createPath.test(c.path) ? (create.next.shift() ?? create.respond)(c) : usual(c))
  return create
}

let kit: Kit
let create: Create
/** サーバーでは記録されて、応答だけが届かない。 */
const lost = (c: Call) => {
  create.respond(c)
  return offline()
}
/** サーバーでは記録されたのに、決めた答えが返る（中継の断りなど）。 */
const recordedBut = (answer: () => Response) => (c: Call) => {
  create.respond(c)
  return answer()
}
const noCode = (status: number) => reply({ title: 'x', status }, status)
const range = (id: ItemId, low: string, high: string) => Object.assign(kit.items.find((i) => i.itemId === id)!, { rangeLow: low, rangeHigh: high })

beforeEach(() => {
  clockAt('2026-12-17T10:20:00')
  kit = servePreinterviews([])
  create = serveCreate(kit)
})

// ---- 画面の操作 ----

const recordName = '予診を記録する'
const busyName = '予診を記録しています…'
const confirmName = '値を確かめたので保存する'
const plain = (text: string) => text.replace(/[\s　]+/g, '')
const posts = () => callsTo(kit.server, 'POST', createPath)
const bodies = () => posts().map((c) => c.body)
const listReads = (e: EncounterKey = 'e-1') => callsTo(kit.server, 'GET', new RegExp(`^/api/encounters/${e}/preinterviews$`)).length
const form = () => screen.getByRole('form', { name: recordName })
const entry = (name: string) => within(form()).getByLabelText<Field>(new RegExp(`^${name}`))
const entries = () => [...form().querySelectorAll<Field>('input, textarea')]
const measuredField = () => screen.getByLabelText<HTMLInputElement>('測った日')
const timeField = () => screen.getByLabelText<HTMLInputElement>('時刻')
/** 「2026-12-17T10:40」の形の日時を、「測った日」と「時刻」の2つの欄に入れる（#777）。空は両方を空にする。 */
function setMeasured(value: string): void {
  const [date = '', time = ''] = value.split('T')
  fireEvent.change(measuredField(), { target: { value: date.replaceAll('-', '/') } })
  fireEvent.change(timeField(), { target: { value: time } })
}
const theButton = (name: string) => screen.getByRole<HTMLButtonElement>('button', { name })
const noButton = (name: string) => expect(screen.queryByRole('button', { name }), `［${name}］が出ている`).toBeNull()
const fill = (name: string, value: string) => fireEvent.change(entry(name), { target: { value } })
/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す（detail は続けて押した回数。0 はキーボード）。 */
function press(name: string, detail = 0): void {
  const target = theButton(name)
  target.focus()
  fireEvent.click(target, { detail })
}
/** 看護師で画面P を開き、欄が出そろうまで待つ。 */
async function open(e: EncounterKey = 'e-1'): Promise<void> {
  await openP(e)
  await settle()
}
async function openNurse(): Promise<void> {
  show(nurseA)
  await open()
}
/**
 * 欄の Enter で、ブラウザが form を送る決まり（HTML の implicit submission）をなぞる。jsdom は合成したキーでは送らず、空振りになるため。
 * 送信のボタン（form 属性で外から結んだものも）があれば、それを押す。なければ、1行の欄が1つだけの form はそのまま送られる。
 */
function enter(target: Field): void {
  const notPrevented = fireEvent.keyDown(target, { key: 'Enter' })
  const owner = target.form
  if (!notPrevented || owner === null || target instanceof HTMLTextAreaElement) return
  const controls = [...owner.elements]
  const submit = controls.find((x): x is HTMLButtonElement | HTMLInputElement => (x instanceof HTMLButtonElement || x instanceof HTMLInputElement) && x.type === 'submit')
  if (submit !== undefined) {
    if (!submit.disabled) fireEvent.click(submit)
  } else if (controls.filter((x) => x instanceof HTMLInputElement).length === 1) fireEvent.submit(owner)
}
/** フォーカスが、その文の知らせにある（面・form ごとフォーカスしたものは数えない）。 */
const focusOnNotice = (text: string) =>
  waitFor(() => {
    const at = document.activeElement!
    expect(at, 'フォーカスが body に落ちた').not.toBe(document.body)
    expect(textOf(at)).toContain(plain(text))
    expect(at.querySelector('input, textarea'), '知らせでなく、欄を含む区画にフォーカスがある').toBeNull()
  })
const focusOn = (el: () => Element) => waitFor(() => expect(document.activeElement).toBe(el()))

const recorded = '予診を記録しました。受付の状態：予診済み'
const unknown = '予診を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。同じ内容を送るので、二重には記録しません。'
const checkList = '前に送った予診が記録されたかは、確かめられませんでした。上の並びに、測った日時が 2026/12/17 10:20 の予診があるかを確かめてください。'
const outside = '入力の確かめ：範囲の外の値があります。値を確かめてから保存してください。'
const denies = /していません|できませんでした/

/** 「結果が分からない」の形：送り直すボタンだけが出て、欄は値が見えるまま書けない。 */
function expectUnknownShape(): void {
  expect(theButton(resendName)).toBeTruthy()
  noButton(recordName)
  noButton(confirmName)
  expect(entries().length).toBeGreaterThan(1)
  for (const f of entries()) expect(locked(f), `${f.labels?.[0]?.textContent} が書ける`).toBe(true)
}
function expectWritable(): void {
  expect(theButton(recordName)).toBeTruthy()
  noButton(resendName)
  for (const f of entries()) expect(locked(f), `${f.labels?.[0]?.textContent} が書けない`).toBe(false)
}
/** 脈拍 68・体重 58.4・聞き取りを入れて送り、結果が分からなくなったところ。 */
async function toUnknown(how: (c: Call) => Response | Promise<Response> = lost): Promise<void> {
  fill('脈拍', '68')
  fill('体重', '58.4')
  fill('聞き取り', '架空の聞き取り')
  create.next.push(how)
  press(recordName)
  await expectSays(unknown)
  await waitFor(() => expectUnknownShape())
}

// ---- 受入条件1：欄の Enter ----

describe('#1362 受入条件1（UI-7-5・HZ-192）：予診の欄で Enter を押しても記録されない。記録は［予診を記録する］を押したときだけ', () => {
  it('測定の7つの欄と測った日時のどれで Enter を押しても、作成の要求は0件で入力が残り、次の欄へも移らない。押せば1件だけ記録される', async () => {
    await openNurse()
    fill('脈拍', '68')
    fill('体重', '58.4')
    const fields = entries().filter((f) => f instanceof HTMLInputElement)
    expect(fields).toHaveLength(9)
    for (const f of fields) {
      f.focus()
      enter(f)
      await settle()
      expect(posts(), `${f.labels?.[0]?.textContent} の Enter で記録された`).toHaveLength(0)
      expect(document.activeElement).toBe(f)
    }
    expect([entry('脈拍').value, entry('体重').value]).toEqual(['68', '58.4'])
    expect(fireEvent.keyDown(entry('聞き取り'), { key: 'Enter' }), '聞き取りの Enter は改行のまま').toBe(true)
    press(recordName)
    await expectSays(recorded)
    expect(kit.pis.map((p) => p.versions[0]!.values)).toEqual([{ 'i-pulse': '68', 'i-weight': '58.4' }])
  })

  it('1行の欄が測った日時だけの form（測定の項目がない医療機関）でも、Enter で聞き取りが記録されない（送信のボタンがなくても、ブラウザは form を送る）', async () => {
    kit.items = []
    await openNurse()
    fill('聞き取り', '書きかけ')
    enter(measuredField())
    fireEvent.submit(form()) // どの作りでも、form の送信そのものから記録しない
    await settle()
    expect(posts()).toHaveLength(0)
    expect(entry('聞き取り').value).toBe('書きかけ')
  })

  it('送っている間と、結果が分からない間の Enter でも、要求は増えない', async () => {
    await openNurse()
    const held = holder()
    fill('体重', '58.4')
    create.next.push((c) => held.hold(c))
    press(recordName)
    await waitFor(() => expect(posts()).toHaveLength(1))
    enter(entry('体重'))
    await settle()
    expect(posts(), '送っている間').toHaveLength(1)
    await held.fail()
    await expectSays(unknown)
    for (const f of entries()) enter(f)
    await settle()
    expect(posts(), '結果が分からない間').toHaveLength(1)
  })
})

// ---- 受入条件3：フォーカス ----

const pageTitle = () => screen.getByRole('heading', { name: /^予診\s*対象：患者ID/ })

describe('#1362 受入条件3（UI-7-4）：画面P を開いた直後のフォーカスが body に落ちない', () => {
  it('開いたら見出しにあり、並びと項目の両方を読み終えるまで動かない。読み終えたら最初の測定の欄か見出しにある（面を送らずに見えるかで決まる。どちらになるかは通し試験）', async () => {
    const held = holder()
    const usual = kit.server.first
    let holding = true
    kit.server.first = (c) => (holding && c.method === 'GET' && createPath.test(c.path) ? held.hold(c) : usual(c))
    show(nurseA)
    await openP('e-1') // 項目は読めて欄が出ている。並びはまだ
    await focusOn(pageTitle)
    await settle()
    expect(document.activeElement).toBe(pageTitle())
    expect(held.pending).toHaveLength(1)
    holding = false
    await held.deliver(0, (c) => usual(c) as Response)
    await settle()
    expect([pageTitle(), entry('血圧（上）')]).toContain(document.activeElement)
  })

  it.each([
    ['測定の項目', /^\/api\/measurement-items$/],
    ['予診の並び', createPath],
  ] as const)('%sを読めなかったときも、body に落ちない', async (_, path) => {
    const usual = kit.server.first
    kit.server.first = (c) => (c.method === 'GET' && path.test(c.path) ? noCode(503) : usual(c))
    await openNurse()
    expect(document.activeElement).not.toBe(document.body)
    expect(pageTitle() === document.activeElement || form().contains(document.activeElement)).toBe(true)
  })

  it('読む間に職員がほかの所へフォーカスを移していたら、読み終えても奪わない', async () => {
    const held = holder()
    const usual = kit.server.first
    let holding = true
    kit.server.first = (c) => (holding && c.method === 'GET' && createPath.test(c.path) ? held.hold(c) : usual(c))
    show(nurseA)
    await openP('e-1')
    await focusOn(pageTitle)
    const elsewhere = nav().getByRole('button', { name: '受付一覧' })
    elsewhere.focus()
    holding = false
    await held.deliver(0, (c) => usual(c) as Response)
    await settle()
    expect(document.activeElement).toBe(elsewhere)
  })
})

describe('#1362 受入条件3（UI-7-6・UI-7-9）：記録の成功・失敗の後のフォーカスは、知らせか、直す欄にある', () => {
  it('記録できた：知らせへ移り、欄は空に戻る。知らせは、次の値を入れ始めても残る', async () => {
    await openNurse()
    fill('脈拍', '68')
    fill('聞き取り', '架空の聞き取り')
    press(recordName)
    await expectSays(recorded)
    await focusOnNotice(recorded)
    await waitFor(() => expect(findCard('pi-new-1')).not.toBeNull())
    await focusOnNotice(recorded) // 並びの読み直しの後も奪われない
    expect([entry('脈拍').value, entry('聞き取り').value]).toEqual(['', ''])
    expectWritable()
    fill('脈拍', '7')
    await settle()
    expect(screenSays(recorded)).toBe(true)
  })

  const at = (value: string) => () => setMeasured(value)
  /** 欄の誤り：入れ方、知らせの文、フォーカスの行き先の欄。 */
  const wrong: [string, () => void, string, string][] = [
    ['測定値が数字でない', () => fill('体重', '58.4kg'), '体重の値が正しくありません', '体重'],
    ['小数の桁が多い（サーバーの 400。項目つき）', () => fill('脈拍', '68.5'), '測定値が正しくありません', '脈拍'],
    ['測った日時が今より先', at('2026-12-17T10:40'), '測った日時が今より先です。', '測った日時'],
    ['測った日時が受付の日と違う', at('2026-12-16T10:00'), '測った日時が受付の日と違います。', '測った日時'],
    ['測った日時が空', at(''), '測った日は 2026/12/15、時刻は 24時間制の 09:55 の形で入れてください。', '測った日時'],
    ['聞き取りに使えない文字', () => create.next.push(() => reply({ title: 'x', status: 400, errors: { interview: ['使えない文字が含まれています'] } }, 400)), '使えない文字が含まれています', '聞き取り'],
  ]
  it.each(wrong)('%s：その欄へ移り、aria-invalid が付き、入力は残る。その欄を直すと知らせと印が消える', async (_, prepare, text, name) => {
    await openNurse()
    fill('身長', '158.2')
    fill('聞き取り', '架空の聞き取り')
    prepare()
    const target = name === '測った日時' ? measuredField : () => entry(name)
    const kept = target().value
    press(recordName)
    await expectSays(text)
    await focusOn(target)
    expect(target().getAttribute('aria-invalid')).toBe('true')
    expect([entry('身長').value, entry('聞き取り').value, target().value]).toEqual(['158.2', '架空の聞き取り', kept])
    expect(kit.pis).toHaveLength(0)
    expectWritable()
    if (name === '測った日時') setMeasured('2026-12-17T10:10')
    else fireEvent.change(target(), { target: { value: name === '聞き取り' ? '直した文' : '60' } })
    await waitFor(() => expect(screenSays(text), '直した後も、誤りの知らせが残っている').toBe(false))
    expect(target().getAttribute('aria-invalid')).not.toBe('true')
  })

  it.each([
    ['測定の項目がある：最初の測定の欄', false, '血圧（上）'],
    ['測定の項目がない：聞き取り', true, '聞き取り'],
  ] as const)('何も入れずに押した（%s）へ移る', async (_, noItems, name) => {
    if (noItems) kit.items = []
    await openNurse()
    press(recordName)
    await expectSays('測定値か聞き取りを入れてください。')
    await focusOn(() => entry(name))
    expect(kit.pis).toHaveLength(0)
  })

  it('範囲の外（422）：範囲の外の最初の欄へ移る。別の欄・測った日時・聞き取りのどれを直しても、「範囲の外の値があります」は消える。測定値を直すと確かめのボタンも消える', async () => {
    range('i-pulse', '40', '200')
    range('i-weight', '10.0', '300.0')
    await openNurse()
    fill('血圧（上）', '138')
    fill('脈拍', '720')
    fill('体重', '584')
    const edits = [() => fill('体重', '585'), () => fill('聞き取り', '確かめた'), () => setMeasured('2026-12-17T10:15')]
    for (const [i, edit] of edits.entries()) {
      press(recordName)
      await waitFor(() => theButton(confirmName))
      await expectSays(outside)
      await focusOn(() => entry('脈拍'))
      edit()
      await waitFor(() => expect(screenSays(outside), `直し方${i + 1}`).toBe(false))
      if (i === 0) noButton(confirmName)
      fill('体重', '584')
    }
    expect(kit.pis).toHaveLength(0)
  })

  it.each([
    ['患者・受付が合わない（409）', (): unknown => create.next.push(() => problem(409, 'preinterview-context-mismatch')), '開いている患者・受付と違います。受付一覧から開き直してください。'],
    ['取り消された受付（409）', (): unknown => (create.cancelled = true), '取り消された受付です。'],
    ['権限がない（403）', (): unknown => create.next.push(() => noCode(403)), 'この操作の権限がありません。'],
  ] as const)('%s：記録されず、知らせへ移り、入力は残る', async (_, prepare, text) => {
    await openNurse()
    fill('体重', '58.4')
    prepare()
    press(recordName)
    await expectSays(text)
    await focusOnNotice(text)
    expect(entry('体重').value).toBe('58.4')
    expect(kit.pis).toHaveLength(0)
    noButton(resendName)
  })

  it.each([
    ['記録できた', (c: Call) => create.respond(c), recorded],
    ['欄の誤り', () => problem(400, 'measured-at-in-future'), '測った日時が今より先です。'],
    ['結果が分からない', () => noCode(500), unknown],
  ] as const)('待つ間に職員がフォーカスをほかの所へ移していたら、応答（%s）が届いても奪わない', async (_, answer, text) => {
    await openNurse()
    const held = holder()
    fill('体重', '58.4')
    create.next.push((c) => held.hold(c))
    press(recordName)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    const elsewhere = nav().getByRole('button', { name: '受付一覧' })
    elsewhere.focus()
    await held.deliver(0, answer)
    await expectSays(text)
    await settle()
    expect(document.activeElement).toBe(elsewhere)
  })
})

// ---- 記録している間 ----

describe('#1362 画面の設計 2.3（UI-7-9・HZ-110）：記録している間は、二重に送れず、打った字が後から黙って消えない', () => {
  it('ボタンは aria-disabled でフォーカスを残し、欄は全部読むだけ、テンプレートも押せない。もう一度押しても1件だけ。終わると欄が空で書ける', async () => {
    await openNurse()
    const held = holder()
    fill('脈拍', '68')
    fill('聞き取り', '架空の聞き取り')
    create.next.push((c) => held.hold(c))
    press(recordName)
    const busy = await screen.findByRole<HTMLButtonElement>('button', { name: busyName })
    expect(busy.getAttribute('aria-disabled')).toBe('true')
    expect(busy.disabled, 'disabled にするとフォーカスが body に落ちる').toBe(false)
    expect(document.activeElement).toBe(busy)
    for (const f of entries()) expect(locked(f), `${f.labels?.[0]?.textContent} が書ける`).toBe(true)
    expect([entry('脈拍').value, entry('聞き取り').value]).toEqual(['68', '架空の聞き取り'])
    const template = theButton('テンプレート')
    expect(template.disabled || template.getAttribute('aria-disabled') === 'true').toBe(true)
    fireEvent.click(template)
    expect(screen.queryByRole('dialog')).toBeNull()
    fireEvent.click(busy, { detail: 1 })
    fireEvent.click(busy)
    await settle()
    expect(posts()).toHaveLength(1)
    await held.deliver(0, create.respond)
    await expectSays(recorded)
    expect(kit.pis).toHaveLength(1)
    expectWritable()
    expect(entry('脈拍').value).toBe('')
  })

  it('描き直しの前に2回目の押しが届いても、1回だけ送る', async () => {
    await openNurse()
    fill('脈拍', '68')
    const target = theButton(recordName)
    await act(async () => {
      target.click()
      target.click()
    })
    await expectSays(recorded)
    expect(posts()).toHaveLength(1)
  })
})

// ---- 2度押し ----

describe('#1362 画面の設計 2.3（HZ-104・HZ-132）：応答が返った後に続けて届いた2回目の押しを受けない。受けなかった押しから1秒あければ受ける', () => {
  /** 押しの間を測る時計（訂正の窓の守りと同じ performance.now。preinterviewEditing.test.tsx と同じ形）。 */
  let clock = 5_000
  beforeEach(() => {
    clock = 5_000
    vi.spyOn(performance, 'now').mockImplementation(() => clock)
    return () => vi.restoreAllMocks()
  })
  it.each([
    ['記録できた', (): unknown => undefined, recorded, recordName],
    ['範囲の外（422）', (): unknown => range('i-pulse', '40', '200'), outside, recordName],
    ['何も入れていない（400）', (): unknown => fill('脈拍', ''), '測定値か聞き取りを入れてください。', recordName],
    ['結果が分からない', (): unknown => create.next.push(offline), unknown, resendName],
  ] as const)('%s：2度押しと数えられる2回目も、600ミリ秒おきの3回も送らず、知らせが残る。間を置いた押しは送る', async (_, prepare, text, name) => {
    await openNurse()
    fill('脈拍', '720')
    prepare()
    press(recordName, 1)
    await expectSays(text)
    await waitFor(() => theButton(name))
    const before = posts().length
    fireEvent.click(theButton(name), { detail: 2 })
    for (let i = 0; i < 3; i++) {
      clock += 600
      fireEvent.click(theButton(name), { detail: 1 })
    }
    await settle()
    expect(posts(), '続けての押しで送った').toHaveLength(before)
    expect(screenSays(text), '続けての押しで知らせが替わった').toBe(true)
    clock += 1_000
    if (text !== unknown) fill('脈拍', '70')
    fireEvent.click(theButton(name), { detail: 1 })
    await waitFor(() => expect(posts()).toHaveLength(before + 1))
  })
})

// ---- 受入条件4：結果が分からない ----

describe('#1362 受入条件4（HZ-104）：応答だけが届かなかった後に送り直しても、予診は2件にならない', () => {
  it.each([
    ['応答がない', lost],
    ['5xx', recordedBut(() => noCode(502))],
    ['知らない符号', recordedBut(() => problem(409, 'fictional-unknown-code'))],
    ['符号のない 400', recordedBut(() => noCode(400))],
  ] as const)('%s：言い切らない注意に替わり、値は見えるが書けず、送り直す操作だけになる。送り直しは1回目と同じ本文・同じ requestId で、予診は1件のまま完了になる', async (_, how) => {
    await openNurse()
    const reads = listReads()
    await toUnknown(how)
    await focusOnNotice(unknown)
    expect(wholeText()).not.toMatch(denies)
    expect([entry('脈拍').value, entry('体重').value, entry('聞き取り').value, measuredField().value, timeField().value]).toEqual(['68', '58.4', '架空の聞き取り', '2026/12/17', '10:20'])
    await waitFor(() => expect(listReads(), '並びを読み直していない').toBeGreaterThan(reads))
    clockAt('2026-12-17T10:27:00') // 送り直しまでに時がたっても、測った日時は1回目のまま
    press(resendName)
    await expectSays(recorded)
    expect(bodies()).toHaveLength(2)
    expect(bodies()[1]).toEqual(bodies()[0])
    expect(kit.pis.map((p) => [p.encounterId, p.patientId])).toEqual([['e-1', 'p-1']])
    await focusOnNotice(recorded)
    expectWritable()
    expect([entry('脈拍').value, entry('体重').value, entry('聞き取り').value]).toEqual(['', '', ''])

    // 次の測定は、別の予診として記録できる
    fill('体重', '58.6')
    press(recordName)
    await waitFor(() => expect(kit.pis).toHaveLength(2))
    expect(bodies()[2]!.requestId).not.toBe(bodies()[0]!.requestId)
  })

  it('1回目がサーバーに届いていなかったときは、送り直しで1件だけ記録される', async () => {
    await openNurse()
    await toUnknown(offline)
    expect(kit.pis).toHaveLength(0)
    press(resendName)
    await expectSays(recorded)
    expect(kit.pis).toHaveLength(1)
    expect(bodies()[1]).toEqual(bodies()[0])
  })

  it('並びに同じ値の予診（別の職員のもの）が出ても、画面が「記録できた」と決めない', async () => {
    await openNurse()
    await toUnknown(() => {
      kit.pis.push(preinterview('pi-other', 'e-1', '2026-12-17T10:20:00', { 'i-pulse': '68', 'i-weight': '58.4' }, { by: nurseB, interview: '架空の聞き取り' }))
      return offline()
    })
    await waitFor(() => expect(findCard('pi-other')).not.toBeNull())
    await settle()
    expectUnknownShape()
    expect(screenSays(recorded)).toBe(false)
  })

  it('範囲の外を確かめて保存した応答が届かない：確かめの印を含む同じ本文を送り直し、1件だけ残る', async () => {
    range('i-weight', '10.0', '300.0')
    await openNurse()
    fill('体重', '584')
    press(recordName)
    await waitFor(() => theButton(confirmName))
    create.next.push(lost)
    press(confirmName)
    await expectSays(unknown)
    await waitFor(() => expectUnknownShape())
    press(resendName)
    await expectSays(recorded)
    expect(bodies()).toHaveLength(3)
    expect((bodies()[1]!.measurements as Sent[]).map((m) => m.confirmOutOfRange)).toEqual([true])
    expect(bodies()[2]).toEqual(bodies()[1])
    expect(kit.pis).toHaveLength(1)
  })

  it('送り直している間も、二重に送れず欄は書けない。また応答がない・5xx なら同じ注意のままで、何度でも同じ本文で送れる', async () => {
    await openNurse()
    await toUnknown()
    const held = holder()
    create.next.push((c) => held.hold(c), () => noCode(503))
    press(resendName)
    await waitFor(() => expect(posts()).toHaveLength(2))
    for (const b of screen.getAllByRole('button').filter((x) => [resendName, recordName, busyName].includes(x.textContent.trim()))) fireEvent.click(b)
    await settle()
    expect(posts()).toHaveLength(2)
    for (const f of entries()) expect(locked(f)).toBe(true)
    await held.fail()
    for (let sent = 3; sent <= 4; sent++) {
      await waitFor(() => expectUnknownShape())
      expect(screenSays(unknown)).toBe(true)
      await focusOnNotice(unknown)
      press(resendName)
      await waitFor(() => expect(posts()).toHaveLength(sent))
      await settle()
    }
    await expectSays(recorded)
    for (const b of bodies()) expect(b).toEqual(bodies()[0])
    expect(kit.pis).toHaveLength(1)
  })

  it.each([
    ['403', () => noCode(403)],
    ['404', () => problem(404, 'not-found')],
    ['409 preinterview-context-mismatch', () => problem(409, 'preinterview-context-mismatch')],
    ['知らない符号', () => problem(409, 'fictional-unknown-code')],
    ['符号のない 400（偽造リクエスト対策など）', () => noCode(400)],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
  ] as const)('送り直しが %s で断られた：「記録できませんでした」と言い切らず、測った日時を挙げて並びで確かめてもらう。409 request-id-reused のほかは、欄は書けないまま、もう一度送れる', async (what, answer) => {
    await openNurse()
    await toUnknown()
    const reads = listReads()
    create.next.push(answer)
    press(resendName)
    await expectSays(checkList)
    await focusOnNotice(checkList)
    expect(wholeText()).not.toMatch(denies)
    expect(screenSays(recorded)).toBe(false)
    expect(findCard('pi-new-1'), '確かめる予診が並びに出ていない').not.toBeNull()
    if (what === '409 request-id-reused') {
      await waitFor(() => expect(listReads()).toBeGreaterThan(reads))
    } else {
      expectUnknownShape()
      press(resendName)
      await expectSays(recorded)
      expect(bodies()[2]).toEqual(bodies()[0])
    }
    expect(kit.pis).toHaveLength(1)
  })

  it.each(['最初の送信', '送り直し'] as const)('%sの 403 では、セッションを問い直す（ロックなら画面ごと替わる。UI-6-6）', async (when) => {
    const onForbidden = vi.fn()
    render(<Workspace session={nurseA} patient={null} onUnauthorized={() => undefined} onForbidden={onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
    await open()
    if (when === '送り直し') await toUnknown()
    else fill('体重', '58.4')
    const before = onForbidden.mock.calls.length
    create.next.push(() => noCode(403))
    press(when === '送り直し' ? resendName : recordName)
    await waitFor(() => expect(onForbidden.mock.calls.length).toBeGreaterThan(before))
  })

  it.each([
    ['400（測った日時が今より先）', () => problem(400, 'measured-at-in-future'), '測った日時が今より先です。'],
    ['422（範囲の外）', () => problem(422, 'out-of-range-unconfirmed', { outOfRange: [{ itemId: 'i-weight', value: '58.4', rangeLow: '60.0', rangeHigh: '300.0' }] }), outside],
    ['409 encounter-cancelled', () => problem(409, 'encounter-cancelled'), '取り消された受付です。'],
  ] as const)('送り直しが %s で断られた：前の要求も記録されていないと分かるので、入力を残して欄に戻れる。直して記録すると、新しい requestId で1件だけ残る', async (what, answer, text) => {
    await openNurse()
    await toUnknown(offline)
    create.next.push(answer)
    press(resendName)
    await expectSays(text)
    await waitFor(() => expectWritable())
    expect(screenSays(unknown)).toBe(false)
    expect([entry('脈拍').value, entry('体重').value, entry('聞き取り').value]).toEqual(['68', '58.4', '架空の聞き取り'])
    if (what.startsWith('422')) expect(theButton(confirmName)).toBeTruthy()
    await settle()
    expect(document.activeElement).not.toBe(document.body)
    fill('体重', '58.8')
    press(recordName)
    await expectSays(recorded)
    expect(kit.pis.map((p) => p.versions[0]!.values['i-weight'])).toEqual(['58.8'])
    expect(bodies()[2]!.requestId).not.toBe(bodies()[0]!.requestId)
  })

  it.each([
    ['取消されていた', () => kit.voidedElsewhere('pi-new-1'), '予診は記録されていますが、取消されています。'],
    ['訂正されていた', () => kit.correctedElsewhere('pi-new-1', { 'i-weight': '58.8' }), '予診は記録されています。今は第2版です。'],
  ] as const)('送り直しは 200 だが、その予診が別の画面で%s：「予診を記録しました」と出さず、今の状態を知らせる。同じ値をもう一度記録できる形で欄に残さない', async (_, elsewhere, text) => {
    await openNurse()
    await toUnknown()
    elsewhere()
    press(resendName)
    await expectSays(text)
    await focusOnNotice(text)
    expect(screenSays('予診を記録しました')).toBe(false)
    expectWritable()
    expect([entry('脈拍').value, entry('体重').value, entry('聞き取り').value]).toEqual(['', '', ''])
    expect(kit.pis).toHaveLength(1)
  })

  it('送り直しは 200 だが、並びを読み直せない：完了の文に、読み込めなかったことと［もう一度読み込む］を足す。読み込めれば並びに出て、フォーカスは body に落ちない', async () => {
    await openNurse()
    await toUnknown(offline)
    await settle()
    const usual = kit.server.first
    let failing = true
    kit.server.first = (c) => (failing && c.method === 'GET' && createPath.test(c.path) ? noCode(503) : usual(c))
    press(resendName)
    await expectSays(recorded)
    await expectSays('今の並びを読み込めませんでした。')
    failing = false
    press('もう一度読み込む')
    await waitFor(() => expect(findCard('pi-new-1')).not.toBeNull())
    await waitFor(() => expect(screenSays('今の並びを読み込めませんでした。')).toBe(false))
    await settle()
    expect(document.activeElement).not.toBe(document.body)
    expect(posts()).toHaveLength(2)
  })

  it('範囲の外で断られた後に値を直して送るときも、押すたびに新しい requestId を使う（同じ番号の使い回しで 409 にしない）', async () => {
    range('i-weight', '10.0', '300.0')
    await openNurse()
    fill('体重', '584')
    press(recordName)
    await waitFor(() => theButton(confirmName))
    fill('聞き取り', '測り直した') // 聞き取りだけを直しても、次の送信は新しい番号
    press(recordName)
    await waitFor(() => expect(posts()).toHaveLength(2))
    await waitFor(() => theButton(confirmName))
    press(confirmName)
    await expectSays(recorded)
    expect(new Set(bodies().map((b) => b.requestId)).size).toBe(3)
    expect(kit.pis).toHaveLength(1)
  })
})

// ---- 別の患者・別の受付・ロック ----

/** 記録していない入力の確かめを通って、別の受付の予診を開く。 */
async function moveTo(e: EncounterKey): Promise<void> {
  fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
  await open(e)
}

describe('#1362 画面の設計 3節の9（HZ-006・HZ-131）：前の画面の応答を、別の患者・別の受付・消えた画面に当てない', () => {
  const answers = {
    記録できた: (c: Call) => create.respond(c),
    '範囲の外（422）': () => problem(422, 'out-of-range-unconfirmed', { outOfRange: [{ itemId: 'i-weight', value: '58.4', rangeLow: '60.0', rangeHigh: '300.0' }] }),
    '結果が分からない（5xx）': () => noCode(500),
  } as const
  const cases = (['e-2', 'e-3'] as const).flatMap((e) => (Object.keys(answers) as (keyof typeof answers)[]).map((a) => [e === 'e-2' ? '別の患者' : '同じ患者の本日の別の受付', e, a] as const))
  it.each(cases)('P1 の記録の応答を待つ間に、%s（%s）の予診を開いた後で応答（%s）が届く：知らせ・確かめ・フォーカス・欄が変わらず、前の受付を読まない。記録は開いている受付にだけ残る', async (_, e, answer) => {
    await openNurse()
    const held = holder()
    fill('体重', '58.4')
    create.next.push((c) => held.hold(c))
    press(recordName)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await moveTo(e)
    expect(entry('体重').value).toBe('')
    fill('体重', '61.3')
    entry('体重').focus()
    const text = textOf(screen.getByRole('main'))
    const before = kit.server.calls.length
    await held.deliver(0, answers[answer])
    await settle()
    expect(textOf(screen.getByRole('main'))).toBe(text)
    expect(document.activeElement).toBe(entry('体重'))
    expect(entry('体重').value).toBe('61.3')
    expectWritable()
    expect(kit.server.calls.slice(before).filter((c) => c.path.includes('/e-1/') || c.method !== 'GET').map((c) => `${c.method} ${c.path}`)).toEqual([])
    press(recordName)
    await expectSays(recorded)
    const last = posts().at(-1)!
    expect([last.path, last.body.patientId]).toEqual([`/api/encounters/${e}/preinterviews`, visits[e].patientId])
    expect(kit.pis.filter((p) => p.encounterId === e).map((p) => p.versions[0]!.values['i-weight'])).toEqual(['61.3'])
  })

  it.each([
    ['記録', async () => fill('体重', '58.4'), recordName],
    ['送り直し', () => toUnknown(), resendName],
  ] as const)('%sの応答を待つ間に画面が消えたら（ロック・ログアウト）、届いた後に要求を1つも送らない', async (_, prepare, name) => {
    await openNurse()
    await prepare()
    const held = holder()
    create.next.push((c) => held.hold(c))
    press(name)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const before = kit.server.calls.length
    await held.deliver(0, create.respond)
    await settle()
    expect(kit.server.calls.slice(before).map((c) => `${c.method} ${c.path}`)).toEqual([])
  })
})

// ---- 離れるとき ----

describe('#1362 画面の設計 2.6（UI-3-8・HZ-104）：送信中と結果が分からない間は「入力あり」が続き、離れる前に確かめる', () => {
  const stay = () => fireEvent.click(screen.getByRole('button', { name: 'この画面に残る' }))
  const warning = (leave: string) => `架空　春子さんの予診を記録できたか分かっていません。${leave}、同じ内容として送り直せなくなります。先に［もう一度送って確かめる］を押してください。`
  const ways: [string, () => void, string][] = [
    ['左の列', () => void fireEvent.click(nav().getByRole('button', { name: '受付一覧' })), '離れると'],
    ['F2', () => void fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F2' }), '離れると'],
    ['ログアウト', () => void fireEvent.click(screen.getByRole('button', { name: 'ログアウト' })), 'ログアウトすると'],
  ]
  it.each(ways)('%s：送っている間も、結果が分からない間も確かめが出る。分からない間は、送り直せなくなると伝える文に替わり、残れば続けて送り直せる', async (_, leave, word) => {
    await openNurse()
    const held = holder()
    fill('体重', '58.4')
    create.next.push((c) => held.hold(c))
    press(recordName)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    leave()
    expect(await screen.findByRole('dialog', { name: /前に確かめてください$/ })).toBeTruthy()
    stay()
    create.respond(held.pending[0]!.call)
    await held.fail()
    await expectSays(unknown)
    leave()
    await expectSays(warning(word), await screen.findByRole('dialog', { name: /前に確かめてください$/ }))
    stay()
    expectUnknownShape()
    press(resendName)
    await expectSays(recorded)
    expect(kit.pis).toHaveLength(1)
    await settle()
    // 記録できたと分かった後は、確かめずに離れられる
    leave()
    await settle()
    expect(screen.queryByRole('button', { name: 'この画面に残る' })).toBeNull()
  })

  it('帯の「同一人物の疑い」の相手を直に開くとき：どちらの患者の話かが分かる文で確かめ、捨てて移ると、次の画面に前の患者の「分からない」が残らない', async () => {
    kit.server.suspectedSame = true
    await openNurse()
    await toUnknown()
    fireEvent.click(await screen.findByRole('button', { name: /0000104/ }))
    const dialog = await screen.findByRole('dialog', { name: /前に確かめてください$/ })
    await expectSays('架空　春子さんの予診を記録できたか分かっていません。架空　春子さんの画面を閉じて', dialog)
    await expectSays('を開くと、同じ内容として送り直せなくなります。先に［もう一度送って確かめる］を押してください。', dialog)
    fireEvent.click(within(dialog).getByRole('button', { name: '入力を捨てて移る' }))
    await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('0000104'))
    await open('e-2')
    expectWritable()
    expect(screenSays('確かめられませんでした')).toBe(false)
    expect(entry('体重').value).toBe('')
    expect(posts()).toHaveLength(1)
  })
})

// ---- 順番を入れ替えても成り立つか ----

describe('#1362（HZ-104・HZ-131）：記録・応答の途絶・送り直し・受付の移りをどの順番で行っても、1回の測定は1件までで、入れた受付にだけ残る', () => {
  /** 固定した種の乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  const start = ['記録できる', '記録されて応答なし', '届かない'] as const
  const again = ['送り直して200', '送り直しも応答なし', '送り直しが403'] as const
  type Step = (typeof start)[number] | (typeof again)[number] | '別の受付へ移る'
  it.each([1362, 13620])('種 %i', async (seed) => {
    const next = random(seed)
    const pick = <T,>(from: readonly T[]): T => from[Math.floor(next() * from.length)]!
    await openNurse()
    let here: EncounterKey = 'e-1'
    let unclear = false
    let n = 0
    let current = ''
    /** 値ごとの、入れた受付と、記録されているはずの件数。 */
    const made = new Map<string, { at: EncounterKey; count: 0 | 1 }>()
    const steps: Step[] = []
    // どの操作も必ず1回は通る並びから始め、その後を乱数で続ける
    const fixed: Step[] = ['記録されて応答なし', '送り直しも応答なし', '送り直しが403', '送り直して200', '届かない', '別の受付へ移る', '記録できる']
    for (let i = 0; i < fixed.length + 12; i++) {
      const step: Step = fixed[i] ?? (next() < 0.25 ? '別の受付へ移る' : pick(unclear ? again : start))
      steps.push(step)
      const at = `種 ${seed}：${steps.join(' → ')}`
      if (step === '別の受付へ移る') {
        here = pick((['e-1', 'e-2', 'e-3'] as const).filter((e) => e !== here))
        if (unclear) await moveTo(here)
        else await open(here)
        unclear = false
      } else if ((start as readonly string[]).includes(step)) {
        current = (50 + ++n + 0.5).toFixed(1)
        made.set(current, { at: here, count: step === '届かない' ? 0 : 1 })
        fill('体重', current)
        if (step !== '記録できる') create.next.push(step === '届かない' ? offline : lost)
        press(recordName)
        unclear = step !== '記録できる'
        await expectSays(unclear ? unknown : recorded)
      } else {
        create.next.push(...(step === '送り直して200' ? [] : [step === '送り直しが403' ? () => noCode(403) : lost]))
        press(resendName)
        if (step !== '送り直しが403') made.set(current, { ...made.get(current)!, count: 1 })
        unclear = step !== '送り直して200'
        await expectSays(step === '送り直して200' ? recorded : step === '送り直しが403' ? checkList : unknown)
      }
      await settle()
      const kept = kit.pis.map((p) => [p.versions[0]!.values['i-weight'], p.encounterId, p.patientId])
      expect(kept, at).toEqual(expect.arrayContaining([...made].filter(([, m]) => m.count === 1).map(([v, m]) => [v, m.at, visits[m.at].patientId])))
      expect(kept, at).toHaveLength([...made.values()].filter((m) => m.count === 1).length)
      expect(screen.queryByRole('button', { name: resendName }) !== null, at).toBe(unclear)
    }
    expect(new Set(steps).size, 'どの操作も1回は通った').toBe(start.length + again.length + 1)
  })
})

// ---- 偽のサーバーの作成の口が、本物と同じ順で断ること ----

describe('試験の部品：作成の口（PreinterviewEndpoints.cs の CreatePreinterviewAsync と同じ順。照合 → requestId → 取消 → 項目 → 日時 → 空 → 値 → 範囲）', () => {
  it('同じ本文には同じ予診を返し、中身が違えば 409。別の患者は requestId の判定より前に断る。取り消された受付でも、同じ requestId には 200', async () => {
    const send = async (over: Json = {}, encounterId = 'e-1') => {
      const body = { requestId: 'r-1', patientId: 'p-1', measuredAt: '2026-12-17T01:20:00.000Z', measurements: [{ itemId: 'i-weight', unit: 'kg', value: 58.4, confirmOutOfRange: false }], ...over }
      const r = await fetch(`/api/encounters/${encounterId}/preinterviews`, { method: 'POST', body: JSON.stringify(body) })
      return [r.status, ((await r.json()) as Json).type ?? null]
    }
    const code = (type: string) => `urn:zero:problem:${type}`
    expect(await send()).toEqual([201, null])
    expect(await send()).toEqual([200, null])
    expect(await send({ interview: '別の中身' })).toEqual([409, code('request-id-reused')])
    expect(await send({ patientId: 'p-2' })).toEqual([409, code('preinterview-context-mismatch')])
    create.cancelled = true
    expect(await send()).toEqual([200, null])
    expect(await send({ requestId: 'r-2' })).toEqual([409, code('encounter-cancelled')])
    expect(kit.pis).toHaveLength(1)
  })
})
