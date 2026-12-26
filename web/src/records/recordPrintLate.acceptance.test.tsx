// 実装前の受入テスト（#550 の E1、リスクA）：記録の版の印刷で、遅れて届いた応答を別の患者・別の窓に当てないことと、印刷用の中身を捨てること。
// 正本：docs/specs/documents.md 20.13（遅れて届いた応答）・20.11（印刷用の要素）、体験の設計の「頼んだときの印」。
// 頼んだときの印＝患者を開いた回・患者・受付・記録・版・窓を開いた回。201 の応答には患者・記録の ID がない（印刷の口の決め）ので、印だけで決まる。
import { act, fireEvent, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  afterPrint, bandOf, banner, checks, choosePurpose, closeDialog, held, json, labQuote, nav, num7, openHistory, openPatient, openPrint, openVersion, p1, p2, papersOnPage, physician, pressVersion, printDialog, printed, problem, purposes,
  record, run, screenText, settle, squeeze, start, version, versionId, type Person, type Rec, type Server,
} from './recordPrintKit.test'

/** 受付が別（同じ受付でたまたま通ることがないように）。 */
const world = (): Rec[] => [
  record('r-1', { versions: [version('前'), version('今', { reason: '架空の理由' })] }),
  record('r-3', { encounterId: 'enc-3', day: '2026-12-03' }),
  record('r-2', { patient: p2, encounterId: 'enc-2', versions: [version('多朗の前'), version('多朗の今', { reason: '架空の理由' })] }),
]
/** 捨てたことの知らせ（文の全体は設計で決まっていない。既にある画面の型「…画面に出しませんでした」）。 */
const DISCARDED = '画面に出しませんでした'

const late: [string, (s: Server, path: string) => Response | 'lost'][] = [
  ['201', (s, path) => s.created(path)],
  ['409 lab-result-unreviewed', () => problem(409, 'lab-result-unreviewed', { quotationIds: ['q-a'] })],
  ['409 copy-unlinked-unacknowledged', () => problem(409, 'copy-unlinked-unacknowledged', { quotationIds: ['q-a'] })],
  ['409 record-context-mismatch', () => problem(409, 'record-context-mismatch')],
  ['403 access-reason-required', () => problem(403, 'access-reason-required')],
  ['503', () => problem(503, 'quotation-source-unreadable')],
  ['応答がない', () => 'lost'],
]

/** r-1 の第1版の印刷を頼み、応答を待ったまま窓を閉じる。 */
async function pendingClosed() {
  const server = start(world())
  await openHistory(p1)
  const wait = held()
  server.prints = [wait.reply]
  run(await openPrint('r-1', 1))
  await waitFor(() => expect(wait.waiting()).toBe(1))
  await closeDialog()
  return { server, wait, path: server.printCalls()[0]!.path }
}
const FAILURE_WORDS = /印刷の記録ができたか分かりません|次の検査結果を、医師がまだ確認していません|刷る内容が変わりました|この版を印刷できません/

function expectNothingApplied(server: Server, focus: Element | null) {
  expect(printed).toEqual([])
  expect(papersOnPage()).toEqual([])
  expect(printDialog()).toBeNull()
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(screenText()).not.toMatch(FAILURE_WORDS)
  expect(server.printCalls()).toHaveLength(1)
  expect(document.activeElement).toBe(focus)
}

