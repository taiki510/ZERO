// #752（リスクA）の受入テスト：管理栄養士の「栄養指導の一覧」（NW1。docs/specs/lab-orders-and-nutrition-requests.md 14.3・14.7・14.8・14.11）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。推測した画面の部品は testkit.tsx の S1〜S4。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  accepted, acked, appointment, band, cancelled, deferred, dietitian, doctor, filters, json, listBody, listHeading, listReads, meRef, nav, numberOf, nurse, openList, otherDietitian, otherDoctor,
  p1, p1b, p3, extra, physicianViewer, pressOpen, nq1Heading, backToList, posts, reload, req, requestRow, rowWith, rows, serve, settle, show, text, type Req, type World,
} from './testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const start = new Date('2026-12-12T01:25:00Z')
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(start)
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const flipVisible = () =>
  act(async () => {
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
    document.dispatchEvent(new Event('visibilitychange'))
  })
const later = (ms: number) => vi.setSystemTime(new Date(Date.now() + ms))
const legacyBlank = '\u00A0\u200B\u3000\n'

describe('REQ-412-2・HZ-512 一覧を最初に見る（14.3）', () => {
  it('管理栄養士はログインの直後に一覧が出て、左の列で予約一覧の上にある。読みに date を送らず、件数・今日の日付（曜日つき）・時点・説明が出る', async () => {
    const calls = serve({
      requests: [
        req('r-1', p1),
        req('r-2', p1b, { acceptance: accepted() }),
        req('r-3', p3, { acceptance: accepted(), recordState: 'drafting' }),
        req('r-4', extra(4), { acceptance: accepted(), recordState: 'finalized', finalizedCount: 1 }),
        req('r-5', extra(5), { acceptance: accepted(), cancellation: cancelled() }),
        req('r-6', extra(6), { acceptance: accepted(), cancellation: cancelled(), ack: acked() }),
      ],
      appointments: [appointment('a-1', p1, '10:40')],
    })
    await openList()
    const names = within(nav()).getAllByRole('button').map((b) => b.textContent)
    const at = names.findIndex((n) => n.startsWith('栄養指導の一覧'))
    expect(at).toBeGreaterThanOrEqual(0)
    expect(at).toBeLessThan(names.findIndex((n) => n.startsWith('予約一覧')))
    expect(listReads(calls)).toHaveLength(1)
    expect([...listReads(calls)[0]!.query.keys()]).toEqual([])
    expect(text()).toContain('2026/12/12（土）')
    expect(text()).toContain('引き受け待ち 1件')
    expect(text()).toContain('記録がまだ 2件')
    expect(text()).toContain('取消の確かめ待ち 1件')
    expect(text()).toContain('予約 1件')
    expect(text()).toContain('10:25 時点の内容')
    expect(text()).toContain('依頼は、日を限らずに出ます。予約は本日の分です。')
  })

  it.each([['看護師', nurse], ['医師', physicianViewer]])('%s には行き先を出さず、一覧を読まない（読むだけで患者ごとの閲覧の記録が残るため）', async (_n, session) => {
    const calls = serve({ requests: [req('r-1', p1)] })
    show(session)
    // 左の列が出そろうまで待つ（まだ描かれていないのを「出ない」と数えない）
    await within(nav()).findByRole('button', { name: '受付一覧' })
    await settle()
    expect(within(nav()).queryByRole('button', { name: /栄養指導の(一覧|依頼)/ })).toBeNull()
    expect(listReads(calls)).toEqual([])
  })
})

