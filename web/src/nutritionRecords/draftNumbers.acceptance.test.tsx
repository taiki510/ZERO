// #1183（リスクA。HZ-104）の受入テスト：栄養指導の記録の、保存・確定の要求が「画面で見ている下書き」（版・試み・revision）を名指しし、
// 別の画面で確定・破棄されて次の下書きが始まっていたら、入力を残し・その下書きに書かず・「確定しました」と出さないこと。架空の患者だけを使う。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。PR 本文）。サーバーの側は tests/Zero.Api.Tests/Records/Issue1183*.cs、医師の記録と追記の画面は ../records/draftNumbers.acceptance.test.tsx。
import { cleanup, configure, fireEvent, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { button, correctingRecord, draftRecord, field, json, openByNav, p1, page, press, pressIn, problem, req, seen, serve, settle, type, version, world, writes, type Call, type Draft, type Json, type World } from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Ended = { versionNumber: number; attemptNumber: number; how: 'finalized' | 'discarded' }
const numbersOf = (body: Json) => ({ versionNumber: body.versionNumber, attemptNumber: body.attemptNumber, expectedRevision: body.expectedRevision })
/** 部品の偽のサーバーの前に、決めた API の形の判定を置く（番号がない → 400、終わった下書き → その 409、ない → 409 draft-not-found。revision は部品が比べる）。 */
const judged = (w: World, ended: readonly Ended[]) => (c: Call): Response | undefined => {
  if (!/\/(draft|finalize)$/.test(c.path)) return undefined
  const errors = Object.fromEntries(['versionNumber', 'attemptNumber'].filter((k) => !Number.isInteger(c.body[k])).map((k) => [k, ['番号を入れてください']]))
  if (Object.keys(errors).length > 0) return json({ title: 'x', status: 400, errors }, 400)
  const same = (d: { versionNumber: number; attemptNumber: number }) => d.versionNumber === c.body.versionNumber && d.attemptNumber === c.body.attemptNumber
  const past = ended.find(same)
  if (past !== undefined) return problem(409, past.how === 'finalized' ? 'draft-already-finalized' : 'draft-discarded')
  const live = w.records[0]!.draft
  return live === null || !same(live) ? problem(409, 'draft-not-found') : undefined
}
const setUp = async (record: World['records'][number], ended: readonly Ended[] = []) => {
  const w = world({ requests: [req('甲', p1)], records: [record] })
  w.on = judged(w, ended)
  serve(w)
  await openByNav(p1)
  return w
}
const claimsNothing = () => expect(page()).not.toMatch(/(確定しました（|訂正を確定しました|下書きを保存しました)/)
/** 別のタブが書きかけた、次の下書き（revision はこの画面の下書きと同じ）。 */
const nextDraft = (over: Partial<Draft>): Draft => ({ ...correctingRecord('下書き').draft!, subjective: '別のタブの次の書きかけ', correctionReason: '別のタブの理由', ...over })

describe('REQ-320・REQ-321・HZ-104：栄養指導の記録の保存・確定は、見ている下書きを名指しする（#1183）', () => {
  it.each([
    ['初版', () => draftRecord('下書き', { requestId: '甲' }), '内容を確かめて確定する', '確定する'],
    ['やめて作り直した訂正（試み2）', () => correctingRecord('下書き', { requestId: '甲', draft: nextDraft({ attemptNumber: 2 }) }), '内容を確かめて訂正を確定する', '訂正を確定する'],
  ] as const)('%s：保存と確定の本文に、その下書きの版・試み・revision を入れる', async (_name, make, openWindow, finalize) => {
    const w = await setUp(make())
    const { versionNumber, attemptNumber } = w.records[0]!.draft!
    type(field('S'), '書き足した文')
    await press('下書きを保存する')
    await waitFor(() => expect(writes(w, '/draft').map((c) => numbersOf(c.body))).toEqual([{ versionNumber, attemptNumber, expectedRevision: 2 }]))
    await press(openWindow)
    await pressIn(finalize)
    await waitFor(() => expect(writes(w, '/finalize').map((c) => numbersOf(c.body))).toEqual([{ versionNumber, attemptNumber, expectedRevision: 3 }]))
    expect(w.records[0]!.versions.at(-1)!.subjective).toBe('書き足した文')
  })

  it('確定の窓を開いている間に、別の画面で確定されて訂正が始まっていた（revision は同じ）：訂正を確定せず、別の画面で確定されたことを出す', async () => {
    const w = await setUp(draftRecord('下書き', { requestId: '甲' }), [{ versionNumber: 1, attemptNumber: 1, how: 'finalized' }])
    await press('内容を確かめて確定する')
    const r = w.records[0]!
    r.versions.push(version('下書き', 1, '【別のタブの文】'))
    r.draft = nextDraft({})
    await pressIn('確定する')
    expect(writes(w, '/finalize').map((c) => numbersOf(c.body))).toEqual([{ versionNumber: 1, attemptNumber: 1, expectedRevision: 2 }])
    await waitFor(() => expect(page()).toMatch(/別の画面で(先に)?確定/))
    claimsNothing()
    expect(r.versions).toHaveLength(1)
    expect(r.draft).toEqual(nextDraft({}))
  })

  it.each([
    ['確定されて訂正が始まっていた', () => draftRecord('下書き', { requestId: '甲' }), 'finalized', { versionNumber: 2, attemptNumber: 1 }],
    ['訂正が破棄されて、もう一度訂正が始まっていた', () => correctingRecord('下書き', { requestId: '甲' }), 'discarded', { versionNumber: 2, attemptNumber: 2 }],
  ] as const)('保存する前に別の画面で%s（revision は同じ）：入力は残り、もう保存できないことを出し、次の下書きには書かない・上書きさせない', async (_name, make, how, next) => {
    const record = make()
    const seenByA = { versionNumber: record.draft!.versionNumber, attemptNumber: 1 }
    const w = await setUp(record, [{ ...seenByA, how }])
    const r = w.records[0]!
    if (how === 'finalized') r.versions.push(version('下書き', 1, '【別のタブの文】'))
    r.draft = nextDraft(next)
    type(field('S'), 'この画面で書き足した文')
    await press('下書きを保存する')
    await seen('この下書きは、別の画面で確定または破棄されています。')
    expect(field('S').value).toBe('この画面で書き足した文')
    const keepMine = button('この画面の入力で保存し直す') // 見ていない次の下書きを、この画面の入力で上書きする道を出さない
    expect(keepMine).toBeNull()
    fireEvent.blur(field('S'))
    await settle(3400) // 自動の保存（3秒）も送らない
    expect(writes(w, '/draft').every((c) => c.body.versionNumber === seenByA.versionNumber && c.body.attemptNumber === 1), '見ていない下書きへ送った').toBe(true)
    expect(r.draft).toEqual(nextDraft(next))
    claimsNothing()
  })
})
