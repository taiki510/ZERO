// #1598（リスクA。REQ-326、HZ-110・HZ-006）の受入テスト（実装前。テスト担当）：診察の記録の下書きの保存が、別の画面の保存と重なったとき、触っていない欄の別の画面の文を消さない。
// 設計：docs/specs/visit-flow.md 14.6.1 の確かめの表（CF-V1・V2・V5〜V9・V10 の一部・V13・V15〜V17）。離れる・ロックは draftMergeLeave・draftMergeLock、栄養指導は nutritionRecords/draftMerge、画面に見えるかは e2e/draft-merge。
// 「別の画面」は同じ医師が別のタブ・端末で開いた同じ下書き（10:35 に保存）。送った本文と、偽のサーバーに残った下書きを、欄ごとに照らす。
// 実装の前なので落ちる。実装の PR で、ここを通す。推測した名前は draftMergeKit.test.tsx の C1〜C5 に置いた。
import { act, fireEvent, screen, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  autosave, before, blank, button, cannotPress, choice, choices, correction, dialogs, discardNow, draftOf, eraseKept, expectNotice, field, finalizeInDialog, FIRST, four, fromMine, fromOther, has, insertTemplate, isPut, isRead,
  keptLead, keptTexts, labels, leaveSave, markedFields, MergeDesk, notBody, noticeTexts, noticeWith, openExam, pass, pick, press, pressSave, problem, quoted, quotedIn, reasonField, resume, resumeName, SECOND, settle, sides, squeeze,
  TEMPLATE_TEXT, text, toFinalize, undoName, write, writeClock, type Draft, type Name, type Soap,
} from './draftMergeKit.test'

const took = (what: string, clock = '10:35') => `別の画面であなたが ${clock} に保存した内容を取り込みました：${what}。`
const stays = (what: string) => `この画面で書いた ${what}は残っています。`
const checkReason = '訂正の理由が、直したところの全部に合っているか、確かめてください。'
const A = labels.assessment
const P = labels.plan
const S = labels.subjective

/** 訂正の下書きにした場面。 */
const withCorrection = () => {
  const desk = new MergeDesk()
  desk.drafts['e-1'] = correction()
  return desk
}
/** A を両方で変え、S は別の画面だけ、P はこの画面だけで変えて、自動の保存が重なったところ。 */
async function bothChanged(desk = new MergeDesk(), mine = 'この画面の評価', other = '別の画面の評価') {
  await openExam(desk)
  desk.otherSaves({ subjective: '別の画面の訴え', assessment: other })
  write({ assessment: mine, plan: 'この画面の計画' })
  await autosave()
  expect(choices()).toEqual([A])
  return desk
}
/** A だけを両方で変えて、選ぶところ。 */
async function collide(desk: MergeDesk, mine: string, other: string, savedAt = FIRST) {
  desk.otherSaves({ assessment: other }, savedAt)
  write({ assessment: mine })
  await autosave()
}

