// #88（開いている患者の常時表示と、取り違えの防止。リスクA）の受入テスト：業務画面の枠（Workspace）で、
// 架空の患者を2人以上開き替える流れ。実装より先に書いた（実装前の受入テスト）。
// 設計：docs/specs/ui-guidelines.md 3節（UI-3-6〜3-8）、docs/specs/patients-ui.md 2.2節・3節、docs/specs/visit-flow.md 14.6節。
// 範囲：REQ-204 の3・4（画面の側）、NFR-027 の1・4（画面の側）。サーバーが患者IDの食い違いを拒む部分
// （REQ-204 の4、NFR-027 の2・3）は、記録のAPI（#245）ができてから、そちらの受入テストで確かめる。
// 架空の患者だけを使う。偽のAPIは、patients.test.tsx と同じ形（docs/specs/patients.md 5節）。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

type Row = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; address: string }

const staff = { staffId: 's-1', displayName: '架空 事務' }

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const taro: Row = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', sex: 'male', address: '架空県架空市1-2-3' }
const jiro: Row = { patientId: 'p-2', patientNumber: '12357', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1975-05-05', sex: 'male', address: '架空県架空市5-6' }
// 太郎と同じ読み・別人（同姓同名）。
const taro2: Row = { patientId: 'p-3', patientNumber: '12365', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1990-09-09', sex: 'male', address: '架空県架空市7-8' }

type Options = {
  reasonRequired?: boolean
  /** 同一人物の疑いの印（患者ID → 相手の行） */
  links?: Record<string, Row>
  /** 失敗させる患者ID（その患者の GET を 404 にする） */
  missing?: string[]
}

function fakeServer(rows: Row[], options: Options = {}) {
  const calls: { method: string; url: string; body: Record<string, unknown> | null }[] = []
  const identity = (r: Row) => ({
    patientId: r.patientId,
    patientNumber: r.patientNumber,
    name: r.name,
    nameKana: r.nameKana,
    birthDate: r.birthDate,
    age: 46,
    sex: r.sex,
    hasSameKana: rows.some((x) => x !== r && x.nameKana === r.nameKana),
    hasActiveIdentityLink: options.links?.[r.patientId] !== undefined,
  })
  const detail = (r: Row) => ({
    ...identity(r),
    demographicsVersion: { versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
    postalCode: '1000001',
    address: r.address,
    phone: '000-0000-0000',
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: staff,
    identityLinks:
      options.links?.[r.patientId] === undefined
        ? []
        : [
            {
              linkId: `l-${r.patientId}`,
              otherPatient: { ...identity(options.links[r.patientId]), patientId: options.links[r.patientId].patientId },
              reason: '試験',
              createdAt: '2026-12-01T00:00:00Z',
              createdBy: staff,
              removal: null,
            },
          ],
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
        postalCode: '1000001',
        address: r.address,
        phone: '000-0000-0000',
        changedFields: [],
        reason: null,
        recordedAt: '2026-12-01T00:00:00Z',
        recordedBy: staff,
        duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] },
      },
    ],
    identityLinkHistory: [],
  })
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
        const found = rows.filter((r) => (b.patientNumber === undefined || Number(b.patientNumber) === Number(r.patientNumber)))
        return json({ results: found.map(identity), truncated: false })
      }
      const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
      if (m && method === 'GET') {
        const params = new URLSearchParams(m[2].split('?')[1] ?? '')
        if (options.missing?.includes(m[1])) return json({}, 404)
        if (options.reasonRequired && !params.has('accessReason')) return problem(403, 'access-reason-required')
        const r = rows.find((x) => x.patientId === m[1])
        return r ? json(detail(r)) : json({}, 404)
      }
      if (m && m[2] === '/demographics-versions') {
        return json({ patientId: m[1], demographicsVersion: { versionId: 'v-2', version: 2 }, sameKanaAndBirthDatePatientCount: null }, 201)
      }
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const session: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}

function renderTab() {
  return render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  window.localStorage.clear()
  window.sessionStorage.clear()
})

const banner = (scope: HTMLElement = document.body) => within(scope).getByRole('region', { name: '開いている患者' })
const navButton = (name: RegExp | string, scope: HTMLElement = document.body) =>
  within(within(scope).getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name })

async function openByNumber(number: string, expectedName: RegExp, scope: HTMLElement = document.body) {
  fireEvent.click(navButton(/患者を探す/, scope))
  fireEvent.change(within(scope).getByLabelText('患者ID'), { target: { value: number } })
  fireEvent.click(within(scope).getByRole('button', { name: '探す' }))
  const row = await within(scope).findByRole('row', { name: new RegExp(`患者ID ${number.padStart(7, '0')}`) })
  fireEvent.keyDown(row, { key: 'Enter' })
  await within(scope).findByRole('heading', { name: expectedName })
}

async function flush() {
  await act(async () => {
    await new Promise((r) => setTimeout(r, 0))
  })
}

