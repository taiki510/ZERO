// #546 の、画面のPR（#1125・#1213・#1214・#1238）のレビューで残った推奨と不具合の試験。開発担当が書いた。
// 受入条件の試験は *.acceptance.test.tsx（qa）。ここには、その後に直した振る舞いだけを置く。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { asAdmin, facilityRow, itemAnswer, itemReads, itemsBody, otherSaves, serveItems, squeeze, standardRows, type ItemRow } from './itemsKit.test'
import {
  ack, answer, asClerk, asDoctor, asNurse, callsTo, checked, confirmation, entry, footButton, group, history, holder, image, jst, look, nav, nurse, once, openConfirm, openExam, openFromReception, openQuestionnaire, passMinute, penicillin, problem, questionnaire, reply, run, serve, show, unansweredOf,
  type Json, type Server,
} from './testkit.test'
import { useQuestionnaireRead } from './useQuestionnaireRead'

const settle = async () => act(async () => {})
/** 受付ごとの問診の最初の読みを止めて、画面Q（問診）を開く。 */
async function openHeld(q: Json | null, who = asClerk) {
  const server = serve(q === null ? {} : { 'e-1': q })
  const held = holder()
  server.first = (c) => (c.method === 'GET' && c.path === '/api/encounters/e-1/questionnaire' ? held.hold(c) : undefined)
  show(who)
  await openFromReception('e-1', '問診を開く')
  await waitFor(() => expect(held.pending).toHaveLength(1))
  await settle()
  return { server, arrive: () => held.deliver(0, (c) => server.answer(c) as Response) }
}
const heading = () => screen.getByRole('heading', { name: /^問診\s*対象/ })

describe('HZ-610（17.12。#1248 と同じ形）：開いた直後の読み込み中に打っても、読み終えた後のフォーカスで申告が選ばれない', () => {
  it('打っていなければ、最初の未入力の項目へ移る（今までどおり）', async () => {
    const { arrive } = await openHeld(questionnaire('q-1', null))
    await arrive()
    await waitFor(() => expect(document.activeElement).toBeInstanceOf(HTMLInputElement))
    expect(document.activeElement).not.toBe(document.body)
  })
  it.each([
    ['書き写しのない問診で、打った', questionnaire('q-1', null), () => fireEvent.keyDown(document.body, { key: ' ' })],
    ['書き写しのない問診で、押した', questionnaire('q-1', null), () => fireEvent.pointerDown(document.body)],
    ['問診のない受付で、打った（添付のボタンへも移さない）', null, () => fireEvent.keyDown(document.body, { key: ' ' })],
  ])('%s：欄にもボタンにも移さず、見出しに置く', async (_, q, use) => {
    const { arrive } = await openHeld(q)
    use()
    await arrive()
    await waitFor(() => expect(document.activeElement).toBe(heading()))
    await settle()
    expect(document.activeElement).toBe(heading())
    if (q !== null) expect(checked('アレルギー')).toEqual([])
  })
  it('確認済みのあとに変わった問診は、打っていても、変わったことの見出しから読ませる', async () => {
    const { arrive } = await openHeld(questionnaire('q-1', penicillin, { changeNumber: 4, confirmation: confirmation('changed-after-confirmation', 3, penicillin) }), asNurse)
    fireEvent.keyDown(document.body, { key: ' ' })
    await arrive()
    await waitFor(() => expect(document.activeElement?.textContent).toMatch(/^確認済みのあとの変更/))
  })
})

const main = () => screen.getByRole('main')
const text = () => squeeze(main().textContent)
const seen = (t: string) => waitFor(() => expect(text()).toContain(squeeze(t)))
const reread = () => fireEvent.click(screen.getAllByRole('button', { name: '読み直す' })[0]!)
const attachFile = () => fireEvent.change(document.querySelector('input[type="file"]')!, { target: { files: [new File([new Uint8Array([137, 80, 78, 71])], 'kakuu.png', { type: 'image/png' })] } })
const offline = () => Promise.reject(new TypeError('offline'))
const tobacco = facilityRow('tobacco', 'presence', 'たばこ', 10)
const ready = () => waitFor(() => expect(footButton('書き写しを保存する')).toBeTruthy())

