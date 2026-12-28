// #1322（リスクA）の受入テスト（Status=Pending：実装前。テスト担当）：栄養指導の記録の画面で、保存を待ってから開く窓と、離れる前の確かめ・別の患者の読みが重ならない
// （docs/specs/ui-guidelines.md UI-5-11。チケットの受入条件2・3と、PR #1344 の申し送り：nutritionFlush の間は離れる途中の印がない）。
// この画面の確定の窓は、保存を待たずに開く（保存していない・保存中は押せない）。重ならないことの根拠の試験を最後に置く。保存を待って開くのは破棄の窓。
// 部品は testkit.test.tsx。架空の患者・職員だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { detailOf } from '../nextVisit/testkit'
import { expectNeverStacked, expectOnly, shownWindows, startWatching, stopWatching } from '../shell/windowWatch.test'
import { Workspace } from '../shell/Workspace'
import { button, cannotPress, dietitian, draftRecord, field, finalizeButton, json, openN, openPatient, p1, p1b, req, serve, settle, type, world, writes, type Call } from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })

const leaveTitle = '画面を移る前に確かめてください'
const logoutTitle = 'ログアウトする前に確かめてください'
const discardName = '下書きを破棄する'
const written = 'この画面で書いた文'

beforeEach(startWatching)
afterEach(() => {
  stopWatching()
  cleanup()
  vi.unstubAllGlobals()
})

/** p-1 は p-2（同じ氏名・同じ読みで生年月日の違う別の患者）と「同一人物の疑い」で結び付き、帯のリンクから直接開ける。 */
const linked = () =>
  json({
    ...detailOf(p1), hasActiveIdentityLink: true,
    identityLinks: [{ linkId: 'link-1', reason: '架空の理由', createdAt: '2026-12-01T00:00:00Z', createdBy: { staffId: 'd-1', displayName: '架空 一郎' }, removal: null, otherPatient: { patientId: 'p-2', patientNumber: '102', name: p1b.name, nameKana: p1b.nameKana, birthDate: p1b.birthDate, sex: 'female' } }],
  })
type At = Pick<Call, 'method' | 'path'>
const isSave = (c: At) => c.method === 'PUT' && c.path.endsWith('/draft')
const isOther = (c: At) => c.method === 'GET' && c.path === '/api/patients/p-2'

/** 書きかけを開き、S を書く。hold で、当てはまる要求（以後すべて）を止める。 */
async function editing() {
  /** サーバーに届いた要求（止めているものを含む）。 */
  const arrived: At[] = []
  const gates: { readonly match: (c: At) => boolean; readonly wait: Promise<void> }[] = []
  const state = { failSave: false }
  const w = world({
    requests: [req('甲', p1)], records: [draftRecord('下書き', { requestId: '甲' })],
  })
  serve(w)
  // 止めた要求は、放した時点のサーバーで処理する（部品の on は、待った後にふだんの処理へ戻せないので、fetch の前で待つ）
  const inner = globalThis.fetch
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const at = { method: init?.method ?? 'GET', path: String(input).split('?')[0] ?? '' }
    arrived.push(at)
    for (const g of gates) if (g.match(at)) await g.wait
    if (at.method === 'GET' && at.path === '/api/patients/p-1') return linked()
    return state.failSave && isSave(at) ? json({ status: 500 }, 500) : inner(input, init)
  }))
  const onLogout = vi.fn(async (): Promise<void> => undefined)
  render(<Workspace session={dietitian} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  await settle()
  await openPatient(p1)
  await openN(p1)
  const hold = (match: (c: At) => boolean) => {
    let open: () => void = () => undefined
    gates.push({ match, wait: new Promise<void>((resolve) => (open = resolve)) })
    return async () => {
      open()
      await settle()
    }
  }
  return { w, arrived, hold, state, onLogout }
}
const click = async (b: HTMLElement) => {
  act(() => b.focus())
  fireEvent.click(b)
  await settle()
}
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const goOther = () => click(within(banner()).getByRole('button', { name: '患者ID 0000102' }))
const logout = () => click(screen.getByRole('button', { name: 'ログアウト' }))
/** 離れる途中は押せない作りでもよい。 */
const discard = async () => {
  const b = button(discardName)
  if (b !== null && !cannotPress(b)) await click(b)
}
const birth = (iso: string) => iso.replaceAll('-', '/')

const steps = [
  ['破棄へ進んだ後に離れた', (leave: () => Promise<void>) => [discard, leave]],
  ['離れる操作の保存を待つ間に破棄へ進んだ', (leave: () => Promise<void>) => [leave, discard]],
] as const

