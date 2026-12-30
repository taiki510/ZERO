// #84 の実装G2（自分のアカウント SM7・P7。リスクA）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/staff-administration.md 9節・20.9 と、#84 の【画面の設計】実装G2 のコメント（知らせの文・記録の結果・パスワードの変更）。
// 偽のサーバーの決まりと応答の形は、取り込み済みの実装から写した：UserNotices.cs（NoticeView・AudienceOf・AcknowledgeAsync）、
// AuthEndpoints.cs の ChangePasswordAsync（204・400 の errors.newPassword・401・403）。403 は、パスワードが違うときも、失敗が続いてロックしたときも同じ。
// 画面の部品の名前は設計にないので、枠（Workspace）を描き、帯1のボタンから入る。日の枠は、日付の見出しと、その日の並び（li）を一緒に包む要素として探す（見本 sm-notices の形）。
// 時計は staffKit と同じ（2026/12/26 08:53 日本時間。Date だけ）。職員・理由・パスワードはすべて架空。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { jst, kanriko, mamoru, offline, problem, reply, serve, sessionOf, settle, show, squeeze, staffOfClinic, textOf, type By, type Call, type Change, type Json, type Person, type Server } from './staffKit.test'

// ---- 知らせ ----

type Values = { roles: string[] | null; usageStatus: string | null; selfApproval: boolean | null; settingValue: unknown }
/** GET /api/auth/notices の1件（NoticeView）。使わない項目も null で入る。 */
export type Notice = {
  kind: string
  id: string
  action: string | null
  occurredAt: string
  audience: 'self' | 'admins'
  actorKind: 'user' | 'operator'
  performedBy: By | null
  requestedBy: By | null
  approvedBy: By | null
  target: By | null
  before: Values | null
  after: Values | null
  settingKey: string | null
  reason: string | null
  trustedSource: string | null
  acknowledged: boolean
}
export const ichiro: By = { userId: 'dr-ichiro', displayName: '架空 一郎' }
export const hanako: By = { userId: 'ns-hanako', displayName: '架空 花子' }
const value = (over: Partial<Values>): Values => ({ roles: null, usageStatus: null, selfApproval: null, settingValue: null, ...over })
export const roles = (before: string[], after: string[]) => ({ before: value({ roles: before }), after: value({ roles: after }) })
export const usage = (before: string, after: string) => ({ before: value({ usageStatus: before }), after: value({ usageStatus: after }) })
export const policy = (before: boolean, after: boolean) => ({ before: value({ selfApproval: before }), after: value({ selfApproval: after }) })
export const setting = (settingKey: string, before: unknown, after: unknown) => ({ settingKey, before: value({ settingValue: before }), after: value({ settingValue: after }) })
/** 1人で行ったもの（申請を経ていない）。 */
export const by = (who: By) => ({ performedBy: who })
/** 申請を経たもの。行った人は、適用した承認者（UserNotices.cs の ListAsync と同じ）。 */
export const approved = (requestedBy: By, approvedBy: By) => ({ performedBy: approvedBy, requestedBy, approvedBy })
export const byOperator = { actorKind: 'operator' as const, performedBy: null }

let made = 0
/** 時刻は日本時間。対象は、本人あてなら読む人（dr-ichiro）。 */
export function notice(kind: string, time: string, over: Partial<Notice> = {}, day = '2026-12-25'): Notice {
  return {
    kind, id: `n-${++made}`, action: null, occurredAt: jst(time, day), audience: 'self', actorKind: 'user', performedBy: mamoru, requestedBy: null, approvedBy: null, target: ichiro, before: null, after: null,
    settingKey: null, reason: null, trustedSource: null, acknowledged: false, ...over,
  }
}
/** 仮のパスワードを出した（理由のない知らせ）。 */
export const reset = (time: string, day?: string, over: Partial<Notice> = {}) => notice('password_reset', time, over, day)
/** ほかの管理者あて（読む人は kanriko）：守が、別の管理者（幹事）の利用を止めた。 */
export const stoppedAdmin = (time: string, day?: string, over: Partial<Notice> = {}) =>
  notice('user_usage_change', time, { audience: 'admins', target: { userId: 'kanji', displayName: '架空 幹事' }, reason: '確認のため', ...usage('active', 'suspended'), ...over }, day)

// ---- 偽のサーバー ----

