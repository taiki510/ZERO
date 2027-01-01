// #1598（REQ-326、HZ-006・HZ-104・HZ-110）の、開発担当の試験：栄養指導の記録で、選ばなかった文が別の患者・別の書きかけに出ないこと（今の画面の手順で）と、保存を待つ間に破棄したとき。
// 受入テストは draftMerge.acceptance.test.tsx。架空の患者だけを使う。
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import { autosave, choices, dialogs, FIRST, has, keptTexts, pass, pick, press, resume, settle, sides, squeeze, startClock, text } from '../records/draftMergeKit.test'
import { Workspace } from '../shell/Workspace'
import { correctingRecord, deferred, dietitian, draftRecord, draftRows, e1, enc, field, finalizedRecord, nav, nHeading, numberOf, p1, p1b, problem, req, serve, type, world, writes, type Who, type World } from './testkit.test'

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
async function open(w: World) {
  serve(w)
  render(<Workspace session={dietitian} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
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
