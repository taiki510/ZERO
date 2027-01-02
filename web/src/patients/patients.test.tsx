// 患者の画面（#87。docs/specs/patients-ui.md）を、偽のAPIで確かめる。APIの形は docs/specs/patients.md 5節。
// 患者の取り違え・二重登録に関わる流れ（patients-ui.md 12節の 1・2'・3・4・4'・6'・8・10）を、受入条件の番号つきで残す。
// 架空の患者だけを使う。氏名・カナは、サーバーの保存の形（空白は全角の空白1つ）で返す。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import type { PatientId } from './patientId'

type Row = {
  patientId: string
  patientNumber: string
  name: string
  nameKana: string
  birthDate: string
  sex: string
  postalCode: string | null
  address: string | null
  phone: string | null
}

const staff = { staffId: 's-1', displayName: '架空 事務' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

const taro: Row = {
  patientId: 'p-1',
  patientNumber: '12340',
  name: '架空　太郎',
  nameKana: 'カクウ　タロウ',
  birthDate: '1980-01-01',
  sex: 'male',
  postalCode: '1000001',
  address: '架空県架空市1-2-3',
  phone: '000-0000-0000',
}

const other: Row = { ...taro, patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', postalCode: '1000002', address: '架空県架空市5-6', phone: '000-1111-2222' }

type Options = {
  reasonRequired?: boolean
  registerResponses?: (() => Response | Promise<Response>)[]
  /** 患者の詳細の GET を止める・差し替える（n はその患者の何回目の GET か）。Promise を返すと、それが解けるまで応答しない。 */
  holdGet?: (patientId: string, n: number) => Promise<Response | undefined> | undefined
  /** 変更・訂正（demographics-versions）の POST を止める・差し替える。Promise を返すと、それが解けるまで応答しない。 */
  holdWrite?: (patientId: string) => Promise<Response | undefined> | undefined
}

/** 外から解ける約束（応答を止めておき、好きなときに流す）。 */
function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

/** 患者のAPIをまねる偽のサーバー。送られた要求を記録する。 */
function fakeServer(rows: Row[], options: Options = {}) {
  const calls: { method: string; url: string; body: Record<string, unknown> | null }[] = []
  const getCounts = new Map<string, number>()
  const identity = (r: Row) => ({
    patientId: r.patientId,
    patientNumber: r.patientNumber,
    name: r.name,
    nameKana: r.nameKana,
    birthDate: r.birthDate,
    age: 46,
    sex: r.sex,
    hasSameKana: rows.some((x) => x !== r && x.nameKana === r.nameKana),
    hasActiveIdentityLink: false,
  })
  const detail = (r: Row) => ({
    ...identity(r),
    demographicsVersion: { versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
    postalCode: r.postalCode,
    address: r.address,
    phone: r.phone,
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: staff,
    identityLinks: [],
    pendingCorrectionReview: false,
    visitInfoAvailable: false,
    lastVisitDate: null,
    versions: [
      {
        versionId: `v-${r.patientId}`,
        version: 1,
        changeKind: 'registration',
        name: r.name,
        nameKana: r.nameKana,
        birthDate: r.birthDate,
        sex: r.sex,
        postalCode: r.postalCode,
        address: r.address,
        phone: r.phone,
        changedFields: [],
        reason: null,
        recordedAt: '2026-12-01T00:00:00Z',
        recordedBy: staff,
        duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] },
      },
    ],
    identityLinkHistory: [],
  })
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/patients/search') {
      const b = body ?? {}
      if (b.patientNumber === '12341') return json({ type: 'x', status: 400, errors: { patientNumber: ['患者IDに誤りがあります。もう一度確かめてください'] } }, 400)
      const found = rows.filter(
        (r) =>
          (b.patientNumber === undefined || Number(b.patientNumber) === Number(r.patientNumber)) &&
          (b.nameKanaPrefix === undefined || r.nameKana.replaceAll(' ', '').startsWith(String(b.nameKanaPrefix).replaceAll(' ', ''))) &&
          (b.nameKanaExact === undefined || r.nameKana.replaceAll('　', ' ') === String(b.nameKanaExact).replaceAll('　', ' ')) &&
          (b.birthDate === undefined || r.birthDate === b.birthDate),
      )
      return json({ results: found.map(identity), truncated: false })
    }
    if (url === '/api/patients' && method === 'POST') {
      const next = options.registerResponses?.shift()
      if (next) return next()
      return json({ patientId: 'p-new', patientNumber: '99', demographicsVersionId: 'v-new', demographicsVersion: 1 }, 201)
    }
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET') {
      const n = (getCounts.get(m[1]) ?? 0) + 1
      getCounts.set(m[1], n)
      const held = options.holdGet?.(m[1], n)
      if (held) {
        const replaced = await held
        if (replaced) return replaced
      }
      const params = new URLSearchParams(m[2].split('?')[1] ?? '')
      if (options.reasonRequired && !params.has('accessReason')) return problem(403, 'access-reason-required')
      const r = rows.find((x) => x.patientId === m[1]) ?? (m[1] === 'p-new' ? { ...taro, patientId: 'p-new', patientNumber: '99' } : undefined)
      return r ? json(detail(r)) : json({}, 404)
    }
    if (m && m[2] === '/demographics-versions') {
      const held = options.holdWrite?.(m[1])
      if (held) {
        const replaced = await held
        if (replaced) return replaced
      }
      return json({ patientId: m[1], demographicsVersion: { versionId: 'v-2', version: 2 }, sameKanaAndBirthDatePatientCount: null }, 201)
    }
    if (m && m[2] === '/identity-links') return json({ linkId: 'l-1' }, 201)
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return calls
}

