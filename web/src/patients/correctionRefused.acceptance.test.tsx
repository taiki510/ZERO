// #1351 の受入テスト（実装より先に書いた）：基本情報の訂正・変更が断られたときに、「訂正しました」と出さない。
// 決まりは docs/specs/patients-ui.md 4.6節（完了の知らせ、同時に別の人が変えたとき）、ui-guidelines.md UI-6-7、
// 帯2の文の使い分けは care-enrollment.md（自分で訂正した後は「基本情報を訂正しました」、別の職員の訂正に気づいたときは「基本情報が変わっていました」）。
// 偽のサーバーは版を持ち、断る条件と応答の形を PatientEndpoints.cs の CorrectAsync に合わせる
// （今の版と同じ中身なら 200、期待の版が今の版でなければ 409 version-conflict、識別の項目の訂正で理由がなければ 400）。
// 架空の患者・職員だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

type Demo = {
  name: string
  nameKana: string
  birthDate: string
  sex: string
  postalCode: string | null
  address: string | null
  phone: string | null
}
type Staff = { staffId: string; displayName: string }
type Ver = Demo & { versionId: string; version: number; changeKind: string; changedFields: string[]; reason: string | null; recordedAt: string; recordedBy: Staff; ack: boolean }
type Patient = { patientId: string; patientNumber: string; versions: Ver[]; links: { linkId: string; other: string }[] }
type Call = { method: string; url: string; body: Record<string, unknown> | null }

const me: Staff = { staffId: 's-me', displayName: '架空 事務' }
const colleague: Staff = { staffId: 's-other', displayName: '架空 看子' }
const identityFields = ['name', 'nameKana', 'birthDate', 'sex'] as const
const allFields = [...identityFields, 'postalCode', 'address', 'phone'] as const

