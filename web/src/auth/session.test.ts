// セッションの応答の検証（#93、境界での入力の検証）。
// 形の違う応答を推測で補わず、例外にすることを確かめる。特に自動ロックの時間（NFR-012）が
// 読めないときに既定値で補うと、医療機関が短くした設定が黙って長くなるため、受け取らない。
import { describe, expect, it } from 'vitest'
import { maxIdleTimeoutSeconds, parseSession, UnexpectedResponseError } from './session'

const valid = {
  userId: 'test-user-01',
  displayName: '試験 花子',
  permissions: ['test.read'],
  idleTimeoutSeconds: 300,
}

describe('parseSession（#93 NFR-001・NFR-012 の画面側、応答の検証）', () => {
  it('正しい形の応答を受け取る', () => {
    expect(parseSession(valid)).toEqual(valid)
  })

  it.each([
    ['null', null],
    ['配列', []],
    ['利用者IDがない', { ...valid, userId: undefined }],
    ['利用者IDが空', { ...valid, userId: '' }],
    ['表示名が文字列でない', { ...valid, displayName: 1 }],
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

  it('受け取った権限の一覧は、応答の配列と別のもの（後から書き換えられても変わらない）', () => {
    const permissions = ['test.read']
    const session = parseSession({ ...valid, permissions })
    permissions.push('test.write')
    expect(session.permissions).toEqual(['test.read'])
  })
})
