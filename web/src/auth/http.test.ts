// 通信の出口（#1287、docs/specs/session-user-match.md 4.1・4.3）の、結び付きの約束。画面を通した確かめは screenUser.acceptance.test.tsx。
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { bindUser, resetBoundUser, sendRequest } from './http'

const fetchMock = vi.fn(async (_url: string, _init: RequestInit) => new Response(null, { status: 204 }))
const headersOf = async (request?: Parameters<typeof sendRequest>[1]) => {
  await sendRequest('/api/x', request)
  return fetchMock.mock.lastCall![1].headers as Record<string, string>
}

beforeEach(() => {
  resetBoundUser()
  vi.stubGlobal('fetch', fetchMock)
})
afterEach(() => {
  resetBoundUser()
  vi.unstubAllGlobals()
})

describe('#1287 通信の出口（4.1・4.3）：画面の利用者の結び付き', () => {
  it.each([
    ['同じ医療機関の別の利用者', { tenantCode: 'kakuu-01', userId: 'test-user-02' }],
    ['別の医療機関の同じ利用者ID', { tenantCode: 'kakuu-02', userId: 'test-user-01' }],
  ])('一度結び付けたら、%sを渡されても書き換えない', async (_, other) => {
    bindUser({ tenantCode: 'kakuu-01', userId: 'test-user-01' })
    bindUser(other)
    expect((await headersOf())['X-Zero-Screen-User']).toBe('kakuu-01/test-user-01')
  })

  it('医療機関コードのない応答では結び付けず、推し量った値を送らない', async () => {
    bindUser({ userId: 'test-user-01' })
    expect(await headersOf()).not.toHaveProperty('X-Zero-Screen-User')
  })

  it('ログインとセッションの確認（anonymous）には、結び付いていても付けない', async () => {
    bindUser({ tenantCode: 'kakuu-01', userId: 'test-user-01' })
    expect(await headersOf({ method: 'POST', anonymous: true })).not.toHaveProperty('X-Zero-Screen-User')
  })
})
