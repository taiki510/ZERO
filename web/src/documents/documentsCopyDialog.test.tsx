// 写しの窓（#550。docs/specs/documents.md 30節）の、実装で決めた振る舞い。受入条件の試験は documentsCopy*.acceptance.test.tsx。偽のサーバーと補助は documentsCopyKit.test.tsx。架空の患者・値だけを使う。
import { fireEvent, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  again, copyPost, copyText, detailText, earlier, fixedPlan, focusText, json, mixed, oldButton, oldCopy, openCopy, openCopyDesk, openSelected, outsidePaper, page, papersOnPage, paperSeen, pause, physician, printed, problem, readyCopy, runCopy, select, sendCopy, sourceOf, squeeze, tap, UNKNOWN, versionRead,
  withValues,
} from './documentsCopyKit.test'
import type { CopyDesk } from './documentsCopyKit.test'

vi.setConfig({ testTimeout: 30_000 })
const EARLIER = '前に送った印刷の記録が残っていることがあります。'

const start = async (make: (c: CopyDesk) => void = (c) => c.put(withValues('doc-1'))): Promise<CopyDesk> => {
  const c = openCopyDesk(physician, make)
  await openSelected(c, '療養計画書')
  return c
}
/** 印刷の応答が失われ、結果が分からないところまで。 */
async function lost(make?: (c: CopyDesk) => void): Promise<CopyDesk> {
  const c = await start(make)
  await readyCopy()
  c.lose(copyPost)
  await sendCopy()
  await waitFor(() => expect(copyText()).toContain(squeeze(UNKNOWN)))
  return c
}

describe('REQ-331 HZ-592 結果が分からない後に断られた：最初に送った印刷の記録のことを落とさない', () => {
  it.each([
    ['元が変わった（409 print-content-changed）', (c: CopyDesk) => { sourceOf(c, 'w-today').state = 'superseded' }],
    ['結び付け直した結果が未確認（409 lab-result-unreviewed）', (c: CopyDesk) => { sourceOf(c, 'a-nov').linkReviewMissing = true }],
    ['元を読めない（503）', (c: CopyDesk) => { sourceOf(c, 'a-nov').state = 'unknown' }],
  ])('%s', async (_n, happen) => {
    const c = await lost()
    happen(c)
    await tap(again(), '［もう一度試す］')
    await waitFor(() => expect(copyText()).toContain(EARLIER))
    expect(printed).toEqual([])
    expect(papersOnPage()).toEqual([])
  })

  it('患者か受付が合わない（409 document-context-mismatch）：窓を閉じ、「何も保存していません」とは書かない', async () => {
    const c = await lost()
    c.answer(copyPost, () => problem(409, 'document-context-mismatch'))
    await tap(again(), '［もう一度試す］')
    await waitFor(() => expect(page()).toContain('患者か受付が合いません'))
    expect(page()).toContain(EARLIER)
    expect(page()).not.toContain('何も保存していません')
  })
})

describe('UI-7-6 写しの窓の待つ間のフォーカス', () => {
  it('送っている間と、断られた後の読み直しの間も、フォーカスが窓の外（body）に落ちない', async () => {
    const c = await start()
    await readyCopy()
    sourceOf(c, 'w-today').state = 'superseded'
    const print = c.hold(copyPost)
    runCopy()!.focus()
    await sendCopy()
    expect(focusText()).toContain('閉じても、記録は進んでいることがあります。')
    const read = c.hold(versionRead)
    await print.release()
    await waitFor(() => expect(focusText()).toContain('変わった印'))
    await read.release()
    await pause()
    expect(focusText()).toContain('変わった印')
  })
})

it('HZ-006 別の患者の値なのに、確かめた印を送る行の ID が応答にない：「確かめた」と送れないので、窓を開かない', async () => {
  const c = await start((x) => mixed(x))
  c.answer(versionRead, () => {
    const body = c.versionBody(c.find('doc-1')) as { fields: { source?: { sourceRowId?: unknown } | null }[] }
    for (const f of body.fields) if (f.source != null) delete f.source.sourceRowId
    return json(body)
  })
  await expect(readyCopy()).rejects.toThrow()
  expect(page()).toContain('この版を読み込めませんでした。')
})