describe('CF-V1（画面の試験の分。サーバーを通した確かめは e2e/draft-merge）：触っていない欄の、別の画面で書いた文が、この画面の保存で戻らず消えない', () => {
  type Row = { name: string; other: Partial<Soap> & Partial<Pick<Draft, 'clinicalAt' | 'reason'>>; mine: Name; corrects?: boolean }
  const rows: Row[] = [
    { name: S, other: { subjective: '別の画面の訴え' }, mine: 'plan' },
    { name: labels.objective, other: { objective: '別の画面の所見' }, mine: 'plan' },
    { name: A, other: { assessment: '別の画面の評価' }, mine: 'plan' },
    { name: P, other: { plan: '別の画面の計画' }, mine: 'assessment' },
    { name: '診療の日時', other: { clinicalAt: '2026-12-12T01:10:00.000Z' }, mine: 'plan' },
    { name: '訂正の理由', other: { reason: '別の画面の理由' }, mine: 'plan', corrects: true },
  ]
  const ways: [string, () => Promise<void>][] = [['自動の保存', autosave], ['［下書きを保存する］', pressSave], ['離れる前の保存', leaveSave]]
  it.each(rows.flatMap((row) => ways.map(([way, go]) => ({ ...row, way, go }))))('別の画面で「$name」を変えた・$way', async ({ name, other, mine, corrects = false, way, go }) => {
    const desk = corrects ? withCorrection() : new MergeDesk()
    await openExam(desk)
    desk.otherSaves(other)
    const revision = desk.draft.revision
    write({ [mine]: 'この画面で書いた文' })
    await go()

    const { clinicalAt, reason, ...soap } = other
    const merged = { ...before, ...soap, [mine]: 'この画面で書いた文' }
    // 保存し直しは1回だけで、読み直した版に当てて、替えた内容を送る
    expect(desk.puts()).toHaveLength(2)
    expect(desk.puts()[1]).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionNumber: corrects ? 2 : 1, attemptNumber: 1, expectedRevision: revision, ...merged })
    expect(desk.draft.soap).toEqual(merged)
    expect(desk.draft.clinicalAt).toBe(new Date(clinicalAt ?? draftOf().clinicalAt).toISOString())
    expect(desk.draft.reason).toBe(reason ?? (corrects ? '前の理由' : ''))
    expect(four()).toEqual(merged)
    if (clinicalAt !== undefined) expect(has('診療の日時：2026年12月12日 10:10') || has('10:10'), '画面の診療の日時').toBe(true)
    if (reason !== undefined) expect(reasonField().value).toBe(reason)
    expect(choices()).toEqual([])
    expect(keptTexts()).toEqual([])

    // 何が替わり、何が残ったかが分かる。保存し直しでは消えない
    const words = `${took(name)}${stays(labels[mine])}${reason === undefined ? '' : checkReason}`
    const shown = () => {
      expectNotice(words)
      expect(text().split(squeeze('別の画面の内容（10:35）')).length - 1, '替わった欄の印の数').toBe(1)
      expect(markedFields()).toEqual(clinicalAt === undefined ? [name] : [])
    }
    shown()
    if (way !== '［下書きを保存する］') return
    // 知らせの後に、続きを書いて改めて押して保存できたら、知らせと印は消える
    write({ [mine]: 'この画面で書いた文の続き' })
    shown()
    await pressSave()
    expect(desk.draft.soap).toEqual({ ...merged, [mine]: 'この画面で書いた文の続き' })
    expect(noticeWith('取り込みました')).toEqual([])
    expect(has('別の画面の内容（10:35）')).toBe(false)
  })

  it('打ってから元に戻した欄は、触っていないと数える。替わった欄を書き始めると、その欄の印だけが消える', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ subjective: '別の画面の訴え', assessment: '別の画面の評価' })
    write({ assessment: '打ちかけ', plan: 'この画面の計画' })
    write({ assessment: before.assessment })
    await autosave()
    expect(desk.draft.soap).toEqual({ subjective: '別の画面の訴え', objective: before.objective, assessment: '別の画面の評価', plan: 'この画面の計画' })
    expectNotice(took('S（患者の訴え）、A（評価）') + stays(P))
    expect(markedFields()).toEqual([S, A])
    write({ assessment: '別の画面の評価に書き足す' })
    expect(markedFields()).toEqual([S])
  })

  it('この画面で空にした欄は、触った欄として残す（空のまま保存し、前の文を戻さない）', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: '' })
    await autosave()
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価', plan: '' })
  })

  it('最初の保存の 409 open-draft-exists（別の画面で先に書き始めていた）でも、別の画面の文と、この画面の文の両方が残る', async () => {
    const desk = new MergeDesk()
    desk.drafts['e-1'] = null
    await openExam(desk)
    desk.drafts['e-1'] = draftOf({ revision: 2, soap: { ...blank, subjective: '別の画面の訴え' }, savedAt: FIRST })
    write({ plan: 'この画面の計画' })
    await autosave()
    expect(desk.draft.soap).toEqual({ ...blank, subjective: '別の画面の訴え', plan: 'この画面の計画' })
    expect(four()).toEqual(desk.draft.soap)
    expectNotice(took(S) + stays(P))
  })
})

