// #534 の未確認の結果の一覧（LP）と知らせ（lab-results-review.md 13.7・13.8 の LS-4・LS-7・13.9）を、偽の API で確かめる。実装者が書いた試験。
// 架空の患者・架空の検査だけを使う。P1 と P1′ は同じ読み（カナ）で生年月日の違う別の患者（HZ-010）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import { LabPendingScreen, type OpenLabReport } from './LabPendingScreen'
import { LabResultsScreen } from './LabResultsScreen'
import type { PatientDetail } from '../patients/api'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const p1 = { patientId: 'p-1', patientNumber: '0000101', name: '試験 春子', nameKana: 'シケン ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
const p1b = { ...p1, patientId: 'p-2', patientNumber: '0000102', birthDate: '1961-07-02', age: 65 }

const row = (who: typeof p1, over: Record<string, unknown> = {}) => ({
  ...who,
  reportId: `r-${who.patientId}`,
  linkNo: 1,
  itemNames: 'HbA1c・空腹時血糖',
  collectedOn: '2026-12-10',
  reportedOn: '2026-12-11',
  sourceName: '架空検査センター',
  hasOutOfReference: true,
  hasUrgentFlag: false,
  hasAbnormalFlag: true,
  reviewState: 'pending',
  correctionState: 'none',
  blockedCorrection: null,
  pendingSince: '2026-12-11T00:30:00+00:00',
  pendingDays: 1,
  overdue: false,
  reviewer: { staffId: 'd-1', displayName: '架空 一郎' },
  reviewedByMe: false,
  ...over,
})

const unlinkNotice = {
  ...p1b,
  reportId: 'r-gone',
  linkNo: 1,
  collectedOn: '2026-12-01',
  itemNames: 'HbA1c・LDL',
  reviewedAt: '2026-12-03T01:15:00+00:00',
  unlinkedAt: '2026-12-11T07:02:00+00:00',
  unlinkedBy: { staffId: 'c-1', displayName: '架空 花子' },
  unlinkReason: '別の患者の検体だった',
  basis: 'this-report',
  nowLinkedToThisPatient: false,
  remaining: [],
}

const blockedNotice = {
  ...p1,
  reportId: 'r-blocked',
  rejectionId: 'rej-1',
  linkNo: 1,
  collectedOn: '2026-10-17',
  sourceName: '架空検査センター',
  rejectedAt: '2026-10-24T01:00:00+00:00',
  reason: 'identity-changed',
  reviewState: 'reviewed',
  reviewedByMe: true,
}

type Body = { items: unknown[]; unlinkNotices?: unknown[]; blockedCorrectionNotices?: unknown[]; highlightAfterDays?: number | null; highlightAfterDaysSource?: string }

const pending = (b: Body) => ({
  totalCount: b.items.length,
  urgentCount: 0,
  highlightAfterDays: b.highlightAfterDays ?? null,
  highlightAfterDaysSource: b.highlightAfterDaysSource ?? 'default',
  unlinkNotices: b.unlinkNotices ?? [],
  blockedCorrectionNotices: b.blockedCorrectionNotices ?? [],
  items: b.items,
})

const count = (mine: number, notices = 0) => ({ mine, all: mine, reviewerInactive: 0, unlinkNotices: notices, blockedCorrectionNotices: 0 })

type Call = { url: string; method: string; body: unknown }
type Handler = (url: string, method: string) => Response | undefined

function serve(handler: Handler): Call[] {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ url, method, body: typeof init?.body === 'string' ? JSON.parse(init.body) : null })
      return handler(url, method) ?? json({ status: 404 }, 404)
    }),
  )
  return calls
}

