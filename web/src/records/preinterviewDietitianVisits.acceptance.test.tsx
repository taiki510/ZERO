// #531 の「管理栄養士が画面P（予診）に入る入口」の受入テスト（リスクA。REQ-306 の4・REQ-204）。実装者とは別に qa が、設計（docs/specs/preinterview.md 15.2・15.13 の V-PI-15）から書いた。
// 防ぐ誤り：選んだ行でない受付に身長・体重を記録する（HZ-006・HZ-131）。
// 中心は、同じ患者に本日の受付が2つある場面。患者が同じなので、サーバーの照合（患者と受付の組）では止まらず、画面だけが守りになる。
// 栄養指導の一覧は、予約の行にはその予約の受付、依頼の行には依頼を出した受付を付ける（NutritionRequestsEndpoints.cs の EncounterJson）ので、同じ患者の2行が別々の受付を持つ。
// 確かめないもの：欄の絞り込み（V-PI-16）、受付一覧の Enter（V-PI-18）は実装者の試験（preinterviewDietitianEntry）。予約一覧から開いたときは、ここでは確かめない。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { appointment, detailBody, listBody, patientBody, req, type Who } from '../nutritionRequests/testkit'
import { nurse, people, type EncounterKey } from '../questionnaires/testkit.test'
import {
  callsTo, clockAt, dietitian, dietitianA, expectSays, holder, jstAt, nav, nurseA, openP, preinterview, problem, reply, screenSays, servePreinterviews, show, type ItemId, type Kit, type Pi,
} from './preinterviewEditKit.test'

type PersonId = keyof typeof people
const who = (id: PersonId): Who => ({ ...people[id], hasSameKana: false, hasActiveIdentityLink: false })
const numberOf = (id: PersonId) => people[id].patientNumber.padStart(7, '0')

/** 一覧の行。P1 は、午前の受付 e-1 の予約の行と、再受付 e-3 で出した依頼の行の2つ。P2 には本日の受付がない。P3 は受付 e-4 の依頼の行。 */
const rows = {
  'P1・午前（予約の行）': { person: 'p-1', encounter: 'e-1', mark: '10:30' },
  'P1・再受付（依頼の行）': { person: 'p-1', encounter: 'e-3', mark: 'r-again の目的' },
  'P2・受付なし（依頼の行）': { person: 'p-2', encounter: null, mark: numberOf('p-2') },
  'P3（依頼の行）': { person: 'p-3', encounter: 'e-4', mark: 'r-p3 の目的' },
} as const satisfies Record<string, { person: PersonId; encounter: EncounterKey | null; mark: string }>
type RowName = keyof typeof rows
const morning: RowName = 'P1・午前（予約の行）'
const again: RowName = 'P1・再受付（依頼の行）'

function serveVisits(pis: Pi[] = [], options: { receptionReadable?: boolean; me?: typeof dietitian } = {}): Kit {
  const { receptionReadable = false, me = dietitian } = options
  const kit = servePreinterviews(pis, { me, scope: receptionReadable ? 'full' : 'height-weight' })
  const accepted = (encounterId: EncounterKey) => ({ encounter: { encounterId, status: 'accepted' } })
  const requests = [req('r-again', who('p-1'), accepted('e-3')), req('r-p2', who('p-2'), { encounter: null }), req('r-p3', who('p-3'), accepted('e-4'))]
  const appointments = [appointment('a-morning', who('p-1'), '10:30', accepted('e-1'))]
  const usual = kit.server.first
  kit.server.first = (c) => {
    if (c.path === '/api/nutrition-worklist') return reply(listBody({ requests, appointments }, { date: '2026-12-17', serverNow: jstAt('2026-12-17T14:30:00') }))
    const detail = requests.find((r) => c.path === `/api/nutrition-requests/${r.id}`)
    if (detail !== undefined) return reply(detailBody(detail))
    if (c.path === '/api/patients/search') return reply({ results: (Object.keys(people) as PersonId[]).map(who), truncated: false })
    // 管理栄養士は受付一覧・受付の読みの権限（appointment.manage.view）を持たない
    if (!receptionReadable && /^\/api\/encounters(\/[^/]+)?$/.test(c.path)) return problem(403, 'forbidden')
    const m = /^\/api\/encounters\/(e-[1-4])\/preinterviews$/.exec(c.path)
    if (m !== null && c.method === 'POST') {
      const encounterId = m[1] as EncounterKey
      const patientId = Object.values(rows).find((r) => r.encounter === encounterId)?.person
      // 本物と同じく、受付の患者と本文の患者が違えば何も書かない（6.1）
      if (c.body.patientId !== patientId) return problem(409, 'preinterview-context-mismatch')
      const id = `pi-new-${kit.pis.length}`
      const values = Object.fromEntries((c.body.measurements as { itemId: ItemId; value: number }[]).map((x) => [x.itemId, x.value.toFixed(1)]))
      kit.pis.push(preinterview(id, encounterId, '2026-12-17T14:30:00', values, { by: kit.me, profession: 'dietitian' }))
      return reply({ preinterviewId: id, versionId: `${id}-v1`, versionNumber: 1, encounterStatus: 'accepted' }, 201)
    }
    return usual(c)
  }
  return kit
}