describe('HZ-630・HZ-625：項目の一覧と問診の、片方だけが新しいとき', () => {
  const extra = facilityRow('sleep', 'text', '眠れているか', 20)
  it('画面を開いた後に足された使う項目の答えが60秒ごとの読み直しで届いても、「今は使わない項目です」と出さない。［読み直す］で一覧を読むと、ふつうの欄になる', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:00')) })
    const server = serveItems({ 'e-1': questionnaire('q-1', penicillin) }, [...standardRows(), tobacco])
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByRole('group', { name: 'たばこ' })
    server.rows.push(extra)
    otherSaves(server, [...penicillin, itemAnswer(extra, null, '夜中に起きる')])
    await passMinute()
    expect((await screen.findByRole('textbox', { name: '眠れているか' }) as HTMLInputElement).value).toBe('夜中に起きる')
    expect(text()).not.toContain('今は使わない項目です')
    expect(text()).toContain(squeeze('この画面を開いた後に書き写された項目です。使う項目かどうかは、［読み直す］を押すと分かります。'))
    reread()
    await waitFor(() => expect(text()).not.toContain('この画面を開いた後に書き写された項目です'))
    expect(text()).not.toContain('今は使わない項目です')
    expect(itemReads(server)).toHaveLength(2)
  })
  it('一覧を読んだときから答えがあった、使わない項目には、今までどおり「今は使わない項目です」と出す', async () => {
    serveItems({ 'e-1': questionnaire('q-1', [...penicillin, itemAnswer(tobacco, 'no')]) }, [...standardRows(), { ...tobacco, active: false }])
    show(asClerk)
    await openQuestionnaire('e-1')
    await seen('今は使わない項目です。')
    expect(text()).not.toContain('この画面を開いた後に書き写された項目です')
  })
  it.each([['項目の一覧', 0], ['問診', 1]])('［読み直す］の後、先に%sだけが届いた間は、欄の名前も答えも変わらない。両方がそろってから替わる', async (_, first) => {
    const server = serveItems({ 'e-1': questionnaire('q-1', [...penicillin, itemAnswer(tobacco, 'no')]) }, [...standardRows(), { ...tobacco }])
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByRole('group', { name: 'たばこ' })
    server.rename('item-tobacco', 'お酒')
    otherSaves(server, [...penicillin, itemAnswer({ ...tobacco, name: 'お酒' }, 'yes')])
    const before = server.first
    const held = { items: holder(), q: holder() }
    server.first = (c) => (c.path === '/api/questionnaire-items' ? held.items.hold(c) : /\/e-1\/questionnaire$/.test(c.path) ? held.q.hold(c) : before(c))
    reread()
    await waitFor(() => expect([held.items.pending.length, held.q.pending.length]).toEqual([1, 1]))
    const deliver = [() => held.items.deliver(0, () => reply(itemsBody(server.rows))), () => held.q.deliver(0, (c) => server.answer(c) as Response)]
    await deliver[first]!()
    expect(screen.queryByRole('group', { name: 'お酒' })).toBeNull()
    expect(checked('たばこ')).toEqual(['なし'])
    await deliver[1 - first]!()
    await screen.findByRole('group', { name: 'お酒' })
    expect(checked('お酒')).toEqual(['あり'])
  })
  it('問診の読みが 403（開く理由が要る）なら、項目の一覧の応答を待たずに中身を消す', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByRole('textbox', { name: '主訴' })
    const held = holder()
    server.first = (c) => (c.path === '/api/questionnaire-items' ? held.hold(c) : /\/e-1\/questionnaire$/.test(c.path) ? problem(403, 'access-reason-required') : undefined)
    reread()
    await seen('問診を表示できません。この患者を開く理由が要ります。')
    expect(held.pending).toHaveLength(1)
    expect(text()).not.toContain('ペニシリン')
  })
})

