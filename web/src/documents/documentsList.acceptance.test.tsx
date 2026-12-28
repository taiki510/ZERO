// 文書の一覧 DO と、左の列・会計連携・処方箋に出す件数（#550 の E2b）の受入テスト。実装より先に qa が書いた（Pending の印は付けない。test/ のブランチの verify.sh が画面の試験を外す）。
// 仕様：docs/specs/documents.md 20.6・20.10・20.13・20.17（DOC-V8・V9・V18・V24）、6.10（件数）。架空の患者・職員・値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  administrator, anyCounts, between, button, clerk, countsRead, detailText, dietitian, doctor, documentRead, documentsItem, documentsLabel, enterDocuments, expectStopped, fixedPlan, giveReason, groupOf, HANDOVER, haruko, haruko2, itemText, json, know, listRead, listText,
  mainText, near, NO_HAND, nurse, OLD, open, openBilling, openBySearch, openDocuments, openSelected, other, page, patientRead, pause, plan, pressable, PRINT, problem, REASON, reasonDialog, SECRET, select, sessionAsked, sourceOf, squeeze, waitPage, withValues,
} from './documentsCounterKit.test'
import type { Counter, Doc } from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })

const SLIPS = '処方箋'
const openSlips = async () => {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: SLIPS }))
  await waitFor(() => expect(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: SLIPS }).getAttribute('aria-current')).toBe('page'))
}
/** 本日の未交付1・下書き1、前の受付の未交付1（CASE-01-v2 の場面10a）。 */
const morning = (c: Counter) => {
  c.put(fixedPlan('doc-1'), { title: '療養計画書A' })
  c.put(plan('doc-2'), { title: '紹介状B' })
  c.put(fixedPlan('doc-3', { ...OLD, author: other }), { title: '紹介状C' })
}
const STRIP = 'この患者に、渡していない文書が2件あります（うち前の受付 1件）。書いている途中の文書が1件あります。'

