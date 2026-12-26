// #546（問診の画面）の、実装で決めたこと（docs/specs/questionnaire-intake.md 17.18）の画面の試験。実装のPRで開発担当が書いた。
// 受入条件の試験は *.acceptance.test.tsx（qa が実装より先に書いた）。ここには、受入テストにない振る舞いだけを置く。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  answer, asClerk, asNurse, callsTo, checked, disabled, entry, footButton, group, holder, image, nav, once, openConfirm, openFromReception, openQuestionnaire, penicillin, problem, questionnaire, reply, run, serve, show, shownImages,
  type Call, type Json, type Server,
} from './testkit.test'

const main = () => within(screen.getByRole('main'))
const kindOf = (name: string) => screen.getByRole('radio', { name }) as HTMLInputElement
const attach = () => fireEvent.change(document.querySelector('input[type="file"]')!, { target: { files: [new File([new Uint8Array([137, 80, 78, 71])], 'kakuu.png', { type: 'image/png' })] } })

describe('REQ-102 の1：画像の種類は、添付が済むたびに「問診票」へ戻る（前に選んだ種類のまま次の画像を付けない）', () => {
  it('「持参の書類」で添付した後は「問診票」が選ばれている', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(footButton('書き写しを保存する')).toBeTruthy())
    fireEvent.click(kindOf('持参の書類'))
    attach()
    await screen.findByText(/画像を添付しました/)
    expect(callsTo(server, 'POST', /\/images$/)[0]!.query.get('kind')).toBe('brought_document')
    expect(kindOf('問診票').checked).toBe(true)
  })
})

describe('REQ-102 の2：紙がない受付は、画像を付けずに書き写しだけで始められる', () => {
  it('［書き写しだけで始める］は、その受付に問診を1つ作り、欄を出す。答えは1つも送らない', async () => {
    const server = serve()
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    fireEvent.click(main().getByRole('button', { name: '書き写しだけで始める' }))
    expect(await screen.findByRole('textbox', { name: '主訴' })).toBeTruthy()
    expect(server.calls.filter((c) => c.method === 'POST').map((c) => [c.path, c.body.patientId])).toEqual([['/api/encounters/e-1/questionnaires', 'p-1']])
  })
})

describe('HZ-007（17.10）：結果が分からない操作があるあいだは、ほかの書き込みを始めない', () => {
  it('添付の結果が分からない間は、保存・確認済みにする・別の添付・取り除き・取消を押せない。確かめ終えると押せる', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    once(server, 'POST', /\/images$/, () => Promise.reject(new TypeError('offline')))
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(shownImages()).toEqual(['img-a']))
    fireEvent.change(screen.getByRole('textbox', { name: '主訴' }), { target: { value: 'のどが渇く、だるい' } })
    attach()
    const check = await screen.findByRole('button', { name: '添付されたか確かめる' })
    expect(main().getByText(/画像を添付できたか確かめられませんでした。/)).toBeTruthy()
    for (const name of ['書き写しを保存する', '確認済みにする']) expect(footButton(name).disabled, name).toBe(true)
    for (const name of ['画像を添付する', 'この画像を取り除く', '結び付けを取り消す']) expect(disabled(main().getByRole('button', { name })), name).toBe(true)
    fireEvent.click(check)
    await waitFor(() => expect(footButton('書き写しを保存する').disabled).toBe(false))
    expect(callsTo(server, 'POST', /./)).toHaveLength(2)
  })

  it.each([
    [403, 'forbidden'],
    [500, 'internal'],
  ])('確かめ直しが %i でも、完了と出さず、1回目が済んでいないとも言い切らない', async (status, type) => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    once(server, 'POST', /\/images$/, () => Promise.reject(new TypeError('offline')))
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(footButton('書き写しを保存する')).toBeTruthy())
    attach()
    const check = await screen.findByRole('button', { name: '添付されたか確かめる' })
    once(server, 'POST', /\/images$/, () => problem(status, type))
    fireEvent.click(check)
    await waitFor(() => expect(callsTo(server, 'POST', /\/images$/)).toHaveLength(2))
    await waitFor(() => expect(main().queryAllByRole('alert').length).toBeGreaterThan(0))
    expect(screen.queryByText(/画像を添付しました/)).toBeNull()
    expect(screen.queryByText(/画像は添付していません|画像は付いていません/)).toBeNull()
  })
})

