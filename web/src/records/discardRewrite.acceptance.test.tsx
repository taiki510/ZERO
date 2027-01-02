// 実装前の受入テスト（#1173、リスクA）：診察の記録の下書きを破棄した後、同じ画面で書き直した文が、新しい下書きとして残る。
// 作る約束は「破棄の後に書く文が、どの記録の下書きになるか」。偽の API は、本物のサーバーの決まり（RecordsEndpoints.cs・RecordCorrectionsEndpoints.cs）を写す：
//   ・同じ requestId の作成は、前の記録がもう破棄されていても、その記録を 200 で返す
//   ・破棄済みの下書きへの保存は 409 draft-discarded、破棄の送り直しは前の結果を 200 で返す
//   ・確定も破棄もしていない自分の下書きが同じ受付にあれば、作成は 409 open-draft-exists
// 直し方は決めない：確かめるのは、画面に残る文と、サーバーに残った下書きと、画面が送った要求だけ。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const acceptedAt = '2026-12-04T00:02:00Z'
const at = '2026-12-04T01:31:00Z'
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const jiro = { patientId: 'p-2', patientNumber: '12357', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1975-05-05', sex: 'male' }
const patientOf: Record<string, typeof taro> = { 'e-1': taro, 'e-2': jiro }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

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

const row = (encounterId: string) => {
  const p = patientOf[encounterId]
  return {
    encounterId,
    status: 'in_examination',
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

const fieldNames = ['subjective', 'objective', 'assessment', 'plan'] as const
type Field = (typeof fieldNames)[number]
type Soap = Record<Field, string>
const emptySoap: Soap = { subjective: '', objective: '', assessment: '', plan: '' }
const labels: Record<Field, RegExp> = {
  subjective: /S（患者の訴え）/,
  objective: /O（診察・検査で分かったこと）/,
  assessment: /A（/,
  plan: /P（/,
}

type StoredDraft = {
  recordId: string
  encounterId: string
  patientId: string
  /** 記録を作った要求（訂正の下書きは null）。 */
  createRequestId: string | null
  versionNumber: number
  attemptNumber: number
  revision: number
  soap: Soap
  correctionReason: string | null
  state: 'live' | 'discarded' | 'finalized'
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }

/**
 * 起こす失敗。
 *   lost：サーバーは処理したが、応答が届かない。unknown：処理したが 503 commit-outcome-unknown が返る。
 *   not-sent：サーバーに届かず、応答もない。forbidden：403。error：500（処理していない）。
 */
type Fault = 'lost' | 'unknown' | 'not-sent' | 'forbidden' | 'error'

class FakeServer {
  readonly calls: Call[] = []
  readonly drafts: StoredDraft[] = []
  readonly finalized: { encounterId: string; body: Record<string, unknown> }[] = []
  /** 次の要求から1つずつ使う。 */
  readonly faults: { create: Fault[]; discard: Fault[]; list: Fault[] } = { create: [], discard: [], list: [] }
  /** あれば、記録の一覧の応答を、これが終わるまで返さない（中身は返す時点のもの）。 */
  listGate: Promise<void> | null = null
  /** 画面に破棄の 200 が返った後に、その記録へ送られた保存（「破棄した記録へ書き込まない」）。 */
  readonly putsAfterKnownDiscard: string[] = []
  readonly #knownDiscards = new Set<string>()

  live(encounterId: string): StoredDraft[] {
    return this.drafts.filter((d) => d.encounterId === encounterId && d.state === 'live')
  }

  creates(): Call[] {
    return this.calls.filter((c) => c.method === 'POST' && /\/api\/encounters\/[^/]+\/records$/.test(c.url))
  }

  /** 別の画面での破棄（この画面の要求としては数えない）。 */
  discardElsewhere(recordId: string): void {
    this.#latest(recordId)!.state = 'discarded'
  }

  #latest(recordId: string): StoredDraft | undefined {
    return this.drafts.filter((d) => d.recordId === recordId).at(-1)
  }

  #failed(fault: Fault | undefined, act: () => Response): Response {
    if (fault === 'forbidden') return new Response('', { status: 403 })
    if (fault === 'error') return problem(500, 'internal-error')
    if (fault === 'not-sent') throw new TypeError('架空の通信の失敗')
    const response = act()
    if (fault === 'lost') throw new TypeError('架空の通信の失敗')
    return fault === 'unknown' ? problem(503, 'commit-outcome-unknown') : response
  }

  #create(encounterId: string, body: Record<string, unknown>): Response {
    const patientId = patientOf[encounterId].patientId
    if (body.patientId !== patientId) return problem(409, 'record-context-mismatch')
    const same = this.drafts.find((d) => d.createRequestId === body.requestId)
    if (same !== undefined) return same.encounterId === encounterId ? json({ recordId: same.recordId, revision: this.#latest(same.recordId)!.revision }) : problem(409, 'request-id-reused')
    const open = this.live(encounterId)[0]
    if (open !== undefined) return problem(409, 'open-draft-exists', { recordId: open.recordId })
    const draft: StoredDraft = {
      recordId: `r-${this.drafts.length + 1}`,
      encounterId,
      patientId,
      createRequestId: String(body.requestId),
      versionNumber: 1,
      attemptNumber: 1,
      revision: 1,
      soap: emptySoap,
      correctionReason: null,
      state: 'live',
    }
    this.drafts.push(draft)
    return json({ recordId: draft.recordId, revision: 1 }, 201)
  }

  #save(recordId: string, body: Record<string, unknown>): Response {
    const d = this.#latest(recordId)
    if (d === undefined) return problem(404, 'not-found')
    if (this.#knownDiscards.has(recordId) && d.state === 'discarded') this.putsAfterKnownDiscard.push(recordId)
    if (d.patientId !== body.patientId || d.encounterId !== body.encounterId) return problem(409, 'record-context-mismatch')
    if (d.state === 'discarded') return problem(409, 'draft-discarded')
    if (d.state === 'finalized') return problem(409, 'draft-already-finalized')
    if (d.revision !== body.expectedRevision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: at })
    d.revision++
    d.soap = Object.fromEntries(fieldNames.map((f) => [f, String(body[f])])) as Soap
    if (typeof body.correctionReason === 'string') d.correctionReason = body.correctionReason
    return json({ revision: d.revision, lastDraftedAt: at, clinicalAtOutsideServiceDate: false })
  }

  #discard(recordId: string, body: Record<string, unknown>, known: boolean): Response {
    const d = this.drafts.find((x) => x.recordId === recordId && x.versionNumber === body.versionNumber && x.attemptNumber === body.attemptNumber)
    if (d === undefined) return problem(404, 'not-found')
    if (d.patientId !== body.patientId || d.encounterId !== body.encounterId) return problem(409, 'record-context-mismatch')
    if (d.state === 'finalized') return problem(409, 'draft-already-finalized')
    if (d.state === 'live' && d.revision !== body.expectedRevision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: at })
    d.state = 'discarded'
    if (known) this.#knownDiscards.add(recordId)
    return json({ recordId, versionNumber: d.versionNumber, discardedAt: '2026-12-04T01:35:00Z' })
  }

  #list(encounterId: string): Response {
    return json({
      encounterId,
      patientId: patientOf[encounterId].patientId,
      finalizedVersions: this.finalized.filter((v) => v.encounterId === encounterId).map((v) => v.body),
      myDrafts: this.live(encounterId).map((d) => ({
        recordId: d.recordId,
        versionNumber: d.versionNumber,
        attemptNumber: d.attemptNumber,
        revision: d.revision,
        clinicalAt: acceptedAt,
        clinicalAtOutsideServiceDate: false,
        lastDraftedAt: at,
        ...d.soap,
        baseVersionId: d.versionNumber > 1 ? 'v-1' : null,
        correctionReason: d.correctionReason,
        rewriteOf: null,
      })),
      otherDrafts: [],
    })
  }

  finalize(d: StoredDraft): void {
    d.state = 'finalized'
    this.finalized.push({
      encounterId: d.encounterId,
      body: {
        recordId: d.recordId, versionId: 'v-1', versionNumber: d.versionNumber, author: doctor, finalizedAt: '2026-12-04T01:40:00Z', finalizedBy: doctor,
        clinicalAt: acceptedAt, lastDraftedAt: at, ...d.soap, voiding: null, rewriteOf: null,
      },
    })
  }

  readonly fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : {}
    this.calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T01:42:00Z', items: [row('e-1'), row('e-2')] })
    const enc = /^\/api\/encounters\/(e-[12])$/.exec(url)
    if (enc) {
      const { department } = row(enc[1])
      return json({ encounterId: enc[1], patientId: patientOf[enc[1]].patientId, serviceDate: '2026-12-04', acceptedAt, department, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
    }
    const records = /^\/api\/encounters\/(e-[12])\/records$/.exec(url)
    if (records && method === 'GET') {
      if (this.listGate !== null) await this.listGate
      return this.#failed(this.faults.list.shift(), () => this.#list(records[1]))
    }
    if (records && method === 'POST') return this.#failed(this.faults.create.shift(), () => this.#create(records[1], body))
    const one = /^\/api\/records\/([^/]+)\/(draft|discard|finalize|corrections)$/.exec(url)
    if (one?.[2] === 'draft' && method === 'PUT') return this.#save(one[1], body)
    if (one?.[2] === 'discard') {
      const fault = this.faults.discard.shift()
      return this.#failed(fault, () => this.#discard(one[1], body, fault === undefined))
    }
    if (one?.[2] === 'finalize') {
      const d = this.#latest(one[1])!
      if (d.state !== 'live') return problem(409, d.state === 'discarded' ? 'draft-discarded' : 'draft-already-finalized')
      this.finalize(d)
      return json({ recordId: d.recordId, versionId: 'v-1', versionNumber: 1, finalizedAt: '2026-12-04T01:40:00Z', encounterStatus: 'examination_finished' })
    }
    if (one?.[2] === 'corrections') {
      const base = this.drafts.find((d) => d.recordId === one[1] && d.state === 'finalized')!
      const attemptNumber = this.drafts.filter((d) => d.recordId === one[1] && d.versionNumber === 2).length + 1
      this.drafts.push({ ...base, createRequestId: null, versionNumber: 2, attemptNumber, revision: 1, correctionReason: null, state: 'live' })
      return json({ recordId: one[1], versionNumber: 2, attemptNumber: 1, revision: 1 }, 201)
    }
    const m = /^\/api\/patients\/(p-[12])(\?.*)?$/.exec(url)
    if (m && method === 'GET') return json(detail(m[1] === 'p-2' ? jiro : taro))
    return new Response('', { status: 404 })
  }
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view'],
  idleTimeoutSeconds: 600, environment: null,
}