describe('REQ-332・HZ-599 DOC-V8 渡していない文書と書いている途中の文書の件数を、窓口が必ず開く画面に出す', () => {
  it.each([['医事職員', clerk], ['看護師', nurse]] as const)('%s：左の列・会計連携・処方箋・DO の見出しに、前の受付の未交付と下書きの件数が出て、［文書を開く］で DO が開く', async (_n, session) => {
    open([], session, morning)
    await openBilling()
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付2・下書き1）'))
    await waitPage(STRIP)
    await openSlips()
    await waitPage(STRIP)
    fireEvent.click(near(STRIP, '文書を開く')!)
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
    expect(squeeze(screen.getByRole('heading', { level: 1 }).textContent)).toBe('文書架空春子（患者ID0000101）')
    expect(mainText()).toContain('未交付2・下書き1')
    expect(mainText()).toContain('10:20時点の内容')
  })

  it('医師：未交付・下書きに「対応が要る」が足され、件数は会計連携の1行にも出る', async () => {
    open([], doctor, (c) => { morning(c); c.put(withValues('doc-4'), { title: '療養計画書D', handovers: [{}] }); sourceOf(c, 'a-nov').state = 'unlinked' })
    await openBilling()
    await waitFor(() => expect(documentsLabel()).toBe('文書（対応が要る1・未交付2・下書き1）'))
    await waitPage(STRIP)
  })

  it('件数はサーバーの counts だけから作り、画面で行を数えない（会計連携は件数の口、DO は一覧の応答）', async () => {
    const c = open([], clerk, (x) => { morning(x); x.countsOver = { undelivered: 5, undeliveredPreviousEncounters: 4, inProgress: 3 } })
    await openBilling()
    await waitPage('渡していない文書が5件あります（うち前の受付 4件）。書いている途中の文書が3件あります。')
    c.countsOver = { undelivered: 7, undeliveredPreviousEncounters: 4, inProgress: 0 }
    await enterDocuments()
    await waitFor(() => expect(mainText()).toContain('未交付7'))
    expect(documentsLabel()).toBe('文書（未交付7）')
    expect(mainText()).not.toContain('下書き0')
  })

  it('渡した版の訂正中は「書いている途中」に数え、行に「訂正中」と出す。渡していない版の訂正中は未交付のまま「渡せない：訂正中」と出す', async () => {
    const c = open([], clerk, (x) => {
      x.put(fixedPlan('doc-1'), { title: '療養計画書A', handovers: [{}] })
      x.put(fixedPlan('doc-2'), { title: '紹介状B' })
      for (const d of x.docs) x.correcting(d.documentId)
    })
    know(c)
    await openDocuments()
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付1・下書き1）'))
    expect(itemText('療養計画書A')).toContain('訂正中')
    expect(itemText('療養計画書A')).not.toContain('未交付')
    expect(itemText('紹介状B')).toContain('未交付')
    expect(itemText('紹介状B')).toContain('渡せない：訂正中')
  })

  it('0件：列は「文書」、会計連携と処方箋は「渡す文書：ありません（10:20 時点）」。注意の知らせも［文書を開く］も出さない', async () => {
    open([], clerk)
    await openBilling()
    await waitPage('渡す文書：ありません（10:20 時点）')
    expect(documentsLabel()).toBe('文書')
    await openSlips()
    await waitPage('渡す文書：ありません（10:20 時点）')
    expect(page()).not.toContain('渡していない文書が')
  })

  it.each([['503', () => json({ status: 503 }, 503)], ['件数の項目がない 200', () => json({ patientId: 'p-1', counts: {}, carePlanReview: null })]] as const)('件数を読めない（%s）：0件に見せず、［読み直す］で件数が出る', async (_n, reply) => {
    let failing = true
    open([], clerk, (x) => { morning(x); x.answer((k) => failing && anyCounts(k), reply, true) })
    await openBilling()
    await waitPage('渡す文書：読み込めませんでした。ないとは限りません。')
    await waitFor(() => expect(documentsLabel()).toBe('文書（件数を読み込めません）'))
    expect(page()).not.toContain('渡す文書：ありません')
    failing = false
    fireEvent.click(near('渡す文書：読み込めませんでした。', '読み直す')!)
    await waitPage(STRIP)
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付2・下書き1）'))
  })

  it('403 access-reason-required：理由の窓を出さず「件数を読み込めません」とし、同じ開いた回では画面を移っても自動で呼び直さない。DO を開くと理由を聞き、選んだ理由で一覧を読む', async () => {
    const c = open([], clerk, (x) => { morning(x); x.reasonNeeded = true })
    await openBilling()
    await waitFor(() => expect(documentsLabel()).toBe('文書（件数を読み込めません）'))
    const asked = c.of(countsRead).length
    expect(asked).toBeGreaterThan(0)
    await openSlips()
    await pause()
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '会計連携' }))
    await pause(100)
    expect(reasonDialog(), '患者を開いただけで理由の窓が出た').toBeNull()
    expect(c.of(countsRead)).toHaveLength(asked)
    fireEvent.click(documentsItem()!)
    await giveReason()
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
    expect(c.of(listRead).at(-1)!.params.get('accessReason')).toBe(REASON)
  })

  it('理由を選んで開いた患者：選んだ理由を付けて件数を読み、数が出る（理由なしの呼び出しで拒否の記録を残さない）', async () => {
    const c = open([], clerk, (x) => {
      morning(x)
      x.reasonNeeded = true
      x.visits = x.visits.filter((v) => v.encounterId !== 'e-1' || v.patient !== haruko).concat({ ...x.visits[0]!, cancelled: true })
      x.answer((k) => patientRead(k) && k.params.get('accessReason') === null, () => problem(403, 'access-reason-required'), true)
    })
    const opening = openBySearch(haruko)
    await giveReason()
    await opening
    await waitFor(() => expect(documentsLabel()).toContain('未交付2'))
    expect(c.of(countsRead).map((k) => k.params.get('accessReason'))).toEqual(c.of(countsRead).map(() => REASON))
  })
})

