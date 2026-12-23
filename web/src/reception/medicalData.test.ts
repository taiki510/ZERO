// 中途データの状態と警告つき受理の表示（#430、docs/specs/billing-medical-data.md 6.3〜6.6。REQ-502 の2・4）。
import { describe, expect, it } from 'vitest'
import { attentionSummary, billingCell, matchesBillingFilter } from './format'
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
  return { status, previousAttemptNotDelivered: false, needsInquiry: status === 'unknown', warningCode: null, partialRegistered: [], awaitingBillingMark: 'not_tried', submissionId: null, deletion: null, resendRequired: null, cancelledDiseaseCount: null, ...extra }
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

  it('REQ-503-7: 一部だけ登録は成功の文字にせず、レセコンに入った部分と入っていない部分を示す（送り直しの操作は出さない。画面B の試験）', () => {
    const cell = billingCell(row({ ...base, medicalData: md('partial', { partialRegistered: ['drugs'] }) }))
    expect(cell.text).toContain('一部だけ登録')
    // drugs は薬・検査・栄養指導の部分（「薬だけ」と書くと、入っている検査をもう一度入れて二重になる。billing-link-m3-ui.md 14.6）
    expect(cell.text).toContain('薬・検査・栄養指導だけ入り、病名が入っていない')
    expect(cell.attention).toBe(true)
  })

  it('REQ-501-4: 会計待ちの印が付かなかった受理は要対応にする', () => {
    const cell = billingCell(row({ ...base, medicalData: md('accepted', { awaitingBillingMark: 'failed' }) }))
    expect(cell.text).toContain('会計待ちが付いていない')
    expect(cell.attention).toBe(true)
  })

  it('HZ-171: 来院が受理でも中途データが未送信なら、列に「中途データ：未送信」を足す（「受理」だけで済んだと読ませない。billing-link-m3-ui.md 14.7）。要対応にはしない', () => {
    const cell = billingCell(row({ ...base, medicalData: md('not_submitted') }))
    expect(cell.text).toBe('受理／中途データ：未送信')
    expect(cell.attention).toBe(false)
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

describe('中途データを削除した後の行（billing-link-m3-ui.md 14.6・14.7。HZ-171・HZ-168）', () => {
  const deleted = (resendRequired: boolean | null, status: MedicalDataView['status'] = 'accepted') => row({ ...base, medicalData: md(status, { submissionId: 's-md-1', deletion: 'deleted', resendRequired }) })

  it('削除したまま送り直していなければ「受理」と出さず、要対応の件数・内訳と、「中途データ：未送信」の絞り込みに入る', () => {
    const r = deleted(true)
    expect(billingCell(r)).toEqual({ text: '受理／中途データ：要対応：削除済み（送り直していない）', attention: true })
    expect(matchesBillingFilter(r, 'attention')).toBe(true)
    expect(matchesBillingFilter(r, 'medical_data_not_sent')).toBe(true)
    expect(attentionSummary([r])).toBe('会計連携の要対応：1件（削除の後に送り直していない 1）')
  })

  it('送り直すものがあるかを読めなければ、送り直していない側に倒す（黙らない）', () => {
    expect(billingCell(deleted(null)).attention).toBe(true)
  })

  it('送り直すものがなければ「削除済み」とだけ出し、要対応にも未送信の絞り込みにも入れない（消えない要対応を作らない）', () => {
    const r = deleted(false)
    expect(billingCell(r)).toEqual({ text: '受理／中途データ：削除済み', attention: false })
    expect(matchesBillingFilter(r, 'medical_data_not_sent')).toBe(false)
    expect(attentionSummary([r])).toBe('会計連携の要対応：0件')
  })

  it('レセコンの受付を取り消した受付・取消の受付では、送り直しを促さない', () => {
    const stopped = row({ ...base, visitCancellation: 'cancelled', medicalData: md('accepted', { deletion: 'deleted', resendRequired: true }) })
    expect(billingCell(stopped)).toEqual({ text: '受理／中途データ：削除済み', attention: false })
    expect(matchesBillingFilter(stopped, 'medical_data_not_sent')).toBe(false)
    const cancelled = { ...deleted(true), status: 'cancelled' as const }
    expect(billingCell(cancelled).text).toBe('―')
    expect(matchesBillingFilter(cancelled, 'medical_data_not_sent')).toBe(false)
  })

  it('一部だけ登録を削除した行は、「一部だけ登録」の絞り込みに残さない（列にその文字が出ないため）', () => {
    expect(billingCell(deleted(true, 'partial')).text).not.toContain('一部だけ登録')
    expect(matchesBillingFilter(deleted(true, 'partial'), 'partial')).toBe(false)
  })

  it.each([
    ['deleting', '受理・削除を送信中', false, '会計連携の要対応：0件'],
    ['rejected', '受理・レセコンが削除を受け付けなかった', false, '会計連携の要対応：0件'],
    ['unknown', '受理・要対応：削除の結果が不明（照会が要る）', true, '会計連携の要対応：1件（不明 1）'],
    ['still_present', '受理・要対応：削除できず、レセコンに残っている', true, '会計連携の要対応：1件（削除できていない 1）'],
    ['not_delivered', '受理・要対応：削除が届かなかった', true, '会計連携の要対応：1件（削除できていない 1）'],
    ['auth_failure', '受理・要対応：削除を送れなかった（認証の失敗）', true, '会計連携の要対応：1件（削除できていない 1）'],
    ['other_terminal_in_use', '受理・要対応：削除を送れなかった（他端末使用中）', true, '会計連携の要対応：1件（削除できていない 1）'],
    ['something_new', '受理・要対応：削除の状態を読めない（something_new）', true, '会計連携の要対応：1件（削除できていない 1）'],
  ])('削除の状態 %s を「受理」だけにせず文字に出す', (deletion, text, attention, summary) => {
    const r = row({ ...base, medicalData: md('accepted', { deletion }) })
    expect(billingCell(r)).toEqual({ text: `受理／中途データ：${text}`, attention })
    expect(attentionSummary([r])).toBe(summary)
    expect(matchesBillingFilter(r, 'medical_data_not_sent')).toBe(false)
    expect(matchesBillingFilter(r, 'unknown')).toBe(deletion === 'unknown')
  })

  it('レセコンが削除を拒んだ行は、直すまで「送った後に変わった」で要対応に残る（「レセコンで直した」を記録すると外れる）', () => {
    const r = row({ ...base, changedAfterSubmission: { parts: ['prescriptions'] }, medicalData: md('accepted', { deletion: 'rejected' }) })
    expect(billingCell(r).attention).toBe(true)
    expect(attentionSummary([r])).toBe('会計連携の要対応：1件（送った後に変わった 1）')
  })
})
