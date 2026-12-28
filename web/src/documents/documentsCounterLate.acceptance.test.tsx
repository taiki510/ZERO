// 文書の一覧 DO と窓（#550 の E2b）で、遅れて届いた応答を別の患者・別の文書・閉じた窓・消えた画面に当てないことと、書き込みが 403 を受けたときの受入テスト。実装より先に qa が書いた。
// 仕様：docs/specs/documents.md 20.13（遅れて届いた応答）・20.17（DOC-V13 のうち、一覧・文書・印刷・交付・訂正の開始・取消・破棄・知らせの確かめ）。書く画面の分は documentsLate.acceptance.test.tsx（E2a）。書き込みの 403 は 20.13 と ui-guidelines.md の UI-6-6。架空の患者・職員・値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  acknowledgePost, button, cancelPost, checks, choose, clerk, correctionPost, detailText, discardPost, doctor, documentRead, documentsLabel, fixedPlan, HANDED, HANDOVER, handoverPost, handoverWin, haruko, haruko2, itemText, json, know, lastSent, listRead, open, openBilling, openDocuments,
  openHandover, openPrint, openSelected, openWin, page, papersOnPage, pause, plan, press, pressable, PRINT, printed, printPost, printWin, problem, reasonDialog, record, runHandover, runPrint, select, sessionAsked, shut, squeeze, afterPrint, sourceOf, tap, type, waitPage, win, withValues, writing, other,
} from './documentsCounterKit.test'
import type { Call, Counter, Held } from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 30_000 })

const A = '療養計画書A'
const B = '紹介状B'
const Z = '療養計画書Z'
/** 同じ患者の文書 A・B と、同じ読みの別の患者の文書 Z。どれも未交付。 */
const world = (c: Counter, first = withValues('doc-1')) => {
  c.put(first, { title: A, prints: first.status === 'finalized' ? [{}] : [] })
  c.put(fixedPlan('doc-2'), { title: B })
  c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2' }), { title: Z })
}
const inDialog = (name: RegExp, label: RegExp) => within(win(name)!).getAllByRole('button').filter((b) => label.test(squeeze(b.textContent)) && !/^(やめる|閉じる)$/.test(squeeze(b.textContent))).at(-1)!
type Act = { name: string; match: (c: Call) => boolean; windowed: boolean; prepare?: (c: Counter) => void; draft?: boolean; enter: () => Promise<unknown>; run: () => HTMLElement | null }
const noticeChecks = () => checks(screen.getByRole('region', { name: '選んだ文書' }))
/** 書き込み。どれも、文書 A を選んだ所から始める。enter は実行のボタンを押せるまで、run は実行のボタン。 */
const acts: readonly Act[] = [
  { name: '印刷', match: printPost, windowed: true, enter: openPrint, run: runPrint },
  { name: '交付の記録', match: handoverPost, windowed: true, enter: async () => choose(await openHandover(), '窓口で手渡し'), run: runHandover },
  { name: '訂正の開始', match: correctionPost, windowed: true, enter: () => openWin('訂正を始める', () => win(/訂正/)), run: () => inDialog(/訂正/, /訂正を始める/) },
  { name: '取消', match: cancelPost, windowed: true, enter: async () => type(within(await openWin('取消にする', () => win(/取消/))).getByRole('textbox'), '架空の理由'), run: () => inDialog(/取消/, /取消|取り消す/) },
  { name: '破棄', match: discardPost, windowed: true, draft: true, enter: async () => type(within(await openWin('下書きを破棄する', () => win(/破棄/))).getByRole('textbox'), '架空の理由'), run: () => inDialog(/破棄/, /破棄/) },
  {
    name: '知らせの確かめ', match: acknowledgePost, windowed: false, prepare: (c) => { sourceOf(c, 'a-nov').blocked = 'rj-1' },
    enter: async () => { await waitFor(() => expect(noticeChecks()).toHaveLength(1)); fireEvent.click(noticeChecks()[0]!) }, run: () => button('このまま渡してよいと記録する'),
  },
]
/** 文書 A を選び、その操作の実行のボタンを押せる所まで。 */
const ready = async (a: Act): Promise<Counter> => {
  const c = open([], doctor, (x) => { world(x, a.draft === true ? plan('doc-1', { author: other }) : undefined); a.prepare?.(x) })
  await openSelected(c, A)
  await a.enter()
  return c
}
/** 実行のボタンを押し、応答を止めた要求が送られるまで。 */
const begin = async (a: Act): Promise<{ c: Counter; held: Held }> => {
  const c = await ready(a)
  const held = c.hold(a.match)
  fireEvent.click(a.run()!)
  await waitFor(() => expect(held.arrived(), `${a.name}を送っていない`).toBe(true))
  return { c, held }
}
/** 開いている窓を閉じる（送信中も閉じられる。20.13 の6）。 */
const closeAny = async () => { const d = screen.queryAllByRole('dialog').at(-1); if (d !== undefined) await shut(d) }
const answers = [['成功', (h: Held) => h.release()], ['失敗（409）', (h: Held) => h.answer(problem(409, 'document-source-changed'))], ['応答がない', (h: Held) => h.lose()]] as const
const cases = acts.flatMap((a) => answers.map(([n, end]) => [a.name, n, a, end] as const))
const DONE = /記録しました|確定しました|取り消しました|取消にしました|破棄しました|印刷の画面に送りました/