describe('#550 E1 20.13 患者の識別：遅れて届いた印刷の応答を、今の患者・窓に当てない（HZ-007 のうち、記録の版の印刷の応答だけ）', () => {
  it.each(late)('(a) 同じ読みの別の患者を開いた後に %s が届く：刷らず、窓を開かず、画面もフォーカスも動かさず、失敗も今の患者のものとして出さない', async (_, reply) => {
    const { server, wait, path } = await pendingClosed()
    await openHistory(p2)
    const focus = document.activeElement
    const reads = server.calls.length
    await wait.release(reply(server, path))
    expectNothingApplied(server, focus)
    expect(server.calls.slice(reads).filter((c) => /r-1|p-1/.test(c.path))).toEqual([])
    expect(banner().textContent).toContain(num7(p2))
    expect(screen.getByRole('heading', { level: 1 }).textContent).toContain(p2.name)
    expect(screenText()).not.toContain(squeeze(p1.name))
    expect(screenText()).not.toContain(num7(p1))
  })

  it.each(late)('(b) 別の患者を開いて、同じ患者に戻った後に %s が届く：前に開いた回のものなので、当てない', async (_, reply) => {
    const { server, wait, path } = await pendingClosed()
    await openHistory(p2)
    await openHistory(p1)
    const focus = document.activeElement
    await wait.release(reply(server, path))
    expectNothingApplied(server, focus)
  })

  it.each(late)('(c) 過去の記録を離れて、同じ患者の基本情報にいるときに %s が届く：画面を移さず、刷らない', async (_, reply) => {
    const { server, wait, path } = await pendingClosed()
    fireEvent.click(nav().getByRole('button', { name: '基本情報' }))
    await screen.findByRole('heading', { level: 1, name: /基本情報/ })
    await settle()
    const focus = document.activeElement
    await wait.release(reply(server, path))
    expectNothingApplied(server, focus)
    expect(screen.getByRole('heading', { level: 1 }).textContent).toMatch(/基本情報/)
  })

  it.each(late)('(d) 窓を閉じただけのところに %s が届く：刷らず、窓を開き直さない', async (_, reply) => {
    const { server, wait, path } = await pendingClosed()
    const focus = document.activeElement
    await wait.release(reply(server, path))
    expectNothingApplied(server, focus)
  })

  const windows: [string, string, number][] = [['別の記録', 'r-3', 1], ['同じ記録の別の版', 'r-1', 2], ['同じ記録の同じ版（開き直した）', 'r-1', 1]]
  it.each(windows.flatMap(([what, id, n]) => late.map(([code, reply]) => [what, code, id, n, reply] as const)))('(e) %sの窓を開いた後に %s が届く：今の窓の選びと文が変わらず、刷らない。続けて刷ると、今の窓の版だけが出る', async (_, _code, id, n, reply) => {
    const { server, wait, path } = await pendingClosed()
    const d = await openPrint(id, n)
    choosePurpose(d, 'その他')
    const before = squeeze(printDialog()!.textContent)
    const reads = server.calls.length
    await wait.release(reply(server, path))
    expect(printed).toEqual([])
    expect(papersOnPage()).toEqual([])
    expect(screen.queryAllByRole('dialog')).toHaveLength(1)
    expect(squeeze(printDialog()!.textContent)).toBe(before)
    expect(purposes(printDialog()!).filter((p) => p.chosen).map((p) => p.label)).toEqual(['その他'])
    expect(server.calls.slice(reads).filter((c) => /r-1|p-1/.test(c.path))).toEqual([])
    run(printDialog()!, 'その他')
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(printed[0]!.papers).toEqual([versionId(id, n)])
    expect(server.printCalls()).toHaveLength(2)
  })

  it.each([
    ['別の患者を開いた', async () => openHistory(p2)],
    ['窓を閉じた', async () => {}],
  ] as const)('印刷の記録ができたのに%sため紙を出さなかったときは、そのことを知らせる。患者を替えていれば、前の患者の氏名を出さない', async (what, move) => {
    const { server, wait, path } = await pendingClosed()
    await move()
    expect(screenText()).not.toContain(DISCARDED)
    await wait.release(server.created(path))
    await waitFor(() => expect(screenText()).toContain(DISCARDED))
    if (what === '別の患者を開いた') expect(screenText()).not.toContain(squeeze(p1.name))
    expect(printed).toEqual([])
  })
})

