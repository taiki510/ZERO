// #546（問診の画面。リスクA）の実装前の受入テスト：遅れて届いた応答を捨てる（V-QI-05。HZ-006・HZ-007。docs/specs/questionnaire-intake.md 17.10）。qa が書いた。
// P1（架空 春子）の応答を止めたまま P2（架空 栄子）を開き、その後に P1 の応答を届けて、P2 の画面に P1 のものが何も出ないことを見る。
// 偽のサーバーは、画面が要求を取り消しても応答を届ける（取り消しだけに頼る作りを見逃さないため）。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  ack, answer, asClerk, asDoctor, asNurse, callsTo, confirmation, group, holder, image, jst, look, nav, openConfirm, openExam, openQuestionnaire, passMinute, penicillin, questionnaire, reply, revoked, run, save, segment, serve, show,
  shownImages, state, strip, urlsOfImage, visits, type Call, type EncounterKey, type Json,
} from './testkit.test'

const p2Answers = [answer('allergies', 'yes', '架空軟膏Z（かぶれ）'), answer('chief_complaint', null, 'めまい')]
const q1 = () => questionnaire('q-1', penicillin, { images: [image('img-p1')] })
const q2 = () => questionnaire('q-2', p2Answers, { images: [image('img-p2')] })
const content = /^\/api\/questionnaires\/[^/]+\/images\/[^/]+\/content$/
const read = /^\/api\/encounters\/[^/]+\/questionnaire$/
const main = () => screen.getByRole('main')
const imageResponse = (id: string) => new Response(new Uint8Array(Number(image(id).byteSize)), { status: 200, headers: { 'Content-Type': 'image/png' } })
const readResponse = (e: EncounterKey, q: Json, refresh = false) => reply({ patientId: visits[e].patientId, encounterId: e, questionnaire: q, unlinkedFromThisEncounter: [], openToken: refresh ? null : `open-${e}` })
const allergyDetail = () => (group('アレルギー').getByRole('textbox') as HTMLInputElement).value

/** 帯2・見出し・見比べる患者・本体・画像が、そろって P2 のもの。 */
function expectOnlyP2() {
  expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('栄子')
  expect(strip().textContent).toContain('栄子')
  expect(strip().textContent).toContain('0000104')
  expect(main().textContent).not.toContain('春子')
  expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）')
  expect(shownImages().filter((id) => id !== 'img-p2')).toEqual([])
}

