// #531 測定の項目の設定（画面MS）の、実装で決めた振る舞いの試験（開発担当が書いた。受入テストは measurementItemSettings.acceptance.test.tsx）。
// 中心は、一覧の読み直しと［変える］の欄の重なり（HZ-132）：欄が開いた時の古い値のまま、revision だけが新しくなると、ほかの管理者が変えた範囲を 409 なしで戻してしまう。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { mainText, settle, squeeze } from '../questionnaires/itemsKit.test'
import { holder, once, problem, reply } from '../questionnaires/testkit.test'
import { addCard, edit, editing, field, heading, itemPost, itemPut, itemsGet, listBody, main, notEditing, open, ownRow, press, pressAfterLooking, puts, rowOf, saveButton, select, standardRows, textOf, type, usual, type ItemRow } from './measurementItemsKit.test'

const seen = (text: string) => waitFor(() => expect(mainText()).toContain(squeeze(text)))
const changeButton = async (name: string) => within(await rowOf(name)).getByRole<HTMLButtonElement>('button', { name: '変える' })
const fail = () => problem(500, 'internal-error')

describe('REQ-106・#531（HZ-132）：一覧の読み直しと［変える］の欄が重なっても、古い欄の値を新しい revision で保存しない', () => {
  it('並び順だけを直した欄を開いている間に、別の管理者が範囲を変え、読み直しが届く：触っていない範囲の欄も今の値になり、その範囲と revision を一緒に送る', async () => {
    const server = await open(usual())
    type(await edit('腹囲'), '並び順', '85')
    once(server, 'PUT', itemPut, fail)
    once(server, 'GET', itemsGet, fail)
    press(editing(), '保存する')
    await seen('保存できたか、確かめられませんでした。')
    expect(saveButton(editing()).disabled).toBe(true) // 今の内容を読めるまでは、保存できない
    // UI-6-11：前に読んだ値を「今の値」と出さない。残す表には、古い表示と時刻を添える
    expect(squeeze(editing().textContent)).toContain('今保存されている内容：読み込めていません')
    expect(mainText()).toMatch(/下は、古い表示です（\d\d:\d\d時点）。/)

    server.changeElsewhere('item-waist', { rangeLow: '50.0', rangeHigh: '180.0' })
    press(main(), 'もう一度読み込む')
    await waitFor(() => expect(field(editing(), '範囲の下限').value).toBe('50'))
    expect(field(editing(), '範囲の上限').value).toBe('180')
    expect(field(editing(), '並び順').value).toBe('85')
    await seen('今の内容と見比べて')

    await pressAfterLooking(/^(もう一度)?保存する$/)
    await notEditing()
    expect(puts(server).at(-1)).toMatchObject({ rangeLow: 50, rangeHigh: 180, displayOrder: 85, expectedRevision: 4 })
    expect(server.find('item-waist')).toMatchObject({ rangeLow: '50.0', rangeHigh: '180.0', displayOrder: 85 })
  })

  it.each(['項目を足した', '別の行を保存した'])('%s後の読み直しが届くまで、ほかの行の［変える］は押せない。届いた後に開くと、今の範囲と今の revision を使う', async (operation) => {
    const server = await open(usual())
    const held = holder()
    if (operation === '項目を足した') {
      const card = await addCard()
      type(card, '名前', '足囲')
      select(card, '単位', 'cm')
      select(card, '小数の桁', '小数1桁')
      once(server, 'GET', itemsGet, held.hold)
      press(card, '項目を足す')
    } else {
      type(await edit('脈拍'), '並び順', '35')
      once(server, 'GET', itemsGet, held.hold)
      press(editing(), '保存する')
    }
    await waitFor(() => expect(held.pending).toHaveLength(1))
    server.changeElsewhere('item-waist', { rangeLow: '50.0', rangeHigh: '180.0' })
    const waiting = await changeButton('腹囲')
    expect(waiting.disabled).toBe(true)
    fireEvent.click(waiting)
    expect(screen.queryByRole('group', { name: '「腹囲」を変える' })).toBeNull()

    await held.deliver(0, () => reply(listBody(server.rows)))
    await waitFor(async () => expect((await changeButton('腹囲')).disabled).toBe(false))
    type(await edit('腹囲'), '並び順', '85')
    expect(field(editing(), '範囲の下限').value).toBe('50')
    press(editing(), '保存する')
    await notEditing()
    expect(puts(server).at(-1)).toMatchObject({ rangeLow: 50, rangeHigh: 180, expectedRevision: 4 })
  })

  it('足した後の読み直しに失敗したら、古い一覧からは［変える］を押せない。読み直せたら押せる', async () => {
    const server = await open(usual())
    const card = await addCard()
    type(card, '名前', '足囲')
    select(card, '単位', 'cm')
    select(card, '小数の桁', '小数1桁')
    once(server, 'GET', itemsGet, fail)
    press(card, '項目を足す')
    await seen('「足囲」を足しました')
    await seen('下は、古い表示です')
    expect((await changeButton('腹囲')).disabled).toBe(true)
    press(main(), 'もう一度読み込む')
    await waitFor(async () => expect((await changeButton('腹囲')).disabled).toBe(false))
    expect(await textOf('足囲')).toContain('使っていない')
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: heading, level: 1 }))) // ［もう一度読み込む］は知らせごと消える（UI-7-6）
  })
})

