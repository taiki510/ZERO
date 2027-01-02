// #89（アレルギー・既往・他院の処方薬。リスクA）の受入テストのうち、画面の側の「遅れて届いた応答を捨てる」「読めないときに前の内容を出さない」。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。設計：docs/specs/patient-background.md の8節（8.1・HZ-408）、10.5節、13.3節。
// 設計メモが決めていなくて推測した点：帯2の文は 13.3節の例の文字列（「アレルギー：…」「読み込んでいます…」「読み込めなかった」）で見る。
// アレルギーの読む口は GET /api/patients/{patientId}/allergies（7.1節）。患者を開く口などの偽の API は Workspace.issue88.test.tsx と同じ形。
// 帯2のアレルギーの表示を出す部品の名前が設計メモにないので、Workspace を通して、帯の領域（role="region" name="開いている患者"）の文字だけを見る。
// 実装の PR（#89）で PENDING を false にした。節K1・K2 の「3分たつと内容を出さない」、R4・R5 の読み直し、診察画面の節K2 は、画面の部品が決まってから実装の PR で足す。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

const PENDING = false

type Row = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; address: string }
const staff = { staffId: 's-1', displayName: '架空 医師' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const taro: Row = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', sex: 'male', address: '架空県架空市1-2-3' }
const jiro: Row = { patientId: 'p-2', patientNumber: '12357', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1975-05-05', sex: 'male', address: '架空県架空市5-6' }

/** 患者のアレルギーの応答。state='none' は薬・食物・その他とも「なし（確認済み）」、'present' は薬に件がある。 */
function allergyBody(patientId: string, state: 'none' | 'present') {
  const none = { stateEventId: 'e-1', confirmedAt: '2026-11-02T01:00:00Z', confirmedOn: '2026-11-02', confirmedBy: staff, source: 'self_report' }
  const cat = (category: string) =>
    state === 'present' && category === 'drug'
      ? { category, status: 'present', stateEventId: 'e-2', stateVersion: 1, noneConfirmation: null, entries: [{ entryId: 'a-1', versionId: 'v-1', version: 1, cause: '架空薬A', symptom: null, createdAt: '2026-12-01T00:00:00Z', createdBy: staff, recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff }] }
      : state === 'none'
        ? { category, status: 'none_confirmed', stateEventId: 'e-1', stateVersion: 1, noneConfirmation: none, entries: [] }
        : { category, status: 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: [] }
  return {
    patientId,
    readAt: '2026-12-07T01:00:00Z',
    visibleCategories: ['drug', 'food', 'other'],
    hiddenCategories: [],
    summary:
      state === 'none'
        ? { overall: 'none_confirmed', presentCategories: [], unconfirmedCategories: [], noneConfirmedCategories: ['drug', 'food', 'other'], oldestConfirmedOn: '2026-11-02' }
        : { overall: 'present', presentCategories: ['drug'], unconfirmedCategories: ['food', 'other'], noneConfirmedCategories: [], oldestConfirmedOn: null },
    categories: ['drug', 'food', 'other'].map(cat),
    linkedPatients: [],
    history: null,
    openToken: 'token',
  }
}

type AllergyHandler = (patientId: string, url: string) => Promise<Response> | Response

function fakeServer(rows: Row[], allergy: AllergyHandler) {
  const identity = (r: Row) => ({ patientId: r.patientId, patientNumber: r.patientNumber, name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, age: 46, sex: r.sex, hasSameKana: false, hasActiveIdentityLink: false })
  const detail = (r: Row) => ({
    ...identity(r),
    demographicsVersion: { versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
    postalCode: '1000001', address: r.address, phone: '000-0000-0000', registeredAt: '2026-12-01T00:00:00Z', registeredBy: staff,
    identityLinks: [], pendingCorrectionReview: false, visitInfoAvailable: false, lastVisitDate: null,
    versions: [{ versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, sex: r.sex, postalCode: '1000001', address: r.address, phone: '000-0000-0000', changedFields: [], reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff, duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } }],
    identityLinkHistory: [],
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/patients/search') {
        const b = body ?? {}
        return json({ results: rows.filter((r) => Number(b.patientNumber) === Number(r.patientNumber)).map(identity), truncated: false })
      }
      const allergyMatch = /^\/api\/patients\/([^/?]+)\/allergies(?:\/refresh)?(\?.*)?$/.exec(url)
      if (allergyMatch && method === 'GET') return allergy(allergyMatch[1], url)
      const m = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
      if (m && method === 'GET') {
        const r = rows.find((x) => x.patientId === m[1])
        return r ? json(detail(r)) : json({}, 404)
      }
      return new Response('', { status: 404 })
    }),
  )
}

const session: Session = {
  userId: 'dev-doctor',
  displayName: '架空 医師',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'allergy.record', 'allergy.record.view'],
  idleTimeoutSeconds: 600, environment: null,
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  window.localStorage.clear()
  window.sessionStorage.clear()
})

const banner = () => screen.getByRole('region', { name: '開いている患者' })

