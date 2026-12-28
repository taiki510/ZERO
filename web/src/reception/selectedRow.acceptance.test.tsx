// #1363（リスクA）の実装前の受入テスト：受付一覧は、画面の側から行を選ばない。選ばれた形で出るのは、職員が選んだ受付と、職員が開いていた受付だけ。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1363 の受入条件と【画面の設計】（2節の表、3節の 7・8・9・10）。
// 受付の一覧は4行：1行目 P1 架空 春子（E1 09:55）、2行目 P2 架空 栄子（E2 10:20。P1 と同じ姓・同じ性別）、3行目 P1 の同じ日の再受付（E3 14:00）、4行目 P3（E4 10:40）。
// 実際のブラウザの再読み込みと、画面の大きさごとの見え方は web/e2e/leave-site.e2e.ts。
// 業務の画面の名前と操作だけを使い、枠の中の作り（状態の持ち方・部品の口）には触れない（PR #1349 などで枠の周りが変わっても崩れないように）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import App from '../App'
import { hanako, held, loginForm, logInAs, serveSessions, workspaceOf } from '../auth/userSwitchKit.test'
import type { Session } from '../auth/session'
import { mulberry32 } from '../questionnaires/itemsKit.test'
import { asClerk, asDoctor, asNurse, callsTo, doctor, holder, jst, nav, people, questionnaire, reply, serve, show, visits, type EncounterKey, type Json, type Server } from '../questionnaires/testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const nothingChosen = '受付を選んでいません。一覧の行を選んでください。'
const chosenIsGone = '選んだ受付は一覧にありません。一覧の行を選んでください。'

// ---- 職員（帯の青いボタンが職種で違うので、3つの職種で確かめる） ----

const withMore = (who: Session, ...more: string[]) => ({ ...who, permissions: [...who.permissions, ...more] }) as Session
const nurse = withMore(asNurse, 'preinterview.record', 'preinterview.record.view', 'preinterview.record.height_weight', 'preinterview.record.height_weight.view', 'billing.operate.view')
const physician = withMore(asDoctor, 'billing.operate.view')
const clerk = withMore(asClerk, 'billing.operate', 'billing.operate.view', 'prescription.print', 'prescription.print.view', 'patient.register')

// ---- 偽のサーバーに足すもの ----

const before = (server: Server, answer: Server['first']) => {
  const rest = server.first
  server.first = (c) => answer(c) ?? rest(c)
}
/** 一覧の応答から、受付を1つ外す（別の日に移した・開いている間に消えた）。 */
const without = (server: Server, gone: EncounterKey) => {
  before(server, (c) => {
    if (c.method !== 'GET' || c.path !== '/api/encounters') return undefined
    return Promise.resolve(server.answer(c)!).then(async (r) => {
      const list = (await r.json()) as { items: Json[] }
      return reply({ ...list, items: list.items.filter((i) => i.encounterId !== gone) })
    })
  })
}
/** 予約の一覧（appointments.md 7.1）に、来院済みの予約を1件置く。行から［受付一覧で見る］が押せる。 */
const withAppointment = (server: Server, e: EncounterKey) =>
  before(server, (c) =>
    c.method === 'GET' && c.path === '/api/appointments'
      ? reply({
          serverToday: '2026-12-17', serverNow: jst('15:00'), date: '2026-12-17', overdueCount: 0, mismatchCount: 0,
          items: [{
            ...people[visits[e].patientId], appointmentId: 'a-1', hasSameKana: false, hasActiveIdentityLink: false, serviceDate: '2026-12-17', startTime: '10:30', durationMinutes: 15,
            department: { id: 'dep-1', code: '01', name: '糖尿病内科' }, attendingPhysician: doctor, kind: 'consultation', status: 'arrived', overdue: false, encounterId: e, cancelReasonKind: null,
            hasMemo: false, lastSequence: 1, encounterMismatch: false, mismatchEncounterId: null,
          }],
        })
      : undefined)

// ---- 受付一覧で見えるもの ----

