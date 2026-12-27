// #824 認証まわりの画面の載せ替え：失敗した後のフォーカスの行き先（PR #564 の画面の確認の申し送り）、送信中に押せないもの、
// お知らせの読み上げ、知らせの文（画面の設計の3・4節）。架空のデータだけを使う。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ChangePasswordScreen, changePasswordFailedMessage, passwordChangedButNotOpenedMessage } from './ChangePasswordScreen'
import { LockScreen, switchUserFailedMessage } from './LockScreen'
import { LoginScreen } from './LoginScreen'
import { loginFailedMessage, loginUnavailableMessage, reauthFailedMessage, tooManyRequestsMessage } from './loginMessages'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Answer = () => Response | Promise<Response>

/** ログイン・パスワードの変更の応答と、その後の状態の問い合わせの応答を決める。 */
function stubServer(post: Answer, session: Answer = () => new Response('', { status: 401 })) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => (String(input) === '/api/auth/session' ? session() : post())),
  )
}

/** 応答を後から返す。 */
function deferred() {
  let resolve: (r: Response) => void = () => {}
  const promise = new Promise<Response>((r) => {
    resolve = r
  })
  return { answer: () => promise, resolve: (status: number) => act(async () => resolve(new Response('', { status }))) }
}

const field = (label: string | RegExp) => screen.getByLabelText(label) as HTMLInputElement
const type = (label: string | RegExp, value: string) => fireEvent.change(field(label), { target: { value } })
const button = (name: string) => screen.getByRole('button', { name }) as HTMLButtonElement
const alertText = async () => (await screen.findByRole('alert')).textContent

/** ボタンを押す。本物のブラウザは、押せなくなったボタンからフォーカスを body に落とすので、それも再現する。 */
function press(name: string) {
  const target = button(name)
  target.focus()
  fireEvent.click(target)
  target.blur()
}

/** 欄で Enter を押して送る。 */
function enterIn(input: HTMLInputElement) {
  input.focus()
  fireEvent.submit(input.closest('form') as HTMLFormElement)
}

function renderLogin() {
  render(<LoginScreen onLoggedIn={() => {}} />)
  type('利用者ID', 'test-user-01')
  type('パスワード', 'Kakuu-Pass-824')
  type('ワンタイムコード', '000000')
}

function renderLock(onSwitchUser: () => Promise<void> = async () => {}) {
  render(<LockScreen user={{ userId: 'test-user-01', tenantCode: 'kakuu-01' }} reason="idle" onUnlocked={() => {}} onPasswordChangeRequired={() => {}} onSwitchUser={onSwitchUser} />)
  type('パスワード', 'Kakuu-Pass-824')
  type('ワンタイムコード', '000000')
}

function renderChange() {
  render(<ChangePasswordScreen user={{ userId: 'test-user-01' }} onChanged={() => {}} onUnauthorized={() => {}} onUserSwitched={() => {}} />)
  type(/いまのパスワード/, 'Kakuu-Pass-824')
  type('新しいパスワード', 'Kakuu-Pass-825')
}

const failures = [
  [401, loginFailedMessage, reauthFailedMessage],
  [429, tooManyRequestsMessage(null), tooManyRequestsMessage(null)],
  [500, loginUnavailableMessage, loginUnavailableMessage],
] as const

