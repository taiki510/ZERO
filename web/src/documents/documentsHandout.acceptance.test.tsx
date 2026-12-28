// 文書の印刷の窓と交付の窓（#550 の E2b）の受入テスト。実装より先に qa が書いた。
// 仕様：docs/specs/documents.md 20.8・20.9・20.13・20.17（DOC-V10・V11・V12・V14）、6.8・6.9（断る順と送り直し）。架空の患者・職員・値だけを使う。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  afterPrint, ALREADY, button, checks, choose, chosen, clerk, close, documentRead, documentsLabel, enterDocuments, expectStopped, fixedPlan, focusKept, focusText, giveReason, HANDED, HANDOVER, handoverPost, handoverWin, haruko2, inWin, json, know, lastSent, LITERAL, methodsRead, near, NO_HAND, nurse,
  OLD, open, openBilling, openDocuments, openHandover, openPrint, openSelected, page, paperElement, papersOnPage, patientRead, pause, press, pressable, PRINT, printed, printPost, printThrough, printWin, problem, REASON, record, runHandover, runPrint, select, shut, sourceOf, squeeze,
  NOW, tap, textOf, waitPage, withValues,
} from './documentsCounterKit.test'
import type { Counter, Doc } from './documentsCounterKit.test'
import html from '../../index.html?raw'

vi.setConfig({ testTimeout: 20_000 })

const TITLE = '療養計画書A'
const SAME = '紙の氏名が前のものであることと、渡す相手がこの患者であることを確かめた'
const OLD_NAME = 'この紙の氏名は前のものです。確定した後に、患者の氏名が変わりました。'
const DO_NOT = 'この紙は渡さないでください。'
const KAMEI = ['仮名 春子', 'カメイ ハルコ'] as const
const start = async (prepare: (c: Counter) => void = () => undefined, session = clerk) => {
  const c = open([], session, (x) => { x.put(withValues('doc-1'), { title: TITLE }); prepare(x) })
  await openSelected(c, TITLE)
  return c
}
const only = (d: HTMLElement | null) => within(d!).getAllByRole('button').filter((b) => pressable(b)).map((b) => squeeze(b.textContent))

