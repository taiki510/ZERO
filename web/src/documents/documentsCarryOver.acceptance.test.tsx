// #550 の E2a（PR #1318）のレビューで E2b に回した指摘のうち、画面の振る舞いで確かめられるものの受入テスト。実装より先に qa が書いた。
// 出どころ：#550 のコメント「E2b への持ち越し」の 1〜5・9〜11（番号は、そのコメントのもの）。6（取消・ほかの医師の破棄・訂正の下書きの破棄の画面）は documentsAmend.acceptance.test.tsx。7（検査結果から戻る道）と 8（写す元に確定時刻）は、画面の設計で決まっていないので書いていない。
// どれも、直す前（E2a の実装）では落ちることを確かめた。架空の患者・職員・値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  anyCounts, box, candidatesRead, copyCheck, doctor, documentRead, docPane, earlier, insert, json, listRead, locked, near, open, openDocTab, openExam, openRef, openWriting, page, pause, plan, press, problem, refPane, row, saveButton, savePut, squeeze, start, type, waitPage,
} from './documentsCounterKit.test'
import type { Call, Doc, Json } from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })

const mine = (over: Partial<Doc> = {}): Doc => plan('doc-1', over)
const sentText = (c: Call, key: string) => ((c.body.fields ?? []) as Json[]).find((f) => f.fieldKey === key)?.text

describe('HZ-599 持ち越し1：一覧を読んでいる間に件数を読み直しても、「文書を読み込んでいます…」のまま止まらない', () => {
  it('直前の交付の［読み直す］を、一覧の応答を待つ間に押す：一覧が届けば行が出て、件数も出る', async () => {
    const desk = start([mine()], (d) => d.answer(anyCounts, () => json({ status: 500 }, 500)))
    await openExam()
    await waitPage('療養計画書の直前の交付：読み込めませんでした。')
    const held = desk.hold(listRead)
    await openDocTab()
    await waitFor(() => expect(held.arrived()).toBe(true))
    fireEvent.click(near('療養計画書の直前の交付：読み込めませんでした。', '読み直す')!)
    await pause()
    await held.release()
    await waitFor(() => expect(within(docPane()).queryByRole('button', { name: /^続きを書く/ }), '一覧の行が出ない').not.toBeNull())
    expect(squeeze(docPane().textContent)).not.toContain('文書を読み込んでいます')
    await waitPage('療養計画書の交付の記録なし')
  })
})

describe('HZ-110・HZ-593 持ち越し2：写す前の保存を待つ間に、写す先の欄に打った文が、確かめなしに消えない', () => {
  it('空の「指導の内容」に写すと決めて［選んだ欄を写す］を押し、保存を待つ間に同じ欄に打とうとする：打てないか、打った文が残る', async () => {
    const desk = start([mine(), earlier()])
    await openWriting()
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
    type(box('行動の目標'), '先に打った文')
    fireEvent.click(copyCheck('指導の内容')!)
    const held = desk.hold(savePut)
    press(/^選んだ欄を写す/, refPane())
    await waitFor(() => expect(held.arrived()).toBe(true))
    const typed = '待つ間に打った文'
    if (locked(box('指導の内容'))) {
      await held.release()
      await waitFor(() => expect(box('指導の内容').value).toBe('前回の指導の文'))
      return
    }
    type(box('指導の内容'), typed)
    await held.release()
    await pause(300)
    // 写しは、打った文があると分かった所で確かめ直すか、やめる。黙って前回の文に替えない
    expect(box('指導の内容').value).toBe(typed)
    expect(desk.find('doc-1').cells.guidance?.text ?? '').not.toBe('前回の指導の文')
  })
})

