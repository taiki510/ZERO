// #1598（リスクA。REQ-326、HZ-110・HZ-006）の受入テスト（実装前。テスト担当）：診察の記録の下書きが別の画面の保存と重なったまま、患者・受付を移る、ログアウトする、状態を戻すとき。
// 設計：docs/specs/visit-flow.md 14.6.1 の CF-V9（患者・受付を移る分）・CF-V15（離れる前・［状態を戻す］）・CF-V1（離れる前の保存で、取り込んでから離れる）。業務の枠（Workspace）ごと動かす。架空の患者だけを使う。
// e-2 は同じ読みの別の患者、e-3 は同じ患者の本日の別の受付（13:10）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { haruko, haruko2 } from '../documents/documentKit.test'
import {
  autosave, before, choices, dialogs, eraseKept, expectNotice, field, four, goReception, has, isPut, isRead, keptTexts, labels, MergeDesk, noticeWith, openDesk, openVisit, pass, pick, press, resume, settle, squeeze, text, write,
} from './draftMergeKit.test'

const A = labels.assessment
const keptLine = '選ばなかった文が、記録の面に残っています。'
const others = [['同じ読みの別の患者', 'e-2', [haruko2.name]], ['同じ患者の本日の別の受付', 'e-3', ['13:10', haruko.name]]] as const

/** 選ばなかった文（別の画面の評価）が残ったところ。 */
async function withKept() {
  const desk = new MergeDesk()
  const { onLogout } = await openDesk(desk)
  desk.otherSaves({ assessment: '別の画面の評価' })
  write({ assessment: 'この画面の評価' })
  await autosave()
  await pick(A, 'mine')
  await resume()
  expect(keptTexts()).toHaveLength(1)
  expect(desk.draft.soap.assessment).toBe('この画面の評価')
  return { desk, onLogout }
}
const leaveDialog = () => screen.findByRole('dialog', { name: /(画面を移る|ログアウトする)前に確かめてください/ })
/** 確かめの窓で、離れるほうを押す。 */
async function goAnyway() {
  const d = await leaveDialog()
  const go = within(d).getAllByRole('button').filter((b) => text(b) !== 'この画面に残る')
  expect(go).toHaveLength(1)
  fireEvent.click(go[0]!)
  await settle()
}
const logout = async () => {
  await press(/ログアウト/)
}

describe('CF-V9（患者・受付を移る分）：残した文・取り込んだ内容が、別の患者・別の受付に出ない、書かれない（HZ-006）', () => {
  it.each(others)('選ばなかった文が残ったまま、%sを開く：残した文も、この画面で書いた文も出ず、開いた先の下書きには何も送らない', async (_, encounterId, marks) => {
    const { desk } = await withKept()
    const there = desk.drafts[encounterId]
    goReception()
    await goAnyway()
    await openVisit(...marks)
    await pass(5000)
    expect(field('subjective').value).toBe(there!.soap.subjective)
    expect(keptTexts()).toEqual([])
    for (const part of ['別の画面の評価', 'この画面の評価', '選ばなかった文', '取り込みました']) expect(has(part), part).toBe(false)
    expect(four()).toEqual(there!.soap)
    expect(desk.drafts[encounterId]).toEqual(there)
    expect(desk.puts().filter((b) => b.encounterId !== 'e-1')).toEqual([])
  })

  it.each(others.flatMap((to) => [['保存の答え', ...to] as const, ['読み直しの応答', ...to] as const]))('%sを待つ間に、%sを開く：遅れて届いても、開いた先の欄・下書きは変わらない', async (what, _, encounterId, marks) => {
    const desk = new MergeDesk()
    await openDesk(desk)
    const there = desk.drafts[encounterId]
    desk.otherSaves({ subjective: '別の画面の訴え' })
    write({ plan: 'この画面の計画' })
    const held = desk.stop(what === '保存の答え' ? isPut : isRead)
    await autosave()
    expect(held.arrived()).toBe(true)
    goReception()
    // 離れる前の保存の結果を待って止まる作りなら、止めた答えを先に返す
    await pass(1000)
    if (screen.queryByRole('region', { name: '選んだ行の操作' }) === null && dialogs().length === 0) await held.release()
    if (dialogs().length > 0) await goAnyway()
    await openVisit(...marks)
    await held.release()
    await pass(5000)
    expect(four()).toEqual(there!.soap)
    expect(desk.drafts[encounterId]).toEqual(there)
    expect(desk.puts().filter((b) => b.encounterId !== 'e-1')).toEqual([])
    for (const part of ['取り込みました', '別の画面の内容', 'この画面の計画']) expect(has(part), part).toBe(false)
    // 患者1の下書きでは、別の画面の文が消えていない
    expect(desk.draft.soap.subjective).toBe('別の画面の訴え')
  })
})