describe('REQ-412-3・HZ-001・HZ-010 行の見分け（14.3 の列）', () => {
  it('同じ読みの2人（P1 と P1′）の行を、患者ID・氏名・カナ・生年月日（満年齢）・性別・印で見分けられ、選んだ行の帯にも同じ患者が出る', async () => {
    serve({ requests: [req('r-1', p1), req('r-2', p1b, { requestedBy: otherDoctor })] })
    await openList()
    const a = requestRow(p1).textContent
    const b = requestRow(p1b).textContent
    for (const t of ['0000101', '試験 春子', 'シケン ハルコ', '1958/03/14', '68歳', '女', '同じ読みの患者あり', '同一人物の疑い', '架空 一郎']) expect(a).toContain(t)
    for (const t of ['0000102', '試験 晴子', 'シケン ハルコ', '1961/07/02', '65歳', '女', '同じ読みの患者あり', '架空 二郎']) expect(b).toContain(t)
    expect(b).not.toContain('同一人物の疑い')
    fireEvent.click(requestRow(p1b))
    expect(requestRow(p1b).textContent).toContain('選択中')
    expect(requestRow(p1).textContent).not.toContain('選択中')
    for (const t of ['0000102', '試験 晴子', 'シケン ハルコ', '1961/07/02', '65歳', '女', '架空 二郎']) expect(band().textContent).toContain(t)
    expect(band().textContent).not.toContain('0000101')
  })

  it('予約の行と依頼の行を1行にまとめず、予約の行は時刻と［患者を開く］、依頼の行は［患者を開いて依頼を見る］を出す', async () => {
    serve({ requests: [req('r-1', p1)], appointments: [appointment('a-1', p1, '10:40')] })
    await openList()
    expect(rows()).toHaveLength(2)
    fireEvent.click(rowWith('予約 10:40'))
    expect(within(band()).getByRole('button', { name: '患者を開く' })).toBeTruthy()
    expect(within(band()).queryByRole('button', { name: '患者を開いて依頼を見る' })).toBeNull()
    fireEvent.click(requestRow(p1))
    expect(within(band()).getByRole('button', { name: '患者を開いて依頼を見る' })).toBeTruthy()
  })

  it('一覧には、引き受ける操作・取消を確かめる操作を、どの行を選んでも置かない（患者を開いた画面からだけ）', async () => {
    const calls = serve({ requests: [req('r-1', p1), req('r-2', p1b, { acceptance: accepted(), cancellation: cancelled() })] })
    await openList()
    for (const who of [p1, p1b]) {
      fireEvent.click(requestRow(who))
      expect(screen.queryByRole('button', { name: /引き受ける/ })).toBeNull()
      expect(screen.queryByRole('button', { name: /確かめたと記録/ })).toBeNull()
    }
    expect(posts(calls)).toEqual([])
  })
})

describe('REQ-412-4・HZ-536 依頼の内容の見分け（14.3）', () => {
  it('V-19 中身を除いた行は開いて見るよう書き、「記載なし」と書かない。医師が書かなかった欄・見える文字のない欄は「記載なし」', async () => {
    serve({
      requests: [
        req('r-1', p1, { encounter: null }),
        req('r-2', p1b, { purpose: '架空の目的だけ', requestedGuidance: '', cautions: legacyBlank }),
        req('r-3', p3, { purpose: legacyBlank }),
      ],
    })
    await openList()
    const withheld = requestRow(p1).textContent
    expect(withheld).toContain('内容は、依頼を開いて見てください（本日の受付がないため、ここには出しません）')
    expect(withheld).toContain('本日の受付なし')
    expect(withheld).not.toContain('記載なし')
    const written = requestRow(p1b).textContent.replace(/\s+/g, '')
    expect(written).toContain('目的：架空の目的だけ')
    expect(written).toContain('指導：記載なし')
    expect(written).toContain('注意：記載なし')
    const blank = requestRow(p3).textContent.replace(/\s+/g, '')
    expect(blank).toContain('目的：記載なし')
    expect(blank).toContain('指導：r-3の指導')
  })

  it('HZ-516 取消した依頼の行は、応答に中身があっても出さず、取消の日時と「この依頼で指導しないでください」を出す', async () => {
    const w: World = { requests: [req('r-1', p1, { acceptance: accepted(), cancellation: cancelled() })] }
    serve({
      ...w,
      list: () => {
        const b = listBody(w)
        // 応答に中身が入ってしまっても、画面が出さない
        return json({ ...b, requests: (b.requests as Record<string, unknown>[]).map((r) => ({ ...r, purpose: '出てはいけない目的', requestedGuidance: '出てはいけない指導', cautions: '出てはいけない注意' })) })
      },
    })
    await openList()
    const t = requestRow(p1).textContent
    expect(t).toContain('12/11 16:20 に取消。この依頼で指導しないでください')
    expect(document.body.textContent).not.toContain('出てはいけない')
  })
})

