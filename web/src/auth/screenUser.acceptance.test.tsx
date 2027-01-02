// #1287（リスクA）の実装前の受入テスト：画面が、表示している利用者をヘッダー X-Zero-Screen-User で申告する
// （docs/specs/session-user-match.md 3.1・4.1・4.3・8.1 の SU-13。9節の「PR 1（準備）」の分。ADR-0067）。qa が書いた。
//
// ここで確かめるのは「送る側」だけ。サーバーが照らして断ること（SU-1〜11）、断られた画面の扱い（SU-12・15）、
// 別の利用者のログインでページを読み込み直すこと（SU-14）は、2つ目のPRの受入テストで確かめる。
//
// 書き方の決まり：
//   - 2つ目のPRで画面の移り方（利用者が替わったらログイン画面）が変わっても、期待が変わらないように、入れ替わりの後のヘッダーは、
//     出ている画面でなく、共通の送り口（reportActivity など）が送る要求で見る。
//   - 結び付きはモジュールの変数に残る。試験ごとの後始末（resetBoundUser）は web/src/test-setup.ts が行う（4.3）ので、ここでは呼ばない。
//     後始末がないと、前の試験の利用者が残って、この下の「だれにも結び付いていない」試験と、利用者の違う試験が落ちる。
// 架空の利用者・医療機関だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { postImport } from '../labMatching/api'
import { call } from '../patients/api'
import { readBackground } from '../patients/background/api'
import type { PatientId } from '../patients/patientId'
import { attachImage, confirmQuestionnaire, fetchImage, imageUrl, updateItem } from '../questionnaires/api'
import { reportActivity } from './session'

const headerName = 'X-Zero-Screen-User'
const token = 'kakuu-token'

type User = { readonly tenantCode: string; readonly userId: string; readonly displayName: string }
const hanako: User = { tenantCode: 'kakuu-01', userId: 'test-user-01', displayName: '試験 花子' }
const jiro: User = { tenantCode: 'kakuu-01', userId: 'test-user-02', displayName: '試験 次郎' }
/** 別の医療機関の、花子と同じ利用者ID の人。 */
const elsewhere: User = { tenantCode: 'kakuu-02', userId: 'test-user-01', displayName: '架空 三郎' }
const claim = (user: User) => `${user.tenantCode}/${user.userId}`

type Sent = { readonly method: string; readonly path: string; readonly screenUser: string | null; readonly headers: Headers; readonly credentials: RequestCredentials | undefined }
/** サーバーのいまのセッション（Cookie の持ち主）。null はログインしていない。 */
type Held = { readonly kind: 'active' | 'locked' | 'passwordChange'; readonly user: User } | null

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const pending = (user: User) => ({ userId: user.userId, tenantCode: user.tenantCode })
const sessionBody = (user: User) => ({ ...user, staffId: `staff-${user.tenantCode}-${user.userId}`, roles: ['clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view'], idleTimeoutSeconds: 600, environment: null })
const stateReply = (held: Held) => {
  if (held === null) return new Response('', { status: 401 })
  if (held.kind === 'locked') return json({ locked: true, ...pending(held.user) })
  if (held.kind === 'passwordChange') return json({ passwordChangeRequired: true, ...pending(held.user) }, 403)
  return json(sessionBody(held.user))
}

