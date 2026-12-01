// ロックの強制をサーバーに置く画面側の受入テスト（#83、実装前）。web-shell.md 2.1・3節の必須事項1・2。
// describe の名前の先頭 [Pending] は、実装前の受入テストの印（.NET 側の Trait("Status", "Pending") と同じ。CIで外すかはPMの指示）。
// サーバー側の中身（再読み込み・別のタブ・Cookie の持ち出しで業務画面に戻らないこと）は tests/Zero.Api.Tests/Auth/SessionLockTests.cs が確かめる。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 太郎',
  permissions: ['test.read'],
  idleTimeoutSeconds: 300,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type Call = { method: string; url: string }

function stubServer(overrides: Record<string, () => Response> = {}) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const method = (init?.method ?? 'GET').toUpperCase()
      const url = String(input)
      calls.push({ method, url })
      const key = `${method} ${url}`
      if (overrides[key]) return overrides[key]()
      if (key === 'GET /api/auth/session') return json(session)
      if (key === 'GET /api/system/status') return json({ status: 'ok' })
      if (key === 'POST /api/auth/lock' || key === 'POST /api/auth/logout') return new Response(null, { status: 204 })
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

async function lockByIdle() {
  render(<App />)
  await screen.findByRole('region', { name: '開いている患者' })
  await act(async () => {
    await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
  })
}

describe('[Pending] #83 ロックをサーバーのセッションに持つ（画面側、NFR-012 の1）', () => {
  it('操作がないまま自動ロックの時間が過ぎると、サーバーにロックを知らせる（POST /api/auth/lock）', async () => {
    const calls = stubServer()

    await lockByIdle()

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(calls.filter((c) => c.method === 'POST' && c.url === '/api/auth/lock')).toHaveLength(1)
  })

  it('ロックのAPIが失敗しても、画面は業務画面を消してロック画面を出し続ける（サーバーに伝わらなくても画面は守る）', async () => {
    stubServer({ 'POST /api/auth/lock': () => new Response('', { status: 500 }) })

    await lockByIdle()

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('ロックを知らせるAPIは、画面の時計が何度発火しても二重には送らない', async () => {
    const calls = stubServer()

    await lockByIdle()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(60_000)
    })

    expect(calls.filter((c) => c.url === '/api/auth/lock')).toHaveLength(1)
  })
})

describe('[Pending] #83 「別の利用者でログインする」はサーバーのセッションを終わらせる（NFR-012 の3）', () => {
  it('「別の利用者でログインする」を押すと、ログアウトのAPI（POST /api/auth/logout）を呼んでからログイン画面を出す', async () => {
    const calls = stubServer()
    await lockByIdle()

    fireEvent.click(screen.getByRole('button', { name: '別の利用者でログインする' }))

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(calls.filter((c) => c.method === 'POST' && c.url === '/api/auth/logout')).toHaveLength(1)
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('ログアウトのAPIが失敗したときは、失効を確かめられたことにせず、業務画面にも戻らない', async () => {
    stubServer({ 'POST /api/auth/logout': () => new Response('', { status: 500 }) })
    await lockByIdle()

    fireEvent.click(screen.getByRole('button', { name: '別の利用者でログインする' }))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1000)
    })

    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('「別の利用者でログインする」を二度押しても、ログアウトのAPIは一度だけ呼ばれる', async () => {
    const calls = stubServer()
    await lockByIdle()
    const button = screen.getByRole('button', { name: '別の利用者でログインする' })

    fireEvent.click(button)
    fireEvent.click(button)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1000)
    })

    expect(calls.filter((c) => c.url === '/api/auth/logout')).toHaveLength(1)
  })
})