function show(scope: 'mine' | 'all' | 'notices' = 'mine') {
  const opened: OpenLabReport[] = []
  const changed = vi.fn()
  render(
    <PatientsEnvContext.Provider value={{ onUnauthorized: vi.fn(), onForbidden: vi.fn() }}>
      <LabPendingScreen initialScope={scope} onOpenReport={(t) => opened.push(t)} onChanged={changed} />
    </PatientsEnvContext.Provider>,
  )
  return { opened, changed }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-604-1 LP：未確認の結果の一覧（13.7）', () => {
  it('LS-7・HZ-010：同じ読みの P1・P1′ の行に、それぞれの行の中の生年月日・同じ読みの印を出し、選んだ行の帯と［結果を開く］はその行の患者と報告', async () => {
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(2))
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: [row(p1), row(p1b)] }))
      return undefined
    })
    const { opened } = show()
    const table = await screen.findByRole('table')
    const r1 = within(table).getByRole('row', { name: /患者ID 0000101/ })
    const r2 = within(table).getByRole('row', { name: /患者ID 0000102/ })
    expect(r1.textContent).toContain('1958/03/14（満68歳）')
    expect(r1.textContent).not.toContain('1961/07/02')
    expect(r2.textContent).toContain('1961/07/02（満65歳）')
    expect(within(r1).getByText('同じ読みの患者あり')).toBeTruthy()
    expect(within(r2).getByText('同じ読みの患者あり')).toBeTruthy()

    fireEvent.click(r2)
    const band = screen.getByRole('region', { name: '選んだ行の操作' })
    expect(band.textContent).toContain('0000102')
    expect(band.textContent).toContain('1961/07/02（満65歳）')
    // LS-4：開くのは行の患者 ID と行の報告 ID
    fireEvent.click(within(band).getByRole('button', { name: '結果を開く' }))
    expect(opened).toEqual([expect.objectContaining({ patientId: 'p-2', reportId: 'r-p-2' })])
    // Enter でも開く（行の中の組のまま）
    fireEvent.keyDown(r1, { key: 'Enter' })
    expect(opened[1]).toEqual(expect.objectContaining({ patientId: 'p-1', reportId: 'r-p-1' }))
  })

  it('UI-5-9：一覧にも帯にも［確認済みにする］を置かない', async () => {
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(1))
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: [row(p1)] }))
      return undefined
    })
    show()
    await screen.findByRole('table')
    expect(screen.queryByRole('button', { name: /確認済みにする/ })).toBeNull()
  })

  it('REQ-604-5：設定があり日数を過ぎた行は「N日を過ぎた」を文字で出し、設定が読めないときは目立たせていないことを出す', async () => {
    let source = 'stored'
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(1))
      if (url.startsWith('/api/lab-reviews/pending'))
        return json(
          source === 'stored'
            ? pending({ items: [row(p1, { pendingDays: 8, overdue: true, pendingSince: '2026-12-04T00:30:00+00:00' })], highlightAfterDays: 7, highlightAfterDaysSource: 'stored' })
            : pending({ items: [row(p1)], highlightAfterDaysSource: 'failSafe' }),
        )
      return undefined
    })
    show()
    expect(await screen.findByText('7日を過ぎた')).toBeTruthy()
    expect(screen.getByText('8日（12/04から）')).toBeTruthy()
    expect(screen.getByText(/目立たせる日数：7日（設定）/)).toBeTruthy()
    source = 'failSafe'
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText(/設定が読めないため、いまは目立たせていません/)).toBeTruthy()
    expect(screen.queryByText('7日を過ぎた')).toBeNull()
  })

  it('13.9：読み直しで選んだ行が消えたら選びを外し、そのことを知らせる', async () => {
    let gone = false
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(gone ? 1 : 2))
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: gone ? [row(p1)] : [row(p1), row(p1b)] }))
      return undefined
    })
    show()
    const table = await screen.findByRole('table')
    fireEvent.click(within(table).getByRole('row', { name: /患者ID 0000102/ }))
    gone = true
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText(/選んだ結果は一覧にありません/)).toBeTruthy()
    expect(screen.getByRole('region', { name: '選んだ行の操作' }).textContent).toContain('結果を選んでいません')
  })

  it('13.9：読めないときは文と［一覧を読み直す］、空のときは範囲ごとの文', async () => {
    let fail = true
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(0))
      if (url.startsWith('/api/lab-reviews/pending')) return fail ? json({ status: 500 }, 500) : json(pending({ items: [] }))
      return undefined
    })
    show()
    expect(await screen.findByText('未確認の結果を読み込めませんでした。［一覧を読み直す］を押してください。')).toBeTruthy()
    fail = false
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText('自分が確認する未確認の結果はありません。')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /^全部の未確認/ }))
    expect(await screen.findByText('医療機関の未確認の結果はありません。')).toBeTruthy()
  })

  it('3.3：全部の未確認では、確認する医師と、使っていない医師を文字で出す', async () => {
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json({ ...count(0), all: 1, reviewerInactive: 1 })
      if (url.startsWith('/api/lab-reviews/pending?scope=all'))
        return json({ ...pending({ items: [row(p1, { reviewerActive: false, reviewer: { staffId: 'd-2', displayName: '架空 二郎' } })] }), reviewerInactiveCount: 1, blockedCorrectionCount: 0 })
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: [] }))
      return undefined
    })
    show('all')
    expect(await screen.findByText(/確認する医師：架空 二郎（使っていない）/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '全部の未確認（1件。確認する医師が使っていない 1件）' })).toBeTruthy()
  })

  it('13.7：検査の列は、7.3 の項目の名前の並び（「・」でつないだ1つの文字）から「先頭 ほかN項目」を出す', async () => {
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json({ ...count(1) })
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: [row(p1, { itemNames: 'HbA1c・空腹時血糖・LDL-C' })] }))
      return undefined
    })
    show('mine')
    expect(await screen.findByText('HbA1c ほか2項目')).toBeTruthy()
    expect(screen.queryByText('項目なし')).toBeNull()
  })
})

