// #1486（リスクA）の受入テスト（実装前。テスト担当）：基本情報の訂正で、確かめの準備（訂正後のカナ・生年月日と同じ患者を探す検索。patients-ui.md 4.6節）を待つ間に直した値が、知らせなく落ちて確定されない。
// 直す前の動き：待つ間も欄を書けて、確かめの窓（画面E2）と送る本文には、押した時点の値だけが入る。訂正が受け付けられると欄が閉じ、直した値は知らせなく消える。
// 直しの形は、チケットが認める2つ（待つ間に書いた変更が窓と本文に入る・待つ間は書けない）のどちらでも通るように、
// 「欄に出ている値＝確かめの窓＝サーバーに残った版」で照らす。書く操作は、本物のブラウザと同じく「書けない欄では何も起きない」ように作る（write）。
// 画面の試験には Pending を外から外す仕組みがないので、実装前に落ちる試験は PR の本文に一覧にした。架空の患者・職員だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

// ---- 偽のサーバー（版を持つ。断る条件と応答の形は PatientEndpoints.cs の CorrectAsync・検索に合わせる。correctionRefused.acceptance.test.tsx と同じ） ----

type Json = Record<string, unknown>
type Demo = { name: string; nameKana: string; birthDate: string; sex: string; postalCode: string | null; address: string | null; phone: string | null }
type Staff = { staffId: string; displayName: string }
type Ver = Demo & { versionId: string; version: number; changeKind: string; changedFields: string[]; reason: string | null; recordedAt: string; recordedBy: Staff }
type Patient = { patientId: string; patientNumber: string; versions: Ver[] }

const me: Staff = { staffId: 's-me', displayName: '架空 事務' }
const colleague: Staff = { staffId: 's-other', displayName: '架空 看子' }
const identityFields = ['name', 'nameKana', 'birthDate', 'sex'] as const
const allFields = [...identityFields, 'postalCode', 'address', 'phone'] as const
const taro: Demo = { name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '000-0000-0000' }
const hanako: Demo = { name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1975-05-05', sex: 'female', postalCode: '1000002', address: '架空県架空市5-6', phone: '000-1111-2222' }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const lost = (): Response => {
  throw new TypeError('Failed to fetch')
}
type Answer = () => Response