describe('REQ-412-2・HZ-511・HZ-516 依頼の状態の札（14.7）', () => {
  const cases: [string, Partial<Req>, string, string[]][] = [
    ['引き受け待ち', {}, '引き受け待ち', []],
    ['引き受け済み・記録なし', { acceptance: accepted(otherDietitian) }, '引き受け済み（記録なし）', ['架空 養太', '10:10']],
    ['引き受け済み・記録中', { acceptance: accepted(otherDietitian), recordState: 'drafting' }, '引き受け済み（記録中）', ['架空 養太', '10:10']],
    ['記録あり', { acceptance: accepted(), recordState: 'finalized', finalizedCount: 2 }, '記録あり（2件）', ['10:15']],
    ['取消・確かめ待ち', { acceptance: accepted(), cancellation: cancelled() }, '取消（確かめ待ち）', []],
    ['取消・確かめ済み', { acceptance: accepted(), cancellation: cancelled(), ack: acked(otherDietitian) }, '取消（確かめ済み）', ['架空 養太', '10:20']],
    ['知らない記録の状態', { acceptance: accepted(), recordState: 'strange_state' }, '不明な状態（strange_state）', []],
  ]
  const labels = [...cases.map((c) => c[2]), '取消（確かめ待ち）']
  it.each(cases)('%s の札は1つだけで、引き受けた人・時刻などの2段目が出る', async (_n, over, label, second) => {
    serve({ requests: [req('r-1', p1, over)] })
    await openList()
    const t = requestRow(p1).textContent
    expect(t).toContain(label)
    for (const other of labels.filter((l) => l !== label)) expect(t).not.toContain(other)
    for (const s of second) expect(t).toContain(s)
    if (label.startsWith('不明')) expect(t).not.toContain('記録なし')
  })
})

describe('REQ-412-2 絞り込みと並び（14.3）', () => {
  it('件数は絞り込みによらず全体の数。［依頼］は取消を含む行の数、［予約］は予約の行だけを出す', async () => {
    serve({ requests: [req('r-1', p1), req('r-2', p1b, { acceptance: accepted(), cancellation: cancelled() })], appointments: [appointment('a-1', p3, '10:40')] })
    await openList()
    fireEvent.click(within(filters()).getByRole('button', { name: '予約（1件）' }))
    expect(rows()).toHaveLength(1)
    expect(rows()[0]!.textContent).toContain('予約 10:40')
    expect(text()).toContain('引き受け待ち 1件')
    expect(text()).toContain('取消の確かめ待ち 1件')
    fireEvent.click(within(filters()).getByRole('button', { name: '依頼（2件）' }))
    expect(rows()).toHaveLength(2)
    expect(rows().some((r) => r.textContent.includes('予約 10:40'))).toBe(false)
    fireEvent.click(within(filters()).getByRole('button', { name: 'すべて' }))
    expect(rows()).toHaveLength(3)
  })

  it('HZ-516 依頼は 取消（確かめ待ち）→引き受け待ち→引き受け済み→記録あり→取消（確かめ済み）の順で、組の中は本日の受付がある患者が先、次に確定の古い順', async () => {
    const early = '2026-12-10T01:00:00Z'
    const late = '2026-12-12T01:00:00Z'
    serve({
      requests: [
        req('acked', p1, { acceptance: accepted(), cancellation: cancelled(), ack: acked(), purpose: 'x' }),
        req('done', p1b, { acceptance: accepted(), recordState: 'finalized', finalizedCount: 1 }),
        req('taken', p3, { acceptance: accepted() }),
        req('wait-absent', extra(4), { encounter: null, finalizedAt: early }),
        req('wait-late', extra(5), { finalizedAt: late }),
        req('wait-early', extra(6), { finalizedAt: early }),
        req('void', extra(7), { acceptance: accepted(), cancellation: cancelled() }),
      ],
    })
    await openList()
    const order = rows().map((r) => [p1, p1b, p3, ...[4, 5, 6, 7].map(extra)].find((p) => r.textContent.includes(numberOf(p)))!.patientId)
    expect(order).toEqual([extra(7), extra(6), extra(5), extra(4), p3, p1b, p1].map((p) => p.patientId))
  })

  it('予約の行は時刻の順。来なかった予約（noshow）は、ほかの行と見分けられるよう「来院せず」と出す', async () => {
    serve({ requests: [], appointments: [appointment('a-2', p1b, '11:20', { appointmentStatus: 'noshow', encounter: null }), appointment('a-1', p1, '10:40')] })
    await openList()
    expect(rows().map((r) => r.textContent.match(/\d\d:\d\d/)?.[0])).toEqual(['10:40', '11:20'])
    expect(rowWith('11:20').textContent).toContain('来院せず')
    expect(rowWith('10:40').textContent).not.toContain('来院せず')
  })
})

