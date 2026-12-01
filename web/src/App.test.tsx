// システム状態の表示（#93 の前からある試験）。
// #93 で App はログイン後の業務画面になったため、ログイン済みのセッションを返す偽のAPIで、
// 業務画面の中でも状態が見えることを確かめる形に書き換えた（確かめる中身は前と同じ）。
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  permissions: [],
  idleTimeoutSeconds: 300,
}

function stubApi(statusResponse: () => Response) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url === '/api/auth/session') {
        return new Response(JSON.stringify(session), { status: 200, headers: { 'Content-Type': 'application/json' } })
      }
      if (url === '/api/system/status') return statusResponse()
      return new Response('', { status: 404 })
    }),
  )
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('App（ログイン後の業務画面のシステム状態）', () => {
  it('shows the database instance id when the status API answers', async () => {
    stubApi(
      () =>
        new Response(
          JSON.stringify({
            status: 'ok',
            instanceId: '11111111-2222-3333-4444-555555555555',
            instanceCreatedAt: '2026-12-01T00:00:00Z',
            applicationVersion: '0.0.0',
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        ),
    )

    render(<App />)

    expect(await screen.findByText('11111111-2222-3333-4444-555555555555')).toBeTruthy()
  })

  it('shows an error message when the status API fails', async () => {
    stubApi(() => new Response('', { status: 503 }))

    render(<App />)

    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 503')
  })
})