const title = () => screen.queryByRole('heading', { name: '受付一覧' })
const rowOf = (e: EncounterKey) => screen.findByRole('row', { name: new RegExp(visits[e].time) })
const chosenRows = () => screen.queryAllByRole('row', { selected: true })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const bandText = () => (band().textContent ?? '').replace(/\s+/g, ' ')
const listed = async () => {
  await waitFor(() => expect(title(), '受付一覧に移っていない').not.toBeNull())
  await rowOf('e-1')
  // 読み終えた後のフォーカスの移し方（描画の後の効果）まで待つ
  await act(async () => new Promise((r) => setTimeout(r, 20)))
}

/** どの行も選ばれていない：「選択中」が0件、帯は文だけでボタンがない。 */
function expectNoRow(sentence: string, where: string): void {
  expect(chosenRows().map((r) => r.textContent), `${where}：職員が選んでいない行が選ばれている`).toEqual([])
  expect(screen.queryAllByText('選択中'), `${where}：「選択中」が出ている`).toHaveLength(0)
  expect(bandText(), `${where}：帯の文`).toContain(sentence)
  expect(within(band()).queryAllByRole('button').map((b) => b.textContent), `${where}：選んでいないのに、帯に操作のボタンがある`).toEqual([])
  for (const { number } of Object.values(visits)) expect(bandText(), `${where}：選んでいないのに、帯に患者が出ている`).not.toContain(number)
}
/** フォーカスは一覧の区画（tabindex="-1"）。行でも、ページの全体（body）でも、ボタンでもない。 */
async function expectFocusOnList(where: string): Promise<HTMLElement> {
  const first = await rowOf('e-1')
  const focused = document.activeElement as HTMLElement
  expect(focused, `${where}：フォーカスが body に落ちている`).not.toBe(document.body)
  expect(focused.contains(first) && focused !== first, `${where}：フォーカスが一覧の区画にない（<${focused.tagName.toLowerCase()}>「${(focused.textContent ?? '').slice(0, 30)}」）`).toBe(true)
  expect(focused.getAttribute('tabindex'), `${where}：区画の tabindex`).toBe('-1')
  return focused
}
/** その受付だけが選ばれ、帯の患者と時刻もその受付で、フォーカスがその行にある。 */
async function expectRow(e: EncounterKey, where: string): Promise<void> {
  const row = await rowOf(e)
  await waitFor(() => expect(chosenRows(), `${where}：開いていた受付が選ばれていない`).toEqual([row]))
  expect(bandText(), `${where}：帯の患者`).toContain(visits[e].number)
  expect(bandText(), `${where}：帯の受付時刻（同じ患者の別の受付と見分ける）`).toContain(`${visits[e].time} 受付`)
  await waitFor(() => expect(document.activeElement, `${where}：フォーカスが選んだ行にない`).toBe(row))
}

// ---- 操作 ----

type Action = '予診を開く' | '診察画面を開く' | '会計連携を開く' | '問診を開く' | '処方箋を印刷する' | '患者を開く'
const goByNav = (name: string | RegExp) => fireEvent.click(nav().getByRole('button', { name }))
async function openRow(e: EncounterKey, action: Action): Promise<void> {
  fireEvent.click(await rowOf(e))
  fireEvent.click(within(band()).getByRole('button', { name: action }))
  await waitFor(() => expect(title(), `${action}で受付一覧から移っていない`).toBeNull())
  await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(visits[e].number))
}
type Way = '左の列' | '［受付一覧に戻る］'
async function back(way: Way): Promise<void> {
  if (way === '左の列') goByNav('受付一覧')
  else fireEvent.click((await screen.findAllByRole('button', { name: '受付一覧に戻る' }))[0]!)
  await listed()
}
/** 予約一覧の［受付一覧で見る］で、受付一覧を開く。 */
async function showFromAppointments(): Promise<void> {
  goByNav('予約一覧')
  const buttons = await screen.findAllByRole('button', { name: '受付一覧で見る' }).catch(async () => {
    fireEvent.click(await screen.findByRole('row', { name: /10:30/ }))
    return screen.findAllByRole('button', { name: '受付一覧で見る' })
  })
  fireEvent.click(buttons[0]!)
  await listed()
}

