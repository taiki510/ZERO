// #546（画面QS：問診の項目の設定）：受入テスト（questionnaireItemSettings.acceptance.test.tsx）の外で、実装で足した振る舞いの試験。
// 設計は docs/specs/questionnaire-intake.md 17.19 の3〜5 と、画面の設計のコメント 8079148432。
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { Workspace } from '../shell/Workspace'
import { adminPath, asAdmin, facilityRow, itemAnswer, itemsBody, mainText, serveItems, settle, squeeze, standardRows, type ItemRow, type ItemServer } from './itemsKit.test'
import { asClerk, checked, holder, nav, once, openQuestionnaire, problem, questionnaire, reply, show, type Call } from './testkit.test'

const heading = '問診の項目の設定'
const itemsGet = /^\/api\/questionnaire-items$/
const writes = (server: ItemServer) => server.calls.filter((c) => c.path.startsWith(adminPath) && c.method !== 'GET')
const itemOf = (server: ItemServer, itemId: string) => server.rows.find((r) => r.itemId === itemId)!
const seen = (text: string) => waitFor(() => expect(mainText()).toContain(squeeze(text)))
const offline = () => Promise.reject(new TypeError('offline'))
const processedOnly = (server: ItemServer) => async (call: Call) => {
  await server.process(call)
  return offline()
}
async function open(rows: ItemRow[] = [...standardRows(), facilityRow('tobacco', 'presence', 'たばこ', 10)]): Promise<ItemServer> {
  const server = serveItems({}, rows)
  show(asAdmin)
  fireEvent.click(await nav().findByRole('button', { name: heading }))
  await screen.findByRole('heading', { name: heading, level: 1 })
  await screen.findByRole('region', { name: '標準の項目' })
  return server
}
/** 名前の欄がちょうどこの名前で始まる行。 */
const row = (item: string) => screen.getAllByRole('row').find((r) => squeeze(r.querySelector('th')?.textContent).startsWith(squeeze(item)))!
const button = (where: HTMLElement, name: string) => within(where).getByRole<HTMLButtonElement>('button', { name })
const addCard = () => screen.getByRole('region', { name: '項目を足す' })
const editor = () => screen.getByRole('group', { name: /を変える$/ })
const field = (where: HTMLElement, name: string) => within(where).getByRole<HTMLInputElement>('textbox', { name })
const type = (where: HTMLElement, name: string, value: string) => fireEvent.change(field(where, name), { target: { value } })
const state = (value: 'on' | 'off') => fireEvent.change(within(editor()).getByRole('combobox', { name: '状態' }), { target: { value } })
const fillAdd = (name: string) => {
  type(addCard(), '名前', name)
  fireEvent.change(within(addCard()).getByRole('combobox', { name: '答えの形' }), { target: { value: 'text' } })
}

describe('足す：前に押した要求が届いたか分からないまま、入力を直して足し直した', () => {
  it('前の内容で足されていたら「足しました」と言わず、前の内容の名前を出し、入力を残す。次に足すときは別の符号', async () => {
    const server = await open()
    fillAdd('運動')
    let late: Call | null = null
    once(server, 'POST', /questionnaire-items$/, (call) => {
      late = call
      return offline()
    })
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('まだ足されていません。')
    await server.process(late!)
    type(addCard(), '名前', '運動の回数')
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('「運動」は、前に押したときの内容で足されています。今の入力は足していません。')
    expect(mainText()).not.toContain('を足しました（')
    expect(field(addCard(), '名前').value).toBe('運動の回数')
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('「運動の回数」を足しました（')
    const codes = writes(server).map((c) => c.body.code)
    expect(codes[1]).toBe(codes[0])
    expect(codes[2]).not.toBe(codes[0])
    expect(server.rows.filter((r) => r.name.startsWith('運動')).map((r) => r.name)).toEqual(['運動', '運動の回数'])
  })

  it('押した後に、答えの形が未選択なら理由を欄に出し、その欄へフォーカスを移す。名前が空なら名前の欄', async () => {
    const server = await open()
    type(addCard(), '名前', '運動')
    fireEvent.click(button(addCard(), '項目を足す'))
    expect(squeeze(addCard().textContent)).toContain('答えの形を選んでください。')
    expect(document.activeElement).toBe(within(addCard()).getByRole('combobox', { name: '答えの形' }))
    type(addCard(), '名前', '　')
    fireEvent.click(button(addCard(), '項目を足す'))
    expect(squeeze(addCard().textContent)).toContain('名前を入れてください。')
    expect(document.activeElement).toBe(field(addCard(), '名前'))
    expect(writes(server)).toEqual([])
  })
})

