// #84 実装G1 の実装前の受入テスト（qa）。登録（SM3）、最初のログインまで・履歴（SM2）、ログインに使うもの、管理者権限の一覧（SM5）。
// 設計は docs/specs/staff-administration.md 20.5・20.8・20.10・20.12。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import App from '../App'
import {
  as, asKanriko, callsTo, card, change, dialog, doneNotices, downloads, filterButton, focusOnNotice, go, holder, isDisabled, jst, kanriko, listPath, mamoru, navItem, noDialog, offline, once, openList, openStaff, person, press,
  privileges, problem, processedOnly, reply, roleNames, rowOf, rowsWith, run, seen, select, sent, serve, settle, show, squeeze, staffOfClinic, suspended, textOf, usagePath, writeReason, writes, type Change, type Json, type Person, type Role, type Server,
} from './staffKit.test'

const has = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).toContain(squeeze(text))
}
const hasNot = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).not.toContain(squeeze(text))
}
const main = () => screen.getByRole('main')
const field = (name: RegExp) => within(main()).getByRole<HTMLInputElement>('textbox', { name })
const type = (name: RegExp, value: string) => {
  field(name).focus()
  fireEvent.change(field(name), { target: { value } })
  fireEvent.blur(field(name))
}
const confirmButton = () => within(main()).getByRole<HTMLButtonElement>('button', { name: '内容を確かめて登録する' })
const role = (r: Role) => within(main()).getByRole<HTMLInputElement>('checkbox', { name: new RegExp(`^${roleNames[r]}`) })

async function openRegister(): Promise<void> {
  await openList()
  press(main(), '職員を登録する')
  await screen.findByRole('heading', { level: 1, name: '職員を登録する' })
}
function fill(over: { name?: string; id?: string; roles?: Role[]; reason?: string } = {}): void {
  type(/^氏名/, over.name ?? '架空 新')
  type(/^利用者ID/, over.id ?? 'dr-shin')
  for (const r of over.roles ?? (['physician'] as const)) if (!role(r).checked) fireEvent.click(role(r))
  writeReason(main(), over.reason ?? '着任。免許の写しを確かめた')
}
async function toConfirm(): Promise<HTMLElement> {
  await waitFor(() => expect(isDisabled(confirmButton())).toBe(false))
  press(main(), '内容を確かめて登録する')
  const box = await dialog()
  await waitFor(() => expect(within(box).getByRole('button', { name: '登録する' })).toBeTruthy())
  return box
}