const taro: Demo = { name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '000-0000-0000' }
const hanako: Demo = { name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1975-05-05', sex: 'female', postalCode: '1000002', address: '架空県架空市5-6', phone: '000-1111-2222' }

const DONE = '基本情報を訂正しました'
const CHANGED = '基本情報が変わっていました'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}
function deferred() {
  let resolve: () => void = () => undefined
  const promise = new Promise<void>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

type Gate = {
  /** 書き込みがサーバーに届く前に、応答を差し替える（サーバーは何も記録しない）。'lost'：届かずに通信が切れる。 */
  refuse?: () => Response | 'lost'
  /** 書き込みは処理するが、応答だけが届かない。 */
  dropResponse?: boolean
  /** 書き込みを処理した後、応答を返す前に待つ。 */
  holdWrite?: Promise<void>
  /** 患者の詳細の読みを待たせる・差し替える。 */
  read?: (patientId: string) => Promise<Response | undefined> | undefined
}

/** 版を持つ偽のサーバー。correctByColleague は、画面を通さずに別の職員が先に直したことにする。 */
function fakeServer() {
  const calls: Call[] = []
  const gate: Gate = {}
  let clock = Date.parse('2026-12-28T01:00:00Z')
  const first = (id: string, d: Demo): Ver => ({ ...d, versionId: `v-${id}-1`, version: 1, changeKind: 'registration', changedFields: [], reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: me, ack: false })
  const patients: Patient[] = [
    { patientId: 'p-1', patientNumber: '12340', versions: [first('p-1', taro)], links: [] },
    { patientId: 'p-2', patientNumber: '23457', versions: [first('p-2', hanako)], links: [] },
  ]
  const of = (id: string) => patients.find((p) => p.patientId === id)
  const current = (p: Patient) => p.versions[p.versions.length - 1] as Ver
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
      ack: false,
    }
    p.versions.push(v)
    return v
  }
  const demo = (v: Demo): Demo => ({ name: v.name, nameKana: v.nameKana, birthDate: v.birthDate, sex: v.sex, postalCode: v.postalCode, address: v.address, phone: v.phone })
  const correctByColleague = (patch: Partial<Demo>, by: Staff = colleague, id = 'p-1') => {
    const p = of(id) as Patient
    return add(p, { ...demo(current(p)), ...patch }, by, '試験：先に直した')
  }
  const meta = (v: Ver) => ({ versionId: v.versionId, version: v.version, changeKind: v.changeKind, recordedAt: v.recordedAt, recordedBy: v.recordedBy })
  const row = (p: Patient) => {
    const v = current(p)
    return { patientId: p.patientId, patientNumber: p.patientNumber, name: v.name, nameKana: v.nameKana, birthDate: v.birthDate, age: 46, sex: v.sex, hasSameKana: false, hasActiveIdentityLink: p.links.length > 0 }
  }
  const linkOf = (l: { linkId: string; other: string }) => {
    const o = of(l.other) as Patient
    const v = current(o)
    return {
      linkId: l.linkId,
      otherPatient: { patientId: o.patientId, patientNumber: o.patientNumber, name: v.name, nameKana: v.nameKana, birthDate: v.birthDate, sex: v.sex },
      reason: '試験',
      createdAt: '2026-12-28T00:30:00Z',
      createdBy: colleague,
      removal: null,
    }
  }
  const detail = (p: Patient) => ({
    ...row(p),
    ...demo(current(p)),
    demographicsVersion: meta(current(p)),
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: me,
    identityLinks: p.links.map(linkOf),
    pendingCorrectionReview: p.versions.some((v) => v.changeKind === 'identity_correction' && !v.ack),
    visitInfoAvailable: false,
    lastVisitDate: null,
    versions: [...p.versions].reverse().map((v) => ({
      ...demo(v),
      ...meta(v),
      changedFields: v.changedFields,
      reason: v.reason,
      ...(v.changeKind === 'identity_correction' ? { reviewAcknowledgement: v.ack ? { acknowledgedAt: '2026-12-28T02:00:00Z', acknowledgedBy: me } : null } : {}),
      ...(v.version === 1 ? { duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } } : {}),
    })),
    identityLinkHistory: p.links.map(linkOf),
  })
  const correct = (p: Patient, body: Record<string, unknown>): Response => {
    const next = Object.fromEntries(allFields.map((f) => [f, body[f] ?? null])) as unknown as Demo
    const now = current(p)
    if (!p.versions.some((v) => v.versionId === body.expectedVersionId)) return problem(404, 'not-found')
    if (allFields.every((f) => now[f] === next[f])) return json({ patientId: p.patientId, demographicsVersion: meta(now), sameKanaAndBirthDatePatientCount: null })
    if (now.versionId !== body.expectedVersionId) return problem(409, 'version-conflict', meta(now))
    const identity = identityFields.some((f) => now[f] !== next[f])
    if (identity && typeof body.reason !== 'string') return json({ status: 400, errors: { reason: ['氏名・カナ・生年月日・性別を直すときは理由を入れてください'] } }, 400)
    const added = add(p, next, me, (body.reason as string | null) ?? null)
    return json({ patientId: p.patientId, demographicsVersion: meta(added), sameKanaAndBirthDatePatientCount: identity ? 0 : null }, 201)
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ method, url, body })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/patients/search') {
        const b = body ?? {}
        const found = patients.filter((p) => (b.patientNumber === undefined || Number(b.patientNumber) === Number(p.patientNumber)) && (b.nameKanaExact === undefined || b.nameKanaExact === current(p).nameKana))
        return json({ results: found.map(row), truncated: false })
      }
      const m = /^\/api\/patients\/([^/?]+)([^?]*)/.exec(url)
      const p = m === null ? undefined : of(m[1] as string)
      if (m === null || p === undefined) return new Response('', { status: 404 })
      const path = m[2]
      if (method === 'GET' && path === '') {
        const replaced = await gate.read?.(p.patientId)
        return replaced ?? json(detail(p))
      }
      if (path === '/demographics-versions') {
        const refused = gate.refuse?.()
        if (refused === 'lost') throw new TypeError('Failed to fetch')
        if (refused !== undefined) return refused
        const response = correct(p, body ?? {})
        await gate.holdWrite
        if (gate.dropResponse) throw new TypeError('Failed to fetch')
        return response
      }
      if (path === '/identity-links') {
        const existing = p.links.find((l) => l.other === body?.otherPatientId)
        if (existing !== undefined) return problem(409, 'already-linked', { link: linkOf(existing) })
        p.links.push({ linkId: `l-${p.links.length + 1}`, other: String(body?.otherPatientId) })
        return json(linkOf(p.links[p.links.length - 1] as { linkId: string; other: string }), 201)
      }
      const removal = /^\/identity-links\/([^/]+)\/removal$/.exec(path ?? '')
      if (removal !== null) {
        p.links = p.links.filter((l) => l.linkId !== removal[1])
        return json({ linkId: removal[1] })
      }
      const ack = /^\/demographics-versions\/([^/]+)\/review-acknowledgement$/.exec(path ?? '')
      if (ack !== null) {
        const v = p.versions.find((x) => x.versionId === ack[1])
        if (v === undefined) return problem(404, 'not-found')
        v.ack = true
        return json({ acknowledgedAt: '2026-12-28T02:00:00Z', acknowledgedBy: me }, 201)
      }
      return new Response('', { status: 404 })
    }),
  )
  const corrections = (id = 'p-1') => calls.filter((c) => c.method === 'POST' && c.url === `/api/patients/${id}/demographics-versions`)
  const reads = (id = 'p-1') => calls.filter((c) => c.method === 'GET' && c.url.startsWith(`/api/patients/${id}?`)).length
  return { calls, gate, correctByColleague, corrections, reads, now: (id = 'p-1') => current(of(id) as Patient), versions: (id = 'p-1') => (of(id) as Patient).versions }
}
type Server = ReturnType<typeof fakeServer>