describe('REQ-204-3：患者を開き替えたとき、前の患者の画面の状態を捨てる', () => {
  it('REQ-204-3・NFR-027-1：2人を続けて開くと、帯2と画面の中身が同時に切り替わり、前の患者の氏名・患者IDが残らない', async () => {
    fakeServer([taro, jiro])
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    expect(banner().textContent).toContain('0012340')
    await openByNumber('12357', /基本情報：試験　次郎/)

    expect(screen.queryByRole('heading', { name: /基本情報：試験　太郎/ })).toBeNull()
    expect(banner().textContent).toContain('試験　次郎')
    expect(banner().textContent).toContain('0012357')
    expect(banner().textContent).not.toContain('0012340')
    expect(banner().textContent).not.toContain('試験　太郎')
    // 画面の中にも、対象の患者の氏名と患者IDが出る（UI-3-7）。
    expect(screen.getByRole('main').textContent).toContain('0012357')
    expect(screen.getByRole('main').textContent).not.toContain('0012340')
  })

  it('REQ-204-3・UI-3-6：別の患者に切り替えたとき、帯2に「患者を切り替えました：氏名」を role="status" で知らせる', async () => {
    fakeServer([taro, jiro])
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    await openByNumber('12357', /基本情報：試験　次郎/)

    expect(within(banner()).getByRole('status').textContent).toContain('患者を切り替えました：試験　次郎')
  })

  it('REQ-204-3：保存していない入力（住所の変更の途中）は、別の患者の画面に引き継がれない', async () => {
    fakeServer([taro, jiro], { links: { 'p-1': jiro } })
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県入力途中の住所' } })

    // 帯2の「同一人物の疑い」から次郎を開く。保存していない入力があるので、切り替える前に知らせる。
    fireEvent.click(within(banner()).getByRole('button', { name: '患者ID 0012357' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByRole('heading', { name: /基本情報：試験　次郎/ })
    await flush()

    expect(screen.queryByDisplayValue('架空県入力途中の住所')).toBeNull()
    expect(screen.getByRole('main').textContent).not.toContain('架空県入力途中の住所')
    expect(screen.getByRole('main').textContent).toContain('架空県架空市5-6')
    // 次郎の変更の画面を開いても、太郎の入力は入っていない。
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    expect((screen.getByLabelText('住所') as HTMLInputElement).value).toBe('架空県架空市5-6')
  })

  it('REQ-204-3・UI-3-8：保存していない入力があるまま別の患者を開こうとしたら、切り替える前に、両方の患者の氏名で知らせる', async () => {
    fakeServer([taro, jiro], { links: { 'p-1': jiro } })
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県入力途中の住所' } })
    fireEvent.click(within(banner()).getByRole('button', { name: '患者ID 0012357' }))

    const dialog = await screen.findByRole('dialog')
    // 知らせの文には、閉じる患者と開く患者の氏名が入る（「○○さんの画面を閉じて××さんを開きますか」）。
    expect(dialog.textContent).toContain('保存していない入力があります')
    expect(dialog.textContent).toContain('試験　太郎')
    expect(dialog.textContent).toContain('試験　次郎')
    // 答えるまでは、まだ切り替わらない。
    // （#88 の実装で直した：この試験では太郎に次郎への「同一人物の疑い：患者ID 0012357」の印があり、帯2に 0012357 が
    // 正しく出ている（REQ-209-2）ので、患者IDの有無では切り替わりを見分けられない。帯2に出ない次郎の氏名で見る）
    expect(banner().textContent).toContain('0012340')
    expect(banner().textContent).toContain('試験　太郎')
    expect(banner().textContent).not.toContain('試験　次郎')
  })

  it('REQ-204-3：切り替える前の知らせで「この画面に残る」を選ぶと、元の患者と入力がそのまま残る。既定のフォーカスも「この画面に残る」', async () => {
    fakeServer([taro, jiro], { links: { 'p-1': jiro } })
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    fireEvent.click(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(screen.getByLabelText('住所'), { target: { value: '架空県入力途中の住所' } })
    fireEvent.click(within(banner()).getByRole('button', { name: '患者ID 0012357' }))

    const dialog = await screen.findByRole('dialog')
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    await flush()

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(banner().textContent).toContain('0012340')
    expect((screen.getByLabelText('住所') as HTMLInputElement).value).toBe('架空県入力途中の住所')
  })

  it('REQ-204-3：保存していない入力がなければ、確かめを出さずに切り替わる', async () => {
    fakeServer([taro, jiro])
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    await openByNumber('12357', /基本情報：試験　次郎/)

    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('REQ-204-3：開く理由を選ばせる設定のとき、前の患者で選んだ理由を、別の患者に黙って使い回さない', async () => {
    const calls = fakeServer([taro, jiro], { reasonRequired: true })
    renderTab()

    fireEvent.click(navButton(/患者を探す/))
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12340' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
    const first = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(first).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(first).getByRole('button', { name: '開く' }))
    await screen.findByRole('heading', { name: /基本情報：試験　太郎/ })

    fireEvent.click(navButton(/患者を探す/))
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12357' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })

    // 次郎についても、理由を選ばせる。選ぶまで、次郎は開かず、帯2は太郎のまま（開くと決まるまで前の患者を閉じない）。
    await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    const readsOfJiro = calls.filter((c) => c.method === 'GET' && c.url.startsWith('/api/patients/p-2'))
    expect(readsOfJiro.every((c) => !c.url.includes('accessReason=other'))).toBe(true)
  })
})

describe('REQ-204-3：開けなかったときの扱い（失敗の場合）', () => {
  it('REQ-204-3：開こうとした患者が読めなかった（404）ときは、その患者を帯2に出さず、直前の患者が開いたままで、読めなかったと知らせる', async () => {
    fakeServer([taro, jiro], { missing: ['p-2'] })
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    fireEvent.click(navButton(/患者を探す/))
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12357' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    await flush()

    expect(banner().textContent).not.toContain('0012357')
    expect(banner().textContent).not.toContain('試験　次郎')
    expect(banner().textContent).toContain('0012340')
    expect(screen.getByRole('main').textContent).toContain('この患者を開けませんでした')
  })

  it('NFR-027-1・UI-3-7：新しい患者の登録を始めたら、それまで開いていた患者を帯2から外す', async () => {
    fakeServer([taro])
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    fireEvent.click(navButton(/新しい患者を登録する/))

    expect(banner().textContent).toContain('新しい患者を登録しています（まだ登録されていません）')
    expect(banner().textContent).not.toContain('試験　太郎')
    expect(banner().textContent).not.toContain('0012340')
  })
})

describe('REQ-204-2：同姓同名の印を、開いた患者の帯2に出す', () => {
  it('REQ-204-2：同じ読みの別の患者がいる患者を開くと、帯2に「同じ読みの患者あり」が出る。いない患者では出ない', async () => {
    fakeServer([taro, taro2, jiro])
    renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/)
    expect(banner().textContent).toContain('同じ読みの患者あり')

    await openByNumber('12357', /基本情報：試験　次郎/)
    expect(banner().textContent).not.toContain('同じ読みの患者あり')
  })
})

describe('REQ-204-4・NFR-027-4：タブを2つ開いて別々の患者を開いても、取り違えない（画面の側）', () => {
  it('NFR-027-4：2つのタブ（別々の Workspace）で別の患者を開くと、それぞれの帯2は、そのタブで開いた患者のまま', async () => {
    fakeServer([taro, jiro])
    const tabA = renderTab()
    const tabB = renderTab()

    await openByNumber('12340', /基本情報：試験　太郎/, tabA.container)
    await openByNumber('12357', /基本情報：試験　次郎/, tabB.container)
    await flush()

    expect(banner(tabA.container).textContent).toContain('0012340')
    expect(banner(tabA.container).textContent).not.toContain('0012357')
    expect(banner(tabB.container).textContent).toContain('0012357')
    expect(banner(tabB.container).textContent).not.toContain('0012340')
  })

  it('REQ-204-4：別のタブの患者の変更の保存は、そのタブで開いていた患者のIDを明示して送る（もう片方の患者に向けない）', async () => {
    const calls = fakeServer([taro, jiro])
    const tabA = renderTab()
    const tabB = renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/, tabA.container)
    await openByNumber('12357', /基本情報：試験　次郎/, tabB.container)

    // 太郎のタブで住所を変更して保存する（次郎のタブを開いた後でも、太郎に保存される）。
    fireEvent.click(within(tabA.container).getByRole('button', { name: '住所・電話番号を変更する' }))
    fireEvent.change(within(tabA.container).getByLabelText('住所'), { target: { value: '架空県架空市7-7' } })
    fireEvent.click(within(tabA.container).getByRole('button', { name: '保存する' }))
    await within(tabA.container).findByText(/保存しました（住所・電話番号）/)

    const writes = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/demographics-versions'))
    expect(writes).toHaveLength(1)
    expect(writes[0].url).toBe('/api/patients/p-1/demographics-versions')
    expect(writes[0].body?.expectedVersionId).toBe('v-p-1')
  })

  it('REQ-204-4：開いている患者は、タブごとの画面の状態だけに持つ。URL にも、ブラウザの保存領域にも、患者の情報を入れない', async () => {
    fakeServer([taro, jiro])
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)

    const stored = JSON.stringify({ ...window.localStorage }) + JSON.stringify({ ...window.sessionStorage })
    expect(stored).not.toContain('p-1')
    expect(stored).not.toContain('12340')
    expect(stored).not.toContain('試験')
    expect(window.location.href).not.toContain('p-1')
    expect(window.location.href).not.toContain('12340')
  })
})