describe('#84 職員を登録する（SM3。20.5）', () => {
  it('変えられないことを入れる前から書き、窓で全部を確かめて登録する。201 の後は、その人の SM2 へ移り、完了と「最初のログインまで」が出る', async () => {
    const server = serve()
    await openRegister()
    expect(textOf(main()).split(squeeze('登録した後は変えられません。')).length - 1).toBeGreaterThanOrEqual(2)
    has(main(), '承認する管理者と、本人が読みます。患者の名前などは書かないでください。')
    fill()
    const box = await toConfirm()
    has(box, '架空 新', 'dr-shin', '医師', '着任。免許の写しを確かめた', 'この職員を登録し、職種の申請を出します。氏名と利用者ID は、後から変えられません。')
    hasNot(box, '登録と同時に、職種が付きます。', '同じ氏名の職員')
    expect(writes(server)).toEqual([])
    press(box, '登録する')
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 新/ })
    await focusOnNotice('架空 新（dr-shin）さんを登録しました（08:53）。下の「最初のログインまで」を進めてください。')
    has(await card('最初のログインまで'), '職種の承認', '承認待ち', '架空 守', '仮のパスワード', '認証アプリの登録', '本人のログイン')
    const [call] = callsTo(server, 'POST', /^\/api\/admin\/staff$/)
    expect(call!.body).toEqual({ userId: 'dr-shin', displayName: '架空 新', roles: ['physician'], reason: '着任。免許の写しを確かめた', requestId: expect.stringMatching(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i) as string })
    expect(writes(server)).toHaveLength(1)
  })

  it('予告は守る変更かで分ける：同じ人が行える決まりで、医師なら「登録と同時に」、管理者を含むなら申請', async () => {
    serve(staffOfClinic(), [], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    await openRegister()
    fill()
    const box = await toConfirm()
    has(box, '登録と同時に、職種が付きます。')
    hasNot(box, '職種の申請を出します。')
    press(box, 'やめる')
    await noDialog()
    expect(field(/^氏名/).value).toBe('架空 新') // やめても入力が残る
    fireEvent.click(role('admin'))
    const again = await toConfirm()
    has(again, '職種の申請を出します。')
    hasNot(again, '登録と同時に')
  })

  it.each<[string, Parameters<typeof fill>[0], string]>([
    ['氏名が43文字', { name: '架'.repeat(43) }, '氏名は 40文字までで入れてください（今 43文字）。'],
    ['氏名に見えない文字（ゼロ幅の空白）', { name: '架空\u200B新' }, '氏名に、画面に見えない文字が入っています。消して、手で入れ直してください。'],
    ['利用者ID が短い', { id: 'ab' }, '利用者ID は半角の英小文字・数字と . _ - で、3〜64文字で入れてください（例：dr-ichiro）。'],
    ['利用者ID に使えない文字', { id: '架空新' }, '利用者ID は半角の英小文字・数字と . _ - で、3〜64文字で入れてください（例：dr-ichiro）。'],
    ['共用に見える利用者ID', { id: 'reception1' }, '「reception1」は、何人かで使う名前に見えるので登録できません。1人ずつ別の利用者ID を入れてください（例：yamada-h）。'],
    ['理由が512文字', { reason: 'あ'.repeat(512) }, '理由は 500文字までで入れてください（今 512文字）。'],
  ])('%s：直し方を文で出し、登録しない。直すまでの入力を消さない', async (_, over, text) => {
    const server = serve(staffOfClinic().filter((p) => p.userId !== 'reception1'))
    await openRegister()
    fill(over)
    if (!isDisabled(confirmButton())) press(main(), '内容を確かめて登録する')
    await settle()
    const box = screen.queryByRole('dialog')
    if (box !== null) press(box, '登録する') // 共用かどうかの表はサーバーが持つので、押した後（400）に出てもよい
    await seen(text)
    expect(server.people.some((p) => p.registeredAt === server.now)).toBe(false)
    expect(field(/^理由/).value).toBe(over?.reason ?? '着任。免許の写しを確かめた')
    expect(doneNotices()).toEqual([])
  })

  it.each([['ハングルの埋め草 U+3164', '\u3164\u3164'], ['点字の空白 U+2800', '\u2800\u2800'], ['空白だけ', '　 ']])('空に見える氏名（%s）では登録できない', async (_, name) => {
    const server = serve()
    await openRegister()
    fill({ name })
    await settle()
    if (!isDisabled(confirmButton())) press(main(), '内容を確かめて登録する')
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('職種が1つもなければ「職種を1つ以上選んでください。」。利用者ID の大文字は、欄を離れると小文字になる', async () => {
    const server = serve()
    await openRegister()
    fill({ roles: [], id: 'Dr-Shin' })
    expect(field(/^利用者ID/).value).toBe('dr-shin')
    if (!isDisabled(confirmButton())) press(main(), '内容を確かめて登録する')
    await seen('職種を1つ以上選んでください。')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('同じ氏名の職員がいる（全角と半角・空白の違いを除いて。無効の人も）：その人の利用者ID・職種・利用と、無効から戻す案内を窓に出す', async () => {
    serve()
    await openRegister()
    fill({ name: '架空　三郎', id: 'dr-saburo2' })
    const box = await toConfirm()
    has(box, '同じ氏名の職員がほかに1人います', 'dr-saburo', '医師', '無効', 'また働く人なら、登録せずに、無効から戻す申請を出してください。')
    press(box, 'やめる')
    await noDialog()
    type(/^氏名/, '架空花子')
    const other = await toConfirm()
    has(other, '同じ氏名の職員がほかに1人います', 'ns-hanako', '看護師', '有効')
    hasNot(other, 'また働く人なら')
  })

  it('409 login-id-taken：使われていることを書き、入力を残す。登録したとは書かない', async () => {
    const server = serve()
    await openRegister()
    fill({ id: 'dr-saburo' })
    press(await toConfirm(), '登録する')
    await seen('この利用者ID は、すでに使われています（無効の人を含む）。別の利用者ID を入れてください。')
    expect(doneNotices()).toEqual([])
    expect(server.people.filter((p) => p.userId === 'dr-saburo').map((p) => p.displayName)).toEqual(['架空 三郎'])
    if (screen.queryByRole('dialog') !== null) press(await dialog(), 'やめる')
    expect([field(/^氏名/).value, field(/^利用者ID/).value]).toEqual(['架空 新', 'dr-saburo'])
  })

  it('二重に押しても1回だけ送り、1人だけ登録される', async () => {
    const server = serve()
    await openRegister()
    fill()
    const box = await toConfirm()
    const held = holder()
    once(server, 'POST', listPath, held.hold)
    const button = run(box, '登録する')
    fireEvent.click(button)
    fireEvent.click(button)
    await settle()
    expect(writes(server)).toHaveLength(1)
    await held.deliver(server.answer)
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 新/ })
    expect(server.people.filter((p) => p.userId === 'dr-shin')).toHaveLength(1)
  })

  it('結果が分からない：［登録できたか確かめる］は、同じ requestId・同じ中身で送り直す。1人だけ登録される', async () => {
    const server = serve()
    await openRegister()
    fill()
    once(server, 'POST', listPath, processedOnly(server))
    press(await toConfirm(), '登録する')
    const again = await screen.findByRole('button', { name: '登録できたか確かめる' })
    expect(doneNotices()).toEqual([])
    hasNot(document.body, '登録していません')
    fireEvent.click(again)
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 新/ })
    const [a, b] = writes(server)
    expect(b!.body).toEqual(a!.body)
    expect(server.people.filter((p) => p.userId === 'dr-shin')).toHaveLength(1)
  })

  it('結果が分からない後に欄を直した：先に一覧を読み直し、その利用者ID の人がいれば「登録されています」と［職員を開く］。同じ番号で違う中身を送らない', async () => {
    const server = serve()
    await openRegister()
    fill()
    once(server, 'POST', listPath, processedOnly(server))
    press(await toConfirm(), '登録する')
    await screen.findByRole('button', { name: '登録できたか確かめる' })
    if (screen.queryByRole('dialog') !== null) press(await dialog(), 'やめる')
    const reads = callsTo(server, 'GET', listPath).length
    type(/^氏名/, '架空 真')
    await settle()
    if (!textOf(document.body).includes('登録されています')) press(main(), '内容を確かめて登録する')
    await seen('架空 新（dr-shin）さんは、登録されています。')
    expect(callsTo(server, 'GET', listPath).length).toBeGreaterThan(reads)
    expect(screen.getAllByRole('button', { name: '職員を開く' })).toHaveLength(1)
    const posts = writes(server).map((c) => c.body)
    for (const body of posts.slice(1)) if (body.displayName !== posts[0]!.displayName) expect(body.requestId).not.toBe(posts[0]!.requestId)
    expect(server.people.filter((p) => p.userId === 'dr-shin').map((p) => p.displayName)).toEqual(['架空 新'])
  })

  it('結果が分からない後に欄を直し、登録されていなければ、新しい requestId で登録する', async () => {
    const server = serve()
    await openRegister()
    fill()
    once(server, 'POST', listPath, offline)
    press(await toConfirm(), '登録する')
    await screen.findByRole('button', { name: '登録できたか確かめる' })
    if (screen.queryByRole('dialog') !== null) press(await dialog(), 'やめる')
    type(/^氏名/, '架空 真')
    press(await toConfirm(), '登録する')
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 真/ })
    const ids = writes(server).map((c) => c.body.requestId)
    expect(new Set(ids).size).toBe(2)
  })

  it('入れかけで左の列から離れようとすると、「保存していない入力」の確かめが出る', async () => {
    serve()
    await openRegister()
    fill()
    fireEvent.click(navItem('会計連携の設定'))
    await seen('保存していない入力')
    expect(field(/^氏名/).value).toBe('架空 新')
  })
})