function serve() {
  let clock = Date.parse('2026-12-28T01:00:00Z')
  const first = (id: string, d: Demo): Ver => ({ ...d, versionId: `v-${id}-1`, version: 1, changeKind: 'registration', changedFields: [], reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: me })
  const patients: Patient[] = [
    { patientId: 'p-1', patientNumber: '12340', versions: [first('p-1', taro)] },
    { patientId: 'p-2', patientNumber: '23457', versions: [first('p-2', hanako)] },
  ]
  const of = (id: string) => patients.find((p) => p.patientId === id)
  const current = (p: Patient) => p.versions[p.versions.length - 1] as Ver
  const demo = (v: Demo): Demo => ({ name: v.name, nameKana: v.nameKana, birthDate: v.birthDate, sex: v.sex, postalCode: v.postalCode, address: v.address, phone: v.phone })
  const add = (p: Patient, next: Demo, by: Staff, reason: string | null): Ver => {
    const before = current(p)
    const changed = allFields.filter((f) => before[f] !== next[f])
    clock += 60_000
    const v: Ver = {
      ...next,
      versionId: `v-${p.patientId}-${before.version + 1}`,
      version: before.version + 1,
      changeKind: changed.some((f) => (identityFields as readonly string[]).includes(f)) ? 'identity_correction' : 'contact_update',
      changedFields: changed,
      reason,
      recordedAt: new Date(clock).toISOString(),
      recordedBy: by,
    }
    p.versions.push(v)
    return v
  }
  const meta = (v: Ver) => ({ versionId: v.versionId, version: v.version, changeKind: v.changeKind, recordedAt: v.recordedAt, recordedBy: v.recordedBy })
  const row = (p: Patient) => {
    const v = current(p)
    return { patientId: p.patientId, patientNumber: p.patientNumber, name: v.name, nameKana: v.nameKana, birthDate: v.birthDate, age: 46, sex: v.sex, hasSameKana: false, hasActiveIdentityLink: false }
  }
  const detail = (p: Patient) => ({
    ...row(p),
    ...demo(current(p)),
    demographicsVersion: meta(current(p)),
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: me,
    identityLinks: [],
    pendingCorrectionReview: p.versions.some((v) => v.changeKind === 'identity_correction'),
    visitInfoAvailable: false,
    lastVisitDate: null,
    versions: [...p.versions].reverse().map((v) => ({
      ...demo(v),
      ...meta(v),
      changedFields: v.changedFields,
      reason: v.reason,
      ...(v.changeKind === 'identity_correction' ? { reviewAcknowledgement: null } : {}),
      ...(v.version === 1 ? { duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } } : {}),
    })),
    identityLinkHistory: [],
  })
  const correct = (p: Patient, body: Json): Response => {
    const next = Object.fromEntries(allFields.map((f) => [f, body[f] ?? null])) as unknown as Demo
    const now = current(p)
    if (!p.versions.some((v) => v.versionId === body.expectedVersionId)) return problem(404, 'not-found')
    if (allFields.every((f) => now[f] === next[f])) return reply({ patientId: p.patientId, demographicsVersion: meta(now), sameKanaAndBirthDatePatientCount: null })
    if (now.versionId !== body.expectedVersionId) return problem(409, 'version-conflict', meta(now))
    const identity = identityFields.some((f) => now[f] !== next[f])
    if (identity && typeof body.reason !== 'string') return reply({ status: 400, errors: { reason: ['氏名・カナ・生年月日・性別を直すときは理由を入れてください'] } }, 400)
    const added = add(p, next, me, (body.reason as string | null) ?? null)
    return reply({ patientId: p.patientId, demographicsVersion: meta(added), sameKanaAndBirthDatePatientCount: identity ? sameAs(p.patientId, next).length : null }, 201)
  }
  const sameAs = (id: string, d: { nameKana: string; birthDate: string }) => patients.filter((p) => p.patientId !== id && current(p).nameKana === d.nameKana && current(p).birthDate === d.birthDate)

  type What = 'search' | 'write' | 'read'
  /** 止める要求の種類。search は、確かめの準備の検索（カナと生年月日で同じ患者を探すもの）だけ。 */
  const holding = new Set<What>()
  /** 止まっている要求（届いた順）。答えを渡して放す（渡さなければ本物の答え）。write は、放したときにサーバーが処理する。 */
  const waiting: { readonly what: What; readonly body: Json; readonly release: (answer?: Answer) => Promise<void> }[] = []
  /** 次の訂正の答え（サーバーは何も記録しない）。 */
  const refusals: Answer[] = []
  const corrections: { readonly patientId: string; readonly body: Json }[] = []
  const answer = async (what: What, body: Json, real: Answer): Promise<Response> => {
    if (!holding.has(what)) return real()
    const other = await new Promise<Answer | undefined>((resolve) => {
      const item = {
        what,
        body,
        release: async (a?: Answer) => {
          waiting.splice(waiting.indexOf(item), 1)
          resolve(a)
          await settle()
        },
      }
      waiting.push(item)
    })
    return (other ?? real)()
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      if (url === '/api/patients/correction-reviews/count') return reply({ count: 0 })
      if (url === '/api/system/status') return reply({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/patients/search') {
        const found = () =>
          reply({
            results: patients
              .filter((p) => (body.patientNumber === undefined || Number(body.patientNumber) === Number(p.patientNumber)) && (body.nameKanaExact === undefined || body.nameKanaExact === current(p).nameKana) && (body.birthDate === undefined || body.birthDate === current(p).birthDate))
              .map(row),
            truncated: false,
          })
        return body.nameKanaExact === undefined ? found() : answer('search', body, found)
      }
      const m = /^\/api\/patients\/([^/?]+)([^?]*)/.exec(url)
      const p = m === null ? undefined : of(m[1] as string)
      if (m === null || p === undefined) return new Response('', { status: 404 })
      if (method === 'GET' && m[2] === '') return answer('read', {}, () => reply(detail(p)))
      if (m[2] === '/demographics-versions') {
        corrections.push({ patientId: p.patientId, body })
        const refused = refusals.shift()
        return answer('write', body, refused ?? (() => correct(p, body)))
      }
      return new Response('', { status: 404 })
    }),
  )
  return {
    holding,
    waiting,
    refusals,
    corrections,
    sameAs,
    correctByColleague: (patch: Partial<Demo>, id = 'p-1') => add(of(id) as Patient, { ...demo(current(of(id) as Patient)), ...patch }, colleague, '試験：先に直した'),
    versions: (id = 'p-1') => (of(id) as Patient).versions,
    now: (id = 'p-1') => current(of(id) as Patient),
  }
}
type Server = ReturnType<typeof serve>

