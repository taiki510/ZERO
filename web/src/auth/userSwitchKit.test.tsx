// #1287（リスクA）の2つ目のPR（サーバーの照合と、断られた画面の扱い。docs/specs/session-user-match.md 3・4節）の画面の受入テストの共通の部品。
// 実装より先に、実装者とは別に qa が書いた。
//   - 偽のサーバーは、問診の偽のサーバー（questionnaires/testkit.test.tsx）の前に、セッションの口と利用者の照合を置く。
//     照合の順と符号は 3.2 のとおり（セッションなし → 401、ヘッダーなし → 400、不一致 → 401 session-user-mismatch）
//   - 知らせの文は【画面の設計】（#1287 のコメント）のとおり。1文字でも違えば落ちる
// ファイルの名前が *.test.tsx なのは questionnaires/testkit.test.tsx と同じ理由（CI の判定）。架空の利用者・医療機関・患者だけを使う。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import type { ComponentType } from 'react'
import { describe, expect, it, vi } from 'vitest'
import App from '../App'
import { asClerk, asNurse, openQuestionnaire, problem, questionnaire, reply, serve, type Call, type Server } from '../questionnaires/testkit.test'
import type { Session } from './session'

/** ページを読み込み直す関数を渡せる App（4.3）。型だけを広げる：渡す口は実装のPRで App に足す。 */
export const AppWithReload: ComponentType<{ reloadPage?: () => void }> = App

export const hanako = { ...asClerk, tenantCode: 'kakuu-01' } as Session
/** 同じ医療機関の、別の利用者。 */
export const jiro = { ...asNurse, tenantCode: 'kakuu-01' } as Session
/** 別の医療機関の、花子と同じ利用者ID の人。 */
export const elsewhere = { ...asClerk, tenantCode: 'kakuu-02', displayName: '架空 三郎', staffId: 'c-9' } as Session
export const claimOf = (who: Session) => `${who.tenantCode!}/${who.userId}`

export type Kind = 'active' | 'locked' | 'passwordChange'
/** サーバーのいまのセッション（Cookie の持ち主）。null はログインしていない。 */
export type Held = { readonly kind: Kind; readonly who: Session } | null
export const held = (who: Session, kind: Kind = 'active'): Exclude<Held, null> => ({ kind, who })
export const stateReply = (h: Held): Response => {
  if (h === null) return new Response('', { status: 401 })
  const user = { userId: h.who.userId, tenantCode: h.who.tenantCode }
  if (h.kind === 'locked') return reply({ locked: true, ...user })
  return h.kind === 'passwordChange' ? reply({ passwordChangeRequired: true, ...user }, 403) : reply(h.who)
}
export const mismatch = () => problem(401, 'session-user-mismatch')
/** 失効の 401（urn のない応答）。 */
export const expired = () => new Response('', { status: 401 })

const headerName = 'X-Zero-Screen-User'
export type Auth = {
  /** Cookie の持ち主。書き換えると「別のタブで別の利用者がログインした」になる。 */
  held: Held
  /** 次のログイン・再認証の結果。null は 401。 */
  loginAs: Held
  /** その口が処理を終えた直後に、別のタブのログインで替わる持ち主（「要求の後・問い合わせの前」に替わった場合）。 */
  switchAfter: { readonly path: string; readonly to: Held } | null
  /** 照合より前に答える（応答を止める・失敗させる）。undefined ならふつうの扱い。 */
  before: (call: Call) => Response | Promise<Response> | undefined
  readonly server: Server
}

/** 問診の偽のサーバーの前に、セッションの口と利用者の照合を置く。 */
export function serveSessions(first: Held): Auth {
  const server = serve({ 'e-1': questionnaire('q-1') })
  const auth: Auth = { held: first, loginAs: null, switchAfter: null, before: () => undefined, server }
  const decide = (c: Call): Response | undefined => {
    if (c.path === '/api/auth/session') return stateReply(auth.held)
    if (c.path === '/api/auth/login') {
      if (auth.loginAs === null) return expired()
      auth.held = auth.loginAs
      return stateReply(auth.held)
    }
    if (c.path === '/api/system/status') return undefined
    const done = () => new Response(null, { status: 204 })
    if (auth.held === null) return c.path === '/api/auth/logout' ? done() : expired()
    const claimed = c.headers.get(headerName)
    if (claimed === null) return c.path === '/api/auth/logout' ? done() : problem(400, 'screen-user-required')
    if (claimed !== claimOf(auth.held.who)) return mismatch()
    const { who } = auth.held
    if (c.path === '/api/auth/lock') auth.held = held(who, 'locked')
    if (c.path === '/api/auth/logout') auth.held = null
    if (c.path === '/api/auth/password') auth.held = held(who)
    if (auth.held !== null && auth.held.kind === 'locked' && !c.path.startsWith('/api/auth/')) return problem(403, 'session-locked')
    return c.path.startsWith('/api/auth/') ? done() : undefined
  }
  server.first = (c) => {
    const early = auth.before(c)
    if (early !== undefined) return early
    const answer = decide(c)
    if (auth.switchAfter?.path === c.path) {
      auth.held = auth.switchAfter.to
      auth.switchAfter = null
    }
    return answer
  }
  return auth
}

