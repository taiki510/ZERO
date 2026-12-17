// #534 の LX（診察画面 X.参照「検査結果」）のうち、PR #874 のレビューの必須の指摘で直したところを、偽の API で確かめる（lab-results-review.md 13.3〜13.5）。
// 受入テスト（labResults.patientMatch.test.tsx。LS-1〜LS-3）とは別に、実装者が足した試験。架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { LabResultsExam } from './LabResultsExam'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const doctor2 = { staffId: 'd-2', displayName: '架空 二郎' }
const srcA = { sourceId: 'src-a', code: 'LABA', name: '架空検査センター' }
const srcB = { sourceId: 'src-b', code: 'LABB', name: '院内の分析装置' }

const p1 = {
  patientId: 'p-1',
  patientNumber: '0000101',
  name: '試験　春子',
  nameKana: 'シケン　ハルコ',
  birthDate: '1958-03-14',
  sex: 'female',
  age: 68,
  hasSameKana: false,
  hasActiveIdentityLink: false,
} as unknown as PatientDetail

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type Rep = {
  reportId: string
  collectedOn: string
  source: typeof srcA
  hba1c: string
  reviewState?: 'pending' | 'pending-corrected' | 'reviewed'
  urgent?: boolean
  blockedAt?: string
  reviews?: { reviewedBy: typeof doctor; reviewedAt: string; byMe: boolean }[]
  patientId?: string | null
}

const item = (r: Rep) => ({
  resultId: `res-${r.reportId}`,
  versionNumber: 1,
  itemCode: 'HBA1C',
  itemName: 'HbA1c',
  valueText: r.hba1c,
  valueNumeric: Number(r.hba1c),
  unit: '%',
  referenceLow: '4.6',
  referenceHigh: '6.2',
  referenceText: null,
  referenceComparison: 'above',
  labFlag: r.urgent === true ? 'HH' : 'H',
  correctionState: 'none',
})

function table(reports: Rep[]) {
  const sources = [...new Set(reports.map((r) => r.source.sourceId))]
  return {
    patientId: 'p-1',
    pendingCount: reports.filter((r) => (r.reviewState ?? 'pending') !== 'reviewed').length,
    series: sources.map((s) => ({
      sourceId: s,
      itemCode: 'HBA1C',
      unit: '%',
      itemName: 'HbA1c',
      otherUnitSeries: [],
      points: reports
        .filter((r) => r.source.sourceId === s)
        .map((r) => ({ ...item(r), reportId: r.reportId, collectedOn: r.collectedOn, blockedCorrection: null })),
    })),
    reports: reports.map((r) => ({
      reportId: r.reportId,
      collectedOn: r.collectedOn,
      reportedOn: r.collectedOn,
      source: r.source,
      link: { linkNo: 1 },
      reviewState: r.reviewState ?? 'pending',
      correctionState: 'none',
      blockedCorrection: r.blockedAt === undefined ? null : { latestRejectedAt: r.blockedAt, reason: 'item-missing', count: 1 },
      hasUrgentFlag: r.urgent === true,
      hasOutOfReference: true,
    })),
  }
}

function detail(r: Rep) {
  return {
    patientId: r.patientId === undefined ? 'p-1' : r.patientId,
    reportId: r.reportId,
    accessionNo: `K-${r.reportId}`,
    collectedOn: r.collectedOn,
    reportedOn: r.collectedOn,
    source: r.source,
    reviewState: r.reviewState ?? 'pending',
    correctionState: 'none',
    blockedCorrections: r.blockedAt === undefined ? [] : [{ rejectedAt: r.blockedAt, reason: 'item-missing' }],
    orderedTests: ['HbA1c'],
    items: [item(r)],
    links: [
      {
        linkNo: 1,
        patientId: 'p-1',
        method: 'auto',
        differingFields: [],
        reviewer: doctor,
        reviews: (r.reviews ?? []).map((w) => ({ ...w, items: [{ resultId: `res-${r.reportId}`, itemCode: 'HBA1C', versionNumber: 1 }] })),
      },
    ],
  }
}

type Handler = (url: string, method: string) => Response | undefined

function serve(handler: Handler) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => handler(String(input), init?.method ?? 'GET') ?? json({ status: 404 }, 404)),
  )
}

function show(env = { onUnauthorized: vi.fn(), onForbidden: vi.fn() }) {
  render(
    <PatientsEnvContext.Provider value={env}>
      <LabResultsExam patient={p1} canConfirm />
    </PatientsEnvContext.Provider>,
  )
  return env
}

const reviewUrl = /^\/api\/lab-reports\/[^/]+\/reviews$/

