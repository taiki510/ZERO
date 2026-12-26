// #546（画面QS。リスクA）の実装前の受入テスト：書いている間に項目が変わったとき、答えの問いを黙って入れ替えない。qa が書いた。
// 設計は docs/specs/questionnaire-intake.md 17.19 の6。V-QS-12（S2）・V-QS-5・V-QS-6（PR #1218 の臨床安全 R1 の場合を含む）と、6の1・2・3（V-QS-3・V-QS-4 のうち画面Q の欄の注記）。
// 防ぐ誤り：医事職員が紙を見て「たばこ」に「なし」を選ぶ。管理者が項目を「お酒」に変える。読み直すと「なし」が「お酒」への答えに見え、そのまま保存される。
// サーバーは断らず、新しい名前で残す。使わない項目になったときは、書いた申告が黙って落ちる。
import { fireEvent, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  answersOf, entriesPath, facilityRow, itemAnswer, itemReads, itemsBody, mainText, mulberry32, otherSaves, sentEntries, serveItems, settle, squeeze, standardRows, type ItemRow, type ItemServer,
} from './itemsKit.test'
import {
  answer, asClerk, checked, disabled, entry, footButton, group, holder, jst, once, openQuestionnaire, passMinute, problem, questionnaire, reply, save, show, type Json,
} from './testkit.test'

const tobaccoRow = () => facilityRow('tobacco', 'presence', 'たばこ', 10)
const supplementRow = () => facilityRow('supplement', 'presence', 'サプリメント', 20)
const workRow = () => facilityRow('work', 'text', '仕事の内容', 30)
const chief = () => screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement
const type = (target: HTMLElement, value: string) => fireEvent.change(target, { target: { value } })
const choose = (item: string, label: string) => fireEvent.click(group(item).getByRole('radio', { name: label }))
const rereadButton = () => screen.getAllByRole('button', { name: '読み直す' })[0] as HTMLButtonElement
const reread = () => fireEvent.click(rereadButton())
const fieldText = (item: string) => squeeze(screen.getByRole('group', { name: item }).textContent)

const typedAs = (name: string) => `入力したときの名前：${name}`
const copiedAs = (name: string) => `書き写したときの名前：${name}`
const nowNamed = (before: string, now: string) => `「${before}」は「${now}」に名前が変わりました。紙と見比べてください。`
const savedAs = (before: string, now: string) => `「${before}」の答えは、「${now}」という名前で保存されています。紙と見比べてください。`
const savedNotices = () => mainText().split('という名前で保存されています').length - 1
const expectQuiet = () => {
  for (const text of ['入力したときの名前', 'に名前が変わりました', 'という名前で保存されています']) expect(mainText()).not.toContain(text)
}
const seen = (text: string) => waitFor(() => expect(mainText()).toContain(text))
const storedNames = (server: ItemServer) => ((server.at['e-1'].questionnaire!.entry as Json).answers as Json[]).map((a) => [a.itemName, a.presence ?? a.text])

async function open(answers: readonly Json[] | null, facility: ItemRow[]): Promise<ItemServer> {
  const server = serveItems({ 'e-1': questionnaire('q-1', answers) }, [...standardRows(), ...facility])
  show(asClerk)
  await openQuestionnaire('e-1')
  await screen.findByRole('group', { name: facility[0]!.name })
  return server
}
const tobaccoIs = (label: string, item = 'お酒') => waitFor(() => expect(checked(item)).toEqual([label]))