/** 偽のサーバー。送られた要求のヘッダーを控え、セッションの口だけを本物と同じ形で答える。 */
function serve(first: Held) {
  const server = {
    held: first,
    /** 次のログイン（再認証を含む）の結果。null は 401。 */
    loginAs: null as Held,
    /** 業務の口が返す状態。 */
    business: 404,
    sent: [] as Sent[],
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const request = input instanceof Request ? input : null
      const path = (request?.url ?? String(input)).split('?')[0]!
      const method = (init?.method ?? request?.method ?? 'GET').toUpperCase()
      const headers = new Headers(init?.headers ?? request?.headers)
      server.sent.push({ method, path, screenUser: headers.get(headerName), headers, credentials: init?.credentials ?? request?.credentials })
      const done = () => new Response(null, { status: 204 })
      switch (`${method} ${path}`) {
        case 'GET /api/auth/session':
          return stateReply(server.held)
        case 'POST /api/auth/login':
          if (server.loginAs === null) return new Response('', { status: 401 })
          server.held = server.loginAs
          return stateReply(server.held)
        case 'POST /api/auth/lock':
          // 入れ替わった後の利用者のセッションは、ここでは変えない（問い合わせの答えを、試験が決めたままにする）。
          if (server.held?.kind === 'active' && server.held.user === first?.user) server.held = { kind: 'locked', user: server.held.user }
          return done()
        case 'POST /api/auth/logout':
          server.held = null
          return done()
        case 'POST /api/auth/password':
          if (server.held !== null && server.held.user === (first ?? server.loginAs)?.user) server.held = { kind: 'active', user: server.held.user }
          return done()
        case 'POST /api/auth/activity':
          return done()
        case 'GET /api/system/status':
          return json({ status: 'ok', instanceId: 'i-1', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0.0.0' })
        default:
          return json({}, server.business)
      }
    }),
  )
  return server
}
type Server = ReturnType<typeof serve>

const settle = () => act(async () => {})
const sentTo = (server: Server, method: string, path: string) => server.sent.filter((s) => s.method === method && s.path === path)
const banner = () => screen.getByRole('banner')
const press = (name: string) => fireEvent.click(screen.getByRole('button', { name }))
const fill = (label: string | RegExp, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })

/** 業務画面が出るまで待ち、帯1に出ている利用者も照らす（「画面に出している利用者」の側を固定する）。 */
async function workspaceOf(user: User) {
  await screen.findByRole('region', { name: '開いている患者' })
  expect(banner().textContent).toContain(user.displayName)
  await settle()
}
const lockScreenOf = async (user: User) => {
  const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
  expect(dialog.textContent).toContain(user.userId)
  await settle()
  return dialog
}
const passwordScreenOf = async (user: User) => {
  const form = await screen.findByRole('form', { name: 'パスワードの変更' })
  expect(form.textContent).toContain(user.userId)
  await settle()
}
const loginScreen = async () => {
  await screen.findByLabelText('利用者ID')
  await settle()
}

function logIn(user: User) {
  fill('医療機関コード', user.tenantCode)
  fill('利用者ID', user.userId)
  fill('パスワード', 'dummy-password-for-test')
  fill('ワンタイムコード', '000000')
  press('ログイン')
}
function reauthenticate(dialog: HTMLElement) {
  fireEvent.change(within(dialog).getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
  fireEvent.change(within(dialog).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '再認証' }))
}
function changePasswordOnScreen() {
  fill(/いまのパスワード/, 'dummy-password-old1')
  fill(/新しいパスワード/, 'dummy-password-new1')
  press('変更する')
}

/** 共通の送り口から、認証の要る要求（操作の知らせ）を1つ送り、付いたヘッダーを返す。 */
async function claimedNow(server: Server) {
  const before = sentTo(server, 'POST', '/api/auth/activity').length
  await reportActivity()
  const after = sentTo(server, 'POST', '/api/auth/activity')
  expect(after).toHaveLength(before + 1)
  return after.at(-1)!.screenUser
}

