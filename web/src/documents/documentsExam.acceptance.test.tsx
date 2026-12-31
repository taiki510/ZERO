// #550 E2a 診察画面 X の「文書」（docs/specs/documents.md 20.3・26.1・26.3、20.17 の DOC-V23・V12・V13・V16・V18 のうち X の分）の受入テスト。実装より先に qa が書いた。部品と推測した点は documentKit.test.tsx。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  anyCounts, countsRead, createPost, docPane, docTab, documentRead, earlier, examBar, focusKept, focusText, haruko, haruko2, json, letter, listRead, openDocTab, openExam, orderTab, page, pause, plan, press, pressable, problem, recordFinalize, recordSave, server500, sheet, squeeze, start, tabText,
  type, waitPage, withoutDocuments, writing, type Desk, type Json,
} from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })

const refText = () => squeeze(screen.getByRole('region', { name: '参照' }).textContent)
const bar = () => squeeze(examBar().textContent)
const review = (over: Json = {}): Json => ({ handedOverOn: '2026-08-27', months: 3, days: 15, highlight: false, highlightAfterMonths: null, ...over })
const reads = (desk: Desk) => ({ counts: desk.of(anyCounts).length, list: desk.of(listRead).length })
const FAILED = '療養計画書の直前の交付：読み込めませんでした。'

