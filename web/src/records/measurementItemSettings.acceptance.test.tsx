// #531（測定の項目の設定の画面MS。管理者。リスクA。REQ-106 の1・3）の実装前の受入テスト。qa が書いた。
// 設計は docs/specs/preinterview.md 15.8・15.9・17.4、確かめの表の V-MS-1・4・5・6（画面の試験の分だけ。見え方の V-MS-1・2 と、予診での効き方の V-MS-3 は web/e2e/measurement-items.e2e.ts）。
// 防ぐ誤り：測定の項目の名前を変えて過去の値の意味を変える（HZ-188）、同じ名前の欄を2つ並べる（HZ-189）、確かめの範囲を気づかずに失う・別の範囲にする（HZ-132）、
// 使わない項目を指したままの文書の様式に気づかない（HZ-190）、ほかの管理者の変更を見ずに上書きする、結果が分からないのに「保存した」と読む、項目を二重に足す。
// 推測した点（合わせ込んでよい）：札は見本の aria-label（測定の項目・項目を足す）の region、直す欄は group「「（名前）」を変える」、選ぶ欄は combobox、
// 足した後の完了の文「「（名前）」を足しました」（設計メモは「変える」の文だけを決めている。問診の項目の設定と同じ形にした）。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { asAdmin, mainText, mulberry32, settle, squeeze } from '../questionnaires/itemsKit.test'
import { asClerk, asDietitian, asDoctor, asNurse, holder, nav, once, problem, reply, show, type Json } from '../questionnaires/testkit.test'
import {
  addCard, adminPath, edit, editing, field, goTo, heading, itemPost, itemPut, itemsGet, listBody, locked, lookKey, main, notEditing, offline, open, ownRow, pick, press, pressAfterLooking, processedOnly, puts, rowOf, rowsNamed, saveButton,
  saveName, select, serveItems, standardRows, standards, table, textOf, tryPress, type, usual, writes, type ItemServer,
} from './measurementItemsKit.test'

const seen = (text: string) => waitFor(() => expect(mainText()).toContain(squeeze(text)))
const says = (el: HTMLElement, text: string) => waitFor(() => expect(squeeze(el.textContent)).toContain(squeeze(text)))
const unsaid = (text: string) => expect(mainText()).not.toContain(squeeze(text))
const focusKept = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))
const focusOnChange = (name: string) => waitFor(async () => expect(document.activeElement).toBe(within(await rowOf(name)).getByRole('button', { name: '変える' })))
/** 完了・注意の知らせ（読み上げの役割のあるもの）の文字。 */
const notices = () => squeeze([...document.querySelectorAll('[role="status"],[role="alert"]')].map((e) => e.textContent).join(' '))
const sevenButton = () => screen.queryByRole('button', { name: '標準の7つの項目を足す' })
const inUse = '同じ名前の項目を使っています。先に、そちらを「使わない」にしてください。'
const changedText = 'この項目は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。'
const pulse = { name: '脈拍', displayOrder: 30, active: true, rangeLow: 30, rangeHigh: 200, expectedRevision: 1 }
const waist = { name: '腹囲', displayOrder: 80, active: true, rangeLow: 40, rangeHigh: 200, expectedRevision: 3 }

describe('一覧（15.8 の表。V-MS-1 の中身だけ。見えるかは通し試験）', () => {
  it('標準の7つと医療機関の項目を1つの表に予診の順で出し、使わない項目も出す。単位は表示名、範囲は単位つき、使っていないものは「使っていない」', async () => {
    const server = await open(usual())
    expect(server.calls.filter((c) => itemsGet.test(c.path))[0]!.query.get('includeInactive')).toBe('true')
    await rowOf('首の太さ')
    const area = await table()
    const order = usual().map((r) => r.name)
    const shown = within(area).getAllByRole('row').slice(1).map((r) => order.find((n) => rowsNamed(area, n).includes(r)))
    expect(shown).toEqual(order)
    for (const [, name, , places, unit] of standards) {
      const text = await textOf(name)
      for (const part of ['標準', unit, places === 0 ? '整数' : '小数1桁', '使う', ...(name === '脈拍' ? ['30〜200回/分'] : ['使っていない'])]) expect(text, name).toContain(part)
      expect(text, `${name}（生の単位の符号）`).not.toMatch(/mm\[Hg\]|\/min|Cel/)
    }
    expect(await textOf('腹囲')).not.toContain('標準')
    expect(await textOf('首の太さ')).toContain('使わない')
    await seen('範囲を入れた項目は、範囲の外の値を入れた職員に、値の確かめを求めます。保存は止めません。異常の判定や治療の目標ではありません。')
  })

  it('画面が範囲の数を勧めない：範囲のない項目の［変える］で、欄は空で、例の数も出さない（10節、ADR-0007）', async () => {
    await open(usual())
    const group = await edit('体温')
    for (const name of ['範囲の下限', '範囲の上限']) {
      expect(field(group, name).value, name).toBe('')
      expect(field(group, name).placeholder, name).not.toMatch(/[0-9０-９]/)
    }
    expect(squeeze(group.textContent)).not.toMatch(/一般的|目安|例：/)
  })
})

