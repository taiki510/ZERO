// #550 E2a 文書の第1版の確定（docs/specs/documents.md 20.7・20.13・26.3・26.4、20.17 の DOC-V5・V7・V12・V16・V24 のうち確定の窓の分）の受入テスト。実装より先に qa が書いた。部品と推測した点は documentKit.test.tsx。
// 訂正の版の確定（理由と渡した事実）は E2b。窓の大きさ（DOC-V6）は、実装の PR の通し試験で確かめる（26.6）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  box, candidate, checkButton, confirmButton, CORRECTING, documentRead, earlier, ELSEWHERE, finalizeDialog, finalizePost, focusKept, focusText, locked, noticeChecks, openFinalize, openRef, openWriting, page, pause, plan, press, pressable, problem, row, savePut, server500, sheet, squeeze, start, tabText, TODAY, type,
  waitPage, writing, type Desk, type Doc, type Json,
} from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })

const goal = { text: '架空の今回の目標' }
const main_disease = { selected: ['diabetes'] }
/** 検査結果を差し込み、前回の文を写し、日付のない値を手で入れた下書き。 */
const rich = (over: Partial<Doc> = {}): Doc => plan('doc-1', { cells: { main_disease, goal, guidance: { text: '前回の指導の文', copiedFrom: 'doc-aug-v1' }, hba1c: { value: '7.4', source: 'a-nov' }, bmi: { value: '25.3', valueDate: null, source: null } }, ...over })
const lab = (desk: Desk) => desk.sources.find((s) => s.sourceId === 'a-nov')!
/** 知らせが2件になる：写した元が訂正され、検査結果に取り込めていない訂正がある。 */
const twoNotices = (desk: Desk) => {
  Object.assign(desk.find('doc-aug'), { number: 2 })
  lab(desk).blocked = 'rj-1'
}
const dialogText = () => squeeze(finalizeDialog()?.textContent)
const DONE = '療養計画書第1版を確定しました（10:20）'
const CHANGED = '確かめている間に内容が変わりました。もう一度確かめてください。'
/** 確定していないと言い切る文。結果が分からない間は、どれも出さない。 */
const DENIED = /確定していません|確定できませんでした/
/** 確定したのが自分の要求だと言い切る文（第N版を確定しました）。200 が返ったときだけ書く。 */
const CLAIMED = /第\d+版を確定しました/
const NOT_THE_WINDOW = '確定の窓で確かめた内容と違うことがあります。確定した内容を確かめてください。'
const DISCARDED = 'この下書きは、別の画面で破棄されています。入力は残っていますが、保存できません。'
/** もう書けない下書き：打った入力は読むだけで残り、保存も確定も押せず、自動の保存も送らない（26.7）。 */
const expectDead = async (desk: Desk, typed: string) => {
  expect(finalizeDialog()).toBeNull()
  expect(writing()).toBe(true)
  expect(box('行動の目標').value).toBe(typed)
  expect(locked(box('行動の目標'))).toBe(true)
  for (const name of ['下書きを保存する', '内容を確かめて確定する', '下書きを破棄する']) expect(pressable(screen.queryByRole('button', { name })), name).toBe(false)
  await focusKept()
  const sent = desk.writes().length
  await pause(3500) // 自動の保存の間隔を超えて待つ
  expect(desk.writes()).toHaveLength(sent)
}