describe('#84 SM-V20：SM2 の「最初のログインまで」と「履歴」が、応答にある値だけで出る', () => {
  const requested = (over: Partial<Change>) => change('roles', 'dr-arata', 'kanriko', { requestedRoles: ['physician'], ...over })
  const row = async (step: string) => {
    const found = within(await card('最初のログインまで')).getAllByRole('row').filter((r) => textOf(r).includes(squeeze(step)))
    expect(found, step).toHaveLength(1)
    return found[0]!
  }
  const open = async (people: Person[], changes: Change[]) => {
    const server = serve(people, changes)
    await openList()
    await openStaff('dr-arata', '架空 新太')
    return server
  }
  it('承認待ち：中身・申請した人・時刻、承認できる管理者の氏名の全員。2・3 は「あなた」と操作、4 は本人', async () => {
    await open([...staffOfClinic(), person('tasuku', '架空 助', ['admin'])], [requested({})])
    has(await row('職種の承認'), '承認待ち', '医師', '架空 管理子', '08:40', '架空 守・架空 助')
    has(await row('2. 仮のパスワード'), 'まだ', 'あなた', '仮のパスワードを出す')
    has(await row('3. 認証アプリの登録'), 'まだ', 'あなた')
    has(await row('4. 本人のログイン'), 'まだ', '本人')
  })

  it('自分が承認できる申請：「あなた」と［申請を見る］。SM4 の、その申請へ移る', async () => {
    await open(staffOfClinic(), [requested({ requester: 'mamoru' })])
    const step = await row('職種の承認')
    has(step, 'あなた', '申請を見る')
    const see = within(step).queryByRole('button', { name: '申請を見る' }) ?? within(step).getByRole('link', { name: '申請を見る' })
    fireEvent.click(see)
    await screen.findByRole('heading', { level: 1, name: '申請' })
    await waitFor(() => expect(rowsWith('dr-arata')).toHaveLength(1))
  })

  it('却下：却下した人と、理由の全文（500字）', async () => {
    const reason = `免許を確かめられない。${'架空の長い理由、'.repeat(60)}ここまで。`
    await open(staffOfClinic(), [requested({ decision: { outcome: 'rejected', decidedBy: mamoru, decidedAt: jst('08:50'), approvalKind: null, reason } })])
    has(await row('職種の承認'), '却下', '架空 守', reason)
    expect(isDisabled(run(await card('職種'), '職種を変える'))).toBe(false) // 出し直せる
  })

  it('期限切れ', async () => {
    await open(staffOfClinic(), [requested({ requestedAt: jst('08:00', '2026-12-10'), expiresAt: jst('08:00', '2026-12-17') })])
    has(await row('職種の承認'), '期限切れ')
    hasNot(await row('職種の承認'), '承認待ち')
  })

  it('準備が済んだ人には「最初のログインまで」を出さない。履歴は残る', async () => {
    serve()
    await openList()
    await openStaff('dr-ichiro', '架空 一郎')
    await card('履歴')
    expect(screen.queryByRole('region', { name: '最初のログインまで' })).toBeNull()
  })

  it('履歴：登録・職種・利用を1つの表に新しい順で並べる。登録した人が NULL・仕組みより前・運用者を、それぞれの文で出す', async () => {
    const by = { userId: 'mamoru', displayName: '架空 守' }
    const who = person('ns-rireki', '架空 歴', ['nurse', 'clerk'], {
      registeredAt: jst('09:00', '2026-04-01'), registeredBy: null, usageRevision: 2,
      roleHistory: [
        { changedBy: 'mamoru', changedAt: jst('09:10', '2026-04-01'), before: [], after: ['nurse'], reason: '採用', changedByPerson: by, approvedBy: null, approvalKind: 'before_approval' },
        { changedBy: 'mamoru', changedAt: jst('09:20', '2026-11-01'), before: ['nurse'], after: ['nurse', 'clerk'], reason: '受付も受け持つ', changedByPerson: by, approvedBy: kanriko, approvalKind: 'other_admin' },
      ],
      usageHistory: [
        { usageRevision: 2, statusBefore: 'suspended', statusAfter: 'active', changedAt: jst('10:00', '2026-12-01'), reason: '戻った', actorKind: 'user', changedBy: by, approvalKind: 'not_required', approvedBy: null },
        { usageRevision: 1, statusBefore: 'active', statusAfter: 'suspended', changedAt: jst('10:00', '2026-10-01'), reason: '調査', actorKind: 'operator', changedBy: null, approvalKind: 'operator', approvedBy: null },
      ],
    })
    serve([...staffOfClinic(), who])
    await openList()
    await openStaff('ns-rireki', '架空 歴')
    const history = await card('履歴')
    await waitFor(() => has(history, '登録した人の記録なし'))
    const rows = within(history).getAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0).map(textOf)
    const expected = [
      ['利用：利用停止中 → 有効', '架空 守', '戻った'], ['職種：看護師 → 看護師・医事職員', '架空 守', '架空 管理子', '受付も受け持つ'], ['利用：有効 → 利用停止中', 'ZERO を動かしている運用者', '調査'],
      ['看護師', '承認の記録なし（この仕組みより前）', '採用'], ['登録した', '登録した人の記録なし'],
    ]
    expect(rows).toHaveLength(expected.length)
    expected.forEach((texts, i) => {
      for (const text of texts) expect(rows[i], `上から ${i + 1} 行目`).toContain(squeeze(text))
    })
  })
})

