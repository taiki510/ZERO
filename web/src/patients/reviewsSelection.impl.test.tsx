// #1409 実装者の試験：訂正の確かめ待ち（画面G）の選び。受入テストは src/shell/unchosenRow.acceptance.test.tsx。架空のデータだけを使う。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { ReviewsScreen } from './ListScreens'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const review = (n: number) => ({
  kind: 'demographics',
  versionId: `v-${n}`,
  changedFields: ['birthDate'],
  recordedAt: '2026-12-05T01:00:00Z',
  recordedBy: { staffId: 's-1', displayName: '試験 事務' },
  patient: { patientId: `p-${n}`, patientNumber: String(100 + n), name: '架空　春子', nameKana: 'カクウ　ハルコ', birthDate: `195${n}-03-14`, age: 70, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false },
})

it('#1409・HZ-015：選んでいた訂正が一覧から消えたら選びを外し、次の読み直しで同じ訂正が戻っても、画面の側から選び直さない。帯は「訂正を選んでいません」', async () => {
  const answers = [[1, 2], [1], [1, 2]]
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ items: (answers.shift() ?? []).map(review), truncated: false }), { status: 200, headers: { 'Content-Type': 'application/json' } })))
  render(<ReviewsScreen onOpen={() => undefined} />)
  const text = '訂正を選んでいません。一覧の行を選んでください。'
  const rows = () => screen.getAllByRole('row').slice(1)
  const reread = async (count: number) => {
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(rows()).toHaveLength(count))
  }
  expect(await screen.findByText(text)).toBeTruthy()
  fireEvent.click(rows()[1]!)
  expect(screen.getByRole('region', { name: '選んだ行の操作' }).textContent).toContain('0000102')
  await reread(1)
  await screen.findByText(text)
  await reread(2)
  expect(screen.getByText(text)).toBeTruthy()
  expect(rows().map((r) => r.getAttribute('aria-selected'))).toEqual(['false', 'false'])
  expect(screen.queryByRole('region', { name: '選んだ行の操作' })).toBeNull()
})
