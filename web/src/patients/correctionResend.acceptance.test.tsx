// #1391 の受入テスト（実装より先に書いた）：基本情報の訂正が断られた後（409 version-conflict）に送り直しても、
// 触っていない欄に入った別の職員の直しを、前の値に戻さない。
// 決まりは docs/specs/ui-guidelines.md UI-6-7（触っていない欄は最新の内容に替え、触った欄には今の内容を添える）・UI-5-6（2度押し）、
// docs/specs/patients-ui.md 4.6節（変えたかどうかはサーバーの保存の形で比べる、同時に別の人が変えたとき）。
// 偽のサーバーは版を持ち、断る条件と応答の形を PatientEndpoints.cs の CorrectAsync に合わせる（correctionRefused.acceptance.test.tsx と同じ）。
// 前提：続けての押しの1秒は、既にある守り（patients/pressGuard.ts）と同じく performance.now() で測る（時計を差し替える）。
// 架空の患者・職員だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

type Key = 'name' | 'nameKana' | 'birthDate' | 'sex' | 'postalCode' | 'address' | 'phone'
type Demo = Record<Key, string | null>
type Staff = { staffId: string; displayName: string }
type Ver = Demo & { versionId: string; version: number; changedFields: Key[]; reason: string | null; recordedAt: string; recordedBy: Staff }
type Patient = { patientId: string; patientNumber: string; versions: Ver[]; links: { linkId: string; other: string }[] }

const me: Staff = { staffId: 's-me', displayName: '架空 事務' }
const colleague: Staff = { staffId: 's-other', displayName: '架空 看子' }
const identityKeys: readonly Key[] = ['name', 'nameKana', 'birthDate', 'sex']
const contactKeys: readonly Key[] = ['postalCode', 'address', 'phone']
const allKeys: readonly Key[] = [...identityKeys, ...contactKeys]
const labels: Record<Key, string> = { name: '氏名', nameKana: 'カナ', birthDate: '生年月日', sex: '性別', postalCode: '郵便番号', address: '住所', phone: '電話番号' }

