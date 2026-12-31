// #1492 の実装の試験（書き手は開発担当）：継続管理の作業の窓4つ（引き継ぐ・誤記の印・作業を閉じる・作業を取り消す）と、連絡の記録の書式の、受入テストにないところ。
// 連絡の書式で書いたものが知らせなしに消えないことの試験は、patients/background/recordWait.acceptance.test.tsx（受入テスト）。
// 架空の患者・職員だけを使う。
import { act, configure, fireEvent, screen, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { doctor, jst, problem, reply, show, type Json, type Server } from '../questionnaires/testkit.test'
import { before, careTaskPatient, change, click, clinicNurse, openContactForm, serveClinic, settle } from '../shell/unsavedKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const dialog = () => screen.getByRole('dialog')
const contact = () => screen.getByRole('group', { name: /への連絡を記録する$/ })
const memo = (scope: HTMLElement) => within(scope).getByRole<HTMLTextAreaElement>('textbox')
/** 知らせ（注意は status、誤りは alert）。 */
const alerts = () => [...screen.queryAllByRole('alert'), ...screen.queryAllByRole('status')].map((e) => e.textContent).join()
const attempt = { attemptId: 'a-1', attemptedAt: jst('09:30'), method: 'phone', result: 'not_reached', note: null, recordedAt: jst('09:31'), recordedBy: doctor, retraction: null }

/** 作業を、連絡が1件ある・結果がないまま条件から外れた形にして開く。over は、読むたびに答えに重ねる。 */
async function open(over: () => Json = () => ({})): Promise<Server> {
  const { server } = serveClinic()
  before(server, (c) =>
    c.path === '/api/care/staff-candidates' ? reply({ items: [{ staffId: clinicNurse.userId, displayName: '架空 看子', roles: ['nurse'], isCurrentUser: true }] }) : undefined,
  )
  const rest = server.first
  server.first = (c) =>
    c.method === 'GET' && c.path === '/api/care/tasks/t-3'
      ? Promise.resolve(rest(c)!).then(async (r) => reply({ ...((await r.json()) as Json), matchState: 'no_longer_matching', labReasonsResolved: false, contacts: [attempt], ...over() }))
      : rest(c)
  show(clinicNurse)
  await openContactForm()
  await settle()
  return server
}
/** 次の書き込みの応答を止める。 */
function hold(server: Server, path: string) {
  let resolve: (r: Response) => void = () => undefined
  const promise = new Promise<Response>((r) => {
    resolve = r
  })
  let used = false
  before(server, (c) => {
    if (used || c.method !== 'POST' || c.path !== `/api/care/tasks/t-3/${path}`) return undefined
    used = true
    return promise
  })
  return async (r: Response) => {
    await act(async () => resolve(r))
    await settle()
  }
}

type Window = { open: () => void; fill: () => void; run: string; path: string }
const windows: Record<string, Window> = {
  担当を決める: {
    open: () => click('担当を決める'),
    fill: () => {
      fireEvent.click(within(dialog()).getByRole('radio'))
      change(memo(dialog()), '架空のメモ')
    },
    run: '割り当てる',
    path: 'assignment',
  },
  誤記の印: {
    open: () => click(/^誤記の印を付ける/),
    fill: () => change(memo(dialog()), '架空の理由'),
    run: '誤記の印を付ける',
    path: 'contacts/a-1/retraction',
  },
  作業を閉じる: {
    open: () => click('作業を閉じる'),
    fill: () => {
      fireEvent.click(within(dialog()).getByRole('radio', { name: /^その他/ }))
      change(memo(dialog()), '架空のメモ')
    },
    run: '作業を閉じる',
    path: 'close',
  },
  作業を取り消す: {
    open: () => click('作業を取り消す'),
    fill: () => {
      fireEvent.click(within(dialog()).getByRole('radio', { name: /^その他/ }))
      change(memo(dialog()), '架空のメモ')
    },
    run: '作業を取り消す',
    path: 'cancel',
  },
}

describe('#1492 受入条件3（HZ-110・UI-5-10）：継続管理の窓で、送って応答を待つ間は、選びもメモも変えられず、閉じられない', () => {
  it.each(Object.keys(windows))('%s：断られたら、入れたものが残り、また書ける', async (name) => {
    const w = windows[name]!
    const server = await open()
    w.open()
    await settle()
    w.fill()
    const written = memo(dialog()).value
    const enabled = within(dialog()).queryAllByRole<HTMLInputElement>('radio').filter((r) => !r.disabled).length
    const release = hold(server, w.path)
    click(w.run, dialog())
    await settle()
    expect(memo(dialog()).readOnly).toBe(true)
    expect(within(dialog()).queryAllByRole<HTMLInputElement>('radio').filter((r) => !r.disabled)).toEqual([])
    // 閉じる・戻す・文例など、押せるものを残さない
    expect(within(dialog()).getAllByRole<HTMLButtonElement>('button').filter((b) => !b.disabled).map((b) => b.textContent)).toEqual([])
    fireEvent.keyDown(dialog(), { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeNull()
    await release(problem(500, 'internal-error'))
    expect(memo(dialog())).toMatchObject({ readOnly: false, value: written })
    expect(within(dialog()).queryAllByRole<HTMLInputElement>('radio').filter((r) => !r.disabled)).toHaveLength(enabled)
  })

  it.each([
    ['担当を決める', 'already-assignee', 'いま送ったメモは記録していません。'],
    ['誤記の印', 'already-retracted', 'いま送った理由は記録していません。'],
  ])('%s：ほかの職員が先に済ませていて窓が閉じたら（409 %s）、「%s」を知らせに足す', async (name, type, says) => {
    const w = windows[name]!
    const server = await open()
    w.open()
    await settle()
    w.fill()
    const release = hold(server, w.path)
    click(w.run, dialog())
    await release(problem(409, type))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(alerts()).toContain(says)
  })

  it('誤記の印：理由を直して送り直したら断られた（409 client-request-id-reused）。案内のとおりにもう一度押すと、新しい番号で送り、窓が終わる', async () => {
    const server = await open()
    const w = windows.誤記の印!
    w.open()
    await settle()
    w.fill()
    const lostReply = hold(server, w.path)
    click(w.run, dialog())
    await lostReply(problem(500, 'internal-error'))
    change(memo(dialog()), '架空の直した理由')
    const reused = hold(server, w.path)
    click(w.run, dialog())
    await reused(problem(409, 'client-request-id-reused'))
    expect(within(dialog()).getByText(/もう一度［誤記の印を付ける］を押してください。$/)).toBeTruthy()
    expect(memo(dialog()).value).toBe('架空の直した理由')
    // 印は1回目の理由で付いている（本物のサーバーは、番号が新しければこう答える）
    const retracted = hold(server, w.path)
    click(w.run, dialog())
    await retracted(problem(409, 'already-retracted'))
    const ids = server.calls.filter((c) => c.method === 'POST' && c.path.endsWith('/retraction')).map((c) => c.body.clientRequestId)
    expect(ids).toHaveLength(3)
    expect(ids[1]).toBe(ids[0])
    expect(ids[2]).not.toBe(ids[0])
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(alerts()).toContain('すでに誤記の印が付いています')
    expect(alerts()).toContain('いま送った理由は記録していません。')
  })

  it('担当を決める：メモを入れていなければ、メモのことは書かない', async () => {
    const server = await open()
    click('担当を決める')
    await settle()
    fireEvent.click(within(dialog()).getByRole('radio'))
    const release = hold(server, 'assignment')
    click('割り当てる', dialog())
    await release(problem(409, 'already-assignee'))
    expect(alerts()).toContain('すでにこの作業の担当です')
    expect(alerts()).not.toContain('メモ')
  })
})

describe('#1492 受入条件1・2・3（HZ-110）：連絡の記録の書式', () => {
  const fill = () => {
    fireEvent.click(within(contact()).getByRole('radio', { name: 'つながった' }))
    change(within(contact()).getByRole('textbox', { name: /^メモ/ }), '架空の来院の約束')
  }

  it('待つ間は、欄が全部止まり、わけを書く。日付の欄を離れても、書き方をそろえて変えない', async () => {
    const server = await open()
    fill()
    const date = within(contact()).getByRole<HTMLInputElement>('textbox', { name: /^試みた日/ })
    change(date, '20261216')
    const release = hold(server, 'contacts')
    click('記録する', contact())
    await settle()
    expect(within(contact()).getAllByRole<HTMLInputElement>('textbox').map((b) => b.readOnly)).toEqual([true, true, true])
    expect(within(contact()).getAllByRole<HTMLInputElement>('radio').filter((r) => !r.disabled)).toEqual([])
    expect(within(contact()).getByText('終わるまで書き換えられません。')).toBeTruthy()
    fireEvent.blur(date)
    expect(date.value).toBe('20261216')
    await release(problem(500, 'internal-error'))
    expect(within(contact()).getAllByRole<HTMLInputElement>('textbox').map((b) => b.readOnly)).toEqual([false, false, false])
    expect(within(contact()).queryByText('終わるまで書き換えられません。')).toBeNull()
  })

  it('409 client-request-id-reused：入力を残し、記録を読み直し、前の分が記録されていることがあると書く。次は新しい clientRequestId で送る', async () => {
    const server = await open()
    fill()
    const release = hold(server, 'contacts')
    click('記録する', contact())
    const reads = () => server.calls.filter((c) => c.method === 'GET' && c.path === '/api/care/tasks/t-3').length
    const before409 = reads()
    await release(problem(409, 'client-request-id-reused'))
    expect(reads()).toBe(before409 + 1)
    expect(alerts()).toContain('前に送った内容と違うため、記録しませんでした。前に送った分は記録されていることがあります。読み直した連絡の記録と内容を確かめて、もう一度［記録する］を押してください。')
    expect(within(contact()).getByRole<HTMLTextAreaElement>('textbox', { name: /^メモ/ }).value).toBe('架空の来院の約束')
    click('記録する', contact())
    await settle()
    const ids = server.calls.filter((c) => c.method === 'POST' && c.path === '/api/care/tasks/t-3/contacts').map((c) => c.body.clientRequestId)
    expect(ids).toHaveLength(2)
    expect(ids[1]).not.toBe(ids[0])
  })

  it.each([
    ['断られた（409 task-closed）', () => problem(409, 'task-closed'), '書いていた連絡は、記録していません。'],
    ['分からないまま（500 の後、ほかの操作で気づいた）', () => problem(500, 'internal-error'), '書いていた連絡を記録できたかどうかは、分かっていません。下の連絡の記録で確かめてください。'],
  ])('作業が閉じられて書式がなくなった（%s）：だれへの・何を書いていたかを見せ、記録したかどうかを言い切りすぎない。閉じると見出しへ戻る', async (_what, answer, says) => {
    let closed = false
    const server = await open(() => (closed ? { status: 'done', outcome: 'other', closedAt: jst('10:12'), closedBy: doctor, closeNote: null } : {}))
    fill()
    const release = hold(server, 'contacts')
    const send = within(contact()).getByRole('button', { name: '記録する' })
    send.focus()
    fireEvent.click(send)
    await settle()
    closed = true
    await release(answer())
    if (screen.queryByRole('group', { name: /への連絡を記録する$/ }) !== null) {
      before(server, (c) => (c.method === 'POST' && c.path.endsWith('/assignment') ? problem(409, 'version-conflict') : undefined))
      click('自分に割り当てる')
      await settle()
    }
    expect(screen.queryByRole('group', { name: /への連絡を記録する$/ })).toBeNull()
    const note = alerts()
    expect(note).toContain(`${careTaskPatient.name}さんへの連絡を書いている間に、この作業が閉じられました。${says}`)
    expect(note).toMatch(/書いていた内容：2026\/12\/17 10:12　電話・つながった　メモ：架空の来院の約束/)
    expect(document.activeElement).not.toBe(document.body)
    click('この知らせを閉じる')
    expect(document.body.textContent).not.toContain('架空の来院の約束')
    expect(document.activeElement?.tagName).toBe('H1')
  })

  it('何も入れていなければ、作業が閉じられても、書いていた連絡の知らせは出さない', async () => {
    let closed = false
    const server = await open(() => (closed ? { status: 'done', outcome: 'other', closedAt: jst('10:12'), closedBy: doctor, closeNote: null } : {}))
    closed = true
    before(server, (c) => (c.method === 'POST' && c.path.endsWith('/assignment') ? problem(409, 'task-closed') : undefined))
    click('自分に割り当てる')
    await settle()
    expect(screen.queryByRole('group', { name: /への連絡を記録する$/ })).toBeNull()
    expect(document.body.textContent).not.toContain('連絡を書いている間に')
  })
})