const session: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}

function renderWorkspace(permissions = session.permissions) {
  render(<Workspace session={{ ...session, permissions }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const banner = () => screen.getByRole('region', { name: '開いている患者' })
const nav = (name: RegExp | string) => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name }))

async function searchById(id: string) {
  nav(/患者を探す/)
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: id } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
}

function fillRegistration(values: { name?: string; kana?: string; birth?: string; postal?: string; address?: string; phone?: string } = {}) {
  fireEvent.change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), { target: { value: values.name ?? '架空 太郎' } })
  fireEvent.change(screen.getByLabelText('氏名（カナ）*'), { target: { value: values.kana ?? 'かくう たろう' } })
  fireEvent.blur(screen.getByLabelText('氏名（カナ）*'))
  fireEvent.change(screen.getByLabelText('生年月日*'), { target: { value: values.birth ?? '19800101' } })
  fireEvent.click(screen.getByRole('radio', { name: '男' }))
  fireEvent.change(screen.getByLabelText('郵便番号'), { target: { value: values.postal ?? '1000001' } })
  fireEvent.change(screen.getByLabelText('住所'), { target: { value: values.address ?? '架空県架空市9-9' } })
  fireEvent.change(screen.getByLabelText('電話番号'), { target: { value: values.phone ?? '000-9999-9999' } })
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('画面A：患者を探す（REQ-203、NFR-027 の5・6）', () => {
  it('REQ-203-1・NFR-027-6：患者IDで1件だけ出ても自動では開かず、行にフォーカスを置き、Enter で開く', async () => {
    const calls = fakeServer([taro, other])
    renderWorkspace()
    await searchById('１２３４０')

    const row = await screen.findByRole('row', { name: /患者ID 0012340/ })
    expect(document.activeElement).toBe(row)
    expect(calls.some((c) => c.url.startsWith('/api/patients/p-1'))).toBe(false)
    expect(row.textContent).toContain('1980/01/01（満46歳）')
    expect(row.textContent).toContain('同じ読みの患者あり')

    fireEvent.keyDown(row, { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    expect(banner().textContent).toContain('0012340')
    expect(calls.find((c) => c.url.startsWith('/api/patients/p-1'))?.url).toContain('include=versions%2CidentityLinkHistory')
  })

  it('REQ-203-1：検査用の数字が合わない患者IDは、該当なしと分けてサーバーの文を出す', async () => {
    fakeServer([taro])
    renderWorkspace()
    await searchById('12341')

    expect(await screen.findByText('患者IDに誤りがあります。もう一度確かめてください')).toBeTruthy()
    expect(screen.queryByText(/条件に合う患者はいません/)).toBeNull()
  })

  it('REQ-203-2：カナをひらがなで入れても、カタカナに直して欄に見せてから探す', async () => {
    const calls = fakeServer([taro])
    renderWorkspace()
    nav(/患者を探す/)
    const kana = screen.getByLabelText('カナ（先頭から）') as HTMLInputElement
    fireEvent.change(kana, { target: { value: 'かくう' } })
    fireEvent.blur(kana)
    expect(kana.value).toBe('カクウ')
    fireEvent.click(screen.getByRole('button', { name: '探す' }))

    await screen.findByRole('row', { name: /患者ID 0012340/ })
    expect(calls.find((c) => c.url === '/api/patients/search')?.body).toEqual({ nameKanaPrefix: 'カクウ' })
  })

  it('通信の失敗は「該当なし」と同じ見た目にしない（UI-6-10）', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => (String(input).includes('count') ? json({ count: 0 }) : Promise.reject(new TypeError('offline')))))
    renderWorkspace()
    await searchById('12340')

    expect((await screen.findByRole('alert')).textContent).toContain('探せませんでした')
    expect(screen.queryByText(/条件に合う患者はいません/)).toBeNull()
  })
})