describe('HZ-628（17.19 の4）：「項目を足す」の札に、アレルギーと薬は標準の項目に書き写すことを、いつも出す', () => {
  const always = 'アレルギーと服用中の薬は、標準の項目に書き写します。足した項目の答えは、処方の画面に出ません。医師は、診察画面の［問診票を見る］で読めます。'
  /** 欄の下の文（名前に「アレルギー」「薬」があるときだけ出る）でなく、札の文が全文で1つある。 */
  const shown = () => squeeze(addCard().textContent).split(squeeze(always)).length - 1

  it('開いた直後・「アレルギー」のない名前・ある名前・欄の誤り・足した後・ほかの項目を直している間の、どれでも全文が出ている', async () => {
    await open()
    expect(shown(), '開いた直後').toBe(1)
    type(addCard(), '名前', 'かぶれるもの')
    expect(shown(), '「アレルギー」のない名前').toBe(1)
    type(addCard(), '名前', '食べ物のアレルギー')
    expect(shown(), '「アレルギー」のある名前').toBe(1)
    fireEvent.click(button(addCard(), '項目を足す'))
    expect(squeeze(addCard().textContent)).toContain('答えの形を選んでください。')
    expect(shown(), '欄の誤り').toBe(1)
    fillAdd('かぶれるもの')
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('「かぶれるもの」を足しました（')
    expect(shown(), '足した後').toBe(1)
    fireEvent.click(button(row('たばこ'), '変える'))
    expect(shown(), 'ほかの項目を直している間').toBe(1)
  })

  it('医療機関の項目がまだ1つもないときも出ている', async () => {
    await open(standardRows())
    expect(shown()).toBe(1)
  })
})

describe('行の操作（［使うに戻す］［標準の名前に戻す］）が 409・結果不明のとき、読み直した今の行だけで伝える', () => {
  const off = (over: Partial<ItemRow> = {}) => standardRows({ chief_complaint: { active: false, ...over } })
  it('押した結果になっていた（409）：「今「使う」です。もう一度押さなくてかまいません」', async () => {
    const server = await open(off())
    server.setActive('item-chief_complaint', true)
    fireEvent.click(button(row('主訴'), '使うに戻す'))
    await seen('「主訴」は、今「使う」です。もう一度押さなくてかまいません。')
    expect(mainText()).not.toContain('を保存しました')
    expect(writes(server)).toHaveLength(1)
  })

  it('応答が届かず、届いていた：名前は「今、標準の名前です」', async () => {
    const server = await open(standardRows({ allergies: { name: '花粉症' } }))
    once(server, 'PUT', /item-allergies$/, processedOnly(server))
    fireEvent.click(button(row('アレルギー'), '標準の名前に戻す'))
    await seen('「アレルギー」は、今、標準の名前です。もう一度押さなくてかまいません。')
  })

  it('応答が届かず、届いていない：変えられたか分からないと書き、操作を残す', async () => {
    const server = await open(off())
    once(server, 'PUT', /item-chief_complaint$/, offline)
    fireEvent.click(button(row('主訴'), '使うに戻す'))
    await seen('「主訴」を変えられたか、確かめられませんでした。今の行を見て、操作を選び直してください。')
    expect(button(row('主訴'), '使うに戻す').disabled).toBe(false)
  })

  it('409 で、先に別の名前になっていた：自動で送り直さず、次は［標準の名前に戻す］だけになる', async () => {
    const server = await open(off())
    server.rename('item-chief_complaint', '花粉症')
    fireEvent.click(button(row('主訴'), '使うに戻す'))
    await seen('「主訴」は、開いた後に変更されていました。今の行を見て、操作を選び直してください。')
    expect(within(row('主訴')).getAllByRole('button').map((b) => b.textContent)).toEqual(['標準の名前に戻す'])
    expect(writes(server)).toHaveLength(1)
    expect(itemOf(server, 'item-chief_complaint')).toMatchObject({ active: false, name: '花粉症' })
  })
})