/** 試験のパスワード。画面・保存領域・記録（console）のどこにも残らないことを、この文字で照らす。 */
export const oldPassword = 'Kakuu-Pass-Mae71'
export const newPassword = 'Kakuu-Pass-Ato82'
export const wrongPassword = 'Kakuu-Pass-Chigau93'

export type AccountServer = Server & { notices: Notice[]; password: string; failures: number }
const keyOf = (n: { kind: string; id: string }) => `${n.kind}\n${n.id}`

export function serveAccount(notices: Notice[], me = 'dr-ichiro', people: Person[] = staffOfClinic(), changes: Change[] = []): AccountServer {
  const server = Object.assign(serve(people, changes, { me }), { notices, password: oldPassword, failures: 0 })
  const isAdmin = () => server.people.find((p) => p.userId === server.me)!.roles.includes('admin')
  const mine = () => server.notices.filter((n) => n.audience === 'self' || isAdmin())
  const respond = (call: Call): Response | undefined => {
    const at = `${call.method} ${call.path}`
    if (at === 'GET /api/auth/notices') return reply({ items: mine().toSorted((a, b) => (a.occurredAt > b.occurredAt ? -1 : 1)) })
    if (at === 'GET /api/auth/notices/count')
      return reply({ unacknowledged: mine().filter((n) => !n.acknowledged).length, pendingApprovals: isAdmin() ? server.changes.filter((c) => c.decision === null && c.spoiled === null).length : null })
    if (at === 'POST /api/auth/notices/ack') {
      const items = call.body.items as { kind: string; id: string }[] | undefined
      const shaped = Array.isArray(items) && items.length >= 1 && items.length <= 1000 && items.every((i) => Object.keys(i).toSorted().join() === 'id,kind') && Object.keys(call.body).join() === 'items'
      if (!shaped) return reply({ title: 'One or more validation errors occurred.', status: 400, errors: { items: ['確かめた知らせを、1〜1000件の配列で指定してください。'] } }, 400)
      const known = new Map(mine().map((n) => [keyOf(n), n]))
      if (!items.every((i) => known.has(keyOf(i)))) return problem(404, 'not-found')
      for (const i of items) known.get(keyOf(i))!.acknowledged = true
      return reply({ acknowledged: new Set(items.map(keyOf)).size })
    }
    if (at === 'POST /api/auth/password') {
      const { currentPassword, newPassword: next } = call.body as { currentPassword: string; newPassword: string }
      if (server.failures >= 5 || currentPassword !== server.password) {
        server.failures += 1
        return reply({ title: 'いまのパスワードを確かめられませんでした', status: 403 }, 403)
      }
      if (next.length < 8 || !/\d/.test(next) || !/[a-z]/i.test(next)) return reply({ title: 'One or more validation errors occurred.', status: 400, errors: { newPassword: ['条件に合いません。'] } }, 400)
      server.password = next
      server.failures = 0
      return reply(null, 204)
    }
    return undefined
  }
  server.first = respond
  const original = server.answer
  return Object.assign(server, { answer: async (call: Call) => respond(call) ?? original(call) })
}
export const failed = (status = 503) => reply({ title: 'サーバーの題名は画面に出さない', status }, status)
export { offline }

export const noticesPath = /^\/api\/auth\/notices$/
export const ackPath = /^\/api\/auth\/notices\/ack$/
export const countPath = /^\/api\/auth\/notices\/count$/
export const passwordPath = /^\/api\/auth\/password$/
export const acked = (server: Server) => server.calls.filter((c) => c.method === 'POST' && ackPath.test(c.path)).map((c) => c.body)
/** 知らせの、送る形（kind と id だけ）。 */
export const itemsOf = (...notices: Notice[]) => ({ items: notices.map(({ kind, id }) => ({ kind, id })) })
/** 順を問わずに比べる。 */
export const sameItems = (sent: Json | undefined, ...notices: Notice[]) => {
  const order = (items: { kind: string; id: string }[]) => items.toSorted((a, b) => (keyOf(a) < keyOf(b) ? -1 : 1))
  expect(Object.keys(sent ?? {})).toEqual(['items'])
  expect(order((sent as { items: { kind: string; id: string }[] }).items)).toEqual(order(itemsOf(...notices).items))
}

// ---- 画面 ----