describe('CF-V2：両方で変わった欄だけを選ばせ、選ばなかった文を残す', () => {
  const ask = '両方で変わった欄は、残す文を選んでください。選ばなかった文は、この画面に残ります（画面をロックすると消えます）。'

  it.each(['other', 'mine'] as const)('A だけが並び、選ぶまで進めない。%s を選ぶと、選んだ文・別の画面だけの S・この画面だけの P がすぐ保存され、選ばなかった文が読める', async (side) => {
    const desk = await bothChanged()
    expect(desk.puts()).toHaveLength(1)
    expectNotice(`この下書きは、別の画面であなたが 10:35 に保存しています。この画面の入力は、まだ保存されていません。${ask}S（患者の訴え）は、別の画面の内容を取り込みます。`)
    for (const part of ['両方で変わった', '別の画面の文（10:35）', 'この画面の文', '別の画面の評価', 'この画面の評価']) expect(text(choice(A))).toContain(squeeze(part))
    // 既定で選んでおかない。どの欄をどちらの文にするかが、ボタンの名前で分かる
    const both = sides(A)
    expect([both.other, both.mine].map((b) => [b.getAttribute('aria-label'), b.getAttribute('aria-pressed'), text(b)])).toEqual([
      ['A（評価）を、別の画面の文にする', 'false', 'この文にする'],
      ['A（評価）を、この画面の文にする', 'false', 'この文にする'],
    ])
    expect(has('選んでいない欄：A（評価）')).toBe(true)
    expect(cannotPress(button(resumeName))).toBe(true)
    // 選ぶ間は、ほかの保存・確定・破棄・テンプレートへ進めない
    for (const name of ['下書きを保存する', toFinalize, '下書きを破棄する', 'テンプレート', '直す']) expect(cannotPress(button(name)), `［${name}］`).toBe(true)
    expect(has('保存できませんでした（上の知らせを見てください）')).toBe(true)
    await pass(10_000)
    expect(desk.puts()).toHaveLength(1)

    await pick(A, side)
    expect(text(sides(A)[side])).toBe('選んだ文')
    expect(has('選んでいない欄')).toBe(false)
    await resume()
    const chosen = side === 'other' ? '別の画面の評価' : 'この画面の評価'
    const merged = { subjective: '別の画面の訴え', objective: before.objective, assessment: chosen, plan: 'この画面の計画' }
    expect(desk.puts()).toHaveLength(2)
    expect(desk.puts()[1]).toMatchObject({ expectedRevision: 4, ...merged })
    expect(desk.draft.soap).toEqual(merged)
    expect(four()).toEqual(merged)
    expect(document.activeElement).toBe(field('assessment'))
    // 選ばなかった文
    const [kept] = keptTexts()
    expect(keptTexts()).toHaveLength(1)
    expect(kept!.startsWith(keptLead(side === 'other' ? fromMine : fromOther()))).toBe(true)
    expect(kept).toContain(squeeze(`A（評価）：${side === 'other' ? 'この画面の評価' : '別の画面の評価'}`))
    expect(kept).not.toContain(squeeze(chosen))
    expect(kept).not.toContain('別の画面の訴え')
  })

  it('選ぶ欄が3つ・6つ：S・O・A・P・診療の日時・訂正の理由の順に並び、選んでいない欄が分かる。全部選ぶまで進めず、選んだとおりに保存する', async () => {
    const desk = withCorrection()
    await openExam(desk)
    desk.otherSaves({ subjective: '別S', objective: '別O', assessment: '別A', plan: '別P', clinicalAt: '2026-12-12T01:10:00.000Z', reason: '別の画面の理由' })
    await writeClock('10:20')
    fireEvent.change(reasonField(), { target: { value: 'この画面の理由' } })
    write({ subjective: '今S', objective: '今O', assessment: '今A', plan: '今P' })
    await autosave()
    const all = [S, labels.objective, A, P, '診療の日時', '訂正の理由']
    expect(choices()).toEqual(all)
    expect(has('選んでいない欄：6つ')).toBe(true)
    expect(noticeWith('この下書きは、別の画面であなたが 10:35 に保存しています。')[0]).toContain(squeeze(checkReason))
    for (const [label, name, other, mine] of [['診療の日時', '日時', '10:10', '10:20'], ['訂正の理由', '理由', '別の画面の理由', 'この画面の理由']] as const) {
      expect(text(choice(label))).toContain(squeeze(other))
      expect(text(choice(label))).toContain(squeeze(mine))
      expect(text(sides(label).other)).toBe(`この${name}にする`)
    }
    const want = ['other', 'mine', 'other', 'mine', 'mine', 'other'] as const
    for (const [i, label] of all.entries()) {
      expect(cannotPress(button(resumeName)), `${i} 欄を選んだところ`).toBe(true)
      await pick(label, want[i]!)
      if (i === 2) expect(has('選んでいない欄：P（計画）・診療の日時・訂正の理由') || has('選んでいない欄：P・診療の日時・訂正の理由') || has('選んでいない欄：P・日時・理由')).toBe(true)
    }
    await resume()
    expect(desk.draft).toMatchObject({ soap: { subjective: '別S', objective: '今O', assessment: '別A', plan: '今P' }, clinicalAt: '2026-12-12T01:20:00.000Z', reason: '別の画面の理由' })
    const all2 = keptTexts().join(' ')
    for (const part of ['今S', '別O', '今A', '別P', '10:10', 'この画面の理由']) expect(all2).toContain(squeeze(part))
  })

  it('続けて2回重なって2回とも選び、その後に下書きが別の画面で破棄されても、選ばなかった文は2件とも、新しいものを上にして残る', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, 'この画面の評価1', '別の画面の評価1')
    await pick(A, 'mine')
    await resume()
    await collide(desk, 'この画面の評価2', '別の画面の評価2', SECOND)
    expect(text(choice(A))).toContain('別の画面の文（10:38）')
    await pick(A, 'other')
    await resume()
    expect(desk.draft.soap.assessment).toBe('別の画面の評価2')
    const expectBoth = () => {
      const kept = keptTexts()
      expect(kept).toHaveLength(2)
      expect(kept[0]!.startsWith(keptLead(fromMine)) && kept[0]!.includes('この画面の評価2')).toBe(true)
      expect(kept[1]!.startsWith(keptLead(fromOther())) && kept[1]!.includes('別の画面の評価1')).toBe(true)
    }
    expectBoth()
    write({ plan: 'この画面の計画' })
    desk.otherDiscards()
    await autosave()
    expect(desk.discarded).toEqual(['r-1'])
    expectBoth()
  })

  it('［選んだ内容で書き続ける］の保存がまた重なったら、選んだ結果をこの画面の文として選び直す。前に選ばなかった文も残る', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, 'この画面の評価', '別の画面の評価1')
    await pick(A, 'mine')
    desk.otherSaves({ assessment: '別の画面の評価2' }, SECOND)
    await resume()
    expect(choices()).toEqual([A])
    expect(text(choice(A))).toContain('別の画面の評価2')
    expect(text(choice(A))).toContain('この画面の評価')
    expect(cannotPress(button(resumeName)), '前の選びを持ち越さない').toBe(true)
    expect(desk.draft.soap.assessment).toBe('別の画面の評価2')
    await pick(A, 'mine')
    await resume()
    expect(desk.draft.soap.assessment).toBe('この画面の評価')
    for (const part of ['別の画面の評価1', '別の画面の評価2']) expect(keptTexts().join(' ')).toContain(part)
  })

  it.each([
    ['意味が逆の文（「咳あり」と「咳ありません」）', '咳あり', '咳ありません'],
    ['一部の文だけが同じ', '食欲はある。咳あり。', '食欲はある。咳なし。'],
  ])('%s：選ばなかった文を残す', async (_, mine, other) => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, mine, other)
    expect(choices()).toEqual([A])
    await pick(A, 'other')
    await resume()
    expect(desk.draft.soap.assessment).toBe(other)
    expect(keptTexts()).toHaveLength(1)
    expect(keptTexts()[0]).toContain(squeeze(mine))
  })

  it('選ばなかった文のすべてが選んだほうにもあるときだけ、残さない（足しただけの文）', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, '前の評価。足した文。', '前の評価。')
    expect(text(choice(A))).toContain('（この文はありません）')
    await pick(A, 'mine')
    await resume()
    expect(desk.draft.soap.assessment).toBe('前の評価。足した文。')
    expect(keptTexts()).toEqual([])
  })

  it('この画面で消した欄と、別の画面で変えた欄：消したことが分かり、別の画面の文を選べる', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, '', '別の画面の評価')
    expect(text(choice(A))).toContain(squeeze('（この画面では、ここの文を消しています）'))
    await pick(A, 'other')
    await resume()
    expect(desk.draft.soap.assessment).toBe('別の画面の評価')
    expect(keptTexts(), '空の文は残さない').toEqual([])
  })

  it('改行・空行・行の前後の空白だけが違う欄は、選ばせずに、この画面の文を保存する。文の途中の空白の違いは選ばせる', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, '血糖は改善。\n体重は減った。', '血糖は改善。 \n\n　体重は減った。\n')
    expect(choices()).toEqual([])
    expect(desk.draft.soap.assessment).toBe('血糖は改善。\n体重は減った。')
    await collide(desk, '用量は 1 5 単位', '用量は 15 単位', SECOND)
    expect(choices()).toEqual([A])
  })
})