describe('DOC-V23・HZ-599・HZ-600 X を開いただけでは、患者の文書の一覧を読まない', () => {
  it('件数を1回だけ読んで、タブ・確定の帯・直前の交付を出す。「文書」を選ぶと一覧を1回読み、ほかのタブへ移って戻っても増えない', async () => {
    const desk = start([plan('doc-1')], (d) => (d.review['p-1'] = review()))
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書（下書き1）'))
    expect(bar()).toContain('文書の下書き：1件（この確定には入りません）')
    expect(refText()).toContain('療養計画書の直前の交付2026/08/27（3か月と15日前）')
    fireEvent.click(orderTab(/^検査/))
    fireEvent.click(orderTab(/^処方/))
    await pause()
    expect(reads(desk)).toEqual({ counts: 1, list: 0 })
    expect(desk.of(documentRead)).toEqual([])

    await openDocTab()
    await waitFor(() => expect(squeeze(docPane().textContent)).toContain('続きを書く'))
    expect(squeeze(docPane().textContent)).toContain('療養計画書の直前の交付2026/08/27（3か月と15日前）')
    fireEvent.click(orderTab(/^処方/))
    fireEvent.click(docTab()!)
    await pause()
    expect(reads(desk)).toEqual({ counts: 1, list: 1 })
  })

  it('下書きの数はこの受付のもの。前の受付にだけあるときは0件の形で、確定の帯にも出さない', async () => {
    const desk = start([plan('doc-old', { encounterId: 'e-old' })])
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書'))
    expect(desk.counts('p-1')).toMatchObject({ inProgress: 1 })
    expect(bar()).not.toContain('文書の下書き')
  })

  it('未交付の版の訂正中（inProgress は0）でも、この受付の下書きとして出す', async () => {
    start([], (d) => (d.countsOver = { undelivered: 1, inProgress: 0, draftsByEncounter: [{ encounterId: 'e-1', drafts: 1 }] }))
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書（下書き1）'))
    expect(bar()).toContain('文書の下書き：1件')
  })

  it('読み終わるまで「文書（読み込み中）」。一覧を読んだら、その応答の数と直前の交付に替わる', async () => {
    const held: ReturnType<Desk['hold']>[] = []
    const desk = start([plan('doc-1')], (d) => held.push(d.hold(countsRead)))
    await openExam()
    await waitFor(() => expect(held[0]!.arrived()).toBe(true))
    expect(tabText()).toBe('文書（読み込み中）')
    await held[0]!.release()
    await waitFor(() => expect(tabText()).toBe('文書（下書き1）'))
    expect(refText()).toContain('療養計画書の交付の記録なし')

    // 別の画面で1つ増え、交付も記録された
    desk.docs.push(letter('doc-2'))
    desk.review['p-1'] = review({ handedOverOn: '2026-12-12', months: 0, days: 0 })
    await openDocTab()
    await waitFor(() => expect(tabText()).toBe('文書（下書き2）'))
    expect(bar()).toContain('文書の下書き：2件')
    expect(refText()).toContain('療養計画書の直前の交付2026/12/12（今日）')
    expect(desk.of(countsRead)).toHaveLength(1)
  })

  it.each<[string, (d: Desk) => void]>([
    ['503', (d) => d.answer(countsRead, () => problem(503, 'document-source-unreadable'))],
    ['通信の失敗', (d) => d.lose(countsRead)],
    ['足した項目が応答にない', (d) => d.answer(countsRead, () => json({ patientId: 'p-1', counts: { undelivered: 0, undeliveredPreviousEncounters: 0, inProgress: 0, needsAttention: 0 } }))],
  ])('件数を読めない（%s）：0件・「なし」と出さず、［読み直す］で直る', async (_n, prepare) => {
    const desk = start([plan('doc-1')], (d) => { prepare(d); d.review['p-1'] = review() })
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書（読めません）'))
    expect(bar()).toContain('文書の下書き：読めません')
    expect(refText()).toContain(FAILED)
    expect(page()).not.toContain('交付の記録なし')
    const line = [...screen.getByRole('region', { name: '参照' }).querySelectorAll<HTMLElement>('*')].filter((e) => squeeze(e.textContent).includes(FAILED) && within(e).queryAllByRole('button', { name: '読み直す' }).length > 0).at(-1)
    expect(line, '直前の交付の［読み直す］がない').toBeDefined()
    press('読み直す', line!)
    await waitFor(() => expect(tabText()).toBe('文書（下書き1）'))
    expect(refText()).toContain('2026/08/27（3か月と15日前）')
    expect(desk.of(listRead)).toEqual([])
  })

  it('403 access-reason-required：理由の窓を出さず、［読み直す］も出さず、同じ開いた回では自動で読み直さない', async () => {
    const desk = start([], (d) => d.answer(anyCounts, () => problem(403, 'access-reason-required'), true))
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書（読めません）'))
    expect(refText()).toContain(`${FAILED}文書の面を開くと、理由を選んで読めます。`)
    // 参照の面には、前回の記録と処方の［読み直す］もある（#1364）ので、直前の交付の行の中だけを見る
    const failed = [...screen.getByRole('region', { name: '参照' }).querySelectorAll<HTMLElement>('*')].filter((e) => squeeze(e.textContent).includes(FAILED)).at(-1)
    expect(failed, '直前の交付の行がない').toBeDefined()
    expect(within(failed!).queryByRole('button', { name: '読み直す' })).toBeNull()
    // 行の外にも足していない：参照の面の［読み直す］は、前回の記録と処方の1つだけ
    expect(within(screen.getByRole('region', { name: '参照' })).getAllByRole('button', { name: '読み直す' })).toHaveLength(1)
    fireEvent.click(orderTab(/^検査/))
    fireEvent.click(orderTab(/^処方/))
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(reads(desk)).toEqual({ counts: 1, list: 0 })
  })

  it('一覧を読めない：「ないとは限りません」と［読み直す］を出し、文書がないとは書かない', async () => {
    start([plan('doc-1')], (d) => d.answer(listRead, server500))
    await openExam()
    await openDocTab()
    await waitPage('文書を読み込めませんでした。ないとは限りません。')
    expect(tabText()).toBe('文書（下書き1）') // 件数は、読めたものを残す
    press('読み直す', docPane())
    await waitFor(() => expect(squeeze(docPane().textContent)).toContain('続きを書く'))
  })
})

