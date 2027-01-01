// 記録の下書きの一覧（RD1・RD2）と左の列の件数（docs/specs/unfinalized-records.md 12.2〜12.5・12.10。#1599、REQ-325）。
// 業務画面ごと（<App />）、状態を持つ偽のサーバーで確かめる。架空の患者・職員だけを使う。列の重なりと行の数は、通し試験 web/e2e/unfinalized-records.e2e.ts。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { AllDraftsScreen } from './AllDraftsScreen'
import { adminOnly, draft, draftsNav, FIX_ROW, go, held, json, main, nav, NEW_ROW, notices, now, nutritionistOnly, openButton, openDrafts, openRow, patients, press, problem, reauthenticate, rows, selectedRows, Server, session, settle, start, text, twoDrafts, type Json } from './draftsTestkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
beforeEach(() => {
  vi.setSystemTime(new Date(now))
  Element.prototype.scrollIntoView = () => undefined
})
afterEach(() => {
  cleanup()
  resetBoundUser()
  vi.unstubAllGlobals()
  vi.useRealTimers()
  Reflect.deleteProperty(Element.prototype, 'scrollIntoView')
})

const NOT_LISTED = 'ここに出ないもの：まだ書き始めていない記録、保存できていない入力、処方・文書などの下書き。'
const EMPTY = '確定していない記録の下書きはありません。'
const COUNT = '/api/unfinalized-records/count'
const LIST = '/api/unfinalized-records'
const ALL = '/api/admin/unfinalized-records'
const title = (name: string) => screen.findByRole('heading', { name })

const author = (over: Json = {}) => ({ staffId: 's-1', displayName: '架空 次郎', userId: 'dr-jiro', usageStatus: 'active', ...over })
const allRow = (over: Json = {}) => ({
  recordId: 'r-1', recordType: 'physician_soap', versionNumber: 1, clinicalAt: '2026-12-03T01:20:00Z', lastDraftedAt: '2026-12-03T02:00:00Z', serviceDate: '2026-12-03',
  author: author(), authorCanFinalize: true, patientNumber: '12340', patient: null, ...over,
})
const allOf = (items: Json[], over: Json = {}) => json({ patientIdentityWithheld: true, items, total: items.length, truncated: false, ...over })
const headers = () => within(main()).getAllByRole('columnheader').map((h) => h.textContent)

describe('REQ-325 RD-4・HZ-015：画面の側から行を選ばない', () => {
  const nothingPicked = () => {
    expect(selectedRows()).toEqual([])
    expect(openButton().disabled).toBe(true)
  }
  it.each([['1件', 1], ['同じ読みの2件', 2]])('%s：開いただけでは選ばず、Enter を3回続けても開かない', async (_name, n) => {
    const all = [draft({ recordId: 'r-1', encounterId: 'e-1', subjective: 'x' }), draft({ recordId: 'r-3', encounterId: 'e-3', subjective: 'y' })]
    await start(new Server(all.slice(0, n)))
    await openDrafts()
    nothingPicked()
    expect(text()).toContain('行を選んでいません。一覧の行を選んでください。')
    for (let i = 0; i < 3; i++) fireEvent.keyDown(document.activeElement!, { key: 'Enter' })
    await settle()
    expect(screen.getByRole('heading', { name: '記録の下書き' })).toBeTruthy()
    expect(screen.queryByRole('heading', { name: /^診察/ })).toBeNull()
  })

  it('読み直しで選んだ行が消えた：次の行を選ばず、選んだ記録は一覧にないと出す', async () => {
    const server = await start(new Server(twoDrafts()))
    await openDrafts()
    fireEvent.click(within(main()).getByRole('row', { name: NEW_ROW }))
    expect(selectedRows()).toHaveLength(1)
    server.finalize('r-new')
    await press('一覧を読み直す')
    expect(rows()).toHaveLength(1)
    nothingPicked()
    expect(text()).toContain('選んだ記録は一覧にありません。一覧の行を選んでください。')
  })

  it('片付けて戻った：開いた行は消え、次の行を選ばない。フォーカスは body に落ちない', async () => {
    const server = await start(new Server(twoDrafts()))
    await openDrafts()
    await openRow(FIX_ROW)
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    await press('記録の下書きに戻る')
    await title('記録の下書き')
    await settle()
    expect(server.drafts).toHaveLength(1)
    nothingPicked()
    expect(document.activeElement).not.toBe(document.body)
    for (let i = 0; i < 3; i++) fireEvent.keyDown(document.activeElement!, { key: 'Enter' })
    await settle()
    expect(screen.getByRole('heading', { name: '記録の下書き' })).toBeTruthy()
  })
})