describe('直しの結果が分からないまま送り直して断られた・読み直せなかった', () => {
  it.each([['400', () => problem(400, 'questionnaire-item-invalid')], ['404', () => problem(404, 'not-found')], ['符号のない 400', () => new Response('', { status: 400 })]])(
    '前の要求が届いていて、送り直しが %s：「保存していません」と書かず、今の内容で伝える', async (_, answer) => {
      const server = await open()
      fireEvent.click(button(row('たばこ'), '変える'))
      type(editor(), '並び順', '15')
      let late: Call | null = null
      once(server, 'PUT', /item-tobacco$/, (call) => {
        late = call
        return offline()
      })
      fireEvent.click(button(editor(), '保存する'))
      await seen('まだ変わっていません。')
      await server.process(late!)
      once(server, 'PUT', /item-tobacco$/, answer)
      fireEvent.click(button(editor(), '保存する'))
      await seen('「たばこ」は、入力した内容になっています。')
      expect(mainText()).not.toContain('保存していません')
    },
  )

  it('読み直しもできないときは、［もう一度読み込む］で読めたら、同じ見分けで伝える。読めるまで保存を押せない', async () => {
    const server = await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    type(editor(), '並び順', '15')
    once(server, 'PUT', /item-tobacco$/, processedOnly(server))
    once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
    fireEvent.click(button(editor(), '保存する'))
    await seen('下は、前に読んだ内容です。')
    expect(button(editor(), '保存する').disabled).toBe(true)
    fireEvent.click(button(screen.getByRole('main'), 'もう一度読み込む'))
    await seen('「たばこ」は、入力した内容になっています。')
    expect(screen.queryByRole('group', { name: /を変える$/ })).toBeNull()
    expect(writes(server)).toHaveLength(1)
  })

  it('保存は通ったが、読み直せない：保存したと伝え、一覧は前に読んだ内容だと書いて、変える・足すを止める', async () => {
    const server = await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    type(editor(), '並び順', '15')
    once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
    fireEvent.click(button(editor(), '保存する'))
    await seen('「たばこ」を保存しました（')
    await seen('下は、前に読んだ内容です。')
    expect(button(row('たばこ'), '変える').disabled).toBe(true)
  })

  it('404 の後の［もう一度読み込む］を待つ間は、保存を押せない。読めた一覧にその項目がなければ、直す欄を閉じて知らせる', async () => {
    const server = await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    type(editor(), '並び順', '15')
    once(server, 'PUT', /item-tobacco$/, () => problem(404, 'not-found'))
    fireEvent.click(button(editor(), '保存する'))
    await seen('この項目が見つかりません。')
    const held = holder()
    once(server, 'GET', itemsGet, held.hold)
    fireEvent.click(button(screen.getByRole('main'), 'もう一度読み込む'))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    expect(button(editor(), '保存する').disabled).toBe(true)
    await held.deliver(0, () => reply(itemsBody(server.rows.filter((r) => r.itemId !== 'item-tobacco'), true)))
    await seen('「たばこ」は、一覧にありません。直していた欄を閉じました。')
    expect(screen.queryByRole('group', { name: /を変える$/ })).toBeNull()
  })

  it('409 で、一部の欄だけ同じになった：同じになった欄に「今保存されている内容」を添えず、名前の注意も消す', async () => {
    const server = await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    type(editor(), '名前', '喫煙')
    type(editor(), '並び順', '15')
    fireEvent.click(within(editor()).getByRole('checkbox'))
    server.rename('item-tobacco', '喫煙')
    fireEvent.click(button(editor(), '保存する'))
    await seen('この項目は、開いた後に変更されていました。')
    expect(squeeze(editor().textContent)).toContain('今保存されている内容：10')
    expect(squeeze(editor().textContent)).not.toContain('今保存されている内容：喫煙')
    expect(within(editor()).queryByRole('checkbox')).toBeNull()
  })
})