export const asIchiro = sessionOf('dr-ichiro', '架空 一郎', ['physician'], [])
export const banner = () => screen.getByRole('banner')
export const accountButton = () => within(banner()).getByRole<HTMLButtonElement>('button', { name: /^自分のアカウント/ })
export const accountLabel = (text: string) => waitFor(() => expect(textOf(accountButton())).toBe(squeeze(text)))
export const account = () => screen.getByRole('dialog', { name: '自分のアカウント' })
/** 帯1のボタンで開き、知らせの読みが終わるまで待つ。 */
export async function openAccount(): Promise<HTMLElement> {
  const button = accountButton()
  button.focus()
  fireEvent.click(button)
  const box = await screen.findByRole('dialog', { name: '自分のアカウント' })
  await waitFor(() => expect(textOf(box)).not.toContain('知らせを読み込んでいます…'))
  await settle()
  return box
}
export async function showAccount(who: Session = asIchiro): Promise<HTMLElement> {
  show(who)
  await settle()
  return openAccount()
}

export type Day = { section: 'self' | 'admins' | 'done'; date: string; root: HTMLElement; items: string[]; button: HTMLButtonElement | null }
const sectionOf = (heading: string): Day['section'] | null =>
  /^確かめていない知らせ（\d+件）/.test(heading) ? 'self' : /^ほかの管理者・運用者が行ったこと（\d+件）/.test(heading) ? 'admins' : heading.startsWith('確かめた知らせ（90日以内）') ? 'done' : null
/** 日の枠を、出ている順に。どの見出しの下かも読む。 */
export function days(): Day[] {
  const found: Day[] = []
  let section: Day['section'] | null = null
  for (const h of within(account()).getAllByRole('heading')) {
    section = sectionOf(textOf(h)) ?? section
    const date = /^\d{4}\/\d{2}\/\d{2}（[日月火水木金土]）/.exec(textOf(h))?.[0]
    if (date === undefined) continue
    let root: HTMLElement = h
    while (within(root).queryAllByRole('listitem').length === 0) {
      if (root.parentElement === null || root === account()) throw new Error(`${date} の枠に、知らせの並び（li）がない`)
      root = root.parentElement
    }
    if (section === null) throw new Error(`${date} が、どの見出しの下にもない`)
    found.push({ section, date, root, items: within(root).getAllByRole('listitem').map(textOf), button: within(root).queryAllByRole<HTMLButtonElement>('button').at(0) ?? null })
  }
  return found
}
export const dayOf = (section: Day['section'], date: string): Day => {
  const all = days().filter((d) => d.section === section && d.date === date)
  if (all.length !== 1) throw new Error(`${section} の ${date} の枠が ${all.length} 個：${days().map((d) => `${d.section} ${d.date}`).join('／')}`)
  return all[0]!
}
export const recordLabel = (n: number) => `この日の${n}件を確かめたと記録する`
/** その日の記録のボタンを、ブラウザと同じくフォーカスを置いてから押す。 */
export function record(section: 'self' | 'admins', date: string): void {
  const button = dayOf(section, date).button
  if (button === null) throw new Error(`${date} に記録のボタンがない`)
  expect(button.disabled || button.getAttribute('aria-disabled') === 'true', `${date} の記録のボタンが押せない`).toBe(false)
  button.focus()
  fireEvent.click(button)
}
/** 結果が出た後、2度押しの2回目を受けない間を過ぎるまで待つ（止めている時計も1秒進める）。続けて別の記録を押す前に呼ぶ。 */
export async function afterDoublePress(): Promise<void> {
  await settle(700)
  vi.setSystemTime(new Date(Date.now() + 1000))
}
/** 3つの見出しを、出ている順に。 */
export const headings = () => within(account()).getAllByRole('heading').map(textOf).filter((t) => sectionOf(t) !== null)

/** 知らせの形（UI-6-9 の見出しの文字）ごとの文。お知らせには読み上げの役割がないので、共通の Notice が付ける見出しの文字で探す。 */
export function noticeTexts(kind: 'エラー' | '注意' | '完了' | 'お知らせ'): string[] {
  return Array.from(account().querySelectorAll('strong')).filter((s) => (s.textContent ?? '').replace('：', '').trim() === kind).map((s) => textOf(s.parentElement).replace(new RegExp(`^${kind}：?`), ''))
}
/** その形の知らせに、その文がちょうどある（文の全体）。 */
export const says = (kind: 'エラー' | '注意' | '完了' | 'お知らせ', text: string) => waitFor(() => expect(noticeTexts(kind)).toContain(squeeze(text)))
export const hasText = (...texts: string[]) => {
  for (const text of texts) expect(textOf(account())).toContain(squeeze(text))
}
export const hasNoText = (...texts: string[]) => {
  for (const text of texts) expect(textOf(document.body)).not.toContain(squeeze(text))
}