describe('REQ-331 印刷の窓：何を・誰の紙として刷るかを確かめてから、応答の紙だけを刷る', () => {
  it('患者・版・確定した医師・刷る内容の全体と枚数が出て、最初のフォーカスは［やめる］。送るのは文書の受付と版で、紙は1回だけ印刷の画面へ出る', async () => {
    const c = await start()
    const d = await openPrint()
    expect(d.getAttribute('aria-label') ?? d.querySelector('h2')?.textContent).toContain('を印刷する')
    for (const t of ['架空 春子', 'カクウ ハルコ', '0000101', '1958/03/14', '第1版', '架空 一郎', '目標の文〔doc-1〕', LITERAL, '1枚', '印刷は記録に残ります。渡したことは、印刷の後に別に記録します。']) expect(textOf(d), t).toContain(squeeze(t))
    expect(focusText()).toBe('やめる')
    expect(c.of(printPost)).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(printed[0]).toEqual({ papers: ['doc-1-v1#1'], others: '' })
    const sent = lastSent(c, printPost)
    expect(sent).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1', printKind: 'handout' })
    expect(typeof sent.requestId).toBe('string')
    expect(sent.purpose ?? null).toBeNull()
    expect(c.of(printPost)).toHaveLength(1)
  })

  it('DOC-V14（印刷の表示・用紙は通し試験）：印字の行の <b> は文字のまま置かれ、紙は #root の外にある。印刷が終わると中身が消える', async () => {
    await start()
    await openPrint()
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    const paper = paperElement()
    expect(paper).not.toBeNull()
    expect(squeeze(document.body.textContent)).toContain(squeeze(LITERAL))
    expect([...document.querySelectorAll('b')].some((b) => b.textContent === '山田さんの')).toBe(false)
    await afterPrint()
    expect(papersOnPage()).toEqual([])
  })

  it('［やめる］と Esc：印刷の記録を作らず、押したボタンへフォーカスが戻る', async () => {
    const c = await start()
    await shut(await openPrint())
    expect(printWin()).toBeNull()
    expect(document.activeElement).toBe(button(PRINT))
    const d = await openPrint()
    fireEvent.keyDown(d, { key: 'Escape' })
    await waitFor(() => expect(printWin()).toBeNull())
    expect(c.of(printPost)).toHaveLength(0)
  })

  it('2度押し：［印刷する］を続けて押しても、記録は1件・印刷の画面は1回', async () => {
    const c = await start()
    await openPrint()
    const held = c.hold(printPost)
    const b = runPrint()!
    fireEvent.click(b)
    fireEvent.click(b)
    await pause(150)
    if (pressable(runPrint())) fireEvent.click(runPrint()!)
    await held.release()
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(c.of(printPost)).toHaveLength(1)
    expect(c.fact(c.find('doc-1')).prints).toHaveLength(1)
  })

  it('応答がない：「できていない」と言い切らず、同じ requestId で送り直す。届いていれば印刷の記録は1件のまま', async () => {
    const c = await start()
    await openPrint()
    c.lose(printPost)
    await tap(runPrint())
    await waitPage('印刷の記録ができたか分かりません。紙は出ていません。')
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
    await tap(inWin(printWin(), 'もう一度試す'))
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(new Set(c.of(printPost).map((x) => x.body.requestId)).size).toBe(1)
    expect(c.fact(c.find('doc-1')).prints).toHaveLength(1)
  })

  it.each([['500', () => json({ status: 500 }, 500)], ['符号のない 400', () => json({ status: 400 }, 400)], ['404', () => new Response('', { status: 404 })]] as const)('応答がない後の送り直しが %s：前の記録が「できていない」とも言い切らず、紙も出さない', async (_n, reply) => {
    const c = await start()
    await openPrint()
    c.lose(printPost)
    c.answer(printPost, reply)
    await tap(runPrint())
    await tap(inWin(printWin(), 'もう一度試す'))
    await waitFor(() => expect(c.of(printPost)).toHaveLength(2))
    await pause()
    expect(printed).toHaveLength(0)
    expect(page()).not.toMatch(/印刷(の記録)?(は|を)(していません|できていません)|記録していません/)
    expect(printWin()).not.toBeNull()
  })

  it('403 access-reason-required（印刷の応答）：理由を選ばせ、その理由を付けて刷る', async () => {
    const c = await start()
    await openPrint()
    c.answer(printPost, () => problem(403, 'access-reason-required'))
    await tap(runPrint())
    await giveReason()
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(lastSent(c, printPost).accessReason).toBe(REASON)
  })

  it('HZ-592 印刷しただけでは交付済みにならない。閉じると未交付のまま、件数に残る', async () => {
    const c = await start()
    const d = await printThrough()
    expect(textOf(d)).toContain('第1版を印刷の画面に送りました（10:20。文書の番号DOC-1-OC-1-1。A4で1枚）。紙の氏名と文書の番号を確かめてください。')
    expect(textOf(d)).not.toContain('印刷しました')
    await shut(d)
    expect(c.of(handoverPost)).toHaveLength(0)
    expect(documentsLabel()).toBe('文書（未交付1）')
    await waitFor(() => expect(squeeze(screen.getByRole('region', { name: 'この患者の文書' }).textContent)).toContain('未交付'))
  })

  it('［紙が出なかった（もう一度印刷する）］：印刷の窓に戻り、新しい requestId で、2回目の印刷として記録する', async () => {
    const c = await start()
    await printThrough()
    await tap(inWin(handoverWin(), '紙が出なかった（もう一度印刷する）'))
    await waitFor(() => expect(printWin()).not.toBeNull())
    await tap(runPrint())
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#1'], ['doc-1-v1#2']]))
    expect(new Set(c.of(printPost).map((x) => x.body.requestId)).size).toBe(2)
  })
})

