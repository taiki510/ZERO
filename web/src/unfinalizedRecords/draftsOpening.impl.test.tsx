// 記録の下書きの一覧から開いた受付で、選んだ下書きが出ること・替わらないこと（docs/specs/unfinalized-records.md 12.6・12.10。#1599、REQ-325、HZ-104・HZ-187）。
// 業務画面ごと（<App />）、状態を持つ偽のサーバーで確かめる。架空の患者だけを使う。
// RD-2 の (d)［状態を戻す］とフォーカスの実際の位置は、通し試験 web/e2e/unfinalized-records.e2e.ts。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { resetBoundUser } from '../auth/http'
import { createUntellable } from '../prescriptions/correctionText'
import { reopenText } from '../records/draftMark'
import { draft, FIX_ROW, go, held, json, main, moreDraftsNotice, nav, NEW_ROW, notices, now, openDrafts, openRow, patients, press, problem, reauthenticate, rows, S, Server, session, settle, start, text, twoDrafts } from './draftsTestkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
beforeEach(() => {
  vi.setSystemTime(new Date(now))
  Element.prototype.scrollIntoView = () => undefined
})
afterEach(() => {
  cleanup()
  resetBoundUser()
  vi.unstubAllGlobals()
  vi.useRealTimers()
  Reflect.deleteProperty(Element.prototype, 'scrollIntoView')
})

const PICKED_GONE = '一覧で選んだ下書きは、もう残っていません（別の画面で確定または破棄されています）。'
const SHOWN_GONE = '前に出していた下書きは、もう残っていません（確定または破棄されています）。'
const nowNew = '今は別の下書きを開いています。内容を確かめてください。'
const expectNoGone = () => expect(text()).not.toMatch(/もう残っていません/)
const write = async (value: string) => {
  fireEvent.change(await S(), { target: { value } })
  await press('下書きを保存する')
}
const exam = () => go('診察')
const openFromDrafts = async (server: Server, row: RegExp) => {
  await start(server)
  await openDrafts()
  await openRow(row)
}

describe('REQ-325 RD-2・HZ-104：選んだ下書きが出て、ほかの画面から戻っても替わらない', () => {
  const both = [
    { name: '先頭の、新しい記録の下書き', row: NEW_ROW, id: 'r-new', other: 'r-fix', body: '新しい記録の書きかけ' },
    { name: '先頭でない、訂正の下書き', row: FIX_ROW, id: 'r-fix', other: 'r-new', body: '訂正の書きかけ' },
  ]
  it.each(both)('$name：開いた直後・別の画面から戻った後に、書いた文が同じ記録に保存される', async ({ row, id, other, body }) => {
    const server = new Server(twoDrafts())
    const before = server.find(other)!.subjective
    await openFromDrafts(server, row)
    expect((await S()).value).toBe(body)
    expect(document.activeElement?.textContent, '選んだ下書きの見出しに、フォーカスがある（欄には置かない）').toContain('記録：')
    await write(`${body}。1つ目`)
    for (const [i, screenName] of (['過去の記録', '受付一覧'] as const).entries()) {
      await go(screenName)
      await exam()
      expect((await S()).value, `${screenName}から戻った`).toContain(`${i + 1}つ目`)
      await write(`${body}。${i + 2}つ目`)
    }
    expect(server.saves().map((c) => c.url)).toEqual(Array.from({ length: 3 }, () => `/api/records/${id}/draft`))
    expect(server.find(id)!.subjective).toBe(`${body}。3つ目`)
    expect(server.find(other)!.subjective).toBe(before)
    expectNoGone()
  })

  it('保存していない入力があるまま離れても、離れる前の保存は同じ記録に送る', async () => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    fireEvent.change(await S(), { target: { value: '離れる直前の文' } })
    await go('受付一覧')
    await exam()
    expect((await S()).value).toBe('離れる直前の文')
    expect(server.saves().map((c) => c.url)).toEqual(['/api/records/r-fix/draft'])
  })
})

