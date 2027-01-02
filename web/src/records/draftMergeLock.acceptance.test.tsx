// #1598（リスクA。REQ-326、HZ-110・HZ-006。NFR-012）の受入テスト（実装前。テスト担当）：診察の記録の下書きが別の画面の保存と重なったまま、ロックがかかるとき。
// 設計：docs/specs/visit-flow.md 14.6.1 の5と CF-V14。栄養指導の記録の分は nutritionRecords/draftMerge.acceptance.test.tsx。
// 1 ロックはすぐ効き（確かめを出さない）、ロック画面に患者の情報も文も残さない
// 2 ロックの後に答えが届いても、読み直しも保存もしない（解いた人・次の人の名前で送らない）
// 3 同じ利用者が解いたときだけ、消えたことを知らせる。覚えるのは「あったか」だけ。別の利用者には何も出さない
// 保存の答え・読み直しの途中、読み直しの失敗、別のタブで先にロックした場面は、セキュリティの再確認の推奨 R4（PR #1605）。アプリ全体（App）を動かす。架空の患者・職員だけを使う。
import { act, fireEvent, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  autosave, before, choices, dialogs, eraseKept, field, goReception, idle, isPut, isRead, labels, lockScreen, lostNotices, lostText, MergeDesk, openApp, openVisit, otherDoctor, pass, pick, problem, reauthenticate, resume, settle,
  squeeze, text, unlock, write, type Json,
} from './draftMergeKit.test'

const A = labels.assessment
type Scene = { desk: MergeDesk; /** 止めた答えを返す（ロックの後に届く）。 */ late: () => Promise<void> }
const nothing = async () => undefined
/** 両方で変わった A を選ぶところ。 */
async function choosing(desk: MergeDesk): Promise<Scene> {
  desk.otherSaves({ assessment: '別の画面の評価' })
  write({ assessment: 'この画面の評価' })
  await autosave()
  expect(choices()).toEqual([A])
  return { desk, late: nothing }
}
async function keeping(desk: MergeDesk): Promise<Scene> {
  const scene = await choosing(desk)
  await pick(A, 'mine')
  await resume()
  expect(choices()).toEqual([])
  return scene
}
async function waiting(desk: MergeDesk, what: typeof isPut): Promise<Scene> {
  desk.otherSaves({ assessment: '別の画面の評価' })
  write({ assessment: 'この画面の評価' })
  const held = desk.stop(what)
  await autosave()
  expect(held.arrived()).toBe(true)
  return { desk, late: held.release }
}
const scenes: [string, (desk: MergeDesk) => Promise<Scene>][] = [
  ['選ぶ欄がある', choosing],
  ['選ばなかった文が残っている', keeping],
  ['保存の答えを待っている（ロックの後に 409 が届く）', (desk) => waiting(desk, isPut)],
  ['409 の後の読み直しの応答を待っている（ロックの後に届く）', (desk) => waiting(desk, isRead)],
  ['保存し直しの答えを待っている（ロックの後に 2回目の 409 が届く）', async (desk) => {
    resaveConflicts(desk)
    const held = desk.stop((c) => isPut(c) && desk.puts().length === 1)
    await autosave()
    expect(held.arrived()).toBe(true)
    return { desk, late: held.release }
  }],
  ['保存し直しもまた重なって止まり、P がまだ保存されていない', async (desk) => {
    resaveConflicts(desk)
    await autosave()
    expect(desk.puts()).toHaveLength(2)
    expect(field('plan').value).toBe('この画面の計画')
    return { desk, late: nothing }
  }],
]
/** P だけを書き、別の画面が A を2回保存して、保存し直しも重なる場面にする。 */
function resaveConflicts(desk: MergeDesk) {
  desk.onPut = (nth) => {
    if (nth <= 2) desk.otherSaves({ assessment: `別の画面の評価${nth}` })
  }
  write({ plan: 'この画面の計画' })
}
/** ロックする。業務の口の数を、ロックの直前から数えるため、押すだけで待たない。 */
const locks: [string, () => Promise<void>][] = [
  ['［ロック］', async () => void fireEvent.click(screen.getByRole('button', { name: 'ロック' }))],
  ['自動ロック', idle],
]
const secrets = ['架空 春子', 'ハルコ', '0000101', '別の画面の評価', 'この画面の評価', 'この画面の計画', ...Object.values(before)]
const expectHidden = () => {
  for (const part of secrets) expect(text(), part).not.toContain(squeeze(part))
  expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toMatch(/春子|p-1|r-1|画面の評価|前の評価/)
}
/** 記録の読み直しと、書き込み。 */
const recordCalls = (desk: MergeDesk) => desk.calls.filter((c) => isRead(c) || (c.method !== 'GET' && !c.path.startsWith('/api/auth/'))).length

