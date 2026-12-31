// 文書の一覧の「直前の交付」と、版の行の「渡した記録」（#1550。docs/specs/documents.md 20.6・20.17 の DOC-V30・V31）。架空の患者・職員・値だけを使う。
import { screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  anyCounts, clerk, countsRead, doctor, documentsLabel, enterDocuments, fixedPlan, json, know, listPane, listRead, listText, nurse, OLD, open, openBilling, openDocuments, squeeze, waitPage,
} from './documentsCounterKit.test'
import type { Counter } from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })

const STAFF = [['医師', doctor], ['看護師', nurse], ['医事職員', clerk]] as const
const review = (over: Record<string, unknown> = {}) => ({ handedOverOn: '2026-08-27', months: 3, days: 15, highlight: false, highlightAfterMonths: null, settingUnreadable: false, ...over })
const LINE = '療養計画書の直前の交付2026/08/27（3か月と15日前）'
const NONE = '療養計画書の交付の記録なし'
const COUNTING = '文書ごとに最初に渡した日で数え、取消した文書は数えません。'
const AUG = '2026-08-27T02:30:00Z'

const show = async (session: (typeof STAFF)[number][1], prepare: (c: Counter) => void) => {
  const c = open([], session, prepare)
  know(c)
  await openDocuments()
  await waitFor(() => expect(listPane().querySelector('[data-document], p')).not.toBeNull())
  await waitFor(() => expect(listText()).not.toContain('読み込んでいます'))
  return c
}
/** 一覧の先頭の1行（直前の交付）の全体。 */
const firstLine = () => squeeze(listPane().querySelector('p')?.textContent)
/** その文書の、その版の行。 */
const versionLine = (documentId: string, n: number) => {
  const lines = [...listPane().querySelectorAll<HTMLElement>(`[data-document="${documentId}"] > span`)]
  const found = lines.find((l) => squeeze(l.textContent).startsWith(`確定第${n}版`))
  expect(found, `${documentId} の第${n}版の行がない`).toBeDefined()
  return squeeze(found!.textContent)
}

