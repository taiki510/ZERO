// 実装前の受入テスト（#550 の E2a に入れる E1 の残り。docs/specs/documents.md 20.11・26.5、PR #1282 の臨床安全 R2）：記録の版の印刷の窓を開いている間に、別の医師がその記録を訂正・取消した。
// サーバーは 409 にせず、新しい状態の紙を返す（7.4.3）。窓で見た状態と紙の状態が違うことを、刷った後に知らせる。文書の写しの窓は E2b。
import { afterEach, describe, expect, it } from 'vitest'
import { waitFor } from '@testing-library/react'
import { afterPrint, openHistory, openPrint, p1, papersOnPage, printDialog, printed, record, run, screenText, settle, squeeze, start, stop, version, waitText, type Rec } from './recordPrintKit.test'

afterEach(stop)

const CHANGED = '刷る間に、版の状態が変わりました。'

async function print(records: Rec[], n: number, between: (r: Rec) => void, includeVoided = false) {
  const server = start(records)
  await openHistory(p1, includeVoided)
  const dialog = await openPrint('r-1', n)
  between(server.records[0]!)
  run(dialog)
  await waitFor(() => expect(server.printCalls()).toHaveLength(1))
  await waitFor(() => expect(printed).toHaveLength(1))
  await afterPrint()
  await waitFor(() => expect(printDialog()).toBeNull())
  await waitText(`第${n}版の印刷を記録し`)
  return server
}

describe('#550 E2a DOC-V21・HZ-104（記録の版の印刷。窓を開いている間の訂正・取消の知らせだけ）', () => {
  it.each<[string, (r: Rec) => void, string]>([
    ['訂正された', (r) => r.versions.push(version('訂正')), '写し　訂正済み（第2版に置き換え）'],
    ['取消された', (r) => { r.voided = true }, '写し　取消（2026/12/20）'],
  ])('「最新」と出た窓で目的を選んでいる間に%s：刷った後の知らせに、紙に出た状態をそのまま書き、渡してよいか確かめさせる', async (_n, change, state) => {
    const server = await print([record('r-1')], 1, change)
    await waitText(CHANGED)
    expect(screenText()).toContain(squeeze(`紙には「${state}」と出ています。この版を渡してよいか確かめてください。`))
    expect(papersOnPage()).toEqual([]) // 紙の中身は捨てている
    expect(server.printCalls()).toHaveLength(1) // 勝手に刷り直さない
  })

  it.each<[string, Rec, number, boolean]>([
    ['最新の版', record('r-1'), 1, false],
    ['窓に「訂正済み」と出ていた版', record('r-1', { versions: [version('前'), version('後')] }), 1, false],
    ['窓に「取消」と出ていた版', record('r-1', { voided: true }), 1, true],
  ])('状態が変わっていない（%s）：この知らせを出さない', async (_n, r, n, includeVoided) => {
    await print([r], n, () => undefined, includeVoided)
    await settle()
    expect(screenText()).not.toContain('版の状態が変わりました')
  })
})
