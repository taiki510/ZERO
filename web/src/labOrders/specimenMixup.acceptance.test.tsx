// #1629（採取の取消・検体の取り違えの記録。リスクA。REQ-411）の画面の受入テスト。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/specimen-collection.md 10.3・10.6・10.8（SC-V5・V9・V10・V11）。偽のサーバーと操作は specimenKit.test.tsx。
// いちばん守りたいこと：職員が押した行の採取だけに取り違えが付くこと（送る collectionId）、正しい採り直しを取消さないこと、まだ済んでいない検査を「済んだ」と読ませないこと。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import { callsTo, chooseReason, clockAt, expectSays, focusKept, openH, screenSays, settle, textOf } from '../records/preinterviewEditKit.test'
import { holder, once, problem, reply } from '../questionnaires/testkit.test'
import {
  buttonNear, causeRadio, causes, collected, duePath, historyRow, mamoru, mixup, mixupPath, mixupTitle, oldOrder, openStage, order, pressOn, reasonBox, sent, serveSpecimens, stage, submit, voidPath, voidTitle,
  voided, writeReason, writes, type Order, type SpecimenServer, type State,
} from './specimenKit.test'

beforeEach(() => clockAt('2026-12-17T11:10:00'))

const state = (over: Partial<State> = {}): State => ({ collection: null, voids: [], mixups: [], ...over })
const record = '取り違えを記録する'
const dialogs = () => screen.queryAllByRole('dialog')
/** 続けての押しを受けない間（UI-5-6）をあける。 */
const pause = () => act(() => new Promise((r) => setTimeout(r, 1100)))
const open = async (root: HTMLElement, action: string, title: string, ...texts: string[]): Promise<HTMLElement> => {
  pressOn(buttonNear(root, action, ...texts))
  return screen.findByRole('dialog', { name: title })
}
/** 過去の記録を開き、指示の行を返す。 */
const openHistory = async (labOrderId: string): Promise<HTMLElement> => {
  await openStage()
  await openH()
  await waitFor(() => historyRow(labOrderId))
  return historyRow(labOrderId)
}
const first = () => collected('c-1', '2026-12-17T10:42:00')
const second = () => collected('c-2', '2026-12-17T11:05:00', mamoru)
const bothPatients = 'もう一方の患者の検体も確かめてください。入れ替わっているなら、その患者の画面でも取り違えを記録します。'
const notDone = 'この患者さんの検査は、まだ済んでいません。'
const unmatched = 'この指示に届く結果は、採り直した分も「照合できなかった結果」に入ります。検査に出していたら、検査会社に連絡してください。'

