// 診察画面（画面X・確定の確かめ X2。#245、docs/specs/visit-flow.md 14.6・14.7節）を、偽のAPIで確かめる。APIの形は visit-flow.md 7.1・7.2節。
// 患者・受付の取り違え（HZ-101）、見ていない内容の確定（HZ-104）、結果の分からない確定の送り直し（HZ-104・ADR-0012）を残す。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { choice, choices, resumeName, sides } from './draftMergeKit.test'

// CI のランナーが混んでいると、受付一覧 → 患者を開く → 診察画面の往復が既定の待ち（findBy 1秒・試験 5秒）を超える（PR #269 の CI で起きた）。
// この試験の中身は待ち時間に頼らないので、待ちの上限だけを広げる。
configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const jiro = { patientId: 'p-2', patientNumber: '12357', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1975-05-05', sex: 'male' }

const detail = (p: typeof taro) => ({
  ...p,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

const acceptedAt = '2026-12-04T00:02:00Z' // 09:02（Asia/Tokyo）

function row(p: typeof taro, encounterId: string, status = 'in_examination') {
  return {
    encounterId,
    status,
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  }
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }

type Server = {
  /** 受付1件の GET の患者（受付の患者を帯2と違う患者にする試験で使う）。 */
  encounterPatient?: string
  status?: string
  saves?: (() => Response)[]
  finalizes?: (() => Response | Promise<Response>)[]
}

function fakeServer(server: Server = {}) {
  const calls: Call[] = []
  let revision = 1
  let created = false
  let finalized: Record<string, unknown> | null = null
  let soap = { subjective: '', objective: '', assessment: '', plan: '' }
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T01:42:00Z', items: [row(taro, 'e-1', server.status), row(jiro, 'e-2', server.status)] })
    const enc = /^\/api\/encounters\/([^/]+)$/.exec(url)
    if (enc) {
      const p = enc[1] === 'e-1' ? (server.encounterPatient ?? 'p-1') : 'p-2'
      return json({ encounterId: enc[1], patientId: p, serviceDate: '2026-12-04', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: finalized ? 'examination_finished' : (server.status ?? 'in_examination') })
    }
    const list = /^\/api\/encounters\/([^/]+)\/records$/.exec(url)
    if (list && method === 'GET') {
      return json({
        encounterId: list[1],
        patientId: list[1] === 'e-1' ? (server.encounterPatient ?? 'p-1') : 'p-2',
        finalizedVersions: finalized ? [finalized] : [],
        myDrafts: created && !finalized ? [{ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-12-04T01:30:00Z', ...soap }] : [],
        otherDrafts: [],
      })
    }
    if (list && method === 'POST') {
      created = true
      return json({ recordId: 'r-1', revision: 1 }, 201)
    }
    // 参照の面の、この受付より前の受診（#1364。前の受診のない患者）
    const previous = /^\/api\/encounters\/([^/]+)\/previous-visits$/.exec(url)
    if (previous) {
      const none = { serviceDate: null, encounterIds: [], skippedEncounterCount: 0 }
      return json({
        encounterId: previous[1], patientId: previous[1] === 'e-1' ? (server.encounterPatient ?? 'p-1') : 'p-2', serviceDate: '2026-12-04', serviceDateIsToday: true, readAt: '2026-12-04T01:20:00Z', hasLaterVisits: false, omittedItemTypes: [],
        previous: { visit: none, records: none, prescriptions: none }, visits: [], referencedVisits: [], nextBefore: null,
      })
    }
    if (url === '/api/encounters/e-1/start-examination') return json({ encounterId: 'e-1', status: 'in_examination', startedNow: true, startedBy: doctor, startedAt: '2026-12-04T01:00:00Z' })
    if (url === '/api/records/r-1/draft' && method === 'PUT') {
      const next = server.saves?.shift()
      if (next) return next()
      revision++
      soap = { subjective: String(body?.subjective), objective: String(body?.objective), assessment: String(body?.assessment), plan: String(body?.plan) }
      return json({ revision, lastDraftedAt: '2026-12-04T01:31:00Z', clinicalAtOutsideServiceDate: false })
    }
    if (url === '/api/records/r-1/finalize') {
      const next = server.finalizes?.shift()
      if (next) return next()
      finalized = { recordId: 'r-1', versionId: 'v-1', versionNumber: 1, author: doctor, finalizedAt: '2026-12-04T01:40:00Z', finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: '2026-12-04T01:31:00Z', ...soap }
      return json({ recordId: 'r-1', versionId: 'v-1', versionNumber: 1, finalizedAt: '2026-12-04T01:40:00Z', encounterStatus: 'examination_finished' })
    }
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET') return json(detail(m[1] === 'p-2' ? jiro : taro))
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return calls
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openExamOf(name: RegExp, onLogout: () => Promise<void> = async () => undefined) {
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
}

const field = (label: RegExp) => screen.getByLabelText(label) as HTMLTextAreaElement

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('画面X：診察画面（REQ-303、REQ-320、visit-flow.md 14.6節）', () => {
  it('REQ-303-2：最初の保存で記録を作り、開いた受付と患者・読んだ revision を本文に入れて下書きを保存する（HZ-101）', async () => {
    const calls = fakeServer()
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
    expect(screen.getByText(/まだありません（書き始めると下書きを保存します）/)).toBeTruthy()
    expect(calls.some((c) => c.method === 'POST' && c.url.endsWith('/records'))).toBe(false) // 開いただけでは記録を作らない（取消できなくなるため）

    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '咳が続く' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/保存しました/)

    const create = calls.find((c) => c.method === 'POST' && c.url === '/api/encounters/e-1/records')!
    expect(create.body).toMatchObject({ patientId: 'p-1', recordType: 'physician_soap' })
    expect(typeof create.body?.requestId).toBe('string')
    const save = calls.find((c) => c.method === 'PUT')!
    expect(save.url).toBe('/api/records/r-1/draft')
    expect(save.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 1, subjective: '咳が続く', clinicalAt: acceptedAt })
  })

  it('HZ-110：画面を離れるときは、知らせより先に下書きを保存してから移る（自動の保存の3秒を待たない）', async () => {
    const calls = fakeServer()
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '離れる前の入力' } })
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    await screen.findByText(/時点の内容/)
    expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ subjective: '離れる前の入力', patientId: 'p-1', encounterId: 'e-1' })
    expect(screen.queryByText(/入力を捨てて移りますか|保存できませんでした/)).toBeNull()
  })

  it('HZ-110：離れる前の保存に失敗したら（500。保存できたか分からない。#1521）、移らずに確かめを出す（既定は「この画面に残る」）', async () => {
    fakeServer({ saves: [() => problem(500, 'internal-error')] })
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '保存できない入力' } })
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    const dialog = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    // 500 は、サーバーで保存し終わっていることがある。「保存できませんでした」「入力を捨てて」と言い切らない（#1521）
    expect(dialog.textContent).toContain('診察の記録の入力を、下書きとして保存できたか確かめられませんでした。離れると、確かめられないまま、入力が失われるか、下書きに残ります。残すときも、消すときも、先に［この画面に残る］を押してください。')
    expect(dialog.textContent).not.toContain('保存できませんでした')
    expect(within(dialog).getAllByRole('button').map((b) => b.textContent)).toEqual(['この画面に残る', 'このまま移る'])
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    expect(field(/S（患者の訴え）/).value).toBe('保存できない入力')
  })

  it('HZ-110：帯1の［ログアウト］でも、先に下書きを保存してからログアウトを頼む。保存できたか分からなければ（500。#1521）「ログアウトすると」と書いて確かめる', async () => {
    const calls = fakeServer({ saves: [() => problem(500, 'internal-error')] })
    const onLogout = vi.fn(async () => undefined)
    await openExamOf(/架空　太郎/, onLogout)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: 'ログアウトの前の入力' } })
    fireEvent.click(screen.getByRole('button', { name: 'ログアウト' }))

    const dialog = await screen.findByRole('dialog', { name: 'ログアウトする前に確かめてください' })
    expect(dialog.textContent).toContain('診察の記録の入力を、下書きとして保存できたか確かめられませんでした。ログアウトすると、確かめられないまま、入力が失われるか、下書きに残ります。残すときも、消すときも、先に［この画面に残る］を押してください。')
    expect(dialog.textContent).not.toContain('保存できませんでした')
    expect(within(dialog).getAllByRole('button').map((b) => b.textContent)).toEqual(['この画面に残る', 'このままログアウトする'])
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    expect(onLogout).not.toHaveBeenCalled()
    expect(field(/S（患者の訴え）/).value).toBe('ログアウトの前の入力')

    // 2回目の保存は通る：保存してからログアウトを頼み、確かめは出さない。
    fireEvent.click(screen.getByRole('button', { name: 'ログアウト' }))
    await vi.waitFor(() => expect(onLogout).toHaveBeenCalledTimes(1))
    const puts = calls.filter((c) => c.method === 'PUT')
    expect(puts).toHaveLength(2)
    expect(puts[1].body).toMatchObject({ subjective: 'ログアウトの前の入力', patientId: 'p-1', encounterId: 'e-1' })
    expect(screen.queryByRole('dialog', { name: 'ログアウトする前に確かめてください' })).toBeNull()
  })

  it('REQ-301-2：受付済みの受付は［診察を始める］を押すまで4欄を書けない', async () => {
    const calls = fakeServer({ status: 'accepted' })
    await openExamOf(/架空　太郎/)
    const start = await screen.findByRole('button', { name: '診察を始める' })
    expect(field(/S（患者の訴え）/).readOnly).toBe(true)
    expect(calls.some((c) => c.url.endsWith('/start-examination'))).toBe(false) // 開いただけで「診察中」にしない
    fireEvent.click(start)
    await act(async () => {})
    expect(calls.find((c) => c.url === '/api/encounters/e-1/start-examination')?.body).toEqual({ patientId: 'p-1' })
  })

  it('PI-19（#531）：予診済みの受付も「診察を始める前」で、［診察を始める］を押すまで4欄を書けない', async () => {
    const calls = fakeServer({ status: 'pre_examined' })
    await openExamOf(/架空　太郎/)
    const start = await screen.findByRole('button', { name: '診察を始める' })
    expect(field(/S（患者の訴え）/).readOnly).toBe(true)
    expect(screen.getByText('予診済み')).toBeTruthy()
    expect(screen.getByText(/まだ診察を始めていません（予診済み）/)).toBeTruthy() // 案内の文も今の状態の名前で出す（PR #593 のブラウザの確かめで「受付済み」と出ていた）
    fireEvent.click(start)
    await act(async () => {})
    expect(calls.find((c) => c.url === '/api/encounters/e-1/start-examination')?.body).toEqual({ patientId: 'p-1' })
  })

  it('HZ-101：受付の患者が帯2の患者と違えば、4欄を出さない', async () => {
    fakeServer({ encounterPatient: 'p-2' })
    await openExamOf(/架空　太郎/)
    await screen.findByText(/この受付は、開いている患者のものではありません/)
    expect(screen.queryByLabelText(/S（患者の訴え）/)).toBeNull()
  })

  it('NFR-027：保存が 409 record-context-mismatch なら、入力を残したまま読むだけにし、自動の保存も止める', async () => {
    const calls = fakeServer({ saves: [() => problem(409, 'record-context-mismatch')] })
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '残す入力' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/開いている患者・受付と合いません/)
    expect(field(/S（患者の訴え）/).value).toBe('残す入力')
    expect(field(/S（患者の訴え）/).readOnly).toBe(true)
    const puts = calls.filter((c) => c.method === 'PUT').length
    await act(async () => {
      await new Promise((r) => setTimeout(r, 3300))
    })
    expect(calls.filter((c) => c.method === 'PUT').length).toBe(puts)
  })
})