describe('#550 E1 20.13 刷る版の取り違え：遅れて届いた版の読み', () => {
  it('第1版の読みが、後から開いた第2版の後に届いても、表示は第2版のままで、刷るのも第2版', async () => {
    const server = start(world())
    await openHistory(p1)
    const wait = held()
    server.versionRead = (id) => (id === 'r-1-v1' ? wait.reply() : undefined)
    const first = await versionBody(server, 'r-1', 1)
    await pressVersion('r-1', 1)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    await openVersion('r-1', 2)
    await wait.release(first)
    expect(bandOf('r-1')).toContain('第2版')
    expect(screenText()).not.toContain('前の訴え')
    run(await openPrint('r-1', 2))
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(printed[0]!.papers).toEqual(['r-1-v2'])
    expect(server.printCalls()[0]!.path).toContain('/versions/r-1-v2/')
  })

  it('版の読みを待つ間に別の患者を開いたら、前の患者の版も［この版を印刷する］も出ない', async () => {
    const server = start(world())
    await openHistory(p1)
    const wait = held()
    const first = await versionBody(server, 'r-1', 1)
    server.versionRead = (id) => (id === 'r-1-v1' ? wait.reply() : undefined)
    await pressVersion('r-1', 1)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    await openHistory(p2)
    await wait.release(first)
    expect(screenText()).not.toContain('前の訴え')
    expect(screen.queryByRole('button', { name: 'この版を印刷する' })).toBeNull()
  })

  it('409 copy-unlinked-unacknowledged の後の読み直しを待つ間に、窓を閉じて別の患者を開いたら、読み直しが届いても窓も前の患者の版も出ない', async () => {
    const server = start([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4', { sourceState: 'withdrawn', reportId: null, linkNo: null })] })] }), record('r-2', { patient: p2, encounterId: 'enc-2' })])
    await openHistory(p1)
    const d = await openPrint('r-1', 1)
    const again = await versionBody(server, 'r-1', 1)
    const wait = held()
    server.versionRead = () => wait.reply()
    server.prints = [() => problem(409, 'copy-unlinked-unacknowledged', { quotationIds: ['q-a'] })]
    fireEvent.click(checks(d)[0]!)
    run(d)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    await closeDialog()
    await openHistory(p2)
    const focus = document.activeElement
    await wait.release(again)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screenText()).not.toContain('今の訴え')
    expect(screenText()).not.toContain('刷る内容が変わりました')
    expect(document.activeElement).toBe(focus)
    expect(server.printCalls()).toHaveLength(1)
  })
})

/** 今の台帳から作った、1つの版の応答（止めておいて、後で放す）。 */
async function versionBody(server: Server, recordId: string, n: number): Promise<Response> {
  const held = server.versionRead
  server.versionRead = null
  const r = await server.fetch(`/api/records/${recordId}/versions/${versionId(recordId, n)}`)
  server.versionRead = held
  return json(await r.json())
}

describe('#550 E1 20.11 印刷用の中身を捨てる：紙が残ったまま別の利用者・別の患者に渡らない（HZ-006 のうち、記録の版の紙だけ）', () => {
  async function printedApp() {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const server = start(world())
    await openHistory(p1)
    run(await openPrint('r-1', 1))
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(papersOnPage()).toEqual(['r-1-v1'])
    return server
  }
  const press = (name: string) => fireEvent.click(screen.getByRole('button', { name, hidden: true }))

  it('自動ロック', async () => {
    await printedApp()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(physician.idleTimeoutSeconds * 1000 + 1000)
    })
    await screen.findByRole('dialog', { name: '画面ロック' })
    expect(papersOnPage()).toEqual([])
  })

  it('手でのロック', async () => {
    await printedApp()
    press('ロック')
    await screen.findByRole('dialog', { name: '画面ロック' })
    expect(papersOnPage()).toEqual([])
  })

  it('ログアウト', async () => {
    await printedApp()
    press('ログアウト')
    await screen.findByLabelText('利用者ID')
    expect(papersOnPage()).toEqual([])
  })

  it('セッションの失効（次の読みが 401）', async () => {
    const server = await printedApp()
    server.expired = true
    fireEvent.click(screen.getByRole('checkbox', { name: '取消を表示', hidden: true }))
    press('絞り込む')
    await screen.findByLabelText('利用者ID')
    expect(papersOnPage()).toEqual([])
  })

  it.each([
    ['窓を閉じる', async () => {}],
    ['別の患者を開く', async () => openPatient(p2)],
    ['同じ患者の基本情報へ移る', async () => {
      fireEvent.click(nav().getByRole('button', { name: '基本情報' }))
      await screen.findByRole('heading', { level: 1, name: /基本情報/ })
    }],
  ] as const)('%s（印刷の後の知らせ afterprint が来なくても）', async (_, move) => {
    await printedApp()
    await closeDialog()
    await move()
    await settle()
    expect(papersOnPage()).toEqual([])
  })

  it.each([
    ['自動ロック', async () => {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(physician.idleTimeoutSeconds * 1000 + 1000)
      })
      await screen.findByRole('dialog', { name: '画面ロック' })
    }],
    ['ログアウト', async () => {
      press('ログアウト')
      await screen.findByLabelText('利用者ID')
    }],
  ] as const)('%sの後に 201 が届いても、紙を置かず、刷らず、何も知らせない', async (_, leave) => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const server = start(world())
    await openHistory(p1)
    const wait = held()
    server.prints = [wait.reply]
    run(await openPrint('r-1', 1))
    await waitFor(() => expect(wait.waiting()).toBe(1))
    await leave()
    await wait.release(server.created(server.printCalls()[0]!.path))
    expect(printed).toEqual([])
    expect(papersOnPage()).toEqual([])
    expect(screenText()).not.toContain(DISCARDED)
    expect(server.printCalls()).toHaveLength(1)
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

describe('#550 E1 主な防御を、順番を変えても成り立つかで確かめる（design-and-verification.md 3.5。種を固定）', () => {
  it.each([5501, 55012, 550123])('種 %i：患者を替える・窓を開く・頼む・閉じる・遅れた応答を順不同で放す、をどの順に並べても、刷られるのは今の窓の版だけで、送る患者は開いている患者', async (seed) => {
    const pick = random(seed)
    const server = start(world())
    const wait = held()
    server.prints = Array.from({ length: 100 }, () => wait.reply)
    const patientOf = (id: string) => (id === 'r-2' ? p2 : p1)
    const targets: Record<string, [string, number][]> = { [p1.patientId]: [['r-1', 1], ['r-1', 2], ['r-3', 1]], [p2.patientId]: [['r-2', 1], ['r-2', 2]] }
    type Asked = { round: number; path: string; at: [string, number] }
    const pending: Asked[] = []
    const done = { switch: 0, open: 0, ask: 0, close: 0, applied: 0, discardedOtherPatient: 0, discardedSamePatient: 0 }
    const steps: string[] = []
    let who: Person = p1
    let round = 0
    let open: { round: number; at: [string, number]; asked: boolean } | null = null
    let prints = 0
    await openHistory(p1)

    const release = async (i: number) => {
      const [one] = pending.splice(i, 1) as [Asked]
      const applies = open !== null && open.round === one.round
      const dialog = printDialog()
      const text = squeeze(dialog?.textContent)
      await wait.release(server.created(one.path), i)
      if (applies) {
        prints += 1
        expect(printed).toHaveLength(prints)
        expect(printed.at(-1)!.papers).toEqual([versionId(...one.at)])
        await afterPrint()
        await closeDialog()
        open = null
        done.applied += 1
      } else {
        expect(printed).toHaveLength(prints)
        expect(squeeze(printDialog()?.textContent)).toBe(text)
        done[patientOf(one.at[0]) === who ? 'discardedSamePatient' : 'discardedOtherPatient'] += 1
      }
    }

    try {
      for (let i = 0; i < 80; i++) {
        const choices = open === null ? ['switch', 'switch', 'open', 'open', ...(pending.length > 0 ? ['release'] : [])] : open.asked ? ['close', 'close', 'release'] : ['close', 'ask', 'ask', 'ask', ...(pending.length > 0 ? ['release'] : [])]
        const op = choices[pick(choices.length)]!
        steps.push(op)
        if (op === 'switch') {
          who = who === p1 ? p2 : p1
          await openHistory(who)
          done.switch += 1
        } else if (op === 'open') {
          const list = targets[who.patientId]!
          const at = list[pick(list.length)]!
          await openPrint(...at)
          round += 1
          open = { round, at, asked: false }
          done.open += 1
        } else if (op === 'ask') {
          const before = server.printCalls().length
          run(printDialog()!)
          await waitFor(() => expect(server.printCalls()).toHaveLength(before + 1))
          const call = server.printCalls().at(-1)!
          expect(call.path).toBe(`/api/records/${open!.at[0]}/versions/${versionId(...open!.at)}/prints`)
          expect(call.body.patientId).toBe(who.patientId)
          open!.asked = true
          pending.push({ round: open!.round, path: call.path, at: open!.at })
          done.ask += 1
        } else if (op === 'close') {
          await closeDialog()
          open = null
          done.close += 1
        } else await release(pick(pending.length))
        // どの操作の後でも：紙は残っておらず、帯の患者は開いた患者で、もう一方の患者は出ていない
        expect(papersOnPage()).toEqual([])
        expect(banner().textContent).toContain(num7(who))
        expect(screenText()).not.toContain(squeeze((who === p1 ? p2 : p1).name))
      }
    } catch (e) {
      throw new Error(`種 ${seed} の操作の列：${steps.join(' → ')}`, { cause: e })
    }
    // どの操作も、当てた・捨てたのどちらの道も、1回以上通っている（飛ばされたまま通らない）
    for (const [k, n] of Object.entries(done)) expect(n, `${k} が1回もない（種 ${seed}）`).toBeGreaterThan(0)
  }, 60_000)
})
