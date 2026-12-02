// PR #115（#83）のレビューを受けて足した画面側の試験（実装担当）。架空のデータだけを使う。
// - コードレビュー必須1：ロック画面の再認証は、サーバーのセッションが失効した後でも、トークンを取り直して通る
// - コードレビュー2回目の必須1：同じ原因の兄弟の経路「別の利用者でログインする」（ログアウト）も、トークンを取り直して通る
// - 臨床安全レビュー必須1：入力などの操作が続く間は、間隔を空けてサーバーに知らせ、サーバーの無操作の時刻を進める
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 太郎',
  tenantCode: 'kakuu-01',
  permissions: [],
  idleTimeoutSeconds: 300,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type Call = { method: string; url: string; token: string | undefined }

function stubServer(route: (method: string, url: string, token: string | undefined) => Response) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const method = (init?.method ?? 'GET').toUpperCase()
      const url = String(input)
      const token = (init?.headers as Record<string, string> | undefined)?.['X-XSRF-TOKEN']
      calls.push({ method, url, token })
      return route(method, url, token)
    }),
  )
  return calls
}

function setToken(value: string) {
  document.cookie = `XSRF-TOKEN=${value}; path=/`
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  setToken('kakuu-token-01')
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
})

describe('#83 NFR-012 の1 ロック画面の再認証は、サーバーのセッションが失効した後でも通る（コードレビュー必須1）', () => {
  it('ログインを送る前にセッションを問い合わせてトークンを取り直し、新しいトークンで送る', async () => {
    // 最初はロック中。その後サーバーのセッションが失効し、問い合わせると 401 と新しい（匿名の）トークンが渡る。
    // サーバーは、前のセッションのトークンのままのログインを 400 にする。
    let expired = false
    const calls = stubServer((method, url, token) => {
      if (method === 'GET' && url === '/api/auth/session') {
        if (!expired) return json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' })
        setToken('kakuu-token-02')
        return new Response('', { status: 401 })
      }
      if (method === 'POST' && url === '/api/auth/login') {
        return token === 'kakuu-token-02' ? json(session) : new Response('', { status: 400 })
      }
      if (url === '/api/system/status') return json({ status: 'ok' })
      return new Response(null, { status: 204 })
    })
    render(<App />)
    await screen.findByRole('dialog', { name: '画面ロック' })
    expired = true

    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.change(screen.getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
    fireEvent.click(screen.getByRole('button', { name: '再認証' }))

    expect(await screen.findByRole('region', { name: '開いている患者' })).toBeTruthy()
    const loginIndex = calls.findIndex((c) => c.url === '/api/auth/login')
    expect(calls[loginIndex - 1]).toMatchObject({ method: 'GET', url: '/api/auth/session' })
    expect(calls.filter((c) => c.url === '/api/auth/login')).toHaveLength(1)
  })
})

describe('#83 NFR-012 の3 ロック画面の「別の利用者でログインする」は、サーバーのセッションが失効した後でも通る（コードレビュー2回目の必須1）', () => {
  it('ログアウトを送る前にセッションを問い合わせてトークンを取り直し、新しいトークンで送ってからログイン画面に移る', async () => {
    // 最初はロック中。その後サーバーのセッションが失効し、問い合わせると 401 と新しい（匿名の）トークンが渡る。
    // サーバーは、前のセッションのトークンのままのログアウトを 400 にする（ログアウトは認証なしで受け付けるため）。
    let expired = false
    const calls = stubServer((method, url, token) => {
      if (method === 'GET' && url === '/api/auth/session') {
        if (!expired) return json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' })
        setToken('kakuu-token-02')
        return new Response('', { status: 401 })
      }
      if (method === 'POST' && url === '/api/auth/logout') {
        return token === 'kakuu-token-02' ? new Response(null, { status: 204 }) : new Response('', { status: 400 })
      }
      if (url === '/api/system/status') return json({ status: 'ok' })
      return new Response(null, { status: 204 })
    })
    render(<App />)
    await screen.findByRole('dialog', { name: '画面ロック' })
    expired = true

    fireEvent.click(screen.getByRole('button', { name: '別の利用者でログインする' }))

    expect(await screen.findByRole('button', { name: 'ログイン' })).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    const logoutCalls = calls.filter((c) => c.url === '/api/auth/logout')
    expect(logoutCalls).toEqual([{ method: 'POST', url: '/api/auth/logout', token: 'kakuu-token-02' }])
    const logoutIndex = calls.findIndex((c) => c.url === '/api/auth/logout')
    expect(calls[logoutIndex - 1]).toMatchObject({ method: 'GET', url: '/api/auth/session' })
  })
})

describe('#83 NFR-012 入力が続く間はサーバーのセッションを失効させない（臨床安全レビュー必須1）', () => {
  function stubActive(activity: () => Response = () => new Response(null, { status: 204 })) {
    return stubServer((method, url) => {
      if (method === 'GET' && url === '/api/auth/session') return json(session)
      if (url === '/api/system/status') return json({ status: 'ok' })
      if (method === 'POST' && url === '/api/auth/activity') return activity()
      return new Response(null, { status: 204 })
    })
  }

  const activityCalls = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url === '/api/auth/activity')

  it('キー入力があるとトークンを付けて操作を知らせ、続く入力では間隔（自動ロックの5分の1、60秒まで）を空ける', async () => {
    const calls = stubActive()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    // 画面が出た直後は、操作の監視を始める処理（React の副作用）がまだ終わっていないことがある。
    // 負荷が高いと、最初のキー入力が監視の開始より先に来て取りこぼされ、「最初の入力ですぐ知らせる」の
    // 時刻が10秒ずれて2回目が間隔に届かなかった（#128）。副作用を終えさせてから入力する。
    await act(async () => {})

    await act(async () => {
      fireEvent.keyDown(window, { key: 'a' })
      fireEvent.keyDown(window, { key: 'b' })
      await vi.advanceTimersByTimeAsync(10_000)
      fireEvent.keyDown(window, { key: 'c' })
    })
    expect(activityCalls(calls)).toHaveLength(1)
    expect(activityCalls(calls)[0]?.token).toBe('kakuu-token-01')

    await act(async () => {
      await vi.advanceTimersByTimeAsync(50_000)
      fireEvent.keyDown(window, { key: 'd' })
    })
    expect(activityCalls(calls)).toHaveLength(2)
  })

  it('入力を続けている限り、自動ロックの時間を過ぎても画面はロックせず、その間サーバーに知らせ続ける', async () => {
    const calls = stubActive()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    for (let i = 0; i < 12; i++) {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(60_000)
        fireEvent.keyDown(window, { key: 'x' })
      })
    }

    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    expect(activityCalls(calls).length).toBeGreaterThanOrEqual(12)
  })

  it('知らせたときにサーバーが失効と答えたら（401）、ログイン画面にする', async () => {
    stubActive(() => new Response('', { status: 401 }))
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    // 画面が出た直後は、操作の監視を始める処理（React の副作用）がまだ終わっていないことがある。
    // 負荷が高いと、最初のキー入力が監視の開始より先に来て取りこぼされ、「最初の入力ですぐ知らせる」の
    // 時刻が10秒ずれて2回目が間隔に届かなかった（#128）。副作用を終えさせてから入力する。
    await act(async () => {})

    await act(async () => {
      fireEvent.keyDown(window, { key: 'a' })
    })

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('自動ロックの時間を過ぎた後の最初の操作ではロックし、サーバーに操作を知らせない（ロックの確認で期限を延ばさない）', async () => {
    const calls = stubActive()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    vi.setSystemTime(Date.now() + session.idleTimeoutSeconds * 1000 + 1000)
    act(() => {
      fireEvent.mouseMove(window)
    })

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(activityCalls(calls)).toHaveLength(0)
  })

  it('ロック画面の間は、操作してもサーバーに知らせない', async () => {
    const calls = stubServer((method, url) => {
      if (method === 'GET' && url === '/api/auth/session') return json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' })
      return new Response(null, { status: 204 })
    })
    render(<App />)
    await screen.findByRole('dialog', { name: '画面ロック' })

    await act(async () => {
      fireEvent.keyDown(window, { key: 'a' })
      fireEvent.mouseMove(window)
    })

    expect(activityCalls(calls)).toHaveLength(0)
  })
})