// 作成者の照らし（403 not-draft-author）を画面がどう扱うか。前の医師のタブが残る通し試験（web/e2e/record-mixups.e2e.ts）は、利用者の照合（#1287）で
// 先に断られるようになり、この扱いを通らなくなったので、ここで確かめる（docs/specs/session-user-match.md 8.1 の SU-19・8.3）。
describe('SU-19（#1287。HZ-102）：下書きの保存・確定が 403 not-draft-author で断られると、記録の欄が読むだけになる', () => {
  const refusedNotice = 'この下書きは別の利用者のものなので、保存・確定できません。'
  const expectReadOnlyKept = async (calls: Call[], text: string) => {
    expect((await screen.findByRole('alert')).textContent).toContain(refusedNotice)
    for (const label of [/^S（/, /^O（/, /^A（/, /^P（/]) expect(field(label).readOnly).toBe(true)
    expect(field(/^S（/).value).toBe(text) // 書いた文は消えない（別に写し取れる）
    expect((screen.getByRole('button', { name: '下書きを保存する' }) as HTMLButtonElement).disabled).toBe(true)
    expect((screen.getByRole('button', { name: '内容を確かめて確定する' }) as HTMLButtonElement).disabled).toBe(true)
    // 自動の保存（3秒）も止まる
    const writes = calls.filter((c) => c.method !== 'GET').length
    await act(async () => {
      await new Promise((r) => setTimeout(r, 3300))
    })
    expect(calls.filter((c) => c.method !== 'GET')).toHaveLength(writes)
  }

  it('保存', async () => {
    const calls = fakeServer({ saves: [() => problem(403, 'not-draft-author')] })
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/^S（/), { target: { value: '断られた入力' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await expectReadOnlyKept(calls, '断られた入力')
  })

  it('確定：確かめの窓は閉じ、確定した記録は増えない', async () => {
    const calls = fakeServer({ finalizes: [() => problem(403, 'not-draft-author')] })
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/^S（/), { target: { value: '確定を断られた入力' } })
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    fireEvent.click(within(await screen.findByRole('dialog', { name: '記録を確定する' })).getByRole('button', { name: '確定する' }))
    await expectReadOnlyKept(calls, '確定を断られた入力')
    expect(screen.queryByRole('dialog', { name: '記録を確定する' })).toBeNull()
    expect(calls.filter((c) => c.url === '/api/records/r-1/finalize')).toHaveLength(1)
    expect(screen.queryByText(/確定しました/)).toBeNull()
  })
})