const taro: Demo = { name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '00000000000' }
const hanako: Demo = { name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1975-05-05', sex: 'female', postalCode: '1000002', address: '架空県架空市5-6', phone: '00011112222' }
/** 別の職員が先に直した値と、自分が入れる値。どれも、はじめの値とも、たがいとも違う（どれが残ったかが分かるように）。 */
const theirs: Demo = { name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1981-02-03', sex: 'female', postalCode: '2000002', address: '架空県架空市9-9', phone: '00099999999' }
const mine: Demo = { name: '架空　三郎', nameKana: 'カクウ　サブロウ', birthDate: '1982-04-05', sex: 'other', postalCode: '3000003', address: '架空県架空市7-7', phone: '00077777777' }

type Mode = 'identity' | 'contact'
const modeOf = (key: Key): Mode => (identityKeys.includes(key) ? 'identity' : 'contact')
const keysOf = (mode: Mode) => (mode === 'identity' ? identityKeys : contactKeys)
/** 同じ欄の並びの、別の欄（その欄だけを触った、という場面に使う）。 */
const another = (key: Key): Key => keysOf(modeOf(key)).find((k) => k !== key) as Key

const REASON = '試験：登録時の誤り'
const sexText: Record<string, string> = { male: '男', female: '女', other: 'その他', unknown: '不明' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

type Gate = {
  /** 訂正がサーバーに届く前に、応答を差し替える（サーバーは何も記録しない）。'lost'：届かずに通信が切れる。 */
  refuse?: () => Response | 'lost'
  /** 訂正は処理するが、応答だけが届かない。 */
  dropResponse?: boolean
  /** 患者の詳細の読みを待たせる。 */
  holdRead?: Promise<void>
}

/** 版を持つ偽のサーバー。correctByColleague は、画面を通さずに別の職員が先に直したことにする。 */
function fakeServer(initial: Partial<Demo> = {}) {
  const gate: Gate = {}
  const sent: { patientId: string; body: Record<string, unknown> }[] = []
  let reads = 0
  let clock = Date.parse('2026-12-28T01:00:00Z')
  const first = (id: string, d: Demo): Ver => ({ ...d, versionId: `v-${id}-1`, version: 1, changedFields: [], reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: me })
  const patients: Patient[] = [
    { patientId: 'p-1', patientNumber: '12340', versions: [first('p-1', { ...taro, ...initial })], links: [] },
    { patientId: 'p-2', patientNumber: '23457', versions: [first('p-2', hanako)], links: [] },
  ]
  const of = (id: string) => patients.find((p) => p.patientId === id)
  const current = (p: Patient) => p.versions[p.versions.length - 1] as Ver
  const demo = (v: Demo) => Object.fromEntries(allKeys.map((k) => [k, v[k]])) as Demo
  const kind = (v: Ver) => (v.version === 1 ? 'registration' : v.changedFields.some((k) => identityKeys.includes(k)) ? 'identity_correction' : 'contact_update')
  const add = (p: Patient, next: Demo, by: Staff, reason: string | null): Ver => {
    const before = current(p)
    clock += 60_000
    const v: Ver = {
      ...next,
      versionId: `v-${p.patientId}-${before.version + 1}`,
      version: before.version + 1,
      changedFields: allKeys.filter((k) => before[k] !== next[k]),
      reason,
      recordedAt: new Date(clock).toISOString(),
      recordedBy: by,
    }
    p.versions.push(v)
    return v
  }
  const meta = (v: Ver) => ({ versionId: v.versionId, version: v.version, changeKind: kind(v), recordedAt: v.recordedAt, recordedBy: v.recordedBy })
  const row = (p: Patient) => {
    const v = current(p)
    return { patientId: p.patientId, patientNumber: p.patientNumber, name: v.name, nameKana: v.nameKana, birthDate: v.birthDate, age: 46, sex: v.sex, hasSameKana: false, hasActiveIdentityLink: p.links.length > 0 }
  }
  const linkOf = (l: { linkId: string; other: string }) => {
    const o = of(l.other) as Patient
    const { name, nameKana, birthDate, sex } = current(o)
    return { linkId: l.linkId, otherPatient: { patientId: o.patientId, patientNumber: o.patientNumber, name, nameKana, birthDate, sex }, reason: '試験', createdAt: '2026-12-28T00:30:00Z', createdBy: colleague, removal: null }
  }
  const detail = (p: Patient) => ({
    ...row(p),
    ...demo(current(p)),
    demographicsVersion: meta(current(p)),
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: me,
    identityLinks: p.links.map(linkOf),
    pendingCorrectionReview: false,
    visitInfoAvailable: false,
    lastVisitDate: null,
    versions: [...p.versions].reverse().map((v) => ({
      ...demo(v),
      ...meta(v),
      changedFields: v.changedFields,
      reason: v.reason,
      ...(kind(v) === 'identity_correction' ? { reviewAcknowledgement: { acknowledgedAt: '2026-12-28T02:00:00Z', acknowledgedBy: me } } : {}),
      ...(v.version === 1 ? { duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } } : {}),
    })),
    identityLinkHistory: p.links.map(linkOf),
  })
  const correct = (p: Patient, body: Record<string, unknown>): Response => {
    const next = Object.fromEntries(allKeys.map((k) => [k, body[k] ?? null])) as Demo
    const now = current(p)
    if (!p.versions.some((v) => v.versionId === body.expectedVersionId)) return problem(404, 'not-found')
    if (allKeys.every((k) => now[k] === next[k])) return json({ patientId: p.patientId, demographicsVersion: meta(now), sameKanaAndBirthDatePatientCount: null })
    if (now.versionId !== body.expectedVersionId) return problem(409, 'version-conflict', meta(now))
    const identity = identityKeys.some((k) => now[k] !== next[k])
    if (identity && typeof body.reason !== 'string') return json({ status: 400, errors: { reason: ['氏名・カナ・生年月日・性別を直すときは理由を入れてください'] } }, 400)
    const added = add(p, next, me, (body.reason as string | null) ?? null)
    return json({ patientId: p.patientId, demographicsVersion: meta(added), sameKanaAndBirthDatePatientCount: identity ? 0 : null }, 201)
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : {}
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/patients/search') {
        const found = patients.filter((p) => (body.patientNumber === undefined || Number(body.patientNumber) === Number(p.patientNumber)) && (body.nameKanaExact === undefined || body.nameKanaExact === current(p).nameKana))
        return json({ results: found.map(row), truncated: false })
      }
      const m = /^\/api\/patients\/([^/?]+)([^?]*)/.exec(url)
      const p = m === null ? undefined : of(m[1] as string)
      if (m === null || p === undefined) return new Response('', { status: 404 })
      const path = m[2] ?? ''
      if (method === 'GET' && path === '') {
        reads += 1
        await gate.holdRead
        return json(detail(p))
      }
      if (path === '/demographics-versions') {
        sent.push({ patientId: p.patientId, body })
        const refused = gate.refuse?.()
        if (refused === 'lost') throw new TypeError('Failed to fetch')
        if (refused !== undefined) return refused
        const response = correct(p, body)
        if (gate.dropResponse) throw new TypeError('Failed to fetch')
        return response
      }
      if (path === '/identity-links') {
        p.links.push({ linkId: `l-${sent.length}-${p.links.length + 1}`, other: String(body.otherPatientId) })
        return json(linkOf(p.links[p.links.length - 1] as { linkId: string; other: string }), 201)
      }
      const removal = /^\/identity-links\/([^/]+)\/removal$/.exec(path)
      if (removal !== null) {
        p.links = p.links.filter((l) => l.linkId !== removal[1])
        return json({ linkId: removal[1] })
      }
      return new Response('', { status: 404 })
    }),
  )
  const p1 = of('p-1') as Patient
  return {
    gate,
    sent,
    reads: () => reads,
    correctByColleague: (patch: Partial<Demo>) => add(p1, { ...demo(current(p1)), ...patch }, colleague, '試験：先に直した'),
    /** 今の版の7項目。 */
    now: (id = 'p-1') => demo(current(of(id) as Patient)),
    latest: () => current(p1),
    versions: () => p1.versions,
  }
}
type Server = ReturnType<typeof fakeServer>