describe('REQ-333 DOC-V18 職種ごとに出すもの', () => {
  it.each([['管理栄養士', dietitian], ['管理者', administrator]] as const)('%s：左の列に「文書」を出さず、件数・一覧・渡し方の口を1回も呼ばない', async (_n, session) => {
    const c = open([], session, morning)
    await openBySearch(haruko)
    await pause(100)
    expect(documentsItem()).toBeNull()
    expect(c.calls.filter((k) => /document/.test(k.path))).toEqual([])
  })

  it.each([['看護師', nurse, false], ['医事職員', clerk, false], ['医師', doctor, true]] as const)('%s：印刷と交付は出る。訂正と取消は医師にだけ出る。写しは看護師・医事職員に出ない', async (_n, session, writes) => {
    const c = open([], session, morning)
    await openSelected(c, '療養計画書A')
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(true)
    for (const name of ['訂正を始める', '取消にする']) expect(button(name) !== null, name).toBe(writes)
    if (!writes) expect(button(/写し/)).toBeNull()
  })

  it.each([['看護師', nurse], ['医事職員', clerk]] as const)('%s：下書きの行に、誰が書いているかと、帰る前に医師へ確かめることが出て、［続きを書く］［破棄］は出ない', async (_n, session) => {
    const c = open([], session, morning)
    know(c)
    await openDocuments()
    await waitFor(() => expect(itemText('紹介状B')).toContain('架空一郎（医師）が書いています（保存10:14）。帰る前に渡すかを医師に確かめてください。'))
    expect(button(/続きを書く/)).toBeNull()
    expect(button(/破棄/)).toBeNull()
  })
})

