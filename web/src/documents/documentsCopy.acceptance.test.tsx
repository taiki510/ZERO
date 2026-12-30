// 文書の写しの窓（#550 の残り）の受入テスト：入口と職種、窓の中身と印、別の患者の値の確かめ、未確認の結果、送る本文と紙、断られた・結果が分からないとき、窓と違う紙。実装より先に qa が書いた。
// 仕様：docs/specs/documents.md 6.8・20.8・20.10・20.13・20.17（DOC-V20 と、V14・V16・V24 の写しの窓の分）・26.5、#550 の画面の設計のコメント（送る前から分かる未確認の結果）、見本 design/mocks/do-states.html の（6）。
// 遅れて届いた応答・片付け・順番の試験は documentsCopyLate.acceptance.test.tsx。サーバーの断る順・医療機関の分離は tests/Zero.Api.Tests/Documents にある。架空の患者・職員・値だけを使う。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  again, afterPrint, button, CHANGED, checkAll, checkOf, checks, chosen, clerk, COPY, copyPost, copyText, copyWin, DENIED, documentsLabel, earlier, fixedPlan, focusKept, giveReason, handoverPost, handoverWin, haruko2, inWin, json, LITERAL, mixed, NOW, nurse, OLD, openCopy, openCopyDesk,
  openOldCopy, openSelected, page, paperElement, papersOnPage, pause, physician, pick, plan, pressable, PRINT, printed, problem, PURPOSES, readyCopy, REASON, runCopy, sendCopy, sentRows, shut, sourceOf, squeeze, tap, UNKNOWN, waitPage, withValues,
} from './documentsCopyKit.test'
import type { Call, CopyDesk, Doc, Json } from './documentsCopyKit.test'

vi.setConfig({ testTimeout: 30_000 })

const TITLE = '療養計画書'
const NOT_CHECKED = '別の患者の値が載ることを確かめていません'
/** 体重と HbA1c を差し込んだ文書を医師で開く。 */
const start = async (prepare: (c: CopyDesk) => void = () => undefined, make: (c: CopyDesk) => void = (c) => c.put(withValues('doc-1'))): Promise<CopyDesk> => {
  const c = openCopyDesk(physician, (x) => { make(x); prepare(x) })
  await openSelected(c, TITLE)
  return c
}
const startMixed = (prepare?: (c: CopyDesk) => void) => start(prepare, (c) => mixed(c))
/** 文書か版の中身の読み。 */
const contentRead = (k: Call) => k.method === 'GET' && /^\/api\/documents\/doc-1(\/versions\/[^/]+)?$/.test(k.path)
const nothingOut = () => { expect(printed).toEqual([]); expect(papersOnPage()).toEqual([]) }

describe('REQ-331 HZ-596 写しの入口：医師だけが、渡せない版でも窓を開ける', () => {
  it.each([['看護師', nurse], ['医事職員', clerk]] as const)('%s には［写しを印刷する］を出さない（渡せる文書でも、取消した文書でも）', async (_n, session) => {
    const c = openCopyDesk(session, (x) => { x.put(fixedPlan('doc-1'), { title: '療養計画書A' }); x.put(fixedPlan('doc-2'), { title: '療養計画書B' }); x.cancelledElsewhere('doc-2') })
    await openSelected(c, '療養計画書A')
    expect(button(PRINT)).not.toBeNull()
    expect(button(/写し/)).toBeNull()
    await openSelected(c, '療養計画書B')
    expect(button(/写し/)).toBeNull()
  })

  it('医師でも、確定した版のない下書きからは開けない', async () => {
    await start(undefined, (c) => c.put(plan('doc-1')))
    expect(pressable(button(COPY))).toBe(false)
  })

  const states: readonly (readonly [string, (c: CopyDesk) => void, string])[] = [
    ['訂正中', (c) => c.correcting('doc-1'), '写し　最新'],
    ['取消した', (c) => c.cancelledElsewhere('doc-1'), '写し　取消（2026/12/12）'],
    ['生年月日の登録が直された', (c) => c.fixBirth('p-1', '1958-03-15'), '写し　最新'],
    ['差し込んだ値の元が訂正された', (c) => { sourceOf(c, 'w-today').state = 'superseded' }, '写し　最新'],
    ['確かめていない知らせがある', (c) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }, '写し　最新'],
  ]
  it.each(states)('%s 文書：渡すための印刷は押せないが、写しは窓を開いて刷れ、紙の頭に「写し」と版の状態が出る', async (_n, prepare, mark) => {
    const c = await start(prepare)
    await waitFor(() => expect(pressable(button(PRINT))).toBe(false))
    await readyCopy()
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#1']]))
    expect(c.of(copyPost)[0]!.body.versionId).toBe('doc-1-v1')
    expect(squeeze(document.body.textContent)).toContain(squeeze(mark))
  })

  it('古い版（第1版）の写しも刷れる：窓に第1版と「訂正済み（第2版に置き換え）」が出て、送るのも紙も第1版（入口は設計メモにないので、部品の C2 で探す）', async () => {
    const c = await start((x) => x.corrected('doc-1'))
    await openOldCopy(1)
    expect(copyText()).toContain('第1版')
    expect(copyText()).toContain('訂正済み（第2版に置き換え）')
    pick('開示の求め')
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#1']]))
    expect(c.of(copyPost).map((k) => k.body.versionId)).toEqual(['doc-1-v1'])
  })
})

