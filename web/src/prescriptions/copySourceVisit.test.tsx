// #1397：写す元の一覧と、写した後の4か所に、元の処方の受診の日が出ること（画面の設計 2・3・6節）。実装者の試験。
// 受入テスト（copySourceVisitDate.acceptance.test.tsx）は「受診の日が確定の列に出ない」ところまでを見る。ここでは列ごとの中身・「この受付」・写した後の文・受付の値が欠けた応答を見る。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, card, disabled, draft, drugX, drugZ, expectIn, isRxList, isSources, json, line, NOW, openRx, p1, panel, rx, seen, serve, settle, show, textOf, ver, visit, world,
  type Json, type World,
} from './correctionKit.test'

configure({ asyncUtilTimeout: 5000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

// 10/16 の受診（09:40 受付）の処方を、12/15 00:30（日本時間。UTC では前の日）に訂正した
const oldVisit = visit(p1, { encounterId: 'e-old', serviceDate: '2026-10-16', acceptedAt: '00:40', status: 'settled' })
const oldRx = rx(p1, 'rx-old', {
  encounterId: 'e-old',
  versions: [ver('rx-old', 1, { finalizedAt: '2026-10-16T01:00:00Z' }), ver('rx-old', 2, { finalizedAt: '2026-12-14T15:30:00Z' })],
})
const thisVisitRx = rx(p1, 'rx-now', { versions: [ver('rx-now', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })

async function openSources(w: World): Promise<HTMLElement> {
  serve(w)
  show()
  await openRx()
  fireEvent.click(await within(panel()).findByRole('button', { name: '前回の処方を写す' }))
  return panel()
}

const lines = (cell: Element) => Array.from(cell.children).map((c) => c.textContent)

describe('#1397 写す元の一覧の列（REQ-403・HZ-103）', () => {
  it('受診の日の列に日付・受付の時刻・診療科、確定の列に氏名・日時・「訂正あり（第2版）」。「この受付」は開いている受付の処方だけに付き、第1版には「訂正あり」が付かない', async () => {
    await openSources(world({ visits: [visit(p1), oldVisit], rxs: [thisVisitRx, oldRx] }))
    const table = await screen.findByRole('table')
    expect(within(panel()).getByText(/さんの処方（今の確定版。受診の新しい順）/)).toBeTruthy()
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['受診の日', '確定', '院外/院内', '薬（量・用法・日数）', '印', '操作'])
    const [, now, old] = within(table).getAllByRole('row')
    expect(lines(now.children[0])).toEqual(['2026/12/23', '09:55 受付 糖尿病内科', 'この受付'])
    expect(lines(now.children[1])).toEqual(['架空 一郎', '2026/12/23 10:31'])
    expect(lines(old.children[0])).toEqual(['2026/10/16', '09:40 受付 糖尿病内科'])
    expect(lines(old.children[1])).toEqual(['架空 一郎', '2026/12/15 00:30', '訂正あり（第2版）'])
  })

  it('薬は1剤ごとに1つの項目で、処方の行の順のまま並ぶ（「／」でつながない。隣の受診の薬・量と読み違えない）', async () => {
    const two = rx(p1, 'rx-two', { encounterId: 'e-old', versions: [ver('rx-two', 1, { lines: [line(1, 'ZX0010', drugX), line(2, 'ZX0020', drugZ)] })] })
    await openSources(world({ visits: [visit(p1), oldVisit], rxs: [thisVisitRx, two] }))
    const [, now, old] = within(await screen.findByRole('table')).getAllByRole('row')
    const drugsOf = (row: Element) => within(row.children[3] as HTMLElement).getAllByRole('listitem').map((i) => i.textContent)
    expect(drugsOf(now)).toEqual([expect.stringContaining(drugZ)])
    expect(drugsOf(old)).toEqual([expect.stringContaining(drugX), expect.stringContaining(drugZ)])
    for (const text of drugsOf(old)) expect(text).toMatch(/1回量 .*日分$/)
    expect(old.children[3].textContent).not.toContain('／')
  })

  it('同じ日の別の受付の処方には「この受付」が付かない（日付から推し量らない）', async () => {
    const other = visit(p1, { encounterId: 'e-same-day', acceptedAt: '05:10', status: 'settled', row: {} })
    // 受付一覧は同じ患者の2行になるので、診察中の 09:55 の行を開く
    serve(world({ visits: [visit(p1), other], rxs: [rx(p1, 'rx-other', { encounterId: 'e-same-day' })] }))
    show()
    await openRx(p1, '09:55')
    fireEvent.click(await within(panel()).findByRole('button', { name: '前回の処方を写す' }))
    const [, row] = within(await screen.findByRole('table')).getAllByRole('row')
    expect(lines(row.children[0])).toEqual(['2026/12/23', '14:10 受付 糖尿病内科'])
  })

  it.each([
    ['受診の日がない', 'serviceDate', undefined],
    ['受付の時刻がない', 'acceptedAt', undefined],
    ['診療科がない', 'department', null],
    ['受診の日の形が違う', 'serviceDate', '2026-12-14T15:30:00Z'],
  ])('%s応答：確定の日時で代わりにせず「写す元を読み込めませんでした」にして、行を出さない', async (_, key, value) => {
    const w = world({ visits: [visit(p1), oldVisit], rxs: [oldRx] })
    w.hooks.push({
      when: isSources,
      reply: (go) => {
        const r = go()
        return r.json().then((b: Json) => json({ ...b, items: (b.items as Json[]).map((i) => ({ ...i, [key]: value })) }))
      },
    })
    await openSources(w)
    await seen('写す元を読み込めませんでした')
    expect(screen.queryByRole('button', { name: 'この処方を写す' })).toBeNull()
    expect(textOf(panel())).not.toContain('2026/12/15')
  })
})

describe('#1397 写した後の4か所に、元の受診の日が先に出る（REQ-403・HZ-103）', () => {
  const copied = '写し（元：2026/10/16 の受診。確定：架空 一郎 2026/12/15）'
  const copiedWorld = () =>
    world({
      visits: [visit(p1), oldVisit],
      rxs: [oldRx, rx(p1, 'rx-new', { versions: [], copiedFrom: 'rx-old-v2', draft: draft(1, { lines: [line(1, 'ZX0020', drugZ)] }) })],
    })

  it('下書きのカード・［元を見る］・確定の窓・確定した処方のカード（元は訂正した第2版。写した先の受付の日を元の日として出さない）', async () => {
    serve(copiedWorld())
    show()
    await openRx()
    const c = await card(drugZ)
    expectIn(c, copied)
    fireEvent.click(buttonIn(c, '元を見る'))
    await waitFor(() => expectIn(c, '元の処方：2026/10/16 の受診（09:40 受付 糖尿病内科）。確定：架空 一郎 2026/12/15（第2版）。写した元の処方は変わりません。'))
    expectIn(c, drugX)

    const confirm = buttonIn(c, '内容を確かめて確定する')
    await waitFor(() => expect(disabled(confirm)).toBe(false))
    fireEvent.click(confirm)
    const dialog = await screen.findByRole('dialog', { name: '処方を確定する' })
    expectIn(dialog, copied)
    fireEvent.click(buttonIn(dialog, '確定する'))
    await seen('処方を確定しました')
    await settle()
    const done = await card(drugZ)
    expectIn(done, '確定（第1版')
    expectIn(done, copied)
    expect(textOf(panel())).not.toContain('元：2026/12/23')
  })

  it('下書きの元の受診の日が応答にない：「処方を読み込めませんでした」にして、確定の日を元の日として出さない', async () => {
    const w = copiedWorld()
    w.hooks.push({
      when: isRxList(p1),
      reply: (go) => go().json().then((b: Json) => json({ ...b, myDrafts: (b.myDrafts as Json[]).map((d) => ({ ...d, copiedFrom: { ...(d.copiedFrom as Json), serviceDate: undefined } })) })),
    })
    serve(w)
    show()
    await openRx()
    await seen('処方を読み込めませんでした')
    expect(textOf(panel())).not.toContain('写し（元')
  })
})