export const settle = async () => {
  await act(async () => {})
  await act(async () => {})
}
/** 応答を1つ止めて、後から届ける。止めるのは、条件に合う最初の1回だけ。 */
export function holdOnce(auth: Auth, method: string, path: RegExp) {
  const before = auth.before
  let resolve: ((r: Response) => void) | null = null
  auth.before = (c) => {
    if (resolve !== null || c.method !== method || !path.test(c.path)) return before(c)
    return new Promise<Response>((r) => {
      resolve = r
    })
  }
  return {
    held: () => waitFor(() => expect(resolve, `${method} ${String(path)} が送られていない`).not.toBeNull()),
    deliver: async (response: Response) => {
      await act(async () => {
        resolve!(response)
        await new Promise((r) => setTimeout(r, 0))
      })
      await settle()
    },
  }
}

// ---- 画面 ----

export const press = (name: string): void => void fireEvent.click(screen.getByRole('button', { name }))
export const workspace = () => screen.queryByRole('navigation', { name: '業務の行き先' })
export const workspaceOf = async (who: Session) => {
  await screen.findByRole('navigation', { name: '業務の行き先' })
  expect(screen.getByRole('banner').textContent).toContain(who.displayName)
  await settle()
}
export const lockDialogOf = async (who: Session) => {
  const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
  expect(dialog.textContent).toContain(who.userId)
  await settle()
  return dialog
}
export const passwordForm = () => screen.queryByRole('form', { name: 'パスワードの変更' })
export const loginForm = () => screen.findByRole('form', { name: 'ログイン' })
const fill = (root: HTMLElement, label: string | RegExp, value: string) => fireEvent.change(within(root).getByLabelText(label), { target: { value } })
/** ログイン画面で送る。だれが入るかは auth.loginAs が決める。 */
export async function logInAs(auth: Auth, next: Exclude<Held, null>) {
  const form = await loginForm()
  auth.loginAs = next
  fill(form, '医療機関コード', next.who.tenantCode!)
  fill(form, '利用者ID', next.who.userId)
  fill(form, 'パスワード', 'dummy-password-for-test')
  fill(form, 'ワンタイムコード', '000000')
  fireEvent.click(within(form).getByRole('button', { name: 'ログイン' }))
  await settle()
}
/** ロック画面で再認証する。だれが入るかは auth.loginAs が決める。 */
export async function reauthenticateAs(auth: Auth, next: Exclude<Held, null>) {
  const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
  await settle()
  auth.loginAs = next
  fill(dialog, 'パスワード', 'dummy-password-for-test')
  fill(dialog, 'ワンタイムコード', '000000')
  fireEvent.click(within(dialog).getByRole('button', { name: '再認証' }))
  await settle()
}
export function changePassword() {
  const form = screen.getByRole('form', { name: 'パスワードの変更' })
  fill(form, /いまのパスワード/, 'dummy-password-old1')
  fill(form, /新しいパスワード/, 'dummy-password-new1')
  press('変更する')
}

/** 帯1の［ログアウト］。書きかけがあるので、確かめの窓（UI-3-8）で「入力を捨ててログアウトする」を選ぶ。 */
export function logOut() {
  press('ログアウト')
  press('入力を捨ててログアウトする')
}

const chief = () => screen.queryByRole('textbox', { name: '主訴' }) as HTMLInputElement | null
export const typed = 'だるい（架空の書きかけ）'
/** P1（架空 春子）の問診を開いて、主訴を書きかける（保存しない）。 */
export async function openAndType() {
  await openQuestionnaire('e-1')
  await waitFor(() => expect(chief()?.value).toBe('のどが渇く'))
  fireEvent.change(chief()!, { target: { value: typed } })
  await settle()
}
/** 書きかけが、開いた患者のまま残っている。 */
export const expectStillTyping = () => {
  expect(chief()?.value).toBe(typed)
  expect(document.body.textContent).toContain('架空　春子')
  expect(screen.queryByRole('form', { name: 'ログイン' })).toBeNull()
}
/** 花子が業務画面で、患者を開いて書きかけたところ。 */
export async function hanakoTyping() {
  const auth = serveSessions(held(hanako))
  const reloadPage = vi.fn()
  render(<AppWithReload reloadPage={reloadPage} />)
  await workspaceOf(hanako)
  await openAndType()
  return { auth, reloadPage }
}