describe('REQ-331 HZ-588・HZ-596 写しの窓：誰の・どの版の写しかと、確定の後に変わったことを見てから刷る', () => {
  it('患者・受付・文書と版の状態・写しの断りが出て、目的はどれも選ばれておらず、選ぶまで押せない。最初のフォーカスは［やめる］。変わった欄がなければチェックも注意も出さない', async () => {
    await start()
    const d = await openCopy()
    for (const t of ['架空 春子', 'カクウ ハルコ', '0000101', '1958/03/14', TITLE, '第1版', '最新', '09:55']) expect(copyText(), t).toContain(squeeze(t))
    for (const t of ['「写し」と刷った紙を印刷します。患者に渡す文書としては使えません。印刷は目的と一緒に記録に残ります。', '写しは、患者に渡す文書の交付には数えません。']) expect(copyText()).toContain(squeeze(t))
    expect(document.activeElement).toBe(inWin(d, 'やめる'))
    expect(within(d).getAllByRole('radio')).toHaveLength(3)
    for (const [, label] of PURPOSES) expect(within(d).getByRole('radio', { name: new RegExp(`^\\s*${label}`) })).toBeTruthy()
    expect(chosen(d)).toEqual([])
    expect(checks(d)).toEqual([])
    expect(copyText()).not.toContain('元が変わりました')
    expect(pressable(runCopy())).toBe(false)
    expect(copyText()).toContain('目的を選んでいません')
    pick('その他')
    expect(pressable(runCopy())).toBe(true)
    expect(copyText()).not.toContain('目的を選んでいません')
  })

  it('取消した版：窓に取消したことが出る（最新と書かない）', async () => {
    await start((c) => c.cancelledElsewhere('doc-1'))
    await openCopy()
    expect(copyText()).toContain('取消')
    expect(copyText()).not.toContain('最新')
  })

  const hba1c = ['HbA1c', '7.4%', '2026/11/20']
  const weight = ['体重', '58.4kg', '2026/12/12']
  const copied = (end: (c: CopyDesk) => void) => (c: CopyDesk) => {
    c.put(earlier('doc-aug'), { title: '前の計画' })
    const d = c.find('doc-1')
    const goal = { text: '前回の目標の文', copiedFrom: 'doc-aug-v1' }
    d.cells = { ...d.cells, goal }
    c.fact(d).versions[0]!.cells = d.cells
    end(c)
  }
  const marks: readonly (readonly [string, string, readonly string[], (c: CopyDesk) => void])[] = [
    ['検査の値の訂正', '出所が訂正された', hba1c, (c) => { sourceOf(c, 'a-nov').state = 'superseded' }],
    ['予診の値の訂正', '出所が訂正された', weight, (c) => { sourceOf(c, 'w-today').state = 'superseded' }],
    ['予診の値の取消', '出所が取消された', weight, (c) => { sourceOf(c, 'w-today').state = 'withdrawn' }],
    ['病名の版の変化', '新しい版に変わった', ['2型糖尿病'], (c) => { c.withDisease('doc-1'); sourceOf(c, 'dis-1').state = 'superseded' }],
    ['読めない元', '確かめられない', hba1c, (c) => { sourceOf(c, 'a-nov').state = 'unknown' }],
    ['取り込めていない訂正', '取り込めていない訂正あり', hba1c, (c) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }],
    ['写した元の訂正', '写した元が訂正された', ['達成の目標'], copied((c) => c.corrected('doc-aug'))],
    ['写した元の取消', '写した元が取消された', ['達成の目標'], copied((c) => c.cancelledElsewhere('doc-aug'))],
  ]
  it.each(marks)('DOC-V20（印の種類ごと。別の患者の値は下の試験）%s：どの欄かと「%s」が窓に出る。チェックは求めない', async (_n, mark, where, prepare) => {
    await start(prepare)
    await openCopy()
    for (const t of [mark, ...where]) expect(copyText(), t).toContain(squeeze(t))
    expect(checks(copyWin())).toEqual([])
  })

  it('医師が確かめ終えた知らせも、写しの窓から消えず「確かめ済み」を添えて残る（受け取る人は、確かめたことを知らない）', async () => {
    await start(copied((c) => { c.corrected('doc-aug'); c.fact(c.find('doc-1')).acknowledged.push('goal/copied_superseded/doc-aug-v2') }))
    await openCopy()
    expect(copyText()).toContain('写した元が訂正された')
    expect(copyText()).toContain('確かめ済み')
  })

  it.each([
    ['氏名', (c: CopyDesk) => c.rename('p-1', '仮名 春子', 'カメイ ハルコ'), [/氏名[^。]*(変わ|直)/], [/生年月日[^。]*(変わ|直)/]],
    ['生年月日', (c: CopyDesk) => c.fixBirth('p-1', '1958-03-15'), [/生年月日[^。]*(変わ|直)/], [/氏名[^。]*(変わ|直)/]],
    ['氏名と生年月日', (c: CopyDesk) => { c.rename('p-1', '仮名 春子', 'カメイ ハルコ'); c.fixBirth('p-1', '1958-03-15') }, [/氏名[^。]*(変わ|直)/, /生年月日[^。]*(変わ|直)/], []],
  ] as const)('%sの登録が確定の後に変わった：窓に書くが、確かめは求めず、止めない。氏名の確かめの版（acknowledgedDemographicsVersionId）を付けて送らない', async (_n, prepare, said, unsaid) => {
    const c = await start(prepare)
    await openCopy()
    for (const t of said) expect(copyText()).toMatch(t)
    for (const t of unsaid) expect(copyText()).not.toMatch(t)
    expect(checks(copyWin())).toEqual([])
    pick('紹介・情報提供')
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(c.of(copyPost)[0]!.body.acknowledgedDemographicsVersionId ?? null).toBeNull()
    expect(squeeze(document.body.textContent)).toContain('※確定の後に、')
  })
})