function start(): FakeServer {
  const server = new FakeServer()
  vi.stubGlobal('fetch', vi.fn(server.fetch))
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  return server
}

/** 受付一覧から診察画面を開く（開き直すときも同じ）。 */
async function openExam(encounterId = 'e-1') {
  const p = patientOf[encounterId]
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(p.name) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: new RegExp(`診察　対象：患者ID 00${p.patientNumber}`) })
  await settle()
}

/** 続きの読み直し・描き直しが終わるまで待つ（偽の API はすぐ答える。自動の保存の3秒より短くする）。 */
const settle = () => act(async () => new Promise<void>((resolve) => setTimeout(resolve, 60)))

const field = (f: Field = 'subjective') => screen.getByLabelText(labels[f]) as HTMLTextAreaElement
/** 職員が今その欄に書けるか（fireEvent は読むだけの欄にも入ってしまうので、先に確かめる）。 */
const writable = (f: Field = 'subjective') => {
  const el = screen.queryByLabelText(labels[f]) as HTMLTextAreaElement | null
  return el !== null && !el.readOnly && !el.disabled && el.closest('[inert]') === null
}
function write(text: string, f: Field = 'subjective') {
  expect(writable(f), `${f} の欄に書けること`).toBe(true)
  fireEvent.change(field(f), { target: { value: text } })
}
const saveButton = () => screen.queryByRole('button', { name: '下書きを保存する' }) as HTMLButtonElement | null
async function pressSave() {
  fireEvent.click(saveButton()!)
  await settle()
}
/** 保存するものがなくなるまで［下書きを保存する］を押す（失敗の後に職員がもう一度押す操作。3回まで）。 */
async function saveUntilDone() {
  for (let i = 0; i < 3 && saveButton()?.disabled === false; i++) await pressSave()
}

