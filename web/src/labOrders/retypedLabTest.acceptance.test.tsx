// #1484（リスクA）の実装前の受入テスト：検査を足す欄で、打ち直した後に、前の文字で探した検査が入らない。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1484 の受入条件2・4、lab-orders-ui.md 4.2（検査を足す）・LU-3、病名の欄の守り（DiseasePanel.tsx の NamePicker。今の入力の候補だけを出す）。
// 直す前の動き：「血糖」で候補が出た後に「尿」と打ち直すと、次の候補が届くまで前の候補が残り、その間の Enter で「空腹時血糖」が指示に入る。
// 名前の頭の【Pending】は、実装がないと落ちる試験。【回帰】は、実装の前から通る試験（今の約束が崩れないことの確かめ）。
// 待つ間の見せ方（一覧を閉じる、「探しています」と出す、前の候補を選べない形で残す）は決めない。照らすのは次の2つ：
// - 打ち直した後の Enter・↓・候補の押しで、今の文字で探していない検査が指示に入らない（画面の表と、保存で送る中身）。
// - 今の文字で探した候補が届けば、今までどおり選べる。
// 候補の応答は試験が手で返す（時間の長さに頼らない）。架空の患者だけを使う。検査の符号は架空。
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

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const testOf = (code: string, name: string, specimen: string) => ({ releaseId: 'rel-1', source: 'ZERO架空マスタ', version: '2026.12.1', code, name, nameKana: '', specimen })
const glucose = testOf('ZL0001', '空腹時血糖', 'blood')
const glucoseAny = testOf('ZL0002', '随時血糖', 'blood')
const urine = testOf('ZL0003', '尿一般', 'urine')
const urineAlbumin = testOf('ZL0004', '尿中アルブミン', 'urine')
const master = [glucose, glucoseAny, urine, urineAlbumin]
/** 文字に当たる検査（サーバーの検索の代わり。名前の部分一致）。 */
const matches = (q: string) => (q === '' ? [] : master.filter((t) => t.name.includes(q)))

/** 候補を探す要求の1つ。answer を呼ぶまで応答しない。 */
type Search = { readonly q: string; done: boolean; answer: (response?: Response) => Promise<void> }

function serve() {
  const searches: Search[] = []
  const puts: Json[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(input), 'http://localhost')
      if (url.pathname === '/api/encounters/e-1/lab-orders')
        return json({
          encounterId: 'e-1', patientId: 'p-1', finalized: [], cancelled: [], otherDrafts: [], due: [],
          myDrafts: [{ labOrderId: 'lo-1', versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-04T01:30:00Z', timing: 'next_visit', scheduledOn: null, destination: 'outside', complete: false, items: [] }],
        })
      if (url.pathname === '/api/lab-orders/lo-1/draft') {
        puts.push(JSON.parse(String(init?.body)) as Json)
        return json({ revision: 1 + puts.length, lastDraftedAt: '2026-12-04T01:31:00Z', complete: false, availability: [] })
      }
      if (url.pathname === '/api/lab-sets') return json({ sets: [] })
      if (url.pathname === '/api/order-masters/lab-tests') {
        const q = url.searchParams.get('q') ?? ''
        if (q === '') return json({ items: [glucose] }) // 今の一覧の版を読むための要求
        return new Promise<Response>((resolve) => {
          const search: Search = {
            q,
            done: false,
            answer: async (response) => {
              search.done = true
              await act(async () => resolve(response ?? json({ items: matches(q) })))
              await settle()
            },
          }
          searches.push(search)
        })
      }
      return json({}, 404)
    }),
  )
  return { searches, puts, waiting: () => searches.filter((s) => !s.done) }
}
type Server = ReturnType<typeof serve>

const settle = () => act(async () => new Promise<void>((resolve) => setTimeout(resolve, 0)))
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const box = () => screen.getByRole<HTMLInputElement>('combobox', { name: '検査を足す' })
const type = (value: string) => fireEvent.change(box(), { target: { value } })
const key = (name: string) => fireEvent.keyDown(box(), { key: name })
const option = (t: { name: string }) => screen.queryByRole('option', { name: new RegExp(`^${t.name}`) })