describe('REQ-411 窓「採取を取消にする」（SP3。今日の採取）', () => {
  it('区分が初めから選ばれていない。区分と理由がそろうまで送れず、別の患者の検体なら、押した行の採取の ID を取り違えの口に送る。医師に伝える文・もう一方の患者・検査会社の文が、窓と完了の後に出る', async () => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: first() }) } })])
    const s = await openStage()
    const dialog = await open(s, voidTitle, voidTitle, '血液')
    for (const text of ['次の採取の記録を取消にします。元に戻せません。', '10:42', '架空 看子', 'この検体は「未採取」に戻ります。', '相手の患者の氏名・患者IDは書かないでください。']) await expectSays(text, dialog)
    for (const radio of within(dialog).getAllByRole<HTMLInputElement>('radio')) expect(radio.checked).toBe(false)
    writeReason(dialog, '架空の理由')
    expect(submit(dialog, voidTitle).disabled).toBe(true)
    fireEvent.click(causeRadio(dialog, causes.mixup))
    for (const text of [bothPatients, `${notDone}今日のうちに採り直さないときは、指示した医師に伝えてください。`, unmatched]) await expectSays(text, dialog)
    writeReason(dialog, '　')
    expect(submit(dialog, voidTitle).disabled).toBe(true)
    writeReason(dialog, '隣の席の患者のラベルを貼った')
    fireEvent.click(submit(dialog, voidTitle))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    expect(sent(server, voidPath)).toHaveLength(0)
    expect(sent(server, mixupPath).map((c) => [c.path, c.body])).toEqual([[
      '/api/lab-orders/o-1/specimen-mixups',
      expect.objectContaining({ patientId: 'p-1', encounterId: 'e-1', specimen: 'blood', collectionId: 'c-1', reason: '隣の席の患者のラベルを貼った' }),
    ]])
    for (const text of [bothPatients, notDone, unmatched]) await expectSays(text)
    await waitFor(() => expect(textOf(stage())).toMatch(/未採取/))
    expect(textOf(stage())).toContain('取り違えの記録あり')
    await focusKept()
  })

  it.each([
    ['記録の誤り', causes.error, 'record_error'],
    ['検体が使えない', causes.unusable, 'unusable'],
  ] as const)('SC-7：区分「%s」は取消の口に送り、取り違えは記録しない。「取り違え」の文も出さない', async (_, cause, code) => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: first() }) } })])
    const dialog = await open(await openStage(), voidTitle, voidTitle, '血液')
    fireEvent.click(causeRadio(dialog, cause))
    await expectSays('今日のうちに採り直さないときは、指示した医師に伝えてください。', dialog)
    expect(textOf(dialog)).not.toContain('もう一方の患者')
    writeReason(dialog, '架空の理由')
    fireEvent.click(submit(dialog, voidTitle))
    await expectSays('血液の採取の記録を取消しました（11:10）。')
    expect(sent(server, mixupPath)).toHaveLength(0)
    expect(sent(server, voidPath).map((c) => [c.path, c.body])).toEqual([['/api/lab-specimen-collections/c-1/void', expect.objectContaining({ patientId: 'p-1', encounterId: 'e-1', cause: code, reason: '架空の理由' })]])
    await focusKept()
  })

  it('SC-V5：取消のボタンを続けて押しても、要求は1回。行が替わった後の2回目が、ほかの操作を開かない', async () => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: first() }), urine: state({ collection: collected('c-5', '2026-12-17T10:42:00') }) } })])
    const dialog = await open(await openStage(), voidTitle, voidTitle, '血液')
    fireEvent.click(causeRadio(dialog, causes.unusable))
    writeReason(dialog, '架空の理由')
    const held = holder()
    once(server.kit.server, 'POST', voidPath, held.hold)
    fireEvent.click(submit(dialog, voidTitle), { detail: 1 })
    fireEvent.click(submit(dialog, voidTitle), { detail: 1 })
    await settle()
    expect(writes(server)).toBe(1)
    await held.deliver(0, (c) => server.respond(c)!)
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    for (const b of within(stage()).getAllByRole('button', { name: /採取を取消にする$|取り違えを記録する$/ })) fireEvent.click(b, { detail: 1 })
    await settle()
    expect(dialogs()).toHaveLength(0)
    expect(writes(server)).toBe(1)
  })

  it('10.6：取り違えた検体の結果が結び付いているとき（409）、まだ記録していないと書き、区分を変えて進めないよう止め、報告の数だけ開くボタンを出す。区分と理由は残す', async () => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: first() }) }, reportIds: ['rep-1', 'rep-2'] })])
    const dialog = await open(await openStage(), voidTitle, voidTitle, '血液')
    fireEvent.click(causeRadio(dialog, causes.mixup))
    writeReason(dialog, '架空の理由')
    fireEvent.click(submit(dialog, voidTitle))
    await expectSays(
      '血液（10:42 に採取）の取り違えは、まだ記録していません。この指示か、この指示の番号で届いた検査結果が、この患者さんに結び付いています。先に報告を開いて結び付けを取り消し、もう一度記録してください。ほかの検体の正しい結果なら、記録した後に結び付け直します。区分を変えて進めないでください（取り違えた結果が残ります）。',
      dialog,
    )
    await expectSays('理由は入れ直しになります。', dialog)
    expect(textOf(dialog)).not.toContain('もう一方の患者')
    expect(causeRadio(dialog, causes.mixup).checked).toBe(true)
    expect(reasonBox(dialog).value).toBe('架空の理由')
    await focusKept()
    expect(server.of('o-1').state.blood).toMatchObject({ collection: { collectionId: 'c-1' }, voids: [], mixups: [] })
    expect(within(dialog).getByRole('button', { name: '報告を開く（2）' })).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('button', { name: '報告を開く（1）' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: voidTitle })).toBeNull())
    await waitFor(() => expect(server.kit.server.calls.some((c) => c.method === 'GET' && c.path.includes('rep-1'))).toBe(true))
    expect(server.kit.server.calls.some((c) => c.path.includes('rep-2'))).toBe(false)
  })

  it.each([true, false])('SC-V10：取り違えの応答が届かないとき「記録していません」と言わず、同じ requestId・同じ本文の送り直しで1回だけ記録される（最初の要求が届いていた：%s）', async (processed) => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: first() }) } })])
    const dialog = await open(await openStage(), voidTitle, voidTitle, '血液')
    fireEvent.click(causeRadio(dialog, causes.mixup))
    writeReason(dialog, '架空の理由')
    once(server.kit.server, 'POST', mixupPath, (c) => {
      if (processed) server.respond(c)
      return Promise.reject(new TypeError('offline'))
    })
    fireEvent.click(submit(dialog, voidTitle))
    await expectSays('記録できたか確かめられませんでした。もう一度［採取を取消にする］を押してください。同じ操作として送るので、二重には記録されません。', dialog)
    expect(textOf(dialog)).not.toMatch(/記録していません|記録しました/)
    expect(reasonBox(dialog).readOnly || reasonBox(dialog).disabled).toBe(true)
    await pause()
    fireEvent.click(submit(dialog, voidTitle))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    const [a, b] = sent(server, mixupPath)
    expect(b!.body).toEqual(a!.body)
    expect(server.of('o-1').state.blood!.mixups).toHaveLength(1)
  })

  it('開く理由が要る患者（403 access-reason-required）：理由を選ぶと、区分と理由を残したまま、同じ requestId に開く理由を付けて送り直す', async () => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: first() }) } })])
    const dialog = await open(await openStage(), voidTitle, voidTitle, '血液')
    fireEvent.click(causeRadio(dialog, causes.mixup))
    writeReason(dialog, '架空の理由')
    once(server.kit.server, 'POST', mixupPath, () => problem(403, 'access-reason-required'))
    fireEvent.click(submit(dialog, voidTitle))
    await chooseReason()
    await waitFor(() => expect(sent(server, mixupPath).length).toBeGreaterThan(0))
    await settle()
    if (sent(server, mixupPath).length === 1) {
      // 開く理由を選んだ後に、もう一度押す作り
      const again = await screen.findByRole('dialog', { name: voidTitle })
      expect(reasonBox(again).value).toBe('架空の理由')
      expect(causeRadio(again, causes.mixup).checked).toBe(true)
      await pause()
      fireEvent.click(submit(again, voidTitle))
    }
    await waitFor(() => expect(sent(server, mixupPath)).toHaveLength(2))
    const [a, b] = sent(server, mixupPath)
    expect(b!.body.requestId).toBe(a!.body.requestId)
    expect(b!.body).toMatchObject({ collectionId: 'c-1', reason: '架空の理由' })
    expect(b!.body.accessReason).toBeTruthy()
    await waitFor(() => expect(server.of('o-1').state.blood!.mixups).toHaveLength(1))
  })
})