describe('CF-V5：結果の分からない保存の後、自分が送った文を選ばせず、消した文を戻さない', () => {
  /** A を書いた保存が、サーバーには入ったのに、答えが分からない。 */
  async function unclearSave(how: '5xx' | '応答なし') {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.unclear(isPut, how === '5xx' ? () => problem(500, 'internal-error') : undefined)
    write({ assessment: '1回目の評価' })
    await autosave()
    expect(desk.draft).toMatchObject({ revision: 4, soap: { ...before, assessment: '1回目の評価' } })
    expect(desk.puts()).toHaveLength(1)
    return desk
  }
  it.each((['5xx', '応答なし'] as const).flatMap((how) => [[how, '続きを書く', '1回目の評価の続き'], [how, '元の文に戻す', before.assessment]] as const))('%s → %s：選ばせず、画面の文が保存される', async (how, _, next) => {
    const desk = await unclearSave(how)
    write({ assessment: next })
    await autosave()
    expect(choices()).toEqual([])
    expect(field('assessment').value).toBe(next)
    expect(desk.draft.soap).toEqual({ ...before, assessment: next })
    expect(keptTexts()).toEqual([])
  })

  it('その後に別の画面が S を変えていた：自分の A は残し、S は取り込む', async () => {
    const desk = await unclearSave('5xx')
    desk.otherSaves({ subjective: '別の画面の訴え' })
    write({ assessment: before.assessment })
    await autosave()
    expect(choices()).toEqual([])
    expect(desk.draft.soap).toEqual({ ...before, subjective: '別の画面の訴え' })
  })

  it('その後に A も別の内容で保存されていた：別の画面のものと言い切らずに選ばせる', async () => {
    const desk = await unclearSave('5xx')
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ assessment: '1回目の評価の続き' })
    await autosave()
    expect(choices()).toEqual([A])
    expect(noticeWith('この下書きは、あなたが 10:35 に保存しています（結果を確かめられなかった、この画面の保存かもしれません）。')).toHaveLength(1)
    expect(text(choice(A))).toContain('保存されている文')
    expect(text(choice(A))).not.toContain('別の画面の文')
  })
})

describe('CF-V6（変換の途中は、jsdom の合図での確かめ。本物の変換は手で確かめる）：待つ間に書いた文が落ちない', () => {
  it.each([false, true])('読み直しの応答を待つ間に、同じ欄と別の欄に打つ（A が両方で変わっている：%s）', async (both) => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ subjective: '別の画面の訴え', ...(both ? { assessment: '別の画面の評価' } : {}) })
    write({ assessment: '打ちかけ' })
    const read = desk.stop(isRead)
    await autosave()
    expect(read.arrived()).toBe(true)
    write({ assessment: '待つ間に書いた評価', plan: '待つ間に書いた計画' })
    await read.release()
    if (both) {
      expect(text(choice(A))).toContain('待つ間に書いた評価')
      await pick(A, 'mine')
      await resume()
    } else await autosave()
    expect(desk.draft.soap).toEqual({ subjective: '別の画面の訴え', objective: before.objective, assessment: '待つ間に書いた評価', plan: '待つ間に書いた計画' })
  })

  it('変換の途中に読み直しが届いても、変換が終わるまで欄を替えず、終わった文で比べる', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ assessment: '打ちかけ' })
    const read = desk.stop(isRead)
    await autosave()
    const el = field('assessment')
    fireEvent.compositionStart(el)
    fireEvent.change(el, { target: { value: 'へんかん' } })
    await read.release()
    expect(choices(), '変換の途中').toEqual([])
    expect(field('assessment')).toBe(el)
    expect(el.value).toBe('へんかん')
    fireEvent.change(el, { target: { value: '変換した評価' } })
    fireEvent.compositionEnd(el, { data: '変換した評価' })
    await settle()
    expect(choices()).toEqual([A])
    expect(text(choice(A))).toContain('変換した評価')
  })
})