async function open(): Promise<Server> {
  const server = serve()
  render(
    <LabOrderPanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科　担当 架空 一郎　再診"
      onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
    />,
  )
  await screen.findByRole('combobox', { name: '検査を足す' })
  await settle()
  return server
}
/** 今の文字で候補を頼むまで待つ（打ってから頼むまでに少し間がある）。 */
async function requested(server: Server, q: string): Promise<Search> {
  await waitFor(() => expect(server.waiting().at(-1)?.q).toBe(q))
  return server.waiting().at(-1)!
}
/** 打って、その文字の候補が出るまで進める。 */
async function showOptions(server: Server, q: string) {
  type(q)
  await (await requested(server, q)).answer()
  for (const t of matches(q)) expect(option(t), `「${q}」の候補に ${t.name} が出ていない`).not.toBeNull()
}
/** 指示の表に入っている検査の名前（行の順）。 */
const rows = () =>
  within(screen.getByRole('table')).getAllByRole('row').flatMap((r) => master.filter((t) => r.textContent?.includes(t.code) === true).map((t) => t.name))
/** 下書きを保存して、サーバーへ送った検査の名前。 */
async function saved(server: Server): Promise<string[]> {
  fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
  await waitFor(() => expect(server.puts.length).toBeGreaterThan(0))
  return (server.puts.at(-1)!.items as { testCode: string }[]).map((i) => master.find((t) => t.code === i.testCode)!.name)
}

/** 候補を選ぼうとする操作。候補が出ていなければ、押す操作は何もしない。 */
const picks: readonly { by: string; pick: () => void }[] = [
  { by: 'Enter', pick: () => key('Enter') },
  { by: '↓ と Enter', pick: () => { key('ArrowDown'); key('Enter') } },
  { by: '出ている候補を押す', pick: () => { const o = screen.queryAllByRole('option')[0]; if (o !== undefined) fireEvent.click(o) } },
]
const retypes: readonly { how: string; retype: () => void; q: string }[] = [
  { how: '別の文字に打ち直した（血糖 → 尿）', retype: () => type('尿'), q: '尿' },
  { how: '空にしてから打ち直した（血糖 → 空 → 尿）', retype: () => { type(''); type('尿') }, q: '尿' },
  { how: '文字を足した（血糖 → 随時血糖）', retype: () => type('随時血糖'), q: '随時血糖' },
]

describe('#1484 受入条件2（lab-orders-ui.md 4.2）：検査を足す欄は、今の文字で探した候補だけを選べる', () => {
  it.each(retypes.flatMap((r) => picks.map((p) => ({ ...r, ...p }))))('【Pending】打ち直し方：「$how」。直後（次の候補を頼む前）に「$by」をしても、前の文字の候補が指示に入らない', async ({ retype, pick }) => {
    const server = await open()
    await showOptions(server, '血糖')
    retype()
    pick()
    await settle()
    expect(rows(), '前の文字「血糖」の候補が入った').toEqual([])
  })

  it.each(retypes.flatMap((r) => picks.map((p) => ({ ...r, ...p }))))('【Pending】打ち直し方：「$how」。次の候補の応答を待つ間に「$by」をしても入らない。届いた後は今の文字の候補が入り、保存もそれだけ', async ({ retype, pick, q }) => {
    const server = await open()
    await showOptions(server, '血糖')
    retype()
    const search = await requested(server, q)
    pick()
    await settle()
    expect(rows(), '前の文字「血糖」の候補が入った').toEqual([])
    expect(box().value, '打った文字が消えた').toBe(q)
    await search.answer()
    key('Enter')
    await settle()
    expect(rows()).toEqual([matches(q)[0].name])
    expect(await saved(server)).toEqual([matches(q)[0].name])
  })

  it('【Pending】打ち直した後の検索が失敗した：失敗を待つ間も、失敗した後も、前の候補が入らない', async () => {
    const server = await open()
    await showOptions(server, '血糖')
    type('尿')
    const search = await requested(server, '尿')
    key('Enter')
    await settle()
    expect(rows(), '失敗を待つ間').toEqual([])
    await search.answer(json({ type: 'about:blank', status: 503 }, 503))
    key('ArrowDown')
    key('Enter')
    await settle()
    expect(rows(), '失敗した後').toEqual([])
  })

  it('【回帰】候補が出る前に打ち直し、前の文字の候補が後から届いた：前の候補は出ず、Enter でも入らない（LU-3）', async () => {
    const server = await open()
    type('血糖')
    const old = await requested(server, '血糖')
    type('尿')
    const now = await requested(server, '尿')
    await old.answer()
    key('Enter')
    await settle()
    expect([option(glucose), option(glucoseAny)]).toEqual([null, null])
    expect(rows()).toEqual([])
    await now.answer()
    key('Enter')
    await settle()
    expect(rows()).toEqual([urine.name])
  })
})