describe('HZ-006・HZ-590 印刷の応答が、窓で確かめた文書の紙でない（応答に患者と文書の ID はない。6.8・20.13 の4）', () => {
  const SHARED = { goal: { text: '同じ文の目標' } }
  /** どれも、題が同じで、違うのは名乗った所だけ（(a)・(c) は欄の文も同じ）。doc は届く紙の文書、version は届く紙の版。 */
  const wrong: readonly { name: string; make: (c: Counter) => { doc: Doc; version: number } }[] = [
    { name: '(a) 同じ読みの別の患者の、同じ文の紙', make: (c) => { c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2', cells: SHARED }), { title: TITLE }); return { doc: c.find('doc-9'), version: 1 } } },
    { name: '(b) 同じ患者の、別の文書の紙', make: (c) => { c.put(fixedPlan('doc-2', OLD), { title: TITLE }); return { doc: c.find('doc-2'), version: 1 } } },
    { name: '(c) 同じ文書の、訂正する前の版の紙', make: (c) => ({ doc: c.find('doc-1'), version: 1 }) },
  ]
  it.each(wrong.flatMap((w) => ([['最初の応答（201）', false], ['応答がない後の送り直し（200）', true]] as const).map(([when, again]) => [w.name, when, w, again] as const)))('%s が%sで返る：紙を置かず、印刷の画面を開かず、交付の窓へ進まない', async (_w, _n, w, again) => {
    const c = open([], clerk, (x) => {
      x.put(fixedPlan('doc-1', { cells: SHARED }), { title: TITLE })
      if (!w.name.startsWith('(c)')) return
      // 欄の文を変えない訂正（第2版が今の版）
      x.corrected('doc-1')
      x.fact(x.find('doc-1')).versions[1]!.cells = SHARED
      x.find('doc-1').cells = SHARED
    })
    await openSelected(c, TITLE)
    await openPrint()
    // 別の文書は、窓を開いた後にできたことにする（一覧に同じ題が2つ並ぶ場面にしない）
    const { doc, version } = w.make(c)
    if (again) {
      c.lose(printPost)
      await tap(runPrint())
      await waitPage('印刷の記録ができたか分かりません。')
    }
    c.answer(printPost, () => json(c.printBody(doc, { printId: 'print-x', printNumber: 1, printedAt: NOW }, version), again ? 200 : 201))
    await tap(again ? inWin(printWin(), 'もう一度試す') : runPrint())
    await waitFor(() => expect(c.of(printPost)).toHaveLength(again ? 2 : 1))
    await pause(100)
    expect(papersOnPage()).toEqual([])
    expect(printed).toHaveLength(0)
    expect(handoverWin()).toBeNull()
    for (const t of ['印刷の画面に送りました', haruko2.name, '目標の文〔doc-2〕']) expect(page(), t).not.toContain(squeeze(t))
    await focusKept()
  })
})

describe('HZ-590・HZ-006 DOC-V10 氏名・生年月日が確定の後に変わった（画面の試験の分）', () => {
  it('(a) 改姓 → 印刷 → 続けて交付：どちらも表とチェックで通り、交付のチェックは空から始まる。見せた氏名の版の ID を送る', async () => {
    const c = await start((x) => x.rename('p-1', ...KAMEI))
    const d = await openPrint()
    for (const t of [OLD_NAME, '架空 春子', '仮名 春子', '新しい氏名の紙が要るときは、医師に訂正を頼んでください。', SAME]) expect(textOf(d), t).toContain(squeeze(t))
    expect(checks(d).map((x) => x.checked)).toEqual([false])
    expect(pressable(runPrint())).toBe(false)
    fireEvent.click(checks(d)[0]!)
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(lastSent(c, printPost).acknowledgedDemographicsVersionId).toBe('v-p-1-2')
    await afterPrint()
    await waitFor(() => expect(handoverWin()).not.toBeNull())
    expect(textOf(handoverWin())).toContain(squeeze(OLD_NAME))
    expect(checks(handoverWin()).map((x) => x.checked)).toEqual([false])
    choose(handoverWin(), '窓口で手渡し')
    expect(pressable(runHandover()), '氏名を確かめずに交付を記録できる').toBe(false)
    fireEvent.click(checks(handoverWin())[0]!)
    await tap(runHandover())
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost).acknowledgedDemographicsVersionId).toBe('v-p-1-2')
  })

  it('(b) 印刷 → 閉じる → 氏名の訂正 → DO から交付：窓を開くときに読み直した氏名で表が出て、その版の ID を送る（一覧の古い ID を付けない）', async () => {
    const c = await start()
    await shut(await printThrough())
    c.rename('p-1', ...KAMEI)
    const d = await openHandover()
    expect(textOf(d)).toContain(squeeze('仮名 春子'))
    choose(d, '窓口で手渡し')
    expect(pressable(runHandover())).toBe(false)
    fireEvent.click(checks(handoverWin())[0]!)
    await tap(runHandover())
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost).acknowledgedDemographicsVersionId).toBe('v-p-1-2')
  })

  it('(c) 印刷 → 生年月日の訂正 → 交付：窓が、渡せない理由と［閉じる］だけになり、交付は記録されない', async () => {
    const c = await start()
    await printThrough()
    c.fixBirth('p-1', '1985-03-14')
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze(DO_NOT)))
    expect(textOf(handoverWin())).toContain(squeeze('確定した後に、患者の生年月日の登録が直されました。'))
    expect(only(handoverWin())).toEqual(['閉じる'])
    expect(c.fact(c.find('doc-1')).handovers).toHaveLength(0)
    await shut(handoverWin())
    await expectStopped('確定した後に、患者の生年月日の登録が直されました。', NO_HAND)
  })

  it.each([['生年月日だけ', false], ['生年月日と氏名の両方', true]] as const)('(d) 印刷の窓を開いた後に%sが変わった：理由と［閉じる］だけになり、紙が出ない', async (_n, both) => {
    const c = await start()
    await openPrint()
    if (both) c.rename('p-1', ...KAMEI)
    c.fixBirth('p-1', '1985-03-14')
    await tap(runPrint())
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze('確定した後に、患者の生年月日の登録が直されました。')))
    expect(textOf(printWin())).toContain(squeeze(NO_HAND))
    expect(only(printWin())).toEqual(['閉じる'])
    expect(printed).toHaveLength(0)
  })

  it.each([['印刷', openPrint, printPost, printWin, runPrint], ['交付', openHandover, handoverPost, handoverWin, runHandover]] as const)('(e) %sの窓を開いた後にもう一度改姓：読み直した表に替わり、チェックが外れ、新しい requestId と新しい版の ID で送る', async (_n, go, match, find, run) => {
    const c = await start((x) => { x.rename('p-1', ...KAMEI); x.fact(x.find('doc-1')).prints.push({ version: 1, printNumber: 1, printedAt: '2026-12-12T01:10:00Z', printedByName: '架空 事務子' }) })
    await go()
    if (match === handoverPost) choose(find(), '窓口で手渡し')
    fireEvent.click(checks(find())[0]!)
    c.rename('p-1', '架空野 春子', 'カクウノ ハルコ')
    await tap(run())
    await waitFor(() => expect(textOf(find())).toContain(squeeze('架空野 春子')))
    if (match === handoverPost) for (const t of ['まだ記録していません。', '窓を開いた後に、患者の氏名が変わりました。もう一度確かめてください。']) expect(textOf(find()), t).toContain(squeeze(t))
    expect(checks(find()).map((x) => x.checked)).toEqual([false])
    expect(pressable(run())).toBe(false)
    expect(textOf(find())).not.toContain(squeeze('仮名 春子'))
    fireEvent.click(checks(find())[0]!)
    if (match === handoverPost && chosen(find()).length === 0) choose(find(), '窓口で手渡し')
    await tap(run())
    await waitFor(() => expect(c.of(match)).toHaveLength(2))
    const [first, second] = c.of(match).map((x) => x.body)
    expect([first!.acknowledgedDemographicsVersionId, second!.acknowledgedDemographicsVersionId]).toEqual(['v-p-1-2', 'v-p-1-3'])
    expect(second!.requestId).not.toBe(first!.requestId)
  })

  it('窓を開くとき、文書と患者の詳細の基本情報の版が食い違う：古い氏名の表を見せて新しい ID を送らず、読み直してそろえる', async () => {
    const c = await start((x) => x.rename('p-1', ...KAMEI))
    const old = json({ ...(await (await c.fetch('/api/patients/p-1')).json()) })
    c.rename('p-1', '架空野 春子', 'カクウノ ハルコ')
    c.answer(patientRead, () => old)
    await openPrint()
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze('架空野 春子')))
    fireEvent.click(checks(printWin())[0]!)
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(lastSent(c, printPost).acknowledgedDemographicsVersionId).toBe('v-p-1-3')
  })
})

