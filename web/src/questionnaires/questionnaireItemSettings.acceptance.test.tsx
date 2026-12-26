// #546（画面QS：問診の項目の設定。管理者。リスクA）の実装前の受入テスト。qa が書いた。
// 設計は docs/specs/questionnaire-intake.md 17.19 の3〜5、確かめの表の V-QS-2・7・8・9・10・14（画面の試験の分だけ。見え方の V-QS-1・2・13 は通し試験で、画面ができてから足す）。
// 防ぐ誤り：標準の「アレルギー」を別の問いの名前に変える・使わないにする（QS-b）、意味の違う名前に気づかずに変える（QS-a）、同じ名前の欄を2つ作る（QS-d）、
// 結果が分からない・ほかの人が先に変えたのに「保存した」「足した」と読む、二重に足す。
// 推測した点（合わせ込んでよい）：札は見本の aria-label（標準の項目・医療機関の項目・項目を足す）の region、直す欄は group「「（名前）」を変える」、選ぶ欄は combobox。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { adminPath, asAdmin, facilityRow, itemReads, itemsBody, mainText, serveItems, settle, squeeze, standardRows, type ItemRow, type ItemServer } from './itemsKit.test'
import { asClerk, asDietitian, asDoctor, asNurse, holder, nav, once, problem, reply, show, type Call } from './testkit.test'

const heading = '問診の項目の設定'
const itemsGet = /^\/api\/questionnaire-items$/
const writes = (server: ItemServer) => server.calls.filter((c) => c.path.startsWith(adminPath) && c.method !== 'GET')
const facility = () => [facilityRow('tobacco', 'presence', 'たばこ', 10), facilityRow('family', 'text', '家族の病気', 20), facilityRow('alcohol', 'presence', 'お酒', 40, { active: false })]

async function open(rows: ItemRow[], who: Session = asAdmin): Promise<ItemServer> {
  const server = serveItems({}, rows)
  show(who)
  await goTo()
  return server
}
async function goTo(): Promise<void> {
  fireEvent.click(await nav().findByRole('button', { name: heading }))
  await screen.findByRole('heading', { name: heading, level: 1 })
  await settle()
}
const card = (name: string) => screen.findByRole('region', { name })
/** 札の中の、名前で始まる行。 */
async function rowOf(cardName: string, item: string): Promise<HTMLElement> {
  const area = await card(cardName)
  return waitFor(() => {
    const found = within(area).getAllByRole('row').filter((r) => squeeze(r.textContent).startsWith(squeeze(item)))
    if (found.length === 0) throw new Error(`「${item}」の行がない：${squeeze(area.textContent)}`)
    return found[0]!
  })
}
/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
function press(where: HTMLElement, name: string): void {
  const button = within(where).getByRole<HTMLButtonElement>('button', { name })
  button.focus()
  fireEvent.click(button)
}
async function edit(cardName: string, item: string): Promise<HTMLElement> {
  press(await rowOf(cardName, item), '変える')
  return screen.findByRole('group', { name: `「${item}」を変える` })
}
const field = (where: HTMLElement, name: string) => within(where).getByRole<HTMLInputElement>('textbox', { name })
const type = (where: HTMLElement, name: string, value: string) => fireEvent.change(field(where, name), { target: { value } })
const select = (where: HTMLElement, name: string, label: string) => {
  const list = within(where).getByRole<HTMLSelectElement>('combobox', { name })
  fireEvent.change(list, { target: { value: within(list).getByRole<HTMLOptionElement>('option', { name: label }).value } })
}
const saveButton = (where: HTMLElement) => within(where).getByRole<HTMLButtonElement>('button', { name: '保存する' })
const same = (where: HTMLElement) => within(where).queryByRole<HTMLInputElement>('checkbox', { name: '聞くことは同じで、言い方だけを直す' })
const seen = (text: string) => waitFor(() => expect(mainText()).toContain(squeeze(text)))
const focusKept = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))
const offline = () => Promise.reject(new TypeError('offline'))
/** サーバーでは済んだが、応答が届かない。 */
const processedOnly = (server: ItemServer) => async (call: Call) => {
  await server.process(call)
  return offline()
}
const itemOf = (server: ItemServer, itemId: string) => server.rows.find((r) => r.itemId === itemId)!

