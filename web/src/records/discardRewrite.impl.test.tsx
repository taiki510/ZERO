// 下書きの破棄と、その後の書き直しの細かい分かれ（#1173、HZ-110）。受入テスト discardRewrite.acceptance.test.tsx が見ていない場面を確かめる：
// 破棄できたか分からないまま読み直しも失敗したときの、訂正・書き直し・引用のある下書き／確定した記録がある受付／別の画面での確定・作成／続けての破棄／破棄の途中の保存。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const acceptedAt = '2026-12-04T00:02:00Z'
const at = '2026-12-04T01:31:00Z'
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const base = { age: 46, hasSameKana: false, hasActiveIdentityLink: false }
const visit = { encounterId: 'e-1', status: 'in_examination', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const detail = {
  ...taro, ...base, postalCode: null, address: null, phone: null, registeredAt: at, registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: at, recordedBy: doctor },
}

const draft = (extra: Record<string, unknown> = {}) => ({
  recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 3, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at,
  subjective: '破棄する前の訴え', objective: '', assessment: '', plan: '', baseVersionId: null, correctionReason: null, rewriteOf: null, quotations: [], ...extra,
})
const finalized = (recordId: string, extra: Record<string, unknown> = {}) => ({
  recordId, versionId: `v-${recordId}`, versionNumber: 1, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at,
  subjective: '確定した訴え', objective: '', assessment: '', plan: '', voiding: null, rewriteOf: null, ...extra,
})
const quotation = {
  quotationId: 'q-1', position: 1, sourceKind: 'preinterview_measurement', sourceId: 'm-1', itemName: '体温', value: '36.5', unit: 'Cel', standardKind: 'body_temperature', sourceState: 'current',
}

type Call = { method: string; url: string; body: Record<string, unknown> }
type Handler = () => Response | Promise<Response>

/** myDrafts・finalizedVersions を場面ごとに差し替える偽の API。破棄・作成・r-1 への保存・一覧の答えは、場面が決める。 */
class FakeServer {
  readonly calls: Call[] = []
  myDrafts: Record<string, unknown>[]
  finalizedVersions: Record<string, unknown>[]
  discard: Handler = () => problem(500, 'internal-error')
  create: Handler = () => json({ recordId: 'r-2', revision: 1 }, 201)
  saveOld: Handler = () => problem(409, 'draft-discarded')
  /** 次の一覧の読みを1回だけ失敗させる。 */
  failNextList = false
  /** あれば、これが終わるまで一覧を返さない。 */
  listGate: Promise<void> | null = null

  constructor(myDrafts: Record<string, unknown>[], finalizedVersions: Record<string, unknown>[] = []) {
    this.myDrafts = myDrafts
    this.finalizedVersions = finalizedVersions
  }

  sent(method: string, url: string): Call[] {
    return this.calls.filter((c) => c.method === method && c.url === url)
  }

  readonly fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    this.calls.push({ method, url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : {} })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: at, applicationVersion: '0' })
    if (url === '/api/encounters')
      return json({ serviceDate: '2026-12-04', serverNow: at, items: [{ ...taro, ...base, ...visit, billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false } }] })
    if (url === '/api/encounters/e-1') return json({ ...visit, patientId: 'p-1', serviceDate: '2026-12-04' })
    if (url === '/api/encounters/e-1/records' && method === 'GET') {
      if (this.failNextList) {
        this.failNextList = false
        return problem(500, 'internal-error')
      }
      if (this.listGate !== null) await this.listGate
      return json({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: this.finalizedVersions, myDrafts: this.myDrafts, otherDrafts: [] })
    }
    if (url === '/api/encounters/e-1/records') return this.create()
    if (url === '/api/records/r-1/discard') return this.discard()
    if (url === '/api/records/r-1/draft') return this.saveOld()
    if (url === '/api/records/r-2/draft') return json({ revision: 2, lastDraftedAt: at, clinicalAtOutsideServiceDate: false })
    if (/^\/api\/patients\/p-1/.test(url)) return json(detail)
    return new Response('', { status: 404 })
  }
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view'],
  idleTimeoutSeconds: 600,
}

