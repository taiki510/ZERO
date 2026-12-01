import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from './App'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('App', () => {
  it('shows the database instance id when the status API answers', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(
          JSON.stringify({
            status: 'ok',
            instanceId: '11111111-2222-3333-4444-555555555555',
            instanceCreatedAt: '2026-12-01T00:00:00Z',
            applicationVersion: '0.0.0',
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } },
        ),
      ),
    )

    render(<App />)

    expect(await screen.findByText('11111111-2222-3333-4444-555555555555')).toBeTruthy()
  })

  it('shows an error message when the status API fails', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('', { status: 503 })))

    render(<App />)

    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 503')
  })
})
