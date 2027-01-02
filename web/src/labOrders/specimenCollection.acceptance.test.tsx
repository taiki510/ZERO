// #1629（採取の記録。リスクA。REQ-411 の1・3）の画面の受入テスト。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/specimen-collection.md 10.3（段L5）・10.5（窓 SP2）・10.8（SC-V の表）。偽のサーバーと操作は specimenKit.test.tsx。
// 名前の SC-V は、その番号の主張のうち書いた範囲だけを名乗る。大きさ・位置・本物のキーボード（押し続けた Enter）は通し試験で見る。
import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import { clockAt, expectSays, focusKept, openP, screenSays, settle, textOf } from '../records/preinterviewEditKit.test'
import { callsTo, holder, once, problem, reply, type Json } from '../questionnaires/testkit.test'
import {
  collectPath, collectTitle, collected, duePath, find, findPath, foundOrder, mamoru, mixup, numberBox, numbers, openCollect, openStage, order, orderOfP2, pressOn, readerS, sent, serveSpecimens, specimenBox, stage,
  submit, typeNumber, voided, writes, type SpecimenServer, type State,
} from './specimenKit.test'

beforeEach(() => clockAt('2026-12-17T10:42:00'))

const dialogs = () => screen.queryAllByRole('dialog')
const state = (over: Partial<State> = {}): State => ({ collection: null, voids: [], mixups: [], ...over })
const loseOnce = (server: SpecimenServer, path: RegExp) =>
  once(server.kit.server, 'POST', path, (c) => {
    server.respond(c)
    return Promise.reject(new TypeError('offline'))
  })
const unknownText = '採取を記録できたか確かめられませんでした。もう一度［採取を記録する］を押してください。同じ操作として送るので、二重には記録されません。'

