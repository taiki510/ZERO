// 写しの窓（#550。docs/specs/documents.md 30節）の、実装で決めた振る舞い。受入条件の試験は documentsCopy*.acceptance.test.tsx。偽のサーバーと補助は documentsCopyKit.test.tsx。架空の患者・値だけを使う。
import { waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { again, copyPost, copyText, focusText, json, mixed, openCopyDesk, openSelected, page, papersOnPage, pause, physician, printed, problem, readyCopy, runCopy, sendCopy, sourceOf, squeeze, tap, UNKNOWN, versionRead, withValues } from './documentsCopyKit.test'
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