// ---- 画面の操作 ----

const wait = (ms: number) => act(async () => void (await new Promise((r) => setTimeout(r, ms))))
async function settle() {
  for (let i = 0; i < 4; i++) await wait(0)
}
let server: Server
beforeEach(() => {
  server = serve()
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const session: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}
async function openPatient(number = '12340', name = '架空　太郎') {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  const leave = screen.queryByRole('button', { name: '入力を捨てて移る' })
  if (leave !== null) fireEvent.click(leave)
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: number } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID 00${number}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name: new RegExp(`基本情報：${name}`) })
}
async function start() {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await openPatient()
}

const formName = '氏名・生年月日・性別の訂正'
const maybeForm = () => screen.queryByRole('form', { name: formName, hidden: true })
function form(): HTMLElement {
  const el = maybeForm()
  if (el === null) throw new Error('訂正の欄が画面にない')
  return el
}
const openForm = () => fireEvent.click(screen.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }))
const labels = { 氏名: '氏名', カナ: 'カナ', 生年月日: '生年月日', 理由: '訂正の理由*' } as const
const field = (label: keyof typeof labels) => within(form()).getByLabelText<HTMLInputElement>(labels[label])
const sexes = { 男: 'male', 女: 'female', その他: 'other', 不明: 'unknown' } as const
const radio = (name: keyof typeof sexes) => within(form()).getByRole<HTMLInputElement>('radio', { name, hidden: true })
const blocked = (el: HTMLElement) => el.matches(':disabled') || el.closest('fieldset:disabled') !== null || el.getAttribute('aria-disabled') === 'true'

type Label = keyof typeof labels | '性別'
/** 訂正の中身。空白の種類・日付の書き方の違いは、サーバーの保存の形にそろえる。 */
type Values = { readonly 氏名: string; readonly カナ: string; readonly 生年月日: string; readonly 性別: string; readonly 理由: string }
const stored = (s: string) => s.trim().replace(/\s+/g, '　')
const iso = (s: string) => s.replace(/\D/g, '').replace(/^(\d{4})(\d{2})(\d{2})$/, '$1-$2-$3')

/** 欄に出ている中身（職員が「こう直した」と思っている中身）。 */
const onScreen = (): Values => ({
  氏名: stored(field('氏名').value),
  カナ: stored(field('カナ').value),
  生年月日: iso(field('生年月日').value),
  性別: Object.entries(sexes).find(([name]) => radio(name as keyof typeof sexes).checked)?.[1] ?? '',
  理由: field('理由').value.trim(),
})
/** 欄を直す。書けない欄では何も起きない。直した後に欄に出ている中身を返す。 */
async function write(label: Label, value: string): Promise<Values> {
  if (label === '性別') {
    const el = radio(value as keyof typeof sexes)
    if (!blocked(el)) fireEvent.click(el)
  } else {
    const el = field(label)
    if (!blocked(el) && !el.readOnly) fireEvent.change(el, { target: { value } })
  }
  await settle()
  return onScreen()
}
async function canWrite(name = '架空 五郎') {
  expect((await write('氏名', name)).氏名, 'また書けるはずの欄が書けない').toBe(stored(name))
}
const toConfirm = () => within(form()).getByRole<HTMLButtonElement>('button', { name: '訂正の内容を確かめる', hidden: true })
const click = async (el: HTMLElement) => {
  if (!blocked(el)) fireEvent.click(el)
  await settle()
}