describe('V-QS-7（QS-b）：標準の4つの項目は名前を変えられず、「アレルギー」「服用中の薬」は使わないにできない', () => {
  it('ふつうの状態：書き写しの画面と同じ順で出る。アレルギー・服用中の薬は「いつも使います」だけで操作がなく、主訴・症状が始まった時期の［変える］は状態だけ', async () => {
    const server = await open([...standardRows(), ...facility()])
    expect(itemReads(server)[0]!.query.get('includeInactive')).toBe('true')
    const area = await card('標準の項目')
    await rowOf('標準の項目', 'アレルギー')
    const names = within(area).getAllByRole('row').slice(1).map((r) => squeeze(r.querySelector('th,td')?.textContent))
    expect(names).toEqual(['アレルギー', '服用中の薬', '主訴', '症状が始まった時期'])
    for (const item of ['アレルギー', '服用中の薬']) {
      const row = await rowOf('標準の項目', item)
      expect(squeeze(row.textContent)).toContain('いつも使います')
      expect(within(row).queryAllByRole('button'), item).toEqual([])
    }
    for (const item of ['主訴', '症状が始まった時期']) {
      const group = await edit('標準の項目', item)
      expect(within(group).queryByRole('textbox'), item).toBeNull()
      within(group).getByRole('combobox', { name: '状態' })
      press(group, 'やめる')
    }
    expect(writes(server)).toEqual([])
  })

  it.each([
    ['allergies', 'アレルギー', '書き写せません。診察画面と処方の画面は「未入力」と出ます。', 4],
    ['current_medications', '服用中の薬', '書き写せません。診察画面は「未入力」と出ます。', 3],
  ] as const)('%s が使わない：何が起きているかを出し、［使うに戻す］で、同じ項目を使うに戻す（同じ種類の別の項目を作らない）', async (kind, name, text, displayOrder) => {
    const server = await open(standardRows({ [kind]: { active: false, revision: 5 } }))
    const row = await rowOf('標準の項目', name)
    expect(squeeze(row.textContent)).toContain('使わない')
    expect(squeeze(row.textContent)).toContain(text)
    expect(screen.queryByRole('button', { name: '標準の4つの項目を足す' })).toBeNull() // V-QS-8 と同じ理由（HZ-624）
    press(row, '使うに戻す')
    await waitFor(() => expect(itemOf(server, `item-${kind}`).active).toBe(true))
    expect(writes(server).map((c) => [c.method, c.path, c.body])).toEqual([['PUT', `${adminPath}/item-${kind}`, { name, displayOrder, active: true, expectedRevision: 5 }]])
    await waitFor(async () => expect(squeeze((await rowOf('標準の項目', name)).textContent)).toContain('いつも使います'))
  })

  it('名前が決まった名前と違う：今の名前と、その間の答えの扱いを出し、［標準の名前に戻す］は名前だけを戻す（並び順と状態は変えない）', async () => {
    const server = await open(standardRows({ allergies: { name: '花粉症', displayOrder: 7, revision: 2 } }))
    const row = await rowOf('標準の項目', 'アレルギー')
    for (const text of ['書き写しの画面での名前：花粉症', 'この名前の間に書き写した答えは、戻した後も「アレルギー」の答えとして残ります。']) expect(squeeze(row.textContent)).toContain(squeeze(text))
    press(row, '標準の名前に戻す')
    await waitFor(() => expect(itemOf(server, 'item-allergies').name).toBe('アレルギー'))
    expect(writes(server).map((c) => c.body)).toEqual([{ name: 'アレルギー', displayOrder: 7, active: true, expectedRevision: 2 }])
    await waitFor(() => expect(mainText()).not.toContain('花粉症'))
  })

  it.each([['allergies', 'アレルギー'], ['current_medications', '服用中の薬']] as const)('%s が使わない、かつ別の名前（臨床安全 R2）：名前を先に戻させ、違う名前のまま使うに戻せない', async (kind, name) => {
    const server = await open(standardRows({ [kind]: { name: '花粉症', active: false, revision: 3 } }))
    let row = await rowOf('標準の項目', name)
    expect(within(row).queryByRole('button', { name: '使うに戻す' })).toBeNull()
    for (const text of ['使わない', '書き写しの画面での名前：花粉症', '標準の名前に戻すと、使うに戻せます。']) expect(squeeze(row.textContent)).toContain(text)
    press(row, '標準の名前に戻す')
    await waitFor(() => expect(itemOf(server, `item-${kind}`)).toMatchObject({ name, active: false }))
    row = await waitFor(async () => {
      const now = await rowOf('標準の項目', name)
      within(now).getByRole('button', { name: '使うに戻す' })
      return now
    })
    expect(squeeze(row.textContent)).not.toContain('花粉症')
    press(row, '使うに戻す')
    await waitFor(() => expect(itemOf(server, `item-${kind}`)).toMatchObject({ name, active: true }))
    // どの時点でも、違う名前のまま使う状態にしていない
    expect(writes(server).map((c) => [c.body.name, c.body.active])).toEqual([[name, false], [name, true]])
  })

  // 名前・形・並び順は、サーバーの StandardItems と同じ（画面の設計のコメント 8079148432 の2）
  it.each([
    ['chief_complaint', '主訴', 'text', 1], ['onset', '症状が始まった時期', 'text', 2], ['current_medications', '服用中の薬', 'presence', 3], ['allergies', 'アレルギー', 'presence', 4],
  ] as const)('標準の種類（%s）の行がない：「まだ足していない」と［足す］で、決まった名前・形・種類・並び順の項目を1つだけ足す', async (kind, name, form, displayOrder) => {
    const server = await open(standardRows({ [kind]: null }))
    const row = await rowOf('標準の項目', name)
    expect(squeeze(row.textContent)).toContain('まだ足していない')
    press(row, '足す')
    await waitFor(() => expect(writes(server)).toHaveLength(1))
    expect(writes(server)[0]).toMatchObject({ method: 'POST', path: adminPath, body: { name, kind: form, standardKind: kind, code: kind, displayOrder } })
    await waitFor(async () => expect(squeeze((await rowOf('標準の項目', name)).textContent)).not.toContain('まだ足していない'))
    if (form === 'presence') expect(squeeze((await rowOf('標準の項目', name)).textContent)).toContain('いつも使います')
    expect(server.rows.filter((r) => r.standardKind === kind)).toHaveLength(1)
  })

  const optional = [
    ['chief_complaint', '主訴', 'これから書き写す問診に、欄が出ません。診察画面の「主訴（申告）」は、書き写していない問診では「未入力」と出ます。'],
    ['onset', '症状が始まった時期', 'これから書き写す問診に、欄が出ません。'],
  ] as const
  const buttonsOf = (row: HTMLElement) => within(row).getAllByRole('button').map((b) => b.textContent)
  it.each(optional)('%s も、使わない・別の名前・その両方のとき、次に進む操作を1つだけ置き、［変える］を出さない。両方なら名前を先に戻させる（実装前の確かめの臨床安全の点1）', async (kind, name, text) => {
    await open(standardRows({ [kind]: { active: false } }))
    let row = await rowOf('標準の項目', name)
    expect(squeeze(row.textContent)).toContain(text)
    expect(buttonsOf(row)).toEqual(['使うに戻す'])
    cleanup()

    await open(standardRows({ [kind]: { name: '花粉症' } }))
    row = await rowOf('標準の項目', name)
    expect(squeeze(row.textContent)).toContain('書き写しの画面での名前：花粉症')
    expect(buttonsOf(row)).toEqual(['標準の名前に戻す'])
    cleanup()

    const server = await open(standardRows({ [kind]: { name: '花粉症', active: false } }))
    row = await rowOf('標準の項目', name)
    expect(squeeze(row.textContent)).toContain('標準の名前に戻すと、使うに戻せます。')
    expect(buttonsOf(row)).toEqual(['標準の名前に戻す'])
    press(row, '標準の名前に戻す')
    await waitFor(async () => expect(buttonsOf(await rowOf('標準の項目', name))).toEqual(['使うに戻す']))
    press(await rowOf('標準の項目', name), '使うに戻す')
    await waitFor(async () => expect(buttonsOf(await rowOf('標準の項目', name))).toEqual(['変える']))
    // どの時点でも、違う名前のまま使う状態にしていない
    expect(writes(server).map((c) => [c.body.name, c.body.active])).toEqual([[name, false], [name, true]])
  })

  it('主訴の状態を直している間に別の名前になり、保存が 409：直す欄を閉じて［標準の名前に戻す］だけを出す（違う名前のまま保存させない）', async () => {
    const server = await open(standardRows())
    const group = await edit('標準の項目', '主訴')
    select(group, '状態', '使わない')
    server.rename('item-chief_complaint', '花粉症')
    fireEvent.click(saveButton(group))
    await seen('「主訴」は、開いた後に名前が変更されていました。今の状態は「使う」です。先に［標準の名前に戻す］を押してください。')
    expect(screen.queryByRole('group', { name: /を変える$/ })).toBeNull()
    expect(buttonsOf(await rowOf('標準の項目', '主訴'))).toEqual(['標準の名前に戻す'])
    expect(writes(server)).toHaveLength(1)
    await focusKept()
  })

  it('同じ標準の種類の項目が2つ：使うものを上に出し、使わないものには操作を置かない（HZ-624）', async () => {
    await open([...standardRows({ allergies: { active: false } }), { ...standardRows()[3]!, itemId: 'item-allergies2', code: 'allergies_2', displayOrder: 5 }])
    await rowOf('標準の項目', 'アレルギー')
    const rows = within(await card('標準の項目')).getAllByRole('row').filter((r) => squeeze(r.textContent).startsWith('アレルギー'))
    expect(rows).toHaveLength(2)
    expect(squeeze(rows[0]!.textContent)).toContain('いつも使います')
    expect(squeeze(rows[1]!.textContent)).toContain('使わない')
    expect(rows.flatMap((r) => within(r).queryAllByRole('button'))).toEqual([])
  })
})