describe('REQ-411 窓「検体の取り違えを記録する」（SP4。どの採取のことかを、押した行で決める。SC-V11）', () => {
  /** 1回目（10:42）を「使えない」で取消し、2回目（11:05）を採り直した指示。 */
  const recollected = (over: Partial<Order> = {}) => order({ state: { blood: state({ collection: second(), voids: [voided(first(), 'unusable', '2026-12-17T10:50:00', '架空の溶血')] }) }, ...over })

  it('「使えない」で取消して採り直した後に、1回目の行から記録すると、1回目の採取の ID を送り、採り直した採取は「採取済み」のまま残る。窓と完了の文が「まだ済んでいません」と言わない', async () => {
    const server = serveSpecimens([recollected()])
    const s = await openStage()
    const dialog = await open(s, record, mixupTitle, '10:42')
    await expectSays('取り違えた検体：血液　2026/12/17 10:42 に採取 架空 看子（取消：検体が使えない）', dialog)
    for (const text of [bothPatients, '11:05 の採取（架空 護）は、採取済みのまま残ります。', unmatched]) await expectSays(text, dialog)
    expect(textOf(dialog)).not.toContain('まだ済んでいません')
    expect(submit(dialog, record).disabled).toBe(true)
    await waitFor(() => expect(document.activeElement).toBe(reasonBox(dialog)))
    writeReason(dialog, '架空の理由')
    fireEvent.click(submit(dialog, record))
    await expectSays('血液（10:42 に採取）の取り違えを記録しました（11:10）。')
    expect(screenSays('まだ済んでいません')).toBe(false)
    expect(sent(server, mixupPath).map((c) => c.body)).toEqual([expect.objectContaining({ patientId: 'p-1', encounterId: 'e-1', specimen: 'blood', collectionId: 'c-1' })])
    expect(server.of('o-1').state.blood).toMatchObject({ collection: { collectionId: 'c-2' } })
    await waitFor(() => expect(textOf(stage())).toContain('取り違えの記録あり'))
    expect(textOf(stage())).toMatch(/採取済み.*11:05.*架空護/)
    await focusKept()
  })

  it('1回目の取り違え → 採り直し → 2回目も取消した後：2回目の行にだけボタンがあり、2回目の採取の ID を送る', async () => {
    const server = serveSpecimens([
      order({
        state: {
          blood: state({
            voids: [voided(first(), 'patient_mixup', '2026-12-17T10:50:00'), voided(second(), 'unusable', '2026-12-17T11:07:00')],
            mixups: [mixup('c-1', '2026-12-17T10:50:00')],
          }),
        },
      }),
    ])
    const s = await openStage()
    expect(within(s).getAllByRole('button', { name: /取り違えを記録する$/ })).toHaveLength(1)
    const dialog = await open(s, record, mixupTitle, '11:05')
    await expectSays('11:05 に採取 架空 護', dialog)
    await expectSays(notDone, dialog)
    writeReason(dialog, '架空の理由')
    fireEvent.click(submit(dialog, record))
    await expectSays('血液（11:05 に採取）の取り違えを記録しました（11:10）。')
    expect(sent(server, mixupPath).map((c) => c.body.collectionId)).toEqual(['c-2'])
  })

  it('記録を忘れた検体の後に採り直して記録していたとき：採り直した行の取消の窓から切り替えると、採取の記録なし（null）として送り、採り直した採取を取消さない。理由は持ち越さない', async () => {
    const server = serveSpecimens([order({ state: { blood: state({ collection: second() }) } })])
    const s = await openStage()
    const voiding = await open(s, voidTitle, voidTitle, '血液')
    writeReason(voiding, '捨てる理由')
    fireEvent.click(causeRadio(voiding, causes.mixup))
    await expectSays('別の患者のものだったのが、記録を忘れた別の検体なら', voiding)
    pressOn(submit(voiding, '記録していない検体の方を記録する'))
    const dialog = await screen.findByRole('dialog', { name: mixupTitle })
    expect(screen.queryByRole('dialog', { name: voidTitle })).toBeNull()
    await expectSays('取り違えた検体：血液　採取を記録していない検体', dialog)
    await expectSays('11:05 の採取（架空 護）は、採取済みのまま残ります。', dialog)
    expect(textOf(dialog)).not.toContain('まだ済んでいません')
    expect(reasonBox(dialog).value).toBe('')
    writeReason(dialog, '架空の理由')
    await pause()
    fireEvent.click(submit(dialog, record))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    expect(sent(server, voidPath)).toHaveLength(0)
    expect(sent(server, mixupPath).map((c) => c.body)).toEqual([expect.objectContaining({ specimen: 'blood', collectionId: null, latestCollectionId: 'c-2' })])
    expect(server.of('o-1').state.blood).toMatchObject({ collection: { collectionId: 'c-2' }, voids: [], mixups: [{ collectionId: null }] })
    await expectSays('採取を記録していない検体', stage())
    expect(textOf(stage())).toMatch(/採取済み.*11:05/)
  })

  it('SC-V5：［取り違えを記録する］を続けて押しても要求は1回。窓が閉じた直後の2回目が、同じ場所に来た別の採取の行の窓を開かない', async () => {
    const server = serveSpecimens([
      order({ state: { blood: state({ voids: [voided(first(), 'unusable', '2026-12-17T10:50:00'), voided(second(), 'unusable', '2026-12-17T11:07:00')] }) } }),
    ])
    const dialog = await open(await openStage(), record, mixupTitle, '10:42')
    writeReason(dialog, '架空の理由')
    const held = holder()
    once(server.kit.server, 'POST', mixupPath, held.hold)
    fireEvent.click(submit(dialog, record), { detail: 1 })
    fireEvent.click(submit(dialog, record), { detail: 1 })
    await settle()
    expect(writes(server)).toBe(1)
    await held.deliver(0, (c) => server.respond(c)!)
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    for (const b of within(stage()).getAllByRole('button', { name: /取り違えを記録する$/ })) fireEvent.click(b, { detail: 1 })
    await settle()
    expect(dialogs()).toHaveLength(0)
    expect(sent(server, mixupPath).map((c) => c.body.collectionId)).toEqual(['c-1'])
  })

  it('10.6：窓を開いている間に別の職員が採り直していたら、完了の文は読み直した状態で選び直し、「まだ済んでいません」と言わない', async () => {
    const server = serveSpecimens([order({ state: { blood: state({ voids: [voided(first(), 'unusable', '2026-12-17T10:50:00')] }) } })])
    const dialog = await open(await openStage(), record, mixupTitle, '10:42')
    await expectSays(notDone, dialog)
    writeReason(dialog, '架空の理由')
    server.of('o-1').state.blood!.collection = second()
    fireEvent.click(submit(dialog, record))
    await expectSays('血液（10:42 に採取）の取り違えを記録しました（11:10）。')
    await expectSays('11:05 の採取（架空 護）は、採取済みのまま残ります。')
    await waitFor(() => expect(screenSays('まだ済んでいません')).toBe(false))
  })
})