describe('REQ-325 RD-2・HZ-104：開く理由を求める設定で、前の日の受付を一覧から開く', () => {
  const askingReason = async () => {
    const server = new Server(twoDrafts())
    server.over = (m, url) => (m === 'GET' && /^\/api\/(patients\/p-1|encounters\/e-1)/.test(url) && !url.includes('accessReason=') ? problem(403, 'access-reason-required') : undefined)
    await start(server)
    await openDrafts()
    fireEvent.click(within(main()).getByRole('row', { name: FIX_ROW }))
    await press('患者を開いて続きを書く')
    return { server, dialog: await screen.findByRole('dialog', { name: /^この患者を開く理由を選んでください/ }) }
  }
  it('理由を選ぶと、選んだ下書きが出て、別の画面から戻っても替わらず、理由を聞き直さない。保存も同じ記録に送る', async () => {
    const { server, dialog } = await askingReason()
    expect(dialog.textContent).toContain('架空　太郎')
    fireEvent.click(within(dialog).getByRole('radio', { name: '文書の作成' }))
    await press('開く', dialog)
    expect((await S()).value).toBe('訂正の書きかけ')
    await go('受付一覧')
    await exam()
    expect((await S()).value).toBe('訂正の書きかけ')
    expect(screen.queryByRole('dialog')).toBeNull()
    await write('書き足した文')
    expect(server.saves().map((c) => c.url)).toEqual(['/api/records/r-fix/draft'])
    expectNoGone()
  })
  it('［やめる］なら一覧のまま。行は選ばれたままで、患者も下書きも開かない', async () => {
    const { server, dialog } = await askingReason()
    await press('やめる', dialog)
    expect(screen.getByRole('heading', { name: '記録の下書き' })).toBeTruthy()
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toBe('患者を開いていません')
    expect(rows().filter((r) => r.getAttribute('aria-selected') === 'true').map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringMatching(FIX_ROW)])
    expect(server.calls.some((c) => c.url.startsWith('/api/encounters/e-1'))).toBe(false)
  })
})

describe('REQ-325 RD-3：選んだ下書きがなくなっていたら知らせる', () => {
  const ways: [string, (s: Server) => void][] = [
    ['別の画面で確定された', (s) => s.finalize('r-fix')],
    ['別の画面で破棄された', (s) => s.discard('r-fix')],
    ['別の画面で確定され、次の訂正が始まった', (s) => {
      s.finalize('r-fix')
      s.drafts.push(draft({ recordId: 'r-fix', encounterId: 'e-1', subjective: '次の訂正の書きかけ', versionNumber: 3 }))
    }],
  ]
  it.each(ways.flatMap(([name, act]) => [[name, true, act], [name, false, act]] as const))('%s（別の下書きがある：%s）', async (name, another, act) => {
    const server = new Server(another ? twoDrafts() : [twoDrafts()[1]!])
    await start(server)
    await openDrafts()
    act(server)
    fireEvent.click(within(main()).getByRole('row', { name: FIX_ROW }))
    await press('患者を開いて続きを書く')
    const next = name.includes('次の訂正')
    const expected = another ? nowNew : next ? '今は訂正の下書き（第3版）を開いています。内容を確かめてください。' : ''
    await waitFor(() => expect(notices().some((t) => t.endsWith(`${PICKED_GONE}${expected}`)), notices().join('\n')).toBe(true))
    if (another || next) expect((await S()).value).toBe(another ? '新しい記録の書きかけ' : '次の訂正の書きかけ')
    else expect(screen.queryByRole('textbox', { name: /^S（/ }), '下書きがなければ、欄を開かない').toBeNull()
  })
})

describe('REQ-325 RD-11：［記録の下書きに戻る］は、一覧から開いたときだけ', () => {
  it('一覧から開くと出て、戻ると開いた行が選んだ形で残る。別の画面へ移って開き直すと［受付一覧に戻る］になり、出す下書きは変わらない', async () => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    expect(within(main()).queryByRole('button', { name: '受付一覧に戻る' })).toBeNull()
    await press('記録の下書きに戻る')
    await screen.findByRole('heading', { name: '記録の下書き' })
    await settle()
    const picked = rows().filter((r) => r.getAttribute('aria-selected') === 'true')
    expect(picked.map((r) => r.getAttribute('aria-label'))).toEqual([expect.stringMatching(FIX_ROW)])
    expect(document.activeElement).toBe(picked[0])

    await exam()
    expect((await S()).value).toBe('訂正の書きかけ')
    expect(within(main()).queryByRole('button', { name: '記録の下書きに戻る' })).toBeNull()
    expect(within(main()).getByRole('button', { name: '受付一覧に戻る' })).toBeTruthy()
  })

  it('受付一覧から開いた診察画面は、［受付一覧に戻る］のまま', async () => {
    await start(new Server(twoDrafts('e-2')))
    await openFromReception()
    expect(within(main()).getByRole('button', { name: '受付一覧に戻る' })).toBeTruthy()
  })
})

