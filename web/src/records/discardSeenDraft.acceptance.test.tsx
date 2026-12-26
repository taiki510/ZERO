// #1201（リスクA。REQ-320、HZ-187）の受入テスト：下書きが別のものに替わった直後に［下書きを破棄する］を押しても、医師が見ていない下書きを、
// それと気づかないまま破棄しないこと。架空の患者だけを使う。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。PR 本文）。破棄の窓を開いた「後」に替わる場面は discardRewrite.impl.test.tsx が受け持つ。
// 偽のサーバーの判定は、本物（RecordCorrectionsEndpoints.cs の破棄、#1183 の保存）の写し：破棄済みへの破棄の送り直しは 200 で前の結果を返し、
// 同じ書き手が番号をそろえて送った破棄は断らない。だから、見ていない下書きを守れるのは画面だけである。
// 守り方は決めない（窓を開かない・フォーカスを移す・押せなくする、のどれでもよい）。結果として、見ていない下書きが破棄されないことを見る。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const acceptedAt = '2026-12-12T00:55:00Z'
/** どの下書きも同じ分に保存されている：「最後に保存 10:03」では、どの下書きかを見分けられない。 */
const savedAt = '2026-12-12T01:03:00Z'
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (type: string, status = 409) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

type Key = { recordId: string; versionNumber: number; attemptNumber: number }
type Text = { subjective: string; plan: string }
type Live = Key & Text & { revision: number }
type How = 'discarded' | 'finalized'
/** 画面を開いたときに欄に出ている（医師が見ていた）下書きの文。 */
const seenText: Text = { subjective: '頭が重いという架空の訴え', plan: '' }
const idOf = (k: Key) => `${k.recordId}・第${k.versionNumber}版・試み${k.attemptNumber}`

function gate() {
  let open = () => {}
  const wait = new Promise<void>((resolve) => (open = resolve))
  return { wait, open }
}

/** 下書き・破棄・確定の状態を持つ偽のサーバー。elsewhere が、同じ医師の「別の画面」の操作。 */
class Server {
  live: Live | null
  readonly ended = new Map<string, How>()
  /** 確定した版（記録 → 版の文）。 */
  readonly versions = new Map<string, string[]>()
  /** この画面が送り、サーバーが新しく破棄した下書き。 */
  readonly discarded: string[] = []
  /** この画面が破棄を送った先（送り直しも数える）。 */
  readonly requested: string[] = []
  saves = 0
  /** あれば、開くまで保存・一覧の読みに答えない。 */
  saveGate: ReturnType<typeof gate> | null = null
  listGate: ReturnType<typeof gate> | null = null
  listFails = false
  /** 破棄を受け付けたうえで、応答だけを「分からない」にする。 */
  discardAnswerLost = false
  /** 破棄を受け付けた時点で呼ぶ（乱数の試験が使う）。 */
  onDiscarded: (id: string) => void = () => undefined
  private records = 1

