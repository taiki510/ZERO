// 文書の写しの窓（#550 の残り）の受入テスト：窓を開いてから刷るまでに、出所や登録が変わったとき。窓で見せていない「※」・登録の変化の文が載った紙を刷らず、読み直した内容で確かめ直させる。実装より先に qa が書いた。
// 仕様：#550 の【画面の設計】写しの窓の追補の5・6 と、【相談への答え】architect の3節（紙の照らし方。版の状態のほかは、全ページがちょうど同じときだけ刷る）、docs/specs/documents.md 26.5（版の状態だけが変わったとき）。
// 「違う紙」（患者・文書・版・本文が違う）は documentsCopy.acceptance.test.tsx、読み直しが遅れて届いたときは documentsCopyLate.acceptance.test.tsx。架空の患者・職員・値だけを使う。
import { waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  again, checkAll, checks, copyPost, copyText, copyWin, earlier, fillPage, focusText, inWin, json, LITERAL, MARKED, mixed, mouse, openCopyDesk, openSelected, outsidePaper, page, paperSeen, papersOnPage, patientRead, pause, physician, pressable, printed, purposes, readyCopy, RECHECK, runCopy, sendCopy, sentRows,
  sheets, sourceOf, squeeze, tap, UNKNOWN, UNREAD, versionRead, waitPage, withValues,
} from './documentsCopyKit.test'
import type { CopyDesk, Sheets } from './documentsCopyKit.test'

vi.setConfig({ testTimeout: 30_000 })

const start = async (prepare: (c: CopyDesk) => void = () => undefined, make: (c: CopyDesk) => void = (c) => c.put(withValues('doc-1'))): Promise<CopyDesk> => {
  const c = openCopyDesk(physician, (x) => { make(x); prepare(x) })
  await openSelected(c, '療養計画書')
  return c
}
/** 達成の目標を、前の計画（doc-aug）から写した文書にする。 */
const fromPlan = (c: CopyDesk) => {
  c.put(earlier('doc-aug'), { title: '前の計画' })
  const d = c.find('doc-1')
  d.cells = { ...d.cells, goal: { text: '前回の目標の文', copiedFrom: 'doc-aug-v1' } }
  c.fact(d).versions[0]!.cells = d.cells
}
const superseded = (c: CopyDesk) => { sourceOf(c, 'w-today').state = 'superseded' }
const WEIGHT = '体重に「※出所が訂正された」が付きました。'
const NEITHER = '合わなかった'
const nothingOut = () => { expect(printed).toEqual([]); expect(papersOnPage()).toEqual([]) }
/** 「印が変わった」の知らせにフォーカスが移るまで待ち、その文を返す。 */
const notice = async (): Promise<string> => {
  await waitFor(() => expect(focusText()).toContain(squeeze(MARKED)))
  return focusText()
}
const requestIds = (c: CopyDesk) => c.of(copyPost).map((k) => k.body.requestId)

type Change = readonly [name: string, prepare: (c: CopyDesk) => void, happen: (c: CopyDesk) => void, said: readonly string[], mark: string, stays: boolean]
const changes: readonly Change[] = [
  ['予診の訂正', () => undefined, superseded, [WEIGHT], '※出所が訂正された', true],
  ['予診の取消', () => undefined, (c) => { sourceOf(c, 'w-today').state = 'withdrawn' }, ['体重に「※出所が取消された」が付きました。'], '※出所が取消された', true],
  ['取り込めていない訂正', () => undefined, (c) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }, ['HbA1cに「※取り込めていない訂正あり」が付きました。'], '※取り込めていない訂正あり', true],
  ['写した元の訂正', fromPlan, (c) => c.corrected('doc-aug'), ['達成の目標に「※写した元が訂正された」が付きました。'], '※写した元が訂正された', true],
  ['写した元の取消', fromPlan, (c) => c.cancelledElsewhere('doc-aug'), ['達成の目標に「※写した元が取消された」が付きました。'], '※写した元が取消された', true],
  ['氏名の登録', () => undefined, (c) => c.rename('p-1', '仮名 春子', 'カメイ ハルコ'), ['紙の頭に「※確定の後に、氏名の登録が変わった」が付きました。'], '※確定の後に、氏名の登録が変わった', true],
  ['生年月日の登録', () => undefined, (c) => c.fixBirth('p-1', '1958-03-15'), ['紙の頭に「※確定の後に、生年月日の登録が変わった」が付きました。'], '※確定の後に、生年月日の登録が変わった', true],
  // 並ぶ欄は、「※」のすぐ上の行の文で名指す
  ['病名の版（転帰などの更新）', (c) => c.withDisease('doc-1'), (c) => { sourceOf(c, 'dis-1').state = 'superseded' }, ['2型糖尿病', '「※新しい版に変わった」が付きました。'], '※新しい版に変わった', true],
  ['病名の版（訂正）', (c) => c.withDisease('doc-1'), (c) => { c.diseaseCorrected = true; sourceOf(c, 'dis-1').state = 'superseded' }, ['2型糖尿病', '「※出所が訂正された」が付きました。'], '※出所が訂正された', true],
  ['取り込めていない訂正が取り込まれて、印が消えた', (c) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }, (c) => { sourceOf(c, 'a-nov').blocked = null }, ['HbA1cの「※取り込めていない訂正あり」がなくなりました。'], '※取り込めていない訂正あり', false],
]