const title = '訂正の内容を確かめてください'
const maybeDialog = () => screen.queryByRole('dialog', { name: title })
const noDialog = () => expect(screen.queryByRole('dialog')).toBeNull()
/** 確かめの窓に出ている中身（前 → 後 が出ていない項目は、今の版のまま）。 */
function shownIn(d: HTMLElement): Values {
  const now = server.now()
  const changed = new Map(
    within(d).getAllByRole('listitem').map((li) => {
      const [, label, after] = /^(.+?)：.* → (.*)$/.exec(li.textContent ?? '') ?? []
      return [label, after] as const
    }),
  )
  const sex = changed.get('性別')
  return {
    氏名: changed.get('氏名') ?? now.name,
    カナ: changed.get('カナ') ?? now.nameKana,
    生年月日: iso(changed.get('生年月日') ?? now.birthDate),
    性別: sex === undefined ? now.sex : sexes[sex as keyof typeof sexes],
    理由: within(d).getByText(/^訂正の理由：/).textContent?.replace('訂正の理由：', '') ?? '',
  }
}
/** サーバーに残った版の中身。 */
const recorded = (id = 'p-1'): Values => {
  const v = server.now(id)
  return { 氏名: v.name, カナ: v.nameKana, 生年月日: v.birthDate, 性別: v.sex, 理由: v.reason ?? '' }
}
const SAME = '訂正後のカナ・生年月日と同じ患者がいます'
const UNSURE = '同じ患者がいるかを確かめられませんでした。'
/** 窓・欄・（検索が失敗していなければ）「同じ患者がいます」の知らせが、どれも同じ中身についてのものであること。 */
function expectAgrees(d: HTMLElement, written: Values, searched = true) {
  expect(shownIn(d), '確かめの窓の中身が、欄に書いた中身と違う').toEqual(written)
  expect(onScreen(), '欄の中身が、書いたものから変わった').toEqual(written)
  if (searched) expect(d.textContent?.includes(SAME), '「同じ患者がいます」の知らせが、窓の中身と合わない').toBe(server.sameAs('p-1', { nameKana: written.カナ, birthDate: written.生年月日 }).length > 0)
}
const press訂正する = (d: HTMLElement) => click(within(d).getByRole('button', { name: '訂正する' }))
/** 窓の［訂正する］を押し、欄に書いた中身のとおりに1つの版が残ったことを確かめる。 */
async function correctAsShown(written: Values, id = 'p-1') {
  const d = await screen.findByRole('dialog', { name: title })
  const before = server.corrections.length
  await press訂正する(d)
  await screen.findByText(/^訂正しました（/)
  expect(recorded(id)).toEqual(written)
  expect(server.corrections.slice(before).map((c) => c.patientId)).toEqual([id])
  expect(maybeForm()).toBeNull()
}

const base: Values = { 氏名: '架空　三郎', カナ: 'カクウ　サブロウ', 生年月日: '1981-02-03', 性別: 'male', 理由: '試験：登録時の誤り' }
/** 太郎の訂正の欄を開いて base を入れる（カナと生年月日を変えるので、確かめの準備の検索が要る）。 */
async function fill(more: Partial<Record<Label, string>> = {}): Promise<Values> {
  openForm()
  const input: Partial<Record<Label, string>> = { 氏名: '架空 三郎', カナ: 'カクウ サブロウ', 生年月日: '19810203', 理由: base.理由, ...more }
  for (const [label, value] of Object.entries(input)) await write(label as Label, value)
  return onScreen()
}
/** ［訂正の内容を確かめる］を押し、検索の応答を待っている状態にする。 */
async function pressAndWait(more: Partial<Record<Label, string>> = {}): Promise<Values> {
  const written = await fill(more)
  server.holding.add('search')
  await click(toConfirm())
  expect(server.waiting.map((w) => w.what)).toEqual(['search'])
  noDialog()
  return written
}