describe('REQ-411 段「本日の検査」（SC-V1・SC-V14）', () => {
  it('SC-V1：段に指示の番号が出ず、採った検体・採っていない検体・取消した採取が文字で見分けられる。取消のボタンは採取済みの検体の分だけ', async () => {
    const before = collected('c-0', '2026-12-17T10:10:00')
    serveSpecimens([order({ state: { blood: state({ collection: collected('c-1', '2026-12-17T10:41:00', mamoru), voids: [voided(before, 'unusable', '2026-12-17T10:20:00', '架空の溶血')] }) } })])
    const s = await openStage()
    expect(textOf(s)).not.toMatch(/K\d{7}/)
    expect(textOf(s)).toMatch(/採取済み.*10:41.*架空護/)
    expect(textOf(s)).toMatch(/尿一般.*未採取/)
    // 取消した採取は、いつ誰が採り、どの区分・理由で取消したかまで出る
    for (const text of ['10:10', '検体が使えない', '架空の溶血']) expect(textOf(s)).toContain(text)
    expect(within(s).getAllByRole('button', { name: /採取を取消にする$/ })).toHaveLength(1)
    expect(within(s).getAllByRole('button', { name: /取り違えを記録する$/ })).toHaveLength(1)
  })

  it('10.3：採取を一度も記録していない検体の行に［取り違えを記録する］を出さない。全部採ると「検体採取済み」', async () => {
    const server = serveSpecimens([order()])
    const s = await openStage()
    expect(within(s).queryByRole('button', { name: /取り違えを記録する$/ })).toBeNull()
    expect(textOf(s)).not.toContain('検体採取済み')
    server.of('o-1').state = { blood: state({ collection: collected('c-1', '2026-12-17T10:41:00') }), urine: state({ collection: collected('c-2', '2026-12-17T10:41:00') }) }
    fireEvent.click(within(s).getByRole('button', { name: '読み直す' }))
    await expectSays('検体採取済み', s)
  })

  it('書く権限（specimen.collect）のない職員には、段の4つの操作を出さない（状態は読める）', async () => {
    serveSpecimens([order({ state: { blood: state({ collection: collected('c-1', '2026-12-17T10:41:00') }) } })])
    const s = await openStage('e-1', readerS)
    expect(textOf(s)).toMatch(/採取済み.*10:41/)
    for (const name of [/採取を記録する$/, /検査の紙を印刷する$/, /採取を取消にする$/, /取り違えを記録する$/]) expect(within(s).queryByRole('button', { name })).toBeNull()
  })

  it('指示が0件でも［採取を記録する］を出す。読み込みに失敗したときは出さない（何を採るか分からないまま記録させない）', async () => {
    const server = serveSpecimens([])
    const s = await openStage()
    expect(within(s).getByRole('button', { name: collectTitle })).toBeTruthy()
    once(server.kit.server, 'GET', duePath, () => reply({ title: 'x', status: 500 }, 500))
    fireEvent.click(within(s).getByRole('button', { name: '読み直す' }))
    await expectSays('本日の検査を読み込めませんでした', s)
    expect(within(s).queryByRole('button', { name: collectTitle })).toBeNull()
  })

  const noRecord = (name: string) => `${name}は、採取の記録がありません。採る前に、${name}の結果が届いていないかを［検査結果］で確かめてください。届いていれば、採り直さないでください。`
  const wasVoided = (name: string) => `${name}は、前の採取が取消されています。${name}の結果が届いていても、取消した検体のものかもしれません。採り直すか分からなければ、指示した医師に聞いてください。`
  const wasMixed = (name: string) => `${name}は、検体の取り違えが記録されています。${name}の結果が届いていても、取り違えた検体のものかもしれません。採り直すか分からなければ、指示した医師に聞いてください。`
  const live = (id: string) => state({ collection: collected(id, '2026-12-17T10:10:00') })
  const unusable = (id: string) => state({ voids: [voided(collected(id, '2026-12-17T10:10:00'), 'unusable', '2026-12-17T10:20:00')] })
  const withOther = { blood: ['HbA1c'], urine: ['尿一般'], other: ['架空の培養'] }
  it.each<[string, Parameters<typeof order>[0], string[], number]>([
    ['(1) 血液は採取済み、尿は1度も記録なし', { state: { blood: live('c-1') } }, [noRecord('尿')], 1],
    ['(2) 血液は採取済み、尿を「使えない」で取消した後', { state: { blood: live('c-1'), urine: unusable('c-2') } }, [wasVoided('尿')], 0],
    ['(3) 尿は採取済み、血液は記録を忘れた', { state: { urine: live('c-2') } }, [noRecord('血液')], 1],
    ['(4) 尿は採取済み、結果の付いた血液を「使えない」で取消した後', { state: { blood: unusable('c-1'), urine: live('c-2') } }, [wasVoided('血液')], 0],
    ['(5) その他は採取済み、血液は記録なし、尿は取消した後（文が2つ）', { tests: withOther, state: { urine: unusable('c-2'), other: live('c-3') } }, [noRecord('血液'), wasVoided('尿')], 1],
    ['(6) 血液は、採取を記録していない検体の取り違えだけ。尿は採取済み', { state: { blood: state({ mixups: [mixup(null, '2026-12-17T10:20:00')] }), urine: live('c-2') } }, [wasMixed('血液')], 0],
  ])('SC-V14（文だけ。大きさは通し試験）%s：結果が付いても段に残り「未採取の検体あり」が出て、注意は未採取の検体ごとの文で、採り直しを止めるのは記録のない検体だけ', async (_, over, sentences, stops) => {
    serveSpecimens([order({ result: true, ...over })])
    const text = textOf(await openStage())
    expect(text).toMatch(/結果あり.{0,3}未採取の検体あり/)
    const notice = textOf(Object.assign(document.createElement('p'), { textContent: sentences.join('') }))
    expect(text).toContain(notice)
    expect(text.split('採り直さないでください').length - 1).toBe(stops)
    for (const part of ['採取の記録がありません', '前の採取が取消されています', '検体の取り違えが記録されています']) expect(text.split(part).length, part).toBe(sentences.filter((x) => x.includes(part)).length + 1)
    // 検体の行（未採取）より上に出る
    expect(text.indexOf(notice)).toBeLessThan(text.lastIndexOf('未採取'))
  })
})

