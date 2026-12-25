// LV-23 の一部：LX のタブを開いたときに開く報告が 13.3 の決め方どおり（lab-results-review.md 13.3「タブを開いたときに開く報告」）。
import { describe, expect, it } from 'vitest'
import type { LabReportDetail, LabReportSummary, LabTable } from './api'
import { chooseForExam, itemsText, reviewHistoryLine } from './labText'

const report = (over: Partial<LabReportSummary> & { reportId: string }): LabReportSummary => ({
  collectedOn: '2026-11-01',
  reportedOn: '2026-11-03',
  sourceName: '架空検査センター',
  linkNo: 1,
  reviewState: 'pending',
  followUps: [],
  corrected: false,
  blockedCorrection: null,
  sameSpecimenUnlinked: false,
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

describe('確認の履歴の「見た値」と項目の名前の並び（13.4・13.7）', () => {
  const value = (itemCode: string, itemName: string) =>
    ({ resultId: `r-${itemCode}`, versionNumber: 1, itemCode, itemName, valueText: '1', valueNumeric: 1, unit: '', referenceLow: null, referenceHigh: null, referenceText: null, referenceComparison: 'within', labFlag: '', correctionState: 'none' }) as const

  it('見た値は、確認の行の順でなく報告の項目の順（検査会社の順）に並ぶ（PR #874 の画面の確認の推奨）', () => {
    const detail = {
      items: [value('HBA1C', 'HbA1c'), value('FPG', '空腹時血糖'), value('LDL', 'LDL')],
      liveLink: { reviews: [{ reviewedBy: { staffId: 'd', displayName: '架空 一郎' }, reviewedAt: '2026-12-01T01:00:00Z', byMe: true, versions: [{ itemCode: 'LDL', versionNumber: 1 }, { itemCode: 'FPG', versionNumber: 1 }, { itemCode: 'HBA1C', versionNumber: 2 }] }] },
    } as unknown as LabReportDetail
    expect(reviewHistoryLine(detail)).toContain('（見た値：HbA1c 第2版、空腹時血糖 第1版、LDL 第1版）')
  })

  it('項目の名前の並びは「先頭 ほかN項目」', () => {
    expect(itemsText(['HbA1c', '空腹時血糖', 'LDL'])).toBe('HbA1c ほか2項目')
    expect(itemsText(['カリウム'])).toBe('カリウム')
    expect(itemsText([])).toBe('項目なし')
  })
})
