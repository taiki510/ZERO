// #550 E2a 遅れて届いた応答を、別の患者・別の文書・消えた画面に当てない（docs/specs/documents.md 20.13、20.17 の DOC-V13 のうち DW の分。作成・件数・X の一覧は documentsExam.acceptance.test.tsx）の受入テスト。実装より先に qa が書いた。
// 離れる操作が、送った応答を待ってから移る作りでも、待たずに移る作りでも通る形にしてある（どちらでも、移った先に前の患者のものが出ないことだけを見る）。
// 書きかけの保存が失敗したときは、移らないのが正しい（20.4）ので、別の患者を開いた後の「失敗」からは除き、別の試験で見る。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  box, candidatesRead, copyCheck, copyPost, copySourcesRead, discardPost, docPane, documentRead, earlier, finalizeDialog, finalizePost, haruko2, insert, letter, locked, openDocTab, openFinalize, openRef, openWriting, page, pause, plan, press, problem, refPane, saveButton, savePut, sheet, squeeze,
  start, type, unmount, checkButton, waitPage, writing, type Call, type Desk, type Doc, type Held,
} from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })

/** 同じ読みの別の患者の下書き。 */
const other = (over: Partial<Doc> = {}): Doc => plan('doc-2', { patient: haruko2, encounterId: 'e-2', cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '次の患者の目標' } }, ...over })
const mine = (): Doc => plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '前の患者の目標' } } })

type Act = { name: string; match: (c: Call) => boolean; go: (desk: Desk) => Promise<void>; refuse: () => Response; write: boolean }
const conflict = () => problem(409, 'draft-revision-conflict')
/** 応答を止める操作。どれも doc-1 を書いている画面から始める。 */
const acts: Act[] = [
  { name: '下書きの保存', match: savePut, refuse: conflict, write: true, go: async () => { type(box('行動の目標'), '前の患者に打った文'); fireEvent.click(saveButton()) } },
  { name: '確定の窓を開く前の保存', match: savePut, refuse: conflict, write: true, go: async () => { type(box('行動の目標'), '前の患者に打った文'); fireEvent.click(checkButton()) } },
  { name: '差し込みの保存', match: savePut, refuse: () => problem(409, 'document-source-not-current'), write: true, go: async () => insert('58.4') },
  { name: '写し', match: copyPost, refuse: conflict, write: true, go: async () => {
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
    fireEvent.click(copyCheck('指導の内容')!)
    press(/^選んだ欄を写す/, refPane())
  } },
  { name: '破棄', match: discardPost, refuse: () => problem(409, 'no-open-draft'), write: true, go: async () => {
    press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: /破棄する$/ }))
  } },
  { name: '確定', match: finalizePost, refuse: () => problem(409, 'document-source-changed', { sources: [] }), write: true, go: async () => {
    await openFinalize()
    press('確定する', finalizeDialog()!)
  } },
  { name: '差し込みの後の読み直し', match: documentRead, refuse: () => problem(503, 'document-source-unreadable'), write: false, go: async () => insert('58.4') },
  { name: '候補の読み', match: candidatesRead, refuse: () => problem(503, 'document-source-unreadable'), write: false, go: async () => { await openRef(/^差し込む値/) } },
  { name: '写す元の読み', match: copySourcesRead, refuse: () => problem(503, 'document-source-unreadable'), write: false, go: async () => { await openRef(/^前回の計画/) } },
]
/** 候補・写す元は、画面を開いたときに読む作りもあるので、開く前から止める。 */
const early = (a: Act) => a.match === candidatesRead || a.match === copySourcesRead

async function begin(a: Act, docs: Doc[]): Promise<{ desk: Desk; held: Held }> {
  let held: Held | null = null
  const desk = start([mine(), earlier(), ...docs], (d) => { if (early(a)) held = d.hold(a.match) })
  await openWriting('前の患者の目標')
  held ??= desk.hold(a.match)
  await a.go(desk)
  await waitFor(() => expect(held!.arrived(), `${a.name} を送っていない`).toBe(true))
  return { desk, held }
}
/** 開いている窓があれば閉じる（送信中でも閉じられる。20.13 の6）。 */
async function closeAny(): Promise<void> {
  const d = screen.queryByRole('dialog')
  if (d === null) return
  fireEvent.keyDown(d, { key: 'Escape' })
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
}
/** 前の患者の氏名・文書の中身。 */
const FORMER = ['架空春子', '前の患者の目標', '前の患者に打った文', '前回の指導の文', '58.4', '59.6']

describe.each(['成功', '失敗'] as const)('DOC-V13・HZ-006・HZ-007 前の患者の応答（%s）が、同じ読みの別の患者を開いた後に届く', (result) => {
  it.each(acts.filter((a) => result === '成功' || a.match !== savePut).map((a) => [a.name, a] as const))('%s：窓が開かず、画面が移らず、今の患者の欄・版が変わらない。前の患者の氏名を出さない', async (_n, a) => {
    const { desk, held } = await begin(a, [other()])
    await closeAny()
    const leaving = openWriting('次の患者の目標', haruko2)
    await pause(100)
    await (result === '成功' ? held.release() : held.answer(a.refuse()))
    await leaving
    await pause()
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(haruko2.name)
    expect(writing()).toBe(true)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(box('達成の目標').value).toBe('次の患者の目標')
    expect(box('行動の目標').value).toBe('')
    expect(locked(box('達成の目標'))).toBe(false)
    for (const word of FORMER) expect(page(), word).not.toContain(squeeze(word))
    expect(page()).not.toContain('を確定しました')

    // 今の患者の文書へは、その患者・その版の番号で書く
    type(box('行動の目標'), '次の患者に打った文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-2').cells.behavior_goal?.text).toBe('次の患者に打った文'))
    const saved = desk.of(savePut).filter((c) => c.path.includes('doc-2'))
    expect(saved.map((c) => [c.body.patientId, c.body.encounterId, c.body.expectedRevision])).toEqual([['p-2', 'e-2', 1]])
    expect(desk.find('doc-1').cells.behavior_goal?.text ?? '').not.toContain('次の患者')
  })
})