const discardDialog = () => screen.queryByRole('dialog', { name: '下書きを破棄する' })
/** 理由を入れて［破棄する］を押すまで（窓が閉じるのは待たない）。 */
async function pressDiscard() {
  fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
  const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
  fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由：書き直す' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
}
async function sendDiscard() {
  await pressDiscard()
  await waitFor(() => expect(discardDialog()).toBeNull())
}
async function discard() {
  await sendDiscard()
  await screen.findByText(/下書きを破棄しました/)
  await waitFor(() => expect(field().value).toBe(''))
  await settle()
}

/** 診察画面を開き、S に最初の文を書いて保存し、r-1 を作る。 */
async function openWithSavedDraft(first = '破棄する前の訴え'): Promise<FakeServer> {
  const server = start()
  await openExam()
  write(first)
  await pressSave()
  expect(server.live('e-1').map((d) => [d.recordId, d.soap.subjective])).toEqual([['r-1', first]])
  return server
}

/** 書いた文が欄に残り、破棄した r-1 とは別の、ただ1つの新しい下書きに入っている。r-1 は破棄のまま前の中身で残る。 */
function expectKeptInNewDraft(server: FakeServer, text: string, f: Field = 'subjective', before = '破棄する前の訴え') {
  expect(field(f).value, '書いた文が欄に残ること').toBe(text)
  const live = server.live('e-1')
  expect(live, '新しい下書きが1つだけあること').toHaveLength(1)
  expect(live[0].recordId).not.toBe('r-1')
  expect(live[0].soap).toEqual({ ...emptySoap, [f]: text })
  expect(live[0].patientId).toBe('p-1')
  expectDiscardedUnchanged(server, before)
}
function expectDiscardedUnchanged(server: FakeServer, before = '破棄する前の訴え') {
  const old = server.drafts.find((d) => d.recordId === 'r-1')!
  expect(old.state).toBe('discarded')
  expect(old.soap).toEqual({ ...emptySoap, subjective: before })
  expect(server.putsAfterKnownDiscard, '破棄したと分かった後に、その記録へ保存を送らないこと').toEqual([])
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1173 受入条件1・2：下書きを破棄した後、画面を開き直さずに書く（HZ-110）', () => {
  it.each(fieldNames)('破棄の後に %s の欄だけに書いて保存すると、新しい下書きとして残り、破棄した記録は前の中身のまま残る', async (f) => {
    const server = await openWithSavedDraft()
    await discard()
    write('破棄の後に書いた文', f)
    await pressSave()
    expectKeptInNewDraft(server, '破棄の後に書いた文', f)

    // 作った要求は、破棄した記録を作った要求と別で、開いている受付と患者を指す
    const creates = server.creates()
    expect(creates).toHaveLength(2)
    expect(creates[1].url).toBe('/api/encounters/e-1/records')
    expect(creates[1].body).toMatchObject({ patientId: 'p-1', recordType: 'physician_soap' })
    expect(creates[1].body?.requestId).not.toBe(creates[0].body?.requestId)
    expect(screen.queryByText(/この下書きは破棄されています/)).toBeNull()

    // 受付一覧から開き直しても、書いた文が出る
    await openExam()
    expect(field(f).value).toBe('破棄の後に書いた文')
  })

  it('自動の保存（最後の入力から3秒）でも残る', async () => {
    const server = await openWithSavedDraft()
    await discard()
    write('自動で保存される文')
    await act(async () => new Promise<void>((resolve) => setTimeout(resolve, 3300)))
    await waitFor(() => expect(server.live('e-1')).toHaveLength(1))
    await settle()
    expectKeptInNewDraft(server, '自動で保存される文')
  })

  it('保存を待たずに画面を離れても、書いた文が新しい下書きに残る', async () => {
    const server = await openWithSavedDraft()
    await discard()
    write('離れる前に書いた文')
    await openExam()
    expectKeptInNewDraft(server, '離れる前に書いた文')
  })

  it('保存を待たずに確定へ進むと、書いた文を確かめて、新しい記録として確定する', async () => {
    const server = await openWithSavedDraft()
    await discard()
    write('確定する文')
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(within(dialog).getByText('確定する文')).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    await screen.findByText(/確定しました/)
    expect(server.finalized.map((v) => [v.body.recordId, v.body.subjective])).toEqual([['r-2', '確定する文']])
    expectDiscardedUnchanged(server)
  })

  it('破棄と書き直しを2回続けても、そのたびに別の新しい下書きになる', async () => {
    const server = await openWithSavedDraft()
    await discard()
    write('2つ目の文')
    await pressSave()
    expect(field().value).toBe('2つ目の文')
    await discard()
    write('3つ目の文')
    await pressSave()
    expect(field().value).toBe('3つ目の文')
    expect(server.drafts.map((d) => [d.recordId, d.state, d.soap.subjective])).toEqual([
      ['r-1', 'discarded', '破棄する前の訴え'],
      ['r-2', 'discarded', '2つ目の文'],
      ['r-3', 'live', '3つ目の文'],
    ])
    expect(new Set(server.creates().map((c) => c.body?.requestId)).size).toBe(3)
    expect(server.putsAfterKnownDiscard).toEqual([])
  })
})

