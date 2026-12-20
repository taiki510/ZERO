// 画面B の中途データの直し（BL-5）の、押した後の流れの試験（実装の試験。PR #934 のコード M1・臨床安全 M1・M2・画面 M3・動作確認 M2・M3）。
// 画面の設計：docs/specs/diseases-ui.md 14.16。API：billing-link-m3.md 12.4・12.5。危険事象：HZ-107（二重）・HZ-111（送り忘れ）・HZ-156。
// 偽のサーバーの応答は本物の形にそろえる：「送った後に変わった」の印は来院の状態（state）の側にだけ入り、medicalData の側は常に null（SubmissionLedger）。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const taro = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const detail = {
  ...taro,
  age: 46,
  hasSameKana: true,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}

const acceptedAt = '2026-12-18T00:31:00Z' // 2026/12/18 09:31（Asia/Tokyo）
const serverNow = '2026-12-19T05:55:00Z'

type Md = { status?: string; deletion?: string | null; resendRequired?: boolean | null; cancelledDiseaseCount?: number | null }

function medicalData(o: Md) {
  return {
    status: o.status ?? 'accepted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    sameDayVisitSubmittedElsewhere: false,
    submissionId: 's-md-2',
    lastAttempt: null,
    externalVisitRef: null,
    differentItems: null,
    unknownCause: null,
    warningCode: null,
    partialRegistered: [],
    awaitingBillingMark: 'marked',
    changedAfterSubmission: null,
    receiptVisitCancellation: null,
    visitCancellation: null,
    deletion: o.deletion ?? null,
    automaticResend: null,
    automaticSend: null,
    serverNow,
    resendRequired: o.resendRequired ?? null,
    cancelledDiseaseCount: o.cancelledDiseaseCount ?? 1,
  }
}

function visitState(changed: boolean) {
  return {
    status: 'accepted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    sameDayVisitSubmittedElsewhere: false,
    mode: 'submission',
    linked: true,
    unknownCause: null,
    submissionId: 's-visit-1',
    lastAttempt: { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null },
    externalVisitRef: 'V-0001',
    serverNow,
    changedAfterSubmission: changed ? { parts: ['diseases'], lastChangedAt: '2026-12-18T05:34:00Z' } : null,
  }
}

type Sent = { url: string; body: Record<string, unknown> }

/** POST の応答を、送られた順に返す（足りなければ最後のものを繰り返す）。'network' は通信の失敗。 */
type Reply = Response | 'network'

