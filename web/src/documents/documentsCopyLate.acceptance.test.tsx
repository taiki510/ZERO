// 文書の写しの窓（#550 の残り）の受入テスト：遅れて届いた応答を別の患者・別の文書・閉じた窓・消えた画面に当てないこと、刷った紙の中身を残さないこと、書き込みの 403、種を固定した順番の試験。実装より先に qa が書いた。
// 仕様：docs/specs/documents.md 20.8（印刷用の中身）・20.13（遅れて届いた応答）・20.17（DOC-V13・V14 の写しの窓の分）、ui-guidelines.md の UI-6-6、#550 の【画面の設計】写しの窓の追補（4・5）と【相談への答え】architect（版の読みの形）。架空の患者・職員・値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  afterPrint, button, checkOf, checks, chosen, close, COPY, copyPost, copyText, copyWin, detailText, documentsLabel, focusText, fixedPlan, handoverWin, haruko, haruko2, itemText, json, listRead, LITERAL, MARKED, mixed, oldButton, openBilling, openCopy, openCopyDesk, openOldCopy, openSelected, page, paperSeen, papersOnPage, pause, physician, pick,
  press, pressable, printed, problem, PURPOSES, purposes, readyCopy, runCopy, select, sendCopy, sentRows, sessionAsked, shut, sourceOf, squeeze, UNREAD, versionRead, waitPage,
} from './documentsCopyKit.test'
import type { CopyDesk, Held } from './documentsCopyKit.test'

vi.setConfig({ testTimeout: 30_000 })

const A = '療養計画書A'
const B = '紹介状B'
const Z = '療養計画書Z'
/** 同じ患者の文書 A（別の患者の値2件）・B と、同じ読みの別の患者の文書 Z（Z にも別の患者の値が1件）。 */
const world = (c: CopyDesk) => {
  mixed(c, 'doc-1', A)
  c.put(fixedPlan('doc-2'), { title: B })
  c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2', cells: { goal: { text: '目標の文〔doc-9〕' }, hba1c: { value: '9.9', source: 'a-other' } } }), { title: Z })
  sourceOf(c, 'a-other').state = 'unlinked'
}
const start = async () => {
  const c = openCopyDesk(physician, world)
  await openSelected(c, A)
  return c
}
/** 文書 A の写しを頼み、応答を止めた所まで。 */
const begin = async (): Promise<{ c: CopyDesk; held: Held }> => {
  const c = await start()
  await readyCopy()
  const held = c.hold(copyPost)
  fireEvent.click(runCopy()!)
  await waitFor(() => expect(held.arrived(), '写しの印刷を送っていない').toBe(true))
  return { c, held }
}
const answers = [['成功', (h: Held) => h.release()], ['失敗（409）', (h: Held) => h.answer(problem(409, 'copy-unlinked-unacknowledged'))], ['応答がない', (h: Held) => h.lose()]] as const
const DONE = /印刷しました|印刷を記録し|印刷の画面(に送り|を開き)ました/
/** 同じ患者のままのときの知らせ（追補の4）。「印刷」だけだと、渡すための印刷と読まれる。 */
const lateText = (title: string, version: number) => squeeze(`${title}（2026/12/12 の受付）の第${version}版の写しの印刷の結果を、画面に出しませんでした。文書を開いて確かめてください。写しの紙は出ていません。`)
const nothingOut = () => { expect(printed).toEqual([]); expect(papersOnPage()).toEqual([]) }
const business = (c: CopyDesk) => c.calls.filter((k) => !k.path.startsWith('/api/auth/')).length