describe('#1484 受入条件2：打ち直していなければ、今までどおり選べる', () => {
  it('【回帰】候補が届いた後の Enter で先頭が入り、欄が空になる。続けて別の文字で探して、↓ と Enter で2つ目を足せる', async () => {
    const server = await open()
    await showOptions(server, '血糖')
    key('Enter')
    await settle()
    expect([rows(), box().value]).toEqual([[glucose.name], ''])
    await showOptions(server, '尿')
    key('ArrowDown')
    key('Enter')
    await settle()
    expect(rows()).toEqual([glucose.name, urineAlbumin.name])
    expect(await saved(server)).toEqual([glucose.name, urineAlbumin.name])
  })

  it('【回帰】1つ選んだ後に別の文字を打った直後の Enter で、選ぶ前に出ていた候補は入らない', async () => {
    const server = await open()
    await showOptions(server, '血糖')
    key('Enter')
    await settle()
    type('尿')
    key('Enter')
    await requested(server, '尿')
    key('Enter')
    await settle()
    expect(rows()).toEqual([glucose.name])
  })
})

describe('#1484 受入条件2（順番を変えても成り立つ）', () => {
  it.each([1484, 1475, 20261230])('【Pending】打つ・候補が届く・Enter・↓・候補を押す、をどの順で行っても、入る検査は、そのときの文字で探したものだけ（乱数の種 %i）', async (seed) => {
    const server = await open()
    let state = seed
    const random = (n: number) => {
      state = (Math.imul(state, 1103515245) + 12345) >>> 0
      return (state >>> 16) % n
    }
    const words = ['血糖', '尿', '随時血糖', '尿中']
    const ops: string[] = []
    let added = 0
    let pickedWhileWaiting = 0
    /** 候補が最後に届いた文字（選ぶと候補が消えるので null に戻す）。 */
    let answeredFor: string | null = null
    const typeAny = async () => {
      const q = words[random(words.length)]
      ops.push(`打つ:${q}`)
      type(q)
      await settle()
    }
    const answer = async () => {
      const typed = box().value
      if (typed === '' || (server.waiting().length === 0 && server.searches.at(-1)?.q === typed)) return
      ops.push(`届く:${typed}`)
      await (await requested(server, typed)).answer()
      answeredFor = typed
    }
    const pickAny = async () => {
      const typed = box().value
      const before = rows().length
      const { by, pick } = picks[random(picks.length)]
      ops.push(by)
      if (typed !== '' && answeredFor !== null && answeredFor !== typed) pickedWhileWaiting++
      pick()
      await settle()
      const after = rows()
      if (after.length === before) return
      added++
      answeredFor = null
      expect(matches(typed).map((t) => t.name), `種 ${seed}、操作 ${ops.join(' → ')}：「${typed}」と打ってあるのに ${after.at(-1)} が入った`).toContain(after.at(-1))
      // 同じ検査を続けて足したときの扱いに左右されないよう、入った行はその都度消す
      fireEvent.click(screen.getByRole('button', { name: '行を消す' }))
      await settle()
    }
    // 1回ごとに、打つ・（届く）・打ち直す・選ぶ・（届く）・選ぶ。何をするか、届くか、何度選ぶかを乱数で決める
    for (let round = 0; round < 10; round++) {
      await typeAny()
      if (random(4) > 0) await answer()
      await typeAny()
      for (let n = random(3); n > 0; n--) await pickAny()
      if (random(2) === 0) await answer()
      for (let n = 1 + random(2); n > 0; n--) await pickAny()
    }
    // 名乗った場面を1回以上通ったこと（通らずに成り立ったことにしない）
    expect([added > 0, pickedWhileWaiting > 0], `種 ${seed}：入った回数 ${added}、打ち直した後の候補を待つ間に選ぼうとした回数 ${pickedWhileWaiting}`).toEqual([true, true])
  })
})