  constructor(kind: Kind) {
    this.live = { recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 3, ...seenText }
    if (kind.startsWith('訂正')) this.end('finalized', seenText)
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => this.answer(String(input), init?.method ?? 'GET', typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {})))
  }

  /** 今の下書きを片付け、text があれば次の下書きを書いて保存する。破棄 → 初版なら新しい記録、訂正なら作り直した訂正。確定 → その訂正。 */
  end(how: How, text: Text | null) {
    const d = this.live
    if (d === null) throw new Error('下書きがない')
    this.ended.set(idOf(d), how)
    if (how === 'finalized') this.versions.set(d.recordId, [...(this.versions.get(d.recordId) ?? []), d.subjective])
    this.live = null
    if (text === null) return
    const next =
      how === 'finalized'
        ? { recordId: d.recordId, versionNumber: d.versionNumber + 1, attemptNumber: 1 }
        : d.versionNumber > 1
          ? { recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: d.attemptNumber + 1 }
          : { recordId: `r-${++this.records}`, versionNumber: 1, attemptNumber: 1 }
    this.live = { ...next, revision: 3, ...text }
  }

  /** 名指しされた下書きが、今も書ける形で残っていれば null。 */
  private judge(key: Key, revision: unknown): Response | null {
    const how = this.ended.get(idOf(key))
    if (how !== undefined) return problem(how === 'finalized' ? 'draft-already-finalized' : 'draft-discarded')
    if (this.live === null || idOf(this.live) !== idOf(key)) return problem('draft-not-found')
    return this.live.revision === revision ? null : problem('draft-revision-conflict')
  }

  private async answer(url: string, method: string, body: Json): Promise<Response> {
    if (url === '/api/encounters/e-1')
      return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
    if (url === '/api/encounters/e-1/records' && method === 'GET') {
      await this.listGate?.wait
      return this.listFails ? problem('internal-error', 500) : json(this.list())
    }
    const write = /^\/api\/records\/([^/]+)\/(draft|discard)$/.exec(url)
    if (write === null) return new Response('', { status: 404 })
    const key: Key = { recordId: write[1], versionNumber: Number(body.versionNumber), attemptNumber: Number(body.attemptNumber) }
    if (write[2] === 'draft') {
      this.saves++
      await this.saveGate?.wait
      const refused = this.judge(key, body.expectedRevision)
      if (refused !== null) return refused
      const d = this.live!
      this.live = { ...d, revision: d.revision + 1, subjective: String(body.subjective), plan: String(body.plan) }
      return json({ revision: this.live.revision, lastDraftedAt: savedAt, clinicalAtOutsideServiceDate: false, quotations: [] })
    }
    this.requested.push(idOf(key))
    if (this.ended.get(idOf(key)) !== 'discarded') {
      const refused = this.judge(key, body.expectedRevision)
      if (refused !== null) return refused
      this.end('discarded', null)
      this.discarded.push(idOf(key))
      this.onDiscarded(idOf(key))
    }
    if (this.discardAnswerLost) return problem('commit-outcome-unknown', 503)
    return json({ recordId: key.recordId, versionNumber: key.versionNumber, discardedAt: '2026-12-12T01:05:00Z' })
  }

  private list(): Json {
    const rest = { objective: '', assessment: '', clinicalAt: acceptedAt, lastDraftedAt: savedAt, quotations: [], rewriteOf: null }
    const d = this.live
    return {
      encounterId: 'e-1', patientId: 'p-1', otherDrafts: [],
      finalizedVersions: [...this.versions].map(([recordId, texts]) => ({
        recordId, versionId: `v-${recordId}-${texts.length}`, versionNumber: texts.length, author: doctor, finalizedAt: savedAt, finalizedBy: doctor, subjective: texts.at(-1), plan: '', voiding: null, addenda: [], ...rest,
      })),
      myDrafts:
        d === null
          ? []
          : [{ ...d, clinicalAtOutsideServiceDate: false, baseVersionId: d.versionNumber === 1 ? null : `v-${d.recordId}-${d.versionNumber - 1}`, correctionReason: d.versionNumber === 1 ? null : '架空の訂正の理由', ...rest }],
    }
  }
}

/** 見ていた下書きと、別の画面での片付け方。替わった後の下書きは、順に、別の記録・同じ記録の次の版・同じ版の次の試み。 */
const kinds = ['初版を別の画面で破棄して書き直した', '初版を別の画面で確定して訂正を始めた', '訂正を別の画面で破棄して作り直した'] as const
type Kind = (typeof kinds)[number]
const howOf = (kind: Kind): How => (kind.includes('確定して') ? 'finalized' : 'discarded')

const other: Text = { subjective: 'せきが続くという架空の訴え', plan: '' }
/** 見ていた下書きと同じ文から始まり、P だけが違う。訂正の下書きはサーバーが最新の版の4欄を写して作るので、作り直した訂正はこの形になりやすい。 */
const sameStart: Text = { ...seenText, plan: '次回に採血という架空の計画' }
const settle = (ms = 40) => act(async () => new Promise<void>((resolve) => setTimeout(resolve, ms)))
const S = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S（患者の訴え）/ })
const P = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^P（/ })
const discardButton = () => screen.queryByRole<HTMLButtonElement>('button', { name: '下書きを破棄する' })
const theButton = () => screen.getByRole<HTMLButtonElement>('button', { name: '下書きを破棄する' })
const theDialog = () => screen.queryByRole('dialog', { name: '下書きを破棄する' })
/** 欄に出ているのが、書いていたのとは別の下書きであることの知らせ（文の型は PR #1191・#1208 の知らせ「今は…下書き…を開いています」）。 */
const otherDraftNotice = /今は[^。]*下書き[^。]*を開いています/
const bodyText = () => document.body.textContent