const settle = (ms = 60) => act(async () => new Promise<void>((resolve) => setTimeout(resolve, ms)))
const subjective = () => screen.getByLabelText(/S（患者の訴え）/) as HTMLTextAreaElement
const write = (text: string) => fireEvent.change(subjective(), { target: { value: text } })
const toReception = () => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))

async function open(server: FakeServer) {
  vi.stubGlobal('fetch', vi.fn(server.fetch))
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  toReception()
  fireEvent.click(await screen.findByRole('row', { name: /架空　太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: /診察　対象/ })
  await settle()
}

async function openDiscardDialog(): Promise<HTMLElement> {
  fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
  return screen.findByRole('dialog', { name: '下書きを破棄する' })
}
function submitDiscard(dialog: HTMLElement) {
  fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
}
async function pressSave() {
  fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
  await settle()
}

/** サーバーでは破棄が終わったが応答が分からず、読み直しも失敗したところまで進める。 */
async function discardWithoutKnowing(server: FakeServer) {
  server.discard = () => {
    server.myDrafts = []
    server.failNextList = true
    return problem(503, 'commit-outcome-unknown')
  }
  submitDiscard(await openDiscardDialog())
  await waitFor(() => expect(screen.queryByRole('dialog', { name: '下書きを破棄する' })).toBeNull())
  await settle()
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1173 破棄できたか分からず、読み直しも失敗した後に書いた文（HZ-110）', () => {
  it.each([
    ['訂正', draft({ versionNumber: 2, baseVersionId: 'v-r-1', correctionReason: '架空の訂正' }), [finalized('r-1')]],
    ['書き直し', draft({ rewriteOf: { recordId: 'r-9', voidedAt: at } }), []],
    ['引用のある', draft({ quotations: [quotation] }), []],
  ])('%s下書き：新しい記録にはせず、書いた文を欄に残して、破棄されていると知らせる。もう一度破棄すると欄を閉じるか空にする', async (_, mine, versions) => {
    const server = new FakeServer([mine], versions)
    await open(server)
    await discardWithoutKnowing(server)
    write('分からない間に書いた文')
    await pressSave()
    expect(subjective().value).toBe('分からない間に書いた文')
    expect(screen.getByText(/この下書きは破棄されています/)).toBeTruthy()
    expect(server.sent('POST', '/api/encounters/e-1/records')).toHaveLength(0)

    // 破棄の送り直しは、サーバーが前の結果を返す
    server.discard = () => json({ recordId: 'r-1', versionNumber: mine.versionNumber, discardedAt: '2026-12-04T01:35:00Z' })
    submitDiscard(await openDiscardDialog())
    expect(await screen.findByText(/下書きを破棄しました（/)).toBeTruthy()
    await settle()
    expect((screen.queryByLabelText(/S（患者の訴え）/) as HTMLTextAreaElement | null)?.value ?? '').toBe('')
    expect(screen.queryByText(/この下書きは破棄されています/)).toBeNull()
  })

  it('確定した記録がある受付の新しい下書き：新しい記録の作成が断られても欄を閉じず、文を残す。次の保存で新しい記録に入る', async () => {
    const server = new FakeServer([draft()], [finalized('r-0')])
    await open(server)
    await discardWithoutKnowing(server)
    server.create = () => problem(500, 'internal-error')
    write('分からない間に書いた文')
    await pressSave()
    expect(subjective().value).toBe('分からない間に書いた文')
    server.create = () => json({ recordId: 'r-2', revision: 1 }, 201)
    await pressSave()
    expect(server.sent('PUT', '/api/records/r-2/draft').map((c) => c.body.subjective)).toEqual(['分からない間に書いた文'])
    expect(server.sent('PUT', '/api/records/r-1/draft')).toHaveLength(1)
    const creates = server.sent('POST', '/api/encounters/e-1/records').map((c) => c.body.requestId)
    expect(new Set(creates).size).toBe(1)
  })
})