describe('HZ-006・HZ-007 DOC-V13（写しの窓の分）遅れて届いた印刷の応答', () => {
  it.each(answers)('(a) 同じ読みの別の患者の一覧を開いた後（%s）：紙も窓も出さず、今の患者の画面を変えない。捨てたことを、前の患者の氏名なしで知らせる', async (_n, end) => {
    const { c, held } = await begin()
    await shut(copyWin())
    await openSelected(c, Z, haruko2)
    const [list, detail, label, focus, sent] = [itemText(Z), detailText(), documentsLabel(), document.activeElement, c.writes().length]
    await end(held)
    await pause()
    nothingOut()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect([itemText(Z), detailText(), documentsLabel()]).toEqual([list, detail, label])
    expect(document.activeElement).toBe(focus)
    expect(c.writes()).toHaveLength(sent)
    await waitFor(() => expect(page()).toContain('別の患者を開いたため、前の患者の文書の操作（写しの印刷）の結果を画面に出しませんでした。前の患者の「文書」を開いて確かめてください。写しの紙は出ていません。'))
    expect(page()).not.toMatch(DONE)
    for (const former of ['架空春子', A, B]) expect(page(), former).not.toContain(former)
  })

  it.each(answers)('(b) 同じ患者の別の文書を選んだ後（%s）：今の文書に当てず、どの文書の結果かを書いて知らせる', async (_n, end) => {
    const { held } = await begin()
    await shut(copyWin())
    await select(B)
    await waitFor(() => expect(detailText()).toContain('目標の文〔doc-2〕'))
    await end(held)
    await pause()
    nothingOut()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(detailText()).toContain('目標の文〔doc-2〕')
    expect(detailText()).not.toContain('目標の文〔doc-1〕')
    await waitFor(() => expect(page()).toContain(lateText(A, 1)))
    expect(page()).not.toMatch(DONE)
  })

  it('(b) 前の版（第1版）の写しなら、今の版でなく「第1版の写しの印刷」と名指す', async () => {
    const c = openCopyDesk(physician, (x) => { world(x); x.corrected('doc-1') })
    await openSelected(c, A)
    await openOldCopy(1)
    pick('その他')
    for (const x of checks(copyWin())) fireEvent.click(x)
    const held = c.hold(copyPost)
    fireEvent.click(runCopy()!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await shut(copyWin())
    await select(B)
    await held.release()
    await waitFor(() => expect(page()).toContain(lateText(A, 1)))
    nothingOut()
  })

  it.each(answers)('(c) ロックして画面が消えた後（%s）：紙も知らせも出さず、続きの要求を1つも送らない', async (_n, end) => {
    const { c, held } = await begin()
    await shut(copyWin())
    press('ロック')
    await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
    await pause()
    const sent = business(c)
    await end(held)
    await pause(100)
    expect(business(c)).toBe(sent)
    nothingOut()
    for (const t of ['架空春子', A, '目標の文', '画面に出しませんでした']) expect(page(), t).not.toContain(t)
  })

  it.each(answers)('(d) 窓を閉じた後、同じ文書のまま（%s）：窓を開き直さず、紙も完了も出さず、一覧を読み直して知らせる', async (_n, end) => {
    const { c, held } = await begin()
    await shut(copyWin())
    const reads = c.of(listRead).length
    await end(held)
    await pause()
    nothingOut()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(page()).not.toMatch(DONE)
    await waitFor(() => expect(page()).toContain(lateText(A, 1)))
    await waitFor(() => expect(c.of(listRead).length, '一覧を読み直していない').toBeGreaterThan(reads))
  })

  it.each(answers)('(e) 同じ文書の写しの窓を開き直した後（%s）：前の窓の紙を置かず、新しい窓の目的・チェック・知らせを変えない', async (_n, end) => {
    const { c, held } = await begin()
    await shut(copyWin())
    await openCopy()
    pick('その他')
    fireEvent.click(checkOf('HbA1c'))
    const [text, sent] = [copyText(), c.of(copyPost).length]
    await end(held)
    await pause()
    nothingOut()
    expect(copyText()).toBe(text)
    expect(chosen(copyWin()).map((r) => squeeze(r.closest('label')?.textContent ?? r.getAttribute('aria-label')))).toEqual(['その他'])
    expect([checkOf('HbA1c').checked, checkOf('LDL').checked, pressable(runCopy())]).toEqual([true, false, false])
    expect(c.of(copyPost)).toHaveLength(sent)
  })
})

/** 写しの窓を開く2つの入口（追補の1）。前の版は、第2版のある文書 A の第1版。 */
const entries = [
  ['今の版の写し', () => undefined, () => button(COPY)],
  ['前の版（第1版）の写し', (c: CopyDesk) => c.corrected('doc-1'), () => oldButton(1)],
] as const
type Entry = (typeof entries)[number]
/** 文書 A の写しの窓を頼み、窓を開くための版の読みを止めた所まで。読む間に窓の枠だけを先に出す作りなら、閉じて離れる。 */
const asking = async ([, prepare, entry]: Entry): Promise<{ c: CopyDesk; held: Held }> => {
  const c = openCopyDesk(physician, (x) => { world(x); prepare(x) })
  await openSelected(c, A)
  await waitFor(() => expect(pressable(entry()), '写しの入口を押せない').toBe(true))
  const held = c.hold(versionRead)
  fireEvent.click(entry()!)
  await waitFor(() => expect(held.arrived(), '窓を開くために版を読んでいない').toBe(true))
  if (copyWin() !== null) await shut(copyWin())
  return { c, held }
}
const readEnds = [['成功', (h: Held) => h.release()], ['失敗（500）', (h: Held) => h.answer(json({ status: 500 }, 500))], ['応答がない', (h: Held) => h.lose()]] as const
const lateReads = entries.flatMap((entry) => readEnds.map(([name, end]) => [entry[0], name, entry, end] as const))
const selectB = async () => {
  await select(B)
  await waitFor(() => expect(detailText()).toContain('目標の文〔doc-2〕'))
}
/** 読み直しを待つ間に窓を閉じて行く先。mine は、行った先の文書（同じ文書の窓を開き直すなら null）。 */
const moves: readonly (readonly [string, string | null, (c: CopyDesk) => Promise<void>])[] = [
  ['別の患者を開いた', 'doc-9', (c) => openSelected(c, Z, haruko2)],
  ['同じ患者の別の文書を選んだ', 'doc-2', selectB],
  ['同じ文書の窓を開き直した', null, async () => { await openCopy(); pick('その他') }],
]
/** 行った先に、文書 A の中身も知らせも出ていない。同じ患者の一覧の行には A の印が残ってよいので、LDL は右の面だけで見る。 */
const nothingOfA = (mine: string, notice: string) => {
  expect(copyWin()).toBeNull()
  expect(detailText()).toContain(`目標の文〔${mine}〕`)
  expect(detailText()).not.toContain('LDL')
  for (const t of ['目標の文〔doc-1〕', squeeze(notice)]) expect(page(), t).not.toContain(t)
}

describe('HZ-006・HZ-007 DOC-V13（写しの窓の分）窓を開くための読み', () => {
  it('別の患者を開いた後に届く：前の患者の窓を開かない', async () => {
    const c = await start()
    const held = c.hold(versionRead)
    fireEvent.click(button(COPY)!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await openSelected(c, Z, haruko2)
    await held.release()
    await pause()
    expect(copyWin()).toBeNull()
    for (const t of ['目標の文〔doc-1〕', 'LDL']) expect(page(), t).not.toContain(t)
  })

  it.each(lateReads)('(b) %sの窓を開くための読みを待つ間に、同じ患者の別の文書を選んだ後（%s）：前の文書の窓を開かず、右の面は選んだ文書のまま。読めなかった知らせも、選んだ文書のものとして出さない', async (_v, _n, entry, end) => {
    const { c, held } = await asking(entry)
    await selectB()
    const [detail, focus] = [detailText(), document.activeElement]
    await end(held)
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    nothingOfA('doc-2', UNREAD)
    expect(detailText()).toBe(detail)
    expect(document.activeElement).toBe(focus)
    nothingOut()
    expect(c.of(copyPost)).toEqual([])
    // この後に開く写しの窓は、選んだ文書のもの
    await openCopy()
    expect(paperSeen()).toContain('目標の文〔doc-2〕')
    expect(copyText()).not.toContain('目標の文〔doc-1〕')
  })

  it.each(lateReads)('(b) %sの窓を開くための読みを待つ間に、同じ患者の別の文書の写しの窓を開いた後（%s）：開いている窓の文書・目的を変えず、刷ると窓の文書の写しが出る', async (_v, _n, entry, end) => {
    const { c, held } = await asking(entry)
    await selectB()
    await openCopy()
    pick('その他')
    const text = copyText()
    expect(paperSeen()).toContain('目標の文〔doc-2〕')
    await end(held)
    await pause()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    expect(copyText()).toBe(text)
    expect(purposes()).toEqual(['その他'])
    await sendCopy()
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-2-v1#1']]))
    expect(c.of(copyPost).map((k) => [k.path, k.body.versionId])).toEqual([['/api/documents/doc-2/prints', 'doc-2-v1']])
  })

  it.each(lateReads)('(c) %sの窓を開くための読みを待つ間に、ロックして画面が消えた後（%s）：窓・氏名・文書の中身・知らせを出さず、続きの要求を1つも送らない', async (_v, _n, entry, end) => {
    const { c, held } = await asking(entry)
    press('ロック')
    await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
    await pause()
    const sent = business(c)
    await end(held)
    await pause(100)
    expect(business(c)).toBe(sent)
    expect(copyWin()).toBeNull()
    for (const t of ['架空春子', 'カクウハルコ', '0000101', A, '目標の文', 'LDL', UNREAD]) expect(page(), t).not.toContain(t)
    nothingOut()
  })

  it.each(moves)('409 の後の読み直しが、窓を閉じて%s後に届く：前の窓の中身を今の画面に当てない', async (_n, mine, go) => {
    const c = await start()
    await readyCopy()
    sourceOf(c, 'a-cre').state = 'unlinked'
    const held = c.hold(versionRead)
    fireEvent.click(runCopy()!)
    await waitFor(() => expect(held.arrived(), '409 の後に読み直していない').toBe(true))
    await shut(copyWin())
    await go(c)
    const before = [copyText(), checks(copyWin()).length, chosen(copyWin() ?? document.body).length, detailText()]
    const focus = document.activeElement
    await held.release()
    await pause()
    expect([copyText(), checks(copyWin()).length, chosen(copyWin() ?? document.body).length, detailText()]).toEqual(before)
    expect(document.activeElement).toBe(focus)
    if (mine !== null) nothingOfA(mine, '刷る内容が変わりました')
    nothingOut()
    expect(c.of(copyPost)).toHaveLength(1)
  })

  it.each(moves)('窓で見ていない印の紙が返った後の読み直しが、窓を閉じて%s後に届く：前の窓の中身も「印が変わった」の知らせも、今の画面に当てない', async (_n, mine, go) => {
    const c = await start()
    await readyCopy()
    sourceOf(c, 'a-cre').state = 'withdrawn'
    const held = c.hold(versionRead)
    fireEvent.click(runCopy()!)
    await waitFor(() => expect(held.arrived(), '紙の印が変わった後に読み直していない').toBe(true))
    nothingOut()
    await shut(copyWin())
    await go(c)
    const before = [copyText(), checks(copyWin()).length, documentsLabel(), detailText()]
    const focus = document.activeElement
    await held.release()
    await pause()
    expect([copyText(), checks(copyWin()).length, documentsLabel(), detailText()]).toEqual(before)
    expect(document.activeElement).toBe(focus)
    if (mine !== null) nothingOfA(mine, MARKED)
    else expect(purposes()).toEqual(['その他'])
    nothingOut()
    expect(c.of(copyPost)).toHaveLength(1)
  })

  it('前の版の窓の読みが、閉じて今の版の窓を開いた後に届く：今の版の窓を、前の版の中身に替えない', async () => {
    const c = openCopyDesk(physician, (x) => { world(x); x.corrected('doc-1') })
    await openSelected(c, A)
    await openOldCopy(1)
    pick('その他')
    for (const x of checks(copyWin())) fireEvent.click(x)
    sourceOf(c, 'a-cre').state = 'withdrawn'
    const held = c.hold(versionRead)
    fireEvent.click(runCopy()!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await shut(copyWin())
    await openCopy()
    const before = copyText()
    expect(paperSeen()).toContain('写し最新')
    await held.release()
    await pause()
    expect(copyText()).toBe(before)
    nothingOut()
  })

  it.each([['別の患者', 'doc-9'], ['同じ患者の別の文書', 'doc-2']] as const)('%sの文書の版の読みの応答（copyPaper つき）が返る：「この版を読み込めませんでした。」とし、窓に出さず、刷らせない', async (_n, id) => {
    const c = await start()
    c.answer(versionRead, () => json(c.versionBody(c.find(id))))
    fireEvent.click(button(COPY)!)
    await waitPage(UNREAD)
    expect(page()).not.toContain(`目標の文〔${id}〕`)
    if (copyWin() !== null) {
      if (within(copyWin()!).queryAllByRole('radio').length > 0) pick('開示の求め')
      for (const x of checks(copyWin())) fireEvent.click(x)
    }
    expect(pressable(runCopy())).toBe(false)
    expect(c.of(copyPost)).toEqual([])
  })

  it('読めなかった：一覧にある前の内容で窓を開いて刷らせない', async () => {
    const c = await start()
    c.answer(versionRead, () => json({ status: 500 }, 500), true)
    fireEvent.click(button(COPY)!)
    await waitPage(UNREAD)
    expect(pressable(runCopy())).toBe(false)
    expect(c.of(versionRead).length).toBeGreaterThan(0)
    expect(c.of(copyPost)).toEqual([])
  })
})

describe('HZ-006 DOC-V14（写しの窓の分。印刷の表示・用紙は通し試験）刷った紙の中身を残さない', () => {
  const leave: readonly (readonly [string, (c: CopyDesk) => Promise<void> | void])[] = [
    ['手でロックした', () => press('ロック')],
    ['ログアウトした', async () => { press('ログアウト'); await pause(); const sure = screen.queryAllByRole('dialog').at(-1); if (sure !== undefined) fireEvent.click(within(sure).getAllByRole('button', { name: /ログアウト/ }).at(-1)!) }],
    ['別の患者を開いた', () => openBilling(haruko2)],
    ['同じ患者の別の画面へ移った', () => { fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '会計連携' })) }],
  ]
  it.each(leave)('印刷の応答の直後に%s：印刷用の要素から中身が消える', async (_n, go) => {
    const c = await start()
    await readyCopy()
    await sendCopy()
    await waitFor(() => expect(papersOnPage()).toEqual(['doc-1-v1#1']))
    await go(c)
    await waitFor(() => expect(papersOnPage()).toEqual([]))
    for (const t of [LITERAL, '※別の患者の値だった']) expect(page(), t).not.toContain(squeeze(t))
  })
})

