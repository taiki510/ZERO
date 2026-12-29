// #550 E2a 文書を書く画面 DW（docs/specs/documents.md 20.4・20.5・20.13・26.3、20.17 の DOC-V2・V3・V4・V12・V16・V24 のうち DW の分）の受入テスト。実装より先に qa が書いた。部品と推測した点は documentKit.test.tsx。
// 画面の大きさ（DOC-V1・V6・V17）と、実物のサーバーの候補（DOC-V2）は、実装の PR の通し試験で確かめる（26.6）。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  box, candidate, candidatesRead, checkButton, copyCheck, copyPost, CORRECTING, createPost, dateBox, discardPost, docTab, documentRead, earlier, ELSEWHERE, focusKept, focusText, haruko2, insert, json, locked, openRef, openWriting, orders, page, pause, plan, press, pressable, problem, refPane, row, saveButton, savePut, sentField, server500, sheet,
  squeeze, start, stop, TODAY, type, typeDate, waitPage, writing, type Call, type Desk, type Doc,
} from './documentKit.test'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'

vi.setConfig({ testTimeout: 30000 })

/** 自動の保存（最後の入力から3秒）を待つ持ち時間。 */
const AUTO = { timeout: 9000 }
const rowText = (label: string) => squeeze(row(label).textContent)
/** 送った保存・写しの expectedRevision が、いつも前の応答の値（1つずつ順に送っている）。 */
const expectChained = (calls: readonly Call[], from = 1) => {
  expect(calls.map((c) => c.body.expectedRevision)).toEqual(calls.map((_, i) => from + i))
  for (const c of calls) expect([c.body.versionNumber, c.body.attemptNumber]).toEqual([1, 1]) // 見ている下書きの番号（#1306）
}
/** 差し込み・外すの保存は、値を何も送らない（6.4 の3）。 */
const expectNoValue = (c: Call | undefined, key: string) => {
  const f = sentField(c, key)
  expect([f.value ?? null, f.value2 ?? null, f.valueDate ?? null]).toEqual([null, null, null])
}
/** 差し込みを手で直した値のある下書き。 */
const edited = (): Doc => plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' }, weight: { value: '58.0', valueDate: null, source: 'w-today' } } })

describe('DOC-V2・REQ-331-3・HZ-586 差し込む値の候補（値の画面の試験。実物の応答は通し試験）', () => {
  it('この患者の値だけを新しい順に、日付・項目の名前・符号・検査会社つきで並べる。どれも選ばず、「最新」と書かない', async () => {
    start([plan('doc-1')])
    await openWriting()
    const ref = await openRef(/^差し込む値/)
    await waitPage('この患者の値だけを、新しい順に並べています（10:20時点）。')
    const text = squeeze(ref.textContent)
    const order = ['7.6', '7.4', '58.4', '59.6'].map((v) => text.indexOf(v))
    expect(order.every((n) => n >= 0)).toBe(true)
    expect(text.indexOf('7.6')).toBeLessThan(text.indexOf('7.4'))
    expect(text.indexOf('58.4')).toBeLessThan(text.indexOf('59.6'))
    for (const other of ['81.7', '9.9']) expect(text).not.toContain(other)
    expect(squeeze(candidate('7.4')!.textContent)).toMatch(/2026\/11\/20.*HbA1c（NGSP）.*3D046.*架空検査センター/)
    expect(squeeze(candidate('58.4')!.textContent)).toMatch(/本日.*2026\/12\/12.*体重/)
    expect(text).not.toContain('最新')
    expect(within(ref).queryAllByRole<HTMLInputElement>('radio').concat(within(ref).queryAllByRole<HTMLInputElement>('checkbox')).filter((e) => e.checked)).toEqual([])
  })

  it('未確認・単位違いの行は消さず、差し込めない理由を出す。未確認の行からは、保存してから結果を開く', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    const ref = await openRef(/^差し込む値/)
    await waitFor(() => expect(candidate('未確認のため差し込めない')).not.toBeNull())
    expect(within(candidate('未確認のため差し込めない')!).queryByRole('button', { name: /^差し込む/ })).toBeNull()
    expect(squeeze(ref.textContent)).toContain('単位が違うため差し込めない（mmol/mol）')
    expect(within(ref).getAllByRole('button', { name: /^差し込む/ })).toHaveLength(3) // 7.4・58.4・59.6

    desk.answer(savePut, server500)
    type(box('行動の目標'), '結果を見る前に書いた文')
    press(/^結果を開いて確かめる/, candidate('未確認のため差し込めない')!)
    await waitFor(() => expect(desk.of(savePut)).toHaveLength(1))
    await pause()
    expect(writing()).toBe(true) // 保存できなければ移らない
    expect(box('行動の目標').value).toBe('結果を見る前に書いた文')
  })

  it('続きがある欄は「ほかに前の値があります」と出し、前の値を読み足す', async () => {
    const desk = start([plan('doc-1')], (d) => {
      d.truncated = true
      d.sources.push({ ...d.sources.find((s) => s.sourceId === 'a-nov')!, sourceId: 'a-jul', value: '7.9', date: '2026-07-31' })
    })
    await openWriting()
    const ref = await openRef(/^差し込む値/)
    await waitPage('ほかに前の値があります')
    expect(squeeze(ref.textContent)).not.toContain('7.9')
    press('この欄の前の値も見る', ref)
    await waitFor(() => expect(squeeze(refPane().textContent)).toContain('7.9'))
    expect(desk.of(candidatesRead).at(-1)!.params.get('before')).toBe('2026-11-20')
    expect(squeeze(refPane().textContent)).toContain('7.4')
  })

  it('候補を読めない（503）：「ないとは限りません」と［読み直す］。記録がないとは書かない', async () => {
    start([plan('doc-1')], (d) => d.answer(candidatesRead, () => problem(503, 'document-source-unreadable')))
    await openWriting()
    await openRef(/^差し込む値/)
    await waitPage('検査結果を読み込めませんでした。ないとは限りません。')
    expect(page()).not.toMatch(/の記録はありません/)
    press('読み直す', refPane())
    await waitFor(() => expect(candidate('7.4')).not.toBeNull())
  })
})

