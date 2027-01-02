// 依頼番号で返った結果の、照合の画面の言葉（#1629。docs/specs/specimen-collection.md 4.4.2、lab-results-import.md 13.8・13.11）。
// 番号で返った結果だけ、サーバーは自動の照合でカナも比べるので、前からの識別子（UUID）の結果と文を分ける。架空のデータだけを使う。
import { cleanup, configure } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as kit from './testkit.test'
import { link, openList, openReport, order3, p3, report, reportHeading, rowOf, screenText, seen, show, squeeze, world } from './testkit.test'
import { byOrderNumber } from './text'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const number = 'K0000013'

describe('REQ-601・REQ-411・HZ-001（画面の言葉）：依頼番号で返った結果', () => {
  it('依頼番号（K と数字）だけを番号と読み、前からの識別子と、書かれていないものは読まない', () => {
    expect(byOrderNumber(number)).toBe(true)
    for (const ref of [null, '', order3.labOrderId, '6f1c2a90-4d1e-4b7e-9a51-0c2d7e3b8f99', 'K-20261221-0044', 'K']) expect(byOrderNumber(ref)).toBe(false)
  })

  it('照合できなかった理由は、カナが違うこともあると書く。カナだけが違うときに、違っていない欄だけを名指ししない', async () => {
    show(world({ reports: [report('r-k', 'K-KANA-1', { ...kit.fileOf(p3), orderRef: number }, { reason: 'demographics-mismatch' })] }))
    await openList()
    expect(squeeze(rowOf('K-KANA-1').textContent)).toContain('生年月日・性別・カナのどれかが患者の情報と違う')
  })

  it('自動で結び付いた報告は、カナも一致したことと、氏名だけを比べていないことを書く。取り消した前の結び付けも同じ', async () => {
    const auto = { method: 'auto', order: order3 } as const
    const r = report('r-n', 'K-NUM-1', { ...kit.fileOf(p3), orderRef: number }, { links: [link(p3, { ...auto, linkNo: 1, unlink: kit.unlink() }), link(p3, { ...auto, linkNo: 2 })] })
    show(world({ reports: [r, kit.urgentReport()] }))
    await openReport(r)
    await reportHeading()
    await seen('自動（患者ID・生年月日・性別・カナが一致）')
    expect(squeeze(screenText()).split('自動（患者ID・生年月日・性別・カナが一致）')).toHaveLength(3) // いまの結び付けと、前の結び付け
    expect(screenText()).toMatch(/氏名は、?比べていません/)
    expect(screenText()).not.toMatch(/カナは、?比べていません/)
  })
})