describe('#824 失敗した後のフォーカス', () => {
  it.each(failures)('ログイン（%i）：ボタンを押して失敗すると、パスワードの欄へ移る', async (status, message) => {
    stubServer(() => new Response('', { status }))
    renderLogin()
    press('ログイン')
    expect(await alertText()).toBe(`エラー${message}`)
    expect(document.activeElement).toBe(field('パスワード'))
    expect(button('ログイン').disabled).toBe(false)
  })

  it('ログイン：ワンタイムコードの欄で Enter を押して失敗しても、パスワードの欄へ移る', async () => {
    stubServer(() => new Response('', { status: 401 }))
    renderLogin()
    enterIn(field('ワンタイムコード'))
    await alertText()
    expect(document.activeElement).toBe(field('パスワード'))
  })

  it.each(failures)('ロックの再認証（%i）：ボタンを押して失敗すると、パスワードの欄へ移る', async (status, _, message) => {
    stubServer(() => new Response('', { status }))
    renderLock()
    press('再認証')
    expect(await alertText()).toBe(`エラー${message}`)
    expect(document.activeElement).toBe(field('パスワード'))
  })

  it('ロックの再認証：ワンタイムコードの欄で Enter を押して失敗しても、パスワードの欄へ移る', async () => {
    stubServer(() => new Response('', { status: 401 }))
    renderLock()
    enterIn(field('ワンタイムコード'))
    await alertText()
    expect(document.activeElement).toBe(field('パスワード'))
  })

  it('ロックの切り替えの失敗：［別の利用者でログインする］へ戻し、押すボタンを名指しする', async () => {
    renderLock(async () => {
      throw new Error('failed')
    })
    press('別の利用者でログインする')
    expect(await alertText()).toBe(`エラー${switchUserFailedMessage}`)
    expect(document.activeElement).toBe(button('別の利用者でログインする'))
  })

  it.each([
    ['ボタン', () => press('変更する')],
    ['最後の欄の Enter', () => enterIn(field('新しいパスワード'))],
  ])('パスワードの変更の失敗（%s）：いまのパスワードの欄へ移る', async (_, send) => {
    stubServer(() => new Response('', { status: 400 }))
    renderChange()
    send()
    expect(await alertText()).toBe(`エラー${changePasswordFailedMessage}`)
    expect(document.activeElement).toBe(field(/いまのパスワード/))
  })

  it.each([
    ['状態の問い合わせの失敗', () => new Response('', { status: 500 })],
    ['ロック中の答え', () => new Response(JSON.stringify({ locked: true, userId: 'test-user-01' }), { status: 200 })],
  ])('変更は成功したが業務画面を開けない（%s）：「変更できませんでした」と言わず、知らせへ移る', async (_, session) => {
    stubServer(() => new Response(null, { status: 204 }), session)
    renderChange()
    press('変更する')
    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toBe(`エラー${passwordChangedButNotOpenedMessage}`)
    expect(document.activeElement).toBe(alert.parentElement)
  })

  it('待つ間に別の欄へ移っていたら、フォーカスを奪わない', async () => {
    const response = deferred()
    stubServer(response.answer)
    renderLogin()
    press('ログイン')
    field('利用者ID').focus()
    await response.resolve(401)
    await alertText()
    expect(document.activeElement).toBe(field('利用者ID'))
  })

  it('コードの欄で Enter の後、同じ欄に書き始めていたら、フォーカスを奪わない', async () => {
    const response = deferred()
    stubServer(response.answer)
    renderLogin()
    enterIn(field('ワンタイムコード'))
    type('ワンタイムコード', '1')
    await response.resolve(401)
    await alertText()
    expect(document.activeElement).toBe(field('ワンタイムコード'))
  })
})

describe('#824 ロック画面の送信中', () => {
  it('再認証の送信中は［別の利用者でログインする］も押せず、押してもログアウトしない（失敗の知らせが出た状態から送り直す）', async () => {
    const onSwitchUser = vi.fn(async () => {})
    stubServer(() => new Response('', { status: 401 }))
    renderLock(onSwitchUser)
    press('再認証')
    await alertText()

    const response = deferred()
    stubServer(response.answer)
    type('パスワード', 'Kakuu-Pass-824')
    press('再認証')
    expect(button('再認証しています…').disabled).toBe(true)
    expect(button('別の利用者でログインする').disabled).toBe(true)
    fireEvent.click(button('別の利用者でログインする'))
    expect(onSwitchUser).not.toHaveBeenCalled()
    await response.resolve(401)
    expect(button('別の利用者でログインする').disabled).toBe(false)
  })

  it('切り替えの送信中は［再認証］も押せない', () => {
    renderLock(() => new Promise<void>(() => {}))
    press('別の利用者でログインする')
    expect(button('ログアウトしています…').disabled).toBe(true)
    expect(button('再認証').disabled).toBe(true)
  })
})

describe('#824 製品名とお知らせ', () => {
  it('ロック画面にも製品名が出る。ダイアログの外に置く（UI-2-8）', () => {
    renderLock()
    const product = screen.getByText('ZERO（試作・架空データ専用）')
    expect(screen.getByRole('dialog', { name: '画面ロック' }).contains(product)).toBe(false)
  })

  it('お知らせがなければ、読み上げの空の要素を置かない（UI-6-8）', () => {
    render(<LoginScreen onLoggedIn={() => {}} />)
    expect(screen.queryByRole('status')).toBeNull()
  })
})