describe('HZ-006・HZ-007 DOC-V13(a) 前の患者の応答が、同じ読みの別の患者の一覧を開いた後に届く', () => {
  it.each(cases)('%s（%s）：窓も印刷の画面も開かず、画面が移らず、今の患者の一覧・中身・件数が変わらない。捨てたことを、前の患者の氏名なしで知らせる', async (_a, _n, a, end) => {
    const { c, held } = await begin(a)
    await closeAny()
    await openSelected(c, Z, haruko2)
    const [list, detail, label, focus] = [itemText(Z), detailText(), documentsLabel(), document.activeElement]
    const sent = c.writes().length
    await end(held)
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writing()).toBe(false)
    expect([itemText(Z), detailText(), documentsLabel()]).toEqual([list, detail, label])
    expect([papersOnPage(), printed]).toEqual([[], []])
    expect(document.activeElement).toBe(focus)
    expect(c.writes()).toHaveLength(sent)
    await waitPage(`別の患者を開いたため、前の患者の文書の操作（${a.name}）の結果を画面に出しませんでした。前の患者の「文書」を開いて確かめてください。`)
    if (a.match === handoverPost) expect(page()).toContain('確かめるまで、紙を渡さないでください。')
    expect(page()).not.toMatch(DONE)
    for (const former of ['架空春子', A, B]) expect(page(), former).not.toContain(former)
  })
})

describe('HZ-007 DOC-V13(b) 前の文書の応答が、同じ患者の別の文書を選んだ後に届く', () => {
  it.each(cases)('%s（%s）：今の文書に当てず、どの文書の何の結果かを書いて知らせる', async (_a, _n, a, end) => {
    const { held } = await begin(a)
    await closeAny()
    await select(B)
    await waitFor(() => expect(detailText()).toContain('目標の文〔doc-2〕'))
    await end(held)
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writing()).toBe(false)
    expect(detailText()).toContain('目標の文〔doc-2〕')
    expect(detailText()).not.toContain('目標の文〔doc-1〕')
    expect([papersOnPage(), printed]).toEqual([[], []])
    await waitPage(`${A}（2026/12/12 の受付）の${a.name}の結果を、画面に出しませんでした。文書を開いて確かめてください。`)
    expect(page()).not.toMatch(DONE)
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(true)
  })
})

describe('HZ-006 DOC-V13(c) 画面が消えた後（ロック）に届いた応答', () => {
  it.each(cases)('%s（%s）：紙も知らせも出さず、続きの要求を1つも送らない', async (_a, _n, a, end) => {
    const { c, held } = await begin(a)
    await closeAny()
    press('ロック')
    await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
    await pause()
    const sent = c.calls.filter((k) => !k.path.startsWith('/api/auth/')).length
    await end(held)
    await pause(100)
    expect(c.calls.filter((k) => !k.path.startsWith('/api/auth/'))).toHaveLength(sent)
    expect([papersOnPage(), printed]).toEqual([[], []])
    for (const t of ['架空春子', A, '目標の文', '画面に出しませんでした']) expect(page(), t).not.toContain(t)
  })
})