describe('V-QI-05・HZ-006・HZ-007：前の患者の画像と問診の読みが遅れて届いても、開いている患者の画面に出さない', () => {
  it('(a) P1 の画像の応答を止めて P2 を開き、P2 の画像が出た後に P1 の応答が届いても、どの img も P1 の画像を指さない', async () => {
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (content.test(c.path) && c.path.includes('img-p1') ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    // 画像の要求は、今の患者と受付を名指しする（サーバーの照合の前提。7.3）
    expect(Object.fromEntries(held.pending[0]!.call.query)).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
    await openQuestionnaire('e-2')
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    await held.deliver(0, () => imageResponse('img-p1'))
    expect(shownImages()).toEqual(['img-p2'])
    expectOnlyP2()
    // 捨てた応答で作った blob: の URL が残っていれば、解放してある
    for (const url of urlsOfImage('img-p1')) expect(revoked.has(url)).toBe(true)
  })

  it('(b) 逆の順：P2 の画像がまだ届いていない間に P1 の画像が届いても、P2 の画像の枠に出さない。その後に P2 の画像は出る', async () => {
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (content.test(c.path) ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openQuestionnaire('e-2')
    await waitFor(() => expect(held.pending).toHaveLength(2))
    await held.deliver(0, () => imageResponse('img-p1'))
    expect(shownImages()).toEqual([])
    await held.deliver(0, () => imageResponse('img-p2'))
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    expectOnlyP2()
  })

  it('P1 の問診の読みを止めて P2 を開き、P1 の読みが遅れて届いても、P2 の書き写しの欄・確認の状態に出ない。続けて P1 の画像も取りに行かない', async () => {
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (read.test(c.path) && c.path.includes('e-1') ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openQuestionnaire('e-2')
    await waitFor(() => expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）'))
    await held.deliver(0, () => readResponse('e-1', { ...q1(), confirmation: confirmation('confirmed', 3, penicillin) }))
    expectOnlyP2()
    expect(state().textContent).toContain('未確認')
    expect(callsTo(server, 'GET', content).filter((c) => c.path.includes('img-p1'))).toEqual([])
  })

  it('P1 の画像が出た状態から P2 を開くと、P2 の読みが届く前でも P1 の画像・書き写しは残らず、P1 の blob: の URL は解放される', async () => {
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (read.test(c.path) && c.path.includes('e-2') ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(shownImages()).toEqual(['img-p1']))
    await openQuestionnaire('e-2')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    expect(shownImages()).toEqual([])
    expect(main().textContent).not.toContain('春子')
    expect([...document.querySelectorAll('input,textarea')].map((i) => (i as HTMLInputElement).value).join('｜')).not.toContain('ペニシリン')
    expect(urlsOfImage('img-p1').length).toBeGreaterThan(0)
    for (const url of urlsOfImage('img-p1')) expect(revoked.has(url)).toBe(true)
  })

  it('HZ-113：同じ患者の別の受付（09:55 と 14:00）でも、前の受付の問診の画像が遅れて届いたら捨てる', async () => {
    const server = serve({ 'e-1': q1(), 'e-3': questionnaire('q-3', p2Answers, { images: [image('img-e3')] }) })
    const held = holder()
    server.first = (c) => (content.test(c.path) && c.path.includes('img-p1') ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openQuestionnaire('e-3')
    await waitFor(() => expect(shownImages()).toEqual(['img-e3']))
    await held.deliver(0, () => imageResponse('img-p1'))
    expect(shownImages()).toEqual(['img-e3'])
    expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）')
  })

  it('HZ-006：開いた回は同じでも、応答の患者が開いている患者と違えば中身を出さず、「問診がない」とも書かずに読み込みの失敗にする', async () => {
    const server = serve({ 'e-1': q1() })
    server.first = (c) => (read.test(c.path) ? readResponse('e-2', q2()) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    expect(await screen.findByText(/問診を読み込めませんでした。問診がないのではありません。/)).toBeTruthy()
    expect(main().textContent).not.toContain('架空軟膏Z')
    expect(main().textContent).not.toContain('この受付に問診はありません')
    expect(shownImages()).toEqual([])
  })
})

describe('V-QI-05・HZ-007：書き込みの応答が、患者を切り替えた後に届いたら捨てる（切り替えた先に完了も誤りも出さない）', () => {
  /** P1 で書き込みを始める操作と、届かせる応答。 */
  const writes: [string, RegExp, () => Promise<void> | void, (c: Call) => Response, RegExp][] = [
    ['書き写しの保存（201）', /\/entries$/, saveNew, () => reply({ versionNumber: 2, changeNumber: 4 }, 201), /書き写しを保存しました/],
    ['書き写しの保存（409）', /\/entries$/, saveNew, () => reply({ type: 'urn:zero:problem:questionnaire-changed', title: 'x', status: 409, changeNumber: 4 }, 409), /先に変更しました|先に保存しています/],
    ['画像の添付（201）', /\/images$/, attach, () => reply({ imageId: 'img-late', changeNumber: 4, width: 8, height: 8, mediaType: 'image/png' }, 201), /画像を添付しました/],
    ['画像の添付（415）', /\/images$/, attach, () => reply({ type: 'urn:zero:problem:questionnaire-image-format-unsupported', title: 'x', status: 415 }, 415), /この形式の画像は添付できません/],
  ]
  async function saveNew() {
    fireEvent.change(screen.getByRole('textbox', { name: '主訴' }), { target: { value: '春子の新しい主訴' } })
    save()
  }
  function attach() {
    const input = document.querySelector('input[type="file"]')
    expect(input, '画像を選ぶ input（type=file）が画面にない').not.toBeNull()
    fireEvent.change(input!, { target: { files: [new File([new Uint8Array(10)], 'scan.png', { type: 'image/png' })] } })
  }

  it.each(writes)('%s', async (_, path, write, make, notice) => {
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (c.method === 'POST' && path.test(c.path) ? held.hold(c) : undefined)
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(shownImages()).toEqual(['img-p1']))
    await write()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openQuestionnaire('e-2')
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    const before = main().textContent
    await held.deliver(0, make)
    expect(main().textContent).toBe(before)
    expect(screen.queryByText(notice)).toBeNull()
    expect(callsTo(server, 'GET', content).filter((c) => c.path.includes('img-late'))).toEqual([])
    expectOnlyP2()
  })

  it('確認済みにする応答が、P2 を開いた後に届いても、P2 は「未確認」のまま', async () => {
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (c.path.endsWith('/confirmations') ? held.hold(c) : undefined)
    show(asNurse)
    await openQuestionnaire('e-1')
    await look(1)
    const dialog = await openConfirm()
    fireEvent.click(ack(dialog))
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    // 送信中の窓は閉じられない作りもあるので、窓が残っていても左の列から移る操作で確かめる
    await act(async () => fireEvent.click(nav().getByRole('button', { name: '受付一覧', hidden: true })))
    await openQuestionnaire('e-2')
    // 見出しは読みより先に出てよいので、P2 の問診が出てから届ける
    await waitFor(() => expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）'))
    await held.deliver(0, () => reply({ confirmedThroughChangeNumber: 3, changeNumber: 3 }, 201))
    expect(state().textContent).toContain('未確認')
    expect(screen.queryByText(/確認済み：/)).toBeNull()
    expectOnlyP2()
  })
})

describe('V-QI-05・HZ-007：60秒ごとの読み直しの応答が、患者を切り替えた後に届いたら捨てる', () => {
  it('画面Q と診察画面のまとまりの両方', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (c.path === '/api/encounters/e-1/questionnaire/refresh' ? held.hold(c) : undefined)
    show(asDoctor)
    await openQuestionnaire('e-1')
    await passMinute()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await openQuestionnaire('e-2')
    await waitFor(() => expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）'))
    await held.deliver(0, () => readResponse('e-1', q1(), true))
    expectOnlyP2()

    await openExam('e-1')
    await passMinute()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    const area = await openExam('e-2')
    await waitFor(() => expect(segment(area, 'アレルギー（申告）')).toContain('架空軟膏Z'))
    const orders = screen.getByRole('region', { name: '今回の指示' })
    await held.deliver(0, () => readResponse('e-1', q1(), true))
    expect(area.textContent).not.toContain('ペニシリン')
    expect(orders.textContent).not.toContain('ペニシリン')
    expect(segment(area, 'アレルギー（申告）')).toContain('架空軟膏Z')
  })
})

describe('主な防御（患者の取り違え）：患者の切り替えと応答の届く順番を乱数で入れ替えても、画面の中身は開いている患者のものだけ（種は 546・5460・54600）', () => {
  it.each([546, 5460, 54600])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    const server = serve({ 'e-1': q1(), 'e-2': q2() })
    const held = holder()
    server.first = (c) => (c.method === 'GET' && (content.test(c.path) || read.test(c.path)) ? held.hold(c) : undefined)
    const answerOf = (c: Call) => {
      const e = c.path.includes('e-1') || c.path.includes('img-p1') ? 'e-1' : 'e-2'
      return content.test(c.path) ? imageResponse(e === 'e-1' ? 'img-p1' : 'img-p2') : readResponse(e, e === 'e-1' ? q1() : q2())
    }
    const own = { 'e-1': { name: '春子', other: '栄子', image: 'img-p1', value: 'ペニシリン', otherValue: '架空軟膏Z' }, 'e-2': { name: '栄子', other: '春子', image: 'img-p2', value: '架空軟膏Z', otherValue: 'ペニシリン' } }
    const operations: string[] = []
    show(asClerk)
    let opened: 'e-1' | 'e-2' = 'e-1'
    await openQuestionnaire(opened)
    const values = () => [...document.querySelectorAll('input,textarea')].map((i) => (i as HTMLInputElement).value).join('｜')
    const check = () => {
      const me = own[opened]
      const at = `種 ${seed}：${operations.join(' → ')}`
      expect(main().textContent, at).not.toContain(me.other)
      expect(values(), at).not.toContain(me.otherValue)
      expect(shownImages().filter((id) => id !== me.image), at).toEqual([])
    }
    for (let i = 0; i < 24; i++) {
      if (held.pending.length === 0 || random() < 0.4) {
        opened = random() < 0.5 ? 'e-1' : 'e-2'
        operations.push(`開く（${opened}）`)
        await openQuestionnaire(opened)
      } else {
        const index = Math.floor(random() * held.pending.length)
        operations.push(`届く（${held.pending[index]!.call.path.includes('images') ? '画像' : '読み'} ${index}）`)
        await held.deliver(index, answerOf)
      }
      check()
    }
    // 空振りでないこと：残りを全部届けると、開いている患者のものは出る
    for (let round = 0; round < 5; round++) while (held.pending.length > 0) await held.deliver(0, answerOf) // 読みが届くと画像の要求が続く
    expect(values()).toContain(own[opened].value)
    expect(shownImages()).toEqual([own[opened].image])
    expect(strip().textContent).toContain(own[opened].name)
    check()
  })
})

/** 種を固定した乱数（依存部品を足さない）。 */
function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

describe('17.7・HZ-006：見た画像の覚えは、患者を切り替えたら捨てる', () => {
  it('P1 の画像を2枚とも見た後に P2 を開いて P1 に戻ると、2枚目は「まだ見ていない」に戻る', async () => {
    serve({ 'e-1': { ...q1(), images: [image('img-p1'), image('img-p1b')] }, 'e-2': q2() })
    show(asNurse)
    await openQuestionnaire('e-1')
    await look(1)
    await look(2)
    const first = await openConfirm()
    expect(ack(first).disabled).toBe(false)
    fireEvent.click(within(first).getByRole('button', { name: 'やめる' }))
    await openQuestionnaire('e-2')
    await openQuestionnaire('e-1')
    await look(1)
    const again = await openConfirm()
    expect(ack(again).disabled).toBe(true)
    expect(again.textContent).toContain('まだ見ていない画像があります（2枚目）')
  })
})
