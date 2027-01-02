// 認証の画面側の補足の試験（#83、実装担当が追加）。サーバーの状態（ロック中・新しいパスワードが要る）に画面が従うこと、
// ログインで送る中身（医療機関コード・ワンタイムコード・偽造リクエスト対策のトークン）を確かめる。架空のデータだけを使う。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 太郎',
  tenantCode: 'kakuu-01',
  roles: ['physician'],
  permissions: [],
  idleTimeoutSeconds: 300, environment: null,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type Call = { method: string; url: string; headers: Record<string, string>; body: unknown }

function stubServer(routes: Record<string, () => Response>) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const method = (init?.method ?? 'GET').toUpperCase()
      const url = String(input)
      calls.push({
        method,
        url,
        headers: (init?.headers ?? {}) as Record<string, string>,
        body: typeof init?.body === 'string' ? JSON.parse(init.body) : undefined,
      })
      const route = routes[`${method} ${url}`]
      return route ? route() : new Response('', { status: 404 })
    }),
  )
  return calls
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  document.cookie = 'XSRF-TOKEN=kakuu-token-01; path=/'
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
})

describe('#83 NFR-012 の1 再読み込みしてもサーバーのロックに従う', () => {
  it('サーバーがロック中と答えると、業務画面を出さずにロック画面を出し、利用者IDだけを出す', async () => {
    stubServer({ 'GET /api/auth/session': () => json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }) })

    render(<App />)

    expect(await screen.findByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.getByRole('dialog', { name: '画面ロック' }).textContent).toContain('test-user-01')
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('ロック画面の再認証は、医療機関コード・利用者ID・パスワード・ワンタイムコードとトークンを送り、成功すると業務画面に戻る', async () => {
    const calls = stubServer({
      'GET /api/auth/session': () => json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }),
      'POST /api/auth/login': () => json(session),
      'GET /api/system/status': () => json({ status: 'ok' }),
    })
    render(<App />)
    await screen.findByRole('dialog', { name: '画面ロック' })

    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.change(screen.getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: '再認証' }))

    expect(await screen.findByRole('region', { name: '開いている患者' })).toBeTruthy()
    const login = calls.find((c) => c.url === '/api/auth/login')
    expect(login?.body).toEqual({ tenantCode: 'kakuu-01', userId: 'test-user-01', password: 'dummy-password-for-test', secondFactorCode: '123456' })
    expect(login?.headers['X-XSRF-TOKEN']).toBe('kakuu-token-01')
  })

  it('「別の利用者でログインする」でログアウトのAPIが失敗したら、ロック画面のまま知らせる（終えたことを確かめないまま移らない）', async () => {
    stubServer({
      'GET /api/auth/session': () => json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }),
      'POST /api/auth/logout': () => new Response('', { status: 500 }),
    })
    render(<App />)
    await screen.findByRole('dialog', { name: '画面ロック' })

    fireEvent.click(screen.getByRole('button', { name: '別の利用者でログインする' }))

    expect(await screen.findByRole('alert')).toBeTruthy()
    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByLabelText('利用者ID')).toBeNull()
  })
})

describe('#83 NFR-002 の1 ログインの入力', () => {
  it('ログイン画面は、医療機関コード・利用者ID・パスワード・ワンタイムコードとトークンを送る', async () => {
    const calls = stubServer({
      'GET /api/auth/session': () => new Response('', { status: 401 }),
      'POST /api/auth/login': () => new Response('', { status: 401 }),
    })
    render(<App />)

    fireEvent.change(await screen.findByLabelText('医療機関コード'), { target: { value: 'kakuu-01' } })
    fireEvent.change(screen.getByLabelText('利用者ID'), { target: { value: 'test-user-01' } })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.change(screen.getByLabelText('ワンタイムコード'), { target: { value: '654321' } })
    fireEvent.click(screen.getByRole('button', { name: 'ログイン' }))

    expect(await screen.findByRole('alert')).toBeTruthy()
    const login = calls.find((c) => c.url === '/api/auth/login')
    expect(login?.body).toEqual({ tenantCode: 'kakuu-01', userId: 'test-user-01', password: 'dummy-password-for-test', secondFactorCode: '654321' })
    expect(login?.headers['X-XSRF-TOKEN']).toBe('kakuu-token-01')
    expect((screen.getByLabelText('ワンタイムコード') as HTMLInputElement).value).toBe('')
  })
})

describe('#83 NFR-006 の2 再設定の後は、新しいパスワードを決めるまで業務画面に進まない', () => {
  it('サーバーが新しいパスワードが要ると答えると、その画面だけを出し、変更が通ると業務画面に進む', async () => {
    let changed = false
    const calls = stubServer({
      'GET /api/auth/session': () =>
        changed ? json(session) : json({ passwordChangeRequired: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }, 403),
      'POST /api/auth/password': () => {
        changed = true
        return new Response(null, { status: 204 })
      },
      'GET /api/system/status': () => json({ status: 'ok' }),
    })
    render(<App />)

    fireEvent.change(await screen.findByLabelText('いまのパスワード（管理者から伝えられた仮の値）'), { target: { value: 'kakuutemp234' } })
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
    fireEvent.change(screen.getByLabelText('新しいパスワード'), { target: { value: 'dummy-new-password-1' } })
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '変更する' }))
    })

    expect(await screen.findByRole('region', { name: '開いている患者' })).toBeTruthy()
    expect(calls.find((c) => c.url === '/api/auth/password')?.body).toEqual({ currentPassword: 'kakuutemp234', newPassword: 'dummy-new-password-1' })
  })
})