describe('V-QS-12（S2。HZ-625 と同じ、書きかけと読み直しの道）：読み直しで名前が変わった書きかけは、問いが入れ替わったことを出し続け、保存の後も入力したときの名前で知らせる', () => {
  it('(a) 答えのない問診で「たばこ」の「なし」を選び、名前が「お酒」に変わり、［読み直す］→ 保存', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    reread()
    await tobaccoIs('なし')
    expect(screen.queryByRole('group', { name: 'たばこ' })).toBeNull()
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
    await seen(nowNamed('たばこ', 'お酒'))
    // 保存は止めず、自動でも送らない
    expect(sentEntries(server)).toEqual([])
    expect(disabled(footButton('書き写しを保存する'))).toBe(false)
    save()
    await seen('書き写しを保存しました')
    await seen(savedAs('たばこ', 'お酒'))
    expect(savedNotices()).toBe(1)
    expect(sentEntries(server).map(answersOf)).toEqual([[['item-tobacco', 'no', null]]])
    expect(storedNames(server)).toEqual([['お酒', 'no']])
    // 書きかけでなくなったので、欄の下の注記は消える（書き写したときの名前も今の名前と同じ）
    expect(fieldText('お酒')).not.toContain('入力したときの名前')
    expect(fieldText('お酒')).not.toContain('書き写したときの名前')
  })

  it('(b) 別の書きかけの項目が使わないになって保存が 400 → 読み直した知らせに両方の項目を書く → 使わない項目の入力を捨てて保存', async () => {
    const server = await open(null, [tobaccoRow(), supplementRow()])
    choose('たばこ', 'なし')
    choose('サプリメント', 'あり')
    type(group('サプリメント').getByRole('textbox'), '週に3回くらい')
    server.rename('item-tobacco', 'お酒')
    server.setActive('item-supplement', false)
    save()
    await seen('書き写しを保存できませんでした。入力は残っています。問診の項目を読み直しました。')
    await seen('「サプリメント」は使わない項目になったので、書き写せません。')
    await seen(nowNamed('たばこ', 'お酒'))
    expect(checked('お酒')).toEqual(['なし'])
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
    expect(server.at['e-1'].questionnaire).toMatchObject({ changeNumber: 3, entry: null })
    // 使わなくなった項目の入力は、読める形で残り、捨てるまで保存できない
    expect(mainText()).toContain('この入力は保存できません。残すときは、自由記述に書いてください。')
    expect(disabled(footButton('書き写しを保存する'))).toBe(true)
    expect(mainText()).toContain('使わない項目の入力を捨てると保存できます。')
    fireEvent.click(screen.getByRole('button', { name: 'この入力を捨てる' }))
    save()
    await seen(savedAs('たばこ', 'お酒'))
    expect(sentEntries(server).map(answersOf)).toEqual([[['item-tobacco', 'no', null], ['item-supplement', 'yes', '週に3回くらい']], [['item-tobacco', 'no', null]]])
  })

  it('(c) 別の職員の保存で 409 → 読み直し → 保存。別の職員の主訴を残し、読み直した番号で送る', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    otherSaves(server, [answer('chief_complaint', null, 'のどが渇く')])
    save()
    await seen('先に変更しました')
    await tobaccoIs('なし')
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
    await seen(nowNamed('たばこ', 'お酒'))
    expect(sentEntries(server)).toHaveLength(1)
    save()
    await seen(savedAs('たばこ', 'お酒'))
    const last = sentEntries(server).at(-1)!
    expect(last.expectedChangeNumber).toBe(4)
    expect(answersOf(last)).toEqual(expect.arrayContaining([['item-tobacco', 'no', null], ['item-chief_complaint', null, 'のどが渇く']]))
  })

  it('(d) 読み直した後に「あり」に選び直しても、覚えた名前は替わらない', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    reread()
    await tobaccoIs('なし')
    choose('お酒', 'あり')
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
    save()
    await seen(savedAs('たばこ', 'お酒'))
    expect(storedNames(server)).toEqual([['お酒', 'yes']])
  })

  it('(d) の対：未入力に戻して書きかけでなくなった後に入れ直した答えは、今の名前への答えとして扱い、注記も注意も出さない', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    reread()
    await tobaccoIs('なし')
    fireEvent.click(group('お酒').getByRole('button', { name: '未入力に戻す' }))
    expect(fieldText('お酒')).not.toContain('入力したときの名前')
    choose('お酒', 'なし')
    expect(fieldText('お酒')).not.toContain('入力したときの名前')
    save()
    await seen('書き写しを保存しました')
    await settle()
    expect(savedNotices()).toBe(0)
  })

  it('(e) 項目の一覧だけ読み直せない：前の欄と入力を残し、名前が前のものだと書く。次に読めたら、変わった名前を知らせる', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    once(server, 'GET', /^\/api\/questionnaire-items$/, () => problem(500, 'internal-error'))
    reread()
    await seen('問診の項目を読み直せませんでした。欄の名前は、前に読んだものです。［読み直す］を押してください。')
    expect(checked('たばこ')).toEqual(['なし'])
    expect(mainText()).not.toContain('に名前が変わりました')
    reread()
    await tobaccoIs('なし')
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
    await seen(nowNamed('たばこ', 'お酒'))
    expect(mainText()).not.toContain('問診の項目を読み直せませんでした')
  })

  it('(e) 保存の 400 の後に項目の一覧を読み直せない：「読み直しました」と書かず、欄と入力を残す', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.setActive('item-tobacco', false)
    once(server, 'GET', /^\/api\/questionnaire-items$/, () => problem(500, 'internal-error'))
    save()
    await seen('書き写しを保存できませんでした。入力は残っています。')
    await seen('問診の項目を読み直せませんでした。欄の名前は、前に読んだものです。［読み直す］を押してください。')
    expect(mainText()).not.toContain('問診の項目を読み直しました')
    expect(checked('たばこ')).toEqual(['なし'])
  })

  it('(f) 名前が元に戻ったら、注記も注意も消え、保存の後にも出さない', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    reread()
    await seen(nowNamed('たばこ', 'お酒'))
    server.rename('item-tobacco', 'たばこ')
    reread()
    await tobaccoIs('なし', 'たばこ')
    await settle()
    expectQuiet()
    save()
    await seen('書き写しを保存しました')
    await settle()
    expectQuiet()
  })

  it('60秒ごとの読み直しでは項目の一覧を読まず、欄の名前を変えない（6の3）', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:05')) })
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    const reads = itemReads(server).length
    await passMinute()
    expect(itemReads(server)).toHaveLength(reads)
    expect(checked('たばこ')).toEqual(['なし'])
    expect(mainText()).not.toContain('お酒')
  })

  it('項目の一覧の読み直しが追い越されても、遅れて届いた古い一覧で名前を戻さない（PR #1218 のセキュリティ R4）', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    const old = itemsBody(server.rows)
    const held = holder()
    once(server, 'GET', /^\/api\/questionnaire-items$/, held.hold)
    reread()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    server.rename('item-tobacco', 'お酒')
    // 読んでいる間は［読み直す］を押せなくする作りなら、追い越しは起きない。届けてから押す
    if (rereadButton().disabled) await held.deliver(0, () => reply(old))
    reread()
    await tobaccoIs('なし')
    await held.deliver(0, () => reply(old))
    await settle()
    expect(checked('お酒')).toEqual(['なし'])
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
  })
})