describe('#1322 栄養指導の記録：保存を待つ間に、破棄へ進む操作と離れる操作が重なった（UI-5-11。受入条件2・3）', () => {
  it.each(steps)('%s（別の患者を開く）：移った先の患者を読む間も、替わった後も、前の患者の破棄の窓を開かず、書いた文は保存されている', async (_, order) => {
    const { w, arrived, hold } = await editing()
    type(field('S'), written)
    const save = hold(isSave)
    const other = hold(isOther)
    for (const step of order(goOther)) await step()
    expect(arrived.some(isSave)).toBe(true)
    await save()
    expect(arrived.some(isOther), '移り始めていない').toBe(true)
    expect(screen.queryByRole('dialog')).toBeNull()
    await other()
    await waitFor(() => expect(banner().textContent).toContain(birth(p1b.birthDate)))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(shownWindows()).toEqual([])
    expect(writes(w, '/discard')).toEqual([])
    expect(w.records[0]!.draft?.subjective).toBe(written)
  })

  it.each(steps.flatMap(([how, order]) => [
    { how, order, to: '別の患者を開く', leave: goOther, title: leaveTitle },
    { how, order, to: 'ログアウトする', leave: logout, title: logoutTitle },
  ]))('$how（$to）が、保存に失敗した：窓は1つだけで、フォーカスはその中にある。閉じると書いた文が残り、何も捨てていない', async ({ order, leave }) => {
    const { w, hold, state, onLogout } = await editing()
    type(field('S'), written)
    state.failSave = true
    const save = hold(isSave)
    for (const step of order(leave)) await step()
    await save()
    const d = screen.getByRole('dialog')
    expect(d.contains(document.activeElement)).toBe(true)
    expectNeverStacked()
    fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(field('S').value).toBe(written)
    expect(banner().textContent).toContain(birth(p1.birthDate))
    expect(onLogout).not.toHaveBeenCalled()
    expect(writes(w, '/discard')).toEqual([])
    expectNeverStacked()
  })

  it('ログアウトの応答を待つ間は、破棄の窓を開かない。失敗して残ったら、もう一度押せば開く', async () => {
    const { w, hold, onLogout } = await editing()
    let failed: (e: Error) => void = () => undefined
    onLogout.mockReturnValueOnce(new Promise<void>((_ok, reject) => (failed = reject)))
    type(field('S'), written)
    const save = hold(isSave)
    await discard()
    await logout()
    await save()
    expect(onLogout).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole('dialog')).toBeNull()
    await act(async () => failed(new Error('架空の失敗')))
    await settle()
    expect(shownWindows()).toEqual([])
    await click(button(discardName)!)
    expectOnly(/破棄/)
    expect(writes(w, '/discard')).toEqual([])
  })

  it('ほかの窓がなく、離れてもいない：保存が終わると、今までどおり破棄の窓が1つだけ開く', async () => {
    const { hold } = await editing()
    type(field('S'), written)
    const save = hold(isSave)
    await discard()
    await save()
    expectOnly(/破棄/)
    expect(shownWindows()).toHaveLength(1)
  })
})

describe('#1322 栄養指導の記録の確定：保存を待ってから開く窓ではない（重ならないことの根拠。受入条件3）', () => {
  it('保存していない・保存中は［内容を確かめて確定する］を押せず、押しても後から確定の窓が開かない。保存が終わってから押すと開く', async () => {
    const { w, hold } = await editing()
    type(field('S'), written)
    expect(cannotPress(finalizeButton()!)).toBe(true)
    const save = hold(isSave)
    await click(button('下書きを保存する')!)
    expect(cannotPress(finalizeButton()!)).toBe(true)
    fireEvent.click(finalizeButton()!)
    await save()
    expect(shownWindows()).toEqual([])
    await click(finalizeButton()!)
    expectOnly(/確定/)
    expect(shownWindows()).toHaveLength(1)
    expect(writes(w, '/finalize')).toEqual([])
  })

  it('保存を待って離れる途中に押しても、確定の窓は開かない。別の患者に替わった後も出ない', async () => {
    const { w, hold } = await editing()
    type(field('S'), written)
    const save = hold(isSave)
    const other = hold(isOther)
    await goOther()
    fireEvent.click(finalizeButton()!)
    await settle()
    await save()
    expect(screen.queryByRole('dialog')).toBeNull()
    await other()
    await waitFor(() => expect(banner().textContent).toContain(birth(p1b.birthDate)))
    expect(shownWindows()).toEqual([])
    expect(writes(w, '/finalize')).toEqual([])
  })
})