describe('CF-V14（診察の記録）：重なっていても、ロックはすぐ効き、続きを送らず、解いた後に消えたことが分かる', () => {
  it.each(scenes.flatMap(([scene, prepare]) => locks.map(([how, lock]) => ({ scene, prepare, how, lock }))))('$scene：$how', async ({ prepare, lock }) => {
    const desk = new MergeDesk()
    await openApp(desk)
    const { late } = await prepare(desk)
    const saved = desk.draft
    const sent = recordCalls(desk)
    await lock()
    await lockScreen()
    expect(dialogs(), 'ロック画面のほかの窓（確かめ）').toHaveLength(1)
    expectHidden()
    await late()
    await pass(5000)
    expectHidden()
    expect(recordCalls(desk) - sent, 'ロックした後の読み直し・書き込み').toBe(0)
    expect(desk.draft).toEqual(saved)

    await unlock()
    await pass(1000)
    const told = lostNotices('診察')
    expect(told).toHaveLength(1)
    // 推奨（臨床安全 R1）の「ロックの前に開いていた患者の」を頭に足す形も受ける。氏名・番号・文は含まない
    expect(text(told[0])).toMatch(/^注意/)
    expect(text(told[0])).toContain(squeeze(lostText('診察')))
    for (const part of secrets) expect(text(told[0])).not.toContain(squeeze(part))
    expect(screen.getByRole('main').contains(told[0]!)).toBe(true)
    expect(told[0]!.contains(document.activeElement)).toBe(false)
    expect(recordCalls(desk) - sent, '解いた後に、自動で送り直さない').toBe(0)
  })

  it.each(scenes)('%s：別の利用者がログインしたら、知らせも文も出ない。遅れて届いた答えも送り直しにつながらない', async (_, prepare) => {
    const desk = new MergeDesk()
    const { sessions, reloadPage } = await openApp(desk)
    const { late } = await prepare(desk)
    const sent = recordCalls(desk)
    await locks[0]![1]()
    await lockScreen()
    sessions.loginAs = otherDoctor
    await reauthenticate()
    await late()
    await pass(3000)
    expect(reloadPage.mock.calls.length, '別の利用者は、画面を読み込み直してから始める').toBeLessThanOrEqual(1)
    expect(lostNotices('診察')).toEqual([])
    expectHidden()
    expect(recordCalls(desk) - sent).toBe(0)
  })

  it('409 の後の読み直しに失敗して、入力を残したままロックした：確かめを出さずに消え、解いた後に分かる', async () => {
    const desk = new MergeDesk()
    await openApp(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ assessment: 'この画面の評価' })
    desk.unclear(isRead, () => problem(500, 'internal-error'))
    await autosave()
    const sent = recordCalls(desk)
    await locks[0]![1]()
    await lockScreen()
    expect(dialogs()).toHaveLength(1)
    expectHidden()
    await pass(3000)
    expect(recordCalls(desk) - sent).toBe(0)
    await unlock()
    await pass(1000)
    expect(lostNotices('診察')).toHaveLength(1)
  })

  it.each([
    ['選ぶ欄がある（選んで書き続ける保存の 403 で分かる）', async (desk: MergeDesk) => {
      await choosing(desk)
      await pick(A, 'mine')
      desk.sessions!.locked = true
      await resume()
    }],
    ['選ばなかった文が残っている（次の保存の 403 で分かる）', async (desk: MergeDesk) => {
      await keeping(desk)
      desk.sessions!.locked = true
      write({ plan: 'この画面の計画' })
      await autosave()
    }],
    ['選ばなかった文が残っている（画面に戻ったときに分かる）', async (desk: MergeDesk) => {
      await keeping(desk)
      desk.sessions!.locked = true
      await act(async () => {
        window.dispatchEvent(new Event('focus'))
        document.dispatchEvent(new Event('visibilitychange'))
      })
      await settle()
    }],
  ] as const)('別のタブが先にロックした・%s：ロック画面に移り、解いた後に知らせる', async (_, go) => {
    const desk = new MergeDesk()
    await openApp(desk)
    await go(desk)
    const saved = desk.draft
    await lockScreen()
    expect(dialogs()).toHaveLength(1)
    expectHidden()
    await unlock()
    await pass(1000)
    expect(desk.draft).toEqual(saved)
    expect(lostNotices('診察')).toHaveLength(1)
  })

  it('選ぶ欄も、選ばなかった文もなければ、知らせない（選ばなかった文を消した後・取り込んだだけのとき）', async () => {
    const desk = new MergeDesk()
    await openApp(desk)
    await keeping(desk)
    await eraseKept()
    await locks[0]![1]()
    await unlock()
    await pass(1000)
    expect(lostNotices('診察')).toEqual([])
    goReception()
    await openVisit('09:55', '架空 春子')
    desk.otherSaves({ subjective: '別の画面の訴え' })
    write({ plan: 'この画面の計画' })
    await autosave()
    expect((desk.draft.soap as Json).plan).toBe('この画面の計画')
    await locks[0]![1]()
    await unlock()
    await pass(1000)
    expect(lostNotices('診察')).toEqual([])
  })

  it('知らせは時間では消えず、診察画面を開き直すと消える。開いた画面には、サーバーに残った下書きが出る', async () => {
    const desk = new MergeDesk()
    await openApp(desk)
    await choosing(desk)
    await locks[0]![1]()
    await unlock()
    await pass(60_000)
    expect(lostNotices('診察')).toHaveLength(1)
    goReception()
    await openVisit('09:55', '架空 春子')
    await pass(1000)
    expect(lostNotices('診察')).toEqual([])
    expect(field('assessment').value).toBe('別の画面の評価')
  })
})