describe('REQ-331 HZ-589 DOC-V20 別の患者の値が載る版：値ごとに確かめるまで刷れない（別の患者の値2件・訂正1件・変わっていない1件）', () => {
  it('チェックは別の患者の値の2件だけに付き、全部と目的がそろうまで押せず、外すとまた押せない。確かめた行の ID だけを送る', async () => {
    const c = await startMixed()
    await openCopy()
    expect(copyText().split('別の患者の値だった').length - 1).toBeGreaterThanOrEqual(2)
    for (const t of ['出所が訂正された', '58.4kg', '142mg/dL']) expect(copyText(), t).toContain(t)
    const all = checks(copyWin())
    expect(all).toHaveLength(2)
    const [a, b] = [checkOf('HbA1c'), checkOf('LDL')]
    expect(new Set([a, b]).size).toBe(2)
    expect(all.every((x) => !x.checked)).toBe(true)
    for (const x of all) expect(squeeze(x.closest('label')?.textContent ?? x.getAttribute('aria-label'))).toContain('別の患者の値が載ることを確かめ、写しが要ると判断した')

    pick('紹介・情報提供')
    expect(pressable(runCopy())).toBe(false)
    expect(copyText()).toContain(NOT_CHECKED)
    fireEvent.click(a)
    expect(pressable(runCopy()), '1件だけのチェックで押せる').toBe(false)
    expect(copyText()).toContain(NOT_CHECKED)
    fireEvent.click(checkOf('LDL'))
    expect(pressable(runCopy())).toBe(true)
    expect(copyText()).not.toContain(NOT_CHECKED)
    fireEvent.click(checkOf('HbA1c'))
    expect(pressable(runCopy()), '外しても押せる').toBe(false)
    fireEvent.click(checkOf('HbA1c'))
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(c.of(copyPost)).toHaveLength(1)
    expect(sentRows(c.of(copyPost)[0]!)).toEqual(['row-a-ldl', 'row-a-nov'])
  })

  it('チェックが全部そろっても、目的を選ぶまで押せない', async () => {
    const c = await startMixed()
    await openCopy()
    checkAll()
    expect(pressable(runCopy())).toBe(false)
    fireEvent.click(runCopy()!)
    await pause()
    expect(c.of(copyPost)).toEqual([])
  })

  it.each([
    ['もう1件が別の患者の値になった', (c: CopyDesk) => { sourceOf(c, 'a-cre').state = 'unlinked' }, ['クレアチニン', 'HbA1c', 'LDL'], ['row-a-cre', 'row-a-ldl', 'row-a-nov']],
    ['1件が元の患者に結び付け直され、確認された', (c: CopyDesk) => { sourceOf(c, 'a-ldl').state = 'current' }, ['HbA1c'], ['row-a-nov']],
  ] as const)('窓を開いた後に%s：刷らず、「刷る内容が変わりました」と読み直し、チェックを全部外す。確かめ直すと、新しい requestId で今の行だけを送る', async (_n, happen, names, rows) => {
    const c = await startMixed()
    await readyCopy()
    happen(c)
    const reads = c.of(contentRead).length
    await sendCopy()
    await waitFor(() => expect(copyText()).toContain(squeeze(CHANGED)))
    await waitFor(() => expect(c.of(contentRead).length, '読み直していない').toBeGreaterThan(reads))
    nothingOut()
    expect(c.copies).toEqual([])
    await waitFor(() => expect(checks(copyWin())).toHaveLength(names.length))
    for (const n of names) expect(checkOf(n).checked, `${n} のチェックが残っている`).toBe(false)
    expect(pressable(runCopy())).toBe(false)
    await focusKept()
    if (chosen(copyWin()).length === 0) pick('開示の求め')
    checkAll()
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
    const sent = c.of(copyPost)
    expect(sent.map(sentRows)).toEqual([['row-a-ldl', 'row-a-nov'], [...rows]])
    expect(new Set(sent.map((k) => k.body.requestId)).size).toBe(2)
  })

  it('409 の後の読み直しに失敗した：前に確かめた内容のまま刷らせない', async () => {
    const c = await startMixed()
    await readyCopy()
    sourceOf(c, 'a-cre').state = 'unlinked'
    c.answer(contentRead, () => json({ status: 500 }, 500), true)
    await sendCopy()
    await pause(100)
    checkAll()
    expect(pressable(runCopy())).toBe(false)
    nothingOut()
    expect(c.of(copyPost)).toHaveLength(1)
  })

  it('閉じて開き直す：前のチェックと目的は残らない', async () => {
    await startMixed()
    await readyCopy()
    await shut(copyWin())
    await openCopy()
    expect(checks(copyWin()).map((x) => x.checked)).toEqual([false, false])
    expect(chosen(copyWin())).toEqual([])
    expect(pressable(runCopy())).toBe(false)
  })
})

