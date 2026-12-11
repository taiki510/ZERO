// 受付の保険の対話（docs/specs/reception-insurance.md 6.4節。#530）を、偽のAPIで確かめる。
// HZ-145：選んだ後に保険が取り消された・直された（古い版になった）とき、画面で外して選び直せること（#657 のレビューの必須）。
// 架空の患者・保険番号だけを使う。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { EncounterRow } from './api'
import { InsuranceDialog } from './InsuranceDialog'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const row = {
  encounterId: 'e-1',
  status: 'accepted',
  patientId: 'p-1',
  patientNumber: '12340',
  name: '架空　太郎',
  nameKana: 'カクウ　タロウ',
  birthDate: '1980-01-01',
  age: 46,
  sex: 'male',
  hasSameKana: false,
  hasActiveIdentityLink: false,
  acceptedAt: '2026-12-04T00:02:00Z',
  department: { id: 'dep-1', code: '01', name: '内科' },
  attendingPhysician: { staffId: 'd-1', displayName: '架空 一郎' },
  visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null },
  recordsAllVoided: false,
  appointmentId: null,
  labDueCount: 0,
  eligibility: 'none',
  insuranceSelected: true,
} as unknown as EncounterRow

const member = (position: number, kind: string, insuranceId: string, versionId: string, over: Record<string, unknown> = {}) => ({
  position,
  kind,
  insuranceId,
  insuranceVersionId: versionId,
  validity: 'within',
  isCurrentVersion: true,
  insuranceRetracted: false,
  ...over,
})

// 主保険 M（今の版）、公費 P1（選んだ後に取り消された）、公費 P2（選んだ後に直され、今は版 p2-v2）。
const encounter = {
  encounterId: 'e-1',
  patientId: 'p-1',
  serviceDate: '2026-12-04',
  insuranceSelection: {
    selectionId: 'sel-1',
    eligibility: 'none',
    members: [
      member(0, 'medical', 'm', 'm-v1'),
      member(1, 'public_expense', 'p1', 'p1-v1', { insuranceRetracted: true }),
      member(2, 'public_expense', 'p2', 'p2-v1', { isCurrentVersion: false }),
    ],
  },
  eligibilityChecks: [],
  eligibility: 'none',
}

const candidates = {
  patientId: 'p-1',
  insurances: [
    { insuranceId: 'm', kind: 'medical', currentVersion: { versionId: 'm-v1', insurerNumber: '06139998', validFrom: null, validTo: null } },
    { insuranceId: 'p2', kind: 'public_expense', currentVersion: { versionId: 'p2-v2', payerNumber: '54139990', validFrom: null, validTo: null } },
  ],
}

type Post = { url: string; body: Record<string, unknown> }

function fakeServer(selects: (() => Response)[]) {
  const posts: Post[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') === 'POST') {
        posts.push({ url, body: JSON.parse(String(init?.body)) as Record<string, unknown> })
        const next = selects.shift()
        return next ? next() : json({}, 500)
      }
      if (url === '/api/encounters/e-1') return json(encounter)
      if (url === '/api/patients/p-1/insurances') return json(candidates)
      return new Response('', { status: 404 })
    }),
  )
  return posts
}

const selectionOk = () => json({ selectionId: 'sel-2', eligibility: 'none', members: [member(0, 'medical', 'm', 'm-v1')] }, 201)
const retracted = () => json({ type: 'urn:zero:problem:insurance-retracted', title: 'x', status: 409 }, 409)

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('受付の保険の対話：選んだ後に保険が取り消された・直されたとき（HZ-145、reception-insurance.md 6.4節）', () => {
  it('HZ-145：取り消された公費と古い版の公費は選ぶ欄に入れず、外したことを知らせる。そのまま送ると古い版を送らない', async () => {
    const posts = fakeServer([selectionOk])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)

    expect(await screen.findByText(/要確認：この保険は取り消されました/)).toBeTruthy()
    expect(screen.getByText(/要確認：選んだ後に保険が直されました/)).toBeTruthy()
    expect(screen.getByText(/取り消された保険・選んだ後に直された保険（2 件）は、選ぶ欄に入れていません/)).toBeTruthy()
    // 主保険は今の版なので選んだまま。直された公費の今の版は、黙って選んだことにしない。
    expect((within(screen.getByRole('group', { name: /主保険（1つまで）/ })).getByRole('radio', { name: /主保険 06139998/ }) as HTMLInputElement).checked).toBe(true)
    expect((screen.getByRole('checkbox', { name: /公費 54139990/ }) as HTMLInputElement).checked).toBe(false)

    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts).toHaveLength(1)
    expect(posts[0].body.medical).toBe('m-v1')
    expect(posts[0].body.publicExpenses).toEqual([])
    expect(posts[0].body.expectedSelectionId).toBe('sel-1')
  })

  it('HZ-145：直された公費の今の版を選び直すと、今の版だけを送る（同じ件の古い版を一緒に送らない）', async () => {
    const posts = fakeServer([selectionOk])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)

    fireEvent.click(await screen.findByRole('checkbox', { name: /公費 54139990/ }))
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts[0].body.publicExpenses).toEqual(['p2-v2'])
  })

  it('HZ-145：409（取り消された保険が含まれる）の後に読み直しても、取り消された版を戻さず、次の送信は通る', async () => {
    const posts = fakeServer([retracted, selectionOk])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)

    fireEvent.click(await screen.findByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText(/取り消された保険が含まれています。読み直しました。/)
    await waitFor(() => expect((screen.getByRole('button', { name: 'この保険で受け付ける' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts).toHaveLength(2)
    for (const p of posts) {
      expect(p.body.publicExpenses).not.toContain('p1-v1')
      expect(p.body.publicExpenses).not.toContain('p2-v1')
    }
  })
})