describe('CF-V7：取り込んだ内容を見ないまま、確定・破棄されない', () => {
  const notYet = 'まだ確定へ進んでいません。'
  const again = '内容を確かめて、もう一度［内容を確かめて確定する］を押してください。'
  const nothingSent = (desk: MergeDesk) => {
    expect(desk.finalized).toEqual([])
    expect(desk.discarded).toEqual([])
  }

  it.each([1, 2])('書いてから［内容を確かめて確定する］を押して重なった：窓を開かず、知らせる。150ms 後の続けての押し（detail %i）でも開かない。見てから押すと開く', async (detail) => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    await press(toFinalize)
    expect(dialogs()).toEqual([])
    expectNotice(`${notYet}${took(A)}${stays(P)}${again}`)
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価', plan: 'この画面の計画' })
    await act(async () => void fireEvent.click(button(toFinalize)!, { detail }))
    await settle()
    expect(dialogs(), '続けての押し').toEqual([])
    expect(desk.finalizes()).toEqual([])
    await pass(1500)
    await press(toFinalize)
    expect(dialogs()).toHaveLength(1)
    expect(text(dialogs()[0]!)).toContain('別の画面の評価')
    expect(text(dialogs()[0]!)).toContain('この画面の計画')
    await finalizeInDialog()
    expect(desk.finalized).toMatchObject([{ assessment: '別の画面の評価', plan: 'この画面の計画' }])
  })

  it('確定の窓を開いた後に、別の画面で保存された：［確定する］の答えで窓を閉じ、取り込んで知らせ、確定しない', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await press(toFinalize)
    desk.otherSaves({ assessment: '別の画面の評価' })
    await finalizeInDialog()
    nothingSent(desk)
    expect(dialogs()).toEqual([])
    expect(four()).toEqual({ ...before, assessment: '別の画面の評価' })
    expectNotice(`${notYet}${took(A)}${again}`)
    expect(desk.finalizes(), '自動で確定を送り直さない').toHaveLength(1)
  })

  it('同じ内容で保存されていた：替えた欄がなくても、確定へ進まずに知らせる', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await press(toFinalize)
    desk.otherSaves({})
    await finalizeInDialog()
    nothingSent(desk)
    expect(dialogs()).toEqual([])
    expectNotice(`${notYet}この下書きは、あなたが 10:35 に保存しています。${again}`)
  })

  it('両方で変わった欄があるまま［内容を確かめて確定する］：選ぶ表示になり、選んで書き続けても、確定へは進まない', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ assessment: 'この画面の評価' })
    await press(toFinalize)
    expect(choices()).toEqual([A])
    expect(noticeTexts('注意').some((t) => t.startsWith(squeeze(`${notYet}この下書きは、別の画面であなたが 10:35 に保存しています。`)))).toBe(true)
    await pick(A, 'other')
    await resume()
    expect(dialogs()).toEqual([])
    expect(desk.finalizes()).toEqual([])
  })

  it('［下書きを破棄する］で重なった：破棄せず、取り込んで知らせる', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    // 窓を開いた後、［破棄する］が届く前に、別の画面で保存される
    await press('下書きを破棄する')
    desk.otherSaves({ assessment: '別の画面の評価' })
    await press('やめる', screen.getByRole('dialog'))
    await discardNow()
    nothingSent(desk)
    expect(dialogs()).toEqual([])
    expect(four()).toEqual({ ...before, assessment: '別の画面の評価' })
    expectNotice(`何も破棄していません。${took(A)}内容を確かめて、もう一度［下書きを破棄する］を押してください。`)
  })

  // 保存の終わりを待っていた破棄が、保存し直しで新しくなった revision で送られると、サーバーは断らない。窓には欄の文が出ないので、見ていない A ごと消える
  it.each(['［破棄する］を押した後', '窓を開いた後・［破棄する］を押す前'])('保存の途中に破棄した。保存の 409 が返るのが%s：破棄せず、窓を閉じ、取り込んだ内容を知らせる。見てからもう一度押すと破棄できる', async (when) => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    const save = desk.stop(isPut)
    await autosave()
    expect(save.arrived(), '場面：自動の保存の答えを待っている').toBe(true)
    await press('下書きを破棄する')
    const dialog = screen.getByRole('dialog', { name: '下書きを破棄する' })
    fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
    if (when === '［破棄する］を押した後') {
      await press('破棄する', dialog)
      expect(desk.discarded, '保存の答えを待つ間').toEqual([])
      await save.release()
    } else {
      await save.release()
      await press('破棄する', dialog)
    }

    nothingSent(desk)
    const merged = { ...before, assessment: '別の画面の評価', plan: 'この画面の計画' }
    expect(desk.draft.soap, '下書きに、両方の画面の文が残っている').toEqual(merged)
    expect(four()).toEqual(merged)
    expect(dialogs()).toEqual([])
    expectNotice(`何も破棄していません。${took(A)}${stays(P)}内容を確かめて、もう一度［下書きを破棄する］を押してください。`)
    await pass(5000)
    nothingSent(desk)

    await discardNow()
    expect(desk.discarded).toEqual(['r-1'])
  })
})

