// 文書の一覧と窓口（DO）で、実装のときに決めた振る舞いの試験（docs/specs/documents.md 20.8・28節）。受入テストの部品（偽のサーバー）を使う。架空の値だけを使う。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { DocumentCounts } from './api'
import { CountsBoard } from './documentCounts'
import type { Counter, Doc } from './documentsCounterKit.test'
import {
  afterPrint, box, clerk, close, detailText, doctor, documentRead, fixedPlan, focusText, handoverWin, haruko2, inWin, json, NOW, OLD, open, openPrint, openSelected, openWriting, page, papersOnPage, pause, plan, press, pressable, PRINT, printed, printPost, printThrough, printWin, record, runPrint, savePut, server500, shut, squeeze, tap, textOf, type, button, waitPage, withValues,
} from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })
afterEach(close)

const TITLE = '療養計画書A'
const SHARED = { goal: { text: '同じ文の目標' } }
const TEXT =
  '印刷用に届いた内容が、この窓の患者・文書・版と合わなかったため、紙は出ていません。印刷の記録は残っていることがあります。［閉じる］を押し、患者と文書を確かめてから、もう一度印刷してください。また同じ知らせが出たら、印刷をやめて管理者に知らせてください。'
type Json = Record<string, unknown>

const wrong: readonly { name: string; make: (c: Counter) => { doc: Doc; version: number } }[] = [
  { name: '別の患者の紙', make: (c) => { c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2', cells: SHARED }), { title: TITLE }); return { doc: c.find('doc-9'), version: 1 } } },
  { name: '同じ患者の、別の文書の紙', make: (c) => { c.put(fixedPlan('doc-2', OLD), { title: TITLE }); return { doc: c.find('doc-2'), version: 1 } } },
  { name: '訂正する前の版の紙', make: (c) => ({ doc: c.find('doc-1'), version: 1 }) },
]
async function openWrong(w: (typeof wrong)[number]): Promise<Counter> {
  const c = open([], clerk, (x) => {
    x.put(fixedPlan('doc-1', { cells: SHARED }), { title: TITLE })
    if (w.name !== '訂正する前の版の紙') return
    x.corrected('doc-1')
    x.fact(x.find('doc-1')).versions[1]!.cells = SHARED
    x.find('doc-1').cells = SHARED
  })
  await openSelected(c, TITLE)
  await openPrint()
  return c
}

describe('HZ-006・HZ-590 印刷の応答が、窓で確かめた紙と違う（documents.md 20.8）', () => {
  it.each(wrong.flatMap((w) => [[w.name, '最初の応答（201）', w, false], [w.name, '送り直し（200）', w, true]] as const))('%s・%s：文の全体が窓に出て、押せるのは［閉じる］だけ、フォーカスは知らせ', async (_a, _b, w, again) => {
    const c = await openWrong(w)
    const { doc, version } = w.make(c)
    if (again) {
      c.lose(printPost)
      await tap(runPrint())
      await waitPage('印刷の記録ができたか分かりません。')
    }
    c.answer(printPost, () => json(c.printBody(doc, { printId: 'print-x', printNumber: 1, printedAt: NOW }, version), again ? 200 : 201))
    await tap(again ? inWin(printWin(), 'もう一度試す') : runPrint())
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze(TEXT)))
    expect(within(printWin()!).getAllByRole('button').map((b) => squeeze(b.textContent))).toEqual(['閉じる'])
    expect(focusText()).toContain(squeeze(TEXT))
    expect(papersOnPage()).toEqual([])
    expect(printed).toHaveLength(0)
    // 閉じると一覧と文書を読み直し、フォーカスは［内容を確かめて印刷する］へ。開き直しは新しい番号で、正しい紙なら刷れる
    const reads = c.of(documentRead).length
    const before = c.of(printPost).at(-1)!.body.requestId
    await shut(printWin())
    await waitFor(() => expect(c.of(documentRead).length).toBeGreaterThan(reads))
    expect(document.activeElement).toBe(button(PRINT))
    await openPrint()
    expect(textOf(printWin())).not.toContain(squeeze('合わなかったため'))
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(c.of(printPost).at(-1)!.body.requestId).not.toBe(before)
  })

  it('2枚の紙で、2枚目だけが別の文書の中身：1枚も刷らない', async () => {
    const twoPages = (body: Json, second = '2枚目の文'): Json => {
      const paper = body.paper as { pages: Json[] }
      const page2 = { ...paper.pages[0], lines: [{ label: '', text: second, isState: false }], pageText: '2枚中 2枚目' }
      return { ...body, paper: { ...paper, pageCount: 2, pages: [{ ...paper.pages[0], pageText: '2枚中 1枚目' }, page2] } }
    }
    const c = open([], clerk, (x) => {
      x.put(withValues('doc-1'), { title: TITLE })
      x.answer(documentRead, () => json(twoPages(x.document(x.find('doc-1')) as Json)), true)
    })
    await openSelected(c, TITLE)
    await openPrint()
    expect(textOf(printWin())).toContain('A4で2枚')
    c.answer(printPost, () => json(twoPages(c.printBody(c.find('doc-1'), { printId: 'print-x', printNumber: 1, printedAt: NOW }, 1) as Json, '別の文書の2枚目'), 201))
    await tap(runPrint())
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze(TEXT)))
    expect(page()).not.toContain('別の文書の2枚目')
    expect(printed).toHaveLength(0)
    await shut(printWin())
    await openPrint()
    c.answer(printPost, () => json(twoPages(c.printBody(c.find('doc-1'), { printId: 'print-y', printNumber: 2, printedAt: NOW }, 1) as Json), 201))
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
  })
})