describe('DOC-V3・HZ-583・HZ-585 差し込む・入れ替える・外す', () => {
  it('入れ替える保存に値を入れず、直前に別の欄へ打った文も送る。読み直すまで前の値を見せず、入力を止める', async () => {
    const desk = start([edited()])
    await openWriting()
    expect(box('体重').value).toBe('58.0')
    type(box('行動の目標'), '直前に打った文')
    const held = desk.hold(savePut)
    await insert('59.6')
    await waitFor(() => expect(held.arrived()).toBe(true))
    expect(box('体重').value).toBe('')
    expect(locked(box('体重'))).toBe(true)
    for (const old of ['58.0', '58.4']) expect(rowText('体重')).not.toContain(old)
    await held.release()
    await waitFor(() => expect(box('体重').value).toBe('59.6'))
    expect(rowText('体重')).toMatch(/差し込み.*予診.*体重.*2026\/08\/27/)
    expect(locked(box('体重'))).toBe(false)
    await waitFor(() => expect(row('体重').contains(document.activeElement), '差し込んだ欄へフォーカスを移す（20.14）').toBe(true))

    const saves = desk.of(savePut)
    expectChained(saves)
    const swap = saves.at(-1)
    expectNoValue(swap, 'weight')
    expect(sentField(swap, 'weight').source).toMatchObject({ sourceKind: 'preinterview', sourceId: 'w-aug' })
    expect(sentField(swap, 'behavior_goal').text).toBe('直前に打った文')
    expect(box('行動の目標').value).toBe('直前に打った文')
    expect(page()).not.toContain('別の画面で先に保存されています')
  })

  it('外す：値を送らず、欄は空になる。フォーカスはその欄に残る', async () => {
    const desk = start([edited()])
    await openWriting()
    press('差し込みを外す', row('体重'))
    await waitFor(() => expect(desk.of(savePut)).toHaveLength(1))
    expectNoValue(desk.of(savePut)[0], 'weight')
    expect(sentField(desk.of(savePut)[0], 'weight').source ?? null).toBeNull()
    await waitFor(() => expect(locked(box('体重'))).toBe(false))
    expect(box('体重').value).toBe('')
    expect(rowText('体重')).not.toContain('58.4')
    await focusKept()
    expect(row('体重').contains(document.activeElement)).toBe(true)
  })

  it('読み直しを待つ間に別の欄へ打った文を、読み直した下書きで消さず、移っていた欄からフォーカスを奪わない', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    const held = desk.hold(documentRead)
    await insert('7.4')
    await waitFor(() => expect(held.arrived()).toBe(true))
    act(() => box('指導の内容').focus())
    type(box('指導の内容'), '待つ間に打った文')
    await held.release()
    await waitFor(() => expect(box('HbA1c').value).toBe('7.4'))
    await pause()
    expect(document.activeElement).toBe(box('指導の内容'))
    expect(box('指導の内容').value).toBe('待つ間に打った文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.guidance?.text).toBe('待つ間に打った文'))
    expectChained(desk.of(savePut))
  })

  it('自動の保存の応答を待つ間に差し込んでも、順に送り、「別の画面で先に保存されています」を出さない', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    const held = desk.hold(savePut)
    type(box('行動の目標'), '1回目の文')
    await waitFor(() => expect(held.arrived()).toBe(true), AUTO)
    await insert('58.4')
    await pause()
    expect(desk.of(savePut)).toHaveLength(1) // 前の応答を受けるまで送らない
    await held.release()
    await waitFor(() => expect(box('体重').value).toBe('58.4'))
    expectChained(desk.of(savePut))
    expect(page()).not.toContain('別の画面で先に保存されています')
    expect(box('行動の目標').value).toBe('1回目の文')
  })

  it.each(['document-source-not-current', 'lab-result-unreviewed'])('断られた（409 %s）：前の表示に戻し、「差し込めませんでした。」と出す', async (code) => {
    const desk = start([edited()])
    await openWriting()
    desk.answer(savePut, () => problem(409, code))
    await insert('59.6')
    await waitPage('差し込めませんでした。')
    expect(box('体重').value).toBe('58.0')
    expect(locked(box('体重'))).toBe(false)
    expect(desk.of(savePut)).toHaveLength(1)
  })

  it.each<[string, (d: Desk) => void]>([
    ['保存の応答が届かない', (d) => d.lose(savePut)],
    ['保存の後の読み直しだけが失敗', (d) => d.answer(documentRead, server500)],
  ])('%s：前の値に戻さず、空のまま止めて「差し込めたか分かりません。」。［読み直す］で入った値を出す', async (_n, prepare) => {
    const desk = start([edited()])
    await openWriting()
    prepare(desk)
    await insert('59.6')
    await waitPage('差し込めたか分かりません。')
    expect(box('体重').value).toBe('')
    expect(locked(box('体重'))).toBe(true)
    expect(rowText('体重')).not.toContain('58.0')
    expect(page()).not.toContain('差し込めませんでした')
    press('読み直す', sheet())
    await waitFor(() => expect(box('体重').value).toBe('59.6'))
    expect(locked(box('体重'))).toBe(false)
  })
})

