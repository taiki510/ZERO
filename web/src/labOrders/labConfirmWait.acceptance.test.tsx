// #1460（リスクA）の受入テスト（実装前。テスト担当）：検査の指示の確定へ進む準備（保存と、その後の一覧の読み直し）を待つ間に書いた変更が、知らせなく消えない。
// 直す前の動き：待つ間も欄を書けて、確定の窓と確定された版には先に保存した中身だけが入る。医師が「外注」を「院内」に直しても、外注のまま確定される。
// 直しの形は ui-guidelines.md UI-5-10 の(3)に合わせた：押してから、確定の結果が分かり画面が読み直されるまで、欄と中身を変える操作を止める。確定していないと分かれば、また書ける。
// 直す操作は、本物のブラウザと同じく「書けない欄・押せないボタンでは何も起きない」ように作る（editors）。止まったかは、画面に出ている中身が変わったかで見る。
// 画面の試験には Pending を外から外す仕組みがないので、実装前に落ちる試験は PR の本文に一覧にした。架空の患者・架空の検査だけを使う。
// 後ろの #1464 のまとまりは、確定の準備の読み直しで、別の画面で保存された版だけを取り込み、その内容を知らせなく上書きしないこと（リスクA。受入テスト）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { LabOrderPanel } from './LabOrderPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー（lab-orders-and-nutrition-requests.md 7節の形。下書きの版と中身を覚え、患者・受付・版が違えば本物と同じ符号で断る） ----

type Json = Record<string, unknown>
type Timing = 'same_day' | 'next_visit' | 'date'
type Destination = 'outside' | 'inside'
/** 指示の中身。items は検査の名前（行の順）。 */
type Content = { readonly timing: Timing | null; readonly scheduledOn: string | null; readonly destination: Destination | null; readonly items: readonly string[] }

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-04T01:30:00Z'
const testOf = (code: string, name: string, specimen: string) => ({ releaseId: 'rel-1', source: 'ZERO架空マスタ', version: '2026.12.1', code, name, nameKana: '', specimen })
const master = [testOf('ZL0001', '架空検査ア', 'blood'), testOf('ZL0002', '架空検査イ', 'blood'), testOf('ZL0003', '架空検査ウ', 'urine')]
const [a, b, c] = master.map((t) => t.name)
const sets = [{ setId: 'set-1', name: '架空のセット', items: [{ code: 'ZL0003', releaseId: 'rel-1', name: c, specimen: 'urine', availability: 'ok' }] }]

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const lost = (): Response => {
  throw new TypeError('network')
}

const first: Content = { timing: 'next_visit', scheduledOn: null, destination: 'outside', items: [a, b] }
type Order = { readonly encounterId: string; readonly patientId: string; revision: number; content: Content; finalized: Content | null }

function serve(more: Record<string, Order> = {}) {
  const orders: Record<string, Order> = { 'lo-1': { encounterId: 'e-1', patientId: 'p-1', revision: 1, content: first, finalized: null }, ...more }
  /** 今の検査マスタで使えない検査の名前。 */
  const unavailable = new Set<string>()
  const puts: { readonly id: string; readonly body: Json }[] = []
  const finalizes: { readonly id: string; readonly body: Json }[] = []
  const reads: string[] = []
  type What = 'draft' | 'list' | 'finalize'
  /** 次の要求を止める門と、次の答えの差し替え（書き込まない）。1つの要求が1つを使う。 */
  const gates: Record<What, Promise<void>[]> = { draft: [], list: [], finalize: [] }
  const answers: Record<What, (() => Response)[]> = { draft: [], list: [], finalize: [] }
  const itemsOf = (content: Content) =>
    content.items.map((name, i) => {
      const t = master.find((m) => m.name === name)!
      return { itemNo: i + 1, releaseId: t.releaseId, code: t.code, name, source: t.source, version: t.version, specimen: t.specimen, availability: unavailable.has(name) ? 'unavailable' : 'ok' }
    })
  const complete = (content: Content) => content.items.length > 0 && content.timing !== null && content.destination !== null && !content.items.some((i) => unavailable.has(i))
  const refused = (o: Order, body: Json): Response | null =>
    body.patientId !== o.patientId || body.encounterId !== o.encounterId
      ? problem(409, 'lab-order-context-mismatch')
      : o.finalized !== null
        ? problem(409, 'draft-already-finalized')
        : body.expectedRevision !== o.revision
          ? problem(409, 'draft-revision-conflict', { lastDraftedAt: at })
          : null
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      const encounterId = /^\/api\/encounters\/(e-\d)\/lab-orders$/.exec(url)?.[1]
      if (encounterId !== undefined) {
        reads.push(encounterId)
        await gates.list.shift()
        const other = answers.list.shift()
        if (other !== undefined) return other()
        const own = Object.entries(orders).filter(([, o]) => o.encounterId === encounterId)
        return reply({
          encounterId, patientId: encounterId === 'e-1' ? 'p-1' : 'p-2', cancelled: [], otherDrafts: [], due: [],
          myDrafts: own.filter(([, o]) => o.finalized === null).map(([labOrderId, o]) => ({ labOrderId, versionNumber: 1, revision: o.revision, lastDraftedAt: at, ...o.content, complete: complete(o.content), items: itemsOf(o.content) })),
          finalized: own.flatMap(([labOrderId, o]) => (o.finalized === null ? [] : [{ labOrderId, versionId: `${labOrderId}-v1`, versionNumber: 1, author: doctor, finalizedAt: at, progress: 'Ordered', authoredByMe: true, ...o.finalized, items: itemsOf(o.finalized) }])),
        })
      }
      const [, id, action] = /^\/api\/lab-orders\/([^/]+)\/(draft|finalize)$/.exec(url) ?? []
      if (action === 'draft' || action === 'finalize') {
        ;(action === 'draft' ? puts : finalizes).push({ id, body })
        await gates[action].shift()
        const other = answers[action].shift()
        if (other !== undefined) return other()
        const o = orders[id]
        const no = refused(o, body)
        if (no !== null) return no
        if (action === 'finalize') {
          if (!complete(o.content)) return problem(400, 'lab-order-incomplete')
          o.finalized = o.content
          return reply({ labOrderId: id, versionId: `${id}-v1`, finalizedAt: at, encounterStatus: 'in_examination' })
        }
        o.revision++
        o.content = {
          timing: (body.timing as Timing | undefined) ?? null,
          scheduledOn: (body.scheduledOn as string | undefined) ?? null,
          destination: (body.destination as Destination | undefined) ?? null,
          items: (body.items as { testCode: string }[]).map((i) => master.find((m) => m.code === i.testCode)!.name),
        }
        return reply({ revision: o.revision, lastDraftedAt: at, complete: complete(o.content), availability: [] })
      }
      if (url === '/api/lab-sets') return reply({ sets })
      if (url.startsWith('/api/order-masters/lab-tests?')) return reply({ items: master })
      return new Response('', { status: 404 })
    }),
  )
  /** 次の要求（draft：保存、list：一覧の読み、finalize：確定）を止める。返した関数で放す。 */
  const hold = (what: What) => {
    let open: () => void = () => undefined
    gates[what].push(new Promise<void>((resolve) => (open = resolve)))
    return async () => {
      open()
      await settle()
    }
  }
  return { orders, unavailable, puts, finalizes, reads, answers, hold }
}