describe('V-MS-4：名前は変えられず、保存では読んだ名前をそのまま送る（HZ-188）', () => {
  it('標準の7つにも医療機関の項目にも、名前の欄・［標準の名前に戻す］がなく、変えられないことと直し方が出る', async () => {
    const server = await open(usual())
    for (const r of usual()) {
      const group = await edit(r.name)
      expect(within(group).queryByRole('textbox', { name: /名前/ }), r.name).toBeNull()
      await says(group, r.standardKind === null ? '名前は変えられません。直すときは、この項目を「使わない」にして、新しい名前の項目を足してください' : '標準の項目の名前は変えられません')
      press(group, 'やめる')
      await notEditing()
      await focusOnChange(r.name)
    }
    expect(screen.queryByRole('button', { name: '標準の名前に戻す' })).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it.each([
    ['医療機関の項目', '腹囲', '腹囲'],
    ['前後に空白のある古い名前', ' 腹囲　', '腹囲'],
    ['見えない文字のある古い名前', '腹\u200b囲', '腹\u200b囲'],
  ])('%s：範囲だけを変えて保存すると、読んだ名前を1文字も変えずに送る', async (_, stored, shown) => {
    const server = await open([...standardRows(), ownRow('waist', stored, 80, { revision: 3 })])
    const group = await edit(shown)
    type(group, '範囲の下限', '40')
    type(group, '範囲の上限', '200.5')
    fireEvent.click(saveButton(group))
    await notEditing()
    expect(puts(server)).toEqual([{ ...waist, name: stored, rangeHigh: 200.5 }])
    expect(server.find('item-waist')).toMatchObject({ rangeLow: '40.0', rangeHigh: '200.5' })
  })

  it('標準と違う名前の標準の項目：2段目に予診の画面での名前を出し、保存では標準の名前でなく読んだ名前を送る', async () => {
    const server = await open(standardRows({ body_weight: { name: '体重（着衣）' } }))
    expect(await textOf('体重')).toContain('予診の画面での名前：体重（着衣）')
    expect(within(await rowOf('体重')).queryByRole('button', { name: '足す' })).toBeNull() // 使っている間は、同じ種類を足せない
    const group = await edit('体重')
    type(group, '並び順', '65')
    fireEvent.click(saveButton(group))
    await notEditing()
    expect(puts(server)).toEqual([{ name: '体重（着衣）', displayOrder: 65, active: true, rangeLow: null, rangeHigh: null, expectedRevision: 1 }])
  })
})

describe('変える（15.8）：保存の前に何が起きるかを同じ場所に出し、確かめの窓を出さない', () => {
  it.each([
    [
      '範囲を変える', '脈拍', () => type(editing(), '範囲の下限', '40'),
      ['入力の確かめの範囲を「30〜200 回/分」から「40〜200 回/分」に変えます。', '保存した後に記録・訂正する予診から使います。記録した予診は変わりません。'], { ...pulse, rangeLow: 40 },
    ],
    [
      '範囲を消す（HZ-132：確かめを失うことを知らせる）', '脈拍',
      () => {
        type(editing(), '範囲の下限', '')
        type(editing(), '範囲の上限', '')
      },
      ['入力の確かめの範囲（30〜200 回/分）を使わないようにします。', '桁の打ち間違いがあっても、値の確かめを求めなくなります。'], { ...pulse, rangeLow: null, rangeHigh: null },
    ],
    // 範囲のある項目：一覧の範囲は文字（"40.0"）で届くが、送るのは数（文字のままだと 400 で、「使わない」にできない。PR #1279 の動作確認の「既存の問題」）
    [
      '医療機関の項目を使わないにする', '腹囲', () => select(editing(), '状態', '使わない'),
      ['これから記録する予診に、「腹囲」の欄が出なくなります。', '記録した値は消えません。「使う」に戻せます。'], { ...waist, active: false },
    ],
    [
      '体重を使わないにする', '体重', () => select(editing(), '状態', '使わない'),
      ['これから記録する予診に、「体重」の欄が出なくなります。', '管理栄養士も「体重」を記録できなくなります。', '記録した値は消えません。「使う」に戻せます。'],
      { name: '体重', displayOrder: 60, active: false, rangeLow: null, rangeHigh: null, expectedRevision: 1 },
    ],
    [
      '身長を使わないにする', '身長', () => select(editing(), '状態', '使わない'),
      ['管理栄養士も「身長」を記録できなくなります。'], { name: '身長', displayOrder: 50, active: false, rangeLow: null, rangeHigh: null, expectedRevision: 1 },
    ],
  ] as const)('%s', async (_, name, change, texts, body) => {
    const server = await open(usual())
    const group = await edit(name)
    expect(saveButton(group).disabled).toBe(true) // 何も変えていない
    for (const text of texts) expect(squeeze(group.textContent)).not.toContain(squeeze(text))
    change()
    for (const text of texts) await says(editing(), text)
    expect(squeeze(editing().textContent).includes('管理栄養士')).toBe(name === '体重' || name === '身長')
    expect(writes(server)).toEqual([])
    press(editing(), '保存する')
    expect(screen.queryByRole('dialog')).toBeNull()
    await seen(`「${name}」を保存しました`)
    await notEditing()
    expect(puts(server)).toEqual([body])
    await focusOnChange(name)
    if (!body.active) expect(await textOf(name)).toContain('使わない')
  })

  it.each([['腹囲'], ['体重']])('「%s」を使わないにするとき、文書の様式の結び直しが要ることも出す（PR #1250 の臨床安全 R2。文は決まっていないので「様式」の語だけを見る。HZ-190）', async (name) => {
    await open(usual())
    const group = await edit(name)
    expect(squeeze(group.textContent)).not.toContain('様式')
    select(group, '状態', '使わない')
    await says(editing(), '様式')
  })

  it('直している間は、ほかの行の［変える］を押せない（どの項目を直しているかを取り違えない）。元の値に戻せば保存できない', async () => {
    const server = await open(usual())
    const group = await edit('脈拍')
    expect(group.getAttribute('aria-label') ?? '').toContain('脈拍')
    for (const name of ['血圧（上）', '体重', '腹囲', '首の太さ']) expect(within(await rowOf(name)).getByRole<HTMLButtonElement>('button', { name: '変える' }).disabled, name).toBe(true)
    type(group, '範囲の下限', '40')
    type(group, '範囲の下限', '30')
    expect(saveButton(group).disabled).toBe(true)
    expect(squeeze(group.textContent)).not.toContain('に変えます。')
    expect(writes(server)).toEqual([])
  })

  it('保存を2度押ししても、1回だけ送る', async () => {
    const server = await open(usual())
    const group = await edit('脈拍')
    type(group, '並び順', '35')
    const button = saveButton(group)
    fireEvent.click(button)
    fireEvent.click(button)
    await seen('「脈拍」を保存しました')
    expect(puts(server)).toHaveLength(1)
  })
})

describe('入力が不正（15.8・15.9）：送らずに、理由を欄に出す', () => {
  const both = '範囲は下限と上限の両方を入れてください。使わないときは、両方を空にしてください。'
  it.each([
    ['下限が上限より大きい', '脈拍', { 範囲の下限: '200', 範囲の上限: '30' }, '範囲の下限は、上限（30）以下で入れてください。'],
    ['上限だけを消した', '脈拍', { 範囲の上限: '' }, both],
    ['下限だけを入れた', '体重', { 範囲の下限: '20' }, both],
    ['小数の桁が多い', '体重', { 範囲の下限: '20.55', 範囲の上限: '200' }, '小数1桁までで入れてください。'],
    // 文は設計メモにないので、送らないことと入力が残ることだけを見る
    ['整数の項目に小数', '脈拍', { 範囲の下限: '30.5' }, null],
    ['負の数', '脈拍', { 範囲の下限: '-1' }, null],
    ['数字でない', '脈拍', { 範囲の下限: '三十' }, null],
    ['指数の書き方', '脈拍', { 範囲の上限: '2e2' }, null],
    ['並び順が数字でない', '脈拍', { 並び順: '上' }, null],
    ['並び順が負', '脈拍', { 並び順: '-10' }, null],
  ] as const)('変える：%s', async (_, name, inputs, message) => {
    const server = await open(usual())
    const group = await edit(name)
    for (const [f, value] of Object.entries(inputs)) type(group, f, value)
    await tryPress(group, saveName)
    if (message !== null) await says(editing(), message)
    expect(writes(server)).toEqual([])
    for (const [f, value] of Object.entries(inputs)) expect(field(editing(), f).value).toBe(value)
    unsaid('を保存しました')
  })

  it.each([
    ['使っている項目と同じ', '腹囲'], ['前後の空白だけが違う', '　腹囲 '], ['中の空白だけが違う', '腹 囲'], ['標準の名前（全角と半角）', 'ＳＰＯ２'], ['標準の名前（かっこの違い）', '血圧(上)'],
  ])('足す：%s名前は、送らないか断られて、入力が残る（HZ-189）', async (_, name) => {
    const server = await open(usual())
    await fillNew(name)
    press(await addCard(), '項目を足す')
    await says(await addCard(), '同じ名前の項目があります。別の名前を入れてください。')
    expect(server.rows).toHaveLength(usual().length)
    expect(field(await addCard(), '名前').value).toBe(name)
    unsaid('を足しました')
  })

  it('足す：標準の「体重」がまだなくても、標準の名前では足せない', async () => {
    const server = await open(standardRows({ body_weight: null }))
    await fillNew('体重', 'kg')
    press(await addCard(), '項目を足す')
    await says(await addCard(), '同じ名前の項目があります。')
    expect(server.rows.filter((r) => r.name === '体重')).toEqual([])
  })

  it.each([
    ['名前が空', '', 'cm', '小数1桁'], ['名前が空白だけ', '　', 'cm', '小数1桁'], ['名前が41文字', 'あ'.repeat(41), 'cm', '小数1桁'], ['名前に見えない文字', '足\u200b囲', 'cm', '小数1桁'],
    ['単位を選んでいない', '足囲', null, '小数1桁'], ['小数の桁を選んでいない', '足囲', 'cm', null],
  ])('足す：%s（項目が増えないことと、入力が残ることだけを見る）', async (_, name, unit, places) => {
    const server = await open(usual())
    await fillNew(name, unit, places)
    await tryPress(await addCard(), '項目を足す')
    expect(server.rows).toHaveLength(usual().length)
    expect(field(await addCard(), '名前').value).toBe(name)
    unsaid('を足しました')
  })
})

async function fillNew(name: string, unit: string | null = 'cm', places: string | null = '小数1桁'): Promise<HTMLElement> {
  const where = await addCard()
  type(where, '名前', name)
  if (unit !== null) select(where, '単位', unit)
  if (places !== null) select(where, '小数の桁', places)
  return where
}

describe('V-MS-4：「使う」に戻すとき、同じ名前の項目を使っていれば止まる（17.4。HZ-189）', () => {
  /** 使わない行の［変える］で「使う」を選び、押せるなら押す。同じ名前の行が並ぶ場面があるので、状態で選ぶ。 */
  const turnOn = async (name: string) => {
    const area = await table()
    const off = await waitFor(() => {
      const found = rowsNamed(area, name).filter((r) => squeeze(r.textContent).includes('使わない') && within(r).queryByRole('button', { name: '変える' }) !== null)
      expect(found).toHaveLength(1)
      return found[0]!
    })
    press(off, '変える')
    select(editing(), '状態', '使う')
    await tryPress(editing(), saveName)
  }

  it.each([
    ['医療機関の項目どうし', () => [...standardRows(), ownRow('old', '足囲', 80, { active: false }), ownRow('new', '足 囲', 90)], '足囲', 'item-old'],
    ['標準と違う名前の標準の項目（「腹囲」と名付けた体重）', () => [...standardRows({ body_weight: { name: '腹囲', active: false } }), ownRow('waist', '腹囲', 80)], '体重', 'item-body_weight'],
  ] as const)('%s：理由と次の操作を出し、使うに戻さない', async (_, rows, name, itemId) => {
    const server = await open(rows())
    await turnOn(name)
    await says(editing(), inUse)
    expect(server.find(itemId).active).toBe(false)
    unsaid('を保存しました')
  })

  it.each([
    ['標準の「体重」だけを使っている', () => [...standardRows(), ownRow('old', '体重', 90, { active: false })]],
    ['標準の「体重」を使っていない', () => [...standardRows({ body_weight: { active: false } }), ownRow('old', '体重', 90, { active: false })]],
    ['標準の「体重」がまだない', () => [...standardRows({ body_weight: null }), ownRow('old', '体重', 90, { active: false })]],
    // PR #1279 の臨床安全 R1：409 の itemId は独自の「体重」を指すが、それを使わなくしても戻せない
    ['独自の「体重」をもう1つ使っていて、標準より先に並ぶ', () => [...standardRows(), ownRow('first', '体重', 5), ownRow('old', '体重', 90, { active: false })]],
    ['独自の「体重」をもう1つ使っていて、標準は使っていない', () => [...standardRows({ body_weight: { active: false } }), ownRow('first', '体重', 5), ownRow('old', '体重', 90, { active: false })]],
  ])('標準の名前の独自の項目（%s）：「相手を使わないに」と案内しない（従うと体重の欄がなくなり、それでも戻せない）。標準の項目のことを書く', async (_, rows) => {
    const server = await open(rows())
    // 同じ名前の行が並ぶので、使わない側の、標準でない行を選ぶ
    const area = await table()
    const mine = await waitFor(() => {
      const found = rowsNamed(area, '体重').filter((r) => squeeze(r.textContent).includes('使わない') && !squeeze(r.textContent).includes('標準'))
      expect(found).toHaveLength(1)
      return found[0]!
    })
    press(mine, '変える')
    select(editing(), '状態', '使う')
    await tryPress(editing(), saveName)
    await says(editing(), '標準の項目') // 文は決まっていない（PR #1250 のコード R1 の例：「標準の項目と同じ名前なので、使えません。標準の項目を使ってください」）
    unsaid('先に、そちらを「使わない」に')
    expect(server.find('item-old').active).toBe(false)
    unsaid('を保存しました')
  })

  it('同じ名前の相手も使わないなら、戻せる', async () => {
    const server = await open([...standardRows(), ownRow('old', '足囲', 80, { active: false }), ownRow('new', '足囲（右）', 90)])
    await turnOn('足囲')
    await seen('「足囲」を保存しました')
    expect(server.find('item-old').active).toBe(true)
  })

  it('開いた後に別の管理者が同じ名前を使い始め、サーバーが 409：同じ文を出し、入力を残し、保存したと書かない', async () => {
    const server = await open([...standardRows(), ownRow('old', '足囲', 80, { active: false }), ownRow('new', '足囲', 90, { active: false })])
    const [first] = rowsNamed(await table(), '足囲')
    press(first!, '変える')
    server.changeElsewhere('item-new', { active: true })
    select(editing(), '状態', '使う')
    press(editing(), saveName)
    await says(editing(), inUse)
    expect(within(pick(editing(), '状態')).getByRole<HTMLOptionElement>('option', { name: '使う' }).selected).toBe(true)
    expect(server.find('item-old').active).toBe(false)
    unsaid('を保存しました')
    await focusKept()
  })

  it('開いた後に、同じ標準の種類の項目が足されていた（409 measurement-item-standard-kind-exists）：すでに使っていると書き、2つにならない', async () => {
    const server = await open(standardRows({ body_weight: { active: false } }))
    const group = await edit('体重')
    server.rows.push({ ...standardRows()[5]!, itemId: 'item-weight2', code: 'body_weight_2' })
    select(group, '状態', '使う')
    press(group, saveName)
    await seen('この種類の標準の項目は、すでに使っています。')
    expect(server.rows.filter((r) => r.active && r.standardKind === 'body_weight')).toHaveLength(1)
    unsaid('を保存しました')
    await focusKept()
  })
})

describe('標準の項目がない・一部がない・使わない（15.9）', () => {
  it('項目が1つもない：聞き取りだけになることと足す操作だけを出し、押すと7つが並ぶ', async () => {
    const server = await open([])
    await seen('標準の項目がありません。足すまで、予診には測定値を入れられず、聞き取りだけを記録できます。')
    press(main(), '標準の7つの項目を足す')
    await rowOf('SpO2')
    for (const [, name] of standards) expect(await textOf(name)).toContain('使っていない')
    expect(writes(server).map((c) => [c.method, c.path])).toEqual([['POST', `${adminPath}/standard`]])
    expect(sevenButton()).toBeNull()
    await focusKept()
  })

  it('医療機関の項目だけがある：血圧・体重などの欄が出ないことを書き、表も出す', async () => {
    await open([ownRow('waist', '腹囲', 80)])
    await seen('足すまで、予診には血圧・体重などの欄が出ません。')
    expect(sevenButton()).not.toBeNull()
    await rowOf('腹囲')
    unsaid('聞き取りだけを記録できます')
  })

  it('読み込めない：「項目がない」と読ませず、足す操作を出さない。［もう一度読み込む］で読める', async () => {
    const server = serveItems(usual())
    once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
    show(asAdmin)
    await goTo()
    await seen('測定の項目を読み込めませんでした（項目がないのではありません）。')
    unsaid('標準の項目がありません')
    unsaid('まだ足していない')
    for (const name of ['標準の7つの項目を足す', '足す', '変える']) expect(screen.queryAllByRole('button', { name }), name).toEqual([])
    press(main(), 'もう一度読み込む')
    await rowOf('腹囲')
    unsaid('読み込めませんでした')
  })

  it.each(standards)('標準の種類（%s）の行がない：「まだ足していない」と［足す］で、決まった名前・単位・桁の項目を1つだけ足す', async (kind, name, unit, decimalPlaces) => {
    const server = await open(standardRows({ [kind]: null }))
    expect(await textOf(name)).toContain('まだ足していない')
    expect(sevenButton()).toBeNull()
    press(await rowOf(name), '足す')
    await waitFor(async () => expect(await textOf(name)).not.toContain('まだ足していない'))
    expect(writes(server)).toHaveLength(1)
    expect(writes(server)[0]).toMatchObject({ method: 'POST', path: adminPath, body: { name, unit, decimalPlaces, standardKind: kind } })
    expect(server.rows.filter((r) => r.standardKind === kind)).toHaveLength(1)
    await focusKept()
  })

  it('標準の項目がすべて「使わない」：足す操作を案内しない（同じ種類の項目が2つになり、値が分かれる）。［変える］から戻せる', async () => {
    const off = { active: false }
    const server = await open(standardRows(Object.fromEntries(standards.map(([k]) => [k, off]))))
    await rowOf('体重')
    expect(sevenButton()).toBeNull()
    expect(screen.queryAllByRole('button', { name: '足す' })).toEqual([])
    select(await edit('体重'), '状態', '使う')
    press(editing(), saveName)
    await seen('「体重」を保存しました')
    expect(server.rows.filter((r) => r.standardKind === 'body_weight')).toHaveLength(1)
  })

  // PR #1250 の臨床安全 R4：誤った名前の項目を「使う」に戻すしかない状態にしない
  it('標準の種類が、標準と違う名前で「使わない」にある：正しい名前の項目を［足す］で足せる。違う名前の項目は「使わない」のまま残る', async () => {
    const server = await open(standardRows({ body_weight: { name: '腹囲', active: false } }))
    const area = await table()
    const adding = await waitFor(() => {
      const found = within(area).getAllByRole('row').filter((r) => squeeze(r.textContent).includes('体重') && within(r).queryByRole('button', { name: '足す' }) !== null)
      expect(found).toHaveLength(1)
      return found[0]!
    })
    press(adding, '足す')
    await waitFor(() => expect(server.rows.filter((r) => r.standardKind === 'body_weight' && r.active).map((r) => [r.name, r.unit, r.decimalPlaces])).toEqual([['体重', 'kg', 1]]))
    expect(server.find('item-body_weight')).toMatchObject({ name: '腹囲', active: false, revision: 1 })
    await waitFor(() => expect(within(area).queryAllByRole('button', { name: '足す' })).toEqual([]))
  })
})

describe('足す（15.8）', () => {
  it('変えられないことを先に出し、範囲の欄は置かない。並び順の始めは「使わない」も含めた最大＋10。2度押しでも1回だけ送る', async () => {
    const server = await open(usual())
    const where = await addCard()
    expect(squeeze(where.textContent).split('足した後は変えられません')).toHaveLength(4) // 名前・単位・小数の桁
    expect(within(where).queryByRole('textbox', { name: /範囲/ })).toBeNull()
    await says(where, '足した項目は、管理栄養士の画面に出ません（管理栄養士が記録し、読めるのは、標準の身長と体重だけです）。')
    expect(field(where, '並び順').value).toBe('100')
    expect(within(pick(where, '単位')).getAllByRole('option').slice(1).map((o) => o.textContent).sort()).toEqual(['%', 'cm', 'kg', 'mg/dL', 'mmHg', '℃', '回/分'].sort())
    await fillNew('血糖', 'mg/dL', '整数')
    const button = within(where).getByRole('button', { name: '項目を足す' })
    button.focus()
    fireEvent.click(button)
    fireEvent.click(button)
    await seen('「血糖」を足しました')
    expect(writes(server)).toHaveLength(1)
    expect(writes(server)[0]!.body).toMatchObject({ name: '血糖', unit: 'mg/dL', decimalPlaces: 0, displayOrder: 100, code: expect.stringMatching(/^item_[0-9a-f]{32}$/) })
    expect(writes(server)[0]!.body.standardKind ?? null).toBeNull()
    expect(await textOf('血糖')).toContain('使っていない')
    await focusOnChange('血糖')
  })

  // PR #1250 の臨床安全 R1：名前を直すために足し直すと、前の項目の範囲は引き継がれない（HZ-132・HZ-190）
  it('使わない項目と同じ名前は足せる（作り直し）。足した後の知らせで、入力の確かめの範囲がまだないことを伝える', async () => {
    const server = await open([...standardRows(), ownRow('waist', '腹囲', 80, { active: false, rangeLow: '40.0', rangeHigh: '200.0' })])
    await fillNew('腹囲')
    press(await addCard(), '項目を足す')
    await seen('「腹囲」を足しました')
    expect(server.rows.filter((r) => r.name === '腹囲').map((r) => [r.active, r.rangeLow])).toEqual([[false, '40.0'], [true, null]])
    expect(notices()).toContain('「腹囲」を足しました')
    expect(notices()).toContain('範囲')
  })

  it('開いた後に別の管理者が同じ名前を足し、サーバーが 409：名前の欄に出し、入力を残す', async () => {
    const server = await open(standardRows())
    await fillNew('腹囲')
    server.rows.push(ownRow('other', '腹囲', 80))
    press(await addCard(), '項目を足す')
    await says(await addCard(), '同じ名前の項目があります。別の名前を入れてください。')
    expect(field(await addCard(), '名前').value).toBe('腹囲')
    expect(server.rows.filter((r) => r.name === '腹囲')).toHaveLength(1)
    unsaid('を足しました')
    await focusKept()
  })
})

describe('V-MS-6（409）：ほかの管理者が先に変えていたら、入力を残し、触っていない欄は今の値にし、見比べてから送る', () => {
  it('触った下限は入力が残り「今保存されている内容」が付く。触っていない上限・並び順は今の値になる。自動では送り直さず、次は新しい revision と読み直した名前で送る', async () => {
    const server = await open(usual())
    const group = await edit('脈拍')
    type(group, '範囲の下限', '40')
    // 名前は、実際には変わらない（17.2）。「読み直した名前で送る」（15.8）を見分けるために変えてある。本物は名前の違いを先に 400 で断るので、1回目の答えは決めて返す
    server.changeElsewhere('item-pulse_rate', { rangeLow: '35', rangeHigh: '180', displayOrder: 33, name: '脈拍 ' })
    once(server, 'PUT', itemPut, () => problem(409, 'measurement-item-revision-conflict', { revision: 2 }))
    fireEvent.click(saveButton(group))
    await seen(changedText)
    expect(field(editing(), '範囲の下限').value).toBe('40')
    await says(editing(), '今保存されている内容：35')
    expect(field(editing(), '範囲の上限').value).toBe('180')
    expect(field(editing(), '並び順').value).toBe('33')
    await says(editing(), '入力の確かめの範囲を「35〜180 回/分」から「40〜180 回/分」に変えます。')
    expect(puts(server)).toHaveLength(1)
    await focusKept()
    await pressAfterLooking('保存する')
    await seen('を保存しました')
    expect(puts(server)[1]).toEqual({ name: '脈拍 ', displayOrder: 33, active: true, rangeLow: 40, rangeHigh: 180, expectedRevision: 2 })
  })

  it('触っていない状態が「使わない」に変わっていた：並び順だけの保存で、黙って「使う」に戻さない', async () => {
    const server = await open(usual())
    const group = await edit('腹囲')
    type(group, '並び順', '85')
    server.changeElsewhere('item-waist', { active: false })
    fireEvent.click(saveButton(group))
    await seen(changedText)
    await pressAfterLooking('保存する')
    await seen('「腹囲」を保存しました')
    expect(server.find('item-waist')).toMatchObject({ active: false, displayOrder: 85 })
  })

  it('今の内容が入力と同じ：「まだ保存していません」と書かず、同じことを伝えて閉じる', async () => {
    const server = await open(usual())
    const group = await edit('脈拍')
    type(group, '範囲の下限', '40')
    server.changeElsewhere('item-pulse_rate', { rangeLow: '40' })
    fireEvent.click(saveButton(group))
    await seen('今の内容は、あなたの入力と同じです。')
    await notEditing()
    unsaid('まだ保存していません')
    expect(puts(server)).toHaveLength(1)
    await focusKept()
  })

  it('［保存する］の2度押し（409 が返った後の 150ms と、続けてもう1回）で、見ていない内容を上書きしない。間を置けば送れる', async () => {
    const server = await open(usual())
    const group = await edit('脈拍')
    type(group, '範囲の下限', '40')
    server.changeElsewhere('item-pulse_rate', { rangeHigh: '120' })
    fireEvent.click(saveButton(group))
    await seen(changedText)
    for (let i = 0; i < 2; i++) {
      await settle(150)
      const button = within(editing()).queryByRole<HTMLButtonElement>('button', { name: saveName })
      if (button !== null) fireEvent.click(button, { detail: 2 })
    }
    await settle()
    expect(server.find('item-pulse_rate')).toMatchObject({ rangeLow: '30', rangeHigh: '120', revision: 2 })
    expect(mainText()).toContain(squeeze(changedText))
    await pressAfterLooking('保存する')
    await waitFor(() => expect(server.find('item-pulse_rate')).toMatchObject({ rangeLow: '40', rangeHigh: '120', revision: 3 }))
  })
})

describe('V-MS-6（変える：応答がない・5xx）：読み直した今の内容で伝え、分からないのに「保存した」「していない」と言い切らない', () => {
  const change = async () => {
    const group = await edit('脈拍')
    type(group, '範囲の下限', '40')
    return group
  }
  const unknownText = '保存できたか、確かめられませんでした。'

  it.each([['応答が届かない', offline], ['500', () => problem(500, 'internal-error')]])('サーバーでは済んでいた（%s）：読み直した内容が入力と同じなので、完了にして送り直さない', async (_, fail) => {
    const server = await open(usual())
    const group = await change()
    once(server, 'PUT', itemPut, (c) => {
      server.process(c)
      return fail()
    })
    fireEvent.click(saveButton(group))
    await notEditing()
    unsaid(unknownText)
    unsaid('まだ保存していません')
    expect(await textOf('脈拍')).toContain('40〜200回/分')
    expect(puts(server)).toHaveLength(1)
    await focusKept()
  })

  it.each([['応答が届かない', offline], ['500', () => problem(500, 'internal-error')]])('サーバーに届いていなかった（%s）：入力を残し、［もう一度保存する］で同じ revision を送って、1回だけ変わる', async (_, fail) => {
    const server = await open(usual())
    const group = await change()
    once(server, 'PUT', itemPut, fail)
    fireEvent.click(saveButton(group))
    await seen(unknownText)
    unsaid('を保存しました')
    expect(field(editing(), '範囲の下限').value).toBe('40')
    await focusKept()
    await pressAfterLooking('もう一度保存する')
    await seen('「脈拍」を保存しました')
    expect(puts(server).map((b) => [b.rangeLow, b.expectedRevision])).toEqual([[40, 1], [40, 1]])
    expect(server.find('item-pulse_rate').revision).toBe(2)
  })

  it('応答が届かず、別の管理者が違う内容に変えていた：保存したと書かず、今の内容を見せて入力を残す', async () => {
    const server = await open(usual())
    const group = await change()
    once(server, 'PUT', itemPut, () => {
      server.changeElsewhere('item-pulse_rate', { rangeLow: '35' })
      return offline()
    })
    fireEvent.click(saveButton(group))
    await says(main(), '今保存されている内容：35')
    expect(field(editing(), '範囲の下限').value).toBe('40')
    unsaid('を保存しました')
    expect(puts(server)).toHaveLength(1)
    await pressAfterLooking(saveName)
    await waitFor(() => expect(puts(server)[1]).toMatchObject({ rangeLow: 40, expectedRevision: 2 }))
  })

  it('読み直しを待つ間に欄を直した：前に送った内容で完了にせず、今の入力を残す（直せない作りなら、前の内容で完了にしてよい）', async () => {
    const server = await open(usual())
    const group = await change()
    once(server, 'PUT', itemPut, processedOnly(server))
    const held = holder()
    once(server, 'GET', itemsGet, held.hold)
    fireEvent.click(saveButton(group))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    const low = field(editing(), '範囲の下限')
    const writable = !locked(low)
    if (writable) type(editing(), '範囲の下限', '45')
    await held.deliver(0, () => reply(listBody(server.rows)))
    await settle()
    if (!writable) return notEditing()
    expect(field(editing(), '範囲の下限').value).toBe('45')
    unsaid('を保存しました')
    await says(editing(), '今保存されている内容：40')
    expect(server.find('item-pulse_rate').rangeLow).toBe('40')
  })

  it('読み直しもできない：保存したともしていないとも書かず、入力を残す', async () => {
    const server = await open(usual())
    const group = await change()
    once(server, 'PUT', itemPut, processedOnly(server))
    once(server, 'GET', itemsGet, () => problem(500, 'internal-error'))
    fireEvent.click(saveButton(group))
    await seen(unknownText)
    expect(field(editing(), '範囲の下限').value).toBe('40')
    for (const text of ['を保存しました', 'まだ保存していません', '保存していません。']) unsaid(text)
    await focusKept()
  })
})

describe('V-MS-6（足す：応答がない）：同じ符号で送って確かめ、項目を2つにしない', () => {
  const resend = 'もう一度送って確かめる'
  const addWaist = async (server: ItemServer, answer: Parameters<typeof once>[3]) => {
    const where = await fillNew('腹囲')
    once(server, 'POST', itemPost, answer)
    press(where, '項目を足す')
    await within(main()).findByRole('button', { name: resend })
    unsaid('を足しました')
  }
  const waists = (server: ItemServer) => server.rows.filter((r) => r.name === '腹囲')
  const codes = (server: ItemServer) => writes(server).map((c) => c.body.code)

  it.each([['済んでいた', true], ['届いていなかった', false]])('サーバーでは%s：欄を読むだけにし、［もう一度送って確かめる］は同じ符号・同じ中身で送る。完了になり、項目は1つ', async (_, arrived) => {
    const server = await open(standardRows())
    await addWaist(server, arrived ? processedOnly(server) : offline)
    const where = await addCard()
    for (const f of [field(where, '名前'), field(where, '並び順'), pick(where, '単位'), pick(where, '小数の桁')]) expect(locked(f)).toBe(true)
    expect(field(where, '名前').value).toBe('腹囲')
    await focusKept()
    press(main(), resend)
    await seen('「腹囲」を足しました')
    expect(waists(server)).toHaveLength(1)
    expect(codes(server)).toHaveLength(2)
    expect(codes(server)[1]).toBe(codes(server)[0])
    unsaid('同じ名前の項目があります')
    expect(field(await addCard(), '名前').value).toBe('')
    await focusOnChange('腹囲')
  })

  it('送り直しも届かない：まだ分からないまま、もう一度確かめられる。3回目で通っても項目は1つ', async () => {
    const server = await open(standardRows())
    await addWaist(server, processedOnly(server))
    once(server, 'POST', itemPost, offline)
    press(main(), resend)
    await waitFor(() => expect(writes(server)).toHaveLength(2))
    await settle()
    unsaid('を足しました')
    press(await within(main()).findByRole('button', { name: resend }).then(main), resend)
    await seen('「腹囲」を足しました')
    expect(new Set(codes(server)).size).toBe(1)
    expect(waists(server)).toHaveLength(1)
  })

  it('符号が重なった相手の中身（単位）が、送ったものと違う：足したと書かない', async () => {
    const server = await open(standardRows())
    await addWaist(server, (c) => {
      server.rows.push({ ...ownRow('x', '腹囲', 80), code: String(c.body.code), unit: 'kg' })
      return offline()
    })
    press(main(), resend)
    await waitFor(() => expect(writes(server)).toHaveLength(2))
    await settle(150)
    unsaid('「腹囲」を足しました')
  })

  it.each([['403', () => problem(403, 'forbidden')], ['符号のない 400', () => reply({ title: 'x', status: 400 }, 400)]])('サーバーでは済んでいたのに、送り直しが %s：「足していません」と言い切らない', async (_, answer) => {
    const server = await open(standardRows())
    await addWaist(server, processedOnly(server))
    once(server, 'POST', itemPost, answer)
    press(main(), resend)
    await waitFor(() => expect(writes(server)).toHaveLength(2))
    await settle(150)
    expect(mainText()).not.toMatch(/足していません|足されていません|足せませんでした。/)
    expect(waists(server)).toHaveLength(1)
  })

  it.each([
    ['［標準の7つの項目を足す］', () => [], '標準の7つの項目を足す', /\/standard$/],
    ['標準の1つの［足す］', () => standardRows({ body_weight: null }), '足す', itemPost],
  ] as const)('%s の応答が届かない（サーバーでは済んでいた）：同じ標準の種類の項目が2つにならず、もう足されていることが表で分かる', async (_, rows, name, path) => {
    const server = await open(rows())
    once(server, 'POST', path, processedOnly(server))
    press(main(), name)
    await waitFor(() => expect(writes(server)).toHaveLength(1))
    await settle(150)
    const again = within(main()).queryByRole('button', { name: /^(もう一度(読み込む|送って確かめる|足す)|足す|標準の7つの項目を足す)$/ })
    if (again !== null) fireEvent.click(again)
    await waitFor(async () => expect(await textOf('体重')).not.toContain('まだ足していない'))
    for (const [kind] of standards) expect(server.rows.filter((r) => r.standardKind === kind), kind).toHaveLength(1)
    await focusKept()
  })
})

describe('V-MS-5・権限がない（許可はサーバー。口を直接呼んだときの 403 は Issue531MeasurementItemSettingsTests）', () => {
  it.each([['医師', asDoctor], ['看護師', asNurse], ['医事職員', asClerk], ['管理栄養士', asDietitian]])('%s の左の列に出ない。管理者には出る', async (_, who) => {
    const server = serveItems(usual())
    show(who)
    await settle(100)
    expect(nav().queryByRole('button', { name: heading })).toBeNull()
    expect(writes(server)).toEqual([])
    cleanup()
    await open(usual())
    await rowOf('腹囲')
  })

  it('開いた後に権限を失い、一覧の読みが 403：権限がないと書き、項目がないと読ませない', async () => {
    const server = serveItems(usual())
    server.first = (c) => (itemsGet.test(c.path) ? problem(403, 'forbidden') : undefined)
    show(asAdmin)
    await goTo()
    await seen('この画面を使う権限がありません。必要なら管理者に頼んでください。')
    unsaid('標準の項目がありません')
  })

  it.each([['変える', '「脈拍」を保存しました'], ['足す', '「足囲」を足しました']])('%sの保存が 403：完了と書かず、何も変わらない', async (op, done) => {
    const server = await open(usual())
    once(server, op === '変える' ? 'PUT' : 'POST', op === '変える' ? itemPut : itemPost, () => problem(403, 'forbidden'))
    if (op === '変える') {
      type(await edit('脈拍'), '並び順', '35')
      press(editing(), '保存する')
    } else {
      await fillNew('足囲')
      press(await addCard(), '項目を足す')
    }
    await seen('権限がありません')
    unsaid(done)
    expect(server.rows).toEqual(usual())
  })
})

describe('画面を離れる・遅れて届く', () => {
  it.each([
    ['変える', '脈拍', async () => type(await edit('脈拍'), '並び順', '35')],
    ['足す', '足囲', async () => void (await fillNew('足囲'))],
  ])('%sの書きかけのまま別の画面へ移ろうとすると、項目の名前を出して確かめる。何も送らない', async (_, name, write) => {
    const server = await open(usual())
    await write()
    fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
    const dialog = await screen.findByRole('dialog')
    expect(squeeze(dialog.textContent)).toContain('保存していない入力')
    expect(squeeze(dialog.textContent)).toContain(name)
    expect(writes(server)).toEqual([])
  })

  it('保存を待つ間に画面が消えたら（ロック・ログアウト）、応答が届いた後は何も送らない・読まない', async () => {
    const server = await open(usual())
    const held = holder()
    type(await edit('脈拍'), '並び順', '35')
    once(server, 'PUT', itemPut, held.hold)
    press(editing(), '保存する')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const before = server.calls.length
    await held.deliver(0, () => problem(409, 'measurement-item-revision-conflict', { revision: 9 }))
    await settle(150)
    expect(server.calls.length).toBe(before)
  })

  it('一覧の読みが追い越されても、遅れて届いた古い一覧で戻さない', async () => {
    const server = await open(usual())
    const old: Json = listBody(server.rows)
    const held = holder()
    type(await edit('脈拍'), '範囲の下限', '40')
    once(server, 'GET', itemsGet, held.hold) // 保存の後の読み直しを止める
    press(editing(), '保存する')
    await waitFor(() => expect(server.find('item-pulse_rate').rangeLow).toBe('40'))
    await settle()
    if (held.pending.length === 0) return // 応答の中身で行を直し、読み直さない作り
    fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
    const discard = screen.queryByRole('button', { name: '入力を捨てて移る' })
    if (discard !== null) fireEvent.click(discard)
    await settle()
    await goTo()
    await waitFor(async () => expect(await textOf('脈拍')).toContain('40〜200'))
    await held.deliver(0, () => reply(old))
    expect(await textOf('脈拍')).toContain('40〜200')
  })
})

describe('順番を入れ替えても成り立つこと（乱数の種 531）', () => {
  it('範囲の変更・範囲を消す・使う／使わない・並び順を、応答の喪失・届かない・ほかの管理者の変更と混ぜて並べても：名前は変わらず、項目は増えず、同じ名前を2つ使わず、「保存しました」の後はサーバーと表が入力のとおり', async () => {
    const random = mulberry32(531)
    const int = (n: number) => Math.floor(random() * n)
    const server = await open(usual())
    const names = new Map(server.rows.map((r) => [r.itemId, r.name]))
    const done = { range: 0, clear: 0, toggle: 0, order: 0 }
    const faults = { none: 0, lost: 0, undelivered: 0, conflict: 0 }
    const log: string[] = []
    for (let step = 0; step < 24; step++) {
      const item = server.rows[int(server.rows.length)]!
      const op = (['range', 'clear', 'toggle', 'order'] as const)[step % 4]!
      const fault = (['none', 'lost', 'undelivered', 'conflict'] as const)[int(4)]!
      if (op === 'clear' && item.rangeLow === null) continue
      log.push(`${step}:${op}/${fault}/${item.itemId}`)
      const want: Partial<typeof item> = {}
      const group = await edit(item.name)
      if (op === 'range') {
        const low = 10 + int(30)
        Object.assign(want, { rangeLow: low.toFixed(item.decimalPlaces), rangeHigh: (low + 101 + step).toFixed(item.decimalPlaces) })
      } else if (op === 'clear') Object.assign(want, { rangeLow: null, rangeHigh: null })
      else if (op === 'toggle') want.active = !item.active
      else want.displayOrder = 200 + step
      if ('rangeLow' in want) {
        type(group, '範囲の下限', want.rangeLow ?? '')
        type(group, '範囲の上限', want.rangeHigh ?? '')
      }
      if (want.active !== undefined) select(group, '状態', want.active ? '使う' : '使わない')
      if (want.displayOrder !== undefined) type(group, '並び順', String(want.displayOrder))
      if (fault === 'lost') once(server, 'PUT', itemPut, processedOnly(server))
      if (fault === 'undelivered') once(server, 'PUT', itemPut, offline)
      // ほかの管理者は、こちらが触っていない所を変える
      if (fault === 'conflict') server.changeElsewhere(item.itemId, op === 'order' ? { active: item.active } : { displayOrder: 300 + step })
      press(editing(), saveName)
      await settle()
      if (fault === 'undelivered' || fault === 'conflict') {
        expect(screen.queryByRole('group', { name: /を変える$/ }), log.join(' ')).not.toBeNull()
        await pressAfterLooking(saveName)
      }
      await notEditing()
      const at = log.join(' ')
      expect(item, at).toMatchObject(want)
      expect(new Map(server.rows.map((r) => [r.itemId, r.name])), at).toEqual(names)
      const active = server.rows.filter((r) => r.active).map((r) => lookKey(r.name))
      expect(new Set(active).size, at).toBe(active.length)
      expect(await textOf(item.name), at).toContain(item.active ? '使う' : '使わない')
      if (item.rangeLow === null) expect(await textOf(item.name), at).toContain('使っていない')
      else expect(await textOf(item.name), at).toMatch(new RegExp(`${Number(item.rangeLow)}(\\.0)?〜${Number(item.rangeHigh)}(\\.0)?`))
      done[op]++
      faults[fault]++
    }
    for (const c of writes(server)) expect(names.get(c.path.slice(adminPath.length + 1)), log.join(' ')).toBe(c.body.name)
    // 選ばれない・飛ばされるままでも通る試験にしない
    for (const [k, n] of Object.entries({ ...done, ...faults })) expect(n, k).toBeGreaterThan(0)
  }, 90_000)
})