describe('V-QS-5（保存・読み直しの道。QS-e）：書いている間に使わない項目になった入力を、黙って消さず、送らない。捨てると、ほかの欄の入力を保存できる', () => {
  it.each([
    ['保存が 400 で断られた後', () => save()],
    ['［読み直す］の後', () => reread()],
    ['別の職員の保存で 409 の後', (server: ItemServer) => {
      otherSaves(server, [answer('allergies', 'no')])
      save()
    }],
  ] as const)('%s', async (_, arrive) => {
    const server = await open(null, [supplementRow()])
    choose('サプリメント', 'あり')
    type(group('サプリメント').getByRole('textbox'), '週に3回くらい')
    type(chief(), 'だるい')
    server.setActive('item-supplement', false)
    arrive(server)
    await seen('この入力は保存できません。残すときは、自由記述に書いてください。')
    const text = mainText()
    for (const part of ['サプリメント', 'あり', '週に3回くらい']) expect(text).toContain(part)
    expect(chief().value).toBe('だるい')
    expect(disabled(footButton('書き写しを保存する'))).toBe(true)
    expect(text).toContain('使わない項目の入力を捨てると保存できます。')
    const before = sentEntries(server).length
    fireEvent.click(screen.getByRole('button', { name: 'この入力を捨てる' }))
    expect(mainText()).not.toContain('週に3回くらい')
    save()
    await seen('書き写しを保存しました')
    const sent = sentEntries(server)
    expect(sent).toHaveLength(before + 1)
    expect(answersOf(sent.at(-1)!)).toContainEqual(['item-chief_complaint', null, 'だるい'])
    expect(answersOf(sent.at(-1)!).map((a) => a[0])).not.toContain('item-supplement')
  })
})