describe('HZ-624（6.4）：同じ種類の標準の項目に答えが2つあるときは、どちらかを消すまで保存できない', () => {
  it('アレルギーの答えが2つ残っている問診では、直しても保存を押せず、項目の名前を書く。片方を消すと、残した答えだけを送る', async () => {
    const old = { ...answer('allergies', 'no'), itemId: 'item-allergies-old', itemName: 'アレルギー（前の様式）' }
    const q = questionnaire('q-1', null, { entry: entry([...penicillin, old]) })
    const server = serve({ 'e-1': q })
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.change(await screen.findByRole('textbox', { name: '主訴' }), { target: { value: 'だるい' } })
    expect(footButton('書き写しを保存する').disabled).toBe(true)
    expect(screen.getByText(/の答えが2つあります。片方を消すと保存できます。/)).toBeTruthy()
    fireEvent.click(group('アレルギー（前の様式）').getByRole('button', { name: '未入力に戻す' }))
    expect(footButton('書き写しを保存する').disabled).toBe(false)
    fireEvent.click(footButton('書き写しを保存する'))
    await screen.findByText(/書き写しを保存しました/)
    const answers = callsTo(server, 'POST', /\/entries$/)[0]!.body.answers as Json[]
    expect(answers.map((a) => a.itemId).toSorted()).toEqual(['item-allergies', 'item-chief_complaint'])
  })
})

describe('HZ-605・HZ-006：取り消した受付からも、付け間違えた問診を直しに行ける', () => {
  it('取消の行の操作は［問診を開く］だけで、予診・診察画面・会計は出さない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    server.status = 'cancelled'
    show(asClerk)
    await openFromReception('e-1', '問診を開く')
    await screen.findByText(/この受付は取消です。/)
    fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /09:55/ }))
    const actions = within(screen.getByRole('region', { name: '選んだ行の操作' }))
    expect(actions.getByText('取り消した受付です。問診だけを開けます。')).toBeTruthy()
    expect(actions.getAllByRole('button').map((b) => b.textContent)).toEqual(['問診を開く'])
  })
})

describe('UI-7-6・UI-6-7（画面の U1）：問診を始めた画面のまま読み直し・保存をしても、書いている欄からフォーカスを移さない（打った空白で「あり」を選ばせない）', () => {
  const chief = () => screen.getByRole<HTMLInputElement>('textbox', { name: '主訴' })
  const type = (value: string) => fireEvent.change(chief(), { target: { value } })
  const marks = () => [...checked('アレルギー'), ...checked('服用中の薬')]
  /** 始めた・画像を付けた直後は、最初の未入力の標準の項目（アレルギー）の選択肢へ1回だけ移る。 */
  async function begin(how: '書き写しだけで始める' | '画像の添付'): Promise<Server> {
    const server = serve()
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    if (how === '画像の添付') attach()
    else fireEvent.click(main().getByRole('button', { name: how }))
    await waitFor(() => expect(group('アレルギー').getAllByRole('radio')).toContain(document.activeElement))
    return server
  }
  /** 保存する。押したボタンは送信中に押せなくなり、本物のブラウザではフォーカスが body に落ちる（jsdom は落とさない）。 */
  async function press(server: Server, answer: (call: Call) => Response | Promise<Response> | undefined) {
    const held = holder()
    let sent: Call | null = null
    once(server, 'POST', /\/entries$/, (call) => {
      sent = call
      return held.hold(call)
    })
    footButton('書き写しを保存する').focus()
    fireEvent.click(footButton('書き写しを保存する'))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    ;(document.activeElement as HTMLElement).blur()
    const response = await answer(sent!)
    await held.deliver(0, () => response!)
  }

  it.each(['書き写しだけで始める', '画像の添付'] as const)('%s → ［読み直す］の応答を待つ間に主訴を打つ：フォーカスも入力も動かない', async (how) => {
    const server = await begin(how)
    const held = holder()
    once(server, 'GET', /^\/api\/questionnaire-items$/, held.hold)
    fireEvent.click(main().getAllByRole('button', { name: '読み直す' })[0]!)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    chief().focus()
    type('頭が')
    await held.deliver(0, () => reply({ items: server.items.map((i) => ({ ...i })) }))
    await waitFor(() => expect(callsTo(server, 'GET', /\/questionnaire$/).length).toBeGreaterThan(1))
    await act(async () => {})
    expect(document.activeElement).toBe(chief())
    expect(chief().value).toBe('頭が')
    expect(marks()).toEqual([])
  })

  it.each([
    ['通った', (server: Server) => (call: Call) => server.answer(call), /書き写しを保存しました/],
    ['400 で断られた', () => () => problem(400, 'questionnaire-answer-invalid'), /書き写しを保存できませんでした。入力は残っています。/],
  ] as const)('始めた画面のまま保存が%s後のフォーカスは、未入力の「あり」でなく、知らせにある', async (_, answer, text) => {
    const server = await begin('書き写しだけで始める')
    chief().focus()
    type('頭が痛い')
    await press(server, answer(server))
    const notice = await screen.findByText(text)
    await waitFor(() => expect(document.activeElement?.contains(notice)).toBe(true))
    expect(marks()).toEqual([])
  })

  it('始める応答を待つ間に、左の列へ移っていたら、欄へ移さない', async () => {
    const server = serve()
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    const held = holder()
    once(server, 'POST', /\/questionnaires$/, held.hold)
    fireEvent.click(main().getByRole('button', { name: '書き写しだけで始める' }))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    const outside = nav().getByRole('button', { name: '受付一覧' })
    outside.focus()
    const made = await server.answer(held.pending[0]!.call)
    await held.deliver(0, () => made!)
    await screen.findByRole('textbox', { name: '主訴' })
    await screen.findByText(/問診を始めました/)
    expect(document.activeElement).toBe(outside)
  })
})