function scene(opts: { encounterStatus?: 'awaiting_billing' | 'settled'; md?: Md; changed?: boolean; replies?: (() => Reply)[] }) {
  const sent: Sent[] = []
  let ledgerReads = 0
  const replies = opts.replies ?? [() => json({})]
  const state = visitState(opts.changed ?? true)
  const md = medicalData(opts.md ?? {})
  const status = opts.encounterStatus ?? 'awaiting_billing'
  const row = {
    encounterId: 'e-1',
    status,
    patientId: taro.patientId,
    patientNumber: taro.patientNumber,
    name: taro.name,
    nameKana: taro.nameKana,
    birthDate: taro.birthDate,
    age: 46,
    sex: taro.sex,
    hasSameKana: true,
    hasActiveIdentityLink: false,
    acceptedAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'first',
    billing: { ...state, medicalData: md },
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      if (method === 'POST') {
        sent.push({ url, body: JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown> })
        const r = replies[Math.min(sent.length - 1, replies.length - 1)]()
        if (r === 'network') throw new TypeError('Failed to fetch')
        return r
      }
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') return json({ serviceDate: '2026-12-18', serverNow, items: [row] })
      if (url === '/api/encounters/e-1')
        return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-18', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'first', status })
      if (url === '/api/encounters/e-1/billing-submissions') {
        ledgerReads++
        return json({
          state,
          attempts: [state.lastAttempt],
          visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
          medicalData: md,
        })
      }
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: '12345', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return { sent, ledgerReads: () => ledgerReads }
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600,
}

async function openBilling() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  return screen.findByRole('region', { name: /2\. 会計連携の状態/ })
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const dialog = () => screen.findByRole('dialog')
const notBody = () => expect(document.activeElement).not.toBe(document.body)

beforeEach(() => {
  // 前の日（2026/12/18）の受付を、翌日（2026/12/19）に開く。日付だけを偽にする（待ちの時計は本物のまま）。
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-19T05:55:00Z'))
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('BL-5・14.16：画面B の中途データの直しの、確かめの窓と本文', () => {
  it('14.16_12.12_削除の窓に、患者の枠・対象の受付（前の日の診療日・時刻・診療科・担当医・状態。「本日」なし）・レセコンの受付を出し、本文は画面B の受付・患者と今の中途データの送信', async () => {
    const s = scene({})
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '中途データを削除する' }))
    const d = await dialog()
    const t = norm(d)
    expect(t).toContain('対象の患者：')
    expect(t).toContain('0001234')
    // norm は全角の空白も1つの半角の空白にする
    expect(t).toContain('架空 太郎')
    expect(t).toContain('同じ読みの患者あり')
    expect(t).toContain('対象の受付：2026/12/18 09:31 受付 内科 担当 架空 一郎 会計待ち')
    expect(t).not.toContain('本日')
    expect(t).toContain('レセコンの受付：V-0001')
    expect(t).toContain('この受付（2026/12/18）の中途データを削除します。')
    // 最初のフォーカスは見出し（Enter 1回で送らない。UI-5-4）
    expect(document.activeElement).toBe(within(d).getByRole('heading', { name: '中途データを削除する' }))
    fireEvent.click(within(d).getByRole('button', { name: '中途データを削除する' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-2/deletions')
    expect(s.sent[0].body.patientId).toBe('p-1')
    expect(s.sent[0].body.encounterId).toBe('e-1')
    expect(typeof s.sent[0].body.idempotencyKey).toBe('string')
  })

  it('14.16_今日の受付なら、対象の受付の札に「（本日）」を添える', async () => {
    vi.setSystemTime(new Date('2026-12-18T05:55:00Z'))
    scene({})
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '中途データを削除する' }))
    expect(norm(await dialog())).toContain('対象の受付：2026/12/18 09:31 受付（本日） 内科')
  })

  it('14.16_［レセコンで直した］の窓にも対象の受付を出し、本文は kind=fixed_at_receipt・今の中途データの送信・画面B の患者。記録の後は完了の知らせにフォーカス（body でない）', async () => {
    const s = scene({})
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: 'レセコンで直した' }))
    const d = await dialog()
    expect(norm(d)).toContain('対象の受付：2026/12/18 09:31 受付 内科')
    fireEvent.click(within(d).getByRole('button', { name: 'レセコンで直したと記録する' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/billing-manual-resolutions')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', kind: 'fixed_at_receipt', submissionId: 's-md-2' })
    const done = await screen.findByText(/レセコンで直したと記録しました（\d\d:\d\d）。/)
    await waitFor(() => expect(document.activeElement).toBe(done))
  })

  it('14.16_削除済み・送り直しが要るときだけ［新しい内容で送り直す］を出し、本文は replacesSubmissionId（今の中途データの送信）・画面B の患者。窓に対象の受付', async () => {
    const s = scene({ md: { deletion: 'deleted', resendRequired: true } })
    await openBilling()
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    fireEvent.click(await screen.findByRole('button', { name: '新しい内容で送り直す' }))
    const d = await dialog()
    expect(norm(d)).toContain('対象の受付：2026/12/18 09:31 受付 内科')
    fireEvent.click(within(d).getByRole('button', { name: '新しい内容で送り直す' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/medical-data-submissions')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-2' })
    expect(typeof s.sent[0].body.idempotencyKey).toBe('string')
  })

  it('14.16_会計済みの受付の削除の窓に、すすめない文を出す', async () => {
    scene({ encounterStatus: 'settled' })
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '中途データを削除する' }))
    const t = norm(await dialog())
    expect(t).toContain('会計済みの受付です。中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。')
    expect(t).toContain('会計済み')
  })

  it('14.16_HZ-107_中途データが不明（unknown）の間は、印があっても削除・レセコンで直した・送り直しを出さない', async () => {
    scene({ md: { status: 'unknown' } })
    const state = await openBilling()
    await within(state).findByText(/中途データ/)
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'レセコンで直した' })).toBeNull()
    expect(screen.queryByRole('button', { name: '新しい内容で送り直す' })).toBeNull()
  })

  it('14.16_削除がレセコンに拒まれた（rejected）ときは［レセコンで直した］だけを出す', async () => {
    scene({ md: { deletion: 'rejected' } })
    await openBilling()
    expect(await screen.findByRole('button', { name: 'レセコンで直した' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    expect(screen.queryByRole('button', { name: '新しい内容で送り直す' })).toBeNull()
  })

  it('14.16_送った後に変わった印がなく、一部だけ登録でもなければ、削除・レセコンで直したを出さない（印は来院の状態の側で読む）', async () => {
    scene({ changed: false, md: { cancelledDiseaseCount: 0 } })
    const state = await openBilling()
    await within(state).findByText(/中途データ/)
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'レセコンで直した' })).toBeNull()
  })
})