async function confirmOpenReport() {
  fireEvent.click(await screen.findByRole('button', { name: '確認済みにする' }))
  const dialog = await screen.findByRole('dialog', { name: '検査結果を確認済みにする' })
  fireEvent.click(within(dialog).getByRole('button', { name: '確認済みにする' }))
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('PR #874 のレビューの直し：LX（13.3〜13.5）', () => {
  it('取り込めていない訂正の届いた日は日本時間の日付（協定世界時の先頭10文字にしない。HZ-522）', async () => {
    const r: Rep = { reportId: 'r-1', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40', blockedAt: '2026-12-16T23:30:00+00:00' }
    serve((url) => (url.startsWith('/api/patients/p-1/lab-results') ? json(table([r])) : url === '/api/lab-reports/r-1' ? json(detail(r)) : undefined))
    show()
    expect(await screen.findByText(/2026\/12\/17 届いた/)).toBeTruthy()
    expect(screen.queryByText(/2026\/12\/16 届いた/)).toBeNull()
  })

  it('「これまで」は開いた報告と同じ検査会社の系列の値だけ（別の検査会社の同じ符号・単位の値を前の値にしない。6.1・REQ-603 の1）', async () => {
    const older: Rep = { reportId: 'r-old-a', collectedOn: '2026-10-01', source: srcA, hba1c: '7.10', reviewState: 'reviewed' }
    const otherSource: Rep = { reportId: 'r-old-b', collectedOn: '2026-11-01', source: srcB, hba1c: '9.90', reviewState: 'reviewed' }
    const open: Rep = { reportId: 'r-new', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40' }
    serve((url) => {
      if (url.startsWith('/api/patients/p-1/lab-results')) return json(table([otherSource, older, open]))
      if (url === '/api/lab-reports/r-new') return json(detail(open))
      return undefined
    })
    show()
    const history = await screen.findByText(/これまで：/)
    expect(history.textContent).toContain('7.10 %')
    expect(history.textContent).not.toContain('9.90')
  })

  it('確認の間に結び付けが別の患者に移ったら、断られた知らせを報告の外に出し、報告を外して「もうこの患者の結果ではありません」を足す（13.5）', async () => {
    const r: Rep = { reportId: 'r-1', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40' }
    let moved = false
    serve((url, method) => {
      if (method === 'POST' && reviewUrl.test(url)) {
        moved = true
        return json({ type: 'urn:zero:problem:lab-report-link-conflict', status: 409 }, 409)
      }
      if (url.startsWith('/api/patients/p-1/lab-results')) return json(table(moved ? [] : [r]))
      if (url === '/api/lab-reports/r-1') return json(detail({ ...r, patientId: moved ? 'p-2' : 'p-1' }))
      return undefined
    })
    show()
    await confirmOpenReport()
    // どの報告のことかを採取日で書く（読み直した後に別の報告が開いても「この報告」を取り違えない。PR #874 の動作確認の推奨）
    expect(await screen.findByText(/この報告（採取 2026\/12\/01）の結び付けが変わりました（取消か結び付け直し）。確認済みにしていません。この報告は、もうこの患者の結果ではありません。/)).toBeTruthy()
    expect(screen.queryByText(/7\.40/)).toBeNull()
    expect(screen.queryByText(/検査結果を読み込めませんでした/)).toBeNull()
  })

  it('取消だけ（409 lab-report-not-linked）で表の報告が残らないときも同じ知らせを出す', async () => {
    const keep: Rep = { reportId: 'r-2', collectedOn: '2026-11-01', source: srcA, hba1c: '7.20' }
    const r: Rep = { reportId: 'r-1', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40', urgent: true }
    let unlinked = false
    serve((url, method) => {
      if (method === 'POST' && reviewUrl.test(url)) {
        unlinked = true
        return json({ type: 'urn:zero:problem:lab-report-not-linked', status: 409 }, 409)
      }
      if (url.startsWith('/api/patients/p-1/lab-results')) return json(table(unlinked ? [keep] : [r, keep]))
      if (url === '/api/lab-reports/r-1') return json(detail({ ...r, patientId: unlinked ? null : 'p-1' }))
      if (url === '/api/lab-reports/r-2') return json(detail(keep))
      return undefined
    })
    show()
    await screen.findAllByText('検査会社の緊急の印あり')
    await confirmOpenReport()
    expect(await screen.findByText(/確認済みにしていません。この報告は、もうこの患者の結果ではありません。/)).toBeTruthy()
    // 残った未確認の報告へ自動では移らず、［次の未確認の報告を開く］を出す（13.5）
    expect(screen.queryByText(/7\.20/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '次の未確認の報告を開く' }))
    expect(await screen.findByText(/7\.20 %/)).toBeTruthy()
  })

  it('訂正で未確認に戻った報告に「確認済み：」を出さず、確認の履歴は最後の確認と見た値の版で書く（REQ-604 の6。13.4）', async () => {
    const r: Rep = {
      reportId: 'r-1',
      collectedOn: '2026-12-01',
      source: srcA,
      hba1c: '7.50',
      reviewState: 'pending-corrected',
      reviews: [{ reviewedBy: doctor, reviewedAt: '2026-12-02T01:00:00Z', byMe: true }],
    }
    serve((url) => (url.startsWith('/api/patients/p-1/lab-results') ? json(table([r])) : url === '/api/lab-reports/r-1' ? json(detail(r)) : undefined))
    show()
    expect(await screen.findByText(/^確認の履歴：最後の確認 架空 一郎\s2026\/12\/02 10:00（見た値：HbA1c 第1版）$/)).toBeTruthy()
    expect(screen.queryByText(/確認済み：/)).toBeNull()
  })

  it.each([
    [true, 'この報告は、あなたが先に確認済みにしています（10:05）。'],
    [false, '別の医師（架空 二郎）が先に確認済みにしました（10:05）。'],
  ])('409 already-reviewed の後は、読み直した確認の履歴から自分か別の医師かを分けて書く（byMe=%s。13.5・UI-6-7）', async (byMe, text) => {
    const r: Rep = { reportId: 'r-1', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40' }
    let reviewed = false
    serve((url, method) => {
      if (method === 'POST' && reviewUrl.test(url)) {
        reviewed = true
        return json({ type: 'urn:zero:problem:already-reviewed', status: 409 }, 409)
      }
      const now: Rep = reviewed ? { ...r, reviewState: 'reviewed', reviews: [{ reviewedBy: byMe ? doctor : doctor2, reviewedAt: '2026-12-02T01:05:00Z', byMe }] } : r
      if (url.startsWith('/api/patients/p-1/lab-results')) return json(table([now]))
      if (url === '/api/lab-reports/r-1') return json(detail(now))
      return undefined
    })
    show()
    await confirmOpenReport()
    expect(await screen.findByText(text)).toBeTruthy()
  })

  it('確認で 403 を受けたら枠にセッションを問い直させ、窓に権限の文を出す。401 は枠に渡す（UI-6-6・UI-6-8。13.5 の 403）', async () => {
    const r: Rep = { reportId: 'r-1', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40' }
    let status = 403
    serve((url, method) => {
      if (method === 'POST' && reviewUrl.test(url)) return json({ status }, status)
      if (url.startsWith('/api/patients/p-1/lab-results')) return json(table([r]))
      if (url === '/api/lab-reports/r-1') return json(detail(r))
      return undefined
    })
    const env = show()
    await confirmOpenReport()
    const dialog = await screen.findByRole('dialog', { name: '検査結果を確認済みにする' })
    expect(await within(dialog).findByText('この操作の権限がありません。必要なら管理者に頼んでください。')).toBeTruthy()
    expect(env.onForbidden).toHaveBeenCalled()
    status = 401
    fireEvent.click(within(dialog).getByRole('button', { name: '確認済みにする' }))
    await waitFor(() => expect(env.onUnauthorized).toHaveBeenCalled())
  })

  it('読み（7.1）で 401・403 を受けたら枠に渡す（ロック・失効の後に患者の情報を残さない）', async () => {
    serve((url) => (url.startsWith('/api/patients/p-1/lab-results') ? json({ status: 401 }, 401) : undefined))
    const env = show()
    await waitFor(() => expect(env.onUnauthorized).toHaveBeenCalled())
    expect(await screen.findByText(/検査結果を読み込めませんでした/)).toBeTruthy()
  })

  it('報告の並びの印は印ごとに分け、緊急の印は注意の形、範囲外は枠のラベルにする（ui-guidelines.md 4節の検査結果の印）', async () => {
    const r: Rep = { reportId: 'r-1', collectedOn: '2026-12-01', source: srcA, hba1c: '7.40', urgent: true }
    serve((url) => (url.startsWith('/api/patients/p-1/lab-results') ? json(table([r])) : url === '/api/lab-reports/r-1' ? json(detail(r)) : undefined))
    show()
    const list = await screen.findByRole('list', { name: '報告の並び' })
    await act(async () => {})
    const urgent = within(list).getByText('検査会社の緊急の印あり')
    const outside = within(list).getByText('基準範囲外あり')
    expect(urgent).not.toBe(outside)
    expect(urgent.className).not.toBe(outside.className)
  })
})