describe('HZ-006 DOC-V8 一覧の組：本日の受付・前の受付・渡した文書を混ぜない', () => {
  const HEADS = ['対応が要る文書', '本日の受付', '前の受付（本日の受付ではありません）', '前の受付の、渡した文書・取消した文書']

  it('医師：4つの組に1回ずつ出て、本日の受付が2つなら時刻の順に小見出しが並び、文書のない受付にもそう書く', async () => {
    const c = open([], doctor, (x) => {
      x.secondVisit()
      x.put(fixedPlan('doc-1'), { title: '療養計画書A', handovers: [{}] })
      x.put(fixedPlan('doc-2', OLD), { title: '紹介状B' })
      x.put(fixedPlan('doc-3', OLD), { title: '療養計画書C', handovers: [{}] })
      x.put(fixedPlan('doc-4', OLD), { title: '紹介状D' })
      x.cancelledElsewhere('doc-4')
      x.put(withValues('doc-5', OLD), { title: '療養計画書E', handovers: [{}] })
      sourceOf(x, 'a-nov').state = 'unlinked'
    })
    know(c)
    await openDocuments()
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
    // 渡した後の本日の文書も、本日の受付の所に残る
    expect(['療養計画書E', '療養計画書A', '紹介状B', '療養計画書C', '紹介状D'].map(groupOf)).toEqual([HEADS[0], HEADS[1], HEADS[2], HEADS[3], HEADS[3]].map((h) => squeeze(h)))
    for (const t of ['療養計画書A', '紹介状B', '療養計画書C', '紹介状D', '療養計画書E']) expect(listText().split(t).length - 1, `「${t}」が2つの組に出ている`).toBe(1)
    expect(between('本日 09:55 糖尿病内科', '本日 14:00')).toContain('療養計画書A')
    expect(between('本日 14:00 内科', HEADS[2])).toContain('この受付の文書はありません。')
    expect(between('本日 09:55 糖尿病内科', '本日 14:00')).not.toContain('この受付の文書はありません。')
  })

  it('対応が要る文書がなければ、その組を出さない。看護師・医事職員には、対応が要る文書があっても出さない', async () => {
    const c = open([], doctor, morning)
    know(c)
    await openDocuments()
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
    expect(listText()).not.toContain('対応が要る')
  })

  it('医事職員：元の変わった文書は、組を分けず、本日の受付に「渡せない」の印で出す', async () => {
    const c = open([], clerk, (x) => { x.put(withValues('doc-1'), { title: '療養計画書A' }); sourceOf(x, 'a-nov').state = 'unlinked' })
    know(c)
    await openDocuments()
    await waitFor(() => expect(groupOf('療養計画書A')).toBe('本日の受付'))
    expect(itemText('療養計画書A')).toContain('渡せない')
    expect(page()).not.toContain('対応が要る')
  })

  it('本日の文書が「対応が要る文書」にだけあるとき、本日の受付に「ありません」と書かない（もう1つ作らせない）', async () => {
    const c = open([], doctor, (x) => { x.put(withValues('doc-1'), { title: '療養計画書A' }); sourceOf(x, 'w-today').state = 'superseded' })
    know(c)
    await openDocuments()
    await waitFor(() => expect(groupOf('療養計画書A')).toBe('対応が要る文書'))
    expect(between('本日の受付')).toContain('この受付の文書は、上の「対応が要る文書」にあります。')
    expect(listText()).not.toContain('この受付の文書はありません。')
  })

  it('本日の受付がない・取消した受付の文書：「本日の受付はありません。」と書き、取消した受付の小見出しの下に残す', async () => {
    const c = open([], clerk, (x) => {
      x.secondVisit()
      x.put(fixedPlan('doc-1'), { title: '療養計画書A', handovers: [{}] })
      x.cancelledElsewhere('doc-1')
    })
    know(c)
    await openBilling(haruko, '14:00')
    for (const id of ['e-1', 'e-1b']) c.cancelVisit(id)
    await enterDocuments()
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
    expect(groupOf('療養計画書A')).toBe('本日の受付')
    expect(listText()).toContain('本日の受付はありません。')
    expect(between('本日 09:55 糖尿病内科（取消した受付）')).toContain('療養計画書A')
    expect(itemText('療養計画書A')).toContain('交付後に取消')
  })

  it('対応が要るかを確かめられない（counts も文書も null）：真の文書がなくても組と［読み直す］を出し、文書は元の組に残して「確かめられない」の印を付ける', async () => {
    const c = open([], doctor, (x) => { morning(x); x.put(withValues('doc-4', OLD), { title: '療養計画書D', handovers: [{}] }); sourceOf(x, 'a-nov').state = 'unknown' })
    know(c)
    await openDocuments()
    await waitFor(() => expect(documentsLabel()).toBe('文書（対応が要る：確かめられません・未交付2・下書き1）'))
    expect(mainText()).toContain('対応が要る：確かめられません・未交付2・下書き1')
    expect(between('対応が要る文書', '本日の受付')).toContain('対応が要るかを確かめられない文書があります。')
    expect(groupOf('療養計画書D')).toBe('前の受付の、渡した文書・取消した文書')
    expect(itemText('療養計画書D')).toContain('確かめられない')
    expect(itemText('療養計画書A')).not.toContain('確かめられない')
    sourceOf(c, 'a-nov').state = 'current'
    fireEvent.click(near('対応が要るかを確かめられない文書があります。', '読み直す')!)
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付2・下書き1）'))
    expect(listText()).not.toContain('確かめられない')
  })
})