describe('REQ-602-4・HZ-522 LP の知らせ（13.7）', () => {
  it('知らせがあれば、どの範囲でも一覧の上に件数の1行を出し、［知らせを開く］で知らせの並びに移る', async () => {
    serve((url) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json({ ...count(1), unlinkNotices: 1, blockedCorrectionNotices: 1 })
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: [row(p1)], unlinkNotices: [unlinkNotice], blockedCorrectionNotices: [blockedNotice] }))
      return undefined
    })
    show()
    expect(await screen.findByText(/確かめていない知らせが 2件あります（結び付けの取消 1件・取り込めていない訂正 1件）。/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '知らせを開く' }))
    const list = await screen.findByRole('region', { name: '知らせ（2件）' })
    // 取消のまとまりが上（13.7）
    const headings = within(list).getAllByRole('heading').map((h) => h.textContent)
    expect(headings).toEqual(['結び付けの取消（1件）', '取り込めていない訂正（1件）'])
    // 前の患者の組は知らせの中の組のまま（LS-7）
    expect(list.textContent).toContain('前の患者：患者ID 0000102')
    expect(list.textContent).toContain('1961/07/02（満65歳）')
    expect(list.textContent).toContain('この結果をもとに患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してください。')
    // identity-changed は取り違えの疑いの文に差し替える（13.7。PR #835 の臨床安全の推奨1）
    expect(list.textContent).toContain('患者・検体の情報が前の報告と違う訂正です。この結果がこの患者のものかを、検査会社に確かめてください。')
  })

  it('必須2：取り込めていない訂正は窓を出さずに送り、送る患者は知らせの患者。結び付けの取消は確かめの窓（最初のフォーカスは［やめる］）を出してから送る', async () => {
    let acked = false
    const calls = serve((url, method) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(0, acked ? 1 : 2))
      if (method === 'POST' && url === '/api/lab-reports/r-blocked/blocked-corrections/rej-1/ack') {
        acked = true
        return json({ reportId: 'r-blocked', rejectionId: 'rej-1' }, 201)
      }
      if (method === 'POST' && url === '/api/lab-reports/r-gone/links/1/unlink-notices/ack') return json({ reportId: 'r-gone', linkNo: 1 }, 201)
      if (url.startsWith('/api/lab-reviews/pending'))
        return json(pending({ items: [], unlinkNotices: [unlinkNotice], blockedCorrectionNotices: acked ? [] : [blockedNotice] }))
      return undefined
    })
    const { changed } = show('notices')
    const list = await screen.findByRole('region', { name: /^知らせ/ })
    const buttons = within(list).getAllByRole('button', { name: '確かめたと記録する' })
    // 2つ目（取り込めていない訂正）は窓を出さずに送る
    fireEvent.click(buttons[1])
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.url.endsWith('/blocked-corrections/rej-1/ack'))).toBe(true))
    expect(screen.queryByRole('dialog')).toBeNull()
    const sent = calls.find((c) => c.method === 'POST' && c.url.endsWith('/blocked-corrections/rej-1/ack'))!
    expect(sent.body).toEqual({ requestId: expect.any(String), patientId: 'p-1' })
    expect(await screen.findByText(/知らせを確かめたと記録しました：試験 春子（患者ID 0000101）/)).toBeTruthy()
    await waitFor(() => expect(changed).toHaveBeenCalled())

    // 取消の知らせは窓を出す（送るまで何も送らない）
    fireEvent.click(within(await screen.findByRole('region', { name: /^知らせ/ })).getByRole('button', { name: '確かめたと記録する' }))
    const dialog = await screen.findByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
    await act(async () => {})
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    expect(dialog.textContent).toContain('0000102')
    expect(dialog.textContent).toContain('記録すると、この知らせは消え、元に戻せません。')
    expect(calls.some((c) => c.url.endsWith('/unlink-notices/ack'))).toBe(false)
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const unlinkSent = calls.find((c) => c.method === 'POST' && c.url.endsWith('/unlink-notices/ack'))!
    // 送る患者は知らせの前の患者（開いている患者と照らさない）
    expect(unlinkSent.body).toEqual({ requestId: expect.any(String), patientId: 'p-2' })
  })

  it('UI-7-6：知らせを記録して知らせごと消えたら、フォーカスを残っている知らせの最初の操作へ、なければ見出しへ移す（body に落とさない）', async () => {
    let unlinkAcked = false
    let blockedAcked = false
    serve((url, method) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(0, (unlinkAcked ? 0 : 1) + (blockedAcked ? 0 : 1)))
      if (method === 'POST' && url.endsWith('/unlink-notices/ack')) {
        unlinkAcked = true
        return json({ reportId: 'r-gone', linkNo: 1 }, 201)
      }
      if (method === 'POST' && url.endsWith('/blocked-corrections/rej-1/ack')) {
        blockedAcked = true
        return json({ reportId: 'r-blocked', rejectionId: 'rej-1' }, 201)
      }
      if (url.startsWith('/api/lab-reviews/pending'))
        return json(pending({ items: [], unlinkNotices: unlinkAcked ? [] : [unlinkNotice], blockedCorrectionNotices: blockedAcked ? [] : [blockedNotice] }))
      return undefined
    })
    show('notices')
    // 取消の知らせ：窓の［記録する］で記録する（窓を開いた元の［確かめたと記録する］は、知らせごと消える）
    const unlinkButton = within(await screen.findByRole('region', { name: '知らせ（2件）' })).getAllByRole('button', { name: '確かめたと記録する' })[0]!
    unlinkButton.focus()
    fireEvent.click(unlinkButton)
    const dialog = await screen.findByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const rest = await screen.findByRole('region', { name: '知らせ（1件）' })
    // 残っている知らせ（取り込めていない訂正）の最初の操作へ移る
    await waitFor(() => expect(document.activeElement).toBe(within(rest).getByRole('button', { name: '結果を開く' })))
    expect(unlinkButton.isConnected).toBe(false)

    // 取り込めていない訂正（窓なし）を記録して、知らせがなくなったら、見出しへ移る
    const blockedButton = within(rest).getByRole('button', { name: '確かめたと記録する' })
    blockedButton.focus()
    fireEvent.click(blockedButton)
    expect(await screen.findByText('確かめていない知らせはありません。')).toBeTruthy()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: '未確認の結果', level: 1 })))
    expect(document.activeElement).not.toBe(document.body)
  })

  it('取消の知らせの記録で通信が切れたら、窓の中に文を出し、送り直しは同じ requestId', async () => {
    let fail = true
    const calls = serve((url, method) => {
      if (url.startsWith('/api/lab-reviews/pending/count')) return json(count(0, 1))
      if (method === 'POST' && url.endsWith('/unlink-notices/ack')) {
        if (fail) throw new TypeError('network')
        return json({ reportId: 'r-gone', linkNo: 1 }, 201)
      }
      if (url.startsWith('/api/lab-reviews/pending')) return json(pending({ items: [], unlinkNotices: [unlinkNotice] }))
      return undefined
    })
    show('notices')
    fireEvent.click(within(await screen.findByRole('region', { name: /^知らせ/ })).getByRole('button', { name: '確かめたと記録する' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    expect(await within(dialog).findByText(/記録できたか分かりません（通信が切れました）/)).toBeTruthy()
    fail = false
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/unlink-notices/ack'))
    expect(sent).toHaveLength(2)
    expect((sent[0].body as { requestId: string }).requestId).toBe((sent[1].body as { requestId: string }).requestId)
  })
})

describe('REQ-603-1 LR：単位が違う系列あり（PR #874 の臨床安全の推奨 R12）', () => {
  it('単位の違う系列は別の行に分け、項目の列に「単位が違う系列あり（相手の単位）」を文字で出す', async () => {
    const point = (unit: string, value: string) => ({
      resultId: `res-${unit}`,
      versionNumber: 1,
      itemCode: 'CRP',
      itemName: 'CRP',
      valueText: value,
      valueNumeric: Number(value),
      unit,
      referenceLow: null,
      referenceHigh: '0.3',
      referenceText: null,
      referenceComparison: 'within',
      labFlag: '',
      correctionState: 'none',
      reportId: unit === 'mg/dL' ? 'r-a' : 'r-b',
      collectedOn: unit === 'mg/dL' ? '2026-11-01' : '2026-12-01',
      blockedCorrection: null,
    })
    const report = (reportId: string, collectedOn: string) => ({
      reportId,
      collectedOn,
      reportedOn: collectedOn,
      source: { sourceId: 'src-a', code: 'LABA', name: '架空検査センター' },
      link: { linkNo: 1 },
      reviewState: 'reviewed',
      correctionState: 'none',
      blockedCorrection: null,
      hasUrgentFlag: false,
      hasOutOfReference: false,
    })
    serve((url) => {
      if (url.startsWith('/api/patients/p-1/lab-results'))
        return json({
          patientId: 'p-1',
          pendingCount: 0,
          series: [
            { sourceId: 'src-a', itemCode: 'CRP', itemName: 'CRP', unit: 'mg/dL', otherUnitSeries: [{ unit: 'mg/L' }], points: [point('mg/dL', '0.20')] },
            { sourceId: 'src-a', itemCode: 'CRP', itemName: 'CRP', unit: 'mg/L', otherUnitSeries: [{ unit: 'mg/dL' }], points: [point('mg/L', '2.0')] },
          ],
          reports: [report('r-a', '2026-11-01'), report('r-b', '2026-12-01')],
        })
      return undefined
    })
    render(
      <PatientsEnvContext.Provider value={{ onUnauthorized: vi.fn(), onForbidden: vi.fn() }}>
        <LabResultsScreen patient={p1 as unknown as PatientDetail} canConfirm={false} />
      </PatientsEnvContext.Provider>,
    )
    const table = await screen.findByRole('table', { name: '検査結果の時系列' })
    const rows = within(table).getAllByRole('row').slice(1)
    expect(rows).toHaveLength(2)
    expect(rows[0].textContent).toContain('CRP（mg/dL）')
    expect(rows[0].textContent).toContain('単位が違う系列あり（mg/L）')
    expect(rows[1].textContent).toContain('CRP（mg/L）')
    expect(rows[1].textContent).toContain('単位が違う系列あり（mg/dL）')
    // 値は届いた文字のまま（0.20 を 0.2 にしない。HZ-529）、別の単位の値を同じ行に混ぜない
    expect(rows[0].textContent).toContain('0.20')
    expect(rows[0].textContent).not.toContain('2.0')
  })
})
