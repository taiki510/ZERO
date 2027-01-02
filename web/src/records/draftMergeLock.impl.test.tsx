// #1598（REQ-326、HZ-110・HZ-006。PR #1605 の臨床安全の推奨 R1）：ロックで消えた文の知らせが、別の患者の画面のことと読まれず、読む前に消えない。
// 受入テストは draftMergeLock.acceptance.test.tsx。架空の患者・職員だけを使う。
import { fireEvent, screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { autosave, goReception, isPut, isRead, labels, lockScreen, lostNotices, MergeDesk, openApp, openVisit, pass, pick, problem, resume, settle, text, unlock, write } from './draftMergeKit.test'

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

describe('#1598：ロックの後に届いた応答（PR #1617 のセキュリティの R1・R2）', () => {
  it.each([
    ['選んだ内容の保存の 200', async (desk: MergeDesk) => {
      desk.otherSaves({ assessment: '別の画面の評価' })
      write({ assessment: 'この画面の評価' })
      await autosave()
      await pick(labels.assessment, 'mine')
      const held = desk.stop(isPut)
      await resume()
      return held
    }],
    ['409 の後の読み直しの失敗', async (desk: MergeDesk) => {
      desk.otherSaves({ assessment: '別の画面の評価' })
      write({ assessment: 'この画面の評価' })
      // 次の読み直しの答えを止め、失敗にして返す
      let open: () => void = () => undefined
      const gate = new Promise<void>((resolve) => (open = resolve))
      let read = false
      vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
        const answer = await desk.send(input, init)
        if (read || !isRead(desk.calls.at(-1)!)) return answer
        read = true
        await gate
        return problem(500, 'internal-error')
      })
      await autosave()
      expect(read, '場面：読み直しの答えを待っている').toBe(true)
      return {
        release: async () => {
          open()
          await settle()
        },
      }
    }],
  ])('%s：消えたことの知らせは、そのロックの後に1回だけ。［閉じる］で消した後、何も失っていない次のロックの後には出ない', async (_, prepare) => {
    const desk = new MergeDesk()
    await openApp(desk)
    const held = await prepare(desk)
    fireEvent.click(screen.getByRole('button', { name: 'ロック' }))
    await lockScreen()
    await held.release()
    await pass(1000)
    await unlock()
    await pass(1000)
    expect(lostNotices('診察')).toHaveLength(1)
    fireEvent.click(screen.getByRole('button', { name: /閉じる/ }))
    await pass(100)
    await lockOnce()
    expect(lostNotices('診察')).toEqual([])
  })

  it.each(['解く前に', '同じ利用者が解いた後に'])('別の画面が A、この画面が P だけを直して重なり、読み直しの応答が%s届いた：選ぶ欄がなくても、保存を送らない', async (when) => {
    const desk = new MergeDesk()
    await openApp(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    const held = desk.stop(isRead)
    await autosave()
    expect(held.arrived()).toBe(true)
    const sent = desk.puts().length
    const saved = desk.draft
    fireEvent.click(screen.getByRole('button', { name: 'ロック' }))
    await lockScreen()
    if (when !== '解く前に') await unlock()
    await held.release()
    await pass(5000)
    expect(desk.puts()).toHaveLength(sent)
    expect(desk.draft).toEqual(saved)
  })
})
