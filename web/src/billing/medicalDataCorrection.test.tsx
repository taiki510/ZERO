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

/** 中途データの下見（billing-medical-data.md 6.1。節3 の表と、削除・送る窓が使う）。送れる形で、病名が1件だけある。 */
const preview = (over: Record<string, unknown> = {}) => ({
  patientId: 'p-1',
  encounterId: 'e-1',
  externalPatientNumber: '12345',
  contentsVersion: 'cv-1',
  drugs: [],
  diseases: [{ versionId: 'dv-1', name: '架空病名', coded: true, modifiers: [], changeKind: 'registration', primary: true, suspected: false, startedOn: '2026-12-01', outcome: 'none', outcomeOn: null }],
  labs: [],
  nutrition: [],
  labsNotSent: [],
  nutritionRequestsAwaitingRecord: 0,
  blockers: [],
  ...over,
})

type Sent = { url: string; body: Record<string, unknown> }

/** POST の応答を、送られた順に返す（足りなければ最後のものを繰り返す）。'network' は通信の失敗。 */
type Reply = Response | 'network'

type Gate = { readonly wait: Promise<void>; readonly open: () => void }
const gate = (): Gate => {
  let open: () => void = () => undefined
  const wait = new Promise<void>((resolve) => (open = resolve))
  return { wait, open }
}
type Live = {
  md: ReturnType<typeof medicalData>
  state: ReturnType<typeof visitState>
  version: string | null
  diseaseName: string
  ledgerGate: Gate | null
  previewGates: Gate[]
  readonly reads: string[]
}

