// #1415：検査結果の画面（LR）の見出しの行の［読み直す］（実装者の試験。受入テストは web/src/shell/labFrame.acceptance.test.tsx）。
// 読んでいる間は aria-disabled で「押せない」ことを伝え、フォーカスを残す（disabled にするとフォーカスが外れる）。だから、押しても頼み直さないことを確かめる。
// 架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { LabResultsScreen } from './LabResultsScreen'

const patient = { patientId: 'p-1', patientNumber: '0000101', name: '試験　春子', nameKana: 'シケン　ハルコ', birthDate: '1958-03-14', sex: 'female', age: 68, hasSameKana: false } as unknown as PatientDetail
const answer = () => new Response(JSON.stringify({ patientId: 'p-1', pendingCount: 0, series: [], reports: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

it('#1415 A8：読み直しを待つ間に［読み直す］をもう一度押しても頼み直さない。フォーカスは押した［読み直す］に残り、読めた後はまた押せる', async () => {
  const waiting: ((r: Response) => void)[] = []
  const fetched = vi.fn(() => new Promise<Response>((resolve) => waiting.push(resolve)))
  vi.stubGlobal('fetch', fetched)
  render(<LabResultsScreen patient={patient} canConfirm={false} />)
  const button = () => screen.getByRole('button', { name: '読み直す' })
  // 開いて最初に読んでいる間
  expect(button().getAttribute('aria-disabled')).toBe('true')
  fireEvent.click(button())
  expect(fetched).toHaveBeenCalledTimes(1)
  await act(async () => waiting[0]!(answer()))
  await screen.findByText('この患者の検査結果はありません。')
  expect(button().getAttribute('aria-disabled')).toBeNull()

  button().focus()
  fireEvent.click(button())
  await screen.findByText('検査結果を読み込んでいます…')
  expect(fetched).toHaveBeenCalledTimes(2)
  fireEvent.click(button())
  fireEvent.click(button())
  expect(fetched, '読んでいる間に押して、頼み直した').toHaveBeenCalledTimes(2)
  expect(document.activeElement).toBe(button())

  await act(async () => waiting[1]!(answer()))
  await waitFor(() => expect(button().getAttribute('aria-disabled')).toBeNull())
  expect(document.activeElement).toBe(button())
  fireEvent.click(button())
  expect(fetched).toHaveBeenCalledTimes(3)
})