describe('REQ-411 過去の記録からの取消と取り違えの記録（SC-V11。翌日以後に気づいたとき）', () => {
  const oldFirst = () => collected('c-1', '2026-11-14T10:42:00', undefined, 'e-9')
  const doctorOrders = '指示した医師に、採り直しの新しい指示が要ることを伝えてください。'

  it('行に、指示の番号・検体ごとの状態が出る。採取を記録していない検体は「未採取」でなく「採取の記録なし」。採取の記録と印刷の操作は置かない', async () => {
    serveSpecimens([oldOrder({ state: { blood: state({ collection: oldFirst() }) } })])
    const row = await openHistory('o-3')
    await expectSays('K0000037', row)
    expect(textOf(row)).toMatch(/採取済み.*10:42.*架空看子/)
    expect(textOf(row)).toContain('採取の記録なし')
    expect(textOf(row)).not.toContain('未採取')
    for (const name of [/採取を記録する$/, /検査の紙を印刷する$/]) expect(within(row).queryByRole('button', { name })).toBeNull()
    expect(within(row).getAllByRole('button', { name: /採取を取消にする$/ })).toHaveLength(1)
    expect(within(row).getAllByRole('button', { name: /取り違えを記録する$/ })).toHaveLength(1)
  })

  it('前の日の採取済みの行から取り違えを記録できる。この指示では採り直せず、医師の新しい指示が要ると書き、採取した受付と押した採取の ID を送る。本日の段は読み直さない', async () => {
    const server = serveSpecimens([oldOrder({ state: { blood: state({ collection: oldFirst() }) } })])
    const row = await openHistory('o-3')
    const dialog = await open(row, voidTitle, voidTitle, '血液')
    await expectSays('この指示では、もう採り直せません。採り直すには、医師の新しい指示が要ります。', dialog)
    expect(textOf(dialog)).not.toContain('「未採取」に戻ります')
    expect(textOf(dialog)).toContain('2026/11/14')
    fireEvent.click(causeRadio(dialog, causes.mixup))
    await expectSays(`${notDone}${doctorOrders}`, dialog)
    expect(textOf(dialog)).not.toContain('今日のうちに採り直さない')
    writeReason(dialog, '架空の理由')
    const dues = callsTo(server.kit.server, 'GET', duePath).length
    fireEvent.click(submit(dialog, voidTitle))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    await expectSays(doctorOrders)
    expect(sent(server, mixupPath).map((c) => [c.path, c.body])).toEqual([['/api/lab-orders/o-3/specimen-mixups', expect.objectContaining({ patientId: 'p-1', encounterId: 'e-9', specimen: 'blood', collectionId: 'c-1' })]])
    await waitFor(() => expect(textOf(historyRow('o-3'))).toContain('取り違えの記録あり'))
    expect(callsTo(server.kit.server, 'GET', duePath)).toHaveLength(dues)
    await focusKept()
  })

  it.each(['前の日の指示', '今日の受付の指示'])('採取の記録なしの行（%s）から取り違えを記録できる。採取の ID は null で送る。その後、その行のボタンは印に替わる', async (which) => {
    const today = which === '今日の受付の指示'
    const server = serveSpecimens([today ? order({ tests: { blood: ['HbA1c'] } }) : oldOrder({ tests: { blood: ['HbA1c'] } })])
    const id = today ? 'o-1' : 'o-3'
    const row = await openHistory(id)
    const dialog = await open(row, record, mixupTitle, '血液')
    await expectSays('取り違えた検体：血液　採取を記録していない検体', dialog)
    expect(within(dialog).queryByRole('button', { name: '記録していない検体の方を記録する' })).toBeNull()
    await expectSays(today ? '今日のうちに採り直さないときは、指示した医師に伝えてください。' : doctorOrders, dialog)
    writeReason(dialog, '架空の理由')
    fireEvent.click(submit(dialog, record))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    expect(sent(server, mixupPath).map((c) => c.body)).toEqual([expect.objectContaining({ encounterId: today ? 'e-1' : 'e-9', specimen: 'blood', collectionId: null, latestCollectionId: null })])
    await waitFor(() => expect(textOf(historyRow(id))).toContain('取り違えの記録あり'))
    expect(within(historyRow(id)).queryByRole('button', { name: /取り違えを記録する$/ })).toBeNull()
  })

  it('「採取の記録なし」の窓を開いた後に別の職員が採取を記録した（409）：何も記録していないと書き、案内するボタンが行にある', async () => {
    const server = serveSpecimens([order({ tests: { blood: ['HbA1c'] } })])
    const row = await openHistory('o-1')
    const dialog = await open(row, record, mixupTitle, '血液')
    writeReason(dialog, '架空の理由')
    server.of('o-1').state.blood = state({ collection: second() })
    fireEvent.click(submit(dialog, record))
    await expectSays(
      'ほかの職員が、先に採取の記録を変えています。今の操作では何も記録していません。11:05 の採取（架空 護）が別の患者の検体だったときは、その行の［採取を取消にする］から記録してください。そうでなければ（前に採って記録を忘れた検体なら）、同じ［採取を取消にする］の窓で区分「別の患者の検体だった」を選び、［記録していない検体の方を記録する］を押してください。',
    )
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    await waitFor(() => expect(within(historyRow('o-1')).getByRole('button', { name: /採取を取消にする$/ })).toBeTruthy())
    expect(server.of('o-1').state.blood).toMatchObject({ collection: { collectionId: 'c-2' }, mixups: [] })
    await focusKept()
  })

  it.each([
    ['403', () => reply({ title: 'x', status: 403 }, 403)],
    ['404', () => problem(404, 'not-found')],
    ['符号のない 400', () => reply({ title: 'x', status: 400 }, 400)],
  ])('SC-V10：過去の記録からの取消の結果が分からない後、送り直しが %s でも「記録していません」と言わない', async (_, answer) => {
    const server: SpecimenServer = serveSpecimens([oldOrder({ state: { blood: state({ collection: oldFirst() }) } })])
    const dialog = await open(await openHistory('o-3'), voidTitle, voidTitle, '血液')
    fireEvent.click(causeRadio(dialog, causes.unusable))
    await expectSays('指示した医師に、採り直しが要ることを伝えてください。', dialog)
    writeReason(dialog, '架空の理由')
    once(server.kit.server, 'POST', voidPath, () => Promise.reject(new TypeError('offline')))
    fireEvent.click(submit(dialog, voidTitle))
    await expectSays('記録できたか確かめられませんでした。', dialog)
    await pause()
    once(server.kit.server, 'POST', voidPath, answer)
    fireEvent.click(submit(dialog, voidTitle))
    await waitFor(() => expect(sent(server, voidPath)).toHaveLength(2))
    await settle()
    expect(screenSays('記録していません')).toBe(false)
    expect(screenSays('取消しました')).toBe(false)
  })
})