describe('HZ-007 DOC-V13(d) 窓を閉じた後に、同じ文書のまま応答が届く', () => {
  it.each(cases.filter(([, , a]) => a.windowed))('%s（%s）：窓を開き直さず、紙も出さず、完了とも書かない。一覧を読み直して知らせる', async (_a, _n, a, end) => {
    const { c, held } = await begin(a)
    await closeAny()
    expect(screen.queryByRole('dialog')).toBeNull()
    const reads = c.of(listRead).length
    await end(held)
    await pause()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writing()).toBe(false)
    expect([papersOnPage(), printed]).toEqual([[], []])
    expect(page()).not.toMatch(DONE)
    await waitPage('画面に出しませんでした')
    await waitFor(() => expect(c.of(listRead).length, '一覧を読み直していない').toBeGreaterThan(reads))
  })
})

describe('HZ-006・UI-6-6 書き込みが 403 を受けたら、セッションを問い直し、患者の情報を残さない', () => {
  it.each(acts.map((a) => [a.name, a] as const))('%s：別のタブでロックした後に実行すると、ロック画面に替わり、氏名・文書の中身・刷る紙が残らず、完了と書かない', async (_n, a) => {
    const c = await ready(a)
    const [prints, handovers, versions] = [c.fact(c.find('doc-1')).prints.length, c.fact(c.find('doc-1')).handovers.length, c.fact(c.find('doc-1')).versions.length]
    const asked = sessionAsked(c)
    c.locked = true
    await tap(a.run(), a.name)
    await waitFor(() => expect(c.of(a.match), `${a.name}を送っていない`).toHaveLength(1))
    await waitFor(() => expect(sessionAsked(c), 'セッションを問い直していない').toBeGreaterThan(asked))
    await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' }), 'ロック画面に替わらない').toBeNull())
    await pause(100)
    expect(screen.getAllByRole('dialog').map((d) => squeeze(d.querySelector('h1, h2')?.textContent)), 'ロック画面のほかに窓が残っている').toEqual(['画面ロック'])
    for (const t of ['架空春子', 'カクウハルコ', '0000101', A, B, '目標の文', '架空の今回の目標', '架空の理由']) expect(page(), t).not.toContain(t)
    expect([papersOnPage(), printed]).toEqual([[], []])
    expect(page()).not.toMatch(DONE)
    expect(c.of(a.match)).toHaveLength(1)
    expect(c.fact(c.find('doc-1'))).toMatchObject({ cancelled: null, acknowledged: [] })
    expect([c.fact(c.find('doc-1')).prints.length, c.fact(c.find('doc-1')).handovers.length, c.fact(c.find('doc-1')).versions.length]).toEqual([prints, handovers, versions])
  })

  it('印刷が開く理由を求める 403：権限の断りではないので、理由を選ばずに閉じても、セッションを問い直さず、紙も出さない', async () => {
    const print = acts.find((a) => a.match === printPost)!
    const c = await ready(print)
    const asked = sessionAsked(c)
    c.answer(printPost, () => problem(403, 'access-reason-required'))
    await tap(print.run())
    await waitFor(() => expect(reasonDialog(), '開く理由の窓が出ない').not.toBeNull())
    await pause()
    expect(sessionAsked(c)).toBe(asked)
    await shut(reasonDialog())
    await pause()
    expect(sessionAsked(c)).toBe(asked)
    expect(screen.queryByRole('navigation', { name: '業務の行き先' })).not.toBeNull()
    expect([papersOnPage(), printed]).toEqual([[], []])
  })
})