describe('REQ-331 HZ-585 DOC-V24（写しの窓だけ）結び付け直した結果を、医師がまだ確認していない', () => {
  const STOP = '写しを印刷できない理由：次の検査結果を、医師がまだ確認していません。確認した後に、もう一度この窓を開いてください。'
  const LEAVES = '確認すると、この結果は、確認する医師の「未確認の結果」から消えます。'
  const RESULT = /結果を開く/
  /** その値の行の［閉じて結果を開く］。 */
  const resultOf = (name: string) => within(copyWin()!).getAllByRole('button', { name: RESULT }).find((b) => {
    for (let at = b.parentElement; at !== null && within(at).queryAllByRole('button', { name: RESULT }).length === 1; at = at.parentElement) if (squeeze(at.textContent).includes(name)) return true
    return false
  })

  it('窓を開いたときに分かっている：送る前から押せず、理由・どの値か・印・未確認から消えることが出る。［閉じて結果を開く］は、その値の報告を開く', async () => {
    const c = await start((x) => { sourceOf(x, 'a-nov').linkReviewMissing = true; sourceOf(x, 'a-ldl').linkReviewMissing = true }, (x) => { x.withLabs('doc-1'); x.put(withValues('doc-1')) })
    await openCopy()
    pick('紹介・情報提供')
    expect(pressable(runCopy())).toBe(false)
    for (const t of [STOP, LEAVES, 'HbA1c', 'LDL', '2026/11/20', '結び付け直した後、未確認']) expect(copyText(), t).toContain(squeeze(t))
    expect(c.of(copyPost)).toEqual([])
    const open = resultOf('LDL')
    expect(open, 'LDL の行の［閉じて結果を開く］がない').toBeDefined()
    fireEvent.click(open!)
    await waitFor(() => expect(copyWin()).toBeNull())
    await waitFor(() => expect(c.of((k) => k.path.includes('rep-a-ldl')).length, 'その報告を開いていない').toBeGreaterThan(0))
    expect(c.of((k) => k.path.includes('rep-a-nov'))).toEqual([])
    nothingOut()
  })

  it('医師が確認した後に開き直すと、刷れる', async () => {
    const c = await start((x) => { sourceOf(x, 'a-nov').linkReviewMissing = true })
    await openCopy()
    await shut(copyWin())
    sourceOf(c, 'a-nov').linkReviewMissing = false
    await readyCopy()
    expect(copyText()).not.toContain('まだ確認していません')
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
  })

  it('窓を開いた後に結び付け直された（409 lab-result-unreviewed）：読み直して同じ形にし、紙を出さず、送り直させない', async () => {
    const c = await start()
    await readyCopy()
    sourceOf(c, 'a-nov').linkReviewMissing = true
    await sendCopy()
    await waitFor(() => expect(copyText()).toContain('医師がまだ確認していません'))
    for (const t of ['HbA1c', '2026/11/20', LEAVES]) expect(copyText(), t).toContain(squeeze(t))
    expect(pressable(runCopy())).toBe(false)
    expect(resultOf('HbA1c')).toBeDefined()
    expect(copyText()).not.toMatch(/もう一度試す/)
    nothingOut()
    expect(c.copies).toEqual([])
    await focusKept()
  })

  it('出所の訂正と重なる値：2つの印が両方出る', async () => {
    await start((x) => { Object.assign(sourceOf(x, 'a-nov'), { state: 'superseded', linkReviewMissing: true }) })
    await openCopy()
    for (const t of ['出所が訂正された', '結び付け直した後、未確認']) expect(copyText(), t).toContain(t)
    pick('その他')
    expect(pressable(runCopy())).toBe(false)
  })
})