const session: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}

const clock = { now: 0 }
beforeEach(() => {
  clock.now = 10_000
  vi.spyOn(performance, 'now').mockImplementation(() => clock.now)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})
/** 職員が画面を読んでから次に押すまでの間（続けての押しの守りを越える）。 */
const readScreen = () => void (clock.now += 5_000)

async function flush() {
  for (let i = 0; i < 4; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 0))))
}
function deferred() {
  let resolve: () => void = () => undefined
  const promise = new Promise<void>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

// ───────────────────────── 画面の操作と読み取り ─────────────────────────

const formName: Record<Mode, string> = { identity: '氏名・生年月日・性別の訂正', contact: '住所・電話番号の変更' }
const openName: Record<Mode, string> = { identity: '氏名・生年月日・性別を訂正する', contact: '住所・電話番号を変更する' }
const form = (mode: Mode) => screen.getByRole('form', { name: formName[mode] })
const click = (name: string | RegExp, scope?: HTMLElement) => fireEvent.click((scope === undefined ? screen : within(scope)).getByRole('button', { name }))

/** 欄に入っている値を、サーバーの形にそろえて読む。 */
function shown(key: Key): string {
  const f = within(form(modeOf(key)))
  if (key === 'sex') return f.getAllByRole<HTMLInputElement>('radio').filter((r) => r.checked).map((r) => r.closest('label')?.textContent?.trim() ?? '').join('・')
  const value = f.getByLabelText<HTMLInputElement>(labels[key]).value
  if (key === 'birthDate') return value.replace(/\D/g, '')
  return key === 'name' || key === 'nameKana' ? value.replace(/ /g, '　') : value
}
/** 欄に入っているはずの値（shown と同じ形）。 */
function asShown(key: Key, value: string | null): string {
  if (key === 'sex') return sexText[value ?? ''] ?? ''
  return key === 'birthDate' ? (value ?? '').replace(/-/g, '') : (value ?? '')
}
/** 欄の並びの1行の文字（「いまの内容」など、欄に添えたもの）。 */
const rowText = (key: Key) => within(form(modeOf(key))).getByRole('rowheader', { name: labels[key] }).closest('tr')?.textContent ?? ''
/** 画面に文字で出るときの形。 */
const inWords = (key: Key, value: string | null) => (key === 'sex' ? (sexText[value ?? ''] ?? '') : key === 'birthDate' ? (value ?? '').replace(/-/g, '/') : (value ?? ''))
const shownAll = (mode: Mode) => Object.fromEntries(keysOf(mode).map((k) => [k, shown(k)]))
const expectedAll = (mode: Mode, d: Demo) => Object.fromEntries(keysOf(mode).map((k) => [k, asShown(k, d[k])]))

function put(key: Key, value: string | null) {
  const f = within(form(modeOf(key)))
  if (key === 'sex') return void fireEvent.click(f.getByRole('radio', { name: sexText[value ?? ''] }))
  const input = f.getByLabelText(labels[key])
  fireEvent.focus(input)
  fireEvent.change(input, { target: { value: key === 'birthDate' ? (value ?? '').replace(/-/g, '') : (value ?? '') } })
  fireEvent.blur(input)
}
const reasonLabel: Record<Mode, string> = { identity: '訂正の理由*', contact: '理由（任意）' }
const reasonInput = (mode: Mode) => within(form(mode)).getByLabelText<HTMLInputElement>(reasonLabel[mode])

async function openPatient(number = '12340', name = '架空　太郎') {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  const leave = screen.queryByRole('button', { name: '入力を捨てて移る' })
  if (leave !== null) fireEvent.click(leave)
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: number } })
  click('探す')
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID 00${number}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name: new RegExp(`基本情報：${name}`) })
}
/** 患者を開いて訂正・変更の欄を開き、理由を入れる。 */
async function start(mode: Mode, initial: Partial<Demo> = {}): Promise<Server> {
  const server = fakeServer(initial)
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await openPatient()
  openForm(mode)
  return server
}
function openForm(mode: Mode) {
  readScreen()
  click(openName[mode])
  fireEvent.change(reasonInput(mode), { target: { value: REASON } })
}
/** 送る前の確かめの窓（識別の項目だけ）。 */
async function openConfirm(): Promise<HTMLElement> {
  readScreen()
  click('訂正の内容を確かめる')
  return screen.findByRole('dialog', { name: '訂正の内容を確かめてください' })
}
/** 職員が画面を読んでから1回送り、答えと読み直しが終わるまで待つ。 */
async function send(mode: Mode) {
  if (mode === 'identity') {
    const dialog = await openConfirm()
    readScreen()
    click('訂正する', dialog)
  } else {
    readScreen()
    click('保存する')
  }
  await flush()
}
const refusedNotice = () => screen.findByText(/架空 看子.*先に基本情報を変え/)
/** 断られたこと：送った中身は入らず、自分の入力も理由も残っている。 */
async function expectRefused(mode: Mode, server: Server, touched: Partial<Demo>) {
  await refusedNotice()
  expect(server.latest().recordedBy).toEqual(colleague)
  for (const k of Object.keys(touched) as Key[]) expect(shown(k), `触った欄の入力：${labels[k]}`).toBe(asShown(k, touched[k] ?? null))
  expect(reasonInput(mode).value).toBe(REASON)
}
/** 受け付けられた訂正が変えたのは、touched の項目だけで、ほかは直前の版（別の職員の直しを含む）のまま。 */
function expectOnlyMineChanged(server: Server, before: Demo, touched: Partial<Demo>) {
  expect(server.now()).toEqual({ ...before, ...touched })
  expect(server.latest().recordedBy).toEqual(me)
  expect([...server.latest().changedFields].sort()).toEqual(Object.keys(touched).sort())
}