describe('REQ-325 RD-5：0件・失敗・一部だけ・読み込み中を、別の文で出す', () => {
  const FAILED = (name: string) => `${name}を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください（下書きがないという意味ではありません）。`
  const screens: [string, string, string, Session, () => Promise<void>][] = [
    ['RD1', '記録の下書き', LIST, session(), () => go(/^記録の下書き/)],
    ['RD2', '全職員の記録の下書き', ALL, adminOnly, () => go('全職員の記録の下書き')],
  ]
  it.each(screens)('%s：0件・読み込み中・失敗・読み直しの失敗', async (_n, name, url, user, open) => {
    const server = await start(new Server([], user))
    const empty = () => (url === ALL ? allOf([]) : json({ items: [], total: 0, truncated: false }))
    const answer = held()
    server.over = (_m, u) => (u === url ? answer.reply() : undefined)
    await open()
    await title(name)
    expect(text()).toContain(`${name}を読み込んでいます…`)
    expect(main().textContent).not.toMatch(/\d件|ありません/)
    await answer.deliver(json({}, 500))
    expect(text()).toContain(FAILED(name))
    expect(main().textContent).not.toMatch(/\d件/)
    expect(text()).not.toContain(EMPTY)
    server.over = (_m, u) => (u === url ? empty() : undefined)
    await press('一覧を読み直す')
    expect(text()).toContain(EMPTY)
    expect(text()).toContain(NOT_LISTED)
    expect(main().textContent).toContain('0件')
    expect(text()).not.toContain(FAILED(name))
  })

  it('一部だけ：出している件数と全部の件数を書き、訂正の内訳は出さない（RD1・RD2）', async () => {
    const server = await start(new Server(twoDrafts()))
    const first = (await (await fetch(LIST)).json()) as { items: Json[] }
    server.over = (_m, u) => (u === LIST ? json({ items: first.items, total: 205, truncated: true }) : undefined)
    await openDrafts()
    expect(text()).toContain('診療の日時の古い 2件だけを出しています（全部で 205件）。新しい 203件は出ていません。片付けると、続きが出ます。')
    expect(main().textContent).toContain('205件')
    expect(main().textContent).not.toContain('うち訂正の下書き')
    expect(draftsNav()!.textContent).toBe('記録の下書き（205件）')
    cleanup()
    resetBoundUser()
    const admin = new Server([], adminOnly)
    admin.over = (_m, u) => (u === ALL ? allOf([allRow()], { total: 300, truncated: true }) : undefined)
    await start(admin)
    await go('全職員の記録の下書き')
    expect(text()).toContain('診療の日時の古い 1件だけを出しています（全部で 300件）。新しい 299件は出ていません。書いた人ごとの件数も、この 1件の中の数です。')
  })

  it('左の列：読み込み中は件数を出さず、失敗は「件数を読み込めません」、0件は0件と出す', async () => {
    const server = new Server([])
    const answer = held()
    server.over = (_m, u) => (u === COUNT ? answer.reply() : undefined)
    await start(server)
    expect(draftsNav()!.textContent).not.toMatch(/\d/)
    await answer.deliver(json({}, 500))
    expect(draftsNav()!.textContent).toBe('記録の下書き（件数を読み込めません）')
    server.over = () => undefined
    await go(/^患者を探す/)
    expect(draftsNav()!.textContent).toBe('記録の下書き（0件）')
  })
})