describe('V-QS-8：［標準の4つの項目を足す］は、項目が1つもないときだけ出す（同じ種類の項目を2つ作らない。HZ-624）', () => {
  it('0件：何が起きるかと足す操作だけを出す。押すと4つが並び、項目を足す札が出る', async () => {
    const server = await open([])
    await seen('問診の項目がありません。足すまで、問診の画像と自由記述だけを残せます。診察画面のアレルギー・服用中の薬・主訴（申告）は「未入力」と出ます。')
    for (const name of ['標準の項目', '医療機関の項目', '項目を足す']) expect(screen.queryByRole('region', { name }), name).toBeNull()
    press(screen.getByRole('main'), '標準の4つの項目を足す')
    await rowOf('標準の項目', 'アレルギー')
    await card('項目を足す')
    await seen('標準の項目を足しました（')
    expect(writes(server).map((c) => [c.method, c.path])).toEqual([['POST', `${adminPath}/standard`]])
    await focusKept()
  })

  it('標準の「主訴」だけが使わない：出さない', async () => {
    await open(standardRows({ chief_complaint: { active: false } }))
    await rowOf('標準の項目', '主訴')
    expect(screen.queryByRole('button', { name: '標準の4つの項目を足す' })).toBeNull()
  })

  it('読み込めないときは、「項目がない」と読ませず、足す操作を出さない。［もう一度読み込む］で読める', async () => {
    const server = serveItems({}, standardRows())
    once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
    show(asAdmin)
    await goTo()
    await seen('問診の項目を読み込めませんでした（項目がないのではありません）。')
    expect(mainText()).not.toContain('問診の項目がありません')
    expect(screen.queryByRole('button', { name: '標準の4つの項目を足す' })).toBeNull()
    press(screen.getByRole('main'), 'もう一度読み込む')
    await rowOf('標準の項目', 'アレルギー')
    expect(mainText()).not.toContain('読み込めませんでした')
  })
})

