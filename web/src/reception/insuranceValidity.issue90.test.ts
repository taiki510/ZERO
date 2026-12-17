// #90（保険の記録。リスクA）の画面の受入テストのうち、期間の内外の判定の写し（docs/specs/insurance.md 7.1節）。
// 7.1節は「判定の規則はサーバーの InsuranceValidity.On に1つだけ置き、画面（TypeScript）には同じ規則を写し、同じ表の試験を両方に置く」と決めている。
// サーバーの表は tests/Zero.Api.Tests/Patients/Insurance/Issue90InsuranceUnitTests.cs の
// Issue90_REQ207_2_期間の内外の判定は開始日と終了日を含み片方だけならある方で決める。ここに同じ行を同じ順で写す（片方だけを直すと食い違う）。
// 節I（13.4）は今の validityOn を当てると書いているので、それを呼ぶ。実装で関数の置き場所を移したときは import だけを合わせる。
import { describe, expect, it } from 'vitest'
import { validityLabels, validityOn } from './insuranceApi'

describe('#90 7.1節：画面の期間の判定は、サーバーの InsuranceValidity.On と同じ表で同じ答えを返す（HZ-144）', () => {
  it.each([
    ['2026-04-01', '2026-09-30', '2026-03-31', 'not_yet_valid'],
    ['2026-04-01', '2026-09-30', '2026-04-01', 'within'], // 開始日ちょうど
    ['2026-04-01', '2026-09-30', '2026-06-15', 'within'],
    ['2026-04-01', '2026-09-30', '2026-09-30', 'within'], // 終了日ちょうど
    ['2026-04-01', '2026-09-30', '2026-10-01', 'expired'],
    ['2026-04-01', null, '2026-03-31', 'not_yet_valid'], // 開始日だけ
    ['2026-04-01', null, '2099-01-01', 'within'],
    [null, '2026-09-30', '2000-01-01', 'within'], // 終了日だけ
    [null, '2026-09-30', '2026-10-01', 'expired'],
    [null, null, '2026-06-15', 'unspecified'], // どちらもない
  ] as const)('Issue90_REQ207_2_期間の内外の判定は開始日と終了日を含み片方だけならある方で決める（開始 %s・終了 %s・%s の日 → %s）', (from, to, on, expected) => {
    expect(validityOn(from, to, on)).toBe(expected)
  })

  it('Issue90_REQ207_2_HZ144_期間外の2つと期間の記録なしは13.4の文字で出し期間の記録なしを期間外と見せない', () => {
    expect(validityLabels).toEqual({
      within: '期間内',
      not_yet_valid: '期間外（開始日の前）',
      expired: '期間外（終了日の後）',
      unspecified: '期間の記録なし',
    })
  })
})