function scene(opts: { encounterStatus?: 'awaiting_billing' | 'settled'; md?: Md; changed?: boolean; blockers?: unknown[] | 'unreadable'; replies?: (() => Reply)[] }) {
  const sent: Sent[] = []
  let ledgerReads = 0
  const replies = opts.replies ?? [() => json({})]
  /** 途中で変えられる値（次の応答から効く）。gates は、下見の応答を呼ばれた順に待たせる。reads は台帳・下見の要求と応答の順。 */
  const live: Live = { md: medicalData(opts.md ?? {}), state: visitState(opts.changed ?? true), version: 'ccv-1', diseaseName: '架空病名', ledgerGate: null, previewGates: [], reads: [] }
  const { md, state } = live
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
        live.reads.push('台帳を頼む')
        if (live.ledgerGate !== null) await live.ledgerGate.wait
        live.reads.push('台帳が届く')
        const { md, state } = live
        return json({
          correctionContentsVersion: live.version, // 職員が見た内容の印（#1327）。［レセコンで直した］の本文に入れる
          state,
          attempts: [state.lastAttempt],
          visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
          medicalData: md,
          // 削除の送信があれば、台帳にその送信が載る（billing-link-m3.md 14節の10）
          medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-2', status: md.deletion, needsInquiry: md.deletion === 'unknown', lastAttempt: null },
        })
      }
      if (url === '/api/encounters/e-1/medical-data-preview') {
        if (opts.blockers === 'unreadable') throw new TypeError('Failed to fetch')
        const blockers = opts.blockers ?? []
        live.reads.push('下見を頼む')
        const name = live.diseaseName // 頼んだ時点の内容（待たせている間に変わった分は入らない）
        await live.previewGates.shift()?.wait
        return json(preview({ diseases: [{ ...preview().diseases[0], name }], blockers, contentsVersion: blockers.length === 0 ? 'cv-1' : null }))
      }
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: '12345', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return { sent, live, ledgerReads: () => ledgerReads }
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openBilling() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  return screen.findByRole('region', { name: /^3\. 中途データ/ })
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const dialog = () => screen.findByRole('dialog')
/** 下見を読み終えて押せるようになってから押す（送る操作は、内容を見る前に押せない）。 */
const ready = async (name: string) => {
  await waitFor(() => expect(screen.getByRole('button', { name })).toHaveProperty('disabled', false))
  return screen.getByRole('button', { name })
}
const pressReady = async (name: string) => {
  fireEvent.click(await ready(name))
}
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
    fireEvent.click(await ready('中途データを削除する'))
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
    fireEvent.click(await ready('中途データを削除する'))
    expect(norm(await dialog())).toContain('対象の受付：2026/12/18 09:31 受付（本日） 内科')
  })

  it('14.16_［レセコンで直した］の窓にも対象の受付を出し、本文は kind=fixed_at_receipt・今の中途データの送信・画面B の患者。記録の後は完了の知らせにフォーカス（body でない）', async () => {
    const s = scene({})
    await openBilling()
    fireEvent.click(await ready('レセコンで直した'))
    const d = await dialog()
    expect(norm(d)).toContain('対象の受付：2026/12/18 09:31 受付 内科')
    fireEvent.click(within(d).getByRole('button', { name: 'レセコンで直したと記録する' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/billing-manual-resolutions')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', kind: 'fixed_at_receipt', submissionId: 's-md-2' })
    const done = await screen.findByText(/レセコンで直したと記録しました（\d\d:\d\d）。/)
    await waitFor(() => expect(document.activeElement).toBe(done))
  })

  it('14.16_削除済み・送り直しが要るときだけ［新しい内容で送り直す］を出し、本文は replacesSubmissionId（今の中途データの送信）・画面B の患者・窓に出した内容の印。窓に対象の受付と送る内容', async () => {
    const s = scene({ md: { deletion: 'deleted', resendRequired: true } })
    await openBilling()
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    await pressReady('新しい内容で送り直す')
    const d = await dialog()
    expect(norm(d)).toContain('対象の受付：2026/12/18 09:31 受付 内科')
    expect(norm(d)).toContain('架空病名')
    fireEvent.click(within(d).getByRole('button', { name: '新しい内容で送り直す' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/medical-data-submissions')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-2', expectedContentsVersion: 'cv-1' })
    expect(typeof s.sent[0].body.idempotencyKey).toBe('string')
  })

  it('14.16_会計済みの受付の削除の窓に、すすめない文を出す', async () => {
    scene({ encounterStatus: 'settled' })
    await openBilling()
    fireEvent.click(await ready('中途データを削除する'))
    const t = norm(await dialog())
    expect(t).toContain('会計済みの受付です。中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。')
    expect(t).toContain('会計済み')
  })

  it('14.16_HZ-107_中途データが不明（unknown）の間は、印があっても削除・レセコンで直した・送り直しを出さない', async () => {
    scene({ md: { status: 'unknown' } })
    const state = await openBilling()
    await within(state).findByRole('table')
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'レセコンで直した' })).toBeNull()
    expect(screen.queryByRole('button', { name: '新しい内容で送り直す' })).toBeNull()
  })

  it('14.16_14.6_削除がレセコンに拒まれた（rejected）ときは［レセコンで直した］と［削除を送り直す］を出し、削除し直しの本文は削除の送信を指す', async () => {
    const s = scene({ md: { deletion: 'rejected' } })
    await openBilling()
    expect(await ready('レセコンで直した')).toBeTruthy()
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    expect(screen.queryByRole('button', { name: '新しい内容で送り直す' })).toBeNull()
    // 重い方は、主の操作と間を空けて置く（UI-2-6）
    expect(screen.getByRole('button', { name: '削除を送り直す' }).parentElement).not.toBe(screen.getByRole('button', { name: 'レセコンで直した' }).parentElement)
    await pressReady('削除を送り直す')
    const d = await dialog()
    expect(norm(d)).toContain('対象の受付：2026/12/18 09:31 受付 内科')
    fireEvent.click(within(d).getByRole('button', { name: '中途データの削除を送り直す' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-del-1/resends')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
    const done = await screen.findByText(/中途データの削除を送り直しました（\d\d:\d\d）。/)
    await waitFor(() => expect(document.activeElement).toBe(done))
  })

  it.each([
    ['auth_failure', '管理者に知らせてください。'],
    ['other_terminal_in_use', '閉じてもらってから、削除を送り直してください。'],
    ['still_present', 'レセコンに中途データが残っています。'],
  ])('14.6_削除の状態 %s は黙らず、要対応の文と［削除を送り直す］を出す', async (deletion, text) => {
    scene({ md: { deletion } })
    const state = await openBilling()
    expect(norm(state)).toContain('要対応：')
    expect(norm(state)).toContain(text)
    expect(await screen.findByRole('button', { name: '削除を送り直す' })).toBeTruthy()
  })

  it('14.8_HZ-106_削除の窓は、患者番号の対応が変わった受付では、別の患者の会計に入っているおそれと、管理者に知らせることを書く。削除は止めない', async () => {
    scene({ blockers: [{ code: 'patient-link-changed', lines: null }] })
    const state = await openBilling()
    await within(state).findByRole('table')
    await pressReady('中途データを削除する')
    const d = await dialog()
    expect(norm(d)).toContain('今は、削除の後に送り直せません（結び付けの後に、レセコンの患者番号の対応が変わりました）。')
    expect(norm(d)).toContain('この中途データは、別の患者の会計に入っているおそれがあります。管理者に知らせてください。')
    expect(within(d).getByRole('button', { name: '中途データを削除する' })).toHaveProperty('disabled', false)
  })

  it('14.8_下見を読めていなければ、削除の後に送り直せるか分からないことを窓に書く（黙って削除させない）', async () => {
    scene({ blockers: 'unreadable' })
    await openBilling()
    await screen.findByText(/中途データの内容を読めませんでした/)
    await pressReady('中途データを削除する')
    expect(norm(await dialog())).toContain('中途データの内容を読めていないため、削除の後に送り直せるかどうか分かりません。')
  })

  it('14.16_送った後に変わった印がなく、一部だけ登録でもなければ、削除・レセコンで直したを出さない（印は来院の状態の側で読む）', async () => {
    scene({ changed: false, md: { cancelledDiseaseCount: 0 } })
    const state = await openBilling()
    await within(state).findByRole('table')
    expect(screen.queryByRole('button', { name: '中途データを削除する' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'レセコンで直した' })).toBeNull()
  })
})

describe('BL-5・14.16：結果が分からないとき・二重に送らない（HZ-107・HZ-111）', () => {
  it('14.16_削除が 503 なら窓を閉じ、［削除されたか確かめる］にフォーカス。通信の失敗の後も、確かめ直しは同じ idempotencyKey・同じ本文で送り、結果が分かるまでほかの操作を出さない', async () => {
    const s = scene({ replies: [() => problem(503, 'commit-outcome-unknown'), () => 'network', () => json({})] })
    await openBilling()
    fireEvent.click(await ready('中途データを削除する'))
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

  it('14.16_送り直しが通信の失敗なら、［送られたか確かめる］は同じ idempotencyKey・同じ replacesSubmissionId・同じ内容の印で送る。窓を閉じても、新しい鍵の操作を出さない', async () => {
    const s = scene({ md: { deletion: 'deleted', resendRequired: true }, replies: [() => 'network', () => json(medicalData({ status: 'accepted' }))] })
    await openBilling()
    await pressReady('新しい内容で送り直す')
    fireEvent.click(within(await dialog()).getByRole('button', { name: '新しい内容で送り直す' }))
    await within(await dialog()).findByRole('button', { name: '送られたか確かめる' })
    fireEvent.click(within(await dialog()).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const retry = await screen.findByRole('button', { name: '送られたか確かめる' })
    await waitFor(() => expect(document.activeElement).toBe(retry))
    expect(screen.queryByRole('button', { name: '新しい内容で送り直す' })).toBeNull()
    fireEvent.click(retry)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1]).toEqual(s.sent[0])
    const done = await screen.findByText(/中途データを送りました（\d\d:\d\d）。/)
    await waitFor(() => expect(document.activeElement).toBe(done))
  })

  it('14.16_UI-7-6_窓を［やめる］で閉じるとフォーカスは開いた操作に戻り、何も送らない。窓を開き直すと新しい idempotencyKey、完了の後の別の操作も新しい鍵', async () => {
    const s = scene({ replies: [() => json({}), () => json({})] })
    await openBilling()
    const del = await ready('中途データを削除する')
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
    fireEvent.click(await ready('中途データを削除する'))
    fireEvent.click(within(await dialog()).getByRole('button', { name: '中途データを削除する' }))
    const err = await screen.findByText(/ZERO から送り直せる処方・病名・検査・栄養指導がありません。削除していません/)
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
    await pressReady('新しい内容で送り直す')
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
    fireEvent.click(await ready('中途データを削除する'))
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

describe('#1327：［レセコンで直した］を、職員が見た内容と照らす（実装の試験。受入テストは correctionContentsVersion.acceptance.test.tsx）', () => {
  const button = (name: string) => screen.queryByRole('button', { name })
  const reread = async () => {
    await waitFor(() => expect(button('状態を読み直す')?.getAttribute('aria-disabled')).not.toBe('true'))
    fireEvent.click(screen.getByRole('button', { name: '状態を読み直す' }))
  }
  const run = async () => {
    fireEvent.click(await ready('レセコンで直した'))
    return within(await dialog()).getByRole('button', { name: 'レセコンで直したと記録する' })
  }
  const settle = () => act(async () => new Promise((resolve) => setTimeout(resolve, 50)))

  // 逆の順（下見が先・並行）だと、その間に訂正が入ったとき、古い表と新しい印の組になり、見ていない内容が照らしを通る（HZ-111）
  it('読みの順：開いたときも読み直しでも、台帳が届いてから下見を頼む。下見を読み終えるまで［レセコンで直した］を押せない', async () => {
    const { live } = scene({})
    live.ledgerGate = gate()
    const first = gate()
    live.previewGates.push(first)
    render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
    await waitFor(() => expect(live.reads).toEqual(['台帳を頼む']))
    await settle()
    expect(live.reads).toEqual(['台帳を頼む'])
    await act(async () => live.ledgerGate!.open())
    await waitFor(() => expect(live.reads).toEqual(['台帳を頼む', '台帳が届く', '下見を頼む']))
    expect(await screen.findByRole('button', { name: 'レセコンで直した' })).toHaveProperty('disabled', true)
    await act(async () => first.open())
    await ready('レセコンで直した')

    // 読み直し：台帳の印だけが新しい間（表は前のまま）は押せない
    live.ledgerGate = gate()
    const second = gate()
    live.previewGates.push(second)
    live.reads.length = 0
    live.version = 'ccv-2'
    await reread()
    await waitFor(() => expect(live.reads).toEqual(['台帳を頼む']))
    await settle()
    expect(live.reads).toEqual(['台帳を頼む'])
    await act(async () => live.ledgerGate!.open())
    await waitFor(() => expect(live.reads).toEqual(['台帳を頼む', '台帳が届く', '下見を頼む']))
    await settle()
    expect(screen.getByRole('button', { name: 'レセコンで直した' })).toHaveProperty('disabled', true)
    await act(async () => second.open())
    await ready('レセコンで直した')
  })

  it.each(['accepted_with_warning', 'partial'])('409 の後に印が消え、中途データが %s でも、足した内容をレセコンから消すよう書く（追記の2節）', async (status) => {
    const s = scene({
      replies: [
        () => {
          s.live.version = 'ccv-2'
          s.live.state = visitState(false)
          s.live.md = medicalData({ status, cancelledDiseaseCount: 0 })
          return problem(409, 'contents-changed')
        },
      ],
    })
    await openBilling()
    fireEvent.click(await run())
    const text =
      '表を読んだ後に ZERO の内容が変わったため、記録していません。今の内容の表とレセコンを見比べ、違うところをレセコンで直してください。レセコンを直したときに足した内容が今の表になければ、レセコンから消してください。「送った後に変わった」の印は消えたので、直した後の記録は要りません。'
    await waitFor(() => expect(norm(screen.getByRole('alert'))).toBe(`エラー${text}`))
    expect(button('レセコンで直した')).toBeNull()
    expect(s.sent).toHaveLength(1)
  })

  it('窓を開いた後に始まった読み直しの下見が、409 の後に届いても、前の表を出さない', async () => {
    const s = scene({ replies: [() => problem(409, 'contents-changed')] })
    await openBilling()
    const record = await run()
    const [late, next] = [gate(), gate()]
    s.live.previewGates.push(late, next)
    await reread() // 窓の後ろの読み直し：台帳は届き、下見が待たされている
    await waitFor(() => expect(s.live.reads.at(-1)).toBe('下見を頼む'))
    s.live.diseaseName = '架空の今の病名'
    s.live.version = 'ccv-2'
    s.live.ledgerGate = gate()
    fireEvent.click(record)
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].body.expectedCorrectionContentsVersion).toBe('ccv-1')
    await act(async () => late.open())
    await settle()
    const section = screen.getByRole('region', { name: /^3\. 中途データ/ })
    expect(within(section).queryByRole('table')).toBeNull()
    expect(norm(section)).toContain('中途データの内容を読み込んでいます…')
    await act(async () => s.live.ledgerGate!.open())
    await act(async () => next.open())
    expect(norm(await within(section).findByRole('table'))).toContain('架空の今の病名')
    await ready('レセコンで直した')
  })

  it('台帳の印だけを読めないときは、押せない理由と次の手を出し、読み直せたら押せる', async () => {
    const s = scene({})
    s.live.version = null
    const section = await openBilling()
    await waitFor(() => expect(norm(section)).toContain('中途データの状態を一部読めないため、押せません。［状態を読み直す］を押してください。'))
    expect(screen.getByRole('button', { name: 'レセコンで直した' })).toHaveProperty('disabled', true)
    s.live.version = 'ccv-1'
    await reread()
    await ready('レセコンで直した')
    expect(norm(section)).not.toContain('押せません')
  })
})