describe('CF-V8：引用が二重にならず、別の画面で足した・外した引用が元に戻らない', () => {
  const quoteBp = () => press('O欄に引用　血圧 138/82 mmHg')
  const withWeight = (over = {}) => {
    const desk = new MergeDesk()
    desk.drafts['e-1'] = draftOf({ quotations: [quoted('m-weight', over)] })
    return desk
  }

  it('別の画面で脈拍を足して体重を外し、この画面で血圧を足す：血圧と脈拍だけになり、違いを知らせる。続けて2回重なっても同じ', async () => {
    const desk = withWeight()
    await openExam(desk, { quotes: true })
    desk.otherSaves({ quotations: [quoted('m-pulse')] })
    await quoteBp()
    await autosave()
    expect(quotedIn(desk.draft)).toEqual(['m-high', 'm-low', 'm-pulse'])
    expect(noticeWith('O の引用（足した 脈拍 72 回/分、外した 体重 64.2 kg）')).toHaveLength(1)
    // 2回目：別の画面で脈拍を外し、この画面で血圧を外す
    desk.otherSaves({ quotations: desk.draft.quotations.filter((q) => q.sourceId !== 'm-pulse') }, SECOND)
    await press('外す　血圧 138/82 mmHg')
    await autosave()
    expect(quotedIn(desk.draft)).toEqual([])
    expect(button(/^外す　/)).toBeNull()
  })

  it('同じ血圧を両方の画面で足した：1件のまま（二重に送らない）', async () => {
    const desk = new MergeDesk()
    await openExam(desk, { quotes: true })
    desk.otherSaves({ quotations: [quoted('m-high'), quoted('m-low', { position: 2 })] })
    await quoteBp()
    await autosave()
    expect(quotedIn(desk.draft)).toEqual(['m-high', 'm-low'])
    for (const b of desk.puts()) expect(new Set((b.quotations as { sourceId: string }[] | undefined)?.map((q) => q.sourceId)).size).toBe((b.quotations as unknown[] | undefined)?.length ?? 0)
    expect(screen.getAllByRole('button', { name: /^外す　血圧/ })).toHaveLength(1)
  })

  it('この画面で外した体重が、別の画面で今の値に引用し直されている：新しい引用は残し、そのことを知らせる', async () => {
    const desk = withWeight({ sourceState: 'superseded', currentSourceId: 'm-weight-2' })
    await openExam(desk, { quotes: true })
    desk.otherSaves({ quotations: [quoted('m-weight-2')] })
    await press(/^外す　体重 64\.2 kg/)
    await autosave()
    expect(quotedIn(desk.draft)).toEqual(['m-weight-2'])
    expect(button(/^外す　体重 63\.8 kg/)).not.toBeNull()
    expect(noticeTexts().some((t) => /この画面で外した体重6[34]\.[28]kgは、別の画面で引用し直されているので、残っています。/.test(t)), noticeTexts().join(' / ')).toBe(true)
  })
})

describe('CF-V9（同じ画面の中の分。患者・受付を移る分は draftMergeLeave）：別の下書きに混ざらない', () => {
  it('読み直した下書きの試みが違う（別の画面で破棄して書き直していた）：取り込まず、新しい下書きへ送らず、入力を残す', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    write({ plan: 'この画面の計画' })
    const put = desk.stop(isPut)
    await autosave()
    const next = draftOf({ attemptNumber: 2, revision: 7, soap: { ...blank, subjective: '書き直した訴え' } })
    desk.drafts['e-1'] = next
    await put.release()
    await pass(5000)
    expect(desk.draft).toEqual(next)
    expect(desk.puts()).toHaveLength(1)
    expect(noticeWith('取り込みました')).toEqual([])
    expect(four()).toEqual(next.soap)
    expect(has('保存できなかった入力')).toBe(true)
    expect(has('この画面の計画')).toBe(true)
  })

  it('読み直しに失敗した：何も替えず、入力を残し、上書きもしない', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.otherSaves({ assessment: '別の画面の評価' })
    const saved = desk.draft
    write({ plan: 'この画面の計画' })
    desk.unclear(isRead, () => problem(500, 'internal-error'))
    await autosave()
    expect(has('この画面の計画') || field('plan').value === 'この画面の計画', '入力が読める').toBe(true)
    await pass(5000)
    expect(desk.draft).toEqual(saved)
    expect(desk.puts()).toHaveLength(1)
    expect(has('取り込みました')).toBe(false)
  })
})

