// 画面の土台の補足の試験（#93、実装担当が追加）。qa の受入テスト（App.shell.test.tsx）に足りない失敗の場合を確かめる。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

const session = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  roles: ['physician'],
  permissions: ['test.read'],
  idleTimeoutSeconds: 300, environment: null,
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

// 業務画面を出し、表示直後の副作用（操作の監視と自動ロックのタイマーの開始。shell/useIdleTimer.ts）が
// 終わるまで待つ。画面が出た直後はまだ監視を始めていないことがあり、負荷が高いと、その間に送った操作が
// 取りこぼされて試験が不安定に落ちる（#128、#130）。操作を送る前に必ずこれを使う。
async function renderActive() {
  render(<App />)
  await screen.findByRole('region', { name: '開いている患者' })
  await act(async () => {})
}

describe('#93 NFR-012 の画面側（補足）', () => {
  it('ロック画面で「別の利用者でログインする」を選ぶと、前の利用者の業務画面を出さずにログイン画面になる（NFR-012 の3）', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return json(session)
        if (url === '/api/system/status') return json({ status: 'ok' })
        // #83：ログイン画面に移るのは、ログアウトのAPIでサーバーのセッションを終えた後（web-shell.md 3節の必須事項2）
        if (url === '/api/auth/logout') return new Response(null, { status: 204 })
        return new Response('', { status: 404 })
      }),
    )
    await renderActive()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
    })

    fireEvent.click(screen.getByRole('button', { name: '別の利用者でログインする' }))

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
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

  it('二重送信：ログイン画面で応答を待つ間に続けて送っても、ログインのAPIは1回しか呼ばない（NFR-001、NFR-003 の数え方を守る）', async () => {
    const loginCalls: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return new Response('', { status: 401 })
        if (url === '/api/auth/login') {
          loginCalls.push(url)
          return new Promise<Response>(() => {}) // 応答が返らないまま
        }
        return new Response('', { status: 404 })
      }),
    )
    render(<App />)
    fireEvent.change(await screen.findByLabelText('利用者ID'), { target: { value: 'test-user-01' } })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    const button = screen.getByRole('button', { name: 'ログイン' })
    const form = button.closest('form')
    if (form === null) throw new Error('ログインのフォームがない')

    fireEvent.submit(form)
    fireEvent.submit(form)
    fireEvent.click(button)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(100)
    })

    expect(loginCalls).toHaveLength(1)
    expect((button as HTMLButtonElement).disabled).toBe(true)
  })

  it('二重送信：ロック画面で再認証の応答を待つ間に続けて送っても、ログインのAPIは1回しか呼ばない（NFR-012 の1、NFR-003 の数え方を守る）', async () => {
    const loginCalls: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return json(session)
        if (url === '/api/system/status') return json({ status: 'ok' })
        if (url === '/api/auth/login') {
          loginCalls.push(url)
          return new Promise<Response>(() => {}) // 応答が返らないまま
        }
        return new Response('', { status: 404 })
      }),
    )
    await renderActive()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
    })
    await screen.findByRole('dialog', { name: '画面ロック' })
    fireEvent.change(screen.getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    const button = screen.getByRole('button', { name: '再認証' })
    const form = button.closest('form')
    if (form === null) throw new Error('再認証のフォームがない')

    fireEvent.submit(form)
    fireEvent.submit(form)
    fireEvent.click(button)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(100)
    })

    expect(loginCalls).toHaveLength(1)
    expect((button as HTMLButtonElement).disabled).toBe(true)
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('ロックした時点のセッションの確認で、サーバーの利用者が画面の利用者と違えば（別のタブで別の利用者がログイン）ログイン画面にする', async () => {
    let sessionCalls = 0
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') {
          sessionCalls += 1
          return json(sessionCalls === 1 ? session : { ...session, userId: 'test-user-02', displayName: '試験 次郎' })
        }
        if (url === '/api/system/status') return json({ status: 'ok' })
        return new Response('', { status: 404 })
      }),
    )
    await renderActive()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
    })

    expect(await screen.findByLabelText('利用者ID')).toBeTruthy()
    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })
})

describe('#93 NFR-012 の1 自動ロックの時計（最後の操作の時刻と比べる）', () => {
  function stubActiveSession() {
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/auth/session') return json(session)
        if (url === '/api/system/status') return json({ status: 'ok' })
        return new Response('', { status: 404 })
      }),
    )
  }

  it('端末のスリープなどでタイマーが動かないまま時間が過ぎても、タブが見えるようになった時点でロックする', async () => {
    stubActiveSession()
    await renderActive()

    // タイマーを動かさずに時刻だけ進める（スリープ中はタイマーが進まない環境を模す）。
    vi.setSystemTime(Date.now() + session.idleTimeoutSeconds * 1000 + 1000)
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'))
    })

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('時間が過ぎた後の最初の操作（スリープから戻ったときのマウスの動き）で数え直さず、ロックする', async () => {
    stubActiveSession()
    await renderActive()

    vi.setSystemTime(Date.now() + session.idleTimeoutSeconds * 1000 + 1000)
    act(() => {
      fireEvent.mouseMove(window)
    })

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('時間の内に操作があれば、ロックしない', async () => {
    stubActiveSession()
    await renderActive()

    vi.setSystemTime(Date.now() + (session.idleTimeoutSeconds - 10) * 1000)
    act(() => {
      fireEvent.mouseMove(window)
    })
    // 表示から数えた最初の期限は過ぎたが、操作から数えればまだ時間の内の時刻へ進める。
    // 操作で数え直さない不具合や、操作を取りこぼす不具合があれば、ここでロックして落ちる（#130）。
    vi.setSystemTime(Date.now() + 20 * 1000)
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'))
    })

    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    expect(screen.getByRole('region', { name: '開いている患者' })).toBeTruthy()
  })

  it('端末の時計が1時間戻っても、戻った時点から自動ロックの時間（300秒）の内にロックする（#114）', async () => {
    stubActiveSession()
    await renderActive()

    vi.setSystemTime(Date.now() - 60 * 60 * 1000)
    // 戻った後の最初の確認（タブが見えるようになった）で基準を取り直す。
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'))
    })
    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)
    })

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
  })

  it('窓に戻ったとき（focus）にも時間を確かめ、過ぎていればロックする（#114）', async () => {
    stubActiveSession()
    await renderActive()

    vi.setSystemTime(Date.now() + session.idleTimeoutSeconds * 1000 + 1000)
    act(() => {
      window.dispatchEvent(new Event('focus'))
    })

    expect(screen.getByRole('dialog', { name: '画面ロック' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: '開いている患者' })).toBeNull()
  })

  it('focus のとき、時間の内ならロックしない（#114）', async () => {
    stubActiveSession()
    await renderActive()

    vi.setSystemTime(Date.now() + (session.idleTimeoutSeconds - 10) * 1000)
    act(() => {
      window.dispatchEvent(new Event('focus'))
    })

    expect(screen.queryByRole('dialog', { name: '画面ロック' })).toBeNull()
  })
})