describe('REQ-332 DOC-V11 交付の窓：渡し方・渡す受付を選ぶまで記録できず、取り違えずに送る', () => {
  it.each([['医事職員', clerk], ['看護師', nurse]] as const)('%s：渡し方は選ばれておらず、選ぶと記録できる。完了は「交付を記録しました。紙を患者に渡してください。」で、フォーカスは知らせ、件数が減る', async (_n, session) => {
    const c = await start(undefined, session)
    const d = await printThrough()
    for (const t of ['紙を渡す前に記録してください。', '記録した後は直せません。', '本日 09:55 の受付で渡します', '最後に刷った版：第1版']) expect(textOf(d), t).toContain(squeeze(t))
    expect(textOf(d)).not.toContain('後で記録')
    expect(within(d).getAllByRole('radio').map((r) => squeeze((r as HTMLInputElement).labels?.[0]?.textContent))).toEqual(['窓口で手渡し', '郵送', 'その他'])
    expect(chosen(d)).toEqual([])
    expect(pressable(runHandover())).toBe(false)
    await record('郵送')
    await waitPage('交付を記録しました（10:21）。紙を患者に渡してください。')
    expect(handoverWin()).toBeNull()
    expect(focusText()).toContain(HANDED)
    expect(lastSent(c, handoverPost)).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1', methodId: 'm-post', handoverEncounterId: 'e-1' })
    await waitFor(() => expect(documentsLabel()).toBe('文書'))
  })

  it('前の受付の文書を、今日の受付が2つある日に渡す：渡す受付は選ばれておらず、文書の受付と渡す受付を分けて送る', async () => {
    const c = open([], clerk, (x) => { x.secondVisit(); x.put(withValues('doc-1', OLD), { title: TITLE, prints: [{}] }) })
    await openSelected(c, TITLE)
    const d = await openHandover()
    expect(within(d).getByRole('radio', { name: /09:55\s*糖尿病内科/ })).toBeTruthy()
    expect(chosen(d)).toEqual([])
    choose(d, '窓口で手渡し')
    expect(pressable(runHandover()), '渡す受付を選ばずに記録できる').toBe(false)
    choose(d, /14:00\s*内科/)
    await tap(runHandover())
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost)).toMatchObject({ encounterId: 'e-old', handoverEncounterId: 'e-1b' })
  })

  it('今日の受付がない：「受付なしで記録します」と書き、渡す受付を null で送る', async () => {
    const c = open([], clerk, (x) => { x.secondVisit(); x.put(withValues('doc-1', OLD), { title: TITLE, prints: [{}] }) })
    know(c)
    c.visits = c.visits.map((v) => ({ ...v, cancelled: v.encounterId === 'e-1' }))
    await openBilling(undefined, '14:00')
    c.cancelVisit('e-1b')
    await enterDocuments()
    await select(TITLE)
    const d = await openHandover()
    expect(textOf(d)).toContain('受付なしで記録します')
    choose(d, '郵送')
    await tap(runHandover())
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost)).toMatchObject({ encounterId: 'e-old', handoverEncounterId: null })
  })

  it('HZ-591 刷っていない第2版：最後に刷ったのは第1版と書き、手元の紙の版を確かめるチェックがないと記録できない', async () => {
    const c = open([], clerk, (x) => { x.put(withValues('doc-1'), { title: TITLE, prints: [{}] }); x.corrected('doc-1') })
    await openSelected(c, TITLE)
    const d = await openHandover()
    expect(textOf(d)).toContain(squeeze('第2版はまだ刷っていません。最後に刷ったのは第1版です'))
    expect(textOf(d)).toContain(squeeze('手元の紙に「第2版」と刷られていることを確かめた'))
    choose(d, '窓口で手渡し')
    expect(pressable(runHandover())).toBe(false)
    fireEvent.click(checks(d)[0]!)
    await tap(runHandover())
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost)).toMatchObject({ versionId: 'doc-1-v2', notPrintedAcknowledged: true })
  })

  it('刷った版を渡すときは、刷っていないことの確かめを送らない', async () => {
    const c = await start()
    await printThrough()
    await record()
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost).notPrintedAcknowledged ?? false).toBe(false)
  })

  it('交付の記録の後、次の未交付があっても選ばない（続けて別の文書を渡したことにしない）', async () => {
    const c = await start((x) => x.put(fixedPlan('doc-2'), { title: '紹介状B' }))
    await printThrough()
    await record()
    await waitPage(HANDED)
    await pause()
    expect(squeeze(screen.getByRole('region', { name: '選んだ文書' }).textContent)).not.toContain('目標の文〔doc-2〕')
    expect(c.of(handoverPost)).toHaveLength(1)
  })

  it('2度押し：応答の前も、応答の後（150ミリ秒）も、交付の記録は1件だけ', async () => {
    const c = await start()
    await printThrough()
    choose(handoverWin(), '窓口で手渡し')
    const held = c.hold(handoverPost)
    const b = runHandover()!
    fireEvent.click(b)
    fireEvent.click(b)
    await held.release()
    await pause(150)
    if (runHandover() !== null && pressable(runHandover())) fireEvent.click(runHandover()!)
    await pause()
    expect(c.of(handoverPost)).toHaveLength(1)
    expect(c.fact(c.find('doc-1')).handovers).toHaveLength(1)
  })
})