describe('離れる前の保存で重なったとき', () => {
  it('取り込んで保存し直せたら、確かめを出さずに離れる。下書きには両方の文がある', async () => {
    const desk = new MergeDesk()
    await openDesk(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    goReception()
    await pass(1000)
    expect(dialogs()).toEqual([])
    await waitFor(() => expect(document.getElementById('soap-plan')).toBeNull())
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価', plan: 'この画面の計画' })
  })

  it('両方で変わった欄があれば、離れずに確かめを出し、［この画面に残る］で選べる', async () => {
    const desk = new MergeDesk()
    await openDesk(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ assessment: 'この画面の評価' })
    goReception()
    const d = await leaveDialog()
    await press('この画面に残る', d)
    expect(choices()).toEqual([A])
    await pick(A, 'mine')
    await resume()
    expect(desk.draft.soap.assessment).toBe('この画面の評価')
  })
})

describe('CF-V15（離れる前・［状態を戻す］）：選ばなかった文が残っていることに気づける', () => {
  it.each([['受付一覧', async () => goReception()], ['ログアウト', logout]] as const)('%s：確かめの窓に「選ばなかった文が、記録の面に残っています。」が出て、［この画面に残る］で文が残る。消した後は確かめを出さない', async (name, leave) => {
    const { onLogout } = await withKept()
    await leave()
    const d = await leaveDialog()
    expect(text(d)).toContain(squeeze(keptLine))
    expect(text(d)).not.toContain('別の画面の評価')
    await press('この画面に残る', d)
    expect(keptTexts()).toHaveLength(1)
    expect(onLogout).not.toHaveBeenCalled()
    await eraseKept()
    await leave()
    await pass(1000)
    expect(dialogs()).toEqual([])
    if (name === 'ログアウト') expect(onLogout).toHaveBeenCalledTimes(1)
    else expect(document.getElementById('soap-plan')).toBeNull()
  })

  it('［状態を戻す］：窓を開かず、戻していないことと、次にすることを知らせる。消せば戻す窓が開く', async () => {
    await withKept()
    await press('状態を戻す')
    await pass(1000)
    expect(dialogs()).toEqual([])
    expectNotice(`${keptLine}状態は戻していません。要る文を写して［選ばなかった文を消す］を押してから、もう一度［状態を戻す］を押してください。`)
    expect(keptTexts()).toHaveLength(1)
    await eraseKept()
    await press('状態を戻す')
    await pass(500)
    expect(screen.getByRole('dialog', { name: '受付の状態を戻す' })).toBeTruthy()
  })

  it('「保存できなかった入力」も残っている：離れる前の窓に両方が出て、［状態を戻す］の知らせに両方のボタンの名前が出る', async () => {
    const { desk } = await withKept()
    write({ plan: '保存できなかった計画' })
    desk.otherDiscards()
    await autosave()
    expect(keptTexts()).toHaveLength(1)
    expect(has('保存できなかった入力（')).toBe(true)
    await press('状態を戻す')
    await pass(1000)
    expect(dialogs()).toEqual([])
    const told = noticeWith('状態は戻していません').concat(noticeWith('状態を戻していません'))
    expect(told.some((t) => t.includes(squeeze('［選ばなかった文を消す］')) && t.includes(squeeze('［保存できなかった入力を消す］')))).toBe(true)
    goReception()
    const d = await leaveDialog()
    expect(text(d)).toContain(squeeze(keptLine))
    expect(text(d)).toContain('保存できなかった入力')
  })

  it('［状態を戻す］の前の保存で重なった：戻す窓を開かず、戻していないことの後に、取り込んだことを知らせる', async () => {
    const desk = new MergeDesk()
    await openDesk(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    await press('状態を戻す')
    await pass(1000)
    expect(dialogs()).toEqual([])
    const told = noticeWith('に保存した内容を取り込みました：A（評価）。')
    expect(told).toHaveLength(1)
    expect(told[0]).toMatch(/状態(を|は)戻していません.*別の画面であなたが10:35に保存した内容を取り込みました/)
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価', plan: 'この画面の計画' })
  })
})