// ---- 画面の操作 ----

const wait = (ms: number) => act(async () => void (await new Promise((r) => setTimeout(r, ms))))
const settle = async () => {
  for (let i = 0; i < 5; i++) await wait(0)
}
const patientOf = (patientId: string, patientNumber: string, name: string) => ({ patientId, patientNumber, name, nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 }) as unknown as PatientDetail
const taro = patientOf('p-1', '12340', '架空　太郎')
const taro2 = patientOf('p-2', '12357', '架空　太朗')
const panelOf = (encounterId: string, patient: PatientDetail) => (
  <LabOrderPanel
    key={encounterId} encounterId={encounterId} patient={patient} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科　担当 架空 一郎　再診"
    onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
  />
)
async function open() {
  const view = render(panelOf('e-1', taro))
  await waitFor(() => expect(maybeCard()).not.toBeNull())
  await settle()
  return view
}
/** 下書きのカード（n 番目）。なければ null。 */
const maybeCard = (n = 1) => screen.queryByRole('article', { name: new RegExp(`^検査の指示${n}　下書き`) })
function card(n = 1): HTMLElement {
  const el = maybeCard(n)
  if (el === null) throw new Error(`検査の指示${n} の下書きが画面にない`)
  return el
}
const radio = (name: string, n = 1) => within(card(n)).getByRole<HTMLInputElement>('radio', { name })
const cardButton = (name: string, n = 1) => within(card(n)).getByRole<HTMLButtonElement>('button', { name })
const toConfirm = (n = 1) => cardButton('内容を確かめて確定する', n)
const dateField = (n = 1) => within(card(n)).queryByLabelText<HTMLInputElement>(/^検査の日付/)
const removeButtons = (n = 1) => within(card(n)).queryAllByRole<HTMLButtonElement>('button', { name: '行を消す' })

/** 画面のカードに出ている中身（医師が「こう書いた」と思っている中身）。 */
function onScreen(n = 1): Content {
  const timing = (['same_day', 'next_visit', 'date'] as const).find((t) => radio(timingNames[t], n).checked) ?? null
  const rows = within(within(card(n)).getByRole('table')).getAllByRole('row').slice(1)
  return {
    timing,
    scheduledOn: timing === 'date' ? (dateField(n)?.value ?? '').replaceAll('/', '-') : null,
    destination: (['outside', 'inside'] as const).find((d) => radio(destinationNames[d], n).checked) ?? null,
    items: rows.flatMap((r) => master.map((t) => t.name).filter((name) => r.textContent?.includes(name) === true)),
  }
}
const timingNames: Record<Timing, string> = { same_day: '当日', next_visit: '次回の受診時', date: '日付を決める' }
const destinationNames: Record<Destination, string> = { outside: '外注', inside: '院内' }

const click = async (el: HTMLElement | null) => {
  const stopped = el === null || el.matches(':disabled') || el.getAttribute('aria-disabled') === 'true'
  if (!stopped) fireEvent.click(el)
  await settle()
}
const change = async (el: HTMLInputElement | null, value: string) => {
  if (el !== null && !el.readOnly && !el.matches(':disabled')) fireEvent.change(el, { target: { value } })
  await settle()
}
const option = (name: string, n = 1) => within(card(n)).queryByRole('option', { name: new RegExp(name) })
/** 検査を探す欄に打ち、候補を出したままにする（選ばない）。 */
async function showOptions(n = 1) {
  await change(within(card(n)).getByRole<HTMLInputElement>('combobox', { name: '検査を足す' }), '架空')
  await waitFor(() => expect(option(c, n)).not.toBeNull())
}

/** 指示の中身を変える操作。書けない・押せないときは何も起きない。カードが画面にないときも同じ。 */
type Edit = (n?: number) => Promise<void>
const when = (f: (n: number) => Promise<void>): Edit => async (n = 1) => {
  if (maybeCard(n) !== null) await f(n)
}
const edits = {
  外注を院内に直す: when((n) => click(radio('院内', n))),
  検査の日を当日に直す: when((n) => click(radio('当日', n))),
  検査の日を日付に直す: when((n) => click(radio('日付を決める', n))),
  検査の行を消す: when((n) => click(removeButtons(n).at(-1) ?? null)),
  出ていた候補から検査を足す: when((n) => click(option(c, n))),
  出ていた候補から検査を足す_Enter: when(async (n) => {
    const box = within(card(n)).getByRole('combobox', { name: '検査を足す' })
    if (option(c, n) === null) return
    fireEvent.keyDown(box, { key: 'ArrowDown' })
    fireEvent.keyDown(box, { key: 'ArrowDown' })
    fireEvent.keyDown(box, { key: 'Enter' })
    await settle()
  }),
  セットを足す: when((n) => click(cardButton('セットを足す', n))),
} satisfies Record<string, Edit>
type EditName = keyof typeof edits
const editNames = Object.keys(edits) as EditName[]
/** 操作の後に、画面に出ている中身が変わったか（変わった＝医師は書けたと思う）。 */
async function accepted(edit: Edit, n = 1): Promise<boolean> {
  if (maybeCard(n) === null) return false
  const before = JSON.stringify(onScreen(n))
  await edit(n)
  return maybeCard(n) !== null && JSON.stringify(onScreen(n)) !== before
}

