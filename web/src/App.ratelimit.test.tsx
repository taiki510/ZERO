// ログインの入口の回数の上限（#146、authentication.md 12.4節「画面」）の画面側の試験（実装担当が追加）。
// 429 を受けたら、401 とは別の文（待つ秒数の目安と、管理者に知らせること）を出し、自動では送り直さない。架空のデータだけを使う。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { parseRetryAfter } from './auth/session'
import { loginFailedMessage, tooManyRequestsMessage } from './shell/loginMessages'

function tooMany(retryAfter: string | null) {
  const headers: Record<string, string> = { 'Content-Type': 'application/problem+json' }
  if (retryAfter !== null) headers['Retry-After'] = retryAfter
  return new Response(JSON.stringify({ type: 'urn:zero:problem:too-many-requests', title: 'しばらく待ってから試してください', status: 429 }), {
    status: 429,
    headers,
  })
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

describe('REQ-ACCESS-146-1 ログインの入口の回数の上限（画面）', () => {
  it('ログイン画面は 429 で、待つ秒数と管理者に知らせることを出し、401 とは別の文にし、自動では送り直さない', async () => {
    const loginCalls: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return new Response('', { status: 401 })
        if (url === '/api/auth/login') {
          loginCalls.push(url)
          return tooMany('10')
        }
        return new Response('', { status: 404 })
      }),
    )
    render(<App />)
    fireEvent.change(await screen.findByLabelText('医療機関コード'), { target: { value: 'kakuu-01' } })
    fireEvent.change(screen.getByLabelText('利用者ID'), { target: { value: 'test-user-01' } })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.click(screen.getByRole('button', { name: 'ログイン' }))

    const alert = await screen.findByRole('alert')
    await act(async () => {
      await vi.advanceTimersByTimeAsync(30_000)
    })

    expect(alert.textContent).toBe('エラー：しばらく待ってから試してください（約10秒）。続くときは管理者に知らせてください。')
    expect(alert.textContent).not.toBe(`エラー：${loginFailedMessage}`)
    expect(loginCalls).toHaveLength(1)
    expect((screen.getByRole('button', { name: 'ログイン' }) as HTMLButtonElement).disabled).toBe(false) // 待った後に自分で押せる
  })

  it('ロック画面の再認証も 429 で同じ文を出す', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return new Response(JSON.stringify({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }), { status: 200 })
        if (url === '/api/auth/login') return tooMany('3')
        return new Response('', { status: 404 })
      }),
    )
    render(<App />)
    await screen.findByRole('dialog', { name: '画面ロック' })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.click(screen.getByRole('button', { name: '再認証' }))

    expect((await screen.findByRole('alert')).textContent).toBe(`エラー：${tooManyRequestsMessage(3)}`)
  })

  it('Retry-After が秒の整数でなければ、秒数を推測で出さない', () => {
    expect(parseRetryAfter('10')).toBe(10)
    expect(parseRetryAfter(null)).toBeNull()
    expect(parseRetryAfter('Wed, 21 Oct 2026 07:28:00 GMT')).toBeNull()
    expect(parseRetryAfter('-1')).toBeNull()
    expect(parseRetryAfter('0')).toBeNull()
    expect(tooManyRequestsMessage(null)).toBe('しばらく待ってから試してください。続くときは管理者に知らせてください。')
  })
})