/** 同一人物の疑いの印を付ける・外す（訂正ではないが、終わると患者の基本情報を読み直す）。 */
async function addLink() {
  readScreen()
  click('同一人物の疑いの印を付ける')
  const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を付ける' })
  const input = within(dialog).getByLabelText('相手の患者ID')
  fireEvent.change(input, { target: { value: '23457' } })
  fireEvent.keyDown(input, { key: 'Enter' })
  await within(dialog).findByRole('table')
  fireEvent.change(within(dialog).getByLabelText('理由*'), { target: { value: '試験' } })
  click('印を付ける', dialog)
  await flush()
  await screen.findByText(/同一人物の疑いの印を付けました/)
}
async function removeLink() {
  readScreen()
  click('印を外す')
  const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を外す' })
  fireEvent.change(within(dialog).getByLabelText('外す理由*'), { target: { value: '試験' } })
  click('印を外す', dialog)
  await flush()
  await screen.findByText(/同一人物の疑いの印を外しました/)
}

// ───────────────────────── 試験 ─────────────────────────

const each = (keys: readonly Key[]) => keys.map((k) => [labels[k], k] as const)

describe('REQ-208・UI-6-7（#1391）：断られた後に送り直しても、触っていない欄は別の職員の直しのまま残る', () => {
  it.each(each(allKeys))('RS-1：別の職員が先に直したのが%s、自分が触ったのは同じ並びの別の欄：断られた後の欄は最新の内容になり、自分の入力は残る。送り直すと、変わるのは自分の触った項目だけ', async (_, key) => {
    const mode = modeOf(key)
    const own = another(key)
    const touched = { [own]: mine[own] }
    const server = await start(mode)
    put(own, mine[own])
    const newer = server.correctByColleague({ [key]: theirs[key] })
    await send(mode)
    await expectRefused(mode, server, touched)
    await waitFor(() => expect(shown(key), '触っていない欄は、最新の内容に替わる').toBe(asShown(key, theirs[key])))

    const before = server.now()
    await send(mode)
    expectOnlyMineChanged(server, before, touched)
    expect(server.sent.map((s) => s.body.expectedVersionId)).toEqual(['v-p-1-1', newer.versionId])
  })

  it.each<[string, Key, string | null, string | null]>([
    ['郵便番号を消した', 'postalCode', '1000001', null],
    ['住所を消した', 'address', '架空県架空市1-2-3', null],
    ['電話番号を消した', 'phone', '00000000000', null],
    ['空だった郵便番号を入れた', 'postalCode', null, '2000002'],
    ['空だった住所を入れた', 'address', null, '架空県架空市9-9'],
    ['空だった電話番号を入れた', 'phone', null, '00099999999'],
  ])('RS-2：別の職員が%s：送り直しても、消したものを戻さず、入れたものを消さない', async (_, key, from, to) => {
    const own = another(key)
    const server = await start('contact', { [key]: from })
    put(own, mine[own])
    server.correctByColleague({ [key]: to })
    await send('contact')
    await expectRefused('contact', server, { [own]: mine[own] })
    await waitFor(() => expect(shown(key)).toBe(to ?? ''))
    const before = server.now()
    await send('contact')
    expectOnlyMineChanged(server, before, { [own]: mine[own] })
  })

  it.each(each(allKeys))('RS-3：別の職員が先に直したのが、いま開いていないほうの欄の%s：送り直しても残る', async (_, key) => {
    const mode: Mode = modeOf(key) === 'identity' ? 'contact' : 'identity'
    const own: Key = mode === 'contact' ? 'address' : 'name'
    const server = await start(mode)
    put(own, mine[own])
    server.correctByColleague({ [key]: theirs[key] })
    await send(mode)
    await expectRefused(mode, server, { [own]: mine[own] })
    const before = server.now()
    await send(mode)
    expectOnlyMineChanged(server, before, { [own]: mine[own] })
  })

  it.each(each(allKeys))('RS-4：%sに入れてから元の値に戻した欄は、触っていないのと同じ：別の職員の直しを、元の値に戻さない（氏名・カナの空白の種類の違いは変更にしない。patients-ui.md 4.6節）', async (_, key) => {
    const mode = modeOf(key)
    const own = another(key)
    const server = await start(mode)
    put(key, mine[key])
    put(key, key === 'name' || key === 'nameKana' ? (taro[key] as string).replace('　', ' ') : taro[key])
    put(own, mine[own])
    server.correctByColleague({ [key]: theirs[key] })
    await send(mode)
    await expectRefused(mode, server, { [own]: mine[own] })
    await waitFor(() => expect(shown(key)).toBe(asShown(key, theirs[key])))
    const before = server.now()
    await send(mode)
    expectOnlyMineChanged(server, before, { [own]: mine[own] })
  })

  it.each<[Mode, Key, Key, Key]>([
    ['identity', 'name', 'birthDate', 'sex'],
    ['contact', 'address', 'phone', 'postalCode'],
  ])('RS-5：続けて2回断られても同じ（%s）：2回目の別の職員の直し（1回目と同じ欄と、別の欄）も残る', async (mode, own, again, other) => {
    const server = await start(mode)
    put(own, mine[own])
    server.correctByColleague({ [again]: theirs[again] })
    await send(mode)
    await expectRefused(mode, server, { [own]: mine[own] })
    const second: Partial<Demo> = again === 'birthDate' ? { birthDate: '1983-06-07', sex: 'unknown' } : { phone: '00055555555', postalCode: '5000005' }
    server.correctByColleague(second)
    await send(mode)
    await expectRefused(mode, server, { [own]: mine[own] })
    await waitFor(() => expect([shown(again), shown(other)]).toEqual([asShown(again, second[again] ?? null), asShown(other, second[other] ?? null)]))
    const before = server.now()
    await send(mode)
    expectOnlyMineChanged(server, before, { [own]: mine[own] })
    expect(server.versions()).toHaveLength(4)
  })
})

