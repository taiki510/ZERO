// #1598（REQ-326、HZ-110・HZ-006。PR #1605 の臨床安全の推奨 R1）：ロックで消えた文の知らせが、別の患者の画面のことと読まれず、読む前に消えない。
// 受入テストは draftMergeLock.acceptance.test.tsx。架空の患者・職員だけを使う。
import { fireEvent, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { autosave, goReception, lockScreen, lostNotices, MergeDesk, openApp, openVisit, pass, text, unlock, write } from './draftMergeKit.test'

const otherVisit = ['13:10', '架空 春子'] as const

async function lostByLock(desk: MergeDesk) {
  await openApp(desk)
  desk.otherSaves({ assessment: '別の画面の評価' })
  write({ assessment: 'この画面の評価' })
  await autosave()
  await lockOnce()
}
async function lockOnce() {
  fireEvent.click(screen.getByRole('button', { name: 'ロック' }))
  await lockScreen()
  await unlock()
  await pass(1000)
}

describe('#1598：ロックで消えた文の知らせの残り方（臨床安全 R1）', () => {
  it('別の受付を開いても残り、ロックの前の患者のことだと書く。その受付を開き直したら消える', async () => {
    const desk = new MergeDesk()
    await lostByLock(desk)
    expect(text(lostNotices('診察')[0])).toContain('ロックの前に開いていた患者の診察の記録に')
    goReception()
    await openVisit(...otherVisit)
    await pass(1000)
    expect(lostNotices('診察'), '別の受付を開いた後').toHaveLength(1)
    goReception()
    await openVisit('09:55', '架空 春子')
    await pass(1000)
    expect(lostNotices('診察')).toEqual([])
  })

  it('読まないうちにもう一度ロックしても、解いた後に1つだけ残る。［閉じる］で消え、次のロックの後には出ない', async () => {
    const desk = new MergeDesk()
    await lostByLock(desk)
    await lockOnce()
    expect(lostNotices('診察')).toHaveLength(1)
    fireEvent.click(screen.getByRole('button', { name: /閉じる/ }))
    await pass(100)
    expect(lostNotices('診察')).toEqual([])
    await lockOnce()
    expect(lostNotices('診察')).toEqual([])
  })
})