describe('開く理由を選ぶ段（patients-ui.md 2.2節）', () => {
  it('理由を選ぶまで［開く］を押せず、［やめる］なら開かない。選んだ理由は読み直しでも同じに渡し、もう一度聞かない', async () => {
    const calls = fakeServer([taro], { reasonRequired: true })
    renderWorkspace()
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })

    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    const open = within(dialog).getByRole('button', { name: '開く' }) as HTMLButtonElement
    expect(open.disabled).toBe(true)
    expect(within(dialog).queryByRole('textbox')).toBeNull()
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(banner().textContent).toContain('患者を開いていません')

    fireEvent.keyDown(screen.getByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    const again = await screen.findByRole('dialog')
    fireEvent.click(within(again).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(again).getByRole('button', { name: '開く' }))
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })

    // 住所の変更の後の読み直しでも、同じ理由を渡す（理由の段は出ない）。
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県架空市7-7' } })
    fireEvent.click(screen.getByRole('button', { name: '保存する' }))
    await screen.findByText(/保存しました（住所・電話番号）/)
    const reads = calls.filter((c) => c.method === 'GET' && c.url.startsWith('/api/patients/p-1'))
    expect(reads.at(-1)?.url).toContain('accessReason=other')
    expect(screen.queryByRole('dialog')).toBeNull()
  })
})