describe('HZ-006・UI-6-6 写しの印刷が 403 を受けた', () => {
  it('別のタブでロックした後に刷る：セッションを問い直してロック画面に替わり、窓・氏名・値・紙が残らず、刷ったとも書かない', async () => {
    const c = await start()
    await readyCopy()
    const asked = sessionAsked(c)
    c.locked = true
    await sendCopy()
    await waitFor(() => expect(c.of(copyPost)).toHaveLength(1))
    await waitFor(() => expect(sessionAsked(c), 'セッションを問い直していない').toBeGreaterThan(asked))
    await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' }), 'ロック画面に替わらない').toBeNull())
    await pause(100)
    expect(copyWin()).toBeNull()
    for (const t of ['架空春子', 'カクウハルコ', '0000101', A, B, '目標の文', 'LDL', '7.4%']) expect(page(), t).not.toContain(t)
    nothingOut()
    expect(page()).not.toMatch(DONE)
    expect([c.of(copyPost).length, c.copies]).toEqual([1, []])
  })
})

/** 線形合同法の乱数（種を固定して、落ちた並びを再現できるようにする）。 */
const random = (seed: number) => {
  let x = seed >>> 0
  return (n: number) => {
    x = (Math.imul(x, 1664525) + 1013904223) >>> 0
    return Math.floor((x / 2 ** 32) * n)
  }
}
/** 乱数の並びの前に、必ず通す並び（どの種でも、刷る・断られる・遅れて届くが1回は起きるようにする）。 */
const SCRIPT = ['print', 'changed', 'marks', 'switch', 'print', 'switch', 'late', 'switch', 'release', 'switch', 'select', 'print', 'half'] as const
const OPS = ['switch', 'select', 'print', 'print', 'half', 'changed', 'marks', 'late', 'release', 'elsewhere'] as const