/** ログインとセッションの確認の要求。どちらにも付けない（4.1 の1）。 */
const withoutClaim = (s: Sent) => s.path === '/api/auth/session' || s.path === '/api/auth/login'
/** 業務の口の要求（受付一覧の読みなど）。 */
const business = (server: Server) => server.sent.filter((s) => !/^\/api\/(auth|system)\//.test(s.path))
/** 認証の要らない口（3.2の「照合しない口」）。付くかどうかは決めない。 */
const undecided = (s: Sent) => s.path === '/api/system/status'
/** 試験の間に送った要求の全部を照らす：認証の要る口とログアウトには user のヘッダー、ログインとセッションの確認には付かない。 */
function expectAllClaimed(server: Server, user: User) {
  const wrong = server.sent.filter((s) => !undecided(s)).filter((s) => s.screenUser !== (withoutClaim(s) ? null : claim(user)))
  expect(wrong.map((s) => `${s.method} ${s.path}：${s.screenUser ?? 'ヘッダーなし'}`)).toEqual([])
}

beforeEach(() => {
  document.cookie = `XSRF-TOKEN=${token}; path=/`
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
})

describe('SU-13（#1287。送る側だけ。断るのはサーバーの SU-1〜11）：画面は、表示している利用者を「医療機関コード/利用者ID」で申告する', () => {
  describe('結び付く時点①：起動時のセッションの確認', () => {
    it.each([
      ['花子（kakuu-01）', hanako],
      ['同じ医療機関の次郎', jiro],
      ['別の医療機関の、花子と同じ利用者ID の人', elsewhere],
    ])('業務画面：%s。業務画面を出した直後の読みから付き、起動時の確認には付かない', async (_, user) => {
      const server = serve({ kind: 'active', user })
      render(<App />)
      await workspaceOf(user)
      // 空振りにしない：業務画面を出しただけで、業務の読みが起きている
      expect(business(server).length).toBeGreaterThan(0)
      expect(await claimedNow(server)).toBe(claim(user))
      expectAllClaimed(server, user)
      expect(sentTo(server, 'GET', '/api/auth/session').length).toBeGreaterThan(0)
    })

    it('ロック中（氏名のない応答）でも結び付き、［別の利用者でログインする］のログアウトに付く', async () => {
      const server = serve({ kind: 'locked', user: hanako })
      render(<App />)
      await lockScreenOf(hanako)
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-01')
      press('別の利用者でログインする')
      await loginScreen()
      expect(sentTo(server, 'POST', '/api/auth/logout').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-01'])
      expectAllClaimed(server, hanako)
    })

    it('新しいパスワードが要る（403 の応答）でも結び付き、パスワードの変更に付く', async () => {
      const server = serve({ kind: 'passwordChange', user: hanako })
      render(<App />)
      await passwordScreenOf(hanako)
      changePasswordOnScreen()
      await workspaceOf(hanako)
      expect(sentTo(server, 'POST', '/api/auth/password').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-01'])
      expectAllClaimed(server, hanako)
    })
  })

  describe('結び付く時点②：起動時にログインしていなければ、最初のログイン', () => {
    it('200：業務画面を出した直後の読みから付く。ログインと、その前のトークンの取り直しには付かない', async () => {
      const server = serve(null)
      server.loginAs = { kind: 'active', user: jiro }
      render(<App />)
      await loginScreen()
      logIn(jiro)
      await workspaceOf(jiro)
      expect(business(server).length).toBeGreaterThan(0)
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-02')
      expect(sentTo(server, 'POST', '/api/auth/login')).toHaveLength(1)
      expect(sentTo(server, 'GET', '/api/auth/session').length).toBeGreaterThanOrEqual(2)
      expectAllClaimed(server, jiro)
    })

    it('403（新しいパスワードが要る）：パスワードの変更から付く', async () => {
      const server = serve(null)
      server.loginAs = { kind: 'passwordChange', user: jiro }
      render(<App />)
      await loginScreen()
      logIn(jiro)
      await passwordScreenOf(jiro)
      changePasswordOnScreen()
      await workspaceOf(jiro)
      expect(sentTo(server, 'POST', '/api/auth/password').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-02'])
      expectAllClaimed(server, jiro)
    })

    it('失敗したログイン（401）では結び付かない。続けて別の利用者が入れば、その人に結び付く', async () => {
      const server = serve(null)
      render(<App />)
      await loginScreen()
      logIn(hanako)
      await screen.findByRole('alert')
      expect(await claimedNow(server)).toBeNull()

      server.loginAs = { kind: 'active', user: elsewhere }
      logIn(elsewhere)
      await workspaceOf(elsewhere)
      expect(await claimedNow(server)).toBe('kakuu-02/test-user-01')
    })
  })

  it('だれにも結び付いていなければ、推し量らずヘッダーなしで送る（4.1 の3）', async () => {
    const server = serve({ kind: 'active', user: hanako })
    expect(await claimedNow(server)).toBeNull()
    await call('GET', '/api/patients', (v) => v)
    expect(server.sent.map((s) => s.screenUser)).toEqual([null, null])
  })

  describe('結び付いた後の、認証の口', () => {
    it('［ロック］に付く。同じ利用者の再認証には付かず、解いた後も同じ利用者のまま', async () => {
      const server = serve({ kind: 'active', user: hanako })
      server.loginAs = { kind: 'active', user: hanako }
      render(<App />)
      await workspaceOf(hanako)
      press('ロック')
      const dialog = await lockScreenOf(hanako)
      await waitFor(() => expect(sentTo(server, 'POST', '/api/auth/lock').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-01']))
      reauthenticate(dialog)
      await workspaceOf(hanako)
      expect(sentTo(server, 'POST', '/api/auth/login').map((s) => s.screenUser)).toEqual([null])
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-01')
      expectAllClaimed(server, hanako)
    })

    it('帯1の［ログアウト］に付く（付け忘れると、後の利用者のセッションを終える）。同じ利用者がログインし直しても同じ', async () => {
      const server = serve({ kind: 'active', user: hanako })
      server.loginAs = { kind: 'active', user: hanako }
      render(<App />)
      await workspaceOf(hanako)
      press('ログアウト')
      await loginScreen()
      expect(sentTo(server, 'POST', '/api/auth/logout').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-01'])
      logIn(hanako)
      await workspaceOf(hanako)
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-01')
      expectAllClaimed(server, hanako)
    })
  })

  // 送り口は、いまファイルごとに分かれている（4.1）。1つでも前の書き方のまま残ると、サーバーの照合を入れたときにその口だけが 400 になる。
  describe('業務の口：送り口ごとに、ヘッダーが付く。もとからあるヘッダーと本文の種類は変わらない', () => {
    const patientId = 'p-1' as PatientId
    const target = { patientId, encounterId: 'e-1', accessReason: null }
    const write = { requestId: 'r-1', patientId, encounterId: 'e-1', expectedChangeNumber: 1 }
    const cases: readonly (readonly [string, { method: string; path: string; send: () => Promise<unknown>; extra?: Record<string, string | null> }])[] = [
      ['患者の共通の口の GET', { method: 'GET', path: '/api/patients/p-1', send: () => call('GET', '/api/patients/p-1', (v) => v) }],
      ['患者の共通の口の POST', { method: 'POST', path: '/api/encounters', send: () => call('POST', '/api/encounters', (v) => v, {}), extra: { 'Content-Type': 'application/json' } }],
      ['患者の共通の口の PUT', { method: 'PUT', path: '/api/records/r-1/draft', send: () => call('PUT', '/api/records/r-1/draft', (v) => v, {}), extra: { 'Content-Type': 'application/json' } }],
      ['アレルギーを開く読み', { method: 'GET', path: '/api/patients/p-1/allergies', send: () => readBackground('allergies', patientId, null, {}, (v) => v) }],
      [
        'アレルギーの自動の読み直し（開いた印のヘッダーも残る）',
        { method: 'GET', path: '/api/patients/p-1/allergies/refresh', send: () => readBackground('allergies', patientId, null, { refreshToken: 'open-1' }, (v) => v), extra: { 'X-Zero-Open-Token': 'open-1' } },
      ],
      ['問診の画像の中身', { method: 'GET', path: '/api/questionnaires/q-1/images/i-1/content', send: () => fetchImage(imageUrl('q-1', 'i-1', target), new AbortController().signal) }],
      ['問診の確かめ（POST）', { method: 'POST', path: '/api/questionnaires/q-1/confirmations', send: () => confirmQuestionnaire('q-1', write), extra: { 'Content-Type': 'application/json' } }],
      [
        '問診の画像の添付（ファイルの種類のまま）',
        { method: 'POST', path: '/api/questionnaires/q-1/images', send: () => attachImage('q-1', { ...write, kind: 'questionnaire' }, new File(['x'], 'kakuu.png', { type: 'image/png' })), extra: { 'Content-Type': 'image/png' } },
      ],
      [
        '問診の項目の設定（PUT）',
        { method: 'PUT', path: '/api/admin/questionnaire-items/i-1', send: () => updateItem('i-1', { name: '主訴', displayOrder: 1, active: true, expectedRevision: 1 }), extra: { 'Content-Type': 'application/json' } },
      ],
      [
        '検査結果のファイルの取り込み（区切りはブラウザが付けるので、Content-Type を付けない）',
        { method: 'POST', path: '/api/lab-result-imports', send: () => postImport(new File(['x'], 'kakuu.csv', { type: 'text/csv' }), 'r-1'), extra: { 'Content-Type': null } },
      ],
    ]

    it.each(cases)('%s', async (_, { method, path, send, extra }) => {
      const server = serve({ kind: 'active', user: elsewhere })
      render(<App />)
      await workspaceOf(elsewhere)
      const before = server.sent.length
      await send()
      const sent = server.sent.slice(before).filter((s) => s.path === path)
      expect(sent.map((s) => [s.method, s.screenUser])).toEqual([[method, 'kakuu-02/test-user-01']])
      const one = sent[0]!
      expect(one.credentials).toBe('same-origin')
      expect(one.headers.get('X-XSRF-TOKEN')).toBe(method === 'GET' ? null : token)
      for (const [name, value] of Object.entries(extra ?? {})) expect([name, one.headers.get(name)]).toEqual([name, value])
    })
  })

  // 別のタブで別の利用者がログインし、Cookie が入れ替わった場合。ここでヘッダーまで後の利用者に替わると、サーバーの照合を通り、
  // 前の利用者の画面の操作が後の利用者の名前で残る（4.3 の「結び付きを書き換えない」）。
  describe('セッションの問い合わせが別の利用者を答えても、ヘッダーは前の利用者のまま', () => {
    const others: readonly (readonly [string, Exclude<Held, null>])[] = [
      ['別の利用者（業務画面に進める）', { kind: 'active', user: jiro }],
      ['別の利用者（ロック中）', { kind: 'locked', user: jiro }],
      ['別の利用者（新しいパスワードが要る）', { kind: 'passwordChange', user: jiro }],
      ['別の医療機関の同じ利用者ID（業務画面に進める）', { kind: 'active', user: elsewhere }],
      ['別の医療機関の同じ利用者ID（ロック中）', { kind: 'locked', user: elsewhere }],
      ['別の医療機関の同じ利用者ID（新しいパスワードが要る）', { kind: 'passwordChange', user: elsewhere }],
    ]
    /** 入れ替わった後の問い合わせが、その利用者を答え終えるまで待つ。 */
    const asked = async (server: Server, before: number) => {
      await waitFor(() => expect(sentTo(server, 'GET', '/api/auth/session').length).toBeGreaterThan(before))
      await settle()
      await settle()
    }

    it.each(others)('業務の口の 403 の後の問い合わせ：%s', async (_, held) => {
      const server = serve({ kind: 'active', user: hanako })
      render(<App />)
      await workspaceOf(hanako)
      const before = sentTo(server, 'GET', '/api/auth/session').length
      server.held = held
      server.business = 403
      const reads = business(server).length
      fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '予約一覧' }))
      await asked(server, before)
      expect(business(server).length).toBeGreaterThan(reads)
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-01')
      expectAllClaimed(server, hanako)
    })

    it.each(others)('ロックの後の問い合わせ：%s', async (_, held) => {
      const server = serve({ kind: 'active', user: hanako })
      render(<App />)
      await workspaceOf(hanako)
      const before = sentTo(server, 'GET', '/api/auth/session').length
      server.held = held
      press('ロック')
      await asked(server, before)
      expect(sentTo(server, 'POST', '/api/auth/lock').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-01'])
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-01')
      expectAllClaimed(server, hanako)
    })

    it.each(others)('パスワードを変えた後の問い合わせ：%s', async (_, held) => {
      const server = serve({ kind: 'passwordChange', user: hanako })
      render(<App />)
      await passwordScreenOf(hanako)
      const before = sentTo(server, 'GET', '/api/auth/session').length
      server.held = held
      changePasswordOnScreen()
      await asked(server, before)
      expect(sentTo(server, 'POST', '/api/auth/password').map((s) => s.screenUser)).toEqual(['kakuu-01/test-user-01'])
      expect(await claimedNow(server)).toBe('kakuu-01/test-user-01')
      expectAllClaimed(server, hanako)
    })
  })
})
