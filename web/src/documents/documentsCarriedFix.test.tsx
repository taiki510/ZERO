// 文書の一覧と窓口（DO）で、PR #1374 の推奨のうち、写しの窓と一緒に直すとしたものの試験（#550 の申し送り。docs/specs/documents.md 20.9・20.13・30節）。受入テストの部品（偽のサーバー）を使う。架空の値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Counter } from './documentsCounterKit.test'
import {
  button, clerk, close, detailText, documentRead, fixedPlan, focusText, HANDOVER, handoverPost, handoverWin, haruko, haruko2, inWin, know, listRead, near, open, openDocuments, openPrint, openSelected, page, pause, pressable, PRINT, printPost, printThrough, printWin, record, runPrint,
  select, server500, squeeze, tap, textOf, waitPage, withValues,
} from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })
afterEach(close)

const A = '療養計画書A'
const B = '紹介状B'
const KEEP = '確かめるまで、紙を渡さないでください。'
const REPLACED = `${A}は、新しい版（第2版）に置き換わりました。紙が手元にあれば、渡さないでください。一覧から選び直してください。`

const start = async () => {
  const c = open([], clerk, (x) => {
    x.put(withValues('doc-1'), { title: A })
    x.put(fixedPlan('doc-2', { encounterId: 'e-old', entryDate: '2026-08-27', finalizedAt: '2026-08-27T02:00:00Z', savedAt: '2026-08-27T01:50:00Z' }), { title: B })
  })
  await openSelected(c, A)
  return c
}
/** 第1版を刷って交付を記録したが、応答だけが失われた。 */
const lost = async (): Promise<Counter> => {
  const c = await start()
  await printThrough()
  c.lose(handoverPost)
  await record()
  await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('記録できたか分かりません。')))
  return c
}
const notSelected = () => {
  expect(detailText()).toContain('左の一覧から文書を選んでください。')
  for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
}

it('HZ-590・HZ-592 確かめ直しで外した選択が、後から届いた一覧で新しい版に戻らない（一覧も読めなかった後）', async () => {
  const c = await lost()
  c.corrected('doc-1')
  c.answer(documentRead, server500)
  c.answer(listRead, server500)
  await tap(inWin(handoverWin(), '記録されたか確かめる'))
  await waitPage('渡してよいかを確かめられませんでした。確かめるまで紙を渡さないでください。')
  await waitPage('ないとは限りません。') // 一覧も読めていない
  const list = c.hold(listRead)
  fireEvent.click(near('渡してよいかを確かめられませんでした。', '読み直す')!)
  await waitPage('新しい版（第2版）があります。一覧から選び直してください。')
  await list.release()
  await pause()
  notSelected()
})

describe('HZ-590・HZ-592 結果が分からないまま窓を閉じた', () => {
  it('交付：その間に第2版ができていれば、選択を外して、手元の紙を渡さないよう知らせる', async () => {
    const c = await lost()
    c.corrected('doc-1')
    await tap(inWin(handoverWin(), '閉じる'))
    await waitPage(REPLACED)
    notSelected()
    expect(focusText()).toContain('置き換わりました')
  })
  it('印刷：同じ', async () => {
    const c = await start()
    await openPrint()
    c.lose(printPost)
    await tap(runPrint())
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze('印刷の記録ができたか分かりません。')))
    c.corrected('doc-1')
    await tap(inWin(printWin(), '閉じる'))
    await waitPage(REPLACED)
    notSelected()
  })
  it('版が替わっていなければ、選んだまま知らせも出さない', async () => {
    await lost()
    await tap(inWin(handoverWin(), '閉じる'))
    await pause()
    expect(page()).not.toContain('置き換わりました')
    expect(detailText()).toContain('目標の文〔doc-1〕')
  })
  it('閉じた後に別の文書を選んだら、その文書の選択を外さない', async () => {
    const c = await lost()
    c.corrected('doc-1')
    const read = c.hold(documentRead)
    await tap(inWin(handoverWin(), '閉じる'))
    await waitFor(() => expect(read.arrived()).toBe(true))
    await select(B)
    await read.release()
    await pause()
    expect(page()).not.toContain('置き換わりました')
    expect(detailText()).toContain('目標の文〔doc-2〕')
  })
})

describe('HZ-592 枠の知らせ「確かめるまで、紙を渡さないでください。」', () => {
  /** 文書 A の交付を確かめ直している間に、文書 B を選んだ。 */
  const moved = async () => {
    const c = await lost()
    const read = c.hold(documentRead)
    await tap(inWin(handoverWin(), '記録されたか確かめる'))
    await waitFor(() => expect(read.arrived()).toBe(true))
    await select(B)
    await waitPage(`${A}（2026/12/12 の受付）の交付の記録の結果を、画面に出しませんでした。文書を開いて確かめてください。${KEEP}`)
    return c
  }
  it('次に捨てた印刷の知らせで消えず、並んで残る。閉じるのは1つずつ', async () => {
    const c = await moved()
    await openPrint()
    const print = c.hold(printPost)
    await tap(runPrint())
    await waitFor(() => expect(print.arrived()).toBe(true))
    await tap(inWin(printWin(), '閉じる'))
    await print.release()
    const second = `${B}（2026/08/27 の受付）の印刷の結果を、画面に出しませんでした。`
    await waitPage(second)
    expect(page()).toContain(squeeze(KEEP))
    expect(page()).toContain(squeeze(`${A}（2026/12/12 の受付）の交付の記録の結果を`))
    fireEvent.click(near(second, 'この知らせを閉じる')!)
    await waitFor(() => expect(page()).not.toContain(squeeze(second)))
    expect(page()).toContain(squeeze(KEEP))
  })
  it('受付一覧から同じ患者を開き直しても「別の患者」と書かず、文書の名前のまま。別の患者を開けば、文書の名前を出さない', async () => {
    const c = await moved()
    c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2' }), { title: '療養計画書Z' })
    know(c)
    const reception = () => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /^受付一覧/ }))
    reception()
    await openDocuments(haruko)
    await waitPage(`${A}（2026/12/12 の受付）の交付の記録の結果を、画面に出しませんでした。文書を開いて確かめてください。${KEEP}`)
    expect(page()).not.toContain('別の患者を開いたため')
    reception()
    await openDocuments(haruko2)
    await waitPage(`別の患者を開いたため、前の患者の文書の操作（交付の記録）の結果を画面に出しませんでした。前の患者の「文書」を開いて確かめてください。${KEEP}`)
    expect(page()).not.toContain(A)
  })
})