describe('画面B：新しい患者の登録（REQ-201、REQ-202）', () => {
  it('REQ-201-3：必ず入れる欄が空なら送らず、欄の近くに直し方を出し、最初の誤りの欄にフォーカスを移す', async () => {
    const calls = fakeServer([])
    renderWorkspace()
    nav('新しい患者を登録する')
    expect(banner().textContent).toContain('新しい患者を登録しています')
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))

    expect(screen.getByText('氏名を入れてください')).toBeTruthy()
    expect(screen.getByText('性別を選んでください')).toBeTruthy()
    expect(document.activeElement).toBe(screen.getByLabelText('氏名（漢字またはアルファベット）*'))
    expect(calls.some((c) => c.url === '/api/patients')).toBe(false)
  })

  it('REQ-202-1・4：候補があれば「まだ登録していません」の段を出し、Enter では別人として登録しない。別人として登録するときは見せた候補をすべて送る', async () => {
    const candidates = [taro, other].map((r) => ({ ...r, age: 46, hasActiveIdentityLink: false, lastVisitDate: null }))
    const calls = fakeServer([taro, other], {
      registerResponses: [() => problem(409, 'duplicate-candidates', { candidates, truncated: false, visitInfoAvailable: false })],
    })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))

    const heading = await screen.findByRole('heading', { name: /まだ登録していません/ })
    expect(document.activeElement).toBe(heading)
    fireEvent.keyDown(heading, { key: 'Enter' })
    expect(calls.filter((c) => c.url === '/api/patients').length).toBe(1)
    expect(screen.getByRole('button', { name: '患者ID 0012340 を開いて確かめる（まだ登録しません）' })).toBeTruthy()
    expect(screen.getByRole('button', { name: '患者ID 0012357 を開いて確かめる（まだ登録しません）' })).toBeTruthy()
    expect(screen.getAllByText('受付の記録なし').length).toBe(2)

    fireEvent.click(screen.getByRole('button', { name: '別人として登録する' }))
    await screen.findByText(/登録しました。患者ID/)
    const sends = calls.filter((c) => c.url === '/api/patients')
    expect(sends[1].body?.duplicateDecision).toEqual({ kind: 'register_as_distinct', candidatePatientIds: ['p-1', 'p-2'] })
    expect(sends[1].body?.requestId).toBe(sends[0].body?.requestId)
    expect(sends[0].body?.nameKana).toBe('カクウ タロウ')
  })

  it('REQ-202（臨床安全の必須1）：候補を開いて確かめる段で違う項目を文字で示し、決めるまで連絡先を変えさせない。別の人なら B2 に戻る', async () => {
    const candidates = [{ ...other, age: 46, hasActiveIdentityLink: false, lastVisitDate: null }]
    fakeServer([other], { registerResponses: [() => problem(409, 'duplicate-candidates', { candidates, truncated: false, visitInfoAvailable: false })] })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))
    fireEvent.click(await screen.findByRole('button', { name: '患者ID 0012357 を開いて確かめる（まだ登録しません）' }))

    const panel = await screen.findByRole('region', { name: /登録の途中です/ })
    expect(within(panel).getAllByText('違う').length).toBeGreaterThanOrEqual(3)
    expect((screen.getByRole('button', { name: '住所・電話番号を変更する' }) as HTMLButtonElement).disabled).toBe(true)
    expect(screen.getByText('先に、同じ人かどうかを決めてください。')).toBeTruthy()

    fireEvent.click(within(panel).getByRole('button', { name: '別の人だった：登録に戻る' }))
    await screen.findByRole('heading', { name: /まだ登録していません/ })
    expect(screen.getByText('開いて確かめた：別の人')).toBeTruthy()
    expect(banner().textContent).toContain('新しい患者を登録しています')
    // 別人と決めた候補の氏名を、帯2の切り替えの知らせに残さない（画面のレビューの必須2。UI-3-7）。
    expect(banner().textContent).not.toContain('患者を切り替えました')
    expect(banner().textContent).not.toContain('架空　太朗')
  })

  it('REQ-202（臨床安全の必須2）：結果が分からないときは入力を変えさせず、同じ requestId・同じ内容で送り直す', async () => {
    const calls = fakeServer([], { registerResponses: [() => Promise.reject(new TypeError('offline')), () => problem(503, 'commit-outcome-unknown')] })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration({ kana: 'カクウ ハナコ' })
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))

    await screen.findByText(/登録できたかどうか確かめられませんでした/)
    expect(screen.getByLabelText('氏名（漢字またはアルファベット）*').matches(':disabled')).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: '登録されたか確かめる' }))
    await screen.findByRole('button', { name: '登録されたか確かめる' })
    fireEvent.click(screen.getByRole('button', { name: '登録されたか確かめる' }))
    await screen.findByText(/登録しました。患者ID/)

    const sends = calls.filter((c) => c.url === '/api/patients')
    expect(sends).toHaveLength(3)
    expect(new Set(sends.map((s) => JSON.stringify(s.body))).size).toBe(1)
  })

  it('REQ-202（臨床安全の必須2の b）：409 request-id-reused では新しい識別子で送り直す操作を置かず、先に登録された患者を開く案内を出す', async () => {
    fakeServer([], { registerResponses: [() => problem(409, 'request-id-reused', { registeredPatient: { patientId: 'p-new', patientNumber: '99' } })] })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))

    await screen.findByText(/既に患者が登録されています（患者ID 0000099）/)
    expect(screen.queryByRole('button', { name: '登録する' })).toBeNull()
    expect(screen.getByRole('button', { name: '患者ID 0000099 を開く' })).toBeTruthy()
  })

  it('REQ-201（画面の確認の必須1）：errors のない 400 でも「登録できませんでした」を role="alert" で出し、入力を残す', async () => {
    const calls = fakeServer([], {
      registerResponses: [() => json({ type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1', title: '要求を受け付けられませんでした', status: 400 }, 400)],
    })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('登録できませんでした。入力は残っています。')
    expect((screen.getByLabelText('氏名（漢字またはアルファベット）*') as HTMLInputElement).value).toBe('架空 太郎')
    expect(screen.getByRole('button', { name: '登録する' })).toBeTruthy()
    expect(calls.filter((c) => c.url === '/api/patients')).toHaveLength(1)
  })

  it('REQ-201：欄の誤りのある 400 では、欄の近くに文を出し、書式の上には重ねて出さない', async () => {
    fakeServer([], { registerResponses: [() => json({ type: 'x', title: 'x', status: 400, errors: { phone: ['電話番号は数字とハイフンで入れてください'] } }, 400)] })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))

    expect(await screen.findByText('電話番号は数字とハイフンで入れてください')).toBeTruthy()
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('入力のある登録の画面を離れるときは確かめ、既定は「この画面に残る」', async () => {
    fakeServer([])
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    nav(/患者を探す/)

    const dialog = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect((screen.getByLabelText('氏名（漢字またはアルファベット）*') as HTMLInputElement).value).toBe('架空 太郎')
  })
})

describe('画面D・E：変更と訂正（REQ-208 の1・2）', () => {
  async function openTaro() {
    const calls = fakeServer([taro])
    renderWorkspace()
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    return calls
  }

  it('REQ-208-1：住所の変更は、識別の4項目を読んだ値のまま送り、開いたときの版を含める', async () => {
    const calls = await openTaro()
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県架空市7-7' } })
    fireEvent.click(screen.getByRole('button', { name: '保存する' }))
    await screen.findByText(/保存しました（住所・電話番号）/)

    expect(calls.find((c) => c.url.endsWith('/demographics-versions'))?.body).toEqual({
      expectedVersionId: 'v-p-1',
      name: '架空　太郎',
      nameKana: 'カクウ　タロウ',
      birthDate: '1980-01-01',
      sex: 'male',
      postalCode: '1000001',
      address: '架空県架空市7-7',
      phone: '000-0000-0000',
      reason: null,
    })
  })

  it('REQ-208-2（画面のレビューの必須1）：保存の形のカナ（全角の空白）に触れなければ「変更あり」にせず、理由だけでは進めない。氏名だけ直せば E2 と完了の文は氏名だけ', async () => {
    // サーバーは氏名・カナの空白を全角の空白1つにして保存する（taro もその形）。
    const calls = fakeServer([taro])
    renderWorkspace()
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    fireEvent.click(screen.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }))
    const kana = screen.getByLabelText('カナ')
    fireEvent.blur(kana)
    fireEvent.change(screen.getByLabelText('訂正の理由*'), { target: { value: '確かめ' } })

    expect(screen.queryByText('変更あり')).toBeNull()
    expect(screen.getByText('変えた項目がありません。')).toBeTruthy()
    expect((screen.getByRole('button', { name: '訂正の内容を確かめる' }) as HTMLButtonElement).disabled).toBe(true)

    // 半角の空白で入れ直しても、空白の種類の違いは変更にしない。
    fireEvent.change(kana, { target: { value: 'カクウ タロウ' } })
    fireEvent.change(screen.getByLabelText('氏名'), { target: { value: '架空 大郎' } })
    expect(screen.getAllByText('変更あり')).toHaveLength(1)
    fireEvent.click(screen.getByRole('button', { name: '訂正の内容を確かめる' }))
    const dialog = await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' })
    expect(within(dialog).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['氏名：架空　太郎 → 架空　大郎'])
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正する' }))
    await screen.findByText(/訂正しました（氏名）。/)

    const body = calls.find((c) => c.url.endsWith('/demographics-versions'))?.body
    expect(body).toMatchObject({ name: '架空　大郎', nameKana: 'カクウ　タロウ' })
    // カナ・生年月日を変えていないので、同じカナ・生年月日の検索はしない。
    expect(calls.filter((c) => c.url === '/api/patients/search')).toHaveLength(1)
  })

  it('REQ-208-2：氏名の訂正は理由が空だと進めず、確かめの最初のフォーカスは［やめる］。連絡先の3項目は読んだ値のまま送る', async () => {
    const calls = await openTaro()
    fireEvent.click(screen.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }))
    fireEvent.change(screen.getByLabelText('氏名'), { target: { value: '架空 大郎' } })
    const next = screen.getByRole('button', { name: '訂正の内容を確かめる' }) as HTMLButtonElement
    expect(next.disabled).toBe(true)
    expect(screen.getByText('訂正の理由を入れてください。')).toBeTruthy()
    fireEvent.change(screen.getByLabelText('訂正の理由*'), { target: { value: '登録時の漢字の誤り' } })
    fireEvent.click(next)

    const dialog = await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' })
    expect(dialog.textContent).toContain('氏名：架空　太郎 → 架空　大郎')
    expect(dialog.textContent).toContain('患者ID 0012340')
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正する' }))
    await screen.findByText(/訂正しました（氏名）/)

    const body = calls.find((c) => c.url.endsWith('/demographics-versions'))?.body
    expect(body).toMatchObject({ name: '架空　大郎', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '000-0000-0000', reason: '登録時の漢字の誤り' })
  })
})