describe('REQ-331 HZ-592 写しを刷る：送る本文と紙。交付には数えない', () => {
  it.each(PURPOSES)('目的 %s（%s）を、開いている患者・文書の受付・今の版と一緒に送る（前の受付の文書）', async (purpose, label) => {
    const c = await start(undefined, (x) => x.put(withValues('doc-1', OLD)))
    await openCopy()
    pick(label)
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
    const sent = c.of(copyPost)
    expect(sent).toHaveLength(1)
    expect(sent[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-old', versionId: 'doc-1-v1', printKind: 'copy', purpose })
    expect(sentRows(sent[0]!)).toEqual([])
    expect(c.copies).toEqual([{ documentId: 'doc-1', version: 1, printNumber: 1, purpose, patientId: 'p-1' }])
  })

  it('DOC-V14・V15（紙の中身が応答のとおりか。印刷の表示・用紙・大きさは通し試験）：#root の外に1回だけ置き、頭の「写し」と欄の状態の段が載り、<b> は文字のまま。印刷が終わると消える', async () => {
    await startMixed()
    act(() => { document.getElementById('slip-print')!.textContent = '前に刷った処方箋' })
    await readyCopy()
    expect(papersOnPage()).toEqual([])
    await sendCopy()
    await waitFor(() => expect(printed).toEqual([{ papers: ['doc-1-v1#1'], others: '' }]))
    expect(paperElement()!.closest('[data-reactroot], main, [role="dialog"]')).toBeNull()
    const area = [...document.body.children].find((e) => e.contains(paperElement()))!
    for (const t of ['写し　最新', '※別の患者の値だった', '※出所が訂正された', LITERAL, 'DOC-1-OC-1-1']) expect(squeeze(area.textContent), t).toContain(squeeze(t))
    expect([...document.querySelectorAll('b')].some((b) => b.textContent === '山田さんの')).toBe(false)
    await afterPrint()
    expect(papersOnPage()).toEqual([])
    expect(printed).toHaveLength(1)
  })

  it('刷った後：交付の窓に進まず、文書は未交付のまま。「印刷しました」と言い切らず、フォーカスが body に落ちない', async () => {
    const c = await start()
    const label = documentsLabel()
    await readyCopy()
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
    await afterPrint()
    await waitFor(() => expect(copyWin()).toBeNull())
    expect(handoverWin()).toBeNull()
    expect(c.of(handoverPost)).toEqual([])
    expect(documentsLabel()).toBe(label)
    expect(label).toContain('未交付1')
    expect(page()).not.toMatch(/印刷しました|交付済み/)
    expect(page()).not.toContain('刷る間に')
    await focusKept()
  })

  it.each([
    ['訂正された', (c: CopyDesk) => c.corrected('doc-1'), '写し　訂正済み（第2版に置き換え）'],
    ['取消された', (c: CopyDesk) => c.cancelledElsewhere('doc-1'), '写し　取消（2026/12/12）'],
  ] as const)('26.5 窓を開いた後に、別の医師に%s：窓で見た版の写しが、新しい状態の印つきで出て、食い違いを知らせる', async (_n, happen, mark) => {
    const c = await start()
    await readyCopy()
    happen(c)
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#1']]))
    await afterPrint()
    await waitPage(`刷る間に、版の状態が変わりました。紙には「${mark}」と出ています。この版を渡してよいか確かめてください。`)
  })

  it('［やめる］と Esc：何も送らず、［写しを印刷する］へフォーカスが戻る', async () => {
    const c = await start()
    await shut(await openCopy())
    expect(copyWin()).toBeNull()
    expect(document.activeElement).toBe(button(COPY))
    fireEvent.keyDown(await openCopy(), { key: 'Escape' })
    await waitFor(() => expect(copyWin()).toBeNull())
    expect(document.activeElement).toBe(button(COPY))
    expect(c.of(copyPost)).toEqual([])
  })

  it('2度押し：応答の前も、応答の後（150ミリ秒）も、記録は1件・印刷の画面は1回。待つ間は、閉じても記録が進んでいることがあると書く', async () => {
    const c = await startMixed()
    await readyCopy()
    const held = c.hold(copyPost)
    const b = runCopy()!
    fireEvent.click(b)
    fireEvent.click(b)
    await waitFor(() => expect(held.arrived()).toBe(true))
    expect(copyText()).toContain('閉じても、記録は進んでいることがあります。')
    await pause(150)
    if (pressable(runCopy())) fireEvent.click(runCopy()!)
    await held.release()
    await pause(150)
    if (pressable(runCopy())) fireEvent.click(runCopy()!)
    await pause()
    expect(printed).toHaveLength(1)
    expect(c.of(copyPost)).toHaveLength(1)
    expect(c.copies).toHaveLength(1)
  })
})

describe('REQ-331 写しの印刷が断られた', () => {
  it('503（窓を開いた後に、元を読めなくなった）：理由を出し、紙を出さない。読めるようになれば刷れる', async () => {
    const c = await startMixed()
    await readyCopy()
    sourceOf(c, 'w-today').state = 'unknown'
    await sendCopy()
    await waitFor(() => expect(copyText()).toContain('差し込んだ値の元を読めないため、写しを印刷できません。'))
    nothingOut()
    expect(c.copies).toEqual([])
    await focusKept()
    sourceOf(c, 'w-today').state = 'superseded'
    await shut(copyWin())
    await readyCopy()
    await sendCopy()
    await waitFor(() => expect(printed).toHaveLength(1))
  })

  it('403 access-reason-required：理由を選ばせ、選んだ目的・確かめた行のまま、その理由を付けて刷る', async () => {
    const c = await startMixed()
    await readyCopy('紹介・情報提供')
    c.answer(copyPost, () => problem(403, 'access-reason-required'))
    await sendCopy()
    await giveReason()
    await waitFor(() => expect(printed).toHaveLength(1))
    const last = c.of(copyPost).at(-1)!
    expect(last.body).toMatchObject({ accessReason: REASON, purpose: 'referral', versionId: 'doc-1-v1' })
    expect(sentRows(last)).toEqual(['row-a-ldl', 'row-a-nov'])
  })

  it('HZ-008 409 document-context-mismatch：送り直させず、［患者を開き直す］だけを置く', async () => {
    const c = await start()
    await readyCopy()
    c.answer(copyPost, () => problem(409, 'document-context-mismatch'))
    await sendCopy()
    await waitPage('患者か受付が合いません')
    expect(screen.getByRole('button', { name: '患者を開き直す' })).toBeTruthy()
    expect([pressable(runCopy()), pressable(again())]).toEqual([false, false])
    nothingOut()
    expect(c.of(copyPost)).toHaveLength(1)
  })

  it.each([['符号のない 400', () => json({ status: 400 }, 400)], ['404', () => new Response('', { status: 404 })], ['知らない符号の 409', () => problem(409, 'x-unknown')], ['500', () => json({ status: 500 }, 500)]] as const)('最初の応答が %s：紙を出さず、刷ったとも書かず、知らせを出してフォーカスを残す', async (_n, reply) => {
    const c = await start()
    await readyCopy()
    const before = page()
    c.answer(copyPost, reply)
    await sendCopy()
    await pause()
    nothingOut()
    expect(page(), '何も知らせていない').not.toBe(before)
    expect(page()).toMatch(/印刷[^。]*(できません|分かりません)|紙は出ていません/)
    await focusKept()
    expect(c.of(copyPost)).toHaveLength(1)
  })
})

describe('REQ-331 写しの印刷の結果が分からない：できたとも、できていないとも言い切らない', () => {
  const lost = async (effect = true, prepare?: (c: CopyDesk) => void) => {
    const c = await startMixed(prepare)
    await readyCopy('紹介・情報提供')
    c.lose(copyPost, effect)
    await sendCopy()
    await waitFor(() => expect(copyText()).toContain(squeeze(UNKNOWN)))
    nothingOut()
    return c
  }

  it.each([['届いていた（200）', true], ['届いていなかった（201）', false]] as const)('%s：［もう一度試す］は同じ requestId・同じ本文で送り、刷った記録は1件・紙は1回', async (_n, effect) => {
    const c = await lost(effect)
    // 待つ間に目的やチェックを触れても、確かめ直しは最初に送った本文のまま
    const other = within(copyWin()!).queryByRole<HTMLInputElement>('radio', { name: /その他/ })
    if (other !== null && !other.disabled) fireEvent.click(other)
    await tap(again(), '［もう一度試す］')
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#1']]))
    const [first, second] = c.of(copyPost).map((k) => k.body)
    expect(second).toEqual(first)
    expect(c.copies).toHaveLength(1)
  })

  it.each([['500', () => json({ status: 500 }, 500)], ['符号のない 400', () => json({ status: 400 }, 400)], ['403', () => problem(403, 'permission-denied')], ['404', () => new Response('', { status: 404 })]] as const)('確かめ直しが %s：最初の印刷の記録が「できていない」と言い切らず、紙も出さない', async (_n, reply) => {
    const c = await lost()
    c.answer(copyPost, reply)
    await tap(again(), '［もう一度試す］')
    await waitFor(() => expect(c.of(copyPost)).toHaveLength(2))
    await pause()
    nothingOut()
    expect(page()).not.toMatch(DENIED)
    expect(page()).toMatch(/分かりません|確かめられません/)
  })

  it('その間に値の元が変わった（409 print-content-changed）：前の紙を出さず、読み直してチェックを外し、新しい requestId で確かめ直させる', async () => {
    const c = await lost()
    sourceOf(c, 'a-cre').state = 'withdrawn'
    await tap(again(), '［もう一度試す］')
    await waitFor(() => expect(copyText()).toContain(squeeze(CHANGED)))
    nothingOut()
    expect(page()).not.toMatch(DENIED)
    await waitFor(() => expect(copyText(), '読み直した内容になっていない').toContain('出所が取消された'))
    expect(checks(copyWin()).map((x) => x.checked)).toEqual([false, false])
    if (chosen(copyWin()).length === 0) pick('紹介・情報提供')
    checkAll()
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-1-v1#2']]))
    const ids = c.of(copyPost).map((k) => k.body.requestId)
    expect([ids[1] === ids[0], ids[2] === ids[0]]).toEqual([true, false])
  })
})

describe('HZ-006・HZ-590 写しの応答が、窓で確かめた版の写しの紙でない（応答に患者と文書の ID はない。20.8・20.13 の4）', () => {
  const SHARED = { goal: { text: '同じ文の目標' } }
  const pages = (body: Json) => (body.paper as { pages: Json[] }).pages
  const two = (c: CopyDesk, doc: Doc, n: number): Json => {
    const own = c.copyBody(c.find('doc-1'), 1)
    const [first, second] = [pages(own)[0]!, pages(c.copyBody(doc, 1, n))[0]!]
    return { ...own, paper: { layoutVersion: 1, pageCount: 2, pages: [{ ...first, pageText: '2枚中1枚目' }, { ...second, pageText: '2枚中2枚目' }] } }
  }
  const stranger = (c: CopyDesk) => { c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2', cells: SHARED })); return c.find('doc-9') }
  const second = (c: CopyDesk) => { c.put(fixedPlan('doc-2', { ...OLD, cells: SHARED })); return c.find('doc-2') }
  const wrong: readonly (readonly [string, (c: CopyDesk) => Json])[] = [
    ['同じ読みの別の患者の、同じ文の紙', (c) => c.copyBody(stranger(c), 1)],
    ['同じ患者の別の文書の、同じ文の紙', (c) => c.copyBody(second(c), 1)],
    ['同じ文書の、前の版の紙', (c) => c.copyBody(c.find('doc-1'), 1, 1)],
    ['2ページ目だけが別の患者の紙', (c) => two(c, stranger(c), 1)],
    ['2ページ目だけが前の版の紙', (c) => two(c, c.find('doc-1'), 1)],
    ['「写し」の印のない、渡すための紙', (c) => c.printBody(c.find('doc-1'), { printId: 'print-x', printNumber: 1, printedAt: NOW })],
  ]
  it.each(wrong.flatMap(([name, make]) => ([['最初の応答（201）', false], ['結果が分からない後の送り直し（200）', true]] as const).map(([when, resent]) => [name, when, make, resent] as const)))('%s が、%sで返る：紙を置かず、印刷の画面を開かず、知らせと［閉じる］だけにする', async (_w, _n, make, resent) => {
    const c = await start(undefined, (x) => {
      x.put(fixedPlan('doc-1', { cells: SHARED }))
      // 欄の文を変えない訂正（第2版が今の版）
      x.corrected('doc-1')
      x.fact(x.find('doc-1')).versions[1]!.cells = SHARED
      x.find('doc-1').cells = SHARED
    })
    await readyCopy()
    if (resent) {
      c.lose(copyPost)
      await sendCopy()
      await waitFor(() => expect(copyText()).toContain(squeeze(UNKNOWN)))
    }
    const body = make(c)
    c.answer(copyPost, () => json(body, resent ? 200 : 201))
    await tap(resent ? again() : runCopy())
    await waitFor(() => expect(c.of(copyPost)).toHaveLength(resent ? 2 : 1))
    await waitFor(() => expect(copyText()).toContain('印刷用に届いた内容が、この窓の患者・文書・版と合わなかったため、紙は出ていません。印刷の記録は残っていることがあります。'))
    nothingOut()
    expect([pressable(runCopy()), pressable(again())]).toEqual([false, false])
    expect(within(copyWin()!).getAllByRole('button').filter(pressable).map((b) => squeeze(b.textContent))).toEqual(['閉じる'])
    expect(page()).not.toContain(haruko2.patientNumber.padStart(7, '0'))
    await focusKept()
    await shut(copyWin())
    await openCopy()
    expect([chosen(copyWin()), checks(copyWin())]).toEqual([[], []])
  })
})