describe('#1173 受入条件1・2：破棄の後の新しい下書きの作成が失敗したとき（権限がない・二重に送る・途中で止まる）', () => {
  it('作成の応答だけが届かなければ、書いた文を残し、送り直しで2つ目の新しい記録を作らない', async () => {
    const server = await openWithSavedDraft()
    await discard()
    server.faults.create.push('lost')
    write('破棄の後に書いた文')
    await pressSave()
    expect(field().value).toBe('破棄の後に書いた文')
    await saveUntilDone()
    expectKeptInNewDraft(server, '破棄の後に書いた文')
    expect(server.drafts).toHaveLength(2)
    const ids = server.creates().map((c) => c.body?.requestId)
    expect(ids[1]).not.toBe(ids[0])
    expect(new Set(ids.slice(1)).size, '結果が分からない作成は、同じ requestId で送り直すこと').toBe(1)
  })

  it.each(['forbidden', 'error', 'not-sent'] as const)('作成が %s で断られても、書いた文を残し、もう一度保存すると新しい下書きになる', async (fault) => {
    const server = await openWithSavedDraft()
    await discard()
    server.faults.create.push(fault)
    write('破棄の後に書いた文')
    await pressSave()
    expect(field().value).toBe('破棄の後に書いた文')
    expect(server.live('e-1')).toHaveLength(0)
    await saveUntilDone()
    expectKeptInNewDraft(server, '破棄の後に書いた文')
  })
})