describe('REQ-325 RD-6：件数の口は、記録の下書きを使える職員の画面だけが読む', () => {
  const twoMinutes = async () => {
    for (let i = 0; i < 2; i++) {
      await act(async () => vi.advanceTimersByTime(60_000))
      await settle()
    }
  }
  const startWithClock = async (server: Server) => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'], now: new Date(now) })
    return start(server)
  }
  const others: [string, Session][] = [
    ['看護師', session({ roles: ['nurse'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.history.read', 'record.history.read.view'] })],
    ['医事職員', session({ roles: ['medical_clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.submit', 'billing.submit.view'] })],
    ['管理者だけの職員', adminOnly],
  ]
  it.each(others)('%s：一度も呼ばず、項目も出ない（60秒を2回進めても）', async (_n, user) => {
    const server = await startWithClock(new Server(twoDrafts(), user))
    await twoMinutes()
    expect(server.countOf(COUNT)).toBe(0)
    expect(server.countOf(LIST)).toBe(0)
    expect(draftsNav()).toBeNull()
  })
  it.each([['医師', session()], ['管理栄養士', nutritionistOnly]])('%s：最初と60秒ごとに呼び、件数が変わる', async (_n, user) => {
    const server = await startWithClock(new Server(twoDrafts(), user))
    const first = server.countOf(COUNT)
    expect(first).toBeGreaterThan(0)
    expect(draftsNav()!.textContent).toBe('記録の下書き（2件）')
    server.finalize('r-new')
    await twoMinutes()
    expect(server.countOf(COUNT)).toBe(first + 2)
    expect(draftsNav()!.textContent).toBe('記録の下書き（1件）')
    expect(server.countOf(LIST), '患者の情報を返す一覧は、時間では読み直さない').toBe(0)
  })
  it.each([
    ['問い直したら権限が消えていた', true],
    ['問い直しても権限が同じ', false],
  ])('途中から件数が 403 になった（%s）：次を呼ばず、項目が消える', async (_n, removed) => {
    const server = await startWithClock(new Server(twoDrafts()))
    if (removed) server.user = session({ permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view'] })
    server.over = (_m, u) => (u === COUNT ? problem(403, 'forbidden') : undefined)
    const before = server.countOf(COUNT)
    await twoMinutes()
    expect(server.countOf(COUNT)).toBe(before + 1)
    expect(draftsNav()).toBeNull()
  })
})

describe('REQ-325 RD-7・NFR-012：行と件数が残らない', () => {
  const patientValues = /架空　太郎|架空　太朗|カクウ　タロウ|0012340|0012357/
  const authorValues = /架空 次郎|dr-jiro/
  const both = session({ permissions: [...session().permissions, 'record.unfinalized.read_all'] })
  const scenes: [string, string, string, () => Promise<void>][] = [
    ['RD1', LIST, '記録の下書き', () => go(/^記録の下書き/)],
    ['RD2', ALL, '全職員の記録の下書き', () => go('全職員の記録の下書き')],
  ]
  const serve = (drafts = twoDrafts()) => {
    const server = new Server(drafts, both)
    const base = (_m: string, u: string) => (u === ALL ? allOf([allRow({ patient: patients.taro })], { patientIdentityWithheld: false }) : undefined)
    server.over = base
    return { server, base }
  }
  const expectGone = () => {
    expect(text()).not.toMatch(patientValues)
    expect(text()).not.toMatch(authorValues)
    expect(text()).not.toMatch(/下書き（\d+件）/)
  }
  const shown = () => expect(main().textContent).toMatch(patientValues)

  describe.each(scenes)('%s', (_n, url, name, open) => {
    const opened = async (props: { reloadPage?: () => void } = {}) => {
      const { server, base } = serve()
      await start(server, props)
      await open()
      await title(name)
      shown()
      return { server, base }
    }
    it('(a) 再読み込みせずにロック。同じ利用者が解いた後も、読み直すまで出ない', async () => {
      const { server } = await opened()
      await press('ロック')
      await screen.findByRole('dialog', { name: '画面ロック' })
      await settle()
      expectGone()
      const before = server.countOf(url)
      await reauthenticate(server)
      await screen.findByRole('navigation', { name: '業務の行き先' })
      await settle()
      // 解いた後は受付一覧で始まり、前の一覧は出ない（同じ患者が今日の受付にいるので、一覧の見出しと読みの数で見る）
      expect(screen.queryByRole('heading', { name })).toBeNull()
      expect(server.countOf(url)).toBe(before)
      expect(text()).not.toMatch(authorValues)
    })
    it('(b) ログアウト', async () => {
      await opened()
      await press('ログアウト')
      await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
      expectGone()
    })
    it('(c) 読み直しが 403（職種を外された）：権限の文を出し、行と件数を消す', async () => {
      const { server } = await opened()
      server.over = (_m, u) => (u === url || u === COUNT ? problem(403, 'forbidden') : undefined)
      await press('一覧を読み直す')
      expect(text()).toContain('この画面を使う権限がありません。必要なら管理者に頼んでください。')
      expect(main().textContent).not.toMatch(patientValues)
      expect(main().textContent).not.toMatch(authorValues)
      expect(main().textContent).not.toMatch(/\d+件/)
    })
    it('(d) 別のタブでロックした後に読み直す：ロック画面になる', async () => {
      const { server } = await opened()
      server.locked = true
      server.over = () => undefined
      await press('一覧を読み直す')
      await screen.findByRole('dialog', { name: '画面ロック' })
      await settle()
      expectGone()
    })
    it('(e) 読みを待つ間にロックし、後から応答が届く', async () => {
      const { server, base } = await opened()
      const answer = held()
      const late = url === ALL ? allOf([allRow({ patient: patients.taro })], { patientIdentityWithheld: false }) : json(await (await fetch(LIST)).json())
      server.over = (m, u) => (u === url ? answer.reply() : base(m, u))
      await press('一覧を読み直す')
      await answer.asked()
      await press('ロック')
      await screen.findByRole('dialog', { name: '画面ロック' })
      await answer.deliver(late)
      expectGone()
    })
    it('(f) 失効（401）：ログイン画面になる', async () => {
      const { server } = await opened()
      server.over = (_m, u) => (u === url ? problem(401, 'unauthorized') : undefined)
      await press('一覧を読み直す')
      await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
      expectGone()
    })
    it('(g) 別のタブで別の利用者がログインした後（401 session-user-mismatch）：後の利用者の画面にしない', async () => {
      const { server } = await opened()
      server.over = () => undefined
      server.switched = true
      await press('一覧を読み直す')
      await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
      expectGone()
    })
  })
})

describe('REQ-325 RD-8：開けない行は、どの操作でも開かず、理由が出る', () => {
  const physicianRow = draft({ recordId: 'r-1', encounterId: 'e-1', subjective: 'x' })
  const scenes: [string, Session, ReturnType<typeof draft>, string][] = [
    ['管理栄養士だけの職員に、医師の記録の行', nutritionistOnly, physicianRow, '開けない理由：医師の記録は、医師の職種がないと開けません。確定も破棄もできないので、管理者に伝えて、そのまま残しておいてください。'],
    ['画面が知らない種類の行', session(), { ...physicianRow, recordType: 'nursing_note' }, '開けない理由：この種類の記録を開く画面が見つかりません。ブラウザでこのページを読み込み直してください。'],
  ]
  it.each(scenes)('%s', async (_n, user, row, reason) => {
    const server = await start(new Server([row], user))
    await openDrafts()
    const line = rows()[0]!
    expect(line.querySelector('[data-mark="caution"]')?.textContent, '淡い文字でなく、注意の印で出す（ui-guidelines.md 4節）').toBe('今の職種では開けない')
    if (row.recordType === 'nursing_note') expect(line.textContent).toContain('不明な種類（nursing_note）')
    fireEvent.click(line)
    expect(main().textContent).toContain(reason)
    expect(openButton().disabled).toBe(true)
    fireEvent.click(openButton())
    fireEvent.doubleClick(line)
    fireEvent.keyDown(line, { key: 'Enter' })
    await settle()
    expect(server.calls.some((c) => c.url.startsWith('/api/patients/p-'))).toBe(false)
    expect(screen.getByRole('heading', { name: '記録の下書き' })).toBeTruthy()
  })
})

describe('REQ-325 RD-9：訂正の途中と、診療の日の食い違い（日は医療機関の地域の日付で比べる）', () => {
  it.each([
    ['医師の記録の版1', {}, null, false],
    ['版2', { versionNumber: 2 }, '今の記録は第1版のまま', false],
    ['版3', { versionNumber: 3 }, '今の記録は第2版のまま', false],
    ['追記の版1。次の日に書いても、食い違いと出さない', { recordType: 'physician_addendum', clinicalAt: '2026-12-10T01:00:00Z' }, null, false],
    ['追記の版2', { recordType: 'physician_addendum', versionNumber: 2, clinicalAt: '2026-12-10T01:00:00Z' }, '今の追記は第1版のまま', false],
    ['栄養指導の版2', { recordType: 'nutrition_guidance', versionNumber: 2 }, '今の記録は第1版のまま', false],
    ['診療の日が次の日', { clinicalAt: '2026-12-04T01:20:00Z' }, null, true],
    ['日本時間の 00:30（UTC では前の日）は同じ日', { clinicalAt: '2026-12-02T15:30:00Z' }, null, false],
    ['日本時間の 23:30 は同じ日', { clinicalAt: '2026-12-03T14:30:00Z' }, null, false],
    ['次の日の 00:30（UTC では同じ日）は違う日', { clinicalAt: '2026-12-03T15:30:00Z' }, null, true],
  ] as const)('%s', async (_n, over, still, otherDay) => {
    await start(new Server([draft({ recordId: 'r-1', encounterId: 'e-1', subjective: 'x', ...over })]))
    await openDrafts()
    const line = rows()[0]!.textContent
    if (still === null) expect(line).not.toContain('版のまま')
    else expect(line).toContain(still)
    expect(line.includes('診療の日と違う')).toBe(otherDay)
    expect(line.includes('追記の書き始め')).toBe('recordType' in over && over.recordType === 'physician_addendum')
  })
})

describe('REQ-325 RD-10・HZ-810：全職員の記録の下書き', () => {
  const WITHHELD = '患者の氏名は、あなたの職種では見られないため、患者IDだけを出しています。'
  const show = async (answer: Response, canWriteOwn = false) => {
    vi.stubGlobal('fetch', vi.fn(async () => answer))
    render(<main><AllDraftsScreen canWriteOwn={canWriteOwn} /></main>)
    await settle()
  }
  const stuckText = (n: number) => `書いた人が今は確定できない下書きが ${n}件あります。これを片付けるために、利用の停止を解いたり、職種を付け直したりしないでください（ほかの人が、その人の名前で確定するおそれがあります）。そのまま残しておいてください。`
  const correctionText = (n: number) => `このうち ${n}件は、確定した記録の訂正の途中です。今も訂正の前の版が読まれています。患者ID・診療の日時・種類を、診療をしている医師に伝えてください。`

  it('氏名を伏せた応答：氏名・生年月日の列がなく、断りの文が出る。確定できない人がいなければ注意は出ない', async () => {
    await show(allOf([allRow()]))
    expect(headers()).toEqual(['書いた人（利用者ID）', '診療の日時', '受付の日', '患者ID', '種類', '状態', '最後に保存'])
    expect(text()).toContain(WITHHELD)
    expect(text()).not.toContain('書いた人が今は確定できない')
    expect(text()).not.toContain('あなたの分は')
  })
  it('氏名のある応答：氏名・生年月日の列が出て、断りの文は出ない。読めなかった患者は、空欄にせず書く', async () => {
    await show(allOf([allRow({ patient: patients.taro }), allRow({ recordId: 'r-2', patientNumber: '12357' })], { patientIdentityWithheld: false }), true)
    expect(headers()).toEqual(['書いた人（利用者ID）', '診療の日時', '受付の日', '患者ID', '氏名（カナ）', '生年月日・性別', '種類', '状態・最後に保存'])
    expect(rows()[0]!.textContent).toContain('架空　太郎')
    expect(rows()[1]!.textContent).toContain('患者の情報を読めませんでした')
    expect(text()).not.toContain(WITHHELD)
    expect(text()).toContain('あなたの分は［記録の下書き］から開けます。')
  })
  it('確定できない人の注意：訂正の下書きがなければ1段だけ。あれば、医師に伝える段が続く', async () => {
    const stopped = allRow({ recordId: 'r-2', authorCanFinalize: false, author: author({ usageStatus: 'suspended' }) })
    await show(allOf([allRow(), stopped]))
    expect(notices().join()).toContain(stuckText(1))
    expect(text()).not.toContain('確定した記録の訂正の途中です')
    expect(rows()[1]!.textContent).toContain('今は確定できない')
    expect(rows()[1]!.textContent).toContain('利用停止中')
    cleanup()
    await show(allOf([stopped, { ...stopped, recordId: 'r-3', versionNumber: 2, author: author({ usageStatus: 'active' }) }]))
    expect(notices().join()).toContain(stuckText(2) + correctionText(1))
    expect(rows()[1]!.textContent).toContain('医師の職種を外れています')
  })
  it('同じ氏名の2人は、利用者IDで別の選択肢になり、選んだ人の行だけになる。読み直しでその人の行がなくなっても、ほかの人の行を出さない', async () => {
    const other = author({ staffId: 's-2', userId: 'dr-jiro2' })
    const both = [allRow(), allRow({ recordId: 'r-2', author: other }), allRow({ recordId: 'r-3', author: other })]
    await show(allOf(both))
    const select = screen.getByRole<HTMLSelectElement>('combobox', { name: '書いた人' })
    expect([...select.options].map((o) => o.textContent)).toEqual(['すべて', '架空 次郎（dr-jiro）1件', '架空 次郎（dr-jiro2）2件'])
    fireEvent.change(select, { target: { value: 's-2' } })
    expect(rows()).toHaveLength(2)
    expect(rows().every((r) => r.textContent.includes('dr-jiro2'))).toBe(true)
    vi.stubGlobal('fetch', vi.fn(async () => allOf([allRow()])))
    await press('一覧を読み直す')
    expect(rows().every((r) => !r.textContent.includes('dr-jiro）') && r.getAttribute('aria-label') === null)).toBe(true)
    expect(text()).toContain('架空 次郎（dr-jiro2）の記録の下書きはありません（絞り込み中）。')
  })
  it('行は選べず、開く・確定・破棄の操作がない', async () => {
    await show(allOf([allRow()]))
    expect(rows()[0]!.getAttribute('aria-selected')).toBeNull()
    expect(within(main()).getAllByRole('button').map((b) => b.textContent)).toEqual(['一覧を読み直す'])
  })
})

describe('REQ-325：左の列の入口', () => {
  it('医師を兼ねる管理者には両方が出て、件数は一覧で読んだ数と同じになる', async () => {
    const server = await start(new Server(twoDrafts(), session({ permissions: [...session().permissions, 'record.unfinalized.read_all'] })))
    expect(within(nav()).getByRole('button', { name: '全職員の記録の下書き' })).toBeTruthy()
    expect(draftsNav()!.textContent).toBe('記録の下書き（2件）')
    server.discard('r-new')
    await openDrafts()
    expect(draftsNav()!.textContent).toBe('記録の下書き（1件）')
    expect(main().textContent).toContain('1件（うち訂正の下書き 1件）')
  })
})