async function open(kind: Kind): Promise<Server> {
  const server = new Server(kind)
  render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />)
  await waitFor(() => expect(S().value).toBe('頭が重いという架空の訴え'))
  await settle()
  return server
}

/** S に打つ（書いている欄にフォーカスがある）。 */
function type(text: string) {
  act(() => S().focus())
  fireEvent.change(S(), { target: { value: text } })
}
/** マウスのボタンを押し下げる。ブラウザはここでフォーカスを移すので、書いていた欄を離れ、保存が送られる。 */
function pressDown() {
  const button = theButton()
  fireEvent.pointerDown(button)
  fireEvent.mouseDown(button)
  if (!button.disabled) act(() => button.focus())
}
/** 離す。detail は続けて押した回数。その間にボタンが消えていれば、何も起きない。 */
async function release(detail = 1) {
  const button = discardButton()
  if (button !== null) {
    fireEvent.pointerUp(button)
    fireEvent.mouseUp(button)
    fireEvent.click(button, { detail })
  }
  await settle()
}
/** Enter を押す：フォーカスのあるボタンだけが押される。 */
async function enter() {
  const now = document.activeElement
  if (now instanceof HTMLButtonElement && !now.disabled) fireEvent.click(now, { detail: 0 })
  await settle()
}
/** 破棄の窓が開いていれば、医師が文を読まずに理由を入れて［破棄する］まで進む。 */
async function goThrough() {
  const dialog = theDialog()
  if (dialog === null) return
  fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
  await settle()
}

/** 書き足して［下書きを破棄する］へ移ったところで、別の画面の操作に当たって保存が断られ、欄が別の下書きに替わる。 */
async function replaceWhile(server: Server, kind: Kind, move: () => void, text: Text | null = other) {
  type(`${seenText.subjective}に書き足した文`)
  server.saveGate = gate()
  move()
  await settle()
  expect(server.saves, '欄を離れて保存が送られた').toBe(1)
  server.end(howOf(kind), text)
  server.saveGate.open()
  server.saveGate = null
  await settle()
}
const moveByTab = () => act(() => theButton().focus())

function expectUntouched(server: Server, seen: string) {
  expect(server.requested.filter((id) => id !== seen), '見ていない下書きへ破棄を送った').toEqual([])
  expect(server.discarded, '見ていない下書きが破棄された').toEqual([])
  expect(server.live?.subjective).toBe(other.subjective)
}

describe('REQ-320・HZ-187：下書きが替わった直後に［下書きを破棄する］を押しても、見ていない下書きを破棄しない（#1201）', () => {
  it.each(kinds)('%s。マウスで押している間に替わった：離しても、続けてもう一度押しても（2度押し）、替わった後の下書きの破棄へ進まず、替わったことの知らせが残る', async (kind) => {
    const server = await open(kind)
    const seen = idOf(server.live!)
    await replaceWhile(server, kind, pressDown)
    expect(S().value).toBe(other.subjective)
    await release(1)
    await goThrough()
    expectUntouched(server, seen)

    // 2度押しの2回目（知らせを読む間がない）
    pressDown()
    await release(2)
    await goThrough()
    expectUntouched(server, seen)
    expect(bodyText()).toMatch(otherDraftNotice)
    expect(bodyText()).not.toMatch(/下書きを破棄しました/)
  })

  it.each(kinds)('%s。Tab で移ったところで替わった（チケットの順番）：続けて Enter を押しても、替わった後の下書きの破棄へ進まず、替わったことの知らせが残る', async (kind) => {
    const server = await open(kind)
    const seen = idOf(server.live!)
    await replaceWhile(server, kind, moveByTab)
    await enter()
    await goThrough()
    expectUntouched(server, seen)
    expect(bodyText()).toMatch(otherDraftNotice)
  })

  it.each(['遅れて届く', '失敗する'] as const)('保存が断られた後の読み直しが%s間に押した：窓が開いても、替わった後の下書きの破棄へは進まない', async (how) => {
    const kind = kinds[0]
    const server = await open(kind)
    const seen = idOf(server.live!)
    server.listFails = how === '失敗する'
    server.listGate = how === '遅れて届く' ? gate() : null
    await replaceWhile(server, kind, pressDown)
    await release(1)
    server.listGate?.open()
    server.listGate = null
    await settle()
    await goThrough()
    expectUntouched(server, seen)
  })

  it('窓を開いた後に替わった：窓は開いたときの下書きを指したままで、替わった後の下書きの文を書かず、何も破棄しない', async () => {
    const server = await open(kinds[0])
    const seen = idOf(server.live!)
    await replaceWhile(server, kinds[0], () => {
      moveByTab()
      fireEvent.click(theButton(), { detail: 0 })
    })
    const text = theDialog()?.textContent ?? ''
    expect(text).toContain('最後に保存')
    expect(text).not.toContain('せきが続く')
    await goThrough()
    expectUntouched(server, seen)
  })
})