describe('画面X：別の画面で保存されたとき（UI-6-7、visit-flow.md 14.6節）', () => {
  it('HZ-104：409 draft-revision-conflict で同じ欄が両方で変わっていれば、2つの文を並べ、選ぶまで自動の保存を止める。選んだ後は、読み直した revision で送る', async () => {
    const calls = fakeServer({ saves: [() => json({ revision: 2, lastDraftedAt: '2026-12-04T01:31:00Z', clinicalAtOutsideServiceDate: false }), () => problem(409, 'draft-revision-conflict', { currentRevision: 1 })] })
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '最初の入力' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/保存しました/)
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: 'この画面の入力' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/別の画面であなたが/)
    expect(choices()).toEqual(['S（患者の訴え）'])
    expect(choice('S（患者の訴え）').textContent).toContain('この画面の入力')
    const puts = calls.filter((c) => c.method === 'PUT').length
    await act(async () => {
      await new Promise((r) => setTimeout(r, 3300))
    })
    expect(calls.filter((c) => c.method === 'PUT').length).toBe(puts) // 選ぶまで送らない

    fireEvent.click(sides('S（患者の訴え）').mine)
    fireEvent.click(screen.getByRole('button', { name: resumeName }))
    await act(async () => {})
    const last = calls.filter((c) => c.method === 'PUT').at(-1)!
    expect(last.body).toMatchObject({ subjective: 'この画面の入力', expectedRevision: 1 }) // 一覧で読み直した保存済みの revision
  })
})

