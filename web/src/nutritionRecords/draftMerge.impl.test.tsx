// #1598（REQ-326、HZ-006・HZ-104・HZ-110）の、開発担当の試験：栄養指導の記録で、選ばなかった文が別の患者・別の書きかけに出ないこと（今の画面の手順で）と、保存を待つ間に破棄したとき。
// 受入テストは draftMerge.acceptance.test.tsx。架空の患者だけを使う。
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { resetBoundUser } from '../auth/http'
import { autosave, choices, dialogs, FIRST, has, keptTexts, lockScreen, pass, pick, press, resume, Sessions, settle, sides, squeeze, startClock, text, toFinalize, unlock } from '../records/draftMergeKit.test'
import { Workspace } from '../shell/Workspace'
import { cannotPress, correctingRecord, deferred, dietitian, draftRecord, draftRows, e1, enc, field, finalizedRecord, finalizeButton, json, nav, nHeading, numberOf, p1, p1b, problem, recordsJson, recordsPath, req, serve, tab, type, world, writes, type Who, type World } from './testkit.test'

const A = 'A（評価）'
const draftOf = (w: World, i = 0) => w.records[i]!.draft!
const otherSaves = (w: World, assessment: string) => void Object.assign(draftOf(w), { assessment, revision: draftOf(w).revision + 1, lastDraftedAt: FIRST })

