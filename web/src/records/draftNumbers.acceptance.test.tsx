// #1183（リスクA。HZ-104）の受入テスト：診察の記録と追記の、保存・確定の要求が「画面で見ている下書き」（版・試み・revision）を名指しし、
// 別の画面で確定・破棄・訂正が進んでいたら、書いた文を黙って捨てず・見ていない下書きに書かず・「確定しました」と出さないこと。架空の患者だけを使う。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。PR 本文）。サーバーの側は tests/Zero.Api.Tests/Records/Issue1183*.cs。
// 偽のサーバーの判定（judge）は、そこで決めた API の形の写し：番号がない → 400、確定済み → 409 draft-already-finalized、破棄済み → 409 draft-discarded、
// ない → 409 draft-not-found、revision が違う → 409 draft-revision-conflict。
// 断られた後に残す入力の置き場は決めない（4欄の中でも外でもよい。画面のどこかで読めればよい）。templateExam.test.tsx の TV-5(2) は、4欄が読み直した下書きになることを求めている。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import {
  addendum, button, correcting, dialog as addendumDialog, draftCard, field as addendumField, json, must, newDraft, openHistory, original, press as pressAddendum, problem, type,
  type Addendum, type Json, type Reply, type Server,
} from './addendumTestkit.test'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Numbers = { versionNumber: number; attemptNumber: number }
type Ended = Numbers & { how: 'finalized' | 'discarded' }
const numbersOf = (body: Json) => ({ versionNumber: body.versionNumber, attemptNumber: body.attemptNumber, expectedRevision: body.expectedRevision })

/** 本文が名指しした下書きの判定（決めた API の形）。通るなら null。 */
function judge(body: Json, live: (Numbers & { revision: number }) | null, ended: readonly Ended[]): Response | null {
  const errors = Object.fromEntries(['versionNumber', 'attemptNumber'].filter((k) => !Number.isInteger(body[k])).map((k) => [k, ['番号を入れてください']]))
  if (Object.keys(errors).length > 0) return json({ title: 'x', status: 400, errors }, 400)
  const same = (d: Numbers) => d.versionNumber === body.versionNumber && d.attemptNumber === body.attemptNumber
  const past = ended.find(same)
  if (past !== undefined) return problem(409, past.how === 'finalized' ? 'draft-already-finalized' : 'draft-discarded')
  if (live === null || !same(live)) return problem(409, 'draft-not-found')
  return live.revision === body.expectedRevision ? null : problem(409, 'draft-revision-conflict', { currentRevision: live.revision, lastDraftedAt: at })
}

// ---------- 診察の記録（受付 e-1、記録 r-1） ----------

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-12T01:03:00Z'
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail
type Live = Numbers & { revision: number; subjective: string; reason: string | null }

class Exam {
  live: Live | null
  ended: Ended[]
  /** 確定した版の S 欄（版の順）。 */
  readonly versions: string[]
  readonly saves: Json[] = []
  readonly finalizes: Json[] = []