describe('HZ-589・HZ-591・HZ-592 DOC-V11 交付が断られた：「まだ記録していません」と理由を出し、渡さないよう書く', () => {
  const stops = [
    ['document-source-changed（別の患者の値だった）', (c: Counter) => { sourceOf(c, 'a-nov').state = 'unlinked' }, '差し込んだ値の元が変わりました。医師（架空 一郎）に、訂正か取消を頼んでください。'],
    ['document-notices-unacknowledged', (c: Counter) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }, '医師がまだ確かめていない知らせがあります。'],
    ['correction-in-progress', (c: Counter) => c.correcting('doc-1'), '医師が訂正中です。'],
    ['document-cancelled', (c: Counter) => c.cancelledElsewhere('doc-1'), 'この文書は取消されています。'],
    ['version-not-latest', (c: Counter) => c.corrected('doc-1'), '新しい版（第2版）があります。'],
    ['lab-result-unreviewed', (c: Counter) => { sourceOf(c, 'a-nov').linkReviewMissing = true }, '差し込んだ検査結果を、医師がまだ確認していません。医師に、検査結果の確認を頼んでください。'],
  ] as const
  it.each(stops)('刷った後、記録の前に %s：「この紙は渡さないでください。」と［閉じる］だけになり、フォーカスが移り、一覧が読み直される', async (_n, happen, reason) => {
    const c = await start()
    await printThrough()
    happen(c)
    const reads = c.of(documentRead).length
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze(DO_NOT)))
    expect(textOf(handoverWin())).toContain('まだ記録していません。')
    expect(textOf(handoverWin())).toContain(squeeze(reason))
    expect(textOf(handoverWin())).not.toMatch(/結び付け|別の患者/)
    expect(only(handoverWin())).toEqual(['閉じる'])
    expect(handoverWin()!.contains(document.activeElement)).toBe(true)
    expect(focusText()).toContain('まだ記録していません')
    await waitFor(() => expect(c.of(documentRead).length).toBeGreaterThan(reads))
    await shut(handoverWin())
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
    expect(c.fact(c.find('doc-1')).handovers).toHaveLength(0)
  })

  it('503 document-source-unreadable：「確かめられるまで、この紙は渡さないでください。」と［もう一度試す］。読めるようになれば記録できる', async () => {
    const c = await start()
    await printThrough()
    sourceOf(c, 'a-nov').state = 'unknown'
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('渡してよいか確かめられません。確かめられるまで、この紙は渡さないでください。')))
    expect(page()).not.toContain(HANDED)
    sourceOf(c, 'a-nov').state = 'current'
    await tap(inWin(handoverWin(), 'もう一度試す'))
    await waitPage(HANDED)
    expect(c.fact(c.find('doc-1')).handovers).toHaveLength(1)
  })

  it('version-not-printed：最後に刷った版を書き、手元の紙の版のチェックを出して、確かめるまで記録できない', async () => {
    const c = await start((x) => x.fact(x.find('doc-1')).prints.push({ version: 1, printNumber: 1, printedAt: '2026-12-12T01:10:00Z', printedByName: '架空 事務子' }))
    await openHandover()
    c.answer(handoverPost, () => problem(409, 'version-not-printed', { lastPrintedVersionNumber: null }))
    await record()
    await waitFor(() => expect(checks(handoverWin())).toHaveLength(1))
    expect(textOf(handoverWin())).toContain('まだ記録していません。')
    expect(checks(handoverWin())[0]!.checked).toBe(false)
    expect(pressable(runHandover())).toBe(false)
  })

  it.each([['取消された（invalid）', true], ['1つ増えた（required）', false]] as const)('本日の受付が%s：「渡す受付を選んでください。」と読み直した受付から選び直させ、前の選びを送らない', async (_n, removed) => {
    const c = open([], clerk, (x) => { if (removed) x.secondVisit(); x.put(withValues('doc-1', OLD), { title: TITLE, prints: [{}] }) })
    await openSelected(c, TITLE)
    const d = await openHandover()
    if (removed) {
      choose(d, /09:55/)
      c.cancelVisit('e-1')
    } else {
      c.secondVisit()
      c.answer(handoverPost, () => problem(409, 'handover-encounter-required'))
    }
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('本日の受付が変わりました。渡す受付を選んでください。')))
    expect(textOf(handoverWin())).toContain('まだ記録していません。')
    await waitFor(() => expect(within(handoverWin()!).queryAllByRole('radio', { name: /14:00\s*内科/ }).length + (textOf(handoverWin()).includes('14:00') ? 1 : 0)).toBeGreaterThan(0))
    if (!removed) expect(chosen(handoverWin()).some((r) => /09:55|14:00/.test(r.labels?.[0]?.textContent ?? ''))).toBe(false)
    const again = within(handoverWin()!).queryByRole('radio', { name: /14:00\s*内科/ })
    if (again !== null) fireEvent.click(again)
    if (!chosen(handoverWin()).some((r) => /窓口/.test(r.labels?.[0]?.textContent ?? ''))) choose(handoverWin(), '窓口で手渡し')
    await tap(runHandover())
    await waitPage(HANDED)
    expect(lastSent(c, handoverPost).handoverEncounterId).toBe('e-1b')
  })

  it('選んだ渡し方が使えなくなった：渡し方だけを読み直して選びを空にし、ほかの選び（渡す受付）は残し、新しい requestId で送る', async () => {
    const c = open([], clerk, (x) => { x.secondVisit(); x.put(withValues('doc-1'), { title: TITLE, prints: [{}] }) })
    await openSelected(c, TITLE)
    choose(await openHandover(), /14:00\s*内科/)
    c.methods.find((m) => m.methodId === 'm-hand')!.active = false
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('まだ記録していません。選んだ渡し方は、今は使えません。渡し方を選び直してください。')))
    await waitFor(() => expect(within(handoverWin()!).queryByRole('radio', { name: /窓口で手渡し/ })).toBeNull())
    expect(chosen(handoverWin()).map((r) => squeeze(r.labels?.[0]?.textContent)).join()).toMatch(/14:00内科$/)
    expect(pressable(runHandover())).toBe(false)
    await record('その他')
    await waitPage(HANDED)
    const [first, second] = c.of(handoverPost).map((x) => x.body)
    expect(second).toMatchObject({ methodId: 'm-other', handoverEncounterId: 'e-1b' })
    expect(second!.requestId).not.toBe(first!.requestId)
  })

  it('渡し方を読めない：「記録するまで、紙を渡さないでください。」と［読み直す］を出し、記録は押せない。読み直すと選べる', async () => {
    const c = await start()
    c.answer(methodsRead, () => json({ status: 500 }, 500))
    const d = await openHandover()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('渡し方を読み込めませんでした。記録するまで、紙を渡さないでください。')))
    expect(pressable(runHandover())).toBe(false)
    fireEvent.click(within(d).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(within(handoverWin()!).queryByRole('radio', { name: /郵送/ })).not.toBeNull())
  })
})