const title = '検査の指示を確定する'
const noDialog = () => expect(screen.queryByRole('dialog')).toBeNull()
const dialog = () => screen.findByRole('dialog', { name: title })
/** 確定の窓に出ている中身。 */
function shownIn(d: HTMLElement): Content {
  const row = (name: RegExp) => {
    const dt = within(d).getAllByRole('term').find((t) => name.test(t.textContent ?? ''))
    if (dt === undefined) throw new Error(`確定の窓に ${String(name)} の行がない`)
    return { head: dt.textContent ?? '', body: dt.nextElementSibling?.textContent ?? '' }
  }
  const timing = row(/^検査の日$/).body
  const date = /^日付 (\d{4})\/(\d{2})\/(\d{2})/.exec(timing)
  const tests = row(/^検査（\d+項目）$/)
  const items = master.map((t) => t.name).filter((name) => tests.body.includes(name))
  expect(tests.head).toBe(`検査（${items.length}項目）`)
  const destination = row(/^外注・院内$/).body
  return {
    timing: date !== null ? 'date' : timing.startsWith('当日') ? 'same_day' : timing.startsWith('次回の受診時') ? 'next_visit' : null,
    scheduledOn: date === null ? null : date.slice(1).join('-'),
    destination: destination === '外注' ? 'outside' : destination === '院内' ? 'inside' : null,
    items,
  }
}
const send = async (d: HTMLElement) => {
  await click(within(d).getByRole('button', { name: '確定する' }))
}
/** また書けることを確かめる：外注か院内かを直すと画面が変わる。 */
const canWrite = async (n = 1) => {
  const next = onScreen(n).destination === 'inside' ? '外注' : '院内'
  expect(await accepted(when((m) => click(radio(next, m))), n), 'また書けるはずの欄が書けない').toBe(true)
}

const stages = [
  ['保存', 'draft'],
  ['保存の後の読み直し', 'list'],
] as const