describe('REQ-208（#1486。受入条件2）：確かめの準備を待つ間に直した値が、知らせなく落ちない', () => {
  it('待つ間に何も直さなければ、書いた中身が窓・送る本文・残った版に入る', async () => {
    await start()
    const written = await pressAndWait()
    expect(written).toEqual(base)
    await server.waiting[0]!.release()
    expectAgrees(await screen.findByRole('dialog', { name: title }), written)
    await correctAsShown(written)
    expect(server.corrections[0]?.body).toEqual({ expectedVersionId: 'v-p-1-1', name: '架空　三郎', nameKana: 'カクウ　サブロウ', birthDate: '1981-02-03', sex: 'male', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '000-0000-0000', reason: '試験：登録時の誤り' })
  })

  it.each<[Label, string]>([
    ['氏名', '架空 四郎'],
    ['カナ', 'カクウ シロウ'],
    ['生年月日', '19820304'],
    ['性別', '女'],
    ['理由', '試験：本人の申し出'],
  ])('待つ間に%sを「%s」に直した：欄に出ている中身・確かめの窓・残った版が同じ（書けないようにしてもよい）', async (label, value) => {
    await start()
    await pressAndWait()
    const written = await write(label, value)
    while (server.waiting.length > 0) await server.waiting[0]!.release()
    expectAgrees(await screen.findByRole('dialog', { name: title }), written)
    await correctAsShown(written)
    expect(server.versions()).toHaveLength(2)
  })

  it.each<[Label]>([['氏名'], ['カナ'], ['生年月日'], ['理由']])('待つ間に%sを消した：消す前の値で、知らせなく確定へ進まない（書けないようにしてもよい）', async (label) => {
    await start()
    await pressAndWait()
    const written = await write(label, '')
    while (server.waiting.length > 0) await server.waiting[0]!.release()
    expect(onScreen()).toEqual(written)
    const d = maybeDialog()
    if (d !== null) {
      expectAgrees(d, written)
      await correctAsShown(written)
    } else {
      // 消せたのなら、窓を開かずに、欄が空であることを知らせる
      expect(form().textContent).toMatch(/を入れてください/)
      expect(server.corrections).toEqual([])
    }
  })

  it.each([
    ['同じ患者がいる値から、いない値に', { カナ: 'シケン ハナコ', 生年月日: '19750505' }, '19750506'],
    ['同じ患者がいない値から、いる値に', { カナ: 'シケン ハナコ', 生年月日: '19750506' }, '19750505'],
  ] as const)('待つ間に生年月日を、%s直した：「同じ患者がいます」の知らせが、窓に出ている中身についてのもの（HZ-008 のうち、訂正後の値と同じ患者の知らせだけ）', async (_, input, next) => {
    await start()
    await pressAndWait(input)
    const written = await write('生年月日', next)
    while (server.waiting.length > 0) await server.waiting[0]!.release()
    expectAgrees(await screen.findByRole('dialog', { name: title }), written)
    await correctAsShown(written)
  })
})

describe('REQ-208（#1486）：確かめの準備を待つ間に、もう一度押した', () => {
  it('待つ間に直してもう一度押し、応答が逆の順に届いた：開いている窓の中身が、前に押したときの中身に替わらない', async () => {
    await start()
    await pressAndWait()
    const written = await write('カナ', 'カクウ シロウ')
    await click(toConfirm())
    while (server.waiting.length > 0) {
      await server.waiting.at(-1)!.release()
      const d = maybeDialog()
      if (d !== null) expectAgrees(d, written)
    }
    await correctAsShown(written)
  })

  it('続けて押し、応答が届いて開いた窓を閉じて直した：残りの応答が後から届いても、直す前の中身の窓が開かない', async () => {
    await start()
    await pressAndWait()
    await click(toConfirm())
    // 何番目の応答で窓が開くかは、作りによる（続けて押した分を送らない・最後に押した分だけを使う、のどちらでもよい）
    while (maybeDialog() === null && server.waiting.length > 0) await server.waiting[0]!.release()
    await click(within(await screen.findByRole('dialog', { name: title })).getByRole('button', { name: 'やめる' }))
    const written = await write('氏名', '架空 四郎')
    expect(written.氏名).toBe('架空　四郎')
    while (server.waiting.length > 0) await server.waiting[0]!.release()
    noDialog()
    expect(onScreen()).toEqual(written)
    server.holding.clear()
    await click(toConfirm())
    await correctAsShown(written)
  })

  it('［訂正の内容を確かめる］と［訂正する］を2度押しても、窓も訂正も1つ', async () => {
    await start()
    const written = await fill()
    server.holding.add('search')
    const go = toConfirm()
    fireEvent.click(go)
    fireEvent.click(go)
    await settle()
    while (server.waiting.length > 0) await server.waiting[0]!.release()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    const button = within(maybeDialog()!).getByRole('button', { name: '訂正する' })
    fireEvent.click(button)
    fireEvent.click(button)
    await screen.findByText(/^訂正しました（/)
    expect(server.corrections).toHaveLength(1)
    expect(recorded()).toEqual(written)
  })
})