describe('REQ-412-2・HZ-516 V-30 予約の行で、取消した依頼を有効な依頼に数えない（14.3）', () => {
  it.each([['すべて'], ['予約（5件）']])('［%s］の状態で、5人の1段目と2段目の文が決めたとおり', async (filter) => {
    const [a, b, c, d, e] = [p1, p1b, p3, extra(4), extra(5)] as const
    serve({
      requests: [
        req('a1', a, { acceptance: accepted(), cancellation: cancelled() }),
        req('b1', b, { acceptance: accepted(), cancellation: cancelled(), ack: acked() }),
        req('c1', c),
        req('c2', c, { acceptance: accepted(), cancellation: cancelled() }),
        req('d1', d, { acceptance: accepted(), recordState: 'finalized', finalizedCount: 1 }),
      ],
      appointments: [a, b, c, d, e].map((p, i) => appointment(`ap-${i}`, p, `1${i}:00`)),
    })
    await openList()
    fireEvent.click(within(filters()).getByRole('button', { name: filter }))
    const booked = (i: number) => rowWith(`予約 1${i}:00`).textContent.replace(/\s+/g, '')
    for (const i of [0, 1]) {
      expect(booked(i)).toContain('この一覧に依頼なし')
      expect(booked(i)).toContain('取消した依頼1件')
      expect(booked(i)).not.toMatch(/この一覧に依頼\d/)
    }
    expect(booked(2)).toContain('この一覧に依頼1件')
    expect(booked(2)).toContain('取消した依頼1件')
    expect(booked(2)).not.toContain('うち記録あり')
    expect(booked(3)).toContain('この一覧に依頼1件（うち記録あり1件）')
    expect(booked(3)).not.toContain('取消した依頼')
    expect(booked(4)).toContain('この一覧に依頼なし')
    expect(booked(4)).not.toContain('取消した依頼')
  })
})