async function openByNumber(number: string, expectedName: RegExp) {
  const nav = within(screen.getByRole('navigation', { name: '業務の行き先' }))
  fireEvent.click(nav.getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: number } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  const row = await screen.findByRole('row', { name: new RegExp(`患者ID ${number.padStart(7, '0')}`) })
  fireEvent.keyDown(row, { key: 'Enter' })
  await screen.findByRole('heading', { name: expectedName })
}

const flush = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 0))
  })

function renderTab() {
  return render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

describe.skipIf(PENDING)('#89 帯2のアレルギーの表示（13.3節）', () => {
  it('REQ-205-5：患者を開くと、読み込み中は「読み込んでいます…」を出し、前の内容も空も出さない', async () => {
    let release: (r: Response) => void = () => undefined
    let started = false
    fakeServer([taro], () => new Promise<Response>((resolve) => ((release = resolve), (started = true))))
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)

    expect(banner().textContent).toContain('アレルギー：読み込んでいます…')
    expect(banner().textContent).not.toContain('なし')
    expect(banner().textContent).not.toContain('未確認')
    // 読み込みは effect の中で始まる。始まる前に release を呼ぶと何も起きず、後の waitFor が時間切れになる（#501）。
    await waitFor(() => expect(started).toBe(true))
    await act(async () => release(json(allergyBody('p-1', 'present'))))
    await waitFor(() => expect(banner().textContent).toContain('アレルギー：あり（薬）'))
  })

  it('REQ-205-10：読み込みに失敗したら「読み込めなかった（記録がないのではない）」と［読み直す］を出し、「未確認」「なし」を出さない', async () => {
    fakeServer([taro], () => json({ type: 'urn:zero:problem:internal-error', title: 'x', status: 500 }, 500))
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)

    await waitFor(() => expect(banner().textContent).toContain('アレルギー：読み込めなかった（記録がないのではない）'))
    expect(within(banner()).getByRole('button', { name: /読み直す/ })).toBeTruthy()
    expect(banner().textContent).not.toContain('未確認')
    expect(banner().textContent).not.toContain('なし（確認済み')
  })

  it('REQ-205-5・13：「なし（確認済み）」と読める文は、見える分類がすべて確認済みのときだけ出る（最も古い確認日つき）', async () => {
    fakeServer([taro], (id) => json(allergyBody(id, 'none')))
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(banner().textContent).toContain('アレルギー：なし（確認済み'))
    expect(banner().textContent).toContain('2026/11/02')
  })
})

describe.skipIf(PENDING)('#89 遅れて届いた応答を捨てる（HZ-006・HZ-007。8.1節・13.3節）', () => {
  it('HZ007_late_allergy_open_response_of_previous_patient_is_discarded：Aの応答が、Bを開いた後に届いても、Bの帯に出ない', async () => {
    // 太郎（A。薬のアレルギー「なし（確認済み）」）の応答を止めたまま、次郎（B。「あり」）を開き、Bの応答の後に Aの応答を届ける
    let releaseA: (r: Response) => void = () => undefined
    fakeServer([taro, jiro], (id) => (id === 'p-1' ? new Promise<Response>((resolve) => (releaseA = resolve)) : json(allergyBody(id, 'present'))))
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await openByNumber('12357', /基本情報：試験　次郎/)
    await waitFor(() => expect(banner().textContent).toContain('アレルギー：あり（薬）'))
    const before = banner().textContent

    await act(async () => releaseA(json(allergyBody('p-1', 'none'))))
    await flush()
    expect(banner().textContent).not.toContain('なし（確認済み')
    expect(banner().textContent).toBe(before) // Bの内容と「HH:MM 時点」が変わらない
  })

  it('HZ006_response_with_other_patient_id_in_same_open_session_shows_unreadable：開いた回は同じで、応答の patientId が違えば、表示に使わず「読み込めなかった」にする', async () => {
    fakeServer([taro], () => json(allergyBody('p-9', 'none'))) // 太郎を開いているのに、別の患者の応答
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)

    await waitFor(() => expect(banner().textContent).toContain('アレルギー：読み込めなかった'))
    expect(banner().textContent).not.toContain('なし（確認済み')
  })

  it('REQ-205-5：患者を切り替えたら、前の患者のアレルギーの表示を1瞬も残さず「読み込んでいます…」にする', async () => {
    let releaseB: (r: Response) => void = () => undefined
    let startedB = false
    fakeServer([taro, jiro], (id) => (id === 'p-2' ? new Promise<Response>((resolve) => ((releaseB = resolve), (startedB = true))) : json(allergyBody(id, 'present'))))
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(banner().textContent).toContain('アレルギー：あり（薬）'))

    await openByNumber('12357', /基本情報：試験　次郎/)
    expect(banner().textContent).toContain('アレルギー：読み込んでいます…')
    expect(banner().textContent).not.toContain('あり（薬）')
    await waitFor(() => expect(startedB).toBe(true))
    await act(async () => releaseB(json(allergyBody('p-2', 'none'))))
  })
})
