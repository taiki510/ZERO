// #84 実装G2 の実装前の受入テスト（qa）。自分のアカウント（SM7）で、自分のパスワードを変える。
// 設計は docs/specs/staff-administration.md 20.9 と、#84 の【画面の設計】実装G2 のコメントの6節。
// サーバーの決まり（今のパスワードの照合、条件、ほかの端末のセッションを終えること）は tests/Zero.Api.Tests/Auth/PasswordTests.cs が確かめる。
// 入れかけのまま自動のロックがかかる場合と、本物のサーバーでの変更は web/e2e/staff-account.e2e.ts。部品と偽のサーバーは accountKit.test.tsx。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import {
  account, accountButton, asIchiro, changeButton, currentField, failed, hasNoText, hasText, newPassword, nextField, noticeTexts, offline, oldPassword, openAccount, openPassword, openPasswordButton, passwordPath, reset, says,
  serveAccount, showAccount, submitPassword, typePasswords, wrongPassword, type AccountServer,
} from './accountKit.test'
import { asKanriko, callsTo, card, holder, noDialog, once, openList, openStaff, press, processedOnly, reply, serve, settle, show, spies, squeeze, textOf, type Call } from './staffKit.test'

const secrets = [oldPassword, newPassword, wrongPassword]
const sent = (server: AccountServer) => callsTo(server, 'POST', passwordPath).map((c) => c.body)
const done = 'パスワードを変えました（08:53）。ほかの端末のログインは終わりました。'
const refused = 'パスワードを変えられませんでした。今のパスワードが違うか、失敗が続いたため、今は変えられません。両方の欄を入れ直してください。正しく入れても変えられないときは、しばらく待ってからやり直してください。'
const badNext = 'パスワードを変えられませんでした。新しいパスワードが条件に合いません。欄の下の条件を確かめて、両方の欄を入れ直してください。'
const otherRefusal = 'パスワードを変えられませんでした。両方の欄を入れ直して、もう一度［変える］を押してください。'
const uncertain = 'パスワードを変えられたか、確かめられませんでした。新しいパスワードに変わっているかもしれません。もう一度変えるときは、まず前のパスワードを「今のパスワード」に入れ、変えられなければ新しいほうを入れてください。'

let logged: string[] = []
beforeEach(() => {
  logged = []
  localStorage.clear()
  sessionStorage.clear()
  for (const level of ['log', 'info', 'warn', 'error', 'debug'] as const)
    vi.spyOn(console, level).mockImplementation((...args: unknown[]) => {
      logged.push(args.map((a) => (a instanceof Error ? `${a.message} ${a.stack ?? ''}` : typeof a === 'string' ? a : (JSON.stringify(a) ?? ''))).join(' '))
    })
})

/** 入れたパスワードが、画面（欄の値・属性・文）、ブラウザの保存領域、アドレス、記録（console）、パスワードの口でない要求のどこにもない。 */
function nothingLeft(server: AccountServer, when: string): void {
  const places: Record<string, string> = {
    画面: document.documentElement.outerHTML,
    欄の値: Array.from(document.querySelectorAll('input, textarea')).map((e) => (e as HTMLInputElement).value).join('\n'),
    localStorage: JSON.stringify({ ...localStorage }),
    sessionStorage: JSON.stringify({ ...sessionStorage }),
    Cookie: document.cookie,
    アドレスと履歴: `${location.href} ${JSON.stringify(history.state)}`,
    console: logged.join('\n'),
    ほかの要求: server.calls.map((c: Call) => `${c.path}?${c.query.toString()} ${passwordPath.test(c.path) ? '' : JSON.stringify(c.body)}`).join('\n'),
  }
  for (const [place, text] of Object.entries(places)) for (const secret of secrets) expect(text.includes(secret), `${when}：${place}にパスワードが残っている`).toBe(false)
}
async function start(who = asIchiro, me = 'dr-ichiro'): Promise<AccountServer> {
  const server = serveAccount([reset('18:20')], me)
  await showAccount(who)
  await openPassword()
  return server
}