describe('DOC-V5・HZ-104 窓に出た内容と、確定される版が同じ', () => {
  it('保存してから下書きを読み直し、その1つの応答から窓を作る。写したままの欄・日付なしの値を並べ、読んだ版の番号で確定する', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    type(box('行動の目標'), '確定の直前に打った文')
    await openFinalize()
    const text = dialogText()
    for (const part of ['架空春子', 'カクウハルコ', '1958/03/14', '本日09:55', '第1版', '次の内容を確定します。確定した後は、訂正でだけ直せます。', '架空の今回の目標', '確定の直前に打った文', '7.4', '2026/11/20', '糖尿病']) expect(text).toContain(squeeze(part))
    expect(text).toMatch(/前回から写したままの欄：指導の内容/)
    expect(text).toMatch(/日付なしの値：BMI/)
    const order = desk.of((c) => savePut(c) || documentRead(c)).map((c) => c.method)
    expect(order.lastIndexOf('PUT')).toBeGreaterThan(0)
    expect(order.at(-1)).toBe('GET') // 最後の保存の後に読み直している

    press('確定する', finalizeDialog()!)
    await waitPage(DONE)
    expect(desk.of(finalizePost).map((c) => c.body)).toEqual([{ requestId: expect.any(String) as string, patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1, expectedRevision: 2, acknowledged: [] }])
    expect(desk.find('doc-1')).toMatchObject({ status: 'finalized', cells: { behavior_goal: { text: '確定の直前に打った文' } } })
  })

  it('保存の応答を待つ間：欄は読むだけで、差し込み・写し・破棄を止め、押したボタンは aria-disabled。窓の文と確定される版が同じ', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    await openRef(/^差し込む値/)
    await waitFor(() => expect(candidate('58.4')).not.toBeNull())
    type(box('行動の目標'), '送った文')
    const held = desk.hold(savePut)
    fireEvent.click(checkButton())
    await waitFor(() => expect(held.arrived()).toBe(true))
    for (const label of ['行動の目標', '達成の目標', '体重', 'BMI']) expect(locked(box(label)), label).toBe(true)
    expect(checkButton().getAttribute('aria-disabled')).toBe('true')
    expect(pressable(within(candidate('58.4')!).getByRole('button', { name: /^差し込む/ }))).toBe(false)
    expect(pressable(screen.getByRole('button', { name: '下書きを破棄する' }))).toBe(false)
    expect(finalizeDialog()).toBeNull()
    await held.release()
    await waitFor(() => expect(finalizeDialog()).not.toBeNull())
    expect(dialogText()).toContain('送った文')
    press('確定する', finalizeDialog()!)
    await waitPage(DONE)
    expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('送った文')
  })

  it('保存の後、読み直しの前に別の画面が保存した：窓を開かず、入力を残して重なりを知らせる', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    type(box('行動の目標'), '残すべき入力')
    const held = desk.hold(savePut)
    fireEvent.click(checkButton())
    await waitFor(() => expect(held.arrived()).toBe(true))
    Object.assign(desk.find('doc-1'), { revision: 3, cells: { ...desk.find('doc-1').cells, goal: { text: '別の画面で書いた目標' } } })
    await held.release()
    await waitPage('この下書きは、別の画面で先に保存されています。')
    expect(finalizeDialog()).toBeNull()
    expect(box('行動の目標').value).toBe('残すべき入力')
    expect(locked(box('行動の目標'))).toBe(false)
    expect(desk.of(finalizePost)).toEqual([])
  })

  it.each<[string, (d: Desk) => void]>([
    ['保存', (d) => d.answer(savePut, server500)],
    ['保存の後の読み直し', (d) => d.answer(documentRead, server500, true)],
  ])('%sに失敗した：窓を開かず、入力を残し、また書けるようにする', async (_n, prepare) => {
    const desk = start([rich(), earlier()])
    await openWriting()
    type(box('行動の目標'), '残すべき入力')
    prepare(desk)
    const before = page()
    fireEvent.click(checkButton())
    await waitFor(() => expect(checkButton().getAttribute('aria-disabled')).not.toBe('true'))
    await pause()
    expect(finalizeDialog()).toBeNull()
    expect(page()).not.toBe(before)
    expect(box('行動の目標').value).toBe('残すべき入力')
    expect(locked(box('行動の目標'))).toBe(false)
  })

  it('保存の応答を待つ間に［診察に戻る］を押した：後から確定の窓を開かない', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    type(box('行動の目標'), '送った文')
    const held = desk.hold(savePut)
    fireEvent.click(checkButton())
    await waitFor(() => expect(held.arrived()).toBe(true))
    fireEvent.click(screen.getByRole('button', { name: '診察に戻る' }))
    await pause()
    await held.release()
    await pause()
    expect(finalizeDialog()).toBeNull()
    expect(desk.of(finalizePost)).toEqual([])
    expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('送った文')
  })

  it('［やめる］：確定せず、また書けて、フォーカスは押したボタンに戻る', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    await openFinalize()
    press('やめる', finalizeDialog()!)
    await waitFor(() => expect(finalizeDialog()).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(checkButton()))
    expect(locked(box('達成の目標'))).toBe(false)
    expect(desk.of(finalizePost)).toEqual([])
  })

  it('［確定する］の2度押しでも、送るのは1回。完了したら「文書」の画面（DO）のその文書へ移り、知らせにフォーカスを移す（20.7。E2a の間だけの「診察画面に戻る」を、E2b で置き換えた。26.0）', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    await openFinalize()
    const held = desk.hold(finalizePost)
    const run = confirmButton()
    fireEvent.click(run)
    fireEvent.click(run)
    await waitFor(() => expect(held.arrived()).toBe(true))
    expect(desk.of(finalizePost)).toHaveLength(1)
    await held.release()
    await waitPage(DONE)
    expect(desk.of(finalizePost)).toHaveLength(1)
    await waitFor(() => expect(screen.queryByRole('region', { name: 'この患者の文書' })).not.toBeNull())
    expect(squeeze(screen.getByRole('region', { name: '選んだ文書' }).textContent)).toContain('療養計画書')
    await waitFor(() => expect(focusText()).toContain(DONE))
    expect(page()).toContain('窓口で印刷して渡せます。')
    press('診察に戻る')
    await waitFor(() => expect(tabText()).toBe('文書')) // 書いている途中の数が減る
  })
})

