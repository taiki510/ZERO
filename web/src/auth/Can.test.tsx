// 受入条件（#93 の3つ目）：利用者の権限に応じて画面の要素を出し分ける枠組みがある。
// 出し分けは表示の補助にすぎず、許可の判断はサーバー側で行う（ADR-0005）ことが、コードと文書で分かる。
//
// 【実装前の受入テスト】設計メモがないため、次の形を仮定している。
//   - src/auth/Can.tsx の named export `Can`、`PermissionProvider`。
//   - `<PermissionProvider permissions={string[]}>` が利用者の権限名の一覧を渡し、
//     `<Can permission="x">…</Can>` は権限があるときだけ子を出す。`fallback` を渡せる。
//   - 権限名は文字列。具体的な名前（NFR-008）は #85（T-13）で決まるので、ここでは試験用の名前を使う。
//
// 【実装PRでの変更】ソースの読み方だけを、node:fs から Vite の ?raw 読み込みに替えた。
// node:fs は画面側の型設定（tsconfig.app.json、関門のファイル）で型が見つからず npm run check が落ち、
// また jsdom の環境では new URL('./Can.tsx', import.meta.url) が http://localhost/… に書き換えられて読めないため。
// 確かめる中身（ADR-0005 とサーバーの語がソースにあること）は変えていない。
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { Can, PermissionProvider } from './Can'
import canSource from './Can.tsx?raw'

afterEach(cleanup)

describe('Can（#93 受入条件3）', () => {
  it('権限があるときだけ要素を出す', () => {
    render(
      <PermissionProvider permissions={['test.read']}>
        <Can permission="test.read">
          <button>閲覧する</button>
        </Can>
      </PermissionProvider>,
    )
    expect(screen.queryByRole('button', { name: '閲覧する' })).not.toBeNull()
  })

  it('権限がないときは要素を出さない', () => {
    render(
      <PermissionProvider permissions={['test.read']}>
        <Can permission="test.write">
          <button>書き込む</button>
        </Can>
      </PermissionProvider>,
    )
    expect(screen.queryByRole('button', { name: '書き込む' })).toBeNull()
  })

  it('権限がないとき、fallback があればそれを出す', () => {
    render(
      <PermissionProvider permissions={[]}>
        <Can permission="test.write" fallback={<p>この操作は使えません</p>}>
          <button>書き込む</button>
        </Can>
      </PermissionProvider>,
    )
    expect(screen.queryByText('この操作は使えません')).not.toBeNull()
    expect(screen.queryByRole('button', { name: '書き込む' })).toBeNull()
  })

  it('似た名前の権限とは一致しない（前方一致・部分一致で通さない）', () => {
    render(
      <PermissionProvider permissions={['test.read.all']}>
        <Can permission="test.read">
          <button>閲覧する</button>
        </Can>
      </PermissionProvider>,
    )
    expect(screen.queryByRole('button', { name: '閲覧する' })).toBeNull()
  })

  it('Provider の外では何も出さない（権限が分からないときは出さない側に倒す）', () => {
    render(
      <Can permission="test.read">
        <button>閲覧する</button>
      </Can>,
    )
    expect(screen.queryByRole('button', { name: '閲覧する' })).toBeNull()
  })

  it('出し分けが表示の補助にすぎず、許可の判断はサーバーで行うことが、コードの説明に書かれている', () => {
    const source = canSource
    expect(source).toContain('ADR-0005')
    expect(source).toMatch(/サーバー/)
  })
})
