// 中途データの状態と警告つき受理の表示（#430、docs/specs/billing-medical-data.md 6.3〜6.6。REQ-502 の2・4）。
import { describe, expect, it } from 'vitest'
import { billingCell, matchesBillingFilter } from './format'
import { parseBillingView, type BillingView, type MedicalDataView } from './api'

const base: BillingView = {
  status: 'accepted',
  previousAttemptNotDelivered: false,
  rejectionCategory: null,
  needsInquiry: false,
  sameDayVisitSubmittedElsewhere: false,
  mode: 'submission',
  linked: true,
  unknownCause: null,
}

function md(status: MedicalDataView['status'], extra: Partial<MedicalDataView> = {}): MedicalDataView {
  return { status, previousAttemptNotDelivered: false, needsInquiry: status === 'unknown', warningCode: null, partialRegistered: [], awaitingBillingMark: 'not_tried', submissionId: null, changedAfterSubmission: null, deletion: null, resendRequired: null, cancelledDiseaseCount: null, ...extra }
}

const row = (billing: BillingView) => ({ status: 'awaiting_billing' as const, billing })

describe('中途データと警告つき受理（REQ-502 の2・4）', () => {
  it('REQ-502-2: 来院の警告つき受理は受理と同じ文字にせず、符号を示して要対応の枠にする', () => {
    const cell = billingCell(row({ ...base, status: 'accepted_with_warning', warningCode: 'K2' }))
    expect(cell.text).not.toBe('受理')
    expect(cell.text).toContain('警告つき受理')
    expect(cell.text).toContain('K2')
    expect(cell.attention).toBe(true)
  })

  it('HZ-107: 中途データが不明の間は、照会で確かめるまでレセコンで手入力しないよう示す', () => {
    const cell = billingCell(row({ ...base, medicalData: md('unknown') }))
    expect(cell.text).toContain('中途データ：要対応：不明')
    expect(cell.text).toContain('レセコンで中途データを手で入れない')
    expect(cell.attention).toBe(true)
  })

  it('REQ-503-7: 一部だけ登録は成功の文字にせず、送り直さないよう示す', () => {
    const cell = billingCell(row({ ...base, medicalData: md('partial', { partialRegistered: ['drugs'] }) }))
    expect(cell.text).toContain('一部だけ登録')
    expect(cell.text).toContain('送り直さず')
    expect(cell.attention).toBe(true)
  })

  it('REQ-501-4: 会計待ちの印が付かなかった受理は要対応にする', () => {
    const cell = billingCell(row({ ...base, medicalData: md('accepted', { awaitingBillingMark: 'failed' }) }))
    expect(cell.text).toContain('会計待ちが付いていない')
    expect(cell.attention).toBe(true)
  })

  it('中途データの送信がなければ、列の文字は来院の送信のまま', () => {
    expect(billingCell(row({ ...base, medicalData: md('not_submitted') })).text).toBe('受理')
  })

  it('HZ-107: 照会で見つからなかった中途データ（未送信・前回は届かなかった）は、来院の送信と同じ文字で要対応にする', () => {
    const cell = billingCell(row({ ...base, medicalData: md('not_submitted', { previousAttemptNotDelivered: true }) }))
    expect(cell.text).toBe('受理／中途データ：要対応：未送信（前回は届かなかった）')
    expect(cell.attention).toBe(true)
  })

  it('HZ-107: 前回が届かなかった中途データは「会計連携の要対応だけ」の絞り込みに入る', () => {
    expect(matchesBillingFilter(row({ ...base, medicalData: md('not_submitted', { previousAttemptNotDelivered: true }) }), 'attention')).toBe(true)
    expect(matchesBillingFilter(row({ ...base, medicalData: md('not_submitted') }), 'attention')).toBe(false)
  })

  it('HZ-107: サーバーの中途データの previousAttemptNotDelivered を読む', () => {
    const view = parseBillingView({
      status: 'accepted',
      mode: 'submission',
      linked: true,
      medicalData: { status: 'not_submitted', previousAttemptNotDelivered: true, needsInquiry: false, partialRegistered: [], awaitingBillingMark: 'not_tried' },
    })
    expect(view.medicalData?.previousAttemptNotDelivered).toBe(true)
  })

  it('REQ-502-4: 絞り込みは、来院と中途データのどちらかの状態が当たる受付を出す', () => {
    expect(matchesBillingFilter(row({ ...base, medicalData: md('accepted_with_warning', { warningCode: 'W01' }) }), 'accepted_with_warning')).toBe(true)
    expect(matchesBillingFilter(row({ ...base, status: 'accepted_with_warning', warningCode: 'K2', medicalData: md('accepted') }), 'accepted_with_warning')).toBe(true)
    expect(matchesBillingFilter(row({ ...base, medicalData: md('partial', { partialRegistered: ['drugs'] }) }), 'partial')).toBe(true)
    expect(matchesBillingFilter(row({ ...base, medicalData: md('unknown') }), 'unknown')).toBe(true)
    expect(matchesBillingFilter(row({ ...base, medicalData: md('accepted') }), 'accepted_with_warning')).toBe(false)
    expect(matchesBillingFilter(row({ ...base, medicalData: md('accepted') }), 'partial')).toBe(false)
  })

  it('サーバーの新しい状態の値（警告つき受理・一部だけ登録・中途データ）を読める', () => {
    const view = parseBillingView({
      status: 'accepted_with_warning',
      warningCode: 'K2',
      mode: 'submission',
      linked: true,
      medicalData: { status: 'partial', partialRegistered: ['drugs'], awaitingBillingMark: 'not_tried', needsInquiry: false },
    })
    expect(view.status).toBe('accepted_with_warning')
    expect(view.warningCode).toBe('K2')
    expect(view.medicalData?.status).toBe('partial')
    expect(view.medicalData?.partialRegistered).toEqual(['drugs'])
  })
})