describe('HZ-597・HZ-583 手で直す・手で入れる値と日付（20.5）', () => {
  it('直すと「手で直した」と直す前の値を出し、日付を自動で入れず「日付なし」と出す。元に戻せる出所は残る', async () => {
    const desk = start([edited()])
    await openWriting()
    expect(rowText('体重')).toMatch(/手で直した.*直す前の値：58\.4kg/)
    expect(rowText('体重')).toContain('日付なし')
    expect(dateBox('体重')!.value).toBe('')
    typeDate('体重', TODAY)
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.weight).toEqual({ value: '58.0', valueDate: TODAY, source: 'w-today' }))
    await waitFor(() => expect(rowText('体重')).not.toContain('日付なし'))
  })

  it('手で入れた値も同じ。今日より後の日付は、送る前に断る', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    type(box('BMI'), '25.3')
    await waitFor(() => expect(rowText('BMI')).toContain('日付なし'))
    typeDate('BMI', '2026-12-13')
    await waitPage('今日より後の日付は入れられません（例：2026/12/12）')
    fireEvent.click(saveButton())
    await pause()
    expect(desk.of(savePut).map((c) => sentField(c, 'bmi').valueDate)).not.toContain('2026-12-13')
    expect(box('BMI').value).toBe('25.3')
    typeDate('BMI', TODAY)
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.bmi).toEqual({ value: '25.3', valueDate: TODAY, source: null }))
    await waitFor(() => expect(rowText('BMI')).toContain('手で入れた'))
  })

  it('差し込んだままの値には、日付の欄を出さない', async () => {
    start([plan('doc-1', { cells: { goal: { text: '架空の今回の目標' }, hba1c: { value: '7.4', source: 'a-nov' } } })])
    await openWriting()
    expect(rowText('HbA1c')).toMatch(/差し込み.*HbA1c（NGSP）.*2026\/11\/20/)
    expect(dateBox('HbA1c')).toBeNull()
  })
})