describe('REQ-208（#1486）：確かめへ進めなかったときと、窓を閉じた後は、また書ける（書けないままにしない）', () => {
  it.each(['やめる', 'Esc'] as const)('窓を %s で閉じる：押したボタンにフォーカスが戻り、書いた中身が残り、直した中身が次の窓と残った版に入る', async (how) => {
    await start()
    const written = await fill()
    server.holding.add('search')
    toConfirm().focus()
    await click(toConfirm())
    // 本物のブラウザは、押せなくなったボタンからフォーカスを外す（body に落ちる）。jsdom は外さないので、同じ状態を作る
    if (toConfirm().matches(':disabled')) act(() => (document.activeElement as HTMLElement).blur())
    await server.waiting[0]!.release()
    const d = await screen.findByRole('dialog', { name: title })
    if (how === 'Esc') fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    else await click(within(d).getByRole('button', { name: 'やめる' }))
    await wait(20)
    noDialog()
    expect(document.activeElement).toBe(toConfirm())
    expect(onScreen()).toEqual(written)
    expect(server.corrections).toEqual([])
    await canWrite()
    const next = await write('カナ', 'カクウ ゴロウ')
    expect(next.カナ).toBe('カクウ　ゴロウ')
    server.holding.clear()
    await click(toConfirm())
    expectAgrees(await screen.findByRole('dialog', { name: title }), next)
    await correctAsShown(next)
  })

  it.each<[string, Answer]>([
    ['500', () => problem(500, 'internal-error')],
    ['応答がない', lost],
    ['403（権限がない）', () => problem(403, 'forbidden')],
    ['400（入力が不正）', () => problem(400, 'validation')],
  ])('検索が失敗した（%s）：待つ間に直していても、窓は欄と同じ中身で、確かめられなかったと出す。窓を閉じるとまた書けて、訂正できる', async (_, answer) => {
    await start()
    await pressAndWait()
    const written = await write('氏名', '架空 四郎')
    while (server.waiting.length > 0) await server.waiting[0]!.release(answer)
    const d = await screen.findByRole('dialog', { name: title })
    expectAgrees(d, written, false)
    expect(d.textContent).toContain(UNSURE)
    await click(within(d).getByRole('button', { name: 'やめる' }))
    await canWrite()
    const next = onScreen()
    server.holding.clear()
    await click(toConfirm())
    expect(maybeDialog()?.textContent).not.toContain(UNSURE)
    await correctAsShown(next)
  })

  it.each<[string, Answer, RegExp]>([
    ['403（権限がない）', () => problem(403, 'forbidden'), /この操作の権限がありません。/],
    ['400（入力が不正）', () => reply({ status: 400, errors: { name: ['氏名に使えない文字があります'] } }, 400), /保存できませんでした。入力は残っています。/],
  ])('窓で［訂正する］を押して断られた（%s）：何も残らず、書いた中身が残り、また書けて訂正できる', async (_, answer, text) => {
    await start()
    const written = await pressAndWait()
    await server.waiting[0]!.release()
    server.refusals.push(answer)
    await press訂正する(await screen.findByRole('dialog', { name: title }))
    await screen.findByText(text)
    expect(server.versions()).toHaveLength(1)
    expect(onScreen()).toEqual(written)
    await canWrite()
    const next = onScreen()
    server.holding.clear()
    await click(toConfirm())
    await correctAsShown(next)
  })

  it('待つ間に別の職員が先に訂正した（409）：自分の訂正は残らず、書いた中身が残り、また書ける', async () => {
    await start()
    const written = await pressAndWait()
    server.correctByColleague({ name: '架空　次郎' })
    await server.waiting[0]!.release()
    await press訂正する(await screen.findByRole('dialog', { name: title }))
    await screen.findByText(/架空 看子が先に基本情報を変えました/)
    expect(server.versions().map((v) => [v.name, v.recordedBy.displayName])).toEqual([['架空　太郎', '架空 事務'], ['架空　次郎', '架空 看子']])
    expect(onScreen()).toEqual(written)
    await canWrite()
  })
})