describe('DOC-V13・HZ-110 捨てた書き込みの結果を、黙って消さない（20.13 の5）', () => {
  it('確定の応答が、別の患者を開いた後に届いた：枠で知らせ、前の患者の氏名を出さない', async () => {
    const { held } = await begin(acts.find((a) => a.name === '確定')!, [other()])
    await closeAny()
    const leaving = openWriting('次の患者の目標', haruko2)
    await pause(100)
    await held.release()
    await leaving
    await waitPage('別の患者を開いたため、前の患者の文書の操作')
    await waitPage('前の患者の「文書」を開いて確かめてください。')
    expect(page()).not.toContain('架空春子')
  })

  it('確定の応答が、同じ患者の別の文書を開いた後に届いた：今の文書に当てず、どの文書のことかを書いて知らせる', async () => {
    const { desk, held } = await begin(acts.find((a) => a.name === '確定')!, [letter('doc-l')])
    await closeAny()
    press('診察に戻る')
    await openDocTab()
    await waitFor(() => expect(squeeze(docPane().textContent)).toContain('診療情報提供書'))
    const rows = within(docPane()).getAllByRole('button', { name: '続きを書く' })
    fireEvent.click(rows.at(-1)!) // 残る下書きは紹介状だけ
    await waitFor(() => expect(sheet().querySelector('textarea')).not.toBeNull())
    await waitFor(() => expect(box('紹介の目的').value).toBe('架空の紹介の目的'))
    await held.release()
    await waitFor(() => expect(page()).toMatch(/療養計画書（.*の受付）の確定の結果を、画面に出しませんでした。/))
    expect(writing()).toBe(true)
    expect(box('紹介の目的').value).toBe('架空の紹介の目的')
    expect(locked(box('紹介の目的'))).toBe(false)
    expect(page()).not.toContain('第1版を確定しました')
    expect(desk.find('doc-l').status).toBe('draft')
  })

  it('離れようとした後に、書きかけの保存が失敗した：移らずに入力を残すか、移った先で保存できなかったことを知らせる（黙って消さない）', async () => {
    const { desk, held } = await begin(acts[0]!, [other()])
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    await pause(100)
    await held.answer(new Response('', { status: 500 }))
    await pause(100)
    const stayed = writing() && box('行動の目標').value === '前の患者に打った文'
    expect(stayed || page().includes('前に開いていた文書の、最後の入力を保存できませんでした。'), '保存できなかった入力が、知らせなく消えた').toBe(true)
    expect(desk.writes().every((c) => c.path.includes('doc-1') && c.body.patientId === 'p-1')).toBe(true)
  })

  it('成功した自動の保存は、知らせない', async () => {
    const { held } = await begin(acts[0]!, [other()])
    const leaving = openWriting('次の患者の目標', haruko2)
    await pause(100)
    await held.release()
    await leaving
    await pause()
    expect(page()).not.toContain('結果を画面に出しませんでした')
    expect(page()).not.toContain('最後の入力を保存できませんでした')
  })
})

describe('DOC-V13・HZ-006 画面が消えた後（ロック・ログアウト・失効）は、続きの要求を1つも送らない', () => {
  it.each(acts.map((a) => [a.name, a] as const))('%s：応答が届いても、読み直し・次の保存・確定を送らない', async (_n, a) => {
    const { desk, held } = await begin(a, [])
    unmount()
    const sent = desk.calls.length
    await held.release()
    await pause(100)
    expect(desk.calls.slice(sent).map((c) => `${c.method} ${c.path}`)).toEqual([])
    expect(page()).toBe('')
  })

  it('書きかけがあるまま消えた：自動の保存の時間が来ても送らない（次の利用者のセッションで送らない）', async () => {
    const desk = start([mine()])
    await openWriting('前の患者の目標')
    type(box('行動の目標'), '保存する前の文')
    unmount()
    const sent = desk.calls.length
    await pause(3500)
    expect(desk.calls.slice(sent)).toEqual([])
  })
})

describe('DOC-V13・HZ-007 応答の患者・文書の ID が今と違えば、欄を出さない（20.13 の4）', () => {
  it.each<[string, (d: Desk) => object]>([
    ['別の患者の文書', (d) => d.document(d.find('doc-2'))],
    ['同じ患者の別の文書', (d) => d.document(d.find('doc-l'))],
  ])('下書きの読みが%sを返した', async (_n, body) => {
    const desk = start([mine(), other(), letter('doc-l')])
    desk.answer(documentRead, (c) => (c.path.endsWith('doc-1') ? new Response(JSON.stringify(body(desk)), { status: 200, headers: { 'Content-Type': 'application/json' } }) : new Response('', { status: 404 })))
    const opening = openWriting('前の患者の目標').catch(() => undefined) // 欄が出ないので、開き終わらない
    await waitFor(() => expect(desk.of(documentRead)).toHaveLength(1), { timeout: 5000 })
    await pause(100)
    for (const word of ['次の患者の目標', '架空の紹介の目的']) expect(page()).not.toContain(word)
    expect([...document.querySelectorAll('textarea')].map((t) => t.value)).not.toContain('次の患者の目標')
    expect(desk.of(savePut)).toEqual([])
    await opening
  })
})