  constructor(live: Live, versions: string[] = [], ended: Ended[] = []) {
    this.live = live
    this.versions = versions
    this.ended = ended
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => this.answer(String(input), init?.method ?? 'GET', typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {})))
  }

  /** 別のタブの操作：今の下書きを確定する・破棄する。 */
  end(how: Ended['how']) {
    const d = must(this.live, '下書き')
    this.ended = [...this.ended, { versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, how }]
    if (how === 'finalized') this.versions.push(d.subjective)
    this.live = null
  }

  private answer(url: string, method: string, body: Json): Response {
    if (url === '/api/encounters/e-1')
      return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt: '2026-12-12T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: this.versions.length > 0 ? 'examination_finished' : 'in_examination' })
    if (url === '/api/encounters/e-1/records') return json(this.records())
    if (url === '/api/records/r-1/draft' && method === 'PUT') {
      this.saves.push(body)
      const refused = judge(body, this.live, this.ended)
      if (refused !== null) return refused
      const d = must(this.live, '下書き')
      this.live = { ...d, revision: d.revision + 1, subjective: String(body.subjective), reason: d.versionNumber > 1 ? ((body.correctionReason as string | undefined) ?? null) : null }
      return json({ revision: this.live.revision, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    }
    if (url === '/api/records/r-1/finalize') {
      this.finalizes.push(body)
      const refused = judge(body, this.live, this.ended)
      if (refused !== null) return refused
      this.end('finalized')
      return json({ recordId: 'r-1', versionId: `v-${this.versions.length}`, versionNumber: this.versions.length, finalizedAt: at, encounterStatus: 'examination_finished' })
    }
    return new Response('', { status: 404 })
  }

  private records(): Json {
    const n = this.versions.length
    const rest = { objective: '', assessment: '', plan: '', clinicalAt: '2026-12-12T00:55:00Z', lastDraftedAt: at, quotations: [], rewriteOf: null }
    return {
      encounterId: 'e-1', patientId: 'p-1', otherDrafts: [],
      finalizedVersions: n === 0 ? [] : [{ recordId: 'r-1', versionId: `v-${n}`, versionNumber: n, author: doctor, finalizedAt: at, finalizedBy: doctor, subjective: this.versions[n - 1], voiding: null, addenda: [], ...rest }],
      myDrafts:
        this.live === null
          ? []
          : [{ recordId: 'r-1', versionNumber: this.live.versionNumber, attemptNumber: this.live.attemptNumber, revision: this.live.revision, subjective: this.live.subjective, clinicalAtOutsideServiceDate: false, baseVersionId: n === 0 ? null : `v-${n}`, correctionReason: this.live.reason, ...rest }],
    }
  }
}

const S = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S（患者の訴え）/ })
const settle = (ms = 30) => act(async () => { await new Promise((r) => setTimeout(r, ms)) })
const press = async (name: string) => {
  fireEvent.click(await screen.findByRole('button', { name }))
  await settle()
}
async function open(server: Exam): Promise<Exam> {
  render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />)
  await waitFor(() => expect(S().value).toBe(must(server.live, '下書き').subjective))
  await settle()
  return server
}
/** 打って欄を離れる（保存が走る）。 */
async function write(text: string) {
  fireEvent.change(S(), { target: { value: text } })
  fireEvent.blur(S())
  await settle()
}
/** 画面のどこか（欄の中・外）で読める。 */
const readable = (text: string) => document.body.textContent.includes(text) || [...document.querySelectorAll<HTMLTextAreaElement>('textarea')].some((t) => t.value.includes(text))
const saidFinalized = () => /(記録|訂正)?を?確定しました（/.test(document.body.textContent)

const v1: Live = { versionNumber: 1, attemptNumber: 1, revision: 2, subjective: 'タブAの窓に出ている文', reason: null }
const v2: Live = { versionNumber: 2, attemptNumber: 1, revision: 2, subjective: 'タブBの訂正の書きかけ', reason: 'タブBの理由' }
/** 見ている下書きの場合分け：初版、訂正、やめてから作り直した訂正。 */
const kinds: [string, () => Exam, string, string][] = [
  ['初版', () => new Exam({ ...v1 }), '内容を確かめて確定する', '確定する'],
  ['訂正の1回目', () => new Exam({ ...v2 }, ['第1版の文'], [{ versionNumber: 1, attemptNumber: 1, how: 'finalized' }]), '内容を確かめて訂正を確定する', '訂正を確定する'],
  [
    'やめて作り直した訂正（試み2）',
    () => new Exam({ ...v2, attemptNumber: 2 }, ['第1版の文'], [{ versionNumber: 1, attemptNumber: 1, how: 'finalized' }, { versionNumber: 2, attemptNumber: 1, how: 'discarded' }]),
    '内容を確かめて訂正を確定する',
    '訂正を確定する',
  ],
]