describe('REQ-208・UI-6-7（#1391）：触った欄の入力は残り、別の職員の値があることを知らずに上書きしない', () => {
  it.each(each(allKeys))('RS-6：%sを別の職員も直していた：入力は残り、断りの知らせと別の職員の値が並んで見え、職員がもう一度送るまで別の職員の値は変わらない', async (_, key) => {
    const mode = modeOf(key)
    const touched = { [key]: mine[key] }
    const server = await start(mode)
    put(key, mine[key])
    server.correctByColleague({ [key]: theirs[key] })
    await send(mode)
    await expectRefused(mode, server, touched)
    expect(rowText(key)).toContain(inWords(key, theirs[key]))
    // 画面が勝手に送り直さない
    await flush()
    expect(server.sent).toHaveLength(1)
    expect(server.now()[key]).toBe(theirs[key])

    if (mode === 'identity') {
      // 確かめの窓の「前 → 後」の前は、別の職員の値（最初に読んだ値ではない）
      const dialog = await openConfirm()
      const items = within(dialog).getAllByRole('listitem').map((li) => li.textContent)
      expect(items).toEqual([`${labels[key]}：${inWords(key, theirs[key])} → ${inWords(key, mine[key])}`])
      click('やめる', dialog)
      await flush()
    }
    const before = server.now()
    await send(mode)
    expectOnlyMineChanged(server, before, touched)
  })

  it.each(each(contactKeys))('RS-7：%sを消して送り、断られた：空にしたことが残り（最新の値で埋め直さない）、送り直すと消える。別の職員が直した欄は残る', async (_, key) => {
    const other = another(key)
    const server = await start('contact')
    put(key, null)
    server.correctByColleague({ [other]: theirs[other] })
    await send('contact')
    await expectRefused('contact', server, { [key]: null })
    const before = server.now()
    await send('contact')
    expectOnlyMineChanged(server, before, { [key]: null })
  })

  it.each<[string, (button: () => HTMLElement, hold: () => void) => Promise<void>]>([
    ['断られた後の読み直しを待つ間に、もう1回押した', async (button, release) => {
      clock.now += 150
      fireEvent.click(button(), { detail: 1 })
      release()
      await flush()
    }],
    ['断られたことが出た直後に、ダブルクリックの2回目が当たった', async (button, release) => {
      release()
      await flush()
      clock.now += 150
      fireEvent.click(button(), { detail: 2 })
    }],
    ['断られたことが出た直後（150ミリ秒後）に、もう1回押した', async (button, release) => {
      release()
      await flush()
      clock.now += 150
      fireEvent.click(button(), { detail: 1 })
    }],
  ])('RS-8・UI-5-6（住所・電話番号の変更だけ。確かめの窓がない）：［保存する］を続けて押した（%s）：読む前の2回目で、別の職員の値を上書きしない。読んでから押せば送れる', async (_, press) => {
    const server = await start('contact')
    put('address', mine.address)
    server.correctByColleague({ address: theirs.address })
    const hold = deferred()
    server.gate.holdRead = hold.promise
    readScreen()
    const button = within(form('contact')).getByRole('button', { name: '保存する' })
    fireEvent.click(button, { detail: 1 })
    await flush()
    expect(server.sent).toHaveLength(1)
    expect(server.reads(), '断られた後の読み直しが始まっている').toBe(2)
    await press(
      () => within(form('contact')).getByRole('button', { name: /保存/ }),
      () => {
        server.gate.holdRead = undefined
        hold.resolve()
      },
    )
    await flush()
    await refusedNotice()
    expect(server.sent, '続けて押した2回目が送られている').toHaveLength(1)
    expect(server.now().address).toBe(theirs.address)

    const before = server.now()
    await send('contact')
    expectOnlyMineChanged(server, before, { address: mine.address })
  })
})