describe('#1460 検査の指示：確定へ進む準備を待つ間（受入条件1。HZ-186 のうち検査の指示の分。UI-5-10 の(3)）', () => {
  it.each(stages.flatMap(([name, stage]) => editNames.map((edit) => ({ name, stage, edit }))))(
    '$name を待つ間に「$edit」をしても入らない。画面に出ている中身・確定の窓・確定された指示が同じ',
    async ({ stage, edit }) => {
      const server = serve()
      await open()
      // 保存していない変更を1つ作る（検査の日。どの操作とも重ならない値にするため、日付にしてから戻さず「日付」のまま日を入れる）
      const start: Content = edit === '検査の日を日付に直す' ? { ...first, timing: 'same_day' } : { ...first, timing: 'date', scheduledOn: '2026-12-10' }
      if (start.timing === 'date') {
        await click(radio('日付を決める'))
        await change(dateField(), '2026-12-10')
      } else await click(radio('当日'))
      if (edit.startsWith('出ていた候補')) await showOptions()
      if (edit === 'セットを足す') fireEvent.change(within(card()).getByRole('combobox', { name: 'セットから足す' }), { target: { value: 'set-1' } })
      expect(onScreen()).toEqual(start)
      const reads = server.reads.length
      const release = server.hold(stage)
      await click(toConfirm())
      expect(server.puts).toHaveLength(1)
      expect(server.reads).toHaveLength(stage === 'list' ? reads + 1 : reads)
      noDialog()
      expect(await accepted(edits[edit]), '待つ間に書けて、画面の中身が変わった').toBe(false)
      await release()
      const d = await dialog()
      expect(shownIn(d)).toEqual(start)
      expect(onScreen()).toEqual(start) // 窓に出ていない中身が、後ろのカードに残っていない
      expect(await accepted(edits[edit]), '確定の窓を開いている間に書けた').toBe(false)
      await send(d)
      expect(server.orders['lo-1'].finalized).toEqual(start)
      expect(server.finalizes.map((f) => [f.id, f.body.patientId, f.body.encounterId, f.body.expectedRevision])).toEqual([['lo-1', 'p-1', 'e-1', 2]])
    },
  )

  it.each(stages)('%s を待つ間に、入れてある日付を直しても入らない。窓に出た日付と確定された指示の日付が同じ', async (_, stage) => {
    const server = serve()
    await open()
    await click(radio('日付を決める'))
    await change(dateField(), '2026-12-10')
    const release = server.hold(stage)
    await click(toConfirm())
    expect(await accepted(when((n) => change(dateField(n), '2026-12-24')))).toBe(false)
    await release()
    const d = await dialog()
    expect(shownIn(d)).toEqual({ ...first, timing: 'date', scheduledOn: '2026-12-10' })
    expect(onScreen().scheduledOn).toBe('2026-12-10')
    await send(d)
    expect(server.orders['lo-1'].finalized?.scheduledOn).toBe('2026-12-10')
  })

  it('保存していない変更がなく、読み直しだけを待つ間に外注を院内に直しても入らない。窓と確定された指示は外注のままで、画面も外注のまま', async () => {
    const server = serve()
    await open()
    const release = server.hold('list')
    await click(toConfirm())
    expect(server.puts).toEqual([])
    expect(await accepted(edits.外注を院内に直す)).toBe(false)
    await release()
    const d = await dialog()
    expect([shownIn(d), onScreen()]).toEqual([first, first])
    await send(d)
    expect(server.orders['lo-1'].finalized).toEqual(first)
  })

  it('候補を探す応答が、確定へ進んだ後に届いた：届いた候補から選んでも入らない', async () => {
    const server = serve()
    await open()
    const release = server.hold('list')
    // 打ってから候補を頼むまで 200ms 空くので、確定へ進んだ後に候補が届く
    fireEvent.change(within(card()).getByRole('combobox', { name: '検査を足す' }), { target: { value: '架空' } })
    await click(toConfirm())
    await wait(300)
    expect(await accepted(edits.出ていた候補から検査を足す)).toBe(false)
    expect(await accepted(edits.出ていた候補から検査を足す_Enter)).toBe(false)
    await release()
    const d = await dialog()
    expect([shownIn(d), onScreen()]).toEqual([first, first])
    await send(d)
    expect(server.orders['lo-1'].finalized).toEqual(first)
  })

  it('先の保存の途中で続きを書いてから確定へ進む：先の保存・後の保存・読み直しの全部が終わるまで書けず、続きは窓と確定された指示に入る', async () => {
    const server = serve()
    await open()
    await click(radio('当日'))
    const releases = [server.hold('draft'), server.hold('draft'), server.hold('list')]
    await click(cardButton('下書きを保存する'))
    expect(await accepted(edits.外注を院内に直す)).toBe(true) // 確定へ進む前は書ける
    await click(toConfirm())
    for (const release of releases) {
      noDialog()
      expect(await accepted(edits.検査の行を消す)).toBe(false)
      await release()
    }
    const expected: Content = { ...first, timing: 'same_day', destination: 'inside' }
    const d = await dialog()
    expect([shownIn(d), onScreen()]).toEqual([expected, expected])
    await send(d)
    expect(server.orders['lo-1'].finalized).toEqual(expected)
    expect(server.puts).toHaveLength(2)
  })

  it('待つ間は、下書きを破棄できない（破棄の窓を開かない）', async () => {
    const server = serve()
    await open()
    const release = server.hold('list')
    await click(toConfirm())
    await click(cardButton('下書きを破棄する'))
    noDialog()
    await release()
    expect(shownIn(await dialog())).toEqual(first)
  })

  it('待つ間に［内容を確かめて確定する］を続けて押しても、保存も窓も1つ。［確定する］の二度押しでも確定は1回だけ送る', async () => {
    const server = serve()
    await open()
    await click(radio('院内'))
    const release = server.hold('draft')
    fireEvent.click(toConfirm())
    fireEvent.click(toConfirm())
    await settle()
    await click(toConfirm())
    await release()
    const d = await dialog()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    expect(server.puts).toHaveLength(1)
    const go = within(d).getByRole('button', { name: '確定する' })
    fireEvent.click(go)
    fireEvent.click(go)
    await settle()
    expect(server.finalizes).toHaveLength(1)
    expect(server.orders['lo-1'].finalized).toEqual({ ...first, destination: 'inside' })
  })

  it('下書きが2つ：1つ目の準備を待つ間に2つ目を直しても、画面に出ている2つ目の中身は消えず、1つ目の窓・確定に混ざらない。2つ目の窓と確定に入る', async () => {
    const second: Content = { timing: 'same_day', scheduledOn: null, destination: 'outside', items: [c] }
    const server = serve({ 'lo-2': { encounterId: 'e-1', patientId: 'p-1', revision: 5, content: second, finalized: null } })
    await open()
    await click(radio('当日'))
    const release = server.hold('draft')
    await click(toConfirm())
    // 止めても、受け付けてもよい。受け付けたら、その中身が最後まで残る
    const now: Content = (await accepted(edits.外注を院内に直す, 2)) ? { ...second, destination: 'inside' } : second
    await release()
    const one = await dialog()
    expect(shownIn(one)).toEqual({ ...first, timing: 'same_day' })
    expect(onScreen(2)).toEqual(now)
    await send(one)
    expect(server.orders['lo-1'].finalized).toEqual({ ...first, timing: 'same_day' })
    await waitFor(() => expect(maybeCard(2)).toBeNull()) // 確定した方が消え、残りが1つ目になる
    expect(onScreen()).toEqual(now)
    await canWrite()
    const last = onScreen()
    await click(toConfirm())
    const two = await dialog()
    expect(shownIn(two)).toEqual(last)
    await send(two)
    expect(server.orders['lo-2'].finalized).toEqual(last)
  })

  it('待つ間に別の患者の受付に移った：前の患者の窓を開かず、移った先の指示は書けて、その患者・受付で確定できる', async () => {
    const next: Content = { timing: 'same_day', scheduledOn: null, destination: 'outside', items: [c] }
    const server = serve({ 'lo-9': { encounterId: 'e-2', patientId: 'p-2', revision: 1, content: next, finalized: null } })
    const view = await open()
    await click(radio('当日'))
    const release = server.hold('draft')
    await click(toConfirm())
    view.rerender(panelOf('e-2', taro2))
    await waitFor(() => expect(maybeCard()?.textContent).toContain(c))
    await canWrite() // 前の患者の応答を待っていても、書けないままにしない
    await release()
    noDialog()
    expect(onScreen()).toEqual({ ...next, destination: 'inside' })
    await click(toConfirm())
    const d = await dialog()
    expect(d.textContent).toContain('架空　太朗')
    expect(shownIn(d)).toEqual({ ...next, destination: 'inside' })
    await send(d)
    expect(server.finalizes.map((f) => [f.id, f.body.patientId, f.body.encounterId])).toEqual([['lo-9', 'p-2', 'e-2']])
    expect(server.orders['lo-1'].finalized).toBeNull()
  })
})