describe('HZ-006・HZ-007 DOC-V13 遅れて届いた読み', () => {
  it.each([['成功', false], ['失敗', true]] as const)('一覧の読み（%s）が、別の患者の一覧を開いた後に届く：今の患者の一覧に当てず、知らせも出さない', async (_n, fails) => {
    const c = open([], clerk, world)
    await openBilling()
    const held = c.hold(listRead)
    await openDocuments()
    await waitFor(() => expect(held.arrived()).toBe(true))
    await openSelected(c, Z, haruko2)
    await (fails ? held.answer(json({ status: 500 }, 500)) : held.release())
    await pause()
    expect(itemText(Z)).toContain(Z)
    expect(documentsLabel()).toBe('文書（未交付1）')
    for (const t of [A, B, '読み込めませんでした']) expect(page(), t).not.toContain(t)
  })

  it('文書の読みが、別の文書を選んだ後に届く：右の面に前の文書を出さず、印刷するのも今の文書', async () => {
    const c = open([], clerk, world)
    know(c)
    await openDocuments()
    const held = c.hold((k) => documentRead(k) && k.path.endsWith('/doc-1'))
    await waitFor(() => expect(page()).toContain(A))
    fireEvent.click(within(screen.getByRole('region', { name: 'この患者の文書' })).getAllByText(new RegExp(A))[0]!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await select(B)
    await held.release()
    await waitFor(() => expect(detailText()).toContain('目標の文〔doc-2〕'))
    expect(detailText()).not.toContain('目標の文〔doc-1〕')
    await openPrint()
    await tap(runPrint())
    await waitFor(() => expect(printed.map((p) => p.papers)).toEqual([['doc-2-v1#1']]))
  })

  it('印刷の窓を開くための読み直しが、別の患者を開いた後に届く：窓を開かない', async () => {
    const c = open([], clerk, world)
    await openSelected(c, A)
    const held = c.hold(documentRead)
    fireEvent.click(button(PRINT)!)
    await waitFor(() => expect(held.arrived()).toBe(true))
    await openSelected(c, Z, haruko2)
    await held.release()
    await pause()
    expect(printWin()).toBeNull()
    expect(page()).not.toContain('目標の文〔doc-1〕')
  })

  it('窓を開くための読み直しに、別の患者・別の文書の応答が返る：窓に出さず、刷らせない（20.13 の4）', async () => {
    const c = open([], clerk, world)
    await openSelected(c, A)
    c.answer(documentRead, () => json(c.document(c.find('doc-9'))))
    fireEvent.click(button(PRINT)!)
    await pause(100)
    expect(page()).not.toContain('目標の文〔doc-9〕')
    expect(pressable(printWin() === null ? null : runPrint())).toBe(false)
  })

  it('件数の読みが、別の患者を開いた後に届く：今の患者の件数に当てない', async () => {
    const c = open([], clerk, (x) => { world(x) })
    const held = c.hold((k) => k.path === '/api/patients/p-1/document-counts')
    await openBilling()
    await waitFor(() => expect(held.arrived()).toBe(true))
    await openBilling(haruko2)
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付1）'))
    await held.release()
    await pause()
    expect(documentsLabel()).toBe('文書（未交付1）')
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

/** 乱数の並びの前に、必ず通す並び。どの種でも、断られる・遅れて届く場面が1回は起きるようにする（乱数だけだと、種によっては1回も起きない）。 */
const SCRIPT = ['print', 'elsewhere', 'print', 'elsewhere', 'switch', 'switch', 'lateHandover', 'switch', 'release', 'switch', 'select', 'handover'] as const

describe('HZ-006・HZ-007・HZ-589・HZ-592 主な防御を、順番を変えても成り立つかで確かめる（design-and-verification.md 3.5。種を固定）', () => {
  it.each([5502, 55021, 550212])('種 %i：患者を替える・文書を選ぶ・刷る・渡す・閉じる・ほかの職員の操作・遅れた応答を、どの順に並べても、紙と交付は開いている患者の選んだ文書のもので、渡せない版は渡らない', { timeout: 120_000 }, async (seed) => {
    const pick = random(seed)
    const c = open([], clerk, world)
    const steps: string[] = []
    const done = { switch: 0, select: 0, print: 0, handover: 0, refused: 0, late: 0, elsewhere: 0 }
    let who = haruko
    let doc = A
    const idOf = (t: string) => ({ [A]: 'doc-1', [B]: 'doc-2', [Z]: 'doc-9' })[t]!
    const pending: Held[] = []
    let prints = 0
    const mine = () => c.find(idOf(doc))
    const toggle = () => {
      const s = sourceOf(c, 'a-nov')
      s.state = s.state === 'current' ? 'unlinked' : 'current'
      done.elsewhere += 1
    }
    /**
     * 帯のボタンを押して窓を開く。窓を開くときの読み直しで渡せなくなったと分かれば、窓は開かないか、開いても実行できない（20.6・20.8）。
     * そのときは null を返す。渡せるままなら、必ず開く。
     */
    const enter = async (name: string, find: () => HTMLElement | null, run: () => HTMLElement | null): Promise<HTMLElement | null> => {
      if (c.block(mine()) === null) return openWin(name, find)
      fireEvent.click(button(name)!)
      await pause(100)
      expect(pressable(find() === null ? null : run()), `渡せないのに実行できる（${steps.join(' ')}）`).toBe(false)
      if (find() !== null) await closeAny()
      done.refused += 1
      return null
    }
    const steady = () => {
      const others = c.docs.filter((d) => d.patient !== who).map((d) => `目標の文〔${d.documentId}〕`)
      for (const t of others) expect(page(), `別の患者の中身（${steps.join(' ')}）`).not.toContain(t)
      expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(who.patientNumber)
      expect(printed.length, `頼んでいない紙（${steps.join(' ')}）`).toBe(prints)
      // どの交付も、記録した時点で渡せた版だけ（台帳が断る）。画面が送った患者・受付は、文書のもの
      for (const k of c.of(handoverPost)) {
        const d = c.docs.find((x) => k.path.includes(`/${x.documentId}/`))!
        expect([k.body.patientId, k.body.encounterId, k.body.handoverEncounterId]).toEqual([d.patient.patientId, d.encounterId, d.encounterId])
      }
    }
    await openSelected(c, doc, who)
    try {
      for (let i = 0; i < SCRIPT.length + 40; i++) {
        const fixed = i < SCRIPT.length
        const ready = () => pressable(button(PRINT))
        const op = SCRIPT[i] ?? ['switch', 'select', 'print', 'print', 'handover', 'handover', 'lateHandover', 'elsewhere', 'release'][pick(9)]!
        steps.push(op)
        await pause()
        if (fixed && ['print', 'handover', 'lateHandover'].includes(op)) await waitFor(() => expect(ready(), '渡せるはずの文書の帯のボタンを押せない').toBe(true))
        if (op === 'switch') {
          who = who === haruko ? haruko2 : haruko
          doc = who === haruko ? A : Z
          await openSelected(c, doc, who)
          done.switch += 1
        } else if (op === 'select' && who === haruko) {
          doc = doc === A ? B : A
          await select(doc)
          done.select += 1
        } else if (op === 'print' && ready()) {
          if ((await enter(PRINT, printWin, runPrint)) === null) {
            steady()
            continue
          }
          if (!fixed && pick(4) === 0) toggle() // 窓を開いた後に、差し込んだ値の元が変わる・戻る
          const stopped = c.block(mine()) !== null
          await tap(runPrint())
          if (stopped) {
            expect(papersOnPage()).toEqual([])
            done.refused += 1
          } else {
            prints += 1
            await waitFor(() => expect(printed).toHaveLength(prints))
            expect(printed.at(-1)!.papers).toEqual([`${idOf(doc)}-v${c.latest(mine())}#${c.fact(mine()).prints.length}`])
            await afterPrint()
            done.print += 1
          }
          await closeAny()
        } else if ((op === 'handover' || op === 'lateHandover') && ready()) {
          const d = await enter(HANDOVER, handoverWin, runHandover)
          if (d === null) {
            steady()
            continue
          }
          for (const x of checks(d)) if (!x.checked) fireEvent.click(x)
          const before = c.fact(mine()).handovers.length
          if (op === 'lateHandover') {
            const held = c.hold(handoverPost)
            choose(d, '郵送')
            fireEvent.click(runHandover()!)
            await waitFor(() => expect(held.arrived()).toBe(true))
            pending.push(held)
            await closeAny()
          } else {
            if (!fixed && pick(4) === 0) toggle()
            const stopped = c.block(mine()) !== null
            await record()
            expect(c.fact(mine()).handovers.length).toBe(before + (stopped ? 0 : 1))
            if (stopped) {
              // 前の交付の知らせ（交付を記録しました）が一覧に残っていることがあるので、窓の中だけを見る
              expect(squeeze(handoverWin()?.textContent)).toContain('渡さないでください')
              expect(squeeze(handoverWin()?.textContent)).not.toContain(HANDED)
              await closeAny()
              done.refused += 1
            } else {
              await waitPage(HANDED)
              done.handover += 1
            }
          }
          expect(lastSent(c, handoverPost)).toMatchObject({ patientId: who.patientId, versionId: `${idOf(doc)}-v${c.latest(mine())}` })
        } else if (op === 'elsewhere') {
          // ほかの職員の操作：差し込んだ値の元が変わる・戻る（画面には知らせない）
          toggle()
        } else if (op === 'release' && pending.length > 0) {
          await pending.splice(pick(pending.length), 1)[0]!.release()
          expect(handoverWin()).toBeNull()
          done.late += 1
        }
        steady()
      }
    } catch (e) {
      throw new Error(`種 ${seed}：${steps.join(' ')}`, { cause: e })
    }
    for (const [name, n] of Object.entries(done)) expect(n, `${name} が1回も通っていない（${steps.join(' ')}）`).toBeGreaterThan(0)
  })
})