describe('REQ-208（#1486）：訂正・変更の応答と、その後の読み直しを待つ間（#1460 と同じ扱い。今も守られていること）', () => {
  it.each(['write', 'read'] as const)('氏名などの訂正（%s を待つ間）：欄を直しても入らない（入ると、欄が閉じるときに知らせなく消える）', async (stage) => {
    await start()
    const written = await fill()
    await click(toConfirm())
    server.holding.add(stage)
    await press訂正する(await screen.findByRole('dialog', { name: title }))
    expect(server.waiting.map((w) => w.what)).toEqual([stage])
    if (maybeForm() !== null) for (const [label, value] of [['氏名', '架空 四郎'], ['性別', '女'], ['理由', '試験：待つ間']] as const) expect(await write(label, value)).toEqual(written)
    await server.waiting[0]!.release()
    await screen.findByText(/^訂正しました（/)
    expect(recorded()).toEqual(written)
  })

  it.each(['write', 'read'] as const)('住所・電話番号の変更（%s を待つ間）：欄を直しても入らない', async (stage) => {
    await start()
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県架空市7-7' } })
    server.holding.add(stage)
    await click(screen.getByRole('button', { name: '保存する' }))
    expect(server.waiting.map((w) => w.what)).toEqual([stage])
    const address = screen.queryByLabelText<HTMLInputElement>('住所')
    if (address !== null) expect(blocked(address) || address.readOnly, '待つ間に住所を書ける').toBe(true)
    await server.waiting[0]!.release()
    await screen.findByText('保存しました（住所・電話番号）。')
    expect(server.now()).toMatchObject({ address: '架空県架空市7-7', name: '架空　太郎' })
  })
})

describe('HZ-007（#1486。確かめの準備の応答が、欄を閉じた後・別の患者を開いた後に届いた場合だけ）', () => {
  it('待つ間に［やめる］で欄を閉じ、開き直して書いた：前の応答が後から届いても窓は開かず、書いた中身が残り、それが訂正される', async () => {
    await start()
    await pressAndWait()
    const cancel = within(form()).getByRole<HTMLButtonElement>('button', { name: 'やめる' })
    expect(blocked(cancel), '何も送っていないのに［やめる］を押せない').toBe(false)
    await click(cancel)
    expect(maybeForm()).toBeNull()
    openForm()
    expect(onScreen()).toEqual({ 氏名: '架空　太郎', カナ: 'カクウ　タロウ', 生年月日: '1980-01-01', 性別: 'male', 理由: '' })
    await write('氏名', '架空 四郎')
    const written = await write('理由', '試験：開き直した')
    expect(written.氏名).toBe('架空　四郎')
    await server.waiting[0]!.release()
    noDialog()
    expect(onScreen()).toEqual(written)
    expect(server.corrections).toEqual([])
    await click(toConfirm())
    await correctAsShown(written)
  })

  it('待つ間に別の患者を開いた：前の患者の窓を開かず、何も送らない。開いた患者の欄は書けて、その患者の版だけが増える', async () => {
    await start()
    await pressAndWait()
    await openPatient('23457', '試験　花子')
    openForm()
    await write('氏名', '試験 花江')
    const written = await write('理由', '試験：別の患者')
    expect(written).toEqual({ 氏名: '試験　花江', カナ: 'シケン　ハナコ', 生年月日: '1975-05-05', 性別: 'female', 理由: '試験：別の患者' })
    await server.waiting[0]!.release()
    noDialog()
    expect(onScreen()).toEqual(written)
    expect(document.body.textContent).not.toMatch(/三郎|サブロウ/)
    await click(toConfirm())
    const d = await screen.findByRole('dialog', { name: title })
    expect(d.textContent).toContain('0023457')
    expect(within(d).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['氏名：試験　花子 → 試験　花江'])
    await correctAsShown(written, 'p-2')
    expect(server.corrections.map((c) => [c.patientId, c.body.expectedVersionId])).toEqual([['p-2', 'v-p-2-1']])
    expect(server.versions('p-1')).toHaveLength(1)
  })
})

