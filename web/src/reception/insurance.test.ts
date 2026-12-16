// 画面に写した期間の判定（insurance.md 7.1節の InsuranceValidity.On と同じ規則）と、受付一覧のまとめの読み（reception-insurance.md 6.3節。#530）の試験。
// サーバーの試験 Issue530_REQ207_2_受付の診療日で期間外が出る と同じ境界の表を置く（HZ-144）。
import { describe, expect, it } from 'vitest'
import { eligibilityLabels, insuranceLabel, parseEligibility, periodText, validityLabels, validityOn } from './insuranceApi'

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

describe('保険の名前（#657 の画面の確認の必須 M2）', () => {
  // #90 で insurance.md 13.3節（全画面で1つの書き方）に合わせた：片方だけのときは、記録のない側を空にせず「（…の記録なし）」と書く。
  it('M2：期間は YYYY/MM/DD〜YYYY/MM/DD、片方だけなら記録のない側を「（…の記録なし）」と書き、どちらもなければ「期間の記録なし」（13.3節）', () => {
    expect(periodText('2026-04-01', '2026-11-30')).toBe('期間 2026/04/01〜2026/11/30')
    expect(periodText('2026-04-01', null)).toBe('期間 2026/04/01〜（終了日の記録なし）')
    expect(periodText(null, '2026-11-30')).toBe('期間 （開始日の記録なし）〜2026/11/30')
    expect(periodText(null, null)).toBe('期間の記録なし')
  })

  it('M2：主保険は保険者番号・記号・番号・枝番・本人／家族・期間、公費は負担者番号・受給者番号・期間を名前に入れる', () => {
    expect(
      insuranceLabel('medical', { insurerNumber: '06139998', insuredSymbol: 'カクウ１', insuredNumber: '1001', insuredBranch: null, insuredRelationship: 'dependent', validFrom: null, validTo: '2027-03-31' }),
    ).toBe('主保険 保険者番号 06139998・記号 カクウ１・番号 1001・家族・期間 （開始日の記録なし）〜2027/03/31')
    expect(insuranceLabel('public_expense', { payerNumber: '54139990', recipientNumber: '1234566', validFrom: null, validTo: null })).toBe(
      '公費 負担者番号 54139990・受給者番号 1234566・期間の記録なし',
    )
    expect(insuranceLabel('public_expense', { payerNumber: '54139990', recipientNumber: null, validFrom: null, validTo: null })).toBe('公費 負担者番号 54139990・受給者番号なし・期間の記録なし')
  })
})