describe('REQ-320・REQ-321・HZ-104：診察の記録の保存・確定は、見ている下書きを名指しする（#1183）', () => {
  it.each(kinds)('%s：保存と確定の本文に、その下書きの版・試み・revision を入れる', async (_name, make, openWindow, finalize) => {
    const server = await open(make())
    const { versionNumber, attemptNumber } = must(server.live, '下書き')
    await write('書き足した文')
    await waitFor(() => expect(server.saves.map(numbersOf)).toEqual([{ versionNumber, attemptNumber, expectedRevision: 2 }]))
    await press(openWindow)
    await press(finalize)
    await waitFor(() => expect(server.finalizes.map(numbersOf)).toEqual([{ versionNumber, attemptNumber, expectedRevision: 3 }]))
    expect(server.versions.at(-1)).toBe('書き足した文')
  })

  it('確定の窓を開いている間に、別の画面で確定されて訂正が始まっていた（revision は同じ）：訂正を確定せず、別の画面で確定されたことを出し、「確定しました」と出さない', async () => {
    const server = await open(new Exam({ ...v1 }))
    await press('内容を確かめて確定する')
    server.end('finalized')
    server.live = { ...v2 }
    await press('確定する')
    expect(server.finalizes.map(numbersOf)).toEqual([{ versionNumber: 1, attemptNumber: 1, expectedRevision: 2 }])
    await waitFor(() => expect(document.body.textContent).toMatch(/別の画面で(先に)?確定/))
    expect(saidFinalized()).toBe(false)
    expect(server.live).toEqual(v2)
    expect(server.versions).toEqual([v1.subjective])
  })

  it.each([
    ['確定されて訂正が始まっていた', 'finalized', true, /別の画面で(先に)?確定/],
    ['確定されていた（訂正はない）', 'finalized', false, /別の画面で(先に)?確定/],
    ['訂正が破棄されて、もう一度訂正が始まっていた', 'discarded', true, /別の画面で(先に)?破棄/],
  ] as const)('保存する前に別の画面で%s：書いた文は画面で読めるまま残り、別の画面のことを文で知らせ、見ていない下書きには書かない', async (_name, how, again, notice) => {
    const discarded = how === 'discarded'
    const server = await open(discarded ? new Exam({ ...v2 }, ['第1版の文'], [{ versionNumber: 1, attemptNumber: 1, how: 'finalized' }]) : new Exam({ ...v1 }))
    server.end(how)
    const next: Live | null = again ? { ...v2, attemptNumber: discarded ? 2 : 1, subjective: '別の画面の新しい書きかけ' } : null
    server.live = next === null ? null : { ...next }
    const versions = [...server.versions]
    await write('タブAで書き足した、まだどこにも残っていない文')
    await waitFor(() => expect(document.body.textContent).toMatch(notice))
    await settle(3400) // 自動の保存（3秒）が、残した文を別の下書きに送らない
    expect(readable('タブAで書き足した、まだどこにも残っていない文'), '書いた文が画面から消えた').toBe(true)
    expect(server.live).toEqual(next)
    expect(server.versions).toEqual(versions)
    expect(server.saves.every((b) => b.versionNumber === (discarded ? 2 : 1) && b.attemptNumber === 1), '見ていない下書きへ送った').toBe(true)
    expect(saidFinalized()).toBe(false)
  })

  it('衝突（409 draft-revision-conflict）の読み直しで、下書きが別の版に替わっていた：その下書きに、この画面の入力を上書きさせない', async () => {
    // 別の画面が「保存 → 確定 → 訂正」と続けた。断りの後、読み直しの前に版が替わった場合
    const server = await open(new Exam({ ...v1 }))
    must(server.live, '下書き').revision = 3
    const answer = globalThis.fetch
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const r = await answer(input, init)
      if (init?.method === 'PUT' && server.live?.versionNumber === 1) {
        server.end('finalized')
        server.live = { ...v2 }
      }
      return r
    }))
    await write('タブAで書き足した文')
    await waitFor(() => expect(server.saves).toHaveLength(1))
    await settle(200)
    expect(readable('タブAで書き足した文'), '書いた文が画面から消えた').toBe(true)
    const mine = screen.queryByRole('button', { name: /この画面の入力/ })
    if (mine !== null) {
      fireEvent.click(mine)
      await settle(3400)
    }
    expect(server.live).toEqual(v2)
    expect(server.saves.every((b) => b.versionNumber === 1), '見ていない訂正の下書きへ送った').toBe(true)
  })
})

// ---------- 追記（同じ確定の口を通る） ----------