const addedLater = 'この画面を開いた後に書き写された項目です'
const inactiveNote = squeeze('今は使わない項目です。未入力に戻して保存すると、入れ直せません。')
describe('HZ-630（PR #1265 のコード M1・画面 U1・動作確認 M1）：問診が替わった・断られた後も、使わない項目と使う項目の注記を取り違えない', () => {
  const offTobacco = { ...tobacco, active: false }
  const sleep = facilityRow('sleep', 'text', '眠れているか', 20)
  /** 使わない項目「たばこ」の答えがある、結び付けを待つ問診。 */
  function wait(server: Server) {
    const answers = [...penicillin, itemAnswer(offTobacco, 'yes', '1日10本')]
    const common = { questionnaireId: 'q-9', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え', disposition: 'awaiting_relink', changeNumber: 6 }
    server.unlinkedList = [{ ...common, imageCount: 1, hasEntry: true }]
    server.unlinkedDetail = { 'q-9': { ...common, provenance: 'patient-reported', entry: entry(answers), images: [image('img-w1')], unansweredStandardKinds: unansweredOf(answers) } }
  }
  async function link() {
    fireEvent.click(await screen.findByRole('button', { name: '結び付けを待つ問診から選ぶ' }))
    const dialog = await screen.findByRole('dialog', { name: '問診を結び付ける' })
    fireEvent.click(await within(dialog).findByRole('option', { name: /受付の取り違え/ }))
    await look(1, dialog)
    fireEvent.click(ack(dialog))
    fireEvent.click(run(dialog, '問診を結び付ける'))
    await seen('問診を結び付けました（')
    await screen.findByRole('group', { name: 'たばこ' })
  }
  it('問診のない受付に結び付けた直後：使わない項目の答えに「今は使わない項目です。…入れ直せません。」と出す', async () => {
    const server = serveItems({}, [...standardRows(), offTobacco])
    wait(server)
    show(asNurse)
    await openQuestionnaire('e-1')
    await link()
    expect(text()).toContain(inactiveNote)
    expect(text()).not.toContain(addedLater)
  })
  it('結び付けた後に項目の一覧だけ読めなくても、「開いた後に書き写された」と言わず、入れ直せないおそれを出す', async () => {
    const server = serveItems({}, [...standardRows(), offTobacco])
    wait(server)
    show(asNurse)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    const before = server.first
    server.first = (c) => (c.path === '/api/questionnaire-items' ? offline() : before(c))
    await link()
    expect(text()).toContain(squeeze('使う項目かどうかは、［読み直す］を押すと分かります。使わない項目だったときは、未入力に戻して保存すると、入れ直せません。'))
    expect(text()).not.toContain(addedLater)
  })
  it.each([['問診のない受付に、別の職員が結び付けた', null], ['別の職員が、別の問診に結び付け直した', questionnaire('q-1', penicillin)]])('%s（60秒ごとの読み直し）：入れ直せないおそれを出し、［読み直す］で決まる。自動の読み直しでは項目の一覧を読まない', async (_, first) => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:00')) })
    const server = serveItems({ 'e-1': first }, [...standardRows(), offTobacco])
    show(asClerk)
    await openQuestionnaire('e-1')
    await (first === null ? screen.findByText('この受付に問診はありません。') : screen.findByRole('group', { name: 'アレルギー' }))
    server.at['e-1'].questionnaire = questionnaire('q-9', [...penicillin, itemAnswer(offTobacco, 'yes', '1日10本')])
    await passMinute()
    await screen.findByRole('group', { name: 'たばこ' })
    expect(text()).toContain(squeeze('使わない項目だったときは、未入力に戻して保存すると、入れ直せません。'))
    expect(text()).not.toContain(addedLater)
    expect(itemReads(server)).toHaveLength(1)
    reread()
    await seen(inactiveNote)
    expect(text()).not.toContain('使う項目かどうかは')
  })
  /** 開いた後に足された使う項目に、別の職員が答えを書いた。 */
  const answered = (server: ReturnType<typeof serveItems>) => {
    server.rows.push(sleep)
    otherSaves(server, [...penicillin, itemAnswer(sleep, null, '夜中に起きる')])
  }
  const usable = async () => {
    expect((await screen.findByRole<HTMLInputElement>('textbox', { name: '眠れているか' })).value).toBe('夜中に起きる')
    await settle()
    expect(text()).not.toContain('今は使わない項目です')
    expect(text()).not.toContain('使う項目かどうかは')
  }
  it('確認済みにする窓が 409 になり、［やめる］で閉じた後：使う項目を「今は使わない項目です」と言わない', async () => {
    const server = serveItems({ 'e-1': questionnaire('q-1', penicillin) }, standardRows())
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await openConfirm()
    answered(server)
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(dialog.textContent).toContain('内容を読み直しました。見直してから'))
    fireEvent.click(run(dialog, 'やめる'))
    await usable()
  })
  it('確認済みにする窓を開くときに、履歴のほうが新しくて読み直した：使う項目を「今は使わない項目です」と言わない', async () => {
    const server = serveItems({ 'e-1': questionnaire('q-1', penicillin) }, standardRows())
    show(asNurse)
    await openQuestionnaire('e-1')
    await ready()
    answered(server)
    fireEvent.click(run(await openConfirm(), 'やめる'))
    await usable()
  })
  it('画像の添付が 409 で断られた後：書きかけがなければ項目の一覧も読む。書きかけがあれば読まず、使う項目か分からないことを出す', async () => {
    const server = serveItems({ 'e-1': questionnaire('q-1', penicillin) }, standardRows())
    show(asClerk)
    await openQuestionnaire('e-1')
    await ready()
    answered(server)
    attachFile()
    await seen('画像は添付していません。最新の内容に読み直しました。')
    await usable()
    const late = facilityRow('exercise', 'text', '運動', 30)
    server.rows.push(late)
    fireEvent.change(screen.getByRole('textbox', { name: '主訴' }), { target: { value: 'だるい' } })
    otherSaves(server, [...penicillin, itemAnswer(sleep, null, '夜中に起きる'), itemAnswer(late, null, '歩く')], '10:07')
    const reads = itemReads(server).length
    attachFile()
    await screen.findByRole('textbox', { name: '運動' })
    expect(text()).toContain(addedLater)
    expect(text()).not.toContain('今は使わない項目です')
    expect(itemReads(server)).toHaveLength(reads)
  })
})

