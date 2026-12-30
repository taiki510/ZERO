// #1322 の実装の試験（開発担当）：文書の確定の窓を開かずに終わったとき、「確定へ進んでいません」と知らせる（HZ-191）。重ならないことは confirmOverlapDocument.acceptance.test.tsx。
// 部品は documentKit.test.tsx。架空の患者だけを使う。
import { configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { Workspace } from '../shell/Workspace'
import { box, candidatesRead, checkButton, Desk, doctorSession, finalizeDialog, NOW, openWriting, page, pause, plan, press, problem, savePut, server500, squeeze, stop, type } from './documentKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(stop)

const held = squeeze('確定へ進んでいません。確定するときは、もう一度［内容を確かめて確定する］を押してください。')

async function writingNow() {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(NOW) })
  const desk = new Desk()
  desk.docs = [plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' } } })]
  const candidates = desk.hold(candidatesRead)
  vi.stubGlobal('fetch', vi.fn(desk.fetch))
  render(<Workspace session={doctorSession} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await openWriting()
  type(box('行動の目標'), '確定の直前に打った文')
  return { desk, candidates }
}
/** 知らせが出ていて、もう一度押すと確定の窓が開き、知らせは消える。 */
async function heldThenOpens() {
  expect(page()).toContain(held)
  fireEvent.click(checkButton())
  await waitFor(() => expect(finalizeDialog()).not.toBeNull())
  expect(page()).not.toContain(held)
}

it('HZ-191 離れる前の確かめが出て、この画面に残った：文書の画面に「確定へ進んでいません」と出す', async () => {
  const { desk } = await writingNow()
  const save = desk.hold(savePut, false) // 500
  fireEvent.click(checkButton())
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  await waitFor(() => expect(save.arrived()).toBe(true))
  desk.answer(savePut, server500)
  await save.release()
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeNull())
  press('この画面に残る', screen.getByRole('dialog'))
  await pause()
  while (desk.of(savePut).length < 2) {
    // 使われずに残った「次の保存は 500」を使い切る
    press('下書きを保存する')
    await pause()
  }
  await heldThenOpens()
})

it('HZ-191 確定の準備の間に、開く理由の窓が出た：理由を選んだ後に「確定へ進んでいません」が見える', async () => {
  const { desk, candidates } = await writingNow()
  fireEvent.click(await within(screen.getByRole('region', { name: '参照' })).findByRole('tab', { name: /^差し込む値/ }))
  await waitFor(() => expect(candidates.arrived()).toBe(true))
  const save = desk.hold(savePut)
  fireEvent.click(checkButton())
  await waitFor(() => expect(save.arrived()).toBe(true))
  await candidates.answer(problem(403, 'access-reason-required'))
  await save.release()
  await pause()
  const d = screen.getByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  fireEvent.click(within(d).getByRole('radio', { name: /結果の確認と連絡/ }))
  press('開く', d)
  await pause()
  await heldThenOpens()
})
