// #1507・HZ-104：処方を作れたか分からないまま、診察画面から文書を書く画面へ移らない（移ると、同じ操作として確かめ直せなくなる）。作る前に止めて、先に確かめるよう案内する。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { expect, it, vi } from 'vitest'
import { createPost, docPane, json, openDocTab, openExam, pause, press, recordSave, start, type, waitPage, writing } from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })

const UNKNOWN = '処方を作れたかどうか分かっていません。処方のタブで、作れたかを確かめてください。'

it.each([
  ['記録の下書きは保存できた', false, `${UNKNOWN}文書を書く画面へは移っていません。`],
  ['記録の下書きも保存できなかった', true, `${UNKNOWN}診察の下書きを保存できませんでした。入力は残っています。`],
])('処方を作れたか分からない間は、文書を作らず、移らず、案内を出す（%s）', async (_, unsaved, text) => {
  const desk = start()
  desk.answer((c) => c.method === 'POST' && /^\/api\/encounters\/[^/]+\/prescriptions$/.test(c.path), () => json({ status: 500 }, 500), true)
  await openExam()
  fireEvent.click(screen.getByRole('tab', { name: /^処方/ }))
  const rx = () => screen.getByRole('tabpanel', { name: /^処方/ })
  fireEvent.click(await within(rx()).findByRole('button', { name: '新しい処方を書く' }))
  await waitFor(() => expect(rx().textContent).toContain('処方を作れたか確かめられませんでした。'))
  if (unsaved) {
    desk.answer(recordSave, () => json({ status: 500 }, 500), true)
    type(screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S/ }), '文書の前に書いた訴え')
  }
  await openDocTab()
  press('療養計画書を作る', docPane())
  await waitPage(text)
  await pause()
  expect(writing()).toBe(false)
  expect(desk.of(createPost)).toEqual([])
})