describe('#84 ログインに使うもの（20.8）', () => {
  const stored = () => JSON.stringify([{ ...localStorage }, { ...sessionStorage }, document.cookie, window.location.href, window.history.state, document.title])
  const kinds = {
    仮のパスワード: { button: '仮のパスワードを出す', value: '仮のパスワードを出しました', check: '本人に伝えた', path: '/api/admin/users/dr-arata/password-reset', method: 'POST', secret: (s: Server) => s.issuedPasswords.at(-1)! },
    認証アプリ: { button: '認証アプリを登録する', value: '認証アプリに読み込んでください', check: '本人の認証アプリに、6桁の数字が出た', path: '/api/auth/second-factor/dr-arata', method: 'PUT', secret: (s: Server) => s.issuedSecrets.at(-1)! },
  } as const
  const each = Object.entries(kinds) as [keyof typeof kinds, (typeof kinds)[keyof typeof kinds]][]
  const method = (box: HTMLElement) => within(box).getByRole<HTMLInputElement>('textbox', { name: /^本人確認の方法/ })
  async function ask(button: string): Promise<HTMLElement> {
    press(await card('ログインに使うもの'), button)
    const box = await dialog()
    await waitFor(() => expect(textOf(box)).toContain('dr-arata'))
    return box
  }
  async function issue(button: string, value: string): Promise<HTMLElement> {
    const box = await ask(button)
    fireEvent.change(method(box), { target: { value: '本人が目の前にいて、顔を知っている' } })
    press(box, button)
    return screen.findByRole('dialog', { name: value })
  }
  const start = async (people?: Person[]) => {
    const server = serve(people)
    await openList()
    await openStaff('dr-arata', '架空 新太')
    return server
  }
  /** 画面の中身（4文字ずつ別の要素でも見つかるように、文字だけを続けたもの）・要素の属性と欄の値・保存領域。 */
  const everywhere = () => {
    const values = [...document.querySelectorAll<HTMLInputElement>('input,textarea')].map((e) => e.value)
    return [textOf(document.documentElement), document.documentElement.outerHTML, ...values, stored()].join('\n')
  }

  it.each(each)('SM-V6（%s。閉じた後と保存領域だけ。ロックの後は下の試験、戻るボタンの後は通し試験）：一度だけ値を出し、写しても空白が入らず、閉じると画面のどこにも残らない', async (_, k) => {
    const server = await start()
    const box = await ask(k.button)
    has(box, '架空 新太', 'dr-arata', '身分証の番号は書かないでください。')
    expect(isDisabled(run(box, k.button))).toBe(true)
    expect(writes(server)).toEqual([])
    fireEvent.change(method(box), { target: { value: '本人が目の前にいる' } })
    press(box, k.button)
    const value = await screen.findByRole('dialog', { name: k.value })
    const secret = k.secret(server)
    has(value, '架空 新太', 'dr-arata', 'この画面を閉じると、もう表示できません。')
    expect([...value.querySelectorAll('*')].some((e) => e.textContent === secret), '間は見た目だけで、文字としての空白は入らない').toBe(true)
    expect(value.querySelector('img[src^="data:"], a[href^="otpauth:"]')).toBeNull()
    if (k.method === 'PUT') expect(value.querySelector('svg')).not.toBeNull()
    else has(value, '2026/12/27 08:53')
    expect(stored()).not.toContain(secret)
    fireEvent.click(within(value).getByRole('checkbox', { name: k.check }))
    press(value, '閉じる')
    await noDialog()
    await settle()
    expect(everywhere()).not.toContain(secret)
    expect(document.activeElement).not.toBe(document.body)
    expect(writes(server).map((c) => [c.method, c.path, c.body])).toEqual([[k.method, k.path, { identityVerificationMethod: '本人が目の前にいる' }]])
    expect(server.calls.some((c) => c.path.includes(secret) || JSON.stringify(c.body).includes(secret))).toBe(false)
  })

  /** App ごと描いて、職員の画面を開く。セッションの口（尋ねる・ロック・操作の知らせ・再認証）も答え、ロック中は業務の口を 403 にする。 */
  async function startApp() {
    const server = serve()
    const session = { locked: false, reload: vi.fn() }
    server.first = (call) => {
      if (call.path === '/api/auth/session') return reply(session.locked ? { locked: true, userId: asKanriko.userId, tenantCode: asKanriko.tenantCode } : asKanriko)
      if (call.path === '/api/auth/lock' || call.path === '/api/auth/login') {
        session.locked = call.path === '/api/auth/lock'
        return session.locked ? reply(null, 204) : reply(asKanriko)
      }
      if (session.locked) return problem(403, 'session-locked')
      return call.path === '/api/auth/activity' ? reply(null, 204) : undefined
    }
    render(<App reloadPage={session.reload} />)
    await go('職員の管理', '職員の管理')
    await openStaff('dr-arata', '架空 新太')
    return { server, session }
  }

  // 通し試験の「ロックの後」はページを読み直すので、メモリに残した値は見つからない。ここでは読み直さずに、無操作のロックと再認証を通す。
  it.each(each)('SM-V6（%s。ページを読み直さない、無操作のロックの後）：値の窓を開いたままロックがかかると値は消え、解いた後も、職員の画面と出す前の窓を開き直しても、どこにもない。表示が終わったことを知らせる', async (kind, k) => {
    const { server, session } = await startApp()
    await issue(k.button, k.value)
    const secret = k.secret(server)
    expect(everywhere()).toContain(secret)
    await act(async () => {
      vi.setSystemTime(Date.now() + asKanriko.idleTimeoutSeconds * 1000 + 1000)
      window.dispatchEvent(new Event('focus')) // 離れていた窓に戻ったとき。経過は時刻の差で決まる（shell/useIdleTimer.ts）
    })
    const lock = await screen.findByRole('dialog', { name: '画面ロック' })
    has(lock, '一定の時間、操作がなかったため')
    await settle()
    expect(session.locked).toBe(true)
    expect(everywhere(), 'ロックの間').not.toContain(secret)

    fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: 'kakuu-no-password' } })
    fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
    press(lock, '再認証')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull())
    await seen(kind === '仮のパスワード' ? '仮のパスワードの表示は終わりました。伝えていなければ、もう一度出してください。' : '表示は終わりました。')
    if (kind === '認証アプリ') hasNot(document.body, '仮のパスワードの表示は終わりました') // 認証アプリの文は設計に全文がないので、骨だけ
    await settle()
    expect(everywhere(), 'ロックを解いた後').not.toContain(secret)
    expect(screen.queryByRole('dialog', { name: k.value })).toBeNull()

    await go('職員の管理', '職員の管理')
    await openStaff('dr-arata', '架空 新太')
    expect(everywhere(), '職員の画面を開き直した後').not.toContain(secret)
    press(await card('ログインに使うもの'), kind === '仮のパスワード' ? k.button : '認証アプリを登録し直す')
    await waitFor(async () => has(await dialog(), 'dr-arata'))
    await settle()
    expect(everywhere(), '出す前の窓を開き直した後').not.toContain(secret)
    expect(writes(server), '出すのは最初の1回だけ').toHaveLength(1)
    expect(session.reload, 'ページを読み直していない').not.toHaveBeenCalled()
  })

  it.each(each)('%s：チェックがないまま閉じようとすると（Esc も）確かめる。［閉じずに戻る］なら値が残る', async (_, k) => {
    const server = await start()
    const value = await issue(k.button, k.value)
    const secret = k.secret(server)
    for (const how of ['button', 'esc'] as const) {
      if (how === 'button') press(value, '閉じる')
      else fireEvent.keyDown(document.activeElement === document.body ? value : document.activeElement!, { key: 'Escape' })
      await seen('閉じると、もう表示できません。本人に伝えていなければ、出し直しになります。')
      fireEvent.click(screen.getByRole('button', { name: '閉じずに戻る' }))
      await waitFor(() => expect(screen.queryByRole('button', { name: '閉じずに戻る' })).toBeNull())
      expect(everywhere()).toContain(secret)
    }
    press(value, '閉じる')
    const back = await screen.findByRole('button', { name: '閉じずに戻る' })
    let group: HTMLElement = back.parentElement!
    while (within(group).queryAllByRole('button', { name: '閉じる' }).length === 0) group = group.parentElement!
    fireEvent.click(within(group).getAllByRole('button', { name: '閉じる' })[0]!)
    await noDialog()
    expect(everywhere()).not.toContain(secret)
  })

  it('本人確認の方法は200文字まで。空白だけでは押せない', async () => {
    const server = await start()
    const box = await ask('仮のパスワードを出す')
    for (const bad of ['　 ', 'あ'.repeat(201)]) {
      fireEvent.change(method(box), { target: { value: bad } })
      await settle()
      fireEvent.click(run(box, '仮のパスワードを出す'))
      await settle()
    }
    expect(writes(server)).toEqual([])
  })

  it('SM-V4（資格情報の画面の側）：仮のパスワードを自分が出したら、認証アプリは押せない形で、だれが登録するかを出す', async () => {
    const server = await start()
    const value = await issue('仮のパスワードを出す', '仮のパスワードを出しました')
    fireEvent.click(within(value).getByRole('checkbox', { name: '本人に伝えた' }))
    press(value, '閉じる')
    await noDialog()
    const box = await card('ログインに使うもの')
    await waitFor(() => has(box, '仮のパスワードをあなたが出したので、認証アプリは別の管理者（架空 守）が登録します。'))
    expect(isDisabled(run(box, '認証アプリを登録する'))).toBe(true)
    has(await card('最初のログインまで'), '架空 守', '（2をあなたが行ったため）')
    fireEvent.click(run(box, '認証アプリを登録する'))
    await settle()
    expect(writes(server)).toHaveLength(1)
  })

  it('逆の順：認証アプリを自分が登録したら、仮のパスワードは別の管理者が出す', async () => {
    await start()
    const value = await issue('認証アプリを登録する', '認証アプリに読み込んでください')
    fireEvent.click(within(value).getByRole('checkbox', { name: '本人の認証アプリに、6桁の数字が出た' }))
    press(value, '閉じる')
    await noDialog()
    await waitFor(async () => expect(isDisabled(run(await card('ログインに使うもの'), '仮のパスワードを出す'))).toBe(true))
    has(await card('最初のログインまで'), '架空 守', '（3をあなたが行ったため）')
  })

  it('409 needs-another-admin（窓を開いている間に、もう片方を自分が別のタブで行った）：同じ文を窓に出し、値を出さない', async () => {
    const server = await start()
    const box = await ask('認証アプリを登録する')
    fireEvent.change(method(box), { target: { value: '本人が目の前にいる' } })
    expect(await as(server, 'kanriko', 'POST', '/api/admin/users/dr-arata/password-reset', { identityVerificationMethod: '別のタブ' })).toBe(200)
    press(box, '認証アプリを登録する')
    await seen('仮のパスワードをあなたが出したので、認証アプリは別の管理者（架空 守）が登録します。')
    expect(server.issuedSecrets).toEqual([])
    expect(screen.queryByRole('dialog', { name: '認証アプリに読み込んでください' })).toBeNull()
  })

  it('自分の画面では3つとも押せない形で、理由を出す。ほかに管理者がいなければ、頼む先を運用者に替える', async () => {
    serve()
    await openList()
    await openStaff('kanriko', '架空 管理子')
    const box = await card('ログインに使うもの')
    has(box, '自分のものは、ここでは変えられません。', '認証アプリは別の管理者に頼んでください。')
    for (const name of [/^仮のパスワードを出す$/, /^認証アプリを登録し直す$/, /^ロックを解く$/]) expect(isDisabled(within(box).getByRole('button', { name }))).toBe(true)
  })

  it('自分だけが管理者：「認証アプリは、ZERO を動かしている運用者に頼んでください。」', async () => {
    serve(staffOfClinic().filter((p) => p.userId !== 'mamoru'))
    await openList()
    await openStaff('kanriko', '架空 管理子')
    has(await card('ログインに使うもの'), '認証アプリは、ZERO を動かしている運用者に頼んでください。')
  })

  it('［認証アプリを外す］は置かない。停止中の人には出せ、無効の人には出せない（「無効の職員です。」）', async () => {
    serve([...staffOfClinic(), suspended('dr-jiro', '架空 二郎', ['physician'], '端末をなくした')])
    await openList()
    await openStaff('dr-jiro', '架空 二郎')
    const box = await card('ログインに使うもの')
    expect(isDisabled(run(box, '仮のパスワードを出す'))).toBe(false)
    expect(isDisabled(run(box, '認証アプリを登録し直す'))).toBe(false)
    hasNot(main(), '認証アプリを外す')
    press(main(), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    await openStaff('dr-saburo', '架空 三郎')
    const none = await card('ログインに使うもの')
    has(none, '無効の職員です。')
    expect(isDisabled(run(none, '仮のパスワードを出す'))).toBe(true)
  })

  it('出す前の窓：起きること。ログイン中の注意と、承認待ちの申請を出している人の注意', async () => {
    serve(staffOfClinic().map((p) => (p.userId === 'mamoru' ? { ...p, session: { state: 'active' as const, lastActivityAt: jst('08:50') } } : p)), [change('roles', 'nt-sakae', 'mamoru', { baseRoles: ['dietitian'], requestedRoles: ['clerk'] })])
    await openList()
    await openStaff('mamoru', '架空 守')
    press(await card('ログインに使うもの'), '仮のパスワードを出す')
    const box = await dialog()
    has(box, '今のパスワードはすぐに使えなくなり、開いている画面も使えなくなります。仮のパスワードは24時間使えます。', '今ログイン中です。', 'この人が出した承認待ちの申請（1件）は、承認できなくなります。')
    press(box, 'やめる')
    await noDialog()
    press(await card('ログインに使うもの'), '認証アプリを登録し直す')
    has(await dialog(), '今の認証アプリはすぐに使えなくなり、開いている画面も使えなくなります。本人のスマートフォンが、ここにあるときに押してください。')
  })

  it('応答がない：出せたかを言い切らず、もう一度押せば新しいものが出ると書く。前の値を出さない', async () => {
    const server = await start()
    const box = await ask('仮のパスワードを出す')
    fireEvent.change(method(box), { target: { value: '本人が目の前にいる' } })
    once(server, 'POST', /password-reset$/, processedOnly(server))
    press(box, '仮のパスワードを出す')
    await seen('仮のパスワードを出せたか、確かめられませんでした。前のパスワードは、もう使えないかもしれません。もう一度［仮のパスワードを出す］を押すと、新しいものが出ます。')
    expect(doneNotices()).toEqual([])
    if (screen.queryByRole('dialog') === null) await ask('仮のパスワードを出す')
    if (method(await dialog()).value === '') fireEvent.change(method(await dialog()), { target: { value: '本人が目の前にいる' } })
    press(await dialog(), '仮のパスワードを出す')
    const value = await screen.findByRole('dialog', { name: '仮のパスワードを出しました' })
    expect(server.issuedPasswords).toHaveLength(2)
    expect(textOf(value)).toContain(server.issuedPasswords[1])
    expect(textOf(value)).not.toContain(server.issuedPasswords[0])
  })

  it('二重に押しても1つだけ出す（2つ目が、先に見せた値を使えなくしないように）', async () => {
    const server = await start()
    const box = await ask('仮のパスワードを出す')
    fireEvent.change(method(box), { target: { value: '本人が目の前にいる' } })
    const button = run(box, '仮のパスワードを出す')
    fireEvent.click(button)
    fireEvent.click(button)
    await screen.findByRole('dialog', { name: '仮のパスワードを出しました' })
    await settle(80)
    expect(server.issuedPasswords).toHaveLength(1)
  })

  it('画面を離れた後（ログアウトなど）に届いた値は、どこにも出さない', async () => {
    const server = await start()
    const box = await ask('仮のパスワードを出す')
    fireEvent.change(method(box), { target: { value: '本人が目の前にいる' } })
    const held = holder()
    once(server, 'POST', /password-reset$/, held.hold)
    press(box, '仮のパスワードを出す')
    await settle()
    cleanup()
    show()
    await held.deliver(server.answer)
    expect(server.issuedPasswords).toHaveLength(1)
    expect(everywhere()).not.toContain(server.issuedPasswords[0])
  })
})