describe('HZ-589・HZ-592 DOC-V12 交付の応答がない：記録できたとも、できていないとも、渡してよいとも言い切らない', () => {
  const ASK = '記録されたか確かめる'
  const lost = async (effect = true) => {
    const c = await start()
    await printThrough()
    c.lose(handoverPost, effect)
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('記録できたか分かりません。確かめるまで紙を渡さないでください。')))
    expect(page()).not.toContain(HANDED)
    expect(textOf(handoverWin())).not.toContain('まだ記録していません')
    return c
  }

  it.each([['届いていた（200）', true], ['届いていなかった（201）', false]] as const)('%s：同じ requestId で確かめ、読み直して今も渡せるときだけ「紙を患者に渡してください。」と出す。記録は1件', async (_n, effect) => {
    const c = await lost(effect)
    const reads = c.of(documentRead).length
    await tap(inWin(handoverWin(), ASK))
    await waitPage('紙を患者に渡してください。')
    expect(page()).toContain(squeeze(effect ? ALREADY : HANDED))
    expect(new Set(c.of(handoverPost).map((x) => x.body.requestId)).size).toBe(1)
    expect(c.fact(c.find('doc-1')).handovers).toHaveLength(1)
    if (effect) expect(c.of(documentRead).length).toBeGreaterThan(reads)
  })

  it('その間に結び付けが取り消された：200 でも「交付は記録されていますが、紙を渡さないでください。」と理由を出し、渡してよいと書かない', async () => {
    const c = await lost()
    sourceOf(c, 'a-nov').state = 'unlinked'
    await tap(inWin(handoverWin(), ASK))
    await waitPage('交付は記録されていますが、紙を渡さないでください。')
    expect(page()).toContain(squeeze('差し込んだ値の元が変わりました。医師（架空 一郎）に、訂正か取消を頼んでください。'))
    expect(page()).not.toContain('紙を患者に渡してください')
  })

  it('その間に氏名が変わった：200 でも渡してよいと書かない', async () => {
    const c = await lost()
    c.rename('p-1', ...KAMEI)
    await tap(inWin(handoverWin(), ASK))
    await waitPage('交付は記録されていますが、紙を渡さないでください。')
    expect(page()).not.toContain('紙を患者に渡してください')
  })

  it('200 の後の読み直しが失敗した：「渡してよいかを確かめられませんでした。」と［読み直す］。読めたら、今の状態で出し直す', async () => {
    const c = await lost()
    c.answer(documentRead, () => json({ status: 500 }, 500))
    await tap(inWin(handoverWin(), ASK))
    await waitPage('交付は記録されています。渡してよいかを確かめられませんでした。確かめるまで紙を渡さないでください。')
    expect(page()).not.toContain('紙を患者に渡してください')
    fireEvent.click(near('渡してよいかを確かめられませんでした。', '読み直す')!)
    await waitPage('紙を患者に渡してください。')
  })

  it.each([
    ['400', () => json({ status: 400 }, 400)], ['403', () => problem(403, 'permission-denied')], ['404', () => new Response('', { status: 404 })], ['409 訂正中', () => problem(409, 'correction-in-progress')],
    ['409 渡し方', () => problem(409, 'handover-method-unavailable')], ['500', () => json({ status: 500 }, 500)],
  ] as const)('確かめ直しが %s：「まだ記録していません」と言い切らず、渡さないよう書いたままにする', async (_n, reply) => {
    const c = await lost()
    c.answer(handoverPost, reply)
    await tap(inWin(handoverWin(), ASK))
    await waitFor(() => expect(c.of(handoverPost)).toHaveLength(2))
    await pause()
    expect(page()).not.toMatch(/まだ記録していません|記録していません|記録できませんでした/)
    expect(page()).not.toContain('紙を患者に渡してください')
    expect(page()).toMatch(/渡さないでください/)
  })

  it('409（断り）に替わったら、頭は「記録できたか確かめられませんでした。」', async () => {
    const c = await lost()
    c.answer(handoverPost, () => problem(409, 'correction-in-progress'))
    await tap(inWin(handoverWin(), ASK))
    await waitPage('記録できたか確かめられませんでした。')
  })

  it('分からないまま窓を閉じられる。閉じるときに、記録が進んでいることがあると書いてある', async () => {
    const c = await start()
    await printThrough()
    choose(handoverWin(), '窓口で手渡し')
    const held = c.hold(handoverPost)
    fireEvent.click(runHandover()!)
    await pause()
    expect(textOf(handoverWin())).toContain(squeeze('閉じても、記録は進んでいることがあります。閉じた後は、文書の一覧で確かめてください。'))
    await shut(handoverWin())
    expect(handoverWin()).toBeNull()
    await held.release()
    await waitFor(() => expect(documentsLabel()).toBe('文書'))
    expect(page()).not.toContain(HANDED)
  })
})