describe('REQ-333・HZ-595 直前の交付の文（日付の計算を画面でしない）', () => {
  it.each<[string, Json | null, string]>([
    ['月と日', review({ months: 3, days: 20 }), '療養計画書の直前の交付2026/08/27（3か月と20日前）'],
    ['0か月', review({ months: 0, days: 20 }), '療養計画書の直前の交付2026/08/27（20日前）'],
    ['0日', review({ months: 3, days: 0 }), '療養計画書の直前の交付2026/08/27（3か月前）'],
    ['両方0', review({ handedOverOn: '2026-12-12', months: 0, days: 0 }), '療養計画書の直前の交付2026/12/12（今日）'],
    ['記録なし', null, '療養計画書の交付の記録なし'],
    ['設定の月数を過ぎた', review({ months: 5, highlight: true, highlightAfterMonths: 4 }), '設定の月数（4か月）を過ぎています'],
    ['設定を読めない', review({ settingUnreadable: true }), '見直しの月数の設定を読み込めませんでした。'],
  ])('%s', async (_n, value, text) => {
    start([], (d) => { if (value !== null) d.review['p-1'] = value })
    await openExam()
    await waitFor(() => expect(refText()).toContain(text))
    if (value?.highlight !== true) expect(page()).not.toContain('を過ぎています')
    expect(page()).not.toContain('見直してください') // 事実だけを書く（12節）
  })
})

describe('HZ-599 記録を確定した後に、書いている途中の文書を知らせる（DOC-V23・V16）', () => {
  const finish = async (desk: Desk) => {
    await waitFor(() => expect(pressable(within(examBar()).getByRole('button', { name: '内容を確かめて確定する' }))).toBe(true))
    press('内容を確かめて確定する', examBar())
    press('確定する', await screen.findByRole('dialog', { name: '記録を確定する' }))
    await waitFor(() => expect(desk.of(recordFinalize)).toHaveLength(1))
  }

  it('1件：確定は止めず、知らせと［文書の面を開く］を出す。フォーカスはそのボタンへ動かさない', async () => {
    const desk = start([plan('doc-1')])
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書（下書き1）'))
    await finish(desk)
    await waitPage('この受付に、書いている途中の文書が1件あります。')
    await focusKept()
    expect(focusText()).not.toBe('文書の面を開く')
    expect(desk.of(listRead)).toEqual([])
    press('文書の面を開く')
    await waitFor(() => expect(docTab()!.getAttribute('aria-selected')).toBe('true'))
    await waitFor(() => expect(desk.of(listRead)).toHaveLength(1))
  })

  it('0件：何も足さない', async () => {
    const desk = start([plan('doc-old', { encounterId: 'e-old' })])
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書'))
    await finish(desk)
    await pause()
    expect(page()).not.toContain('書いている途中の文書')
  })

  it('読めない：0件に見せず、確かめるよう出す', async () => {
    const desk = start([plan('doc-1')], (d) => d.answer(anyCounts, server500, true))
    await openExam()
    await waitFor(() => expect(tabText()).toBe('文書（読めません）'))
    await finish(desk)
    await waitPage('書いている途中の文書があるかを読み込めませんでした。文書の面で確かめてください。')
    expect(screen.getByRole('button', { name: '文書の面を開く' })).toBeTruthy()
  })
})