describe('REQ-320・HZ-187：替わったことの知らせで、欄に出ているのが別の下書きだと分かる（#1201）', () => {
  it.each(kinds.flatMap((kind) => (['すぐに', '応答を受け取れず読み直してから'] as const).map((when) => [kind, when] as const)))(
    '%s。それを知らずにこの画面で破棄を送り、%s結果が分かった：欄に出た別の下書きを、破棄できずに残った下書きと読み違えない',
    async (kind, when) => {
      const server = await open(kind)
      const seen = idOf(server.live!)
      server.end(howOf(kind), other)
      // 確定済みの下書きの破棄は 409 で断られ、欄は替わらない。応答が分からないときだけ、読み直して替わる
      server.discardAnswerLost = when !== 'すぐに'
      if (howOf(kind) === 'finalized') {
        const answer = globalThis.fetch
        vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => (String(input).endsWith('/discard') && server.discardAnswerLost ? Promise.resolve(problem('commit-outcome-unknown', 503)) : answer(input, init))))
      }
      pressDown()
      await release(1)
      await goThrough()
      await settle()
      expectUntouched(server, seen)
      if (S().value !== other.subjective) {
        // 欄が替わらないなら、破棄したとも、別の下書きを開いたとも言わない
        expect([kind, when]).toEqual([kinds[1], 'すぐに'])
        expect(bodyText()).not.toMatch(/下書きを破棄しました/)
        expect(bodyText()).not.toMatch(otherDraftNotice)
        return
      }
      expect(bodyText()).toMatch(howOf(kind) === 'finalized' ? /既に確定されています/ : /下書きを破棄しました/)
      expect(bodyText()).toMatch(otherDraftNotice)
    },
  )

  it('破棄の後に開く下書きがない・待つ間に書き始めたので開かなかった：別の下書きを開いたとは書かない', async () => {
    const server = await open(kinds[0])
    pressDown()
    await release(1)
    await goThrough()
    expect(bodyText()).toMatch(/下書きを破棄しました/)
    expect(bodyText()).not.toMatch(otherDraftNotice)
    cleanup()

    const second = await open(kinds[0])
    expect(server.discarded).toHaveLength(1)
    second.end('discarded', other)
    pressDown()
    await release(1)
    second.listGate = gate()
    await goThrough()
    type('待つ間に書き始めた文')
    second.listGate.open()
    await settle()
    expect(S().value).toBe('待つ間に書き始めた文')
    expect(bodyText()).toMatch(/下書きを破棄しました/)
    expect(bodyText()).not.toMatch(otherDraftNotice)
  })
})