describe('V-QS-2（見え方は通し試験）・QS-a：医療機関の項目の名前を変えるときは、何が起きるかを出し、聞くことが同じだと確かめるまで保存できない', () => {
  it('3つの文とチェックが出て、チェックなしでは送れない。名前を書き換え直すとチェックが外れる。保存すると、画面に出した revision で全部の項目を送る', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await edit('医療機関の項目', 'たばこ')
    expect(saveButton(group).disabled).toBe(true) // 何も変えていない
    expect(same(group)).toBeNull()
    type(group, '名前', 'たばこを吸うか')
    for (const text of [
      '名前を「たばこ」から「たばこを吸うか」に変えます。',
      '今までに書き写した答えも、書き写しの欄では新しい名前で出ます。その問診を次に保存すると、新しい名前で残ります。',
      '違うことを聞くときは、名前を変えずに、この項目を「使わない」にして、新しい項目を足してください。',
      '上の欄にチェックを入れると［保存する］を押せます。',
    ]) expect(squeeze(group.textContent), text).toContain(text)
    expect(saveButton(group).disabled).toBe(true)
    fireEvent.keyDown(field(group, '名前'), { key: 'Enter' }) // Enter でも送らない
    fireEvent.click(same(group)!)
    expect(saveButton(group).disabled).toBe(false)
    type(group, '名前', 'お酒を飲むか')
    expect(same(group)!.checked).toBe(false)
    expect(saveButton(group).disabled).toBe(true)
    await settle()
    expect(writes(server)).toEqual([])
    fireEvent.click(same(group)!)
    fireEvent.click(saveButton(group))
    await seen('「お酒を飲むか」を保存しました（')
    expect(writes(server).map((c) => [c.method, c.path, c.body])).toEqual([['PUT', `${adminPath}/item-tobacco`, { name: 'お酒を飲むか', displayOrder: 10, active: true, expectedRevision: 1 }]])
    await focusKept()
  })

  it('名前を元に戻したら、チェックを求めず、変えていないので保存できない。並び順だけの変更にもチェックを求めない', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '名前', 'お酒')
    type(group, '名前', 'たばこ')
    expect(same(group)).toBeNull()
    expect(saveButton(group).disabled).toBe(true)
    type(group, '並び順', '15')
    expect(same(group)).toBeNull()
    fireEvent.click(saveButton(group))
    await waitFor(() => expect(writes(server).map((c) => c.body)).toEqual([{ name: 'たばこ', displayOrder: 15, active: true, expectedRevision: 1 }]))
  })

  it('直している間は、ほかの行の［変える］を押せない（どの項目を直しているかを取り違えない）', async () => {
    await open([...standardRows(), ...facility()])
    await edit('医療機関の項目', 'たばこ')
    for (const [cardName, item] of [['標準の項目', '主訴'], ['医療機関の項目', '家族の病気'], ['医療機関の項目', 'お酒']] as const)
      expect(within(await rowOf(cardName, item)).getByRole<HTMLButtonElement>('button', { name: '変える' }).disabled, item).toBe(true)
  })
})

describe('使う／使わない（17.19 の3・4）：確かめの窓を出さず、選んだときに同じ場所へ何が起きるかを出す', () => {
  it.each([
    ['医療機関の項目', 'たばこ', 'item-tobacco', { name: 'たばこ', displayOrder: 10 }, []],
    ['標準の項目', '主訴', 'item-chief_complaint', { name: '主訴', displayOrder: 1 }, ['診察画面の「主訴（申告）」は、書き写していない問診では「未入力」と出続けます。']],
  ] as const)('%s「%s」を使わないにする', async (cardName, item, itemId, kept, more) => {
    const server = await open([...standardRows(), ...facility()])
    const group = await edit(cardName, item)
    select(group, '状態', '使わない')
    for (const text of [`これから書き写す問診に、「${item}」の欄が出なくなります。`, '書き写した答えは消えません。「使う」に戻せます。', ...more]) expect(squeeze(group.textContent)).toContain(text)
    fireEvent.click(saveButton(group))
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(itemOf(server, itemId).active).toBe(false))
    expect(writes(server).map((c) => c.body)).toEqual([{ ...kept, active: false, expectedRevision: 1 }])
    await waitFor(async () => expect(squeeze((await rowOf(cardName, item)).textContent)).toContain('使わない'))
  })
})