describe('#1173 破棄の応答が分からず、読み直して分かったこと', () => {
  it('別の画面で先に確定されていれば、破棄したと言わず、確定されていると知らせる', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    server.discard = () => {
      server.myDrafts = []
      server.finalizedVersions = [finalized('r-1')]
      return problem(503, 'commit-outcome-unknown')
    }
    submitDiscard(await openDiscardDialog())
    expect(await screen.findByText(/この記録は、既に確定されています/)).toBeTruthy()
    await settle()
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
    expect(screen.queryByLabelText(/S（患者の訴え）/)).toBeNull()
  })

  it('下書きが残っていれば、破棄したと言わず、保存していない入力を残す', async () => {
    const server = new FakeServer([draft()])
    server.saveOld = () => json({ revision: 4, lastDraftedAt: at, clinicalAtOutsideServiceDate: false })
    await open(server)
    write('保存の前の入力')
    server.discard = () => problem(503, 'commit-outcome-unknown')
    submitDiscard(await openDiscardDialog())
    expect(await screen.findByText(/破棄できませんでした/)).toBeTruthy()
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
    expect(subjective().value).toBe('保存の前の入力')
  })
})

describe('#1173 破棄の後の読み直しに、別の画面で作った自分の下書きがあるとき', () => {
  it.each(['何も書かない', '待つ間に書く'] as const)('%s：書いていなければその下書きを開き、書いていれば書いた文を消さない', async (how) => {
    const server = new FakeServer([draft()])
    await open(server)
    let release = () => {}
    server.listGate = new Promise((resolve) => {
      release = resolve
    })
    server.discard = () => {
      server.myDrafts = [draft({ recordId: 'r-3', subjective: '別の画面で書いた訴え' })]
      return json({ recordId: 'r-1', versionNumber: 1, discardedAt: '2026-12-04T01:35:00Z' })
    }
    submitDiscard(await openDiscardDialog())
    await settle()
    expect(subjective().value).toBe('')
    if (how === '待つ間に書く') write('待つ間に書いた文')
    release()
    await settle()
    expect(subjective().value).toBe(how === '待つ間に書く' ? '待つ間に書いた文' : '別の画面で書いた訴え')
  })
})

describe('#1173 破棄を続けて行うとき', () => {
  it('2つ目の破棄ができなかったとき、1つ目の「破棄しました」を並べて出さない', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    server.discard = () => {
      server.myDrafts = [draft({ revision: 9, subjective: '残っている下書き' })]
      return json({ recordId: 'r-1', versionNumber: 1, discardedAt: '2026-12-04T01:35:00Z' })
    }
    submitDiscard(await openDiscardDialog())
    expect(await screen.findByText(/下書きを破棄しました/)).toBeTruthy()
    await settle()
    server.discard = () => problem(503, 'commit-outcome-unknown')
    submitDiscard(await openDiscardDialog())
    expect(await screen.findByText(/破棄できませんでした/)).toBeTruthy()
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
  })
})

describe('#1173 破棄の途中の保存（record-corrections.md 16.6）', () => {
  it('破棄の窓を開いている間は自動の保存を送らず、やめると元に戻す', async () => {
    const server = new FakeServer([draft()])
    server.saveOld = () => json({ revision: 4, lastDraftedAt: at, clinicalAtOutsideServiceDate: false })
    await open(server)
    write('保存の前の入力')
    const dialog = await openDiscardDialog()
    await settle(3400)
    expect(server.sent('PUT', '/api/records/r-1/draft')).toHaveLength(0)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await settle(3400)
    expect(server.sent('PUT', '/api/records/r-1/draft').map((c) => c.body.subjective)).toEqual(['保存の前の入力'])
  })

  it('破棄の応答を待つ間に画面を離れても、破棄する下書きへ保存を送らず、新しい記録も作らない', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    write('破棄と一緒に捨てる入力')
    let answer = () => {}
    server.discard = () =>
      new Promise((resolve) => {
        answer = () => {
          server.myDrafts = []
          resolve(json({ recordId: 'r-1', versionNumber: 1, discardedAt: '2026-12-04T01:35:00Z' }))
        }
      })
    submitDiscard(await openDiscardDialog())
    await settle()
    toReception()
    await settle()
    expect(server.sent('PUT', '/api/records/r-1/draft')).toHaveLength(0)
    answer()
    await settle()
    expect(server.sent('PUT', '/api/records/r-1/draft')).toHaveLength(0)
    expect(server.sent('POST', '/api/encounters/e-1/records')).toHaveLength(0)
  })
})