describe('HZ-590 刷った後に新しい版へ置き換わった', () => {
  it('窓を閉じると選択を外し、選び直すまで印刷も交付もできない（手元の古い紙を、新しい版として渡させない）', async () => {
    const c = open([], clerk, (x) => void x.put(withValues('doc-1'), { title: TITLE }))
    await openSelected(c, TITLE)
    await printThrough()
    c.corrected('doc-1')
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain('この紙は渡さないでください。'))
    await shut(handoverWin())
    await waitPage('新しい版（第2版）に置き換わりました。一覧から選び直してください。')
    expect(detailText()).toContain('左の一覧から文書を選んでください。')
    expect(pressable(button(PRINT))).toBe(false)
    expect(document.activeElement).not.toBe(document.body)
  })
  it('印刷の画面を出している間に置き換わった：交付の窓へ進まず、渡さないよう書く', async () => {
    const c = open([], clerk, (x) => void x.put(withValues('doc-1'), { title: TITLE }))
    await openSelected(c, TITLE)
    await openPrint()
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    c.corrected('doc-1')
    await afterPrint()
    await waitFor(() => expect(textOf(printWin())).toContain('この紙は渡さないでください。'))
    expect(handoverWin()).toBeNull()
  })
})

describe('UI-5-11 応答を待ってから開く窓', () => {
  it('読み直しを待つ間にログアウトを始めた：印刷の窓を開かない', async () => {
    const c = open([], clerk, (x) => void x.put(withValues('doc-1'), { title: TITLE }))
    await openSelected(c, TITLE)
    const read = c.hold(documentRead)
    fireEvent.click(button(PRINT)!)
    await waitFor(() => expect(read.arrived()).toBe(true))
    const out = c.hold((k) => k.path === '/api/auth/logout')
    press('ログアウト')
    await waitFor(() => expect(out.arrived()).toBe(true))
    await read.release()
    await pause()
    expect(printWin()).toBeNull()
  })
})

describe('HZ-599 件数の保管役：始めた順で当てる', () => {
  const counts = (undelivered: number): DocumentCounts => ({ undelivered, undeliveredPreviousEncounters: 0, inProgress: 0, needsAttention: undefined, draftsByEncounter: [], review: null })
  const shown = (b: CountsBoard) => {
    const s = b.get()
    return s.kind === 'ok' ? s.counts.undelivered : s.kind
  }
  it('後から始めた読みの数を、遅れて届いた前の読みの数で戻さない', () => {
    const b = new CountsBoard('p-1', null, false)
    const [old, next] = [b.begin(), b.begin()]
    b.settle(next, { counts: counts(0) })
    b.settle(old, { counts: counts(2) })
    expect(shown(b)).toBe(0)
  })
  it('前の読みの失敗で、後の読みの数を消さない。最後に始めた読みが失敗したら「読めない」にする（古い数を今の数に見せない）', () => {
    const b = new CountsBoard('p-1', null, false)
    const [old, next] = [b.begin(), b.begin()]
    b.settle(next, { counts: counts(1) })
    b.settle(old, 'failed')
    expect(shown(b)).toBe(1)
    b.settle(b.begin(), 'failed')
    expect(shown(b)).toBe('failed')
  })
  it('最後に始めた読みが失敗した後に、前の読みの数が遅れて届いても、「読めない」のまま（古い「未交付 0件」に戻さない）', () => {
    const b = new CountsBoard('p-1', null, false)
    const [old, next] = [b.begin(), b.begin()]
    b.settle(next, 'failed')
    b.settle(old, { counts: counts(0) })
    expect(shown(b)).toBe('failed')
    b.settle(b.begin(), { counts: counts(1) })
    expect(shown(b)).toBe(1)
  })
})

describe('HZ-110 ロックの前の保存（documents.md 28節）', () => {
  const LOST = '保存していない入力がありました'
  const unlock = async () => {
    const d = await screen.findByRole('dialog', { name: '画面ロック' })
    await pause()
    fireEvent.change(within(d).getByLabelText('パスワード'), { target: { value: '架空の値' } })
    fireEvent.change(within(d).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
    fireEvent.click(within(d).getByRole('button', { name: '再認証' }))
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await pause()
  }
  const write = async (text: string) => {
    const c = open([plan('doc-1')], doctor)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openWriting()
    type(box('行動の目標'), text)
    return c
  }
  it('［ロック］の直前の保存が断られた：解いた後に、消えたことを知らせる', async () => {
    const c = await write('ロックの直前の文')
    c.answer(savePut, server500)
    press('ロック')
    await unlock()
    await waitPage(LOST)
    expect(page()).not.toContain('ロックの直前の文')
  })
  it('保存の失敗が、ロックを解いた後に分かった：そのときに知らせる（知らせないまま終えない）', async () => {
    const c = await write('遅れて失敗する文')
    const held = c.hold(savePut)
    press('ロック')
    await waitFor(() => expect(held.arrived()).toBe(true))
    await unlock()
    expect(page()).not.toContain(LOST)
    await held.answer(server500())
    await waitPage(LOST)
  })
  it('「戻る」で復元された後に、サーバーの側でロックされていたと分かった：解いた後に、消えたことを知らせる（#1402。web-shell.md 2.3節）', async () => {
    const c = await write('復元の前に書いた文')
    c.locked = true
    const restored = (type: string) => act(() => void window.dispatchEvent(Object.defineProperty(new Event(type), 'persisted', { value: true })))
    restored('pagehide')
    restored('pageshow')
    await unlock()
    await waitPage(LOST)
    expect(page()).not.toContain('復元の前に書いた文')
  })
})