describe('#1460 確定へ進めなかったときと、窓を閉じた後は、また書ける（書けないままにしない。HZ-110）', () => {
  /** もう一度確定へ進むと、今の画面の中身が窓と確定された指示に入る。 */
  async function confirmNow(server: ReturnType<typeof serve>) {
    const now = onScreen()
    await click(toConfirm())
    const d = await dialog()
    expect(shownIn(d)).toEqual(now)
    await send(d)
    expect(server.orders['lo-1'].finalized).toEqual(now)
  }

  it.each(['やめる', 'Esc'] as const)('窓を %s で閉じる：押したボタンにフォーカスが戻り、また書けて、直した中身が次の窓と確定された指示に入る', async (how) => {
    const server = serve()
    await open()
    await click(radio('当日'))
    const release = server.hold('list')
    toConfirm().focus()
    await click(toConfirm())
    // 本物のブラウザは、押せなくなったボタンからフォーカスを外す（body に落ちる）。jsdom は外さないので、同じ状態を作る
    if (toConfirm().disabled) act(() => (document.activeElement as HTMLElement).blur())
    await release()
    const d = await dialog()
    if (how === 'Esc') fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    else await click(within(d).getByRole('button', { name: 'やめる' }))
    await wait(20)
    noDialog()
    expect(document.activeElement).toBe(toConfirm())
    expect(onScreen()).toEqual({ ...first, timing: 'same_day' })
    await canWrite()
    expect(await accepted(edits.検査の行を消す)).toBe(true)
    await confirmNow(server)
    expect(server.orders['lo-1'].finalized).toEqual({ timing: 'same_day', scheduledOn: null, destination: 'inside', items: [a] })
  })

  it.each([
    ['500', () => problem(500, 'internal-error')],
    ['応答がない', lost],
    ['403（権限がない）', () => problem(403, 'forbidden')],
    ['400（入力が不正）', () => problem(400, 'validation')],
  ])('保存の失敗（%s）：窓を開かず、書いた中身を残して知らせる。フォーカスを失わず、また書けて、直した中身が確定された指示に入る', async (_, answer) => {
    const server = serve()
    await open()
    await click(radio('当日'))
    server.answers.draft.push(answer)
    const release = server.hold('draft')
    toConfirm().focus()
    await click(toConfirm())
    if (toConfirm().disabled) act(() => (document.activeElement as HTMLElement).blur())
    await release()
    await wait(20)
    noDialog()
    expect(document.body.textContent).toContain('保存できませんでした') // カードの中か、面の上の知らせ
    expect(document.activeElement, 'フォーカスが body に落ちたまま（UI-7-9 の(4)）').not.toBe(document.body)
    expect(onScreen()).toEqual({ ...first, timing: 'same_day' })
    await canWrite()
    await confirmNow(server)
    expect(server.orders['lo-1'].finalized).toEqual({ ...first, timing: 'same_day', destination: 'inside' })
  })

  it.each([
    ['500', () => problem(500, 'internal-error')],
    ['応答がない', lost],
  ])('保存の後の読み直しの失敗（%s）：窓を開かない。［読み直す］の後に書いた中身が残り、また書けて確定できる', async (_, answer) => {
    const server = serve()
    await open()
    await click(radio('当日'))
    server.answers.list.push(answer)
    await click(toConfirm())
    noDialog()
    if (maybeCard() === null) await click(screen.getByRole('button', { name: '読み直す' }))
    expect(onScreen()).toEqual({ ...first, timing: 'same_day' })
    await canWrite()
    await confirmNow(server)
  })

  it('読み直したら使えない検査があった：窓を開かずに理由を出し、その行を消してまた確定へ進める', async () => {
    const server = serve()
    await open()
    await click(radio('当日'))
    server.unavailable.add(b)
    await click(toConfirm())
    noDialog()
    expect(card().textContent).toContain('選び直しが要る')
    expect(await accepted(edits.検査の行を消す)).toBe(true)
    await canWrite()
    await confirmNow(server)
    expect(server.orders['lo-1'].finalized).toEqual({ timing: 'same_day', scheduledOn: null, destination: 'inside', items: [a] })
  })

  it('別の画面での保存と衝突した（409）：窓を開かずに知らせ、書いた中身を黙って替えない。保存されている内容に切り替えると、また書けて確定できる', async () => {
    const server = serve()
    await open()
    await click(radio('当日'))
    const elsewhere: Content = { ...first, items: [c] }
    Object.assign(server.orders['lo-1'], { revision: 9, content: elsewhere })
    await click(toConfirm())
    noDialog()
    expect(screen.getByText(/この下書きは、別の画面で保存されています/)).toBeTruthy()
    expect(onScreen()).toEqual({ ...first, timing: 'same_day' })
    await click(cardButton('保存されている内容に切り替える'))
    expect(onScreen()).toEqual(elsewhere)
    await canWrite()
    await confirmNow(server)
  })

  it('確定が断られた（403）：窓を閉じ、中身を残し、また書けて確定できる', async () => {
    const server = serve()
    await open()
    await click(radio('当日'))
    server.answers.finalize.push(() => problem(403, 'forbidden'))
    await click(toConfirm())
    await send(await dialog())
    noDialog()
    expect(server.orders['lo-1'].finalized).toBeNull()
    expect(onScreen()).toEqual({ ...first, timing: 'same_day' })
    await canWrite()
    await confirmNow(server)
  })

  it('確定へ進まない保存（［下書きを保存する］）を待つ間は今までどおり書けて、続きは「保存していない変更」として残る', async () => {
    const server = serve()
    await open()
    await click(radio('当日'))
    const release = server.hold('draft')
    await click(cardButton('下書きを保存する'))
    expect(await accepted(edits.外注を院内に直す)).toBe(true)
    await release()
    expect(onScreen()).toEqual({ ...first, timing: 'same_day', destination: 'inside' })
    expect(card().textContent).toContain('保存していない変更があります')
    await confirmNow(server)
  })
})

describe('#1460 確定できた後、一覧を読み直すまで（UI-5-10 の(3)。チケットの受入条件の外だが、同じ形で変更が消える）', () => {
  it.each(['外注を院内に直す', '検査の行を消す', '出ていた候補から検査を足す'] as const)('読み直しの応答が遅れている間に「%s」をしても入らない（入ると、読み直しで知らせなく消える）', async (edit) => {
    const server = serve()
    await open()
    if (edit === '出ていた候補から検査を足す') await showOptions()
    await click(toConfirm())
    const d = await dialog()
    const release = server.hold('list')
    await send(d)
    expect(server.orders['lo-1'].finalized).toEqual(first)
    noDialog()
    // カードを出したままなら書けない形、出さないならカードがない、のどちらでもよい
    expect(await accepted(edits[edit])).toBe(false)
    await release()
    expect(maybeCard()).toBeNull()
    expect(screen.getByRole('article', { name: '確定した検査の指示1' }).textContent).toContain('外注')
  })
})

/** 種を固定した乱数（mulberry32）。 */
const random = (seed: number) => () => {
  seed = (seed + 0x6d2b79f5) | 0
  let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
  t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
  return ((t ^ (t >>> 14)) >>> 0) / 4294967296
}