describe('書き込みは通ったが、読み直した今の状態がその答えと合わないとき、完了と書かない（PR #1125 の推奨）', () => {
  /** 問診のない受付への最初の添付が届いて応答だけが失われ、確かめ直しの前に別の職員が change をした。 */
  async function lost(change: (server: Server) => void) {
    const server = serve()
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    once(server, 'POST', /\/questionnaires\/images$/, async (c) => {
      await server.answer(c)
      return offline()
    })
    attachFile()
    const check = await screen.findByRole('button', { name: '添付されたか確かめる' })
    change(server)
    fireEvent.click(check)
    return server
  }
  it.each([
    ['取り消されていた', (s: Server) => Object.assign(s.at['e-1'], { questionnaire: null, unlinked: [{ questionnaireId: 'q-new-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '別の患者の受付に添付したため' }] }), 'この問診は、この受付から取り消されました（架空 看子、10:12）。'],
    ['別の問診に替わっていた', (s: Server) => Object.assign(s.at['e-1'], { questionnaire: questionnaire('q-9', penicillin) }), '送った後に、この受付の問診が別の問診に替わりました。'],
    ['画像が取り除かれていた', (s: Server) => Object.assign(s.at['e-1'].questionnaire!, { images: [], removedImageCount: 1, changeNumber: 3 }), '送った画像は、その後に取り除かれています。'],
  ])('最初の添付の確かめ直し：%s', async (_, change, message) => {
    await lost(change)
    await seen(message)
    await settle()
    expect(text()).not.toContain('画像を添付しました')
  })
  it('変わっていなければ、今までどおり「画像を添付しました」と書く', async () => {
    await lost(() => undefined)
    await seen('画像を添付しました（')
  })
  it.each([
    ['問診が取り消されていた', (s: Server) => Object.assign(s.at['e-1'], { questionnaire: null, unlinked: [{ questionnaireId: 'q-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '別の患者の受付に添付したため' }] }), 'この問診は、この受付から取り消されました（架空 看子、10:12）。'],
    ['別の問診に替わっていた', (s: Server) => Object.assign(s.at['e-1'], { questionnaire: questionnaire('q-9', penicillin) }), '送った後に、この受付の問診が別の問診に替わりました。'],
  ])('書き写しの保存の後の読み直しで、%s：「書き写しを保存しました」と書かない', async (_, change, message) => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.change(await screen.findByRole('textbox', { name: '主訴' }), { target: { value: 'だるい' } })
    once(server, 'POST', /\/entries$/, async (c) => {
      const r = (await server.answer(c))!
      change(server)
      return r
    })
    fireEvent.click(footButton('書き写しを保存する'))
    await seen(message)
    await settle()
    expect(text()).not.toContain('書き写しを保存しました')
  })
  /** 知らせが画面に出て、フォーカスがその知らせにある（body に落ちない。UI-4-7・UI-7-6）。 */
  const noticed = async (message: string) => {
    await seen(message)
    await waitFor(() => expect(squeeze(document.activeElement?.textContent)).toBe(squeeze(`注意${message}`)))
    expect(text()).toContain('この受付に問診はありません。')
  }
  const unlinkedNow = (server: Server) =>
    Object.assign(server.at['e-1'], { questionnaire: null, unlinked: [{ questionnaireId: 'q-1', unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '別の患者の問診票だったため' }] })
  const unlinkedMessage = 'この問診は、この受付から取り消されました（架空 看子、10:12）。'
  // 本物のブラウザは、送信中に押せなくなったボタンのフォーカスを body に落とす（jsdom は落とさない）
  const press = (button: HTMLElement) => {
    button.focus()
    fireEvent.click(button)
    act(() => button.blur())
  }
  it('UI-4-7・UI-7-6（PR #1265 の画面 U2）：書き写しの保存の直後に問診が取り消された：下の帯が消えても注意を出し、フォーカスを移す', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.change(await screen.findByRole('textbox', { name: '主訴' }), { target: { value: 'だるい' } })
    once(server, 'POST', /\/entries$/, async (c) => {
      const r = (await server.answer(c))!
      unlinkedNow(server)
      return r
    })
    press(footButton('書き写しを保存する'))
    await noticed(unlinkedMessage)
    expect(text()).not.toContain('書き写しを保存しました')
  })
  it.each([['通った直後に取り消された', true], ['取り消された後に送り、409 questionnaire-unlinked で断られた', false]])('UI-4-7・UI-7-6（PR #1265 の画面 U2）：確認済みにする操作が%s：注意を出し、フォーカスを移す', async (_, passed) => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(footButton('確認済みにする').disabled).toBe(false))
    press(footButton('確認済みにする'))
    const dialog = await screen.findByRole('dialog', { name: '問診を確認済みにする' })
    once(server, 'POST', /\/confirmations$/, async (c) => {
      const r = passed ? (await server.answer(c))! : problem(409, 'questionnaire-unlinked')
      unlinkedNow(server)
      return r
    })
    press(run(dialog, '確認済みにする'))
    await noticed(unlinkedMessage)
    expect(text()).not.toContain('問診を確認済みにしました')
  })
})

describe('結果が分からない後の確かめ直しが、送り直しの照らしより前に断られたとき（PR #1125 の推奨）', () => {
  it.each([
    ['400（偽造リクエスト対策など）', 400, 'x'],
    ['404', 404, 'not-found'],
    ['409 questionnaire-context-mismatch', 409, 'questionnaire-context-mismatch'],
    ['409 questionnaire-unlinked', 409, 'questionnaire-unlinked'],
  ])('%s：前の操作をしていないと言い切らず、確かめられなかったと書く', async (_, status, type) => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await ready()
    once(server, 'POST', /\/images$/, offline)
    attachFile()
    const check = await screen.findByRole('button', { name: '添付されたか確かめる' })
    once(server, 'POST', /\/images$/, () => problem(status, type))
    fireEvent.click(check)
    await seen('画像を添付できたか確かめられませんでした。内容を読み直しました。今の状態を見てください。')
    for (const t of ['画像を添付しました', '画像は添付していません', '画像は添付されていませんでした', '操作できませんでした']) expect(text()).not.toContain(t)
  })
})

describe('17.11：画面を開いた後に、受付が取り消された（409 encounter-cancelled）', () => {
  it('添付が断られたら、取消の受付の表示に替え、添付・保存・確認済みにするを止める。取り除きと取消はできる', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(footButton('確認済みにする').disabled).toBe(false))
    once(server, 'POST', /\/images$/, () => problem(409, 'encounter-cancelled'))
    attachFile()
    await seen('画像は添付していません。この受付は、画面を開いた後に取り消されました。')
    expect(text()).toContain(squeeze('この受付は取消です。画像の取り除きと、結び付けの取消だけできます。'))
    for (const name of ['書き写しを保存する', '確認済みにする']) expect(footButton(name).disabled, name).toBe(true)
    const button = (name: string) => within(main()).getByRole<HTMLButtonElement>('button', { name })
    expect(button('画像を添付する').disabled).toBe(true)
    for (const name of ['この画像を取り除く', '結び付けを取り消す']) expect(button(name).disabled, name).toBe(false)
  })
})

describe('HZ-606：別の患者の画像を取り除いても、その画像から書き写した申告は残る', () => {
  it.each([
    ['書き写しがある', penicillin, '別の患者のもの', true],
    ['書き写しがない', null, '別の患者のもの', false],
    ['書き写しがあり、理由は「読めない」', penicillin, '読めない', false],
  ])('%s（%#）：窓と完了の知らせに、申告が残ることを出すか', async (_, answers, reason, shown) => {
    serve({ 'e-1': questionnaire('q-1', answers, { images: [image('img-a'), image('img-b')] }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.click(await screen.findByRole('button', { name: 'この画像を取り除く' }))
    const dialog = await screen.findByRole('dialog', { name: '画像を取り除く' })
    fireEvent.click(within(dialog).getByRole('radio', { name: new RegExp(`^${reason}`) }))
    expect(squeeze(dialog.textContent).includes(squeeze('書き写した申告は残ります。別の患者の申告なら、取り除いた後に直してください。'))).toBe(shown)
    fireEvent.click(run(dialog, '画像を取り除く'))
    await seen('画像を取り除きました（')
    expect(text().includes(squeeze('書き写した申告は残っています。別の患者の申告でないか、紙と見比べてください。'))).toBe(shown)
  })
})

describe('確認済みにする窓の 409 の後：同時に走る履歴の読みに追い越されても、前の確認からの変更を出す（PR #1238 の動作確認 E1）', () => {
  it('「前の確認からの変更を読み込めませんでした。」と出さず、変わった項目を前の値つきで出す', async () => {
    const q = questionnaire('q-1', penicillin, { changeNumber: 4, confirmation: confirmation('changed-after-confirmation', 3, penicillin) })
    const server = serve({ 'e-1': q })
    const entries = [{ ...entry(penicillin), changeNumber: 3, unansweredStandardKinds: unansweredOf(penicillin), correctionReason: null }]
    server.histories['q-1'] = { ...history(q), entries }
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await openConfirm()
    const now = [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')]
    otherSaves(server, now)
    const changed = server.at['e-1'].questionnaire!
    server.histories['q-1'] = { ...history(changed), entries: [...entries, { ...(changed.entry as Json), changeNumber: 5, unansweredStandardKinds: unansweredOf(now), correctionReason: '紙の読み違い' }] }
    // 履歴の応答を少し遅らせる：窓が読む履歴の途中で、読み直しの後の履歴の読みが始まり、先の読みが追い越される
    const before = server.first
    server.first = async (c) => {
      if (c.method === 'GET' && /\/history$/.test(c.path)) await new Promise((done) => setTimeout(done, 40))
      return ((await before(c)) ?? (await server.answer(c)))!
    }
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(dialog.textContent).toContain('内容を読み直しました。見直してから'))
    await settle()
    expect(dialog.textContent).not.toContain('前の確認からの変更を読み込めませんでした')
    expect(squeeze(within(dialog).getByRole('row', { name: /^アレルギー/ }).textContent)).toContain(squeeze('変わった　前：あり　ペニシリン（発疹）'))
  })
})

describe('HZ-614（17.18）：［分からない］は詳細を残して送る', () => {
  it('詳細つきの「あり」を［分からない］に選び直すと、詳細が残り、そのまま送る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(checked('アレルギー')).toEqual(['あり']))
    fireEvent.click(group('アレルギー').getByRole('radio', { name: '分からない' }))
    fireEvent.click(footButton('書き写しを保存する'))
    await seen('書き写しを保存しました（')
    expect((callsTo(server, 'POST', /\/entries$/)[0]!.body.answers as Json[]).find((a) => a.itemId === 'item-allergies')).toEqual({ itemId: 'item-allergies', presence: 'unknown', text: 'ペニシリン（発疹）' })
  })
})

describe('HZ-614・HZ-611（17.9）：処方の面で、「あり」のまま中身だけが変わった申告を、変わっていないと読ませない', () => {
  it.each([
    ['「あり」のまま薬の名前が変わった', answer('allergies', 'yes', 'セフェム系（発疹）'), '未確認（変更あり）中身が変わった', '確認済みの時点は'],
    ['「あり」から「分からない」に変わった', answer('allergies', 'unknown'), '確認済みの時点はあり', '中身が変わった'],
  ])('%s', async (_, now, has, not) => {
    serve({ 'e-1': questionnaire('q-1', [now], { changeNumber: 4, confirmation: confirmation('changed-after-confirmation', 3, penicillin) }) })
    show(asDoctor)
    await openExam('e-1')
    const declared = () => squeeze([...document.querySelectorAll('p')].find((p) => p.textContent?.startsWith('患者の申告：'))?.textContent)
    await waitFor(() => expect(declared()).toContain(has))
    expect(declared()).not.toContain(not)
  })
})

describe('取り除いた画像を移す窓：移した後の確認の状態を、今の問診に合わせて書く', () => {
  it.each([
    ['問診のない受付', null, '選んだ画像を移すと、この患者の問診が新しくでき、「未確認」から始まります。'],
    ['未確認の問診', questionnaire('q-1', penicillin), '確認は「未確認」のままです。'],
    ['確認済みの問診', questionnaire('q-1', penicillin, { confirmation: confirmation('confirmed', 3, penicillin) }), '移すと、この問診の確認は「未確認（変更あり）」になります。'],
  ])('%s', async (_, q, message) => {
    serve(q === null ? {} : { 'e-1': q })
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.click(await screen.findByRole('button', { name: '取り除いた画像から移す' }))
    expect(squeeze((await screen.findByRole('dialog', { name: '取り除いた画像を、この問診に移す' })).textContent)).toContain(squeeze(message))
  })
})

describe('HZ-005（PR #1214）：診察画面で開く理由を選んだ後', () => {
  it('理由が届いたら問診を読み直し、「この患者を開く理由が要ります」を残さない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    const target = { patientId: 'p-1', encounterId: 'e-1' }
    const Probe = ({ reason }: { reason: string | null }) => {
      const { view } = useQuestionnaireRead({ ...target, accessReason: reason })
      return <output>{view.phase}</output>
    }
    server.reasonRequired = true
    const { rerender } = render(<Probe reason={null} />)
    await waitFor(() => expect(screen.getByRole('status').textContent).toBe('blocked'))
    rerender(<Probe reason="other" />)
    await waitFor(() => expect(screen.getByRole('status').textContent).toBe('ok'))
    expect(callsTo(server, 'GET', /\/questionnaire$/).map((c) => c.query.get('accessReason'))).toEqual([null, 'other'])
  })
})

describe('画面QS：問診の項目の設定', () => {
  const title = '問診の項目の設定'
  async function openItems(rows: ItemRow[] = [...standardRows(), { ...tobacco }]) {
    const server = serveItems({}, rows)
    show(asAdmin)
    fireEvent.click(await nav().findByRole('button', { name: title }))
    await screen.findByRole('region', { name: '標準の項目' })
    return server
  }
  const rowsOf = (name: string) => screen.getAllByRole('row').filter((r) => squeeze(r.querySelector('th')?.textContent).startsWith(name))
  const add = () => screen.getByRole('region', { name: '項目を足す' })
  const nameField = () => within(add()).getByRole<HTMLInputElement>('textbox', { name: '名前' })

  it('HZ-624：同じ標準の種類の2行が両方「使わない」なら、どちらにも［使うに戻す］を出す。片方を戻すと、もう片方の操作は消える', async () => {
    const off = standardRows({ chief_complaint: { active: false } })
    await openItems([...off, { ...off.find((r) => r.standardKind === 'chief_complaint')!, itemId: 'item-chief-2', code: 'chief_complaint_2' }])
    expect(rowsOf('主訴').map((r) => within(r).queryAllByRole('button').map((b) => b.textContent))).toEqual([['使うに戻す'], ['使うに戻す']])
    fireEvent.click(within(rowsOf('主訴')[1]!).getByRole('button', { name: '使うに戻す' }))
    await seen('「主訴」を保存しました（')
    await waitFor(() => expect(rowsOf('主訴').map((r) => within(r).queryAllByRole('button').map((b) => b.textContent))).toEqual([['変える'], []]))
  })
  it.each(['自由記述', '　自由記述 ', '自由記述\u200b'])('HZ-629：書き写しの画面にいつもある欄「自由記述」と同じ名前（%j）は足せない', async (name) => {
    const server = await openItems()
    fireEvent.change(nameField(), { target: { value: name } })
    fireEvent.change(within(add()).getByRole('combobox', { name: '答えの形' }), { target: { value: 'text' } })
    fireEvent.click(within(add()).getByRole('button', { name: '項目を足す' }))
    await waitFor(() => expect(add().textContent).toMatch(/「自由記述」は、書き写しの画面にいつもある欄の名前です。別の名前を入れてください。|目に見えない文字/))
    expect(callsTo(server, 'POST', /./)).toEqual([])
  })
  it('［もう一度読み込む］がまた読めなかったとき、フォーカスを知らせに置き直す（body に落とさない。UI-7-6）', async () => {
    const server = await openItems()
    const before = server.first
    server.first = (c) => (c.path === '/api/questionnaire-items' ? offline() : c.method === 'PUT' ? offline() : before(c))
    fireEvent.click(within(rowsOf('たばこ')[0]!).getByRole('button', { name: '変える' }))
    fireEvent.change(within(screen.getByRole('group', { name: /を変える$/ })).getByRole('combobox', { name: '状態' }), { target: { value: 'off' } })
    fireEvent.click(screen.getByRole('button', { name: '保存する' }))
    const again = await screen.findByRole('button', { name: 'もう一度読み込む' })
    again.focus()
    fireEvent.click(again)
    // 本物のブラウザは、押せなくなったボタンのフォーカスを body に落とす（jsdom は落とさない）
    act(() => again.blur())
    await waitFor(() => expect(document.activeElement?.textContent).toContain('もう一度読み込む'))
    expect(document.activeElement).not.toBe(document.body)
  })
  it('知らせのない［もう一度読み込む］の間に欄へ移っていても、その印を次の操作へ持ち越さない（次の知らせへフォーカスが移る）', async () => {
    const server = serveItems({}, [...standardRows(), { ...tobacco }])
    show(asAdmin)
    once(server, 'GET', /^\/api\/questionnaire-items$/, () => reply(itemsBody(server.rows, true)))
    fireEvent.click(await nav().findByRole('button', { name: title }))
    await screen.findByRole('region', { name: '標準の項目' })
    fireEvent.change(nameField(), { target: { value: '運動' } })
    fireEvent.change(within(add()).getByRole('combobox', { name: '答えの形' }), { target: { value: 'text' } })
    // 足すのは通り、読み直しだけが失敗する → 読み直しを待つ間に名前の欄へ移る
    once(server, 'GET', /^\/api\/questionnaire-items$/, offline)
    fireEvent.click(within(add()).getByRole('button', { name: '項目を足す' }))
    const again = await screen.findByRole('button', { name: 'もう一度読み込む' })
    const held = holder()
    once(server, 'GET', /^\/api\/questionnaire-items$/, held.hold)
    fireEvent.click(again)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    act(() => nameField().focus())
    await held.deliver(0, () => reply(itemsBody(server.rows, true)))
    fireEvent.change(nameField(), { target: { value: '睡眠' } })
    fireEvent.change(within(add()).getByRole('combobox', { name: '答えの形' }), { target: { value: 'text' } })
    fireEvent.click(within(add()).getByRole('button', { name: '項目を足す' }))
    await seen('「睡眠」を足しました（')
    await waitFor(() => expect(document.activeElement?.textContent).toContain('「睡眠」を足しました'))
  })
})