describe('節を開く・やめる（6）', () => {
  it('［パスワードを変える］で節を開き、「今のパスワード」にフォーカス。開いている間は［パスワードを変える］を出さない。欄は伏せ字で、条件を先に読める', async () => {
    await start()
    await waitFor(() => expect(document.activeElement).toBe(currentField()))
    expect(openPasswordButton()).toBeNull()
    expect([currentField().type, nextField().type]).toEqual(['password', 'password'])
    expect([currentField().autocomplete, nextField().autocomplete]).toEqual(['current-password', 'new-password'])
    hasText('条件：8〜128文字で、英字と数字を含み、利用者ID・氏名を含まず、よく使われる単純なものでないこと。')
    const box = within(account())
    expect(textOf(changeButton())).toBe('変える')
    expect(box.getByRole('button', { name: 'やめる' })).toBeTruthy()
    fireEvent.click(box.getByRole('checkbox', { name: '入力を表示する（まわりに人がいないときだけ）' }))
    expect([currentField().type, nextField().type], '表示するのは新しいほうだけ').toEqual(['password', 'text'])
  })

  it('「承認待ちの申請は、承認できなくなります」は、管理者にだけ出す', async () => {
    const warning = 'あなたが出した承認待ちの申請は、承認できなくなります。'
    await start(asKanriko, 'kanriko')
    hasText(warning)
    expect(noticeTexts('注意')).toContain(squeeze(warning))
    cleanup()
    await start()
    hasNoText(warning)
  })

  it('欄が空なら、送らずに、空の欄の文を出す', async () => {
    const server = await start()
    submitPassword()
    await waitFor(() => hasText('今のパスワードを入れてください。'))
    typePasswords(oldPassword, '')
    submitPassword()
    await waitFor(() => hasText('新しいパスワードを入れてください。'))
    typePasswords('', newPassword)
    submitPassword()
    await waitFor(() => hasText('今のパスワードを入れてください。'))
    await settle()
    expect(sent(server)).toEqual([])
  })

  it.each(['やめる', '閉じる', 'Escape'])('入れかけで %s：確かめを出さずに捨てる。開き直しても残っていない。［やめる］の後のフォーカスは［パスワードを変える］', async (how) => {
    const server = await start()
    typePasswords(oldPassword, newPassword)
    if (how === 'Escape') fireEvent.keyDown(nextField(), { key: 'Escape' })
    else press(account(), how)
    if (how === 'やめる') {
      await waitFor(() => expect(document.activeElement).toBe(openPasswordButton()))
      expect(within(account()).queryByLabelText('今のパスワード')).toBeNull()
    } else {
      await noDialog()
      expect(document.activeElement).toBe(accountButton())
    }
    nothingLeft(server, `${how}の後`)
    if (how !== 'やめる') await openAccount()
    if (openPasswordButton() !== null) await openPassword()
    expect([currentField().value, nextField().value]).toEqual(['', ''])
    expect(sent(server)).toEqual([])
  })
})