describe('V-QS-6：保存の後に、答えごとに名前を比べて知らせる', () => {
  const stored = () => [itemAnswer(tobaccoRow(), 'yes'), answer('chief_complaint', null, 'のどが渇く')]

  it('(a) 書きかけの欄：名前が変わったことを知らずに保存した', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'あり')
    server.rename('item-tobacco', 'お酒')
    save()
    await seen('書き写しを保存しました')
    await seen(savedAs('たばこ', 'お酒'))
    await tobaccoIs('あり')
  })

  it('(b) 触っていない欄：主訴だけを直して保存しても、名前の変わった項目ごとに1つずつ知らせる', async () => {
    const server = await open([...stored(), itemAnswer(workRow(), null, '立ち仕事')], [tobaccoRow(), workRow()])
    type(chief(), 'だるい')
    server.rename('item-tobacco', 'お酒')
    server.rename('item-work', '運動')
    save()
    await seen(savedAs('たばこ', 'お酒'))
    await seen(savedAs('仕事の内容', '運動'))
    expect(savedNotices()).toBe(2)
  })

  it.each([
    ['書きかけの欄', null, () => choose('たばこ', 'なし')],
    ['触っていない欄', stored(), () => type(chief(), 'だるい')],
  ] as const)('(c) 保存は通ったが読み直しに失敗し、［読み直す］で読めたときに知らせる：%s', async (_, answers, input) => {
    const server = await open(answers, [tobaccoRow()])
    input()
    server.rename('item-tobacco', 'お酒')
    once(server, 'GET', /^\/api\/encounters\/e-1\/questionnaire$/, () => problem(500, 'internal-error'))
    save()
    await waitFor(() => expect(sentEntries(server)).toHaveLength(1))
    await settle()
    expect(savedNotices()).toBe(0)
    reread()
    await seen(savedAs('たばこ', 'お酒'))
    expect(sentEntries(server)).toHaveLength(1)
  })

  it('(d) 保存の応答が届かず、［読み直す］で同じ内容が保存されていた：書きかけを外すときに、比べずに終わらせない', async () => {
    const server = await open(null, [tobaccoRow()])
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    once(server, 'POST', entriesPath, async (call) => {
      await server.process(call)
      throw new TypeError('offline')
    })
    save()
    await seen('書き写しを保存できたか確かめられませんでした')
    expect(mainText()).not.toContain('保存できませんでした')
    expect(savedNotices()).toBe(0)
    reread()
    await seen(savedAs('たばこ', 'お酒'))
    expect(fieldText('お酒')).not.toContain('入力したときの名前')
    expect(sentEntries(server)).toHaveLength(1)
  })

  it.each([
    ['(a) の道', async () => undefined],
    ['(c) の道', async (server: ItemServer) => once(server, 'GET', /^\/api\/encounters\/e-1\/questionnaire$/, () => problem(500, 'internal-error'))],
    ['(d) の道', async (server: ItemServer) =>
      once(server, 'POST', entriesPath, async (call) => {
        await server.process(call)
        throw new TypeError('offline')
      })],
  ] as const)('(e) 名前が変わらないときは出さない：%s', async (_, breakIt) => {
    const server = await open(stored(), [tobaccoRow()])
    choose('たばこ', 'なし')
    await breakIt(server)
    save()
    await waitFor(() => expect(sentEntries(server)).toHaveLength(1))
    await settle()
    reread()
    await waitFor(() => expect(footButton('確認済みにする').disabled).toBe(false))
    expect(checked('たばこ')).toEqual(['なし'])
    expectQuiet()
  })

  it.each([
    ['書きかけの欄', () => choose('たばこ', 'なし')],
    ['触っていない欄', () => type(chief(), 'だるい')],
  ] as const)('保存した問診と、読み直した問診が違う（保存の直後に、別の職員が、版の番号がもっと大きい別の問診に付け替えた）ときは、別の問診の答えの名前と比べて知らせない：%s（臨床安全 R1。HZ-605 と同じ型）', async (_, input) => {
    const server = await open(stored(), [tobaccoRow()])
    input()
    server.rename('item-tobacco', 'お酒')
    once(server, 'POST', entriesPath, async (call) => {
      const response = await server.process(call)
      // 別の問診の版は、保存した版より大きくする。同じか小さいと「版が進んでいない」で先に外れ、問診の ID を照らさなくても通ってしまう（PR #1238 のセキュリティ M1・臨床安全 M1）
      expect(server.at['e-1'].questionnaire).toMatchObject({ questionnaireId: 'q-1', entry: { versionNumber: 2 } })
      const others = [itemAnswer(tobaccoRow(), 'unknown', null, 'お酒'), answer('chief_complaint', null, '別の問診の主訴')]
      server.at['e-1'].questionnaire = questionnaire('q-2', others, { changeNumber: 9, entry: entry(others, { versionNumber: 5 }) })
      return response
    })
    save()
    await waitFor(() => expect(sentEntries(server)).toHaveLength(1))
    await settle()
    if (chief().value !== '別の問診の主訴') reread()
    await waitFor(() => expect(chief().value).toBe('別の問診の主訴'))
    await settle()
    expect(savedNotices()).toBe(0)
  })
})