describe('#1460 操作の順番を変えても成り立つこと（design-and-verification.md 3.5）', () => {
  it.each([1460, 14600])('種 %i：書く・保存・確定へ進む・応答の遅れと失敗・窓を閉じる・確定を並べても、画面に出た中身は消えず、確定の窓・確定された指示と同じ', async (seed) => {
    const next = random(seed)
    const did: Record<string, number> = {}
    for (let round = 0; round < 12; round++) {
      const server = serve()
      await open()
      const steps: string[] = []
      const step = (name: string) => {
        steps.push(name)
        did[name] = (did[name] ?? 0) + 1
      }
      const where = () => `種 ${seed}、${round + 1}回目、操作：${steps.join(' → ')}`
      /** 画面が受け付けた、最後の中身。 */
      let written = onScreen()
      let releases: (() => Promise<void>)[] = []
      const write = async (state: string) => {
        const usable = (['外注を院内に直す', '検査の日を当日に直す'] as const).flatMap((e) => [e, `${e}（逆）` as const])
        const pick = Math.floor(next() * (usable.length + 2))
        const name = pick < usable.length ? usable[pick] : pick === usable.length ? '検査の行を消す' : 'セットを足す'
        const run: Edit =
          name === '外注を院内に直す（逆）' ? when((n) => click(radio('外注', n)))
          : name === '検査の日を当日に直す（逆）' ? when((n) => click(radio('次回の受診時', n)))
          : name === 'セットを足す' ? when(async (n) => {
              const box = within(card(n)).getByRole<HTMLSelectElement>('combobox', { name: 'セットから足す' })
              if (!box.disabled) fireEvent.change(box, { target: { value: 'set-1' } })
              await edits.セットを足す(n)
            })
          : name === '検査の行を消す' ? when(async (n) => {
              if (removeButtons(n).length > 1) await edits.検査の行を消す(n) // 0行にすると確定へ進めない
            })
          : edits[name]
        await accepted(run)
        step(`書く（${state}）`)
        if (maybeCard() !== null) written = onScreen()
      }
      for (let i = 0; i < 40 && server.orders['lo-1'].finalized === null; i++) {
        const d = screen.queryByRole('dialog', { name: title })
        const dice = next()
        if (d !== null) {
          releases = []
          expect(shownIn(d), where()).toEqual(written)
          if (dice < 0.4) {
            step('窓を閉じる')
            await click(within(d).getByRole('button', { name: 'やめる' }))
            await wait(1)
          } else {
            step('確定する')
            const release = server.hold('list')
            await send(d)
            expect(server.orders['lo-1'].finalized, where()).toEqual(written)
            const before = written
            await write('確定の後の読み直しを待つ間')
            expect(written, `${where()}：確定の後に書いた中身が消える`).toEqual(before)
            await release()
            expect(maybeCard(), where()).toBeNull()
          }
        } else if (releases.length > 0) {
          if (dice < 0.5) await write('準備を待つ間')
          else {
            step('応答が届く')
            await releases.shift()!()
          }
        } else if (dice < 0.5) await write('待っていない')
        else if (dice < 0.6) {
          step('下書きを保存する')
          await click(cardButton('下書きを保存する'))
        } else {
          const dirty = card().textContent?.includes('保存していない変更があります') === true
          const fails = dirty && next() < 0.25
          step(fails ? '確定へ進む（保存が失敗）' : '確定へ進む')
          if (fails) server.answers.draft.push(() => problem(500, 'internal-error'))
          releases = [...(dirty ? [server.hold('draft')] : []), ...(fails ? [] : [server.hold('list')])]
          await click(toConfirm())
        }
        if (maybeCard() !== null) expect(onScreen(), where()).toEqual(written)
      }
      cleanup()
    }
    // 選ばれないまま通っていないこと
    for (const name of ['書く（待っていない）', '書く（準備を待つ間）', '書く（確定の後の読み直しを待つ間）', '応答が届く', '下書きを保存する', '確定へ進む', '確定へ進む（保存が失敗）', '窓を閉じる', '確定する'])
      expect(did[name] ?? 0, `「${name}」が一度も起きていない`).toBeGreaterThan(0)
  })
})

// ---- #1464：同じ医師が同じ受付を2つの画面で開いている。この画面が確定へ進む準備で読み直したら、別の画面で保存されていた ----

/** 別の画面（同じ医師・同じ受付）で保存する。 */
function saveElsewhere(server: ReturnType<typeof serve>, content: Content, id = 'lo-1') {
  const o = server.orders[id]
  if (JSON.stringify(o.content) === JSON.stringify(content)) throw new Error('別の画面の中身が、保存されている中身と同じ')
  o.revision++
  o.content = content
}
const savedElsewhere = /この下書きは、別の画面で保存されています/
const switchButton = (n = 1) => within(card(n)).queryByRole<HTMLButtonElement>('button', { name: '保存されている内容に切り替える' })

/** 衝突として止まっている：窓を開かずに知らせ、この画面の中身を黙って替えず、書けない。もう一度押しても窓は開かず、破棄にも進めず、別の画面の内容はサーバーに残る。 */
async function expectStopped(server: ReturnType<typeof serve>, shown: Content, theirs: Content, id = 'lo-1', n = 1) {
  noDialog()
  expect(screen.getByText(savedElsewhere)).toBeTruthy()
  expect(switchButton(n), '保存されている内容に切り替えるボタンがない').not.toBeNull()
  expect(onScreen(n)).toEqual(shown)
  for (const edit of ['外注を院内に直す', '検査の行を消す'] as const) expect(await accepted(edits[edit], n), `止まった後に「${edit}」が入った`).toBe(false)
  for (const name of ['下書きを保存する', '下書きを破棄する', '内容を確かめて確定する']) {
    await click(cardButton(name, n))
    noDialog()
  }
  expect(server.orders[id].content).toEqual(theirs)
  expect(server.orders[id].finalized).toBeNull()
  expect(server.finalizes.filter((f) => f.id === id)).toEqual([])
}
/** ［保存されている内容に切り替える］の後は、別の画面の内容が出て、また書けて、書いた中身がこの患者・受付の、今の版で確定される。 */
async function switchAndFinalize(server: ReturnType<typeof serve>, theirs: Content) {
  await click(switchButton())
  expect(onScreen()).toEqual(theirs)
  expect(screen.queryByText(savedElsewhere)).toBeNull()
  await canWrite()
  const now = onScreen()
  await click(toConfirm())
  const d = await dialog()
  expect([shownIn(d), onScreen()]).toEqual([now, now])
  const { revision } = server.orders['lo-1']
  await send(d)
  expect(server.orders['lo-1'].finalized).toEqual(now)
  expect(server.finalizes.map((f) => [f.id, f.body.patientId, f.body.encounterId, f.body.expectedRevision])).toEqual([['lo-1', 'p-1', 'e-1', revision]])
}
const theirTests: Content = { ...first, items: [c] }