describe('REQ-320・HZ-187：破棄の窓で、どの下書きを破棄するのかが見分けられる（#1201）', () => {
  /**
   * 窓の文だけで見分けられる：その下書きにだけある文の書き出しが出ているか、この画面で書いていたものとは別の下書きだと書いてある。種類と時刻だけでは足りない。
   * S が見ていた下書きと同じなら、S の書き出しが出ていても見分けられないので、違っている P の文だけを数える。
   */
  const told = (text: Text) => new RegExp(`${(text.subjective === seenText.subjective ? text.plan : text.subjective + text.plan).slice(0, 5)}|別の画面で|別の下書き`)

  /** 知らせを読んだ後に押し直して窓を開く（替わった直後の1回目の押下は受けない作りでもよいので、間を空けて2回まで押す）。 */
  async function openAfterReading(): Promise<HTMLElement> {
    for (let i = 0; i < 2 && theDialog() === null; i++) {
      await settle(700)
      pressDown()
      await release(1)
    }
    return screen.findByRole('dialog', { name: '下書きを破棄する' })
  }

  const fields: [string, Text][] = [
    ['S', other],
    ['P だけ', { subjective: '', plan: '次回に採血という架空の計画' }],
    ['見ていた下書きと同じ S と、違う P ', sameStart],
  ]
  it.each(kinds.flatMap((kind) => fields.map(([field, text]) => [kind, field, text] as const)))(
    '%s（同じ分に保存。%sに文がある）：知らせの後に開き直した窓で、見ていた下書きと違うものだと分かり、そのまま進めばその下書きだけを破棄できる',
    async (kind, _field, text) => {
      const server = await open(kind)
      await replaceWhile(server, kind, moveByTab, text)
      const next = idOf(server.live!)
      expect([S().value, P().value], '欄が替わった').toEqual([text.subjective, text.plan])
      const dialog = await openAfterReading()
      expect(dialog.textContent).toMatch(told(text))
      await goThrough()
      expect(server.discarded).toEqual([next])
    },
  )

  it.each(
    [kinds[0], kinds[2]].flatMap((kind) => [[kind, '違う S', other] as const, [kind, '見ていた下書きと同じ S と、違う P', sameStart] as const]),
  )('%s（%s）。それを知らずにこの画面で破棄して別の下書きが開き、続けて破棄しようとした：窓で、いま破棄したものとは違う下書きだと分かる', async (kind, _field, text) => {
    const server = await open(kind)
    server.end('discarded', text)
    pressDown()
    await release(1)
    await goThrough()
    expect([S().value, P().value], '欄が替わった').toEqual([text.subjective, text.plan])
    expect((await openAfterReading()).textContent).toMatch(told(text))
  })

  it('見ていた下書きのままなら、窓に「別の下書き」と書かず、1回押せば開いて、その下書きだけを破棄できる（マウス・キーボード）', async () => {
    for (const how of ['マウス', 'キーボード']) {
      const server = await open(kinds[0])
      const seen = idOf(server.live!)
      if (how === 'マウス') {
        pressDown()
        await release(1)
      } else {
        moveByTab()
        await enter()
      }
      expect(theDialog(), how).not.toBeNull()
      expect(theDialog()!.textContent).not.toMatch(/別の画面で|別の下書き/)
      await goThrough()
      expect(server.discarded, how).toEqual([seen])
      cleanup()
    }
  })
})

