// 下書きの破棄と、その後の書き直しの細かい分かれ（#1173、HZ-110・HZ-187）。受入テスト discardRewrite.acceptance.test.tsx が見ていない場面を確かめる：
// 破棄できたか分からないまま読み直しも失敗したときの、訂正・書き直し・引用のある下書き／確定した記録がある受付／別の画面での確定・作成／続けての破棄／破棄の途中の保存／
// 破棄の窓を開いた後に、開いている下書きが別のものに替わる。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { choices } from './draftMergeKit.test'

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

  /** 破棄を送った先。 */
  discarded(): string[] {
    return this.calls.filter((c) => c.method === 'POST' && c.url.endsWith('/discard')).map((c) => c.url.split('/')[3])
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
    // r-1 のほかの下書きは、送れば破棄される（サーバーは、書き手と値がそろっていれば断らない）
    const other = /^\/api\/records\/(r-[23])\/discard$/.exec(url)
    if (other) {
      this.myDrafts = this.myDrafts.filter((d) => d.recordId !== other[1])
      return json({ recordId: other[1], versionNumber: 1, discardedAt: '2026-12-04T01:35:00Z' })
    }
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
  idleTimeoutSeconds: 600, environment: null,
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

/** r-1 への保存を、呼ぶまで答えない形にする。 */
function holdSave(server: FakeServer): (answer: Response) => Promise<void> {
  let resolve: (r: Response) => void = () => {}
  server.saveOld = () => new Promise((done) => (resolve = done))
  return async (answer) => {
    resolve(answer)
    await settle()
  }
}
const discardDialog = () => screen.queryByRole('dialog', { name: '下書きを破棄する' })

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
    // 次にすることまで書く（#1201）
    expect(screen.getByText(/この下書きは破棄されています.*要る文を写してから、［下書きを破棄する］を押して片付けてください。/)).toBeTruthy()
    expect(screen.queryByText(/破棄できたかどうか確かめられませんでした/)).toBeNull()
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

describe('#1201 破棄できたか分からないことの知らせと、後の保存で分かったこと', () => {
  it('応答も読み直しも届かなければ、「できませんでした」と言い切らない。保存し直したら「破棄されていて、新しい下書きに保存した」に替える', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    await discardWithoutKnowing(server)
    expect(screen.getByText(/破棄できたかどうか確かめられませんでした。画面の文は残っています。/)).toBeTruthy()
    expect(screen.queryByText(/破棄できませんでした/)).toBeNull()
    write('分からない間に書いた文')
    await pressSave()
    expect(server.sent('PUT', '/api/records/r-2/draft')).toHaveLength(1)
    expect(screen.queryByText(/確かめられませんでした/)).toBeNull()
    expect(screen.getByText(/前の下書きは破棄されていました。画面の文は、新しい下書きとして保存しました。/)).toBeTruthy()
  })

  it('保存が通って、破棄が届いていなかったと分かったら、「下書きは破棄されていません」に替える', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    await discardWithoutKnowing(server)
    server.saveOld = () => json({ revision: 4, lastDraftedAt: at, clinicalAtOutsideServiceDate: false })
    write('分からない間に書いた文')
    await pressSave()
    expect(screen.queryByText(/確かめられませんでした/)).toBeNull()
    expect(screen.getByText(/下書きは破棄されていません。破棄するときは、もう一度［下書きを破棄する］を押してください。/)).toBeTruthy()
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

describe('#1173 破棄の窓を開いた後に、開いている下書きが別のものに替わったとき（HZ-187）', () => {
  /** 別の画面で r-1 を片付け、（あれば）新しい下書き r-3 を保存した。 */
  const elsewhere = {
    '別の画面で破棄': { type: 'draft-discarded', versions: [], notice: /破棄しようとした下書きは、既に破棄されていました.*何も破棄していません/ },
    '別の画面で確定': { type: 'draft-already-finalized', versions: [finalized('r-1')], notice: /破棄しようとした下書きは、既に確定されていました.*何も破棄していません/ },
  } as const
  const cases = (Object.keys(elsewhere) as (keyof typeof elsewhere)[]).flatMap((how) => (['応答が返る前', '応答が返った後'] as const).map((when) => [how, when] as const))

  /** 欄に書き足し、保存を送ったまま窓を開き、［破棄する］を押す前か後に、その保存が断られる。 */
  async function pressAround(server: FakeServer, how: keyof typeof elsewhere, when: '応答が返る前' | '応答が返った後', left: Record<string, unknown>[]) {
    await open(server)
    const answer = holdSave(server)
    write('最初の画面で書き足した文')
    fireEvent.blur(subjective())
    const dialog = await openDiscardDialog()
    expect(server.sent('PUT', '/api/records/r-1/draft')).toHaveLength(1)
    server.myDrafts = left
    server.finalizedVersions = [...elsewhere[how].versions]
    const refused = () => answer(problem(409, elsewhere[how].type))
    if (when === '応答が返った後') {
      await refused()
      // 窓は、開いたときの下書き（10:31 に保存）を指したまま
      expect(discardDialog()?.textContent).toContain('最後に保存 10:31')
    }
    submitDiscard(dialog)
    await settle()
    if (when === '応答が返る前') await refused()
    await waitFor(() => expect(discardDialog(), '窓が黙って残らない').toBeNull())
    await settle()
  }

  it.each(cases)('%sして新しい下書きがあり、保存の%sに［破棄する］を押す：新しい下書きへ破棄を送らず、窓を閉じて知らせる', async (how, when) => {
    const server = new FakeServer([draft()])
    await pressAround(server, how, when, [draft({ recordId: 'r-3', revision: 7, subjective: '別の画面で書いた残すべき文', lastDraftedAt: '2026-12-04T01:50:00Z' })])
    expect(server.discarded()).toEqual([])
    expect(screen.getByText(elsewhere[how].notice).textContent).toContain('今は別の下書きを開いています')
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
    expect(subjective().value).toBe('別の画面で書いた残すべき文')

    // 内容を確かめて窓を開き直せば、その下書きを破棄できる
    submitDiscard(await openDiscardDialog())
    expect(await screen.findByText(/下書きを破棄しました/)).toBeTruthy()
    expect(server.discarded()).toEqual(['r-3'])
  })

  it.each(cases)('%sして残る下書きがなく、保存の%sに［破棄する］を押す：何も送らず、窓を閉じて知らせる', async (how, when) => {
    const server = new FakeServer([draft()])
    await pressAround(server, how, when, [])
    expect(server.discarded()).toEqual([])
    expect(screen.getByText(elsewhere[how].notice).textContent).not.toContain('別の下書き')
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
  })

  it('保存が通って revision だけが進んだときは、同じ下書きを新しい revision で1回だけ破棄する。待つ間は［やめる］と二度押しを受けない', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    const answer = holdSave(server)
    write('最初の画面で書き足した文')
    fireEvent.blur(subjective())
    const dialog = await openDiscardDialog()
    submitDiscard(dialog)
    expect((within(dialog).getByRole('button', { name: 'やめる' }) as HTMLButtonElement).disabled).toBe(true)
    expect((within(dialog).getByRole('button', { name: '破棄する' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    server.discard = () => {
      server.myDrafts = []
      return json({ recordId: 'r-1', versionNumber: 1, discardedAt: '2026-12-04T01:35:00Z' })
    }
    await answer(json({ revision: 4, lastDraftedAt: at, clinicalAtOutsideServiceDate: false }))
    expect(await screen.findByText(/下書きを破棄しました（/)).toBeTruthy()
    expect(server.sent('POST', '/api/records/r-1/discard').map((c) => c.body.expectedRevision)).toEqual([4])
  })

  /** 破棄の結果が分からないまま書き、その保存を送った状態で窓を開いて［破棄する］を押す。 */
  async function discardAgainWhileSaving(server: FakeServer) {
    await open(server)
    await discardWithoutKnowing(server)
    const answer = holdSave(server)
    write('分からない間に書いた文')
    fireEvent.blur(subjective())
    submitDiscard(await openDiscardDialog())
    await answer(problem(409, 'draft-discarded'))
    await waitFor(() => expect(discardDialog()).toBeNull())
    await settle()
  }

  it('前の破棄が終わっていて、画面の文を新しい記録に保存し直したとき：窓で見ていた文のままなので、その新しい記録を破棄する', async () => {
    const server = new FakeServer([draft()])
    await discardAgainWhileSaving(server)
    expect(server.sent('PUT', '/api/records/r-2/draft').map((c) => c.body.subjective)).toEqual(['分からない間に書いた文'])
    expect(server.discarded()).toEqual(['r-1', 'r-2'])
    expect(screen.getByText(/下書きを破棄しました/)).toBeTruthy()
    expect(subjective().value).toBe('')
  })

  it('前の破棄が終わっていて、画面の文を新しい記録に保存し直せなかったとき：窓を閉じて知らせ、文を欄に残す', async () => {
    const server = new FakeServer([draft()])
    server.create = () => problem(500, 'internal-error')
    await discardAgainWhileSaving(server)
    expect(server.discarded()).toEqual(['r-1'])
    expect(screen.getByText(/この下書きは既に破棄されています。画面の文は、まだ保存できていません/)).toBeTruthy()
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
    expect(subjective().value).toBe('分からない間に書いた文')
  })

  it('#1361：その後に保存し直せたら、「画面の文は、まだ保存できていません」を「保存しました」と並べて残さない', async () => {
    const server = new FakeServer([draft()])
    server.create = () => problem(500, 'internal-error')
    await discardAgainWhileSaving(server)
    server.create = () => json({ recordId: 'r-2', revision: 1 }, 201)
    await pressSave()
    expect(server.sent('PUT', '/api/records/r-2/draft').map((c) => c.body.subjective)).toEqual(['分からない間に書いた文'])
    expect(screen.getByText(/保存しました（/)).toBeTruthy()
    expect(screen.queryByText(/まだ保存できていません/)).toBeNull()
  })
})

describe('#1201 前の破棄が終わっていて、別の画面に新しい下書きがあり、画面の文を保存し直せなかったとき', () => {
  it('両方で変わった S の文が並び、［下書きを保存する］は押せないので、それを頼まず、残す文を選ぶよう案内する', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    await discardWithoutKnowing(server)
    server.create = () => {
      server.myDrafts = [draft({ recordId: 'r-3', subjective: '別の画面で書いた文' })]
      return json({ type: 'urn:zero:problem:open-draft-exists', title: 'x', status: 409, recordId: 'r-3' }, 409)
    }
    const answer = holdSave(server)
    write('分からない間に書いた文')
    fireEvent.blur(subjective())
    submitDiscard(await openDiscardDialog())
    await answer(problem(409, 'draft-discarded'))
    await waitFor(() => expect(discardDialog()).toBeNull())
    await settle()
    expect(server.discarded()).toEqual(['r-1'])
    expect(screen.getByRole<HTMLButtonElement>('button', { name: '下書きを保存する' }).disabled).toBe(true)
    expect(screen.queryByText(/［下書きを保存する］を押してください/)).toBeNull()
    expect(screen.getByText(/何も破棄していません。この下書きは、別の画面で.*両方で変わった欄は、残す文を選んでください。/)).toBeTruthy()
    expect(choices()).toEqual(['S（患者の訴え）'])
  })
})

describe('#1173 画面が消えた後（ロックなど）に届いた「破棄済み」（HZ-102）', () => {
  it('破棄の結果が分からないまま送った保存の応答が、画面が消えた後に届いても、新しい記録を作らない', async () => {
    const server = new FakeServer([draft()])
    await open(server)
    await discardWithoutKnowing(server)
    const answer = holdSave(server)
    write('分からない間に書いた文')
    fireEvent.blur(subjective())
    expect(server.sent('PUT', '/api/records/r-1/draft')).toHaveLength(1)
    cleanup()
    await answer(problem(409, 'draft-discarded'))
    expect(server.sent('POST', '/api/encounters/e-1/records')).toHaveLength(0)
    expect(server.sent('PUT', '/api/records/r-2/draft')).toHaveLength(0)
  })
})
