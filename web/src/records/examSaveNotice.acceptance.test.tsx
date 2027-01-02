// #1361（リスクA）の受入テスト（実装前。テスト担当）：診察の記録の保存が失敗した後、保存できたら前の失敗の知らせが消える（UI-4-7）。保存できていない内容があるうちは消えない。
// 直す前の動き：保存が成功して下の帯に「保存しました」と出ても、記録の面の赤い「保存できませんでした。…」が残る。
// 「失敗の知らせ」は、記録の面の知らせ（role="alert"）と、確定の帯の状態の文の両方を見る。消し方・フォーカスの移し先の作りは決めない（結果だけを見る）。
// 本物のブラウザのフォーカスと欄の高さ、業務画面を通した患者の切り替えは、通し試験 web/e2e/exam-save-notice.e2e.ts が受け持つ。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { choices, resumeName, sides } from './draftMergeKit.test'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  vi.useRealTimers()
  cleanup()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー（visit-flow.md 7節・record-corrections.md 7節の形。下書きの番号と中身を覚える） ----

type Json = Record<string, unknown>
const names = ['subjective', 'objective', 'assessment', 'plan'] as const
type Name = (typeof names)[number]
type Soap = Record<Name, string>
type Draft = { recordId: string; versionNumber: number; revision: number; soap: Soap; reason: string }
type Encounter = 'e-1' | 'e-2'
type Kind = '下書き' | '訂正の下書き' | '下書きなし'

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const acceptedAt = '2026-12-12T00:55:00Z'
const at = '2026-12-12T01:12:00Z'
const savedText = '保存しました（10:12）'
const patientIdOf: Record<Encounter, string> = { 'e-1': 'p-1', 'e-2': 'p-2' }
const patients: Record<Encounter, PatientDetail> = {
  'e-1': { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail,
  'e-2': { patientId: 'p-2', patientNumber: '12357', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', age: 51, sex: 'female' } as unknown as PatientDetail,
}
const blank: Soap = { subjective: '', objective: '', assessment: '', plan: '' }
const before: Soap = { ...blank, subjective: '前の訴え', objective: '前の所見' }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const fail500 = () => problem(500, 'internal-error')
const noResponse = (): Response => {
  throw new TypeError('network')
}

/** 1つの保存の要求への答え方。届いた順に1つずつ使う（なければ、すぐに保存する）。 */
type Plan = { readonly fail?: () => Response; readonly wait?: Promise<void> }

function serve(kind: Kind) {
  const drafts: Record<Encounter, Draft | null> = {
    'e-1': kind === '下書きなし' ? null : { recordId: 'r-1', versionNumber: kind === '下書き' ? 1 : 2, revision: 3, soap: before, reason: kind === '下書き' ? '' : '前の理由' },
    'e-2': { recordId: 'r-2', versionNumber: 1, revision: 1, soap: { ...blank, subjective: '次の患者の訴え' }, reason: '' },
  }
  const plans: Plan[] = []
  const puts: { readonly recordId: string; readonly soap: Soap; readonly clinicalAt: string }[] = []
  /** 記録の作成・破棄・確定の、次の答えの差し替え。 */
  const refuse: { create?: () => Response; discard?: () => Response; finalize?: () => Response } = {}
  const discarded = new Set<string>()
  /** 保存の要求に答えるときに呼ぶ（乱数の試験が使う）。 */
  const watch: { answered: (saved: Soap | null) => void } = { answered: () => undefined }
  const take = (what: keyof typeof refuse): Response | null => {
    const answer = refuse[what]
    delete refuse[what]
    return answer?.() ?? null
  }
  const versionOne = { recordId: 'r-1', versionId: 'v-1', versionNumber: 1, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at, ...before, voiding: null, rewriteOf: null, quotations: [], addenda: [] }
  const answer = async (url: string, method: string, body: Json): Promise<Response> => {
    const one = /^\/api\/encounters\/(e-[12])(\/records)?$/.exec(url)
    if (one !== null) {
      const encounterId = one[1] as Encounter
      const d = drafts[encounterId]
      if (one[2] === undefined)
        return reply({ encounterId, patientId: patientIdOf[encounterId], serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      if (method === 'POST') {
        const refused = take('create')
        if (refused !== null) return refused
        drafts[encounterId] = { recordId: `r-new-${encounterId}`, versionNumber: 1, revision: 1, soap: blank, reason: '' }
        return reply({ recordId: `r-new-${encounterId}`, revision: 1 }, 201)
      }
      return reply({
        encounterId,
        patientId: patientIdOf[encounterId],
        otherDrafts: [],
        finalizedVersions: kind === '訂正の下書き' && encounterId === 'e-1' ? [versionOne] : [],
        myDrafts: d === null ? [] : [{ recordId: d.recordId, versionNumber: d.versionNumber, attemptNumber: 1, revision: d.revision, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...d.soap, quotations: [], baseVersionId: d.versionNumber > 1 ? 'v-1' : null, correctionReason: d.versionNumber > 1 ? d.reason : null, rewriteOf: null }],
      })
    }
    const write = /^\/api\/records\/([^/]+)\/(draft|discard|finalize)$/.exec(url)
    if (write === null) return new Response('', { status: 404 })
    const [, recordId, what] = write
    const encounterId = body.encounterId as Encounter
    const find = () => {
      const d = drafts[encounterId]
      return d !== null && d.recordId === recordId ? d : null
    }
    if (what === 'draft') {
      const plan = plans.shift()
      const soap: Soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
      puts.push({ recordId, soap, clinicalAt: String(body.clinicalAt) })
      await plan?.wait
      if (plan?.fail !== undefined) {
        watch.answered(null)
        return plan.fail()
      }
      const d = find()
      if (d === null) return problem(409, discarded.has(recordId) ? 'draft-discarded' : 'draft-not-found')
      if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision })
      d.revision++
      d.soap = soap
      if (d.versionNumber > 1) d.reason = String(body.correctionReason)
      watch.answered(soap)
      return reply({ revision: d.revision, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    }
    const refused = take(what as 'discard' | 'finalize')
    if (refused !== null) return refused
    if (what === 'finalize' || find() === null) return new Response('', { status: 404 }) // この試験では確定まで進まない
    discarded.add(recordId)
    drafts[encounterId] = null
    return reply({ recordId, versionNumber: body.versionNumber, discardedAt: at })
  }
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => answer(String(input), init?.method ?? 'GET', typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {})))
  /** 次の保存を止める（fail があれば、放したときに失敗を返す）。返した関数で放す。 */
  const hold = (fail?: () => Response) => {
    let open: () => void = () => undefined
    plans.push({ fail, wait: new Promise<void>((resolve) => (open = resolve)) })
    return async () => {
      open()
      await settle()
    }
  }
  const failNext = (fail: () => Response = fail500) => void plans.push({ fail })
  return { drafts, puts, plans, refuse, discarded, watch, hold, failNext }
}

// ---- 画面の操作 ----

const settle = () =>
  act(async () => {
    if (vi.isFakeTimers()) await vi.advanceTimersByTimeAsync(5)
    else for (let i = 0; i < 4; i++) await new Promise((r) => setTimeout(r, 0))
  })
/** 自動の保存（最後の入力から3秒）が始まるまで進める。先に vi.useFakeTimers() を呼んでおく。 */
const waitAutosave = async () => {
  await act(async () => void (await vi.advanceTimersByTimeAsync(3100)))
  await settle()
}
let flush: (() => Promise<unknown>) | null = null
const screenOf = (encounterId: Encounter) => (
  // 業務画面（Workspace.tsx）は、受付と「患者を開いた回」ごとに診察画面を作り直す
  <ExamScreen key={encounterId} encounterId={encounterId} patient={patients[encounterId]} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={(f) => (flush = f)} />
)
async function open() {
  const view = render(screenOf('e-1'))
  await waitFor(() => expect(document.getElementById('soap-objective')).not.toBeNull())
  await settle()
  return view
}
function field(name: Name): HTMLTextAreaElement {
  const el = document.getElementById(`soap-${name}`)
  if (!(el instanceof HTMLTextAreaElement)) throw new Error(`${name} の欄がない`)
  return el
}
const four = (): Soap => ({ subjective: field('subjective').value, objective: field('objective').value, assessment: field('assessment').value, plan: field('plan').value })
/** 欄にフォーカスを置いて打つ。前の欄を離れると、本物と同じく自動の保存が始まりうる。 */
function type(name: Name, value: string) {
  const el = field(name)
  if (el.readOnly) throw new Error(`${name} の欄に書けない`)
  act(() => el.focus())
  fireEvent.change(el, { target: { value } })
}
const saveButton = () => screen.getByRole<HTMLButtonElement>('button', { name: '下書きを保存する' })
/** ［下書きを保存する］の求めを1つだけ出す（フォーカスは動かさない。欄からボタンへ移ると、欄を離れたときの保存も始まり、求めが2つになる）。 */
async function pressSave() {
  fireEvent.click(saveButton())
  await settle()
}
/** キーボードの職員が、欄からボタンへ移る（欄を離れたときの保存が始まる）。押せなくなっていれば、本物のブラウザと同じくフォーカスを外す（jsdom は外さない）。 */
async function tabToSave() {
  act(() => saveButton().focus())
  await settle()
  await dropDisabledFocus()
}
/** フォーカスのあるボタンを押す。 */
async function pressFocusedSave() {
  expect(document.activeElement).toBe(saveButton())
  await pressSave()
  await dropDisabledFocus()
}
async function dropDisabledFocus() {
  const now = document.activeElement
  if (now instanceof HTMLButtonElement && now.disabled) act(() => now.blur())
  await settle()
}
const pageText = () => document.body.textContent ?? ''
/** 記録の面の、保存の失敗の知らせ（403 だけは「この操作の権限がありません。…」と出る）。 */
const failureNotices = () => screen.queryAllByRole('alert').filter((n) => saveFailed.test(n.textContent ?? '') || (n.textContent ?? '').includes('この操作の権限がありません'))
/** 保存の失敗の文。5xx は、#1508 で「保存できたか確かめられませんでした。…」に変わる（「消えた」ことは、どちらの文でも照らす）。 */
const saveFailed = /保存できませんでした|保存できたか確かめられませんでした|保存できたか不明/
function expectFailed() {
  expect(failureNotices(), '保存の失敗の知らせ').toHaveLength(1)
  expect(pageText()).not.toContain('保存しました')
}
/** 保存できた：「保存しました」と出て、失敗の文は画面のどこ（知らせ・確定の帯）にもない。 */
function expectSaved() {
  expect(pageText()).toContain(savedText)
  expect(pageText()).not.toMatch(saveFailed)
  expect(failureNotices()).toHaveLength(0)
}
const notBody = () => expect(document.activeElement === null || document.activeElement === document.body, 'フォーカスが body に落ちた').toBe(false)

/** 診療の日時を、日付の欄と時刻の欄に入れる（'2026-12-12T09:50' の形で渡す）。 */
function typeClinical(value: string) {
  const [day = '', time = ''] = value.split('T')
  fireEvent.change(screen.getByLabelText('診療の日'), { target: { value: day } })
  fireEvent.change(screen.getByLabelText('時刻'), { target: { value: time } })
}

describe('#1361 受入条件1（UI-4-7）：保存が失敗した後、同じ記録の保存が成功したら、前の失敗の知らせが消える', () => {
  const ways: Record<string, () => Promise<void>> = {
    '［下書きを保存する］': pressSave,
    '最後の入力から3秒の自動の保存': waitAutosave,
    '欄を離れたときの自動の保存': async () => {
      act(() => field('plan').focus())
      await settle()
    },
    '画面を離れる前の保存（移らずに残ったとき）': async () => {
      await act(async () => void (await flush!()))
      await settle()
    },
  }
  it.each(Object.keys(ways).flatMap((failedBy) => Object.keys(ways).map((savedBy) => [failedBy, savedBy] as const)))('%s が失敗 → %s が成功', async (failedBy, savedBy) => {
    const server = serve('下書き')
    await open()
    vi.useFakeTimers()
    server.failNext()
    type('objective', '架空の所見')
    await ways[failedBy]()
    expectFailed()
    type('objective', '架空の所見と続き')
    await ways[savedBy]()
    expect(server.drafts['e-1']?.soap.objective).toBe('架空の所見と続き')
    expectSaved()
  })

  it.each([
    ['500', fail500],
    ['応答がない', noResponse],
    ['403（権限がない）', () => problem(403, 'forbidden')],
    ['400（入力が不正）', () => problem(400, 'validation')],
  ])('失敗の種類（%s）によらず、書き直さずに押し直した保存が成功したら消える', async (_, fail) => {
    const server = serve('下書き')
    await open()
    server.failNext(fail)
    type('objective', '架空の所見')
    await pressSave()
    expectFailed()
    await pressSave()
    expect(server.puts).toHaveLength(2)
    expectSaved()
  })

  it('1回の操作で失敗と成功が続いた（欄から直接［下書きを保存する］を押し、欄を離れたときの保存が失敗して、押した分の保存が成功した）ときも、失敗の知らせを残さない', async () => {
    const server = serve('下書き')
    await open()
    const release = server.hold(fail500)
    type('objective', '架空の所見')
    act(() => saveButton().focus())
    fireEvent.click(saveButton())
    await release()
    expect(server.puts.map((p) => p.soap.objective)).toEqual(['架空の所見', '架空の所見'])
    expect(server.drafts['e-1']?.soap.objective).toBe('架空の所見')
    expectSaved()
  })

  it('最初の保存で記録を作れなかった失敗（下書きがまだない受付）も、次の保存が成功したら消える', async () => {
    const server = serve('下書きなし')
    await open()
    server.refuse.create = fail500
    type('subjective', '架空の訴え')
    await pressSave()
    expectFailed()
    await pressSave()
    expect(server.drafts['e-1']?.soap.subjective).toBe('架空の訴え')
    expectSaved()
  })

  it('訂正の下書きでも、続けて2回失敗しても、保存が成功したら消える。その後に打っても、前の失敗の知らせは戻らない', async () => {
    const server = serve('訂正の下書き')
    await open()
    type('objective', '直した所見')
    server.failNext()
    await pressSave()
    server.failNext(noResponse)
    await pressSave()
    expectFailed()
    await pressSave()
    expect(server.drafts['e-1']).toMatchObject({ versionNumber: 2, reason: '前の理由', soap: { objective: '直した所見' } })
    expectSaved()
    type('objective', '直した所見の続き')
    expect(pageText()).not.toMatch(saveFailed)
    expect(pageText()).toContain('保存していない変更があります')
  })
})

describe('#1361 受入条件2：まだ保存できていない内容があるのに、失敗の知らせを消さない', () => {
  it('先の保存の応答が遅れている間に続きを書き、後の保存が失敗した：先の保存の成功で、後の失敗の知らせを消さない', async () => {
    const server = serve('下書き')
    await open()
    const release = server.hold()
    server.failNext()
    type('objective', '先の文')
    await pressSave()
    type('objective', '先の文と続き')
    await pressSave()
    await release()
    expect(server.puts.map((p) => p.soap.objective)).toEqual(['先の文', '先の文と続き'])
    expect(server.drafts['e-1']?.soap.objective).toBe('先の文')
    expectFailed()
    expect(four().objective).toBe('先の文と続き')
    await pressSave()
    expect(server.drafts['e-1']?.soap.objective).toBe('先の文と続き')
    expectSaved()
  })

  it('失敗の後の保存を待つ間に続きを書いた：その保存が成功しても、続きが残るうちは知らせを消さない。続きも保存できたら消える', async () => {
    const server = serve('下書き')
    await open()
    vi.useFakeTimers()
    server.failNext()
    type('objective', '架空の所見')
    await pressSave()
    expectFailed()
    const release = server.hold()
    await pressSave()
    type('objective', '架空の所見と続き')
    await release()
    expect(server.drafts['e-1']?.soap.objective).toBe('架空の所見')
    expectFailed()
    expect(four().objective).toBe('架空の所見と続き')
    await waitAutosave()
    expect(server.drafts['e-1']?.soap.objective).toBe('架空の所見と続き')
    expectSaved()
  })

  it.each(['訂正の理由', '診療の日時'])('待つ間に書いた続きが4欄でなく%sでも同じ：続きが残るうちは消さず、保存できたら消える', async (what) => {
    const server = serve('訂正の下書き')
    await open()
    vi.useFakeTimers()
    server.failNext()
    type('objective', '直した所見')
    await pressSave()
    if (what === '診療の日時') fireEvent.click(screen.getByRole('button', { name: '直す' }))
    const release = server.hold()
    await pressSave()
    if (what === '訂正の理由') fireEvent.change(document.getElementById('correction-reason')!, { target: { value: '直した理由' } })
    else typeClinical('2026-12-12T09:50')
    await release()
    expect(server.drafts['e-1']).toMatchObject({ soap: { objective: '直した所見' }, reason: '前の理由' })
    expectFailed()
    await waitAutosave()
    expect(server.puts).toHaveLength(3)
    if (what === '訂正の理由') expect(server.drafts['e-1']?.reason).toBe('直した理由')
    else expect(new Date(server.puts[2].clinicalAt).toISOString()).toBe('2026-12-12T00:50:00.000Z')
    expectSaved()
  })

  it('失敗の後、診療の日時が不正で保存を送らなかった：前の失敗の知らせを消さない。日時を直して保存できたら、両方が消える', async () => {
    const server = serve('下書き')
    await open()
    server.failNext()
    type('objective', '架空の所見')
    await pressSave()
    fireEvent.click(screen.getByRole('button', { name: '直す' }))
    typeClinical('2099-01-01T09:00')
    await pressSave()
    expect(server.puts).toHaveLength(1)
    expect(pageText()).toContain('今より後の日時は入れられません')
    expectFailed()
    typeClinical('2026-12-12T09:50')
    await pressSave()
    expect(server.drafts['e-1']?.soap.objective).toBe('架空の所見')
    expect(pageText()).not.toContain('今より後の日時は入れられません')
    expectSaved()
  })

  it('失敗の後の保存が、別の画面での保存と衝突した（409）：「保存しました」と出さず入力を残す。この画面の文を選んで保存できたら、失敗の知らせは消える', async () => {
    const server = serve('下書き')
    await open()
    server.failNext()
    type('objective', 'この画面の所見')
    await pressSave()
    server.drafts['e-1'] = { ...server.drafts['e-1']!, revision: 9, soap: { ...before, objective: '別の画面の所見' } }
    await pressSave()
    await screen.findByRole('button', { name: resumeName })
    expect(choices()).toEqual(['O（診察・検査で分かったこと）'])
    expect(pageText()).not.toContain('保存しました')
    fireEvent.click(sides(choices()[0]!).mine)
    fireEvent.click(screen.getByRole('button', { name: resumeName }))
    await settle()
    expect(four().objective).toBe('この画面の所見')
    await pressSave()
    expect(server.drafts['e-1'].soap.objective).toBe('この画面の所見')
    expectSaved()
  })

  it('ほかの操作の知らせは消さない：保存の失敗の後に破棄を断られ、その後に保存が成功しても、「破棄できませんでした」は残る', async () => {
    const server = serve('下書き')
    await open()
    server.failNext()
    type('objective', '架空の所見')
    await pressSave()
    server.refuse.discard = () => problem(409, 'not-record-author')
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    await settle()
    expect(pageText()).toContain('破棄できませんでした。')
    await pressSave()
    expect(server.drafts['e-1']?.soap.objective).toBe('架空の所見')
    expect(pageText()).toContain('破棄できませんでした。')
    expectSaved()
  })

  it('ほかの操作の知らせは消さない：処方の下書きで確定を断られた後、続きの保存が成功しても、確定していない理由は残る', async () => {
    const server = serve('下書き')
    await open()
    const reason = '処方の下書きが 1 件あります。処方を確定するか破棄してから、記録を確定してください。'
    server.refuse.finalize = () => problem(409, 'open-prescription-drafts', { count: 1, kinds: ['prescription'] })
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    fireEvent.click(within(await screen.findByRole('dialog', { name: '記録を確定する' })).getByRole('button', { name: '確定する' }))
    await settle()
    expect(pageText()).toContain(reason)
    type('plan', '架空の計画')
    await pressSave()
    expect(pageText()).toContain(reason)
    expectSaved()
  })
})

describe('#1361 受入条件3：別の患者・別の記録の、保存の失敗の知らせが残らない・混ざらない', () => {
  const toNext = async (view: Awaited<ReturnType<typeof open>>) => {
    view.rerender(screenOf('e-2'))
    await waitFor(() => expect(field('subjective').value).toBe('次の患者の訴え'))
    await settle()
  }

  it('失敗の知らせが出たまま別の患者の受付へ移ると、前の患者の知らせは出ない', async () => {
    const server = serve('下書き')
    const view = await open()
    server.failNext()
    type('objective', '前の患者の所見')
    await pressSave()
    expectFailed()
    await toNext(view)
    expect(pageText()).not.toMatch(saveFailed)
  })

  it('保存の応答を待つ間に別の患者へ移った：前の患者の失敗は、移った先に出ない', async () => {
    const server = serve('下書き')
    const view = await open()
    const release = server.hold(fail500)
    type('objective', '前の患者の所見')
    await pressSave()
    await toNext(view)
    await release()
    expect(pageText()).not.toMatch(saveFailed)
    expect(four()).toEqual({ ...blank, subjective: '次の患者の訴え' })
  })

  it('前の患者の保存の成功が後から届いても、移った先の患者の失敗の知らせを消さない。書き込みの患者も混ざらない', async () => {
    const server = serve('下書き')
    const view = await open()
    const release = server.hold()
    type('objective', '前の患者の所見')
    await pressSave()
    await toNext(view)
    server.failNext()
    type('objective', '次の患者の所見')
    await pressSave()
    expectFailed()
    await release()
    expect(server.drafts['e-1']?.soap.objective).toBe('前の患者の所見')
    expectFailed()
    await pressSave()
    expectSaved()
    expect(server.puts.map((p) => [p.recordId, p.soap.objective])).toEqual([['r-1', '前の患者の所見'], ['r-2', '次の患者の所見'], ['r-2', '次の患者の所見']])
  })

  it('失敗した下書きを破棄した後の、次の記録に、前の記録の失敗の知らせが残らない', async () => {
    const server = serve('下書き')
    await open()
    server.failNext()
    type('objective', '捨てる所見')
    await pressSave()
    expectFailed()
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    await settle()
    expect([...server.discarded]).toEqual(['r-1'])
    expect(pageText()).not.toMatch(saveFailed)
    type('subjective', '次の記録の訴え')
    await pressSave()
    expect(server.drafts['e-1']).toMatchObject({ recordId: 'r-new-e-1', soap: { ...blank, subjective: '次の記録の訴え' } })
    expectSaved()
  })

  it('失敗した下書きが別の画面で破棄され、別の記録に替わった：前の記録の失敗の文は残らない。替わった理由と保存できなかった入力は、替わった先の保存が成功しても消えない', async () => {
    const server = serve('下書き')
    await open()
    server.failNext()
    type('objective', '前の記録に書いた所見')
    await pressSave()
    expectFailed()
    server.discarded.add('r-1')
    server.drafts['e-1'] = { recordId: 'r-9', versionNumber: 1, revision: 1, soap: { ...blank, subjective: '別の画面で書いた訴え' }, reason: '' }
    await pressSave()
    await waitFor(() => expect(field('subjective').value).toBe('別の画面で書いた訴え'))
    const why = 'この下書きは破棄されています（別の画面で破棄した可能性があります）。'
    expect(pageText()).toContain(why)
    expect(pageText()).not.toMatch(saveFailed)
    type('plan', '替わった先の計画')
    await pressSave()
    expect(server.drafts['e-1'].soap).toEqual({ ...blank, subjective: '別の画面で書いた訴え', plan: '替わった先の計画' })
    expectSaved()
    expect(pageText()).toContain(why)
    expect(pageText()).toContain('前の記録に書いた所見')
  })
})

describe('#1361 受入条件4（UI-7-6・UI-7-9）：保存の後にフォーカスが body に落ちない', () => {
  it.each(['ボタンを押した保存', 'ボタンへ移ったときの、欄を離れた保存'])('［下書きを保存する］にフォーカスがあるときに保存できた（%s）後は、押したボタンか、保存の完了の表示にフォーカスがある', async (how) => {
    const server = serve('下書き')
    await open()
    type('objective', '架空の所見')
    if (how === 'ボタンを押した保存') server.failNext()
    await tabToSave()
    if (how === 'ボタンを押した保存') await pressFocusedSave()
    expectSaved()
    notBody()
    const now = document.activeElement
    expect(now === saveButton() || now?.textContent?.includes(savedText), `フォーカスの行き先：${now?.outerHTML.slice(0, 80)}`).toBe(true)
  })

  it.each(['500', '応答がない'])('失敗（%s）の後も、押し直して成功し、知らせが消えた後も、body に落ちない', async (what) => {
    const server = serve('下書き')
    await open()
    server.failNext(what === '500' ? fail500 : noResponse)
    type('objective', '架空の所見')
    await tabToSave()
    server.failNext(what === '500' ? fail500 : noResponse)
    await pressFocusedSave()
    expectFailed()
    notBody()
    act(() => saveButton().focus()) // 失敗の知らせへ移す作り（UI-7-9 の(4)）でも、もう一度押せる
    await pressFocusedSave()
    expectSaved()
    notBody()
  })

  it('失敗の知らせにフォーカスがあるときに（文を選ぶために押したなど）、自動の保存が成功して知らせが消えても、body に落ちない', async () => {
    const server = serve('下書き')
    await open()
    vi.useFakeTimers()
    server.failNext()
    type('objective', '架空の所見')
    await pressSave()
    type('objective', '架空の所見と続き')
    const release = server.hold()
    const target = failureNotices()[0].closest<HTMLElement>('[tabindex]')
    // 知らせがフォーカスを受けない作りなら、知らせが消えることでは落ちない。今は受ける（tabIndex=-1）
    expect(target).not.toBeNull()
    act(() => target!.focus())
    await settle()
    await release()
    await waitAutosave()
    expectSaved()
    notBody()
  })

  it.each(['成功', '失敗'])('保存を待つ間に別の欄へ移って書いているとき、応答（%s）でフォーカスと入力を奪わない', async (what) => {
    const server = serve('下書き')
    await open()
    server.failNext()
    type('objective', '架空の所見')
    await pressSave()
    const release = server.hold(what === '成功' ? undefined : fail500)
    await pressSave()
    type('plan', '書いている計画')
    await release()
    expect(document.activeElement).toBe(field('plan'))
    expect(four()).toMatchObject({ objective: '架空の所見', plan: '書いている計画' })
  })

  it('3秒の自動の保存が失敗しても成功しても、書いている欄にフォーカスが残る', async () => {
    const server = serve('下書き')
    await open()
    vi.useFakeTimers()
    server.failNext()
    type('assessment', '架空の評価')
    await waitAutosave()
    expectFailed()
    expect(document.activeElement).toBe(field('assessment'))
    type('assessment', '架空の評価の続き')
    await waitAutosave()
    expectSaved()
    expect(document.activeElement).toBe(field('assessment'))
  })
})

describe('#1361 操作の順番を変えても成り立つこと（design-and-verification.md 3.5）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  const same = (a: Soap, b: Soap) => names.every((n) => a[n] === b[n])

  it.each([
    ['下書き', 1361],
    ['下書き', 13610],
    ['訂正の下書き', 13611],
  ] as const)('%s（種 %i）：打つ・保存・欄を離れる・3秒待つ・応答の遅れと失敗を並べても、失敗の知らせは「失敗してから、画面の文がすべて保存できるまで」だけ出ている', async (kind, seed) => {
    const next = random(seed)
    const seen = { 失敗: 0, 消えた: 0, 続きが残る成功: 0 }
    for (let round = 0; round < 8; round++) {
      vi.useRealTimers()
      const server = serve(kind)
      await open()
      vi.useFakeTimers()
      const steps: string[] = []
      const releases: (() => Promise<void>)[] = []
      let failed = false
      let count = 0
      server.watch.answered = (saved) => {
        if (saved === null) {
          failed = true
          seen.失敗++
        } else if (same(saved, four())) {
          if (failed) seen.消えた++
          failed = false
        } else if (failed) seen.続きが残る成功++
      }
      const check = () => {
        if (pageText().includes('保存しています…')) return
        const where = `種 ${seed}、${round + 1}回目、操作：${steps.join(' → ')}`
        const allSaved = same(four(), server.drafts['e-1']!.soap)
        expect(failureNotices().length, where).toBe(failed ? 1 : 0)
        if (failed || !allSaved) expect(pageText(), where).not.toContain('保存しました')
        if (!failed) expect(pageText(), where).not.toMatch(saveFailed)
      }
      for (let step = 0; step < 30; step++) {
        const dice = next()
        if (dice < 0.35) {
          const name = names[Math.floor(next() * names.length)]
          steps.push(`打つ(${name})`)
          type(name, `架空の文${++count}`)
        } else if (dice < 0.55) {
          steps.push('下書きを保存する')
          fireEvent.click(saveButton())
        } else if (dice < 0.62) {
          steps.push('欄を離れる')
          act(() => (document.activeElement as HTMLElement).blur())
        } else if (dice < 0.72) {
          steps.push('3秒待つ')
          await waitAutosave()
        } else if (dice < 0.82) {
          steps.push('次の保存を失敗させる')
          server.failNext(next() < 0.5 ? fail500 : noResponse)
        } else if (dice < 0.9) {
          const fails = next() < 0.4
          steps.push(`次の保存を遅らせる${fails ? '（失敗）' : ''}`)
          releases.push(server.hold(fails ? fail500 : undefined))
        } else {
          steps.push('応答を放す')
          await releases.shift()?.()
        }
        await settle()
        check()
      }
      // 止めた応答をすべて放し、残りを保存しきると、知らせはなくなる
      steps.push('残りをすべて放して保存する')
      server.plans.length = 0
      for (const release of releases) await release()
      type('subjective', '架空の最後の文')
      await waitAutosave()
      await waitAutosave()
      check()
      expect(four(), steps.join(' → ')).toEqual(server.drafts['e-1']!.soap)
      expectSaved()
      cleanup()
    }
    // 空振りでないこと：失敗、知らせが消える成功、続きが残ったままの成功が、それぞれ起きている
    for (const [what, times] of Object.entries(seen)) expect(times, what).toBeGreaterThan(0)
  })
})