describe('DOC-V24・HZ-589 出所の印を、書いている欄に出す（20.10・26.3）', () => {
  it.each<[string, Partial<Desk['sources'][number]>, string]>([
    ['別の患者の値だった', { state: 'unlinked' }, '別の患者の値だった'],
    ['出所が訂正された', { state: 'superseded' }, '出所が訂正された'],
    ['確かめられない', { state: 'unknown' }, '確かめられない'],
    ['取り込めていない訂正', { blocked: 'rj-1' }, '取り込めていない訂正あり'],
    ['結び付け直した後の未確認', { linkReviewMissing: true }, '結び付け直した後、未確認'],
  ])('%s', async (_n, over, text) => {
    start([plan('doc-1', { cells: { goal: { text: '架空の今回の目標' }, hba1c: { value: '7.4', source: 'a-nov' } } })], (d) => Object.assign(d.sources.find((s) => s.sourceId === 'a-nov')!, over))
    await openWriting()
    expect(rowText('HbA1c')).toContain(text)
  })

  it('結び付け直した後の未確認があれば、確定できない理由と、結果を開くボタンを出す', async () => {
    start([plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' }, hba1c: { value: '7.4', source: 'a-nov' } } })], (d) => (d.sources.find((s) => s.sourceId === 'a-nov')!.linkReviewMissing = true))
    await openWriting()
    await waitPage('確定できない理由：HbA1cの検査結果が未確認です')
    expect(pressable(checkButton())).toBe(false)
    expect(within(sheet()).getByRole('button', { name: /HbA1c（採取\s*2026\/11\/20）の結果を開く/ })).toBeTruthy()
  })
})

describe('DOC-V4・HZ-593 前回の計画から写す', () => {
  const openPrevious = async (desk: Desk) => {
    await openWriting()
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('行動の目標')).not.toBeNull())
    return desk
  }

  it('チェックは空から始まり、「すべて選ぶ」を置かない。主病・達成の状況・値は選べない', async () => {
    await openPrevious(start([plan('doc-1'), earlier()]))
    expect(within(refPane()).getAllByRole<HTMLInputElement>('checkbox').map((c) => c.checked)).toEqual([false, false, false, false])
    for (const label of ['達成の目標', '行動の目標', '重点を置く領域', '指導の内容']) expect(copyCheck(label), label).not.toBeNull()
    expect(page()).not.toContain('すべて選ぶ')
    expect(squeeze(refPane().textContent)).toContain('前回の達成の文') // 読むだけで出す
  })

  it('文のある欄を選ぶと、消える欄の名前を出して確かめる。［やめる］なら何も送らない。写した欄に札が出る', async () => {
    const desk = await openPrevious(start([plan('doc-1'), earlier()]))
    fireEvent.click(copyCheck('達成の目標')!)
    fireEvent.click(copyCheck('行動の目標')!)
    press(/^選んだ欄を写す（2）/, refPane())
    await waitPage('次の欄の今の文は消えます：達成の目標')
    press('やめる')
    await pause()
    expect(desk.of(copyPost)).toEqual([])
    expect(box('達成の目標').value).toBe('架空の今回の目標')

    press(/^選んだ欄を写す（2）/, refPane())
    await waitPage('次の欄の今の文は消えます：達成の目標')
    press('置き換えて写す')
    await waitFor(() => expect(box('行動の目標').value).toBe('前回の行動の文'))
    expect(box('達成の目標').value).toBe('前回の目標の文')
    const [sent] = desk.of(copyPost)
    expect(sent!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', sourceVersionId: 'doc-aug-v1', overwrite: ['goal'] })
    expect([...(sent!.body.fieldKeys as string[])].sort()).toEqual(['behavior_goal', 'goal'])
    expect(rowText('行動の目標')).toMatch(/前回から写したまま.*2026\/08\/27/)
    await focusKept()

    type(box('行動の目標'), '今回の行動に直した文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(rowText('行動の目標')).toContain('写した後に直した'))
    expect(rowText('達成の目標')).toContain('前回から写したまま')
  })

  it('直前に打った文を先に保存してから写し、その文を残す', async () => {
    const desk = await openPrevious(start([plan('doc-1'), earlier()]))
    type(box('前回の目標の達成の状況'), '写す直前に打った文')
    fireEvent.click(copyCheck('指導の内容')!)
    press(/^選んだ欄を写す（1）/, refPane())
    await waitFor(() => expect(box('指導の内容').value).toBe('前回の指導の文'))
    expect(box('前回の目標の達成の状況').value).toBe('写す直前に打った文')
    expect(desk.find('doc-1').cells.achievement?.text).toBe('写す直前に打った文')
    const sent = desk.of((c) => savePut(c) || copyPost(c))
    expect(sent.map((c) => c.method)).toEqual(['PUT', 'POST'])
    expectChained(sent)
  })

  it('先の保存が失敗したら、写さない。入力を残す', async () => {
    const desk = await openPrevious(start([plan('doc-1'), earlier()]))
    desk.answer(savePut, server500)
    type(box('前回の目標の達成の状況'), '写す直前に打った文')
    fireEvent.click(copyCheck('指導の内容')!)
    press(/^選んだ欄を写す（1）/, refPane())
    await waitPage('入力を保存できなかったため、写していません。入力は残っています。')
    expect(desk.of(copyPost)).toEqual([])
    expect(box('前回の目標の達成の状況').value).toBe('写す直前に打った文')
  })

  it('写す元がない', async () => {
    start([plan('doc-1')])
    await openWriting()
    await openRef(/^前回の計画/)
    await waitPage('写せる療養計画書はありません。')
  })
})

describe('HZ-110・HZ-104 保存の衝突・失敗・結果が分からない（20.5・DOC-V12）', () => {
  it('別の画面で先に保存されていた：入力を残し、見比べるか、保存されている内容に替えるかを選ばせる', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    Object.assign(desk.find('doc-1'), { revision: 5, cells: { ...desk.find('doc-1').cells, goal: { text: '別の画面で書いた目標' } } })
    type(box('行動の目標'), '残すべき入力')
    fireEvent.click(saveButton())
    await waitPage('この下書きは、別の画面で先に保存されています。入力は残っています。')
    expect(box('行動の目標').value).toBe('残すべき入力')
    expect(box('達成の目標').value).toBe('架空の今回の目標')
    press('保存されている内容と見比べる')
    await waitFor(() => expect(squeeze(refPane().textContent)).toContain('別の画面で書いた目標'))
    expect(box('行動の目標').value).toBe('残すべき入力')
    press('保存されている内容に替える')
    await waitFor(() => expect(box('達成の目標').value).toBe('別の画面で書いた目標'))
    expect(box('行動の目標').value).toBe('')
    type(box('行動の目標'), '替えた後の文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('替えた後の文'))
    expect(desk.of(savePut).at(-1)!.body.expectedRevision).toBe(5)
  })

  it('前の保存が断られたら、待っている差し込みを送らない', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    const held = desk.hold(savePut, false)
    type(box('行動の目標'), '先に送る文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(held.arrived()).toBe(true))
    await insert('58.4')
    await held.answer(problem(409, 'draft-revision-conflict'))
    await pause()
    expect(desk.of(savePut)).toHaveLength(1)
    expect(box('行動の目標').value).toBe('先に送る文')
    expect(desk.find('doc-1').cells.weight).toBeUndefined()
  })

  it('保存に失敗した：残して知らせる。もう一度押せば、同じ入力を保存する', async () => {
    const desk = start([plan('doc-1')], undefined)
    await openWriting()
    desk.answer(savePut, server500)
    type(box('行動の目標'), '失敗しても残る文')
    fireEvent.click(saveButton())
    await waitPage('入力は残っています。')
    expect(page()).not.toMatch(/保存しました（10:20/)
    expect(box('行動の目標').value).toBe('失敗しても残る文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('失敗しても残る文'))
    await waitPage('保存しました（10:20）')
  })

  it.each([['サーバーでは保存された', true], ['届かなかった', false]] as const)('保存の応答がない（%s）：「保存していない」と言い切らず、入力を残す', async (_n, effect) => {
    const desk = start([plan('doc-1')])
    await openWriting()
    desk.lose(savePut, effect)
    type(box('行動の目標'), '応答のない文')
    fireEvent.click(saveButton())
    await waitPage('保存されたか分かりません。入力は残っています。')
    expect(page()).not.toMatch(/保存していません|保存できませんでした/)
    expect(box('行動の目標').value).toBe('応答のない文')
  })

  it('下書きを読めない：欄に書かせず、［読み直す］で開く', async () => {
    const desk = start([plan('doc-1')])
    desk.answer(documentRead, server500)
    const opening = openWriting()
    await waitPage('下書きを読み込めませんでした。')
    expect([...document.querySelectorAll('textarea')].filter((t) => !locked(t) && t.closest('[aria-label="文書の欄"]') !== null)).toEqual([])
    press('読み直す')
    await opening
    expect(desk.of(savePut)).toEqual([])
  })
})

describe('HZ-104・HZ-110 書いている間に、別の画面で確定・破棄された（409 no-open-draft。26.7）', () => {
  const FINALIZED = 'この文書は、別の画面で先に確定されています（10:18）。入力は残っていますが、保存できません。確定した内容を確かめてください。'
  const DISCARDED = 'この下書きは、別の画面で破棄されています。入力は残っていますが、保存できません。'
  const byAuto = async () => undefined // 最後の入力から3秒で、自動の保存が送る
  const byInsert = async () => insert('58.4')
  const byCopy = async () => {
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
    fireEvent.click(copyCheck('指導の内容')!)
    press(/^選んだ欄を写す/, refPane())
  }
  it.each<[string, string, (d: Desk) => void, () => Promise<void>, string]>([
    ['確定', '自動の保存', (d) => d.finalizedElsewhere('doc-1'), byAuto, FINALIZED],
    ['破棄', '自動の保存', (d) => d.discardedElsewhere('doc-1'), byAuto, DISCARDED],
    ['確定', '差し込み', (d) => d.finalizedElsewhere('doc-1'), byInsert, FINALIZED],
    ['確定', '写しの前の保存', (d) => d.finalizedElsewhere('doc-1'), byCopy, FINALIZED],
    ['確定の後の訂正の書きかけ（revision は同じ。#1306）', '自動の保存', (d) => d.correctedElsewhere('doc-1', 1), byAuto, FINALIZED],
  ])('%s・%s：入力を読むだけで残して知らせ、保存を繰り返さない', async (state, _op, meanwhile, go, text) => {
    const desk = start([plan('doc-1'), earlier()])
    await openWriting()
    type(box('行動の目標'), '保存できなかった入力')
    meanwhile(desk)
    const stored = JSON.stringify(desk.find('doc-1'))
    await go()
    await waitFor(() => expect(page()).toContain(squeeze(text)), AUTO)
    if (state !== '破棄') await waitPage(ELSEWHERE) // 確定されている内容を出す
    expect(box('行動の目標').value).toBe('保存できなかった入力')
    expect(locked(box('行動の目標'))).toBe(true)
    expect(box('達成の目標').value).not.toBe(CORRECTING)
    expect(page()).not.toMatch(/第\d+版を確定しました/)
    for (const name of ['下書きを保存する', '内容を確かめて確定する', '下書きを破棄する']) expect(pressable(screen.queryByRole('button', { name })), name).toBe(false)
    expect(desk.of(copyPost)).toEqual([])
    const sent = desk.writes().length
    await pause(3500) // 自動の保存の間隔を超えて待つ
    expect(desk.writes()).toHaveLength(sent)
    expect(sent).toBe(1)
    expect(JSON.stringify(desk.find('doc-1'))).toBe(stored)
  })

  it('もう保存できない下書きの画面から離れられる。保存を送り直さず、黙って捨てない', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    type(box('行動の目標'), '保存できなかった入力')
    desk.finalizedElsewhere('doc-1')
    fireEvent.click(saveButton())
    await waitPage(FINALIZED)
    press('診察に戻る')
    const dialog = await screen.findByRole('dialog') // 保存できない入力があるので、離れる前に確かめる（20.4）
    expect(writing()).toBe(true)
    fireEvent.click(within(dialog).getAllByRole('button').find((b) => /消|捨て|離れ|移る|診察に戻る/.test(b.textContent ?? ''))!)
    await waitFor(() => expect(docTab()?.getAttribute('aria-selected')).toBe('true'))
    expect(desk.of(savePut)).toHaveLength(1)
  })
})

describe('HZ-006・HZ-101 前の受付の文書を書いている（20.4）', () => {
  it('見出しの受付に日付と「（本日の受付ではありません）」が出る。本日の受付には出ない', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    expect(page()).not.toContain('本日の受付ではありません')
    stop()

    const before = start([plan('doc-1')], (d) => {
      const e = { encounterId: 'e-1', acceptedAt: '2026-12-11T00:55:00Z', serviceDate: '2026-12-11', isToday: false, departmentName: '糖尿病内科' }
      d.answer(documentRead, () => json({ ...d.document(d.find('doc-1')), encounter: e }), true)
    })
    await openWriting()
    await waitFor(() => expect(page()).toMatch(/2026\/12\/11（金）09:55の受付（本日の受付ではありません）/))
    expect([...desk.writes(), ...before.writes()]).toEqual([])
  })
})

describe('HZ-008・HZ-101 患者の取り違えの 409：残して止める（20.13）', () => {
  it.each<[string, (d: Desk) => Promise<void>]>([
    ['保存の document-context-mismatch', async (d) => {
      d.answer(savePut, () => problem(409, 'document-context-mismatch'))
      fireEvent.click(saveButton())
    }],
    ['差し込みの document-source-not-of-patient', async (d) => {
      d.answer(savePut, () => problem(409, 'document-source-not-of-patient'))
      await insert('58.4')
    }],
    ['写しの copy-source-not-of-patient', async (d) => {
      d.answer(copyPost, () => problem(409, 'copy-source-not-of-patient'))
      await openRef(/^前回の計画/)
      await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
      fireEvent.click(copyCheck('指導の内容')!)
      press(/^選んだ欄を写す/, refPane())
    }],
  ])('%s：入力を読むだけで残し、自動の保存を止め、［患者を開き直す］だけを置く', async (_n, provoke) => {
    const desk = start([plan('doc-1'), earlier()])
    await openWriting()
    type(box('行動の目標'), '取り違えても残る文')
    await provoke(desk)
    await waitPage('の患者か受付が合いません。何も保存していません。')
    expect(box('行動の目標').value).toBe('取り違えても残る文')
    expect(locked(box('行動の目標'))).toBe(true)
    expect(pressable(screen.queryByRole('button', { name: '下書きを保存する' }))).toBe(false)
    expect(pressable(screen.queryByRole('button', { name: '内容を確かめて確定する' }))).toBe(false)
    expect(screen.getByRole('button', { name: '患者を開き直す' })).toBeTruthy()
    const sent = desk.writes().length
    await pause(3500) // 自動の保存の間隔を超えて待つ
    expect(desk.writes()).toHaveLength(sent)
  })
})

describe('HZ-006・HZ-110 離れる・破棄する（20.4・20.14・DOC-V16）', () => {
  it('［診察に戻る］：先に保存する。保存できなければ移らず、入力を残す', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    desk.answer(savePut, server500)
    type(box('行動の目標'), '離れる前の文')
    press('診察に戻る')
    await waitFor(() => expect(desk.of(savePut)).toHaveLength(1))
    await pause()
    expect(writing()).toBe(true)
    expect(box('行動の目標').value).toBe('離れる前の文')
    const confirm = screen.queryByRole('dialog')
    if (confirm !== null) fireEvent.click(within(confirm).getAllByRole('button').find((b) => /やめる|戻る|続ける|この画面/.test(b.textContent ?? ''))!)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    press('診察に戻る')
    await waitFor(() => expect(docTab()?.getAttribute('aria-selected')).toBe('true'))
    expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('離れる前の文')
  })

  it('破棄：理由がなければ送れない。送った後は「文書」の画面（DO）へ移り、知らせにフォーカスを移して、件数を読み直す（20.14。E2a の間だけの「診察画面に戻る」を、E2b で置き換えた。26.0）', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    expect(squeeze(dialog.textContent)).toContain('架空春子')
    const run = () => within(dialog).getByRole('button', { name: /破棄する$/ })
    fireEvent.click(run())
    await pause()
    expect(desk.of(discardPost)).toEqual([])
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(run())
    await waitFor(() => expect(screen.queryByRole('region', { name: 'この患者の文書' })).not.toBeNull())
    await waitFor(() => expect(focusText()).toContain('破棄しました'))
    await focusKept()
    expect(squeeze(screen.getByRole('region', { name: 'この患者の文書' }).textContent)).toContain('この患者の文書はありません。')
    expect(desk.of(discardPost).map((c) => c.body)).toEqual([expect.objectContaining({ patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1, reason: '架空の理由', requestId: expect.any(String) as string })])
    press('診察に戻る')
    await waitFor(() => expect(squeeze(docTab()?.textContent)).toBe('文書'))
    expect(orders()).toBeTruthy()
    expect(desk.of(createPost)).toEqual([])
  })
})