async function openFromReception() {
  await go('受付一覧')
  fireEvent.click(await within(main()).findByRole('row', { name: /架空　太郎/ }))
  await press('診察画面を開く')
  await S()
}

describe('REQ-325 RD-12：自分で片付けた後に「もう残っていません」が出ず、残る下書きが出たら替わったことを知らせる', () => {
  const finish = async () => {
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
  }
  const discard = async () => {
    await press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    for (const box of within(dialog).queryAllByRole('textbox')) fireEvent.change(box, { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: /破棄する$/ }))
    await settle()
  }
  const unknownThenDone = async (server: Server) => {
    let first = true
    server.over = (_m, url) => {
      if (!url.endsWith('/finalize') || !first) return undefined
      first = false
      server.finalize('r-fix')
      return Promise.reject(new TypeError('network'))
    }
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    // 同じ requestId の送り直しに、サーバーは前の結果を返す
    server.over = (_m, url) => (url.endsWith('/finalize') ? json({ versionId: 'r-fix-v2', versionNumber: 2, finalizedAt: now, encounterStatus: 'examination_finished' }) : undefined)
    await press('確定されたか確かめる')
    server.over = () => undefined
  }
  const ways: [string, (s: Server) => Promise<void>, RegExp][] = [
    ['確定', finish, /訂正を確定しました（10:20）。第1版は［古い版を見る］で読めます/],
    ['破棄', discard, /破棄しました/],
    ['確定の結果が分からず、確かめ直しで終わっていたと分かる', unknownThenDone, /訂正を確定しました（10:20）/],
  ]
  it.each(ways.flatMap(([name, act, done]) => [[name, true, act, done], [name, false, act, done]] as const))('%s（別の下書きがある：%s）：直後と、別の画面から戻った後', async (_name, another, act, done) => {
    const server = new Server(another ? twoDrafts() : [twoDrafts()[1]!])
    await openFromDrafts(server, FIX_ROW)
    await act(server)
    await waitFor(() => expect(notices().some((t) => done.test(t)), notices().join('\n')).toBe(true))
    expectNoGone()
    if (another) {
      expect(notices().filter((t) => done.test(t)).join(), '完了の知らせに続けて、替わったことを書く').toContain(nowNew)
      expect((await S()).value).toBe('新しい記録の書きかけ')
    } else expect(text()).not.toContain('を開いています。内容を確かめてください。')
    await go('受付一覧')
    await exam()
    await settle()
    expectNoGone()
    if (another) expect((await S()).value).toBe('新しい記録の書きかけ')
    expect(server.drafts.map((d) => d.recordId)).toEqual(another ? ['r-new'] : [])
  })

  it('片付けた後の読み直しが失敗したまま離れて戻った：「もう残っていません」と書かず、替わったことだけを1回知らせる', async () => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    server.over = (m, url) => (m === 'GET' && url.startsWith('/api/encounters/e-1/records') ? json({}, 500) : undefined)
    await finish()
    server.over = () => undefined
    await go('受付一覧')
    await exam()
    await S()
    expect(text()).toContain(nowNew)
    expectNoGone()
    await go('受付一覧')
    await exam()
    await S()
    expect(text()).not.toContain(nowNew)
  })

  /** 受付の記録の読みを、受け取ってから届けるまで止める（skip 回目までは止めない）。中身は、届けるときのサーバーの今の記録。 */
  const holdRecords = (server: Server, skip = 0) => {
    const answer = held()
    let n = 0
    server.holdRead = (url) => (url.startsWith('/api/encounters/e-1/records') && n++ >= skip ? answer.reply() : undefined)
    return {
      asked: () => answer.asked(),
      deliver: async () => {
        server.holdRead = () => undefined
        await answer.deliver(json(await (await fetch('/api/encounters/e-1/records')).json()))
      },
    }
  }
  /** 離れた後に応答が届き、それから戻る。知らせは1回だけで、書いた文は画面に出ている記録へ送る。 */
  const leaveDeliverReturn = async (server: Server, deliver: () => Promise<void>, told: string) => {
    await go('受付一覧')
    await deliver()
    await exam()
    expect((await S()).value).toBe('新しい記録の書きかけ')
    expect(notices().filter((t) => t.includes(nowNew)).map((t) => t.slice(t.indexOf(told))), notices().join('\n')).toEqual([told])
    await go('受付一覧')
    await exam()
    await S()
    expect(text()).not.toContain(nowNew)
    expectNoGone()
    const before = server.saves().length
    await write('書き足した文')
    expect(server.saves().slice(before).map((c) => c.url)).toEqual(['/api/records/r-new/draft'])
  }

  it.each(ways)('HZ-104・UI-6-12：%sの後、読み直しを待つ間に離れ、応答が届いてから戻った：替わったことだけを1回知らせる', async (_name, act, done) => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    const reading = holdRecords(server)
    await act(server)
    await reading.asked()
    expect(notices().some((t) => done.test(t) || t.includes('確定は終わっていました')), notices().join('\n')).toBe(true)
    expect(text()).not.toContain(nowNew)
    await leaveDeliverReturn(server, async () => {
      await reading.deliver()
      expectNoGone()
    }, nowNew)
  })

  it.each([['確定', '/finalize', finish], ['破棄', '/discard', discard]] as const)('HZ-104・UI-6-12：%sの答えを待つ間に離れ、応答が届いてから戻った：片付いたことと、替わったことを1回知らせる', async (_name, path, act) => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    const answer = held()
    server.over = (_m, url) => (url.endsWith(path) ? answer.reply() : undefined)
    await act()
    await answer.asked()
    await leaveDeliverReturn(server, async () => {
      server.over = () => undefined
      if (path === '/finalize') server.finalize('r-fix')
      else server.discard('r-fix')
      await answer.deliver(path === '/finalize' ? json({ versionId: 'r-fix-v2', versionNumber: 2, finalizedAt: now, encounterStatus: 'examination_finished' }) : json({ discardedAt: now }))
    }, `${SHOWN_GONE}${nowNew}`)
  })

  // 保存が断られた後の読み直しは、書きかけがあるので離れる操作が待たされ、この順番にならない
  const refusals: [string, number, (s: Server) => Promise<void>][] = [
    ['確定が断られ（別の画面で確定されていた）', 0, async (server) => {
      server.finalize('r-fix')
      await finish()
    }],
    ['確定が断られ（版の食い違い。別の画面で破棄されていた）', 0, async (server) => {
      server.discard('r-fix')
      server.over = (_m, url) => (url.endsWith('/finalize') ? problem(409, 'draft-revision-conflict') : undefined)
      await finish()
      server.over = () => undefined
    }],
    ['破棄の結果が分からず、確定されていたと分かり', 1, async (server) => {
      server.finalize('r-fix')
      server.over = (_m, url) => (url.endsWith('/discard') ? Promise.reject(new TypeError('network')) : undefined)
      await discard()
      server.over = () => undefined
    }],
  ]
  it.each(refusals)('HZ-104・UI-6-12：%s、読み直しを待つ間に離れ、応答が届いてから戻った：片付いたことと、替わったことを1回知らせる', async (_name, skip, act) => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    const reading = holdRecords(server, skip)
    await act(server)
    await reading.asked()
    await leaveDeliverReturn(server, reading.deliver, `${SHOWN_GONE}${nowNew}`)
  })
})

