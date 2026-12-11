// 画面に写した期間の判定（insurance.md 7.1節の InsuranceValidity.On と同じ規則）と、受付一覧のまとめの読み（reception-insurance.md 6.3節。#530）の試験。
// サーバーの試験 Issue530_REQ207_2_受付の診療日で期間外が出る と同じ境界の表を置く（HZ-144）。
import { describe, expect, it } from 'vitest'
import { eligibilityLabels, parseEligibility, validityLabels, validityOn } from './insuranceApi'

describe('validityOn（受付の診療日で期間外を出す。REQ-207 の2）', () => {
  const day = '2026-12-12'
  it.each([
    ['開始日の前日', '2026-12-13', null, 'not_yet_valid'],
    ['開始日', '2026-12-12', null, 'within'],
    ['終了日', '2026-01-01', '2026-12-12', 'within'],
    ['終了日の翌日', '2026-01-01', '2026-12-11', 'expired'],
    ['期間の記録なし', null, null, 'unspecified'],
    ['終了日だけ（期間内）', null, '2026-12-31', 'within'],
  ] as const)('%s', (_label, from, to, expected) => {
    expect(validityOn(from, to, day)).toBe(expected)
  })

  it('期間外と期間の記録なしは、別の文で出す（期間の記録なしを期間外と見せない）', () => {
    expect(validityLabels.unspecified).not.toContain('期間外')
    expect(validityLabels.expired).toContain('期間外')
    expect(validityLabels.not_yet_valid).toContain('期間外')
  })
})

describe('資格確認のまとめ（REQ-104 の2）', () => {
  it('4つの符号を読み、知らない値は null（推測で補わない）', () => {
    expect(['none', 'verified', 'not_verified', 'incomplete'].map(parseEligibility)).toEqual(['none', 'verified', 'not_verified', 'incomplete'])
    expect(parseEligibility('maybe')).toBeNull()
    expect(parseEligibility(undefined)).toBeNull()
  })

  it('確認が済んでいない保険がある（incomplete）は、確認済みと見分けがつく文にする', () => {
    expect(eligibilityLabels.incomplete).not.toBe(eligibilityLabels.verified)
    expect(eligibilityLabels.incomplete).toContain('済んでいない')
    expect(eligibilityLabels.not_verified).toContain('確認できなかった')
  })
})