describe('#1464 検査の指示：確定の準備で読み直したら別の画面で保存されていた（受入条件1。HZ-186 のうち検査の指示の、別の画面の内容の上書き）', () => {
  it.each(['［下書きを保存する］', '3秒の自動の保存'])('チケットの順：書きかけのない画面で確定へ進み、窓が開いたら［やめる］で閉じ、外注を院内に直す。%s で、別の画面で替えた検査が消えない', async (how) => {
    const server = serve()
    await open()
    saveElsewhere(server, theirTests)
    await click(toConfirm())
    const d = screen.queryByRole('dialog', { name: title })
    if (d !== null) await click(within(d).getByRole('button', { name: 'やめる' }))
    await wait(20)
    await edits.外注を院内に直す()
    if (how === '3秒の自動の保存') await wait(3300)
    else await click(cardButton('下書きを保存する'))
    expect(server.orders['lo-1'].content, '別の画面で保存した内容が、知らせなく上書きされた').toEqual(theirTests)
    expect(screen.getByText(savedElsewhere)).toBeTruthy()
  })

  it.each<[string, Content]>([
    ['検査', theirTests],
    ['検査の日', { ...first, timing: 'same_day' }],
    ['日付', { ...first, timing: 'date', scheduledOn: '2026-12-10' }],
    ['外注・院内', { ...first, destination: 'inside' }],
    ['外注・院内を空にした（確定できない中身）', { ...first, destination: null }],
  ])('別の画面で替えたもの：%s。窓を開かず衝突として止め、フォーカスを失わない。切り替えると別の画面の内容が出て、また書けて確定できる', async (_, theirs) => {
    const server = serve()
    await open()
    saveElsewhere(server, theirs)
    toConfirm().focus()
    await click(toConfirm())
    noDialog()
    const active = document.activeElement
    expect(active === null || active === document.body || active.matches(':disabled'), 'フォーカスが body か、押せないボタンにある（UI-7-6）').toBe(false)
    await expectStopped(server, first, theirs)
    expect(server.puts).toEqual([])
    await switchAndFinalize(server, theirs)
  })

  it('この画面の保存が通った後、読み直しが返る前に別の画面で保存された：衝突として止め、この画面で書いた中身を残す。別の画面の内容は消えない', async () => {
    const server = serve()
    await open()
    await click(radio('当日'))
    const release = server.hold('list')
    await click(toConfirm())
    expect(server.orders['lo-1'].content).toEqual({ ...first, timing: 'same_day' })
    saveElsewhere(server, theirTests)
    await release()
    await expectStopped(server, { ...first, timing: 'same_day' }, theirTests)
    expect(server.puts).toHaveLength(1)
    await switchAndFinalize(server, theirTests)
  })

  it('別の画面で保存された検査が、今は使えない：版だけを取り込んで続けず、衝突として止める。この画面の行に、別の画面の行の「選び直しが要る」を付けない', async () => {
    const server = serve()
    await open()
    saveElsewhere(server, theirTests)
    server.unavailable.add(c)
    await click(toConfirm())
    expect(card().textContent).not.toContain('選び直しが要る')
    await expectStopped(server, first, theirTests)
    await click(switchButton())
    expect(onScreen()).toEqual(theirTests)
    expect(card().textContent).toContain('選び直しが要る')
  })

  it('読み直しを待つ間にほかのタブへ移っていた（窓を開かない場合）：戻ってから直して保存しても、別の画面の内容は消えない', async () => {
    const server = serve()
    const view = await open()
    const release = server.hold('list')
    await click(toConfirm())
    saveElsewhere(server, theirTests)
    view.container.hidden = true
    await release()
    view.container.hidden = false
    await settle()
    await edits.外注を院内に直す()
    await click(cardButton('下書きを保存する'))
    await expectStopped(server, onScreen(), theirTests)
  })

  it.each([
    ['500', () => problem(500, 'internal-error')],
    ['応答がない', lost],
    ['403（権限がない）', () => problem(403, 'forbidden')],
  ])('読み直しの失敗（%s）：窓を開かない。［読み直す］の後に直して保存しても、別の画面の内容は消えず、知らせる', async (_, answer) => {
    const server = serve()
    await open()
    saveElsewhere(server, theirTests)
    server.answers.list.push(answer)
    await click(toConfirm())
    noDialog()
    if (maybeCard() === null) await click(screen.getByRole('button', { name: '読み直す' }))
    await edits.外注を院内に直す()
    await click(cardButton('下書きを保存する'))
    expect(server.orders['lo-1'].content).toEqual(theirTests)
    expect(screen.getByText(savedElsewhere)).toBeTruthy()
  })

  describe('下書きが2つ（同じ患者の別の指示）', () => {
    const second: Content = { timing: 'same_day', scheduledOn: null, destination: 'outside', items: [b] }
    const two = () => serve({ 'lo-2': { encounterId: 'e-1', patientId: 'p-1', revision: 5, content: second, finalized: null } })

    it('確定へ進んだ方が別の画面で保存されていた：その指示だけを止める。もう1つは書けて確定でき、その後も、止めた方の別の画面の内容は消えない', async () => {
      const server = two()
      await open()
      saveElsewhere(server, theirTests)
      await click(toConfirm())
      await expectStopped(server, first, theirTests)
      await canWrite(2)
      await click(toConfirm(2))
      const d = await dialog()
      expect(shownIn(d)).toEqual({ ...second, destination: 'inside' })
      await send(d)
      expect(server.orders['lo-2'].finalized).toEqual({ ...second, destination: 'inside' })
      await waitFor(() => expect(maybeCard(2)).toBeNull())
      if (switchButton() === null) await edits.外注を院内に直す() // 止まったままでなければ、書いても上書きしないことを見る
      await click(cardButton('下書きを保存する'))
      expect(server.orders['lo-1']).toMatchObject({ content: theirTests, finalized: null })
      expect(switchButton()).not.toBeNull()
    })

    it('別の画面で保存されていたのは、確定へ進んだ方ではない：確定へ進んだ方の窓は開く。もう1つを直して保存すると衝突として止まり、別の画面の内容は消えない', async () => {
      const server = two()
      await open()
      saveElsewhere(server, theirTests, 'lo-2')
      await click(toConfirm())
      const d = await dialog()
      expect(shownIn(d)).toEqual(first)
      await click(within(d).getByRole('button', { name: 'やめる' }))
      await wait(20)
      expect(await accepted(edits.外注を院内に直す, 2)).toBe(true)
      await click(cardButton('下書きを保存する', 2))
      await expectStopped(server, { ...second, destination: 'inside' }, theirTests, 'lo-2', 2)
    })
  })

  it('読み直しを待つ間に別の患者の受付に移った：前の患者の衝突の知らせを出さず、移った先の指示を止めない。前の患者の指示は、別の画面で保存されたまま', async () => {
    const next: Content = { timing: 'same_day', scheduledOn: null, destination: 'outside', items: [b] }
    const server = serve({ 'lo-9': { encounterId: 'e-2', patientId: 'p-2', revision: 1, content: next, finalized: null } })
    const view = await open()
    const release = server.hold('list')
    await click(toConfirm())
    saveElsewhere(server, theirTests)
    view.rerender(panelOf('e-2', taro2))
    await waitFor(() => expect(maybeCard()?.textContent).toContain(b))
    await release()
    noDialog()
    expect(screen.queryByText(savedElsewhere)).toBeNull()
    expect(switchButton()).toBeNull()
    await canWrite()
    await click(toConfirm())
    const d = await dialog()
    expect(d.textContent).toContain('架空　太朗')
    await send(d)
    expect(server.orders['lo-9'].finalized).toEqual({ ...next, destination: 'inside' })
    expect(server.finalizes.map((f) => [f.id, f.body.patientId, f.body.encounterId])).toEqual([['lo-9', 'p-2', 'e-2']])
    expect(server.orders['lo-1']).toMatchObject({ content: theirTests, finalized: null })
  })

  const contents: readonly Content[] = (['same_day', 'next_visit'] as const).flatMap((timing) =>
    (['outside', 'inside'] as const).flatMap((destination) => [[a], [c], [a, c]].map((items) => ({ timing, scheduledOn: null, destination, items }))),
  )

  it.each([1464, 14640])('種 %i：この画面で書く・保存・確定へ進む・窓を閉じる・確定・切り替えるの間に別の画面の保存を挟んでも、見ていない別の画面の内容は上書きも確定もされず、この画面の中身も黙って替わらない', async (seed) => {
    const next = random(seed)
    const did: Record<string, number> = {}
    for (let round = 0; round < 12; round++) {
      const server = serve()
      await open()
      const steps: string[] = []
      const step = (name: string) => {
        steps.push(name)
        did[name] = (did[name] ?? 0) + 1
      }
      const where = () => `種 ${seed}、${round + 1}回目、操作：${steps.join(' → ')}`
      /** この画面に出ているはずの中身。 */
      let written = onScreen()
      /** 別の画面で最後に保存された、この画面でまだ見ていない中身。 */
      let theirs: Content | null = null
      const elsewhere = (state: string) => {
        const now = JSON.stringify(server.orders['lo-1'].content)
        const others = contents.filter((x) => JSON.stringify(x) !== now && JSON.stringify(x) !== JSON.stringify(written))
        theirs = others[Math.floor(next() * others.length)]
        saveElsewhere(server, theirs)
        step(`別の画面で保存（${state}）`)
      }
      for (let i = 0; i < 40 && server.orders['lo-1'].finalized === null; i++) {
        const d = screen.queryByRole('dialog', { name: title })
        const dice = next()
        if (d !== null) {
          expect(shownIn(d), `${where()}：窓と画面の中身が違う`).toEqual(written)
          if (dice < 0.35) elsewhere('窓が開いている')
          else if (dice < 0.65) {
            step('窓を閉じる')
            await click(within(d).getByRole('button', { name: 'やめる' }))
            await wait(1)
          } else {
            const stale = theirs !== null
            step(stale ? '確定する（別の画面で保存済み）' : '確定する')
            await send(d)
            expect(server.orders['lo-1'].finalized, where()).toEqual(stale ? null : written)
          }
        } else if (switchButton() !== null) {
          if (dice < 0.2) elsewhere('止まっている')
          else if (dice < 0.4) {
            step('止まっているのに書く')
            await edits.外注を院内に直す()
            await click(toConfirm())
          } else {
            step('切り替える')
            await click(switchButton())
            if (theirs !== null) written = theirs
            theirs = null
          }
        } else if (dice < 0.25) elsewhere('書いている')
        else if (dice < 0.5) {
          step('書く')
          await click(radio(written.destination === 'inside' ? '外注' : '院内'))
          written = { ...written, destination: written.destination === 'inside' ? 'outside' : 'inside' }
        } else if (dice < 0.6) {
          step('下書きを保存する')
          await click(cardButton('下書きを保存する'))
        } else {
          // 書きかけがあり、別の画面で保存されているときは、保存が断られて読み直しまで進まない（読み直しを止めない）
          const refused = theirs !== null && card().textContent?.includes('保存していない変更があります') === true
          const release = refused ? null : server.hold('list')
          await click(toConfirm())
          step(refused ? '確定へ進む（保存が断られる）' : '確定へ進む')
          if (release !== null) {
            if (next() < 0.4) elsewhere('読み直しを待つ間')
            await release()
          }
          if (theirs !== null) expect(screen.queryByRole('dialog'), `${where()}：見ていない保存があるのに窓が開いた`).toBeNull()
        }
        if (theirs !== null) {
          expect(server.orders['lo-1'].content, `${where()}：別の画面の内容が上書きされた`).toEqual(theirs)
          expect(server.orders['lo-1'].finalized, where()).toBeNull()
        }
        if (server.orders['lo-1'].finalized === null) expect(onScreen(), `${where()}：この画面の中身が変わった`).toEqual(written)
      }
      cleanup()
    }
    // 選ばれないまま通っていないこと
    for (const name of ['書く', '下書きを保存する', '確定へ進む', '確定へ進む（保存が断られる）', '窓を閉じる', '確定する', '確定する（別の画面で保存済み）', '切り替える', '止まっているのに書く', ...['書いている', '読み直しを待つ間', '窓が開いている', '止まっている'].map((s) => `別の画面で保存（${s}）`)])
      expect(did[name] ?? 0, `「${name}」が一度も起きていない`).toBeGreaterThan(0)
  })
})