describe('V-QS-9（コードと動作確認の M1）：結果が分からず読み直しもできない間に入力を直しても、その入力が黙って消えず、完了と出ない', () => {
  const reload = () => fireEvent.click(button(screen.getByRole('main'), 'もう一度読み込む'))
  const unreadable = (server: ItemServer) => once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
  /** 「たばこ」を直して保存し、応答も読み直しも失う。arrive なら、サーバーでは済んでいる。 */
  async function lose(change: () => void, arrive = true): Promise<ItemServer> {
    const server = await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    change()
    once(server, 'PUT', /item-tobacco$/, arrive ? processedOnly(server) : offline)
    unreadable(server)
    fireEvent.click(button(editor(), '保存する'))
    await seen('下は、前に読んだ内容です。')
    return server
  }
  const rename = (name: string) => {
    type(editor(), '名前', name)
    fireEvent.click(within(editor()).getByRole('checkbox'))
  }

  it('直す：前の内容は保存されていて、その後に名前を直した。入力を残し、今の入力は保存していないと書く。次の保存で通る', async () => {
    const server = await lose(() => rename('たばこを吸うか'))
    type(editor(), '名前', '今もたばこを吸うか')
    reload()
    await seen('「たばこを吸うか」は、前に押したときの内容で保存されています。今の入力は保存していません。')
    expect(mainText()).not.toContain('入力した内容になっています')
    expect(field(editor(), '名前').value).toBe('今もたばこを吸うか')
    expect(squeeze(editor().textContent)).toContain('今保存されている内容：たばこを吸うか')
    fireEvent.click(within(editor()).getByRole('checkbox'))
    fireEvent.click(button(editor(), '保存する'))
    await seen('「今もたばこを吸うか」を保存しました（')
    expect(writes(server).map((c) => [c.body.name, c.body.expectedRevision])).toEqual([['たばこを吸うか', 1], ['今もたばこを吸うか', 2]])
  })

  it.each([
    ['並び順を直し始めの値に戻した', () => type(editor(), '並び順', '10'), () => field(editor(), '並び順').value, '10', '今保存されている内容：15'],
    ['並び順を、読めない文字に書きかえた', () => type(editor(), '並び順', 'あ'), () => field(editor(), '並び順').value, 'あ', '今保存されている内容：15'],
    ['「使わない」を「使う」に戻した', () => state('on'), () => within(editor()).getByRole<HTMLSelectElement>('combobox', { name: '状態' }).value, 'on', '今保存されている内容：使わない'],
  ])('直す：前の内容は保存されていて、その後に%s。前の内容へ黙って戻さない', async (_, change, value, kept, saved) => {
    await lose(() => {
      type(editor(), '並び順', '15')
      state('off')
    })
    change()
    reload()
    await seen('「たばこ」は、前に押したときの内容で保存されています。今の入力は保存していません。')
    expect(value()).toBe(kept)
    expect(squeeze(editor().textContent)).toContain(saved)
    expect(button(editor(), '保存する').disabled).toBe(false)
  })

  it('直す：届いていなくて、その後に名前を直した。直した名前のまま残り、次はその名前で送る。元の名前に戻していれば、押せないボタンを押すように頼まない', async () => {
    const server = await lose(() => rename('たばこを吸うか'), false)
    type(editor(), '名前', '今もたばこを吸うか')
    reload()
    await seen('まだ変わっていません。入力は残っています。もう一度［保存する］を押してください。')
    expect(field(editor(), '名前').value).toBe('今もたばこを吸うか')
    fireEvent.click(within(editor()).getByRole('checkbox'))
    once(server, 'PUT', /item-tobacco$/, offline)
    unreadable(server)
    fireEvent.click(button(editor(), '保存する'))
    await seen('下は、前に読んだ内容です。')
    type(editor(), '名前', 'たばこ')
    reload()
    await seen('まだ変わっていません。')
    expect(mainText()).not.toContain('もう一度［保存する］')
    expect(itemOf(server, 'item-tobacco').name).toBe('たばこ')
  })

  it('直す：［もう一度読み込む］の応答を待つ間に打った文字も、別の人の変更の後の読み直しで戻さない。打っている欄からフォーカスを奪わない', async () => {
    const server = await lose(() => rename('たばこを吸うか'), false)
    server.rename('item-tobacco', '喫煙')
    const held = holder()
    once(server, 'GET', itemsGet, held.hold)
    reload()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    field(editor(), '名前').focus()
    type(editor(), '名前', 'たばこを吸いますか')
    await held.deliver(0, () => reply(itemsBody(server.rows, true)))
    await seen('この項目は、開いた後に変更されていました。まだ保存していません。')
    expect(field(editor(), '名前').value).toBe('たばこを吸いますか')
    expect(squeeze(editor().textContent)).toContain('今保存されている内容：喫煙')
    expect(document.activeElement).toBe(field(editor(), '名前'))
  })

  it('足す：前の内容で足されていて、その後に名前を直した。「足しました」と書かず、入力を残す。次に足すときは別の符号', async () => {
    const server = await open()
    fillAdd('運動')
    once(server, 'POST', /questionnaire-items$/, processedOnly(server))
    unreadable(server)
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('下は、前に読んだ内容です。')
    type(addCard(), '名前', '運動の回数')
    reload()
    await seen('「運動」は、前に押したときの内容で足されています。今の入力は足していません。')
    expect(mainText()).not.toContain('を足しました（')
    expect(field(addCard(), '名前').value).toBe('運動の回数')
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('「運動の回数」を足しました（')
    expect(server.rows.filter((r) => r.name.startsWith('運動')).map((r) => r.name)).toEqual(['運動', '運動の回数'])
    const codes = writes(server).map((c) => c.body.code)
    expect(codes[1]).not.toBe(codes[0])
  })

  it('足す：前の内容で足されていて、入力を直していなければ、「足しました」と伝えて欄を空にする', async () => {
    const server = await open()
    fillAdd('運動')
    once(server, 'POST', /questionnaire-items$/, processedOnly(server))
    unreadable(server)
    fireEvent.click(button(addCard(), '項目を足す'))
    await seen('下は、前に読んだ内容です。')
    reload()
    await seen('「運動」を足しました（')
    expect(field(addCard(), '名前').value).toBe('')
    expect(writes(server)).toHaveLength(1)
  })
})