describe('REQ-332 札と、最初に選ぶ文書', () => {
  it('「未交付」の札は、取消していない文書の今の確定版にだけ付き、数が件数と合う。渡した古い版・取消した文書には事実の札を出す', async () => {
    const c = open([], clerk, (x) => {
      x.put(fixedPlan('doc-1'), { title: '療養計画書A' })
      x.corrected('doc-1') // 渡していない第1版
      x.put(fixedPlan('doc-2'), { title: '紹介状B', handovers: [{}] })
      x.corrected('doc-2') // 渡した第1版
      x.put(fixedPlan('doc-3'), { title: '療養計画書C', handovers: [{}] })
      x.cancelledElsewhere('doc-3')
      x.put(fixedPlan('doc-4'), { title: '紹介状D' })
      x.cancelledElsewhere('doc-4') // 渡していない取消
      x.put(fixedPlan('doc-5'), { title: '療養計画書E', handovers: [{ handedAt: '2026-12-12T01:12:00Z' }] })
    })
    know(c)
    await openDocuments()
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付2）'))
    expect(listText().split('未交付').length - 1).toBe(2)
    for (const t of ['療養計画書A', '紹介状B']) expect(itemText(t), t).toContain('未交付')
    expect(itemText('紹介状B')).toContain('交付後に訂正')
    expect(itemText('紹介状B')).toContain('訂正済み（第2版に置き換え）')
    expect(itemText('療養計画書C')).toContain('交付後に取消')
    expect(itemText('紹介状D')).toContain('取消')
    expect(itemText('紹介状D')).not.toContain('交付後に取消')
    expect(itemText('療養計画書E')).toContain('交付済み')
    expect(itemText('療養計画書E')).toContain('10:12')
    expect(itemText('療養計画書E')).toContain('窓口で手渡し')
  })

  const pick = async (prepare: (c: Counter) => void) => {
    const c = open([], clerk, (x) => { x.secondVisit(); prepare(x) })
    know(c)
    await openDocuments(haruko, '14:00')
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
    await pause()
  }
  it('本日の受付が2つで、未交付が 09:55 に1つだけ：14:00 の会計連携から開いても「本日 09:55」の下に出て、選ばれている', async () => {
    await pick((x) => { x.put(fixedPlan('doc-1'), { title: '療養計画書A' }); x.put(fixedPlan('doc-2', OLD), { title: '紹介状B' }) })
    expect(between('本日 09:55 糖尿病内科', '本日 14:00')).toContain('療養計画書A')
    await waitFor(() => expect(detailText()).toContain('療養計画書A'))
    expect(detailText()).toContain('目標の文〔doc-1〕')
  })
  it.each([
    ['本日の2つの受付に1つずつ未交付', (x: Counter) => { x.put(fixedPlan('doc-1'), { title: '療養計画書A' }); x.put(fixedPlan('doc-2', { encounterId: 'e-1b' }), { title: '紹介状B' }) }],
    ['未交付は前の受付にだけある', (x: Counter) => { x.put(fixedPlan('doc-1', OLD), { title: '療養計画書A' }) }],
    ['本日の文書は渡し終えていて、下書きだけがある', (x: Counter) => { x.put(fixedPlan('doc-1'), { title: '療養計画書A', handovers: [{}] }); x.put(plan('doc-2'), { title: '紹介状B' }) }],
  ] as const)('%s：どれも選ばず、選ぶよう書き、印刷も交付も押せない（別の文書を刷らせない）', async (_n, prepare) => {
    await pick(prepare)
    expect(mainText()).toContain('左の一覧から文書を選んでください。')
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
  })

  it('右の面に、選んだ文書の受付・確定した医師・刷った記録・渡した記録・紙と同じ中身が出る。前の受付の文書は「本日の受付ではありません」と書く。HTML の形の文字は文字のまま出す', async () => {
    const c = open([], clerk, (x) => x.put(fixedPlan('doc-1', { ...OLD, author: other }), { title: '療養計画書A', prints: [{ printedAt: '2026-12-12T01:05:00Z', printedByName: '架空 看子' }] }))
    await openSelected(c, '療養計画書A')
    await waitFor(() => expect(detailText()).toContain('目標の文〔doc-1〕'))
    for (const t of ['2026/08/27（木）', '本日の受付ではありません', '架空 三郎', '10:05', '架空 看子', '架空 春子', '1958年3月14日', '第1版', '1枚中1枚目', '<b>山田さんの</b>&amp;文']) expect(detailText(), t).toContain(squeeze(t))
    expect(c.of(documentRead).at(-1)!.params.get('encounterId')).toBe('e-old')
  })
})

// ---- 渡せない理由と、出所の印 ----