describe('REQ-333・HZ-595 DOC-V30 一覧の先頭の、療養計画書の直前の交付', () => {
  it.each(STAFF)('%s：交付があれば、最初の組の見出しより上に、日付と経過が出る。目立たせる指定がなければ注意の形にしない', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1')); x.review['p-1'] = review() })
    expect(firstLine()).toBe(LINE)
    expect(listPane().querySelector('p span')).toBeNull()
    const p = listPane().querySelector('p')!
    for (const h of listPane().querySelectorAll('h2')) expect(p.compareDocumentPosition(h) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it.each(STAFF)('%s：記録がなければ「交付の記録なし」。文書が1件もなくても出る', async (_n, session) => {
    await show(session, () => undefined)
    expect(listText()).toBe(`${NONE}この患者の文書はありません。`)
  })

  it.each(STAFF)('%s：設定の月数を過ぎたら、続く文だけを別の形（注意）にする', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1')); x.review['p-1'] = review({ highlight: true, highlightAfterMonths: 4 }) })
    const OVER = '設定の月数（4か月）を過ぎています'
    expect(firstLine()).toBe(`${LINE}${OVER}`)
    expect(squeeze(listPane().querySelector('p span')?.textContent)).toBe(OVER)
  })

  it.each(STAFF)('%s：設定を読めなければ、そう書く', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1')); x.review['p-1'] = review({ settingUnreadable: true }) })
    expect(firstLine()).toBe(`${LINE}見直しの月数の設定を読み込めませんでした。`)
  })

  it.each(STAFF)('%s：一覧が 503 なら「なし」と出さず、読めないと書く', async (_n, session) => {
    open([], session, (x) => { x.answer(listRead, () => json({ status: 503 }, 503), true) })
    await openDocuments()
    await waitPage('文書を読み込めませんでした。ないとは限りません。')
    expect(listText()).not.toContain('直前の交付')
    expect(listText()).not.toContain('交付の記録')
  })

  it.each(STAFF)('%s：一覧の応答に直前の交付の項目がなければ、「なし」と読まず、一覧を読めなかった扱いにする', async (_n, session) => {
    open([], session, (x) => {
      x.put(fixedPlan('doc-1'))
      x.answer(listRead, () => { const { carePlanReview: _, ...body } = x.list('p-1'); return json(body) }, true)
    })
    await openDocuments()
    await waitPage('文書を読み込めませんでした。ないとは限りません。')
    expect(listText()).not.toContain('交付の記録')
  })

  it.each(STAFF)('%s：読み込み中はこの行を出さない', async (_n, session) => {
    const c = open([], session, (x) => { x.put(fixedPlan('doc-1')) })
    await openBilling()
    const held = c.hold(listRead)
    await enterDocuments()
    await waitPage('文書を読み込んでいます…')
    expect(listText()).not.toContain('交付の記録')
    await held.release()
    await waitFor(() => expect(listText()).toContain(NONE))
  })

  it.each([['看護師', nurse], ['医事職員', clerk]] as const)('%s：件数の口の応答に carePlanReview がなくても、左の列の件数が出る', async (_n, session) => {
    const c = open([], session, (x) => { x.put(fixedPlan('doc-1')); x.answer((k) => anyCounts(k) && countsRead(k), () => json({ patientId: 'p-1', counts: x.counts('p-1') }), true) })
    await openBilling()
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付1）'))
    expect(c.of(countsRead).length).toBeGreaterThan(0)
  })

  describe.each(STAFF)('%s：行の交付日と食い違って見えるときの1文', (_n, session) => {
    const cases: readonly (readonly [string, boolean, (c: Counter) => void])[] = [
      ['訂正した版を後の日に渡した', true, (x) => {
        x.put(fixedPlan('doc-1', OLD), { handovers: [{ handedAt: AUG }] })
        x.corrected('doc-1')
        x.fact(x.find('doc-1')).handovers.push({ version: 2, handedAt: '2026-12-12T01:12:00Z', handedByName: '架空 看子', methodLabel: '郵送', handoverEncounterId: 'e-1' })
        x.review['p-1'] = review()
      }],
      ['後の日に渡した文書を取消した', true, (x) => {
        x.put(fixedPlan('doc-1', OLD), { handovers: [{ handedAt: AUG }] })
        x.put(fixedPlan('doc-2'), { handovers: [{}] })
        x.cancelledElsewhere('doc-2')
        x.review['p-1'] = review()
      }],
      ['渡した文書を取消して、記録がなくなった', true, (x) => {
        x.put(fixedPlan('doc-1'), { handovers: [{}] })
        x.cancelledElsewhere('doc-1')
      }],
      ['1回だけ渡した', false, (x) => {
        x.put(fixedPlan('doc-1', OLD), { handovers: [{ handedAt: AUG }] })
        x.review['p-1'] = review()
      }],
      // 2026-08-26T15:30Z は、日本の日付では 08-27
      ['日本の日付で同じ日の交付しかない', false, (x) => {
        x.put(fixedPlan('doc-1', OLD), { handovers: [{ handedAt: '2026-08-26T15:30:00Z' }, { handedAt: '2026-08-27T14:30:00Z' }] })
        x.review['p-1'] = review()
      }],
      ['後の日の交付が、療養計画書でない文書だけ', false, (x) => {
        x.put(fixedPlan('doc-1', OLD), { handovers: [{ handedAt: AUG }] })
        x.put(fixedPlan('doc-2', { kind: 'referral' }), { handovers: [{}] })
        x.review['p-1'] = review()
      }],
    ]
    it.each(cases)('%s（出る：%s）', async (_c, shown, prepare) => {
      await show(session, prepare)
      if (shown) expect(listText()).toContain(COUNTING)
      else expect(listText()).not.toContain(COUNTING)
    })
  })
})