describe('DOC-V5・HZ-104・HZ-110 確定の窓を開いている間に、その下書きが別の画面で変わった（26.7）', () => {
  /** 窓を開いた後に、別の画面での操作を起こし、［確定する］を押す。 */
  const press2 = async (meanwhile: (d: Desk) => void) => {
    const desk = start([rich(), earlier()])
    await openWriting()
    type(box('行動の目標'), '残すべき入力')
    await openFinalize()
    meanwhile(desk)
    press('確定する', finalizeDialog()!)
    return desk
  }

  it('違う内容で保存されていた（409 draft-revision-conflict）：確定の要求は1回だけで、下書きのまま。重なりを知らせ、入力が残る', async () => {
    const desk = await press2((d) => d.savedElsewhere('doc-1'))
    await waitPage('この下書きは、別の画面で先に保存されています。入力は残っています。')
    await pause()
    expect(finalizeDialog()).toBeNull()
    expect(desk.of(finalizePost)).toHaveLength(1) // 新しい revision を読み直して、自動で送り直さない
    expect(desk.find('doc-1')).toMatchObject({ status: 'draft', cells: { goal: { text: ELSEWHERE } } })
    expect(box('行動の目標').value).toBe('残すべき入力')
    expect(box('達成の目標').value).toBe(goal.text)
    expect(locked(box('行動の目標'))).toBe(false)
    expect(page()).not.toMatch(CLAIMED)
    await focusKept()
  })

  it('違う内容で確定されていた（409 no-open-draft）：「確定しました」と書かず、確定されている内容を出して確かめさせる', async () => {
    const desk = await press2((d) => d.finalizedElsewhere('doc-1'))
    await waitPage('この文書は、別の画面で先に確定されています（10:18）。')
    await waitPage(NOT_THE_WINDOW)
    await waitPage(ELSEWHERE)
    expect(page()).not.toMatch(CLAIMED)
    expect(desk.of(finalizePost)).toHaveLength(1)
    expect(desk.find('doc-1').cells.goal?.text).toBe(ELSEWHERE)
    await expectDead(desk, '残すべき入力')
  })

  it('別の医師に破棄されていた（409 no-open-draft）：破棄されたことを知らせる', async () => {
    const desk = await press2((d) => d.discardedElsewhere('doc-1'))
    await waitPage(DISCARDED)
    expect(page()).not.toMatch(CLAIMED)
    expect(page()).not.toContain('先に確定されています')
    expect(desk.of(finalizePost)).toHaveLength(1)
    await expectDead(desk, '残すべき入力')
  })

  it('確定され、訂正が書きかけだった（revision は同じ。#1306）：窓を開いたときの番号のまま送り、見ていない訂正の書きかけを確定しない', async () => {
    const desk = await press2((d) => d.correctedElsewhere('doc-1', d.find('doc-1').revision))
    await waitPage('この文書は、別の画面で先に確定されています（10:18）。')
    await waitPage(ELSEWHERE)
    expect(desk.of(finalizePost).map((c) => [c.body.versionNumber, c.body.attemptNumber])).toEqual([[1, 1]])
    expect(desk.find('doc-1')).toMatchObject({ status: 'draft', number: 2, cells: { goal: { text: CORRECTING } }, correctionReason: '架空の訂正の理由' })
    expect(page()).not.toMatch(CLAIMED)
    expect(box('達成の目標').value).toBe(goal.text) // 訂正の書きかけを、第1版の欄に入れない
    await expectDead(desk, '残すべき入力')
  })
})