describe('入力が不正（17.19 の3・5。QS-d）：送らずに、理由を欄に出す', () => {
  const add = async () => card('項目を足す')
  const tryAdd = async (name: string, order = '50', kind: string | null = 'あり・なし・分からない') => {
    const where = await add()
    type(where, '名前', name)
    if (kind !== null) select(where, '答えの形', kind)
    type(where, '並び順', order)
    const button = within(where).getByRole<HTMLButtonElement>('button', { name: '項目を足す' })
    fireEvent.click(button)
    fireEvent.blur(field(where, '名前'))
    await settle()
    return where
  }
  const taken = '同じ名前の項目があります。別の名前を入れてください。'
  const takenInactive = '同じ名前の項目があります（使わない）。その項目を「使う」に戻すか、別の名前を入れてください。'
  const invisible = '名前に、目に見えない文字が入っています。名前を消して、手で入れ直してください。'
  it.each([
    // 見えない文字の違いだけの名前は、同じ名前の欄が2つ並んで見える（PR #1218 のセキュリティ R2。文は画面の設計のコメント 8079148432 の3）
    ['見えない文字（ゼロ幅の空白）が入っている', 'たば\u200bこ', '50', invisible],
    ['見えない文字（文字の向きを変える印）が入っている', '運動\u202e', '50', invisible],
    ['見えない文字だけ', '\u200b\u200b', '50', invisible],
    ['長い（41文字）', 'あ'.repeat(41), '50', '名前は40文字までで入れてください（今41文字）。'],
    ['同じ名前', 'たばこ', '50', taken],
    ['同じ名前（前後の空白）', '　たばこ ', '50', taken],
    ['同じ名前（半角と全角）', 'ＢＭＩ', '50', taken],
    ['使わない項目と同じ名前', 'お酒', '50', takenInactive],
    ['標準の項目と同じ名前', 'アレルギー', '50', taken],
    ['並び順が範囲の外', '運動', '10000', '並び順は0〜9999の数字で入れてください（例：20）。'],
    ['並び順が数字でない', '運動', '上', '並び順は0〜9999の数字で入れてください（例：20）。'],
  ])('足す：%s', async (_, name, order, message) => {
    const server = await open([...standardRows(), ...facility(), facilityRow('bmi', 'text', 'BMI', 60)])
    const where = await tryAdd(name, order)
    await waitFor(() => expect(squeeze(where.textContent)).toContain(message))
    expect(writes(server)).toEqual([])
    expect(field(where, '名前').value).toBe(name)
  })

  it.each([
    ['名前が空白だけ', '　', 'あり・なし・分からない'],
    ['答えの形を選んでいない', '運動', null],
  ])('足す：%s（送らないことだけを見る）', async (_, name, kind) => {
    const server = await open([...standardRows(), ...facility()])
    await tryAdd(name, '50', kind)
    expect(writes(server)).toEqual([])
  })

  it('直すときも、ほかの項目（使わないもの・標準の4つ）と同じ名前は断る。自分の名前とは比べない', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await edit('医療機関の項目', 'たばこ')
    for (const [name, message] of [['家族の病気', taken], ['お酒', takenInactive], ['服用中の薬', taken]] as const) {
      type(group, '名前', name)
      if (same(group) !== null) fireEvent.click(same(group)!)
      if (!saveButton(group).disabled) fireEvent.click(saveButton(group))
      await waitFor(() => expect(squeeze(group.textContent), name).toContain(message))
    }
    type(group, '名前', 'たばこ')
    type(group, '並び順', '15')
    expect(squeeze(group.textContent)).not.toContain('同じ名前の項目があります')
    expect(writes(server)).toEqual([])
  })
})

describe('直すときの見えない文字（画面の設計のコメント 8079148432 の3）', () => {
  it('見えない文字を入れると、押す前から理由を出し、名前の注意とチェックを出さず、押しても送らない', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '名前', 'たば\u200bこ')
    expect(squeeze(group.textContent)).toContain('名前に、目に見えない文字が入っています。名前を消して、手で入れ直してください。')
    expect(same(group)).toBeNull()
    expect(squeeze(group.textContent)).not.toContain('に変えます。')
    fireEvent.click(saveButton(group))
    await settle()
    expect(writes(server)).toEqual([])
    expect(document.activeElement).toBe(field(group, '名前'))
  })

  it('前から見えない文字のある項目は、名前に触らなければ、並び順だけを保存できる。その横に、見た目が同じ名前は足させない', async () => {
    const name = 'たば\u200bこ'
    const server = await open([...standardRows(), facilityRow('tobacco', 'presence', name, 10)])
    const where = await card('項目を足す')
    type(where, '名前', 'たばこ')
    select(where, '答えの形', '文')
    press(where, '項目を足す')
    expect(squeeze(where.textContent)).toContain('同じ名前の項目があります。')
    const group = await edit('医療機関の項目', name)
    type(group, '並び順', '15')
    expect(squeeze(group.textContent)).not.toContain('目に見えない文字')
    fireEvent.click(saveButton(group))
    await waitFor(() => expect(writes(server).map((c) => c.body)).toEqual([{ name, displayOrder: 15, active: true, expectedRevision: 1 }]))
  })
})