type Stop = { name: string; make: (c: Counter) => void; staff: string; physician: readonly string[] }
const stops: readonly Stop[] = [
  { name: '差し込んだ値が別の患者のものだった', make: (c) => { sourceOf(c, 'a-nov').state = 'unlinked' }, staff: '渡せない理由：差し込んだ値の元が変わりました。医師（架空 一郎）に、訂正か取消を頼んでください。', physician: ['別の患者の値だった', 'HbA1c は別の患者の検査結果でした（結び付けが取り消されました）。'] },
  { name: '差し込んだ値の元が訂正された', make: (c) => { sourceOf(c, 'w-today').state = 'superseded' }, staff: '渡せない理由：差し込んだ値の元が変わりました。医師（架空 一郎）に、訂正か取消を頼んでください。', physician: ['出所が訂正された', '体重 の予診が訂正されました。'] },
  { name: '差し込んだ値の元が取消された', make: (c) => { sourceOf(c, 'w-today').state = 'withdrawn' }, staff: '渡せない理由：差し込んだ値の元が変わりました。医師（架空 一郎）に、訂正か取消を頼んでください。', physician: ['出所が取消された', '体重 の予診が取消されました。'] },
  { name: '取り込めていない訂正がある（知らせ）', make: (c) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }, staff: '渡せない理由：医師がまだ確かめていない知らせがあります。［文書］の画面で確かめるよう、医師に頼んでください。', physician: ['取り込めていない訂正あり'] },
  { name: '差し込んだ値の元を読めない', make: (c) => { sourceOf(c, 'a-nov').state = 'unknown' }, staff: '差し込んだ値の元を読めませんでした。渡してよいか分からないので、印刷できません。少し待って［読み直す］を押してください。', physician: ['確かめられない'] },
  { name: '医師が訂正中（書き手はほかの医師）', make: (c) => c.correcting('doc-1', { author: other }), staff: '渡せない理由：医師が訂正中です。訂正を確定するか破棄するよう、医師（架空 三郎）に頼んでください。', physician: ['訂正中'] },
  { name: '生年月日が直された', make: (c) => c.fixBirth('p-1', '1985-03-14'), staff: '渡せない理由：確定した後に、患者の生年月日の登録が直されました。紙の生年月日と年齢が今の登録と違います。医師（架空 一郎）に、訂正を頼んでください。', physician: ['渡せない理由：確定した後に、患者の生年月日の登録が直されました。'] },
  { name: '生年月日と氏名の両方が直された', make: (c) => { c.fixBirth('p-1', '1985-03-14'); c.rename('p-1', '仮名 春子', 'カメイ ハルコ') }, staff: '渡せない理由：確定した後に、患者の生年月日の登録が直されました。', physician: ['渡せない理由：確定した後に、患者の生年月日の登録が直されました。'] },
  { name: '取消された', make: (c) => c.cancelledElsewhere('doc-1'), staff: 'この文書は取消されています。', physician: ['この文書は取消されています。'] },
  { name: '結び付け直した検査結果を医師が確認していない', make: (c) => { sourceOf(c, 'a-nov').linkReviewMissing = true }, staff: '渡せない理由：差し込んだ検査結果を、医師がまだ確認していません。医師に、検査結果の確認を頼んでください。確認が済んだら［読み直す］を押してください。', physician: ['結び付け直した後、未確認', '渡せない理由：HbA1c（採取 2026/11/20）の検査結果を、結び付け直した後、医師がまだ確認していません。'] },
]