describe('画面D・E：断られた後の読み直しも失敗した（#1351。REQ-208、UI-6-7。画面Cが閉じても、断られたことを残す）', () => {
  const conflict = () => problem(409, 'version-conflict', { versionId: 'v-other', version: 2, changeKind: 'contact_update', recordedAt: '2026-12-28T01:15:00Z', recordedBy: { staffId: 's-2', displayName: '架空 看子' } })
  const flush = async () => {
    for (let i = 0; i < 3; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 0))))
  }
  const said = () => screen.queryByText(/先に基本情報を変えた|基本情報を変えています|保存していません/)

  /** 太郎を開き、住所の変更か氏名の訂正を送る。書き込みには writes を順に返す。2回目からの詳細の読みは reread を返す。 */
  async function send(mode: 'contact' | 'identity', writes: (() => Response)[], reread: () => Promise<Response | undefined>) {
    fakeServer([taro, other], {
      holdWrite: () => Promise.resolve(writes.shift()?.()),
      holdGet: (id, n) => (id === 'p-1' && n === 2 ? reread() : undefined),
    })
    renderWorkspace()
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    if (mode === 'contact') {
      fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
      fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県架空市7-7' } })
      fireEvent.click(screen.getByRole('button', { name: '保存する' }))
    } else {
      fireEvent.click(screen.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }))
      fireEvent.change(screen.getByLabelText('氏名'), { target: { value: '架空 大郎' } })
      fireEvent.change(screen.getByLabelText('訂正の理由*'), { target: { value: '試験' } })
      fireEvent.click(screen.getByRole('button', { name: '訂正の内容を確かめる' }))
      fireEvent.click(within(await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' })).getByRole('button', { name: '訂正する' }))
    }
    await flush()
  }

  it.each([
    ['住所の変更', '500', 'contact', () => Promise.resolve(json({}, 500))],
    ['氏名の訂正', '500', 'identity', () => Promise.resolve(json({}, 500))],
    ['氏名の訂正', '通信の失敗', 'identity', () => Promise.reject(new TypeError('Failed to fetch'))],
    ['氏名の訂正', '404', 'identity', () => Promise.resolve(problem(404, 'not-found'))],
  ] as const)('%sが断られ、読み直しも失敗した（%s）：誰が先に変えたかと、入力した内容を保存していないことを、読めなかったことと一緒に出す。患者を開き直したら消す', async (_, _why, mode, reread) => {
    await send(mode, [conflict], reread)
    const notice = await screen.findByText(/^架空 看子が先に基本情報を変えたため（.*）、入力した内容は保存していません。/)
    expect(notice.textContent).toMatch(/(患者の基本情報を読み込めませんでした|この患者を開けませんでした)。/)
    expect(screen.queryByRole('heading', { name: /基本情報：/ })).toBeNull()
    expect(document.body.textContent).not.toMatch(/訂正しました|保存しました|太郎|大郎/)

    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    expect(said()).toBeNull()
  })

  it('結果が分からない後の確かめ直しで断られ、読み直しも失敗した：最初の送信が届いていたかもしれないので、「保存していません」と言い切らない', async () => {
    await send('identity', [() => json({}, 500), conflict], () => Promise.resolve(json({}, 500)))
    fireEvent.click(await screen.findByRole('button', { name: '保存されたか確かめる' }))
    const notice = await screen.findByText(/^架空 看子が基本情報を変えています（.*）。入力した内容が保存されたかどうかは、確かめられませんでした。患者の基本情報を読み込めませんでした。/)
    expect(notice.textContent).not.toContain('保存していません')
  })

  it.each([
    ['氏名の訂正', 'identity', /^訂正しました（氏名）。患者の基本情報を読み込めませんでした。/],
    ['住所の変更', 'contact', /^保存しました（住所・電話番号）。患者の基本情報を読み込めませんでした。/],
  ] as const)('%sが受け付けられた後の読み直しが失敗した：保存できたことを、読めなかったことと一緒に出す。断られたとは出さない（#1391）', async (_, mode, text) => {
    await send(mode, [], () => Promise.resolve(json({}, 500)))
    await screen.findByText(text)
    expect(said()).toBeNull()
  })

  it('HZ-007：断られた後の読み直しの失敗が、別の患者を開いた後に届いた：開いている患者を閉じず、前の患者の断りを出さない', async () => {
    const gate = deferred<Response | undefined>()
    await send('identity', [conflict], () => gate.promise)
    nav(/患者を探す/)
    fireEvent.click(screen.getByRole('button', { name: '入力を捨てて移る' }))
    await searchById('12357')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太朗/ })
    gate.resolve(json({}, 500))
    await flush()
    expect(screen.getByRole('heading', { name: /基本情報：架空　太朗/ })).toBeTruthy()
    expect(said()).toBeNull()
    expect(screen.queryByText(/読み込めませんでした/)).toBeNull()
  })
})