describe('DOC-V13・HZ-008・HZ-101 確定が患者の取り違えの 409：窓を閉じ、残して止める（20.13・26.7）', () => {
  it.each(['document-context-mismatch', 'document-source-not-of-patient'])('%s：欄は読むだけ、自動の保存が止まり、［患者を開き直す］だけを置く', async (code) => {
    const desk = start([rich(), earlier()], (d) => d.answer(finalizePost, () => problem(409, code)))
    await openWriting()
    type(box('行動の目標'), '残すべき入力')
    await openFinalize()
    press('確定する', finalizeDialog()!)
    await waitPage('の患者か受付が合いません。確定していません。')
    expect(screen.getByRole('button', { name: '患者を開き直す' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: /確定されたか確かめる|もう一度/ })).toBeNull()
    expect(desk.of(finalizePost)).toHaveLength(1)
    await expectDead(desk, '残すべき入力')
  })
})

describe('DOC-V7・HZ-586・HZ-593 知らせを1件ずつ確かめ、変わったら確かめ直す', () => {
  it('すべてにチェックがそろうまで［確定する］を押せず、残りの理由を出す。送るのは、見せた知らせの全部', async () => {
    const desk = start([rich(), earlier()], twoNotices)
    await openWriting()
    await openFinalize()
    expect(noticeChecks().map((c) => c.checked)).toEqual([false, false])
    expect(dialogText()).toMatch(/写した元が訂正された|写した元の療養計画書/)
    expect(dialogText()).toContain('取り込めていない訂正')
    expect(within(finalizeDialog()!).queryByRole('button', { name: /すべて|まとめて/ })).toBeNull()
    expect(pressable(confirmButton())).toBe(false)
    fireEvent.click(noticeChecks().find((c) => /指導の内容/.test(c.closest('label')?.textContent ?? ''))!)
    expect(pressable(confirmButton())).toBe(false)
    expect(dialogText()).toContain('確定できない理由：HbA1cの知らせを確かめていません')
    fireEvent.click(noticeChecks().find((c) => !c.checked)!)
    press('確定する', finalizeDialog()!)
    await waitPage(DONE)
    const sent = desk.of(finalizePost)[0]!.body.acknowledged as Json[]
    expect(sent).toHaveLength(2)
    expect(sent).toEqual(expect.arrayContaining([{ fieldKey: 'guidance', kind: 'copied_superseded', observedId: 'doc-aug-v2' }, { fieldKey: 'hba1c', kind: 'lab_blocked_correction', observedId: 'rj-1' }]))
  })

  it('409 document-notices-unacknowledged：窓を読み直した内容に替え、チェックをすべて外し、知らせにフォーカスを移す', async () => {
    const desk = start([rich(), earlier()], (d) => (lab(d).blocked = 'rj-1'))
    await openWriting()
    await openFinalize()
    fireEvent.click(noticeChecks()[0]!)
    Object.assign(desk.find('doc-aug'), { number: 2 }) // 写した元が、窓を開いた後に訂正された
    press('確定する', finalizeDialog()!)
    await waitFor(() => expect(dialogText()).toContain(squeeze(CHANGED)))
    await waitFor(() => expect(noticeChecks().map((c) => c.checked)).toEqual([false, false]))
    expect(pressable(confirmButton())).toBe(false)
    await waitFor(() => expect(focusText()).toContain(squeeze(CHANGED)))
    for (const c of noticeChecks()) fireEvent.click(c)
    press('確定する', finalizeDialog()!)
    await waitPage(DONE)
    const [first, second] = desk.of(finalizePost)
    expect((second!.body.acknowledged as Json[]).length).toBe(2)
    expect(second!.body.requestId).not.toBe(first!.body.requestId) // 中身の違う、新しい確定
  })

  it('409 document-source-changed：窓では通せない。変わった値と［閉じて直す］を出し、［確定する］を押せない', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    await openFinalize()
    lab(desk).state = 'unlinked' // 窓を開いた後に、結び付けが取り消された
    press('確定する', finalizeDialog()!)
    await waitFor(() => expect(dialogText()).toContain('別の患者の値だった'))
    expect(dialogText()).toContain(squeeze(CHANGED))
    expect(pressable(within(finalizeDialog()!).queryByRole('button', { name: '確定する' }))).toBe(false)
    press('閉じて直す', finalizeDialog()!)
    await waitFor(() => expect(finalizeDialog()).toBeNull())
    expect(locked(box('達成の目標'))).toBe(false)
    expect(squeeze(row('HbA1c').textContent)).toContain('別の患者の値だった')
    await focusKept()
    expect(desk.find('doc-1').status).toBe('draft')
  })

  it('409 lab-result-unreviewed：確定していないことと、止めた値・採取日・結果を開く道を出す。「結び付け直した」と書かない', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    await openFinalize()
    lab(desk).reason = 'unreviewed'
    press('確定する', finalizeDialog()!)
    await waitFor(() => expect(dialogText()).toContain('確定していません。次の検査結果を、医師がまだ確認していません。'))
    expect(dialogText()).toMatch(/HbA1c.*7\.4.*2026\/11\/20/)
    expect(dialogText()).not.toContain('結び付け直した')
    expect(within(finalizeDialog()!).getByRole('button', { name: '閉じて結果を開く' })).toBeTruthy()
    expect(desk.find('doc-1').status).toBe('draft')
  })

  it.each<[string, () => Response, string]>([
    ['document-too-long', () => problem(409, 'document-too-long'), '紙が10枚を超えるため確定できません。長い欄を短くしてください。'],
    ['facility-profile-missing', () => problem(409, 'facility-profile-missing'), '医療機関の情報が登録されていません。管理者に頼んでください。'],
  ])('409 %s：理由を窓の中に出す', async (_n, refuse, text) => {
    const desk = start([rich(), earlier()], (d) => d.answer(finalizePost, refuse))
    await openWriting()
    await openFinalize()
    press('確定する', finalizeDialog()!)
    await waitFor(() => expect(dialogText()).toContain(text))
    expect(desk.of(finalizePost)).toHaveLength(1)
  })

  it('400 document-incomplete：窓を閉じ、最初の空いた欄へフォーカスを移す', async () => {
    const desk = start([rich(), earlier()], (d) => d.answer(finalizePost, () => problem(400, 'document-incomplete', { fields: ['goal', 'main_disease'] })))
    await openWriting()
    await openFinalize()
    press('確定する', finalizeDialog()!)
    await waitFor(() => expect(finalizeDialog()).toBeNull())
    // 様式の順では、主病が達成の目標より先
    await waitFor(() => expect(row('主病').contains(document.activeElement)).toBe(true))
    expect(locked(box('達成の目標'))).toBe(false)
    expect(desk.of(finalizePost)).toHaveLength(1)
  })

  it('必須の欄が空なら、確定できない理由を出して窓を開かせない', async () => {
    const desk = start([plan('doc-1', { cells: { goal } })])
    await openWriting()
    await waitFor(() => expect(page()).toMatch(/確定できない理由：[^。]*主病/))
    expect(pressable(checkButton())).toBe(false)
    fireEvent.click(checkButton())
    await pause()
    expect(finalizeDialog()).toBeNull()
    expect(desk.of(finalizePost)).toEqual([])
  })
})