describe('REQ-331・REQ-332・HZ-006 文書を作る（DOC-V12・V13・V16）', () => {
  it('［療養計画書を作る］：この患者・この受付で1つだけ作り、その文書を書く画面へ移る。2度押しでも1つ', async () => {
    const desk = start()
    await openExam()
    await openDocTab()
    const make = within(docPane()).getByRole('button', { name: '療養計画書を作る' })
    fireEvent.click(make)
    fireEvent.click(make)
    await waitFor(() => expect(writing()).toBe(true))
    await pause()
    const sent = desk.of(createPost)
    expect(sent.map((c) => c.path)).toEqual(['/api/encounters/e-1/documents'])
    expect(sent[0]!.body).toMatchObject({ patientId: 'p-1', templateId: 't-care' })
    expect(sent[0]!.body.requestId).toEqual(expect.any(String))
    const title = squeeze(screen.getByRole('heading', { level: 1 }).textContent)
    expect(title).toContain('療養計画書を書く')
    expect(title).toContain('架空春子')
    expect(page()).toContain('本日09:55受付')
    await focusKept()
  })

  it('先に SOAP の書きかけを保存する。保存できたか分からなければ（500。#1521）、作らず、移らず、入力を残す', async () => {
    const desk = start([], (d) => d.answer(recordSave, server500))
    await openExam()
    await openDocTab()
    const s = screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S/ })
    type(s, '文書の前に書いた訴え')
    press('療養計画書を作る', docPane())
    await waitPage('診察の記録を下書きとして保存できたか確かめられませんでした。入力は残っています。文書を書く画面へは移っていません。［下書きを保存する］を押し、保存できてから、もう一度押してください。')
    await pause()
    expect(writing()).toBe(false)
    expect(desk.of(createPost)).toEqual([])
    expect(s.value).toBe('文書の前に書いた訴え')

    press('療養計画書を作る', docPane())
    await waitFor(() => expect(writing()).toBe(true))
    expect(desk.of((c) => recordSave(c) || createPost(c)).map((c) => c.method)).toEqual(['PUT', 'PUT', 'POST'])
    expect(desk.of(recordSave).at(-1)!.body.subjective).toBe('文書の前に書いた訴え')
  })

  it('409 open-draft-exists：ある文書を［続きを書く］で開く。2つ目を作る操作は置かない', async () => {
    const desk = start()
    await openExam()
    await openDocTab()
    await waitFor(() => expect(desk.of(listRead)).toHaveLength(1))
    desk.docs.push(plan('doc-1')) // 別の画面で先に作られた
    press('療養計画書を作る', docPane())
    await waitPage('この受付には、書いている途中の療養計画書があります。')
    expect(within(docPane()).queryByRole('button', { name: /もう1つ|それでも/ })).toBeNull()
    fireEvent.click(within(docPane()).getAllByRole('button', { name: '続きを書く' })[0]!)
    await waitFor(() => expect(writing()).toBe(true))
    expect(desk.of(documentRead).at(-1)!.path).toBe('/api/documents/doc-1')
    expect(desk.docs).toHaveLength(1)
  })

  it('作成の応答が届かない：「作っていない」と言い切らず、もう一度押すと同じ requestId で送り、作られた文書を開く', async () => {
    const desk = start([], (d) => d.lose(createPost))
    await openExam()
    await openDocTab()
    press('療養計画書を作る', docPane())
    await waitFor(() => expect(desk.of(createPost)).toHaveLength(1))
    await pause()
    expect(writing()).toBe(false)
    expect(page()).not.toMatch(/作っていません|作成していません|作れませんでした/)
    expect(page()).toMatch(/分かりません/)
    press('療養計画書を作る', docPane())
    await waitFor(() => expect(writing()).toBe(true))
    const [first, second] = desk.of(createPost)
    expect(second!.body.requestId).toBe(first!.body.requestId)
    expect(desk.docs).toHaveLength(1)
  })

  it.each<[string, () => Response]>([
    ['取り消した受付（409 encounter-cancelled）', () => problem(409, 'encounter-cancelled')],
    ['取り違えの 409', () => problem(409, 'document-context-mismatch')],
    ['403', () => problem(403, 'forbidden')],
  ])('作成が断られた（%s）：書く画面へ移らず、知らせる。送り直さない', async (_n, refuse) => {
    const desk = start([], (d) => d.answer(createPost, refuse))
    await openExam()
    await openDocTab()
    await waitFor(() => expect(desk.of(listRead)).toHaveLength(1))
    await pause()
    const before = page()
    press('療養計画書を作る', docPane())
    await waitFor(() => expect(desk.of(createPost)).toHaveLength(1))
    await pause()
    expect(page()).not.toBe(before)
    expect(writing()).toBe(false)
    expect(desk.of(createPost)).toHaveLength(1) // 画面が患者・受付を推し量って送り直さない
  })

  it('作成の応答を待つ間に、同じ読みの別の患者を開いた：前の患者の書く画面へ移らず、氏名を出さずに知らせる', async () => {
    const held: ReturnType<Desk['hold']>[] = []
    const desk = start([], (d) => held.push(d.hold(createPost)))
    await openExam()
    await openDocTab()
    press('療養計画書を作る', docPane())
    await waitFor(() => expect(held[0]!.arrived()).toBe(true))
    await openExam(haruko2)
    await held[0]!.release()
    expect(writing()).toBe(false)
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(haruko2.name)
    await waitPage('別の患者を開いたため、前の患者の文書の操作')
    expect(page()).not.toContain(squeeze(haruko.name))
    expect(desk.of(documentRead)).toEqual([])
  })
})