describe('REQ-208・UI-6-7（#1391）：断られるまでの道が違っても同じ', () => {
  it.each<[string, Mode, Key, Key]>([
    ['氏名を訂正、別の職員は生年月日', 'identity', 'name', 'birthDate'],
    ['住所を変更、別の職員は電話番号', 'contact', 'address', 'phone'],
  ])('RS-9：届かなかった訂正を確かめ直して断られた後の送り直し（%s）', async (_, mode, own, key) => {
    const server = await start(mode)
    put(own, mine[own])
    server.gate.refuse = () => 'lost'
    await send(mode)
    await screen.findByText(/保存できたかどうか確かめられませんでした/)
    server.gate.refuse = undefined
    server.correctByColleague({ [key]: theirs[key] })
    readScreen()
    click('保存されたか確かめる')
    await flush()
    await screen.findByText(/架空 看子.*基本情報を変え/)
    expect(shown(own)).toBe(asShown(own, mine[own]))
    await waitFor(() => expect(shown(key)).toBe(asShown(key, theirs[key])))
    const before = server.now()
    await send(mode)
    expectOnlyMineChanged(server, before, { [own]: mine[own] })
  })

  it('RS-10：最初の送信は届いていて、その後に別の職員が電話番号を直していた：確かめ直して断られた後に［保存する］を押しても、電話番号を前の値に戻さない', async () => {
    const server = await start('contact')
    put('address', mine.address)
    server.gate.dropResponse = true
    await send('contact')
    await screen.findByText(/保存できたかどうか確かめられませんでした/)
    server.gate.dropResponse = false
    server.correctByColleague({ phone: theirs.phone })
    readScreen()
    click('保存されたか確かめる')
    await flush()
    await screen.findByText(/架空 看子.*基本情報を変え/)
    await waitFor(() => expect(shown('phone')).toBe(theirs.phone))
    readScreen()
    // 住所はもう入っているので、送るものがない（ボタンを押せなくしてもよい）
    fireEvent.click(within(form('contact')).getByRole('button', { name: '保存する' }))
    await flush()
    expect(server.now()).toEqual({ ...taro, address: mine.address, phone: theirs.phone })
    expect(server.versions()).toHaveLength(3)
  })

  it.each<[string, () => Response]>([
    ['400（入力の誤り）', () => json({ status: 400, errors: { address: ['住所に使えない文字があります'] } }, 400)],
    ['403（権限がない）', () => problem(403, 'forbidden')],
  ])('RS-11：%sで断られた後、送り直しが別の職員の直しのために断られ、さらに送り直した', async (_, answer) => {
    const server = await start('contact')
    put('address', mine.address)
    server.correctByColleague({ phone: theirs.phone })
    server.gate.refuse = answer
    await send('contact')
    await screen.findByText(/保存できませんでした。|この操作の権限がありません。/)
    expect(server.now()).toEqual({ ...taro, phone: theirs.phone })
    expect(shown('address')).toBe(mine.address)
    server.gate.refuse = undefined
    await send('contact')
    await expectRefused('contact', server, { address: mine.address })
    const before = server.now()
    await send('contact')
    expectOnlyMineChanged(server, before, { address: mine.address })
  })

  it.each<[Mode, Key, Key]>([
    ['identity', 'name', 'birthDate'],
    ['contact', 'address', 'phone'],
  ])('RS-12：断られた後に［やめる］（%s）：開き直した欄は最新の内容で始まり、捨てた入力は残らない。別の患者の欄にも出ず、送る中身にも入らない', async (mode, own, key) => {
    const server = await start(mode)
    put(own, mine[own])
    server.correctByColleague({ [key]: theirs[key] })
    await send(mode)
    await expectRefused(mode, server, { [own]: mine[own] })
    readScreen()
    click('やめる')
    openForm(mode)
    expect(shownAll(mode)).toEqual(expectedAll(mode, server.now()))
    // 書きかけのまま別の患者を開く
    put(own, mine[own])
    await send(mode)
    expectOnlyMineChanged(server, { ...taro, [key]: theirs[key] }, { [own]: mine[own] })
    openForm(mode)
    put(own, theirs[own])
    server.correctByColleague({ [key]: taro[key] })
    await send(mode)
    await expectRefused(mode, server, { [own]: theirs[own] })
    const kept = server.now()
    await openPatient('23457', '試験　花子')
    openForm(mode)
    expect(shownAll(mode)).toEqual(expectedAll(mode, hanako))
    const hanakoOwn: Partial<Demo> = mode === 'identity' ? { name: '試験　春子' } : { address: '架空県架空市8-8' }
    put(own, hanakoOwn[own] ?? null)
    await send(mode)
    expect(server.now('p-2')).toEqual({ ...hanako, ...hanakoOwn })
    expect(server.now()).toEqual(kept)
  })
})