const session: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}

const pageText = () => (document.body.textContent ?? '').replace(/\s/g, '')
const squeeze = (s: string) => s.replace(/\s/g, '')
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const bannerText = () => squeeze(banner().textContent ?? '')
const click = (name: string | RegExp, within_?: HTMLElement) => fireEvent.click((within_ ? within(within_) : screen).getByRole('button', { name }))
const type = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const identityForm = () => screen.getByRole('form', { name: '氏名・生年月日・性別の訂正' })
/** 訂正の表の「いまの内容」のます。 */
const nowCell = (label: string) => within(within(identityForm()).getByRole('rowheader', { name: label }).closest('tr') as HTMLElement).getAllByRole('cell')[0]?.textContent ?? ''

async function flush() {
  for (let i = 0; i < 3; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 0))))
}

/** 途中で一瞬だけ出て消えた文も拾うため、画面が変わるたびに見る。 */
let everShown: Set<string>
let observer: MutationObserver
beforeEach(() => {
  everShown = new Set()
  const look = () => {
    for (const text of ['訂正しました', '保存しました', CHANGED]) if (pageText().includes(text)) everShown.add(text)
  }
  observer = new MutationObserver(look)
  observer.observe(document.body, { childList: true, subtree: true, characterData: true })
})
afterEach(() => {
  observer.disconnect()
  cleanup()
  vi.unstubAllGlobals()
})
/** 断られたのに、終わったと読める文が一度も出ていないこと。 */
function expectNeverSaidDone() {
  expect(pageText()).not.toContain('訂正しました')
  expect(pageText()).not.toContain('保存しました')
  expect([...everShown].filter((t) => t !== CHANGED)).toEqual([])
}

async function openPatient(number = '12340', name = '架空　太郎') {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  const leave = screen.queryByRole('button', { name: '入力を捨てて移る' })
  if (leave !== null) fireEvent.click(leave)
  type('患者ID', number)
  click('探す')
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID 00${number}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name: new RegExp(`基本情報：${name}`) })
}
async function start(): Promise<Server> {
  const server = fakeServer()
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await openPatient()
  return server
}

