// #752（リスクA）の受入テスト：一覧から依頼を開く流れと「栄養指導の依頼」（NQ1。docs/specs/lab-orders-and-nutrition-requests.md 14.4・14.5・14.8・14.11）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。推測した画面の部品は testkit.tsx の S1〜S4。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  acceptButton, accepted, ackButton, acked, backToList, band, cancelled, deferred, detailBody, detailReads, json, listHeading, main, meRef, nav, nq1Heading, numberOf, openList, openRequest, otherDietitian,
  p1, p1b, p3, patientBody, posts, pressOpen, problem, req, requestRow, serve, settle, text, type Req, type Who, type World,
} from './testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const reread = () => screen.getByRole('button', { name: '読み直す' })
const voided = (over: Partial<Req> = {}): Partial<Req> => ({ acceptance: accepted(), cancellation: cancelled(), ...over })
const wrongPatientText = 'この依頼は、開いている患者のものではないため表示していません。栄養指導の一覧に戻り、開き直してください。'
const wrongRequestText = '開いた依頼と違う依頼が届いたため、表示していません。'

/** 画面が変わらないことを見るための写し（札・ボタン・知らせ・中身とフォーカス）。 */
const snapshot = () => ({ html: main().innerHTML, focus: document.activeElement })
function expectUnchanged(before: ReturnType<typeof snapshot>) {
  expect(main().innerHTML).toBe(before.html)
  expect(document.activeElement).toBe(before.focus)
}
/** F2（患者の検索）で、別の患者を開く。 */
async function openPatientByF2(who: Who) {
  fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F2' })
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(who) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(who)}`) }), { key: 'Enter' })
  await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(who.name))
}

describe('REQ-412-3・4・HZ-001 一覧から依頼を開く（14.4・14.5）', () => {
  it('患者を開けてから依頼を読み、見出しに患者、箱に札・医師・日時・3つの欄の全文を出す。左の列には［栄養指導］が患者を開いた後だけ出て、［栄養指導の依頼］は出ない（#1126 で置き換え。nutrition-records.md 15.1）', async () => {
    const r = req('r-1', p1, { purpose: '架空の目的\n2行目', cautions: '' })
    const calls = serve({ requests: [r, req('r-2', p1b)] })
    await openList()
    expect(within(nav()).queryByRole('button', { name: '栄養指導' })).toBeNull()
    expect(detailReads(calls)).toEqual([])
    await openRequest(r)
    const patientAt = calls.findIndex((c) => c.path === '/api/patients/p-1')
    const detailAt = calls.findIndex((c) => c.path === '/api/nutrition-requests/r-1')
    expect(patientAt).toBeGreaterThanOrEqual(0)
    expect(detailAt).toBeGreaterThan(patientAt)
    expect(detailReads(calls)).toHaveLength(1)
    expect((await nq1Heading(p1)).textContent).toContain('試験 春子')
    for (const t of ['引き受け待ち', '架空 一郎', '10:05', 'まだいません', '架空の目的\n2行目', 'r-1 の指導', '記載なし', '10:25', '引き受けは取り消せません。引き受けた後も、記録するまで一覧に残ります。']) expect(text()).toContain(t)
    expect(text()).not.toContain('r-2')
    expect(within(nav()).getAllByRole('button', { name: '栄養指導' })).toHaveLength(1)
    expect(within(nav()).queryByRole('button', { name: '栄養指導の依頼' })).toBeNull()
  })

  it('患者を開けなかったときは、依頼を読まず、依頼の画面も出さない', async () => {
    const calls = serve({ requests: [req('r-1', p1)], patient: () => json({ status: 500 }, 500) })
    await openList()
    pressOpen(p1)
    await waitFor(() => expect(calls.some((c) => c.path === '/api/patients/p-1')).toBe(true))
    await settle()
    expect(detailReads(calls)).toEqual([])
    expect(screen.queryByRole('heading', { name: /^栄養指導の依頼/ })).toBeNull()
  })

  it('V-20（画面の側。実際の設定の API は 7.6 の試験）開く理由を求める設定でも一覧は開き、理由は1回だけ聞いて accessReason にそのまま渡し、中身が出る', async () => {
    const r = req('r-1', p1, { encounter: null })
    const calls = serve({ requests: [r], patient: (_w, q) => (q.has('accessReason') ? undefined : problem(403, 'access-reason-required')), detail: () => undefined })
    await openList()
    pressOpen(p1)
    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    expect(detailReads(calls)).toEqual([])
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))
    await nq1Heading(p1)
    await waitFor(() => expect(text()).toContain('r-1 の目的'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(detailReads(calls).map((c) => c.query.get('accessReason'))).toEqual(['other'])
    fireEvent.click(reread())
    await waitFor(() => expect(detailReads(calls)).toHaveLength(2))
    expect(detailReads(calls)[1]!.query.get('accessReason')).toBe('other')
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('一覧に戻ると開いた依頼を捨てる。別の患者を開くと、前の患者の依頼の画面も中身も残らない（左の列の［栄養指導］は、開いている患者のものとして残る）', async () => {
    const r = req('r-1', p1)
    serve({ requests: [r, req('r-2', p1b)] })
    await openList()
    await openRequest(r)
    await openPatientByF2(p3)
    expect(screen.queryByRole('heading', { name: /^栄養指導の依頼/ })).toBeNull()
    expect(within(nav()).getAllByRole('button', { name: '栄養指導' })).toHaveLength(1)
    expect(document.body.textContent).not.toContain('r-1 の目的')
    expect(acceptButton()).toBeNull()
  })
})

describe('REQ-412-3・HZ-007・HZ-510 V-21 別の患者・別の依頼の中身と結果を出さない（14.4）', () => {
  it('V-21(a) 応答の patientId が開いている患者と違えば、中身も操作も出さず、決めた文を出す', async () => {
    serve({ requests: [req('r-1', p1)], detail: () => json(detailBody(req('r-1', p1), { patientId: 'p-2', purpose: '別の患者の目的' })) })
    await openList()
    pressOpen(p1)
    expect(await screen.findByText(wrongPatientText)).toBeTruthy()
    expect(document.body.textContent).not.toContain('別の患者の目的')
    expect(acceptButton()).toBeNull()
  })

  it('V-21(b) P1 の依頼の応答が遅れ、その間に P1′（同じ読み）の依頼を開いたら、後から届いた P1 の中身を出さない', async () => {
    const [a, b] = [req('r-1', p1), req('r-2', p1b)]
    const slow = deferred()
    serve({ requests: [a, b], detail: (id) => (id === 'r-1' ? slow.promise : undefined) })
    await openList()
    pressOpen(p1)
    await nq1Heading(p1)
    expect(text()).toContain('依頼を読み込んでいます…')
    await backToList()
    await openRequest(b)
    const before = snapshot()
    await slow.resolve(json(detailBody(a)))
    expectUnchanged(before)
    expect(text()).toContain('r-2 の目的')
    expect(text()).not.toContain('r-1 の目的')
  })

  it('V-21(c) 依頼を開いたまま F2 で別の患者を開き、遅れた読み直しの応答が届いても、依頼の画面は閉じたまま', async () => {
    const a = req('r-1', p1)
    const slow = deferred()
    serve({ requests: [a], detail: (_id, n) => (n === 2 ? slow.promise : undefined) })
    await openList()
    await openRequest(a)
    fireEvent.click(reread())
    await openPatientByF2(p3)
    await slow.resolve(json(detailBody(a)))
    expect(document.body.textContent).not.toContain('r-1 の目的')
    expect(screen.queryByRole('heading', { name: /^栄養指導の依頼/ })).toBeNull()
    expect(acceptButton()).toBeNull()
  })

  const lateAccepts: [string, () => Response][] = [
    ['成功', () => json({ nutritionRequestId: 'r-1', versionId: 'v-r-1', acceptedAt: '2026-12-12T01:32:00Z' })],
    ['別の職員が先の 409', () => problem(409, 'nutrition-request-already-accepted', { acceptedBy: otherDietitian, acceptedAt: '2026-12-12T01:31:00Z' })],
    ['照合の 409', () => problem(409, 'nutrition-request-context-mismatch')],
    ['500', () => json({ status: 500 }, 500)],
  ]
  it.each(lateAccepts)('V-21(d) P1 の引き受けの応答（%s）が、P1′ の依頼を開いた後に届いても、P1′ の札・ボタン・知らせ・フォーカスが変わらない', async (_n, late) => {
    const [a, b] = [req('r-1', p1), req('r-2', p1b)]
    const slow = deferred()
    serve({ requests: [a, b], accept: (id) => (id === 'r-1' ? slow.promise : undefined) })
    await openList()
    await openRequest(a)
    fireEvent.click(acceptButton()!)
    await backToList()
    await openRequest(b)
    const before = snapshot()
    await slow.resolve(late())
    expectUnchanged(before)
    expect(text()).toContain('引き受け待ち')
    expect(acceptButton()!.disabled).toBe(false)
    expect(document.body.textContent).not.toContain('依頼を引き受けました')
  })

  const lateAcks: [string, () => Response][] = [
    ['成功', () => json({ nutritionRequestId: 'r-1', ...acked(meRef) })],
    ['照合の 409', () => problem(409, 'nutrition-request-context-mismatch')],
    ['500', () => json({ status: 500 }, 500)],
  ]
  it.each(lateAcks)('V-21(e) P1 の取消の確かめの応答（%s）が、P1′ の依頼を開いた後に届いても、P1′ の画面が変わらない', async (_n, late) => {
    const [a, b] = [req('r-1', p1, voided()), req('r-2', p1b, voided())]
    const slow = deferred()
    const calls = serve({ requests: [a, b], ack: (id) => (id === 'r-1' ? slow.promise : undefined) })
    await openList()
    await openRequest(a)
    fireEvent.click(ackButton()!)
    fireEvent.click(within(await screen.findByRole('dialog', { name: '取消を確かめたと記録する' })).getByRole('button', { name: '確かめたと記録する' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    // 窓が開いている間は画面を移れないが、移れてしまった場合に当てる：枠の側の操作（左の列）で一覧に戻り、別の患者の依頼を開く
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先', hidden: true })).getByRole('button', { name: /^栄養指導の一覧/, hidden: true }))
    if (screen.queryByRole('dialog') !== null) return expect(posts(calls)).toHaveLength(1) // 移れない作り（窓が残る）なら、応答が別の依頼に当たる道はない
    await listHeading()
    await openRequest(b)
    const before = snapshot()
    await slow.resolve(late())
    expectUnchanged(before)
    expect(text()).toContain('取消（確かめ待ち）')
    expect(ackButton()!.disabled).toBe(false)
  })

  it('V-21(f) 同じ患者の依頼 A の応答が、依頼 B を開いた後に届いても、A の中身を出さない', async () => {
    const [a, b] = [req('r-A', p1, { purpose: 'Aの目的', requestedBy: { staffId: 'd-9', displayName: '架空 九郎' } }), req('r-B', p1, { purpose: 'Bの目的' })]
    const slow = deferred()
    serve({ requests: [a, b], detail: (id) => (id === 'r-A' ? slow.promise : undefined) })
    await openList()
    pressOpen(p1, 'Aの目的')
    await nq1Heading(p1)
    await backToList()
    pressOpen(p1, 'Bの目的')
    await waitFor(() => expect(text()).toContain('Bの目的'))
    await screen.findByRole('button', { name: '依頼を引き受ける' })
    await settle()
    const before = snapshot()
    await slow.resolve(json(detailBody(a)))
    expectUnchanged(before)
    expect(text()).not.toContain('Aの目的')
    expect(text()).not.toContain('架空 九郎')
  })

  it('V-21(g) 患者は合うが nutritionRequestId が開いた依頼と違えば、中身も操作も出さず、決めた文を出す', async () => {
    const a = req('r-1', p1)
    serve({ requests: [a], detail: () => json(detailBody(a, { nutritionRequestId: 'r-9', purpose: '別の依頼の目的' })) })
    await openList()
    pressOpen(p1)
    expect(await screen.findByText(new RegExp(wrongRequestText))).toBeTruthy()
    expect(document.body.textContent).not.toContain('別の依頼の目的')
    expect(acceptButton()).toBeNull()
  })

  it('14.4 の5：引き受けを送る前に頼んだ読みの応答が、引き受けの後に届いても使わない（札が「引き受け待ち」に戻らない）', async () => {
    const a = req('r-1', p1)
    const slow = deferred()
    const old = detailBody(a)
    const calls = serve({ requests: [a], detail: (_id, n) => (n === 2 ? slow.promise : undefined) })
    await openList()
    await openRequest(a)
    fireEvent.click(reread())
    await waitFor(() => expect(detailReads(calls)).toHaveLength(2))
    const b = acceptButton()
    if (b === null || b.disabled) return expect(posts(calls)).toEqual([]) // 読み直しの間は引き受けられない作りなら、この順は起きない
    fireEvent.click(b)
    await screen.findByText(/依頼を引き受けました/)
    await slow.resolve(json(old))
    expect(text()).toContain('引き受け済み（記録なし）')
    expect(text()).not.toContain('引き受け待ち')
    expect(acceptButton()).toBeNull()
  })

  // 種 752 を固定した乱数の順で、4つの依頼（3人の患者。同じ患者の2つを含む）を開く・引き受ける・読み直す・遅れた応答を返すを並べる（design-and-verification.md 3.5）
  it('V-21・V-23（一覧と NQ1 だけ）種752：開く・引き受ける・遅れた応答の順をどう入れ替えても、出ている依頼は開いた依頼で、送る患者・版はその依頼のもの、完了の知らせは引き受けた依頼にだけ出る', async () => {
    let seed = 752
    const rnd = (n: number) => {
      seed = (seed * 1103515245 + 12345) % 2147483648
      return Math.floor((seed / 2147483648) * n)
    }
    const all = [req('r-A', p1, { purpose: '目的A' }), req('r-B', p1, { purpose: '目的B' }), req('r-C', p1b, { purpose: '目的C' }), req('r-D', p3, { purpose: '目的D' })]
    const waiting: { resolve: (r: Response) => Promise<void>; body: () => Response }[] = []
    const w: World = {
      requests: all,
      accept: (id) => {
        const r = all.find((x) => x.id === id)!
        r.acceptance = accepted(meRef, '2026-12-12T01:32:00Z')
        const d = deferred()
        waiting.push({ resolve: d.resolve, body: () => json({ nutritionRequestId: id, versionId: r.versionId, acceptedAt: '2026-12-12T01:32:00Z' }) })
        return d.promise
      },
    }
    const calls = serve(w)
    await openList()
    const log: string[] = []
    for (let step = 0; step < 30; step += 1) {
      const r = all[rnd(all.length)]!
      log.push(`開く ${r.id}`)
      pressOpen(r.who, r.purpose)
      await nq1Heading(r.who)
      await waitFor(() => expect(text(), log.join('→')).toContain(r.purpose))
      const op = rnd(3)
      if (op === 0 && acceptButton() !== null) {
        log.push('引き受ける')
        fireEvent.click(acceptButton()!)
        await waitFor(() => expect(posts(calls).at(-1)!.path, log.join('→')).toBe(`/api/nutrition-requests/${r.id}/accept`))
        expect(posts(calls).at(-1)!.body, log.join('→')).toMatchObject({ patientId: r.who.patientId, expectedVersionId: r.versionId })
      } else if (op === 1 && waiting.length > 0) {
        log.push('前の応答が届く')
        const i = rnd(waiting.length)
        const [d] = waiting.splice(i, 1)
        await d!.resolve(d!.body())
        // この回では引き受けを押していないので、完了の知らせは出ない
        expect(text(), log.join('→')).not.toContain('依頼を引き受けました')
      } else await settle()
      expect(text(), log.join('→')).toContain(r.purpose)
      for (const o of all.filter((x) => x !== r)) expect(text(), log.join('→')).not.toContain(o.purpose)
      expect(screen.getByRole('region', { name: '開いている患者' }).textContent, log.join('→')).toContain(r.who.name)
      await backToList()
    }
    // 引き受けは依頼ごとに1回まで（二重に送らない）
    const ids = posts(calls).map((c) => c.path)
    expect(new Set(ids).size, log.join('→')).toBe(ids.length)
    expect(ids.length, log.join('→')).toBeGreaterThan(0)
  })
})

describe('REQ-412-2・3 引き受ける（14.5）', () => {
  it('REQ-412-3 開いている患者・表示した版を送り、完了の知らせ・札・引き受けた人と日時を出し、ボタンを消す。V-24（引き受けた後のフォーカス）body でなく知らせにある', async () => {
    const r = req('r-1', p1)
    const calls = serve({ requests: [r] })
    await openList()
    await openRequest(r)
    fireEvent.click(acceptButton()!)
    await screen.findByText(/依頼を引き受けました（10:32）。/)
    expect(posts(calls)).toHaveLength(1)
    expect(posts(calls)[0]!.path).toBe('/api/nutrition-requests/r-1/accept')
    const { requestId, ...rest } = posts(calls)[0]!.body!
    expect(typeof requestId).toBe('string')
    expect(rest).toEqual({ patientId: 'p-1', expectedVersionId: 'v-r-1' })
    expect(text()).toContain('引き受け済み（記録なし）')
    expect(text()).toContain(meRef.displayName)
    expect(text()).not.toContain('まだいません')
    expect(acceptButton()).toBeNull()
    await waitFor(() => expect(document.activeElement?.textContent).toContain('依頼を引き受けました'))
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement).not.toBe(main())
  })

  it('V-24（開いた直後）フォーカスは見出しにあり、続けて Enter を押しても引き受けない', async () => {
    const r = req('r-1', p1)
    const calls = serve({ requests: [r] })
    await openList()
    fireEvent.click(requestRow(p1))
    fireEvent.click(within(band()).getByRole('button', { name: '患者を開いて依頼を見る' }))
    const h = await nq1Heading(p1)
    await screen.findByRole('button', { name: '依頼を引き受ける' })
    await waitFor(() => expect(document.activeElement).toBe(h))
    fireEvent.keyDown(h, { key: 'Enter' })
    fireEvent.keyUp(h, { key: 'Enter' })
    await settle()
    expect(posts(calls)).toEqual([])
  })

  it('二度押し：送っている間は押せず、2回送らない', async () => {
    const r = req('r-1', p1)
    const slow = deferred()
    const calls = serve({ requests: [r], accept: () => slow.promise })
    await openList()
    await openRequest(r)
    const b = acceptButton()!
    act(() => {
      b.click()
      b.click()
    })
    await settle()
    expect(posts(calls)).toHaveLength(1)
    expect(acceptButton()?.disabled ?? true).toBe(true)
    r.acceptance = accepted(meRef, '2026-12-12T01:32:00Z')
    await slow.resolve(json({ nutritionRequestId: 'r-1', versionId: 'v-r-1', acceptedAt: '2026-12-12T01:32:00Z' }))
    await screen.findByText(/依頼を引き受けました（10:32）。/)
  })

  it.each([
    ['別の職員', otherDietitian, '別の職員（架空 養太）が先に引き受けました（10:31）。'],
    ['自分', meRef, 'この依頼は、あなたが先に引き受けています（10:31）。'],
  ])('409 already-accepted（%s）：誰がいつ引き受けたかを出し、読み直した内容にする。完了とは出さない', async (_n, by, message) => {
    const r = req('r-1', p1)
    const calls = serve({
      requests: [r],
      accept: () => {
        r.acceptance = accepted(by, '2026-12-12T01:31:00Z')
        return problem(409, 'nutrition-request-already-accepted', { ...r.acceptance })
      },
    })
    await openList()
    await openRequest(r)
    fireEvent.click(acceptButton()!)
    await waitFor(() => expect(text()).toContain(message))
    await waitFor(() => expect(text()).toContain('引き受け済み（記録なし）'))
    expect(detailReads(calls)).toHaveLength(2)
    expect(acceptButton()).toBeNull()
    expect(text()).not.toContain('依頼を引き受けました')
  })

  it('V-33 409 not-current の後の読み直しで、引き受けなしの取消なら、札は「取消」だけで「確かめ待ち」と出さず、操作のボタンをどちらも出さない', async () => {
    const r = req('r-1', p1)
    serve({
      requests: [r],
      accept: () => {
        r.cancellation = cancelled('mixup', '2026-12-12T01:28:00Z')
        return problem(409, 'nutrition-request-not-current')
      },
    })
    await openList()
    await openRequest(r)
    fireEvent.click(acceptButton()!)
    await waitFor(() => expect(text()).toContain('この依頼は、表示した後に変わりました。最新の内容を確かめてください。'))
    await waitFor(() => expect(text()).toContain('この依頼は取り消されています。この依頼の内容で指導しないでください。'))
    expect(text()).toContain('取消')
    expect(text()).not.toContain('確かめ待ち')
    expect(text()).not.toContain('r-1 の目的')
    expect(acceptButton()).toBeNull()
    expect(ackButton()).toBeNull()
  })

  it('409 context-mismatch：中身を消し、一覧に戻って開き直すよう書く', async () => {
    const r = req('r-1', p1)
    serve({ requests: [r], accept: () => problem(409, 'nutrition-request-context-mismatch') })
    await openList()
    await openRequest(r)
    fireEvent.click(acceptButton()!)
    expect(await screen.findByText(wrongPatientText)).toBeTruthy()
    expect(text()).not.toContain('r-1 の目的')
    expect(acceptButton()).toBeNull()
  })

  it.each([
    ['通信の失敗', () => Promise.reject(new TypeError('network'))],
    ['500', () => json({ status: 500 }, 500)],
  ])('途中で止まった（%s）：引き受けたと出さず、読み直して状態を見るよう書く。読み直すと引き受け済みだと分かる', async (_n, fail) => {
    const r = req('r-1', p1)
    serve({
      requests: [r],
      accept: () => {
        r.acceptance = accepted(meRef, '2026-12-12T01:32:00Z') // サーバーでは終わっていたが、応答が届かなかった
        return fail()
      },
    })
    await openList()
    await openRequest(r)
    fireEvent.click(acceptButton()!)
    await waitFor(() => expect(text()).toContain('引き受けたか確かめられませんでした。［読み直す］を押して、状態を見てください。'))
    expect(text()).not.toContain('依頼を引き受けました')
    fireEvent.click(reread())
    await waitFor(() => expect(text()).toContain('引き受け済み（記録なし）'))
    expect(acceptButton()).toBeNull()
  })
})

describe('REQ-412-2・HZ-512・HZ-516 読めないとき（14.8）', () => {
  it('404：見つからないことを書き、操作を出さない', async () => {
    serve({ requests: [req('r-1', p1)], detail: () => problem(404, 'not-found') })
    await openList()
    pressOpen(p1)
    await waitFor(() => expect(text()).toContain('この依頼は見つかりませんでした。一覧を読み直してください。'))
    expect(acceptButton()).toBeNull()
  })

  it('最初の読みの失敗：中身がないことを「記載なし」と出さず、［読み直す］で読める', async () => {
    serve({ requests: [req('r-1', p1)], detail: (_id, n) => (n === 1 ? json({ status: 500 }, 500) : undefined) })
    await openList()
    pressOpen(p1)
    await nq1Heading(p1)
    await waitFor(() => expect(text()).not.toContain('依頼を読み込んでいます…'))
    expect(text()).not.toContain('記載なし')
    expect(text()).not.toContain('まだいません')
    expect(acceptButton()?.disabled ?? true).toBe(true)
    fireEvent.click(reread())
    await waitFor(() => expect(text()).toContain('r-1 の目的'))
    expect(acceptButton()!.disabled).toBe(false)
  })

  it('読み直しの失敗：前の内容は残すが、［依頼を引き受ける］を押せなくする（取消されているかもしれないため）', async () => {
    const calls = serve({ requests: [req('r-1', p1)], detail: (_id, n) => (n === 2 ? json({ status: 500 }, 500) : undefined) })
    await openList()
    await openRequest(req('r-1', p1))
    fireEvent.click(reread())
    await waitFor(() => expect(detailReads(calls)).toHaveLength(2))
    await waitFor(() => expect(acceptButton()?.disabled ?? true).toBe(true))
    await settle()
    expect(acceptButton()?.disabled ?? true).toBe(true)
    expect(text()).toContain('r-1 の目的')
    fireEvent.click(reread())
    await waitFor(() => expect(acceptButton()!.disabled).toBe(false))
  })
})

describe('REQ-412-2・HZ-516 取消した依頼（14.5）', () => {
  const ackDialog = () => screen.findByRole('dialog', { name: '取消を確かめたと記録する' })
  const colleagueWarning = 'この依頼を引き受けたのは、別の職員（架空 養太）です。その職員の一覧からも出なくなります。取消をその職員に伝えてから記録してください。'

  it.each([
    ['自分', meRef, false],
    ['別の職員', otherDietitian, true],
  ])('V-25 引き受けた後に取消（引き受けたのが%s）：注意を先に出し、内容は畳み、引き受けるボタンはない。別の職員のときだけ窓に注意が出る', async (_n, by, warned) => {
    const r = req('r-1', p1, voided({ acceptance: accepted(by) }))
    const calls = serve({ requests: [r] })
    await openList()
    await openRequest(r)
    const t = text()
    for (const s of ['この依頼は取り消されています。この依頼の内容で指導しないでください。', '取消（確かめ待ち）', '架空 一郎', '16:20', '取り違え']) expect(t).toContain(s)
    expect(t).not.toContain('r-1 の目的')
    expect(t).not.toContain('r-1 の注意')
    expect(acceptButton()).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '取り消された内容を見る' }))
    await waitFor(() => expect(text()).toContain('r-1 の目的'))
    fireEvent.click(ackButton()!)
    const d = await ackDialog()
    for (const s of ['0000101', '試験 春子', '架空 一郎', by.displayName, '16:20', '取り違え']) expect(d.textContent).toContain(s)
    expect(d.textContent.includes(colleagueWarning)).toBe(warned)
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toEqual([])
    expect(text()).toContain('取消（確かめ待ち）')
  })

  it.each([
    ['今の職員', meRef, '10:28', '取消を確かめたと記録しました（10:28）。'],
    ['別の職員', otherDietitian, '10:20', 'この取消は、別の職員（架空 養太）が先に確かめたと記録しています（10:20）。'],
  ])('V-32・V-24（取消を確かめた後のフォーカス）200 の ackedBy が%s：応答の人と時刻を出し、札が「取消（確かめ済み）」になり、ボタンが消え、フォーカスは知らせにある', async (_n, by, at, message) => {
    const r = req('r-1', p1, voided())
    const calls = serve({
      requests: [r],
      ack: () => {
        r.ack = acked(by, `2026-12-12T01:${at.slice(3)}:00Z`)
        return json({ nutritionRequestId: 'r-1', ...r.ack })
      },
    })
    await openList()
    await openRequest(r)
    fireEvent.click(ackButton()!)
    fireEvent.click(within(await ackDialog()).getByRole('button', { name: '確かめたと記録する' }))
    await waitFor(() => expect(text()).toContain(message))
    expect(posts(calls)).toHaveLength(1)
    expect(posts(calls)[0]!.path).toBe('/api/nutrition-requests/r-1/cancellation-acknowledgements')
    const { requestId, ...rest } = posts(calls)[0]!.body!
    expect(typeof requestId).toBe('string')
    expect(rest).toEqual({ patientId: 'p-1' })
    expect(text()).toContain('取消（確かめ済み）')
    expect(text()).not.toContain('確かめ待ち')
    expect(ackButton()).toBeNull()
    if (by !== meRef) expect(text()).not.toContain('取消を確かめたと記録しました')
    await waitFor(() => expect(document.activeElement?.textContent).toContain(message))
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement).not.toBe(main())
  })

  it('確かめの途中で通信が切れた：記録したと出さず、読み直すよう書く', async () => {
    const r = req('r-1', p1, voided())
    serve({ requests: [r], ack: () => Promise.reject(new TypeError('network')) })
    await openList()
    await openRequest(r)
    fireEvent.click(ackButton()!)
    fireEvent.click(within(await ackDialog()).getByRole('button', { name: '確かめたと記録する' }))
    await waitFor(() => expect(document.body.textContent).toContain('記録できたか確かめられませんでした。［読み直す］を押して、状態を見てください。'))
    expect(document.body.textContent).not.toContain('取消を確かめたと記録しました')
    expect(document.body.textContent).not.toContain('取消（確かめ済み）')
  })

  it('HZ-535 取消の理由が応答に入ってしまっても、画面のどこにも出さない（別の患者のことが書かれうるため）', async () => {
    const r = req('r-1', p1, voided())
    serve({ requests: [r], detail: () => json(detailBody(r, { cancellation: { ...r.cancellation, reason: '架空の理由の文' }, cancelReason: '架空の理由の文' })) })
    await openList()
    await openRequest(r)
    fireEvent.click(screen.getByRole('button', { name: '取り消された内容を見る' }))
    fireEvent.click(ackButton()!)
    await ackDialog()
    expect(document.body.textContent).not.toContain('架空の理由の文')
  })
})

describe('REQ-412-2 NQ1 の札（14.7。records を持つ応答）', () => {
  it.each<[string, Partial<Req>]>([
    ['引き受け待ち', {}],
    ['引き受け済み（記録なし）', { acceptance: accepted() }],
    ['引き受け済み（記録中）', { acceptance: accepted(), recordState: 'drafting' }],
    ['記録あり（2件）', { acceptance: accepted(), recordState: 'finalized', finalizedCount: 2 }],
    ['取消（確かめ待ち）', { acceptance: accepted(), cancellation: cancelled() }],
    ['取消（確かめ済み）', { acceptance: accepted(), cancellation: cancelled(), ack: acked(otherDietitian) }],
  ])('%s', async (label, over) => {
    const r = req('r-1', p1, over)
    serve({ requests: [r], patient: (w) => json(patientBody(w)) })
    await openList()
    await openRequest(r)
    expect(text()).toContain(label)
    if (r.ack !== null) for (const s of ['架空 養太', '10:20']) expect(text()).toContain(s)
    expect(acceptButton() !== null).toBe(label === '引き受け待ち')
    expect(ackButton() !== null).toBe(label === '取消（確かめ待ち）')
  })
})
