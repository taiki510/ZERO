// 過去の記録（画面H）の時系列に、検査結果の報告の行（recordType = lab-report。lab-results-review.md 6.8・13.10、#534）が混ざっても、
// 応答全体を読めなくせず（処方として読まない）、記録と並べて出すこと。PR #874 の臨床安全のレビューの必須1。架空の患者だけを使う。
import { cleanup, configure, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { HistoryScreen } from './HistoryScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const taro = {
  patientId: 'p-1',
  patientNumber: '12340',
  name: '架空　太郎',
  nameKana: 'カクウ　タロウ',
  birthDate: '1980-01-01',
  sex: 'male',
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
} as unknown as PatientDetail

const soap = (patientId: string) => ({
  patientId,
  recordId: 'r-1',
  versionId: 'ver-r-1',
  versionNumber: 1,
  encounterId: 'enc-1',
  recordType: 'physician_soap',
  profession: 'physician',
  status: 'finalized',
  author: doctor,
  clinicalAt: '2026-12-04T01:00:00Z',
  finalizedAt: '2026-12-04T01:00:00Z',
  finalizedBy: doctor,
  subjective: '前回の訴え',
  objective: '',
  assessment: '',
  plan: '',
})

const labReport = (patientId: string) => ({
  patientId,
  reportId: 'lr-1',
  linkNo: 1,
  recordType: 'lab-report',
  profession: 'physician',
  status: 'finalized',
  clinicalAt: '2026-11-13T15:00:00+00:00',
  collectedOn: '2026-11-14',
  reportedOn: '2026-11-16',
  sourceName: '架空検査センター',
  itemNames: 'HbA1c・空腹時血糖・LDL-C',
  hasUrgentFlag: true,
  hasAbnormalFlag: true,
  hasOutOfReference: true,
  reviewState: 'pending-corrected',
  correctionState: 'corrected',
  blockedCorrection: null,
})

function serve(body: (patientId: string) => unknown) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const h = /^\/api\/record-history\/([^/?]+)/.exec(String(input))
      return h ? json(body(h[1])) : new Response('', { status: 404 })
    }),
  )
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('画面H：検査結果の行（REQ-302・lab-results-review.md 13.10）', () => {
  it('検査結果の報告の行が混ざった応答でも、記録を出し、報告の行を値なしで、状態・訂正・印の文字つきで出す', async () => {
    serve((id) => ({ patientId: id, truncated: false, otherDrafts: [], records: [soap(id)], otherItems: [labReport(id)] }))
    render(<HistoryScreen patient={taro} accessReason={null} />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const items = within(list).getAllByRole('listitem')
    expect(items).toHaveLength(2)
    expect(items[0].textContent).toContain('前回の訴え')
    const report = items[1]
    expect(report.textContent).toContain('検査結果　採取 2026/11/14（届いた日 11/16）')
    expect(report.textContent).toContain('架空検査センター　HbA1c ほか2項目')
    expect(report.textContent).toContain('未確認（訂正あり）')
    expect(report.textContent).toContain('訂正あり')
    expect(report.textContent).toContain('検査会社の緊急の印あり')
    expect(report.textContent).toContain('基準範囲外あり')
    expect(report.querySelector('article')?.getAttribute('data-patient-id')).toBe('p-1')
    expect(screen.queryByText(/読み込めませんでした|形が違います/)).toBeNull()
  })

  it('検査結果を読めない職種で lab-report が除かれた種類に挙がっても、応答を読めなくしない', async () => {
    serve((id) => ({ patientId: id, truncated: false, otherDrafts: [], records: [soap(id)], otherItems: [], omittedItemTypes: ['lab-report'] }))
    render(<HistoryScreen patient={taro} accessReason={null} />)
    expect(await screen.findByText(/検査結果は、あなたの職種ではこの一覧に出ません/)).toBeTruthy()
    expect(screen.getByText(/前回の訴え/)).toBeTruthy()
  })

  it('報告の行の患者が開いている患者と違えば、何も出さない（HZ-007）', async () => {
    serve((id) => ({ patientId: id, truncated: false, otherDrafts: [], records: [soap(id)], otherItems: [labReport('p-2')] }))
    render(<HistoryScreen patient={taro} accessReason={null} />)
    expect(await screen.findByText(/開いている患者と違う記録が返ったため、表示しません/)).toBeTruthy()
    expect(screen.queryByText(/前回の訴え/)).toBeNull()
  })
})