describe('V-QS-14（QS-c）：名前に「アレルギー」「薬」があると、標準の項目へ書き写すことを欄の下に出す。止めない', () => {
  const text = 'アレルギーと服用中の薬は、標準の項目に書き写します。'
  /** 札に前からある安全の文（同じ書き出し）を除いて、欄の下の文だけを数える。 */
  const hints = (where: HTMLElement) => squeeze(where.textContent).split(text).length - 1
  it.each([['食べ物のアレルギー', true], ['飲んでいる薬', true], ['家族の体質', false]] as const)('「%s」（出る：%s）', async (name, shown) => {
    const server = await open([...standardRows(), ...facility()])
    const where = await card('項目を足す')
    const base = hints(where)
    type(where, '名前', name)
    expect(hints(where) - base).toBe(shown ? 1 : 0)
    select(where, '答えの形', '文')
    press(where, '項目を足す')
    await seen(`「${name}」を足しました（`)
    expect(writes(server)).toHaveLength(1)

    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '名前', `${name}2`)
    expect(hints(group)).toBe(shown ? 1 : 0)
    fireEvent.click(same(group)!)
    expect(saveButton(group).disabled).toBe(false)
  })
})

describe('V-QS-9：ほかの人が先に変えた・結果が分からないとき、入力を残し、読み直した今の内容と合うことだけを言う', () => {
  const rename = async (name: string) => {
    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '名前', name)
    fireEvent.click(same(group)!)
    return group
  }
  const editing = () => screen.getByRole('group', { name: /を変える$/ })
  const changedText = 'この項目は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。'

  it('409（別の人が先に変えた）：触った欄は入力を残して今の内容を添え、触っていない欄は今の内容に替え、チェックを外す。次は新しい revision で送る', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    Object.assign(itemOf(server, 'item-tobacco'), { name: '喫煙', displayOrder: 15, revision: 2 })
    fireEvent.click(saveButton(group))
    await seen(changedText)
    expect(field(editing(), '名前').value).toBe('たばこを吸うか')
    expect(squeeze(editing().textContent)).toContain('今保存されている内容：喫煙')
    expect(field(editing(), '並び順').value).toBe('15')
    expect(same(editing())!.checked).toBe(false)
    expect(squeeze(editing().textContent)).toContain('名前を「喫煙」から「たばこを吸うか」に変えます。')
    expect(saveButton(editing()).disabled).toBe(true)
    expect(writes(server)).toHaveLength(1) // 自動で送り直さない
    await focusKept()
    fireEvent.click(same(editing())!)
    fireEvent.click(saveButton(editing()))
    await seen('「たばこを吸うか」を保存しました（')
    expect(writes(server).at(-1)!.body).toEqual({ name: 'たばこを吸うか', displayOrder: 15, active: true, expectedRevision: 2 })
  })

  it('409 の後、今の内容が入力と同じ：「まだ保存していません」と書かず、今の内容を書いて直す欄を閉じる（PR #1218 のコード R1。文は画面の設計のコメント 8079148432 の1）', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    server.rename('item-tobacco', 'たばこを吸うか')
    fireEvent.click(saveButton(group))
    await waitFor(() => expect(itemReads(server).length).toBeGreaterThan(1))
    await settle()
    expect(mainText()).not.toContain('まだ保存していません')
    expect(writes(server)).toHaveLength(1)
    await seen('「たばこを吸うか」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。')
    await seen('今の内容：名前「たばこを吸うか」、並び順 10、「使う」。')
    expect(screen.queryByRole('group', { name: /を変える$/ })).toBeNull()
    expect(mainText()).not.toContain('を保存しました')
    await focusKept()
  })

  it('409 の後、名前は入力と同じだが、触っていない状態が「使わない」に変わっていた：直す欄を閉じるので、今の状態を書く', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    Object.assign(itemOf(server, 'item-tobacco'), { name: 'たばこを吸うか', active: false, revision: 2 })
    fireEvent.click(saveButton(group))
    await seen('今の内容：名前「たばこを吸うか」、並び順 10、「使わない」。')
    expect(screen.queryByRole('group', { name: /を変える$/ })).toBeNull()
    expect(writes(server)).toHaveLength(1)
  })

  it('直しの応答が届かず、届いていた：読み直した内容で「入力した内容になっています」と伝える', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    once(server, 'PUT', /item-tobacco$/, processedOnly(server))
    fireEvent.click(saveButton(group))
    await seen('「たばこを吸うか」は、入力した内容になっています。')
    expect(mainText()).not.toContain('まだ変わっていません')
    expect(writes(server)).toHaveLength(1)
  })

  it('直しの応答が届かず、届いていない：入力を残して「まだ変わっていません」。もう一度の保存は同じ revision で1回だけ', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    once(server, 'PUT', /item-tobacco$/, offline)
    fireEvent.click(saveButton(group))
    await seen('保存できたか、確かめられませんでした。項目を読み直したところ、まだ変わっていません。入力は残っています。もう一度［保存する］を押してください。')
    expect(field(editing(), '名前').value).toBe('たばこを吸うか')
    if (!same(editing())!.checked) fireEvent.click(same(editing())!)
    fireEvent.click(saveButton(editing()))
    await seen('「たばこを吸うか」を保存しました（')
    expect(writes(server).map((c) => c.body.expectedRevision)).toEqual([1, 1])
  })

  it('直しの応答が届かず、別の人が違う内容に変えていた：409 と同じ扱い（保存したと書かない）', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    once(server, 'PUT', /item-tobacco$/, () => {
      server.rename('item-tobacco', '喫煙')
      return offline()
    })
    fireEvent.click(saveButton(group))
    await seen(changedText)
    expect(squeeze(editing().textContent)).toContain('今保存されている内容：喫煙')
    expect(mainText()).not.toContain('入力した内容になっています')
  })

  it('直しの応答が届かず、読み直しもできない：保存したともしていないとも書かず、入力を残す', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    once(server, 'PUT', /item-tobacco$/, processedOnly(server))
    once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
    fireEvent.click(saveButton(group))
    await seen('保存できたか、確かめられませんでした。入力は残っています。［もう一度読み込む］を押して確かめてください。')
    expect(field(editing(), '名前').value).toBe('たばこを吸うか')
    expect(mainText()).not.toContain('まだ変わっていません')
  })

  const fill = async (name: string) => {
    const where = await card('項目を足す')
    type(where, '名前', name)
    select(where, '答えの形', '文')
    return where
  }

  it('足す：項目の符号を画面が作り、並び順の始めは「使わない」も含めた最大＋10。2度押しでも1回だけ送る', async () => {
    const server = await open([...standardRows(), ...facility()])
    const where = await fill('運動')
    expect(field(where, '並び順').value).toBe('50')
    const button = within(where).getByRole<HTMLButtonElement>('button', { name: '項目を足す' })
    fireEvent.click(button)
    fireEvent.click(button)
    await seen('「運動」を足しました（')
    expect(writes(server)).toHaveLength(1)
    expect(writes(server)[0]!.body).toMatchObject({ name: '運動', kind: 'text', displayOrder: 50, code: expect.stringMatching(/^item_[0-9a-f]{32}$/) })
    expect(writes(server)[0]!.body.standardKind ?? null).toBeNull()
    await rowOf('医療機関の項目', '運動')
    await focusKept()
  })

  it('足す応答が届かず、届いていた：同じ符号の項目があるので「足しました」。もう一度足させない', async () => {
    const server = await open([...standardRows(), ...facility()])
    const where = await fill('運動')
    once(server, 'POST', /questionnaire-items$/, processedOnly(server))
    press(where, '項目を足す')
    await seen('「運動」を足しました')
    expect(mainText()).not.toContain('まだ足されていません')
    expect(server.rows.filter((r) => r.name === '運動')).toHaveLength(1)
    expect(field(await card('項目を足す'), '名前').value).toBe('')
  })

  it('足す応答が届かず、届いていない：入力を残し、もう一度押すと同じ符号で送る', async () => {
    const server = await open([...standardRows(), ...facility()])
    const where = await fill('運動')
    once(server, 'POST', /questionnaire-items$/, offline)
    press(where, '項目を足す')
    await seen('まだ足されていません。入力は残っています。もう一度［項目を足す］を押してください。')
    press(await card('項目を足す'), '項目を足す')
    await seen('「運動」を足しました（')
    const codes = writes(server).map((c) => c.body.code)
    expect(codes).toHaveLength(2)
    expect(codes[1]).toBe(codes[0])
  })

  it('足す送り直しが、遅れて届いた最初の要求とぶつかって 409 questionnaire-item-conflict：読み直して「足しました」とし、項目は1つ', async () => {
    const server = await open([...standardRows(), ...facility()])
    const where = await fill('運動')
    let late: Call | null = null
    once(server, 'POST', /questionnaire-items$/, (call) => {
      late = call
      return offline()
    })
    press(where, '項目を足す')
    await seen('まだ足されていません。')
    await server.process(late!)
    press(await card('項目を足す'), '項目を足す')
    await seen('「運動」を足しました')
    expect(mainText()).not.toContain('何も変えていません')
    expect(server.rows.filter((r) => r.name === '運動')).toHaveLength(1)
  })

  it('標準の項目を戻す・足すが 409 questionnaire-item-conflict：一覧を読み直し、何も変えていないと書く', async () => {
    const server = await open(standardRows({ allergies: { active: false } }))
    const row = await rowOf('標準の項目', 'アレルギー')
    server.rows.push({ ...standardRows()[3]!, itemId: 'item-allergies2', code: 'allergies_2' })
    press(row, '使うに戻す')
    await seen('同じ種類の項目が、先に足されたか、使うに戻されています。何も変えていません。')
    expect(server.rows.filter((r) => r.standardKind === 'allergies' && r.active)).toHaveLength(1)
    await waitFor(async () => expect(squeeze((await rowOf('標準の項目', 'アレルギー')).textContent)).toContain('いつも使います'))
  })

  it.each([
    ['400', () => problem(400, 'questionnaire-item-invalid'), '入力を確かめて、もう一度［保存する］を押してください。'],
    ['404', () => problem(404, 'not-found'), 'この項目が見つかりません。［もう一度読み込む］を押してください。'],
  ])('直しが %s：保存していないことと、入力が残ることを書く', async (_, answer, next) => {
    const server = await open([...standardRows(), ...facility()])
    const group = await rename('たばこを吸うか')
    once(server, 'PUT', /item-tobacco$/, answer)
    fireEvent.click(saveButton(group))
    await seen('保存していません。入力は残っています。')
    await seen(next)
    expect(field(editing(), '名前').value).toBe('たばこを吸うか')
    expect(mainText()).not.toContain('を保存しました')
  })

  it('一覧の読みが追い越されても、遅れて届いた古い一覧で戻さない（PR #1218 のセキュリティ R4）', async () => {
    const server = await open([...standardRows(), ...facility()])
    const old = itemsBody(server.rows, true)
    const held = holder()
    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '並び順', '15')
    once(server, 'GET', itemsGet, held.hold) // 保存の後の読み直しを止める
    fireEvent.click(saveButton(group))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    // 画面を出て入り直すと、新しい読みが先に届く
    fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
    const discard = screen.queryByRole('button', { name: '入力を捨てて移る' })
    if (discard !== null) fireEvent.click(discard)
    await settle()
    await goTo()
    await waitFor(async () => expect(squeeze((await rowOf('医療機関の項目', 'たばこ')).textContent)).toContain('15'))
    await held.deliver(0, () => reply(old))
    expect(squeeze((await rowOf('医療機関の項目', 'たばこ')).textContent)).toContain('15')
  })
})