describe('画面F：同一人物の疑いの印（REQ-209 の1・7）', () => {
  it('REQ-209-1：相手を表示するまで［印を付ける］を押せず、相手の患者IDを変えると表を消す。送る相手は検索の結果の行', async () => {
    const calls = fakeServer([taro, other])
    renderWorkspace()
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    fireEvent.click(await screen.findByRole('button', { name: '同一人物の疑いの印を付ける' }))

    const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を付ける' })
    const add = within(dialog).getByRole('button', { name: '印を付ける' }) as HTMLButtonElement
    const input = within(dialog).getByLabelText('相手の患者ID')
    fireEvent.change(input, { target: { value: '12340' } })
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(await within(dialog).findByText('開いている患者と同じ患者IDです。')).toBeTruthy()

    fireEvent.change(input, { target: { value: '12357' } })
    fireEvent.keyDown(input, { key: 'Enter' })
    await within(dialog).findByText('架空 太朗')
    fireEvent.change(within(dialog).getByLabelText('理由*'), { target: { value: '受付で同じ人が別の診察券を持っていた' } })
    expect(add.disabled).toBe(false)
    fireEvent.change(input, { target: { value: '1235' } })
    expect(within(dialog).queryByText('架空 太朗')).toBeNull()
    expect(add.disabled).toBe(true)

    fireEvent.change(input, { target: { value: '12357' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '表示する' }))
    await within(dialog).findByText('架空 太朗')
    await act(async () => {
      fireEvent.click(add)
    })
    await screen.findByText(/同一人物の疑いの印を付けました（相手：患者ID 0012357）/)
    expect(calls.find((c) => c.url.endsWith('/identity-links'))?.body).toEqual({ otherPatientId: 'p-2', reason: '受付で同じ人が別の診察券を持っていた' })
  })
})