describe('6の1・2（V-QS-3・V-QS-4 のうち、画面Q の欄の注記だけ。ほかの面は通し試験）：書き写したときと今で、項目が違うことを欄の下に出す', () => {
  it('名前が変わった項目：保存されている答えの欄に「書き写したときの名前」。書きかけの間に変わったら「入力したときの名前」と両方を出す', async () => {
    const server = await open([itemAnswer(tobaccoRow(), 'yes', null, '喫煙')], [tobaccoRow()])
    expect(checked('たばこ')).toEqual(['あり'])
    expect(fieldText('たばこ')).toContain(copiedAs('喫煙'))
    expect(fieldText('たばこ')).not.toContain('入力したときの名前')
    choose('たばこ', 'なし')
    server.rename('item-tobacco', 'お酒')
    reread()
    await tobaccoIs('なし')
    expect(fieldText('お酒')).toContain(copiedAs('喫煙'))
    expect(fieldText('お酒')).toContain(typedAs('たばこ'))
  })

  it('使わない項目の答えの欄：残り、未入力に戻すと入れ直せないことを書く。使う項目の欄には書かない', async () => {
    const note = '今は使わない項目です。未入力に戻して保存すると、入れ直せません。'
    await open([itemAnswer(supplementRow(), 'no'), itemAnswer(tobaccoRow(), 'no')], [tobaccoRow(), { ...supplementRow(), active: false }])
    expect(checked('サプリメント')).toEqual(['なし'])
    expect(fieldText('サプリメント')).toContain(note)
    expect(fieldText('たばこ')).not.toContain(note)
  })
})