describe('REQ-324・HZ-104：追記の保存・確定は、見ている下書きを名指しする（#1183）', () => {
  const world = (a: Addendum) => ({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda: [a] })] })
  const card = () => must(draftCard('a-1'), '追記の下書き')
  /** 部品の偽のサーバーの前に、決めた API の形の判定を置く。 */
  const judged = (server: Server, ended: Ended[]) => (c: { url: string; body: Json }): Reply =>
    /\/(draft|finalize)$/.test(c.url) ? (judge(c.body, must(server.find('a-1'), 'a-1').a.draft, ended) ?? undefined) : undefined

  it.each([
    ['第1版', () => newDraft('a-1', { subjective: '追記の文' }), '確定へ進む', '追記を確定する', '確定する'],
    ['やめて作り直した訂正（試み2）', () => correcting(addendum('a-1', { subjective: '追記の文' }), { attemptNumber: 2, reason: '架空の理由' }), '内容を確かめて訂正を確定する', '追記の訂正を確定する', '訂正を確定する'],
  ] as const)('%s：保存と確定の本文に、その下書きの版・試み・revision を入れる', async (_name, make, openWindow, title, finalize) => {
    const { server } = await openHistory(world(make()))
    server.intercept = judged(server, [])
    const { versionNumber, attemptNumber } = must(must(server.find('a-1'), 'a-1').a.draft, '下書き')
    type(addendumField('a-1', 'S'), '書き足した文')
    await pressAddendum(button(card(), '下書きを保存する'))
    expect(server.posts(/\/draft$/).map((c) => numbersOf(c.body))).toEqual([{ versionNumber, attemptNumber, expectedRevision: 1 }])
    await pressAddendum(button(card(), openWindow))
    await pressAddendum(within(await addendumDialog(title)).getByRole<HTMLButtonElement>('button', { name: finalize }))
    expect(server.posts(/\/finalize$/).map((c) => numbersOf(c.body))).toEqual([{ versionNumber, attemptNumber, expectedRevision: 2 }])
    expect(must(server.find('a-1'), 'a-1').a.versions.at(-1)?.soap.subjective).toBe('書き足した文')
  })

  it('確定の窓を開いている間に、別の画面で確定されて訂正が始まっていた（revision は同じ）：訂正を確定せず、別の画面で確定されたことを出し、「確定しました」と出さない', async () => {
    const { server } = await openHistory(world(newDraft('a-1', { subjective: '追記の文' })))
    server.intercept = judged(server, [{ versionNumber: 1, attemptNumber: 1, how: 'finalized' }])
    await pressAddendum(button(card(), '確定へ進む'))
    Object.assign(must(server.find('a-1'), 'a-1').a, correcting(addendum('a-1', { subjective: '追記の文' }), { reason: 'タブBの理由' }))
    await pressAddendum(within(await addendumDialog('追記を確定する')).getByRole<HTMLButtonElement>('button', { name: '確定する' }))
    expect(server.posts(/\/finalize$/).map((c) => numbersOf(c.body))).toEqual([{ versionNumber: 1, attemptNumber: 1, expectedRevision: 1 }])
    expect(document.body.textContent).toMatch(/別の画面で(先に)?確定/)
    expect(document.body.textContent).not.toMatch(/への追記を(確定|訂正)しました/)
    const { a } = must(server.find('a-1'), 'a-1')
    expect([a.versions.length, a.draft?.versionNumber, a.draft?.reason]).toEqual([1, 2, 'タブBの理由'])
  })

  it('保存する前に別の画面で確定されて訂正が始まっていた（revision は同じ）：入力は残り、別の画面で確定されたことを出し、訂正の書きかけには書かない', async () => {
    const { server } = await openHistory(world(newDraft('a-1', { subjective: '追記の文' })))
    server.intercept = judged(server, [{ versionNumber: 1, attemptNumber: 1, how: 'finalized' }])
    const other = correcting(addendum('a-1', { subjective: '追記の文' }), { reason: 'タブBの理由' })
    must(other.draft, '下書き').soap.subjective = 'タブBの訂正の書きかけ'
    Object.assign(must(server.find('a-1'), 'a-1').a, other)
    type(addendumField('a-1', 'S'), 'タブAで書き足した文')
    await pressAddendum(button(card(), '下書きを保存する'))
    expect(document.body.textContent).toMatch(/別の画面で(先に)?確定/)
    expect(readable('タブAで書き足した文')).toBe(true)
    const draft = must(must(server.find('a-1'), 'a-1').a.draft, '下書き')
    expect([draft.soap.subjective, draft.reason, draft.revision]).toEqual(['タブBの訂正の書きかけ', 'タブBの理由', 1])
  })
})
