// 画面の土台の補足の試験（#93、実装担当が追加）。qa の受入テスト（App.shell.test.tsx）に足りない失敗の場合を確かめる。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  permissions: ['test.read'],
  idleTimeoutSeconds: 300,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('#93 NFR-012 の画面側（補足）', () => {
  it('ロック画面で「別の利用者でログインする」を選ぶと、前の利用者の業務画面を出さずにログイン画面になる（NFR-012 の3）', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return json(session)
        if (url === '/api/system/status') return json({ status: 'ok' })
        return new Response('', { status: 404 })
      }),
    )
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await act(async () => {
      await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
    })

    fireEvent.click(screen.getByRole('button', { name: '別の利用者でログインする' }))

    expect(screen.getByLabelText('利用者ID')).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('業務画面のAPIが 401（セッション失効）を返すと、ロックの時間を待たずにログイン画面になる（NFR-012 の2）', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return json(session)
        return new Response('', { status: 401 })
      }),
    )
    render(<App />)

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('セッションの応答の自動ロックの時間が不正なら、業務画面に進まない（推測で補わない）', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return json({ ...session, idleTimeoutSeconds: 0 })
        return new Response('', { status: 404 })
      }),
    )
    render(<App />)

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('セッションを確かめられない（サーバーの障害）ときは、業務画面に進まずログイン画面を出す', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response('', { status: 503 })))
    render(<App />)

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('ログインの送信が終わると、パスワード欄は空に戻る（画面の状態にパスワードを残さない）', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return new Response('', { status: 401 })
        if (url === '/api/auth/login') return new Response('', { status: 401 })
        return new Response('', { status: 404 })
      }),
    )
    render(<App />)
    fireEvent.change(await screen.findByLabelText('利用者ID'), { target: { value: 'test-user-01' } })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.click(screen.getByRole('button', { name: 'ログイン' }))

    await screen.findByRole('alert')
    expect((screen.getByLabelText('パスワード') as HTMLInputElement).value).toBe('')
  })
})