describe('REQ-208・UI-6-7（#1391 の申し送り）：訂正の欄を開いている間に、ほかの操作（印を付ける）の後の読み直しで版が替わった', () => {
  /** 受け付けられるまで送る（版が替わったことを 409 で知らせる作りでもよい。2回まで）。 */
  async function sendUntilAccepted(mode: Mode, server: Server) {
    await send(mode)
    if (server.latest().recordedBy !== me) await send(mode)
  }

  it.each(each(allKeys))('RS-13：別の職員が先に直したのが、触っていない%s：欄は最新の内容になり、送っても前の値に戻らない', async (_, key) => {
    const mode = modeOf(key)
    const own = another(key)
    const server = await start(mode)
    put(own, mine[own])
    server.correctByColleague({ [key]: theirs[key] })
    await addLink()
    expect(shown(own), '触った欄の入力は残る').toBe(asShown(own, mine[own]))
    expect(reasonInput(mode).value).toBe(REASON)
    await waitFor(() => expect(shown(key)).toBe(asShown(key, theirs[key])))
    const before = server.now()
    await sendUntilAccepted(mode, server)
    expectOnlyMineChanged(server, before, { [own]: mine[own] })
  })

  it.each(each(identityKeys))('RS-14：触った%sを別の職員も直していた：確かめの窓の「前」に別の職員の値が出る', async (_, key) => {
    const server = await start('identity')
    put(key, mine[key])
    server.correctByColleague({ [key]: theirs[key] })
    await addLink()
    expect(shown(key)).toBe(asShown(key, mine[key]))
    const dialog = await openConfirm()
    expect(within(dialog).getAllByRole('listitem').map((li) => li.textContent)).toEqual([`${labels[key]}：${inWords(key, theirs[key])} → ${inWords(key, mine[key])}`])
    expect(server.now()[key]).toBe(theirs[key])
  })

  it.each(each(contactKeys))('RS-15：触った%sを別の職員も直していた（確かめの窓がない）：別の職員が変えたことを文で知らせるより前に、上書きしない', async (_, key) => {
    // 知らせる時（読み直したときか、送って断られたとき）と文は決まっていないので、「変えました」「変わっていました」などの文があるかだけを見る
    const told = () => screen.queryAllByRole('status').concat(screen.queryAllByRole('alert')).some((n) => /変え(まし|られ|てい)|変わ(っ|り)|変更(され|しまし)/.test(n.textContent ?? ''))
    const server = await start('contact')
    put(key, mine[key])
    server.correctByColleague({ [key]: theirs[key] })
    expect(told()).toBe(false)
    await addLink()
    expect(shown(key)).toBe(mine[key])
    const toldBeforeSending = told()
    await send('contact')
    const overwritten = server.now()[key] !== theirs[key]
    expect({ overwritten, toldBeforeSending }, '別の職員の値があることを知らせずに上書きした').not.toEqual({ overwritten: true, toldBeforeSending: false })
    expect(toldBeforeSending || told()).toBe(true)
  })
})