describe('HZ-006・HZ-110 操作の順番を変えても、書いた文書と入力が食い違わない（design-and-verification.md 3.5。種は固定）', () => {
  // 同じ読みの2人の下書きを行き来しながら、打つ・差し込む・外す・保存する・応答を遅らせる・失敗させるを、乱数で並べる。
  const random = (seed: number) => () => {
    seed = (seed * 1103515245 + 12345) % 2147483648
    return seed / 2147483648
  }
  it.each([20261227, 550])('種 %i', async (seed) => {
    const other = plan('doc-2', { patient: haruko2, encounterId: 'e-2', cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '次の患者の目標' } } })
    const desk = start([plan('doc-1'), other])
    const next = random(seed)
    const texts: Record<string, string> = { 'doc-1': '', 'doc-2': '' }
    let now = 'doc-1'
    let count = 0
    const steps: string[] = []
    const passed = new Set<string>()
    const steady = () => waitFor(() => expect(locked(box('体重'))).toBe(false))
    const mineValue = () => (now === 'doc-1' ? '58.4' : '81.7')
    /** 差し込み済みの行には［差し込む］が出ない（見本 do-values.html）ので、先に外す。 */
    const clear = async () => {
      if (box('体重').value === '') return
      press('差し込みを外す', row('体重'))
      await waitFor(() => expect(desk.find(now).cells.weight?.source ?? null).toBeNull())
      await steady()
    }
    const ops: Record<string, () => Promise<void>> = {
      打つ: async () => {
        texts[now] = `${now}に打った文${++count}`
        type(box('行動の目標'), texts[now])
      },
      保存する: async () => {
        fireEvent.click(saveButton())
        await waitFor(() => expect(desk.find(now).cells.behavior_goal?.text ?? '').toBe(texts[now]))
      },
      差し込む: async () => {
        await clear()
        await insert(mineValue())
        await waitFor(() => expect(box('体重').value).toBe(mineValue()))
        await steady()
      },
      応答を遅らせて差し込む: async () => {
        await clear()
        const held = desk.hold(savePut)
        await insert(mineValue())
        await waitFor(() => expect(held.arrived()).toBe(true))
        texts[now] = `${now}に待つ間に打った文${++count}`
        type(box('行動の目標'), texts[now])
        await held.release()
        await waitFor(() => expect(box('体重').value).toBe(mineValue()))
        await steady()
      },
      保存を失敗させる: async () => {
        texts[now] = `${now}に失敗の前に打った文${++count}`
        type(box('行動の目標'), texts[now])
        desk.answer(savePut, server500)
        fireEvent.click(saveButton())
        await waitPage('入力は残っています。')
      },
      患者を替える: async () => {
        const from = now
        now = from === 'doc-1' ? 'doc-2' : 'doc-1'
        await openWriting(now === 'doc-1' ? '架空の今回の目標' : '次の患者の目標', now === 'doc-1' ? undefined : haruko2)
        expect(desk.find(from).cells.behavior_goal?.text ?? '').toBe(texts[from]) // 離れる前に保存されている
      },
    }
    await openWriting()
    const names = Object.keys(ops)
    for (const name of [...Array.from({ length: 8 }, () => names[Math.floor(next() * names.length)]!), '打つ', '応答を遅らせて差し込む', '患者を替える', '保存を失敗させる', '患者を替える', '差し込む', '保存する']) {
      steps.push(name)
      const where = `種 ${seed}：${steps.join(' → ')}`
      await ops[name]!()
      passed.add(name)
      const mine = now === 'doc-1' ? { patientId: 'p-1', encounterId: 'e-1' } : { patientId: 'p-2', encounterId: 'e-2' }
      expect(box('行動の目標').value, where).toBe(texts[now])
      for (const w of desk.writes()) expect([w.path.includes('doc-1') ? 'p-1' : 'p-2', w.path.includes('doc-1') ? 'e-1' : 'e-2'], where).toEqual([w.body.patientId, w.body.encounterId])
      expect(screen.getByRole('region', { name: '開いている患者' }).textContent, where).toContain(mine.patientId === 'p-1' ? '架空 春子' : '架空 晴子')
      for (const [id, d] of [['doc-1', '81.7'], ['doc-2', '58.4']] as const) expect(desk.find(id).cells.weight?.value, where).not.toBe(d)
      for (const id of ['doc-1', 'doc-2'] as const) expect(desk.find(id).cells.behavior_goal?.text ?? id, where).toMatch(new RegExp(`^(${id}|$)`))
    }
    expect([...passed].sort()).toEqual([...names].sort())
  }, 90000)
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：文書の下書きに保存できていない入力があるあいだだけ、ブラウザの確かめが出る', () => {
  it('開いただけでは出ない。書いた直後と保存に失敗した後は出て、保存し終えたら出ない。確かめのために保存を送り始めない', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    await expectNoAsk('文書を開いただけ')
    type(box('行動の目標'), '架空の書きかけ')
    await expectAsks('文書を書いた直後（自動の保存の前）')
    expect(desk.of(savePut), '確かめのために保存を送り始めた').toHaveLength(0)
    desk.answer(savePut, server500)
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.of(savePut)).toHaveLength(1))
    await pause()
    await expectAsks('文書の保存に失敗した後')
    expect(box('行動の目標').value).toBe('架空の書きかけ')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('架空の書きかけ'))
    await expectNoAsk('文書を保存した後')
  })

  it('保存の応答を待っている間は出たまま。別の画面で確定されて保存できなくなった入力が残っている間も出る', async () => {
    const desk = start([plan('doc-1')])
    await openWriting()
    type(box('行動の目標'), '架空の書きかけ')
    const slow = desk.hold(savePut)
    fireEvent.click(saveButton())
    await waitFor(() => expect(slow.arrived()).toBe(true))
    await expectAsks('文書の保存を待っている間')
    await slow.release()
    await expectNoAsk('文書を保存した後')

    type(box('行動の目標'), '保存できなかった入力')
    desk.finalizedElsewhere('doc-1')
    fireEvent.click(saveButton())
    await waitPage('この文書は、別の画面で先に確定されています')
    await expectAsks('もう保存できない入力が残っている間')
  })
})