describe('#1173 受入条件3：破棄の応答が分からないとき（HZ-110）', () => {
  // サーバーでは破棄が終わっている。画面がすぐ読み直して空の欄にしても、前の文を出したままでもよい。書いた文が残ることだけを確かめる。
  for (const reread of ['読み直せる', '次の読み直しも失敗する'] as const) {
    it.each(['lost', 'unknown'] as const)(`破棄は終わっていて応答が %s（${reread}）：その後に書いた文が、新しい下書きに残る`, async (fault) => {
      const server = await openWithSavedDraft()
      server.faults.discard.push(fault)
      if (reread !== '読み直せる') server.faults.list.push('error')
      await sendDiscard()
      await settle()
      expect(server.drafts[0].state).toBe('discarded')
      if (!writable()) {
        // 読み直しに失敗して欄を閉じたときは、書いた文は失われない。開き直してから書く
        server.faults.list.length = 0
        await openExam()
      }
      write('応答を待たずに書いた文')
      await saveUntilDone()
      expectKeptInNewDraft(server, '応答を待たずに書いた文')
      expect(new Set(server.creates().map((c) => c.body?.requestId)).size).toBe(2)
    })
  }

  it('破棄を送り直して 200 が返った後に書いても、新しい下書きに残る', async () => {
    const server = await openWithSavedDraft()
    server.faults.discard.push('lost')
    await sendDiscard()
    await settle()
    // 画面が読み直して破棄済みと分かったなら、送り直す操作はない
    if (screen.queryByRole('button', { name: '下書きを破棄する' }) !== null) await discard()
    expect(field().value).toBe('')
    write('送り直しの後に書いた文')
    await pressSave()
    expectKeptInNewDraft(server, '送り直しの後に書いた文')
  })

  it('破棄がサーバーに届いていなければ、保存する前だった入力も残り、前の下書きに保存する（別の記録を作らない）', async () => {
    const server = await openWithSavedDraft()
    write('破棄の直前に書き足した文')
    server.faults.discard.push('not-sent')
    await sendDiscard()
    await settle()
    expect(field().value).toBe('破棄の直前に書き足した文')
    await saveUntilDone()
    expect(field().value).toBe('破棄の直前に書き足した文')
    expect(server.drafts.map((d) => [d.recordId, d.state, d.soap.subjective])).toEqual([['r-1', 'live', '破棄の直前に書き足した文']])
    expect(server.creates()).toHaveLength(1)
  })

  it.each(['書くだけ', '書いてすぐ［下書きを保存する］を押す'] as const)('破棄の後の読み直しを待つ間（%s）：欄に書けるなら書いた文が残り、破棄した記録へ送らない', async (how) => {
    const server = await openWithSavedDraft()
    let release = () => {}
    server.listGate = new Promise((resolve) => {
      release = resolve
    })
    await sendDiscard()
    await settle()
    const wroteWhileWaiting = writable()
    if (wroteWhileWaiting) {
      write('読み直しの間に書いた文')
      if (how !== '書くだけ' && saveButton()?.disabled === false) await pressSave()
    }
    server.listGate = null
    release()
    await settle()
    // 待つ間は欄を閉じる作りなら、読み直した後に書く
    if (!wroteWhileWaiting) write('読み直しの間に書いた文')
    expect(field().value).toBe('読み直しの間に書いた文')
    await saveUntilDone()
    expectKeptInNewDraft(server, '読み直しの間に書いた文')
  })

  // 上と同じ場面で、破棄の応答が分からないとき。読み直して空の欄にする作りでも、待つ間に書いた文は消さない。
  // 読み直さずに前の文を出したままにする作りなら、保存が断られた後の読み直しが止まる（どちらの作りでもよい）。
  for (const how of ['書くだけ', '書いてすぐ［下書きを保存する］を押す'] as const) {
    it.each(['lost', 'unknown'] as const)(`破棄は終わっていて応答が %s、その後の読み直しを待つ間（${how}）：欄に書けるなら書いた文が残り、新しい下書きに入る`, async (fault) => {
      const server = await openWithSavedDraft()
      server.faults.discard.push(fault)
      let release = () => {}
      server.listGate = new Promise((resolve) => {
        release = resolve
      })
      await pressDiscard()
      await settle()
      expect(server.drafts[0].state).toBe('discarded')
      // 読み直しが終わるまで破棄の窓を出しておく作りなら、その間は欄に書けない
      const wroteWhileWaiting = discardDialog() === null && writable()
      if (wroteWhileWaiting) {
        write('応答が分からない間に書いた文')
        if (how !== '書くだけ' && saveButton()?.disabled === false) await pressSave()
      }
      server.listGate = null
      release()
      await settle()
      await waitFor(() => expect(discardDialog()).toBeNull())
      // 待つ間は欄を閉じる作りなら、読み直した後に書く
      if (!wroteWhileWaiting) write('応答が分からない間に書いた文')
      expect(field().value, '読み直しが終わっても、書いた文が欄に残ること').toBe('応答が分からない間に書いた文')
      await saveUntilDone()
      expectKeptInNewDraft(server, '応答が分からない間に書いた文')
      expect(new Set(server.creates().map((c) => c.body?.requestId)).size).toBe(2)
    })
  }

  it('破棄の後の読み直しに失敗したとき：欄に書けるなら書いた文が残り、書けなければ開き直して書ける', async () => {
    const server = await openWithSavedDraft()
    server.faults.list.push('error')
    await sendDiscard()
    await settle()
    if (!writable()) await openExam()
    write('読み直しに失敗した後の文')
    await saveUntilDone()
    expectKeptInNewDraft(server, '読み直しに失敗した後の文')
  })

  it('訂正の下書きの破棄の応答が届かないとき：訂正の文を、確定した記録と別の新しい記録にしない。書いた文は画面から消えない', async () => {
    const server = await openWithSavedDraft('確定した訴え')
    server.finalize(server.drafts[0])
    await openExam()
    fireEvent.click(screen.getByRole('button', { name: '訂正する' }))
    await screen.findByLabelText(/訂正の理由/)
    server.faults.discard.push('lost')
    await sendDiscard()
    await settle()
    // 読み直して訂正の欄を閉じる作りなら、書く欄がないので失われる文もない
    if (writable()) {
      write('訂正として書いた文')
      await saveUntilDone()
      const shown = (screen.queryByLabelText(labels.subjective) as HTMLTextAreaElement | null)?.value === '訂正として書いた文' || document.body.textContent!.includes('訂正として書いた文')
      expect(shown, '書いた訂正の文が画面のどこかで読めること').toBe(true)
    }
    expect(server.creates(), '訂正の文から新しい記録を作らないこと').toHaveLength(1)
    expect(server.finalized.map((v) => v.body.subjective)).toEqual(['確定した訴え'])
    expect(server.drafts.find((d) => d.versionNumber === 2 && d.attemptNumber === 1)).toMatchObject({ state: 'discarded', soap: { subjective: '確定した訴え' } })
  })
})

