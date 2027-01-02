// システム状態の表示（#93 の前からある試験）。
// #93 で App はログイン後の業務画面になったため、ログイン済みのセッションを返す偽のAPIで、
// 業務画面の中でも状態が見えることを確かめる形に書き換えた（確かめる中身は前と同じ）。
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  roles: ['physician'],
  permissions: [],
  idleTimeoutSeconds: 300, environment: null,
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

  // 前は「HTTP 503」が本文に出ることを確かめていたが、UI-6-2（HTTP の番号を本文に出さない）と食い違うため、
  // 何ができなかったかが書かれ、番号が出ないことを確かめる形に直した（#185）。失敗の知らせが出ることは前と同じく確かめる。
  it('shows an error message when the status API fails (without the HTTP status number, UI-6-2)', async () => {
    stubApi(() => new Response('', { status: 503 }))

    render(<App />)

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('システム状態を読み込めませんでした')
    expect(alert.textContent).not.toMatch(/HTTP|503/)
  })
})