describe('#1363 受入条件3（3節の7）：開き直した受付一覧では、行も操作も選ばれていない', () => {
  it.each([['看護師', nurse], ['医師', physician], ['医事職員', clerk]] as const)(
    '%s：選んだ行が0件、帯にボタンがなく、フォーカスは一覧の区画。Enter を押しても患者は開かず、↓で先頭の行に入って初めて選ばれる',
    async (_, who) => {
      const server = serve({})
      show(who)
      await listed()
      expectNoRow(nothingChosen, '開いた直後')
      const area = await expectFocusOnList('開いた直後')
      // Tab で入る先は先頭の行だけ（どの行にも入れない・全部の行に止まる、のどちらでもない）
      const stops = within(area).getAllByRole('row').filter((r) => r.tabIndex === 0)
      expect(stops).toEqual([await rowOf('e-1')])

      const sent = server.calls.length
      fireEvent.keyDown(area, { key: 'Enter' })
      fireEvent.keyUp(area, { key: 'Enter' })
      await listed()
      expectNoRow(nothingChosen, 'Enter の後')
      expect(server.calls.slice(sent).map((c) => c.path), 'Enter だけで患者を開いた').toEqual([])

      fireEvent.keyDown(area, { key: 'ArrowDown' })
      await expectRow('e-1', '↓の後')
    },
  )

  it('2行目の患者（1行目と同じ姓・同じ性別）を開いていた業務画面が消えて、開き直した後も、どちらの行も選ばれていない', async () => {
    serve({ 'e-2': questionnaire('q-2') })
    show(nurse)
    await listed()
    await openRow('e-2', '予診を開く')
    cleanup()
    show(nurse)
    await listed()
    expectNoRow(nothingChosen, '開き直した後')
    await expectFocusOnList('開き直した後')
  })

  it('失効した後に、同じ人が同じ画面でログインし直しても、前に開いていた受付も先頭の行も選ばれていない', async () => {
    const auth = serveSessions(held(hanako))
    render(<App />)
    await workspaceOf(hanako)
    await listed()
    expectNoRow(nothingChosen, 'ログインの直後')
    await openRow('e-2', '問診を開く')
    auth.held = null
    goByNav('受付一覧')
    await loginForm()
    await logInAs(auth, held(hanako))
    await workspaceOf(hanako)
    await listed()
    expectNoRow(nothingChosen, 'ログインし直した後')
    await expectFocusOnList('ログインし直した後')
  })

  it('読み込みの間に職員がフォーカスを動かしていたら、読み終えても奪わない。行も選ばない', async () => {
    const server = serve({})
    const list = holder()
    before(server, (c) => (c.path === '/api/encounters' ? list.hold(c) : undefined))
    show(nurse)
    await waitFor(() => expect(list.pending).toHaveLength(1))
    const elsewhere = nav().getByRole('button', { name: '予約一覧' })
    elsewhere.focus()
    await list.deliver(0, (c) => server.answer(c) as Response)
    await listed()
    expect(document.activeElement).toBe(elsewhere)
    expectNoRow(nothingChosen, '読み終えた後')
  })
})