describe('画面X2：確定の確かめ（REQ-320、NFR-022、visit-flow.md 14.7節）', () => {
  it('REQ-320-1：確かめのダイアログに患者・4欄の全文を出し、保存できた revision で確定する。空の欄は（空）と出す', async () => {
    const calls = fakeServer()
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '確定する訴え' } })
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(within(dialog).getByText('確定する訴え')).toBeTruthy()
    expect(within(dialog).getAllByText('（空）').length).toBe(3)
    // UI-7-1：スクロールする中身の区画に Tab で入れる（キーボードだけで最後まで読める。PR #999 の画面の確認）
    const content = within(dialog).getByRole('region', { name: '確定する記録の内容' })
    expect(content.tabIndex).toBe(0)
    expect(content.contains(within(dialog).getByText('確定する訴え'))).toBe(true)
    expect(dialog.textContent).toContain('架空　太郎（カクウ　タロウ）') // 対象の患者（UI-5-1）。全角の空白をそのまま比べる
    expect(dialog.textContent).toContain('09:02 受付')

    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    await screen.findByText(/確定しました/)
    const finalize = calls.find((c) => c.url === '/api/records/r-1/finalize')!
    expect(finalize.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 2 })
    expect(screen.getByRole('heading', { name: /記録1/ }).textContent).toContain('確定（第1版。確定：架空 一郎') // #422（record-corrections.md 16.3）で版の番号を足した
    // 確定の後は4欄を出さない。2つ目の記録は［この受付に新しい記録を書く］を押してから（気づかずに別の記録を作らせない。14.6節）
    expect(screen.queryByLabelText(/S（患者の訴え）/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'この受付に新しい記録を書く' }))
    expect(field(/S（患者の訴え）/).value).toBe('')
    expect(calls.filter((c) => c.method === 'POST' && c.url === '/api/encounters/e-1/records')).toHaveLength(1) // 押しただけでは記録を作らない
  })

  it('REQ-303-1：4欄がすべて空白なら［内容を確かめて確定する］を押せない', async () => {
    fakeServer()
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '　 ' } })
    expect((screen.getByRole('button', { name: '内容を確かめて確定する' }) as HTMLButtonElement).disabled).toBe(true)
    expect(screen.getByText('4つの欄がすべて空のため、確定できません')).toBeTruthy()
  })

  it('HZ-104：確定の結果が分からないときは、同じ requestId・同じ revision で送り直す操作だけを出し、4欄は読むだけのまま', async () => {
    const calls = fakeServer({ finalizes: [() => problem(503, 'commit-outcome-unknown')] })
    await openExamOf(/架空　太郎/)
    await screen.findByRole('heading', { name: /診察　対象/ })
    fireEvent.change(field(/S（患者の訴え）/), { target: { value: '確定する訴え' } })
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    const retry = await within(dialog).findByRole('button', { name: '確定されたか確かめる' })
    expect(within(dialog).queryByRole('button', { name: '確定する' })).toBeNull()

    // やめても、同じ操作が画面に残り、4欄は書けない
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    expect(field(/S（患者の訴え）/).readOnly).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: '確定されたか確かめる' }))
    fireEvent.click(within(await screen.findByRole('dialog', { name: '記録を確定する' })).getByRole('button', { name: '確定されたか確かめる' }))
    await screen.findByText(/確定しました/)
    expect(retry).toBeTruthy()

    const sent = calls.filter((c) => c.url === '/api/records/r-1/finalize').map((c) => c.body)
    expect(sent).toHaveLength(2)
    expect(sent[1]).toEqual(sent[0]) // 同じ requestId・同じ expectedRevision（内容を直した確定を出さない）
  })
})