describe('REQ-325 RD-13：離れている間に別の画面で片付いていたら、1回だけ知らせる', () => {
  const openFix = async (server: Server) => openFromDrafts(server, FIX_ROW)
  it.each([['確定', 'finalize'], ['破棄', 'discard']] as const)('別の画面で%sされた', async (_name, how) => {
    const server = new Server(twoDrafts())
    await openFix(server)
    await go('受付一覧')
    server[how]('r-fix')
    await exam()
    await waitFor(() => expect(notices().some((t) => t.endsWith(`${SHOWN_GONE}${nowNew}`)), notices().join('\n')).toBe(true))
    expect((await S()).value).toBe('新しい記録の書きかけ')
    await go('受付一覧')
    await exam()
    expect((await S()).value).toBe('新しい記録の書きかけ')
    expectNoGone()
  })

  it.each([['通っていた', true], ['通っていなかった', false]])('確定の結果が分からないまま離れて戻った。確定は%s', async (_name, landed) => {
    const server = new Server(twoDrafts())
    await openFix(server)
    server.over = (_m, url) => {
      if (!url.endsWith('/finalize')) return undefined
      if (landed) server.finalize('r-fix')
      return Promise.reject(new TypeError('network'))
    }
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByRole('button', { name: '確定されたか確かめる' })).toBeTruthy()
    fireEvent.keyDown(dialog, { key: 'Escape' })
    await settle()
    server.over = () => undefined
    await go('受付一覧')
    await exam()
    expect((await S()).value).toBe(landed ? '新しい記録の書きかけ' : '訂正の書きかけ')
    if (landed) expect(notices().filter((t) => t.endsWith(`${SHOWN_GONE}${nowNew}`)), notices().join('\n')).toHaveLength(1)
    else expectNoGone()
    await go('受付一覧')
    await exam()
    expect((await S()).value).toBe(landed ? '新しい記録の書きかけ' : '訂正の書きかけ')
    expectNoGone()
    expect(text()).not.toContain(nowNew)
  })

  it('読み直しが失敗したときは「残っていません」と出さず、次に読めたら同じ下書きが出る', async () => {
    const server = new Server(twoDrafts())
    await openFix(server)
    await go('受付一覧')
    server.over = (m, url) => (m === 'GET' && url.startsWith('/api/encounters/e-1') ? json({}, 500) : undefined)
    await exam()
    expectNoGone()
    server.over = () => undefined
    await go('受付一覧')
    await exam()
    expect((await S()).value).toBe('訂正の書きかけ')
    expectNoGone()
  })
})

