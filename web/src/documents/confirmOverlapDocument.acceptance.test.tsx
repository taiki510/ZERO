// #1322（リスクA）の受入テスト（テスト担当）：文書を書く画面の確定・破棄の窓と、離れる前の確かめ・開く理由の窓が重ならない
// （docs/specs/ui-guidelines.md UI-5-11。チケットの受入条件3「ほかに保存してから確定の窓を開く画面」と、PR #1344 の申し送り：documentFlush の間は離れる途中の印がない）。
// 部品は documentKit.test.tsx。架空の患者だけを使う。どう防ぐか（印を付ける・窓の有無を見る）は決めない。
// 設計にないので確かめないこと：窓を開かずに終わったときに短い知らせを出すか、待つ間に開いた窓を閉じた後に自分で開き直すか（UI-5-11 は開き直さない、まで）。
import { act, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { detailOf } from '../nextVisit/testkit'
import { expectNeverShown, expectNeverStacked, expectOnly, shownWindows, startWatching, stopWatching } from '../shell/windowWatch.test'
import { Workspace } from '../shell/Workspace'
import {
  box, candidatesRead, checkButton, Desk, discardPost, doctorSession, documentRead, finalizeDialog, finalizePost, haruko, haruko2, json, NOW, openWriting, pause, plan, press, pressable, problem, savePut, server500, stop, type, writing, type Call,
} from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })

const leaveTitle = '画面を移る前に確かめてください'
const logoutTitle = 'ログアウトする前に確かめてください'
const reasonTitle = /この患者を開く理由を選んでください/
const written = '確定の直前に打った文'

beforeEach(startWatching)
afterEach(() => {
  stopWatching()
  stop()
})

const get = (path: string) => (c: Call) => c.method === 'GET' && c.path === path
const otherRead = get('/api/patients/p-2')
/** 患者 p-1 は p-2 と「同一人物の疑い」で結び付き、帯のリンクから、どの画面からでも別の患者を直接開ける。 */
const linked = () =>
  json({
    ...detailOf(haruko), hasActiveIdentityLink: true,
    identityLinks: [{ linkId: 'link-1', reason: '架空の理由', createdAt: '2026-12-01T00:00:00Z', createdBy: { staffId: 'd-1', displayName: '架空 一郎' }, removal: null, otherPatient: { patientId: 'p-2', patientNumber: '202', name: haruko2.name, nameKana: haruko2.nameKana, birthDate: haruko2.birthDate, sex: 'female' } }],
  })