describe('主な防御（書いた答えの問いが、黙って別の問いに入れ替わらない）：入力・未入力に戻す・主訴の入力・項目の名前の変更・60秒の経過・［読み直す］・保存の順番を乱数で入れ替えても、名前のずれは欄の下と保存の後に必ず出て、ずれのないときは出ない（種は 546・5463・54603）', () => {
  it.each([546, 5463, 54603])('種 %i', { timeout: 120_000 }, async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(list: readonly T[]): T => list[Math.floor(random() * list.length)]!
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:05')) })
    const server = await open(null, [tobaccoRow()])
    const labels = { yes: 'あり', no: 'なし', unknown: '分からない' } as const
    type Presence = keyof typeof labels
    let current = 'たばこ' // サーバーの項目の名前
    let shown = 'たばこ' // 画面が最後に読んだ名前
    type Known = { name: string; presence: Presence } | null
    let stored = null as Known
    let draft = null as Known
    let chiefDraft = false
    let unique = 0
    const operations: string[] = []
    let [notes, notices, quietSaves] = [0, 0, 0]
    // 選ばれただけでなく、実際に行えた（条件で飛ばされなかった）回数
    const all = ['入力', '未入力に戻す', '主訴の入力', '名前の変更', '60秒', '読み直す', '保存'] as const
    type Operation = (typeof all)[number]
    const done = Object.fromEntries(all.map((o) => [o, 0])) as Record<Operation, number>
    // 始めの2つは決まった並び：保存されている答えがないうちに入力して未入力に戻す（最初の保存の後は行えないので、乱数に任せると一度も行えない種がある）。
    // 乱数を使わないので、続く70回の並びは、この2つを足す前と同じ
    const fixed: readonly Operation[] = ['入力', '未入力に戻す']

    for (let i = 0; i < fixed.length + 70; i++) {
      const at = () => `種 ${seed}：${operations.join(' → ')}`
      const operation: Operation = fixed[i] ?? pick(['入力', '入力', '入力', '未入力に戻す', '主訴の入力', '名前の変更', '名前の変更', '60秒', '読み直す', '読み直す', '保存', '保存'] as const)
      operations.push(operation)
      const skipped = (operation === '未入力に戻す' && (stored !== null || draft === null)) || (operation === '保存' && draft === null && !chiefDraft)
      if (operation === '入力') {
        const presence = i < fixed.length ? 'yes' : pick(['yes', 'no', 'unknown'] as const)
        choose(shown, labels[presence])
        if (stored?.presence === presence) draft = null
        else draft = { name: draft?.name ?? shown, presence }
      } else if (operation === '未入力に戻す') {
        // 保存されている答えを消す操作は、この試験では行わない（消した後は比べる答えがない）
        if (stored === null && draft !== null) {
          fireEvent.click(group(shown).getByRole('button', { name: '未入力に戻す' }))
          draft = null
        }
      } else if (operation === '主訴の入力') {
        type(chief(), `主訴${++unique}`)
        chiefDraft = true
      } else if (operation === '名前の変更') {
        current = pick(['たばこ', 'お酒', '運動'].filter((n) => n !== current))
        server.rename('item-tobacco', current)
      } else if (operation === '60秒') await passMinute()
      else if (operation === '読み直す') {
        reread()
        shown = current
        await screen.findByRole('group', { name: shown })
        await settle(20)
        expect(mainText().includes('に名前が変わりました'), at()).toBe(draft !== null && draft.name !== shown)
        if (draft !== null && draft.name !== shown) expect(mainText(), at()).toContain(nowNamed(draft.name, shown))
      } else if (draft !== null || chiefDraft) {
        const sent = sentEntries(server).length
        const before = (draft ?? stored)?.name ?? null
        save()
        await waitFor(() => expect(sentEntries(server), at()).toHaveLength(sent + 1))
        await waitFor(() => expect(mainText(), at()).toContain('書き写しを保存しました'))
        await settle(20)
        shown = current
        if (draft !== null || stored !== null) stored = { name: current, presence: (draft ?? stored)!.presence }
        draft = null
        chiefDraft = false
        const expected = before !== null && before !== current
        expect(savedNotices(), at()).toBe(expected ? 1 : 0)
        if (expected) {
          expect(mainText(), at()).toContain(savedAs(before, current))
          notices++
        } else quietSaves++
      }
      if (!skipped) done[operation]++
      // どの順番でも：欄は最後に読んだ名前で、選びは最後に入れた答え。ずれている間だけ、欄の下に覚えた名前が出る
      const field = fieldText(shown)
      const now = draft ?? stored
      expect(checked(shown), at()).toEqual(now === null ? [] : [labels[now.presence]])
      const typed = draft !== null && draft.name !== shown
      expect(field.includes('入力したときの名前'), at()).toBe(typed)
      if (typed) {
        expect(field, at()).toContain(typedAs(draft!.name))
        notes++
      }
      expect(field.includes('書き写したときの名前'), at()).toBe(stored !== null && stored.name !== shown)
    }
    // 空振りでないこと
    for (const o of all) expect(done[o], `「${o}」を一度も行えていない。${operations.join(' → ')}`).toBeGreaterThan(0)
    expect(notes, operations.join(' → ')).toBeGreaterThan(0)
    expect(notices, operations.join(' → ')).toBeGreaterThan(0)
    expect(quietSaves, operations.join(' → ')).toBeGreaterThan(0)
  })
})
