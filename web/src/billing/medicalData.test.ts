// 画面B の、警告つき受理・一部だけ登録・K3 の拒否の文（#430、docs/specs/billing-medical-data.md 5.1・6.5・6.7）。
import { describe, expect, it } from 'vitest'
import type { Attempt, AttemptOutcome, BillingState } from './api'
import { guideOf, outcomeLabel } from './format'

const base: BillingState = {
  status: 'not_submitted',
  previousAttemptNotDelivered: false,
  rejectionCategory: null,
  needsInquiry: false,
  sameDayVisitSubmittedElsewhere: false,
  mode: 'submission',
  linked: false,
  unknownCause: null,
  submissionId: 's-1',
  lastAttempt: null,
  externalVisitRef: null,
  serverNow: '2026-12-04T01:55:00Z',
}

const attempt = (outcome: AttemptOutcome, errorCode: string | null = null): Attempt => ({
  attemptNumber: 1,
  mode: 'send',
  startedAt: '2026-12-04T01:50:00Z',
  finishedAt: '2026-12-04T01:51:00Z',
  outcome,
  errorCode,
  unknownCause: null,
})

const finished = { status: 'examination_finished' as const }

describe('画面B の警告つき受理と K3 の拒否', () => {
  it('REQ-502-2: 来院の警告つき受理は受理と別の文で、符号を示し、要対応にする', () => {
    const g = guideOf(finished, true, { ...base, status: 'accepted_with_warning', warningCode: 'K2', externalVisitRef: 'V-0001', lastAttempt: attempt('accepted_with_warning', 'K2') })
    expect(g.text).toContain('警告つき')
    expect(g.text).toContain('K2')
    expect(g.attention).toBe(true)
    expect(g.action).toBeNull()
    expect(outcomeLabel({ outcome: 'accepted_with_warning' })).toBe('警告つき受理')
  })

  it('HZ-106: K3（患者番号のない受付）の拒否は、レセコンに残った受付を削除してから送り直すよう示す', () => {
    const g = guideOf(finished, true, { ...base, status: 'rejected', rejectionCategory: 'business_error', lastAttempt: attempt('rejected', 'K3') })
    expect(g.text).toContain('K3')
    expect(g.text).toContain('レセコンに残った受付を削除')
    expect(g.action).toBe('resend')
  })

  it('ほかの符号の拒否は今までの文のまま', () => {
    const g = guideOf(finished, true, { ...base, status: 'rejected', rejectionCategory: 'business_error', lastAttempt: attempt('rejected', '10') })
    expect(g.text).not.toContain('削除')
  })
})
