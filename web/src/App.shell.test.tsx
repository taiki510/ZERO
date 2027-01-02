// 受入条件（#93）：ログイン画面（NFR-001・NFR-012 の画面側）、すべての業務画面の患者の領域。
// 認証の処理そのものは #83（T-11）。ここでは画面の動きだけを、偽の fetch で確かめる。
//
// 【実装前の受入テスト】設計メモがないため、次のAPIと文言を仮定している（#83 の設計と食い違えば直す）。
//   - GET  /api/auth/session ：ログイン済みなら 200 と
//       { userId, displayName, roles: string[]（#185 で足した）, permissions: string[], idleTimeoutSeconds: number }、未ログインは 401。
//   - POST /api/auth/login   ：body { userId, password }。成功 200（session と同じ形）、失敗 401。
//   - ログイン画面：ラベル「利用者ID」「パスワード」、ボタン「ログイン」。失敗時は role="alert"。
//   - ロック画面：role="dialog"、アクセシブル名「画面ロック」。パスワード欄とボタン「再認証」を持つ。
//   - 業務画面の入口：`<App />`。ログイン後は region「開いている患者」が出る。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  roles: ['physician'],
  permissions: ['test.read'],
  idleTimeoutSeconds: 300, environment: null,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

/** 未ログインから始め、ログインに成功すると session を返す偽のAPI。呼び出しを記録する。 */
function stubApi(options: { loginOk?: boolean; loggedIn?: boolean } = {}) {
  let loggedIn = options.loggedIn ?? false
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    if (url === '/api/auth/session') return loggedIn ? json(session) : new Response('', { status: 401 })
    if (url === '/api/auth/login' && method === 'POST') {
      if (options.loginOk === false) return new Response('', { status: 401 })
      loggedIn = true
      return json(session)
    }
    if (url === '/api/system/status') {
      return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    }
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

async function logIn() {
  fireEvent.change(await screen.findByLabelText('利用者ID'), { target: { value: 'test-user-01' } })
  fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
  fireEvent.click(screen.getByRole('button', { name: 'ログイン' }))
}

async function idleUntilLocked() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
  })
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('ログイン画面（#93 受入条件1、NFR-001）', () => {
  it('未ログインのとき、ログイン画面だけが出て、業務画面と患者の領域は出ない', async () => {
    stubApi()
    render(<App />)

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(screen.getByLabelText('パスワード')).toBeTruthy()
    expect(screen.getByRole('button', { name: 'ログイン' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('パスワード欄は入力が見えない種類（type=password）である', async () => {
    stubApi()
    render(<App />)

    expect((await screen.findByLabelText('パスワード')).getAttribute('type')).toBe('password')
  })

  it('ログインに失敗すると、理由を詳しく出さずに失敗を知らせ、業務画面には進まない', async () => {
    stubApi({ loginOk: false })
    render(<App />)
    await logIn()

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).not.toContain('パスワードが違')
    expect(alert.textContent).not.toContain('存在しません')
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('ログインに成功すると業務画面に進み、パスワード欄は消える', async () => {
    stubApi()
    render(<App />)
    await logIn()

    expect(await screen.findByRole('region', { name: '開いている患者' })).toBeTruthy()
    expect(screen.queryByLabelText('パスワード')).toBeNull()
  })

  it('すでにログイン済み（Cookie が有効）なら、ログイン画面を出さず業務画面を出す', async () => {
    stubApi({ loggedIn: true })
    render(<App />)

    expect(await screen.findByRole('region', { name: '開いている患者' })).toBeTruthy()
    expect(screen.queryByLabelText('パスワード')).toBeNull()
  })

  it('パスワードをブラウザの保存領域（localStorage・sessionStorage）に書かない', async () => {
    stubApi()
    render(<App />)
    await logIn()
    await screen.findByRole('region', { name: '開いている患者' })

    const stored = JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage })
    expect(stored).not.toContain('dummy-password-for-test')
  })
})

describe('業務画面の患者の領域（#93 受入条件2）', () => {
  it('ログイン直後（患者を開いていない）は、「患者を開いていません」と出る（#88 で UI-3-3 の文に直した）', async () => {
    stubApi({ loggedIn: true })
    render(<App />)

    const region = await screen.findByRole('region', { name: '開いている患者' })
    expect(region.textContent).toContain('患者を開いていません')
  })
})

describe('離席時の自動ロックの画面の動き（#93 受入条件1、NFR-012 の1・4の画面側）', () => {
  it('設定した時間、操作がないと、業務画面の内容が消え、ロック画面が出る', async () => {
    stubApi({ loggedIn: true })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    await idleUntilLocked()

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('設定した時間より前はロックされない', async () => {
    stubApi({ loggedIn: true })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    await act(async () => {
      await vi.advanceTimersByTimeAsync((session.idleTimeoutSeconds - 10) * 1000)
    })

    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
  })

  it('操作（キー入力）があると、ロックまでの時間が数え直される', async () => {
    stubApi({ loggedIn: true })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    await act(async () => {
      await vi.advanceTimersByTimeAsync((session.idleTimeoutSeconds - 10) * 1000)
    })
    fireEvent.keyDown(document.body, { key: 'a' })
    await act(async () => {
      await vi.advanceTimersByTimeAsync(60 * 1000)
    })

    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
  })

  it('ロック中は、キー入力やマウス移動があっても、再認証するまでロックは解けない', async () => {
    stubApi({ loggedIn: true })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await idleUntilLocked()

    fireEvent.keyDown(document.body, { key: 'Enter' })
    fireEvent.mouseMove(document.body)

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('同じ利用者が再認証すると、ロックが解けて業務画面に戻る', async () => {
    const fetchMock = stubApi({ loggedIn: true })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await idleUntilLocked()

    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.click(screen.getByRole('button', { name: '再認証' }))

    expect(await screen.findByRole('region', { name: '開いている患者' })).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    const loginCalls = fetchMock.mock.calls.filter(([url]) => String(url) === '/api/auth/login')
    expect(loginCalls).toHaveLength(1)
  })

  it('再認証に失敗すると、ロックは解けない', async () => {
    stubApi({ loggedIn: true, loginOk: false })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await idleUntilLocked()

    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'wrong-dummy-password' } })
    fireEvent.click(screen.getByRole('button', { name: '再認証' }))

    expect(await screen.findByRole('alert')).toBeTruthy()
    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('サーバーがセッション失効（401）を返したら、画面もログイン画面かロック画面になる（時間の判断はサーバーが正）', async () => {
    let expired = false
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return expired ? new Response('', { status: 401 }) : json(session)
        return expired ? new Response('', { status: 401 }) : json({ status: 'ok' })
      }),
    )
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    expired = true
    await idleUntilLocked()

    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })
})