describe('患者の取り違え：遅れて届いた応答（コード・臨床安全のレビューの必須1。patients-ui.md 2.2節）', () => {
  async function openTaroAndLink() {
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    // 印を付けると、画面Cを読み直す（1人目（p-1）の2回目の GET。これを止めておく）。
    fireEvent.click(screen.getByRole('button', { name: '同一人物の疑いの印を付ける' }))
    const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を付ける' })
    const input = within(dialog).getByLabelText('相手の患者ID')
    fireEvent.change(input, { target: { value: '12357' } })
    fireEvent.keyDown(input, { key: 'Enter' })
    await within(dialog).findByText('架空 太朗')
    fireEvent.change(within(dialog).getByLabelText('理由*'), { target: { value: '試験' } })
    await act(async () => {
      fireEvent.click(within(dialog).getByRole('button', { name: '印を付ける' }))
    })
  }

  async function openJiro() {
    await searchById('12357')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太朗/ })
  }

  async function flush() {
    await act(async () => {
      await new Promise((r) => setTimeout(r, 0))
    })
  }

  function expectJiroOpen() {
    expect(screen.queryByRole('heading', { name: /基本情報：架空　太郎/ })).toBeNull()
    expect(screen.getByRole('heading', { name: /基本情報：架空　太朗/ })).toBeTruthy()
    expect(banner().textContent).toContain('0012357')
    expect(banner().textContent).not.toContain('0012340')
  }

  it('前の患者の読み直しが、別の患者を開いた後に届いても、帯2と画面Cは後から開いた患者のまま', async () => {
    const gate = deferred<Response | undefined>()
    fakeServer([taro, other], { holdGet: (id, n) => (id === 'p-1' && n === 2 ? gate.promise : undefined) })
    renderWorkspace()
    await openTaroAndLink()
    await openJiro()

    gate.resolve(undefined)
    await flush()
    expectJiroOpen()
  })

  it('前の患者の読み直しが、別の患者を開いた後に失敗で届いても、後から開いた患者を閉じない', async () => {
    const gate = deferred<Response | undefined>()
    fakeServer([taro, other], { holdGet: (id, n) => (id === 'p-1' && n === 2 ? gate.promise : undefined) })
    renderWorkspace()
    await openTaroAndLink()
    await openJiro()

    gate.resolve(json({}, 500))
    await flush()
    expectJiroOpen()
    expect(screen.queryByText(/読み込めませんでした/)).toBeNull()
  })

  it('ロックを解いた後の読み直しが、別の患者を開いた後に届いても、後から開いた患者のまま', async () => {
    const gate = deferred<Response | undefined>()
    fakeServer([taro, other], { holdGet: (id, n) => (id === 'p-1' && n === 1 ? gate.promise : undefined) })
    render(<Workspace session={session} patient={{ patientId: 'p-1' as PatientId, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await openJiro()

    gate.resolve(undefined)
    await flush()
    expectJiroOpen()
  })

  it('続けて2人を開いたとき、先に頼んだ患者の応答が後から届いても、後に頼んだ患者が開く', async () => {
    const gate = deferred<Response | undefined>()
    fakeServer([taro, other], { holdGet: (id, n) => (id === 'p-1' && n === 1 ? gate.promise : undefined) })
    renderWorkspace()
    nav(/患者を探す/)
    fireEvent.change(screen.getByLabelText('カナ（先頭から）'), { target: { value: 'カクウ' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    fireEvent.keyDown(screen.getByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太朗/ })

    gate.resolve(undefined)
    await flush()
    expectJiroOpen()
  })

  // コードのレビュー（25e9dc4）の必須1：書き込み（POST）の応答を待つ間に別の患者を開き、その後に前の患者の reload が呼ばれる経路。
  async function saveTaroAddressHeldThenOpenJiro(gate: { promise: Promise<Response | undefined> }) {
    const calls = fakeServer([taro, other], { holdWrite: (id) => (id === 'p-1' ? gate.promise : undefined) })
    renderWorkspace()
    await searchById('12340')
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県架空市7-7' } })
    fireEvent.click(screen.getByRole('button', { name: '保存する' }))
    await flush()
    expect(calls.some((c) => c.method === 'POST' && c.url === '/api/patients/p-1/demographics-versions')).toBe(true)
    // 応答が届く前に［患者を探す］へ移る。保存していない入力の確かめが出たら［入力を捨てて移る］。
    nav(/患者を探す/)
    const leave = screen.queryByRole('button', { name: '入力を捨てて移る' })
    if (leave !== null) fireEvent.click(leave)
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12357' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    await screen.findByRole('heading', { name: /基本情報：架空　太朗/ })
    return calls
  }

  it('住所の変更の保存の応答が、別の患者を開いた後に届いても、帯2と画面Cは後から開いた患者のままで、前の患者を読みにも行かない', async () => {
    const gate = deferred<Response | undefined>()
    const calls = await saveTaroAddressHeldThenOpenJiro(gate)
    const taroGets = () => calls.filter((c) => c.method === 'GET' && c.url.startsWith('/api/patients/p-1')).length
    const before = taroGets()

    gate.resolve(undefined)
    await flush()
    await flush()
    expectJiroOpen()
    expect(taroGets()).toBe(before)
  })

  it('保存が版の食い違い（409）で返り、その応答が別の患者を開いた後に届いても、後から開いた患者のまま', async () => {
    const gate = deferred<Response | undefined>()
    await saveTaroAddressHeldThenOpenJiro(gate)

    gate.resolve(problem(409, 'version-conflict'))
    await flush()
    await flush()
    expectJiroOpen()
  })
})

describe('行き先の列と権限（REQ-701、patients-ui.md 2.3節）', () => {
  it('権限のない行き先は出さない。確かめ待ちの件数は0件でも「（0件）」と出す', async () => {
    fakeServer([])
    renderWorkspace(['patient.basic.read'])
    const navigation = screen.getByRole('navigation', { name: '業務の行き先' })
    expect(within(navigation).queryByRole('button', { name: '新しい患者を登録する' })).toBeNull()
    expect(within(navigation).queryByRole('button', { name: /訂正の確かめ待ち/ })).toBeNull()

    cleanup()
    fakeServer([])
    renderWorkspace()
    expect(await screen.findByRole('button', { name: '訂正の確かめ待ち（0件）' })).toBeTruthy()
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：患者の登録の途中（候補の見比べ・送っている間・結果不明）で、ブラウザの確かめが出る。登録し終えたら出ない', () => {
  const start = (responses: (() => Response | Promise<Response>)[], rows: Row[] = []) => {
    fakeServer(rows, { registerResponses: responses })
    renderWorkspace()
    nav('新しい患者を登録する')
    fillRegistration()
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))
  }

  it('候補を開いて同じ人かを見比べている間（患者の画面を開いていても、登録の入力が残っている）', async () => {
    const candidates = [{ ...other, age: 46, hasActiveIdentityLink: false, lastVisitDate: null }]
    start([() => problem(409, 'duplicate-candidates', { candidates, truncated: false, visitInfoAvailable: false })], [other])
    const compare = await screen.findByRole('button', { name: '患者ID 0012357 を開いて確かめる（まだ登録しません）' })
    await expectAsks('候補の一覧が出ている間')
    fireEvent.click(compare)
    await screen.findByRole('region', { name: /登録の途中です/ })
    await expectAsks('候補を開いて見比べている間')
  })

  it('送っている間と、登録できたか分からない間は出る。確かめ直して登録し終えたら出ない', async () => {
    const sent = deferred<Response>()
    start([() => sent.promise])
    await expectAsks('登録を送っている間')
    await act(async () => sent.resolve(problem(503, 'commit-outcome-unknown')))
    const again = await screen.findByRole('button', { name: '登録されたか確かめる' })
    await expectAsks('登録の結果不明')
    fireEvent.click(again)
    await screen.findByText(/登録しました。患者ID/)
    await expectNoAsk('登録し終えた後')
  })
})
