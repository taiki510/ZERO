// 記録の下書きの一覧から、栄養指導の記録の書きかけを開く（docs/specs/unfinalized-records.md 12.6・RD-11 の N。#1599、REQ-325）。
// 栄養指導の画面の試験の偽のサーバー（nutritionRecords/testkit）に、一覧の口を足して使う。架空の患者だけを使う。
import { cleanup, configure, fireEvent, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { correctingRecord, dietitian, draftRecord, e1, e1old, field, json, main, nav, p1, press, serve, settle, show, world, writes, type World } from '../nutritionRecords/testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

/** 下書きを、前の日の受付の分も含めて返す一覧の口（本物の応答の形）。 */
const withList = (w: World): World => {
  const mine = () => w.records.filter((r) => r.draft !== null)
  w.on = (c) => {
    if (c.path === '/api/unfinalized-records/count') return json({ count: mine().length })
    if (c.path !== '/api/unfinalized-records') return undefined
    return json({
      total: mine().length,
      truncated: false,
      items: mine().map((r) => ({
        recordId: r.recordId, recordType: 'nutrition_guidance', versionNumber: r.draft!.versionNumber, clinicalAt: r.draft!.clinicalAt, lastDraftedAt: r.draft!.lastDraftedAt,
        encounter: { encounterId: r.encounterId, serviceDate: w.encounters.find((e) => e.encounterId === r.encounterId)!.serviceDate }, patient: p1,
      })),
    })
  }
  return serve(w)
}
const openList = async () => {
  fireEvent.click(await within(nav()).findByRole('button', { name: /^記録の下書き/ }))
  await screen.findByRole('heading', { name: '記録の下書き' })
  await settle()
}
const openRow = async (name: RegExp) => {
  fireEvent.click(within(main()).getByRole('row', { name }))
  await press('患者を開いて続きを書く')
  await screen.findByRole('heading', { level: 1, name: /^栄養指導/ })
  await settle()
}

describe('REQ-325 RD-11（栄養指導の記録）・HZ-104：選んだ書きかけが開き、［記録の下書きに戻る］で戻れる', () => {
  it.each([
    ['前の日の、新しい記録の書きかけ', /下書き$/, '前の日', 'S欄【前の日】'],
    ['今日の、訂正の書きかけ', /訂正の下書き（第2版）$/, '訂正中', 'S欄【訂正中の訂正】'],
  ])('%s：その記録が出て、保存も同じ記録に送る', async (_n, name, id, body) => {
    const w = withList(world({ encounters: [e1(), e1old()], records: [draftRecord('前の日', { encounterId: 'e-old' }, { clinicalAt: '2026-12-10T05:40:00Z' }), correctingRecord('訂正中')] }))
    show(dietitian)
    await openList()
    await openRow(name)
    expect(field('S').value).toBe(body)
    expect(within(main()).queryByRole('button', { name: '栄養指導の一覧に戻る' })).toBeNull()
    fireEvent.change(field('S'), { target: { value: '書き足した文' } })
    await press('記録の下書きに戻る')
    await screen.findByRole('heading', { name: '記録の下書き' })
    await settle()
    expect(writes(w, '/draft').map((c) => decodeURIComponent(c.path))).toEqual([`/api/nutrition-records/${id}/draft`])
    expect(within(main()).getAllByRole('row').filter((r) => r.getAttribute('aria-selected') === 'true').map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringMatching(name)])
  })

  it('別の画面へ移ってから戻ると、［栄養指導の一覧に戻る］に戻る', async () => {
    withList(world({ encounters: [e1()], records: [draftRecord('甲')] }))
    show(dietitian)
    await openList()
    await openRow(/下書き$/)
    fireEvent.click(within(nav()).getByRole('button', { name: '過去の記録' }))
    await settle()
    fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導' }))
    await settle()
    expect(within(main()).getByRole('button', { name: '栄養指導の一覧に戻る' })).toBeTruthy()
    expect(within(main()).queryByRole('button', { name: '記録の下書きに戻る' })).toBeNull()
  })
})
