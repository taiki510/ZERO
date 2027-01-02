// 業務画面の枠（帯1）に利用者の職種・ロック・ログアウトを足す受入テスト（#185、リスクA。qa が実装より先に書いた）。
// 根拠：docs/specs/ui-guidelines.md の UI-2-2・UI-2-3・UI-5-6・UI-6-2・UI-7-1 と ui-writing.md 6.2節、docs/specs/authentication.md 3.4・3.5節・7.1節。
// 配置（UI-2-7）と再読み込み後のロック画面は jsdom では確かめられないので、web/e2e/shell-frame.e2e.ts が確かめる。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'

const baseSession = {
  userId: 'test-user-01',
  displayName: '試験 太郎',
  tenantCode: 'kakuu-dev',
  // 権限の一覧は広くしておく（職種を権限から推し量る実装を見つけるため）。
  permissions: ['patient.view', 'patient.register', 'visit.register', 'staff.roles.update'],
  idleTimeoutSeconds: 600, environment: null,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type Call = { method: string; url: string }

function stubServer(opts: { roles?: string[]; overrides?: Record<string, () => Response | Promise<Response>> } = {}) {
  const calls: Call[] = []
  const session = { ...baseSession, roles: opts.roles ?? ['nurse'] }
  // 本物のサーバーと同じく、ロックの成功の後はセッションを「ロック中」、ログアウトの成功の後は 401 で返す
  // （PR #260 のレビューの推奨1。取り直してから画面を決める正しい実装が、古いセッションで落ちないように）。
  let serverState: 'active' | 'locked' | 'loggedOut' = 'active'
  const after = (key: string) => {
    if (key === 'POST /api/auth/lock' && serverState === 'active') serverState = 'locked'
    if (key === 'POST /api/auth/logout') serverState = 'loggedOut'
  }
  const sessionReply = () =>
    serverState === 'active'
      ? json(session)
      : serverState === 'locked'
        ? json({ locked: true, userId: session.userId, tenantCode: session.tenantCode })
        : new Response(null, { status: 401 })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const method = (init?.method ?? 'GET').toUpperCase()
      const url = String(input)
      calls.push({ method, url })
      const key = `${method} ${url}`
      const override = opts.overrides?.[key]
      if (override) {
        const response = await override()
        if (response.ok) after(key)
        return response
      }
      if (key === 'GET /api/auth/session') return sessionReply()
      if (key === 'GET /api/system/status') return json({ status: 'ok', instanceId: 'i-1', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0.0.0' })
      if (key === 'POST /api/auth/lock' || key === 'POST /api/auth/logout') {
        after(key)
        return new Response(null, { status: 204 })
      }
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const count = (calls: Call[], url: string) => calls.filter((c) => c.method === 'POST' && c.url === url).length
const banner = () => screen.getByRole('banner')

describe('#185 帯1の利用者の氏名と職種（UI-2-2）', () => {
  it('UI-2-2：帯1に氏名と、セッションの職種の名前（日本語）が出る', async () => {
    stubServer({ roles: ['nurse'] })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    expect(within(banner()).getByText(/試験 太郎/)).toBeTruthy()
    expect(within(banner()).getByText(/看護師/)).toBeTruthy()
  })

  it('UI-2-2：職種を複数持つ職員は、すべての職種を並べる', async () => {
    stubServer({ roles: ['physician', 'admin'] })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    expect(within(banner()).getByText(/医師/)).toBeTruthy()
    expect(within(banner()).getByText(/管理者/)).toBeTruthy()
  })

  it('UI-2-2：職種は権限の一覧から推し量らない（看護師の応答なら、権限が広くても医師と出さない）', async () => {
    stubServer({ roles: ['nurse'] })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    // 職種を出さない実装でも通らないよう、応答の職種（看護師）が出ることも確かめる（PR #260 のレビューの推奨4）。
    expect(within(banner()).getByText(/看護師/)).toBeTruthy()
    expect(within(banner()).queryByText(/医師/)).toBeNull()
    expect(within(banner()).queryByText(/管理者/)).toBeNull()
  })
})

describe('#185 帯1の「ロック」（UI-2-3、UI-7-1、UI-5-6）', () => {
  it('UI-2-3：「ロック」を押すと POST /api/auth/lock を呼び、業務画面を消してロック画面を出す', async () => {
    const calls = stubServer()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ロック' }))

    expect(await screen.findByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
    expect(count(calls, '/api/auth/lock')).toBe(1)
  })

  it('UI-2-3：ロックのAPIが失敗しても、画面はロック画面を出す（自動ロックと同じ。離席のときに開いたままにしない）', async () => {
    stubServer({ overrides: { 'POST /api/auth/lock': () => new Response('', { status: 500 }) } })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ロック' }))

    expect(await screen.findByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('UI-5-6：「ロック」を二度押ししても、ロックのAPIは1回しか呼ばない', async () => {
    let release: () => void = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    const calls = stubServer({ overrides: { 'POST /api/auth/lock': async () => (await gate, new Response(null, { status: 204 })) } })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    const button = within(banner()).getByRole('button', { name: 'ロック' })

    fireEvent.click(button)
    fireEvent.click(button)
    release()

    await screen.findByRole('dialog', { name: '画面ロック' })
    expect(count(calls, '/api/auth/lock')).toBe(1)
  })

  it('UI-7-1：「ロック」「ログアウト」は本物のボタンで、Tab で届く（tabindex を外していない）', async () => {
    stubServer()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    for (const name of ['ロック', 'ログアウト']) {
      const button = within(banner()).getByRole('button', { name })
      expect(button.tagName).toBe('BUTTON')
      expect(button.getAttribute('tabindex')).not.toBe('-1')
      expect((button as HTMLButtonElement).disabled).toBe(false)
    }
  })
})

describe('#185 帯1の「ログアウト」（UI-2-3、authentication.md 3.5節、UI-5-6）', () => {
  it('UI-2-3：「ログアウト」を押すと POST /api/auth/logout を呼んでからログイン画面を出し、業務画面は残らない', async () => {
    const calls = stubServer()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))

    expect(await screen.findByRole('form', { name: 'ログイン' })).toBeTruthy()
    expect(count(calls, '/api/auth/logout')).toBe(1)
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('UI-2-3：ログアウトのAPIが失敗したら、ログイン画面に移らず業務画面のまま、できなかったことを知らせる', async () => {
    stubServer({ overrides: { 'POST /api/auth/logout': () => new Response('', { status: 500 }) } })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('ログアウト')
    expect(alert.textContent).not.toMatch(/HTTP|500/)
    expect(screen.getByRole('region', { name: '開いている患者' })).toBeTruthy()
    expect(screen.queryByRole('form', { name: 'ログイン' })).toBeNull()
  })

  it('UI-5-6：失敗の後は、もう一度押せる（押せないままにしない）', async () => {
    let fail = true
    const calls = stubServer({ overrides: { 'POST /api/auth/logout': () => (fail ? new Response('', { status: 500 }) : new Response(null, { status: 204 })) } })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))
    await screen.findByRole('alert')
    fail = false

    await waitFor(() => expect((within(banner()).getByRole('button', { name: 'ログアウト' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))

    expect(await screen.findByRole('form', { name: 'ログイン' })).toBeTruthy()
    expect(count(calls, '/api/auth/logout')).toBe(2)
  })

  it('UI-5-6：「ログアウト」を二度押ししても、ログアウトのAPIは1回しか呼ばない', async () => {
    let release: () => void = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    const calls = stubServer({ overrides: { 'POST /api/auth/logout': async () => (await gate, new Response(null, { status: 204 })) } })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    const button = within(banner()).getByRole('button', { name: 'ログアウト' })

    fireEvent.click(button)
    fireEvent.click(button)
    release()

    await screen.findByRole('form', { name: 'ログイン' })
    expect(count(calls, '/api/auth/logout')).toBe(1)
  })
})

describe('#185 システム状態の表示（UI-6-2、ui-writing.md 6節）', () => {
  it('UI-6-2：「状態」を日本語で出す（ok のまま出さない）', async () => {
    stubServer()
    render(<App />)
    const panel = await screen.findByRole('region', { name: 'システム状態' })

    await waitFor(() => expect(within(panel).getByText('正常')).toBeTruthy())
    expect(within(panel).queryByText('ok')).toBeNull()
  })

  it('UI-6-2：取得に失敗したときの文に、HTTP の番号や「HTTP」の語を出さず、何ができなかったかを書く', async () => {
    stubServer({ overrides: { 'GET /api/system/status': () => new Response('', { status: 503 }) } })
    render(<App />)
    const panel = await screen.findByRole('region', { name: 'システム状態' })

    const alert = await within(panel).findByRole('alert')
    expect(alert.textContent).toContain('システム状態')
    expect(alert.textContent).not.toMatch(/HTTP|503/)
  })
})
