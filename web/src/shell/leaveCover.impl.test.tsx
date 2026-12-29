// #1402（リスクA）の実装の試験：ページを離れ始めたら画面の全体を覆う（web-shell.md 2.3節、leaveCover.ts）。NFR-012・HZ-112。
//   - 覆わないと、ブラウザが復元の瞬間に「最後に描いた絵」として患者の画面を一瞬出す（PR #1413 の動作確認の M1）
//   - 離れなかったときは必ず外れ、入力もフォーカスも元のまま
// jsdom は絵を描かないので、覆いがあるかないかだけを見る。離れる前に覆いが描かれることは web/e2e/leave-cover.e2e.ts で確かめる。
// 架空の利用者・医療機関・患者だけを使う。
import { act, cleanup, render } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AppWithReload, expectStillTyping, hanako, hanakoTyping, held, loginForm, logOut, press, serveSessions, workspaceOf } from '../auth/userSwitchKit.test'
import { asksBeforeUnload } from '../testing/leaveSite.test'
import { coverAfterPromptMs, coverWithoutPromptMs, paintWaitMs } from './leaveCover'

afterEach(() => {
  vi.useRealTimers()
  cleanup()
})

const covers = () => document.querySelectorAll('[data-leave-cover]').length
const pass = (ms: number) => act(() => void vi.advanceTimersByTime(ms))
/** ここから先の時間を、試験が進める。 */
const holdTime = () => void vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
const box = () => [...document.querySelectorAll('input')].find((e) => e.value.includes('だるい'))!

describe('#1402 受入条件1（NFR-012・HZ-112）：離れ始めたら画面の全体を覆い、離れなかったら必ず外す', () => {
  it('入力があるとき：覆うだけで、確かめを止めず、入力もフォーカスも変えず、何も送らない。とどまると、答えてから1秒で外れる', async () => {
    const { auth } = await hanakoTyping()
    act(() => box().focus())
    const before = auth.server.calls.length
    expect(covers()).toBe(0)
    holdTime()
    expect(asksBeforeUnload()).toBe(true)
    expect(covers()).toBe(1)
    // 確かめの窓が出ている間はページが止まり、答えた後に、待っていた番から動き出す。長く考えてから答えても、そこから数える
    act(() => void vi.advanceTimersToNextTimer())
    pass(coverAfterPromptMs - 1)
    expect(covers()).toBe(1)
    pass(1)
    expect(covers()).toBe(0)
    expectStillTyping()
    expect(document.activeElement).toBe(box())
    expect(auth.server.calls.slice(before)).toEqual([])
  })

  it('入力がないとき：確かめは出ないが、覆う。離れなければ5秒で外れる', async () => {
    serveSessions(held(hanako))
    render(<AppWithReload reloadPage={vi.fn()} />)
    await workspaceOf(hanako)
    holdTime()
    expect(asksBeforeUnload()).toBe(false)
    pass(coverWithoutPromptMs - 1)
    expect(covers()).toBe(1)
    pass(1)
    expect(covers()).toBe(0)
  })

  it('覆いが描かれるまで、離れるのを待たせる（描画の間隔の約16ミリ秒より長く）。時計が進まなくても、必ず終わる', async () => {
    await hanakoTyping()
    const from = performance.now()
    asksBeforeUnload()
    expect(performance.now() - from).toBeGreaterThanOrEqual(paintWaitMs)
    vi.useFakeTimers({ toFake: ['performance'] })
    asksBeforeUnload()
    expect(covers()).toBe(1)
  })

  it('続けて離れようとすると、覆いは1枚のまま、最後の回から数え直す', async () => {
    await hanakoTyping()
    holdTime()
    asksBeforeUnload()
    pass(coverAfterPromptMs - 1)
    asksBeforeUnload()
    expect(covers()).toBe(1)
    pass(coverAfterPromptMs - 1)
    expect(covers()).toBe(1)
    pass(1)
    expect(covers()).toBe(0)
  })

  it('記憶に入って離れたら、覆いは「確かめています」の表示に替わる（戻った後に覆いが残らない）', async () => {
    await hanakoTyping()
    asksBeforeUnload()
    act(() => void window.dispatchEvent(Object.defineProperty(new Event('pagehide'), 'persisted', { value: true })))
    expect(covers()).toBe(0)
    expect(getComputedStyle(box()).visibility).toBe('hidden')
  })

  it('覆っている間に画面がロックしたら、覆いは外れてロック画面が見える', async () => {
    await hanakoTyping()
    asksBeforeUnload()
    press('ロック')
    expect(covers()).toBe(0)
  })

  it('ログイン画面では覆わない（患者も利用者も出ていない）', async () => {
    await hanakoTyping()
    logOut()
    await loginForm()
    asksBeforeUnload()
    expect(covers()).toBe(0)
  })
})
