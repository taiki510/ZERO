// 実装前の受入テスト。リスクA。実装より先に、実装者とは別に qa が書いた（#543：受付一覧の会計連携の列）。
// 画面の設計：docs/specs/billing-link-m3-ui.md 14.7・14.12 の MD-V8・MD-V9。危険事象：HZ-171（来院の「受理」だけが見え、中途データも送れたと読む）。
// サーバーの応答の形から読む（parseBillingView を通す）。印（changedAfterSubmission）は来院の状態の側に入る。
import { describe, expect, it } from 'vitest'
import { attentionSummary, billingCell, matchesBillingFilter } from './format'
import { parseBillingView, type EncounterStatus } from './api'

type Raw = Record<string, unknown>
const md = (status: string, extra: Raw = {}): Raw => ({ status, previousAttemptNotDelivered: false, needsInquiry: false, partialRegistered: [], awaitingBillingMark: 'not_tried', submissionId: null, deletion: null, ...extra })
const row = (billing: Raw, status: EncounterStatus = 'awaiting_billing') => ({
  status,
  billing: parseBillingView({ status: 'accepted', mode: 'submission', linked: true, medicalData: md('not_submitted'), ...billing }),
})
const linkOnly: Raw = { status: 'not_submitted', mode: 'receipt_visit_link', linked: true }

describe('MD-V9：来院が済み、中途データが未送信の行', () => {
  it.each([
    ['受理', row({}), '受理／中途データ：未送信'],
    ['受理（会計済み）', row({}, 'settled'), '受理／中途データ：未送信'],
    ['結び付け済み（診察終了）', row(linkOnly, 'examination_finished'), '結び付け済み／中途データ：未送信'],
  ])('MD-V9_%s：「中途データ：未送信」を出し、要対応にしない', (_name, r, text) => {
    expect(billingCell(r).text).toBe(text)
    expect(billingCell(r).attention).toBe(false)
    expect(matchesBillingFilter(r, 'attention')).toBe(false)
    expect(attentionSummary([r])).toBe('会計連携の要対応：0件')
  })

  it('MD-V9_警告つき受理：「中途データ：未送信」を足しても、来院の注意は残る', () => {
    const cell = billingCell(row({ status: 'accepted_with_warning', warningCode: 'K2' }))
    expect(cell.text).toContain('警告つき受理')
    expect(cell.text).toContain('／中途データ：未送信')
    expect(cell.attention).toBe(true)
  })

  it.each([
    ['結び付け済み・診察の途中', row(linkOnly, 'in_examination')],
    ['取消の受付', row({}, 'cancelled')],
    ['来院が未送信', row({ status: 'not_submitted', linked: false })],
    ['来院が不明', row({ status: 'unknown', linked: false })],
  ])('MD-V9_%s：「中途データ：未送信」を出さない（まだ送る番でない）', (_name, r) => {
    expect(billingCell(r).text).not.toContain('中途データ：未送信')
  })
})

describe('MD-V8（受付一覧の側）：「送った後に変わった」', () => {
  const changed = (parts: string[]) => ({ changedAfterSubmission: { parts, lastChangedAt: '2026-12-18T05:34:00Z' }, medicalData: md('accepted', { submissionId: 's-md-1', awaitingBillingMark: 'marked' }) })

  it.each([[['lab_orders']], [['nutrition']], [['lab_orders', 'nutrition']], [['something_new']]])('MD-V8_%j：文字と注意の形で出し、要対応の件数と内訳に入る（部分の名前・中身は一覧に出さない）', (parts) => {
    const r = row(changed(parts))
    const cell = billingCell(r)
    expect(cell.text).toContain('／送った後に変わった')
    expect(cell.text).toContain('受理')
    expect(cell.text).not.toMatch(/lab_orders|nutrition|something_new/)
    expect(cell.attention).toBe(true)
    expect(matchesBillingFilter(r, 'attention')).toBe(true)
    expect(attentionSummary([r, row({ medicalData: md('accepted') })])).toMatch(/^会計連携の要対応：1件（.*送った後に変わった 1.*）$/)
  })

  it('MD-V8_来院だけを送った受付の印でも出す。取消の受付には出さない', () => {
    const visitOnly = { changedAfterSubmission: { parts: ['records'], lastChangedAt: '2026-12-18T05:34:00Z' } }
    expect(billingCell(row(visitOnly)).text).toContain('送った後に変わった')
    expect(billingCell(row(visitOnly, 'cancelled')).text).toBe('―')
  })

  it('MD-V8_印がなければ出さない', () => {
    expect(billingCell(row({ medicalData: md('accepted') })).text).toBe('受理／中途データ：受理')
  })
})