describe('V-QS-14・HZ-628（画面の U2）：足す欄に入れると、標準の項目へ導く文までが見えるように送る（見えることは通し試験）', () => {
  const original = Element.prototype.scrollIntoView
  afterEach(() => {
    Element.prototype.scrollIntoView = original
  })
  /** 札の文と足す欄の両方を含む部分を送った回数。 */
  const watch = () => {
    const sent = vi.fn()
    Element.prototype.scrollIntoView = function (this: Element) {
      if (squeeze(this.textContent).includes('標準の項目に書き写します。足した項目の答えは') && this.contains(field(addCard(), '名前'))) sent()
    }
    return sent
  }

  it('名前を打ったとき・キーボードで欄へ移ったときに送る。マウスで押した瞬間には送らない（押している間に欄が動かない）', async () => {
    await open()
    const sent = watch()
    fireEvent.pointerDown(field(addCard(), '名前'))
    field(addCard(), '名前').focus()
    expect(sent, 'マウスで押した瞬間').not.toHaveBeenCalled()
    fireEvent.pointerUp(field(addCard(), '名前'))
    type(addCard(), '名前', '食べ物のアレルギー')
    expect(sent, '名前を打った').toHaveBeenCalledTimes(1)
    within(addCard()).getByRole('combobox', { name: '答えの形' }).focus()
    expect(sent, 'キーボードで移った').toHaveBeenCalledTimes(2)
  })
})

describe('一覧の読みが 401（セキュリティの R1）', () => {
  it('ログインへ戻す処理を呼び、項目がないと読ませない', async () => {
    const server = serveItems({}, standardRows())
    once(server, 'GET', itemsGet, () => problem(401, 'unauthorized'))
    const onUnauthorized = vi.fn()
    render(<Workspace session={asAdmin} patient={null} onUnauthorized={onUnauthorized} onLock={() => undefined} onLogout={async () => undefined} />)
    expect(onUnauthorized).not.toHaveBeenCalled()
    fireEvent.click(await nav().findByRole('button', { name: heading }))
    await waitFor(() => expect(onUnauthorized).toHaveBeenCalledTimes(1))
    expect(mainText()).not.toContain('問診の項目がありません。')
  })
})