describe('HZ-110 持ち越し3：使えない文字（制御文字）で保存が断られたとき、どの欄かが分かる', () => {
  // 本物は、text の欄の制御文字を 400 field-invalid（fieldKey・items つき）で断る（DocumentService.Draft.cs の ReadFields）
  it.each([['行動の目標', 'behavior_goal'], ['指導の内容', 'guidance']] as const)('「%s」に制御文字の入った文を貼る：その欄の名前を出し、入力を残す', async (label, key) => {
    const desk = start([mine()], (d) => d.answer((c) => savePut(c) && String(sentText(c, key)).includes('\u0007'), () => problem(400, 'field-invalid', { fieldKey: key, items: ['text'] }), true))
    await openWriting()
    type(box(label), '貼り付けた文\u0007の続き')
    fireEvent.click(saveButton())
    await pause(300)
    const told = [...screen.queryAllByRole('alert'), ...screen.queryAllByRole('status')].some((n) => squeeze(n.textContent).includes(label))
    expect(told || /文字/.test(squeeze(row(label).textContent)), `「${label}」に使えない文字があることが、どこにも出ない`).toBe(true)
    expect(box(label).value).toContain('貼り付けた文')
    // 直せば保存できる
    type(box(label), '直した文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells[key]?.text).toBe('直した文'))
  })
})

describe('HZ-110 持ち越し4・9：ロックの前に書きかけを送り、消えたときは解いた後に知らせる', () => {
  const lockScreen = () => screen.findByRole('dialog', { name: '画面ロック' })
  const LOST = '保存していない入力がありました'
  const unlock = async () => {
    const d = await lockScreen()
    await pause()
    fireEvent.change(within(d).getByLabelText('パスワード'), { target: { value: '架空の値' } })
    fireEvent.change(within(d).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
    fireEvent.click(within(d).getByRole('button', { name: '再認証' }))
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await pause()
  }

  it('4：［ロック］を押すと、打ったばかりの文を、ロックより先に送る', async () => {
    const c = open([mine()], doctor)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openWriting()
    type(box('行動の目標'), 'ロックの直前に打った文')
    press('ロック')
    await lockScreen()
    await waitFor(() => expect(c.of(savePut).length, '書きかけを送っていない').toBeGreaterThan(0))
    expect(sentText(c.of(savePut).at(-1)!, 'behavior_goal')).toBe('ロックの直前に打った文')
    const order = c.calls.map((k) => k.path)
    expect(order.lastIndexOf('/api/documents/doc-1/draft')).toBeLessThan(order.indexOf('/api/auth/lock'))
    expect(c.find('doc-1').cells.behavior_goal?.text).toBe('ロックの直前に打った文')
    expect(page()).not.toContain('ロックの直前に打った文')
  })

  it('9：別のタブでロックされ、最後の入力を保存できなかった：同じ人が解いた後に、文書に保存していない入力があったことだけを知らせる（患者の氏名も中身も出さない）', async () => {
    const c = open([mine()], doctor)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openWriting()
    type(box('行動の目標'), '別のタブでロックされた後に打った文')
    c.locked = true
    fireEvent.click(saveButton())
    await lockScreen()
    for (const t of ['架空春子', '別のタブでロックされた後に打った文', LOST]) expect(page(), t).not.toContain(t)
    await unlock()
    const notice = await waitFor(() => {
      const found = [...screen.queryAllByRole('status'), ...screen.queryAllByRole('alert')].find((n) => squeeze(n.textContent).includes(LOST))
      expect(found, '消えたことを知らせていない').toBeDefined()
      return squeeze(found!.textContent)
    })
    expect(notice).toContain('文書')
    for (const t of ['架空春子', '別のタブでロックされた後に打った文']) expect(notice).not.toContain(t)
    expect(c.find('doc-1').cells.behavior_goal).toBeUndefined()
  })

  it('9：保存してからロックしたときは、消えたと知らせない', async () => {
    const c = open([mine()], doctor)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openWriting()
    type(box('行動の目標'), '保存した文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(c.find('doc-1').cells.behavior_goal?.text).toBe('保存した文'))
    await pause()
    press('ロック')
    await unlock()
    expect(page()).not.toContain(LOST)
  })
})

describe('HZ-586・HZ-588 持ち越し5・11：差し込む値の候補を、今の状態で選び直せる', () => {
  it('5：差し込んだら元が変わっていた（409 document-source-not-current）：候補を読み直すか［読み直す］を出し、古い候補を選ばせ続けない', async () => {
    const desk = start([mine()])
    await openWriting()
    await openRef(/^差し込む値/)
    await waitFor(() => expect(refPane().textContent).toContain('58.4'))
    const reads = desk.of(candidatesRead).length
    desk.sources.find((s) => s.sourceId === 'w-today')!.state = 'withdrawn'
    await insert('58.4')
    await pause(300)
    if (desk.of(candidatesRead).length === reads) {
      const again = within(refPane()).queryAllByRole('button', { name: /読み直す/ })
      expect(again.length, '候補を読み直す道がない').toBeGreaterThan(0)
      fireEvent.click(again[0]!)
    }
    await waitFor(() => expect(desk.of(candidatesRead).length).toBeGreaterThan(reads))
    await waitFor(() => expect(squeeze(refPane().textContent)).not.toContain('58.4'))
  })

  it('11：候補の見出しの単位は、紙と同じ「mmHg」で書く（「mm[Hg]」と書かない）', async () => {
    const desk = start([mine()])
    const unit = (body: Json): Json => ({ ...body, draft: { ...(body.draft as Json), fields: ((body.draft as Json).fields as Json[]).map((f) => (f.fieldKey === 'weight' ? { ...f, label: '血圧の上', unitText: 'mm[Hg]' } : f)) } })
    desk.answer(documentRead, () => json(unit(desk.document(desk.find('doc-1')))), true)
    await openWriting()
    await openRef(/^差し込む値/)
    await waitFor(() => expect(squeeze(refPane().textContent)).toContain('血圧の上'))
    expect(refPane().textContent).not.toContain('mm[Hg]')
    expect(refPane().textContent).toContain('mmHg')
  })
})

describe('HZ-110 持ち越し10：保存に失敗した文に、次にすることを書く', () => {
  it('500：入力が残っていることと、通信を確かめてもう一度保存することを書く', async () => {
    const desk = start([mine()])
    await openWriting()
    type(box('行動の目標'), '打った文')
    desk.answer(savePut, () => json({ status: 500 }, 500), true)
    fireEvent.click(saveButton())
    await waitPage('通信を確かめて、もう一度［下書きを保存する］を押してください。')
    expect(box('行動の目標').value).toBe('打った文')
  })
})