describe('HZ-588 DOC-V20 写した元（2026/08/27）と、そのさらに元（2026/06/04）の両方が変わった（6.7・20.10）', () => {
  const READ_AGAIN = '別の患者の内容が含まれていないか、写した文を読み直してください。'
  const direct = { superseded: '2026/08/27 の療養計画書は第2版になりました。', cancelled: `2026/08/27 の療養計画書は取消されました。${READ_AGAIN}` }
  const further = { superseded: '写した元の療養計画書（2026/06/04）が、第2版に訂正されました。', cancelled: `写した元の療養計画書（2026/06/04）が取消されました。${READ_AGAIN}` }
  const mark = { superseded: '写した元が訂正された', cancelled: '写した元が取消された' }
  type End = keyof typeof mark

  /** doc-jun → doc-aug → doc-1 と写した目標。部品の台帳は1つ前までしかたどらないので、さらに元の知らせは、本物の応答（DocumentState.Notices・NoticeBody）と同じ形で足す。 */
  const chained = (aug: End, jun: End) => (c: CopyDesk) => {
    c.put(earlier('doc-aug'), { title: '前の計画' })
    c.put(withValues('doc-1'))
    const d = c.find('doc-1')
    c.fact(d).versions[0]!.cells = d.cells = { ...d.cells, goal: { text: '前回の目標の文', copiedFrom: 'doc-aug-v1' } }
    if (aug === 'superseded') c.corrected('doc-aug')
    else c.cancelledElsewhere('doc-aug')
    const own = c.notices.bind(c)
    c.notices = (x) => [
      ...own(x),
      ...(x.documentId === 'doc-1' ? [{ fieldKey: 'goal', kind: `copied_${jun}`, observedId: 'doc-jun-v2', document: { id: 'doc-jun', number: 1, currentNumber: 2, date: '2026-06-04' } }] : []),
    ]
  }
  const times = (text: string, words: string) => text.split(squeeze(words)).length - 1

  it.each([
    ['superseded', 'cancelled'],
    ['cancelled', 'cancelled'],
    ['superseded', 'superseded'],
    ['cancelled', 'superseded'],
  ] as const)('写した元が %s・さらに元が %s：どちらの文も、紙の外の「確定の後に変わったこと」に1回ずつ出る', async (aug, jun) => {
    await start(chained(aug, jun))
    await openCopy()
    const text = outsidePaper()
    expect(times(text, `${mark[aug]}：${direct[aug]}`), '直接の元').toBe(1)
    expect(times(text, further[jun]), 'さらに元').toBe(1)
    expect(text, '直接の元の同じ知らせを、もう1回出している').not.toContain(squeeze('写した元の療養計画書（2026/08/27）'))
    for (const end of new Set([aug, jun])) expect(paperSeen()).toContain(`※${mark[end]}`)
  })

  it('写した元の文書の ID が応答になければ、同じ知らせとは読まず、2つの知らせを両方出す', async () => {
    const c = await start(chained('superseded', 'cancelled'))
    c.answer(versionRead, () => {
      const body = c.versionBody(c.find('doc-1')) as { fields: { copiedFrom?: { id?: unknown } }[] }
      for (const f of body.fields) delete f.copiedFrom?.id
      return json(body)
    })
    await openCopy()
    for (const t of [direct.superseded, '写した元の療養計画書（2026/08/27）が、第2版に訂正されました。', further.cancelled]) expect(outsidePaper(), t).toContain(squeeze(t))
  })
})

describe('HZ-596 右の面の「前の版」', () => {
  it('今の版の、変わったことの知らせ・確かめの欄・紙の中身より後ろに置く（上に置くと、版が増えるほど今の版の知らせが画面の外へ下がる。20.10）', async () => {
    await start((c) => {
      c.put(withValues('doc-1'))
      c.corrected('doc-1')
      c.corrected('doc-1')
      sourceOf(c, 'w-today').state = 'superseded'
      sourceOf(c, 'a-nov').blocked = 'rj-1'
    })
    await waitFor(() => expect(oldButton(1)).not.toBeNull())
    const text = detailText()
    const at = ['出所が訂正された', '次の知らせを確かめてください', '前の版'].map((t) => text.indexOf(squeeze(t)))
    expect(at.every((x) => x >= 0), at.join('・')).toBe(true)
    expect([...at].sort((a, b) => a - b)).toEqual(at)
    const body = document.querySelector('[aria-label="選んだ文書"] table')!
    const old = document.querySelector('[aria-label="前の版"]')!
    expect(body.compareDocumentPosition(old) & Node.DOCUMENT_POSITION_FOLLOWING, '紙の中身より前にある').toBeTruthy()
  })

  it('版の読みを待つ間に別の文書を選んで戻っても、ボタンの名前にどの版かが残る（「読み直しています…」のままにならない）', async () => {
    const c = await start((x) => {
      x.put(withValues('doc-1'), { title: '療養計画書' })
      x.corrected('doc-1')
      x.put(fixedPlan('doc-2'), { title: '紹介状B' })
    })
    await waitFor(() => expect(oldButton(1)).not.toBeNull())
    const read = c.hold(versionRead)
    fireEvent.click(oldButton(1)!)
    await waitFor(() => expect(read.arrived()).toBe(true))
    await select('紹介状B')
    await select('療養計画書')
    expect(detailText()).toContain(squeeze(oldCopy(1)))
    await read.release()
    expect(detailText()).toContain(squeeze(oldCopy(1)))
  })
})
