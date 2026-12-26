// 予診済み（pre_examined）の受付の、会計まわりの表示（#531、docs/specs/preinterview.md 6.6・11.1 の PI-19。HZ-134）。
// 受付一覧（reception/format.ts）と画面B（billing/format.ts）の文字の決め方だけを確かめる。画面に出た見え方と、診察画面・処方の面は exam.test.tsx など。
// 比べのために「診察終了」も同じ中身で当て、同じ文字にならないこと（状態で分ける所が効いていること）を確かめる。値はすべて架空。
import { describe, expect, it } from 'vitest'
import type { BillingState } from '../billing/api'
import { guideOf } from '../billing/format'
import { parseBillingView, type BillingView, type EncounterStatus } from './api'
import { attentionSummary, billingCell, canCancelEncounter, cancelHint, matchesBillingFilter, waitingText } from './format'

const medicalNotSubmitted = {
  status: 'not_submitted', previousAttemptNotDelivered: false, needsInquiry: false, partialRegistered: [], awaitingBillingMark: 'not_tried', submissionId: null, deletion: null,
}
/** サーバーの応答の形から読む。 */
const view = (over: Record<string, unknown> = {}): BillingView => parseBillingView({ status: 'not_submitted', mode: 'submission', linked: false, ...over })
const row = (status: EncounterStatus, billing: BillingView) => ({ status, billing })
const state = (over: Record<string, unknown> = {}): BillingState => ({ ...view(over), submissionId: null, lastAttempt: null, externalVisitRef: null, serverNow: '2026-12-04T01:00:00Z' })

describe('PI-19・HZ-134（会計の表示の文字だけ）：予診済みは「診察の前」の側に入る', () => {
  it('受付一覧の会計連携の列：ZERO から送る形では「―（診察の後）」で、送り忘れの「未送信」と出さない', () => {
    expect(billingCell(row('pre_examined', view()))).toEqual({ text: '―（診察の後）', attention: false })
    expect(billingCell(row('examination_finished', view()))).toEqual({ text: '未送信', attention: false })
  })

  it('受付一覧の会計連携の列と見出し：レセコンの受付に結び付ける形では「未結び付け」で、要対応に数えない', () => {
    const unlinked = view({ mode: 'receipt_visit_link' })
    expect(billingCell(row('pre_examined', unlinked))).toEqual({ text: '未結び付け', attention: false })
    expect(matchesBillingFilter(row('pre_examined', unlinked), 'attention')).toBe(false)
    expect(attentionSummary([row('pre_examined', unlinked)])).toBe('会計連携の要対応：0件')
    expect(billingCell(row('examination_finished', unlinked))).toEqual({ text: '要対応：未結び付け', attention: true })
    expect(attentionSummary([row('examination_finished', unlinked)])).toBe('会計連携の要対応：1件（未結び付け 1）')
  })

  it('受付一覧の会計連携の列：結び付け済みでも、まだ送る番でない「中途データ：未送信」を出さない', () => {
    const linked = view({ mode: 'receipt_visit_link', linked: true, medicalData: medicalNotSubmitted })
    expect(billingCell(row('pre_examined', linked))).toEqual({ text: '結び付け済み', attention: false })
    expect(matchesBillingFilter(row('pre_examined', linked), 'medical_data_not_sent')).toBe(false)
    expect(billingCell(row('examination_finished', linked)).text).toBe('結び付け済み／中途データ：未送信')
  })

  it('受付一覧の待ち時間と取消：待っている受付として待ち時間を出し、取り消せる（取り消せない理由の文を出さない）', () => {
    expect(waitingText({ status: 'pre_examined', acceptedAt: '2026-12-04T00:02:00Z' }, '2026-12-04T00:39:00Z')).toBe('37分')
    expect(canCancelEncounter({ status: 'pre_examined', recordsAllVoided: false })).toBe(true)
    expect(cancelHint({ status: 'pre_examined', recordsAllVoided: false })).toBeNull()
  })

  it('画面B：ZERO から送る形では、診察が終わってから送れると出し、送信を押せない', () => {
    expect(guideOf({ status: 'pre_examined' }, true, state())).toEqual({ text: '診察が終わり、記録が確定してから送れます', attention: false, action: 'send', actionDisabled: true })
    expect(guideOf({ status: 'examination_finished' }, true, state()).actionDisabled).toBe(false)
  })

  it('画面B：レセコンの受付に結び付ける形で未結び付けでも、要対応（late）にしない', () => {
    const before = guideOf({ status: 'pre_examined' }, true, state({ mode: 'receipt_visit_link' }))
    expect(before.attention).toBe(false)
    expect(before.text).toMatch(/^この受付は、まだレセコンの受付に結び付いていません。/)
    expect(before.action).toBeNull()
    const after = guideOf({ status: 'examination_finished' }, true, state({ mode: 'receipt_visit_link' }))
    expect(after.attention).toBe(true)
    expect(after.text).toMatch(/^要対応：/)
  })
})