describe('#1363 受入条件3（3節の8）：患者の画面から一覧へ戻ると、開いていた受付だけが選ばれている', () => {
  const cases: [string, Session, EncounterKey, Action, Way][] = [
    ['看護師', nurse, 'e-2', '予診を開く', '左の列'],
    ['看護師', nurse, 'e-2', '予診を開く', '［受付一覧に戻る］'],
    ['医師', physician, 'e-2', '診察画面を開く', '左の列'],
    ['医師', physician, 'e-2', '診察画面を開く', '［受付一覧に戻る］'],
    ['医事職員', clerk, 'e-2', '会計連携を開く', '左の列'],
    ['医事職員', clerk, 'e-2', '会計連携を開く', '［受付一覧に戻る］'],
    ['医事職員', clerk, 'e-2', '問診を開く', '左の列'],
    ['医事職員', clerk, 'e-2', '問診を開く', '［受付一覧に戻る］'],
    ['医事職員', clerk, 'e-2', '処方箋を印刷する', '左の列'],
    ['医事職員', clerk, 'e-2', '処方箋を印刷する', '［受付一覧に戻る］'],
    ['医事職員', clerk, 'e-2', '患者を開く', '左の列'],
    // 同じ患者の、本日の2つ目の受付（患者だけで照らすと、1つ目の E1 が選ばれる）
    ['看護師・同じ患者の2つ目の受付', nurse, 'e-3', '予診を開く', '左の列'],
    ['医師・同じ患者の2つ目の受付', physician, 'e-3', '診察画面を開く', '［受付一覧に戻る］'],
  ]
  it.each(cases)('%s：受付 %3$s を［%4$s］で開き、%5$sから戻る', async (_, who, e, action, way) => {
    serve({ 'e-2': questionnaire('q-2') })
    show(who)
    await listed()
    await openRow(e, action)
    await back(way)
    await expectRow(e, `${action}から${way}で戻った後`)
  })

  it('先に別の受付で［受付一覧で見る］を使っていても、その受付ではなく、後に開いた受付が選ばれる', async () => {
    const server = serve({})
    withAppointment(server, 'e-4')
    show(clerk)
    await listed()
    await showFromAppointments()
    await expectRow('e-4', '［受付一覧で見る］の後')
    await openRow('e-2', '会計連携を開く')
    await back('左の列')
    await expectRow('e-2', '後に開いた受付から戻った後')
  })

  it('受付から開いた後に、受付を通らずに別の患者を開いたら、前の受付は選ばれない（先頭の行も選ばれない）', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    server.suspectedSame = true
    withAppointment(server, 'e-4')
    show(clerk)
    await listed()
    await showFromAppointments()
    await openRow('e-3', '問診を開く')
    // 帯2の「同一人物の疑い」から、別の患者（P2）を直に開く。どの受付かは分からない
    fireEvent.click(within(screen.getByRole('region', { name: '開いている患者' })).getByRole('button', { name: '患者ID 0000104' }))
    await waitFor(() => expect(callsTo(server, 'GET', /^\/api\/patients\/p-2$/).length).toBeGreaterThan(0))
    await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('架空　栄子'))
    await back('左の列')
    expectNoRow(nothingChosen, '別の患者を直に開いた後')
    await expectFocusOnList('別の患者を直に開いた後')
  })

  it('患者を閉じた後（新しい患者の登録を開いた後）は、前に開いていた受付は選ばれない', async () => {
    serve({ 'e-2': questionnaire('q-2') })
    show(clerk)
    await listed()
    await openRow('e-2', '問診を開く')
    goByNav('新しい患者を登録する')
    await waitFor(() => expect(screen.queryByRole('heading', { name: /^問診/ })).toBeNull())
    await back('左の列')
    expectNoRow(nothingChosen, '患者を閉じた後')
  })
})

describe('#1363 受入条件3（3節の9）：選んだ受付が一覧にないときに、代わりに先頭の行を選ばない', () => {
  it('開いていた受付が、戻ったときの一覧にない：何も選ばず、一覧にないことを帯に書き、フォーカスは一覧の区画', async () => {
    const server = serve({})
    show(nurse)
    await listed()
    await openRow('e-2', '予診を開く')
    without(server, 'e-2')
    await back('左の列')
    expect(screen.queryByRole('row', { name: new RegExp(visits['e-2'].time) })).toBeNull()
    expectNoRow(chosenIsGone, '開いていた受付が消えた後')
    await expectFocusOnList('開いていた受付が消えた後')
  })

  it('［一覧を読み直す］で選んだ受付が消えた：何も選ばず、一覧にないことを帯に書き、フォーカスは押したボタンに残る。別の行を選べば元に戻る', async () => {
    const server = serve({})
    show(nurse)
    await listed()
    fireEvent.click(await rowOf('e-2'))
    await waitFor(() => expect(bandText()).toContain(visits['e-2'].number))
    without(server, 'e-2')
    const reload = screen.getByRole('button', { name: '一覧を読み直す' })
    reload.focus()
    fireEvent.click(reload)
    await waitFor(() => expect(screen.queryByRole('row', { name: new RegExp(visits['e-2'].time) })).toBeNull())
    await listed()
    expectNoRow(chosenIsGone, '読み直した後')
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '一覧を読み直す' }))

    const other = await rowOf('e-4')
    other.focus()
    fireEvent.click(other)
    await expectRow('e-4', '別の行を選んだ後')
    expect(bandText()).not.toContain(chosenIsGone)
  })

  it('選んだ受付が残っている読み直しでは、選んだ行のまま', async () => {
    serve({})
    show(nurse)
    await listed()
    fireEvent.click(await rowOf('e-2'))
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await listed()
    expect(chosenRows()).toEqual([await rowOf('e-2')])
  })
})