describe('REQ-208（#1486）：操作の順番を変えても成り立つこと（design-and-verification.md 3.5）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
  const choices: readonly (readonly [Label, readonly string[]])[] = [
    ['氏名', ['架空 三郎', '架空 四郎', '架空 五郎']], // 今の版の氏名は入れない（どの並びでも「変えた項目がありません」にならない）
    ['カナ', ['カクウ サブロウ', 'カクウ シロウ', 'シケン ハナコ', 'カクウ タロウ']],
    ['生年月日', ['19810203', '19820304', '19750505', '19800101']],
    ['性別', ['男', '女']],
    ['理由', ['試験：登録時の誤り', '試験：本人の申し出']],
  ]

  it.each([1486, 14860])('種 %i：書く・確かめへ進む・応答の遅れと失敗と追い越し・窓を閉じる・訂正するを並べても、欄に書いた中身・確かめの窓・残った版が同じ', async (seed) => {
    const next = random(seed)
    const pick = <T,>(from: readonly T[]) => from[Math.floor(next() * from.length)] as T
    const did: Record<string, number> = {}
    for (let round = 0; round < 12; round++) {
      server = serve()
      server.holding.add('search')
      await start()
      const steps: string[] = []
      const step = (name: string) => {
        steps.push(name)
        did[name] = (did[name] ?? 0) + 1
      }
      const where = () => `種 ${seed}、${round + 1}回目、操作：${steps.join(' → ')}`
      /** 欄が受け付けた、最後の中身。 */
      let written = await fill()
      for (let i = 0; i < 40 && server.versions().length === 1; i++) {
        const d = maybeDialog()
        const dice = next()
        if (server.waiting.length > 0 && dice < 0.35) {
          const fails = next() < 0.25
          step(fails ? '応答が失敗で届く' : '応答が届く')
          await pick(server.waiting).release(fails ? () => problem(500, 'internal-error') : undefined)
        } else if (d !== null && dice < 0.65) {
          step('窓を閉じる')
          await click(within(d).getByRole('button', { name: 'やめる' }))
          await wait(1)
        } else if (d !== null) {
          step('訂正する')
          await press訂正する(d)
          expect(recorded(), where()).toEqual(written)
        } else if (dice < 0.75) {
          const [label, values] = pick(choices)
          const value = pick(values)
          step(server.waiting.length > 0 ? '書く（待つ間）' : '書く')
          written = await write(label, value)
        } else {
          step(server.waiting.length > 0 ? '確かめへ進む（待つ間にもう一度）' : '確かめへ進む')
          await click(toConfirm())
        }
        const shown = maybeDialog()
        if (shown !== null) expect(shownIn(shown), where()).toEqual(written)
        if (maybeForm() !== null) expect(onScreen(), where()).toEqual(written)
        expect(screen.queryAllByRole('dialog').length, where()).toBeLessThanOrEqual(1)
      }
      expect(server.corrections.length, where()).toBe(server.versions().length - 1)
      cleanup()
    }
    // 選ばれないまま通っていないこと
    for (const name of ['書く', '書く（待つ間）', '確かめへ進む', '確かめへ進む（待つ間にもう一度）', '応答が届く', '応答が失敗で届く', '窓を閉じる', '訂正する'])
      expect(did[name] ?? 0, `「${name}」が一度も起きていない`).toBeGreaterThan(0)
  })
})