type Input = { 氏名?: string; カナ?: string; 生年月日?: string; 性別?: string }
function fillIdentity(input: Input, reason = '試験：登録時の誤り') {
  for (const label of ['氏名', 'カナ', '生年月日'] as const) if (input[label] !== undefined) type(label, input[label])
  if (input.性別 !== undefined) fireEvent.click(screen.getByRole('radio', { name: input.性別 }))
  type('訂正の理由*', reason)
}
async function sendIdentity() {
  click('訂正の内容を確かめる')
  click('訂正する', await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' }))
  await flush()
}
async function correctIdentity(input: Input) {
  click('氏名・生年月日・性別を訂正する')
  fillIdentity(input)
  await sendIdentity()
}
async function changeAddress(address: string) {
  click('住所・電話番号を変更する')
  type('住所', address)
  click('保存する')
  await flush()
}
const refusedNotice = (by = '架空 看子') => screen.findByText(new RegExp(`${by}が先に基本情報を変えました（.*いまの内容を確かめて、入れ直してください。`))

describe('REQ-208・UI-6-7（#1351）：別の人の先の訂正で断られた（409 version-conflict）', () => {
  it.each<[string, Partial<Demo>, string, string]>([
    ['氏名', { name: '架空　次郎' }, '氏名', '架空　次郎'],
    ['カナ', { nameKana: 'カクウ　ジロウ' }, 'カナ', 'カクウ　ジロウ'],
    ['生年月日', { birthDate: '1981-02-03' }, '生年月日', '1981/02/03'],
  ])('CR-1：別の職員が先に直したのが%s：「訂正しました」と一度も出さず、断られたことと、いま出ているのが別の職員の訂正の後の内容であることを出す', async (_, patch, label, shown) => {
    const server = await start()
    server.correctByColleague(patch)
    await correctIdentity({ 氏名: '架空 三郎' })

    await refusedNotice()
    expectNeverSaidDone()
    // 帯2：変わったのは自分の訂正でないと分かる文にし、今の内容を出す
    const now = server.now()
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${CHANGED}：${now.name}`)))
    expect(bannerText()).toContain(squeeze(shown))
    // 訂正の欄：「いまの内容」は別の職員の訂正の後の内容、自分の入力は残る
    expect(nowCell(label)).toContain(shown)
    expect(screen.getByLabelText('氏名')).toHaveProperty('value', '架空 三郎')
    // サーバーには、別の職員の訂正だけが残っている
    expect(server.corrections()).toHaveLength(1)
    expect(server.versions().map((v) => v.recordedBy.displayName)).toEqual(['架空 事務', '架空 看子'])
  })

  it('CR-2：住所・電話番号の変更が、別の職員の氏名の訂正の後で断られた：「訂正しました」「保存しました」を出さず、変わっていたことを出す', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' })
    await changeAddress('架空県架空市7-7')

    await refusedNotice()
    expectNeverSaidDone()
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${CHANGED}：架空　次郎`)))
    expect(screen.getByLabelText('住所')).toHaveProperty('value', '架空県架空市7-7')
    expect(server.now()).toMatchObject({ name: '架空　次郎', address: '架空県架空市1-2-3' })
  })

  it.each<[string, Partial<Demo>]>([
    ['性別', { sex: 'female' }],
    ['住所', { address: '架空県架空市9-9' }],
  ])('CR-3：別の職員が先に直したのが%s（帯2の氏名・カナ・生年月日は同じ）でも、断られたことを出し、「訂正しました」と出さない', async (_, patch) => {
    const server = await start()
    server.correctByColleague(patch)
    await correctIdentity({ 氏名: '架空 三郎' })

    await refusedNotice()
    expectNeverSaidDone()
    expect(bannerText()).toContain(squeeze('架空　太郎'))
    expect(server.now()).toMatchObject({ name: '架空　太郎', ...patch })
  })

  it('CR-4：自分が別のタブで先に直していた：この画面の訂正は断られたので、「訂正しました」と出さない', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' }, me)
    await correctIdentity({ 生年月日: '19810203' })

    await refusedNotice('架空 事務')
    expectNeverSaidDone()
    expect(nowCell('氏名')).toBe('架空　次郎')
    expect(server.now().birthDate).toBe('1980-01-01')
  })

  it('CR-5：別の職員の訂正の後の氏名が、自分の入力と同じでも、断られたのなら「訂正しました」と出さない', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　三郎', address: '架空県架空市9-9' })
    await correctIdentity({ 氏名: '架空 三郎' })

    await refusedNotice()
    expectNeverSaidDone()
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${CHANGED}：架空　三郎`)))
    expect(server.versions()).toHaveLength(2)
  })

  it('CR-6：断られた後の読み直しを待つ間も、読み直しが失敗したときも、「訂正しました」と出さない', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' })
    const hold = deferred()
    server.gate.read = async () => {
      await hold.promise
      return json({}, 500)
    }
    await correctIdentity({ 氏名: '架空 三郎' })
    expect(server.reads()).toBe(2) // 読み直しが始まっている
    expectNeverSaidDone()
    hold.resolve()
    await flush()
    await screen.findByText(/患者の基本情報を読み込めませんでした/)
    expectNeverSaidDone()
  })
})

describe('REQ-208（#1351）：訂正が受け付けられたときは、今までどおり知らせる', () => {
  it.each<[string, Input, string]>([
    ['氏名', { 氏名: '架空 三郎' }, '架空　三郎'],
    ['カナ', { カナ: 'カクウ サブロウ' }, '架空　太郎'],
    ['生年月日', { 生年月日: '19810203' }, '架空　太郎'],
  ])('CR-7：%sの訂正：帯2と札に「訂正しました」を出し、「変わっていました」とは出さない', async (label, input, name) => {
    const server = await start()
    await correctIdentity(input)
    await screen.findByText(new RegExp(`^訂正しました（${label}）。`))
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${DONE}：${name}`)))
    expect(everShown.has(CHANGED)).toBe(false)
    expect(server.versions()).toHaveLength(2)
  })

  it('CR-8：帯2の文が変わらない訂正（性別）と、住所の変更は、札に完了を出す', async () => {
    const server = await start()
    await correctIdentity({ 性別: '女' })
    await screen.findByText(/^訂正しました（性別）。/)
    await changeAddress('架空県架空市7-7')
    await screen.findByText('保存しました（住所・電話番号）。')
    expect(everShown.has(CHANGED)).toBe(false)
    expect(server.now()).toMatchObject({ sex: 'female', address: '架空県架空市7-7' })
  })
})