// ---- 操作 ----

const settle = () => act(async () => new Promise((r) => setTimeout(r, 40)))
const openedPatient = () => screen.queryByRole('region', { name: '開いている患者' })?.textContent ?? ''
const goToList = async () => {
  if (screen.queryByRole('heading', { name: /^栄養指導の一覧/ }) === null) fireEvent.click(nav().getByRole('button', { name: '栄養指導の一覧' }))
  await waitFor(() => rowIn(morning))
}
function rowIn(name: RowName): HTMLElement {
  const { person, mark } = rows[name]
  const found = screen.getAllByRole('row').filter((r) => r.textContent.includes(numberOf(person)) && r.textContent.includes(mark))
  expect(found, `一覧の「${name}」の行`).toHaveLength(1)
  return found[0]!
}
async function pressRow(name: RowName): Promise<void> {
  await goToList()
  fireEvent.click(rowIn(name))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: /^患者を開(く|いて依頼を見る)$/ }))
}
async function openRow(name: RowName): Promise<void> {
  await pressRow(name)
  await waitFor(() => expect(openedPatient()).toContain(numberOf(rows[name].person)))
  await waitFor(() => expect(screen.queryByRole('heading', { name: /^栄養指導の一覧/ })).toBeNull())
  await settle()
}
async function openBySearch(id: PersonId): Promise<void> {
  fireEvent.click(nav().getByRole('button', { name: /^患者を探す/ }))
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(id) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.doubleClick(await screen.findByRole('row', { name: new RegExp(numberOf(id)) }))
  await waitFor(() => expect(screen.queryByRole('heading', { name: '患者を探す' })).toBeNull())
  await waitFor(() => expect(openedPatient()).toContain(numberOf(id)))
  await settle()
}
const entrance = () => nav().queryByRole('button', { name: '予診' })
async function openFromNav(id: PersonId): Promise<HTMLElement> {
  fireEvent.click(nav().getByRole('button', { name: '予診' }))
  await screen.findByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID ${numberOf(id)}`) })
  const form = await screen.findByRole('form', { name: '予診を記録する' })
  await within(form).findByLabelText(/^体重/)
  await settle()
  return form
}
const weight = (form: HTMLElement) => within(form).getByLabelText<HTMLInputElement>(/^体重/)
const enter = (form: HTMLElement, value: string) => fireEvent.change(weight(form), { target: { value } })
/** ［予診を記録する］は form の外の、下に留めた帯にある（#1362）。 */
const press = () => fireEvent.click(screen.getByRole('button', { name: '予診を記録する' }))
const posts = (kit: Kit) => callsTo(kit.server, 'POST', /\/preinterviews$/)
/** 送った要求ごとの、受付・患者・値。 */
const sent = (kit: Kit) => posts(kit).map((c) => [/encounters\/([^/]+)\//.exec(c.path)![1], c.body.patientId, (c.body.measurements as { value: number }[]).map((m) => m.value)])
/** 並びを読んだ受付と患者（順番どおり）。 */
const readPairs = (kit: Kit) => callsTo(kit.server, 'GET', /\/preinterviews$/).map((c) => `${/encounters\/([^/]+)\//.exec(c.path)![1]}/${c.query.get('patientId')}`)
async function recordWeight(kit: Kit, form: HTMLElement, value: string): Promise<void> {
  const before = posts(kit).length
  enter(form, value)
  press()
  await waitFor(() => expect(posts(kit)).toHaveLength(before + 1))
  await expectSays('予診を記録しました。受付の状態：受付済み')
  await settle()
}

beforeEach(() => clockAt('2026-12-17T14:30:00'))

describe('V-PI-15（HZ-131）：同じ患者に本日の受付が2つあるとき、［予診］は選んだ行の受付を開き、その受付に記録する', () => {
  it.each([[morning, again], [again, morning]] as const)('「%s」に記録してから「%s」を開くと、前の受付の記録は並びに出ず、次の記録は後の行の受付に送る', async (first, second) => {
    const kit = serveVisits()
    show(dietitianA)
    await openRow(first)
    await recordWeight(kit, await openFromNav('p-1'), '58.4')
    expect(screenSays('58.4')).toBe(true)

    await openRow(second)
    const form = await openFromNav('p-1')
    expect(screenSays('58.4'), '別の受付の記録を、この受付のものとして出さない').toBe(false)
    expect(screenSays('この受付に、身長・体重の記録はまだありません。')).toBe(true)
    await recordWeight(kit, form, '59.1')

    expect(sent(kit)).toEqual([[rows[first].encounter, 'p-1', [58.4]], [rows[second].encounter, 'p-1', [59.1]]])
    expect(kit.pis.map((p) => [p.encounterId, p.versions[0]!.values['i-weight']])).toEqual([[rows[first].encounter, '58.4'], [rows[second].encounter, '59.1']])
    expect(new Set(readPairs(kit))).toEqual(new Set(['e-1/p-1', 'e-3/p-1']))
  })

  it('午前の受付に書きかけの体重を捨てて再受付の行を開くと、欄は空で始まり、送るのは再受付に入れ直した値だけ', async () => {
    const kit = serveVisits()
    show(dietitianA)
    await openRow(morning)
    enter(await openFromNav('p-1'), '58.4')
    fireEvent.click(nav().getByRole('button', { name: '栄養指導の一覧' }))
    fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
    await openRow(again)
    const form = await openFromNav('p-1')
    expect(weight(form).value).toBe('')
    await recordWeight(kit, form, '59.1')
    expect(sent(kit)).toEqual([['e-3', 'p-1', [59.1]]])
  })

  it.each([
    ['選んだ順に届く', [0, 0]],
    ['後の行の応答が先に届く', [1, 0]],
  ] as const)('午前の行を開く応答を待つ間に、同じ患者の再受付の行を開く（%s）：後に選んだ再受付に記録する', async (_, order) => {
    const kit = serveVisits()
    const held = holder()
    const usual = kit.server.first
    let holding = true
    kit.server.first = (c) => (holding && c.path === '/api/patients/p-1' ? held.hold(c) : usual(c))
    show(dietitianA)
    await pressRow(morning)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await pressRow(again)
    await waitFor(() => expect(held.pending).toHaveLength(2))
    holding = false
    for (const i of order) await held.deliver(i, () => reply(patientBody(who('p-1'))))
    await waitFor(() => expect(openedPatient()).toContain(numberOf('p-1')))
    await settle()
    await recordWeight(kit, await openFromNav('p-1'), '59.1')
    expect(sent(kit)).toEqual([['e-3', 'p-1', [59.1]]])
    expect(readPairs(kit).every((p) => p === 'e-3/p-1')).toBe(true)
  })

  it('午前の受付の並びが、再受付の予診を開いた後に遅れて届いても、再受付の並びに出さない', async () => {
    const kit = serveVisits([preinterview('pi-am', 'e-1', '2026-12-17T10:00:00', { 'i-weight': '61.7' })])
    const held = holder()
    const usual = kit.server.first
    kit.server.first = (c) => (c.method === 'GET' && c.path === '/api/encounters/e-1/preinterviews' ? held.hold(c) : usual(c))
    show(dietitianA)
    await openRow(morning)
    await openFromNav('p-1')
    await waitFor(() => expect(held.pending.length).toBeGreaterThan(0))
    await openRow(again)
    await openFromNav('p-1')
    while (held.pending.length > 0) await held.deliver(0, (c) => usual(c) as Response)
    await settle()
    expect(screenSays('61.7')).toBe(false)
    expect(screenSays('この受付に、身長・体重の記録はまだありません。')).toBe(true)
    // 空振りでないこと：午前の行から開けば、その値が出る
    kit.server.first = usual
    await openRow(morning)
    await openFromNav('p-1')
    await waitFor(() => expect(screenSays('61.7')).toBe(true))
  })

  const both: Session = { ...dietitianA, roles: ['nurse', 'dietitian'], permissions: [...new Set([...nurseA.permissions, ...dietitianA.permissions])] }
  it.each([['受付一覧の再受付 → 栄養指導の一覧の午前の行', ['reception', 'list']], ['栄養指導の一覧の午前の行 → 受付一覧の再受付', ['list', 'reception']]] as const)(
    '看護師を兼ねる職員：%s の順に開いても、最後に選んだ受付に記録する', async (_, path) => {
      const kit = serveVisits([], { receptionReadable: true, me: nurse })
      kit.server.status = 'accepted'
      show(both)
      const expected: string[] = []
      for (const [i, from] of path.entries()) {
        let form: HTMLElement
        if (from === 'list') {
          await openRow(morning)
          form = await openFromNav('p-1')
          expected.push('e-1')
        } else {
          await openP('e-3')
          form = screen.getByRole('form', { name: '予診を記録する' })
          await within(form).findByLabelText(/^体重/)
          expected.push('e-3')
        }
        await recordWeight(kit, form, i === 0 ? '58.4' : '59.1')
      }
      expect(sent(kit)).toEqual([[expected[0], 'p-1', [58.4]], [expected[1], 'p-1', [59.1]]])
    })
})

describe('V-PI-15（HZ-006）：一覧の行を通らずに開いた患者に、前に選んだ行の受付を結び付けない', () => {
  it('P1 の行を開けなかった（500）後に、患者を探して P1・P3 を開いても［予診］が出ず、予診を読まない。P3 の行から開けば出る', async () => {
    const kit = serveVisits()
    const usual = kit.server.first
    let failing = true
    kit.server.first = (c) => (failing && c.path === '/api/patients/p-1' ? problem(500, 'internal-error') : usual(c))
    show(dietitianA)
    await pressRow(morning)
    await screen.findByText(/患者の基本情報を読み込めませんでした。/)
    expect(entrance()).toBeNull()
    failing = false
    for (const id of ['p-1', 'p-3'] as const) {
      await openBySearch(id)
      expect(entrance(), id).toBeNull()
      expect(nav().queryByText('本日の受付'), id).toBeNull()
    }
    expect(readPairs(kit)).toEqual([])
    await openRow('P3（依頼の行）')
    await recordWeight(kit, await openFromNav('p-3'), '71.2')
    expect(sent(kit)).toEqual([['e-4', 'p-3', [71.2]]])
  })

  it('画面P から、帯の「同一人物の疑い」の相手（P2）を直に開くと、［予診］も入力の欄も消え、P1 の受付を読まない・書かない', async () => {
    const kit = serveVisits()
    kit.server.suspectedSame = true
    show(dietitianA)
    await openRow(morning)
    await openFromNav('p-1')
    const before = readPairs(kit).length
    fireEvent.click(await screen.findByRole('button', { name: new RegExp(numberOf('p-2')) }))
    await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(people['p-2'].name))
    await settle()
    expect(entrance()).toBeNull()
    expect(screen.queryByRole('form', { name: '予診を記録する' })).toBeNull()
    expect(readPairs(kit)).toHaveLength(before)
    expect(posts(kit)).toEqual([])
  })
})

describe('V-PI-15（HZ-006・HZ-131）：開き方の順番を変えても、記録は最後に選んだ行の患者・受付にだけ送る', () => {
  /** 固定した種の乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  it.each([531, 1270])('種 %i：行（4種類）・患者を探す・記録を乱数で並べた列', async (seed) => {
    const kit = serveVisits()
    show(dietitianA)
    await goToList()
    const next = random(seed)
    const pick = <T,>(from: readonly T[]): T => from[Math.floor(next() * from.length)]!
    const names = Object.keys(rows) as RowName[]
    // どの行・検索も必ず1回は入るようにしてから、乱数で並べ替える
    const steps: ({ row: RowName } | { search: PersonId })[] = [...names.map((row) => ({ row })), { search: 'p-1' }, { search: 'p-3' }, ...Array.from({ length: 6 }, () => ({ row: pick(names) }))]
    for (let i = steps.length - 1; i > 0; i--) {
      const j = Math.floor(next() * (i + 1))
      ;[steps[i], steps[j]] = [steps[j]!, steps[i]!]
    }
    const done: string[] = []
    const expected: unknown[] = []
    for (const [i, step] of steps.entries()) {
      const encounter = 'row' in step ? rows[step.row].encounter : null
      const person = 'row' in step ? rows[step.row].person : step.search
      done.push('row' in step ? step.row : `探す ${step.search}`)
      const at = `種 ${seed}：${done.join(' → ')}`
      if ('row' in step) await openRow(step.row)
      else await openBySearch(step.search)
      expect(entrance() !== null, at).toBe(encounter !== null)
      if (encounter === null) continue
      const value = 50 + i + 0.5
      await recordWeight(kit, await openFromNav(person), value.toFixed(1))
      expected.push([encounter, person, [value]])
      expect(sent(kit), at).toEqual(expected)
    }
    expect(new Set(sent(kit).map(([e]) => e)), '3つの受付のどれにも1回は記録した').toEqual(new Set(['e-1', 'e-3', 'e-4']))
  })
})