describe('REQ-412-3・HZ-010・HZ-512 読み直し（14.3）', () => {
  const twoRows = (): World => ({ requests: [req('r-1', p1), req('r-2', p1b)] })
  const ways: [string, () => Promise<void> | void][] = [
    ['［一覧を読み直す］', () => void fireEvent.click(reload())],
    ['タブがまた見えたとき', () => flipVisible()],
  ]

  it.each(ways)('V-29 2件目を選び、別の依頼が先頭に増えた一覧に%sで読み直しても、選びは同じ依頼に付いたまま', async (_n, again) => {
    const w = twoRows()
    const calls = serve(w)
    await openList()
    fireEvent.click(requestRow(p1b))
    w.requests.unshift(req('r-0', p3, { acceptance: accepted(), cancellation: cancelled() }))
    later(20_000)
    await again()
    await waitFor(() => expect(rows()).toHaveLength(3))
    expect(listReads(calls)).toHaveLength(2)
    expect(requestRow(p1b).textContent).toContain('選択中')
    for (const p of [p1, p3]) expect(requestRow(p).textContent).not.toContain('選択中')
    expect(band().textContent).toContain('0000102')
  })

  it.each(ways)('V-29 選んだ依頼が%sの読み直しで消えたら、選びを外して知らせ、別の行に移さない', async (_n, again) => {
    const w = twoRows()
    serve(w)
    await openList()
    fireEvent.click(requestRow(p1))
    w.requests.shift()
    later(20_000)
    await again()
    expect(await screen.findByText(/選んでいた行は、一覧からなくなりました/)).toBeTruthy()
    expect(rows()).toHaveLength(1)
    expect(requestRow(p1b).textContent).not.toContain('選択中')
    expect(screen.queryByRole('button', { name: '患者を開いて依頼を見る' })?.hasAttribute('disabled') ?? true).toBe(true)
  })

  it('HZ-007 先に頼んだ読みが後に届いても、後に頼んだ読みの内容を上書きしない（取消された依頼が引き受け待ちに戻らない）', async () => {
    const w: World = { requests: [req('r-1', p1, { acceptance: accepted() })] }
    const slow = deferred()
    const stale = listBody(w)
    const calls = serve({ ...w, list: (n) => (n === 2 ? slow.promise : n >= 3 ? json(listBody({ requests: [{ ...w.requests[0]!, cancellation: cancelled() }], now: () => '2026-12-12T01:40:00Z' })) : undefined) })
    await openList()
    fireEvent.click(reload())
    await waitFor(() => expect(listReads(calls)).toHaveLength(2))
    // 2回目が返る前に、3回目を頼む。読んでいる間はタブの復帰で読まない作りなら、別の画面へ行って戻る
    later(20_000)
    await flipVisible()
    await settle()
    if (listReads(calls).length < 3) {
      fireEvent.click(within(nav()).getByRole('button', { name: '予約一覧' }))
      fireEvent.click(within(nav()).getByRole('button', { name: /^栄養指導の一覧/ }))
    }
    await screen.findByText(/取消（確かめ待ち）/)
    await slow.resolve(json(stale))
    expect(requestRow(p1).textContent).toContain('取消（確かめ待ち）')
    expect(text()).toContain('10:40 時点の内容')
  })

  it('NFR-012 一定の時間ごとの自動の読み直しを置かない。タブがまた見えても、前の読みから15秒たっていなければ読まない', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ shouldAdvanceTime: true })
    vi.setSystemTime(start)
    const calls = serve(twoRows())
    await openList()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000)
    })
    await flipVisible()
    await settle()
    expect(listReads(calls)).toHaveLength(1)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5 * 60_000)
    })
    expect(listReads(calls)).toHaveLength(1)
    await flipVisible()
    await waitFor(() => expect(listReads(calls)).toHaveLength(2))
  })

  it('患者の画面から戻ったときに読み直す（引き受けた後の札が一覧に出る）', async () => {
    const w = twoRows()
    const calls = serve(w)
    await openList()
    pressOpen(p1)
    await nq1Heading(p1)
    w.requests[0]!.acceptance = accepted(meRef)
    await backToList()
    await waitFor(() => expect(listReads(calls)).toHaveLength(2))
    await waitFor(() => expect(requestRow(p1).textContent).toContain('引き受け済み（記録なし）'))
  })
})

describe('REQ-412-2・HZ-512・UI-6-10 空・読めない・読み直しの失敗（14.8）', () => {
  it('依頼も予約もなければ、時点つきの文を出す', async () => {
    serve({ requests: [] })
    await openList()
    expect(text()).toContain('引き受け待ち・記録がまだの依頼はありません。本日の栄養指導の予約もありません（10:25 時点）。')
  })

  it.each([
    ['500', () => json({ status: 500 }, 500)],
    ['通信の失敗', () => Promise.reject(new TypeError('network'))],
    ['応答の形が違う', () => json({ requests: [] })],
  ])('一覧を読めない（%s）とき、0件とも「依頼はありません」とも出さず、件数は「―」。読み直せば出る', async (_n, fail) => {
    serve({ requests: [req('r-1', p1)], list: (n) => (n === 1 ? fail() : undefined) })
    show(dietitian)
    await listHeading()
    expect(await screen.findByText(/栄養指導の一覧を読み込めませんでした（依頼がないという意味ではありません）。通信を確かめて、［一覧を読み直す］を押してください。/)).toBeTruthy()
    expect(text()).not.toMatch(/[^\d]0件/)
    expect(text()).not.toContain('依頼はありません')
    expect(text()).toContain('―')
    fireEvent.click(reload())
    await waitFor(() => expect(requestRow(p1).textContent).toContain('引き受け待ち'))
  })

  it('HZ-516 読み直しに失敗したら、前の一覧を消さずに、いつの内容かを出す', async () => {
    serve({ requests: [req('r-1', p1)], list: (n) => (n === 2 ? json({ status: 500 }, 500) : undefined) })
    await openList()
    fireEvent.click(reload())
    expect(await screen.findByText(/読み直せませんでした。10:25 時点の内容です。/)).toBeTruthy()
    expect(requestRow(p1).textContent).toContain(doctor.displayName)
  })
})