describe('DOC-V12・HZ-104 確定の結果が分からない間（26.4）', () => {
  /** 確定を送り、応答だけを失う。effect が真なら、サーバーでは確定している。 */
  const unknown = async (effect: boolean, prepare: (d: Desk) => void = () => undefined) => {
    const desk = start([rich(), earlier()], (d) => { prepare(d); d.lose(finalizePost, effect) })
    await openWriting()
    await openFinalize()
    for (const c of noticeChecks()) fireEvent.click(c)
    press('確定する', finalizeDialog()!)
    await waitPage('確定できたか分かりません。')
    expect(page()).not.toMatch(DENIED)
    return desk
  }

  it.each([['サーバーでは確定していた', true], ['届いていなかった', false]] as const)('%s：同じ requestId・同じ本文で確かめ、確定は1つだけ', async (_n, effect) => {
    const desk = await unknown(effect)
    press('確定されたか確かめる')
    await waitPage(DONE)
    const [first, second] = desk.of(finalizePost)
    expect(second!.body).toEqual(first!.body)
    expect(desk.of(finalizePost)).toHaveLength(2)
  })

  it('分からないまま窓を閉じた：欄は読むだけのまま、［確定されたか確かめる］が画面に残り、自動の保存も送らない', async () => {
    const desk = await unknown(true)
    const close = within(finalizeDialog()!).queryByRole('button', { name: /^(やめる|閉じる)$/ })
    expect(close, '応答が来ないときに、窓に閉じ込めない').not.toBeNull()
    fireEvent.click(close!)
    await waitFor(() => expect(finalizeDialog()).toBeNull())
    expect(writing()).toBe(true)
    for (const label of ['達成の目標', '行動の目標', 'BMI']) expect(locked(box(label)), label).toBe(true)
    expect(pressable(checkButton())).toBe(false)
    expect(page()).not.toMatch(DENIED)
    const saved = desk.of(savePut).length
    await pause(3500) // 自動の保存の間隔を超えて待つ
    expect(desk.of(savePut)).toHaveLength(saved)
    press('確定されたか確かめる')
    await waitPage(DONE)
    const [first, second] = desk.of(finalizePost)
    expect(second!.body).toEqual(first!.body)
  })

  const REFUSALS: [string, () => Response][] = [
    ['403', () => problem(403, 'forbidden')],
    ['404', () => new Response('', { status: 404 })],
    ['符号のない 400（偽造リクエスト対策など）', () => new Response('', { status: 400 })],
    ['500', server500],
  ]
  // サーバーの状態は、確定していた・まだ下書き・読み直しも断られて分からない、の3通り
  it.each(REFUSALS.flatMap(([n, refuse]) => (['確定していた', 'まだ下書き', '読み直しも断られた'] as const).map((state) => [n, state, refuse] as const)))('確かめ直しが %s（サーバーでは：%s）：確定していないと言い切らない', async (_n, state, refuse) => {
    const desk = await unknown(state !== 'まだ下書き')
    desk.answer(finalizePost, refuse)
    if (state === '読み直しも断られた') desk.answer(documentRead, refuse, true)
    press('確定されたか確かめる')
    await waitFor(() => expect(desk.of(finalizePost)).toHaveLength(2))
    await pause()
    // 自分の要求に 200 が返っていないので、読み直して確定済みでも「確定しました」とは書かない（別の画面が違う内容で確定したこともある。HZ-104）
    expect(page()).not.toMatch(DENIED)
    expect(page()).not.toMatch(CLAIMED)
    if (state === '確定していた') {
      expect(page()).toContain('この文書は確定されています（10:20）。別の画面で確定したこともあるので、確定した内容を確かめてください。')
      expect(page()).toContain(goal.text)
    } else expect(page()).toMatch(/確定できたか(分かりません|確かめられませんでした)/)
    expect(desk.docs.filter((d) => d.encounterId === 'e-1')).toHaveLength(1)
  })

  // 自分の確定が届いていれば、本物のサーバーは同じ requestId に 200 を返す。409 no-open-draft になるのは、届かないうちに下書きが別の画面で終わったとき（DocumentService.FinalizeAsync）
  it('届かないうちに、別の画面が違う内容で確定していた：確かめ直しは 409 no-open-draft。「確定しました」と書かず、確定されている内容を出して確かめさせる', async () => {
    const desk = await unknown(false)
    desk.finalizedElsewhere('doc-1')
    press('確定されたか確かめる')
    await waitPage('この文書は、別の画面で先に確定されています（10:18）。')
    await waitPage(NOT_THE_WINDOW)
    await waitPage(ELSEWHERE) // 確定されている内容
    expect(page()).not.toMatch(CLAIMED)
    expect(page()).not.toMatch(/確定できたか分かりません/) // もう分かっている
    expect(desk.of(finalizePost)).toHaveLength(2)
    expect(desk.of(finalizePost)[1]!.body).toEqual(desk.of(finalizePost)[0]!.body)
    await expectDead(desk, '')
  })

  it('届かないうちに、別の医師が破棄していた：「確定しました」とも「分かりません」のままともせず、破棄されたことを知らせる', async () => {
    const desk = await unknown(false)
    desk.discardedElsewhere('doc-1')
    press('確定されたか確かめる')
    await waitPage(DISCARDED)
    expect(page()).not.toMatch(CLAIMED)
    expect(page()).not.toMatch(/確定できたか分かりません|確定されています/)
    await expectDead(desk, '')
  })

  it('届かないうちに、別の画面が確定して訂正を書きかけていた（revision は同じ。#1306）：訂正の書きかけを確定せず、欄にも出さない', async () => {
    const desk = await unknown(false)
    desk.correctedElsewhere('doc-1', desk.find('doc-1').revision)
    press('確定されたか確かめる')
    await waitPage('この文書は、別の画面で先に確定されています（10:18）。')
    expect(page()).not.toMatch(CLAIMED)
    expect(box('達成の目標').value).not.toBe(CORRECTING)
    expect(desk.find('doc-1')).toMatchObject({ status: 'draft', number: 2, cells: { goal: { text: CORRECTING } } })
    await expectDead(desk, '')
  })

  it('届かないうちに、別の画面が保存していた：確かめ直しは 409 draft-revision-conflict。新しい番号で送り直さず、重なりを知らせる', async () => {
    const desk = await unknown(false)
    desk.savedElsewhere('doc-1')
    press('確定されたか確かめる')
    await waitPage('この下書きは、別の画面で先に保存されています。')
    expect(page()).not.toMatch(CLAIMED)
    expect(desk.of(finalizePost)).toHaveLength(2)
    expect(desk.of(finalizePost)[1]!.body).toEqual(desk.of(finalizePost)[0]!.body)
    expect(desk.find('doc-1')).toMatchObject({ status: 'draft', cells: { goal: { text: ELSEWHERE } } })
  })

  it('届いていなかった確定の確かめ直しが 409 lab-result-unreviewed：頭を「確定できたか確かめられませんでした。」にし、読み直して下書きのままなら、また書ける', async () => {
    const desk = await unknown(false)
    lab(desk).reason = 'unreviewed'
    press('確定されたか確かめる')
    await waitPage('確定できたか確かめられませんでした。')
    expect(page()).not.toContain('確定していません。次の検査結果を')
    expect(page()).toMatch(/まだ確認していません/)
    const close = finalizeDialog() === null ? null : within(finalizeDialog()!).queryByRole('button', { name: /^(やめる|閉じる|閉じて直す)$/ })
    if (close !== null) fireEvent.click(close)
    await waitFor(() => expect(locked(box('達成の目標'))).toBe(false))
    expect(desk.find('doc-1').status).toBe('draft')
  })

  it('送信中も窓を閉じられ、閉じた後に届いた応答で、別の窓を開かない', async () => {
    const desk = start([rich(), earlier()])
    await openWriting()
    await openFinalize()
    const held = desk.hold(finalizePost)
    press('確定する', finalizeDialog()!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    expect(dialogText()).toContain('閉じても、記録は進んでいることがあります。')
    fireEvent.keyDown(finalizeDialog()!, { key: 'Escape' })
    await waitFor(() => expect(finalizeDialog()).toBeNull())
    if (writing()) expect(locked(box('達成の目標'))).toBe(true)
    await held.release()
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(page()).not.toMatch(DENIED)
    expect(desk.of(finalizePost)).toHaveLength(1)
    await focusKept()
  })
})

describe('DOC-V24・HZ-585 結び付け直した後の未確認は、窓を開く前に止める', () => {
  it('理由を出し、確定を送らない。値と日付は欄に残る', async () => {
    const desk = start([rich({ entryDate: TODAY }), earlier()], (d) => (lab(d).linkReviewMissing = true))
    await openWriting()
    await waitPage('HbA1cの検査結果が未確認です')
    fireEvent.click(checkButton())
    await pause()
    expect(finalizeDialog()).toBeNull()
    expect(desk.of(finalizePost)).toEqual([])
    expect(within(sheet()).getAllByRole('textbox').length).toBeGreaterThan(0)
    expect(box('HbA1c').value).toBe('7.4')
  })
})