describe('V-QS-10・権限がない（許可はサーバー。口を直接呼んだときの 403 は Issue546QuestionnaireItemPermissionTests）', () => {
  it.each([['医師', asDoctor], ['看護師', asNurse], ['医事職員', asClerk], ['管理栄養士', asDietitian]])('%s の左の列に出ない', async (_, who) => {
    const server = serveItems({}, standardRows())
    show(who)
    await settle(100)
    expect(nav().queryByRole('button', { name: heading })).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('対：管理者には出る。設定を読むだけの職員には、変える操作と「項目を足す」の札を出さず、だれが変えられるかを書く', async () => {
    await open([...standardRows({ allergies: { active: false } }), ...facility()])
    await rowOf('医療機関の項目', 'たばこ')
    cleanup()
    await open([...standardRows({ allergies: { active: false } }), ...facility()], { ...asAdmin, permissions: ['settings.read'] })
    await rowOf('医療機関の項目', 'たばこ')
    expect(screen.queryByRole('region', { name: '項目を足す' })).toBeNull()
    for (const name of ['変える', '使うに戻す', '足す', '項目を足す']) expect(screen.queryAllByRole('button', { name }), name).toEqual([])
    expect(mainText()).toContain('変えられるのは、設定を変える権限のある管理者です。')
  })

  it('保存が 403：権限がないと書き、保存したと書かない', async () => {
    const server = await open([...standardRows(), ...facility()])
    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '並び順', '15')
    once(server, 'PUT', /item-tobacco$/, () => problem(403, 'forbidden'))
    fireEvent.click(saveButton(group))
    await seen('この操作の権限がありません。必要なら管理者に頼んでください。')
    expect(mainText()).not.toContain('を保存しました')
  })

  it('［やめる］の後のフォーカスは、その行の［変える］。409 の後も body に落ちない', async () => {
    const server = await open([...standardRows(), ...facility()])
    let group = await edit('医療機関の項目', 'たばこ')
    press(group, 'やめる')
    const button = within(await rowOf('医療機関の項目', 'たばこ')).getByRole('button', { name: '変える' })
    await waitFor(() => expect(document.activeElement).toBe(button))
    group = await edit('医療機関の項目', 'たばこ')
    type(group, '並び順', '15')
    server.rename('item-tobacco', '喫煙')
    saveButton(group).focus()
    fireEvent.click(saveButton(group))
    await seen('この項目は、開いた後に変更されていました。')
    await focusKept()
  })

  it('保存していない入力のまま別の画面へ移ろうとすると、確かめる（UI-3-8 と同じ仕組み）', async () => {
    await open([...standardRows(), ...facility()])
    const group = await edit('医療機関の項目', 'たばこ')
    type(group, '並び順', '15')
    fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
    const dialog = await screen.findByRole('dialog')
    expect(squeeze(dialog.textContent)).toContain('保存していない入力')
    expect(field(screen.getByRole('group', { name: '「たばこ」を変える', hidden: true }), '並び順').value).toBe('15')
  })
})