describe('REQ-331 HZ-588 窓を開いた後に、紙に出る印が変わった：窓で見せていない印の載った紙は出さない', () => {
  it.each(changes)('%s：紙を置かず印刷の画面を開かず、変わった印を名指して知らせ、版と患者を読み直した中身で、目的を残して確かめ直させる。新しい requestId でだけ刷れる', async (_n, prepare, happen, said, mark, stays) => {
    const c = await start(prepare)
    await readyCopy('紹介・情報提供')
    expect(paperSeen().includes(mark), '場面：開いたときの紙の印').toBe(!stays)
    const [versions, patients] = [c.of(versionRead).length, c.of(patientRead).length]
    happen(c)
    await sendCopy()

    const text = await notice()
    for (const t of ['変わった印：', ...said, RECHECK]) expect(text, t).toContain(squeeze(t))
    await waitFor(() => expect(c.of(versionRead).length, '版を読み直していない').toBeGreaterThan(versions))
    await waitFor(() => expect(c.of(patientRead).length, '患者を読み直していない').toBeGreaterThan(patients))
    await waitFor(() => expect(paperSeen().includes(mark), '窓の紙が、読み直した内容になっていない').toBe(stays))
    nothingOut()
    expect(page()).not.toContain(NEITHER)
    expect(purposes(), '選んだ目的が残っていない').toEqual(['紹介・情報提供'])
    expect(c.copies, 'サーバーには、紙を出さなかった印刷の記録が残る').toHaveLength(1)

    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
    expect(new Set(requestIds(c)).size, '前の requestId を使い回した').toBe(2)
    expect(c.of(copyPost).map((k) => [k.body.versionId, k.body.purpose])).toEqual([['doc-1-v1', 'referral'], ['doc-1-v1', 'referral']])
  })

  it('氏名の登録が変わった：窓の患者の氏名も、読み直した今の登録に替わる（紙の氏名は確定した時点のまま）', async () => {
    const c = await start()
    await readyCopy()
    c.rename('p-1', '仮名 春子', 'カメイ ハルコ')
    await sendCopy()
    await notice()
    await waitFor(() => expect(outsidePaper()).toContain('仮名春子'))
    expect(paperSeen()).toContain('架空春子')
    expect(paperSeen()).not.toContain('仮名春子')
  })

  it('HZ-589 別の患者の値が載る版：付けたチェックは全部外れ、付け直すまで押せない', async () => {
    const c = await start(undefined, (x) => mixed(x))
    await readyCopy()
    sourceOf(c, 'a-cre').state = 'withdrawn'
    await sendCopy()
    const text = await notice()
    for (const t of ['クレアチニン', '「※出所が取消された」が付きました。']) expect(text, t).toContain(t)
    nothingOut()
    await waitFor(() => expect(checks(copyWin()).map((x) => x.checked)).toEqual([false, false]))
    expect(purposes()).toEqual(['開示の求め'])
    expect(pressable(runCopy())).toBe(false)
    checkAll()
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
    expect(c.of(copyPost).map(sentRows)).toEqual([['row-a-ldl', 'row-a-nov'], ['row-a-ldl', 'row-a-nov']])
  })

  it('結果が分からない後の送り直しの 200 でも同じ：最初の印刷の前に変わっていれば、サーバーは 409 でなく、見ていない印の紙を返す', async () => {
    const c = await start()
    await readyCopy()
    superseded(c)
    c.lose(copyPost)
    await sendCopy()
    await waitFor(() => expect(copyText()).toContain(squeeze(UNKNOWN)))
    await tap(again(), '［もう一度試す］')
    expect(await notice()).toContain(squeeze(WEIGHT))
    nothingOut()
    await waitFor(() => expect(paperSeen()).toContain('※出所が訂正された'))
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
    const [first, resent, fresh] = requestIds(c)
    expect([resent === first, fresh === first]).toEqual([true, false])
  })

  it('「※」が1段増えて1枚が2枚になり、「（続き）」が付いた紙：「違う紙」とは言わない', async () => {
    const c = await start((x) => fillPage(x))
    await readyCopy()
    expect(sheets(), '場面：開いたときは1枚').toHaveLength(1)
    superseded(c)
    await sendCopy()
    const text = await notice()
    expect(text).toContain(squeeze(WEIGHT))
    expect(text).not.toContain('（続き）')
    expect(page()).not.toContain(NEITHER)
    nothingOut()
    await waitFor(() => expect(sheets()).toHaveLength(2))
    expect(sheets()[1]).toContain('（続き）')
    expect(outsidePaper()).toContain(squeeze('刷る内容（全 2枚）'))
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
  })

  it('「※」が隣の欄へ移っただけの紙（文と「※」の並びは同じで、欄の名前の位置だけが違う）でも刷らない', async () => {
    const c = await start((x) => { fromPlan(x); x.corrected('doc-aug') })
    await readyCopy()
    c.answer(copyPost, () => {
      const body = c.copyBody(c.find('doc-1'), 1)
      const { lines } = (body.paper as Sheets).pages[0]!
      const at = lines.findIndex((l) => l.isState)
      const [mark, next] = [lines[at]!, lines[at + 1]!]
      if (mark.text !== '※写した元が訂正された' || next.label !== '行動の目標' || next.text !== '') throw new Error('場面の誤り：「※」の次が空の欄でない')
      lines.splice(at, 2, next, mark)
      return json(body, 201)
    })
    await sendCopy()
    await waitFor(() => expect(copyText()).toMatch(/印が変わ(ったため|りました)/))
    nothingOut()
    expect(page()).not.toContain(NEITHER)
  })

  it('印と版の状態が両方変わった（訂正の確定と、出所の訂正）：刷らない。読み直した窓も第1版のままで、確かめ直すと第1版が出る', async () => {
    const c = await start()
    await readyCopy()
    c.corrected('doc-1')
    superseded(c)
    await sendCopy()
    expect(await notice()).toContain(squeeze(WEIGHT))
    nothingOut()
    expect(page()).not.toContain('刷る間に、版の状態が変わりました')
    await waitFor(() => expect(outsidePaper()).toContain('訂正済み（第2版に置き換え）'))
    expect(outsidePaper()).toContain('第1版')
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
  })

  it('3件変わった：知らせは先頭の2件と「ほか 1件」。3件とも、窓の中身の印で見える', async () => {
    const c = await start(fromPlan)
    await readyCopy()
    superseded(c)
    sourceOf(c, 'a-nov').blocked = 'rj-1'
    c.corrected('doc-aug')
    await sendCopy()
    const text = await notice()
    expect(text.split('「※').length - 1).toBe(2)
    expect(text).toContain('ほか1件')
    nothingOut()
    await waitFor(() => expect(paperSeen()).toContain('※出所が訂正された'))
    for (const t of ['※取り込めていない訂正あり', '※写した元が訂正された']) expect(paperSeen(), t).toContain(t)
  })
})