// ---- 知らせ（【画面の設計】1〜3） ----

export const changedParagraphs = [
  '別のタブで別の利用者がログインし、この画面は終わり、保存していない入力は消えました。',
  'ここでログインすると、その人の画面も終わり、保存していない入力が消えます。まだ使っていれば、先に保存を頼んでください。',
  '直前の操作（登録・確定・印刷など）は、やり直す前に済んだか確かめてください。',
] as const
export const expiredNotice = 'セッションが終了しました。もう一度ログインしてください。'
const otherNotices = [expiredNotice, 'この端末で別の利用者がログインしました', 'ログアウトしました', 'ログアウトできませんでした', '変更できませんでした', 'サーバーに接続できませんでした', '画面のロックで消えています']
/** 前の利用者・患者・書きかけのどれも、画面のどこにもない。 */
export function expectNothingLeft() {
  for (const text of ['春子', 'ハルコ', '0000101', '1958', typed, 'のどが渇く']) expect(document.body.textContent).not.toContain(text)
  for (const box of document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input, textarea')) expect(box.value).not.toContain('だるい')
  expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toMatch(/春子|p-1|だるい|のどが渇く/)
}
/** ログイン画面に「利用者が替わった」の知らせだけが出ている。failed は、ここでのログインに失敗した後（誤りの知らせが別に出る）。 */
export async function expectChangedNotice(failed = false) {
  const form = await loginForm()
  await waitFor(() => expect(within(form).queryAllByRole('status')).not.toHaveLength(0))
  await settle()
  const all = screen.getAllByRole('status')
  expect(all).toHaveLength(1)
  const notice = all[0]!
  expect(form.contains(notice)).toBe(true)
  expect(notice.textContent).toMatch(/^注意/)
  expect([...notice.querySelectorAll('p')].map((p) => p.textContent)).toEqual(changedParagraphs)
  expect(within(notice).queryAllByRole('button')).toHaveLength(0)
  // 見出し「ログイン」の下・「医療機関コード」の上
  const follows = (a: Node, b: Node) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
  expect(follows(within(form).getByRole('heading', { name: 'ログイン' }), notice)).toBe(true)
  expect(follows(notice, within(form).getByLabelText('医療機関コード'))).toBe(true)
  for (const text of otherNotices) expect(document.body.textContent).not.toContain(text)
  for (const who of [hanako, jiro, elsewhere]) {
    expect(document.body.textContent).not.toContain(who.displayName)
    expect(document.body.textContent).not.toContain(who.userId)
  }
  expectNothingLeft()
  expect(workspace()).toBeNull()
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(passwordForm()).toBeNull()
  if (failed) return
  expect(screen.queryAllByRole('alert')).toHaveLength(0)
  expect(document.activeElement).toBe(within(form).getByLabelText('医療機関コード'))
}
export const expectExpiredNotice = async () => {
  await loginForm()
  await waitFor(() => expect(screen.getAllByRole('status').map((s) => s.textContent)).toEqual([expect.stringContaining(expiredNotice)]))
  expectNothingLeft()
}

if (expect.getState().testPath?.endsWith('userSwitchKit.test.tsx') === true)
  describe('試験の部品：偽のサーバーが、画面の利用者とセッションの利用者を照らす', () => {
    const send = async (path: string, claimed?: string) => {
      const r = await fetch(path, { method: 'POST', body: '{}', headers: claimed === undefined ? {} : { [headerName]: claimed } })
      const body = (await r.json().catch(() => null)) as { type?: string } | null
      return `${r.status} ${body?.type ?? ''}`.trim()
    }

    it('なければ 401・ヘッダーなしは 400・別の利用者と別の医療機関は 401 session-user-mismatch・同じなら通る。断ってもセッションは変わらない', async () => {
      const auth = serveSessions(null)
      expect(await send('/api/auth/activity', claimOf(hanako))).toBe('401')
      auth.held = held(hanako)
      expect(await send('/api/auth/lock')).toBe('400 urn:zero:problem:screen-user-required')
      for (const other of [jiro, elsewhere]) expect(await send('/api/auth/lock', claimOf(other))).toBe('401 urn:zero:problem:session-user-mismatch')
      expect(await send('/api/auth/logout', claimOf(jiro))).toBe('401 urn:zero:problem:session-user-mismatch')
      expect(auth.held).toEqual(held(hanako))
      expect(await send('/api/auth/lock', claimOf(hanako))).toBe('204')
      expect(auth.held).toEqual(held(hanako, 'locked'))
      expect(await send('/api/patients', claimOf(hanako))).toBe('403 urn:zero:problem:session-locked')
      expect(await send('/api/auth/logout', claimOf(hanako))).toBe('204')
      expect(auth.held).toBeNull()
    })
  })