/** 文書を書く画面を開き、「行動の目標」を書く。 */
async function writingNow(prepare: (d: Desk) => void = () => undefined) {
  configure({ asyncUtilTimeout: 5000 })
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(NOW) })
  const desk = new Desk()
  desk.docs = [plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' } } })]
  desk.answer(get('/api/patients/p-1'), linked, true)
  prepare(desk)
  vi.stubGlobal('fetch', vi.fn(desk.fetch))
  const onLogout = vi.fn(async (): Promise<void> => undefined)
  render(<Workspace session={doctorSession} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  await openWriting()
  type(box('行動の目標'), written)
  return { desk, onLogout }
}
const click = (b: HTMLElement) => {
  act(() => b.focus())
  fireEvent.click(b)
}
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const goList = () => click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
const goOther = () => click(within(banner()).getByRole('button', { name: '患者ID 0000202' }))
const logout = () => click(screen.getByRole('button', { name: 'ログアウト' }))
const toConfirm = () => click(checkButton())
const finalizeTitle = () => /確定する/
/**
 * 窓が出るまで待ち、開いた直後の副作用まで流す。waitFor は窓が DOM に入った時点で戻るが、窓へフォーカスを移すのは Dialog の useEffect で、
 * 次のタスクになりうる（混んだ CI で、フォーカスが後ろのボタンに残ったまま照らして落ちた。#1686）。
 */
async function waitForWindow(find: () => HTMLElement | null) {
  await waitFor(() => expect(find()).not.toBeNull())
  await pause()
}
const anyWindow = () => screen.queryByRole('dialog')

function expectNeverConfirmed(desk: Desk) {
  expect(shownWindows().filter((t) => /確定する/.test(t)), `出た窓：${shownWindows().join(' → ')}`).toEqual([])
  expectNeverStacked()
  expect(desk.of(finalizePost)).toEqual([])
}
/** もう一度押すと、書いた内容の窓が1つだけ開き、その患者・受付で1回だけ確定する。 */
async function confirmAgain(desk: Desk) {
  expect(box('行動の目標').value).toBe(written)
  toConfirm()
  await waitForWindow(finalizeDialog)
  const d = expectOnly(finalizeTitle())
  expect(d.textContent).toContain(written)
  press('確定する', d)
  await waitFor(() => expect(desk.of(finalizePost)).toHaveLength(1))
  await pause()
  expect(desk.of(finalizePost).map((c) => [c.path, c.body.patientId, c.body.encounterId])).toEqual([['/api/documents/doc-1/finalize', 'p-1', 'e-1']])
  expect(desk.find('doc-1')).toMatchObject({ status: 'finalized', cells: { behavior_goal: { text: written } } })
  expectNeverStacked()
}

/** 確定へ進む操作と離れる操作の順。どちらも、保存の応答を待つ間に押す。 */
const orders = [
  ['確定へ進んだ後に離れた', [toConfirm, (leave: () => void) => leave()]],
  ['離れる操作の保存を待つ間に確定へ進んだ', [(leave: () => void) => leave(), toConfirm]],
] as const

describe('#1322 文書の確定：保存を待つ間に、別の患者を開いた・ログアウトした（UI-5-11。受入条件2・3）', () => {
  it.each(orders)('%s（別の患者を開く）：移った先の患者を読む間も、替わった後も、前の患者の確定の窓を開かない', async (_, steps) => {
    const { desk } = await writingNow()
    const save = desk.hold(savePut)
    const other = desk.hold(otherRead)
    for (const step of steps) step(goOther)
    await waitFor(() => expect(save.arrived()).toBe(true))
    await save.release()
    await pause()
    expect(other.arrived(), '移り始めていない').toBe(true)
    expect(banner().textContent).toContain(haruko.name)
    expectNeverConfirmed(desk)
    expect(screen.queryByRole('dialog')).toBeNull()
    await other.release()
    await waitFor(() => expect(banner().textContent).toContain(haruko2.name))
    await pause()
    expectNeverConfirmed(desk)
    expect(desk.find('doc-1').cells.behavior_goal?.text).toBe(written) // 離れる前の保存は終わっている
  })

  it.each(orders)('%s（ログアウト）：ログアウトの応答を待つ間も確定の窓を開かない。失敗して残ったら、もう一度押せば確定できる', async (_, steps) => {
    const { desk, onLogout } = await writingNow()
    let failed: (e: Error) => void = () => undefined
    onLogout.mockReturnValueOnce(new Promise<void>((_ok, reject) => (failed = reject)))
    const save = desk.hold(savePut)
    for (const step of steps) step(logout)
    await waitFor(() => expect(save.arrived()).toBe(true))
    await save.release()
    await pause()
    expect(onLogout).toHaveBeenCalledTimes(1)
    expectNeverConfirmed(desk)
    expect(screen.queryByRole('dialog')).toBeNull()
    await act(async () => failed(new Error('架空の失敗')))
    await pause()
    expect(screen.getByText(/ログアウトできませんでした/)).toBeTruthy()
    expectNeverConfirmed(desk)
    await confirmAgain(desk)
  })

  it('別の患者を読む間に［内容を確かめて確定する］を押した：前の患者の確定の窓を開かない', async () => {
    const { desk } = await writingNow()
    const other = desk.hold(otherRead)
    goOther()
    await waitFor(() => expect(other.arrived()).toBe(true))
    toConfirm()
    await pause()
    expectNeverConfirmed(desk)
    await other.release()
    await waitFor(() => expect(banner().textContent).toContain(haruko2.name))
    expectNeverConfirmed(desk)
  })
})

describe('#1322 文書の確定：離れる前の確かめが出る（保存できない入力がある。UI-5-11。受入条件3）', () => {
  const leaves = [
    ['別の画面へ移る', goList, leaveTitle],
    ['別の患者を開く', goOther, leaveTitle],
    ['ログアウトする', logout, logoutTitle],
  ] as const
  const cases = orders.flatMap(([how, steps]) => leaves.map(([to, leave, title]) => ({ name: `${how}（${to}）`, steps, leave, title })))
  it.each(cases)('$name：確定の窓を重ねず、離れる前の確かめだけが出る。残ると入力があり、もう一度押せば確定できる', async ({ steps, leave, title }) => {
    const { desk, onLogout } = await writingNow()
    const save = desk.hold(savePut, false) // 500
    // 離れる前の保存が、確定へ進む保存の後でもう一度送られても、同じく失敗する
    for (const step of steps) step(leave)
    await waitFor(() => expect(save.arrived()).toBe(true))
    desk.answer(savePut, server500)
    await save.release()
    await waitForWindow(anyWindow)
    const d = expectOnly(title)
    expectNeverConfirmed(desk)
    press('この画面に残る', d)
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    expectNeverConfirmed(desk)
    expect(onLogout).not.toHaveBeenCalled()
    expect(writing()).toBe(true)
    while (desk.of(savePut).length < 2) {
      // 使われずに残った「次の保存は 500」を使い切る（確かめ直しの保存に当てない）
      press('下書きを保存する')
      await pause()
    }
    await confirmAgain(desk)
  })

  it('離れる前の保存を待つ間に、［下書きを破棄する］の窓を開いた：保存に失敗しても、離れる前の確かめを重ねない。窓は1つで、フォーカスはその中にあり、何も捨てていない（申し送り d）', async () => {
    const { desk } = await writingNow()
    const save = desk.hold(savePut, false)
    goList()
    await waitFor(() => expect(save.arrived()).toBe(true))
    const discard = screen.getByRole('button', { name: '下書きを破棄する' })
    if (pressable(discard)) click(discard) // 離れる途中は押せない作りでもよい
    await save.release()
    await pause()
    const d = screen.getByRole('dialog')
    expect(d.contains(document.activeElement)).toBe(true)
    expectNeverStacked()
    expect(desk.of(discardPost)).toEqual([])
    expect(writing()).toBe(true)
    expect(box('行動の目標').value).toBe(written)
  })
})

describe('#1322 文書の確定：準備の間に、開く理由の窓が出た（UI-5-11。受入条件3、申し送り）', () => {
  const reasonNeeded = () => problem(403, 'access-reason-required')
  const choose = async () => {
    const d = screen.getByRole('dialog', { name: reasonTitle })
    fireEvent.click(within(d).getByRole('radio', { name: /結果の確認と連絡/ }))
    press('開く', d)
    await pause()
  }

  it('差し込む値の候補の読みが理由を求めて窓を出した後に、確定の準備が終わった：確定の窓を重ねず、理由の窓とそのフォーカスを残す。選んだ後にもう一度押せば確定できる', async () => {
    let candidates: ReturnType<Desk['hold']> | null = null
    const { desk } = await writingNow((d) => {
      candidates = d.hold(candidatesRead)
    })
    const ref = screen.getByRole('region', { name: '参照' })
    fireEvent.click(await within(ref).findByRole('tab', { name: /^差し込む値/ }))
    await waitFor(() => expect(candidates!.arrived()).toBe(true))
    const save = desk.hold(savePut)
    toConfirm()
    await waitFor(() => expect(save.arrived()).toBe(true))
    await candidates!.answer(reasonNeeded())
    expectOnly(reasonTitle)
    await save.release()
    await pause()
    expectOnly(reasonTitle)
    expectNeverConfirmed(desk)
    await choose()
    if (finalizeDialog() === null) await confirmAgain(desk)
    expectNeverStacked()
  })

  it('確定の準備の読み直しそのものが理由を求めた：選ぶ間は確定の窓を出さず、選んだ後に確定の窓が1回だけ開いて、確定できる（判定を足して行き止まりにしない）', async () => {
    const { desk } = await writingNow()
    desk.answer(documentRead, reasonNeeded)
    toConfirm()
    await waitForWindow(anyWindow)
    expectOnly(reasonTitle)
    expectNeverConfirmed(desk)
    await choose()
    await waitForWindow(finalizeDialog)
    const d = expectOnly(finalizeTitle())
    expect(d.textContent).toContain(written)
    expect(shownWindows().filter((t) => /確定する/.test(t))).toHaveLength(1)
    expectNeverStacked()
    press('確定する', d)
    await waitFor(() => expect(desk.of(finalizePost)).toHaveLength(1))
  })
})

describe('#1322 文書の確定：ほかの窓がなく、離れてもいない（判定を足して開けなくならない）', () => {
  it('続けて2度押しても、確定の窓は1つだけ開き、その患者・受付で1回だけ確定する', async () => {
    const { desk } = await writingNow()
    const save = desk.hold(savePut)
    toConfirm()
    fireEvent.click(checkButton())
    await waitFor(() => expect(save.arrived()).toBe(true))
    await save.release()
    await waitForWindow(finalizeDialog)
    const d = expectOnly(finalizeTitle())
    const send = within(d).getByRole('button', { name: '確定する' })
    fireEvent.click(send)
    fireEvent.click(send)
    await waitFor(() => expect(desk.of(finalizePost)).toHaveLength(1))
    await pause()
    expect(desk.of(finalizePost).map((c) => [c.body.patientId, c.body.encounterId])).toEqual([['p-1', 'e-1']])
    expect(shownWindows()).toHaveLength(1)
    expectNeverShown([leaveTitle, logoutTitle])
  })
})