describe('REQ-325 RD-14：印は、別の受付・開き直し・別の利用者に残らない（先頭の下書きが出て、「もう残っていません」と出ない）', () => {
  const expectFirst = async (server: Server, encounter: string) => {
    expect((await S()).value).toBe(server.drafts.find((d) => d.encounterId === encounter)!.subjective)
    expectNoGone()
  }
  it('同じ患者の別の受付を開く・受付一覧から同じ受付を開き直す', async () => {
    const server = new Server([...twoDrafts('e-1'), draft({ recordId: 'r-2a', encounterId: 'e-2', subjective: '今日の1つ目' }), draft({ recordId: 'r-2b', encounterId: 'e-2', subjective: '今日の2つ目', versionNumber: 2 })])
    await openFromDrafts(server, /受付の日 2026\/12\/03.*訂正の下書き（第2版）$/)
    await openFromReception()
    await expectFirst(server, 'e-2')
    await openDrafts()
    await openRow(/受付の日 2026\/12\/12.*訂正の下書き（第2版）$/)
    expect((await S()).value).toBe('今日の2つ目')
    await openFromReception()
    await expectFirst(server, 'e-2')
  })

  it('別の患者を開いてから、受付一覧で元の患者を開く', async () => {
    const server = new Server([...twoDrafts('e-2'), draft({ recordId: 'r-3', encounterId: 'e-3', subjective: '太朗さんの書きかけ' })])
    await openFromDrafts(server, FIX_ROW)
    expect((await S()).value).toBe('訂正の書きかけ')
    await openDrafts()
    await openRow(/架空　太朗/)
    expect((await S()).value).toBe('太朗さんの書きかけ')
    await openFromReception()
    await expectFirst(server, 'e-2')
  })

  it('ロックして同じ利用者が解いた後に、受付一覧から開き直す', async () => {
    const server = new Server(twoDrafts('e-2'))
    await openFromDrafts(server, FIX_ROW)
    await press('ロック', document.body)
    await reauthenticate(server)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openFromReception()
    await expectFirst(server, 'e-2')
  })

  it('ログアウトの後に、別の医師がログインして（ページの読み込み直し）同じ受付を開く：前の医師の下書きの印もお知らせも残らない', async () => {
    const server = new Server(twoDrafts('e-2'))
    await openFromDrafts(server, FIX_ROW)
    await press('ログアウト', document.body)
    cleanup()
    resetBoundUser()
    server.user = session({ userId: 'dev-doctor-2', displayName: '架空 二子' })
    server.drafts = [draft({ recordId: 'r-b1', encounterId: 'e-2', subjective: '別の医師の1つ目' }), draft({ recordId: 'r-b2', encounterId: 'e-2', subjective: '別の医師の2つ目', versionNumber: 2 })]
    await start(server)
    await openFromReception()
    await expectFirst(server, 'e-2')
    expect(text()).not.toContain('訂正の書きかけ')
  })
})