describe('#84 管理者権限の一覧（SM5。20.10）', () => {
  const open = async () => {
    show()
    await go('管理者権限の一覧', '管理者権限の一覧')
  }
  it('できることの名前は、応答の operationName をそのまま出す（画面に表を持たない）。できる人は、利用停止中・無効も状態つき', async () => {
    const server = serve(staffOfClinic().map((p) => (p.userId === 'mamoru' ? { ...suspended('mamoru', '架空 守', ['clerk', 'admin'], '長い休み') } : p)))
    once(server, 'GET', /privileges$/, async (call) => {
      const body = (await (await server.answer(call)).json()) as { privileges: { operationName: string; holders: Json[] }[] }
      body.privileges[0]!.operationName = '架空の言葉に直した操作'
      body.privileges[0]!.holders.push({ staffId: 's-old', userId: 'ad-mukou', displayName: '架空 無効子', usageStatus: 'disabled' })
      return reply(body)
    })
    await open()
    await seen('架空の言葉に直した操作', main)
    has(main(), '管理者だけができることと、できる人です。ZERO を動かしている運用者（サーバーを扱う人）は、この一覧の外です。', '架空 守', 'mamoru', '利用停止中', '架空 無効子', 'ad-mukou', '無効', ...privileges.slice(1).map(([, name]) => name))
    hasNot(main(), 'staff.manage', 'staff.roles.update')
    expect(writes(server)).toEqual([])
  })

  it('CSV を、利用者を添えて取り、サーバーの名前で保存する。失敗したら保存したと書かない', async () => {
    const server = serve()
    await open()
    press(main(), 'CSVで保存する')
    await waitFor(() => expect(downloads.map((d) => d.name)).toEqual(['zero-privileges-kakuu-20261226-0853.csv']))
    expect(callsTo(server, 'GET', /privileges\/export$/).map((c) => decodeURIComponent(c.headers.get('X-Zero-Screen-User') ?? ''))).toEqual(['kakuu/kanriko'])
    once(server, 'GET', /export$/, () => problem(403, 'forbidden'))
    press(main(), 'CSVで保存する')
    await waitFor(() => expect(callsTo(server, 'GET', /privileges\/export$/)).toHaveLength(2))
    await settle()
    expect(downloads).toHaveLength(1)
  })

  it('読み込めないときは、空の一覧に見せない', async () => {
    const server = serve()
    once(server, 'GET', /privileges$/, offline)
    await open()
    await waitFor(() => expect(within(main()).queryAllByRole('alert').length).toBeGreaterThan(0))
    has(main(), '読み込めませんでした')
  })
})

describe('#84 登録から職員の一覧へ戻る（取り違えの手がかり）', () => {
  it('登録した人が一覧に「最初のログインの準備中」で出て、帯の対象が登録した人になる。停止の送り先もその人', async () => {
    const server = serve()
    await openRegister()
    fill({ name: '架空 一郎', id: 'dr-ichiro2' })
    press(await toConfirm(), '登録する')
    await screen.findByRole('heading', { level: 1, name: /^職員：架空 一郎/ })
    has(main(), 'dr-ichiro2')
    press(main(), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    fireEvent.click(filterButton('準備中・承認待ち'))
    expect(textOf(await rowOf('dr-ichiro2'))).toContain('最初のログインの準備中')
    const bar = await select('dr-ichiro2')
    has(bar, 'dr-ichiro2', '職種なし')
    press(bar, '利用を停止する')
    writeReason(await dialog(), '間違えて登録した')
    press(await dialog(), '利用を停止する')
    await seen('架空 一郎（dr-ichiro2）さんの利用を停止しました')
    expect(sent(server).at(-1)).toEqual(['POST', usagePath('dr-ichiro2'), { status: 'suspended', reason: '間違えて登録した', usageRevision: 0 }])
  })
})