describe('REQ-208（#1351）：断られた後の移り変わり', () => {
  it('CR-9：断られた後に入れ直して受け付けられたら、そのとき初めて「訂正しました」と出す。送る版は、読み直した版', async () => {
    const server = await start()
    const theirs = server.correctByColleague({ name: '架空　次郎' })
    await correctIdentity({ 氏名: '架空 三郎' })
    await refusedNotice()
    expectNeverSaidDone()

    await sendIdentity()
    await screen.findByText(/^訂正しました（氏名）。/)
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${DONE}：架空　三郎`)))
    expect(bannerText()).not.toContain(CHANGED)
    expect(screen.queryByText(/先に基本情報を変えました/)).toBeNull()
    expect(server.corrections().map((c) => c.body?.expectedVersionId)).toEqual(['v-p-1-1', theirs.versionId])
  })

  it('CR-10：断られた後に［やめる］：別の職員の訂正の後の内容だけが残り、「訂正しました」と出ない', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' })
    await correctIdentity({ 氏名: '架空 三郎' })
    await refusedNotice()
    click('やめる')
    await flush()
    expect(screen.getByRole('heading', { name: /基本情報：架空　次郎/ })).toBeTruthy()
    expect(pageText()).not.toContain('三郎')
    expectNeverSaidDone()
    expect(server.corrections()).toHaveLength(1)
  })

  it('CR-11：応答が届かなかった訂正を確かめ直したら、届いていた（200）：「訂正しました」と出し、版は1つだけ増える。確かめ直すまでは出さない', async () => {
    const server = await start()
    server.gate.dropResponse = true
    await correctIdentity({ 氏名: '架空 三郎' })
    await screen.findByText(/保存できたかどうか確かめられませんでした/)
    expectNeverSaidDone()
    server.gate.dropResponse = false
    click('保存されたか確かめる')
    await screen.findByText(/^訂正しました（氏名）。/)
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${DONE}：架空　三郎`)))
    expect(server.versions()).toHaveLength(2)
  })

  it('CR-12：届かなかった訂正を確かめ直したら、別の職員が先に直していた（409）：「訂正しました」と出さない', async () => {
    const server = await start()
    server.gate.refuse = () => 'lost'
    await correctIdentity({ 氏名: '架空 三郎' })
    await screen.findByText(/保存できたかどうか確かめられませんでした/)
    server.gate.refuse = undefined
    server.correctByColleague({ name: '架空　次郎' })
    click('保存されたか確かめる')
    await refusedNotice()
    expectNeverSaidDone()
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${CHANGED}：架空　次郎`)))
  })
})

describe('REQ-208（#1351）：409 version-conflict でない断り', () => {
  // どの断りでも、その間に別の職員の訂正が入っていることにする（読み直す作りに変えても、自分の訂正として知らせないこと）
  it.each<[string, () => Response, RegExp]>([
    ['400（入力の誤り）', () => json({ status: 400, errors: { name: ['氏名に使えない文字があります'] } }, 400), /保存できませんでした。入力は残っています。/],
    ['403（権限がない）', () => problem(403, 'forbidden'), /この操作の権限がありません。/],
    ['404（患者が見えない）', () => problem(404, 'not-found'), /この患者の基本情報を保存できませんでした。/],
    ['409（知らない符号）', () => problem(409, 'something-else'), /保存できませんでした。/],
    ['500', () => json({}, 500), /保存できたかどうか確かめられませんでした。/],
  ])('CR-13：%s：失敗の文を出し、「訂正しました」と出さない', async (_, answer, text) => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' })
    server.gate.refuse = answer
    await correctIdentity({ 氏名: '架空 三郎' })
    await screen.findByText(text)
    expectNeverSaidDone()
    expect(server.versions()).toHaveLength(2)
  })
})

describe('HZ-007（#1351。帯2と札の知らせだけ）：応答が、別の患者を開いた後に届いた', () => {
  const nothingAboutTaro = () => {
    expect(bannerText()).toContain('0023457')
    expect(bannerText()).toContain(squeeze('試験　花子'))
    expect(pageText()).not.toMatch(/訂正しました|基本情報が変わっていました|先に基本情報を変えました|次郎|三郎/)
  }

  it.each([
    ['断られた', true],
    ['受け付けられた', false],
  ])('CR-14：%s応答が後から届いても、開いている患者に、前の患者の知らせも氏名も出さず、前の患者を読みにも行かない', async (_, refused) => {
    const server = await start()
    if (refused) server.correctByColleague({ name: '架空　次郎' })
    const hold = deferred()
    server.gate.holdWrite = hold.promise
    await correctIdentity({ 氏名: '架空 三郎' })
    await openPatient('23457', '試験　花子')
    const before = server.reads()
    hold.resolve()
    await flush()
    nothingAboutTaro()
    expect(server.reads()).toBe(before)
    expect(server.corrections('p-2')).toHaveLength(0)
  })

  it('CR-15：断られた後の読み直しの応答が後から届いても、開いている患者に、前の患者の知らせも氏名も出さない', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' })
    const hold = deferred()
    server.gate.read = async (id) => {
      if (id === 'p-1') await hold.promise
      return undefined
    }
    await correctIdentity({ 氏名: '架空 三郎' })
    expect(server.reads()).toBe(2)
    await openPatient('23457', '試験　花子')
    hold.resolve()
    await flush()
    nothingAboutTaro()
  })
})

async function addLink(refused = false) {
  click('同一人物の疑いの印を付ける')
  const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を付ける' })
  const input = within(dialog).getByLabelText('相手の患者ID')
  fireEvent.change(input, { target: { value: '23457' } })
  fireEvent.keyDown(input, { key: 'Enter' })
  await within(dialog).findByRole('table')
  fireEvent.change(within(dialog).getByLabelText('理由*'), { target: { value: '試験' } })
  click('印を付ける', dialog)
  await flush()
  await screen.findByText(refused ? /既に同一人物の疑いの印が付いています/ : /同一人物の疑いの印を付けました/)
}
async function removeLink() {
  click('印を外す')
  const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を外す' })
  fireEvent.change(within(dialog).getByLabelText('外す理由*'), { target: { value: '試験' } })
  click('印を外す', dialog)
  await flush()
  await screen.findByText(/同一人物の疑いの印を外しました/)
}

describe('REQ-208・UI-6-7（#1351）：訂正でない操作の後の読み直しで、別の職員の訂正に気づいた', () => {
  const others = async (server: Server, name: string) => {
    await waitFor(() => expect(bannerText()).toContain(squeeze(`${CHANGED}：${name}`)))
    expectNeverSaidDone()
    expect(server.corrections()).toHaveLength(0)
  }

  it('CR-16：同一人物の疑いの印を付けた・外した後：訂正していないので「訂正しました」と出さず、変わっていたことを出す', async () => {
    const server = await start()
    server.correctByColleague({ name: '架空　次郎' })
    await addLink()
    await others(server, '架空　次郎')
    server.correctByColleague({ name: '架空　四郎' })
    await removeLink()
    await others(server, '架空　四郎')
  })

  it('CR-17：印を付けるのが断られた（409 already-linked）後も同じ', async () => {
    const server = await start()
    const both = fetch as unknown as (url: string, init: RequestInit) => Promise<Response>
    await both('/api/patients/p-1/identity-links', { method: 'POST', body: JSON.stringify({ otherPatientId: 'p-2', reason: '試験：先に付けた' }) })
    server.correctByColleague({ name: '架空　次郎' })
    await addLink(true)
    await others(server, '架空　次郎')
  })

  it('CR-18：訂正の食い違いを確かめたと記録した後も同じ', async () => {
    const server = fakeServer()
    server.correctByColleague({ name: '架空　次郎' })
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openPatient('12340', '架空　次郎')
    server.correctByColleague({ name: '架空　四郎' })
    click('食い違いを確かめたと記録する')
    click('記録する', await screen.findByRole('dialog', { name: '食い違いを確かめたと記録する' }))
    await flush()
    await screen.findByText('確かめを記録しました。')
    await others(server, '架空　四郎')
  })
})

// 主な防御の試験（design-and-verification.md 3.5）：操作の順番を変えても、帯2の知らせが、最後に帯2の内容を変えた人と合う。
describe('REQ-208（#1351）：操作の順番を変えても、自分の訂正が受け付けられたときだけ「訂正しました」と出す', () => {
  type Op = 'accepted' | 'refused' | 'contactRefused' | 'link' | 'unlink'
  function order(seed: number): Op[] {
    // 線形合同法。種が同じなら同じ並びになる
    let s = seed
    const next = (n: number) => {
      s = (s * 1103515245 + 12345) % 2147483648
      return Math.floor((s / 2147483648) * n)
    }
    const all: Op[] = ['accepted', 'refused', 'contactRefused', 'link', 'unlink', 'accepted', 'refused', 'contactRefused', 'link', 'unlink']
    for (let i = all.length - 1; i > 0; i--) {
      const j = next(i + 1)
      const x = all[i] as Op
      all[i] = all[j] as Op
      all[j] = x
    }
    return all
  }

  it.each([1351, 208, 6007])('CR-19：種 %i', async (seed) => {
    const server = await start()
    const ops = order(seed)
    const done = new Map<Op, number>()
    let linked = false
    for (const [i, planned] of ops.entries()) {
      // 印は、付いていなければ付け、付いていれば外す（並びに関わらず、どの操作も実際に行う）
      const op: Op = planned === 'link' || planned === 'unlink' ? (linked ? 'unlink' : 'link') : planned
      const at = `種 ${seed}、${i + 1}番目まで：${ops.slice(0, i + 1).join('→')}`
      const versions = server.versions().length
      const theirs = `架空　他${'一二三四五六七八九十'[i]}`
      const mine = `架空　自${'一二三四五六七八九十'[i]}`
      if (op !== 'accepted') server.correctByColleague({ name: theirs })
      if (op === 'accepted' || op === 'refused') await correctIdentity({ 氏名: mine })
      else if (op === 'contactRefused') await changeAddress(`架空県架空市${i + 1}`)
      else if (op === 'link') await addLink()
      else await removeLink()
      if (op === 'link' || op === 'unlink') linked = !linked

      const own = op === 'accepted'
      const name = own ? mine : theirs
      await waitFor(() => expect(bannerText(), at).toContain(squeeze(`${own ? DONE : CHANGED}：${name}`)))
      expect(bannerText(), at).not.toContain(own ? CHANGED : DONE)
      if (own) await screen.findByText(/^訂正しました（氏名）。/)
      else expect(pageText(), at).not.toMatch(/訂正しました|保存しました/)
      // 1回の操作で増える版は1つだけ（受け付けられた自分の訂正か、別の職員の訂正）
      expect(server.versions(), at).toHaveLength(versions + 1)
      expect(server.now().name, at).toBe(name)
      if (op === 'refused' || op === 'contactRefused') {
        await refusedNotice()
        click('やめる')
        await flush()
      }
      done.set(op, (done.get(op) ?? 0) + 1)
    }
    expect([...done.keys()].sort()).toEqual(['accepted', 'contactRefused', 'link', 'refused', 'unlink'])
  })
})