describe('REQ-325 RD-15・HZ-104：同じ受付に下書きがほかにもあることが、いつも分かる', () => {
  const NEW_IS_OTHER = 'この受付には、あなたの記録の下書きがほかに 1件あります（下書き、診療の日時 2026/12/12 09:55）。開くときは、［記録の下書き］の一覧から選んでください。'
  const FIX_IS_OTHER = 'この受付には、あなたの記録の下書きがほかに 1件あります（訂正の下書き（第2版）、診療の日時 2026/12/12 09:55）。開くときは、［記録の下書き］の一覧から選んでください。'
  it('一覧から・受付一覧から・ロックの後に開き直しても出る。1件を片付けると消える', async () => {
    const server = new Server(twoDrafts('e-2'))
    await openFromDrafts(server, FIX_ROW)
    expect(moreDraftsNotice()).toEqual([expect.stringContaining(NEW_IS_OTHER)])
    await openFromReception()
    expect(moreDraftsNotice()).toEqual([expect.stringContaining(FIX_IS_OTHER)])
    await press('ロック', document.body)
    await reauthenticate(server)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openFromReception()
    expect(moreDraftsNotice()).toEqual([expect.stringContaining(FIX_IS_OTHER)])
    await press('内容を確かめて確定する')
    await press('確定する')
    await waitFor(() => expect(text()).toContain('今は訂正の下書き（第2版）を開いています'))
    expect(moreDraftsNotice()).toEqual([])
  })

  it('1件だけなら出ない。ほかの医師の下書きは数えない', async () => {
    const server = new Server([twoDrafts('e-2')[0]!])
    server.over = (m, url) => {
      if (m !== 'GET' || !url.startsWith('/api/encounters/e-2/records')) return undefined
      server.over = () => undefined
      return fetch(url).then(async (r) => json({ ...((await r.json()) as object), otherDrafts: [{ recordId: 'r-x', author: { staffId: 'd-9', displayName: '架空 三郎' } }] }))
    }
    await start(server)
    await openFromReception()
    expect(text()).toContain('架空 三郎 医師の下書き（未確定）があります')
    expect(moreDraftsNotice()).toEqual([])
  })
})

describe('REQ-325 RD-16・HZ-001：患者を開く応答を待つ間に移ったら、前の行を開かない', () => {
  const scene = async () => {
    const server = new Server([draft({ recordId: 'r-1', encounterId: 'e-1', subjective: '太郎さんの書きかけ' }), draft({ recordId: 'r-3', encounterId: 'e-3', subjective: '太朗さんの書きかけ' })])
    await start(server)
    await openDrafts()
    const answer = held()
    const body = await fetch(`/api/patients/${patients.taro.patientId}?`).then((r) => r.json())
    server.over = (m, url) => (m === 'GET' && url.startsWith(`/api/patients/${patients.taro.patientId}?`) ? answer.reply() : undefined)
    fireEvent.click(within(main()).getByRole('row', { name: /架空　太郎/ }))
    await press('患者を開いて続きを書く')
    await answer.asked()
    return { server, deliver: () => answer.deliver(json(body)) }
  }
  it('左の列で受付一覧へ移る：患者は開かず、受付一覧のまま', async () => {
    const { deliver } = await scene()
    await go('受付一覧')
    await deliver()
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toBe('患者を開いていません')
    expect(within(nav()).getByRole('button', { name: '受付一覧' }).getAttribute('aria-current')).not.toBeNull()
    expect(screen.queryByRole('textbox', { name: /^S（/ })).toBeNull()
  })
  it('別の行を開く：後の行の患者と下書きだけが出る', async () => {
    const { deliver } = await scene()
    await openRow(/架空　太朗/)
    await deliver()
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('架空　太朗')
    expect((await S()).value).toBe('太朗さんの書きかけ')
    expect(text()).not.toContain('太郎さんの書きかけ')
  })
})