describe('HZ-006・HZ-592 DOC-V14 印刷用の中身が残らず、応答なしに文書の紙ができない（画面の試験の分）', () => {
  const put = async () => {
    const c = await start()
    await openPrint()
    await tap(runPrint())
    await waitFor(() => expect(papersOnPage()).toEqual(['doc-1-v1#1']))
    return c
  }
  const leave: readonly (readonly [string, (c: Counter) => Promise<void>])[] = [
    ['手でロックした', async () => press('ロック')],
    ['ログアウトした', async () => { press('ログアウト'); await pause(); const sure = screen.queryAllByRole('dialog').at(-1); if (sure !== undefined) fireEvent.click(within(sure).getAllByRole('button', { name: /ログアウト/ }).at(-1)!) }],
    ['別の患者を開いた', async () => openBilling(haruko2)],
    ['同じ患者の別の画面へ移った', async () => { fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '会計連携' })) }],
  ]
  it.each(leave)('印刷の応答の直後に%s：印刷用の要素から中身が消える', async (_n, go) => {
    const c = await put()
    await go(c)
    await waitFor(() => expect(papersOnPage()).toEqual([]))
    expect(squeeze(document.body.textContent)).not.toContain(squeeze(LITERAL))
  })

  it.each([['手でロックした後', async () => press('ロック')], ['印刷の窓を閉じた後', async () => shut(printWin())]] as const)('%sに印刷の応答が届いた：紙を置かず、印刷の画面も開かない', async (_n, go) => {
    const c = await start()
    await openPrint()
    const held = c.hold(printPost)
    fireEvent.click(runPrint()!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await go()
    await pause()
    await held.release()
    await pause()
    expect(papersOnPage()).toEqual([])
    expect(printed).toHaveLength(0)
  })

  it('窓を閉じて同じ文書の印刷の窓を開き直した後に、前の窓の応答が届いた：新しい窓の紙として置かない', async () => {
    const c = await start()
    await openPrint()
    const held = c.hold(printPost)
    fireEvent.click(runPrint()!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await shut(printWin())
    await openPrint()
    await held.release()
    expect(papersOnPage()).toEqual([])
    expect(printed).toHaveLength(0)
    expect(handoverWin()).toBeNull()
  })

  it('DO を開いただけでは、印刷用の要素（処方箋・記録の版・文書）はどれも空で、断りの文に文書のことが書いてある', async () => {
    await start()
    await pause()
    for (const e of [...document.body.children].filter((x) => !x.contains(screen.getByRole('main')))) expect(e.textContent, e.id).not.toContain('目標の文')
    expect(papersOnPage()).toEqual([])
    expect(squeeze(html)).toContain(squeeze('この画面は、渡すための紙ではありません。処方箋と文書は、それぞれの画面の［内容を確かめて印刷する］から印刷してください。'))
  })

  it('別の印刷用の中身（処方箋）が残っている所へ文書を刷る：片方だけが中身を持つ', async () => {
    await start()
    act(() => { document.getElementById('slip-print')!.textContent = '前に刷った処方箋' })
    await openPrint()
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(printed[0]!.others).toBe('')
  })
})