describe('REQ-411 の1・3 窓「採取を記録する」（SC-V4・V6・V15・V10）', () => {
  it('SC-V4：番号が自動で入らず、前に打った番号も候補に出さず、番号の例も出さない。検体が1つの指示でも初めから選ばれていない。開き直しても、記録した後も同じ', async () => {
    const server = serveSpecimens([order({ tests: { blood: ['HbA1c'] } })])
    await openStage()
    const check = async () => {
      const dialog = await openCollect()
      expect(numberBox(dialog).value).toBe('')
      expect(numberBox(dialog).getAttribute('autocomplete')).toBe('off')
      await waitFor(() => expect(document.activeElement).toBe(numberBox(dialog)))
      expect(dialog.innerHTML).not.toMatch(/K\d{7}/)
      expect(submit(dialog, collectTitle).disabled).toBe(true)
      return dialog
    }
    let dialog = await check()
    await foundOrder(dialog)
    expect(specimenBox(dialog, '血液').checked).toBe(false)
    expect(submit(dialog, collectTitle).disabled).toBe(true)
    expect(writes(server)).toBe(0)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    await focusKept()
    dialog = await check()
    await foundOrder(dialog)
    expect(specimenBox(dialog, '血液').checked).toBe(false)
    fireEvent.click(specimenBox(dialog, '血液'))
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays('血液の採取を記録しました（10:42）。')
    await settle()
    await new Promise((r) => setTimeout(r, 1100)) // 窓が閉じてすぐの続けての押しは受けない（UI-5-6）ので、間をあけてから開く
    dialog = await check()
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
  })

  it('REQ-411 の1：ラベルの番号を打ち、採った検体だけを選んで記録すると、選んだ検体だけが送られ、段に職員と時刻が残る。採っていない検体は「未採取」のまま', async () => {
    const server = serveSpecimens([order()])
    const s = await openStage()
    const dialog = await openCollect()
    // 対象の患者と、名乗ってもらう文
    for (const text of ['0000101', '架空　春子', '1958/03/14', '患者さんに名乗ってもらい、管に貼ったラベルの氏名・生年月日と照らしてください。']) await expectSays(text, dialog)
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    await expectSays('記録する採取：血液', dialog)
    await expectSays('尿は記録しません', dialog)
    const reads = callsTo(server.kit.server, 'GET', duePath).length
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays('血液の採取を記録しました（10:42）。尿はまだ採っていません。')
    expect(sent(server, collectPath).map((c) => [c.path, c.body])).toEqual([[
      '/api/lab-orders/o-1/collections',
      expect.objectContaining({ patientId: 'p-1', encounterId: 'e-1', expectedVersionId: 'ov-1', orderNumber: numbers.o1, specimens: ['blood'], requestId: expect.any(String) as unknown }),
    ]])
    await waitFor(() => expect(callsTo(server.kit.server, 'GET', duePath).length).toBe(reads + 1))
    await waitFor(() => expect(textOf(s)).toMatch(/採取済み.*10:42.*架空看子/))
    expect(textOf(s)).toMatch(/尿一般.*未採取/)
    expect(dialogs()).toHaveLength(0)
    await focusKept()
  })

  const wrongPatient =
    'この番号は、架空 春子さんの指示ではありません。採取は記録していません。画面で開いている患者が違うか、管のラベルが違います。患者さんに名乗ってもらい、画面の患者とラベルの両方と照らしてください。確かめられるまで、ラベルを貼り替えず、検査に出さないでください。'
  it('SC-V6・SC-V15：別の患者のラベルの番号で止まり、採取の要求を1つも送らず、ラベルが誤りだと決めつけない文を出す。誰の番号かは出さない。見つかった後に入れ直した場合も止まる', async () => {
    const server = serveSpecimens([order(), orderOfP2()])
    await openStage()
    const dialog = await openCollect()
    typeNumber(dialog, numbers.o2)
    find(dialog)
    await expectSays(wrongPatient, dialog)
    expect(textOf(dialog)).not.toContain('架空栄子')
    expect(numberBox(dialog).value).toBe(numbers.o2)
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    expect(submit(dialog, collectTitle).disabled).toBe(true)
    await focusKept()
    expect(sent(server, findPath)).toHaveLength(1)
    // 正しいラベルで見つけて検体を選んだ後に、別の患者のラベルに打ち直す
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    fireEvent.click(within(dialog).getByRole('button', { name: '番号を入れ直す' }))
    await waitFor(() => expect(numberBox(dialog).value).toBe(''))
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    await waitFor(() => expect(document.activeElement).toBe(numberBox(dialog)))
    typeNumber(dialog, numbers.o2)
    find(dialog)
    await expectSays(wrongPatient, dialog)
    expect(submit(dialog, collectTitle).disabled).toBe(true)
    fireEvent.click(submit(dialog, collectTitle))
    await settle()
    expect(writes(server)).toBe(0)
  })

  it.each([
    ['打ち間違い', numbers.mistyped, '番号に打ち間違いがあります。ラベルを見て、Kから入れ直してください。'],
    ['ない番号', numbers.unissued, 'この番号の検査の指示はありません。ラベルを見て、入れ直してください。'],
  ])('10.5：%sなら、何も記録させず、打った番号を残して入れ直しを頼む', async (_, number, text) => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    typeNumber(dialog, number)
    find(dialog)
    await expectSays(text, dialog)
    expect(numberBox(dialog).value).toBe(number)
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    expect(writes(server)).toBe(0)
    await focusKept()
  })

  it.each<[string, Json]>([
    ['別の患者', { encounterId: 'e-1', patientId: 'p-2' }],
    ['同じ患者の別の受付', { encounterId: 'e-3', patientId: 'p-1' }],
  ])('UI-3-7：番号で探した答えが%sのものなら使わず、検体を選ばせない', async (_, wrong) => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    once(server.kit.server, 'POST', findPath, (c) => {
      const right = server.respond(c)!
      return right.json().then((body) => reply({ ...(body as Json), ...wrong }))
    })
    typeNumber(dialog, numbers.o1)
    find(dialog)
    await waitFor(() => expect(sent(server, findPath)).toHaveLength(1))
    await settle()
    expect(screenSays('この患者の指示です')).toBe(false)
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    expect(submit(dialog, collectTitle).disabled).toBe(true)
  })

  it('10.5 の2：「本日の検査」に出ていない同じ患者の指示なら、指示の日とラベルの採取日を確かめるよう知らせる', async () => {
    const server = serveSpecimens([order(), order({ labOrderId: 'o-4', versionId: 'ov-4', encounterId: 'e-9', orderedOn: '2026-11-14', orderNumber: numbers.o3 })])
    await openStage()
    const dialog = await openCollect()
    await foundOrder(dialog, numbers.o3)
    await expectSays('「本日の検査」に出ていない指示です。指示の日と検査と、ラベルの採取日が今日かを確かめてください。前の日に刷ったラベルなら、使わずに捨ててください。分からなければ、指示した医師に聞いてください。', dialog)
    expect(textOf(dialog)).toContain('2026/11/14')
    expect(writes(server)).toBe(0)
  })

  it('SC-9（画面の文）：ほかの職員が先に採取を記録していたら、何も記録していないと書き、探し直してチェックを全部外す', async () => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    fireEvent.click(specimenBox(dialog, '尿'))
    server.of('o-1').state.blood = state({ collection: collected('c-9', '2026-12-17T10:41:00', mamoru) })
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays('血液は、架空 護が 10:41 に採取を記録しています。今の操作では、尿も含めて何も記録していません。採った検体を選び直してください。', dialog)
    expect(server.of('o-1').state.urine?.collection ?? null).toBeNull()
    expect(sent(server, findPath)).toHaveLength(2)
    expect(within(dialog).queryByRole('checkbox', { name: /血液/ })).toBeNull()
    expect(specimenBox(dialog, '尿').checked).toBe(false)
  })

  it.each([
    ['lab-order-not-current', 'この検査の指示は取消されています。採取は記録していません。もう採ったときは、指示した医師に伝えてください。'],
    ['lab-order-number-mismatch', '採取は記録していません。番号と指示が合わないか、指示が変わっています。番号を入れ直してください。'],
    ['lab-order-version-conflict', '採取は記録していません。番号と指示が合わないか、指示が変わっています。番号を入れ直してください。'],
    ['encounter-not-today', 'この受付は今日の受付ではないため、採取を記録できません。'],
    ['encounter-cancelled', 'この受付は取り消されています。受付一覧を読み直してください。'],
  ])('10.5：記録が 409 %s で断られたときの文。完了の知らせを出さない', async (type, text) => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    once(server.kit.server, 'POST', collectPath, () => problem(409, type))
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays(text, dialog)
    expect(screenSays('採取を記録しました')).toBe(false)
    await focusKept()
  })

  /** 血液を選んで送り、応答が届かないところまで。 */
  const lost = async (processed: boolean) => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    if (processed) loseOnce(server, collectPath)
    else once(server.kit.server, 'POST', collectPath, () => Promise.reject(new TypeError('offline')))
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays(unknownText, dialog)
    expect(textOf(dialog)).not.toMatch(/記録していません|記録しました/)
    return { server, dialog }
  }
  it.each([true, false])('SC-V10：採取の応答が届かないとき、分からないと書き、同じ requestId と同じ本文で送り直すと1回だけ記録される（最初の要求が届いていた：%s）', async (processed) => {
    const { server, dialog } = await lost(processed)
    expect(numberBox(dialog).readOnly || numberBox(dialog).disabled).toBe(true)
    expect(specimenBox(dialog, '尿').disabled).toBe(true)
    await new Promise((r) => setTimeout(r, 1100))
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays('血液の採取を記録しました')
    const [first, second] = sent(server, collectPath)
    expect(second!.body).toEqual(first!.body)
    expect(server.of('o-1').state.blood).toMatchObject({ collection: { encounterId: 'e-1' }, voids: [] })
  })

  it.each<[string, () => Response]>([
    ['403', () => reply({ title: 'x', status: 403 }, 403)],
    ['404', () => problem(404, 'not-found')],
    ['符号のない 400', () => reply({ title: 'x', status: 400 }, 400)],
    ['503', () => reply({ title: 'x', status: 503 }, 503)],
  ])('SC-V10：結果が分からない後の送り直しが %s でも、「記録していません」とも「記録しました」とも言わない', async (_, answer) => {
    const { server, dialog } = await lost(true)
    await new Promise((r) => setTimeout(r, 1100))
    once(server.kit.server, 'POST', collectPath, answer)
    fireEvent.click(submit(dialog, collectTitle))
    await waitFor(() => expect(sent(server, collectPath)).toHaveLength(2))
    await settle()
    expect(screenSays('記録していません')).toBe(false)
    expect(screenSays('採取を記録しました')).toBe(false)
  })

  it('SC-V10：結果が分からない後の送り直しが「既に採取済み」なら、誰がいつ記録したかの事実だけを書く', async () => {
    const { server, dialog } = await lost(false)
    server.of('o-1').state.blood = state({ collection: collected('c-9', '2026-12-17T10:41:00', mamoru) })
    await new Promise((r) => setTimeout(r, 1100))
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays('この患者の血液は、架空 護が 10:41 に採取を記録しています。')
    expect(screenSays('何も記録していません')).toBe(false)
  })

  it('SC-V10：分からないまま［やめる］で閉じると、段を読み直し、検体の状態を見るよう知らせを残す', async () => {
    const { server, dialog } = await lost(true)
    const reads = callsTo(server.kit.server, 'GET', duePath).length
    await new Promise((r) => setTimeout(r, 1100))
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await expectSays('採取を記録できたか確かめられませんでした。下の検体の状態を見てください。「未採取」のままなら、もう一度記録してください。')
    await waitFor(() => expect(callsTo(server.kit.server, 'GET', duePath).length).toBeGreaterThan(reads))
    await waitFor(() => expect(textOf(stage())).toMatch(/採取済み.*10:42/))
    await focusKept()
  })
})

