// セッションの応答の検証（#93、境界での入力の検証）。
// 形の違う応答を推測で補わず、例外にすることを確かめる。特に自動ロックの時間（NFR-012）が
// 読めないときに既定値で補うと、医療機関が短くした設定が黙って長くなるため、受け取らない。
import { afterEach, describe, expect, it, vi } from 'vitest'
import { login, logout, maxIdleTimeoutSeconds, parseSession, UnexpectedResponseError } from './session'

const valid = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  roles: ['physician'],
  permissions: ['test.read'],
  idleTimeoutSeconds: 300,
  environment: null,
}

describe('parseSession（#93 NFR-001・NFR-012 の画面側、応答の検証）', () => {
  it('正しい形の応答を受け取る', () => {
    expect(parseSession(valid)).toEqual(valid)
  })

  it('職員のID（staffId）があれば受け取り、なければ「分からない」のまま受け取る（#546。問診の「あなたが入力した」の文に使う。推し量らない）', () => {
    expect(parseSession({ ...valid, staffId: 's-1' }).staffId).toBe('s-1')
    expect(parseSession({ ...valid, staffId: null }).staffId).toBeUndefined()
    expect(() => parseSession({ ...valid, staffId: 1 })).toThrow(UnexpectedResponseError)
  })

  it.each([
    ['null', null],
    ['配列', []],
    ['利用者IDがない', { ...valid, userId: undefined }],
    ['利用者IDが空', { ...valid, userId: '' }],
    ['表示名が文字列でない', { ...valid, displayName: 1 }],
    ['職種がない（UI-2-2、#185）', { ...valid, roles: undefined }],
    ['職種が配列でない（#185）', { ...valid, roles: 'physician' }],
    ['職種に文字列以外が混じる（#185）', { ...valid, roles: ['physician', 1] }],
    ['職種に空の名前が混じる（#185）', { ...valid, roles: [''] }],
    ['権限が配列でない', { ...valid, permissions: 'test.read' }],
    ['権限に文字列以外が混じる', { ...valid, permissions: ['test.read', 1] }],
    ['自動ロックの時間がない', { ...valid, idleTimeoutSeconds: undefined }],
    ['自動ロックの時間が0', { ...valid, idleTimeoutSeconds: 0 }],
    ['自動ロックの時間が負', { ...valid, idleTimeoutSeconds: -1 }],
    ['自動ロックの時間が小数', { ...valid, idleTimeoutSeconds: 1.5 }],
    ['自動ロックの時間が無限大', { ...valid, idleTimeoutSeconds: Infinity }],
    ['自動ロックの時間が文字列', { ...valid, idleTimeoutSeconds: '300' }],
    ['自動ロックの時間が上限（60分）を超える', { ...valid, idleTimeoutSeconds: maxIdleTimeoutSeconds + 1 }],
    ['自動ロックの時間が setTimeout の上限を超える', { ...valid, idleTimeoutSeconds: 2147484 }],
  ])('不正な応答（%s）は受け取らない', (_name, value) => {
    expect(() => parseSession(value)).toThrow(UnexpectedResponseError)
  })

  it('自動ロックの時間がちょうど上限（60分）なら受け取る', () => {
    expect(parseSession({ ...valid, idleTimeoutSeconds: maxIdleTimeoutSeconds }).idleTimeoutSeconds).toBe(3600)
  })

  it('職種のない利用者（空の配列）は受け取る（帯1には「職種なし」と出す。#185）', () => {
    expect(parseSession({ ...valid, roles: [] }).roles).toEqual([])
  })

  it('受け取った権限の一覧は、応答の配列と別のもの（後から書き換えられても変わらない）', () => {
    const permissions = ['test.read']
    const session = parseSession({ ...valid, permissions })
    permissions.push('test.write')
    expect(session.permissions).toEqual(['test.read'])
  })
})

describe('#83 NFR-012 認証なしで受け付ける POST は、送る前に偽造リクエスト対策のトークンを取り直す（PR #115 のコードレビュー必須1・2回目の必須1）', () => {
  // ロック画面を出している間にサーバーのセッションが失効すると、手元のトークンは合わなくなる。
  // 認証なしで受け付けるログインとログアウトは、古いトークンのままだと 400 のまま通らないので、同じ形で並べて確かめる。
  // （認証が要るロック・操作の知らせ・パスワードの変更は、失効の後はサーバーの認可が先に 401 にする。サーバー側の試験で確かめる。）
  afterEach(() => {
    vi.unstubAllGlobals()
    document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
  })

  const cases: readonly { name: string; url: string; send: () => Promise<unknown>; reply: () => Response }[] = [
    {
      name: 'ログイン',
      url: '/api/auth/login',
      send: () => login({ tenantCode: 'kakuu-01', userId: 'test-user-01', password: 'dummy-password-for-test', secondFactorCode: '123456' }),
      reply: () =>
        new Response(JSON.stringify({ ...valid, tenantCode: 'kakuu-01', userId: 'test-user-01' }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    },
    { name: 'ログアウト', url: '/api/auth/logout', send: () => logout(), reply: () => new Response(null, { status: 204 }) },
  ]

  it.each(cases)('$name：セッションを問い合わせてから、そこで渡った新しいトークンで送る', async ({ url, send, reply }) => {
    document.cookie = 'XSRF-TOKEN=kakuu-token-old; path=/'
    const calls: { method: string; url: string; token: string | undefined }[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const method = (init?.method ?? 'GET').toUpperCase()
        const token = (init?.headers as Record<string, string> | undefined)?.['X-XSRF-TOKEN']
        calls.push({ method, url: String(input), token })
        if (method === 'GET') {
          document.cookie = 'XSRF-TOKEN=kakuu-token-new; path=/'
          return new Response('', { status: 401 })
        }
        return token === 'kakuu-token-new' ? reply() : new Response('', { status: 400 })
      }),
    )

    await send()

    expect(calls).toEqual([
      { method: 'GET', url: '/api/auth/session', token: undefined },
      { method: 'POST', url, token: 'kakuu-token-new' },
    ])
  })
})