// ---- パスワードの節 ----

export const currentField = () => within(account()).getByLabelText<HTMLInputElement>('今のパスワード')
export const nextField = () => within(account()).getByLabelText<HTMLInputElement>(/^新しいパスワード/)
export const openPasswordButton = () => within(account()).queryByRole('button', { name: 'パスワードを変える' })
export const changeButton = () => within(account()).getByRole<HTMLButtonElement>('button', { name: /^(変える|変えています…)$/ })
export async function openPassword(): Promise<void> {
  const button = openPasswordButton()!
  button.focus()
  fireEvent.click(button)
  await within(account()).findByRole('heading', { name: 'パスワードを変える' })
}
export function typePasswords(current: string, next: string): void {
  fireEvent.change(currentField(), { target: { value: current } })
  fireEvent.change(nextField(), { target: { value: next } })
}
/** ［変える］を、フォーカスを置いてから押す（欄の Enter と同じく、フォームなら送信になる）。 */
export function submitPassword(): void {
  const button = changeButton()
  button.focus()
  fireEvent.click(button)
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('accountKit.test.tsx') === true)
  describe('試験の部品：自分のアカウントの偽のサーバーが、本物と同じ決まりで答える', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      return { status: r.status, json: (r.status === 204 ? {} : await r.json()) as Json }
    }

    it('一覧は新しい順。ほかの管理者あては、管理者にだけ返る。件数は、確かめていないものだけ。承認待ちの件数は管理者にだけ返る', async () => {
      const list = [reset('09:00'), stoppedAdmin('10:00'), reset('08:00', '2026-12-24', { acknowledged: true })]
      const server = serveAccount(list)
      expect(((await call('GET', '/api/auth/notices')).json.items as Notice[]).map((n) => n.id)).toEqual([list[0]!.id, list[2]!.id])
      expect((await call('GET', '/api/auth/notices/count')).json).toEqual({ unacknowledged: 1, pendingApprovals: null })
      server.me = kanriko.userId
      expect(((await call('GET', '/api/auth/notices')).json.items as Notice[]).map((n) => n.id)).toEqual([list[1]!.id, list[0]!.id, list[2]!.id])
      expect((await call('GET', '/api/auth/notices/count')).json).toEqual({ unacknowledged: 2, pendingApprovals: 0 })
    })

    it('確かめる：自分あてでない項目が1つでもあれば 404 で、1つも残さない。送り直しは 200。0件・1001件・余分な項目は 400', async () => {
      const list = [reset('09:00'), stoppedAdmin('10:00')]
      serveAccount(list)
      expect((await call('POST', '/api/auth/notices/ack', itemsOf(...list))).status).toBe(404)
      expect(list[0]!.acknowledged).toBe(false)
      for (const _ of [1, 2]) expect(await call('POST', '/api/auth/notices/ack', itemsOf(list[0]!))).toEqual({ status: 200, json: { acknowledged: 1 } })
      const item = itemsOf(list[0]!).items[0]!
      for (const body of [{ items: [] }, { items: Array.from({ length: 1001 }, () => item) }, { items: [{ ...item, more: 1 }] }, {}]) expect((await call('POST', '/api/auth/notices/ack', body)).status).toBe(400)
    })

    it('パスワード：違えば 403。5回続けて違えば、正しくても同じ 403。条件に合わなければ 400 の newPassword。変われば 204', async () => {
      const server = serveAccount([])
      const change = (currentPassword: string, next: string) => call('POST', '/api/auth/password', { currentPassword, newPassword: next })
      expect(await change(oldPassword, 'short')).toMatchObject({ status: 400, json: { errors: { newPassword: [expect.any(String)] } } })
      expect((await change(oldPassword, newPassword)).status).toBe(204)
      expect(server.password).toBe(newPassword)
      const wrong = await change(oldPassword, newPassword)
      expect(wrong.status).toBe(403)
      for (const _ of [2, 3, 4, 5]) await change(wrongPassword, oldPassword)
      expect(await change(newPassword, oldPassword)).toEqual(wrong)
    })
  })