describe('CF-V10（画面の試験の分。画面の大きさと Enter は通し試験）：操作の後のフォーカスと、続けての押し', () => {
  it.each(['応答の前', '画面に出た後'])('［選んだ内容で書き続ける］の続けての押し（%s、150ms 後、detail 1・2）が、同じ場所に戻る［テンプレート］に当たらない。1秒たてば開ける', async (when) => {
    const desk = await bothChanged()
    await pick(A, 'mine')
    const put = when === '応答の前' ? desk.stop(isPut) : null
    await resume()
    await pass(70)
    for (const detail of [1, 2]) {
      const b = button('テンプレート') ?? button(resumeName)
      if (b !== null) fireEvent.click(b, { detail })
      await settle()
      expect(dialogs(), `detail ${detail}`).toEqual([])
    }
    notBody()
    await put?.release()
    notBody()
    expect(desk.puts(), '書き続ける保存は1回').toHaveLength(2)
    await pass(1500)
    await press('テンプレート')
    expect(dialogs()).toHaveLength(1)
  })

  it('［選ばなかった文を消す］：確かめの窓で、消す文が読める。やめると残り、消すとその1件だけが消え、フォーカスは body に落ちない', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await collide(desk, 'この画面の評価1', '別の画面の評価1')
    await pick(A, 'mine')
    await resume()
    await collide(desk, 'この画面の評価2', '別の画面の評価2', SECOND)
    await pick(A, 'mine')
    await resume()
    fireEvent.click(screen.getAllByRole('button', { name: /^選ばなかった文を消す/ })[0]!)
    const dialog = await screen.findByRole('dialog', { name: '選ばなかった文を消す' })
    expect(text(dialog)).toContain('別の画面の評価2')
    await press('やめる', dialog)
    expect(keptTexts()).toHaveLength(2)
    await eraseKept(0)
    expect(keptTexts()).toHaveLength(1)
    expect(keptTexts()[0]).toContain('別の画面の評価1')
    notBody()
    await eraseKept(0)
    expect(keptTexts()).toEqual([])
    notBody()
  })
})

describe('CF-V13（診察の記録。栄養指導は nutritionRecords/draftMerge）：テンプレートを入れた後に取り込んでも、［入れる前に戻す］で別の画面の文が消えない', () => {
  const gone = () => {
    expect(button(undoName)).toBeNull()
    expect(text()).not.toMatch(/＋\d+行/)
  }
  const inserted = `${before.plan}\n${TEMPLATE_TEXT}`

  it('別の画面の A を取り込んだら、［入れる前に戻す］と「＋N行」が消え、次の保存でも A は別の画面の文のまま', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await insertTemplate()
    desk.otherSaves({ assessment: '別の画面の評価' })
    await autosave()
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価', plan: inserted })
    gone()
    write({ plan: `${inserted}\n続き` })
    await pressSave()
    expect(desk.sentSoap().at(-1)).toEqual({ ...before, assessment: '別の画面の評価', plan: `${inserted}\n続き` })
  })

  it('P も両方で変わっていて、選んで書き続けた後も、［入れる前に戻す］は出ない', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await insertTemplate()
    desk.otherSaves({ assessment: '別の画面の評価', plan: '別の画面の計画' })
    await autosave()
    expect(choices()).toEqual([P])
    gone()
    await pick(P, 'mine')
    await resume()
    gone()
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価', plan: inserted })
  })

  it('保存の答えを待つ間に［入れる前に戻す］を押した：P は前の文に戻り、A は別の画面の文になる', async () => {
    const desk = new MergeDesk()
    await openExam(desk)
    await insertTemplate()
    desk.otherSaves({ assessment: '別の画面の評価' })
    const put = desk.stop(isPut)
    await autosave()
    await press(undoName)
    expect(field('plan').value).toBe(before.plan)
    await put.release()
    await autosave()
    expect(choices()).toEqual([])
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価' })
    expect(four()).toEqual({ ...before, assessment: '別の画面の評価' })
    gone()
  })
})

describe('CF-V15（確定の窓。離れる・［状態を戻す］は draftMergeLeave、画面に見えるかは通し試験）', () => {
  it.each(['other', 'mine'] as const)('選ばなかった文が残っていると、確定の窓で分かる（%s を選んだ）。確定は止めない。消した後は出ない', async (side) => {
    const desk = await bothChanged()
    await pick(A, side)
    await resume()
    await pass(1500)
    const warning = squeeze(`選ばなかった文（${side === 'other' ? fromMine : fromOther()}）が残っています。写した文のほかは、この内容に入っていません。`)
    await press(toFinalize)
    expect(text(dialogs()[0]!)).toContain(warning)
    await press('やめる', dialogs()[0]!)
    await eraseKept()
    await press(toFinalize)
    expect(text(dialogs()[0]!)).not.toContain('選ばなかった文')
    await finalizeInDialog()
    expect(desk.finalized).toHaveLength(1)
  })
})

describe('CF-V16：保存し直しは1回だけで、2つの画面が互いの保存をきっかけに送り続けない', () => {
  it.each(['欄に打つ', '［下書きを保存する］'])('保存し直しもまた重なった：30秒待っても送らず、%sと送る', async (next) => {
    const desk = new MergeDesk()
    await openExam(desk)
    desk.onPut = (nth) => {
      if (nth <= 2) desk.otherSaves({ assessment: `別の画面の評価${nth}` }, nth === 1 ? FIRST : SECOND)
    }
    write({ plan: 'この画面の計画' })
    const reads = desk.reads().length
    await autosave()
    await pass(30_000)
    expect(desk.puts()).toHaveLength(2)
    expect(desk.reads().length - reads, '読み直しは2回').toBe(2)
    expect(four()).toEqual({ ...before, assessment: '別の画面の評価2', plan: 'この画面の計画' })
    expect(has('保存しました（'), '保存済みと見せない').toBe(false)
    if (next === '欄に打つ') {
      write({ plan: 'この画面の計画の続き' })
      await autosave()
    } else await pressSave()
    expect(desk.puts()).toHaveLength(3)
    expect(desk.draft.soap).toEqual({ ...before, assessment: '別の画面の評価2', plan: next === '欄に打つ' ? 'この画面の計画の続き' : 'この画面の計画' })
  })
})