describe('#1173 受入条件4：別の画面で破棄された下書きを開いたままの画面', () => {
  const notice = 'この下書きは破棄されています（別の画面で破棄した可能性があります）。'

  it.each(['この画面で作った下書き', '開いたときにあった下書き'] as const)('%s：保存すると今までどおり知らせを出して読み直し、破棄した記録も新しい記録も書かない。その後に書いた文は新しい下書きに残る', async (kind) => {
    const server = await openWithSavedDraft()
    if (kind === '開いたときにあった下書き') {
      cleanup()
      render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
      await openExam()
    }
    server.discardElsewhere('r-1')
    write('別の画面の破棄を知らずに書いた文')
    await pressSave()
    expect(await screen.findByText(notice)).toBeTruthy()
    expect(field().value).toBe('') // 読み直した内容（下書きなし）にする。今の扱いのまま
    expect(server.creates()).toHaveLength(1)
    expect(server.live('e-1')).toHaveLength(0)
    expectDiscardedUnchanged(server)

    write('知らせの後に書いた文')
    await pressSave()
    expectKeptInNewDraft(server, '知らせの後に書いた文')
  })
})

describe('#1173：操作の順番を入れ替えても、書いた文は開いている受付のただ1つの生きた下書きに入る（design-and-verification.md 3.5）', () => {
  type Op = 'write' | 'write-create-lost' | 'discard' | 'discard-lost' | 'reopen' | 'other-patient'
  const ops: readonly Op[] = ['write', 'write', 'write', 'write-create-lost', 'discard', 'discard', 'discard-lost', 'reopen', 'other-patient']

  /** 種を固定した乱数（mulberry32）。 */
  function random(seed: number): () => number {
    let a = seed
    return () => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296
    }
  }

  it.each([1173, 2026, 7])('種 %i：書く・破棄する・応答が届かない・開き直す・別の患者を開くを混ぜる', async (seed) => {
    const next = random(seed)
    const server = start()
    let current = 'e-1'
    await openExam(current)
    const done: string[] = []
    const frozen = new Map<string, string>()
    for (let step = 1; step <= 14; step++) {
      // 破棄できる下書きがないときは書く
      const drawn = ops[Math.floor(next() * ops.length)]
      const op: Op = drawn.startsWith('discard') && screen.queryByRole('button', { name: '下書きを破棄する' }) === null ? 'write' : drawn
      done.push(op)
      const trace = `種 ${seed}：${done.join(' → ')}`
      if (op === 'write' || op === 'write-create-lost') {
        const text = `${current} の架空の文 ${step}`
        if (op === 'write-create-lost' && server.live(current).length === 0) server.faults.create.push('lost')
        write(text)
        await saveUntilDone()
        server.faults.create.length = 0
        expect(field().value, `${trace}：書いた文が欄に残る`).toBe(text)
        expect(server.live(current).map((d) => d.soap.subjective), `${trace}：生きた下書きが1つで、書いた文が入っている`).toEqual([text])
      } else if (op === 'discard' || op === 'discard-lost') {
        if (op === 'discard-lost') server.faults.discard.push('lost')
        await sendDiscard()
        await settle()
        expect(server.live(current), `${trace}：破棄した`).toHaveLength(0)
      } else {
        if (op === 'other-patient') current = current === 'e-1' ? 'e-2' : 'e-1'
        await openExam(current)
        expect(field().value, `${trace}：開いた受付の下書きが出る`).toBe(server.live(current)[0]?.soap.subjective ?? '')
      }
      for (const d of server.drafts) {
        expect(d.patientId, `${trace}：下書きの患者は受付の患者`).toBe(patientOf[d.encounterId].patientId)
        if (d.soap.subjective !== '') expect(d.soap.subjective.startsWith(d.encounterId), `${trace}：別の受付の文が入らない`).toBe(true)
        if (d.state !== 'discarded') continue
        const now = JSON.stringify(d)
        expect(now, `${trace}：破棄した記録は変わらない`).toBe(frozen.get(d.recordId) ?? now)
        frozen.set(d.recordId, now)
      }
      expect(server.putsAfterKnownDiscard, `${trace}：破棄したと分かった記録へ保存を送らない`).toEqual([])
    }
    expect(done.some((op, i) => op.startsWith('discard') && done.slice(i + 1).some((o) => o.startsWith('write')))).toBe(true)
  })
})