describe('#1363 受入条件3・4（3節の10）：直前の患者・受付・入力を、保存領域・URL・履歴に残さない', () => {
  it('受付を開いて入力し、一覧へ戻った後も、入力の途中も、患者・受付・入力がどこにもない', async () => {
    const pushed = vi.spyOn(history, 'pushState')
    const replaced = vi.spyOn(history, 'replaceState')
    const typed = '架空の書きかけ'
    const secrets = ['栄子', 'エイコ', '0000104', '1971', 'p-2', 'e-2', 'q-2', typed]
    const check = (where: string) => {
      const places: Record<string, string> = {
        URL: decodeURIComponent(location.href), 履歴: JSON.stringify(history.state) ?? '', 履歴の書き込み: JSON.stringify([...pushed.mock.calls, ...replaced.mock.calls]),
        localStorage: JSON.stringify(Object.entries(localStorage)), sessionStorage: JSON.stringify(Object.entries(sessionStorage)), cookie: document.cookie,
      }
      for (const [place, text] of Object.entries(places)) for (const s of secrets) expect(text.includes(s), `${where}：${place} に「${s}」が残っている`).toBe(false)
    }
    try {
      serve({ 'e-2': questionnaire('q-2') })
      show(clerk)
      await listed()
      await openRow('e-2', '問診を開く')
      const chief = await screen.findByRole<HTMLInputElement>('textbox', { name: '主訴' })
      fireEvent.change(chief, { target: { value: typed } })
      check('入力の途中')
      goByNav('受付一覧')
      fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
      await listed()
      await expectRow('e-2', '戻った後')
      check('一覧へ戻った後')
    } finally {
      pushed.mockRestore()
      replaced.mockRestore()
    }
  })
})

describe('#1363：どの順番で操作しても、選ばれているのは、職員が選んだ受付か開いていた受付だけ（乱数の種を固定）', () => {
  it.each([1363, 90210, 20261228])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)]!
    const server = serve({ 'e-1': questionnaire('q-1'), 'e-2': questionnaire('q-2') })
    server.suspectedSame = true
    withAppointment(server, 'e-4')
    show(clerk)
    await listed()
    let expected: EncounterKey | null = null
    const done = new Map<string, number>()
    const log: string[] = []
    const steps: Record<string, () => Promise<void>> = {
      開いて戻る: async () => {
        const e = pick(['e-1', 'e-2', 'e-3', 'e-4'] as const)
        const action = pick(['会計連携を開く', '問診を開く', '処方箋を印刷する'] as const)
        log.push(`${e} ${action}`)
        await openRow(e, action)
        await back(pick(['左の列', '［受付一覧に戻る］'] as const))
        expected = e
      },
      '別の患者を直に開いて戻る': async () => {
        await openRow('e-1', '問診を開く')
        fireEvent.click(within(screen.getByRole('region', { name: '開いている患者' })).getByRole('button', { name: '患者ID 0000104' }))
        await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('架空　栄子'))
        await back('左の列')
        expected = null
      },
      受付一覧で見る: async () => {
        await showFromAppointments()
        expected = 'e-4'
      },
      開き直す: async () => {
        cleanup()
        show(clerk)
        await listed()
        expected = null
      },
      読み直す: async () => {
        fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
        await listed()
      },
    }
    const names = Object.keys(steps)
    // どの操作も1回は通るように、全部を並べ替えたものの後に、選んだものを足す
    const order = [...names].sort(() => random() - 0.5).concat(Array.from({ length: 5 }, () => pick(names)))
    for (const name of order) {
      log.push(name)
      await steps[name]!()
      done.set(name, (done.get(name) ?? 0) + 1)
      const rows = chosenRows()
      const want: HTMLElement[] = expected === null ? [] : [await rowOf(expected)]
      expect(rows, `種 ${seed}：${log.join(' → ')}`).toEqual(want)
      if (expected === null) expect(within(band()).queryAllByRole('button'), `種 ${seed}：${log.join(' → ')}`).toHaveLength(0)
      else expect(bandText(), `種 ${seed}：${log.join(' → ')}`).toContain(`${visits[expected as EncounterKey].time} 受付`)
    }
    expect([...done.keys()].sort()).toEqual([...names].sort())
  })
})