describe('HZ-589・HZ-591・HZ-600 DOC-V9 渡せない文書：理由と次にすることを出し、印刷も交付も押せない', () => {
  it.each(stops.flatMap((s) => ([['医事職員', clerk], ['看護師', nurse]] as const).map(([who, session]) => [who, s.name, session, s] as const)))('%s：%s。理由の文は決まったとおりで、欄の名前・値・印・理由の自由記述・結び付けの取消を出さない', async (_w, _n, session, s) => {
    const c = open([], session, (x) => { x.put(withValues('doc-1'), { title: '療養計画書A' }); s.make(x) })
    await openSelected(c, '療養計画書A')
    await expectStopped(s.staff, NO_HAND)
    // 紙の中身は返らないので、前に読んだ中身や、欄の名前だけの枠も残っていない
    for (const hidden of ['目標の文', 'HbA1c', '体重', '別の患者', '結び付け', '出所が', SECRET.draft, SECRET.reason, SECRET.cancel]) expect(mainText(), `「${hidden}」が出ている`).not.toContain(squeeze(hidden))
  })

  it.each(stops.map((s) => [s.name, s] as const))('医師：%s。どの欄で何が起きたかを、選んだ文書に出す', async (_n, s) => {
    const c = open([], doctor, (x) => { x.put(withValues('doc-1'), { title: '療養計画書A' }); s.make(x) })
    await openSelected(c, '療養計画書A')
    await expectStopped(...s.physician, NO_HAND)
  })

  it.each([
    ['別の患者の値だった', (c: Counter) => { sourceOf(c, 'a-nov').state = 'unlinked' }], ['出所が訂正された', (c: Counter) => { sourceOf(c, 'a-nov').state = 'superseded' }], ['出所が取消された', (c: Counter) => { sourceOf(c, 'a-nov').state = 'withdrawn' }],
    ['確かめられない', (c: Counter) => { sourceOf(c, 'a-nov').state = 'unknown' }], ['取り込めていない訂正あり', (c: Counter) => { sourceOf(c, 'a-nov').blocked = 'rj-1' }], ['結び付け直した後、未確認', (c: Counter) => { sourceOf(c, 'a-nov').linkReviewMissing = true }],
  ] as const)('HZ-588・HZ-589 DOC-V24 医師：印「%s」が一覧の行にも出る（渡した古い版の行にも）', async (mark, make) => {
    const c = open([], doctor, (x) => {
      x.put(withValues('doc-1', OLD), { title: '療養計画書A', handovers: [{}] })
      // 値を外して訂正した：今の版には印がなく、渡した第1版にだけ残る
      x.put(withValues('doc-2', OLD), { title: '紹介状B', handovers: [{}] })
      x.correcting('doc-2')
      const d = x.find('doc-2')
      x.fact(d).versions.push({ ...x.fact(d).versions[0]!, number: 2, reason: SECRET.reason, cells: { goal: { text: '値を外した文' } } })
      Object.assign(d, { status: 'finalized', fixed: null, cells: { goal: { text: '値を外した文' } } } satisfies Partial<Doc>)
      make(x)
    })
    know(c)
    await openDocuments()
    await waitFor(() => expect(itemText('療養計画書A')).toContain(squeeze(mark)))
    expect(itemText('紹介状B')).toContain(squeeze(mark))
  })

  it('医師：結び付け直した後の未確認には、その検査結果を開く［HbA1c（採取 2026/11/20）の結果を開く］を出す', async () => {
    const c = open([], doctor, (x) => { x.put(withValues('doc-1'), { title: '療養計画書A' }); sourceOf(x, 'a-nov').linkReviewMissing = true })
    await openSelected(c, '療養計画書A')
    await waitFor(() => expect(button(/HbA1c（採取\s*2026\/11\/20）の結果を開く/)).not.toBeNull())
  })
})