describe('フォーカスと、離れる前の確かめ', () => {
  it('［変える］で最初の欄（標準の項目は状態）、［やめる］でその行の［変える］へ戻る', async () => {
    await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    expect(document.activeElement).toBe(field(editor(), '名前'))
    fireEvent.click(button(editor(), 'やめる'))
    await waitFor(() => expect(document.activeElement).toBe(button(row('たばこ'), '変える')))
    fireEvent.click(button(row('主訴'), '変える'))
    expect(document.activeElement).toBe(within(editor()).getByRole('combobox', { name: '状態' }))
  })

  it('応答を待つ間に画面の外へ移っていたら、知らせがフォーカスを奪わない', async () => {
    const server = await open()
    fireEvent.click(button(row('たばこ'), '変える'))
    type(editor(), '並び順', '15')
    const held = holder()
    once(server, 'PUT', /item-tobacco$/, held.hold)
    fireEvent.click(button(editor(), '保存する'))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    const outside = nav().getByRole('button', { name: '検査会社' })
    outside.focus()
    await held.deliver(0, () => reply({ itemId: 'item-tobacco', revision: 2 }))
    await seen('「たばこ」を保存しました（')
    expect(document.activeElement).toBe(outside)
  })

  it('保存していない入力（直す欄・足す欄）があれば、別の画面へ移る前に確かめる。変えていなければ確かめない', async () => {
    await open()
    const leave = () => fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
    fireEvent.click(button(row('主訴'), '変える'))
    state('off')
    leave()
    await screen.findByRole('dialog')
    fireEvent.click(within(screen.getByRole('dialog')).getAllByRole('button').find((b) => b.textContent !== '入力を捨てて移る')!)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    state('on')
    fireEvent.click(button(editor(), 'やめる'))
    fillAdd('運動')
    leave()
    fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByRole('heading', { name: '検査会社', level: 1 })
    fireEvent.click(nav().getByRole('button', { name: heading }))
    await screen.findByRole('region', { name: '標準の項目' })
    fireEvent.click(button(row('主訴'), '変える'))
    leave()
    await screen.findByRole('heading', { name: '検査会社', level: 1 })
  })

  it('同じ行き先をもう一度押しても、書きかけの入力を失わない', async () => {
    await open()
    fillAdd('運動')
    fireEvent.click(nav().getByRole('button', { name: heading }))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(field(addCard(), '名前').value).toBe('運動')
  })

  it('直している間は［項目を足す］を押せず、足す欄に入力があるときだけ理由を出す', async () => {
    await open()
    fillAdd('運動')
    fireEvent.click(button(row('たばこ'), '変える'))
    expect(button(addCard(), '項目を足す').disabled).toBe(true)
    expect(squeeze(addCard().textContent)).toContain('直している項目を保存するか、やめると押せます。')
  })
})

describe('画面Q（17.19 の6）：使わない項目になった入力の、離れる前の確かめと名前', () => {
  const supplement = () => facilityRow('supplement', 'presence', 'サプリメント', 20)
  const openQ = async (answered: boolean) => {
    const row = supplement()
    const server = serveItems({ 'e-1': questionnaire('q-1', answered ? [itemAnswer(row, 'no')] : null) }, [...standardRows(), row])
    show(asClerk)
    await openQuestionnaire('e-1')
    fireEvent.click((await screen.findByRole('group', { name: 'サプリメント' })).querySelectorAll('input[type=radio]')[0]!)
    return server
  }
  const reread = () => fireEvent.click(screen.getAllByRole('button', { name: '読み直す' })[0]!)

  it('保存できない入力（使わない項目）だけが残っていても、離れる前に確かめる。捨てた後は確かめない', async () => {
    const server = await openQ(false)
    server.setActive('item-supplement', false)
    reread()
    await screen.findByRole('button', { name: 'この入力を捨てる' })
    const leave = () => fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
    leave()
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getAllByRole('button').find((b) => !(b.textContent ?? '').includes('捨てて'))!)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    fireEvent.click(screen.getByRole('button', { name: 'この入力を捨てる' }))
    leave()
    await waitFor(() => expect(screen.queryByRole('region', { name: '患者の申告（書き写し）' })).toBeNull())
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('保存済みの答えを直しかけの間に、名前が変わり使わない項目にもなった：欄を書き写したときの名前のまま残し（捨てる操作にしない）、保存した後に、新しい名前で残ったことを知らせる', async () => {
    const server = await openQ(true)
    server.rename('item-supplement', '健康食品')
    server.setActive('item-supplement', false)
    reread()
    await waitFor(() => expect(mainText()).toContain('今は使わない項目です。'))
    expect(screen.queryByRole('button', { name: 'この入力を捨てる' })).toBeNull()
    expect(checked('サプリメント')).toEqual(['あり'])
    fireEvent.click(screen.getByRole('button', { name: '書き写しを保存する' }))
    await seen('「サプリメント」の答えは、「健康食品」という名前で保存されています。紙と見比べてください。')
  })
})
