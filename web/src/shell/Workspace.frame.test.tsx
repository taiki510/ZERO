// 業務画面の枠（帯1）の補足の試験（#185。実装担当が書いた。受入テストは Workspace.issue185.test.tsx）。
// 職種の表示の端の場合（職種なし・表にない名前）、保存していない入力があるときのログアウト、
// ログアウトの応答を待つ間もロックできること、ログアウトの後にログイン画面が理由を知らせることを確かめる。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { roleLabel, rolesText } from '../auth/roles'

const baseSession = {
  userId: 'test-user-01',
  displayName: '試験 太郎',
  tenantCode: 'kakuu-dev',
  permissions: ['patient.register'],
  idleTimeoutSeconds: 600, environment: null,
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type Call = { method: string; url: string }

function stubServer(opts: { roles?: string[]; logout?: () => Response | Promise<Response>; register?: () => Response | Promise<Response> } = {}) {
  const calls: Call[] = []
  const session = { ...baseSession, roles: opts.roles ?? ['clerk'] }
  // 本物のサーバーと同じく、ロックの成功の後はセッションを「ロック中」、ログアウトの成功の後は 401 で返す（PR #260 のレビューの推奨1）。
  let serverState: 'active' | 'locked' | 'loggedOut' = 'active'
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const method = (init?.method ?? 'GET').toUpperCase()
      const url = String(input)
      calls.push({ method, url })
      if (method === 'GET' && url === '/api/auth/session') {
        if (serverState === 'locked') return json({ locked: true, userId: session.userId, tenantCode: session.tenantCode })
        if (serverState === 'loggedOut') return new Response(null, { status: 401 })
        return json(session)
      }
      if (method === 'GET' && url === '/api/system/status') return json({ status: 'ok', instanceId: 'i-1', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0.0.0' })
      if (method === 'POST' && url === '/api/auth/logout') {
        const response = opts.logout ? await opts.logout() : new Response(null, { status: 204 })
        if (response.ok) serverState = 'loggedOut'
        return response
      }
      if (method === 'POST' && url === '/api/patients' && opts.register) return opts.register()
      if (method === 'POST' && url === '/api/auth/lock') {
        if (serverState === 'active') serverState = 'locked'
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

const posts = (calls: Call[], url: string) => calls.filter((c) => c.method === 'POST' && c.url === url).length
const banner = () => screen.getByRole('banner')

describe('職種の表示（UI-2-2、ui-writing.md 6.2節の対応表）', () => {
  it('対応表のとおりに日本語にする', () => {
    expect(['physician', 'nurse', 'dietitian', 'clerk', 'admin'].map(roleLabel)).toEqual(['医師', '看護師', '管理栄養士', '医事職員', '管理者'])
  })

  it('表にない名前は隠さず「不明な職種」と出す。Object の既定の名前（toString など）を職種と読まない', () => {
    expect(roleLabel('pharmacist')).toBe('不明な職種（pharmacist）')
    expect(roleLabel('toString')).toBe('不明な職種（toString）')
  })

  it('職種のない利用者は「職種なし」と帯1に出す（空欄にしない）', async () => {
    stubServer({ roles: [] })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    expect(within(banner()).getByText(/職種なし/)).toBeTruthy()
    expect(rolesText(['physician', 'admin'])).toBe('医師・管理者')
  })
})

describe('帯1の「ロック」の補足（UI-2-3）', () => {
  it('自分で押したロックの画面は「操作がなかったため」と書かない', async () => {
    stubServer()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ロック' }))

    const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
    expect(dialog.textContent).toContain('画面をロックしました。続けるには再認証してください。')
    expect(dialog.textContent).not.toContain('操作がなかった')
  })

  it('再読み込みでサーバーがロック中と答えたときも、理由を決めつけず「操作がなかったため」と書かない', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) =>
        String(input) === '/api/auth/session'
          ? json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-dev' })
          : new Response('', { status: 404 }),
      ),
    )
    render(<App />)

    const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
    expect(dialog.textContent).toContain('この画面はロックされています。続けるには再認証してください。')
    expect(dialog.textContent).not.toContain('操作がなかった')
  })
})

describe('帯1の「ログアウト」の補足（UI-2-3、UI-3-8、5節）', () => {
  it('保存していない入力があるときは、送る前に確かめ、「この画面に残る」ならログアウトを送らない', async () => {
    const calls = stubServer()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await act(async () => {})
    fireEvent.click(screen.getByRole('button', { name: '新しい患者を登録する' }))
    fireEvent.change(await screen.findByLabelText(/氏名（カナ）/), { target: { value: 'カクウ タロウ' } })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))

    // 見出し・文・ボタンは押した操作（ログアウト）の名前で書く（PR #263 の画面のレビューの推奨1）。
    const dialog = await screen.findByRole('dialog', { name: 'ログアウトする前に確かめてください' })
    expect(dialog.textContent).toContain('入力を捨ててログアウトしますか')
    expect(within(dialog).queryByRole('button', { name: '入力を捨てて移る' })).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    expect(posts(calls, '/api/auth/logout')).toBe(0)
    expect(screen.queryByRole('form', { name: 'ログイン' })).toBeNull()

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'ログアウトする前に確かめてください' })).getByRole('button', { name: '入力を捨ててログアウトする' }))
    expect(await screen.findByRole('form', { name: 'ログイン' })).toBeTruthy()
    expect(posts(calls, '/api/auth/logout')).toBe(1)
  })

  it('登録できたか分からないままログアウトを押すと、ログアウトで案内が消えることを書いた専用の文で確かめる（HZ-112、PR #263 のコードレビューの推奨2）', async () => {
    const calls = stubServer({ register: () => Promise.reject(new TypeError('offline')) })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await act(async () => {})
    fireEvent.click(screen.getByRole('button', { name: '新しい患者を登録する' }))
    fireEvent.change(await screen.findByLabelText('氏名（漢字またはアルファベット）*'), { target: { value: '架空 太郎' } })
    fireEvent.change(screen.getByLabelText('氏名（カナ）*'), { target: { value: 'かくう たろう' } })
    fireEvent.blur(screen.getByLabelText('氏名（カナ）*'))
    fireEvent.change(screen.getByLabelText('生年月日*'), { target: { value: '19800101' } })
    fireEvent.click(screen.getByRole('radio', { name: '男' }))
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))
    await screen.findByText(/登録できたかどうか確かめられませんでした/)

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))

    const dialog = await screen.findByRole('dialog', { name: 'ログアウトする前に確かめてください' })
    expect(dialog.textContent).toContain('登録できたかどうか、まだ分かっていません。ログアウトすると、登録を確かめるための案内も消えます。先に［登録されたか確かめる］を押してください。')
    expect(dialog.textContent).not.toContain('離れる前に')
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    expect(posts(calls, '/api/auth/logout')).toBe(0)
    expect(screen.getByRole('button', { name: '登録されたか確かめる' })).toBeTruthy()
  })

  it('ログアウトの応答を待つ間も「ロック」は押せ、ロック画面に移る（離席の前に画面を隠せる）', async () => {
    const calls = stubServer({ logout: () => new Promise<Response>(() => {}) })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))
    expect(await within(banner()).findByText('ログアウトしています…')).toBeTruthy()
    expect((within(banner()).getByRole('button', { name: 'ログアウト' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(within(banner()).getByRole('button', { name: 'ロック' }))

    expect(await screen.findByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(posts(calls, '/api/auth/lock')).toBe(1)
  })

  it('ログアウトの後のログイン画面は、ログアウトしたことを知らせる（UI-6-8）', async () => {
    stubServer()
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })

    fireEvent.click(within(banner()).getByRole('button', { name: 'ログアウト' }))

    const form = await screen.findByRole('form', { name: 'ログイン' })
    expect(form.ownerDocument.body.textContent).toContain('ログアウトしました。')
  })
})