async function openPatient(who: Who) {
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(who) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(who)}`) }), { key: 'Enter' })
  await settle()
  fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導' }))
  await nHeading(who)
  await settle()
}
const searchPatient = async () => {
  fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F2' })
  await settle()
}
async function openRow(mark: (row: string) => boolean) {
  const rows = draftRows().filter((r) => mark(r.text))
  expect(rows).toHaveLength(1)
  fireEvent.click(rows[0]!.button)
  await settle()
}
async function open(w: World, app = false) {
  serve(w)
  if (app) render(<App reloadPage={vi.fn()} />)
  else render(<Workspace session={dietitian} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
  await searchPatient()
  await openPatient(p1)
  return w
}
/** A が重なり、この画面の文を選んで、別の画面の評価が残ったところ。 */
async function keep(w: World) {
  otherSaves(w, '別の画面の評価')
  type(field('A'), 'この画面の評価')
  await autosave()
  await pick(A, 'mine')
  await resume()
  expect(keptTexts()).toHaveLength(1)
}

beforeEach(startClock)

describe('#1598・HZ-006（栄養指導）：選ばなかった文が、別の患者・別の書きかけに出ない', () => {
  it('同じ読みの別の患者へ移る：先に確かめが出て、［この画面に残る］なら文が残る。移った先には文が出ず、何も書かれない', async () => {
    const w = await open(world({ encounters: [e1(), enc('e-2', p1b)], requests: [req('甲', p1)], records: [draftRecord('雛形', { requestId: '甲' }), draftRecord('隣', { who: p1b, encounterId: 'e-2' })] }))
    const there = structuredClone(w.records[1])
    await keep(w)
    await searchPatient()
    expect(text(dialogs()[0]!)).toContain(squeeze('選ばなかった文が、記録の面に残っています。'))
    await press('この画面に残る', dialogs()[0])
    expect(keptTexts()).toHaveLength(1)
    await searchPatient()
    fireEvent.click(within(dialogs()[0]!).getAllByRole('button').find((b) => text(b) !== 'この画面に残る')!)
    await settle()
    await openPatient(p1b)
    await pass(5000)
    expect(field('S').value).toBe('S欄【隣】')
    expect(keptTexts()).toEqual([])
    for (const part of ['別の画面の評価', 'この画面の評価', '選ばなかった文']) expect(has(part), part).toBe(false)
    expect(w.records[1]).toEqual(there)
  })

  it('同じ受付の別の書きかけ（訂正の下書き）を開く：先に確かめが1回出て、［この記録に残る］なら文も記録もそのまま。［文を消して開く］なら、開いた先に文が出ない', async () => {
    const w = await open(world({ requests: [req('甲', p1)], records: [draftRecord('続き', { requestId: '甲' }), correctingRecord('直し中', { requestId: '甲' })] }))
    const there = structuredClone(draftOf(w, 1))
    await openRow((t) => !t.includes('訂正'))
    await keep(w)
    const go = async () => {
      await press('書きかけの並びに戻る')
      await openRow((t) => t.includes('訂正'))
      expect(dialogs()).toHaveLength(1)
      expect(text(dialogs()[0]!)).toContain(squeeze('別の書きかけを開く前に確かめてください'))
    }
    await go()
    await press('この記録に残る', dialogs()[0])
    expect(dialogs()).toEqual([])
    await openRow((t) => !t.includes('訂正'))
    expect(field('A').value).toBe('この画面の評価')
    expect(keptTexts()).toHaveLength(1)
    await go()
    await press('文を消して開く', dialogs()[0])
    await waitFor(() => expect(field('S').value).toContain('直し中'))
    await pass(5000)
    expect(keptTexts()).toEqual([])
    expect(has('別の画面の評価')).toBe(false)
    expect(draftOf(w, 1)).toEqual(there)
  })

  // PR #1617 の臨床安全 R1
  it('選ばなかった文を残したまま確定し、［書きかけ］のタブで同じ受付の訂正の下書きへ移る：先に確かめが1回出て、［この記録に残る］なら開かない。［文を消して開く］なら、開いた先に文が出ない', async () => {
    const w = await open(world({ requests: [req('甲', p1)], records: [draftRecord('続き', { requestId: '甲' }), correctingRecord('直し中', { requestId: '甲' })] }))
    await openRow((t) => !t.includes('訂正'))
    await keep(w)
    await pass(1100)
    await press(toFinalize)
    fireEvent.click(within(dialogs()[0]!).getByRole('button', { name: /確定する$/ }))
    await settle()
    expect(dialogs()).toEqual([])
    expect(keptTexts(), '場面：確定の後も、選ばなかった文が残っている').toHaveLength(1)
    const there = structuredClone(draftOf(w, 1))
    const toDraft = async () => {
      fireEvent.click(tab(/^書きかけ/)!)
      await settle()
      expect(dialogs()).toHaveLength(1)
      expect(text(dialogs()[0]!)).toContain(squeeze('別の書きかけを開く前に確かめてください'))
      expect(tab(/^書きかけ/)!.getAttribute('aria-selected'), '確かめる前に、別の書きかけを出さない').toBe('false')
    }
    await toDraft()
    await press('この記録に残る', dialogs()[0])
    expect(dialogs()).toEqual([])
    expect(tab(/^書きかけ/)!.getAttribute('aria-selected')).toBe('false')
    expect(keptTexts()).toHaveLength(1)
    await toDraft()
    await press('文を消して開く', dialogs()[0])
    await waitFor(() => expect(field('S').value).toContain('直し中'))
    await pass(5000)
    expect(keptTexts()).toEqual([])
    expect(has('別の画面の評価')).toBe(false)
    expect(draftOf(w, 1)).toEqual(there)
  })
})

describe('#1598（栄養指導）：保存し直しが断られた後・ロックの後（PR #1617 のコード R2・セキュリティ R2）', () => {
  it('重なった後の保存し直しが 429 で断られ、書いた文を元に戻した：「確かめています」のまま止まらず、確定へ進める。文が残っている間は進めない', async () => {
    const w = await open(world({ requests: [req('甲', p1)], records: [draftRecord('雛形', { requestId: '甲' })] }))
    otherSaves(w, '別の画面の評価')
    const before = field('P').value
    type(field('P'), 'この画面の計画')
    w.on = (c) => (c.path.endsWith('/draft') && c.body.expectedRevision === draftOf(w).revision ? problem(429, 'too-many-requests') : undefined)
    await autosave()
    expect(field('A').value).toBe('別の画面の評価')
    expect(cannotPress(finalizeButton()!)).toBe(true)
    type(field('P'), before)
    await settle()
    expect(has('別の画面で保存した内容を確かめています')).toBe(false)
    expect(cannotPress(finalizeButton()!)).toBe(false)
  })

  it.each(['解く前に', '同じ利用者が解いた後に'])('別の画面が A、この画面が P だけを直して重なり、ロックの後、読み直しの応答が%s届いた：選ぶ欄がなくても、保存を送らない', async (when) => {
    resetBoundUser()
    const sessions = new Sessions({ ...dietitian, tenantCode: 'kakuu-01' })
    const w = await open(world({ requests: [req('甲', p1)], records: [draftRecord('雛形', { requestId: '甲' })], on: (c) => sessions.answer(c) }), true)
    otherSaves(w, '別の画面の評価')
    const slow = deferred()
    let held = false
    w.on = (c) => {
      if (held || c.method !== 'GET' || c.path !== recordsPath('e-1')) return sessions.answer(c)
      held = true
      return slow.promise
    }
    type(field('P'), 'この画面の計画')
    await autosave()
    expect(held).toBe(true)
    const sent = writes(w, '/draft').length
    const saved = structuredClone(draftOf(w))
    const late = json(recordsJson(w, w.encounters[0]!))
    fireEvent.click(screen.getByRole('button', { name: 'ロック' }))
    await lockScreen()
    if (when !== '解く前に') await unlock()
    await slow.resolve(late)
    await pass(5000)
    expect(writes(w, '/draft')).toHaveLength(sent)
    expect(draftOf(w)).toEqual(saved)
  })
})

describe('#1598・HZ-110（栄養指導）：保存を待つ間に破棄を押したとき（実装前の確かめの臨床安全の指摘）', () => {
  it('両方で変わった欄があった：破棄を送らず、両方の文を残して選ばせる。選んだ後に、改めて破棄できる', async () => {
    const w = await open(world({ requests: [req('甲', p1)], records: [draftRecord('雛形', { requestId: '甲' }), finalizedRecord('済', { requestId: '甲' })] }))
    otherSaves(w, '別の画面の評価')
    type(field('A'), 'この画面の評価')
    const slow = deferred()
    w.on = (c) => (c.path.endsWith('/draft') ? slow.promise : undefined)
    await press('下書きを保存する')
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    await settle()
    w.on = undefined
    await slow.resolve(problem(409, 'draft-revision-conflict', { currentRevision: draftOf(w).revision, lastDraftedAt: FIRST }))
    await settle()
    expect(dialogs()).toEqual([])
    expect(writes(w, '/discard')).toEqual([])
    expect(has('何も破棄していません。')).toBe(true)
    expect(choices()).toEqual([A])
    expect(text(sides(A).other.closest('[role="group"]')!)).toContain(squeeze('別の画面の評価'))
    expect(text(sides(A).other.closest('[role="group"]')!)).toContain(squeeze('この画面の評価'))

    await pick(A, 'other')
    await resume()
    await pass(1100)
    await press('下書きを破棄する')
    expect(dialogs()).toHaveLength(1)
  })
})