describe('REQ-331 HZ-104 続けて押した2回目で刷らない（UI-5-6）：目的が残り、チェックのない版では、読み直した直後に同じ場所のボタンがまた押せる', () => {
  const cases: readonly (readonly [string, (c: CopyDesk) => void, (c: CopyDesk) => void, string])[] = [
    ['印が変わった（内容の短い版）', () => undefined, superseded, '紙に出る印が変わった'],
    ['印が変わった（内容の長い版）', fillPage, superseded, '紙に出る印が変わった'],
    ['409（別の患者の値だった1件が、元の患者に戻った）', (c) => { sourceOf(c, 'a-nov').state = 'unlinked' }, (c) => { sourceOf(c, 'a-nov').state = 'current' }, '刷る内容が変わりました'],
  ]
  it.each(cases.flatMap(([name, prepare, happen, said]) => [150, 600].map((ms) => [name, ms, prepare, happen, said] as const)))('%s の読み直しが終わって %i ミリ秒後の押し：送らず、印刷の画面を開かない。間を置いて押せば刷れる', async (_n, ms, prepare, happen, said) => {
    const c = await start(prepare)
    await readyCopy()
    happen(c)
    const reread = c.hold(versionRead)
    mouse(runCopy())
    await waitFor(() => expect(reread.arrived(), '読み直していない').toBe(true))
    await reread.release()
    await waitFor(() => expect(copyText()).toContain(said))
    await pause(ms)
    mouse(runCopy())
    await pause(100)
    expect(c.of(copyPost), '続けて押した2回目を送った').toHaveLength(1)
    nothingOut()
    await pause(1100)
    expect(checks(copyWin())).toEqual([])
    mouse(runCopy())
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(c.of(copyPost)).toHaveLength(2)
  })
})

describe('HZ-588 UI-6-11 印が変わった後の読み直しに失敗した', () => {
  it('前の中身を出さず「この版を読み込めませんでした。」とし、刷らせない。［読み直す］で読めれば、新しい中身で、目的を残して確かめ直せる', async () => {
    const c = await start()
    await readyCopy()
    superseded(c)
    let failing = true
    c.answer((k) => failing && versionRead(k), () => json({ status: 500 }, 500), true)
    await sendCopy()
    await waitPage(UNREAD)
    expect(sheets()).toEqual([])
    for (const t of ['58.4kg', '目標の文', squeeze(LITERAL)]) expect(copyText(), t).not.toContain(t)
    expect(pressable(runCopy())).toBe(false)
    nothingOut()
    expect(c.of(copyPost)).toHaveLength(1)
    failing = false
    await tap(inWin(copyWin(), '読み直す'), '［読み直す］')
    await waitFor(() => expect(paperSeen()).toContain('※出所が訂正された'))
    expect(copyText()).not.toContain(UNREAD)
    expect(purposes()).toEqual(['開示の求め'])
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
    expect(new Set(requestIds(c)).size).toBe(2)
  })
})