describe('CF-V17：新しい記録の入力が、取消した記録の書き直しの下書きに混ざらない', () => {
  it('最初の保存が、別の画面で始めた書き直しの下書きに当たった：下書きへ送らず、開いて知らせ、入力は「保存できなかった入力」に残る', async () => {
    const desk = new MergeDesk()
    desk.drafts['e-1'] = null
    await openExam(desk)
    const rewrite = draftOf({ recordId: 'r-9', soap: { ...before, plan: '' }, rewriteOf: { recordId: 'r-0', voidedAt: FIRST }, savedAt: FIRST })
    desk.drafts['e-1'] = rewrite
    write({ plan: 'この画面の計画' })
    await autosave()
    await pass(10_000)
    expect(desk.puts()).toEqual([])
    expect(desk.draft).toEqual(rewrite)
    expect(four()).toEqual(rewrite.soap)
    expectNotice('この受付には、別の画面で始めた、取消した記録の書き直しの下書きがあります。その下書きを開きました。この画面の入力は、入れていません。')
    const kept = button('保存できなかった入力を消す')?.closest('.notice, [data-kind]')
    expect(text(kept!)).toContain(squeeze('P（計画）：この画面の計画'))
  })
})

describe('順番を変えても成り立つ：この画面で書いた文も、別の画面で保存した文も、知らないうちに消えない（種を固定した乱数）', () => {
  const ops = ['書く', '書く', '別の画面が保存する', '別の画面が保存する', '自動の保存を待つ', '［下書きを保存する］'] as const
  /**
   * 乱数だけの並びでは、同じ欄が両方で変わらない種がある（20270101 がそう）。どの種でも、途中（12手の後）に、選ぶ場面と取り込みだけの場面を必ず1回ずつ入れる。
   * 前の入力を先に保存し終える（残っていると、途中で自動の保存が走り、重ならないことがある）。
   */
  const fixed = [
    ['自動の保存を待つ', 'assessment'],
    ['別の画面が保存する', 'assessment'],
    ['書く', 'assessment'],
    ['［下書きを保存する］', 'assessment'],
    ['別の画面が保存する', 'subjective'],
    ['書く', 'plan'],
    ['［下書きを保存する］', 'plan'],
  ] as const
  const fixedAt = 12
  it.each([1598, 20270101, 7])('種 %i：書いた文は、サーバーの下書き・この画面の欄・選ばなかった文のどれかに必ずある', async (seed) => {
    let state = seed
    const draw = (n: number) => {
      state = (state * 1103515245 + 12345) % 2147483648
      return Math.floor((state / 2147483648) * n)
    }
    const desk = new MergeDesk()
    await openExam(desk)
    const written: string[] = []
    const log: string[] = []
    const done = { 取り込み: 0, 選び: 0 }
    let picksBefore = 0
    const add = (value: string) => {
      const part = `文${written.length + 1}番`
      written.push(part)
      return `${value}${value.endsWith('。') ? '' : '。'}${part}。`
    }
    const random = (i: number) => {
      // 最後は、書いて保存して終わる
      const op = i === 22 ? '書く' : i === 23 ? '［下書きを保存する］' : ops[draw(ops.length)]!
      return [op, (['subjective', 'assessment', 'plan'] as const)[draw(3)]!] as const
    }
    for (let i = 0; i < 24 + fixed.length; i++) {
      if (i === fixedAt + 1) picksBefore = done.選び
      const [op, name] = i < fixedAt ? random(i) : (fixed[i - fixedAt] ?? random(i - fixed.length))
      log.push(op.startsWith('書く') || op.startsWith('別の') ? `${op}（${labels[name]}）` : op)
      if (op === '書く') write({ [name]: add(field(name).value) })
      else if (op === '別の画面が保存する') desk.otherSaves({ [name]: add(desk.draft.soap[name]) })
      // 保存するものがない間は、ボタンは押せない
      else if (op === '自動の保存を待つ' || cannotPress(button('下書きを保存する'))) await autosave()
      else await pressSave()
      await settle()
      while (choices().length > 0) {
        for (const label of choices()) await pick(label, draw(2) === 0 ? 'other' : 'mine')
        log.push('選んで書き続ける')
        await resume()
        await pass(1100)
        done.選び += 1
      }
      if (i === fixedAt + 3) expect(done.選び, `同じ欄を両方で変えたら、選ぶ場面が起きる。種 ${seed}：${log.join(' → ')}`).toBeGreaterThan(picksBefore)
      if (noticeWith('取り込みました').length > 0) done.取り込み += 1
      const remains = [...Object.values(desk.draft.soap), ...Object.values(four()), ...keptTexts()].join(' ')
      expect(written.filter((part) => !remains.includes(part)), `種 ${seed}：${log.join(' → ')}`).toEqual([])
    }
    expect(desk.draft.soap, `種 ${seed}：${log.join(' → ')}`).toEqual(four())
    // 操作が空振りしていない
    expect(done.取り込み, '取り込みが起きた').toBeGreaterThan(0)
    expect(done.選び, '選ぶ場面が起きた').toBeGreaterThan(0)
  })
})