describe('HZ-006・HZ-007 遅れて届いた件数・一覧を、別の患者に当てない（DOC-V13）', () => {
  it.each(['件数', '一覧'] as const)('%s：同じ読みの別の患者を開いた後に届いても、タブ・帯・直前の交付・行が変わらない', async (what) => {
    const held: ReturnType<Desk['hold']>[] = []
    const desk = start([plan('doc-1')], (d) => {
      d.review['p-1'] = review()
      held.push(d.hold(what === '件数' ? countsRead : listRead))
    })
    await openExam()
    if (what === '一覧') await openDocTab()
    await waitFor(() => expect(held[0]!.arrived()).toBe(true))
    await openExam(haruko2)
    await openDocTab()
    await waitFor(() => expect(tabText()).toBe('文書'))
    await held[0]!.release()
    await pause()
    expect(tabText()).toBe('文書')
    expect(bar()).not.toContain('文書の下書き')
    expect(refText()).toContain('療養計画書の交付の記録なし')
    expect(squeeze(docPane().textContent)).not.toContain('続きを書く')
    expect(desk.of(anyCounts).map((c) => c.path)).toEqual(['/api/patients/p-1/document-counts', '/api/patients/p-2/document-counts'])
  })
})

describe('REQ-701・HZ-600 書けない文書・権限のない職員（DOC-V18 の X の分）', () => {
  it('同僚の書いている文書：書き手の氏名を出し、［続きを書く］を出さない。確定した文書は種類と状態だけ', async () => {
    start([plan('doc-3', { author: { id: 'd-3', name: '架空 三郎' } }), earlier('doc-fin', { encounterId: 'e-1' })])
    await openExam()
    await openDocTab()
    await waitFor(() => expect(squeeze(docPane().textContent)).toContain('書き手：架空三郎'))
    expect(within(docPane()).queryByRole('button', { name: '続きを書く' })).toBeNull()
    expect(squeeze(docPane().textContent)).toContain('確定')
  })

  it('文書の権限のない職員には、タブを出さず、文書のどの口も呼ばない', async () => {
    const desk = start([plan('doc-1')], undefined, withoutDocuments)
    await openExam()
    await pause()
    expect(docTab()).toBeNull()
    expect(page()).not.toContain('文書の下書き')
    expect(desk.of((c) => /document/.test(c.path))).toEqual([])
  })

  it('［診察に戻る］：同じ受付の「文書」の面に戻り、選んだものとして一覧を読み直す', async () => {
    const desk = start([plan('doc-1')])
    await openExam()
    await openDocTab()
    await waitFor(() => expect(within(docPane()).queryByRole('button', { name: '続きを書く' })).not.toBeNull())
    press('続きを書く', docPane())
    await waitFor(() => expect(writing()).toBe(true))
    await waitFor(() => expect(sheet().querySelector('textarea')).not.toBeNull())
    press('診察に戻る')
    await waitFor(() => expect(docTab()?.getAttribute('aria-selected')).toBe('true'))
    await waitFor(() => expect(desk.of(listRead)).toHaveLength(2))
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(haruko.name)
  })
})