describe('BL-5・14.16：結果が分からないとき・二重に送らない（HZ-107・HZ-111）', () => {
  it('14.16_削除が 503 なら窓を閉じ、［削除されたか確かめる］にフォーカス。通信の失敗の後も、確かめ直しは同じ idempotencyKey・同じ本文で送り、結果が分かるまでほかの操作を出さない', async () => {
    const s = scene({ replies: [() => problem(503, 'commit-outcome-unknown'), () => 'network', () => json({})] })
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '中途データを削除する' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '中途データを削除する' }))
    const retry = await screen.findByRole('button', { name: '削除されたか確かめる' })
    await waitFor(() => expect(document.activeElement).toBe(retry))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByRole('button', { name: 'レセコンで直した' })).toBeNull()
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    fireEvent.click(retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    // 通信の失敗：まだ分からないので、同じ操作のまま、フォーカスは［削除されたか確かめる］
    const retry2 = await screen.findByRole('button', { name: '削除されたか確かめる' })
    await waitFor(() => expect(document.activeElement).toBe(retry2))
    fireEvent.click(retry2)
    await waitFor(() => expect(s.sent).toHaveLength(3))
    expect(s.sent[1]).toEqual(s.sent[0])
    expect(s.sent[2]).toEqual(s.sent[0])
    const done = await screen.findByText(/中途データの削除を送りました（\d\d:\d\d）。/)
    await waitFor(() => expect(document.activeElement).toBe(done))
    expect(screen.queryByRole('button', { name: '削除されたか確かめる' })).toBeNull()
  })

  it('14.16_送り直しが通信の失敗なら、［送り直されたか確かめる］は同じ idempotencyKey・同じ replacesSubmissionId で送る', async () => {
    const s = scene({ md: { deletion: 'deleted', resendRequired: true }, replies: [() => 'network', () => json({})] })
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '新しい内容で送り直す' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '新しい内容で送り直す' }))
    const retry = await screen.findByRole('button', { name: '送り直されたか確かめる' })
    await waitFor(() => expect(document.activeElement).toBe(retry))
    fireEvent.click(retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1]).toEqual(s.sent[0])
    await screen.findByText(/新しい内容で中途データを送り直しました/)
  })

  it('14.16_UI-7-6_窓を［やめる］で閉じるとフォーカスは開いた操作に戻り、何も送らない。窓を開き直すと新しい idempotencyKey、完了の後の別の操作も新しい鍵', async () => {
    const s = scene({ replies: [() => json({}), () => json({})] })
    await openBilling()
    const del = await screen.findByRole('button', { name: '中途データを削除する' })
    fireEvent.click(del)
    fireEvent.click(within(await dialog()).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '中途データを削除する' })))
    expect(s.sent).toHaveLength(0)
    // Esc でも同じ
    fireEvent.click(screen.getByRole('button', { name: '中途データを削除する' }))
    fireEvent.keyDown(await dialog(), { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '中途データを削除する' })))
    // 開き直して送る
    fireEvent.click(screen.getByRole('button', { name: '中途データを削除する' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '中途データを削除する' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    await screen.findByText(/中途データの削除を送りました/)
    // 次の操作（画面を読み直した後も同じ状態の偽のサーバー）は新しい鍵
    await waitFor(() => expect(screen.getByRole('button', { name: 'レセコンで直した' })).toHaveProperty('disabled', false))
    fireEvent.click(screen.getByRole('button', { name: 'レセコンで直した' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: 'レセコンで直したと記録する' }))
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
  })

  it('14.16_409 なら窓を閉じて何も送っていないことと次にすることを書き、知らせにフォーカスを置き、画面B を読み直す。次の操作は新しい鍵', async () => {
    const s = scene({ replies: [() => problem(409, 'no-prescriptions-to-resend'), () => json({})] })
    await openBilling()
    const reads = s.ledgerReads()
    fireEvent.click(await screen.findByRole('button', { name: '中途データを削除する' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '中途データを削除する' }))
    const err = await screen.findByText(/ZERO から送り直せる処方・病名がありません。削除していません/)
    await waitFor(() => expect(document.activeElement).toBe(err))
    expect(norm(err)).toContain('［レセコンで直した］を押してください')
    await waitFor(() => expect(s.ledgerReads()).toBeGreaterThan(reads))
    await waitFor(() => expect(screen.getByRole('button', { name: '中途データを削除する' })).toHaveProperty('disabled', false))
    fireEvent.click(screen.getByRole('button', { name: '中途データを削除する' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '中途データを削除する' }))
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
  })

  it('14.16_409 receipt-medical-data-exists は「もう一度」でなく、レセコンを確かめるよう書く', async () => {
    scene({ md: { deletion: 'deleted', resendRequired: true }, replies: [() => problem(409, 'receipt-medical-data-exists')] })
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '新しい内容で送り直す' }))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '新しい内容で送り直す' }))
    const err = await screen.findByText(/削除したはずの中途データが残っています。送り直していません。/)
    await waitFor(() => expect(document.activeElement).toBe(err))
    notBody()
  })

  it('14.16_送信の間は窓の操作を押せず、二度押しでも要求は1件', async () => {
    let release: (r: Response) => void = () => undefined
    const s = scene({ replies: [() => json({})] })
    const base = globalThis.fetch
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if ((init?.method ?? 'GET') === 'POST') {
          s.sent.push({ url: String(input), body: JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown> })
          return new Promise<Response>((r) => (release = r))
        }
        return base(input, init)
      }),
    )
    await openBilling()
    fireEvent.click(await screen.findByRole('button', { name: '中途データを削除する' }))
    const d = await dialog()
    const go = within(d).getByRole('button', { name: '中途データを削除する' })
    fireEvent.click(go)
    fireEvent.click(go)
    await waitFor(() => expect(within(d).getByRole('button', { name: '送っています…' })).toHaveProperty('disabled', true))
    expect(within(d).getByRole('button', { name: 'やめる' })).toHaveProperty('disabled', true)
    expect(s.sent).toHaveLength(1)
    await act(async () => release(json({})))
    await screen.findByText(/中途データの削除を送りました/)
  })
})