describe('DOC-V16・UI-7-6 印刷と交付の操作の後、フォーカスが body に落ちない（訂正・取消・破棄は別の試験）', () => {
  it('印刷の窓を閉じる・印刷の後に閉じる・交付を記録する・応答がない後の完了', async () => {
    const c = await start((x) => x.put(fixedPlan('doc-2'), { title: '紹介状B' }))
    await shut(await openPrint())
    await focusKept()
    await printThrough()
    await focusKept()
    expect(handoverWin()!.contains(document.activeElement), '交付の窓の中にない').toBe(true)
    await shut(handoverWin())
    await focusKept()
    await openHandover()
    c.lose(handoverPost)
    await record()
    await tap(inWin(handoverWin(), '記録されたか確かめる'))
    await waitPage(ALREADY)
    await focusKept()
    expect(focusText()).toContain('交付は記録されています')
    close()
  })

  it('DO を開いてからの読みが終わる前に押した［交付を記録する］は効かない（古い内容の窓を開かない）', async () => {
    const c = open([], clerk, (x) => x.put(withValues('doc-1'), { title: TITLE }))
    know(c)
    const held = c.hold(documentRead)
    await openDocuments()
    await waitFor(() => expect(held.arrived()).toBe(true))
    expect(pressable(button(HANDOVER))).toBe(false)
    await held.release()
    await waitFor(() => expect(pressable(button(HANDOVER))).toBe(true))
  })
})
