// #531 の「管理栄養士が画面P に入る入口」の、実装者の試験（docs/specs/preinterview.md 15.2・15.13 の V-PI-15・16・18）。
// 防ぐ誤り：前に選んだ行の受付が残り、別の患者の受付に身長・体重を記録する（HZ-006・HZ-131）。入れると断られる欄を出す・ほかの値を「ない」と読ませる。
// 部品は、問診の入口の受入テスト（questionnaireDietitian）と予診の訂正・取消（preinterviewEditKit）の偽のサーバーを組み合わせる。架空の患者だけを使う。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { appointment, detailBody, listBody, patientBody, req, type Who } from '../nutritionRequests/testkit'
import { asClerk, nurse, people, type EncounterKey, type Json } from '../questionnaires/testkit.test'
import {
  button, callsTo, card, clockAt, dialogClosed, dietitian, dietitianA, expectSays, holder, jstAt, nav, nurseA, openVoid, preinterview, press, problem, reasonBox, reply, says, screenSays, servePreinterviews, show, standardItems, submitName, voidTitle,
  type Item, type ItemId, type Kit, type Pi,
} from './preinterviewEditKit.test'

type PersonId = keyof typeof people
const who = (id: PersonId): Who => ({ ...people[id], hasSameKana: false, hasActiveIdentityLink: false })
const numberOf = (id: PersonId) => people[id].patientNumber.padStart(7, '0')
const banner = () => screen.getByRole('region', { name: '開いている患者' }).textContent
const settle = () => act(async () => new Promise((r) => setTimeout(r, 50)))
const both = (a: Session, b: Session): Session => ({ ...a, roles: [...new Set([...a.roles, ...b.roles])], permissions: [...new Set([...a.permissions, ...b.permissions])] })

type RowKind = '依頼の行' | '予約の行'
/** 一覧の行：P1 と P3 には本日の受付があり、P2 にはない。 */
const today: readonly (readonly [PersonId, EncounterKey | null])[] = [['p-1', 'e-1'], ['p-2', null], ['p-3', 'e-4']]
const posts = (kit: Kit) => callsTo(kit.server, 'POST', /\/preinterviews$/)
const reads = (kit: Kit) => kit.server.calls.filter((c) => c.path.includes('preinterview'))

/** 栄養指導の一覧と、予診の記録に答えるサーバー。reception が偽なら、受付の読みは 403（管理栄養士は appointment.manage.view を持たない）。 */
function serveList(kind: RowKind, pis: Pi[], over: Parameters<typeof servePreinterviews>[1] = {}, reception = false): Kit {
  const kit = servePreinterviews(pis, over)
  const encounter = (e: EncounterKey | null) => ({ encounter: e === null ? null : { encounterId: e, status: 'accepted' } })
  const requests = kind === '依頼の行' ? today.map(([p, e]) => req(`r-${p}`, who(p), encounter(e))) : []
  const appointments = kind === '予約の行' ? today.map(([p, e], i) => appointment(`a-${p}`, who(p), `1${i}:30`, encounter(e))) : []
  const usual = kit.server.first
  kit.server.first = (c) => {
    if (c.path === '/api/nutrition-worklist') return reply(listBody({ requests, appointments }, { date: '2026-12-17', serverNow: jstAt('2026-12-17T10:20:00') }))
    const detail = requests.find((r) => c.path === `/api/nutrition-requests/${r.id}`)
    if (detail !== undefined) return reply(detailBody(detail))
    if (c.path === '/api/patients/search') return reply({ results: (Object.keys(people) as PersonId[]).map(who), truncated: false })
    if (!reception && /^\/api\/encounters(\/[^/]+)?$/.test(c.path)) return problem(403, 'forbidden')
    const m = /^\/api\/encounters\/(e-[1-4])\/preinterviews$/.exec(c.path)
    if (m !== null && c.method === 'POST') {
      const id = `pi-new-${kit.pis.length}`
      const sent = c.body.measurements as { itemId: ItemId; value: number }[]
      kit.pis.push(preinterview(id, m[1] as EncounterKey, '2026-12-17T10:20:00', Object.fromEntries(sent.map((x) => [x.itemId, x.value.toFixed(1)])), { by: kit.me, profession: 'dietitian' }))
      return reply({ preinterviewId: id, versionId: `${id}-v1`, versionNumber: 1, encounterStatus: 'accepted' }, 201)
    }
    return usual(c)
  }
  return kit
}
const asHeightWeight = { me: dietitian, scope: 'height-weight' } as const