describe('REQ-333 20.13 一覧の状態と失敗：空・読み込み中・失敗・権限・失効', () => {
  it('文書が1つもない患者は「この患者の文書はありません。」', async () => {
    open([], clerk)
    await openDocuments()
    await waitFor(() => expect(listText()).toContain('この患者の文書はありません。'))
  })

  it('読み込み中はそう書き、読めなければ「ないとは限りません」と［読み直す］を出す。空に見せない', async () => {
    const c = open([], clerk, morning)
    await openBilling()
    const held = c.hold(listRead)
    await enterDocuments()
    await waitPage('文書を読み込んでいます…')
    expect(page()).not.toContain('この患者の文書はありません。')
    await held.answer(json({ status: 500 }, 500))
    await waitPage('文書を読み込めませんでした。ないとは限りません。')
    expect(page()).not.toContain('この患者の文書はありません。')
    fireEvent.click(near('文書を読み込めませんでした。ないとは限りません。', '読み直す')!)
    await waitFor(() => expect(listText()).toContain('療養計画書A'))
  })

  it('［読み直す］：別の画面で取消された文書が渡せなくなり、件数も替わる', async () => {
    const c = open([], clerk, morning)
    await openSelected(c, '療養計画書A')
    expect(pressable(button(PRINT))).toBe(true)
    c.cancelledElsewhere('doc-1')
    fireEvent.click(near('10:20 時点の内容', '読み直す')!)
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付1・下書き1）'))
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
  })

  it('HZ-006 一覧に、別の患者の応答が返った：中身を出さない', async () => {
    const c = open([], clerk, (x) => { morning(x); x.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2' }), { title: '療養計画書Z' }) })
    c.answer(listRead, () => json(c.list('p-2')))
    await openDocuments()
    await waitPage('文書を読み込めませんでした。ないとは限りません。')
    expect(page()).not.toContain('療養計画書Z')
  })

  it.each([['一覧', listRead], ['選んだ文書', documentRead], ['件数', countsRead]] as const)('%s の 403（権限がない）：セッションを問い直す。開く理由の求めでは問い直さない', async (_n, match) => {
    const c = open([], clerk, morning)
    const before = () => sessionAsked(c)
    c.answer(match, () => problem(403, 'permission-denied'))
    const first = before()
    await openBilling()
    fireEvent.click(await waitFor(() => { expect(documentsItem()).not.toBeNull(); return documentsItem()! }))
    if (match === documentRead) await waitFor(() => expect(listText()).toContain('療養計画書A'))
    await waitFor(() => expect(before(), 'セッションを問い直していない').toBeGreaterThan(first))
  })

  it.each([['一覧', listRead], ['選んだ文書', documentRead]] as const)('%s が開く理由を求める 403：理由の窓を出し、選んだ理由で読み直す。セッションは問い直さない', async (_n, match) => {
    const c = open([], clerk, morning)
    const first = sessionAsked(c)
    c.answer(match, () => problem(403, 'access-reason-required'))
    await openBilling()
    const asked = sessionAsked(c)
    expect(asked).toBeGreaterThanOrEqual(first)
    fireEvent.click(await waitFor(() => { expect(documentsItem()).not.toBeNull(); return documentsItem()! }))
    await giveReason()
    await waitFor(() => expect(c.of(match).at(-1)!.params.get('accessReason')).toBe(REASON))
    await waitFor(() => expect(detailText()).toContain('療養計画書A'))
    expect(sessionAsked(c)).toBe(asked)
  })

  it('失効（401）：ログイン画面に移り、文書の中身・題・患者の氏名が残らない', async () => {
    const c = open([], clerk, morning)
    await openSelected(c, '療養計画書A')
    c.expired = true
    fireEvent.click(near('10:20 時点の内容', '読み直す')!)
    await waitPage('セッションが終了しました。もう一度ログインしてください。')
    for (const t of ['療養計画書A', '目標の文', '架空春子']) expect(page()).not.toContain(t)
  })

  it('HZ-006・HZ-007 患者を替えて DO を開くと、読み終わるまで前の患者の一覧も中身も出ない', async () => {
    const c = open([], clerk, (x) => { morning(x); x.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2' }), { title: '療養計画書Z' }) })
    await openSelected(c, '療養計画書A')
    await openBilling(haruko2)
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付1）'))
    const held = c.hold((k) => k.path === '/api/patients/p-2/documents')
    await enterDocuments()
    await waitFor(() => expect(held.arrived()).toBe(true))
    for (const t of ['療養計画書A', '紹介状B', '目標の文〔doc-1〕']) expect(page(), t).not.toContain(t)
    await held.release()
    await waitFor(() => expect(listText()).toContain('療養計画書Z'))
    expect(page()).not.toContain('療養計画書A')
  })

  it('選んだ文書の読みが失敗した：前に選んだ文書の中身を残さず、印刷も交付も押せない', async () => {
    const c = open([], clerk, morning)
    await openSelected(c, '療養計画書A')
    await waitFor(() => expect(detailText()).toContain('目標の文〔doc-1〕'))
    c.answer(documentRead, () => json({ status: 500 }, 500))
    await select('紹介状C').catch(() => undefined)
    await pause()
    expect(detailText()).not.toContain('目標の文〔doc-1〕')
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
  })
})