describe('REQ-106・#531（17.5）：最後に変えた職員と日時を、［変える］の欄に出す', () => {
  const lastChange = { changedAt: '2026-12-20T01:30:00Z', changedBy: { staffId: 'staff-kakuu', displayName: '架空 次郎' } }

  it('履歴のある項目だけに出す。409 の後は、先に変えた管理者の名前になる', async () => {
    const rows: ItemRow[] = usual().map((r) => (r.itemId === 'item-waist' ? Object.assign(r, { lastChange }) : Object.assign(r, { lastChange: null })))
    const server = await open(rows)
    const group = await edit('腹囲')
    expect(squeeze(group.textContent)).toContain(squeeze('最後の変更：2026/12/20'))
    expect(group.textContent).toContain('架空 次郎')
    type(group, '並び順', '85')
    server.changeElsewhere('item-waist', { rangeLow: '50.0', lastChange: { ...lastChange, changedBy: { staffId: 'staff-kakuu-2', displayName: '架空 三郎' } } } as Partial<ItemRow>)
    press(group, '保存する')
    await waitFor(() => expect(editing().textContent).toContain('架空 三郎'))
    expect(editing().textContent).not.toContain('架空 次郎')
    press(editing(), 'やめる')
    await notEditing()
    expect((await edit('脈拍')).textContent).not.toContain('最後の変更')
  })
})

describe('REQ-106・#531（17.4、HZ-189）：「使う」に戻せないときの案内は、従えば通るものだけにする', () => {
  it('標準の項目を使っていなくても、標準と同じ名前の医療機関の項目には「そちらを「使わない」に」と案内しない', async () => {
    await open([...standardRows({ body_weight: { active: false } }), ownRow('old', '体重（旧）', 90, { active: false, name: '体 重' })])
    press((await screen.findAllByRole('row')).at(-1)!, '変える')
    expect(editing().getAttribute('aria-label')).toBe('「体 重」を変える')
    select(editing(), '状態', '使う')
    await seen('標準の項目「体重」と同じ名前なので、「使う」に戻せません。')
    expect(mainText()).not.toContain('先に、そちらを')
    expect(saveButton(editing()).disabled).toBe(true)
  })

  it('標準の項目が違う名前になっていて、その名前とぶつかる：標準の項目を使わないにして足し直す道を案内する。そのとおりにすると戻せる', async () => {
    const server = await open([...standardRows({ body_weight: { name: '来院時体重' } }), ownRow('own', '来院時体重', 90, { active: false, unit: 'kg' })])
    const own = () => server.find('item-own')
    const areas = (await screen.findAllByRole('row')).filter((r) => squeeze(r.textContent).includes('来院時体重') && !squeeze(r.textContent).includes('標準'))
    expect(areas).toHaveLength(1)
    press(areas[0]!, '変える')
    select(editing(), '状態', '使う')
    await seen('標準の項目「体重」が、予診の画面で「来院時体重」という名前になっているので、「使う」に戻せません。')
    press(editing(), 'やめる')
    await notEditing()

    select(await edit('体重'), '状態', '使わない')
    press(editing(), '保存する')
    await notEditing()
    const missing = (await screen.findAllByRole('row')).find((r) => squeeze(r.textContent).includes('まだ足していない'))!
    press(missing, '足す')
    await seen('「体重」を足しました')
    await seen('前の「体重」の範囲は引き継がれません。')

    const again = (await screen.findAllByRole('row')).find((r) => squeeze(r.textContent).includes('来院時体重') && !squeeze(r.textContent).includes('標準'))!
    press(again, '変える')
    select(editing(), '状態', '使う')
    press(editing(), '保存する')
    await notEditing()
    expect(own().active).toBe(true)
  })
})

describe('REQ-106・#531（15.9）：足せたか分からない間', () => {
  it('分かるまで、ほかの行の［変える］を止め、離れるときは、まだ分からないことを伝える', async () => {
    const server = await open(usual())
    const card = await addCard()
    type(card, '名前', '足囲')
    select(card, '単位', 'cm')
    select(card, '小数の桁', '小数1桁')
    once(server, 'POST', itemPost, fail)
    press(card, '項目を足す')
    await seen('足せたか、確かめられませんでした。')
    expect((await changeButton('腹囲')).disabled).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: '検査会社' }))
    const dialog = await screen.findByRole('dialog')
    expect(squeeze(dialog.textContent)).toContain(squeeze('「足囲」を足せたか、まだ分かっていません'))
    await settle()
  })
})