/** 一覧に行き、行を選んで［患者を開いて依頼を見る］か［患者を開く］を押す。 */
async function pressRow(id: PersonId): Promise<void> {
  if (screen.queryByRole('heading', { name: /^栄養指導の一覧/ }) === null) fireEvent.click(nav().getByRole('button', { name: '栄養指導の一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(id)}`) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: /^患者を開(く|いて依頼を見る)$/ }))
}
const opened = async (id: PersonId) => {
  await waitFor(() => expect(banner()).toContain(numberOf(id)))
  await settle()
}
async function openRow(id: PersonId): Promise<void> {
  await pressRow(id)
  await opened(id)
}
async function openBySearch(id: PersonId): Promise<void> {
  fireEvent.click(nav().getByRole('button', { name: /^患者を探す/ }))
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(id) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.doubleClick(await screen.findByRole('row', { name: new RegExp(numberOf(id)) }))
  await waitFor(() => expect(screen.queryByRole('heading', { name: '患者を探す' })).toBeNull())
  await opened(id)
}
const entrance = () => nav().queryByRole('button', { name: '予診' })
/** 左の列の［予診］を押し、見出しがその患者で、入力の欄が出るまで待つ。 */
async function openFromNav(id: PersonId): Promise<HTMLElement> {
  fireEvent.click(await nav().findByRole('button', { name: '予診' }))
  await screen.findByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID ${numberOf(id)}`) })
  return screen.findByRole('form', { name: '予診を記録する' })
}
const labels = (form: HTMLElement) => [...form.querySelectorAll('.preinterview-field > span:first-child')].map((e) => e.textContent)
const type = (form: HTMLElement, name: string, value: string) => fireEvent.change(within(form).getByLabelText(new RegExp(`^${name}`)), { target: { value } })
const record = (form: HTMLElement) => fireEvent.click(within(form).getByRole('button', { name: '予診を記録する' }))

beforeEach(() => clockAt('2026-12-17T10:20:00'))

describe('V-PI-15（HZ-006・HZ-131）：管理栄養士の［予診］は、栄養指導の一覧で選んだ行の患者を開いた回にだけ出て、その行の患者・受付に記録する', () => {
  it.each(['依頼の行', '予約の行'] as const)('%s：P1 に記録し、本日の受付のない P2 では［予診］が出ず、P3 では P3 の受付に記録する。受付は読まない', async (kind) => {
    const kit = serveList(kind, [], asHeightWeight)
    show(dietitianA)
    await screen.findByRole('heading', { name: /^栄養指導の一覧/ })
    expect(entrance()).toBeNull()

    await openRow('p-1')
    // 「本日の受付」の下に［予診］［問診］の順
    const group = nav().getByText('本日の受付').closest('li')!
    expect(within(group).getAllByRole('button').map((b) => b.textContent)).toEqual(['予診', '問診'])
    expect(reads(kit), '押すまで予診を読まない（読むと閲覧の記録が残る）').toEqual([])
    let form = await openFromNav('p-1')
    expect(nav().getByRole('button', { name: '予診' }).getAttribute('aria-current')).toBe('page')
    type(form, '体重', '58.4')
    record(form)
    await expectSays('予診を記録しました。受付の状態：受付済み')
    expect(posts(kit).map((c) => [c.path, c.body.patientId])).toEqual([['/api/encounters/e-1/preinterviews', 'p-1']])

    await settle() // 「書きかけなし」は、完了の文が出た後の効果で伝わる
    fireEvent.click(screen.getByRole('button', { name: '栄養指導の一覧に戻る' }))
    await screen.findByRole('heading', { name: /^栄養指導の一覧/ })
    expect(nav().getByRole('button', { name: '栄養指導の一覧' }).getAttribute('aria-current')).toBe('page')
    await openRow('p-2')
    expect(entrance()).toBeNull()
    expect(nav().queryByText('本日の受付')).toBeNull()

    await openRow('p-3')
    form = await openFromNav('p-3')
    expect(screenSays('58.4')).toBe(false)
    type(form, '体重', '71.2')
    record(form)
    await waitFor(() => expect(posts(kit)).toHaveLength(2))
    expect([posts(kit)[1]!.path, posts(kit)[1]!.body.patientId]).toEqual(['/api/encounters/e-4/preinterviews', 'p-3'])
    expect(callsTo(kit.server, 'GET', /^\/api\/encounters(\/[^/]+)?$/), '受付の読みは 403 になる').toEqual([])
  })

  it.each([['同じ患者（P1）', 'p-1'], ['別の患者（P3）', 'p-3']] as const)('P1 の行から予診を開いた後に、患者を探して%sを開くと、前に選んだ行の受付を引き継がず［予診］が出ない', async (_, target) => {
    const kit = serveList('依頼の行', [], asHeightWeight)
    show(dietitianA)
    await openRow('p-1')
    await openFromNav('p-1')
    const before = reads(kit).length
    await openBySearch(target)
    expect(entrance()).toBeNull()
    expect(screen.queryByRole('form', { name: '予診を記録する' })).toBeNull()
    expect(reads(kit)).toHaveLength(before)
  })

  it('P1 の行を開く応答を待つ間に P3 の行を開くと、後から P1 の応答が届いても、記録するのは P3 の受付', async () => {
    const kit = serveList('依頼の行', [], asHeightWeight)
    const held = holder()
    const usual = kit.server.first
    kit.server.first = (c) => (c.path === '/api/patients/p-1' ? held.hold(c) : usual(c))
    show(dietitianA)
    await pressRow('p-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openRow('p-3')
    await held.deliver(0, () => reply(patientBody(who('p-1'))))
    await settle()
    const form = await openFromNav('p-3')
    type(form, '体重', '71.2')
    record(form)
    await waitFor(() => expect(posts(kit)).toHaveLength(1))
    expect([posts(kit)[0]!.path, posts(kit)[0]!.body.patientId]).toEqual(['/api/encounters/e-4/preinterviews', 'p-3'])
    expect(kit.server.calls.filter((c) => c.path.includes('/e-1/'))).toEqual([])
  })

  it('記録していない身長・体重があるまま左の列の［問診］へ移ろうとすると、確かめが出て、やめれば入力が残る（UI-3-8）', async () => {
    serveList('依頼の行', [], asHeightWeight)
    show(dietitianA)
    await openRow('p-1')
    const form = await openFromNav('p-1')
    type(form, '体重', '58.4')
    fireEvent.click(nav().getByRole('button', { name: '問診' }))
    await expectSays('予診に、記録していない入力があります')
    fireEvent.click(screen.getByRole('button', { name: 'この画面に残る' }))
    expect(within(form).getByLabelText<HTMLInputElement>(/^体重/).value).toBe('58.4')
  })
})

/** 標準7つ＋医療機関の項目5つ（「体重」という名前の独自の項目を含む。身長・体重の標準の種類ではない）。 */
const twelve = (): Item[] => [
  ...standardItems(),
  ...['腹囲', '体重（着衣）', '体重', '握力', '血糖'].map((name, i): Item => ({ ...standardItems()[5]!, itemId: `i-own-${i}` as ItemId, code: `own-${i}`, standardKind: null, name, displayOrder: 100 + i })),
]
const notHandled = '身長・体重のほかの値と聞き取りは、この画面では扱いません。'

describe('V-PI-16：身長・体重だけの職員には、その欄と測った日時だけを出し、ほかを「ない」と読ませない', () => {
  it('管理栄養士：標準の身長・体重と測った日時だけが出て、断りの文が出る。送るのも身長・体重だけで、聞き取りを送らない', async () => {
    const kit = serveList('依頼の行', [], { ...asHeightWeight, items: twelve() })
    show(dietitianA)
    await openRow('p-1')
    const form = await openFromNav('p-1')
    expect(labels(form)).toEqual(['身長', '体重'])
    expect(form.querySelectorAll('input, textarea, select')).toHaveLength(3)
    expect(within(form).getByLabelText('測った日時')).toBeTruthy()
    expect(within(form).queryByLabelText('聞き取り')).toBeNull()
    expect(within(form).queryByRole('button', { name: 'テンプレート' })).toBeNull()
    expect(says(form, notHandled)).toBe(true)
    expect(screenSays('この受付に、身長・体重の記録はまだありません。')).toBe(true)
    expect(screenSays('この受付の予診はまだありません。')).toBe(false)

    type(form, '身長', '158.2')
    type(form, '体重', '58.4')
    record(form)
    await waitFor(() => expect(posts(kit)).toHaveLength(1))
    const body = posts(kit)[0]!.body
    expect(body.measurements).toEqual([
      { itemId: 'i-height', unit: 'cm', value: 158.2, confirmOutOfRange: false },
      { itemId: 'i-weight', unit: 'kg', value: 58.4, confirmOutOfRange: false },
    ])
    expect(body).not.toHaveProperty('interview')
    // 並びに出て、自分の記録なので直せる
    await waitFor(() => expect(within(card('pi-new-0')).getByRole('button', { name: '訂正する' })).toBeTruthy())
  })

  it('看護師を兼ねる職員：全部の欄と聞き取り・テンプレートが出て、断りの文は出ない。戻るボタンは受付一覧', async () => {
    serveList('依頼の行', [], { me: nurse, items: twelve() }, true)
    show(both(nurseA, dietitianA))
    await openRow('p-1')
    const form = await openFromNav('p-1')
    expect(labels(form)).toEqual(twelve().map((i) => i.name))
    expect(within(form).getByLabelText('聞き取り')).toBeTruthy()
    expect(within(form).getByRole('button', { name: 'テンプレート' })).toBeTruthy()
    expect(screenSays(notHandled)).toBe(false)
    expect(screenSays('この受付の予診はまだありません。')).toBe(true)
    expect(screen.getByRole('button', { name: '受付一覧に戻る' })).toBeTruthy()
  })

  it('身長・体重の項目が使えない：設定を頼む文だけを出し、押しても必ず断られる［予診を記録する］を出さない', async () => {
    serveList('依頼の行', [], { ...asHeightWeight, items: twelve().filter((i) => i.standardKind !== 'body_height' && i.standardKind !== 'body_weight') })
    show(dietitianA)
    await openRow('p-1')
    const form = await openFromNav('p-1')
    expect(says(form, '身長・体重の項目が設定されていません。管理者に設定を頼んでください。')).toBe(true)
    expect(within(form).queryByRole('button', { name: '予診を記録する' })).toBeNull()
    expect(form.querySelectorAll('input, textarea')).toHaveLength(0)
  })

  it('項目を読めなかった：「設定されていません」と言わず、［もう一度読み込む］で読めれば欄が出る。フォーカスは body に落ちない（UI-6-10・UI-7-6）', async () => {
    const kit = serveList('依頼の行', [], asHeightWeight)
    const usual = kit.server.first
    let failing = true
    kit.server.first = (c) => (failing && c.path === '/api/measurement-items' ? problem(503, 'unavailable') : usual(c))
    show(dietitianA)
    await openRow('p-1')
    const form = await openFromNav('p-1')
    expect(says(form, '測定の項目を読み込めませんでした。')).toBe(true)
    expect(says(form, '設定されていません')).toBe(false)
    failing = false
    const again = button(form, 'もう一度読み込む')
    again.focus()
    fireEvent.click(again)
    await waitFor(() => expect(labels(form)).toEqual(['身長', '体重']))
    expect(form.contains(document.activeElement)).toBe(true)
  })

  it('空で送る・照合の 409：実行できない「聞き取り」「受付一覧」を頼まない', async () => {
    const kit = serveList('依頼の行', [], asHeightWeight)
    const usual = kit.server.first
    const answers = [() => problem(400, 'preinterview-empty'), () => problem(409, 'preinterview-context-mismatch')]
    kit.server.first = (c) => (c.method === 'POST' && c.path.endsWith('/preinterviews') ? answers.shift()!() : usual(c))
    show(dietitianA)
    await openRow('p-1')
    const form = await openFromNav('p-1')
    record(form)
    await expectSays('身長か体重を入れてください。', form)
    type(form, '体重', '58.4')
    record(form)
    await expectSays('開いている患者・受付と違います。栄養指導の一覧から開き直してください。', form)
  })

  it('自分の記録を画面P で取消した後：この患者の分は、看護師に頼まず「下の欄で」と案内する（15.6）', async () => {
    serveList('依頼の行', [preinterview('pi-d', 'e-1', '2026-12-17T10:10:00', { 'i-weight': '584.0' }, { by: dietitian, profession: 'dietitian' })], asHeightWeight)
    show(dietitianA)
    await openRow('p-1')
    await openFromNav('p-1')
    const dialog = await openVoid('pi-d')
    fireEvent.change(reasonBox(dialog), { target: { value: '別の患者の記録だった' } })
    press(dialog, submitName.void)
    await dialogClosed(voidTitle)
    await expectSays('別の患者の予診だったときは、正しい患者の身長・体重の記録を、看護師か医師に頼んでください。この患者の身長・体重がまだなら、下の欄で記録してください。')
    expect(screenSays('その記録も頼んでください')).toBe(false)
  })
})

describe('V-PI-18：受付一覧の［予診を開く］と Enter の行き先は変えない', () => {
  it('医事職員と管理栄養士を兼ねる職員：受付済みの行に［予診を開く］が出ず、Enter は会計連携を開く', async () => {
    const kit = serveList('依頼の行', [], asHeightWeight, true)
    kit.server.status = 'accepted'
    const clerk: Json & Session = { ...asClerk, permissions: [...asClerk.permissions, 'billing.operate.view'] }
    show(both(clerk, dietitianA))
    const row = await screen.findByRole('row', { name: /10:40/ })
    fireEvent.click(row)
    const names = within(screen.getByRole('region', { name: '選んだ行の操作' })).getAllByRole('button').map((b) => b.textContent)
    expect(names[0]).toBe('会計連携を開く')
    expect(names).not.toContain('予診を開く')
    fireEvent.keyDown(row, { key: 'Enter' })
    await screen.findByRole('heading', { name: /^会計連携/ })
    expect(nav().getByRole('button', { name: '会計連携' }).getAttribute('aria-current')).toBe('page')
    expect(entrance()).toBeNull()
  })
})