describe('REQ-411 遅れて届く応答・2度押し（SC-V5・UI-6-12）', () => {
  it('10.5 の5：記録の後の段の読み直しに失敗したら、記録した知らせを残し、前の「未採取」を出さない（二重に採らせない）', async () => {
    const server = serveSpecimens([order({ tests: { blood: ['HbA1c'] } })])
    await openStage()
    const dialog = await openCollect()
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    once(server.kit.server, 'GET', duePath, () => reply({ title: 'x', status: 500 }, 500))
    fireEvent.click(submit(dialog, collectTitle))
    await expectSays('血液の採取を記録しました（10:42）。')
    await expectSays('本日の検査を読み込めませんでした')
    expect(textOf(stage())).not.toContain('未採取')
    expect(screenSays('血液の採取を記録しました')).toBe(true)
  })

  it('SC-V5（応答の前・窓が閉じた直後・段の読み直しを待つ間。間を置いた1回の押しの形）：［採取を記録する］を続けて押しても、採取は1回で、下の［予診を記録する］も押されない。1秒あければ受ける', async () => {
    const server = serveSpecimens([order({ tests: { blood: ['HbA1c'] } })])
    await openStage()
    const form = screen.getByRole('form', { name: '予診を記録する' })
    fireEvent.change(within(form).getByLabelText(/^脈拍/), { target: { value: '72' } })
    const held = holder()
    once(server.kit.server, 'POST', collectPath, held.hold)
    const dialog = await openCollect()
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    const button = submit(dialog, collectTitle)
    fireEvent.click(button, { detail: 1 })
    fireEvent.click(button, { detail: 1 })
    fireEvent.click(button, { detail: 2 })
    await settle()
    expect(sent(server, collectPath)).toHaveLength(1)
    const due = holder()
    once(server.kit.server, 'GET', duePath, due.hold)
    await held.deliver(0, (c) => server.respond(c)!)
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    const record = () => screen.getAllByRole('button', { name: '予診を記録する' }).at(-1)!
    const collectAgain = within(stage()).queryByRole('button', { name: collectTitle })
    if (collectAgain !== null) fireEvent.click(collectAgain, { detail: 1 })
    fireEvent.click(record(), { detail: 1 })
    await settle()
    expect(dialogs()).toHaveLength(0)
    const preinterviews = () => callsTo(server.kit.server, 'POST', /\/preinterviews$/)
    expect(preinterviews()).toHaveLength(0)
    await due.deliver(0, (c) => server.respond(c)!)
    await act(() => new Promise((r) => setTimeout(r, 1100)))
    fireEvent.click(record(), { detail: 1 })
    await waitFor(() => expect(preinterviews()).toHaveLength(1))
    expect(sent(server, collectPath)).toHaveLength(1)
  })

  it('SC-V5：［指示を確かめる］の2回目が応答の後に届いても、記録されず、検体も選ばれない', async () => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    typeNumber(dialog, numbers.o1)
    find(dialog)
    find(dialog)
    await waitFor(() => expect(textOf(dialog)).toContain('この患者の指示です'))
    await settle()
    expect(writes(server)).toBe(0)
    expect(specimenBox(dialog, '血液').checked).toBe(false)
    expect(specimenBox(dialog, '尿').checked).toBe(false)
  })

  it.each(['番号を探す答え', '採取を記録した答え'])('患者の識別（臨床安全 R5）：%sを待つ間に窓を閉じて別の患者を開くと、後から届いた答えを別の患者の画面に出さない', async (which) => {
    const server = serveSpecimens([order(), orderOfP2()])
    await openStage()
    const held = holder()
    const dialog = await openCollect()
    if (which === '番号を探す答え') {
      once(server.kit.server, 'POST', findPath, held.hold)
      typeNumber(dialog, numbers.o1)
      find(dialog)
    } else {
      await foundOrder(dialog)
      fireEvent.click(specimenBox(dialog, '血液'))
      once(server.kit.server, 'POST', collectPath, held.hold)
      fireEvent.click(submit(dialog, collectTitle))
    }
    await waitFor(() => expect(held.pending).toHaveLength(1))
    // 送っている間は閉じられない作りなら、応答を止めたまま移れない。そのときは、移れないこと自体が守りになる
    const quit = within(dialog).queryByRole<HTMLButtonElement>('button', { name: 'やめる' })
    if (quit !== null && !quit.disabled) fireEvent.click(quit)
    await settle()
    if (dialogs().length > 0) {
      await held.deliver(0, (c) => server.respond(c)!)
      expect(screen.getByRole('heading', { name: /^予診\s*対象：患者ID 0000101/ })).toBeTruthy()
      return
    }
    await act(() => new Promise((r) => setTimeout(r, 1100)))
    await openP('e-2')
    await waitFor(() => expect(textOf(stage())).toMatch(/時点/))
    const reads = callsTo(server.kit.server, 'GET', duePath).length
    await held.deliver(0, (c) => server.respond(c)!)
    await settle()
    expect(screenSays('この患者の指示です')).toBe(false)
    expect(screenSays('採取を記録しました')).toBe(false)
    expect(textOf(stage())).not.toContain('採取済み')
    expect(callsTo(server.kit.server, 'GET', duePath)).toHaveLength(reads)
  })

  it('UI-6-12：ロックなどで画面が消えた後に届いた応答では、続きの読み直しも何も送らない', async () => {
    const server = serveSpecimens([order()])
    await openStage()
    const dialog = await openCollect()
    await foundOrder(dialog)
    fireEvent.click(specimenBox(dialog, '血液'))
    const held = holder()
    once(server.kit.server, 'POST', collectPath, held.hold)
    fireEvent.click(submit(dialog, collectTitle))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const before = server.kit.server.calls.length
    await held.deliver(0, (c) => server.respond(c)!)
    await settle()
    expect(server.kit.server.calls.slice(before)).toEqual([])
  })

  it('10.3：予診の欄に書きかけがあっても窓を開け、閉じても書きかけが残る', async () => {
    serveSpecimens([order()])
    await openStage()
    const pulse = () => within(screen.getByRole('form', { name: '予診を記録する' })).getByLabelText<HTMLInputElement>(/^脈拍/)
    fireEvent.change(pulse(), { target: { value: '72' } })
    const dialog = await openCollect()
    pressOn(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    expect(pulse().value).toBe('72')
  })
})
