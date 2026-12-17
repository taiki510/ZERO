// LV-23 の一部：LX のタブを開いたときに開く報告が 13.3 の決め方どおり（lab-results-review.md 13.3「タブを開いたときに開く報告」）。
import { describe, expect, it } from 'vitest'
import type { LabReportSummary, LabTable } from './api'
import { chooseForExam } from './labText'

const report = (over: Partial<LabReportSummary> & { reportId: string }): LabReportSummary => ({
  collectedOn: '2026-11-01',
  reportedOn: '2026-11-03',
  sourceName: '架空検査センター',
  linkNo: 1,
  reviewState: 'pending',
  corrected: false,
  blockedCorrection: null,
  hasUrgentFlag: false,
  hasOutOfReference: false,
  ...over,
})

const table = (reports: LabReportSummary[]): LabTable => ({ patientId: 'p-1', pendingCount: reports.filter((r) => r.reviewState !== 'reviewed').length, series: [], reports })

describe('LV23_LX のタブを開いたときに開く報告（13.3）', () => {
  it('LV23_緊急の印のない採取日の古い報告と、緊急の印のある新しい報告が未確認なら、新しい（緊急の印のある）ほう', () => {
    const t = table([report({ reportId: 'old', collectedOn: '2026-10-01' }), report({ reportId: 'urgent', collectedOn: '2026-11-20', hasUrgentFlag: true })])
    expect(chooseForExam(t)).toBe('urgent')
  })

  it('LV23_緊急の印がなく、採取日の古い報告に後から訂正が入ったときは、採取日の古いほう', () => {
    const t = table([
      report({ reportId: 'new', collectedOn: '2026-11-20', reportedOn: '2026-11-22' }),
      report({ reportId: 'old-corrected', collectedOn: '2026-10-01', reportedOn: '2026-11-25', reviewState: 'pending-corrected', corrected: true }),
    ])
    expect(chooseForExam(t)).toBe('old-corrected')
  })

  it('LV23_同じ採取日なら報告日の古いほう', () => {
    const t = table([report({ reportId: 'late', reportedOn: '2026-11-05' }), report({ reportId: 'early', reportedOn: '2026-11-02' })])
    expect(chooseForExam(t)).toBe('early')
  })

  it('LV23_未確認がなければ採取日のいちばん新しい報告。報告がなければ開かない', () => {
    const t = table([
      report({ reportId: 'a', collectedOn: '2026-09-01', reviewState: 'reviewed' }),
      report({ reportId: 'b', collectedOn: '2026-11-01', reviewState: 'reviewed' }),
      report({ reportId: 'c', collectedOn: '2026-10-01', reviewState: 'reviewed' }),
    ])
    expect(chooseForExam(t)).toBe('b')
    expect(chooseForExam(table([]))).toBeNull()
  })
})