describe('HZ-006・HZ-007・HZ-589 主な防御を、順番を変えても成り立つかで確かめる（design-and-verification.md 3.5。種を固定）', () => {
  it.each([5503, 55031, 550313])('種 %i：患者を替える・文書を選ぶ・目的とチェックを付け外しする・刷る・ほかの職員の操作・遅れた応答を、どの順に並べても、出る写しは開いている患者の選んだ文書のもので、今の別の患者の値を全部確かめ、紙の印を全部窓で見せたものだけ', { timeout: 120_000 }, async (seed) => {
    const choose = random(seed)
    const c = openCopyDesk(physician, world)
    const steps: string[] = []
    const done = { switch: 0, select: 0, print: 0, half: 0, changed: 0, marks: 0, late: 0, release: 0, elsewhere: 0 }
    const pending: Held[] = []
    const NAMES: Record<string, string> = { 'a-nov': 'HbA1c', 'a-ldl': 'LDL', 'a-cre': 'クレアチニン', 'a-other': 'HbA1c' }
    const idOf = { [A]: 'doc-1', [B]: 'doc-2', [Z]: 'doc-9' } as Record<string, string>
    let who = haruko
    let doc = A
    let prints = 0
    /** 今、選んだ文書に載っている別の患者の値（台帳から）。 */
    const strangers = () => (doc === A ? ['a-nov', 'a-ldl', 'a-cre'] : doc === Z ? ['a-other'] : []).filter((s) => sourceOf(c, s).state === 'unlinked')
    /** ほかの職員の操作：クレアチニンか LDL の結び付けが取り消される・戻る。 */
    const toggle = () => {
      const s = sourceOf(c, choose(2) === 0 ? 'a-cre' : 'a-ldl')
      s.state = s.state === 'current' ? 'unlinked' : 'current'
      done.elsewhere += 1
    }
    const steady = () => {
      expect(printed.length, '頼んでいない紙').toBe(prints)
      expect(papersOnPage()).toEqual([])
      expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(who.patientNumber)
      for (const d of c.docs.filter((x) => x.patient !== who)) expect(page(), '別の患者の中身').not.toContain(`目標の文〔${d.documentId}〕`)
      for (const k of c.of(copyPost)) {
        const d = c.docs.find((x) => k.path.includes(`/${x.documentId}/`))!
        expect(k.body).toMatchObject({ patientId: d.patient.patientId, encounterId: d.encounterId, versionId: `${d.documentId}-v1` })
      }
    }
    /** 窓を開き、目的とチェックを乱数の順に付ける。途中のどこでも、押せるのは全部そろったときだけ。 */
    const fill = async (whole: boolean) => {
      await openCopy()
      const rows = strangers()
      expect(checks(copyWin())).toHaveLength(rows.length)
      const todo = ['purpose', ...rows].sort(() => choose(3) - 1)
      const given = whole ? todo : todo.slice(0, choose(todo.length))
      for (const [i, step] of given.entries()) {
        if (step === 'purpose') pick(PURPOSES[choose(3)]![1])
        else fireEvent.click(checkOf(NAMES[step]!))
        expect(pressable(runCopy()), 'そろっていないのに押せる（か、そろったのに押せない）').toBe(i + 1 === todo.length)
      }
      return rows
    }
    await openSelected(c, doc, who)
    try {
      for (let i = 0; i < SCRIPT.length + 36; i++) {
        const op: string = SCRIPT[i] ?? OPS[choose(OPS.length)]!
        steps.push(op)
        if (op === 'switch') {
          who = who === haruko ? haruko2 : haruko
          doc = who === haruko ? A : Z
          await openSelected(c, doc, who)
          done.switch += 1
        } else if (op === 'select' && who === haruko) {
          doc = doc === A ? B : A
          await select(doc)
          done.select += 1
        } else if (op === 'print') {
          const rows = await fill(true)
          const seen = paperSeen()
          await sendCopy()
          prints += 1
          await waitFor(() => expect(printed).toHaveLength(prints))
          const n = c.copies.filter((x) => x.documentId === idOf[doc]).length
          expect(printed.at(-1)!.papers).toEqual([`${idOf[doc]}-v1#${n}`])
          expect(sentRows(c.of(copyPost).at(-1)!)).toEqual(rows.map((r) => `row-${r}`).sort())
          for (const l of c.copyPaper(c.find(idOf[doc]!), 1, null).pages.flatMap((x) => x.lines).filter((x) => x.isState)) expect(seen, '窓で見せていない印の紙が出た').toContain(l.text)
          await afterPrint()
          await waitFor(() => expect(copyWin()).toBeNull())
          expect(handoverWin()).toBeNull()
          done.print += 1
        } else if (op === 'half') {
          await fill(false)
          const sent = c.of(copyPost).length
          fireEvent.click(runCopy()!)
          await pause()
          expect(c.of(copyPost), 'そろっていないのに送った').toHaveLength(sent)
          await shut(copyWin())
          done.half += 1
        } else if (op === 'changed' && doc === A) {
          await fill(true)
          const kept = c.copies.length
          toggle()
          await sendCopy()
          await waitFor(() => expect(copyText()).toContain('刷る内容が変わりました'))
          await waitFor(() => expect(checks(copyWin()).map((x) => x.checked)).toEqual(strangers().map(() => false)))
          expect(c.copies).toHaveLength(kept)
          await shut(copyWin())
          done.changed += 1
        } else if (op === 'marks' && doc === A) {
          // 窓を開いた後に、体重の出所の「※」が付く・消える。記録は残るが、紙は出ない
          await fill(true)
          const kept = c.copies.length
          const weight = sourceOf(c, 'w-today')
          weight.state = weight.state === 'superseded' ? 'current' : 'superseded'
          await sendCopy()
          await waitFor(() => expect(focusText()).toContain(squeeze(MARKED)))
          await waitFor(() => expect(checks(copyWin()).map((x) => x.checked)).toEqual(strangers().map(() => false)))
          expect(purposes()).toHaveLength(1)
          expect(c.copies).toHaveLength(kept + 1)
          await shut(copyWin())
          done.marks += 1
        } else if (op === 'late') {
          await fill(true)
          const held = c.hold(copyPost)
          fireEvent.click(runCopy()!)
          await waitFor(() => expect(held.arrived()).toBe(true))
          pending.push(held)
          await shut(copyWin())
          done.late += 1
        } else if (op === 'release' && pending.length > 0) {
          await pending.splice(choose(pending.length), 1)[0]!.release()
          expect(copyWin()).toBeNull()
          done.release += 1
        } else if (op === 'elsewhere') toggle()
        await pause()
        steady()
      }
    } catch (e) {
      throw new Error(`種 ${seed}：${steps.join(' ')}`, { cause: e })
    } finally {
      close()
    }
    for (const [name, n] of Object.entries(done)) expect(n, `${name} が1回も通っていない（${steps.join(' ')}）`).toBeGreaterThan(0)
  })
})