// 主な防御の試験（design-and-verification.md 3.5）：入力・別の職員の直し・送信・ほかの操作の後の読み直しの順番を変えても、
// 受け付けられた訂正が変えるのは自分が触った項目だけで、別の職員の直しは戻らない。
describe('REQ-208・UI-6-7（#1391）：操作の順番を変えても、自分の訂正が別の職員の直しを前の値に戻さない', () => {
  type Op = 'touch' | 'theirs' | 'send' | 'link'
  const kana = 'アイウエオカキクケコサシスセソタチツテト'
  /** n 番目の、ほかと重ならない値。 */
  const unique = (key: Key, n: number): string => {
    const two = String(n).padStart(2, '0')
    if (key === 'name') return `架空　試験${'一二三四五六七八九十'[n % 10]}${n >= 10 ? '号' : ''}`
    if (key === 'nameKana') return `カクウ　${kana[n % kana.length]}${kana[(n * 7) % kana.length]}`
    if (key === 'birthDate') return `1990-03-${two}`
    if (key === 'postalCode') return `40000${two}`
    return key === 'address' ? `架空県試験市${n}丁目` : `000444400${two}`
  }

  it.each<[Mode, number]>([
    ['identity', 1391],
    ['identity', 208],
    ['identity', 6007],
    ['contact', 1391],
    ['contact', 208],
    ['contact', 6007],
  ])('RS-16：%s、種 %i', async (mode, seed) => {
    let s = seed
    const next = (n: number) => {
      s = (s * 1103515245 + 12345) % 2147483648
      return Math.floor((s / 2147483648) * n)
    }
    const ops: Op[] = ['touch', 'touch', 'touch', 'touch', 'theirs', 'theirs', 'theirs', 'theirs', 'theirs', 'send', 'send', 'send', 'send', 'link', 'link', 'link']
    for (let i = ops.length - 1; i > 0; i--) {
      const j = next(i + 1)
      const x = ops[i] as Op
      ops[i] = ops[j] as Op
      ops[j] = x
    }
    // 終わりに、別の職員の直しの後の送信と、その送り直しを必ず通す
    ops.push('touch', 'theirs', 'send', 'send')

    const server = await start(mode)
    /** 正しい姿：サーバーの今の内容、画面が最後に読んだ内容、いま触っている欄の入力。 */
    let truth = { ...taro }
    let seen = { ...taro }
    let typed: Partial<Demo> = {}
    let linked = false
    const outcomes = { accepted: 0, refused: 0, link: 0 }
    const value = (key: Key, n: number): string => {
      if (key !== 'sex') return unique(key, n)
      const used = [truth.sex, seen.sex, typed.sex]
      return ['male', 'female', 'other', 'unknown'].find((v) => !used.includes(v)) as string
    }
    for (const [i, op] of ops.entries()) {
      const at = `種 ${seed}、${i + 1}番目まで：${ops.slice(0, i + 1).join('→')}`
      const n = i + 1
      if (op === 'theirs') {
        const key = allKeys[next(allKeys.length)] as Key
        const v = value(key, n)
        server.correctByColleague({ [key]: v })
        truth = { ...truth, [key]: v }
        continue
      }
      if (op === 'touch' || (op === 'send' && Object.keys(typed).length === 0)) {
        const keys = keysOf(mode)
        const key = keys[next(keys.length)] as Key
        const v = value(key, n)
        put(key, v)
        typed = { ...typed, [key]: v }
      }
      if (op === 'link') {
        if (linked) await removeLink()
        else await addLink()
        linked = !linked
        outcomes.link += 1
        seen = { ...truth }
      }
      if (op === 'send') {
        const versions = server.versions().length
        await send(mode)
        if (server.versions().length > versions) {
          truth = { ...truth, ...typed }
          expect([...server.latest().changedFields].sort(), at).toEqual(Object.keys(typed).sort())
          typed = {}
          outcomes.accepted += 1
          openForm(mode)
        } else {
          await refusedNotice()
          outcomes.refused += 1
        }
        seen = { ...truth }
      }
      expect(server.now(), at).toEqual(truth)
      await waitFor(() => expect(shownAll(mode), at).toEqual(expectedAll(mode, { ...seen, ...typed })))
    }
    // 名乗った操作が、どれも実際に起きている
    expect(Math.min(outcomes.accepted, outcomes.refused, outcomes.link), JSON.stringify(outcomes)).toBeGreaterThan(0)
  })
})