describe('REQ-320・HZ-187：操作の順番を入れ替えても、破棄されるのは、押し始めたときに欄に出ていた下書きだけ（#1201）', () => {
  const operations = ['書く', '別の画面で破棄して書き直す', '別の画面で確定して訂正を始める', '押し下げる', '離す', 'Enter で押す', '理由を入れて破棄する', 'やめる', '保存の応答を止める', '保存の応答を返す'] as const
  type Operation = (typeof operations)[number]

  /** 種の決まった乱数（mulberry32。0 以上 1 未満）。 */
  function random(seed: number): () => number {
    let a = seed
    return () => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296
    }
  }
  /** 続きの操作（離す・理由を入れて破棄する）を選びやすくする。同じものを並べた数が重み。 */
  function candidates(pressing: boolean): readonly Operation[] {
    const always: readonly Operation[] = ['別の画面で破棄して書き直す', '別の画面で確定して訂正を始める', '保存の応答を止める', '保存の応答を返す', '保存の応答を返す']
    if (pressing) return [...always, '離す', '離す', '離す']
    if (theDialog() !== null) return [...always, ...Array<Operation>(9).fill('理由を入れて破棄する'), 'やめる']
    return [...always, '書く', '書く', '書く', '書く', '押し下げる', '押し下げる', '押し下げる', '押し下げる', 'Enter で押す', 'Enter で押す']
  }
  /** 欄に出ている下書き（文の頭に、その下書きの印を入れてある）。 */
  const shown = () => /^〔(.+?)〕/.exec(screen.queryByRole<HTMLTextAreaElement>('textbox', { name: /^S（患者の訴え）/ })?.value ?? '')?.[1] ?? null

  it.each([1201, 187, 20261226])('種 %i', { timeout: 60000 }, async (seed) => {
    const server = new Server(kinds[0])
    const mark = () => {
      server.live = { ...server.live!, subjective: `〔${idOf(server.live!)}〕別の画面の文` }
    }
    const elsewhere = (how: How) => {
      server.end(how, other)
      mark()
    }
    mark()
    render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />)
    await waitFor(() => expect(shown()).toBe('r-1・第1版・試み1'))

    const next = random(seed)
    const log: string[] = []
    const done = new Map<Operation, number>()
    let pressed: { seen: string | null } | null = null
    /** 開いている窓を開いた押下が、始まったときに欄に出ていた下書き。 */
    let owner: string | null = null
    let replacedInPress = 0
    // ここで expect すると、画面が例外を「応答なし」と扱って隠すので、ためておいて操作の後に照らす
    const wrong: string[] = []
    server.onDiscarded = (id) => {
      if (id !== owner) wrong.push(`${id}（押し始めたとき：${String(owner)}）`)
      // どの破棄の後にも、別の画面が書いた次の下書きがある
      server.live = { recordId: `n-${log.length}`, versionNumber: 1, attemptNumber: 1, revision: 3, ...other }
      mark()
    }

    const run = async (op: Operation): Promise<boolean> => {
      const dialog = theDialog()
      const button = discardButton()
      const usable = dialog === null && button !== null && !button.disabled
      switch (op) {
        case '書く': {
          const from = shown()
          if (dialog !== null || pressed !== null || from === null) return false
          type(`〔${from}〕この画面で書き足した文${log.length}`)
          break
        }
        case '別の画面で破棄して書き直す':
          elsewhere('discarded')
          break
        case '別の画面で確定して訂正を始める':
          elsewhere('finalized')
          break
        case '押し下げる':
          if (!usable || pressed !== null) return false
          pressed = { seen: shown() }
          pressDown()
          break
        case '離す': {
          if (pressed === null) return false
          const { seen } = pressed
          pressed = null
          if (seen !== shown()) replacedInPress++
          await release(1)
          if (theDialog() !== null) owner = seen
          break
        }
        case 'Enter で押す':
          if (!usable || pressed !== null) return false
          owner = shown()
          moveByTab()
          await enter()
          break
        case '理由を入れて破棄する':
          if (dialog === null || within(dialog).getByRole<HTMLButtonElement>('button', { name: 'やめる' }).disabled) return false
          await goThrough()
          break
        case 'やめる': {
          const cancel = dialog === null ? null : within(dialog).getByRole<HTMLButtonElement>('button', { name: 'やめる' })
          if (cancel === null || cancel.disabled) return false
          fireEvent.click(cancel)
          break
        }
        case '保存の応答を止める':
          if (server.saveGate !== null) return false
          server.saveGate = gate()
          break
        case '保存の応答を返す':
          if (server.saveGate === null) return false
          server.saveGate.open()
          server.saveGate = null
          break
      }
      await settle(12)
      return true
    }

    for (let i = 0; i < 160; i++) {
      const from = candidates(pressed !== null)
      const op = from[Math.floor(next() * from.length)]
      if (!(await run(op))) continue
      log.push(op)
      done.set(op, (done.get(op) ?? 0) + 1)
      expect(wrong, `種 ${seed}：押し始めたときに見ていない下書きが破棄された。${log.join(' → ')}`).toEqual([])
    }
    for (const op of operations) expect(done.get(op) ?? 0, `種 ${seed}：「${op}」が一度も行われていない`).toBeGreaterThan(0)
    expect(server.discarded.length, `種 ${seed}：破棄が一度も通っていない。${log.join(' → ')}`).toBeGreaterThan(0)
    expect(replacedInPress, `種 ${seed}：押している間に替わる場面が一度もない`).toBeGreaterThan(0)
  })
})