describe('REQ-332 の6 DOC-V31 版の行の、いつ・誰が・どう渡したか。札は状態ごとに1つ', () => {
  const badge = (line: string) => ['交付済み', '交付後に訂正', '交付後に取消'].filter((t) => line.includes(t))

  it.each(STAFF)('%s：渡した今の版は、札「交付済み」と記録の行', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1'), { handovers: [{}] }) })
    const line = versionLine('doc-1', 1)
    expect(line).toContain('渡した記録：2026/12/1210:12架空事務子（窓口で手渡し）')
    expect(badge(line)).toEqual(['交付済み'])
    expect(line).not.toContain('交付済み（')
  })

  it.each(STAFF)('%s：第1版を渡した後に第2版を確定：第1版の行に記録、第2版は「未交付」で記録の行がない', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1'), { handovers: [{}] }); x.corrected('doc-1') })
    expect(versionLine('doc-1', 1)).toContain('渡した記録：2026/12/1210:12架空事務子（窓口で手渡し）')
    expect(badge(versionLine('doc-1', 1))).toEqual(['交付後に訂正'])
    expect(versionLine('doc-1', 2)).toContain('未交付')
    expect(versionLine('doc-1', 2)).not.toContain('渡した記録')
    expect(badge(versionLine('doc-1', 2))).toEqual([])
  })

  it.each(STAFF)('%s：第1版と第2版を別の職員が渡した：それぞれの版の行に、その版の記録だけが出る', async (_n, session) => {
    await show(session, (x) => {
      x.put(fixedPlan('doc-1'), { handovers: [{}] })
      x.corrected('doc-1')
      x.fact(x.find('doc-1')).handovers.push({ version: 2, handedAt: '2026-12-12T02:00:00Z', handedByName: '架空 看子', methodLabel: '郵送', handoverEncounterId: 'e-1' })
    })
    expect(versionLine('doc-1', 1)).toContain('架空事務子')
    expect(versionLine('doc-1', 1)).not.toContain('架空看子')
    expect(versionLine('doc-1', 2)).toContain('渡した記録：2026/12/1211:00架空看子（郵送）')
    expect(versionLine('doc-1', 2)).not.toContain('架空事務子')
  })

  it.each(STAFF)('%s：同じ版を2回渡したら、全部を応答の順に「、」でつなぐ', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1'), { handovers: [{}, { handedAt: '2026-12-12T02:00:00Z', handedByName: '架空 看子', methodLabel: '郵送' }] }) })
    expect(versionLine('doc-1', 1)).toContain('渡した記録：2026/12/1210:12架空事務子（窓口で手渡し）、2026/12/1211:00架空看子（郵送）')
  })

  it.each(STAFF)('%s：渡した後に取消した版は、札「交付後に取消」と記録の行', async (_n, session) => {
    await show(session, (x) => { x.put(fixedPlan('doc-1'), { handovers: [{}] }); x.cancelledElsewhere('doc-1') })
    expect(versionLine('doc-1', 1)).toContain('渡した記録：2026/12/1210:12架空事務子')
    expect(badge(versionLine('doc-1', 1))).toEqual(['交付後に取消'])
  })

  it.each(STAFF)('%s：氏名を読めない・渡し方がないとき', async (_n, session) => {
    const none = null as unknown as string
    await show(session, (x) => { x.put(fixedPlan('doc-1'), { handovers: [{ handedByName: none, methodLabel: none }] }) })
    expect(versionLine('doc-1', 1)).toMatch(/渡した記録：2026\/12\/1210:12（氏名を読めません）$/)
  })

  it('足した行はボタンにもリンクにもしない（Tab の止まる所を増やさない）', async () => {
    await show(clerk, (x) => { x.put(fixedPlan('doc-1'), { handovers: [{}] }); x.review['p-1'] = review() })
    expect(screen.getByRole('region', { name: 'この患者の文書' }).querySelectorAll('button, a, [tabindex]')).toHaveLength(1)
  })
})