describe('変える（6）：結果ごとの文と、秘密の値が残らないこと', () => {
  it('204：完了の文を節のあった場所に出し、フォーカスを移す。節は閉じ、［パスワードを変える］が戻る。送った中身は2つの値だけで、利用者の申告が付く', async () => {
    const server = await start()
    typePasswords(oldPassword, newPassword)
    submitPassword()
    await says('完了', done)
    expect(sent(server)).toEqual([{ currentPassword: oldPassword, newPassword }])
    expect(callsTo(server, 'POST', passwordPath)[0]!.headers.get('X-Zero-Screen-User')).toBe('kakuu/dr-ichiro')
    expect(server.password).toBe(newPassword)
    await waitFor(() => expect(textOf(document.activeElement)).toContain(squeeze('パスワードを変えました（08:53）。')))
    expect(within(account()).queryByLabelText('今のパスワード')).toBeNull()
    expect(openPasswordButton()).not.toBeNull()
    nothingLeft(server, '変えた後')
  })

  it('送信中：「変えています…」。欄は送ってすぐ空になる。［閉じる］と Esc を受けず、もう一度押しても1回しか送らない', async () => {
    const server = await start()
    const held = holder()
    once(server, 'POST', passwordPath, held.hold)
    typePasswords(oldPassword, newPassword)
    submitPassword()
    await waitFor(() => expect(textOf(changeButton())).toBe('変えています…'))
    nothingLeft(server, '送信中')
    fireEvent.click(changeButton())
    fireEvent.click(within(account()).getByRole('button', { name: '閉じる' }))
    fireEvent.keyDown(account(), { key: 'Escape' })
    await settle()
    expect(account()).toBeTruthy()
    await held.deliver(server.answer)
    await says('完了', done)
    expect(sent(server)).toHaveLength(1)
  })

  it.each<[string, (server: AccountServer) => void, [string, string], string]>([
    ['403（今のパスワードが違う）', () => undefined, [wrongPassword, newPassword], refused],
    ['403（失敗が続いてロック中。正しく入れても同じ文）', (s) => { s.failures = 5 }, [oldPassword, newPassword], refused],
    ['400 で newPassword の誤り', (s) => once(s, 'POST', passwordPath, () => reply({ title: 'One or more validation errors occurred.', status: 400, errors: { newPassword: ['利用者IDを含めないでください。'] } }, 400)), [oldPassword, newPassword], badNext],
    ['別の 400（偽造リクエスト対策。errors がない）', (s) => once(s, 'POST', passwordPath, () => reply({ title: '要求を受け付けられませんでした（偽造リクエスト対策のトークンが正しくありません）', status: 400 }, 400)), [oldPassword, newPassword], otherRefusal],
    ['応答がない（変わっていない）', (s) => once(s, 'POST', passwordPath, offline), [oldPassword, newPassword], uncertain],
    ['応答がない（サーバーでは変わっていた）', (s) => once(s, 'POST', passwordPath, processedOnly(s)), [oldPassword, newPassword], uncertain],
    ['5xx', (s) => once(s, 'POST', passwordPath, () => failed(500)), [oldPassword, newPassword], uncertain],
  ])('%s：決まった文を［変える］のすぐ上に出し、両方の欄は空、フォーカスは「今のパスワード」。入れたものは残らず、勝手に送り直さない', async (_, arrange, typed, text) => {
    const server = await start()
    arrange(server)
    typePasswords(...typed)
    submitPassword()
    await waitFor(() => expect([...noticeTexts('エラー'), ...noticeTexts('注意')]).toContain(squeeze(text)))
    expect(noticeTexts('完了')).toEqual([])
    expect([currentField().value, nextField().value]).toEqual(['', ''])
    await waitFor(() => expect(document.activeElement).toBe(currentField()))
    expect(sent(server)).toHaveLength(1)
    nothingLeft(server, '失敗の後')
    // 文は、欄の後・［変える］の前にある
    const said = Array.from(account().querySelectorAll('strong')).find((s) => textOf(s.parentElement).includes(squeeze(text)))!
    expect(nextField().compareDocumentPosition(said) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(said.compareDocumentPosition(changeButton()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it('403：セッションを問い直す。「今のパスワードが違います」と言い切らず、「入力は残っています」と書かない。入れ直せば変えられ、失敗の文は消える', async () => {
    const server = await start()
    typePasswords(wrongPassword, newPassword)
    submitPassword()
    await waitFor(() => hasText(refused))
    expect(spies.onForbidden).toHaveBeenCalled()
    expect(spies.onUnauthorized, '403 で、ログインが終わったことにしない').not.toHaveBeenCalled()
    hasNoText('今のパスワードが違います', '入力は残っています')
    typePasswords(oldPassword, newPassword)
    submitPassword()
    await says('完了', done)
    hasNoText(refused)
    expect(sent(server)).toHaveLength(2)
  })

  it('401：ログイン画面へ（今の流れ）。変えた・変えられなかったのどちらも書かない', async () => {
    const server = await start()
    once(server, 'POST', passwordPath, () => reply({ status: 401 }, 401))
    typePasswords(oldPassword, newPassword)
    submitPassword()
    await waitFor(() => expect(spies.onUnauthorized).toHaveBeenCalled())
    hasNoText('パスワードを変えました', 'パスワードを変えられ')
    nothingLeft(server, '401 の後')
  })

  it('応答を待つ間に画面が消えたら（ロックなど）、その後は何も送らず、セッションも問い直さない', async () => {
    const server = serveAccount([])
    const view = show(asIchiro)
    await settle()
    await openAccount()
    await openPassword()
    const held = holder()
    once(server, 'POST', passwordPath, held.hold)
    typePasswords(wrongPassword, newPassword)
    submitPassword()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    view.unmount()
    const before = server.calls.length
    await held.deliver(server.answer)
    expect(server.calls.slice(before)).toEqual([])
    expect(spies.onForbidden).not.toHaveBeenCalled()
    nothingLeft(server, '画面が消えた後')
  })

  it('知らせの記録の結果と、パスワードの結果は、互いに消し合わない', async () => {
    const server = await start()
    typePasswords(wrongPassword, newPassword)
    submitPassword()
    await waitFor(() => hasText(refused))
    fireEvent.click(within(account()).getByRole('button', { name: 'この日の1件を確かめたと記録する' }))
    await says('完了', '2026/12/25（金）の1件を確かめたと記録しました（08:53）。')
    hasText(refused)
    expect(sent(server)).toHaveLength(1)
  })
})

describe('App：403 の後にセッションを問い直したら、ロック中・別の利用者だった', () => {
  const sessionBody = (userId = 'dr-ichiro') => ({ ...asIchiro, userId, displayName: userId === 'dr-ichiro' ? '架空 一郎' : '架空 花子' })
  let held: Record<string, unknown> = {}
  const fresh = vi.fn()
  afterEach(() => fresh.mockReset())
  async function openInApp(): Promise<AccountServer> {
    const server = serveAccount([reset('18:20')])
    held = sessionBody()
    const normal = server.first
    server.first = (call) => {
      if (call.path === '/api/auth/session') return reply(held)
      if (call.path === '/api/auth/login') {
        held = sessionBody()
        return reply(held)
      }
      return call.path === '/api/auth/lock' || call.path === '/api/auth/activity' ? reply(null, 204) : normal(call)
    }
    render(<App reloadPage={fresh} />)
    await screen.findByRole('region', { name: '開いている患者' })
    await openAccount()
    await openPassword()
    typePasswords(oldPassword, newPassword)
    return server
  }

  it('ロック中：ロック画面に移り、対話も入れたものも残らない。再認証の後も対話は閉じていて、開き直した欄は空', async () => {
    const server = await openInApp()
    once(server, 'POST', passwordPath, () => reply({ status: 403 }, 403))
    held = { locked: true, userId: 'dr-ichiro', tenantCode: 'kakuu' }
    submitPassword()
    const lock = await screen.findByRole('dialog', { name: '画面ロック' })
    expect(screen.queryByRole('dialog', { name: '自分のアカウント' })).toBeNull()
    nothingLeft(server, 'ロックの後')
    fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
    fireEvent.click(within(lock).getByRole('button', { name: '再認証' }))
    await screen.findByRole('region', { name: '開いている患者' })
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    await openAccount()
    await openPassword()
    expect([currentField().value, nextField().value]).toEqual(['', ''])
    nothingLeft(server, '解いた後')
  })

  it('別のタブで別の利用者がログインしていた（401 session-user-mismatch）：この画面を終え、知らせもパスワードも残らない。後の利用者の知らせは読まない', async () => {
    const server = await openInApp()
    held = sessionBody('ns-hanako')
    once(server, 'POST', passwordPath, () => reply({ type: 'urn:zero:problem:session-user-mismatch', status: 401 }, 401))
    const before = server.calls.length
    submitPassword()
    await screen.findByLabelText('利用者ID')
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    hasNoText('架空 守（mamoru）', '架空 花子')
    nothingLeft(server, '利用者が替わった後')
    expect(server.calls.slice(before).filter((c) => c.path.startsWith('/api/auth/notices')).map((c) => c.path)).toEqual([])
  })
})

describe('職員の画面（SM2）の自分の行から、ここへ案内する（20.8・21.8）', () => {
  it('「パスワードは帯の［自分のアカウント］で変えます。」を、自分の画面にだけ出す。その名前のボタンが帯1にある', async () => {
    serve()
    await openList()
    await openStaff('kanriko', '架空 管理子')
    const guide = squeeze('自分のものは、ここでは変えられません。パスワードは帯の［自分のアカウント］で変えます。認証アプリは別の管理者に頼んでください。')
    expect(textOf(await card('ログインに使うもの'))).toContain(guide)
    expect(textOf(accountButton())).toBe('自分のアカウント')
    press(screen.getByRole('main'), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    await openStaff('mamoru', '架空 守')
    await card('ログインに使うもの')
    hasNoText('パスワードは帯の［自分のアカウント］で変えます。')
  })
})