describe('#1248（17.12）：添付・始める応答を待つ間に画面を押した・打ったら、終わった後に「あり」へフォーカスを移さない', () => {
  const uses = {
    // 待つ間の欄は押せない。押せない欄を押した pointerdown も、使っている印にする
    '押せない主訴の欄を押す': () => fireEvent.pointerDown(screen.queryByRole('textbox', { name: '主訴' }) ?? document.body),
    'キーを打つ': () => fireEvent.keyDown(document.body, { key: 'a' }),
  }
  const cases = [
    ['画像の添付（2枚目からの問診）', () => questionnaire('q-1', penicillin), /\/images$/, attach, /画像を添付しました/],
    ['画像の添付（問診のない受付）', null, /\/questionnaires\/images$/, attach, /画像を添付しました/],
    ['書き写しだけで始める', null, /\/questionnaires$/, () => fireEvent.click(main().getByRole('button', { name: '書き写しだけで始める' })), /問診を始めました/],
  ] as const
  describe.each(cases)('%s', (_, existing, path, start, done) => {
    it.each(Object.keys(uses) as (keyof typeof uses)[])('待つ間に%s：フォーカスは「あり」でなく知らせにある（打った空白で選ばれない）', async (use) => {
      const server = serve(existing === null ? {} : { 'e-1': existing() })
      show(asClerk)
      await openQuestionnaire('e-1')
      if (existing === null) await screen.findByText('この受付に問診はありません。')
      else await waitFor(() => expect(group('服用中の薬').getAllByRole('radio')).toContain(document.activeElement))
      const held = holder()
      once(server, 'POST', path, held.hold)
      start()
      await waitFor(() => expect(held.pending).toHaveLength(1))
      // 本物のブラウザでは、押せなくなった欄・ボタンからフォーカスが body に落ちる（jsdom は落とさない）
      ;(document.activeElement as HTMLElement).blur()
      uses[use]()
      const made = await server.answer(held.pending[0]!.call)
      await held.deliver(0, () => made!)
      const notice = await screen.findByText(done)
      await waitFor(() => expect(document.activeElement?.contains(notice)).toBe(true))
    })
  })
})

describe('UI-5-4・UI-7-6：確認済みにする窓は、履歴を待ってから開いても、現れた時点でフォーカスが［やめる］にある', () => {
  it('窓が現れた瞬間に、フォーカスが後ろの問診の画面に残っていない', async () => {
    serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asNurse)
    await openQuestionnaire('e-1')
    // 開いた直後のフォーカスは、未入力の標準の項目（服用中の薬）の選択肢にある
    await waitFor(() => expect(group('服用中の薬').getAllByRole('radio')).toContain(document.activeElement))
    // 窓を足した描画の直後（ほかの処理が挟まる前）に呼ばれる。findBy で待つと、混んだときだけ見える隙間を見逃す
    const atFirst: (Element | null)[] = []
    const observer = new MutationObserver(() => {
      if (atFirst.length === 0 && document.querySelector('[role="dialog"]') !== null) atFirst.push(document.activeElement)
    })
    observer.observe(document.body, { childList: true, subtree: true })
    const dialog = await openConfirm()
    observer.disconnect()
    expect(atFirst).toHaveLength(1)
    expect(atFirst[0]).toBe(run(dialog, 'やめる'))
  })
})