describe('REQ-325 RD-17：開き直しを頼む文が、行き止まりにならない', () => {
  const failReads = (server: Server, encounter: string) => {
    server.over = (m, url) => (m === 'GET' && url.startsWith(`/api/encounters/${encounter}`) ? problem(404, 'encounter-not-found') : undefined)
  }
  it('前の日の受付を一覧から開いた：受付の読みの失敗は、記録の下書きの一覧へ案内する', async () => {
    const server = new Server(twoDrafts())
    await start(server)
    await openDrafts()
    failReads(server, 'e-1')
    fireEvent.click(within(main()).getByRole('row', { name: FIX_ROW }))
    await press('患者を開いて続きを書く')
    expect(await screen.findByText(/この受付の診察画面を開けませんでした。記録の下書きの一覧から開き直してください。/)).toBeTruthy()
    expect(main().textContent).not.toContain('受付一覧から')
  })

  it('保存が患者・受付の食い違いで断られる：自分の下書きが残っているので、記録の下書きの一覧へ案内する', async () => {
    const server = new Server(twoDrafts())
    await openFromDrafts(server, FIX_ROW)
    server.over = (m) => (m === 'PUT' ? problem(409, 'record-context-mismatch') : undefined)
    await write('食い違う保存')
    await waitFor(() => expect(main().textContent).toContain('記録の下書きの一覧から開き直してください'))
    expect(main().textContent).not.toContain('受付一覧から')
  })

  it.each([['残らない', false], ['残る', true]])('確定の確かめ直しの後に読み直せない（自分の別の下書きが%s）：確定した行は一覧にないので、［過去の記録］へ案内する。残る下書きは、記録の下書きの一覧から開き直す', async (_name, another) => {
    const server = new Server(another ? twoDrafts() : [twoDrafts()[1]!])
    await openFromDrafts(server, FIX_ROW)
    server.over = (_m, url) => (url.endsWith('/finalize') ? Promise.reject(new TypeError('network')) : undefined)
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    server.over = (m, url) => {
      if (url.endsWith('/finalize')) return json({ versionId: 'r-fix-v2', versionNumber: 2, finalizedAt: now, encounterStatus: 'examination_finished' })
      return m === 'GET' && url.startsWith('/api/encounters/e-1/records') ? json({}, 500) : undefined
    }
    await press('確定されたか確かめる')
    await waitFor(() => expect(text()).toContain('その後に取消・訂正されていないかは、確かめられていません。左の列の［過去の記録］で確かめてください。'))
    expect(main().textContent).not.toContain('受付一覧')
    expect(main().textContent.includes('記録の下書きの一覧から開き直してください')).toBe(another)
  })

  it('処方を作れたか確かめられない：作りかけの処方が出ない［過去の記録］へは案内せず、診察画面に戻って確かめる', () => {
    const head = '処方を作れたか確かめられませんでした。この画面では確かめられません。'
    expect(reopenText(createUntellable, 'history')).toBe(`${head}ほかの画面へ移ってから左の列の［診察］で戻り、処方の下書きがあるかを確かめてください。`)
    expect(reopenText(createUntellable, 'drafts')).toBe(`${head}記録の下書きの一覧から開き直して、処方の下書きがあるかを確かめてください。`)
    expect(reopenText(createUntellable, 'reception')).toBe(createUntellable)
  })

  it('受付一覧から開いたときは、今の文のまま', async () => {
    const server = new Server(twoDrafts('e-2'))
    await start(server)
    await openFromReception()
    server.over = (m) => (m === 'PUT' ? problem(409, 'record-context-mismatch') : undefined)
    await write('食い違う保存')
    await waitFor(() => expect(main().textContent).toContain('受付一覧から開き直してください'))
  })
})
